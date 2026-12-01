using ClientRenderer.Connection;
using ClientRenderer.Models;
using ClientRenderer.RenderPipeline;
using System.Net;
using System.Net.Http.Json;

namespace ClientRenderer.Tests;

/// <summary>
/// The endpoint policies of <see cref="ServerConnection"/> against a fake render server: what is retried, what is an
/// expected rejection, and what a 401 or a 409 "renderer is busy" leads to.
/// </summary>
public class ServerConnectionTests
{
    private const int RendererId = 7;
    private readonly FakeRenderServer _server = new();
    private readonly RecordingTimeProvider _time = new();

    [Fact]
    public async Task ATransientFailureIsRetriedAndThenThrown()
    {
        _server.On("render/get-render-job-info", _ => Status(HttpStatusCode.ServiceUnavailable));
        await using ServerConnection connection = await Connect();

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => connection.GetRenderJobInfo(1, CancellationToken.None));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, error.StatusCode);
        Assert.Equal(3, _server.CountOf("render/get-render-job-info"));
        Assert.Equal(2, _time.Delays.Count);
    }

    [Fact]
    public async Task ARequestThatSucceedsOnRetryReturnsItsAnswer()
    {
        int calls = 0;
        _server.On("render/get-render-job-info", _ => ++calls == 1
            ? Status(HttpStatusCode.BadGateway)
            : Json(new RenderJob { JobId = 1, RenderingBy = RendererId }));
        await using ServerConnection connection = await Connect();

        RenderJob? job = await connection.GetRenderJobInfo(1, CancellationToken.None);

        Assert.Equal(1, job?.JobId);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task AClientErrorIsNotRetried()
    {
        _server.On("render/download-replay", _ => Status(HttpStatusCode.BadRequest));
        await using ServerConnection connection = await Connect();

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => connection.DownloadReplay(1, CancellationToken.None));

        Assert.Equal(HttpStatusCode.BadRequest, error.StatusCode);
        Assert.Equal(1, _server.CountOf("render/download-replay"));
    }

    [Fact]
    public async Task CancellingARequestStopsItWithoutRetrying()
    {
        _server.On("render/download-replay", async request =>
        {
            await Task.Delay(Timeout.Infinite, request.CancellationToken);
            return Status(HttpStatusCode.OK);
        });
        await using ServerConnection connection = await Connect();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connection.DownloadReplay(1, cancellation.Token));

        Assert.Equal(1, _server.CountOf("render/download-replay"));
    }

    [Fact]
    public async Task CancellingDuringThePauseBeforeARetryStopsAtOnce()
    {
        _server.On("render/get-render-job-info", _ => Status(HttpStatusCode.ServiceUnavailable));
        await using ServerConnection connection = await Connect();
        _time.Frozen = true;
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connection.GetRenderJobInfo(1, cancellation.Token))
            .WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, _server.CountOf("render/get-render-job-info"));
    }

    [Fact]
    public async Task A401RenewsTheTokenOnceAndRepeatsTheRequest()
    {
        _server.On("render/finish-rendering", request => request.BearerToken == "token-1"
            ? Status(HttpStatusCode.Unauthorized)
            : Status(HttpStatusCode.OK));
        await using ServerConnection connection = await Connect();

        await connection.FinishRendering(1, CancellationToken.None);

        Assert.Equal(2, _server.CountOf("jwt"));
        Assert.Equal(["token-1", "token-2"], _server.Requests("render/finish-rendering").Select(r => r.BearerToken));
    }

    [Fact]
    public async Task A401WithTheNewTokenIsAnError()
    {
        _server.On("render/finish-rendering", _ => Status(HttpStatusCode.Unauthorized));
        await using ServerConnection connection = await Connect();

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => connection.FinishRendering(1, CancellationToken.None));

        Assert.Equal(HttpStatusCode.Unauthorized, error.StatusCode);
        Assert.Equal(2, _server.CountOf("render/finish-rendering"));
    }

    [Fact]
    public async Task ExpectedRejectionsOfFinishAndFailureAreNotErrors()
    {
        _server.On("render/finish-rendering", _ => Status(HttpStatusCode.NotFound));
        _server.On("render/failure", _ => Status(HttpStatusCode.Forbidden));
        await using ServerConnection connection = await Connect();

        await connection.FinishRendering(1, CancellationToken.None);
        await connection.Failure(1, "boom", rerender: false, CancellationToken.None);

        Assert.Equal(1, _server.CountOf("render/finish-rendering"));
        Assert.Equal(1, _server.CountOf("render/failure"));
    }

    [Fact]
    public async Task AJobTheServerStillAssignsToThisRendererIsResumed()
    {
        _server.On("render/get-next-render-job", _ => Json(new { message = "busy", jobId = 5 }, HttpStatusCode.Conflict));
        _server.On("render/get-render-job-info", _ => Json(new RenderJob { JobId = 5, RenderingBy = RendererId }));
        await using ServerConnection connection = await Connect();

        RenderJob? job = await connection.GetNextRenderJob(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(5, job?.JobId);
        Assert.Equal(0, _server.CountOf("render/failure"));
    }

    [Fact]
    public async Task AnAssignedJobThatCannotBeReadGoesBackToTheQueue()
    {
        int polls = 0;
        _server.On("render/get-next-render-job", _ => ++polls == 1
            ? Json(new { message = "busy", jobId = 5 }, HttpStatusCode.Conflict)
            : Json(new RenderJob { JobId = 6, RenderingBy = RendererId }));
        _server.On("render/get-render-job-info", _ => Status(HttpStatusCode.InternalServerError));
        await using ServerConnection connection = await Connect();

        RenderJob? job = await connection.GetNextRenderJob(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(6, job?.JobId);
        string failure = Assert.Single(_server.Requests("render/failure")).Query;
        Assert.Contains("job-id=5", failure);
        Assert.Contains($"reason={RenderFailureReasons.ReturnedToQueue}", failure);
        Assert.Contains("rerender=True", failure);
    }

    [Fact]
    public async Task ABusyAnswerForAJobOfAnotherRendererIsNotResumed()
    {
        int polls = 0;
        _server.On("render/get-next-render-job", _ => ++polls == 1
            ? Json(new { message = "busy", jobId = 5 }, HttpStatusCode.Conflict)
            : Json(new RenderJob { JobId = 6, RenderingBy = RendererId }));
        _server.On("render/get-render-job-info", _ => Json(new RenderJob { JobId = 5, RenderingBy = 99 }));
        await using ServerConnection connection = await Connect();

        RenderJob? job = await connection.GetNextRenderJob(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(6, job?.JobId);
        Assert.Equal(0, _server.CountOf("render/failure"));
    }

    [Fact]
    public async Task OnlyTheLastVideoChunkIsNotSentAgainAfterItMayHaveArrived()
    {
        var attempts = new Dictionary<string, int>();
        _server.On("render/upload-replay-videofile", request =>
        {
            string chunk = request.Query.Contains("chunk-index=0") ? "first" : "last";
            attempts[chunk] = attempts.GetValueOrDefault(chunk) + 1;
            if (attempts[chunk] == 1)
                throw new HttpRequestException(HttpRequestError.ResponseEnded, "The response ended prematurely.");

            return Status(HttpStatusCode.OK);
        });
        await using ServerConnection connection = await Connect(videoChunkSize: 4);
        string video = WriteVideo(8);

        await Assert.ThrowsAsync<HttpRequestException>(() => connection.PostVideo(video, 1, CancellationToken.None));

        Assert.Equal(2, attempts["first"]);
        Assert.Equal(1, attempts["last"]);
    }

    [Fact]
    public async Task TheLastVideoChunkIsSentAgainWhenItSurelyDidNotArrive()
    {
        int lastChunkAttempts = 0;
        _server.On("render/upload-replay-videofile", request =>
        {
            if (request.Query.Contains("chunk-index=1") && ++lastChunkAttempts == 1)
                throw new HttpRequestException(HttpRequestError.ConnectionError, "Connection refused.");

            return Status(HttpStatusCode.OK);
        });
        await using ServerConnection connection = await Connect(videoChunkSize: 4);

        await connection.PostVideo(WriteVideo(8), 1, CancellationToken.None);

        Assert.Equal(2, lastChunkAttempts);
    }

    private async Task<ServerConnection> Connect(int videoChunkSize = 5 * 1024 * 1024)
    {
        var connection = new ServerConnection("http://render.test/",
            new RendererCredentials { ClientId = RendererId, ClientSecret = "secret" },
            _server, _time, runHeartbeats: false, CancellationToken.None)
        {
            VideoChunkSizeBytes = videoChunkSize,
            JobPollInterval = TimeSpan.Zero
        };

        Assert.True(await connection.InitializeToken(CancellationToken.None));
        _time.Delays.Clear();
        return connection;
    }

    private static string WriteVideo(int bytes)
    {
        string path = Path.Combine(Path.GetTempPath(), $"server-connection-test-{Guid.NewGuid():N}.mp4");
        File.WriteAllBytes(path, new byte[bytes]);
        return path;
    }

    private static HttpResponseMessage Status(HttpStatusCode statusCode) => new(statusCode);

    private static HttpResponseMessage Json<T>(T body, HttpStatusCode statusCode = HttpStatusCode.OK) =>
        new(statusCode) { Content = JsonContent.Create(body) };

    private sealed record ReceivedRequest(string Path, string Query, string? BearerToken, CancellationToken CancellationToken);

    /// <summary>Answers by path; the token endpoint hands out token-1, token-2, … and the heartbeat always succeeds.</summary>
    private sealed class FakeRenderServer : HttpMessageHandler
    {
        private readonly Dictionary<string, Func<ReceivedRequest, Task<HttpResponseMessage>>> _routes = new();
        private readonly List<ReceivedRequest> _received = [];
        private int _tokensIssued;

        public FakeRenderServer()
        {
            On("jwt", _ => Json(new { access_token = $"token-{Interlocked.Increment(ref _tokensIssued)}", expires_in = 3600 }));
            On("render/heartbeat", _ => Status(HttpStatusCode.OK));
        }

        public void On(string path, Func<ReceivedRequest, HttpResponseMessage> answer) =>
            _routes[path] = request => Task.FromResult(answer(request));

        public void On(string path, Func<ReceivedRequest, Task<HttpResponseMessage>> answer) => _routes[path] = answer;

        public IReadOnlyList<ReceivedRequest> Requests(string path)
        {
            lock (_received)
                return _received.Where(r => r.Path == path).ToList();
        }

        public int CountOf(string path) => Requests(path).Count;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var received = new ReceivedRequest(request.RequestUri!.AbsolutePath.TrimStart('/'), request.RequestUri.Query,
                request.Headers.Authorization?.Parameter, cancellationToken);
            lock (_received)
                _received.Add(received);

            return _routes.TryGetValue(received.Path, out var answer)
                ? answer(received)
                : Task.FromResult(Status(HttpStatusCode.NotFound));
        }
    }

    /// <summary>Records every pause; the pause ends at once, or never while <see cref="Frozen"/>.</summary>
    private sealed class RecordingTimeProvider : TimeProvider
    {
        public List<TimeSpan> Delays { get; } = [];
        public bool Frozen { get; set; }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            lock (Delays)
                Delays.Add(dueTime);

            return Frozen
                ? TimeProvider.System.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan)
                : TimeProvider.System.CreateTimer(callback, state, TimeSpan.Zero, Timeout.InfiniteTimeSpan);
        }
    }
}
