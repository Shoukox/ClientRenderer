using ClientRenderer.Logging;
using System;
using System.Diagnostics;
using System.IO;

namespace ClientRenderer.GUI.Helpers;

/// <summary>
/// Opens a folder or a file the way the OS does on a double click: Explorer or the file's app on Windows, <c>xdg-open</c>
/// on Linux. Never throws: a button that opens something must not take the app down when nothing can open it.
/// </summary>
public static class ShellOpener
{
    public static bool TryOpen(string path)
    {
        try
        {
            using Process? _ = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex) when (OperatingSystem.IsWindows() && File.Exists(path))
        {
            // Windows has no app for .json until the user picks one, and the shell refuses to ask without a UI.
            Logger.LogWarning($"No app is associated with {path} ({ex.Message}). Opening it in Notepad.");
            return TryStart("notepad.exe", path);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, OperatingSystem.IsLinux()
                ? $"Could not open {path}. Is xdg-open (xdg-utils) installed?"
                : $"Could not open {path}.");
            return false;
        }
    }

    private static bool TryStart(string fileName, string argument)
    {
        try
        {
            ProcessStartInfo startInfo = new(fileName) { UseShellExecute = false };
            startInfo.ArgumentList.Add(argument);
            using Process? _ = Process.Start(startInfo);
            return true;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, $"Could not open {argument} with {fileName}.");
            return false;
        }
    }
}
