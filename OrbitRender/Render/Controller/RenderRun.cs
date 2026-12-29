using System;
using System.Collections;
using System.IO;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Video;
using OrbitRender.Patches;
using OrbitRender.Core;
using OrbitRender.Core.Formats;
using OrbitRender.Core.Settings;
using OrbitRender.Render.Capture;
using OrbitRender.Render.Diagnostics;
using OrbitRender.Render.Encoders;
using OrbitRender.Render.Hosting;
using OrbitRender.Render.Jobs;
using OrbitRender.Render.Recovery;
using OrbitRender.Render.State;
using OrbitRender.Renderer;
using OrbitRender.UI.Export;
using TUFReplayRenderer.Replay;

namespace OrbitRender.Render.Controller
{
    /// <summary>
    /// Owns one render's execution state: options, output paths, capture/encoder
    /// resources, replay session, timing statistics and the frame loop. The
    /// controller keeps orchestration and UI state; media lives in RenderMedia.
    /// </summary>
    internal sealed class RenderRun
    {
        // Application.targetFrameRate = -1 lets Unity choose the platform's
        // default rate. On desktop that can follow the monitor refresh rate
        // (for example, exactly 200 Hz), which unintentionally caps rendering
        // even when vSync is disabled.
        private const int RenderTargetFrameRate = 6000;
        private static readonly WaitForEndOfFrame EndOfFrame = new WaitForEndOfFrame();
        // While the background finish runs, the game draws its progress at this rate.
        private const int FinishFrameRate = 30;
        private const float FinishPollSeconds = 0.1f;

        private readonly RendererController controller;
        private readonly RenderMedia media;
        private BackgroundFinish backgroundFinish;
        private readonly System.Diagnostics.Stopwatch renderTimer = new System.Diagnostics.Stopwatch();
        private double nextProgressUpdateAt;
        private long preparationStartTicks, preparationTicks;
        private long bgaTicks, ringTicks, textTicks, cameraBindTicks;
        private long previewUiTicks, progressUiTicks;
        private long peakWorkingSetBytes;
        private long finalizationTicks;
        private long totalRenderStartTicks, totalRenderTicks;
        private long gameFrameTicks;
        private bool processPriorityChanged;
        private System.Diagnostics.ProcessPriorityClass processPriorityBefore;
        private bool restoreSkyHook;

        internal RenderRun(RendererController controller, RenderMedia media)
        {
            this.controller = controller;
            this.media = media;
        }

        internal RenderProfile Profile { get; set; }
        internal int? RandomSeed { get; set; }
        internal UnityEngine.Random.State? PreviousRandomState { get; set; }
        internal string OutputPath { get; set; } = "";
        internal string PartialPath { get; set; }
        internal string AudioPath { get; set; }
        internal string AudioEncodedPath { get; set; }
        internal string MuxPath { get; set; }
        internal RenderGameState Saved { get; set; }
        internal scnGame Level { get; set; }
        internal scnEditor Editor { get; set; }
        internal bool EditorStateReady { get; set; } = true;
        internal FrameCapture Capture { get; set; }
        internal FFmpegEncoder Encoder { get; set; }
        internal Nv12Converter Nv12Converter { get; set; }
        internal bool Nv12InputForRun { get; set; }
        internal string FileNameFormatForRun { get; set; }
        internal JrpRenderGuard JrpRenderGuard { get; set; }
        internal HostedReplayRequest ReplayRequest { get; set; }
        internal HostedReplayDriver ReplayHost { get; set; }
        internal HostedReplayDriver ReplayDriver { get; set; }
        internal OptionalModClock ReplayOverlayClock { get; set; }
        internal RenderReplaySession ReplaySession { get; set; }
        internal int ReplayFrameUnityIndex { get; set; } = -1;
        internal bool ReplayMusicScheduled { get; set; }
        internal BgaRenderState Bga { get; set; }
        internal PlanetRingRenderState PlanetRings { get; set; }
        internal PlanetColorRenderState PlanetColors { get; set; }
        internal DefaultTextRenderState DefaultText { get; set; }
        internal string FireColorForRun { get; set; }
        internal string IceColorForRun { get; set; }
        internal bool BgaModeForRun { get; set; }
        internal bool ShowPlanetRingsForRun { get; set; }
        internal bool ShowSongTitleForRun { get; set; }
        internal bool ShowCountdownForRun { get; set; }
        internal bool ShowResultTextForRun { get; set; }
        internal bool ShowHitJudgmentsForRun { get; set; }
        internal bool ShowGameplayHudForRun { get; set; }
        internal bool ShowModOverlayForRun { get; set; }
        internal bool ShowPreviewForRun { get; set; }
        internal bool NoPreviewForRun { get; set; }
        internal bool OpenOutputFolderForRun { get; set; }
        internal FrameBufferPolicy BufferPolicyForRun { get; set; }
        internal string OutputDirectoryForRun { get; set; }
        internal bool OutputDirectoryChosenForRun { get; set; }
        internal int? SelectionStartTileForRun { get; set; }
        internal int? SelectionEndTileForRun { get; set; }
        internal long SelectionStartFrameForRun { get; set; }
        internal long SelectionEndFrameForRun { get; set; }
        internal long TimelineFramesForRun { get; set; }
        internal string DiagnosticStage { get; set; } = "not started";
        internal long TailExtensionFrames { get; set; }
        internal bool OverlayRefreshOnly { get; set; }
        // True when the level background video runs on the external clock (see
        // ConfigureVideoBackgroundClock); its pacing then also bounds the loop below.
        internal bool ExternalVideoForRun { get; private set; }
        private double videoPaceOrigin;

        // Replays keep the recorded input offset so judgments match the run.
        // ADOFAI draws the planets one input offset behind the song it mixes,
        // so all output audio starts that much later to stay on the picture.
        internal double ReplayAudioDelaySeconds => ReplayRequest != null
            ? ReplayRequest.GameInputOffsetMs / 1000d : 0.0;
        internal long TotalFrames { get; set; }
        internal long CapturedFrames { get; set; }
        internal double CaptureWaitSeconds { get; set; }

        internal double GenerationFps => renderTimer.Elapsed.TotalSeconds > 0 ? CapturedFrames / renderTimer.Elapsed.TotalSeconds : 0;
        internal double ElapsedSeconds => renderTimer.Elapsed.TotalSeconds;
        internal double TotalRenderSeconds => totalRenderTicks / (double)System.Diagnostics.Stopwatch.Frequency;
        internal double EstimatedRemainingSeconds
        {
            get
            {
                if (TotalFrames <= 0 || CapturedFrames <= 0 || GenerationFps <= 0) return double.NaN;
                return Math.Max(0.0, (TotalFrames - CapturedFrames) / GenerationFps);
            }
        }
        internal double RenderSpeedMultiplier => Profile != null && Profile.VideoFps > 0
            ? GenerationFps / Profile.VideoFps : 0;
        internal double GameFrameSeconds => gameFrameTicks / (double)System.Diagnostics.Stopwatch.Frequency;
        internal double FinalizationSeconds => finalizationTicks / (double)System.Diagnostics.Stopwatch.Frequency;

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

        internal void StartPreparationTimer()
        {
            preparationStartTicks = System.Diagnostics.Stopwatch.GetTimestamp();
        }

        internal void MarkRenderStarted()
        {
            totalRenderStartTicks = System.Diagnostics.Stopwatch.GetTimestamp();
        }

        internal void ResetRenderTimer()
        {
            renderTimer.Reset();
        }

        internal void StopRenderTimer()
        {
            renderTimer.Stop();
        }

        private void ShowFinishProgress()
        {
            var finish = backgroundFinish;
            if (finish == null) return;
            var progress = finish.Progress;
            switch (finish.Stage)
            {
                case FinishStage.Encoding: controller.Message = Localization.Format("finalizing-container", Profile.ContainerExtension.TrimStart('.').ToUpperInvariant()); break;
                case FinishStage.Audio: controller.Message = Localization.Get("finishing-audio"); break;
                case FinishStage.Overlays: controller.Message = Localization.Get("finishing-overlays"); break;
                default: controller.Message = Localization.Get("finishing-composing"); break;
            }
            controller.ProgressPercentText = progress.HasValue
                ? Localization.FormatWithCurrentCulture("progress-percent", progress.Value * 100.0)
                : string.Empty;
            // The render's ETA ended with the last frame; the finish has no estimate, only its time so far.
            controller.EtaText = Localization.FormatWithCurrentCulture("finishing-elapsed", RendererController.FormatDuration(finish.ElapsedSeconds));
            // Keeps the progress window up; ShowToast would also post a game notification.
            controller.HoldToast(controller.Message, 1.0f);
        }

        internal void StopBackgroundFinish()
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

        internal IEnumerator GuardedRun()
        {
            var run = Run();
            try
            {
                while (!controller.CancellationRequested)
                {
                    object next;
                    try { if (!run.MoveNext()) break; next = run.Current; }
                    catch (Exception ex) { controller.Fail(ex); break; }
                    yield return next;
                }
                if (controller.CancellationRequested)
                {
                    controller.State = RenderState.Cancelled;
                    controller.Message = Localization.Get("render-cancelled");
                    controller.ShowToast(controller.Message, 5f);
                }
            }
            finally { (run as IDisposable)?.Dispose(); controller.OnGuardedRunFinished(); }
        }

        // Resolves the output directory and every sibling path (partial, audio, mux) for this run.
        private void AllocateOutputFiles()
        {
            var settings = Main.Settings ?? new RendererSettings();
            var directory = OutputDirectoryForRun ?? settings.ResolveOutputDirectory();
            DiagnosticStage = "allocating output files";
            Directory.CreateDirectory(directory);
            string name;
            if (ReplayRequest != null)
            {
                var now = DateTime.Now;
                var mapName = OutputFormat.ReplayNamedDirectory(Level.levelData?.song);
                var replayFolder = mapName == null ? null : OutputFormat.ReplayFolder(mapName, OutputDirectoryChosenForRun);
                var replayDirectory = replayFolder == null ? null : Path.Combine(directory, replayFolder);
                if (replayDirectory != null)
                {
                    try { Directory.CreateDirectory(replayDirectory); }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
                    { replayDirectory = null; }
                }
                name = replayDirectory == null
                    ? OutputFormat.ReplayFileName(ReplayRequest.LevelPath, ReplayRequest.LevelFileSha256, now, OutputDirectoryChosenForRun)
                    : Path.Combine(replayFolder, OutputFormat.ReplayFileStem(now));
            }
            else name = OutputFormat.FileName(FileNameFormatForRun,
                ExportFileName.Variables(Profile, BgaModeForRun, DateTime.Now, Guid.NewGuid().ToString("N").Substring(0, 6)));
            OutputPath = OutputFormat.UniquePath(directory, name, Profile.ContainerExtension);
            Directory.CreateDirectory(Path.GetDirectoryName(OutputPath));
            PartialPath = Path.ChangeExtension(OutputPath, ".partial" + Profile.ContainerExtension);
            AudioPath = Path.ChangeExtension(OutputPath, ".partial.wav");
            AudioEncodedPath = Path.ChangeExtension(OutputPath, ".partial" + AudioCodecCatalog.IntermediateExtension(Profile.AudioCodec));
            MuxPath = Path.ChangeExtension(OutputPath, ".mux" + Profile.ContainerExtension);
        }

        private IEnumerator Run()
        {
            // Start at a frame boundary so setup cannot advance the captured timeline.
            yield return EndOfFrame;
            PrepareDeterministicTiming();
            ValidateLevelAndSelection();
            string invalidReason = null;
            if (Editor != null && (!EditorStateReady || !EditorRenderState.IsValid(Level, out invalidReason)))
            {
                Main.Entry.Logger.Log("[Render] Rebuilding editor render state before export: "
                    + (EditorStateReady ? invalidReason : "previous recovery has not completed"));
                EditorRenderState.Rebuild(Editor, Level);
                yield return null;
                if (!EditorRenderState.IsValid(Level, out invalidReason))
                    throw new InvalidOperationException("Editor render state could not be restored: " + invalidReason);
                EditorStateReady = true;
                EditorRenderState.Log("after pre-render rebuild", Level);
            }
            if (GCS.d_oldConductor || GCS.d_webglConductor)
                throw new InvalidOperationException("The installed conductor must use its standard DSP timing mode.");
            AllocateOutputFiles();
            DiagnosticStage = "saving game state and configuring capture";
            SaveGameStateAndTunePerformance();
            CreateEncoder();
            if (Editor != null)
            {
                Main.Entry.Logger.Log("[Render] Preparing editor render: playMode=" + Editor.playMode
                    + ", strictlyEditing=" + Editor.inStrictlyEditingMode + ", tiles=" + Editor.floors.Count);
                // playMode includes paused playback. The editor's initial setup
                // does not initialize inStrictlyEditingMode, so that flag cannot
                // tell whether a freshly opened editor is ready to render.
                if (Editor.playMode) Editor.SwitchToEditMode();
            }
            ApplyCaptureSettings();
            yield return null;
            if (ReplayRequest != null)
            {
                ReplayDriver = ReplayHost;
                ReplayOverlayClock = OptionalModClock.Begin(ReplayDriver.VideoTimeSource,
                    message => Main.Entry.Logger.Log("[Replay] " + message));
                ReplayDriver.PrepareBeforeRender();
            }
            // Decode the complete clip before gameplay starts. Replacing or
            // waiting for audio after editor.Play lets camera tweens run before
            // output frame zero and changes their motion in the export.
            DiagnosticStage = "loading song audio";
            yield return media.PrepareSongClip(this);
            // Preload sound effects before accelerated gameplay can reach and drop them.
            DiagnosticStage = "loading custom sound effects";
            yield return media.PrepareCustomSoundEffects(this);
            DiagnosticStage = "starting level playback";
            if (Editor != null)
            {
                // A single selected floor makes editor.Play use the game's
                // checkpoint/Scrub path, including its effect reconstruction.
                var startTile = ReplayRequest != null ? ReplayRequest.StartTile : SelectionStartTileForRun ?? 0;
                Editor.SelectFloor(Editor.floors.First(f => f != null && f.seqID == startTile), cameraJump: false);
                CameraFilterPatch.ResetRuntimeState();
                Editor.Play();
                EditorStateReady = false;
            }
            else
            {
                Level.ResetScene();
                var startTile = ReplayRequest != null ? ReplayRequest.StartTile : 0;
                if (!Level.Play(startTile)) throw new InvalidOperationException("Custom Level playback could not start.");
                // The official preparation coroutine warms filters over two frames.
                int preparationFrames = 0;
                while (Level.isLoading)
                {
                    if (++preparationFrames > 600) throw new TimeoutException("Custom Level preparation did not finish.");
                    yield return null;
                }
                AbortStartPrompt();
                ADOBase.conductor.Start();
                Level.FinishCustomLevelLoading(startTile);
                ADOBase.controller.Start_Rewind(startTile);
            }
            // editor.Play() leaves one frame of camera setup pending. Let that
            // setup run before taking ownership of the gameplay cameras, then
            // explicitly restore the normal gameplay framing below.
            yield return null;
            RDC.auto = ReplayDriver == null;
            if (ReplayDriver == null) ADOBase.controller.noFail = true;
            ADOBase.controller.paused = false;
            ADOBase.controller.enabled = true;
            Time.timeScale = 1;
            if (ReplayDriver != null)
            {
                int wait = 0;
                while (!ReplayMusicScheduled)
                {
                    if (++wait > 600) throw new TimeoutException("Replay music scheduling did not finish.");
                    yield return null;
                }
            }
            yield return ConfigureVideoBackgroundClock();
            SyncConductorAndCameras();
            CaptureRenderState();
            BeginCapturePhase();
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
                while (!hasRenderedGameFrame || controller.Clock.FrameIndex <= desiredSimulationFrame)
                {
                    // Realtime audio fallbacks may need wall-clock pacing, but
                    // the wait must not yield extra Unity frames. Each yielded
                    // frame advances the game at InGame FPS.
                    var simulationFrameIndex = controller.Clock.FrameIndex;
                    WaitForVideoPace();
                    media.WaitForAudioFrame(this, simulationFrameIndex);
                    if (ReplaySession != null) { ReplayFrameUnityIndex = Time.frameCount + 1; ReplaySession.BeforeFrame(); }
                    var gameFrameStart = System.Diagnostics.Stopwatch.GetTimestamp();
                    yield return null;
                    yield return EndOfFrame;
                    // Render the gameplay cameras in the simulated frame itself. The
                    // overlay-only frames below run with timeScale 0, so Time.deltaTime
                    // is 0 there, and Camera Filter Pack filters advance their clock by
                    // Time.deltaTime when their camera renders.
                    Capture.RenderGameplayFrame();
                    if (ReplaySession != null)
                    {
                        float previousTimeScale = Time.timeScale;
                        long deadline = System.Diagnostics.Stopwatch.GetTimestamp() + 2 * System.Diagnostics.Stopwatch.Frequency;
                        OverlayRefreshOnly = true;
                        Time.timeScale = 0;
                        try
                        {
                            while (true)
                            {
                                while (!ReplaySession.OverlayWorkSettled)
                                {
                                    if (controller.CancellationRequested || controller.State != RenderState.Rendering) yield break;
                                    if (System.Diagnostics.Stopwatch.GetTimestamp() >= deadline)
                                        throw new InvalidOperationException("Replay overlay input did not settle: " + ReplaySession.OverlayPendingWork);
                                    yield return null;
                                    yield return EndOfFrame;
                                    ReplaySession.OverlayRefreshFrameCompleted();
                                }
                                long revision = ReplaySession.OverlayWorkRevision;
                                if (controller.CancellationRequested || controller.State != RenderState.Rendering) yield break;
                                yield return null;
                                yield return EndOfFrame;
                                ReplaySession.OverlayRefreshFrameCompleted();
                                if (ReplaySession.OverlayWorkSettled && ReplaySession.OverlayWorkRevision == revision) break;
                                if (System.Diagnostics.Stopwatch.GetTimestamp() >= deadline)
                                    throw new InvalidOperationException("Replay overlay input did not settle before the next frame.");
                            }
                        }
                        finally { OverlayRefreshOnly = false; Time.timeScale = previousTimeScale; }
                    }
                    if (Level == null || (Editor != null ? Editor.customLevel : ADOBase.customLevel) != Level || ADOBase.controller == null || ADOBase.conductor == null)
                        throw new InvalidOperationException("The level was unloaded during rendering.");
                    gameFrameTicks += System.Diagnostics.Stopwatch.GetTimestamp() - gameFrameStart;
                    hasRenderedGameFrame = true;
                    sampledCurrentGameFrame = controller.Clock.FrameIndex == desiredSimulationFrame;
                    controller.Clock.Advance();
                    if (sampledCurrentGameFrame) break;
                }

                // Repeated video samples share a game frame; audio follows the output timeline.
                if (media.CaptureAudio)
                {
                    var frameAudio = media.Audio;
                    if (frameAudio == null) throw new InvalidOperationException("The game did not initialize game audio before frame zero.");
                    frameAudio.CaptureFrame(timelineFrame, Profile.VideoFps);
                    if (frameAudio.NeedsRealtimePacing && !media.RealtimePacing)
                        media.BeginRealtimePacing(timelineFrame, Profile.VideoFps);
                }
                if (!SelectionStartTileForRun.HasValue || timelineFrame >= SelectionStartFrameForRun)
                {
                    if (controller.Clock.FrameIndex != lastCapturedSimulationIndex || !Capture.TryRepeat(CapturedFrames))
                        Capture.Capture(CapturedFrames);
                    lastCapturedSimulationIndex = controller.Clock.FrameIndex;
                    CaptureWaitSeconds = Capture.BackpressureSeconds;
                    CapturedFrames++;
                }
                timelineFrame++;
                TimelineFramesForRun = timelineFrame;
                // Throttle progress updates by wall time when frames render faster than playback.
                var elapsed = renderTimer.Elapsed.TotalSeconds;
                if (elapsed >= nextProgressUpdateAt)
                {
                    controller.ShowProgressToast();
                    try {
                        using (var process = System.Diagnostics.Process.GetCurrentProcess())
                            peakWorkingSetBytes = Math.Max(peakWorkingSetBytes, process.WorkingSet64);
                    } catch { }
                    nextProgressUpdateAt = elapsed + 1.0;
                }
                if (ReachedRenderEnd(timelineFrame)) break;
            }
            controller.State = RenderState.Finishing;
            DiagnosticStage = "finalizing video and audio";
            renderTimer.Stop();
            controller.Message = Localization.Format("finalizing-container", Profile.ContainerExtension.TrimStart('.').ToUpperInvariant());
            controller.ShowToast(controller.Message, 8f, false);
            var finalizationStart = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                var hasAudio = StartBackgroundFinish();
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
                    DeleteFinishTemporaries();
                }
            }
            finally { finalizationTicks += System.Diagnostics.Stopwatch.GetTimestamp() - finalizationStart; }
            totalRenderTicks = System.Diagnostics.Stopwatch.GetTimestamp() - totalRenderStartTicks;
            controller.State = RenderState.Completed;
            controller.CompletionVisible = !NoPreviewForRun && (!RendererController.Queue.IsRunning || !RendererController.Queue.HasPending);
            controller.Message = Localization.Format("completed-frames", CapturedFrames)
                + (media.Audio != null && media.Audio.Peak < 0.000001f
                    ? Localization.Get("audio-mix-was-silent-check-game-sound-settings")
                    : "");
            controller.ShowToast(controller.Message, 8f);
            LogRenderSummary();
            if (OpenOutputFolderForRun) OpenOutputFolder();
        }

        private void PrepareDeterministicTiming()
        {
            DiagnosticStage = "audio backend compatibility";
            if (media.CaptureAudio) AudioBackendCompatibility.EnsureCaptureSupported();
            // Replay overlays, JRP included, belong to the replay host.
            JrpRenderGuard = ReplayRequest != null ? null : JrpRenderGuard.Begin();
            DiagnosticStage = "installing deterministic timing patches";
            RenderTimingPatches.Apply(RandomSeed.HasValue);
            if (RandomSeed.HasValue)
            {
                PreviousRandomState = UnityEngine.Random.state;
                UnityEngine.Random.InitState(RandomSeed.Value);
                Main.Entry.Logger.Log("[Render] Random seed: " + RandomSeed.Value);
            }
        }

        private void ValidateLevelAndSelection()
        {
            DiagnosticStage = "validating level and selection";
            Editor = ADOBase.editor;
            Level = Editor != null ? Editor.customLevel : ADOBase.customLevel;
            ValidateLoadedLevel();
            if (ReplayRequest != null && !RendererController.PathsEqual(Level.levelPath, ReplayRequest.LevelPath))
                throw new InvalidOperationException("Open the level referenced by the replay before rendering.");
            ValidateSelection();
            EditorRenderState.Log("before render preparation", Level);
        }

        private void SaveGameStateAndTunePerformance()
        {
            Saved = new RenderGameState();
            SuspendSkyHook();
            media.PrepareAudioConfiguration(Profile);
            if (ReplayRequest == null) media.OverrideInputOffsetForRender();
            MaximizeRenderPerformance();
        }

        private void CreateEncoder()
        {
            Nv12Converter = Nv12InputForRun ? Nv12Converter.TryCreate(Profile.Width, Profile.Height) : null;
            Encoder = new FFmpegEncoder(controller.FFmpegPath, PartialPath, Profile.Width, Profile.Height,
                Profile.VideoFps, Profile.BitrateMbps, Profile.FfmpegPreset, !media.CaptureAudio,
                Profile.FfmpegCodec, Profile.PixelFormat,
                Nv12Converter != null ? RawVideoPixelFormat.Nv12
                    : Profile.VideoCodec == VideoCodec.ProRes && ProResProfiles.HasAlpha(Profile.ProResProfile)
                    ? RawVideoPixelFormat.Rgba32 : FrameCapture.SelectRawPixelFormat(),
                bufferPolicy: BufferPolicyForRun,
                proResProfile: Profile.ProResProfile, bitrateKbps: Profile.BitrateKbps,
                flipInputOnGpu: Profile.FfmpegCodec == "h264_nvenc"
                    && SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Direct3D11
                    && SystemInfo.supportsAsyncGPUReadback
                    && Environment.GetEnvironmentVariable("ORBITRENDER_GPU_FLIP") == "1");
        }

        private void ApplyCaptureSettings()
        {
            // Unity advances the game's simulation at InGame FPS. Video FPS
            // is a separate sampling rate used by the output encoder below.
            Time.captureFramerate = Profile.TargetFps;
            // GameTime keeps background video synchronized with captureFramerate, but Unity only
            // presents video frames while captureFramerate exceeds the video's own frame rate.
            // ConfigureVideoBackgroundClock switches to an external clock below that threshold.
            if (Level.videoBG != null) Level.videoBG.timeUpdateMode = VideoTimeUpdateMode.GameTime;
            Time.timeScale = 1;
            DG.Tweening.DOTween.useSmoothDeltaTime = false;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = RenderTargetFrameRate;
            Application.runInBackground = true;
            // Volume-driven tile colors need live song audio even in video-only renders.
            AudioListener.pause = false;
            Persistence.skipIntroBehavior = SkipIntroBehavior.Off;
            GCS.checkpointNum = ReplayRequest != null ? ReplayRequest.StartTile : 0;
            RDC.auto = false; // Preserve the normal countdown, avoiding the editor's fast-takeoff shortcut.
            // Keep the separate hit-judgment option available when the HUD is hidden.
            RDC.noHud = !ShowGameplayHudForRun && !ShowHitJudgmentsForRun;
            RDC.noAutoHud = !ShowGameplayHudForRun;
        }

        private void SyncConductorAndCameras()
        {
            ADOBase.conductor.dspTime = controller.Clock.DspTime;
            ADOBase.conductor.songposition_minusi = controller.Clock.SongPosition(ADOBase.conductor.dspTimeSong,
                ADOBase.conductor.song.pitch, ADOBase.conductor.addoffset, ReplayDriver != null ? scrConductor.calibration_i : 0.0);
            if (RandomSeed.HasValue) UnityEngine.Random.InitState(RandomSeed.Value);
            PrepareRenderCamera();
            // Camera Filter Pack components keep their private animation clock
            // while the level is reset. Start every export from the same phase
            // so a second render is visually identical to the first one.
            if (!SelectionStartTileForRun.HasValue) CameraFilterPatch.ResetRuntimeState();
            FrameRateEventPatch.ResetRuntimeState();
            EditorRenderState.Log("after gameplay camera setup", Level);
        }

        private void CaptureRenderState()
        {
            DefaultText = DefaultTextRenderState.Capture(ShowSongTitleForRun,
                ShowCountdownForRun, ShowResultTextForRun, ShowHitJudgmentsForRun, ShowGameplayHudForRun);
            // Replay renders use the same meter path as editor renders with the full HUD.
            if (ShowGameplayHudForRun && (ReplayDriver != null || Editor != null))
                TUFReplayRenderer.Replay.ReplayHitErrorMeter.Activate();
            if (ReplayDriver != null)
            {
                var context = new RenderReplayContext(controller.Clock, Profile.Width, Profile.Height, Profile.VideoFps,
                    Math.Max(1.0 / Profile.VideoFps, TotalFrames / (double)Profile.VideoFps), () => controller.CancellationRequested);
                ReplaySession = new RenderReplaySession(ReplayDriver, context);
                ReplaySession.Begin();
            }
            var renderCanvases = ShowGameplayHudForRun
                ? DefaultText.CaptureCanvases.Concat(TUFReplayRenderer.Replay.ReplayHitErrorMeter.CaptureCanvases())
                : DefaultText.CaptureCanvases;
            Capture = new FrameCapture(Encoder, Profile.Width, Profile.Height, renderCanvases, ShowModOverlayForRun || ShowGameplayHudForRun, ShowGameplayHudForRun, ReplayDriver, Nv12Converter);
            Encoder.Check();
            if (!ShowPlanetRingsForRun)
            {
                PlanetRings = PlanetRingRenderState.Capture();
                Main.Entry.Logger.Log("[Render] Planet ring visibility disabled for this render.");
            }
            if (BgaModeForRun)
            {
                Bga = BgaRenderState.Capture();
                Main.Entry.Logger.Log("[Render] BGA mode enabled: hidden renderers=" + Bga.HiddenRendererCount);
            }
        }

        private void BeginCapturePhase()
        {
            controller.State = RenderState.Rendering;
            DiagnosticStage = "capturing frames";
            // The progress window uses fixed GUI rectangles. Layout is needed
            // again only when the export dialog returns after cleanup.
            preparationTicks = System.Diagnostics.Stopwatch.GetTimestamp() - preparationStartTicks;
            videoPaceOrigin = Time.realtimeSinceStartupAsDouble;
            renderTimer.Start();
            ApplyFramePacing();
            controller.Message = Localization.FormatWithCurrentCulture("rendering-summary", Profile.Width, Profile.Height, Profile.TargetFps, Profile.VideoFps);
            controller.ShowToast(controller.Message, 2f, false);
        }

        private bool ReachedRenderEnd(long timelineFrame)
        {
            if (ReplaySession != null)
            {
                TotalFrames = checked((long)Math.Ceiling(ReplaySession.Context.EndTimeSeconds * Profile.VideoFps));
                if (CapturedFrames >= TotalFrames)
                {
                    if (!ReplayDriver.TerminalReached)
                        throw new InvalidOperationException("Replay ended before the recorded terminal event was reached.");
                    return true;
                }
            }
            else if (SelectionStartTileForRun.HasValue)
            {
                if (timelineFrame > SelectionEndFrameForRun) return true;
            }
            else if (TotalFrames > 0 && CapturedFrames >= TotalFrames)
            {
                var player = ADOBase.controller.playerOne;
                var floors = ADOBase.lm.listFloors;
                if (HasReachedFinalTile(ADOBase.controller, player, floors))
                    return true;

                // Streaming clip lengths may be short; extend the tail until the last tile or safety cap.
                var extensionStep = Math.Max(1L, Profile.VideoFps);
                var extensionLimit = Math.Max(extensionStep, Profile.VideoFps * 30L);
                if (TailExtensionFrames >= extensionLimit)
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
                TailExtensionFrames += extensionStep;
                Main.Entry.Logger.Log(string.Format(
                    "[Render] Final tile not reached; extending render tail by {0} frames ({1:F2}s total).",
                    extensionStep, TailExtensionFrames / (double)Profile.VideoFps));
            }
            if (TotalFrames == 0 && controller.Clock.Time > 10)
                throw new InvalidOperationException("The game did not schedule level playback.");
            return false;
        }

        private bool StartBackgroundFinish()
        {
            Capture.Drain(true);
            var finishingAudio = media.Audio;
            var finishingEncoder = Encoder;
            var hasAudio = finishingAudio != null;
            if (hasAudio) finishingAudio.Complete(TimelineFramesForRun, Profile.VideoFps);
            RenderMedia.StopPlayback();
            finishingAudio?.StopCapture();
            // Capture the finish inputs before starting the worker. Cleanup
            // clears the controller fields when the render is cancelled.
            var publisher = new ReplayVideoPublisher(controller.FFmpegPath, ReplayRequest, ReplayDriver, Profile, ReplayAudioDelaySeconds);
            var ffmpeg = controller.FFmpegPath;
            var partial = PartialPath;
            var wav = AudioPath;
            var encodedAudio = AudioEncodedPath;
            var muxed = MuxPath;
            var output = OutputPath;
            var frames = CapturedFrames;
            var audioCodec = Profile.AudioCodec;
            var hevc = Profile.VideoCodec == VideoCodec.H265;
            var gainDb = media.AudioGainDb;
            var audioDelay = ReplayAudioDelaySeconds;
            var audioOffset = SelectionStartTileForRun.HasValue
                ? SelectionStartFrameForRun / (double)Profile.VideoFps : 0.0;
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
                controller.MarkRecoveryPreserved();
                Main.Entry.Logger.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "[Render] WAV: writes={0:F3}s, queue wait={1:F3}s.",
                    finishingAudio.WavWriteSeconds, finishingAudio.WavQueueWaitSeconds));
                controller.MarkRecoveryPreserved();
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
            return hasAudio;
        }

        private void DeleteFinishTemporaries()
        {
                    RenderRecovery.DeleteTemporary(MuxPath);
                    RenderRecovery.DeleteTemporary(PartialPath); RenderRecovery.DeleteTemporary(AudioPath);
                    RenderRecovery.DeleteTemporary(AudioEncodedPath);
                    RenderRecovery.DeleteTemporary(OutputPath + RenderRecovery.Suffix);
                    controller.ClearPreservedRecovery();
        }

        private void LogRenderSummary()
        {
            var audio = media.Audio;
            Main.Entry.Logger.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "[Render] Completed | {0:N0} frames | {1:F2} s | {2:F1} frames/s | {3:F2}x video speed\n"
                + "  Video      : {6} x {7} | target {4} fps | output {5} fps | {8} Mbps\n"
                + "  Encoding   : {9} | preset {10} | raw {24}\n"
                + "  Audio      : captured={11} | capture {22:F2} s\n"
                + "  Timing     : total {13:F2} s | game {14:F2} s | capture/encoder wait {12:F2} s | finalization {23:F2} s\n"
                + "  Readback   : wait {15:F2} s | latency {16:F2} s | copy {17:F2} s | pending peak {18}\n"
                + "  Encoder    : write {19:F2} s | queue peak {20} | written {21:N0} frames\n"
                + "  Output     : {25}",
                CapturedFrames, ElapsedSeconds, GenerationFps, GenerationFps / Profile.VideoFps,
                Profile.TargetFps, Profile.VideoFps, Profile.Width, Profile.Height, Profile.BitrateMbps, Profile.FfmpegCodec, Profile.FfmpegPreset,
                audio != null, CaptureWaitSeconds,
                TotalRenderSeconds, GameFrameSeconds, controller.ReadbackWaitSeconds, controller.ReadbackLatencySeconds, controller.ReadbackCopySeconds,
                controller.PeakPendingReadbacks, controller.EncoderWriteSeconds, controller.PeakEncoderQueueDepth, controller.WrittenFrames,
                controller.AudioCaptureSeconds, FinalizationSeconds, Encoder.RawPixelFormat.ToString(), OutputPath));
            if (media.LatePlaySoundSchedules > 0)
                Main.Entry.Logger.Log("[Render] Adjusted " + media.LatePlaySoundSchedules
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
                Capture.BindCalls, Capture.BindPropertyWrites,
                previewUiTicks / (double)System.Diagnostics.Stopwatch.Frequency,
                progressUiTicks / (double)System.Diagnostics.Stopwatch.Frequency,
                Capture.EncoderBufferWaitSeconds,
                Encoder.RepeatedFrames, peakWorkingSetBytes / (1024.0 * 1024.0)));
            Main.Entry.Logger.Log("[Render] Camera bind writes by property: " + Capture.BindWriteDetails);
        }

        // Unity's VideoPlayer in GameTime mode never presents a frame while
        // Time.captureFramerate (the render's TargetFps) is at or below the
        // video's own frame rate: the player stays "playing" with frame -1 and
        // the export's background is black. GameTime is the cheaper clock and
        // stays in charge whenever captureFramerate exceeds the video rate;
        // at or below it the player runs on an external clock driven from the
        // deterministic song position instead (ApplyExternalVideoTime).
        // Prepare is asynchronous and frameRate is only known once it
        // completes, so wait for it here: the render clock has not started
        // yet and scrVfxPlus still gates playback on the song starting.
        private IEnumerator ConfigureVideoBackgroundClock()
        {
            var vp = Level != null ? Level.videoBG : null;
            if (vp == null || vp.gameObject == null || !vp.gameObject.activeInHierarchy) yield break;
            bool hasSource;
            try { hasSource = !string.IsNullOrEmpty(vp.url) || vp.clip != null; }
            catch { yield break; }
            if (!hasSource) yield break;
            double deadline = Time.realtimeSinceStartupAsDouble + 10.0;
            while (!vp.isPrepared && Time.realtimeSinceStartupAsDouble < deadline && !controller.CancellationRequested)
                yield return null;
            double frameRate = 0;
            try { frameRate = vp.frameRate; } catch { }
            int captureRate = Profile != null ? Profile.TargetFps : Time.captureFramerate;
            try
            {
                if (frameRate > 0 && captureRate > frameRate)
                {
                    vp.timeUpdateMode = VideoTimeUpdateMode.GameTime;
                    Main.Entry.Logger.Log(string.Format(
                        "[Render] Background video: {0:F2} fps below capture {1} fps; GameTime clock.",
                        frameRate, captureRate));
                }
                else
                {
                    vp.timeReference = VideoTimeReference.ExternalTime;
                    if (vp.canSetSkipOnDrop) vp.skipOnDrop = false;
                    ExternalVideoForRun = true;
                    Main.Entry.Logger.Log(string.Format(
                        "[Render] Background video: {0:F2} fps at or above capture {1} fps; external clock with realtime pacing so the decoder can keep up.",
                        frameRate, captureRate));
                }
            }
            catch (Exception ex)
            {
                ExternalVideoForRun = false;
                Main.Entry.Logger.Log("[Render] Could not configure the background video clock: " + ex.Message);
            }
        }

        // Bounds the accelerated loop to realtime while the external clock is
        // in charge. The native decoder runs on its own thread and keeps
        // working while the main thread sleeps; without the bound it falls
        // behind the externally driven timeline and stops presenting frames.
        private void WaitForVideoPace()
        {
            if (!ExternalVideoForRun) return;
            var target = videoPaceOrigin + controller.Clock.Time;
            while (!controller.CancellationRequested)
            {
                var remaining = target - Time.realtimeSinceStartupAsDouble - 0.002;
                if (remaining <= 0.0) break;
                var milliseconds = (int)Math.Floor(remaining * 1000.0);
                if (milliseconds > 0) System.Threading.Thread.Sleep(milliseconds);
                else System.Threading.Thread.Yield();
            }
        }

        // The external clock mirrors scrVfxPlus's own start calculation, so the
        // frame the game seeks to at playback start is where the external
        // clock continues from. Looping wraps and non-looping playback clamps
        // at the end, matching the player's realtime behaviour.
        private void ApplyExternalVideoTime()
        {
            var vp = Level != null ? Level.videoBG : null;
            if (vp == null) return;
            var cond = ADOBase.conductor;
            var vfx = scrVfxPlus.instance;
            double target;
            if (cond != null)
            {
                double countdown = cond.separateCountdownTime ? cond.crotchetAtStart * cond.adjustedCountdownTicks : 0.0;
                target = cond.songposition_minusi - countdown + (vfx != null ? vfx.vidOffset : 0.0);
            }
            else target = controller.Clock.Time;
            if (double.IsNaN(target) || double.IsInfinity(target)) return;
            target = Math.Max(0.0, target);
            try
            {
                double length = 0;
                try { length = vp.length; } catch { }
                if (length > 0)
                    target = vp.isLooping ? target % length : Math.Min(target, Math.Max(0.0, length - 0.001));
                vp.externalReferenceTime = target;
            }
            catch { }
        }

        internal void ApplyLateUpdateRendering()
        {
            if (ExternalVideoForRun) ApplyExternalVideoTime();
            if (ReplaySession != null && ReplayFrameUnityIndex >= 0 && Time.frameCount >= ReplayFrameUnityIndex)
            {
                ReplayFrameUnityIndex = -1;
                ReplaySession.AfterFrame();
            }
            var start = System.Diagnostics.Stopwatch.GetTimestamp();
            Bga?.Apply();
            var next = System.Diagnostics.Stopwatch.GetTimestamp();
            bgaTicks += next - start;
            PlanetColors?.Apply();
            PlanetRings?.Apply();
            start = System.Diagnostics.Stopwatch.GetTimestamp();
            ringTicks += start - next;
            DefaultText?.Apply();
            next = System.Diagnostics.Stopwatch.GetTimestamp();
            textTicks += next - start;
            ApplyFramePacing();
            next = System.Diagnostics.Stopwatch.GetTimestamp();
            Capture.Bind();
            cameraBindTicks += System.Diagnostics.Stopwatch.GetTimestamp() - next;
        }

        internal void EnsurePlanetColors()
        {
            if (PlanetColors == null && FireColorForRun != null)
                PlanetColors = new PlanetColorRenderState(FireColorForRun, IceColorForRun);
        }

        internal void RecordUiTicks(long ticks)
        {
            previewUiTicks += ticks;
            progressUiTicks += ticks;
        }

        private void MaximizeRenderPerformance()
        {
            try
            {
                var process = System.Diagnostics.Process.GetCurrentProcess();
                processPriorityBefore = process.PriorityClass;
                if (processPriorityBefore != System.Diagnostics.ProcessPriorityClass.High)
                {
                    process.PriorityClass = System.Diagnostics.ProcessPriorityClass.High;
                    processPriorityChanged = true;
                }
            }
            catch (Exception ex)
            {
                Main.Entry.Logger.Log("[Render] Could not raise renderer process priority: " + ex.Message);
            }
        }

        internal void RestoreRenderPerformance()
        {
            if (!processPriorityChanged) return;
            try { System.Diagnostics.Process.GetCurrentProcess().PriorityClass = processPriorityBefore; }
            catch (Exception ex) { Main.Entry.Logger.Log("[Render] Could not restore renderer process priority: " + ex.Message); }
            finally { processPriorityChanged = false; }
        }

        private static void ApplyFramePacing()
        {
            // Game settings or other mods may restore a cap after editor.Play.
            // Do not use -1 here: Unity may resolve it to the display refresh
            // rate, making a 200 Hz monitor a hard render cap.
            if (QualitySettings.vSyncCount != 0) QualitySettings.vSyncCount = 0;
            if (Application.targetFrameRate != RenderTargetFrameRate)
                Application.targetFrameRate = RenderTargetFrameRate;
            if (UnityEngine.Rendering.OnDemandRendering.renderFrameInterval != 1)
                UnityEngine.Rendering.OnDemandRendering.renderFrameInterval = 1;
        }

        private long SimulationFrameForVideoFrame(long videoFrameIndex)
        {
            if (Profile == null || Profile.VideoFps <= 0 || videoFrameIndex <= 0) return 0;
            var exact = videoFrameIndex * (double)Profile.TargetFps / Profile.VideoFps;
            if (exact >= long.MaxValue) return long.MaxValue;
            return Math.Max(0L, (long)Math.Round(exact, MidpointRounding.AwayFromZero));
        }

        private static bool HasReachedFinalTile(scrController controller, scrPlayer player,
            System.Collections.Generic.IList<scrFloor> floors)
        {
            if (controller == null || floors == null || floors.Count == 0) return false;
            var finalFloor = floors[floors.Count - 1];
            if (finalFloor == null) return false;
            var finalSeqId = finalFloor.seqID;
            if (player != null && player.currFloor != null && player.currFloor.seqID >= finalSeqId)
                return true;
            if (controller.currFloor != null && controller.currFloor.seqID >= finalSeqId)
                return true;
            // Some chart endings update scrController.currentSeqID before the
            // player object's currFloor reference catches up (or clear it).
            return controller.currentSeqID >= finalSeqId;
        }

        private void ValidateSelection()
        {
            if (!SelectionStartTileForRun.HasValue) return;
            if (Editor == null)
                throw new InvalidOperationException("A tile selection can only be rendered from the editor.");
            if (SelectionStartTileForRun.Value < 0
                || SelectionEndTileForRun.Value <= SelectionStartTileForRun.Value)
                throw new InvalidOperationException("Select at least two tiles before exporting a selection.");

            var hasStart = false;
            var hasEnd = false;
            foreach (var floor in Editor.floors)
            {
                if (floor == null) continue;
                if (floor.seqID == SelectionStartTileForRun.Value) hasStart = true;
                if (floor.seqID == SelectionEndTileForRun.Value) hasEnd = true;
            }
            if (!hasStart || !hasEnd)
                throw new InvalidOperationException("The selected tile range is no longer available.");
        }

        private void PrepareRenderCamera()
        {
            var camera = scrCamera.instance;
            if (camera == null) return;
            EditorRenderState.SyncBackgroundCameras(camera);
            // Do not call MoveCameraToPlayer or Refocus here. Those methods
            // overwrite the camera state/tweens created by the level's Move
            // Camera events. The game has already applied its normal camera
            // update during the preparation frames; FrameCapture only redirects
            // the existing cameras to the render target.
            var orthoSize = camera.camobj != null && camera.camobj.orthographic
                ? camera.camobj.orthographicSize : float.NaN;
            Main.Entry.Logger.Log(string.Format("[Render] Prepared render camera: zoom={0:F3}, ortho={1:F3}, player={2}",
                camera.zoomSize, orthoSize, ADOBase.controller != null && ADOBase.controller.playerOne != null));
        }

        private void ValidateLoadedLevel()
        {
            if (Level == null)
                throw new InvalidOperationException("No Custom Level instance is available. Open a level in the editor or Custom Level player.");
            if (Level.levelData == null)
                throw new InvalidOperationException("The Custom Level has no loaded chart data.");
            if (Editor != null)
            {
                // scnEditor owns loading and the level maker while editing.
                // scnGame.isLoading is cleared by the gameplay start coroutine;
                // it can remain true for a fully loaded editor chart.
                if (Editor.isLoading)
                    throw new InvalidOperationException("The editor is still loading the chart.");
                if (Level.levelMaker == null || Editor.floors == null || Editor.floors.Count < 2)
                    throw new InvalidOperationException("The editor chart needs at least two tiles.");
            }
            else
            {
                if (Level.isLoading)
                    throw new InvalidOperationException("Custom Level gameplay is still loading. Wait for the start prompt.");
                if (ADOBase.lm == null || ADOBase.lm.listFloors == null || ADOBase.lm.listFloors.Count < 2)
                    throw new InvalidOperationException("Custom Level gameplay has no playable tile path.");
            }
            if (ADOBase.controller == null || ADOBase.conductor == null)
                throw new InvalidOperationException("The gameplay controller or conductor is not ready.");
        }

        private static void AbortStartPrompt()
        {
            var controller = ADOBase.controller;
            var field = AccessTools.Field(typeof(scrController), "waitForStartCoCallCount");
            field.SetValue(controller, (int)field.GetValue(controller) + 1);
            scrUIController.instance.txtPressToStart.GetComponent<scrPressToStart>().HideText();
        }

        internal void OpenOutputFolder()
        {
            var directory = Path.GetDirectoryName(OutputPath);
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
            {
                Main.Entry.Logger.Log("[Render] Could not open render output folder: directory is unavailable.");
                return;
            }

            try
            {
                var windows = Application.platform == RuntimePlatform.WindowsPlayer
                    || Application.platform == RuntimePlatform.WindowsEditor;
                var mac = Application.platform == RuntimePlatform.OSXPlayer
                    || Application.platform == RuntimePlatform.OSXEditor;
                var fileName = windows ? "explorer.exe" : mac ? "open" : "xdg-open";
                var arguments = windows
                    ? "/select,\"" + OutputPath + "\""
                    : mac
                        ? "-R " + QuoteProcessArgument(OutputPath)
                        : QuoteProcessArgument(directory);

                using (var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo {
                    FileName = fileName,
                    Arguments = arguments,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden
                }))
                {
                    if (process == null) throw new InvalidOperationException("The file manager process did not start.");
                }
            }
            catch (Exception ex)
            {
                // Opening a folder is a convenience and must not turn a
                // successfully completed render into a failed one.
                Main.Entry.Logger.Error("[Render] Could not open render output folder: " + ex.Message);
            }
        }

        private static string QuoteProcessArgument(string value)
        {
            return "\"" + (value ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        }

        private void SuspendSkyHook()
        {
            try { restoreSkyHook = SkyHook.SkyHookManager.Instance.isHookActive; }
            catch (DllNotFoundException) { restoreSkyHook = false; return; }
            if (!restoreSkyHook) return;
            SkyHook.SkyHookManager.StopHook();
            RendererController.ClearQueuedInput();
        }

        internal void RestoreSkyHook()
        {
            if (!restoreSkyHook) return;
            SkyHook.SkyHookManager.StartHook();
            restoreSkyHook = false;
        }
    }
}
