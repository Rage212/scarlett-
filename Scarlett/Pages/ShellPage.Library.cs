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
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;

namespace Scarlett.Pages
{
    // Library, Game Pass and Store tabs.
    public sealed partial class ShellPage
    {
        private enum RailKind { Installed, AllGames, Emulated, Achievements, Apps, Downloads, Hidden }

        private List<LibraryEntry>? _entries;
        private List<LibraryEntry> Entries => _entries ??= BuildEntries();
        private IEnumerable<LibraryEntry> NonEmulatedEntries => Entries.Where(e => !e.Emulated);
        private bool _libraryDirty = true;
        private RailKind? _pendingLibraryRail;
        private GameSource? _storeFilter;

        private List<LibraryEntry> BuildEntries()
        {
            var hidden = LibraryService.Hidden;
            var visible = LibraryService.Games.Where(g => !LibraryService.IsHidden(g));
            return LibraryCatalog.Build(visible, hidden, _owned);
        }

        private LibraryEntry EntryFor(Game game) => LibraryCatalog.FindOrCreate(Entries, game);

        private LibraryEntry? EntryForTitle(string title) => LibraryCatalog.FindByTitle(Entries, title);

        // Small store logos for tile corners (favicons, cached on disk).
        private static readonly Dictionary<GameSource, string> StoreIconUrls = new()
        {
            [GameSource.Steam] = "https://store.steampowered.com/favicon.ico",
            [GameSource.Xbox] = "https://www.xbox.com/favicon.ico",
            [GameSource.Epic] = "https://store.epicgames.com/favicon.ico",
            [GameSource.Gog] = "https://www.gog.com/favicon.ico",
        };

        private readonly Dictionary<GameSource, StoreIcon> _storeIcons = new();

        private StoreIcon MakeStoreIcon(GameSource source)
        {
            if (_storeIcons.TryGetValue(source, out var cached)) return cached;
            var icon = new StoreIcon();
            if (StoreIconUrls.TryGetValue(source, out var url))
                _ = ArtworkService.GetUrlAsync(url, $"storeicon_{source}").ContinueWith(t => DispatcherQueue.TryEnqueue(() =>
                {
                    if (t.Result != null) icon.Image = new BitmapImage { UriSource = new Uri(t.Result), DecodePixelWidth = 32 };
                }), TaskScheduler.Default);
            return _storeIcons[source] = icon;
        }

        private static string StoreName(GameSource s) => s switch
        {
            GameSource.Steam => "Steam", GameSource.Xbox => "Xbox", GameSource.Epic => "Epic Games", GameSource.Gog => "GOG",
            GameSource.Emulated => L10n.Get("Emulated"), _ => L10n.Get("AddedByYou"),
        };

        /// <summary>A Library rail entry: a games filter (by source), Apps, or Downloads.</summary>
        private sealed record RailEntry(string LabelKey, RailKind Kind, GameSource? Source)
        {
            public bool Apps => Kind == RailKind.Apps;
            // Read at display time: the rail is built before the app is up, so the field holds a key, not a string.
            public string Label => L10n.Get(LabelKey);
        }

        private static double RailRow => Metrics.LibraryRail.Row;
        private static double RailGap => Metrics.LibraryRail.Gap;
        private static double RailHeader => Metrics.LibraryRail.Header;

        private readonly List<RailEntry> _libRail = new();
        private int _libRailIndex;
        private LibrarySort _sort = LibrarySort.Recent;

        private static readonly (string Label, GameSource? Source, string StoreUri)[] Stores =
        {
            ("Xbox", GameSource.Xbox, "msxbox://"),
            ("Steam", GameSource.Steam, "steam://open/bigpicture/store"),
            ("Epic Games", GameSource.Epic, "com.epicgames.launcher://store"),
        };
        private int _storeIndex;
        private bool _gpLoaded, _storeLoaded;
        private List<StoreItem> _gamePass = new();
        private readonly Dictionary<GameSource, List<StoreItem>> _owned = new();

        private void InitLibraryAndStores()
        {
            LibGrid.Activated += item =>
            {
                if (item.Tag is LibraryEntry e) OpenLaunchEntry(e);
                else if (item.Tag is Game g) OpenLaunch(g);
                else if (item.Tag is AchievementTile tile) OpenAchievementsFromLibrary(tile.Game);
                else if (item.Tag is RecentUnlocksTag) OpenRecentUnlocks();
                else if (item.Tag is string s && s == "add:emulated") OpenAddEmulated();
                else if (item.Tag is string s2 && s2.StartsWith("add:")) OpenAddPicker(isApp: s2 == "add:app");
            };
            GpShelves.SetHeader(_gpFront);
            StoreShelves.SetHeader(_storeFront);
            GpShelves.SelectedWithPointer += SelectCatalogContent;
            StoreShelves.SelectedWithPointer += SelectCatalogContent;
            StoreHeaderTitle.Text = L10n.Get("Store");
            StoreHeaderTitle.SizeChanged += (_, _) => AlignStoreInfo();
            StoreInfoText.SizeChanged += (_, _) => AlignStoreInfo();
            UpdateStoreInfo();
            GpShelves.Activated += OnGpActivated;
            GpSearchResults.Activated += item => { if (item.Tag is StoreItem game) OpenGamePassItem(game); };
            StoreShelves.Activated += OnShelfActivated;
            LibrarySearch.Placeholder = L10n.Get("SearchLibrary");
            GamePassSearch.Placeholder = L10n.Get("SearchPCGamePass");
            LibrarySearch.QueryChanged += BuildLibrary;
            GamePassSearch.QueryChanged += () => { if (GamePassSearch.Query.Length == 0) ShowGamePass(); else ShowGamePassResults(); };
            LibrarySearch.ExitRequested += up => LeaveSearch(up);
            GamePassSearch.ExitRequested += up => LeaveSearch(up);
            LibrarySearch.FocusChanged += RefreshFocusVisuals;
            GamePassSearch.FocusChanged += RefreshFocusVisuals;
            _ = LoadOwnedAsync();
        }

        // ── Library ─────────────────────────────────────────────────────

        private void BuildLibrary()
        {
            _libraryDirty = true;
            if (_tab != Tab.Library || !LauncherIsActive || _pageOpen || _menuOpen) return;
            _libraryDirty = false;
            try { BuildLibraryCore(); }
            catch (Exception ex) { DebugLogger.Log($"[CRASH/library] {ex}"); }
        }

        private int _studioLibraryColumns = 6;

        private void ApplyStudioLibraryLayout(bool squareCells)
        {
            int columns = Appearance.Studio?.LibraryColumns ?? 6;
            if (squareCells == _libSquareCells && columns == _studioLibraryColumns) return;
            _libSquareCells = squareCells;
            _studioLibraryColumns = columns;
            if (squareCells) LibGrid.SetAspectColumns(5, 1);
            else if (columns == 6) LibGrid.SetColumns(6, 150, 232);
            else LibGrid.SetAspectColumns(columns, 150d / 232d);
            if (LibGrid.IsLoaded) DispatcherQueue.TryEnqueue(() => LibGrid.BringIntoView(animate: false));
        }

        private void BuildLibraryCore()
        {
            _libRail.Clear();
            _libRail.Add(new RailEntry("Installed", RailKind.Installed, null));
            _libRail.Add(new RailEntry("AllGames", RailKind.AllGames, null));
            _libRail.Add(new RailEntry("Emulated", RailKind.Emulated, null));
            // Achievements go with time played: hidden together (Settings → Home → Time played and achievements).
            var achievementGames = SettingsStore.Data.HidePlayStats ? null : AchievementGamesInLibrary();
            if (achievementGames != null) _libRail.Add(new RailEntry("Achievements", RailKind.Achievements, null));
            _libRail.Add(new RailEntry("AllApps", RailKind.Apps, null));
            _libRail.Add(new RailEntry("Downloads", RailKind.Downloads, null));
            if (LibraryService.Hidden.Count > 0) _libRail.Add(new RailEntry("Hidden", RailKind.Hidden, null));
            if (_pendingLibraryRail is RailKind requested)
            {
                _libRailIndex = Math.Max(0, _libRail.FindIndex(row => row.Kind == requested));
                _pendingLibraryRail = null;
            }
            _libRailIndex = Math.Clamp(_libRailIndex, 0, _libRail.Count - 1);
            var entry = _libRail[_libRailIndex];
            _achievementGameCount = achievementGames?.Count ?? 0;
            BuildLibRail();

            bool downloads = entry.Kind == RailKind.Downloads;
            LibGrid.SetActive(!downloads);
            LibGrid.Visibility = downloads ? Visibility.Collapsed : Visibility.Visible;
            DownloadsScroll.Visibility = downloads ? Visibility.Visible : Visibility.Collapsed;
            SortHint.Visibility = downloads ? Visibility.Collapsed : Visibility.Visible;
            LibrarySearch.Visibility = downloads ? Visibility.Collapsed : Visibility.Visible;
            UpdateFooter();
            if (downloads) { BuildDownloads(); return; }

            object? focusTag = LibGrid.Current?.Tag;
            var items = new List<CoverItem>();
            int count;
            string query = LibrarySearch.Query;
            // Cartridges and cases come wide and tall: the Emulated list uses square cells so both fit.
            bool squareCells = entry.Kind == RailKind.Emulated && !SettingsStore.Data.HideEmulatedCartridges;
            ApplyStudioLibraryLayout(squareCells);
            if (entry.Kind == RailKind.Hidden)
            {
                var hidden = LibraryService.Hidden.Where(g => LibraryCatalog.MatchesSearch(g.Name, query)).ToList();
                foreach (var g in hidden)
                {
                    var item = new CoverItem { Title = g.Name, Tag = g, Badge = L10n.Get("Hidden"), Opacity = 0.7, Cartridge = CartridgeFor(g), Artwork = () => TileArtAsync(g) };
                    items.Add(item);
                }
                count = hidden.Count;
                LibCountText.Text = (count == 1 ? L10n.Format("OneHidden", count) : L10n.Format("HiddenCount", count)) + L10n.Get("ShowInLibraryHint");
            }
            else if (entry.Kind == RailKind.Apps)
            {
                var apps = LibraryService.Apps.Where(g => !LibraryService.IsHidden(g) && LibraryCatalog.MatchesSearch(g.Name, query))
                    .OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
                foreach (var g in apps)
                {
                    var item = new CoverItem { Title = g.Name, Tag = g, Artwork = () => CoverArtAsync(g) };
                    items.Add(item);
                }
                if (query.Length == 0) items.Add(new CoverItem { Title = L10n.Get("AddAnApp"), Icon = "\uE710", Tag = "add:app" });
                count = apps.Count;
                LibCountText.Text = L10n.Format(count == 1 ? "OneApp" : "AppCount", count);
            }
            else if (entry.Kind == RailKind.Achievements)
            {
                count = AddAchievementTiles(items, achievementGames!, query);
                LibCountText.Text = L10n.Format(count == 1 ? "OneGame" : "GameCount", count) + "  ·  " + L10n.Get("Achievements");
            }
            else if (entry.Kind == RailKind.Emulated)
            {
                var shown = LibraryCatalog.FilterAndSort(
                    Entries.Where(e => e.Emulated), query, true, null, _sort, PlayStats.SecondsPlayed).ToList();
                foreach (var e in shown)
                    items.Add(new CoverItem { Title = e.Name, Tag = e, Cartridge = CartridgeFor(e.Primary), DecodeWidth = 360, Artwork = () => TileArtAsync(e.Primary!) });
                if (query.Length == 0) items.Add(new CoverItem { Title = L10n.Get("AddEmulatedGames"), Icon = "\uE710", Tag = "add:emulated" });
                count = shown.Count;
                LibCountText.Text = L10n.Format(count == 1 ? "OneGame" : "GameCount", count) + "  ·  " + L10n.Get("Emulated");
            }
            else
            {
                var shown = LibraryCatalog.FilterAndSort(
                    NonEmulatedEntries, query, entry.Kind == RailKind.AllGames, _storeFilter, _sort, PlayStats.SecondsPlayed).ToList();
                foreach (var e in shown)
                {
                    var item = new CoverItem
                    {
                        Title = e.Name, Tag = e, Opacity = e.Installed ? 1 : 0.45, Badge = e.Installed ? "" : L10n.Get("NotInstalled"),
                        StoreIcons = e.Sources.Where(StoreIconUrls.ContainsKey).Select(MakeStoreIcon).ToList(),
                        Artwork = e.Primary is Game game ? () => CoverArtAsync(game) : e.Owned.FirstOrDefault() is StoreItem owned
                            ? () => ArtworkService.StoreArtAsync(owned.CoverUrl, e.MatchName, ArtKind.Cover, $"store_{owned.Source}_{owned.Id}_cover") : null,
                    };
                    items.Add(item);
                }
                if (query.Length == 0 && _storeFilter is (null or GameSource.Manual))
                    items.Add(new CoverItem { Title = L10n.Get("AddAGame"), Icon = "\uE710", Tag = "add:game" });
                count = shown.Count;
                var filter = _storeFilter is GameSource sf ? StoreName(sf) : L10n.Get("AllStores");
                LibCountText.Text = L10n.Format(count == 1 ? "OneGame" : "GameCount", count) + "  ·  " + filter;
            }
            LibGrid.SetItems(items, query.Length > 0 ? L10n.Format("NoMatchesFor0", query) :
                entry.Kind == RailKind.Apps ? L10n.Get("NoAppsYet") : entry.Kind == RailKind.Hidden ? L10n.Get("NothingHidden") : L10n.Get("NoGamesHereYet"), focusTag);
            bool games = entry.Kind is not (RailKind.Apps or RailKind.Hidden or RailKind.Achievements);
            SortHint.Visibility = games ? Visibility.Visible : Visibility.Collapsed;
            SortText.Text = SortName(_sort) + (_storeFilter is GameSource sfx && entry.Kind != RailKind.Emulated ? "  ·  " + StoreName(sfx) : "");
        }

        private bool _libSquareCells;

        private static bool IsEmulated(Game? game) => game?.Source == GameSource.Emulated;

        /// <summary>
        /// The cartridge or case an emulated game is shown as, or null for any other game and when cartridges are turned
        /// off in Settings (emulated games then look like every other game).
        /// </summary>
        private static CartridgeTemplate? CartridgeFor(Game? game) =>
            IsEmulated(game) && !SettingsStore.Data.HideEmulatedCartridges ? CartridgeTemplates.For(EmuPlatforms.Get(game!.Platform)) : null;

        /// <summary>A library tile's art: the cover, or for an emulated game its cartridge or case.</summary>
        private static Task<string?> TileArtAsync(Game game) =>
            CartridgeFor(game) != null ? ArtworkService.CartridgeAsync(game) : CoverArtAsync(game);

        private static async Task<string?> CoverArtAsync(Game game) =>
            await ArtworkService.GetAsync(game, ArtKind.Cover) ?? await ArtworkService.GetAsync(game, ArtKind.Landscape);

        /// <summary>How many games Library → Achievements showed when the library was last built (for the rail's count).</summary>
        private int _achievementGameCount;

        private void BuildLibRail()
        {
            var rows = new List<(string, string?, bool)> { (L10n.Get("Games"), null, true) };
            foreach (var r in _libRail)
            {
                if (r.Kind == RailKind.Apps) rows.Add((L10n.Get("Apps"), null, true));
                if (r.Kind == RailKind.Downloads) rows.Add((L10n.Get("Manage"), null, true));
                int count = r.Kind switch
                {
                    RailKind.Apps => LibraryService.Apps.Count(a => !LibraryService.IsHidden(a)),
                    RailKind.Hidden => LibraryService.Hidden.Count,
                    RailKind.Downloads => DownloadManager.Jobs.Count,
                    RailKind.Installed => Entries.Count(LibraryCatalog.InInstalledView),
                    RailKind.AllGames => NonEmulatedEntries.Count(),
                    RailKind.Emulated => Entries.Count(e => e.Emulated),
                    RailKind.Achievements => _achievementGameCount,
                    _ => 0,
                };
                rows.Add((r.Label, r.Kind == RailKind.Downloads && count == 0 ? null : count.ToString(), false));
            }
            _libRailRows = BuildRail(LibRail, LibRailIndicator, rows, _libRailIndex, i => { _libRailIndex = i; BuildLibrary(); });
            RefreshFocusVisuals();
        }

        private bool InDownloads => _tab == Tab.Library && _libRailIndex >= 0 && _libRailIndex < _libRail.Count && _libRail[_libRailIndex].Kind == RailKind.Downloads;

        // ── Library → Downloads ─────────────────────────────────────────

        private int _dlRow;   // -1 = "Pause all / Cancel all" bar, 0.. = downloads
        private int _dlCol;   // 0 = pause/resume, 1 = cancel
        private readonly List<(DownloadJob Job, Border Frame, TextBlock Status, ProgressBar Bar, Border Pause, TextBlock PauseText, FontIcon PauseIcon, Border Cancel, Border FreeSpace)> _dlRows = new();
        private Border? _pauseAll, _cancelAll;
        private TextBlock? _pauseAllText;

        private void ShowDownloads()
        {
            _pendingLibraryRail = RailKind.Downloads;
            _libraryDirty = true;
            ShowTab(Tab.Library);
        }

        /// <summary>A download that failed for lack of disk space: Y (and a button on its row) opens Settings → Storage.</summary>
        private static bool NeedsSpace(DownloadJob job) => job.State == DownloadState.Failed && job.Failure == DownloadFailure.DiskSpace;

        private static Border ActionButton(string glyph, string label, out TextBlock text, out FontIcon icon, Action tapped)
        {
            icon = new FontIcon { Glyph = glyph, FontSize = TypeRamp.Body };
            text = new TextBlock { Text = label, FontSize = TypeRamp.Body, FontWeight = TypeRamp.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            var b = new Border
            {
                Height = 40, Padding = new Thickness(14, 0, 16, 0), CornerRadius = Shape.PillCorner(40),
                Background = new SolidColorBrush(Palette.LightAt(Theming.Opacity.Fill)),
                BorderThickness = Shape.FocusRingThickness, BorderBrush = new SolidColorBrush(Colors.Transparent),
                Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { icon, text } },
            };
            b.Tapped += (_, e) => { e.Handled = true; tapped(); };
            return b;
        }

        /// <summary>"Pause all / Cancel all" on top, the active download as a large card, then the queue.</summary>
        private void BuildDownloads()
        {
            var jobs = DownloadManager.Jobs
                .OrderBy(j => j.State is DownloadState.Downloading or DownloadState.Installing or DownloadState.Starting ? 0 : 1)
                .ToList();
            _dlRow = Math.Clamp(_dlRow, -1, jobs.Count - 1);
            DownloadsList.Children.Clear();
            _dlRows.Clear();
            int active = jobs.Count(j => j.Active);
            LibCountText.Text = jobs.Count == 0 ? "" : L10n.Format(active == 1 ? "OneDownload" : "DownloadCount", active);

            _pauseAll = ActionButton("\uE769", L10n.Get("PauseAll"), out _pauseAllText, out _, () => { _dlRow = -1; _dlCol = 0; DownloadInput(PadButton.A); });
            _cancelAll = ActionButton("\uE711", L10n.Get("CancelAll"), out _, out _, () => { _dlRow = -1; _dlCol = 1; DownloadInput(PadButton.A); });
            var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 0, 0, 6), Children = { _pauseAll, _cancelAll } };
            DownloadsList.Children.Add(bar);

            if (jobs.Count == 0)
            {
                bar.Opacity = 0.4;
                DownloadsList.Children.Add(new TextBlock
                {
                    Text = L10n.Get("NothingDownloadingPickGameGamePass"),
                    FontSize = TypeRamp.Subtitle, Opacity = 0.75, TextWrapping = TextWrapping.WrapWholeWords, Margin = new Thickness(0, 30, 0, 0),
                });
                UpdateDownloadRows();
                return;
            }

            for (int i = 0; i < jobs.Count; i++)
            {
                var job = jobs[i];
                bool big = i == 0;
                if (i == 1) DownloadsList.Children.Add(new TextBlock { Text = L10n.Get("UpNext"), FontSize = TypeRamp.BodySmall, FontWeight = TypeRamp.SemiBold, Opacity = 0.6, Margin = new Thickness(4, 12, 0, 0) });

                var art = new Image { Stretch = Stretch.UniformToFill };
                var artBox = new Grid
                {
                    Width = big ? 320 : 128, Height = big ? 180 : 72, CornerRadius = Shape.CornerMedium,
                    Background = new SolidColorBrush(Palette.ArtPlaceholder), Children = { art },
                };
                var url = job.Item.HeroUrl ?? job.Item.CoverUrl;
                if (url != null)
                    _ = ArtworkService.GetUrlAsync(url, $"store_{job.Source}_{job.Item.Id}_{(job.Item.HeroUrl != null ? "hero" : "cover")}")
                        .ContinueWith(t => DispatcherQueue.TryEnqueue(() => { if (t.Result != null) art.Source = new BitmapImage { UriSource = new Uri(t.Result), DecodePixelWidth = big ? 640 : 256 }; }), TaskScheduler.Default);

                var status = new TextBlock { FontSize = big ? TypeRamp.BodyLarge : TypeRamp.BodySmall, Opacity = 0.8, TextTrimming = TextTrimming.CharacterEllipsis };
                var progress = new ProgressBar { Height = big ? 6 : 4, Minimum = 0, Maximum = 1, Foreground = new SolidColorBrush(Palette.OverlayLight), Background = new SolidColorBrush(Palette.LightAt(Theming.Opacity.Strong)) };
                var info = new StackPanel { Spacing = big ? 10 : 6, VerticalAlignment = VerticalAlignment.Center };
                info.Children.Add(new TextBlock { Text = job.Item.Source == GameSource.Xbox ? "Xbox" : job.Item.Source.ToString(), FontSize = TypeRamp.Label, Opacity = 0.6 });
                info.Children.Add(new TextBlock { Text = job.Title, FontSize = big ? TypeRamp.TitleLarge : TypeRamp.Subtitle, FontWeight = TypeRamp.Bold, TextTrimming = TextTrimming.CharacterEllipsis });
                info.Children.Add(status);
                info.Children.Add(progress);

                int row = i;
                var pause = ActionButton("\uE769", L10n.Get("Pause"), out var pauseText, out var pauseIcon, () => { _dlRow = row; _dlCol = 0; DownloadInput(PadButton.A); });
                var cancel = ActionButton("\uE711", L10n.Get("Cancel"), out _, out _, () => { _dlRow = row; _dlCol = 1; DownloadInput(PadButton.A); });
                // Touch only: on the controller it is Y, so it stays out of the ←/→ columns.
                var freeSpace = ActionButton("\uEDA2", L10n.Get("FreeUpSpace"), out _, out _, OpenStorageToFreeSpace);
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center, Children = { pause, cancel, freeSpace } };

                var grid = new Grid { ColumnSpacing = 20, Padding = new Thickness(10) };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.Children.Add(artBox);
                Grid.SetColumn(info, 1);
                grid.Children.Add(info);
                Grid.SetColumn(buttons, 2);
                grid.Children.Add(buttons);

                var frame = new Border
                {
                    Child = grid, CornerRadius = Shape.CornerXL, BorderThickness = Shape.FocusRingThickness,
                    Background = new SolidColorBrush(big ? Palette.LightAt(Theming.Opacity.Hairline) : Palette.LightAt(0x0D)),
                };
                DownloadsList.Children.Add(frame);
                _dlRows.Add((job, frame, status, progress, pause, pauseText, pauseIcon, cancel, freeSpace));
            }
            UpdateDownloadRows();
        }

        /// <summary>Refresh progress, button labels and focus rings in place (called on every download update).</summary>
        private void UpdateDownloadRows()
        {
            bool content = _zone == Zone.Content && InDownloads;
            bool anyRunning = _dlRows.Any(r => r.Job.State is DownloadState.Downloading or DownloadState.Starting or DownloadState.Queued);
            if (_pauseAllText != null) _pauseAllText.Text = anyRunning || _dlRows.Count == 0 ? L10n.Get("PauseAll") : L10n.Get("ResumeAll");
            if (_pauseAll != null) _pauseAll.BorderBrush = content && _dlRow == -1 && _dlCol == 0 ? RingBrush : NoRing;
            if (_cancelAll != null) _cancelAll.BorderBrush = content && _dlRow == -1 && _dlCol == 1 ? RingBrush : NoRing;

            for (int i = 0; i < _dlRows.Count; i++)
            {
                var (job, frame, status, bar, pause, pauseText, pauseIcon, cancel, freeSpace) = _dlRows[i];
                var text = job.Status;
                if (job.State == DownloadState.Downloading && job.Remaining is TimeSpan left) text += " · " + DownloadJob.Eta(left);
                status.Text = text;
                bar.Value = job.Progress;
                bar.IsIndeterminate = job.State is DownloadState.Starting or DownloadState.Installing;
                bar.Opacity = job.State == DownloadState.Queued ? 0.4 : 1;

                bool paused = job.State == DownloadState.Paused, failed = job.State == DownloadState.Failed, queued = !job.Started && job.State == DownloadState.Queued;
                pauseText.Text = failed ? L10n.Get("Retry") : queued ? L10n.Get("DownloadNow") : paused ? L10n.Get("Resume") : L10n.Get("Pause");
                pauseIcon.Glyph = failed ? "\uE72C" : queued ? "\uE896" : paused ? "\uE768" : "\uE769";
                pause.Opacity = job.CanPause || failed || paused || queued ? 1 : 0.35;
                freeSpace.Visibility = NeedsSpace(job) ? Visibility.Visible : Visibility.Collapsed;

                frame.BorderBrush = content && i == _dlRow ? new SolidColorBrush(Palette.LightAt(Theming.Opacity.FocusDim)) : NoRing;
                pause.BorderBrush = content && i == _dlRow && _dlCol == 0 ? RingBrush : NoRing;
                cancel.BorderBrush = content && i == _dlRow && _dlCol == 1 ? RingBrush : NoRing;
            }
            if (_dlRow >= 0 && _dlRow < _dlRows.Count)
                _dlRows[_dlRow].Frame.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = true, VerticalAlignmentRatio = 0.3 });
            // Y's hint follows the focused job (Free up space for one that ran out of room).
            if (_tab == Tab.Library) UpdateFooter();
        }

        private DownloadJob? FocusedJob => _dlRow >= 0 && _dlRow < _dlRows.Count ? _dlRows[_dlRow].Job : null;

        /// <summary>Returns false when focus should leave the list (left edge / top).</summary>
        private bool DownloadInput(PadButton b)
        {
            var job = FocusedJob;
            switch (b)
            {
                case PadButton.Up when _dlRow > -1: _dlRow--; break;
                case PadButton.Up: return false;
                case PadButton.Down when _dlRow < _dlRows.Count - 1: _dlRow++; break;
                case PadButton.Left when _dlCol > 0: _dlCol--; break;
                case PadButton.Left: return false;
                case PadButton.Right when _dlCol < 1: _dlCol++; break;
                case PadButton.A when _dlRow == -1:
                    if (_dlCol == 0)
                    {
                        bool anyRunning = DownloadManager.Jobs.Any(j => j.State is DownloadState.Downloading or DownloadState.Starting);
                        foreach (var j in DownloadManager.Jobs.ToList())
                            if (anyRunning) DownloadManager.Pause(j); else DownloadManager.Resume(j);
                    }
                    else if (DownloadManager.Jobs.Any(j => j.Active))
                        Confirm(PanelSide.Right, L10n.Get("CancelAllDownloads"), L10n.Get("CancelAll"), () => { foreach (var j in DownloadManager.Jobs.ToList()) DownloadManager.Cancel(j); });
                    return true;
                case PadButton.A when job != null && _dlCol == 0:
                    if (!job.Started && job.State == DownloadState.Queued) DownloadManager.StartNow(job);
                    else if (job.State == DownloadState.Paused) DownloadManager.Resume(job);
                    else if (job.State == DownloadState.Failed) DownloadManager.Retry(job);
                    else if (job.CanPause) DownloadManager.Pause(job);
                    else ShowToast(L10n.Get("SteamDownloadsCanTBePausedFromScarlettYet"));
                    return true;
                case PadButton.A or PadButton.X when job != null:
                    if (!job.Active) DownloadManager.Remove(job);
                    else Confirm(PanelSide.Right, L10n.Format("CancelDownloading0", job.Title), L10n.Get("CancelDownload"), () => DownloadManager.Cancel(job));
                    return true;
                // Before "move up": a job that failed for space may never have started.
                case PadButton.Y when job != null && NeedsSpace(job): OpenStorageToFreeSpace(); return true;
                case PadButton.Y when job != null && !job.Started: DownloadManager.MoveToFront(job); return true;
                default: return true;
            }
            UiSound.Play(ElementSoundKind.Focus);
            UpdateDownloadRows();
            return true;
        }

        /// <summary>Draws a rail of sections; the indicator glides to the selected (non-header) row. Returns the selectable rows.</summary>
        private static List<FrameworkElement> BuildRail(StackPanel rail, Border indicator, List<(string Label, string? Count, bool Header)> rows, int selected, Action<int> tapped)
        {
            var result = new List<FrameworkElement>();
            rail.Children.Clear();
            int entry = -1;
            double y = 0, selectedY = 0;
            foreach (var (label, count, header) in rows)
            {
                if (header)
                {
                    rail.Children.Add(new TextBlock { Text = label, FontSize = TypeRamp.Label, FontWeight = TypeRamp.SemiBold, Opacity = 0.55, Height = RailHeader, Padding = new Thickness(14, 12, 0, 0) });
                    y += RailHeader;
                    continue;
                }
                int index = ++entry;
                if (index == selected) selectedY = y;
                var row = new Grid
                {
                    Height = RailRow,
                    Margin = new Thickness(0, 0, 0, RailGap),
                    Padding = new Thickness(14, 0, 14, 0),
                    Background = new SolidColorBrush(Colors.Transparent),
                    BorderThickness = Shape.FocusRingThickness,
                    BorderBrush = new SolidColorBrush(Colors.Transparent),
                    CornerRadius = Shape.CornerMedium,
                    Children =
                    {
                        new TextBlock { Text = label, FontSize = TypeRamp.BodyLarge, FontWeight = TypeRamp.SemiBold, VerticalAlignment = VerticalAlignment.Center },
                    }
                };
                result.Add(row);
                if (count != null)
                    row.Children.Add(new TextBlock { Text = count, FontSize = TypeRamp.BodyLarge, Opacity = 0.6, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center });
                row.Tapped += (_, _) => tapped(index);
                rail.Children.Add(row);
                y += RailRow + RailGap;
            }
            indicator.Translation = new Vector3(0, (float)selectedY, 0);
            return result;
        }

        private void LibraryInput(PadButton b)
        {
            switch (b)
            {
                case PadButton.LT: SelectLibRail((_libRailIndex - 1 + _libRail.Count) % _libRail.Count); break;
                case PadButton.RT: SelectLibRail((_libRailIndex + 1) % _libRail.Count); break;
                case PadButton.X when !InDownloads && LibraryHasSort: OpenSortAndFilter(); break;
                case PadButton.Y when !InDownloads: BeginSearch(); break;
                case PadButton.B when !InDownloads && LibrarySearch.Query.Length > 0: LibrarySearch.Clear(); break;
                case PadButton.B: ShowTab(Tab.Home); break;
                default:
                    if (InDownloads) { if (!DownloadInput(b)) LeaveContent(b, hasRail: true); }
                    else if (!LibGrid.Handle(b))
                    {
                        if (b == PadButton.Up) SelectSearch();
                        else LeaveContent(b, hasRail: true);
                    }
                    break;
            }
        }

        private void SelectLibRail(int index)
        {
            _libRailIndex = index;
            BuildLibrary();
            UiSound.Play(ElementSoundKind.MoveNext);
        }

        private void Sort_Tapped(object sender, TappedRoutedEventArgs e) { if (LibraryHasSort) OpenSortAndFilter(); }

        /// <summary>Sorting and the store filter apply to the game lists (not Apps or Hidden).</summary>
        private bool LibraryHasSort => _libRailIndex >= 0 && _libRailIndex < _libRail.Count && _libRail[_libRailIndex].Kind is not (RailKind.Apps or RailKind.Hidden or RailKind.Achievements);

        /// <summary>Library → Achievements is in view (its tiles open a game's achievements rather than the game).</summary>
        private bool InAchievements => _tab == Tab.Library && _libRailIndex >= 0 && _libRailIndex < _libRail.Count && _libRail[_libRailIndex].Kind == RailKind.Achievements;

        private static string SortName(LibrarySort mode) => mode switch
        {
            LibrarySort.Alphabetical => L10n.Get("AZ"),
            LibrarySort.MostPlayed => L10n.Get("MostPlayed"),
            _ => L10n.Get("RecentlyPlayed"),
        };

        /// <summary>
        /// X in the Library: how the games are sorted and which store they're from. A applies a choice straight away
        /// (the list updates behind the panel); B closes it.
        /// </summary>
        private void OpenSortAndFilter()
        {
            var panel = new PadPanel(PanelSide.Right, L10n.Get("Library"), L10n.Get("SortAndFilter"));
            void Fill(int focus)
            {
                var rows = new List<PadRow> { PadRow.Section(L10n.Get("SortBy")) };
                foreach (var mode in new[] { LibrarySort.Recent, LibrarySort.Alphabetical, LibrarySort.MostPlayed })
                    rows.Add(new PadRow
                    {
                        Label = SortName(mode), Glyph = _sort == mode ? "\uE73E" : "",
                        Detail = mode == LibrarySort.MostPlayed ? L10n.Get("ByTimePlayedFromYourLaunchersAndScarlett") : null,
                        Invoke = () => { int at = panel.List.Index; _sort = mode; BuildLibrary(); UpdateFooter(); Fill(at); },
                    });
                rows.Add(PadRow.Section(L10n.Get("Store")));
                var stores = new List<GameSource?> { null };
                foreach (GameSource src in Enum.GetValues<GameSource>())
                    if (Entries.Any(e => e.Sources.Contains(src))) stores.Add(src);
                foreach (var store in stores)
                    rows.Add(new PadRow
                    {
                        Label = store is GameSource s ? StoreName(s) : L10n.Get("AllStores"), Glyph = _storeFilter == store ? "\uE73E" : "",
                        Invoke = () => { int at = panel.List.Index; _storeFilter = store; BuildLibrary(); UpdateFooter(); Fill(at); },
                    });
                panel.List.SetRows(rows, focus);
            }
            Fill(1 + Array.IndexOf(new[] { LibrarySort.Recent, LibrarySort.Alphabetical, LibrarySort.MostPlayed }, _sort));
            panel.SetHints(("A", L10n.Get("Choose")), ("B", L10n.Get("Done")));
            Push(panel);
        }

        // ── Game Pass: shelves (recommended, curated lists, genres) and the full list ──

        private Dictionary<string, List<string>> _gpLists = new();
        private List<StoreItem> _gpExtras = new();                  // e.g. coming soon (not in the catalog yet)
        private List<(string Title, List<StoreItem> Items)> _gpShelves = new();
        private bool _gpReady;
        private Task<List<StoreItem>>? _gpCatalogTask;
        private readonly FrontBlock _gpFront = new();
        private FrontPicks.GamePass<StoreItem>? _gpPicks;
        private int _gpLeavingIndex, _gpComingIndex;

        // The Store needs the base catalog too. Share it if both tabs are opened while it loads.
        private Task<List<StoreItem>> LoadGamePassCatalogAsync(bool force = false) =>
            _gpCatalogTask is { IsCompleted: false } && !force ? _gpCatalogTask : (_gpCatalogTask = StoreCatalog.GamePassAsync(force));

        private async void EnsureGamePassLoaded(bool force = false)
        {
            if (_gpLoaded && !_gpReady) return;
            if (_gpLoaded && !force)
            {
                if (GamePassSearch.Query.Length == 0) RefreshGamePassFront();
                return;
            }
            _gpLoaded = true;
            _gpReady = false;
            GpShelves.ShowHeader(false);
            UpdateGamePassLoading();
            GpCountText.Text = "";
            try
            {
                _gamePass = await LoadGamePassCatalogAsync(force);
                _gpLists = await StoreCatalog.GamePassListIdsAsync(force);
                var known = _gamePass.Select(i => i.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var missing = _gpLists.Values.SelectMany(v => v).Where(id => !known.Contains(id)).Distinct().ToList();
                _gpExtras = missing.Count > 0 ? await StoreCatalog.GamePassExtrasAsync(missing, force) : new();
            }
            catch (Exception ex) { DebugLogger.Log($"[GamePass] load failed: {ex.Message}"); }
            _gpReady = true;
            ShowGamePass();
            UpdateGamePassLoading();
        }

        private HashSet<string> InstalledStoreIds() =>
            LibraryService.Games.Where(g => g.StoreId != null).Select(g => g.StoreId!).ToHashSet(StringComparer.OrdinalIgnoreCase);

        private void ShowGamePass()
        {
            if (GamePassSearch.Query.Length > 0) { ShowGamePassResults(); return; }
            GpSearchResults.Visibility = Visibility.Collapsed;
            GpShelves.Visibility = Visibility.Visible;
            RefreshPresentation();
            var installed = InstalledStoreIds();
            var byId = _gamePass.Concat(_gpExtras).GroupBy(i => i.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var curated = _gpLists.ToDictionary(pair => pair.Key, pair => pair.Value.Where(byId.ContainsKey)
                .Select(id => byId[id]).DistinctBy(item => item.Id, StringComparer.OrdinalIgnoreCase).ToList());
            List<StoreItem> List(string title) => curated.GetValueOrDefault(title) ?? new();
            var popular = List("Most popular");
            var popularRank = popular.Select((i, n) => (i.Id, n)).ToDictionary(x => x.Id, x => x.n, StringComparer.OrdinalIgnoreCase);
            int Rank(StoreItem i) => popularRank.TryGetValue(i.Id, out var r) ? r : 1000;

            var shelves = new List<(string, List<StoreItem>)>();
            // Recommendations: genres of the games you play (Game Pass ones we know the genre of), most recent first.
            var genreWeight = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            StoreItem? recentGp = null;
            foreach (var g in LibraryService.Games.Where(g => !g.IsApp).OrderByDescending(g => g.LastPlayed).Take(15).Select((g, n) => (g, n)))
            {
                var match = _gamePass.FirstOrDefault(i => (g.g.StoreId != null && i.Id.Equals(g.g.StoreId, StringComparison.OrdinalIgnoreCase))
                                                          || UnifiedStore.Key(i.Title) == UnifiedStore.Key(g.g.MatchName));
                if (match?.Categories is not { Count: > 0 } cats) continue;
                recentGp ??= g.g.LastPlayed > 0 ? match : null;
                foreach (var c in cats) genreWeight[c] = genreWeight.GetValueOrDefault(c) + 1.0 / (1 + g.n * 0.3);
            }
            var notMine = _gamePass.Where(i => !installed.Contains(i.Id)).ToList();
            List<StoreItem> recommended = genreWeight.Count > 0
                ? notMine.Select(i => (i, score: (i.Categories ?? new()).Sum(c => genreWeight.GetValueOrDefault(c)) + (Rank(i) < 1000 ? 0.5 : 0)))
                         .Where(x => x.score > 0).OrderByDescending(x => x.score).ThenBy(x => Rank(x.i)).Select(x => x.i).Take(30).ToList()
                : new();
            if (recommended.Count < 10) recommended = recommended.Concat(popular.Concat(List("Recently added")).Where(i => !installed.Contains(i.Id))).Distinct().Take(30).ToList();
            shelves.Add((L10n.Get("RecommendedForYou"), recommended));
            if (recentGp?.Categories is { Count: > 0 } rc)
            {
                var played = LibraryService.Games.OrderByDescending(g => g.LastPlayed).First(g => UnifiedStore.Key(g.MatchName) == UnifiedStore.Key(recentGp.Title) || g.StoreId == recentGp.Id);
                var similar = notMine.Where(i => i.Id != recentGp.Id && i.Categories != null && i.Categories.Intersect(rc).Any()).OrderBy(Rank).Take(30).ToList();
                if (similar.Count >= 4) shelves.Add((L10n.Format("BecauseYouPlayed0", played.Name), similar));
            }
            _gpLeavingIndex = _gpComingIndex = -1;
            foreach (var (title, _) in StoreCatalog.GamePassLists)
                if (List(title) is { Count: > 0 } l)
                {
                    if (title == "Leaving soon") _gpLeavingIndex = shelves.Count;
                    if (title == "Coming soon") _gpComingIndex = shelves.Count;
                    shelves.Add((UnifiedStore.ShelfLabel(title), l));
                }

            // Genres, biggest first
            foreach (var genre in _gamePass.SelectMany(i => (i.Categories ?? new()).Take(1)).GroupBy(c => c, StringComparer.OrdinalIgnoreCase)
                                           .Where(g => g.Count() >= 6).OrderByDescending(g => g.Count()).Select(g => g.Key).Take(8))
                shelves.Add((UnifiedStore.ShelfLabel(genre), _gamePass.Where(i => i.Categories?.FirstOrDefault()?.Equals(genre, StringComparison.OrdinalIgnoreCase) == true).OrderBy(Rank).ThenBy(i => i.Title).ToList()));

            shelves.Add((L10n.Get("AllGames"), _gamePass));
            _gpShelves = shelves;

            _gpPicks = _gpReady && _gamePass.Count > 0
                ? FrontPicks.ForGamePass(List, recommended, item => item.Id, item => installed.Contains(item.Id), item => item.ReleaseDate, DateOnly.FromDateTime(DateTime.Today))
                : null;
            RefreshGamePassFront(installed);
            GpShelves.ShowHeader(_gpReady);

            var view = new List<Shelf>();
            for (int n = 0; n < shelves.Count; n++)
            {
                var (title, items) = shelves[n];
                bool ranked = ReferenceEquals(items, popular);
                int limit = ranked ? 10 : ShelfPreview;
                var tiles = items.Take(limit).ToList();
                if (ranked || items.Count > limit) tiles.Add(GpViewAllTile(n, items.Count));
                view.Add(new Shelf(title, tiles, RankedCovers: ranked));
            }
            GpShelves.SetShelves(view, L10n.Get("CouldntLoadTheGamePassCatalog"), item => GpBadge(item, installed));
        }

        private static StoreItem GpViewAllTile(int index, int count) =>
            new() { Id = $"gpall:{index}", Title = L10n.Format("ViewAll0", count) };

        private void RefreshGamePassFront(HashSet<string>? installed = null)
        {
            installed ??= InstalledStoreIds();
            var today = DateOnly.FromDateTime(DateTime.Today);
            FrontCard? feature = null;
            FrontPanel? leaving = null, coming = null;
            if (_gpPicks is { } picks)
            {
                if (picks.Feature is { } pick)
                {
                    string label = pick.Shelf == "RecommendedForYou" ? L10n.Get("RecommendedForYou") : UnifiedStore.ShelfLabel(pick.Shelf);
                    string detail = L10n.Get("IncludedWithGamePass");
                    if (pick.Game.Categories?.FirstOrDefault() is string category)
                        detail += " · " + UnifiedStore.ShelfLabel(category);
                    feature = new FrontCard(pick.Game, Label: label, Detail: detail, Dot: true);
                }

                FrontPanel? Panel(int index, List<StoreItem> rows, bool showDates)
                {
                    if (index < 0 || rows.Count == 0) return null;
                    var (title, items) = _gpShelves[index];
                    var cards = rows.Select(item => new FrontCard(item,
                        Detail: GpDownloadBadge(item) ?? (!showDates && installed.Contains(item.Id) ? L10n.Get("Installed")
                            : item.Categories?.FirstOrDefault() is string category ? UnifiedStore.ShelfLabel(category) : null),
                        Date: showDates ? FrontPicks.UpcomingDate(item.ReleaseDate, today) : null)).ToList();
                    return new FrontPanel(title, GpViewAllTile(index, items.Count), cards);
                }

                leaving = Panel(_gpLeavingIndex, picks.Leaving, false);
                coming = Panel(_gpComingIndex, picks.Coming, true);
            }
            _gpFront.Update(new(feature, Middle: leaving, Right: coming));
            if (GamePassSearch.Query.Length == 0 && _gpReady)
            {
                int count = _gamePass.Count(item => installed.Contains(item.Id));
                GpCountText.Text = _gamePass.Count == 0 ? "" : count == 0 ? L10n.Format("GameCount", _gamePass.Count)
                    : L10n.Format("GamePassCountInstalled", _gamePass.Count, count);
            }
        }

        private static string? GpDownloadBadge(StoreItem item) =>
            DownloadManager.Find(item) is { Active: true } job ? job.Badge : null;

        private string? GpBadge(StoreItem s) => GpBadge(s, InstalledStoreIds());

        private string? GpBadge(StoreItem s, HashSet<string> installed)
        {
            if (s.Id.StartsWith("gpall:")) return null;
            if (GpDownloadBadge(s) is string badge) return badge;
            if (installed.Contains(s.Id)) return L10n.Get("Installed");
            if (_gpLists.TryGetValue("Coming soon", out var soon) && soon.Contains(s.Id)) return L10n.Get("ComingSoon");
            if (_gpLists.TryGetValue("Leaving soon", out var leaving) && leaving.Contains(s.Id)) return L10n.Get("LeavingSoon");
            return null;
        }

        private void OnGpActivated(StoreItem tile)
        {
            if (tile.Id.StartsWith("gpall:"))
            {
                var (title, items) = _gpShelves[int.Parse(tile.Id["gpall:".Length..])];
                OpenGamePassGrid(title, items);
                return;
            }
            OpenGamePassItem(tile);
        }

        /// <summary>The game page for a Game Pass game (install with Game Pass, or play if installed).</summary>
        private void OpenGamePassItem(StoreItem s)
        {
            var key = UnifiedStore.Key(s.Title);
            bool inCatalog = _gamePass.Any(i => i.Id == s.Id);
            if (!_storeGames.TryGetValue(key, out var g))
            {
                g = new StoreGame { Key = key, Title = s.Title, CoverUrl = s.CoverUrl, HeroUrl = s.HeroUrl, WideUrl = s.WideUrl, Description = s.Description };
                _storeGames[key] = g;
            }
            if (inCatalog && !g.Offers.Any(o => o.GamePass))
                g.Offers.Add(new StoreOffer { Source = GameSource.Xbox, GamePass = true, PriceText = "Game Pass", Item = s });
            g.Description ??= s.Description;
            OpenStoreProduct(g);
        }

        /// <summary>A full grid of Game Pass games (a shelf's "View all", or every game).</summary>
        private void OpenGamePassGrid(string title, List<StoreItem> list)
        {
            var installed = InstalledStoreIds();
            var items = list.Select(item => StoreCover(item, GpBadge(item, installed) ?? ""));
            OpenCatalogGrid<StoreItem>(L10n.Get("GamePass"), L10n.Format("Text01Games", title, list.Count), items, OpenGamePassItem);
        }

        private static CoverItem StoreCover(StoreItem s, string badge) => new()
        {
            Title = s.Title, Tag = s, Badge = badge,
            Artwork = () => ArtworkService.StoreArtAsync(s.CoverUrl, s.Title, ArtKind.Cover, $"store_{s.Source}_{s.Id}_cover"),
        };

        private void GamePassInput(PadButton b)
        {
            bool searching = GamePassSearch.Query.Length > 0;
            switch (b)
            {
                case PadButton.Y: BeginSearch(); break;
                case PadButton.X: OpenGamePassGrid(L10n.Get("AllGames"), _gamePass); break;
                case PadButton.B when searching: GamePassSearch.Clear(); break;
                case PadButton.B: ShowTab(Tab.Home); break;
                default:
                    if (!(searching ? GpSearchResults.Handle(b) : GpShelves.Handle(b)))
                    {
                        if (b == PadButton.Up) SelectSearch();
                        else LeaveContent(b, hasRail: false);
                    }
                    break;
            }
        }

        private void ShowGamePassResults()
        {
            string query = GamePassSearch.Query;
            var matches = _gamePass.Concat(_gpExtras)
                .Where(game => LibraryCatalog.MatchesSearch(game.Title, query))
                .DistinctBy(game => game.Id, StringComparer.OrdinalIgnoreCase)
                .OrderBy(game => game.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
            GpShelves.Visibility = Visibility.Collapsed;
            GpSearchResults.Visibility = Visibility.Visible;
            RefreshPresentation();
            GpSearchResults.SetColumns(6, 150, 232);
            GpSearchResults.SetItems(matches.Select(game => StoreCover(game, GpBadge(game) ?? "")).ToList(),
                _gpReady ? L10n.Format("NoMatchesFor0", query) : L10n.Get("LoadingGamePass"), GpSearchResults.Current?.Tag);
            GpCountText.Text = L10n.Format(matches.Count == 1 ? "OneResult" : "ResultCount", matches.Count);
            UpdateFooter();
        }

        // ── Search bars (Library, Game Pass, Store) ─────────────────────
        // Moving onto a search bar only puts the cursor there; A starts typing and brings up the keyboard. Y does both.

        private bool _searchSelected;

        private bool SearchEditing => _tab switch
        {
            Tab.Library => LibrarySearch.IsEditing,
            Tab.GamePass => GamePassSearch.IsEditing,
            Tab.Store => SearchFocused,
            _ => false,
        };

        /// <summary>The cursor is on the current page's search bar (typing or not), so the page's own ring steps aside.</summary>
        private bool CursorOnSearch => (_searchSelected || SearchEditing) && _tab is Tab.Library or Tab.GamePass or Tab.Store;

        private void SelectSearch()
        {
            _searchSelected = true;
            _zone = Zone.Content;
            RefreshFocusVisuals();
            UpdateFooter();
            UiSound.Play(ElementSoundKind.Focus);
        }

        private void BeginSearch()
        {
            if (!_searchSelected) SelectSearch();
            switch (_tab)
            {
                case Tab.Library: LibrarySearch.Begin(); break;
                case Tab.GamePass: GamePassSearch.Begin(); break;
                case Tab.Store: OpenStoreSearch(); break;
            }
            UpdateFooter();
        }

        /// <summary>Off the search bar: back to the games, or on up to the header.</summary>
        private void LeaveSearch(bool toHeader)
        {
            bool editing = SearchEditing;
            _searchSelected = false;
            if (editing)
            {
                OnScreenKeyboard.Hide();
                // The page itself takes focus back (Root is a plain Grid and can't, which left the box focused).
                Focus(FocusState.Programmatic);
            }
            if (toHeader) SetZone(Zone.Header, HeaderItems().Count - 1);
            else SetZone(Zone.Content);
        }

        private void SelectCatalogContent()
        {
            if (CursorOnSearch) { LeaveSearch(false); return; }
            // Keep arrow keys on the page's controller path after a pointer selection inside a ScrollViewer.
            Focus(FocusState.Programmatic);
            if (_zone != Zone.Content) SetZone(Zone.Content);
        }

        /// <summary>Drop the search bar's cursor without moving anywhere (switching pages).</summary>
        private void ResetSearchCursor()
        {
            if (SearchEditing) { OnScreenKeyboard.Hide(); Focus(FocusState.Programmatic); }
            _searchSelected = false;
        }

        private bool CatalogSearchInput(PadButton button)
        {
            if (!CursorOnSearch) return false;
            if (SearchEditing)
            {
                if (button is PadButton.LB or PadButton.RB) return false;
                if (_tab == Tab.Store && button == PadButton.A) _ = RunSearchAsync(StoreSearchBox.Text, 0);
                if (button is PadButton.A or PadButton.B or PadButton.Down) LeaveSearch(false);
                else if (button == PadButton.Up) LeaveSearch(true);
                return true;
            }
            switch (button)
            {
                case PadButton.A or PadButton.Y: BeginSearch(); return true;
                case PadButton.B or PadButton.Down: LeaveSearch(false); return true;
                case PadButton.Up: LeaveSearch(true); return true;
                case PadButton.Left or PadButton.Right: return true;
                default: return false; // bumpers, X, Menu and View work as usual
            }
        }

        // ── Loading screens (Library, Game Pass) ────────────────────────

        private void UpdateGamePassLoading()
        {
            bool loading = LauncherIsActive && _tab == Tab.GamePass && _gpLoaded && !_gpReady;
            GpLoading.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
            GpLoadingSpinner.IsActive = loading;
        }

        private static Game? InstalledFor(StoreItem s) => LibraryService.Games.FirstOrDefault(g =>
            (s.Source == GameSource.Xbox && g.StoreId != null && g.StoreId.Equals(s.Id, StringComparison.OrdinalIgnoreCase)) ||
            (s.Source != GameSource.Xbox && g.Source == s.Source && g.SourceId == s.Id));

        /// <summary>Play it if installed, show its download if one is running, otherwise download it in Scarlett.</summary>
        private async Task GetStoreItemAsync(StoreItem s)
        {
            if (InstalledFor(s) is Game installed) { OpenLaunch(installed); return; }
            if (DownloadManager.Find(s) is DownloadJob job && job.Active) { OpenOptions(); return; }
            if (s.Source == GameSource.Epic)
            {
                try { _epicSignedIn = await Legendary.IsSignedInAsync(); }
                catch { _epicSignedIn = false; }
                if (!_epicSignedIn)
                {
                    OpenEpicSignIn(() => StartStoreDownload(s));
                    return;
                }
            }
            StartStoreDownload(s);
        }

        private void StartStoreDownload(StoreItem s)
        {
            if (DownloadManager.Find(s) is { Active: true }) return;
            UiSound.Play(ElementSoundKind.Invoke);
            DownloadManager.Start(s);
            ShowToast(L10n.Format("Downloading0", s.Title));
        }

        /// <summary>Keep tile badges, the Downloads section and the header indicator in sync with downloads.</summary>
        private void OnDownloadsChanged()
        {
            var installed = InstalledStoreIds();
            GpShelves.UpdateBadges(item => GpBadge(item, installed));
            RefreshGamePassFront(installed);
            RefreshStorePrices();
            if (_product != null) UpdateProductButtons();
            if (!LauncherIsActive || _tab != Tab.Library) _libraryDirty = true;
            else if (InDownloads)
            {
                if (_dlRows.Count == DownloadManager.Jobs.Count && _dlRows.All(r => DownloadManager.Jobs.Contains(r.Job))) UpdateDownloadRows();
                else BuildLibrary();
            }
            else if (_tab == Tab.Library) BuildLibRail();

            var active = DownloadManager.ActiveJobs.ToList();
            DownloadIndicator.Visibility = active.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (active.Count > 0)
                DownloadIndicatorText.Text = active.Count == 1 ? active[0].Badge : $"{active.Count} · {active.Average(j => j.Progress):P0}";
        }

        // ── Store ───────────────────────────────────────────────────────
        // Shelves per store; A opens a product page. Owned/Game Pass games install in Scarlett;
        // only "Buy" opens the store, at checkout.

        /// <summary>Owned-but-not-installed games (for Library → All games), loaded in the background at startup.</summary>
        private async Task LoadOwnedAsync(bool force = false)
        {
            await Task.WhenAll(LoadOwnedFrom(GameSource.Steam, StoreCatalog.SteamOwnedAsync(force)),
                LoadOwnedFrom(GameSource.Epic, StoreCatalog.EpicOwnedAsync(force)));
        }

        /// <summary>
        /// The Steam session arrived after the library loaded (it comes with the Friends page): read the full Steam library
        /// again, since the first pass could only see what Steam caches on this PC.
        /// </summary>
        private bool _steamOwnedWithSession;

        private async Task RefreshSteamOwnedWithSessionAsync()
        {
            if (_steamOwnedWithSession || !SteamCommunity.HasSession) return;
            _steamOwnedWithSession = true;
            await LoadOwnedFrom(GameSource.Steam, StoreCatalog.SteamOwnedAsync(force: true));
        }

        private async Task LoadOwnedFrom(GameSource source, Task<List<StoreItem>> fetch)
        {
            {
                try
                {
                    var games = await fetch;
                    _owned[source] = games;
                    _entries = null;
                    BuildLibrary();
                    if (_pageOpen) RefreshGamePage();
                }
                catch (Exception ex) { DebugLogger.Log($"[Library] {source} owned games failed: {ex.GetType().Name}"); }
            }
        }

    }
}
