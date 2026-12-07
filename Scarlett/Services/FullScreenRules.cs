namespace Scarlett.Services
{
    /// <summary>What <see cref="FullScreenRules.Check"/> says about Scarlett's main window right now.</summary>
    internal enum FullScreenVerdict
    {
        /// <summary>Nothing to keep: not shown full screen yet, the dev preview's demo window, closing, or mid-switch of Scarlett's own.</summary>
        NotWanted,
        /// <summary>Full screen, covering its display exactly, with no frame.</summary>
        Fits,
        /// <summary>Out of full screen while the display layout is changing: Windows is still moving windows; look again once it settles.</summary>
        WaitForDisplay,
        /// <summary>Out of full screen with another window (a game) in front: repairing could take the front from it.</summary>
        WaitForFront,
        /// <summary>Out of full screen: put it back.</summary>
        Repair,
    }

    /// <summary>A window's or a display's rectangle in physical pixels.</summary>
    internal readonly record struct ScreenBox(int X, int Y, int Width, int Height)
    {
        public override string ToString() => $"{Width} × {Height} at {X},{Y}";
    }

    /// <summary>
    /// Whether Scarlett's main window needs putting back into full screen. Windows can take a full-screen window out of
    /// full screen by itself (a display disappearing and coming back, sleep and wake, display mode changes): AppWindow
    /// then drops to the overlapped presenter and the window shows as an ordinary maximized window with a frame. A frame can
    /// also come back while AppWindow still reports the full-screen presenter at the display's exact size (the window's
    /// styles changed under it), so the frame is checked on its own.
    /// Kept free of WinUI so it can be tested; MainWindow reads the window and acts on the verdict.
    /// </summary>
    internal static class FullScreenRules
    {
        /// <summary>At most this many repairs close together (see <see cref="Sleep.RestartBudget"/>), so a system that keeps forcing the window out can't make it flicker.</summary>
        public const int RepairAttempts = 3;
        public static readonly System.TimeSpan RepairWindow = System.TimeSpan.FromSeconds(10);

        /// <param name="wanted">Scarlett shows full screen in this state (see MainWindow.FullScreenWanted).</param>
        /// <param name="fullScreen">AppWindow's presenter is the full-screen one.</param>
        /// <param name="framed">The window draws a frame: its client area is smaller than the window.</param>
        /// <param name="window">The window's bounds.</param>
        /// <param name="display">The bounds of the display the window belongs on.</param>
        /// <param name="displayChanging">The display layout is mid-change (download mode's panel switch, or the desktop on the virtual display).</param>
        /// <param name="inFront">Scarlett's window is the foreground window.</param>
        public static FullScreenVerdict Check(bool wanted, bool fullScreen, bool framed, ScreenBox window, ScreenBox display, bool displayChanging, bool inFront)
        {
            if (!wanted) return FullScreenVerdict.NotWanted;
            if (fullScreen && !framed && window == display) return FullScreenVerdict.Fits;
            if (displayChanging) return FullScreenVerdict.WaitForDisplay;
            if (!inFront) return FullScreenVerdict.WaitForFront;
            return FullScreenVerdict.Repair;
        }
    }
}
