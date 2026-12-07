using System;
using System.Runtime.InteropServices;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// Talks to ASUS's ATKACPI driver: the same channel Armoury Crate, G-Helper and Handheld Companion use
    /// to set power limits. Works from a normal (non-admin) process on the ROG Ally X.
    /// </summary>
    internal static class AsusAcpi
    {
        private const uint ControlCode = 0x0022240C;
        private const uint DSTS = 0x53545344; // read
        private const uint DEVS = 0x53564544; // write

        // AMD power limits (watts). Reads return only the "present" flag; values are write-only.
        public const uint SustainedLimit = 0x001200A3; // SPL
        public const uint SlowBoostLimit = 0x001200A0; // sPPT
        public const uint FastBoostLimit = 0x001200C1; // fPPT
        public const uint PerformanceMode = 0x00120075;

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr sa, uint creation, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(IntPtr h, uint code, byte[] inBuf, uint inLen, byte[] outBuf, uint outLen, out uint returned, IntPtr overlapped);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr h);

        private static readonly object Lock = new();
        private static IntPtr _handle = IntPtr.Zero;
        private static long _retryAt;
        private static int _openError;

        public static bool Available => Open() != IntPtr.Zero && IsPresent(SustainedLimit);

        private static IntPtr Open()
        {
            lock (Lock)
            {
                if (_handle != IntPtr.Zero) return _handle;
                // Other makers' PCs don't have the device, and sensors are read every second: ask again only now
                // and then, and say so once.
                if (Environment.TickCount64 < _retryAt) return IntPtr.Zero;
                var h = CreateFile(@"\\.\ATKACPI", 0xC0000000, 3, IntPtr.Zero, 3, 0x80, IntPtr.Zero);
                if (h == new IntPtr(-1))
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error != _openError) DebugLogger.Log($"[ACPI] open failed: {error}");
                    _openError = error;
                    _retryAt = Environment.TickCount64 + 10_000;
                    return IntPtr.Zero;
                }
                _openError = 0;
                _handle = h;
                return h;
            }
        }

        private static int? Call(uint method, byte[] args)
        {
            var h = Open();
            if (h == IntPtr.Zero) return null;
            var buf = new byte[8 + args.Length];
            BitConverter.GetBytes(method).CopyTo(buf, 0);
            BitConverter.GetBytes((uint)args.Length).CopyTo(buf, 4);
            args.CopyTo(buf, 8);
            var output = new byte[16];
            lock (Lock)
            {
                if (!DeviceIoControl(h, ControlCode, buf, (uint)buf.Length, output, (uint)output.Length, out _, IntPtr.Zero))
                {
                    DebugLogger.Log($"[ACPI] ioctl failed: {Marshal.GetLastWin32Error()}");
                    return null;
                }
            }
            return BitConverter.ToInt32(output, 0);
        }

        public static int? Get(uint device) => Call(DSTS, BitConverter.GetBytes(device));

        public static bool IsPresent(uint device) => Get(device) is int v && (v & 0x00010000) != 0;

        public static bool Set(uint device, int value) => Write(device, value) == 1;

        /// <summary>Write a value and return the firmware's answer (1 = accepted), or null when the call itself failed.</summary>
        public static int? Write(uint device, int value)
        {
            var args = new byte[8];
            BitConverter.GetBytes(device).CopyTo(args, 0);
            BitConverter.GetBytes(value).CopyTo(args, 4);
            var r = Call(DEVS, args);
            DebugLogger.Log($"[ACPI] set 0x{device:X8} = {value} → {r?.ToString() ?? "no answer"}");
            return r;
        }
    }
}
