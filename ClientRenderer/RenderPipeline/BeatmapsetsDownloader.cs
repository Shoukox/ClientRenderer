using ClientRenderer.Abstractions;
using ClientRenderer.Logging;
using ClientRenderer.Models;
using ClientRenderer.RenderPipeline.Beatmapsets;
using ClientRenderer.Startup;
using ClientRenderer.RenderPipeline.Backends.Danser;
using OsuApi.BanchoV2;
using System.IO.Compression;

namespace ClientRenderer.Render;

/// <summary>
/// Pipeline stage: makes the job's beatmap available locally, downloading its set when needed, and prepares the
/// <c>.osz</c> archive when the backend reads archives.
/// </summary>
public class BeatmapsetsDownloader(LocalBeatmapLibrary library, BeatmapsetMirrors mirrors) : IBeatmapsetsDownloader
{
    public BeatmapsetsDownloader(BanchoApiV2 osuApi, string osuSessionCookie)
        : this(new LocalBeatmapLibrary(DanserGo.SongsPath), BeatmapsetMirrors.CreateDefault(osuApi, osuSessionCookie))
    {
    }

    public async Task DownloadBeatmapset(RenderPipelineInfo info, IServerConnection serverConnection, CancellationToken cancellationToken)
    {
        int jobId = info.RenderJob.JobId;
        string beatmapHash = info.BeatmapHash;
        await serverConnection.ReportRenderingProgress(jobId, RenderProgress.DownloadingBeatmap, cancellationToken);

        info.BeatmapsetDirectoryPath = library.DirectoryOf(beatmapHash);
        info.BeatmapsetOszPath = Path.Combine(AppStoragePaths.GetDownloadsDirectory("beatmaps"), $"{beatmapHash}.osz");

        if (library.Contains(beatmapHash))
        {
            Logger.Log($"[JobId:{jobId}] Beatmap exists locally.");
            if (info.Backend.NeedsArchives)
            {
                if (File.Exists(info.BeatmapsetOszPath))
                    File.Delete(info.BeatmapsetOszPath);

                ZipFile.CreateFromDirectory(info.BeatmapsetDirectoryPath, info.BeatmapsetOszPath);
                Logger.Log($"[JobId:{jobId}] Beatmapset archive created for {info.Backend.Name}: {info.BeatmapsetOszPath}");
            }

            NameTheMap(info, beatmapHash);
            return;
        }

        Logger.Log($"[JobId:{jobId}] Beatmap was not found locally. Downloading its beatmapset...");
        using MemoryStream archive = await mirrors.DownloadAsync(beatmapHash, info.RenderJob.RenderSettings.Video,
            keepAlive: () => serverConnection.ReportRenderingProgress(jobId, RenderProgress.DownloadingBeatmap, cancellationToken));

        library.Install(beatmapHash, archive);
        Logger.Log($"[JobId:{jobId}] Beatmapset extracted to: {info.BeatmapsetDirectoryPath}");

        if (info.Backend.NeedsArchives)
        {
            archive.Position = 0;
            await using FileStream file = new FileStream(info.BeatmapsetOszPath, FileMode.Create, FileAccess.Write);
            await archive.CopyToAsync(file);
            Logger.Log($"[JobId:{jobId}] Beatmapset archive saved for {info.Backend.Name}: {info.BeatmapsetOszPath}");
        }

        NameTheMap(info, beatmapHash);
    }

    /// <summary>
    /// Only danser-go prints the map's name, so without this every render by the experimental renderer (other modes,
    /// autoplay, and anyone who chose it) reached the site as "Unknown".
    /// </summary>
    private void NameTheMap(RenderPipelineInfo info, string beatmapHash)
    {
        try
        {
            if (library.NameOf(beatmapHash) is { } name)
                info.RenderJob.MapName = name;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The name is a nicety: the render goes on without it.
            Logger.LogError(ex, $"[JobId:{info.RenderJob.JobId}] Could not read the beatmap's name.");
        }
    }
}
