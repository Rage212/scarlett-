using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services.Downloads;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using State = Scarlett.Services.Sleep.SleepFlowState;

namespace Scarlett.Services.Sleep
{
    // Development only: look at the sleep screens without the hardware.
    internal static partial class SleepCoordinator
    {
        private static bool _previewing;
        private static Microsoft.UI.Dispatching.DispatcherQueueTimer? _previewTimer, _previewWatch;

        /// <summary>
        /// A file named dev-sleep-screen in LocalState holding "sleep" or "download" shows that screen over Scarlett
        /// about 3 s after startup, with made-up progress if the queue is empty. Nothing is frozen, slept, dimmed or
        /// changed (no brightness, no panel switch: it never enters power saving). Single-use, like dev-skip-fse. With dev-demo-home (see DevPreview.FrozenHome) the file is also
        /// picked up while Scarlett runs, within a second of it appearing, for recording demos.
        /// </summary>
        private static void StartDevPreviewIfAsked()
        {
            if (TakeDevPreviewFlag() is { } mode)
            {
                DebugLogger.Log($"[Sleep] dev preview of the {mode} screen in 3 s");
                _previewTimer = _ui!.CreateTimer();
                _previewTimer.Interval = TimeSpan.FromSeconds(3);
                _previewTimer.IsRepeating = false;
                _previewTimer.Tick += (_, _) => _ = PreviewAsync(mode == "download");
                _previewTimer.Start();
            }
            if (!DevPreview.FrozenHome) return;
            // Kept in a field: a timer nothing references can be collected and stop ticking.
            var watch = _previewWatch = _ui!.CreateTimer();
            watch.Interval = TimeSpan.FromSeconds(1);
            watch.IsRepeating = true;
            watch.Tick += (_, _) =>
            {
                if (_previewing || _previewTimer?.IsRunning == true) return;
                if (TakeDevPreviewFlag() is { } asked) _ = PreviewAsync(asked == "download");
            };
            watch.Start();
        }

        /// <summary>Reads and deletes dev-sleep-screen: "sleep", "download", or null when absent or unknown.</summary>
        private static string? TakeDevPreviewFlag()
        {
            string mode;
            try
            {
                var flag = Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "dev-sleep-screen");
                if (!File.Exists(flag)) return null;
                mode = File.ReadAllText(flag).Trim().ToLowerInvariant();
                File.Delete(flag);
            }
            catch { return null; }
            if (mode is "sleep" or "download") return mode;
            DebugLogger.Log($"[Sleep] dev-sleep-screen: unknown screen '{mode}' (use sleep or download)");
            return null;
        }

        private static async Task PreviewAsync(bool download)
        {
            if (Current != State.Idle || _previewing) return;
            _previewing = true;
            try
            {
                var screen = Show(App.MainHwnd);
                if (!download)
                {
                    screen.ShowGoingToSleep();
                    await Task.Delay(TimeSpan.FromSeconds(20));
                }
                else
                {
                    var jobs = ActiveJobs();
                    bool made = jobs.Count == 0;
                    if (made) jobs = PreviewJobs();
                    screen.ShowDownloadMode(jobs);
                    await Task.Delay(SleepScreen.DownloadIntroTime);
                    for (int seconds = 10; seconds >= 0; seconds--)
                    {
                        if (made) Advance(jobs[0]);
                        screen.UpdateDownloads(jobs, TimeSpan.FromSeconds(seconds));
                        if (seconds > 0) await Task.Delay(TimeSpan.FromSeconds(1));
                    }
                    screen.GoDark();
                    await Task.Delay(TimeSpan.FromSeconds(3));
                }
                await screen.FadeOutAsync();
            }
            catch (Exception ex) { DebugLogger.Log($"[Sleep] dev preview failed: {ex}"); }
            finally
            {
                try { _surface?.Hide(); if (_surface != null) _surface.Content = null; } catch { }
                _screen = null;
                _previewing = false;
            }
        }

        private static List<DownloadJob> PreviewJobs()
        {
            const long GB = 1L << 30;
            return new List<DownloadJob>
            {
                Job("preview-1", "Forza Horizon 5", GameSource.Xbox, DownloadState.Downloading, 103 * GB, 0.42, 38.5 * (1 << 20)),
                Job("preview-2", "Hollow Knight", GameSource.Steam, DownloadState.Queued, 9 * GB / 2, 0, 0),
                Job("preview-3", "Hades", GameSource.Epic, DownloadState.Queued, 15 * GB, 0, 0),
            };

            static DownloadJob Job(string id, string title, GameSource source, DownloadState state, long total, double progress, double speed) => new()
            {
                Item = new StoreItem { Id = id, Title = title, Source = source },
                Installer = PreviewInstaller.Instance,
                State = state,
                BytesTotal = total,
                BytesDone = (long)(total * progress),
                Progress = progress,
                BytesPerSecond = speed,
            };
        }

        private static void Advance(DownloadJob job)
        {
            job.BytesDone = Math.Min(job.BytesTotal, job.BytesDone + (long)job.BytesPerSecond);
            job.Progress = job.BytesTotal > 0 ? (double)job.BytesDone / job.BytesTotal : 0;
        }

        /// <summary>Stands in for a store installer in the made-up queue; never runs.</summary>
        private sealed class PreviewInstaller : IInstaller
        {
            public static readonly PreviewInstaller Instance = new();
            public bool CanPause => true;
            public Task RunAsync(DownloadJob job, Action report, CancellationToken ct) => Task.CompletedTask;
            public void Pause(DownloadJob job) { }
            public void Resume(DownloadJob job) { }
            public void Cancel(DownloadJob job) { }
        }
    }
}
