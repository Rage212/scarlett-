using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Scarlett.Services
{
    /// <summary>
    /// Frame rate of the game in front, from Intel PresentMon (bundled in Tools\PresentMon, MIT licence).
    /// PresentMon reads the Windows graphics event trace, which needs admin rights or membership of the
    /// "Performance Log Users" group (set up once). The overlay and Auto TDP share one capture.
    /// </summary>
    public static class FpsService
    {
        private static readonly object Gate = new();
        private static Process? _proc;
        private static DateTime _retryAt;
        private static bool _overlayWanted, _adaptivePowerWanted;
        private static readonly Dictionary<int, (string Name, Queue<(DateTime At, double Ms)> Frames)> _byPid = new();

        /// <summary>Why there is no frame rate (null when it works or hasn't been tried).</summary>
        public static string? Problem { get; private set; }

        // Presenters that are never "the game".
        private static readonly string[] Ignore =
        {
            "dwm.exe", "Scarlett.exe", "GameBar.exe", "ScarlettWidget.exe", "explorer.exe", "ShellExperienceHost.exe", "StartMenuExperienceHost.exe",
            "msedgewebview2.exe", "msedge.exe", "TextInputHost.exe", "SearchHost.exe", "steamwebhelper.exe", "EpicWebHelper.exe", "XboxPcApp.exe", "GameBarFTServer.exe",
        };

        private const string PerfLogUsers = "S-1-5-32-559";

        /// <summary>This sign-in can read frame times: admin, or in "Performance Log Users".</summary>
        public static bool Ready { get; } = CheckReady();

        private static bool CheckReady()
        {
            try
            {
                var id = System.Security.Principal.WindowsIdentity.GetCurrent();
                var p = new System.Security.Principal.WindowsPrincipal(id);
                return p.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator)
                    || id.Groups?.Any(g => g.Value == PerfLogUsers) == true;
            }
            catch { return false; }
        }

        /// <summary>ok / setup (needs the one-time admin step) / signin (done; takes effect after signing in again).</summary>
        public static string Status => Ready ? "ok" : SettingsStore.Data.FpsSetupDone ? "signin" : "setup";

        /// <summary>One-time setup: add this account to "Performance Log Users" (Windows asks for admin).</summary>
        public static async Task<bool> SetupAsync()
        {
            var script = $"Add-LocalGroupMember -SID {PerfLogUsers} -Member '{Environment.UserDomainName}\\{Environment.UserName}' -ErrorAction SilentlyContinue; exit 0";
            DebugLogger.Log("[FPS] asking for admin to set up the frame counter");
            try
            {
                using var p = Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -WindowStyle Hidden -Command \"{script}\"")
                {
                    UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
                });
                if (p == null) return false;
                await p.WaitForExitAsync();
                if (p.ExitCode != 0) return false;
                SettingsStore.Data.FpsSetupDone = true;
                SettingsStore.Save();
                DebugLogger.Log("[FPS] set up; takes effect after signing in again");
                return true;
            }
            catch (System.ComponentModel.Win32Exception)
            {
                DebugLogger.Log("[FPS] admin prompt declined");
                return false;
            }
        }

        public static void Ensure(bool wanted) => SetConsumer(wanted, adaptivePower: false);

        internal static void EnsureForAdaptivePower(bool wanted) => SetConsumer(wanted, adaptivePower: true);

        private static void SetConsumer(bool wanted, bool adaptivePower)
        {
            lock (Gate)
            {
                if (adaptivePower) _adaptivePowerWanted = wanted;
                else _overlayWanted = wanted;
                if ((!_overlayWanted && !_adaptivePowerWanted) || !Ready) { Stop(); return; }
                if (_proc is { HasExited: false } || DateTime.UtcNow < _retryAt) return;
                Start();
            }
        }

        internal static (double MeanMs, double SlowMs)? RecentAppFrames(int pid)
        {
            lock (_byPid)
            {
                if (!_byPid.TryGetValue(pid, out var presenter)) return null;
                var cutoff = DateTime.UtcNow.AddSeconds(-2);
                var frames = presenter.Frames.Where(frame => frame.At > cutoff && double.IsFinite(frame.Ms))
                    .Select(frame => frame.Ms).ToArray();
                if (frames.Length < 12) return null;
                Array.Sort(frames);
                return (frames.Average(), frames[(int)((frames.Length - 1) * 0.9)]);
            }
        }

        private static void Start()
        {
            var exe = Path.Combine(AppContext.BaseDirectory, "Tools", "PresentMon", "PresentMon.exe");
            if (!File.Exists(exe)) { Problem = "PresentMon is missing"; _retryAt = DateTime.MaxValue; return; }
            var args = "--output_stdout --no_console_stats --session_name ScarlettFps --stop_existing_session --no_track_input --no_track_gpu"
                     + string.Concat(Ignore.Select(n => " --exclude " + n));
            try
            {
                var p = new Process
                {
                    StartInfo = new ProcessStartInfo(exe, args)
                    {
                        UseShellExecute = false, CreateNoWindow = true,
                        RedirectStandardOutput = true, RedirectStandardError = true,
                    },
                    EnableRaisingEvents = true,
                };
                p.Start();
                _proc = p;
                Problem = null;
                _ = Task.WhenAll(Task.Run(() => ReadOutput(p)), Task.Run(() => ReadErrors(p)))
                    .ContinueWith(_ => p.Dispose(), TaskScheduler.Default);
                DebugLogger.Log("[FPS] PresentMon started");
            }
            catch (Exception ex)
            {
                Problem = ex.Message;
                _retryAt = DateTime.UtcNow.AddMinutes(1);
                DebugLogger.Log("[FPS] couldn't start PresentMon: " + ex.Message);
            }
        }

        private static void Stop()
        {
            try { if (_proc is { HasExited: false }) _proc.Kill(); } catch { }
            _proc = null;
            lock (_byPid) _byPid.Clear();
        }

        private static void ReadOutput(Process p)
        {
            try
            {
                var header = p.StandardOutput.ReadLine();
                if (header == null) return;
                var cols = header.Split(',');
                int iApp = Array.IndexOf(cols, "Application"), iPid = Array.IndexOf(cols, "ProcessID"), iMs = Array.IndexOf(cols, "MsBetweenPresents");
                if (iApp < 0 || iPid < 0 || iMs < 0) { DebugLogger.Log("[FPS] unexpected columns: " + header); return; }
                string? line;
                while ((line = p.StandardOutput.ReadLine()) != null)
                {
                    var f = line.Split(',');
                    if (f.Length <= Math.Max(iMs, Math.Max(iApp, iPid))) continue;
                    if (!int.TryParse(f[iPid], out var pid) ||
                        !double.TryParse(f[iMs], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var ms) || !double.IsFinite(ms) || ms <= 0) continue;
                    var now = DateTime.UtcNow;
                    lock (_byPid)
                    {
                        if (!_byPid.TryGetValue(pid, out var e)) _byPid[pid] = e = (f[iApp], new Queue<(DateTime, double)>());
                        e.Frames.Enqueue((now, ms));
                        while (e.Frames.Count > 2000 || (e.Frames.Count > 0 && now - e.Frames.Peek().At > TimeSpan.FromSeconds(20))) e.Frames.Dequeue();
                    }
                }
            }
            catch (Exception ex) { DebugLogger.Log("[FPS] read failed: " + ex.Message); }
            finally
            {
                lock (Gate) { if (_proc == p) { _proc = null; _retryAt = DateTime.UtcNow.AddSeconds(30); } }
            }
        }

        private static void ReadErrors(Process p)
        {
            try
            {
                string? line;
                while ((line = p.StandardError.ReadLine()) != null)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    DebugLogger.Log("[FPS] " + line.Trim());
                    if (line.Contains("access", StringComparison.OrdinalIgnoreCase) || line.Contains("privilege", StringComparison.OrdinalIgnoreCase) || line.Contains("admin", StringComparison.OrdinalIgnoreCase))
                    {
                        Problem = "needs setup";
                        lock (Gate) _retryAt = DateTime.UtcNow.AddMinutes(2);
                    }
                }
            }
            catch { }
        }

        /// <summary>FPS and 1% low of the busiest presenting process (the game), or null if nothing is presenting.</summary>
        public static (int Fps, int Low, double FrameMs, string App, double[]? History)? Current(bool includeHistory = false)
        {
            lock (_byPid)
            {
                var now = DateTime.UtcNow;
                var best = _byPid.Values
                    .Select(e => (e.Name, Recent: e.Frames.Where(x => now - x.At < TimeSpan.FromSeconds(2)).ToList(), All: e.Frames))
                    .Where(e => e.Recent.Count >= 5)
                    .OrderByDescending(e => e.Recent.Count)
                    .FirstOrDefault();
                if (best.Recent == null) return null;
                var last = best.All.Skip(Math.Max(0, best.All.Count - 60)).Select(x => x.Ms).ToList();
                double avg = last.Average();
                var sorted = best.All.Select(x => x.Ms).OrderByDescending(x => x).ToList();
                double worst = sorted[Math.Min(sorted.Count - 1, Math.Max(0, sorted.Count / 100))];
                var history = includeHistory ? best.Recent.TakeLast(120).Select(frame => frame.Ms).ToArray() : null;
                return ((int)Math.Round(1000 / avg), (int)Math.Round(1000 / worst), avg, best.Name, history);
            }
        }
    }
}
