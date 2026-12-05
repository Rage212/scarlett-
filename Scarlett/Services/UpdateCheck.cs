using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services
{
    /// <summary>
    /// Checks GitHub for a newer Scarlett release and hands a verified installer to Windows.
    /// </summary>
    public static class UpdateCheck
    {
        private const string Repository = ForkRelease.Repository;
        public const string ReleasesPage = "https://github.com/" + Repository + "/releases";

        private static readonly TimeSpan Interval = TimeSpan.FromHours(6);
        private static readonly HttpClient Http = CreateClient();
        private static readonly SemaphoreSlim OneAtATime = new(1, 1);
        private static readonly SemaphoreSlim InstallGate = new(1, 1);
        private static DateTime _lastCheck = DateTime.MinValue;

        public enum State { NotChecked, UpToDate, Available, MissingInstaller, Failed }

        public static State Status { get; private set; } = State.NotChecked;

        private static bool? _checkedExperimental;
        internal static ForkRelease? AvailableRelease => _checkedExperimental == SettingsStore.Data.ExperimentalUpdates ? _available : null;
        private static ForkRelease? _available;

        public static Version Installed
        {
            get
            {
                var v = Windows.ApplicationModel.Package.Current.Id.Version;
                return new Version(v.Major, v.Minor, v.Build);
            }
        }

        public static string StatusText => Status switch
        {
            State.Available => $"{AvailableRelease?.Version} available",
            State.MissingInstaller => "Installer unavailable",
            State.UpToDate => "Up to date",
            State.Failed => "Couldn't check",
            _ => "Not checked yet",
        };

        /// <summary>Returns the current status, asking GitHub first if the last check is old (or force is set).</summary>
        public static async Task<State> CheckAsync(bool force = false)
        {
            if (!force && _checkedExperimental == SettingsStore.Data.ExperimentalUpdates && DateTime.UtcNow - _lastCheck < Interval) return Status;
            await OneAtATime.WaitAsync();
            try
            {
                if (!force && _checkedExperimental == SettingsStore.Data.ExperimentalUpdates && DateTime.UtcNow - _lastCheck < Interval) return Status;
                _lastCheck = DateTime.UtcNow;
                _checkedExperimental = SettingsStore.Data.ExperimentalUpdates;
                _available = null;

                using var response = await Http.GetAsync($"https://api.github.com/repos/{Repository}/releases?per_page=100");
                if (!response.IsSuccessStatusCode)
                {
                    DebugLogger.Log($"[Update] GitHub answered {(int)response.StatusCode}");
                    return Status = State.Failed;
                }

                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                _available = ForkRelease.Select(json.RootElement, Installed, Platform, _checkedExperimental == true, repair: false);
                Status = _available != null ? State.Available : State.UpToDate;
                DebugLogger.Log($"[Update] fork channel={(_checkedExperimental == true ? "experimental" : "stable")}, installed {Installed}: {Status}");
                return Status;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Update] check failed: {ex.Message}");
                return Status = State.Failed;
            }
            finally { OneAtATime.Release(); }
        }

        private static string Platform => RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => "x64",
            Architecture.Arm64 => "arm64",
            _ => "",
        };

        internal static async Task<ForkRelease?> RepairReleaseAsync()
        {
            using var response = await Http.GetAsync($"https://api.github.com/repos/{Repository}/releases?per_page=100");
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return ForkRelease.Select(json.RootElement, Installed, Platform, SettingsStore.Data.ExperimentalUpdates, repair: true);
        }

        internal static async Task InstallAsync(ForkRelease release)
        {
            if (!await InstallGate.WaitAsync(0)) throw new InvalidOperationException("An update is already downloading.");
            string path = Path.Combine(Windows.Storage.ApplicationData.Current.TemporaryFolder.Path,
                $"{Guid.NewGuid():N}-{Path.GetFileName(release.InstallerUrl.LocalPath)}");
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(15));
            try
            {
                using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                    await DownloadAsync(Http, release, file, timeout.Token);

                // Keep the verified file open for reading until Windows starts setup.
                using var installer = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
                await VerifyAsync(release, installer, timeout.Token);
                using var process = Process.Start(new ProcessStartInfo(path, "--update") { UseShellExecute = true })
                    ?? throw new InvalidOperationException("Windows did not start Scarlett Setup.");
            }
            catch
            {
                try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                throw;
            }
            finally { InstallGate.Release(); }
        }

        internal static async Task DownloadAsync(HttpClient client, ForkRelease release, Stream file, CancellationToken token)
        {
            using var response = await client.GetAsync(release.InstallerUrl, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            using var download = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            var buffer = new byte[81920];
            long total = 0;
            int count;
            while ((count = await download.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
            {
                total += count;
                if (total > release.Size) throw new InvalidDataException("Scarlett Setup is larger than expected.");
                await file.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
            }
        }

        internal static async Task VerifyAsync(ForkRelease release, Stream file, CancellationToken token)
        {
            if (file.Length != release.Size || !(await SHA256.HashDataAsync(file, token)).AsSpan().SequenceEqual(release.Sha256))
                throw new InvalidDataException("The Scarlett Setup download could not be verified.");
        }

        private static HttpClient CreateClient()
        {
            var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Scarlett", "1.0"));
            http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            return http;
        }
    }
}
