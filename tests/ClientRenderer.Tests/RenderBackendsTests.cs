using ClientRenderer.Models;
using ClientRenderer.RenderPipeline.Backends;
using OsuParsers.Enums;

namespace ClientRenderer.Tests;

public class RenderBackendsTests
{
    private readonly FakeBackend _danser = new("danser");
    private readonly FakeBackend _experimental = new("experimental");
    private RenderBackends Backends => new(_danser, _experimental);

    [Fact]
    public void AStandardReplayGoesToDanser()
    {
        Assert.Same(_danser, Backends.For(new RenderSettings(), Ruleset.Standard));
    }

    [Theory]
    [InlineData(Ruleset.Taiko)]
    [InlineData(Ruleset.Fruits)]
    [InlineData(Ruleset.Mania)]
    public void OtherRulesetsGoToTheExperimentalRenderer(Ruleset ruleset)
    {
        Assert.Same(_experimental, Backends.For(new RenderSettings(), ruleset));
    }

    [Fact]
    public void AJobCanAskForTheExperimentalRenderer()
    {
        var settings = new RenderSettings { UseExperimentalRenderer = true };

        Assert.Same(_experimental, Backends.For(settings, Ruleset.Standard));
    }

    [Fact]
    public void AutoplayGoesToTheExperimentalRenderer()
    {
        var settings = new RenderSettings { UseAutoPlay = true, AutoBeatmapId = 75 };

        Assert.Same(_experimental, Backends.For(settings, replayRuleset: null));
    }

    [Fact]
    public void OnlyTheExperimentalRendererNeedsArchives()
    {
        RenderBackends backends = RenderBackends.CreateDefault();

        Assert.False(backends.For(new RenderSettings(), Ruleset.Standard).NeedsArchives);
        Assert.True(backends.For(new RenderSettings(), Ruleset.Mania).NeedsArchives);
    }

    private sealed class FakeBackend(string name) : IRenderBackend
    {
        public string Name => name;
        public bool NeedsArchives => false;

        public Task RenderAsync(RenderPipelineInfo info, IProgress<double> progress, CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }
}
