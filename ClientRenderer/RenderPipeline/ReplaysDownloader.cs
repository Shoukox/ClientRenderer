using ClientRenderer.Abstractions;
using ClientRenderer.Logging;
using ClientRenderer.Models;
using ClientRenderer.RenderPipeline;
using ClientRenderer.Startup;
using OsuApi.BanchoV2;
using OsuApi.BanchoV2.Clients.Beatmaps.HttpIO;
using OsuApi.BanchoV2.Users.Models;
using OsuParsers.Replays;

namespace ClientRenderer.Render;

public class ReplaysDownloader : IReplaysDownloader
{
    private readonly BanchoApiV2 _osuApi;

    public ReplaysDownloader(BanchoApiV2 osuApi)
    {
        _osuApi = osuApi;
    }

    public Replay DecodeReplay(byte[] replayBytes)
    {
        return ReplayFiles.Decode(ReplayFiles.NormalizeLifeBar(replayBytes));
    }

    public async Task DownloadReplay(RenderPipelineInfo info, IServerConnection serverConnection, CancellationToken cancellationToken)
    {
        if (info.RenderJob!.RenderSettings.UseAutoPlay)
        {
            await PrepareAutoplay(info, serverConnection, cancellationToken);
            return;
        }

        try
        {
            await serverConnection.ReportRenderingProgress(info.RenderJob!.JobId, RenderProgress.DownloadingReplay, cancellationToken);
            Logger.Log($"[JobId:{info.RenderJob!.JobId}] Downloading replay...");
            // The backends read the saved file too, so they get the same copy the decoder can read: osu!lazer's
            // decimal life bar times rounded to whole milliseconds, everything else byte for byte.
            info.ReplayAsBytes = ReplayFiles.NormalizeLifeBar(
                await serverConnection.DownloadReplay(info.RenderJob!.JobId, cancellationToken));
            Replay replay = ReplayFiles.Decode(info.ReplayAsBytes);
            info.DecodedReplay = replay;
            info.RenderJob.PlayerName = replay.PlayerName;
            info.BeatmapHash = replay.BeatmapMD5Hash;
            info.ReplayPath = Path.Combine(AppStoragePaths.GetDownloadsDirectory("replays"), $"{info.BeatmapHash}{info.FileTimeNow}.osr");
            await File.WriteAllBytesAsync(info.ReplayPath, info.ReplayAsBytes, cancellationToken);
            Logger.Log($"[JobId:{info.RenderJob!.JobId}] Replay saved to: {info.ReplayPath}");
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, $"[JobId:{info.RenderJob!.JobId}] Failed to download or decode replay.");
            throw;
        }
    }

    private async Task PrepareAutoplay(RenderPipelineInfo info, IServerConnection serverConnection, CancellationToken cancellationToken)
    {
        try
        {
            await serverConnection.ReportRenderingProgress(info.RenderJob!.JobId, RenderProgress.DownloadingReplay, cancellationToken);

            int beatmapId = info.RenderJob.RenderSettings.AutoBeatmapId
                ?? throw new InvalidOperationException("Autoplay render does not contain a beatmap id.");

            Logger.Log($"[JobId:{info.RenderJob.JobId}] Resolving autoplay beatmap {beatmapId}...");
            GetBeatmapResponse? response = await _osuApi.Beatmaps.GetBeatmap(beatmapId);
            BeatmapExtended? beatmap = response?.BeatmapExtended;
            if (beatmap?.Id is null || string.IsNullOrWhiteSpace(beatmap.Checksum))
            {
                throw new RenderJobFailedException(RenderFailureReasons.BeatmapNotFound, $"Autoplay beatmap {beatmapId} was not found.");
            }

            info.BeatmapId = beatmap.Id.Value;
            info.BeatmapHash = beatmap.Checksum;
            info.ReplayPath = string.Empty;
            info.ReplayAsBytes = [];
            info.RenderJob.PlayerName = "Auto-play";
            Logger.Log($"[JobId:{info.RenderJob.JobId}] Autoplay beatmap resolved: {info.BeatmapId} ({info.BeatmapHash}).");
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, $"[JobId:{info.RenderJob!.JobId}] Failed to prepare autoplay beatmap.");
            throw;
        }
    }
}
