using ClientRenderer.Abstractions;
using ClientRenderer.Logging;
using ClientRenderer.Models;
using ClientRenderer.RenderPipeline.Tools;
using ClientRenderer.RenderPipeline.Backends.Danser;

namespace ClientRenderer.RenderPipeline
{
    /// <summary>Takes the last frame of the video with ffmpeg and uploads it. A failed thumbnail does not fail the job.</summary>
    public class ThumbnailRenderer : IThumbnailRenderer
    {
        public async Task<bool> RenderThumbnail(RenderPipelineInfo info, IServerConnection serverConnection, CancellationToken cancellationToken, int timeoutMs = 10_000)
        {
            int jobId = info.RenderJob.JobId;
            ExternalTool ffmpeg = ExternalTools.Ffmpeg;
            Logger.Log($"[JobId:{jobId}] Generating a thumbnail with '{ffmpeg.ExecutablePath}'...");
            string thumbnailPath = Path.Combine(DanserGo.ScreenshotsPath, $"{info.BeatmapHash}.jpg");

            try
            {
                ToolProcess.Outcome outcome = await ToolProcess.RunAsync(ffmpeg,
                    ["-y", "-sseof", "-1", "-i", info.VideoPath, "-frames:v", "1", "-vf", "scale='min(1280,iw)':-2", "-q:v", "15", thumbnailPath],
                    _ => { }, TimeSpan.FromMilliseconds(timeoutMs), cancellationToken);

                if (outcome.ExitCode != 0)
                {
                    Logger.LogError($"[JobId:{jobId}] Failed to render thumbnail. ffmpeg exit code: {outcome.ExitCode}. Error: {outcome.Error.Trim()}");
                    return false;
                }

                Logger.Log($"[JobId:{jobId}] Thumbnail rendered successfully.");
                Logger.Log($"[JobId:{jobId}] Uploading thumbnail...");
                await serverConnection.UploadThumbnail(thumbnailPath, jobId, cancellationToken);
                Logger.Log($"[JobId:{jobId}] Thumbnail uploaded successfully.");
                return true;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                Logger.LogError($"[JobId:{jobId}] Failed to render or upload thumbnail. Operation was canceled.");
                throw;
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, $"[JobId:{jobId}] Failed to render or upload thumbnail. Skipping thumbnail.");
                return false;
            }
        }
    }
}
