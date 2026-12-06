using ClientRenderer.RenderPipeline.Beatmapsets;

namespace ClientRenderer.Tests;

public sealed class LocalBeatmapLibraryTests : IDisposable
{
    private readonly string _songs = Path.Combine(Path.GetTempPath(), $"cr-songs-{Guid.NewGuid():N}");
    private LocalBeatmapLibrary Library => new(_songs);

    [Fact]
    public void AnInstalledBeatmapIsThere()
    {
        string hash = BeatmapArchives.HashOf("insane");

        Library.Install(hash, new MemoryStream(BeatmapArchives.Set("easy", "insane")));

        Assert.True(Library.Contains(hash));
        Assert.True(File.Exists(Path.Combine(Library.DirectoryOf(hash), "audio.mp3")));
    }

    [Fact]
    public void ABeatmapThatWasNeverInstalledIsNotThere()
    {
        Assert.False(Library.Contains(BeatmapArchives.HashOf("insane")));
    }

    [Fact]
    public void AnUpdatedBeatmapIsNotThereAnyMore()
    {
        string oldHash = BeatmapArchives.HashOf("insane v1");
        string newHash = BeatmapArchives.HashOf("insane v2");
        Library.Install(oldHash, new MemoryStream(BeatmapArchives.Set("insane v1")));
        Directory.Move(Library.DirectoryOf(oldHash), Library.DirectoryOf(newHash));

        Assert.False(Library.Contains(newHash));
    }

    [Fact]
    public void InstallingAgainReplacesTheOldCopy()
    {
        string hash = BeatmapArchives.HashOf("insane");
        Library.Install(hash, new MemoryStream(BeatmapArchives.Set("insane")));
        File.WriteAllText(Path.Combine(Library.DirectoryOf(hash), "stale.txt"), "old");

        Library.Install(hash, new MemoryStream(BeatmapArchives.Set("insane")));

        Assert.False(File.Exists(Path.Combine(Library.DirectoryOf(hash), "stale.txt")));
    }

    [Fact]
    public void AnArchiveWithoutTheBeatmapIsRejectedAndLeavesNothingBehind()
    {
        string hash = BeatmapArchives.HashOf("insane");
        Library.Install(hash, new MemoryStream(BeatmapArchives.Set("insane")));

        Assert.Throws<InvalidDataException>(() => Library.Install(hash, new MemoryStream(BeatmapArchives.Set("easy"))));

        Assert.True(Library.Contains(hash));
        Assert.Single(Directory.GetDirectories(_songs));
    }

    [Fact]
    public void ACorruptArchiveIsRejected()
    {
        string hash = BeatmapArchives.HashOf("insane");

        Assert.Throws<InvalidDataException>(() => Library.Install(hash, new MemoryStream([1, 2, 3, 4])));

        Assert.False(Library.Contains(hash));
        Assert.Empty(Directory.GetDirectories(_songs));
    }

    [Fact]
    public void AnInstalledBeatmapIsNamedLikeDanserNamesIt()
    {
        const string insane = "osu file format v14\r\n\r\n[General]\r\nAudioFilename: audio.mp3\r\n\r\n" +
                              "[Metadata]\r\nTitle:Someone Special\r\nTitleUnicode:Someone Special\r\n" +
                              "Artist:tomatoism\r\nArtistUnicode:tomatoism\r\nCreator:mapper\r\n" +
                              "Version:Expert\r\n\r\n[Difficulty]\r\nVersion:not this one\r\n";
        string hash = BeatmapArchives.HashOf(insane);

        Library.Install(hash, new MemoryStream(BeatmapArchives.Set("[Metadata]\nTitle:Other\nVersion:Easy", insane)));

        Assert.Equal("tomatoism - Someone Special [Expert]", Library.NameOf(hash));
    }

    [Fact]
    public void ABeatmapWithoutATitleOrNotInstalledHasNoName()
    {
        string untitled = "[Metadata]\nArtist:someone\nVersion:Hard";
        string hash = BeatmapArchives.HashOf(untitled);
        Library.Install(hash, new MemoryStream(BeatmapArchives.Set(untitled)));

        Assert.Null(Library.NameOf(hash));
        Assert.Null(Library.NameOf(BeatmapArchives.HashOf("never installed")));
    }

    public void Dispose()
    {
        if (Directory.Exists(_songs))
            Directory.Delete(_songs, true);
    }
}
