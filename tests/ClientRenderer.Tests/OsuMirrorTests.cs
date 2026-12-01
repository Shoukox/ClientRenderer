using ClientRenderer.RenderPipeline.Beatmapsets;
using System.Net;

namespace ClientRenderer.Tests;

public class OsuMirrorTests
{
    [Fact]
    public async Task TheOsuDownloadKeepsItsOwnReferer()
    {
        var handler = new RecordingHandler();
        var mirror = new OsuProvider(osuApi: null!, osuSessionCookie: "session", new HttpClient(handler));

        await using var download = await mirror.OpenAsync(7, includeVideo: false);

        HttpRequestMessage request = Assert.Single(handler.Requests);
        Assert.Equal(new Uri("https://osu.ppy.sh/beatmapsets/7"), request.Headers.Referrer);
        Assert.Equal("https://osu.ppy.sh/beatmapsets/7/download?noVideo=1", request.RequestUri!.ToString());
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) });
        }
    }
}
