using ClientRenderer.Models;

namespace ClientRenderer.Abstractions;

public interface IVideoRenderer
{
    /// <summary>
    /// Renders and uploads the job and tells the server it is finished. Throws when the job fails; the caller
    /// reports the failure (see <see cref="RenderPipeline.RenderJobFailedException"/>).
    /// </summary>
    Task RenderVideo(RenderPipelineInfo info, IServerConnection serverConnection, CancellationToken cancellationToken);
}
