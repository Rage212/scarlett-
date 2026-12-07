using System;
using System.Threading;

namespace Scarlett.Services.Sleep
{
    /// <summary>
    /// Decides that something has stopped (a message loop's heartbeat, the daemon's pongs) without mistaking standby
    /// for a hang. Windows freezes whole processes in standby and clocks jump across it, so the time since the last beat
    /// alone proves nothing. A watcher calls <see cref="Check"/> every <c>interval</c>; a check that comes much later
    /// than asked shows the watcher itself was frozen, and starts the count over as if a beat had just been seen.
    /// It trips only when the beat has been missing for <c>limit</c> AND at least two checks in a row came on time,
    /// i.e. the watcher was demonstrably running while the beat stayed missing. Times are in milliseconds, injected.
    /// </summary>
    internal sealed class LivenessWatch
    {
        private readonly long _limitMs, _intervalMs, _lateMs;
        private long _lastBeat, _lastCheck;
        private int _onTimeChecks;

        public LivenessWatch(TimeSpan limit, TimeSpan interval, long nowMs)
        {
            _limitMs = (long)limit.TotalMilliseconds;
            _intervalMs = (long)interval.TotalMilliseconds;
            // A check this late means the watcher didn't run in between (standby, or the whole process was stalled).
            _lateMs = _intervalMs * 2 + 1000;
            _lastBeat = _lastCheck = nowMs;
        }

        /// <summary>Any thread.</summary>
        public void Beat(long nowMs) => Interlocked.Exchange(ref _lastBeat, nowMs);

        /// <summary>Called by the watcher, about every interval. True when the beat is really gone.</summary>
        public bool Check(long nowMs)
        {
            long sinceCheck = nowMs - _lastCheck;
            _lastCheck = nowMs;
            if (sinceCheck < 0 || sinceCheck > _lateMs)
            {
                _onTimeChecks = 0;
                Beat(nowMs); // count from now: whatever was missing may have been frozen too
                return false;
            }
            _onTimeChecks++;
            return _onTimeChecks >= 2 && nowMs - Interlocked.Read(ref _lastBeat) >= _limitMs;
        }

        public long SinceBeatMs(long nowMs) => nowMs - Interlocked.Read(ref _lastBeat);
    }
}
