namespace Scarlett.Services
{
    /// <summary>Display and session notifications can be duplicated or arrive in either order.</summary>
    internal sealed class EnhancedSleepCycle
    {
        private enum Phase { Idle, Preparing, ScreenOff, Ready, Restoring }

        private Phase _phase;
        private bool _locked;

        internal bool Busy => _phase != Phase.Idle;
        internal bool Ready => _phase == Phase.Ready;

        internal bool Begin()
        {
            if (Busy) return false;
            _phase = Phase.Preparing;
            return true;
        }

        internal bool ScreenOff()
        {
            if (_phase is not (Phase.Idle or Phase.Preparing or Phase.Ready)) return false;
            bool capture = _phase == Phase.Idle;
            _phase = Phase.ScreenOff;
            return capture;
        }

        internal void ScreenOn()
        {
            if (_phase == Phase.ScreenOff) _phase = Phase.Ready;
        }

        internal void SetLocked(bool locked) => _locked = locked;

        internal void ExpireRequest()
        {
            if (_phase == Phase.Preparing) _phase = Phase.Ready;
        }

        internal bool TryRestore()
        {
            if (_phase != Phase.Ready || _locked) return false;
            _phase = Phase.Restoring;
            return true;
        }

        internal void Finish() => _phase = Phase.Idle;
    }
}
