using Microsoft.Win32;
using Scarlett.Services.Library;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Downloads
{
    /// <summary>
    /// Steam games, downloaded by the Steam client running silently in the background (no Steam window).
    /// Scarlett writes the game's install manifest marked "needs download", then quietly restarts Steam so it
    /// picks it up. If a Steam game is being played, the restart waits until that game is closed.
    /// Progress comes from the manifest Steam keeps updating.
    /// When Steam is running, the download is first asked of the running client through Steam's remote-install
    /// service (<see cref="SteamRemoteClient"/>), which needs no restart and so doesn't wait for a game; anything that
    /// stops that route before Steam has taken the game on falls back to the method above.
    /// </summary>
    internal sealed class SteamInstaller : IInstaller
    {
        public bool CanPause => false;

        /// <summary>Set once Steam accepted this job through the remote route (account, this PC's session).</summary>
        private (string User, ulong Instance)? _remote;

        public async Task RunAsync(DownloadJob job, Action report, CancellationToken ct)
        {
            var steam = GameSources.SteamPath() ?? throw new InvalidOperationException(L10n.Get("SteamIsnTInstalled"));
            var appId = job.Item.Id;

            if (SteamRunning() && await TryRemoteAsync(job, report, appId, ct) is string remoteManifest)
            {
                await MonitorAsync(job, report, steam, appId, remoteManifest, ct);
                return;
            }

            var appsDir = PickLibrary();
            var manifest = Path.Combine(appsDir, $"appmanifest_{appId}.acf");

            if (!File.Exists(manifest))
            {
                var installDir = Regex.Replace(job.Item.Title, @"[<>:""/\\|?*]", "").Trim();
                File.WriteAllText(manifest, $$"""
                    "AppState"
                    {
                    	"appid"		"{{appId}}"
                    	"Universe"		"1"
                    	"name"		"{{job.Item.Title.Replace("\"", "")}}"
                    	"StateFlags"		"1026"
                    	"installdir"		"{{installDir}}"
                    	"LastUpdated"		"0"
                    	"SizeOnDisk"		"0"
                    	"buildid"		"0"
                    	"BytesToDownload"		"0"
                    	"BytesDownloaded"		"0"
                    	"AutoUpdateBehavior"		"0"
                    	"AllowOtherDownloadsWhileRunning"		"0"
                    	"ScheduledAutoUpdate"		"0"
                    }
                    """);
                DebugLogger.Log($"[Steam] wrote {manifest}");
            }

            // Never interrupt a play session: wait for any Steam game to close before restarting Steam.
            int waitingFor = 0;
            while (GameInTheWay() is var running && running != 0)
            {
                var game = LibraryService.Games.Concat(LibraryService.Hidden)
                    .FirstOrDefault(g => g.Source == Scarlett.Models.GameSource.Steam && g.SourceId == running.ToString());
                if (running != waitingFor)
                {
                    waitingFor = running;
                    job.WaitingFor = game?.Name ?? SteamAppName(running);
                    DebugLogger.Log($"[Steam] {job.Title} waits for {job.WaitingFor ?? "an unknown game"} ({running}) to close");
                }
                job.WaitingForSuspended = game != null && QuickResume.IsSuspended(game.Key);
                job.State = DownloadState.WaitingForGame;
                report();
                await Task.Delay(5000, ct);
            }
            job.WaitingFor = null;
            job.WaitingForSuspended = false;

            job.State = DownloadState.Starting;
            job.Message = L10n.Get("StartingSteamInTheBackground");
            report();
            await RestartSteamSilentlyAsync(steam, ct);
            await MonitorAsync(job, report, steam, appId, manifest, ct);
        }

        /// <summary>Until the manifest says installed. Progress as below; on the remote route Steam's own figures when it gives them.</summary>
        private async Task MonitorAsync(DownloadJob job, Action report, string steam, string appId, string manifest, CancellationToken ct)
        {
            // Steam doesn't update the manifest while downloading, so progress is estimated from the total size
            // in Steam's content log and the bytes Steam has written to disk since the download began.
            var logPath = Path.Combine(steam, "logs", "content_log.txt");
            var startedAt = DateTime.Now;
            var started = DateTime.UtcNow;
            long baseline = SteamBytesWritten();
            long lastWritten = 0;
            var lastTime = DateTime.UtcNow;
            long totalHint = 0;
            var remote = new RemoteProgress(_remote, appId);
            Stopwatch? stopped = null;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                await Task.Delay(1500, ct);
                if (!File.Exists(manifest)) throw new InvalidOperationException(L10n.Get("SteamRemovedTheInstall"));
                var text = File.ReadAllText(manifest);
                var st = VdfNode.Parse(text).Child("AppState");
                int.TryParse(st?.Get("StateFlags"), out var flags);
                if (flags == 4) return; // fully installed

                // Steam gave up (it keeps the game paused in its own queue): say why instead of sitting at 0%.
                // A full disk is final; anything else gets a minute in case Steam picks it up again by itself.
                if (SteamRemoteData.SteamGaveUp(text) is int result)
                {
                    stopped ??= Stopwatch.StartNew();
                    if (result == SteamRemoteData.DiskFull || stopped.Elapsed > TimeSpan.FromSeconds(60))
                    {
                        string why = StopMessage(result, manifest, text);
                        DebugLogger.Log($"[Steam] {job.Title}: Steam stopped the download (result {result}): {why}");
                        throw new InstallFailedException(result == SteamRemoteData.DiskFull ? DownloadFailure.DiskSpace : DownloadFailure.Other, why);
                    }
                }
                else stopped = null;

                if (await remote.PollAsync(ct) is { } app && app.BytesToDownload > 0)
                {
                    // Steam's own figures, when the remote service gives them.
                    job.BytesTotal = (long)Math.Min(app.BytesToDownload, long.MaxValue);
                    job.BytesDone = (long)Math.Min(app.BytesDownloaded, app.BytesToDownload);
                    job.BytesPerSecond = app.BytesDownloadRate;
                    job.BytesKind = "steam download bytes";
                    job.WrittenBytes = app.BytesToStage > 0 ? (long)Math.Min(app.BytesStaged, long.MaxValue) : null;
                    job.Progress = Math.Min(0.99, (double)job.BytesDone / job.BytesTotal);
                    job.State = DownloadState.Downloading;
                    report();
                    continue;
                }

                if (totalHint == 0) totalHint = TotalFromContentLog(logPath, appId, startedAt);
                long written = Math.Max(0, SteamBytesWritten() - baseline);
                if (baseline == 0) { baseline = SteamBytesWritten(); written = 0; } // Steam wasn't up yet

                var now = DateTime.UtcNow;
                job.BytesPerSecond = Math.Max(0, (written - lastWritten) / Math.Max(0.5, (now - lastTime).TotalSeconds));
                lastWritten = written;
                lastTime = now;

                if (totalHint > 0)
                {
                    job.BytesTotal = totalHint;
                    job.BytesDone = Math.Min(written, totalHint);
                    // Everything Steam's processes wrote to disk (decompressed files, and its own small writes).
                    job.BytesKind = "steam disk writes";
                    job.WrittenBytes = null;
                    job.Progress = Math.Min(0.99, (double)written / totalHint);
                    job.State = DownloadState.Downloading;
                }
                else
                {
                    job.State = DownloadState.Starting;
                    job.Message = remote.Last is { InSteamsQueue: true, NumDownloading: 0 } ? L10n.Get("QueuedInSteam") : L10n.Get("WaitingForSteam");
                    if (DateTime.UtcNow - started > TimeSpan.FromMinutes(2) && Process.GetProcessesByName("steam").Length == 0)
                    {
                        started = DateTime.UtcNow;
                        StartSteamSilently(steam);
                    }
                }
                report();
            }
        }

        private static string StopMessage(int result, string manifest, string text)
        {
            if (result != SteamRemoteData.DiskFull) return $"Steam stopped the download (Steam error {result})";
            ulong needed = SteamRemoteData.BytesNeeded(text);
            long free = 0;
            try { free = new DriveInfo(Path.GetPathRoot(manifest)!).AvailableFreeSpace; } catch { }
            return DownloadFailures.DiskSpace(needed, free);
        }

        private static readonly Regex UpdateStarted = new(@"^\[(?<t>[\d\- :]+)\] AppID (?<id>\d+) update started : download \d+/(?<dl>\d+), store \d+/\d+, reuse \d+/\d+, delta \d+/\d+, stage \d+/(?<stage>\d+)", RegexOptions.Compiled);

        /// <summary>Bytes Steam will write for this update ("stage" size, else download size), from content_log.txt.</summary>
        private static long TotalFromContentLog(string logPath, string appId, DateTime since)
        {
            try
            {
                using var fs = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                fs.Seek(Math.Max(0, fs.Length - 256 * 1024), SeekOrigin.Begin);
                using var reader = new StreamReader(fs);
                long total = 0;
                string? line;
                while ((line = reader.ReadLine()) != null)
                {
                    var m = UpdateStarted.Match(line);
                    if (!m.Success || m.Groups["id"].Value != appId) continue;
                    if (DateTime.TryParse(m.Groups["t"].Value, out var t) && t < since.AddMinutes(-1)) continue;
                    long.TryParse(m.Groups["stage"].Value, out var stage);
                    long.TryParse(m.Groups["dl"].Value, out var dl);
                    total = stage > 0 ? stage : dl;
                }
                return total;
            }
            catch { return 0; }
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct IoCounters { public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes; }

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        private static extern bool GetProcessIoCounters(IntPtr process, out IoCounters counters);

        /// <summary>Total bytes written by Steam's processes so far.</summary>
        private static long SteamBytesWritten()
        {
            long total = 0;
            foreach (var p in Process.GetProcessesByName("steam"))
            {
                try { if (GetProcessIoCounters(p.Handle, out var c)) total += (long)c.WriteBytes; }
                catch { }
                finally { p.Dispose(); }
            }
            return total;
        }

        public void Pause(DownloadJob job) { }
        public void Resume(DownloadJob job) { }

        public void Cancel(DownloadJob job)
        {
            string appId = job.Item.Id;
            if (_remote is { } remote)
            {
                // Started in the running Steam: ask it to drop the game, unless a manifest already says it's installed.
                if (InstalledManifestExists(appId)) { DebugLogger.Log($"[SteamRemote] cancel: {appId} is already installed; leaving it"); return; }
                _ = Task.Run(async () =>
                {
                    var result = await SteamRemoteClient.UninstallAsync(remote.User, remote.Instance, appId);
                    if (result.Status == SteamRemoteStatus.Ok) { DebugLogger.Log($"[SteamRemote] cancel: Steam is removing {appId}"); return; }
                    DebugLogger.Log($"[SteamRemote] cancel: {result.Detail}; removing the manifest instead");
                    DeleteManifests(appId);
                });
                return;
            }
            DeleteManifests(appId);
        }

        /// <summary>Removing the manifest stops Steam from continuing the download after its next restart. Never an installed one.</summary>
        private static void DeleteManifests(string appId)
        {
            try
            {
                foreach (var dir in GameSources.SteamAppsFolders())
                {
                    var m = Path.Combine(dir, $"appmanifest_{appId}.acf");
                    if (File.Exists(m) && VdfNode.Parse(File.ReadAllText(m)).Child("AppState")?.Get("StateFlags") != "4") File.Delete(m);
                }
            }
            catch (Exception ex) { DebugLogger.Log($"[Steam] cancel cleanup failed: {ex.Message}"); }
        }

        // ── The remote route ──────────────────────────────────────────────

        /// <summary>
        /// Ask the running Steam to install the game. Returns the manifest to monitor once Steam has visibly taken the game
        /// on, or null to fall back (logged with the reason). After Steam accepted, it never falls back: it waits, then fails.
        /// </summary>
        private async Task<string?> TryRemoteAsync(DownloadJob job, Action report, string appId, CancellationToken ct)
        {
            string? user = SteamRemoteClient.Account;
            SteamRemoteResult<System.Collections.Generic.List<SteamClientSession>>? sessions = null;
            SteamSessionMatch? match = null;
            SteamRemoteResult<string>? install = null;
            string? atInstall = null;
            if (user != null)
            {
                job.State = DownloadState.Starting;
                job.Message = L10n.Get("AskingSteamToStartTheDownload");
                report();
                sessions = await SteamRemoteClient.SessionsAsync(user, ct);
                if (sessions.Value != null) match = SteamRemoteData.MatchThisPc(sessions.Value, Environment.MachineName);
                if (match?.InstanceId is ulong instance)
                {
                    RemoveOurUntouchedStub(appId);
                    atInstall = ReadManifest(appId).Text;
                    // Set before asking: a cancel that lands while the request is on its way still tells Steam to drop it.
                    _remote = (user, instance);
                    install = await SteamRemoteClient.InstallAsync(user, instance, appId, ct);
                }
            }
            var route = SteamRemoteData.Route(true, user != null, sessions?.Status, match, install?.Status);
            if (route != SteamRemoteFallback.None)
            {
                string detail = route switch
                {
                    SteamRemoteFallback.NoAccount => "no Steam account",
                    SteamRemoteFallback.NoMatchingPc => $"this PC is '{Environment.MachineName}', Steam sees [{string.Join(", ", match?.MachineNames.Select(n => $"'{n}'") ?? Array.Empty<string>())}]",
                    SteamRemoteFallback.InstallFailed or SteamRemoteFallback.NotSignedIn when install != null => install.Detail,
                    _ => sessions?.Detail ?? "",
                };
                _remote = null;
                DebugLogger.Log($"[SteamRemote] {appId}: not using the running Steam ({route}: {detail}); using the manifest and a Steam restart");
                return null;
            }

            DebugLogger.Log($"[SteamRemote] {appId}: Steam accepted the download on this PC");
            job.Message = L10n.Get("WaitingForSteam");
            report();
            var progress = new RemoteProgress(_remote, appId);
            var waited = Stopwatch.StartNew();
            bool saidLonger = false;
            while (true)
            {
                var (path, text) = ReadManifest(appId);
                var app = await progress.PollAsync(ct);
                bool steamHasIt = SteamRemoteData.SteamHasIt(text, atInstall, appId, app);
                switch (SteamRemoteData.AfterInstall(waited.Elapsed, steamHasIt))
                {
                    case SteamRemoteWait.Monitor:
                        if (path != null)
                        {
                            DebugLogger.Log($"[SteamRemote] {appId}: Steam took it on after {waited.Elapsed.TotalSeconds:0} s ({path})");
                            return path;
                        }
                        job.Message = L10n.Get("QueuedInSteam"); // Steam knows it; its manifest follows
                        break;
                    case SteamRemoteWait.WaitLonger when !saidLonger:
                        saidLonger = true;
                        DebugLogger.Log($"[SteamRemote] {appId}: no sign of Steam taking it on after {SteamRemoteData.ManifestWait.TotalSeconds:0} s; waiting longer (no restart)");
                        break;
                    case SteamRemoteWait.Fail:
                        DebugLogger.Log($"[SteamRemote] {appId}: Steam never took it on; giving up");
                        throw new InvalidOperationException(L10n.Get("SteamAcceptedTheDownloadButDidnTStartIt"));
                }
                job.State = DownloadState.Starting;
                report();
                await Task.Delay(1500, ct);
            }
        }

        /// <summary>GetClientAppList for the job's game, at most every 5 s; failures are tolerated (null), and logged once.</summary>
        private sealed class RemoteProgress((string User, ulong Instance)? remote, string appId)
        {
            private DateTime _next = DateTime.MinValue;
            private bool _failedOnce;
            private int _failures;
            public SteamClientApp? Last { get; private set; }

            public async Task<SteamClientApp?> PollAsync(CancellationToken ct)
            {
                if (remote is not { } r || DateTime.UtcNow < _next) return Last;
                _next = DateTime.UtcNow.AddSeconds(5);
                var list = await SteamRemoteClient.AppListAsync(r.User, r.Instance, appId, ct);
                if (list.Value == null)
                {
                    if (!_failedOnce) DebugLogger.Log($"[SteamRemote] progress unavailable: {list.Detail}");
                    _failedOnce = true;
                    // Steam keeps refusing: ask only now and then (the local estimate carries on meanwhile).
                    if (++_failures >= 3) _next = DateTime.UtcNow.AddSeconds(60);
                    return Last = null;
                }
                _failures = 0;
                return Last = list.Value.Apps.FirstOrDefault(a => a.AppId.ToString() == appId);
            }
        }

        /// <summary>The game's manifest in any Steam library (the running Steam picks the library), or nulls.</summary>
        private static (string? Path, string? Text) ReadManifest(string appId)
        {
            foreach (var dir in GameSources.SteamAppsFolders())
            {
                var path = Path.Combine(dir, $"appmanifest_{appId}.acf");
                try { if (File.Exists(path)) return (path, File.ReadAllText(path)); }
                catch (IOException) { return (path, null); }
            }
            return (null, null);
        }

        /// <summary>
        /// A manifest the old method wrote that the running Steam never loaded (Steam wasn't restarted): remove it so Steam
        /// creates its own. Only an exact untouched copy of ours is ever removed.
        /// </summary>
        private static void RemoveOurUntouchedStub(string appId)
        {
            foreach (var dir in GameSources.SteamAppsFolders())
            {
                var path = Path.Combine(dir, $"appmanifest_{appId}.acf");
                try
                {
                    if (!File.Exists(path) || !SteamRemoteData.IsUntouchedStub(File.ReadAllText(path), appId)) continue;
                    File.Delete(path);
                    DebugLogger.Log($"[SteamRemote] {appId}: removed Scarlett's earlier manifest that Steam never loaded ({path})");
                }
                catch (IOException ex) { DebugLogger.Log($"[SteamRemote] {appId}: couldn't check {path}: {ex.Message}"); }
                catch (UnauthorizedAccessException ex) { DebugLogger.Log($"[SteamRemote] {appId}: couldn't check {path}: {ex.Message}"); }
            }
        }

        /// <summary>A manifest anywhere says the game is installed (the fully-installed state bit).</summary>
        private static bool InstalledManifestExists(string appId)
        {
            foreach (var dir in GameSources.SteamAppsFolders())
            {
                try
                {
                    var path = Path.Combine(dir, $"appmanifest_{appId}.acf");
                    if (File.Exists(path) && int.TryParse((SteamRemoteData.ManifestFields(File.ReadAllText(path)).TryGetValue("StateFlags", out var state) ? state : null), out int flags) && (flags & 4) != 0)
                        return true;
                }
                catch (IOException) { return true; } // unsure: treat as installed, so nothing is removed
            }
            return false;
        }

        private static bool SteamRunning()
        {
            var steams = Process.GetProcessesByName("steam");
            foreach (var p in steams) p.Dispose();
            return steams.Length > 0;
        }

        /// <summary>The Steam library with the most free space.</summary>
        private static string PickLibrary()
        {
            var libs = GameSources.SteamAppsFolders();
            if (libs.Count == 0) throw new InvalidOperationException(L10n.Get("NoSteamLibraryFound"));
            return libs.OrderByDescending(d =>
            {
                try { return new DriveInfo(Path.GetPathRoot(d)!).AvailableFreeSpace; } catch { return 0L; }
            }).First();
        }

        /// <summary>The Steam game being played, ignoring a RunningAppID left behind when Steam isn't running.</summary>
        private static int GameInTheWay() => SteamWait.GameInTheWay(RunningAppId(), SteamRunning());

        /// <summary>The name Steam keeps for an app (HKCU\Software\Valve\Steam\Apps\&lt;id&gt;\Name), or null.</summary>
        private static string? SteamAppName(int appId)
        {
            try { return Registry.CurrentUser.OpenSubKey($@"Software\Valve\Steam\Apps\{appId}")?.GetValue("Name") as string is { Length: > 0 } name ? name : null; }
            catch { return null; }
        }

        /// <summary>The Steam game currently running (0 when none).</summary>
        internal static int RunningAppId() =>
            Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")?.GetValue("RunningAppID") is int id ? id : 0;

        internal static string SteamExe(string steam) =>
            Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")?.GetValue("SteamExe") as string is string exe && File.Exists(exe.Replace('/', '\\'))
                ? exe.Replace('/', '\\')
                : Path.Combine(steam, "steam.exe");

        internal static async Task RestartSteamSilentlyAsync(string steam, CancellationToken ct)
        {
            var exe = SteamExe(steam);
            if (Process.GetProcessesByName("steam").Length > 0)
            {
                DebugLogger.Log("[Steam] shutting down Steam to pick up the new download");
                Process.Start(new ProcessStartInfo(exe, "-shutdown") { UseShellExecute = false, CreateNoWindow = true });
                for (int i = 0; i < 60 && Process.GetProcessesByName("steam").Length > 0; i++)
                    await Task.Delay(500, ct);
            }
            StartSteamSilently(steam);
        }

        internal static void StartSteamSilently(string steam)
        {
            DebugLogger.Log("[Steam] starting Steam silently");
            Process.Start(new ProcessStartInfo(SteamExe(steam), "-silent") { UseShellExecute = false, WorkingDirectory = steam });
        }
    }
}
