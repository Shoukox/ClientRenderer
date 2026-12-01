using ClientRenderer.Logging;
using ClientRenderer.Models;
using OsuApi.BanchoV2;
using System.Diagnostics;

namespace ClientRenderer.RenderPipeline.Beatmapsets;

/// <summary>
/// Gets a beatmapset from whichever mirror delivers it. Hides the search by hash, the mirror order, the speed
/// policing of each transfer and the check that the archive really holds the beatmap.
/// </summary>
public sealed class BeatmapsetMirrors
{
    // HttpClient.Timeout only covers the response headers (mirrors use ResponseHeadersRead);
    // the body transfer is policed by BeatmapsetTransferLimits instead.
    private static readonly HttpClient s_httpClient = new() { Timeout = TimeSpan.FromSeconds(30) };

    private readonly IReadOnlyList<IBeatmapsetMirror> _mirrors;
    private readonly BeatmapsetTransferLimits _limits;
    private readonly Dictionary<IBeatmapsetMirror, DateTime> _slowUntilUtc = new();
    private readonly object _sync = new();

    /// <param name="mirrors">Mirrors in their default priority, for searching and for downloading.</param>
    public BeatmapsetMirrors(IReadOnlyList<IBeatmapsetMirror> mirrors) : this(mirrors, BeatmapsetTransferLimits.Default)
    {
    }

    internal BeatmapsetMirrors(IReadOnlyList<IBeatmapsetMirror> mirrors, BeatmapsetTransferLimits limits)
    {
        _mirrors = mirrors;
        _limits = limits;
    }

    public static BeatmapsetMirrors CreateDefault(BanchoApiV2 osuApi, string osuSessionCookie) => new(
    [
        new SyuiProvider(s_httpClient),
        new SayobotProvider(s_httpClient),
        new MinoProvider(s_httpClient),
        new OsuProvider(osuApi, osuSessionCookie, s_httpClient),
    ]);

    /// <summary>
    /// Downloads the beatmapset that contains the beatmap. The returned archive is at position 0 and is known to
    /// hold the beatmap. Mirrors are tried in priority order, with the ones that were too slow in the last
    /// <see cref="BeatmapsetTransferLimits.SlowMirrorPenalty"/> moved to the end. A mirror that is too slow is
    /// dropped while others remain; when everything fails, the slow ones are retried without the speed limit.
    /// <paramref name="keepAlive"/> runs every <see cref="BeatmapsetTransferLimits.KeepAliveInterval"/> of transfer.
    /// Throws <see cref="RenderJobFailedException"/>: <see cref="RenderFailureReasons.BeatmapNotFound"/> when the
    /// mirrors that answered do not know the beatmap, <see cref="RenderFailureReasons.BeatmapsetDownloadFailed"/>
    /// when no mirror delivered it.
    /// </summary>
    public async Task<MemoryStream> DownloadAsync(string beatmapHash, bool includeVideo, Func<Task> keepAlive)
    {
        int beatmapsetId = await FindBeatmapsetIdAsync(beatmapHash);

        List<IBeatmapsetMirror> mirrors = PreferredOrder();
        List<(IBeatmapsetMirror Mirror, double BytesPerSecond)> slowButWorking = [];
        Exception? lastException = null;

        for (int i = 0; i < mirrors.Count; i++)
        {
            try
            {
                // The last mirror has no alternative left, so it may be slow.
                return await DownloadFromAsync(mirrors[i], i < mirrors.Count - 1);
            }
            catch (BeatmapsetTransferTooSlowException ex)
            {
                MarkSlow(mirrors[i]);
                if (!ex.Stalled)
                    slowButWorking.Add((mirrors[i], ex.BytesPerSecond));
                lastException = ex;
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, $"{mirrors[i].Name} failed to deliver beatmapset {beatmapsetId}. Trying another mirror.");
                lastException = ex;
            }
        }

        // Everything else failed: a slow download is still better than a failed job.
        foreach (IBeatmapsetMirror mirror in slowButWorking.OrderByDescending(m => m.BytesPerSecond).Select(m => m.Mirror))
        {
            Logger.LogWarning($"All mirrors failed. Retrying {mirror.Name} without the speed limit.");
            try
            {
                return await DownloadFromAsync(mirror, enforceMinimumSpeed: false);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, $"{mirror.Name} failed to deliver beatmapset {beatmapsetId}.");
                lastException = ex;
            }
        }

        throw new RenderJobFailedException(RenderFailureReasons.BeatmapsetDownloadFailed,
            $"No mirror delivered beatmapset {beatmapsetId}.", lastException);

        async Task<MemoryStream> DownloadFromAsync(IBeatmapsetMirror mirror, bool enforceMinimumSpeed)
        {
            Logger.Log($"Downloading beatmapset {beatmapsetId} from {mirror.Name}...");
            MemoryStream archive;
            await using (BeatmapsetDownload download = await mirror.OpenAsync(beatmapsetId, includeVideo))
                archive = await BeatmapsetTransfer.ReadAsync(download, mirror.Name, enforceMinimumSpeed, _limits, keepAlive);

            try
            {
                if (!BeatmapHashes.ArchiveContains(archive, beatmapHash))
                    throw new InvalidDataException($"{mirror.Name} returned beatmapset {beatmapsetId} without beatmap {beatmapHash}.");

                return archive;
            }
            catch
            {
                await archive.DisposeAsync();
                throw;
            }
        }
    }

    /// <summary>Asks the mirrors in priority order until one knows the hash.</summary>
    private async Task<int> FindBeatmapsetIdAsync(string beatmapHash)
    {
        bool anyMirrorAnswered = false;
        Exception? lastException = null;
        foreach (IBeatmapsetMirror mirror in _mirrors)
        {
            try
            {
                if (await mirror.FindBeatmapsetIdAsync(beatmapHash) is { } beatmapsetId)
                {
                    Logger.Log($"{mirror.Name} found beatmapset {beatmapsetId} for beatmap {beatmapHash}.");
                    return beatmapsetId;
                }

                anyMirrorAnswered = true;
                Logger.LogWarning($"{mirror.Name} does not know beatmap {beatmapHash}.");
            }
            catch (NotSupportedException)
            {
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, $"{mirror.Name} failed to look up beatmap {beatmapHash}.");
                lastException = ex;
            }
        }

        // "Not found" only when someone actually said so; if every search failed, the mirrors are unreachable.
        throw anyMirrorAnswered
            ? new RenderJobFailedException(RenderFailureReasons.BeatmapNotFound, $"No mirror knows beatmap {beatmapHash}.")
            : new RenderJobFailedException(RenderFailureReasons.BeatmapsetDownloadFailed,
                $"No mirror could look up beatmap {beatmapHash}.", lastException);
    }

    private List<IBeatmapsetMirror> PreferredOrder()
    {
        lock (_sync)
        {
            DateTime now = DateTime.UtcNow;
            foreach (IBeatmapsetMirror expired in _slowUntilUtc.Where(m => m.Value <= now).Select(m => m.Key).ToList())
                _slowUntilUtc.Remove(expired);

            return _mirrors.Where(m => !_slowUntilUtc.ContainsKey(m))
                .Concat(_mirrors.Where(m => _slowUntilUtc.ContainsKey(m)))
                .ToList();
        }
    }

    private void MarkSlow(IBeatmapsetMirror mirror)
    {
        lock (_sync)
            _slowUntilUtc[mirror] = DateTime.UtcNow + _limits.SlowMirrorPenalty;

        Logger.LogWarning($"{mirror.Name} will be tried last for the next {_limits.SlowMirrorPenalty.TotalMinutes:0} minutes.");
    }
}

/// <summary>How a beatmapset transfer is policed. Only tests change the defaults.</summary>
internal sealed record BeatmapsetTransferLimits
{
    public static BeatmapsetTransferLimits Default { get; } = new();

    /// <summary>No data for this long aborts the transfer.</summary>
    public TimeSpan StallTimeout { get; init; } = TimeSpan.FromSeconds(15);
    public TimeSpan SpeedCheckGracePeriod { get; init; } = TimeSpan.FromSeconds(5);
    /// <summary>Speed is measured over this recent window: mirrors often send the first megabytes fast and then throttle.</summary>
    public TimeSpan SpeedWindow { get; init; } = TimeSpan.FromSeconds(5);
    /// <summary>Judged on the remaining time, so an almost finished download is never thrown away.</summary>
    public TimeSpan MaxProjectedRemainingDuration { get; init; } = TimeSpan.FromSeconds(10);
    public double MinBytesPerSecondWhenSizeUnknown { get; init; } = 512 * 1024;
    /// <summary>The server closes a job as Stuck after 10 minutes without a progress report.</summary>
    public TimeSpan KeepAliveInterval { get; init; } = TimeSpan.FromSeconds(60);
    public TimeSpan SlowMirrorPenalty { get; init; } = TimeSpan.FromMinutes(30);
}

internal sealed class BeatmapsetTransferTooSlowException(string message, bool stalled, Exception? innerException = null)
    : TimeoutException(message, innerException)
{
    /// <summary>True when no data arrived at all; false when data arrived, just too slowly.</summary>
    public bool Stalled { get; } = stalled;

    /// <summary>Average speed measured before the transfer was aborted.</summary>
    public double BytesPerSecond { get; init; }
}

internal static class BeatmapsetTransfer
{
    /// <summary>
    /// Reads the whole body into memory. Throws <see cref="BeatmapsetTransferTooSlowException"/> on a stall, or,
    /// with <paramref name="enforceMinimumSpeed"/>, when the transfer is too slow; <see cref="InvalidDataException"/>
    /// when the body is empty or shorter than announced.
    /// </summary>
    public static async Task<MemoryStream> ReadAsync(BeatmapsetDownload download, string mirrorName,
        bool enforceMinimumSpeed, BeatmapsetTransferLimits limits, Func<Task> keepAlive)
    {
        int initialCapacity = download.ContentLength is > 0 and <= int.MaxValue ? (int)download.ContentLength.Value : 0;
        MemoryStream buffer = new MemoryStream(initialCapacity);
        byte[] chunk = new byte[81920];
        Stopwatch stopwatch = Stopwatch.StartNew();
        TimeSpan lastKeepAlive = TimeSpan.Zero;
        Queue<(TimeSpan Elapsed, long Bytes)> speedSamples = new();
        speedSamples.Enqueue((TimeSpan.Zero, 0));
        using CancellationTokenSource stallCts = new CancellationTokenSource();

        try
        {
            while (true)
            {
                int read;
                stallCts.CancelAfter(limits.StallTimeout);
                try
                {
                    read = await download.Content.ReadAsync(chunk, stallCts.Token);
                }
                catch (OperationCanceledException ex) when (stallCts.IsCancellationRequested)
                {
                    throw new BeatmapsetTransferTooSlowException(
                        $"{mirrorName} sent no data for {limits.StallTimeout.TotalSeconds:0.#} seconds.", stalled: true, ex);
                }

                if (read == 0)
                    break;

                buffer.Write(chunk, 0, read);
                TimeSpan elapsed = stopwatch.Elapsed;
                speedSamples.Enqueue((elapsed, buffer.Length));
                while (speedSamples.Count > 2 && elapsed - speedSamples.ElementAt(1).Elapsed >= limits.SpeedWindow)
                    speedSamples.Dequeue();

                var windowStart = speedSamples.Peek();
                double recentBytesPerSecond = (buffer.Length - windowStart.Bytes) /
                                              Math.Max((elapsed - windowStart.Elapsed).TotalSeconds, 0.001);

                if (enforceMinimumSpeed && elapsed >= limits.SpeedCheckGracePeriod &&
                    SlownessReason(buffer.Length, download.ContentLength, recentBytesPerSecond, limits) is { } slownessReason)
                {
                    throw new BeatmapsetTransferTooSlowException($"{mirrorName} is too slow: {slownessReason}", stalled: false)
                    {
                        BytesPerSecond = buffer.Length / elapsed.TotalSeconds
                    };
                }

                if (elapsed - lastKeepAlive >= limits.KeepAliveInterval)
                {
                    lastKeepAlive = elapsed;
                    await KeepAliveAsync(keepAlive, mirrorName);
                }
            }

            if (buffer.Length == 0)
                throw new InvalidDataException($"{mirrorName} returned an empty beatmapset.");

            if (download.ContentLength is { } expectedLength && buffer.Length != expectedLength)
                throw new InvalidDataException($"{mirrorName} returned {buffer.Length} of {expectedLength} bytes.");

            double seconds = Math.Max(stopwatch.Elapsed.TotalSeconds, 0.001);
            Logger.Log($"{mirrorName} transferred {buffer.Length / 1024.0 / 1024.0:0.0} MiB " +
                       $"in {seconds:0.0} s ({buffer.Length / seconds / 1024.0 / 1024.0:0.00} MiB/s).");

            buffer.Position = 0;
            return buffer;
        }
        catch
        {
            await buffer.DisposeAsync();
            throw;
        }
    }

    private static string? SlownessReason(long receivedBytes, long? contentLength, double bytesPerSecond, BeatmapsetTransferLimits limits)
    {
        if (contentLength is > 0)
        {
            TimeSpan remaining = TimeSpan.FromSeconds(Math.Max(0, contentLength.Value - receivedBytes) / bytesPerSecond);
            return remaining > limits.MaxProjectedRemainingDuration
                ? $"{bytesPerSecond / 1024.0:0} KiB/s, the rest of the archive would take about {remaining.TotalSeconds:0} s"
                : null;
        }

        return bytesPerSecond < limits.MinBytesPerSecondWhenSizeUnknown
            ? $"{bytesPerSecond / 1024.0:0} KiB/s"
            : null;
    }

    private static async Task KeepAliveAsync(Func<Task> keepAlive, string mirrorName)
    {
        try
        {
            await keepAlive();
        }
        catch (Exception ex)
        {
            Logger.LogWarning($"Failed to report beatmapset download activity from {mirrorName}: {ex.Message}");
        }
    }
}
