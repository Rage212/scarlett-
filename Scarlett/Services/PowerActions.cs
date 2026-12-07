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

        private static readonly IntPtr HWND_BROADCAST = new(0xFFFF);
        private const uint WM_SYSCOMMAND = 0x0112;
        private static readonly IntPtr SC_MONITORPOWER = new(0xF170);

        /// <summary>
        /// The Ally uses Modern Standby: turning the display off is what the power button does,
        /// and lets Windows drop into its low-power sleep state.
        /// </summary>
        public static void Sleep()
        {
            if (Scarlett.Services.Sleep.SleepEngineMode.Upstream)
            {
                if (!Scarlett.Services.Sleep.SleepCoordinator.Request()) LegacySleep();
            }
            else EnhancedSleepService.RequestSleep();
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SendNotifyMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        internal static bool RequestDisplayOff() => SendNotifyMessage(HWND_BROADCAST, WM_SYSCOMMAND, SC_MONITORPOWER, new IntPtr(2));

        internal static void LegacySleep()
        {
            DebugLogger.Log("[Power] sleep");
            SendMessage(HWND_BROADCAST, WM_SYSCOMMAND, SC_MONITORPOWER, new IntPtr(2));
        }

        /// <summary>
        /// The same request, posted to one of Scarlett's own windows instead of broadcast to every window. A game frozen
        /// by Quick Resume can't answer a broadcast: it would hold the broadcast up, and act on it (sleeping the device
        /// again) the moment it is resumed.
        /// </summary>
        public static bool SleepFrom(IntPtr ownWindow)
        {
            if (ownWindow == IntPtr.Zero) return false;
            DebugLogger.Log("[Power] sleep (own window)");
            return PostMessage(ownWindow, WM_SYSCOMMAND, SC_MONITORPOWER, new IntPtr(2));
        }

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        /// <summary>Whether this PC can hibernate at all (the hibernation file exists and the firmware supports it).</summary>
        public static bool CanHibernate
        {
            get
            {
                try { return IsPwrHibernateAllowed(); }
                catch { return false; }
            }
        }

        [DllImport("powrprof.dll")]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool IsPwrHibernateAllowed();

        public static void Restart() => Shutdown("/r /t 0");

        public static void ShutDown() => Shutdown("/s /hybrid /t 0");

        private static void Shutdown(string args)
        {
            DebugLogger.Log($"[Power] shutdown {args}");
            Process.Start(new ProcessStartInfo("shutdown.exe", args) { CreateNoWindow = true, UseShellExecute = false });
        }
    }
}
