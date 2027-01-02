using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Scarlett.Surfaces;
using Scarlett.Models;
using Scarlett.Services;
using System;
using System.Threading.Tasks;
using Scarlett.Theming;

namespace Scarlett.Pages
{
    // The blurred wash of the focused game's art behind the screens of shelves (Game Pass and the Store).
    public sealed partial class ShellPage
    {
        private void InitAmbient()
        {
            AmbientBackdrop.OpacityTransition = new ScalarTransition { Duration = Motion.Slow };
            if (!LiquidGlass.Enabled) return;
            foreach (var button in new[] { OptionsButton, PresetButton, LibRailIndicator, StoreSearchFrame, HeroSourcePill, DownloadIndicator, GpBack })
                if (button.Background != null) button.Background = LiquidGlass.Film(button.Background, true);
        }

        private void StyleGlassHeader()
        {
            if (!LiquidGlass.Enabled) return;
            const double height = 56;
            HeaderProfile.VerticalAlignment = VerticalAlignment.Center;
            HeaderTabs.Height = HeaderSettings.Height = DownloadIndicator.Height = height;
            HeaderTabs.VerticalAlignment = HeaderSettings.VerticalAlignment = VerticalAlignment.Center;
            HeaderTabs.CornerRadius = HeaderSettings.CornerRadius = DownloadIndicator.CornerRadius = new CornerRadius(height / 2);
            HeaderTabs.Background = LiquidGlass.Frost(Palette.Paint(Palette.Surface), header: true);
            HeaderTabs.BorderBrush = LiquidGlass.Edge(Palette.FocusRingBrush);
            HeaderTabs.BorderThickness = new Thickness(1);
            // 56 minus two 1px borders and 5px insets gives a 44px touch target.
            // Each button reserves 6px above and below its icon for the active dot.
            HeaderTabs.Padding = new Thickness(14, 5, 14, 5);
            HeaderSettings.Width = double.NaN;
            HeaderSettings.Padding = new Thickness(16, 0, 16, 0);
            HeaderSettings.Background = LiquidGlass.Frost(Palette.Paint(Palette.Surface), header: true);
            _glassActionEdge = LiquidGlass.Edge(Palette.FocusRingBrush);
            HeaderSettings.BorderBrush = _glassActionEdge;
            HeaderSettings.BorderThickness = new Thickness(1);
            HeaderPower.Visibility = Visibility.Collapsed;
        }

        private Game? _glassGame;
        private int _glassGeneration;
        private async Task FollowCover(Game game, int generation)
        {
            try
            {
                await Task.Delay(160);
                if (generation != _glassGeneration || !LauncherIsActive) return;
                var file = await LibraryFeed.CoverArtAsync(game);
                if (generation == _glassGeneration && LauncherIsActive) AmbientBackdrop.Show(file);
            }
            catch (Exception e) { DebugLogger.Log("[Glass] cover: " + e.Message); }
        }

        private void UpdateAmbient()
        {
            var shelves = ShowingTab as IShelfSurface;
            if (LiquidGlass.Enabled)
            {
                bool home = ShowingTab == _homeSurface;
                AmbientBackdrop.Opacity = home ? 0.46 : 0.92;
                Game? game = home ? _homeSurface?.HeroGame : ShowingTab == _librarySurface ? _librarySurface?.OptionsItem as Game : null;
                if (!ReferenceEquals(game, _glassGame))
                {
                    _glassGame = game;
                    int generation = ++_glassGeneration;
                    if (game != null && LauncherIsActive) _ = FollowCover(game, generation);
                }
                if (shelves != null) AmbientBackdrop.Show(shelves.AmbientArt);
                return;
            }
            double opacity = shelves != null ? 1 : 0;
            if (AmbientBackdrop.Opacity != opacity) AmbientBackdrop.Opacity = opacity;
            if (shelves != null) AmbientBackdrop.Show(shelves.AmbientArt);
        }
    }
}
