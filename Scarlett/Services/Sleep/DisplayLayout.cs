using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Scarlett.Services.Sleep
{
    /// <summary>
    /// Windows' display layout (what Win+P picks) and the displays connected, through the display configuration API.
    /// Plain Win32, no WinRT and no logging, so the power button daemon can use it too. None of it needs elevation.
    /// Layout ids: <see cref="PanelOffRules.BuiltInOnly"/> 1, duplicate 2, extend 4, <see cref="PanelOffRules.SecondOnly"/> 8.
    /// </summary>
    internal static class DisplayLayout
    {
        private const uint QdcAllPaths = 1, QdcDatabaseCurrent = 4, SdcApply = 0x80;
        // Sizes of DISPLAYCONFIG_PATH_INFO and DISPLAYCONFIG_MODE_INFO.
        private const int PathSize = 72, ModeSize = 64;
        private const int ErrorInsufficientBuffer = 122;
        // DISPLAYCONFIG_OUTPUT_TECHNOLOGY of a built-in panel (as BuiltInDisplay reads it): internal, embedded DP, embedded UDI.
        private const uint TechInternal = 0x80000000, TechDisplayPortEmbedded = 11, TechUdiEmbedded = 13;

        /// <summary>The current layout id, or 0 when it can't be read.</summary>
        public static uint Current()
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (GetDisplayConfigBufferSizes(QdcDatabaseCurrent, out uint paths, out uint modes) != 0) return 0;
                IntPtr p = Marshal.AllocHGlobal((int)Math.Max(1u, paths) * PathSize), m = Marshal.AllocHGlobal((int)Math.Max(1u, modes) * ModeSize);
                try
                {
                    int error = QueryDisplayConfig(QdcDatabaseCurrent, ref paths, p, ref modes, m, out uint topology);
                    if (error == 0) return topology;
                    if (error != ErrorInsufficientBuffer) return 0; // else a display came or went between the two calls: ask again
                }
                finally { Marshal.FreeHGlobal(p); Marshal.FreeHGlobal(m); }
            }
            return 0;
        }

        /// <summary>Switch to a layout, as Win+P does. 0 on success, else a Windows error code. Takes up to about a second.</summary>
        public static int Apply(uint topology) => SetDisplayConfig(0, IntPtr.Zero, 0, IntPtr.Zero, topology | SdcApply);

        /// <summary>
        /// The displays connected right now, whether or not the desktop is on them: built-in panels and everything else
        /// (a monitor, a dock, the virtual display). Null when the configuration can't be read.
        /// </summary>
        public static (int BuiltIn, int Other)? Connected()
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (GetDisplayConfigBufferSizes(QdcAllPaths, out uint count, out uint modes) != 0) return null;
                var paths = new byte[Math.Max(1u, count) * PathSize];
                var modeBuffer = new byte[Math.Max(1u, modes) * ModeSize];
                int error = QueryDisplayConfig(QdcAllPaths, ref count, paths, ref modes, modeBuffer, IntPtr.Zero);
                if (error == ErrorInsufficientBuffer) continue;
                if (error != 0) return null;
                // Every source × target pairing is listed: count each available target once.
                var seen = new HashSet<(uint, int, uint)>();
                int builtIn = 0, other = 0;
                for (int i = 0; i < count; i++)
                {
                    int at = i * PathSize;
                    // targetInfo starts at 20: adapterId (8), id (4), modeInfoIdx (4), outputTechnology (4) ... targetAvailable at 60.
                    var target = (BitConverter.ToUInt32(paths, at + 20), BitConverter.ToInt32(paths, at + 24), BitConverter.ToUInt32(paths, at + 28));
                    if (BitConverter.ToInt32(paths, at + 60) == 0 || !seen.Add(target)) continue;
                    uint technology = BitConverter.ToUInt32(paths, at + 36);
                    if (technology is TechInternal or TechDisplayPortEmbedded or TechUdiEmbedded) builtIn++;
                    else other++;
                }
                return (builtIn, other);
            }
            return null;
        }

        [DllImport("user32.dll")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
        [DllImport("user32.dll")] private static extern int QueryDisplayConfig(uint flags, ref uint numPaths, IntPtr paths, ref uint numModes, IntPtr modes, out uint topology);
        [DllImport("user32.dll")] private static extern int QueryDisplayConfig(uint flags, ref uint numPaths, byte[] paths, ref uint numModes, byte[] modes, IntPtr topology);
        [DllImport("user32.dll")] private static extern int SetDisplayConfig(uint numPaths, IntPtr paths, uint numModes, IntPtr modes, uint flags);
    }
}
