using ClientRenderer.Helpers;
using ClientRenderer.Logging;
using ClientRenderer.Models;
using ClientRenderer.RenderPipeline.Tools;
using ClientRenderer.RenderPipeline.Backends.Experimental;
using System.Globalization;
using System.Text.RegularExpressions;

namespace ClientRenderer.RenderPipeline.Backends;

/// <summary>
/// osu-replay-viewer-continued: every ruleset and autoplay. Reads the beatmapset and the skin as archives.
/// </summary>
public sealed class ExperimentalRendererBackend : IRenderBackend
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(1_000_000);
    private static readonly Regex ProgressRegex = new(@"Progress: (\d+(?:\.\d+)?)%", RegexOptions.Compiled);

    public string Name => "experimental renderer";
    public bool NeedsArchives => true;

    public async Task RenderAsync(RenderPipelineInfo info, IProgress<double> progress, CancellationToken cancellationToken)
    {
        int jobId = info.RenderJob.JobId;
        ExperimentalRenderer.AdjustConfig(info.RenderJob.RenderSettings.ToExperimentalRendererConfiguration());

        List<string> arguments = BuildArguments(info);
        Logger.Log($"[JobId:{jobId}] Experimental renderer args: {string.Join(' ', arguments)}");

        ExternalTool renderer = ExternalTools.ExperimentalRenderer;
        ToolProcess.Outcome outcome;
        try
        {
            if (!ExperimentalRenderer.ExperimentalRendererExists())
                throw new FileNotFoundException($"Experimental renderer executable was not found at: {ExperimentalRenderer.ExperimentalRendererPath}");

            outcome = await ToolProcess.RunAsync(renderer, arguments,
                line =>
                {
                    if (ParseProgress(line) is { } value)
                        progress.Report(value);
                }, Timeout, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new RenderJobFailedException(RenderFailureReasons.ExperimentalRendererFailedToRun, "Failed to run the experimental renderer.", ex);
        }

        if (outcome.ExitCode != 0 || !outcome.Output.Contains("Render finished in "))
        {
            string logPath = ToolProcess.SaveLog("experimental-renderer", renderer, outcome);
            throw new RenderJobFailedException(RenderFailureReasons.ExperimentalRendererFailed,
                $"Experimental renderer failed with exit code {outcome.ExitCode}. Renderer log saved to: {logPath}");
        }
    }

    internal static List<string> BuildArguments(RenderPipelineInfo info)
    {
        RenderSettings settings = info.RenderJob.RenderSettings;
        List<string> arguments =
        [
            "--yes",
            "-ex",
            "-pr",
            "-R",
            "--view",
            settings.UseAutoPlay ? "auto" : "file",
            settings.UseAutoPlay
                ? (info.BeatmapId ?? throw new InvalidOperationException("Autoplay beatmap id is missing.")).ToString(CultureInfo.InvariantCulture)
                : info.ReplayPath,
            "-osz",
            info.BeatmapsetOszPath,
            "--config",
            ExperimentalRenderer.ConfigPath,
            "-O",
            info.VideoPath
        ];

        string[] autoMods = settings.UseAutoPlay ? settings.AutoMods ?? [] : [];
        if (autoMods.Length > 0)
        {
            // The renderer replaces the default autoplay mod when an
            // override is supplied, so keep Auto (AT) explicitly.
            arguments.Add("--mod-override");
            arguments.Add("acronyms:AT");

            foreach (string mod in autoMods
                         .Where(m => !string.IsNullOrWhiteSpace(m))
                         .Select(m => m.Trim().ToUpperInvariant())
                         .Where(m => m != "AT")
                         .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                arguments.Add("--mod-override");
                arguments.Add($"acronyms:{mod}");
            }
        }

        if (settings.SkinName != "default")
        {
            arguments.Add("--skin");
            arguments.Add("import");
            arguments.Add(info.SkinOskPath);
        }

        if (settings.ShowPP)
        {
            arguments.Add("-exp");
            arguments.Add("pp-counter");
        }

        return arguments;
    }

    /// <summary>Progress in [0, 1] from a line of renderer output, or null when the line carries none.</summary>
    internal static double? ParseProgress(string line)
    {
        Match match = ProgressRegex.Match(line);
        return match.Success ? double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) / 100 : null;
    }
}
