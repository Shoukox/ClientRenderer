using ClientRenderer.Models;

namespace ClientRenderer.RenderPipeline.Beatmapsets
{
    /// <summary>Downloads by beatmapset id only; the id comes from another mirror's search.</summary>
    public sealed class SayobotProvider(HttpClient httpClient) : IBeatmapsetMirror
    {
        private const string BaseUrlDownload = "https://dl.sayobot.cn/";

        public string Name => "Sayobot";

        public Task<int?> FindBeatmapsetIdAsync(string beatmapHash)
            => throw new NotSupportedException("Sayobot cannot search by beatmap hash.");

        public async Task<BeatmapsetDownload> OpenAsync(int beatmapsetId, bool includeVideo)
        {
            using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get,
                BaseUrlDownload + $"beatmaps/download/{(includeVideo ? "full" : "novideo")}/{beatmapsetId}");
            return await MirrorHttp.OpenDownloadAsync(httpClient, request);
        }
    }
}
