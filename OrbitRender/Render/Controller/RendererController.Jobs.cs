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
        internal static string ResolveFfmpegExecutable(RendererSettings settings)
        {
            var configured = settings != null ? settings.ResolveFfmpegExecutable(Main.Entry.Path) : string.Empty;
            if (!string.IsNullOrEmpty(configured)) return configured;

            var windows = Application.platform == RuntimePlatform.WindowsPlayer
                || Application.platform == RuntimePlatform.WindowsEditor;
            var names = windows ? new[] { "ffmpeg.exe", "ffmpeg" } : new[] { "ffmpeg", "ffmpeg.exe" };

            // Let the operating system resolve a system-installed FFmpeg from
            // PATH when the user explicitly enables it.
            if (settings != null && settings.UseSystemFfmpeg) return names[0];

            var shared = FfmpegInstaller.GetInstalledExecutable();
            if (!string.IsNullOrEmpty(shared) && File.Exists(shared)) return shared;

            var candidates = new[]
            {
                Path.Combine(Main.Entry.Path, names[0]),
                Path.Combine(Main.Entry.Path, names[1])
            };
            foreach (var local in candidates)
            {
                if (File.Exists(local)) return local;
            }

            return string.Empty;
        }

        internal static string FormatDuration(double seconds)
        {
            if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0) return "calculating...";
            var span = TimeSpan.FromSeconds(Math.Max(0.0, seconds));
            if (span.TotalHours >= 1) return span.ToString(@"h\:mm\:ss");
            return span.ToString(@"mm\:ss");
        }

        internal static string FormatFinishTime(double seconds)
        {
            if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0) return "--:--:--";
            return DateTime.Now.AddSeconds(seconds).ToString("HH:mm:ss");
        }

        private void ProcessRpcCommands()
        {
            while (rpcCommands.TryDequeue(out var command))
            {
                var render = command as RpcRenderRequest;
                if (render != null)
                {
                    if (activeRpcJob != null || Busy || Queue.IsRunning || Queue.Active != null)
                    {
                        render.Job.Fail("A render is already in progress.");
                        continue;
                    }
                    activeRpcJob = render.Job;
                    cancellation = false;
                    activeRpcJob.SetState(RpcJobState.Loading);
                    rpcLoadRoutine = StartCoroutine(LoadRpcLevelAndStart(render.Job));
                    continue;
                }

                var cancel = command as RpcCancelRequest;
                if (cancel != null && activeRpcJob != null &&
                    string.Equals(activeRpcJob.Id, cancel.JobId, StringComparison.OrdinalIgnoreCase))
                {
                    Cancel();
                }
            }
        }

        private IEnumerator LoadRpcLevelAndStart(RpcRenderJob job)
        {
            var core = LoadRpcLevelAndStartCore(job);
            while (true)
            {
                object next = null;
                bool hasNext;
                Exception failure = null;
                try
                {
                    hasNext = core.MoveNext();
                    if (hasNext) next = core.Current;
                }
                catch (Exception ex)
                {
                    hasNext = false;
                    failure = ex;
                }
                if (failure != null)
                {
                    HandleRpcPreparationFailure(job, failure);
                    yield break;
                }
                if (!hasNext) yield break;
                yield return next;
            }
        }

        private IEnumerator LoadRpcLevelAndStartCore(RpcRenderJob job)
        {
            if (FfmpegInstaller.IsAwaitingConsent)
                throw new InvalidOperationException("FFmpeg installation requires user confirmation before an RPC render can start.");
            while (FfmpegInstaller.IsDownloading)
            {
                if (cancellation) throw new OperationCanceledException();
                yield return null;
            }
            if (!File.Exists(job.LevelPath))
                throw new FileNotFoundException("Level file does not exist.", job.LevelPath);

            var waitFrames = 0;
            var editorDeadline = Time.realtimeSinceStartup + 60f;
            var sceneRequested = false;
            Main.Entry.Logger.Log("[Render] RPC preparing level: " + job.LevelPath + ", loader=" + (scrLoader.instance != null));
            while (ADOBase.editor == null || (sceneRequested && !ADOBase.isLevelEditor))
            {
                if (cancellation) throw new OperationCanceledException();
                if (!sceneRequested && (waitFrames == 0 || waitFrames % 30 == 0)
                    && (scrLoader.instance != null || ADOBase.loader != null || ADOBase.controller != null || ADOBase.customLevel != null))
                {
                    try
                    {
                        OpenLevelEditorScene();
                        sceneRequested = true;
                        Main.Entry.Logger.Log("[Render] RPC requested scnEditor scene.");
                    }
                    catch (Exception ex)
                    {
                        Main.Entry.Logger.Log("[Render] Waiting for the game loader before opening the editor: " + ex.Message);
                    }
                }
                waitFrames++;
                if (waitFrames > 36000 || Time.realtimeSinceStartup > editorDeadline)
                    throw new TimeoutException("The level editor did not become available within 60 seconds.");
                yield return null;
            }

            var targetEditor = ADOBase.editor;
            if (targetEditor.playMode) targetEditor.SwitchToEditMode();
            var previousLevel = targetEditor.customLevel;
            targetEditor.OpenLevel(job.LevelPath);
            Main.Entry.Logger.Log("[Render] RPC dispatched editor.OpenLevel: customLevel=" + (previousLevel != null)
                + ", isLoading=" + targetEditor.isLoading);

            var sawLoading = false;
            var loaded = false;
            var loadDeadline = Time.realtimeSinceStartup + 120f;
            for (var frame = 0; frame < 72000 && Time.realtimeSinceStartup <= loadDeadline; frame++)
            {
                if (cancellation) throw new OperationCanceledException();
                yield return null;
                targetEditor = ADOBase.editor;
                if (targetEditor == null) continue;
                if (targetEditor.isLoading) sawLoading = true;
                var loadedLevel = targetEditor.customLevel;
                if (!targetEditor.isLoading && loadedLevel != null && loadedLevel.levelData != null
                    && targetEditor.floors != null && targetEditor.floors.Count > 1
                    && (sawLoading || loadedLevel != previousLevel
                        || (frame >= 5 && PathsEqual(loadedLevel.levelPath, job.LevelPath))))
                {
                    loaded = true;
                    break;
                }
            }
            if (!loaded)
            {
                var finalEditor = ADOBase.editor;
                var finalLevel = finalEditor != null ? finalEditor.customLevel : null;
                Main.Entry.Logger.Log("[Render] RPC level load state: editor=" + (finalEditor != null)
                    + ", isLoading=" + (finalEditor != null && finalEditor.isLoading)
                    + ", levelData=" + (finalLevel != null && finalLevel.levelData != null)
                    + ", floors=" + (finalEditor != null && finalEditor.floors != null ? finalEditor.floors.Count.ToString() : "null")
                    + ", previousSame=" + (finalLevel == previousLevel)
                    + ", path=" + (finalLevel != null ? finalLevel.levelPath : "null"));
                throw new TimeoutException("The requested level did not finish loading in the editor.");
            }
            if (cancellation) throw new OperationCanceledException();

            job.SetState(RpcJobState.Preparing);
            rpcLoadRoutine = null;
            StartRender(new RenderRequestOptions { HostedReplay = job.HostedReplay });
        }

        private static void OpenLevelEditorScene()
        {
            if (scrLoader.instance != null) scrLoader.instance.GoToLevelEditor();
            else if (ADOBase.loader != null) ADOBase.loader.GoToLevelEditor();
            else if (ADOBase.controller != null) ADOBase.controller.GoToLevelEditor();
            else if (ADOBase.customLevel != null) ADOBase.customLevel.GoToLevelEditor();
            else throw new InvalidOperationException("The game loader is not ready.");
        }

        internal static bool PathsEqual(string left, string right)
        {
            if (string.IsNullOrEmpty(left) || string.IsNullOrEmpty(right)) return false;
            var comparison = Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            try { return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), comparison); }
            catch { return string.Equals(left, right, comparison); }
        }

        private void HandleRpcPreparationFailure(RpcRenderJob job, Exception ex)
        {
            rpcLoadRoutine = null;
            if (ex is OperationCanceledException)
            {
                State = RenderState.Cancelled;
                Message = Localization.Get("render-cancelled");
                job.Cancel();
            }
            else
            {
                State = RenderState.Failed;
                Message = ex.Message + ((preserveRecovery || recoveryManifest != null) ? "\n" + Localization.Format("recovery-preserved", recoveryManifest ?? OutputPath + RenderRecovery.Suffix) : "");
                job.Fail(DescribeFailure(ex));
                ShowToast(Localization.Format("render-failed-value", Message), 10f);
                Main.Entry.Logger.Error("[Render] RPC render preparation: " + ex);
            }
            activeRpcJob = null;
        }

        internal void StartRenderQueue()
        {
            if (Busy || !Queue.HasPending) return;
            Presenter.DismissCompletion();
            DismissCompletion();
            Queue.Start();
        }

        private void UpdateRenderQueue()
        {
            if (!Main.Enabled || shuttingDown || Busy || routine != null || activeRpcJob != null) return;
            if (Queue.Active != null)
            {
                var finished = Queue.Active;
                if (State == RenderState.Completed) Queue.Complete(QueueItemState.Completed, OutputPath, null);
                else if (State == RenderState.Cancelled) Queue.Complete(QueueItemState.Cancelled, OutputPath, Message);
                else if (State == RenderState.Failed) Queue.Complete(QueueItemState.Failed, OutputPath, Message);
                else return;
                if (!Queue.IsRunning && State == RenderState.Completed)
                {
                    CompletionVisible = !(run?.NoPreviewForRun ?? true);
                    if (finished.Options.OpenOutputFolder == true) OpenOutputFolder();
                }
            }
            if (!Queue.IsRunning || Presenter.NoticeOrExportOpen) return;
            var next = Queue.BeginNext(ADOBase.editor != null && ADOBase.editor.customLevel != null ? ADOBase.editor.customLevel.levelData : null);
            if (next == null)
            {
                if (Queue.HasPending) Presenter.ShowNotice(Localization.Get("queue-level-changed"));
                return;
            }
            DismissCompletion();
            Presenter.DismissCompletion();
            var options = next.Options;
            options.OpenOutputFolder = false;
            try {
                StartRender(options);
                if (State == RenderState.Idle || State == RenderState.Completed || State == RenderState.Cancelled)
                    Fail(new InvalidOperationException(Message));
            }
            catch (Exception ex) { Fail(ex); }
        }

        internal string DiagnosticReport => lastFailureReport ?? BuildDiagnosticReport(null);

        private string BuildDiagnosticReport(Exception error)
        {
            var activeRun = run;
            var profile = activeRun?.Profile;
            var replayRequest = activeRun?.ReplayRequest;
            var report = new System.Text.StringBuilder();
            report.AppendLine("OrbitRender " + (Main.Entry?.Info.Version ?? "unknown (mod metadata unavailable)"));
            report.AppendLine("Time: " + DateTime.Now.ToString("O"));
            report.Append(DiagnosticContext.Capture());
            report.AppendLine("System: " + SystemInfo.operatingSystem + "; Unity " + Application.unityVersion);
            report.AppendLine("GPU: " + SystemInfo.graphicsDeviceName + "; " + SystemInfo.graphicsDeviceType);
            report.AppendLine("State: " + State + "; frames " + CapturedFrames + "/" + TotalFrames);
            report.AppendLine("Stage: " + (activeRun != null ? activeRun.DiagnosticStage : "not started")
                + "; elapsed=" + ElapsedSeconds + " s; clock=" + Clock.Time
                + "; written frames=" + WrittenFrames + "; pending readbacks=" + PendingReadbacks
                + "; encoder queue=" + EncoderQueueDepth);
            report.Append(DiagnosticContext.Storage(activeRun?.OutputDirectoryForRun ?? Main.Settings?.ResolveOutputDirectory()));
            report.AppendLine("Render mode: " + (replayRequest != null ? "hosted replay" : "level / editor")
                + "; time controlled=" + ControlsTime + "; editor ready=" + (activeRun?.EditorStateReady ?? true));
            if (replayRequest != null)
            {
                report.AppendLine("Replay: level=" + replayRequest.LevelPath + "; SHA256=" + replayRequest.LevelFileSha256
                    + "; start tile=" + replayRequest.StartTile + "; input offset ms=" + replayRequest.GameInputOffsetMs
                    + "; won time us=" + replayRequest.WonTimeUs + "; recorded media=" + replayRequest.HasMedia);
                report.AppendLine("Replay warnings: " + string.Join("; ", replayRequest.Warnings));
            }
            var diagnosticLevel = activeRun?.Level ?? (ADOBase.editor != null ? ADOBase.editor.customLevel : ADOBase.customLevel);
            report.AppendLine("Level: " + (diagnosticLevel != null ? diagnosticLevel.levelPath : "not resolved"));
            report.AppendLine("Output: " + (string.IsNullOrEmpty(OutputPath) ? "not allocated yet" : OutputPath));
            report.AppendLine("FFmpeg: " + FFmpegPath);
            if (profile != null)
                report.AppendLine(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "Profile: {0}x{1}; game {2} FPS; video {3} FPS; {4} Mbps; {5}; {6}; {7}; {8}",
                    profile.Width, profile.Height, profile.TargetFps, profile.VideoFps, profile.BitrateMbps,
                    profile.FfmpegCodec, profile.PixelFormat, profile.ContainerExtension, profile.FfmpegPreset));
            report.AppendLine("Audio: " + Media.CaptureAudio + "; gain " + Media.AudioGainDb
                + "; codec " + (profile != null ? profile.AudioCodec.ToString() : ""));
            report.AppendLine("BGA: " + (activeRun?.BgaModeForRun ?? false) + "; buffers: "
                + (activeRun != null ? activeRun.BufferPolicyForRun.ToString() : "none"));
            report.AppendLine("Queue: " + (Queue.Active != null ? Queue.Active.Label : "none"));
            report.AppendLine("Encoder fallback: " + (string.IsNullOrEmpty(encoderFallbackReason) ? "none" : encoderFallbackReason));
            report.AppendLine("Recovery: " + (recoveryManifest ?? (preserveRecovery ? OutputPath + RenderRecovery.Suffix : "none")));
            report.AppendLine("Message: " + Message);
            report.AppendLine("Error: " + (error != null ? error.ToString() : "none"));
            for (var cause = error; cause != null; cause = cause.InnerException)
                if (cause.Data.Contains("OrbitRender.TimingCompatibility"))
                    report.AppendLine("Timing compatibility details:\n" + cause.Data["OrbitRender.TimingCompatibility"]);
            report.AppendLine(activeRun?.Encoder != null ? activeRun.Encoder.DiagnosticReport : "Encoder: not created / already released");
            report.AppendLine(DiagnosticContext.RecentLogs());
            return report.ToString();
        }

        internal void RetryAudioMux(string manifest)
        {
            if (Busy)
            {
                if (State == RenderState.Failed && editorRecoveryRoutine != null) pendingRecoveryManifest = manifest;
                return;
            }
            var activeRun = run ?? (run = new RenderRun(this, Media));
            var executable = ResolveFfmpegExecutable(Main.Settings);
            recoveryRunning = true;
            recoveryManifest = manifest;
            activeRun.PartialPath = activeRun.AudioPath = activeRun.AudioEncodedPath = activeRun.MuxPath = null;
            activeRun.OutputPath = string.Empty;
            CompletionVisible = false;
            activeRun.TotalFrames = activeRun.CapturedFrames = 0;
            activeRun.ResetRenderTimer();
            preserveRecovery = false;
            State = RenderState.Finishing;
            Message = Localization.Get("recovery-running");
            ShowToast(Message, 120f, false);
            System.Threading.Tasks.Task.Run(() => RenderRecovery.Retry(executable, manifest))
                .ContinueWith(result => recoveryResults.Enqueue(result));
        }

        private void UpdateRpcJob()
        {
            var job = activeRpcJob;
            if (job == null) return;
            job.SetProgress(CapturedFrames, TotalFrames, OutputPath);
            if (rpcLoadRoutine != null) job.SetState(RpcJobState.Loading);
            else if (State == RenderState.AwaitingConfirmation) job.SetState(RpcJobState.AwaitingConfirmation, EncoderFallbackReason);
            else if (State == RenderState.Preparing) job.SetState(RpcJobState.Preparing);
            else if (State == RenderState.Rendering) job.SetState(RpcJobState.Rendering);
            else if (State == RenderState.Finishing)
            {
                job.SetState(RpcJobState.Finishing);
                job.SetFinishing(FinishingStageName, FinishingProgress);
            }
            else if (State == RenderState.Completed)
            {
                job.SetState(RpcJobState.Completed);
                job.SetProgress(CapturedFrames, TotalFrames, OutputPath);
            }
            else if (State == RenderState.Cancelled) job.Cancel();
            else if (State == RenderState.Failed) job.Fail(Message);

            if (rpcLoadRoutine == null && routine == null && !Busy &&
                (State == RenderState.Completed || State == RenderState.Cancelled || State == RenderState.Failed))
                activeRpcJob = null;
        }

    }
}
