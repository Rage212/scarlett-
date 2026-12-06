using Scarlett.Models;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace Scarlett.Services
{
    internal sealed record SleepDiagnosticWake(SleepObservation Item, long Timestamp,
        Task<(int? Percent, bool Discharging)> Before, Task<(int? Percent, bool Discharging)> After);

    /// <summary>Records observed display and recovery events independently of sleep policy.</summary>
    internal static class SleepDiagnostics
    {
        private const int MaxObservations = 30;
        private static readonly object Gate = new();
        private static readonly string HistoryFile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Scarlett", "SleepHistory.json");
        private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
        private static SleepObservation[]? _history;
        private static (DateTimeOffset Started, Task<(int? Percent, bool Discharging)> Battery)? _screenOff;
        private static bool _reportedSuspend;

        internal static void DisplayOff()
        {
            if (_screenOff.HasValue) return;
            _screenOff = (DateTimeOffset.Now, Task.Run(Battery));
            _reportedSuspend = false;
        }

        internal static void MarkSuspend()
        {
            if (_screenOff.HasValue) _reportedSuspend = true;
        }

        internal static void CancelDisplayObservation() => _screenOff = null;

        internal static SleepDiagnosticWake? DisplayOn()
        {
            if (_screenOff is not { } off) return null;
            long timestamp = Stopwatch.GetTimestamp();
            _screenOff = null;
            var item = new SleepObservation(off.Started, DateTimeOffset.Now, null, null, false, _reportedSuspend);
            var wake = new SleepDiagnosticWake(item, timestamp, off.Battery, Task.Run(Battery));
            QueueObservation(wake, item);
            return wake;
        }

        internal static void RecordRestore(SleepDiagnosticWake? wake, bool restored, long? controllerMs)
        {
            if (wake is not { } observation) return;
            var item = observation.Item with
            {
                GameRestored = restored,
                WakeToGameMs = restored ? (long)Stopwatch.GetElapsedTime(observation.Timestamp).TotalMilliseconds : null,
                ControllerRecoveryMs = controllerMs,
            };
            QueueObservation(observation, item);
        }

        private static void QueueObservation(SleepDiagnosticWake wake, SleepObservation item) =>
            _ = Task.Run(async () =>
            {
                var before = await wake.Before;
                var after = await wake.After;
                UpdateHistory(item with
                {
                    BatteryBefore = before.Percent,
                    BatteryAfter = after.Percent,
                    Discharged = before.Discharging && after.Discharging,
                });
            });

        internal static SleepObservation[] History()
        {
            lock (Gate) return ReadHistory();
        }

        internal static string Export(SleepObservation[] observations) => JsonSerializer.Serialize(observations, JsonOptions);

        private static void UpdateHistory(SleepObservation item)
        {
            lock (Gate)
            {
                try
                {
                    var history = ReadHistory();
                    var previous = history.FirstOrDefault(entry => entry.DisplayOff == item.DisplayOff);
                    if (previous?.GameRestored != null && item.GameRestored == null) return;
                    _history = history.Where(entry => entry.DisplayOff != item.DisplayOff)
                        .Append(item).OrderByDescending(entry => entry.DisplayOff).Take(MaxObservations).ToArray();
                    Directory.CreateDirectory(Path.GetDirectoryName(HistoryFile)!);
                    string pending = HistoryFile + ".pending";
                    File.WriteAllText(pending, Export(_history));
                    File.Move(pending, HistoryFile, overwrite: true);
                }
                catch (Exception ex) { DebugLogger.Log($"[EnhancedSleep] could not save diagnostics: {ex.Message}"); }
            }
        }

        private static SleepObservation[] ReadHistory()
        {
            if (_history != null) return _history;
            try
            {
                if (File.Exists(HistoryFile) && new FileInfo(HistoryFile).Length <= 65536)
                    return _history = JsonSerializer.Deserialize<SleepObservation[]>(File.ReadAllText(HistoryFile))?
                        .OfType<SleepObservation>().OrderByDescending(entry => entry.DisplayOff).Take(MaxObservations).ToArray() ?? [];
            }
            catch (Exception ex) { DebugLogger.Log($"[EnhancedSleep] could not load diagnostics: {ex.Message}"); }
            return _history = [];
        }

        private static (int? Percent, bool Discharging) Battery()
        {
            try
            {
                var power = Windows.Devices.Power.Battery.AggregateBattery.GetReport();
                int? percent = power.FullChargeCapacityInMilliwattHours is int full && full > 0 &&
                    power.RemainingCapacityInMilliwattHours is int remaining
                    ? (int)Math.Clamp(Math.Round(100d * remaining / full), 0, 100) : null;
                return (percent, power.Status == Windows.System.Power.BatteryStatus.Discharging);
            }
            catch { return (null, false); }
        }
    }
}
