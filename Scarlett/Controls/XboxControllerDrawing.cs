using Microsoft.UI.Xaml;
using Scarlett.Models;
using System.Collections.Generic;
using static Scarlett.Controls.ControllerMapPreview;
using static Scarlett.Controls.LineDrawing;

namespace Scarlett.Controls
{
    /// <summary>
    /// A line drawing of the Xbox Wireless Controller, for a controller that isn't part of the device: a front view,
    /// and a top view for the bumpers and triggers. It is Scarlett's own drawing (Microsoft's product pictures can't
    /// be shipped with the app), laid out after the views in Microsoft's guide to the controller:
    ///   https://support.xbox.com/en-US/help/hardware-network/controller/get-to-know-your-xbox-series-x-s-controller
    /// </summary>
    internal static class XboxControllerDrawing
    {
        // The right half of the body: across the top, round the shoulder, down the outside of the grip, round its
        // end, back up its inside, and along the bottom edge to the middle.
        private static readonly string Body = Symmetric(34,
            (460, 32, 505, 33, 535, 40),
            (568, 48, 590, 66, 604, 96),
            (620, 132, 636, 188, 638, 236),
            (640, 282, 628, 332, 596, 332),
            (570, 332, 554, 312, 542, 288),
            (528, 262, 510, 246, 482, 246),
            (455, 246, 428, 246, 400, 246));

        /// <summary>The front of the controller. <paramref name="thumbnail"/> keeps only the outline and the sticks.</summary>
        internal static FrameworkElement Front(bool thumbnail = false) => LineDrawing.Front(DrawFront, thumbnail);

        /// <summary>The controller with one button picked out and what it sends, as Controller settings shows it.</summary>
        internal static FrameworkElement Create(GamepadInputId? selected, ISet<GamepadInputId> mapped, string? buttonName, string? key) =>
            LineDrawing.Create(DrawFront, DrawTop, selected, mapped, buttonName, key);

        /// <summary>Draws the front view (for the Controller panel's own picture, <see cref="LineDrawing.FrontView"/>).</summary>
        internal static void DrawFront(Pen p)
        {
            p.Shell(Body);
            p.MarkPair("M208,76 C270,46 340,52 381,70", 1.4);          // lower edge of the top plate
            p.MarkPair("M194,150 C183,200 180,268 200,316", 1.4);      // grip
            p.Stick(GamepadInputId.LS, "LS", 269, 117, 34, 25);
            p.DPad(333, 189, 9.5, 30, 38);
            p.Fixed(Circle(400, 74, 19)); p.Ring(400, 74, 11);         // Xbox button
            p.Fixed(Circle(360, 118, 9.5));                            // View
            p.Mark("M356.5,115 L361,115 L361,119.5 L356.5,119.5 Z M359,117 L363.5,117 L363.5,121.5", 1);
            p.Fixed(Circle(440, 118, 9.5));                            // Menu
            p.Mark("M436.5,115.5 L443.5,115.5 M436.5,118 L443.5,118 M436.5,120.5 L443.5,120.5", 1);
            p.Small(400, 148, 0, 22, 12);                              // Share
            p.Face(531, 117, 34, 15.5);
            p.Stick(GamepadInputId.RS, "RS", 467, 189, 34, 25);
        }

        private static void DrawTop(Pen p)
        {
            const string trigger = "M184,97 C182,72 202,50 232,50 C262,50 284,68 288,93 L288,97 Z";
            p.StickEnd(269, 152);
            p.StickEnd(467, 152);
            p.Shell(Box(166, 96, 468, 56, 26));
            p.Shoulders(trigger, Box(176, 104, 150, 24, 9), 236, 78, 251, 116);
            p.Fixed(Circle(356, 118, 5));                              // pair
            p.Small(400, 118, 0, 28, 10);                              // USB-C
        }
    }
}
