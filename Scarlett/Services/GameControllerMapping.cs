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

        /// <summary>The controller was reconnected (see <see cref="AllyController.Reconnect"/>): write the chip's mapping again.</summary>
        internal static void Rewrite()
        {
            if (_instance is { } m) m.ApplyChip(m._chipGame, m._chipInGame, force: true);
        }

        internal static void RefreshAfterResume() => _instance?.RefreshContext();

        private Game? _chipGame;
        private bool _chipInGame;
        private DateTime _chipAt, _lastTick;

        /// <summary>
        /// Write the controller chip's mapping: a game's (or the default) map while a game is in front; outside games
        /// every button is itself except the back buttons, which keep the default map's setting.
        /// </summary>
        private void ApplyChip(Game? game, bool inGame, bool force = false)
        {
            if (!force && inGame == _chipInGame && game?.Key == _chipGame?.Key) return;
            _chipGame = game; _chipInGame = inGame; _chipAt = DateTime.UtcNow;
            // Triggers: the game's own (or the default) while it's in front; the default everywhere else.
            var triggers = !TriggerRangesAvailable ? null
                : _rawTriggers > 0 ? new TriggerRange()
                : (TriggersOf(inGame ? game : null) ?? new TriggerRange()).Copy();
            if (!HardwareRemappingAvailable)
            {
                if (triggers != null)
                    _ = System.Threading.Tasks.Task.Run(() =>
                    {
                        try { AllyController.Apply(null, triggers, force); }
                        catch (Exception ex) { DebugLogger.Log("[Ally] trigger ranges failed: " + ex.Message); }
                    });
                return;
            }
            var snapshot = AllyController.Remappable.Concat(new[] { GamepadInputId.BackLeft, GamepadInputId.BackRight }).Distinct()
                .ToDictionary(id => id, id =>
                {
                    if (!inGame && !AllyController.IsBackButton(id)) return new AllyController.Output(id, 0);
                    var map = inGame ? game : null;
                    return new AllyController.Output(OutputOf(map, id), AllyController.IsBackButton(id) ? KeyOf(map, id) : 0);
                });
            _ = System.Threading.Tasks.Task.Run(() =>
            {
                try { AllyController.Apply(id => snapshot[id], triggers, force); }
                catch (Exception ex) { DebugLogger.Log("[Ally] mapping failed: " + ex.Message); }
            });
        }
        private readonly DispatcherQueue _dispatcher;
        private readonly DispatcherQueueTimer _timer, _maintenance;
        private readonly Func<bool> _menuOpen;
        private readonly HashSet<ushort> _held = new();
        private readonly HashSet<ushort> _desired = new();
        private readonly Dictionary<uint, ushort> _bindings = new();
        private int _pid;
        private bool _ready;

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

        internal static void MenuContextChanged() => _instance?.RefreshContext();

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
            var game = PowerService.GameForForegroundProcess(pid, QuickResume.InputGameKey);
            if (!force && pid == _pid && game?.Key == _chipGame?.Key) return;

            Release();
            _pid = pid;
            if (pid != Environment.ProcessId) _rawTriggers = 0;
            ApplyChip(game, game != null, force);
            _bindings.Clear();
            if (game != null)
            {
                foreach (var (button, _, _) in Buttons)
                {
                    int key = KeyOf(game, button);
                    if (key <= 0) continue;
                    var output = OutputOf(game, button);
                    // A back button that sends no controller button has the chip type its key.
                    if (output == GamepadInputId.Nothing) continue;
                    uint mask = Buttons.FirstOrDefault(b => b.Id == output).Mask;
                    if (mask != 0) _bindings[mask] = (ushort)key;
                }
            }
            if (_bindings.Count == 0) _timer.Stop();
            else if (!_timer.IsRunning) _timer.Start();
        }

        private void PollMappings()
        {
            if (_pid != ContextPid) { RefreshContext(); return; }

            uint pressed = 0;
            for (uint slot = 0; slot < 4; slot++)
                if (XInputGetState(slot, out var state) == 0)
                {
                    pressed |= state.Buttons;
                    if (state.LeftTrigger > 127) pressed |= 1 << 16;
                    if (state.RightTrigger > 127) pressed |= 1 << 17;
                }

            _desired.Clear();
            foreach (var (mask, key) in _bindings)
                if ((mask & pressed) != 0) _desired.Add(key);
            if (!_ready)
            {
                // A button held while leaving the editor must be released before it can type into the game.
                _ready = _desired.Count == 0;
                return;
            }
            foreach (ushort key in _held)
                if (!_desired.Contains(key)) GameSession.SetMappedKey(key, down: false);
            foreach (ushort key in _desired)
                if (!_held.Contains(key)) GameSession.SetMappedKey(key, down: true);
            _held.Clear();
            _held.UnionWith(_desired);
        }

        private void Release()
        {
            foreach (ushort key in _held) GameSession.SetMappedKey(key, down: false);
            _held.Clear();
            _ready = false;
        }

        public void Dispose()
        {
            SettingsStore.Changed -= Reload;
            ForegroundMonitor.Changed -= RefreshContext;
            _maintenance.Stop();
            _timer.Stop();
            if (_instance == this) _instance = null;
            Release();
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
    }
}
