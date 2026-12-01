namespace ClientRenderer.RenderPipeline;

/// <summary>
/// A pipeline stage cannot finish the job. Stages throw it and never call
/// <see cref="Abstractions.IServerConnection.Failure"/> themselves: <see cref="Startup.RenderWorker"/> reports every
/// failure exactly once. Any other exception fails the job too, with its message as the reason.
/// </summary>
public sealed class RenderJobFailedException(string serverReason, string message, Exception? innerException = null)
    : Exception(message, innerException)
{
    /// <summary>
    /// The reason sent to the server. SosuBot translates the ones in <see cref="RenderFailureReasons"/> it knows
    /// and shows any other reason to the user as it is.
    /// </summary>
    public string ServerReason { get; } = serverReason;
}

/// <summary>Failure reasons sent to the server. SosuBot matches some of them, so do not reword them.</summary>
public static class RenderFailureReasons
{
    /// <summary>No mirror has the beatmap. SosuBot shows a translated message.</summary>
    public const string BeatmapNotFound = "beatmap_not_found";
    public const string BeatmapsetDownloadFailed = "beatmapset_download_failed";
    public const string Danser = "danser";
    public const string ExperimentalRendererFailedToRun = "Failed to render a replay using experimental renderer";
    public const string ExperimentalRendererFailed = "Failed to render a replay using experimental renderer. Result is not successful";

    /// <summary>
    /// Sent with <c>rerender=true</c>: the server had a job assigned to this renderer that the renderer could not
    /// read, so it goes back to the queue.
    /// </summary>
    public const string ReturnedToQueue = "returned_to_queue";

    /// <summary>Sent with <c>rerender=true</c>: the renderer was stopped (exit, restart) in the middle of the job.</summary>
    public const string RendererStopped = "renderer_stopped";
}
