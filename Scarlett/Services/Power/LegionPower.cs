using Microsoft.Win32;
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// Power control on the Legion Go models, the way Handheld Companion and Handheld Daemon do it: put Lenovo's
    /// firmware in its Custom mode (in any other mode it ignores written limits), then write the limits, all equal so
    /// the setting is what the handheld draws. Giving power back means leaving Custom mode.
    /// The calls are made from Scarlett itself where Windows allows that, and otherwise through the elevated helper
    /// that <see cref="LegionSpace"/> installs when Scarlett takes control.
    /// Written from those projects' behaviour and Lenovo's interface definitions; not yet run on a Legion Go.
    /// </summary>
    internal sealed class LegionPower : IPowerBackend
    {
        private readonly LegionModel _model;
        private readonly object _gate = new();
        private Task _work = Task.CompletedTask;
        private int _newest;
        private int _requestId = (int)(DateTimeOffset.UtcNow.ToUnixTimeSeconds() % 100_000_000);
        private int _maxWatts;
        /// <summary>The firmware answers this process directly, so no helper is needed.</summary>
        private bool _direct;
        /// <summary>Lenovo's mode before Scarlett switched to Custom: where giving power back returns to.</summary>
        private uint? _modeBefore;
        /// <summary>Development preview on a PC that isn't a Legion Go: say what would be done, do nothing.</summary>
        private readonly bool _preview = LegionModel.PreviewProduct != null;

        private LegionPower(LegionModel model)
        {
            _model = model;
            _maxWatts = model.MaxWatts;
        }

        internal static LegionPower? Detect() => LegionModel.Current is { } model ? new LegionPower(model) : null;

        public string DeviceName => _model.Name;
        public string OemSoftware => "Legion Space";
        public int MaxWatts => _maxWatts;
        public (string Name, int Watts)[] Presets => LegionModel.Presets;
        /// <summary>The firmware keeps custom limits by itself; this only catches a mode changed behind Scarlett's back (Legion L + Y).</summary>
        public TimeSpan Enforce => TimeSpan.FromSeconds(15);
        public bool Busy => false;

        private static string RequestPath
        {
            get
            {
                string folder;
                try { folder = Windows.Storage.ApplicationData.Current.LocalFolder.Path; }
                catch { folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Scarlett"); }
                return Path.Combine(folder, LegionSpace.RequestFile);
            }
        }

        public string? Unavailable()
        {
            if (_preview) return null;
            var probe = LenovoWmi.GetMode(out uint mode);
            if (probe == LenovoWmi.Outcome.Missing) return L10n.Get("PowerUnavailableNoLenovoInterface");
            _direct = probe == LenovoWmi.Outcome.Ok;
            if (!_direct)
            {
                DebugLogger.Log($"[Lenovo] firmware interface not reachable from Scarlett ({probe}): power limits go through the helper (installed: {LegionSpace.HelperInstalled})");
                return null;
            }
            // The firmware states its own range for the custom limit. It may narrow Scarlett's, never widen it.
            var range = LenovoWmi.Range(LenovoFirmware.SustainedLimit);
            if (range is { } r && r.Max > LegionModel.MinWatts && r.Max < _maxWatts) _maxWatts = (int)r.Max;
            DebugLogger.Log($"[Lenovo] firmware interface reachable, mode {mode}, firmware range for the sustained limit: "
                + (range is { } shown ? $"{shown.Min}–{shown.Max} W (step {shown.Step})" : "unknown") + $", using up to {_maxWatts} W");
            return null;
        }

        /// <summary>Download mode stays at 7 W here: lower limits are untried on the Legion Go's firmware.</summary>
        public bool LowerDarkLimit => false;

        public void Apply(int watts, PowerSource source, bool changed, int floor)
        {
            watts = Math.Clamp(watts, LegionModel.MinWatts, _maxWatts);
            if (_preview) { if (changed) DebugLogger.Log($"[Lenovo] preview: would switch to Custom mode and write {watts} W"); }
            else if (_direct) Queue(() => Write(watts, verifyFirst: !changed));
            else if (changed) Queue(() => Ask("watts", watts));
        }

        public void Restore()
        {
            if (_preview) DebugLogger.Log("[Lenovo] preview: would leave Custom mode");
            else if (_direct)
                Queue(() =>
                {
                    uint mode = _modeBefore is uint before && before != LenovoFirmware.ModeCustom ? before : LenovoFirmware.ModeBalanced;
                    DebugLogger.Log($"[Lenovo] back to mode {mode}: {LenovoWmi.SetMode(mode)}");
                    _modeBefore = null;
                });
            // Handing control back already removed the helper, after leaving Custom mode itself.
            else if (LegionSpace.HelperInstalled) Queue(() => Ask("mode", (int)LenovoFirmware.ModeBalanced));
        }

        public void ControlChanged() => _modeBefore = null;

        // No third-party app is switched by script on a Legion Go yet, so there is nothing in "others".
        public Task<bool> SetOemSoftwareEnabledAsync(bool enabled, bool scarlett, string others, Action<string>? onStep = null)
        {
            // Stepping back for an app that is already running (Handheld Companion): Legion Space stays off, and
            // Scarlett only stops writing limits. No prompt.
            if (!enabled && !scarlett) return Task.FromResult(true);
            if (!_preview) return LegionSpace.SetEnabledAsync(enabled, RequestPath, _model, onStep);
            DebugLogger.Log($"[Lenovo] preview: would switch Legion Space {(enabled ? "back on" : "off")} (admin prompt)");
            return Task.FromResult(true);
        }

        public string? TakenBackReason() => _preview ? null : LegionSpace.TakenBackReason(helperNeeded: !_direct);

        /// <summary>
        /// Not detected here: finishing a switch without a prompt also needs Scarlett's power helper, and whether it is
        /// registered can't always be read without admin rights (<see cref="LegionSpace.HelperInstalled"/> assumes it is).
        /// </summary>
        public bool OemSoftwareSwitchedOff() => false;

        /// <summary>
        /// Firmware calls take a moment, so they run off the UI thread, one at a time and in order. A request that a
        /// newer one has already replaced is skipped.
        /// </summary>
        private void Queue(Action action)
        {
            int mine = Interlocked.Increment(ref _newest);
            lock (_gate)
                _work = _work.ContinueWith(_ =>
                {
                    if (mine != Volatile.Read(ref _newest)) return;
                    try { action(); }
                    catch (Exception ex) { DebugLogger.Log($"[Lenovo] power change failed: {ex.GetType().Name} {ex.Message}"); }
                }, TaskScheduler.Default);
        }

        private void Write(int watts, bool verifyFirst)
        {
            var read = LenovoWmi.GetMode(out uint mode);
            if (verifyFirst && read == LenovoWmi.Outcome.Ok && mode == LenovoFirmware.ModeCustom
                && LenovoWmi.GetFeature(LenovoFirmware.SustainedLimit, out uint current) == LenovoWmi.Outcome.Ok && current == watts)
                return;
            if (read == LenovoWmi.Outcome.Ok && mode != LenovoFirmware.ModeCustom)
            {
                _modeBefore ??= mode;
                DebugLogger.Log($"[Lenovo] mode {mode} → Custom: {LenovoWmi.SetMode(LenovoFirmware.ModeCustom)}");
            }
            bool ok = true;
            foreach (uint limit in LenovoFirmware.PowerLimits)
            {
                var outcome = LenovoWmi.SetFeature(limit, (uint)watts);
                if (outcome != LenovoWmi.Outcome.Ok) { ok = false; DebugLogger.Log($"[Lenovo] set 0x{limit:X8} = {watts} → {outcome}"); }
            }
            LenovoWmi.GetFeature(LenovoFirmware.SustainedLimit, out uint after);
            DebugLogger.Log($"[Lenovo] {watts} W {(ok ? "written" : "not fully written")}, sustained limit reads {after}");
            PowerService.MarkApplied();
        }

        /// <summary>Hand one request to the elevated helper and log its answer.</summary>
        private void Ask(string verb, int value)
        {
            int id = Interlocked.Increment(ref _requestId);
            File.WriteAllText(RequestPath, $"{id} {verb} {value}");
            using (var start = Process.Start(new ProcessStartInfo("schtasks.exe", $"/run /tn {LegionSpace.HelperTask}")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true,
            }))
            {
                if (start == null) { DebugLogger.Log("[Lenovo] helper: schtasks could not be started"); return; }
                string error = start.StandardError.ReadToEnd().Trim();
                start.WaitForExit(10000);
                if (start.ExitCode != 0)
                {
                    DebugLogger.Log($"[Lenovo] helper not started for '{verb} {value}' (exit {start.ExitCode}): {error}");
                    return;
                }
            }
            string prefix = id + " ";
            for (int waited = 0; waited < 15000; waited += 250)
            {
                Thread.Sleep(250);
                if (Answer() is { } answer && answer.StartsWith(prefix, StringComparison.Ordinal))
                {
                    DebugLogger.Log($"[Lenovo] helper, {verb} {value}: {answer[prefix.Length..]}");
                    PowerService.MarkApplied();
                    return;
                }
            }
            DebugLogger.Log($"[Lenovo] helper gave no answer for '{verb} {value}' (last answer: {Answer() ?? "none"})");
        }

        private static string? Answer()
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(LegionSpace.ResultKey);
                return key?.GetValue(LegionSpace.ResultValue) as string;
            }
            catch { return null; }
        }
    }
}
