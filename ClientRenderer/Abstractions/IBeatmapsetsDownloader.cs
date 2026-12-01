using ClientRenderer.Models;

namespace ClientRenderer.Abstractions;

public interface IBeatmapsetsDownloader
{
    /// <summary>Throws <see cref="RenderPipeline.RenderJobFailedException"/> (or any exception) when the job cannot go on.</summary>
    Task DownloadBeatmapset(RenderPipelineInfo info, IServerConnection serverConnection, CancellationToken cancellationToken);
}
