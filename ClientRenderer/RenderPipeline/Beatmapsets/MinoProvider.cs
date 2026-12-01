using ClientRenderer.Models;
using Newtonsoft.Json.Linq;

namespace ClientRenderer.RenderPipeline.Beatmapsets
{
    public sealed class MinoProvider(HttpClient httpClient) : IBeatmapsetMirror
    {
        private const string BaseUrl = "https://catboy.best/";

        public string Name => "Mino";

        public async Task<int?> FindBeatmapsetIdAsync(string beatmapHash)
        {
            string? body = await MirrorHttp.GetStringOrNullAsync(httpClient, BaseUrl + $"api/v2/md5/{beatmapHash}");
            return body is null ? null : (int?)JObject.Parse(body)["beatmapset_id"];
        }

        public async Task<BeatmapsetDownload> OpenAsync(int beatmapsetId, bool includeVideo)
        {
            using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, BaseUrl + $"d/{beatmapsetId}{(includeVideo ? "" : "n")}");
            return await MirrorHttp.OpenDownloadAsync(httpClient, request);
        }
    }
}
