using ClientRenderer.Helpers;
using System;

namespace ClientRenderer.GUI.Services
{
    /// <summary>The "block sleep" setting: one hold on <see cref="SleepBlocker.Shared"/> while it is on.</summary>
    public static class KeepAwakeSetting
    {
        private static readonly object Sync = new();
        private static IDisposable? _hold;

        public static bool IsSupported => SleepBlocker.Shared.IsSupported;

        /// <summary>Turns the setting on or off; true when sleep is actually blocked now.</summary>
        public static bool Apply(bool enabled)
        {
            lock (Sync)
            {
                if (enabled && _hold == null)
                    _hold = SleepBlocker.Shared.Hold("the block sleep setting is on");
                else if (!enabled && _hold != null)
                {
                    _hold.Dispose();
                    _hold = null;
                }

                return SleepBlocker.Shared.IsActive;
            }
        }
    }
}
