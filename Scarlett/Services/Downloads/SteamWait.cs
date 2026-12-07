namespace Scarlett.Services.Downloads
{
    /// <summary>
    /// A Steam download waits for the game Steam is running (Steam has to restart to pick up the download, and that
    /// never happens under a game, frozen or not). These say which game counts and what the player sees. No WinUI here.
    /// </summary>
    internal static class SteamWait
    {
        /// <summary>
        /// The app id Steam is running, or 0. Steam clears RunningAppID itself while it runs, so a value left behind
        /// with no steam.exe running is stale: no game is being played through Steam.
        /// </summary>
        public static int GameInTheWay(int runningAppId, bool steamRunning) => steamRunning ? runningAppId : 0;

        /// <summary>"Starts when Haste closes", "… (it is suspended)", or the generic text when the game is unknown.</summary>
        public static string Status(string? gameName, bool suspended) =>
            string.IsNullOrWhiteSpace(gameName) ? "Starts when your game closes"
            : suspended ? $"Starts when {gameName.Trim()} closes (it is suspended)"
            : $"Starts when {gameName.Trim()} closes";
    }
}
