using Microsoft.UI.Dispatching;
using Scarlett.Services;
using System;
using Windows.UI.ViewManagement;

namespace Scarlett.Theming
{
    /// <summary>
    /// The accent and highlight choices (Settings → System → Colors, and the Colors page of the update screen and setup):
    /// applies the saved ones at launch, follows Windows' accent while that is the choice, and saves new ones. Every change
    /// raises <see cref="Palette.Changed"/> on the UI thread, which the shared brushes (TokenResources) and anything that
    /// keeps its own copy of a color listen to.
    /// </summary>
    internal static class Appearance
    {
        private static DispatcherQueue? _ui;
        // Kept alive: ColorValuesChanged stops when the UISettings is collected.
        private static UISettings? _windows;

        /// <summary>At launch, on the UI thread, before any window is built.</summary>
        internal static void Start()
        {
            _ui = DispatcherQueue.GetForCurrentThread();
            StudioStore.Load();
            Apply();
            try
            {
                _windows = new UISettings();
                // Raised on a background thread, also for changes that aren't the accent; ApplyChoices only raises
                // Palette.Changed when a color really changed.
                _windows.ColorValuesChanged += (_, _) => _ui?.TryEnqueue(Apply);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Appearance] can't follow Windows' accent: {ex.Message}");
            }
        }

        /// <summary>The saved choices.</summary>
        internal static string Accent => SettingsStore.Data.AccentColor ?? Palette.WindowsAccentChoice;
        internal static string Highlight => SettingsStore.Data.HighlightColor ?? Palette.WhiteHighlight;

        /// <summary>Saves a new choice and shows it everywhere. Null keeps that one as it is.</summary>
        internal static void Choose(string? accent = null, string? highlight = null)
        {
            var d = SettingsStore.Data;
            if (accent != null) d.AccentColor = accent;
            if (highlight != null) d.HighlightColor = highlight;
            SettingsStore.Save();
            DebugLogger.Log($"[Appearance] accent {Accent}, highlight {Highlight}");
            Apply();
        }

        /// <summary>
        /// Shows a choice everywhere without saving it: the update screen and setup preview a color as it is selected, and
        /// save only when they finish. <see cref="Apply"/> puts the saved choices back.
        /// </summary>
        internal static void Preview(string? accent, string? highlight) =>
            Palette.ApplyChoices(accent ?? Accent, highlight ?? Highlight);

        /// <summary>Shows the saved choices.</summary>
        private static StudioProfile? _draft;

        internal static void PreviewStudio(StudioProfile? profile)
        {
            _draft = profile;
            Apply();
        }

        internal static StudioProfile? Studio => _draft ?? StudioStore.Current.Active;

        internal static void Apply()
        {
            bool animations = true;
            try { animations = _windows?.AnimationsEnabled ?? new UISettings().AnimationsEnabled; }
            catch { /* Keep the selected profile on systems without UISettings. */ }
            Motion.Scale = animations ? (Studio?.MotionPercent ?? 100) / 100d : 0;
            Microsoft.UI.Xaml.ElementSoundPlayer.Volume = (Studio?.SoundVolume ?? 100) / 100d;
            Palette.Resolve(Accent, Highlight, out var accent, out var muted, out var dim, out var focus);
            Palette.ApplyStudio(Studio, accent, muted, dim, focus);
        }
    }
}
