using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;
using Scarlett.Controls;
using Scarlett.Services;
using Scarlett.Services.Power;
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
        private readonly Path[] _bladeShapes = new Path[6];
        private Border? _bladeHeaderSurface, _bladeFooterSurface;
        private Brush? _classicHeaderBackground;
        private static readonly uint[] RetroBladeColors = { 0xFF77B92C, 0xFF69B51E, 0xFF3B9955, 0xFFE59A36, 0xFF519EC5, 0xFF8E9B9D };
        private Thickness[]? _classicMargins;
        private bool _bladesApplied;
        private bool _bladeLayoutInitialized;
        private double _bladeContentWidth;
        private TextBlock? _bladeHeading;
        private Brush? _classicBackdrop;
        private int _bladeBackdropTab = -1;

        private static SolidColorBrush BladeBrush(uint argb) => new(ColorHelper.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));

        private void InitBlades()
        {
            _classicMargins = _views.Select(view => view.Margin).ToArray();
            _classicBackdrop = PlainBackdrop.Background;
            _classicHeaderBackground = HeaderBar.Background;
            _bladeHeaderSurface = new Border { CornerRadius = new CornerRadius(18), IsHitTestVisible = false, Margin = new Thickness(3, 5, 3, 4), Visibility = Visibility.Collapsed };
            HeaderBar.Children.Insert(0, _bladeHeaderSurface);
            _bladeFooterSurface = new Border { CornerRadius = new CornerRadius(18), IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Bottom, Height = 48, Visibility = Visibility.Collapsed };
            Root.Children.Insert(Root.Children.IndexOf(FooterHints), _bladeFooterSurface);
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
                    Text = TabNames[i].ToLowerInvariant(), FontSize = 20, FontWeight = FontWeights.Medium,
                    Foreground = BladeBrush(0xFFFFFFFF), TextWrapping = TextWrapping.NoWrap,
                    RenderTransformOrigin = new Point(.5, .5),
                    RenderTransform = new RotateTransform { Angle = 90 }
                };
                var labelSurface = new Canvas { IsHitTestVisible = false };
                var shape = new Path { StrokeThickness = 1.4, Stretch = Stretch.None, IsHitTestVisible = false };
                labelSurface.Children.Add(shape);
                labelSurface.Children.Add(title);
                _bladeShapes[i] = shape;
                var blade = new Border
                {
                    Width = 44, Background = BladeBrush(0x00000000), Child = labelSurface,
                    TranslationTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(280) }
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
            if (_bladeHeaderSurface != null) _bladeHeaderSurface.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
            if (_bladeFooterSurface != null) _bladeFooterSurface.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
            HeaderBar.Background = enabled ? null : _classicHeaderBackground;
            HeaderBar.Padding = enabled ? new Thickness(14, 0, 14, 0) : new Thickness(40, 0, 40, 0);
            HeaderBar.Height = enabled ? 70 : 72;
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
            ApplyLibraryCardSize();
            GpSearchResults.SetRetroList(enabled);
            GpShelves.SetRetroStyle(enabled);
            StoreShelves.SetRetroStyle(enabled);
            SetRetroHomeVisible(enabled);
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
            double bladeWidth = Math.Clamp(width * .044, 32, 58);
            double left = bladeWidth * (active + 1);
            double right = bladeWidth * (visible.Length - active - 1);
            double contentWidth = width - left - right;
            bool resized = Math.Abs(_bladeContentWidth - contentWidth) > .5;
            _bladeContentWidth = contentWidth;
            var panelMargin = new Thickness(left, 0, right, 0);
            HeaderBar.Margin = new Thickness(left + 5, 7, right + 5, 0);
            FooterHints.Margin = new Thickness(left + 5, 0, right + 5, 6);
            HomeBackdrop.Margin = PlainBackdrop.Margin = new Thickness(Math.Max(0, left - 8), 0, Math.Max(0, right - 8), 0);
            if (_bladeFooterSurface != null) _bladeFooterSurface.Margin = new Thickness(left + 5, 0, right + 5, 6);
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
                    bladeWidth * (position + 1) + Math.Min(original.Left, 20), Math.Max(original.Top, i == 0 ? 0 : 86),
                    bladeWidth * (visible.Length - position - 1) + Math.Min(original.Right, 20), Math.Max(original.Bottom, i == 0 ? 0 : 60));
                if (!_views[i].Margin.Equals(margin)) _views[i].Margin = margin;
            }

            if (_bladeBackdropTab != (int)_tab)
            {
                _bladeBackdropTab = (int)_tab;
                var c = BladeBrush(RetroBladeColors[_bladeBackdropTab]).Color;
                PlainBackdrop.Background = RetroGradient(new Point(.1, 0), new Point(.9, 1),
                    (0, Shade(c, .30)), (.20, Shade(c, 1.04)), (.55, Shade(c, .92)), (.84, Shade(c, .62)), (1, Shade(c, .24)));
                if (_bladeHeaderSurface != null) _bladeHeaderSurface.Background = RetroGloss(c);
                if (_bladeFooterSurface != null) _bladeFooterSurface.Background = RetroGloss(Shade(c, .75));
            }
            // Home keeps game artwork under a coloured wash; the other panels use the classic lacquered colour.
            HomeBackdrop.Opacity = _tab == Tab.Home ? 1 : 0;
            PlainBackdrop.Opacity = _tab == Tab.Home ? .68 : 1;

            for (int i = 0; i < _bladeHeaders.Length; i++)
            {
                var blade = _bladeHeaders[i];
                int pos = Array.IndexOf(visible, i);
                blade.Visibility = pos < 0 ? Visibility.Collapsed : Visibility.Visible;
                if (pos < 0) continue;
                blade.Width = bladeWidth;
                blade.Height = height;
                double x = pos <= active ? pos * bladeWidth : width - (visible.Length - pos) * bladeWidth;
                blade.Translation = new Vector3((float)x, 0, 0);
                bool selected = pos == active;
                bool rightSide = pos > active;
                var shape = _bladeShapes[i];
                var tint = BladeBrush(RetroBladeColors[i]).Color;
                shape.Data = RetroBladeOutline(bladeWidth, height, rightSide);
                shape.Fill = selected
                    ? RetroGradient(new Point(0, 0), new Point(1, 0), (0, Shade(tint, .45)), (.15, Shade(tint, 1.35)), (.52, Shade(tint, 1.08)), (.83, Shade(tint, .77)), (1, Shade(tint, .33)))
                    : RetroGradient(new Point(0, 0), new Point(1, 0), (0, BladeBrush(0xFF444A46).Color), (.13, BladeBrush(0xFFC6CAC5).Color), (.38, BladeBrush(0xFFF1F2EC).Color), (.67, BladeBrush(0xFFB6BBB6).Color), (.88, BladeBrush(0xFF777F78).Color), (1, BladeBrush(0xFF343B36).Color));
                shape.Stroke = BladeBrush(selected ? 0xFF416D20 : 0xFF676D68);
                var title = _bladeTitles[i];
                title.Foreground = BladeBrush(selected ? 0xFF203B15 : 0xFF343A35);
                title.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Medium;
                title.FontSize = Math.Clamp(bladeWidth * .46, 14, 25);
                title.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                double length = title.DesiredSize.Width;
                if (length > Math.Max(1, height - 24))
                {
                    title.FontSize = Math.Max(8, title.FontSize * Math.Max(1, height - 24) / length);
                    title.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                }
                Canvas.SetLeft(title, (bladeWidth - 2 - title.DesiredSize.Width) / 2);
                Canvas.SetTop(title, Math.Clamp(height * .30, length / 2 + 14, Math.Max(length / 2 + 14, height - length / 2 - 14)) - title.DesiredSize.Height / 2);
            }
            if (resized) FitHero();
        }

        private static Color Shade(Color c, double factor) => ColorHelper.FromArgb(255,
            (byte)Math.Clamp(c.R * factor, 0, 255), (byte)Math.Clamp(c.G * factor, 0, 255), (byte)Math.Clamp(c.B * factor, 0, 255));

        private static LinearGradientBrush RetroGradient(Point start, Point end, params (double Offset, Color Color)[] stops)
        {
            var brush = new LinearGradientBrush { StartPoint = start, EndPoint = end };
            foreach (var stop in stops) brush.GradientStops.Add(new GradientStop { Offset = stop.Offset, Color = stop.Color });
            return brush;
        }

        private static LinearGradientBrush RetroGloss(Color c) => RetroGradient(new Point(0, 0), new Point(0, 1),
            (0, Shade(c, 1.12)), (.12, Shade(c, 1.0)), (.49, Shade(c, .82)), (.51, Shade(c, .76)), (1, Shade(c, .55)));

        // Continuous full-height sculpted spine, with the inset shoulder and lower sweep of the 360-era dashboard.
        private static PathGeometry RetroBladeOutline(double w, double h, bool mirror)
        {
            Point P(double x, double y) => new(mirror ? w - x : x, y);
            var f = new PathFigure { StartPoint = P(0, 0), IsClosed = true, IsFilled = true };
            void Line(double x, double y) => f.Segments.Add(new LineSegment { Point = P(x, y) });
            void Curve(double x1, double y1, double x2, double y2, double x3, double y3) =>
                f.Segments.Add(new BezierSegment { Point1 = P(x1, y1), Point2 = P(x2, y2), Point3 = P(x3, y3) });
            Line(w * .79, 0);
            Curve(w * .77, h * .06, w * .64, h * .12, w * .70, h * .15);
            Curve(w * .72, h * .17, w * .98, h * .15, w * .98, h * .20);
            Line(w * .98, h * .63);
            Curve(w * .98, h * .73, w * .65, h * .76, w * .63, h * .84);
            Curve(w * .61, h * .91, w * .83, h * .97, w * .85, h);
            Line(0, h);
            var g = new PathGeometry();
            g.Figures.Add(f);
            return g;
        }

        private void ClearBladeSettings()
        {
            if (_bladeSettings == null) return;
            _bladeSettings.Detach();
            PowerService.ControlStatusChanged -= OnControlStatusChanged;
            BladeSettingsView.Children.Clear();
            _bladeSettings = null;
        }
    }
}
