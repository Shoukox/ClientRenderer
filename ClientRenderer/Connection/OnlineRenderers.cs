using System.Net.Http.Json;

namespace ClientRenderer.Connection;

/// <summary>A renderer the server currently counts as online (and on a supported version).</summary>
public sealed record OnlineRenderer(
    int RendererId,
    string RendererName,
    string UsedGpu,
    bool IsRendering,
    int CurrentJobId,
    int PerformancePoints,
    DateTime LastSeen);

/// <summary>
/// The server's public list of online renderers (<c>GET render/get-online-renderers</c>, no token). It works while
/// this renderer is stopped too, so it does not go through <see cref="ServerConnection"/>.
/// </summary>
public static class OnlineRenderers
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    public static Task<IReadOnlyList<OnlineRenderer>> GetAsync(string serverUrl, CancellationToken cancellationToken) =>
        GetAsync(new HttpClientHandler(), serverUrl, cancellationToken);

    internal static async Task<IReadOnlyList<OnlineRenderer>> GetAsync(HttpMessageHandler handler, string serverUrl,
        CancellationToken cancellationToken)
    {
        using HttpClient httpClient = new HttpClient(handler) { BaseAddress = new Uri(serverUrl), Timeout = Timeout };
        List<OnlineRenderer>? renderers =
            await httpClient.GetFromJsonAsync<List<OnlineRenderer>>("render/get-online-renderers", cancellationToken);
        return (renderers ?? [])
            .OrderByDescending(r => r.IsRendering)
            .ThenByDescending(r => r.PerformancePoints)
            .ThenBy(r => r.RendererName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>How the server is shown: its host, with the port when it is not the default.</summary>
    public static string ServerName(string serverUrl) =>
        Uri.TryCreate(serverUrl, UriKind.Absolute, out Uri? uri)
            ? uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port}"
            : serverUrl;
}
