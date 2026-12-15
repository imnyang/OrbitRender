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
using OrbitRender.UI.Export;
using OrbitRender.UI.Modals;
using OrbitRender.UI.Screens;
using OrbitRender.UI.Toolkit;
using TUFReplayRenderer.Replay;

namespace OrbitRender.Render.Controller
{
    public enum RenderState { Idle, Preparing, Rendering, Finishing, Completed, Failed, Cancelled, AwaitingConfirmation }

    [DefaultExecutionOrder(32000)]
    public sealed partial class RendererController : MonoBehaviour
    {
        // Application.targetFrameRate = -1 lets Unity choose the platform's
        // default rate. On desktop that can follow the monitor refresh rate
        // (for example, exactly 200 Hz), which unintentionally caps rendering
        // even when vSync is disabled.
        private const int RenderTargetFrameRate = 6000;
        private static readonly WaitForEndOfFrame EndOfFrame = new WaitForEndOfFrame();
        public static RendererController Instance { get; private set; }
        public static bool ControlsTime => Instance != null && Instance.saved != null &&
            (Instance.State == RenderState.Preparing || Instance.State == RenderState.Rendering);
        internal static double InputCalibrationSeconds => Instance != null && Instance.replayDriver != null
            ? scrConductor.calibration_i : 0.0;
        internal static bool ReplayActive => Instance != null && Instance.replayDriver != null && Instance.Busy;
        internal static bool GameplayHudActive => Instance != null && Instance.showGameplayHudForRun && Instance.Busy;
        // The render clock does not advance during preparation. Keep game
        // components that use a patched delta in step with it instead of
        // letting setup frames move animations ahead of output frame zero.
        internal static bool OverlayRefreshOnly => Instance != null && Instance.overlayRefreshOnly;
        private bool overlayRefreshOnly;
        internal Camera OverlayCamera => capture?.OverlayCamera;
        internal int OverlayWidth => profile?.Width ?? Screen.width;
        internal int OverlayHeight => profile?.Height ?? Screen.height;
        internal static float DeterministicDelta => !OverlayRefreshOnly && ControlsTime && Instance.State == RenderState.Rendering
            ? 1f / Instance.Clock.Fps : 0f;
        // Block game/editor input for every render phase, including encoder
        // preflight and finalization. ControlsTime is intentionally narrower
        // because it only describes simulation ownership.
        /// <summary>UI bridge; replaced by Main with the UI Toolkit presenter outside batch mode.</summary>
        internal static IRenderPresenter Presenter = NullRenderPresenter.Instance;
        private static bool ModalInputBlocked => (Instance != null && Instance.Busy)
            || Presenter.ModalOpen;
        internal static bool InputBlocked => ModalInputBlocked || Presenter.OverlayBlocksInput;
        internal static bool PointerInputBlocked => ModalInputBlocked || Presenter.OverlayBlocksPointer;
        internal static bool ShowHitJudgments => Instance != null && (Instance.showHitJudgmentsForRun || Instance.showGameplayHudForRun);
        internal static bool BgaModeActive => Instance != null && Instance.bgaModeForRun
            && (Instance.State == RenderState.Preparing || Instance.State == RenderState.Rendering
                || Instance.State == RenderState.Finishing);
        public RenderState State { get; private set; }
        public RenderClock Clock { get; private set; } = new RenderClock();
        public string Message { get; private set; } = Localization.Get("open-a-custom-level-then-render");
        public string ToastText { get; private set; } = string.Empty;
        public string ProgressPercentText { get; private set; } = "";
        public string ProgressText { get; private set; } = "";
        public string EtaText { get; private set; } = "";
        public string SpeedText { get; private set; } = "";
        public string OutputPath { get; private set; } = "";
        public string FFmpegPath = "";
        internal Texture RenderPreviewTexture => capture != null ? capture.PreviewTexture : null;
        internal bool ShowPreviewForRun => showPreviewForRun;
        private readonly System.Diagnostics.Stopwatch renderTimer = new System.Diagnostics.Stopwatch();
        public double GenerationFps => renderTimer.Elapsed.TotalSeconds > 0 ? CapturedFrames / renderTimer.Elapsed.TotalSeconds : 0;
        public double ElapsedSeconds => renderTimer.Elapsed.TotalSeconds;
        public double TotalRenderSeconds => totalRenderTicks / (double)System.Diagnostics.Stopwatch.Frequency;
        public double EstimatedRemainingSeconds
        {
            get
            {
                if (TotalFrames <= 0 || CapturedFrames <= 0 || GenerationFps <= 0) return double.NaN;
                return Math.Max(0.0, (TotalFrames - CapturedFrames) / GenerationFps);
            }
        }
        public double RenderSpeedMultiplier => profile != null && profile.VideoFps > 0
            ? GenerationFps / profile.VideoFps : 0;
        public double CaptureWaitSeconds { get; private set; }
        public double GameFrameSeconds => gameFrameTicks / (double)System.Diagnostics.Stopwatch.Frequency;
        public double ReadbackWaitSeconds => capture != null ? capture.ReadbackWaitSeconds : 0;
        public double ReadbackCopySeconds => capture != null ? capture.ReadbackCopySeconds : 0;
        public double ReadbackLatencySeconds => capture != null ? capture.ReadbackLatencySeconds : 0;
        public int PendingReadbacks => capture != null ? capture.PendingReadbacks : 0;
        public int PeakPendingReadbacks => capture != null ? capture.PeakPendingReadbacks : 0;
        public double EncoderWriteSeconds => encoder != null ? encoder.WriteSeconds : 0;
        public int EncoderQueueDepth => encoder != null ? encoder.QueueDepth : 0;
        public int PeakEncoderQueueDepth => encoder != null ? encoder.PeakQueueDepth : 0;
        public long WrittenFrames => encoder != null ? encoder.WrittenFrames : 0;
        public double AudioCaptureSeconds => audio != null ? audio.CaptureSeconds : 0;
        public double FinalizationSeconds => finalizationTicks / (double)System.Diagnostics.Stopwatch.Frequency;
        public long TotalFrames { get; private set; }
        public long CapturedFrames { get; private set; }
        public bool Busy => State == RenderState.Preparing || State == RenderState.Rendering || State == RenderState.Finishing
            || State == RenderState.AwaitingConfirmation
            || rpcLoadRoutine != null || editorRecoveryRoutine != null || Interlocked.CompareExchange(ref encoderPreflightRunning, 0, 0) != 0;
        internal bool EncoderFallbackPending => encoderFallbackPending;
        internal string EncoderFallbackReason => encoderFallbackReason ?? string.Empty;
        internal double MusicActivationDsp(scrConductor conductor)
        {
            return conductor.dspTimeSong;
        }
        private FrameCapture capture;
        private FFmpegEncoder encoder;
        private Nv12Converter nv12Converter;
        private bool nv12InputForRun;
        private string fileNameFormatForRun;
        private RenderGameState saved;
        private JrpRenderGuard jrpRenderGuard;
        // The hosted replay request and the host adapter bound when its job was created.
        private HostedReplayRequest replayRequest;
        private HostedReplayDriver replayHost;
        // Set where the replay starts driving the render, as the recorded driver was.
        private HostedReplayDriver replayDriver;
        private TUFReplayRenderer.Replay.OptionalModClock replayOverlayClock;
        private RenderReplaySession replaySession;
        private int replayFrameUnityIndex = -1;
        private bool replayMusicScheduled;
        private Coroutine routine;
        private Coroutine editorRecoveryRoutine;
        private bool editorStateReady = true;
        private bool shuttingDown;
        private scnGame level;
        private scnEditor editor;
        private bool cancellation;
        private string partialPath;
        private bool preserveRecovery;
        private bool recoveryRunning;
        private string recoveryManifest;
        private string pendingRecoveryManifest;
        private string audioPath, audioEncodedPath, muxPath;
        private UnityWebRequest songRequest;
        private UnityWebRequest pendingSongRequest;
        private CalibrationPreset overriddenCalibrationPreset;
        private int overriddenInputOffset;
        private bool inputOffsetOverridden;
        private bool restoreSkyHook;
        private GameAudioCapture audio;
        private BgaRenderState bga;
        private PlanetRingRenderState planetRings;
        private PlanetColorRenderState planetColors;
        private string fireColorForRun, iceColorForRun;
        private DefaultTextRenderState defaultText;
        private bool bgaModeForRun;
        private bool showPlanetRingsForRun;
        private bool showSongTitleForRun;
        private bool showCountdownForRun;
        private bool showResultTextForRun;
        private bool showHitJudgmentsForRun;
        private bool showGameplayHudForRun;
        private bool showModOverlayForRun;
        private double scheduledMusicStartDsp;
        private double scheduledMusicLengthSeconds;
        private float toastUntil;
        // Warns once per continuous background episode while a render is
        // running: an unfocused Unity player can drop to the display refresh
        // rate instead of the render target rate.
        private const float BackgroundNoticeDelaySeconds = 5f;
        private float unfocusedSince = -1f;
        private bool backgroundNoticeShown;
        private string backgroundNoticeText;
        private bool captureAudioForRun;
        private float audioGainDbForRun;
        private bool showPreviewForRun;
        private FrameBufferPolicy bufferPolicyForRun;
        private string outputDirectoryForRun;
        // True when the caller passed this render's folder, rather than OrbitRender's own setting.
        private bool outputDirectoryChosenForRun;
        private string lastFailureReport;
        private string diagnosticStage = "not started";
        internal string[] ConflictModIds { get; private set; } = new string[0];
        internal bool HasTimingCompatibilityFailure { get; private set; }
        internal static RenderQueue Queue { get; } = new RenderQueue();
        private bool audioRealtimePacing;
        private double audioPacingOrigin;
        private long latePlaySoundSchedules;
        private bool openOutputFolderForRun;
        private bool noPreviewForRun;
        private int? selectionStartTileForRun;
        private int? selectionEndTileForRun;
        private long selectionStartFrameForRun;
        private long selectionEndFrameForRun;
        private long timelineFramesForRun;
        private RenderProfile profile;
        internal RenderProfile CompletedProfile => profile;
        private long escapeHeldAt = -1;
        private bool forceCancelTriggered;
        private bool processPriorityChanged;
        private System.Diagnostics.ProcessPriorityClass processPriorityBefore;
        private long gameFrameTicks;
        private long preparationStartTicks, preparationTicks;
        private long bgaTicks, ringTicks, textTicks, cameraBindTicks;
        private long previewUiTicks, progressUiTicks;
        private long peakWorkingSetBytes;
        private long finalizationTicks;
        private long totalRenderStartTicks, totalRenderTicks;
        private long tailExtensionFrames;
        private readonly ConcurrentQueue<object> rpcCommands = new ConcurrentQueue<object>();
        private readonly ConcurrentQueue<EncoderPreflightResult> encoderPreflightResults =
            new ConcurrentQueue<EncoderPreflightResult>();
        private Coroutine rpcLoadRoutine;
        private RpcRenderJob activeRpcJob;
        private double nextProgressUpdateAt;
        private bool encoderFallbackPending;
        private string encoderFallbackReason;
        private int encoderPreflightRunning;

        private sealed class EncoderPreflightResult
        {
            internal readonly bool Success;
            internal readonly string Error;
            internal readonly bool Nv12Input;
            // Why the encoder rejected NV12 although the GPU can deliver it.
            internal readonly string Nv12Error;

            internal EncoderPreflightResult(bool success, string error, bool nv12Input = false, string nv12Error = null)
            {
                Nv12Input = nv12Input;
                Nv12Error = nv12Error;
                Success = success;
                Error = error;
            }
        }

        private void Awake() { Instance = this; useGUILayout = false; }
    }
}
