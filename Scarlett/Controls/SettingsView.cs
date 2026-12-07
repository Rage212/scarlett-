using Scarlett.Models;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Services;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Controls
{
    internal sealed class SettingsView : Grid
    {
        internal sealed record Category(string Name, string Glyph, IReadOnlyList<PadRow> Rows);

        private sealed record Page(string Name, PadPanel Panel, string? Detail, bool Wide)
        {
            public double ScrollOffset { get; set; }
        }

        private static readonly SolidColorBrush Surface = Appearance.Brush(ThemeRole.Panel, 0xFF1A1D1B);
        private static readonly SolidColorBrush Divider = Brush(44, 49, 45);
        private readonly PadList _rail = new();
        private readonly Grid _pages = new();
        private readonly TextBlock _breadcrumb = new()
        {
            FontSize = 21,
            FontWeight = FontWeights.SemiBold,
            MaxLines = 2,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(12, 0, 0, 12),
        };
        private readonly StackPanel _preview = new() { Spacing = 12 };
        private readonly Border _previewPane;
        private readonly Border _railPane;
        private readonly Grid _menuPane;
        private readonly bool _retro;
        private static SolidColorBrush RetroInk => Brush(28, 41, 39);
        private readonly ColumnDefinition _previewColumn = new() { Width = new GridLength(0.9, GridUnitType.Star) };
        private readonly PadPanel _host;
        private readonly Page[] _categories;
        private readonly List<Page> _history = new();
        private bool _onRail = true;
        private bool _editingValue;

        public PadPanel ActivePage => _history[^1].Panel;
        private bool CanEditValue => ActivePage.List.Current is { Adjust: not null, Invoke: null };

        public SettingsView(PadPanel host, IReadOnlyList<Category> categories, bool retro = false)
        {
            _host = host;
            _retro = retro;
            if (retro) { _rail.SetRetroStyle(); _breadcrumb.Foreground = RetroInk; _breadcrumb.FontSize = 19; }
            _categories = categories.Select(category =>
            {
                var panel = new PadPanel(PanelSide.Full, "", category.Name, settingsRows: true);
                if (retro) panel.List.SetRetroStyle();
                panel.List.SetRows(category.Rows);
                panel.Embed();
                return new Page(category.Name, panel, null, false);
            }).ToArray();

            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(198) });
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });
            ColumnDefinitions.Add(_previewColumn);
            ColumnSpacing = 18;

            var rail = _railPane = new Border
            {
                BorderBrush = retro ? null : Divider,
                BorderThickness = retro ? new Thickness(0) : new Thickness(0, 0, 1, 0),
                Padding = new Thickness(0, 0, 12, 0),
                Child = _rail,
            };
            Children.Add(rail);

            var menu = _menuPane = new Grid();
            menu.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            menu.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            menu.Children.Add(_breadcrumb);
            SetRow(_pages, 1);
            menu.Children.Add(_pages);
            SetColumn(menu, 1);
            Children.Add(menu);

            _previewPane = new Border
            {
                Background = retro ? new SolidColorBrush(ColorHelper.FromArgb(25, 255, 255, 255)) : Surface,
                BorderBrush = retro ? new SolidColorBrush(ColorHelper.FromArgb(90, 35, 54, 51)) : null,
                BorderThickness = retro ? new Thickness(1) : new Thickness(0),
                Padding = new Thickness(retro ? 14 : 20),
                CornerRadius = new CornerRadius(retro ? 5 : 10),
                IsHitTestVisible = false,
                Child = new ScrollViewer
                {
                    Content = _preview,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
                    HorizontalScrollMode = ScrollMode.Disabled,
                },
            };
            SetColumn(_previewPane, 2);
            Children.Add(_previewPane);

            _rail.SetRows(categories.Select(category => new PadRow { Label = category.Name, Glyph = category.Glyph }));
            _rail.Updated += SelectCategory;
            _rail.RowTapped += () =>
            {
                if (_history.Count == 1) SetRailFocus(true);
            };
            ShowPage(_categories[0]);
        }

        public bool EmbeddedNavigation { get; set; }

        public bool Handle(PadButton button)
        {
            if (button is PadButton.LB or PadButton.RB)
            {
                int step = button == PadButton.LB ? -1 : 1;
                _rail.Select((_rail.Index + step + _categories.Length) % _categories.Length);
                return true;
            }

            // pages with their own controls (like the key picker) get the D-pad first
            if (!_onRail && !_editingValue && _history.Count > 1 && ActivePage.ExtraInput?.Invoke(button) == true) return true;

            if (_editingValue)
            {
                if (button is PadButton.A or PadButton.B) SetValueEditing(false);
                else if (button is PadButton.Left or PadButton.Right) ActivePage.Handle(button);
                return true;
            }

            if (button == PadButton.B || (button == PadButton.Left && !_onRail))
            {
                if (_history.Count > 1) ActivePage.Back?.Invoke();
                else if (!_onRail) SetRailFocus(true);
                else return false;
                return true;
            }

            if (!_onRail)
            {
                if (button == PadButton.A && CanEditValue)
                {
                    SetValueEditing(true);
                    return true;
                }
                if (button == PadButton.Right) return true;
                return ActivePage.Handle(button);
            }
            if (button is PadButton.A or PadButton.Right)
            {
                SetRailFocus(false);
                return true;
            }
            return _rail.Handle(button);
        }

        public void Push(PadPanel panel, string name, string? detail = null, bool wide = false)
        {
            RememberPage();
            if (_retro) panel.List.SetRetroStyle();
            panel.Embed();
            ShowPage(new Page(name, panel, detail, wide));
            UiSound.Play(ElementSoundKind.Show);
        }

        public void Back()
        {
            if (_history.Count <= 1) return;
            var closed = _history[^1];
            HidePage(closed);
            _history.RemoveAt(_history.Count - 1);
            closed.Panel.Hide();
            DisplayPage(_history[^1]);
            UiSound.Play(ElementSoundKind.Hide);
        }

        public void Refresh() => ActivePage.List.RefreshValues();

        internal void ReplaceCategoryRows(string name, IReadOnlyList<PadRow> rows)
        {
            var list = Array.Find(_categories, page => page.Name == name)?.Panel.List;
            list?.SetRows(rows, list.Index);
        }

        private void SelectCategory()
        {
            if (_rail.Index < 0 || _history[0] == _categories[_rail.Index]) return;
            SetValueEditing(false);
            RememberPage();
            foreach (var page in _history.Skip(1)) page.Panel.Hide();
            _history.Clear();
            ShowPage(_categories[_rail.Index]);
        }

        private void RememberPage()
        {
            var page = _history[^1];
            page.ScrollOffset = page.Panel.List.ScrollOffset;
            HidePage(page);
        }

        private void HidePage(Page page)
        {
            page.Panel.List.Updated -= UpdatePreview;
            page.Panel.List.RowTapped -= FocusMenu;
            page.Panel.Visibility = Visibility.Collapsed;
            _pages.Children.Remove(page.Panel);
        }

        private void ShowPage(Page page)
        {
            _history.Add(page);
            DisplayPage(page);
        }

        private void DisplayPage(Page page)
        {
            page.Panel.Visibility = Visibility.Visible;
            _pages.Children.Add(page.Panel);
            page.Panel.List.Updated += UpdatePreview;
            page.Panel.List.RowTapped += FocusMenu;
            _breadcrumb.Text = string.Join("  ›  ", _history.Select(p => p.Name));
            _previewColumn.Width = page.Wide ? new GridLength(0) : new GridLength(0.9, GridUnitType.Star);
            _previewPane.Visibility = page.Wide ? Visibility.Collapsed : Visibility.Visible;
            SetRailFocus(_onRail);
            page.Panel.List.RefreshValues();
            page.Panel.List.RestoreScroll(page.ScrollOffset);
        }

        private void FocusMenu()
        {
            SetValueEditing(false);
            SetRailFocus(false);
        }

        private void SetValueEditing(bool editing)
        {
            if (_editingValue == editing) return;
            _editingValue = editing;
            ActivePage.List.SetValueEditing(editing);
            ActivePage.List.SetHighlight(true);
        }

        private void SetRailFocus(bool value)
        {
            _onRail = value;
            if (_retro)
            {
                ColumnDefinitions[0].Width = value ? new GridLength(1.15, GridUnitType.Star) : new GridLength(0);
                ColumnDefinitions[1].Width = value ? new GridLength(0) : new GridLength(1.15, GridUnitType.Star);
                _railPane.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
                _menuPane.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
                _previewPane.Visibility = !value && _history[^1].Wide ? Visibility.Collapsed : Visibility.Visible;
                _previewColumn.Width = _previewPane.Visibility == Visibility.Visible ? new GridLength(.9, GridUnitType.Star) : new GridLength(0);
            }
            _rail.SetHighlight(value, rail: true);
            ActivePage.List.SetHighlight(!value);
            UpdateHints();
        }

        private void UpdateHints()
        {
            if (_editingValue) _host.SetHints(("←→", "Change value"), ("A / B", "Done"));
            else if (!_onRail && ActivePage.SettingsHints is { } hints) _host.SetHints(hints);
            else if (_onRail) _host.SetHints(("↑↓", "Move"), (EmbeddedNavigation ? "↑↓" : "LB / RB", EmbeddedNavigation ? "Move" : "Switch category"), ("A", L10n.Get("OpenCategory")), ("B", EmbeddedNavigation ? L10n.Get("Home") : L10n.Get("CloseSettings")));
            else if (_history.Count == 1)
                _host.SetHints((EmbeddedNavigation ? "↑↓" : "LB / RB", EmbeddedNavigation ? "Move" : "Switch category"), ("A", CanEditValue ? "Edit value" : "Select"), ("← / B", "Back to categories"));
            else if (ActivePage.List.Visibility == Visibility.Collapsed)
                _host.SetHints((EmbeddedNavigation ? "↑↓" : "LB / RB", EmbeddedNavigation ? "Move" : "Switch category"), ("B", L10n.Get("Back")));
            else _host.SetHints((EmbeddedNavigation ? "↑↓" : "LB / RB", EmbeddedNavigation ? "Move" : "Switch category"), ("A", L10n.Get("Select")), ("← / B", "Back"));
        }

        private void UpdatePreview()
        {
            UpdateHints();
            var page = _history[^1];
            if (page.Wide) return;
            var row = page.Panel.List.Current;
            _preview.Children.Clear();
            _preview.Children.Add(Text(page.Name, 14, dim: true));
            if (row != null) _preview.Children.Add(Text(row.Label, 21));

            var detail = row?.PreviewDetail ?? row?.Detail ?? page.Detail;
            if (!string.IsNullOrWhiteSpace(detail)) _preview.Children.Add(Text(detail, 16, dim: true));

            if (row?.Preview != null) _preview.Children.Add(row.Preview());
            else if (page.Panel.Preview != null) _preview.Children.Add(page.Panel.Preview());
            else if (row?.Value?.Invoke() is { Length: > 0 } value) _preview.Children.Add(Text(value, 16));
        }

        private TextBlock Text(string text, double size, bool dim = false, bool dark = false) => new()
        {
            Text = text,
            FontSize = size,
            FontWeight = dim ? FontWeights.Normal : FontWeights.SemiBold,
            Opacity = dim ? 0.75 : 1,
            Foreground = _retro ? RetroInk : dark ? Appearance.ButtonText(0xFF000000) : Appearance.Brush(ThemeRole.Text, 0xFFFFFFFF),
            TextWrapping = TextWrapping.Wrap,
        };

        private static SolidColorBrush Brush(byte r, byte g, byte b) => new(ColorHelper.FromArgb(255, r, g, b));
    }
}
