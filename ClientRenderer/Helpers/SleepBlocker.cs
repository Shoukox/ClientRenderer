using ClientRenderer.Logging;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace ClientRenderer.Helpers;

/// <summary>What keeps the computer awake on one platform.</summary>
internal interface ISleepInhibitor
{
    /// <summary>Starts blocking sleep; false when this machine cannot (no systemd-inhibit).</summary>
    bool Start();

    void Stop();
}

/// <summary>
/// Keeps the computer and the screen awake while anyone holds it: a running render, or the "block sleep" setting.
/// Holds are counted, so releasing one never undoes another. Windows uses <c>SetThreadExecutionState</c> on a thread of
/// its own (the state belongs to the thread that set it); Linux holds a <c>systemd-inhibit</c> lock.
/// </summary>
public sealed class SleepBlocker
{
    public static SleepBlocker Shared { get; } = new(CreatePlatformInhibitor());

    private readonly ISleepInhibitor? _inhibitor;
    private readonly object _sync = new();
    private int _holds;
    private bool _active;

    internal SleepBlocker(ISleepInhibitor? inhibitor)
    {
        _inhibitor = inhibitor;
    }

    /// <summary>False on platforms without a way to block sleep.</summary>
    public bool IsSupported => _inhibitor != null;

    /// <summary>True while sleep is actually blocked.</summary>
    public bool IsActive
    {
        get
        {
            lock (_sync)
                return _active;
        }
    }

    /// <summary>Blocks sleep until the returned handle is disposed.</summary>
    public IDisposable Hold(string reason)
    {
        lock (_sync)
        {
            if (_holds++ == 0 && _inhibitor != null)
            {
                _active = _inhibitor.Start();
                Logger.Log(_active
                    ? $"Sleep is blocked: {reason}."
                    : $"Could not block sleep ({reason}): this system offers no way to do it.");
            }
        }

        return new Handle(this);
    }

    private void Release()
    {
        lock (_sync)
        {
            if (--_holds > 0)
                return;

            if (_active)
            {
                _inhibitor!.Stop();
                _active = false;
                Logger.Log("Sleep is allowed again.");
            }
        }
    }

    private static ISleepInhibitor? CreatePlatformInhibitor()
    {
        if (OperatingSystem.IsWindows())
            return new WindowsInhibitor();
        if (OperatingSystem.IsLinux())
            return new LinuxInhibitor();
        return null;
    }

    private sealed class Handle(SleepBlocker owner) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                owner.Release();
        }
    }

    [SupportedOSPlatform("windows")]
    private sealed class WindowsInhibitor : ISleepInhibitor
    {
        private const uint Continuous = 0x80000000;
        private const uint SystemRequired = 0x00000001;
        private const uint DisplayRequired = 0x00000002;

        private readonly BlockingCollection<uint> _states = new();

        public WindowsInhibitor()
        {
            new Thread(() =>
            {
                foreach (uint state in _states.GetConsumingEnumerable())
                    SetThreadExecutionState(state);
            })
            { IsBackground = true, Name = "Sleep blocker" }.Start();
        }

        public bool Start()
        {
            _states.Add(Continuous | SystemRequired | DisplayRequired);
            return true;
        }

        public void Stop() => _states.Add(Continuous);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint SetThreadExecutionState(uint esFlags);
    }

    [SupportedOSPlatform("linux")]
    private sealed class LinuxInhibitor : ISleepInhibitor
    {
        private Process? _process;

        public bool Start()
        {
            try
            {
                // The lock lives as long as the child process; "sleep infinity" just keeps it alive.
                ProcessStartInfo startInfo = new ProcessStartInfo("systemd-inhibit")
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                foreach (string argument in (string[])["--what=sleep:idle", "--who=ClientRenderer",
                             "--why=Rendering osu! replays", "--mode=block", "sleep", "infinity"])
                    startInfo.ArgumentList.Add(argument);

                _process = Process.Start(startInfo);
                if (_process == null || _process.WaitForExit(500))
                {
                    Logger.LogWarning($"systemd-inhibit could not take the lock: {_process?.StandardError.ReadToEnd().Trim()}");
                    _process?.Dispose();
                    _process = null;
                    return false;
                }

                return true;
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                Logger.LogWarning($"systemd-inhibit is not available: {ex.Message}");
                return false;
            }
        }

        public void Stop()
        {
            if (_process == null)
                return;

            try
            {
                if (!_process.HasExited)
                    _process.Kill(entireProcessTree: true);
            }
            finally
            {
                _process.Dispose();
                _process = null;
            }
        }
    }
}
