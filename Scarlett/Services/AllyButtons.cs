using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Scarlett.Services
{
    /// <summary>
    /// Listens to the ROG Ally's extra buttons (ASUS HID device) in the background, the way AnyFSE does,
    /// so the Library button can open Scarlett's Library. Events arrive on a background thread.
    /// Clicks come from the buttons' vendor collection (MI_02 COL01, <c>5A &lt;code&gt;</c>: Library 147, Command Center
    /// 166, each a pulse followed by a zero). Holds come from the controller chip's own keyboard interface (MI_03): on a
    /// ROG Xbox Ally X (0B05:1B4C, measured 2026-12-05 with the Armoury Crate SE service stopped) holding a button for
    /// about a second types F21 (Command Center) or F22 (Library) as a down and an up 1 ms apart, and sends no click
    /// code; see <see cref="AllyButtonGestures"/>. So on an Ally the listener also takes keyboards (input sink only,
    /// never RIDEV_NOLEGACY, so typing is unaffected), acts only on keys from the ASUS controller, and drops every other
    /// keyboard's keys unread. What the older Allys' chip types for a hold is not yet known.
    /// On a Legion Go it listens to Lenovo's controller instead (<see cref="LegionButtons"/>) and reports Legion L
    /// as the Library button and Legion R as the Command Center button, so the rest of Scarlett treats them alike.
    /// </summary>
    public static partial class AllyButtons
    {
        // Button codes (second byte of the HID report). On the Xbox Ally models the Library button
        // reports 147, and on some firmware 56 (the old "Armoury Crate" code).
        public const byte LibraryPress = AllyButtonGestures.LibraryPress, LegacyAcPress = AllyButtonGestures.ArmouryCratePress;
        /// <summary>The Command Center / Armoury Crate button (left side on the Xbox Ally models).</summary>
        public const byte CommandCenterPress = AllyButtonGestures.CommandCenterPress;

        /// <summary>A button was pressed (the chip reports clicks, not presses and releases).</summary>
        public static event Action<byte>? Pressed;
        /// <summary>A button with a hold shortcut was held (its press code). Arrives on a background thread, like <see cref="Pressed"/>.</summary>
        public static event Action<byte>? Held;
        /// <summary>Which buttons (by press code) have a hold shortcut right now. Asked on the listener's thread. Null: none.</summary>
        public static Func<byte, bool>? HasHold { get; set; }

        private static Thread? _thread;
        private static WndProc? _proc; // keep the delegate alive
        private static readonly AllyButtonGestures _gestures = new();

        /// <summary>Act as if a button was pressed, or held (testing).</summary>
        public static void Simulate(byte code, bool held = false) => (held ? Held : Pressed)?.Invoke(code);

        public static void Start()
        {
            if (_thread != null) return;
            try
            {
                var flag = System.IO.Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "dev-button-log");
                _rawLog = System.IO.File.Exists(flag);
            }
            catch { }
            _thread = new Thread(Run) { IsBackground = true, Name = "AllyButtons" };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
        }

        private static void Run()
        {
            DebugLogger.Log("[AllyButtons] starting");
            try
            {
                if (Power.LegionModel.Current != null) { RunLegion(); return; }
                var device = FindDevice(out var usagePage, out var usage);
                if (device == IntPtr.Zero)
                {
                    DebugLogger.Log("[AllyButtons] ASUS button device not found");
                    return;
                }
                _proc = WindowProc;
                var wc = new WNDCLASSEX { cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(), lpfnWndProc = _proc, lpszClassName = "ScarlettAllyButtons", hInstance = GetModuleHandle(null) };
                RegisterClassEx(ref wc);
                var hwnd = CreateWindowEx(0, "ScarlettAllyButtons", "", 0, 0, 0, 0, 0, new IntPtr(-3) /* HWND_MESSAGE */, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
                DebugLogger.Log($"[AllyButtons] window 0x{hwnd:X} (err {Marshal.GetLastWin32Error()}), usage page 0x{usagePage:X4} usage 0x{usage:X4}");
                var rid = new RAWINPUTDEVICE { usUsagePage = usagePage, usUsage = usage, dwFlags = 0x00000100 /* RIDEV_INPUTSINK */, hwndTarget = hwnd };
                if (!RegisterRawInputDevices(new[] { rid }, 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>()))
                {
                    DebugLogger.Log($"[AllyButtons] RegisterRawInputDevices failed: {Marshal.GetLastWin32Error()}");
                    return;
                }
                DebugLogger.Log($"[AllyButtons] listening (usage page 0x{usagePage:X4}, usage 0x{usage:X4})");
                // The chip's keyboard types the holds. Registered even if it isn't listed yet (it may come and go with
                // the controller's mode). Input sink only, never RIDEV_NOLEGACY: typing everywhere stays exactly as it was.
                if (Power.AllyModel.Current != null || _rawLog)
                {
                    var keys = new RAWINPUTDEVICE { usUsagePage = 0x01, usUsage = 0x06, dwFlags = 0x00000100 /* RIDEV_INPUTSINK */, hwndTarget = hwnd };
                    bool keyboardOn = RegisterRawInputDevices(new[] { keys }, 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
                    DebugLogger.Log(keyboardOn ? "[AllyButtons] listening to the controller's keyboard for holds"
                        : $"[AllyButtons] keyboard registration failed: {Marshal.GetLastWin32Error()}");
                }
                if (_rawLog) StartRawLog(hwnd, usagePage, usage);
                while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
                {
                    TranslateMessage(ref msg);
                    DispatchMessage(ref msg);
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[AllyButtons] failed: {ex.Message}");
            }
            finally
            {
                if (_rawLog) StopRawLog();
            }
        }

        // ── Legion Go ───────────────────────────────────────────────────

        private const int LegionBufferSize = 4096;
        private static IntPtr _legionBuffer;
        private static LegionButtons.Buttons _legionHeld;
        // Which Legion controller each HID device is (null: some other device with the same usage). The controller
        // comes back as a new device when it changes mode, so devices are looked up as their reports arrive.
        private static readonly System.Collections.Generic.Dictionary<IntPtr, Power.LegionControllerKind?> _legionDevices = new();

        private static void RunLegion()
        {
            LogLegionDevices();
            _legionBuffer = Marshal.AllocHGlobal(LegionBufferSize);
            _proc = LegionWindowProc;
            var wc = new WNDCLASSEX { cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(), lpfnWndProc = _proc, lpszClassName = "ScarlettLegionButtons", hInstance = GetModuleHandle(null) };
            RegisterClassEx(ref wc);
            var hwnd = CreateWindowEx(0, "ScarlettLegionButtons", "", 0, 0, 0, 0, 0, new IntPtr(-3) /* HWND_MESSAGE */, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
            var rid = new RAWINPUTDEVICE { usUsagePage = LegionButtons.UsagePage, usUsage = LegionButtons.Usage, dwFlags = 0x00000100 /* RIDEV_INPUTSINK */, hwndTarget = hwnd };
            if (!RegisterRawInputDevices(new[] { rid }, 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>()))
            {
                DebugLogger.Log($"[AllyButtons] Legion: RegisterRawInputDevices failed: {Marshal.GetLastWin32Error()}");
                return;
            }
            DebugLogger.Log($"[AllyButtons] Legion: listening (usage page 0x{LegionButtons.UsagePage:X4}, usage 0x{LegionButtons.Usage:X4})");
            while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
        }

        private static IntPtr LegionWindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            if (msg == 0x00FF /* WM_INPUT */)
            {
                // The controller reports continuously (sticks, motion), so nothing is allocated per report.
                uint size = LegionBufferSize;
                uint header = (uint)Marshal.SizeOf<RAWINPUTHEADER>();
                uint read = GetRawInputData(lParam, 0x10000003 /* RID_INPUT */, _legionBuffer, ref size, header);
                if (read != uint.MaxValue && read >= header + 8 && Marshal.ReadInt32(_legionBuffer) == 2 /* RIM_TYPEHID */)
                {
                    IntPtr device = Marshal.ReadIntPtr(_legionBuffer, 8); // RAWINPUTHEADER.hDevice
                    if (!_legionDevices.TryGetValue(device, out var kind))
                    {
                        string name = DeviceName(device);
                        _legionDevices[device] = kind = LegionButtons.Match(name);
                        DebugLogger.Log($"[AllyButtons] Legion: device {name} -> {kind?.ToString() ?? "ignored"}");
                    }
                    // RAWHID: DWORD dwSizeHid, DWORD dwCount, BYTE bRawData[]
                    int reportSize = Marshal.ReadInt32(_legionBuffer, (int)header), count = Marshal.ReadInt32(_legionBuffer, (int)header + 4);
                    if (kind is { } controller && reportSize > 0 && header + 8 + (long)reportSize * count <= read)
                    {
                        unsafe
                        {
                            for (int i = 0; i < count; i++)
                            {
                                var report = new ReadOnlySpan<byte>((byte*)_legionBuffer + header + 8 + i * reportSize, reportSize);
                                if (LegionButtons.Decode(controller, report) is { } held) LegionChanged(held);
                            }
                        }
                    }
                }
            }
            return DefWindowProc(hwnd, msg, wParam, lParam);
        }

        private static void LegionChanged(LegionButtons.Buttons held)
        {
            var pressed = held & ~_legionHeld;
            _legionHeld = held;
            if (pressed == 0) return;
            DebugLogger.Log($"[AllyButtons] Legion: {pressed}");
            if (pressed.HasFlag(LegionButtons.Buttons.LegionL)) Pressed?.Invoke(LibraryPress);
            if (pressed.HasFlag(LegionButtons.Buttons.LegionR)) Pressed?.Invoke(CommandCenterPress);
        }

        private static string DeviceName(IntPtr device)
        {
            uint len = 0;
            GetRawInputDeviceInfo(device, 0x20000007 /* RIDI_DEVICENAME */, IntPtr.Zero, ref len);
            if (len == 0 || len > 4096) return "";
            var namePtr = Marshal.AllocHGlobal((int)len * 2);
            try
            {
                GetRawInputDeviceInfo(device, 0x20000007, namePtr, ref len);
                return Marshal.PtrToStringUni(namePtr) ?? "";
            }
            finally { Marshal.FreeHGlobal(namePtr); }
        }

        /// <summary>Lists Lenovo's HID devices once, so a log from a device shows what its controller looks like to Windows.</summary>
        private static void LogLegionDevices()
        {
            uint count = 0;
            uint entry = (uint)Marshal.SizeOf<RAWINPUTDEVICELIST>();
            GetRawInputDeviceList(null, ref count, entry);
            var list = new RAWINPUTDEVICELIST[count];
            GetRawInputDeviceList(list, ref count, entry);
            foreach (var d in list)
            {
                if (d.dwType != 2) continue;
                string name = DeviceName(d.hDevice);
                string upper = name.ToUpperInvariant();
                if (upper.Contains("VID_17EF") || upper.Contains("VID_1A86"))
                    DebugLogger.Log($"[AllyButtons] Legion HID: {name} -> {LegionButtons.Match(name)?.ToString() ?? "ignored"}");
            }
        }

        private static IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            if (msg == 0x00FF /* WM_INPUT */)
            {
                uint size = 0;
                uint header = (uint)Marshal.SizeOf<RAWINPUTHEADER>();
                // A key from any keyboard but the ASUS controller is dropped on its header alone, before its key is read.
                if (!FromControllerOrHid(lParam, header)) return DefWindowProc(hwnd, msg, wParam, lParam);
                GetRawInputData(lParam, 0x10000003 /* RID_INPUT */, IntPtr.Zero, ref size, header);
                var buf = Marshal.AllocHGlobal((int)size);
                try
                {
                    if (GetRawInputData(lParam, 0x10000003, buf, ref size, header) == size)
                    {
                        var hdr = Marshal.PtrToStructure<RAWINPUTHEADER>(buf);
                        if (hdr.dwType == 2 /* RIM_TYPEHID */)
                        {
                            // With dev-button-log on, every report is logged first; the extra collections stop there.
                            bool buttons = !_rawLog || LogRaw(hdr.hDevice, buf, (int)header, size);
                            // RAWHID: DWORD dwSizeHid, DWORD dwCount, BYTE bRawData[dwSizeHid * dwCount]
                            int dataOffset = (int)header + 8;
                            if (buttons && size >= dataOffset)
                            {
                                int reportSize = Marshal.ReadInt32(buf, (int)header), count = Marshal.ReadInt32(buf, (int)header + 4);
                                if (reportSize >= 2 && count > 0 && dataOffset + (long)reportSize * count <= size)
                                {
                                    // One message can carry several reports (a click and its zero, say): each one counts.
                                    for (int i = 0; i < count; i++)
                                    {
                                        byte code = Marshal.ReadByte(buf, dataOffset + i * reportSize + 1);
                                        if (code == 0) continue;
                                        DebugLogger.Log($"[AllyButtons] button {code}");
                                        Raise(_gestures.Report(code, Environment.TickCount64, HasHoldShortcut));
                                    }
                                }
                            }
                        }
                        else if (hdr.dwType == 1 /* RIM_TYPEKEYBOARD */) ControllerKey(hdr.hDevice, buf, (int)header, size);
                    }
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            else if (msg == 0x0113 /* WM_TIMER */ && wParam == RawLogTimer)
            {
                FlushStaleRepeats();
                return IntPtr.Zero;
            }
            return DefWindowProc(hwnd, msg, wParam, lParam);
        }

        private static bool HasHoldShortcut(byte code) => HasHold?.Invoke(code) == true;

        // ── The controller chip's keyboard ──

        // Whether each keyboard (by handle) is the ASUS controller. Handles change when the device comes back.
        private static readonly System.Collections.Generic.Dictionary<IntPtr, bool> _controllerKeyboards = new();

        /// <summary>
        /// Whether a WM_INPUT is worth reading: anything but a keyboard, or a key from the ASUS controller's own keyboard.
        /// Injected keys have no device (handle 0) and are dropped like any other keyboard's.
        /// </summary>
        private static bool FromControllerOrHid(IntPtr lParam, uint header)
        {
            uint size = header;
            var hdrBuf = Marshal.AllocHGlobal((int)header);
            try
            {
                if (GetRawInputData(lParam, 0x10000005 /* RID_HEADER */, hdrBuf, ref size, header) != header) return true;
                var hdr = Marshal.PtrToStructure<RAWINPUTHEADER>(hdrBuf);
                return hdr.dwType != 1 /* RIM_TYPEKEYBOARD */ || IsControllerKeyboard(hdr.hDevice);
            }
            finally { Marshal.FreeHGlobal(hdrBuf); }
        }

        private static bool IsControllerKeyboard(IntPtr device)
        {
            if (device == IntPtr.Zero) return false;
            if (!_controllerKeyboards.TryGetValue(device, out bool asus))
                _controllerKeyboards[device] = asus = DeviceName(device).ToUpperInvariant().Contains("VID_0B05");
            return asus;
        }

        /// <summary>A key from the ASUS controller's keyboard (already checked): logged with dev-button-log, and holds raised.</summary>
        private static void ControllerKey(IntPtr device, IntPtr buf, int header, uint size)
        {
            if (!IsControllerKeyboard(device)) return; // checked on the header already; never read another keyboard's key
            if (_rawLog) LogRawKey(device, buf, header, size);
            // RAWKEYBOARD: USHORT MakeCode, Flags, Reserved, VKey; UINT Message; ULONG ExtraInformation (16 bytes).
            if (size < header + 16) return;
            ushort flags = (ushort)Marshal.ReadInt16(buf, header + 2), vk = (ushort)Marshal.ReadInt16(buf, header + 6);
            bool up = (flags & 1) != 0; // RI_KEY_BREAK
            var gesture = _gestures.Key(vk, up, Environment.TickCount64, HasHoldShortcut);
            if (gesture == null && !up && AllyButtonGestures.HoldButtonForKey(vk) is { } button)
                DebugLogger.Log($"[AllyButtons] button {button} held (key 0x{vk:X2}): ignored, "
                    + (HasHoldShortcut(button) ? "same hold" : "no hold shortcut"));
            Raise(gesture);
        }

        private static void Raise(AllyButtonGestures.Gesture? gesture)
        {
            if (gesture is not { } g) return;
            if (g.Kind == AllyButtonGestures.Kind.Hold)
            {
                DebugLogger.Log($"[AllyButtons] button {g.Button} held");
                Held?.Invoke(g.Button);
            }
            else Pressed?.Invoke(g.Button);
        }

        /// <summary>The ASUS HID collection that carries the extra buttons (VID 0B05, interface 2, collection 1).</summary>
        private static IntPtr FindDevice(out ushort usagePage, out ushort usage)
        {
            usagePage = usage = 0;
            uint count = 0;
            uint entry = (uint)Marshal.SizeOf<RAWINPUTDEVICELIST>();
            GetRawInputDeviceList(null, ref count, entry);
            var list = new RAWINPUTDEVICELIST[count];
            GetRawInputDeviceList(list, ref count, entry);
            foreach (var d in list)
            {
                if (d.dwType != 2) continue;
                uint len = 0;
                GetRawInputDeviceInfo(d.hDevice, 0x20000007 /* RIDI_DEVICENAME */, IntPtr.Zero, ref len);
                var namePtr = Marshal.AllocHGlobal((int)len * 2);
                string name;
                try
                {
                    GetRawInputDeviceInfo(d.hDevice, 0x20000007, namePtr, ref len);
                    name = (Marshal.PtrToStringUni(namePtr) ?? "").ToUpperInvariant();
                }
                finally { Marshal.FreeHGlobal(namePtr); }
                if (!name.Contains("VID_0B05")) continue;
                DebugLogger.Log($"[AllyButtons] ASUS HID: {name}");
                if (!name.Contains("MI_02") || !name.Contains("COL01")) continue;

                var info = new RID_DEVICE_INFO { cbSize = (uint)Marshal.SizeOf<RID_DEVICE_INFO>() };
                uint infoSize = info.cbSize;
                var infoPtr = Marshal.AllocHGlobal((int)infoSize);
                try
                {
                    Marshal.StructureToPtr(info, infoPtr, false);
                    uint got = GetRawInputDeviceInfo(d.hDevice, 0x2000000b /* RIDI_DEVICEINFO */, infoPtr, ref infoSize);
                    if (got > 0 && got != uint.MaxValue)
                    {
                        info = Marshal.PtrToStructure<RID_DEVICE_INFO>(infoPtr);
                        usagePage = info.hid.usUsagePage;
                        usage = info.hid.usUsage;
                        return d.hDevice;
                    }
                }
                finally { Marshal.FreeHGlobal(infoPtr); }
            }
            return IntPtr.Zero;
        }

        // ── Win32 ───────────────────────────────────────────────────────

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

        [StructLayout(LayoutKind.Sequential)] private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }
        [StructLayout(LayoutKind.Sequential)] private struct RAWINPUTDEVICE { public ushort usUsagePage, usUsage; public uint dwFlags; public IntPtr hwndTarget; }
        [StructLayout(LayoutKind.Sequential)] private struct RAWINPUTDEVICELIST { public IntPtr hDevice; public uint dwType; }
        [StructLayout(LayoutKind.Sequential)] private struct RAWINPUTHEADER { public uint dwType, dwSize; public IntPtr hDevice, wParam; }
        [StructLayout(LayoutKind.Sequential)] private struct RID_DEVICE_INFO_HID { public uint dwVendorId, dwProductId, dwVersionNumber; public ushort usUsagePage, usUsage; }
        [StructLayout(LayoutKind.Explicit, Size = 32)] private struct RID_DEVICE_INFO { [FieldOffset(0)] public uint cbSize; [FieldOffset(4)] public uint dwType; [FieldOffset(8)] public RID_DEVICE_INFO_HID hid; }

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern ushort RegisterClassEx(ref WNDCLASSEX wc);
        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowEx(uint exStyle, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
        [DllImport("user32.dll")] private static extern IntPtr DefWindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
        [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG msg);
        [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref MSG msg);
        [DllImport("user32.dll")] private static extern IntPtr SetTimer(IntPtr hwnd, IntPtr id, uint ms, IntPtr proc);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] devices, uint count, uint size);
        [DllImport("user32.dll")] private static extern uint GetRawInputData(IntPtr hRawInput, uint command, IntPtr data, ref uint size, uint headerSize);
        [DllImport("user32.dll")] private static extern uint GetRawInputDeviceList([In, Out] RAWINPUTDEVICELIST[]? list, ref uint count, uint size);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint GetRawInputDeviceInfo(IntPtr device, uint command, IntPtr data, ref uint size);
    }
}
