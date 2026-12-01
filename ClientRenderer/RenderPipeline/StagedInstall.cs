using ClientRenderer.Logging;
using System.Formats.Tar;
using System.IO.Compression;

namespace ClientRenderer.RenderPipeline;

/// <summary>
/// Turns an archive into a folder without ever leaving a half-written one: the archive is unpacked next to the target,
/// checked, and only then swapped in by renaming. A failed install leaves the previous folder as it was. Used for the
/// backends, beatmapsets and skins.
/// </summary>
internal static class StagedInstall
{
    /// <summary>Installs from a <c>.zip</c> or <c>.tar.gz</c> file.</summary>
    public static void Install(string archivePath, string targetDirectory, Func<string, string?> findRoot,
        string expectedContent, IReadOnlyCollection<string> keep, CancellationToken cancellationToken)
    {
        bool tarGz = archivePath.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase);
        using FileStream archive = File.OpenRead(archivePath);
        Install(archive, tarGz, targetDirectory, findRoot, expectedContent, keep, cancellationToken);
    }

    /// <param name="archive">A zip archive, or a gzipped tar when <paramref name="tarGz"/>.</param>
    /// <param name="targetDirectory">The folder to replace; it may not exist yet.</param>
    /// <param name="findRoot">
    /// Gets the unpacked folder and returns the folder to install (it or one inside it), or null when the archive
    /// lacks <paramref name="expectedContent"/>.
    /// </param>
    /// <param name="expectedContent">What the archive must hold, for the error message.</param>
    /// <param name="keep">Entries of the current folder that survive the swap (danser's songs, skins, …).</param>
    /// <exception cref="InvalidDataException">The archive is broken or lacks the expected content.</exception>
    public static void Install(Stream archive, bool tarGz, string targetDirectory, Func<string, string?> findRoot,
        string expectedContent, IReadOnlyCollection<string> keep, CancellationToken cancellationToken)
    {
        targetDirectory = Path.GetFullPath(targetDirectory);
        string parent = Path.GetDirectoryName(targetDirectory)!;
        Directory.CreateDirectory(parent);

        // Next to the target, so that the swap is a rename on the same volume.
        string extractDirectory = Path.Combine(parent, $".{Path.GetFileName(targetDirectory)}.staging-{Guid.NewGuid():N}");
        try
        {
            Extract(archive, tarGz, extractDirectory);
            cancellationToken.ThrowIfCancellationRequested();

            string stagedDirectory = findRoot(extractDirectory)
                ?? throw new InvalidDataException($"The archive does not contain {expectedContent}.");

            Swap(targetDirectory, stagedDirectory, keep);
        }
        finally
        {
            TryDelete(extractDirectory);
        }
    }

    /// <summary>For releases that put their files in the archive root or in a folder named after the runtime.</summary>
    public static string? RootHolding(string extractDirectory, string fileName) =>
        new[] { extractDirectory, Path.Combine(extractDirectory, "win-x64"), Path.Combine(extractDirectory, "linux-x64") }
            .FirstOrDefault(directory => File.Exists(Path.Combine(directory, fileName)));

    private static void Extract(Stream archive, bool tarGz, string directory)
    {
        Directory.CreateDirectory(directory);
        if (archive.CanSeek)
            archive.Position = 0;

        if (tarGz)
        {
            using GZipStream gzip = new GZipStream(archive, CompressionMode.Decompress, leaveOpen: true);
            TarFile.ExtractToDirectory(gzip, directory, overwriteFiles: true);
        }
        else
        {
            ZipFile.ExtractToDirectory(archive, directory, overwriteFiles: true);
        }
    }

    private static void Swap(string targetDirectory, string stagedDirectory, IReadOnlyCollection<string> keep)
    {
        List<string> carried = [];
        try
        {
            foreach (string entry in keep)
            {
                string current = Path.Combine(targetDirectory, entry);
                string staged = Path.Combine(stagedDirectory, entry);
                if (!Directory.Exists(current) && !File.Exists(current))
                    continue;

                TryDelete(staged);
                MoveEntry(current, staged);
                carried.Add(entry);
            }

            string backup = $"{targetDirectory}.backup-{Guid.NewGuid():N}";
            bool hadTarget = Directory.Exists(targetDirectory);
            if (hadTarget)
                Directory.Move(targetDirectory, backup);

            try
            {
                Directory.Move(stagedDirectory, targetDirectory);
            }
            catch
            {
                if (hadTarget)
                    Directory.Move(backup, targetDirectory);
                throw;
            }

            if (hadTarget && !TryDelete(backup))
                Logger.LogWarning($"Could not delete the previous copy at: {backup}");
        }
        catch
        {
            // The swap did not happen: give the current folder its entries back.
            if (Directory.Exists(stagedDirectory) && Directory.Exists(targetDirectory))
            {
                foreach (string entry in carried)
                    MoveEntry(Path.Combine(stagedDirectory, entry), Path.Combine(targetDirectory, entry));
            }

            throw;
        }
    }

    private static void MoveEntry(string from, string to)
    {
        if (Directory.Exists(from))
            Directory.Move(from, to);
        else
            File.Move(from, to);
    }

    private static bool TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, true);
            else if (File.Exists(path))
                File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
