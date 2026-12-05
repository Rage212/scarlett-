using System;

namespace Scarlett.Services
{
    /// <summary>Original AC and battery values for the power plan changed by Scarlett.</summary>
    internal readonly record struct WakeSignInPolicy(Guid Plan, uint PluggedIn, uint Battery)
    {
        internal bool IsValid => Plan != Guid.Empty && PluggedIn <= 1 && Battery <= 1;

        internal bool Apply(Func<bool, uint, bool> write) =>
            (PluggedIn == 0 || write(true, 0)) && (Battery == 0 || write(false, 0));

        internal bool Restore(Func<bool, uint?> read, Func<bool, uint, bool> write)
        {
            // Restore only values Scarlett could have changed. A value of 1 already matches
            // the original policy, including if the user or an administrator changed it back.
            bool ac = RestoreSource(true, PluggedIn);
            bool dc = RestoreSource(false, Battery);
            return ac && dc;

            bool RestoreSource(bool pluggedIn, uint original) =>
                original == 0 || (read(pluggedIn) switch
                {
                    1 => true,
                    0 => write(pluggedIn, original),
                    _ => false,
                });
        }
    }
}
