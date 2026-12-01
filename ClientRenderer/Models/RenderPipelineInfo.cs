using ClientRenderer.RenderPipeline.Backends;
using OsuParsers.Replays;

namespace ClientRenderer.Models
{
    public class RenderPipelineInfo
    {
        public required RenderJob RenderJob { get; set; }
        /// <summary>Chosen once the replay is known. The download stages read <see cref="IRenderBackend.NeedsArchives"/>.</summary>
        public IRenderBackend Backend { get; set; } = default!;
        /// <summary>Null for autoplay.</summary>
        public Replay? DecodedReplay { get; set; }
        public byte[] ReplayAsBytes { get; set; } = default!;
        public string ChosenRenderingEncoder { get; set; } = default!;
        public int? BeatmapId { get; set; }
        public string BeatmapHash { get; set; } = default!;
        public string ReplayPath { get; set; } = default!;
        public string VideoPath { get; set; } = default!;
        public string BeatmapsetOszPath { get; set; } = default!;
        public string BeatmapsetDirectoryPath { get; set; } = default!;
        public string SkinOskPath { get; set; } = default!;
        public string HashedSkinName { get; set; } = default!;
        public long FileTimeNow { get; set; } = DateTime.Now.ToFileTime();
    }
}
