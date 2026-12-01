using ClientRenderer.Abstractions;
using ClientRenderer.Helpers;
using ClientRenderer.Logging;
using ClientRenderer.Models;
using ClientRenderer.RenderPipeline;
using System.Runtime.ExceptionServices;

namespace ClientRenderer.Startup;

public sealed class RenderWorker(
    IVideoRenderer videoRenderer,
    IServerConnection serverConnection,
    string chosenEncoder,
    IAutomaticUpdateService? automaticUpdateService = null,
    Func<CancellationToken, Task>? dependencyUpdateAsync = null) : IRenderWorker
{
    public event Action<bool>? RenderingStatus;
    private static readonly TimeSpan UpdateCheckInterval = TimeSpan.FromHours(1);
    private static readonly TimeSpan IdlePollDelay = TimeSpan.FromSeconds(5);
    private DateTimeOffset _nextUpdateCheckAt = DateTimeOffset.UtcNow + UpdateCheckInterval;

    /// <summary>How often a running job is checked on the server: is it still this renderer's (see <see cref="JobOwnership"/>).</summary>
    internal TimeSpan CancellationPollInterval { get; init; } = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan ReturnToQueueTimeout = TimeSpan.FromSeconds(5);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                if (await CheckForUpdatesIfDueAsync(cancellationToken))
                    continue;

                Logger.Log("Waiting for new jobs...");
                var renderJob = await serverConnection.GetNextRenderJob(cancellationToken);
                while (renderJob is null && !cancellationToken.IsCancellationRequested)
                {
                    Logger.LogWarning($"No render job was available. Polling again in {IdlePollDelay.TotalSeconds:0} seconds...");
                    await Task.Delay(IdlePollDelay, cancellationToken);
                    if (await CheckForUpdatesIfDueAsync(cancellationToken))
                        break;

                    renderJob = await serverConnection.GetNextRenderJob(cancellationToken);
                }

                if (renderJob is not null)
                    await RunJobAsync(renderJob, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                Logger.LogWarning("Render worker cancellation requested.");
                break;
            }
            catch (Exception e)
            {
                Logger.LogError(e, "Unexpected render worker error.");
            }
        }
    }

    /// <summary>
    /// Renders one job. Whatever goes wrong inside the pipeline ends here: the job is reported as failed exactly
    /// once, unless the server has already taken it away. Only the worker's own cancellation escapes.
    /// </summary>
    private async Task RunJobAsync(RenderJob renderJob, CancellationToken cancellationToken)
    {
        int jobId = renderJob.JobId;
        if (await CheckOwnershipAsync(jobId, cancellationToken) is not JobOwnership.Owned and not JobOwnership.Unknown)
        {
            Logger.LogWarning($"[JobId:{jobId}] Job is no longer this renderer's before rendering started. Skipping...");
            return;
        }

        Logger.Log($"[JobId:{jobId}] New render job received!");
        RenderPipelineInfo info = new RenderPipelineInfo
        {
            RenderJob = renderJob,
            ChosenRenderingEncoder = chosenEncoder
        };

        Exception? failure = null;
        using (CancellationTokenSource renderCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            Task ownershipMonitor = StopWhenJobIsTakenAwayAsync(jobId, renderCancellation);
            RenderingStatus?.Invoke(true);
            IDisposable awake = SleepBlocker.Shared.Hold($"rendering job {jobId}");
            try
            {
                await videoRenderer.RenderVideo(info, serverConnection, renderCancellation.Token);
            }
            catch (Exception e)
            {
                failure = e;
            }
            finally
            {
                await renderCancellation.CancelAsync();
                await ownershipMonitor;
                awake.Dispose();
                RenderingStatus?.Invoke(false);
            }
        }

        if (failure is null)
            return;

        if (failure is OperationCanceledException && cancellationToken.IsCancellationRequested)
        {
            await ReturnToQueueAsync(jobId);
            ExceptionDispatchInfo.Throw(failure);
        }

        await ReportFailureAsync(jobId, failure, cancellationToken);
    }

    /// <summary>
    /// The worker was stopped mid-job (exit, restart): hand the job back at once instead of letting the server wait
    /// for missed heartbeats. Best effort, a few seconds at most.
    /// </summary>
    private async Task ReturnToQueueAsync(int jobId)
    {
        Logger.LogWarning($"[JobId:{jobId}] Renderer stopped mid-job. Returning the job to the queue.");
        using CancellationTokenSource timeout = new CancellationTokenSource(ReturnToQueueTimeout);
        try
        {
            await serverConnection.Failure(jobId, RenderFailureReasons.RendererStopped, rerender: true, timeout.Token);
        }
        catch (Exception e)
        {
            Logger.LogWarning($"[JobId:{jobId}] Could not return the job to the queue: {e.Message}");
        }
    }

    private async Task ReportFailureAsync(int jobId, Exception failure, CancellationToken cancellationToken)
    {
        // Also covers the ownership monitor stopping the render: that surfaces as OperationCanceledException.
        JobOwnership ownership = await CheckOwnershipAsync(jobId, cancellationToken);
        if (ownership is JobOwnership.CanceledOnServer or JobOwnership.TakenAway)
        {
            Logger.LogWarning(ownership == JobOwnership.CanceledOnServer
                ? $"[JobId:{jobId}] Render was canceled by the server."
                : $"[JobId:{jobId}] Render stopped: the server took the job away from this renderer.");
            return;
        }

        string reason = failure is RenderJobFailedException jobFailure ? jobFailure.ServerReason : failure.Message;
        Logger.LogError(failure, $"[JobId:{jobId}] Render failed. Reason: {reason}");
        try
        {
            await serverConnection.Failure(jobId, reason, rerender: false, cancellationToken);
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            Logger.LogError(e, $"[JobId:{jobId}] Failed to report render failure to the server.");
        }
    }

    /// <summary>Whether the job is still this renderer's to render.</summary>
    internal enum JobOwnership
    {
        /// <summary>Not complete and assigned to this renderer.</summary>
        Owned,

        /// <summary><c>IsComplete &amp;&amp; !IsSuccess &amp;&amp; FailureReason == "Cancelled"</c> (case-insensitive).</summary>
        CanceledOnServer,

        /// <summary>
        /// Complete for another reason (Stuck), missing, or assigned to another renderer or to none: the server put it
        /// back in the queue after missing heartbeats.
        /// </summary>
        TakenAway,

        /// <summary>The check failed, including an HTTP timeout. Counts as still owned.</summary>
        Unknown
    }

    private async Task<JobOwnership> CheckOwnershipAsync(int jobId, CancellationToken cancellationToken)
    {
        RenderJob? renderJob;
        try
        {
            renderJob = await serverConnection.GetRenderJobInfo(jobId, cancellationToken);
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            Logger.LogWarning($"[JobId:{jobId}] Could not check whether the job is still this renderer's: {e.Message}");
            return JobOwnership.Unknown;
        }

        if (renderJob is { IsComplete: true, IsSuccess: false } &&
            string.Equals(renderJob.FailureReason, "Cancelled", StringComparison.OrdinalIgnoreCase))
            return JobOwnership.CanceledOnServer;

        return renderJob is { IsComplete: false } && renderJob.RenderingBy == serverConnection.RendererId
            ? JobOwnership.Owned
            : JobOwnership.TakenAway;
    }

    /// <summary>
    /// Stops the render when the server cancels the job or takes it away from this renderer. Ends quietly when the
    /// render ends.
    /// </summary>
    private async Task StopWhenJobIsTakenAwayAsync(int jobId, CancellationTokenSource renderCancellation)
    {
        try
        {
            while (!renderCancellation.IsCancellationRequested)
            {
                switch (await CheckOwnershipAsync(jobId, renderCancellation.Token))
                {
                    case JobOwnership.CanceledOnServer:
                        Logger.LogWarning($"[JobId:{jobId}] Server marked render as canceled. Stopping local process...");
                        await renderCancellation.CancelAsync();
                        return;
                    case JobOwnership.TakenAway:
                        Logger.LogWarning($"[JobId:{jobId}] The server took the job away from this renderer. Stopping local process...");
                        await renderCancellation.CancelAsync();
                        return;
                }

                await Task.Delay(CancellationPollInterval, renderCancellation.Token);
            }
        }
        catch (OperationCanceledException)
        {
            Logger.Log($"[JobId:{jobId}] Job ownership monitor stopped.");
        }
    }

    private async Task<bool> CheckForUpdatesIfDueAsync(CancellationToken cancellationToken)
    {
        // An update downloaded during the job that just ended.
        if (automaticUpdateService is { HasPendingUpdate: true })
        {
            Logger.Log("Installing the update downloaded during the last render.");
            return await automaticUpdateService.CheckForUpdatesAsync(cancellationToken);
        }

        if (automaticUpdateService != null &&
            serverConnection.TryConsumeServerUpdateRequest(out string? latestVersion))
        {
            Logger.Log($"Server requested a ClientRenderer update to {latestVersion ?? "the latest version"}. Renderer is idle; checking for the update.");
            _nextUpdateCheckAt = DateTimeOffset.UtcNow + UpdateCheckInterval;
            return await automaticUpdateService.CheckForUpdatesAsync(cancellationToken);
        }

        if ((automaticUpdateService == null && dependencyUpdateAsync == null) ||
            DateTimeOffset.UtcNow < _nextUpdateCheckAt)
            return false;

        _nextUpdateCheckAt = DateTimeOffset.UtcNow + UpdateCheckInterval;
        Logger.Log("Checking for updates before polling for another render job.");
        if (automaticUpdateService != null)
        {
            if (await automaticUpdateService.CheckForUpdatesAsync(cancellationToken))
                return true;
        }

        if (dependencyUpdateAsync != null)
            await dependencyUpdateAsync(cancellationToken);

        return false;
    }
}
