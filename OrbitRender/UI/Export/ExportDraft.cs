using System;
using System.Collections.Generic;
using System.Globalization;
using OrbitRender.Core;
using OrbitRender.Core.Formats;
using OrbitRender.Core.Settings;
using OrbitRender.Render.Controller;

namespace OrbitRender.UI.Export
{
    internal sealed class ExportDraft
    {
        internal UserRenderPreset Values;
        internal RendererPreset Preset;
        internal bool HdrTest;
        internal VideoEncoder? HdrEncoder;
        internal VideoEncoder EffectiveEncoder => HdrTest
            ? HdrEncoder ?? (Values.Codec == VideoCodec.H265 ? Values.Encoder : VideoEncoder.Auto)
            : Values.Encoder;
        internal VideoBitDepth EffectiveBitDepth => HdrTest ? VideoBitDepth.Ten : Values.BitDepth;
        internal VideoCodec EffectiveCodec => HdrTest ? VideoCodec.H265 : Values.Codec;
        internal readonly Dictionary<string, string> Text = new Dictionary<string, string>();
        internal static string Number(object value) => Convert.ToString(value, CultureInfo.InvariantCulture);

        internal static ExportDraft From(RendererSettings settings)
        {
            var draft = new ExportDraft { Values = UserRenderPreset.Capture("", settings), Preset = settings.Preset };
            draft.SyncText();
            draft.Text["RandomSeed"] = string.Empty;
            return draft;
        }

        private void SyncText()
        {
            Text["Width"] = Number(Values.Width); Text["Height"] = Number(Values.Height);
            Text["Fps"] = Number(Values.Fps); Text["VideoFps"] = Number(Values.VideoFps);
            Text["BitrateMbps"] = Number(Values.BitrateMbps); Text["EndDelaySeconds"] = Number(Values.EndDelaySeconds);
            Text["AudioGainDb"] = Number(Values.AudioGainDb);
        }

        internal void ApplyPreset(RendererPreset preset)
        {
            Preset = preset;
            if (preset == RendererPreset.Custom) return;
            var profile = RendererSettings.GetPresetProfile(preset);
            Values.Width = profile.Width; Values.Height = profile.Height;
            Values.Fps = profile.TargetFps; Values.VideoFps = profile.VideoFps; Values.BitrateMbps = profile.BitrateMbps;
            Text["Width"] = Number(Values.Width); Text["Height"] = Number(Values.Height);
            Text["Fps"] = Number(Values.Fps); Text["VideoFps"] = Number(Values.VideoFps);
            Text["BitrateMbps"] = Number(Values.BitrateMbps);
        }

        internal string EffectiveBitrate => EffectiveCodec == VideoCodec.ProRes ? "36" : Text["BitrateMbps"];

        internal List<ExportFieldError> Errors()
        {
            var errors = ExportValidation.Check(true, Text["Width"], Text["Height"],
                EffectiveBitrate, Text["Fps"], Text["VideoFps"], Text["EndDelaySeconds"]);
            if (!string.IsNullOrWhiteSpace(Text["RandomSeed"])
                && !int.TryParse(Text["RandomSeed"], NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                errors.Add(new ExportFieldError("render-random-seed", "invalid-render-random-seed", -1));
            var compatibility = ExportValidation.ContainerError(EffectiveCodec, Values.Container);
            if (compatibility != null) errors.Add(new ExportFieldError("output-format", compatibility, -1));
            if (Values.CaptureAudio && (!Float(Text["AudioGainDb"], out var gain) || gain < RendererSettings.MinAudioGainDb || gain > RendererSettings.MaxAudioGainDb))
                errors.Add(new ExportFieldError("AudioGainDb", "audio-gain-invalid"));
            return errors;
        }

        internal RenderRequestOptions CreateOptions()
        {
            var errors = Errors();
            if (errors.Count != 0) throw new ArgumentException(Localization.Get(errors[0].Message));
            var v = Values;
            Float(Text["EndDelaySeconds"], out var delay);
            if (!Float(Text["AudioGainDb"], out var gain)) gain = Values.AudioGainDb;
            var options = new RenderRequestOptions {
                Preset = Preset, EndDelaySeconds = delay,
                CaptureAudio = v.CaptureAudio, AudioGainDb = RendererSettings.ClampAudioGainDb(gain),
                AudioCodec = AudioCodecCatalog.CompatibleSelection(v.AudioCodec, OutputFormat.Extension(v.Container, EffectiveCodec)),
                ShowRenderPreview = v.ShowRenderPreview,
                BgaMode = v.BgaMode, ShowPlanetRings = v.ShowPlanetRings, ShowSongTitle = v.ShowSongTitle,
                ShowCountdown = v.ShowCountdown, ShowResultText = v.ShowResultText, ShowHitJudgments = v.ShowHitJudgments,
                ShowModOverlay = v.ShowModOverlay, ShowAllGameplayHud = v.ShowAllGameplayHud,
                Encoding = v.Encoding, Encoder = EffectiveEncoder,
                VideoCodec = EffectiveCodec, BitDepth = EffectiveBitDepth, HdrTest = HdrTest,
                ProResProfile = v.ProResProfile, Container = v.Container, FileNameFormat = v.FileNameFormat,
                OpenOutputFolder = v.OpenOutputFolder, TargetFps = int.Parse(Text["Fps"]), VideoFps = int.Parse(Text["VideoFps"])
            };
            if (int.TryParse(Text["RandomSeed"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var seed))
                options.RandomSeed = seed;
            options.Width = int.Parse(Text["Width"]); options.Height = int.Parse(Text["Height"]);
            options.BitrateMbps = int.Parse(EffectiveBitrate);
            return options;
        }

        internal RendererSettings ToSettings(RendererSettings target = null)
        {
            var options = CreateOptions();
            var copy = new UserRenderPreset();
            foreach (var field in typeof(UserRenderPreset).GetFields()) field.SetValue(copy, field.GetValue(Values));
            var profile = RendererSettings.GetPresetProfile(Preset);
            copy.Width = options.Width ?? profile.Width; copy.Height = options.Height ?? profile.Height;
            copy.BitrateMbps = Values.Codec == VideoCodec.ProRes && Preset == RendererPreset.Custom
                ? (target ?? new RendererSettings()).BitrateMbps : options.BitrateMbps ?? profile.BitrateMbps;
            copy.Fps = options.TargetFps.Value; copy.VideoFps = options.VideoFps.Value;
            copy.EndDelaySeconds = options.EndDelaySeconds.Value; copy.AudioGainDb = options.AudioGainDb.Value;
            copy.AudioCodec = AudioCodecCatalog.CompatibleSelection(Values.AudioCodec,
                OutputFormat.Extension(Values.Container, Values.Codec));
            var settings = target ?? new RendererSettings();
            copy.ApplyTo(settings); settings.Preset = Preset; settings.OnChange();
            return settings;
        }

        internal Dictionary<string, object> FilenameVariables(DateTime now, string id)
        {
            int.TryParse(Text["Width"], out var width); int.TryParse(Text["Height"], out var height);
            int.TryParse(Text["Fps"], out var fps); int.TryParse(Text["VideoFps"], out var videoFps);
            int.TryParse(EffectiveBitrate, out var bitrate);
            var v = Values;
            return ExportFileName.Variables(new RenderProfile(width, height, fps, videoFps, bitrate, "",
                videoCodec: EffectiveCodec, bitDepth: EffectiveBitDepth, container: v.Container, proResProfile: v.ProResProfile), v.BgaMode, now, id);
        }

        internal static bool Float(string text, out float value)
        {
            return (float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                || float.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value))
                && !float.IsNaN(value) && !float.IsInfinity(value);
        }
    }
}
