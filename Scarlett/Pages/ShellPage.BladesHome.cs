using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Scarlett.Services;
using System;
using System.Collections.Generic;
using Windows.Foundation;

namespace Scarlett.Pages
{
    public sealed partial class ShellPage
    {
        private Border? _retroHomePanel;
        private StackPanel? _retroHomeList;
        private readonly List<Border> _retroHomeRows = new();

        private void SetRetroHomeVisible(bool visible)
        {
            if (visible && _retroHomePanel == null)
            {
                _retroHomeList = new StackPanel { Spacing = 3 };
                var body = new Grid { RowSpacing = 8 };
                body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                body.RowDefinitions.Add(new RowDefinition());
                body.Children.Add(new TextBlock { Text = "Recently played", FontSize = 21, FontWeight = FontWeights.SemiBold, Foreground = BladeBrush(0xFFF5FFD8) });
                var scroll = new ScrollViewer { Content = _retroHomeList, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollMode = ScrollMode.Disabled };
                Grid.SetRow(scroll, 1);
                body.Children.Add(scroll);
                _retroHomePanel = new Border { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Stretch,
                    Margin = new Thickness(16, 90, 0, 68), Padding = new Thickness(9), CornerRadius = new CornerRadius(6),
                    BorderThickness = new Thickness(1), BorderBrush = BladeBrush(0x805A742F),
                    Background = RetroGloss(BladeBrush(0xFF527E28).Color), Child = body };
                // Put above the normal row, but below the existing hero and controller header.
                HomeView.Children.Add(_retroHomePanel);
            }
            if (_retroHomePanel != null) _retroHomePanel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            RowHost.Visibility = visible ? Visibility.Collapsed : Visibility.Visible;
            if (visible) RebuildRetroHomeList();
            else UpdateJumpLabel();
        }

        private void FitRetroHome(double width, double height)
        {
            if (!SettingsStore.Data.BladesLayout || _retroHomePanel == null) return;
            double listWidth = Math.Max(150, width * .42 - 22);
            _retroHomePanel.Width = listWidth;
            _retroHomePanel.Margin = new Thickness(16, 86, 0, StripVisible && !DockLayout ? 134 : 66);
            HeroPanel.Margin = new Thickness(listWidth + 30, Math.Max(88, height * .18), 0, 0);
            HeroPanel.Width = Math.Max(140, width - listWidth - 52);
            HeroTitle.FontSize = Math.Clamp(width * .035, 24, 40);
            HeroTitle.LineHeight = HeroTitle.FontSize * 1.12;
            HeroTitle.MaxLines = 2;
        }

        private void RebuildRetroHomeList()
        {
            if (_retroHomeList == null || !SettingsStore.Data.BladesLayout) return;
            _retroHomeRows.Clear();
            _retroHomeList.Children.Clear();
            for (int i = 0; i <= _recent.Count; i++)
            {
                int index = i;
                string text = i < _recent.Count ? _recent[i].Name : L10n.Get("FullLibrary");
                var row = new Border { Height = 42, CornerRadius = new CornerRadius(4), Padding = new Thickness(10, 0, 10, 0),
                    BorderThickness = new Thickness(1), BorderBrush = BladeBrush(0x60435B2B),
                    Child = new TextBlock { Text = text, FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = BladeBrush(0xFFF5FFD8),
                        VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis } };
                row.Tapped += (_, _) =>
                {
                    bool already = _homeIndex == index && _zone == Zone.Content;
                    _homeIndex = index;
                    SetZone(Zone.Content);
                    if (already) HomeInput(PadButton.A); else OnHomeFocusChanged();
                };
                _retroHomeRows.Add(row);
                _retroHomeList.Children.Add(row);
            }
            RefreshRetroHomeFocus();
        }

        private void RefreshRetroHomeFocus()
        {
            if (!SettingsStore.Data.BladesLayout || _retroHomeList == null) return;
            for (int i = 0; i < _retroHomeRows.Count; i++)
            {
                bool on = i == _homeIndex && _zone == Zone.Content;
                _retroHomeRows[i].Background = RetroGloss(BladeBrush(on ? 0xFFBDD971 : 0xFF648E38).Color);
                _retroHomeRows[i].BorderBrush = BladeBrush(on ? 0xFFF2FFD5 : 0x60435B2B);
                if (_retroHomeRows[i].Child is TextBlock label) label.Foreground = BladeBrush(on ? 0xFF203710 : 0xFFF5FFD8);
            }
            if (_homeIndex >= 0 && _homeIndex < _retroHomeRows.Count && _zone == Zone.Content && _retroHomeRows[_homeIndex].IsLoaded)
                _retroHomeRows[_homeIndex].StartBringIntoView(new BringIntoViewOptions { AnimationDesired = true, VerticalAlignmentRatio = .35 });
        }
    }
}
