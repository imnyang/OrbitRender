using System;
using System.Collections;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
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
using OrbitRender.UI.Toolkit;
using TUFReplayRenderer.Replay;

namespace OrbitRender.Render.Controller
{
    public sealed partial class RendererController
    {
        private void LateUpdate()
        {

            if (State == RenderState.Rendering)
            {
                try
                {
                    if (replaySession != null && replayFrameUnityIndex >= 0 && Time.frameCount >= replayFrameUnityIndex)
                    {
                        replayFrameUnityIndex = -1;
                        replaySession.AfterFrame();
                    }
                    var start = System.Diagnostics.Stopwatch.GetTimestamp();
                    bga?.Apply();
                    var next = System.Diagnostics.Stopwatch.GetTimestamp();
                    bgaTicks += next - start;
                    planetColors?.Apply();
                    planetRings?.Apply();
                    start = System.Diagnostics.Stopwatch.GetTimestamp();
                    ringTicks += start - next;
                    defaultText?.Apply();
                    next = System.Diagnostics.Stopwatch.GetTimestamp();
                    textTicks += next - start;
                    ApplyFramePacing();
                    next = System.Diagnostics.Stopwatch.GetTimestamp();
                    capture.Bind();
                    cameraBindTicks += System.Diagnostics.Stopwatch.GetTimestamp() - next;
                }
                catch (Exception ex) { Fail(ex); StopAndClean(); }
                TrackBackgroundFocus();
            }
            else if (State == RenderState.Idle)
            {
                Message = Localization.Get("open-a-custom-level-then-render");
                ToastText = Localization.Format("open-a-custom-level-then-press-f6-to-render",
                    Main.Settings == null ? "F6" : Main.Settings.FormatExportHotkey());
            }

            if (State == RenderState.Rendering && planetColors == null && fireColorForRun != null)
                planetColors = new PlanetColorRenderState(fireColorForRun, iceColorForRun);
            var uiStart = System.Diagnostics.Stopwatch.GetTimestamp();
            Presenter.SyncProgressWindow(this);
            var uiElapsed = System.Diagnostics.Stopwatch.GetTimestamp() - uiStart;
            if (State == RenderState.Rendering)
            {
                previewUiTicks += uiElapsed;
                progressUiTicks += uiElapsed;
            }
        }

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        private void TrackBackgroundFocus()
        {
            var background = !Application.isFocused;
            try
            {
                // A minimized window can keep keyboard focus, so Unity still
                // reports focused while the presentation is throttled.
                var handle = System.Diagnostics.Process.GetCurrentProcess().MainWindowHandle;
                if (!background && handle != IntPtr.Zero) background = IsIconic(handle);
            }
            catch { /* best effort: fall back to the focus check alone. */ }
            if (!background)
            {
                unfocusedSince = -1f;
                backgroundNoticeShown = false;
                if (backgroundNoticeText != null) ErrorToast.Close(backgroundNoticeText);
                backgroundNoticeText = null;
                return;
            }
            var now = Time.unscaledTime;
            if (unfocusedSince < 0f)
            {
                unfocusedSince = now;
                return;
            }
            var text = Localization.Get("render-background-notice");
            if (backgroundNoticeShown || now - unfocusedSince < BackgroundNoticeDelaySeconds) return;
            backgroundNoticeShown = true;
            backgroundNoticeText = text;
            Main.Entry.Logger.Log("[Render] " + text);
            // Sticky: stays up while the render crawls in the background and
            // is dismissed as soon as the game window is focused again.
            ErrorToast.Show(text, null, -1f);
        }

        private void Update()
        {
            UpdateAudioDeviceRecovery();
            if (pendingRecoveryManifest != null && !Busy)
            {
                var manifest = pendingRecoveryManifest;
                pendingRecoveryManifest = null;
                RetryAudioMux(manifest);
            }
            ProcessRpcCommands();
            if (recoveryResults.TryDequeue(out var recoveryResult))
            {
                recoveryRunning = false;
                if (recoveryResult.IsFaulted) Fail(recoveryResult.Exception.GetBaseException());
                else {
                    recoveryManifest = null; OutputPath = recoveryResult.Result; State = RenderState.Completed;
                    CompletionVisible = Main.Settings?.ShowCompletionScreen ?? true;
                    Message = Localization.Get("export-complete"); ShowToast(Message, 8f);
                }
            }
            ProcessEncoderPreflight();
            UpdateRpcJob();
            UpdateRenderQueue();
            if (Busy)
            {
                if (!recoveryRunning) UpdateForceCancelKey();
                return;
            }
            if (Presenter.ExportDialogOpen) return;
            escapeHeldAt = -1;
            forceCancelTriggered = false;
            if (CompletionVisible || Presenter.ModalOpen) return;
            if (!Main.IsBatchMode && Main.IsEditorOverlayScene && Main.Settings != null && Main.Settings.IsExportHotkeyDown()
                && Main.Enabled
                && !Presenter.ExportDialogOpen)
            {
                Presenter.OpenExportDialog(ADOBase.editor);
            }
        }

        private void UpdateForceCancelKey()
        {
            if (!Input.GetKey(KeyCode.Escape))
            {
                escapeHeldAt = -1;
                forceCancelTriggered = false;
                return;
            }
            // Unity's frame clock is driven by capture pacing during export;
            // measure the emergency hold in actual elapsed time instead.
            var now = System.Diagnostics.Stopwatch.GetTimestamp();
            if (escapeHeldAt < 0) escapeHeldAt = now;
            if (!forceCancelTriggered && now - escapeHeldAt >= System.Diagnostics.Stopwatch.Frequency)
            {
                forceCancelTriggered = true;
                ForceCancel();
            }
        }

        private void ForceCancel()
        {
            Queue.Pause();
            cancellation = true;
            encoderFallbackPending = false;
            encoderFallbackReason = null;
            if (rpcLoadRoutine != null) { StopCoroutine(rpcLoadRoutine); rpcLoadRoutine = null; }
            if (routine != null) { StopCoroutine(routine); routine = null; }
            State = RenderState.Cancelled;
            Message = Localization.Get("render-force-cancelled");
            ShowToast(Message, 5f);
            activeRpcJob?.Cancel();
            Cleanup();
            activeRpcJob = null;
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

        private void PrepareAudioConfiguration()
        {
            if (!captureAudioForRun) return;
            try
            {
                var configuration = AudioSettings.GetConfiguration();
                Main.Entry.Logger.Log("[Render] Unity audio configuration: " + configuration.sampleRate
                    + " Hz, DSP buffer=" + configuration.dspBufferSize + " samples, real voices="
                    + configuration.numRealVoices + ", virtual voices=" + configuration.numVirtualVoices + ".");
                var requestedBuffer = RecommendedAudioDspBufferSize(configuration.sampleRate,
                    profile != null ? profile.VideoFps : 60);
                if (requestedBuffer <= 0 || configuration.dspBufferSize <= requestedBuffer) return;

                // A DSP block larger than a video frame can make AudioRenderer return no samples.
                // RenderGameState restores the original buffer size after capture.
                configuration.dspBufferSize = requestedBuffer;
                var reset = AudioSettings.Reset(configuration);
                var actual = AudioSettings.GetConfiguration();
                Main.Entry.Logger.Log("[Render] Renderer audio DSP buffer request: " + requestedBuffer
                    + " samples for InGame FPS " + (profile != null ? profile.TargetFps.ToString() : "60")
                    + ", reset=" + reset + ", actual=" + actual.dspBufferSize + ".");
            }
            catch (System.Exception ex)
            {
                Main.Entry.Logger.Log("[Render] Could not normalize the Unity audio DSP buffer: " + ex.Message);
            }
        }

        private static int RecommendedAudioDspBufferSize(int sampleRate, int targetFps)
        {
            if (sampleRate <= 0 || targetFps <= 0) return 0;
            var samplesPerTargetFrame = sampleRate / (double)targetFps;
            // Unity supports 32-sample DSP buffers on the desktop target.
            // InGame FPS can reach 1024, where one 48 kHz frame is only
            // about 47 samples; starting at 64 would make the DSP block
            // larger than a capture frame again.
            var result = 32;
            while (result < 512 && result * 2 <= samplesPerTargetFrame)
                result *= 2;
            return result;
        }

        private void RestoreRenderPerformance()
        {
            if (!processPriorityChanged) return;
            try { System.Diagnostics.Process.GetCurrentProcess().PriorityClass = processPriorityBefore; }
            catch (Exception ex) { Main.Entry.Logger.Log("[Render] Could not restore renderer process priority: " + ex.Message); }
            finally { processPriorityChanged = false; }
        }

    }
}
