using Avalonia.Media;
using ClientRenderer.Connection;
using ClientRenderer.GUI.Services;
using ClientRenderer.GUI.Services.Localization;
using ClientRenderer.Logging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;

namespace ClientRenderer.GUI.ViewModels
{
    /// <summary>One line of the list, already in the current language.</summary>
    public sealed record RendererItem(string Name, string State, string Details, bool IsRendering, bool IsThisRenderer)
    {
        private static readonly IBrush Busy = new SolidColorBrush(Color.FromRgb(255, 170, 0));
        private static readonly IBrush Free = new SolidColorBrush(Color.FromRgb(76, 187, 23));

        public IBrush StateBrush => IsRendering ? Busy : Free;
        public FontWeight NameWeight => IsThisRenderer ? FontWeight.Bold : FontWeight.SemiBold;
    }

    /// <summary>The renderers the server sees online, and which server this renderer is connected to.</summary>
    public partial class RenderersPageViewModel : ViewModelBase
    {
        private readonly LocalizationService _localizer = App.Localizer;
        private CancellationTokenSource? _refresh;

        public ObservableCollection<RendererItem> Renderers { get; } = [];

        [ObservableProperty]
        private string _serverLabel = string.Empty;

        [ObservableProperty]
        private string _summary = string.Empty;

        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(RefreshCommand))]
        private bool _isLoading;

        public RenderersPageViewModel()
        {
            _localizer.LanguageChanged += (_, _) => _ = Refresh();
        }

        private bool CanRefresh() => !IsLoading;

        [RelayCommand(CanExecute = nameof(CanRefresh))]
        private async Task Refresh()
        {
            _refresh?.Cancel();
            using CancellationTokenSource refresh = _refresh = new CancellationTokenSource();

            string serverUrl = App.SettingsProvider.Current.ServerUrl;
            ServerLabel = string.Format(_localizer["Page.Renderers.Server"], OnlineRenderers.ServerName(serverUrl));
            IsLoading = true;
            try
            {
                var renderers = await OnlineRenderers.GetAsync(serverUrl, refresh.Token);
                int? myId = RendererService.Instance.RendererId;

                Renderers.Clear();
                foreach (OnlineRenderer renderer in renderers)
                {
                    bool isThis = renderer.RendererId == myId;
                    string name = string.IsNullOrWhiteSpace(renderer.RendererName) || renderer.RendererName == "undefined"
                        ? $"#{renderer.RendererId}"
                        : renderer.RendererName;
                    Renderers.Add(new RendererItem(
                        isThis ? $"{name} ({_localizer["Page.Renderers.ThisRenderer"]})" : name,
                        renderer.IsRendering
                            ? string.Format(_localizer["Page.Renderers.Rendering"], renderer.CurrentJobId)
                            : _localizer["Page.Renderers.Idle"],
                        $"{string.Format(_localizer["Page.Renderers.Gpu"], renderer.UsedGpu)} · {string.Format(_localizer["Page.Renderers.Score"], renderer.PerformancePoints)}",
                        renderer.IsRendering,
                        isThis));
                }

                Summary = Renderers.Count == 0
                    ? _localizer["Page.Renderers.Empty"]
                    : string.Format(_localizer["Page.Renderers.Online"], Renderers.Count);
            }
            catch (OperationCanceledException) when (refresh.IsCancellationRequested)
            {
                // A newer refresh took over.
            }
            catch (Exception ex)
            {
                Logger.LogWarning($"Could not load the online renderers: {ex.Message}");
                Renderers.Clear();
                Summary = string.Format(_localizer["Page.Renderers.Failed"], ex.Message);
            }
            finally
            {
                if (_refresh == refresh)
                {
                    _refresh = null;
                    IsLoading = false;
                }
            }
        }
    }
}
