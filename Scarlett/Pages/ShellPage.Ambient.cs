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
            const double height = 44;
            void Capsule(StackPanel band, Thickness padding)
            {
                band.Background = LiquidGlass.Frost(Palette.Paint(Palette.Surface), header: true);
                band.Height = height;
                band.VerticalAlignment = VerticalAlignment.Center;
                band.CornerRadius = new CornerRadius(height / 2);
                band.BorderBrush = LiquidGlass.Edge(Palette.FocusRingBrush);
                band.BorderThickness = new Thickness(1);
                band.Padding = padding;
            }

            HeaderProfile.Width = height;
            Capsule(HeaderProfile, new Thickness(5));
            Capsule(HeaderTabs, new Thickness(14, 5, 14, 5));
            // Decorate the rendered stack in place so the layout keeps its own navigation and tap targets.
            // Custom frames can put the clock and actions in unrelated regions.
            var group = BatteryPanel.Parent as StackPanel;
            bool joined = group != null && group.Orientation == Orientation.Horizontal &&
                ClockText.Parent == group && HeaderSettings.Parent == group && HeaderPower.Parent == group &&
                group.Children.Count == (DownloadIndicator.Parent == group ? 5 : 4);
            bool inlineDownloads = joined && DownloadIndicator.Parent == group;
            DownloadIndicator.Height = inlineDownloads ? 34 : height;
            DownloadIndicator.CornerRadius = new CornerRadius(DownloadIndicator.Height / 2);
            BatteryPanel.Spacing = joined ? 8 : 16;
            if (joined && group != null)
            {
                Capsule(group, new Thickness(13, 0, 3, 0));
                group.Spacing = 4;
                BatteryPanel.Background = null;
                BatteryPanel.BorderThickness = new Thickness(0);
                BatteryPanel.Padding = new Thickness(0, 0, 6, 0);
                BatteryPanel.Height = 40;
                BatteryPanel.VerticalAlignment = VerticalAlignment.Center;
                ClockText.Margin = new Thickness(0, 0, 5, 0);
                group.Children.Insert(group.Children.IndexOf(HeaderSettings), new Border
                {
                    Width = 1, Height = 18, VerticalAlignment = VerticalAlignment.Center,
                    Background = Palette.PaintAlpha(Palette.Text, 60), IsHitTestVisible = false
                });
            }
            else Capsule(BatteryPanel, new Thickness(14, 5, 14, 5));

            _glassActionEdge = joined ? NoRing : LiquidGlass.Edge(Palette.FocusRingBrush);
            foreach (var action in new[] { HeaderSettings, HeaderPower })
            {
                action.Width = action.Height = joined ? 40 : height;
                action.VerticalAlignment = VerticalAlignment.Center;
                action.CornerRadius = new CornerRadius(action.Height / 2);
                action.Background = joined ? NoRing : LiquidGlass.Frost(Palette.Paint(Palette.Surface), header: true);
                action.BorderBrush = _glassActionEdge;
                action.BorderThickness = new Thickness(1);
            }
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
