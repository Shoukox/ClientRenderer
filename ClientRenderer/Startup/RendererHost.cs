using ClientRenderer.Abstractions;
using ClientRenderer.Connection;
using ClientRenderer.Logging;
using ClientRenderer.Render;
using ClientRenderer.RenderPipeline;
using ClientRenderer.RenderPipeline.Backends;
using ClientRenderer.RenderPipeline.Backends.Installation;
using Microsoft.Extensions.DependencyInjection;
using OsuApi.BanchoV2;

namespace ClientRenderer.Startup;

/// <summary>What a host shows while the renderer runs. Every callback is optional.</summary>
public sealed class RendererHostObserver
{
    public Action<HeartbeatStatus>? HeartbeatChanged { get; init; }

    /// <summary>True while a job renders.</summary>
    public Action<bool>? RenderingChanged { get; init; }

    /// <summary>The server accepted this renderer; gets its renderer id.</summary>
    public Action<int>? Connected { get; init; }
}

/// <summary>
/// Runs the renderer for a host (GUI or CLI): loads the settings, makes the backends ready, connects to the server
/// and takes jobs until <c>cancellationToken</c> is cancelled.
/// </summary>
public static class RendererHost
{
    /// <exception cref="InvalidOperationException">The settings are missing or invalid, or a backend cannot be set up.</exception>
    public static async Task RunAsync(string serverUrl, string encoder, RendererHostObserver? observer, CancellationToken cancellationToken)
    {
        AppConfiguration appConfig = await new ConfigurationLoader().LoadAsync();

        using BackendReadiness backends = new BackendReadiness();
        try
        {
            await backends.EnsureReadyAsync(appConfig.OsuApiV2Configuration.ClientId,
                appConfig.OsuApiV2Configuration.ClientSecret, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not InvalidOperationException)
        {
            throw new InvalidOperationException($"The rendering backends could not be set up: {ex.Message}", ex);
        }

        Logger.Log($"{encoder} has been set as the default danser encoder.");

        await using ServiceProvider services = new ServiceCollection()
            .AddSingleton(appConfig)
            .AddSingleton(new BanchoApiV2(appConfig.OsuApiV2Configuration.ClientId, appConfig.OsuApiV2Configuration.ClientSecret))
            // Not tied to cancellationToken: after a stop the worker still returns the running job to the queue. The
            // provider disposes the connection when this method ends.
            .AddSingleton<IServerConnection>(_ => new ServerConnection(serverUrl, appConfig.RendererCredentials, CancellationToken.None))
            .AddSingleton<IReplaysDownloader, ReplaysDownloader>()
            .AddSingleton<IBeatmapsetsDownloader>(sp =>
                new BeatmapsetsDownloader(sp.GetRequiredService<BanchoApiV2>(), appConfig.OsuSessionCookie))
            .AddSingleton<ISkinsDownloader, SkinsDownloader>()
            .AddSingleton<IThumbnailRenderer, ThumbnailRenderer>()
            .AddSingleton(RenderBackends.CreateDefault())
            .AddSingleton<IVideoRenderer, VideoRenderer>()
            .AddSingleton<IAutomaticUpdateService>(AppUpdater.Shared)
            .AddSingleton<IRenderWorker>(sp => new RenderWorker(
                sp.GetRequiredService<IVideoRenderer>(),
                sp.GetRequiredService<IServerConnection>(),
                encoder,
                sp.GetRequiredService<IAutomaticUpdateService>(),
                backends.UpdateExperimentalRendererAsync))
            .BuildServiceProvider();

        Logger.Log("osu! api v2 credentials loaded. They will be validated on the first real API request.");

        var serverConnection = (ServerConnection)services.GetRequiredService<IServerConnection>();
        if (observer?.HeartbeatChanged is { } heartbeatChanged)
            serverConnection.HeartbeatStatusChanged += heartbeatChanged;

        try
        {
            while (!await serverConnection.InitializeToken(cancellationToken))
            {
                Logger.LogWarning("Failed to initialize access token. Retrying in 5 seconds. Check renderer-settings.json and the internet connection.");
                await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
            }

            Logger.Log("Access token initialized successfully.");
            observer?.Connected?.Invoke(serverConnection.RendererId);
            IRenderWorker renderWorker = services.GetRequiredService<IRenderWorker>();
            renderWorker.RenderingStatus += isRendering =>
            {
                observer?.RenderingChanged?.Invoke(isRendering);
                Logger.Log($"Rendering status changed: {(isRendering ? "Rendering" : "Idle")}");
            };

            await renderWorker.RunAsync(cancellationToken);
        }
        finally
        {
            if (observer?.HeartbeatChanged is { } subscribed)
                serverConnection.HeartbeatStatusChanged -= subscribed;
        }
    }
}
