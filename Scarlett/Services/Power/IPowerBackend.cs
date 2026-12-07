using System;
using System.Threading.Tasks;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// How one family of handhelds sets its power limits, and how its maker's own software is switched off so the
    /// two don't fight. <see cref="PowerService"/> decides the limit; the backend writes it.
    /// </summary>
    internal interface IPowerBackend
    {
        string DeviceName { get; }
        /// <summary>The maker's control software, as shown to the user ("Armoury Crate", "Legion Space").</summary>
        string OemSoftware { get; }
        /// <summary>Highest limit (W) this model supports.</summary>
        int MaxWatts { get; }
        /// <summary>The maker's own modes and the limit each stands for, lowest first.</summary>
        (string Name, int Watts)[] Presets { get; }
        /// <summary>How often an unchanged limit is checked or written again.</summary>
        TimeSpan Enforce { get; }
        /// <summary>True while a change is still being applied: nothing new is started meanwhile.</summary>
        bool Busy { get; }

        /// <summary>Why limits can't be written on this device (shown to the user), or null when they can. Asked once, at start.</summary>
        string? Unavailable();

        /// <summary>
        /// Whether download mode's dark override may go below <see cref="PowerService.MinWatts"/> here (down to
        /// Sleep.DarkLimit.Lowest). Only where Scarlett writes the firmware's limits itself and lower values are known to be taken.
        /// </summary>
        bool LowerDarkLimit { get; }

        /// <summary>
        /// Make the device run at this limit. <paramref name="changed"/> is false for the periodic re-check of the same limit.
        /// <paramref name="floor"/> is the lowest limit that may be written: <see cref="PowerService.MinWatts"/>, lower only
        /// for the dark override on a backend with <see cref="LowerDarkLimit"/>.
        /// </summary>
        void Apply(int watts, PowerSource source, bool changed, int floor);

        /// <summary>Give the limits back to the firmware or the maker's software.</summary>
        void Restore();

        /// <summary>Control just moved between Scarlett and the maker's software: forget what was remembered for the old owner.</summary>
        void ControlChanged();

        /// <summary>
        /// The handoff, one admin prompt: switch the maker's software off or back on. <paramref name="scarlett"/>: the
        /// device goes to Scarlett; when both are false it goes to a third-party app. <paramref name="others"/> is the
        /// PowerShell that switches the third-party apps (<see cref="ControlSoftware"/>), run in the same prompt.
        /// <paramref name="onStep"/> gets the handoff's progress markers as they are written (ArmouryCrateServices.RunElevatedAsync).
        /// </summary>
        Task<bool> SetOemSoftwareEnabledAsync(bool enabled, bool scarlett, string others, Action<string>? onStep = null);

        /// <summary>With Scarlett in control: why the maker's software is no longer switched off, or null when it still is.</summary>
        string? TakenBackReason();

        /// <summary>
        /// The counterpart of <see cref="TakenBackReason"/>: true when the maker's software is switched off the way
        /// Scarlett's handoff leaves it, whatever the setting says. False when unsure. Needs no admin rights, never throws.
        /// </summary>
        bool OemSoftwareSwitchedOff();
    }
}
