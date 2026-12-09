using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Downloads;
using Scarlett.Services.Library;
using Scarlett.Services.Power;
using Scarlett.Surfaces;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.System;

namespace Scarlett.Pages
{
    /// <summary>
    /// The launcher: Home · Library · Game Pass · Store, switched with LB/RB.
    /// ≡ opens options for the selected game; View opens the System panel (power + settings).
    /// This file holds the frame, input routing and Home; see ShellPage.Library.cs and ShellPage.Panels.cs.
    /// </summary>
    public sealed partial class ShellPage : UserControl
    {
        private enum Tab { Home, Library, GamePass, Store, Friends }
        private static readonly string[] TabNames = { L10n.Get("Home"), L10n.Get("Library"), L10n.Get("GamePass"), L10n.Get("Store"), L10n.Get("Friends") };

        // Home row geometry (effective pixels) and animation speeds (exponential ease-out, per second)
        private static double FocusH => Metrics.HomeRow.FocusHeight;
        private static double WideTileH => Metrics.HomeRow.WideTileHeight;
        private static double TileSquare => Metrics.HomeRow.TileSquare;
        private static double PortraitTileH => Metrics.HomeRow.PortraitTileHeight;
        private static double TileGap => Metrics.HomeRow.TileGap;
        private static double RowLeft => Metrics.HomeRow.RowLeft;
        private static double RingPad => Metrics.HomeRow.RingPad;
        private static double TileSpeed => Motion.TileSpeed;
        private static double RingSpeed => Motion.RingSpeed;
        private static double ScrollSpeed => Motion.ScrollSpeed;

        private readonly ControllerInput _input;
        private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(15) };
        private readonly List<TextBlock> _tabLabels = new();
        private FrameworkElement[] _views = Array.Empty<FrameworkElement>();
        private Tab _tab = Tab.Home;
        private bool _shellActive, _launcherForeground, _homePresenting;
        private bool _homeDirty = true;
        private bool LauncherIsActive => _shellActive && _launcherForeground;

        // Home
        private sealed class HomeTile
        {
            public required Grid Root;
            public required HomeRowMotion Motion;
            public double FocusAmount;
            /// <summary>Wide artwork that fades in as a square or portrait tile grows.</summary>
            public UIElement? Wide;
            /// <summary>
            /// Set for an emulated game shown as its cartridge or case: the tile is that drawing alone, sized by its own
            /// shape. It grows when focused and keeps its art.
            /// </summary>
            public CartridgeTemplate? Cartridge;
            /// <summary>The cartridge's focus ring, which follows its outline.</summary>
            public CartridgeRing? Ring;
            public (double Width, double Height) Compact, Expanded;
        }
        private readonly List<HomeTile> _tiles = new();
        private HomeTheme _homeTheme = HomeTheme.All[0];
        private List<Game> _recent = new();
        private int _homeIndex;            // 0.._recent.Count (last = "Full library" tile)
        private double _scroll, _scrollTarget, _rowMaxScroll;
        private (double Width, double Height) _compactTile, _expandedTile;
        private Rect _rowRing;
        private readonly Stopwatch _rowClock = new();
        private bool _rowSnap = true, _rowAnimating;
        private HomeRowMotion? _ringMotion;
        private bool _heroOnA;
        private string? _heroPath;
        private string? _heroKey;
        private int _heroRequest;

        public event EventHandler? ExitToDesktopRequested;

        public ShellPage()
        {
            InitializeComponent();
            // Set here rather than with x:Bind in XAML: x:Bind applies at Loading and would undo the running game's
            // green that UpdatePlayButton may already have set by then.
            PlayButton.Background = new SolidColorBrush(Palette.ButtonPrimary);
            _input = new ControllerInput(DispatcherQueue);
            _input.Pressed += OnPad;
            _friendsFeed = new FriendsFeed(() => LoadSteamSessionAsync());
            _friendsFeed.Changed += () => { if (_tab == Tab.Home) UpdateHeroMeta(); };
            _tabSurfaces = CreateTabSurfaces();
            _views = _tabSurfaces.Select(s => s.View).ToArray();

            var fade = Motion.Normal;
            for (int i = 1; i < _views.Length; i++)
            {
                _views[i].Visibility = Visibility.Collapsed;
                _views[i].Opacity = 0;
                _views[i].IsHitTestVisible = false;
                _views[i].Translation = new Vector3(60, 0, 0);
            }
            foreach (var el in _views)
            {
                el.OpacityTransition = new ScalarTransition { Duration = fade };
                el.TranslationTransition = new Vector3Transition { Duration = fade };
            }
            foreach (var el in new UIElement[] { HomeBackdrop, PlainBackdrop, Scrim, Toast, HeroLogo, GamePageOverlay, GpLogo })
                el.OpacityTransition = new ScalarTransition { Duration = fade };
            HeroA.OpacityTransition = new ScalarTransition { Duration = Motion.Slow };
            HeroB.OpacityTransition = new ScalarTransition { Duration = Motion.Slow };
            InitAmbient();
            foreach (var el in new UIElement[] { TabLine, LibRailIndicator, StoreRailIndicator })
                el.TranslationTransition = new Vector3Transition { Duration = Motion.Normal };

            foreach (var name in TabNames)
            {
                var label = new TextBlock { Text = name, FontSize = TypeRamp.Subtitle, Padding = new Thickness(0, 6, 0, 6) };
                int index = _tabLabels.Count;
                label.Tapped += (_, _) => ShowTab((Tab)index);
                _tabLabels.Add(label);
                TabStrip.Children.Add(label);
            }
            ApplyVisibleTabs();

            ApplyProfileName();
            // Look for new versions while Scarlett stays open (GitHub is asked at most every 6 hours).
            _updateTimer = DispatcherQueue.CreateTimer();
            _updateTimer.Interval = TimeSpan.FromHours(1);
            _updateTimer.Tick += (_, _) => _ = AnnounceUpdateAsync();
            _updateTimer.Start();

            _clock.Tick += (_, _) => { UpdateStatus(); OfferArtworkRefresh(); };
            KeyDown += OnKeyDown;
            GameMenuOverlay.SizeChanged += (_, _) => FitMenuList();
            Root.SizeChanged += (_, _) =>
            {
                FitHero();
                if (QrDock.Visibility == Visibility.Visible) FitDock();
            };
            RowHost.SizeChanged += (_, e) =>
            {
                RowClip.Rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height);
                _rowSnap = true;
                LayoutHomeRow();
            };
            TabStrip.SizeChanged += (_, _) => PlaceTabLine();

            InitLibraryAndStores();
            ApplyStudioLayout();
            // Pictures of this device for Controller settings, downloaded once in the background.
            DevicePhotos.Prefetch(AllyModel.Current?.BoardPrefix, DeviceProfile.Get(SettingsStore.Data.DeviceProfile).Ally?.BoardPrefix);
            CommandCenterBridge.Start(DispatcherQueue);
            // "Change the layout" on desktop controls' layout card: Settings → Controller on the Desktop map. The page
            // lives as long as the app, like the other service events wired here.
            DesktopControlsService.LayoutRequested += OnDesktopLayoutRequested;
            QuickResume.Init(DispatcherQueue);
            GamepadRestart.Init();
            OverlayService.Start();
            QuickResume.Prune();
            QuickResume.Changed += () => DispatcherQueue.TryEnqueue(() => { ClipSheet.Trim(); RefreshQuickResumeUi(); if (_pageOpen) RefreshGamePage(); });
            PowerService.Changed += () => DispatcherQueue.TryEnqueue(RefreshQuickResumeUi);
            Services.Sleep.PowerButtonAccessService.Finished += OnEnhancedSleepSetupFinished;
            Services.Downloads.DownloadManager.Init(DispatcherQueue);
            SteamCommunity.RenewSession = RenewSteamSessionAsync;
            Services.Downloads.DownloadManager.Changed += OnDownloadsChanged;
            Palette.Changed += OnColorsChanged;
            Services.Downloads.DownloadManager.Finished += job =>
            {
                if (job.State == Services.Downloads.DownloadState.Done) ShowToast(L10n.Format("0IsReadyToPlay", job.Title), ms: 4000);
                else if (job.Failure == Services.Downloads.DownloadFailure.DiskSpace) ShowToast(L10n.Format("DownloadFailedDiskSpace", job.Title), ms: 6000);
                else ShowToast(L10n.Format("0CouldnTBeInstalled", job.Title), ms: 4000);
            };
            ApplySettings();
            LibraryService.Changed += () => DispatcherQueue.TryEnqueue(Rebuild);
            PlayStats.Changed += () => DispatcherQueue.TryEnqueue(() =>
            {
                UpdateHeroMeta();
                if (_pageOpen) RefreshGamePage();
                if (InAchievements) BuildLibrary(); // new unlocks in the record
            });
            LibraryService.LoadCache();
            PowerService.Start(DispatcherQueue);
            LosslessScaling.Start(DispatcherQueue, () => GameMenuOverGame);
            Rebuild();
            ShowTab(Tab.Home);
            _ = LibraryService.RefreshAsync();
            StartPerfProbe();
        }

        // ── Lifecycle ───────────────────────────────────────────────────

        /// <summary>Called whenever the shell comes to the front (startup, Home button, redirects).</summary>
        public void Activate()
        {
            _shellActive = true;
            SetLauncherForeground(GameSession.IsForeground(App.MainHwnd));
            UpdateStatus();
            FocusLastQuickResume(); // back on Home: your last game first, Resume selected
            Focus(FocusState.Programmatic);
            _ = LibraryService.RefreshAsync(); // pick up anything installed or played meanwhile
            _ = AnnounceUpdateAsync();
            ShowWelcomeTourIfNeeded();
            DispatcherQueue.TryEnqueue(OfferArtworkRefresh);
            // The checks need different states, and share one ask per session: never two panels at once.
            _ = CheckArmouryCrateAsync();
            _ = CheckGHelperControllerModeAsync();
            _ = CheckUnfinishedSwitchAsync();
        }

        private Version? _updateAnnounced;
        private bool _updating;
        private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _updateTimer;

        /// <summary>The name at the top of Home: your own (Settings → Accounts) or the Windows account name.</summary>
        private void ApplyProfileName()
        {
            var user = SettingsStore.Data.ProfileName ?? Environment.UserName;
            UserText.Text = user;
            AvatarText.Text = user.Length > 0 ? user[..1].ToUpperInvariant() : "?";
        }

        /// <summary>The dot on Settings while a new version is out (unless update messages are off).</summary>
        private void UpdateUpdateDot() =>
            UpdateDot.Visibility = SettingsStore.Data.UpdateNotify && UpdateCheck.Status == UpdateCheck.State.Available ? Visibility.Visible : Visibility.Collapsed;

        /// <summary>
        /// Checks for a new version (GitHub is asked at most every 6 hours). Automatic updates install it when it's a
        /// good moment; otherwise each new version is mentioned once, and the dot on Settings stays until it's installed.
        /// </summary>
        private async Task AnnounceUpdateAsync()
        {
            var state = await UpdateCheck.CheckAsync();
            UpdateUpdateDot();
            ActiveSettings?.Refresh();
            if (state != UpdateCheck.State.Available || _updating || UpdateCheck.AvailableRelease is not { } release) return;
            if (SettingsStore.Data.AutoUpdate && GoodMomentToUpdate())
            {
                DebugLogger.Log($"[Update] installing {release.Version} automatically");
                ShowToast(L10n.Format("UpdatingScarlettTo0", release.Version), spinner: true, ms: 8000);
                InstallUpdate(release);
                return;
            }
            if (!SettingsStore.Data.UpdateNotify || _updateAnnounced == release.Version) return;
            _updateAnnounced = release.Version;
            ShowToast(SettingsStore.Data.AutoUpdate
                ? L10n.Format("UpdateAvailableInstallsOnHome", release.Version)
                : L10n.Format("UpdateAvailableInSettings", release.Version), ms: 6000);
        }

        /// <summary>Automatic updates close Scarlett: only on Home, with nothing open and no game running.</summary>
        private bool GoodMomentToUpdate() =>
            LauncherIsActive && _tab == Tab.Home && _panels.Count == 0 && !_pageOpen
            && !QuickResume.HasSuspendedGames && PowerService.ForegroundGame == null;

        private async void CheckForUpdate()
        {
            if (_updating) return;
            var settings = ActiveSettings;
            if (UpdateCheck.AvailableRelease is not { } release)
            {
                _updating = true;
                ShowToast(L10n.Get("CheckingForUpdates"), spinner: true, ms: 15000);
                var result = await UpdateCheck.CheckAsync(force: true);
                _updating = false;
                settings?.Refresh();
                if (UpdateCheck.AvailableRelease is not { } found)
                {
                    ShowToast(result switch
                    {
                        UpdateCheck.State.Preview => UpdateCheck.StatusText,
                        UpdateCheck.State.UpToDate => L10n.Get("ScarlettIsUpToDate"),
                        UpdateCheck.State.MissingInstaller => L10n.Get("NoVerifiedInstallerForThisDevice"),
                        _ => L10n.Get("CouldntCheckGitHubForUpdates"),
                    });
                    return;
                }
                release = found;
                ShowToast(L10n.Format("Scarlett0IsAvailable", release.Version));
            }

            if (settings != null && settings == ActiveSettings)
                Confirm(PanelSide.Full, L10n.Format("InstallScarlett0ScarlettWillClose", release.Version),
                    L10n.Get("DownloadAndInstall"), () => InstallUpdate(release));
        }

        private async void InstallUpdate(UpdateCheck.Release release)
        {
            if (_updating) return;
            _updating = true;
            ShowToast(L10n.Format("DownloadingScarlett0", release.Version), spinner: true, ms: 900000);
            try
            {
                await UpdateCheck.InstallAsync(release);
                ShowToast(L10n.Get("ScarlettSetupIsOpenFinishTheUpdateThere"), ms: 6000);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Update] setup failed: {ex}");
                ShowToast(L10n.Get("CouldnStartUpdateSelectUpdatesTry"), ms: 6000);
            }
            finally { _updating = false; }
        }

        public void Deactivate()
        {
            if (HomeMenuOpen) HideGameMenu();
            _shellActive = false;
            RefreshPresentation();
            CloseAllPanels();
            HideWelcomeTour();
        }

        internal void SetLauncherForeground(bool foreground)
        {
            if (foreground != _launcherForeground) DebugLogger.Log($"[Shell] in front: {foreground}");
            // Another app took the screen from the menu over Home: it closes, so it isn't still open when Scarlett is
            // next in front, or counted as a menu while a game has the screen.
            if (!foreground && _launcherForeground && HomeMenuOpen) HideGameMenu();
            _launcherForeground = foreground;
            RefreshPresentation();
        }

        private void RefreshPresentation()
        {
            bool launcher = LauncherIsActive;
            if (launcher && !_clock.IsEnabled) { UpdateStatus(); _clock.Start(); }
            else if (!launcher) _clock.Stop();
            if (TourActive && _tourTimer != null)
            {
                if (launcher && !_tourTimer.IsEnabled) _tourTimer.Start();
                else if (!launcher) { _tourTimer.Stop(); _tourSkipSince = null; }
            }

            // The loading screen is up while something else (the game, Xbox's launch screen, a launcher) has the focus:
            // only the controller's raw reports reach Scarlett then, so B (cancel) and Y (show the window) still work.
            bool loadingOverGame = _loadingPageIndex >= 0 && !GameSession.IsForeground(_loadingWindow);
            bool menuOverGame = _menuOpen && !_menuInShell && MenuOwnsFocus;
            _input.UseBackgroundController(_shellActive && (loadingOverGame || menuOverGame));
            if (_shellActive && (launcher || loadingOverGame || menuOverGame)) _input.Start();
            else _input.Stop();

            // The menu over Home leaves Home showing behind it, dimmed, as a panel does.
            bool browse = launcher && !_pageOpen && (!_menuOpen || _menuHome) && !_mediaOpen;
            // While Scarlett is in front, a tab's artwork stays decoded when you switch away; it's released when a game
            // (or anything else) takes the screen.
            LibGrid.SetActive(browse && _tab == Tab.Library && !InDownloads, keepArtwork: launcher);
            GpShelves.SetActive(browse && _tab == Tab.GamePass && GpShelves.Visibility == Visibility.Visible, keepArtwork: launcher);
            GpSearchResults.SetActive(browse && _tab == Tab.GamePass && GpSearchResults.Visibility == Visibility.Visible, keepArtwork: launcher);
            StoreShelves.SetActive(browse && _tab == Tab.Store, keepArtwork: launcher);
            if (browse && _tab == Tab.Library && _libraryDirty) BuildLibrary();

            UpdateGamePassLoading();
            bool home = browse && _tab == Tab.Home;
            if (home == _homePresenting) return;
            _homePresenting = home;
            _rowSnap = true;
            if (home)
            {
                RefreshQuickResumeUi();
                if (_homeDirty) RebuildHome();
                UpdateHero();
                RefreshStripRing();
                LayoutHomeRow();
            }
            else
            {
                StopHomeRowMotion();
                _heroKey = null;
                _heroRequest++;
                ShowHeroClip(null);
                _qrClipPlayer?.Stop();
            }
        }

        private void ApplySettings()
        {
            ElementSoundPlayer.State = SettingsStore.Data.Sounds ? ElementSoundPlayerState.On : ElementSoundPlayerState.Off;
            UpdateStatus();
        }

        // ── Input ───────────────────────────────────────────────────────

        private void OnPad(PadButton b)
        {
            if (Services.Sleep.SleepCoordinator.Active) { Services.Sleep.SleepCoordinator.OnPadButton(b); return; }
            // The press that keeps the device awake (Sleep when idle's notice) does nothing else.
            if (Services.Sleep.IdleSleep.TakesPadPress()) return;
            // A device control switch is running (or showing why it failed): nothing behind its window can be driven.
            if (_switchWindow != null) { _switchWindow.Handle(b); return; }
            if (HandleWelcomeTour(b)) return;
            if (_panels.Count > 0) { PanelInput(b); return; }
            if (_menuOpen) { GameMenuInput(b); return; }
            if (_mediaOpen) { MediaInput(b); return; }
            if (_pageOpen) { GamePageInput(b); return; }
            if (CatalogSearchInput(b)) return;
            switch (b)
            {
                case PadButton.LB: SwitchTab(-1); return;
                case PadButton.RB: SwitchTab(+1); return;
                case PadButton.Menu: OpenOptions(); return;
                case PadButton.View: ToggleHomeMenu(); return;
            }
            if (_zone != Zone.Content && ZoneInput(b)) return;
            _surfaces.Route(b);
        }

        private void OnKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (DevPreview.Active && e.Key is VirtualKey.F1 or VirtualKey.F2 or VirtualKey.F3 or VirtualKey.F4)
            {
                // Device preview: F1 is Legion L (the Library button), F2 is Legion R (the menu button); F3 holds the
                // Library / Armoury Crate button, F4 the Command Center button.
                if (e.Key == VirtualKey.F3) AllyButtons.Simulate(AllyButtons.LegacyAcPress, held: true);
                else if (e.Key == VirtualKey.F4) AllyButtons.Simulate(AllyButtons.CommandCenterPress, held: true);
                else AllyButtons.Simulate(e.Key == VirtualKey.F1 ? AllyButtons.LibraryPress : AllyButtons.CommandCenterPress);
                e.Handled = true;
                return;
            }
            if (e.OriginalSource is TextBox or PasswordBox) return; // typing in a text field
            if (e.Handled) return;
            var b = PadKeyboard.ButtonFor(e.Key);
            if (b != null)
            {
                OnPad(b.Value);
                e.Handled = true;
            }
        }

        private void SwitchTab(int delta)
        {
            int index = (int)_tab;
            do { index = (index + delta + TabNames.Length) % TabNames.Length; }
            while (!IsTabVisible((Tab)index));
            ShowTab((Tab)index);
            UiSound.Play(ElementSoundKind.MoveNext);
        }

        private static bool IsTabVisible(Tab tab) => tab switch
        {
            Tab.GamePass => !SettingsStore.Data.HideGamePass,
            Tab.Store => !SettingsStore.Data.HideStore,
            Tab.Friends => !SettingsStore.Data.HideFriends,
            _ => true,
        };

        private void ApplyVisibleTabs()
        {
            for (int i = 0; i < _tabLabels.Count; i++)
                _tabLabels[i].Visibility = IsTabVisible((Tab)i) ? Visibility.Visible : Visibility.Collapsed;
            if (!IsTabVisible(_tab)) ShowTab(Tab.Home);
        }

        internal void ApplyOnboardingPreferences(bool epicLinked)
        {
            ApplyVisibleTabs();
            QrStrip.Tag = null;
            _qrMembers = null;
            RefreshQuickResumeUi();
            Rebuild();
            _friendsFeed.RefreshSoon();
            if (epicLinked)
            {
                _epicSignedIn = true;
                _ = LoadOwnedAsync(force: true);
            }
        }

        private void ShowTab(Tab tab)
        {
            if (!IsTabVisible(tab)) return;
            if (_tab != tab) ResetSearchCursor();
            int to = (int)tab;
            _tab = tab;
            _surfaces.SetBase(SurfaceOf(tab));
            _zone = Zone.Content;
            // A tab's view stays laid out once it has been shown (transparent and not hit-testable while another tab is
            // up). Collapsing it after the slide meant every switch laid the whole tab out again in one frame:
            // 100+ ms with Game Pass's and the Store's shelves at low power.
            for (int i = 0; i < _views.Length; i++)
            {
                bool on = i == to;
                if (on) _views[i].Visibility = Visibility.Visible;
                _views[i].Opacity = on ? 1 : 0;
                _views[i].IsHitTestVisible = on;
                // Tabs sit side by side: views to the left of the current one slide left, to the right slide right.
                _views[i].Translation = new Vector3(on ? 0 : (i < to ? -60 : 60), 0, 0);
            }
            HomeBackdrop.Opacity = tab == Tab.Home ? 1 : 0;
            PlainBackdrop.Opacity = tab == Tab.Home ? 0 : 1;
            RefreshStudioWallpaper();
            UpdateAmbient();
            for (int i = 0; i < _tabLabels.Count; i++)
            {
                _tabLabels[i].FontWeight = i == to ? TypeRamp.Bold : TypeRamp.Regular;
                _tabLabels[i].Opacity = i == to ? 1 : 0.6;
            }
            PlaceTabLine();
            RefreshPresentation();
            UpdateFooter();
            RefreshFocusVisuals();

            SurfaceOf(tab).Activate();
            ShowWelcomeTourIfNeeded();
            DispatcherQueue.TryEnqueue(OfferArtworkRefresh);
            LayoutHomeRow();
        }

        private void PlaceTabLine()
        {
            var text = _tabLabels[(int)_tab];
            if (!text.IsLoaded || !TabStrip.IsLoaded) return; // re-placed from TabStrip.SizeChanged once laid out
            double x;
            try { x = text.TransformToVisual(TabStrip).TransformPoint(new Point(0, 0)).X; }
            catch { return; }
            TabLine.Translation = new Vector3((float)(x + text.ActualWidth / 2 - TabLine.Width / 2), 0, 0);
        }

        private string? _footerKey;

        private void UpdateFooter()
        {
            var hints = new List<(string, string)>();
            if (_zone == Zone.Content && CursorOnSearch)
            {
                hints.Add(SearchEditing ? ("A", L10n.Get("Done")) : ("A", L10n.Get("Type")));
                hints.Add(("B", L10n.Get("BackToGames")));
            }
            else SurfaceOf(_tab).AddHints(hints);
            hints.Add(("≡", L10n.Get("Options")));
            hints.Add(("⧉", L10n.Get("System")));
            // Called on every move: rebuild (and re-lay out) the footer only when its hints change.
            var key = string.Join("\u0001", hints.Select(h => h.Item1 + "\u0002" + h.Item2));
            if (key == _footerKey) return;
            _footerKey = key;
            FooterHints.Children.Clear();
            foreach (var (g, l) in hints)
            {
                var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                sp.Children.Add(PadPanel.Glyph(g));
                sp.Children.Add(new TextBlock { Text = l, FontSize = TypeRamp.BodySmall, Foreground = new SolidColorBrush(Palette.TextSecondary), VerticalAlignment = VerticalAlignment.Center });
                FooterHints.Children.Add(sp);
            }
        }

        private void AddHomeHints(List<(string, string)> hints)
        {
            if (_zone == Zone.Strip) { hints.Add(("A", PlayLabel.Text)); hints.Add(("Y", L10n.Get("CloseGame"))); return; }
            hints.Add(("A", _homeIndex < _recent.Count ? PlayLabel.Text : "Open"));
            if (_homeIndex < _recent.Count && RunState(_recent[_homeIndex]) != GameRunState.Closed) hints.Add(("Y", L10n.Get("CloseGame")));
        }

        private void AddLibraryHints(List<(string, string)> hints)
        {
            if (InDownloads)
            {
                hints.Add(("A", L10n.Get("PauseResume"))); hints.Add(("X", L10n.Get("Cancel")));
                hints.Add(("Y", FocusedJob is { } focusedJob && NeedsSpace(focusedJob) ? L10n.Get("FreeUpSpace") : L10n.Get("MoveUp")));
                hints.Add(("B", L10n.Get("Home")));
                return;
            }
            hints.Add(("A", L10n.Get(InAchievements ? "Select" : "Play")));
            if (LibraryHasSort) hints.Add(("X", L10n.Get("SortAndFilter")));
            hints.Add(("Y", L10n.Get("Search"))); hints.Add(("B", L10n.Get(LibrarySearch.Query.Length > 0 ? "ClearSearch" : "Home")));
        }

        private void AddGamePassHints(List<(string, string)> hints)
        {
            hints.Add(("A", L10n.Get("PlayInstall"))); hints.Add(("X", L10n.Get("AllGames"))); hints.Add(("Y", L10n.Get("Search")));
            hints.Add(("B", L10n.Get(GamePassSearch.Query.Length > 0 ? "ClearSearch" : "Home")));
        }

        private void AddStoreHints(List<(string, string)> hints)
        {
            hints.Add(("A", L10n.Get("Open"))); hints.Add(("Y", L10n.Get("Search"))); hints.Add(("B", L10n.Get("Home")));
        }

        private void PrevTab_Tapped(object sender, TappedRoutedEventArgs e) => SwitchTab(-1);
        private void NextTab_Tapped(object sender, TappedRoutedEventArgs e) => SwitchTab(+1);
        private void OptionsButton_Tapped(object sender, TappedRoutedEventArgs e) => OpenOptions();
        private void PlayButton_Tapped(object sender, TappedRoutedEventArgs e) => HomeInput(PadButton.A);
        private void Settings_Tapped(object sender, TappedRoutedEventArgs e) => OpenSettings();
        private void Power_Tapped(object sender, TappedRoutedEventArgs e) => OpenHomeMenu();
        private void Scrim_Tapped(object sender, TappedRoutedEventArgs e) => CloseAllPanels();
        private void GpAllGames_Tapped(object sender, TappedRoutedEventArgs e) => OpenGamePassGrid(L10n.Get("AllGames"), _gamePass);
        private void DownloadIndicator_Tapped(object sender, TappedRoutedEventArgs e) { CloseAllPanels(); CloseLaunch(); ShowDownloads(); }

        // ── Data → UI ───────────────────────────────────────────────────

        private void Rebuild()
        {
            try { RebuildCore(); }
            catch (Exception ex) { DebugLogger.Log($"[CRASH/rebuild] {ex}"); }
        }

        private void RebuildCore()
        {
            _homeDirty = true;
            _entries = null;
            if (_homePresenting) RebuildHome();
            BuildLibrary();
            UpdateFooter();
            if (_pageOpen && LauncherIsActive) RefreshGamePage();
        }

        private void RebuildHome()
        {
            _homeDirty = false;
            var focusedKey = _homeIndex < _recent.Count ? _recent[_homeIndex].Key : null;
            var quick = QuickResumeGames();
            var inQuickResume = quick.Select(x => x.Key).ToHashSet();
            var rest = LibraryService.Recent.Where(x => !inQuickResume.Contains(x.Key)).Take(Math.Clamp(Appearance.Studio?.RecentCount ?? SettingsStore.Data.RecentCount, 3, 30));
            // Layout "row": Quick Resume games lead the row as their own group. Layout "strip": they're in the strip.
            _qrInRow = RowLayout ? quick.Count : 0;
            _recent = (RowLayout ? quick.Concat(rest) : rest).ToList();
            int idx = focusedKey == null ? -1 : _recent.FindIndex(g => g.Key == focusedKey);
            _homeIndex = idx >= 0 ? idx : 0;
            BuildRecentRow();
        }

        // ── Home ────────────────────────────────────────────────────────

        private void BuildRecentRow()
        {
            if (!_homePresenting) { _homeDirty = true; return; }
            _homeTheme = HomeTheme.FromId(Appearance.Studio?.HomeTiles ?? SettingsStore.Data.HomeTileStyle);
            foreach (var t in _tiles) RowCanvas.Children.Remove(t.Root);
            _tiles.Clear();
            EmptyText.Visibility = _recent.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            for (int gi = 0; gi < _recent.Count; gi++)
            {
                var game = _recent[gi];
                var surface = new SolidColorBrush(Palette.ArtPlaceholder);
                var root = new Grid
                {
                    CornerRadius = new CornerRadius(Shape.RadiusMedium),
                    Background = surface,
                    Children =
                    {
                        new TextBlock { Text = game.Name, FontSize = TypeRamp.BodySmall, FontWeight = TypeRamp.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10), VerticalAlignment = VerticalAlignment.Bottom },
                    }
                };
                var tile = AddTile(root, game);
                if (CartridgeFor(game) is { } cartridge)
                {
                    // The cartridge or case is the tile: no rectangle behind it, no change of art when focused.
                    tile.Cartridge = cartridge;
                    tile.Ring = new CartridgeRing();
                    root.Background = null;
                    root.CornerRadius = new CornerRadius(0);
                    root.Children.Clear();
                    var drawing = new Image { Stretch = Stretch.Uniform };
                    root.Children.Add(tile.Ring.Element);
                    root.Children.Add(drawing);
                    _ = LoadCartridgeAsync(game, src => drawing.Source = src);
                    if (gi < _qrInRow) root.Children.Add(RunBadge(game));
                    continue;
                }
                if (_homeTheme.RestingArt == ArtKind.Square)
                {
                    var square = new Grid();
                    root.Children.Add(square);
                    _ = LoadSquareArtAsync(game, square, _homeTheme.FocusedArt == ArtKind.Square ? surface : null, !SettingsStore.Data.HideHomeGameLogos);
                }
                else if (_homeTheme.RestingArt == ArtKind.Cover)
                {
                    var cover = new Image { Stretch = game.Source == GameSource.Xbox ? Stretch.UniformToFill : Stretch.Uniform };
                    var portrait = new Grid { Children = { cover } };
                    cover.ImageOpened += (_, _) => portrait.Background = surface;
                    root.Children.Add(portrait);
                    _ = LoadArtAsync(game, ArtKind.Cover, 460, src => cover.Source = src, fallback: ArtKind.Landscape);
                }
                if (_homeTheme.FocusedArt == ArtKind.Landscape)
                {
                    var art = new Image { Stretch = Stretch.UniformToFill };
                    var wide = new Grid { Children = { art } };
                    if (_homeTheme.RestingArt != ArtKind.Landscape)
                    {
                        wide.Opacity = 0;
                        tile.Wide = wide;
                    }
                    art.ImageOpened += (_, _) => wide.Background = surface;
                    root.Children.Add(wide);
                    _ = LoadArtAsync(game, ArtKind.Landscape, 760, src => art.Source = src);
                }
                if (gi < _qrInRow) root.Children.Add(RunBadge(game));
            }

            var libRoot = new Grid
            {
                CornerRadius = new CornerRadius(Shape.RadiusMedium),
                Background = new SolidColorBrush(Palette.LightAt(Theming.Opacity.Fill)),
                Children =
                {
                    new StackPanel
                    {
                        Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                        Children =
                        {
                            new FontIcon { Glyph = "", FontSize = TypeRamp.TitleLarge },
                            new TextBlock { Text = L10n.Get("FullLibrary"), FontSize = TypeRamp.BodySmall, FontWeight = TypeRamp.SemiBold },
                        }
                    }
                }
            };
            AddTile(libRoot, null);
            UpdateGroupDecor();
            _rowSnap = true;
            UpdateHero();
            LayoutHomeRow();
        }

        private HomeTile AddTile(Grid root, Game? game)
        {
            var tile = new HomeTile { Root = root, Motion = new HomeRowMotion(root) };
            int index = _tiles.Count;
            root.Tapped += (_, _) =>
            {
                // The library tile opens right away; game tiles select first, then launch on a second tap.
                if (game == null) { _homeIndex = index; ShowTab(Tab.Library); }
                else if (_homeIndex == index) HomeInput(PadButton.A);
                else { _homeIndex = index; OnHomeFocusChanged(); }
            };
            _tiles.Add(tile);
            RowCanvas.Children.Add(root);
            return tile;
        }

        /// <summary>
        /// Use square artwork when available. The expanding theme can also compose a square with the game's background
        /// and logo. The fixed square theme fits the whole image inside the tile.
        /// </summary>
        private async Task LoadSquareArtAsync(Game g, Grid host, Brush? fitBackground = null, bool showLogo = true)
        {
            bool fit = fitBackground != null;
            try
            {
                var square = await ArtworkService.GetAsync(g, ArtKind.Square);
                string? background = square ?? await ArtworkService.GetAsync(g, ArtKind.Hero) ?? await ArtworkService.GetAsync(g, ArtKind.Landscape);
                string? logo = square == null && !fit && showLogo ? await ArtworkService.GetAsync(g, ArtKind.Logo) : null;
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (background == null) return;
                    var art = new Image
                    {
                        Stretch = fit && g.Source != GameSource.Xbox ? Stretch.Uniform : Stretch.UniformToFill,
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    };
                    if (fit) art.ImageOpened += (_, _) => host.Background = fitBackground;
                    art.Source = new BitmapImage { UriSource = new Uri(background), DecodePixelWidth = square == null ? 640 : fit ? 480 : 320 };
                    host.Children.Add(art);
                    if (square != null || logo == null) return;
                    // Darken the background a little so the logo reads on bright art.
                    host.Children.Add(new Border
                    {
                        Background = new LinearGradientBrush
                        {
                            StartPoint = new Windows.Foundation.Point(0.5, 0), EndPoint = new Windows.Foundation.Point(0.5, 1),
                            GradientStops =
                            {
                                new GradientStop { Color = Palette.ShadeAt(0x30), Offset = 0 },
                                new GradientStop { Color = Palette.ShadeAt(0x80), Offset = 1 },
                            },
                        },
                    });
                    host.Children.Add(new Image
                    {
                        Stretch = Stretch.Uniform, Margin = new Thickness(14), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                        Source = new BitmapImage { UriSource = new Uri(logo), DecodePixelWidth = 320 },
                    });
                });
            }
            catch (Exception ex) { DebugLogger.Log($"[Shell] square art failed for {g.Key}: {ex.Message}"); }
        }

        private void OnHomeFocusChanged()
        {
            _touchScrolling = false;
            UiSound.Play(ElementSoundKind.Focus);
            UpdateHero();
            UpdateFooter();
            LayoutHomeRow();
        }

        private void UpdateHero()
        {
            if (!_homePresenting) return;
            bool onGame = HeroGame != null;
            HeroSourcePill.Visibility = SettingsStore.Data.MinimalHomeUi ? Visibility.Collapsed : Visibility.Visible;
            PlayLabel.Text = onGame ? L10n.Get("Play") : L10n.Get("OpenLibrary");
            PlayButton.Background = new SolidColorBrush(Palette.ButtonPrimary);
            OptionsButton.Visibility = onGame ? Visibility.Visible : Visibility.Collapsed;
            if (!onGame)
            {
                _heroKey = null;
                _heroRequest++;
                ShowHeroClip(null);
                HeroSource.Text = L10n.Get("Library");
                HeroTitle.Text = L10n.Get("AllYourGames");
                HeroTitle.Visibility = Visibility.Visible;
                HeroLogo.Opacity = 0;
                int stores = LibraryService.Games.Select(g => g.Source).Distinct().Count();
                HeroMeta.Text = L10n.Format("Text0Games1Apps2Sources", LibraryService.Games.Count, LibraryService.Apps.Count, stores);
                HeroFriendActivity.Visibility = Visibility.Collapsed;
                SetHero(null);
                return;
            }
            var g = HeroGame!;
            UpdatePlayButton();
            UpdateHeroMeta();
            if (_heroKey == g.Key) return;
            _heroKey = g.Key;
            ShowHeroClip(null);
            HeroSource.Text = L10n.SourceLabel(g);
            HeroTitle.Text = g.Name;
            HeroTitle.Visibility = Visibility.Visible;
            HeroLogo.Opacity = 0;
            _ = SetHeroForAsync(g, ++_heroRequest);
        }

        private void UpdateHeroMeta()
        {
            if (HeroGame is not Game g) return;
            var text = RunState(g) switch
            {
                GameRunState.Suspended => L10n.Get("SuspendedResumesRightWhereYouLeftOff"),
                GameRunState.Running => L10n.Get("RunningInTheBackground") + (_pausedKey == g.Key ? L10n.Get("Paused2") : ""),
                _ => g.LastPlayed > 0 ? L10n.Get("LastPlayed2") + Ago(g.LastPlayed) : L10n.Get("NotPlayedYet"),
            };
            if (PowerService.Supported && PowerService.ScarlettControl)
            {
                text += L10n.Get("PowerColon") + PowerService.Describe(PowerService.EffectiveWatts(g, PowerService.Source)) + " " + PowerService.SourceName(PowerService.Source);
            }
            var activity = _friendsFeed.Activity(g.MatchName);
            HeroFriendActivity.Text = activity ?? "";
            HeroFriendActivity.Visibility = activity == null ? Visibility.Collapsed : Visibility.Visible;
            HeroMeta.Text = text;
            ShowHeroStats(g);
        }

        /// <summary>
        /// Time played and achievement progress for the selected game, as pills beside Play and Options: time played, and
        /// unlocked out of total with a progress bar. Off in Settings → Home → Time played and achievements.
        /// </summary>
        private Border? _playedPill, _achPill, _achFill;
        private TextBlock? _playedText, _achText;
        private string? _achTip;
        private int _statsRequest;

        private void ShowHeroStats(Game g)
        {
            int request = ++_statsRequest;
            if (SettingsStore.Data.HidePlayStats || g.IsApp) { HeroStats.Visibility = Visibility.Collapsed; return; }
            // The pills are made once and updated in place: rebuilding them on every move along the row cost frames.
            if (_playedPill == null)
            {
                _playedPill = StatPill("\uE916", "", out _playedText);
                var bar = new Grid { Width = 72, Height = 4, VerticalAlignment = VerticalAlignment.Center };
                bar.Children.Add(new Border { CornerRadius = Shape.PillCorner(bar.Height), Background = new SolidColorBrush(Palette.LightAt(Theming.Opacity.Stronger)) });
                bar.Children.Add(_achFill = new Border
                {
                    CornerRadius = Shape.PillCorner(bar.Height), HorizontalAlignment = HorizontalAlignment.Left, Width = 0,
                    Background = new SolidColorBrush(Palette.Callout),
                });
                _achPill = StatPill("\uE734", "", out _achText, bar);
                HeroStats.Children.Add(_playedPill);
                HeroStats.Children.Add(_achPill);
            }
            var played = PlayStats.Describe(g);
            if (played != null && _playedText!.Text != played) _playedText.Text = played;
            _playedPill.Visibility = played != null ? Visibility.Visible : Visibility.Collapsed;

            // Steam's achievement files are read on a pool thread; what's already known shows straight away.
            var (known, fresh, list) = PlayStats.CachedAchievements(g);
            if (known) ShowAchievements(list);
            else ShowAchievements(null);
            if (!fresh)
                _ = Task.Run(() => PlayStats.Achievements(g)).ContinueWith(t => DispatcherQueue.TryEnqueue(() =>
                {
                    if (request == _statsRequest && t.Status == TaskStatus.RanToCompletion) ShowAchievements(t.Result);
                }), TaskScheduler.Default);
        }

        private void ShowAchievements(List<Achievement>? all)
        {
            if (_achPill == null) return;
            if (all is { Count: > 0 })
            {
                int got = all.Count(a => a.Unlocked);
                var text = L10n.Format("AchievementsCount", got, all.Count);
                if (_achText!.Text != text) _achText.Text = text;
                _achFill!.Width = 72.0 * got / all.Count;
                var latest = all.Where(a => a.Unlocked && a.UnlockedAt != null).MaxBy(a => a.UnlockedAt);
                var tip = latest == null ? null : L10n.Format("LatestAchievement", latest.Name, Ago(latest.UnlockedAt!.Value.ToUnixTimeSeconds()));
                if (tip != _achTip) { _achTip = tip; ToolTipService.SetToolTip(_achPill, tip); }
                _achPill.Visibility = Visibility.Visible;
            }
            else _achPill.Visibility = Visibility.Collapsed;
            HeroStats.Visibility = _playedPill!.Visibility == Visibility.Visible || _achPill.Visibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
        }

        private static Border StatPill(string glyph, string text, out TextBlock label, UIElement? extra = null)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(new FontIcon { Glyph = glyph, FontSize = TypeRamp.BodySmall, Foreground = new SolidColorBrush(Palette.Callout) });
            row.Children.Add(label = new TextBlock { Text = text, FontSize = TypeRamp.BodySmall, FontWeight = TypeRamp.SemiBold, VerticalAlignment = VerticalAlignment.Center,
                MaxWidth = 280, TextTrimming = TextTrimming.CharacterEllipsis });
            if (extra != null) row.Children.Add(extra);
            return new Border { CornerRadius = Shape.PillCorner(32), Background = new SolidColorBrush(Palette.ShadeAt(Theming.Opacity.Pill)), Padding = new Thickness(12, 0, 12, 0), Height = 32, Child = row };
        }

        private Border? _heroClip, _heroFrost;
        /// <summary>How much of the frosted (blurred) layer covers the clip: 0 = sharp, 1 = fully frosted.</summary>
        private static double HeroFrostAmount => Effects.HeroFrost;
        private SheetPlayer? _heroPlayer;

        /// <summary>A suspended game on Home: the background plays its clip (looping) over the still.</summary>
        private void ShowHeroClip(ClipSheet? sheet)
        {
            if (sheet == null)
            {
                _heroPlayer?.Stop();
                if (_heroClip != null) _heroClip.Opacity = 0;
                if (_heroFrost != null) _heroFrost.Opacity = 0;
                return;
            }
            if (_heroClip == null)
            {
                _heroClip = new Border { Opacity = 0, IsHitTestVisible = false, OpacityTransition = new ScalarTransition { Duration = Motion.Normal } };
                HeroHost.Children.Insert(HeroHost.Children.IndexOf(HeroB) + 1, _heroClip);
                // Frosted glass over the clip: the motion shows through, the low resolution doesn't.
                _heroFrost = new Border
                {
                    Opacity = 0, IsHitTestVisible = false, OpacityTransition = new ScalarTransition { Duration = Motion.Normal },
                    Background = new AcrylicBrush
                    {
                        TintColor = Palette.Background, TintOpacity = 0.1, TintLuminosityOpacity = 0.2,
                        FallbackColor = Palette.Alpha(Palette.Background, 0xB0),
                    },
                };
                HeroHost.Children.Insert(HeroHost.Children.IndexOf(_heroClip) + 1, _heroFrost);
            }
            var brush = sheet.CreateBrush();
            _heroClip.Background = brush;
            _heroClip.Opacity = 1;
            if (_heroFrost != null) _heroFrost.Opacity = HeroFrostAmount;
            (_heroPlayer ??= new SheetPlayer(DispatcherQueue)).Stop();
            _heroPlayer.Play(_heroClip, brush, sheet, loop: false);
        }

        private long _heroChangedAt;

        private async Task SetHeroForAsync(Game g, int request)
        {
            // Holding a direction moves along the row every ~95 ms: decoding a full-screen background (and its logo) for
            // each game passed over cost frames. While moving that fast, only the game you stop on loads its art.
            long now = Environment.TickCount64;
            bool quick = now - _heroChangedAt < 200;
            _heroChangedAt = now;
            if (quick)
            {
                await Task.Delay(130);
                if (request != _heroRequest) return;
            }
            var entry = QuickResume.Games.FirstOrDefault(x => x.Key == g.Key);
            var data = SettingsStore.Data;
            var sheet = data.ClipsOnHome && data.QuickResumeFrameHero && entry?.Clip != null ? await ClipSheet.LoadAsync(entry.Clip) : null;
            if (request != _heroRequest) return;
            ShowHeroClip(sheet);
            var frame = SettingsStore.Data.QuickResumeFrameHero ? QuickResume.Games.FirstOrDefault(x => x.Key == g.Key)?.HeroFrame : null;
            // Finding the files (disk checks, maybe a download) happens on a pool thread, not in the input handler.
            var path = await Task.Run(async () => frame != null && System.IO.File.Exists(frame) ? frame
                     : await ArtworkService.GetAsync(g, ArtKind.Hero) ?? await ArtworkService.GetAsync(g, ArtKind.Landscape));
            if (request != _heroRequest) return;
            SetHero(path);

            if (data.HideHomeGameLogos) return;
            var logo = await Task.Run(() => ArtworkService.GetAsync(g, ArtKind.Logo));
            if (request != _heroRequest || logo == null) return;
            try
            {
                HeroLogo.Source = new BitmapImage { UriSource = new Uri(logo), DecodePixelHeight = 240 };
                HeroLogo.Opacity = 1;
                HeroTitle.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex) { DebugLogger.Log($"[Shell] logo load failed: {ex.Message}"); }
        }

        private void SetHero(string? path)
        {
            if (path == _heroPath) return;
            _heroPath = path;
            var front = _heroOnA ? HeroB : HeroA;
            var back = _heroOnA ? HeroA : HeroB;
            _heroOnA = !_heroOnA;
            if (path != null)
                front.Source = new BitmapImage { UriSource = new Uri(path), DecodePixelWidth = 1920 };
            front.Opacity = path != null ? 1 : 0;
            back.Opacity = 0;
        }

        private void HomeInput(PadButton b)
        {
            int last = _recent.Count; // the "Full library" tile
            switch (b)
            {
                case PadButton.Left when _homeIndex > 0:
                    _homeIndex--; OnHomeFocusChanged(); break;
                case PadButton.Right when _homeIndex < last:
                    _homeIndex++; OnHomeFocusChanged(); break;
                case PadButton.A when _homeIndex < _recent.Count:
                    _ = PlayByStateAsync(_recent[_homeIndex]); break;
                case PadButton.A:
                    ShowTab(Tab.Library); break;
                case PadButton.Y when _homeIndex < _recent.Count:
                    CloseGameWithWarning(_recent[_homeIndex]); break;
                case PadButton.Up when StripVisible && !DockLayout:
                    SetZone(Zone.Strip, _qrIndex); break;
                case PadButton.Up:
                    SetZone(_homeIndex < _recent.Count ? Zone.Hero : Zone.Header, _homeIndex < _recent.Count ? 0 : HeaderItems().Count - 1); break;
            }
        }

        // ── Home row layout and compositor motion ────────────────────────────

        private double RowViewport => Math.Max(0, RowHost.ActualWidth - RowLeft * 2);

        private (double Width, double Height) TileSize(bool focused, double viewport)
        {
            var art = focused ? _homeTheme.FocusedArt : _homeTheme.RestingArt;
            double ratio = ArtworkService.TileAspect(art);
            double height = focused ? FocusH : art switch
            {
                ArtKind.Square => TileSquare,
                ArtKind.Cover => PortraitTileH,
                _ => WideTileH,
            };
            if (viewport > 0) height = Math.Min(height, viewport / ratio);
            return (height * ratio, height);
        }

        /// <summary>
        /// A tile's size at rest or focused. A cartridge keeps its own shape: it fits the height of the tiles around it,
        /// and may be somewhat wider than a square.
        /// </summary>
        private (double Width, double Height) TileSize(HomeTile tile, bool focused)
        {
            var size = focused ? _expandedTile : _compactTile;
            if (tile.Cartridge == null) return size;
            return focused
                ? tile.Cartridge.Fit(_expandedTile.Height * 1.5, _expandedTile.Height - CartridgeLift * 2)
                : tile.Cartridge.Fit(Math.Max(_compactTile.Width, _compactTile.Height * 1.25), _compactTile.Height);
        }

        /// <summary>How far a cartridge sits above the row's baseline, so its ring and shadow stay inside the row.</summary>
        private static double CartridgeLift => Metrics.HomeRow.CartridgeLift;

        private void UpdateRowRing()
        {
            bool cartridge = _homeIndex < _tiles.Count && _tiles[_homeIndex].Cartridge != null;
            double opacity = _zone == Zone.Content && !CursorOnSearch && !cartridge ? 1 : 0;
            if (RowRing.Opacity != opacity) RowRing.Opacity = opacity;
        }

        private void LayoutHomeRow()
        {
            double viewport = RowViewport;
            if (!_homePresenting || _tiles.Count == 0 || viewport <= 0) return;
            _compactTile = TileSize(focused: false, viewport);
            _expandedTile = TileSize(focused: true, viewport);
            UpdateRowRing();

            bool grouped = _qrInRow > 0;
            double right = 0, focusLeft = 0, focusWidth = 0;
            for (int i = 0; i < _tiles.Count; i++)
            {
                var tile = _tiles[i];
                tile.Compact = TileSize(tile, focused: false);
                tile.Expanded = TileSize(tile, focused: true);
                if (grouped && i == _qrInRow) right += GroupGap;
                double width = i == _homeIndex && _zone == Zone.Content ? tile.Expanded.Width : tile.Compact.Width;
                if (i == _homeIndex) { focusLeft = right; focusWidth = width; }
                right += width + TileGap;
            }
            double rowWidth = right - TileGap;
            _rowMaxScroll = Math.Max(0, rowWidth - viewport);
            if (!_touchScrolling)
                _scrollTarget = Math.Max(Math.Min(_scrollTarget, focusLeft), focusLeft + focusWidth - viewport);
            _scrollTarget = Math.Clamp(_scrollTarget, 0, _rowMaxScroll);

            if (_rowSnap)
            {
                _rowSnap = false;
                StopHomeRowMotion();
                DrawHomeRow(1, 1, 1);
            }
            else if (!_rowAnimating)
            {
                _rowAnimating = true;
                _rowClock.Restart();
                CompositionTarget.Rendering += OnHomeRowFrame;
            }
        }

        private void StopHomeRowMotion()
        {
            if (!_rowAnimating) return;
            CompositionTarget.Rendering -= OnHomeRowFrame;
            _rowClock.Stop();
            _rowAnimating = false;
        }

        private void OnHomeRowFrame(object? sender, object args)
        {
            double dt = Math.Min(0.05, _rowClock.Elapsed.TotalSeconds);
            _rowClock.Restart();
            long t = FrameProbe.Stamp();
            if (!_homePresenting || !DrawHomeRow(Ease(TileSpeed, dt), Ease(RingSpeed, dt), Ease(ScrollSpeed, dt)))
                StopHomeRowMotion();
            FrameProbe.AddWorkSince("row", t);
        }

        private static double Ease(double speed, double elapsed) => 1 - Math.Exp(-speed * elapsed);

        private static bool Approach(ref double current, double target, double amount, double epsilon = 0.3)
        {
            double distance = target - current;
            if (Math.Abs(distance) < epsilon || amount == 1) { current = target; return false; }
            current += distance * amount;
            return true;
        }

        private bool DrawHomeRow(double tileEase, double ringEase, double scrollEase)
        {
            double oldScroll = _scroll;
            bool moving = Approach(ref _scroll, _scrollTarget, scrollEase);
            if ((float)oldScroll != (float)_scroll) RowCanvas.Translation = new Vector3((float)-_scroll, 0, 0);

            double x = RowLeft, groupRight = 0, jumpLeft = 0;
            double bottom = RowHost.Height - RingPad;
            Rect focus = default;
            for (int i = 0; i < _tiles.Count; i++)
            {
                if (_qrInRow > 0 && i == _qrInRow) { x += GroupGap; jumpLeft = x; }
                var tile = _tiles[i];
                bool selected = i == _homeIndex;
                double previous = tile.FocusAmount;
                moving |= Approach(ref tile.FocusAmount, selected && _zone == Zone.Content ? 1 : 0, tileEase, epsilon: 0.001);
                double width = tile.Compact.Width + (tile.Expanded.Width - tile.Compact.Width) * tile.FocusAmount;
                double height = tile.Compact.Height + (tile.Expanded.Height - tile.Compact.Height) * tile.FocusAmount;
                double top = bottom - height;
                if (tile.Cartridge == null) tile.Motion.Place(new Rect(x, top, width, height));
                else
                {
                    // The drawing reaches past the cartridge's outline (shadow, ring): the outline is what lines up.
                    top -= CartridgeLift;
                    double over = tile.Cartridge.Overhang(width);
                    tile.Motion.Place(new Rect(x - over, top - over, width + over * 2, height + over * 2));
                    if (previous != tile.FocusAmount || tile.FocusAmount == 1)
                    {
                        tile.Ring!.Show(tile.Cartridge, width + over * 2);
                        tile.Ring.Element.Opacity = tile.FocusAmount;
                    }
                }
                // Match the crossfade to the same progress that changes the artwork's crop.
                if (tile.Wide != null && previous != tile.FocusAmount) tile.Wide.Opacity = tile.FocusAmount;
                if (selected) focus = new Rect(x - _scroll - RingPad, top - RingPad, width + RingPad * 2, height + RingPad * 2);
                if (i == _qrInRow - 1) groupRight = x + width;
                x += width + TileGap;
            }

            if (_qrInRow > 0 && _qrLabel != null && _jumpLabel != null)
            {
                double first = RowLeft - _scroll;
                double last = Math.Max(first, groupRight - _scroll - _qrLabel.ActualWidth);
                MoveLabel(_qrLabel, Math.Clamp(RowLeft, first, last));
                MoveLabel(_jumpLabel, Math.Max(RowLeft, jumpLeft - _scroll));
            }

            // The ring follows the tile's live screen position and size with its own easing.
            double rx = _rowRing.X, ry = _rowRing.Y, rw = _rowRing.Width, rh = _rowRing.Height;
            moving |= Approach(ref rx, focus.X, ringEase) | Approach(ref ry, focus.Y, ringEase)
                | Approach(ref rw, focus.Width, ringEase) | Approach(ref rh, focus.Height, ringEase);
            _rowRing = new Rect(rx, ry, rw, rh);
            (_ringMotion ??= new HomeRowMotion(RowRing)).Place(_rowRing);
            return moving;
        }

        private static void MoveLabel(UIElement label, double x)
        {
            var translation = new Vector3((float)x, 0, 0);
            if (label.Translation != translation) label.Translation = translation;
        }

        private bool _touchScrolling;

        private void RowHost_ManipulationStarted(object sender, ManipulationStartedRoutedEventArgs e)
        {
            _touchScrolling = true;
            _scrollTarget = _scroll;
        }

        private void RowHost_ManipulationDelta(object sender, ManipulationDeltaRoutedEventArgs e)
        {
            if (!_homePresenting) return;
            _touchScrolling = true;
            _scrollTarget = Math.Clamp(_scrollTarget - e.Delta.Translation.X, 0, _rowMaxScroll);
            // Touch follows the finger immediately. Any tile/ring easing continues on the next frame.
            _scroll = _scrollTarget;
            RowCanvas.Translation = new Vector3((float)-_scroll, 0, 0);
            LayoutHomeRow();
        }

        /// <summary>Go to Home or Library from outside (Game Bar buttons), to Scarlett's menu on its System tab, or to Settings → Controller on the Desktop map (desktop controls' layout card).</summary>
        public void GoTo(string? where)
        {
            if (_menuOpen)
            {
                // Over Home there is no game: a game paused earlier keeps its mark.
                if (!_menuHome) _pausedKey = _menuPaused ? _menuGame?.Key : null;
                HideGameMenu();
            }
            CloseAllPanels();
            CloseLaunch();
            if (where == "library") { if (InDownloads) { _libRailIndex = 0; _libraryDirty = true; } ShowTab(Tab.Library); }
            else if (where == "home") ShowTab(Tab.Home);
            else if (where == "system") { ShowTab(Tab.Home); OpenHomeMenu(MenuTab.System); }
            else if (where == DesktopMapPlace) { ShowTab(Tab.Home); OpenDesktopMapSettings(); }
        }

        // ── Shared ──────────────────────────────────────────────────────

        private int _toastToken;

        private async void ShowToast(string text, bool spinner = false, int ms = 3000)
        {
            int token = ++_toastToken;
            ToastText.Text = text;
            ToastSpinner.Visibility = spinner ? Visibility.Visible : Visibility.Collapsed;
            ToastSpinner.IsActive = spinner;
            Toast.Opacity = 1;
            await Task.Delay(ms);
            if (token == _toastToken) { Toast.Opacity = 0; ToastSpinner.IsActive = false; }
        }

        private async Task LoadCartridgeAsync(Game g, Action<ImageSource> apply)
        {
            void Show(string path) => DispatcherQueue.TryEnqueue(() =>
            {
                try { apply(new BitmapImage { UriSource = new Uri(path), DecodePixelWidth = 600 }); }
                catch (Exception ex) { DebugLogger.Log($"[Shell] cartridge load failed for {g.Key}: {ex.Message}"); }
            });
            // While the art downloads, the cartridge shows with the game's name on its label.
            if (await ArtworkService.CartridgeAsync(g, early: Show) is string path) Show(path);
        }

        private async Task LoadArtAsync(Game g, ArtKind kind, int decodeWidth, Action<ImageSource> apply, ArtKind? fallback = null)
        {
            var path = await ArtworkService.GetAsync(g, kind);
            if (path == null && fallback != null) path = await ArtworkService.GetAsync(g, fallback.Value);
            if (path == null) return;
            DispatcherQueue.TryEnqueue(() =>
            {
                try { apply(new BitmapImage { UriSource = new Uri(path), DecodePixelWidth = decodeWidth }); }
                catch (Exception ex) { DebugLogger.Log($"[Shell] art load failed for {g.Key}: {ex.Message}"); }
            });
        }

        private static async Task OpenUriAsync(string uri)
        {
            try { await Launcher.LaunchUriAsync(new Uri(uri)); }
            catch (Exception ex) { DebugLogger.Log($"[Shell] open {uri} failed: {ex.Message}"); }
        }

        private (int? Percent, bool Charging) BatteryState()
        {
            try
            {
                var report = Windows.Devices.Power.Battery.AggregateBattery.GetReport();
                if (report.FullChargeCapacityInMilliwattHours is int full && full > 0 && report.RemainingCapacityInMilliwattHours is int rem)
                    return ((int)Math.Round(100.0 * rem / full), report.Status == Windows.System.Power.BatteryStatus.Charging);
            }
            catch { }
            return (null, false);
        }

        private string ClockString() => DateTime.Now.ToString(SettingsStore.Data.Clock24h ? "HH:mm" : "h:mm tt");

        private void UpdateStatus()
        {
            _ = _friendsFeed.RefreshAsync();
            ClockText.Text = ClockString();
            if (QrStrip.Tag != null && !RowLayout) { QrStrip.Tag = null; RefreshQuickResumeUi(); } // keeps "12 min ago" current
            var (pct, charging) = BatteryState();
            if (pct is int p)
            {
                BatteryText.Text = p + "%";
                // Segoe Fluent battery glyphs: 0xEBA0..0xEBAA (discharging), 0xEBAB..0xEBB5 (charging)
                BatteryIcon.Glyph = ((char)((charging ? 0xEBAB : 0xEBA0) + Math.Clamp(p / 10, 0, 10))).ToString();
                BatteryPanel.Visibility = Visibility.Visible;
            }
            else BatteryPanel.Visibility = Visibility.Collapsed;
        }

        private static string Ago(long unix) => RelativeTime.Ago(unix);
    }
}
