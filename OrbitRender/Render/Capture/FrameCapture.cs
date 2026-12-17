using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using OrbitRender.Patches;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using UnityEngine;
using UnityEngine.Rendering;
using OrbitRender.Render.Controller;
using OrbitRender.Render.Encoders;
using OrbitRender.Render.Hosting;
using OrbitRender.Render.State;
using TUFReplayRenderer.Replay;

namespace OrbitRender.Render.Capture
{
    internal sealed class FrameCapture : IDisposable
    {
        internal static RawVideoPixelFormat SelectRawPixelFormat()
        {
            try
            {
                // RGB24 discards only the already-rendered alpha channel. The
                // encoded video has no alpha plane, so RGB values remain exact
                // while readback and pipe traffic drop from four bytes to three
                // bytes per pixel. Keep RGBA for devices that cannot expose the
                // conversion format.
                return SystemInfo.SupportsTextureFormat(TextureFormat.RGB24)
                    ? RawVideoPixelFormat.Rgb24 : RawVideoPixelFormat.Rgba32;
            }
            catch
            {
                return RawVideoPixelFormat.Rgba32;
            }
        }

        private sealed class CameraState
        {
            public Camera Camera;
            public RenderTexture Target;
            public int CullingMask;
            public CameraClearFlags ClearFlags;
            public Color BackgroundColor;
            public float Depth;
            public float Aspect;
            public bool Enabled;
            public bool Orthographic;
            public float OrthographicSize;
            public Vector3 Position;
            public Quaternion Rotation;
        }
        private sealed class CanvasState
        {
            public Canvas Canvas;
            public bool Enabled;
            public bool Capture;
            public RenderMode RenderMode;
            public Camera WorldCamera;
            public float PlaneDistance;
        }
        private sealed class Pending
        {
            public FFmpegEncoder.Frame Frame;
            public AsyncGPUReadbackRequest Request;
            public bool Direct;
            public bool Ready;
            public Exception Error;
            public long SubmittedAt;
            public long CompletedAt;
            public long CopyTicks;

            public void Reset(FFmpegEncoder.Frame frame, long submittedAt)
            {
                Frame = frame;
                Frame.RepeatCount = 1;
                Request = default(AsyncGPUReadbackRequest);
                Direct = false;
                Ready = false;
                Error = null;
                SubmittedAt = submittedAt;
                CompletedAt = 0;
                CopyTicks = 0;
            }

            public void Complete(AsyncGPUReadbackRequest request)
            {
                if (Ready) return;
                var copyStart = System.Diagnostics.Stopwatch.GetTimestamp();
                try
                {
                    if (request.hasError) throw new InvalidOperationException("GPU readback failed at frame " + Frame.Index);
                    if (!Direct)
                    {
                        var data = request.GetData<byte>();
                        if (data.Length != Frame.Bytes.Length) throw new InvalidOperationException("Unexpected GPU frame size.");
                        data.CopyTo(Frame.Bytes);
                    }
                }
                catch (Exception ex) { Error = ex; }
                finally
                {
                    CopyTicks = System.Diagnostics.Stopwatch.GetTimestamp() - copyStart;
                    CompletedAt = System.Diagnostics.Stopwatch.GetTimestamp();
                    Ready = true;
                }
            }
        }
        private sealed class PinnedFrame : IDisposable
        {
            private GCHandle handle;
            public NativeArray<byte> Data;

            public unsafe PinnedFrame(byte[] bytes)
            {
                handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
                try
                {
                    Data = NativeArrayUnsafeUtility.ConvertExistingDataToNativeArray<byte>(
                        handle.AddrOfPinnedObject().ToPointer(), bytes.Length, Allocator.None);
                }
                catch
                {
                    handle.Free();
                    throw;
                }
            }

            public void Dispose()
            {
                if (handle.IsAllocated) handle.Free();
            }
        }
        private readonly List<CameraState> cameras = new List<CameraState>();
        private readonly List<CanvasState> canvases = new List<CanvasState>();
        private readonly List<UnityEngine.UI.Graphic> hiddenJrpGraphics = new List<UnityEngine.UI.Graphic>();
        private readonly List<JrpPosition> jrpPositions = new List<JrpPosition>();
        private readonly List<RectTransform> jrpRows = new List<RectTransform>();
        private readonly List<float> jrpSlots = new List<float>();
        private readonly List<Transform> jrpTransforms = new List<Transform>();
        private readonly List<UnityEngine.UI.Graphic> jrpGraphicSearch =
            new List<UnityEngine.UI.Graphic>();
        private readonly List<Transform> layerTransforms = new List<Transform>();
        private readonly Dictionary<UnityEngine.UI.Graphic, string> jrpBpmTexts =
            new Dictionary<UnityEngine.UI.Graphic, string>();
        private readonly Dictionary<Type, PropertyInfo> jrpTextProperties =
            new Dictionary<Type, PropertyInfo>();
        private readonly Queue<Pending> pending = new Queue<Pending>();
        private Pending lastPending;
        private readonly Stack<Pending> reusable = new Stack<Pending>();
        private readonly Dictionary<FFmpegEncoder.Frame, PinnedFrame> pinnedFrames =
            new Dictionary<FFmpegEncoder.Frame, PinnedFrame>();
        private bool directReadbackAvailable = true;
        private readonly FFmpegEncoder encoder;
        private readonly RenderTexture target;
        private readonly RenderTexture gameTarget;
        private RenderTexture customFrameHold;
        private bool customFrameHoldValid;
        private int customFrameRateRevision = -1;
        private double customFrameNextRefreshTime;
        private readonly int width;
        private readonly int height;
        private readonly bool replayOverlays;
        private readonly bool captureOverlays;
        private readonly HostedReplayDriver replayHost;
        private readonly scrCamera gameCamera;
        private readonly float originalZoomSize;
        private readonly Vector2 originalOffset;
        private readonly int originalPositionStateInt;
        private readonly PositionState originalPositionState;
        private readonly TextureFormat readbackFormat;
        private readonly bool overlayActive, quadActive;
        private readonly int mainMask;
        private Camera hudOverlayCamera;
        private GameObject hudOverlayObject;
        private int hudLayer;
        private int hudMask;
        private Vector3 hudOverlayPosition;
        private readonly List<LayerState> hudLayers = new List<LayerState>();
        private readonly HashSet<GameObject> hudLayerObjects = new HashSet<GameObject>();
        private Texture2D fallback;
        private RenderTexture flippedReadback;
        // Owned by the caller, which must decide the format before FFmpeg starts.
        private readonly Nv12Converter nv12;
        private bool disposed;
        private long readbackWaitTicks;
        private long readbackCopyTicks;
        private long readbackLatencyTicks;
        private long encoderBufferWaitTicks;
        private long bindCalls;
        private long bindPropertyWrites;
        private bool measuringBind;
        private readonly Dictionary<string, long> bindWritesByProperty = new Dictionary<string, long>();
        private int peakPending;
        public double BackpressureSeconds { get; private set; }
        private RenderTexture OutputTexture => hudOverlayCamera == null ? gameTarget : target;
        internal Texture PreviewTexture => OutputTexture;
        internal Camera OverlayCamera => hudOverlayCamera;
        public double EncoderBufferWaitSeconds => encoderBufferWaitTicks / (double)System.Diagnostics.Stopwatch.Frequency;
        public double ReadbackWaitSeconds => readbackWaitTicks / (double)System.Diagnostics.Stopwatch.Frequency;
        public double ReadbackCopySeconds => readbackCopyTicks / (double)System.Diagnostics.Stopwatch.Frequency;
        public double ReadbackLatencySeconds => readbackLatencyTicks / (double)System.Diagnostics.Stopwatch.Frequency;
        public int PendingReadbacks => pending.Count;
        public int PeakPendingReadbacks => peakPending;
        public long BindCalls => bindCalls;
        public long BindPropertyWrites => bindPropertyWrites;
        internal string BindWriteDetails
        {
            get
            {
                var entries = new List<string>(bindWritesByProperty.Count);
                foreach (var pair in bindWritesByProperty) entries.Add(pair.Key + "=" + pair.Value);
                return entries.Count == 0 ? "none" : string.Join(", ", entries);
            }
        }
        internal string RawFrameFormat => encoder.RawInputFormat;
        private readonly bool manualGameplay = Main.IsBatchMode
            ? Environment.GetEnvironmentVariable("ORBITRENDER_MANUAL_CAMERAS") != "0"
            : Environment.GetEnvironmentVariable("ORBITRENDER_MANUAL_CAMERAS") == "1";

        internal void RenderGameplayFrame()
        {
            if (!manualGameplay) return;
            Bind();
            foreach (var state in cameras)
                if (state.Camera != null && state.Camera != hudOverlayCamera && state.Camera.gameObject.activeInHierarchy)
                    state.Camera.Render();
        }

        private sealed class LayerState
        {
            public GameObject Object;
            public int Layer;
        }

        internal FrameCapture(FFmpegEncoder encoder, int width, int height,
            IEnumerable<Canvas> captureCanvases = null, bool showModOverlay = false, bool replayOverlays = false,
            HostedReplayDriver replayHost = null, Nv12Converter nv12 = null)
        {
            if ((encoder.RawPixelFormat == RawVideoPixelFormat.Nv12) != (nv12 != null))
                throw new ArgumentException("The encoder input does not match the frame converter.", nameof(nv12));
            this.nv12 = nv12;
            this.replayOverlays = replayOverlays;
            this.replayHost = replayHost;
            captureOverlays = showModOverlay;
            manualGameplay = manualGameplay || replayOverlays;
            this.encoder = encoder;
            this.width = width;
            this.height = height;
            readbackFormat = nv12 != null ? TextureFormat.R8
                : encoder.RawPixelFormat == RawVideoPixelFormat.Rgb24 ? TextureFormat.RGB24 : TextureFormat.RGBA32;
            gameCamera = scrCamera.instance;
            if (gameCamera == null || gameCamera.Bgcamstatic == null || gameCamera.BGcam == null || gameCamera.camobj == null)
                throw new InvalidOperationException("ADOFAI camera chain is not available.");
            originalZoomSize = gameCamera.zoomSize;
            originalOffset = gameCamera.offset;
            originalPositionStateInt = gameCamera.positionStateInt;
            originalPositionState = gameCamera.positionState;
            overlayActive = gameCamera.Overlaycam != null && gameCamera.Overlaycam.gameObject.activeSelf;
            quadActive = gameCamera.quad != null && gameCamera.quad.activeSelf;
            mainMask = gameCamera.camobj.cullingMask;
            target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32) {
                name = "OrbitRender Frame", antiAliasing = 1, useMipMap = false, autoGenerateMips = false
            };
            gameTarget = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32) {
                name = "OrbitRender Gameplay Feedback", antiAliasing = 1, useMipMap = false, autoGenerateMips = false
            };
            try
            {
                if (!target.Create()) throw new InvalidOperationException("Cannot allocate render target.");
                if (!gameTarget.Create()) throw new InvalidOperationException("Cannot allocate gameplay feedback target.");
                ClearTexture(target, Color.black);
                ClearTexture(gameTarget, Color.black);
                Add(gameCamera.Bgcamstatic); Add(gameCamera.BGcam); Add(gameCamera.camobj);
                // Overlaycam presents the already composited RT on a quad. Capturing
                // it again would feed our own output back into itself.
                if (gameCamera.Overlaycam != null) gameCamera.Overlaycam.gameObject.SetActive(false);
                if (gameCamera.quad != null) gameCamera.quad.SetActive(false);
                var captureCanvasSet = new HashSet<Canvas>();
                if (captureCanvases != null)
                    foreach (var canvas in captureCanvases)
                        if (canvas != null) captureCanvasSet.Add(canvas.rootCanvas ?? canvas);
                // Mod overlays participate only when the user enabled Mod
                // Overlay (or when a replay render forces it). In a replay the
                // host also returns the canvases of overlay and key-viewer mods.
                if (showModOverlay)
                {
                    if (replayHost != null)
                        foreach (var canvas in replayHost.CaptureCanvases())
                            if (canvas != null) captureCanvasSet.Add(canvas.rootCanvas ?? canvas);
                    // Only the host's mods get the recorded keys. Other key viewers
                    // would show nothing, or the keys pressed during the render, so
                    // a hosted replay finds mod canvases the way a normal render does.
                    bool keyViewersFollowInput = replayOverlays && replayHost == null;
                    foreach (var canvas in UnityEngine.Object.FindObjectsByType<Canvas>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                        if (IsModOverlay(canvas, keyViewersFollowInput)) captureCanvasSet.Add(canvas);
                }
                if (captureCanvasSet.Count > 0)
                    CreateHudOverlay(captureCanvasSet);
                foreach (var canvas in UnityEngine.Object.FindObjectsByType<Canvas>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                {
                    // Keep world-space level decorations; exclude editor/game HUD
                    // and third-party screen-space overlays from the three cameras.
                    // The selected HUD canvas is rendered by the separate
                    // overlay camera so filters cannot affect it.
                    if (!canvas.isRootCanvas || canvas.renderMode == RenderMode.WorldSpace) continue;
                    var captureCanvas = captureCanvasSet.Contains(canvas);
                    canvases.Add(new CanvasState {
                        Canvas = canvas,
                        Enabled = canvas.enabled,
                        Capture = captureCanvas,
                        RenderMode = canvas.renderMode,
                        WorldCamera = canvas.worldCamera,
                        PlaneDistance = canvas.planeDistance
                    });
                    if (captureCanvas)
                    {
                        ConfigureCaptureCanvas(canvas, hudOverlayCamera ?? gameCamera.camobj);
                        // Keep HUD pixels out of the persistent gameplay image
                        // used as Hall of Mirrors' next-frame input.
                        canvas.enabled = replayOverlays && canvas.enabled;
                    }
                    else canvas.enabled = false;
                }
                if (encoder.FlipInputOnGpu)
                {
                    flippedReadback = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32) {
                        name = "OrbitRender Flipped Readback", antiAliasing = 1,
                        useMipMap = false, autoGenerateMips = false
                    };
                    if (!flippedReadback.Create())
                        throw new InvalidOperationException("Cannot allocate the flipped readback target.");
                    Main.Entry.Logger.Log("[Render] Vertical flip: GPU readback target.");
                }
                if (!SystemInfo.supportsAsyncGPUReadback)
                    fallback = new Texture2D(width,
                        nv12 != null ? Nv12Converter.PackedHeight(height) : height, readbackFormat, false);
                Bind();
            }
            catch { Dispose(); throw; }
        }
        private static bool IsModOverlay(Canvas canvas, bool replayOverlays)
        {
            if (canvas == null || !canvas.isRootCanvas || canvas.renderMode == RenderMode.WorldSpace) return false;
            var root = canvas.gameObject;
            if (root.scene.name != "DontDestroyOnLoad") return false;
            if (TUFReplayRenderer.Replay.OverlayAssemblyDiscovery.IsControlCanvas(canvas)) return false;
            foreach (var component in root.GetComponentsInChildren<MonoBehaviour>(true))
                if (component != null && (component.GetType().Assembly.GetName().Name == "RainingKeys"
                    || component.GetType().FullName == "AdofaiTweaks.Tweaks.KeyViewer.KeyViewer") && !replayOverlays) return false;
            var name = root.name;
            if (replayOverlays) return name.IndexOf("OrbitRender", StringComparison.OrdinalIgnoreCase) < 0;
            return name.IndexOf("keyviewer", StringComparison.OrdinalIgnoreCase) < 0
                && name.IndexOf("key viewer", StringComparison.OrdinalIgnoreCase) < 0
                && name.IndexOf("rainingkeys", StringComparison.OrdinalIgnoreCase) < 0
                && name.IndexOf("raining keys", StringComparison.OrdinalIgnoreCase) < 0
                && name.IndexOf("OrbitRender", StringComparison.OrdinalIgnoreCase) < 0;
        }

        private void Add(Camera camera)
        {
            if (cameras.Exists(s => s.Camera == camera)) return;
            cameras.Add(new CameraState {
                Camera = camera,
                Target = camera.targetTexture,
                CullingMask = camera.cullingMask,
                ClearFlags = camera.clearFlags,
                BackgroundColor = camera.backgroundColor,
                Depth = camera.depth,
                Aspect = camera.aspect,
                Enabled = camera.enabled,
                Orthographic = camera.orthographic,
                OrthographicSize = camera.orthographicSize,
                Position = camera.transform.position,
                Rotation = camera.transform.rotation
            });
        }

        private void ConfigureCaptureCanvas(Canvas canvas, Camera renderCamera)
        {
            var planeDistance = Mathf.Max(renderCamera.nearClipPlane + 0.01f, 1f);
            if (canvas.renderMode != RenderMode.ScreenSpaceCamera)
            {
                canvas.renderMode = RenderMode.ScreenSpaceCamera;
                RecordBindWrite("canvas.renderMode");
            }
            if (canvas.worldCamera != renderCamera)
            {
                canvas.worldCamera = renderCamera;
                RecordBindWrite("canvas.worldCamera");
            }
            if (!Mathf.Approximately(canvas.planeDistance, planeDistance))
            {
                canvas.planeDistance = planeDistance;
                RecordBindWrite("canvas.planeDistance");
            }
            var canvasLayerMask = 1 << canvas.gameObject.layer;
            if ((renderCamera.cullingMask & canvasLayerMask) == 0)
            {
                renderCamera.cullingMask |= canvasLayerMask;
                RecordBindWrite("canvas.cameraMask");
            }
        }

        private static void ClearTexture(RenderTexture texture, Color color)
        {
            var previous = RenderTexture.active;
            try
            {
                RenderTexture.active = texture;
                GL.Clear(true, true, color);
            }
            finally { RenderTexture.active = previous; }
        }

        private void CreateHudOverlay(IEnumerable<Canvas> captureCanvases)
        {
            hudLayer = FindUnusedLayer();
            hudMask = 1 << hudLayer;
            // Every selected root canvas belongs to the HUD. Leaving a
            // countdown canvas on a gameplay layer lets Hall of Mirrors retain
            // it through the background camera.
            foreach (var canvas in captureCanvases)
                if (canvas != null) AssignLayerRecursively(canvas.gameObject);

            // Keep every HUD graphic out of the source that level filters
            // process. The overlay camera composites it after the gameplay
            // cameras have finished rendering.
            foreach (var state in cameras)
                if (state.Camera != null) state.Camera.cullingMask &= ~hudMask;

            hudOverlayObject = new GameObject("OrbitRender HUD Overlay Camera");
            hudOverlayObject.hideFlags = HideFlags.HideAndDontSave;
            hudOverlayCamera = hudOverlayObject.AddComponent<Camera>();
            hudOverlayCamera.CopyFrom(gameCamera.camobj);
            hudOverlayPosition = gameCamera.camobj.transform.position;
            hudOverlayCamera.transform.SetPositionAndRotation(hudOverlayPosition, Quaternion.identity);
            hudOverlayCamera.aspect = width / (float)height;
            hudOverlayCamera.clearFlags = CameraClearFlags.Depth;
            hudOverlayCamera.cullingMask = hudMask;
            hudOverlayCamera.targetTexture = target;
            // Render the HUD manually after the gameplay camera chain has
            // finished. This keeps camera image effects from sampling the HUD
            // even if Unity changes the automatic camera render order.
            hudOverlayCamera.enabled = false;
            Add(hudOverlayCamera);
            SyncHudOverlayCamera();
        }

        private static int FindUnusedLayer()
        {
            var used = new bool[32];
            foreach (var transform in UnityEngine.Object.FindObjectsByType<Transform>(FindObjectsSortMode.None))
                used[transform.gameObject.layer] = true;
            for (var layer = 31; layer >= 0; layer--)
                if (!used[layer]) return layer;
            throw new InvalidOperationException("No unused Unity layer is available for the HUD overlay.");
        }

        private void AssignLayerRecursively(GameObject root)
        {
            if (root == null) return;
            layerTransforms.Clear();
            root.GetComponentsInChildren(true, layerTransforms);
            foreach (var child in layerTransforms)
            {
                var gameObject = child.gameObject;
                if (hudLayerObjects.Add(gameObject))
                    hudLayers.Add(new LayerState { Object = gameObject, Layer = gameObject.layer });
                if (gameObject.layer != hudLayer) gameObject.layer = hudLayer;
            }
        }

        private void SyncHudOverlayCamera()
        {
            if (hudOverlayCamera == null || gameCamera == null || gameCamera.camobj == null) return;
            // Keep the HUD projection fixed. Copying the gameplay camera every
            // frame makes zoom, movement, and Hall of Mirrors state leak into
            // screen-space text even though it is on a separate layer.
            if (hudOverlayCamera.transform.position != hudOverlayPosition
                || hudOverlayCamera.transform.rotation != Quaternion.identity)
            {
                hudOverlayCamera.transform.SetPositionAndRotation(hudOverlayPosition, Quaternion.identity);
                RecordBindWrite("hud.transform");
            }
            var targetAspect = width / (float)height;
            if (!Mathf.Approximately(hudOverlayCamera.aspect, targetAspect))
            {
                hudOverlayCamera.aspect = targetAspect;
                RecordBindWrite("hud.aspect");
            }
            if (hudOverlayCamera.clearFlags != CameraClearFlags.Depth)
            {
                hudOverlayCamera.clearFlags = CameraClearFlags.Depth;
                RecordBindWrite("hud.clearFlags");
            }
            if (hudOverlayCamera.cullingMask != hudMask)
            {
                hudOverlayCamera.cullingMask = hudMask;
                RecordBindWrite("hud.cullingMask");
            }
            if (hudOverlayCamera.targetTexture != target)
            {
                hudOverlayCamera.targetTexture = target;
                RecordBindWrite("hud.targetTexture");
            }
            if (hudOverlayCamera.enabled)
            {
                hudOverlayCamera.enabled = false;
                RecordBindWrite("hud.enabled");
            }
        }

        public void Bind()
        {
            bindCalls++;
            measuringBind = true;
            try
            {
                if (gameCamera.Overlaycam != null && gameCamera.Overlaycam.gameObject.activeSelf)
                {
                    gameCamera.Overlaycam.gameObject.SetActive(false);
                    RecordBindWrite("game.overlayActive");
                }
                if (gameCamera.quad != null && gameCamera.quad.activeSelf)
                {
                    gameCamera.quad.SetActive(false);
                    RecordBindWrite("game.quadActive");
                }
                foreach (var state in canvases)
                {
                    if (state.Canvas == null) continue;
                    if (state.Capture)
                    {
                        AssignLayerRecursively(state.Canvas.gameObject);
                        ConfigureCaptureCanvas(state.Canvas, hudOverlayCamera ?? gameCamera.camobj);
                    }
                    if (state.Canvas.enabled && (!replayOverlays || !state.Capture))
                    {
                        state.Canvas.enabled = false;
                        RecordBindWrite("canvas.enabled");
                    }
                }
                foreach (var state in cameras)
                {
                    if (state.Camera == null) throw new InvalidOperationException("A render camera was destroyed.");
                    // Keep the gameplay cameras on their persistent feedback
                    // texture. RendererController calls Bind from its last
                    // LateUpdate, immediately before Unity's normal camera pass.
                    var cameraTarget = state.Camera == hudOverlayCamera ? target : gameTarget;
                    if (state.Camera.targetTexture != cameraTarget)
                    {
                        state.Camera.targetTexture = cameraTarget;
                        RecordBindWrite("camera.targetTexture");
                    }
                    if (state.Camera != hudOverlayCamera)
                    {
                        var gameplayMask = state.Camera.cullingMask & ~hudMask;
                        if (state.Camera.cullingMask != gameplayMask)
                        {
                            state.Camera.cullingMask = gameplayMask;
                            RecordBindWrite("camera.cullingMask");
                        }
                    }
                    var targetAspect = width / (float)height;
                    if (!Mathf.Approximately(state.Camera.aspect, targetAspect))
                    {
                        state.Camera.aspect = targetAspect;
                        RecordBindWrite("camera.aspect");
                    }
                    // Camera.Render ignored the component's enabled flag on the old
                    // manual path; keep that behavior while using the automatic pass.
                    if (state.Camera != hudOverlayCamera && state.Camera.enabled == manualGameplay)
                    {
                        state.Camera.enabled = !manualGameplay;
                        RecordBindWrite("camera.enabled");
                    }
                }
                SyncHudOverlayCamera();
            }
            finally
            {
                measuringBind = false;
            }
        }

        private void RecordBindWrite(string property)
        {
            if (!measuringBind) return;
            bindPropertyWrites++;
            bindWritesByProperty.TryGetValue(property, out var count);
            bindWritesByProperty[property] = count + 1;
        }

        private static bool IsExcludedJrpElement(Transform element)
        {
            if (element == null || element.parent == null) return false;
            var parent = element.parent;
            if (parent.name == "JipperResourcePack Overlay")
                return element.name == "Combo" || element.name == "Judgement"
                    || element.name == "Attempt" || element.name == "TimingScale";
            if (parent.name != "Main" || parent.parent == null
                || parent.parent.name != "JipperResourcePack Overlay") return false;
            switch (element.name)
            {
                case "Best": case "Checkpoint": case "Timing": case "AvgTiming":
                case "XScore": case "PotentialXScore": case "Death": case "State":
                case "XAccuracy": case "PotentialXAccuracy": case "Accuracy": case "PotentialAccuracy":
                    return true;
                default: return false;
            }
        }

        private void HideExcludedJrpGraphics(IEnumerable<CanvasState> states,
            List<UnityEngine.UI.Graphic> hidden)
        {
            hidden.Clear();
            foreach (var state in states)
            {
                if (!state.Capture || state.Canvas == null || state.Canvas.name != "JipperResourcePack Overlay") continue;
                jrpTransforms.Clear();
                state.Canvas.GetComponentsInChildren(true, jrpTransforms);
                foreach (var transform in jrpTransforms)
                {
                    if (!IsExcludedJrpElement(transform)) continue;
                    jrpGraphicSearch.Clear();
                    transform.GetComponentsInChildren(true, jrpGraphicSearch);
                    foreach (var graphic in jrpGraphicSearch)
                    {
                        if (!graphic.enabled) continue;
                        graphic.enabled = false;
                        hidden.Add(graphic);
                    }
                }
            }
        }

        private sealed class JrpPosition
        {
            internal RectTransform Transform;
            internal Vector2 Position;
        }

        private void CompactJrpStatus(IEnumerable<CanvasState> states, List<JrpPosition> moved)
        {
            moved.Clear();
            foreach (var state in states)
            {
                if (!state.Capture || state.Canvas == null || state.Canvas.name != "JipperResourcePack Overlay") continue;
                var main = state.Canvas.transform.Find("Main");
                if (main == null) continue;
                jrpRows.Clear();
                jrpSlots.Clear();
                foreach (Transform child in main)
                {
                    var rect = child as RectTransform;
                    var graphic = child.GetComponent<UnityEngine.UI.Graphic>();
                    if (rect != null && child.gameObject.activeInHierarchy && graphic != null && graphic.enabled)
                        jrpRows.Add(rect);
                }
                jrpRows.Sort((a, b) => b.anchoredPosition.y.CompareTo(a.anchoredPosition.y));
                foreach (var row in jrpRows) jrpSlots.Add(row.anchoredPosition.y);
                var next = 0;
                foreach (var row in jrpRows)
                {
                    if (IsExcludedJrpElement(row)) continue;
                    var position = row.anchoredPosition;
                    var y = jrpSlots[next++];
                    if (Mathf.Approximately(position.y, y)) continue;
                    moved.Add(new JrpPosition { Transform = row, Position = position });
                    row.anchoredPosition = new Vector2(position.x, y);
                }
            }
        }

        private PropertyInfo GetJrpTextProperty(Type type)
        {
            if (!jrpTextProperties.TryGetValue(type, out var property))
            {
                property = type.GetProperty("text");
                jrpTextProperties.Add(type, property);
            }
            return property;
        }

        private void RenderOutputFrame()
        {
            // Hall of Mirrors intentionally feeds prior gameplay frames back
            // into its cameras. Keep that persistent image separate from the
            // HUD so prior HUD pixels cannot enter the next filter pass.
            if (hudOverlayCamera == null) return;
            Graphics.Blit(gameTarget, target);

            SyncHudOverlayCamera();
            foreach (var state in canvases)
            {
                if (!state.Capture || state.Canvas == null) continue;
                ConfigureCaptureCanvas(state.Canvas, hudOverlayCamera);
                // Replay HUD visibility belongs to the game and may change
                // during play; the saved state is only for restoration.
                if (!replayOverlays && state.Enabled) state.Canvas.enabled = true;
            }
            jrpPositions.Clear();
            hiddenJrpGraphics.Clear();
            jrpBpmTexts.Clear();
            if (!replayOverlays)
            {
                CompactJrpStatus(canvases, jrpPositions);
                HideExcludedJrpGraphics(canvases, hiddenJrpGraphics);
            }
            foreach (var state in canvases)
            {
                if (replayOverlays) continue;
                if (!state.Capture || state.Canvas == null || state.Canvas.name != "JipperResourcePack Overlay") continue;
                jrpGraphicSearch.Clear();
                state.Canvas.GetComponentsInChildren(true, jrpGraphicSearch);
                foreach (var text in jrpGraphicSearch)
                {
                    var property = GetJrpTextProperty(text.GetType());
                    if (property == null || property.PropertyType != typeof(string) || !property.CanRead || !property.CanWrite) continue;
                    var value = property.GetValue(text, null) as string;
                    if (string.IsNullOrEmpty(value) || !value.Contains("TBPM |") || !value.Contains("CBPM |")) continue;
                    var kps = value.IndexOf("\n<color=white>KPS |", StringComparison.Ordinal);
                    if (kps < 0) continue;
                    jrpBpmTexts.Add(text, value);
                    property.SetValue(text, value.Substring(0, kps), null);
                }
            }
            if (captureOverlays) replayHost?.BeforeCapture();
            try
            {
                if (replayOverlays)
                {
                    Canvas.ForceUpdateCanvases();
                    foreach (var state in canvases)
                        if (state.Capture && state.Canvas != null) AssignLayerRecursively(state.Canvas.gameObject);
                }
                hudOverlayCamera.Render();
            }
            finally
            {
                if (captureOverlays) replayHost?.AfterCapture();
                foreach (var pair in jrpBpmTexts)
                    if (pair.Key != null) GetJrpTextProperty(pair.Key.GetType())?.SetValue(pair.Key, pair.Value, null);
                foreach (var position in jrpPositions)
                    if (position.Transform != null) position.Transform.anchoredPosition = position.Position;
                foreach (var graphic in hiddenJrpGraphics)
                    if (graphic != null) graphic.enabled = true;
                foreach (var state in canvases)
                    if (!replayOverlays && state.Capture && state.Canvas != null) state.Canvas.enabled = false;
            }
        }

        public void Capture(long index)
        {
            // Capture runs after WaitForEndOfFrame. Copy the completed gameplay
            // feedback image, then composite the isolated HUD before readback.
            RenderOutputFrame();
            Drain(false);
            lastPending = null;
            var source = SelectCaptureSource();
            if (nv12 != null) source = nv12.Convert(source);
            else if (flippedReadback != null)
            {
                Graphics.Blit(source, flippedReadback, new Vector2(1f, -1f), new Vector2(0f, 1f));
                source = flippedReadback;
            }
            if (!encoder.TryRent(out var buffer))
            {
                long waitStart = System.Diagnostics.Stopwatch.GetTimestamp();
                // Never yield a Unity frame under backpressure: that would advance
                // tweens/particles while the song clock and output frame stand still.
                // Release only the oldest readback. Later requests can remain
                // in flight while the writer returns the next free buffer.
                Drain(true, 1);
                var rentStart = System.Diagnostics.Stopwatch.GetTimestamp();
                buffer = encoder.Rent();
                encoderBufferWaitTicks += System.Diagnostics.Stopwatch.GetTimestamp() - rentStart;
                BackpressureSeconds += (System.Diagnostics.Stopwatch.GetTimestamp() - waitStart)
                    / (double)System.Diagnostics.Stopwatch.Frequency;
            }
            buffer.Index = index;
            buffer.RepeatCount = 1;
            if (fallback != null)
            {
                var previous = RenderTexture.active;
                try
                {
                    RenderTexture.active = source;
                    fallback.ReadPixels(new Rect(0, 0, fallback.width, fallback.height), 0, 0, false);
                    fallback.GetRawTextureData<byte>().CopyTo(buffer.Bytes);
                }
                finally { RenderTexture.active = previous; }
                encoder.Submit(buffer);
                return;
            }
            var frame = reusable.Count > 0 ? reusable.Pop() : new Pending();
            frame.Reset(buffer, System.Diagnostics.Stopwatch.GetTimestamp());
            // Read directly into the encoder's pinned buffer when supported.
            // The callback-copy path remains available for other backends.
            if (directReadbackAvailable)
            {
                try
                {
                    if (!pinnedFrames.TryGetValue(buffer, out var pinned))
                    {
                        pinned = new PinnedFrame(buffer.Bytes);
                        pinnedFrames.Add(buffer, pinned);
                    }
                    frame.Direct = true;
                    frame.Request = AsyncGPUReadback.RequestIntoNativeArray(
                        ref pinned.Data, source, 0, readbackFormat, frame.Complete);
                    if (frame.Request.hasError)
                        throw new InvalidOperationException("Direct GPU readback request was rejected.");
                }
                catch (Exception ex)
                {
                    frame.Direct = false;
                    directReadbackAvailable = false;
                    Main.Entry.Logger.Log("[Encoder] Direct GPU readback unavailable; using copy path: " + ex.Message);
                }
            }
            if (!frame.Direct)
                frame.Request = AsyncGPUReadback.Request(source, 0, readbackFormat, frame.Complete);
            pending.Enqueue(frame);
            lastPending = frame;
            if (pending.Count > peakPending) peakPending = pending.Count;
        }
        public bool TryRepeat(long index)
        {
            var frame = lastPending?.Frame;
            if (frame == null || frame.Index + frame.RepeatCount != index) return false;
            checked { frame.RepeatCount++; }
            return true;
        }

        private RenderTexture SelectCaptureSource()
        {
            if (!FrameRateEventPatch.Enabled || FrameRateEventPatch.FrameRate <= 0f)
            {
                customFrameHoldValid = false;
                customFrameRateRevision = FrameRateEventPatch.Revision;
                return OutputTexture;
            }

            if (customFrameHold == null)
            {
                customFrameHold = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32) {
                    name = "OrbitRender Custom FPS Hold", antiAliasing = 1,
                    useMipMap = false, autoGenerateMips = false
                };
                if (!customFrameHold.Create())
                    throw new InvalidOperationException("Cannot allocate the custom frame-rate hold target.");
            }

            var clock = RendererController.Instance != null ? RendererController.Instance.Clock : null;
            var now = clock != null ? clock.Time : Time.timeAsDouble;
            if (customFrameRateRevision != FrameRateEventPatch.Revision)
            {
                customFrameRateRevision = FrameRateEventPatch.Revision;
                customFrameHoldValid = false;
                customFrameNextRefreshTime = now;
            }

            if (!customFrameHoldValid || now + 0.0000001 >= customFrameNextRefreshTime)
            {
                Graphics.Blit(OutputTexture, customFrameHold);
                customFrameHoldValid = true;
                var interval = 1.0 / FrameRateEventPatch.FrameRate;
                customFrameNextRefreshTime = Math.Max(customFrameNextRefreshTime, now) + interval;
                while (customFrameNextRefreshTime <= now + 0.0000001)
                    customFrameNextRefreshTime += interval;
            }
            return customFrameHold;
        }
        public void Drain(bool wait, int maxFrames = int.MaxValue)
        {
            while (pending.Count > 0 && maxFrames-- > 0)
            {
                var frame = pending.Peek();
                if (!frame.Ready && wait)
                {
                    var waitStart = System.Diagnostics.Stopwatch.GetTimestamp();
                    frame.Request.WaitForCompletion();
                    frame.Complete(frame.Request);
                    readbackWaitTicks += System.Diagnostics.Stopwatch.GetTimestamp() - waitStart;
                }
                if (!frame.Ready) break;
                if (frame.Error != null) throw new InvalidOperationException("Capture failed.", frame.Error);
                readbackCopyTicks += frame.CopyTicks;
                readbackLatencyTicks += frame.CompletedAt - frame.SubmittedAt;
                encoder.Submit(frame.Frame);
                pending.Dequeue();
                if (lastPending == frame) lastPending = null;
                reusable.Push(frame);
            }
        }
        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            // Readbacks must release the texture before it can be destroyed, even
            // when encoder failure/cancellation means their frames are discarded.
            foreach (var frame in pending) if (!frame.Ready) frame.Request.WaitForCompletion();
            pending.Clear();
            lastPending = null;
            foreach (var pinned in pinnedFrames.Values) pinned.Dispose();
            pinnedFrames.Clear();
            foreach (var state in cameras) if (state.Camera != null) {
                state.Camera.targetTexture = state.Target;
                state.Camera.cullingMask = state.CullingMask;
                state.Camera.clearFlags = state.ClearFlags;
                state.Camera.backgroundColor = state.BackgroundColor;
                state.Camera.depth = state.Depth;
                state.Camera.aspect = state.Aspect;
                state.Camera.enabled = state.Enabled;
                state.Camera.orthographic = state.Orthographic;
                state.Camera.orthographicSize = state.OrthographicSize;
                state.Camera.transform.SetPositionAndRotation(state.Position, state.Rotation);
            }
            // PrepareRenderCamera changes scrCamera's source state as well as
            // the Camera components. Restore both so the editor resumes with
            // exactly the same view after rendering.
            if (gameCamera != null) {
                gameCamera.zoomSize = originalZoomSize;
                gameCamera.offset = originalOffset;
                gameCamera.positionStateInt = originalPositionStateInt;
                gameCamera.positionState = originalPositionState;
            }
            foreach (var state in canvases) if (state.Canvas != null) {
                state.Canvas.renderMode = state.RenderMode;
                state.Canvas.worldCamera = state.WorldCamera;
                state.Canvas.planeDistance = state.PlaneDistance;
                state.Canvas.enabled = state.Enabled;
            }
            for (var i = 0; i < hudLayers.Count; i++)
            {
                var state = hudLayers[i];
                if (state.Object != null) state.Object.layer = state.Layer;
            }
            if (gameCamera != null) {
                if (gameCamera.camobj != null) gameCamera.camobj.cullingMask = mainMask;
                if (gameCamera.Overlaycam != null) gameCamera.Overlaycam.gameObject.SetActive(overlayActive);
                if (gameCamera.quad != null) gameCamera.quad.SetActive(quadActive);
            }
            if (hudOverlayObject != null) UnityEngine.Object.Destroy(hudOverlayObject);
            hudLayers.Clear();
            hudLayerObjects.Clear();
            if (fallback != null) UnityEngine.Object.Destroy(fallback);
            if (flippedReadback != null) { flippedReadback.Release(); UnityEngine.Object.Destroy(flippedReadback); }
            if (customFrameHold != null) { customFrameHold.Release(); UnityEngine.Object.Destroy(customFrameHold); }
            if (gameTarget != null) { gameTarget.Release(); UnityEngine.Object.Destroy(gameTarget); }
            if (target != null) { target.Release(); UnityEngine.Object.Destroy(target); }
        }
    }
}
