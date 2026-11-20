using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OrbitRender.Core.Formats
{
    public enum VideoContainer { Auto, Mp4, Ts, Mkv, Mov }

    internal static class OutputFormat
    {
        internal const string DefaultFileName = "{level}/{date}_{time}_{id}";

        internal static string Extension(VideoContainer container, VideoCodec codec)
        {
            switch (container)
            {
                case VideoContainer.Mp4: return ".mp4";
                case VideoContainer.Ts: return ".ts";
                case VideoContainer.Mkv: return ".mkv";
                case VideoContainer.Mov: return ".mov";
                default: return VideoCodecCatalog.Get(codec).ContainerExtension;
            }
        }

        internal static string MimeType(string extension)
        {
            switch ((extension ?? string.Empty).ToLowerInvariant())
            {
                case ".ts": return "video/mp2t";
                case ".mkv": return "video/x-matroska";
                case ".mov": return "video/quicktime";
                case ".webm": return "video/webm";
                default: return "video/mp4";
            }
        }

        internal static string FileName(string format, string level, DateTime now, string id)
            => FileName(format, Variables(level, now, id));

        internal static Dictionary<string, object> Variables(string level, DateTime now, string id)
            => new Dictionary<string, object>(StringComparer.Ordinal) {
                { "level", level ?? "Level" }, { "artist", string.Empty },
                { "date", now }, { "time", now }, { "id", id ?? string.Empty }
            };

        internal static string FileName(string format, IDictionary<string, object> variables)
        {
            if (string.IsNullOrWhiteSpace(format)) format = DefaultFileName;
            // Only separators written in the template create directories. Metadata and
            // expression results remain a single path component, even after transforms.
            var expanded = FileNameTemplate.Expand(format, variables,
                value => value.Replace('/', '_').Replace('\\', '_'));
            var parts = expanded.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries)
                .Where(part => part.Trim() != "." && part.Trim() != "..").ToArray();
            if (parts.Length == 0) parts = new[] { "Render" };
            // The selected container supplies the extension, including when the user
            // includes a familiar video extension in the template.
            var extension = new[] { ".mp4", ".ts", ".mkv", ".mov", ".webm" }
                .FirstOrDefault(suffix => parts[parts.Length - 1].EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
            if (extension != null)
                parts[parts.Length - 1] = parts[parts.Length - 1].Substring(0, parts[parts.Length - 1].Length - extension.Length);
            return string.Join(Path.DirectorySeparatorChar.ToString(), parts.Select(CleanComponent));
        }

        private static string CleanComponent(string value)
        {
            value = Clean(value);
            // Keep room for temporary suffixes and the container extension.
            var length = Math.Min(160, value.Length);
            if (length < value.Length && char.IsHighSurrogate(value[length - 1])) length--;
            return value.Substring(0, length).TrimEnd(' ', '.');
        }

        private static string Clean(string value)
        {
            var invalid = Path.GetInvalidFileNameChars();
            value = new string(value.Select(c => invalid.Contains(c) || "<>:\"/\\|?*".Contains(c)
                || char.IsControl(c) ? '_' : c).ToArray()).Trim(' ', '.');
            if (string.IsNullOrEmpty(value)) return "Render";
            var stem = value.Split('.')[0].ToUpperInvariant();
            if (stem == "CON" || stem == "PRN" || stem == "AUX" || stem == "NUL"
                || (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT"))
                    && stem[3] >= '0' && stem[3] <= '9')) value = "_" + value;
            return value;
        }

        internal static string ReplayNamedDirectory(string levelName)
        {
            if (string.IsNullOrWhiteSpace(levelName) || string.Equals(levelName.Trim(), "Level", StringComparison.OrdinalIgnoreCase)
                || !levelName.Any(c => !char.IsWhiteSpace(c)
                && !char.IsControl(c) && !Path.GetInvalidFileNameChars().Contains(c) && !"<>:\"/\\|?*.".Contains(c)))
                return null;
            return CleanComponent(levelName);
        }
        /// <summary>
        /// The folder, inside the output folder, that holds a replay's videos. A folder the caller chose
        /// for this render holds the level folders directly; OrbitRender's own output folder keeps them
        /// under TUFReplay.
        /// </summary>
        internal static string ReplayFolder(string levelFolder, bool callerChoseFolder)
            => callerChoseFolder ? levelFolder : Path.Combine("TUFReplay", levelFolder);
        internal static string ReplayFileStem(DateTime now)
            => "TUFReplay_" + now.ToString("yyyy-MM-dd_HH-mm-ss", System.Globalization.CultureInfo.InvariantCulture);
        internal static string ReplayFileName(string levelPath, string levelHash, DateTime now, bool callerChoseFolder = false)
        {
            if (string.IsNullOrEmpty(levelHash))
            {
                using (var stream = File.OpenRead(levelPath))
                using (var sha256 = System.Security.Cryptography.SHA256.Create())
                    levelHash = BitConverter.ToString(sha256.ComputeHash(stream)).Replace("-", "");
            }
            if (levelHash.Length != 64 || levelHash.Any(c => !Uri.IsHexDigit(c)))
                throw new ArgumentException("Invalid level hash.", nameof(levelHash));
            return Path.Combine(ReplayFolder(levelHash.ToLowerInvariant(), callerChoseFolder), ReplayFileStem(now));
        }
        internal static string UniquePath(string directory, string name, string extension)
        {
            for (var i = 0; ; i++)
            {
                var path = Path.Combine(directory, name + (i == 0 ? "" : "_" + i) + extension);
                if (!Exists(path) && !Exists(path + ".recovery.json")
                    && !Exists(Path.ChangeExtension(path, ".partial" + extension))
                    && !Exists(Path.ChangeExtension(path, ".mux" + extension))
                    && !Exists(Path.ChangeExtension(path, ".partial.wav"))
                    && !Exists(Path.ChangeExtension(path, ".partial.m4a"))
                    && !Exists(Path.ChangeExtension(path, ".partial.opus"))
                    && !Exists(Path.ChangeExtension(path, ".partial.flac"))
                    && !Exists(Path.ChangeExtension(path, ".partial" + extension) + ".nvenc.h264")) return path;
            }
        }

        private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);
    }
}
