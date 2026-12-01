using ClientRenderer.RenderPipeline.Backends.Danser;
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
