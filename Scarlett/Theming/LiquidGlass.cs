using Microsoft.Graphics.Canvas.Effects;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Scarlett.Services;
using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using Windows.UI;

namespace Scarlett.Theming
{
    // One switch over the selected layout. The widget shares the colour tokens, not the WinUI compositor.
    internal static class LiquidGlass
    {
        internal static bool Enabled => SettingsStore.Data?.LiquidGlass == true;
        // The in-app acrylic samples the XAML scene and supplies an opaque fallback if transparency is disabled.
        internal static int Transparency => SettingsStore.Data.GlassTransparency;
        internal static int Tint(int original) => Enabled ? GlassTint.Alpha(Transparency, original) : original;

        // Re-tint open panes while dragging without rebuilding Settings or retaining closed windows.
        [ThreadStatic] private static System.Collections.Generic.List<(WeakReference<AcrylicBrush> Brush, bool Header)>? _panes;

        private static void ApplyTint(AcrylicBrush pane, bool header)
        {
            pane.TintOpacity = GlassTint.Opacity(Transparency, header ? .23 : .43);
            pane.TintLuminosityOpacity = GlassTint.Opacity(Transparency, header ? .26 : .48);
        }

        internal static void RefreshTint()
        {
            if (_panes == null) return;
            for (int i = _panes.Count - 1; i >= 0; --i)
            {
                var item = _panes[i];
                if (item.Brush.TryGetTarget(out var pane)) ApplyTint(pane, item.Header);
                else _panes.RemoveAt(i);
            }
        }

        internal static Brush Frost(Brush original, bool header = false)
        {
            if (!Enabled) return original;
            var pane = new AcrylicBrush
            {
                TintColor = Palette.SurfaceSunken,
                FallbackColor = Palette.Alpha(Palette.SurfaceSunken, 255),
            };
            ApplyTint(pane, header);
            _panes ??= new();
            if (_panes.Count >= 32) _panes.RemoveAll(item => !item.Brush.TryGetTarget(out _));
            _panes.Add((new WeakReference<AcrylicBrush>(pane),header));
            return pane;
        }

        internal static Brush Panel(Brush original) => Enabled ? new LensBrush() : original;
        internal static Brush Film(Brush original, bool lit = false) => Enabled ? (lit ? Gradient(99, 46, 64) : Gradient(52, 13, 25)) : original;
        internal static Brush Edge(Brush original) => Enabled ? Gradient(185, 30, 104) : original;
        private static LinearGradientBrush Gradient(byte top, byte middle, byte bottom) => new()
        {
            StartPoint = new Windows.Foundation.Point(0.22, 0),
            EndPoint = new Windows.Foundation.Point(0.78, 1),
            GradientStops =
            {
                new GradientStop { Offset = 0, Color = Color.FromArgb(top,255,255,255) },
                new GradientStop { Offset = 0.34, Color = Color.FromArgb(middle,233,241,255) },
                new GradientStop { Offset = 0.76, Color = Color.FromArgb((byte)(middle/2),200,209,228) },
                new GradientStop { Offset = 1, Color = Color.FromArgb(bottom,255,255,255) },
            }
        };

        // Build the effect graph once per compositor. Only the larger panes use a backdrop sample.
        // Small row fills stay cheap even in a scrolling list with hundreds of titles.
        private sealed class Factory
        {
            internal readonly CompositionEffectFactory Effect;
            internal Factory(Compositor compositor)
            {
                var lens = new Transform2DEffect
                {
                    Source = new CompositionEffectSourceParameter("Scene"),
                    TransformMatrix = Matrix3x2.CreateScale(1.045f, 1.065f, new Vector2(210, 165)),
                    BorderMode = EffectBorderMode.Hard
                };
                var frost = new GaussianBlurEffect { Source = lens, BlurAmount = 13, BorderMode = EffectBorderMode.Hard };
                var colour = new SaturationEffect { Name = "Colour", Source = frost, Saturation = 1.35f };
                var tint = new ColorSourceEffect { Name = "Tint", Color = Color.FromArgb(144,14,15,21) };
                Effect = compositor.CreateEffectFactory(new CompositeEffect { Sources = { colour, tint } },
                    new[] { "Colour.Saturation", "Tint.Color" });
            }
        }

        private static readonly ConditionalWeakTable<Compositor, Factory> Factories = new();
        private sealed class LensBrush : XamlCompositionBrushBase
        {
            private CompositionBackdropBrush? _sample;
            internal LensBrush() { FallbackColor = Palette.Surface; }

            protected override void OnConnected()
            {
                if (CompositionBrush != null) return;
                try
                {
                    var c = CompositionTarget.GetCompositorForCurrentThread();
                    var brush = Factories.GetValue(c, key => new Factory(key)).Effect.CreateBrush();
                    _sample = c.CreateBackdropBrush();
                    brush.SetSourceParameter("Scene", _sample);
                    brush.Properties.InsertColor("Tint.Color", Palette.Alpha(Palette.SurfaceSunken, Tint(152)));
                    CompositionBrush = brush;
                    if (!Motion.Reduced)
                    {
                        var pulse = c.CreateScalarKeyFrameAnimation();
                        pulse.InsertKeyFrame(0, 1.05f);
                        pulse.InsertKeyFrame(.62f, 1.52f);
                        pulse.InsertKeyFrame(1, 1.35f);
                        pulse.Duration = Motion.Slow;
                        brush.StartAnimation("Colour.Saturation", pulse);
                    }
                }
                catch (Exception ex)
                {
                    DebugLogger.Log("[Glass] Using fallback surface: " + ex.Message);
                }
            }

            protected override void OnDisconnected()
            {
                var old = CompositionBrush;
                CompositionBrush = null;
                old?.Dispose();
                _sample?.Dispose();
                _sample = null;
            }
        }
    }
}
