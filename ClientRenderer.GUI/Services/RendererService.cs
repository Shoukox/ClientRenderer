using ClientRenderer.Connection;
using ClientRenderer.Logging;
using ClientRenderer.Startup;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace ClientRenderer.GUI.Services
{
    public enum RendererServiceState
    {
        Offline,
        Starting,
        Online,
        Failed
    }

    public readonly record struct RendererStatusSnapshot(RendererServiceState State, int ConsecutiveHeartbeatFailures);

    public sealed class RendererService : IDisposable
    {
        public static RendererService Instance => _instance.Value;
        private static readonly Lazy<RendererService> _instance = new(() => new RendererService());

        private readonly object _sync = new();
        private readonly SemaphoreSlim _restartGate = new(1, 1);
        private Task? _runTask;
        private CancellationTokenSource? _runCancellationTokenSource;
        private bool _disposed;
        private string? _currentEncoder;
        private string? _currentServerUrl;
        private RendererServiceState _state = RendererServiceState.Offline;
        private int _consecutiveHeartbeatFailures;

        public bool IsRenderingRightNow = false;

        /// <summary>This renderer's id on the server, once it has connected; null before.</summary>
        public int? RendererId { get; private set; }

        public event Action<RendererStatusSnapshot>? StatusChanged;

        public RendererStatusSnapshot Status
        {
            get
            {
                lock (_sync)
                    return new RendererStatusSnapshot(_state, _consecutiveHeartbeatFailures);
            }
        }

        public Task RunTask(string encoder, string serverUrl)
        {
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);

                _currentEncoder = encoder;
                _currentServerUrl = serverUrl;

                if (_runTask != null)
                    return _runTask;

                _runCancellationTokenSource = new CancellationTokenSource();
                setStatus(RendererServiceState.Starting, 0);
                _runTask = Task.Run(() => RunAsync(encoder, serverUrl, _runCancellationTokenSource.Token));
                return _runTask;
            }
        }

        /// <summary>
        /// Restarts the renderer and waits until it is no longer starting, or <paramref name="startTimeout"/> runs out:
        /// with the server down it never connects. Returns the state at that moment.
        /// </summary>
        public async Task<RendererServiceState> RestartAsync(TimeSpan startTimeout)
        {
            await _restartGate.WaitAsync().ConfigureAwait(false);
            try
            {
                string encoder;
                string serverUrl;

                lock (_sync)
                {
                    ObjectDisposedException.ThrowIf(_disposed, this);
                    encoder = _currentEncoder ?? App.SettingsProvider.Current.DefaultEncoder;
                    serverUrl = _currentServerUrl ?? App.SettingsProvider.Current.ServerUrl;
                }

                await stopInternalAsync().ConfigureAwait(false);
                Logger.Log("Renderer service stopped. Restarting...");
                _ = RunTask(encoder, serverUrl);

                DateTime deadline = DateTime.UtcNow + startTimeout;
                while (_state == RendererServiceState.Starting && DateTime.UtcNow < deadline)
                {
                    await Task.Delay(500).ConfigureAwait(false);
                    lock (_sync)
                    {
                        if (_disposed)
                            break;
                    }
                }

                return _state;
            }
            finally
            {
                _restartGate.Release();
            }
        }

        /// <summary>Stops the renderer; a job in progress goes back to the queue.</summary>
        public Task StopAsync() => stopInternalAsync();

        private async Task RunAsync(string encoder, string serverUrl, CancellationToken cancellationToken)
        {
            try
            {
                await RendererHost.RunAsync(serverUrl, encoder, new RendererHostObserver
                {
                    HeartbeatChanged = OnHeartbeatStatusChanged,
                    RenderingChanged = isRendering => IsRenderingRightNow = isRendering,
                    Connected = rendererId => RendererId = rendererId
                }, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                Logger.Log("Renderer service was canceled.");
            }
            catch (InvalidOperationException e)
            {
                Logger.LogError(e,
                    "Renderer service failed because the configuration or runtime dependencies are invalid.");
                setStatus(RendererServiceState.Failed, 0);
            }
            catch (Exception e)
            {
                Logger.LogError(e, "Unhandled renderer service exception.");
                setStatus(RendererServiceState.Failed, 0);
            }
            finally
            {
                lock (_sync)
                {
                    _runTask = null;
                    _runCancellationTokenSource?.Dispose();
                    _runCancellationTokenSource = null;
                }

                if (_state != RendererServiceState.Failed)
                {
                    setStatus(RendererServiceState.Offline, 0);
                }
            }
        }

        private void OnHeartbeatStatusChanged(HeartbeatStatus status)
        {
            setStatus(status.IsOnline ? RendererServiceState.Online : RendererServiceState.Offline,
                status.ConsecutiveFailures);
        }

        private async Task stopInternalAsync()
        {
            Task? runTask;
            CancellationTokenSource? cancellationTokenSource;

            lock (_sync)
            {
                runTask = _runTask;
                cancellationTokenSource = _runCancellationTokenSource;
            }

            cancellationTokenSource?.Cancel();
            Logger.Log("Renderer service stop requested.");

            if (runTask != null)
            {
                try
                {
                    await runTask.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    Logger.Log("Renderer service task was canceled.");
                }
                catch (AggregateException ex) when (ex.InnerExceptions.Count == 1 &&
                                                    ex.InnerException is OperationCanceledException)
                {
                    Logger.Log("Renderer service task was canceled.");
                }
            }
        }

        private void setStatus(RendererServiceState state, int consecutiveHeartbeatFailures)
        {
            Action<RendererStatusSnapshot>? handler = null;
            RendererStatusSnapshot snapshot;
            bool changed;

            lock (_sync)
            {
                changed = _state != state || _consecutiveHeartbeatFailures != consecutiveHeartbeatFailures;
                _state = state;
                _consecutiveHeartbeatFailures = consecutiveHeartbeatFailures;
                snapshot = new RendererStatusSnapshot(_state, _consecutiveHeartbeatFailures);
                if (changed)
                    handler = StatusChanged;
            }

            if (changed)
                handler?.Invoke(snapshot);
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed)
                    return;

                _disposed = true;
            }

            stopInternalAsync().GetAwaiter().GetResult();
            _restartGate.Dispose();
        }
    }
}
