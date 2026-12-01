using System.Net;

namespace ClientRenderer.Connection;

/// <summary>When a request to the render server is sent again after a transient failure.</summary>
internal enum RetryRule
{
    /// <summary>Never: the caller sends the same request again on its own schedule (heartbeat, polling, progress).</summary>
    None,

    /// <summary>After any transient failure: no response, a timeout, 408, 429 or 5xx.</summary>
    Transient,

    /// <summary>
    /// Only when the request surely did not reach the server (the connection was not established). For requests the
    /// server does not handle twice safely.
    /// </summary>
    BeforeConnecting
}

/// <summary>
/// The endpoint policy of one request to the render server (see <c>CONTEXT.md</c>): whether it is retried and which
/// answers are expected rejections, which the caller handles instead of an error.
/// </summary>
internal sealed record ServerEndpoint(
    string Name,
    RetryRule Retry,
    HttpStatusCode[] ExpectedRejections,
    int MaxAttempts = 3,
    bool Authorized = true)
{
    public bool IsExpectedRejection(HttpStatusCode statusCode) => ExpectedRejections.Contains(statusCode);
}

/// <summary>
/// Every request ClientRenderer sends to <c>SosuWeb.Render</c>. The status codes are part of the server contract:
/// add a code the server starts returning here, not at the call site.
/// </summary>
internal static class ServerEndpoints
{
    // 400: the server considers the renderer offline ("send a heartbeat"). 404/409: the job is not assigned to
    // this renderer any more or is already complete. 403 (failure only): same, the server answers it with Forbid().
    private static readonly HttpStatusCode[] JobNoLongerHere =
        [HttpStatusCode.BadRequest, HttpStatusCode.NotFound, HttpStatusCode.Conflict];

    public static readonly ServerEndpoint Token = new("jwt", RetryRule.Transient, [], Authorized: false);

    /// <summary>The heartbeat loop sends the next one in 10 seconds; retrying inside would hold its gate.</summary>
    public static readonly ServerEndpoint Heartbeat = new("render/heartbeat", RetryRule.None, []);

    /// <summary>
    /// Polled every few seconds. 404: no queued jobs. 409: busy with a job (body has <c>jobId</c>) or another
    /// renderer has priority. 400: offline. 426: this version may not take jobs.
    /// </summary>
    public static readonly ServerEndpoint NextJob = new("render/get-next-render-job", RetryRule.None,
        [HttpStatusCode.BadRequest, HttpStatusCode.NotFound, HttpStatusCode.Conflict, HttpStatusCode.UpgradeRequired]);

    public static readonly ServerEndpoint JobInfo = new("render/get-render-job-info", RetryRule.Transient, [HttpStatusCode.NotFound]);

    public static readonly ServerEndpoint Replay = new("render/download-replay", RetryRule.Transient, []);

    public static readonly ServerEndpoint Skin = new("skins", RetryRule.Transient, [], Authorized: false);

    /// <summary>The next value goes out a second later anyway.</summary>
    public static readonly ServerEndpoint Progress = new("render/report-rendering-progress", RetryRule.None, JobNoLongerHere);

    /// <summary>A repeat overwrites the same values.</summary>
    public static readonly ServerEndpoint Metadata = new("render/set-renderjob-metadata", RetryRule.Transient, JobNoLongerHere);

    /// <summary>A repeat after a lost response gets 404: the job is already complete.</summary>
    public static readonly ServerEndpoint Finish = new("render/finish-rendering", RetryRule.Transient, JobNoLongerHere);

    /// <summary>A repeat after a lost response gets 403: the job is no longer assigned.</summary>
    public static readonly ServerEndpoint Failure = new("render/failure", RetryRule.Transient,
        [HttpStatusCode.BadRequest, HttpStatusCode.Forbidden, HttpStatusCode.NotFound, HttpStatusCode.Conflict]);

    /// <summary>A repeated chunk overwrites its part file on the server.</summary>
    public static readonly ServerEndpoint VideoChunk = new("render/upload-replay-videofile", RetryRule.Transient, [], MaxAttempts: 5);

    /// <summary>
    /// The server assembles the video when the last chunk arrives, and a second copy of it truncates the finished
    /// video (fixed in SosuWeb by making the assembly idempotent). Until every server runs that fix, the last chunk is
    /// sent again only when it surely did not arrive. Then this entry goes back to <see cref="VideoChunk"/>.
    /// </summary>
    public static readonly ServerEndpoint LastVideoChunk = new("render/upload-replay-videofile (last chunk)",
        RetryRule.BeforeConnecting, [], MaxAttempts: 5);

    /// <summary>The server overwrites the thumbnail; 404 means the job is no longer this renderer's.</summary>
    public static readonly ServerEndpoint Thumbnail = new("thumbnails/upload", RetryRule.Transient, [HttpStatusCode.NotFound]);
}
