using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Downloads;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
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

        /// <summary>Home → Quick Resume → Position, in the order Settings lists them.</summary>
        private static readonly string[] QuickResumePositions = { "row", "strip", "dock" };
        /// <summary>Home → Gameplay clips, in the order Settings lists them.</summary>
        private static readonly string[] ClipPlaces = { "both", "home", "menu", "off" };

        /// <summary>The Home mock-up for Theme and Position, with this layout and theme and the tabs as they are set now.</summary>
        private static Viewbox HomePreview(string layout, HomeTheme theme)
        {
            var d = SettingsStore.Data;
            return ShellPreview.Home(layout, theme, gamePass: !d.HideGamePass, store: !d.HideStore, friends: !d.HideFriends);
        }

        /// <summary>
        /// The holds Settings → In game has a row for, where one can work (MainWindow.HasHoldShortcut), left button first.
        /// The same two buttons have different names on the two generations. The Allys without an Xbox button have
        /// Command Center on the left and Armoury Crate on the right; the Xbox Allys have Armoury Crate on the left
        /// (where Command Center was) and Library on the right. The left one's hold opens Game Bar and the right one's
        /// Task View until changed (HoldShortcuts.Default). The right button's hold code on the older Allys counts
        /// always; every hold the chip types as a key (both on the Xbox Allys, and the left one on the older Allys if
        /// their chip types it too, which hasn't been seen yet) only counts while Scarlett is in charge: Armoury Crate
        /// acts on those keys otherwise. Also what the update screen and first-run setup offer (FeatureSteps).
        /// </summary>
        internal static (string Slot, string Label, string Detail)[] HoldShortcutSlots() =>
            HoldShortcutSlots(DeviceProfile.IsLivingRoom, PowerService.ScarlettControl);

        /// <summary>For choices not saved yet: first-run setup asks before it saves the device it was told about.</summary>
        internal static (string Slot, string Label, string Detail)[] HoldShortcutSlots(bool livingRoom, bool scarlettControl)
        {
            if (livingRoom || AllyModel.Current is not { } ally) return [];
            if (ally.HasXboxButton) return scarlettControl ? XboxAllyHoldSlots() : [];
            var armouryCrate = (HoldShortcuts.LibrarySlot, L10n.Get("HoldArmouryCrate"), L10n.Get("HoldArmouryCrateDescription"));
            return scarlettControl
                ? [(HoldShortcuts.CommandCenterSlot, L10n.Get("HoldCommandCenter"), L10n.Get("HoldCommandCenterDescription")), armouryCrate]
                : [armouryCrate];
        }

        /// <summary>The Xbox Allys' two holds: Armoury Crate (their name for the left button) and Library.</summary>
        internal static (string Slot, string Label, string Detail)[] XboxAllyHoldSlots() =>
        [
            (HoldShortcuts.CommandCenterSlot, L10n.Get("HoldArmouryCrate"), L10n.Get("HoldArmouryCrateDescription")),
            (HoldShortcuts.LibrarySlot, L10n.Get("HoldLibrary"), L10n.Get("HoldLibraryDescription")),
        ];

        internal static string HoldActionName(string action) => action switch
        {
            HoldShortcuts.TaskView => L10n.Get("HoldActionTaskView"),
            HoldShortcuts.GameBar => L10n.Get("HoldActionGameBar"),
            HoldShortcuts.Screenshot => L10n.Get("HoldActionScreenshot"),
            HoldShortcuts.Record => L10n.Get("HoldActionRecord"),
            HoldShortcuts.Keyboard => L10n.Get("HoldActionKeyboard"),
            HoldShortcuts.TaskManager => L10n.Get("HoldActionTaskManager"),
            _ => L10n.Get("HoldActionNothing"),
        };

        // Category ids: stable (not localized), shared by both layouts. SettingsView.Rebuild finds the current category by them.
        internal const string HomeId = "home", PerformanceId = "performance", InGameId = "inGame", OverlayId = "overlay",
            QuickResumeId = "quickResume", SleepId = "sleep", LibraryId = "library", AccountsId = "accounts",
            ControllerId = "controller", SystemId = "system", UpdatesId = "updates";

        /// <summary>
        /// The rail layout: ten categories in this order, so no setting is farther away than before the regrouping.
        /// Each category is made of the row groups in ShellPage.SettingsRows.cs; Sleep is a section of Quick Resume here.
        /// Called again by <see cref="SettingsView.Rebuild"/>; categories without rows are left out by SettingsView.
        /// </summary>
        private IReadOnlyList<SettingsView.Category> RailCategories() => new SettingsView.Category[]
        {
            new(HomeId, L10n.Get("Home"), "\uE80F", HomeRows(), HomeSummary),
            new(PerformanceId, L10n.Get("Performance"), "\uE945", PerformanceRows(), PerformanceSummary),
            new(InGameId, L10n.Get("InGame"), "\uE7FC", InGameRows(), InGameSummary),
            new(OverlayId, L10n.Get("Overlay"), "\uE9D9", OverlaySettingsRows(), OverlaySummary),
            new(QuickResumeId, L10n.Get("QuickResume"), "\uE768", [.. QuickResumeRows(), .. SleepSettingsRows()], QuickResumeSummary),
            new(LibraryId, L10n.Get("Library"), "\uE8F1", LibraryRows(), LibrarySummary),
            new(AccountsId, L10n.Get("Accounts"), "\uE77B", AccountsRows(), AccountsSummary),
            new(ControllerId, L10n.Get("Controller"), "\uE7FC", Array.Empty<PadRow>(), ControllerSummary, ControllerCategoryPage),
            new(SystemId, L10n.Get("System"), "\uE713", SystemRows(), SystemSummary),
            new("remotePlay", "Remote Play", "\uE968", RemotePlayRows()),
            new("storageBackups", "Storage and backups", "\uE8B7", StorageAndBackupRows()),
            new("startupExperience", "Startup experience", "\uE7E8", StartupExperienceRows()),
            new("plugins", "Plugins", "\uE74C", PluginRows()),
            new("appearance", "Themes and Appearance", "\uE790", AppearanceRows()),
            new(UpdatesId, L10n.Get("UpdatesAndAbout"), "\uE895", UpdatesAndAboutRows(), UpdatesSummary),
        };

        /// <summary>
        /// The hub layout (eleven tiles; drawn by the hub view): the same groups, names and summaries as the rail, except
        /// that Sleep is a tile of its own (only where the Sleep rows apply) instead of a section of Quick Resume.
        /// Categories without rows are left out by SettingsView, as in the rail.
        /// </summary>
        internal IReadOnlyList<SettingsView.Category> HubCategories() => new SettingsView.Category[]
        {
            new(HomeId, L10n.Get("Home"), "\uE80F", HomeRows(), HomeSummary),
            new(QuickResumeId, L10n.Get("QuickResume"), "\uE768", QuickResumeRows(), QuickResumeSummary),
            new(SleepId, L10n.Get("Sleep"), "\uE708", SleepSettingsRows(header: false), SleepSummary),
            new(InGameId, L10n.Get("InGame"), "\uE7FC", InGameRows(), InGameSummary),
            new(OverlayId, L10n.Get("Overlay"), "\uE9D9", OverlaySettingsRows(), OverlaySummary),
            new(PerformanceId, L10n.Get("Performance"), "\uE945", PerformanceRows(), PerformanceSummary),
            new(ControllerId, L10n.Get("Controller"), "\uE7FC", Array.Empty<PadRow>(), ControllerSummary, ControllerCategoryPage),
            new(LibraryId, L10n.Get("Library"), "\uE8F1", LibraryRows(), LibrarySummary),
            new(AccountsId, L10n.Get("Accounts"), "\uE77B", AccountsRows(), AccountsSummary),
            new(SystemId, L10n.Get("System"), "\uE713", SystemRows(), SystemSummary),
            new("remotePlay", "Remote Play", "\uE968", RemotePlayRows()),
            new("storageBackups", "Storage and backups", "\uE8B7", StorageAndBackupRows()),
            new("startupExperience", "Startup experience", "\uE7E8", StartupExperienceRows()),
            new("plugins", "Plugins", "\uE74C", PluginRows()),
            new("appearance", "Themes and Appearance", "\uE790", AppearanceRows()),
            new(UpdatesId, L10n.Get("UpdatesAndAbout"), "\uE895", UpdatesAndAboutRows(), UpdatesSummary),
        };

        private void OpenSettings() => OpenSettings(false);

        private async void OpenSettings(bool embedded)
        {
            if (!embedded && SettingsStore.Data.BladesLayout && _panels.Count == 0 && !_menuOpen && !_pageOpen) { ShowTab(Tab.Settings); return; }
            if (ActiveSettings != null) return;
            _sleepPreviewDownload = false;

            var panel = new PadPanel(PanelSide.Full, "", L10n.Get("Settings"))
            {
                Background = new SolidColorBrush(ColorHelper.FromArgb(255, 17, 20, 18)),
                Padding = new Thickness(30, 24, 30, 20),
            };
            // SettingsView draws its own head ("Settings", the layout switch, the hub's device and page heads).
            panel.HideHead();
            var view = ShowSettingsView(panel, null);
            // Control apps that start or stop while Settings is open show in the Performance control row.
            PowerService.ControlStatusChanged -= OnControlStatusChanged;
            PowerService.ControlStatusChanged += OnControlStatusChanged;
            panel.Closed += () => PowerService.ControlStatusChanged -= OnControlStatusChanged;
            if (embedded)
            {
                _bladeSettings = view;
                panel.Embed();
                panel.Padding = new Thickness(8, 4, 8, 4);
                BladeSettingsView.Children.Add(panel);
            }
            else Push(panel);
            Focus(FocusState.Programmatic);

            try
            {
                bool hadStartup = _livingRoomStartup != null;
                _livingRoomStartup = await StartupTask.GetAsync("ScarlettStartup");
                // The living-room Start at sign-in row can only be used once the startup task is known.
                // (ActiveSettings, not the view made above: the layout may have been switched meanwhile.)
                if (!hadStartup && DeviceProfile.IsLivingRoom && _panels.Count > 0 && _panels[^1] == panel) ActiveSettings?.Rebuild();
            }
            catch (Exception ex) { DebugLogger.Log($"[Startup] {ex.Message}"); }
            try
            {
                _epicSignedIn = await Legendary.IsSignedInAsync();
                if (_panels.Count > 0 && _panels[^1] == panel) ActiveSettings?.Refresh();
            }
            catch (Exception ex) { DebugLogger.Log($"[Settings] Epic status check failed: {ex.Message}"); }
        }

        /// <summary>Settings → System → Settings layout: the tiles ("hub") rather than the sidebar ("rail").</summary>
        private static bool SettingsHubLayout => !SettingsStore.Data.BladesLayout && SettingsPlaces.IsHub(SettingsStore.Data.SettingsLayout);

        /// <summary>
        /// Put a Settings view of the chosen layout into the Settings panel (replacing the one there), opened at
        /// <paramref name="start"/> (the other layout's place) or at the top.
        /// </summary>
        private SettingsView ShowSettingsView(PadPanel panel, SettingsView.Position? start)
        {
            bool hub = SettingsHubLayout;
            var view = new SettingsView(panel, hub ? HubCategories : RailCategories, hub, start, retro: SettingsStore.Data.BladesLayout)
            {
                Device = SettingsDevice,
            };
            panel.SetBody(view);
            panel.ExtraInput = view.Handle;
            return view;
        }

        /// <summary>Save the layout choice: the Settings layout row, and the setup and update screens' page (FeatureSteps).</summary>
        internal static void SaveSettingsLayout(bool hub)
        {
            SettingsStore.Data.SettingsLayout = SettingsPlaces.Layout(hub);
            SettingsStore.Save();
        }

        /// <summary>Save the layout choice and, when Settings is open in the other layout, switch it there.</summary>
        private void SetSettingsLayout(bool hub)
        {
            SaveSettingsLayout(hub);
            if (SettingsStore.Data.BladesLayout) return;
            if (ActiveSettings is not { } old || old.IsHub == hub) return;
            // After the press that asked for it has finished with the old view.
            DispatcherQueue.TryEnqueue(() =>
            {
                if (ActiveSettings != old || old.IsHub == SettingsHubLayout) return;
                var where = old.Where();
                // Sleep is a tile of its own only on the hub; in the rail it is a section of Quick Resume.
                if (!SettingsHubLayout && where.Id == SleepId) where = where with { Id = QuickResumeId };
                old.Detach();
                ShowSettingsView(_panels[^1], where);
                Focus(FocusState.Programmatic);
            });
        }

        /// <summary>The hub header's device: the detected hardware, and the chosen Device profile when it is another one.</summary>
        private static (string Glyph, string Name, string? Profile) SettingsDevice()
        {
            var detected = DeviceProfile.Detected;
            var chosen = DeviceProfile.Get(SettingsStore.Data.DeviceProfile);
            string name = detected?.DisplayName ?? AllyModel.Unrecognized?.Name ?? L10n.Get("OtherWindowsPC");
            string? profile = chosen == detected ? null : L10n.Format("DeviceProfile0", chosen.DisplayName);
            return (DeviceProfile.IsLivingRoom ? "\uE7F4" : "\uE7FC", name, profile);
        }

        private async void OpenXboxApp()
        {
            if (!await Windows.System.Launcher.LaunchUriAsync(new Uri("xbox://")))
                ShowToast(L10n.Get("InstallTheXboxAppToSignIn"));
        }
    }
}
