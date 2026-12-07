using Microsoft.UI.Dispatching;
using Scarlett.Services.Downloads;
using Scarlett.Services.Power;
using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Sleep
{
    /// <summary>
    /// While download mode is dark: a "[Sleep] power:" line every 15 s (limit, processor watts, battery draw, download
    /// speed measured from the jobs' byte counters against the speed just before dark, energy per GB, dips) and a summary
    /// when it ends, so power limits can be compared from the log: a lower limit that slows the download can cost more
    /// energy in total. Kept cheap, since it runs on a device
    /// held at a few watts: one counter sample a second on a pool thread, one battery read per line, and the download
    /// list read on the UI thread, which owns it. Start and Stop on the UI thread.
    /// </summary>
    internal static class DarkPowerTracker
    {
        private const int SampleMs = 1000, SamplesPerLine = 15;
        /// <summary>The before-dark measurement needs this long; older than the limit it isn't "just before" any more.</summary>
        private static readonly TimeSpan BeforeMin = TimeSpan.FromSeconds(5), BeforeMax = TimeSpan.FromSeconds(60);
        private static Session? _session;
        // Download mode's screen came up: the downloads' counters then, to measure the speed at the normal limit.
        private static (DownloadMeter Meter, Stopwatch Clock)? _before;

        private sealed class Session
        {
            public required DispatcherQueue Ui;
            public readonly Stopwatch Clock = Stopwatch.StartNew();
            public readonly object Gate = new();
            public Timer? Timer;
            // Pool thread, under Gate.
            public PerformanceCounter? Counter;
            public bool CounterTried, Stopped, Sampling, FirstSample = true;
            public WattStats Interval = new();
            public int Samples;
            // UI thread.
            public readonly DarkPowerSummary Summary = new();
            public TimeSpan LastReport;
        }

        /// <summary>Download mode's screen is up (UI thread): start the before-dark measurement. Two snapshots, nothing running.</summary>
        public static void MarkBeforeDark()
        {
            var meter = new DownloadMeter();
            meter.Update(Snapshot().Jobs, TimeSpan.Zero);
            _before = (meter, Stopwatch.StartNew());
        }

        /// <summary>Going dark (UI thread), before the limit drops: the speed before dark is measured up to here.</summary>
        public static void Start(DispatcherQueue ui)
        {
            if (_session != null) return;
            var s = _session = new Session { Ui = ui };
            var snapshot = Snapshot();
            s.Summary.BeforeWatts = PowerService.AppliedWatts;
            if (_before is { } before && before.Clock.Elapsed is var measured && measured >= BeforeMin && measured <= BeforeMax)
                s.Summary.Before = before.Meter.Update(snapshot.Jobs, measured);
            _before = null;
            DebugLogger.Log(DarkPowerReport.BeforeDark(s.Summary.Before, s.Summary.BeforeWatts));
            s.Summary.Meter.Update(snapshot.Jobs, TimeSpan.Zero);
            s.Timer = new Timer(_ => Sample(s), null, SampleMs, Timeout.Infinite);
        }

        public static void Stop()
        {
            _before = null;
            if (_session is not { } s) return;
            _session = null;
            PerformanceCounter? counter = null;
            WattStats rest;
            lock (s.Gate)
            {
                s.Stopped = true;
                rest = s.Interval;
                s.Interval = new();
                // A sample under way disposes the counter itself when it's done.
                if (!s.Sampling) { counter = s.Counter; s.Counter = null; }
            }
            s.Timer?.Dispose();
            if (counter != null) Task.Run(counter.Dispose);
            try
            {
                var now = s.Clock.Elapsed;
                s.Summary.AddInterval(rest, null, s.Summary.Meter.Update(Snapshot().Jobs, now - s.LastReport));
                DebugLogger.Log(DarkPowerReport.Summary(Limit(), s.Summary, now));
            }
            catch (Exception ex) { DebugLogger.Log($"[Sleep] power: summary failed: {ex.Message}"); }
        }

        /// <summary>Pool thread, one at a time (the timer is re-armed after each sample).</summary>
        private static void Sample(Session s)
        {
            PerformanceCounter? counter;
            lock (s.Gate)
            {
                if (s.Stopped) return;
                s.Sampling = true;
                counter = s.Counter;
            }
            try
            {
                if (counter == null && !s.CounterTried)
                {
                    s.CounterTried = true;
                    try { counter = new PerformanceCounter("Energy Meter", "Power", "apu power", readOnly: true); }
                    catch (Exception ex) { DebugLogger.Log($"[Sleep] power: processor power counter not available ({ex.Message}); reporting it as unknown"); }
                    lock (s.Gate) s.Counter = counter;
                }
                double? watts = null;
                if (counter != null)
                {
                    try
                    {
                        float mw = counter.NextValue();
                        // A rate counter's first value is 0: skip it.
                        if (!s.FirstSample) watts = mw / 1000.0;
                        s.FirstSample = false;
                    }
                    catch (Exception ex)
                    {
                        DebugLogger.Log($"[Sleep] power: reading processor power failed ({ex.Message}); reporting it as unknown");
                        lock (s.Gate) s.Counter = null;
                        counter.Dispose();
                    }
                }
                WattStats? done = null;
                lock (s.Gate)
                {
                    if (watts is double w) s.Interval.Add(w);
                    if (++s.Samples % SamplesPerLine == 0) { done = s.Interval; s.Interval = new(); }
                }
                if (done == null) return;
                var battery = ReadBattery();
                s.Ui.TryEnqueue(() => Report(s, done, battery));
            }
            catch (Exception ex) { DebugLogger.Log($"[Sleep] power: sample failed: {ex.Message}"); }
            finally
            {
                PerformanceCounter? orphan = null;
                lock (s.Gate)
                {
                    s.Sampling = false;
                    if (s.Stopped) { orphan = s.Counter; s.Counter = null; }
                    else
                    {
                        try { s.Timer?.Change(SampleMs, Timeout.Infinite); }
                        catch (ObjectDisposedException) { }
                    }
                }
                try { orphan?.Dispose(); } catch { }
            }
        }

        /// <summary>UI thread: measure the downloads over the interval and write the line.</summary>
        private static void Report(Session s, WattStats processor, BatteryReading? battery)
        {
            try
            {
                if (_session != s) return;
                var now = s.Clock.Elapsed;
                var downloads = Snapshot();
                var speed = s.Summary.Meter.Update(downloads.Jobs, now - s.LastReport);
                s.LastReport = now;
                var dip = s.Summary.AddInterval(processor, battery, speed);
                DebugLogger.Log(DarkPowerReport.Line(Limit(), processor, battery, downloads, speed, s.Summary, dip, now));
            }
            catch (Exception ex) { DebugLogger.Log($"[Sleep] power: report failed: {ex.Message}"); }
        }

        private static string Limit() =>
            DarkPowerReport.Limit(PowerService.OverrideWatts, PowerService.OverrideRejectedWatts, PowerService.LastLimitWrite);

        /// <summary>UI thread only: the job list is a plain List the UI thread changes.</summary>
        private static DownloadSnapshot Snapshot()
        {
            var active = DownloadManager.Jobs.Where(job => job.Active).ToList();
            if (active.Count == 0) return DownloadSnapshot.None;
            var sized = active.Where(job => job.BytesTotal > 0).ToList();
            var jobs = active.Select(job => new JobSample(job, job.BytesKind,
                job.DownloadedBytes ?? (job.BytesTotal > 0 ? job.BytesDone : null),
                job.BytesPerSecond, job.WrittenBytes, job.State == DownloadState.Downloading)).ToArray();
            (double, double, double)? epic = null;
            foreach (var job in active)
                if (job.State == DownloadState.Downloading && job.StoreRates is { } r)
                    epic = epic is { } e ? (e.Item1 + r.Raw, e.Item2 + r.Decompressed, e.Item3 + r.DiskWrite) : r;
            return new DownloadSnapshot(active.Count,
                sized.Count > 0 ? sized.Sum(job => job.BytesDone) : active.Sum(job => job.BytesDone),
                sized.Sum(job => job.BytesTotal), jobs, epic);
        }

        /// <summary>The same battery report the Command Center reads (pool thread); null when there's no battery to read.</summary>
        private static BatteryReading? ReadBattery()
        {
            try
            {
                var report = Windows.Devices.Power.Battery.AggregateBattery.GetReport();
                if (report.Status == Windows.System.Power.BatteryStatus.NotPresent) return null;
                bool plugged = PowerService.Source == PowerSource.Plugged;
                return new BatteryReading(plugged, report.ChargeRateInMilliwatts is int mw ? mw / 1000.0 : null);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Sleep] power: battery read failed: {ex.Message}");
                return null;
            }
        }
    }
}
