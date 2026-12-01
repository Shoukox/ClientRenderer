using ClientRenderer.Logging;
using ClientRenderer.RenderPipeline.Tools;

namespace ClientRenderer.RenderPipeline.Backends;

/// <summary>
/// danser-go writes <c>settings/default.json</c> on its first start, and <c>DanserGo.AdjustConfig</c> edits that file
/// before every job. A fresh install therefore runs danser-go once, until the file appears.
/// </summary>
internal static class DanserFirstRun
{
    private const string SettingsFileName = "default.json";

    /// <summary>
    /// Creates danser-go's settings if they are missing. Then replaces them with <paramref name="templatePath"/>,
    /// when it exists (the GUI ships one).
    /// </summary>
    public static async Task EnsureSettingsAsync(ExternalTool danser, string templatePath, TimeSpan timeout,
        TimeSpan pollInterval, CancellationToken cancellationToken)
    {
        string settingsDirectory = Path.Combine(danser.WorkingDirectory, "settings");
        string settingsPath = Path.Combine(settingsDirectory, SettingsFileName);
        if (File.Exists(settingsPath))
            return;

        Logger.Log($"danser-go settings were not found at: {settingsDirectory}. Running danser-go once to initialize them.");

        ToolProcess.Outcome? outcome = null;
        using (CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            Task watcher = StopWhenCreatedAsync(settingsPath, stop, pollInterval);
            try
            {
                outcome = await ToolProcess.RunAsync(danser, [], _ => { }, timeout, stop.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // The watcher stopped danser-go: the settings are there.
            }
            catch (TimeoutException ex)
            {
                throw new TimeoutException($"danser-go did not create its settings within {timeout.TotalSeconds:0} seconds.", ex);
            }
            finally
            {
                await stop.CancelAsync();
                await watcher;
            }
        }

        if (!File.Exists(settingsPath))
        {
            throw new InvalidOperationException(
                $"danser-go exited without creating {settingsPath}. Exit code: {outcome?.ExitCode}. " +
                $"Output: {outcome?.Output}. Error: {outcome?.Error}");
        }

        Logger.Log($"danser-go settings initialized at: {settingsDirectory}");
        if (File.Exists(templatePath))
        {
            File.Copy(templatePath, settingsPath, overwrite: true);
            Logger.Log("danser-go settings were updated.");
        }
    }

    private static async Task StopWhenCreatedAsync(string path, CancellationTokenSource stop, TimeSpan pollInterval)
    {
        try
        {
            while (!File.Exists(path))
                await Task.Delay(pollInterval, stop.Token);

            await stop.CancelAsync();
        }
        catch (OperationCanceledException)
        {
            // danser-go exited, or the caller gave up.
        }
    }
}
