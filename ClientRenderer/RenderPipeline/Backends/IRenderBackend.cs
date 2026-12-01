using ClientRenderer.Models;

namespace ClientRenderer.RenderPipeline.Backends;

/// <summary>
/// A program that turns a prepared job into a video: danser-go or the experimental renderer.
/// Pick one with <see cref="RenderBackends.For"/>.
/// </summary>
public interface IRenderBackend
{
    /// <summary>Short name for logs.</summary>
    string Name { get; }

    /// <summary>
    /// True when the backend reads the beatmapset and the skin as archives
    /// (<see cref="RenderPipelineInfo.BeatmapsetOszPath"/>, <see cref="RenderPipelineInfo.SkinOskPath"/>),
    /// not only from the extracted folders. The download stages prepare them when this is set.
    /// </summary>
    bool NeedsArchives { get; }

    /// <summary>
    /// Writes the backend's config, runs it and leaves the video at <see cref="RenderPipelineInfo.VideoPath"/>.
    /// Reports progress in (0, 1]. On failure saves the backend output to the logs directory and throws
    /// <see cref="RenderJobFailedException"/>; on cancellation kills the process and throws
    /// <see cref="OperationCanceledException"/>. May fill <see cref="RenderJob.MapName"/>.
    /// </summary>
    Task RenderAsync(RenderPipelineInfo info, IProgress<double> progress, CancellationToken cancellationToken);
}
