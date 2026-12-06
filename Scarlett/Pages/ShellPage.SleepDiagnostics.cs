using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace Scarlett.Pages
{
    public sealed partial class ShellPage
    {
        private async void OpenSleepDiagnostics()
        {
            var settings = ActiveSettings;
            var history = await System.Threading.Tasks.Task.Run(SleepDiagnostics.History);
            if (settings == null || settings != ActiveSettings) return;

            var panel = new PadPanel(PanelSide.Full, "", "Sleep diagnostics", settingsRows: true);
            var rows = new List<PadRow>
            {
                new() { Label = "Automatic game restores", Value = () =>
                    $"{history.Count(item => item.GameRestored == true)} successful · {history.Count(item => item.GameRestored == false)} failed" },
                new() { Label = "Export observations", Invoke = () => ExportSleepDiagnostics(history) },
            };
            if (history.FirstOrDefault() is { } latest)
            {
                rows.Add(PadRow.Section("Latest observation"));
                rows.Add(new PadRow { Label = "Display-off duration", Value = () => DurationText(latest.Duration) });
                rows.Add(new PadRow { Label = "Battery before and after", Value = () =>
                    $"{Percent(latest.BatteryBefore)} → {Percent(latest.BatteryAfter)}" });
                rows.Add(new PadRow { Label = "Estimated drain", Value = () => latest.BatteryDrainPerHour is double rate
                    ? $"{rate:0.0} percentage points/hour" : "Unavailable" });
                if (latest.BatteryDrainPerHour is > 5 && latest.Duration.TotalMinutes >= 30)
                    rows.Add(new PadRow { Label = "High observed battery drain", Enabled = false,
                        Detail = "Check Windows SleepStudy to confirm low-power residency and identify activity." });
                rows.Add(new PadRow { Label = "Display on to game restored", Value = () => Milliseconds(latest.WakeToGameMs) });
                rows.Add(new PadRow { Label = "Controller recovery work", Value = () => Milliseconds(latest.ControllerRecoveryMs) });
            }
            rows.Add(PadRow.Section("Recent display-off intervals"));
            foreach (var item in history)
                rows.Add(new PadRow
                {
                    Label = item.DisplayOff.ToString("g"),
                    Value = () => DurationText(item.Duration) + (item.SuspendBroadcast ? " · Suspend reported" : " · Display off"),
                });
            if (history.Length == 0)
                rows.Add(new PadRow { Label = "No observations yet", Enabled = false,
                    Detail = "Enable Enhanced Sleep and wake the device after turning the display off." });
            panel.List.SetRows(rows);
            PushSettingsPage(panel, "Sleep diagnostics", "Use powercfg /sleepstudy to verify Modern Standby residency.");
        }

        private static string DurationText(TimeSpan time) => $"{(int)time.TotalHours}h {time.Minutes}m {time.Seconds}s";
        private static string Percent(int? percent) => percent.HasValue ? $"{percent}%" : "Unavailable";
        private static string Milliseconds(long? value) => value.HasValue ? $"{value} ms" : "Unavailable";

        private async void ExportSleepDiagnostics(SleepObservation[] observations)
        {
            try
            {
                var picker = new FileSavePicker { SuggestedFileName = "scarlett-sleep-diagnostics" };
                picker.FileTypeChoices.Add("Sleep diagnostics JSON", new[] { ".json" });
                WinRT.Interop.InitializeWithWindow.Initialize(picker, App.MainHwnd);
                var file = await picker.PickSaveFileAsync();
                if (file != null) await FileIO.WriteTextAsync(file, SleepDiagnostics.Export(observations));
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[EnhancedSleep] diagnostics export failed: {ex.Message}");
                ShowToast("Could not export sleep diagnostics.");
            }
        }
    }
}
