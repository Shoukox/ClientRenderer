using ClientRenderer.Helpers;
using ClientRenderer.Models;
using ClientRenderer.RenderPipeline.Backends.Danser;
using ClientRenderer.RenderPipeline.Backends.Experimental;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ClientRenderer.Tests;

public sealed class DanserConfigTests : IDisposable
{
    private readonly string _configPath = Path.Combine(Path.GetTempPath(), $"danser-config-test-{Guid.NewGuid():N}.json");

    public void Dispose() => File.Delete(_configPath);

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void TheVideoAndStoryboardSettingsReachTheirOwnKeys(bool video, bool storyboard)
    {
        File.WriteAllText(_configPath, DefaultConfigShape().ToString());

        DanserGo.AdjustConfig(new DanserConfiguration { Video = video, Storyboard = storyboard }, _configPath);

        JToken background = JObject.Parse(File.ReadAllText(_configPath))["Playfield"]!["Background"]!;
        Assert.Equal(video, background["LoadVideos"]!.Value<bool>());
        Assert.Equal(storyboard, background["LoadStoryboards"]!.Value<bool>());
    }

    [Theory]
    [InlineData("libx264", "crf", "CRF", 23)]
    [InlineData("h264_nvenc", "cq", "CQ", 25)]
    [InlineData("av1_nvenc", "cq", "CQ", 32)]
    public void EveryEncoderGetsConstantQualityUnderTheKeyDanserReads(string encoder, string rateControl, string key, int quality)
    {
        File.WriteAllText(_configPath, DefaultConfigShape().ToString());

        DanserGo.AdjustConfig(new DanserConfiguration(), _configPath);

        JToken settings = JObject.Parse(File.ReadAllText(_configPath))["Recording"]![encoder]!;
        Assert.Equal(rateControl, settings["RateControl"]!.Value<string>());
        Assert.Equal(quality, settings[key]!.Value<int>());
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void BeatmapColorsAndHitsoundsReachTheirOwnKeys(bool colors, bool hitsounds)
    {
        File.WriteAllText(_configPath, DefaultConfigShape().ToString());

        DanserGo.AdjustConfig(new RenderSettings { BeatmapColors = colors, BeatmapHitsounds = hitsounds }.ToDanserConfiguration("skin"), _configPath);

        JObject config = JObject.Parse(File.ReadAllText(_configPath));
        Assert.True(config["Skin"]!["UseColorsFromSkin"]!.Value<bool>());
        Assert.Equal(colors, config["Skin"]!["UseBeatmapColors"]!.Value<bool>());
        Assert.Equal(!hitsounds, config["Audio"]!["IgnoreBeatmapSamples"]!.Value<bool>());
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void BeatmapColorsAndHitsoundsReachTheExperimentalRenderer(bool colors, bool hitsounds)
    {
        ExperimentalRendererConfiguration configuration =
            new RenderSettings { BeatmapColors = colors, BeatmapHitsounds = hitsounds }.ToExperimentalRendererConfiguration();

        JToken game = JObject.Parse(JsonConvert.SerializeObject(configuration))["game_settings"]!;
        Assert.Equal(colors, game["use_beatmap_colors"]!.Value<bool>());
        Assert.Equal(hitsounds, game["use_beatmap_hitsounds"]!.Value<bool>());
    }

    /// <summary>The objects of danser-go's <c>default.json</c> that AdjustConfig writes into.</summary>
    private static JObject DefaultConfigShape() => JObject.Parse("""
        {
          "General": {}, "Audio": {},
          "Recording": { "libx264": {}, "h264_nvenc": {}, "av1_nvenc": {}, "MotionBlur": {} },
          "Skin": { "Cursor": {} },
          "Objects": { "Sliders": { "Snaking": {} } },
          "Gameplay": {
            "HitErrorMeter": {}, "AimErrorMeter": {}, "HpBar": {}, "PPCounter": {}, "HitCounter": {}, "KeyOverlay": {},
            "Mods": {}, "ComboCounter": {}, "ScoreBoard": {}, "StrainGraph": { "Outline": {} }
          },
          "Playfield": { "Background": { "Dim": {} }, "SeizureWarning": {} }
        }
        """);
}
