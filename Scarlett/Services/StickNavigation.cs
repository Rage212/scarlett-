using System;
using System.Collections.Generic;

namespace Scarlett.Services
{
    /// <summary>
    /// Whether the left stick moves Scarlett's focus right now (ControllerInput turns it into up / down / left / right
    /// beside the D-pad). A page where the sticks are being tested (the stick dead zones page) holds it off while it is
    /// the page taking input. Each hold asks, on every poll, whether it still applies, so a page that is gone without
    /// releasing its hold can't leave the sticks dead; releasing a hold twice is harmless.
    /// </summary>
    internal static class StickNavigation
    {
        private static readonly List<Hold> _holds = new();
        private static readonly object _gate = new();

        /// <summary>True unless a hold that still applies says otherwise.</summary>
        public static bool Active
        {
            get
            {
                Hold[] holds;
                lock (_gate) holds = _holds.ToArray();
                foreach (var hold in holds)
                    if (hold.Applies()) return false;
                return true;
            }
        }

        /// <summary>Keep the sticks from navigating while <paramref name="applies"/> says so, until the hold is disposed.</summary>
        public static IDisposable Suspend(Func<bool> applies)
        {
            var hold = new Hold(applies);
            lock (_gate) _holds.Add(hold);
            return hold;
        }

        private sealed class Hold : IDisposable
        {
            private readonly Func<bool> _applies;
            private bool _released;

            public Hold(Func<bool> applies) => _applies = applies;

            public bool Applies()
            {
                if (_released) return false;
                try { return _applies(); }
                catch { return false; } // a hold that can't answer never leaves the sticks dead
            }

            public void Dispose()
            {
                lock (_gate)
                {
                    _released = true;
                    _holds.Remove(this);
                }
            }
        }
    }
}
