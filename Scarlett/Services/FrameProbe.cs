using Microsoft.UI.Xaml.Media;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Scarlett.Services
{
    /// <summary>
    /// Developer frame-time probe for the launcher UI. Off unless LocalState\dev-frame-probe exists at startup.
    /// While on, it keeps XAML rendering every frame and logs, per named segment, how far apart the UI thread's
    /// frames were: percentiles, the worst frame, and how many frames missed one or more vsyncs ("[Frame]" lines).
    /// A frame that took more than 25 ms is logged on its own with what was on screen.
    /// </summary>
    internal static class FrameProbe
    {
        private static readonly Stopwatch Clock = new();
        private static readonly List<double> Frames = new(4096);
        private static double _last;
        private static string _segment = "idle";
        private static Func<string>? _context;
        private static TimeSpan _lastRender;
        private static int _vsyncMisses;
        private static readonly List<string> Hitches = new();
        // How long after a frame starts the UI thread gets to idle work: that frame's layout, rendering and whatever else
        // ran on the UI thread. Large values mean the UI thread was the bottleneck; small ones with missed frames point
        // at the compositor or GPU.
        private static readonly List<double> Busy = new(4096);
        private static readonly Dictionary<string, List<double>> Work = new();
        private static Microsoft.UI.Dispatching.DispatcherQueue? _queue;

        internal static bool Enabled { get; private set; }

        /// <summary>Refresh interval of the display, in ms (120 Hz on the Ally X).</summary>
        internal static double VsyncMs { get; set; } = 1000.0 / 120;

        internal static void StartIfRequested(Func<string> context)
        {
            try
            {
                var flag = Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "dev-frame-probe");
                if (!File.Exists(flag)) return;
            }
            catch { return; }
            Enabled = true;
            _context = context;
            Clock.Start();
            _queue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
            CompositionTarget.Rendering += OnFrame;
            DebugLogger.Log("[Frame] probe on");
        }

        /// <summary>Starts a new measuring segment; the previous one is logged.</summary>
        internal static void Segment(string name)
        {
            if (!Enabled) return;
            Flush();
            _segment = name;
        }

        private static void OnFrame(object? sender, object e)
        {
            double now = Clock.Elapsed.TotalMilliseconds;
            if (e is RenderingEventArgs r)
            {
                // RenderingTime advances by whole vsyncs: a jump of two or more is a frame the compositor didn't get from us.
                if (_lastRender != default && (r.RenderingTime - _lastRender).TotalMilliseconds > VsyncMs * 1.5) _vsyncMisses++;
                _lastRender = r.RenderingTime;
            }
            if (_last > 0)
            {
                double dt = now - _last;
                Frames.Add(dt);
                // Logged with the segment, so writing the log doesn't land in the frames being measured.
                if (dt > 25 && Hitches.Count < 40) Hitches.Add(FormattableString.Invariant($"[Frame] hitch {dt:F1} ms at {now / 1000:F2} s in {_segment} ({_context?.Invoke()})"));
            }
            _last = now;
            _queue?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => Busy.Add(Clock.Elapsed.TotalMilliseconds - now));
        }

        /// <summary>Times one piece of UI-thread work, reported per segment.</summary>
        internal static void AddWork(string name, double ms)
        {
            if (!Enabled) return;
            if (!Work.TryGetValue(name, out var list)) Work[name] = list = new List<double>();
            list.Add(ms);
        }

        internal static long Stamp() => Enabled ? Stopwatch.GetTimestamp() : 0;

        internal static void AddWorkSince(string name, long stamp)
        {
            if (Enabled && stamp != 0) AddWork(name, Stopwatch.GetElapsedTime(stamp).TotalMilliseconds);
        }

        /// <summary>Logs the current segment's numbers and starts counting again.</summary>
        internal static void Flush()
        {
            if (!Enabled) return;
            foreach (var line in Hitches) DebugLogger.Log(line);
            Hitches.Clear();
            if (Frames.Count < 2) { Frames.Clear(); Busy.Clear(); Work.Clear(); _vsyncMisses = 0; return; }
            var sorted = Frames.OrderBy(x => x).ToArray();
            double P(double q) => sorted[Math.Min(sorted.Length - 1, (int)Math.Floor(q * sorted.Length))];
            double total = Frames.Sum();
            int late = Frames.Count(x => x > VsyncMs * 1.5), late2 = Frames.Count(x => x > VsyncMs * 2.5);
            DebugLogger.Log(FormattableString.Invariant(
                $"[Frame] {_segment}: n={Frames.Count} fps={Frames.Count * 1000 / total:F1} p50={P(0.5):F2} p95={P(0.95):F2} p99={P(0.99):F2} max={sorted[^1]:F1} ms, missed>=1: {late} ({100.0 * late / Frames.Count:F1}%), missed>=2: {late2}, compositor gaps: {_vsyncMisses}"));
            if (Busy.Count > 0)
            {
                var b = Busy.OrderBy(x => x).ToArray();
                string work = string.Concat(Work.Select(w => FormattableString.Invariant(
                    $", {w.Key} n={w.Value.Count} avg={w.Value.Average():F2} max={w.Value.Max():F1}")));
                DebugLogger.Log(FormattableString.Invariant(
                    $"[Frame] {_segment} ui: busy p50={b[b.Length / 2]:F2} p95={b[Math.Min(b.Length - 1, (int)(b.Length * 0.95))]:F2} p99={b[Math.Min(b.Length - 1, (int)(b.Length * 0.99))]:F2} max={b[^1]:F1} ms{work}"));
            }
            Busy.Clear();
            Work.Clear();
            Frames.Clear();
            _vsyncMisses = 0;
        }
    }
}
