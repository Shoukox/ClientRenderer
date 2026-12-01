using ClientRenderer.Abstractions;
using ClientRenderer.Models;
using ClientRenderer.RenderPipeline;
using ClientRenderer.Startup;

namespace ClientRenderer.Tests;

/// <summary>How a job ends: the worker is the only place that tells the server a job failed.</summary>
public class RenderWorkerTests
{
    private readonly FakeServer _server = new();

    [Fact]
    public async Task ASuccessfulRenderReportsNoFailure()
    {
        await RunOneJob(renderer: (_, _) => Task.CompletedTask);

        Assert.Empty(_server.Failures);
        Assert.Equal(1, _server.RenderedJobs);
    }

    [Fact]
    public async Task AStageFailureIsReportedOnceWithItsReason()
    {
        await RunOneJob(renderer: (_, _) =>
            throw new RenderJobFailedException(RenderFailureReasons.BeatmapNotFound, "No mirror has it."));

        Assert.Equal([(1, RenderFailureReasons.BeatmapNotFound, false)], _server.Failures);
    }

    [Fact]
    public async Task AnUnexpectedErrorIsReportedWithItsMessage()
    {
        await RunOneJob(renderer: (_, _) => throw new IOException("Disk is full."));

        Assert.Equal([(1, "Disk is full.", false)], _server.Failures);
    }

    [Fact]
    public async Task AnHttpTimeoutIsAFailureNotACancellation()
    {
        await RunOneJob(renderer: (_, _) => throw new TaskCanceledException("The request timed out."));

        Assert.Equal([(1, "The request timed out.", false)], _server.Failures);
    }

    [Fact]
    public async Task AJobCanceledOnTheServerIsStoppedAndNotReported()
    {
        await RunOneJob(renderer: async (_, token) =>
        {
            _server.CancelJob();
            await Task.Delay(Timeout.Infinite, token);
        });

        Assert.Empty(_server.Failures);
    }

    [Fact]
    public async Task AFailureAfterTheServerCanceledTheJobIsNotReported()
    {
        await RunOneJob(renderer: (_, _) =>
        {
            _server.CancelJob();
            throw new IOException("Process was killed.");
        });

        Assert.Empty(_server.Failures);
    }

    [Fact]
    public async Task AJobCanceledBeforeItStartsIsNotRendered()
    {
        _server.CancelJob();

        await RunOneJob(renderer: (_, _) => Task.CompletedTask);

        Assert.Equal(0, _server.RenderedJobs);
        Assert.Empty(_server.Failures);
    }

    [Fact]
    public async Task AJobTakenAwayByTheServerIsStoppedAndNotReported()
    {
        await RunOneJob(renderer: async (_, token) =>
        {
            _server.TakeJobAway();
            await Task.Delay(Timeout.Infinite, token);
        });

        Assert.Empty(_server.Failures);
    }

    [Fact]
    public async Task AJobTakenAwayBeforeItStartsIsNotRendered()
    {
        _server.TakeJobAway();

        await RunOneJob(renderer: (_, _) => Task.CompletedTask);

        Assert.Equal(0, _server.RenderedJobs);
        Assert.Empty(_server.Failures);
    }

    [Fact]
    public async Task AFailedReportDoesNotStopTheWorker()
    {
        _server.FailureThrows = true;
        _server.Jobs.Enqueue(new RenderJob { JobId = 2 });

        await RunOneJob(renderer: (_, _) => throw new IOException("boom"));

        Assert.Equal(2, _server.RenderedJobs);
    }

    [Fact]
    public async Task StoppingTheWorkerMidRenderReturnsTheJobToTheQueue()
    {
        using var stop = new CancellationTokenSource();
        _server.Jobs.Enqueue(new RenderJob { JobId = 1 });
        var worker = new RenderWorker(new FakeRenderer(_server, async (_, token) =>
        {
            await stop.CancelAsync();
            await Task.Delay(Timeout.Infinite, token);
        }), _server, "libx264");

        await worker.RunAsync(stop.Token).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal([(1, RenderFailureReasons.RendererStopped, true)], _server.Failures);
    }

    [Fact]
    public async Task AnUpdateDownloadedDuringTheJobIsInstalledWhenItEnds()
    {
        var updater = new FakeUpdater();

        await RunOneJob(renderer: (_, _) =>
        {
            updater.HasPendingUpdate = true;
            return Task.CompletedTask;
        }, updater);

        Assert.Equal(1, updater.Installs);
    }

    /// <summary>Runs the worker until the queue (job 1 plus anything queued before) is empty.</summary>
    private async Task RunOneJob(Func<RenderPipelineInfo, CancellationToken, Task> renderer, IAutomaticUpdateService? updater = null)
    {
        using var stop = new CancellationTokenSource();
        _server.Jobs = new Queue<RenderJob>([new RenderJob { JobId = 1 }, .. _server.Jobs]);
        _server.OnQueueEmpty = stop.Cancel;
        var worker = new RenderWorker(new FakeRenderer(_server, renderer), _server, "libx264", updater)
        {
            CancellationPollInterval = TimeSpan.FromMilliseconds(20)
        };

        await worker.RunAsync(stop.Token).WaitAsync(TimeSpan.FromSeconds(10));
    }

    private sealed class FakeRenderer(FakeServer server, Func<RenderPipelineInfo, CancellationToken, Task> render) : IVideoRenderer
    {
        public async Task RenderVideo(RenderPipelineInfo info, IServerConnection serverConnection, CancellationToken cancellationToken)
        {
            server.RenderedJobs++;
            await render(info, cancellationToken);
        }
    }

    private sealed class FakeUpdater : IAutomaticUpdateService
    {
        public bool HasPendingUpdate { get; set; }
        public int Installs { get; private set; }

        public Task<bool> CheckForUpdatesAsync(CancellationToken cancellationToken = default)
        {
            if (HasPendingUpdate)
                Installs++;

            HasPendingUpdate = false;
            return Task.FromResult(false);
        }
    }

    private sealed class FakeServer : IServerConnection
    {
        private volatile bool _canceled;
        private volatile bool _takenAway;

        public int RendererId => 7;
        public Queue<RenderJob> Jobs { get; set; } = new();
        public Action OnQueueEmpty { get; set; } = () => { };
        public List<(int JobId, string Reason, bool Rerender)> Failures { get; } = [];
        public bool FailureThrows { get; set; }
        public int RenderedJobs { get; set; }

        public void CancelJob() => _canceled = true;

        /// <summary>The server put the job back in the queue, as after missed heartbeats.</summary>
        public void TakeJobAway() => _takenAway = true;

        public Task<RenderJob?> GetNextRenderJob(CancellationToken cancellationToken)
        {
            if (Jobs.TryDequeue(out RenderJob? job))
                return Task.FromResult<RenderJob?>(job);

            OnQueueEmpty();
            return Task.FromResult<RenderJob?>(null);
        }

        public Task<RenderJob?> GetRenderJobInfo(int jobId, CancellationToken cancellationToken) => Task.FromResult<RenderJob?>(
            _canceled ? new RenderJob { JobId = jobId, IsComplete = true, IsSuccess = false, FailureReason = "Cancelled", RenderingBy = RendererId }
            : _takenAway ? new RenderJob { JobId = jobId, RenderingBy = -1 }
            : new RenderJob { JobId = jobId, RenderingBy = RendererId });

        public Task Failure(int jobId, string reason, bool rerender, CancellationToken cancellationToken)
        {
            lock (Failures)
                Failures.Add((jobId, reason, rerender));

            return FailureThrows ? Task.FromException(new HttpRequestException("server is down")) : Task.CompletedTask;
        }

        public Task<bool> InitializeToken(CancellationToken cancellationToken) => Task.FromResult(true);

        public bool TryConsumeServerUpdateRequest(out string? latestVersion)
        {
            latestVersion = null;
            return false;
        }

        public Task<byte[]> DownloadReplay(int jobId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<byte[]> DownloadSkin(string skinFileNameHex, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task ReportRenderingProgress(int jobId, double progress, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task FinishRendering(int jobId, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task SetRenderJobMetadata(RenderJob renderJob, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task PostVideo(string videoPath, int jobId, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task UploadThumbnail(string thumbnailPath, int jobId, CancellationToken cancellationToken) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
