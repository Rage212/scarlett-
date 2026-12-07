using Scarlett.Services;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Scarlett.Models
{
    public sealed class ScarlettSettingsData
    {
        // Fork-specific preferences remain compatible with existing installs.
        public bool BladesLayout { get; set; }
        public string AllyRingColour { get; set; } = "#00FF80";
        public int AllyRingBrightness { get; set; } = 75;
        public bool LauncherStartupSound { get; set; }
        public bool? SuppressOverlayGameBar { get; set; }
        public List<string> PinnedOverlayPlugins { get; set; } = new();
        public bool PluginSafeMode { get; set; }
        public Dictionary<string, string> Plugins { get; set; } = new();
        public HashSet<string> EnabledPlugins { get; set; } = new();
        public string? LibrarySection { get; set; }
        public bool LibraryStorefrontsCollapsed { get; set; }
        public bool LibraryCollectionsCollapsed { get; set; }
        public bool LibraryHideEmptyStores { get; set; }
        public bool LibraryHideCounts { get; set; }
        public bool LibraryHideStoreBadges { get; set; }
        public int LibraryCardSize { get; set; }
        public bool LibrarySearchAll { get; set; }
        public List<GameSource> LibraryStoreOrder { get; set; } = new();
        public HashSet<GameSource> LibraryHiddenStores { get; set; } = new();
        public HashSet<GameSource> LibraryInstalledStores { get; set; } = new();
        public HashSet<string> LibraryFavourites { get; set; } = new();
        public Dictionary<string, HashSet<string>> LibraryCollections { get; set; } = new();
        public Dictionary<string, AdaptivePowerProfile> AdaptivePowerProfiles { get; set; } = new();
        public bool ExperimentalUpdates { get; set; } = true;
        public string Colourway { get; set; } = "original";
        public string? CustomThemeJson { get; set; }
        public int OverlayOpacity { get; set; } = 100;
        public bool OnboardingCompleted { get; set; }
        public bool WelcomeTourCompleted { get; set; }
        /// <summary>
        /// The version whose "Scarlett updated" screen was last finished, as "0.1.10" (UpdateFlow.Format); first-run setup
        /// sets it too. Null in settings written by 0.1.9 or older, which counts as 0.1.9.
        /// </summary>
        public string? LastSeenVersion { get; set; }
        /// <summary>The update screen's setup steps already offered on this install (FeatureSteps), so each is asked once.</summary>
        public List<string> SeenUpdateSteps { get; set; } = new();
        public string? DeviceProfile { get; set; }
        public ulong LivingRoomDisplay { get; set; }
        /// <summary>Interface size in percent (see InterfaceScale): 100 fits a living-room PC's display, and follows Windows on a handheld.</summary>
        public int InterfaceSize { get; set; } = 100;
        /// <summary>How Settings presents its categories: "rail" (a sidebar beside the rows) or "hub" (a grid of tiles). Anything else = rail.</summary>
        public string SettingsLayout { get; set; } = "rail";
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool X20DeviceProfileMigrated { get; set; }
        public bool AutoSuspendOnSwitch { get; set; } = true;
        /// <summary>Scarlett takes over the power button on a ROG Ally: freeze games before sleeping, download mode.</summary>
        public bool EnhancedSleep { get; set; }
        // Keep the existing enhanced sleep path for upgrades; the new power-button engine is explicitly opt-in.
        public bool UpstreamSleepEngine { get; set; }
        /// <summary>What the sleep and download mode screens play: lights-out / breathe / sundown / button / moon (see SleepAnimations).</summary>
        public string SleepAnimation { get; set; } = "lights-out";
        /// <summary>
        /// Enhanced sleep: whether working downloads keep the device up with the screen off ("on"), only while plugged in
        /// ("charger"), or never ("off"). Null or an unknown value counts as "on" (Sleep.SleepModeDecision.DownloadModeFor).
        /// </summary>
        public string? DownloadMode { get; set; } = "on";
        /// <summary>
        /// Enhanced sleep (experimental): what sleep is. "off": standby, as Windows has it. "standard": every sleep
        /// hibernates after a minute of standby. "adaptive": standby for as long as it is worth its battery, then
        /// hibernate. Null or an unknown value counts as "off" (Sleep.HibernatePlanner.ModeFor).
        /// </summary>
        public string? Hibernate { get; set; } = "off";
        /// <summary>
        /// Adaptive hibernate: the percent of battery standby may use per sleep before the device hibernates. One of
        /// Sleep.HibernatePlanner.Budgets; anything else counts as the nearest of them (BudgetFor).
        /// </summary>
        public double? HibernateBudget { get; set; } = 1;
        public bool HideGamePass { get; set; }
        public bool HideStore { get; set; }
        public bool HideFriends { get; set; }
        /// <summary>Hide time played and achievements on Home and game pages.</summary>
        public bool HidePlayStats { get; set; }
        /// <summary>Kept in the Credential Locker (SecretStore), not in the settings file.</summary>
        [JsonIgnore] public string? SteamGridDbApiKey { get => Scarlett.Services.SecretStore.Get("SteamGridDB"); set => Scarlett.Services.SecretStore.Set("SteamGridDB", value); }
        public string? LinkedSteamId { get; set; }
        public Dictionary<GamepadInputId, int> DefaultControllerMap { get; set; } = new();
        public Dictionary<string, Dictionary<GamepadInputId, int>> GameControllerMaps { get; set; } = new();
        /// <summary>Controller output for a button (written to the Ally's controller chip). Missing = the button itself.</summary>
        public Dictionary<GamepadInputId, GamepadInputId> DefaultPadRemap { get; set; } = new();
        public Dictionary<string, Dictionary<GamepadInputId, GamepadInputId>> GamePadRemaps { get; set; } = new();
        /// <summary>Trigger ranges written to the Ally's controller chip: the default, and games with their own.</summary>
        public TriggerRange DefaultTriggers { get; set; } = new();
        public Dictionary<string, TriggerRange> GameTriggers { get; set; } = new();
        /// <summary>
        /// Stick dead zones and vibration strength written to the Ally's controller chip: the default, and games with their
        /// own. Null default and no games: never changed here, so never written (see ControllerFeel.DeadZonesFor).
        /// </summary>
        public StickDeadZones? DefaultDeadZones { get; set; }
        public Dictionary<string, StickDeadZones> GameDeadZones { get; set; } = new();
        public int? DefaultVibration { get; set; }
        public Dictionary<string, int> GameVibration { get; set; } = new();
        /// <summary>The back buttons start as D-pad left / right, as Armoury Crate had them.</summary>
        public bool BackButtonsSeeded { get; set; }
        /// <summary>The Ally's stick lighting (AllyLighting). Null until the user changes it: Scarlett leaves the lights alone till then.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public StickLighting? StickLighting { get; set; }
        /// <summary>
        /// On an Ally whose stick lights are a Windows Dynamic Lighting device: how Scarlett sets them, an id from
        /// StickLightingLamps (ModeController, ModeWindows). Null: the default, on the controller.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? StickLightingWay { get; set; }
        /// <summary>
        /// The Windows Dynamic Lighting values Scarlett turned off to set the stick lights directly, put back when it
        /// stops (DynamicLightingSwitch). Null: Scarlett has nothing of Windows' to put back.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public DynamicLightingRemembered? DynamicLightingRemembered { get; set; }
        /// <summary>
        /// Back paddles set to "Secondary function" (BackLeft / BackRight): while one is held, the other buttons perform
        /// their <see cref="SecondaryFunctions"/>. One layer for every game and outside games. A paddle in the role keeps
        /// its own primary stored but paused. Empty: the secondary layer is off (secondaries are kept but do nothing).
        /// </summary>
        public List<GamepadInputId> SecondaryPaddles { get; set; } = new();
        /// <summary>A button's secondary function (see <see cref="SecondaryFunction"/>), global. Buttons without one have no entry.</summary>
        public Dictionary<GamepadInputId, SecondaryFunction> SecondaryFunctions { get; set; } = new();
        /// <summary>
        /// Read-only: back button shortcuts as an unreleased build saved them (back → other button → key value). Moved
        /// into <see cref="SecondaryPaddles"/> / <see cref="SecondaryFunctions"/> on load (SecondaryLayer.Migrate) and
        /// then dropped, so it is never written again.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<GamepadInputId, Dictionary<GamepadInputId, int>>? BackButtonShortcuts { get; set; }
        /// <summary>Gyro aiming (see <see cref="GyroSettings"/>): the default, off until turned on, and games with their own.</summary>
        public GyroSettings DefaultGyro { get; set; } = new();
        public Dictionary<string, GyroSettings> GameGyro { get; set; } = new();
        /// <summary>Optional: local-currency prices for Epic / GOG in the unified store.</summary>
        [JsonIgnore] public string? IsThereAnyDealKey { get => Scarlett.Services.SecretStore.Get("IsThereAnyDeal"); set => Scarlett.Services.SecretStore.Set("IsThereAnyDeal", value); }
        /// <summary>Keys saved in plain text by older versions; moved to the Credential Locker on load.</summary>
        [JsonPropertyName("SteamGridDbApiKey"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? LegacySteamGridDbApiKey { get; set; }
        [JsonPropertyName("IsThereAnyDealKey"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? LegacyIsThereAnyDealKey { get; set; }
        public bool Clock24h { get; set; }
        /// <summary>Name shown at the top of Home. Null = the Windows account name.</summary>
        public string? ProfileName { get; set; }
        /// <summary>Names you gave games (by game key), kept across library refreshes.</summary>
        public Dictionary<string, string> GameNames { get; set; } = new();
        /// <summary>Extra command-line arguments entered in Scarlett, keyed by game.</summary>
        public Dictionary<string, string> GameLaunchOptions { get; set; } = new();
        /// <summary>Games and apps you hid (by game key): not on Home or in the Library, only under Library → Hidden.</summary>
        public List<string> HiddenGames { get; set; } = new();
        /// <summary>Show a message and a dot on Settings when a new version is out.</summary>
        public bool UpdateNotify { get; set; } = true;
        /// <summary>Opt-in: install new versions without asking, once you're back on Home with no game running.</summary>
        public bool AutoUpdate { get; set; }
        public bool Sounds { get; set; } = true;
        public int RecentCount { get; set; } = 10;
        public List<string> DisabledSources { get; set; } = new();
        /// <summary>Power limit (W) when no game with its own limit is in front. 0 = leave to Armoury Crate.</summary>
        public int DefaultWatts { get; set; }
        /// <summary>Where Epic games are installed by Scarlett (Legendary). Null = C:\Games\Epic.</summary>
        public string? EpicInstallPath { get; set; }
        /// <summary>Battery charge limit (%) set from the Command Center widget.</summary>
        public int? ChargeLimit { get; set; }
        /// <summary>Per-game power limits (W) by game key. 0 = Armoury Crate; missing = use DefaultWatts.</summary>
        public Dictionary<string, int> GameWatts { get; set; } = new();
        /// <summary>
        /// Who controls performance: false = Armoury Crate (Scarlett only switches its modes, always in sync);
        /// true = Scarlett (custom watts; Armoury Crate's services are stopped so nothing fights it).
        /// </summary>
        public bool ScarlettPowerControl { get; set; }
        /// <summary>
        /// The device control app (a ControlSoftware id) Scarlett last handed the device to, or took it from: where
        /// handing back goes. Null = the maker's own. An app that is running counts over this.
        /// </summary>
        public string? DeviceControlApp { get; set; }
        /// <summary>
        /// Ids of the control apps (ControlSoftware) the user keeps running beside whatever is in control, G-Helper for
        /// fans or lighting say: switches leave them alone. Never the maker's own. Replaced, never changed in place.
        /// </summary>
        public List<string> DeviceControlKeep { get; set; } = new();
        /// <summary>Where G-Helper was last seen running: it is a portable program, started again from here.</summary>
        public string? GHelperPath { get; set; }
        /// <summary>The player chose to keep G-Helper's Auto controller mode: don't point it out again.</summary>
        public bool GHelperMouseModeNoticeDismissed { get; set; }
        /// <summary>Default limits (W) per power source. 0 = Armoury Crate.</summary>
        public int DefaultWattsBattery { get; set; }
        public int DefaultWattsPlugged { get; set; }
        /// <summary>Per-game limits (W) per power source. 0 = Armoury Crate; missing = use the default.</summary>
        public Dictionary<string, int> GameWattsBattery { get; set; } = new();
        public Dictionary<string, int> GameWattsPlugged { get; set; } = new();
        /// <summary>Performance overlay drawn over games: off / minimal / row / compact / full.</summary>
        public string OverlayStyle { get; set; } = "off";
        /// <summary>top-left / top / top-right / bottom-left / bottom-right.</summary>
        public string OverlayPos { get; set; } = "top-right";
        /// <summary>S / M / L.</summary>
        public string OverlaySize { get; set; } = "M";
        /// <summary>What the row and compact styles show (cpu, gpu, temp, apu, draw, ram, bat, fan).</summary>
        /// <summary>Older single item list (row and compact). New lists per style are in OverlayStyleItems.</summary>
        public List<string> OverlayItems { get; set; } = new() { "fps", "cpu", "gpu", "temp", "apu", "draw", "ram", "bat" };
        /// <summary>What each overlay style shows (minimal, row, compact, full), in order. Filled on first use.</summary>
        public Dictionary<string, List<string>> OverlayStyleItems { get; set; } = new();
        /// <summary>Set once "fps" has been added to an older OverlayItems list.</summary>
        public bool OverlayFpsAdded { get; set; }
        /// <summary>The frame counter's one-time admin setup has run (it applies after the next sign-in).</summary>
        public bool FpsSetupDone { get; set; }
        /// <summary>The Command Center button opens Scarlett's full-screen menu while a game is running.</summary>
        public bool InGameMenu { get; set; } = true;
        /// <summary>Press Esc when the menu opens (pauses most games) and again on Resume.</summary>
        public bool InGameMenuPause { get; set; } = true;
        /// <summary>
        /// What holding the Ally's buttons does, per slot ("library", "commandCenter") → a hold action id (see
        /// <see cref="Scarlett.Services.HoldShortcuts"/>). Only slots changed from their default are kept; null: all default.
        /// Replaced, never changed in place: the button listener reads it on its own thread.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<string, string>? HoldShortcuts { get; set; }
        /// <summary>
        /// What a single press of those buttons does, per slot (as <see cref="HoldShortcuts"/>) → a hold action id or
        /// "none" (see <see cref="Scarlett.Services.PressShortcuts"/>). Only slots changed from their default are kept; null:
        /// all default. Replaced, never changed in place: the button listener reads it on its own thread.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<string, string>? PressShortcuts { get; set; }
        /// <summary>Living-room PC: the Xbox button is the menu button instead of View + Menu.</summary>
        public bool XboxButtonMenu { get; set; }
        /// <summary>Windows' "controller opens Game Bar" value from before Scarlett turned it off (-1: it wasn't set).</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? WindowsXboxButtonBefore { get; set; }
        /// <summary>The same for Windows' "View + Menu as Guide button in apps".</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? WindowsViewAndMenuBefore { get; set; }
        /// <summary>Games frozen by Quick Resume (kept so a restarted Scarlett can still resume them).</summary>
        public List<SuspendedGame> Suspended { get; set; } = new();
        /// <summary>Games the user marked as "can't suspend" (online / anti-cheat).</summary>
        public List<string> NoSuspend { get; set; } = new();
        /// <summary>Games (by key) for which Scarlett asks Lossless Scaling to scale once the game's window is in front (see LosslessScaling).</summary>
        public List<string> LosslessScalingGames { get; set; } = new();
        /// <summary>Lossless Scaling frame generation Scarlett last applied per game (by key): 0 off, 2-4 the multiplier; absent: never chosen in Scarlett.</summary>
        public Dictionary<string, int> LosslessFrameGen { get; set; } = new();
        /// <summary>Profiles set to Manual mode ("default|battery", "&lt;game key&gt;|plugged"…), so 13 W manual stays Manual.</summary>
        public List<string> ManualPower { get; set; } = new();
        /// <summary>The last Manual watts per profile (same keys as ManualPower): choosing Manual again goes back to it.</summary>
        public Dictionary<string, int> LastManualWatts { get; set; } = new();
        /// <summary>CPU boost turned off from Scarlett: the power plans Scarlett switches to get boost off too, until it's turned on or control is handed back.</summary>
        public bool CpuBoostOff { get; set; }
        /// <summary>Each power plan's boost values ("ac,dc", by plan GUID) from before Scarlett turned boost off, put back afterwards.</summary>
        public Dictionary<string, string> CpuBoostBefore { get; set; } = new();
        /// <summary>Fan mode under Scarlett control: "auto" (or missing) leaves the fans to the power limit's mode; "silent", "performance" or "turbo" holds that profile.</summary>
        public string? FanMode { get; set; }
        /// <summary>How Home shows Quick Resume: "strip" (above the row), "row" (grouped at the start of the row) or "dock" (panel beside the hero).</summary>
        public string HomeQuickResume { get; set; } = "row";
        /// <summary>The Home tile theme ID (see <see cref="HomeTheme"/>).</summary>
        public string HomeTileStyle { get; set; } = "square";
        public bool HideHomeGameLogos { get; set; }
        /// <summary>Show emulated games as ordinary covers instead of their platform's cartridge or case.</summary>
        public bool HideEmulatedCartridges { get; set; }
        /// <summary>Emulators you added yourself (Add emulated games → Add another emulator).</summary>
        public List<CustomEmulator>? CustomEmulators { get; set; }
        public bool MinimalHomeUi { get; set; }
        public bool XboxArtworkUpdateSeen { get; set; }
        /// <summary>Record the last seconds of play so Quick Resume cards can show a short clip.</summary>
        public bool QuickResumeClips { get; set; } = true;
        /// <summary>Where clips play: both / home / menu / off (off also stops recording).</summary>
        public string QuickResumeClipsWhere { get; set; } = "both";
        [System.Text.Json.Serialization.JsonIgnore] public bool ClipsRecord => QuickResumeClipsWhere != "off";
        [System.Text.Json.Serialization.JsonIgnore] public bool ClipsOnHome => QuickResumeClipsWhere is "both" or "home";
        [System.Text.Json.Serialization.JsonIgnore] public bool ClipsInMenu => QuickResumeClipsWhere is "both" or "menu";
        /// <summary>The clip ends this many seconds before you left the game.</summary>
        public int QuickResumeClipOffset { get; set; } = 10;
        /// <summary>Home's hero shows a suspended game's frozen frame (blurred) instead of its art.</summary>
        public bool QuickResumeFrameHero { get; set; }
    }

    /// <summary>
    /// Each trigger's actuation point: how far you pull (in percent of its travel) before it counts as fully pressed.
    /// 0 = instant (the lightest touch is a full press), 100 = the whole pull (the trigger's normal behaviour).
    /// </summary>
    public sealed class TriggerRange
    {
        public int Left { get; set; } = 100;
        public int Right { get; set; } = 100;

        public TriggerRange Copy() => new() { Left = Left, Right = Right };
        public TriggerRange Clamped() => new() { Left = System.Math.Clamp(Left, 0, 100), Right = System.Math.Clamp(Right, 0, 100) };
        public override bool Equals(object? o) => o is TriggerRange t && t.Left == Left && t.Right == Right;
        public override int GetHashCode() => System.HashCode.Combine(Left, Right);

        /// <summary>
        /// Where the chip actually actuates. Instant is 5%: a trigger at rest reads a little above zero, so anything lower
        /// would count as pressed all the time.
        /// </summary>
        public const int InstantPoint = 5;
        public static int Effective(int point) => System.Math.Max(InstantPoint, point);

        /// <summary>"Instant", "35%", "Full press".</summary>
        public static string Describe(int point) => point <= 0 ? L10n.Get("Instant") : point >= 100 ? L10n.Get("FullPress") : $"{point}%";
    }
}
