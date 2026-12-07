using Microsoft.UI.Dispatching;
using Scarlett.Models;
using Scarlett.Services.Library;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services
{
    /// <summary>
    /// Drives the player's own copy of Lossless Scaling (a separate app, sold on Steam): finds it, starts it, and asks it to
    /// scale the game in front by pressing its Scale shortcut, which is how the app itself expects to be used. For frame
    /// generation it changes the frame generation part of its settings file while it is closed, then starts it again.
    /// Scarlett doesn't include it or know whether it is scaling: it records what it did. Everything fails soft.
    /// The rules (paths, the shortcut, when to act, the settings file) are in <see cref="LosslessScalingRules"/>.
    /// </summary>
    internal static class LosslessScaling
    {
        // ── Finding it ──────────────────────────────────────────────────

        private static volatile string? _exePath;
        private static int _looking;
        private static DateTime _lookedAt = DateTime.MinValue;

        /// <summary>Where LosslessScaling.exe is, or null when it wasn't found (or hasn't been looked for yet).</summary>
        public static string? ExePath => _exePath;
        public static bool Installed => _exePath != null;

        /// <summary>Look for it again off the UI thread, at most every 30 seconds unless forced.</summary>
        public static void Refresh(bool force = false)
        {
            if (!force && DateTime.UtcNow - _lookedAt < TimeSpan.FromSeconds(30)) return;
            if (Interlocked.Exchange(ref _looking, 1) == 1) return;
            _lookedAt = DateTime.UtcNow;
            _ = Task.Run(() =>
            {
                try
                {
                    var found = Find();
                    if (found != _exePath) DebugLogger.Log(found != null ? $"[Lossless] found {found}" : "[Lossless] not installed");
                    _exePath = found;
                }
                catch (Exception ex) { DebugLogger.Log($"[Lossless] looking for it failed: {ex.Message}"); }
                finally { Interlocked.Exchange(ref _looking, 0); }
            });
        }

        /// <summary>In a Steam library (its app manifest's folder first), else where a running copy was started from.</summary>
        private static string? Find()
        {
            var libraries = new List<(string, string?)>();
            foreach (var apps in GameSources.SteamAppsFolders())
            {
                string? dir = null;
                try
                {
                    var manifest = Path.Combine(apps, $"appmanifest_{LosslessScalingRules.SteamAppId}.acf");
                    if (File.Exists(manifest)) dir = VdfNode.Parse(File.ReadAllText(manifest)).Child("AppState")?.Get("installdir");
                }
                catch (Exception ex) { DebugLogger.Log($"[Lossless] reading its Steam manifest failed: {ex.Message}"); }
                libraries.Add((apps, dir));
            }
            var exe = LosslessScalingRules.ExeCandidates(libraries).FirstOrDefault(File.Exists);
            if (exe != null) return exe;
            return RunningProcess(out var path) != 0 && path != null && File.Exists(path) ? path : null;
        }

        // ── Its process ─────────────────────────────────────────────────

        /// <summary>The id of a running Lossless Scaling (0: not running), and where its program is when that can be read.</summary>
        private static int RunningProcess(out string? path)
        {
            path = null;
            var found = Process.GetProcessesByName(LosslessScalingRules.ProcessName);
            try
            {
                if (found.Length == 0) return 0;
                path = ProcessPath(found[0].Id);
                return found[0].Id;
            }
            finally { foreach (var p in found) p.Dispose(); }
        }

        private static (int Pid, DateTime At) _runningCache;

        /// <summary>The id of the running Lossless Scaling, or 0; looked up at most once a second (the menu asks every second).</summary>
        public static int RunningPid
        {
            get
            {
                var cached = _runningCache;
                if (DateTime.UtcNow - cached.At < TimeSpan.FromSeconds(1)) return cached.Pid;
                int pid = RunningProcess(out _);
                _runningCache = (pid, DateTime.UtcNow);
                return pid;
            }
        }

        public static bool Running => RunningPid != 0;

        // ── Its settings ────────────────────────────────────────────────

        /// <summary>
        /// %LOCALAPPDATA%\Lossless Scaling\Settings.xml. A packaged app sees the real folder here; Windows would keep new
        /// files Scarlett creates in it (the backup) in Scarlett's private copy, so Package.appxmanifest excludes this
        /// folder from that, and the settings file itself is changed in place (changes to an existing file under AppData
        /// always go to the real file).
        /// </summary>
        private static string SettingsPath =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Lossless Scaling", "Settings.xml");

        private static volatile SettingsSeen? _settings;
        private sealed record SettingsSeen(DateTime Written, LosslessShortcut Shortcut, bool Admin, bool Editable);

        /// <summary>The Scale shortcut from Lossless Scaling's settings (its default when they can't be read). Read again when the file changes.</summary>
        public static LosslessShortcut Shortcut => ReadSettings().Shortcut;

        /// <summary>Its settings file is there and reads as one Scarlett can change frame generation in.</summary>
        public static bool SettingsEditable => ReadSettings().Editable;

        private static (LosslessShortcut Shortcut, bool Admin, bool Editable) ReadSettings()
        {
            try
            {
                var path = SettingsPath;
                if (!File.Exists(path)) return (new LosslessShortcut(LosslessScalingRules.DefaultCombo, LosslessShortcutSource.Default), false, false);
                var written = File.GetLastWriteTimeUtc(path);
                if (_settings is { } s && s.Written == written) return (s.Shortcut, s.Admin, s.Editable);
                string text = Decode(ReadShared(path)).Text;
                var shortcut = LosslessScalingRules.ShortcutFrom(text);
                bool admin = LosslessScalingRules.StartsAsAdmin(text);
                bool editable = LosslessScalingRules.CanEditFrameGeneration(text);
                _settings = new SettingsSeen(written, shortcut, admin, editable);
                DebugLogger.Log($"[Lossless] shortcut {shortcut.Source}: {shortcut.Raw ?? "Ctrl+Alt+S"}{(admin ? "; starts as admin" : "")}{(editable ? "" : "; frame generation can't be set in its settings")}");
                return (shortcut, admin, editable);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Lossless] reading its settings failed: {ex.Message}");
                return (new LosslessShortcut(LosslessScalingRules.DefaultCombo, LosslessShortcutSource.Default), false, false);
            }
        }

        /// <summary>A file's bytes, shared with Lossless Scaling, which may be writing it right now.</summary>
        private static byte[] ReadShared(string path)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            return memory.ToArray();
        }

        /// <summary>The text of the settings file, and the byte order mark it starts with (kept when Scarlett writes it back).</summary>
        private static (string Text, byte[] Bom, Encoding Encoding) Decode(byte[] bytes)
        {
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
                return (new UTF8Encoding(false).GetString(bytes, 3, bytes.Length - 3), new byte[] { 0xEF, 0xBB, 0xBF }, new UTF8Encoding(false));
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
                return (new UnicodeEncoding(false, false).GetString(bytes, 2, bytes.Length - 2), new byte[] { 0xFF, 0xFE }, new UnicodeEncoding(false, false));
            return (new UTF8Encoding(false).GetString(bytes), Array.Empty<byte>(), new UTF8Encoding(false));
        }

        // ── What Scarlett did, per game session ─────────────────────────

        private sealed class Session
        {
            public int Presses;
            /// <summary>The Lossless Scaling process the presses went to: a new one starts out not scaling.</summary>
            public int LosslessPid;
            public LosslessOutcome Last;
        }

        private static readonly object Gate = new();
        private static readonly Dictionary<string, Session> Sessions = new();
        private static int _busy;

        /// <summary>What Scarlett last did for this game's session, and whether its latest press asked to scale (false: to stop).</summary>
        public static (LosslessOutcome Outcome, bool AskedToScale) LastFor(Game game, IntPtr window)
        {
            int pid = WindowProcess(window);
            if (pid == 0) return (LosslessOutcome.None, false);
            int running = RunningPid;
            lock (Gate)
            {
                if (!Sessions.TryGetValue(LosslessScalingRules.SessionKey(game.Key, pid), out var s)) return (LosslessOutcome.None, false);
                // Lossless Scaling closed or restarted since: whatever was asked no longer holds.
                if (s.Last == LosslessOutcome.Asked && s.LosslessPid != running) return (LosslessOutcome.None, false);
                return (s.Last, LosslessScalingRules.AskedToScale(s.Presses));
            }
        }

        /// <summary>Scarlett already acted for this session (so it doesn't press again by itself).</summary>
        private static bool Handled(string session)
        {
            lock (Gate) return Sessions.ContainsKey(session);
        }

        private static void Record(string session, LosslessOutcome outcome, int losslessPid = 0, bool pressed = false)
        {
            lock (Gate)
            {
                if (!Sessions.TryGetValue(session, out var s)) Sessions[session] = s = new Session();
                if (pressed)
                {
                    if (s.LosslessPid != losslessPid) s.Presses = 0;
                    s.LosslessPid = losslessPid;
                    s.Presses++;
                }
                s.Last = outcome;
            }
        }

        // ── Asking it to scale ──────────────────────────────────────────

        /// <summary>
        /// Start Lossless Scaling if it isn't running, put the game back in front and press the Scale shortcut once (which
        /// switches scaling on or off). <paramref name="auto"/>: Scarlett is doing it by itself as the game starts, so it
        /// holds back when Lossless Scaling already looks to be scaling the game. Never throws.
        /// </summary>
        public static void Ask(Game game, IntPtr window, bool auto, TimeSpan delay) =>
            _ = Task.Run(() => PressAsync(game, window, auto, delay)); // off the UI thread: it waits, presses keys and looks at processes

        private static async Task<LosslessOutcome> PressAsync(Game game, IntPtr window, bool auto, TimeSpan delay)
        {
            if (Interlocked.Exchange(ref _busy, 1) == 1)
            {
                DebugLogger.Log($"[Lossless] still busy with the last request; {game.Name} skipped");
                return LosslessOutcome.None;
            }
            string tag = auto ? "auto" : "menu";
            string? session = null;
            try
            {
                if (delay > TimeSpan.Zero) await Task.Delay(delay);
                if (!IsAlive(window)) window = GameSession.MainWindow(game);
                int gamePid = WindowProcess(window);
                if (gamePid == 0) { DebugLogger.Log($"[Lossless] {tag}: {game.Name} has no window"); return LosslessOutcome.NotInFront; }
                session = LosslessScalingRules.SessionKey(game.Key, gamePid);

                var shortcut = Shortcut;
                if (shortcut.Combo == 0)
                {
                    DebugLogger.Log($"[Lossless] {tag}: can't press its shortcut ({shortcut.Raw})");
                    Record(session, LosslessOutcome.NoShortcut);
                    return LosslessOutcome.NoShortcut;
                }

                int losslessPid = RunningProcess(out _);
                if (losslessPid == 0)
                {
                    losslessPid = await StartAsync();
                    if (losslessPid == 0) { Record(session, LosslessOutcome.DidNotStart); return LosslessOutcome.DidNotStart; }
                    MinimizeWindows(losslessPid);
                    await Task.Delay(300);
                }
                else if (auto && SeemsScaling(losslessPid, window))
                {
                    DebugLogger.Log($"[Lossless] auto: {game.Name} already looks scaled; not pressing");
                    Record(session, LosslessOutcome.AlreadyScaling);
                    return LosslessOutcome.AlreadyScaling;
                }

                if (!await ReturnToGameAsync(window))
                {
                    DebugLogger.Log($"[Lossless] {tag}: {game.Name} isn't in front; not pressing");
                    Record(session, LosslessOutcome.NotInFront);
                    return LosslessOutcome.NotInFront;
                }
                Press(shortcut.Combo);
                Record(session, LosslessOutcome.Asked, losslessPid, pressed: true);
                bool toScale;
                lock (Gate) toScale = LosslessScalingRules.AskedToScale(Sessions[session].Presses);
                DebugLogger.Log($"[Lossless] {tag}: pressed {shortcut.Raw ?? "Ctrl + Alt + S"} for {game.Name} (asking to {(toScale ? "scale" : "stop")})");
                _ = LogOutputAsync(losslessPid, window);
                return LosslessOutcome.Asked;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Lossless] {tag}: failed: {ex.Message}");
                if (session != null) Record(session, LosslessOutcome.DidNotStart);
                return LosslessOutcome.DidNotStart;
            }
            finally { Interlocked.Exchange(ref _busy, 0); }
        }

        /// <summary>
        /// Start it as if opened from the desktop, through Explorer: a program Scarlett starts itself runs in Scarlett's
        /// package context, where Windows keeps new files it writes under AppData in a private copy, and Lossless Scaling's
        /// settings must stay its own. Started directly only when that didn't work. Waits until it has had time to set up
        /// its shortcut. Returns its process id, or 0.
        /// </summary>
        private static async Task<int> StartAsync()
        {
            var exe = ExePath;
            if (exe == null || !File.Exists(exe)) { DebugLogger.Log("[Lossless] not found; can't start it"); return 0; }
            if (ReadSettings().Admin) DebugLogger.Log("[Lossless] it starts as admin: Windows may ask first");
            try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{exe}\"") { UseShellExecute = true })?.Dispose(); }
            catch (Exception ex) { DebugLogger.Log($"[Lossless] starting it through Explorer failed: {ex.Message}"); }
            int pid = await WaitForProcessAsync(TimeSpan.FromSeconds(8));
            if (pid == 0)
            {
                try
                {
                    Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe)! })?.Dispose();
                    DebugLogger.Log("[Lossless] started it directly");
                }
                catch (Exception ex) { DebugLogger.Log($"[Lossless] starting it failed: {ex.Message}"); return 0; }
                pid = await WaitForProcessAsync(TimeSpan.FromSeconds(10));
                if (pid == 0) { DebugLogger.Log("[Lossless] it didn't start"); return 0; }
            }
            // Its window shows once it is set up (it registers the shortcut then); one kept in the tray never shows.
            var since = DateTime.UtcNow;
            while (DateTime.UtcNow - since < TimeSpan.FromSeconds(6) && TopWindows(pid).All(w => !w.Visible)) await Task.Delay(250);
            await Task.Delay(1500);
            _runningCache = default;
            DebugLogger.Log($"[Lossless] started (process {pid})");
            return pid;
        }

        private static async Task<int> WaitForProcessAsync(TimeSpan limit)
        {
            var since = DateTime.UtcNow;
            while (DateTime.UtcNow - since < limit)
            {
                int pid = RunningProcess(out _);
                if (pid != 0) return pid;
                await Task.Delay(250);
            }
            return 0;
        }

        /// <summary>Open Lossless Scaling's own window (for its profiles, frame generation and scaling settings): bring it back, or start it.</summary>
        public static void Open(TimeSpan delay) => _ = Task.Run(() => OpenAsync(delay));

        private static async Task OpenAsync(TimeSpan delay)
        {
            try
            {
                if (delay > TimeSpan.Zero) await Task.Delay(delay);
                int pid = RunningProcess(out _);
                if (pid == 0) { await StartAsync(); return; }
                // Its main window: the biggest, shown or hidden in the tray.
                var main = TopWindows(pid).Where(w => w.Box.Width >= 320 && w.Box.Height >= 200)
                    .OrderByDescending(w => (long)w.Box.Width * w.Box.Height).FirstOrDefault();
                if (main.Hwnd == IntPtr.Zero)
                {
                    // Nothing to show: opening the program again lets it bring up its own window.
                    if (ExePath is { } exe) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{exe}\"") { UseShellExecute = true })?.Dispose();
                    DebugLogger.Log("[Lossless] asked it to show its window");
                    return;
                }
                if (!main.Visible) ShowWindow(main.Hwnd, 5 /* SW_SHOW */);
                if (IsIconic(main.Hwnd)) ShowWindow(main.Hwnd, 9 /* SW_RESTORE */);
                Activate(main.Hwnd);
                DebugLogger.Log($"[Lossless] opened its window (in front: {GameSession.IsForeground(main.Hwnd)})");
            }
            catch (Exception ex) { DebugLogger.Log($"[Lossless] opening it failed: {ex.Message}"); }
        }

        /// <summary>Its windows out of the way after it starts, so the game can have the front again. Fails harmlessly when it runs as admin.</summary>
        private static void MinimizeWindows(int pid)
        {
            foreach (var w in TopWindows(pid))
                if (w.Visible && !IsIconic(w.Hwnd)) ShowWindow(w.Hwnd, 6 /* SW_MINIMIZE */);
        }

        /// <summary>Put the game back in front (starting Lossless Scaling can take it) and say whether it is.</summary>
        private static async Task<bool> ReturnToGameAsync(IntPtr window)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (GameSession.IsForeground(window)) return true;
                if (attempt == 0) LaunchMonitor.BringToFront(window);
                else Activate(window);
                await Task.Delay(400);
            }
            return GameSession.IsForeground(window);
        }

        /// <summary>
        /// Windows only hands the front to the process that had the last input: a released Alt counts (the same rule
        /// App.TakeForeground works with), then the window is asked again.
        /// </summary>
        private static void Activate(IntPtr hwnd)
        {
            LaunchMonitor.BringToFront(hwnd);
            if (GameSession.IsForeground(hwnd)) return;
            GameSession.SetMappedKey(0x12, down: true);
            GameSession.SetMappedKey(0x12, down: false);
            SetForegroundWindow(hwnd);
        }

        /// <summary>
        /// Press the shortcut for the window in front: modifiers, then the key, held ~60 ms (as GameSession.TapKey does, so
        /// a program that checks the keyboard once per frame sees it), then released in reverse.
        /// </summary>
        private static void Press(int combo)
        {
            var keys = KeyCombo.Keys(combo);
            foreach (var key in keys) GameSession.SetMappedKey(key, down: true);
            Thread.Sleep(60);
            for (int i = keys.Count - 1; i >= 0; i--) GameSession.SetMappedKey(keys[i], down: false);
        }

        /// <summary>For the log: whether an output window shows up after asking (a guess: see LooksLikeScalingOutput).</summary>
        private static async Task LogOutputAsync(int losslessPid, IntPtr window)
        {
            await Task.Delay(2500);
            try { DebugLogger.Log($"[Lossless] output window seen 2.5 s later: {SeemsScaling(losslessPid, window)}"); }
            catch { }
        }

        /// <summary>A Lossless Scaling window covers the game's display, always on top: it looks to be scaling.</summary>
        private static bool SeemsScaling(int losslessPid, IntPtr gameWindow)
        {
            if (DisplayOf(gameWindow) is not { } display) return false;
            return TopWindows(losslessPid).Any(w =>
                LosslessScalingRules.LooksLikeScalingOutput(w.Visible, IsIconic(w.Hwnd), (GetWindowLong(w.Hwnd, -20 /* GWL_EXSTYLE */) & 0x8 /* WS_EX_TOPMOST */) != 0, w.Box, display));
        }

        // ── Frame generation ────────────────────────────────────────────

        /// <summary>Scarlett switching frame generation for a game (Busy, to Target), or how its last switch ended.</summary>
        internal sealed record FrameGenStatus(string GameKey, int Target, bool Busy, LosslessFrameGenProblem Problem, DateTime At);

        /// <summary>What Scarlett last started Lossless Scaling with: its process, the multiplier its settings held for the game, and the game session.</summary>
        private sealed record AppliedFrameGen(int LosslessPid, int Multiplier, string GameKey, string Session);

        private static volatile FrameGenStatus? _fgStatus;
        private static volatile AppliedFrameGen? _applied;
        private static int _fgSeq;
        private static readonly SemaphoreSlim FrameGenGate = new(1, 1);

        /// <summary>The frame generation Scarlett last applied for a game (0: off, or never chosen in Scarlett).</summary>
        public static int ChosenFrameGen(Game game) => SettingsStore.Data.LosslessFrameGen.TryGetValue(game.Key, out var x) ? x : 0;

        /// <summary>
        /// The multiplier Lossless Scaling is generating frames at for this game, as far as Scarlett knows: it set the
        /// settings, started this copy of Lossless Scaling and its last press for the game's session asked it to scale.
        /// 0 otherwise (including when it was changed or stopped in Lossless Scaling itself, which Scarlett can't see).
        /// </summary>
        public static int ActiveFrameGen(Game game, IntPtr window)
        {
            var a = _applied;
            if (a == null || a.Multiplier == 0 || a.GameKey != game.Key) return 0;
            int pid = WindowProcess(window);
            if (pid == 0 || a.Session != LosslessScalingRules.SessionKey(game.Key, pid)) return 0;
            return IsScaling(a) ? a.Multiplier : 0;
        }

        /// <summary>For the overlay (any thread): the multiplier of frame generation Scarlett has on for the game it set it for, else 0.</summary>
        public static int FrameGenNow
        {
            get
            {
                var a = _applied;
                return a != null && a.Multiplier > 0 && IsScaling(a) ? a.Multiplier : 0;
            }
        }

        private static bool IsScaling(AppliedFrameGen a)
        {
            if (a.LosslessPid == 0 || a.LosslessPid != RunningPid) return false;
            lock (Gate)
                return Sessions.TryGetValue(a.Session, out var s) && s.LosslessPid == a.LosslessPid && s.Last == LosslessOutcome.Asked
                       && LosslessScalingRules.AskedToScale(s.Presses);
        }

        /// <summary>A switch in progress for this game, or what went wrong with the last one (for a minute); null otherwise.</summary>
        public static FrameGenStatus? FrameGenStatusFor(Game game)
        {
            var s = _fgStatus;
            if (s == null || s.GameKey != game.Key) return null;
            if (s.Busy) return s;
            return s.Problem != LosslessFrameGenProblem.None && DateTime.UtcNow - s.At < TimeSpan.FromMinutes(1) ? s : null;
        }

        /// <summary>
        /// Set Lossless Scaling's frame generation for the game in front: Off, 2×, 3× or 4×. Remembered for the game at
        /// once; applied <see cref="LosslessScalingRules.FrameGenSettle"/> after the last change (a later change replaces
        /// one still waiting), off the UI thread, one switch at a time. See <see cref="SwitchAsync"/>.
        /// </summary>
        public static void SetFrameGen(Game game, IntPtr window, int multiplier, TimeSpan delay)
        {
            multiplier = LosslessScalingRules.FrameGenChoice(multiplier);
            var d = SettingsStore.Data;
            bool changed = !d.LosslessFrameGen.TryGetValue(game.Key, out int was) || was != multiplier;
            d.LosslessFrameGen[game.Key] = multiplier;
            if (changed) SettingsStore.Save();
            DebugLogger.Log($"[Lossless] frame generation for {game.Name}: {Describe(multiplier)} chosen");
            Switch(game, window, multiplier, auto: false, delay + LosslessScalingRules.FrameGenSettle);
        }

        private static string Describe(int multiplier) => multiplier > 0 ? $"{multiplier}×" : "off";

        private static void Switch(Game game, IntPtr window, int multiplier, bool auto, TimeSpan delay)
        {
            int seq = Interlocked.Increment(ref _fgSeq);
            _fgStatus = new FrameGenStatus(game.Key, multiplier, true, LosslessFrameGenProblem.None, DateTime.UtcNow);
            _ = Task.Run(() => FrameGenAsync(game, window, multiplier, auto, seq, delay));
        }

        private static bool Superseded(int seq) => seq != Volatile.Read(ref _fgSeq);

        private static async Task FrameGenAsync(Game game, IntPtr window, int multiplier, bool auto, int seq, TimeSpan delay)
        {
            if (delay > TimeSpan.Zero) await Task.Delay(delay);
            if (Superseded(seq)) return; // a later choice replaced this one before it started
            await FrameGenGate.WaitAsync();
            bool held = false;
            var problem = LosslessFrameGenProblem.None;
            try
            {
                if (Superseded(seq)) return;
                // Not while a plain Scale request is pressing keys.
                var since = DateTime.UtcNow;
                while (!(held = Interlocked.CompareExchange(ref _busy, 1, 0) == 0))
                {
                    if (DateTime.UtcNow - since > TimeSpan.FromSeconds(10)) { DebugLogger.Log("[Lossless] frame gen: still busy with a Scale request; not switched"); return; }
                    await Task.Delay(250);
                }
                var watch = Stopwatch.StartNew();
                problem = await SwitchAsync(game, window, multiplier, auto, seq);
                DebugLogger.Log($"[Lossless] {(auto ? "auto" : "frame gen")}: {game.Name} {Describe(multiplier)} {(problem == LosslessFrameGenProblem.None ? "done" : "failed: " + problem)} in {watch.ElapsedMilliseconds} ms{(Superseded(seq) ? " (a newer choice follows)" : "")}");
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Lossless] frame gen: failed: {ex.Message}");
                problem = LosslessFrameGenProblem.SettingsUnchanged;
            }
            finally
            {
                if (held) Interlocked.Exchange(ref _busy, 0);
                if (!Superseded(seq)) _fgStatus = new FrameGenStatus(game.Key, multiplier, false, problem, DateTime.UtcNow);
                FrameGenGate.Release();
            }
        }

        /// <summary>
        /// One switch. Lossless Scaling reads its settings only as it starts and writes them back as it closes, so:
        /// close it if it runs (which also stops scaling), change frame generation in the profile it uses for the game,
        /// start it again, put the game back in front and press the Scale shortcut. Off leaves it closed, unless that
        /// profile also upscales and it was scaling the game. When Scarlett already started it with this frame
        /// generation for the game, only the shortcut is pressed (if Scarlett hasn't asked it to scale yet).
        /// A newer choice waiting stops this one between steps.
        /// </summary>
        private static async Task<LosslessFrameGenProblem> SwitchAsync(Game game, IntPtr window, int multiplier, bool auto, int seq)
        {
            string tag = auto ? "auto" : "frame gen";
            if (!IsAlive(window)) window = GameSession.MainWindow(game);
            int gamePid = WindowProcess(window);
            if (gamePid == 0) { DebugLogger.Log($"[Lossless] {tag}: {game.Name} has no window"); return LosslessFrameGenProblem.NotInFront; }
            string session = LosslessScalingRules.SessionKey(game.Key, gamePid);
            var shortcut = Shortcut;
            if (multiplier > 0 && shortcut.Combo == 0)
            {
                DebugLogger.Log($"[Lossless] {tag}: can't press its shortcut ({shortcut.Raw})");
                Record(session, LosslessOutcome.NoShortcut);
                return LosslessFrameGenProblem.NoShortcut;
            }
            string? exe = ProcessPath(gamePid);
            string? title = WindowTitle(window);
            int running = RunningProcess(out _);
            bool wasScaling;
            lock (Gate)
                wasScaling = running != 0 && Sessions.TryGetValue(session, out var s) && s.LosslessPid == running
                             && s.Last == LosslessOutcome.Asked && LosslessScalingRules.AskedToScale(s.Presses);

            // Started by Scarlett with this frame generation already: at most a press.
            var applied = _applied;
            if (running != 0 && applied != null && applied.LosslessPid == running && applied.Multiplier == multiplier && applied.GameKey == game.Key)
            {
                if (wasScaling || multiplier == 0) { DebugLogger.Log($"[Lossless] {tag}: already {Describe(multiplier)}"); return LosslessFrameGenProblem.None; }
                if (auto && SeemsScaling(running, window))
                {
                    DebugLogger.Log($"[Lossless] auto: {game.Name} already looks scaled; not pressing");
                    Record(session, LosslessOutcome.AlreadyScaling);
                    return LosslessFrameGenProblem.None;
                }
                _applied = applied with { Session = session };
                return await ScaleAsync(game, window, session, running, shortcut, tag);
            }

            if (running != 0)
            {
                DebugLogger.Log($"[Lossless] {tag}: closing it (process {running}) to change its settings{(wasScaling ? "; it was scaling the game" : "")}");
                if (!await CloseAsync(running)) return LosslessFrameGenProblem.CouldNotClose;
            }
            if (Superseded(seq)) return LosslessFrameGenProblem.None;

            var (problem, upscales) = WriteFrameGen(exe, title, multiplier);
            if (problem != LosslessFrameGenProblem.None)
            {
                // Put it back as it was: running, and scaling if it was.
                if (running != 0 && !Superseded(seq) && await StartAsync() is int again and not 0)
                {
                    MinimizeWindows(again);
                    if (wasScaling) await ScaleAsync(game, window, session, again, shortcut, tag);
                }
                return problem;
            }
            if (Superseded(seq)) return LosslessFrameGenProblem.None;

            if (multiplier == 0 && !(upscales && wasScaling))
            {
                _applied = null;
                if (running != 0) Record(session, LosslessOutcome.None);
                DebugLogger.Log($"[Lossless] {tag}: frame generation off; Lossless Scaling left closed");
                return LosslessFrameGenProblem.None;
            }

            int pid = await StartAsync();
            if (pid == 0) { Record(session, LosslessOutcome.DidNotStart); return LosslessFrameGenProblem.DidNotStart; }
            _applied = new AppliedFrameGen(pid, multiplier, game.Key, session);
            MinimizeWindows(pid);
            await Task.Delay(300);
            if (Superseded(seq)) return LosslessFrameGenProblem.None;
            return await ScaleAsync(game, window, session, pid, shortcut, tag);
        }

        /// <summary>Back to the game and press the Scale shortcut once (a new Lossless Scaling starts out not scaling, so this asks it to scale).</summary>
        private static async Task<LosslessFrameGenProblem> ScaleAsync(Game game, IntPtr window, string session, int losslessPid, LosslessShortcut shortcut, string tag)
        {
            if (shortcut.Combo == 0) { Record(session, LosslessOutcome.NoShortcut); return LosslessFrameGenProblem.NoShortcut; }
            if (!await ReturnToGameAsync(window))
            {
                DebugLogger.Log($"[Lossless] {tag}: {game.Name} isn't in front; not pressing");
                Record(session, LosslessOutcome.NotInFront);
                return LosslessFrameGenProblem.NotInFront;
            }
            Press(shortcut.Combo);
            Record(session, LosslessOutcome.Asked, losslessPid, pressed: true);
            bool toScale;
            lock (Gate) toScale = LosslessScalingRules.AskedToScale(Sessions[session].Presses);
            DebugLogger.Log($"[Lossless] {tag}: pressed {shortcut.Raw ?? "Ctrl + Alt + S"} for {game.Name} (asking to {(toScale ? "scale" : "stop")})");
            _ = LogOutputAsync(losslessPid, window);
            return LosslessFrameGenProblem.None;
        }

        /// <summary>
        /// Close Lossless Scaling so it writes its settings and exits: WM_CLOSE to its main window, as its close button
        /// does. One set to close to the tray only hides, and is then ended (losing only changes made in its window since
        /// it last saved). Windows doesn't let Scarlett close or end it when it runs as admin.
        /// </summary>
        private static async Task<bool> CloseAsync(int pid)
        {
            var windows = TopWindows(pid);
            static long Area((IntPtr Hwnd, bool Visible, ScreenBox Box) w) => (long)w.Box.Width * w.Box.Height;
            // Its main window: the biggest that isn't the always-on-top scaled output.
            var main = windows.Where(w => !IsTopmost(w.Hwnd) && w.Box.Width >= 320 && w.Box.Height >= 200).OrderByDescending(Area).FirstOrDefault();
            if (main.Hwnd == IntPtr.Zero) main = windows.OrderByDescending(Area).FirstOrDefault();
            bool posted = main.Hwnd != IntPtr.Zero && PostMessage(main.Hwnd, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero);
            if (!posted) DebugLogger.Log($"[Lossless] couldn't ask it to close (window {main.Hwnd}, error {Marshal.GetLastWin32Error()})");
            if (posted && await WaitForExitAsync(pid, TimeSpan.FromSeconds(4)))
            {
                DebugLogger.Log("[Lossless] closed it");
                await Task.Delay(300); // its settings are written as it exits
                _runningCache = default;
                return true;
            }
            DebugLogger.Log($"[Lossless] it is still running{(posted ? " (it closes to the tray?)" : "")}; ending it");
            try
            {
                using var p = Process.GetProcessById(pid);
                p.Kill();
            }
            catch (ArgumentException) { } // already gone
            catch (InvalidOperationException) { } // ended as it was asked to
            catch (Exception ex)
            {
                DebugLogger.Log($"[Lossless] ending it failed{(ReadSettings().Admin ? " (it runs as admin)" : "")}: {ex.Message}");
                return false;
            }
            bool gone = await WaitForExitAsync(pid, TimeSpan.FromSeconds(3));
            _runningCache = default;
            DebugLogger.Log(gone ? "[Lossless] ended it" : "[Lossless] it didn't end");
            return gone;
        }

        private static async Task<bool> WaitForExitAsync(int pid, TimeSpan limit)
        {
            var since = DateTime.UtcNow;
            while (DateTime.UtcNow - since < limit)
            {
                if (!IsRunning(pid)) return true;
                await Task.Delay(200);
            }
            return !IsRunning(pid);
        }

        private static bool IsRunning(int pid)
        {
            var found = Process.GetProcessesByName(LosslessScalingRules.ProcessName);
            try { return found.Any(p => p.Id == pid); }
            finally { foreach (var p in found) p.Dispose(); }
        }

        /// <summary>
        /// Change frame generation in Settings.xml while Lossless Scaling is closed (see LosslessScalingRules.WithFrameGeneration):
        /// a copy of the file as it was is kept once (Settings.xml.scarlett-backup, never replaced), the file is rewritten in
        /// place with its own encoding, then read back to check. Returns why it couldn't, and whether the profile upscales.
        /// </summary>
        private static (LosslessFrameGenProblem Problem, bool Upscales) WriteFrameGen(string? exe, string? title, int multiplier)
        {
            var path = SettingsPath;
            try
            {
                if (!File.Exists(path))
                {
                    DebugLogger.Log($"[Lossless] no settings file at {path}; frame generation not changed");
                    return (LosslessFrameGenProblem.SettingsUnchanged, false);
                }
                var bytes = ReadShared(path);
                var (text, bom, encoding) = Decode(bytes);
                var edit = LosslessScalingRules.WithFrameGeneration(text, exe, title, multiplier);
                if (edit.Problem != null)
                {
                    DebugLogger.Log($"[Lossless] not changing {path}: {edit.Problem}");
                    return (LosslessFrameGenProblem.SettingsUnchanged, false);
                }
                if (!edit.Changed)
                {
                    DebugLogger.Log($"[Lossless] {path}: profile \"{edit.Profile}\" already has frame generation {Describe(multiplier)}");
                    return (LosslessFrameGenProblem.None, edit.Upscales);
                }

                var backup = path + ".scarlett-backup";
                if (!File.Exists(backup))
                {
                    using (var copy = new FileStream(backup, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        copy.Write(bytes, 0, bytes.Length);
                    DebugLogger.Log($"[Lossless] kept its settings as they were in {backup}");
                }

                var body = encoding.GetBytes(edit.Xml!);
                var output = new byte[bom.Length + body.Length];
                bom.CopyTo(output, 0);
                body.CopyTo(output, bom.Length);
                // In place: the existing file, so the change lands in the real one Lossless Scaling reads.
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read, 4096, FileOptions.WriteThrough))
                {
                    stream.Write(output, 0, output.Length);
                    stream.SetLength(output.Length);
                    stream.Flush(true);
                }

                var back = Decode(ReadShared(path)).Text;
                var check = LosslessScalingRules.FrameGenerationIn(back, exe, title);
                bool ok = check.Multiplier == multiplier && (multiplier == 0 || check.DrawFps == false);
                DebugLogger.Log($"[Lossless] wrote {path} ({output.Length} bytes, was {bytes.Length}): profile \"{edit.Profile}\" frame generation {Describe(multiplier)}"
                                + $"{(multiplier > 0 ? ", Draw FPS off" : "")}; read back: {(check.Multiplier is int m ? Describe(m) : "unknown")}, Draw FPS {check.DrawFps?.ToString() ?? "unknown"} ({(ok ? "ok" : "MISMATCH")})");
                _settings = null;
                return (ok ? LosslessFrameGenProblem.None : LosslessFrameGenProblem.SettingsUnchanged, edit.Upscales);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Lossless] changing {path} failed: {ex.Message}");
                return (LosslessFrameGenProblem.SettingsUnchanged, false);
            }
        }

        // ── Scaling a game as it starts ─────────────────────────────────

        private static DispatcherQueueTimer? _watch;
        private static Func<bool>? _menuOpen;
        private static IntPtr _front;
        private static DateTime _frontSince;
        private static Game? _frontGame;
        private static int _frontPid;
        private static bool _frontLauncher;

        public static bool ScalesOnStart(Game game) => SettingsStore.Data.LosslessScalingGames.Contains(game.Key);

        public static void SetScalesOnStart(Game game, bool on)
        {
            var list = SettingsStore.Data.LosslessScalingGames;
            if (on == list.Contains(game.Key)) return;
            if (on) list.Add(game.Key); else list.Remove(game.Key);
            SettingsStore.Save();
            DebugLogger.Log($"[Lossless] scale {game.Name} when it starts: {(on ? "on" : "off")}");
        }

        /// <summary>
        /// Look for Lossless Scaling, and watch for games set to "Scale when this game starts": once such a game's window has
        /// been in front for <see cref="LosslessScalingRules.SettleTime"/> (without the in-game menu over it), press the
        /// shortcut once for that session. A resumed Quick Resume game is the same session, so it isn't pressed again.
        /// </summary>
        public static void Start(DispatcherQueue dispatcher, Func<bool> menuOpen)
        {
            Refresh(force: true);
            if (_watch != null) return;
            _menuOpen = menuOpen;
            ForegroundMonitor.Changed += Watch;
            _watch = dispatcher.CreateTimer();
            _watch.Interval = TimeSpan.FromSeconds(2);
            _watch.Tick += (_, _) => Watch();
            _watch.Start();
        }

        private static void Watch()
        {
            try
            {
                if (SettingsStore.Data.LosslessScalingGames.Count == 0) { _front = IntPtr.Zero; return; }
                Refresh();
                if (!Installed) return;
                var hwnd = LaunchMonitor.Foreground;
                var now = DateTime.UtcNow;
                if (_menuOpen?.Invoke() == true) { _frontSince = now; return; } // the menu sits over the game: start counting again after
                if (hwnd != _front)
                {
                    _front = hwnd;
                    _frontSince = now;
                    _frontGame = null;
                    _frontPid = WindowProcess(hwnd);
                    _frontLauncher = LosslessScalingRules.LooksLikeLauncher(ProcessPath(_frontPid));
                }
                // Looked up until found: the game may join the library after its window shows.
                _frontGame ??= PowerService.GameForForegroundProcess(_frontPid);
                if (_frontGame is not { } game || !ScalesOnStart(game)) return;
                string session = LosslessScalingRules.SessionKey(game.Key, _frontPid);
                if (Handled(session) || now - _frontSince < LosslessScalingRules.SettleTime) return;
                if (!GetWindowRect(hwnd, out var r) || DisplayOf(hwnd) is not { } display) return;
                var box = new ScreenBox(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
                if (!LosslessScalingRules.AutoScaleDue(true, false, now - _frontSince, IsIconic(hwnd), LosslessScalingRules.BigEnough(box, display), _frontLauncher)) return;
                Record(session, LosslessOutcome.None); // handled from here on, whatever happens next
                int frameGen = ChosenFrameGen(game);
                DebugLogger.Log($"[Lossless] auto: {game.Name} has been in front {LosslessScalingRules.SettleTime.TotalSeconds:0} s ({box}){(frameGen > 0 ? $"; frame generation {frameGen}×" : "")}");
                // With frame generation chosen for the game, its settings are made to hold it first (that restarts Lossless Scaling).
                if (frameGen > 0) Switch(game, hwnd, frameGen, auto: true, TimeSpan.Zero);
                else Ask(game, hwnd, auto: true, TimeSpan.Zero);
            }
            catch (Exception ex) { DebugLogger.Log($"[Lossless] watch failed: {ex.Message}"); }
        }

        // ── Win32 ───────────────────────────────────────────────────────

        private static bool IsAlive(IntPtr hwnd) => hwnd != IntPtr.Zero && LaunchMonitor.IsAlive(hwnd);

        private static int WindowProcess(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return 0;
            GetWindowThreadProcessId(hwnd, out uint pid);
            return (int)pid;
        }

        /// <summary>Where a process's program is (readable for elevated ones too), or null.</summary>
        private static string? ProcessPath(int pid)
        {
            if (pid <= 4) return null;
            var h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, (uint)pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                int len = sb.Capacity;
                return QueryFullProcessImageName(h, 0, sb, ref len) ? sb.ToString() : null;
            }
            finally { CloseHandle(h); }
        }

        /// <summary>A process's top-level windows (shown or not) with their bounds.</summary>
        private static List<(IntPtr Hwnd, bool Visible, ScreenBox Box)> TopWindows(int pid)
        {
            var list = new List<(IntPtr Hwnd, bool Visible, ScreenBox Box)>();
            if (pid == 0) return list;
            EnumWindows((h, _) =>
            {
                GetWindowThreadProcessId(h, out uint owner);
                if (owner != pid || GetWindow(h, 4 /* GW_OWNER */) != IntPtr.Zero) return true;
                if (GetWindowRect(h, out var r)) list.Add((h, IsWindowVisible(h), new ScreenBox(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top)));
                return true;
            }, IntPtr.Zero);
            return list;
        }

        private static bool IsTopmost(IntPtr hwnd) => (GetWindowLong(hwnd, -20 /* GWL_EXSTYLE */) & 0x8 /* WS_EX_TOPMOST */) != 0;

        /// <summary>A window's title (Lossless Scaling profiles can name a game by it), or null.</summary>
        private static string? WindowTitle(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return null;
            var sb = new StringBuilder(512);
            return GetWindowText(hwnd, sb, sb.Capacity) > 0 ? sb.ToString() : null;
        }

        /// <summary>The bounds of the display a window is on.</summary>
        private static ScreenBox? DisplayOf(IntPtr hwnd)
        {
            var monitor = MonitorFromWindow(hwnd, 2 /* MONITOR_DEFAULTTONEAREST */);
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info)) return null;
            var m = info.rcMonitor;
            return new ScreenBox(m.Left, m.Top, m.Right - m.Left, m.Bottom - m.Top);
        }

        private delegate bool EnumProc(IntPtr h, IntPtr l);
        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }

        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc cb, IntPtr l);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h, uint cmd);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int index);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, StringBuilder text, int max);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
        [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);
    }
}
