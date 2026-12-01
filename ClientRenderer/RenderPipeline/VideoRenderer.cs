using ClientRenderer.Abstractions;
using ClientRenderer.Logging;
using ClientRenderer.Models;
using ClientRenderer.RenderPipeline.Backends;
using ClientRenderer.RenderPipeline.Tools;
using ClientRenderer.Startup;
using System.Globalization;
using System.Text.Json;

namespace ClientRenderer.RenderPipeline
{
    public class VideoRenderer(
        IThumbnailRenderer thumbnailRenderer,
        IReplaysDownloader replaysDownloader,
        IBeatmapsetsDownloader beatmapsetsDownloader,
        ISkinsDownloader skinsDownloader,
        RenderBackends renderBackends) : IVideoRenderer
    {
        private static readonly TimeSpan ProgressReportInterval = TimeSpan.FromSeconds(1);

        public async Task RenderVideo(RenderPipelineInfo info, IServerConnection serverConnection, CancellationToken cancellationToken)
        {
            await replaysDownloader.DownloadReplay(info, serverConnection, cancellationToken);

            info.Backend = renderBackends.For(info.RenderJob.RenderSettings, info.DecodedReplay?.Ruleset);
            Logger.Log($"[JobId:{info.RenderJob.JobId}] Render backend: {info.Backend.Name}" +
                       (info.DecodedReplay is { } replay ? $" (replay ruleset: {replay.Ruleset})." : "."));

            await beatmapsetsDownloader.DownloadBeatmapset(info, serverConnection, cancellationToken);
            await skinsDownloader.DownloadSkin(info, serverConnection, cancellationToken);

            Logger.Log($"[JobId:{info.RenderJob.JobId}] Starting rendering.");
            info.VideoPath = Path.Combine(AppStoragePaths.GetVideosDirectory(), $"{info.BeatmapHash}.mp4");
            await RenderWithProgressReportsAsync(info, serverConnection);

            Logger.Log($"[JobId:{info.RenderJob.JobId}] Rendering completed.");
            Logger.Log($"[JobId:{info.RenderJob.JobId}] Uploading video to the server...");
            await serverConnection.PostVideo(info.VideoPath, info.RenderJob.JobId, cancellationToken);

            Logger.Log($"[JobId:{info.RenderJob.JobId}] Video uploaded successfully.");
            await thumbnailRenderer.RenderThumbnail(info, serverConnection, cancellationToken);
            await SetVideoDurationInSecondsAsync(info, cancellationToken);
            try
            {
                await serverConnection.SetRenderJobMetadata(info.RenderJob, cancellationToken);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, $"[JobId:{info.RenderJob.JobId}] Failed to set render job metadata. Skipping metadata update.");
            }

            await serverConnection.FinishRendering(info.RenderJob.JobId, cancellationToken);
            Logger.Log($"[JobId:{info.RenderJob.JobId}] Rendering finished.");

            // The server closes a job as Stuck when progress stops arriving, so the last known value is
            // re-sent every interval for as long as the backend runs. A failed report does not stop the render.
            async Task RenderWithProgressReportsAsync(RenderPipelineInfo job, IServerConnection server)
            {
                LatestProgress progress = new LatestProgress();
                Task render = job.Backend.RenderAsync(job, progress, cancellationToken);

                while (!render.IsCompleted)
                {
                    await Task.WhenAny(render, Task.Delay(ProgressReportInterval, CancellationToken.None));
                    if (render.IsCompleted || progress.Value <= 0)
                        continue;

                    double value = Math.Min(1.0, progress.Value);
                    try
                    {
                        await server.ReportRenderingProgress(job.RenderJob.JobId, value, cancellationToken);
                        Logger.Log($"[JobId:{job.RenderJob.JobId}] Rendering progress: {value * 100:0.00}%");
                    }
                    catch (Exception ex)
                    {
                        Logger.LogError(ex, $"[JobId:{job.RenderJob.JobId}] Failed to report rendering progress. Continuing render.");
                    }
                }

                await render;
            }
        }

        /// <summary>Keeps only the newest value; the backend reports from its output threads.</summary>
        private sealed class LatestProgress : IProgress<double>
        {
            private double _value;
            public double Value => Volatile.Read(ref _value);
            public void Report(double value) => Volatile.Write(ref _value, value);
        }

        public async Task SetVideoDurationInSecondsAsync(RenderPipelineInfo info, CancellationToken cancellationToken, int timeoutMs = 10_000)
        {
            int jobId = info.RenderJob.JobId;
            try
            {
                int seconds = await ReadVideoDurationAsync(ExternalTools.Ffprobe, info.VideoPath,
                    TimeSpan.FromMilliseconds(timeoutMs), cancellationToken);
                Logger.Log($"[JobId:{jobId}] Video duration: {seconds} seconds.");
                info.RenderJob.VideoDuration = seconds;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                Logger.LogError($"[JobId:{jobId}] Failed to calculate video duration. Operation was canceled.");
                throw;
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, $"[JobId:{jobId}] Failed to calculate video duration. Skipping duration update.");
            }
        }

        /// <summary>Whole seconds of the video, from ffprobe. Throws when ffprobe fails, hangs past the timeout, or says nothing usable.</summary>
        internal static async Task<int> ReadVideoDurationAsync(ExternalTool ffprobe, string videoPath, TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            ToolProcess.Outcome outcome = await ToolProcess.RunAsync(ffprobe,
                ["-v", "error", "-show_entries", "format=duration", "-of", "json", videoPath],
                _ => { }, timeout, cancellationToken);

            if (outcome.ExitCode != 0)
                throw new InvalidOperationException($"ffprobe exited with code {outcome.ExitCode}. Error: {outcome.Error.Trim()}");

            using JsonDocument doc = JsonDocument.Parse(outcome.Output);
            string durationString = doc.RootElement
                .GetProperty("format")
                .GetProperty("duration")
                .GetString()
                ?? throw new InvalidOperationException("Could not read duration.");

            return (int)double.Parse(durationString, CultureInfo.InvariantCulture);
        }
    }
}
