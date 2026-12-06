using ClientRenderer.Startup;
using Avalonia.Media;
using Avalonia.Threading;
using ClientRenderer.GUI.Configuration;
using ClientRenderer.GUI.Helpers;
using ClientRenderer.GUI.Services;
using ClientRenderer.GUI.Services.Localization;
using ClientRenderer.Logging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace ClientRenderer.GUI.ViewModels
{
    public partial class StatusPageViewModel : ViewModelBase
    {
        public static StatusPageViewModel Instance { get; } = new();

        private readonly LocalizationService _localizer = App.Localizer;
        private readonly RendererService _rendererService = RendererService.Instance;
        private readonly UpdateService _updateService = UpdateService.Instance;

        /// <summary>How long the restart button waits for the renderer to connect before showing it as still starting.</summary>
        private static readonly TimeSpan RendererStartTimeout = TimeSpan.FromSeconds(30);

        private SettingsFileWatcher? _settingsFileWatcher;
        private CancellationTokenSource? _restartFeedbackCts;
        private CancellationTokenSource? _updateFeedbackCts;

        [ObservableProperty]
        private string _title = string.Empty;

        [ObservableProperty]
        private string _serverStatusLabel = string.Empty;

        [ObservableProperty]
        private string _heartbeatFailuresLabel = string.Empty;

        [ObservableProperty]
        private bool _isServerOnline;

        [ObservableProperty]
        private bool _isFailed;

        [ObservableProperty]
        private bool _isStarting;

        [ObservableProperty]
        private bool _isRestarting;

        [ObservableProperty]
        private bool _isCheckingForUpdates;

        [ObservableProperty]
        private string _restartFeedbackIcon = string.Empty;

        [ObservableProperty]
        private IBrush _restartFeedbackBrush = Brushes.Transparent;

        [ObservableProperty]
        private string _updateFeedbackIcon = string.Empty;

        [ObservableProperty]
        private IBrush _updateFeedbackBrush = Brushes.Transparent;

        [ObservableProperty]
        private string _appVersion = AppBuildInfo.DisplayText;

        public IBrush ServerStatusBrush => IsStarting
            ? Brushes.Goldenrod
            : IsServerOnline ? Brushes.LimeGreen : Brushes.IndianRed;

        public bool CanRunStatusActions => !IsRestarting && !IsCheckingForUpdates;

        public StatusPageViewModel()
        {
            UpdateLocalizedText();
            applyStatus(_rendererService.Status);
            IsCheckingForUpdates = _updateService.IsCheckingForUpdates;

            _localizer.LanguageChanged += (_, _) => UpdateLocalizedText();
            _rendererService.StatusChanged += OnRendererStatusChanged;
            _updateService.CheckingStateChanged += OnUpdateCheckingStateChanged;
        }

        partial void OnIsRestartingChanged(bool value) => OnPropertyChanged(nameof(CanRunStatusActions));
        partial void OnIsCheckingForUpdatesChanged(bool value) => OnPropertyChanged(nameof(CanRunStatusActions));

        private void UpdateLocalizedText()
        {
            Title = _localizer["Page.Status.Title"];
            updateStatusLabels(_rendererService.Status);
        }

        private void OnRendererStatusChanged(RendererStatusSnapshot status)
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                applyStatus(status);
                return;
            }

            Dispatcher.UIThread.Post(() => applyStatus(status));
        }

        private void OnUpdateCheckingStateChanged(bool isChecking)
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                IsCheckingForUpdates = isChecking;
                return;
            }

            Dispatcher.UIThread.Post(() => IsCheckingForUpdates = isChecking);
        }

        private void applyStatus(RendererStatusSnapshot status)
        {
            IsStarting = status.State == RendererServiceState.Starting;
            IsServerOnline = status.State == RendererServiceState.Online;
            updateStatusLabels(status);
            OnPropertyChanged(nameof(ServerStatusBrush));
        }

        private void updateStatusLabels(RendererStatusSnapshot status)
        {
            ServerStatusLabel = status.State switch
            {
                RendererServiceState.Starting => _localizer["Page.Status.State.Starting"],
                RendererServiceState.Online => _localizer["Page.Status.State.Online"],
                RendererServiceState.Failed => _localizer["Page.Status.State.Failed"],
                _ => _localizer["Page.Status.State.Offline"]
            };
            IsFailed = status.State == RendererServiceState.Failed;

            HeartbeatFailuresLabel = string.Format(
                CultureInfo.CurrentCulture,
                _localizer["Page.Status.HeartbeatFailures"],
                status.State == RendererServiceState.Offline ? status.ConsecutiveHeartbeatFailures : 0);
        }

        [RelayCommand]
        private async Task RestartRendererService()
        {
            if (IsRestarting || IsCheckingForUpdates)
                return;

            if (!await RenderInterruption.ConfirmAsync())
                return;

            IsRestarting = true;
            clearRestartFeedback();

            try
            {
                ConsolePageViewModel.Instance.Clear();
                Logger.Log("Renderer service restart requested from status page.");
                RendererServiceState state = await _rendererService.RestartAsync(RendererStartTimeout);

                // Still starting: the server is unreachable or the backends are downloading. The status above follows it.
                await (state switch
                {
                    RendererServiceState.Online => showRestartFeedbackAsync("✓", Brushes.LimeGreen),
                    RendererServiceState.Starting => showRestartFeedbackAsync("…", Brushes.Goldenrod),
                    _ => showRestartFeedbackAsync("✕", Brushes.IndianRed)
                });
            }
            catch (Exception ex)
            {
                // Rethrowing from a command would crash the app.
                Logger.LogError(ex, "Renderer service restart failed.");
                await showRestartFeedbackAsync("✕", Brushes.IndianRed);
            }
            finally
            {
                IsRestarting = false;
            }
        }

        [RelayCommand]
        private async Task CheckForUpdates()
        {
            if (IsRestarting || IsCheckingForUpdates)
                return;

            clearUpdateFeedback();
            Logger.Log("Manual update check requested from status page.");
            var result = await _updateService.CheckForUpdatesAsync(silentIfUpToDate: false);

            switch (result)
            {
                case AppUpdateResult.NoUpdates:
                case AppUpdateResult.NotInstalled:
                case AppUpdateResult.Deferred:
                    await showUpdateFeedbackAsync("i", Brushes.Goldenrod);
                    break;
                case AppUpdateResult.Failed:
                    await showUpdateFeedbackAsync("✕", Brushes.IndianRed);
                    break;
                case AppUpdateResult.Busy:
                    await showUpdateFeedbackAsync("…", Brushes.Goldenrod);
                    break;
            }
        }

        [RelayCommand]
        private void OpenSettingsFolder()
        {
            string directory = AppStoragePaths.GetSettingsDirectory();
            Directory.CreateDirectory(directory);
            Logger.Log($"Opening settings folder: {directory}");
            ShellOpener.TryOpen(directory);
        }

        /// <summary>Opens the GUI's <c>settings.json</c>; once it is saved with new values the app restarts to apply them.</summary>
        [RelayCommand]
        private void OpenClientRendererSettings()
        {
            try
            {
                // The file exists and holds every field, including the defaults.
                App.SettingsProvider.Save();
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "Failed to save settings before opening the client settings file.");
                return;
            }

            try
            {
                _settingsFileWatcher ??= new SettingsFileWatcher(App.SettingsProvider, ApplicationRestartHelper.RestartApplicationAsync);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "Could not watch the settings file. Restart the application after editing it.");
            }

            Logger.Log($"Opening client settings file: {App.SettingsProvider.FilePath}. Save it to apply the changes.");
            ShellOpener.TryOpen(App.SettingsProvider.FilePath);
        }

        [RelayCommand]
        private async Task RestartApplication()
        {
            Logger.Log("Application restart requested from status page.");
            await ApplicationRestartHelper.RestartApplicationAsync();
        }

        [RelayCommand]
        private void OpenLogsFolder()
        {
            string directory = AppStoragePaths.GetLogsDirectory();
            Directory.CreateDirectory(directory);
            Logger.Log($"Opening logs folder: {directory}");
            ShellOpener.TryOpen(directory);
        }

        private void clearRestartFeedback()
        {
            _restartFeedbackCts?.Cancel();
            RestartFeedbackIcon = string.Empty;
            RestartFeedbackBrush = Brushes.Transparent;
        }

        private void clearUpdateFeedback()
        {
            _updateFeedbackCts?.Cancel();
            UpdateFeedbackIcon = string.Empty;
            UpdateFeedbackBrush = Brushes.Transparent;
        }

        private async Task showRestartFeedbackAsync(string icon, IBrush brush)
        {
            _restartFeedbackCts?.Cancel();
            _restartFeedbackCts = new CancellationTokenSource();
            var token = _restartFeedbackCts.Token;

            RestartFeedbackIcon = icon;
            RestartFeedbackBrush = brush;

            try
            {
                await Task.Delay(2500, token);
                if (!token.IsCancellationRequested)
                    clearRestartFeedback();
            }
            catch (TaskCanceledException)
            {
            }
        }

        private async Task showUpdateFeedbackAsync(string icon, IBrush brush)
        {
            _updateFeedbackCts?.Cancel();
            _updateFeedbackCts = new CancellationTokenSource();
            var token = _updateFeedbackCts.Token;

            UpdateFeedbackIcon = icon;
            UpdateFeedbackBrush = brush;

            try
            {
                await Task.Delay(2500, token);
                if (!token.IsCancellationRequested)
                    clearUpdateFeedback();
            }
            catch (TaskCanceledException)
            {
            }
        }
    }
}
