using ClientRenderer.Helpers;
using ClientRenderer.Logging;
using ClientRenderer.Models;
using ClientRenderer.RenderPipeline.Tools;
using ClientRenderer.RenderPipeline.Backends.Danser;
using System.Globalization;
using System.Text.RegularExpressions;

namespace ClientRenderer.RenderPipeline.Backends;

/// <summary>danser-go: osu!standard replays, reads the extracted beatmapset and skin folders.</summary>
public sealed class DanserBackend : IRenderBackend
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(1_000_000);
    private static readonly Regex ProgressRegex = new(@"Progress: (\d+)%", RegexOptions.Compiled);
    private static readonly Regex MapNameRegex = new(@"Playing: (.*)", RegexOptions.Compiled);

    public string Name => "danser-go";
    public bool NeedsArchives => false;

    public async Task RenderAsync(RenderPipelineInfo info, IProgress<double> progress, CancellationToken cancellationToken)
    {
        int jobId = info.RenderJob.JobId;
        DanserGo.AdjustConfig(info.RenderJob.RenderSettings.ToDanserConfiguration(info.HashedSkinName));

        List<string> arguments = BuildArguments(info);
        Logger.Log($"[JobId:{jobId}] danser-go args: {string.Join(' ', arguments)}");

        ExternalTool danser = ExternalTools.Danser;
        ToolProcess.Outcome outcome;
        try
        {
            if (!DanserGo.DanserExists())
                throw new FileNotFoundException($"danser-go executable was not found at: {DanserGo.DanserGoPath}");

            DanserGo.CreateDirectoriesIfNeeded();
            outcome = await ToolProcess.RunAsync(danser, arguments, line =>
            {
                if (ParseProgress(line) is { } value)
                    progress.Report(value);
            }, Timeout, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new RenderJobFailedException(RenderFailureReasons.Danser, "Failed to run danser-go.", ex);
        }

        if (outcome.ExitCode != 0 || !outcome.Output.Contains("Exiting normally."))
        {
            string logPath = ToolProcess.SaveLog("danser", danser, outcome);
            throw new RenderJobFailedException(RenderFailureReasons.Danser,
                $"danser-go failed with exit code {outcome.ExitCode}. Renderer log saved to: {logPath}");
        }

        Match mapName = MapNameRegex.Match(outcome.Output + "\n" + outcome.Error);
        if (mapName.Success)
            info.RenderJob.MapName = mapName.Groups[1].Value.Trim();

        try
        {
            MoveOutputVideo(info);
        }
        catch (Exception ex)
        {
            throw new RenderJobFailedException(RenderFailureReasons.Danser, "Failed to move the rendered danser-go video to the videos directory.", ex);
        }
    }

    internal static List<string> BuildArguments(RenderPipelineInfo info)
    {
        List<string> arguments = ["-r", info.ReplayPath, "-out", Path.GetFileNameWithoutExtension(info.VideoPath), "-preciseprogress"];
        if (info.RenderJob.RenderSettings.SkipIntro)
            arguments.Add("-skip");

        return arguments;
    }

    /// <summary>Progress in [0, 1] from a line of danser-go output, or null when the line carries none.</summary>
    internal static double? ParseProgress(string line)
    {
        Match match = ProgressRegex.Match(line);
        return match.Success ? double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) / 100 : null;
    }

    /// <summary>danser-go writes into its own videos directory; the pipeline expects the video at VideoPath.</summary>
    private static void MoveOutputVideo(RenderPipelineInfo info)
    {
        string danserOutputPath = Path.Combine(DanserGo.VideosPath, Path.GetFileName(info.VideoPath));

        if (Path.GetFullPath(danserOutputPath).Equals(Path.GetFullPath(info.VideoPath), StringComparison.OrdinalIgnoreCase))
            return;

        if (!File.Exists(danserOutputPath))
            throw new FileNotFoundException($"danser-go completed, but the rendered video was not found at: {danserOutputPath}", danserOutputPath);

        if (File.Exists(info.VideoPath))
            File.Delete(info.VideoPath);

        File.Move(danserOutputPath, info.VideoPath);
        Logger.Log($"[JobId:{info.RenderJob.JobId}] Rendered video moved to: {info.VideoPath}");
    }
}
