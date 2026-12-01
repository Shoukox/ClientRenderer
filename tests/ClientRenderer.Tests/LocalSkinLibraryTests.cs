using ClientRenderer.RenderPipeline.Skins;
using System.IO.Compression;
using System.Text;

namespace ClientRenderer.Tests;

public sealed class LocalSkinLibraryTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("skin-library-tests-").FullName;
    private readonly LocalSkinLibrary _library;

    public LocalSkinLibraryTests()
    {
        _library = new LocalSkinLibrary(Path.Combine(_root, "skins"), Path.Combine(_root, "archives"));
    }

    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public void AnInstalledSkinHasItsFolderAndItsArchive()
    {
        byte[] osk = Osk(("skin.ini", "[General]"), ("cursor.png", "png"));

        _library.Install("abc", osk);

        Assert.True(_library.Contains("abc"));
        Assert.Equal("[General]", File.ReadAllText(Path.Combine(_library.DirectoryOf("abc"), "skin.ini")));
        Assert.Equal(osk, File.ReadAllBytes(_library.ArchiveOf("abc")));
        Assert.EndsWith(".osk", _library.EnsureArchive("abc"));
    }

    [Fact]
    public void ABrokenArchiveInstallsNothing()
    {
        Assert.Throws<InvalidDataException>(() => _library.Install("abc", [1, 2, 3, 4]));

        Assert.False(_library.Contains("abc"));
        Assert.False(File.Exists(_library.ArchiveOf("abc")));
        Assert.Empty(Directory.GetDirectories(Path.Combine(_root, "skins")));
    }

    [Fact]
    public void ASkinInstalledBeforeArchivesWereKeptGetsOneOnce()
    {
        string folder = _library.DirectoryOf("old");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "skin.ini"), "[General]");

        string archive = _library.EnsureArchive("old");

        using ZipArchive zip = ZipFile.OpenRead(archive);
        Assert.Equal(["skin.ini"], zip.Entries.Select(e => e.FullName));
        DateTime written = File.GetLastWriteTimeUtc(archive);
        Assert.Equal(archive, _library.EnsureArchive("old"));
        Assert.Equal(written, File.GetLastWriteTimeUtc(archive));
    }

    [Fact]
    public void TheIdIgnoresTheOskExtension()
    {
        Assert.Equal(LocalSkinLibrary.IdOf("My Skin"), LocalSkinLibrary.IdOf("My Skin.osk"));
        Assert.Equal(16, LocalSkinLibrary.IdOf("My Skin.osk").Length);
        Assert.NotEqual(LocalSkinLibrary.IdOf("My Skin.osk"), LocalSkinLibrary.IdOf("Other.osk"));
    }

    private static byte[] Osk(params (string Name, string Content)[] entries)
    {
        using MemoryStream stream = new MemoryStream();
        using (ZipArchive zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string name, string content) in entries)
            {
                using Stream entry = zip.CreateEntry(name).Open();
                entry.Write(Encoding.UTF8.GetBytes(content));
            }
        }

        return stream.ToArray();
    }
}
