using ClientRenderer.Startup;

namespace ClientRenderer.Tests;

/// <summary>Updates of the app itself against a fake update source.</summary>
public class AppUpdaterTests
{
    private readonly FakeSource _source = new();

    [Fact]
    public async Task AnUpdateFoundWhileIdleIsInstalledAtOnce()
    {
        _source.Available = new AvailableUpdate("2.1.0", "handle");

        AppUpdateResult result = await new AppUpdater(_source).CheckAsync(applyNow: true, ["--startup"]);

        Assert.Equal(AppUpdateResult.Applied, result);
        Assert.Equal(["2.1.0"], _source.Applied);
        Assert.Equal(["--startup"], _source.RestartArgs);
    }

    [Fact]
    public async Task AnUpdateFoundDuringARenderWaitsForTheJobToEnd()
    {
        _source.Available = new AvailableUpdate("2.1.0", "handle");
        var updater = new AppUpdater(_source);

        Assert.Equal(AppUpdateResult.Deferred, await updater.CheckAsync(applyNow: false));
        Assert.True(updater.HasPendingUpdate);
        Assert.Empty(_source.Applied);

        _source.Available = null; // installs the downloaded one without looking again
        Assert.True(await updater.CheckForUpdatesAsync());
        Assert.Equal(["2.1.0"], _source.Applied);
        Assert.Equal(1, _source.Downloads);
    }

    [Fact]
    public async Task ASecondCheckWhileOneRunsIsBusy()
    {
        var release = new TaskCompletionSource();
        _source.Available = new AvailableUpdate("2.1.0", "handle");
        _source.OnDownload = release.Task;
        var updater = new AppUpdater(_source);

        Task<AppUpdateResult> first = updater.CheckAsync(applyNow: false);
        Assert.True(updater.IsBusy);
        Assert.Equal(AppUpdateResult.Busy, await updater.CheckAsync(applyNow: true));

        release.SetResult();
        Assert.Equal(AppUpdateResult.Deferred, await first);
        Assert.False(updater.IsBusy);
    }

    [Fact]
    public async Task WithoutVelopackNothingIsChecked()
    {
        _source.IsInstalled = false;

        Assert.Equal(AppUpdateResult.NotInstalled, await new AppUpdater(_source).CheckAsync(applyNow: true));
        Assert.Equal(0, _source.Finds);
    }

    [Fact]
    public async Task APendingUpdateThatFailsToInstallIsDropped()
    {
        _source.Available = new AvailableUpdate("2.1.0", "handle");
        var updater = new AppUpdater(_source);
        await updater.CheckAsync(applyNow: false);
        _source.ApplyThrows = true;

        Assert.False(await updater.CheckForUpdatesAsync());
        Assert.False(updater.HasPendingUpdate);
    }

    private sealed class FakeSource : IAppUpdateSource
    {
        public bool IsInstalled { get; set; } = true;
        public AvailableUpdate? Available { get; set; }
        public Task OnDownload { get; set; } = Task.CompletedTask;
        public bool ApplyThrows { get; set; }
        public int Finds { get; private set; }
        public int Downloads { get; private set; }
        public List<string> Applied { get; } = [];
        public string[] RestartArgs { get; private set; } = [];

        public Task<AvailableUpdate?> FindAsync()
        {
            Finds++;
            return Task.FromResult(Available);
        }

        public async Task DownloadAsync(AvailableUpdate update, CancellationToken cancellationToken)
        {
            Downloads++;
            await OnDownload;
        }

        public void ApplyAndRestart(AvailableUpdate update, string[] restartArgs)
        {
            if (ApplyThrows)
                throw new IOException("update package is broken");

            Applied.Add(update.Version);
            RestartArgs = restartArgs;
        }
    }
}
