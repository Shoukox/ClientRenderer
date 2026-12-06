using ClientRenderer.CLI.Configuration;
using ClientRenderer.Logging;
using ClientRenderer.Startup;
using CommandLine;
using Velopack;

Logger.Configure("ClientRenderer.CLI");

using CancellationTokenSource stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    // Let the current job end cleanly instead of killing the process.
    e.Cancel = true;
    Logger.LogWarning("Stop requested. Finishing...");
    stop.Cancel();
};

try
{
    VelopackApp.Build().Run();

    var cmdParserResult = Parser.Default
        .ParseArguments<CommandLineOptions>(args)
        .WithParsed(o => Logger.Log($"Using the following server: {o.ServerUrl}"));

    if (cmdParserResult.Tag == ParserResultType.NotParsed)
    {
        WaitForKeyIfInteractive();
        return;
    }

    // Installed through Velopack, the node updates itself from its own channel (linux-cli / win-cli) and restarts
    // with the same arguments. Unpacked or `dotnet run` builds skip the check.
    await AppUpdater.Shared.CheckForUpdatesAsync(stop.Token);

    CommandLineOptions cmdOptions = cmdParserResult.Value;
    await RendererHost.RunAsync(cmdOptions.ServerUrl!, cmdOptions.Encoder, observer: null, stop.Token);
}
catch (OperationCanceledException) when (stop.IsCancellationRequested)
{
    Logger.Log("ClientRenderer.CLI stopped.");
}
catch (InvalidOperationException e)
{
    Logger.LogError(e, "CLI failed because the configuration or runtime dependencies are invalid.");
    WaitForKeyIfInteractive();
}
catch (Exception e)
{
    Logger.LogError(e, "Unhandled CLI exception");
    string crashReport = AppStoragePaths.GetCrashReportFilePath();
    Directory.CreateDirectory(Path.GetDirectoryName(crashReport)!);
    File.WriteAllText(crashReport, $"Crash: {e}");
    Logger.LogError($"Unhandled CLI exception was written to {crashReport}.");
}
finally
{
    Logger.CloseAndFlush();
}

// Keeps a double-clicked console window open. A service or a redirected stdin (systemd, `< /dev/null`) has no
// key to read: ReadKey would throw there.
static void WaitForKeyIfInteractive()
{
    if (Environment.UserInteractive && !Console.IsInputRedirected)
        Console.ReadKey();
}
