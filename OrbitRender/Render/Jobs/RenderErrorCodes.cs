namespace OrbitRender.Render.Jobs
{
    // Codes for hosted replay requests; the remaining codes live in RenderJobService.cs.
    internal static partial class RenderErrorCodes
    {
        internal const string LevelPathMissing = "render_level_path_missing";
        internal const string LevelPathInvalid = "render_level_path_invalid";
        internal const string OptionsInvalid = "render_options_invalid";
        internal const string RequestInvalid = "render_request_invalid";
        internal const string HostInvalid = "render_host_invalid";
        internal const string LevelFingerprintInvalid = "level_fingerprint_invalid";
        internal const string StartTileInvalid = "render_start_tile_invalid";
        internal const string MediaFileInvalid = "render_media_file_invalid";
        internal const string MediaFileMissing = "render_media_file_missing";
        internal const string MediaFileUnreadable = "render_media_file_unreadable";
    }
}
