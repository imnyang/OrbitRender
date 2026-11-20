using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using OneJS;
using OrbitRender.Renderer;
using Puerts;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace OrbitRender.UI
{
    internal static class OneJsOverlay
    {
        private static OneJsOverlayHost current;
        internal static bool IsOpen => current != null;
        internal static bool BlocksInput => current != null && current.BlocksInput;
        internal static bool BlocksPointer => current != null && current.BlocksPointer;

        internal static bool TryOpen(scnEditor editor)
        {
            if (Main.IsBatchMode) return false;
            Close();
            GameObject root = null;
            try
            {
                if (!Application.unityVersion.StartsWith("6000.3.", StringComparison.Ordinal))
                    throw new NotSupportedException("The bundled OneJS stylesheet runtime requires Unity 6000.3.");
                var directory = Path.Combine(Main.Entry.Path, "onejs");
                OneJsNative.Load(directory);
                root = new GameObject("OrbitRender.OneJS");
                root.SetActive(false);
                Object.DontDestroyOnLoad(root);
                var host = root.AddComponent<OneJsOverlayHost>();
                host.Initialize(directory, editor);
                current = host;
                editor.ShowFileActionsPanel(false);
                return true;
            }
            catch (Exception error)
            {
                if (root != null)
                {
                    var failedHost = root.GetComponent<OneJsOverlayHost>();
                    if (failedHost != null) failedHost.Shutdown();
                    else Object.Destroy(root);
                }
                Main.Entry.Logger.Error("[OneJS] Overlay initialization failed: " + error);
                NoticeModal.Open("OneJS 오버레이를 열지 못했습니다.\n\n" + error.GetBaseException().Message, true);
                return false;
            }
        }

        internal static void Close()
        {
            var host = current;
            current = null;
            if (host != null) host.Shutdown();
        }

        internal static void Released(OneJsOverlayHost host)
        {
            if (ReferenceEquals(current, host)) current = null;
        }

        internal static void Dispose()
        {
            Close();
            OrbitRender.OneJsRuntime.OverlayAssets.Release();
        }
    }

    // Public methods are the narrow C# API exposed to the local OneJS bundle.
    public sealed class OneJsOverlayHost : MonoBehaviour
    {
        private ScriptEngine engine;
        private PanelSettings panel;
        private TextAsset preload;
        private scnEditor editor;
        private bool loaded, closePending, shuttingDown;
        private Exception failure;
        private RenderRequestOptions renderPending;
        private ExportOverlaySession session;
        private bool queuePending;
        private string recoveryPending;
        private int openedFrame;
        private OrbitRender.OneJsRuntime.OverlayInput input;

        private Vector2 PointerPosition => engine?.UIDocument?.rootVisualElement?.panel == null ? Vector2.zero
            : RuntimePanelUtils.ScreenToPanel(engine.UIDocument.rootVisualElement.panel, new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y));
        internal bool BlocksPointer => input != null && input.BlocksPointer(PointerPosition);
        internal bool BlocksInput => input != null && (input.BlocksInput(PointerPosition,
            Input.GetMouseButtonDown(0) || Input.GetMouseButtonDown(1) || Input.GetMouseButtonDown(2))
            || Input.GetKeyDown(KeyCode.Escape) || Main.Settings.IsExportHotkeyDown());

        internal void Initialize(string directory, scnEditor owner)
        {
            editor = owner;
            openedFrame = Time.frameCount;
            var bundlePath = Path.Combine(directory, "assets", OneJsNative.Platform, "ui.bundle");
            panel = OrbitRender.OneJsRuntime.OverlayAssets.CreatePanel(bundlePath);
            panel.targetTexture = null;
            panel.sortingOrder = 32760;
            var document = gameObject.AddComponent<UIDocument>();
            document.panelSettings = panel;
            document.sortingOrder = 32760;
            engine = gameObject.AddComponent<ScriptEngine>();
            engine.playerWorkingDirInfo = new PlayerWorkingDirInfo {
                baseDir = PlayerWorkingDirInfo.PlayerBaseDir.AppPath, relativePath = Path.GetFullPath(directory)
            };
            preload = OrbitRender.OneJsRuntime.RuntimeSupport.CreateTextAsset(Embedded("onejs/builtin.js"));
            engine.preloads = new[] { preload };
            engine.styleSheets = new StyleSheet[0];
            engine.globalObjects = new[] { new ObjectMappingPair(this, "orbitRender") };
            engine.dtsGenerator = new DTSGenerator { assemblies = new[] { "UnityEngine.UIElementsModule" } };
            engine.miscSettings = new MiscSettings();
            engine.SetJsEnvLoader(new OneJsModuleLoader(directory));
            session = new ExportOverlaySession(editor, options => renderPending = options,
                () => queuePending = true, file => recoveryPending = file);
            var script = File.ReadAllText(Path.Combine(directory, "app.js"));
            engine.OnPostInit += environment => {
                environment.Eval(script, "OrbitRender/app.js");
                input = new OrbitRender.OneJsRuntime.OverlayInput(document.rootVisualElement);
                loaded = true;
            };
            engine.OnError += error => { failure = error; Main.Entry.Logger.Error("[OneJS] " + error); };
            engine.OnDispose += () => {
                input?.Dispose();
                if (!loaded) return;
                try { engine.Eval("if (typeof document !== 'undefined') { document._doc.clearCache(); document.clearRuntimeStyleSheets(); }"); }
                catch (Exception error) { Main.Entry.Logger.Error("[OneJS] Stylesheet cleanup: " + error.Message); }
            };
            gameObject.SetActive(true);
            if (!loaded) throw new InvalidOperationException("OneJS did not finish initializing the overlay.");
            Main.Entry.Logger.Log("[OneJS] In-game export overlay ready.");
        }

        public string GetView()
        {
            RequireMainThread();
            return session.Read();
        }

        public string Dispatch(string json)
        {
            RequireMainThread();
            if (shuttingDown || renderPending != null || queuePending || recoveryPending != null) return session.Read();
            return session.Dispatch(json);
        }

        public void Close() { RequireMainThread(); closePending = true; }

        private static void RequireMainThread()
        {
            if (!Main.IsMainThread || !Main.Enabled || Main.Settings == null)
                throw new InvalidOperationException("OrbitRender UI is unavailable.");
        }

        private void Update()
        {
            if (shuttingDown) return;
            if (!Main.Enabled || !Main.IsEditorScene || editor == null) { OneJsOverlay.Close(); return; }
            if (failure != null)
            {
                OneJsOverlay.Close();
                NoticeModal.Open("OneJS 오버레이 실행 중 오류가 발생했습니다.\n\n" + failure.GetBaseException().Message, true);
                return;
            }
            if (renderPending != null)
            {
                var options = renderPending;
                renderPending = null;
                OneJsOverlay.Close();
                RendererController.Instance?.StartRender(options);
                return;
            }
            if (queuePending || recoveryPending != null)
            {
                var recovery = recoveryPending;
                OneJsOverlay.Close();
                if (recovery != null) RendererController.Instance?.RetryAudioMux(recovery);
                else RendererController.Instance?.StartRenderQueue();
                return;
            }
            if (closePending || (Time.frameCount > openedFrame && (Input.GetKeyDown(KeyCode.Escape) || Main.Settings.IsExportHotkeyDown())))
                OneJsOverlay.Close();
        }

        internal void Shutdown()
        {
            if (shuttingDown) return;
            shuttingDown = true;
            input?.Dispose();
            session?.Dispose();
            // Deactivate before destruction so the invisible panel cannot retain focus.
            gameObject.SetActive(false);
            Object.Destroy(gameObject);
        }

        private void OnDestroy()
        {
            input?.Dispose();
            if (!shuttingDown) { shuttingDown = true; session?.Dispose(); }
            OneJsOverlay.Released(this);
            if (panel != null) Object.Destroy(panel);
            if (preload != null) Object.Destroy(preload);
        }

        internal static string Embedded(string name)
        {
            using (var stream = typeof(ScriptEngine).Assembly.GetManifestResourceStream(name))
            {
                if (stream == null) throw new FileNotFoundException("OneJS embedded resource: " + name);
                using (var reader = new StreamReader(stream)) return reader.ReadToEnd();
            }
        }

    }

    internal sealed class OneJsModuleLoader : ILoader, IModuleChecker
    {
        private readonly string directory;
        internal OneJsModuleLoader(string directory) { this.directory = directory; }
        public bool IsESM(string path) => path.EndsWith(".mjs", StringComparison.Ordinal);
        public bool FileExists(string path) => path.StartsWith("puerts/", StringComparison.Ordinal)
            ? typeof(ScriptEngine).Assembly.GetManifestResourceNames().Contains(path) : File.Exists(Resolve(path));
        public string ReadFile(string path, out string debugpath)
        {
            debugpath = path;
            return path.StartsWith("puerts/", StringComparison.Ordinal) ? OneJsOverlayHost.Embedded(path) : File.ReadAllText(Resolve(path));
        }
        private string Resolve(string path)
        {
            var fullPath = Path.GetFullPath(Path.Combine(directory, path));
            if (!fullPath.StartsWith(Path.GetFullPath(directory) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new IOException("OneJS module is outside its working directory.");
            return fullPath;
        }
    }

    internal static class OneJsNative
    {
        private static IntPtr library;
        internal static string Platform => Application.platform == RuntimePlatform.WindowsPlayer ? "windows-x64"
            : Application.platform == RuntimePlatform.LinuxPlayer ? "linux-x64" : "macos";
        internal static void Load(string directory)
        {
            if (library != IntPtr.Zero) return;
            var name = Platform == "windows-x64" ? "puerts.dll" : Platform == "linux-x64" ? "libpuerts.so" : "puerts.bundle";
            var path = Path.GetFullPath(Path.Combine(directory, "native", Platform, name));
            if (!File.Exists(path)) throw new FileNotFoundException("OneJS native runtime is missing.", path);
            library = Platform == "windows-x64" ? LoadLibraryEx(path, IntPtr.Zero, 8)
                : Platform == "linux-x64" ? LinuxOpen(path, 258) : MacOpen(path, 2);
            if (library == IntPtr.Zero) throw new InvalidOperationException("Could not load OneJS native runtime: " + path);
        }
        // Mono keeps native P/Invoke entry points cached; retain this handle until process exit.
        [DllImport("kernel32", EntryPoint = "LoadLibraryExW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);
        [DllImport("libdl.so.2", EntryPoint = "dlopen")] private static extern IntPtr LinuxOpen(string path, int flags);
        [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "dlopen")] private static extern IntPtr MacOpen(string path, int flags);
    }
}
