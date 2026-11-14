using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OrbitRender.Renderer;
using UnityEngine;

namespace OrbitRender.UI
{
    internal sealed class ExportOption
    {
        public string id, label;
        internal ExportOption(string id, string label) { this.id = id; this.label = label; }
    }

    internal sealed class ExportControl
    {
        public string key, kind, label, error = "", action = "";
        public object value;
        public bool disabled;
        public float min, max;
        public ExportOption[] options = new ExportOption[0];
    }

    internal sealed class ExportQueueRow
    {
        public string id, caption, error, output;
        public bool movable, removable, canOpen;
    }

    internal sealed class ExportView
    {
        public int tab, revision, focusSerial, focusCursor;
        public string title, closeLabel, message, focusField, summary, selectionHint;
        public string[] tabs;
        public string[] sectionLabels;
        public ExportControl[] controls, footer, actions;
        public ExportQueueRow[] queue;
        public string[] queueLabels;
        public bool filenameHelp;
        public bool messageIsError;
        public string variableLabel;
        public ExportOption[] variables;
        public string[] filenameHelpText;
    }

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

        internal ExportView View()
        {
            NormalizeAudio();
            var v = draft.Values;
            var controls = new List<ExportControl>();
            if (tab != 1 && tab != 4) controls.Add(Button("help", L(help ? "export-help-hide" : "export-help-show")));
            if (tab == 0) BasicControls(controls);
            else if (tab == 1) GameControls(controls);
            else if (tab == 2) AdvancedControls(controls);
            else if (tab == 3) QueueControls(controls);
            else OutputControls(controls);
            var footer = new List<ExportControl> {
                new ExportControl { key = "FileNameFormat", kind = "text", label = L("filename-format"), value = v.FileNameFormat },
                Button("filename-help", L("export-filename-help")),
                Select("Container", L("output-format"), (int)v.Container, new[] { Option(0, L("auto")), Option(1, ".mp4"), Option(2, ".ts"), Option(3, ".mkv"), Option(4, ".mov") }),
                new ExportControl { key = "SaveAsDefault", kind = "toggle", label = L("save-these-values-as-the-default-renderer-settings"), value = draft.SaveAsDefault }
            };
            try
            {
                footer.Add(Note("filename-preview", Localization.Format("export-filename-preview",
                    OutputFormat.FileName(v.FileNameFormat, draft.FilenameVariables(filenameTime, filenameId)) + OutputFormat.Extension(v.Container, v.Codec))));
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
                summary = draft.Text["Width"] + " × " + draft.Text["Height"] + " · " + draft.Text["VideoFps"] + " FPS · "
                    + VideoCodecCatalog.Get(v.Codec).DisplayName + " / " + OutputFormat.Extension(v.Container, v.Codec).TrimStart('.').ToUpperInvariant(),
                selectionHint = !selection ? L("select-at-least-two-tiles-to-export-a-selection") : "",
                tabs = new[] { L("export-tab-basic"), L("export-tab-game"), L("export-tab-advanced"), L("export-tab-queue"), L("export-tab-output") },
                sectionLabels = new[] { L("preset"), L("export-section-video"), L("export-audio"), L("export-section-output"),
                    L("visible-components"), L("video-encoder"), L("export-section-performance"), L("export-tab-queue"),
                    L("export-section-gameplay"), L("export-section-recovery"), L("export-section-defaults"), L("export-section-storage") },
                controls = controls.ToArray(), footer = tab == 4 ? footer.ToArray() : new ExportControl[0],
                actions = new[] { Button("render-full", L("export-video"), busy),
                    Button("render-selection", L("export-video-selection"), busy || !selection),
                    Button("queue-add-full", L("queue-add-full"), busy),
                    Button("queue-add-selection", L("queue-add-selection"), busy || !selection),
                    Button("save-default", L("export-save-default"), busy) },
                queueLabels = new[] { L("queue-up"), L("queue-down"), L("queue-remove"), L("completion-open-video") },
                queue = tab == 3 ? queue.Items.Select(item => {
                    if (!queueIds.ContainsKey(item)) queueIds[item] = Guid.NewGuid().ToString("N");
                    return new ExportQueueRow { id = queueIds[item], caption = L("queue-state-" + item.State.ToString().ToLowerInvariant()) + " · " + item.Label,
                        error = item.Error, output = item.Output, movable = item.State == QueueItemState.Pending,
                        removable = item.State != QueueItemState.Running, canOpen = item.State == QueueItemState.Completed && !string.IsNullOrEmpty(item.Output) };
                }).ToArray() : new ExportQueueRow[0],
                message = string.IsNullOrEmpty(message) ? AudioPreview.ErrorMessage ?? "" : message,
                messageIsError = messageIsError || (string.IsNullOrEmpty(message) && !string.IsNullOrEmpty(AudioPreview.ErrorMessage)),
                focusField = focusField, focusSerial = focusSerial, focusCursor = focusCursor, filenameHelp = filenameHelp,
                variableLabel = L("filename-insert-variable"),
                variables = FileNameTemplateOptions.Tokens.Select((token, index) => new ExportOption(token, FileNameTemplateOptions.Labels[index])).ToArray(),
                filenameHelpText = filenameHelp ? new[] { L("filename-format-help"), L("filename-template-help") } : new string[0]
            };
        }

        private void BasicControls(List<ExportControl> fields)
        {
            var v = draft.Values;
            var builtins = new[] { L("custom"), L("preview"), "FullHD", "QHD", "UHD 4K" };
            var presets = builtins.Select((label, index) => new ExportOption("builtin:" + ((RendererPreset)index), label))
                .Concat(UserRenderPresets.Items(Main.Settings).Where(p => p != null).Select(p => new ExportOption("user:" + p.Name, "Preset · " + p.Name))).ToArray();
            fields.Add(Select("Preset", L("preset"), selectedPreset ?? "builtin:" + draft.Preset, presets));
            fields.Add(new ExportControl { key = "PresetName", kind = "text", label = L("user-preset-name"), value = presetName });
            fields.Add(Button("preset-save", L("user-preset-save-title")));
            if (draft.Preset == RendererPreset.Custom)
            {
                fields.Add(Text("Width", L("width"))); fields.Add(Text("Height", L("height")));
                if (v.Codec != VideoCodec.ProRes) fields.Add(Text("BitrateMbps", L("bitrate") + " (Mbps)"));
            }
            else fields.Add(Note("preset-output", v.Codec == VideoCodec.ProRes
                ? Localization.Format("prores-preset-output", draft.Text["Width"], draft.Text["Height"], draft.Text["Fps"], draft.Text["VideoFps"], ProResProfiles.DisplayName(v.ProResProfile))
                : Localization.Format("preset-output", draft.Text["Width"], draft.Text["Height"], draft.Text["Fps"], draft.Text["VideoFps"], draft.Text["BitrateMbps"])));
            fields.Add(Text("Fps", L("ingame-fps"))); fields.Add(Text("VideoFps", L("video-fps")));
            if (help) fields.Add(Note("help-fps", L("help-fps")));
            fields.Add(Toggle("CaptureAudio", L("capture-audio")));
            if (v.CaptureAudio)
            {
                fields.Add(Select("AudioCodec", L("audio-codec"), (int)v.AudioCodec,
                    SettingsUi.AudioChoices(v.Container, v.Codec).Select(c => Option((int)c, SettingsUi.AudioCodecLabel(c))).ToArray()));
                fields.Add(Text("AudioGainDb", L("audio-volume-db")));
                fields.Add(new ExportControl { key = "AudioGainSlider", kind = "slider", label = L("audio-volume-db"), value = v.AudioGainDb,
                    min = RendererSettings.MinAudioGainDb, max = RendererSettings.MaxAudioGainDb });
                var percent = v.AudioGainDb <= RendererSettings.MinAudioGainDb ? 0 : Mathf.Pow(10, v.AudioGainDb / 20) * 100;
                fields.Add(Note("audio-percent", percent.ToString("0.#", CultureInfo.InvariantCulture) + "%"));
                fields.Add(Button("audio-preview", SettingsUi.AudioPreviewCaption));
                if (help) fields.Add(Note("help-audio", L("help-audio")));
            }
        }

        private void OutputControls(List<ExportControl> fields)
        {
            fields.Add(new ExportControl { key = "OutputDirectory", kind = "text", label = L("output-folder"), value = Main.Settings.OutputDirectory ?? "" });
            fields.Add(Button("browse-output", L("browse")));
            fields.Add(Note("output-folder-help", L("output-folder-default-help")));
            fields.Add(Note("storage", StorageEstimate()));
        }

        private void GameControls(List<ExportControl> fields)
        {
            fields.Add(Text("EndDelaySeconds", L("end-delay-seconds")));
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

        private void AdvancedControls(List<ExportControl> fields)
        {
            var v = draft.Values;
            fields.Add(Button("recover-audio", L("recovery-retry")));
            var available = SettingsUi.AvailableEncoders(v.BitDepth, v.Container, v.ProResProfile);
            var choices = available.Complete ? available.Choices : new EncoderAvailability.Choice[0];
            if (choices.Length > 0)
            {
                var selected = choices[EncoderAvailability.SelectionIndex(choices, v.Codec, v.Encoder)];
                v.Codec = selected.Codec; v.Encoder = selected.Encoder; NormalizeAudio();
            }
            fields.Add(Select("EncoderChoice", L("video-encoder"), ((int)v.Codec) + ":" + ((int)v.Encoder),
                choices.Select(choice => new ExportOption(((int)choice.Codec) + ":" + ((int)choice.Encoder), SettingsUi.EncoderLabel(choice))).ToArray(), choices.Length == 0));
            if (choices.Length == 0) fields.Add(Note("encoder-state", L(available.Complete ? "no-compatible-encoders" : "checking-available-encoders")));
            fields.Add(Button("refresh-encoders", L("refresh-encoders")));
            if (v.Codec == VideoCodec.ProRes)
            {
                fields.Add(Select("ProResProfile", L("prores-profile"), (int)v.ProResProfile,
                    SettingsUi.ProResProfileChoices.Select((profile, index) => Option((int)profile, SettingsUi.ProResProfileLabels[index])).ToArray()));
                fields.Add(Note("prores-profile-note", L("prores-profile-note")));
            }
            if (help)
            {
                var key = v.Codec == VideoCodec.ProRes ? "help-prores" : v.Codec == VideoCodec.FFV1 ? "help-ffv1" : "help-bit-depth";
                fields.Add(Note(key, L(key))); fields.Add(Note("help-encoder", L("help-encoder")));
                if (choices.Length > 0)
                {
                    var selected = choices[EncoderAvailability.SelectionIndex(choices, v.Codec, v.Encoder)];
                    fields.Add(Note("help-compatibility", Localization.Format("help-compatibility", SettingsUi.EncoderLabel(selected),
                        VideoCodecCatalog.PixelFormat(v.Codec, v.BitDepth, v.ProResProfile,
                            VideoCodecCatalog.Get(v.Codec).ResolveEncoder(v.Encoder, false, false, false, false, v.BitDepth)), OutputFormat.Extension(v.Container, v.Codec))));
                }
            }
            if (v.Codec != VideoCodec.ProRes && v.Codec != VideoCodec.FFV1)
            {
                fields.Add(Select("Encoding", L("encoding-speed"), (int)v.Encoding, new[] { Option(0, L("maximum")), Option(1, L("balanced")), Option(2, L("quality")) }));
                fields.Add(Select("BitDepth", L("video-bit-depth"), (int)v.BitDepth, new[] { Option(0, "8-bit"), Option(1, "10-bit") }));
            }
            fields.Add(Select("BufferPolicy", L("frame-buffer-policy"), (int)v.BufferPolicy,
                new[] { Option(0, L("buffer-low")), Option(1, L("buffer-balanced")), Option(2, L("buffer-throughput")) }));
            if (int.TryParse(draft.Text["Width"], out var width) && int.TryParse(draft.Text["Height"], out var height) && width > 0 && width <= 3840 && height > 0 && height <= 2160)
            {
                var bytes = width * height * 4; var count = RenderResources.BufferCount(bytes, v.BufferPolicy);
                fields.Add(Note("frame-buffer-estimate", Localization.Format("frame-buffer-estimate", count, RenderResources.Size((long)bytes * count))));
            }
            fields.Add(Toggle("ShowRenderPreview", L("show-render-preview")));
            fields.Add(Toggle("OpenOutputFolder", L("open-output-folder-after-render")));
        }

        private void QueueControls(List<ExportControl> fields)
        {
            var queue = RendererController.Queue;
            fields.Add(Note("queue-heading", Localization.Format("queue-heading", queue.PendingCount)));
            if (help) fields.Add(Note("queue-help", L("queue-help")));
            fields.Add(Button("queue-start", L("queue-start"), !queue.HasPending || queue.IsRunning || RendererController.Instance == null || RendererController.Instance.Busy));
            fields.Add(Button("queue-pause", L("queue-pause-after-current"), !queue.IsRunning));
            fields.Add(Button("queue-clear", L("queue-clear-finished")));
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
                case "end-delay-seconds": return "EndDelaySeconds"; case "output-format": return "Container";
                default: return key;
            }
        }
        private static string ErrorText(ExportFieldError error) => L(error.Message);
    }
}
