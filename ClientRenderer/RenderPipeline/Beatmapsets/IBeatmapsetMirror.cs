using ClientRenderer.Helpers;
using ClientRenderer.Models;

namespace ClientRenderer.RenderPipeline.Beatmapsets;

/// <summary>One site that serves beatmapsets. <see cref="BeatmapsetMirrors"/> decides which one to use.</summary>
public interface IBeatmapsetMirror
{
    string Name { get; }

    /// <summary>
    /// The id of the beatmapset that contains the beatmap, or null when the mirror answers that it does not know
    /// the hash. Throws when it cannot answer (network error, or it cannot search by hash at all).
    /// </summary>
    Task<int?> FindBeatmapsetIdAsync(string beatmapHash);

    /// <summary>
    /// Starts the download and returns once the response headers arrive. The caller reads the body.
    /// </summary>
    /// <param name="includeVideo">
    /// When false, mirrors that support it leave out the background video, which is often most of the archive.
    /// </param>
    Task<BeatmapsetDownload> OpenAsync(int beatmapsetId, bool includeVideo);
}

internal static class MirrorHttp
{
    /// <summary>Sends the request and hands over the response body. Disposing the download closes the response.</summary>
    public static async Task<BeatmapsetDownload> OpenDownloadAsync(HttpClient httpClient, HttpRequestMessage request)
    {
        BrowserHelper.SimulateBrowser(request);
        HttpResponseMessage response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        try
        {
            response.EnsureSuccessStatusCode();
            Stream content = await response.Content.ReadAsStreamAsync();
            return new BeatmapsetDownload(content, response.Content.Headers.ContentLength);
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    /// <summary>The response body, or null for 404.</summary>
    public static async Task<string?> GetStringOrNullAsync(HttpClient httpClient, string url)
    {
        using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, url);
        BrowserHelper.SimulateBrowser(request);
        using HttpResponseMessage response = await httpClient.SendAsync(request);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return null;

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync();
    }
}
