using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using OrbitRender.Core.Formats;

namespace OrbitRender.Render.Encoders
{
    // Probe on a worker: FFmpeg's build flags alone do not establish that a
    // hardware encoder can actually open on this machine and driver.
    internal static class EncoderAvailability
    {
        internal sealed class Result
        {
            internal readonly VideoCodec Codec;
            internal volatile bool Complete;
            internal VideoEncoder[] Encoders = new VideoEncoder[0];
            internal Result(VideoCodec codec) { Codec = codec; }
        }

        internal sealed class Choice
        {
            internal readonly VideoCodec Codec;
            internal readonly VideoEncoder Encoder;
            internal Choice(VideoCodec codec, VideoEncoder encoder) { Codec = codec; Encoder = encoder; }
        }

        internal sealed class CombinedResult
        {
            private readonly Result[] results;
            internal CombinedResult(Result[] results) { this.results = results; }
            internal bool Complete => results.All(r => r.Complete);
            internal Choice[] Choices => results.SelectMany(r => !r.Complete || r.Encoders.Length == 0
                ? new Choice[0] : new[] { new Choice(r.Codec, VideoEncoder.Auto) }
                    .Concat(r.Encoders.Select(e => new Choice(r.Codec, e)))).ToArray();
        }

        internal static CombinedResult GetCombined(string executable, VideoBitDepth depth, VideoContainer container,
            ProResProfile proResProfile = ProResProfile.HQ)
        {
            return new CombinedResult(new[] { VideoCodec.H264, VideoCodec.H265, VideoCodec.VP9, VideoCodec.AV1, VideoCodec.ProRes, VideoCodec.FFV1 }
                .Select(codec => Get(executable, codec, depth, container, proResProfile)).ToArray());
        }

        internal static int SelectionIndex(Choice[] choices, VideoCodec codec, VideoEncoder encoder)
        {
            var index = Array.FindIndex(choices, c => c.Codec == codec && c.Encoder == encoder);
            if (index < 0) index = Array.FindIndex(choices, c => c.Codec == codec && c.Encoder == VideoEncoder.Auto);
            return index < 0 ? 0 : index;
        }

        private static readonly Dictionary<string, Result> Cache = new Dictionary<string, Result>();
        private static readonly SemaphoreSlim ProbeSlot = new SemaphoreSlim(2, 2);
        internal static void Refresh() { lock (Cache) Cache.Clear(); }
        internal static Result Get(string executable, VideoCodec codec, VideoBitDepth depth, VideoContainer container,
            ProResProfile proResProfile = ProResProfile.HQ)
        {
            var extension = OutputFormat.Extension(container, codec);
            proResProfile = ProResProfiles.Normalize(proResProfile);
            var key = executable + "|" + codec + "|"
                + (codec == VideoCodec.ProRes ? proResProfile.ToString() : depth.ToString()) + "|" + extension;
            lock (Cache)
            {
                if (Cache.TryGetValue(key, out var cached)) return cached;
                var result = new Result(codec);
                Cache.Add(key, result);
                ThreadPool.QueueUserWorkItem(state => {
                    ProbeSlot.Wait();
                    try
                    {
                    var available = new List<VideoEncoder>();
                    var definition = VideoCodecCatalog.Get(codec);
                    var backends = codec == VideoCodec.ProRes
                        ? new[] { VideoEncoder.AppleVideoToolbox, VideoEncoder.Software }
                        : new[] { VideoEncoder.NvidiaNvenc, VideoEncoder.IntelQsv,
                            VideoEncoder.AmdAmf, VideoEncoder.Vaapi, VideoEncoder.Vulkan,
                            VideoEncoder.AppleVideoToolbox, VideoEncoder.Software };
                    foreach (var backend in backends)
                    {
                        var encoder = definition.ResolveEncoder(backend, false, false, false, false, depth);
                        if (backend != VideoEncoder.Software && !VideoCodecCatalog.IsHardwareEncoder(encoder)) continue;
                        try
                        {
                            for (; encoder != null; encoder = VideoCodecCatalog.AlternateSoftwareEncoder(encoder))
                            {
                                if (!FFmpegEncoder.TryValidateVideo(executable, 2, "ultrafast", encoder,
                                    VideoCodecCatalog.PixelFormat(codec, depth, proResProfile, encoder), extension, false,
                                    out _, proResProfile)) continue;
                                available.Add(backend);
                                break;
                            }
                        }
                        catch { /* A failed probe must never advertise an encoder. */ }
                    }
                    result.Encoders = available.ToArray();
                    result.Complete = true;
                    }
                    finally { ProbeSlot.Release(); }
                });
                return result;
            }
        }

        internal static string Label(VideoEncoder backend, VideoCodec codec)
        {
            var definition = VideoCodecCatalog.Get(codec);
            var name = backend == VideoEncoder.Auto ? "Auto" : backend == VideoEncoder.NvidiaNvenc ? "NVIDIA NVENC"
                : backend == VideoEncoder.IntelQsv ? "Intel QuickSync"
                : backend == VideoEncoder.AmdAmf ? "AMD AMF"
                : backend == VideoEncoder.Vaapi ? "VAAPI"
                : backend == VideoEncoder.Vulkan ? "Vulkan (GPU)"
                : backend == VideoEncoder.AppleVideoToolbox ? "Apple VideoToolbox"
                : "Software (fallback)";
            return name + " (" + definition.DisplayName + ")";
        }
    }
}
