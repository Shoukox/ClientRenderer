using ClientRenderer.Models;
using OsuParsers.Enums;

namespace ClientRenderer.RenderPipeline.Backends;

/// <summary>The installed backends and the rule that picks one for a job.</summary>
public sealed class RenderBackends(IRenderBackend danser, IRenderBackend experimental)
{
    public static RenderBackends CreateDefault() => new(new DanserBackend(), new ExperimentalRendererBackend());

    /// <summary>
    /// danser-go renders only osu!standard replays. Everything else goes to the experimental renderer:
    /// a job that asks for it, autoplay, and replays of other rulesets.
    /// </summary>
    /// <param name="replayRuleset">The decoded replay's ruleset; null for autoplay, which has no replay.</param>
    public IRenderBackend For(RenderSettings settings, Ruleset? replayRuleset)
    {
        bool needsExperimental = settings.UseExperimentalRenderer ||
                                 settings.UseAutoPlay ||
                                 replayRuleset is { } ruleset && ruleset != Ruleset.Standard;

        return needsExperimental ? experimental : danser;
    }
}
