using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Downloads;
using Scarlett.Services.Library;
using Scarlett.Services.Power;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Windows.ApplicationModel;

namespace Scarlett.Pages
{
    // Settings: each group of rows, built once here and composed into categories by ShellPage.Settings.cs
    // (RailCategories, HubCategories). Every builder is called again by SettingsView.Rebuild, so rows that depend on the
    // device profile or power control follow it. Next to each group, the summary line its category shows.
    public sealed partial class ShellPage
    {
        private void SaveAndApply()
        {
            SettingsStore.Save();
            ApplySettings();
        }

        // ── Home ────────────────────────────────────────────────────────

        private PadRow[] HomeRows()
        {
            var d = SettingsStore.Data;
            return
            [
                PadRow.Section(L10n.Get("Look")),
                new() { Label = L10n.Get("Theme"), Glyph = "",
                    PreviewDetail = L10n.Get("ThemeDescription"),
                    Options = HomeTheme.All.Select(theme => theme.Title).ToArray(),
                    Selected = () => Array.IndexOf(HomeTheme.All, HomeTheme.FromId(d.HomeTileStyle)),
                    Choose = i => { d.HomeTileStyle = HomeTheme.All[i].Id; SaveAndApply(); Rebuild(); },
                    Preview = () => HomePreview(d.HomeQuickResume, HomeTheme.FromId(d.HomeTileStyle)),
                    PreviewOption = i => HomePreview(d.HomeQuickResume, HomeTheme.All[i]) },
                new() { Label = L10n.Get("GameLogos"), Glyph = "",
                    Detail = L10n.Get("GameLogosDescription"),
                    IsOn = () => !d.HideHomeGameLogos,
                    Adjust = _ => { d.HideHomeGameLogos = !d.HideHomeGameLogos; SaveAndApply(); _heroKey = null; BuildRecentRow(); } },
                new() { Label = L10n.Get("MinimalUi"), Glyph = "",
                    Detail = L10n.Get("MinimalUiDescription"),
                    IsOn = () => d.MinimalHomeUi,
                    Adjust = _ => { d.MinimalHomeUi = !d.MinimalHomeUi; SaveAndApply(); UpdateJumpLabel(); UpdateHero(); } },
                new() { Label = L10n.Get("TimePlayedAndAchievements"), Glyph = "",
                    PreviewDetail = L10n.Get("TimePlayedAndAchievementsDescription"),
                    IsOn = () => !d.HidePlayStats,
                    Adjust = _ => { d.HidePlayStats = !d.HidePlayStats; SaveAndApply(); _heroKey = null; UpdateHeroMeta(); BuildLibrary(); ActiveSettings?.Rebuild(); } },
                .. AchievementPopupRows(),
                new() { Label = L10n.Get("Clock"), Glyph = "", Detail = L10n.Get("ChooseTheTimeFormatInTheLauncherHeader"),
                    Options = new[] { L10n.Get("Text12Hour"), L10n.Get("Text24Hour") },
                    Selected = () => d.Clock24h ? 1 : 0,
                    Choose = i => { d.Clock24h = i == 1; SaveAndApply(); } },
                PadRow.Section(L10n.Get("Tabs")),
                new() { Label = L10n.Get("GamePassPage"), Glyph = "",
                    IsOn = () => !d.HideGamePass, Adjust = _ => { d.HideGamePass = !d.HideGamePass; SaveAndApply(); ApplyVisibleTabs(); } },
                new() { Label = L10n.Get("StorePage"), Glyph = "",
                    IsOn = () => !d.HideStore, Adjust = _ => { d.HideStore = !d.HideStore; SaveAndApply(); ApplyVisibleTabs(); } },
                new() { Label = L10n.Get("FriendsPage"), Glyph = "",
                    IsOn = () => !d.HideFriends, Adjust = _ => { d.HideFriends = !d.HideFriends; SaveAndApply(); ApplyVisibleTabs(); } },
                PadRow.Section(L10n.Get("JumpBackIn")),
                new() { Label = L10n.Get("GamesShown"), Glyph = "", Detail = L10n.Get("GamesShownDescription"), Stepper = true,
                    Value = () => d.RecentCount.ToString(),
                    Adjust = dir => { d.RecentCount = Math.Clamp(d.RecentCount + dir, 3, 30); SaveAndApply(); Rebuild(); } },
            ];
        }

        /// <summary>
        /// Achievement pop-ups, under Time played and achievements, and only while those are shown: with them hidden
        /// there are no pop-ups either. The default leaves them to the store where it shows its own (Steam's overlay, the
        /// Epic launcher's), so only Epic games started through Legendary get Scarlett's.
        /// </summary>
        private PadRow[] AchievementPopupRows()
        {
            var d = SettingsStore.Data;
            if (d.HidePlayStats) return [];
            var modes = AchievementPopupRule.Modes;
            return
            [
                new() { Label = L10n.Get("AchievementPopups"), Glyph = "\uEA8F", Indent = true,
                    Detail = L10n.Get("AchievementPopupsDescription"),
                    Options = new[] { L10n.Get("Off"), L10n.Get("AchievementPopupsAuto"), L10n.Get("AchievementPopupsAlways") },
                    Selected = () => Array.IndexOf(modes, AchievementPopupRule.ModeFor(d.AchievementPopups)),
                    Choose = i => { d.AchievementPopups = modes[i]; SettingsStore.Save(); Rebuild(); } },
                // Style and position only while there are pop-ups to show.
                .. (AchievementPopupRule.ModeFor(d.AchievementPopups) == AchievementPopupRule.Off ? [] : AchievementPopupLookRows()),
            ];
        }

        private PadRow[] AchievementPopupLookRows()
        {
            var d = SettingsStore.Data;
            var styles = AchievementPopupLook.Styles;
            var positions = AchievementPopupLook.Positions;
            return
            [
                new() { Label = L10n.Get("AchievementPopupStyle"), Glyph = "\uE771", Indent = true,
                    Options = new[] { L10n.Get("AchievementPopupCapsule"), L10n.Get("AchievementPopupCard"), L10n.Get("AchievementPopupChip"), L10n.Get("AchievementPopupTile") },
                    Selected = () => Array.IndexOf(styles, AchievementPopupLook.StyleFor(d.AchievementPopupStyle)),
                    Choose = i => { d.AchievementPopupStyle = styles[i]; SettingsStore.Save(); } },
                new() { Label = L10n.Get("AchievementPopupPosition"), Glyph = "\uE8A0", Indent = true,
                    Options = new[] { L10n.Get("TopLeft"), L10n.Get("Top"), L10n.Get("TopRight"), L10n.Get("BottomLeft"), L10n.Get("Bottom"), L10n.Get("BottomRight") },
                    Selected = () => Array.IndexOf(positions, AchievementPopupLook.PositionFor(d.AchievementPopupPosition)),
                    Choose = i => { d.AchievementPopupPosition = positions[i]; SettingsStore.Save(); } },
            ];
        }

        /// <summary>"Square · 10 games".</summary>
        private static string HomeSummary()
        {
            var d = SettingsStore.Data;
            return $"{HomeTheme.FromId(d.HomeTileStyle).Title} · {L10n.Format("GameCount", d.RecentCount)}";
        }

        // ── Performance ─────────────────────────────────────────────────

        /// <summary>On a living-room PC the Performance control row only stays while Scarlett still holds an Ally's power, so it can be handed back.</summary>
        private static bool ShowDeviceControl() => PowerService.Backend != null && (!DeviceProfile.IsLivingRoom || PowerService.ScarlettControl);

        /// <summary>Performance control, the AMD Radeon rows, Lossless Scaling, and the power defaults where Scarlett can set power.</summary>
        private PadRow[] PerformanceRows()
        {
            var rows = new List<PadRow>();
            if (ShowDeviceControl())
            {
                rows.Add(PerformanceControlRow());
                rows.AddRange(KeepAppRows());
            }
            rows.AddRange(GraphicsSettingsRows());
            rows.AddRange(LosslessScalingSettingsRows());
            if (PowerService.Supported)
            {
                rows.Add(PadRow.Section(L10n.Get("Power")));
                // The same rows as the View-button System panel: watts under Scarlett's control, modes under Armoury Crate.
                rows.Add(DefaultPowerRow(PowerSource.Battery, stepper: true));
                rows.Add(DefaultPowerRow(PowerSource.Plugged, stepper: true));
                rows.Add(CpuBoostRow());
                if (AllyPower.FanProfilesAvailable) rows.Add(FanModeRow());
                rows.Add(ChargeLimitRow());
            }
            return rows.ToArray();
        }

        /// <summary>
        /// Who controls performance and the built-in controls: Scarlett, or one of the control apps found on the device
        /// (the maker's first). Always a list to pick from, never a two-way switch stepped with ←/→: every switch is an
        /// admin prompt, so getting to the app you want never goes through another one. While an app outside the list
        /// has the device (Handheld Companion), its name shows as the value and no option is ticked. Other control apps
        /// that run beside the one in control are named in a quiet line, with what they both act on.
        /// </summary>
        private PadRow PerformanceControlRow()
        {
            var choices = PowerService.ControlChoices;
            _controlChoicesShown = ControlChoicesKey();
            var options = new List<string> { "Scarlett" };
            options.AddRange(choices.Select(app => app.Name));
            int Current()
            {
                if (PowerService.ScarlettControl) return 0;
                string owner = PowerService.ControlOwner.Id;
                for (int i = 0; i < choices.Count; i++)
                    if (choices[i].Id == owner) return i + 1;
                return -1;
            }
            // The app in control, chosen again: the switch to it runs again and turns off the switchable apps running
            // beside it that aren't kept (one approval). Nothing to turn off: nothing happens, as for any other picker.
            List<string> ToTurnOff(int i)
            {
                if (i == 0 || i != Current()) return new List<string>();
                var status = PowerService.ControlStatus;
                return NotKept(status).Where(app => app.Scripted && app.Id != choices[i - 1].Id).Select(app => app.Name).ToList();
            }
            UIElement OptionPreview(int i)
            {
                string text = i == 0 ? L10n.Get("DeviceControlScarlettDescription")
                    : L10n.Format("DeviceControlAppDescription", choices[i - 1].Name);
                var preview = new StackPanel { Spacing = 10 };
                preview.Children.Add(new TextBlock { Text = text, FontSize = TypeRamp.Subtitle, TextWrapping = TextWrapping.WrapWholeWords });
                if (i == Current())
                {
                    preview.Children.Add(new TextBlock { Text = L10n.Get("DeviceControlInControlNow"), FontSize = TypeRamp.Body, Opacity = 0.7 });
                    if (AlsoRunningNote(PowerService.ControlStatus) is { } also)
                        preview.Children.Add(new TextBlock { Text = also, FontSize = TypeRamp.Body, Opacity = 0.7, TextWrapping = TextWrapping.WrapWholeWords });
                    if (ToTurnOff(i) is { Count: > 0 } off)
                        preview.Children.Add(new TextBlock { Text = L10n.Format("ChooseAgainToTurnOff0", JoinNames(off)), FontSize = TypeRamp.Body, TextWrapping = TextWrapping.WrapWholeWords });
                }
                return preview;
            }
            return new()
            {
                Label = L10n.Get("PerformanceControl"), Glyph = "\uE945",
                Detail = DeviceProfile.IsLivingRoom ? PowerService.Oem(L10n.Get("PerformanceControlLivingRoom"))
                    : PowerService.UnavailableReason ?? PowerService.Oem(L10n.Get("PerformanceControlDescription")),
                // Still switchable back to Armoury Crate on a device where Scarlett can't control power.
                Enabled = PowerService.Supported || PowerService.ScarlettControl,
                ChoiceList = true,
                Options = options,
                Selected = Current,
                Value = () => PowerService.ScarlettControl ? "Scarlett" : PowerService.OemSoftware,
                Note = () => AlsoRunningNote(PowerService.ControlStatus),
                // SwitchControl rebuilds Settings once the change is through.
                Choose = i => SwitchControl(i == 0 ? null : choices[i - 1].Id),
                ChooseAgain = i => ToTurnOff(i).Count > 0,
                PreviewOption = OptionPreview,
            };
        }

        /// <summary>
        /// Under Performance control, one switch per app that can run beside the one in control on purpose (G-Helper for
        /// its fans or lighting): kept, it is left alone by every switch and Scarlett stops asking about it.
        /// </summary>
        private static IEnumerable<PadRow> KeepAppRows()
        {
            foreach (var app in PowerService.KeepChoices)
            {
                string id = app.Id;
                yield return new PadRow
                {
                    Label = L10n.Format("KeepAppRunning0", app.Name), Glyph = "\uE718", Indent = true,
                    Detail = L10n.Format(app.Scripted ? "KeepAppRunningDescription0" : "KeepAppRunningUnscriptedDescription0", app.Name),
                    IsOn = () => PowerService.IsKept(id),
                    // SetKept raises ControlStatusChanged, which refreshes Settings (OnControlStatusChanged).
                    Adjust = _ => PowerService.SetKept(id, !PowerService.IsKept(id)),
                };
            }
        }

        private static readonly int[] ChargeLimits = { 60, 80, 100 };

        /// <summary>Charge limit, through the same command the in-game menu and the Command Center widget use.</summary>
        private static PadRow ChargeLimitRow()
        {
            static int Current() => SettingsStore.Data.ChargeLimit is int limit and > 0 ? limit : 100;
            return new()
            {
                Label = L10n.Get("ChargeLimit"), Glyph = "",
                Detail = L10n.Get("60Percent80Percent100PercentLowerIsKinder"),
                Options = ChargeLimits.Select(limit => $"{limit}%").ToArray(),
                Selected = () => Math.Max(0, Array.IndexOf(ChargeLimits, Current())),
                // The limit is only saved once the device took it, so the row keeps showing the truth if it didn't.
                Choose = i => CommandCenterBridge.Run(new JsonObject { ["t"] = "charge", ["v"] = ChargeLimits[i] }),
                // The device can't be asked for its limit, and one set elsewhere (Armoury Crate, before Scarlett had the
                // device) stays in force: until Scarlett sets one the row shows 100% and could be at 80%. So the option
                // shown as current is sent again too; otherwise choosing 100% there would change nothing.
                ChooseAgain = _ => true,
            };
        }

        /// <summary>
        /// "Scarlett · RSR off": who controls performance (where that can change), "G-Helper +1" while other control apps
        /// run beside it, and RSR (where the driver has it).
        /// </summary>
        private static string PerformanceSummary()
        {
            var parts = new List<string>();
            if (ShowDeviceControl())
            {
                int others = PowerService.ControlStatus.AlsoRunning.Count;
                parts.Add((PowerService.ScarlettControl ? "Scarlett" : PowerService.OemSoftware) + (others > 0 ? $" +{others}" : ""));
            }
            var rsr = AmdGraphics.Read().Rsr;
            if (rsr.Supported) parts.Add(L10n.Get(rsr.On ? "RsrOn" : "RsrOff"));
            return string.Join(" · ", parts);
        }

        // ── In game ─────────────────────────────────────────────────────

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
                    Choose = i =>
                    {
                        d.XboxButtonMenu = i == 1;
                        SaveAndApply();
                        ActiveSettings?.Rebuild();
                    } });
            rows.Add(new() { Label = L10n.Get("InGameMenu"), Glyph = "",
                Detail = DeviceProfile.IsLivingRoom ? L10n.Format("LivingRoomGameMenuShortcut", MenuButtonName) : L10n.Get("InGameMenuDescription"),
                IsOn = () => d.InGameMenu, Adjust = _ => { d.InGameMenu = !d.InGameMenu; SaveAndApply(); } });
            rows.Add(new() { Label = L10n.Get("PauseWhenTheMenuOpens"), Glyph = "", Indent = true,
                Detail = L10n.Get("PauseWhenTheMenuOpensDescription"),
                Note = () => d.InGameMenu ? null : L10n.Format("UsedWhen0IsOn", L10n.Get("InGameMenu")),
                IsOn = () => d.InGameMenuPause, Adjust = _ => { d.InGameMenuPause = !d.InGameMenuPause; SaveAndApply(); } });

            return rows.ToArray();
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

        // ── Overlay ─────────────────────────────────────────────────────

        /// <summary>"Off", or "Row · Top right".</summary>
        private static string OverlaySummary()
        {
            var d = SettingsStore.Data;
            string style = OverlayService.Styles.Label(d.OverlayStyle);
            return d.OverlayStyle == "off" ? style : $"{style} · {OverlayService.Positions.Label(d.OverlayPos)}";
        }

        // ── Quick Resume ────────────────────────────────────────────────

        private static string[] QuickResumePositionLabels() => new[] { L10n.Get("Row"), L10n.Get("Strip"), L10n.Get("Panel") };
        private static string[] ClipPlaceLabels() => new[] { L10n.Get("HomeAndMenu"), L10n.Get("HomeOnly"), L10n.Get("InGameMenuOnly"), L10n.Get("Off") };

        /// <summary>Suspend when switching games, where Quick Resume sits on Home, and gameplay clips (Sleep is separate: <see cref="SleepSettingsRows"/>).</summary>
        private PadRow[] QuickResumeRows()
        {
            var d = SettingsStore.Data;
            return
            [
                new() { Label = L10n.Get("SuspendWhenSwitchingGames"), Glyph = "",
                    Detail = L10n.Get("SuspendWhenSwitchingGamesDescription"),
                    IsOn = () => d.AutoSuspendOnSwitch, Adjust = _ => { d.AutoSuspendOnSwitch = !d.AutoSuspendOnSwitch; SaveAndApply(); } },
                .. ControllerReconnectRows(),
                PadRow.Section(L10n.Get("OnHome")),
                new() { Label = L10n.Get("Position"), Glyph = "",
                    PreviewDetail = L10n.Get("PositionDescription"),
                    Options = QuickResumePositionLabels(),
                    Selected = () => Math.Max(0, Array.IndexOf(QuickResumePositions, d.HomeQuickResume)),
                    Choose = i => { d.HomeQuickResume = QuickResumePositions[i]; SaveAndApply(); QrStrip.Tag = null; _qrMembers = null; RefreshQuickResumeUi(); Rebuild(); },
                    Preview = () => HomePreview(d.HomeQuickResume, HomeTheme.FromId(d.HomeTileStyle)),
                    PreviewOption = i => HomePreview(QuickResumePositions[i], HomeTheme.FromId(d.HomeTileStyle)) },
                new() { Label = L10n.Get("Background"), Glyph = "",
                    Detail = L10n.Get("BackgroundDescription"),
                    Options = new[] { L10n.Get("FrozenFrame"), L10n.Get("GameArt") },
                    Selected = () => d.QuickResumeFrameHero ? 0 : 1,
                    Choose = i => { d.QuickResumeFrameHero = i == 0; SaveAndApply(); _heroKey = null; UpdateHero(); } },
                PadRow.Section(L10n.Get("Clips")),
                new() { Label = L10n.Get("GameplayClips"), Glyph = "",
                    Detail = L10n.Get("GameplayClipsDescription"),
                    Options = ClipPlaceLabels(),
                    Selected = () => Math.Max(0, Array.IndexOf(ClipPlaces, d.QuickResumeClipsWhere)),
                    Choose = i => { d.QuickResumeClipsWhere = ClipPlaces[i]; SaveAndApply(); QrStrip.Tag = null; _qrMembers = null; RefreshQuickResumeUi(); } },
                new() { Label = L10n.Get("ClipStarts"), Glyph = "", Stepper = true, Indent = true,
                    Detail = L10n.Get("ClipStartsDescription"),
                    Note = () => d.ClipsRecord ? null : L10n.Format("UsedWhen0IsOn", L10n.Get("GameplayClips")),
                    Value = () => d.ClipsRecord ? L10n.Format("Text0SBefore", d.QuickResumeClipOffset) : "—",
                    Adjust = dir =>
                    {
                        var order = new[] { 0, 5, 10, 15, 20, 30 };
                        int i = Math.Max(0, Array.IndexOf(order, d.QuickResumeClipOffset));
                        d.QuickResumeClipOffset = order[Math.Clamp(i + dir, 0, order.Length - 1)];
                        SaveAndApply();
                    } },
            ];
        }

        private bool _settingUpGamepadRestart;

        /// <summary>
        /// On an Ally: how Scarlett switches the controller around sleep (and reconnects it for a resumed Steam game).
        /// Switching the whole controller needs nothing; switching only the gamepad needs one admin approval (<see cref="GamepadRestart"/>).
        /// </summary>
        private PadRow[] ControllerReconnectRows()
        {
            if (!GamepadRestart.Available) return [];
            return
            [
                new() { Label = L10n.Get("ControllerReconnect"), Glyph = "\uE7FC",
                    Detail = L10n.Get("ControllerReconnectDescription"),
                    Options = new[] { L10n.Get("WholeController"), L10n.Get("GamepadOnly") },
                    Selected = () => GamepadRestart.Installed ? 1 : 0,
                    Choose = i => { if ((i == 1) != GamepadRestart.Installed) _ = ChangeGamepadRestartAsync(i == 1); } },
            ];
        }

        private async Task ChangeGamepadRestartAsync(bool install)
        {
            if (_settingUpGamepadRestart) return;
            _settingUpGamepadRestart = true;
            try
            {
                if (install)
                {
                    switch (await GamepadRestart.SetUpAsync())
                    {
                        case GamepadRestart.SetupResult.Done: ShowToast(L10n.Get("ScarlettNowSwitchesOnlyTheGamepad")); break;
                        case GamepadRestart.SetupResult.NoGamepad: ShowToast(L10n.Get("ScarlettCouldntFindTheBuiltInGamepad")); break;
                        case GamepadRestart.SetupResult.Failed: ShowToast(L10n.Get("CouldntSetUpTheGamepadRestart")); break;
                    }
                }
                else if (!await GamepadRestart.RemoveAsync()) ShowToast(L10n.Get("CouldntRemoveTheGamepadRestart"));
            }
            finally { _settingUpGamepadRestart = false; }
            Rebuild();
        }

        /// <summary>"Row · Clips: Home and menu".</summary>
        private static string QuickResumeSummary()
        {
            var d = SettingsStore.Data;
            string position = QuickResumePositionLabels()[Math.Max(0, Array.IndexOf(QuickResumePositions, d.HomeQuickResume))];
            string clips = ClipPlaceLabels()[Math.Max(0, Array.IndexOf(ClipPlaces, d.QuickResumeClipsWhere))];
            return $"{position} · {L10n.Format("Clips0", clips)}";
        }

        // ── Library ─────────────────────────────────────────────────────

        private static readonly string[] LibrarySources = { "Steam", "Xbox", "Epic", "GOG" };

        private PadRow[] LibraryRows()
        {
            var d = SettingsStore.Data;
            PadRow SourceToggle(string name) => new()
            {
                Label = name,
                Glyph = "",
                IsOn = () => !d.DisabledSources.Contains(name),
                Detail = L10n.Format("IncludeGamesFrom0InYourLibrary", name),
                Adjust = dir =>
                {
                    if (!d.DisabledSources.Remove(name)) d.DisabledSources.Add(name);
                    SaveAndApply();
                    _ = LibraryService.ForceRefreshAsync();
                },
            };
            return
            [
                PadRow.Section(L10n.Get("Sources")),
                .. LibrarySources.Select(SourceToggle),
                PadRow.Section(L10n.Get("Add")),
                new() { Label = L10n.Get("AddAGame2"), Glyph = "", OpensPage = true,
                    Detail = L10n.Get("AddAGame2Description"), Invoke = () => OpenAddPicker(false) },
                new() { Label = L10n.Get("AddAnApp2"), Glyph = "", OpensPage = true,
                    Detail = L10n.Get("AddAnApp2Description"), Invoke = () => OpenAddPicker(true) },
                new() { Label = L10n.Get("AddEmulatedGames2"), Glyph = "", OpensPage = true,
                    Detail = L10n.Get("AddEmulatedGames2Description"), Invoke = OpenAddEmulated },
                PadRow.Section(L10n.Get("Display")),
                new() { Label = L10n.Get("EmulatedCartridges"), Glyph = "",
                    Detail = L10n.Get("EmulatedCartridgesDescription"),
                    IsOn = () => !d.HideEmulatedCartridges,
                    Adjust = _ => { d.HideEmulatedCartridges = !d.HideEmulatedCartridges; SaveAndApply(); Rebuild(); } },
                PadRow.Section(L10n.Get("Maintenance")),
                new() { Label = L10n.Get("RefreshLibraryNow"), Glyph = "", Detail = L10n.Get("ScanYourSourcesForChanges"),
                    Invoke = () => { _ = LibraryService.ForceRefreshAsync(); ShowToast(L10n.Get("RefreshingLibrary")); } },
                new() { Label = L10n.Get("ReDownloadAllArtwork"), Glyph = "", OpensPage = true,
                    Detail = L10n.Get("ReDownloadAllArtworkDescription"),
                    Invoke = () => Confirm(PanelSide.Full, L10n.Get("DeleteAllCachedArtworkAndDownloadItAgain"), L10n.Get("ReDownload"), () => { ArtworkService.ClearAll(); _heroKey = null; _heroPath = null; Rebuild(); ShowToast(L10n.Get("DownloadingArtwork")); }) },
                new() { Label = L10n.Get("RefreshStoreLists"), Glyph = "", Detail = L10n.Get("ReloadTheStoreAndGamePassListings"),
                    Invoke = () => { _gpLoaded = false; _storeLoaded = false; if (_tab == Tab.GamePass) EnsureGamePassLoaded(true); if (_tab == Tab.Store) EnsureStoreLoaded(true); ShowToast(L10n.Get("StoreListsWillRefresh")); } },
                new() { Label = L10n.Get("EpicInstallFolder"), Glyph = "", Fact = true, Value = () => Legendary.InstallBase },
            ];
        }

        /// <summary>"All sources", "No sources", or the ones on ("Steam, Epic").</summary>
        private static string LibrarySummary()
        {
            var on = LibrarySources.Where(source => !SettingsStore.Data.DisabledSources.Contains(source)).ToList();
            return on.Count == LibrarySources.Length ? L10n.Get("AllSources")
                : on.Count == 0 ? L10n.Get("NoSources")
                : string.Join(", ", on);
        }

        // ── Accounts ────────────────────────────────────────────────────

        private PadRow[] AccountsRows()
        {
            var d = SettingsStore.Data;
            return
            [
                new() { Label = L10n.Get("YourName"), Glyph = "", OpensPage = true,
                    Detail = L10n.Get("YourNameDescription"),
                    Value = () => d.ProfileName ?? Environment.UserName,
                    Invoke = () => EditText(L10n.Get("YourName"), Environment.UserName, d.ProfileName, v => { d.ProfileName = v; SaveAndApply(); ApplyProfileName(); }) },
                new() { Label = L10n.Get("EpicGamesAccount"), Glyph = "", OpensPage = true,
                    Detail = L10n.Get("EpicGamesAccountDescription"),
                    Value = () => _epicSignedIn ? L10n.Get("SignedIn") : L10n.Get("NotSignedIn"), Invoke = () => OpenEpicSignIn(null) },
                new() { Label = L10n.Get("SteamAccount"), Glyph = "", OpensPage = true,
                    Detail = L10n.Get("SteamAccountDescription"),
                    Value = () => d.LinkedSteamId == null ? L10n.Get("NotLinked") : L10n.Get("Linked"), Invoke = OpenSteamSignIn },
                new() { Label = L10n.Get("XboxFriends"), Glyph = "", OpensPage = true,
                    Detail = L10n.Get("XboxFriendsDescription"),
                    Value = () => !XboxFriends.Available ? L10n.Get("ComingSoon") : XboxFriends.SignedIn ? XboxFriends.Gamertag ?? L10n.Get("SignedIn") : L10n.Get("NotSignedIn"),
                    Invoke = () => { if (XboxFriends.Available) OpenXboxSignIn(); } },
                new() { Label = L10n.Get("OpenXboxApp"), Glyph = "",
                    Detail = L10n.Get("OpenXboxAppDescription"),
                    Invoke = OpenXboxApp },
                new() { Label = L10n.Get("StoreSetup"), Glyph = "", OpensPage = true,
                    Detail = L10n.Get("StoreSetupDescription"), Invoke = OpenStoreSetup },
                PadRow.Section(L10n.Get("APIKeys")),
                new() { Label = L10n.Get("SteamGridDBAPIKey"), Glyph = "", OpensPage = true,
                    Detail = L10n.Get("SteamGridDBAPIKeyDescription"),
                    Value = () => KeyState(d.SteamGridDbApiKey),
                    Invoke = () => EditText(L10n.Get("SteamGridDBAPIKey"), "steamgriddb.com → Preferences → API", d.SteamGridDbApiKey, v => { d.SteamGridDbApiKey = v; SaveAndApply(); ArtworkService.ClearMisses(); Rebuild(); }) },
                new() { Label = L10n.Get("IsThereAnyDealAPIKey"), Glyph = "", OpensPage = true,
                    Detail = L10n.Get("LookUpEpicAndGOGPricesInYourCurrency"),
                    Value = () => KeyState(d.IsThereAnyDealKey),
                    Invoke = () => EditText(L10n.Get("IsThereAnyDealAPIKey"), "isthereanydeal.com → Apps → API key", d.IsThereAnyDealKey, v => { d.IsThereAnyDealKey = v; SaveAndApply(); }) },
            ];
        }

        /// <summary>"alex · 1 store connected" (Epic, Steam and Xbox count as stores).</summary>
        private string AccountsSummary()
        {
            var d = SettingsStore.Data;
            int stores = (_epicSignedIn ? 1 : 0) + (d.LinkedSteamId != null ? 1 : 0) + (XboxFriends.Available && XboxFriends.SignedIn ? 1 : 0);
            string connected = stores switch
            {
                0 => L10n.Get("NoStoresConnected"),
                1 => L10n.Get("OneStoreConnected"),
                _ => L10n.Format("StoresConnected0", stores),
            };
            return $"{d.ProfileName ?? Environment.UserName} · {connected}";
        }

        // ── Controller ──────────────────────────────────────────────────

        /// <summary>The map being edited: "In games", "Outside games", "Desktop map", or "{game} · {n} changed" (the picture page's header).</summary>
        private static string ControllerSummary() => ControllerMap.EditingTitle;

        // ── System ──────────────────────────────────────────────────────

        private PadRow[] SystemRows()
        {
            var d = SettingsStore.Data;
            var detectedDevice = DeviceProfile.Detected;
            var rows = new List<PadRow>
            {
                // Colors: applied at once everywhere (Appearance), so stepping through them with ←/→ shows each one.
                PadRow.Section(L10n.Get("Colors")),
                new() { Label = L10n.Get("AccentColor"), Glyph = "\uE790", Detail = L10n.Get("AccentColorDescription"),
                    Options = ColorChoices.Accents.Select(ColorChoices.Name).ToArray(),
                    Selected = () => ColorChoices.IndexOf(ColorChoices.Accents, Appearance.Accent),
                    Preview = () => ColorSample.Create(Appearance.Accent, Appearance.Highlight),
                    PreviewOption = i => ColorSample.Create(ColorChoices.Accents[i], Appearance.Highlight),
                    Choose = i => Appearance.Choose(accent: ColorChoices.Accents[i]) },
                new() { Label = L10n.Get("HighlightColor"), Glyph = "\uE7E6", Detail = L10n.Get("HighlightColorDescription"),
                    Options = ColorChoices.Highlights.Select(ColorChoices.Name).ToArray(),
                    Selected = () => ColorChoices.IndexOf(ColorChoices.Highlights, Appearance.Highlight),
                    Preview = () => ColorSample.Create(Appearance.Accent, Appearance.Highlight),
                    PreviewOption = i => ColorSample.Create(Appearance.Accent, ColorChoices.Highlights[i]),
                    Choose = i => Appearance.Choose(highlight: ColorChoices.Highlights[i]) },
                PadRow.Section(L10n.Get("Device")),
                new() { Label = L10n.Get("HardwareDetected"), Glyph = "", Fact = true,
                    Value = () => detectedDevice?.DisplayName ?? AllyModel.Unrecognized?.Name ?? L10n.Get("OtherWindowsPC") },
                new() { Label = L10n.Get("DeviceProfile"), Glyph = "",
                    Detail = L10n.Get("DeviceProfileDescription"),
                    Options = DeviceProfile.All.Select(profile => profile.DisplayName).ToArray(),
                    Selected = () => Array.IndexOf(DeviceProfile.All, DeviceProfile.Get(d.DeviceProfile)),
                    Preview = () => ControllerMapPreview.Create(DeviceProfile.Get(d.DeviceProfile)),
                    PreviewOption = i => ControllerMapPreview.Create(DeviceProfile.All[i]),
                    Choose = i =>
                    {
                        d.DeviceProfile = DeviceProfile.All[i].Id;
                        SaveAndApply();
                        // Categories and rows follow the profile (living-room rows, power, hold shortcuts, the controller).
                        ActiveSettings?.Rebuild();
                        ScheduleLivingRoomPowerHandBack();
                    } },
                new() { Label = L10n.Get("Language"), Glyph = "", OpensPage = true, Detail = L10n.Get("LanguageDescription"),
                    Value = () => AppLanguage.Override is { Length: > 0 } tag ? AppLanguage.Name(tag) : L10n.Get("WindowsDefaultLanguage"),
                    Invoke = OpenLanguagePage },
                new() { Label = L10n.Get("InterfaceSize"), Glyph = "",
                    Detail = DeviceProfile.IsLivingRoom ? L10n.Get("InterfaceSizeLivingRoomDescription") : L10n.Get("InterfaceSizeDescription"),
                    Value = () => $"{d.InterfaceSize}%", Stepper = true,
                    Adjust = dir => { d.InterfaceSize = InterfaceScale.Step(d.InterfaceSize, dir); SaveAndApply(); } },
                new() { Label = L10n.Get("SettingsLayout"), Glyph = "", Detail = L10n.Get("SettingsLayoutDescription"),
                    Options = new[] { L10n.Get("Sidebar"), L10n.Get("Tiles") },
                    Selected = () => SettingsHubLayout ? 1 : 0,
                    Preview = () => SettingsHub.Schematic(SettingsHubLayout),
                    PreviewOption = i => SettingsHub.Schematic(i == 1),
                    Choose = i => SetSettingsLayout(i == 1) },
                new() { Label = L10n.Get("MenuLayout"), Glyph = "\uE8A9", Detail = L10n.Get("MenuLayoutDescription"),
                    Options = new[] { L10n.Get("TopBar"), L10n.Get("SideRail") },
                    Selected = () => GameMenuRailLayout ? 1 : 0,
                    Preview = () => GameMenuSchematic.Draw(GameMenuRailLayout),
                    PreviewOption = i => GameMenuSchematic.Draw(i == 1),
                    Choose = i => SaveGameMenuLayout(i == 1 ? MenuLayout.SideRail : MenuLayout.TopBar) },
                new() { Label = L10n.Get("NavigationSounds"), Glyph = "", Detail = L10n.Get("NavigationSoundsDescription"),
                    IsOn = () => d.Sounds, Adjust = _ => { d.Sounds = !d.Sounds; SaveAndApply(); } },
                DeviceProfile.IsLivingRoom
                    ? new() { Label = L10n.Get("StartScarlettAtSignIn"), Glyph = "",
                        Detail = L10n.Get("StartScarlettAtSignInDescription"), Enabled = _livingRoomStartup != null,
                        IsOn = () => _livingRoomStartup?.State is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy,
                        Adjust = _ => ToggleLivingRoomStartup() }
                    : new() { Label = L10n.Get("StartInXboxModeAtSignIn"), Glyph = "", Detail = L10n.Get("WindowsFullScreenExperienceSetting"),
                        IsOn = () => StartupToXboxMode, Adjust = _ => StartupToXboxMode = !StartupToXboxMode },
                new() { Label = L10n.Get("ScarlettIsTheHomeApp"), Glyph = "", Fact = true, Detail = L10n.Get("ScarlettIsTheHomeAppDescription"),
                    Value = () => XboxMode.IsScarlettHomeApp ? L10n.Get("Yes") : L10n.Get("No") },
                new() { Label = L10n.Get("SwitchToDesktopMode"), Glyph = "", OpensPage = true, Detail = L10n.Get("LeaveXboxModeAndCloseScarlett2"),
                    Invoke = () => Confirm(PanelSide.Full, L10n.Get("SwitchToDesktopMode2"), L10n.Get("SwitchToDesktop"), () => ExitToDesktopRequested?.Invoke(this, EventArgs.Empty)) },
            };
            // The living-room Quick Settings page, opened from here too.
            if (DeviceProfile.IsLivingRoom)
                rows.Add(new() { Label = L10n.Get("LauncherDisplay"), Glyph = "", OpensPage = true,
                    Detail = L10n.Get("ChooseWhichDisplayScarlettOpensOn"),
                    Value = LauncherDisplayName, Invoke = OpenLauncherDisplays });
            rows.AddRange(StickLightingRows());
            return rows.ToArray();
        }

        /// <summary>"ROG Ally X · 100%".</summary>
        private static string SystemSummary()
        {
            var d = SettingsStore.Data;
            return $"{DeviceProfile.Get(d.DeviceProfile).DisplayName} · {d.InterfaceSize}%";
        }

        // ── Updates and about ───────────────────────────────────────────

        private PadRow[] UpdatesAndAboutRows()
        {
            return
            [
                new() { Label = L10n.Get("Version"), Glyph = "", Fact = true, Value = () => AppVersion },
                new() { Label = "Appearance Studio preview", Glyph = "", Fact = true,
                    Value = () => "Manual test packages",
                    Detail = "This preview has its own package identity. Use the branch’s Windows build artifacts." },
                .. DriverUpdateRows(),
                PadRow.Section(L10n.Get("About")),
                new() { Label = L10n.Get("TakeTheTour"), Glyph = "", Detail = L10n.Get("TakeTheTourDescription"),
                    Invoke = RestartWelcomeTour },
                new() { Label = L10n.Get("ScarlettOnDiscord"), Glyph = "", Detail = L10n.Get("ScarlettOnDiscordDescription"),
                    Value = () => UpdateCheck.DiscordInvite.Replace("https://", ""),
                    Invoke = () => _ = OpenUriAsync(UpdateCheck.DiscordInvite),
                    Preview = DiscordPreview },
                new() { Label = L10n.Get("License"), Glyph = "", Fact = true, Value = () => L10n.Get("MIT"), Detail = L10n.Get("LicenseDescription") },
                new() { Label = L10n.Get("ThanksToOmniConsole"), Glyph = "", Fact = true, Detail = L10n.Get("ThanksToOmniConsoleDescription") },
                new() { Label = L10n.Get("RecentLog"), Glyph = "", OpensPage = true, Invoke = OpenDiagnosticLog },
            ];
        }

        /// <summary>
        /// Announced, not built yet: Windows updates and ASUS's drivers and firmware from Scarlett, which today need
        /// Windows Update and Armoury Crate or MyASUS. Only on an Ally: the row names ASUS.
        /// </summary>
        private static PadRow[] DriverUpdateRows() => AllyModel.Current == null ? Array.Empty<PadRow>() : new PadRow[]
        {
            new() { Label = L10n.Get("WindowsAndAsusDriverUpdates"), Glyph = "\uE896", Fact = true,
                Detail = L10n.Get("WindowsAndAsusDriverUpdatesDescription"), Value = () => L10n.Get("ComingSoon") },
        };

        /// <summary>"0.1.10 · Up to date".</summary>
        private static string UpdatesSummary() => $"{AppVersion} · {UpdateCheck.StatusText}";

        /// <summary>A QR code of the Discord invite, to join from a phone.</summary>
        private static UIElement DiscordPreview()
        {
            var code = new Image { Width = 180, Height = 180, HorizontalAlignment = HorizontalAlignment.Left };
            _ = ShowDiscordCodeAsync(code);
            return new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    code,
                    new TextBlock { Text = L10n.Get("ScanWithYourPhone"), FontSize = TypeRamp.Body, Opacity = 0.75, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Palette.Text) },
                },
            };

            static async Task ShowDiscordCodeAsync(Image image)
            {
                try { await ShowPhoneCodeAsync(image, new Uri(UpdateCheck.DiscordInvite)); }
                catch (Exception ex) { DebugLogger.Log($"[Settings] QR code: {ex.GetType().Name}"); }
            }
        }
    }
}
