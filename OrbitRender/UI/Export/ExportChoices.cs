using System;
using System.Linq;
using OrbitRender.Core;
using OrbitRender.Core.Formats;
using OrbitRender.Render.Controller;
using OrbitRender.Render.Encoders;

namespace OrbitRender.UI.Export
{
    // Choice lists and labels shared by the export panel's controls.
    internal static class ExportChoices
    {
        internal static string AudioPreviewCaption => AudioPreview.IsLoading ? "Loading…"
            : AudioPreview.IsActive ? "Stop" : "Preview";

        internal static AudioCodec[] AudioChoices(VideoContainer container, VideoCodec codec)
        {
            var extension = OutputFormat.Extension(container, codec);
            return AudioCodecCatalog.Choices
                .Where(value => AudioCodecCatalog.IsSupported(value, extension)).ToArray();
        }

        internal static string AudioCodecLabel(AudioCodec codec) => codec == AudioCodec.Auto
            ? Localization.Get("auto")
            : codec == AudioCodec.Flac
                ? codec + " (" + Localization.Get("lossless") + ")"
                : codec + " (" + AudioCodecCatalog.Bitrate(codec) + "bps)";

        internal static EncoderAvailability.CombinedResult AvailableEncoders(VideoBitDepth depth, VideoContainer container,
            ProResProfile proResProfile = ProResProfile.HQ)
        {
            return EncoderAvailability.GetCombined(RendererController.ResolveFfmpegExecutable(Main.Settings), depth, container, proResProfile);
        }

        internal static string EncoderLabel(EncoderAvailability.Choice choice)
        {
            return choice.Encoder == VideoEncoder.Auto
                ? Localization.Get("auto") + " (" + VideoCodecCatalog.Get(choice.Codec).DisplayName + ")"
                : EncoderAvailability.Label(choice.Encoder, choice.Codec);
        }

        // Heading shown above each codec's encoders in the encoder dropdown.
        internal static string CodecGroup(VideoCodec codec) => VideoCodecCatalog.Get(codec).DisplayName;

        internal static readonly ProResProfile[] ProResProfileChoices = {
            ProResProfile.Proxy, ProResProfile.LT, ProResProfile.Standard, ProResProfile.HQ,
            ProResProfile.FourFourFourFour, ProResProfile.FourFourFourFourXQ
        };
        internal static string[] ProResProfileLabels => Array.ConvertAll(ProResProfileChoices, ProResProfiles.DisplayName);
    }
}
