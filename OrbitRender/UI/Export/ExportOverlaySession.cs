using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using OrbitRender.Core;
using OrbitRender.Core.Formats;
using OrbitRender.Core.Settings;
using OrbitRender.Render.Controller;
using OrbitRender.Render.Encoders;
using OrbitRender.UI.Settings;

namespace OrbitRender.UI.Export
{
    internal sealed partial class ExportOverlaySession : IDisposable
    {
        private readonly scnEditor editor;
        private readonly Action<RenderRequestOptions> startRender;
        private readonly Action startQueue;
        private readonly Action<string> recoverAudio;
        private readonly DateTime filenameTime = DateTime.Now;
        private readonly string filenameId = Guid.NewGuid().ToString("N").Substring(0, 6);
        private readonly Dictionary<RenderQueueItem, string> queueIds = new Dictionary<RenderQueueItem, string>();
        private ExportDraft draft;
        private string selectedPreset, presetName = "", message = "", focusField = "";
        private string inputErrorField = "";
        private int tab, revision, focusSerial;
        private int focusCursor = -1;
        private bool outputDirty;
        private bool overridePlanetColors;
        private string fireColor = nameof(PlanetColorPreset.DefaultRed), iceColor = nameof(PlanetColorPreset.DefaultBlue);
        private bool messageIsError;

        internal ExportOverlaySession(scnEditor editor, Action<RenderRequestOptions> startRender, Action startQueue, Action<string> recoverAudio)
        {
            this.editor = editor; this.startRender = startRender; this.startQueue = startQueue; this.recoverAudio = recoverAudio;
            draft = ExportDraft.From(Main.Settings);
        }

        internal string Read() => JsonConvert.SerializeObject(View());

        internal string Dispatch(string json)
        {
            var previousFocus = focusSerial;
            inputErrorField = ""; messageIsError = false;
            try
            {
                if (json == null || json.Length > 32768) throw new ArgumentException("Invalid overlay command.");
                var command = JObject.Parse(json);
                var action = command.Value<string>("action");
                message = "";
                switch (action)
                {
                    case ExportActions.Field: SetField(command.Value<string>("key"), command["value"]); break;
                    case ExportActions.Tab:
                        var selectedTab = command.Value<int>("value");
                        if (selectedTab < 0 || selectedTab > 1) throw new ArgumentOutOfRangeException("tab");
                        tab = selectedTab; AudioPreview.Stop(); break;
                    case ExportActions.InsertVariable: InsertVariable(command); break;
                    case ExportActions.PresetSave: SavePreset(); break;
                    case ExportActions.PresetDelete: DeletePreset(); break;
                    case ExportActions.SaveDefault: SaveDefaults(); message = Localization.Get("export-defaults-saved"); break;
                    case ExportActions.BrowseOutput: BrowseOutput(); break;
                    case ExportActions.OutputSave: PersistOutput(); break;
                    case ExportActions.AudioPreview: PreviewAudio(); break;
                    case ExportActions.RefreshEncoders: EncoderAvailability.Refresh(); break;
                    case ExportActions.RenderFull: Render(false); break;
                    case ExportActions.RenderSelection: Render(true); break;
                    case ExportActions.QueueAddFull: AddQueue(false); break;
                    case ExportActions.QueueAddSelection: AddQueue(true); break;
                    case ExportActions.QueueStart:
                        EnsureIdle(); CheckFfmpeg();
                        if (!RendererController.Queue.HasPending) throw new InvalidOperationException(Localization.Get("export-err-queue-empty"));
                        startQueue(); break;
                    case ExportActions.QueuePause: RendererController.Queue.Pause(); break;
                    case ExportActions.QueueClear: RendererController.Queue.ClearFinished(); break;
                    case ExportActions.RecoverAudio:
                        EnsureIdle();
                        var file = FileDialogService.PickFile(OutputDirectory(), "recovery-select");
                        if (!string.IsNullOrEmpty(file)) recoverAudio(file);
                        break;
                    case ExportActions.QueueUp: case ExportActions.QueueDown: case ExportActions.QueueRemove: case ExportActions.QueueOpen: QueueAction(action, command.Value<string>("id")); break;
                    default: throw new ArgumentException("Unknown overlay action: " + action);
                }
            }
            catch (Exception error)
            {
                message = error.Message; messageIsError = true;
                if (focusSerial != previousFocus) inputErrorField = focusField;
            }
            revision++;
            return Read();
        }

        private void SetField(string key, JToken value)
        {
            if (key == "HdrTest")
            {
                var enabled = value.Value<bool>();
                if (enabled && !RendererController.HasHdrifyExportAssets)
                    throw new InvalidOperationException(Localization.Get("hdr-test-requires-hdrify"));
                draft.HdrTest = enabled;
                return;
            }
            if (key == "OverridePlanetColors") { overridePlanetColors = value.Value<bool>(); return; }
            if (key == "FirePlanetColor") { fireColor = value.Value<string>(); return; }
            if (key == "IcePlanetColor") { iceColor = value.Value<string>(); return; }
            if (key == "OutputDirectory") { Main.Settings.OutputDirectory = value.Value<string>() ?? ""; outputDirty = true; return; }
            if (key == "PresetName") { presetName = value.Value<string>() ?? ""; return; }
            if (key == "Preset") { ApplyPreset(value.Value<string>()); return; }
            if (key == "EncoderChoice")
            {
                var parts = (value.Value<string>() ?? "").Split(':');
                var available = ExportChoices.AvailableEncoders(draft.EffectiveBitDepth, draft.Values.Container, draft.Values.ProResProfile);
                var choice = available.Choices.FirstOrDefault(c => parts.Length == 2 && ((int)c.Codec).ToString() == parts[0] && ((int)c.Encoder).ToString() == parts[1]);
                if (choice == null || (draft.HdrTest && choice.Codec != VideoCodec.H265))
                    throw new ArgumentException(Localization.Get("export-err-no-encoder"));
                if (draft.HdrTest) { draft.HdrEncoder = choice.Encoder; return; }
                draft.Values.Codec = choice.Codec; draft.Values.Encoder = choice.Encoder; NormalizeAudio(); return;
            }
            if (draft.Text.ContainsKey(key))
            {
                draft.Text[key] = value.Value<string>() ?? "";
                // Hand-edited resolution or bitrate no longer matches the built-in profile.
                if (key == "Width" || key == "Height" || key == "BitrateMbps") draft.Preset = RendererPreset.Custom;
                if (key == "AudioGainDb" && ExportDraft.Float(draft.Text[key], out var gain))
                {
                    draft.Values.AudioGainDb = RendererSettings.ClampAudioGainDb(gain);
                    AudioPreview.SetGain(draft.Values.AudioGainDb);
                }
                return;
            }
            if (key == "AudioGainSlider")
            {
                var gain = RendererSettings.ClampAudioGainDb(value.Value<float>());
                draft.Values.AudioGainDb = gain; draft.Text["AudioGainDb"] = ExportDraft.Number(gain); AudioPreview.SetGain(gain); return;
            }
            var field = typeof(UserRenderPreset).GetField(key ?? "");
            if (field == null || key == "Name") throw new ArgumentException("Unknown export field: " + key);
            if (field.FieldType == typeof(bool)) field.SetValue(draft.Values, value.Value<bool>());
            else if (field.FieldType == typeof(string)) field.SetValue(draft.Values, value.Value<string>() ?? "");
            else if (field.FieldType.IsEnum)
            {
                var enumValue = Enum.Parse(field.FieldType, value.Value<string>() ?? "", true);
                if (!Enum.IsDefined(field.FieldType, enumValue)) throw new ArgumentException("Unsupported choice: " + key);
                field.SetValue(draft.Values, enumValue);
            }
            else throw new ArgumentException("This field cannot be edited directly: " + key);
            if (key == "CaptureAudio" && !draft.Values.CaptureAudio) AudioPreview.Stop();
            NormalizeAudio();
        }

        private void NormalizeAudio() => draft.Values.AudioCodec = AudioCodecCatalog.CompatibleSelection(draft.Values.AudioCodec,
            OutputFormat.Extension(draft.Values.Container, draft.Values.Codec));

        private void ApplyPreset(string id)
        {
            AudioPreview.Stop();
            if (id != null && id.StartsWith("builtin:", StringComparison.Ordinal))
            {
                if (!Enum.TryParse(id.Substring(8), out RendererPreset preset) || !Enum.IsDefined(typeof(RendererPreset), preset)) throw new ArgumentException("Invalid preset.");
                selectedPreset = null; draft.ApplyPreset(preset); return;
            }
            var name = id != null && id.StartsWith("user:", StringComparison.Ordinal) ? id.Substring(5) : "";
            var saved = UserRenderPresets.Items(Main.Settings).FirstOrDefault(p => p != null && p.Name == name);
            if (saved == null) throw new ArgumentException(Localization.Get("user-preset-missing"));
            var settings = new RendererSettings(); saved.ApplyTo(settings);
            var hdrTest = draft.HdrTest;
            var hdrEncoder = draft.HdrEncoder;
            draft = ExportDraft.From(settings);
            draft.HdrTest = hdrTest;
            draft.HdrEncoder = hdrEncoder;
            selectedPreset = "user:" + saved.Name;
            overridePlanetColors = saved.OverridePlanetColors;
            fireColor = string.IsNullOrEmpty(saved.FirePlanetColor) ? nameof(PlanetColorPreset.DefaultRed) : saved.FirePlanetColor;
            iceColor = string.IsNullOrEmpty(saved.IcePlanetColor) ? nameof(PlanetColorPreset.DefaultBlue) : saved.IcePlanetColor;
        }

        private RenderRequestOptions ValidatedOptions(bool selection = false)
        {
            var errors = draft.Errors();
            if (errors.Count != 0)
            {
                var first = errors[0]; if (first.Tab >= 0) tab = first.Tab;
                Focus(FieldKey(first.Field)); throw new ArgumentException(ErrorText(first));
            }
            try { OutputFormat.FileName(draft.Values.FileNameFormat, draft.FilenameVariables(filenameTime, filenameId)); }
            catch (FormatException error) { tab = 0; Focus("FileNameFormat"); throw new ArgumentException(Localization.Format("filename-template-error", error.Message)); }
            if (draft.HdrTest && !RendererController.HasHdrifyExportAssets)
                throw new InvalidOperationException(Localization.Get("hdr-test-requires-hdrify"));
            var options = draft.CreateOptions();
            if (overridePlanetColors) {
                options.FirePlanetColor = fireColor; options.IcePlanetColor = iceColor;
            }
            try { options.OutputDirectory = OutputDirectory(); }
            catch (Exception error) { tab = 0; Focus("OutputDirectory"); throw new ArgumentException(Localization.Format("output-folder-invalid", error.Message)); }
            if (selection)
            {
                var selected = SelectedTiles();
                if (selected.Length < 2) throw new ArgumentException(Localization.Get("select-at-least-two-tiles-to-export-a-selection"));
                options.SelectionStartTile = selected[0]; options.SelectionEndTile = selected[selected.Length - 1];
            }
            return options;
        }

        private void Focus(string field, int cursor = -1) { focusField = field; focusCursor = cursor; focusSerial++; }
        private string OutputDirectory() => Main.Settings.ResolveOutputDirectory();
        private int[] SelectedTiles() => editor != null && editor.selectedFloors != null
            ? editor.selectedFloors.Where(f => f != null).Select(f => f.seqID).Distinct().OrderBy(id => id).ToArray() : new int[0];

        private void EnsureIdle()
        {
            if (!Main.IsEditorScene || editor == null || editor.isLoading || editor.customLevel == null || editor.customLevel.levelData == null)
                throw new InvalidOperationException(Localization.Get("open-a-custom-level-then-render"));
            if (RendererController.Instance == null || RendererController.Instance.Busy || RendererController.Queue.IsRunning)
                throw new InvalidOperationException(Localization.Get("a-render-is-already-in-progress"));
        }

        private static void CheckFfmpeg()
        {
            FfmpegInstaller.CheckForExport();
            if (FfmpegInstaller.NeedsInstallation || FfmpegInstaller.IsInstallPromptVisible) throw new InvalidOperationException(Localization.Get("export-err-ffmpeg-first"));
        }

        private void Render(bool selection)
        {
            EnsureIdle(); var options = ValidatedOptions(selection); CheckFfmpeg();
            PersistOutput(); startRender(options);
        }

        private void AddQueue(bool selection)
        {
            EnsureIdle(); var options = ValidatedOptions(selection);
            var profile = RendererSettings.GetPresetProfile(draft.Preset);
            options.Width = options.Width ?? profile.Width; options.Height = options.Height ?? profile.Height;
            options.BitrateMbps = options.BitrateMbps ?? profile.BitrateMbps;
            PersistOutput();
            var label = string.Format("{0} · {1}x{2} / {3} FPS · {4} · {5}{6}", ExportFileName.LevelName,
                options.Width, options.Height, options.VideoFps, options.VideoCodec,
                Localization.Get(draft.Values.BgaMode ? "queue-bga" : "queue-game"),
                selection ? " · " + options.SelectionStartTile + "–" + options.SelectionEndTile : "");
            RendererController.Queue.Add(editor.customLevel.levelData, label, options);
        }

        private void SaveDefaults()
        {
            ValidatedOptions(); draft.ToSettings(Main.Settings).Save(Main.Entry);
        }

        private void SavePreset()
        {
            ValidatedOptions();
            var error = UserRenderPresets.Save(Main.Settings, presetName, draft.ToSettings());
            if (error != null) { tab = 0; Focus("PresetName"); throw new ArgumentException(Localization.Get(error)); }
            // A preset snapshots every tab, including the render-only planet colors.
            var saved = UserRenderPresets.Items(Main.Settings).FirstOrDefault(p => p != null && p.Name == presetName.Trim());
            if (saved != null) { saved.OverridePlanetColors = overridePlanetColors; saved.FirePlanetColor = fireColor; saved.IcePlanetColor = iceColor; }
            Main.Settings.Save(Main.Entry); selectedPreset = "user:" + presetName.Trim(); presetName = "";
        }

        internal string SelectedUserPreset => selectedPreset != null && selectedPreset.StartsWith("user:", StringComparison.Ordinal)
            ? selectedPreset.Substring(5) : null;

        private void DeletePreset()
        {
            var name = SelectedUserPreset;
            var items = UserRenderPresets.Items(Main.Settings);
            var index = items.FindIndex(p => p != null && p.Name == name);
            if (index < 0) throw new ArgumentException(Localization.Get("user-preset-missing"));
            items.RemoveAt(index);
            Main.Settings.Save(Main.Entry);
            // Current values stay; only the saved entry goes away.
            selectedPreset = null; draft.Preset = RendererPreset.Custom;
        }

        private void BrowseOutput()
        {
            string initial;
            try { initial = OutputDirectory(); } catch { initial = FileDialogService.GetGameDirectory(); }
            var path = FileDialogService.PickFolder(initial);
            if (string.IsNullOrEmpty(path)) return;
            Main.Settings.OutputDirectory = path; outputDirty = true; PersistOutput();
        }

        private void PersistOutput() { if (outputDirty) { Main.Settings.Save(Main.Entry); outputDirty = false; } }

        private void PreviewAudio()
        {
            if (!draft.Values.CaptureAudio) return;
            if (!ExportDraft.Float(draft.Text["AudioGainDb"], out var gain)) throw new ArgumentException(Localization.Get("export-err-audio-gain"));
            var wasPlaying = AudioPreview.IsActive;
            if (!AudioPreview.Toggle(gain) && !wasPlaying) throw new InvalidOperationException(AudioPreview.ErrorMessage ?? Localization.Get("audio-preview-unavailable"));
        }

        private void InsertVariable(JObject command)
        {
            var token = command.Value<string>("value");
            if (!FileNameTemplateOptions.Tokens.Contains(token)) throw new ArgumentException("Unknown filename variable.");
            var text = draft.Values.FileNameFormat ?? "";
            var start = Math.Max(0, Math.Min(command.Value<int>("start"), text.Length));
            var end = Math.Max(start, Math.Min(command.Value<int>("end"), text.Length));
            draft.Values.FileNameFormat = text.Substring(0, start) + token + text.Substring(end);
            Focus("FileNameFormat", start + token.Length);
        }

        private void QueueAction(string action, string id)
        {
            var pair = queueIds.FirstOrDefault(p => p.Value == id);
            var item = pair.Key;
            if (item == null || !RendererController.Queue.Items.Contains(item)) throw new ArgumentException(Localization.Get("export-err-queue-changed"));
            switch (action)
            {
                case ExportActions.QueueUp: RendererController.Queue.Move(item, -1); break;
                case ExportActions.QueueDown: RendererController.Queue.Move(item, 1); break;
                case ExportActions.QueueRemove: RendererController.Queue.Remove(item); break;
                case ExportActions.QueueOpen: if (item.State == QueueItemState.Completed && !string.IsNullOrEmpty(item.Output)) Application.OpenURL(new Uri(item.Output).AbsoluteUri); break;
            }
        }

        public void Dispose()
        {
            AudioPreview.Stop();
            try { PersistOutput(); } catch (Exception error) { Main.Entry.Logger.Error("[UI Toolkit] Output folder settings: " + error); }
        }
    }
}
