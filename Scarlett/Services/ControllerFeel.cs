using System;

namespace Scarlett.Services
{
    /// <summary>
    /// Each stick's dead zones on the Ally's controller chip, in percent of the stick's travel: Inner is how far the stick
    /// moves before games see it move at all, Outer is where games see it fully tilted. Inner 0 and Outer 100 are the
    /// chip's own behaviour.
    /// </summary>
    public sealed class StickDeadZones
    {
        public int LeftInner { get; set; }
        public int LeftOuter { get; set; } = 100;
        public int RightInner { get; set; }
        public int RightOuter { get; set; } = 100;

        public StickDeadZones Copy() => new() { LeftInner = LeftInner, LeftOuter = LeftOuter, RightInner = RightInner, RightOuter = RightOuter };

        /// <summary>
        /// Inside the ranges the panel offers. The two ranges don't meet, so the inner dead zone always stays below the
        /// outer one: the chip is never sent a stick that can't reach full tilt.
        /// </summary>
        public StickDeadZones Clamped() => new()
        {
            LeftInner = Math.Clamp(LeftInner, 0, ControllerFeel.InnerMax),
            LeftOuter = Math.Clamp(LeftOuter, ControllerFeel.OuterMin, 100),
            RightInner = Math.Clamp(RightInner, 0, ControllerFeel.InnerMax),
            RightOuter = Math.Clamp(RightOuter, ControllerFeel.OuterMin, 100),
        };

        public (int Inner, int Outer) Of(bool left) => left ? (LeftInner, LeftOuter) : (RightInner, RightOuter);

        /// <summary>A copy with one value changed (outer: the outer dead zone, else the inner one), clamped.</summary>
        public StickDeadZones With(bool left, bool outer, int value)
        {
            var copy = Copy();
            if (left && outer) copy.LeftOuter = value;
            else if (left) copy.LeftInner = value;
            else if (outer) copy.RightOuter = value;
            else copy.RightInner = value;
            return copy.Clamped();
        }

        public override bool Equals(object? o) => o is StickDeadZones z
            && z.LeftInner == LeftInner && z.LeftOuter == LeftOuter && z.RightInner == RightInner && z.RightOuter == RightOuter;
        public override int GetHashCode() => HashCode.Combine(LeftInner, LeftOuter, RightInner, RightOuter);
    }

    /// <summary>What Scarlett writes to the chip besides the mapping and the trigger ranges. A null part is left alone.</summary>
    /// <param name="TriggerMotors">Also set the trigger motors' strength (the Xbox Allys), to the same value.</param>
    internal sealed record ChipFeel(StickDeadZones? DeadZones, int? Vibration, bool TriggerMotors);

    /// <summary>
    /// Stick dead zones and vibration strength on the Ally's controller chip: the value rules and the reports, kept apart
    /// from the HID code (AllyController) so they can be tested.
    /// The chip's configuration commands are 64-byte feature reports: report id 0x5A, command page 0xD1, the command, the
    /// number of value bytes, then the values. Command 0x05 (trigger ranges: start and full per trigger, in percent) is
    /// the one Scarlett already writes; 0x04 is the same layout for the sticks (left inner, left outer, right inner,
    /// right outer), and 0x06 sets the left and right grip motors' strength in percent (100 = as strong as the game
    /// asks). The Xbox Allys take the trigger motors' strength on 0x1C, laid out like 0x06. Sources: the Linux hid-asus
    /// Ally driver (ROG Ally, Ally X) and G-Helper (every Ally, 0x1C on the Xbox Allys).
    /// </summary>
    internal static class ControllerFeel
    {
        public const int ReportLength = 64;
        private const byte ReportId = 0x5A, CodePage = 0xD1;
        private const byte CmdStickDeadZones = 0x04, CmdVibration = 0x06, CmdTriggerVibration = 0x1C;

        /// <summary>The panel's ranges: an inner dead zone up to 40%, an outer one from 60%, in steps of 5.</summary>
        public const int InnerMax = 40, OuterMin = 60, DeadZoneStep = 5;

        /// <summary>Vibration strength in percent, in steps of 10. 100 is the chip's own: as strong as the game asks.</summary>
        public const int VibrationDefault = 100, VibrationStep = 10;

        /// <summary>
        /// The Allys whose chip takes these commands from Scarlett: the ones it already writes trigger ranges to (ROG Ally,
        /// Ally X, ROG Xbox Ally, ROG Xbox Ally X). The X20 isn't one: Scarlett doesn't open its controller.
        /// </summary>
        public static bool Supports(string? board) => board is "RC71L" or "RC72L" or "RC73X" or "RC73Y";

        /// <summary>Models that also get the trigger motors' strength (0x1C), as G-Helper sends it to both Xbox Allys.</summary>
        public static bool SetsTriggerMotors(string? board) => board is "RC73X" or "RC73Y";

        /// <summary>
        /// The dead zones to write for a context: its own, else the default map's. Nothing (null) until either was ever set,
        /// so a chip nobody changed here is never written; once a game has its own, every other context gets the chip's
        /// own behaviour back rather than keeping that game's.
        /// </summary>
        public static StickDeadZones? DeadZonesFor(StickDeadZones? own, StickDeadZones? fallback, bool anyGameHasOwn) =>
            (own ?? fallback ?? (anyGameHasOwn ? new StickDeadZones() : null))?.Clamped();

        /// <summary>The vibration strength to write for a context, by the same rule as <see cref="DeadZonesFor"/>.</summary>
        public static int? VibrationFor(int? own, int? fallback, bool anyGameHasOwn)
        {
            int? value = own ?? fallback ?? (anyGameHasOwn ? VibrationDefault : (int?)null);
            return value is int v ? ClampVibration(v) : null;
        }

        public static int ClampVibration(int percent) => Math.Clamp(percent, 0, 100);

        /// <summary>One step of a dead zone (outer: the outer one) from <paramref name="value"/>, kept in its range.</summary>
        public static int StepDeadZone(int value, bool outer, int dir) =>
            outer ? Math.Clamp(value + dir * DeadZoneStep, OuterMin, 100) : Math.Clamp(value + dir * DeadZoneStep, 0, InnerMax);

        public static int StepVibration(int value, int dir) => ClampVibration(value + dir * VibrationStep);

        /// <summary>The stick dead zones page's values, top to bottom: the left stick's inner and outer, then the right's.</summary>
        public static readonly (bool Left, bool Outer)[] DeadZoneOrder = { (true, false), (true, true), (false, false), (false, true) };

        /// <summary>
        /// Which value (in <see cref="DeadZoneOrder"/>) the dead zones page selects first: opened from a stick click's
        /// menu, that stick's inner dead zone; otherwise the left stick's.
        /// </summary>
        public static int FirstDeadZone(bool? left) => Array.IndexOf(DeadZoneOrder, (left != false, false));

        /// <summary>An inner dead zone of 0 reads "None"; every other value as a percentage.</summary>
        public static bool IsNoDeadZone(int value, bool outer) => !outer && value <= 0;

        /// <summary>Where a dead zone sits in its range (0–1), for the slider bar.</summary>
        public static double DeadZoneFraction(int value, bool outer) => outer
            ? Math.Clamp((value - OuterMin) / (double)(100 - OuterMin), 0, 1)
            : Math.Clamp(value / (double)InnerMax, 0, 1);

        /// <summary>Command 0x04: [4] left inner, [5] left outer, [6] right inner, [7] right outer, in percent.</summary>
        public static byte[] DeadZoneReport(StickDeadZones zones)
        {
            var z = zones.Clamped();
            var buf = Report(CmdStickDeadZones, 4);
            buf[4] = (byte)z.LeftInner; buf[5] = (byte)z.LeftOuter; buf[6] = (byte)z.RightInner; buf[7] = (byte)z.RightOuter;
            return buf;
        }

        /// <summary>Command 0x06: [4] left grip motor, [5] right grip motor, in percent. Both get the one strength.</summary>
        public static byte[] VibrationReport(int percent) => MotorReport(CmdVibration, percent);

        /// <summary>Command 0x1C (Xbox Allys): [4] left trigger motor, [5] right trigger motor, in percent.</summary>
        public static byte[] TriggerVibrationReport(int percent) => MotorReport(CmdTriggerVibration, percent);

        private static byte[] MotorReport(byte cmd, int percent)
        {
            byte v = (byte)ClampVibration(percent);
            var buf = Report(cmd, 2);
            buf[4] = v; buf[5] = v;
            return buf;
        }

        private static byte[] Report(byte cmd, byte length)
        {
            var buf = new byte[ReportLength];
            buf[0] = ReportId; buf[1] = CodePage; buf[2] = cmd; buf[3] = length;
            return buf;
        }
    }

    /// <summary>Which dead zone ring a stick just reached on the dead zones page (for a pulse in the controller).</summary>
    internal enum StickRing { None, Inner, Outer }

    /// <summary>
    /// One stick on the dead zones page: tells when it reaches a ring, so the controller can pulse once as it does.
    /// The reading is where games see the stick: the chip applies the dead zones before Windows gets it (the page keeps
    /// the edited values on the chip), so the stick's own position isn't visible. Inside the inner dead zone the reading
    /// is 0; leaving it, the reading leaves 0 (the inner ring); at the outer one it reaches full tilt (the outer ring).
    /// Each ring pulses once on the way out; moving back in re-arms it without a pulse (once back in, the stick has
    /// nothing new to tell). Resting on a ring doesn't repeat: a ring re-arms only once the reading is clearly back
    /// inside it. A changed value moves the rings under a resting stick: for a moment after, the stick is followed
    /// without pulses, so where it rests then doesn't count as a crossing.
    /// </summary>
    internal sealed class StickRingTracker
    {
        /// <summary>Out of the inner dead zone once the reading is this far out; back in once it's this close to 0.</summary>
        public const double InnerOut = 0.04, InnerBack = 0.01;

        /// <summary>
        /// Full tilt from this far out (a stick's reading may stop short of 1 on its diagonals, even with no outer dead
        /// zone); away from it again below <see cref="FullTiltBack"/>.
        /// </summary>
        public const double FullTilt = 0.95, FullTiltBack = 0.88;

        /// <summary>How long after a dead zone changes (or the page opens) the stick is followed without pulses, while the chip takes the new value.</summary>
        public const long SettleMs = 300;

        /// <summary>The shortest time between two pulses for the same ring.</summary>
        public const long RepeatMs = 120;

        private bool _started, _outOfInner, _atFullTilt;
        private int _inner, _outer;
        private long _settleUntil, _lastInner = long.MinValue / 2, _lastOuter = long.MinValue / 2;

        /// <summary>Start again (the page is shown again): the next reading is taken quietly, as when the page opens.</summary>
        public void Reset() => _started = false;

        /// <summary>
        /// The stick's reading now (x, y: -1 to 1, as games see it) under its dead zones (inner, outer: percent) at
        /// <paramref name="nowMs"/>; returns the ring it just reached, if any. With both reached at once (a quick flick),
        /// the outer one.
        /// </summary>
        public StickRing Update(double x, double y, int inner, int outer, long nowMs)
        {
            double length = Math.Sqrt(x * x + y * y);
            if (double.IsNaN(length)) length = 0;
            if (!_started || inner != _inner || outer != _outer)
            {
                _started = true;
                _inner = inner;
                _outer = outer;
                _settleUntil = nowMs + SettleMs;
            }
            bool quiet = nowMs < _settleUntil;

            bool reachedInner = false, reachedOuter = false;
            if (!_outOfInner && length >= InnerOut) { _outOfInner = true; reachedInner = true; }
            else if (_outOfInner && length <= InnerBack) _outOfInner = false;
            if (!_atFullTilt && length >= FullTilt) { _atFullTilt = true; reachedOuter = true; }
            else if (_atFullTilt && length < FullTiltBack) _atFullTilt = false;

            if (quiet) return StickRing.None;
            if (reachedOuter && nowMs - _lastOuter >= RepeatMs)
            {
                _lastOuter = nowMs;
                if (reachedInner) _lastInner = nowMs;
                return StickRing.Outer;
            }
            // An inner dead zone of None has no ring to leave.
            if (reachedInner && inner > 0 && nowMs - _lastInner >= RepeatMs)
            {
                _lastInner = nowMs;
                return StickRing.Inner;
            }
            return StickRing.None;
        }
    }
}
