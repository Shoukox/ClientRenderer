using System.IO.Compression;
using System.Security.Cryptography;

namespace ClientRenderer.RenderPipeline.Beatmapsets;

/// <summary>A beatmap hash is the MD5 of its <c>.osu</c> file, compared without regard to case.</summary>
internal static class BeatmapHashes
{
    public static bool DirectoryContains(string directoryPath, string beatmapHash)
        => FileIn(directoryPath, beatmapHash) is not null;

    /// <summary>The path of the <c>.osu</c> file with this hash in the folder, or null.</summary>
    public static string? FileIn(string directoryPath, string beatmapHash)
    {
        foreach (string path in Directory.EnumerateFiles(directoryPath, "*.osu", SearchOption.AllDirectories))
        {
            using FileStream file = File.OpenRead(path);
            if (Matches(file, beatmapHash))
                return path;
        }

        return null;
    }

    /// <summary>Throws <see cref="InvalidDataException"/> when the archive is not a valid zip.</summary>
    public static bool ArchiveContains(Stream archive, string beatmapHash)
    {
        archive.Position = 0;
        try
        {
            using ZipArchive zip = new ZipArchive(archive, ZipArchiveMode.Read, leaveOpen: true);
            foreach (ZipArchiveEntry entry in zip.Entries)
            {
                if (!entry.FullName.EndsWith(".osu", StringComparison.OrdinalIgnoreCase))
                    continue;

                using Stream osu = entry.Open();
                if (Matches(osu, beatmapHash))
                    return true;
            }

            return false;
        }
        finally
        {
            archive.Position = 0;
        }
    }

    private static bool Matches(Stream osu, string beatmapHash)
        => Convert.ToHexString(MD5.HashData(osu)).Equals(beatmapHash, StringComparison.OrdinalIgnoreCase);
}
