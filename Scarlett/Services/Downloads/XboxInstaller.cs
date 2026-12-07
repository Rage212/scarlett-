using Scarlett.Services.Library;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel.Store.Preview.InstallControl;

namespace Scarlett.Services.Downloads
{
    /// <summary>
    /// Xbox / Game Pass / Microsoft Store games, installed through Windows' own Store install API
    /// (the same service the Xbox app uses), with progress reported back to Scarlett.
    /// A bundle (e.g. "Minecraft: Java &amp; Bedrock Edition") has no package of its own: its games are installed one by one.
    /// </summary>
    internal sealed class XboxInstaller : IInstaller
    {
        private AppInstallItem? _item;
        public bool CanPause => true;

        /// <summary>How long an install may wait in Windows' queue while another item there has failed.</summary>
        private static readonly TimeSpan StuckAfter = TimeSpan.FromSeconds(45);

        public async Task RunAsync(DownloadJob job, Action report, CancellationToken ct)
        {
            job.State = DownloadState.Starting;
            job.Message = L10n.Get("ContactingTheMicrosoftStore");
            report();

            List<(string Id, string Title)>? parts = null;
            try { parts = await StoreCatalog.BundleContentsAsync(job.Item.Id); }
            catch (Exception ex) { DebugLogger.Log($"[Xbox] bundle lookup for {job.Item.Id} failed: {ex.Message}"); }

            if (parts == null)
            {
                await InstallAsync(job.Item.Id, null, 0, 1, job, report, ct);
                return;
            }

            DebugLogger.Log($"[Xbox] {job.Item.Id} is a bundle: {string.Join(", ", parts.Select(p => $"{p.Id} {p.Title}"))}");
            if (parts.Count == 0) throw new InvalidOperationException(L10n.Get("ThisBundleHasNothingWindowsCanInstall"));
            int installed = 0;
            var refused = new List<string>();
            for (int i = 0; i < parts.Count; i++)
            {
                var (id, title) = parts[i];
                if (await InstallAsync(id, $"{title} ({i + 1} of {parts.Count})", i, parts.Count, job, report, ct, skipIfRefused: true)) installed++;
                else refused.Add(title);
            }
            if (installed == 0) throw new InvalidOperationException(L10n.Get("StoreWonTInstallThisBundlesGames"));
            if (refused.Count > 0) DebugLogger.Log($"[Xbox] bundle {job.Item.Id}: not installed (not allowed): {string.Join(", ", refused)}");
        }

        /// <summary>Installs one product. Returns false if Windows won't allow it and <paramref name="skipIfRefused"/> is set.</summary>
        private async Task<bool> InstallAsync(string productId, string? label, int index, int count, DownloadJob job, Action report,
            CancellationToken ct, bool skipIfRefused = false)
        {
            var manager = new AppInstallManager();
            bool allowed;
            try { allowed = await manager.GetIsAppAllowedToInstallAsync(productId); }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Xbox] {productId} install check failed: 0x{ex.HResult:X8} {ex.Message}");
                allowed = false;
            }
            if (!allowed)
            {
                if (skipIfRefused) return false;
                throw new InvalidOperationException(L10n.Get("StoreWonTInstallThisGame"));
            }

            var options = new AppInstallOptions { CompletedInstallToastNotificationMode = AppInstallationToastNotificationMode.NoToast };
            var items = await manager.StartProductInstallAsync(productId, "", "Scarlett", "", options);
            _item = items.FirstOrDefault() ?? throw new InvalidOperationException(L10n.Get("TheStoreDidnTStartTheInstall"));
            DebugLogger.Log($"[Xbox] install started: {_item.ProductId} {_item.PackageFamilyName} ({items.Count} items)");

            var lastBytes = 0UL;
            var lastTime = DateTime.UtcNow;
            var waitingSince = DateTime.UtcNow;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var s = _item.GetCurrentStatus();
                job.BytesDone = (long)s.BytesDownloaded;
                job.BytesTotal = (long)s.DownloadSizeInBytes;
                job.BytesKind = "xbox download bytes";
                job.Progress = (index + s.PercentComplete / 100.0) / count;
                var now = DateTime.UtcNow;
                if ((now - lastTime).TotalSeconds >= 1)
                {
                    job.BytesPerSecond = (s.BytesDownloaded - lastBytes) / (now - lastTime).TotalSeconds;
                    lastBytes = s.BytesDownloaded;
                    lastTime = now;
                }
                if (s.InstallState != AppInstallState.Pending) waitingSince = now;
                switch (s.InstallState)
                {
                    case AppInstallState.Completed:
                        DebugLogger.Log($"[Xbox] installed {productId}");
                        return true;
                    case AppInstallState.Canceled:
                        throw new OperationCanceledException();
                    case AppInstallState.Error:
                        int? error = s.ErrorCode?.HResult;
                        if (!DownloadFailures.IsDiskFull(error)) throw new InvalidOperationException(StoreError(error));
                        // The Store passes Windows' own "disk full" through; the drive it installs to isn't known here,
                        // so only the size it reported is given.
                        DebugLogger.Log($"[Xbox] {productId}: not enough disk space (0x{error:X8}, download {s.DownloadSizeInBytes} bytes)");
                        throw new InstallFailedException(DownloadFailure.DiskSpace,
                            DownloadFailures.DiskSpace(s.DownloadSizeInBytes > 0 ? (double)s.DownloadSizeInBytes : null, null));
                    case AppInstallState.Paused or AppInstallState.PausedLowBattery or AppInstallState.PausedWiFiRequired or AppInstallState.PausedWiFiRecommended:
                        job.State = DownloadState.Paused;
                        break;
                    case AppInstallState.Installing or AppInstallState.RestoringData:
                        job.State = DownloadState.Installing;
                        break;
                    case AppInstallState.Downloading:
                        job.State = DownloadState.Downloading;
                        break;
                    default:
                        job.State = DownloadState.Starting;
                        job.Message = s.InstallState == AppInstallState.AcquiringLicense ? L10n.Get("GettingTheLicense")
                            : label != null ? L10n.Format("Starting0", label) : L10n.Get("StartingEllipsis");
                        // Waiting in the queue while something else there failed (usually a Windows component the game
                        // needs, which the Store installs first): say so instead of showing "Starting…" forever.
                        if (s.InstallState == AppInstallState.Pending && now - waitingSince > StuckAfter && BlockingError(manager, _item) is { } blocked)
                        {
                            _item.Cancel();
                            throw blocked;
                        }
                        break;
                }
                report();
                await Task.Delay(1000, ct);
            }
        }

        /// <summary>A failed item in Windows' install queue that's holding this install back, described for people.</summary>
        private static InstallFailedException? BlockingError(AppInstallManager manager, AppInstallItem mine)
        {
            try
            {
                foreach (var other in manager.AppInstallItems)
                {
                    if (other.ProductId == mine.ProductId) continue;
                    var st = other.GetCurrentStatus();
                    if (st.InstallState != AppInstallState.Error) continue;
                    var name = other.PackageFamilyName.Split('_')[0];
                    DebugLogger.Log($"[Xbox] {mine.ProductId} is waiting behind {other.ProductId} {other.PackageFamilyName}, which failed: 0x{st.ErrorCode?.HResult:X8}");
                    return DownloadFailures.IsDiskFull(st.ErrorCode?.HResult)
                        ? new InstallFailedException(DownloadFailure.DiskSpace, L10n.Format("DiskSpaceForAWindowsComponent", name))
                        : new InstallFailedException(DownloadFailure.Other, L10n.Format("AWindowsComponentItNeeds0CouldnTDownload", name, StoreError(st.ErrorCode?.HResult)));
                }
            }
            catch (Exception ex) { DebugLogger.Log($"[Xbox] queue check failed: {ex.Message}"); }
            return null;
        }

        internal static string StoreError(int? hresult) => hresult switch
        {
            unchecked((int)0x80244022) or unchecked((int)0x80244019) or unchecked((int)0x8024401F)
                => L10n.Format("MicrosoftDownloadServiceNotAnswering", hresult?.ToString("X8")),
            unchecked((int)0x80072EE7) or unchecked((int)0x80072EFD) or unchecked((int)0x80072EE2)
                => L10n.Format("CouldnTReachTheMicrosoftStore", hresult?.ToString("X8")),
            _ when DownloadFailures.IsDiskFull(hresult) => L10n.Get("NotEnoughDiskSpace"),
            null => L10n.Get("StoreErrorPlain"),
            _ => L10n.Format("StoreError0x0", hresult?.ToString("X8")),
        };

        public void Pause(DownloadJob job) => _item?.Pause();
        public void Resume(DownloadJob job) => _item?.Restart();
        public void Cancel(DownloadJob job) => _item?.Cancel();
    }
}
