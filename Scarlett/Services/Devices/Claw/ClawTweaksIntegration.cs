using Scarlett.Services.FrameLimiter;
using Scarlett.Services.Power;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.Management.Deployment;

namespace Scarlett.Services.Devices
{
    // Independent upstream app: do not load its privileged helper, copy its code, change its drivers,
    // or write its private IPC/config. It is the only device writer while it is installed.
    internal static class ClawTweaksIntegration
    {
        private const string PackageName = "MSIClaw.ClawTweaks";
        private const string Publisher = "CN=632C25E4-B6CB-4B80-A9DB-AAB4012EE37A";
        private static volatile bool _installed, _running;
        private static int _busy, _looked;
        internal static bool Installed => _installed;
        internal static bool Running => _running;
        internal static bool Busy => Volatile.Read(ref _busy) != 0;
        internal static bool BlocksNative
        {
            get
            {
                if (!ClawExModel.Current) return false;
                if (Volatile.Read(ref _looked) == 0) Refresh();
                return Installed || Running || Busy;
            }
        }

        private static Package? FindPackage() => new PackageManager()
            .FindPackagesForUser(string.Empty).FirstOrDefault(p =>
                string.Equals(p.Id.Name, PackageName, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(p.Id.Publisher, Publisher, StringComparison.OrdinalIgnoreCase));

        // Public upstream installer runs its hardware backend as XboxGamingBarHelper, not ClawTweaks.exe.
        // Check even when the package has been removed or the front-end window is closed.
        internal static void Refresh()
        {
            if (!ClawExModel.Current) return;
            try { _installed = FindPackage() != null; }
            catch (Exception ex) { DebugLogger.Log("[Claw Tweaks] package query failed: " + ex.Message); }
            try
            {
                var helpers = Process.GetProcessesByName("XboxGamingBarHelper");
                try { _running = helpers.Length > 0; }
                finally { foreach (var p in helpers) p.Dispose(); }
            }
            catch { _running = true; } // failure to check is not permission to write hardware
            Volatile.Write(ref _looked, 1);
        }

        internal static bool NativeBlockedNow()
        {
            Refresh();
            return BlocksNative;
        }

        internal static async Task<string?> InstallOrOpenAsync()
        {
            if (!ClawExModel.Current) return "Claw Tweaks integration is only offered on the MSI Claw 8 EX.";
            if (Interlocked.Exchange(ref _busy, 1) != 0) return "Claw Tweaks setup is already in progress.";
            string? folder = null;
            try
            {
                await Task.Run(Refresh);
                // Release Scarlett's session before the official installer can start another privileged writer.
                if (PowerService.ScarlettControl)
                {
                    string target = Running ? ControlSoftware.ClawTweaks : ControlSoftware.MsiCenterM;
                    if (!await PowerService.SwitchControlAsync(target))
                        return "Couldn't release Scarlett hardware control. Close other handheld utilities and try again.";
                }
                if (ClawExBridge.Ready && !await Task.Run(ClawExBridge.Stop))
                    return "Couldn't stop Scarlett's hardware helper.";
                if (PowerService.ScarlettControl || ClawExBridge.Ready)
                    return "Scarlett still owns the hardware. Setup was stopped.";
                // Don't stack a second in-game limiter on Intel/RTSS.
                GameLimiter.SetOn(false);

                var existing = await Task.Run(FindPackage);
                if (existing != null)
                {
                    var apps = await existing.GetAppListEntriesAsync();
                    var app = apps.FirstOrDefault();
                    return app != null && await app.LaunchAsync() ? null : "Claw Tweaks did not open. Open it from Windows Start.";
                }

                if (ClawExBridge.ThirdPartyRunning)
                    return "Close other handheld utilities before installing Claw Tweaks.";
                // User explicitly chose this installer. Keep all of upstream's own setup, driver and UAC prompts.
                folder = Path.Combine(Path.GetTempPath(), "Scarlett-ClawTweaks-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(folder);
                string path = Path.Combine(folder, ClawTweaksRelease.FileName);
                using var ct = new CancellationTokenSource(TimeSpan.FromMinutes(10));
                using var http = new HttpClient();
                http.DefaultRequestHeaders.UserAgent.ParseAdd("Scarlett-ClawEX/0.3.0.3");
                using var response = await http.GetAsync(ClawTweaksRelease.Url, HttpCompletionOption.ResponseHeadersRead, ct.Token);
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentLength is long n && n != ClawTweaksRelease.Length)
                    return "Claw Tweaks download size did not match the verified release.";
                using (var source = await response.Content.ReadAsStreamAsync(ct.Token))
                using (var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    var bytes = new byte[81920];
                    long total = 0;
                    int count;
                    while ((count = await source.ReadAsync(bytes.AsMemory(), ct.Token)) != 0)
                    {
                        total += count;
                        if (total > ClawTweaksRelease.Length) return "Claw Tweaks download exceeded the verified size.";
                        await target.WriteAsync(bytes.AsMemory(0, count), ct.Token);
                    }
                    if (total != ClawTweaksRelease.Length) return "Claw Tweaks download was incomplete.";
                }
                // Keep the verified executable open without write/delete sharing until Windows has launched it.
                Process? setup;
                using (var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    string digest = Convert.ToHexString(await SHA256.HashDataAsync(file, ct.Token));
                    if (!ClawTweaksRelease.Matches(digest, file.Length))
                        return "Claw Tweaks installer integrity check failed. Nothing was run.";
                    if (PowerService.ScarlettControl || ClawExBridge.Ready || ClawExBridge.ThirdPartyRunning)
                        return "Another device controller started during download. Setup was stopped.";
                    setup = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                }
                if (setup == null) return "Windows did not start the Claw Tweaks installer.";
                using (setup) await setup.WaitForExitAsync();
                await Task.Run(Refresh);
                return Installed ? null : "Complete the official Claw Tweaks setup, then open it from this page.";
            }
            catch (Exception ex)
            {
                DebugLogger.Log("[Claw Tweaks] setup/open: " + ex.Message);
                return "Claw Tweaks couldn't be installed or opened. See the Scarlett log.";
            }
            finally
            {
                await Task.Run(Refresh);
                await ControlApps.RefreshAsync();
                if (folder != null)
                {
                    // Only delete our fixed download; an unexpected file in the random folder is left alone.
                    try { File.Delete(Path.Combine(folder, ClawTweaksRelease.FileName)); } catch { }
                    try { Directory.Delete(folder, recursive: false); } catch { }
                }
                Volatile.Write(ref _busy, 0);
            }
        }
    }
}
