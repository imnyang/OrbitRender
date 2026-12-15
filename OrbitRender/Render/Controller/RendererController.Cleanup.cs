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

        private void WaitForAudioFrame(long simulationFrameIndex)
        {
            if (!captureAudioForRun || !audioRealtimePacing || audioPacingOrigin <= 0.0) return;
            var target = audioPacingOrigin + simulationFrameIndex / (double)profile.TargetFps;
            while (!cancellation)
            {
                // Leave a small margin for the game frame itself. Sleeping
                // blocks only the main-thread simulation; Unity's audio thread
                // continues producing samples for the fallback capture.
                var remaining = target - Time.realtimeSinceStartupAsDouble - 0.002;
                if (remaining <= 0.0) break;
                var milliseconds = (int)Math.Floor(remaining * 1000.0);
                if (milliseconds > 0) System.Threading.Thread.Sleep(milliseconds);
                else System.Threading.Thread.Yield();
            }
        }
        private void Fail(Exception ex)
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
        private void Cleanup()
        {
            // The render no longer runs, so the sticky background toast must go.
            if (backgroundNoticeText != null)
            {
                ErrorToast.Close(backgroundNoticeText);
                backgroundNoticeText = null;
                backgroundNoticeShown = false;
                unfocusedSince = -1f;
            }
            TryCleanup(StopBackgroundFinish);
            var capturedAudio = audio != null;
            TryCleanup(() => replaySession?.End(State));
            replaySession = null;
            TryCleanup(TUFReplayRenderer.Replay.ReplayHitErrorMeter.Deactivate);
            TryCleanup(() => replayDriver?.RestoreAfterRender());
            replayDriver = null;
            TryCleanup(() => replayOverlayClock?.Dispose());
            replayOverlayClock = null;
            overlayRefreshOnly = false;
            replayRequest = null;
            replayHost = null;
            replayFrameUnityIndex = -1;
            // Clear patch ownership before calling any normal game reset methods.
            var restore = saved;
            var recoveryEditor = editor;
            var recoveryLevel = level;
            saved = null;
            // Stop voices before AudioRenderer.Stop resumes the live mixer.
            // Song-only cleanup leaves scheduled map effects playing aloud.
            if (restore != null) TryCleanup(StopRenderAudioPlayback);
            TryCleanup(RenderTimingPatches.Remove);
            if (previousRandomState.HasValue)
                TryCleanup(() => UnityEngine.Random.state = previousRandomState.Value);
            previousRandomState = null;
            RandomSeedForRun = null;
            TryCleanup(RestoreInputOffsetAfterRender);
            renderTimer.Stop();
            TryCleanup(() => capture?.Dispose()); capture = null;
            TryCleanup(() => nv12Converter?.Dispose()); nv12Converter = null;
            TryCleanup(() => encoder?.Dispose()); encoder = null;
            TryCleanup(() => audio?.Dispose()); audio = null;
            TryCleanup(() => planetColors?.Dispose()); planetColors = null;
            TryCleanup(() => planetRings?.Dispose()); planetRings = null;
            TryCleanup(() => bga?.Dispose()); bga = null;
            TryCleanup(() => defaultText?.Dispose()); defaultText = null;
            TryCleanup(RestoreRenderPerformance);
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
            TryCleanup(DisposePendingSongRequest);
            if (!preserveRecovery && State != RenderState.Completed && !string.IsNullOrEmpty(partialPath))
                TryCleanup(() => { if (File.Exists(partialPath)) File.Delete(partialPath); });
            foreach (var temporary in new[] { audioPath, audioEncodedPath, muxPath, string.IsNullOrEmpty(OutputPath) ? null : OutputPath + RenderRecovery.Suffix })
                if (!preserveRecovery && !string.IsNullOrEmpty(temporary)) TryCleanup(() => { if (File.Exists(temporary)) File.Delete(temporary); });
            ClearQueuedInput();
            TryCleanup(RestoreSkyHook);
            if (editorRecoveryRoutine == null) { TryCleanup(() => jrpRenderGuard?.Dispose()); jrpRenderGuard = null; }
            if (capturedAudio && !shuttingDown)
                audioDeviceRecovery.Begin(Time.realtimeSinceStartupAsDouble, AudioSettings.dspTime);
        }

        private readonly AudioDeviceRecovery audioDeviceRecovery = new AudioDeviceRecovery();

        private void UpdateAudioDeviceRecovery()
        {
            if (saved != null || shuttingDown)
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

        private void SuspendSkyHook()
        {
            try { restoreSkyHook = SkyHook.SkyHookManager.Instance.isHookActive; }
            catch (DllNotFoundException) { restoreSkyHook = false; return; }
            if (!restoreSkyHook) return;
            SkyHook.SkyHookManager.StopHook();
            ClearQueuedInput();
        }

        private void RestoreSkyHook()
        {
            if (!restoreSkyHook) return;
            SkyHook.SkyHookManager.StartHook();
            restoreSkyHook = false;
        }

        private static void StopRenderAudioPlayback()
        {
            AudioListener.pause = true;
            foreach (var source in UnityEngine.Object.FindObjectsByType<AudioSource>(FindObjectsSortMode.None))
                if (source != null) source.Stop();
        }

        private void ValidateSelection()
        {
            if (!selectionStartTileForRun.HasValue) return;
            if (editor == null)
                throw new InvalidOperationException("A tile selection can only be rendered from the editor.");
            if (selectionStartTileForRun.Value < 0
                || selectionEndTileForRun.Value <= selectionStartTileForRun.Value)
                throw new InvalidOperationException("Select at least two tiles before exporting a selection.");

            var hasStart = false;
            var hasEnd = false;
            foreach (var floor in editor.floors)
            {
                if (floor == null) continue;
                if (floor.seqID == selectionStartTileForRun.Value) hasStart = true;
                if (floor.seqID == selectionEndTileForRun.Value) hasEnd = true;
            }
            if (!hasStart || !hasEnd)
                throw new InvalidOperationException("The selected tile range is no longer available.");
        }

        private void StartEditorRecovery(scnEditor targetEditor, scnGame targetLevel, RenderGameState restore)
        {
            if (shuttingDown || targetEditor == null || targetLevel == null) return;
            if (editorRecoveryRoutine != null) StopCoroutine(editorRecoveryRoutine);
            editorStateReady = false;
            editorRecoveryRoutine = StartCoroutine(RecoverEditorAfterRender(targetEditor, targetLevel, restore));
        }

        private IEnumerator RecoverEditorAfterRender(scnEditor targetEditor, scnGame targetLevel, RenderGameState restore)
        {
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
                editorStateReady = EditorRenderState.IsValid(targetLevel, out reason);
                EditorRenderState.Log("after editor recovery", targetLevel);
                if (!editorStateReady)
                    Main.Entry.Logger.Error("[Render] Editor render state is still invalid after recovery: " + reason);
            }
            finally
            {
                editorRecoveryRoutine = null;
                TryCleanup(() => jrpRenderGuard?.Dispose());
                jrpRenderGuard = null;
            }
        }

        private static void ClearQueuedInput()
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
            TryCleanup(DisposePendingSongRequest);
            TryCleanup(DisposeSongRequest);
            if (Instance == this) Instance = null;
        }
        private void OnApplicationQuit()
        {
            shuttingDown = true;
            Queue.Pause(); Queue.Complete(QueueItemState.Cancelled, OutputPath, Message);
            StopAndClean();
            TryCleanup(DisposePendingSongRequest);
            TryCleanup(DisposeSongRequest);
        }
    }
}
