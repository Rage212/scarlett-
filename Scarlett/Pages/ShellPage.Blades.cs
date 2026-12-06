using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Controls;
using Scarlett.Services;
using System;
using System.Linq;
using System.Numerics;
using Windows.Foundation;

namespace Scarlett.Pages
{
    public sealed partial class ShellPage
    {
        private SettingsView? _bladeSettings;
        private readonly Border[] _bladeHeaders = new Border[6];
        private readonly TextBlock[] _bladeTitles = new TextBlock[6];
        private Thickness[]? _classicMargins;
        private bool _bladesApplied;
        private bool _bladeLayoutInitialized;
        private double _bladeContentWidth;
        private TextBlock? _bladeHeading;
        private Brush? _classicBackdrop;
        private int _bladeBackdropTab = -1;
        private static readonly uint[] BladeColors = { 0xFF6DA80B, 0xFF628B12, 0xFF31834B, 0xFFD38620, 0xFF407A9B, 0xFF747E85 };

        private static SolidColorBrush BladeBrush(uint argb) => new(ColorHelper.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));

        private void InitBlades()
        {
            _classicMargins = _views.Select(view => view.Margin).ToArray();
            _classicBackdrop = PlainBackdrop.Background;
            _bladeHeading = new TextBlock
            {
                FontSize = 23, FontWeight = FontWeights.SemiBold, Foreground = BladeBrush(0xFFFFFFFF),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false, TextTrimming = TextTrimming.CharacterEllipsis
            };
            HeaderBar.Children.Add(_bladeHeading);
            foreach (var view in _views.Append(HomeBackdrop))
                view.SizeChanged += (_, _) => UpdateBladeClip(view);
            for (int i = 0; i < _bladeHeaders.Length; i++)
            {
                int index = i;
                // A Canvas gives the label its full unrotated text width before it is rotated.
                // Constraining a rotated TextBlock to the narrow blade width clipped longer names.
                var title = new TextBlock
                {
                    Text = TabNames[i], FontSize = 18, FontWeight = FontWeights.SemiBold,
                    Foreground = BladeBrush(0xFFFFFFFF), TextWrapping = TextWrapping.NoWrap,
                    RenderTransformOrigin = new Point(.5, .5),
                    RenderTransform = new RotateTransform { Angle = -90 }
                };
                var labelSurface = new Canvas { IsHitTestVisible = false };
                labelSurface.Children.Add(title);
                var blade = new Border
                {
                    Width = 44,
                    Background = new LinearGradientBrush
                    {
                        StartPoint = new Point(0, 0), EndPoint = new Point(1, 0),
                        GradientStops = {
                            new GradientStop { Color = ColorHelper.FromArgb(255, 218, 228, 206), Offset = 0 },
                            new GradientStop { Color = BladeBrush(BladeColors[i]).Color, Offset = .18 },
                            new GradientStop { Color = BladeBrush(BladeColors[i]).Color, Offset = .68 },
                            new GradientStop { Color = ColorHelper.FromArgb(255, 34, 44, 34), Offset = 1 }
                        }
                    },
                    CornerRadius = new CornerRadius(0, 22, 22, 0), Child = labelSurface,
                    BorderBrush = BladeBrush(0xAAE8EBDD), BorderThickness = new Thickness(1, 0, 1, 0),
                    TranslationTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(280) },
                    OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(280) }
                };
                blade.Tapped += (_, _) => ShowTab((Tab)index);
                _bladeHeaders[i] = blade;
                _bladeTitles[i] = title;
                BladeRail.Children.Add(blade);
            }
            BladeRail.SizeChanged += (_, _) => UpdateBladeRail();
            ApplyBladeLayout();
        }

        private void UpdateBladeClip(FrameworkElement view)
        {
            if (!SettingsStore.Data.BladesLayout)
            {
                view.Clip = null;
                return;
            }
            var rect = new Rect(0, 0, Math.Max(0, view.ActualWidth), Math.Max(0, view.ActualHeight));
            if (view.Clip is RectangleGeometry existing) existing.Rect = rect;
            else view.Clip = new RectangleGeometry { Rect = rect };
        }

        private void ApplyBladeLayout()
        {
            if (_classicMargins == null) return;
            bool enabled = SettingsStore.Data.BladesLayout;
            if (_bladeLayoutInitialized && _bladesApplied == enabled) return;
            _bladeLayoutInitialized = true;
            _bladesApplied = enabled;
            ClassicNavigation.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
            BladeRail.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
            if (_bladeHeading != null) _bladeHeading.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
            HeaderBar.Padding = enabled ? new Thickness(14, 0, 14, 0) : new Thickness(40, 0, 40, 0);
            HeaderBar.Height = enabled ? 64 : 72;
            HeaderStatus.Spacing = enabled ? 8 : 14;
            FooterHints.Padding = enabled ? new Thickness(14, 0, 14, 0) : new Thickness(40, 0, 40, 0);
            FooterHints.Spacing = enabled ? 12 : 22;
            UserText.TextTrimming = enabled ? TextTrimming.CharacterEllipsis : TextTrimming.None;
            if (!enabled)
            {
                _bladeBackdropTab = -1;
                _bladeContentWidth = 0;
                HeaderBar.Margin = FooterHints.Margin = HomeBackdrop.Margin = PlainBackdrop.Margin = new Thickness(0);
                UserText.MaxWidth = double.PositiveInfinity;
                PlainBackdrop.Background = _classicBackdrop;
                HomeBackdrop.Opacity = _tab == Tab.Home ? 1 : 0;
                PlainBackdrop.Opacity = _tab == Tab.Home ? 0 : 1;
                ClearBladeSettings();
            }
            if (!enabled && _tab == Tab.Settings) ShowTab(Tab.Home);
            ApplyVisibleTabs();
            UpdateBladeRail();
            foreach (var view in _views.Append(HomeBackdrop)) UpdateBladeClip(view);
            FitHero();
        }

        private void UpdateBladeRail()
        {
            if (_classicMargins == null) return;
            if (!SettingsStore.Data.BladesLayout)
            {
                for (int i = 0; i < _views.Length; i++) _views[i].Margin = _classicMargins[i];
                return;
            }
            double width = BladeRail.ActualWidth, height = BladeRail.ActualHeight;
            if (width <= 0 || height <= 0) return;
            int[] visible = Enumerable.Range(0, _bladeHeaders.Length).Where(i => IsTabVisible((Tab)i)).ToArray();
            if (visible.Length == 0) return;
            int active = Math.Max(0, Array.IndexOf(visible, (int)_tab));
            // Preserve a usable centre panel on the Ally, with broader tabs on larger displays.
            double bladeWidth = Math.Clamp(width * .044, 30, 52);
            double left = bladeWidth * (active + 1);
            double right = bladeWidth * (visible.Length - active - 1);
            double contentWidth = width - left - right;
            bool resized = Math.Abs(_bladeContentWidth - contentWidth) > .5;
            _bladeContentWidth = contentWidth;
            var panelMargin = new Thickness(left, 0, right, 0);
            HeaderBar.Margin = FooterHints.Margin = HomeBackdrop.Margin = PlainBackdrop.Margin = panelMargin;
            UserText.MaxWidth = Math.Clamp(contentWidth * .18, 64, 220);
            if (_bladeHeading != null)
            {
                _bladeHeading.Text = TabNames[(int)_tab];
                _bladeHeading.MaxWidth = Math.Max(80, contentWidth * .23);
                _bladeHeading.Visibility = contentWidth >= 760 ? Visibility.Visible : Visibility.Collapsed;
            }

            for (int i = 0; i < _views.Length; i++)
            {
                var original = _classicMargins[i];
                int position = Math.Max(0, Array.IndexOf(visible, i));
                var margin = new Thickness(
                    bladeWidth * (position + 1) + Math.Min(original.Left, 20), original.Top,
                    bladeWidth * (visible.Length - position - 1) + Math.Min(original.Right, 20), original.Bottom);
                if (!_views[i].Margin.Equals(margin)) _views[i].Margin = margin;
            }

            if (_bladeBackdropTab != (int)_tab)
            {
                _bladeBackdropTab = (int)_tab;
                var c = BladeBrush(BladeColors[_bladeBackdropTab]).Color;
                PlainBackdrop.Background = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0), EndPoint = new Point(1, 1),
                    GradientStops = {
                        new GradientStop { Color = ColorHelper.FromArgb(255, c.R, c.G, c.B), Offset = 0 },
                        new GradientStop { Color = ColorHelper.FromArgb(255, (byte)(c.R * .43), (byte)(c.G * .43), (byte)(c.B * .43)), Offset = .56 },
                        new GradientStop { Color = ColorHelper.FromArgb(255, (byte)(c.R * .20), (byte)(c.G * .20), (byte)(c.B * .20)), Offset = 1 }
                    }
                };
            }
            // Keep artwork on Home, with a matching colour wash. Other blades own the full background.
            HomeBackdrop.Opacity = _tab == Tab.Home ? 1 : 0;
            PlainBackdrop.Opacity = _tab == Tab.Home ? .42 : 1;

            for (int i = 0; i < _bladeHeaders.Length; i++)
            {
                var blade = _bladeHeaders[i];
                int pos = Array.IndexOf(visible, i);
                blade.Visibility = pos < 0 ? Visibility.Collapsed : Visibility.Visible;
                if (pos < 0) continue;
                blade.Width = bladeWidth;
                blade.Height = height;
                blade.CornerRadius = pos <= active
                    ? new CornerRadius(0, bladeWidth * .43, bladeWidth * .43, 0)
                    : new CornerRadius(bladeWidth * .43, 0, 0, bladeWidth * .43);
                double x = pos <= active ? pos * bladeWidth : width - (visible.Length - pos) * bladeWidth;
                blade.Translation = new Vector3((float)x, 0, 0);
                blade.Opacity = pos == active ? 1 : .90;
                var title = _bladeTitles[i];
                title.FontWeight = pos == active ? FontWeights.Bold : FontWeights.SemiBold;
                title.FontSize = Math.Clamp(bladeWidth * .44, 13, 22);
                title.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                double length = title.DesiredSize.Width;
                if (length > Math.Max(1, height - 24))
                {
                    title.FontSize = Math.Max(8, title.FontSize * Math.Max(1, height - 24) / length);
                    title.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                }
                Canvas.SetLeft(title, (bladeWidth - 2 - title.DesiredSize.Width) / 2);
                Canvas.SetTop(title, (height - title.DesiredSize.Height) / 2);
            }
            if (resized) FitHero();
        }

        private void ClearBladeSettings()
        {
            if (_bladeSettings == null) return;
            BladeSettingsView.Children.Clear();
            _bladeSettings = null;
        }
    }
}
