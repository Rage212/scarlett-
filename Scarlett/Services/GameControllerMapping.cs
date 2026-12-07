using Microsoft.UI.Dispatching;
using Scarlett.Models;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace Scarlett.Services
{
    internal sealed class GameControllerMapping : IDisposable
    {
        internal static readonly (GamepadInputId Id, string Label, uint Mask)[] Buttons =
        {
            (GamepadInputId.A, "A", 0x1000), (GamepadInputId.B, "B", 0x2000),
            (GamepadInputId.X, "X", 0x4000), (GamepadInputId.Y, "Y", 0x8000),
            (GamepadInputId.LB, "LB", 0x0100), (GamepadInputId.RB, "RB", 0x0200),
            (GamepadInputId.LT, "LT", 1 << 16), (GamepadInputId.RT, "RT", 1 << 17),
            (GamepadInputId.LS, "Left stick click", 0x0040), (GamepadInputId.RS, "Right stick click", 0x0080),
            (GamepadInputId.DPadUp, "D-pad up", 0x0001), (GamepadInputId.DPadDown, "D-pad down", 0x0002),
            (GamepadInputId.DPadLeft, "D-pad left", 0x0004), (GamepadInputId.DPadRight, "D-pad right", 0x0008),
            (GamepadInputId.BackLeft, "Left back button", 0), (GamepadInputId.BackRight, "Right back button", 0),
        };

        // The current chip mapping protocol targets the Ally X controller interface (0B05:1B4C).
        internal static bool HardwareRemappingAvailable => AllyModel.Current?.BoardPrefix is "RC72L" or "RC73X" or "RC73Y";

        /// <summary>
        /// A button's name for people. The letters and letters-plus-number names (A, LB, LT) read the same everywhere;
        /// the ones that are words go through the resources, so they can be translated.
        /// </summary>
        internal static string LabelOf(GamepadInputId id) => id switch
        {
            GamepadInputId.LS => L10n.Get("LeftStickClick"),
            GamepadInputId.RS => L10n.Get("RightStickClick"),
            GamepadInputId.DPadUp => L10n.Get("DPadUp"),
            GamepadInputId.DPadDown => L10n.Get("DPadDown"),
            GamepadInputId.DPadLeft => L10n.Get("DPadLeft"),
            GamepadInputId.DPadRight => L10n.Get("DPadRight"),
            GamepadInputId.BackLeft => L10n.Get("LeftBackButton"),
            GamepadInputId.BackRight => L10n.Get("RightBackButton"),
            _ => Buttons.First(b => b.Id == id).Label,
        };

        /// <summary>The controller output a button produces in a map (game = null: the default map). Missing = itself.</summary>
        internal static GamepadInputId OutputOf(Game? game, GamepadInputId id, bool inherit = true)
        {
            var self = AllyController.IsBackButton(id) ? GamepadInputId.Nothing : id;
            if (!HardwareRemappingAvailable) return self;
            var settings = SettingsStore.Data;
            if (game != null && settings.GamePadRemaps.TryGetValue(game.Key, out var own) && own.TryGetValue(id, out var o)) return o;
            if ((game == null || inherit) && settings.DefaultPadRemap.TryGetValue(id, out var d)) return d;
            return self;
        }

        /// <summary>On supported controllers, the chip is queried before trigger ranges are written.</summary>
        internal static bool TriggerRangesAvailable => HardwareRemappingAvailable || AllyModel.Current?.BoardPrefix == "RC71L";

        /// <summary>A map's trigger ranges (game = null: the default). A game without its own uses the default when inherit is set.</summary>
        internal static TriggerRange? TriggersOf(Game? game, bool inherit = true)
        {
            var settings = SettingsStore.Data;
            if (game != null && settings.GameTriggers.TryGetValue(game.Key, out var own)) return own;
            return game == null || inherit ? settings.DefaultTriggers : null;
        }

        /// <summary>Stick dead zones and vibration strength: on the Allys whose chip takes them (see ControllerFeel.Supports).</summary>
        internal static bool ControllerFeelAvailable => ControllerFeel.Supports(AllyModel.Current?.BoardPrefix);

        /// <summary>A map's stick dead zones as stored (game = null: the default). A game without its own uses the default when inherit is set.</summary>
        internal static StickDeadZones? DeadZonesOf(Game? game, bool inherit = true)
        {
            var settings = SettingsStore.Data;
            if (game != null && settings.GameDeadZones.TryGetValue(game.Key, out var own)) return own;
            return game == null || inherit ? settings.DefaultDeadZones : null;
        }

        /// <summary>A map's vibration strength as stored, by the same rule as <see cref="DeadZonesOf"/>.</summary>
        internal static int? VibrationOf(Game? game, bool inherit = true)
        {
            var settings = SettingsStore.Data;
            if (game != null && settings.GameVibration.TryGetValue(game.Key, out var own)) return own;
            return game == null || inherit ? settings.DefaultVibration : null;
        }

        /// <summary>
        /// What to write to the chip for a map: nothing on other hardware, while the app in control has the mapping (the
        /// same rule as the buttons), or before either setting was ever changed here.
        /// </summary>
        private static ChipFeel? FeelFor(Game? map)
        {
            if (!ControllerFeelAvailable || PowerService.ThirdPartyHasButtons) return null;
            var settings = SettingsStore.Data;
            var zones = ControllerFeel.DeadZonesFor(map != null && settings.GameDeadZones.TryGetValue(map.Key, out var z) ? z : null,
                settings.DefaultDeadZones, settings.GameDeadZones.Count > 0);
            var strength = ControllerFeel.VibrationFor(map != null && settings.GameVibration.TryGetValue(map.Key, out var v) ? v : (int?)null,
                settings.DefaultVibration, settings.GameVibration.Count > 0);
            if (zones == null && strength == null) return null;
            return new ChipFeel(zones, strength, ControllerFeel.SetsTriggerMotors(AllyModel.Current?.BoardPrefix));
        }

        private static int _feelPreview;

        /// <summary>
        /// While the stick and vibration settings are on screen: the chip carries the map being edited (ControllerMap.Editing)
        /// rather than the one in front, so a game's dead zones show on the stick picture and its vibration is felt. Calls
        /// nest; the last one off puts the context's own values back.
        /// </summary>
        internal static void PreviewFeel(bool on)
        {
            _feelPreview = Math.Max(0, _feelPreview + (on ? 1 : -1));
            if (_instance is { } m) m.ApplyChip(m._chipGame, m._chipInGame, force: true);
        }

        /// <summary>The keyboard key a button types in a map (0 = none).</summary>
        internal static int KeyOf(Game? game, GamepadInputId id)
        {
            var settings = SettingsStore.Data;
            if (game != null && settings.GameControllerMaps.TryGetValue(game.Key, out var own) && own.TryGetValue(id, out var k)) return k;
            return settings.DefaultControllerMap.GetValueOrDefault(id);
        }

        private static GameControllerMapping? _instance;
        private static int _rawTriggers;

        /// <summary>
        /// While the trigger settings are on screen: the chip reports the triggers' whole travel (no actuation point), so
        /// the meter shows how far you really pull. Calls nest; the last one off puts the actuation points back.
        /// </summary>
        internal static void ShowRawTriggers(bool on)
        {
            _rawTriggers = Math.Max(0, _rawTriggers + (on ? 1 : -1));
            if (_instance is { } m) m.ApplyChip(m._chipGame, m._chipInGame, force: true);
        }

        /// <summary>The controller was reconnected (see <see cref="AllyController.Reconnect"/>): write the chip's mapping again, and the lighting.</summary>
        internal static void Rewrite()
        {
            if (_instance is { } m) m.ApplyChip(m._chipGame, m._chipInGame, force: true);
            AllyLighting.Reapply("controller reset");
        }

        private Game? _chipGame;
        private bool _chipInGame;
        private DateTime _chipAt, _lastTick;

        /// <summary>
        /// Write the controller chip's mapping: a game's (or the default) map while a game is in front; outside games
        /// every button is itself except the back buttons, which keep the default map's setting. A back paddle set to
        /// Secondary function types only its stand-in key, everywhere.
        /// </summary>
        private void ApplyChip(Game? game, bool inGame, bool force = false)
        {
            if (_exited) return;
            if (!force && inGame == _chipInGame && game?.Key == _chipGame?.Key) return;
            _chipGame = game; _chipInGame = inGame; _chipAt = DateTime.UtcNow;
            // Triggers: the game's own (or the default) while it's in front; the default everywhere else.
            var triggers = !TriggerRangesAvailable ? null
                : _rawTriggers > 0 ? new TriggerRange()
                : (TriggersOf(inGame ? game : null) ?? new TriggerRange()).Copy();
            // Dead zones and vibration: like the triggers, or the map being edited while its settings are on screen.
            var feel = FeelFor(_feelPreview > 0 ? ControllerMap.Editing : inGame ? game : null);
            // A third-party app in control (G-Helper, Handheld Companion) writes its own button mapping: only the trigger
            // ranges are Scarlett's then (PowerService.ThirdPartyHasButtons). Rewritten when that ends.
            if (!HardwareRemappingAvailable || PowerService.ThirdPartyHasButtons)
            {
                if (triggers != null || feel != null)
                    _ = System.Threading.Tasks.Task.Run(() =>
                    {
                        try { AllyController.Apply(null, triggers, force, feel); }
                        catch (Exception ex) { DebugLogger.Log("[Ally] trigger ranges failed: " + ex.Message); }
                    });
                return;
            }
            var snapshot = AllyController.Remappable.Concat(new[] { GamepadInputId.BackLeft, GamepadInputId.BackRight }).Distinct()
                .ToDictionary(id => id, id =>
                {
                    if (!inGame && !AllyController.IsBackButton(id)) return new AllyController.Output(id, 0);
                    if (IsSecondaryPaddle(id)) return new AllyController.Output(GamepadInputId.Nothing, SentinelOf(id));
                    var map = inGame ? game : null;
                    return new AllyController.Output(OutputOf(map, id), AllyController.IsBackButton(id) ? ChipKey(map, id) : 0);
                });
            _ = System.Threading.Tasks.Task.Run(() =>
            {
                try { AllyController.Apply(id => snapshot[id], triggers, force, feel); }
                catch (Exception ex) { DebugLogger.Log("[Ally] mapping failed: " + ex.Message); }
            });
        }
        private readonly DispatcherQueue _dispatcher;
        private readonly DispatcherQueueTimer _timer, _maintenance;
        private readonly Func<bool> _menuOpen;
        /// <summary>Keys Scarlett holds down, in the order they were pressed (released in reverse).</summary>
        private readonly List<ushort> _held = new();
        private readonly List<ushort> _desired = new();
        /// <summary>XInput button mask → the keys it presses (modifiers first).</summary>
        private readonly Dictionary<uint, IReadOnlyList<ushort>> _bindings = new();
        /// <summary>A back button whose chip types a stand-in key → the keys Scarlett presses while it's down.</summary>
        private readonly Dictionary<GamepadInputId, IReadOnlyList<ushort>> _sentinels = new();
        /// <summary>Secondary functions: hold a Secondary-function paddle, press another button (see <see cref="SecondaryLayer"/>).</summary>
        private readonly List<SecondaryLayer.Chord> _chords = new();
        private readonly HashSet<GamepadInputId> _backsDown = new();
        /// <summary>XInput masks whose secondary Windows action already ran during this press.</summary>
        private uint _actionsFired;
        private int _pid;
        private bool _ready, _exited;

        /// <summary>
        /// A secondary function's Windows action (a HoldShortcuts action id) should run now. Raised on the UI thread;
        /// MainWindow runs it the way a hold shortcut runs.
        /// </summary>
        internal static event Action<string>? ActionRequested;

        public GameControllerMapping(DispatcherQueue dispatcher, Func<bool> menuOpen)
        {
            _menuOpen = menuOpen;
            _dispatcher = dispatcher;
            _instance = this;
            _timer = dispatcher.CreateTimer();
            _timer.Interval = TimeSpan.FromMilliseconds(16);
            _timer.Tick += (_, _) => PollMappings();
            _maintenance = dispatcher.CreateTimer();
            _maintenance.Interval = TimeSpan.FromSeconds(2);
            _maintenance.Tick += (_, _) => Maintain();
            var data = SettingsStore.Data;
            if (!data.BackButtonsSeeded)
            {
                data.DefaultPadRemap.TryAdd(GamepadInputId.BackLeft, GamepadInputId.DPadLeft);
                data.DefaultPadRemap.TryAdd(GamepadInputId.BackRight, GamepadInputId.DPadRight);
                data.BackButtonsSeeded = true;
                SettingsStore.Save();
            }
            SettingsStore.Changed += Reload;
            ForegroundMonitor.Changed += RefreshContext;
            Reload();
            _lastTick = DateTime.UtcNow;
            _maintenance.Start();
        }

        internal static void RefreshAfterResume() => _instance?.RefreshContext(force: true);

        internal static void MenuContextChanged()
        {
            _instance?.RefreshContext();
            GyroAimService.MenuContextChanged();
        }

        private void Reload()
        {
            if (_dispatcher.HasThreadAccess) RefreshContext(force: true);
            else _dispatcher.TryEnqueue(() => { if (_instance == this) RefreshContext(force: true); });
        }

        private void Maintain()
        {
            var now = DateTime.UtcNow;
            if (TriggerRangesAvailable && (now - _lastTick > TimeSpan.FromSeconds(5) || now - _chipAt > TimeSpan.FromMinutes(2)))
                RefreshContext(force: true);
            else if (_chipGame == null && _pid > 4 && _pid != Environment.ProcessId)
                RefreshContext(); // the foreground game may have appeared in the library since the last lookup
            _lastTick = now;
        }

        private int ContextPid => _menuOpen() ? Environment.ProcessId : GameSession.ForegroundProcessId;
        private void RefreshContext() => RefreshContext(force: false);

        private void RefreshContext(bool force)
        {
            int pid = ContextPid;
            var game = PowerService.GameForForegroundProcess(pid);
            if (!force && pid == _pid && game?.Key == _chipGame?.Key) return;
            // Outside games the bindings don't depend on which window is in front: moving between the desktop, Scarlett
            // and other apps keeps the back buttons' keys held rather than cutting a combination short.
            if (!force && game == null && _chipGame == null && !_chipInGame && _pid != 0) { _pid = pid; return; }

            Release();
            _pid = pid;
            if (pid != Environment.ProcessId) { _rawTriggers = 0; _feelPreview = 0; }
            ApplyChip(game, game != null, force);
            _bindings.Clear();
            _sentinels.Clear();
            _chords.Clear();
            // Outside games the chip keeps the default map's back buttons (see ApplyChip), so their stand-in keys follow it.
            foreach (var (button, _, _) in Buttons)
            {
                // A Secondary-function paddle only switches the layer: its own button and key wait until the role is removed.
                if (IsSecondaryPaddle(button)) continue;
                int key = KeyOf(game, button);
                if (key <= 0) continue;
                var output = OutputOf(game, button);
                if (output == GamepadInputId.Nothing)
                {
                    // A back button that sends no controller button has the chip type its key, or a stand-in key that
                    // Scarlett turns into the combination (in games and everywhere else).
                    if (UsesSentinel(game, button)) _sentinels[button] = KeyCombo.Keys(key);
                    continue;
                }
                // Keys alongside controller buttons are typed only while a game is in front.
                if (game == null) continue;
                uint mask = Buttons.FirstOrDefault(b => b.Id == output).Mask;
                if (mask != 0) _bindings[mask] = KeyCombo.Keys(key);
            }
            // Secondary functions are the same in every game and outside games, and do nothing while no paddle has the
            // role. The button is seen through XInput as what the chip sends for it: the game's map while a game is in
            // front, the button itself everywhere else.
            if (SecondaryLayerActive)
                _chords.AddRange(SecondaryLayer.Build(SettingsStore.Data.SecondaryFunctions,
                    other => Buttons.FirstOrDefault(b => b.Id == (game != null ? OutputOf(game, other) : other)).Mask));
            if (_bindings.Count == 0 && _sentinels.Count == 0 && _chords.Count == 0) _timer.Stop();
            else if (!_timer.IsRunning) _timer.Start();
        }

        /// <summary>
        /// The chip can type only one key, and only the ones in its table: a back button sending a combination (or a key
        /// the chip can't type) has it type F13 (left) or F14 (right) instead, which Scarlett watches for. A paddle set to
        /// Secondary function always does.
        /// </summary>
        private static bool UsesSentinel(Game? map, GamepadInputId id)
        {
            if (IsSecondaryPaddle(id)) return true;
            if (!HardwareRemappingAvailable || !AllyController.IsBackButton(id) || OutputOf(map, id) != GamepadInputId.Nothing) return false;
            int key = KeyOf(map, id);
            return key > 0 && (KeyCombo.IsCombo(key) || !AllyController.CanType(key));
        }

        private static readonly GamepadInputId[] BackButtons = { GamepadInputId.BackLeft, GamepadInputId.BackRight };

        private static int SentinelOf(GamepadInputId id) => id == GamepadInputId.BackLeft ? 0x7C : 0x7D;

        /// <summary>
        /// Whether a back button is held: the only sign of it is the stand-in key the chip types (the back buttons report
        /// nothing Scarlett can read otherwise), so this works only while it uses one (<see cref="UsesSentinel"/>).
        /// </summary>
        private static bool BackDown(GamepadInputId id) => (GetAsyncKeyState(SentinelOf(id)) & 0x8000) != 0;

        /// <summary>
        /// Whether a back paddle is set to Secondary function (global), on hardware where Scarlett writes the chip. It
        /// then sends nothing by itself, only its stand-in key, and its own primary waits until the role is removed.
        /// </summary>
        internal static bool IsSecondaryPaddle(GamepadInputId id) =>
            HardwareRemappingAvailable && SecondaryLayer.IsPaddle(id) && SettingsStore.Data.SecondaryPaddles.Contains(id);

        /// <summary>Whether the secondary layer is on: this hardware has it and at least one paddle is set to Secondary function.</summary>
        internal static bool SecondaryLayerActive =>
            HardwareRemappingAvailable && SecondaryLayer.HasPaddle(SettingsStore.Data.SecondaryPaddles);

        /// <summary>The key the chip types for a back button: its own key, or the stand-in for one Scarlett sends.</summary>
        private static int ChipKey(Game? map, GamepadInputId id) => UsesSentinel(map, id) ? SentinelOf(id) : KeyOf(map, id);

        private void PollMappings()
        {
            if (_pid != ContextPid) { RefreshContext(); return; }

            _backsDown.Clear();
            if (_sentinels.Count > 0 || _chords.Count > 0)
                foreach (var back in BackButtons)
                    if (BackDown(back)) _backsDown.Add(back);
            // Either Secondary-function paddle (or both) holds the one shared layer.
            bool layerHeld = _chords.Count > 0 && _backsDown.Any(IsSecondaryPaddle);
            uint pressed = 0;
            // XInput from the background with a game in front: relied on as the in-game keys always have (to confirm on
            // the device; see design/controller-panel/research.md 4.4).
            if (_bindings.Count > 0 || layerHeld)
                for (uint slot = 0; slot < 4; slot++)
                    if (XInputGetState(slot, out var state) == 0)
                    {
                        pressed |= state.Buttons;
                        if (state.LeftTrigger > 127) pressed |= 1 << 16;
                        if (state.RightTrigger > 127) pressed |= 1 << 17;
                    }

            _desired.Clear();
            _desired.AddRange(SecondaryLayer.Wanted(_bindings, _sentinels, _chords, layerHeld, _backsDown, pressed));
            var actions = SecondaryLayer.ActionsToRun(_chords, layerHeld, pressed, ref _actionsFired);
            if (!_ready)
            {
                // A button held while leaving the editor must be released before it can type into the game.
                _ready = _desired.Count == 0 && (pressed & _actionsFired) == 0;
                return;
            }
            // A key two held bindings share stays down until neither wants it.
            for (int i = _held.Count - 1; i >= 0; i--)
                if (!_desired.Contains(_held[i]))
                {
                    GameSession.SetMappedKey(_held[i], down: false);
                    _held.RemoveAt(i);
                }
            foreach (ushort key in _desired)
                if (!_held.Contains(key))
                {
                    GameSession.SetMappedKey(key, down: true);
                    _held.Add(key);
                }
            foreach (var action in actions) ActionRequested?.Invoke(action);
        }

        private void Release()
        {
            for (int i = _held.Count - 1; i >= 0; i--) GameSession.SetMappedKey(_held[i], down: false);
            _held.Clear();
            _ready = false;
        }

        /// <summary>
        /// Scarlett is closing: a back paddle whose chip types a stand-in key (Secondary function, or a combination)
        /// would keep typing F13 / F14 with nothing listening, so it goes back to its controller button from the default
        /// map, or a single key the chip can type itself, or nothing. Other buttons are put back to themselves, as
        /// outside games. Written on this thread (a few milliseconds) so it's done before the process ends.
        /// </summary>
        private void RestoreChipForExit()
        {
            if (!HardwareRemappingAvailable || PowerService.ThirdPartyHasButtons || !BackButtons.Any(b => UsesSentinel(null, b))) return;
            var snapshot = AllyController.Remappable.Concat(BackButtons).Distinct().ToDictionary(id => id, id =>
            {
                if (!AllyController.IsBackButton(id)) return new AllyController.Output(id, 0);
                var output = OutputOf(null, id);
                int key = KeyOf(null, id);
                bool chipTypes = output == GamepadInputId.Nothing && key > 0 && !KeyCombo.IsCombo(key) && AllyController.CanType(key);
                return new AllyController.Output(output, chipTypes ? key : 0);
            });
            try { AllyController.Apply(id => snapshot[id]); }
            catch (Exception ex) { DebugLogger.Log("[Ally] restoring the back buttons failed: " + ex.Message); }
        }

        public void Dispose()
        {
            SettingsStore.Changed -= Reload;
            ForegroundMonitor.Changed -= RefreshContext;
            _maintenance.Stop();
            _timer.Stop();
            if (_instance == this) _instance = null;
            Release();
            RestoreChipForExit();
            _exited = true;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct XInputState
        {
            public uint Packet;
            public ushort Buttons;
            public byte LeftTrigger, RightTrigger;
            public short LeftX, LeftY, RightX, RightY;
        }

        [DllImport("xinput1_4.dll")]
        private static extern uint XInputGetState(uint index, out XInputState state);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vk);
    }
}
