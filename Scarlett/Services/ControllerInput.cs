using Microsoft.UI.Dispatching;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Windows.Gaming.Input;

namespace Scarlett.Services
{
    public enum PadButton { Up, Down, Left, Right, A, B, X, Y, LB, RB, LT, RT, Menu, View }

    /// <summary>
    /// Polls controllers at ~60 Hz and turns them into button presses, with auto-repeat for
    /// directions. Fires on the UI thread. The non-activating in-game menu leaves the game's window in the
    /// foreground, where XInput and Windows.Gaming.Input don't reach us: it reads the controller's raw HID
    /// reports instead (BackgroundGamepad), plus XInput in case the system does deliver it.
    /// </summary>
    public sealed class ControllerInput : IDisposable
    {
        private const double StickThreshold = 0.55;
        private const double TriggerThreshold = 0.5;
        private static readonly TimeSpan RepeatDelay = TimeSpan.FromMilliseconds(380);
        private static readonly TimeSpan RepeatRate = TimeSpan.FromMilliseconds(95);
        // Left / right adjust sliders: holding them speeds up, so crossing a long range doesn't crawl.
        private static readonly TimeSpan RepeatRateFast = TimeSpan.FromMilliseconds(45), FastAfter = TimeSpan.FromMilliseconds(1100);
        private readonly Dictionary<PadButton, DateTime> _heldSince = new();

        private readonly DispatcherQueueTimer _timer;
        private readonly Dictionary<PadButton, DateTime> _held = new();
        private readonly HashSet<PadButton> _prev = new(), _current = new();
        private bool _priming = true;
        private bool _background;
        /// <summary>The left stick moved the focus at the last poll (see <see cref="StickNavigation"/>).</summary>
        private bool _sticksNavigated = true;

        public event Action<PadButton>? Pressed;

        public ControllerInput(DispatcherQueue dispatcher)
        {
            _timer = dispatcher.CreateTimer();
            _timer.Interval = TimeSpan.FromMilliseconds(16);
            _timer.IsRepeating = true;
            _timer.Tick += (_, _) => Poll();
        }

        public void Start()
        {
            if (_timer.IsRunning) return;
            // Ignore whatever is held at the moment we start (e.g. the A that opened this screen).
            _priming = true;
            _timer.Start();
        }

        public void Stop() => _timer.Stop();

        /// <summary>True while the button is down (as of the last poll).</summary>
        public bool IsHeld(PadButton button) => _prev.Contains(button);

        public void Dispose() => _timer.Stop();

        internal void UseBackgroundController(bool enabled)
        {
            if (_background == enabled) return;
            DebugLogger.Log($"[Input] background controller {(enabled ? "on" : "off")}");
            BackgroundGamepad.SetActive(enabled);
            _background = enabled;
            _priming = true;
            _held.Clear();
        }

        private bool _polling;

        /// <summary>
        /// One poll at a time. A Pressed handler that waits on the UI thread lets this timer fire again inside it; the
        /// inner poll then cleared the set the outer one was still walking ("Collection was modified"), which ended the
        /// app with nothing in the log. An error in a handler is logged instead of ending the app, too.
        /// </summary>
        private void Poll()
        {
            if (_polling) return;
            _polling = true;
            try { PollOnce(); }
            catch (Exception ex)
            {
                DebugLogger.Log($"[CRASH] controller input: {ex}");
                // Don't deliver the same press again on the next poll.
                _prev.Clear();
                _prev.UnionWith(_current);
            }
            finally { _polling = false; }
        }

        private void PollOnce()
        {
            var now = _current;
            now.Clear();
            // A page testing the sticks (the dead zones page) holds them off: then only the D-pad moves the focus.
            bool sticks = StickNavigation.Active;
            bool sticksBack = sticks && !_sticksNavigated;
            _sticksNavigated = sticks;
            if (_background)
            {
                for (uint slot = 0; slot < 4; slot++)
                {
                    if (XInputGetState(slot, out var state) != 0) continue;
                    var b = (GamepadButtons)(((state.Buttons & 0x000F) << 6)
                        | ((state.Buttons & 0x0030) >> 4) | ((state.Buttons & 0x0300) << 2)
                        | ((state.Buttons & 0xF000) >> 10));
                    AddReading(b, state.LeftX / 32768.0, state.LeftY / 32768.0, state.LeftTrigger / 255.0, state.RightTrigger / 255.0);
                }
                // XInput only reaches the app in front, and the game is in front: the controller's raw HID reports do reach us.
                var raw = BackgroundGamepad.Current;
                AddReading(raw.Buttons, raw.X, raw.Y, raw.LeftTrigger, raw.RightTrigger);
            }
            else
            {
                foreach (var pad in Gamepad.Gamepads)
                {
                    var r = pad.GetCurrentReading();
                    AddReading(r.Buttons, r.LeftThumbstickX, r.LeftThumbstickY, r.LeftTrigger, r.RightTrigger);
                }
            }

            void AddReading(GamepadButtons b, double x, double y, double lt, double rt)
            {
                if (!sticks) x = y = 0;
                if ((b & GamepadButtons.DPadUp) != 0 || y > StickThreshold) now.Add(PadButton.Up);
                if ((b & GamepadButtons.DPadDown) != 0 || y < -StickThreshold) now.Add(PadButton.Down);
                if ((b & GamepadButtons.DPadLeft) != 0 || x < -StickThreshold) now.Add(PadButton.Left);
                if ((b & GamepadButtons.DPadRight) != 0 || x > StickThreshold) now.Add(PadButton.Right);
                if ((b & GamepadButtons.A) != 0) now.Add(PadButton.A);
                if ((b & GamepadButtons.B) != 0) now.Add(PadButton.B);
                if ((b & GamepadButtons.X) != 0) now.Add(PadButton.X);
                if ((b & GamepadButtons.Y) != 0) now.Add(PadButton.Y);
                if ((b & GamepadButtons.LeftShoulder) != 0) now.Add(PadButton.LB);
                if ((b & GamepadButtons.RightShoulder) != 0) now.Add(PadButton.RB);
                if ((b & GamepadButtons.Menu) != 0) now.Add(PadButton.Menu);
                if ((b & GamepadButtons.View) != 0) now.Add(PadButton.View);
                if (lt > TriggerThreshold) now.Add(PadButton.LT);
                if (rt > TriggerThreshold) now.Add(PadButton.RT);
            }

            if (_priming)
            {
                if (now.Count == 0) _priming = false;
                _prev.Clear();
                _prev.UnionWith(now);
                return;
            }

            // The sticks navigate again (the dead zones page was left): a stick still held from testing is not a press,
            // and doesn't repeat, until it is let go.
            if (sticksBack)
                foreach (var btn in now)
                    if (IsDirection(btn) && _prev.Add(btn)) _held[btn] = DateTime.MaxValue;

            var t = DateTime.UtcNow;
            foreach (var btn in now)
            {
                if (!_prev.Contains(btn))
                {
                    _held[btn] = t + RepeatDelay;
                    _heldSince[btn] = t;
                    PointerHider.ControllerUsed(); // controller first: no mouse pointer over Scarlett
                    Pressed?.Invoke(btn);
                }
                else if (IsDirection(btn) && _held.TryGetValue(btn, out var next) && t >= next)
                {
                    bool fast = btn is PadButton.Left or PadButton.Right && _heldSince.TryGetValue(btn, out var since) && t - since > FastAfter;
                    _held[btn] = t + (fast ? RepeatRateFast : RepeatRate);
                    PointerHider.ControllerUsed();
                    Pressed?.Invoke(btn);
                }
            }
            _prev.Clear();
            _prev.UnionWith(now);
        }

        private static bool IsDirection(PadButton b) =>
            b is PadButton.Up or PadButton.Down or PadButton.Left or PadButton.Right;

        /// <summary>View and Menu are pressed together, or were since the last call.</summary>
        internal static bool IsMenuChordDown()
        {
            const ushort viewAndMenu = 0x0030;
            bool down = BackgroundGamepad.TakeMenuChord();
            for (uint slot = 0; slot < 4; slot++)
                if (XInputGetState(slot, out var state) == 0 && (state.Buttons & viewAndMenu) == viewAndMenu) down = true;
            return down;
        }

        /// <summary>
        /// A controller's Xbox button is down. The documented XInputGetState leaves that button out; the unnamed
        /// export next to it reports it.
        /// </summary>
        internal static bool IsXboxButtonDown()
        {
            const ushort guide = 0x0400;
            if (!_guideReadable) return false;
            try
            {
                for (uint slot = 0; slot < 4; slot++)
                    if (XInputGetStateEx(slot, out var state) == 0 && (state.Buttons & guide) != 0) return true;
            }
            catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
            {
                _guideReadable = false;
                DebugLogger.Log($"[Input] the Xbox button can't be read on this PC: {ex.Message}");
            }
            return false;
        }

        private static bool _guideReadable = true;

        [StructLayout(LayoutKind.Sequential)]
        private struct XInputState
        {
            public uint Packet;
            public ushort Buttons;
            public byte LeftTrigger, RightTrigger;
            public short LeftX, LeftY, RightX, RightY;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct XInputStateEx
        {
            public uint Packet;
            public ushort Buttons;
            public byte LeftTrigger, RightTrigger;
            public short LeftX, LeftY, RightX, RightY;
            public uint Reserved;
        }

        [DllImport("xinput1_4.dll")]
        private static extern uint XInputGetState(uint index, out XInputState state);

        [DllImport("xinput1_4.dll", EntryPoint = "#100")]
        private static extern uint XInputGetStateEx(uint index, out XInputStateEx state);
    }
}
