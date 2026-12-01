using ClientRenderer.Connection;
using ClientRenderer.Helpers;
using ClientRenderer.Startup;
using System.Net;
using System.Text;

namespace ClientRenderer.Tests;

public class SleepBlockerTests
{
    [Fact]
    public void SleepIsAllowedAgainOnlyWhenTheLastHoldEnds()
    {
        var inhibitor = new FakeInhibitor();
        var blocker = new SleepBlocker(inhibitor);

        IDisposable render = blocker.Hold("render");
        IDisposable setting = blocker.Hold("setting");
        render.Dispose();
        Assert.True(blocker.IsActive);

        setting.Dispose();
        setting.Dispose(); // a second dispose does not release someone else's hold
        Assert.False(blocker.IsActive);
        Assert.Equal((1, 1), (inhibitor.Starts, inhibitor.Stops));
    }

    [Fact]
    public void WithoutAWayToBlockSleepHoldingIsHarmless()
    {
        var blocker = new SleepBlocker(new FakeInhibitor { Works = false });

        using (blocker.Hold("render"))
            Assert.False(blocker.IsActive);

        Assert.False(new SleepBlocker(null).IsSupported);
    }

    private sealed class FakeInhibitor : ISleepInhibitor
    {
        public bool Works { get; init; } = true;
        public int Starts { get; private set; }
        public int Stops { get; private set; }

        public bool Start()
        {
            Starts++;
            return Works;
        }

        public void Stop() => Stops++;
    }
}

public sealed class DownloadsCleanupTests : IDisposable
{
    private readonly string _downloads = Directory.CreateTempSubdirectory("downloads-cleanup-tests-").FullName;

    public void Dispose() => Directory.Delete(_downloads, true);

    [Fact]
    public void EverythingIsDeletedAndTheFreedSpaceIsCounted()
    {
        Write("replays/a.osr", 100);
        Write("beatmaps/b.osz", 300);
        Write("skins/c.osk", 50);

        Assert.Equal(450, DownloadsCleanup.Size(_downloads));
        DownloadsCleanupResult result = DownloadsCleanup.Clean(_downloads);

        Assert.Equal(new DownloadsCleanupResult(450, 0), result);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_downloads));
        Assert.Equal(0, DownloadsCleanup.Size(_downloads));
    }

    [Fact]
    public void AFileInUseIsKeptAndTheRestIsDeleted()
    {
        if (!OperatingSystem.IsWindows())
            return; // only Windows refuses to delete an open file

        Write("replays/a.osr", 100);
        Write("beatmaps/b.osz", 300);
        using FileStream inUse = File.Open(Path.Combine(_downloads, "beatmaps", "b.osz"), FileMode.Open, FileAccess.Read, FileShare.None);

        DownloadsCleanupResult result = DownloadsCleanup.Clean(_downloads);

        Assert.Equal(new DownloadsCleanupResult(100, 1), result);
        Assert.False(Directory.Exists(Path.Combine(_downloads, "replays")));
        Assert.True(File.Exists(Path.Combine(_downloads, "beatmaps", "b.osz")));
    }

    [Fact]
    public void AMissingFolderHasNothingToClean()
    {
        string missing = Path.Combine(_downloads, "missing");

        Assert.Equal(0, DownloadsCleanup.Size(missing));
        Assert.Equal(new DownloadsCleanupResult(0, 0), DownloadsCleanup.Clean(missing));
    }

    private void Write(string relativePath, int bytes)
    {
        string path = Path.Combine(_downloads, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[bytes]);
    }
}

public class OnlineRenderersTests
{
    [Fact]
    public async Task TheServerListIsReadAndRenderingOnesComeFirst()
    {
        const string json = """
            [
              { "rendererId": 1, "lastSeen": "2026-12-01T10:00:00", "rendererName": "idle-pc", "usedGPU": "RTX 3060", "isRendering": false, "currentJobId": -1, "performancePoints": 900 },
              { "rendererId": 2, "lastSeen": "2026-12-01T10:00:01", "rendererName": "busy-pc", "usedGPU": "RX 7800", "isRendering": true, "currentJobId": 42, "performancePoints": 500 }
            ]
            """;
        var handler = new JsonHandler(json);

        var renderers = await OnlineRenderers.GetAsync(handler, "https://render.test/", CancellationToken.None);

        Assert.Equal("https://render.test/render/get-online-renderers", handler.RequestedUrl);
        Assert.Equal(["busy-pc", "idle-pc"], renderers.Select(r => r.RendererName));
        Assert.Equal(("RX 7800", 42), (renderers[0].UsedGpu, renderers[0].CurrentJobId));
    }

    [Theory]
    [InlineData("https://sosubot.shoukko.de", "sosubot.shoukko.de")]
    [InlineData("http://localhost:5000/", "localhost:5000")]
    [InlineData("not a url", "not a url")]
    public void TheServerIsShownByItsHost(string url, string expected)
    {
        Assert.Equal(expected, OnlineRenderers.ServerName(url));
    }

    private sealed class JsonHandler(string json) : HttpMessageHandler
    {
        public string? RequestedUrl { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestedUrl = request.RequestUri!.ToString();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        }
    }
}
