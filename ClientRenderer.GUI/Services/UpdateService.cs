using ClientRenderer.GUI.Services.Localization;
using ClientRenderer.Startup;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace ClientRenderer.GUI.Services
{
    /// <summary>
    /// The GUI's face of <see cref="AppUpdater.Shared"/>: translated log lines, and no update in the middle of a render
    /// (it is downloaded and installed when the job ends).
    /// </summary>
    public sealed class UpdateService
    {
        public static UpdateService Instance { get; } = new();

        private readonly LocalizationService _localizer = App.Localizer;

        private UpdateService()
        {
            AppUpdater.Shared.BusyChanged += busy => CheckingStateChanged?.Invoke(busy);
        }

        public bool IsCheckingForUpdates => AppUpdater.Shared.IsBusy;

        public event Action<bool>? CheckingStateChanged;

        public Task<AppUpdateResult> CheckForUpdatesAsync(bool silentIfUpToDate, string[]? restartArgs = null,
            CancellationToken cancellationToken = default)
        {
            AppUpdateMessages messages = new AppUpdateMessages(
                Checking: _localizer["Updates.Checking"],
                NotInstalled: _localizer["Updates.SkipNotInstalled"],
                NoUpdates: silentIfUpToDate ? string.Empty : _localizer["Updates.NoUpdates"],
                Found: _localizer["Updates.Found"],
                Restarting: _localizer["Updates.DownloadedRestarting"],
                Deferred: _localizer["Updates.Deferred"],
                Failed: _localizer["Updates.Failed"]);

            bool applyNow = !RendererService.Instance.IsRenderingRightNow;
            return AppUpdater.Shared.CheckAsync(applyNow, restartArgs, messages, cancellationToken);
        }
    }
}
