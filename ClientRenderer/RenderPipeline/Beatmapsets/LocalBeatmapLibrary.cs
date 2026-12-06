namespace ClientRenderer.RenderPipeline.Beatmapsets;

/// <summary>
/// The extracted beatmapsets on disk, which danser-go reads as its songs folder. Each requested beatmap gets its own
/// folder <c>{beatmapHash}.osz</c>, even when two beatmaps come from the same set.
/// </summary>
public sealed class LocalBeatmapLibrary(string songsDirectory)
{
    public string DirectoryOf(string beatmapHash) => Path.Combine(songsDirectory, $"{beatmapHash}.osz");

    /// <summary>True when the beatmap's folder exists and still holds this exact version of the beatmap.</summary>
    public bool Contains(string beatmapHash)
    {
        string directoryPath = DirectoryOf(beatmapHash);
        return Directory.Exists(directoryPath) && BeatmapHashes.DirectoryContains(directoryPath, beatmapHash);
    }

    /// <summary>
    /// The beatmap's name as danser-go prints it, "Artist - Title [Difficulty]", from the <c>.osu</c> file with this
    /// hash; null when the beatmap is not there or its file names nothing. The render's name on the site comes from
    /// here, so it does not depend on which backend renders.
    /// </summary>
    public string? NameOf(string beatmapHash)
    {
        string directoryPath = DirectoryOf(beatmapHash);
        if (!Directory.Exists(directoryPath) || BeatmapHashes.FileIn(directoryPath, beatmapHash) is not { } path)
            return null;

        return BeatmapNames.Read(File.ReadLines(path));
    }

    /// <summary>
    /// Extracts the archive into the beatmap's folder, replacing an older copy. The folder only changes once the
    /// archive is fully extracted and holds the beatmap; otherwise throws <see cref="InvalidDataException"/> and
    /// leaves the library as it was.
    /// </summary>
    public void Install(string beatmapHash, Stream archive) =>
        StagedInstall.Install(archive, tarGz: false, DirectoryOf(beatmapHash),
            root => BeatmapHashes.DirectoryContains(root, beatmapHash) ? root : null,
            $"beatmap {beatmapHash}", keep: [], CancellationToken.None);
}
