using ClientRenderer.Models;
using OsuApi.BanchoV2;

namespace ClientRenderer.RenderPipeline.Beatmapsets
{
    /// <summary>osu! itself: searches through the API, downloads with the account's session cookie.</summary>
    public sealed class OsuProvider(BanchoApiV2 osuApi, string osuSessionCookie, HttpClient httpClient) : IBeatmapsetMirror
    {
        private const string BaseUrl = "https://osu.ppy.sh/";

        public string Name => "osu!";

        public async Task<int?> FindBeatmapsetIdAsync(string beatmapHash)
        {
            var response = await osuApi.Beatmaps.LookupBeatmap(new() { Checksum = beatmapHash });
            return response?.BeatmapExtended?.BeatmapsetId;
        }

        public async Task<BeatmapsetDownload> OpenAsync(int beatmapsetId, bool includeVideo)
        {
            using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get,
                BaseUrl + $"beatmapsets/{beatmapsetId}/download{(includeVideo ? "" : "?noVideo=1")}");
            request.Headers.Add("Cookie", $"osu_session={osuSessionCookie}");
            request.Headers.Referrer = new Uri(BaseUrl + $"beatmapsets/{beatmapsetId}");
            return await MirrorHttp.OpenDownloadAsync(httpClient, request);
        }
    }
}
