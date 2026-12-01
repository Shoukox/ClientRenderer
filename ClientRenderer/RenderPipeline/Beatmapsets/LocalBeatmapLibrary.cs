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
    /// Extracts the archive into the beatmap's folder, replacing an older copy. The folder only changes once the
    /// archive is fully extracted and holds the beatmap; otherwise throws <see cref="InvalidDataException"/> and
    /// leaves the library as it was.
    /// </summary>
    public void Install(string beatmapHash, Stream archive) =>
        StagedInstall.Install(archive, tarGz: false, DirectoryOf(beatmapHash),
            root => BeatmapHashes.DirectoryContains(root, beatmapHash) ? root : null,
            $"beatmap {beatmapHash}", keep: [], CancellationToken.None);
}
