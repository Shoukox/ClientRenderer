using ClientRenderer.RenderPipeline.Backends.Installation;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;

namespace ClientRenderer.Tests;

/// <summary>
/// Backend readiness against a fake GitHub, installing into a temporary directory. The backends are scripts that stand
/// in for the real executables; the fake danser-go writes its settings like the real one does on its first start.
/// </summary>
public sealed class BackendReadinessTests : IDisposable
{
    private const string LatestVersion = "1.2.3";
    private static readonly string Script = OperatingSystem.IsWindows() ? ".cmd" : ".sh";
    private static readonly string LatestAssetUrl = $"https://downloads.test/osu-replay-viewer-v{LatestVersion}-{BackendReadiness.RuntimeIdentifier}.zip";
    private static readonly string DanserUrl =
        $"{BackendReadiness.DanserReleaseBaseUrl}/danser-{BackendReadiness.DanserVersion}-{(OperatingSystem.IsWindows() ? "win" : "linux")}.zip";

    private readonly string _root = Directory.CreateTempSubdirectory("backend-readiness-tests-").FullName;
    private readonly FakeGitHub _gitHub = new();
    private readonly List<string> _gpuPreferences = [];
    private readonly BackendDirectories _directories;

    public BackendReadinessTests()
    {
        _directories = new BackendDirectories(
            Path.Combine(_root, "danser"), "danser-cli" + Script,
            Path.Combine(_root, "experimental-renderer"), "osu-replay-viewer" + Script,
            Path.Combine(_root, "default.json"));

        _gitHub.Serve(BackendReadiness.ExperimentalRendererLatestReleaseUrl, () => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new
            {
                tag_name = "v" + LatestVersion,
                assets = new[] { new { name = Path.GetFileName(LatestAssetUrl), browser_download_url = LatestAssetUrl } }
            })
        });
        _gitHub.Serve(LatestAssetUrl, () => Archive(("osu-replay-viewer" + Script, "new renderer")));
        _gitHub.Serve(DanserUrl, () => Archive(("danser-cli" + Script, FakeDanser()), ("ffmpeg/ffmpeg", "")));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, true);
        }
        catch (IOException)
        {
            // A killed fake danser may still hold its directory for a moment.
        }
    }

    [Fact]
    public async Task AFreshMachineGetsBothBackendsSetUp()
    {
        await EnsureReady();

        Assert.True(File.Exists(_directories.DanserExecutable));
        Assert.True(File.Exists(Path.Combine(_directories.Danser, "settings", "default.json")));
        Assert.Contains("\"ClientId\": \"42\"", File.ReadAllText(Path.Combine(_directories.Danser, "settings", "credentials.json")));
        Assert.Equal("new renderer", ReadExecutable(_directories.ExperimentalRendererExecutable));
        Assert.Equal(LatestVersion, InstalledVersion());
        Assert.Contains(_directories.DanserExecutable, _gpuPreferences);
        Assert.Contains(_directories.ExperimentalRendererExecutable, _gpuPreferences);
        Assert.Contains(Path.Combine(_directories.ExperimentalRenderer, "ffmpeg", "ffplay.exe"), _gpuPreferences);
    }

    [Fact]
    public async Task ReinstallingDanserKeepsItsBeatmapsAndSkins()
    {
        WriteFile(Path.Combine(_directories.Danser, "songs", "set", "map.osu"), "beatmap");
        WriteFile(Path.Combine(_directories.Danser, "skins", "skin", "skin.ini"), "skin");
        InstallExperimentalRenderer(LatestVersion);

        await EnsureReady();

        Assert.True(File.Exists(_directories.DanserExecutable));
        Assert.Equal("beatmap", File.ReadAllText(Path.Combine(_directories.Danser, "songs", "set", "map.osu")));
        Assert.Equal("skin", File.ReadAllText(Path.Combine(_directories.Danser, "skins", "skin", "skin.ini")));
    }

    [Fact]
    public async Task AFailedDanserDownloadLeavesTheDirectoryAsItWas()
    {
        WriteFile(Path.Combine(_directories.Danser, "songs", "set", "map.osu"), "beatmap");
        InstallExperimentalRenderer(LatestVersion);
        _gitHub.Serve(DanserUrl, () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) });

        await Assert.ThrowsAnyAsync<Exception>(EnsureReady);

        Assert.Equal("beatmap", File.ReadAllText(Path.Combine(_directories.Danser, "songs", "set", "map.osu")));
        Assert.Equal(["danser", "experimental-renderer"], Directory.GetDirectories(_root).Select(Path.GetFileName).Order());
    }

    [Fact]
    public async Task ANewerReleaseReplacesTheInstalledRenderer()
    {
        InstallExperimentalRenderer("1.0.0");

        await Updater().UpdateExperimentalRendererAsync(CancellationToken.None);

        Assert.Equal("new renderer", ReadExecutable(_directories.ExperimentalRendererExecutable));
        Assert.Equal(LatestVersion, InstalledVersion());
        Assert.Equal(["experimental-renderer"], Directory.GetDirectories(_root).Select(Path.GetFileName));
    }

    [Theory]
    [InlineData("corrupt")]
    [InlineData("no executable")]
    public async Task ABrokenReleaseKeepsTheInstalledRenderer(string broken)
    {
        InstallExperimentalRenderer("1.0.0");
        _gitHub.Serve(LatestAssetUrl, () => broken == "corrupt"
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) }
            : Archive(("readme.txt", "nothing to run")));

        await Updater().UpdateExperimentalRendererAsync(CancellationToken.None);

        Assert.Equal("old renderer", ReadExecutable(_directories.ExperimentalRendererExecutable));
        Assert.Equal("1.0.0", InstalledVersion());
        Assert.Equal(["experimental-renderer"], Directory.GetDirectories(_root).Select(Path.GetFileName));
    }

    [Fact]
    public async Task WithoutGitHubTheInstalledRendererStays()
    {
        InstallExperimentalRenderer("1.0.0");
        _gitHub.Serve(BackendReadiness.ExperimentalRendererLatestReleaseUrl, () => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));

        await Updater().UpdateExperimentalRendererAsync(CancellationToken.None);

        Assert.Equal("old renderer", ReadExecutable(_directories.ExperimentalRendererExecutable));
        Assert.Equal(0, _gitHub.CountOf(LatestAssetUrl));
    }

    private BackendReadiness Updater() => new(_gitHub, _directories, _gpuPreferences.AddRange);

    private async Task EnsureReady()
    {
        using BackendReadiness readiness = Updater();
        await readiness.EnsureReadyAsync(42, "secret", CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
    }

    private void InstallExperimentalRenderer(string version)
    {
        WriteFile(_directories.ExperimentalRendererExecutable, "old renderer");
        WriteFile(Path.Combine(_directories.ExperimentalRenderer, BackendReadiness.VersionMarkerFileName), version);
    }

    private string InstalledVersion() =>
        File.ReadAllText(Path.Combine(_directories.ExperimentalRenderer, BackendReadiness.VersionMarkerFileName)).Trim();

    private static string ReadExecutable(string path) => File.ReadAllText(path).Trim();

    private static void WriteFile(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    /// <summary>Writes its settings on start and keeps running, like danser-go before it is stopped.</summary>
    private static string FakeDanser() => OperatingSystem.IsWindows()
        ? "@mkdir settings 2>nul & echo {} > settings\\default.json & ping -n 30 127.0.0.1 > nul\r\n"
        : "#!/bin/sh\nmkdir -p settings; echo '{}' > settings/default.json; sleep 30\n";

    private static HttpResponseMessage Archive(params (string Name, string Content)[] entries)
    {
        using MemoryStream stream = new MemoryStream();
        using (ZipArchive zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string name, string content) in entries)
            {
                using Stream entry = zip.CreateEntry(name).Open();
                entry.Write(Encoding.UTF8.GetBytes(content));
            }
        }

        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(stream.ToArray()) };
    }

    private sealed class FakeGitHub : HttpMessageHandler
    {
        private readonly Dictionary<string, Func<HttpResponseMessage>> _routes = new();
        private readonly List<string> _requested = [];

        public void Serve(string url, Func<HttpResponseMessage> answer) => _routes[url] = answer;

        public int CountOf(string url)
        {
            lock (_requested)
                return _requested.Count(u => u == url);
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string url = request.RequestUri!.ToString();
            lock (_requested)
                _requested.Add(url);

            return Task.FromResult(_routes.TryGetValue(url, out var answer) ? answer() : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
