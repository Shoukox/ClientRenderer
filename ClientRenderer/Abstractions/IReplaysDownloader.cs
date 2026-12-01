using ClientRenderer.Models;

namespace ClientRenderer.Abstractions;

public interface IReplaysDownloader
{
    /// <summary>Throws <see cref="RenderPipeline.RenderJobFailedException"/> (or any exception) when the job cannot go on.</summary>
    Task DownloadReplay(RenderPipelineInfo info, IServerConnection serverConnection, CancellationToken cancellationToken);
}
