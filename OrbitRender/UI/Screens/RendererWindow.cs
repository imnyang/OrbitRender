using System;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;
using OrbitRender.Core;
using OrbitRender.Ipc.Generated;
using OrbitRender.Render.Controller;
using OrbitRender.UI.Export;
using OrbitRender.UI.Toolkit;

namespace OrbitRender.UI.Screens
{
    // Render progress, encoder confirmation, installer prompt and the completion
    // screen. A surface is built once per mode/state and then only its text and
    // visibility are updated each frame.
    internal static class RendererWindow
    {
        private const int Order = 32764;
        private static UiRoot ui;
        private static VisualElement backdrop, card, metrics, progressTrack, progressFill, installerActions;
        private static Image preview;
        private static Button pauseQueue, cancelButton, copyButton, installerConfirm, installerDecline;
        private static Label state, title, detail, percent, frames, speed, eta, hint, path, elapsedLabel, downloadSize;
        private static int mode;
        private static RenderState builtRenderState;

        internal static void Sync(RendererController renderer)
        {
            if (renderer == null || !Main.Enabled)
            {
                Hide();
                return;
            }
            var nextMode = FfmpegInstaller.ShouldShowPrompt ? 1
                : renderer.EncoderFallbackPending ? 2
                : renderer.State == RenderState.Completed && renderer.CompletionVisible ? 4
                : renderer.Busy ? 3 : 0;
            if (ExportVideoDialog.IsOpen)
            {
                if (nextMode == 4) ExportVideoDialog.CloseDialog();
                else { Hide(); return; }
            }
            if (nextMode == 0) { Hide(); return; }
            if (ui == null || mode != nextMode
                || (nextMode == 3 && builtRenderState != renderer.State))
                Build(nextMode, renderer);
            if (nextMode == 1) UpdateFfmpeg();
            else if (nextMode == 3) UpdateRender(renderer);
            else if (nextMode == 4) CompletionScreen.Sync(renderer);
        }

        internal static void Dispose()
        {
            CompletionScreen.Dispose();
            ui?.Destroy();
            ui = null; backdrop = card = metrics = progressTrack = progressFill = installerActions = null; preview = null;
            state = title = detail = percent = frames = speed = eta = hint = path = elapsedLabel = downloadSize = null;
            progressTextTarget = null;
            lastProgressText = default;
            pauseQueue = cancelButton = copyButton = installerConfirm = installerDecline = null;
            mode = 0;
        }

        private static void Hide() { if (ui != null) Dispose(); }

        private static void Build(int nextMode, RendererController renderer)
        {
            Dispose();
            mode = nextMode;
            builtRenderState = renderer.State;
            ui = UiToolkit.Create("OrbitRender.RendererWindow", Order);
            if (nextMode == 4)
            {
                CompletionScreen.Build(ui, renderer);
                return;
            }
            backdrop = UiToolkit.Div("rw-backdrop");
            backdrop.pickingMode = nextMode != 3 || renderer.Busy ? PickingMode.Position : PickingMode.Ignore;
            ui.Root.Add(backdrop);
            if (nextMode == 3)
            {
                preview = new Image { scaleMode = ScaleMode.ScaleToFit, pickingMode = PickingMode.Ignore };
                preview.AddToClassList("rw-preview");
                backdrop.Add(preview);
                BuildRenderCard(renderer);
            }
            else if (nextMode == 2) BuildEncoderPrompt(renderer);
            else BuildFfmpegPrompt();
        }

        private static VisualElement Card(float width)
        {
            card = UiToolkit.Div("rw-card");
            card.style.width = width;
            backdrop.Add(card);
            return card;
        }

        private static Label Add(VisualElement parent, string className, string value = "")
        {
            var label = UiToolkit.Text(value, className);
            parent.Add(label);
            return label;
        }

        private static VisualElement Progress(VisualElement parent)
        {
            progressTrack = UiToolkit.Div("progress");
            progressFill = UiToolkit.Div("progress-fill");
            progressTrack.Add(progressFill);
            parent.Add(progressTrack);
            return progressTrack;
        }

        private static void SetProgress(float value)
        {
            var width = new StyleLength(Length.Percent(Mathf.Clamp01(value) * 100f));
            if (progressFill.style.width != width) progressFill.style.width = width;
        }

        private static VisualElement Metric(string label)
        {
            var column = UiToolkit.Div("rw-metric");
            Add(column, "rw-metric-label", label);
            metrics.Add(column);
            return column;
        }

        private static void BuildRenderCard(RendererController renderer)
        {
            var live = renderer.State == RenderState.Rendering;
            var completed = renderer.State == RenderState.Completed;
            var queued = RendererController.Queue.Active != null;
            Card(live ? 480f : 680f);
            if (live)
            {
                card.AddToClassList("compact");
                BuildCompactRenderCard(renderer, queued);
                return;
            }
            var header = UiToolkit.Div("rw-row");
            Add(header, "rw-brand", "OrbitRender");
            state = Add(header, "rw-state");
            card.Add(header);
            title = Add(card, "rw-title");
            detail = Add(card, "rw-detail");
            elapsedLabel = Add(card, "rw-metric-label", Localization.Get("time-spent"));
            percent = Add(card, "rw-percent");
            Progress(card);
            metrics = UiToolkit.Div("rw-metrics"); card.Add(metrics);
            frames = Add(Metric(Localization.Get("frames")), "rw-metric-value");
            speed = Add(Metric(Localization.Get("speed")), "rw-metric-value");
            eta = Add(Metric(Localization.Get("eta")), "rw-metric-value");
            hint = Add(card, "rw-hint");
            var footer = UiToolkit.Div("rw-row");
            path = Add(footer, "rw-hint rw-path");
            copyButton = UiToolkit.Button(Localization.Get("copy-path"), () => GUIUtility.systemCopyBuffer = renderer.OutputPath);
            footer.Add(copyButton);
            card.Add(footer);
            cancelButton = UiToolkit.Button(Localization.Get("cancel-render"), renderer.Cancel);
            card.Add(cancelButton);
            if (queued)
            {
                pauseQueue = UiToolkit.Button(Localization.Get("queue-pause-after-current"), RendererController.Queue.Pause);
                card.Add(pauseQueue);
            }
        }

        private static void BuildCompactRenderCard(RendererController renderer, bool queued)
        {
            var top = UiToolkit.Div("rw-row");
            var texts = UiToolkit.Div("rw-grow");
            title = Add(texts, "rw-title");
            detail = Add(texts, "rw-detail");
            top.Add(texts);
            cancelButton = UiToolkit.Button(Localization.Get("cancel"), renderer.Cancel);
            top.Add(cancelButton);
            card.Add(top);
            var row = UiToolkit.Div("rw-row");
            percent = Add(row, "rw-percent small");
            metrics = UiToolkit.Div("rw-metrics inline"); row.Add(metrics);
            // One wrapping label: separate columns overflow the compact card when the numbers grow.
            frames = Add(metrics, "rw-metric-value compact-metrics");
            speed = new Label(); eta = new Label();
            card.Add(row);
            hint = Add(card, "rw-hint");
            Progress(card);
            if (queued)
            {
                pauseQueue = UiToolkit.Button(Localization.Get("queue-pause-after-current"), RendererController.Queue.Pause);
                card.Add(pauseQueue);
            }
            // Unused in the compact layout but updated like the full card.
            state = new Label(); path = new Label(); elapsedLabel = new Label();
        }

        private static bool HasProgress(RendererController renderer) => renderer.TotalFrames > 0
            && (renderer.State == RenderState.Rendering || renderer.State == RenderState.Finishing);

        private static void Show(VisualElement element, bool visible)
        {
            var display = new StyleEnum<DisplayStyle>(visible ? DisplayStyle.Flex : DisplayStyle.None);
            if (element.style.display != display) element.style.display = display;
        }

        private static Label progressTextTarget;
        private static (string Frames, string Percent, string Speed, string Eta) lastProgressText;

        private static void UpdateRender(RendererController renderer)
        {
            Show(ui.Root, true);
            Show(backdrop, renderer.Busy);
            var previewVisible = renderer.State == RenderState.Rendering && renderer.ShowPreviewForRun
                && renderer.RenderPreviewTexture != null;
            Show(preview, previewVisible);
            if (previewVisible && preview.image != renderer.RenderPreviewTexture) preview.image = renderer.RenderPreviewTexture;
            var cardVisible = renderer.State == RenderState.Rendering || renderer.State == RenderState.Finishing
                || renderer.ToastVisible || renderer.EncoderFallbackPending;
            Show(card, cardVisible);
            if (!cardVisible) return;
            if (pauseQueue != null)
            {
                pauseQueue.SetEnabled(RendererController.Queue.IsRunning);
                pauseQueue.text = Localization.Get(RendererController.Queue.IsRunning
                    ? "queue-pause-after-current" : "queue-paused");
            }
            state.text = StateLabel(renderer.State); state.style.color = StateColor(renderer.State);
            title.text = StateTitle(renderer.State);
            detail.text = renderer.Message ?? renderer.ToastText ?? string.Empty;
            var showProgress = HasProgress(renderer);
            var completed = renderer.State == RenderState.Completed;
            Show(percent, showProgress || completed);
            Show(progressTrack, showProgress);
            Show(metrics, showProgress);
            Show(elapsedLabel, completed);
            Show(hint, renderer.State != RenderState.Rendering && (showProgress || !completed));
            var pathVisible = completed && !string.IsNullOrEmpty(renderer.OutputPath);
            Show(path, pathVisible);
            Show(cancelButton, renderer.State == RenderState.Rendering || renderer.State == RenderState.Finishing);
            if (copyButton != null) Show(copyButton, pathVisible);
            if (showProgress)
            {
                var finishing = renderer.State == RenderState.Finishing ? renderer.FinishingProgress : null;
                SetProgress(finishing.HasValue ? (float)finishing.Value : (float)renderer.CapturedFrames / renderer.TotalFrames);
                var progressText = (Frames: renderer.ProgressText ?? string.Empty,
                    Percent: renderer.ProgressPercentText ?? string.Empty,
                    Speed: renderer.SpeedText ?? string.Empty, Eta: renderer.EtaText ?? string.Empty);
                if (progressTextTarget != frames || !lastProgressText.Equals(progressText))
                {
                    percent.text = progressText.Percent;
                    speed.text = progressText.Speed;
                    eta.text = progressText.Eta;
                    if (speed.parent == null)
                    {
                        int separator = progressText.Eta.IndexOf('•');
                        var etaShort = (separator < 0 ? progressText.Eta : progressText.Eta.Substring(0, separator)).Trim();
                        string Tidy(string s) => System.Text.RegularExpressions.Regex.Replace(s, @"\s*•\s*", " • ");
                        var speedShort = Tidy(progressText.Speed);
                        var timing = speedShort.Length == 0 ? etaShort
                            : etaShort.Length == 0 ? speedShort : speedShort + " • " + etaShort;
                        frames.text = Tidy(progressText.Frames) + "\n" + timing;
                    }
                    else frames.text = progressText.Frames;
                    progressTextTarget = frames;
                    lastProgressText = progressText;
                }
                hint.text = RendererController.Queue.Active != null
                    ? Localization.Format("queue-remaining", RendererController.Queue.PendingCount)
                    : Localization.Get("hold-esc-for-1-second-to-cancel");
            }
            else if (completed)
            {
                percent.text = FormatElapsed(renderer.ElapsedSeconds);
                path.text = CompactPath(renderer.OutputPath);
            }
        }

        private static void BuildEncoderPrompt(RendererController renderer)
        {
            Card(760f);
            Add(card, "rw-brand", Localization.Get("encoder-confirmation"));
            Add(card, "rw-title", Localization.Get("the-selected-hardware-encoder-could-not-be-initialized"));
            Add(card, "rw-detail", renderer.EncoderFallbackReason ?? string.Empty);
            Add(card, "rw-hint", Localization.Get("use-software-encoder-for-this-render-your-saved-encoder"));
            var actions = UiToolkit.Div("rw-actions");
            var confirm = UiToolkit.Button(Localization.Get("use-software-and-continue"), renderer.ConfirmEncoderFallback, true);
            actions.Add(confirm);
            actions.Add(UiToolkit.Button(Localization.Get("cancel-render"), renderer.RejectEncoderFallback));
            card.Add(actions);
            confirm.schedule.Execute(() => confirm.Focus());
        }

        private static void BuildFfmpegPrompt()
        {
            Card(560f);
            card.AddToClassList("installer");
            state = Add(card, "rw-heading");
            title = Add(card, "rw-title large");
            detail = Add(card, "rw-detail");
            Progress(card);
            var row = UiToolkit.Div("rw-row");
            percent = Add(row, "rw-detail");
            downloadSize = Add(row, "rw-detail right");
            card.Add(row);
            path = downloadSize;
            installerActions = UiToolkit.Div("rw-actions");
            installerDecline = UiToolkit.Button(Localization.Get("not-now"), FfmpegInstaller.DeclineInstall);
            installerConfirm = UiToolkit.Button(Localization.Get("install-ffmpeg"), FfmpegInstaller.ConfirmInstall, true);
            installerActions.Add(installerDecline); installerActions.Add(installerConfirm);
            card.Add(installerActions);
            var confirm = installerConfirm;
            confirm.schedule.Execute(() => confirm.Focus());
        }

        private static void UpdateFfmpeg()
        {
            if (ui == null || card == null || state == null || installerActions == null) { Hide(); return; }
            ui.Root.style.display = DisplayStyle.Flex;
            var downloading = FfmpegInstaller.IsDownloading;
            var waiting = FfmpegInstaller.IsAwaitingConsent;
            state.text = waiting ? Localization.Get("ffmpeg-installation") : Localization.Get("installing-ffmpeg");
            title.text = waiting ? Localization.Get("orbitrender-needs-ffmpeg-to-export-videos-download-the")
                : Localization.Get("downloading-ffmpeg-for-this-platform-the-renderer-will");
            detail.text = waiting ? Localization.Get("the-download-comes-from-the-ffmpeg-build-provider-and-i")
                : FfmpegInstaller.StatusMessage;
            Show(progressTrack, downloading); Show(percent, downloading); Show(downloadSize, downloading);
            Show(installerActions, waiting);
            if (waiting && Input.GetKeyDown(KeyCode.Escape)) FfmpegInstaller.DeclineInstall();
            if (!downloading) return;
            SetProgress((float)FfmpegInstaller.Progress);
            percent.text = FfmpegInstaller.HasDownloadSize
                ? Localization.FormatWithCurrentCulture("ffmpeg-progress-percent", FfmpegInstaller.Progress * 100d)
                : Localization.Get("ffmpeg-progress-waiting-for-size");
            downloadSize.text = FormatFfmpegDownloadSize();
        }

        private static string StateLabel(RenderState value)
        {
            switch (value)
            {
                case RenderState.Preparing: return Localization.Get("preparing");
                case RenderState.Rendering: return Localization.Get("rendering");
                case RenderState.Finishing: return Localization.Get("finalizing");
                case RenderState.Completed: return Localization.Get("completed");
                case RenderState.Cancelled: return Localization.Get("cancelled");
                case RenderState.Failed: return Localization.Get("failed");
                default: return Localization.Get("status");
            }
        }

        private static string StateTitle(RenderState value)
        {
            switch (value)
            {
                case RenderState.Preparing: return Localization.Get("preparing-your-export");
                case RenderState.Rendering: return Localization.Get("rendering-video");
                case RenderState.Finishing: return Localization.Get("finishing-video");
                case RenderState.Completed: return Localization.Get("export-complete");
                case RenderState.Cancelled: return Localization.Get("render-cancelled-status");
                case RenderState.Failed: return Localization.Get("render-failed-status");
                default: return Localization.Get("render-status");
            }
        }

        private static Color StateColor(RenderState value) => value == RenderState.Completed
            ? new Color(.55f, .9f, .73f)
            : value == RenderState.Failed || value == RenderState.Cancelled
                ? new Color(.94f, .76f, .48f)
                : new Color(.898f, .545f, .647f);

        private static string CompactPath(string value) => string.IsNullOrEmpty(value)
            ? string.Empty
            : Localization.Format("output-file", Path.GetFileName(value));

        private static string FormatElapsed(double seconds)
        {
            if (double.IsNaN(seconds) || double.IsInfinity(seconds)) return "—";
            var duration = TimeSpan.FromSeconds(Math.Max(0d, seconds));
            return duration.TotalHours >= 1d
                ? Localization.Format("duration-hours", (int)duration.TotalHours, duration.Minutes, duration.Seconds)
                : Localization.Format("duration-minutes", duration.Minutes, duration.Seconds);
        }

        private static string FormatFfmpegDownloadSize() => !FfmpegInstaller.HasDownloadSize
            ? Localization.Get("ffmpeg-download-size-unknown")
            : Localization.FormatWithCurrentCulture("ffmpeg-download-size",
                FfmpegInstaller.DownloadedBytes / (1024d * 1024d), FfmpegInstaller.DownloadTotalBytes / (1024d * 1024d));
    }
}
