using ClientRenderer.Helpers;
using ClientRenderer.Logging;
using ClientRenderer.RenderPipeline.Tools;
using ClientRenderer.RenderPipeline.Backends.Danser;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.RegularExpressions;

using ExperimentalPaths = ClientRenderer.RenderPipeline.Backends.Experimental.ExperimentalRenderer;

namespace ClientRenderer.RenderPipeline.Backends.Installation;

/// <summary>Where the backends live. <see cref="Default"/> are the real paths; tests use a temporary directory.</summary>
internal sealed record BackendDirectories(
    string Danser,
    string DanserExecutableName,
    string ExperimentalRenderer,
    string ExperimentalRendererExecutableName,
    string DanserSettingsTemplate)
{
    public string DanserExecutable => Path.Combine(Danser, DanserExecutableName);
    public string ExperimentalRendererExecutable => Path.Combine(ExperimentalRenderer, ExperimentalRendererExecutableName);

    public static BackendDirectories Default
    {
        get
        {
            DanserGo.AdjustDanserGoPath(Environment.OSVersion);
            ExperimentalPaths.AdjustExperimentalRendererPath(Environment.OSVersion);
            return new BackendDirectories(
                DanserGo.DanserGoDirectoryPath, Path.GetFileName(DanserGo.DanserGoPath),
                ExperimentalPaths.ExperimentalRendererDirectoryPath,
                Path.GetFileName(ExperimentalPaths.ExperimentalRendererPath),
                Path.Combine(AppContext.BaseDirectory, "default.json"));
        }
    }
}

/// <summary>
/// Backend readiness (see <c>CONTEXT.md</c>): installs danser-go and the experimental renderer when they are missing,
/// keeps the experimental renderer on its latest release, and sets danser-go up. Both hosts call
/// <see cref="EnsureReadyAsync"/> before taking jobs and <see cref="UpdateExperimentalRendererAsync"/> when idle.
/// </summary>
public sealed class BackendReadiness : IDisposable
{
    internal const string DanserVersion = "0.11.0";
    internal const string DanserReleaseBaseUrl = "https://github.com/Wieku/danser-go/releases/download/0.11.0";

    /// <summary>Builds before the updater always installed this version and wrote no marker.</summary>
    internal const string ExperimentalRendererLegacyVersion = "0.9.4";
    internal const string ExperimentalRendererFallbackVersion = "0.9.4";
    internal const string ExperimentalRendererFallbackBaseUrl =
        "https://github.com/Shoukox/osu-replay-viewer-continued/releases/download/v0.9.4";
    internal const string ExperimentalRendererLatestReleaseUrl =
        "https://api.github.com/repos/Shoukox/osu-replay-viewer-continued/releases/latest";
    internal const string VersionMarkerFileName = ".renderer-version";

    /// <summary>danser-go's data; a reinstall keeps it.</summary>
    private static readonly string[] DanserData = ["songs", "skins", "replays", "videos", "screenshots"];
    private static readonly string[] FfmpegTools = ["ffmpeg", "ffprobe", "ffplay"];
    private static readonly Regex VersionRegex = new("^[0-9]+\\.[0-9]+\\.[0-9]+(?:[-+][0-9A-Za-z.-]+)?$", RegexOptions.Compiled);
    private static readonly TimeSpan ReleaseLookupTimeout = TimeSpan.FromSeconds(15);

    private sealed record Release(string Version, string DownloadUrl, string AssetName);

    private readonly HttpClient _httpClient;
    private readonly BackendDirectories _directories;
    private readonly Action<IEnumerable<string>> _preferDiscreteGpu;
    private readonly SemaphoreSlim _installGate = new(1, 1);

    public BackendReadiness()
        : this(new HttpClientHandler(), BackendDirectories.Default, WindowsGpuPreferenceHelper.SetHighPerformanceForExecutables)
    {
    }

    /// <param name="preferDiscreteGpu">Records the GPU preference of the given executables (Windows registry).</param>
    internal BackendReadiness(HttpMessageHandler handler, BackendDirectories directories, Action<IEnumerable<string>> preferDiscreteGpu)
    {
        _httpClient = new HttpClient(handler);
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("SosuBot.ClientRenderer");
        _directories = directories;
        _preferDiscreteGpu = preferDiscreteGpu;
    }

    /// <summary>
    /// Makes both backends ready to render. Throws when a backend is missing and cannot be installed, or danser-go
    /// cannot be set up.
    /// </summary>
    public async Task EnsureReadyAsync(int osuClientId, string osuClientSecret, CancellationToken cancellationToken)
    {
        await _installGate.WaitAsync(cancellationToken);
        try
        {
            if (!File.Exists(_directories.DanserExecutable))
                await InstallDanserAsync(cancellationToken);
            Logger.Log($"danser-go executable found at: {_directories.DanserExecutable}");

            await DanserFirstRun.EnsureSettingsAsync(DanserTool, _directories.DanserSettingsTemplate,
                TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(250), cancellationToken);
            DanserGo.AdjustOsuApiCredentials(osuClientId, osuClientSecret, _directories.Danser);
            foreach (string directory in (string[])["songs", "videos", "screenshots"])
                Directory.CreateDirectory(Path.Combine(_directories.Danser, directory));

            await UpdateExperimentalRendererCoreAsync(cancellationToken);
            if (!File.Exists(_directories.ExperimentalRendererExecutable))
                throw new InvalidOperationException($"Experimental renderer was not found at: {_directories.ExperimentalRendererExecutable}");

            _preferDiscreteGpu(GpuExecutables());
            Logger.Log("Rendering backends are ready.");
        }
        finally
        {
            _installGate.Release();
        }
    }

    /// <summary>
    /// Installs a newer experimental renderer release, if there is one. Failures keep the installed copy and are only
    /// logged.
    /// </summary>
    public async Task UpdateExperimentalRendererAsync(CancellationToken cancellationToken)
    {
        await _installGate.WaitAsync(cancellationToken);
        try
        {
            await UpdateExperimentalRendererCoreAsync(cancellationToken);
        }
        finally
        {
            _installGate.Release();
        }
    }

    public void Dispose()
    {
        _httpClient.Dispose();
        _installGate.Dispose();
    }

    private ExternalTool DanserTool => new("danser-go", _directories.DanserExecutable, _directories.Danser,
        Path.Combine(_directories.Danser, "ffmpeg"));

    private IEnumerable<string> GpuExecutables()
    {
        yield return _directories.DanserExecutable;
        yield return _directories.ExperimentalRendererExecutable;
        foreach (string directory in (string[])[_directories.Danser, _directories.ExperimentalRenderer])
        foreach (string tool in FfmpegTools)
            yield return Path.Combine(directory, "ffmpeg", tool + ".exe");
    }

    #region danser-go

    private async Task InstallDanserAsync(CancellationToken cancellationToken)
    {
        string url = $"{DanserReleaseBaseUrl}/danser-{DanserVersion}-{(OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsLinux() ? "linux" : throw new PlatformNotSupportedException("danser-go 0.11.0 only provides Windows and Linux release archives."))}.zip";
        Logger.LogWarning($"danser-go was not found at: {_directories.DanserExecutable}");
        Logger.Log($"Downloading danser-go {DanserVersion} from: {url}");

        await DownloadAndInstallAsync(url, ".zip", "danser-go", _directories.Danser, _directories.DanserExecutableName,
            DanserData, cancellationToken);
        MakeExecutable(_directories.Danser, _directories.DanserExecutableName, "danser");
        Logger.Log($"danser-go {DanserVersion} was downloaded and installed.");
    }

    #endregion

    #region Experimental renderer

    private async Task UpdateExperimentalRendererCoreAsync(CancellationToken cancellationToken)
    {
        bool installed = File.Exists(_directories.ExperimentalRendererExecutable);
        Release release;
        try
        {
            release = await GetLatestExperimentalRendererReleaseAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            if (installed)
            {
                Logger.LogWarning($"Could not check the latest experimental renderer release; keeping the installed copy. {ex.Message}");
                return;
            }

            // First run while GitHub's API is unavailable: the pinned fallback asset still downloads.
            Logger.LogWarning($"Could not query the latest experimental renderer release; trying the fallback {ExperimentalRendererFallbackVersion} asset. {ex.Message}");
            release = FallbackExperimentalRendererRelease();
        }

        string? installedVersion = ReadInstalledVersion() ?? (installed ? ExperimentalRendererLegacyVersion : null);
        if (installed && string.Equals(installedVersion, release.Version, StringComparison.OrdinalIgnoreCase))
        {
            WriteInstalledVersion(release.Version);
            Logger.Log($"Experimental renderer {release.Version} is already installed at: {_directories.ExperimentalRendererExecutable}");
            return;
        }

        if (installed)
            Logger.Log($"Updating experimental renderer from {installedVersion ?? "unknown"} to {release.Version}.");
        else
            Logger.LogWarning($"Experimental renderer was not found at: {_directories.ExperimentalRendererExecutable}");

        try
        {
            Logger.Log($"Downloading experimental renderer {release.Version} from: {release.DownloadUrl}");
            string extension = release.AssetName.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase) ? ".tar.gz" : ".zip";
            await DownloadAndInstallAsync(release.DownloadUrl, extension, "experimental renderer", _directories.ExperimentalRenderer,
                _directories.ExperimentalRendererExecutableName, [], cancellationToken);
            WriteInstalledVersion(release.Version);
            MakeExecutable(_directories.ExperimentalRenderer, _directories.ExperimentalRendererExecutableName, "osu-replay-viewer");
            Logger.Log($"Experimental renderer {release.Version} was downloaded and installed.");
        }
        catch (Exception ex) when (installed && (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested))
        {
            Logger.LogWarning($"Could not update the experimental renderer; keeping the installed copy. {ex.Message}");
        }
    }

    private async Task<Release> GetLatestExperimentalRendererReleaseAsync(CancellationToken cancellationToken)
    {
        string runtimeIdentifier = RuntimeIdentifier;
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ReleaseLookupTimeout);

        using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, ExperimentalRendererLatestReleaseUrl);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using HttpResponseMessage response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();

        await using Stream body = await response.Content.ReadAsStreamAsync(timeout.Token);
        using JsonDocument document = await JsonDocument.ParseAsync(body, cancellationToken: timeout.Token);
        JsonElement root = document.RootElement;
        string version = NormalizeVersion(root.GetProperty("tag_name").GetString() ?? string.Empty);

        foreach (JsonElement asset in root.GetProperty("assets").EnumerateArray())
        {
            string assetName = asset.GetProperty("name").GetString() ?? string.Empty;
            string downloadUrl = asset.GetProperty("browser_download_url").GetString() ?? string.Empty;
            if (IsSupportedAsset(assetName, runtimeIdentifier) && !string.IsNullOrWhiteSpace(downloadUrl))
                return new Release(version, downloadUrl, assetName);
        }

        throw new InvalidDataException($"The experimental renderer release {version} has no {runtimeIdentifier} asset.");
    }

    private static bool IsSupportedAsset(string assetName, string runtimeIdentifier)
    {
        if (assetName.Equals($"experimental-renderer.{runtimeIdentifier}.zip", StringComparison.OrdinalIgnoreCase))
            return true;

        if (!assetName.StartsWith("osu-replay-viewer-", StringComparison.OrdinalIgnoreCase))
            return false;

        return assetName.EndsWith($"-{runtimeIdentifier}.zip", StringComparison.OrdinalIgnoreCase) ||
               (runtimeIdentifier == "linux-x64" && assetName.EndsWith($"-{runtimeIdentifier}.tar.gz", StringComparison.OrdinalIgnoreCase));
    }

    internal static string RuntimeIdentifier =>
        OperatingSystem.IsWindows() ? "win-x64"
        : OperatingSystem.IsLinux() ? "linux-x64"
        : throw new PlatformNotSupportedException("The experimental renderer provides Windows x64 and Linux x64 release archives.");

    private static Release FallbackExperimentalRendererRelease()
    {
        string assetName = RuntimeIdentifier == "win-x64"
            ? $"osu-replay-viewer-v{ExperimentalRendererFallbackVersion}-win-x64.zip"
            : $"osu-replay-viewer-v{ExperimentalRendererFallbackVersion}-linux-x64.tar.gz";
        return new Release(ExperimentalRendererFallbackVersion, $"{ExperimentalRendererFallbackBaseUrl}/{assetName}", assetName);
    }

    private string? ReadInstalledVersion()
    {
        string path = Path.Combine(_directories.ExperimentalRenderer, VersionMarkerFileName);
        if (!File.Exists(path))
            return null;

        try
        {
            return NormalizeVersion(File.ReadAllText(path));
        }
        catch (Exception ex)
        {
            Logger.LogWarning($"Ignoring invalid experimental renderer version marker: {ex.Message}");
            return null;
        }
    }

    private void WriteInstalledVersion(string version)
    {
        Directory.CreateDirectory(_directories.ExperimentalRenderer);
        File.WriteAllText(Path.Combine(_directories.ExperimentalRenderer, VersionMarkerFileName), version + Environment.NewLine);
    }

    private static string NormalizeVersion(string version)
    {
        string normalized = version.Trim();
        if (normalized.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            normalized = normalized[1..];

        return VersionRegex.IsMatch(normalized)
            ? normalized
            : throw new InvalidDataException($"Invalid experimental renderer version '{version}'.");
    }

    #endregion

    #region Download and install

    private async Task DownloadAndInstallAsync(string url, string archiveExtension, string displayName, string targetDirectory,
        string executableName, IReadOnlyCollection<string> keep, CancellationToken cancellationToken)
    {
        string archivePath = Path.Combine(Path.GetTempPath(), $"{displayName.Replace(' ', '-')}-{Guid.NewGuid():N}{archiveExtension}");
        try
        {
            await DownloadAsync(url, archivePath, displayName, cancellationToken);
            StagedInstall.Install(archivePath, targetDirectory, root => StagedInstall.RootHolding(root, executableName),
                executableName, keep, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            Logger.LogError(ex, $"Failed to download or install {displayName}.");
            throw;
        }
        finally
        {
            if (File.Exists(archivePath))
                File.Delete(archivePath);
        }
    }

    private async Task DownloadAsync(string url, string destinationPath, string displayName, CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await _httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        long? totalBytes = response.Content.Headers.ContentLength;
        await using Stream download = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using FileStream output = File.Create(destinationPath);

        byte[] buffer = new byte[128 * 1024];
        long downloadedBytes = 0;
        int lastLoggedPercent = -1;
        DateTime lastLogTimeUtc = DateTime.MinValue;
        LogProgress(displayName, 0, totalBytes);

        int bytesRead;
        while ((bytesRead = await download.ReadAsync(buffer, cancellationToken)) > 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
            downloadedBytes += bytesRead;
            if (ShouldLogProgress(totalBytes, downloadedBytes, ref lastLoggedPercent, ref lastLogTimeUtc))
                LogProgress(displayName, downloadedBytes, totalBytes);
        }

        if (totalBytes is not > 0 || lastLoggedPercent < 100)
            LogProgress(displayName, downloadedBytes, totalBytes);

        if (totalBytes is > 0 && downloadedBytes != totalBytes)
            throw new IOException($"{displayName} download ended after {downloadedBytes} of {totalBytes} bytes.");
    }

    /// <summary>Every 5% when the size is known, otherwise once a second.</summary>
    private static bool ShouldLogProgress(long? totalBytes, long downloadedBytes, ref int lastLoggedPercent, ref DateTime lastLogTimeUtc)
    {
        DateTime now = DateTime.UtcNow;
        if (totalBytes is > 0)
        {
            int percent = (int)Math.Floor(downloadedBytes * 100.0 / totalBytes.Value);
            if (percent >= 100)
            {
                bool log = lastLoggedPercent < 100;
                lastLoggedPercent = 100;
                return log;
            }

            if (percent < lastLoggedPercent + 5)
                return false;

            lastLoggedPercent = percent;
            return true;
        }

        if (now - lastLogTimeUtc < TimeSpan.FromSeconds(1))
            return false;

        lastLogTimeUtc = now;
        return true;
    }

    private static void LogProgress(string displayName, long downloadedBytes, long? totalBytes) =>
        Logger.Log(totalBytes is > 0
            ? $"Downloading {displayName}: {downloadedBytes * 100.0 / totalBytes.Value:0.00}% ({Megabytes(downloadedBytes)} MB / {Megabytes(totalBytes.Value)} MB)"
            : $"Downloading {displayName}: {Megabytes(downloadedBytes)} MB");

    private static string Megabytes(long bytes) => (bytes / 1024.0 / 1024.0).ToString("0.00");

    /// <summary>Archives do not keep the executable bit everywhere; set it on the backend and its bundled ffmpeg.</summary>
    private static void MakeExecutable(string directory, params string[] executableNames)
    {
        if (!OperatingSystem.IsLinux())
            return;

        foreach (string name in executableNames)
            SetExecutable(Path.Combine(directory, name));
        foreach (string tool in FfmpegTools)
            SetExecutable(Path.Combine(directory, "ffmpeg", tool));
    }

    [SupportedOSPlatform("linux")]
    private static void SetExecutable(string path)
    {
        if (!File.Exists(path))
            return;

        File.SetUnixFileMode(path,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
            UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
            UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
    }

    #endregion
}
