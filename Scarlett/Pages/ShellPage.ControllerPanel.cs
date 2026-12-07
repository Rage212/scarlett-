using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Pages
{
    /// <summary>
    /// The Controller panel: the picture page (Settings → Controller, and the in-game menu's Controller tab), the menu of
    /// a label (one button, or a group of four), the assign page for one slot, and the pages those open (controller
    /// button, keyboard key, map, triggers and reset). Everything goes through <see cref="ControllerMap"/>.
    /// Pages are pushed with <see cref="PushMappingPage"/>: into Settings (breadcrumb, preview pane) or onto the
    /// in-game menu.
    /// </summary>
    public sealed partial class ShellPage
    {
        /// <summary>The last key picked for any slot: where the key picker opens for a slot that has no key yet.</summary>
        private static int? _lastPickedKey;

        // ── The picture page ────────────────────────────────────────────

        /// <summary>Settings → Controller: the picture page, as the category's own page (wide, no preview column).</summary>
        private PadPanel ControllerCategoryPage() => NewPicturePage(inSettings: true);

        /// <summary>In the in-game menu: the picture page for a game's map (or the default map), on the menu.</summary>
        private void OpenControllerMap(Game? game)
        {
            ControllerMap.Editing = game;
            var panel = NewPicturePage(inSettings: false);
            PushMappingPage(panel, L10n.Get("ControllerMapping"), null);
        }

        private PadPanel NewPicturePage(bool inSettings)
        {
            var panel = new PadPanel(PanelSide.Full, L10n.Get("Controller"), L10n.Get("ControllerMapping"), settingsRows: true);
            var editor = new ControllerMapEditor
            {
                BottomTitle = AdjustTitle(),
                BottomValue = AdjustSummary,
                Touched = panel.RequestFocus,
            };
            // Gyro aiming: its own entry beside the triggers, where the device has a gyroscope (ShellPage.GyroAim.cs).
            if (GyroAimService.SensorPresent) editor.ShowGyro(L10n.Get("GyroAimingExperimental"), GyroSummary, OpenGyroAim);
            editor.Refresh();
            panel.SetBody(editor);
            panel.ExtraInput = editor.Handle;
            panel.FocusChanged = editor.SetActive;
            editor.Invoked += OpenLabelMenu;
            editor.BottomInvoked += OpenTriggersAndReset;
            editor.MapRequested += OpenMapChooser;
            editor.ResetRequested += ResetLabel;
            editor.FocusMoved += () => PictureHints(panel, editor, inSettings);
            PictureHints(panel, editor, inSettings);
            return panel;
        }

        /// <summary>The hints follow the focus (a label or the triggers entry) and where the page is shown.</summary>
        private static void PictureHints(PadPanel panel, ControllerMapEditor editor, bool inSettings)
        {
            var hints = new List<(string, string)>();
            if (editor.OnBottom) hints.Add((editor.HasGyro ? "↑←→" : "↑", L10n.Get("Move")));
            else hints.Add(("↑↓←→", L10n.Get("Move")));
            hints.Add(("A", L10n.Get(editor.OnBottom ? "Select" : "Change")));
            if (!editor.OnBottom) hints.Add(("X", L10n.Get("Reset")));
            hints.Add(("Y", L10n.Get("ChangeMap")));
            if (!inSettings) hints.Add(("B", L10n.Get("Back")));
            else
            {
                hints.Add(("LB / RB", L10n.Get("SwitchCategory")));
                hints.Add(SettingsHubLayout ? ("B", L10n.Get("AllSettings")) : ("← / B", L10n.Get("BackToCategories")));
            }
            ApplyHints(panel, hints.ToArray());
        }

        /// <summary>Set a page's own hints: in Settings (re-read through the list's update) and on the panel itself (in-game menu).</summary>
        private static void ApplyHints(PadPanel panel, (string, string)[] hints)
        {
            panel.SettingsHints = hints;
            panel.SetHints(hints);
            panel.List.RefreshValues();
        }

        /// <summary>The triggers entry's second line: both actuation points where the controller takes them.</summary>
        private static string TriggersSummary()
        {
            if (!TriggersAdjustable) return "";
            var (left, right) = TriggerPoints(ControllerMap.Editing);
            return L10n.Format("TriggersSummary", TriggerRange.Describe(left), TriggerRange.Describe(right));
        }

        /// <summary>
        /// X on a label: its button(s) back to default in the map being edited. Secondary functions are the same in every
        /// game, so they are cleared only while editing the default map. A group asks first.
        /// </summary>
        private void ResetLabel(ControllerMapEditor.Label label)
        {
            if (label.IsGroup) ConfirmMapping(L10n.Format("Reset0", label.Name), L10n.Get("Reset"), () => ResetButtons(label.Buttons));
            else
            {
                UiSound.Play(ElementSoundKind.Invoke);
                ResetButtons(label.Buttons);
            }
        }

        private static void ResetButtons(IEnumerable<GamepadInputId> buttons)
        {
            var map = ControllerMap.Editing;
            foreach (var id in buttons)
            {
                var primary = ControllerMap.GetPrimary(map, id);
                bool own = map == null ? !primary.IsDefault : !primary.Inherited;
                if (own && ControllerMap.Changeable(id)) ControllerMap.ClearPrimary(map, id);
                if (map == null && ControllerMap.HasSecondary(id)) ControllerMap.ClearSecondary(id);
            }
        }

        // ── Label menus ─────────────────────────────────────────────────

        private void OpenLabelMenu(ControllerMapEditor.Label label)
        {
            if (label.IsGroup) OpenGroupMenu(label);
            else OpenButtonMenu(label.First);
        }

        /// <summary>One button: Primary function, Secondary function (where the device has the layer), Reset this button.</summary>
        private void OpenButtonMenu(GamepadInputId id)
        {
            string name = ControllerMap.ButtonLabel(id);
            var panel = NewMappingPage(name);
            var shape = new List<string>();
            // Offered for this whole visit when no paddle had the role on the way in, so both can be set one after the other.
            bool offerRoles = !ControllerMap.SecondaryLayerActive;
            void Build() => SetRowsKeepingFocus(panel, shape, ButtonMenuRows(id, offerRoles), L10n.Get("SecondaryFunction"));
            Build();
            RebuildOnChange(panel, Build);
            AddMenuPreview(panel, () => panel.List.Current?.Preview?.Invoke());
            PushMappingPage(panel, name, ControllerMap.ButtonName(id));
        }

        private List<PadRow> ButtonMenuRows(GamepadInputId id, bool offerRoles)
        {
            var map = ControllerMap.Editing;
            bool paddle = ControllerMap.GroupOf(id) == ButtonGroup.BackPaddles;
            Func<UIElement> preview = () => ControllerMapArt.Picture(new[] { id });
            var rows = new List<PadRow>
            {
                PadRow.Section(map == null ? L10n.Get("InEveryGame") : L10n.Format("InGame0", map.Name)),
                new()
                {
                    Label = L10n.Get("PrimaryFunction"), OpensPage = true,
                    Value = () => ControllerMap.PrimaryText(map, id),
                    Blocked = () => ControllerMap.Options(map, id, MapSlot.Primary).Slot is { Available: false } slot ? L10n.Get(slot.ReasonKey ?? "ButtonNotOnThisDevice") : null,
                    Note = () => PausedNote(map, id),
                    Preview = preview,
                    Invoke = () => OpenAssignPage(id, MapSlot.Primary),
                },
            };
            // A trigger's own menu also holds its actuation point (the same row as on the Adjust triggers page).
            if (TriggersAdjustable && id is GamepadInputId.LT or GamepadInputId.RT)
            {
                rows.Add(PadRow.Section(L10n.Get("TriggersAndReset")));
                rows.Add(TriggerRow(map, id == GamepadInputId.LT));
            }
            // A stick click's menu opens the stick dead zones page on that stick (the same page as from the Adjust page).
            if (id is GamepadInputId.LS or GamepadInputId.RS) rows.AddRange(StickRows(map, onlyLeft: id == GamepadInputId.LS));
            if (ControllerMap.SecondaryLayerAvailable && !paddle)
            {
                rows.Add(PadRow.Section(L10n.Get("SecondaryFunctionEveryGame")));
                if (offerRoles) rows.AddRange(PaddleRoleRows());
                rows.Add(new PadRow
                {
                    Label = L10n.Get("SecondaryFunction"), OpensPage = true,
                    Value = () => ControllerMap.SecondaryText(id),
                    // Greyed (with the reason) while no paddle has the role; the rows above fix that in one press.
                    Blocked = () => ControllerMap.Options(map, id, MapSlot.Secondary).InactiveReasonKey is { } reason ? L10n.Get(reason) : null,
                    Note = () => ControllerMap.Options(map, id, MapSlot.Secondary).NoteKey is { } note ? L10n.Get(note) : null,
                    Preview = preview,
                    Invoke = () => OpenAssignPage(id, MapSlot.Secondary),
                });
            }
            if (ControllerMap.SecondaryLayerAvailable && paddle && ControllerMap.Changeable(id))
            {
                // The paddle's role, on or off right here; either paddle or both can have it.
                rows.Add(PadRow.Section(L10n.Get("SecondaryFunctionEveryGame")));
                rows.Add(new PadRow
                {
                    Label = L10n.Get(id == GamepadInputId.BackLeft ? "SetLeftPaddleToSecondaryFunction" : "SetRightPaddleToSecondaryFunction"),
                    Detail = L10n.Get("SecondaryFunctionPaddleDescription"),
                    IsOn = () => ControllerMap.IsSecondaryPaddle(id),
                    Adjust = _ => ControllerMap.SetPaddleRole(id, !ControllerMap.IsSecondaryPaddle(id)),
                    Preview = preview,
                });
            }
            rows.Add(PadRow.Section(L10n.Get("Reset")));
            rows.Add(new PadRow
            {
                Label = L10n.Get("ResetThisButton"), Glyph = "",
                Detail = L10n.Get(map == null ? "ResetThisButtonDescription" : "ResetThisButtonInGameDescription"),
                Preview = preview,
                Invoke = () => ResetButtons(new[] { id }),
            });
            return rows;
        }

        /// <summary>A paddle set to Secondary function keeps its own function for when the role is removed.</summary>
        private static string? PausedNote(Game? map, GamepadInputId id) =>
            ControllerMap.GetPrimary(map, id).Paused is { Kind: not FunctionKind.Default and not FunctionKind.Nothing } paused
                ? L10n.Format("PausedFunction0", ControllerMap.FunctionName(id, MapSlot.Primary, paused)) : null;

        /// <summary>
        /// "Set M2 to Secondary function" / M1, for each paddle that doesn't have the role yet: the fix for greyed
        /// secondary functions, one press away. Setting one leaves the other's row, so both can be set.
        /// </summary>
        private static IEnumerable<PadRow> PaddleRoleRows()
        {
            foreach (var paddle in new[] { GamepadInputId.BackLeft, GamepadInputId.BackRight })
                if (ControllerMap.Changeable(paddle) && !ControllerMap.IsSecondaryPaddle(paddle))
                    yield return new PadRow
                    {
                        Label = L10n.Get(paddle == GamepadInputId.BackLeft ? "SetLeftPaddleToSecondaryFunction" : "SetRightPaddleToSecondaryFunction"),
                        Glyph = "",
                        Preview = () => ControllerMapArt.Picture(new[] { paddle }),
                        Invoke = () => ControllerMap.SetPaddleRole(paddle, true),
                    };
        }

        /// <summary>A group (A B X Y, the D-pad): one row per button with its Primary and Secondary cells.</summary>
        private void OpenGroupMenu(ControllerMapEditor.Label label)
        {
            var panel = NewMappingPage(label.Name);
            var table = new ControllerSlotTable { Touched = panel.RequestFocus };
            // Offered for this whole visit when no paddle had the role on the way in, so both can be set one after the other.
            bool offerRoles = ControllerMap.SecondaryLayerAvailable && !ControllerMap.SecondaryLayerActive;
            void Build()
            {
                var map = ControllerMap.Editing;
                bool layer = ControllerMap.SecondaryLayerAvailable, active = ControllerMap.SecondaryLayerActive;
                var slots = label.Buttons.Select(id =>
                {
                    var primary = ControllerMap.Options(map, id, MapSlot.Primary);
                    var secondary = ControllerMap.Options(map, id, MapSlot.Secondary);
                    return new ControllerSlotTable.SlotRow(id, ControllerMap.ButtonLabel(id),
                        ControllerMap.PrimaryText(map, id), !ControllerMap.GetPrimary(map, id).IsDefault,
                        primary.Slot.Available ? null : L10n.Get(primary.Slot.ReasonKey ?? "ButtonNotOnThisDevice"),
                        ControllerMap.SecondaryText(id), ControllerMap.HasSecondary(id),
                        secondary.InactiveReasonKey is { } reason ? L10n.Get(reason) : null);
                }).ToList();
                var actions = new List<ControllerSlotTable.ActionRow>();
                if (offerRoles)
                    actions.AddRange(PaddleRoleRows().Select(row => new ControllerSlotTable.ActionRow(row.Label, row.Glyph!, row.Invoke!)));
                actions.Add(new ControllerSlotTable.ActionRow(L10n.Get("ResetTheseButtons"), "",
                    () => ConfirmMapping(L10n.Format("Reset0", label.Name), L10n.Get("Reset"), () => ResetButtons(label.Buttons))));
                // Said once, under the buttons: why the secondary cells are greyed, or the layer's known limit.
                string? note = !layer ? null : L10n.Get(active ? ControllerMap.SecondaryLimitKey : "SecondaryInactive");
                table.SetContent(slots, actions, note, layer);
            }
            Build();
            RebuildOnChange(table, Build);
            table.CellInvoked += OpenAssignPage;
            panel.Preview = () => ControllerMapArt.Picture(table.FocusedButton is { } focused ? new[] { focused } : label.Buttons);
            var hints = new List<(string, string)> { ("↑↓←→", L10n.Get("Move")), ("A", L10n.Get("Change")) };
            if (!_menuOpen) hints.Add(("LB / RB", L10n.Get("SwitchCategory")));
            hints.Add(("B", L10n.Get("Back")));

            if (_menuOpen)
            {
                // The in-game menu has no preview pane: the picture beside the table.
                var preview = new ContentControl { VerticalAlignment = VerticalAlignment.Top, HorizontalContentAlignment = HorizontalAlignment.Stretch };
                var columns = new Grid { ColumnSpacing = 24 };
                columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.3, GridUnitType.Star) });
                columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                columns.Children.Add(table);
                Grid.SetColumn(preview, 1);
                columns.Children.Add(preview);
                panel.SetBody(columns);
                void Redraw() => preview.Content = panel.Preview?.Invoke();
                table.FocusMoved += Redraw;
                Redraw();
            }
            else panel.SetBody(table);
            // In Settings the preview pane redraws on the list's update.
            table.FocusMoved += () => panel.List.RefreshValues();
            panel.ExtraInput = table.Handle;
            ApplyHints(panel, hints.ToArray());
            PushMappingPage(panel, label.Name, L10n.Get(ControllerMap.SecondaryLayerAvailable ? "GroupMenuDescription" : "GroupMenuDescriptionPrimary"));
        }

        // ── Assign page ─────────────────────────────────────────────────

        /// <summary>
        /// What one slot of a button does: quick choices first (use default, default, nothing, Secondary function for a
        /// paddle's primary), then by kind (controller button, keyboard, Windows action), as <see cref="ControllerMap.Options"/>
        /// allows; what it doesn't allow is greyed with the reason. The current choice is ticked. A pick applies and goes
        /// back to the label's menu.
        /// </summary>
        private void OpenAssignPage(GamepadInputId id, MapSlot slot)
        {
            var map = ControllerMap.Editing;
            var options = ControllerMap.Options(map, id, slot);
            bool primary = slot == MapSlot.Primary, paddle = ControllerMap.GroupOf(id) == ButtonGroup.BackPaddles;
            string title = L10n.Format(primary ? "0PrimaryFunction" : "0SecondaryFunction", ControllerMap.ButtonLabel(id));
            var panel = NewMappingPage(title);
            Func<UIElement> preview = () => ControllerMapArt.Picture(new[] { id });

            // What the slot does now. A game map's button that follows the default map ticks only "Use default".
            var state = ControllerMap.GetPrimary(map, id);
            var current = primary ? state.Function : ControllerMap.GetSecondary(id);
            bool inherited = primary && state.Inherited;
            bool Is(FunctionKind kind) => !inherited && current.Kind == kind;
            string? Reason(Availability a) => a.Available ? null : L10n.Get(a.ReasonKey ?? "ButtonNotOnThisDevice");

            void Pick(ButtonFunction function)
            {
                bool done = primary ? ControllerMap.SetPrimary(map, id, function) : ControllerMap.SetSecondary(id, function);
                if (!done) DebugLogger.Log($"[Controller] {id} {slot} can't take {function.Kind}");
                panel.Back?.Invoke();
            }

            PadRow Choice(string label, bool ticked, Availability available, Action pick, string? detail = null) => new()
            {
                Label = label, Detail = detail,
                Value = () => ticked ? "✓" : "",
                Blocked = Reason(available) is { } reason ? () => reason : null,
                Preview = preview,
                Invoke = pick,
            };

            var rows = new List<PadRow>();
            if (primary && map is { } game)
                rows.Add(Choice(L10n.Format("UseDefault0", ControllerMap.PrimaryText(null, id)), inherited, options.UseDefault, () =>
                {
                    ControllerMap.UsePrimaryDefault(game, id);
                    panel.Back?.Invoke();
                }, L10n.Get("UseDefaultDescription")));
            // A paddle's default is to send nothing, so it only gets "Nothing"; a secondary's default is nothing too.
            if (primary && !paddle)
                rows.Add(Choice(ControllerMap.FunctionName(id, slot, ButtonFunction.Default), Is(FunctionKind.Default), options.Default,
                    () => Pick(ButtonFunction.Default)));
            if (primary)
                rows.Add(Choice(L10n.Get("Nothing"), Is(FunctionKind.Nothing) || (paddle && Is(FunctionKind.Default)), options.Nothing,
                    () => Pick(ButtonFunction.None)));
            else
                rows.Add(Choice(L10n.Get("Nothing"), Is(FunctionKind.Default) || Is(FunctionKind.Nothing), options.Default,
                    () => Pick(ButtonFunction.Default)));
            if (primary && paddle)
                rows.Add(Choice(L10n.Get("SecondaryFunction"), Is(FunctionKind.SecondaryFunction), options.SecondaryFunction,
                    () => Pick(ButtonFunction.Secondary), L10n.Get("SecondaryFunctionPaddleDescription")));

            rows.Add(PadRow.Section(L10n.Get("ChooseByKind")));
            rows.Add(new PadRow
            {
                Label = L10n.Get("ControllerButton"), OpensPage = true,
                Value = () => Is(FunctionKind.ControllerButton) ? ControllerMap.FunctionName(id, slot, current) + "  ✓" : "",
                Blocked = Reason(options.ControllerButton) is { } noButton ? () => noButton : null,
                Detail = L10n.Get("ControllerButtonDescription"),
                Preview = preview,
                Invoke = () => OpenOutputPicker(id, panel),
            });
            rows.Add(new PadRow
            {
                Label = L10n.Get("KeyboardKeyOrCombination"), OpensPage = true,
                Value = () => Is(FunctionKind.Keyboard) ? ControllerMap.KeyName(current.Key) + "  ✓" : "",
                Blocked = Reason(options.Keyboard) is { } noKey ? () => noKey : null,
                Detail = primary && options.NoteKey is { } keyNote ? L10n.Get(keyNote) : null,
                Preview = preview,
                Invoke = () => OpenKeyPickerFor(id, slot, panel),
            });
            if (options.WindowsAction.Available)
            {
                rows.Add(PadRow.Section(L10n.Get("WindowsAction")));
                foreach (var action in ControllerMap.WindowsActions)
                    rows.Add(Choice(ControllerMap.ActionName(action), Is(FunctionKind.WindowsAction) && current.Action == action,
                        options.WindowsAction, () => Pick(ButtonFunction.Windows(action))));
            }
            else
                rows.Add(new PadRow { Label = L10n.Get("WindowsAction"), Blocked = () => Reason(options.WindowsAction), Preview = preview });

            int focus = Math.Max(0, rows.FindIndex(row => row.Value?.Invoke() is { } value && value.EndsWith("✓")));
            panel.List.SetRows(rows, focus);
            AddMenuPreview(panel, () => panel.List.Current?.Preview?.Invoke());
            string? note = !primary && options.NoteKey is { } secondaryNote ? L10n.Get(secondaryNote) : null;
            PushMappingPage(panel, title, note ?? ControllerMap.ButtonName(id));
        }

        /// <summary>Another controller button for a primary: the outputs the controller can send, the current one ticked.</summary>
        private void OpenOutputPicker(GamepadInputId id, PadPanel assign)
        {
            var map = ControllerMap.Editing;
            var options = ControllerMap.Options(map, id, MapSlot.Primary);
            var state = ControllerMap.GetPrimary(map, id);
            string title = L10n.Format("0Sends", ControllerMap.ButtonLabel(id));
            var panel = NewMappingPage(title);
            var rows = options.Outputs.Select(output =>
            {
                bool ticked = !state.Inherited && state.Function.Kind == FunctionKind.ControllerButton && state.Function.Button == output;
                return new PadRow
                {
                    Label = output == id ? ControllerMap.ButtonLabel(output) + L10n.Get("ItselfSuffix") : ControllerMap.ButtonLabel(output),
                    Value = () => ticked ? "✓" : "",
                    Preview = () => ControllerMapArt.Picture(new[] { id }),
                    Invoke = () =>
                    {
                        ControllerMap.SetPrimary(map, id, ButtonFunction.Controller(output));
                        panel.Back?.Invoke();
                        assign.Back?.Invoke();
                    },
                };
            }).ToList();
            panel.List.SetRows(rows, Math.Max(0, rows.FindIndex(row => row.Value?.Invoke() == "✓")));
            AddMenuPreview(panel, () => panel.List.Current?.Preview?.Invoke());
            PushMappingPage(panel, title, L10n.Get("TheGameSeesThisButtonInstead"));
        }

        /// <summary>
        /// A key or combination for a slot, on the on-screen keyboard: it opens on the slot's key (its modifiers held), or
        /// on the last key picked. A pick applies and goes back to the label's menu.
        /// </summary>
        private void OpenKeyPickerFor(GamepadInputId id, MapSlot slot, PadPanel assign)
        {
            var map = ControllerMap.Editing;
            bool primary = slot == MapSlot.Primary;
            int? Current()
            {
                var function = primary ? ControllerMap.GetPrimary(map, id).Function : ControllerMap.GetSecondary(id);
                return function.Kind == FunctionKind.Keyboard ? function.Key : null;
            }
            string title = L10n.Format(primary ? "0PrimaryFunction" : "0SecondaryFunction", ControllerMap.ButtonLabel(id));
            var panel = NewMappingPage(title);
            var picker = new KeyPicker(Current, _lastPickedKey) { Margin = new Thickness(4, 4, 0, 0), VerticalAlignment = VerticalAlignment.Top };
            panel.SetBody(picker);
            panel.Preview = () => ControllerMapArt.Picture(new[] { id });
            var hints = new[] { ("✥", L10n.Get("Move")), ("A", L10n.Get("Pick")), ("≡", L10n.Get("Combine")), ("LT / RT", L10n.Get("MoreKeys")), ("B", L10n.Get("Back")) };
            panel.SettingsHints = hints;
            panel.SetHints(hints);
            picker.Picked += key =>
            {
                bool done = primary ? ControllerMap.SetPrimary(map, id, ButtonFunction.Keyboard(key)) : ControllerMap.SetSecondary(id, ButtonFunction.Keyboard(key));
                if (done) _lastPickedKey = KeyCombo.Key(key);
                panel.Back?.Invoke();
                assign.Back?.Invoke();
            };
            picker.Moved += () => panel.List.RefreshValues();
            // ≡ on Ctrl, Shift, Alt or Win holds it with the next key picked; B is left to the page.
            panel.ExtraInput = button => button != PadButton.B && picker.Handle(button);
            string note = primary && ControllerMap.Options(map, id, slot).NoteKey is { } noteKey ? L10n.Get(noteKey) + " " : "";
            PushMappingPage(panel, title, note + L10n.Get("ForACombinationPressMenuOnAModifier"));
        }

        // ── Map, triggers and reset ─────────────────────────────────────

        /// <summary>
        /// Y on the picture page: the default map, then games with their own map, then every other game; within each, the
        /// running game first, then the most recently played.
        /// </summary>
        private void OpenMapChooser()
        {
            var panel = NewMappingPage(L10n.Get("ChooseAMap"));
            var maps = ControllerMap.Maps();
            var rows = new List<PadRow> { PadRow.Section(L10n.Get("AllGames")) };
            rows.AddRange(maps.Where(entry => entry.Game == null).Select(MapRow));
            rows.Add(PadRow.Section(L10n.Get("GamesWithTheirOwnMap")));
            var own = maps.Where(entry => entry.Game != null && entry.HasOwnMap).ToList();
            if (own.Count == 0) rows.Add(new PadRow { Label = L10n.Get("NoneYet"), Enabled = false });
            rows.AddRange(own.Select(MapRow));
            rows.Add(PadRow.Section(L10n.Get("MakeAMapForAGame")));
            rows.AddRange(maps.Where(entry => entry.Game != null && !entry.HasOwnMap).Select(MapRow));
            // Clearing a map lives here too, next to the maps themselves.
            var editing = ControllerMap.Editing;
            rows.Add(PadRow.Section(L10n.Get("Reset")));
            rows.Add(new PadRow
            {
                Label = L10n.Get("ClearThisMap"),
                Detail = L10n.Get("ClearThisMapDescription"),
                Value = () => L10n.Format("0Changed", ControllerMap.ChangeCount(editing)),
                Invoke = () => ConfirmMapping(L10n.Format("Clear0", ControllerMap.MapTitle(editing)), L10n.Get("Clear"), () => ControllerMap.ClearMap(editing)),
            });
            panel.List.SetRows(rows, Math.Max(0, rows.FindIndex(row => row.Glyph == "")));
            PushMappingPage(panel, L10n.Get("ChooseAMap"), L10n.Get("PickTheDefaultMapOrAGame"));

            PadRow MapRow(MapEntry entry) => new()
            {
                Label = entry.Game?.Name ?? L10n.Get("DefaultMap"),
                Glyph = entry.IsEditing ? "" : null,
                PreviewDetail = entry.Game == null ? L10n.Get("UsedByEveryGameWithoutItsOwnMap") : L10n.SourceLabel(entry.Game),
                Value = () => string.Join("  ·  ", new[]
                {
                    entry.IsRunning ? L10n.Get("Running") : null,
                    entry.Changes > 0 ? L10n.Format("0Changed", entry.Changes) : null,
                }.Where(part => part != null)),
                Invoke = () =>
                {
                    ControllerMap.Editing = entry.Game;
                    panel.Back?.Invoke();
                },
            };
        }

        /// <summary>Below the picture: trigger actuation, stick dead zones and vibration (where the controller takes them) and Clear this map.</summary>
        private void OpenTriggersAndReset()
        {
            string title = AdjustTitle();
            var panel = NewMappingPage(title);
            PreviewFeelWhileShown(panel);
            var shape = new List<string>();
            void Build()
            {
                var map = ControllerMap.Editing;
                var rows = TriggerRows(map).ToList();
                rows.AddRange(StickRows(map));
                rows.AddRange(VibrationRows(map));
                rows.Add(PadRow.Section(L10n.Get("Reset")));
                rows.Add(new PadRow
                {
                    Label = L10n.Get("ClearThisMap"), Glyph = "",
                    Detail = L10n.Get("ClearThisMapDescription"),
                    Value = () => L10n.Format("0Changed", ControllerMap.ChangeCount(map)),
                    Invoke = () => ConfirmMapping(L10n.Format("Clear0", ControllerMap.MapTitle(map)), L10n.Get("Clear"), () => ControllerMap.ClearMap(map)),
                });
                SetRowsKeepingFocus(panel, shape, rows, null);
            }
            Build();
            RebuildOnChange(panel, Build);
            AddMenuPreview(panel, () => panel.List.Current?.Preview?.Invoke());
            PushMappingPage(panel, title, ControllerMap.MapTitle(ControllerMap.Editing));
        }

        // ── Helpers ─────────────────────────────────────────────────────

        /// <summary>A yes / cancel page in the mapping pages' stack (Settings or the in-game menu).</summary>
        private void ConfirmMapping(string question, string yes, Action action)
        {
            var panel = NewMappingPage(question);
            panel.List.SetRows(new[]
            {
                new PadRow { Label = yes, Glyph = "", Invoke = () => { panel.Back?.Invoke(); action(); } },
                new PadRow { Label = L10n.Get("Cancel"), Glyph = "", Invoke = () => panel.Back?.Invoke() },
            }, 1);
            PushMappingPage(panel, L10n.Get("Confirm"), question);
        }

        /// <summary>
        /// Set a page's rows again after a change. When the rows are the same ones (by label) only their values are
        /// re-read, so a stepper being changed keeps going; when rows came or went (a paddle got the role), the list is
        /// rebuilt with the focus on the same row, else on <paramref name="fallback"/>.
        /// </summary>
        private static void SetRowsKeepingFocus(PadPanel panel, List<string> shape, List<PadRow> rows, string? fallback)
        {
            var labels = rows.Select(row => (row.Header ? "#" : "") + row.Label).ToList();
            if (labels.SequenceEqual(shape))
            {
                panel.List.RefreshValues();
                return;
            }
            string? focused = panel.List.Current?.Label;
            int index = focused == null ? -1 : rows.FindIndex(row => !row.Header && row.Label == focused);
            if (index < 0 && focused != null && fallback != null) index = rows.FindIndex(row => !row.Header && row.Label == fallback);
            shape.Clear();
            shape.AddRange(labels);
            panel.List.SetRows(rows, Math.Max(0, index));
        }

        /// <summary>
        /// Run <paramref name="build"/> when the mapping changes while <paramref name="element"/> is shown, and when it is
        /// shown again (Settings takes hidden pages out of the tree, so they miss changes meanwhile).
        /// </summary>
        private static void RebuildOnChange(FrameworkElement element, Action build)
        {
            void Changed()
            {
                if (element.DispatcherQueue.HasThreadAccess) build();
                else element.DispatcherQueue.TryEnqueue(() => build());
            }
            element.Loaded += (_, _) =>
            {
                ControllerMap.Changed -= Changed;
                ControllerMap.Changed += Changed;
                build();
            };
            element.Unloaded += (_, _) => ControllerMap.Changed -= Changed;
        }

        /// <summary>In the in-game menu (no preview pane): the focused row's picture beside the list.</summary>
        private void AddMenuPreview(PadPanel panel, Func<UIElement?> preview)
        {
            if (!_menuOpen) return;
            var host = new ContentControl { VerticalAlignment = VerticalAlignment.Top, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            panel.SetListPreview(host);
            void Update() => host.Content = preview();
            panel.List.Updated += Update;
            Update();
        }
    }
}
