using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Pages
{
    /// <summary>
    /// Gyro aiming's page in the Controller panel, opened from its entry beside "Adjust triggers" (where the device has a
    /// gyroscope), for the map being edited: the default, or a game's own, which is copied from the default on its first
    /// change, as the triggers are. What runs in games: <see cref="GyroAimService"/>; the rules: <see cref="GyroAim"/>.
    /// </summary>
    public sealed partial class ShellPage
    {
        /// <summary>The entry's second line: "Off", "While holding LT", "Always in game", with "· default" when a game follows the default.</summary>
        private static string GyroSummary()
        {
            var map = ControllerMap.Editing;
            var gyro = GyroAim.Normalized(GyroAimService.GyroOf(map));
            string text = gyro.Enabled ? GyroWhenName(gyro.HoldButton) : L10n.Get("Off");
            bool inherited = map != null && GyroAimService.GyroOf(map, inherit: false) == null;
            return text + (inherited ? L10n.Get("DefaultSuffixMid") : "");
        }

        private static string GyroWhenName(GamepadInputId hold) =>
            hold == GamepadInputId.Nothing ? L10n.Get("GyroAlways") : L10n.Format("GyroWhileHolding0", ControllerMap.ButtonLabel(hold));

        private void OpenGyroAim()
        {
            string title = L10n.Get("GyroAiming");
            var panel = NewMappingPage(title);
            var shape = new List<string>();
            void Build() => SetRowsKeepingFocus(panel, shape, GyroRows(ControllerMap.Editing), null);
            Build();
            RebuildOnChange(panel, Build);
            PushMappingPage(panel, title, L10n.Get("GyroAimingDescription"));
        }

        private static List<PadRow> GyroRows(Game? map)
        {
            GyroSettings Gyro() => GyroAim.Normalized(GyroAimService.GyroOf(map));
            void Change(Action<GyroSettings> change) => GyroAimService.Change(map, change);
            static double Fraction(int[] steps, int value) => Array.IndexOf(steps, GyroAim.Nearest(steps, value)) / (double)(steps.Length - 1);

            var rows = new List<PadRow>
            {
                PadRow.Section(map == null ? L10n.Get("InEveryGame") : L10n.Format("InGame0", map.Name)),
                new()
                {
                    Label = L10n.Get("GyroAimingExperimental"),
                    Detail = L10n.Get("GyroAimingSwitchDetail"),
                    IsOn = () => Gyro().Enabled,
                    Adjust = _ => Change(g => g.Enabled = !g.Enabled),
                    Note = () => GyroNote(map),
                },
                new()
                {
                    Label = L10n.Get("GyroWhen"), Indent = true,
                    PreviewDetail = L10n.Get("GyroWhenDetail"),
                    Options = GyroAim.HoldChoices.Select(GyroWhenName).ToList(),
                    Selected = () => Array.IndexOf(GyroAim.HoldChoices, Gyro().HoldButton),
                    Choose = index => Change(g => g.HoldButton = GyroAim.HoldChoices[index]),
                },
                new()
                {
                    Label = L10n.Get("GyroWithStick"), Indent = true,
                    PreviewDetail = L10n.Get("GyroWithStickDetail"),
                    Options = new[] { L10n.Get("GyroStickPause"), L10n.Get("GyroStickBoth") },
                    Selected = () => Gyro().WithStick == GyroStickMode.Both ? 1 : 0,
                    Choose = index => Change(g => g.WithStick = index == 1 ? GyroStickMode.Both : GyroStickMode.Pause),
                },
                new()
                {
                    Label = L10n.Get("GyroSensitivity"), Indent = true, Stepper = true,
                    PreviewDetail = L10n.Get("GyroSensitivityDetail"),
                    Value = () => L10n.Format("GyroPercent0", Gyro().Sensitivity),
                    Fraction = () => Fraction(GyroAim.SensitivitySteps, Gyro().Sensitivity),
                    Adjust = step => Change(g => g.Sensitivity = GyroAim.Step(GyroAim.SensitivitySteps, g.Sensitivity, step)),
                },
                new()
                {
                    Label = L10n.Get("GyroVerticalSpeed"), Indent = true, Stepper = true,
                    PreviewDetail = L10n.Get("GyroVerticalSpeedDetail"),
                    Value = () => L10n.Format("GyroPercent0", Gyro().VerticalScale),
                    Fraction = () => Fraction(GyroAim.VerticalSteps, Gyro().VerticalScale),
                    Adjust = step => Change(g => g.VerticalScale = GyroAim.Step(GyroAim.VerticalSteps, g.VerticalScale, step)),
                },
                new()
                {
                    Label = L10n.Get("GyroTurnWith"), Indent = true,
                    PreviewDetail = L10n.Get("GyroTurnDetail"),
                    Options = new[] { L10n.Get("GyroTurnYaw"), L10n.Get("GyroTurnRoll") },
                    Selected = () => Gyro().TurnAxis == GyroTurnAxis.Roll ? 1 : 0,
                    Choose = index => Change(g => g.TurnAxis = index == 1 ? GyroTurnAxis.Roll : GyroTurnAxis.Yaw),
                },
                new()
                {
                    Label = L10n.Get("GyroInvertHorizontal"), Indent = true,
                    IsOn = () => Gyro().InvertHorizontal,
                    Adjust = _ => Change(g => g.InvertHorizontal = !g.InvertHorizontal),
                },
                new()
                {
                    Label = L10n.Get("GyroInvertVertical"), Indent = true,
                    IsOn = () => Gyro().InvertVertical,
                    Adjust = _ => Change(g => g.InvertVertical = !g.InvertVertical),
                },
            };
            if (map is Game game && GyroAimService.GyroOf(game, inherit: false) != null)
                rows.Add(new PadRow
                {
                    Label = L10n.Get("GyroUseDefault"), Glyph = "\uE777",
                    PreviewDetail = L10n.Get("GyroUseDefaultDescription"),
                    Invoke = () => GyroAimService.UseDefault(game),
                });
            return rows;
        }

        /// <summary>Under the switch: why it does nothing now (another app has the controller), or that a game follows the default.</summary>
        private static string? GyroNote(Game? map)
        {
            if (GyroAimService.ControllerHolder is { } holder) return L10n.Format("GyroOffWhile0HasController", holder);
            return map != null && GyroAimService.GyroOf(map, inherit: false) == null ? L10n.Get("GyroFollowsDefault") : null;
        }
    }
}
