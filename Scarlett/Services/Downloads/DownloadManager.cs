using Microsoft.UI.Dispatching;
using Scarlett.Models;
using Scarlett.Services.Library;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Downloads
{
    public enum DownloadState { Queued, WaitingForGame, Starting, Downloading, Installing, Paused, Done, Failed, Canceled }

    /// <summary>One game being downloaded and installed by Scarlett.</summary>
    public sealed class DownloadJob
    {
        public required StoreItem Item { get; init; }
        public string Title => Item.Title;
        public GameSource Source => Item.Source;
        public DownloadState State { get; internal set; } = DownloadState.Queued;
        public double Progress { get; internal set; }          // 0..1
        public long BytesDone { get; internal set; }
        public long BytesTotal { get; internal set; }
        public double BytesPerSecond { get; internal set; }
        /// <summary>
        /// For download mode's power log: what the counter the speed is measured by counts ("steam download bytes",
        /// "steam disk writes"…). It is <see cref="DownloadedBytes"/> when set, else <see cref="BytesDone"/>. Null: no
        /// counter yet, the job's own rate is used.
        /// </summary>
        internal string? BytesKind { get; set; }
        /// <summary>Network bytes, where the store reports them apart from <see cref="BytesDone"/> (Legendary's "Downloaded").</summary>
        internal long? DownloadedBytes { get; set; }
        /// <summary>Bytes decompressed and written to disk, where the store reports them apart (Legendary's "Written", Steam's staged bytes).</summary>
        internal long? WrittenBytes { get; set; }
        /// <summary>Legendary's own speeds in bytes/s: raw download, decompressed, disk write.</summary>
        internal (double Raw, double Decompressed, double DiskWrite)? StoreRates { get; set; }
        public string? Message { get; internal set; }
        /// <summary>Why it failed (only meaningful when Failed): lets the UI say "not enough disk space" without reading Message.</summary>
        public DownloadFailure Failure { get; internal set; }
        /// <summary>While waiting for a game: its name (null when unknown), and whether Quick Resume has it suspended.</summary>
        internal string? WaitingFor { get; set; }
        internal bool WaitingForSuspended { get; set; }
        internal bool Started { get; set; }

        /// <summary>Time left at the current speed, or null when unknown.</summary>
        public TimeSpan? Remaining => BytesPerSecond > 1024 && BytesTotal > BytesDone
            ? TimeSpan.FromSeconds((BytesTotal - BytesDone) / BytesPerSecond) : null;

        public static string Eta(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes} min left"
            : t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes} min left" : "less than a minute left";
        internal CancellationTokenSource Cancel { get; } = new();
        internal IInstaller Installer { get; init; } = null!;

        public bool CanPause => Installer.CanPause;

        public bool Active => State is DownloadState.Queued or DownloadState.WaitingForGame or DownloadState.Starting
                              or DownloadState.Downloading or DownloadState.Installing or DownloadState.Paused;

        /// <summary>"Downloading · 45% · 12.3 MB/s", "Waiting for your game to close"…</summary>
        public string Status => State switch
        {
            DownloadState.Queued => L10n.Get("Queued"),
            DownloadState.WaitingForGame => SteamWait.Status(WaitingFor, WaitingForSuspended),
            DownloadState.Starting => Message ?? L10n.Get("StartingEllipsis"),
            DownloadState.Downloading => $"{Progress:P0}" + (BytesPerSecond > 0 ? L10n.Format("PerSecond", Size(BytesPerSecond)) : "") + (BytesTotal > 0 ? L10n.Format("OfTotals", Size(BytesDone), Size(BytesTotal)) : ""),
            DownloadState.Installing => L10n.Get("InstallingEllipsis"),
            DownloadState.Paused => L10n.Format("PausedProgress", $"{Progress:P0}"),
            DownloadState.Done => L10n.Get("Installed"),
            DownloadState.Failed => L10n.Get("Failed") + (Message != null ? ": " + Message : ""),
            DownloadState.Canceled => L10n.Get("Canceled"),
            _ => State.ToString(),
        };

        public string Badge => State switch
        {
            DownloadState.Downloading or DownloadState.Paused => $"{Progress:P0}",
            DownloadState.WaitingForGame => "Waiting",
            DownloadState.Done => L10n.Get("Installed"),
            DownloadState.Failed => "Failed",
            _ => State == DownloadState.Installing ? "Installing" : "Queued",
        };

        public static string Size(double bytes) => DownloadFailures.Size(bytes);
    }

    /// <summary>A store-specific way to install a game.</summary>
    internal interface IInstaller
    {
        Task RunAsync(DownloadJob job, Action report, CancellationToken ct);
        bool CanPause { get; }
        void Pause(DownloadJob job);
        void Resume(DownloadJob job);
        void Cancel(DownloadJob job);
    }

    /// <summary>
    /// Queue of downloads: one runs at a time, the rest wait in order (like the Xbox queue). A Steam download
    /// that's waiting for your game to close doesn't hold up the queue. Installs happen in-app through each store's machinery (Windows Store API,
    /// Steam in the background, Legendary for Epic); you're notified when each one finishes.
    /// </summary>
    public static class DownloadManager
    {
        private static readonly List<DownloadJob> _jobs = new();
        private static DispatcherQueue? _ui;

        public static IReadOnlyList<DownloadJob> Jobs => _jobs;
        public static IEnumerable<DownloadJob> ActiveJobs => _jobs.Where(j => j.Active);

        /// <summary>Raised on the UI thread whenever a job changes.</summary>
        public static event Action? Changed;

        /// <summary>Raised on the UI thread when a download finishes (installed or failed).</summary>
        public static event Action<DownloadJob>? Finished;

        public static void Init(DispatcherQueue ui)
        {
            _ui = ui;
        }

        public static DownloadJob? Find(StoreItem item) =>
            _jobs.LastOrDefault(j => j.Source == item.Source && j.Item.Id == item.Id);

        public static DownloadJob Start(StoreItem item)
        {
            if (Find(item) is DownloadJob existing && existing.Active) return existing;
            IInstaller installer = item.Source switch
            {
                GameSource.Steam => new SteamInstaller(),
                GameSource.Epic => new EpicInstaller(),
                _ => new XboxInstaller(),
            };
            var job = new DownloadJob { Item = item, Installer = installer };
            _jobs.Add(job);
            DebugLogger.Log($"[Downloads] queued {item.Source} {item.Id} ({item.Title})");
            Pump();
            Raise();
            return job;
        }

        private static bool _held;

        /// <summary>
        /// Keep queued downloads from starting (Enhanced sleep pauses the queue before the device sleeps, so pausing the
        /// current download doesn't start the next). Releasing it starts the queue moving again.
        /// </summary>
        internal static void HoldQueue(bool held)
        {
            _held = held;
            if (!held) Raise();
        }

        /// <summary>Start the next queued job if nothing is downloading.</summary>
        private static void Pump()
        {
            if (_held) return;
            bool busy = _jobs.Any(j => j.Started && j.State is DownloadState.Starting or DownloadState.Downloading or DownloadState.Installing);
            if (busy) return;
            var next = _jobs.FirstOrDefault(j => !j.Started && j.State == DownloadState.Queued);
            if (next == null) return;
            next.Started = true;
            DebugLogger.Log($"[Downloads] start {next.Source} {next.Item.Id} ({next.Title})");
            _ = RunAsync(next);
        }

        /// <summary>Move a queued download to the front of the queue.</summary>
        public static void MoveToFront(DownloadJob job)
        {
            if (job.Started || !_jobs.Remove(job)) return;
            int firstQueued = _jobs.FindIndex(j => !j.Started);
            _jobs.Insert(firstQueued < 0 ? _jobs.Count : firstQueued, job);
            Raise();
        }

        /// <summary>Start a queued download right away: it jumps the queue, and the current download is paused if it can be.</summary>
        public static void StartNow(DownloadJob job)
        {
            if (job.Started) return;
            MoveToFront(job);
            foreach (var running in _jobs.Where(j => j.Started && j.State is DownloadState.Downloading or DownloadState.Starting).ToList())
                if (running.CanPause) Pause(running);
            Pump();
            Raise();
        }

        /// <summary>Try a failed download again.</summary>
        public static void Retry(DownloadJob job)
        {
            if (job.State != DownloadState.Failed) return;
            _jobs.Remove(job);
            Start(job.Item);
        }

        public static void Remove(DownloadJob job)
        {
            if (job.Active) return;
            _jobs.Remove(job);
            Raise();
        }

        private static async Task RunAsync(DownloadJob job)
        {
            try
            {
                await job.Installer.RunAsync(job, Raise, job.Cancel.Token);
                if (job.State != DownloadState.Canceled && job.State != DownloadState.Failed)
                {
                    job.State = DownloadState.Done;
                    job.Progress = 1;
                }
            }
            catch (OperationCanceledException)
            {
                job.State = DownloadState.Canceled;
            }
            catch (Exception ex)
            {
                job.State = DownloadState.Failed;
                job.Failure = DownloadFailures.Classify(ex);
                job.Message = DownloadFailures.MessageFor(ex);
                DebugLogger.Log($"[Downloads] {job.Title} failed ({job.Failure}): {ex}");
            }
            DebugLogger.Log($"[Downloads] {job.Title}: {job.State}");
            if (job.State is DownloadState.Done or DownloadState.Canceled) _jobs.Remove(job); // finished downloads leave the queue
            Pump();
            Raise();
            if (job.State is DownloadState.Done or DownloadState.Failed)
                _ui?.TryEnqueue(() =>
                {
                    try { Finished?.Invoke(job); }
                    catch (Exception ex) { DebugLogger.Log($"[CRASH] download finished: {ex}"); }
                });
            if (job.State == DownloadState.Done)
            {
                Notify(L10n.Format("0IsReadyToPlay", job.Title), L10n.Get("InstalledAndAddedToYourLibrary"));
                _ = LibraryService.ForceRefreshAsync();
            }
            else if (job.State == DownloadState.Failed)
                Notify(L10n.Format("0CouldnTBeInstalled", job.Title), job.Message ?? L10n.Get("SomethingWentWrong"));
        }

        public static void Pause(DownloadJob job)
        {
            if (!job.Installer.CanPause || job.State is not (DownloadState.Downloading or DownloadState.Starting)) return;
            job.Installer.Pause(job);
            job.State = DownloadState.Paused;
            Raise();
        }

        public static void Resume(DownloadJob job)
        {
            if (job.State != DownloadState.Paused) return;
            job.Installer.Resume(job);
            job.State = DownloadState.Downloading;
            Raise();
        }

        public static void Cancel(DownloadJob job)
        {
            if (!job.Active) return;
            if (!job.Started) { _jobs.Remove(job); Raise(); return; }
            job.Installer.Cancel(job);
            job.Cancel.Cancel();
            job.State = DownloadState.Canceled;
            Raise();
        }

        public static void ClearFinished()
        {
            _jobs.RemoveAll(j => !j.Active);
            Raise();
        }

        private static void Raise() => _ui?.TryEnqueue(() =>
        {
            // An error in a dispatcher callback ends the app with nothing in the log: log it and stay up.
            try
            {
                Pump(); // a job that started waiting for a game frees the queue
                Changed?.Invoke();
            }
            catch (Exception ex) { DebugLogger.Log($"[CRASH] download update: {ex}"); }
        });

        /// <summary>A small Windows notification, so you see it even while playing.</summary>
        private static void Notify(string title, string body)
        {
            try
            {
                var xml = new Windows.Data.Xml.Dom.XmlDocument();
                xml.LoadXml("<toast><visual><binding template=\"ToastGeneric\"><text></text><text></text></binding></visual></toast>");
                var texts = xml.GetElementsByTagName("text");
                texts[0].InnerText = title;
                texts[1].InnerText = body;
                Windows.UI.Notifications.ToastNotificationManager.CreateToastNotifier().Show(new Windows.UI.Notifications.ToastNotification(xml));
            }
            catch (Exception ex) { DebugLogger.Log($"[Downloads] notify failed: {ex.Message}"); }
        }
    }
}
