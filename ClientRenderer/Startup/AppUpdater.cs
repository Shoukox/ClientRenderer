using ClientRenderer.Abstractions;
using ClientRenderer.Logging;
using Velopack;
using Velopack.Sources;

namespace ClientRenderer.Startup;

public enum AppUpdateResult
{
    /// <summary>Another check is running in this process.</summary>
    Busy,
    NoUpdates,

    /// <summary>Downloaded during a render; the worker installs it when the job ends.</summary>
    Deferred,

    /// <summary>The app restarts into the new version.</summary>
    Applied,

    /// <summary>Not installed through Velopack (<c>dotnet run</c>, unpacked builds): nothing to update.</summary>
    NotInstalled,
    Failed
}

/// <summary>Log lines of an update check; the GUI passes translated ones. <c>{0}</c> is the version or the error.</summary>
public sealed record AppUpdateMessages(
    string Checking = "Searching for updates...",
    string NotInstalled = "Skipping update check because the application was not installed with Velopack.",
    string NoUpdates = "No updates available.",
    string Found = "Found new update: {0}",
    string Restarting = "Update downloaded, restarting...",
    string Deferred = "Update {0} downloaded. It will be installed when the current render ends.",
    string Failed = "Failed to check for updates: {0}");

/// <summary>An update found by <see cref="IAppUpdateSource"/>; <paramref name="Handle"/> belongs to the source.</summary>
internal sealed record AvailableUpdate(string Version, object Handle);

/// <summary>Where updates come from: Velopack in the app, a fake in tests.</summary>
internal interface IAppUpdateSource
{
    bool IsInstalled { get; }
    Task<AvailableUpdate?> FindAsync();
    Task DownloadAsync(AvailableUpdate update, CancellationToken cancellationToken);

    /// <summary>Starts the new version with <paramref name="restartArgs"/> and exits this process.</summary>
    void ApplyAndRestart(AvailableUpdate update, string[] restartArgs);
}

/// <summary>
/// Updates of ClientRenderer itself (GUI and CLI alike), one check at a time per process. An update found during a
/// render is downloaded and installed by <see cref="RenderWorker"/> when the job ends: updates never interrupt a job.
/// </summary>
public sealed class AppUpdater : IAutomaticUpdateService
{
    private const string RepositoryUrl = "https://github.com/Shoukox/ClientRenderer";

    /// <summary>The updater of this process: every host and the worker use it, so checks never overlap.</summary>
    public static AppUpdater Shared { get; } = new(new VelopackUpdateSource());

    private readonly IAppUpdateSource _source;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile AvailableUpdate? _pending;
    private int _busy;

    internal AppUpdater(IAppUpdateSource source)
    {
        _source = source;
    }

    public bool IsBusy => Volatile.Read(ref _busy) == 1;

    /// <summary>True while a deferred update waits for the current render to end.</summary>
    public bool HasPendingUpdate => _pending != null;

    public event Action<bool>? BusyChanged;

    /// <param name="applyNow">False during a render: the update is only downloaded (<see cref="AppUpdateResult.Deferred"/>).</param>
    /// <param name="restartArgs">Arguments for the restarted app; the current ones when null.</param>
    public async Task<AppUpdateResult> CheckAsync(bool applyNow, string[]? restartArgs = null, AppUpdateMessages? messages = null,
        CancellationToken cancellationToken = default)
    {
        messages ??= new AppUpdateMessages();
        if (!await _gate.WaitAsync(0, cancellationToken))
            return AppUpdateResult.Busy;

        SetBusy(true);
        try
        {
            Logger.Log(messages.Checking);
            if (!_source.IsInstalled)
            {
                Logger.Log(messages.NotInstalled);
                return AppUpdateResult.NotInstalled;
            }

            AvailableUpdate? update = _pending;
            if (update == null)
            {
                update = await _source.FindAsync();
                if (update == null)
                {
                    if (messages.NoUpdates.Length > 0)
                        Logger.Log(messages.NoUpdates);
                    return AppUpdateResult.NoUpdates;
                }

                Logger.Log(string.Format(messages.Found, update.Version));
                await _source.DownloadAsync(update, cancellationToken);
            }

            if (!applyNow)
            {
                _pending = update;
                Logger.Log(string.Format(messages.Deferred, update.Version));
                return AppUpdateResult.Deferred;
            }

            Logger.Log(messages.Restarting);
            _source.ApplyAndRestart(update, restartArgs ?? Environment.GetCommandLineArgs().Skip(1).ToArray());
            return AppUpdateResult.Applied;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Logger.LogWarning(string.Format(messages.Failed, "Canceled."));
            return AppUpdateResult.Failed;
        }
        catch (Exception ex)
        {
            // A pending update that fails to install is dropped; the next regular check finds it again.
            if (applyNow)
                _pending = null;

            Logger.LogError(ex, string.Format(messages.Failed, ex.Message));
            return AppUpdateResult.Failed;
        }
        finally
        {
            SetBusy(false);
            _gate.Release();
        }
    }

    /// <summary>For the worker between jobs and for hosts at startup: installs any update now.</summary>
    public async Task<bool> CheckForUpdatesAsync(CancellationToken cancellationToken = default) =>
        await CheckAsync(applyNow: true, cancellationToken: cancellationToken) == AppUpdateResult.Applied;

    private void SetBusy(bool busy)
    {
        Interlocked.Exchange(ref _busy, busy ? 1 : 0);
        BusyChanged?.Invoke(busy);
    }

    private sealed class VelopackUpdateSource : IAppUpdateSource
    {
        private readonly Lazy<UpdateManager> _manager =
            new(() => new UpdateManager(new GithubSource(RepositoryUrl, accessToken: null, prerelease: false)));

        public bool IsInstalled => _manager.Value.IsInstalled;

        public async Task<AvailableUpdate?> FindAsync()
        {
            UpdateInfo? info = await _manager.Value.CheckForUpdatesAsync().ConfigureAwait(false);
            return info == null ? null : new AvailableUpdate(info.TargetFullRelease.Version.ToString(), info);
        }

        public Task DownloadAsync(AvailableUpdate update, CancellationToken cancellationToken) =>
            _manager.Value.DownloadUpdatesAsync((UpdateInfo)update.Handle, cancelToken: cancellationToken);

        public void ApplyAndRestart(AvailableUpdate update, string[] restartArgs) =>
            _manager.Value.ApplyUpdatesAndRestart((UpdateInfo)update.Handle, restartArgs);
    }
}
