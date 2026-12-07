using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Windows.UI;
using static Scarlett.Controls.ControllerMapPreview;

namespace Scarlett.Controls
{
    /// <summary>
    /// Scarlett's own line drawings of the devices it has no picture for: the Legion Go models (LegionDrawing) and
    /// the Xbox controller (XboxControllerDrawing). A device is a front view, and a top view for the bumpers and
    /// triggers. Every view is drawn with a <see cref="Pen"/> on an 800 × 350 canvas, the size of the Ally pictures
    /// the drawings stand in for.
    /// </summary>
    internal static class LineDrawing
    {
        internal const double Width = 800, Height = 350;
        private const double TopViewOffset = 75; // the top views are drawn 200 high

        // Internal so the Controller panel's own marks (shoulder tabs, back paddles) match the drawings.
        internal static readonly Color Line = C(0xB8, 0xC4, 0xBD), Detail = C(0x6F, 0x7B, 0x75), Body = C(0x12, 0x17, 0x14),
            Glass = C(0x0A, 0x0D, 0x0B), Idle = C(0x1A, 0x20, 0x1D), Mapped = C(0x32, 0x3D, 0x38), Bright = C(0xE6, 0xEB, 0xE8);
        private static readonly ISet<GamepadInputId> NoneMapped = new HashSet<GamepadInputId>();

        /// <summary>
        /// The front of a device. <paramref name="thumbnail"/> keeps only the outline, with lines heavy enough to
        /// survive being shown a few dozen pixels high.
        /// </summary>
        internal static FrameworkElement Front(Action<Pen> front, bool thumbnail = false)
        {
            var canvas = new Canvas { Width = Width, Height = Height, IsHitTestVisible = false };
            front(new Pen(canvas, null, NoneMapped, thumbnail));
            return canvas;
        }

        /// <summary>
        /// The front of a device for the Controller panel: every button in <paramref name="selected"/> lit up, the
        /// <paramref name="mapped"/> ones a shade lighter, and the centre of each front button written to
        /// <paramref name="anchors"/> (in the 800 × 350 frame) so labels can be connected to it.
        /// </summary>
        internal static Canvas FrontView(Action<Pen> front, ISet<GamepadInputId> selected, ISet<GamepadInputId> mapped,
            IDictionary<GamepadInputId, Windows.Foundation.Point> anchors)
        {
            var canvas = new Canvas { Width = Width, Height = Height, IsHitTestVisible = false };
            front(new Pen(canvas, null, mapped, false, selected) { Anchors = anchors });
            return canvas;
        }

        /// <summary>
        /// A device with one button picked out and what it sends, as Controller settings shows it: the top view for
        /// bumpers and triggers, the front otherwise.
        /// </summary>
        internal static FrameworkElement Create(Action<Pen> front, Action<Pen> top, GamepadInputId? selected,
            ISet<GamepadInputId> mapped, string? buttonName, string? key)
        {
            bool fromAbove = selected is GamepadInputId.LB or GamepadInputId.RB or GamepadInputId.LT or GamepadInputId.RT;
            var view = new Canvas { Width = Width, Height = Height, IsHitTestVisible = false };
            if (fromAbove)
            {
                var raised = new Canvas { Width = Width, Height = Height - TopViewOffset };
                Canvas.SetTop(raised, TopViewOffset);
                view.Children.Add(raised);
                top(new Pen(raised, selected, mapped, false));
            }
            else front(new Pen(view, selected, mapped, false));
            if (selected is not { } input) return view;

            var content = new StackPanel { Width = Width, Spacing = 10 };
            content.Children.Add(view);
            content.Children.Add(new TextBlock
            {
                Text = buttonName ?? input.ToString(), FontSize = 23, FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
            });
            content.Children.Add(KeyCap(key, 28, 72, 46));
            return content;
        }

        /// <summary>Draws onto one canvas, lighting up the selected and mapped buttons.</summary>
        /// <param name="selectedSet">More buttons to light up as selected (a group such as A B X Y), besides <paramref name="selected"/>.</param>
        internal sealed class Pen(Canvas canvas, GamepadInputId? selected, ISet<GamepadInputId> mapped, bool thumbnail,
            ISet<GamepadInputId>? selectedSet = null)
        {
            /// <summary>When set, the centre of every front button drawn (sticks, D-pad arms, face buttons) is written here.</summary>
            public IDictionary<GamepadInputId, Windows.Foundation.Point>? Anchors { get; init; }

            private bool On(GamepadInputId id) => id == selected || selectedSet?.Contains(id) == true;

            private void Anchor(GamepadInputId id, double x, double y)
            {
                if (Anchors != null) Anchors[id] = new Windows.Foundation.Point(x, y);
            }

            /// <summary>The device's body: one outline, or with <paramref name="both"/> a left controller and its mirror image.</summary>
            public void Shell(string data, bool both = false)
            {
                Draw(data, Body, Line, thumbnail ? 9 : 2);
                if (both) Draw(Mirror(data, Width), Body, Line, thumbnail ? 9 : 2);
            }

            public void Screen(string data, bool outer = false) =>
                Draw(data, Glass, outer ? Line : Detail, thumbnail ? 6 : outer ? 1.6 : 1.5);

            /// <summary>A control that can't be mapped: the Legion buttons, the Xbox button, View, Menu, a touchpad.</summary>
            public void Fixed(string data) { if (!thumbnail) Draw(data, Idle, Detail, 1.4); }

            public void Mark(string data, double width = 2) { if (!thumbnail) Draw(data, null, Detail, width); }

            /// <summary>The same mark on both sides of the device.</summary>
            public void MarkPair(string data, double width = 2)
            {
                Mark(data, width);
                Mark(Mirror(data, Width), width);
            }

            public void Ring(double cx, double cy, double r) => Mark(Circle(cx, cy, r), 1.2);
            public void Hole(double cx, double cy, double r) { if (!thumbnail) Draw(Circle(cx, cy, r), Glass, Detail, 1.2); }
            public void Small(double cx, double cy, double angle, double w, double h) => Fixed(Pill(cx, cy, w, h, angle));

            public void SmallPair(double cx, double cy, double angle, double w, double h)
            {
                Small(cx, cy, angle, w, h);
                Small(Width - cx, cy, -angle, w, h);
            }

            public void Part(GamepadInputId id, string data, string? label = null, double lx = 0, double ly = 0, double fontSize = 10)
            {
                if (thumbnail) return;
                bool on = On(id), isMapped = mapped.Contains(id);
                if (label != null) Anchor(id, lx, ly);
                if (on) Add(canvas, ControllerMapPreview.Shape(data, null, new SolidColorBrush(C(0x84, 0xE0, 0x8C, 0x59)), 9, round: true));
                Draw(data, on ? Accent : isMapped ? Mapped : Idle, on ? Accent : isMapped ? Bright : Line, 1.6);
                if (label == null) return;
                var text = new TextBlock
                {
                    Text = label, FontSize = fontSize, FontWeight = FontWeights.Bold, Width = fontSize * 4,
                    TextAlignment = TextAlignment.Center, IsHitTestVisible = false,
                    Foreground = new SolidColorBrush(on ? AccentDark : isMapped ? Bright : C(0x8A, 0x94, 0x8E)),
                };
                Canvas.SetLeft(text, lx - fontSize * 2);
                Canvas.SetTop(text, ly - fontSize * 0.68);
                canvas.Children.Add(text);
            }

            public void Stick(GamepadInputId id, string label, double cx, double cy, double well, double cap)
            {
                if (thumbnail) { Draw(Circle(cx, cy, cap), Line, null, 0); return; }
                Draw(Circle(cx, cy, well), Glass, Detail, 1.5);
                Part(id, Circle(cx, cy, cap), label, cx, cy, 11);
                Draw(Circle(cx, cy, cap * 0.68), null, On(id) ? C(0x0B, 0x1A, 0x0C, 0x59) : Detail, 1.2);
            }

            /// <param name="disc">Radius of the round plate under the cross, where the model has one.</param>
            public void DPad(double cx, double cy, double halfWidth, double length, double disc = 0)
            {
                if (thumbnail) return;
                if (disc > 0) Draw(Circle(cx, cy, disc), Glass, Detail, 1.5);
                Part(GamepadInputId.DPadUp, Arm(cx, cy, halfWidth, length, 0));
                Part(GamepadInputId.DPadRight, Arm(cx, cy, halfWidth, length, 1));
                Part(GamepadInputId.DPadDown, Arm(cx, cy, halfWidth, length, 2));
                Part(GamepadInputId.DPadLeft, Arm(cx, cy, halfWidth, length, 3));
                double reach = length * 0.6;
                Anchor(GamepadInputId.DPadUp, cx, cy - reach);
                Anchor(GamepadInputId.DPadRight, cx + reach, cy);
                Anchor(GamepadInputId.DPadDown, cx, cy + reach);
                Anchor(GamepadInputId.DPadLeft, cx - reach, cy);
            }

            public void Face(double cx, double cy, double gap, double r, double ring = 0)
            {
                if (ring > 0) Ring(cx, cy, ring);
                Part(GamepadInputId.Y, Circle(cx, cy - gap, r), "Y", cx, cy - gap, r * 1.1);
                Part(GamepadInputId.A, Circle(cx, cy + gap, r), "A", cx, cy + gap, r * 1.1);
                Part(GamepadInputId.X, Circle(cx - gap, cy, r), "X", cx - gap, cy, r * 1.1);
                Part(GamepadInputId.B, Circle(cx + gap, cy, r), "B", cx + gap, cy, r * 1.1);
            }

            /// <summary>Both triggers and bumpers of a top view, from the left one's shapes.</summary>
            public void Shoulders(string trigger, string bumper, double tx, double ty, double bx, double by)
            {
                Part(GamepadInputId.LT, trigger, "LT", tx, ty, 12);
                Part(GamepadInputId.RT, Mirror(trigger, Width), "RT", Width - tx, ty, 12);
                Part(GamepadInputId.LB, bumper, "LB", bx, by, 11);
                Part(GamepadInputId.RB, Mirror(bumper, Width), "RB", Width - bx, by, 11);
            }

            /// <summary>One stick seen end on, below the front edge of a top view.</summary>
            public void StickEnd(double x, double y) =>
                Draw(Inv($"M{x - 5},{y} L{x - 5},{y + 9} L{x - 13},{y + 9} L{x - 13},{y + 15} L{x + 13},{y + 15} L{x + 13},{y + 9} L{x + 5},{y + 9} L{x + 5},{y}"),
                    Body, Detail, 1.4);

            /// <summary>Both sticks seen end on, where they sit the same distance from each side.</summary>
            public void StickEnds(double x, double y)
            {
                StickEnd(x, y);
                StickEnd(Width - x, y);
            }

            /// <summary>A speaker grille: rows of dots, each row shifted by <paramref name="slant"/>.</summary>
            public void Dots(double x, double y, double slant, int columns, int rows)
            {
                if (thumbnail) return;
                var data = new StringBuilder();
                for (int row = 0; row < rows; row++)
                    for (int column = 0; column < columns; column++)
                        data.Append(Circle(x + column * 6.5 + row * slant, y + row * 6.5, 1.3));
                Draw(data.ToString(), Detail, null, 0);
            }

            /// <summary>Air vents: a grid of slots.</summary>
            public void Slots(double x, double y, double w, double h, int columns, int rows, double gap)
            {
                if (thumbnail) return;
                for (int row = 0; row < rows; row++)
                    for (int column = 0; column < columns; column++)
                        Draw(Box(x + column * (w + gap), y + row * (h + gap), w, h, h / 2), Glass, Detail, 1.2);
            }

            private void Draw(string data, Color? fill, Color? stroke, double width) =>
                Add(canvas, ControllerMapPreview.Shape(data, fill is { } f ? new SolidColorBrush(f) : null,
                    stroke is { } s ? new SolidColorBrush(s) : null, width, round: true));
        }

        // ------------------------------------------------------------------ path data

        internal static string Box(double x, double y, double w, double h, double r) =>
            Inv($"M{x + r},{y} L{x + w - r},{y} Q{x + w},{y} {x + w},{y + r} L{x + w},{y + h - r} Q{x + w},{y + h} {x + w - r},{y + h} ") +
            Inv($"L{x + r},{y + h} Q{x},{y + h} {x},{y + h - r} L{x},{y + r} Q{x},{y} {x + r},{y} Z");

        /// <summary>A rounded bar centred on a point and turned by <paramref name="angle"/> degrees.</summary>
        internal static string Pill(double cx, double cy, double w, double h, double angle)
        {
            double t = angle * Math.PI / 180, ux = Math.Cos(t), uy = Math.Sin(t), nx = -uy, ny = ux;
            double d = (w - h) / 2, r = h / 2;
            double ax = cx - ux * d, ay = cy - uy * d, bx = cx + ux * d, by = cy + uy * d;
            static string P(double x, double y) => string.Create(CultureInfo.InvariantCulture, $"{x:0.#},{y:0.#}");
            return Inv($"M{P(ax + nx * r, ay + ny * r)} L{P(bx + nx * r, by + ny * r)} A{r},{r} 0 0 0 {P(bx - nx * r, by - ny * r)} ") +
                   Inv($"L{P(ax - nx * r, ay - ny * r)} A{r},{r} 0 0 0 {P(ax + nx * r, ay + ny * r)} Z");
        }

        /// <summary>One arm of a D-pad, pointed at the centre: up, turned clockwise by <paramref name="quarter"/> quarter turns.</summary>
        internal static string Arm(double cx, double cy, double w, double length, int quarter)
        {
            string P(double x, double y)
            {
                var (tx, ty) = quarter switch { 0 => (x, y), 1 => (-y, x), 2 => (-x, -y), _ => (y, -x) };
                return string.Create(CultureInfo.InvariantCulture, $"{cx + tx},{cy + ty}");
            }
            const double r = 3;
            return $"M{P(-w, -w)} L{P(-w, -length + r)} Q{P(-w, -length)} {P(-w + r, -length)} L{P(w - r, -length)} " +
                   $"Q{P(w, -length)} {P(w, -length + r)} L{P(w, -w)} L{P(0, 0)} Z";
        }

        /// <summary>
        /// A closed outline that is the same on both sides, from its right half: curves from the top of the centre
        /// line (at <paramref name="top"/>) round to the bottom of it. The left half is their mirror image.
        /// </summary>
        internal static string Symmetric(double top, params (double X1, double Y1, double X2, double Y2, double X, double Y)[] right)
        {
            var data = new StringBuilder(Inv($"M{Width / 2},{top}"));
            foreach (var curve in right)
                data.Append(Inv($" C{curve.X1},{curve.Y1} {curve.X2},{curve.Y2} {curve.X},{curve.Y}"));
            for (int i = right.Length - 1; i >= 0; i--)
            {
                var curve = right[i];
                var (x, y) = i > 0 ? (right[i - 1].X, right[i - 1].Y) : (Width / 2, top);
                data.Append(Inv($" C{Width - curve.X2},{curve.Y2} {Width - curve.X1},{curve.Y1} {Width - x},{y}"));
            }
            return data.Append(" Z").ToString();
        }
    }
}
