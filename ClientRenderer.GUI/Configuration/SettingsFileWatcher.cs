using Avalonia.Threading;
using ClientRenderer.Logging;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace ClientRenderer.GUI.Configuration
{
    /// <summary>
    /// Applies <c>settings.json</c> when it is saved from outside the app. <c>DefaultEncoder</c> and <c>ServerUrl</c>
    /// have no field on the settings page, and the renderer reads them only at start, so a saved change with new values
    /// is adopted and the app restarts. We cannot wait for the editor to close instead: the shell hands the file to an
    /// opener (<c>xdg-open</c>, a packaged Notepad) that returns at once.
    /// </summary>
    public sealed class SettingsFileWatcher : IDisposable
    {
        /// <summary>Editors save in several steps (temp file, rename, write); act once they are done.</summary>
        private static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(1);

        private readonly AppSettingsProvider _provider;
        private readonly Func<Task> _applyChanges;
        private readonly FileSystemWatcher _watcher;
        private CancellationTokenSource? _pendingCheck;

        public SettingsFileWatcher(AppSettingsProvider provider, Func<Task> applyChanges)
        {
            _provider = provider;
            _applyChanges = applyChanges;
            _watcher = new FileSystemWatcher(Path.GetDirectoryName(provider.FilePath)!, Path.GetFileName(provider.FilePath))
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.CreationTime
            };
            _watcher.Changed += OnFileEvent;
            _watcher.Created += OnFileEvent;
            _watcher.Renamed += OnFileEvent;
            _watcher.EnableRaisingEvents = true;
        }

        private void OnFileEvent(object sender, FileSystemEventArgs e)
        {
            CancellationTokenSource check = new();
            Interlocked.Exchange(ref _pendingCheck, check)?.Cancel();
            _ = Task.Delay(SettleTime, check.Token).ContinueWith(
                _ => Dispatcher.UIThread.Post(() => _ = CheckAsync()),
                CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
        }

        private async Task CheckAsync()
        {
            if (!_provider.TryReadFile(out Settings settings))
            {
                Logger.LogWarning($"{_provider.FilePath} is not valid JSON. It will be applied once it is saved valid.");
                return;
            }

            // The app's own saves land here too, with the values it already has.
            if (_provider.IsCurrent(settings))
                return;

            Logger.Log($"{_provider.FilePath} changed. Restarting the application to apply it.");
            // Adopt the file first: should the restart be declined, the app's next save keeps the user's edits.
            _provider.Load();
            await _applyChanges();
        }

        public void Dispose()
        {
            _watcher.Dispose();
            _pendingCheck?.Cancel();
        }
    }
}
