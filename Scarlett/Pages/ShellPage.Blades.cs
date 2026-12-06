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
        private const double BladeWidth = 36;
        private TextBlock? _bladeHeading;
        private Brush? _classicBackdrop;
        private static readonly uint[] BladeColors = { 0xFF6DA80B, 0xFF628B12, 0xFF31834B, 0xFFD38620, 0xFF407A9B, 0xFF747E85 };

        private static SolidColorBrush BladeBrush(uint argb) => new(ColorHelper.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));

        private void InitBlades()
        {
            _classicMargins = _views.Select(view => view.Margin).ToArray();
            _classicBackdrop = PlainBackdrop.Background;
            _bladeHeading = new TextBlock { FontSize = 27, FontWeight = FontWeights.SemiBold, Foreground = BladeBrush(0xFFE5EFDA), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
            if (ClassicNavigation.Parent is Grid header) header.Children.Add(_bladeHeading);
            for (int i = 0; i < _bladeHeaders.Length; i++)
            {
                int index = i;
                var title = new TextBlock
                {
                    Text = TabNames[i], FontSize = 13, FontWeight = FontWeights.SemiBold,
                    Foreground = BladeBrush(0xFFFFFFFF), HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center, RenderTransformOrigin = new Windows.Foundation.Point(.5, .5),
                    RenderTransform = new RotateTransform { Angle = -90 }
                };
                var blade = new Border
                {
                    Width = BladeWidth, Background = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0,0), EndPoint = new Windows.Foundation.Point(1,0), GradientStops = { new GradientStop { Color = ColorHelper.FromArgb(255,220,225,214), Offset = 0 }, new GradientStop { Color = BladeBrush(BladeColors[i]).Color, Offset = .25 }, new GradientStop { Color = ColorHelper.FromArgb(255,43,52,39), Offset = 1 } } },
                    CornerRadius = new CornerRadius(17, 4, 4, 17), Child = title,
                    BorderBrush = BladeBrush(0xAAE8EBDD), BorderThickness = new Thickness(1),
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
            PlainBackdrop.Background = enabled ? new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0,0), EndPoint = new Windows.Foundation.Point(1,1), GradientStops = { new GradientStop { Color = ColorHelper.FromArgb(255,65,77,65), Offset = 0 }, new GradientStop { Color = ColorHelper.FromArgb(255,25,32,27), Offset = 1 } } } : _classicBackdrop;
            if (!enabled) ClearBladeSettings();
            if (!enabled && _tab == Tab.Settings) ShowTab(Tab.Home);
            ApplyVisibleTabs();
            // The original Settings panel stays open on switching to Blades so the user can close it normally.
            UpdateBladeRail();
        }

        private void UpdateBladeRail()
        {
            if (_classicMargins == null) return;
            bool enabled = SettingsStore.Data.BladesLayout;
            int[] visible = Enumerable.Range(0, _bladeHeaders.Length).Where(i => IsTabVisible((Tab)i)).ToArray();
            int active = Array.IndexOf(visible, (int)_tab);
            if (active < 0) active = 0;
            for (int i = 0; i < _views.Length; i++)
            {
                var original = _classicMargins[i];
                if (!enabled) { _views[i].Margin = original; continue; }
                // Reserve space for the current left and right blade stacks.
                int viewPosition = Math.Max(0, Array.IndexOf(visible, i));
                double left = BladeWidth * (viewPosition + 1);
                double right = BladeWidth * (visible.Length - viewPosition - 1);
                var margin = new Thickness(original.Left + left, original.Top, original.Right + right, original.Bottom);
                if (!_views[i].Margin.Equals(margin)) _views[i].Margin = margin;
            }
            if (!enabled) return;
            if (_bladeHeading != null) _bladeHeading.Text = TabNames[(int)_tab];
            double width = BladeRail.ActualWidth;
            double height = BladeRail.ActualHeight;
            if (width <= 0 || height <= 0) return;
            for (int i = 0; i < _bladeHeaders.Length; i++)
            {
                var blade = _bladeHeaders[i];
                int pos = Array.IndexOf(visible, i);
                blade.Visibility = pos < 0 ? Visibility.Collapsed : Visibility.Visible;
                if (pos < 0) continue;
                if (blade.Height != height) blade.Height = height;
                // The selected blade is on the left of the content; future blades stack on the right.
                double x = pos <= active ? pos * BladeWidth : width - (visible.Length - pos) * BladeWidth;
                blade.Translation = new Vector3((float)x, 0, 0);
                blade.Opacity = pos == active ? 1 : .78;
                _bladeTitles[i].FontWeight = pos == active ? FontWeights.Bold : FontWeights.Normal;
            }
        }

        private void ClearBladeSettings()
        {
            if (_bladeSettings == null) return;
            BladeSettingsView.Children.Clear();
            _bladeSettings = null;
        }
    }
}
