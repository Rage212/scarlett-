using Scarlett.Models;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Threading;

namespace Scarlett.Services
{
    /// <summary>
    /// The performance overlay: a click-through, always-on-top layered window drawn over games.
    /// Styles: minimal, row, compact, full (set from the Command Center widget). Hidden while Scarlett itself is in front.
    /// Runs on its own thread with a Win32 message loop; redraws once a second.
    /// </summary>
    public static class OverlayService
    {
        private static Thread? _thread;
        private static IntPtr _hwnd;
        private static WndProc? _proc; // kept alive for the window class
        private static bool _shown;

        private const int WM_TIMER = 0x0113, WM_APP_REDRAW = 0x8001, WM_APP_DISPLAY = 0x8002;
        private static IntPtr _displayNotice;
        private static bool? _displayOn;
        private static bool _displayAsked;

        public static void AskDisplayState()
        {
            if (_hwnd != IntPtr.Zero) PostMessage(_hwnd, WM_APP_DISPLAY, IntPtr.Zero, IntPtr.Zero);
        }
        private static void RegisterForDisplayNotices()
        {
            if (_displayNotice != IntPtr.Zero) UnregisterPowerSettingNotification(_displayNotice);
            var guid = ConsoleDisplayState;
            _displayNotice = RegisterPowerSettingNotification(_hwnd, ref guid, 0);
        }
        [DllImport("user32.dll")] private static extern bool UnregisterPowerSettingNotification(IntPtr handle);

        /// <summary>The styles, in the order the Command Center tile steps through them.</summary>
        public static readonly (string Id, string Label)[] Styles = { ("off", "Off"), ("minimal", "Minimal"), ("row", "Row"), ("compact", "Compact"), ("full", "Full") };
        public static readonly (string Id, string Label)[] Positions = { ("top-left", "Top left"), ("top", "Top"), ("top-right", "Top right"), ("bottom-left", "Bottom left"), ("bottom-right", "Bottom right") };
        public static readonly (string Id, string Label)[] Sizes = { ("S", "Small"), ("M", "Medium"), ("L", "Large") };
        /// <summary>Everything an overlay can show. "temp" adds temperatures to CPU and GPU.</summary>
        public static readonly (string Id, string Label)[] Catalog =
            { ("fps", "FPS"), ("frameTime", "Frame-time graph"), ("cpu", "CPU"), ("gpu", "GPU"), ("temp", "Temperatures"), ("apu", "APU power"), ("draw", "Total draw"), ("ram", "RAM"), ("vram", "Dedicated GPU memory"), ("bat", "Battery"), ("fan", "Fan") };

        public static string Label(this (string Id, string Label)[] list, string id) => list.FirstOrDefault(x => x.Id == id).Label ?? id;

        /// <summary>What a style shows, in catalog order. First use seeds every style (row and compact from the older single list).</summary>
        public static List<string> ItemsFor(string style)
        {
            var d = SettingsStore.Data;
            if (d.OverlayStyleItems.Count == 0)
            {
                d.OverlayStyleItems["minimal"] = new() { "fps" };
                d.OverlayStyleItems["row"] = new(d.OverlayItems);
                d.OverlayStyleItems["compact"] = new(d.OverlayItems);
                d.OverlayStyleItems["full"] = Catalog.Select(c => c.Id).ToList();
            }
            if (!d.OverlayStyleItems.TryGetValue(style, out var items)) d.OverlayStyleItems[style] = items = new() { "fps" };
            return items;
        }

        /// <summary>Show or hide one item in a style (kept in catalog order).</summary>
        public static void Toggle(string style, string item)
        {
            var items = new List<string>(ItemsFor(style)); // a new list: the overlay thread may be drawing the old one
            if (!items.Remove(item)) items.Add(item);
            SettingsStore.Data.OverlayStyleItems[style] = Catalog.Select(c => c.Id).Where(items.Contains).ToList();
            SettingsStore.Save();
            Changed();
        }

        public static void Start()
        {
            if (_thread != null) return;
            if (!SettingsStore.Data.OverlayFpsAdded)
            {
                if (!SettingsStore.Data.OverlayItems.Contains("fps")) SettingsStore.Data.OverlayItems.Insert(0, "fps");
                SettingsStore.Data.OverlayFpsAdded = true;
                SettingsStore.Save();
            }
            _thread = new Thread(Run) { IsBackground = true, Name = "Scarlett overlay" };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
        }

        private static volatile bool _hiddenForMenu;

        /// <summary>The in-game menu is drawn over the game, which stays in front: step aside while it asks.</summary>
        public static void HideForMenu(bool hide)
        {
            if (_hiddenForMenu == hide) return;
            _hiddenForMenu = hide;
            Changed();
        }

        /// <summary>Settings changed: redraw now instead of on the next tick.</summary>
        public static void Changed()
        {
            if (_hwnd != IntPtr.Zero) PostMessage(_hwnd, WM_APP_REDRAW, IntPtr.Zero, IntPtr.Zero);
        }

        private static void Run()
        {
            try
            {
                bool timerRunning = true;
                _proc = (h, msg, w, l) =>
                {
                    if (msg == WM_APP_DISPLAY) { _displayAsked = true; RegisterForDisplayNotices(); return IntPtr.Zero; }
                    if (msg == WM_TIMER || msg == WM_APP_REDRAW)
                    {
                        bool quiet = EnhancedSleepService.Quiet;
                        if (timerRunning == quiet)
                        {
                            if (quiet) KillTimer(h, (IntPtr)1);
                            else SetTimer(h, (IntPtr)1, 1000, IntPtr.Zero);
                            timerRunning = !quiet;
                        }
                        Tick();
                        return IntPtr.Zero;
                    }
                    if (msg == 0x0219 /*WM_DEVICECHANGE*/ && w == (IntPtr)0x0007 /*DBT_DEVNODES_CHANGED*/) { QuickResume.OnDevicesChanged(); return (IntPtr)1; }
                    if (msg == 0x0218 /*WM_POWERBROADCAST*/ && w == (IntPtr)0x0012 /*PBT_APMRESUMEAUTOMATIC*/)
                    {
                        QuickResume.OnSystemWake();
                        AllyLighting.Reapply("wake", 3000);
                        if (!Sleep.SleepEngineMode.Upstream) EnhancedSleepService.OnPowerBroadcast(waking: true);
                        return (IntPtr)1;
                    }
                    if (msg == 0x0218 /*WM_POWERBROADCAST*/ && w == (IntPtr)0x0004 /*PBT_APMSUSPEND*/)
                    {
                        EnhancedSleepService.OnPowerBroadcast(waking: false);
                        return (IntPtr)1;
                    }
                    if (msg == 0x02B1 /*WM_WTSSESSION_CHANGE*/ && (w == (IntPtr)7 || w == (IntPtr)8))
                    {
                        EnhancedSleepService.OnSessionLock(w == (IntPtr)7);
                        return IntPtr.Zero;
                    }
                    if (msg == 0x0218 /*WM_POWERBROADCAST*/ && w == (IntPtr)0x8013 /*PBT_POWERSETTINGCHANGE*/ && l != IntPtr.Zero)
                    {
                        var setting = Marshal.PtrToStructure<POWERBROADCAST_SETTING>(l);
                        if (setting.PowerSetting == ConsoleDisplayState && setting.DataLength >= sizeof(uint) && setting.Data <= 1)
                        {
                            bool asked = _displayAsked; _displayAsked = false;
                            if (asked && _displayOn == (setting.Data == 1)) return (IntPtr)1;
                            _displayOn = setting.Data == 1;
                            DebugLogger.Log($"[Power] screen {(setting.Data == 1 ? "on" : "off")}");
                            Downloads.DownloadSleepMode.DisplayChanged(setting.Data == 1);
                            QuickResume.OnDisplay(setting.Data == 1);
                            if (Sleep.SleepEngineMode.Upstream)
                            {
                                Sleep.SleepCoordinator.OnDisplay(setting.Data == 1);
                                if (!Sleep.PanelOff.IgnoringDisplayNotices) Sleep.Hibernation.OnDisplay(setting.Data == 1);
                            }
                            else EnhancedSleepService.OnDisplay(setting.Data == 1, setting.Data == 0 ? GameSession.ForegroundProcessId : 0);
                        }
                        return (IntPtr)1;
                    }
                    return DefWindowProc(h, msg, w, l);
                };
                var wc = new WNDCLASSEX
                {
                    cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
                    lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc),
                    hInstance = GetModuleHandle(null),
                    lpszClassName = "ScarlettOverlay",
                };
                RegisterClassEx(ref wc);
                const uint WS_POPUP = 0x80000000;
                const uint EX = 0x00080000 /*LAYERED*/ | 0x00000020 /*TRANSPARENT*/ | 0x00000008 /*TOPMOST*/ | 0x00000080 /*TOOLWINDOW*/ | 0x08000000 /*NOACTIVATE*/;
                _hwnd = CreateWindowEx(EX, "ScarlettOverlay", "Scarlett overlay", WS_POPUP, 0, 0, 1, 1, IntPtr.Zero, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
                if (_hwnd == IntPtr.Zero) { DebugLogger.Log("[Overlay] window creation failed: " + Marshal.GetLastWin32Error()); return; }
                SetTimer(_hwnd, (IntPtr)1, 1000, IntPtr.Zero);
                RegisterForDisplayNotices();
                if (_displayNotice == IntPtr.Zero)
                    DebugLogger.Log($"[Power] display notification registration failed (Win32 {Marshal.GetLastWin32Error()})");
                if (!WTSRegisterSessionNotification(_hwnd, 0 /*NOTIFY_FOR_THIS_SESSION*/))
                    DebugLogger.Log($"[Power] session notification registration failed (Win32 {Marshal.GetLastWin32Error()})");
                DebugLogger.Log("[Overlay] ready");
                while (GetMessage(out var m, IntPtr.Zero, 0, 0) > 0)
                {
                    TranslateMessage(ref m);
                    DispatchMessage(ref m);
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log("[Overlay] stopped: " + ex.Message);
            }
        }

        private static void Tick()
        {
            try
            {
                var d = SettingsStore.Data;
                bool on = !EnhancedSleepService.Quiet && (d.OverlayStyle is "minimal" or "row" or "compact" or "full");
                var items = on ? ItemsFor(d.OverlayStyle) : null;
                FpsService.Ensure(items != null && (items.Contains("fps") || items.Contains("frameTime")));
                bool want = on && !_hiddenForMenu && !ScarlettInFront();
                if (!want)
                {
                    if (_shown) { ShowWindow(_hwnd, 0 /*SW_HIDE*/); _shown = false; }
                    return;
                }
                var m = CommandCenterBridge.Metrics.Latest();
                if (items?.Contains("vram") == true && CommandCenterBridge.Metrics.DedicatedGpuMemoryGiB() is double vram)
                    m["vramText"] = $"{vram:0.##} GiB";
                using var bmp = Render(d, m);
                Present(bmp, d.OverlayPos, Math.Clamp(d.OverlayOpacity, 30, 100));
                if (!_shown) { ShowWindow(_hwnd, 4 /*SW_SHOWNOACTIVATE*/); _shown = true; }
                // Games can be topmost too; stay above them.
                SetWindowPos(_hwnd, new IntPtr(-1) /*HWND_TOPMOST*/, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 /*NOSIZE|NOMOVE|NOACTIVATE*/);
            }
            catch (Exception ex)
            {
                DebugLogger.Log("[Overlay] draw failed: " + ex.Message);
            }
        }

        private static bool ScarlettInFront()
        {
            var fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            GetWindowThreadProcessId(fg, out uint pid);
            return pid == (uint)Environment.ProcessId;
        }

        // ── Content ─────────────────────────────────────────────────────

        private static readonly Color Green = Color.FromArgb(0x84, 0xE0, 0x8C), Blue = Color.FromArgb(0x60, 0xA5, 0xFA), Pink = Color.FromArgb(0xF4, 0x72, 0xB6),
            Yellow = Color.FromArgb(0xFA, 0xCC, 0x15), Orange = Color.FromArgb(0xFB, 0x92, 0x3C), Purple = Color.FromArgb(0xC0, 0x84, 0xFC), Slate = Color.FromArgb(0x94, 0xA3, 0xB8),
            Dim = Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF);

        private static string? Num(JsonObject m, string key, string format, string unit) =>
            m[key] is JsonValue v && v.TryGetValue<double>(out var d) ? d.ToString(format) + unit : null;

        private static string Battery(JsonObject m)
        {
            if (m["bat"] is not JsonValue b || !b.TryGetValue<int>(out var bat)) return "—";
            if (m["charging"] is JsonValue c && c.TryGetValue<bool>(out var ch) && ch) return bat + "% ⚡";
            if (m["leftMin"] is JsonValue l && l.TryGetValue<int>(out var left)) return $"{bat}% {left / 60}h{left % 60:00}";
            return bat + "%";
        }

        /// <summary>(label, value, colour) for each chosen item, in catalog order.</summary>
        private static List<(string L, string V, Color C)> Items(List<string> chosen, JsonObject m, int? fps)
        {
            bool temps = chosen.Contains("temp");
            string Load(string load, string temp) =>
                (Num(m, load, "0", "%") ?? "—") + (temps && Num(m, temp, "0", "°") is string t ? " " + t : "");
            var list = new List<(string, string, Color)>();
            foreach (var id in chosen)
            {
                switch (id)
                {
                    case "fps": list.Add(("FPS", fps?.ToString() ?? "—", Green)); break;
                    case "cpu": list.Add(("CPU", Load("cpu", "cpuT"), Blue)); break;
                    case "gpu": list.Add(("GPU", Load("gpu", "gpuT"), Pink)); break;
                    case "apu": list.Add(("APU", Num(m, "apu", "0.0", " W") ?? "—", Yellow)); break;
                    case "draw": list.Add(("TOTAL", Num(m, "draw", "0.0", " W") ?? "—", Orange)); break;
                    case "ram": list.Add(("RAM", Num(m, "ram", "0.0", " GB") ?? "—", Purple)); break;
                    case "vram" when m["vramText"] is JsonValue vram: list.Add(("VRAM", vram.GetValue<string>(), Pink)); break;
                    case "bat": list.Add(("BAT", Battery(m), Green)); break;
                    case "fan": list.Add(("FAN", Num(m, "fan", "0", "") ?? "—", Slate)); break;
                }
            }
            return list;
        }

        private static Bitmap Render(ScarlettSettingsData d, JsonObject m)
        {
            float scale = GetDpiForSystem() / 96f * (d.OverlaySize == "S" ? 0.85f : d.OverlaySize == "L" ? 1.25f : 1f);
            using var label = new Font("Segoe UI", 9.5f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
            using var value = new Font("Segoe UI Semibold", 12.5f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
            using var big = new Font("Segoe UI", 26f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
            using var probe = new Bitmap(1, 1);
            using var pg = Graphics.FromImage(probe);
            SizeF Measure(string s, Font f) => pg.MeasureString(s, f, PointF.Empty, StringFormat.GenericTypographic);

            float pad = 8 * scale, gap = 14 * scale, row = 18 * scale;
            var chosen = ItemsFor(d.OverlayStyle);
            bool showGraph = chosen.Contains("frameTime");
            var frameRate = chosen.Contains("fps") || showGraph ? FpsService.Current(includeHistory: showGraph) : null;
            var draws = new List<Action<Graphics>>();
            float w, h;

            switch (d.OverlayStyle)
            {
                case "minimal":
                {
                    // Just the values, in each item's colour; FPS as "60 FPS".
                    var parts = new List<(string T, Font F, Color C, float Dy)>();
                    foreach (var (l, v, c) in Items(chosen, m, frameRate?.Fps))
                    {
                        if (l == "FPS")
                        {
                            if (frameRate is not { } fr) continue;
                            parts.Add(((parts.Count > 0 ? "   " : "") + fr.Fps, value, Green, 0));
                            parts.Add((" FPS", label, Dim, 3.5f * scale));
                        }
                        else parts.Add(((parts.Count > 0 ? "   " : "") + v, value, c, 0));
                    }
                    if (parts.Count == 0)
                    {
                        // Only FPS chosen and nothing to count yet: show power, APU / total.
                        parts.Add((Num(m, "apu", "0.0", "") ?? "—", value, Yellow, 0));
                        parts.Add((" / " + (Num(m, "draw", "0.0", " W") ?? "—"), value, Color.White, 0));
                    }
                    var placed = new List<(string T, Font F, Color C, float Dy, float X)>();
                    float x = pad;
                    foreach (var p in parts) { placed.Add((p.T, p.F, p.C, p.Dy, x)); x += Measure(p.T, p.F).Width; }
                    w = x + pad; h = pad * 2 + Measure("0", value).Height;
                    draws.Add(g => { foreach (var p in placed) Text(g, p.T, p.F, p.C, p.X, pad + p.Dy); });
                    break;
                }
                case "row":
                {
                    var items = Items(chosen, m, frameRate?.Fps);
                    float x = pad;
                    var layout = new List<(string L, string V, Color C, float X, float LW)>();
                    foreach (var (l, v, c) in items)
                    {
                        float lw = Measure(l, label).Width + 5 * scale;
                        layout.Add((l, v, c, x, lw));
                        x += lw + Measure(v, value).Width + gap;
                    }
                    w = Math.Max(x - gap + pad, 40 * scale); h = pad * 2 + row;
                    draws.Add(g =>
                    {
                        foreach (var it in layout)
                        {
                            Text(g, it.L, label, it.C, it.X, pad + 3.5f * scale);
                            Text(g, it.V, value, Color.White, it.X + it.LW, pad);
                        }
                    });
                    break;
                }
                case "compact":
                {
                    var items = Items(chosen, m, frameRate?.Fps);
                    float lw = items.Count == 0 ? 0 : items.Max(i => Measure(i.L, label).Width) + 12 * scale;
                    float vw = items.Count == 0 ? 0 : items.Max(i => Measure(i.V, value).Width);
                    w = Math.Max(pad * 2 + lw + vw, 40 * scale); h = pad * 2 + Math.Max(1, items.Count) * row;
                    draws.Add(g =>
                    {
                        for (int i = 0; i < items.Count; i++)
                        {
                            Text(g, items[i].L, label, items[i].C, pad, pad + i * row + 3.5f * scale);
                            float vx = pad + lw + vw - Measure(items[i].V, value).Width;
                            Text(g, items[i].V, value, Color.White, vx, pad + i * row);
                        }
                    });
                    break;
                }
                default: // full
                {
                    bool Has(string id) => chosen.Contains(id);
                    bool temps = Has("temp");
                    var fps = Has("fps") ? frameRate : null;
                    // Headline: the frame rate, or APU watts when there's no frame rate (if chosen).
                    string? apu = fps is { } fv ? fv.Fps.ToString() : Has("apu") || Has("fps") ? Num(m, "apu", "0.0", "") ?? "—" : null;
                    string unit = fps is { } fu ? "FPS   1% low " + fu.Low + " · " + fu.FrameMs.ToString("0.0") + " ms" : "W  APU";
                    var groups = new List<(string T, Color C, List<(string K, string V)> Rows)>();
                    void Group(string title, Color c, params (bool Show, string K, string V)[] rows)
                    {
                        var shown = rows.Where(r => r.Show).Select(r => (r.K, r.V)).ToList();
                        if (shown.Count > 0) groups.Add((title, c, shown));
                    }
                    Group("CPU", Blue, (Has("cpu"), "Load", Num(m, "cpu", "0", "%") ?? "—"), (Has("cpu") && temps, "Temp", Num(m, "cpuT", "0", " °C") ?? "—"));
                    Group("GPU", Pink, (Has("gpu"), "Load", Num(m, "gpu", "0", "%") ?? "—"), (Has("gpu") && temps, "Temp", Num(m, "gpuT", "0", " °C") ?? "—"));
                    Group("POWER", Yellow, (Has("apu"), "APU", Num(m, "apu", "0.0", " W") ?? "—"), (Has("draw"), "Total draw", Num(m, "draw", "0.0", " W") ?? "—"), (Has("bat"), "Battery", Battery(m)));
                    if (Has("vram") && m["vramText"] is JsonValue vram)
                        Group("GPU MEMORY", Pink, (true, "Dedicated", vram.GetValue<string>()));
                    Group("SYSTEM", Purple, (Has("ram"), "RAM", (Num(m, "ram", "0.0", "") ?? "—") + " / " + (Num(m, "ramTotal", "0", " GB") ?? "—")), (Has("fan"), "Fan", Num(m, "fan", "0", " RPM") ?? "—"));
                    w = 220 * scale;
                    var bigSize = apu == null ? SizeF.Empty : Measure(apu, big);
                    float y0 = apu == null ? pad : pad + bigSize.Height + 6 * scale;
                    h = y0 + groups.Sum(gr => row * (gr.Rows.Count + 1) + 4 * scale) + pad;
                    draws.Add(g =>
                    {
                        if (apu != null)
                        {
                            Text(g, apu, big, fps != null ? Green : Yellow, pad, pad);
                            Text(g, unit, label, Dim, pad + bigSize.Width + 4 * scale, pad + bigSize.Height - 16 * scale);
                        }
                        float y = y0;
                        foreach (var gr in groups)
                        {
                            Text(g, gr.T, label, gr.C, pad, y + 3 * scale);
                            y += row;
                            foreach (var (k, v) in gr.Rows)
                            {
                                Text(g, k, value, Dim, pad, y);
                                Text(g, v, value, Color.White, w - pad - Measure(v, value).Width, y);
                                y += row;
                            }
                            y += 4 * scale;
                        }
                    });
                    break;
                }
            }

            if (showGraph)
            {
                w = Math.Max(w, 180 * scale);
                float headingY = h;
                float top = headingY + 14 * scale;
                float graphHeight = 32 * scale;
                h = top + graphHeight + pad;
                var graph = frameRate?.History;
                draws.Add(g =>
                {
                    string sample = frameRate is { } rate ? $"{rate.FrameMs:0.0} ms" : "Waiting for frame data";
                    Text(g, "FRAME TIME", label, Dim, pad, headingY);
                    Text(g, sample, label, Dim, w - pad - Measure(sample, label).Width, headingY);
                    if (graph is not { Length: >= 2 }) return;
                    float width = w - 2 * pad;
                    const double ceiling = 50;
                    using var grid = new Pen(Color.FromArgb(100, Slate), scale);
                    foreach (double guide in new[] { 1000d / 60, 1000d / 30 })
                    {
                        float y = top + graphHeight * (1f - (float)(guide / ceiling));
                        g.DrawLine(grid, pad, y, w - pad, y);
                    }
                    Color graphColour = Appearance.Palette is { } palette
                        ? Color.FromArgb(unchecked((int)(0xFF000000u | palette.ReadableAccent))) : Green;
                    using var pen = new Pen(graphColour, 1.5f * scale);
                    var points = new PointF[graph.Length];
                    for (int i = 0; i < graph.Length; i++)
                        points[i] = new PointF(pad + width * i / (graph.Length - 1),
                            top + graphHeight * (1f - (float)Math.Clamp(graph[i] / ceiling, 0, 1)));
                    g.DrawLines(pen, points);
                });
            }

            var bmp = new Bitmap((int)Math.Ceiling(w), (int)Math.Ceiling(h), System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using var gfx = Graphics.FromImage(bmp);
            gfx.SmoothingMode = SmoothingMode.AntiAlias;
            gfx.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using (var bg = new SolidBrush(Appearance.Palette is { } palette
                ? Color.FromArgb(unchecked((int)(0xFF000000u | palette.Panel))) : Color.FromArgb(150, 0, 0, 0)))
            using (var path = Rounded(new RectangleF(0, 0, bmp.Width, bmp.Height), 8 * scale))
                gfx.FillPath(bg, path);
            foreach (var dr in draws) dr(gfx);
            return bmp;
        }

        private static void Text(Graphics g, string s, Font f, Color c, float x, float y)
        {
            using var b = new SolidBrush(Appearance.Palette is { } palette
                ? Color.FromArgb(unchecked((int)(0xFF000000u | palette.Text))) : c);
            g.DrawString(s, f, b, x, y, StringFormat.GenericTypographic);
        }

        private static GraphicsPath Rounded(RectangleF r, float radius)
        {
            var p = new GraphicsPath();
            float d = radius * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        // ── Put the bitmap on screen ────────────────────────────────────

        private static void Present(Bitmap bmp, string pos, int opacity)
        {
            var work = new RECT();
            SystemParametersInfo(0x0030 /*SPI_GETWORKAREA*/, 0, ref work, 0);
            int margin = (int)(12 * GetDpiForSystem() / 96f);
            int x = pos switch
            {
                "top-left" or "bottom-left" => work.Left + margin,
                "top" => work.Left + (work.Right - work.Left - bmp.Width) / 2,
                _ => work.Right - bmp.Width - margin,
            };
            int y = pos.StartsWith("bottom") ? work.Bottom - bmp.Height - margin : work.Top + margin;

            IntPtr screen = GetDC(IntPtr.Zero), mem = CreateCompatibleDC(screen);
            IntPtr hbmp = bmp.GetHbitmap(Color.FromArgb(0)), old = SelectObject(mem, hbmp);
            try
            {
                var size = new SIZE { cx = bmp.Width, cy = bmp.Height };
                var src = new POINT();
                var dst = new POINT { x = x, y = y };
                var blend = new BLENDFUNCTION { BlendOp = 0, SourceConstantAlpha = (byte)(255 * opacity / 100), AlphaFormat = 1 /*AC_SRC_ALPHA*/ };
                UpdateLayeredWindow(_hwnd, screen, ref dst, ref size, mem, ref src, 0, ref blend, 2 /*ULW_ALPHA*/);
            }
            finally
            {
                SelectObject(mem, old);
                DeleteObject(hbmp);
                DeleteDC(mem);
                ReleaseDC(IntPtr.Zero, screen);
            }
        }

        // ── Win32 ───────────────────────────────────────────────────────

        private delegate IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        private static readonly Guid ConsoleDisplayState = new("6FE69556-704A-47A0-8F24-C28D936FDA47");
        [StructLayout(LayoutKind.Sequential)] private struct POWERBROADCAST_SETTING { public Guid PowerSetting; public uint DataLength; public uint Data; }
        [DllImport("wtsapi32.dll", SetLastError = true)] private static extern bool WTSRegisterSessionNotification(IntPtr h, uint flags);
        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr RegisterPowerSettingNotification(IntPtr h, ref Guid setting, uint flags);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WNDCLASSEX
        {
            public uint cbSize, style;
            public IntPtr lpfnWndProc;
            public int cbClsExtra, cbWndExtra;
            public IntPtr hInstance, hIcon, hCursor, hbrBackground;
            public string? lpszMenuName, lpszClassName;
            public IntPtr hIconSm;
        }

        [StructLayout(LayoutKind.Sequential)] private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public POINT pt; }
        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int x, y; }
        [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int cx, cy; }
        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)] private struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClassEx(ref WNDCLASSEX wc);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowEx(uint ex, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
        [DllImport("user32.dll")] private static extern IntPtr DefWindowProc(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] private static extern int GetMessage(out MSG m, IntPtr h, uint min, uint max);
        [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG m);
        [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref MSG m);
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] private static extern bool KillTimer(IntPtr h, IntPtr id);
        [DllImport("user32.dll")] private static extern IntPtr SetTimer(IntPtr h, IntPtr id, uint ms, IntPtr proc);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] private static extern uint GetDpiForSystem();
        [DllImport("user32.dll")] private static extern bool SystemParametersInfo(uint action, uint param, ref RECT r, uint ini);
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("user32.dll")]
        private static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, ref POINT pos, ref SIZE size, IntPtr src, ref POINT srcPos, int key, ref BLENDFUNCTION blend, int flags);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
    }
}
