using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Downloads;
using Scarlett.Services.Library;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Windows.ApplicationModel;

namespace Scarlett.Pages
{
    public sealed partial class ShellPage
    {
        private SettingsView? ActiveSettings => _panels.Count > 0 ? _panels[^1].Body as SettingsView : _tab == Tab.Settings ? _bladeSettings : null;
        private StartupTask? _livingRoomStartup;
        private DispatcherQueueTimer? _powerHandBack;
        private bool _changingStartup;

        private async void ToggleLivingRoomStartup()
        {
            if (_livingRoomStartup is not { } task || _changingStartup) return;
            _changingStartup = true;
            try
            {
                if (task.State == StartupTaskState.Enabled) task.Disable();
                else if (await task.RequestEnableAsync() != StartupTaskState.Enabled)
                    ShowToast(L10n.Get("EnableScarlettInStartupApps"));
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Startup] {ex.Message}");
                ShowToast(L10n.Get("EnableScarlettInStartupApps"));
            }
            finally
            {
                _changingStartup = false;
                ActiveSettings?.Refresh();
            }
        }

        /// <summary>
        /// Wait until the device profile stops changing before handing power back, so stepping past
        /// Living-room PC in the profile list doesn't raise an admin prompt.
        /// </summary>
        private void ScheduleLivingRoomPowerHandBack()
        {
            if (_powerHandBack == null)
            {
                _powerHandBack = DispatcherQueue.CreateTimer();
                _powerHandBack.Interval = TimeSpan.FromSeconds(1.5);
                _powerHandBack.IsRepeating = false;
                _powerHandBack.Tick += (_, _) => HandPowerBackForLivingRoom();
            }
            _powerHandBack.Stop();
            if (DeviceProfile.IsLivingRoom && PowerService.ScarlettControl) _powerHandBack.Start();
        }

        private void PushSettingsPage(PadPanel panel, string name, string? detail = null, bool wide = false)
        {
            if (ActiveSettings is { } settings)
            {
                panel.Back = () =>
                {
                    if (ActiveSettings != settings || settings.ActivePage != panel) return;
                    settings.Back();
                    Focus(FocusState.Programmatic);
                };
                settings.Push(panel, name, detail, wide);
            }
            else Push(panel);
        }

        /// <summary>Settings → System → Language: Windows default or one of the languages Scarlett ships.</summary>
        private void OpenLanguagePage()
        {
            var p = new PadPanel(PanelSide.Full, L10n.Get("Language"), L10n.Get("LanguageDescription"), settingsRows: ActiveSettings != null);
            string current = AppLanguage.Override;
            bool IsCurrent(string tag) => string.Equals(tag, current, StringComparison.OrdinalIgnoreCase);
            PadRow Choice(string tag, string label, string? detail = null) => new()
            {
                Label = label, Detail = detail,
                Value = () => IsCurrent(tag) ? "✓" : "",
                Invoke = () => PickLanguage(p, tag),
            };
            var rows = new List<PadRow> { Choice("", L10n.Get("WindowsDefaultLanguage"), L10n.Get("WindowsDefaultLanguageDescription")) };
            var languages = AppLanguage.Available
                .Select(tag => (Tag: tag, Name: AppLanguage.Name(tag)))
                .OrderBy(language => language.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            rows.AddRange(languages.Select(language => Choice(language.Tag, language.Name)));
            int selected = current.Length == 0 ? 0 : Math.Max(0, languages.FindIndex(language => IsCurrent(language.Tag)) + 1);
            p.List.SetRows(rows, selected);
            PushSettingsPage(p, L10n.Get("Language"), L10n.Get("LanguageDescription"));
        }

        private void PickLanguage(PadPanel page, string tag)
        {
            if (!string.Equals(tag, AppLanguage.Override, StringComparison.OrdinalIgnoreCase) && !AppLanguage.Set(tag))
            {
                ShowToast(L10n.Get("LanguageNotChanged"));
                return;
            }
            page.Back?.Invoke();
            ActiveSettings?.Refresh();
            if (!AppLanguage.RestartNeeded) return;

            var p = new PadPanel(PanelSide.Full, L10n.Get("Language"), L10n.Get("RestartToChangeLanguage"), 360, settingsRows: ActiveSettings != null);
            p.List.SetRows(new[]
            {
                new PadRow { Label = L10n.Get("RestartNow"), Glyph = "\uE72C", Invoke = App.RestartApp },
                new PadRow { Label = L10n.Get("Later"), Glyph = "", Invoke = () =>
                    {
                        p.Back?.Invoke();
                        ShowToast(L10n.Get("LanguageChangesOnNextStart"));
                    } },
            });
            PushSettingsPage(p, L10n.Get("Language"), L10n.Get("RestartToChangeLanguage"));
        }

        private void OpenSettings() => OpenSettings(false);

        private async void OpenSettings(bool embedded)
        {
            if (!embedded && SettingsStore.Data.BladesLayout && _panels.Count == 0 && !_menuOpen && !_pageOpen)
            {
                ShowTab(Tab.Settings);
                return;
            }
            if (ActiveSettings != null) return;
            var d = SettingsStore.Data;
            var detectedDevice = DeviceProfile.Detected;
            void Save() { SettingsStore.Save(); ApplySettings(); }
            string OnOff(bool value) => value ? L10n.Get("On") : L10n.Get("Off");
            // On a living-room PC the row only stays while Scarlett still holds an Ally's power, so it can be handed back.
            bool ShowDeviceControl() => PowerService.Backend != null && (!DeviceProfile.IsLivingRoom || PowerService.ScarlettControl);
            PadRow[] PerformanceRows() => ShowDeviceControl()
                ? new PadRow[]
                {
                    new() { Label = L10n.Get("PerformanceControl"), Glyph = "\uE945",
                        Detail = DeviceProfile.IsLivingRoom ? PowerService.Oem(L10n.Get("PerformanceControlLivingRoom"))
                            : PowerService.UnavailableReason ?? PowerService.Oem(L10n.Get("PerformanceControlDescription")),
                        // Still switchable back to Armoury Crate on a device where Scarlett can't control power.
                        Enabled = PowerService.Supported || PowerService.ScarlettControl,
                        Value = () => PowerService.ScarlettControl ? "Scarlett" : PowerService.OemSoftware,
                        Invoke = TogglePowerControl,
                        Adjust = _ => TogglePowerControl() },
                }
                : Array.Empty<PadRow>();
            PadRow[] InGameRows()
            {
                var rows = new List<PadRow>
                {
                    new() { Label = L10n.Get("InGameMenu"), Glyph = "\uE7FC",
                        Detail = DeviceProfile.IsLivingRoom ? L10n.Format("LivingRoomGameMenuShortcut", MenuButtonName) : L10n.Get("InGameMenuDescription"),
                        Value = () => OnOff(d.InGameMenu), Adjust = _ => { d.InGameMenu = !d.InGameMenu; Save(); } },
                    new() { Label = L10n.Get("PauseWhenTheMenuOpens"), Glyph = "\uE769",
                        Detail = L10n.Get("PauseWhenTheMenuOpensDescription"),
                        Value = () => OnOff(d.InGameMenuPause), Adjust = _ => { d.InGameMenuPause = !d.InGameMenuPause; Save(); } },
                };
                // A living-room PC has one menu button, and Windows' own shortcut on it is off while Scarlett runs
                // (MainWindow.ApplyWindowsShortcuts).
                rows.Insert(0, new() { Label = L10n.Get("MenuButton"), Glyph = "\uE7FC", Detail = L10n.Get("MenuButtonDescription"),
                        Value = () => d.XboxButtonMenu ? L10n.Get("MenuButtonXbox") : L10n.Get("MenuButtonViewAndMenu"),
                        Adjust = _ =>
                        {
                            d.XboxButtonMenu = !d.XboxButtonMenu;
                            Save();
                            ActiveSettings?.ReplaceCategoryRows(L10n.Get("InGame"), InGameRows());
                        } });
                rows.Add(new() { Label = "Use Xbox button for Quick Access", Glyph = "\uE7FC",
                    Detail = "Open Scarlett's native overlay from Home or a game and suppress the Windows Game Bar shortcut while Scarlett is running.",
                    Invoke = () =>
                    {
                        d.InGameMenu = true;
                        d.XboxButtonMenu = true;
                        d.SuppressOverlayGameBar = true;
                        Save();
                        ActiveSettings?.ReplaceCategoryRows(L10n.Get("InGame"), InGameRows());
                    } });
                rows.Add(new() { Label = "Suppress Windows shortcut", Detail = "While Scarlett is running, suppress the Windows action for the selected overlay shortcut where Windows permits.",
                    Value = () => OnOff(d.SuppressOverlayGameBar ?? (DeviceProfile.IsLivingRoom || d.XboxButtonMenu)), Adjust = _ => { d.SuppressOverlayGameBar = !(d.SuppressOverlayGameBar ?? (DeviceProfile.IsLivingRoom || d.XboxButtonMenu)); Save(); } });
                return rows.ToArray();
            }
            PadRow[] SystemRows() => new PadRow[]
            {
                new() { Label = L10n.Get("Language"), Glyph = "\uE774", OpensPage = true, Detail = L10n.Get("LanguageDescription"),
                    Value = () => AppLanguage.Override is { Length: > 0 } tag ? AppLanguage.Name(tag) : L10n.Get("WindowsDefaultLanguage"),
                    Invoke = OpenLanguagePage },
                new() { Label = L10n.Get("InterfaceSize"), Glyph = "\uE8A3",
                    Detail = DeviceProfile.IsLivingRoom ? L10n.Get("InterfaceSizeLivingRoomDescription") : L10n.Get("InterfaceSizeDescription"),
                    Value = () => $"{d.InterfaceSize}%",
                    Adjust = dir => { d.InterfaceSize = InterfaceScale.Step(d.InterfaceSize, dir); Save(); } },
                new() { Label = L10n.Get("NavigationSounds"), Glyph = "\uE767", Detail = L10n.Get("NavigationSoundsDescription"),
                    Value = () => OnOff(d.Sounds), Adjust = _ => { d.Sounds = !d.Sounds; Save(); } },
                DeviceProfile.IsLivingRoom
                    ? new() { Label = L10n.Get("StartScarlettAtSignIn"), Glyph = "\uE7FC",
                        Detail = L10n.Get("StartScarlettAtSignInDescription"), Enabled = _livingRoomStartup != null,
                        Value = () => OnOff(_livingRoomStartup?.State is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy),
                        Invoke = ToggleLivingRoomStartup, Adjust = _ => ToggleLivingRoomStartup() }
                    : new() { Label = L10n.Get("StartInXboxModeAtSignIn"), Glyph = "\uE7FC", Detail = L10n.Get("WindowsFullScreenExperienceSetting"),
                        Value = () => OnOff(StartupToXboxMode), Adjust = _ => StartupToXboxMode = !StartupToXboxMode },
                new() { Label = L10n.Get("ScarlettIsTheHomeApp"), Glyph = "\uE80F", Detail = L10n.Get("ScarlettIsTheHomeAppDescription"),
                    Value = () => XboxMode.IsScarlettHomeApp ? L10n.Get("Yes") : L10n.Get("No") },
                new() { Label = L10n.Get("SwitchToDesktopMode"), Glyph = "\uE7F4", OpensPage = true, Detail = L10n.Get("LeaveXboxModeAndCloseScarlett2"),
                    Invoke = () => Confirm(PanelSide.Full, L10n.Get("SwitchToDesktopMode2"), L10n.Get("SwitchToDesktop"), () => ExitToDesktopRequested?.Invoke(this, EventArgs.Empty)) },
            };
            PadRow SourceToggle(string name) => new()
            {
                Label = name,
                Glyph = "\uE8F1",
                Value = () => OnOff(!d.DisabledSources.Contains(name)),
                Detail = L10n.Format("IncludeGamesFrom0InYourLibrary", name),
                Adjust = dir =>
                {
                    if (!d.DisabledSources.Remove(name)) d.DisabledSources.Add(name);
                    Save();
                    _ = LibraryService.ForceRefreshAsync();
                },
            };

            var categories = new SettingsView.Category[]
            {
                new(L10n.Get("Home"), "\uE80F", new PadRow[]
                {
                    PadRow.Section(L10n.Get("Look")),
                    new() { Label = "Dashboard layout", Glyph = "\uE8A3", Detail = "Switch between the original dashboard and animated Blades.",
                        Value = () => d.BladesLayout ? "Blades" : "Classic",
                        Adjust = _ => { d.BladesLayout = !d.BladesLayout; Save(); } },
                    new() { Label = L10n.Get("Theme"), Glyph = "\uE790",
                        PreviewDetail = L10n.Get("ThemeDescription"),
                        Value = () => HomeTheme.FromId(d.HomeTileStyle).Title,
                        Preview = () => ShellPreview.Home(d.HomeQuickResume, HomeTheme.FromId(d.HomeTileStyle), gamePass: !d.HideGamePass, store: !d.HideStore, friends: !d.HideFriends),
                        Adjust = dir =>
                        {
                            var themes = HomeTheme.All;
                            int i = Array.IndexOf(themes, HomeTheme.FromId(d.HomeTileStyle));
                            d.HomeTileStyle = themes[(i + (dir < 0 ? themes.Length - 1 : 1)) % themes.Length].Id;
                            Save(); Rebuild();
                        } },
                    new() { Label = L10n.Get("GameLogos"), Glyph = "\uE8D2",
                        Detail = L10n.Get("GameLogosDescription"),
                        Value = () => OnOff(!d.HideHomeGameLogos),
                        Adjust = _ => { d.HideHomeGameLogos = !d.HideHomeGameLogos; Save(); _heroKey = null; BuildRecentRow(); } },
                    new() { Label = L10n.Get("MinimalUi"), Glyph = "\uE8A9",
                        Detail = L10n.Get("MinimalUiDescription"),
                        Value = () => OnOff(d.MinimalHomeUi),
                        Adjust = _ => { d.MinimalHomeUi = !d.MinimalHomeUi; Save(); UpdateJumpLabel(); UpdateHero(); } },
                    new() { Label = L10n.Get("TimePlayedAndAchievements"), Glyph = "\uE734",
                        PreviewDetail = L10n.Get("TimePlayedAndAchievementsDescription"),
                        Value = () => OnOff(!d.HidePlayStats), Adjust = _ => { d.HidePlayStats = !d.HidePlayStats; Save(); _heroKey = null; UpdateHeroMeta(); } },
                    PadRow.Section(L10n.Get("QuickResume")),
                    new() { Label = L10n.Get("EnhancedSleep"), Glyph = "\uE708",
                        Detail = L10n.Get("EnhancedSleepDescription"), Value = () => OnOff(d.EnhancedSleep),
                        Adjust = _ => { d.EnhancedSleep = !d.EnhancedSleep; Save(); EnhancedSleepService.OnSettingChanged(); } },
                    new() { Label = "Sleep diagnostics", Glyph = "\uE9D9", OpensPage = true, Invoke = OpenSleepDiagnostics },
                    new() { Label = L10n.Get("ConsoleModeSignIn"), Glyph = "\uE72E",
                        Detail = L10n.Get("ConsoleModeDetail"), Invoke = OpenConsoleMode },
                    new() { Label = L10n.Get("SuspendWhenSwitchingGames"), Glyph = "\uE769",
                        Detail = L10n.Get("SuspendWhenSwitchingGamesDescription"),
                        Value = () => OnOff(d.AutoSuspendOnSwitch), Adjust = _ => { d.AutoSuspendOnSwitch = !d.AutoSuspendOnSwitch; Save(); } },
                    new() { Label = L10n.Get("GamePassPage"), Glyph = "\uE7FC",
                        Value = () => OnOff(!d.HideGamePass), Adjust = _ => { d.HideGamePass = !d.HideGamePass; Save(); ApplyVisibleTabs(); } },
                    new() { Label = L10n.Get("StorePage"), Glyph = "\uE719",
                        Value = () => OnOff(!d.HideStore), Adjust = _ => { d.HideStore = !d.HideStore; Save(); ApplyVisibleTabs(); } },
                    new() { Label = L10n.Get("FriendsPage"), Glyph = "\uE716",
                        Value = () => OnOff(!d.HideFriends), Adjust = _ => { d.HideFriends = !d.HideFriends; Save(); ApplyVisibleTabs(); } },
                    new() { Label = L10n.Get("Position"), Glyph = "\uE768",
                        PreviewDetail = L10n.Get("PositionDescription"),
                        Value = () => d.HomeQuickResume switch { "strip" => L10n.Get("Strip"), "dock" => L10n.Get("Panel"), _ => L10n.Get("Row") },
                        Preview = () => ShellPreview.Home(d.HomeQuickResume, HomeTheme.FromId(d.HomeTileStyle), gamePass: !d.HideGamePass, store: !d.HideStore, friends: !d.HideFriends),
                        Adjust = dir =>
                        {
                            var order = new[] { "row", "strip", "dock" };
                            int i = Math.Max(0, Array.IndexOf(order, d.HomeQuickResume));
                            d.HomeQuickResume = order[(i + (dir < 0 ? order.Length - 1 : 1)) % order.Length];
                            Save(); QrStrip.Tag = null; _qrMembers = null; RefreshQuickResumeUi(); Rebuild();
                        } },
                    new() { Label = L10n.Get("Background"), Glyph = "\uEB9F",
                        Detail = L10n.Get("BackgroundDescription"),
                        Value = () => d.QuickResumeFrameHero ? L10n.Get("FrozenFrame") : L10n.Get("GameArt"),
                        Adjust = _ => { d.QuickResumeFrameHero = !d.QuickResumeFrameHero; Save(); _heroKey = null; UpdateHero(); } },
                    new() { Label = L10n.Get("GameplayClips"), Glyph = "\uE714",
                        Detail = L10n.Get("GameplayClipsDescription"),
                        Value = () => d.QuickResumeClipsWhere switch { "home" => L10n.Get("HomeOnly"), "menu" => L10n.Get("InGameMenuOnly"), "off" => L10n.Get("Off"), _ => L10n.Get("HomeAndMenu") },
                        Adjust = dir =>
                        {
                            var order = new[] { "both", "home", "menu", "off" };
                            int i = Math.Max(0, Array.IndexOf(order, d.QuickResumeClipsWhere));
                            d.QuickResumeClipsWhere = order[(i + (dir < 0 ? order.Length - 1 : 1)) % order.Length];
                            Save(); QrStrip.Tag = null; _qrMembers = null; RefreshQuickResumeUi();
                        } },
                    new() { Label = L10n.Get("ClipStarts"), Glyph = "\uE916",
                        Detail = L10n.Get("ClipStartsDescription"),
                        Value = () => d.ClipsRecord ? L10n.Format("Text0SBefore", d.QuickResumeClipOffset) : "—",
                        Adjust = dir =>
                        {
                            var order = new[] { 0, 5, 10, 15, 20, 30 };
                            int i = Math.Max(0, Array.IndexOf(order, d.QuickResumeClipOffset));
                            d.QuickResumeClipOffset = order[Math.Clamp(i + dir, 0, order.Length - 1)];
                            Save();
                        } },
                    PadRow.Section(L10n.Get("JumpBackIn")),
                    new() { Label = L10n.Get("GamesShown"), Glyph = "\uE80F", Detail = L10n.Get("GamesShownDescription"),
                        Value = () => d.RecentCount.ToString(),
                        Adjust = dir => { d.RecentCount = Math.Clamp(d.RecentCount + dir, 3, 30); Save(); Rebuild(); } },
                    new() { Label = L10n.Get("Clock"), Glyph = "\uE823", Detail = L10n.Get("ChooseTheTimeFormatInTheLauncherHeader"),
                        Value = () => d.Clock24h ? L10n.Get("Text24Hour") : L10n.Get("Text12Hour"),
                        Adjust = _ => { d.Clock24h = !d.Clock24h; Save(); } },
                }),
                new(L10n.Get("Performance"), "\uE945", PerformanceRows()),
                new(L10n.Get("InGame"), "\uE7FC", InGameRows()),
                new(L10n.Get("Overlay"), "", OverlaySettingsRows()),
                new(L10n.Get("Graphics"), "", GraphicsSettingsRows()),
                new(L10n.Get("Library"), "\uE8F1", new PadRow[]
                {
                    PadRow.Section(L10n.Get("Sources")),
                    SourceToggle("Steam"), SourceToggle("Xbox"), SourceToggle("Epic"), SourceToggle("GOG"),
                    PadRow.Section(L10n.Get("ManageLibrary")),
                    new() { Label = L10n.Get("AddAGame2"), Glyph = "\uE710", OpensPage = true,
                        Detail = L10n.Get("AddAGame2Description"), Invoke = () => OpenAddPicker(false) },
                    new() { Label = L10n.Get("AddAnApp2"), Glyph = "\uE710", OpensPage = true,
                        Detail = L10n.Get("AddAnApp2Description"), Invoke = () => OpenAddPicker(true) },
                    new() { Label = L10n.Get("RefreshLibraryNow"), Glyph = "\uE72C", Detail = L10n.Get("ScanYourSourcesForChanges"),
                        Invoke = () => { _ = LibraryService.ForceRefreshAsync(); ShowToast(L10n.Get("RefreshingLibrary")); } },
                    PadRow.Section(L10n.Get("Artwork")),
                    new() { Label = L10n.Get("ReDownloadAllArtwork"), Glyph = "\uE91B", OpensPage = true,
                        Detail = L10n.Get("ReDownloadAllArtworkDescription"),
                        Invoke = () => Confirm(PanelSide.Full, L10n.Get("DeleteAllCachedArtworkAndDownloadItAgain"), L10n.Get("ReDownload"), () => { ArtworkService.ClearAll(); _heroKey = null; _heroPath = null; Rebuild(); ShowToast(L10n.Get("DownloadingArtwork")); }) },
                    PadRow.Section(L10n.Get("Store")),
                    new() { Label = L10n.Get("RefreshStoreLists"), Glyph = "\uE72C", Detail = L10n.Get("ReloadTheStoreAndGamePassListings"),
                        Invoke = () => { _gpLoaded = false; _storeLoaded = false; if (_tab == Tab.GamePass) EnsureGamePassLoaded(true); if (_tab == Tab.Store) EnsureStoreLoaded(true); ShowToast(L10n.Get("StoreListsWillRefresh")); } },
                    new() { Label = L10n.Get("EpicInstallFolder"), Glyph = "\uE8B7", Detail = Legendary.InstallBase },
                }),
                new(L10n.Get("Accounts"), "\uE77B", new PadRow[]
                {
                    new() { Label = L10n.Get("YourName"), Glyph = "\uE77B", OpensPage = true,
                        Detail = L10n.Get("YourNameDescription"),
                        Value = () => d.ProfileName ?? Environment.UserName,
                        Invoke = () => EditText(L10n.Get("YourName"), Environment.UserName, d.ProfileName, v => { d.ProfileName = v; Save(); ApplyProfileName(); }) },
                    new() { Label = L10n.Get("EpicGamesAccount"), Glyph = "\uE77B", OpensPage = true,
                        Detail = L10n.Get("EpicGamesAccountDescription"),
                        Value = () => _epicSignedIn ? L10n.Get("SignedIn") : L10n.Get("NotSignedIn"), Invoke = () => OpenEpicSignIn(null) },
                    new() { Label = L10n.Get("SteamAccount"), Glyph = "\uE77B", OpensPage = true,
                        Detail = L10n.Get("SteamAccountDescription"),
                        Value = () => d.LinkedSteamId == null ? L10n.Get("NotLinked") : L10n.Get("Linked"), Invoke = OpenSteamSignIn },
                    new() { Label = L10n.Get("XboxFriends"), Glyph = "\uE77B", OpensPage = true,
                        Detail = L10n.Get("XboxFriendsDescription"),
                        Value = () => !XboxFriends.Available ? L10n.Get("ComingSoon") : XboxFriends.SignedIn ? XboxFriends.Gamertag ?? L10n.Get("SignedIn") : L10n.Get("NotSignedIn"),
                        Invoke = () => { if (XboxFriends.Available) OpenXboxSignIn(); } },
                    new() { Label = L10n.Get("OpenXboxApp"), Glyph = "\uE77B",
                        Detail = L10n.Get("OpenXboxAppDescription"),
                        Invoke = OpenXboxApp },
                    new() { Label = "Store setup", Glyph = "\uE719", OpensPage = true,
                        Detail = "Sign in to store clients or check Xbox components.", Invoke = OpenStoreSetup },
                    PadRow.Section(L10n.Get("APIKeys")),
                    new() { Label = L10n.Get("SteamGridDBAPIKey"), Glyph = "\uE8D7", OpensPage = true,
                        Detail = L10n.Get("SteamGridDBAPIKeyDescription"),
                        Value = () => KeyState(d.SteamGridDbApiKey),
                        Invoke = () => EditText(L10n.Get("SteamGridDBAPIKey"), "steamgriddb.com → Preferences → API", d.SteamGridDbApiKey, v => { d.SteamGridDbApiKey = v; Save(); ArtworkService.ClearMisses(); Rebuild(); }) },
                    new() { Label = L10n.Get("IsThereAnyDealAPIKey"), Glyph = "\uE8D7", OpensPage = true,
                        Detail = L10n.Get("LookUpEpicAndGOGPricesInYourCurrency"),
                        Value = () => KeyState(d.IsThereAnyDealKey),
                        Invoke = () => EditText(L10n.Get("IsThereAnyDealAPIKey"), "isthereanydeal.com → Apps → API key", d.IsThereAnyDealKey, v => { d.IsThereAnyDealKey = v; Save(); }) },
                }),
                new(L10n.Get("Device"), "\uE772", new PadRow[]
                {
                    new() { Label = L10n.Get("HardwareDetected"), Glyph = "\uE7F4",
                        Value = () => detectedDevice?.DisplayName ?? AllyModel.Unrecognized?.Name ?? L10n.Get("OtherWindowsPC"),
                        Preview = detectedDevice == null ? null : () => ControllerMapPreview.Create(detectedDevice) },
                    new() { Label = L10n.Get("DeviceProfile"), Glyph = "\uE7FC",
                        Detail = L10n.Get("DeviceProfileDescription"),
                        Value = () => DeviceProfile.Get(d.DeviceProfile).DisplayName,
                        Preview = () => ControllerMapPreview.Create(DeviceProfile.Get(d.DeviceProfile)),
                        Adjust = dir =>
                        {
                            int i = Array.IndexOf(DeviceProfile.All, DeviceProfile.Get(d.DeviceProfile));
                            d.DeviceProfile = DeviceProfile.All[(i + dir + DeviceProfile.All.Length) % DeviceProfile.All.Length].Id;
                            _controllerPreview = PreviewMode.Auto;
                            Save();
                            ActiveSettings?.ReplaceCategoryRows(L10n.Get("Controller"), ControllerSettingsRows());
                            ActiveSettings?.ReplaceCategoryRows(L10n.Get("System"), SystemRows());
                            ActiveSettings?.ReplaceCategoryRows(L10n.Get("Performance"), PerformanceRows());
                            ActiveSettings?.ReplaceCategoryRows(L10n.Get("InGame"), InGameRows());
                            ScheduleLivingRoomPowerHandBack();
                        } },
                }),
                new("Remote Play", "\uE968", RemotePlayRows()),
                new("Storage and backups", "\uE8B7", StorageAndBackupRows()),
                new("Ally RGB lighting", "\uE790", AllyLightingRows()),
                new("Startup experience", "\uE7E8", StartupExperienceRows()),
                new("Plugins", "\uE74C", PluginRows()),
                new("Themes and Appearance", "\uE790", AppearanceRows()),
                new(L10n.Get("Controller"), "\uE7FC", ControllerSettingsRows()),
                new(L10n.Get("System"), "\uE713", SystemRows()),
                new(L10n.Get("Updates"), "\uE895", new PadRow[]
                {
                    new() { Label = "Scarlett", Glyph = "\uE946", Value = () => AppVersion },
                    new() { Label = L10n.Get("CheckForUpdates"), Glyph = "\uE895", Value = () => UpdateCheck.StatusText,
                        Detail = L10n.Get("CheckForUpdatesDescription"),
                        Invoke = CheckForUpdate },
                    new() { Label = "Update channel", Glyph = "\uE895",
                        Detail = "Stable uses regular fork releases. Experimental also includes prereleases.",
                        Value = () => d.ExperimentalUpdates ? "Experimental" : "Stable",
                        Adjust = dir => { d.ExperimentalUpdates = !d.ExperimentalUpdates; Save(); _ = AnnounceUpdateAsync(); } },
                    new() { Label = "Update Now", Glyph = "\uE896", Invoke = UpdateNow },
                    new() { Label = "Release notes", Glyph = "\uE8A5", Invoke = ShowForkReleaseNotes },
                    new() { Label = "Repair Scarlett", Glyph = "\uE90F", Invoke = RepairScarlett },
                    new() { Label = L10n.Get("UpdateMessages"), Glyph = "\uEA8F",
                        Detail = L10n.Get("UpdateMessagesDescription"),
                        Value = () => OnOff(d.UpdateNotify), Adjust = _ => { d.UpdateNotify = !d.UpdateNotify; Save(); UpdateUpdateDot(); } },
                    new() { Label = L10n.Get("InstallUpdatesAutomatically"), Glyph = "\uE777",
                        Detail = L10n.Get("InstallUpdatesAutomaticallyDescription"),
                        Value = () => OnOff(d.AutoUpdate), Adjust = dir => { d.AutoUpdate = !d.AutoUpdate; Save(); if (d.AutoUpdate) _ = AnnounceUpdateAsync(); } },
                    new() { Label = L10n.Get("WhatSNew"), Glyph = "\uE8A5", Detail = L10n.Get("OpenTheReleaseNotesOnGitHub"),
                        Invoke = () => _ = OpenUriAsync(UpdateCheck.ReleasesPage) },
                }),
                new(L10n.Get("About"), "\uE946", new PadRow[]
                {
                    new() { Label = "Scarlett", Glyph = "\uE946", Value = () => AppVersion },
                    new() { Label = L10n.Get("TakeTheTour"), Glyph = "\uE7BE", Detail = L10n.Get("TakeTheTourDescription"),
                        Invoke = RestartWelcomeTour },
                    new() { Label = L10n.Get("License"), Glyph = "\uE8A1", Value = () => L10n.Get("MIT"), Detail = L10n.Get("LicenseDescription") },
                    new() { Label = L10n.Get("ThanksToOmniConsole"), Glyph = "\uE734", Detail = L10n.Get("ThanksToOmniConsoleDescription") },
                    new() { Label = "Recent log", Glyph = "\uE838", OpensPage = true, Invoke = OpenDiagnosticLog },
                }),
            };

            var panel = new PadPanel(PanelSide.Full, "", L10n.Get("Settings"))
            {
                Background = Appearance.Brush(ThemeRole.Background, 0xFF111412),
                Padding = new Thickness(30, 24, 30, 20),
            };
            var settings = new SettingsView(panel, categories.Where(category => category.Rows.Count != 0).ToArray(), retro: embedded);
            panel.SetBody(settings);
            panel.ExtraInput = settings.Handle;
            if (embedded)
            {
                _bladeSettings = settings;
                settings.EmbeddedNavigation = true;
                panel.Embed();
                panel.Padding = new Thickness(8, 4, 8, 4);
                BladeSettingsView.Children.Add(panel);
                settings.Refresh();
            }
            else Push(panel);
            Focus(FocusState.Programmatic);

            try
            {
                _livingRoomStartup = await StartupTask.GetAsync("ScarlettStartup");
                if (ActiveSettings == settings) settings.ReplaceCategoryRows(L10n.Get("System"), SystemRows());
            }
            catch (Exception ex) { DebugLogger.Log($"[Startup] {ex.Message}"); }
            try
            {
                _epicSignedIn = await Legendary.IsSignedInAsync();
                if (ActiveSettings == settings) settings.Refresh();
            }
            catch (Exception ex) { DebugLogger.Log($"[Settings] Epic status check failed: {ex.Message}"); }
        }

        private async void OpenXboxApp()
        {
            if (!await Windows.System.Launcher.LaunchUriAsync(new Uri("xbox://")))
                ShowToast(L10n.Get("InstallTheXboxAppToSignIn"));
        }
    }
}
