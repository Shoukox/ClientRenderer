using ClientRenderer.Models;

namespace ClientRenderer.Abstractions;

public interface ISkinsDownloader
{
    /// <summary>Throws <see cref="RenderPipeline.RenderJobFailedException"/> (or any exception) when the job cannot go on.</summary>
    Task DownloadSkin(RenderPipelineInfo info, IServerConnection serverConnection, CancellationToken cancellationToken);
}
