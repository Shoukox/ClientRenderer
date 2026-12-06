using System.Text;
using ClientRenderer.RenderPipeline;
using OsuParsers.Enums;
using OsuParsers.Replays;
using OsuParsers.Replays.Objects;

namespace ClientRenderer.Tests;

public sealed class ReplayFilesTests
{
    [Fact]
    public void ALazerReplayWithDecimalLifeBarTimesIsRead()
    {
        byte[] file = ReplaceString(Osr(), "1000|1,", "255.63|1,");
        Assert.ThrowsAny<FormatException>(() => ReplayFiles.Decode(file));

        byte[] normalized = ReplayFiles.NormalizeLifeBar(file);
        Replay replay = ReplayFiles.Decode(normalized);

        Assert.Equal("Guest", replay.PlayerName);
        Assert.Equal("0123456789abcdef0123456789abcdef", replay.BeatmapMD5Hash);
        Assert.Equal([256, 2000], replay.LifeFrames.Select(frame => frame.Time));
        // Only the life bar changes: the frames after it are still all there.
        Assert.Equal(file.Length - ("255.63".Length - "256".Length), normalized.Length);
    }

    [Fact]
    public void AReplayWithoutDecimalLifeBarTimesIsLeftAsItIs()
    {
        byte[] file = Osr();

        Assert.Same(file, ReplayFiles.NormalizeLifeBar(file));
    }

    [Fact]
    public void AFileThatIsNoReplayIsLeftForTheDecoderToReject()
    {
        byte[] file = [1, 2, 3];

        Assert.Same(file, ReplayFiles.NormalizeLifeBar(file));
    }

    [Theory]
    [InlineData("255.63|1,2334.5|0.94,4460|1,", "256|1,2334|0.94,4460|1,")]
    [InlineData("27083|1,", "27083|1,")]
    [InlineData("", "")]
    public void OnlyDecimalLifeBarTimesChange(string lifeBar, string expected) =>
        Assert.Equal(expected, ReplayFiles.NormalizeLifeBar(lifeBar));

    private static byte[] Osr()
    {
        Replay replay = new Replay
        {
            Ruleset = Ruleset.Standard,
            OsuVersion = 30000019,
            BeatmapMD5Hash = "0123456789abcdef0123456789abcdef",
            PlayerName = "Guest",
            ReplayMD5Hash = "fedcba9876543210fedcba9876543210",
            Count300 = 10,
            ReplayScore = 1000,
            Combo = 10,
            ReplayTimestamp = new DateTime(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc),
            LifeFrames = [new LifeFrame { Time = 1000, Percentage = 1 }, new LifeFrame { Time = 2000, Percentage = 0.5f }],
            ReplayFrames =
            [
                new ReplayFrame { TimeDiff = 1000, X = 256, Y = 192 },
                new ReplayFrame { TimeDiff = 1000, X = 100, Y = 100 }
            ]
        };

        string path = Path.GetTempFileName();
        try
        {
            replay.Save(path);
            return File.ReadAllBytes(path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>Replaces the start of a short osu! string (under 128 bytes, so its length is one byte).</summary>
    private static byte[] ReplaceString(byte[] file, string oldStart, string newStart)
    {
        byte[] oldBytes = Encoding.UTF8.GetBytes(oldStart);
        int start = file.AsSpan().IndexOf(oldBytes);
        Assert.True(start > 1 && file[start - 2] == 0x0b && file[start - 1] < 0x80, "the start of a short osu! string");

        byte[] newBytes = Encoding.UTF8.GetBytes(newStart);
        byte length = (byte)(file[start - 1] - oldBytes.Length + newBytes.Length);
        return [..file[..(start - 1)], length, ..newBytes, ..file[(start + oldBytes.Length)..]];
    }
}
