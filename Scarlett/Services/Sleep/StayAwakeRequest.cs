using System;
using System.Runtime.InteropServices;

namespace Scarlett.Services.Sleep
{
    /// <summary>
    /// Keeps the device out of standby while download mode runs with the screen "off" (brightness 0, and where set up
    /// the built-in panel powered off with the desktop on a virtual display, see <see cref="PanelOff"/>): a
    /// display-required and system-required power request, so idle timers don't end the downloads. On Modern Standby
    /// the display turning off is what starts standby, which is why the panel is taken out of the desktop instead of
    /// being switched off. Released on Dispose.
    /// </summary>
    internal sealed class StayAwakeRequest : IDisposable
    {
        private const int DisplayRequired = 0, SystemRequired = 1;
        private IntPtr _handle;

        private StayAwakeRequest(IntPtr handle) => _handle = handle;

        /// <summary>The request, or null when Windows refused it (logged).</summary>
        public static StayAwakeRequest? Create(string reason)
        {
            var text = Marshal.StringToHGlobalUni(reason);
            try
            {
                var context = new REASON_CONTEXT { Version = 0, Flags = 0x1 /*POWER_REQUEST_CONTEXT_SIMPLE_STRING*/, SimpleReasonString = text };
                var handle = PowerCreateRequest(ref context);
                if (handle == IntPtr.Zero || handle == new IntPtr(-1))
                {
                    DebugLogger.Log($"[Sleep] power request not created: {Marshal.GetLastWin32Error()}");
                    return null;
                }
                var request = new StayAwakeRequest(handle);
                if (!PowerSetRequest(handle, DisplayRequired) || !PowerSetRequest(handle, SystemRequired))
                    DebugLogger.Log($"[Sleep] power request not fully set: {Marshal.GetLastWin32Error()}");
                return request;
            }
            finally { Marshal.FreeHGlobal(text); }
        }

        public void Dispose()
        {
            if (_handle == IntPtr.Zero) return;
            PowerClearRequest(_handle, DisplayRequired);
            PowerClearRequest(_handle, SystemRequired);
            CloseHandle(_handle);
            _handle = IntPtr.Zero;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct REASON_CONTEXT
        {
            public uint Version, Flags;
            public IntPtr SimpleReasonString;
            // The rest of the union (the detailed form) is unused with a simple string.
            public IntPtr Reserved1, Reserved2;
        }

        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr PowerCreateRequest(ref REASON_CONTEXT context);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool PowerSetRequest(IntPtr request, int type);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool PowerClearRequest(IntPtr request, int type);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    }
}
