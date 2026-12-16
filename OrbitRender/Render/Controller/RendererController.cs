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
        public static RendererController Instance { get; private set; }
        public static bool ControlsTime => Instance != null && Instance.run?.Saved != null &&
            (Instance.State == RenderState.Preparing || Instance.State == RenderState.Rendering);
        internal static double InputCalibrationSeconds => Instance != null && Instance.run?.ReplayDriver != null
            ? scrConductor.calibration_i : 0.0;
        internal static bool ReplayActive => Instance != null && Instance.run?.ReplayDriver != null && Instance.Busy;
        internal static bool GameplayHudActive => Instance != null && Instance.run != null
            && Instance.run.ShowGameplayHudForRun && Instance.Busy;
        // The render clock does not advance during preparation. Keep game
        // components that use a patched delta in step with it instead of
        // letting setup frames move animations ahead of output frame zero.
        internal static bool OverlayRefreshOnly => Instance != null && Instance.run != null && Instance.run.OverlayRefreshOnly;
        internal Camera OverlayCamera => run?.Capture?.OverlayCamera;
        internal int OverlayWidth => run?.Profile?.Width ?? Screen.width;
        internal int OverlayHeight => run?.Profile?.Height ?? Screen.height;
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
        internal static bool ShowHitJudgments => Instance != null && Instance.run != null
            && (Instance.run.ShowHitJudgmentsForRun || Instance.run.ShowGameplayHudForRun);
        internal static bool BgaModeActive => Instance != null && Instance.run != null && Instance.run.BgaModeForRun
            && (Instance.State == RenderState.Preparing || Instance.State == RenderState.Rendering
                || Instance.State == RenderState.Finishing);
        public RenderState State { get; internal set; }
        public RenderClock Clock { get; private set; } = new RenderClock();
        public string Message { get; internal set; } = Localization.Get("open-a-custom-level-then-render");
        public string ToastText { get; internal set; } = string.Empty;
        public string ProgressPercentText { get; internal set; } = "";
        public string ProgressText { get; internal set; } = "";
        public string EtaText { get; internal set; } = "";
        public string SpeedText { get; internal set; } = "";
        public string OutputPath => run?.OutputPath ?? string.Empty;
        public string FFmpegPath = "";
        internal Texture RenderPreviewTexture => run?.Capture?.PreviewTexture;
        internal bool ShowPreviewForRun => run?.ShowPreviewForRun ?? false;
        public double GenerationFps => run?.GenerationFps ?? 0;
        public double ElapsedSeconds => run?.ElapsedSeconds ?? 0;
        public double TotalRenderSeconds => run?.TotalRenderSeconds ?? 0;
        public double EstimatedRemainingSeconds => run?.EstimatedRemainingSeconds ?? double.NaN;
        public double RenderSpeedMultiplier => run?.RenderSpeedMultiplier ?? 0;
        public double CaptureWaitSeconds => run?.CaptureWaitSeconds ?? 0;
        public double GameFrameSeconds => run?.GameFrameSeconds ?? 0;
        public double ReadbackWaitSeconds => run?.Capture != null ? run.Capture.ReadbackWaitSeconds : 0;
        public double ReadbackCopySeconds => run?.Capture != null ? run.Capture.ReadbackCopySeconds : 0;
        public double ReadbackLatencySeconds => run?.Capture != null ? run.Capture.ReadbackLatencySeconds : 0;
        public int PendingReadbacks => run?.Capture != null ? run.Capture.PendingReadbacks : 0;
        public int PeakPendingReadbacks => run?.Capture != null ? run.Capture.PeakPendingReadbacks : 0;
        public double EncoderWriteSeconds => run?.Encoder != null ? run.Encoder.WriteSeconds : 0;
        public int EncoderQueueDepth => run?.Encoder != null ? run.Encoder.QueueDepth : 0;
        public int PeakEncoderQueueDepth => run?.Encoder != null ? run.Encoder.PeakQueueDepth : 0;
        public long WrittenFrames => run?.Encoder != null ? run.Encoder.WrittenFrames : 0;
        public double AudioCaptureSeconds => Media.Audio != null ? Media.Audio.CaptureSeconds : 0;
        public double FinalizationSeconds => run?.FinalizationSeconds ?? 0;
        public long TotalFrames => run?.TotalFrames ?? 0;
        public long CapturedFrames => run?.CapturedFrames ?? 0;
        public bool Busy => State == RenderState.Preparing || State == RenderState.Rendering || State == RenderState.Finishing
            || State == RenderState.AwaitingConfirmation
            || rpcLoadRoutine != null || editorRecoveryRoutine != null || Interlocked.CompareExchange(ref encoderPreflightRunning, 0, 0) != 0;
        internal bool EncoderFallbackPending => encoderFallbackPending;
        internal string EncoderFallbackReason => encoderFallbackReason ?? string.Empty;
        internal double MusicActivationDsp(scrConductor conductor)
        {
            return conductor.dspTimeSong;
        }

        private RenderRun run;
        private RenderMedia media;
        internal RenderMedia Media => media ?? (media = new RenderMedia(this));
        internal RenderRun CurrentRun => run;
        internal int? RandomSeedForRun => run?.RandomSeed;
        internal RenderProfile CompletedProfile => run?.Profile;
        internal double? FinishingProgress => run?.FinishingProgress;
        internal string FinishingStageName => run?.FinishingStageName;

        // Controller/orchestration state shared across start, jobs, cleanup and UI.
        private Coroutine routine;
        private Coroutine editorRecoveryRoutine;
        private bool shuttingDown;
        private bool cancellation;
        private bool preserveRecovery;
        private bool recoveryRunning;
        private string recoveryManifest;
        private string pendingRecoveryManifest;
        private float toastUntil;
        // Warns once per continuous background episode while a render is
        // running: an unfocused Unity player can drop to the display refresh
        // rate instead of the render target rate.
        private const float BackgroundNoticeDelaySeconds = 5f;
        private float unfocusedSince = -1f;
        private bool backgroundNoticeShown;
        private string backgroundNoticeText;
        private string lastFailureReport;
        internal string[] ConflictModIds { get; private set; } = new string[0];
        internal bool HasTimingCompatibilityFailure { get; private set; }
        internal static RenderQueue Queue { get; } = new RenderQueue();
        private long escapeHeldAt = -1;
        private bool forceCancelTriggered;
        private readonly ConcurrentQueue<object> rpcCommands = new ConcurrentQueue<object>();
        private readonly ConcurrentQueue<EncoderPreflightResult> encoderPreflightResults =
            new ConcurrentQueue<EncoderPreflightResult>();
        private readonly ConcurrentQueue<System.Threading.Tasks.Task<string>> recoveryResults =
            new ConcurrentQueue<System.Threading.Tasks.Task<string>>();
        private Coroutine rpcLoadRoutine;
        private RpcRenderJob activeRpcJob;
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

        internal bool CancellationRequested => cancellation;

        internal void MarkRecoveryPreserved() { preserveRecovery = true; }
        internal void ClearPreservedRecovery() { preserveRecovery = false; }

        internal void HoldToast(string text, float seconds)
        {
            ToastText = text ?? string.Empty;
            toastUntil = Time.unscaledTime + seconds;
        }

        internal void OpenOutputFolder() { run?.OpenOutputFolder(); }

        // Game/audio patches keep using the controller facade while the media
        // session owns the actual scheduling state.
        internal void ClampLatePlaySoundSchedule(ref double time) => Media.ClampLatePlaySoundSchedule(ref time);
        internal void ScheduleAudio(scrConductor conductor) => Media.ScheduleAudio(run, conductor);
        internal void ScrubReplayAudio(scrConductor conductor, double songTime) => Media.ScrubReplayAudio(conductor, songTime);
        internal void MusicScheduled() => Media.MusicScheduled(run);

        private void Awake() { Instance = this; useGUILayout = false; }
    }
}
