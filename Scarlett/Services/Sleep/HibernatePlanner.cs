using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services.Sleep
{
    /// <summary>
    /// One past sleep, as far as Adaptive hibernate learns from it: when it began (local time), how long the device was away,
    /// the battery at both ends, the hibernate timeout that was in force and whether the device ended up hibernating.
    /// </summary>
    internal sealed record SleepRecord
    {
        public DateTime Start { get; init; }
        public double Minutes { get; init; }
        public bool OnBattery { get; init; }
        public bool WokeOnBattery { get; init; }
        public double? StartPercent { get; init; }
        public double? EndPercent { get; init; }
        /// <summary>The hibernate timeout in force while it slept, for the power source it began on, in seconds; 0 when there was none.</summary>
        public int TimeoutSeconds { get; init; }
        public bool Hibernated { get; init; }
    }

    /// <summary>
    /// What the next sleep does. Sleep always begins as standby, and Windows hibernates the device after a timeout:
    /// <paramref name="TimeoutSeconds"/> on battery for a sleep Windows starts by itself (in the power plans whenever
    /// Scarlett runs), <paramref name="OwnSleepSeconds"/> for a sleep Scarlett starts (written right before it and
    /// taken back on wake), plugged in too when <paramref name="OwnSleepPluggedIn"/>. <paramref name="Reason"/> is
    /// for the log.
    /// </summary>
    internal readonly record struct HibernatePlan(int TimeoutSeconds, int OwnSleepSeconds, bool OwnSleepPluggedIn, string Reason);

    /// <summary>
    /// The Hibernate setting's decisions, free of Windows so they can be tested on their own. Standby keeps the device
    /// instant-on but drains the battery the whole time; hibernate draws nothing and takes several seconds to come
    /// back. The setting (ScarlettSettingsData.Hibernate) chooses between them:
    /// - Off: standby, as Windows has it.
    /// - Standard: every sleep Scarlett starts hibernates <see cref="SoonSeconds"/> after standby begins, plugged in
    ///   too; a sleep Windows starts by itself on battery after <see cref="StandardOtherSleepSeconds"/>.
    /// - Adaptive: standby for as long as it is worth paying for, then hibernate. That is as long as standby costs
    ///   the budget (ScarlettSettingsData.HibernateBudget, <see cref="DefaultBudgetPercent"/> unless changed) of the
    ///   battery at the drain measured on this device (<see cref="DrainPerHour"/>). Nothing watches the battery
    ///   while the device sleeps (Scarlett doesn't run then): the budget becomes a time beforehand,
    ///   shorter when the battery is low, <see cref="LongAwayMinutes"/> when the device is usually away for a long
    ///   time at this time of day. Before it knows the habits around this time of day, a sleep late at night counts
    ///   as a long one; a device that usually comes straight back gets the whole budget. On a nearly empty battery a sleep
    ///   Scarlett starts hibernates after <see cref="SoonSeconds"/>, so a game in memory outlives the battery.
    /// Nothing here asks Windows to hibernate directly: on the Ally that left the device unresponsive and the resume
    /// failed, while hibernating out of standby is the route Windows takes by itself and has worked there.
    /// The shortest timeout is only in the plans during a sleep Scarlett starts: Windows may count "hibernate after"
    /// from the moment the device is idle, not only from standby, so a minute left in the plans could hibernate a
    /// device that is merely sitting untouched.
    /// </summary>
    internal static class HibernatePlanner
    {
        /// <summary>The setting's values.</summary>
        public const string Off = "off", Standard = "standard", Adaptive = "adaptive";

        /// <summary>Every choice, in the order the setting lists them.</summary>
        public static readonly string[] Modes = { Off, Standard, Adaptive };

        /// <summary>The saved choice; null or a value this version doesn't know is <see cref="Off"/>.</summary>
        public static string ModeFor(string? saved) => Array.IndexOf(Modes, saved) >= 0 ? saved! : Off;

        /// <summary>
        /// The soonest Windows is asked to hibernate after standby begins: long enough for standby to settle, and a
        /// wake within it is still instant.
        /// </summary>
        public const int SoonSeconds = 60;
        /// <summary>Standard: how soon a sleep Windows started by itself (idle, on battery) hibernates.</summary>
        public const int StandardOtherSleepSeconds = 5 * 60;

        /// <summary>Battery percent standby may use per sleep before the device hibernates (Adaptive), unless the setting says otherwise.</summary>
        public const double DefaultBudgetPercent = 1.0;
        /// <summary>The budgets the setting offers, in percent.</summary>
        public static readonly double[] Budgets = { 0.5, 1, 2, 3, 5 };

        /// <summary>The saved budget as one of <see cref="Budgets"/>: the nearest, or the default when nothing sensible is saved.</summary>
        public static double BudgetFor(double? saved)
        {
            if (saved is not double value || double.IsNaN(value) || value <= 0) return DefaultBudgetPercent;
            double best = Budgets[0];
            foreach (double budget in Budgets)
                if (Math.Abs(budget - value) < Math.Abs(best - value)) best = budget;
            return best;
        }
        /// <summary>Standby drain assumed until this device's own has been measured, in percent per hour.</summary>
        public const double DefaultDrainPerHour = 1.5;
        /// <summary>Adaptive: on battery at or below this, a sleep Scarlett starts hibernates after <see cref="SoonSeconds"/>.</summary>
        public const double CriticalPercent = 15;
        /// <summary>Adaptive: at or below this, standby gets half the time.</summary>
        public const double LowPercent = 30;
        /// <summary>
        /// The budget decides the longest standby; the bounds only keep it sensible when the measured drain is
        /// extreme. Habits and a low battery can shorten it, nothing lengthens it: the budget is the most a sleep costs.
        /// </summary>
        public const int MinMinutes = 10, MaxMinutes = 240, LongAwayMinutes = 5;
        /// <summary>
        /// Night, by the local clock, from the first hour up to (not including) the second: without habits to go by,
        /// a sleep that begins then is taken to be the one that lasts until morning.
        /// </summary>
        public const int NightFromHour = 22, NightToHour = 5;

        /// <summary>A sleep this long counts as "away for a long time"; shorter than <see cref="QuickMinutes"/> as "straight back".</summary>
        private const double LongSleepMinutes = 60, QuickMinutes = 30;
        /// <summary>Blips (a pocket press, a second thought) say nothing about habits.</summary>
        private const double ShortestSleepMinutes = 2;
        private const int HabitSamples = 4, HabitDays = 30;
        private static readonly TimeSpan HabitWindow = TimeSpan.FromMinutes(90);
        private const double LongShare = 0.6, QuickShare = 0.75;

        /// <summary>Drain is measured from standby stretches at least this long, and trusted from this many hours in total.</summary>
        private const double DrainMinMinutes = 20, DrainMinHours = 1.5;
        private const int DrainSamples = 20;

        private static readonly int[] Steps = { 5, 10, 15, 20, 30, 45, 60, 90, 120, 180, 240 };

        /// <summary>
        /// The plan for a sleep starting now, or null when the setting is off. <paramref name="budgetPercent"/>:
        /// Adaptive's budget as saved (see <see cref="BudgetFor"/>).
        /// </summary>
        public static HibernatePlan? Plan(string? mode, DateTime localNow, bool onBattery, double? percent, IReadOnlyList<SleepRecord> history,
            double? budgetPercent = null)
        {
            switch (ModeFor(mode))
            {
                case Off: return null;
                case Standard:
                    return new(StandardOtherSleepSeconds, SoonSeconds, true,
                        $"standard: hibernate after {SoonSeconds} s of standby, plugged in too ({StandardOtherSleepSeconds / 60} min on battery for a sleep Windows starts)");
            }

            double? measured = DrainPerHour(history);
            double rate = measured ?? DefaultDrainPerHour;
            double budget = BudgetFor(budgetPercent);
            double minutes = Math.Clamp(budget / rate * 60, MinMinutes, MaxMinutes);
            string why = measured != null
                ? $"standby drains {rate:0.0}%/h here, {budget:0.#}% allowed"
                : $"standby drain not measured yet (assuming {rate:0.0}%/h), {budget:0.#}% allowed";

            switch (Habit(history, localNow))
            {
                case SleepHabit.LongAway:
                    minutes = LongAwayMinutes;
                    why = "usually away for over an hour around this time";
                    break;
                case SleepHabit.QuickReturn:
                    // The whole budget, also at night: standby is worth it when the device usually comes straight back.
                    why += ", usually back within half an hour around this time";
                    break;
                case SleepHabit.Unknown when IsNight(localNow):
                    minutes = LongAwayMinutes;
                    why = "no habits known around this time yet, and it is night";
                    break;
            }
            if (percent is double level && level <= LowPercent)
            {
                minutes = Math.Max(LongAwayMinutes, minutes / 2);
                why += $", battery at {level:0}%";
            }
            int timeout = Quantize(minutes) * 60;
            return onBattery && percent is double p && p <= CriticalPercent
                ? new(timeout, SoonSeconds, false, $"adaptive: battery at {p:0}%, hibernate after {SoonSeconds} s of standby")
                : new(timeout, timeout, false, $"adaptive: hibernate after {timeout / 60} min of standby ({why})");
        }

        /// <summary>The largest step that doesn't exceed <paramref name="minutes"/>, so small changes don't rewrite the plans.</summary>
        public static int Quantize(double minutes)
        {
            int result = Steps[0];
            foreach (int step in Steps)
                if (step <= minutes + 0.001) result = step;
            return result;
        }

        /// <summary>
        /// Standby drain on this device in percent per hour, from recent sleeps that began and ended on battery; null
        /// until there is enough standby time to trust. Totals, not an average of rates: the battery reports whole
        /// percents, so a single short sleep says little. A sleep that hibernated counts its standby part only (the
        /// timeout), and one that hibernated before Scarlett's timeout (Windows decided) isn't used.
        /// </summary>
        public static double? DrainPerHour(IReadOnlyList<SleepRecord> history)
        {
            double hours = 0, drop = 0;
            foreach (var record in history.Reverse().Where(r => StandbyMinutes(r) >= DrainMinMinutes).Take(DrainSamples))
            {
                hours += StandbyMinutes(record) / 60;
                drop += Math.Max(0, record.StartPercent!.Value - record.EndPercent!.Value);
            }
            return hours >= DrainMinHours ? Math.Clamp(drop / hours, 0.2, 10) : null;
        }

        /// <summary>Minutes of standby on battery this record can vouch for; 0 when it can't be used for the drain.</summary>
        private static double StandbyMinutes(SleepRecord r)
        {
            if (!r.OnBattery || !r.WokeOnBattery || r.StartPercent == null || r.EndPercent == null) return 0;
            if (!r.Hibernated) return r.Minutes;
            return r.TimeoutSeconds > 0 && r.Minutes * 60 >= r.TimeoutSeconds ? r.TimeoutSeconds / 60.0 : 0;
        }

        /// <summary>Unknown: too few sleeps around this time to say. Mixed: enough of them, and no pattern.</summary>
        internal enum SleepHabit { Unknown, LongAway, QuickReturn, Mixed }

        /// <summary>Whether <paramref name="localNow"/> is at night (<see cref="NightFromHour"/> to <see cref="NightToHour"/>).</summary>
        public static bool IsNight(DateTime localNow) => localNow.Hour >= NightFromHour || localNow.Hour < NightToHour;

        /// <summary>What sleeps that began around this time of day (within 90 minutes, the last 30 days) usually turned out to be.</summary>
        public static SleepHabit Habit(IReadOnlyList<SleepRecord> history, DateTime localNow)
        {
            var near = history.Where(r => r.Minutes >= ShortestSleepMinutes
                && localNow - r.Start < TimeSpan.FromDays(HabitDays) && localNow >= r.Start
                && TimeOfDayDistance(r.Start, localNow) <= HabitWindow).ToList();
            if (near.Count < HabitSamples) return SleepHabit.Unknown;
            if (near.Count(r => r.Minutes >= LongSleepMinutes) >= near.Count * LongShare) return SleepHabit.LongAway;
            if (near.Count(r => r.Minutes < QuickMinutes) >= near.Count * QuickShare) return SleepHabit.QuickReturn;
            return SleepHabit.Mixed;
        }

        private static TimeSpan TimeOfDayDistance(DateTime a, DateTime b)
        {
            var distance = (a.TimeOfDay - b.TimeOfDay).Duration();
            return distance > TimeSpan.FromHours(12) ? TimeSpan.FromHours(24) - distance : distance;
        }
    }

    /// <summary>What a finished sleep tells, from what little can be seen of it afterwards.</summary>
    internal static class SleepEvidence
    {
        /// <summary>
        /// Whether Windows logged a hibernate: Kernel-Power's "entering sleep" event (42) with target state 5 (S4), in
        /// the events since the sleep began as XML (wevtutil). Null when there is no output to judge by. Standby itself
        /// logs no event 42 on a Modern Standby device.
        /// </summary>
        public static bool? Hibernated(string? eventsXml)
        {
            if (eventsXml == null) return null;
            return System.Text.RegularExpressions.Regex.IsMatch(eventsXml, @"Name\s*=\s*['""]TargetState['""]\s*>\s*5\s*<");
        }

        /// <summary>The query for those events since <paramref name="sinceUtc"/>, newest first.</summary>
        public static string HibernateQueryArguments(DateTime sinceUtc) =>
            "qe System /q:\"*[System[Provider[@Name='Microsoft-Windows-Kernel-Power'] and (EventID=42) and TimeCreated[@SystemTime>='"
            + sinceUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture)
            + "']]]\" /f:xml /c:8 /rd:true";

        /// <summary>
        /// The screen was off but the device wasn't asleep (a display timeout during a download, download mode's dark
        /// screen): Scarlett's once-a-minute beat kept coming. In standby Scarlett is frozen and at most a late beat or
        /// two get through, so a few beats over a long sleep still count as asleep.
        /// </summary>
        public static bool WasAwake(int beats, double minutes) => beats >= 3 && beats >= minutes / 2;
    }
}
