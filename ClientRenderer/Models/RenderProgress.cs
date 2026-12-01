namespace ClientRenderer.Models;

/// <summary>
/// Values for <see cref="Abstractions.IServerConnection.ReportRenderingProgress"/>. Rendering reports (0, 1];
/// the negative values name a stage, and SosuBot shows them as text.
/// </summary>
public static class RenderProgress
{
    public const double DownloadingReplay = -2;
    public const double DownloadingBeatmap = -1;
}
