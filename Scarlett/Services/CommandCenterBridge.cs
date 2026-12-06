using Microsoft.UI.Dispatching;
using Scarlett.Models;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Windows.Storage;

namespace Scarlett.Services
{
    /// <summary>
    /// Link between Scarlett and its Game Bar widget (the Command Center). The widget is sandboxed, so Scarlett does
    /// the hardware work. They share the publisher folder "ScarlettShared":
    ///   widget-alive      touched by the widget every second while it's open
    ///   state.json        written by Scarlett (only while the widget is open): metrics, power, display, system
    ///   cmd-*.json        written by the widget, executed and deleted by Scarlett
    /// </summary>
    public static class CommandCenterBridge
    {
        private static string? _dir;
        private static DispatcherQueue? _ui;
        private static DispatcherQueueTimer? _timer;
        private static FileSystemWatcher? _watcher;
        private static string? _lastError;

        // Settings the hardware can't report back, remembered here
        private static int _chargeLimit = 100;
        private static int? _brightness;
        private static DateTime _brightnessRead;

        /// <summary>Raised by the "menu" command: acts like a Command Center button press.</summary>
        public static event Action? MenuRequested;

        public static void Start(DispatcherQueue ui)
        {
            try
            {
                _dir = ApplicationData.Current.GetPublisherCacheFolder("ScarlettShared").Path;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Widget] shared folder unavailable: {ex.Message}");
                return;
            }
            _ui = ui;
            _chargeLimit = SettingsStore.Data.ChargeLimit is int c and > 0 ? c : 100;

            _watcher = new FileSystemWatcher(_dir, "cmd-*.json") { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite, EnableRaisingEvents = true };
            _watcher.Created += (_, _) => ui.TryEnqueue(ProcessCommands);
            _watcher.Renamed += (_, _) => ui.TryEnqueue(ProcessCommands);
            _watcher.Changed += (_, _) => ui.TryEnqueue(ProcessCommands); // a file written in place is still open on Created

            _timer = ui.CreateTimer();
            _timer.Interval = TimeSpan.FromSeconds(1);
            _timer.Tick += (_, _) => Tick();
            _timer.Start();
            ProcessCommands();
            DebugLogger.Log($"[Widget] bridge ready at {_dir}");
        }

        private static bool WidgetOpen
        {
            get
            {
                try { return _dir != null && DateTime.UtcNow - File.GetLastWriteTimeUtc(Path.Combine(_dir, "widget-alive")) < TimeSpan.FromSeconds(5); }
                catch { return false; }
            }
        }

        private static void Tick()
        {
            if (!WidgetOpen) return;
            _ = Task.Run(WriteState);
        }

        // ── Commands from the widget ────────────────────────────────────

        private static void ProcessCommands()
        {
            if (_dir == null) return;
            foreach (var file in Directory.EnumerateFiles(_dir, "cmd-*.json").OrderBy(f => f).ToList())
            {
                string text;
                try { text = File.ReadAllText(file); File.Delete(file); }
                catch { continue; } // still being written; the next event picks it up
                try
                {
                    if (JsonNode.Parse(text) is JsonObject cmd) Execute(cmd);
                }
                catch (Exception ex)
                {
                    _lastError = ex.Message;
                    DebugLogger.Log($"[Widget] command failed: {ex.Message} ({text})");
                }
            }
            _ = Task.Run(WriteState);
        }

        private static void Execute(JsonObject c)
        {
            string type = (string?)c["t"] ?? "";
            DebugLogger.Log($"[Widget] {c.ToJsonString()}");
            _lastError = null;
            switch (type)
            {
                case "watts":
                {
                    if (!PowerService.Supported) break;
                    var src = (string?)c["src"] == "plugged" ? PowerSource.Plugged : PowerSource.Battery;
                    int w = (int?)c["w"] ?? 0;
                    bool? manual = c["manual"] is JsonValue mv && mv.TryGetValue<bool>(out var mb) ? mb : null;
                    if ((string?)c["scope"] == "game" && PowerService.ForegroundGame is Game g)
                    {
                        if (manual is bool m1) PowerService.SetManual(g, src, m1 && w > 0);
                        if (manual == true) PowerService.RememberManual(g, src, w);
                        PowerService.SetGameWatts(g, src, w);
                    }
                    else
                    {
                        if (manual is bool m2) PowerService.SetManual(null, src, m2 && w > 0);
                        if (manual == true) PowerService.RememberManual(null, src, w);
                        PowerService.SetDefaultWatts(src, w);
                    }
                    break;
                }
                case "scarlettControl":
                    _ = PowerService.SetScarlettControlAsync((bool?)c["on"] ?? true); // refuses to take control on a living-room PC
                    break;
                case "display":
                    // Living-room PCs change the game's display only through the in-game menu, which reverts unconfirmed modes.
                    if (DeviceProfile.IsLivingRoom) { _lastError = "Change the display from Scarlett's in-game menu"; break; }
                    _lastError = Display.Set((int?)c["w"] ?? 0, (int?)c["h"] ?? 0, (int?)c["hz"] ?? 0);
                    break;
                case "brightness":
                    if (DeviceProfile.IsLivingRoom || _brightness == null) break;
                    _brightness = Math.Clamp((int?)c["v"] ?? 50, 0, 100);
                    _ = Task.Run(() => Brightness.Set(_brightness.Value));
                    break;
                case "volume":
                    Audio.SetVolume(Math.Clamp((int?)c["v"] ?? 50, 0, 100) / 100f);
                    break;
                case "mute":
                    Audio.SetMute((bool?)c["on"] ?? false);
                    break;
                case "charge":
                {
                    if (!PowerService.Supported) break;
                    int v = (int?)c["v"] ?? 100;
                    if (AsusAcpi.Set(0x00120057, v)) { _chargeLimit = v; SettingsStore.Data.ChargeLimit = v; SettingsStore.Save(); }
                    else _lastError = "Couldn't set the charge limit";
                    break;
                }
                case "boost":
                    if (PowerService.Supported) _lastError = CpuBoost.Set((bool?)c["on"] ?? true);
                    break;
                case "action":
                    RunAction((string?)c["name"] ?? "");
                    break;
                case "qr": // Quick Resume test hook: suspend the running game / resume a suspended one
                {
                    if ((string?)c["op"] == "suspend" && PowerService.ForegroundGame is Game sg) { _lastError = QuickResume.Suspend(sg, false); App.ShowTabFromRedirect("home"); }
                    else if ((string?)c["op"] == "resume" && QuickResume.Games.LastOrDefault() is { } last) _ = QuickResume.ResumeAsync(last.Key);
                    break;
                }
                case "menu": // same as pressing the Command Center button (for testing without the device in hand)
                    MenuRequested?.Invoke();
                    break;
                case "fpsSetup":
                    _ = FpsService.SetupAsync().ContinueWith(_ => Task.Run(WriteState));
                    break;
                case "overlay":
                {
                    var d = SettingsStore.Data;
                    if ((string?)c["style"] is string style) d.OverlayStyle = style;
                    if ((string?)c["pos"] is string pos) d.OverlayPos = pos;
                    if ((string?)c["size"] is string size) d.OverlaySize = size;
                    if ((string?)c["toggle"] is string item) { OverlayService.Toggle((string?)c["for"] ?? d.OverlayStyle, item); break; }
                    SettingsStore.Save();
                    OverlayService.Changed();
                    break;
                }
                case "gfx": // AMD driver features: fsr / framegen / sharpen, with "on" and/or "sharp"
                {
                    bool? on = c["on"] is JsonValue ov && ov.TryGetValue<bool>(out var ob) ? ob : null;
                    int? sharp = (int?)c["sharp"];
                    _lastError = (string?)c["what"] switch
                    {
                        "fsr" => AmdGraphics.SetFsr(on, sharp),
                        "framegen" => on is bool f ? AmdGraphics.SetFrameGen(f) : null,
                        "sharpen" => AmdGraphics.SetSharpening(on, sharp),
                        _ => null,
                    };
                    break;
                }
            }
        }

        private static JsonObject Gfx()
        {
            var g = AmdGraphics.Read();
            static JsonObject F(AmdGraphics.Feature f) => new() { ["sup"] = f.Supported, ["on"] = f.On, ["sharp"] = f.Sharpness, ["min"] = f.Min, ["max"] = f.Max };
            return new JsonObject { ["fsr"] = F(g.Fsr), ["framegen"] = F(g.FrameGen), ["sharpen"] = F(g.Sharpening) };
        }

        private static void RunAction(string name)
        {
            switch (name)
            {
                case "screenshot": Keys.Send(Keys.Win, Keys.Alt, Keys.PrintScreen); break;
                case "record": Keys.Send(Keys.Win, Keys.Alt, 0x47 /* G */); break;
                case "taskmgr": Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true }); break;
                case "keyboard": OnScreenKeyboard.Toggle(); break;
                case "sleep": PowerActions.Sleep(); break;
                case "scarlett": App.ShowTabFromRedirect("home"); break;
            }
        }

        // ── State for the widget ────────────────────────────────────────

        private static readonly object WriteGate = new();

        /// <summary>Run a Command Center command from inside Scarlett (the in-game menu uses the same commands as the widget).</summary>
        public static string? Run(JsonObject cmd)
        {
            try { Execute(cmd); }
            catch (Exception ex) { _lastError = ex.Message; DebugLogger.Log($"[Widget] command failed: {ex.Message}"); }
            _ = Task.Run(WriteState);
            return _lastError;
        }

        internal static string? PreviewDisplayMode(IntPtr window, int w, int h, int hz, out Func<bool, string?>? finish) =>
            Display.Preview(window, w, h, hz, out finish);

        /// <summary>The same state the widget sees (metrics, power, display, system, overlay).</summary>
        public static JsonObject Snapshot(IntPtr displayWindow = default)
        {
            // Round-trip through text: values built in memory (JsonValue<int>) can't be read back as double,
            // parsed ones can be read as any number type (the widget always got parsed JSON).
            lock (WriteGate) return (JsonObject)JsonNode.Parse(BuildState(displayWindow).ToJsonString())!;
        }

        private static void WriteState()
        {
            if (_dir == null) return;
            lock (WriteGate)
            {
                try
                {
                    var state = BuildState();
                    var tmp = Path.Combine(_dir, "state.tmp");
                    File.WriteAllText(tmp, state.ToJsonString());
                    File.Move(tmp, Path.Combine(_dir, "state.json"), overwrite: true);
                }
                catch (Exception ex)
                {
                    DebugLogger.Log($"[Widget] state write failed: {ex.Message}");
                }
            }
        }

        private static JsonObject BuildState(IntPtr displayWindow = default)
        {
                    var game = PowerService.ForegroundGame;
                    var watts = new JsonObject
                    {
                        ["default"] = new JsonObject { ["battery"] = PowerService.DefaultWatts(PowerSource.Battery), ["plugged"] = PowerService.DefaultWatts(PowerSource.Plugged) },
                    };
                    if (game != null)
                        watts["game"] = new JsonObject { ["battery"] = PowerService.GameWatts(game, PowerSource.Battery), ["plugged"] = PowerService.GameWatts(game, PowerSource.Plugged) };
                    if (game != null && PowerService.AdaptiveSupported)
                        watts["adaptive"] = new JsonObject
                        {
                            ["battery"] = PowerService.AdaptiveProfile(game, PowerSource.Battery)?.TargetFps,
                            ["plugged"] = PowerService.AdaptiveProfile(game, PowerSource.Plugged)?.TargetFps,
                        };
                    watts["manual"] = new JsonObject
                    {
                        ["default"] = new JsonObject { ["battery"] = PowerService.IsManual(null, PowerSource.Battery), ["plugged"] = PowerService.IsManual(null, PowerSource.Plugged) },
                        ["game"] = game == null ? null : new JsonObject { ["battery"] = PowerService.IsManual(game, PowerSource.Battery), ["plugged"] = PowerService.IsManual(game, PowerSource.Plugged) },
                    };
                    watts["lastManual"] = new JsonObject
                    {
                        ["default"] = new JsonObject { ["battery"] = PowerService.LastManual(null, PowerSource.Battery), ["plugged"] = PowerService.LastManual(null, PowerSource.Plugged) },
                        ["game"] = game == null ? null : new JsonObject { ["battery"] = PowerService.LastManual(game, PowerSource.Battery), ["plugged"] = PowerService.LastManual(game, PowerSource.Plugged) },
                    };

                    var m = Metrics.Latest();
                    var (w, h, hz, modes, rates) = Display.Current(displayWindow);
                    bool livingRoom = DeviceProfile.IsLivingRoom;
                    // The widget can't confirm a display mode, so on a living-room PC it only shows the current one.
                    bool displayLocked = livingRoom && displayWindow == IntPtr.Zero;
                    if (displayLocked) { modes = new(); rates = new(); }
                    if (!livingRoom && (_brightness == null || DateTime.UtcNow - _brightnessRead > TimeSpan.FromSeconds(30)))
                    {
                        _brightness = Brightness.Get() ?? _brightness;
                        _brightnessRead = DateTime.UtcNow;
                    }
                    var state = new JsonObject
                    {
                        ["v"] = 1,
                        ["appearance"] = Appearance.WidgetPalette(),
                        ["scarlett"] = PowerService.ScarlettControl,
                        ["supported"] = PowerService.Supported,
                        ["maxW"] = PowerService.MaxWatts,
                        ["src"] = PowerService.Source == PowerSource.Plugged ? "plugged" : "battery",
                        ["game"] = game == null ? null : new JsonObject { ["key"] = game.Key, ["name"] = game.Name },
                        ["watts"] = watts,
                        ["applied"] = PowerService.AppliedWatts,
                        ["m"] = m,
                        ["disp"] = new JsonObject
                        {
                            ["w"] = w, ["h"] = h, ["hz"] = hz, ["bright"] = livingRoom ? null : _brightness, ["locked"] = displayLocked,
                            ["modes"] = new JsonArray(modes.Select(x => (JsonNode)JsonValue.Create(x)!).ToArray()),
                            ["rates"] = new JsonArray(rates.Select(x => (JsonNode)JsonValue.Create(x)!).ToArray()),
                        },
                        ["sys"] = new JsonObject
                        {
                            ["vol"] = (int)Math.Round((Audio.GetVolume() ?? 0) * 100), ["mute"] = Audio.GetMute() ?? false,
                            ["charge"] = PowerService.Supported ? _chargeLimit : null, ["boost"] = PowerService.Supported ? CpuBoost.Get() : null,
                        },
                        ["ov"] = new JsonObject
                        {
                            ["fps"] = FpsService.Status,
                            ["style"] = SettingsStore.Data.OverlayStyle, ["pos"] = SettingsStore.Data.OverlayPos, ["size"] = SettingsStore.Data.OverlaySize,
                            ["styleItems"] = new JsonObject(OverlayService.Styles.Where(x => x.Id != "off").Select(x =>
                                new KeyValuePair<string, JsonNode?>(x.Id, new JsonArray(OverlayService.ItemsFor(x.Id).Select(i => (JsonNode)JsonValue.Create(i)!).ToArray())))),
                        },
                        ["gfx"] = Gfx(),
                        ["err"] = _lastError,
                    };
                    return state;
        }

        // ── Metrics ─────────────────────────────────────────────────────

        internal static class Metrics
        {
            private static readonly object Gate = new();
            private static string? _last;
            private static DateTime _lastAt;

            /// <summary>The latest readings (at most ~0.8 s old), shared by the widget and the overlay.</summary>
            public static JsonObject Latest()
            {
                lock (Gate)
                {
                    if (_last == null || DateTime.UtcNow - _lastAt > TimeSpan.FromMilliseconds(800))
                    {
                        _last = Read().ToJsonString();
                        _lastAt = DateTime.UtcNow;
                    }
                    return (JsonObject)JsonNode.Parse(_last)!;
                }
            }

            private static PerformanceCounter[] _gpuMemory = Array.Empty<PerformanceCounter>();
            private static DateTime _gpuMemoryRefresh;
            private static DateTime _gpuMemorySample;
            private static double? _gpuMemoryGiB;

            internal static double? DedicatedGpuMemoryGiB()
            {
                lock (Gate)
                {
                    var now = DateTime.UtcNow;
                    if (now - _gpuMemorySample < TimeSpan.FromMilliseconds(800)) return _gpuMemoryGiB;
                    _gpuMemorySample = now;
                    if (now >= _gpuMemoryRefresh)
                    {
                        foreach (var counter in _gpuMemory) counter.Dispose();
                        _gpuMemory = Array.Empty<PerformanceCounter>();
                        _gpuMemoryRefresh = now.AddSeconds(30);
                        try
                        {
                            const string category = "GPU Adapter Memory";
                            var instances = new PerformanceCounterCategory(category).GetInstanceNames();
                            var adapterInstances = instances.Where(name => name.StartsWith("luid_", StringComparison.OrdinalIgnoreCase))
                                .Distinct(StringComparer.OrdinalIgnoreCase);
                            _gpuMemory = adapterInstances.Select(name =>
                                new PerformanceCounter(category, "Dedicated Usage", name, readOnly: true)).ToArray();
                        }
                        catch { /* This Windows graphics driver does not expose the counter. */ }
                    }

                    double bytes = 0;
                    bool available = false;
                    foreach (var counter in _gpuMemory)
                    {
                        try
                        {
                            long usage = counter.RawValue;
                            if (usage < 0) continue;
                            bytes += usage;
                            available = true;
                        }
                        catch { /* An adapter may have disconnected since enumeration. */ }
                    }
                    return _gpuMemoryGiB = available ? Math.Round(bytes / 1073741824d, 2) : null;
                }
            }

            private static long _idle, _kernel, _user;
            private static PerformanceCounter? _apu;
            private static List<PerformanceCounter> _gpu = new();
            private static DateTime _gpuRefreshed;

            private static JsonObject Read()
            {
                var o = new JsonObject();
                o["cpu"] = CpuPercent();
                o["gpu"] = GpuPercent();
                o["apu"] = ApuWatts();
                o["draw"] = PowerService.SystemDrawWatts is double d ? Math.Round(d, 1) : null;
                var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
                if (GlobalMemoryStatusEx(ref mem))
                {
                    o["ram"] = Math.Round((mem.ullTotalPhys - mem.ullAvailPhys) / 1073741824.0, 1);
                    o["ramTotal"] = Math.Round(mem.ullTotalPhys / 1073741824.0, 0);
                }
                try
                {
                    var report = Windows.Devices.Power.Battery.AggregateBattery.GetReport();
                    if (report.FullChargeCapacityInMilliwattHours is int full && report.RemainingCapacityInMilliwattHours is int rem && full > 0)
                    {
                        o["bat"] = (int)Math.Round(rem * 100.0 / full);
                        bool charging = report.Status == Windows.System.Power.BatteryStatus.Charging || report.Status == Windows.System.Power.BatteryStatus.Idle;
                        o["charging"] = charging;
                        if (!charging && report.ChargeRateInMilliwatts is int rate && rate < -500)
                            o["leftMin"] = (int)(rem / (double)-rate * 60);
                    }
                }
                catch { }
                o["cpuT"] = CpuTemperature();
                o["gpuT"] = Sensor(0x00120097);
                o["fan"] = Sensor(0x00110013) is int f ? f * 100 : null;
                return o;
            }

            internal static int? CpuTemperature() => Sensor(0x00120094);

            private static int? Sensor(uint dev) =>
                AsusAcpi.Get(dev) is int v && (v & 0x00010000) != 0 && (v & 0xFFFF) > 0 ? v & 0xFFFF : null;

            private static int? CpuPercent()
            {
                if (!GetSystemTimes(out var idle, out var kernel, out var user)) return null;
                long di = idle - _idle, dk = kernel - _kernel, du = user - _user;
                bool first = _kernel == 0;
                (_idle, _kernel, _user) = (idle, kernel, user);
                long total = dk + du;
                return first || total <= 0 ? null : (int)Math.Round(100.0 * (total - di) / total);
            }

            private static double? ApuWatts()
            {
                try
                {
                    _apu ??= new PerformanceCounter("Energy Meter", "Power", "apu power", readOnly: true);
                    return Math.Round(_apu.NextValue() / 1000.0, 1);
                }
                catch { _apu = null; return null; }
            }

            private static int? GpuPercent()
            {
                try
                {
                    if (DateTime.UtcNow - _gpuRefreshed > TimeSpan.FromSeconds(10))
                    {
                        foreach (var c in _gpu) c.Dispose();
                        var cat = new PerformanceCounterCategory("GPU Engine");
                        _gpu = cat.GetInstanceNames().Where(n => n.EndsWith("engtype_3D", StringComparison.OrdinalIgnoreCase))
                                  .Select(n => new PerformanceCounter("GPU Engine", "Utilization Percentage", n, readOnly: true)).ToList();
                        foreach (var c in _gpu) c.NextValue();
                        _gpuRefreshed = DateTime.UtcNow;
                        return null;
                    }
                    float sum = 0;
                    foreach (var c in _gpu) { try { sum += c.NextValue(); } catch { } }
                    return (int)Math.Round(Math.Min(100, sum));
                }
                catch { return null; }
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct MEMORYSTATUSEX { public uint dwLength, dwMemoryLoad; public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual; }
            [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
            [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
        }

        // ── Display: resolution and refresh rate ────────────────────────

        private static class Display
        {
            public static (int W, int H, int Hz, List<string> Modes, List<int> Rates) Current(IntPtr window)
            {
                string? device = DeviceName(window);
                var dm = NewMode();
                if (!EnumDisplaySettings(device, -1 /* ENUM_CURRENT_SETTINGS */, ref dm) || dm.dmPelsHeight <= 0)
                    return (0, 0, 0, new(), new());
                var all = new List<DEVMODE>();
                for (int i = 0; ; i++)
                {
                    var m = NewMode();
                    if (!EnumDisplaySettings(device, i, ref m)) break;
                    if (m.dmBitsPerPel == 32) all.Add(m);
                }
                var modes = all.Where(m => m.dmPelsWidth >= 800)
                               .Select(m => (m.dmPelsWidth, m.dmPelsHeight)).Distinct()
                               .Where(r => Math.Abs((double)r.dmPelsWidth / r.dmPelsHeight - (double)dm.dmPelsWidth / dm.dmPelsHeight) < 0.02)
                               .OrderByDescending(r => r.dmPelsWidth).Select(r => $"{r.dmPelsWidth}x{r.dmPelsHeight}").ToList();
                var rates = all.Where(m => m.dmPelsWidth == dm.dmPelsWidth && m.dmPelsHeight == dm.dmPelsHeight)
                               .Select(m => m.dmDisplayFrequency).Distinct().OrderByDescending(r => r).ToList();
                return (dm.dmPelsWidth, dm.dmPelsHeight, dm.dmDisplayFrequency, modes, rates);
            }

            /// <summary>Change resolution and/or refresh rate (0 keeps the current value). Returns an error or null.</summary>
            public static string? Set(int w, int h, int hz)
            {
                // Handhelds only: a living-room PC goes through Preview so an unconfirmed mode reverts.
                var dm = NewMode();
                if (!EnumDisplaySettings(null, -1, ref dm)) return "Couldn’t read the current display mode";
                int result = ChangeMode(null, ref dm, w, h, hz, 0x01 /* CDS_UPDATEREGISTRY */);
                return result == 0 ? null : $"The display didn't accept {w}x{h} @ {hz} Hz ({result})";
            }

            public static string? Preview(IntPtr window, int w, int h, int hz, out Func<bool, string?>? finish)
            {
                finish = null;
                string? device = DeviceName(window);
                if (device == null) return "The game’s display is unavailable";
                var previous = NewMode();
                if (!EnumDisplaySettings(device, -1, ref previous)) return "Couldn’t read the current display mode";
                previous.dmFields = 0x80000 | 0x100000 | 0x400000;
                var mode = previous;
                int result = ChangeMode(device, ref mode, w, h, hz, 0); // temporary until the player confirms
                if (result != 0) return $"The display didn't accept {w}x{h} @ {hz} Hz ({result})";
                var actual = NewMode();
                if (!EnumDisplaySettings(device, -1, ref actual))
                {
                    ApplyMode(device, ref previous, 0);
                    return "Couldn’t read the new display mode";
                }
                actual.dmFields = previous.dmFields;
                finish = keep =>
                {
                    var current = NewMode();
                    if (!EnumDisplaySettings(device, -1, ref current)
                        || current.dmPelsWidth != actual.dmPelsWidth || current.dmPelsHeight != actual.dmPelsHeight
                        || current.dmDisplayFrequency != actual.dmDisplayFrequency) return null;
                    if (keep && ApplyMode(device, ref actual, 0x01 /* CDS_UPDATEREGISTRY */) == 0) return null;
                    int restore = ApplyMode(device, ref previous, 0);
                    if (restore != 0) return $"Couldn’t restore the previous display mode ({restore})";
                    return keep ? "The display mode could not be saved" : null;
                };
                return null;
            }

            private static int ChangeMode(string? device, ref DEVMODE dm, int w, int h, int hz, uint flags)
            {
                if (w > 0 && h > 0) { dm.dmPelsWidth = w; dm.dmPelsHeight = h; }
                if (hz > 0) dm.dmDisplayFrequency = hz;
                dm.dmFields = 0x80000 | 0x100000 | 0x400000; // width, height, frequency
                int r = ApplyMode(device, ref dm, flags);
                if (r != 0 && hz > 0 && w > 0)
                {
                    // That rate isn't available at the new resolution: keep the resolution, let Windows pick the rate.
                    dm.dmFields = 0x80000 | 0x100000;
                    r = ApplyMode(device, ref dm, flags);
                }
                return r;
            }

            private static int ApplyMode(string? device, ref DEVMODE mode, uint flags)
            {
                int result = ChangeDisplaySettingsEx(device, ref mode, IntPtr.Zero, 0x02 /* CDS_TEST */, IntPtr.Zero);
                return result == 0 ? ChangeDisplaySettingsEx(device, ref mode, IntPtr.Zero, (int)flags, IntPtr.Zero) : result;
            }

            private static string? DeviceName(IntPtr window)
            {
                if (!DeviceProfile.IsLivingRoom) return null;
                if (window == IntPtr.Zero) window = App.MainHwnd;
                if (window == IntPtr.Zero || !IsWindow(window)) return null;
                var monitor = MonitorFromWindow(window, 2 /* MONITOR_DEFAULTTONEAREST */);
                var info = new MONITORINFOEX { Size = Marshal.SizeOf<MONITORINFOEX>() };
                return monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info) ? info.DeviceName : null;
            }

            private static DEVMODE NewMode() => new() { dmSize = (short)Marshal.SizeOf<DEVMODE>() };

            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            private struct MONITORINFOEX
            {
                public int Size, Left, Top, Right, Bottom, WorkLeft, WorkTop, WorkRight, WorkBottom, Flags;
                [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
            }

            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            private struct DEVMODE
            {
                [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
                public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
                public int dmFields, dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
                public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
                [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
                public short dmLogPixels;
                public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
                public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
            }
            [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplaySettings(string? device, int mode, ref DEVMODE dm);
            [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int ChangeDisplaySettingsEx(string? device, ref DEVMODE dm, IntPtr hwnd, int flags, IntPtr param);
            [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr window);
            [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
            [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFOEX info);
        }

        // ── Brightness (WMI) ────────────────────────────────────────────

        private static class Brightness
        {
            public static int? Get()
            {
                try
                {
                    using var s = new System.Management.ManagementObjectSearcher(@"root\WMI", "SELECT CurrentBrightness FROM WmiMonitorBrightness");
                    foreach (System.Management.ManagementObject o in s.Get()) return Convert.ToInt32(o["CurrentBrightness"]);
                }
                catch { }
                return null;
            }

            public static void Set(int percent)
            {
                try
                {
                    using var s = new System.Management.ManagementObjectSearcher(@"root\WMI", "SELECT * FROM WmiMonitorBrightnessMethods");
                    foreach (System.Management.ManagementObject o in s.Get()) o.InvokeMethod("WmiSetBrightness", new object[] { 1u, (byte)percent });
                }
                catch (Exception ex) { DebugLogger.Log($"[Widget] brightness failed: {ex.Message}"); }
            }
        }

        // ── CPU boost (power plan setting) ──────────────────────────────

        private static class CpuBoost
        {
            private const string Sub = "54533251-82be-4824-96c1-47b60b740d00", Boost = "be337238-0d82-4146-a960-4f3749d470c7";

            public static bool? Get()
            {
                try
                {
                    var o = Run($"/query SCHEME_CURRENT {Sub} {Boost}");
                    var line = o.Split('\n').LastOrDefault(l => l.Contains("Current AC Power Setting Index", StringComparison.OrdinalIgnoreCase) && l.Contains("0x"));
                    if (line == null) return null;
                    return Convert.ToInt32(line[(line.IndexOf("0x") + 2)..].Trim(), 16) != 0;
                }
                catch { return null; }
            }

            public static string? Set(bool on)
            {
                var v = on ? "2" : "0"; // aggressive / disabled
                Run($"/setacvalueindex SCHEME_CURRENT {Sub} {Boost} {v}");
                Run($"/setdcvalueindex SCHEME_CURRENT {Sub} {Boost} {v}");
                Run("/setactive SCHEME_CURRENT");
                return Get() == on ? null : "Windows didn't accept the CPU boost change";
            }

            private static string Run(string args)
            {
                using var p = Process.Start(new ProcessStartInfo("powercfg.exe", args) { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true })!;
                var o = p.StandardOutput.ReadToEnd();
                p.WaitForExit(3000);
                return o;
            }
        }

        // ── Keys (Game Bar capture shortcuts) ───────────────────────────

        private static class Keys
        {
            public const ushort Win = 0x5B, Alt = 0x12, PrintScreen = 0x2C;

            public static void Send(params ushort[] keys)
            {
                var inputs = new List<INPUT>();
                foreach (var k in keys) inputs.Add(Key(k, false));
                foreach (var k in keys.Reverse()) inputs.Add(Key(k, true));
                SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<INPUT>());
            }

            private static INPUT Key(ushort vk, bool up) => new()
            {
                type = 1,
                U = new InputUnion { ki = new KEYBDINPUT { wVk = vk, dwFlags = (up ? 0x0002u : 0) | (vk == Win || vk == PrintScreen ? 0x0001u : 0) } },
            };

            [StructLayout(LayoutKind.Sequential)] private struct INPUT { public uint type; public InputUnion U; }
            [StructLayout(LayoutKind.Explicit)] private struct InputUnion { [FieldOffset(0)] public KEYBDINPUT ki; [FieldOffset(0)] public MOUSEINPUT mi; }
            [StructLayout(LayoutKind.Sequential)] private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
            [StructLayout(LayoutKind.Sequential)] private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
            [DllImport("user32.dll")] private static extern uint SendInput(uint n, INPUT[] inputs, int size);
        }

        // ── Volume (Core Audio) ─────────────────────────────────────────

        private static class Audio
        {
            [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] private class MMDeviceEnumerator { }

            [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
            private interface IMMDeviceEnumerator
            {
                int NotImpl1();
                [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
            }

            [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
            private interface IMMDevice
            {
                [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
            }

            [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
            private interface IAudioEndpointVolume
            {
                int RegisterControlChangeNotify(IntPtr n);
                int UnregisterControlChangeNotify(IntPtr n);
                int GetChannelCount(out int c);
                int SetMasterVolumeLevel(float db, ref Guid ctx);
                int SetMasterVolumeLevelScalar(float level, ref Guid ctx);
                int GetMasterVolumeLevel(out float db);
                int GetMasterVolumeLevelScalar(out float level);
                int SetChannelVolumeLevel(uint ch, float db, ref Guid ctx);
                int SetChannelVolumeLevelScalar(uint ch, float level, ref Guid ctx);
                int GetChannelVolumeLevel(uint ch, out float db);
                int GetChannelVolumeLevelScalar(uint ch, out float level);
                int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
                int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
            }

            private static IAudioEndpointVolume? Endpoint()
            {
                try
                {
                    var e = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                    if (e.GetDefaultAudioEndpoint(0 /* render */, 1 /* multimedia */, out var dev) != 0) return null;
                    var iid = typeof(IAudioEndpointVolume).GUID;
                    return dev.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out var o) == 0 ? o as IAudioEndpointVolume : null;
                }
                catch { return null; }
            }

            public static float? GetVolume() => Endpoint() is IAudioEndpointVolume v && v.GetMasterVolumeLevelScalar(out var l) == 0 ? l : null;
            public static bool? GetMute() => Endpoint() is IAudioEndpointVolume v && v.GetMute(out var m) == 0 ? m : null;
            public static void SetVolume(float level) { var g = Guid.Empty; Endpoint()?.SetMasterVolumeLevelScalar(level, ref g); }
            public static void SetMute(bool mute) { var g = Guid.Empty; Endpoint()?.SetMute(mute, ref g); }
        }
    }
}
