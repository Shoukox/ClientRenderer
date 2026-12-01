using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using ClientRenderer.GUI.Services;
using ClientRenderer.GUI.ViewModels;

namespace ClientRenderer.GUI.Views
{
    public partial class MainWindow : Window
    {
        private ulong timestampOfLastClick = 0;
        private bool _exitConfirmed;
        private ulong doubleClickWithinMs = 200; //200ms for double click

        public MainWindow()
        {
            InitializeComponent();
            Closing += async (_, e) =>
            {
                // The app is already exiting (RenderInterruption asked first), or Windows is shutting down: never block.
                if (_exitConfirmed || e.CloseReason is WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown)
                    return;

                // Decided below without blocking the UI thread; the window closes again once the user agrees.
                e.Cancel = true;
                if (App.SettingsProvider.Current.MinimizeInsteadOfClosing)
                {
                    Hide();
                    return;
                }

                if (!await RenderInterruption.ConfirmAsync())
                    return;

                await RendererService.Instance.StopAsync();
                _exitConfirmed = true;
                Close();
            };
        }

        private void TitleBar_OnPointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                BeginMoveDrag(e);

                if (e.ClickCount == 2)
                {
                    WindowState = (WindowState == WindowState.Maximized) ? WindowState.Normal : WindowState.Maximized;
                }
            }
        }

        private void Logo_OnPointerPressed(object? sender, PointerPressedEventArgs e)
        {
            ulong msDelta = e.Timestamp - timestampOfLastClick;
            timestampOfLastClick = e.Timestamp;

            if (msDelta > doubleClickWithinMs) return;

            (DataContext as MainWindowViewModel)?.SideMenuResizeCommand.Execute(null);
        }
    }
}
