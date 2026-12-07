namespace Scarlett.Services.Sleep
{
    /// <summary>Whether download mode may switch the built-in panel off through the virtual display, or why not.</summary>
    internal enum PanelRoute { Use, NotInstalled, EarlierSwitchNotCleanedUp, LayoutUnreadable, NotBuiltInOnly, DisplaysUnreadable, NoBuiltInPanel, OtherDisplayConnected }

    /// <summary>The next step in putting the desktop back on the built-in panel.</summary>
    internal enum PanelLayoutStep { NothingToDo, Verified, ApplyBuiltInOnly, ApplyExtend, GiveUp }

    /// <summary>The next step in turning the virtual display off once the picture is back.</summary>
    internal enum PanelOffStep { NothingToDo, RemoveMarker, RunOffTask, KeepMarker }

    /// <summary>What the virtual display device is doing: off (disabled, or no device node since boot), on, or unreadable.</summary>
    internal enum VirtualDisplayState { Unknown, Off, On }

    /// <summary>
    /// The rules of the panel switch (<see cref="PanelOff"/>), free of Windows calls so they can be tested. The hard one:
    /// the virtual display is only ever turned off with the layout verified as built-in only, because Windows (dwm)
    /// vetoes disabling the display the desktop is on and the device then needs a reboot. And the layout is only ever
    /// changed while Scarlett's marker says Scarlett changed it: a layout the user set up with a real monitor is theirs.
    /// </summary>
    internal static class PanelOffRules
    {
        public const uint BuiltInOnly = 1, Duplicate = 2, Extend = 4, SecondOnly = 8;

        /// <summary>Tries at "built-in only" before falling back to "extend" (which at least shows the picture).</summary>
        public const int BuiltInAttempts = 2;

        /// <summary>
        /// At the moment of entering: only from "built-in only" with the built-in panel as the one display connected.
        /// A real monitor or dock (or a virtual display already on) means the brightness path only.
        /// </summary>
        public static PanelRoute ShouldUse(bool installed, bool markerLeft, uint layout, (int BuiltIn, int Other)? connected)
        {
            if (!installed) return PanelRoute.NotInstalled;
            if (markerLeft) return PanelRoute.EarlierSwitchNotCleanedUp;
            if (layout == 0) return PanelRoute.LayoutUnreadable;
            if (layout != BuiltInOnly) return PanelRoute.NotBuiltInOnly;
            if (connected is not { } displays) return PanelRoute.DisplaysUnreadable;
            if (displays.BuiltIn < 1) return PanelRoute.NoBuiltInPanel;
            if (displays.Other > 0) return PanelRoute.OtherDisplayConnected;
            return PanelRoute.Use;
        }

        /// <summary>
        /// Putting the picture back. Without the marker nothing is touched. "Built-in only" is asked for up to
        /// <see cref="BuiltInAttempts"/> times; then "extend" once, so at least the panel shows something (the virtual
        /// display then stays on: see <see cref="NextOffStep"/>).
        /// </summary>
        public static PanelLayoutStep NextLayoutStep(bool marker, uint layout, int builtInTries, bool triedExtend)
        {
            if (!marker) return PanelLayoutStep.NothingToDo;
            if (layout == BuiltInOnly) return PanelLayoutStep.Verified;
            if (builtInTries < BuiltInAttempts) return PanelLayoutStep.ApplyBuiltInOnly;
            if (!triedExtend && layout is not (Extend or Duplicate)) return PanelLayoutStep.ApplyExtend;
            return PanelLayoutStep.GiveUp;
        }

        /// <summary>
        /// Turning the virtual display off after the picture is back. The marker goes only once the display is confirmed
        /// off (which also covers "never came on"); the Off task runs only with the layout verified as built-in only, and
        /// only once per attempt.
        /// </summary>
        public static PanelOffStep NextOffStep(bool marker, uint layout, VirtualDisplayState display, bool offTaskRun)
        {
            if (!marker) return PanelOffStep.NothingToDo;
            if (display == VirtualDisplayState.Off) return PanelOffStep.RemoveMarker;
            if (layout != BuiltInOnly || offTaskRun) return PanelOffStep.KeepMarker;
            return PanelOffStep.RunOffTask;
        }

        /// <summary>For the log.</summary>
        public static string LayoutName(uint layout) => layout switch
        {
            BuiltInOnly => "built-in only",
            Duplicate => "duplicate",
            Extend => "extend",
            SecondOnly => "second screen only",
            0 => "unreadable",
            _ => $"layout {layout}",
        };
    }
}
