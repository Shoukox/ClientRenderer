using ClientRenderer.Models;
using ClientRenderer.RenderPipeline.Backends;
using ClientRenderer.RenderPipeline.Backends.Experimental;

namespace ClientRenderer.Tests;

public class BackendArgumentsTests
{
    private static RenderPipelineInfo Job(RenderSettings settings) => new()
    {
        RenderJob = new RenderJob { JobId = 1, RenderSettings = settings },
        ReplayPath = Path.Combine("replays", "abc.osr"),
        VideoPath = Path.Combine("videos", "abc.mp4"),
        BeatmapsetOszPath = Path.Combine("beatmaps", "abc.osz"),
        SkinOskPath = Path.Combine("skins", "0123456789abcdef"),
    };

    [Fact]
    public void DanserRendersTheReplayUnderTheVideoName()
    {
        List<string> arguments = DanserBackend.BuildArguments(Job(new RenderSettings { SkipIntro = false }));

        Assert.Equal(["-r", Path.Combine("replays", "abc.osr"), "-out", "abc", "-preciseprogress"], arguments);
    }

    [Fact]
    public void DanserSkipsTheIntroWhenAsked()
    {
        List<string> arguments = DanserBackend.BuildArguments(Job(new RenderSettings { SkipIntro = true }));

        Assert.Equal("-skip", arguments[^1]);
    }

    [Fact]
    public void TheExperimentalRendererPlaysTheReplayFile()
    {
        List<string> arguments = ExperimentalRendererBackend.BuildArguments(Job(new RenderSettings { ShowPP = false }));

        Assert.Equal(
        [
            "--yes", "-ex", "-pr", "-R",
            "--view", "file", Path.Combine("replays", "abc.osr"),
            "-osz", Path.Combine("beatmaps", "abc.osz"),
            "--config", ExperimentalRenderer.ConfigPath,
            "-O", Path.Combine("videos", "abc.mp4"),
        ], arguments);
    }

    [Fact]
    public void AutoplayViewsTheBeatmapWithAutoKeptAmongTheMods()
    {
        RenderPipelineInfo job = Job(new RenderSettings
        {
            UseAutoPlay = true,
            AutoBeatmapId = 75,
            AutoMods = ["hd", " DT ", "at", "HD", ""],
            ShowPP = false,
        });
        job.BeatmapId = 75;

        List<string> arguments = ExperimentalRendererBackend.BuildArguments(job);

        Assert.Equal(["--view", "auto", "75"], arguments.Skip(4).Take(3));
        Assert.Equal(["acronyms:AT", "acronyms:HD", "acronyms:DT"], ValuesOf(arguments, "--mod-override"));
    }

    [Fact]
    public void AutoplayWithoutModsAddsNoOverride()
    {
        RenderPipelineInfo job = Job(new RenderSettings { UseAutoPlay = true, AutoBeatmapId = 75 });
        job.BeatmapId = 75;

        Assert.DoesNotContain("--mod-override", ExperimentalRendererBackend.BuildArguments(job));
    }

    [Fact]
    public void AutoplayWithoutABeatmapIdIsRejected()
    {
        RenderPipelineInfo job = Job(new RenderSettings { UseAutoPlay = true });

        Assert.Throws<InvalidOperationException>(() => ExperimentalRendererBackend.BuildArguments(job));
    }

    [Fact]
    public void AReplayIgnoresAutoplayMods()
    {
        RenderPipelineInfo job = Job(new RenderSettings { AutoMods = ["HD"] });

        Assert.DoesNotContain("--mod-override", ExperimentalRendererBackend.BuildArguments(job));
    }

    [Fact]
    public void ACustomSkinIsImportedFromItsArchive()
    {
        List<string> arguments = ExperimentalRendererBackend.BuildArguments(Job(new RenderSettings { SkinName = "cool.osk" }));

        Assert.Equal(["import", Path.Combine("skins", "0123456789abcdef")], ValuesOf(arguments, "--skin", count: 2));
    }

    [Fact]
    public void TheDefaultSkinIsNotImported()
    {
        Assert.DoesNotContain("--skin", ExperimentalRendererBackend.BuildArguments(Job(new RenderSettings())));
    }

    [Fact]
    public void ThePpCounterIsAnExperiment()
    {
        List<string> arguments = ExperimentalRendererBackend.BuildArguments(Job(new RenderSettings { ShowPP = true }));

        Assert.Equal(["pp-counter"], ValuesOf(arguments, "-exp"));
    }

    /// <summary>The values that follow each occurrence of <paramref name="flag"/>.</summary>
    private static List<string> ValuesOf(List<string> arguments, string flag, int count = 1)
    {
        List<string> values = [];
        for (int i = 0; i < arguments.Count; i++)
        {
            if (arguments[i] == flag)
                values.AddRange(arguments.Skip(i + 1).Take(count));
        }

        return values;
    }
}
