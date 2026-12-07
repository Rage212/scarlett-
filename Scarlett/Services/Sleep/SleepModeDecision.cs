using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services.Sleep
{
    /// <summary>Where the sleep flow is (SleepCoordinator). Anything but Idle means Scarlett ignores normal input.</summary>
    internal enum SleepFlowState { Idle, SleepAnimating, DownloadIntro, DownloadCountdown, DownloadDark, Asleep, Waking }

    /// <summary>What a power button press does in a given state of the flow.</summary>
    internal enum SleepPressAction { Ignore, Start, PauseDownloadsAndSleep, LeaveDownloadMode, Wake }

    /// <summary>
    /// The sleep flow's decisions, kept free of WinUI so they can be tested on their own. Job states are passed by name
    /// (DownloadState).
    /// </summary>
    internal static class SleepModeDecision
    {
        /// <summary>States that are real work. Paused and waiting-for-a-game downloads alone don't keep the device up.</summary>
        private static readonly HashSet<string> Working = new(StringComparer.Ordinal) { "Queued", "Starting", "Downloading", "Installing" };

        /// <summary>The Download mode setting (ScarlettSettingsData.DownloadMode): always, only while plugged in, or never.</summary>
        public const string DownloadModeOn = "on", DownloadModeOnCharger = "charger", DownloadModeOff = "off";

        /// <summary>Every Download mode choice, in the order the setting lists them.</summary>
        public static readonly string[] DownloadModes = { DownloadModeOn, DownloadModeOnCharger, DownloadModeOff };

        /// <summary>The saved Download mode choice; null or a value this version doesn't know is <see cref="DownloadModeOn"/>.</summary>
        public static string DownloadModeFor(string? saved) => Array.IndexOf(DownloadModes, saved) >= 0 ? saved! : DownloadModeOn;

        /// <summary>Whether the queue has work in progress: download mode, when the setting allows it.</summary>
        public static bool IsDownloadMode(IEnumerable<string> jobStates) => jobStates.Any(Working.Contains);

        /// <summary>
        /// Download mode for a sleep starting now: work in progress, and the setting allows it (On: always; Only on
        /// charger: only when plugged in at this moment; Off: never). Otherwise plain sleep.
        /// </summary>
        public static bool IsDownloadMode(IEnumerable<string> jobStates, string? mode, bool onCharger) =>
            DownloadModeFor(mode) switch
            {
                DownloadModeOff => false,
                DownloadModeOnCharger => onCharger && IsDownloadMode(jobStates),
                _ => IsDownloadMode(jobStates),
            };

        /// <summary>
        /// A power button press. Idle: start (unless it is the press that just woke the device). Download intro and
        /// countdown: pause the downloads and sleep now. Dark: back to normal (the only way out there). Asleep with the
        /// screen-off seen: we are running again, so the screen-on notice was missed; wake. Everything else is ignored,
        /// and so is a hold long enough to be the firmware's force-off.
        /// </summary>
        public static SleepPressAction ForPowerButton(SleepFlowState state, long holdMs, bool justWoke, bool sawScreenOff)
        {
            if (holdMs > PowerButtonProtocol.LongHoldMs) return SleepPressAction.Ignore;
            return state switch
            {
                SleepFlowState.Idle => justWoke ? SleepPressAction.Ignore : SleepPressAction.Start,
                SleepFlowState.DownloadIntro or SleepFlowState.DownloadCountdown => SleepPressAction.PauseDownloadsAndSleep,
                SleepFlowState.DownloadDark => SleepPressAction.LeaveDownloadMode,
                SleepFlowState.Asleep when sawScreenOff => SleepPressAction.Wake,
                _ => SleepPressAction.Ignore,
            };
        }

        /// <summary>The controller while the flow runs: only B, during the download intro and countdown, does anything (cancel).</summary>
        public static bool PadCancelsDownloadMode(SleepFlowState state, bool isB) =>
            isB && state is SleepFlowState.DownloadIntro or SleepFlowState.DownloadCountdown;
    }
}
