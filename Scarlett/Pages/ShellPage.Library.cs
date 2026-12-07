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
        private enum RailKind { Installed, AllGames, Emulated, Favourites, Recent, Storefronts, Storefront, Collections, Collection, Apps, Downloads, Hidden }

        private List<LibraryEntry>? _entries;
        private List<LibraryEntry> Entries => _entries ??= BuildEntries();
        private bool _libraryDirty = true;
        private RailKind? _pendingLibraryRail;
        private string? _activeLibrarySection;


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
                    if (t.Status == TaskStatus.RanToCompletion && t.Result != null) icon.Image = new BitmapImage { UriSource = new Uri(t.Result), DecodePixelWidth = 32 };
                }), TaskScheduler.Default);
            return _storeIcons[source] = icon;
        }

        private static string StoreName(GameSource s) => s switch
        {
            GameSource.Steam => "Steam", GameSource.Xbox => "Xbox", GameSource.Epic => "Epic Games", GameSource.Gog => "GOG", _ => "Added by you",
        };

        /// <summary>A Library rail entry: a games filter (by source), Apps, or Downloads.</summary>
        private sealed record RailEntry(string Label, RailKind Kind, GameSource? Source)
        {
            public string Key => Source is { } source ? $"store:{source}" :
                Kind == RailKind.Collection ? $"collection:{Label}" : Kind.ToString();
            public bool Category => Kind is RailKind.Storefronts or RailKind.Collections;
        }

        private const double RailRow = 42, RailGap = 6, RailHeader = 34;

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
        private Task<List<StoreItem>>? _gpCatalogTask;
        private Task<List<StoreItem>> LoadGamePassCatalogAsync(bool force = false) => _gpCatalogTask is { IsCompleted: false } && !force ? _gpCatalogTask : (_gpCatalogTask = StoreCatalog.GamePassAsync(force));
        private readonly Dictionary<GameSource, List<StoreItem>> _owned = new();

        private void ApplyLibraryCardSize()
        {
            LibGrid.SetRetroList(SettingsStore.Data.BladesLayout);
            if (SettingsStore.Data.BladesLayout) return;
            switch (SettingsStore.Data.LibraryCardSize)
            {
                case -1: LibGrid.SetAspectColumns(8, 150d / 232); break;
                case 1: LibGrid.SetAspectColumns(4, 150d / 232); break;
                default: LibGrid.SetColumns(6, 150, 232); break;
            }
            if (LibGrid.IsLoaded) DispatcherQueue.TryEnqueue(() => LibGrid.BringIntoView(animate: false));
        }

        private void InitLibraryAndStores()
        {
            ApplyLibraryCardSize();
            LibGrid.Activated += item =>
            {
                if (item.Tag is LibraryEntry e) OpenLaunchEntry(e);
                else if (item.Tag is Game g) OpenLaunch(g);
                else if (item.Tag is string s && s.StartsWith("add:")) OpenAddPicker(isApp: s == "add:app");
            };
            GpShelves.Activated += OnGpActivated;
            GpSearchResults.Activated += item => { if (item.Tag is StoreItem game) OpenGamePassItem(game); };
            StoreShelves.Activated += OnShelfActivated;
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

        private void BuildLibraryCore()
        {
            var settings = SettingsStore.Data;
            string? selected = _pendingLibraryRail?.ToString() ?? _activeLibrarySection ?? settings.LibrarySection;
            _pendingLibraryRail = null;
            _libRail.Clear();
            _libRail.Add(new("Installed", RailKind.Installed, null));
            _libRail.Add(new("All games", RailKind.AllGames, null));
            _libRail.Add(new(L10n.Get("Emulated"), RailKind.Emulated, null));
            _libRail.Add(new("Favourites", RailKind.Favourites, null));
            _libRail.Add(new("Recently played", RailKind.Recent, null));
            _libRail.Add(new("Storefronts", RailKind.Storefronts, null));
            if (!settings.LibraryStorefrontsCollapsed)
            {
                var detected = Entries.SelectMany(e => e.Sources).ToHashSet();
                foreach (var source in OrderedStorefronts())
                    if (!settings.LibraryHiddenStores.Contains(source) &&
                        (!settings.LibraryHideEmptyStores || detected.Contains(source)))
                        _libRail.Add(new(source == GameSource.Xbox ? "Xbox / Game Pass" : StoreName(source), RailKind.Storefront, source));
            }
            _libRail.Add(new("Custom collections", RailKind.Collections, null));
            if (!settings.LibraryCollectionsCollapsed)
                foreach (string name in settings.LibraryCollections.Keys.OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase))
                    _libRail.Add(new(name, RailKind.Collection, null));
            _libRail.Add(new("All apps", RailKind.Apps, null));
            _libRail.Add(new("Downloads", RailKind.Downloads, null));
            if (LibraryService.Hidden.Count > 0) _libRail.Add(new("Hidden", RailKind.Hidden, null));

            int index = _libRail.FindIndex(row => row.Key == selected);
            _libRailIndex = index >= 0 ? index : 0;
            var entry = _libRail[_libRailIndex];
            _activeLibrarySection = entry.Key;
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
            if (entry.Kind == RailKind.Hidden)
            {
                var hidden = LibraryService.Hidden.Where(g => LibraryCatalog.MatchesSearch(g.Name, query)).ToList();
                foreach (var g in hidden)
                {
                    var item = new CoverItem { Title = g.Name, Tag = g, Badge = L10n.Get("Hidden"), Opacity = 0.7, Artwork = () => CoverArtAsync(g) };
                    items.Add(item);
                }
                count = hidden.Count;
                LibCountText.Text = (count == 1 ? "1 hidden" : $"{count} hidden") + "  ·  ≡ Options → Show in library";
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
                LibCountText.Text = count == 1 ? "1 app" : $"{count} apps";
            }
            else
            {
                bool searchAll = query.Length > 0 && settings.LibrarySearchAll;
                var shown = FilterLibrary(entry, query, searchAll).ToList();
                foreach (var e in shown)
                {
                    var item = new CoverItem
                    {
                        Title = e.Name, Tag = e, Opacity = e.IsInstalledAt(searchAll ? null : entry.Source) ? 1 : 0.45,
                        Badge = e.IsInstalledAt(searchAll ? null : entry.Source) ? "" : "Not installed",
                        StoreIcons = settings.LibraryHideStoreBadges ? new() : e.Sources.Where(StoreIconUrls.ContainsKey).Select(MakeStoreIcon).ToList(),
                        Artwork = e.Primary is Game game ? () => CoverArtAsync(game) : e.Owned.FirstOrDefault() is StoreItem owned
                            ? () => ArtworkService.StoreArtAsync(owned.CoverUrl, e.MatchName, ArtKind.Cover, $"store_{owned.Source}_{owned.Id}_cover") : null,
                    };
                    items.Add(item);
                }
                if (query.Length == 0 && entry.Kind is (RailKind.AllGames or RailKind.Installed))
                    items.Add(new CoverItem { Title = L10n.Get("AddAGame"), Icon = "\uE710", Tag = "add:game" });
                count = shown.Count;
                var filter = searchAll ? "All games" : entry.Label;
                LibCountText.Text = (count == 1 ? "1 game" : $"{count} games") + "  ·  " + filter;
            }
            LibGrid.SetItems(items, query.Length > 0 ? $"No matches for “{query}”" :
                entry.Kind == RailKind.Apps ? L10n.Get("NoAppsYet") : entry.Kind == RailKind.Hidden ? L10n.Get("NothingHidden") : L10n.Get("NoGamesHereYet"), focusTag);
            bool games = entry.Kind is not (RailKind.Apps or RailKind.Hidden);
            SortHint.Visibility = games ? Visibility.Visible : Visibility.Collapsed;
            SortText.Text = SortName(entry.Kind == RailKind.Recent ? LibrarySort.Recent : _sort);
        }

        private static async Task<string?> CoverArtAsync(Game game) =>
            await ArtworkService.GetAsync(game, ArtKind.Cover) ?? await ArtworkService.GetAsync(game, ArtKind.Landscape);

        private void BuildLibRail()
        {
            var settings = SettingsStore.Data;
            var rows = new List<(string, string?, bool)> { ("Games", null, true) };
            foreach (var r in _libRail)
            {
                if (r.Kind == RailKind.Apps) rows.Add(("Apps", null, true));
                if (r.Kind == RailKind.Downloads) rows.Add(("Manage", null, true));
                string? detail = r.Kind switch
                {
                    RailKind.Storefronts => settings.LibraryStorefrontsCollapsed ? "+" : "−",
                    RailKind.Collections => settings.LibraryCollectionsCollapsed ? "+" : "−",
                    _ when settings.LibraryHideCounts => null,
                    RailKind.Apps => LibraryService.Apps.Count(a => !LibraryService.IsHidden(a)).ToString(),
                    RailKind.Hidden => LibraryService.Hidden.Count.ToString(),
                    RailKind.Downloads => DownloadManager.Jobs.Count > 0 ? DownloadManager.Jobs.Count.ToString() : null,
                    _ => LibrarySectionEntries(r).Count(e => e.IsInstalledAt(r.Source) || !InstalledOnly(r)).ToString(),
                };
                rows.Add((r.Label, detail, false));
            }
            _libRailRows = BuildRail(LibRail, LibRailIndicator, rows, _libRailIndex, i =>
            {
                bool category = _libRail[i].Category;
                SelectLibRail(i);
                if (category) ToggleLibraryCategory();
            });
            for (int i = 0; i < _libRail.Count; i++)
            {
                var entry = _libRail[i];
                if (_libRailRows[i] is not Grid row) continue;
                if (entry.Kind is RailKind.Storefront or RailKind.Collection)
                    row.Children[0].SetValue(FrameworkElement.MarginProperty, new Thickness(20, 0, 0, 0));
                if (entry.Source is GameSource source && StoreIconUrls.ContainsKey(source))
                {
                    var logo = new Image { Width = 16, Height = 16, HorizontalAlignment = HorizontalAlignment.Left };
                    logo.SetBinding(Image.SourceProperty, new Microsoft.UI.Xaml.Data.Binding
                    {
                        Source = MakeStoreIcon(source), Path = new PropertyPath(nameof(StoreIcon.Image)),
                    });
                    row.Children.Add(logo);
                }
            }
            RefreshFocusVisuals();
            if (_zone == Zone.Rail) _libRailRows[_libRailIndex].StartBringIntoView();
        }

        private static List<GameSource> OrderedStorefronts() =>
            SettingsStore.Data.LibraryStoreOrder.Where(source => Enum.IsDefined(source))
                .Concat(Enum.GetValues<GameSource>()).Distinct().ToList();

        private bool InstalledOnly(RailEntry row) => row.Kind == RailKind.Installed ||
            row.Source is GameSource source && SettingsStore.Data.LibraryInstalledStores.Contains(source);

        private IEnumerable<LibraryEntry> LibrarySectionEntries(RailEntry row)
        {
            var settings = SettingsStore.Data;
            return row.Kind switch
            {
                RailKind.Emulated => Entries.Where(e => e.Emulated),
                RailKind.Favourites => Entries.Where(e => settings.LibraryFavourites.Contains(e.Key)),
                RailKind.Recent => Entries.Where(e => e.LastPlayed > 0),
                RailKind.Collection => Entries.Where(e => settings.LibraryCollections[row.Label].Contains(e.Key)),
                RailKind.Storefront => Entries.Where(e => e.Sources.Contains(row.Source!.Value)),
                _ => Entries,
            };
        }

        private IEnumerable<LibraryEntry> FilterLibrary(RailEntry row, string query, bool searchAll)
        {
            var entries = searchAll ? Entries : LibrarySectionEntries(row);
            var source = searchAll ? null : row.Source;
            if (!searchAll && InstalledOnly(row)) entries = entries.Where(e => e.IsInstalledAt(source));
            return LibraryCatalog.FilterAndSort(entries, query, true, source,
                row.Kind == RailKind.Recent && !searchAll ? LibrarySort.Recent : _sort, PlayStats.SecondsPlayed);
        }

        private void ToggleLibraryCategory()
        {
            var data = SettingsStore.Data;
            switch (_libRail[_libRailIndex].Kind)
            {
                case RailKind.Storefronts: data.LibraryStorefrontsCollapsed = !data.LibraryStorefrontsCollapsed; break;
                case RailKind.Collections: data.LibraryCollectionsCollapsed = !data.LibraryCollectionsCollapsed; break;
                default: return;
            }
            SettingsStore.Save();
            BuildLibrary();
        }

        private Border? _downloadSleep;
        private TextBlock? _downloadSleepText;

        private bool InDownloads => _tab == Tab.Library && _libRailIndex >= 0 && _libRailIndex < _libRail.Count && _libRail[_libRailIndex].Kind == RailKind.Downloads;

        // ── Library → Downloads ─────────────────────────────────────────

        private int _dlRow;   // -1 = "Pause all / Cancel all" bar, 0.. = downloads
        private int _dlCol;   // 0 = pause/resume, 1 = cancel
        private readonly List<(DownloadJob Job, Border Frame, TextBlock Status, ProgressBar Bar, Border Pause, TextBlock PauseText, FontIcon PauseIcon, Border Cancel)> _dlRows = new();
        private Border? _pauseAll, _cancelAll;
        private TextBlock? _pauseAllText;

        private void ShowDownloads()
        {
            _pendingLibraryRail = RailKind.Downloads;
            _libraryDirty = true;
            ShowTab(Tab.Library);
        }

        private static Border ActionButton(string glyph, string label, out TextBlock text, out FontIcon icon, Action tapped)
        {
            icon = new FontIcon { Glyph = glyph, FontSize = 14 };
            text = new TextBlock { Text = label, FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            var b = new Border
            {
                Height = 40, Padding = new Thickness(14, 0, 16, 0), CornerRadius = new CornerRadius(20),
                Background = new SolidColorBrush(ColorHelper.FromArgb(0x24, 255, 255, 255)),
                BorderThickness = new Thickness(2), BorderBrush = new SolidColorBrush(Colors.Transparent),
                Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { icon, text } },
            };
            if (SettingsStore.Data.BladesLayout)
            {
                b.CornerRadius = new CornerRadius(6);
                b.Background = RetroGloss(BladeBrush(0xFF537D31).Color);
                text.Foreground = icon.Foreground = BladeBrush(0xFFFFFFFF);
            }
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
            LibCountText.Text = jobs.Count == 0 ? "" : active == 1 ? "1 download" : $"{active} downloads";

            _pauseAll = ActionButton("\uE769", "Pause all", out _pauseAllText, out _, () => { _dlRow = -1; _dlCol = 0; DownloadInput(PadButton.A); });
            _cancelAll = ActionButton("\uE711", "Cancel all", out _, out _, () => { _dlRow = -1; _dlCol = 1; DownloadInput(PadButton.A); });
            _downloadSleep = ActionButton("\uE708", "Download and Sleep",
                out _downloadSleepText, out _, () => { _dlRow = -1; _dlCol = 2; OpenDownloadSleep(); UpdateDownloadRows(); });
            var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 0, 0, 6),
                Children = { _pauseAll, _cancelAll, _downloadSleep } };
            DownloadsList.Children.Add(bar);

            if (jobs.Count == 0)
            {
                bar.Opacity = 0.4;
                DownloadsList.Children.Add(new TextBlock
                {
                    Text = L10n.Get("NothingDownloadingPickGameGamePass"),
                    FontSize = 16, Opacity = 0.75, TextWrapping = TextWrapping.WrapWholeWords, Margin = new Thickness(0, 30, 0, 0),
                });
                UpdateDownloadRows();
                return;
            }

            for (int i = 0; i < jobs.Count; i++)
            {
                var job = jobs[i];
                bool big = i == 0;
                if (i == 1) DownloadsList.Children.Add(new TextBlock { Text = L10n.Get("UpNext"), FontSize = 13, FontWeight = FontWeights.SemiBold, Opacity = 0.6, Margin = new Thickness(4, 12, 0, 0) });

                var art = new Image { Stretch = Stretch.UniformToFill };
                var artBox = new Grid
                {
                    Width = big ? 320 : 128, Height = big ? 180 : 72, CornerRadius = new CornerRadius(8),
                    Background = new SolidColorBrush(ColorHelper.FromArgb(255, 0x2A, 0x2E, 0x31)), Children = { art },
                };
                var url = job.Item.HeroUrl ?? job.Item.CoverUrl;
                if (url != null)
                    _ = ArtworkService.GetUrlAsync(url, $"store_{job.Source}_{job.Item.Id}_{(job.Item.HeroUrl != null ? "hero" : "cover")}")
                        .ContinueWith(t => DispatcherQueue.TryEnqueue(() => { if (t.Status == TaskStatus.RanToCompletion && t.Result != null) art.Source = new BitmapImage { UriSource = new Uri(t.Result), DecodePixelWidth = big ? 640 : 256 }; }), TaskScheduler.Default);

                var status = new TextBlock { FontSize = big ? 15 : 13, Opacity = 0.8, TextTrimming = TextTrimming.CharacterEllipsis };
                var progress = new ProgressBar { Height = big ? 6 : 4, Minimum = 0, Maximum = 1, Foreground = new SolidColorBrush(Colors.White), Background = new SolidColorBrush(ColorHelper.FromArgb(0x33, 255, 255, 255)) };
                if (SettingsStore.Data.BladesLayout)
                {
                    progress.Height = big ? 9 : 6;
                    progress.Foreground = BladeBrush(0xFFCEE68E);
                    progress.Background = BladeBrush(0xFF2A471D);
                }
                var info = new StackPanel { Spacing = big ? 10 : 6, VerticalAlignment = VerticalAlignment.Center };
                info.Children.Add(new TextBlock { Text = job.Item.Source == GameSource.Xbox ? "Xbox" : job.Item.Source.ToString(), FontSize = 12, Opacity = 0.6 });
                info.Children.Add(new TextBlock { Text = job.Title, FontSize = big ? 26 : 16, FontWeight = FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis });
                info.Children.Add(status);
                info.Children.Add(progress);

                int row = i;
                var pause = ActionButton("\uE769", "Pause", out var pauseText, out var pauseIcon, () => { _dlRow = row; _dlCol = 0; DownloadInput(PadButton.A); });
                var cancel = ActionButton("\uE711", "Cancel", out _, out _, () => { _dlRow = row; _dlCol = 1; DownloadInput(PadButton.A); });
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center, Children = { pause, cancel } };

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
                    Child = grid, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(2),
                    Background = new SolidColorBrush(ColorHelper.FromArgb(big ? (byte)0x1A : (byte)0x0D, 255, 255, 255)),
                };
                if (SettingsStore.Data.BladesLayout)
                {
                    frame.CornerRadius = new CornerRadius(6);
                    frame.Background = RetroGloss(BladeBrush(big ? 0xFF5E8736u : 0xFF4E752Du).Color);
                }
                DownloadsList.Children.Add(frame);
                _dlRows.Add((job, frame, status, progress, pause, pauseText, pauseIcon, cancel));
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
            if (_downloadSleepText != null) _downloadSleepText.Text = DownloadSleepMode.Active ? "End display-off mode" : "Download and Sleep";
            if (_downloadSleep != null) _downloadSleep.BorderBrush = content && _dlRow == -1 && _dlCol == 2 ? RingBrush : NoRing;

            for (int i = 0; i < _dlRows.Count; i++)
            {
                var (job, frame, status, bar, pause, pauseText, pauseIcon, cancel) = _dlRows[i];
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

                frame.BorderBrush = content && i == _dlRow ? new SolidColorBrush(ColorHelper.FromArgb(0x55, 255, 255, 255)) : NoRing;
                pause.BorderBrush = content && i == _dlRow && _dlCol == 0 ? RingBrush : NoRing;
                cancel.BorderBrush = content && i == _dlRow && _dlCol == 1 ? RingBrush : NoRing;
            }
            if (_dlRow >= 0 && _dlRow < _dlRows.Count)
                _dlRows[_dlRow].Frame.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = true, VerticalAlignmentRatio = 0.3 });
        }

        private void OpenDownloadSleep()
        {
            if (DownloadSleepMode.Active) { DownloadSleepMode.Cancel(); return; }
            var panel = new PadPanel(PanelSide.Right, "Download and Sleep", "Display-off download mode");
            bool requireCharger = true, shutdown = false;
            panel.List.SetRows(new[]
            {
                new PadRow { Label = "Require charger", Value = () => requireCharger ? "On" : "Off", Adjust = _ => requireCharger = !requireCharger },
                new PadRow { Label = "When downloads finish", Value = () => shutdown ? "Shut down" : "Windows sleep policy", Adjust = _ => shutdown = !shutdown },
                new PadRow { Label = "Turn display off", Detail = "Wake the display to end the session. Downloads can continue normally.",
                    Invoke = () =>
                    {
                        try
                        {
                            string? error = DownloadSleepMode.Start(DispatcherQueue, requireCharger, shutdown);
                            if (error != null) ShowToast(error);
                            else CloseAllPanels();
                        }
                        catch (Exception ex)
                        {
                            DebugLogger.Log($"[Downloads] display-off mode failed: {ex.Message}");
                            ShowToast("Could not start display-off downloads.");
                        }
                    } },
            });
            panel.SetHints(("←", "→"), ("A", "Select"), ("B", "Back"));
            Push(panel);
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
                case PadButton.Down when _dlRow < _dlRows.Count - 1: _dlRow++; _dlCol = Math.Min(_dlCol, 1); break;
                case PadButton.Left when _dlCol > 0: _dlCol--; break;
                case PadButton.Left: return false;
                case PadButton.Right when _dlCol < (_dlRow == -1 ? 2 : 1): _dlCol++; break;
                case PadButton.A when _dlRow == -1:
                    if (_dlCol == 2) { OpenDownloadSleep(); UpdateDownloadRows(); }
                    else if (_dlCol == 0)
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
                    rail.Children.Add(new TextBlock { Text = label, Foreground = Appearance.Brush(ThemeRole.Text, 0xFFFFFFFF), FontSize = 12, FontWeight = FontWeights.SemiBold, Opacity = 0.55, Height = RailHeader, Padding = new Thickness(14, 12, 0, 0) });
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
                    BorderThickness = new Thickness(2),
                    BorderBrush = new SolidColorBrush(Colors.Transparent),
                    CornerRadius = new CornerRadius(8),
                    Children =
                    {
                        new TextBlock { Text = label, Foreground = Appearance.Brush(ThemeRole.Text, 0xFFFFFFFF), FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, count == null ? 0 : 35, 0) },
                    }
                };
                result.Add(row);
                if (count != null)
                    row.Children.Add(new TextBlock { Text = count, Foreground = Appearance.Brush(ThemeRole.Text, 0xFFFFFFFF), FontSize = 15, Opacity = 0.6, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center });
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
            if (index < 0 || index >= _libRail.Count) return;
            _activeLibrarySection = _libRail[index].Key;
            if (!_libRail[index].Category && SettingsStore.Data.LibrarySection != _activeLibrarySection)
            {
                SettingsStore.Data.LibrarySection = _activeLibrarySection;
                SettingsStore.Save();
            }
            BuildLibrary();
            UiSound.Play(ElementSoundKind.MoveNext);
        }

        private void Sort_Tapped(object sender, TappedRoutedEventArgs e) { if (LibraryHasSort) OpenSortAndFilter(); }

        private static void ToggleMembership<T>(HashSet<T> items, T item)
        {
            if (!items.Add(item)) items.Remove(item);
        }

        private void AddLibraryOrganizeRows(List<PadRow> rows, LibraryEntry game)
        {
            var data = SettingsStore.Data;
            void Change(Action action)
            {
                action();
                SettingsStore.Save();
                CloseAllPanels();
                BuildLibrary();
            }
            rows.Add(new PadRow
            {
                Label = data.LibraryFavourites.Contains(game.Key) ? "Remove from favourites" : "Add to favourites",
                Invoke = () => Change(() => ToggleMembership(data.LibraryFavourites, game.Key)),
            });
            foreach (var (name, members) in data.LibraryCollections.OrderBy(pair => pair.Key, StringComparer.CurrentCultureIgnoreCase))
                rows.Add(new PadRow
                {
                    Label = members.Contains(game.Key) ? $"Remove from {name}" : $"Add to {name}",
                    Invoke = () => Change(() => ToggleMembership(members, game.Key)),
                });
        }

        private void OpenNewCollection()
        {
            var box = new TextBox { PlaceholderText = "Collection name", MaxLength = 60, Margin = new Thickness(0, 0, 0, 16) };
            var panel = new PadPanel(PanelSide.Right, "Custom collections", "New collection") { Extra = box };
            void SaveCollection()
            {
                string name = box.Text.Trim();
                var data = SettingsStore.Data;
                if (name.Length == 0 || data.LibraryCollections.Keys.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    ShowToast("Enter a unique collection name.");
                    return;
                }
                data.LibraryCollections.Add(name, new());
                data.LibraryCollectionsCollapsed = false;
                _activeLibrarySection = data.LibrarySection = $"collection:{name}";
                SettingsStore.Save();
                CloseAllPanels();
                BuildLibrary();
            }
            box.KeyDown += (_, e) =>
            {
                if (e.Key != Windows.System.VirtualKey.Enter) return;
                e.Handled = true;
                SaveCollection();
            };
            panel.List.SetRows(new List<PadRow>
            {
                new() { Label = L10n.Get("TypeAName"), Invoke = () => box.Focus(FocusState.Programmatic) },
                new() { Label = L10n.Get("Save"), Invoke = SaveCollection },
            });
            Push(panel);
        }

        private bool LibraryHasSort => _libRailIndex >= 0 && _libRailIndex < _libRail.Count && _libRail[_libRailIndex].Kind is not (RailKind.Apps or RailKind.Hidden);

        private static string SortName(LibrarySort mode) => mode switch
        {
            LibrarySort.Alphabetical => L10n.Get("AZ"),
            LibrarySort.MostPlayed => L10n.Get("MostPlayed"),
            LibrarySort.Installation => "Installation status",
            _ => L10n.Get("RecentlyPlayed"),
        };

        /// <summary>
        /// X in the Library: how the games are sorted and how the sidebar is configured. A applies a choice straight away
        /// (the list updates behind the panel); B closes it.
        /// </summary>
        private void OpenSortAndFilter()
        {
            var panel = new PadPanel(PanelSide.Right, L10n.Get("Library"), L10n.Get("SortAndFilter"));
            void Fill(int focus)
            {
                var rows = new List<PadRow> { PadRow.Section(L10n.Get("SortBy")) };
                foreach (var mode in Enum.GetValues<LibrarySort>())
                    rows.Add(new PadRow
                    {
                        Label = SortName(mode), Glyph = _sort == mode ? "\uE73E" : "",
                        Detail = mode == LibrarySort.MostPlayed ? L10n.Get("ByTimePlayedFromYourLaunchersAndScarlett") : null,
                        Invoke = () => { int at = panel.List.Index; _sort = mode; BuildLibrary(); UpdateFooter(); Fill(at); },
                    });
                var settings = SettingsStore.Data;
                var entry = _libRail[_libRailIndex];
                void Change(Action apply)
                {
                    apply();
                    SettingsStore.Save();
                    BuildLibrary();
                    Fill(panel.List.Index);
                }
                rows.Add(PadRow.Section("Library sidebar"));
                if (entry.Source is GameSource storefront)
                    rows.Add(new PadRow { Label = "Installed only in this storefront",
                        Value = () => settings.LibraryInstalledStores.Contains(storefront) ? "On" : "Off",
                        Invoke = () => Change(() => ToggleMembership(settings.LibraryInstalledStores, storefront)) });
                rows.Add(new PadRow { Label = "Search scope", Value = () => settings.LibrarySearchAll ? "Entire library" : "Current section",
                    Invoke = () => Change(() => settings.LibrarySearchAll = !settings.LibrarySearchAll) });
                rows.Add(new PadRow { Label = "Sidebar counts", Value = () => settings.LibraryHideCounts ? "Off" : "On",
                    Invoke = () => Change(() => settings.LibraryHideCounts = !settings.LibraryHideCounts) });
                rows.Add(new PadRow { Label = "Store logos on artwork", Value = () => settings.LibraryHideStoreBadges ? "Off" : "On",
                    Invoke = () => Change(() => settings.LibraryHideStoreBadges = !settings.LibraryHideStoreBadges) });
                rows.Add(new PadRow { Label = "Hide unused storefronts", Value = () => settings.LibraryHideEmptyStores ? "On" : "Off",
                    Invoke = () => Change(() => settings.LibraryHideEmptyStores = !settings.LibraryHideEmptyStores) });
                rows.Add(new PadRow { Label = "New collection", Invoke = OpenNewCollection });
                if (entry.Kind == RailKind.Collection)
                    rows.Add(new PadRow { Label = "Delete collection", Invoke = () =>
                        Confirm(PanelSide.Right, $"Delete {entry.Label}?", "Delete", () =>
                        {
                            settings.LibraryCollections.Remove(entry.Label);
                            _activeLibrarySection = settings.LibrarySection = RailKind.Collections.ToString();
                            SettingsStore.Save();
                            CloseAllPanels();
                            BuildLibrary();
                        }) });
                rows.Add(PadRow.Section("Storefront order and visibility"));
                foreach (var store in OrderedStorefronts())
                    rows.Add(new PadRow
                    {
                        Label = StoreName(store), Detail = "Left/right to move · A to show or hide",
                        Value = () => settings.LibraryHiddenStores.Contains(store) ? "Hidden" : "Shown",
                        Invoke = () => Change(() => ToggleMembership(settings.LibraryHiddenStores, store)),
                        Adjust = direction =>
                        {
                            var order = OrderedStorefronts();
                            int at = order.IndexOf(store);
                            int next = at + direction;
                            if (next < 0 || next >= order.Count) return;
                            (order[at], order[next]) = (order[next], order[at]);
                            settings.LibraryStoreOrder = order;
                            SettingsStore.Save();
                            BuildLibrary();
                            Fill(panel.List.Index + direction);
                        },
                    });
                panel.List.SetRows(rows, focus);
            }
            Fill(1 + Array.IndexOf(Enum.GetValues<LibrarySort>(), _sort));
            panel.SetHints(("A", L10n.Get("Choose")), ("B", L10n.Get("Done")));
            Push(panel);
        }

        // ── Game Pass: shelves (recommended, curated lists, genres) and the full list ──

        private Dictionary<string, List<string>> _gpLists = new();
        private List<StoreItem> _gpExtras = new();                  // e.g. coming soon (not in the catalog yet)
        private List<(string Title, List<StoreItem> Items)> _gpShelves = new();
        private bool _gpReady;

        private async void EnsureGamePassLoaded(bool force = false)
        {
            if (_gpLoaded && (!force || !_gpReady)) return;
            _gpLoaded = true;
            _gpReady = false;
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
            GpShelves.SetRetroStyle(SettingsStore.Data.BladesLayout);
            if (GamePassSearch.Query.Length > 0) { ShowGamePassResults(); return; }
            GpSearchResults.Visibility = Visibility.Collapsed;
            GpShelves.Visibility = Visibility.Visible;
            RefreshPresentation();
            var installed = InstalledStoreIds();
            var byId = _gamePass.Concat(_gpExtras).GroupBy(i => i.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            List<StoreItem> List(string title) => _gpLists.TryGetValue(title, out var ids) ? ids.Where(byId.ContainsKey).Select(id => byId[id]).ToList() : new();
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
            shelves.Add(("Recommended for you", recommended));
            if (recentGp?.Categories is { Count: > 0 } rc)
            {
                var played = LibraryService.Games.OrderByDescending(g => g.LastPlayed).First(g => UnifiedStore.Key(g.MatchName) == UnifiedStore.Key(recentGp.Title) || g.StoreId == recentGp.Id);
                var similar = notMine.Where(i => i.Id != recentGp.Id && i.Categories != null && i.Categories.Intersect(rc).Any()).OrderBy(Rank).Take(30).ToList();
                if (similar.Count >= 4) shelves.Add(($"Because you played {played.Name}", similar));
            }
            foreach (var (title, _) in StoreCatalog.GamePassLists)
                if (List(title) is { Count: > 0 } l) shelves.Add((title, l));

            // Genres, biggest first
            foreach (var genre in _gamePass.SelectMany(i => (i.Categories ?? new()).Take(1)).GroupBy(c => c, StringComparer.OrdinalIgnoreCase)
                                           .Where(g => g.Count() >= 6).OrderByDescending(g => g.Count()).Select(g => g.Key).Take(8))
                shelves.Add((genre, _gamePass.Where(i => i.Categories?.FirstOrDefault()?.Equals(genre, StringComparison.OrdinalIgnoreCase) == true).OrderBy(Rank).ThenBy(i => i.Title).ToList()));

            shelves.Add(("All games", _gamePass));
            _gpShelves = shelves;

            var view = new List<Shelf>();
            for (int n = 0; n < shelves.Count; n++)
            {
                var (title, items) = shelves[n];
                var tiles = items.Take(ShelfPreview).ToList();
                if (items.Count > ShelfPreview) tiles.Add(new StoreItem { Id = $"gpall:{n}", Title = L10n.Format("ViewAll0", items.Count) });
                view.Add(new Shelf(title, tiles));
            }
            GpShelves.SetShelves(view, "Couldn't load the Game Pass catalog. Check your connection and press Y to retry.", GpBadge);
            GpCountText.Text = _gamePass.Count == 0 ? "" : $"{_gamePass.Count} games";
        }

        private string? GpBadge(StoreItem s)
        {
            if (s.Id.StartsWith("gpall:")) return null;
            if (DownloadManager.Find(s) is DownloadJob j && j.Active) return j.Badge;
            if (InstalledStoreIds().Contains(s.Id)) return "Installed";
            if (_gpLists.TryGetValue("Coming soon", out var soon) && soon.Contains(s.Id)) return "Coming soon";
            if (_gpLists.TryGetValue("Leaving soon", out var leaving) && leaving.Contains(s.Id)) return "Leaving soon";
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
            var grid = new CoverGrid { Height = 520 };
            grid.SetColumns(6, 150, 232);
            var items = list.Select(s => StoreCover(s, GpBadge(s) ?? "")).ToList();
            grid.SetItems(items, L10n.Get("NothingHere"));
            grid.Activated += item => { if (item.Tag is StoreItem s) { CloseAllPanels(); OpenGamePassItem(s); } };
            var p = new PadPanel(PanelSide.Full, L10n.Get("GamePass"), L10n.Format("Text01Games", title, list.Count)) { Extra = grid };
            p.List.Visibility = Visibility.Collapsed;
            p.ExtraInput = b => b != PadButton.B && grid.Handle(b);
            p.SetHints(("A", L10n.Get("Open")), ("B", L10n.Get("Back")));
            Push(p);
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
                case PadButton.X: OpenGamePassGrid("All games", _gamePass); break;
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
                _gpReady ? $"No matches for “{query}”" : "Loading Game Pass…", GpSearchResults.Current?.Tag);
            GpCountText.Text = matches.Count == 1 ? "1 result" : $"{matches.Count} results";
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
            GpShelves.UpdateBadges(GpBadge);
            StoreShelves.UpdateBadges(StoreBadge);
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
