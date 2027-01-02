using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Plugins;
using Scarlett.Services;
using Scarlett.Services.Devices;
using System.Collections.Generic;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Settings → In game: the in-game menu, whether it pauses the game, and on a living-room PC the button that opens it;
    /// then Quick access in place of Game Bar, the page that arranges the tabs (InGameSettingsRows.Tabs.cs), and while
    /// Discord is installed the keys its Quick access tiles press and whether the profile shows the running game.
    /// </summary>
    internal sealed partial class InGameSettingsRows : SettingsRowsBase
    {
        private readonly PluginHost _plugins;

        /// <param name="plugins">The session's plugins, whose Quick access tabs the Arrange tabs page lists with the menu's own.</param>
        public InGameSettingsRows(SettingsRowsContext context, PluginHost plugins) : base(context)
        {
            _plugins = plugins;
        }

        public override void Register()
        {
            AddCategory(SettingsViewModel.InGameId, rail: 200, hub: 300, () => new(L10n.Get("InGame"), "\uE7FC", InGameSummary));
            AddRows("inGame", SettingsViewModel.InGameId, 0, InGameRows);
            AddRows("inGame.quickAccess", SettingsViewModel.InGameId, 100, QuickAccessRows);
            AddRows("inGame.rest", SettingsViewModel.InGameId, 200, RestRows);
            // The system button's set-up (InGameSettingsRows.SystemButton.cs) follows its state.
            RegisterSystemButtonSetup();
            // The note that Xbox mode keeps Game Bar on the Xbox button (InGameSettingsRows.XboxMode.cs) follows Xbox mode.
            RegisterXboxModeNote();
        }

        private PadRow[] InGameRows()
        {
            var d = SettingsStore.Data;
            var rows = new List<PadRow>();
            // A living-room PC has one menu button, and Windows' own shortcut on it is off while Scarlett runs
            // (MainWindow.ApplyWindowsShortcuts).
            if (DeviceProfile.IsLivingRoom)
                rows.Add(new() { Label = L10n.Get("MenuButton"), Glyph = "", Detail = L10n.Get("MenuButtonDescription"),
                    Options = MenuButtonOptions(),
                    Selected = () => d.XboxButtonMenu ? 1 : 0,
                    Note = () => XboxModeNote(LivingRoomXboxRole.Menu),
                    Choose = i =>
                    {
                        d.XboxButtonMenu = i == 1;
                        Saved(nameof(d.XboxButtonMenu));
                        Settings.Rebuild();
                    } });
            rows.AddRange(LeaveXboxModeRows(LivingRoomXboxRole.Menu));
            rows.Add(new() { Label = L10n.Get("InGameMenu"), Glyph = "",
                Detail = DeviceProfile.IsLivingRoom ? L10n.Format("LivingRoomGameMenuShortcut", LivingRoomPanels.MenuButtonName) : L10n.Get("InGameMenuDescription"),
                IsOn = () => d.InGameMenu, Adjust = _ => { d.InGameMenu = !d.InGameMenu; Saved(nameof(d.InGameMenu)); } });
            // Not only the menu's: a game left running behind Scarlett is held by it too, with the menu on or off (HomeGameHold).
            rows.Add(new() { Label = L10n.Get("PauseWhenTheMenuOpens"), Glyph = "", Indent = true,
                Detail = L10n.Get("PauseWhenTheMenuOpensDescription"),
                IsOn = () => d.InGameMenuPause, Adjust = _ => { d.InGameMenuPause = !d.InGameMenuPause; Saved(nameof(d.InGameMenuPause)); } });

            return rows.ToArray();
        }

        /// <summary>
        /// "Open Quick access instead of Game Bar": what opens Game Bar on a button opens Quick access. The
        /// buttons follow by themselves, reading the setting when one runs; the Controller panel names the choices by it
        /// as it is built. On a device whose system button isn't free (an Xbox Ally without the driver that keeps its Xbox
        /// button from Windows), one line says that button stays Windows' until it is set up on the row below (or, once
        /// set up, until the restart that finishes it); that row follows (<see cref="SystemButtonRows"/>, Experimental
        /// channel only). On a living-room PC the button is the controller's Xbox button (LivingRoomXboxButton), so the
        /// description says so, and one line says when the menu button has it instead, or that Windows' Xbox mode is on
        /// and can still open Game Bar, with Leave Xbox mode under it (InGameSettingsRows.XboxMode.cs).
        /// </summary>
        private PadRow[] QuickAccessRows()
        {
            var d = SettingsStore.Data;
            var systemButton = ControllerMap.SystemButton;
            // A living-room PC's Xbox button only opens Quick access on the Experimental channel (MainWindow).
            bool pcXboxButton = PcXboxButton;
            List<PadRow> rows =
            [
                new() { Label = "Overlay position", Glyph = "\uE700",
                    Detail = "Quick access opens on this side, with brightness and volume at the outside edge.",
                    Options = new[] { "Left", "Right" },
                    Selected = () => (d.QuickAccessRight ?? ClawExModel.Current) ? 1 : 0,
                    Choose = i => { d.QuickAccessRight = i == 1; Saved(nameof(d.QuickAccessRight)); } },
                new() { Label = L10n.Get("QuickAccessReplacesGameBar"), Glyph = "\uE700",
                    Detail = L10n.Get(pcXboxButton ? "QuickAccessReplacesGameBarLivingRoomDescription" : "QuickAccessReplacesGameBarDescription"),
                    Note = () => systemButton is { Free: false } ? SystemButtonNote(systemButton)
                        : pcXboxButton && d.XboxButtonMenu ? L10n.Get("QuickAccessXboxButtonIsMenuButton")
                        : XboxModeNote(LivingRoomXboxRole.QuickAccess),
                    IsOn = () => d.QuickAccessReplacesGameBar,
                    Adjust = _ =>
                    {
                        d.QuickAccessReplacesGameBar = !d.QuickAccessReplacesGameBar;
                        Saved(nameof(d.QuickAccessReplacesGameBar));
                        // Leave Xbox mode comes and goes with the switch.
                        if (pcXboxButton && XboxModeOn) Settings.Rebuild();
                    } },
                // Only with its note: a system button that isn't free has a line of its own there.
                .. systemButton is { Free: false } ? [] : LeaveXboxModeRows(LivingRoomXboxRole.QuickAccess),
                .. SystemButtonRows(systemButton),
                new() { Label = L10n.Get("ArrangeTabs"), Glyph = GameMenuSurface.QuickTabsGlyph, OpensPage = true,
                    Detail = L10n.Get("ArrangeTabsDescription"),
                    Invoke = OpenTabsPage },
                new() { Label = L10n.Get("OpenOnLastTab"), Glyph = "\uE81C",
                    Detail = L10n.Get("OpenOnLastTabDescription"),
                    IsOn = () => d.QuickAccessOpensLastTab,
                    Adjust = _ => { d.QuickAccessOpensLastTab = !d.QuickAccessOpensLastTab; Saved(nameof(d.QuickAccessOpensLastTab)); } },
            ];
            // While Discord is installed: the keys its tiles press, to set in Discord once; A brings Discord up for it.
            // Like the tiles, Experimental channel only (ExperimentalFeature.DiscordTiles).
            if (ExperimentalFeatures.IsOn(ExperimentalFeature.DiscordTiles) && DiscordClient.Installed)
                rows.Add(new() { Label = L10n.Get("DiscordKeys"), Glyph = "\uE8F2",
                    Detail = L10n.Format("DiscordKeysDescription", DiscordRules.KeyName(DiscordRules.MuteKey),
                        DiscordRules.KeyName(DiscordRules.DeafenKey), DiscordRules.KeyName(DiscordRules.OverlayKey)),
                    Invoke = DiscordClient.Show });
            // The running game on the player's Discord profile (Experimental channel only, once Scarlett has its application).
            if (DiscordPresence.Available)
                rows.Add(new() { Label = L10n.Get("DiscordShowsGame"), Glyph = "\uE77B",
                    Detail = L10n.Get("DiscordShowsGameDescription"),
                    IsOn = () => d.DiscordShowsGame == true,
                    Adjust = _ => { d.DiscordShowsGame = d.DiscordShowsGame != true; Saved(nameof(d.DiscordShowsGame)); } });
            return rows.ToArray();
        }

        /// <summary>
        /// The line under the Quick access switch while the system button isn't free: it stays with Windows until it is
        /// set up below, or, once set up, until the restart that finishes the set-up.
        /// </summary>
        private static string SystemButtonNote(ISystemButton systemButton)
        {
            bool restart = systemButton.Block == SystemButtonBlock.RestartNeeded
                || (systemButton.Setup is { } setup && SetupState(setup) == SystemButtonSetupState.SetUpPendingRestart);
            // "Set up below" only where the row below offers it (Experimental channel); otherwise as before.
            string key = restart ? "QuickAccessSystemButtonUntilRestart0"
                : systemButton.Setup != null ? "QuickAccessSystemButtonSetUpBelow0" : "QuickAccessSystemButtonStaysWithWindows0";
            return L10n.Format(key, L10n.Get(systemButton.NameKey));
        }

        private static string[] MenuButtonOptions() => new[] { L10n.Get("MenuButtonViewAndMenu"), L10n.Get("MenuButtonXbox") };

        /// <summary>"Menu on"; on a living-room PC "Menu on · View + Menu".</summary>
        private static string InGameSummary()
        {
            var d = SettingsStore.Data;
            var parts = new List<string> { L10n.Get(d.InGameMenu ? "MenuOn" : "MenuOff") };
            if (DeviceProfile.IsLivingRoom) parts.Add(MenuButtonOptions()[d.XboxButtonMenu ? 1 : 0]);
            return string.Join(" · ", parts);
        }
    }
}
