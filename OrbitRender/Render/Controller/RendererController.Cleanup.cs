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
using OrbitRender.UI.Toolkit;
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
        internal void Fail(Exception ex)
        {
            for (var cause = ex; cause != null; cause = cause.InnerException)
            {
                if (cause.Data["OrbitRender.ConflictModIds"] is string[] ids) ConflictModIds = ids;
                if (cause.Data.Contains("OrbitRender.TimingCompatibility")) HasTimingCompatibilityFailure = true;
            }
            lastFailureReport = BuildDiagnosticReport(ex);
            State = RenderState.Failed;
            Message = ex.Message + ((preserveRecovery || recoveryManifest != null) ? "\n" + Localization.Format("recovery-preserved", recoveryManifest ?? OutputPath + RenderRecovery.Suffix) : "");
            activeRpcJob?.Fail(DescribeFailure(ex));
            ShowToast(Localization.Format("render-failed-value", Message), 10f);
            Main.Entry.Logger.Error("[Render] Failed:\n" + lastFailureReport);
        }

        // Keeps structured fields (code/field/line/file) so callers can show a
        // precise message instead of a generic "render failed". A replay host's
        // exception may carry its own code the same way, read by name.
        private static RenderErrorDetails DescribeFailure(Exception exception)
        {
            var request = exception as RenderRequestException ?? exception?.InnerException as RenderRequestException;
            if (request != null) return RenderErrorDetails.From(request);
            var hosted = RenderErrorDetails.FromHostException(exception) ?? RenderErrorDetails.FromHostException(exception?.InnerException);
            if (hosted != null) return hosted;
            var timeout = exception as TimeoutException;
            if (timeout != null) return RenderErrorDetails.Create("render_preparation_timeout", timeout.Message);
            var missing = exception as FileNotFoundException;
            if (missing != null) return RenderErrorDetails.Create(RenderErrorCodes.LevelFileMissing, missing.Message, file: missing.FileName);
            if (exception is OperationCanceledException)
                return RenderErrorDetails.Create(RenderErrorCodes.Cancelled, "The render was cancelled.");
            return RenderErrorDetails.Create(RenderErrorCodes.Failed,
                string.IsNullOrEmpty(exception?.Message) ? "The render failed." : exception.Message);
        }
        internal void AbortWithError(Exception ex) { Fail(ex); StopAndClean(); }
        public void StopAndClean()
        {
            Queue.Pause();
            encoderFallbackPending = false;
            encoderFallbackReason = null;
            if (rpcLoadRoutine != null) { StopCoroutine(rpcLoadRoutine); rpcLoadRoutine = null; }
            if (routine != null) { StopCoroutine(routine); routine = null; }
            if (Busy)
            {
                State = RenderState.Cancelled;
                Message = Localization.Get("render-cancelled");
            }
            if (State == RenderState.Cancelled) Queue.Complete(QueueItemState.Cancelled, OutputPath, Message);
            Cleanup();
        }
        internal void OnGuardedRunFinished()
        {
            try { Cleanup(); }
            finally { routine = null; }
        }
        internal void Cleanup()
        {
            var activeRun = run;
            // The render no longer runs, so the sticky background toast must go.
            if (backgroundNoticeText != null)
            {
                ErrorToast.Close(backgroundNoticeText);
                backgroundNoticeText = null;
                backgroundNoticeShown = false;
                unfocusedSince = -1f;
            }
            TryCleanup(() => activeRun?.StopBackgroundFinish());
            var capturedAudio = Media.Audio != null;
            TryCleanup(() => activeRun?.ReplaySession?.End(State));
            if (activeRun != null) activeRun.ReplaySession = null;
            TryCleanup(TUFReplayRenderer.Replay.ReplayHitErrorMeter.Deactivate);
            TryCleanup(() => activeRun?.ReplayDriver?.RestoreAfterRender());
            if (activeRun != null) activeRun.ReplayDriver = null;
            TryCleanup(() => activeRun?.ReplayOverlayClock?.Dispose());
            if (activeRun != null) activeRun.ReplayOverlayClock = null;
            if (activeRun != null)
            {
                activeRun.OverlayRefreshOnly = false;
                activeRun.ReplayRequest = null;
                activeRun.ReplayHost = null;
                activeRun.ReplayFrameUnityIndex = -1;
            }
            // Clear patch ownership before calling any normal game reset methods.
            var restore = activeRun?.Saved;
            var recoveryEditor = activeRun?.Editor;
            var recoveryLevel = activeRun?.Level;
            if (activeRun != null) activeRun.Saved = null;
            // Stop voices before AudioRenderer.Stop resumes the live mixer.
            // Song-only cleanup leaves scheduled map effects playing aloud.
            if (restore != null) TryCleanup(RenderMedia.StopPlayback);
            TryCleanup(RenderTimingPatches.Remove);
            if (activeRun?.PreviousRandomState is UnityEngine.Random.State previousRandom)
                TryCleanup(() => UnityEngine.Random.state = previousRandom);
            if (activeRun != null)
            {
                activeRun.PreviousRandomState = null;
                activeRun.RandomSeed = null;
            }
            TryCleanup(() => Media.RestoreInputOffsetAfterRender());
            activeRun?.StopRenderTimer();
            TryCleanup(() => activeRun?.Capture?.Dispose()); if (activeRun != null) activeRun.Capture = null;
            TryCleanup(() => activeRun?.Nv12Converter?.Dispose()); if (activeRun != null) activeRun.Nv12Converter = null;
            TryCleanup(() => activeRun?.Encoder?.Dispose()); if (activeRun != null) activeRun.Encoder = null;
            TryCleanup(() => Media.Audio?.Dispose()); Media.Audio = null;
            TryCleanup(() => activeRun?.PlanetColors?.Dispose()); if (activeRun != null) activeRun.PlanetColors = null;
            TryCleanup(() => activeRun?.PlanetRings?.Dispose()); if (activeRun != null) activeRun.PlanetRings = null;
            TryCleanup(() => activeRun?.Bga?.Dispose()); if (activeRun != null) activeRun.Bga = null;
            TryCleanup(() => activeRun?.DefaultText?.Dispose()); if (activeRun != null) activeRun.DefaultText = null;
            TryCleanup(() => activeRun?.RestoreRenderPerformance());
            if (restore != null)
            {
                // Reset playback with the user's autoplay setting, otherwise Play
                // would retain renderer fast-takeoff flags in the restored session.
                TryCleanup(restore.RestoreTiming);
                // Keep the fully decoded song clip attached. The original
                // external streaming clip reports length zero after Unity's
                // audio-device reset and cannot be reused by editor playback.
                TryCleanup(restore.RestoreAudioSources);
                TryCleanup(() => {
                    var conductor = ADOBase.conductor;
                    if (conductor != null) {
                        var handle = AccessTools.Field(typeof(scrConductor), "startMusicCoroutine").GetValue(conductor) as Coroutine;
                        if (handle != null) conductor.StopCoroutine(handle);
                        conductor.Rewind();
                        conductor.song?.Stop(); conductor.song2?.Stop(); conductor.song3?.Stop();
                    }
                    if (recoveryEditor == null && recoveryLevel != null
                        && ADOBase.customLevel == recoveryLevel && ADOBase.controller != null) {
                        recoveryLevel.ResetScene();
                        recoveryLevel.Play(0); // Return to the game's normal press-to-start preparation.
                    }
                });
                TryCleanup(restore.Restore);
            }
            if (restore != null && recoveryEditor != null && recoveryLevel != null)
                TryCleanup(() => StartEditorRecovery(recoveryEditor, recoveryLevel, restore));
            TryCleanup(() => Media.DisposePendingSongRequest());
            var partial = activeRun?.PartialPath;
            if (!preserveRecovery && State != RenderState.Completed && !string.IsNullOrEmpty(partial))
                TryCleanup(() => { if (File.Exists(partial)) File.Delete(partial); });
            var outputPath = activeRun?.OutputPath ?? string.Empty;
            foreach (var temporary in new[] {
                activeRun?.AudioPath, activeRun?.AudioEncodedPath, activeRun?.MuxPath,
                string.IsNullOrEmpty(outputPath) ? null : outputPath + RenderRecovery.Suffix })
                if (!preserveRecovery && !string.IsNullOrEmpty(temporary)) TryCleanup(() => { if (File.Exists(temporary)) File.Delete(temporary); });
            ClearQueuedInput();
            TryCleanup(() => activeRun?.RestoreSkyHook());
            if (editorRecoveryRoutine == null)
            {
                TryCleanup(() => activeRun?.JrpRenderGuard?.Dispose());
                if (activeRun != null) activeRun.JrpRenderGuard = null;
            }
            if (capturedAudio && !shuttingDown)
                audioDeviceRecovery.Begin(Time.realtimeSinceStartupAsDouble, AudioSettings.dspTime);
        }

        private readonly AudioDeviceRecovery audioDeviceRecovery = new AudioDeviceRecovery();

        private void UpdateAudioDeviceRecovery()
        {
            if ((run != null && run.Saved != null) || shuttingDown)
            {
                audioDeviceRecovery.Cancel();
                return;
            }
            if (!audioDeviceRecovery.Update(Time.realtimeSinceStartupAsDouble, AudioSettings.dspTime,
                AudioListener.pause || editorRecoveryRoutine != null || !Application.isFocused,
                Persistence.audioBufferSize)) return;
            try
            {
                var buffer = System.Math.Min(2048, System.Math.Max(64, Persistence.audioBufferSize * 2));
                Persistence.audioBufferSize = buffer;
                Main.Entry.Logger.Log("[Audio] Live DSP clock stalled after capture; increased audio buffer to " + buffer + ".");
                if (Notification.instance != null) Notification.instance.ShowAudioBufferChange(buffer);
                audioDeviceRecovery.Rebase(Time.realtimeSinceStartupAsDouble, AudioSettings.dspTime);
            }
            catch (Exception ex)
            {
                audioDeviceRecovery.Cancel();
                Main.Entry.Logger.Log("[Audio] Could not recover the live audio device: " + ex.Message);
            }
        }

        private void StartEditorRecovery(scnEditor targetEditor, scnGame targetLevel, RenderGameState restore)
        {
            if (shuttingDown || targetEditor == null || targetLevel == null) return;
            if (editorRecoveryRoutine != null) StopCoroutine(editorRecoveryRoutine);
            if (run != null) run.EditorStateReady = false;
            editorRecoveryRoutine = StartCoroutine(RecoverEditorAfterRender(targetEditor, targetLevel, restore));
        }

        private IEnumerator RecoverEditorAfterRender(scnEditor targetEditor, scnGame targetLevel, RenderGameState restore)
        {
            var activeRun = run;
            try
            {
                EditorRenderState.Log("before editor recovery", targetLevel);
                EditorRenderState.Rebuild(targetEditor, targetLevel);
                yield return null;

                if (!EditorRenderState.IsValid(targetLevel, out var reason))
                {
                    Main.Entry.Logger.Log("[Render] Editor render state validation failed; rebuilding once: " + reason);
                    EditorRenderState.Rebuild(targetEditor, targetLevel);
                    yield return null;
                }

                restore?.RestoreEditorState();
                var ready = EditorRenderState.IsValid(targetLevel, out reason);
                if (activeRun != null) activeRun.EditorStateReady = ready;
                EditorRenderState.Log("after editor recovery", targetLevel);
                if (!ready)
                    Main.Entry.Logger.Error("[Render] Editor render state is still invalid after recovery: " + reason);
            }
            finally
            {
                editorRecoveryRoutine = null;
                TryCleanup(() => activeRun?.JrpRenderGuard?.Dispose());
                if (activeRun != null) activeRun.JrpRenderGuard = null;
            }
        }

        internal static void ClearQueuedInput()
        {
            try { AsyncInputManager.ClearKeys(); } catch { }
        }
        private void TryCleanup(Action action)
        {
            try { action(); }
            catch (Exception ex)
            {
                Main.Entry.Logger.Error("[Render] Cleanup: " + ex);
                State = RenderState.Failed;
                Message = Localization.Format("cleanup-failed-value", ex.Message);
            }
        }
        private void OnDestroy()
        {
            shuttingDown = true;
            Queue.Pause(); Queue.Complete(QueueItemState.Cancelled, OutputPath, Message);
            Presenter.CloseWindows();
            StopAndClean();
            TryCleanup(() => Media.DisposePendingSongRequest());
            TryCleanup(() => Media.DisposeSongRequest());
            if (Instance == this) Instance = null;
        }
        private void OnApplicationQuit()
        {
            shuttingDown = true;
            Queue.Pause(); Queue.Complete(QueueItemState.Cancelled, OutputPath, Message);
            StopAndClean();
            TryCleanup(() => Media.DisposePendingSongRequest());
            TryCleanup(() => Media.DisposeSongRequest());
        }
    }
}
