using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using Windows.Gaming.Input;

namespace Scarlett.Services
{
    /// <summary>
    /// Reads Xbox-compatible controllers while another window (the game) is in front. XInput and Windows.Gaming.Input
    /// only deliver input to the foreground app, and the in-game menu deliberately leaves the game in front. Raw Input
    /// with RIDEV_INPUTSINK does reach background windows (the same way <see cref="AllyButtons"/> hears the Command
    /// Center button), so this listens to the controller's HID reports and decodes them with the HID parser.
    /// Only XInput-compatible HID controllers ("IG_" in the device path) are read: their button order is the standard
    /// Xbox one (A, B, X, Y, LB, RB, View, Menu, LS, RS). Other pads (a DualSense) number their buttons differently.
    /// </summary>
    internal static class BackgroundGamepad
    {
        internal readonly record struct Reading(GamepadButtons Buttons, double X, double Y, double LeftTrigger, double RightTrigger);

        private static readonly object Lock = new();
        private static readonly Dictionary<IntPtr, Reading> Readings = new();
        private static readonly Dictionary<IntPtr, Device?> Devices = new();
        private static Thread? _thread;
        private static WndProc? _proc;
        private static IntPtr _window;
        private static volatile bool _active;
        private static volatile bool _menuInput;
        private static bool _shortcutInput;
        // Gyro aiming's hold button: needs the triggers too, as the menu does.
        private static volatile bool _gyroInput;
        private static bool _registered;
        private static int _chordSeen;
        private static int _logged;

        internal static void SetActive(bool active)
        {
            _menuInput = active;
            UpdateActive();
        }

        internal static void SetShortcutActive(bool active)
        {
            _shortcutInput = active;
            UpdateActive();
        }

        /// <summary>Gyro aiming watches its hold button (a trigger or bumper) while the game is in front.</summary>
        internal static void SetGyroActive(bool active)
        {
            _gyroInput = active;
            UpdateActive();
        }

        private static void UpdateActive()
        {
            bool active = _menuInput || _shortcutInput || _gyroInput;
            if (_active == active) return;
            _active = active;
            if (!active)
            {
                lock (Lock) Readings.Clear();
                Interlocked.Exchange(ref _chordSeen, 0);
            }
            var window = Interlocked.CompareExchange(ref _window, IntPtr.Zero, IntPtr.Zero);
            if (window != IntPtr.Zero) PostMessage(window, UpdateRegistration, IntPtr.Zero, IntPtr.Zero);
            if (!active || _thread != null) return;
            _thread = new Thread(Run) { IsBackground = true, Name = "BackgroundGamepad" };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
        }

        private const GamepadButtons MenuChord = GamepadButtons.Menu | GamepadButtons.View;

        /// <summary>
        /// View and Menu are down together, or were since the last call: a quick press can start and end between
        /// two polls, so every report that shows it is remembered until asked for.
        /// </summary>
        internal static bool TakeMenuChord()
        {
            bool seen = Interlocked.Exchange(ref _chordSeen, 0) != 0;
            lock (Lock)
            {
                foreach (var reading in Readings.Values)
                    if ((reading.Buttons & MenuChord) == MenuChord) return true;
            }
            return seen;
        }

        /// <summary>Every listened-to controller's latest state, combined.</summary>
        public static Reading Current
        {
            get
            {
                lock (Lock)
                {
                    GamepadButtons buttons = 0;
                    double x = 0, y = 0, lt = 0, rt = 0;
                    foreach (var r in Readings.Values)
                    {
                        buttons |= r.Buttons;
                        if (Math.Abs(r.X) > Math.Abs(x)) x = r.X;
                        if (Math.Abs(r.Y) > Math.Abs(y)) y = r.Y;
                        lt = Math.Max(lt, r.LeftTrigger);
                        rt = Math.Max(rt, r.RightTrigger);
                    }
                    return new Reading(buttons, x, y, lt, rt);
                }
            }
        }

        private static void Run()
        {
            try
            {
                _proc = WindowProc;
                var wc = new WNDCLASSEX { cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(), lpfnWndProc = _proc, lpszClassName = "ScarlettBackgroundGamepad", hInstance = GetModuleHandle(null) };
                RegisterClassEx(ref wc);
                var hwnd = CreateWindowEx(0, "ScarlettBackgroundGamepad", "", 0, 0, 0, 0, 0, new IntPtr(-3) /* HWND_MESSAGE */, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
                if (hwnd == IntPtr.Zero) return;
                Interlocked.Exchange(ref _window, hwnd);
                UpdateDevices(hwnd);
                while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
                {
                    TranslateMessage(ref msg);
                    DispatchMessage(ref msg);
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Pad] background controller input failed: {ex.Message}");
            }
        }

        private static IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            if (msg == UpdateRegistration) { UpdateDevices(hwnd); return IntPtr.Zero; }
            if (msg == 0x00FE /* WM_INPUT_DEVICE_CHANGE */ && wParam.ToInt64() == 2 /* GIDC_REMOVAL */)
            {
                lock (Lock)
                {
                    Readings.Remove(lParam);
                    if (Devices.Remove(lParam, out var device)) device?.Release();
                }
            }
            if (_active && msg == 0x00FF /* WM_INPUT */)
            {
                try { Read(lParam); }
                catch (Exception ex) { if (_logged++ < 3) DebugLogger.Log($"[Pad] report failed: {ex.Message}"); }
            }
            return DefWindowProc(hwnd, msg, wParam, lParam);
        }

        private static void UpdateDevices(IntPtr hwnd)
        {
            bool active = _active;
            if (active == _registered) return;
            var target = active ? hwnd : IntPtr.Zero;
            uint flags = active ? RidevInputSink | 0x00002000 /* RIDEV_DEVNOTIFY */ : 0x00000001 /* RIDEV_REMOVE */;
            var devices = new[]
            {
                new RAWINPUTDEVICE { usUsagePage = 0x01, usUsage = 0x05, dwFlags = flags, hwndTarget = target },
                new RAWINPUTDEVICE { usUsagePage = 0x01, usUsage = 0x04, dwFlags = flags, hwndTarget = target },
            };
            if (RegisterRawInputDevices(devices, (uint)devices.Length, (uint)Marshal.SizeOf<RAWINPUTDEVICE>()))
            {
                _registered = active;
                if (!active)
                {
                    lock (Lock)
                    {
                        foreach (var device in Devices.Values) device?.Release();
                        Devices.Clear();
                    }
                }
            }
            else DebugLogger.Log($"[Pad] background controller registration failed ({Marshal.GetLastWin32Error()})");
        }

        private static void Read(IntPtr handle)
        {
            uint size = 0, header = (uint)Marshal.SizeOf<RAWINPUTHEADER>();
            GetRawInputData(handle, RidInput, IntPtr.Zero, ref size, header);
            if (size == 0) return;
            var buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                if (GetRawInputData(handle, RidInput, buffer, ref size, header) != size) return;
                var head = Marshal.PtrToStructure<RAWINPUTHEADER>(buffer);
                if (head.dwType != 2 /* RIM_TYPEHID */) return;
                if (DeviceFor(head.hDevice) is not { } device) return;

                int sizeHid = Marshal.ReadInt32(buffer, (int)header);
                int count = Marshal.ReadInt32(buffer, (int)header + 4);
                if (sizeHid <= 0 || count <= 0) return;
                var report = new byte[sizeHid];
                // The latest report is the last one in the batch.
                Marshal.Copy(buffer + (int)header + 8 + sizeHid * (count - 1), report, 0, sizeHid);
                var reading = device.Decode(report, _menuInput || _gyroInput);
                lock (Lock)
                {
                    if (!_active) return;
                    Readings[head.hDevice] = reading;
                }
                if ((reading.Buttons & MenuChord) == MenuChord) Interlocked.Exchange(ref _chordSeen, 1);
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        private static Device? DeviceFor(IntPtr handle)
        {
            lock (Lock)
                if (Devices.TryGetValue(handle, out var known)) return known;
            var device = Device.Open(handle);
            lock (Lock) Devices[handle] = device;
            return device;
        }

        /// <summary>One controller: its HID description (preparsed data) and where its axes and hat switch are.</summary>
        private sealed class Device
        {
            private readonly IntPtr _preparsed;
            // Every value control the controller declares, by (usage page, usage): the link collection it sits in
            // (Xbox pads put each stick in its own) and its logical range.
            private readonly Dictionary<(ushort Page, ushort Usage), (ushort Link, int Min, int Max)> _values = new();
            private readonly ushort[] _usages = new ushort[32];

            private Device(IntPtr preparsed) => _preparsed = preparsed;

            public void Release() => Marshal.FreeHGlobal(_preparsed);

            public static Device? Open(IntPtr handle)
            {
                uint length = 0;
                GetRawInputDeviceInfo(handle, RidiDeviceName, IntPtr.Zero, ref length);
                var name = Marshal.AllocHGlobal((int)length * 2 + 2);
                string path;
                try
                {
                    GetRawInputDeviceInfo(handle, RidiDeviceName, name, ref length);
                    path = Marshal.PtrToStringUni(name) ?? "";
                }
                finally { Marshal.FreeHGlobal(name); }
                if (!path.Contains("IG_", StringComparison.OrdinalIgnoreCase)) return null; // not an Xbox-compatible pad

                uint size = 0;
                GetRawInputDeviceInfo(handle, RidiPreparsedData, IntPtr.Zero, ref size);
                if (size == 0) return null;
                var preparsed = Marshal.AllocHGlobal((int)size);
                if (GetRawInputDeviceInfo(handle, RidiPreparsedData, preparsed, ref size) != size) { Marshal.FreeHGlobal(preparsed); return null; }

                var device = new Device(preparsed);
                var caps = new byte[64];
                if (HidP_GetCaps(preparsed, caps) == HidpStatusSuccess)
                {
                    ushort valueCount = BitConverter.ToUInt16(caps, 48);
                    var values = new byte[Math.Max(1, (int)valueCount) * 72];
                    if (valueCount > 0 && HidP_GetValueCaps(0 /* input */, values, ref valueCount, preparsed) == HidpStatusSuccess)
                    {
                        var layout = new List<string>();
                        for (int i = 0; i < valueCount; i++)
                        {
                            int at = i * 72;
                            ushort page = BitConverter.ToUInt16(values, at), link = BitConverter.ToUInt16(values, at + 6);
                            bool isRange = values[at + 12] != 0;
                            ushort first = BitConverter.ToUInt16(values, at + 56), last = isRange ? BitConverter.ToUInt16(values, at + 58) : first;
                            int min = BitConverter.ToInt32(values, at + 40), max = BitConverter.ToInt32(values, at + 44);
                            int bits = BitConverter.ToUInt16(values, at + 18);
                            if (max < min && bits is > 0 and < 32) max = (int)((1u << bits) - 1); // unsigned ranges declared as signed
                            for (ushort u = first; u <= last && u >= first; u++)
                            {
                                device._values.TryAdd((page, u), (link, min, max));
                                layout.Add($"{page:X2}:{u:X2}@{link} {min}..{max}");
                            }
                        }
                        DebugLogger.Log($"[Pad] controller values: {string.Join(", ", layout)}");
                    }
                }
                DebugLogger.Log($"[Pad] background controller: {path}");
                return device;
            }

            private byte[] _report = Array.Empty<byte>();
            private int _logged;
            private bool _wasMoved;

            public Reading Decode(byte[] report, bool full)
            {
                _report = report;
                GamepadButtons buttons = 0;
                uint count = (uint)_usages.Length;
                if (HidP_GetUsages(0, 0x09, 0, _usages, ref count, _preparsed, report, (uint)report.Length) == HidpStatusSuccess)
                {
                    for (int i = 0; i < count; i++)
                    {
                        buttons |= _usages[i] switch
                        {
                            1 => GamepadButtons.A,
                            2 => GamepadButtons.B,
                            3 => GamepadButtons.X,
                            4 => GamepadButtons.Y,
                            5 => GamepadButtons.LeftShoulder,
                            6 => GamepadButtons.RightShoulder,
                            7 => GamepadButtons.View,
                            8 => GamepadButtons.Menu,
                            9 => GamepadButtons.LeftThumbstick,
                            10 => GamepadButtons.RightThumbstick,
                            _ => GamepadButtons.None,
                        };
                    }
                }

                if (!full) return new Reading(buttons, 0, 0, 0, 0);

                // D-pad: a hat switch, 0 = up, going clockwise in eighths; anything outside the range = centered.
                if (Value(0x39) is (int hat, var (min, max)) && hat >= min && hat <= max)
                {
                    int direction = (hat - min) * 8 / (max - min + 1);
                    if (direction is 7 or 0 or 1) buttons |= GamepadButtons.DPadUp;
                    if (direction is 1 or 2 or 3) buttons |= GamepadButtons.DPadRight;
                    if (direction is 3 or 4 or 5) buttons |= GamepadButtons.DPadDown;
                    if (direction is 5 or 6 or 7) buttons |= GamepadButtons.DPadLeft;
                }

                double x = Axis(0x30), y = -Axis(0x31); // left stick; HID Y grows downward, XInput's grows upward
                var (lt, rt) = Triggers();
                bool moved = buttons != 0 || Math.Abs(x) > 0.55 || Math.Abs(y) > 0.55 || lt > 0.5 || rt > 0.5;
                if (moved != _wasMoved && moved && _logged < 16)
                {
                    _logged++;
                    DebugLogger.Log($"[Pad] background input: usages [{string.Join(",", _usages[..(int)count])}] hat {Value(0x39)?.Value} stick {x:0.00},{y:0.00} triggers {lt:0.00},{rt:0.00} -> {buttons}");
                }
                _wasMoved = moved;
                return new Reading(buttons, x, y, lt, rt);
            }

            private (int Value, (int Min, int Max) Range)? Value(ushort usage, ushort page = 0x01)
            {
                if (!_values.TryGetValue((page, usage), out var control)) return null;
                return HidP_GetUsageValue(0, page, control.Link, usage, out uint value, _preparsed, _report, (uint)_report.Length) == HidpStatusSuccess
                    ? ((int)value, (control.Min, control.Max)) : null;
            }

            private bool Has(ushort usage, ushort page = 0x01) => _values.ContainsKey((page, usage));

            private double Axis(ushort usage) => Value(usage) is (int v, var (min, max)) && max > min ? Math.Clamp((v - min) * 2.0 / (max - min) - 1, -1, 1) : 0;
            private double Trigger(ushort usage, ushort page = 0x01) => Value(usage, page) is (int v, var (min, max)) && max > min ? Math.Clamp((v - min) / (double)(max - min), 0, 1) : 0;

            // Triggers. The Ally (like Xbox pads under DirectInput) shares one axis, Z, between them: it rests in the
            // middle, the left trigger pushes it up and the right one down. Some pads report them separately instead,
            // as Brake / Accelerator (simulation page) or Z / Rz.
            private (double Left, double Right) Triggers()
            {
                if (Has(0xC5, 0x02) || Has(0xC4, 0x02)) return (Trigger(0xC5, 0x02), Trigger(0xC4, 0x02));
                if (Has(0x35)) return (Trigger(0x32), Trigger(0x35));
                double z = Axis(0x32);
                return (Math.Max(0, z), Math.Max(0, -z));
            }
        }

        private const uint RidevInputSink = 0x00000100, RidInput = 0x10000003, RidiDeviceName = 0x20000007, RidiPreparsedData = 0x20000005;
        private const uint UpdateRegistration = 0x8001;
        private const int HidpStatusSuccess = 0x00110000;

        private delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WNDCLASSEX
        {
            public uint cbSize, style;
            public WndProc lpfnWndProc;
            public int cbClsExtra, cbWndExtra;
            public IntPtr hInstance, hIcon, hCursor, hbrBackground;
            public string? lpszMenuName, lpszClassName;
            public IntPtr hIconSm;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTDEVICE { public ushort usUsagePage, usUsage; public uint dwFlags; public IntPtr hwndTarget; }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTHEADER { public uint dwType, dwSize; public IntPtr hDevice, wParam; }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassEx(ref WNDCLASSEX wc);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowEx(uint exStyle, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
        [DllImport("user32.dll")] private static extern IntPtr DefWindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
        [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG msg);
        [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref MSG msg);
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] devices, uint count, uint size);
        [DllImport("user32.dll")] private static extern uint GetRawInputData(IntPtr handle, uint command, IntPtr data, ref uint size, uint headerSize);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint GetRawInputDeviceInfo(IntPtr device, uint command, IntPtr data, ref uint size);
        [DllImport("hid.dll")] private static extern int HidP_GetCaps(IntPtr preparsed, byte[] caps);
        [DllImport("hid.dll")] private static extern int HidP_GetValueCaps(int reportType, byte[] caps, ref ushort length, IntPtr preparsed);
        [DllImport("hid.dll")] private static extern int HidP_GetUsages(int reportType, ushort usagePage, ushort link, ushort[] usages, ref uint length, IntPtr preparsed, byte[] report, uint reportLength);
        [DllImport("hid.dll")] private static extern int HidP_GetUsageValue(int reportType, ushort usagePage, ushort link, ushort usage, out uint value, IntPtr preparsed, byte[] report, uint reportLength);
    }
}
