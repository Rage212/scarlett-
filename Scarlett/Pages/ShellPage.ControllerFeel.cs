using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Scarlett.Pages
{
    // Controller settings: stick dead zones and vibration strength on the Ally's controller chip, kept like the trigger
    // actuation beside them (ShellPage.ControllerMaps.cs): a default and per-game values. Vibration is stepped on the
    // Adjust page under the picture; the dead zones have a page of their own (opened from there and from the stick clicks'
    // own menus), where the sticks only move the picture. Nothing is written to the chip until one is changed here.
    public sealed partial class ShellPage
    {
        /// <summary>Whether this Ally's controller chip takes dead zones and vibration strength from Scarlett.</summary>
        private static bool FeelAdjustable => GameControllerMapping.ControllerFeelAvailable && AllyController.Present;

        /// <summary>While the app in control has the button mapping, it sets these too; Scarlett's apply once it's back.</summary>
        private static string? FeelNote() => PowerService.ThirdPartyHasButtons ? L10n.Get("FeelSetByAppInControl") : null;

        // ── Stick dead zones ────────────────────────────────────────────

        /// <summary>
        /// The entry to the stick dead zones page for a map (null: the default map), under a "Sticks" heading: on the
        /// Adjust page with both sticks' values, and in a stick click's own menu with that stick's (onlyLeft), where the
        /// page opens on that stick's inner dead zone.
        /// </summary>
        private IEnumerable<PadRow> StickRows(Game? map, bool? onlyLeft = null)
        {
            if (!FeelAdjustable) yield break;
            yield return PadRow.Section(L10n.Get("Sticks"));
            yield return new PadRow
            {
                Label = L10n.Get("StickDeadZones"), Glyph = "", OpensPage = true,
                PreviewDetail = L10n.Get("StickDeadZonesDescription"),
                Value = () => DeadZonesSummary(map, onlyLeft),
                Note = FeelNote,
                Invoke = () => OpenStickDeadZones(onlyLeft),
            };
        }

        /// <summary>
        /// The stick dead zones page, for the map being edited: both sticks drawn live at the top (where games see each
        /// one, with its inner and outer ring), the four values below. Only the D-pad picks and changes values here: the
        /// sticks are held off navigation while this page takes the controller, so they can be tested. A game's map
        /// copies the default the first time a value is changed.
        /// </summary>
        /// <param name="left">Opened from a stick click's menu: that stick (its inner dead zone is selected first).</param>
        private void OpenStickDeadZones(bool? left)
        {
            string title = L10n.Get("StickDeadZones");
            var panel = NewMappingPage(title);
            PreviewFeelWhileShown(panel);
            HoldSticksWhileShown(panel);
            var pulses = PulseRingsWhileShown(panel);

            var head = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 0, 16), HorizontalAlignment = HorizontalAlignment.Center };
            head.Children.Add(new StickMeter(null, () => DeadZones(ControllerMap.Editing), size: 170, emphasis: () => SelectedDeadZone(panel), sticks: pulses));
            head.Children.Add(new TextBlock
            {
                Text = L10n.Get("StickDeadZonesPageHint"), FontSize = 15, FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 4, 0, 0),
            });
            head.Children.Add(new TextBlock
            {
                Text = L10n.Get("StickDotShowsWhatGamesSee"), FontSize = 13, Opacity = 0.7, MaxWidth = 560,
                TextWrapping = TextWrapping.WrapWholeWords, HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center,
            });
            panel.Extra = head;

            var shape = new List<string>();
            void Build() => SetRowsKeepingFocus(panel, shape, DeadZoneRows(ControllerMap.Editing), null);
            // The first build records the rows; the value to start on is then selected (the heading is row 0).
            var rows = DeadZoneRows(ControllerMap.Editing);
            SetRowsKeepingFocus(panel, shape, rows, null);
            panel.List.SetRows(rows, 1 + ControllerFeel.FirstDeadZone(left));
            RebuildOnChange(panel, Build);

            // ←/→ change the selected value at once (in Settings ← would otherwise go back), and A doesn't enter Settings'
            // value editing: on this page the D-pad always changes values. B goes back as on every page.
            panel.ExtraInput = button => button switch
            {
                PadButton.Left or PadButton.Right => panel.List.Current?.Adjust == null || panel.List.Handle(button),
                PadButton.A => panel.List.Current?.Stepper == true,
                _ => false,
            };
            void Hints()
            {
                var hints = new List<(string, string)> { ("↑↓", L10n.Get("Move")), ("←→", L10n.Get("ChangeValue")) };
                if (panel.List.Current?.Invoke != null) hints.Add(("A", L10n.Get("Select")));
                if (!_menuOpen) hints.Add(("LB / RB", L10n.Get("SwitchCategory")));
                hints.Add(("B", L10n.Get("Back")));
                var array = hints.ToArray();
                panel.SettingsHints = array;
                panel.SetHints(array);
            }
            // Subscribed before Settings' own handler (added when the page is shown), which reads these hints.
            panel.List.Updated += Hints;
            Hints();
            PushMappingPage(panel, title, null, wide: true);
        }

        /// <summary>The page's rows: a heading, the values in <see cref="ControllerFeel.DeadZoneOrder"/>, and "Use the default dead zones" for a game that has its own.</summary>
        private static List<PadRow> DeadZoneRows(Game? map)
        {
            var rows = new List<PadRow> { PadRow.Section(map == null ? L10n.Get("InEveryGame") : L10n.Format("InGame0", map.Name)) };
            foreach (var (left, outer) in ControllerFeel.DeadZoneOrder) rows.Add(DeadZoneRow(map, left, outer));
            if (map is Game game && GameControllerMapping.DeadZonesOf(game, inherit: false) != null)
                rows.Add(new PadRow
                {
                    Label = L10n.Get("UseTheDefaultDeadZones"), Glyph = "",
                    PreviewDetail = L10n.Get("UseTheDefaultDeadZonesDescription"),
                    Invoke = () => { SettingsStore.Data.GameDeadZones.Remove(game.Key); SettingsStore.Save(); },
                });
            return rows;
        }

        /// <summary>The value selected on the page (for the picture to emphasise), or null on any other row.</summary>
        private static (bool Left, bool Outer)? SelectedDeadZone(PadPanel panel)
        {
            int i = panel.List.Index - 1;
            return i >= 0 && i < ControllerFeel.DeadZoneOrder.Length ? ControllerFeel.DeadZoneOrder[i] : null;
        }

        /// <summary>
        /// Hold the sticks off navigation (<see cref="StickNavigation"/>) while <paramref name="panel"/> is the page taking
        /// the controller. The hold is taken when the page is shown and let go when it is closed or leaves the tree (back,
        /// Settings or the in-game menu closing). While held, it only applies when this page is the one on top, so a page or
        /// window over it, or the page being gone by a route that never let go, still leaves the sticks working.
        /// </summary>
        private void HoldSticksWhileShown(PadPanel panel)
        {
            IDisposable? hold = null;
            void Release()
            {
                hold?.Dispose();
                hold = null;
            }
            panel.Loaded += (_, _) => hold ??= StickNavigation.Suspend(() => TakesController(panel));
            panel.Unloaded += (_, _) => Release();
            panel.Closed += Release;
        }

        /// <summary>Strength (of a full request, before the chip's vibration strength) and length of the pulse at each ring: the outer one a little firmer.</summary>
        private const double InnerPulseStrength = 0.4, OuterPulseStrength = 0.75;
        private const int InnerPulseMs = 40, OuterPulseMs = 55;

        /// <summary>
        /// A pulse in a stick's own grip as it reaches a ring on the picture (<see cref="StickRingTracker"/>), while
        /// <paramref name="panel"/> is shown and is the page taking the controller. Not while the app in control has the
        /// controller (its values, not these, are on the chip). Both grips are turned off when the page is closed or
        /// leaves the tree. Returns the picture's per-frame stick callback.
        /// </summary>
        private Action<bool, double, double, (int Inner, int Outer)> PulseRingsWhileShown(PadPanel panel)
        {
            var left = new StickRingTracker();
            var right = new StickRingTracker();
            bool shown = false;
            void Leave()
            {
                if (!shown) return;
                shown = false;
                StickPulse.Stop();
            }
            panel.Loaded += (_, _) =>
            {
                shown = true;
                left.Reset();
                right.Reset();
            };
            panel.Unloaded += (_, _) => Leave();
            panel.Closed += Leave;
            return (stickLeft, x, y, zone) =>
            {
                // Followed on every frame (also while another page is over this one), so only a real crossing pulses.
                var ring = (stickLeft ? left : right).Update(x, y, zone.Inner, zone.Outer, Environment.TickCount64);
                if (ring == StickRing.None || !shown || FeelNote() != null || !TakesController(panel)) return;
                if (ring == StickRing.Outer) StickPulse.Pulse(stickLeft, OuterPulseStrength, OuterPulseMs);
                else StickPulse.Pulse(stickLeft, InnerPulseStrength, InnerPulseMs);
            };
        }

        /// <summary>Whether <paramref name="panel"/> is the page the controller drives now: Settings' page on top, or the in-game menu's top panel.</summary>
        private bool TakesController(PadPanel panel) =>
            !Services.Sleep.SleepCoordinator.Active && _switchWindow == null
            && _panels.Count > 0 && (_panels[^1] == panel || ActiveSettings?.ActivePage == panel);

        /// <summary>One stick's inner or outer dead zone as a stepper.</summary>
        private static PadRow DeadZoneRow(Game? map, bool left, bool outer) => new PadRow
        {
            Label = L10n.Get(left ? (outer ? "LeftStickOuterDeadZone" : "LeftStickDeadZone") : (outer ? "RightStickOuterDeadZone" : "RightStickDeadZone")),
            Glyph = "",
            PreviewDetail = L10n.Get(outer ? "HowFarPushBeforeFullTilt" : "HowFarMoveBeforeGamesSeeIt"),
            Stepper = true,
            Value = () => DeadZoneValue(map, left, outer),
            Fraction = () => ControllerFeel.DeadZoneFraction(DeadZoneOf(DeadZones(map), left, outer), outer),
            Note = FeelNote,
            Adjust = step => AdjustDeadZone(map, left, outer, step),
        };

        /// <summary>
        /// The entry's value: "LS None / 95% · RS 10% / 100%", or one stick's "10% / 95%", with "· default" when a game
        /// follows the default map.
        /// </summary>
        private static string DeadZonesSummary(Game? map, bool? onlyLeft)
        {
            var zones = DeadZones(map);
            string Stick(bool stickLeft) => DeadZoneText(zones, stickLeft, outer: false) + " / " + DeadZoneText(zones, stickLeft, outer: true);
            string text = onlyLeft is bool one ? Stick(one) : L10n.Format("StickDeadZonesSummary", Stick(true), Stick(false));
            return text + (FollowsDefaultDeadZones(map) ? L10n.Get("DefaultSuffixMid") : "");
        }

        /// <summary>A game whose map has no dead zones of its own (the default map's apply).</summary>
        private static bool FollowsDefaultDeadZones(Game? map) => map != null && GameControllerMapping.DeadZonesOf(map, inherit: false) == null;

        /// <summary>"None" or "10%".</summary>
        private static string DeadZoneText(StickDeadZones zones, bool left, bool outer)
        {
            int value = DeadZoneOf(zones, left, outer);
            return ControllerFeel.IsNoDeadZone(value, outer) ? L10n.Get("NoDeadZone") : $"{value}%";
        }

        /// <summary>A map's dead zones as they apply (a game falls back to the default; never set: the chip's own).</summary>
        internal static StickDeadZones DeadZones(Game? map) =>
            (GameControllerMapping.DeadZonesOf(map) ?? new StickDeadZones()).Clamped();

        /// <summary>One stick's inner or outer dead zone.</summary>
        private static int DeadZoneOf(StickDeadZones zones, bool left, bool outer)
        {
            var (inner, outerValue) = zones.Of(left);
            return outer ? outerValue : inner;
        }

        /// <summary>"None", "10%", with "· default" when a game follows the default map.</summary>
        private static string DeadZoneValue(Game? map, bool left, bool outer) =>
            DeadZoneText(DeadZones(map), left, outer) + (FollowsDefaultDeadZones(map) ? L10n.Get("DefaultSuffixMid") : "");

        /// <summary>Move one dead zone a step (map = null: the default map) and write it to the chip. At either end nothing changes.</summary>
        private static void AdjustDeadZone(Game? map, bool left, bool outer, int step)
        {
            var zones = DeadZones(map);
            int before = DeadZoneOf(zones, left, outer), after = ControllerFeel.StepDeadZone(before, outer, step);
            if (after == before) return;
            var data = SettingsStore.Data;
            var changed = zones.With(left, outer, after);
            if (map != null)
            {
                data.GameDeadZones[map.Key] = changed;
                // Once any game has its own, the default is written too, so other games don't keep this one's.
                data.DefaultDeadZones ??= new StickDeadZones();
            }
            else data.DefaultDeadZones = changed;
            SettingsStore.Save();
        }

        // ── Vibration strength ──────────────────────────────────────────

        /// <summary>The vibration strength for a map (null: the default map), with "Use the default vibration" for a game that has its own.</summary>
        private static IEnumerable<PadRow> VibrationRows(Game? map)
        {
            if (!FeelAdjustable) yield break;
            yield return PadRow.Section(L10n.Get("Vibration"));
            yield return new PadRow
            {
                Label = L10n.Get("VibrationStrength"),
                Glyph = "",
                PreviewDetail = L10n.Get("VibrationStrengthDescription"),
                Stepper = true,
                Value = () => VibrationValue(map),
                Fraction = () => Vibration(map) / 100.0,
                Note = FeelNote,
                Adjust = step => AdjustVibration(map, step),
            };
            if (map is Game game && GameControllerMapping.VibrationOf(game, inherit: false) != null)
                yield return new PadRow
                {
                    Label = L10n.Get("UseTheDefaultVibration"), Glyph = "",
                    PreviewDetail = L10n.Get("UseTheDefaultVibrationDescription"),
                    Invoke = () => { SettingsStore.Data.GameVibration.Remove(game.Key); SettingsStore.Save(); },
                };
        }

        /// <summary>A map's vibration strength as it applies (a game falls back to the default; never set: 100%).</summary>
        internal static int Vibration(Game? map) =>
            ControllerFeel.ClampVibration(GameControllerMapping.VibrationOf(map) ?? ControllerFeel.VibrationDefault);

        /// <summary>"Off", "60%", with "· default" when a game follows the default map.</summary>
        private static string VibrationValue(Game? map)
        {
            int value = Vibration(map);
            bool inherited = map != null && GameControllerMapping.VibrationOf(map, inherit: false) == null;
            return VibrationText(value) + (inherited ? L10n.Get("DefaultSuffixMid") : "");
        }

        private static string VibrationText(int value) => value <= 0 ? L10n.Get("Off") : $"{value}%";

        /// <summary>
        /// Move the vibration strength a step (map = null: the default map) and write it to the chip, then a short rumble
        /// at full request, so the new strength is felt. At either end nothing changes.
        /// </summary>
        private static void AdjustVibration(Game? map, int step)
        {
            int before = Vibration(map), after = ControllerFeel.StepVibration(before, step);
            if (after == before) return;
            var data = SettingsStore.Data;
            if (map != null)
            {
                data.GameVibration[map.Key] = after;
                // Once any game has its own, the default is written too, so other games don't keep this one's.
                data.DefaultVibration ??= ControllerFeel.VibrationDefault;
            }
            else data.DefaultVibration = after;
            SettingsStore.Save();
            // The save writes the chip on a worker thread within a few milliseconds; the rumble waits for it.
            if (FeelNote() == null) _ = Task.Delay(150).ContinueWith(_ => SliderMotion.Click(1, 180));
        }

        // ── Shared ──────────────────────────────────────────────────────

        /// <summary>
        /// Keep the map being edited on the chip while <paramref name="panel"/> is shown (see GameControllerMapping.PreviewFeel),
        /// so the vibration test and the stick picture match the values on screen.
        /// </summary>
        private static void PreviewFeelWhileShown(PadPanel panel)
        {
            if (!FeelAdjustable) return;
            bool on = false;
            panel.Loaded += (_, _) => { if (!on) { on = true; GameControllerMapping.PreviewFeel(true); } };
            panel.Unloaded += (_, _) => { if (on) { on = false; GameControllerMapping.PreviewFeel(false); } };
        }

        /// <summary>
        /// The entry under the picture and its page: "Adjust triggers", "Adjust triggers, sticks and vibration", "Adjust
        /// sticks and vibration" or "Reset", by what this controller takes.
        /// </summary>
        private static string AdjustTitle() =>
            FeelAdjustable ? L10n.Get(TriggersAdjustable ? "TriggersSticksAndVibration" : "SticksAndVibration")
            : L10n.Get(TriggersAdjustable ? "TriggersAndReset" : "Reset");

        /// <summary>The entry's second line: both actuation points, then the vibration strength, where the controller takes them.</summary>
        private static string AdjustSummary()
        {
            string triggers = TriggersSummary();
            if (!FeelAdjustable) return triggers;
            string vibration = L10n.Format("VibrationSummary", VibrationText(Vibration(ControllerMap.Editing)));
            return triggers.Length > 0 ? triggers + " · " + vibration : vibration;
        }
    }
}
