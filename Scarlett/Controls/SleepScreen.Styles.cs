using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Downloads;
using Scarlett.Services.Sleep;
using System;
using System.Collections.Generic;
using Windows.Foundation;
using Windows.UI;

namespace Scarlett.Controls
{
    // The sleep screen's animations: a "Going to sleep" and an "Entering download mode" for each SleepAnimation.
    // Every step is an opacity or a transform, so they run off the UI thread. The sleep ones are black again within
    // SleepTime; the download ones hand over to the download screen at DetailsAt.
    internal sealed partial class SleepScreen
    {
        /// <summary>
        /// The animation covers the game itself (closing over it, pouring across it) instead of fading black in first.
        /// It makes the black behind everything solid once it has.
        /// </summary>
        private bool CoversTheGame => _animation is SleepAnimation.LightsOut or SleepAnimation.Button;

        /// <summary>How long the preview of download mode stays on the download screen before it plays again.</summary>
        private static readonly TimeSpan PreviewDownloadHold = TimeSpan.FromMilliseconds(4200);

        /// <summary>
        /// A small picture of an animation, played over and over, for Settings: its "Going to sleep", or with
        /// <paramref name="downloadMode"/> its "Entering download mode" ending on the download screen (with sample downloads).
        /// </summary>
        public static FrameworkElement Preview(SleepAnimation animation, bool downloadMode = false)
        {
            const double Wide = 1280, High = 720;
            var screen = new SleepScreen(animation);
            var stage = new Grid
            {
                Width = Wide, Height = High, Clip = new RectangleGeometry { Rect = new Rect(0, 0, Wide, High) },
                Children =
                {
                    // Something to go to sleep over.
                    new Border { Background = new ImageBrush { ImageSource = new BitmapImage(ShellPreview.SampleGameArt), Stretch = Stretch.UniformToFill } },
                    screen,
                },
            };
            var again = new DispatcherTimer
            {
                Interval = downloadMode ? DownloadIntroTime + PreviewDownloadHold : SleepTime + TimeSpan.FromMilliseconds(900),
            };
            again.Tick += (_, _) => Play();
            stage.Loaded += (_, _) =>
            {
                Play();
                again.Start();
            };
            stage.Unloaded += (_, _) => again.Stop();

            var preview = new Viewbox { Child = stage, StretchDirection = StretchDirection.DownOnly, IsHitTestVisible = false };
            AutomationProperties.SetName(preview, L10n.Get(animation.NameKey()));
            return preview;

            void Play()
            {
                // From the picture again, not from the black the last round ended on.
                screen._covered = false;
                if (downloadMode) screen.ShowDownloadMode(SampleDownloads());
                else screen.ShowGoingToSleep();
            }
        }

        /// <summary>Downloads to fill the download screen in a preview: one under way and two queued.</summary>
        private static IReadOnlyList<DownloadJob> SampleDownloads()
        {
            const double GB = 1024d * 1024 * 1024;
            return new[]
            {
                new DownloadJob
                {
                    Item = new StoreItem { Title = "Trailbound" }, State = DownloadState.Downloading,
                    Progress = 0.62, BytesDone = (long)(21.4 * GB), BytesTotal = (long)(34.5 * GB), BytesPerSecond = 48d * 1024 * 1024,
                },
                new DownloadJob { Item = new StoreItem { Title = "Night Circuit" } },
                new DownloadJob { Item = new StoreItem { Title = "Fablewood" } },
            };
        }

        // ── Lights out ──────────────────────────────────────────────────

        /// <summary>The picture closes to a bright line across the middle, which shrinks to a dot and goes out.</summary>
        private void SleepLightsOut(Motion motion, bool covered, bool downloadsPaused)
        {
            var (line, lineScale, _, glow, glowScale) = CloseToLine(motion, covered);
            motion.Add(lineScale, "ScaleX", 1, 0.006, 340, 440, easeOut: true);
            motion.Add(lineScale, "ScaleY", 1, 1.6, 340, 440);
            motion.Add(glowScale, "ScaleX", 1, 0.09, 340, 440, easeOut: true);
            motion.Add(line, "Opacity", 1, 0, 920, 260);
            motion.Add(glow, "Opacity", 1, 0, 920, 320);

            var label = SleepLabel(downloadsPaused);
            label.VerticalAlignment = VerticalAlignment.Center;
            label.Margin = new Thickness(0, 140, 0, 0);
            label.Opacity = 0;
            _content.Children.Add(label);
            motion.Add(label, "Opacity", 0, 1, 340, 260);
            motion.Add(label, "Opacity", 1, 0, 1140, 360);
        }

        /// <summary>
        /// The picture closes to the same line, but the line stays on: it draws in to the download bar's width, moves up
        /// to where the bar is and gives way to it. Returns that last part, which needs the screen measured.
        /// </summary>
        private Action<Motion> IntroLightsOut(Motion motion, bool covered)
        {
            var (line, lineScale, lineAt, glow, glowScale) = CloseToLine(motion, covered);
            motion.Add(glowScale, "ScaleX", 1, 0.56, 340, 380, easeOut: true);
            motion.Add(glow, "Opacity", 1, 0, 700, 300);
            motion.Add(line, "Opacity", 1, 0, DetailsAt, 280);

            var label = IntroLabel();
            label.VerticalAlignment = VerticalAlignment.Center;
            label.Margin = new Thickness(0, 140, 0, 0);
            label.Opacity = 0;
            _content.Children.Add(label);
            motion.Add(label, "Opacity", 0, 1, 340, 220);
            motion.Add(label, "Opacity", 1, 0, 860, 220);

            var bar = _bar;
            return late =>
            {
                // As drawn for a 1280 by 720 screen with two games queued, when there is nothing to measure.
                double width = 0.5625, up = -51;
                try
                {
                    if (ActualWidth > 0) width = ColumnWidth / ActualWidth;
                    if (bar != null && bar.ActualHeight > 0 && ActualHeight > 0)
                        up = bar.TransformToVisual(this).TransformPoint(new Point(0, bar.ActualHeight / 2)).Y - ActualHeight / 2;
                }
                catch (Exception ex) { DebugLogger.Log($"[Sleep] couldn't place the line on the download bar: {ex.Message}"); }
                late.Add(lineScale, "ScaleX", 1, width, 340, 380, easeOut: true);
                late.Add(lineAt, "Y", 0, up, 760, 340, easeOut: true);
                late.Add(lineScale, "ScaleY", 1, 1.5, 760, 340, easeOut: true);
            };
        }

        /// <summary>
        /// Black closes in from the top and the bottom over whatever is showing, leaving a bright line across the
        /// middle. With the black already up there is nothing to close over, and the line just comes on.
        /// </summary>
        private (Rectangle Line, ScaleTransform LineScale, TranslateTransform LineAt, Ellipse Glow, ScaleTransform GlowScale) CloseToLine(Motion motion, bool covered)
        {
            if (!covered)
            {
                var down = new ScaleTransform { ScaleY = 0 };
                var up = new ScaleTransform { ScaleY = 0 };
                var upper = new Rectangle { Fill = Black(), RenderTransformOrigin = new Point(0.5, 0), RenderTransform = down };
                // Overlapping the upper one by a pixel, so no seam of the game shows where they meet.
                var lower = new Rectangle { Fill = Black(), Margin = new Thickness(0, -1, 0, 0), RenderTransformOrigin = new Point(0.5, 1), RenderTransform = up };
                var shutters = new Grid { IsHitTestVisible = false };
                shutters.RowDefinitions.Add(new RowDefinition());
                shutters.RowDefinitions.Add(new RowDefinition());
                Grid.SetRow(lower, 1);
                shutters.Children.Add(upper);
                shutters.Children.Add(lower);
                _content.Children.Add(shutters);
                motion.Add(down, "ScaleY", 0, 1, 40, 300, easeOut: true);
                motion.Add(up, "ScaleY", 0, 1, 40, 300, easeOut: true);
                motion.Add(_veil, "Opacity", 0, 1, 340, 1);
            }

            var glowScale = new ScaleTransform();
            var glow = new Ellipse
            {
                Height = 140, VerticalAlignment = VerticalAlignment.Center, Opacity = 0, IsHitTestVisible = false,
                Fill = Halo(0xDD, 0xE4, 0xDF), RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = glowScale,
            };
            var lineScale = new ScaleTransform();
            var lineAt = new TranslateTransform();
            var line = new Rectangle
            {
                Height = 4, RadiusX = 2, RadiusY = 2, VerticalAlignment = VerticalAlignment.Center, Opacity = 0, IsHitTestVisible = false,
                Fill = Pale(), RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new TransformGroup { Children = { lineScale, lineAt } },
            };
            _content.Children.Add(glow);
            _content.Children.Add(line);
            motion.Add(line, "Opacity", 0, 1, 160, 140);
            motion.Add(glow, "Opacity", 0, 1, 160, 200);
            return (line, lineScale, lineAt, glow, glowScale);
        }

        // ── Breathe ─────────────────────────────────────────────────────

        private const double OrbSize = 260;
        /// <summary>The light's size once it sits where the download heading's icon was.</summary>
        private const double OrbAsIcon = 0.3;

        /// <summary>A soft light breathes in, lets a ring go as it breathes out, and is gone.</summary>
        private void SleepBreathe(Motion motion, bool downloadsPaused)
        {
            var (stage, orb, scale, _, _) = BreatheIn(motion, core: 24);
            Ring(motion, stage, Pale(), 700, 2.4);
            motion.Scale(scale, 1.1, 0.3, 720, 760, easeOut: true);
            motion.Add(orb, "Opacity", 1, 0, 860, 560);

            var label = SleepLabel(downloadsPaused);
            label.Margin = new Thickness(0, -8, 0, 0);
            label.Opacity = 0;
            _content.Children.Add(Centered(stage, label));
            motion.Add(label, "Opacity", 0, 1, 180, 300);
            motion.Add(label, "Opacity", 1, 0, 1140, 360);
        }

        /// <summary>
        /// The light breathes in and turns green with a download arrow in it, then shrinks into the place of the
        /// download heading's icon, where it goes on breathing in time with the power button hint. Returns the move
        /// to the icon, which needs the screen measured.
        /// </summary>
        /// <param name="settle">The download screen's own slide into place, to leave out of the measuring.</param>
        private Action<Motion> IntroBreathe(Motion motion, TranslateTransform settle, int until)
        {
            var (stage, orb, scale, at, halo) = BreatheIn(motion, core: 48);
            var ink = Solid(0xFF, 0x0B, 0x1A, 0x0E);
            var greenHalo = new Ellipse { Fill = Halo(0x84, 0xE0, 0x8C), Opacity = 0 };
            var greenCore = new Ellipse { Width = 48, Height = 48, Fill = Green(), Opacity = 0 };
            var arrow = new Grid
            {
                Width = 48, Height = 48, Opacity = 0,
                Children =
                {
                    new Line { X1 = 24, Y1 = 13, X2 = 24, Y2 = 33, Stroke = ink, StrokeThickness = 4, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round },
                    Outline(ink, (15, 25), (24, 34), (33, 25)),
                },
            };
            foreach (var part in new FrameworkElement[] { greenHalo, greenCore, arrow })
            {
                orb.Children.Add(part);
                motion.Add(part, "Opacity", 0, 1, 600, 220);
            }
            motion.Add(halo, "Opacity", 1, 0, 600, 220);
            Ring(motion, stage, Green(), 640, 2.2);
            Ring(motion, stage, Green(), 860, 2.2);

            var label = IntroLabel();
            label.Margin = new Thickness(0, -8, 0, 0);
            label.Opacity = 0;
            _content.Children.Add(Centered(stage, label));
            motion.Add(label, "Opacity", 0, 1, 180, 300);
            motion.Add(label, "Opacity", 1, 0, 900, 220);

            motion.Scale(scale, 1.1, OrbAsIcon, 1020, 380, easeOut: true);
            const int Every = 2400;
            for (int beat = DetailsAt + 1500; beat + 1200 <= until; beat += Every)
            {
                motion.Scale(scale, OrbAsIcon, 0.4, beat, 420, easeOut: true);
                motion.Scale(scale, 0.4, OrbAsIcon, beat + 420, 700);
            }

            var icon = _headingIcon;
            if (icon != null) icon.Opacity = 0;
            return late =>
            {
                // As drawn for a 1280 by 720 screen with two games queued, when there is nothing to measure.
                double across = -353, up = -139;
                try
                {
                    if (icon != null && icon.ActualWidth > 0)
                    {
                        var to = icon.TransformToVisual(this).TransformPoint(new Point(icon.ActualWidth / 2, icon.ActualHeight / 2));
                        var from = stage.TransformToVisual(this).TransformPoint(new Point(OrbSize / 2, OrbSize / 2));
                        across = to.X - from.X;
                        up = to.Y - settle.Y - from.Y;
                    }
                }
                catch (Exception ex) { DebugLogger.Log($"[Sleep] couldn't place the light on the download heading: {ex.Message}"); }
                late.Add(at, "X", 0, across, 1020, 380, easeOut: true);
                late.Add(at, "Y", 0, up, 1020, 380, easeOut: true);
            };
        }

        /// <summary>A pale light with a glow around it, swelling as it breathes in. It sits in a stage of its own size.</summary>
        private static (Grid Stage, Grid Orb, ScaleTransform Scale, TranslateTransform At, Ellipse Halo) BreatheIn(Motion motion, double core)
        {
            var scale = new ScaleTransform { ScaleX = 0.5, ScaleY = 0.5, CenterX = OrbSize / 2, CenterY = OrbSize / 2 };
            var at = new TranslateTransform();
            var halo = new Ellipse { Fill = Halo(0xDD, 0xE4, 0xDF) };
            var orb = new Grid
            {
                Width = OrbSize, Height = OrbSize, Opacity = 0, RenderTransform = new TransformGroup { Children = { scale, at } },
                Children = { halo, new Ellipse { Width = core, Height = core, Fill = Pale() } },
            };
            var stage = new Grid { Width = OrbSize, Height = OrbSize, HorizontalAlignment = HorizontalAlignment.Center, Children = { orb } };
            motion.Add(orb, "Opacity", 0, 1, 60, 300);
            motion.Scale(scale, 0.5, 1.1, 60, 560, easeOut: true);
            return (stage, orb, scale, at, halo);
        }

        /// <summary>A ring let go from the light: it widens to <paramref name="to"/> times its size and fades.</summary>
        private static void Ring(Motion motion, Grid stage, Brush brush, int at, double to)
        {
            var widen = new ScaleTransform();
            var ring = new Ellipse
            {
                Width = 80, Height = 80, Stroke = brush, StrokeThickness = 2, Opacity = 0,
                RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = widen,
            };
            stage.Children.Add(ring);
            motion.Add(ring, "Opacity", 0, 0.55, at, 100);
            motion.Scale(widen, 1, to, at, 720, easeOut: true);
            motion.Add(ring, "Opacity", 0.55, 0, at + 120, 600);
        }

        // ── Sundown ─────────────────────────────────────────────────────

        private const double SkyWidth = 280, SkyHeight = 180;

        /// <summary>A disc sets behind a horizon, a few stars come out, and it all dims away.</summary>
        private void SleepSundown(Motion motion, bool downloadsPaused)
        {
            var (group, sky, groupScale, _) = Sunset(motion, sinkAt: 300, sinkMs: 760);
            // Places are from the middle of the horizon.
            (double X, double Y, double Size)[] stars = { (-86, -96, 4), (78, -112, 5), (104, -52, 3), (-52, -140, 3) };
            for (int i = 0; i < stars.Length; i++)
            {
                var (x, y, size) = stars[i];
                var star = new Ellipse
                {
                    Width = size, Height = size, Fill = Pale(), Opacity = 0,
                    HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(SkyWidth / 2 + x - size / 2, SkyHeight + y - size / 2, 0, 0),
                };
                sky.Children.Add(star);
                motion.Add(star, "Opacity", 0, 0.9, 620 + i * 110, 260);
            }

            var label = SleepLabel(downloadsPaused);
            label.Margin = new Thickness(0, 38, 0, 0);
            label.Opacity = 0;
            group.Children.Add(label);
            motion.Add(label, "Opacity", 0, 1, 180, 300);
            motion.Add(group, "Opacity", 1, 0, 1140, 380);
            motion.Scale(groupScale, 1, 0.94, 1140, 380);
        }

        /// <summary>The disc sets sooner, and green streaks go on falling into the horizon, which turns green.</summary>
        private void IntroSundown(Motion motion)
        {
            var (group, sky, _, horizon) = Sunset(motion, sinkAt: 160, sinkMs: 460);
            double[] across = { 0, -40, 40 };
            for (int i = 0; i < across.Length; i++)
            {
                int at = 380 + i * 140;
                var squash = new ScaleTransform();
                var fall = new TranslateTransform { Y = -80 };
                var streak = new Rectangle
                {
                    Width = 4, Height = 26, RadiusX = 2, RadiusY = 2, Fill = Green(), Opacity = 0,
                    HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                    // It lands just above the horizon and is flattened into it.
                    Margin = new Thickness(SkyWidth / 2 + across[i] - 2, SkyHeight - 34, 0, 0),
                    RenderTransformOrigin = new Point(0.5, 1), RenderTransform = new TransformGroup { Children = { squash, fall } },
                };
                sky.Children.Add(streak);
                motion.Add(streak, "Opacity", 0, 1, at, 100);
                motion.Add(fall, "Y", -80, 0, at, 300, easeOut: true);
                motion.Add(squash, "ScaleY", 1, 0, at + 250, 120);
                motion.Add(streak, "Opacity", 1, 0, at + 300, 80);
            }
            var lit = new Rectangle { RadiusX = 1, RadiusY = 1, Fill = Green(), Opacity = 0 };
            horizon.Children.Add(lit);
            motion.Add(lit, "Opacity", 0, 1, 620, 240);

            var label = IntroLabel();
            label.Margin = new Thickness(0, 38, 0, 0);
            group.Children.Add(label);
            motion.Add(group, "Opacity", 1, 0, 1020, 220);
        }

        /// <summary>
        /// A piece of sky over a horizon line, with a glowing disc that sinks behind the line: the sky is cut off at
        /// the horizon, so the disc goes out of sight as it passes.
        /// </summary>
        private (StackPanel Group, Grid Sky, ScaleTransform GroupScale, Grid Horizon) Sunset(Motion motion, int sinkAt, int sinkMs)
        {
            var sink = new TranslateTransform();
            var sun = new Grid
            {
                Width = 220, Height = 220, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
                // The disc's lower edge starts a little above the horizon. Its glow reaches below it, where the
                // negative margin lets it be laid out whole.
                Margin = new Thickness(0, 11, 0, -60), RenderTransform = sink,
                Children = { new Ellipse { Fill = Halo(0xDD, 0xE4, 0xDF) }, new Ellipse { Width = 84, Height = 84, Fill = Pale() } },
            };
            var sky = new Grid
            {
                Width = SkyWidth, Height = SkyHeight, Clip = new RectangleGeometry { Rect = new Rect(0, 0, SkyWidth, SkyHeight) },
                Children = { sun },
            };
            var draw = new ScaleTransform { ScaleX = 0 };
            var horizon = new Grid
            {
                Width = SkyWidth, Height = 2,
                Children = { new Rectangle { RadiusX = 1, RadiusY = 1, Fill = Solid(0xFF, 0x74, 0x7F, 0x78), RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = draw } },
            };
            var groupScale = new ScaleTransform();
            var group = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                // Lifted so the horizon, not the words under it, is near the middle of the screen.
                Margin = new Thickness(0, 0, 0, 70), Opacity = 0,
                RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = groupScale,
                Children = { sky, horizon },
            };
            _content.Children.Add(group);
            motion.Add(group, "Opacity", 0, 1, 60, 280);
            motion.Add(draw, "ScaleX", 0, 1, 100, 420, easeOut: true);
            motion.Add(sink, "Y", 0, 106, sinkAt, sinkMs);
            motion.Add(sun, "Opacity", 1, 0, sinkAt + sinkMs - 80, 300);
            return (group, sky, groupScale, horizon);
        }

        // ── From the button ─────────────────────────────────────────────

        /// <summary>The radius the black is drawn at before it is scaled to reach the far corner of the screen.</summary>
        private const double InkRadius = 800;

        /// <summary>
        /// Black pours out of the power button's corner with a ripple on its edge, while the screen's edge dips
        /// under the button as it does for a press. Returns the pour itself, which needs the screen measured.
        /// </summary>
        private Action<Motion>? SleepButton(Motion motion, bool covered, bool downloadsPaused)
        {
            var late = Pour(motion, covered);
            var hint = BuildPowerButtonHint(motion, 0, 0, out var pop, pressedOut: true, labelFromMs: -1);
            _content.Children.Add(hint);
            motion.Add(pop, "ScaleY", 1, 0, 1100, 300);
            motion.Add(hint, "Opacity", 1, 0, 1140, 360);

            var rise = new TranslateTransform { Y = 10 };
            var label = SleepLabel(downloadsPaused);
            label.VerticalAlignment = VerticalAlignment.Center;
            label.RenderTransform = rise;
            label.Opacity = 0;
            _content.Children.Add(label);
            motion.Add(label, "Opacity", 0, 1, 380, 280);
            motion.Add(rise, "Y", 10, 0, 380, 400, easeOut: true);
            motion.Add(label, "Opacity", 1, 0, 1140, 360);
            return late;
        }

        /// <summary>The same pour. The dip under the button stays, and becomes the download screen's hint.</summary>
        private Action<Motion>? IntroButton(Motion motion, bool covered, int until)
        {
            var late = Pour(motion, covered);
            _content.Children.Add(BuildPowerButtonHint(motion, 0, until, out _, pressedOut: true, labelFromMs: DetailsAt));
            IntroTray(motion, 220);
            return late;
        }

        /// <summary>
        /// A black disc centred on the power button that grows until it covers the screen, with a pale ring on its
        /// edge and a second one following. Nothing when the black is already up. Returns the growing, which depends
        /// on the screen's size.
        /// </summary>
        private Action<Motion>? Pour(Motion motion, bool covered)
        {
            if (covered) return null;
            var grow = new ScaleTransform { ScaleX = 0, ScaleY = 0 };
            var rippleGrow = new ScaleTransform { ScaleX = 0, ScaleY = 0 };
            var echoGrow = new ScaleTransform { ScaleX = 0, ScaleY = 0 };
            var ripple = Disc(rippleGrow, null, Pale());
            var echo = Disc(echoGrow, null, Pale());
            ripple.Opacity = echo.Opacity = 0;

            var spot = UnderPowerButton();
            foreach (var part in new[] { Disc(grow, Black(), null), ripple, echo })
            {
                Grid.SetColumn(part, 1);
                spot.Children.Add(part);
            }
            _content.Children.Add(spot);
            motion.Add(ripple, "Opacity", 0, 0.6, 40, 60);
            motion.Add(ripple, "Opacity", 0.6, 0, 180, 360);
            motion.Add(echo, "Opacity", 0, 0.35, 260, 60);
            motion.Add(echo, "Opacity", 0.35, 0, 400, 560);
            motion.Add(_veil, "Opacity", 0, 1, 600, 1);

            return late =>
            {
                double width = ActualWidth > 0 ? ActualWidth : 1280, height = ActualHeight > 0 ? ActualHeight : 720;
                // From the button, on the top edge, to the far bottom corner, and a little over.
                double across = width * (1 - PowerButtonInset);
                double reach = Math.Sqrt(across * across + height * height) / InkRadius * 1.03;
                late.Scale(grow, 0, reach, 40, 560, easeOut: true);
                late.Scale(rippleGrow, 0, reach, 40, 560, easeOut: true);
                late.Scale(echoGrow, 0, reach * 0.55, 260, 760, easeOut: true);
            };

            // Centred on the middle of the top edge of its column: the negative margins give it room to be laid out whole.
            static Ellipse Disc(ScaleTransform scale, Brush? fill, Brush? stroke) => new()
            {
                Width = InkRadius * 2, Height = InkRadius * 2, Fill = fill, Stroke = stroke, StrokeThickness = 1,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(-InkRadius),
                RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = scale,
            };
        }

        // ── Moon ────────────────────────────────────────────────────────

        /// <summary>A pale disc that a shadow slides across until a crescent is left, with a few stars coming out.</summary>
        private void SleepMoon(Motion motion, bool downloadsPaused)
        {
            var disc = new Ellipse { Width = 84, Height = 84, Fill = Pale() };
            var halo = new Ellipse { Width = 220, Height = 220, Opacity = 0, Fill = Halo(0xDD, 0xE4, 0xDF, 0x30) };
            var shadowAt = new TranslateTransform { X = 96, Y = -96 };
            var shadow = new Ellipse { Width = 84, Height = 84, Fill = Black(), RenderTransform = shadowAt, Opacity = 0 };
            // The glow goes over the shadow, or the shadow would show as a dark bite out of it.
            var moon = new Grid { Width = 220, Height = 220, Children = { disc, shadow, halo } };

            var stars = new[] { Star(62, -58, 5), Star(88, -8, 3.5), Star(-74, -44, 3) };
            foreach (var star in stars) moon.Children.Add(star);

            var label = SleepLabel(downloadsPaused);
            label.Opacity = 0;
            var rise = new TranslateTransform { Y = 14 };
            var scale = new ScaleTransform { CenterX = 110, CenterY = 150 };
            var group = new StackPanel
            {
                Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Opacity = 0, RenderTransform = new TransformGroup { Children = { scale, rise } },
                Children = { moon, label },
            };
            _content.Children.Add(group);

            motion.Add(group, "Opacity", 0, 1, 60, 280);
            motion.Add(rise, "Y", 14, 0, 60, 420, easeOut: true);
            motion.Add(halo, "Opacity", 0, 1, 200, 500);
            motion.Add(label, "Opacity", 0, 1, 180, 300);
            // The shadow only shows once the black behind it is solid, so it is never seen as a disc of its own.
            motion.Add(shadow, "Opacity", 0, 1, 250, 1);
            motion.Add(shadowAt, "X", 96, 26, 260, 620, easeOut: true);
            motion.Add(shadowAt, "Y", -96, -18, 260, 620, easeOut: true);
            for (int i = 0; i < stars.Length; i++) motion.Add(stars[i], "Opacity", 0, 0.9, 560 + i * 110, 260);
            // Everything settles and dims away, leaving black for the screen to turn off on.
            motion.Add(group, "Opacity", 1, 0, 1140, 380);
            motion.Scale(scale, 1, 0.94, 1140, 380);

            static Ellipse Star(double x, double y, double size) => new()
            {
                Width = size, Height = size, Opacity = 0, Fill = Pale(),
                RenderTransform = new TranslateTransform { X = x, Y = y },
            };
        }

        /// <summary>An arrow dropping into a tray, twice, over "Entering download mode". Gone by the download screen.</summary>
        /// <param name="from">When it starts to appear.</param>
        private void IntroTray(Motion motion, int from)
        {
            var drop = new TranslateTransform { Y = -16 };
            var arrow = new Grid
            {
                Width = 56, Height = 56, RenderTransform = drop, Opacity = 0,
                Children =
                {
                    new Line { X1 = 28, Y1 = 6, X2 = 28, Y2 = 34, Stroke = Green(), StrokeThickness = 4, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round },
                    Outline(Green(), (16, 23), (28, 35), (40, 23)),
                },
            };
            var tray = Outline(Solid(0xFF, 0xD5, 0xDB, 0xD7), (8, 38), (8, 50), (48, 50), (48, 38));
            var icon = new Grid { Width = 56, Height = 56, HorizontalAlignment = HorizontalAlignment.Center, Children = { tray, arrow } };
            var intro = new StackPanel
            {
                Spacing = 18, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Opacity = 0,
                Children = { icon, IntroLabel() },
            };
            _content.Children.Add(intro);
            motion.Add(intro, "Opacity", 0, 1, from, 260);
            for (int i = 0; i < 2; i++)
            {
                int at = from + 100 + i * 420;
                motion.Add(arrow, "Opacity", 0, 1, at, 140);
                motion.Add(drop, "Y", -16, 0, at, 320, easeOut: true);
                if (i == 0) motion.Add(arrow, "Opacity", 1, 0, at + 330, 80);
            }
            motion.Add(intro, "Opacity", 1, 0, 1000, 240);
        }

        // ── Shared parts ────────────────────────────────────────────────

        /// <summary>"Going to sleep", with "Downloads paused" under it when download mode was cut short.</summary>
        private static StackPanel SleepLabel(bool downloadsPaused)
        {
            var label = new StackPanel { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center, IsHitTestVisible = false };
            label.Children.Add(new TextBlock
            {
                Text = L10n.Get("GoingToSleep"), FontSize = 24, FontWeight = FontWeights.SemiBold,
                Foreground = Solid(0xFF, 0xD5, 0xDB, 0xD7), HorizontalAlignment = HorizontalAlignment.Center,
            });
            if (downloadsPaused)
                label.Children.Add(new TextBlock
                {
                    Text = L10n.Get("DownloadsPaused"), FontSize = 15, Foreground = Solid(0xFF, 0x74, 0x7F, 0x78),
                    HorizontalAlignment = HorizontalAlignment.Center,
                });
            return label;
        }

        private static TextBlock IntroLabel() => new()
        {
            Text = L10n.Get("EnteringDownloadMode"), FontSize = 24, FontWeight = FontWeights.SemiBold,
            Foreground = Solid(0xFF, 0xD5, 0xDB, 0xD7), HorizontalAlignment = HorizontalAlignment.Center, IsHitTestVisible = false,
        };

        /// <summary>A picture with its words under it, in the middle of the screen.</summary>
        private static StackPanel Centered(FrameworkElement picture, FrameworkElement words) => new()
        {
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Children = { picture, words },
        };

        /// <summary>A glow: the colour at a fifth of full strength in the middle, fading to nothing at the edge.</summary>
        private static RadialGradientBrush Halo(byte r, byte g, byte b, byte alpha = 0x33) => new()
        {
            GradientStops =
            {
                new GradientStop { Color = Color.FromArgb(alpha, r, g, b), Offset = 0.25 },
                new GradientStop { Color = Color.FromArgb(0x00, r, g, b), Offset = 1 },
            },
        };

        private static SolidColorBrush Pale() => Solid(0xFF, 0xDD, 0xE4, 0xDF);
        private static SolidColorBrush Green() => Solid(0xFF, 0x84, 0xE0, 0x8C);
        private static SolidColorBrush Black() => new(Colors.Black);
    }
}
