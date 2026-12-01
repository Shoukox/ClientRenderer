using ClientRenderer.RenderPipeline.Backends.Danser;
using System.Diagnostics;

using ExperimentalPaths = ClientRenderer.RenderPipeline.Backends.Experimental.ExperimentalRenderer;

namespace ClientRenderer.RenderPipeline.Tools;

/// <summary>
/// An external tool (see <c>CONTEXT.md</c>): what <see cref="ToolProcess"/> needs to start it.
/// </summary>
/// <param name="Name">For logs and error messages.</param>
/// <param name="LibraryDirectory">
/// Shared libraries the tool loads (a bundled ffmpeg). On Linux it is put first on <c>LD_LIBRARY_PATH</c> when it
/// exists; Windows finds them next to the executable on its own.
/// </param>
internal sealed record ExternalTool(string Name, string ExecutablePath, string WorkingDirectory, string? LibraryDirectory = null)
{
    private const string LibraryPathVariable = "LD_LIBRARY_PATH";

    public ProcessStartInfo CreateStartInfo(IEnumerable<string> arguments) =>
        CreateStartInfo(arguments, OperatingSystem.IsLinux());

    internal ProcessStartInfo CreateStartInfo(IEnumerable<string> arguments, bool isLinux)
    {
        ProcessStartInfo startInfo = new ProcessStartInfo
        {
            FileName = ExecutablePath,
            WorkingDirectory = WorkingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = false
        };

        foreach (string argument in arguments)
            startInfo.ArgumentList.Add(argument);

        if (isLinux && LibraryDirectory != null && Directory.Exists(LibraryDirectory))
        {
            string? current = startInfo.Environment.TryGetValue(LibraryPathVariable, out string? value) ? value : null;
            startInfo.Environment[LibraryPathVariable] = string.IsNullOrWhiteSpace(current)
                ? LibraryDirectory
                : string.Join(Path.PathSeparator, LibraryDirectory, current);
        }

        return startInfo;
    }
}

/// <summary>The external tools of this renderer. Paths come from the wrappers and may change at startup (<c>.exe</c>).</summary>
internal static class ExternalTools
{
    public static ExternalTool Danser => new("danser-go", DanserGo.DanserGoPath, DanserGo.DanserGoDirectoryPath,
        Path.Combine(DanserGo.DanserGoDirectoryPath, "ffmpeg"));

    /// <summary>Finds its ffmpeg libraries through its own config (<c>LibrariesPath</c>).</summary>
    public static ExternalTool ExperimentalRenderer => new("Experimental Renderer",
        ExperimentalPaths.ExperimentalRendererPath,
        ExperimentalPaths.ExperimentalRendererDirectoryPath);

    /// <summary>The ffmpeg bundled with the experimental renderer, or the system one on PATH.</summary>
    public static ExternalTool Ffmpeg => new("ffmpeg", ExperimentalPaths.FfmpegPath,
        ExperimentalPaths.ExperimentalRendererDirectoryPath,
        ExperimentalPaths.FfmpegDirectoryPath);

    /// <inheritdoc cref="Ffmpeg"/>
    public static ExternalTool Ffprobe => new("ffprobe", ExperimentalPaths.FfprobePath,
        ExperimentalPaths.ExperimentalRendererDirectoryPath,
        ExperimentalPaths.FfmpegDirectoryPath);
}
