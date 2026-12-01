using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using ClientRenderer.GUI.Services;
using ClientRenderer.Logging;
using System;
using System.Diagnostics;
using System.Threading.Tasks;

namespace ClientRenderer.GUI.Helpers;

public static class ApplicationRestartHelper
{
    /// <summary>
    /// Asks before stopping a render, exits, and only then starts the new process: a refused exit must not leave two
    /// instances running.
    /// </summary>
    public static async Task RestartApplicationAsync()
    {
        try
        {
            string? currentExecutable = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName;
            if (string.IsNullOrWhiteSpace(currentExecutable))
                throw new InvalidOperationException("Could not resolve current executable path.");

            if (!await RenderInterruption.ConfirmAsync())
                return;

            await RendererService.Instance.StopAsync();
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop && !desktop.TryShutdown())
            {
                Logger.LogWarning("Application restart was canceled: the application did not exit.");
                return;
            }

            // The new process must not find this one's single-instance pipe.
            App.SingleInstance?.Dispose();
            ProcessStartInfo startInfo = new(currentExecutable) { UseShellExecute = true };
            foreach (string argument in Environment.GetCommandLineArgs()[1..])
                startInfo.ArgumentList.Add(argument);

            Logger.Log($"Restarting application from: {currentExecutable}");
            Process.Start(startInfo);

            if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime)
                Environment.Exit(0);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to restart application.");
        }
    }
}
