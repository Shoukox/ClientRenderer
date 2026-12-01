using ClientRenderer.Logging;

namespace ClientRenderer.Startup;

/// <summary>What a cleanup freed, and how many files it had to leave because something still used them.</summary>
public readonly record struct DownloadsCleanupResult(long FreedBytes, int SkippedFiles);

/// <summary>
/// Frees disk space taken by <c>downloads/</c>: replays of past jobs and the <c>.osz</c>/<c>.osk</c> archives kept for
/// the experimental renderer. All of it comes back on demand (archives are rebuilt from danser's folders), so the
/// next jobs only get slower, never fail. Do not run it during a render: the job reads these files.
/// </summary>
public static class DownloadsCleanup
{
    public static string Directory => AppStoragePaths.GetDownloadsRootDirectory();

    public static long Size() => Size(Directory);

    public static DownloadsCleanupResult Clean() => Clean(Directory);

    internal static long Size(string directory) =>
        System.IO.Directory.Exists(directory)
            ? new DirectoryInfo(directory).EnumerateFiles("*", SearchOption.AllDirectories).Sum(file => SafeLength(file))
            : 0;

    internal static DownloadsCleanupResult Clean(string directory)
    {
        if (!System.IO.Directory.Exists(directory))
            return new DownloadsCleanupResult(0, 0);

        long freed = 0;
        int skipped = 0;
        foreach (FileInfo file in new DirectoryInfo(directory).EnumerateFiles("*", SearchOption.AllDirectories).ToList())
        {
            long length = SafeLength(file);
            try
            {
                file.Delete();
                freed += length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                skipped++;
                Logger.LogWarning($"Could not delete {file.FullName}: {ex.Message}");
            }
        }

        // Empty folders last, deepest first; a folder that still holds a skipped file stays.
        foreach (DirectoryInfo folder in new DirectoryInfo(directory).EnumerateDirectories("*", SearchOption.AllDirectories)
                     .OrderByDescending(d => d.FullName.Length).ToList())
        {
            try
            {
                if (!folder.EnumerateFileSystemInfos().Any())
                    folder.Delete();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Something just started using it.
            }
        }

        Logger.Log($"Downloads cleaned: {freed / 1024.0 / 1024.0:0.0} MB freed, {skipped} files in use were kept.");
        return new DownloadsCleanupResult(freed, skipped);
    }

    private static long SafeLength(FileInfo file)
    {
        try
        {
            return file.Length;
        }
        catch (IOException)
        {
            return 0;
        }
    }
}
