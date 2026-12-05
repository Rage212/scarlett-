using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Scarlett.Services
{
    /// <summary>Sleep / restart / shut down.</summary>
    public static class PowerActions
    {
        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SendNotifyMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        private static readonly IntPtr HWND_BROADCAST = new(0xFFFF);
        private const uint WM_SYSCOMMAND = 0x0112;
        private static readonly IntPtr SC_MONITORPOWER = new(0xF170);

        /// <summary>
        /// The Ally uses Modern Standby: turning the display off is what the power button does,
        /// and lets Windows drop into its low-power sleep state.
        /// </summary>
        public static void Sleep() => EnhancedSleepService.RequestSleep();

        internal static bool RequestDisplayOff() =>
            SendNotifyMessage(HWND_BROADCAST, WM_SYSCOMMAND, SC_MONITORPOWER, new IntPtr(2));

        internal static void LegacySleep()
        {
            DebugLogger.Log("[Power] sleep");
            SendMessage(HWND_BROADCAST, WM_SYSCOMMAND, SC_MONITORPOWER, new IntPtr(2));
        }

        public static void Restart() => Shutdown("/r /t 0");

        public static void ShutDown() => Shutdown("/s /hybrid /t 0");

        private static void Shutdown(string args)
        {
            DebugLogger.Log($"[Power] shutdown {args}");
            Process.Start(new ProcessStartInfo("shutdown.exe", args) { CreateNoWindow = true, UseShellExecute = false });
        }
    }
}
