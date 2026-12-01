using ClientRenderer.Models;
using ClientRenderer.RenderPipeline;
using ClientRenderer.RenderPipeline.Beatmapsets;

namespace ClientRenderer.Tests;

public class BeatmapsetMirrorsTests
{
    private const int SetId = 7;
    private static readonly string Hash = BeatmapArchives.HashOf("insane");
    private static readonly byte[] GoodArchive = BeatmapArchives.Set("easy", "insane");

    private static readonly BeatmapsetTransferLimits FastLimits = new()
    {
        StallTimeout = TimeSpan.FromMilliseconds(300),
        SpeedCheckGracePeriod = TimeSpan.FromMilliseconds(50),
        SpeedWindow = TimeSpan.FromMilliseconds(100),
        MaxProjectedRemainingDuration = TimeSpan.FromMilliseconds(100),
        KeepAliveInterval = TimeSpan.FromHours(1),
    };

    [Fact]
    public async Task TheFirstMirrorThatKnowsTheBeatmapDeliversIt()
    {
        var first = FakeMirror.Serving("first", GoodArchive);
        var second = FakeMirror.Serving("second", GoodArchive);

        using MemoryStream archive = await Download(first, second);

        Assert.Equal(GoodArchive, archive.ToArray());
        Assert.Equal(0, second.Opens);
    }

    [Fact]
    public async Task AMirrorThatCannotSearchDownloadsWithTheIdAnotherOneFound()
    {
        var sayobot = FakeMirror.Serving("sayobot", GoodArchive) with { Find = _ => throw new NotSupportedException() };
        var searcher = FakeMirror.Broken("searcher") with { Find = _ => SetId };

        await Download(sayobot, searcher);

        Assert.Equal([SetId], sayobot.OpenedIds);
    }

    [Fact]
    public async Task ABeatmapNoMirrorKnowsIsNotFound()
    {
        var mirror = FakeMirror.Serving("m", GoodArchive) with { Find = _ => null };
        var unreachable = FakeMirror.Serving("u", GoodArchive) with { Find = _ => throw new HttpRequestException("down") };

        var ex = await Assert.ThrowsAsync<RenderJobFailedException>(() => Download(mirror, unreachable));

        Assert.Equal(RenderFailureReasons.BeatmapNotFound, ex.ServerReason);
    }

    [Fact]
    public async Task UnreachableMirrorsAreADownloadFailureNotAMissingBeatmap()
    {
        var mirror = FakeMirror.Serving("m", GoodArchive) with { Find = _ => throw new HttpRequestException("down") };

        var ex = await Assert.ThrowsAsync<RenderJobFailedException>(() => Download(mirror));

        Assert.Equal(RenderFailureReasons.BeatmapsetDownloadFailed, ex.ServerReason);
    }

    [Fact]
    public async Task AnArchiveWithoutTheBeatmapMovesOnToTheNextMirror()
    {
        var wrongSet = FakeMirror.Serving("wrong", BeatmapArchives.Set("easy"));
        var good = FakeMirror.Serving("good", GoodArchive);

        using MemoryStream archive = await Download(wrongSet, good);

        Assert.Equal(GoodArchive, archive.ToArray());
    }

    [Fact]
    public async Task ACorruptOrTruncatedArchiveMovesOnToTheNextMirror()
    {
        var corrupt = FakeMirror.Serving("corrupt", [1, 2, 3, 4]);
        var truncated = new FakeMirror("truncated", _ => new BeatmapsetDownload(new MemoryStream(GoodArchive), GoodArchive.Length + 100));
        var good = FakeMirror.Serving("good", GoodArchive);

        using MemoryStream archive = await Download(corrupt, truncated, good);

        Assert.Equal(1, good.Opens);
    }

    [Fact]
    public async Task AStalledMirrorIsSkippedAndTriedLastNextTime()
    {
        var stalled = new FakeMirror("stalled", _ => new BeatmapsetDownload(new TrickleStream(GoodArchive, 10, TimeSpan.Zero, stallAfterFirstRead: true), null));
        var good = FakeMirror.Serving("good", GoodArchive);
        var mirrors = new BeatmapsetMirrors([stalled, good], FastLimits);

        (await mirrors.DownloadAsync(Hash, includeVideo: false, NoKeepAlive)).Dispose();
        (await mirrors.DownloadAsync(Hash, includeVideo: false, NoKeepAlive)).Dispose();

        Assert.Equal(1, stalled.Opens);
        Assert.Equal(2, good.Opens);
    }

    [Fact]
    public async Task ATooSlowMirrorIsDroppedWhileAnotherRemains()
    {
        var slow = FakeMirror.Trickling("slow");
        var good = FakeMirror.Serving("good", GoodArchive);

        await Download(slow, good);

        Assert.Equal(1, slow.Opens);
        Assert.Equal(1, good.Opens);
    }

    [Fact]
    public async Task ASlowMirrorIsRetriedWithoutTheLimitWhenNothingElseWorks()
    {
        var slow = FakeMirror.Trickling("slow");
        var broken = FakeMirror.Broken("broken");

        using MemoryStream archive = await Download(slow, broken);

        Assert.Equal(GoodArchive, archive.ToArray());
        Assert.Equal(2, slow.Opens);
    }

    [Fact]
    public async Task TheLastMirrorMayBeSlow()
    {
        var broken = FakeMirror.Broken("broken");
        var slow = FakeMirror.Trickling("slow");

        await Download(broken, slow);

        Assert.Equal(1, slow.Opens);
    }

    [Fact]
    public async Task WhenEveryMirrorFailsTheDownloadFails()
    {
        var ex = await Assert.ThrowsAsync<RenderJobFailedException>(() => Download(FakeMirror.Broken("a"), FakeMirror.Broken("b")));

        Assert.Equal(RenderFailureReasons.BeatmapsetDownloadFailed, ex.ServerReason);
    }

    [Fact]
    public async Task ALongTransferKeepsTheJobAlive()
    {
        int keepAlives = 0;
        var mirrors = new BeatmapsetMirrors([FakeMirror.Trickling("slow")], FastLimits with { KeepAliveInterval = TimeSpan.FromMilliseconds(50) });

        (await mirrors.DownloadAsync(Hash, includeVideo: false, () =>
        {
            Interlocked.Increment(ref keepAlives);
            return Task.CompletedTask;
        })).Dispose();

        Assert.True(keepAlives > 0);
    }

    private static Task NoKeepAlive() => Task.CompletedTask;

    private static Task<MemoryStream> Download(params IBeatmapsetMirror[] mirrors)
        => new BeatmapsetMirrors(mirrors, FastLimits).DownloadAsync(Hash, includeVideo: false, NoKeepAlive);

    private sealed record FakeMirror(string Name, Func<int, BeatmapsetDownload> Open) : IBeatmapsetMirror
    {
        public Func<string, int?> Find { get; init; } = hash => hash == Hash ? SetId : null;
        public List<int> OpenedIds { get; } = [];
        public int Opens => OpenedIds.Count;

        public static FakeMirror Serving(string name, byte[] archive)
            => new(name, _ => new BeatmapsetDownload(new MemoryStream(archive), archive.Length));

        /// <summary>About 500 B/s: far too slow for the test limits, but it finishes in about a second.</summary>
        public static FakeMirror Trickling(string name)
            => new(name, _ => new BeatmapsetDownload(new TrickleStream(GoodArchive, 10, TimeSpan.FromMilliseconds(20)), GoodArchive.Length));

        public static FakeMirror Broken(string name)
            => new(name, _ => throw new HttpRequestException("503 Service Unavailable"));

        public Task<int?> FindBeatmapsetIdAsync(string beatmapHash) => Task.FromResult(Find(beatmapHash));

        public Task<BeatmapsetDownload> OpenAsync(int beatmapsetId, bool includeVideo)
        {
            OpenedIds.Add(beatmapsetId);
            return Task.FromResult(Open(beatmapsetId));
        }
    }

    /// <summary>Hands out the data a few bytes at a time, or stops sending after the first read.</summary>
    private sealed class TrickleStream(byte[] data, int bytesPerRead, TimeSpan delay, bool stallAfterFirstRead = false) : Stream
    {
        private int _position;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (stallAfterFirstRead && _position > 0)
                await Task.Delay(Timeout.Infinite, cancellationToken);

            await Task.Delay(delay, cancellationToken);
            int count = Math.Min(Math.Min(bytesPerRead, buffer.Length), data.Length - _position);
            data.AsMemory(_position, count).CopyTo(buffer);
            _position += count;
            return count;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => data.Length;
        public override long Position { get => _position; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
