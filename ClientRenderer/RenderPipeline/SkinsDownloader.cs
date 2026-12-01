using ClientRenderer.Abstractions;
using ClientRenderer.Logging;
using ClientRenderer.Models;
using ClientRenderer.RenderPipeline.Backends.Danser;
using ClientRenderer.RenderPipeline.Skins;
using ClientRenderer.Startup;
using System.Text;

namespace ClientRenderer.RenderPipeline
{
    /// <summary>
    /// Pipeline stage: makes the job's skin available locally, downloading it from the server when needed, and points
    /// the backend at it.
    /// </summary>
    public class SkinsDownloader(LocalSkinLibrary library) : ISkinsDownloader
    {
        public SkinsDownloader()
            : this(new LocalSkinLibrary(Path.Combine(DanserGo.DanserGoDirectoryPath, "skins"), AppStoragePaths.GetDownloadsDirectory("skins")))
        {
        }

        public async Task DownloadSkin(RenderPipelineInfo info, IServerConnection serverConnection, CancellationToken cancellationToken)
        {
            int jobId = info.RenderJob.JobId;
            string skinName = info.RenderJob.RenderSettings.SkinName;
            info.RenderJob.RenderSettings.Encoder = info.ChosenRenderingEncoder;
            Logger.Log($"[JobId:{jobId}] Using renderer encoder: {info.ChosenRenderingEncoder}");

            // SkinName is "default" (the backends' built-in skin) or a server skin file name ending in .osk.
            if (!skinName.EndsWith(".osk", StringComparison.OrdinalIgnoreCase))
            {
                info.SkinOskPath = string.Empty;
                return;
            }

            try
            {
                string id = LocalSkinLibrary.IdOf(skinName);
                if (library.Contains(id))
                {
                    Logger.Log($"[JobId:{jobId}] Skin already exists locally: {skinName}");
                }
                else
                {
                    // On the server the file is HEX(ASCII(SkinName)) with ".osk" once more.
                    string serverFileName = Convert.ToHexString(Encoding.ASCII.GetBytes(skinName)) + ".osk";
                    Logger.Log($"[JobId:{jobId}] Skin: {skinName}. Downloading skin...");
                    library.Install(id, await serverConnection.DownloadSkin(serverFileName, cancellationToken));
                    Logger.Log($"[JobId:{jobId}] Skin extracted to: {library.DirectoryOf(id)}");
                }

                info.HashedSkinName = id;
                info.SkinOskPath = info.Backend.NeedsArchives ? library.EnsureArchive(id) : library.ArchiveOf(id);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                Logger.LogError(ex, $"[JobId:{jobId}] Failed to prepare skin: {skinName}");
                throw;
            }
        }
    }
}
