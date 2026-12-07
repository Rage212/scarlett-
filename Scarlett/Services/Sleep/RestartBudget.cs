using System;

namespace Scarlett.Services.Sleep
{
    /// <summary>
    /// How many times a crashed process may be started again before giving up. Each attempt counts, failed or not; the
    /// count starts over once there has been no attempt for <see cref="StableAfter"/>, so a process that crashes now and
    /// then keeps coming back, and one that crashes in a loop stops being restarted. Used both ways: Scarlett restarting
    /// the power button daemon, and the daemon restarting Scarlett.
    /// </summary>
    internal sealed class RestartBudget
    {
        public const int DefaultAttempts = 3;
        public static readonly TimeSpan DefaultStableAfter = TimeSpan.FromMinutes(5);

        private readonly object _gate = new();
        private int _used;
        private DateTime _last;

        public RestartBudget(int attempts = DefaultAttempts, TimeSpan? stableAfter = null)
        {
            Attempts = attempts;
            StableAfter = stableAfter ?? DefaultStableAfter;
        }

        public int Attempts { get; }
        public TimeSpan StableAfter { get; }

        /// <summary>Take one attempt. False when the budget is spent.</summary>
        public bool TryConsume(DateTime now)
        {
            lock (_gate)
            {
                if (_used > 0 && now - _last >= StableAfter) _used = 0;
                if (_used >= Attempts) return false;
                _used++;
                _last = now;
                return true;
            }
        }

        /// <summary>Attempts counted right now (0 once things have been stable).</summary>
        public int Used(DateTime now)
        {
            lock (_gate) return _used > 0 && now - _last >= StableAfter ? 0 : _used;
        }
    }
}
