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
        private enum Tab { Home, Library, GamePass, Store, Friends, Settings }
        private static readonly string[] TabNames = { L10n.Get("Home"), L10n.Get("Library"), L10n.Get("GamePass"), L10n.Get("Store"), L10n.Get("Friends"), L10n.Get("Settings") };

        // Home row geometry (effective pixels) and animation speeds (exponential ease-out, per second)
        private const double FocusH = 210, WideTileH = 126, TileSquare = 150, PortraitTileH = 180, TileGap = 14, RowLeft = 64, RingPad = 6;
        private const double TileSpeed = 13, RingSpeed = 18, ScrollSpeed = 11;

        private readonly ControllerInput _input;
        private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(15) };
        private readonly DispatcherTimer _tabTransition = new() { Interval = TimeSpan.FromMilliseconds(300) };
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
            _input = new ControllerInput(DispatcherQueue);
            _input.Pressed += OnPad;
            _views = new FrameworkElement[] { HomeView, LibraryView, GamePassView, StoreView, FriendsView, BladeSettingsView };

            var fade = TimeSpan.FromMilliseconds(260);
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
            HeroA.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(400) };
            HeroB.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(400) };
            foreach (var el in new UIElement[] { TabLine, LibRailIndicator, StoreRailIndicator })
                el.TranslationTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(180) };
            _tabTransition.Tick += (_, _) =>
            {
                _tabTransition.Stop();
                for (int i = 0; i < _views.Length; i++)
                    if (i != (int)_tab) _views[i].Visibility = Visibility.Collapsed;
                if (SettingsStore.Data.BladesLayout) DebugLogger.Log($"[Blades] settled {_tab}");
            };

            foreach (var name in TabNames)
            {
                var label = new TextBlock { Text = name, FontSize = 17, Padding = new Thickness(0, 6, 0, 6) };
                int index = _tabLabels.Count;
                label.Tapped += (_, _) => ShowTab((Tab)index);
                _tabLabels.Add(label);
                TabStrip.Children.Add(label);
            }
            InitBlades();
            ApplyVisibleTabs();

            ApplyProfileName();
            // Look for new versions while Scarlett stays open (GitHub is asked at most every 15 minutes).
            _updateTimer = DispatcherQueue.CreateTimer();
            _updateTimer.Interval = TimeSpan.FromMinutes(5);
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
            // Pictures of this device for Controller settings, downloaded once in the background.
            DevicePhotos.Prefetch(AllyModel.Current?.BoardPrefix, DeviceProfile.Get(SettingsStore.Data.DeviceProfile).Ally?.BoardPrefix);
            CommandCenterBridge.Start(DispatcherQueue);
            QuickResume.Init(DispatcherQueue);
            if (!Services.Sleep.SleepEngineMode.Upstream) EnhancedSleepService.Init(DispatcherQueue, CloseMenuForSleep);
            OverlayService.Start();
            QuickResume.Prune();
            QuickResume.Changed += () => DispatcherQueue.TryEnqueue(() => { ClipSheet.Trim(); RefreshQuickResumeUi(); if (_pageOpen) RefreshGamePage(); });
            PowerService.Changed += () => DispatcherQueue.TryEnqueue(RefreshQuickResumeUi);
            Services.Downloads.DownloadManager.Init(DispatcherQueue);
            Services.Downloads.DownloadManager.Changed += OnDownloadsChanged;
            Services.Downloads.DownloadManager.Finished += job => ShowToast(
                job.State == Services.Downloads.DownloadState.Done ? $"{job.Title} is ready to play" : $"{job.Title} couldn't be installed", ms: 4000);
            ApplySettings();
            LibraryService.Changed += () => DispatcherQueue.TryEnqueue(Rebuild);
            PlayStats.Changed += () => DispatcherQueue.TryEnqueue(() =>
            {
                UpdateHeroMeta();
                if (_pageOpen) RefreshGamePage();
            });
            LibraryService.LoadCache();
            PowerService.Start(DispatcherQueue);
            Rebuild();
            ShowTab(Tab.Home);
            _ = LibraryService.RefreshAsync();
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
            _ = CheckArmouryCrateAsync();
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
        /// Checks for a new version (GitHub is asked at most every 15 minutes). Automatic updates install it when it's a
        /// good moment; otherwise each new version is mentioned once, and the dot on Settings stays until it's installed.
        /// </summary>
        private async Task AnnounceUpdateAsync()
        {
            var state = await UpdateCheck.CheckAsync();
            UpdateUpdateDot();
            ActiveSettings?.Refresh();
            if (state != UpdateCheck.State.Available || _updating || UpdateCheck.AvailableRelease is not { } release) return;
            bool automatic = SettingsStore.Data.AutoUpdate && UpdateCheck.CanAutoInstall(release);
            if (automatic && GoodMomentToUpdate())
            {
                DebugLogger.Log($"[Update] installing {release.Version} automatically");
                ShowToast(L10n.Format("UpdatingScarlettTo0", release.Version), spinner: true, ms: 8000);
                InstallUpdate(release);
                return;
            }
            if (!SettingsStore.Data.UpdateNotify || _updateAnnounced == release.Version) return;
            _updateAnnounced = release.Version;
            ShowToast(automatic
                ? $"Scarlett {release.Version} is available · it installs next time you're on Home with no game running"
                : $"Scarlett {release.Version} is available · Settings → Updates", ms: 6000);
        }

        /// <summary>Automatic updates close Scarlett: only on Home, with nothing open and no game running.</summary>
        private bool GoodMomentToUpdate() =>
            LauncherIsActive && _tab == Tab.Home && _panels.Count == 0 && !_pageOpen
            && !QuickResume.HasSuspendedGames && PowerService.ForegroundGame == null;

        private async void CheckForUpdate()
        {
            if (_updating) return;
            _updating = true;
            ShowToast("Checking for updates…", spinner: true, ms: 15000);
            try
            {
                var result = await UpdateCheck.CheckAsync(force: true);
                ShowToast(UpdateCheck.AvailableRelease is { } release
                    ? $"Scarlett {release.Version} is available · select Update Now"
                    : result == UpdateCheck.State.UpToDate ? "Scarlett is up to date" : "Couldn't check GitHub for updates");
            }
            finally
            {
                _updating = false;
                UpdateUpdateDot();
                ActiveSettings?.Refresh();
            }
        }

        private void UpdateNow()
        {
            if (UpdateCheck.AvailableRelease is { } release) InstallUpdate(release);
            else CheckForUpdate();
        }

        private void ShowForkReleaseNotes()
        {
            if (UpdateCheck.AvailableRelease is not { } release)
            {
                ShowToast("Check for updates to see release notes for an available version.");
                return;
            }

            var panel = new PadPanel(PanelSide.Full, "Release notes", $"Scarlett {release.Version}", settingsRows: true);
            var notes = release.Notes.Length == 0 ? "No release notes were supplied." : release.Notes;
            var action = new PadRow { Label = "Update Now", Glyph = "\uE895", Invoke = UpdateNow };
            panel.List.SetRows(notes.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select(line => new PadRow { Label = line, PreviewDetail = line }).Prepend(action));
            PushSettingsPage(panel, $"Scarlett {release.Version}");
        }

        private async void InstallUpdate(ForkRelease release)
        {
            if (_updating) return;
            bool CanExit() => !QuickResume.HasSuspendedGames && PowerService.ForegroundGame == null;
            if (!CanExit())
            {
                ShowToast("Close running and suspended games before updating Scarlett.");
                return;
            }

            _updating = true;
            ShowToast($"Downloading Scarlett {release.Version}…", spinner: true, ms: 900000);
            try
            {
                int token = _toastToken;
                var progress = new Progress<int>(percent =>
                {
                    if (_toastToken == token) ToastText.Text = percent < 100
                        ? $"Downloading Scarlett {release.Version} · {percent}%" : "Verifying installer…";
                });
                await UpdateCheck.PrepareInstallAsync(release, progress, CanExit);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Update] setup failed: {ex}");
                ShowToast($"Update stopped · {ex.Message}", ms: 8000);
            }
            finally { _updating = false; }
        }

        public void Deactivate()
        {
            _shellActive = false;
            _tabTransition.Stop();
            RefreshPresentation();
            CloseAllPanels();
            HideWelcomeTour();
        }

        internal void SetLauncherForeground(bool foreground)
        {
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

            bool loadingOverGame = _loadingPageIndex >= 0 && GameSession.IsForeground(_loadingWindow);
            bool menuOverGame = _menuOpen && !_menuInShell && MenuOwnsFocus;
            _input.UseBackgroundController(_shellActive && (loadingOverGame || menuOverGame));
            if (_shellActive && (launcher || loadingOverGame || menuOverGame)) _input.Start();
            else _input.Stop();

            bool browse = launcher && !_pageOpen && !_menuOpen && !_mediaOpen;
            LibGrid.SetActive(browse && _tab == Tab.Library && !InDownloads);
            GpShelves.SetActive(browse && _tab == Tab.GamePass && GpShelves.Visibility == Visibility.Visible);
            GpSearchResults.SetActive(browse && _tab == Tab.GamePass && GpSearchResults.Visibility == Visibility.Visible);
            StoreShelves.SetActive(browse && _tab == Tab.Store);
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
            ApplyBladeLayout();
        }

        // ── Input ───────────────────────────────────────────────────────

        private void OnPad(PadButton b)
        {
            if (Services.Sleep.SleepCoordinator.Active) { Services.Sleep.SleepCoordinator.OnPadButton(b); return; }
            if (_switchWindow != null) { _switchWindow.Handle(b); return; }
            if (HandleWelcomeTour(b)) return;
            if (_panels.Count > 0) { PanelInput(b); return; }
            if (_menuOpen) { GameMenuInput(b); return; }
            if (_mediaOpen) { MediaInput(b); return; }
            if (_pageOpen) { GamePageInput(b); return; }
            if (_tab == Tab.Settings && b is not (PadButton.LB or PadButton.RB))
            {
                if (_bladeSettings?.Handle(b) == true) return;
                if (b == PadButton.B) ShowTab(Tab.Home);
                return;
            }
            if (CatalogSearchInput(b)) return;
            switch (b)
            {
                case PadButton.LB: SwitchTab(-1); return;
                case PadButton.RB: SwitchTab(+1); return;
                case PadButton.Menu: OpenOptions(); return;
                case PadButton.View: OpenSystem(); return;
            }
            if (_zone != Zone.Content && ZoneInput(b)) return;
            switch (_tab)
            {
                case Tab.Home: HomeInput(b); break;
                case Tab.Library: LibraryInput(b); break;
                case Tab.GamePass: GamePassInput(b); break;
                case Tab.Store: StoreInput(b); break;
                case Tab.Friends: FriendsInput(b); break;
            }
        }

        private void OnKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (DevPreview.Active && e.Key is VirtualKey.F1 or VirtualKey.F2)
            {
                // Device preview: F1 is Legion L (the Library button), F2 is Legion R (the menu button).
                AllyButtons.Simulate(e.Key == VirtualKey.F1 ? AllyButtons.LibraryPress : AllyButtons.CommandCenterPress);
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
            Tab.Settings => SettingsStore.Data.BladesLayout,
            _ => true,
        };

        private void ApplyVisibleTabs()
        {
            for (int i = 0; i < _tabLabels.Count; i++)
                _tabLabels[i].Visibility = IsTabVisible((Tab)i) ? Visibility.Visible : Visibility.Collapsed;
            if (!IsTabVisible(_tab)) ShowTab(Tab.Home);
            UpdateBladeRail();
        }

        internal void ApplyOnboardingPreferences(bool epicLinked)
        {
            ApplyVisibleTabs();
            QrStrip.Tag = null;
            _qrMembers = null;
            RefreshQuickResumeUi();
            Rebuild();
            _nextFriendsRefresh = DateTimeOffset.MinValue;
            if (epicLinked)
            {
                _epicSignedIn = true;
                _ = LoadOwnedAsync(force: true);
            }
        }

        private void ShowTab(Tab tab)
        {
            if (SettingsStore.Data.BladesLayout && _tabTransition.IsEnabled && tab != _tab) return;
            bool blades = SettingsStore.Data.BladesLayout;
            if (blades) DebugLogger.Log($"[Blades] begin {_tab} -> {tab}");
            try { ShowTabCore(tab); }
            catch (Exception ex) { DebugLogger.Log($"[Blades] navigation failed: {ex}"); throw; }
            if (blades) DebugLogger.Log($"[Blades] end {tab}");
        }

        private void ShowTabCore(Tab tab)
        {
            if (!IsTabVisible(tab)) return;
            if (_tab != tab)
            {
                ResetSearchCursor();
                _tabTransition.Stop();
                _tabTransition.Start();
            }
            // Keep embedded settings alive across transitions; avoid destroying live visual trees.
            int to = (int)tab;
            _tab = tab;
            if (tab == Tab.Settings && _bladeSettings == null) OpenSettings(true);
            _zone = Zone.Content;
            for (int i = 0; i < _views.Length; i++)
            {
                bool on = i == to;
                if (on) _views[i].Visibility = Visibility.Visible;
                _views[i].Opacity = on ? 1 : 0;
                _views[i].IsHitTestVisible = on;
                // Tabs sit side by side: views to the left of the current one slide left, to the right slide right.
                _views[i].Translation = new Vector3(on ? 0 : (i < to ? (SettingsStore.Data.BladesLayout ? -220 : -60) : (SettingsStore.Data.BladesLayout ? 220 : 60)), 0, 0);
            }
            HomeBackdrop.Opacity = tab == Tab.Home ? 1 : 0;
            PlainBackdrop.Opacity = tab == Tab.Home ? 0 : 1;
            for (int i = 0; i < _tabLabels.Count; i++)
            {
                _tabLabels[i].FontWeight = i == to ? FontWeights.Bold : FontWeights.Normal;
                _tabLabels[i].Opacity = i == to ? 1 : 0.6;
            }
            PlaceTabLine();
            UpdateBladeRail();
            RefreshPresentation();
            UpdateFooter();
            RefreshFocusVisuals();

            if (tab == Tab.GamePass) EnsureGamePassLoaded();
            if (tab == Tab.Store) EnsureStoreLoaded();
            if (tab == Tab.Friends) ShowFriendsPage();
            ShowWelcomeTourIfNeeded();
            DispatcherQueue.TryEnqueue(OfferArtworkRefresh);
            LayoutHomeRow();
        }

        private void PlaceTabLine()
        {
            if (SettingsStore.Data.BladesLayout) return;
            var text = _tabLabels[(int)_tab];
            if (!text.IsLoaded || !TabStrip.IsLoaded) return; // re-placed from TabStrip.SizeChanged once laid out
            double x;
            try { x = text.TransformToVisual(TabStrip).TransformPoint(new Point(0, 0)).X; }
            catch { return; }
            TabLine.Translation = new Vector3((float)(x + text.ActualWidth / 2 - TabLine.Width / 2), 0, 0);
        }

        private void UpdateFooter()
        {
            var hints = new List<(string, string)>();
            if (_zone == Zone.Content && CursorOnSearch)
            {
                hints.Add(SearchEditing ? ("A", L10n.Get("Done")) : ("A", L10n.Get("Type")));
                hints.Add(("B", L10n.Get("BackToGames")));
            }
            else switch (_tab)
            {
                case Tab.Home when _zone == Zone.Strip: hints.Add(("A", PlayLabel.Text)); hints.Add(("Y", L10n.Get("CloseGame"))); break;
                case Tab.Home:
                    hints.Add(("A", _homeIndex < _recent.Count ? PlayLabel.Text : "Open"));
                    if (_homeIndex < _recent.Count && RunState(_recent[_homeIndex]) != GameRunState.Closed) hints.Add(("Y", L10n.Get("CloseGame")));
                    break;
                case Tab.Library when InDownloads:
                    hints.Add(("A", L10n.Get("PauseResume"))); hints.Add(("X", L10n.Get("Cancel"))); hints.Add(("Y", L10n.Get("MoveUp"))); hints.Add(("B", L10n.Get("Home"))); break;
                case Tab.Library:
                    hints.Add(("A", L10n.Get("Play")));
                    if (LibraryHasSort) hints.Add(("X", L10n.Get("SortAndFilter")));
                    hints.Add(("Y", L10n.Get("Search"))); hints.Add(("B", LibrarySearch.Query.Length > 0 ? "Clear search" : "Home")); break;
                case Tab.GamePass: hints.Add(("A", L10n.Get("PlayInstall"))); hints.Add(("X", L10n.Get("AllGames"))); hints.Add(("Y", L10n.Get("Search")));
                    hints.Add(("B", GamePassSearch.Query.Length > 0 ? "Clear search" : "Home")); break;
                case Tab.Store: hints.Add(("A", L10n.Get("Open"))); hints.Add(("Y", L10n.Get("Search"))); hints.Add(("B", L10n.Get("Home"))); break;
                case Tab.Friends: AddFriendsHints(hints); break;
            }
            hints.Add(("≡", L10n.Get("Options")));
            hints.Add(("⧉", L10n.Get("System")));
            FooterHints.Children.Clear();
            foreach (var (g, l) in hints)
            {
                var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                sp.Children.Add(PadPanel.Glyph(g));
                sp.Children.Add(new TextBlock { Text = l, FontSize = 13, Foreground = (Brush)Resources["Muted"], VerticalAlignment = VerticalAlignment.Center });
                FooterHints.Children.Add(sp);
            }
        }

        private void PrevTab_Tapped(object sender, TappedRoutedEventArgs e) => SwitchTab(-1);
        private void NextTab_Tapped(object sender, TappedRoutedEventArgs e) => SwitchTab(+1);
        private void OptionsButton_Tapped(object sender, TappedRoutedEventArgs e) => OpenOptions();
        private void PlayButton_Tapped(object sender, TappedRoutedEventArgs e) => HomeInput(PadButton.A);
        private void Settings_Tapped(object sender, TappedRoutedEventArgs e) => OpenSettings();
        private void Power_Tapped(object sender, TappedRoutedEventArgs e) => OpenSystem();
        private void Scrim_Tapped(object sender, TappedRoutedEventArgs e) => CloseAllPanels();
        private void GpAllGames_Tapped(object sender, TappedRoutedEventArgs e) => OpenGamePassGrid("All games", _gamePass);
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
            var rest = LibraryService.Recent.Where(x => !inQuickResume.Contains(x.Key)).Take(Math.Clamp(SettingsStore.Data.RecentCount, 3, 30));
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
            _homeTheme = HomeTheme.FromId(SettingsStore.Data.HomeTileStyle);
            foreach (var t in _tiles) RowCanvas.Children.Remove(t.Root);
            _tiles.Clear();
            EmptyText.Visibility = _recent.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            for (int gi = 0; gi < _recent.Count; gi++)
            {
                var game = _recent[gi];
                var surface = Appearance.Brush(ThemeRole.Card, 0xFF2A2E31);
                var root = new Grid
                {
                    CornerRadius = new CornerRadius(9),
                    Background = surface,
                    Children =
                    {
                        new TextBlock { Text = game.Name, FontSize = 13, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10), VerticalAlignment = VerticalAlignment.Bottom },
                    }
                };
                var tile = AddTile(root, game);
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
                CornerRadius = new CornerRadius(9),
                Background = new SolidColorBrush(ColorHelper.FromArgb(0x1F, 255, 255, 255)),
                Children =
                {
                    new StackPanel
                    {
                        Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                        Children =
                        {
                            new FontIcon { Glyph = "", FontSize = 26 },
                            new TextBlock { Text = L10n.Get("FullLibrary"), FontSize = 13, FontWeight = FontWeights.SemiBold },
                        }
                    }
                }
            };
            AddTile(libRoot, null);
            UpdateGroupDecor();
            RebuildRetroHomeList();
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
                                new GradientStop { Color = ColorHelper.FromArgb(0x30, 0, 0, 0), Offset = 0 },
                                new GradientStop { Color = ColorHelper.FromArgb(0x80, 0, 0, 0), Offset = 1 },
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
            PlayButton.Background = Appearance.Brush(ThemeRole.Button, 0xFFF2F2F2);
            PlayLabel.Foreground = Appearance.ButtonText(0xFF0D0F0E);
            PlayGlyph.Foreground = Appearance.ButtonText(0xFF0D0F0E);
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
            HeroSource.Text = g.SourceLabel;
            HeroTitle.Text = g.Name;
            HeroTitle.Visibility = Visibility.Visible;
            HeroLogo.Opacity = 0;
            UpdateHeroMeta();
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
                text += "  ·  Power: " + PowerService.Describe(PowerService.EffectiveWatts(g, PowerService.Source)) + " " + PowerService.SourceName(PowerService.Source);
            }
            var activity = FriendActivity(g.MatchName);
            HeroFriendActivity.Text = activity ?? "";
            HeroFriendActivity.Visibility = activity == null ? Visibility.Collapsed : Visibility.Visible;
            HeroMeta.Text = text;
            ShowHeroStats(g);
        }

        /// <summary>
        /// Time played and achievement progress for the selected game, as pills beside Play and Options: time played, and
        /// unlocked out of total with a progress bar. Off in Settings → Home → Time played and achievements.
        /// </summary>
        private void ShowHeroStats(Game g)
        {
            HeroStats.Children.Clear();
            if (SettingsStore.Data.HidePlayStats || g.IsApp) { HeroStats.Visibility = Visibility.Collapsed; return; }
            if (PlayStats.Describe(g) is string played)
                HeroStats.Children.Add(StatPill("\uE916", played));
            if (PlayStats.Achievements(g) is { Count: > 0 } all)
            {
                int got = all.Count(a => a.Unlocked);
                var bar = new Grid { Width = 72, Height = 4, VerticalAlignment = VerticalAlignment.Center };
                bar.Children.Add(new Border { CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)) });
                bar.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left, Width = 72.0 * got / all.Count,
                    Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0xFA, 0xCC, 0x15)),
                });
                var pill = StatPill("\uE734", $"{got} of {all.Count}", bar);
                if (all.Where(a => a.Unlocked && a.UnlockedAt != null).MaxBy(a => a.UnlockedAt) is { } latest)
                    ToolTipService.SetToolTip(pill, $"Latest: {latest.Name} · {Ago(latest.UnlockedAt!.Value.ToUnixTimeSeconds())}");
                HeroStats.Children.Add(pill);
            }
            HeroStats.Visibility = HeroStats.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private static Border StatPill(string glyph, string text, UIElement? extra = null)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(new FontIcon { Glyph = glyph, FontSize = 13, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0xFA, 0xCC, 0x15)) });
            row.Children.Add(new TextBlock { Text = text, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
                MaxWidth = 280, TextTrimming = TextTrimming.CharacterEllipsis });
            if (extra != null) row.Children.Add(extra);
            return new Border { CornerRadius = new CornerRadius(15), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x73, 0, 0, 0)), Padding = new Thickness(12, 0, 12, 0), Height = 32, Child = row };
        }

        private Border? _heroClip, _heroFrost;
        /// <summary>How much of the frosted (blurred) layer covers the clip: 0 = sharp, 1 = fully frosted.</summary>
        private const double HeroFrostAmount = 0.5;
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
                _heroClip = new Border { Opacity = 0, IsHitTestVisible = false, OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(250) } };
                HeroHost.Children.Insert(HeroHost.Children.IndexOf(HeroB) + 1, _heroClip);
                // Frosted glass over the clip: the motion shows through, the low resolution doesn't.
                _heroFrost = new Border
                {
                    Opacity = 0, IsHitTestVisible = false, OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(250) },
                    Background = new AcrylicBrush
                    {
                        TintColor = Windows.UI.Color.FromArgb(255, 0x0D, 0x0F, 0x0E), TintOpacity = 0.1, TintLuminosityOpacity = 0.2,
                        FallbackColor = Windows.UI.Color.FromArgb(0xB0, 0x0D, 0x0F, 0x0E),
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

        private async Task SetHeroForAsync(Game g, int request)
        {
            var entry = QuickResume.Games.FirstOrDefault(x => x.Key == g.Key);
            var data = SettingsStore.Data;
            var sheet = data.ClipsOnHome && data.QuickResumeFrameHero && entry?.Clip != null ? await ClipSheet.LoadAsync(entry.Clip) : null;
            if (request != _heroRequest) return;
            ShowHeroClip(sheet);
            var frame = SettingsStore.Data.QuickResumeFrameHero ? QuickResume.Games.FirstOrDefault(x => x.Key == g.Key)?.HeroFrame : null;
            var path = frame != null && System.IO.File.Exists(frame) ? frame
                     : await ArtworkService.GetAsync(g, ArtKind.Hero) ?? await ArtworkService.GetAsync(g, ArtKind.Landscape);
            if (request != _heroRequest) return;
            SetHero(path);

            if (data.HideHomeGameLogos) return;
            var logo = await ArtworkService.GetAsync(g, ArtKind.Logo);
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
            if (SettingsStore.Data.BladesLayout)
            {
                if (b == PadButton.Down && _homeIndex < last) { _homeIndex++; OnHomeFocusChanged(); return; }
                if (b == PadButton.Up && _homeIndex > 0) { _homeIndex--; OnHomeFocusChanged(); return; }
                if (b == PadButton.Right && HeroGame != null) { SetZone(Zone.Hero, 0); return; }
                if (b == PadButton.Left && _homeIndex > 0) { _homeIndex--; OnHomeFocusChanged(); return; }
            }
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

        private void LayoutHomeRow()
        {
            if (SettingsStore.Data.BladesLayout) { RefreshRetroHomeFocus(); StopHomeRowMotion(); return; }
            double viewport = RowViewport;
            if (!_homePresenting || _tiles.Count == 0 || viewport <= 0) return;
            _compactTile = TileSize(focused: false, viewport);
            _expandedTile = TileSize(focused: true, viewport);

            bool grouped = _qrInRow > 0;
            double advance = _compactTile.Width + TileGap;
            double focusLeft = _homeIndex * advance + (grouped && _homeIndex >= _qrInRow ? GroupGap : 0);
            double focusWidth = _zone == Zone.Content ? _expandedTile.Width : _compactTile.Width;
            double rowWidth = _tiles.Count * advance - TileGap + (focusWidth - _compactTile.Width) + (grouped ? GroupGap : 0);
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
            if (!_homePresenting || !DrawHomeRow(Ease(TileSpeed, dt), Ease(RingSpeed, dt), Ease(ScrollSpeed, dt)))
                StopHomeRowMotion();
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
                double width = _compactTile.Width + (_expandedTile.Width - _compactTile.Width) * tile.FocusAmount;
                double height = _compactTile.Height + (_expandedTile.Height - _compactTile.Height) * tile.FocusAmount;
                double top = bottom - height;
                tile.Motion.Place(new Rect(x, top, width, height));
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

        /// <summary>Go to Home or Library from outside (Game Bar buttons).</summary>
        public void GoTo(string? where)
        {
            if (_menuOpen)
            {
                _pausedKey = _menuPaused ? _menuGame?.Key : null;
                HideGameMenu();
            }
            CloseAllPanels();
            CloseLaunch();
            if (where == "library") { if (InDownloads) { _pendingLibraryRail = RailKind.Installed; _libraryDirty = true; } ShowTab(Tab.Library); }
            else if (where == "home") ShowTab(Tab.Home);
            else if (where == "system") { ShowTab(Tab.Home); OpenSystem(); }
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
            _ = RefreshFriendsAsync();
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

        private static string Ago(long unix)
        {
            var span = DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeSeconds(unix);
            if (span.TotalMinutes < 2) return "just now";
            if (span.TotalHours < 1) return $"{(int)span.TotalMinutes} minutes ago";
            if (span.TotalHours < 24) return (int)span.TotalHours == 1 ? "an hour ago" : $"{(int)span.TotalHours} hours ago";
            if (span.TotalDays < 2) return "yesterday";
            if (span.TotalDays < 7) return $"{(int)span.TotalDays} days ago";
            if (span.TotalDays < 14) return "last week";
            if (span.TotalDays < 60) return $"{(int)(span.TotalDays / 7)} weeks ago";
            return $"{(int)(span.TotalDays / 30)} months ago";
        }
    }
}
