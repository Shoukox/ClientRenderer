using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using MsBox.Avalonia;
using MsBox.Avalonia.Enums;
using System;
using System.Threading.Tasks;

namespace ClientRenderer.GUI.Services
{
    /// <summary>
    /// The one answer to "may this action stop the running render?" for closing the window, exiting from the tray,
    /// restarting the app and restarting the renderer service. Updates never ask: they wait for the job to end.
    /// </summary>
    public static class RenderInterruption
    {
        /// <summary>True right away when nothing renders; otherwise asks the user.</summary>
        public static async Task<bool> ConfirmAsync()
        {
            if (!RendererService.Instance.IsRenderingRightNow)
                return true;

            var messageBox = MessageBoxManager.GetMessageBoxStandard(
                App.Localizer["Tray.ExitConfirm.Title"],
                App.Localizer["Render.InterruptConfirm.Message"],
                ButtonEnum.YesNo,
                Icon.Warning);

            // A dialog owned by a window hidden in the tray would not show.
            ButtonResult result = Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: { IsVisible: true } owner }
                ? await messageBox.ShowWindowDialogAsync(owner)
                : await messageBox.ShowAsync();

            return result == ButtonResult.Yes;
        }

        /// <summary>
        /// Asks (when a render runs), then stops the renderer so the job goes back to the queue, then exits the app.
        /// Returns false when the user said no or the shutdown was refused.
        /// </summary>
        public static async Task<bool> ExitApplicationAsync()
        {
            if (!await ConfirmAsync())
                return false;

            await RendererService.Instance.StopAsync();
            switch (Application.Current?.ApplicationLifetime)
            {
                case IClassicDesktopStyleApplicationLifetime desktop:
                    return desktop.TryShutdown();
                case IControlledApplicationLifetime controlled:
                    controlled.Shutdown();
                    return true;
                default:
                    Environment.Exit(0);
                    return true;
            }
        }
    }
}
