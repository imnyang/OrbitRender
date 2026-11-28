using System;
using System.Collections;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.Video;
using OrbitRender.Patches;
using OrbitRender.Core;
using OrbitRender.Core.Formats;
using OrbitRender.Core.Settings;
using OrbitRender.Ipc.Generated;
using OrbitRender.Render.Capture;
using OrbitRender.Render.Diagnostics;
using OrbitRender.Render.Encoders;
using OrbitRender.Render.Hosting;
using OrbitRender.Render.Jobs;
using OrbitRender.Render.Recovery;
using OrbitRender.Render.State;
using OrbitRender.Renderer;
using TUFReplayRenderer.Replay;

namespace OrbitRender.Render.Controller
{
    public sealed partial class RendererController
    {
        internal int? RandomSeedForRun { get; private set; }
        private UnityEngine.Random.State? previousRandomState;

        // While the background finish runs, the game draws its progress at this rate.
        private const int FinishFrameRate = 30;
        private const float FinishPollSeconds = 0.1f;
        private BackgroundFinish backgroundFinish;

        /// <summary>How far the background finish's current stage is, 0 to 1; null when it cannot tell.</summary>
        internal double? FinishingProgress => backgroundFinish?.Progress;

        /// <summary>The background finish's stage for RPC clients, or null outside it.</summary>
        internal string FinishingStageName
        {
            get
            {
                var finish = backgroundFinish;
                if (finish == null) return null;
                switch (finish.Stage)
                {
                    case FinishStage.Encoding: return "encoding";
                    case FinishStage.Audio: return "audio";
                    case FinishStage.Overlays: return "overlays";
                    default: return "composing";
                }
            }
        }

        private void ShowFinishProgress()
        {
            var finish = backgroundFinish;
            if (finish == null) return;
            var progress = finish.Progress;
            switch (finish.Stage)
            {
                case FinishStage.Encoding: Message = Localization.Format("finalizing-container", profile.ContainerExtension.TrimStart('.').ToUpperInvariant()); break;
                case FinishStage.Audio: Message = Localization.Get("finishing-audio"); break;
                case FinishStage.Overlays: Message = Localization.Get("finishing-overlays"); break;
                default: Message = Localization.Get("finishing-composing"); break;
            }
            ProgressPercentText = progress.HasValue
                ? Localization.FormatWithCurrentCulture("progress-percent", progress.Value * 100.0)
                : string.Empty;
            // The render's ETA ended with the last frame; the finish has no estimate, only its time so far.
            EtaText = Localization.FormatWithCurrentCulture("finishing-elapsed", FormatDuration(finish.ElapsedSeconds));
            // Keeps the progress window up; ShowToast would also post a game notification.
            ToastText = Message;
            toastUntil = Time.unscaledTime + 1.0f;
        }

        private void StopBackgroundFinish()
        {
            var finish = backgroundFinish;
            backgroundFinish = null;
            if (finish == null || finish.IsCompleted) return;
            finish.Cancel();
            // Encoder and WAV resources are disposed below. Wait for the worker
            // to release them before cleanup touches them.
            if (!finish.Wait(3000) && (finish.Stage == FinishStage.Encoding || finish.Stage == FinishStage.Audio))
                finish.Wait(System.Threading.Timeout.Infinite);
            if (!finish.IsCompleted)
                Main.Entry.Logger.Log("[Render] The cancelled finish is still waiting for the host's videos; it stops when they return.");
        }

        private IEnumerator GuardedRun()
        {
            var run = Run();
            try
            {
                while (!cancellation)
                {
                    object next;
                    try { if (!run.MoveNext()) break; next = run.Current; }
                    catch (Exception ex) { Fail(ex); break; }
                    yield return next;
                }
                if (cancellation)
                {
                    State = RenderState.Cancelled;
                    Message = Localization.Get("render-cancelled");
                    ShowToast(Message, 5f);
                }
            }
            finally { (run as IDisposable)?.Dispose(); Cleanup(); routine = null; }
        }
        // Resolves the output directory and every sibling path (partial, audio, mux) for this run.
        private void AllocateOutputFiles()
        {
            var settings = Main.Settings ?? new RendererSettings();
            var directory = outputDirectoryForRun ?? settings.ResolveOutputDirectory();
            diagnosticStage = "allocating output files";
            Directory.CreateDirectory(directory);
            string name;
            if (replayRequest != null)
            {
                var now = DateTime.Now;
                var mapName = OutputFormat.ReplayNamedDirectory(level.levelData?.song);
                var replayFolder = mapName == null ? null : OutputFormat.ReplayFolder(mapName, outputDirectoryChosenForRun);
                var replayDirectory = replayFolder == null ? null : Path.Combine(directory, replayFolder);
                if (replayDirectory != null)
                {
                    try { Directory.CreateDirectory(replayDirectory); }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
                    { replayDirectory = null; }
                }
                name = replayDirectory == null
                    ? OutputFormat.ReplayFileName(replayRequest.LevelPath, replayRequest.LevelFileSha256, now, outputDirectoryChosenForRun)
                    : Path.Combine(replayFolder, OutputFormat.ReplayFileStem(now));
            }
            else name = OutputFormat.FileName(fileNameFormatForRun,
                ExportFileName.Variables(profile, bgaModeForRun, DateTime.Now, Guid.NewGuid().ToString("N").Substring(0, 6)));
            OutputPath = OutputFormat.UniquePath(directory, name, profile.ContainerExtension);
            Directory.CreateDirectory(Path.GetDirectoryName(OutputPath));
            partialPath = Path.ChangeExtension(OutputPath, ".partial" + profile.ContainerExtension);
            audioPath = Path.ChangeExtension(OutputPath, ".partial.wav");
            audioEncodedPath = Path.ChangeExtension(OutputPath, ".partial" + AudioCodecCatalog.IntermediateExtension(profile.AudioCodec));
            muxPath = Path.ChangeExtension(OutputPath, ".mux" + profile.ContainerExtension);
        }
        private static UnityModManagerNet.UnityModManager.ModEntry FindInstalledHdrify() =>
            UnityModManagerNet.UnityModManager.modEntries.FirstOrDefault(entry =>
                entry.Info.Id == "HDRify"
                && Version.TryParse(entry.Info.Version, out var version)
                && version >= MinimumHdrifyVersion
                && File.Exists(HdrifyShaderBundlePath(entry.Path)));

        private static string HdrifyShaderBundlePath(string modPath)
        {
            var fileName = Application.platform == RuntimePlatform.OSXPlayer ? "hdrify-shaders-macos"
                : Application.platform == RuntimePlatform.LinuxPlayer ? "hdrify-shaders-linux"
                : "hdrify-shaders";
            return Path.Combine(modPath, fileName);
        }

        private static readonly Version MinimumHdrifyVersion = new Version(1, 2, 2);
        private static Shader standaloneHdrPqShader;

        internal static bool HasHdrifyExportAssets => FindInstalledHdrify() != null;

        private static Shader LoadStandalonePqShader(string modPath)
        {
            if (standaloneHdrPqShader) return standaloneHdrPqShader;

            var bundle = AssetBundle.LoadFromFile(HdrifyShaderBundlePath(modPath));
            if (!bundle) return null;
            try
            {
                var material = bundle.LoadAsset<Material>("Assets/Highlights.mat");
                if (material && material.passCount == 2 && material.shader.isSupported)
                    standaloneHdrPqShader = material.shader;
                return standaloneHdrPqShader;
            }
            finally { bundle.Unload(false); }
        }

        private IEnumerator Run()
        {
            // Start at a frame boundary so setup cannot advance the captured timeline.
            yield return EndOfFrame;
            diagnosticStage = "audio backend compatibility";
            if (captureAudioForRun) AudioBackendCompatibility.EnsureCaptureSupported();
            // Replay overlays, JRP included, belong to the replay host.
            jrpRenderGuard = replayRequest != null ? null : JrpRenderGuard.Begin();
            diagnosticStage = "installing deterministic timing patches";
            RenderTimingPatches.Apply(RandomSeedForRun.HasValue);
            if (RandomSeedForRun.HasValue)
            {
                previousRandomState = UnityEngine.Random.state;
                UnityEngine.Random.InitState(RandomSeedForRun.Value);
                Main.Entry.Logger.Log("[Render] Random seed: " + RandomSeedForRun.Value);
            }
            diagnosticStage = "validating level and selection";
            editor = ADOBase.editor;
            level = editor != null ? editor.customLevel : ADOBase.customLevel;
            ValidateLoadedLevel();
            if (replayRequest != null && !PathsEqual(level.levelPath, replayRequest.LevelPath))
                throw new InvalidOperationException("Open the level referenced by the replay before rendering.");
            ValidateSelection();
            EditorRenderState.Log("before render preparation", level);
            string invalidReason = null;
            if (editor != null && (!editorStateReady || !EditorRenderState.IsValid(level, out invalidReason)))
            {
                Main.Entry.Logger.Log("[Render] Rebuilding editor render state before export: "
                    + (editorStateReady ? invalidReason : "previous recovery has not completed"));
                EditorRenderState.Rebuild(editor, level);
                yield return null;
                if (!EditorRenderState.IsValid(level, out invalidReason))
                    throw new InvalidOperationException("Editor render state could not be restored: " + invalidReason);
                editorStateReady = true;
                EditorRenderState.Log("after pre-render rebuild", level);
            }
            if (GCS.d_oldConductor || GCS.d_webglConductor)
                throw new InvalidOperationException("The installed conductor must use its standard DSP timing mode.");
            float hdrPaperWhiteNits = 0f;
            Shader hdrPqShader = null;
            if (hdrTestForRun)
            {
                var hdrify = FindInstalledHdrify();
                if (hdrify == null)
                    throw new InvalidOperationException(Localization.Get("hdr-test-requires-hdrify"));

                hdrPaperWhiteNits = 160f;
                if (hdrify.Active)
                {
                    var main = hdrify.Assembly?.GetType("HDRify.Main");
                    if (main?.GetMethod("GetExportPaperWhiteNits", Type.EmptyTypes)?.Invoke(null, null) is float paperWhite
                        && paperWhite > 0f && !float.IsInfinity(paperWhite))
                        hdrPaperWhiteNits = paperWhite;
                    hdrPqShader = main?.GetMethod("GetExportPqShader", Type.EmptyTypes)?.Invoke(null, null) as Shader;
                }
                if (replayRequest != null || profile.VideoCodec != VideoCodec.H265 || profile.BitDepth != VideoBitDepth.Ten)
                    throw new NotSupportedException("HDR test export requires a regular export with H.265 Main 10.");
                if (!SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf)
                    || !SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGB64)
                    || !SystemInfo.SupportsTextureFormat(TextureFormat.RGBA64)
                    || !SystemInfo.supportsAsyncGPUReadback)
                    throw new NotSupportedException("HDR test export requires HDR textures and asynchronous GPU readback.");
                if (!hdrPqShader) hdrPqShader = LoadStandalonePqShader(hdrify.Path);
                if (!hdrPqShader || !hdrPqShader.isSupported)
                    throw new InvalidOperationException("The HDRify PQ export shader could not be loaded.");
            }
            AllocateOutputFiles();
            diagnosticStage = "saving game state and configuring capture";
            saved = new RenderGameState();
            SuspendSkyHook();
            PrepareAudioConfiguration();
            if (replayRequest == null) OverrideInputOffsetForRender();
            MaximizeRenderPerformance();
            encoder = new FFmpegEncoder(FFmpegPath, partialPath, profile.Width, profile.Height,
                profile.VideoFps, profile.BitrateMbps, profile.FfmpegPreset, !captureAudioForRun,
                profile.FfmpegCodec, profile.PixelFormat,
                hdrTestForRun ? RawVideoPixelFormat.Rgba64Pq
                    : profile.VideoCodec == VideoCodec.ProRes && ProResProfiles.HasAlpha(profile.ProResProfile)
                        ? RawVideoPixelFormat.Rgba32 : FrameCapture.SelectRawPixelFormat(),
                bufferPolicy: bufferPolicyForRun,
                proResProfile: profile.ProResProfile, bitrateKbps: profile.BitrateKbps);
            if (editor != null)
            {
                Main.Entry.Logger.Log("[Render] Preparing editor render: playMode=" + editor.playMode
                    + ", strictlyEditing=" + editor.inStrictlyEditingMode + ", tiles=" + editor.floors.Count);
                // playMode includes paused playback. The editor's initial setup
                // does not initialize inStrictlyEditingMode, so that flag cannot
                // tell whether a freshly opened editor is ready to render.
                if (editor.playMode) editor.SwitchToEditMode();
            }
            // Unity advances the game's simulation at InGame FPS. Video FPS
            // is a separate sampling rate used by the output encoder below.
            Time.captureFramerate = profile.TargetFps;
            // GameTime keeps background video synchronized with captureFramerate.
            if (level.videoBG != null) level.videoBG.timeUpdateMode = VideoTimeUpdateMode.GameTime;
            Time.timeScale = 1;
            DG.Tweening.DOTween.useSmoothDeltaTime = false;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = RenderTargetFrameRate;
            Application.runInBackground = true;
            // Volume-driven tile colors need live song audio even in video-only renders.
            AudioListener.pause = false;
            Persistence.skipIntroBehavior = SkipIntroBehavior.Off;
            GCS.checkpointNum = replayRequest != null ? replayRequest.StartTile : 0;
            RDC.auto = false; // Preserve the normal countdown, avoiding the editor's fast-takeoff shortcut.
            // Keep the separate hit-judgment option available when the HUD is hidden.
            RDC.noHud = !showGameplayHudForRun && !showHitJudgmentsForRun;
            RDC.noAutoHud = !showGameplayHudForRun;
            yield return null;
            if (replayRequest != null)
            {
                replayDriver = replayHost;
                replayOverlayClock = TUFReplayRenderer.Replay.OptionalModClock.Begin(replayDriver.VideoTimeSource,
                    message => Main.Entry.Logger.Log("[Replay] " + message));
                replayDriver.PrepareBeforeRender();
            }
            // Decode the complete clip before gameplay starts. Replacing or
            // waiting for audio after editor.Play lets camera tweens run before
            // output frame zero and changes their motion in the export.
            diagnosticStage = "loading song audio";
            yield return PrepareSongClip();
            // Preload sound effects before accelerated gameplay can reach and drop them.
            diagnosticStage = "loading custom sound effects";
            yield return PrepareCustomSoundEffects();
            diagnosticStage = "starting level playback";
            if (editor != null)
            {
                // A single selected floor makes editor.Play use the game's
                // checkpoint/Scrub path, including its effect reconstruction.
                var startTile = replayRequest != null ? replayRequest.StartTile : selectionStartTileForRun ?? 0;
                editor.SelectFloor(editor.floors.First(f => f != null && f.seqID == startTile), cameraJump: false);
                CameraFilterPatch.ResetRuntimeState();
                editor.Play();
                editorStateReady = false;
            }
            else
            {
                level.ResetScene();
                var startTile = replayRequest != null ? replayRequest.StartTile : 0;
                if (!level.Play(startTile)) throw new InvalidOperationException("Custom Level playback could not start.");
                // The official preparation coroutine warms filters over two frames.
                int preparationFrames = 0;
                while (level.isLoading)
                {
                    if (++preparationFrames > 600) throw new TimeoutException("Custom Level preparation did not finish.");
                    yield return null;
                }
                AbortStartPrompt();
                ADOBase.conductor.Start();
                level.FinishCustomLevelLoading(startTile);
                ADOBase.controller.Start_Rewind(startTile);
            }
            // editor.Play() leaves one frame of camera setup pending. Let that
            // setup run before taking ownership of the gameplay cameras, then
            // explicitly restore the normal gameplay framing below.
            yield return null;
            RDC.auto = replayDriver == null;
            if (replayDriver == null) ADOBase.controller.noFail = true;
            ADOBase.controller.paused = false;
            ADOBase.controller.enabled = true;
            Time.timeScale = 1;
            if (replayDriver != null)
            {
                int wait = 0;
                while (!replayMusicScheduled)
                {
                    if (++wait > 600) throw new TimeoutException("Replay music scheduling did not finish.");
                    yield return null;
                }
            }
            ADOBase.conductor.dspTime = Clock.DspTime;
            ADOBase.conductor.songposition_minusi = Clock.SongPosition(ADOBase.conductor.dspTimeSong,
                ADOBase.conductor.song.pitch, ADOBase.conductor.addoffset, replayDriver != null ? scrConductor.calibration_i : 0.0);
            if (RandomSeedForRun.HasValue) UnityEngine.Random.InitState(RandomSeedForRun.Value);
            PrepareRenderCamera();
            // Camera Filter Pack components keep their private animation clock
            // while the level is reset. Start every export from the same phase
            // so a second render is visually identical to the first one.
            if (!selectionStartTileForRun.HasValue) CameraFilterPatch.ResetRuntimeState();
            FrameRateEventPatch.ResetRuntimeState();
            EditorRenderState.Log("after gameplay camera setup", level);
            defaultText = DefaultTextRenderState.Capture(showSongTitleForRun,
                showCountdownForRun, showResultTextForRun, showHitJudgmentsForRun, showGameplayHudForRun);
            // Replay renders use the same meter path as editor renders with the full HUD.
            if (showGameplayHudForRun && (replayDriver != null || editor != null))
                TUFReplayRenderer.Replay.ReplayHitErrorMeter.Activate();
            if (replayDriver != null)
            {
                var context = new RenderReplayContext(Clock, profile.Width, profile.Height, profile.VideoFps,
                    Math.Max(1.0 / profile.VideoFps, TotalFrames / (double)profile.VideoFps), () => cancellation);
                replaySession = new RenderReplaySession(replayDriver, context);
                replaySession.Begin();
            }
            var renderCanvases = showGameplayHudForRun
                ? defaultText.CaptureCanvases.Concat(TUFReplayRenderer.Replay.ReplayHitErrorMeter.CaptureCanvases())
                : defaultText.CaptureCanvases;
            capture = new FrameCapture(encoder, profile.Width, profile.Height, renderCanvases, showModOverlayForRun || showGameplayHudForRun, showGameplayHudForRun, replayDriver, hdrPqShader, hdrPaperWhiteNits);
            encoder.Check();
            if (!showPlanetRingsForRun)
            {
                planetRings = PlanetRingRenderState.Capture();
                Main.Entry.Logger.Log("[Render] Planet ring visibility disabled for this render.");
            }
            if (bgaModeForRun)
            {
                bga = BgaRenderState.Capture();
                Main.Entry.Logger.Log("[Render] BGA mode enabled: hidden renderers=" + bga.HiddenRendererCount);
            }
            State = RenderState.Rendering;
            diagnosticStage = "capturing frames";
            // The progress window uses fixed GUI rectangles. Layout is needed
            // again only when the export dialog returns after cleanup.
            preparationTicks = System.Diagnostics.Stopwatch.GetTimestamp() - preparationStartTicks;
            renderTimer.Start();
            ApplyFramePacing();
            Message = Localization.FormatWithCurrentCulture("rendering-summary", profile.Width, profile.Height, profile.TargetFps, profile.VideoFps);
            ShowToast(Message, 2f, false);
            // Advance the game at InGame FPS, then sample the rendered state
            // at Video FPS. If Video FPS is higher, repeated samples use the
            // most recent game frame; if lower, intermediate game frames are
            // simulated but not encoded.
            var hasRenderedGameFrame = false;
            long timelineFrame = 0;
            long lastCapturedSimulationIndex = -1;
            while (true)
            {
                var desiredSimulationFrame = SimulationFrameForVideoFrame(timelineFrame);
                var sampledCurrentGameFrame = false;
                while (!hasRenderedGameFrame || Clock.FrameIndex <= desiredSimulationFrame)
                {
                    // Realtime audio fallbacks may need wall-clock pacing, but
                    // the wait must not yield extra Unity frames. Each yielded
                    // frame advances the game at InGame FPS.
                    var simulationFrameIndex = Clock.FrameIndex;
                    WaitForAudioFrame(simulationFrameIndex);
                    if (replaySession != null) { replayFrameUnityIndex = Time.frameCount + 1; replaySession.BeforeFrame(); }
                    var gameFrameStart = System.Diagnostics.Stopwatch.GetTimestamp();
                    yield return null;
                    yield return EndOfFrame;
                    // Render the gameplay cameras in the simulated frame itself. The
                    // overlay-only frames below run with timeScale 0, so Time.deltaTime
                    // is 0 there, and Camera Filter Pack filters advance their clock by
                    // Time.deltaTime when their camera renders.
                    capture.RenderGameplayFrame();
                    if (replaySession != null)
                    {
                        float previousTimeScale = Time.timeScale;
                        long deadline = System.Diagnostics.Stopwatch.GetTimestamp() + 2 * System.Diagnostics.Stopwatch.Frequency;
                        overlayRefreshOnly = true;
                        Time.timeScale = 0;
                        try
                        {
                            while (true)
                            {
                                while (!replaySession.OverlayWorkSettled)
                                {
                                    if (cancellation || State != RenderState.Rendering) yield break;
                                    if (System.Diagnostics.Stopwatch.GetTimestamp() >= deadline)
                                        throw new InvalidOperationException("Replay overlay input did not settle: " + replaySession.OverlayPendingWork);
                                    yield return null;
                                    yield return EndOfFrame;
                                    replaySession.OverlayRefreshFrameCompleted();
                                }
                                long revision = replaySession.OverlayWorkRevision;
                                if (cancellation || State != RenderState.Rendering) yield break;
                                yield return null;
                                yield return EndOfFrame;
                                replaySession.OverlayRefreshFrameCompleted();
                                if (replaySession.OverlayWorkSettled && replaySession.OverlayWorkRevision == revision) break;
                                if (System.Diagnostics.Stopwatch.GetTimestamp() >= deadline)
                                    throw new InvalidOperationException("Replay overlay input did not settle before the next frame.");
                            }
                        }
                        finally { overlayRefreshOnly = false; Time.timeScale = previousTimeScale; }
                    }
                    if (level == null || (editor != null ? editor.customLevel : ADOBase.customLevel) != level || ADOBase.controller == null || ADOBase.conductor == null)
                        throw new InvalidOperationException("The level was unloaded during rendering.");
                    gameFrameTicks += System.Diagnostics.Stopwatch.GetTimestamp() - gameFrameStart;
                    hasRenderedGameFrame = true;
                    sampledCurrentGameFrame = Clock.FrameIndex == desiredSimulationFrame;
                    Clock.Advance();
                    if (sampledCurrentGameFrame) break;
                }

                // Repeated video samples share a game frame; audio follows the output timeline.
                if (captureAudioForRun)
                {
                    if (audio == null) throw new InvalidOperationException("The game did not initialize game audio before frame zero.");
                    audio.CaptureFrame(timelineFrame, profile.VideoFps);
                    if (audio.NeedsRealtimePacing && !audioRealtimePacing)
                    {
                        audioRealtimePacing = true;
                        audioPacingOrigin = Time.realtimeSinceStartupAsDouble
                            - timelineFrame / (double)profile.VideoFps;
                        Main.Entry.Logger.Log("[Render] Unity AudioRenderer returned no samples; pacing the render to realtime for the AudioListener fallback.");
                    }
                }
                if (!selectionStartTileForRun.HasValue || timelineFrame >= selectionStartFrameForRun)
                {
                    if (Clock.FrameIndex != lastCapturedSimulationIndex || !capture.TryRepeat(CapturedFrames))
                        capture.Capture(CapturedFrames);
                    lastCapturedSimulationIndex = Clock.FrameIndex;
                    CaptureWaitSeconds = capture.BackpressureSeconds;
                    CapturedFrames++;
                }
                timelineFrame++;
                timelineFramesForRun = timelineFrame;
                // Throttle progress updates by wall time when frames render faster than playback.
                var elapsed = renderTimer.Elapsed.TotalSeconds;
                if (elapsed >= nextProgressUpdateAt)
                {
                    ShowProgressToast();
                    try {
                        using (var process = System.Diagnostics.Process.GetCurrentProcess())
                            peakWorkingSetBytes = Math.Max(peakWorkingSetBytes, process.WorkingSet64);
                    } catch { }
                    nextProgressUpdateAt = elapsed + 1.0;
                }
                if (replaySession != null)
                {
                    TotalFrames = checked((long)Math.Ceiling(replaySession.Context.EndTimeSeconds * profile.VideoFps));
                    if (CapturedFrames >= TotalFrames)
                    {
                        if (!replayDriver.TerminalReached)
                            throw new InvalidOperationException("Replay ended before the recorded terminal event was reached.");
                        break;
                    }
                }
                else if (selectionStartTileForRun.HasValue)
                {
                    if (timelineFrame > selectionEndFrameForRun) break;
                }
                else if (TotalFrames > 0 && CapturedFrames >= TotalFrames)
                {
                    var player = ADOBase.controller.playerOne;
                    var floors = ADOBase.lm.listFloors;
                    if (HasReachedFinalTile(ADOBase.controller, player, floors))
                        break;

                    // Streaming clip lengths may be short; extend the tail until the last tile or safety cap.
                    var extensionStep = Math.Max(1L, profile.VideoFps);
                    var extensionLimit = Math.Max(extensionStep, profile.VideoFps * 30L);
                    if (tailExtensionFrames >= extensionLimit)
                    {
                        var playerSeqId = player != null && player.currFloor != null
                            ? player.currFloor.seqID.ToString() : "<none>";
                        var controllerSeqId = ADOBase.controller != null
                            ? ADOBase.controller.currentSeqID.ToString() : "<none>";
                        Main.Entry.Logger.Error(string.Format(
                            "[Render] Final tile was not observed: playerFloor={0}, controllerSeqID={1}, floors={2}.",
                            playerSeqId, controllerSeqId, floors != null ? floors.Count.ToString() : "<none>"));
                        throw new InvalidOperationException("Autoplay did not reach the last tile after the render tail was extended.");
                    }
                    TotalFrames = checked(TotalFrames + extensionStep);
                    tailExtensionFrames += extensionStep;
                    Main.Entry.Logger.Log(string.Format(
                        "[Render] Final tile not reached; extending render tail by {0} frames ({1:F2}s total).",
                        extensionStep, tailExtensionFrames / (double)profile.VideoFps));
                }
                if (TotalFrames == 0 && Clock.Time > 10)
                    throw new InvalidOperationException("The game did not schedule level playback.");
            }
            State = RenderState.Finishing;
            diagnosticStage = "finalizing video and audio";
            renderTimer.Stop();
            Message = Localization.Format("finalizing-container", profile.ContainerExtension.TrimStart('.').ToUpperInvariant());
            ShowToast(Message, 8f, false);
            var finalizationStart = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                capture.Drain(true);
                var finishingAudio = audio;
                var finishingEncoder = encoder;
                var hasAudio = finishingAudio != null;
                if (hasAudio) finishingAudio.Complete(timelineFramesForRun, profile.VideoFps);
                StopRenderAudioPlayback();
                finishingAudio?.StopCapture();
                // Capture the finish inputs before starting the worker. Cleanup
                // clears the controller fields when the render is cancelled.
                var publisher = new ReplayVideoPublisher(FFmpegPath, replayRequest, replayDriver, profile, ReplayAudioDelaySeconds);
                var ffmpeg = FFmpegPath;
                var partial = partialPath;
                var wav = audioPath;
                var encodedAudio = audioEncodedPath;
                var muxed = muxPath;
                var output = OutputPath;
                var frames = CapturedFrames;
                var audioCodec = profile.AudioCodec;
                var hevc = profile.VideoCodec == VideoCodec.H265;
                var gainDb = audioGainDbForRun;
                var audioDelay = ReplayAudioDelaySeconds;
                var audioOffset = selectionStartTileForRun.HasValue
                    ? selectionStartFrameForRun / (double)profile.VideoFps : 0.0;
                backgroundFinish = BackgroundFinish.Start(finish =>
                {
                    finish.Token.ThrowIfCancellationRequested();
                    finishingEncoder.Finish(frames, finish.Token);
                    if (!hasAudio)
                    {
                        publisher.Publish(partial, output, frames, false, finish);
                        return;
                    }
                    finishingAudio.FinishWav();
                    preserveRecovery = true;
                    Main.Entry.Logger.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                        "[Render] WAV: writes={0:F3}s, queue wait={1:F3}s.",
                        finishingAudio.WavWriteSeconds, finishingAudio.WavQueueWaitSeconds));
                    preserveRecovery = true;
                    finish.Token.ThrowIfCancellationRequested();
                    var preencoded = finishingAudio.FinishConcurrentEncoding(finish.Token);
                    Main.Entry.Logger.Log(string.Format("[Render] Concurrent audio: pipe writes={0:F2}s, finish wait={1:F2}s, ready={2}.",
                        finishingAudio.ConcurrentWriteSeconds, finishingAudio.ConcurrentFinishSeconds, preencoded));
                    finish.Report(FinishStage.Audio);
                    if (preencoded)
                    {
                        try { FFmpegEncoder.MuxPreencodedAudio(ffmpeg, partial, encodedAudio, muxed, audioCodec, finish.Token, hevc); }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception ex)
                        {
                            Main.Entry.Logger.Log("[Render] Concurrent audio mux failed; retrying from WAV: " + ex.Message);
                            if (File.Exists(muxed)) File.Delete(muxed);
                            preencoded = false;
                        }
                    }
                    if (!preencoded)
                    {
                        Main.Entry.Logger.Log("[Render] Applying audio gain "
                            + gainDb.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)
                            + " dB during final audio mux.");
                        FFmpegEncoder.MuxAudio(ffmpeg, partial, wav, muxed, audioOffset, gainDb, audioCodec, audioDelay, finish.Token, hevc);
                    }
                    publisher.Publish(muxed, output, frames, true, finish);
                });
                // Gameplay stays on the last frame: the render clock does not advance and the
                // frames drawn meanwhile run at timeScale 0, as the overlay refresh frames do.
                // A modest frame rate leaves the CPU to FFmpeg.
                var previousTimeScale = Time.timeScale;
                var previousFrameRate = Application.targetFrameRate;
                Time.timeScale = 0;
                Application.targetFrameRate = FinishFrameRate;
                try
                {
                    while (!backgroundFinish.IsCompleted)
                    {
                        ShowFinishProgress();
                        yield return new WaitForSecondsRealtime(FinishPollSeconds);
                    }
                }
                finally
                {
                    Time.timeScale = previousTimeScale;
                    Application.targetFrameRate = previousFrameRate;
                }
                var finished = backgroundFinish;
                backgroundFinish = null;
                Main.Entry.Logger.Log("[Render] Background finish: " + finished.Timings() + ".");
                finished.ThrowIfFailed();
                if (hasAudio)
                {
                    RenderRecovery.DeleteTemporary(muxPath);
                    RenderRecovery.DeleteTemporary(partialPath); RenderRecovery.DeleteTemporary(audioPath);
                    RenderRecovery.DeleteTemporary(audioEncodedPath);
                    RenderRecovery.DeleteTemporary(OutputPath + RenderRecovery.Suffix);
                    preserveRecovery = false;
                }
            }
            finally { finalizationTicks += System.Diagnostics.Stopwatch.GetTimestamp() - finalizationStart; }
            totalRenderTicks = System.Diagnostics.Stopwatch.GetTimestamp() - totalRenderStartTicks;
            State = RenderState.Completed;
            CompletionVisible = !noPreviewForRun && (!Queue.IsRunning || !Queue.HasPending);
            Message = Localization.Format("completed-frames", CapturedFrames)
                + (audio != null && audio.Peak < 0.000001f
                    ? Localization.Get("audio-mix-was-silent-check-game-sound-settings")
                    : "");
            ShowToast(Message, 8f);
            Main.Entry.Logger.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "[Render] Completed | {0:N0} frames | {1:F2} s | {2:F1} frames/s | {3:F2}x video speed\n"
                + "  Video      : {6} x {7} | target {4} fps | output {5} fps | {8} Mbps\n"
                + "  Encoding   : {9} | preset {10} | raw {24}\n"
                + "  Audio      : captured={11} | capture {22:F2} s\n"
                + "  Timing     : total {13:F2} s | game {14:F2} s | capture/encoder wait {12:F2} s | finalization {23:F2} s\n"
                + "  Readback   : wait {15:F2} s | latency {16:F2} s | copy {17:F2} s | pending peak {18}\n"
                + "  Encoder    : write {19:F2} s | queue peak {20} | written {21:N0} frames\n"
                + "  Output     : {25}",
                CapturedFrames, ElapsedSeconds, GenerationFps, GenerationFps / profile.VideoFps,
                profile.TargetFps, profile.VideoFps, profile.Width, profile.Height, profile.BitrateMbps, profile.FfmpegCodec, profile.FfmpegPreset,
                audio != null, CaptureWaitSeconds,
                TotalRenderSeconds, GameFrameSeconds, ReadbackWaitSeconds, ReadbackLatencySeconds, ReadbackCopySeconds,
                PeakPendingReadbacks, EncoderWriteSeconds, PeakEncoderQueueDepth, WrittenFrames,
                AudioCaptureSeconds, FinalizationSeconds, encoder.RawPixelFormat.ToString(), OutputPath));
            if (encoder.IsHdr)
                Main.Entry.Logger.Log(FormattableString.Invariant(
                    $"[Render] HDR reference white {hdrPaperWhiteNits:F1} nits | GPU PQ conversion."));
            if (latePlaySoundSchedules > 0)
                Main.Entry.Logger.Log("[Render] Adjusted " + latePlaySoundSchedules
                    + " late Play Sound Effect schedule(s) to the next captured audio sample.");
            Main.Entry.Logger.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "[Render] Performance details\n"
                + "  Scene      : prepare {0:F2} s | BGA {1:F2} s | rings {2:F2} s | text {3:F2} s\n"
                + "  Camera     : bind {4:F2} s | calls {5:N0} | property writes {6:N0}\n"
                + "  UI         : preview {7:F2} s | progress {8:F2} s\n"
                + "  Encoder    : buffer wait {9:F2} s | repeated readbacks avoided {10:N0}\n"
                + "  Memory     : peak working set {11:F1} MiB",
                preparationTicks / (double)System.Diagnostics.Stopwatch.Frequency,
                bgaTicks / (double)System.Diagnostics.Stopwatch.Frequency,
                ringTicks / (double)System.Diagnostics.Stopwatch.Frequency,
                textTicks / (double)System.Diagnostics.Stopwatch.Frequency,
                cameraBindTicks / (double)System.Diagnostics.Stopwatch.Frequency,
                capture.BindCalls, capture.BindPropertyWrites,
                previewUiTicks / (double)System.Diagnostics.Stopwatch.Frequency,
                progressUiTicks / (double)System.Diagnostics.Stopwatch.Frequency,
                capture.EncoderBufferWaitSeconds,
                encoder.RepeatedFrames, peakWorkingSetBytes / (1024.0 * 1024.0)));
            if (openOutputFolderForRun) OpenOutputFolder();
        }

    }
}
