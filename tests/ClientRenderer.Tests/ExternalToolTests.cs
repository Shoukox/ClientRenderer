using ClientRenderer.RenderPipeline;
using ClientRenderer.RenderPipeline.Backends;
using ClientRenderer.RenderPipeline.Tools;
using System.Diagnostics;

namespace ClientRenderer.Tests;

/// <summary>External tools started through <see cref="ToolProcess"/>: their environment, ffprobe, the first run of danser-go.</summary>
public sealed class ExternalToolTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("external-tool-tests-").FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, true);
        }
        catch (IOException)
        {
            // A killed child may still hold a handle for a moment.
        }
    }

    [Fact]
    public void OnLinuxTheLibraryDirectoryGoesFirstOnTheLibraryPath()
    {
        var tool = new ExternalTool("ffmpeg", "ffmpeg", _directory, LibraryDirectory: _directory);

        ProcessStartInfo startInfo = tool.CreateStartInfo([], isLinux: true);

        string libraryPath = startInfo.Environment["LD_LIBRARY_PATH"]!;
        Assert.Equal(_directory, libraryPath.Split(Path.PathSeparator)[0]);
    }

    [Fact]
    public void TheLibraryPathIsLeftAloneOffLinuxOrWithoutTheDirectory()
    {
        string? original = new ProcessStartInfo().Environment.TryGetValue("LD_LIBRARY_PATH", out string? value) ? value : null;
        var tool = new ExternalTool("ffmpeg", "ffmpeg", _directory, LibraryDirectory: _directory);
        var missing = tool with { LibraryDirectory = Path.Combine(_directory, "missing") };

        Assert.Equal(original, Get(tool.CreateStartInfo([], isLinux: false)));
        Assert.Equal(original, Get(missing.CreateStartInfo([], isLinux: true)));

        static string? Get(ProcessStartInfo startInfo) =>
            startInfo.Environment.TryGetValue("LD_LIBRARY_PATH", out string? value) ? value : null;
    }

    [Fact]
    public async Task TheVideoDurationComesFromFfprobeOutput()
    {
        ExternalTool ffprobe = Script("ffprobe",
            windows: "@echo {\"format\":{\"duration\":\"12.75\"}}",
            unix: "echo '{\"format\":{\"duration\":\"12.75\"}}'");

        int seconds = await VideoRenderer.ReadVideoDurationAsync(ffprobe, "video.mp4", TimeSpan.FromSeconds(10), CancellationToken.None);

        Assert.Equal(12, seconds);
    }

    [Fact]
    public async Task AHangingFfprobeIsStoppedByTheTimeout()
    {
        ExternalTool ffprobe = Script("ffprobe", windows: "@ping -n 30 127.0.0.1 > nul", unix: "sleep 30");
        Stopwatch stopwatch = Stopwatch.StartNew();

        await Assert.ThrowsAsync<TimeoutException>(() =>
            VideoRenderer.ReadVideoDurationAsync(ffprobe, "video.mp4", TimeSpan.FromMilliseconds(500), CancellationToken.None));

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"took {stopwatch.Elapsed}");
    }

    [Fact]
    public async Task DanserIsStoppedOnceItHasWrittenItsSettings()
    {
        ExternalTool danser = Script("danser",
            windows: "@mkdir settings & echo {} > settings\\default.json & ping -n 30 127.0.0.1 > nul",
            unix: "mkdir -p settings; echo '{}' > settings/default.json; sleep 30");
        string template = Path.Combine(_directory, "template.json");
        File.WriteAllText(template, "{\"from\":\"template\"}");
        Stopwatch stopwatch = Stopwatch.StartNew();

        await DanserFirstRun.EnsureSettingsAsync(danser, template, TimeSpan.FromSeconds(20), TimeSpan.FromMilliseconds(50), CancellationToken.None);

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"took {stopwatch.Elapsed}");
        Assert.Equal("{\"from\":\"template\"}", File.ReadAllText(Path.Combine(_directory, "settings", "default.json")));
    }

    [Fact]
    public async Task DanserThatExitsWithoutSettingsIsAnError()
    {
        ExternalTool danser = Script("danser", windows: "@exit 1", unix: "exit 1");

        await Assert.ThrowsAsync<InvalidOperationException>(() => DanserFirstRun.EnsureSettingsAsync(
            danser, Path.Combine(_directory, "none.json"), TimeSpan.FromSeconds(20), TimeSpan.FromMilliseconds(50), CancellationToken.None));
    }

    /// <summary>A script that stands in for a tool; it ignores the arguments and runs in the test directory.</summary>
    private ExternalTool Script(string name, string windows, string unix)
    {
        string path = Path.Combine(_directory, OperatingSystem.IsWindows() ? $"{name}.cmd" : $"{name}.sh");
        if (OperatingSystem.IsWindows())
        {
            File.WriteAllText(path, windows + "\r\n");
        }
        else
        {
            File.WriteAllText(path, "#!/bin/sh\n" + unix + "\n");
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return new ExternalTool(name, path, _directory);
    }
}
