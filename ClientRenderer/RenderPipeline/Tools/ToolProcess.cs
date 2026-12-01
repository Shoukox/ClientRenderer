using ClientRenderer.Logging;
using System.Diagnostics;
using System.Text;

namespace ClientRenderer.RenderPipeline.Tools;

/// <summary>
/// Runs an <see cref="ExternalTool"/> to the end and captures its output. Every program the renderer starts and waits
/// for goes through here: the backends, ffmpeg, ffprobe and the first run of danser-go.
/// </summary>
internal static class ToolProcess
{
    public sealed record Outcome(int ExitCode, string Output, string Error);

    /// <summary>
    /// Starts the tool and waits for it to exit. <paramref name="onLine"/> sees every non-empty line of stdout and
    /// stderr. The process tree is killed on cancellation (<see cref="OperationCanceledException"/>) and after
    /// <paramref name="timeout"/> (<see cref="TimeoutException"/>).
    /// </summary>
    public static async Task<Outcome> RunAsync(ExternalTool tool, IEnumerable<string> arguments, Action<string> onLine,
        TimeSpan timeout, CancellationToken cancellationToken)
    {
        using Process process = new Process { StartInfo = tool.CreateStartInfo(arguments) };
        StringBuilder output = new StringBuilder();
        StringBuilder error = new StringBuilder();

        process.OutputDataReceived += (_, e) => Capture(output, e.Data);
        process.ErrorDataReceived += (_, e) => Capture(error, e.Data);

        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using CancellationTokenSource timeoutCts = new CancellationTokenSource(timeout);
        using CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

        try
        {
            await process.WaitForExitAsync(linkedCts.Token);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Kill(process);
            throw;
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            throw new TimeoutException($"{tool.Name} process timed out after {timeout.TotalMilliseconds:0}ms");
        }

        // WaitForExitAsync also waits for the redirected streams to reach EOF, so both builders are complete.
        return new Outcome(process.ExitCode, output.ToString(), error.ToString());

        // Each stream raises its events one at a time, and each builder belongs to one stream.
        void Capture(StringBuilder target, string? line)
        {
            if (string.IsNullOrWhiteSpace(line))
                return;

            target.AppendLine(line);
            onLine(line);
        }
    }

    /// <summary>Writes both streams to <c>logs/{filePrefix}_{timestamp}.log</c> and returns its path.</summary>
    public static string SaveLog(string filePrefix, ExternalTool tool, Outcome outcome)
    {
        Directory.CreateDirectory(Logger.LogsDirectory);
        string logPath = Path.Combine(Logger.LogsDirectory, $"{filePrefix}_{DateTime.UtcNow:yyyyMMdd_HHmmss_ffff}.log");
        File.WriteAllText(logPath,
            $"{tool.Name} Standard Output:\n{outcome.Output}\n\n\n{tool.Name} Error Output:\n{outcome.Error}");
        return logPath;
    }

    private static void Kill(Process process)
    {
        if (!process.HasExited)
            process.Kill(true);
    }
}
