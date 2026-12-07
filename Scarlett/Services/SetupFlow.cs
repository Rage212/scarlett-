using System.Collections.Generic;

namespace Scarlett.Services
{
    /// <summary>
    /// The order of first-run setup's pages (OnboardingPage). Free of WinUI so it can be tested on its own.
    /// </summary>
    internal static class SetupFlow
    {
        internal enum Step
        {
            Device, DeviceControl, LivingRoom, HoldShortcuts, QuickResume, EnhancedSleep, Hibernate, SleepAnimation,
            Home, Theme, Pages, SettingsLayout, Updates, SteamGridDb, Accounts, EmulatedGames, Community,
        }

        /// <summary>
        /// What decides which pages setup has. A page that depends on an answer not given yet (or a search still
        /// running) is counted as coming, so the page count only ever shrinks as setup goes on.
        /// </summary>
        internal readonly record struct Facts(
            bool LivingRoom, bool DeviceControl, bool HoldShortcuts, bool EnhancedSleep, bool Hibernate, bool SleepAnimation, bool EmulatedGames);

        /// <summary>
        /// Every page in order. <paramref name="keep"/> (the page on screen) stays in even if its condition stopped
        /// holding while it showed, so it doesn't lose its place.
        /// </summary>
        internal static List<Step> Order(Facts facts, Step? keep = null)
        {
            var steps = new List<Step> { Step.Device };
            void Add(Step step, bool wanted)
            {
                if (wanted || step == keep) steps.Add(step);
            }
            Add(Step.LivingRoom, facts.LivingRoom);
            Add(Step.DeviceControl, !facts.LivingRoom && facts.DeviceControl);
            Add(Step.HoldShortcuts, facts.HoldShortcuts);
            steps.Add(Step.QuickResume);
            Add(Step.EnhancedSleep, facts.EnhancedSleep);
            Add(Step.Hibernate, facts.EnhancedSleep && facts.Hibernate);
            Add(Step.SleepAnimation, facts.EnhancedSleep && facts.SleepAnimation);
            // Settings layout: every device, after the other choices about how Scarlett looks.
            steps.AddRange(new[] { Step.Home, Step.Theme, Step.Pages, Step.SettingsLayout, Step.Updates, Step.SteamGridDb, Step.Accounts });
            Add(Step.EmulatedGames, facts.EmulatedGames);
            steps.Add(Step.Community);
            return steps;
        }

        /// <summary>
        /// The pages left from <paramref name="current"/> to the end, <paramref name="current"/> included, on the longest
        /// of <paramref name="ways"/>: on the Device page both a handheld's and a living-room PC's, as neither is chosen yet.
        /// </summary>
        internal static int Remaining(Step current, params Facts[] ways)
        {
            int most = 0;
            foreach (var facts in ways)
            {
                var order = Order(facts, current);
                most = System.Math.Max(most, order.Count - order.IndexOf(current));
            }
            return most;
        }
    }
}
