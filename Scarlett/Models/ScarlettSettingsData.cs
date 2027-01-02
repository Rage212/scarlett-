using Scarlett.Services;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Scarlett.Models
{
    public sealed class ScarlettSettingsData
    {
        public bool OnboardingCompleted { get; set; }
        public bool WelcomeTourCompleted { get; set; }
        /// <summary>
        /// The version whose "Scarlett updated" screen was last finished, as "0.1.10" (UpdateFlow.Format); first-run setup
        /// sets it too. Null in settings written by 0.1.9 or older, which counts as 0.1.9.
        /// </summary>
        public string? LastSeenVersion { get; set; }
        /// <summary>The update screen's setup steps already offered on this install (FeatureSteps), so each is asked once.</summary>
        public List<string> SeenUpdateSteps { get; set; } = new();
        /// <summary>
        /// "Don't ask again" on the Discord invitation: it no longer ends every update screen (UpdateFlow.Offered). Set
        /// from that page, in first-run setup or after an update.
        /// </summary>
        public bool DiscordInviteOff { get; set; }
        public string? DeviceProfile { get; set; }
        public ulong LivingRoomDisplay { get; set; }
        /// <summary>Interface size in percent (see InterfaceScale): 100 fits a living-room PC's display, and follows Windows on a handheld.</summary>
        public int InterfaceSize { get; set; } = 100;
        /// <summary>How Settings presents its categories: "rail" (a sidebar beside the rows) or "hub" (a grid of tiles). Anything else = rail.</summary>
        public string SettingsLayout { get; set; } = "rail";
        /// <summary>
        /// Settings → Appearance → Reduce motion: no animations, and words that would scroll on a focused row wrap instead
        /// (Theming.Motion.Reduced). Off by default, whatever Windows' "Animation effects" says.
        /// </summary>
        public bool ReduceMotion { get; set; }
        public bool LiquidGlass { get; set; }
        private int _glassTransparency = Scarlett.Theming.GlassTint.Default;
        public int GlassTransparency
        {
            get => _glassTransparency;
            set => _glassTransparency = Scarlett.Theming.GlassTint.Clamp(value);
        }
        /// <summary>
        /// The accent color (Settings → Appearance → Colors), one pick for every theme: "windows" follows the accent picked
        /// in Windows; otherwise an id from Theming.Palette.AccentSwatches, or "theme" (Theming.ThemeColorChoice.Id), the
        /// accent of the theme in use where it gives one. Anything else, and Theme under a theme without an accent, counts
        /// as "windows" (Palette.ApplyChoices). Applying or leaving a theme never changes it.
        /// </summary>
        public string? AccentColor { get; set; } = Theming.Palette.WindowsAccentChoice;
        /// <summary>
        /// The highlight and background picks of each theme (Settings → Appearance → Colors), by theme id (Scarlett Default's
        /// is "scarlett.default"): each theme shows its own, and one without picks its own colours (Theming.ThemeColorPicks).
        /// </summary>
        public Dictionary<string, Theming.ColorPicks> ThemeColors { get; set; } = new();
        /// <summary>
        /// Before each theme kept its own: the highlight ("white", "accent" or a swatch id) of every theme. Read only to
        /// move it into Scarlett Default's <see cref="ThemeColors"/> on load (SettingsStore,
        /// Theming.ThemeColorPicks.MigrateHighlight), then dropped.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? HighlightColor { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool X20DeviceProfileMigrated { get; set; }
        public bool AutoSuspendOnSwitch { get; set; } = true;
        /// <summary>Scarlett takes over the power button on a ROG Ally: freeze games before sleeping, download mode.</summary>
        public bool EnhancedSleep { get; set; }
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
        /// The device couldn't come back from its last hibernate: the Hibernate tile asks before it does it again, until one
        /// has worked.
        /// </summary>
        public bool HibernateAskFirst { get; set; }
        /// <summary>
        /// Adaptive hibernate: the percent of battery standby may use per sleep before the device hibernates. One of
        /// Sleep.HibernatePlanner.Budgets; anything else counts as the nearest of them (BudgetFor).
        /// </summary>
        public double? HibernateBudget { get; set; } = 1;
        /// <summary>
        /// Enhanced sleep's Sleep when idle: minutes without input before the device sleeps by itself, on battery and
        /// plugged in; 0 is Off. One of Sleep.IdleSleepRules.Choices; null counts as the default (10 on battery, 30
        /// plugged in), anything else as the nearest choice (IdleSleepRules.MinutesFor).
        /// </summary>
        public int? IdleSleepBattery { get; set; } = 10;
        public int? IdleSleepPlugged { get; set; } = 30;
        public bool HideGamePass { get; set; }
        public bool HideStore { get; set; }
        public bool HideFriends { get; set; }
        /// <summary>Hide time played and achievements on Home and game pages.</summary>
        public bool HidePlayStats { get; set; }
        /// <summary>Hide how long games take on game pages, and don't download the times (GameTimesService).</summary>
        public bool HideTimeToBeat { get; set; }
        /// <summary>
        /// Scarlett's own pop-up over a game when an achievement unlocks: "off", "auto" (only where the store shows none:
        /// Epic games started through Legendary) or "always". Anything else counts as "auto" (AchievementPopupRule.ModeFor).
        /// </summary>
        public string? AchievementPopups { get; set; } = "auto";
        /// <summary>
        /// The Steam account (its id) the player turned Steam messages in Scarlett on for (SteamChat), which Steam's terms
        /// don't allow: null until then, after reading that (ChatConsentPanel). Another account linked later is asked for itself.
        /// </summary>
        public string? SteamChatAccount { get; set; }
        /// <summary>With Steam chat: the player's status on Steam isn't set to online while it is connected.</summary>
        public bool SteamChatKeepStatus { get; set; }
        /// <summary>
        /// The Epic account (its id) the player turned Epic messages in Scarlett on for (EpicChat), after reading that it is
        /// unofficial and that the first message adds a key to the account. Null until then.
        /// </summary>
        public string? EpicChatAccount { get; set; }

        /// <summary>Epic chat was turned off and Windows hasn't confirmed yet that the signing key is deleted; the next start tries again.</summary>
        public bool EpicChatKeyLeft { get; set; }
        /// <summary>
        /// Xbox messages in Scarlett are turned off (XboxChat). On otherwise for anyone signed in to Xbox here: they use the
        /// sign-in the player already made.
        /// </summary>
        public bool XboxChatOff { get; set; }
        /// <summary>
        /// The notice for a friend's new message: "off", or "outside-games" (while Scarlett is in front). Anything else counts
        /// as "outside-games" (MessagePopupRule.ModeFor).
        /// </summary>
        public string? MessagePopups { get; set; } = "outside-games";
        /// <summary>How the pop-up looks: "capsule", "card", "chip" or "tile" (AchievementPopupLook.StyleFor).</summary>
        public string? AchievementPopupStyle { get; set; } = "capsule";
        /// <summary>Where it shows over the game: "top-left", "top", "top-right", "bottom-left", "bottom" or "bottom-right".</summary>
        public string? AchievementPopupPosition { get; set; } = "bottom";
        /// <summary>Kept in the Credential Locker, not in the settings file. Saved with SecretStore.SetAsync, which says when Windows refuses it. Null too while Windows hasn't said (SecretStore.Unreadable).</summary>
        [JsonIgnore] public string? SteamGridDbApiKey => Scarlett.Services.SecretStore.Get("SteamGridDB") ?? LegacySteamGridDbApiKey;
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
        /// <summary>
        /// On an Ally: Armoury Crate controls the buttons whenever it has performance control, so Scarlett writes nothing
        /// to the controller chip then (PowerService.MakerHasButtons). Off by default: Scarlett's maps apply.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool ArmouryCrateHasButtons { get; set; }
        /// <summary>ROG Xbox Ally X20: M1 and M2 are set in Scarlett (Devices.AllyRemapping; Experimental channel). Off until the player turns it on.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool X20BackButtons { get; set; }
        /// <summary>The X20's controller has Scarlett's M1 and M2, also over a restart: they are to be given back once the option is off.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool X20BackButtonsWritten { get; set; }
        /// <summary>The Ally's stick lighting (AllyLighting). Null until the user changes it: Scarlett leaves the lights alone till then.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public StickLighting? StickLighting { get; set; }
        /// <summary>The Xbox button's light on the ROG Xbox Ally X20 (XboxButtonLight). Null: on, as the device comes.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? XboxButtonLight { get; set; }
        /// <summary>
        /// Settings → System → Lights → Different lights on battery: <see cref="StickLighting"/> and <see cref="XboxButtonLight"/>
        /// are then the lights for plugged in, and the two below battery's (LightsBySource).
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool SeparateBatteryLights { get; set; }
        /// <summary>The stick lighting on battery. Kept while <see cref="SeparateBatteryLights"/> is off. Null: never set.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public StickLighting? StickLightingBattery { get; set; }
        /// <summary>The Xbox button's light on battery, as <see cref="StickLightingBattery"/>.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? XboxButtonLightBattery { get; set; }
        /// <summary>
        /// Settings → System → Lights → Lights while asleep, switched off: the Ally's sticks are lit only while awake (dark
        /// asleep, at boot, shut down), also with their lights on. Off (the default): as the device or Armoury Crate has it.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool StickLightsDarkAsleep { get; set; }
        /// <summary>
        /// Scarlett last sent the Ally's stick lights lit only while awake, for rings set to off or
        /// <see cref="StickLightsDarkAsleep"/> (AllyAuraLights.SendLitStates). The chip can't be read, so this is how Scarlett knows to undo it once
        /// they are on again, and leaves the chip's own setting alone otherwise.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool StickLightsAwakeOnly { get; set; }
        /// <summary>
        /// Match the screen in games switched itself off, because the controller had trouble while the lights changed
        /// (ScreenLights.LightsGuard). Settings says so until the player switches it on again.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool StickLightsScreenTrouble { get; set; }
        /// <summary>
        /// On an Ally whose stick lights are a Windows Dynamic Lighting device: how Scarlett sets them, an id from
        /// StickLightingLamps (ModeController, ModeWindows). Null: the default, on the controller.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? StickLightingWay { get; set; }
        /// <summary>Last exact stick colour chosen (e.g. "custom:12,240,100"), kept when switching to a palette colour.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? LastCustomStickColour { get; set; }
        /// <summary>
        /// The Windows Dynamic Lighting values Scarlett turned off to set the stick lights directly, put back when it
        /// stops (DynamicLightingSwitch). Null: Scarlett has nothing of Windows' to put back.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public DynamicLightingRemembered? DynamicLightingRemembered { get; set; }
        /// <summary>A Legion's controller: where vibration was picked, and what was there before Scarlett's first write.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Scarlett.Services.Devices.LegionControllerSettings? LegionController { get; set; }
        /// <summary>
        /// Back paddles set to "Secondary function" (BackLeft / BackRight): while one is held, the other buttons perform
        /// their secondary function in the map in front (<see cref="SecondaryFunctions"/>, or a game's own in
        /// <see cref="GameSecondaryFunctions"/>). The role is one for every game and outside games. A paddle in the role
        /// keeps its own primary stored but paused. Empty: the secondary layer is off (secondaries are kept but do nothing).
        /// </summary>
        public List<GamepadInputId> SecondaryPaddles { get; set; } = new();
        /// <summary>
        /// A button's secondary function (see <see cref="SecondaryFunction"/>) in the Global map: what it does outside
        /// games and in every game without its own. Buttons without one have no entry. Values saved before secondaries
        /// were per map are these.
        /// </summary>
        public Dictionary<GamepadInputId, SecondaryFunction> SecondaryFunctions { get; set; } = new();
        /// <summary>
        /// While a Secondary-function paddle is held, the buttons with a secondary function in the map in front send
        /// nothing to the game (SecondarySilence). Experimental; on unless turned off, and settings saved before it
        /// existed read as on.
        /// </summary>
        public bool SecondaryHidesOwnPress { get; set; } = true;
        /// <summary>
        /// Games' own secondary functions, by game key, each over <see cref="SecondaryFunctions"/> per button (as
        /// <see cref="GameControllerMaps"/> is over <see cref="DefaultControllerMap"/>). An entry with the action "none"
        /// (SecondaryLayer.NothingHere) is the game's own nothing, which hides the Global map's; a button without an
        /// entry follows the Global map. A game with no entries has no map here.
        /// </summary>
        public Dictionary<string, Dictionary<GamepadInputId, SecondaryFunction>> GameSecondaryFunctions { get; set; } = new();
        /// <summary>
        /// Read-only: back button shortcuts as an unreleased build saved them (back → other button → key value). Moved
        /// into <see cref="SecondaryPaddles"/> / <see cref="SecondaryFunctions"/> on load (SecondaryLayer.Migrate) and
        /// then dropped, so it is never written again.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<GamepadInputId, Dictionary<GamepadInputId, int>>? BackButtonShortcuts { get; set; }
        /// <summary>
        /// The built-in controls go off while another controller is connected, and back on when it goes, so games that
        /// only listen to the first controller hear that one (ExternalControllerSwitch). On unless turned off; settings
        /// saved before it existed read as on.
        /// </summary>
        public bool BuiltInControlsOffForOtherController { get; set; } = true;
        /// <summary>Gyro aiming (see <see cref="GyroSettings"/>): the default, off until turned on, and games with their own.</summary>
        public GyroSettings DefaultGyro { get; set; } = new();
        public Dictionary<string, GyroSettings> GameGyro { get; set; } = new();
        /// <summary>
        /// Desktop controls (see <see cref="DesktopControlsSettings"/>): the controller as mouse and keyboard while an app
        /// that isn't a game is in front. Replaced, never changed in place: the output thread reads it.
        /// </summary>
        public DesktopControlsSettings DesktopControls { get; set; } = new();
        /// <summary>
        /// Mouse controls per game (by Game.Key): whether they are on, the layout and what was changed in it. Only used while
        /// ExperimentalFeature.MouseControls is on. Entries are replaced, never changed in place.
        /// </summary>
        public Dictionary<string, GameMouseControls> GameMouseControls { get; set; } = new();
        /// <summary>Games (by Game.Key) Mouse controls were offered for as they started: once each.</summary>
        public List<string> MouseControlsOffered { get; set; } = new();
        /// <summary>Optional: local-currency prices for Epic / GOG in the unified store. Kept and saved as the SteamGridDB key.</summary>
        [JsonIgnore] public string? IsThereAnyDealKey => Scarlett.Services.SecretStore.Get("IsThereAnyDeal") ?? LegacyIsThereAnyDealKey;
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
        /// <summary>
        /// The program store games turned out to run as (by game key; see <see cref="Game.RunsAs"/>), kept across
        /// library refreshes: a game a launcher installed outside its store's folder is recognised by what it really
        /// runs as, once Scarlett has seen it. Kept as the folder the game was installed in when it was learned, "|"
        /// apart from the program, so a game moved or reinstalled elsewhere isn't recognised by the old copy's.
        /// </summary>
        public Dictionary<string, string> GameRunsAs { get; set; } = new();
        /// <summary>The Steam account (64-bit Steam ID) a Steam game starts with, keyed by game; none: whichever is signed in.</summary>
        public Dictionary<string, string> GameSteamAccounts { get; set; } = new();
        /// <summary>The version of a Steam game that always starts (SteamVersion.Id), keyed by game; none: asked at Play.</summary>
        public Dictionary<string, string> GameSteamVersions { get; set; } = new();
        /// <summary>
        /// What a game does while the menu or Scarlett is in front of it, keyed by game (BehindScarlettRules.Write); none:
        /// as <see cref="InGameMenuPause"/> says, or kept running for a streaming app Scarlett knows.
        /// </summary>
        public Dictionary<string, string> GameBehindScarlett { get; set; } = new();
        /// <summary>Games and apps you hid (by game key): not on Home or in the Library, only under Library → Hidden.</summary>
        public List<string> HiddenGames { get; set; } = new();
        /// <summary>Titles you moved between Games and Apps (by game key): true, to Apps. Replaced, never changed in place (TitleKinds).</summary>
        public Dictionary<string, bool> TitlesMoved { get; set; } = new();
        /// <summary>Show a message and a dot on Settings when a new version is out.</summary>
        public bool UpdateNotify { get; set; } = true;
        /// <summary>Opt-in: install new versions without asking, once you're back on Home with no game running.</summary>
        public bool AutoUpdate { get; set; }
        /// <summary>
        /// The update channel: null for Stable (the default), "experimental" for Experimental, which also turns on the
        /// features in ExperimentalFeatures. Their own settings are kept either way.
        /// </summary>
        public string? UpdateChannel { get; set; }
        /// <summary>
        /// Report a problem (Settings → Updates and about): a random key made on the first send, the only thing the upload
        /// service counts this install's reports by. Nothing else of the install is in it.
        /// </summary>
        public string? ProblemReportKey { get; set; }
        /// <summary>When today's problem reports were sent (UTC), for the limit of one a minute and ten a day (ReportLimit).</summary>
        public List<System.DateTime> ProblemReportsSent { get; set; } = new();
        /// <summary>
        /// Opt-in: install games' updates without asking, on the charger and with nobody playing (GameUpdates.Automatic). Not
        /// "AutoGameUpdates": test builds had that on by default and saved it as if the player had chosen it.
        /// </summary>
        public bool AutomaticGameUpdates { get; set; }
        /// <summary>A game's own choice in place of <see cref="AutomaticGameUpdates"/>, by game key: always (true), also with that off, or never.</summary>
        public Dictionary<string, bool> GameAutoUpdate { get; set; } = new();
        /// <summary>When Epic was last asked for games' updates (Unix seconds; 0 for never): once a day at most by itself.</summary>
        public long GameUpdatesCheckedAt { get; set; }
        /// <summary>What that check found, by Epic's app name.</summary>
        public Dictionary<string, Scarlett.Services.Updates.KeptUpdate> EpicUpdatesFound { get; set; } = new();
        /// <summary>What Scarlett wrote to hand Epic games over to Epic's launcher, by app name, until Epic has them (EpicHandovers).</summary>
        public Dictionary<string, Scarlett.Services.Library.EpicHandoverRecord> EpicHandovers { get; set; } = new();
        /// <summary>Updates the player skipped, by game key: out of the list until a newer version comes.</summary>
        public Dictionary<string, Scarlett.Services.Updates.KeptUpdate> UpdatesSkipped { get; set; } = new();
        /// <summary>When Settings → Updates and about → Drivers last checked the maker's catalog and Windows Update (UTC); once a day.</summary>
        public System.DateTime? DriversCheckedAt { get; set; }
        /// <summary>Drivers already announced with a toast (DriverPackage.Key), so each is mentioned once.</summary>
        public List<string> DriversAnnounced { get; set; } = new();
        /// <summary>Drivers installed that a restart finishes: read again after it.</summary>
        public List<DriverInstallRecord> DriversAwaitingRestart { get; set; } = new();
        /// <summary>Drivers whose installer finished and left the earlier driver running (DriverPackage.Key): not downloaded again by themselves; the latest 20.</summary>
        public List<string> DriversWithoutEffect { get; set; } = new();
        /// <summary>When Settings → Updates and about → Windows updates last asked Windows Update (UTC); once a day by itself.</summary>
        public System.DateTime? WindowsUpdatesCheckedAt { get; set; }
        /// <summary>Windows updates already announced with a toast (their IDs), so each is mentioned once; the latest 50.</summary>
        public List<string> WindowsUpdatesAnnounced { get; set; } = new();
        /// <summary>Windows updates installed from Scarlett that a restart finishes: looked at again after it.</summary>
        public List<WindowsUpdateRecord> WindowsUpdatesAwaitingRestart { get; set; } = new();
        /// <summary>How often a Windows update failed, by its ID: from the second time on it is left to Windows Settings.</summary>
        public Dictionary<string, int> WindowsUpdateFailures { get; set; } = new();
        /// <summary>When Scarlett last asked about the restart Windows' updates wait for (UTC); null once none is waiting.</summary>
        public System.DateTime? WindowsRestartAskedAt { get; set; }
        /// <summary>A repair of the graphics driver that was started: taken up by the next Scarlett when this one closes meanwhile.</summary>
        public DriverRepairRecord? DriverRepair { get; set; }
        /// <summary>The catalog's SHA-256 of installers that came with another hash or signer: not downloaded ahead again.</summary>
        public List<string> DriversNotTrusted { get; set; } = new();
        /// <summary>
        /// Theme catalogue notices already given ("id@version" for an update, "blocked:id" for a block of the theme in
        /// use), so each is said once; the latest 50 (CatalogueNotices.Remember).
        /// </summary>
        public List<string> ThemeNoticesAnnounced { get; set; } = new();
        public bool Sounds { get; set; } = true;
        public int RecentCount { get; set; } = 10;
        public List<string> DisabledSources { get; set; } = new();
        /// <summary>Use the locally downloaded LaunchBox database for game descriptions and artwork.</summary>
        public bool LaunchBoxMetadataEnabled { get; set; }
        /// <summary>Power limit (W) when no game with its own limit is in front. 0 = leave to Armoury Crate.</summary>
        public int DefaultWatts { get; set; }
        /// <summary>Where Epic games are installed by Scarlett (Legendary). Null = C:\Games\Epic.</summary>
        public string? EpicInstallPath { get; set; }
        /// <summary>
        /// Copy the saves of games added by hand after they close (Settings → Library → Save backups; the Experimental channel
        /// only, SaveBackups). Off (the default): nothing is downloaded, looked at or copied.
        /// </summary>
        public bool SaveBackups { get; set; }
        /// <summary>Where those copies go. Null = "Scarlett Save Backups" in the user's own folder.</summary>
        public string? SaveBackupFolder { get; set; }
        /// <summary>How many copies of each game are kept; the oldest goes when there are more.</summary>
        public int SaveBackupCopies { get; set; } = 5;
        /// <summary>
        /// GOG games start through GOG Galaxy (Settings → Library → GOG): Galaxy starts them, syncs their cloud saves
        /// and checks their updates first. Off (the default): the game's own program starts, as it always did. Needs
        /// Galaxy installed; without it games start directly either way (GogGalaxy).
        /// </summary>
        public bool LaunchGogViaGalaxy { get; set; }
        /// <summary>
        /// Xbox games are installed and updated by Microsoft's Store tool, and Scarlett doesn't use Windows' install service
        /// itself (Settings → Library, under Xbox; XboxStoreTool). Off by default. Does nothing on Stable
        /// (ExperimentalFeature.XboxStoreTool).
        /// </summary>
        public bool XboxStoreTool { get; set; }
        /// <summary>Preload game launchers: start them quietly a while after Scarlett (PreloadLaunchers). Every installed one, less <see cref="PreloadLeftOut"/>.</summary>
        public bool PreloadLaunchers { get; set; }
        /// <summary>The launchers the player took out of preloading, by id ("steam", "ubisoft", "ea", "epic", "gog", "battlenet").</summary>
        public List<string> PreloadLeftOut { get; set; } = new();
        /// <summary>Launchers that opened a window when they were preloaded: left alone until the player opened them, by id.</summary>
        public List<string> PreloadNeedsYou { get; set; } = new();
        /// <summary>Streaming from an Xbox or Xbox Cloud Gaming: what is on, and the route each title was last streamed with.</summary>
        public Scarlett.Services.Streaming.StreamingSettings Streaming { get; set; } = new();
        /// <summary>Battery charge limit (%) set from the Command Center widget.</summary>
        public int? ChargeLimit { get; set; }
        /// <summary>
        /// The power button light on or off, as last switched in Settings → System → Lights (a Legion Go's, LegionPowerLight).
        /// Null until then: Scarlett leaves the light alone. Written again at start and after sleep where the light reads
        /// otherwise.
        /// </summary>
        public bool? PowerButtonLight { get; set; }
        /// <summary>
        /// The handheld <see cref="PowerButtonLight"/> was switched on (IHandheld.Name): the light is only written where this
        /// is this device, so a settings file copied from another one writes nothing.
        /// </summary>
        public string? PowerButtonLightSetOn { get; set; }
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
        /// The device was given back to that app as Scarlett closed: the next start offers to take it again. Any switch of
        /// control since, or the player choosing to keep the app, ends it.
        /// </summary>
        public bool ControlGivenBackOnClose { get; set; }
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
        /// <summary>
        /// The default profiles' way of control per power source (a Services.Power.PowerWays id: "manual", "dynamic",
        /// "battery"). Null is Manual, so settings from before the ways load unchanged.
        /// </summary>
        public string? DefaultPowerWayBattery { get; set; }
        public string? DefaultPowerWayPlugged { get; set; }
        /// <summary>Dynamic's frame rate target for the default profiles per power source (FPS); 0 = never chosen (the highest that makes sense).</summary>
        public int DefaultDynamicFpsBattery { get; set; }
        public int DefaultDynamicFpsPlugged { get; set; }
        /// <summary>
        /// Battery life's end time (UTC): when the battery should last until. One for the device, as it is about the battery,
        /// not a game. Null: none asked for; once it has passed, Battery life works as Dynamic.
        /// </summary>
        public System.DateTime? BatteryLifeUntilUtc { get; set; }
        /// <summary>Until Game preset: per-game limits (W) per power source, 0 = Armoury Crate. Moved into <see cref="GamePresets"/> as Scarlett starts.</summary>
        public Dictionary<string, int> GameWattsBattery { get; set; } = new();
        public Dictionary<string, int> GameWattsPlugged { get; set; } = new();
        /// <summary>
        /// The frame rate limit (FPS, 0 = off) outside games and for games without their own. Null until one is chosen in
        /// Scarlett: the graphics driver's own value is left alone until then (FrameLimit).
        /// </summary>
        public int? DefaultFrameLimit { get; set; }
        /// <summary>
        /// Scarlett's own frame limiter, on unless turned off (settings saved without it read as on): a library of
        /// Scarlett's loaded into the game in front, so the limit acts in any window mode, never into games with
        /// anti-cheat (Services.FrameLimiter.GameLimiter). A value the player saved is kept.
        /// </summary>
        public bool OwnFrameLimiter { get; set; } = Services.FrameLimiter.LimiterDecision.OnByDefault;
        /// <summary>
        /// Left by a development build of 0.2.6 in which Dynamic put its frame rate target over the driver's frame rate
        /// limit: whether the driver's limit was on before that, and its rate. Read to put the player's own limit back
        /// (FrameLimit.PutBackAfterOldCap) and cleared once the driver reads as that limit; nothing sets them any more.
        /// </summary>
        public bool? FrameLimitOnBeforeCap { get; set; }
        public int FrameLimitFpsBeforeCap { get; set; }
        /// <summary>
        /// The targets Dynamic had when the first build without that cap started: what the earlier build can have written.
        /// Recorded once, so a target changed since is not taken for the player's own limit; cleared with the two above.
        /// </summary>
        public List<int>? FrameLimitCapTargets { get; set; }
        /// <summary>
        /// Until Game preset: frame rate limits (FPS, 0 = off) of games with Game profile on, by game key. Read only to move
        /// them into <see cref="GamePresets"/> as Scarlett starts (Services.GamePresets.Migrate), then emptied, as are
        /// <see cref="GameWattsBattery"/> and <see cref="GameWattsPlugged"/>.
        /// </summary>
        public Dictionary<string, int> GameFrameLimit { get; set; } = new();
        /// <summary>Each game's own settings (Game preset), by game key: on or off, kept either way.</summary>
        public Dictionary<string, GamePreset> GamePresets { get; set; } = new();
        /// <summary>
        /// The Stop boosting saved in <see cref="GamePresets"/> is the player's own choice for the game. Not in settings from
        /// 0.2.9 to 0.2.9.2, whose presets held a copy of the normal one: sorted once as Scarlett starts
        /// (Services.GamePresets.SortCopiedStopBoosting).
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool GamePresetStopBoostingSorted { get; set; }
        /// <summary>
        /// The game whose preset is in force now, by key, and the normal settings it replaced: put back when the game
        /// leaves, also after Scarlett closed while the preset was in force. Null while none is.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? GamePresetApplied { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public PresetValues? GamePresetNormal { get; set; }
        /// <summary>
        /// A switch to <see cref="GamePresetApplied"/> (a preset, or null: the normal settings back) was started and hasn't
        /// finished: set before the first setting is written, cleared after the last. Found set as Scarlett starts (it was
        /// closed or ended during the write), the switch is written once more rather than taken as done, and
        /// <see cref="GamePresetNormal"/> is kept until then either way. Missing in older settings: false.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool GamePresetUnfinished { get; set; }
        /// <summary>
        /// FreeSync as it was on a screen before a game's preset changed it, by the screen's name, until it is put back
        /// (Services.FreeSyncKept). A change makes a new dictionary: another thread may be saving this one.
        /// </summary>
        public Dictionary<string, bool> FreeSyncBefore { get; set; } = new();
        /// <summary>Performance overlay drawn over games: off / minimal / row / compact / full.</summary>
        public string OverlayStyle { get; set; } = "off";
        /// <summary>top-left / top / top-right / bottom-left / bottom-right.</summary>
        public string OverlayPos { get; set; } = "top-right";
        /// <summary>S / M / L.</summary>
        public string OverlaySize { get; set; } = "M";
        /// <summary>
        /// Show the overlay only while a game is played, not over the desktop and other apps (OverlayGameRules). Off for a
        /// game Scarlett can't tell from an app: one outside the library, in a window. Missing in older settings: true.
        /// </summary>
        public bool OverlayOnlyInGames { get; set; } = true;
        /// <summary>What the row and compact styles show (cpu, gpu, temp, apu, draw, ram, bat, fan).</summary>
        /// <summary>Older single item list (row and compact). New lists per style are in OverlayStyleItems.</summary>
        public List<string> OverlayItems { get; set; } = new() { "fps", "cpu", "gpu", "temp", "apu", "draw", "ram", "bat" };
        /// <summary>What each overlay style shows (minimal, row, compact, full), in order. Filled on first use.</summary>
        public Dictionary<string, List<string>> OverlayStyleItems { get; set; } = new();
        /// <summary>Set once "fps" has been added to an older OverlayItems list.</summary>
        public bool OverlayFpsAdded { get; set; }
        /// <summary>
        /// Set once the items added after 0.2.8 (frame rate limit, Game preset, clock speed, power limit, video memory,
        /// frozen games) have been put in the Full style's saved list (OverlayService.Start). Missing in older settings: false.
        /// </summary>
        public bool OverlayFullItemsAdded { get; set; }
        /// <summary>The frame counter's one-time admin setup has run (it applies after the next sign-in).</summary>
        public bool FpsSetupDone { get; set; }
        /// <summary>The Command Center button opens Scarlett's full-screen menu while a game is running.</summary>
        public bool InGameMenu { get; set; } = true;
        /// <summary>
        /// How the menu over a game shows its tabs: "top" (a bar along the top) or "rail" (down the left side). Anything
        /// else = top (ScarlettMenu.LayoutFor).
        /// </summary>
        public string GameMenuLayout { get; set; } = ScarlettMenu.TopBarValue;
        /// <summary>
        /// Hold the game (frozen where it is) while the in-game menu is open, and while Scarlett is in front of a game left
        /// running (HomeGameHold). A game that can't be frozen gets Esc as the menu opens (pauses most games) and again on
        /// Resume, and keeps running behind Scarlett. A game can have a choice of its own (<see cref="GameBehindScarlett"/>).
        /// </summary>
        public bool InGameMenuPause { get; set; } = true;
        /// <summary>
        /// Open Quick access instead of Game Bar: every button slot whose action opens Game Bar (Game Bar,
        /// the Command Center widget, the free Xbox button's press at Windows) opens Quick access instead. Read where an
        /// action runs or is named (DeviceButtons.EffectiveAction); the saved maps are never rewritten, so turning it off
        /// puts everything back.
        /// </summary>
        public bool QuickAccessReplacesGameBar { get; set; }
        /// <summary>
        /// The first press of a Discord mute, deafen or overlay tile has said which key it presses and that Discord reacts
        /// only once that key is set there (GameMenuSurface.MenuPressDiscordKey); presses after that go straight through.
        /// </summary>
        public bool DiscordKeysExplained { get; set; }
        /// <summary>
        /// The running game is shown on the player's Discord profile (DiscordPresence). Null: not asked yet, which counts as
        /// off; the player is asked once (DiscordPresenceQuestion).
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? DiscordShowsGame { get; set; }
        /// <summary>
        /// Settings → In game → Rest while playing (experimental): 30 s into a game, Scarlett lets go of Home's, the game
        /// page's and Friends' pictures and gives back the memory it isn't using (ShellPage.Rest.cs). Off by default.
        /// Does nothing on Stable (ExperimentalFeature.RestWhilePlaying).
        /// </summary>
        public bool RestWhilePlaying { get; set; }
        /// <summary>
        /// Settings → Controller → Enhanced trackpad (experimental, Legion Go 2): Scarlett sends the start of a stroke that
        /// Windows leaves out (TrackpadStart). Off by default. It replaces QuickerTrackpad, which was on by default: a saved
        /// "on" doesn't say the player chose it, so it isn't carried over. Does nothing on Stable
        /// (ExperimentalFeature.EnhancedTrackpad).
        /// </summary>
        public bool EnhancedTrackpad { get; set; }
        /// <summary>
        /// Settings → Controller → Trackpad speed, while Enhanced trackpad is on: 1 to 10, each two of Windows' 20. Null: as
        /// in Windows. Windows' own setting, changed only while Scarlett runs (WindowsTouchpad).
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? TrackpadSpeed { get; set; }
        /// <summary>Settings → Controller → Pointer acceleration, while Enhanced trackpad is on: a faster finger moves the pointer further, as in Windows. Off, WindowsTouchpad changes that.</summary>
        public bool TrackpadAcceleration { get; set; } = true;
        /// <summary>
        /// Settings → Controller → Trackball: how far the pointer glides on after a flick on Scarlett's screens and in Windows,
        /// "off", "short", "medium" or "long" (TrackpadGlideRules). Unknown = off. Only while <see cref="EnhancedTrackpad"/> is
        /// on; each game has its own (<see cref="GameTrackpad.Trackball"/>).
        /// </summary>
        public string TrackpadTrackball { get; set; } = "off";
        /// <summary>What was chosen for Enhanced trackpad per game (by Game.Key). Entries are replaced, never changed in place.</summary>
        public Dictionary<string, GameTrackpad> GameTrackpads { get; set; } = new();
        /// <summary>
        /// Settings → Controller → Palm rejection (experimental, Legion Go 2): Windows' own off while desktop controls are on,
        /// and Scarlett's own counting (PalmWatch), which holds nothing back. Off until the player turns it on: it was on by
        /// itself before under another name ("TrackpadPalmRejection"), so that isn't carried over. Does nothing on Stable
        /// (ExperimentalFeature.TrackpadPalmRejection).
        /// </summary>
        public bool TrackpadPalmTrial { get; set; }
        /// <summary>
        /// The order of the menu's tabs as the player arranged it (Settings → In game → Arrange tabs), by key: a built-in
        /// tab's entry ID ("game", "system") or a plugin tab's ("pluginid/tabid"). A plugin tab's key stays while its
        /// plugin is off or removed, so it comes back in its place. Null: Scarlett's own order, plugin tabs after
        /// (QuickTabOrder.Arrange).
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<string>? QuickTabOrder { get; set; }
        /// <summary>The tabs the player hid, by key as <see cref="QuickTabOrder"/> has them (never Game or System). Null: none.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<string>? QuickTabsHidden { get; set; }
        /// <summary>Settings → In game → Open on the last tab: Quick access opens on the tab used last rather than the Game tab.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool QuickAccessOpensLastTab { get; set; }
        // Unset follows the device default. Preserve an explicit choice of either edge.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? QuickAccessRight { get; set; }
        /// <summary>
        /// What the device buttons do (the Ally's Command Center / Armoury Crate / Library, the Legion Go's Legion L and
        /// R): press, hold and secondary function per map (see <see cref="Scarlett.Services.DeviceButtons"/>).
        /// Null: everything at its default. Replaced as a whole, never changed in place.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public DeviceButtonSettings? DeviceButtons { get; set; }
        /// <summary>
        /// Until 0.2.1: what holding the Ally's buttons did everywhere, per slot ("library", "commandCenter") → a hold
        /// action id. Read only to move it into <see cref="DeviceButtons"/> on load (DeviceButtons.Migrate), then dropped.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<string, string>? HoldShortcuts { get; set; }
        /// <summary>Until 0.2.1: what a press of those buttons did everywhere ("default", "none" or a hold action id). Moved like <see cref="HoldShortcuts"/>.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<string, string>? PressShortcuts { get; set; }
        /// <summary>Living-room PC: the Xbox button is the menu button instead of View + Menu.</summary>
        public bool XboxButtonMenu { get; set; }
        /// <summary>
        /// Windows' "controller opens Game Bar" value from before Scarlett turned it off (-1: it wasn't set): for the
        /// living-room menu button. Builds before Scarlett offered the Xbox button only while it is free turned it off for
        /// the Xbox Ally's Xbox button too; such a value is put back as Scarlett starts (WindowsControllerShortcuts.XboxButtonOff).
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? WindowsXboxButtonBefore { get; set; }
        /// <summary>The same for Windows' "View + Menu as Guide button in apps".</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? WindowsViewAndMenuBefore { get; set; }
        /// <summary>The same for Windows' swipe in from the left screen edge, off while Scarlett's own opens Quick access (WindowsLeftEdgeSwipe).</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? WindowsLeftEdgeBefore { get; set; }
        /// <summary>Games frozen by Quick Resume (kept so a restarted Scarlett can still resume them).</summary>
        public List<SuspendedGame> Suspended { get; set; } = new();
        /// <summary>Games the user marked as "can't suspend" (online / anti-cheat).</summary>
        public List<string> NoSuspend { get; set; } = new();
        /// <summary>Games (by key) for which Scarlett asks Lossless Scaling to scale once the game's window is in front (see LosslessScaling).</summary>
        public List<string> LosslessScalingGames { get; set; } = new();
        /// <summary>Lossless Scaling frame generation Scarlett last applied per game (by key): 0 off, 2-4 the multiplier; absent: never chosen in Scarlett.</summary>
        public Dictionary<string, int> LosslessFrameGen { get; set; } = new();
        /// <summary>
        /// The LSFG version (3 or 4) kept for each of Lossless Scaling's profiles (by its title and path), as its settings can't
        /// say it while frame generation is off. Replaced as a whole, never changed in place (LosslessScaling.KeepLsfg).
        /// </summary>
        public Dictionary<string, LosslessLsfgChoice> LosslessLsfg { get; set; } = new();
        /// <summary>Profiles set to Manual mode ("default|battery", "&lt;game key&gt;|plugged"…), so 13 W manual stays Manual.</summary>
        public List<string> ManualPower { get; set; } = new();
        /// <summary>The last Manual watts per profile (same keys as ManualPower): choosing Manual again goes back to it.</summary>
        public Dictionary<string, int> LastManualWatts { get; set; } = new();
        /// <summary>
        /// The power level each profile was set to (same keys as ManualPower; "silent", "perf" or "turbo"), on a device with
        /// power levels of its own (a Legion Go's, an Ally's): the profile follows the level's watts when the levels change. Null
        /// until the first start on such a device has recorded the levels already chosen (PowerService.MigrateLevels).
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<string, string>? PowerLevelOf { get; set; }
        /// <summary>A Legion Go's power levels: "lenovo" (the watts of Lenovo's own modes; also when missing) or "asus" (13 / 17 / 25 W).</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? PowerLevelPreset { get; set; }
        /// <summary>The device's power levels set apart from their preset (level id → watts; a Legion Go's, an Ally's); a level missing follows the preset.</summary>
        public Dictionary<string, int> PowerLevelWatts { get; set; } = new();
        /// <summary>Stop boosting: every power limit is held level, with no slow or fast limit above it (Services.Power.PowerBoost). Not CPU boost.</summary>
        public bool StopBoosting { get; set; }
        /// <summary>
        /// The slow and fast limits (W) the player set for a power level on a power source ("silent|battery" → slow, fast); one
        /// missing has the maker's (Services.Power.BoostSettings).
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<string, List<int>>? BoostLimits { get; set; }
        /// <summary>CPU boost turned off from Scarlett: the power plans Scarlett switches to get boost off too, until it's turned on or control is handed back.</summary>
        public bool CpuBoostOff { get; set; }
        /// <summary>Each power plan's boost values ("ac,dc", by plan GUID) from before Scarlett turned boost off, put back afterwards.</summary>
        public Dictionary<string, string> CpuBoostBefore { get; set; } = new();
        /// <summary>Quick launch: more power and CPU boost while a game starts. Null until the player chose (QuickLaunchRules.OnByDefault).</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? QuickLaunch { get; set; }
        /// <summary>
        /// Each power plan's boost values ("ac,dc", by plan GUID) from before Quick launch turned boost on for a launch. Empty
        /// outside a launch: anything here at start is put back first (CpuBoost.TakeBackAfterCrash).
        /// </summary>
        public Dictionary<string, string> CpuBoostLaunch { get; set; } = new();
        /// <summary>
        /// The EPP each Windows power mode (or plan, for Balanced) had before Scarlett changed it, by "scheme GUID|battery" or
        /// "|plugged", with "|1" after it for the fast cores of a processor with two kinds; as Scarlett takes control, what
        /// it found then. A reset goes back to it where the device's default isn't known (WindowsPower).
        /// </summary>
        public Dictionary<string, int> EppBefore { get; set; } = new();
        /// <summary>
        /// The EPP the player chose: for a power mode with one of its own by "mode GUID|battery" or "|plugged"; while the
        /// power plan's counted by "battery" or "plugged", which the next plan Scarlett makes active gets too.
        /// </summary>
        public Dictionary<string, int> EppChosen { get; set; } = new();
        /// <summary>Fan mode under Scarlett control: "auto" (or missing) leaves the fans to the power limit's mode; "silent", "performance" or "turbo" holds that profile; "custom" follows <see cref="FanCurve"/>.</summary>
        public string? FanMode { get; set; }
        // Claw's seven fixed firmware points are not the Ally's eight-point curve.
        public List<int>? ClawFanCurve { get; set; }
        public string? ClawFrontButtonAction { get; set; }
        public string? ClawFrontButtonDoubleAction { get; set; }
        // Independent actions for the two physical click-only front buttons.
        // Existing MSI button string preferences remain the fallback when no new assignment is saved.
        public DeviceButtonFunction? ClawMsiPress { get; set; }
        public DeviceButtonFunction? ClawMsiDouble { get; set; }
        public DeviceButtonFunction? ClawQuickPress { get; set; }
        public DeviceButtonFunction? ClawQuickDouble { get; set; }
        /// <summary>
        /// The player's fan curve on a ROG Ally: the fans' speed in percent at each of Services.Power.FanCurve's temperatures. Null:
        /// the device's own, until one is changed.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<int>? FanCurve { get; set; }
        /// <summary>
        /// Quick access's Command Center tab: its tiles in the player's order, each with its size (Wide: the card's whole
        /// width), every one placed, also those that only show beside a game or app (CommandCenterBoard). Null: the default
        /// board. One list: the settings are the device's own. IDs a later Scarlett doesn't know are skipped as it loads.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<CommandCenterTile>? CommandCenterTiles { get; set; }
        /// <summary>How Home shows Quick Resume: "strip" (above the row), "row" (grouped at the start of the row) or "dock" (panel beside the hero).</summary>
        public string HomeQuickResume { get; set; } = "row";
        /// <summary>The Home tile theme ID (see <see cref="HomeTheme"/>).</summary>
        public string HomeTileStyle { get; set; } = "square";
        public bool HideHomeGameLogos { get; set; }
        /// <summary>A on a closed game, on Home and in the Library, starts it; off, it opens the game's page (GamePress).</summary>
        public bool StartGamesWithA { get; set; }

        /// <summary>How often Home has said that the game keeps starting and X cancels it: the first three times.</summary>
        public int KeepsStartingTold { get; set; }
        /// <summary>How long a game's last starts took from Play to its window, in seconds, the newest last: up to three, by game key (LoadingTime).</summary>
        public Dictionary<string, List<int>> LastStarts { get; set; } = new();
        /// <summary>How the Library sorts its games (a LibrarySort by name: "Recent", "Alphabetical", "MostPlayed", "DateAdded").</summary>
        public string LibrarySort { get; set; } = "Recent";
        /// <summary>Show emulated games as ordinary covers instead of their platform's cartridge or case.</summary>
        public bool HideEmulatedCartridges { get; set; }
        /// <summary>Library → Emulated opens with a tile for each system instead of one list of every game.</summary>
        public bool EmulatedBySystem { get; set; }
        /// <summary>
        /// List games someone in your Steam Family shares before they are installed (<see cref="StoreItem.FamilyShared"/>).
        /// What it is until the player chooses is this line's.
        /// </summary>
        public bool ShowSteamFamilyGames { get; set; } = false;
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

    /// <summary>A tile placed on Quick access's Command Center board (ScarlettSettingsData.CommandCenterTiles).</summary>
    public sealed class CommandCenterTile
    {
        /// <summary>The tile's ID (GameMenuEntries.Tiles: "power", "ov", "fps"…).</summary>
        public string Id { get; set; } = "";
        /// <summary>Across both of the card's columns; otherwise one.</summary>
        public bool Wide { get; set; }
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

        /// <summary>The triggers' whole travel, as the chip has it by itself.</summary>
        [JsonIgnore]
        public bool IsFull => Left >= 100 && Right >= 100;

        /// <summary>
        /// Whether these settings hold an actuation point: a default below a full press, or any game with its own.
        /// </summary>
        public static bool EverSet(TriggerRange? fallback, int gamesWithOwn) => gamesWithOwn > 0 || fallback is { IsFull: false };

        /// <summary>
        /// Whether a range may be written to the chip. One that says it supports user calibration gets every range, as
        /// always. On one that doesn't say so (<paramref name="confirmed"/> false) only a range set here is written, or a
        /// full one to undo it (<paramref name="shortened"/>: Scarlett's last write was below a full press): until then the
        /// trigger dead zones set in G-Helper or Armoury Crate stay.
        /// </summary>
        public static bool MayWrite(bool confirmed, bool everSet, bool shortened) => confirmed || everSet || shortened;

        /// <summary>"Instant", "35%", "Full press".</summary>
        public static string Describe(int point) => point <= 0 ? L10n.Get("Instant") : point >= 100 ? L10n.Get("FullPress") : $"{point}%";
    }
}
