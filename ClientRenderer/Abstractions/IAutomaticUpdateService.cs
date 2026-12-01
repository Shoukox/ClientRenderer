namespace ClientRenderer.Abstractions;

public interface IAutomaticUpdateService
{
    /// <summary>Installs an available update and restarts; false when there is none or the check failed.</summary>
    Task<bool> CheckForUpdatesAsync(CancellationToken cancellationToken = default);

    /// <summary>An update was downloaded during a render and waits for the job to end.</summary>
    bool HasPendingUpdate { get; }
}
