using ClientRenderer.RenderPipeline.Backends;
using ClientRenderer.RenderPipeline.Tools;

namespace ClientRenderer.Tests;

public class BackendOutputTests
{
    [Theory]
    [InlineData("Progress: 45%", 0.45)]
    [InlineData("12:00:01 Progress: 100%", 1.0)]
    public void DanserReportsWholePercents(string line, double expected)
    {
        Assert.Equal(expected, DanserBackend.ParseProgress(line)!.Value, precision: 6);
    }

    [Theory]
    [InlineData("Progress: 45%", 0.45)]
    [InlineData("Progress: 45.25%", 0.4525)]
    [InlineData("[render] Progress: 7.5% (fps 120)", 0.075)]
    public void TheExperimentalRendererReportsFractionalPercents(string line, double expected)
    {
        Assert.Equal(expected, ExperimentalRendererBackend.ParseProgress(line)!.Value, precision: 6);
    }

    [Theory]
    [InlineData("Playing: Artist - Title [Insane]")]
    [InlineData("Progress: unknown")]
    [InlineData("")]
    public void OtherLinesCarryNoProgress(string line)
    {
        Assert.Null(DanserBackend.ParseProgress(line));
        Assert.Null(ExperimentalRendererBackend.ParseProgress(line));
    }

    [Fact]
    public async Task TheProcessOutputIsCapturedAndEveryLineIsSeen()
    {
        List<string> lines = [];
        var (tool, arguments) = Shell(
            windows: "echo Progress: 45%& echo oops 1>&2& exit 3",
            unix: "echo 'Progress: 45%'; echo oops 1>&2; exit 3");

        ToolProcess.Outcome outcome = await ToolProcess.RunAsync(
            tool, arguments, line => { lock (lines) lines.Add(line.Trim()); }, TimeSpan.FromSeconds(30), CancellationToken.None);

        Assert.Equal(3, outcome.ExitCode);
        Assert.Contains("Progress: 45%", outcome.Output);
        Assert.Contains("oops", outcome.Error);
        Assert.Contains("Progress: 45%", lines);
        Assert.Contains("oops", lines);
    }

    [Fact]
    public async Task AProcessThatRunsTooLongIsKilled()
    {
        var (tool, arguments) = Shell(windows: "ping -n 30 127.0.0.1 > nul", unix: "sleep 30");

        await Assert.ThrowsAsync<TimeoutException>(() => ToolProcess.RunAsync(
            tool, arguments, _ => { }, TimeSpan.FromMilliseconds(300), CancellationToken.None));
    }

    [Fact]
    public async Task CancellationKillsTheProcess()
    {
        var (tool, arguments) = Shell(windows: "ping -n 30 127.0.0.1 > nul", unix: "sleep 30");
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ToolProcess.RunAsync(
            tool, arguments, _ => { }, TimeSpan.FromSeconds(30), cts.Token));
    }

    private static (ExternalTool Tool, string[] Arguments) Shell(string windows, string unix) => OperatingSystem.IsWindows()
        ? (new ExternalTool("test", "cmd.exe", Path.GetTempPath()), ["/c", windows])
        : (new ExternalTool("test", "/bin/sh", Path.GetTempPath()), ["-c", unix]);
}
