using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Controls;
using Scarlett.Theming;
using System;
using Windows.UI;

namespace Scarlett.Controls
{
    internal static class GlassLight
    {
        private static RadialGradientBrush Glow(Color hue) => new()
        {
            GradientStops =
            {
                new GradientStop { Offset=0, Color=Palette.Alpha(hue, 190) },
                new GradientStop { Offset=.43, Color=Palette.Alpha(hue, 72) },
                new GradientStop { Offset=1, Color=Palette.Alpha(hue, 0) },
            }
        };

        internal static Border Halo() => new()
        {
            IsHitTestVisible = false,
            Margin = new Thickness(-30,-21,-30,-21),
            Background = Glow(Palette.Accent),
            Opacity = 0,
            OpacityTransition = new ScalarTransition { Duration = Motion.Normal },
        };

        internal static void AddWash(Grid host)
        {
            if (!LiquidGlass.Enabled) return;
            var field = new Grid { IsHitTestVisible = false };
            Grid.SetRowSpan(field, Math.Max(1,host.RowDefinitions.Count));
            Grid.SetColumnSpan(field, Math.Max(1,host.ColumnDefinitions.Count));
            var drift = new Storyboard();
            void Pool(Color colour, double x, double y, double seconds)
            {
                var pose = new CompositeTransform { ScaleX = .95, ScaleY = .76 };
                var pool = new Border { Background = Glow(colour), Opacity = .16, RenderTransform = pose,
                    RenderTransformOrigin = new Windows.Foundation.Point(.5,.5) };
                field.Children.Add(pool);
                void Float(string property, double distance, double time)
                {
                    var a = new DoubleAnimation { From = distance, To = distance * .25,
                        Duration = new Duration(TimeSpan.FromSeconds(time)), AutoReverse = true,
                        RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
                    Storyboard.SetTarget(a, pose);
                    Storyboard.SetTargetProperty(a, property);
                    drift.Children.Add(a);
                }
                pose.TranslateX = x;
                pose.TranslateY = y;
                Float("TranslateX", x, seconds);
                Float("TranslateY", y, seconds * .67);
            }
            Pool(Palette.Accent, -305, -176, 10);
            Pool(Palette.AccentMutedBrush.Color, 320, 150, 14);
            if (!Motion.Reduced)
            {
                field.Loaded += (_,_) => drift.Begin();
                field.Unloaded += (_,_) => drift.Stop();
            }
            host.Children.Insert(0, field);
        }
    }
}
