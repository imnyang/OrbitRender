using JobsRenderApi = OrbitRender.Render.Jobs.RenderApi;

namespace OrbitRender
{
    /// <summary>
    /// Compatibility facade for mods that find <c>OrbitRender.RenderApi</c> by reflection,
    /// as published by OrbitRender 2.x. The implementation lives in
    /// <see cref="OrbitRender.Render.Jobs.RenderApi"/>.
    /// </summary>
    public static class RenderApi
    {
        public const int ApiVersion = JobsRenderApi.ApiVersion;

        public const int OutputDirectoryOptionVersion = JobsRenderApi.OutputDirectoryOptionVersion;

        public const int OverlayVideoVersion = JobsRenderApi.OverlayVideoVersion;

        public const int BitrateKbpsVersion = JobsRenderApi.BitrateKbpsVersion;

        public static bool IsAvailable => JobsRenderApi.IsAvailable;

        public static string Version => JobsRenderApi.Version;

        public static bool IsBusy => JobsRenderApi.IsBusy;

        public static string StartHostedReplay(string requestJson, object host) =>
            JobsRenderApi.StartHostedReplay(requestJson, host);

        public static string ReadStatus(string jobId) => JobsRenderApi.ReadStatus(jobId);

        public static string Cancel(string jobId) => JobsRenderApi.Cancel(jobId);
    }
}
