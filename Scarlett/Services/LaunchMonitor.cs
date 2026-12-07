using Microsoft.Win32;
using Scarlett.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace Scarlett.Services
{
    /// <summary>A button in a relayed dialog.</summary>
    public sealed record PromptButton(string Label, IntPtr Hwnd);

    /// <summary>
    /// A window from a launcher or the game that wants the player's attention while the game starts.
    /// Native Windows dialogs can be relayed (text + buttons read and clicked for the player); anything else
    /// (custom launcher UIs) has to be shown on top of the loading screen.
    /// </summary>
    /// <param name="Alert">
    /// Likely an error or a question (a dialog from the game itself, or an Xbox / Gaming Services pop-up), so the loading
    /// screen says so clearly. Otherwise it's a launcher window that has stayed up a while and may just be its normal UI.
    /// </param>
    /// <param name="Hint">For a window that's only offered (not an alert): the line shown on the loading screen.</param>
    public sealed record LaunchPrompt(IntPtr Hwnd, string Owner, string Title, string Text, List<PromptButton> Buttons, bool Alert = false, string? Hint = null)
    {
        public bool Native => Buttons.Count > 0;
    }

    /// <summary>What a launching game is doing right now.</summary>
    /// <param name="Failure">
    /// The launch failed and the loading screen should end, with this reason: an update error, or the game (or Xbox's
    /// launch screen) closing before the game's window appeared.
    /// </param>
    public sealed record LaunchStage(string Text, double Progress, IntPtr GameWindow, LaunchPrompt? Prompt, string? Failure = null);

    /// <summary>
    /// Watches a game start: store clients, intermediate launchers (e.g. Epic → Rockstar → GTA V), anti-cheat,
    /// the game process and finally the game's own window. Also spots dialogs that need the player.
    /// </summary>
    public sealed class LaunchMonitor
    {
        private static readonly (string Process, string Name)[] AntiCheats =
        {
            ("BEService", "BattlEye"), ("BEService_x64", "BattlEye"), ("EasyAntiCheat", "Easy Anti-Cheat"),
            ("EasyAntiCheat_EOS", "Easy Anti-Cheat"), ("EACLauncher", "Easy Anti-Cheat"), ("start_protected_game", "Easy Anti-Cheat"),
            ("EAAntiCheat.GameServiceLauncher", "EA anti-cheat"), ("vgc", "Vanguard"), ("Randgrid", "anti-cheat"),
        };

        /// <summary>
        /// Launchers and launcher helpers. Their windows never count as "the game is ready", and their
        /// dialogs are relayed to the player. Match is by process name, optionally with a path fragment.
        /// </summary>
        private static readonly (string Process, string? PathHint, string Name)[] Launchers =
        {
            ("steam", null, "Steam"), ("steamwebhelper", null, "Steam"),
            ("EpicGamesLauncher", null, "Epic Games"), ("EpicWebHelper", null, "Epic Games"), ("legendary", null, "Epic Games"),
            ("Launcher", "Rockstar Games", "Rockstar Games Launcher"), ("LauncherPatcher", "Rockstar Games", "Rockstar Games Launcher"),
            ("RockstarService", null, "Rockstar Games Launcher"), ("SocialClubHelper", null, "Rockstar Games Launcher"),
            ("PlayGTAV", null, "GTA V launcher"), ("PlayGTAIV", null, "GTA IV launcher"), ("PlayRDR2", null, "Red Dead Redemption 2 launcher"),
            ("EADesktop", null, "EA app"), ("EABackgroundService", null, "EA app"), ("Link2EA", null, "EA app"),
            ("upc", null, "Ubisoft Connect"), ("UbisoftConnect", null, "Ubisoft Connect"), ("UplayWebCore", null, "Ubisoft Connect"),
            ("Battle.net", null, "Battle.net"), ("GalaxyClient", null, "GOG Galaxy"),
            ("XboxPcApp", null, "Xbox app"), ("GameLaunchHelper", null, "Xbox"),
            ("GamingServicesUI", null, "Xbox"),
        };

        /// <summary>Always-running helpers: never shown as a launcher stage.</summary>
        private static readonly HashSet<string> BackgroundHelpers = new(StringComparer.OrdinalIgnoreCase)
        {
            "EABackgroundService", "RockstarService", "SocialClubHelper", "EpicWebHelper", "steamwebhelper",
            "UplayWebCore", "EpicOnlineServicesUserHelper", "GameLaunchHelper", "GamingServicesUI",
        };

        /// <summary>Programs in a game's folder that are not the game (anti-cheat bootstrappers, crash handlers, splash launchers).</summary>
        private static readonly string[] NotTheGame =
        {
            "start_protected_game", "EasyAntiCheat", "EACLauncher", "BEService", "UnityCrashHandler", "CrashReport", "CrashHandler",
            "Launcher", "Bootstrap", "Prerequisite", "Redist", "vcredist", "dxsetup", "UE4PrereqSetup", "PlayGTA", "PlayRDR",
        };

        /// <summary>
        /// Programs that are never part of a game, whoever started them: a browser a launcher opened to sign in, console
        /// hosts, crash reporters, store overlays. What they start isn't followed either.
        /// </summary>
        private static readonly HashSet<string> NeverTheGame = new(StringComparer.OrdinalIgnoreCase)
        {
            "explorer", "conhost", "OpenConsole", "WindowsTerminal", "WerFault", "WerMgr", "dllhost", "consent", "rundll32",
            "msedge", "msedgewebview2", "chrome", "firefox", "opera", "brave", "vivaldi", "iexplore",
            "gameoverlayui", "gameoverlayui64", "steamerrorreporter", "steamerrorreporter64", "steamservice",
            "QtWebEngineProcess", "CefSharp.BrowserSubprocess", "crashpad_handler", "CrashReportClient",
            "UnityCrashHandler32", "UnityCrashHandler64",
        };

        private readonly Game _game;
        private readonly string? _dir;
        /// <summary>The exact programs a title added by hand runs as (see <see cref="LaunchIdentity.Programs"/>).</summary>
        private readonly IReadOnlyList<string> _programs;
        /// <summary>
        /// For a title added by hand: its processes and everything they started. What the player added is often not the
        /// game itself but something that starts it (a launcher that hands over and exits, a batch file, a shortcut).
        /// </summary>
        private readonly ProcessFamily _family = new();
        /// <summary>Follow what the title's processes start. Store games are known by their folder, which is enough.</summary>
        private readonly bool _followChildren;
        /// <summary>
        /// Nothing says where the title runs from (a link a store client opens, such as a Steam shortcut to a non-Steam
        /// game): whatever a launcher starts during this launch is taken for it.
        /// </summary>
        private readonly bool _followLaunchers;
        private readonly DateTime _launchedAt;
        /// <summary>Program path of each process seen in the last snapshot.</summary>
        private Dictionary<uint, string?> _paths = new();
        private uint _gameWindowPid;
        private readonly HashSet<uint> _baseline = new();   // launcher processes already running before the launch
        private readonly DateTime _started = DateTime.UtcNow;
        private DateTime? _windowSeenAt;
        private IntPtr _startingWindow;
        private readonly Dictionary<IntPtr, DateTime> _seenWindows = new();
        private string _lastLauncher = "";
        private readonly HashSet<IntPtr> _loggedWindows = new();
        private bool _gameSeen;
        private Windows.ApplicationModel.Store.Preview.InstallControl.AppInstallManager? _installs;
        /// <summary>A standard dialog with a progress bar (a launcher updating itself), seen in the last poll.</summary>
        private (string Owner, string Text, double? Fraction)? _progressDialog;
        /// <summary>Xbox's launch screen (Gaming Services) is up: it shows the game's splash and any update.</summary>
        private bool _xboxScreen;
        private DateTime? _gameGoneAt;
        /// <summary>How long the game may be gone (with nothing else starting it) before the launch counts as failed.</summary>
        private static readonly TimeSpan GoneFor = TimeSpan.FromSeconds(12);

        /// <param name="rootProcess">The process Windows started for the launch, when there was one.</param>
        /// <param name="launchedAt">When the launch began (UTC); only processes started since can be its children.</param>
        public LaunchMonitor(Game game, int? rootProcess = null, DateTime? launchedAt = null)
        {
            _game = game;
            _dir = GameIdentity.Folder(game);
            _programs = GameIdentity.Programs(game);
            var package = LaunchIdentity.PackageFamily(game);
            _launchedAt = (launchedAt ?? _started) - TimeSpan.FromSeconds(1);
            _followChildren = game.Source == GameSource.Manual;
            _followLaunchers = _followChildren && _dir == null && package == null && _programs.Count == 0;
            // The started process may already have handed over and exited; it started when the launch did. Either way its
            // start time is kept, so its id isn't mistaken for it if Windows reuses the id later.
            if (_followChildren && rootProcess is int root && root > 4)
                _family.Add((uint)root, Describe((uint)root).Started ?? _launchedAt);
            if (game.Source == GameSource.Manual)
                DebugLogger.Log($"[Launch] {game.Name} was added by hand: folder {_dir ?? "unknown"}, package {package ?? "none"}, "
                    + $"programs {(_programs.Count > 0 ? string.Join(", ", _programs) : "unknown")}, started process {rootProcess?.ToString() ?? "none"}");
            foreach (var p in Snapshot()) if (p.Launcher != null) _baseline.Add(p.Pid);
        }

        public TimeSpan Elapsed => DateTime.UtcNow - _started;

        /// <summary>
        /// The program whose window was handed over as the game: for a title added by hand, what it really runs as. Null
        /// until the game's window is ready, or when Windows wouldn't say.
        /// </summary>
        public string? GameProgram { get; private set; }

        public LaunchStage Poll()
        {
            var all = Snapshot();
            // An app is whatever it runs; the not-the-game list is for helpers in a game's folder.
            var gamePids = _gamePids;
            var launcherPids = all.Where(p => p.Launcher != null).ToDictionary(p => p.Pid, p => p.Launcher!);
            // Launchers started by this launch (not ones that were already running), minus background helpers.
            var running = all.Where(p => p.Launcher != null && !_baseline.Contains(p.Pid) && !BackgroundHelpers.Contains(p.Name))
                             .Select(p => p.Launcher!).Distinct().ToList();

            var (gameWindow, prompt) = ScanWindows(gamePids, launcherPids);
            if (gameWindow != IntPtr.Zero)
            {
                // Wait a beat once the window shows so we don't reveal a half-drawn splash.
                if (_startingWindow != gameWindow)
                {
                    _startingWindow = gameWindow;
                    _windowSeenAt = null;
                }
                _windowSeenAt ??= DateTime.UtcNow;
                if (DateTime.UtcNow - _windowSeenAt > TimeSpan.FromMilliseconds(700))
                {
                    GameProgram = _paths.GetValueOrDefault(_gameWindowPid);
                    return new LaunchStage(L10n.Get("Ready"), 1, gameWindow, null);
                }
                OtherWindows = OtherWindows.Append(gameWindow).ToArray();
                return new LaunchStage(L10n.Format("Starting0", _game.Name), 0.94, IntPtr.Zero, prompt);
            }
            _windowSeenAt = null;

            // An Xbox game being updated before it starts: progress from Windows' install queue, and its errors.
            var update = XboxUpdate();
            if (update is { Error: int error })
                return new LaunchStage(L10n.Get("UpdateFailed"), 0, IntPtr.Zero, null,
                    Failure: L10n.Format("0CouldnTUpdate1", _game.Name, Scarlett.Services.Downloads.XboxInstaller.StoreError(error)));
            bool updating = update != null;

            // The game (or Xbox's launch screen) ran and closed without the game's window appearing: it crashed,
            // or showed an error and quit.
            if (gamePids.Count > 0 || _xboxScreen || updating || _progressDialog != null) { _gameSeen = true; _gameGoneAt = null; }
            else if (_gameSeen && prompt == null && running.Count == 0)
            {
                _gameGoneAt ??= DateTime.UtcNow;
                if (DateTime.UtcNow - _gameGoneAt > GoneFor)
                    return new LaunchStage(L10n.Format("0Closed", _game.Name), 0, IntPtr.Zero, null,
                        Failure: L10n.Format("0ClosedBeforeItFinishedStarting", _game.Name));
            }
            else _gameGoneAt = null;

            if (_progressDialog is { } pd)
                return new LaunchStage($"{pd.Owner}: {pd.Text}" + (pd.Fraction is double f ? $" · {f:P0}" : ""),
                    0.2 + 0.5 * (pd.Fraction ?? 0), IntPtr.Zero, prompt);
            if (update is { } u)
                return new LaunchStage(L10n.Format("Updating0", _game.Name) + (u.Percent > 0 ? $" {u.Percent / 100:P0}" : ""),
                    0.15 + 0.6 * u.Percent / 100, IntPtr.Zero, prompt);

            var ac = AntiCheats.FirstOrDefault(a => Process.GetProcessesByName(a.Process).Length > 0);
            if (gamePids.Count > 0 && ac.Name != null) return new LaunchStage(L10n.Format("Starting0", ac.Name), 0.65, IntPtr.Zero, prompt);
            if (gamePids.Count > 0) return new LaunchStage(L10n.Format("Loading0", _game.Name), 0.8, IntPtr.Zero, prompt);

            // An intermediate launcher (not the store client we started from) means we're one hop further.
            var storeClient = _game.Source switch { GameSource.Steam => "Steam", GameSource.Epic => "Epic Games", GameSource.Gog => "GOG Galaxy", GameSource.Xbox => "Xbox", _ => "" };
            var hop = running.FirstOrDefault(n => n != storeClient && n != "Steam" && n != "Epic Games" && n != "Xbox");
            if (hop != null)
            {
                _lastLauncher = hop;
                return new LaunchStage(L10n.Format("WaitingFor0", hop), 0.5, IntPtr.Zero, prompt);
            }

            switch (_game.Source)
            {
                case GameSource.Steam:
                    if (Process.GetProcessesByName("steam").Length == 0) return new LaunchStage(L10n.Get("StartingSteam"), 0.12, IntPtr.Zero, prompt);
                    if (SteamRunningAppId() != _game.SourceId) return new LaunchStage(L10n.Get("SteamIsGettingTheGameReady"), 0.3, IntPtr.Zero, prompt);
                    if (ac.Name != null) return new LaunchStage(L10n.Format("Starting0", ac.Name), 0.5, IntPtr.Zero, prompt);
                    return new LaunchStage(L10n.Get("StartingTheGame"), 0.45, IntPtr.Zero, prompt);
                case GameSource.Epic:
                    if (Process.GetProcessesByName("legendary").Length > 0) return new LaunchStage(L10n.Get("SigningInToEpicGames"), 0.3, IntPtr.Zero, prompt);
                    if (Process.GetProcessesByName("EpicGamesLauncher").Length > 0) return new LaunchStage(L10n.Get("EpicGamesIsGettingTheGameReady"), 0.35, IntPtr.Zero, prompt);
                    return new LaunchStage(L10n.Get("StartingTheGame"), 0.4, IntPtr.Zero, prompt);
                case GameSource.Xbox:
                    return new LaunchStage(_xboxScreen ? L10n.Format("XboxIsGetting0Ready", _game.Name) : L10n.Get("StartingTheGame"), 0.35, IntPtr.Zero, prompt);
                default:
                    return new LaunchStage(_lastLauncher.Length > 0 ? L10n.Format("WaitingFor0", _lastLauncher) : L10n.Get("Starting"), 0.3, IntPtr.Zero, prompt);
            }
        }

        /// <summary>True while any of the game's own processes is running.</summary>
        public bool GameRunning() => Snapshot().Any(p => p.IsGame && p.Launcher == null);

        /// <summary>
        /// The program of the title's process that owns the window in front (as of the last <see cref="GameRunning"/> or
        /// <see cref="Poll"/>), or null when something else is in front. For a title added by hand this is how the game
        /// behind a launcher is found: the launcher's window was handed over, and the game it starts comes later.
        /// </summary>
        public string? ForegroundProgram()
        {
            var front = GetForegroundWindow();
            if (front == IntPtr.Zero || !GetWindowRect(front, out var r) || r.Right - r.Left < 640 || r.Bottom - r.Top < 360) return null;
            GetWindowThreadProcessId(front, out uint pid);
            if (!_gamePids.Contains(pid) && HostedAppProcess(front) is uint hosted) pid = hosted;
            return _gamePids.Contains(pid) ? _paths.GetValueOrDefault(pid) : null;
        }

        private static string? SteamRunningAppId() =>
            Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")?.GetValue("RunningAppID") is int id && id != 0 ? id.ToString() : null;

        // ── Processes ───────────────────────────────────────────────────

        private sealed record Proc(uint Pid, string Name, string? Path, bool IsGame, string? Launcher, DateTime? Started);

        private List<Proc> Snapshot()
        {
            var all = new List<Proc>();
            var running = new List<ProcessEntry>();
            var paths = new Dictionary<uint, string?>();
            Dictionary<uint, DateTime?>? launchers = _followLaunchers ? new() : null;
            foreach (var (pid, parent, name) in RunningProcesses())
            {
                if (pid <= 4 || pid == Environment.ProcessId) continue;
                var (path, family, started) = Describe(pid);
                bool isGame = LaunchIdentity.Matches(_game, _dir, _programs, path, family);
                string? launcher = null;
                // An app that is itself a launcher (the Xbox app, Steam, the EA app...) is what was asked for, not a hop on the way.
                if (!(isGame && _game.IsApp))
                    foreach (var l in Launchers)
                        if (name.Equals(l.Process, StringComparison.OrdinalIgnoreCase)
                            && (l.PathHint == null || (path?.Contains(l.PathHint, StringComparison.OrdinalIgnoreCase) ?? false)))
                        { launcher = l.Name; break; }
                paths[pid] = path;
                if (_followChildren)
                {
                    running.Add(new ProcessEntry(pid, parent, name, started));
                    if (isGame) _family.Add(pid, started);
                    if (launcher != null) launchers?.TryAdd(pid, started);
                }
                all.Add(new Proc(pid, name, path, isGame, launcher, started));
            }
            if (_followChildren && (_family.Count > 0 || launchers is { Count: > 0 }))
                _family.Grow(running, _launchedAt, process => !NeverTheGame.Contains(process.Name) && !BackgroundHelpers.Contains(process.Name), launchers);

            var result = new List<Proc>();
            var gamePids = new HashSet<uint>();
            foreach (var p in all)
            {
                bool isGame = p.IsGame || _family.Contains(p.Pid);
                if (isGame && !p.IsGame && _loggedProcesses.Add(p.Pid))
                    DebugLogger.Log($"[Launch] {_game.Name}: following {p.Name} ({p.Path ?? "path unknown"}), started by the launch");
                if (isGame && p.Launcher == null && (_game.IsApp || !IsHelper(p.Name))) gamePids.Add(p.Pid);
                if (isGame || p.Launcher != null) result.Add(p with { IsGame = isGame });
            }
            _paths = paths;
            _gamePids = gamePids;
            return result;
        }

        private readonly HashSet<uint> _loggedProcesses = new();
        /// <summary>The title's own processes in the last snapshot: not launchers, and not helpers in its folder.</summary>
        private HashSet<uint> _gamePids = new();

        private static bool IsHelper(string name) => NotTheGame.Any(n => name.Contains(n, StringComparison.OrdinalIgnoreCase));

        /// <summary>Every running process with its parent's id and its name (without ".exe").</summary>
        private static List<(uint Pid, uint Parent, string Name)> RunningProcesses()
        {
            var list = new List<(uint, uint, string)>();
            var snapshot = CreateToolhelp32Snapshot(0x2 /* TH32CS_SNAPPROCESS */, 0);
            if (snapshot != IntPtr.Zero && snapshot != new IntPtr(-1))
            {
                try
                {
                    var entry = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
                    for (bool more = Process32FirstW(snapshot, ref entry); more; more = Process32NextW(snapshot, ref entry))
                    {
                        var name = entry.szExeFile ?? "";
                        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
                        list.Add((entry.th32ProcessID, entry.th32ParentProcessID, name));
                    }
                }
                finally { CloseHandle(snapshot); }
                if (list.Count > 0) return list;
            }
            // No snapshot: still list the processes, without who started them.
            foreach (var p in Process.GetProcesses())
            {
                list.Add(((uint)p.Id, 0, p.ProcessName));
                p.Dispose();
            }
            return list;
        }

        // ── Windows: the game's window, and prompts that need the player ─

        private (IntPtr Game, LaunchPrompt? Prompt) ScanWindows(HashSet<uint> gamePids, Dictionary<uint, string> launcherPids)
        {
            int screenW = GetSystemMetrics(0), screenH = GetSystemMetrics(1);
            IntPtr game = IntPtr.Zero;
            LaunchPrompt? prompt = null;   // needs the player
            LaunchPrompt? offer = null;    // can be shown (Y), but is just progress or the launcher's normal UI
            _progressDialog = null;
            _xboxScreen = false;
            var now = DateTime.UtcNow;
            var visible = new HashSet<IntPtr>();
            var others = new List<IntPtr>();

            EnumWindows((hwnd, _) =>
            {
                if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) return true;
                GetWindowThreadProcessId(hwnd, out uint pid);
                if (!gamePids.Contains(pid) && HostedAppProcess(hwnd) is uint hosted) pid = hosted;
                bool fromGame = gamePids.Contains(pid);
                bool fromLauncher = launcherPids.TryGetValue(pid, out var launcherName);
                if (!fromGame && !fromLauncher && _game.Source != GameSource.Xbox) return true;
                if (!GetWindowRect(hwnd, out var r)) return true;
                int w = r.Right - r.Left, h = r.Bottom - r.Top;
                if (w < 120 || h < 60) return true; // tray helpers, tooltips
                var className = ClassName(hwnd);
                if (className.Equals("GAMINGSERVICESUI_HOSTING_WINDOW_CLASS", StringComparison.OrdinalIgnoreCase))
                {
                    // Xbox's launch screen: the game's splash, and progress while it updates (or an error it can't
                    // tell us about). It's a loading step; the player can still look at it (Y).
                    Track(hwnd, "Xbox", className, w, h);
                    visible.Add(hwnd);
                    others.Add(hwnd);
                    if (!IsHidden(hwnd))
                    {
                        _xboxScreen = true;
                        offer ??= new LaunchPrompt(hwnd, "Xbox", WindowText(hwnd), "", new List<PromptButton>(), Hint: L10n.Get("XboxIsGettingTheGameReadyPressYToSeeItsScreen"));
                    }
                    return true;
                }
                if (!fromGame && !fromLauncher) return true;
                Track(hwnd, fromLauncher ? launcherName! : "game", className, w, h);
                visible.Add(hwnd);

                // A standard Windows dialog (message box) from the game or a launcher: relay it.
                if (className == "#32770")
                {
                    var (text, buttons, hasProgress, fraction) = ReadDialog(hwnd);
                    var owner = fromLauncher ? launcherName! : _gameName();
                    if (hasProgress)
                    {
                        // A dialog with a progress bar (e.g. "Minecraft Updater"): a loading step, not a question.
                        _progressDialog ??= (owner, FirstLine(text) is { Length: > 0 } line ? line : WindowText(hwnd), fraction);
                        offer ??= new LaunchPrompt(hwnd, owner, WindowText(hwnd), "", new List<PromptButton>(), Hint: L10n.Format("0IsWorkingPressYToSeeIt", owner));
                        others.Add(hwnd);
                        return true;
                    }
                    if (buttons.Count > 0)
                    {
                        prompt ??= new LaunchPrompt(hwnd, owner, WindowText(hwnd), text, buttons);
                        others.Add(hwnd);
                        return true;
                    }
                }

                bool owned = GetWindow(hwnd, 4 /* GW_OWNER */) != IntPtr.Zero;
                bool large = w >= screenW * 0.7 && h >= screenH * 0.7;
                // A console (a batch file starting the game, or the game's own log window) is never the game's window.
                if (!_game.IsApp && className is "ConsoleWindowClass" or "CASCADIA_HOSTING_WINDOW_CLASS") { others.Add(hwnd); return true; }
                // An app's main window is the app (no splash screens or launchers to wait out), at any reasonable size.
                bool settledWindowed = _game.IsApp ? w >= 480 && h >= 300
                    : w >= 960 && h >= 540 && now - _seenWindows[hwnd] > TimeSpan.FromSeconds(8);
                if (fromGame && !owned && (large || settledWindowed))
                {
                    if (game == IntPtr.Zero || large) { game = hwnd; _gameWindowPid = pid; }
                    return true;
                }

                others.Add(hwnd); // kept behind the loading screen

                // A window from the game that isn't the game: a titled window that stays up is usually an error or a
                // question (e.g. the Minecraft Launcher's error window). Splash screens have no title bar, so untitled windows
                // get longer (a splash can sit there a while), but a stub like Minecraft: Java Edition's
                // "click here to use the launcher to play" must not leave the loading screen up forever.
                if (fromGame && prompt == null && now - _seenWindows[hwnd] > TimeSpan.FromSeconds(HasTitleBar(hwnd) ? 3 : 20) && !IsHidden(hwnd))
                    prompt = new LaunchPrompt(hwnd, _game.Name, WindowText(hwnd), "", new List<PromptButton>(), Alert: true);

                // A custom launcher window that has stayed up a while may want the player (sign-in,
                // "play offline?", updates). It can't be read; the loading screen offers to show it (Y).
                if (fromLauncher && offer == null && now - _seenWindows[hwnd] > TimeSpan.FromSeconds(15) && !IsHidden(hwnd))
                    offer = new LaunchPrompt(hwnd, launcherName!, WindowText(hwnd), "", new List<PromptButton>());
                return true;
            }, IntPtr.Zero);
            prompt ??= offer;
            OtherWindows = others;

            foreach (var gone in _seenWindows.Keys.Where(k => !visible.Contains(k)).ToList()) _seenWindows.Remove(gone);
            return (game, prompt);
        }

        private string _gameName() => _game.Name;

        /// <summary>
        /// Store (UWP) apps draw inside a frame owned by ApplicationFrameHost; the app's own process owns the CoreWindow in it.
        /// Returns that process, or null for any other window.
        /// </summary>
        private static uint? HostedAppProcess(IntPtr hwnd)
        {
            if (!ClassName(hwnd).Equals("ApplicationFrameWindow", StringComparison.Ordinal)) return null;
            var core = FindWindowEx(hwnd, IntPtr.Zero, "Windows.UI.Core.CoreWindow", null);
            if (core == IntPtr.Zero) return null;
            GetWindowThreadProcessId(core, out uint pid);
            return pid == 0 ? null : pid;
        }

        /// <summary>
        /// A window the player could be using instead of Scarlett: visible, not ours, and not part of the Windows shell.
        /// Used to let an app's loading screen go when the app comes to the front in a way it can't recognise.
        /// </summary>
        public static bool IsOtherAppWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !IsWindowVisible(hwnd) || IsIconic(hwnd)) return false;
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0 || pid == Environment.ProcessId) return false;
            try
            {
                using var owner = Process.GetProcessById((int)pid);
                return !SystemSurfaces.Contains(owner.ProcessName);
            }
            catch (ArgumentException) { return false; } // already closed
        }

        /// <summary>Note a window seen during the launch (logged once, so a stuck launch can be understood from the log).</summary>
        private void Track(IntPtr hwnd, string owner, string className, int w, int h)
        {
            if (!_seenWindows.ContainsKey(hwnd)) _seenWindows[hwnd] = DateTime.UtcNow;
            if (_loggedWindows.Add(hwnd))
                DebugLogger.Log($"[Launch] window from {owner}: {className} {w}x{h} \"{WindowText(hwnd)}\"{(HasTitleBar(hwnd) ? " titled" : "")}{(GetWindow(hwnd, 4) != IntPtr.Zero ? " owned" : "")}");
        }

        private static bool HasTitleBar(IntPtr hwnd) => (GetWindowLong(hwnd, -16 /* GWL_STYLE */) & 0x00C00000 /* WS_CAPTION */) == 0x00C00000;

        /// <summary>
        /// Not meant to be seen: hidden by its own app, click-through or never activated. Xbox mode cloaks every app that
        /// isn't in front (DWM_CLOAKED_SHELL), which doesn't count: those windows are real and waiting.
        /// </summary>
        private static bool IsHidden(IntPtr hwnd)
        {
            if (DwmGetWindowAttribute(hwnd, 14 /* DWMWA_CLOAKED */, out int cloaked, sizeof(int)) == 0 && (cloaked & 1 /* DWM_CLOAKED_APP */) != 0) return true;
            int ex = GetWindowLong(hwnd, -20 /* GWL_EXSTYLE */);
            return (ex & 0x00000020 /* WS_EX_TRANSPARENT */) != 0 || (ex & 0x08000000 /* WS_EX_NOACTIVATE */) != 0;
        }

        /// <summary>Launcher / splash windows seen in the last poll (everything that isn't the game's own window).</summary>
        public IReadOnlyList<IntPtr> OtherWindows { get; private set; } = Array.Empty<IntPtr>();

        /// <summary>Keep detected launchers below the loading surface without changing focus.</summary>
        public static void PushBehind(IEnumerable<IntPtr> windows)
        {
            foreach (var window in windows)
                if (IsWindow(window) && (GetWindowLong(window, -20 /* GWL_EXSTYLE */) & 0x8 /* WS_EX_TOPMOST */) != 0)
                    SetWindowPos(window, HWND_NOTOPMOST, 0, 0, 0, 0, NoSizeMoveActivate);
        }

        private static readonly HashSet<string> SystemSurfaces = new(StringComparer.OrdinalIgnoreCase)
        {
            "explorer", "GameBar", "GameBarFTServer", "TextInputHost", "ShellExperienceHost",
            "StartMenuExperienceHost", "SearchHost", "dwm", "ShellHost", "XboxGameBarWidgets", "LockApp",
        };

        /// <summary>Raise the loading surface only if another app covers its centre. Never activate it.</summary>
        public static void KeepLoadingAboveCover(IntPtr loadingWindow)
        {
            if (!GetWindowRect(loadingWindow, out var bounds)) return;
            var hit = WindowFromPoint(new POINT { X = (bounds.Left + bounds.Right) / 2, Y = (bounds.Top + bounds.Bottom) / 2 });
            var covering = GetAncestor(hit, 2 /* GA_ROOT */);
            if (covering == IntPtr.Zero || covering == loadingWindow) return;
            GetWindowThreadProcessId(covering, out uint pid);
            if (pid == 0 || pid == Environment.ProcessId) return;
            try
            {
                using var owner = Process.GetProcessById((int)pid);
                if (!SystemSurfaces.Contains(owner.ProcessName)) SetTopmost(loadingWindow, true);
            }
            catch (ArgumentException) { } // the splash window already closed
        }

        /// <summary>Text (static labels) and push buttons of a classic dialog.</summary>
        private static (string Text, List<PromptButton> Buttons, bool HasProgress, double? Fraction) ReadDialog(IntPtr dialog)
        {
            var text = new StringBuilder();
            var buttons = new List<PromptButton>();
            bool hasProgress = false;
            double? fraction = null;
            EnumChildWindows(dialog, (child, _) =>
            {
                if (!IsWindowVisible(child)) return true;
                var cls = ClassName(child);
                if (cls.Equals("msctls_progress32", StringComparison.OrdinalIgnoreCase))
                {
                    hasProgress = true;
                    if ((GetWindowLong(child, -16 /* GWL_STYLE */) & 0x08 /* PBS_MARQUEE */) == 0)
                    {
                        long low = (long)SendMessage(child, 0x0407 /* PBM_GETRANGE */, (IntPtr)1, IntPtr.Zero);
                        long high = (long)SendMessage(child, 0x0407 /* PBM_GETRANGE */, IntPtr.Zero, IntPtr.Zero);
                        long pos = (long)SendMessage(child, 0x0408 /* PBM_GETPOS */, IntPtr.Zero, IntPtr.Zero);
                        if (high > low) fraction = Math.Clamp((double)(pos - low) / (high - low), 0, 1);
                    }
                    return true;
                }
                var label = WindowText(child).Replace("&", "").Trim();
                if (label.Length == 0) return true;
                if (cls == "Button")
                {
                    int style = GetWindowLong(child, -16 /* GWL_STYLE */) & 0x0F;
                    // BS_PUSHBUTTON (0) / BS_DEFPUSHBUTTON (1) only: skip check boxes, radio buttons, group boxes.
                    if ((style == 0 || style == 1) && IsWindowEnabled(child)) buttons.Add(new PromptButton(label, child));
                }
                else if (cls == "Static" || cls == "RichEdit20W" || cls == "Edit")
                {
                    if (text.Length > 0) text.Append('\n');
                    text.Append(label);
                }
                return true;
            }, IntPtr.Zero);
            return (text.ToString(), buttons, hasProgress, fraction);
        }

        private static string FirstLine(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";

        /// <summary>This Xbox game's update in Windows' install queue: progress, or the error it stopped with. Null when none.</summary>
        private (double Percent, int? Error)? XboxUpdate()
        {
            if (_game.Source != GameSource.Xbox) return null;
            try
            {
                _installs ??= new Windows.ApplicationModel.Store.Preview.InstallControl.AppInstallManager();
                foreach (var item in _installs.AppInstallItems)
                {
                    if (!item.PackageFamilyName.Equals(_game.SourceId, StringComparison.OrdinalIgnoreCase)) continue;
                    var st = item.GetCurrentStatus();
                    switch (st.InstallState)
                    {
                        case Windows.ApplicationModel.Store.Preview.InstallControl.AppInstallState.Completed:
                        case Windows.ApplicationModel.Store.Preview.InstallControl.AppInstallState.Canceled:
                            continue;
                        case Windows.ApplicationModel.Store.Preview.InstallControl.AppInstallState.Error:
                            DebugLogger.Log($"[Launch] {_game.Name} update failed: 0x{st.ErrorCode?.HResult:X8}");
                            return (st.PercentComplete, st.ErrorCode?.HResult ?? unchecked((int)0x80004005));
                        default:
                            return (st.PercentComplete, null);
                    }
                }
            }
            catch (Exception ex) { DebugLogger.Log($"[Launch] install queue check failed: {ex.Message}"); }
            return null;
        }

        /// <summary>Press a relayed dialog button for the player.</summary>
        public static void Click(PromptButton button) => PostMessage(button.Hwnd, 0x00F5 /* BM_CLICK */, IntPtr.Zero, IntPtr.Zero);

        public static bool IsAlive(IntPtr hwnd) => IsWindow(hwnd) && IsWindowVisible(hwnd);

        public static bool IsCloaked(IntPtr hwnd) =>
            DwmGetWindowAttribute(hwnd, 14 /* DWMWA_CLOAKED */, out int cloaked, sizeof(int)) == 0 && cloaked != 0;

        private static string ClassName(IntPtr hwnd)
        {
            var sb = new StringBuilder(256);
            GetClassName(hwnd, sb, sb.Capacity);
            return sb.ToString();
        }

        private static string WindowText(IntPtr hwnd)
        {
            int len = GetWindowTextLength(hwnd);
            if (len <= 0) return "";
            var sb = new StringBuilder(len + 1);
            GetWindowText(hwnd, sb, sb.Capacity);
            return sb.ToString();
        }

        private static (string? Path, string? Family, DateTime? Started) Describe(uint pid)
        {
            var h = OpenProcess(0x1000, false, pid);
            if (h == IntPtr.Zero) return (null, null, null);
            try
            {
                string? path = null, family = null;
                var sb = new StringBuilder(1024);
                int len = sb.Capacity;
                if (QueryFullProcessImageName(h, 0, sb, ref len)) path = sb.ToString();
                uint flen = 256;
                var fsb = new StringBuilder((int)flen);
                if (GetPackageFamilyName(h, ref flen, fsb) == 0) family = fsb.ToString();
                DateTime? started = GetProcessTimes(h, out long created, out _, out _, out _) && created > 0 ? DateTime.FromFileTimeUtc(created) : null;
                return (path, family, started);
            }
            finally { CloseHandle(h); }
        }

        // ── Window ordering helpers for the launch screen ───────────────

        private static readonly IntPtr HWND_TOPMOST = new(-1), HWND_NOTOPMOST = new(-2);
        private const uint NoSizeMoveActivate = 0x0001 | 0x0002 | 0x0010;

        /// <summary>Keep Scarlett above everything (store clients, launchers) while the game loads.</summary>
        public static void SetTopmost(IntPtr hwnd, bool topmost) =>
            SetWindowPos(hwnd, topmost ? HWND_TOPMOST : HWND_NOTOPMOST, 0, 0, 0, 0, NoSizeMoveActivate);

        /// <summary>Put a launcher's window above the (topmost) loading screen so the player can answer it.</summary>
        public static void Surface(IntPtr hwnd)
        {
            SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, 0x0001 | 0x0002);
            ShowWindow(hwnd, 9 /* SW_RESTORE */);
            SetForegroundWindow(hwnd);
        }

        /// <summary>Undo <see cref="Surface"/> (if the window is still around).</summary>
        public static void Unsurface(IntPtr hwnd)
        {
            if (IsWindow(hwnd)) SetWindowPos(hwnd, HWND_NOTOPMOST, 0, 0, 0, 0, NoSizeMoveActivate);
        }

        public static IntPtr Foreground => GetForegroundWindow();

        /// <summary>Keep ordinary startup windows from claiming focus while the loader is active.</summary>
        public static void LockForeground(bool locked) => LockSetForegroundWindow(locked ? 1u : 2u);

        public static void BringToFront(IntPtr hwnd)
        {
            if (GetForegroundWindow() == hwnd) return;
            if (IsIconic(hwnd)) ShowWindow(hwnd, 9 /* SW_RESTORE */);
            else if (!IsWindowVisible(hwnd)) ShowWindow(hwnd, 4 /* SW_SHOWNOACTIVATE */);
            SetForegroundWindow(hwnd);
        }

        private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc cb, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT point);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? className, string? title);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool LockSetForegroundWindow(uint code);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int cmd);
        [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);
        [DllImport("user32.dll")] private static extern int GetWindowTextLength(IntPtr hwnd);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PROCESSENTRY32W
        {
            public uint dwSize, cntUsage, th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID, cntThreads, th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
        }
        [DllImport("kernel32.dll")] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32FirstW(IntPtr snapshot, ref PROCESSENTRY32W entry);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32NextW(IntPtr snapshot, ref PROCESSENTRY32W entry);
        [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(IntPtr h, out long created, out long exited, out long kernel, out long user);
        [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int GetPackageFamilyName(IntPtr h, ref uint len, StringBuilder name);
    }
}
