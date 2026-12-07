using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Windows.Devices.Enumeration;
using Windows.Devices.Lights;
using Windows.Devices.Lights.Effects;
using Windows.Foundation.Metadata;

namespace Scarlett.Services
{
    /// <summary>
    /// The stick lights of an Ally whose controller is a Windows Dynamic Lighting device (a HID LampArray, the ROG Xbox
    /// Ally X): set through <c>Windows.Devices.Lights</c>, as the chip ignores ASUS's Aura reports while Windows drives
    /// it. Windows hands the lamps to one app at a time: the app in front, else the background controller the user put
    /// first under Settings → Personalization → Dynamic Lighting → Background light control (Scarlett is offered there
    /// by the <c>com.microsoft.windows.lighting</c> app extension in its manifest). An app can't take them otherwise.
    /// <list type="bullet">
    /// <item>The device is looked for once (<see cref="Detect"/>), without opening it: opening it is what asks Windows
    /// for the lamps, so it waits for the first lighting write (nothing is asked before the user set the lights).</item>
    /// <item>When Windows gives the lamps back (<see cref="LampArray.AvailabilityChanged"/>), <see cref="Regained"/>
    /// fires once and the look is shown again; when it takes them, the effects stop. Never a retry loop.</item>
    /// <item>Effects run on Windows' own effect playlists (no timer of Scarlett's), and only while the lamps are Scarlett's.</item>
    /// </list>
    /// Every call blocks briefly: off the UI thread only. All of it under one lock.
    /// </summary>
    internal static class AllyLampArray
    {
        private static readonly object _gate = new();
        private static string? _deviceId;
        private static LampArray? _lamps;
        private static readonly List<LampArrayEffectPlaylist> _playing = new();
        private static LampLook? _shown;
        private static volatile bool _available, _lostInBackground;

        /// <summary>Raised (on a Windows thread) when Windows gives the lamps back to Scarlett.</summary>
        public static event Action? Regained;

        /// <summary>Whether the Ally's controller is a LampArray (after <see cref="Detect"/>).</summary>
        public static bool Found => _deviceId != null;

        /// <summary>The controller's LampArray device id (after <see cref="Detect"/>), for its Dynamic Lighting key.</summary>
        public static string? DeviceId => _deviceId;

        /// <summary>Whether the window in front is one of Scarlett's.</summary>
        public static bool ScarlettIsInFront => ScarlettInFront();

        /// <summary>Who has the lamps as far as Scarlett can tell (for Settings; never blocks on Windows).</summary>
        public static StickLampsHolder Holder =>
            StickLightingLamps.Holder(_lamps != null, _available, ScarlettInFront(), _lostInBackground);

        /// <summary>
        /// Looks for a LampArray belonging to the Ally's controller and logs every LampArray found. Doesn't open it.
        /// </summary>
        public static bool Detect()
        {
            try
            {
                var found = DeviceInformation.FindAllAsync(LampArray.GetDeviceSelector()).AsTask().GetAwaiter().GetResult();
                DebugLogger.Log($"[Lighting] Dynamic Lighting devices: {found.Count}");
                string? ally = null;
                foreach (var device in found)
                {
                    bool ours = StickLightingLamps.IsAllyLampArray(device.Id);
                    DebugLogger.Log($"[Lighting]   {device.Name}: {device.Id}{(ours ? " (the Ally's controller)" : "")}");
                    if (ours) ally ??= device.Id;
                }
                lock (_gate) _deviceId = ally;
                return ally != null;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Lighting] looking for Dynamic Lighting devices failed: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Shows a look if Windows gives Scarlett the lamps now, opening the device first (which asks Windows for
        /// them). True when shown; false when the lamps are another app's (they are then shown when Windows gives them
        /// back) or the device is gone.
        /// </summary>
        public static bool Show(LampLook look, string why)
        {
            lock (_gate)
            {
                var lamps = OpenLocked();
                if (lamps == null) return false;
                _available = IsAvailable(lamps);
                if (!_available)
                {
                    DebugLogger.Log($"[Lighting] {why}: Windows has the lamps with another app"
                        + $"{(ScarlettInFront() ? " even with Scarlett in front" : " while Scarlett is in the background")}; shown when they are Scarlett's again");
                    _shown = look;
                    return false;
                }
                StopLocked();
                Play(lamps, look);
                _shown = look;
                DebugLogger.Log($"[Lighting] {why}: {look.Describe()} on the Dynamic Lighting lamps");
                return true;
            }
        }

        /// <summary>
        /// Gives the lamps back to Windows (another control app has the lights): stops the effects and lets go of the
        /// device, so Windows passes the lamps to the next app in line.
        /// </summary>
        public static void Release(string why)
        {
            lock (_gate)
            {
                if (_lamps == null) return;
                StopLocked();
                try { _lamps.AvailabilityChanged -= OnAvailabilityChanged; } catch { }
                _lamps = null;
                _available = false;
                _shown = null;
                // Windows' grant lasts as long as the device object: have the collector release Scarlett's reference
                // now rather than whenever it gets to it. The object is never disposed by hand: a disposed one throws
                // on any later use, comparisons included, and Windows can hand the same object back when the device
                // is opened again.
                try { GC.Collect(); GC.WaitForPendingFinalizers(); }
                catch (Exception ex) { DebugLogger.Log($"[Lighting] releasing the Dynamic Lighting device failed: {ex.Message}"); }
                DebugLogger.Log($"[Lighting] let go of the Dynamic Lighting lamps ({why})");
            }
        }

        private static LampArray? OpenLocked()
        {
            if (_lamps != null)
            {
                try { if (_lamps.IsConnected) return _lamps; }
                catch { }
                DebugLogger.Log("[Lighting] the Dynamic Lighting device went away; opening it again");
                StopLocked();
                try { _lamps.AvailabilityChanged -= OnAvailabilityChanged; } catch { }
                _lamps = null;
            }
            if (_deviceId == null) return null;
            LampArray? lamps = null;
            try { lamps = LampArray.FromIdAsync(_deviceId).AsTask().GetAwaiter().GetResult(); }
            catch (Exception ex) { DebugLogger.Log($"[Lighting] opening the Dynamic Lighting device failed: {ex.Message}"); }
            if (lamps == null)
            {
                // Its id may have changed (it came back as a new device): look again, once. (The lock is re-entrant.)
                _deviceId = null;
                if (!Detect() || _deviceId == null) return null;
                try { lamps = LampArray.FromIdAsync(_deviceId).AsTask().GetAwaiter().GetResult(); }
                catch (Exception ex) { DebugLogger.Log($"[Lighting] opening the Dynamic Lighting device failed: {ex.Message}"); }
                if (lamps == null) return null;
            }
            bool watches = ApiInformation.IsEventPresent("Windows.Devices.Lights.LampArray", "AvailabilityChanged");
            if (watches) lamps.AvailabilityChanged += OnAvailabilityChanged;
            _lamps = lamps;
            _available = IsAvailable(lamps);
            if (_available && !ScarlettInFront()) _lostInBackground = false;
            DebugLogger.Log($"[Lighting] opened the Dynamic Lighting device {lamps.DeviceId}: {lamps.LampCount} lamps, kind {lamps.LampArrayKind}"
                + $", vendor 0x{lamps.HardwareVendorId:X4} product 0x{lamps.HardwareProductId:X4}"
                + $"{(lamps.HardwareVendorId == StickLightingLamps.AsusVendorId ? "" : " (not ASUS's vendor id)")}"
                + $", available {_available}, virtual keys {lamps.SupportsVirtualKeys}, min update interval {lamps.MinUpdateInterval.TotalMilliseconds:0} ms"
                + $"{(watches ? "" : ", no availability events on this Windows")}");
            return lamps;
        }

        private static bool IsAvailable(LampArray lamps)
        {
            // Windows before the ambient lighting APIs: an app has the lamps only in front, and can't tell.
            if (!ApiInformation.IsPropertyPresent("Windows.Devices.Lights.LampArray", "IsAvailable")) return true;
            try { return lamps.IsAvailable; }
            catch { return false; }
        }

        private static void OnAvailabilityChanged(LampArray sender, object args)
        {
            bool regained;
            lock (_gate)
            {
                if (!ReferenceEquals(sender, _lamps)) return;
                bool now = IsAvailable(sender);
                if (now == _available) return;
                _available = now;
                bool inFront = ScarlettInFront();
                if (!now)
                {
                    // Nothing shows while another app has them: stop the effects until they come back.
                    StopLocked();
                    if (!inFront) _lostInBackground = true;
                    DebugLogger.Log($"[Lighting] Windows gave the lamps to another app (Scarlett {(inFront ? "in front" : "in the background")})");
                    return;
                }
                if (!inFront) _lostInBackground = false;
                DebugLogger.Log($"[Lighting] Windows gave the lamps back to Scarlett (Scarlett {(inFront ? "in front" : "in the background")})");
                regained = _shown != null;
            }
            if (regained) Regained?.Invoke();
        }

        private static void StopLocked()
        {
            if (_playing.Count == 0) return;
            try { LampArrayEffectPlaylist.StopAll(_playing.ToList()); }
            catch (Exception ex) { DebugLogger.Log($"[Lighting] stopping the effect failed: {ex.Message}"); }
            _playing.Clear();
        }

        private static void Play(LampArray lamps, LampLook look)
        {
            // The level is in the colours; the device's own brightness stays at full so the two don't multiply.
            lamps.BrightnessLevel = 1.0;
            int count = lamps.LampCount;
            var all = Enumerable.Range(0, count).ToArray();
            switch (look.Shape)
            {
                case LampShape.Breathing:
                {
                    lamps.SetColor(ToColor(new StickColour("black", 0, 0, 0)));
                    var breath = new LampArrayBlinkEffect(lamps, all)
                    {
                        Color = ToColor(look.Colours[0]),
                        AttackDuration = TimeSpan.FromMilliseconds(StickLightingLamps.BreatheInMs),
                        SustainDuration = TimeSpan.FromMilliseconds(StickLightingLamps.BreatheHoldMs),
                        DecayDuration = TimeSpan.FromMilliseconds(StickLightingLamps.BreatheOutMs),
                        RepetitionDelay = TimeSpan.FromMilliseconds(StickLightingLamps.BreathePauseMs),
                        RepetitionMode = LampArrayRepetitionMode.Forever,
                    };
                    var playlist = new LampArrayEffectPlaylist();
                    playlist.Append(breath);
                    _playing.Add(playlist);
                    break;
                }
                case LampShape.Cycle:
                    lamps.SetColor(ToColor(look.Colours[0]));
                    _playing.Add(Ramps(lamps, all, StickLightingLamps.Sequence(look.Colours, 0), look.StepMs));
                    break;
                case LampShape.Rainbow:
                    // A playlist per lamp, each starting at its own place in the wheel, started together.
                    for (int lamp = 0; lamp < count; lamp++)
                    {
                        int start = StickLightingLamps.StartFor(look.Shape, lamp, count, look.Colours.Count);
                        lamps.SetColorForIndex(lamp, ToColor(look.Colours[start]));
                        _playing.Add(Ramps(lamps, new[] { lamp }, StickLightingLamps.Sequence(look.Colours, start), look.StepMs));
                    }
                    break;
                default:
                    lamps.SetColor(ToColor(look.Colours[0]));
                    break;
            }
            if (_playing.Count > 0) LampArrayEffectPlaylist.StartAll(_playing.ToList());
        }

        /// <summary>
        /// A playlist that ramps <paramref name="indices"/> through the colours after the first (where they already
        /// are) and back to it, for ever.
        /// </summary>
        private static LampArrayEffectPlaylist Ramps(LampArray lamps, int[] indices, StickColour[] sequence, int stepMs)
        {
            var playlist = new LampArrayEffectPlaylist { RepetitionMode = LampArrayRepetitionMode.Forever };
            for (int i = 1; i <= sequence.Length; i++)
                playlist.Append(new LampArrayColorRampEffect(lamps, indices)
                {
                    Color = ToColor(sequence[i % sequence.Length]),
                    RampDuration = TimeSpan.FromMilliseconds(stepMs),
                    CompletionBehavior = LampArrayEffectCompletionBehavior.KeepState,
                });
            return playlist;
        }

        private static Windows.UI.Color ToColor(StickColour colour) => new() { A = 255, R = colour.R, G = colour.G, B = colour.B };

        /// <summary>Whether the window in front is one of Scarlett's.</summary>
        private static bool ScarlettInFront()
        {
            try
            {
                var window = GetForegroundWindow();
                if (window == IntPtr.Zero) return false;
                GetWindowThreadProcessId(window, out uint process);
                return process == (uint)Environment.ProcessId;
            }
            catch { return false; }
        }

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    }
}
