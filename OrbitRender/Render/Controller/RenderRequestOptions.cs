using OrbitRender.Core.Formats;
using OrbitRender.Core.Settings;
using OrbitRender.Render.Hosting;

namespace OrbitRender.Render.Controller
{
    // Per-render values selected from the editor's Export Video dialog.
    // Nullable fields deliberately fall back to the normal UMM settings.
    public sealed class RenderRequestOptions
    {
        internal RenderRequestOptions Snapshot() => (RenderRequestOptions)MemberwiseClone();
        // The TUFReplay host adapter for a hosted replay job; null for a normal render.
        internal HostedReplayDriver HostedReplay;
        public string OutputDirectory;
        public string FirePlanetColor, IcePlanetColor;
        public RendererPreset? Preset;
        public int? Width;
        public int? Height;
        public int? RandomSeed;
        public int? TargetFps;
        public int? VideoFps;
        public int? BitrateMbps;
        public float? EndDelaySeconds;
        public bool? CaptureAudio;
        public float? AudioGainDb;
        public AudioCodec? AudioCodec;
        public bool? ShowRenderPreview;
        public bool? ShowCompletionScreen;
        public bool? NoPreview;
        public FrameBufferPolicy? BufferPolicy;
        public bool? BgaMode;
        public bool? ShowPlanetRings;
        public bool? ShowSongTitle;
        public bool? ShowCountdown;
        public bool? ShowResultText;
        public bool? ShowHitJudgments;
        public bool? ShowModOverlay;
        public bool? ShowAllGameplayHud;
        public EncoderSpeed? Encoding;
        public VideoEncoder? Encoder;
        public VideoContainer? Container;
        public string FileNameFormat;
        public VideoCodec? VideoCodec;
        public VideoBitDepth? BitDepth;
        public ProResProfile? ProResProfile;
        public bool? OpenOutputFolder;
        public int? SelectionStartTile;
        public int? SelectionEndTile;
    }
}
