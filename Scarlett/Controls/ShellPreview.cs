using Scarlett.Services;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Scarlett.Models;
using Scarlett.Services.Library;
using System;
using System.Collections.Generic;

namespace Scarlett.Controls
{
    /// <summary>Illustrates Scarlett's Home layouts and in-game menu with one sample game.</summary>
    internal static class ShellPreview
    {
        private const double Width = 540, Height = 304;
        private const string GameName = "Trailbound";
        internal static readonly Uri SampleGameArt = new("ms-appx:///Assets/Onboarding/Trailbound.jpg");
        private static readonly SolidColorBrush Surface = Color(255, 24, 33, 30);
        private static readonly SolidColorBrush Stroke = Color(100, 203, 224, 213);
        private static readonly SolidColorBrush Muted = Color(255, 196, 209, 201);
        private static readonly SolidColorBrush Green = Color(255, 132, 224, 140);
        private static readonly SolidColorBrush Ink = Color(255, 12, 27, 15);

        internal static Viewbox Home(string layout, HomeTheme theme, bool gamePass = true, bool store = true, bool friends = true)
        {
            var frame = Frame();
            var content = new Grid { Padding = new Thickness(18, 12, 18, 14), RowSpacing = 6 };
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.RowDefinitions.Add(new RowDefinition());
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.Children.Add(HomeTabs(gamePass, store, friends));

            var spotlight = new Grid { VerticalAlignment = VerticalAlignment.Center };
            var hero = new StackPanel { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Left };
            hero.Children.Add(Label(GameName, 31, bold: true));
            hero.Children.Add(Label(L10n.Get("SuspendedQuickResume"), 13, Muted));
            hero.Children.Add(Chip(L10n.Get("Resume"), Green, Ink));
            spotlight.Children.Add(hero);
            if (layout == "dock")
            {
                var panel = new StackPanel { Spacing = 5, HorizontalAlignment = HorizontalAlignment.Right };
                panel.Children.Add(Label(L10n.Get("QuickResume"), 12, Muted, true));
                panel.Children.Add(GameCard(139, 66, GameName, L10n.Get("Suspended")));
                spotlight.Children.Add(panel);
            }
            Grid.SetRow(spotlight, 1);
            content.Children.Add(spotlight);

            if (layout != "row" && layout != "dock")
            {
                var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9 };
                strip.Children.Add(Chip(L10n.Get("QuickResume"), Surface));
                strip.Children.Add(Chip(L10n.Format("0DotSuspended", GameName), Green, Ink));
                Grid.SetRow(strip, 2);
                content.Children.Add(strip);
            }

            // Jump back in. In the Row layout, suspended games lead the row as their own labelled group, set apart by a gap
            // and a divider, the way Home draws it.
            bool row = layout == "row";
            bool wide = theme.RestingArt == ArtKind.Landscape;
            double cardHeight = theme.RestingArt switch { ArtKind.Cover => 70, ArtKind.Landscape when row => 52, _ => 59 };
            double restWidth = cardHeight * ArtworkService.TileAspect(theme.RestingArt);
            double focusHeight = theme.FocusedArt == ArtKind.Landscape ? (wide ? cardHeight : 59) : 88;
            double focusWidth = focusHeight * ArtworkService.TileAspect(theme.FocusedArt);
            var recent = new StackPanel { Spacing = 5 };
            recent.Children.Add(Label(L10n.Get("JumpBackIn"), 13, Muted, true));
            var cards = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, VerticalAlignment = VerticalAlignment.Bottom };
            cards.Children.Add(GameCard(row ? restWidth : focusWidth, row ? cardHeight : focusHeight, "Night Circuit", fill: Color(255, 58, 60, 109)));
            cards.Children.Add(GameCard(restWidth, cardHeight, "Fablewood", fill: Color(255, 58, 90, 72)));
            cards.Children.Add(GameCard(restWidth, cardHeight, "Red Dunes", fill: Color(255, 111, 63, 53)));
            if (!wide) cards.Children.Add(GameCard(restWidth, cardHeight, "Skyline", fill: Color(255, 70, 58, 100)));
            recent.Children.Add(cards);

            FrameworkElement shelf = recent;
            if (row)
            {
                var suspended = new StackPanel { Spacing = 5 };
                suspended.Children.Add(Label(L10n.Get("QuickResume"), 13, Green, true));
                suspended.Children.Add(GameCard(focusWidth, focusHeight, GameName, L10n.Get("Suspended")));
                var groups = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
                recent.VerticalAlignment = VerticalAlignment.Bottom;
                groups.Children.Add(suspended);
                groups.Children.Add(new Border { Width = 1.5, Background = Stroke, Margin = new Thickness(0, 4, 0, 4) });
                groups.Children.Add(recent);
                shelf = groups;
            }
            Grid.SetRow(shelf, 3);
            content.Children.Add(shelf);
            frame.Children.Add(content);
            string placement = L10n.Get(layout switch { "dock" => "BesideTheGameArt", "row" => "AtTheStartOfTheRowBeforeJumpBackIn", _ => "AboveJumpBackIn" });
            return Preview(frame, L10n.Format("HomePreviewWithASuspendedGame0", placement));
        }

        internal static Viewbox GameMenu(IReadOnlyList<string> tabs)
        {
            var frame = Frame();
            var content = new Grid { Padding = new Thickness(18, 12, 18, 14), RowSpacing = 10 };
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.RowDefinitions.Add(new RowDefinition());
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.Children.Add(TabBar(tabs));

            var hero = new StackPanel { Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            hero.Children.Add(Label(GameName, 32, bold: true));
            var info = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            info.Children.Add(Chip(L10n.Get("Paused"), Surface));
            info.Children.Add(Chip(L10n.Get("LTPerformance17WRT"), Surface));
            hero.Children.Add(info);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            actions.Children.Add(Chip(L10n.Get("AResume"), Green, Ink));
            foreach (string action in new[] { L10n.Get("Home"), L10n.Get("Suspend"), L10n.Get("CloseGame"), L10n.Get("More") })
                actions.Children.Add(Chip(action, Surface));
            hero.Children.Add(actions);
            Grid.SetRow(hero, 1);
            content.Children.Add(hero);

            var shelf = new StackPanel { Spacing = 5 };
            shelf.Children.Add(Label(L10n.Get("SwitchTo"), 13, Muted, true));
            var cards = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            cards.Children.Add(GameCard(140, 66, "Fablewood", L10n.Get("Suspended"), Color(255, 56, 83, 66)));
            cards.Children.Add(GameCard(102, 66, L10n.Get("Home"), fill: Surface));
            shelf.Children.Add(cards);
            Grid.SetRow(shelf, 2);
            content.Children.Add(shelf);
            frame.Children.Add(content);
            return Preview(frame, L10n.Get("InGameMenuPreviewShowingResumeSuspend"));
        }

        internal static Viewbox QuickResumeRow(bool suspended)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9 };
            if (suspended)
                row.Children.Add(GameCard(170, 94, GameName, L10n.Get("Suspended")));
            row.Children.Add(GameCard(134, 94, "Night Circuit", fill: Color(255, 58, 60, 109)));
            row.Children.Add(GameCard(134, 94, "Fablewood", fill: Color(255, 58, 90, 72)));
            row.Children.Add(GameCard(134, 94, "Red Dunes", fill: Color(255, 111, 63, 53)));
            return Preview(row, L10n.Get(suspended ? "GameRowWithASuspendedGameAtTheFront" : "GameRowWithRecentGames"));
        }

        internal static FrameworkElement Navigation(bool gamePass, bool store, bool friends = true)
        {
            var preview = new Border
            {
                Background = Surface, BorderBrush = Stroke, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 10, 12, 10),
                Child = new Viewbox { Child = HomeTabs(gamePass, store, friends), StretchDirection = StretchDirection.DownOnly },
            };
            AutomationProperties.SetName(preview, string.Join(", ", VisibleTabs(gamePass, store, friends)));
            return preview;
        }

        internal static FrameworkElement Device(FrameworkElement photo, double padding = 12)
        {
            var backdrop = new LinearGradientBrush { StartPoint = new(0, 0), EndPoint = new(1, 1) };
            backdrop.GradientStops.Add(new GradientStop { Color = Colors.Transparent, Offset = 0 });
            backdrop.GradientStops.Add(new GradientStop { Color = Color(130, 116, 144, 130).Color, Offset = 0.55 });
            backdrop.GradientStops.Add(new GradientStop { Color = Colors.Transparent, Offset = 1 });
            return new Border { Background = backdrop, CornerRadius = new CornerRadius(14), Padding = new Thickness(padding), Child = photo };
        }

        internal static FrameworkElement Artwork()
        {
            var root = new Grid { ColumnSpacing = 12 };
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            root.ColumnDefinitions.Add(new ColumnDefinition());
            var cover = GameCard(130, 198, GameName);
            root.Children.Add(cover);
            var details = new StackPanel { Spacing = 9, VerticalAlignment = VerticalAlignment.Center };
            details.Children.Add(GameCard(290, 130, "", L10n.Get("Banner")));
            details.Children.Add(new Border
            {
                Background = Surface, BorderBrush = Stroke, BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 8, 12, 8), CornerRadius = new CornerRadius(7),
                Child = Label(GameName, 24, bold: true),
            });
            Grid.SetColumn(details, 1);
            root.Children.Add(details);
            return Preview(root, L10n.Get("CommunityArtworkPreview"));
        }

        private static IEnumerable<string> VisibleTabs(bool gamePass, bool store, bool friends)
        {
            yield return L10n.Get("Home");
            yield return L10n.Get("Library");
            if (gamePass) yield return L10n.Get("GamePass");
            if (store) yield return L10n.Get("Store");
            if (friends) yield return L10n.Get("Friends");
        }

        private static StackPanel HomeTabs(bool gamePass, bool store, bool friends) => TabBar(VisibleTabs(gamePass, store, friends));

        private static StackPanel TabBar(IEnumerable<string> names)
        {
            var tabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center };
            tabs.Children.Add(PadPanel.Glyph("LB"));
            bool current = true;
            foreach (string name in names)
            {
                var tab = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
                tab.Children.Add(Label(name, 14, current ? null : Muted, current));
                if (current)
                    tab.Children.Add(new Border { Background = Green, Width = 18, Height = 2, CornerRadius = new CornerRadius(1) });
                current = false;
                tabs.Children.Add(tab);
            }
            tabs.Children.Add(PadPanel.Glyph("RB"));
            return tabs;
        }

        private static Grid Frame()
        {
            var frame = new Grid
            {
                Width = Width, Height = Height, CornerRadius = new CornerRadius(12),
                Background = Surface, BorderBrush = Stroke, BorderThickness = new Thickness(1),
            };
            frame.Children.Add(new Border { Background = Art(), CornerRadius = new CornerRadius(11) });
            var scrim = new LinearGradientBrush { StartPoint = new(0, 1), EndPoint = new(1, 0) };
            scrim.GradientStops.Add(new GradientStop { Color = Color(247, 9, 15, 13).Color, Offset = 0 });
            scrim.GradientStops.Add(new GradientStop { Color = Color(176, 9, 15, 13).Color, Offset = 0.58 });
            scrim.GradientStops.Add(new GradientStop { Color = Color(105, 9, 15, 13).Color, Offset = 1 });
            frame.Children.Add(new Border { Background = scrim, CornerRadius = new CornerRadius(11) });
            return frame;
        }

        private static Viewbox Preview(FrameworkElement content, string label)
        {
            var preview = new Viewbox { Child = content, StretchDirection = StretchDirection.DownOnly, IsHitTestVisible = false };
            AutomationProperties.SetName(preview, label);
            return preview;
        }

        private static ImageBrush Art() => new() { ImageSource = new BitmapImage(SampleGameArt), Stretch = Stretch.UniformToFill };

        private static Border Chip(string label, Brush background, Brush? foreground = null) => new()
        {
            Child = Label(label, 12, foreground, true), Background = background, Padding = new Thickness(9, 6, 9, 6),
            CornerRadius = new CornerRadius(6), HorizontalAlignment = HorizontalAlignment.Left,
        };

        private static Border GameCard(double width, double height, string title, string? tag = null, Brush? fill = null)
        {
            var content = new Grid();
            var shade = new LinearGradientBrush { StartPoint = new(0, 1), EndPoint = new(0, 0) };
            shade.GradientStops.Add(new GradientStop { Color = Color(220, 0, 0, 0).Color, Offset = 0 });
            shade.GradientStops.Add(new GradientStop { Color = Colors.Transparent, Offset = 1 });
            content.Children.Add(new Border { Background = shade, CornerRadius = new CornerRadius(7) });
            if (tag != null)
            {
                var badge = Chip(tag, Surface);
                badge.VerticalAlignment = VerticalAlignment.Top;
                badge.Margin = new Thickness(5);
                content.Children.Add(badge);
            }
            var name = Label(title, 12, bold: true);
            name.VerticalAlignment = VerticalAlignment.Bottom;
            name.Margin = new Thickness(7, 0, 7, 5);
            content.Children.Add(name);
            return new Border
            {
                Width = width, Height = height, CornerRadius = new CornerRadius(7),
                BorderBrush = Stroke, BorderThickness = new Thickness(1), Background = fill ?? Art(), Child = content,
            };
        }

        private static TextBlock Label(string text, double size, Brush? color = null, bool bold = false) => new()
        {
            Text = text, FontSize = size, Foreground = color ?? new SolidColorBrush(Colors.White),
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis,
        };

        private static SolidColorBrush Color(byte alpha, byte red, byte green, byte blue) => new(ColorHelper.FromArgb(alpha, red, green, blue));
    }
}
