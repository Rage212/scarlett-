using Scarlett.Models;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Scarlett.Services
{
    /// <summary>
    /// Talking to the running game for the in-game menu: find its window, pause it with a key press,
    /// give it focus back, ask it to close (like its own Quit) or force close it, and grab a blurred
    /// still of the screen for the menu's background.
    /// </summary>
    public static class GameSession
    {
        /// <summary>
        /// The game's biggest top-level window. Normally only visible ones count; includeHidden also finds a
        /// window Windows has hidden behind a "Not responding" placeholder (a game frozen for a while).
        /// </summary>
        public static IntPtr MainWindow(Game g, bool includeHidden = false) => MainWindow(new HashSet<int>(PowerService.GameProcessIds(g)), includeHidden);

        internal static IntPtr MainWindow(IReadOnlySet<int> pids, bool includeHidden = false)
        {
            IntPtr best = IntPtr.Zero;
            long bestArea = 0;
            EnumWindows((h, _) =>
            {
                if ((!includeHidden && !IsWindowVisible(h)) || GetWindow(h, 4 /*GW_OWNER*/) != IntPtr.Zero) return true;
                GetWindowThreadProcessId(h, out uint pid);
                if (!pids.Contains((int)pid)) return true;
                GetWindowRect(h, out var r);
                long area = (long)(r.Right - r.Left) * (r.Bottom - r.Top);
                if (includeHidden && (r.Right - r.Left < 640 || r.Bottom - r.Top < 360)) return true; // skip helper windows
                if (area > bestArea) { bestArea = area; best = h; }
                return true;
            }, IntPtr.Zero);
            return best;
        }

        public static bool IsForeground(IntPtr hwnd) => hwnd != IntPtr.Zero && GetForegroundWindow() == hwnd;

        /// <summary>Hold the game's last presented frame while the menu owns input.</summary>
        public static IDisposable? TryFreezeWindow(IntPtr hwnd)
        {
            GetWindowThreadProcessId(hwnd, out uint pid);
            return TryFreezeProcess(pid);
        }

        internal static IDisposable? TryFreezeProcess(uint pid)
        {
            if (pid <= 4 || pid == Environment.ProcessId) return null;
            using var process = OpenProcess(0x0800 | 0x0200, false, pid); // SUSPEND_RESUME | SET_INFORMATION
            if (process.IsInvalid) return null;
            var status = NtCreateProcessStateChange(out var state, 0x001F0001, IntPtr.Zero, process, 0);
            if (status >= 0)
            {
                status = NtChangeProcessState(state, process, 0, IntPtr.Zero, 0, 0);
                if (status >= 0)
                {
                    // Closing this handle undoes the freeze, including if Scarlett exits unexpectedly.
                    return state;
                }
            }
            state?.Dispose();
            DebugLogger.Log($"[GameMenu] game freeze unavailable (0x{status:X8})");
            return null;
        }

        public static bool IsRunning(Game g) => PowerService.GameProcessIds(g).Count > 0;

        /// <summary>When the game's oldest process started (for "playing for 1 h 12 min").</summary>
        public static DateTime? StartedAt(Game g)
        {
            DateTime? first = null;
            foreach (var pid in PowerService.GameProcessIds(g))
            {
                try
                {
                    using var p = Process.GetProcessById(pid);
                    var t = p.StartTime;
                    if (first == null || t < first) first = t;
                }
                catch { }
            }
            return first;
        }

        /// <summary>
        /// Press a key for the foreground window (Esc pauses almost every PC game). It's held for ~60 ms:
        /// engines like Unity check the keyboard once per frame and miss a press shorter than a frame.
        /// </summary>
        public static void TapKey(ushort vk)
        {
            var down = new[] { new INPUT { type = 1, ki = new KEYBDINPUT { wVk = vk, wScan = (ushort)MapVirtualKey(vk, 0) } } };
            var up = new[] { new INPUT { type = 1, ki = new KEYBDINPUT { wVk = vk, wScan = (ushort)MapVirtualKey(vk, 0), dwFlags = 2 /*KEYUP*/ } } };
            SendInput(1, down, Marshal.SizeOf<INPUT>());
            System.Threading.Thread.Sleep(60);
            SendInput(1, up, Marshal.SizeOf<INPUT>());
        }

        public const ushort VkEscape = 0x1B;

        internal static int ForegroundProcessId
        {
            get
            {
                GetWindowThreadProcessId(GetForegroundWindow(), out var pid);
                return (int)pid;
            }
        }

        internal static void SetMappedKey(ushort vk, bool down)
        {
            var scan = MapVirtualKey(vk, 4); // MAPVK_VK_TO_VSC_EX keeps the extended-key prefix
            uint flags = (scan & 0xFF00) == 0xE000 ? 1u : 0u;
            if (!down) flags |= 2;
            var input = new INPUT { type = 1, ki = new KEYBDINPUT { wVk = vk, wScan = (ushort)(scan & 0xFF), dwFlags = flags } };
            SendInput(1, new[] { input }, Marshal.SizeOf<INPUT>());
        }

        /// <summary>
        /// Move the mouse by a relative amount (gyro aiming), injected the same way as the mapped keys. Games that read
        /// raw mouse input get these counts as they are; the desktop cursor follows Windows' pointer speed. False when
        /// Windows refused it (a game running as administrator doesn't take input from Scarlett). Called a few hundred
        /// times a second while aiming, so it allocates nothing: the one INPUT is passed by reference (it is blittable,
        /// so it is pinned in place, not copied) and its size is worked out once.
        /// </summary>
        internal static bool MoveMouse(int dx, int dy)
        {
            var input = new INPUT { type = 0 /*INPUT_MOUSE*/, mi = new MOUSEINPUT { dx = dx, dy = dy, dwFlags = 0x0001 /*MOUSEEVENTF_MOVE*/ } };
            return SendOneInput(1, ref input, InputSize) == 1;
        }

        private static readonly int InputSize = Marshal.SizeOf<INPUT>();

        /// <summary>Ask every window of the game to close, the same as clicking its X (games save and exit).</summary>
        public static void RequestClose(Game g)
        {
            var pids = new HashSet<int>(PowerService.GameProcessIds(g, exactManual: true));
            EnumWindows((h, _) =>
            {
                GetWindowThreadProcessId(h, out uint pid);
                if (pids.Contains((int)pid) && IsWindowVisible(h)) PostMessage(h, 0x0010 /*WM_CLOSE*/, IntPtr.Zero, IntPtr.Zero);
                return true;
            }, IntPtr.Zero);
            DebugLogger.Log($"[GameMenu] asked {g.Name} to close ({pids.Count} processes)");
        }

        public static void ForceClose(Game g)
        {
            foreach (var pid in PowerService.GameProcessIds(g, exactManual: true))
            {
                try { using var p = Process.GetProcessById(pid); p.Kill(entireProcessTree: true); }
                catch { }
            }
            DebugLogger.Log($"[GameMenu] force closed {g.Name}");
        }

        // ── Win32 ───────────────────────────────────────────────────────

        private delegate bool EnumProc(IntPtr h, IntPtr l);
        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Explicit, Size = 40)]
        private struct INPUT { [FieldOffset(0)] public uint type; [FieldOffset(8)] public KEYBDINPUT ki; [FieldOffset(8)] public MOUSEINPUT mi; }

        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc cb, IntPtr l);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h, uint cmd);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] private static extern uint SendInput(uint n, INPUT[] inputs, int size);
        [DllImport("user32.dll", EntryPoint = "SendInput")] private static extern uint SendOneInput(uint n, ref INPUT input, int size);
        [DllImport("user32.dll")] private static extern uint MapVirtualKey(uint code, uint type);
        [DllImport("kernel32.dll")] private static extern SafeFileHandle OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("ntdll.dll")] private static extern int NtCreateProcessStateChange(out SafeFileHandle state, uint access, IntPtr attrs, SafeFileHandle process, ulong reserved);
        [DllImport("ntdll.dll")] private static extern int NtChangeProcessState(SafeFileHandle state, SafeFileHandle process, int change, IntPtr extra, nuint extraLength, ulong reserved);
    }
}
