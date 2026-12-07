using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services.Library;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services
{
    /// <summary>What a slot holds, as people choose it.</summary>
    internal enum FunctionKind
    {
        /// <summary>Untouched: the button itself (primary) or nothing (secondary).</summary>
        Default,
        /// <summary>The button sends nothing.</summary>
        Nothing,
        /// <summary>Another controller button (primary only, written to the controller chip).</summary>
        ControllerButton,
        /// <summary>A keyboard key or combination (a KeyCombo value).</summary>
        Keyboard,
        /// <summary>A Windows action (a HoldShortcuts action id; secondary only).</summary>
        WindowsAction,
        /// <summary>Back paddles' primary only: the paddle switches the other buttons to their secondary function while held.</summary>
        SecondaryFunction,
    }

    /// <summary>A button's two slots.</summary>
    internal enum MapSlot { Primary, Secondary }

    /// <summary>How the panel groups buttons.</summary>
    internal enum ButtonGroup { Face, BumpersAndTriggers, StickClicks, DPad, BackPaddles }

    /// <summary>One function a slot can hold. Make them with the static members (ButtonFunction.Keyboard(…) etc.).</summary>
    internal readonly record struct ButtonFunction(FunctionKind Kind, GamepadInputId Button = GamepadInputId.Nothing, int Key = 0, string? Action = null)
    {
        public static ButtonFunction Default => new(FunctionKind.Default);
        public static ButtonFunction None => new(FunctionKind.Nothing);
        public static ButtonFunction Secondary => new(FunctionKind.SecondaryFunction);
        public static ButtonFunction Controller(GamepadInputId button) => new(FunctionKind.ControllerButton, button);
        /// <summary>keyCombo: a virtual-key code, with KeyCombo modifier flags for a combination (what KeyPicker.Picked gives).</summary>
        public static ButtonFunction Keyboard(int keyCombo) => new(FunctionKind.Keyboard, Key: keyCombo);
        /// <summary>action: one of <see cref="ControllerMap.WindowsActions"/>.</summary>
        public static ButtonFunction Windows(string action) => new(FunctionKind.WindowsAction, Action: action);
    }

    /// <summary>Whether something is possible; ReasonKey (a resource key, for L10n.Get) says why not, or adds a note.</summary>
    internal readonly record struct Availability(bool Available, string? ReasonKey = null)
    {
        public static Availability Yes => new(true);
        public static Availability No(string reasonKey) => new(false, reasonKey);
    }

    /// <summary>A button as the panel shows it.</summary>
    /// <param name="Name">Long name: "A button", "Left back button".</param>
    /// <param name="Label">Short name: "A", "LB", "Left stick click", "Left back button".</param>
    /// <param name="Exists">The current device has it (back paddles only on an Ally).</param>
    /// <param name="Changeable">Its primary can be changed here (false for an Ally's back paddles without chip remapping).</param>
    internal sealed record MapButton(GamepadInputId Id, string Name, string Label, ButtonGroup Group, bool IsPaddle, bool Exists, bool Changeable);

    /// <summary>A button's primary in one map.</summary>
    /// <param name="Function">What it does in this map now: SecondaryFunction for a paddle in that role.</param>
    /// <param name="IsDefault">Untouched: does what it does without any setting.</param>
    /// <param name="Inherited">A game's map: it follows the default map for this button (no own setting).</param>
    /// <param name="AlongsideKey">With a ControllerButton function: a key also typed in games (settings made on the old page), else 0.</param>
    /// <param name="Paused">A paddle set to Secondary function: its own primary, kept but unused until the role is removed.</param>
    internal sealed record PrimaryState(ButtonFunction Function, bool IsDefault, bool Inherited, int AlongsideKey, ButtonFunction? Paused);

    /// <summary>What one slot of one button may hold on this device.</summary>
    /// <param name="Slot">The slot exists and can be edited at all here.</param>
    /// <param name="InactiveReasonKey">Secondary slots while no paddle is set to Secondary function: kept, do nothing; show greyed with this reason.</param>
    /// <param name="Outputs">The controller buttons ControllerButton may pick (empty when not available).</param>
    /// <param name="NoteKey">A note to show with the slot (a resource key), e.g. the known limit of the secondary layer.</param>
    internal sealed record SlotOptions(Availability Slot, string? InactiveReasonKey,
        Availability Default, Availability Nothing, Availability ControllerButton, Availability Keyboard,
        Availability WindowsAction, Availability SecondaryFunction, Availability UseDefault,
        IReadOnlyList<GamepadInputId> Outputs, string? NoteKey)
    {
        public Availability For(FunctionKind kind) => kind switch
        {
            FunctionKind.Default => Default,
            FunctionKind.Nothing => Nothing,
            FunctionKind.ControllerButton => ControllerButton,
            FunctionKind.Keyboard => Keyboard,
            FunctionKind.WindowsAction => WindowsAction,
            _ => SecondaryFunction,
        };
    }

    /// <summary>A map the panel can edit.</summary>
    /// <param name="Game">null = the default map.</param>
    /// <param name="Title">"Default map", "Hades", "Hades  ·  3 changed".</param>
    /// <param name="Changes">Buttons this map changes.</param>
    /// <param name="HasOwnMap">A game with its own map (always true for the default map).</param>
    /// <param name="IsRunning">The game is running now.</param>
    /// <param name="IsEditing">This is <see cref="ControllerMap.Editing"/>.</param>
    internal sealed record MapEntry(Game? Game, string Title, int Changes, bool HasOwnMap, bool IsRunning, bool IsEditing);

    /// <summary>
    /// Everything the Controller panel needs about button mapping, so the UI never touches how it is stored. Each button
    /// has two slots: a primary, per map (the default map, or a game's own map that falls back to it per button), and a
    /// secondary, global (one set for every game and outside games), performed while a back paddle set to "Secondary
    /// function" is held. All members run on the UI thread. Writes save the settings at once and raise <see cref="Changed"/>;
    /// the controller chip and the run-time listener (GameControllerMapping) follow on their own.
    /// Storage behind it: DefaultPadRemap / GamePadRemaps (controller-button output on the chip), DefaultControllerMap /
    /// GameControllerMaps (keyboard key or combination; 0 in a game's map = nothing here), SecondaryPaddles and
    /// SecondaryFunctions (see <see cref="SecondaryLayer"/>).
    /// </summary>
    internal static class ControllerMap
    {
        static ControllerMap()
        {
            SettingsStore.Changed += () => Changed?.Invoke();
        }

        /// <summary>Something in the mappings changed (any settings save, or the map being edited). Refresh what is shown.</summary>
        public static event Action? Changed;

        // ------------------------------------------------------------------ device and buttons

        /// <summary>Scarlett writes the controller chip here (ROG Ally X, ROG Xbox Ally, ROG Xbox Ally X).</summary>
        public static bool ChipRemapping => GameControllerMapping.HardwareRemappingAvailable;

        /// <summary>The 16 buttons in panel order (face, bumpers and triggers, stick clicks, D-pad, back paddles), with what the device has.</summary>
        public static IReadOnlyList<MapButton> Buttons() =>
            GameControllerMapping.Buttons.Select(b => new MapButton(b.Id, ButtonName(b.Id), ButtonLabel(b.Id), GroupOf(b.Id),
                SecondaryLayer.IsPaddle(b.Id), Exists(b.Id), Changeable(b.Id))).ToList();

        /// <summary>Back paddles exist when the chosen profile is an Ally or the hardware is remappable (as the old page shows them).</summary>
        public static bool Exists(GamepadInputId id) =>
            !SecondaryLayer.IsPaddle(id) || DeviceProfile.Get(SettingsStore.Data.DeviceProfile).Ally != null || ChipRemapping;

        /// <summary>Its primary can be changed: every front button; back paddles only with chip remapping.</summary>
        public static bool Changeable(GamepadInputId id) =>
            Exists(id) && (!SecondaryLayer.IsPaddle(id) || ChipRemapping);

        public static ButtonGroup GroupOf(GamepadInputId id) => id switch
        {
            GamepadInputId.A or GamepadInputId.B or GamepadInputId.X or GamepadInputId.Y => ButtonGroup.Face,
            GamepadInputId.LB or GamepadInputId.RB or GamepadInputId.LT or GamepadInputId.RT => ButtonGroup.BumpersAndTriggers,
            GamepadInputId.LS or GamepadInputId.RS => ButtonGroup.StickClicks,
            GamepadInputId.BackLeft or GamepadInputId.BackRight => ButtonGroup.BackPaddles,
            _ => ButtonGroup.DPad,
        };

        // ------------------------------------------------------------------ primary (per map)

        /// <summary>A button's primary in a map (map = null: the default map; a game's map falls back to it).</summary>
        public static PrimaryState GetPrimary(Game? map, GamepadInputId id)
        {
            var (stored, isDefault, alongside) = StoredPrimary(map, id);
            bool inherited = map != null && OwnPad(map, id) == null && OwnKey(map, id) == null;
            if (GameControllerMapping.IsSecondaryPaddle(id))
                return new PrimaryState(ButtonFunction.Secondary, false, false, 0, stored);
            return new PrimaryState(stored, isDefault, inherited, alongside, null);
        }

        /// <summary>
        /// Set a button's primary in a map. Default: the button itself (a paddle: nothing), also in a game's map (where it
        /// overrides the default map; use <see cref="UsePrimaryDefault"/> to follow it). Keyboard on a front button types
        /// the key alongside the button, in games only (the button's own press still reaches the game); on a paddle the
        /// paddle sends only the key, everywhere. SecondaryFunction (paddles) sets the paddle's global role and keeps its
        /// other primary paused; any other choice for a paddle removes that role. Returns false when the slot can't take
        /// the function here (see <see cref="Options"/>); nothing changes then.
        /// </summary>
        public static bool SetPrimary(Game? map, GamepadInputId id, ButtonFunction function)
        {
            var options = Options(map, id, MapSlot.Primary);
            if (!options.Slot.Available || !options.For(function.Kind).Available) return false;
            bool paddle = SecondaryLayer.IsPaddle(id);
            var self = Self(id);
            var data = SettingsStore.Data;
            switch (function.Kind)
            {
                case FunctionKind.SecondaryFunction:
                    SecondaryLayer.SetPaddle(data.SecondaryPaddles, id, true);
                    break;
                case FunctionKind.Default:
                    // A game's map only needs its own setting when the default map changes the button.
                    if (map == null || StoredPrimary(null, id).IsDefault) { WritePad(map, id, null); WriteKey(map, id, null); }
                    else { if (ChipRemapping) WritePad(map, id, self); WriteKey(map, id, 0); }
                    break;
                case FunctionKind.Nothing:
                    WritePad(map, id, GamepadInputId.Nothing);
                    WriteKey(map, id, map == null ? null : 0);
                    break;
                case FunctionKind.ControllerButton:
                    if (!options.Outputs.Contains(function.Button)) return false;
                    WritePad(map, id, function.Button);
                    WriteKey(map, id, map == null ? null : 0);
                    break;
                case FunctionKind.Keyboard:
                    if (KeyCombo.Key(function.Key) == 0) return false;
                    // A paddle types only the key (the chip types it, or F13 / F14 that Scarlett turns into it); a front
                    // button stays itself and the key is typed alongside it in games.
                    if (paddle || map == null || ChipRemapping) WritePad(map, id, paddle ? GamepadInputId.Nothing : self);
                    WriteKey(map, id, function.Key);
                    break;
                default:
                    return false;
            }
            if (paddle && function.Kind != FunctionKind.SecondaryFunction)
                SecondaryLayer.SetPaddle(data.SecondaryPaddles, id, false);
            SettingsStore.Save();
            return true;
        }

        /// <summary>A game's map: drop its own setting for the button so it follows the default map ("Use default").</summary>
        public static bool UsePrimaryDefault(Game map, GamepadInputId id)
        {
            if (!Changeable(id)) return false;
            WritePad(map, id, null);
            WriteKey(map, id, null);
            SettingsStore.Save();
            return true;
        }

        /// <summary>X on a primary: the default map goes back to Default; a game's map follows the default map again.</summary>
        public static bool ClearPrimary(Game? map, GamepadInputId id) =>
            map == null ? SetPrimary(null, id, ButtonFunction.Default) : UsePrimaryDefault(map, id);

        /// <summary>
        /// Clear a whole map: a game's own keys, buttons, triggers, dead zones and vibration; for the default map its keys,
        /// triggers, dead zones, vibration and front buttons (the back paddles keep their setting, as on the old page).
        /// Secondary functions are global and stay.
        /// </summary>
        public static void ClearMap(Game? map)
        {
            var data = SettingsStore.Data;
            if (map != null) { data.GameControllerMaps.Remove(map.Key); data.GamePadRemaps.Remove(map.Key); data.GameTriggers.Remove(map.Key); }
            else
            {
                data.DefaultControllerMap.Clear();
                data.DefaultTriggers = new TriggerRange();
                foreach (var id in data.DefaultPadRemap.Keys.Where(k => !AllyController.IsBackButton(k)).ToList()) data.DefaultPadRemap.Remove(id);
            }
            ClearFeel(map);
            SettingsStore.Save();
        }

        /// <summary>
        /// A map's dead zones and vibration back to default. A game's map follows the default map again; the default map
        /// gets the chip's own values written out rather than nothing, so the chip doesn't keep what was set. Does not save.
        /// </summary>
        public static void ClearFeel(Game? map)
        {
            var data = SettingsStore.Data;
            if (map != null) { data.GameDeadZones.Remove(map.Key); data.GameVibration.Remove(map.Key); return; }
            if (data.DefaultDeadZones != null) data.DefaultDeadZones = new StickDeadZones();
            if (data.DefaultVibration != null) data.DefaultVibration = ControllerFeel.VibrationDefault;
        }

        // ------------------------------------------------------------------ secondary (global)

        /// <summary>The secondary layer exists on this device (chip remapping); elsewhere nothing of it is shown or runs.</summary>
        public static bool SecondaryLayerAvailable => ChipRemapping;

        /// <summary>The layer is on: available and at least one paddle is set to Secondary function. Otherwise secondaries are kept but do nothing.</summary>
        public static bool SecondaryLayerActive => GameControllerMapping.SecondaryLayerActive;

        /// <summary>
        /// "Another controller button" as a secondary is not possible: Scarlett has no virtual controller, and the chip's
        /// second slot does nothing on this model. Show it as unavailable (<see cref="SecondaryControllerButtonReasonKey"/>).
        /// </summary>
        public const bool SecondaryControllerButtonSupported = false;
        public const string SecondaryControllerButtonReasonKey = "SecondaryControllerButtonUnavailable";

        /// <summary>
        /// The known limit, to state once near the layer: the button's own press still reaches the game (or app) while the
        /// paddle is held; only its ordinary keyboard key is replaced.
        /// </summary>
        public const string SecondaryLimitKey = "SecondaryOwnPressStillReachesGame";

        /// <summary>Paddles set to Secondary function (empty when the layer isn't available).</summary>
        public static IReadOnlyList<GamepadInputId> SecondaryPaddles =>
            SecondaryLayerAvailable ? SettingsStore.Data.SecondaryPaddles.Where(SecondaryLayer.IsPaddle).ToList() : Array.Empty<GamepadInputId>();

        public static bool IsSecondaryPaddle(GamepadInputId id) => GameControllerMapping.IsSecondaryPaddle(id);

        /// <summary>
        /// Set or clear a paddle's Secondary-function role (global, both paddles share one layer). Its own primary is kept
        /// and comes back when the role is removed. False when the layer isn't available or id isn't a paddle.
        /// </summary>
        public static bool SetPaddleRole(GamepadInputId paddle, bool secondary)
        {
            if (!SecondaryLayerAvailable || !SecondaryLayer.IsPaddle(paddle)) return false;
            SecondaryLayer.SetPaddle(SettingsStore.Data.SecondaryPaddles, paddle, secondary);
            SettingsStore.Save();
            return true;
        }

        /// <summary>A button's secondary function: Default (none), Keyboard or WindowsAction. Kept while the layer is off.</summary>
        public static ButtonFunction GetSecondary(GamepadInputId id)
        {
            if (!SettingsStore.Data.SecondaryFunctions.TryGetValue(id, out var f) || !SecondaryLayer.IsSet(f)) return ButtonFunction.Default;
            return KeyCombo.Key(f.Key) != 0 ? ButtonFunction.Keyboard(f.Key) : ButtonFunction.Windows(f.Action!);
        }

        public static bool HasSecondary(GamepadInputId id) => GetSecondary(id).Kind != FunctionKind.Default;

        /// <summary>
        /// Set a button's secondary: Keyboard or WindowsAction; Default / Nothing clears it. Works while the layer is off
        /// (kept, does nothing until a paddle has the role). False for paddles, ControllerButton, or without the layer.
        /// </summary>
        public static bool SetSecondary(GamepadInputId id, ButtonFunction function)
        {
            var options = Options(null, id, MapSlot.Secondary);
            if (!options.Slot.Available || !options.For(function.Kind).Available) return false;
            SecondaryFunction? value = function.Kind switch
            {
                FunctionKind.Keyboard when KeyCombo.Key(function.Key) != 0 => new SecondaryFunction { Key = function.Key },
                FunctionKind.WindowsAction when SecondaryLayer.IsKnownAction(function.Action) => new SecondaryFunction { Action = function.Action },
                FunctionKind.Default or FunctionKind.Nothing => null,
                _ => new SecondaryFunction(),
            };
            if (value is { Key: 0, Action: null }) return false;
            SecondaryLayer.Set(SettingsStore.Data.SecondaryFunctions, id, value);
            SettingsStore.Save();
            return true;
        }

        public static bool ClearSecondary(GamepadInputId id) => SetSecondary(id, ButtonFunction.Default);

        // ------------------------------------------------------------------ capabilities

        /// <summary>What a slot of a button may hold in a map on this device, with reasons for what it can't.</summary>
        public static SlotOptions Options(Game? map, GamepadInputId id, MapSlot slot)
        {
            bool paddle = SecondaryLayer.IsPaddle(id), chip = ChipRemapping;
            var no = Availability.No("ButtonNotOnThisDevice");
            if (!Exists(id) || id == GamepadInputId.Nothing)
                return new SlotOptions(no, null, no, no, no, no, no, no, no, Array.Empty<GamepadInputId>(), null);

            if (slot == MapSlot.Secondary)
            {
                var slotOk = !chip ? Availability.No("SecondaryNeedsChipRemapping")
                    : paddle ? Availability.No("PaddlesHaveNoSecondary") : Availability.Yes;
                if (!slotOk.Available)
                    return new SlotOptions(slotOk, null, slotOk, slotOk, slotOk, slotOk, slotOk, slotOk, slotOk, Array.Empty<GamepadInputId>(), null);
                // A button that sends nothing in this map can't be seen pressed, so its secondary can't start there.
                string note = GameControllerMapping.OutputOf(map, id) == GamepadInputId.Nothing ? "SecondaryNeedsAPress" : SecondaryLimitKey;
                return new SlotOptions(Availability.Yes, SecondaryLayerActive ? null : "SecondaryInactive",
                    Availability.Yes, Availability.Yes, Availability.No(SecondaryControllerButtonReasonKey), Availability.Yes,
                    Availability.Yes, Availability.No("SecondaryFunctionIsForPaddles"), Availability.No("SecondaryIsGlobal"),
                    Array.Empty<GamepadInputId>(), note);
            }

            if (paddle && !chip)
            {
                var blocked = Availability.No("AssignThisButtonInYourDeviceControllerSoftware");
                return new SlotOptions(blocked, null, blocked, blocked, blocked, blocked, blocked, blocked, blocked, Array.Empty<GamepadInputId>(), null);
            }
            var output = !chip ? Availability.No("NeedsChipRemapping")
                : paddle || AllyController.Remappable.Contains(id) ? Availability.Yes
                : Availability.No("TheTriggersCantBeChangedOnTheAlly");
            return new SlotOptions(Availability.Yes, null,
                Default: Availability.Yes,
                Nothing: output,
                ControllerButton: output,
                Keyboard: Availability.Yes,
                WindowsAction: Availability.No("WindowsActionsAreSecondaryOnly"),
                SecondaryFunction: paddle ? Availability.Yes : Availability.No("SecondaryFunctionIsForPaddles"),
                UseDefault: map != null ? Availability.Yes : Availability.No("UseDefaultIsForGameMaps"),
                Outputs: output.Available ? AllyController.Outputs : Array.Empty<GamepadInputId>(),
                NoteKey: paddle ? (map != null ? "PaddleKeyNoteEveryGameRole" : "PaddleKeyNote") : "ButtonKeyNote");
        }

        // ------------------------------------------------------------------ names

        /// <summary>The Windows actions a secondary can run, in display order (HoldShortcuts ids; name them with <see cref="ActionName"/>).</summary>
        public static IReadOnlyList<string> WindowsActions { get; } = HoldShortcuts.Actions.Where(a => a != HoldShortcuts.Nothing).ToArray();

        /// <summary>"Task View", "Game Bar"… for a HoldShortcuts action id.</summary>
        public static string ActionName(string action) => action switch
        {
            HoldShortcuts.TaskView => L10n.Get("HoldActionTaskView"),
            HoldShortcuts.GameBar => L10n.Get("HoldActionGameBar"),
            HoldShortcuts.Screenshot => L10n.Get("HoldActionScreenshot"),
            HoldShortcuts.Record => L10n.Get("HoldActionRecord"),
            HoldShortcuts.Keyboard => L10n.Get("HoldActionKeyboard"),
            HoldShortcuts.TaskManager => L10n.Get("HoldActionTaskManager"),
            _ => L10n.Get("HoldActionNothing"),
        };

        /// <summary>Long button name: "A button", "LB", "Left stick click", "Left back button".</summary>
        public static string ButtonName(GamepadInputId id) => id switch
        {
            GamepadInputId.A or GamepadInputId.B or GamepadInputId.X or GamepadInputId.Y => L10n.Format("0Button", id),
            _ => ButtonLabel(id),
        };

        /// <summary>Short button name, as an output: "A", "LB", "D-pad left", "Nothing".</summary>
        public static string ButtonLabel(GamepadInputId id) => id switch
        {
            GamepadInputId.Nothing => L10n.Get("Nothing"),
            GamepadInputId.A or GamepadInputId.B or GamepadInputId.X or GamepadInputId.Y => id.ToString(),
            _ => GameControllerMapping.LabelOf(id),
        };

        /// <summary>"H", "Left Shift", "Ctrl + Shift + S" for a key value (KeyCombo).</summary>
        public static string KeyName(int value) =>
            KeyCombo.Name(value, KeyPicker.NameOf, key => L10n.Format("Key0", $"0x{key:X2}"), ModifierName);

        /// <summary>The name of a KeyCombo modifier flag: "Ctrl", "Shift", "Alt", "Win".</summary>
        public static string ModifierName(int flag) => flag switch
        {
            KeyCombo.Ctrl => L10n.Get("ModifierCtrl"),
            KeyCombo.Shift => L10n.Get("ModifierShift"),
            KeyCombo.Alt => L10n.Get("ModifierAlt"),
            _ => L10n.Get("ModifierWin"),
        };

        /// <summary>
        /// A function's name in a slot of a button: "A (default)", "Nothing", "B", "Ctrl + Shift + S", "Task View",
        /// "Secondary function". A secondary's Default reads "Nothing".
        /// </summary>
        public static string FunctionName(GamepadInputId id, MapSlot slot, ButtonFunction function) => function.Kind switch
        {
            FunctionKind.Default => slot == MapSlot.Secondary || SecondaryLayer.IsPaddle(id) ? L10n.Get("Nothing")
                : L10n.Format("FunctionDefault0", ButtonLabel(id)),
            FunctionKind.Nothing => L10n.Get("Nothing"),
            FunctionKind.ControllerButton => function.Button == id ? ButtonLabel(id) + L10n.Get("ItselfSuffix") : ButtonLabel(function.Button),
            FunctionKind.Keyboard => KeyName(function.Key),
            FunctionKind.WindowsAction => ActionName(function.Action ?? ""),
            _ => L10n.Get("SecondaryFunction"),
        };

        /// <summary>The primary as one line: "A (default)", "B + H", "Ctrl + Shift + S  ·  default", "Secondary function".</summary>
        public static string PrimaryText(Game? map, GamepadInputId id)
        {
            var p = GetPrimary(map, id);
            string text = FunctionName(id, MapSlot.Primary, p.Function);
            if (p.AlongsideKey != 0) text += " + " + KeyName(p.AlongsideKey);
            if (map != null && p.Inherited && !p.IsDefault) text += L10n.Get("DefaultSuffixMid");
            return text;
        }

        /// <summary>The secondary as one line: "Nothing", "Ctrl + Shift + S", "Task View".</summary>
        public static string SecondaryText(GamepadInputId id) => FunctionName(id, MapSlot.Secondary, GetSecondary(id));

        // ------------------------------------------------------------------ maps

        private static Game? _editing;

        /// <summary>The map being edited: null = the default map. Shared with the in-game menu; reset each run.</summary>
        public static Game? Editing
        {
            get => _editing;
            set
            {
                if (ReferenceEquals(value, _editing)) return;
                _editing = value;
                Changed?.Invoke();
            }
        }

        /// <summary>
        /// The maps to choose from: the default map, then games with their own map, then every other game (apps left
        /// out). Within each group the running game comes first, then the most recently played, then by name.
        /// </summary>
        public static IReadOnlyList<MapEntry> Maps()
        {
            var running = PowerService.RunningGames().Select(g => g.Key).ToHashSet();
            if (PowerService.ForegroundGame is { } fg) running.Add(fg.Key);
            var games = LibraryService.Games.Where(g => !g.IsApp)
                .OrderByDescending(g => running.Contains(g.Key)).ThenByDescending(g => g.LastPlayed)
                .ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            var list = new List<MapEntry> { new(null, MapTitle(null), ChangeCount(null), true, false, _editing == null) };
            foreach (bool own in new[] { true, false })
                foreach (var g in games.Where(g => HasOwnMap(g) == own))
                    list.Add(new MapEntry(g, MapTitle(g), ChangeCount(g), own, running.Contains(g.Key), _editing?.Key == g.Key));
            return list;
        }

        /// <summary>The game has its own keys or buttons.</summary>
        public static bool HasOwnMap(Game game) =>
            SettingsStore.Data.GameControllerMaps.ContainsKey(game.Key) || SettingsStore.Data.GamePadRemaps.ContainsKey(game.Key);

        /// <summary>
        /// Buttons a map changes: a game's buttons with their own setting; the default map's buttons that differ from
        /// themselves (the back paddles' first-run D-pad left / right not counted).
        /// </summary>
        public static int ChangeCount(Game? map)
        {
            var data = SettingsStore.Data;
            if (map != null)
                return (data.GameControllerMaps.TryGetValue(map.Key, out var keys) ? keys.Keys : Enumerable.Empty<GamepadInputId>())
                    .Union(data.GamePadRemaps.TryGetValue(map.Key, out var pads) ? pads.Keys : Enumerable.Empty<GamepadInputId>()).Count();
            return data.DefaultControllerMap.Where(k => k.Value != 0).Select(k => k.Key)
                .Union(data.DefaultPadRemap.Where(p => !IsSeeded(p.Key, p.Value)).Select(p => p.Key)).Count();

            static bool IsSeeded(GamepadInputId id, GamepadInputId output) =>
                (id == GamepadInputId.BackLeft && output == GamepadInputId.DPadLeft) || (id == GamepadInputId.BackRight && output == GamepadInputId.DPadRight);
        }

        /// <summary>"Default map", "Hades", "Hades  ·  3 changed".</summary>
        public static string MapTitle(Game? map)
        {
            if (map == null) return L10n.Get("DefaultMap");
            int n = ChangeCount(map);
            return n > 0 ? L10n.Format("0DotNChanged", map.Name, n) : map.Name;
        }

        // ------------------------------------------------------------------ storage

        private static GamepadInputId Self(GamepadInputId id) => SecondaryLayer.IsPaddle(id) ? GamepadInputId.Nothing : id;

        /// <summary>The primary as stored (ignoring a Secondary-function role).</summary>
        private static (ButtonFunction Function, bool IsDefault, int Alongside) StoredPrimary(Game? map, GamepadInputId id)
        {
            var output = GameControllerMapping.OutputOf(map, id);
            int key = GameControllerMapping.KeyOf(map, id);
            if (KeyCombo.Key(key) == 0) key = 0;
            var self = Self(id);
            if (output != self) return output == GamepadInputId.Nothing
                ? (ButtonFunction.None, false, 0)
                : (ButtonFunction.Controller(output), false, key);
            if (key != 0) return (ButtonFunction.Keyboard(key), false, 0);
            return (SecondaryLayer.IsPaddle(id) ? ButtonFunction.None : ButtonFunction.Default, true, 0);
        }

        private static GamepadInputId? OwnPad(Game map, GamepadInputId id) =>
            SettingsStore.Data.GamePadRemaps.TryGetValue(map.Key, out var own) && own.TryGetValue(id, out var o) ? o : null;

        private static int? OwnKey(Game map, GamepadInputId id) =>
            SettingsStore.Data.GameControllerMaps.TryGetValue(map.Key, out var own) && own.TryGetValue(id, out var k) ? k : null;

        /// <summary>value: an output; null = remove (follow the default, or the button itself in the default map). Does not save.</summary>
        private static void WritePad(Game? map, GamepadInputId id, GamepadInputId? value)
        {
            var settings = SettingsStore.Data;
            Dictionary<GamepadInputId, GamepadInputId> pads;
            if (map == null) pads = settings.DefaultPadRemap;
            else if (!settings.GamePadRemaps.TryGetValue(map.Key, out pads!))
                settings.GamePadRemaps[map.Key] = pads = new Dictionary<GamepadInputId, GamepadInputId>();
            if (value is { } v && !(map == null && v == Self(id))) pads[id] = v;
            else pads.Remove(id);
            if (map != null && pads.Count == 0) settings.GamePadRemaps.Remove(map.Key);
        }

        /// <summary>key: a KeyCombo value; 0 = nothing in this game's map; null = remove (follow the default). Does not save.</summary>
        private static void WriteKey(Game? map, GamepadInputId id, int? key)
        {
            var settings = SettingsStore.Data;
            var keys = settings.DefaultControllerMap;
            if (map != null && !settings.GameControllerMaps.TryGetValue(map.Key, out keys!))
                settings.GameControllerMaps[map.Key] = keys = new Dictionary<GamepadInputId, int>();
            if (key is int value && (value != 0 || map != null)) keys[id] = value;
            else keys.Remove(id);
            if (map != null && keys.Count == 0) settings.GameControllerMaps.Remove(map.Key);
        }
    }
}
