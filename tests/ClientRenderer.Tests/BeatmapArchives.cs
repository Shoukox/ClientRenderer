using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace ClientRenderer.Tests;

/// <summary>Builds small beatmapset archives in memory.</summary>
internal static class BeatmapArchives
{
    public static string HashOf(string osuContent) => Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(osuContent))).ToLowerInvariant();

    /// <param name="osuFiles">Contents of the .osu files in the set.</param>
    public static byte[] Set(params string[] osuFiles)
    {
        using MemoryStream stream = new MemoryStream();
        using (ZipArchive zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            for (int i = 0; i < osuFiles.Length; i++)
                Write(zip, $"diff {i}.osu", osuFiles[i]);

            Write(zip, "audio.mp3", new string('a', 4096));
        }

        return stream.ToArray();
    }

    private static void Write(ZipArchive zip, string name, string content)
    {
        using StreamWriter writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
        writer.Write(content);
    }
}
