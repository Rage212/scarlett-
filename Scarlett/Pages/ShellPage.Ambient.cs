using Microsoft.UI.Xaml;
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
            const double headerHeight = 44;
            HeaderProfile.Width = headerHeight;
            DownloadIndicator.Height = headerHeight;
            DownloadIndicator.CornerRadius = new CornerRadius(headerHeight / 2);
            foreach (var band in new[] { HeaderTabs, HeaderProfile, BatteryPanel })
            {
                band.Background = LiquidGlass.Frost(Palette.Paint(Palette.Surface), header: true);
                band.Height = headerHeight;
                band.VerticalAlignment = VerticalAlignment.Center;
                band.SizeChanged += (_, e) =>
                {
                    var size = e.NewSize;
                    double radius = Math.Min(size.Width, size.Height) * .5;
                    if (radius > 0 && band.CornerRadius.TopLeft != radius)
                        band.CornerRadius = new CornerRadius(radius);
                };
                band.CornerRadius = new CornerRadius(headerHeight / 2);
                band.BorderBrush = LiquidGlass.Edge(Palette.FocusRingBrush);
                band.BorderThickness = new Thickness(1);
                band.Padding = band == HeaderProfile ? new Thickness(5) : new Thickness(14, 5, 14, 5);
            }
            _glassActionEdge = LiquidGlass.Edge(Palette.FocusRingBrush);
            foreach (var action in new[] { HeaderSettings, HeaderPower })
            {
                action.Width = action.Height = headerHeight;
                action.VerticalAlignment = VerticalAlignment.Center;
                action.CornerRadius = new CornerRadius(headerHeight / 2);
                action.Background = LiquidGlass.Frost(Palette.Paint(Palette.Surface), header: true);
                action.BorderBrush = _glassActionEdge;
                action.BorderThickness = new Thickness(1);
            }
            foreach (var button in new[] { OptionsButton, PresetButton, LibRailIndicator, StoreSearchFrame, HeroSourcePill, DownloadIndicator, GpBack })
                if (button.Background != null) button.Background = LiquidGlass.Film(button.Background, true);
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
