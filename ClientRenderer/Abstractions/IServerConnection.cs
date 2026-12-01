using ClientRenderer.Models;

namespace ClientRenderer.Abstractions;

/// <summary>
/// The render server. Methods throw <see cref="HttpRequestException"/> when a request fails for good; expected
/// rejections (the job is no longer this renderer's, already complete) are logged and skipped instead.
/// </summary>
public interface IServerConnection : IAsyncDisposable
{
    /// <summary>This renderer's id on the server; a job is this renderer's while its <c>RenderingBy</c> equals it.</summary>
    int RendererId { get; }

    Task<bool> InitializeToken(CancellationToken cancellationToken);
    bool TryConsumeServerUpdateRequest(out string? latestVersion);

    /// <summary>Polls until the server assigns a job; null when a server-requested update should be applied first.</summary>
    Task<RenderJob?> GetNextRenderJob(CancellationToken cancellationToken);

    /// <summary>Null when the job does not exist.</summary>
    Task<RenderJob?> GetRenderJobInfo(int jobId, CancellationToken cancellationToken);

    Task<byte[]> DownloadReplay(int jobId, CancellationToken cancellationToken);
    Task<byte[]> DownloadSkin(string skinFileNameHex, CancellationToken cancellationToken);
    Task ReportRenderingProgress(int jobId, double progress, CancellationToken cancellationToken);
    Task FinishRendering(int jobId, CancellationToken cancellationToken);
    Task SetRenderJobMetadata(RenderJob renderJob, CancellationToken cancellationToken);
    Task Failure(int jobId, string reason, bool rerender, CancellationToken cancellationToken);
    Task PostVideo(string videoPath, int jobId, CancellationToken cancellationToken);
    Task UploadThumbnail(string thumbnailPath, int jobId, CancellationToken cancellationToken);
}
