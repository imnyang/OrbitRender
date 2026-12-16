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
        public void StartRender()
        {
            StartRender(null);
        }

        internal void StartRender(RenderRequestOptions requestOptions)
        {
            if (Busy || !Main.Enabled) return;
            try { PrepareRenderRequest(requestOptions); }
            catch (Exception ex) { Fail(ex); }
        }

        private void PrepareRenderRequest(RenderRequestOptions requestOptions)
        {
            var hostedReplay = requestOptions?.HostedReplay;
            var replayRequest = hostedReplay?.Request;
            // The host validates the level hash; media can still vanish while the job waits.
            replayRequest?.ValidateMedia();
            Presenter.StopAudioPreview();
            if (!Main.IsBatchMode && FfmpegInstaller.IsDownloading)
            {
                FfmpegInstaller.RequestPrompt();
                Message = FfmpegInstaller.StatusMessage;
                ShowToast(Message, 5f, false);
                return;
            }
            if (!Main.IsBatchMode && FfmpegInstaller.IsAwaitingConsent)
            {
                FfmpegInstaller.RequestPrompt();
                Message = Localization.Get("ffmpeg-installation-requires-your-confirmation-before-r");
                activeRpcJob?.Fail(Message);
                activeRpcJob = null;
                ShowToast(Message, 8f, false);
                return;
            }
            var editorStateReady = run?.EditorStateReady ?? true;
            var activeRun = new RenderRun(this, Media) { EditorStateReady = editorStateReady };
            run = activeRun;
            activeRun.ReplayHost = hostedReplay;
            activeRun.FireColorForRun = requestOptions?.FirePlanetColor;
            activeRun.IceColorForRun = requestOptions?.IcePlanetColor;
            activeRun.ReplayRequest = replayRequest;
            activeRun.ReplayMusicScheduled = false;
            State = RenderState.Preparing;
            activeRun.DiagnosticStage = "encoder preflight";
            lastFailureReport = null;
            ConflictModIds = new string[0];
            HasTimingCompatibilityFailure = false;
            CompletionVisible = false;
            cancellation = false;
            preserveRecovery = false;
            recoveryManifest = null;
            ProgressPercentText = ProgressText = EtaText = SpeedText = "";
            activeRun.StartPreparationTimer();
            encoderFallbackPending = false;
            encoderFallbackReason = null;
            ClearQueuedInput();
            escapeHeldAt = -1;
            forceCancelTriggered = false;
            unfocusedSince = -1f;
            backgroundNoticeShown = false;
            backgroundNoticeText = null;
            Media.ResetForRun();
            var settings = Main.Settings ?? new RendererSettings();
            var chosenOutputDirectory = requestOptions?.OutputDirectory ?? activeRpcJob?.Options?.OutputDirectory;
            activeRun.OutputDirectoryChosenForRun = chosenOutputDirectory != null;
            activeRun.OutputDirectoryForRun = chosenOutputDirectory ?? settings.ResolveOutputDirectory();
            activeRun.NoPreviewForRun = requestOptions?.NoPreview ?? activeRpcJob?.Options?.NoPreview
                ?? !(requestOptions?.ShowCompletionScreen ?? settings.ShowCompletionScreen);
            activeRun.ShowPreviewForRun = requestOptions?.ShowRenderPreview ?? settings.ShowRenderPreview;
            activeRun.BufferPolicyForRun = requestOptions?.BufferPolicy ?? settings.BufferPolicy;
            var rpcOptions = activeRpcJob != null ? activeRpcJob.Options : null;
            activeRun.RandomSeed = requestOptions?.RandomSeed ?? rpcOptions?.RandomSeed;
            activeRun.BgaModeForRun = requestOptions?.BgaMode ?? rpcOptions?.BgaMode ?? settings.BgaMode;
            activeRun.ShowPlanetRingsForRun = requestOptions?.ShowPlanetRings ?? rpcOptions?.ShowPlanetRings
                ?? settings.ShowPlanetRings;
            activeRun.ShowSongTitleForRun = requestOptions?.ShowSongTitle ?? rpcOptions?.ShowSongTitle
                ?? settings.ShowSongTitle;
            activeRun.ShowCountdownForRun = requestOptions?.ShowCountdown ?? rpcOptions?.ShowCountdown
                ?? settings.ShowCountdown;
            activeRun.ShowResultTextForRun = requestOptions?.ShowResultText ?? rpcOptions?.ShowResultText
                ?? settings.ShowResultText;
            activeRun.ShowHitJudgmentsForRun = requestOptions?.ShowHitJudgments ?? rpcOptions?.ShowHitJudgments
                ?? settings.ShowHitJudgments;
            activeRun.ShowModOverlayForRun = requestOptions?.ShowModOverlay ?? rpcOptions?.ShowModOverlay
                ?? settings.ShowModOverlay;
            activeRun.ShowGameplayHudForRun = replayRequest != null || (requestOptions?.ShowAllGameplayHud ?? settings.ShowAllGameplayHud);
            activeRun.FileNameFormatForRun = requestOptions?.FileNameFormat ?? settings.FileNameFormat;
            activeRun.Profile = settings.ResolveProfile(
                requestOptions?.Preset ?? rpcOptions?.Preset,
                requestOptions?.Width ?? rpcOptions?.Width,
                requestOptions?.Height ?? rpcOptions?.Height,
                requestOptions?.TargetFps ?? rpcOptions?.TargetFps,
                requestOptions?.VideoFps ?? rpcOptions?.VideoFps,
                requestOptions?.BitrateMbps ?? rpcOptions?.BitrateMbps,
                requestOptions?.EndDelaySeconds ?? rpcOptions?.EndDelaySeconds,
                requestOptions?.VideoCodec ?? rpcOptions?.VideoCodec,
                requestOptions?.BitDepth ?? rpcOptions?.BitDepth,
                requestOptions?.Encoding,
                requestOptions?.Encoder, requestOptions?.Container, requestOptions?.AudioCodec ?? rpcOptions?.AudioCodec,
                requestOptions?.ProResProfile ?? rpcOptions?.ProResProfile,
                requestOptions?.BitrateMbps == null ? rpcOptions?.BitrateKbps : null);
            var profile = activeRun.Profile;
            Clock = new RenderClock(profile.TargetFps);
            AudioSchedulePatch.ResetRuntimeState();
            Message = Localization.FormatWithCurrentCulture("preparing-render", profile.Width, profile.Height, profile.TargetFps, profile.VideoFps, profile.BitrateMbps, profile.FfmpegCodec);
            Media.CaptureAudio = activeRpcJob != null
                ? activeRpcJob.CaptureAudio
                : requestOptions?.CaptureAudio ?? settings.CaptureAudio;
            Media.AudioGainDb = RendererSettings.ClampAudioGainDb(
                activeRpcJob != null ? activeRpcJob.Options?.AudioGainDb ?? settings.AudioGainDb
                : requestOptions?.AudioGainDb ?? settings.AudioGainDb);
            Main.Entry.Logger.Log("[Render] Render audio: capture=" + Media.CaptureAudio + ", gain="
                + Media.AudioGainDb.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)
                + " dB.");
            activeRun.OpenOutputFolderForRun = requestOptions?.OpenOutputFolder ?? settings.OpenOutputFolder;
            activeRun.SelectionStartTileForRun = requestOptions?.SelectionStartTile;
            activeRun.SelectionEndTileForRun = requestOptions?.SelectionEndTile;
            if (activeRun.SelectionStartTileForRun.HasValue != activeRun.SelectionEndTileForRun.HasValue)
            {
                activeRun.SelectionStartTileForRun = null;
                activeRun.SelectionEndTileForRun = null;
            }
            FFmpegPath = ResolveFfmpegExecutable(settings);
            activeRpcJob?.SetState(RpcJobState.Preparing);
            Message = Localization.Format("checking-value-encoder", profile.FfmpegCodec);
            ShowToast(Message, 4f, false);
            BeginEncoderPreflight();
        }

        private void BeginEncoderPreflight()
        {
            if (Interlocked.CompareExchange(ref encoderPreflightRunning, 1, 0) != 0) return;
            var activeRun = run;
            if (activeRun == null)
            {
                Interlocked.Exchange(ref encoderPreflightRunning, 0);
                return;
            }
            var executable = FFmpegPath;
            var checkProfile = activeRun.Profile;
            var captureAudio = Media.CaptureAudio;
            activeRun.Nv12InputForRun = false;
            try
            {
                var nv12Unavailable = Nv12Converter.UnavailableReason(checkProfile.FfmpegCodec,
                    checkProfile.PixelFormat, checkProfile.Width, checkProfile.Height);
                if (nv12Unavailable != null)
                    Main.Entry.Logger.Log("[Render] NV12 input unavailable; using RGB: " + nv12Unavailable + ".");
                if (!ThreadPool.QueueUserWorkItem(_ =>
                {
                    try
                    {
                        // Probe the input format the render will use. An encoder
                        // that only rejects NV12 still renders from RGB.
                        string nv12Error = null;
                        if (nv12Unavailable == null)
                        {
                            if (FFmpegEncoder.TryValidateVideo(executable, checkProfile.BitrateMbps,
                                checkProfile.FfmpegPreset, checkProfile.FfmpegCodec, checkProfile.PixelFormat,
                                checkProfile.ContainerExtension, !captureAudio, out nv12Error,
                                checkProfile.ProResProfile, RawVideoPixelFormat.Nv12))
                            {
                                encoderPreflightResults.Enqueue(new EncoderPreflightResult(true, null, true));
                                return;
                            }
                        }
                        var success = FFmpegEncoder.TryValidateVideo(executable, checkProfile.BitrateMbps,
                            checkProfile.FfmpegPreset, checkProfile.FfmpegCodec, checkProfile.PixelFormat,
                            checkProfile.ContainerExtension, !captureAudio, out var error, checkProfile.ProResProfile);
                        encoderPreflightResults.Enqueue(new EncoderPreflightResult(success, error, nv12Error: nv12Error));
                    }
                    catch (Exception ex)
                    {
                        encoderPreflightResults.Enqueue(new EncoderPreflightResult(false, ex.Message));
                    }
                })) throw new InvalidOperationException("Could not start the encoder preflight.");
            }
            catch
            {
                Interlocked.Exchange(ref encoderPreflightRunning, 0);
                throw;
            }
        }

        private void ProcessEncoderPreflight()
        {
            if (Interlocked.CompareExchange(ref encoderPreflightRunning, 0, 0) == 0) return;
            if (!encoderPreflightResults.TryDequeue(out var result)) return;
            Interlocked.Exchange(ref encoderPreflightRunning, 0);
            if (cancellation || State != RenderState.Preparing) return;
            var activeRun = run;
            if (activeRun?.Profile == null) return;
            var profile = activeRun.Profile;
            if (result.Success)
            {
                activeRun.Nv12InputForRun = result.Nv12Input;
                if (result.Nv12Error != null)
                    Main.Entry.Logger.Log("[Render] NV12 input unavailable; using RGB: "
                        + profile.FfmpegCodec + " rejected it: " + result.Nv12Error);
                Main.Entry.Logger.Log("[Render] Encoder preflight passed: " + profile.FfmpegCodec
                    + " (" + profile.PixelFormat + ", input " + (result.Nv12Input ? "nv12" : "rgb") + ").");
                try { StartRenderCore(); }
                catch (Exception ex) { Fail(ex); }
                return;
            }

            var reason = string.IsNullOrEmpty(result.Error)
                ? Localization.Get("ffmpeg-could-not-initialize-the-selected-encoder")
                : result.Error;
            var alternate = VideoCodecCatalog.AlternateSoftwareEncoder(profile.FfmpegCodec);
            if (alternate != null)
            {
                Main.Entry.Logger.Log("[Render] " + profile.FfmpegCodec + " is unavailable; trying "
                    + alternate + ": " + reason);
                activeRun.Profile = WithEncoder(profile, alternate);
                try { BeginEncoderPreflight(); }
                catch (Exception ex) { Fail(ex); }
                return;
            }
            if (VideoCodecCatalog.IsHardwareEncoder(profile.FfmpegCodec))
            {
                encoderFallbackPending = true;
                encoderFallbackReason = reason;
                State = RenderState.AwaitingConfirmation;
                Message = Localization.Get("hardware-encoder-failed-use-software-encoder-for-this-r");
                activeRpcJob?.SetState(RpcJobState.AwaitingConfirmation, reason);
                ShowToast(Message, 30f, false);
                Main.Entry.Logger.Error("[Render] Hardware encoder preflight failed: " + reason);
            }
            else
            {
                State = RenderState.Failed;
                Message = Localization.Format("encoder-preflight-failed-value", reason);
                activeRpcJob?.Fail(Message, "render_encoder_unavailable");
                activeRpcJob = null;
                ShowToast(Message, 10f, false);
                Main.Entry.Logger.Error("[Render] " + Message);
            }
        }

        private void StartRenderCore()
        {
            encoderFallbackPending = false;
            var activeRun = run;
            if (activeRun == null) throw new InvalidOperationException("No render run is prepared.");
            activeRun.MarkRenderStarted();
            routine = StartCoroutine(activeRun.GuardedRun());
        }

        private static RenderProfile WithEncoder(RenderProfile profile, string encoder)
            => new RenderProfile(profile.Width, profile.Height, profile.TargetFps, profile.VideoFps, profile.BitrateMbps,
                profile.FfmpegPreset, profile.EndDelaySeconds, encoder,
                profile.VideoCodec, profile.BitDepth, profile.Container, profile.AudioCodec, profile.ProResProfile,
                profile.BitrateKbps);

        internal void ConfirmEncoderFallback()
        {
            var activeRun = run;
            if (!encoderFallbackPending || activeRun?.Profile == null) return;
            var definition = VideoCodecCatalog.Get(activeRun.Profile.VideoCodec);
            activeRun.Profile = WithEncoder(activeRun.Profile, definition.SoftwareEncoder);
            encoderFallbackPending = false;
            encoderFallbackReason = null;
            State = RenderState.Preparing;
            Message = Localization.Get("checking-software-encoder-for-this-render");
            activeRpcJob?.SetState(RpcJobState.Preparing);
            Main.Entry.Logger.Log("[Render] User approved one-render software fallback: " + activeRun.Profile.FfmpegCodec + ".");
            ShowToast(Message, 4f, false);
            try { BeginEncoderPreflight(); }
            catch (Exception ex) { Fail(ex); }
        }

        internal void RejectEncoderFallback()
        {
            if (!encoderFallbackPending) return;
            encoderFallbackPending = false;
            encoderFallbackReason = null;
            State = RenderState.Cancelled;
            Message = Localization.Get("render-cancelled-hardware-encoder-was-unavailable");
            activeRpcJob?.Cancel();
            activeRpcJob = null;
            ShowToast(Message, 8f, false);
            Main.Entry.Logger.Log("[Render] " + Message);
        }

        public void Cancel()
        {
            Queue.Pause();
            if (encoderFallbackPending)
            {
                RejectEncoderFallback();
                return;
            }
            if (State == RenderState.Preparing && routine == null && Interlocked.CompareExchange(ref encoderPreflightRunning, 0, 0) != 0)
            {
                ForceCancel();
                return;
            }
            if (Busy) cancellation = true;
        }

        internal void EnqueueRpcRender(RpcRenderRequest request)
        {
            if (request != null && request.Job != null) rpcCommands.Enqueue(request);
        }

        internal void EnqueueRpcCancel(RpcCancelRequest request)
        {
            if (request != null && !string.IsNullOrEmpty(request.JobId)) rpcCommands.Enqueue(request);
        }

        internal bool ToastVisible => Time.unscaledTime <= toastUntil;
        internal bool CompletionVisible { get; internal set; }

        internal void DismissCompletion()
        {
            CompletionVisible = false;
            toastUntil = float.NegativeInfinity;
        }

        internal void ShowToast(string text, float seconds, bool useGameNotification = true)
        {
            if (State == RenderState.Failed)
            {
                lastFailureReport = lastFailureReport ?? BuildDiagnosticReport(null);
                Queue.Complete(QueueItemState.Failed, OutputPath, Message);
            }
            else if (State == RenderState.Cancelled) Queue.Complete(QueueItemState.Cancelled, OutputPath, Message);
            ToastText = text ?? string.Empty;
            toastUntil = Time.unscaledTime + Mathf.Max(0.5f, seconds);
            if (!Main.IsBatchMode && (State == RenderState.Failed || State == RenderState.Cancelled
                || (State != RenderState.Completed && !Busy && !FfmpegInstaller.IsInstallPromptVisible)))
                Presenter.ShowNotice(ToastText, State == RenderState.Failed, (preserveRecovery || recoveryManifest != null) ? (Action)(() => RetryAudioMux(recoveryManifest ?? OutputPath + RenderRecovery.Suffix)) : null);
        }
        internal void ShowProgressToast()
        {
            if (TotalFrames <= 0) return;
            var progress = 100.0 * CapturedFrames / TotalFrames;
            ProgressPercentText = Localization.FormatWithCurrentCulture("progress-percent", progress);
            ProgressText = Localization.FormatWithCurrentCulture("progress-frames", CapturedFrames, TotalFrames, GenerationFps);
            EtaText = Localization.FormatWithCurrentCulture("progress-eta", FormatDuration(EstimatedRemainingSeconds), FormatFinishTime(EstimatedRemainingSeconds));
            SpeedText = Localization.FormatWithCurrentCulture("progress-speed", RenderSpeedMultiplier, FormatDuration(ElapsedSeconds));
            ToastText = Localization.FormatWithCurrentCulture("progress-toast", progress, CapturedFrames, TotalFrames, GenerationFps, FormatDuration(EstimatedRemainingSeconds));
            toastUntil = Time.unscaledTime + 1.0f;
        }
    }
}
