using Velopack.Locators;

namespace ClientRenderer.Startup;

/// <summary>
/// Every path the app reads or writes. Nothing else builds a path from <see cref="AppContext.BaseDirectory"/>, the
/// user's data folder, the temp folder or the working directory; a backend only builds paths inside its own folder.
/// <para>
/// A Debug build keeps everything in its build folder (<see cref="AppContext.BaseDirectory"/>), so a local build
/// never shares settings, logs, videos, downloads or backends with the installed app.
/// </para>
/// </summary>
public static class AppStoragePaths
{
    private const string ApplicationName = "ClientRenderer";
    private const string SettingsDirectoryName = "settings";

    private static readonly Lazy<string> DataRoot = new(ResolveDataRoot);

    /// <summary>
    /// The root of everything the app keeps (settings, logs, videos, downloads, backends). Linux: the user's data
    /// folder, the AppImage is read-only. Windows: the Velopack installation root, not <c>current/</c>, which every
    /// update replaces. Debug: the build folder.
    /// </summary>
    public static string GetDataDirectory() => DataRoot.Value;

    /// <summary>Where the GUI keeps <c>settings.json</c>: the user's data folder on every OS, the build folder in Debug.</summary>
    public static string GetGuiSettingsDirectory()
    {
#if DEBUG
        return GetDataDirectory();
#else
        return GetUserDataDirectory();
#endif
    }

    /// <summary>Holds <c>cookie.txt</c>, <c>osu-api.json</c> and <c>renderer-settings.json</c>.</summary>
    public static string GetSettingsDirectory() => InDataDirectory(SettingsDirectoryName);

    public static string GetCookieFilePath() => Path.Combine(GetSettingsDirectory(), "cookie.txt");

    public static string GetOsuApiConfigFilePath() => Path.Combine(GetSettingsDirectory(), "osu-api.json");

    public static string GetRendererSettingsFilePath() => Path.Combine(GetSettingsDirectory(), "renderer-settings.json");

    /// <summary>Where builds before the data folder kept their settings; <c>ConfigurationLoader</c> copies them over once.</summary>
    public static string GetLegacySettingsDirectory() => Path.Combine(AppContext.BaseDirectory, SettingsDirectoryName);

    public static string GetLogsDirectory() => InDataDirectory("logs");

    /// <summary>The CLI writes an unhandled exception here in case the logger could not.</summary>
    public static string GetCrashReportFilePath() => Path.Combine(GetLogsDirectory(), "error.txt");

    public static string GetVideosDirectory()
    {
        string directoryPath = InDataDirectory("videos");
        Directory.CreateDirectory(directoryPath);
        return directoryPath;
    }

    /// <summary>Replays, <c>.osz</c> and <c>.osk</c> kept for the backends; everything in it can be downloaded again.</summary>
    public static string GetDownloadsRootDirectory() => InDataDirectory("downloads");

    public static string GetDownloadsDirectory(string subdirectoryName)
    {
        string directoryPath = Path.Combine(GetDownloadsRootDirectory(), subdirectoryName);
        Directory.CreateDirectory(directoryPath);
        return directoryPath;
    }

    /// <summary>danser-go and its data (songs, skins, replays, videos, screenshots).</summary>
    public static string GetDanserDirectory() => InDataDirectory("danser");

    public static string GetExperimentalRendererDirectory() => InDataDirectory("experimental-renderer");

    /// <summary>The danser-go settings template shipped next to the binaries.</summary>
    public static string GetDanserSettingsTemplatePath() => Path.Combine(AppContext.BaseDirectory, "default.json");

    /// <summary>A new file in the system temp folder, for a download that is deleted right after use.</summary>
    public static string GetTemporaryFilePath(string name, string extension) =>
        Path.Combine(Path.GetTempPath(), $"{name}-{Guid.NewGuid():N}{extension}");

    private static string InDataDirectory(string directoryName) => Path.Combine(GetDataDirectory(), directoryName);

    private static string ResolveDataRoot()
    {
#if DEBUG
        return AppContext.BaseDirectory;
#else
        if (!OperatingSystem.IsWindows())
            return GetUserDataDirectory();

        if (VelopackLocator.IsCurrentSet && !VelopackLocator.Current.IsPortable &&
            VelopackLocator.Current.RootAppDir is { } rootAppDirectory)
        {
            return rootAppDirectory;
        }

        return AppContext.BaseDirectory;
#endif
    }

    private static string GetUserDataDirectory()
    {
        if (!OperatingSystem.IsWindows())
        {
            string? xdgDataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            if (!string.IsNullOrWhiteSpace(xdgDataHome))
                return Path.Combine(xdgDataHome, ApplicationName);
        }

        string localApplicationData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localApplicationData))
            return Path.Combine(localApplicationData, ApplicationName);

        string? homeDirectory = Environment.GetEnvironmentVariable("HOME");
        if (!string.IsNullOrWhiteSpace(homeDirectory))
            return OperatingSystem.IsWindows()
                ? Path.Combine(homeDirectory, "AppData", "Local", ApplicationName)
                : Path.Combine(homeDirectory, ".local", "share", ApplicationName);

        return Path.Combine(Path.GetTempPath(), ApplicationName);
    }
}
