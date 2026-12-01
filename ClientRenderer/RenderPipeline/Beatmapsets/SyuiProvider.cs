using ClientRenderer.Models;
using Newtonsoft.Json.Linq;

namespace ClientRenderer.RenderPipeline.Beatmapsets
{
    public sealed class SyuiProvider(HttpClient httpClient) : IBeatmapsetMirror
    {
        private const string BaseUrl = "https://syui.eternityglow.de/";

        public string Name => "Syui";

        public async Task<int?> FindBeatmapsetIdAsync(string beatmapHash)
        {
            string? body = await MirrorHttp.GetStringOrNullAsync(httpClient, BaseUrl + $"api/md5/{beatmapHash}");
            return body is null ? null : (int?)JObject.Parse(body)["ParentSetID"];
        }

        public async Task<BeatmapsetDownload> OpenAsync(int beatmapsetId, bool includeVideo)
        {
            using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, BaseUrl + $"d/{beatmapsetId}");
            return await MirrorHttp.OpenDownloadAsync(httpClient, request);
        }
    }
}
