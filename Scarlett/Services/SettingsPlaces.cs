namespace Scarlett.Services
{
    /// <summary>
    /// Where a setting is in Settings, for the hints that send people there ("Settings → Quick Resume"). Some places
    /// depend on the layout Settings is shown in (ScarlettSettingsData.SettingsLayout). Free of WinUI so it can be
    /// tested on its own; the names are resource keys, translated by the caller.
    /// </summary>
    internal static class SettingsPlaces
    {
        /// <summary>The saved value for the tile layout. Anything else, or nothing saved, is the sidebar (the default).</summary>
        internal const string HubLayout = "hub";
        /// <summary>The saved value for the sidebar layout.</summary>
        internal const string RailLayout = "rail";

        internal static bool IsHub(string? layout) => layout == HubLayout;

        /// <summary>The value saved for a layout choice: the tiles (<paramref name="hub"/>) or the sidebar.</summary>
        internal static string Layout(bool hub) => hub ? HubLayout : RailLayout;

        /// <summary>
        /// The category the Sleep rows (Enhanced sleep, Download mode, Sleep animation) are in: a tile of their own in
        /// the tile layout, a section of Quick Resume in the sidebar (ShellPage.HubCategories, RailCategories).
        /// </summary>
        internal static string SleepCategoryKey(string? layout) => IsHub(layout) ? "Sleep" : "QuickResume";

        /// <summary>Names already translated, joined as the hints write a place: "Settings → Quick Resume".</summary>
        internal static string Path(params string[] names) => string.Join(" → ", names);
    }
}
