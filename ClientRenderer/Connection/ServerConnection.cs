using ClientRenderer.Abstractions;
using ClientRenderer.Logging;
using ClientRenderer.Models;
using ClientRenderer.RenderPipeline;
using ClientRenderer.Startup;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace ClientRenderer.Connection
{
    public readonly record struct HeartbeatStatus(bool IsOnline, int ConsecutiveFailures);

    /// <summary>
    /// The renderer's side of the <c>SosuWeb.Render</c> contract. Every request goes through <see cref="SendAsync"/>,
    /// which applies the request's <see cref="ServerEndpoint"/> policy: retries after transient failures, a new access
    /// token after a 401, and expected rejections handed back to the caller instead of thrown.
    /// </summary>
    public class ServerConnection : IServerConnection
    {
        private const string ClientVersionHeader = "X-Client-Renderer-Version";
        private const int MaxLoggedBodyLength = 500;
        private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan TokenWaitInterval = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan ErrorPause = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan MaxRetryAfter = TimeSpan.FromSeconds(30);

        private readonly HttpClient _httpClient;
        private readonly TimeProvider _timeProvider;
        private readonly RendererCredentials _rendererCredentials;
        private readonly string _clientVersion = ClientRendererVersion.Current;

        private readonly SemaphoreSlim _tokenGate = new(1, 1);
        private volatile string? _accessToken;
        private DateTimeOffset _nextTokenRefreshTime = DateTimeOffset.MinValue;

        private readonly Task _sendHeartbeatsTask;
        private readonly SemaphoreSlim _heartbeatRequestGate = new(1, 1);
        private readonly CancellationTokenSource _internalCts;
        private readonly CancellationToken _cancellationToken;
        private readonly object _heartbeatSync = new();
        private readonly object _updateRequestSync = new();
        private int _consecutiveHeartbeatFailures;
        private bool _serverUpdateRequested;
        private string? _serverRequestedLatestVersion;

        private bool _unsupportedVersionLogged;
        private int? _unadoptableBusyJobId;

        public event Action<HeartbeatStatus>? HeartbeatStatusChanged;

        public ServerConnection(string url, RendererCredentials credentials, CancellationToken cancellationToken)
            : this(url, credentials, new HttpClientHandler(), TimeProvider.System, runHeartbeats: true, cancellationToken)
        {
        }

        /// <param name="handler">Where requests go; tests pass a fake server.</param>
        /// <param name="timeProvider">Clock for the pauses between retries and polls.</param>
        /// <param name="runHeartbeats">Whether to start the heartbeat loop.</param>
        internal ServerConnection(string url, RendererCredentials credentials, HttpMessageHandler handler,
            TimeProvider timeProvider, bool runHeartbeats, CancellationToken cancellationToken)
        {
            _httpClient = new HttpClient(handler) { BaseAddress = new Uri(url) };
            _timeProvider = timeProvider;
            _rendererCredentials = credentials;
            _internalCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _cancellationToken = _internalCts.Token;
            _sendHeartbeatsTask = runHeartbeats ? Task.Run(SendHeartbeatWorker, _cancellationToken) : Task.CompletedTask;
            Logger.Log($"Server connection initialized. Base URL: {_httpClient.BaseAddress}. Client version: {_clientVersion}");
        }

        public int RendererId => _rendererCredentials.ClientId;

        /// <summary>Size of one video upload request.</summary>
        internal int VideoChunkSizeBytes { get; init; } = 5 * 1024 * 1024;

        /// <summary>How often <see cref="GetNextRenderJob"/> asks again when the server has no job.</summary>
        internal TimeSpan JobPollInterval { get; init; } = TimeSpan.FromSeconds(2);

        #region Sending

        /// <summary>
        /// Sends one request under <paramref name="endpoint"/>'s policy. Returns a successful response or an expected
        /// rejection (the caller checks <see cref="HttpResponseMessage.IsSuccessStatusCode"/>); throws
        /// <see cref="HttpRequestException"/> for anything else. <paramref name="createRequest"/> builds a fresh request
        /// for every attempt. Cancellation stops the request and the pause before a retry, and is never retried.
        /// </summary>
        private async Task<HttpResponseMessage> SendAsync(ServerEndpoint endpoint, Func<HttpRequestMessage> createRequest,
            CancellationToken cancellationToken)
        {
            using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _cancellationToken);
            CancellationToken token = linked.Token;
            bool tokenRenewed = false;

            for (int attempt = 1; ; attempt++)
            {
                token.ThrowIfCancellationRequested();
                string? accessToken = _accessToken;
                HttpResponseMessage response;

                using (HttpRequestMessage request = createRequest())
                {
                    if (endpoint.Authorized)
                        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

                    try
                    {
                        response = await _httpClient.SendAsync(request, token);
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException &&
                                               attempt < endpoint.MaxAttempts && MayRetry(endpoint, ex))
                    {
                        // OperationCanceledException without our cancellation is HttpClient's own timeout.
                        TimeSpan delay = Backoff(attempt);
                        Logger.LogWarning($"{endpoint.Name} failed: {ex.Message} Retry {attempt}/{endpoint.MaxAttempts - 1} in {delay.TotalSeconds:0.0}s.");
                        await DelayAsync(delay, token);
                        continue;
                    }
                }

                if (response.StatusCode == HttpStatusCode.Unauthorized && endpoint.Authorized && !tokenRenewed)
                {
                    // An admin revoked or reset the renderer's tokens. One new token, then the same request again;
                    // this does not count as an attempt.
                    response.Dispose();
                    tokenRenewed = true;
                    attempt--;
                    Logger.LogWarning($"{endpoint.Name}: the server rejected the access token. Requesting a new one.");
                    await RenewTokenAsync(accessToken, token);
                    continue;
                }

                if (response.IsSuccessStatusCode || endpoint.IsExpectedRejection(response.StatusCode))
                    return response;

                HttpStatusCode statusCode = response.StatusCode;
                if (endpoint.Retry == RetryRule.Transient && IsTransient(statusCode) && attempt < endpoint.MaxAttempts)
                {
                    TimeSpan delay = RetryAfter(response) ?? Backoff(attempt);
                    response.Dispose();
                    Logger.LogWarning($"{endpoint.Name} returned {(int)statusCode} {statusCode}. Retry {attempt}/{endpoint.MaxAttempts - 1} in {delay.TotalSeconds:0.0}s.");
                    await DelayAsync(delay, token);
                    continue;
                }

                string body = await TryReadBodyAsync(response, token);
                response.Dispose();
                throw new HttpRequestException($"{endpoint.Name} returned {(int)statusCode} {statusCode}. {body}".TrimEnd(),
                    null, statusCode);
            }
        }

        private static bool MayRetry(ServerEndpoint endpoint, Exception exception) => endpoint.Retry switch
        {
            RetryRule.Transient => true,
            RetryRule.BeforeConnecting => exception is HttpRequestException
            {
                HttpRequestError: HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError
                    or HttpRequestError.SecureConnectionError
            },
            _ => false
        };

        private static bool IsTransient(HttpStatusCode statusCode) =>
            statusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests || (int)statusCode >= 500;

        /// <summary>1, 2, 4, 8… seconds plus up to half a second, so renderers that failed together do not retry together.</summary>
        private static TimeSpan Backoff(int attempt) =>
            TimeSpan.FromSeconds(Math.Pow(2, attempt - 1)) + TimeSpan.FromMilliseconds(Random.Shared.Next(0, 500));

        private TimeSpan? RetryAfter(HttpResponseMessage response)
        {
            RetryConditionHeaderValue? retryAfter = response.Headers.RetryAfter;
            TimeSpan? delay = retryAfter?.Delta ?? (retryAfter?.Date - _timeProvider.GetUtcNow());
            if (delay is not { } value)
                return null;

            return value < TimeSpan.Zero ? TimeSpan.Zero : value > MaxRetryAfter ? MaxRetryAfter : value;
        }

        private Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken) =>
            Task.Delay(delay, _timeProvider, cancellationToken);

        private HttpRequestMessage Post(string relativeUri, HttpContent? content = null) =>
            new(HttpMethod.Post, relativeUri) { Content = content };

        private static async Task<string> TryReadBodyAsync(HttpResponseMessage response, CancellationToken cancellationToken)
        {
            try
            {
                string body = (await response.Content.ReadAsStringAsync(cancellationToken)).Trim();
                return body.Length > MaxLoggedBodyLength ? body[..MaxLoggedBodyLength] + "…" : body;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return string.Empty;
            }
        }

        private static async Task LogRejectionAsync(ServerEndpoint endpoint, int jobId, HttpResponseMessage response,
            CancellationToken cancellationToken)
        {
            string body = await TryReadBodyAsync(response, cancellationToken);
            Logger.Log($"[JobId:{jobId}] {endpoint.Name} skipped: the server returned {(int)response.StatusCode} {response.StatusCode}. {body}".TrimEnd());
        }

        #endregion

        #region Token and heartbeat

        public async Task<bool> InitializeToken(CancellationToken cancellationToken)
        {
            try
            {
                await _tokenGate.WaitAsync(cancellationToken);
                try
                {
                    await RequestTokenAsync(cancellationToken);
                }
                finally
                {
                    _tokenGate.Release();
                }

                await SendHeartbeat(cancellationToken);
                return true;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || _cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                notifyHeartbeatFailure();
                Logger.LogError(ex, "Failed to initialize access token.");
                return false;
            }
        }

        /// <summary>Gets a new token unless another request already replaced <paramref name="rejectedToken"/>.</summary>
        private async Task RenewTokenAsync(string? rejectedToken, CancellationToken cancellationToken)
        {
            await _tokenGate.WaitAsync(cancellationToken);
            try
            {
                if (_accessToken != rejectedToken)
                    return;

                await RequestTokenAsync(cancellationToken);
            }
            finally
            {
                _tokenGate.Release();
            }
        }

        /// <summary>Call under <see cref="_tokenGate"/>.</summary>
        private async Task RequestTokenAsync(CancellationToken cancellationToken)
        {
            using HttpResponseMessage response = await SendAsync(ServerEndpoints.Token, () => Post("jwt",
                JsonContent.Create(new ClientCredentialsGrantRequest
                {
                    ClientId = _rendererCredentials.ClientId,
                    ClientSecret = _rendererCredentials.ClientSecret,
                    GrantType = "client_credentials",
                    Scope = "renderer"
                })), cancellationToken);

            ClientCredentialsGrantResponse? grant =
                await response.Content.ReadFromJsonAsync<ClientCredentialsGrantResponse>(cancellationToken);
            if (string.IsNullOrWhiteSpace(grant?.AccessToken) || grant.ExpiresIn <= 0)
                throw new InvalidDataException("Token response is invalid.");

            _accessToken = grant.AccessToken;
            _nextTokenRefreshTime = _timeProvider.GetUtcNow().AddSeconds(grant.ExpiresIn * 0.9);
            Logger.Log($"Access token initialized. Refresh scheduled at {_nextTokenRefreshTime:O}.");
        }

        private async Task SendHeartbeatWorker()
        {
            while (!_cancellationToken.IsCancellationRequested)
            {
                try
                {
                    if (_accessToken == null)
                    {
                        await DelayAsync(TokenWaitInterval, _cancellationToken);
                        continue;
                    }

                    if (_nextTokenRefreshTime <= _timeProvider.GetUtcNow())
                    {
                        Logger.Log("Reinitializing access token.");
                        while (!await InitializeToken(_cancellationToken))
                        {
                            Logger.LogWarning("Failed to reinitialize access token. Retrying...");
                            await DelayAsync(TimeSpan.FromSeconds(5), _cancellationToken);
                        }
                    }

                    await SendHeartbeat(_cancellationToken);
                    await DelayAsync(HeartbeatInterval, _cancellationToken);
                }
                catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized)
                {
                    // Even a new token was rejected. Get another one on the next loop instead of waiting for the
                    // scheduled refresh, up to an hour away.
                    notifyHeartbeatFailure();
                    Logger.LogWarning("Access token was rejected by the server. Requesting a new one.");
                    _nextTokenRefreshTime = DateTimeOffset.MinValue;
                    await DelayAsync(TimeSpan.FromSeconds(2), _cancellationToken);
                }
                catch (OperationCanceledException) when (_cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    notifyHeartbeatFailure();
                    Logger.LogError(ex, "Heartbeat request failed. Retrying in 10 seconds...");
                    await DelayAsync(ErrorPause, _cancellationToken);
                }
            }
        }

        private async Task SendHeartbeat(CancellationToken cancellationToken)
        {
            await _heartbeatRequestGate.WaitAsync(cancellationToken);
            try
            {
                using HttpResponseMessage response = await SendAsync(ServerEndpoints.Heartbeat, () =>
                {
                    HttpRequestMessage request = Post("render/heartbeat");
                    request.Headers.TryAddWithoutValidation(ClientVersionHeader, _clientVersion);
                    return request;
                }, cancellationToken);

                await ProcessHeartbeatResponseAsync(response, cancellationToken);
                notifyHeartbeatSuccess();
            }
            finally
            {
                _heartbeatRequestGate.Release();
            }
        }

        private async Task ProcessHeartbeatResponseAsync(HttpResponseMessage response, CancellationToken cancellationToken)
        {
            string responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(responseBody))
                return;

            RendererHeartbeatResponse? heartbeatResponse;
            try
            {
                heartbeatResponse = JsonSerializer.Deserialize<RendererHeartbeatResponse>(responseBody);
            }
            catch (JsonException exception)
            {
                // Older servers return an empty 200 response. A malformed
                // optional response must not make a healthy renderer offline.
                Logger.LogWarning($"Could not parse the optional heartbeat response: {exception.Message}");
                return;
            }

            lock (_updateRequestSync)
            {
                _serverUpdateRequested = heartbeatResponse?.UpdateRequired == true;
                _serverRequestedLatestVersion = heartbeatResponse?.LatestVersion;
            }

            if (heartbeatResponse?.UpdateRequired == true)
            {
                Logger.LogWarning(
                    $"Server requested a ClientRenderer update. Current version: {_clientVersion}; " +
                    $"latest version: {heartbeatResponse.LatestVersion ?? "unknown"}. It will be applied when idle.");
            }
        }

        public bool TryConsumeServerUpdateRequest(out string? latestVersion)
        {
            lock (_updateRequestSync)
            {
                if (!_serverUpdateRequested)
                {
                    latestVersion = null;
                    return false;
                }

                _serverUpdateRequested = false;
                latestVersion = _serverRequestedLatestVersion;
                return true;
            }
        }

        private bool HasPendingServerUpdateRequest()
        {
            lock (_updateRequestSync)
                return _serverUpdateRequested;
        }

        #endregion

        #region Jobs

        public async Task<RenderJob?> GetNextRenderJob(CancellationToken cancellationToken)
        {
            while (true)
            {
                // Do not claim a new job after the server has requested an
                // update. RenderWorker will consume the request at this idle
                // boundary and let Velopack restart the client.
                if (HasPendingServerUpdateRequest())
                    return null;

                try
                {
                    using HttpResponseMessage response = await SendAsync(ServerEndpoints.NextJob,
                        () => Post("render/get-next-render-job"), cancellationToken);

                    if (response.IsSuccessStatusCode)
                    {
                        // A job assigned now stays assigned: after the update the server answers 409 with it, and
                        // the restarted renderer resumes it.
                        if (HasPendingServerUpdateRequest())
                            return null;

                        _unsupportedVersionLogged = false;
                        return (await response.Content.ReadFromJsonAsync<RenderJob>(cancellationToken))!;
                    }

                    if (response.StatusCode == HttpStatusCode.Conflict &&
                        await ReadBusyJobIdAsync(response, cancellationToken) is { } busyJobId &&
                        await TryResumeAssignedJobAsync(busyJobId, cancellationToken) is { } resumed)
                    {
                        return resumed;
                    }

                    if (response.StatusCode == HttpStatusCode.UpgradeRequired && !_unsupportedVersionLogged)
                    {
                        _unsupportedVersionLogged = true;
                        Logger.LogWarning($"The server gives no jobs to ClientRenderer {_clientVersion}. " +
                                          "Waiting for the update it announces in the heartbeat.");
                    }

                    await DelayAsync(JobPollInterval, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || _cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    Logger.LogError(ex, "Failed to get the next render job. Retrying in 10 seconds...");
                    await DelayAsync(ErrorPause, cancellationToken);
                }
            }
        }

        /// <summary>The <c>jobId</c> of a 409 "renderer is busy" answer; null for "another renderer has priority".</summary>
        private static async Task<int?> ReadBusyJobIdAsync(HttpResponseMessage response, CancellationToken cancellationToken)
        {
            try
            {
                using JsonDocument body = await JsonDocument.ParseAsync(
                    await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
                return body.RootElement.TryGetProperty("jobId", out JsonElement jobId) && jobId.TryGetInt32(out int id)
                    ? id
                    : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        /// <summary>
        /// The server still has a job assigned to this renderer, which the renderer does not know about: the answer
        /// to an earlier <c>get-next-render-job</c> was lost, or the renderer restarted mid-job. Returns the job to
        /// render it again, or null when it is not this renderer's after all. When the job cannot be read, it goes
        /// back to the queue so that the renderer does not stay busy.
        /// </summary>
        private async Task<RenderJob?> TryResumeAssignedJobAsync(int jobId, CancellationToken cancellationToken)
        {
            RenderJob? job;
            try
            {
                job = await GetRenderJobInfo(jobId, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                Logger.LogWarning($"[JobId:{jobId}] The server has this job assigned to this renderer, but it could not be read: {ex.Message} Returning it to the queue.");
                try
                {
                    await Failure(jobId, RenderFailureReasons.ReturnedToQueue, rerender: true, cancellationToken);
                }
                catch (Exception failure) when (failure is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    Logger.LogError(failure, $"[JobId:{jobId}] Failed to return the job to the queue.");
                }

                return null;
            }

            if (job is { IsComplete: false } && job.RenderingBy == RendererId)
            {
                _unadoptableBusyJobId = null;
                Logger.LogWarning($"[JobId:{jobId}] The server still has this job assigned to this renderer. Rendering it again.");
                return job;
            }

            if (_unadoptableBusyJobId != jobId)
            {
                _unadoptableBusyJobId = jobId;
                string state = job is null ? "does not exist" : job.IsComplete ? "is complete" : $"is assigned to renderer {job.RenderingBy}";
                Logger.LogWarning($"[JobId:{jobId}] The server says this renderer is busy with this job, but the job {state}. Waiting for the server to release the renderer.");
            }

            return null;
        }

        public async Task<RenderJob?> GetRenderJobInfo(int jobId, CancellationToken cancellationToken)
        {
            using HttpResponseMessage response = await SendAsync(ServerEndpoints.JobInfo,
                () => Post($"render/get-render-job-info?job-id={jobId}"), cancellationToken);
            if (!response.IsSuccessStatusCode)
                return null;

            return await response.Content.ReadFromJsonAsync<RenderJob>(cancellationToken);
        }

        public async Task<byte[]> DownloadReplay(int jobId, CancellationToken cancellationToken)
        {
            Logger.Log($"[JobId:{jobId}] Downloading replay from server.");
            using HttpResponseMessage response = await SendAsync(ServerEndpoints.Replay,
                () => Post($"render/download-replay?job-id={jobId}"), cancellationToken);
            return await response.Content.ReadAsByteArrayAsync(cancellationToken);
        }

        public async Task<byte[]> DownloadSkin(string skinFileNameHex, CancellationToken cancellationToken)
        {
            Logger.Log($"Downloading skin file from server: {skinFileNameHex}");
            using HttpResponseMessage response = await SendAsync(ServerEndpoints.Skin,
                () => new HttpRequestMessage(HttpMethod.Get, $"skins/{skinFileNameHex}"), cancellationToken);
            return await response.Content.ReadAsByteArrayAsync(cancellationToken);
        }

        public async Task ReportRenderingProgress(int jobId, double progress, CancellationToken cancellationToken)
        {
            using HttpResponseMessage response = await SendAsync(ServerEndpoints.Progress,
                () => Post($"render/report-rendering-progress?job-id={jobId}&progress={progress.ToString(CultureInfo.InvariantCulture)}"),
                cancellationToken);
            if (!response.IsSuccessStatusCode)
                await LogRejectionAsync(ServerEndpoints.Progress, jobId, response, cancellationToken);
        }

        public async Task FinishRendering(int jobId, CancellationToken cancellationToken)
        {
            using HttpResponseMessage response = await SendAsync(ServerEndpoints.Finish,
                () => Post($"render/finish-rendering?job-id={jobId}"), cancellationToken);
            if (!response.IsSuccessStatusCode)
                await LogRejectionAsync(ServerEndpoints.Finish, jobId, response, cancellationToken);
        }

        public async Task SetRenderJobMetadata(RenderJob renderJob, CancellationToken cancellationToken)
        {
            // Query parameters, not headers: HttpClient refuses non-ASCII header values, so player and map names in
            // other scripts ("Шоукко", "ミク") made the whole call fail.
            string uri = $"render/set-renderjob-metadata?job-id={renderJob.JobId}" +
                         $"&player-name={Uri.EscapeDataString(renderJob.PlayerName ?? string.Empty)}" +
                         $"&map-name={Uri.EscapeDataString(renderJob.MapName ?? string.Empty)}" +
                         $"&duration={renderJob.VideoDuration.ToString(CultureInfo.InvariantCulture)}";
            using HttpResponseMessage response = await SendAsync(ServerEndpoints.Metadata, () => Post(uri), cancellationToken);
            if (!response.IsSuccessStatusCode)
                await LogRejectionAsync(ServerEndpoints.Metadata, renderJob.JobId, response, cancellationToken);
        }

        public async Task Failure(int jobId, string reason, bool rerender, CancellationToken cancellationToken)
        {
            Logger.LogWarning($"[JobId:{jobId}] Reporting render failure to server. Reason: {reason}. Rerender: {rerender}.");
            string uri = $"render/failure?job-id={jobId}&reason={Uri.EscapeDataString(reason ?? string.Empty)}&rerender={rerender}";
            using HttpResponseMessage response = await SendAsync(ServerEndpoints.Failure, () => Post(uri), cancellationToken);
            if (!response.IsSuccessStatusCode)
                await LogRejectionAsync(ServerEndpoints.Failure, jobId, response, cancellationToken);
        }

        public async Task PostVideo(string videoPath, int jobId, CancellationToken cancellationToken)
        {
            int chunkSize = VideoChunkSizeBytes;
            long fileSize = new FileInfo(videoPath).Length;
            int totalChunks = (int)Math.Ceiling((double)fileSize / chunkSize);
            Logger.Log($"[JobId:{jobId}] Uploading video file. Size: {fileSize} bytes. Chunks: {totalChunks}.");

            await using FileStream fileStream = new FileStream(videoPath, FileMode.Open, FileAccess.Read);
            for (int chunkIndex = 0; chunkIndex < totalChunks; chunkIndex++)
            {
                byte[] chunk = new byte[(int)Math.Min(chunkSize, fileSize - (long)chunkIndex * chunkSize)];
                await fileStream.ReadExactlyAsync(chunk, cancellationToken);

                ServerEndpoint endpoint = chunkIndex == totalChunks - 1 ? ServerEndpoints.LastVideoChunk : ServerEndpoints.VideoChunk;
                int index = chunkIndex;
                using HttpResponseMessage response = await SendAsync(endpoint, () => Post(
                    $"render/upload-replay-videofile?job-id={jobId}&chunk-index={index}&total-chunks={totalChunks}",
                    new MultipartFormDataContent { { new ByteArrayContent(chunk), "file", $"video.part{index}.mp4" } }),
                    cancellationToken);

                Logger.Log($"[JobId:{jobId}] Uploaded chunk {chunkIndex + 1}/{totalChunks}");
            }
        }

        public async Task UploadThumbnail(string thumbnailPath, int jobId, CancellationToken cancellationToken)
        {
            Logger.Log($"[JobId:{jobId}] Uploading thumbnail: {thumbnailPath}");
            byte[] thumbnail = await File.ReadAllBytesAsync(thumbnailPath, cancellationToken);
            using HttpResponseMessage response = await SendAsync(ServerEndpoints.Thumbnail, () => Post(
                $"thumbnails/upload?job-id={jobId}",
                new MultipartFormDataContent { { new ByteArrayContent(thumbnail), "file", "thumbnail.jpg" } }),
                cancellationToken);
            if (!response.IsSuccessStatusCode)
                await LogRejectionAsync(ServerEndpoints.Thumbnail, jobId, response, cancellationToken);
        }

        #endregion

        public async ValueTask DisposeAsync()
        {
            try
            {
                _internalCts.Cancel();
                await _sendHeartbeatsTask;
            }
            catch (OperationCanceledException)
            {
                Logger.Log("Heartbeat worker was canceled during shutdown.");
            }
            finally
            {
                notifyHeartbeatFailure();
                _httpClient.Dispose();
                _heartbeatRequestGate.Dispose();
                _tokenGate.Dispose();
                _internalCts.Dispose();
            }
        }

        private void notifyHeartbeatSuccess()
        {
            lock (_heartbeatSync)
            {
                _consecutiveHeartbeatFailures = 0;
                HeartbeatStatusChanged?.Invoke(new HeartbeatStatus(true, 0));
            }
        }

        private void notifyHeartbeatFailure()
        {
            int failures;
            lock (_heartbeatSync)
            {
                _consecutiveHeartbeatFailures++;
                failures = _consecutiveHeartbeatFailures;
            }

            HeartbeatStatusChanged?.Invoke(new HeartbeatStatus(false, failures));
        }
    }
}
