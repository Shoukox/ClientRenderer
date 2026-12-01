using Newtonsoft.Json;

using ClientRenderer.Startup;

namespace ClientRenderer.RenderPipeline.Backends.Experimental
{
    public static class ExperimentalRenderer
    {
        public static string ExperimentalRendererPath = Path.Combine(AppStoragePaths.GetBackendsDirectory(), "experimental-renderer", "osu-replay-viewer");
        public readonly static string ExperimentalRendererDirectoryPath = Path.GetDirectoryName(ExperimentalRendererPath)!;
        public static string FfmpegDirectoryPath => Path.Combine(ExperimentalRendererDirectoryPath, "ffmpeg");
        public static string FfmpegPath => ResolveToolPath("ffmpeg");
        public static string FfprobePath => ResolveToolPath("ffprobe");
        public readonly static string ConfigPath = Path.Combine(ExperimentalRendererDirectoryPath, "orv_config.json");


        public static bool ExperimentalRendererExists() => File.Exists(ExperimentalRendererPath);

        private static string ResolveToolPath(string toolName)
        {
            string executableName = OperatingSystem.IsWindows() ? $"{toolName}.exe" : toolName;
            string bundledPath = Path.Combine(FfmpegDirectoryPath, executableName);

            // Windows releases normally contain FFmpeg in the renderer
            // directory. Linux releases may rely on the system FFmpeg, so
            // let Process resolve the bare executable name through PATH when
            // no bundled binary is present.
            return File.Exists(bundledPath) ? bundledPath : executableName;
        }

        public static void AdjustExperimentalRendererPath(OperatingSystem operatingSystem)
        {
            if (operatingSystem.Platform == PlatformID.Win32NT)
            {
                if (!ExperimentalRendererPath.EndsWith(".exe"))
                {
                    ExperimentalRendererPath += ".exe";
                }
            }
        }
        public static void AdjustConfig(ExperimentalRendererConfiguration configuration)
        {
            File.WriteAllText(ConfigPath, JsonConvert.SerializeObject(configuration, Formatting.Indented));
        }
    }
}
