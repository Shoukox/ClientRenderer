using Newtonsoft.Json;

namespace ClientRenderer.RenderPipeline.Backends.Experimental.Configuration
{
    public class OutputOptionsObject
    {
        [JsonProperty("pixel_format")] public string PixelFormat = "RGB";
    }
}
