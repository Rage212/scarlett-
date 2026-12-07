using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services.Power
{
    /// <summary>One of the maker's services as read back without admin rights.</summary>
    internal readonly record struct OemServiceState(string Name, bool Installed, bool Disabled, bool Stopped);

    /// <summary>
    /// A switch to Scarlett control that didn't finish: the elevated handoff switched the maker's software off, but
    /// Scarlett never saved that it is in control (it closed or crashed while the admin prompt was up). Then nothing
    /// controls performance and nothing answers the Command Center button. Free of Windows calls so it can be tested.
    /// </summary>
    internal static class UnfinishedSwitch
    {
        /// <summary>
        /// True only for the state Scarlett's own handoff leaves behind: every service installed, disabled and stopped.
        /// A missing service, or one that is merely stopped (it may just not have started yet), doesn't count.
        /// </summary>
        public static bool OemSwitchedOff(IReadOnlyCollection<OemServiceState> services) =>
            services.Count > 0 && services.All(s => s.Installed && s.Disabled && s.Stopped);

        /// <summary>The setting says the maker's software is in control, but it is switched off.</summary>
        public static bool NothingInControl(bool scarlettControl, bool oemSwitchedOff) => !scarlettControl && oemSwitchedOff;
    }
}
