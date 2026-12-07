using Microsoft.UI.Xaml;
using Scarlett.Models;
using System;
using System.Collections.Generic;
using static Scarlett.Controls.ControllerMapPreview;
using static Scarlett.Controls.LineDrawing;

namespace Scarlett.Controls
{
    /// <summary>
    /// Line drawings of the Lenovo Legion Go models, for setup and Controller settings: a front view, and a top view
    /// for the bumpers and triggers. They are Scarlett's own drawings (Lenovo's product pictures can't be shipped with
    /// the app), laid out after the front and top views in Lenovo's user guides:
    ///   Legion Go     https://download.lenovo.com/pccbbs/pubs/legion_go_8apu1/user_guide/en/index.html
    ///   Legion Go 2   https://download.lenovo.com/pccbbs/pubs/legion_go_8/user_guide/en/index.html
    ///   Legion Go S   https://download.lenovo.com/pccbbs/pubs/legion_go_s_8arp1/user_guide/en/go_s_win.html
    /// </summary>
    internal static class LegionDrawing
    {
        // Keyed by LegionModel.Id, which is also the device profile's id.
        private static readonly Dictionary<string, (Action<Pen> Front, Action<Pen> Top)> Models = new()
        {
            ["legion-go"] = (GoFront, GoTop),
            ["legion-go-2"] = (Go2Front, Go2Top),
            ["legion-go-s"] = (GoSFront, GoSTop),
        };

        internal static bool Has(string? profileId) => profileId != null && Models.ContainsKey(profileId);

        /// <summary>What draws the front view (for <see cref="LineDrawing.FrontView"/>), or null when the profile isn't a Legion Go.</summary>
        internal static Action<Pen>? FrontPen(string? profileId) =>
            profileId != null && Models.TryGetValue(profileId, out var model) ? model.Front : null;

        /// <summary>The front of the device, or null when it isn't a Legion Go.</summary>
        internal static FrameworkElement? Front(string? profileId, bool thumbnail = false) =>
            profileId != null && Models.TryGetValue(profileId, out var model) ? LineDrawing.Front(model.Front, thumbnail) : null;

        /// <summary>The device with one button picked out, as Controller settings shows it. Null when the profile isn't a Legion Go.</summary>
        internal static FrameworkElement? Create(string? profileId, GamepadInputId? selected, ISet<GamepadInputId> mapped,
            string? buttonName, string? key) =>
            profileId != null && Models.TryGetValue(profileId, out var model)
                ? LineDrawing.Create(model.Front, model.Top, selected, mapped, buttonName, key) : null;

        // ------------------------------------------------------------------ Legion Go

        private static void GoFront(Pen p)
        {
            p.Shell("M146.7,23 L92,23 C62,23 41,42 41,70 L44,204 L65,298 C68,310 76,316 88,318 L146.7,331 Z", both: true);
            p.Shell(Box(146.7, 20, 506.6, 311, 6));
            p.Screen(Box(170.7, 33, 458.6, 284, 3));
            p.SmallPair(120, 51, 45, 20, 9);                // Legion L, Legion R
            p.Stick(GamepadInputId.LS, "LS", 74, 87, 28, 21);
            p.DPad(109, 146, 8.5, 27);
            p.Small(109, 217, 0, 24, 8);                    // Menu
            p.Small(109, 252, 0, 24, 8);                    // View
            p.Face(716, 85, 20, 9.5, 36);
            p.Stick(GamepadInputId.RS, "RS", 684, 147, 28, 21);
            p.Fixed(Box(657, 187, 70, 70, 5));              // touchpad
        }

        private static void GoTop(Pen p)
        {
            const string trigger = "M46,112 C44,84 66,50 96,50 C124,50 146,72 149,100 L149,112 Z";
            const string bumper = "M44,112 L149,112 L149,138 L54,138 Q44,138 44,128 Z";
            p.StickEnds(80, 138);
            p.Shoulders(trigger, bumper, 97, 84, 97, 125);
            p.Shell(Box(149, 97, 502, 41, 4));
            p.Fixed(Circle(187, 126, 6)); p.Fixed(Circle(214, 126, 6));   // volume
            p.Small(257, 127, 0, 20, 8);                                  // USB-C
            p.Mark("M300,127 L328,127");                                  // microSD
            p.Slots(436, 105, 46, 9, 2, 2, 5);
            p.Dots(560, 104, 0, 5, 2);
            p.Hole(576, 127, 3.5);                                        // audio
            p.Fixed(Circle(610, 124, 9));                                 // power
        }

        // ------------------------------------------------------------------ Legion Go 2

        private static void Go2Front(Pen p)
        {
            p.Shell("M175,26 L152,22 C128,26 106,40 92,56 C80,68 74,80 74,96 L76,200 C76,236 84,262 100,284 C116,306 140,322 175,327 Z", both: true);
            p.Shell("M181,25 L619,25 Q628,25 628,34 L628,310 Q628,327 611,327 L189,327 Q172,327 172,310 L172,34 Q172,25 181,25 Z");
            p.Screen(Box(190, 37, 420, 280, 5));
            p.SmallPair(160, 51, -58, 17, 8);               // Legion L, Legion R
            p.SmallPair(157, 77, -58, 15, 7.5);             // View, Menu
            p.Stick(GamepadInputId.LS, "LS", 116.5, 92.5, 30, 23);
            p.DPad(134.5, 155.5, 7.5, 22, 29);
            p.Small(137.5, 211, 0, 19, 7.5);                // desktop
            p.Small(137.5, 239.5, 0, 19, 7.5);              // switch window
            p.Face(683.5, 94, 20, 9.5, 35);
            p.Stick(GamepadInputId.RS, "RS", 664, 155.5, 30, 23);
            p.Fixed(Box(636, 192, 54, 54, 7));              // touchpad
            p.Fixed(Box(722, 106, 6, 30, 3)); p.Fixed(Box(722, 160, 6, 30, 3)); // side buttons
        }

        private static void Go2Top(Pen p)
        {
            const string trigger = "M45,128 C42.6,88.6 65.7,52.6 91.4,50 C117,54 137.7,75.7 142.9,96.3 Z";
            const string bumper = "M45,133.6 L142.9,101.4 L149.3,153 L56,153 Q45,153 45,142 Z";
            p.StickEnds(92, 153);
            p.Shoulders(trigger, bumper, 96, 90, 104, 135);
            p.Shell(Box(149.3, 95, 501.4, 58, 5));
            p.Dots(178, 124, 0, 11, 3);
            p.Fixed(Circle(280, 123, 14)); p.Ring(280, 123, 8);           // power, fingerprint
            p.Slots(306, 103, 54, 19, 3, 2, 6);
            p.Small(507, 137, 0, 20, 8);                                  // USB-C
            p.Small(566, 107, 0, 30, 10); p.Small(600, 107, 0, 30, 10);   // volume
            p.Dots(545, 124, 0, 11, 3);
        }

        // ------------------------------------------------------------------ Legion Go S

        private static void GoSFront(Pen p)
        {
            p.Shell("M164,24 L636,24 C690,24 722,30 736,44 C752,70 760,120 760,170 C760,220 754,270 745,296 C736,320 716,328 676,328 " +
                    "L124,328 C84,328 64,320 55,296 C46,270 40,220 40,170 C40,120 48,70 64,44 C78,30 110,24 164,24 Z");
            p.Screen(Box(183, 26, 434, 293, 8), outer: true);
            p.Mark(Box(191, 36, 418, 271, 3), 1.2);
            p.Stick(GamepadInputId.LS, "LS", 115, 96, 29, 22);
            p.SmallPair(167, 53, -35, 18, 8.5);             // Legion L, Menu
            p.SmallPair(167, 79, -35, 18, 8.5);             // View, Legion R
            p.DPad(134.5, 166, 8, 24, 32);
            p.Dots(120, 262, 4, 6, 4);
            p.Face(687, 96, 23, 11);
            p.Stick(GamepadInputId.RS, "RS", 651.5, 166, 29, 22);
            p.Fixed(Box(638.5, 209, 26, 26, 4));            // touchpad
            p.Dots(636, 262, -4, 6, 4);
        }

        private static void GoSTop(Pen p)
        {
            const string trigger = "M78,88 C84,66 96,56 107,56 C123,60 139,80 147,98 L147,106 L80,109 Z";
            const string bumper = "M80,115 L150,112 L155,146 L94,148 C83,144 78,131 80,115 Z";
            p.StickEnds(105, 150);
            p.Shell("M154,95.5 L646,95.5 C652,77 674,53 700,50 C730,53 754,77 760,111 C760,136 749,150 733,150 " +
                    "L67,150 C51,150 40,136 40,111 C46,77 70,53 100,50 C126,53 148,77 154,95.5 Z");
            p.Shoulders(trigger, bumper, 110, 86, 116, 131);
            p.Screen(Box(166, 102, 468, 42, 4));
            p.Slots(184, 108, 50, 9, 3, 2, 6);
            p.Small(395, 130, 0, 20, 8); p.Small(428, 130, 0, 20, 8);     // USB-C
            p.Hole(468, 130, 3.5);                                        // audio
            p.Fixed(Circle(518, 130, 7)); p.Fixed(Circle(546, 130, 7));   // volume
            p.Fixed(Circle(590, 128, 10)); p.Ring(590, 128, 5.5);         // power
        }
    }
}
