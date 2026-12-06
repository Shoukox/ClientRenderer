namespace ClientRenderer.RenderPipeline.Beatmapsets;

/// <summary>Reads a beatmap's name from the <c>[Metadata]</c> section of its <c>.osu</c> file.</summary>
internal static class BeatmapNames
{
    /// <summary>"Artist - Title [Difficulty]", the way danser-go prints it; null when the file has no title.</summary>
    public static string? Read(IEnumerable<string> osuLines)
    {
        string? artist = null, title = null, version = null;
        bool inMetadata = false;
        foreach (string rawLine in osuLines)
        {
            string line = rawLine.Trim();
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                // The section ends the moment another one starts: nothing after it is metadata.
                if (inMetadata)
                    break;
                inMetadata = line == "[Metadata]";
                continue;
            }

            int separator = line.IndexOf(':');
            if (!inMetadata || separator <= 0)
                continue;

            string value = line[(separator + 1)..].Trim();
            switch (line[..separator].Trim())
            {
                case "Artist": artist = value; break;
                case "Title": title = value; break;
                case "Version": version = value; break;
            }
        }

        if (string.IsNullOrWhiteSpace(title))
            return null;

        string name = string.IsNullOrWhiteSpace(artist) ? title : $"{artist} - {title}";
        return string.IsNullOrWhiteSpace(version) ? name : $"{name} [{version}]";
    }
}
