using Newtonsoft.Json;

namespace ClientRenderer.RenderPipeline.Backends.Experimental.Configuration
{
    public class RecordOptionsObject
    {
        [JsonProperty("fps")] public int FrameRate = 60;
        [JsonProperty("resolution")] public string Resolution = "1280x720";
        [JsonProperty("renderer")] public string Renderer = "Auto";
    }
}
