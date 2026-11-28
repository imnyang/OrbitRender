using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;
using OrbitRender.Core;
using OrbitRender.Core.Formats;
using OrbitRender.Core.Settings;
using OrbitRender.Render.Capture;
using OrbitRender.Render.Controller;
using OrbitRender.Render.Encoders;

namespace OrbitRender.UI.Export
{
    internal sealed partial class ExportOverlaySession
    {
        private static string L(string key) => Localization.Get(key);
        private static ExportOption Option(object id, string label) => new ExportOption(ExportDraft.Number(id), label);
        private static ExportOption[] Enums<T>(Func<T, string> label = null) => Enum.GetValues(typeof(T)).Cast<T>()
            .Select(value => Option(Convert.ToInt32(value), label == null ? value.ToString() : label(value))).ToArray();
        private static ExportControl Note(string key, string text) => new ExportControl { key = key, kind = "note", label = text };
        private static ExportControl Button(string action, string label, bool disabled = false) => new ExportControl {
            key = action, kind = "button", action = action, label = label, disabled = disabled
        };
        private static ExportControl Select(string key, string label, object value, ExportOption[] options, bool disabled = false) => new ExportControl {
            key = key, kind = "select", label = label, value = ExportDraft.Number(value), options = options, disabled = disabled
        };
        private ExportControl Text(string key, string label) => new ExportControl {
            key = key, kind = "text", label = label, value = draft.Text[key]
        };
        private ExportControl Toggle(string key, string label) => new ExportControl {
            key = key, kind = "toggle", label = label, value = (bool)typeof(UserRenderPreset).GetField(key).GetValue(draft.Values)
        };

        internal ExportView View(bool queueWindow = false)
        {
            NormalizeAudio();
            var v = draft.Values;
            var controls = new List<ExportControl>();
            if (queueWindow) QueueControls(controls);
            else if (tab == 0) { BasicControls(controls); RenderingControls(controls); }
            else { GameControls(controls); controls.Add(Button(ExportActions.RecoverAudio, L("recovery-retry"))); }
            var footer = new List<ExportControl> {
                new ExportControl { key = "FileNameFormat", kind = "text", label = L("filename-format"), value = v.FileNameFormat },
                Select("Container", L("output-format"), (int)v.Container, new[] { Option(0, L("auto")), Option(1, ".mp4"), Option(2, ".ts"), Option(3, ".mkv"), Option(4, ".mov") })
            };
            OutputControls(footer);
            try
            {
                footer.Add(Note("filename-preview", Localization.Format("export-filename-preview",
                    OutputFormat.FileName(v.FileNameFormat, draft.FilenameVariables(filenameTime, filenameId)) + OutputFormat.Extension(v.Container, draft.EffectiveCodec))));
            }
            catch (FormatException error)
            {
                footer[0].error = Localization.Format("filename-template-error", error.Message);
            }
            foreach (var error in draft.Errors())
            {
                var field = controls.Concat(footer).FirstOrDefault(c => c.key == FieldKey(error.Field));
                if (field != null) field.error = ErrorText(error);
            }
            var invalidInput = controls.Concat(footer).FirstOrDefault(field => field.key == inputErrorField);
            if (invalidInput != null && string.IsNullOrEmpty(invalidInput.error)) invalidInput.error = message;
            var selection = SelectedTiles().Length >= 2;
            var renderer = RendererController.Instance;
            var busy = renderer == null || renderer.Busy || RendererController.Queue.IsRunning;
            var queue = RendererController.Queue;
            foreach (var obsolete in queueIds.Keys.Where(item => !queue.Items.Contains(item)).ToArray()) queueIds.Remove(obsolete);
            return new ExportView {
                tab = tab, revision = revision, title = L("export-video"), closeLabel = L("cancel"),
                selectionHint = !selection ? L("select-at-least-two-tiles-to-export-a-selection") : "",
                tabs = new[] { L("export-tab-basic"), L("export-tab-game") },
                sectionLabels = new[] { L("preset"), L("export-section-video"), L("export-audio"), L("export-section-output"),
                    L("visible-components"), L("video-encoder"), L("export-section-performance"), L("export-tab-queue"),
                    L("export-section-gameplay"), L("export-section-recovery"), L("export-section-defaults"), L("export-section-storage") },
                controls = controls.ToArray(), footer = footer.ToArray(),
                actions = new[] {
                    selection ? Button(ExportActions.RenderSelection, L("export-video-selection"), busy) : Button(ExportActions.RenderFull, L("export-video"), busy),
                    Button(ExportActions.SaveDefault, L("export-save-default"), busy) },
                queueLabels = new[] { L("queue-up"), L("queue-down"), L("queue-remove"), L("completion-open-video") },
                queue = queueWindow ? queue.Items.Select((item, index) => {
                    if (!queueIds.ContainsKey(item)) queueIds[item] = Guid.NewGuid().ToString("N");
                    var waiting = item.State == QueueItemState.Pending;
                    return new ExportQueueRow { id = queueIds[item], caption = L("queue-state-" + item.State.ToString().ToLowerInvariant()) + " · " + item.Label,
                        error = item.Error, output = item.Output,
                        canMoveUp = waiting && index > 0 && queue.Items[index - 1].State == QueueItemState.Pending,
                        canMoveDown = waiting && index + 1 < queue.Items.Count && queue.Items[index + 1].State == QueueItemState.Pending,
                        removable = item.State != QueueItemState.Running, canOpen = item.State == QueueItemState.Completed && !string.IsNullOrEmpty(item.Output) };
                }).ToArray() : new ExportQueueRow[0],
                message = string.IsNullOrEmpty(message) ? AudioPreview.ErrorMessage ?? "" : message,
                messageIsError = messageIsError || (string.IsNullOrEmpty(message) && !string.IsNullOrEmpty(AudioPreview.ErrorMessage)),
                focusField = focusField, focusSerial = focusSerial, focusCursor = focusCursor,
                variableLabel = L("filename-insert-variable"),
                variables = FileNameTemplateOptions.Tokens.Select((token, index) => new ExportOption(token, FileNameTemplateOptions.Labels[index])).ToArray()
            };
        }

        private void BasicControls(List<ExportControl> fields)
        {
            var v = draft.Values;
            var builtins = new[] { L("custom"), L("preview"), "FullHD", "QHD", "UHD 4K" };
            var presets = builtins.Select((label, index) => new ExportOption("builtin:" + ((RendererPreset)index), label))
                .Concat(UserRenderPresets.Items(Main.Settings).Where(p => p != null).Select(p => new ExportOption("user:" + p.Name, "Preset · " + p.Name))).ToArray();
            fields.Add(Select("Preset", L("preset"), selectedPreset ?? "builtin:" + draft.Preset, presets));
            fields.Add(Text("Width", L("width"))); fields.Add(Text("Height", L("height")));
            if (draft.EffectiveCodec != VideoCodec.ProRes) fields.Add(Text("BitrateMbps", L("bitrate") + " (Mbps)"));
            fields.Add(Text("Fps", L("ingame-fps"))); fields.Add(Text("VideoFps", L("video-fps")));
            VideoEncodingControls(fields);
            fields.Add(Toggle("CaptureAudio", L("capture-audio")));
            if (v.CaptureAudio)
            {
                fields.Add(Select("AudioCodec", L("audio-codec"),
                    (int)AudioCodecCatalog.CompatibleSelection(v.AudioCodec, OutputFormat.Extension(v.Container, draft.EffectiveCodec)),
                    ExportChoices.AudioChoices(v.Container, draft.EffectiveCodec).Select(c => Option((int)c, ExportChoices.AudioCodecLabel(c))).ToArray()));
                fields.Add(Text("AudioGainDb", L("audio-volume-db")));
                fields.Add(new ExportControl { key = "AudioGainSlider", kind = "slider", label = L("audio-volume-db"), value = v.AudioGainDb,
                    min = RendererSettings.MinAudioGainDb, max = RendererSettings.MaxAudioGainDb });
                var percent = v.AudioGainDb <= RendererSettings.MinAudioGainDb ? 0 : Mathf.Pow(10, v.AudioGainDb / 20) * 100;
                fields.Add(Note("audio-percent", percent.ToString("0.#", CultureInfo.InvariantCulture) + "%"));
                fields.Add(Button(ExportActions.AudioPreview, ExportChoices.AudioPreviewCaption));
            }
        }

        private void OutputControls(List<ExportControl> fields)
        {
            fields.Add(new ExportControl { key = "OutputDirectory", kind = "text", label = L("output-folder"), value = Main.Settings.OutputDirectory ?? "" });
            fields.Add(Button(ExportActions.BrowseOutput, L("browse")));
            fields.Add(Note("output-folder-help", L("output-folder-default-help")));
            fields.Add(Note("storage", StorageEstimate()));
        }

        private void GameControls(List<ExportControl> fields)
        {
            fields.Add(Text("EndDelaySeconds", L("end-delay-seconds")));
            fields.Add(Text("RandomSeed", L("render-random-seed")));
            fields.Add(new ExportControl { key="OverridePlanetColors", kind="toggle", label=L("export-planet-override"), value=overridePlanetColors });
            if (overridePlanetColors) {
                var colors = Enum.GetValues(typeof(PlanetColorPreset)).Cast<PlanetColorPreset>()
                    .Where(color => color != PlanetColorPreset.Custom)
                    .Select(color => new ExportOption(color.ToString(),
                        System.Text.RegularExpressions.Regex.Replace(color.ToString(), "(?<=[a-z])(?=[A-Z])", " ")))
                    .ToArray();
                fields.Add(Select("FirePlanetColor", L("export-planet-fire"), fireColor, colors));
                fields.Add(Select("IcePlanetColor", L("export-planet-ice"), iceColor, colors));
            }
            fields.Add(Toggle("BgaMode", L("bga-mode-hide-tiles-planets-hit-sounds")));
            fields.Add(Note("visible-components", L("visible-components")));
            fields.Add(Toggle("ShowPlanetRings", L("show-planet-rings")));
            fields.Add(Toggle("ShowSongTitle", L("show-song-title")));
            fields.Add(Toggle("ShowCountdown", L("show-countdown")));
            fields.Add(Toggle("ShowResultText", L("show-result-text-hit-judgments-stay-hidden")));
            fields.Add(Toggle("ShowHitJudgments", L("show-hit-judgments")));
            fields.Add(Toggle("ShowModOverlay", L("show-mod-overlay")));
            fields.Add(Toggle("ShowAllGameplayHud", L("show-all-gameplay-hud")));
        }

        private void RenderingControls(List<ExportControl> fields)
        {
            fields.Add(Toggle("ShowRenderPreview", L("show-render-preview")));
            fields.Add(Toggle("OpenOutputFolder", L("open-output-folder-after-render")));
        }

        private void VideoEncodingControls(List<ExportControl> fields)
        {
            var v = draft.Values;
            bool hdrifyAvailable = RendererController.HasHdrifyExportAssets;
            fields.Add(new ExportControl {
                key = "HdrTest", kind = "toggle", label = L("hdr-test"), value = draft.HdrTest,
                disabled = !hdrifyAvailable && !draft.HdrTest
            });
            if (!hdrifyAvailable) fields.Add(Note("hdr-test-note", L("hdr-test-requires-hdrify")));
            var available = ExportChoices.AvailableEncoders(draft.EffectiveBitDepth, v.Container, v.ProResProfile);
            var choices = available.Choices.Where(choice => !draft.HdrTest || choice.Codec == VideoCodec.H265).ToArray();
            var selected = new EncoderAvailability.Choice(draft.EffectiveCodec, draft.EffectiveEncoder);
            // Preserve the saved selection while asynchronous probes complete.
            if (!choices.Any(choice => choice.Codec == selected.Codec && choice.Encoder == selected.Encoder))
                choices = new[] { selected }.Concat(choices).ToArray();
            fields.Add(Select("EncoderChoice", L("video-encoder"), ((int)selected.Codec) + ":" + ((int)selected.Encoder),
                choices.Select(choice => new ExportOption(((int)choice.Codec) + ":" + ((int)choice.Encoder), ExportChoices.EncoderLabel(choice), ExportChoices.CodecGroup(choice.Codec))).ToArray(), choices.Length == 0));
            if (choices.Length == 0) fields.Add(Note("encoder-state", L(available.Complete ? "no-compatible-encoders" : "checking-available-encoders")));
            if (selected.Codec == VideoCodec.ProRes)
            {
                fields.Add(Select("ProResProfile", L("prores-profile"), (int)v.ProResProfile,
                    ExportChoices.ProResProfileChoices.Select((profile, index) => Option((int)profile, ExportChoices.ProResProfileLabels[index])).ToArray()));
                fields.Add(Note("prores-profile-note", L("prores-profile-note")));
            }
            if (selected.Codec != VideoCodec.ProRes && selected.Codec != VideoCodec.FFV1)
            {
                fields.Add(Select("Encoding", L("encoding-speed"), (int)v.Encoding, new[] { Option(0, L("maximum")), Option(1, L("balanced")), Option(2, L("quality")) }));
                if (draft.HdrTest) fields.Add(Note("hdr-test-encoder", L("hdr-test-encoder")));
                else fields.Add(Select("BitDepth", L("video-bit-depth"), (int)v.BitDepth, new[] { Option(0, "8-bit"), Option(1, "10-bit") }));
            }
        }

        private void QueueControls(List<ExportControl> fields)
        {
            var queue = RendererController.Queue;
            var renderer = RendererController.Instance;
            var busy = renderer == null || renderer.Busy || queue.IsRunning;
            fields.Add(Note("queue-heading", Localization.Format("queue-heading", queue.PendingCount)));
            fields.Add(Button(ExportActions.QueueAddFull, L("queue-add-full"), busy));
            fields.Add(Button(ExportActions.QueueAddSelection, L("queue-add-selection"), busy || SelectedTiles().Length < 2));
            fields.Add(queue.IsRunning
                ? Button(ExportActions.QueuePause, L("queue-pause-after-current"))
                : Button(ExportActions.QueueStart, L("queue-start"), busy || !queue.HasPending));
            fields.Add(Button(ExportActions.QueueClear, L("queue-clear-finished"),
                !queue.Items.Any(item => item.State != QueueItemState.Pending && item.State != QueueItemState.Running)));
            if (queue.Items.Count == 0) fields.Add(Note("queue-empty", L("export-queue-empty")));
        }

        private string StorageEstimate()
        {
            if (!int.TryParse(draft.Text["Width"], out var width) || !int.TryParse(draft.Text["Height"], out var height)
                || !int.TryParse(draft.Text["VideoFps"], out var fps) || !int.TryParse(draft.EffectiveBitrate, out var bitrate)
                || width < 1 || width > 3840 || height < 1 || height > 2160 || fps < 1 || fps > 240 || bitrate < 1) return "";
            long? free;
            try { free = RenderResources.FreeBytes(OutputDirectory()); } catch { free = null; }
            var available = free.HasValue ? RenderResources.Size(free.Value) : L("storage-unknown");
            var chart = editor != null && editor.floors != null ? editor.floors.Where(f => f != null).ToArray() : new scrFloor[0];
            if (chart.Length < 2) return Localization.Format("storage-available", available);
            var conductor = ADOBase.conductor;
            var pitch = conductor != null && conductor.song != null ? Math.Abs(conductor.song.pitch) : 1d;
            if (pitch < .001 || double.IsNaN(pitch)) pitch = 1;
            ExportDraft.Float(draft.Text["EndDelaySeconds"], out var delay);
            var seconds = Math.Max(0, chart[chart.Length - 1].entryTime) / pitch + Math.Max(0, delay) + 5;
            if (conductor != null && conductor.song != null && conductor.song.clip != null)
                seconds = Math.Max(seconds, conductor.song.clip.length / pitch + Math.Max(0, delay) + 5);
            var result = StorageLine("storage-estimate", seconds, seconds, width, height, fps, bitrate, available);
            var tiles = SelectedTiles();
            var selected = tiles.Length >= 2 ? chart.Where(f => f.seqID >= tiles[0] && f.seqID <= tiles[tiles.Length - 1]).ToArray() : new scrFloor[0];
            if (selected.Length >= 2)
            {
                var duration = Math.Max(1d / fps, (selected[selected.Length - 1].entryTime - selected[0].entryTime) / pitch);
                result += "\n" + StorageLine("storage-selection", duration, Math.Max(0, selected[selected.Length - 1].entryTime) / pitch + 5, width, height, fps, bitrate, available);
            }
            return result + "\n" + L(draft.Values.Codec == VideoCodec.ProRes ? "storage-prores-note" : draft.Values.Codec == VideoCodec.FFV1 ? "storage-ffv1-note" : "storage-estimate-note");
        }

        private string StorageLine(string key, double seconds, double audioSeconds, int width, int height, int fps, int bitrate, string available)
        {
            var video = RenderResources.VideoBytes(seconds, width, height, fps, bitrate, draft.Values.Codec, draft.Values.ProResProfile);
            return Localization.Format(key, RenderResources.Size(video), RenderResources.Size(RenderResources.RequiredBytes(video, audioSeconds, draft.Values.CaptureAudio)), available);
        }

        private static string FieldKey(string key)
        {
            switch (key)
            {
                case "width": return "Width"; case "height": return "Height"; case "bitrate": return "BitrateMbps";
                case "ingame-fps": return "Fps"; case "video-fps": return "VideoFps";
                case "render-random-seed": return "RandomSeed";
                case "end-delay-seconds": return "EndDelaySeconds"; case "output-format": return "Container";
                default: return key;
            }
        }
        private static string ErrorText(ExportFieldError error) => L(error.Message);
    }
}
