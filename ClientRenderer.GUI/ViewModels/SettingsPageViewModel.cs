using Avalonia.Media;
using ClientRenderer.GUI.Configuration;
using ClientRenderer.GUI.Services;
using ClientRenderer.GUI.Services.Localization;
using ClientRenderer.Logging;
using ClientRenderer.Startup;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace ClientRenderer.GUI.ViewModels
{
    public partial class SettingsPageViewModel : ViewModelBase
    {
        private static readonly IBrush ErrorColor = new SolidColorBrush(Color.FromRgb(220, 20, 60));
        private static readonly IBrush SuccessColor = new SolidColorBrush(Color.FromRgb(76, 187, 23));
        private readonly StartupLaunchService _startupLaunchService = new();
        private readonly AppSettingsProvider _settingsProvider = App.SettingsProvider;
        private readonly LocalizationService _localizer = App.Localizer;
        private bool _isApplyingStartupSetting;
        private bool _isLoadingSettings;

        public SettingsPageViewModel()
        {
            SupportedLanguages = _localizer.SupportedLanguages;
            LoadSettings();
            InitializeRunOnSystemStartupStatus();
            UpdateBlockSleepStatus(BlockSleep && KeepAwakeSetting.Apply(BlockSleep));
            _localizer.LanguageChanged += (_, _) => RefreshLocalizedState();
            _ = RefreshDownloadsSizeAsync();
        }

        public IReadOnlyList<SupportedLanguage> SupportedLanguages { get; }

        [ObservableProperty]
        private SupportedLanguage? _selectedLanguage;

        [ObservableProperty]
        private bool _runOnSystemStartup;

        [ObservableProperty]
        private string _startupSettingStatus = string.Empty;

        [ObservableProperty]
        private IBrush _startupSettingStatusColor = ErrorColor;

        [ObservableProperty]
        private bool _startupSettingSupported;

        [ObservableProperty]
        private bool _minimizeInsteadOfClosing;

        [ObservableProperty]
        private bool _blockSleep;

        [ObservableProperty]
        private string _blockSleepStatus = string.Empty;

        public bool BlockSleepSupported => KeepAwakeSetting.IsSupported;

        [ObservableProperty]
        private string _downloadsStatus = string.Empty;

        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(CleanDownloadsCommand))]
        private bool _isCleaningDownloads;

        private long _downloadsBytes;

        private void LoadSettings()
        {
            _isLoadingSettings = true;

            var settings = _settingsProvider.Current;
            RunOnSystemStartup = settings.RunOnSystemStartup;
            MinimizeInsteadOfClosing = settings.MinimizeInsteadOfClosing;
            BlockSleep = settings.BlockSleep;
            SelectedLanguage = SupportedLanguages.FirstOrDefault(x => x.Code == settings.Language) ?? SupportedLanguages.First();

            _isLoadingSettings = false;
        }

        private void InitializeRunOnSystemStartupStatus()
        {
            StartupSettingSupported = _startupLaunchService.IsSupported;

            if (!StartupSettingSupported)
            {
                Logger.LogWarning("Run on system startup is not supported on this platform.");
                StartupSettingStatus = _localizer["Settings.RunOnStartup.Unsupported"];
                StartupSettingStatusColor = ErrorColor;
                return;
            }

            var actualState = _startupLaunchService.IsEnabled();
            if (actualState != RunOnSystemStartup)
            {
                _isApplyingStartupSetting = true;
                Logger.Log($"Synchronizing run on system startup setting. Desired: {RunOnSystemStartup}, actual: {actualState}.");
                _startupLaunchService.SetEnabled(RunOnSystemStartup);
                _isApplyingStartupSetting = false;
            }

            UpdateStartupStatus(RunOnSystemStartup);
        }

        partial void OnSelectedLanguageChanged(SupportedLanguage? value)
        {
            if (_isLoadingSettings || value is null)
                return;

            _settingsProvider.Update(settings => settings.Language = value.Code);
            _localizer.SetLanguage(value.Code);
        }

        partial void OnRunOnSystemStartupChanged(bool value)
        {
            if (_isLoadingSettings)
                return;

            _settingsProvider.Update(settings => settings.RunOnSystemStartup = value);

            if (_isApplyingStartupSetting || !StartupSettingSupported)
                return;

            try
            {
                _isApplyingStartupSetting = true;
                _startupLaunchService.SetEnabled(value);
                Logger.Log($"Run on system startup was {(value ? "enabled" : "disabled")}.");
                UpdateStartupStatus(value);
            }
            catch (System.Exception ex)
            {
                Logger.LogError(ex, $"Failed to {(value ? "enable" : "disable")} run on system startup.");
                _settingsProvider.Update(settings => settings.RunOnSystemStartup = !value);
                RunOnSystemStartup = !value;
                StartupSettingStatus = string.Format(_localizer["Settings.RunOnStartup.Failed"], ex.Message);
                StartupSettingStatusColor = ErrorColor;
            }
            finally
            {
                _isApplyingStartupSetting = false;
            }
        }

        partial void OnMinimizeInsteadOfClosingChanged(bool value)
        {
            if (_isLoadingSettings)
                return;

            _settingsProvider.Update(settings => settings.MinimizeInsteadOfClosing = value);
        }

        partial void OnBlockSleepChanged(bool value)
        {
            if (_isLoadingSettings)
                return;

            _settingsProvider.Update(settings => settings.BlockSleep = value);
            bool blocked = KeepAwakeSetting.Apply(value);
            UpdateBlockSleepStatus(value && blocked);
        }

        /// <param name="blocked">The setting is on and sleep is really blocked.</param>
        private void UpdateBlockSleepStatus(bool blocked)
        {
            BlockSleepStatus = BlockSleep && !blocked ? _localizer["Settings.BlockSleep.Unsupported"] : string.Empty;
        }

        private bool CanCleanDownloads() => !IsCleaningDownloads;

        [RelayCommand(CanExecute = nameof(CanCleanDownloads))]
        private async Task CleanDownloads()
        {
            // The running job reads its replay and archives from downloads.
            if (RendererService.Instance.IsRenderingRightNow)
            {
                DownloadsStatus = _localizer["Settings.Downloads.Rendering"];
                return;
            }

            IsCleaningDownloads = true;
            try
            {
                DownloadsCleanupResult result = await Task.Run(DownloadsCleanup.Clean);
                await RefreshDownloadsSizeAsync();
                DownloadsStatus = result.SkippedFiles == 0
                    ? string.Format(_localizer["Settings.Downloads.Cleaned"], FormatSize(result.FreedBytes))
                    : string.Format(_localizer["Settings.Downloads.CleanedSkipped"], FormatSize(result.FreedBytes), result.SkippedFiles);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "Failed to clean the downloads folder.");
                DownloadsStatus = string.Format(_localizer["Settings.Downloads.Failed"], ex.Message);
            }
            finally
            {
                IsCleaningDownloads = false;
            }
        }

        public string DownloadsSize => string.Format(_localizer["Settings.Downloads.Size"], FormatSize(_downloadsBytes));

        private async Task RefreshDownloadsSizeAsync()
        {
            try
            {
                _downloadsBytes = await Task.Run(DownloadsCleanup.Size);
            }
            catch (Exception ex)
            {
                Logger.LogWarning($"Could not measure the downloads folder: {ex.Message}");
            }

            OnPropertyChanged(nameof(DownloadsSize));
        }

        private static string FormatSize(long bytes) => bytes >= 1024L * 1024 * 1024
            ? $"{bytes / 1024.0 / 1024 / 1024:0.00} GB"
            : $"{bytes / 1024.0 / 1024:0.0} MB";

        private void RefreshLocalizedState()
        {
            UpdateBlockSleepStatus(global::ClientRenderer.Helpers.SleepBlocker.Shared.IsActive);
            OnPropertyChanged(nameof(DownloadsSize));

            if (!StartupSettingSupported)
            {
                StartupSettingStatus = _localizer["Settings.RunOnStartup.Unsupported"];
                StartupSettingStatusColor = ErrorColor;
                return;
            }

            UpdateStartupStatus(RunOnSystemStartup);
        }

        private void UpdateStartupStatus(bool isEnabled)
        {
            StartupSettingStatus = isEnabled
                ? _localizer["Settings.RunOnStartup.Enabled"]
                : _localizer["Settings.RunOnStartup.Disabled"];
            StartupSettingStatusColor = isEnabled ? SuccessColor : ErrorColor;
        }
    }
}
