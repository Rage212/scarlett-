using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Scarlett.Services;
using Scarlett.Theming;
using System;
using System.Runtime.InteropServices.WindowsRuntime;

namespace Scarlett.Controls
{
    /// <summary>A blurred, darkened wash of game art behind a page, crossfading as the game changes.</summary>
    public sealed class AmbientBackdrop : Grid
    {
        // Scrim over the art in the theme's artWash: light behind the header and feature, near-flat at the shelves.
        private const byte ScrimTop = 0x58, ScrimMid = 0x88, ScrimBottom = 0xF0;
        private const double ScrimMidOffset = 0.45;
        private const int CrossfadeMs = 500;
        // Held directions move focus faster than this, so the wash only changes once the user settles.
        private const int SettleMs = 180;

        private readonly Image _a, _b;
        private readonly GradientStop _top, _mid, _bottom;
        private bool _onA;
        private string? _shownPath, _pendingPath;
        private DispatcherQueueTimer? _timer;

        public AmbientBackdrop()
        {
            IsHitTestVisible = false;
            _a = MakeImage();
            _b = MakeImage();
            _top = new GradientStop { Offset = 0 };
            _mid = new GradientStop { Offset = ScrimMidOffset };
            _bottom = new GradientStop { Offset = 1 };
            PaintScrim();
            var scrim = new Rectangle
            {
                Fill = new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 0),
                    EndPoint = new Windows.Foundation.Point(0, 1),
                    GradientStops = { _top, _mid, _bottom },
                },
            };
            Children.Add(_a);
            Children.Add(_b);
            Children.Add(scrim);
            // The wash takes the colours in use whenever they change (the scrim may have been painted before a change).
            Loaded += (_, _) =>
            {
                Palette.Changed += PaintScrim;
                PaintScrim();
            };
            Unloaded += (_, _) =>
            {
                Palette.Changed -= PaintScrim;
                _drift?.Stop();
                _drift = null;
                _active = false;
                _timer?.Stop();
            };
        }

        private Storyboard? _drift;
        private bool _active;

        internal bool PresentGlass(bool active)
        {
            if (active == _active) return false;
            _active = active;
            if (!active) { _drift?.Pause(); return true; }
            if (_drift != null) { _drift.Resume(); return true; }
            if (Motion.Reduced) return true;
            _drift = new Storyboard();
            void Float(Image image, double sign)
            {
                var pose = new CompositeTransform { ScaleX = 1.32, ScaleY = 1.32 };
                image.RenderTransformOrigin = new Windows.Foundation.Point(.5, .5);
                image.RenderTransform = pose;
                void Animate(string property, double range, double seconds)
                {
                    var animation = new DoubleAnimation
                    {
                        From = -range, To = range, AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever,
                        Duration = new Duration(TimeSpan.FromSeconds(seconds)),
                        EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                    };
                    Storyboard.SetTarget(animation, pose);
                    Storyboard.SetTargetProperty(animation, property);
                    _drift.Children.Add(animation);
                }
                Animate("TranslateX", 55 * sign, 11);
                Animate("TranslateY", -32 * sign, 8);
                Animate("Rotation", 4 * sign, 15);
            }
            Float(_a, 1);
            Float(_b, -1);
            _drift.Begin();
            return true;
        }

        private void PaintScrim()
        {
            var wash = Palette.ArtWash;
            if (LiquidGlass.Enabled)
            {
                _top.Color = ColorHelper.FromArgb(64, wash.R, wash.G, wash.B);
                _mid.Color = ColorHelper.FromArgb(92, wash.R, wash.G, wash.B);
                _bottom.Color = ColorHelper.FromArgb(158, wash.R, wash.G, wash.B);
                return;
            }
            _top.Color = ColorHelper.FromArgb(ScrimTop, wash.R, wash.G, wash.B);
            _mid.Color = ColorHelper.FromArgb(ScrimMid, wash.R, wash.G, wash.B);
            _bottom.Color = ColorHelper.FromArgb(ScrimBottom, wash.R, wash.G, wash.B);
        }

        private static Image MakeImage() => new()
        {
            Stretch = Stretch.UniformToFill,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0,
            OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(LiquidGlass.Enabled && Motion.Reduced ? 1 : CrossfadeMs) },
        };

        /// <summary>Show this art file's wash. Null keeps what is showing. Rapid calls settle on the last one.</summary>
        internal void Show(string? artPath)
        {
            if (artPath == null) return;
            if (artPath == (_pendingPath ?? _shownPath)) return;
            _pendingPath = artPath;
            if (_timer == null)
            {
                _timer = DispatcherQueue.CreateTimer();
                _timer.Interval = TimeSpan.FromMilliseconds(SettleMs);
                _timer.IsRepeating = false;
                _timer.Tick += (_, _) => _ = ApplyAsync();
            }
            _timer.Stop();
            _timer.Start();
        }

        private async System.Threading.Tasks.Task ApplyAsync()
        {
            string? path = _pendingPath;
            if (path == null) return;
            var art = await ArtTones.BackdropAsync(path);
            if (path != _pendingPath) return; // another game was focused meanwhile; its own tick applies it
            _pendingPath = null;
            if (art == null || path == _shownPath) return;

            var pixels = LiquidGlass.Enabled ? ArtToneMath.Refract(art.Pixels,art.Width,art.Height) : art.Pixels;
            var bitmap = new WriteableBitmap(art.Width, art.Height);
            using (var stream = bitmap.PixelBuffer.AsStream())
                stream.Write(pixels, 0, Math.Min(pixels.Length, art.Width * art.Height * 4));
            bitmap.Invalidate();

            var front = _onA ? _b : _a;
            var back = _onA ? _a : _b;
            _onA = !_onA;
            front.Source = bitmap;
            front.Opacity = 1;
            back.Opacity = 0;
            _shownPath = path;
        }
    }
}
