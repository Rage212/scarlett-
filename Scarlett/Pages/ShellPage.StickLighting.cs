using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Controls;
using Scarlett.Services;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Pages
{
    // Settings → System → Stick lighting: the rings around an Ally's sticks, where Scarlett knows how to set them
    // (AllyLighting). It sits in System rather than Controller: the lights belong to the device, not to a controller map,
    // and the Controller category is the map editor, whose every page is about one map.
    public sealed partial class ShellPage
    {
        /// <summary>
        /// On, brightness, colour and effect. Every change saves and is written at once; nothing is written before the
        /// first change. Blocked, with who has them, while another app sets the lights. On a controller that is a
        /// Windows Dynamic Lighting device, also the way to the lights and the state of Windows Dynamic Lighting.
        /// </summary>
        private PadRow[] StickLightingRows()
        {
            if (!AllyLighting.Supported) return Array.Empty<PadRow>();
            var d = SettingsStore.Data;
            // What the rows show before the first change: the defaults, which are what the first change starts from.
            StickLighting Shown() => d.StickLighting ?? new StickLighting();
            void Change(Action<StickLighting> change)
            {
                var next = Shown().Copy();
                change(next);
                d.StickLighting = next;
                SettingsStore.Save();
                AllyLighting.Changed();
            }
            string? OffNote() => Shown().On ? null : L10n.Format("UsedWhen0IsOn", L10n.Get("StickLighting"));
            var colours = StickLightingReports.Palette;
            var effects = StickLightingReports.Effects;
            var dynamicLighting = new List<PadRow>();
            if (AllyLighting.DynamicLightingDevice)
                // Windows drives these lights unless told not to: set them on the controller (Scarlett turns Dynamic
                // Lighting off for it) or through Windows, which hands them to one app at a time.
                dynamicLighting.Add(new PadRow { Label = L10n.Get("StickLightingWay"), Glyph = "\uE8AB",
                    Detail = L10n.Get("StickLightingWayDescription"),
                    Blocked = StickLightingBlocked,
                    Note = () => L10n.Get(AllyLighting.Mode == StickLightingMode.Windows ? "StickLightingWayWindowsNote" : "StickLightingWayControllerNote"),
                    Options = new[] { L10n.Get("StickLightingWayController"), L10n.Get("StickLightingWayWindows") },
                    Selected = () => AllyLighting.Mode == StickLightingMode.Windows ? 1 : 0,
                    Choose = i =>
                    {
                        d.StickLightingWay = StickLightingLamps.IdOf(i == 1 ? StickLightingMode.Windows : StickLightingMode.Controller);
                        SettingsStore.Save();
                        AllyLighting.ModeChanged();
                        // The Dynamic Lighting row below says something else in each mode.
                        ActiveSettings?.Rebuild();
                    } });
            switch (AllyLighting.DynamicLightingRow)
            {
                case StickDynamicLightingRow.Holder:
                    // Windows hands these lights to one app at a time: say who has them, and open the page where the
                    // user decides (Scarlett can't take them by itself).
                    dynamicLighting.Add(new PadRow { Label = L10n.Get("StickLightingDynamicLighting"), Glyph = "\uE82F",
                        Detail = L10n.Get("StickLightingDynamicLightingDescription"),
                        Blocked = StickLightingBlocked,
                        Value = () => StickLampsHolderName(AllyLampArray.Holder),
                        Note = () => StickLampsHolderNote(AllyLampArray.Holder),
                        Invoke = () => _ = OpenUriAsync(DynamicLightingSettings) });
                    break;
                case StickDynamicLightingRow.Switch:
                    // On the controller: Windows' switch, which Scarlett turns off for the controller and back on later.
                    dynamicLighting.Add(new PadRow { Label = L10n.Get("StickLightingDynamicLighting"), Glyph = "\uE82F",
                        Detail = L10n.Get("StickLightingSwitchDescription"),
                        Blocked = StickLightingBlocked,
                        Value = () => StickSwitchName(AllyLighting.SwitchShown),
                        Note = () => StickSwitchNote(AllyLighting.SwitchNote),
                        Invoke = () => _ = OpenUriAsync(DynamicLightingSettings) });
                    break;
            }
            return
            [
                PadRow.Section(L10n.Get("StickLighting")),
                new() { Label = L10n.Get("StickLighting"), Glyph = "\uEA80",
                    Detail = L10n.Get("StickLightingDescription"),
                    Blocked = StickLightingBlocked,
                    Note = () => d.StickLighting == null ? L10n.Get("StickLightingNotSetYet") : null,
                    IsOn = () => Shown().On,
                    Adjust = _ => Change(lighting => lighting.On = !lighting.On),
                    Preview = () => StickLightingPicture(Shown()) },
                new() { Label = L10n.Get("StickLightingBrightness"), Glyph = "\uE706", Indent = true,
                    Blocked = StickLightingBlocked,
                    // On the controller (Aura), colour cycle and rainbow can only be dimmed by the chip's own level, which
                    // not every Ally honours; through Dynamic Lighting Scarlett dims every effect itself.
                    Note = () => OffNote() ?? (StickLightingLamps.BrightnessDims(AllyLighting.WritePath, Shown().Effect) ? null : L10n.Get("StickLightingBrightnessByController")),
                    Options = new[] { L10n.Get("StickLightingLow"), L10n.Get("StickLightingMedium"), L10n.Get("StickLightingHigh") },
                    Selected = () => StickLightingReports.Level(Shown()) - 1,
                    Choose = i => Change(lighting => lighting.Brightness = i + 1),
                    Preview = () => StickLightingPicture(Shown()),
                    PreviewOption = i => { var lighting = Shown().Copy(); lighting.Brightness = i + 1; return StickLightingPicture(lighting); } },
                new() { Label = L10n.Get("StickLightingColour"), Glyph = "\uE790", Indent = true,
                    Blocked = StickLightingBlocked,
                    Note = () => OffNote() ?? (StickLightingReports.UsesColour(Shown().Effect) ? null : L10n.Get("StickLightingColourNotUsed")),
                    Options = colours.Select(colour => StickColourName(colour.Id)).ToArray(),
                    Selected = () => StickLightingReports.ColourIndex(Shown().Colour),
                    Choose = i => Change(lighting => lighting.Colour = colours[i].Id),
                    Preview = () => StickLightingPicture(Shown()),
                    PreviewOption = i => { var lighting = Shown().Copy(); lighting.Colour = colours[i].Id; return StickLightingPicture(lighting); } },
                new() { Label = L10n.Get("StickLightingEffect"), Glyph = "\uE8B1", Indent = true,
                    Blocked = StickLightingBlocked, Note = OffNote,
                    Options = effects.Select(effect => StickEffectName(effect.Id)).ToArray(),
                    Selected = () => StickLightingReports.EffectIndex(Shown().Effect),
                    Choose = i => Change(lighting => lighting.Effect = effects[i].Id),
                    Preview = () => StickLightingPicture(Shown()),
                    PreviewOption = i => { var lighting = Shown().Copy(); lighting.Effect = effects[i].Id; return StickLightingPicture(lighting); } },
                .. dynamicLighting,
            ];
        }

        /// <summary>Settings → Personalization → Dynamic Lighting, where Background light control is.</summary>
        private const string DynamicLightingSettings = "ms-settings:personalization-lighting";

        private static string StickLampsHolderName(StickLampsHolder holder) => holder switch
        {
            StickLampsHolder.Scarlett => "Scarlett",
            StickLampsHolder.OtherInBackground => L10n.Get("StickLampsOtherDuringGames"),
            StickLampsHolder.Other => L10n.Get("StickLampsOtherApp"),
            _ => L10n.Get("StickLampsNotAsked"),
        };

        private static string? StickLampsHolderNote(StickLampsHolder holder) => holder switch
        {
            StickLampsHolder.OtherInBackground => L10n.Get("StickLampsOtherDuringGamesNote"),
            StickLampsHolder.Other => L10n.Get("StickLampsOtherAppNote"),
            _ => null,
        };

        /// <summary>Windows' Dynamic Lighting switch for the controller, as the row's value.</summary>
        private static string StickSwitchName(DynamicLightingShown shown) => shown switch
        {
            DynamicLightingShown.OffForController => L10n.Get("StickLightingSwitchOffForController"),
            DynamicLightingShown.Off => L10n.Get("Off"),
            DynamicLightingShown.On => L10n.Get("On"),
            _ => L10n.Get("StickLightingSwitchUnknown"),
        };

        private static string? StickSwitchNote(DynamicLightingNote note) => note switch
        {
            DynamicLightingNote.NotSetYet => L10n.Get("StickLightingSwitchNotSetYet"),
            DynamicLightingNote.ScarlettTurnedOff => L10n.Get("StickLightingSwitchTurnedOff"),
            DynamicLightingNote.StillOn => L10n.Get("StickLightingSwitchStillOn"),
            _ => null,
        };

        /// <summary>Why the lighting rows can't be changed now (another app sets the lights), or null.</summary>
        private static string? StickLightingBlocked()
        {
            if (AllyLighting.HeldBy() is not { } held) return null;
            if (held.InControl) return L10n.Format("StickLightingNeedsControl0", held.Name);
            return L10n.Format("StickLightingAppRunning0", held.Name);
        }

        private static string StickColourName(string id) => id switch
        {
            "red" => L10n.Get("StickColourRed"),
            "orange" => L10n.Get("StickColourOrange"),
            "yellow" => L10n.Get("StickColourYellow"),
            "green" => L10n.Get("StickColourGreen"),
            "cyan" => L10n.Get("StickColourCyan"),
            "blue" => L10n.Get("StickColourBlue"),
            "purple" => L10n.Get("StickColourPurple"),
            "pink" => L10n.Get("StickColourPink"),
            _ => L10n.Get("StickColourWhite"),
        };

        private static string StickEffectName(string id) => id switch
        {
            StickLightingReports.Breathing => L10n.Get("StickEffectBreathing"),
            StickLightingReports.ColourCycle => L10n.Get("StickEffectColourCycle"),
            StickLightingReports.Rainbow => L10n.Get("StickEffectRainbow"),
            _ => L10n.Get("StickEffectStatic"),
        };

        /// <summary>
        /// The two rings as these settings light them: the colour (a rainbow for the effects that pick their own), dimmer
        /// at the lower levels, and a dim outline when off. A sketch, not a promise of the exact shade.
        /// </summary>
        private static UIElement StickLightingPicture(StickLighting lighting)
        {
            // The full colour, dimmed by opacity below: the colour as sent at Low would look nearly black on screen,
            // while the rings themselves look brighter than their power.
            var colour = StickLightingReports.ColourOf(lighting.Colour);
            Brush stroke;
            if (!lighting.On) stroke = new SolidColorBrush(ColorHelper.FromArgb(70, 255, 255, 255));
            else if (!StickLightingReports.UsesColour(lighting.Effect))
            {
                var rainbow = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(1, 1) };
                byte[][] stops = { new byte[] { 255, 0, 0 }, new byte[] { 255, 200, 0 }, new byte[] { 0, 255, 0 }, new byte[] { 0, 200, 255 }, new byte[] { 160, 0, 255 } };
                for (int i = 0; i < stops.Length; i++)
                    rainbow.GradientStops.Add(new GradientStop { Color = ColorHelper.FromArgb(255, stops[i][0], stops[i][1], stops[i][2]), Offset = i / (double)(stops.Length - 1) });
                stroke = rainbow;
            }
            else stroke = new SolidColorBrush(ColorHelper.FromArgb(255, colour.R, colour.G, colour.B));
            // Levels 1–3 drawn at increasing strength; the real rings differ less than this at the top.
            double opacity = !lighting.On ? 1 : 0.35 + 0.65 * (StickLightingReports.Level(lighting) - 1) / (StickLightingReports.MaxLevel - 1);
            var rings = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 48, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(8, 8, 0, 0) };
            for (int i = 0; i < 2; i++)
                rings.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse
                {
                    Width = 96, Height = 96, StrokeThickness = 10, Stroke = stroke, Opacity = opacity,
                    Fill = new SolidColorBrush(ColorHelper.FromArgb(255, 24, 26, 25)),
                });
            return rings;
        }
    }
}
