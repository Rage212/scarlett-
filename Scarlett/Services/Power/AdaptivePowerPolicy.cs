using System;

namespace Scarlett.Services.Power
{
    /// <summary>Adjust a sustained power limit only after consecutive fresh frame-time samples agree.</summary>
    internal sealed class AdaptivePowerPolicy
    {
        private double? _smoothedFrameTime;
        private int _agreement;

        internal int Evaluate(int watts, int minimum, int maximum, int fps, double meanMs, double slowMs, int temperature)
        {
            watts = Math.Clamp(watts, minimum, maximum);
            // Leave thermal headroom for the firmware. Reduce immediately when the high threshold is reached.
            if (temperature >= 85)
            {
                Reset();
                return Math.Max(minimum, watts - 2);
            }

            _smoothedFrameTime = _smoothedFrameTime is double previous ? 0.6 * previous + 0.4 * meanMs : meanMs;
            double target = 1000d / fps;
            int direction = _smoothedFrameTime > target * 1.03 && temperature < 80 ? 1
                : _smoothedFrameTime < target * 1.01 && slowMs <= target * 1.04 ? -1 : 0;
            _agreement = direction != 0 && Math.Sign(_agreement) == direction ? _agreement + direction : direction;
            if (_agreement < 2 && _agreement > -3) return watts;

            _agreement = 0;
            return Math.Clamp(watts + direction, minimum, maximum);
        }

        internal void Reset()
        {
            _smoothedFrameTime = null;
            _agreement = 0;
        }
    }
}
