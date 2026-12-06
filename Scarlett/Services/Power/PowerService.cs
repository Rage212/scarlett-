using Microsoft.UI.Dispatching;
using Scarlett.Models;
using Scarlett.Services.Library;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Power
{
    public enum PowerSource { Battery, Plugged }

    /// <summary>
    /// Per-game performance, separately on battery and plugged in, in one of two modes (Settings):
    /// - Maker's control (Armoury Crate, Legion Space): each value is one of its modes; Scarlett leaves power alone.
    /// - Scarlett control (below): custom watts, with the maker's services stopped.
    /// Scarlett's own TDP controller. Scarlett decides the limit (per game, separately on battery and plugged in) and
    /// the device's <see cref="IPowerBackend"/> writes and keeps it. Applies while a library game runs (in front or
    /// not); the default comes back when it closes. 0 W = leave everything to the firmware.
    /// </summary>
    public static partial class PowerService
    {
        /// <summary>Lowest limit on every supported device (the Ally's and the Legion Go's are both 7 W).</summary>
        public const int MinWatts = AllyModel.MinWatts;
        /// <summary>Highest limit this model supports (35 W when power control is unavailable; nothing is written then).</summary>
        public static int MaxWatts => Backend?.MaxWatts ?? 35;

        /// <summary>How this device's limits are written: null on a device Scarlett has no power control for.</summary>
        internal static IPowerBackend? Backend => DetectedBackend.Value;
        private static readonly Lazy<IPowerBackend?> DetectedBackend = new(() => (IPowerBackend?)AllyPower.Detect() ?? LegionPower.Detect());
        private static readonly (string Name, int Watts)[] AllyPresets = { ("Silent", 13), ("Performance", 17), ("Turbo", 25) };
        /// <summary>The maker's own modes and the limit each stands for (the Ally's where there is no power control).</summary>
        public static (string Name, int Watts)[] Presets => Backend?.Presets ?? AllyPresets;
        /// <summary>The maker's control software on this device, as shown to the user.</summary>
        public static string OemSoftware => Backend?.OemSoftware ?? "Armoury Crate";
        /// <summary>Scarlett's power texts name Armoury Crate; on another maker's device they name its software instead.</summary>
        public static string Oem(string text) => Backend is { OemSoftware: var name } && name != "Armoury Crate" ? text.Replace("Armoury Crate", name) : text;

        private static DispatcherQueueTimer? _timer;
        private static int _applied = -1;
        private static bool _reapplyRequested;
        private static PowerSource _appliedSource;
        private static DateTime _lastApply;
        private static readonly SemaphoreSlim ControlChange = new(1, 1);

        internal static bool HardwareSupported { get; private set; }
        public static bool Supported => HardwareSupported && !DeviceProfile.IsLivingRoom;
        /// <summary>Why power control is off on this device (shown in place of the setting), or null when it's supported.</summary>
        public static string? UnavailableReason { get; private set; }
        /// <summary>The game currently running (the most recently played one if several), if any.</summary>
        public static Game? ForegroundGame { get; private set; }
        public static int AppliedWatts => _applied;
        public static event Action? Changed;
        public static event Action<bool>? ControlChanged;

        public static PowerSource Source =>
            Windows.System.Power.PowerManager.PowerSupplyStatus == Windows.System.Power.PowerSupplyStatus.NotPresent
                ? PowerSource.Battery : PowerSource.Plugged;

        public static string SourceName(PowerSource s) => s == PowerSource.Battery ? "on battery" : "plugged in";

        public static void Start(DispatcherQueue dispatcher)
        {
            // Only on models Scarlett knows the safe range of: other machines from the same makers expose the
            // same interfaces with different ranges.
            UnavailableReason = Backend == null ? L10n.Get("PowerUnavailableNotAnAlly") : Backend.Unavailable();
            HardwareSupported = UnavailableReason == null;
            DebugLogger.Log($"[Power] model: {Backend?.DeviceName ?? "no power control for this device"}, power limits supported: {Supported}, max {MaxWatts} W");
            MigrateOldSettings();
            if (_gameDispatcher != null) return;
            _gameDispatcher = dispatcher;
            _scanTimer = dispatcher.CreateTimer();
            _scanTimer.Interval = TimeSpan.FromSeconds(15);
            _scanTimer.Tick += (_, _) => ScanRunningGames();
            _scanTimer.Start();
            ForegroundMonitor.Changed += OnForegroundChanged;
            LibraryService.Changed += () => dispatcher.TryEnqueue(RefreshGameCatalog);
            QuickResume.Changed += () => dispatcher.TryEnqueue(() => { SelectRunningGame(); OnForegroundChanged(); });
            RefreshGameCatalog();
            if (!HardwareSupported) return;
            _timer = dispatcher.CreateTimer();
            _timer.Interval = TimeSpan.FromSeconds(2);
            _timer.Tick += (_, _) => Tick();
            _timer.Start();
            Windows.System.Power.PowerManager.PowerSupplyStatusChanged += (_, _) =>
                dispatcher.TryEnqueue(Reapply);
            Tick();
        }

        /// <summary>Earlier versions had one limit per game; use it for both power sources.</summary>
        private static void MigrateOldSettings()
        {
            var d = SettingsStore.Data;
            if (d.GameWatts.Count == 0 && d.DefaultWatts == 0) return;
            foreach (var (k, w) in d.GameWatts)
            {
                d.GameWattsBattery.TryAdd(k, w);
                d.GameWattsPlugged.TryAdd(k, w);
            }
            if (d.DefaultWattsBattery == 0) d.DefaultWattsBattery = d.DefaultWatts;
            if (d.DefaultWattsPlugged == 0) d.DefaultWattsPlugged = d.DefaultWatts;
            d.GameWatts.Clear();
            d.DefaultWatts = 0;
            SettingsStore.Save();
        }

        /// <summary>True when Scarlett owns power (custom watts); false when it only switches Armoury Crate's modes.</summary>
        public static bool ScarlettControl => SettingsStore.Data.ScarlettPowerControl;

        /// <summary>The maker's mode for a value (values are stored as watts; modes map to their wattage).</summary>
        public static string ModeFor(int watts) => ModeFor(watts, Presets);

        internal static string ModeFor(int watts, (string Name, int Watts)[] presets)
        {
            foreach (var (name, limit) in presets) if (watts <= limit) return name;
            return presets[^1].Name;
        }

        /// <summary>The backend finished writing a limit later than it was asked to: count the re-check interval from now.</summary>
        internal static void MarkApplied() => _lastApply = DateTime.UtcNow;

        /// <summary>Switch who controls power. Taking over stops Armoury Crate's services (admin prompt); handing back restarts them.</summary>
        public static async Task<bool> SetScarlettControlAsync(bool scarlett)
        {
            await ControlChange.WaitAsync();
            try
            {
                // A living-room PC leaves power to Windows: taking control is blocked, handing it back is not.
                if (scarlett && DeviceProfile.IsLivingRoom) return false;
                if (scarlett == ScarlettControl) return true;
                // Taking over would switch Armoury Crate off with nothing in its place. Handing back is always allowed.
                if (scarlett && !Supported)
                {
                    DebugLogger.Log($"[Power] not taking control: {UnavailableReason}");
                    return false;
                }
                // Handing back works without a backend too: only Armoury Crate was ever switched off on such a device.
                if (!await (Backend?.SetOemSoftwareEnabledAsync(!scarlett) ?? ArmouryCrateServices.SetEnabledAsync(!scarlett))) return false;
                SettingsStore.Data.ScarlettPowerControl = scarlett;
                SettingsStore.Save();
                Backend?.ControlChanged();
                Reapply();
                ControlChanged?.Invoke(scarlett);
                return true;
            }
            finally { ControlChange.Release(); }
        }

        /// <summary>
        /// Scarlett is still in control but something switched Armoury Crate back on: switch it off again (admin prompt),
        /// the same way taking control does.
        /// </summary>
        public static async Task<bool> RetakeControlAsync()
        {
            await ControlChange.WaitAsync();
            try
            {
                if (!Supported) return false;
                if (!ScarlettControl) return true;
                if (Backend == null || !await Backend.SetOemSoftwareEnabledAsync(false)) return false;
                Reapply();
                return true;
            }
            finally { ControlChange.Release(); }
        }

        private static string ManualKey(Game? g, PowerSource s) => (g?.Key ?? "default") + "|" + (s == PowerSource.Plugged ? "plugged" : "battery");

        /// <summary>The profile is in Manual mode (watts chosen by hand, even if they match a preset).</summary>
        public static bool IsManual(Game? g, PowerSource s) => SettingsStore.Data.ManualPower.Contains(ManualKey(g, s));

        public static void SetManual(Game? g, PowerSource s, bool manual)
        {
            var key = ManualKey(g, s);
            var list = SettingsStore.Data.ManualPower;
            if (manual == list.Contains(key)) return;
            if (manual) list.Add(key); else list.Remove(key);
            SettingsStore.Save();
        }

        /// <summary>The watts last chosen in Manual for this profile (0 if never).</summary>
        public static int LastManual(Game? g, PowerSource s) =>
            SettingsStore.Data.LastManualWatts.TryGetValue(ManualKey(g, s), out var w) ? w : 0;

        public static void RememberManual(Game? g, PowerSource s, int watts)
        {
            if (watts <= 0 || LastManual(g, s) == watts) return;
            SettingsStore.Data.LastManualWatts[ManualKey(g, s)] = watts;
            SettingsStore.Save();
        }

        /// <summary>"Armoury Crate", "Silent · 13 W", "21 W"… (in Armoury Crate mode: just the mode name).</summary>
        public static string Describe(int watts)
        {
            if (watts <= 0) return ScarlettControl ? "Not set" : "Don't change";
            if (!ScarlettControl) return ModeFor(watts);
            foreach (var (name, w) in Presets) if (w == watts) return $"{name} · {w} W";
            return $"{watts} W";
        }

        /// <summary>Step through 0 (not set), 7…35 W — or, in Armoury Crate mode, its modes (Silent / Performance / Turbo).</summary>
        public static int Step(int watts, int dir)
        {
            if (!ScarlettControl)
            {
                int[] modes = Presets.Select(preset => preset.Watts).Prepend(0).ToArray();
                int i = Array.FindLastIndex(modes, m => m <= Math.Max(0, watts));
                return modes[Math.Clamp(i + dir, 0, modes.Length - 1)];
            }
            if (watts <= 0) return dir > 0 ? MinWatts : 0;
            int next = watts + dir;
            return next < MinWatts ? 0 : Math.Min(next, MaxWatts);
        }

        /// <summary>Step a per-game value: -1 (use default) → 0 (Armoury Crate) → 7…35 W.</summary>
        public static int StepGame(int watts, int dir) =>
            watts < 0 ? (dir > 0 ? 0 : -1) : watts == 0 ? (dir > 0 ? Step(0, 1) : -1) : Step(watts, dir);

        private static Dictionary<string, int> GameMap(PowerSource s) =>
            s == PowerSource.Battery ? SettingsStore.Data.GameWattsBattery : SettingsStore.Data.GameWattsPlugged;

        /// <summary>The game's own limit for a power source, or -1 to use the default.</summary>
        public static int GameWatts(Game g, PowerSource s) => GameMap(s).TryGetValue(g.Key, out var w) ? w : -1;

        public static int DefaultWatts(PowerSource s) =>
            s == PowerSource.Battery ? SettingsStore.Data.DefaultWattsBattery : SettingsStore.Data.DefaultWattsPlugged;

        /// <summary>What actually applies for this game on this power source.</summary>
        public static int EffectiveWatts(Game? g, PowerSource s) =>
            g != null && GameWatts(g, s) is int w && w >= 0 ? w : DefaultWatts(s);

        public static void SetGameWatts(Game g, PowerSource s, int watts)
        {
            SettingsStore.Data.AdaptivePowerProfiles.Remove(ManualKey(g, s));
            if (watts < 0) GameMap(s).Remove(g.Key);
            else GameMap(s)[g.Key] = watts;
            SettingsStore.Save();
            Reapply();
        }

        public static void SetDefaultWatts(PowerSource s, int watts)
        {
            if (s == PowerSource.Battery) SettingsStore.Data.DefaultWattsBattery = watts;
            else SettingsStore.Data.DefaultWattsPlugged = watts;
            SettingsStore.Save();
            Reapply();
        }

        /// <summary>"15 W · 25 W plugged in", "Default", …</summary>
        public static string Summary(Game g)
        {
            if (!ScarlettControl) return OemSoftware;
            int b = GameWatts(g, PowerSource.Battery), p = GameWatts(g, PowerSource.Plugged);
            if (b < 0 && p < 0) return "Default";
            string B(int w) => w < 0 ? "default" : Describe(w);
            return b == p ? Describe(b) : $"{B(b)} on battery · {B(p)} plugged in";
        }

        /// <summary>Whole-device power draw from the battery sensor (only while on battery).</summary>
        public static double? SystemDrawWatts
        {
            get
            {
                try
                {
                    var r = Windows.Devices.Power.Battery.AggregateBattery.GetReport();
                    return r.ChargeRateInMilliwatts is int mw && mw < 0 ? -mw / 1000.0 : null;
                }
                catch { return null; }
            }
        }

        public static void Reapply()
        {
            _reapplyRequested = true;
            Tick();
        }

        private static void Tick()
        {
            if (Backend is not { Busy: false } backend) return;
            if (!Supported)
            {
                // The living-room profile on a device with power control: give back what was applied and stay out.
                ResetAdaptivePower();
                if (_applied > 0) backend.Restore();
                _applied = -1;
                return;
            }
            var source = Source;
            if (!ScarlettControl)
            {
                // Armoury Crate is in charge. It can't be switched from outside (it ignores power-plan changes and
                // its settings), so Scarlett doesn't touch power at all here; per-game limits need Scarlett control.
                ResetAdaptivePower();
                if (_applied > 0) { DebugLogger.Log($"[Power] {backend.OemSoftware} in charge"); backend.Restore(); }
                _applied = -1;
                return;
            }
            int target = AdaptiveTarget(source) ?? EffectiveWatts(ForegroundGame, source);
            // A suspended game no longer owns its per-game limit. Keep the handheld at idle power while
            // Scarlett is in front, and go back to the normal profile when another app takes the screen.
            if (ForegroundGame == null && GameSession.IsForeground(App.MainHwnd) && QuickResume.HasSuspendedGames)
                target = MinWatts;
            bool changed = _reapplyRequested || target != _applied || source != _appliedSource;
            _reapplyRequested = false;
            if (!changed && (target <= 0 || DateTime.UtcNow - _lastApply < backend.Enforce)) return;

            if (target > 0) backend.Apply(target, source, changed);
            else if (_applied > 0)
            {
                DebugLogger.Log($"[Power] back to {backend.OemSoftware}");
                backend.Restore();
            }
            _applied = target;
            _appliedSource = source;
            _lastApply = DateTime.UtcNow;
            if (changed)
            {
                DebugLogger.Log($"[Power] {(ForegroundGame?.Name ?? "default")} {SourceName(source)}: {Describe(target)}");
                Changed?.Invoke();
            }
        }

        /// <summary>Restores a temporary Windows plan left by a previous living-room preview.</summary>
        internal static void RestoreDesktopPreviewPlan()
        {
            const string key = "DesktopPowerPlanRestore";
            try
            {
                var values = Windows.Storage.ApplicationData.Current.LocalSettings.Values;
                if (!values.TryGetValue(key, out var saved) || saved is not string text) return;
                var ids = text.Split('/');
                if (ids.Length == 2 && Guid.TryParse(ids[0], out var previous) && Guid.TryParse(ids[1], out var applied))
                {
                    if (AllyPower.ActivePlan() is not Guid current) return;
                    if (current == applied && !AllyPower.SetActivePlan(previous)) return;
                }
                values.Remove(key);
            }
            catch (Exception ex) { DebugLogger.Log($"[Power] Desktop preview plan recovery failed: {ex.Message}"); }
        }

        // ── Which game is running? ──────────────────────────────────────

        private static DispatcherQueue? _gameDispatcher;
        private static DispatcherQueueTimer? _scanTimer;
        private static (Game Game, string? Directory)[] _gameCatalog = Array.Empty<(Game, string?)>();
        private static HashSet<string> _gameKeys = new();
        private static readonly Dictionary<int, (Process Process, Game[] Games)> Running = new();
        internal static Game[] RunningGames() => Running.Values.SelectMany(entry => entry.Games)
            .Where(game => _gameKeys.Contains(game.Key) && !QuickResume.IsSuspended(game.Key))
            .DistinctBy(game => game.Key).OrderByDescending(game => game.LastPlayed).ToArray();
        private static readonly ConcurrentDictionary<int, ProcessDescription> Descriptions = new();
        private readonly record struct ProcessDescription(string Name, string? Path, string? Family, long Expires);
        private static bool _scanning, _scanAgain;
        private static int _foregroundProbe;

        private static void RefreshGameCatalog()
        {
            _gameCatalog = LibraryService.Games.Select(game => (game, InstallDir(game))).ToArray();
            _gameKeys = _gameCatalog.Select(entry => entry.Game.Key).ToHashSet();
            SelectRunningGame();
            ScanRunningGames();
            OnForegroundChanged();
        }

        private static async void ScanRunningGames()
        {
            if (_scanning) { _scanAgain = true; return; }
            _scanning = true;
            var catalog = _gameCatalog;
            try
            {
                if (catalog.Length == 0) return;
                var found = await Task.Run(() =>
                {
                    var matches = new Dictionary<int, Game[]>();
                    var alive = new HashSet<int>();
                    foreach (var process in Process.GetProcesses())
                    {
                        using (process)
                        {
                            int pid = process.Id;
                            if (pid <= 4 || pid == Environment.ProcessId) continue;
                            alive.Add(pid);
                            var (path, family) = DescribeCached(process);
                            var games = MatchGames(path, family, catalog);
                            if (games.Length > 0) matches.Add(pid, games);
                        }
                    }
                    foreach (var pid in Descriptions.Keys)
                        if (!alive.Contains(pid)) Descriptions.TryRemove(pid, out _);
                    return matches;
                });
                if (catalog != _gameCatalog) return;
                // Exited handlers remove dead processes. A foreground probe may have added a newer
                // process during this scan, so an absent PID is only removed if its handle has exited.
                foreach (var pid in Running.Keys.Where(pid => !found.ContainsKey(pid)).ToArray())
                    if (Running[pid].Process.HasExited) RemoveRunning(pid);
                foreach (var (pid, games) in found) WatchGame(pid, games, catalog);
                SelectRunningGame();
            }
            catch (Exception ex) { DebugLogger.Log($"[Power] game scan failed: {ex.Message}"); }
            finally
            {
                _scanning = false;
                if (_scanAgain) { _scanAgain = false; ScanRunningGames(); }
            }
        }

        private static async void OnForegroundChanged()
        {
            Tick(); // also covers entering or leaving Scarlett while all games are suspended
            int request = ++_foregroundProbe;
            int pid = GameSession.ForegroundProcessId;
            if (pid <= 4 || pid == Environment.ProcessId || Running.ContainsKey(pid) || _gameCatalog.Length == 0) return;
            var catalog = _gameCatalog;
            try
            {
                var games = await Task.Run(() =>
                {
                    var (path, family) = DescribeProcess(pid);
                    return MatchGames(path, family, catalog);
                });
                if (request != _foregroundProbe || pid != GameSession.ForegroundProcessId || games.Length == 0) return;
                WatchGame(pid, games, catalog);
                SelectRunningGame();
            }
            catch (Exception ex) { DebugLogger.Log($"[Power] foreground lookup failed: {ex.Message}"); }
        }

        private static Game[] MatchGames(string? path, string? family, (Game Game, string? Directory)[] catalog)
        {
            if (path == null && family == null) return Array.Empty<Game>();
            return catalog.Where(entry => MatchesInstall(entry.Game, entry.Directory, path, family, exactManual: true))
                .Select(entry => entry.Game).ToArray();
        }

        private static bool MatchesInstall(Game game, string? directory, string? path, string? family, bool exactManual = false) =>
            (family != null && game.Source == GameSource.Xbox && game.SourceId.Equals(family, StringComparison.OrdinalIgnoreCase)) ||
            (path != null && (exactManual && game.Source == GameSource.Manual
                ? game.LaunchKind == LaunchKind.Exe && path.Equals(game.LaunchTarget, StringComparison.OrdinalIgnoreCase)
                : directory != null && path.StartsWith(directory, StringComparison.OrdinalIgnoreCase)));

        private static void WatchGame(int pid, Game[] games, (Game Game, string? Directory)[] catalog)
        {
            if (Running.TryGetValue(pid, out var existing))
            {
                if (!existing.Process.HasExited) { Running[pid] = (existing.Process, games); return; }
                RemoveRunning(pid);
            }
            Process? process = null;
            try
            {
                var watched = process = Process.GetProcessById(pid);
                watched.Exited += (_, _) => _gameDispatcher?.TryEnqueue(() =>
                {
                    if (!Running.TryGetValue(pid, out var entry) || entry.Process != watched) return;
                    RemoveRunning(pid);
                    SelectRunningGame();
                });
                watched.EnableRaisingEvents = true;
                // A PID from an earlier scan may already have been reused. Verify it after opening the handle.
                var (path, family) = DescribeProcess(pid);
                var confirmed = MatchGames(path, family, catalog);
                if (!watched.HasExited && confirmed.Length > 0)
                {
                    Running.Add(pid, (watched, confirmed));
                    process = null;
                }
            }
            catch (InvalidOperationException) { } // exited before the handle could be acquired
            catch (ArgumentException) { }
            catch (System.ComponentModel.Win32Exception) { }
            finally { process?.Dispose(); }
        }

        private static void RemoveRunning(int pid)
        {
            if (Running.Remove(pid, out var entry)) entry.Process.Dispose();
        }

        private static void SelectRunningGame()
        {
            var before = ForegroundGame?.Key;
            ForegroundGame = Running.Values.SelectMany(entry => entry.Games)
                .Where(game => _gameKeys.Contains(game.Key) && !QuickResume.IsSuspended(game.Key))
                .MaxBy(game => game.LastPlayed);
            if (ForegroundGame?.Key != before) Changed?.Invoke();
            Tick();
        }

        /// <summary>Processes that belong to this game (by install folder, or package family for Xbox games).</summary>
        public static List<int> GameProcessIds(Game g, bool exactManual = false)
        {
            var ids = new List<int>();
            var dir = InstallDir(g);
            foreach (var proc in Process.GetProcesses())
            {
                using (proc)
                {
                    int pid = proc.Id;
                    if (pid <= 4 || pid == Environment.ProcessId) continue;
                    var (path, family) = DescribeCached(proc);
                    if (!MatchesInstall(g, dir, path, family, exactManual)) continue;
                    (path, family) = DescribeProcess(pid);
                    if (MatchesInstall(g, dir, path, family, exactManual)) ids.Add(pid);
                }
            }
            return ids;
        }

        internal static Game? GameForForegroundProcess(int pid, string? includeSuspendedKey = null)
        {
            if (pid <= 4 || pid == Environment.ProcessId) return null;
            var (path, family) = DescribeProcess(pid);
            return LibraryService.Games
                .Where(game => !game.IsApp && (game.Key == includeSuspendedKey || !QuickResume.IsSuspended(game.Key)))
                .Select(game => (game, directory: InstallDir(game)))
                .Where(entry => family != null && entry.game.Source == GameSource.Xbox &&
                                    entry.game.SourceId.Equals(family, StringComparison.OrdinalIgnoreCase)
                    || (path != null && (entry.game.Source == GameSource.Manual
                        ? entry.game.LaunchKind == LaunchKind.Exe && path.Equals(entry.game.LaunchTarget, StringComparison.OrdinalIgnoreCase)
                        : entry.directory != null && path.StartsWith(entry.directory, StringComparison.OrdinalIgnoreCase))))
                .OrderByDescending(entry => entry.directory?.Length ?? 0)
                .Select(entry => entry.game)
                .FirstOrDefault();
        }

        private static string? InstallDir(Game g)
        {
            var dir = g.InstallDir ?? (g.LaunchKind == LaunchKind.Exe ? Path.GetDirectoryName(g.LaunchTarget) : null);
            // Ignore drive roots and other too-broad folders.
            return string.IsNullOrEmpty(dir) || dir.TrimEnd('\\').Length <= 3 ? null : dir.TrimEnd('\\') + "\\";
        }

        private static (string? Path, string? Family) DescribeCached(Process process)
        {
            string name;
            try { name = process.ProcessName; }
            catch (InvalidOperationException) { return default; }
            int pid = process.Id;
            long now = Environment.TickCount64;
            if (Descriptions.TryGetValue(pid, out var cached) && cached.Name == name && cached.Expires > now)
                return (cached.Path, cached.Family);
            var (path, family) = DescribeProcess(pid);
            Descriptions[pid] = new(name, path, family, now + 30_000);
            return (path, family);
        }

        private static (string? Path, string? Family) DescribeProcess(int pid)
        {
            var h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, (uint)pid);
            if (h == IntPtr.Zero) return (null, null);
            try
            {
                string? path = null, family = null;
                var sb = new StringBuilder(1024);
                int len = sb.Capacity;
                if (QueryFullProcessImageName(h, 0, sb, ref len)) path = sb.ToString();
                uint flen = 256;
                var fsb = new StringBuilder((int)flen);
                if (GetPackageFamilyName(h, ref flen, fsb) == 0) family = fsb.ToString();
                return (path, family);
            }
            finally { CloseHandle(h); }
        }

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int GetPackageFamilyName(IntPtr h, ref uint len, StringBuilder name);
    }
}
