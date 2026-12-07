using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using System;
using System.Collections.Generic;

namespace Scarlett.Pages
{
    // Lossless Scaling (the player's own copy of a separate app): the in-game menu's card on the Performance tab and its
    // rows in Settings → Performance. Shown only where it is installed; the work is in Services/LosslessScaling.cs.
    public sealed partial class ShellPage
    {
        /// <summary>The frame generation picked with ‹ › on the card, applied with A (each change restarts Lossless Scaling); null: none picked.</summary>
        private int? _lsMenuChoice;

        /// <summary>The card's rows, through the menu's own Row builder (label, value, A action, ← / → change, detail).</summary>
        private void FillLosslessScalingCard(StackPanel body, Game game, Func<string, Func<string>, Action?, Action<int>?, string?, Border> row)
        {
            _lsMenuChoice = null;
            // Frame generation through Lossless Scaling's settings, where Scarlett can change them.
            if (LosslessScaling.SettingsEditable)
                row(L10n.Get("LosslessFrameGeneration"), () => LosslessFrameGenValue(game), () => MenuLosslessFrameGen(game),
                    dir => _lsMenuChoice = LosslessScalingRules.SteppedFrameGen(_lsMenuChoice ?? LosslessScaling.ActiveFrameGen(game, _menuHwnd), dir),
                    L10n.Get("LosslessFrameGenerationDescription"));
            var shortcut = LosslessScaling.Shortcut;
            row(L10n.Get("LosslessScaleThisGame"), () => LosslessValue(game), () => MenuLosslessScale(game), null,
                shortcut.Combo == 0
                    ? L10n.Format("LosslessShortcutUnsupported0", shortcut.Raw ?? "")
                    : L10n.Format("LosslessScaleThisGameDescription0", ControllerMap.KeyName(shortcut.Combo)));
            row(L10n.Format("LosslessScaleWhen0Starts", game.Name), () => L10n.Get(LosslessScaling.ScalesOnStart(game) ? "On" : "Off"), null,
                _ => LosslessScaling.SetScalesOnStart(game, !LosslessScaling.ScalesOnStart(game)),
                L10n.Get("LosslessScaleWhenStartsDescription"));
            row(L10n.Get("LosslessOpen"), () => "", MenuOpenLossless, null, L10n.Get("LosslessOpenMenuDescription"));
            // Driver frame generation on top of Lossless Scaling's generates frames twice over.
            if (AmdGraphics.Read().FrameGen.On)
                body.Children.Add(new TextBlock { FontSize = 13, Foreground = Brush(0xFF, 0xF5, 0x9E, 0x0B), TextWrapping = TextWrapping.WrapWholeWords,
                    Margin = new Thickness(6, 4, 0, 0), Text = L10n.Get("LosslessAndAfmf") });
        }

        /// <summary>What Scarlett last did for the game in front: it can't see whether Lossless Scaling is scaling.</summary>
        private string LosslessValue(Game game)
        {
            var (outcome, toScale) = LosslessScaling.LastFor(game, _menuHwnd);
            return outcome switch
            {
                LosslessOutcome.Asked => L10n.Get(toScale ? "LosslessAskedToScale" : "LosslessAskedToStop"),
                LosslessOutcome.DidNotStart => L10n.Get("LosslessDidNotStart"),
                LosslessOutcome.NotInFront => L10n.Get("LosslessGameNotInFront"),
                LosslessOutcome.NoShortcut => L10n.Get("LosslessCantPressShortcut"),
                LosslessOutcome.AlreadyScaling => L10n.Get("LosslessLooksScaled"),
                _ => "",
            };
        }

        private static string FrameGenLabel(int multiplier) => multiplier > 0 ? $"{multiplier}×" : L10n.Get("Off");

        /// <summary>
        /// The choice picked with ‹ ›, else the one Scarlett is switching to (shown as the value while it works), else how
        /// the last switch failed (for a minute), else what Scarlett has on for the game.
        /// </summary>
        private string LosslessFrameGenValue(Game game)
        {
            if (_lsMenuChoice is int pick) return FrameGenLabel(pick);
            var status = LosslessScaling.FrameGenStatusFor(game);
            if (status is { Busy: true }) return FrameGenLabel(status.Target);
            int active = LosslessScaling.ActiveFrameGen(game, _menuHwnd);
            if (status != null)
                return status.Problem switch
                {
                    LosslessFrameGenProblem.CouldNotClose => L10n.Get("LosslessCouldNotClose"),
                    LosslessFrameGenProblem.SettingsUnchanged => L10n.Get("LosslessSettingsUnchanged"),
                    LosslessFrameGenProblem.DidNotStart => L10n.Get("LosslessDidNotStart"),
                    LosslessFrameGenProblem.NotInFront => L10n.Get("LosslessGameNotInFront"),
                    LosslessFrameGenProblem.NoShortcut => L10n.Get("LosslessCantPressShortcut"),
                    _ => FrameGenLabel(active),
                };
            return FrameGenLabel(active);
        }

        /// <summary>
        /// A: the choice picked with ‹ ›, else Off to 2× or any multiplier to Off. Back to the game; Lossless Scaling is
        /// restarted with it once the menu has gone.
        /// </summary>
        private void MenuLosslessFrameGen(Game game)
        {
            // Toggled from what the row shows: a switch still under way counts as done.
            int shown = LosslessScaling.FrameGenStatusFor(game) is { Busy: true } busy ? busy.Target : LosslessScaling.ActiveFrameGen(game, _menuHwnd);
            int x = _lsMenuChoice ?? LosslessScalingRules.ToggledFrameGen(shown);
            _lsMenuChoice = null;
            var shortcut = LosslessScaling.Shortcut;
            if (x > 0 && shortcut.Combo == 0)
            {
                ShowToast(L10n.Format("LosslessShortcutUnsupported0", shortcut.Raw ?? ""), ms: 5000);
                return;
            }
            var window = _menuHwnd;
            ResumeFromMenu();
            LosslessScaling.SetFrameGen(game, window, x, TimeSpan.Zero); // applied 700 ms later, after the menu has gone
        }

        /// <summary>Back to the game, then press the shortcut once the menu is gone (and the game has had its Esc, when the menu paused it).</summary>
        private void MenuLosslessScale(Game game)
        {
            var shortcut = LosslessScaling.Shortcut;
            if (shortcut.Combo == 0)
            {
                ShowToast(L10n.Format("LosslessShortcutUnsupported0", shortcut.Raw ?? ""), ms: 5000);
                return;
            }
            var window = _menuHwnd;
            ResumeFromMenu();
            LosslessScaling.Ask(game, window, auto: false, TimeSpan.FromMilliseconds(700));
        }

        /// <summary>Its own window over the game, left paused: profiles, frame generation and scaling are chosen there.</summary>
        private void MenuOpenLossless()
        {
            ResumeFromMenu(unpause: false);
            LosslessScaling.Open(TimeSpan.FromMilliseconds(500));
        }

        /// <summary>Settings → Performance: whether it was found, the shortcut Scarlett presses, and its own window.</summary>
        private IReadOnlyList<PadRow> LosslessScalingSettingsRows()
        {
            LosslessScaling.Refresh();
            var rows = new List<PadRow>
            {
                PadRow.Section("Lossless Scaling"),
                new() { Label = L10n.Get("LosslessStatus"), Glyph = "", Fact = true,
                    Detail = L10n.Get("LosslessStatusDescription"),
                    Value = () => !LosslessScaling.Installed ? L10n.Get("LosslessNotFound") : L10n.Get(LosslessScaling.Running ? "Running" : "Installed") },
            };
            if (!LosslessScaling.Installed) return rows;
            var shortcut = LosslessScaling.Shortcut;
            rows.Add(new() { Label = L10n.Get("LosslessShortcut"), Glyph = "", Fact = true,
                Detail = shortcut.Source switch
                {
                    LosslessShortcutSource.Settings => L10n.Get("LosslessShortcutFromSettings"),
                    LosslessShortcutSource.Unsupported => L10n.Format("LosslessShortcutUnsupported0", shortcut.Raw ?? ""),
                    _ => L10n.Get("LosslessShortcutDefault"),
                },
                Value = () => LosslessScaling.Shortcut is { Combo: not 0 } current ? ControllerMap.KeyName(current.Combo) : "—" });
            rows.Add(new() { Label = L10n.Get("LosslessFrameGeneration"), Glyph = "\uE8B2", Fact = true,
                Detail = L10n.Get("LosslessFrameGenerationSettingsDescription"),
                Value = () => L10n.Get(LosslessScaling.SettingsEditable ? "LosslessFrameGenReady" : "LosslessFrameGenUnavailable") });
            rows.Add(new() { Label = L10n.Get("LosslessOpen"), Glyph = "",
                Detail = L10n.Get("LosslessOpenDescription"),
                Invoke = () => LosslessScaling.Open(TimeSpan.Zero) });
            return rows;
        }
    }
}
