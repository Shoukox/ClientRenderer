using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace ClientRenderer.RenderPipeline.Skins;

/// <summary>
/// The skins on disk. danser-go reads a skin as the extracted folder <c>{skinsDirectory}/{id}</c>; the experimental
/// renderer imports the archive <c>{archivesDirectory}/{id}.osk</c>. A skin is installed whole or not at all.
/// </summary>
public sealed class LocalSkinLibrary(string skinsDirectory, string archivesDirectory)
{
    /// <summary>
    /// The local id of a server skin: the first 16 hex characters of the SHA-256 of its name without <c>.osk</c>.
    /// danser-go's config names the skin by this id.
    /// </summary>
    public static string IdOf(string skinFileName)
    {
        string name = skinFileName.EndsWith(".osk", StringComparison.OrdinalIgnoreCase) ? skinFileName[..^4] : skinFileName;
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..16].ToLowerInvariant();
    }

    public string DirectoryOf(string id) => Path.Combine(skinsDirectory, id);

    public string ArchiveOf(string id) => Path.Combine(archivesDirectory, $"{id}.osk");

    /// <summary>True when the skin's folder exists. Installs are atomic, so an existing folder is complete.</summary>
    public bool Contains(string id) => Directory.Exists(DirectoryOf(id));

    /// <summary>
    /// Extracts the <c>.osk</c> into the skin's folder and keeps the archive. Throws <see cref="InvalidDataException"/>
    /// for a broken archive and leaves the library as it was.
    /// </summary>
    public void Install(string id, byte[] osk)
    {
        using MemoryStream archive = new MemoryStream(osk, writable: false);
        StagedInstall.Install(archive, tarGz: false, DirectoryOf(id), root => root, "a skin", keep: [], CancellationToken.None);
        WriteAtomically(ArchiveOf(id), stream => stream.Write(osk));
    }

    /// <summary>
    /// The skin's <c>.osk</c>. Skins installed before the library kept archives get one built from their folder once.
    /// </summary>
    public string EnsureArchive(string id)
    {
        string archivePath = ArchiveOf(id);
        if (!File.Exists(archivePath))
            WriteAtomically(archivePath, stream => ZipFile.CreateFromDirectory(DirectoryOf(id), stream));

        return archivePath;
    }

    private static void WriteAtomically(string path, Action<Stream> write)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (FileStream stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write))
                write(stream);

            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }
}
