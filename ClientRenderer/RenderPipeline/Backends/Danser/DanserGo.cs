using Newtonsoft.Json;

using ClientRenderer.Startup;

namespace ClientRenderer.RenderPipeline.Backends.Danser;

public static class DanserGo
{
    public static string DanserGoPath = Path.Combine(AppStoragePaths.GetBackendsDirectory(), "danser", "danser-cli");
    public readonly static string DanserGoDirectoryPath = Path.GetDirectoryName(DanserGoPath)!;
    public readonly static string VideosPath = Path.Combine(DanserGoDirectoryPath, "videos");
    public readonly static string ScreenshotsPath = Path.Combine(DanserGoDirectoryPath, "screenshots");
    public readonly static string SongsPath = Path.Combine(DanserGoDirectoryPath, "songs");


    /// <summary>
    /// Edits some values in danser config file
    /// </summary>
    /// <param name="encoder">Use h264_nvenc for nvidia and libx264 for other</param>
    public static void AdjustConfig(DanserConfiguration configuration) =>
        AdjustConfig(configuration, Path.Combine(DanserGoDirectoryPath, "settings", "default.json"));

    internal static void AdjustConfig(DanserConfiguration configuration, string configPath)
    {
        var json = JsonConvert.DeserializeObject<dynamic>(File.ReadAllText(configPath))!;

        json["General"]["OsuSongsDir"] = SongsPath;
        json["General"]["OsuSkinsDir"] = Path.Combine(DanserGoDirectoryPath, "skins");
        json["General"]["OsuReplaysDir"] = Path.Combine(DanserGoDirectoryPath, "replays");

        json["Audio"]["GeneralVolume"] = configuration.GeneralVolume;
        json["Audio"]["MusicVolume"] = configuration.MusicVolume;
        json["Audio"]["SampleVolume"] = configuration.SampleVolume;
        json["Audio"]["IgnoreBeatmapSamples"] = !configuration.BeatmapHitsounds;

        json["Recording"]["Encoder"] = configuration.Encoder;
        json["Recording"]["AudioCodec"] = "aac";
        json["Recording"]["FrameWidth"] = configuration.VideoWidth;
        json["Recording"]["FrameHeight"] = configuration.VideoHeight;
        json["Recording"]["FPS"] = 60;
        json["Recording"]["OutputDir"] = "videos";
        // Constant quality: a lower number is a better and bigger video. danser-go ignores Bitrate in these modes.
        json["Recording"]["libx264"]["RateControl"] = "crf";
        json["Recording"]["libx264"]["CRF"] = 23;
        json["Recording"]["libx264"]["Profile"] = "high";
        json["Recording"]["libx264"]["Preset"] = "veryfast";
        json["Recording"]["h264_nvenc"]["RateControl"] = "cq";
        json["Recording"]["h264_nvenc"]["CQ"] = 25;
        json["Recording"]["h264_nvenc"]["Profile"] = "high";
        json["Recording"]["h264_nvenc"]["Preset"] = "p4";
        json["Recording"]["av1_nvenc"]["RateControl"] = "cq";
        json["Recording"]["av1_nvenc"]["CQ"] = 32;
        json["Recording"]["av1_nvenc"]["Preset"] = "p4";

        json["Recording"]["MotionBlur"]["Enabled"] = configuration.MotionBlur;

        json["Skin"]["CurrentSkin"] = configuration.SkinName;
        json["Skin"]["FallbackSkin"] = "default";
        // danser-go applies UseBeatmapColors only together with UseColorsFromSkin, which is off in its own defaults.
        json["Skin"]["UseColorsFromSkin"] = true;
        json["Skin"]["UseBeatmapColors"] = configuration.BeatmapColors;
        json["Skin"]["Cursor"]["Scale"] = configuration.CursorSize;

        json["Objects"]["Sliders"]["Snaking"]["In"] = false;
        json["Objects"]["Sliders"]["Snaking"]["Out"] = false;

        json["Gameplay"]["IgnoreFailsInReplays"] = configuration.IgnoreFailsInReplays;
        json["Gameplay"]["HitErrorMeter"]["Show"] = configuration.HitErrorMeter;
        json["Gameplay"]["AimErrorMeter"]["Show"] = configuration.AimErrorMeter;
        json["Gameplay"]["HpBar"]["Show"] = configuration.HPBar;
        json["Gameplay"]["PPCounter"]["Show"] = configuration.ShowPP;
        json["Gameplay"]["PPCounter"]["ShowInResults"] = false; // for fetching the result screen 
        json["Gameplay"]["HitCounter"]["Show"] = configuration.HitCounter;
        json["Gameplay"]["KeyOverlay"]["Show"] = configuration.KeyOverlay;
        json["Gameplay"]["Mods"]["Show"] = configuration.Mods;
        json["Gameplay"]["ComboCounter"]["Show"] = configuration.Combo;
        json["Gameplay"]["ScoreBoard"]["Show"] = configuration.Leaderboard;
        json["Gameplay"]["ScoreBoard"]["ModsOnly"] = false;
        json["Gameplay"]["StrainGraph"]["Show"] = configuration.StrainGraph;
        json["Gameplay"]["StrainGraph"]["Outline"]["Show"] = true;

        json["Playfield"]["Background"]["LoadStoryboards"] = configuration.Storyboard;
        json["Playfield"]["Background"]["LoadVideos"] = configuration.Video;
        json["Playfield"]["Background"]["Dim"]["Intro"] = 0;
        json["Playfield"]["Background"]["Dim"]["Normal"] = configuration.BackgroundDim;
        json["Playfield"]["Background"]["Dim"]["Breaks"] = configuration.BackgroundDim * 0.8;
        json["Playfield"]["SeizureWarning"]["Enabled"] = false;

        File.WriteAllText(configPath, JsonConvert.SerializeObject(json, Formatting.Indented));
    }

    public static void AdjustOsuApiCredentials(int clientId, string clientSecret) =>
        AdjustOsuApiCredentials(clientId, clientSecret, DanserGoDirectoryPath);

    /// <param name="danserDirectory">The danser-go installation; its <c>settings/</c> must exist.</param>
    public static void AdjustOsuApiCredentials(int clientId, string clientSecret, string danserDirectory)
    {
        string configPath = Path.Combine(danserDirectory, "settings", "credentials.json");

        if (!File.Exists(configPath))
        {
            File.WriteAllText(configPath,
                JsonConvert.SerializeObject(new DanserCredentials() { ClientId = clientId.ToString(), ClientSecret = clientSecret },
                Formatting.Indented,
                new JsonSerializerSettings() { DateFormatString = "yyyy-MM-dd'T'HH:mm:ss'Z'" }));
        }

        var json = JsonConvert.DeserializeObject<dynamic>(File.ReadAllText(configPath))!;
        json["ClientId"] = $"{clientId}";
        json["ClientSecret"] = clientSecret;
        json["AccessToken"] = string.Empty;
        json["RefreshToken"] = string.Empty;

        File.WriteAllText(configPath, JsonConvert.SerializeObject(json, Formatting.Indented));
    }

    public static void AdjustDanserGoPath(OperatingSystem operatingSystem)
    {
        if (operatingSystem.Platform == PlatformID.Win32NT)
        {
            if (!DanserGoPath.EndsWith(".exe"))
            {
                DanserGoPath += ".exe";
            }
        }
    }

    public static bool DanserExists() => File.Exists(DanserGoPath);

    public static void CreateDirectoriesIfNeeded()
    {
        if (!Directory.Exists(VideosPath))
        {
            Directory.CreateDirectory(VideosPath);
        }

        if (!Directory.Exists(SongsPath))
        {
            Directory.CreateDirectory(SongsPath);
        }

        if (!Directory.Exists(ScreenshotsPath))
        {
            Directory.CreateDirectory(ScreenshotsPath);
        }
    }

    public static bool BeatmapDirectoryExists(string beatmapHashWithOszExtension) => Directory.Exists(Path.Combine(SongsPath, beatmapHashWithOszExtension));
}
