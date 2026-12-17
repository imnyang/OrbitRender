using System;

namespace OrbitRender.Core.Formats
{
    public enum AudioCodec { Auto, AAC, Opus, Flac }

    internal static class AudioCodecCatalog
    {
        internal static AudioCodec Normalize(AudioCodec codec) =>
            Enum.IsDefined(typeof(AudioCodec), codec) ? codec : AudioCodec.Auto;

        internal static AudioCodec[] Choices => new[] { AudioCodec.AAC, AudioCodec.Opus, AudioCodec.Flac };

        internal static bool IsSupported(AudioCodec codec, string extension)
        {
            extension = (extension ?? string.Empty).ToLowerInvariant();
            if (codec == AudioCodec.Auto) return true;
            if (codec == AudioCodec.AAC)
                return extension == ".mp4" || extension == ".mkv" || extension == ".mov" || extension == ".ts";
            if (codec == AudioCodec.Opus)
                return extension == ".mp4" || extension == ".mkv" || extension == ".webm";
            if (codec == AudioCodec.Flac)
                return extension == ".mkv" || extension == ".mov";
            return false;
        }

        // Auto is no longer selectable. Settings saved with it, or with a codec the
        // container cannot hold, move to the first supported choice (AAC when possible).
        internal static AudioCodec CompatibleSelection(AudioCodec codec, string extension)
        {
            codec = Normalize(codec);
            if (codec == AudioCodec.Auto)
                codec = string.Equals(extension, ".webm", StringComparison.OrdinalIgnoreCase) ? AudioCodec.Opus : AudioCodec.AAC;
            if (IsSupported(codec, extension)) return codec;
            foreach (var choice in Choices)
                if (IsSupported(choice, extension)) return choice;
            return AudioCodec.AAC;
        }

        internal static AudioCodec Resolve(AudioCodec codec, string extension)
        {
            codec = Normalize(codec);
            if (!IsSupported(codec, extension))
                throw new NotSupportedException(codec + " audio is not supported in " + extension + ".");
            return codec == AudioCodec.Auto
                ? (string.Equals(extension, ".webm", StringComparison.OrdinalIgnoreCase) ? AudioCodec.Opus : AudioCodec.AAC)
                : codec;
        }

        internal static string Encoder(AudioCodec codec) => codec == AudioCodec.Opus ? "libopus" : codec == AudioCodec.Flac ? "flac" : "aac";
        internal static string Bitrate(AudioCodec codec) => codec == AudioCodec.Opus ? "160k" : codec == AudioCodec.Flac ? "lossless" : "320k";
        internal static string EncodingArguments(AudioCodec codec) =>
            codec == AudioCodec.Flac ? " -c:a flac"
            : " -c:a " + Encoder(codec) + " -b:a " + Bitrate(codec)
            + (codec == AudioCodec.Opus ? " -ar 48000 -vbr on -application audio" : string.Empty);
        internal static string IntermediateExtension(AudioCodec codec) =>
            codec == AudioCodec.Opus ? ".opus" : codec == AudioCodec.Flac ? ".flac" : ".m4a";
    }
}
