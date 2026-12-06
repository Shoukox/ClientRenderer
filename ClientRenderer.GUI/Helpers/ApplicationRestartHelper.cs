using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using ClientRenderer.GUI.Services;
using ClientRenderer.Logging;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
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
            ProcessStartInfo startInfo = CreateRestartStartInfo();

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
            Logger.Log($"Restarting application from: {startInfo.FileName}");
            using (Process.Start(startInfo)) { }

            if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime)
                Environment.Exit(0);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to restart application.");
        }
    }

    /// <summary>
    /// What started this process. In an AppImage that is the AppImage itself (<c>$APPIMAGE</c>), not the binary in its
    /// temporary mount, which goes away with this process. Under <c>dotnet ClientRenderer.GUI.dll</c> it is the host
    /// with the dll.
    /// </summary>
    private static ProcessStartInfo CreateRestartStartInfo()
    {
        // The user is looking at the window: a launch at login (--startup) must not come back hidden in the tray.
        string[] arguments = Environment.GetCommandLineArgs()[1..].Where(argument => argument != "--startup").ToArray();
        string? appImage = Environment.GetEnvironmentVariable("APPIMAGE");
        string executable = OperatingSystem.IsLinux() && File.Exists(appImage)
            ? appImage
            : Environment.ProcessPath ?? throw new InvalidOperationException("Could not resolve current executable path.");

        // UseShellExecute=false: Linux would hand a non-executable path to xdg-open instead of running it.
        ProcessStartInfo startInfo = new(executable) { UseShellExecute = false };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            startInfo.ArgumentList.Add(Environment.GetCommandLineArgs()[0]);

        foreach (string argument in arguments)
            startInfo.ArgumentList.Add(argument);

        return startInfo;
    }
}
