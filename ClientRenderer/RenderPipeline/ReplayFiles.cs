using System.Globalization;
using System.Text;
using OsuParsers.Decoders;
using OsuParsers.Replays;

namespace ClientRenderer.RenderPipeline;

/// <summary>
/// Makes .osr files from osu!lazer readable for OsuParsers, which only understands what osu!stable writes. The same
/// fix lives in SosuBot (<c>ReplayFileCompatibility.NormalizeLifeBar</c>), so a replay the bot accepts also renders.
/// </summary>
public static class ReplayFiles
{
    // Header before the life bar: mode (byte), version (int), three strings, six hit counts (ushort),
    // total score (int), max combo (ushort), perfect (byte) and mods (int).
    private const int HitCountsToModsSize = 6 * sizeof(ushort) + sizeof(int) + sizeof(ushort) + sizeof(byte) + sizeof(int);
    private const byte StringPresent = 0x0b;

    /// <summary>Decodes a replay; the bytes must already be <see cref="NormalizeLifeBar(byte[])">normalized</see>.</summary>
    public static Replay Decode(byte[] replay)
    {
        using MemoryStream stream = new MemoryStream(replay, writable: false);
        return ReplayDecoder.Decode(stream);
    }

    /// <summary>
    /// osu!lazer writes the times of the life bar graph with decimals ("255.63|1"), and OsuParsers reads them with
    /// <see cref="Convert.ToInt32(string)" /> and throws. Returns the file with those times rounded to whole
    /// milliseconds and everything else byte for byte; the file itself when there is nothing to change or it is
    /// not a replay at all, so the decoder can report that as usual.
    /// </summary>
    public static byte[] NormalizeLifeBar(byte[] replay)
    {
        try
        {
            int position = 1 + sizeof(int);
            for (int i = 0; i < 3; i++)
                position = ReadString(replay, position, out _);
            position += HitCountsToModsSize;

            int lifeBarStart = position;
            int lifeBarEnd = ReadString(replay, position, out string? lifeBar);
            if (lifeBar is null)
                return replay;

            string normalized = NormalizeLifeBar(lifeBar);
            if (normalized == lifeBar)
                return replay;

            byte[] encoded = EncodeString(normalized);
            byte[] result = new byte[lifeBarStart + encoded.Length + (replay.Length - lifeBarEnd)];
            replay.AsSpan(0, lifeBarStart).CopyTo(result);
            encoded.CopyTo(result, lifeBarStart);
            replay.AsSpan(lifeBarEnd).CopyTo(result.AsSpan(lifeBarStart + encoded.Length));
            return result;
        }
        catch (Exception exception) when (exception is ArgumentOutOfRangeException or IndexOutOfRangeException
                                              or FormatException)
        {
            return replay;
        }
    }

    /// <summary>"255.63|1,2334.24|0.94" becomes "256|1,2334|0.94"; the HP values stay as they are.</summary>
    public static string NormalizeLifeBar(string lifeBar) =>
        string.Join(',', lifeBar.Split(',').Select(point =>
        {
            int separator = point.IndexOf('|');
            if (separator <= 0)
                return point;

            string time = point[..separator];
            return time.Contains('.') &&
                   double.TryParse(time, NumberStyles.Float, CultureInfo.InvariantCulture, out double milliseconds)
                ? Math.Round(milliseconds).ToString("0", CultureInfo.InvariantCulture) + point[separator..]
                : point;
        }));

    /// <summary>Reads an osu! string (0x00, or 0x0b + ULEB128 length + UTF-8) and returns the position after it.</summary>
    private static int ReadString(byte[] data, int position, out string? text)
    {
        byte marker = data[position++];
        if (marker == 0)
        {
            text = null;
            return position;
        }

        if (marker != StringPresent)
            throw new FormatException("not an osu! string");

        int length = 0;
        for (int shift = 0; ; shift += 7)
        {
            byte part = data[position++];
            length |= (part & 0x7f) << shift;
            if (part < 0x80)
                break;
            if (shift > 28)
                throw new FormatException("string length is too long");
        }

        if (length < 0 || position + length > data.Length)
            throw new IndexOutOfRangeException();
        text = Encoding.UTF8.GetString(data, position, length);
        return position + length;
    }

    private static byte[] EncodeString(string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        List<byte> result = new List<byte>(bytes.Length + 6) { StringPresent };
        uint length = (uint)bytes.Length;
        do
        {
            byte part = (byte)(length & 0x7f);
            length >>= 7;
            result.Add(length == 0 ? part : (byte)(part | 0x80));
        } while (length != 0);

        result.AddRange(bytes);
        return result.ToArray();
    }
}
