using System;

namespace Scarlett.Services
{
    /// <summary>
    /// When the mouse pointer is hidden over Scarlett's windows (PointerHider applies it): hidden once the last thing that
    /// happened was controller input or Scarlett's own gyro mouse movement, shown again once a real mouse moves or clicks.
    /// Gyro aiming sends mouse movement, which Windows can't tell from a mouse: any mouse movement up to
    /// <see cref="GyroQuietMs"/> after the last gyro movement is taken as gyro's (the last movements can land just as
    /// Scarlett's menu opens, and gyro can keep moving under Scarlett's loading screen over a game). A move counts only once
    /// the pointer has really travelled <see cref="MoveThreshold"/> pixels from where it was first seen after hiding:
    /// Windows sends a mouse move without movement whenever a window appears under the pointer, and mice jitter.
    /// While hidden, PointerHider parks the pointer on a corner pixel of Scarlett's screen (<see cref="ParkingSpot"/>); the
    /// mouse move that Scarlett's own parking produces reports the parked position and is never taken for a mouse, and the
    /// parked position is the starting point a real mouse has to travel from.
    /// WinUI-free; times are milliseconds on one clock (Environment.TickCount64), positions screen pixels.
    /// </summary>
    internal sealed class PointerRules
    {
        internal const long GyroQuietMs = 400;
        internal const int MoveThreshold = 8;

        private long _gyroAt = long.MinValue;
        private long _shownAt = long.MinValue;
        private bool _anchored;
        private int _anchorX, _anchorY;
        private bool _parked;
        private int _parkedX, _parkedY;

        /// <summary>Whether the pointer should be hidden over Scarlett's windows now. Shown at start.</summary>
        internal bool Hidden { get; private set; }

        /// <summary>A controller press or stick push reached Scarlett. True when this changed <see cref="Hidden"/>.</summary>
        internal bool Controller() => Hide();

        /// <summary>Gyro aiming sent mouse movement at this time. True when this changed <see cref="Hidden"/>.</summary>
        internal bool Gyro(long at)
        {
            GyroSeen(at);
            return Hide();
        }

        /// <summary>The latest gyro movement's time, without hiding (read before judging a mouse event).</summary>
        internal void GyroSeen(long at)
        {
            if (at > _gyroAt) _gyroAt = at;
        }

        /// <summary>
        /// Scarlett came back to the front, given the latest gyro movement's time. When the last pointer movement since a
        /// mouse showed the pointer was gyro's, it is hidden: gyro aiming is not the player reaching for a mouse. True when
        /// this changed <see cref="Hidden"/>.
        /// </summary>
        internal bool CameToFront(long gyroAt)
        {
            GyroSeen(gyroAt);
            return !Hidden && _gyroAt != long.MinValue && _gyroAt > _shownAt && Hide();
        }

        /// <summary>
        /// PointerHider moved the pointer to (x, y) to park it. Mouse moves reporting that position are Scarlett's own, and a
        /// real mouse has to travel <see cref="MoveThreshold"/> pixels from it to show the pointer.
        /// </summary>
        internal void Parked(int x, int y)
        {
            _parked = true;
            (_parkedX, _parkedY) = (x, y);
            ResetAnchor();
        }

        /// <summary>Whether the pointer was parked at (x, y) and not seen anywhere else since.</summary>
        internal bool IsParkedAt(int x, int y) => _parked && x == _parkedX && y == _parkedY;

        /// <summary>The mouse pointer is at (x, y) after a mouse move over Scarlett. True when this showed the pointer.</summary>
        internal bool MouseMoved(int x, int y, long now)
        {
            if (!Hidden) return false;
            if (IsParkedAt(x, y)) return false; // Scarlett's own parking move, or a window appearing over the parked pointer
            if (InGyroTail(now))
            {
                // Gyro's own movement: wherever it leaves the pointer is the new starting point.
                _parked = false;
                _anchored = false;
                return false;
            }
            if (!_anchored)
            {
                _anchored = true;
                (_anchorX, _anchorY) = (x, y);
                return false;
            }
            if (Math.Abs(x - _anchorX) + Math.Abs(y - _anchorY) < MoveThreshold) return false;
            return Show(now);
        }

        /// <summary>A mouse button or wheel over Scarlett. True when this showed the pointer.</summary>
        internal bool MouseButton(long now) => Hidden && !InGyroTail(now) && Show(now);

        /// <summary>
        /// Where to park the pointer on a monitor (left and top inclusive, right and bottom exclusive): a corner pixel where
        /// the arrow, drawn down and right of its tip, is off the screen but for that pixel, and where no other monitor
        /// borders the corner (a docked TV would show the rest of the arrow, and the pointer would sit on its edge).
        /// Bottom-right first (only the tip shows), then bottom-left (only the arrow's top row: its tip), then top-right
        /// (the arrow's left edge shows); bottom-right anyway when every corner borders another monitor.
        /// <paramref name="onAnyMonitor"/> tells whether a screen point is on any monitor.
        /// </summary>
        internal static (int X, int Y) ParkingSpot(int left, int top, int right, int bottom, Func<int, int, bool> onAnyMonitor)
        {
            if (Free(right - 1, bottom - 1, 1, 1, onAnyMonitor)) return (right - 1, bottom - 1);
            if (Free(left, bottom - 1, -1, 1, onAnyMonitor)) return (left, bottom - 1);
            if (Free(right - 1, top, 1, -1, onAnyMonitor)) return (right - 1, top);
            return (right - 1, bottom - 1);
        }

        private static bool Free(int x, int y, int outX, int outY, Func<int, int, bool> onAnyMonitor) =>
            !onAnyMonitor(x + outX, y) && !onAnyMonitor(x, y + outY) && !onAnyMonitor(x + outX, y + outY);

        private bool InGyroTail(long now) => _gyroAt != long.MinValue && now - _gyroAt < GyroQuietMs;

        /// <summary>A real mouse starts from the parked position when the pointer is parked, else from where it is next seen.</summary>
        private void ResetAnchor()
        {
            _anchored = _parked;
            if (_parked) (_anchorX, _anchorY) = (_parkedX, _parkedY);
        }

        private bool Hide()
        {
            ResetAnchor();
            if (Hidden) return false;
            Hidden = true;
            return true;
        }

        private bool Show(long now)
        {
            _anchored = false;
            _parked = false;
            _shownAt = now;
            Hidden = false;
            return true;
        }
    }
}
