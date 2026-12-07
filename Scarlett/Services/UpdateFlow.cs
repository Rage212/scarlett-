using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services
{
    /// <summary>
    /// Decides whether Scarlett was updated since it last ran and which new-feature steps are still to show.
    /// Free of WinUI so it can be tested on its own.
    /// </summary>
    internal static class UpdateFlow
    {
        /// <summary>The last release that did not record which version was last seen: settings without a value were written by it or an older one.</summary>
        internal static readonly Version Baseline = new(0, 1, 9);

        /// <summary>The version the user last saw: the saved one, or Baseline when nothing (or something unreadable) is saved.</summary>
        internal static Version LastSeen(string? saved) =>
            Version.TryParse(saved?.Trim(), out var version) ? Normalize(version) : Baseline;

        /// <summary>True when the installed version is newer than the last one seen.</summary>
        internal static bool IsUpdate(string? saved, Version installed) => Normalize(installed) > LastSeen(saved);

        /// <summary>How a version is saved and shown: "0.1.10" (major.minor.build).</summary>
        internal static string Format(Version version) => $"{version.Major}.{version.Minor}.{Math.Max(version.Build, 0)}";

        /// <summary>The ids from <paramref name="catalogue"/> that are not in <paramref name="seen"/>, in catalogue order. <paramref name="seen"/> may be null.</summary>
        internal static IReadOnlyList<string> Pending(IEnumerable<string> catalogue, IEnumerable<string>? seen)
        {
            var done = new HashSet<string>(seen ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
            return catalogue.Where(id => !done.Contains(id)).ToList();
        }

        /// <summary>Three parts, so 0.1.10.0 and 0.1.10 compare equal.</summary>
        private static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));
    }

    /// <summary>
    /// The ids of the new-feature steps (FeatureSteps.Catalogue). Each is saved in SeenUpdateSteps once offered, so an
    /// id is never renamed or reused. Free of WinUI so the tests can hold them to that.
    /// </summary>
    internal static class FeatureStepIds
    {
        // 0.2.0
        internal const string EnhancedSleep = "enhanced-sleep", SleepAnimation = "sleep-animation", HoldShortcuts = "hold-shortcuts",
            EmulatedGames = "emulated-games", SettingsLayout = "settings-layout", Discord = "discord", Hibernate = "hibernate";
    }
}
