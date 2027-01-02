using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Scarlett.Controls;
using Scarlett.HostApi;
using Scarlett.Layout;
using Scarlett.Layout.Rendering;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Downloads;
using Scarlett.Services.Library;
using Scarlett.Surfaces.Themes;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// The Library tab: a rail of collections (games, emulated games, apps, hidden) with Achievements, Updates and
    /// Downloads among them, beside a grid of tiles with a search bar and Sort and filter above it, or the list of updates or downloads. The view for
    /// <see cref="LibraryViewModel"/>; the titles come from <see cref="LibraryFeed"/>. The game page, panels and the
    /// achievements a tile opens are the shell's, reached through <see cref="IShellHost"/>.
    /// </summary>
    internal sealed partial class LibrarySurface : ISurface, ISearchable, IArtSurface, IRailSurface, IOptionsSurface, IWarmSurface, IFocusSurface, ILayoutSurface
    {
        /// <summary>Its grid, the search bar above it (hidden in Updates and Downloads) and the rail of sections on its left, as its layout names them.</summary>
        public FocusGraph Focus { get; }

        /// <summary>The regions a theme's Library layout draws itself (a list or carousel of its tiles); null under Scarlett Default.</summary>
        private readonly DrawnRegions? _drawn;

        public RenderedLayout? Drawn => _drawn?.Layout;

        private static readonly SolidColorBrush NoRing = new(Colors.Transparent);

        private static double RailRow => Metrics.LibraryRail.Row;
        private static double RailGap => Metrics.LibraryRail.Gap;
        private static double RailHeader => Metrics.LibraryRail.Header;

        private readonly IShellHost _host;
        private readonly LibraryFeed _feed;
        private readonly LibraryViewModel _model;
        private readonly Grid _view;
        private readonly StackPanel _rail;
        private readonly Border _railIndicator;
        private readonly TextBlock _count;
        private readonly CatalogSearchBar _search;
        private readonly FrameworkElement _sortHint;
        private readonly TextBlock _sortText;
        private readonly CoverGrid _grid;
        private readonly FrameworkElement _downloadsScroll;
        private readonly StackPanel _downloadsList;
        private readonly Dictionary<GameSource, StoreIcon> _storeIcons = new();
        private List<Grid> _railRows = new();
        /// <summary>Each selectable rail row's count, where it shows one: in step with <see cref="_railRows"/>.</summary>
        private readonly List<TextBlock?> _railCounts = new();
        /// <summary>The rail's lines as drawn now (see <see cref="BuildRail()"/>).</summary>
        private List<RailLine> _railLines = new();
        private bool _dirty = true;
        /// <summary>Counts every change to time played and achievements (PlayStats.Changed): Most played and Achievements follow it.</summary>
        private long _playVersion;
        /// <summary>The cells the grid is laid out in now (CoverGrid.xaml starts with cover cells).</summary>
        private GridCells _cells = GridCells.Covers;

        /// <summary>The grid's cells: covers, squares (Emulated's cartridges and cases), icon tiles (a collection drawn as icons), or Emulated's systems.</summary>
        private enum GridCells { Covers, Squares, Icons, Systems }

        /// <summary>Plugins: their collections are on the rail, and the Library asks them for fresh lists when it comes on screen.</summary>
        private readonly Plugins.PluginHost _plugins;

        /// <summary>The Library was being browsed when last presented: plugins are asked for their lists only as it comes on.</summary>
        private bool _browsing;

        /// <param name="registry">Where the built-in collections are registered (library.collection) and the rail is read from.</param>
        /// <param name="view">The tab's page (ShellPage.xaml), arranged from its layout: the rail on the left and the grid or Downloads on the right.</param>
        /// <param name="rail">The rail's rows; <paramref name="railIndicator"/> glides to the picked one.</param>
        /// <param name="count">The line above the grid: how many games, and the store they're narrowed to.</param>
        /// <param name="sortHint">X Sort and filter, with <paramref name="sortText"/> saying how the games are sorted.</param>
        /// <param name="downloadsScroll">Downloads' list, shown in the grid's place, with its rows in <paramref name="downloadsList"/>.</param>
        /// <param name="plugins">The plugins, whose collections join the rail (on <paramref name="registry"/>, the session's).</param>
        /// <param name="arrange">
        /// Arranges the view from the Library's layout (the start's theme's own, or Scarlett Default's <c>library.json</c>,
        /// or its last resort) with the Library's model; returns the drawing, whose regions the cursor moves between.
        /// Called once the model is made, before anything else uses the view's pieces.
        /// </param>
        public LibrarySurface(IShellHost host, LibraryFeed feed, ContributionRegistry registry, Grid view, StackPanel rail, Border railIndicator, TextBlock count,
            CatalogSearchBar search, FrameworkElement sortHint, TextBlock sortText, CoverGrid grid, FrameworkElement downloadsScroll,
            StackPanel downloadsList, Plugins.PluginHost plugins, Func<SurfaceModel, RenderedLayout?> arrange)
        {
            _host = host;
            _plugins = plugins;
            _feed = feed;
            _view = view;
            _rail = rail;
            _railIndicator = railIndicator;
            _count = count;
            _search = search;
            _sortHint = sortHint;
            _sortText = sortText;
            _grid = grid;
            _grid.LogName = "library";
            _grid.SelectedByTap += () => _host.UpdateFooter();
            _grid.SelectedByMouse += () =>
            {
                if (!_host.CursorInContent || _host.RailHasCursor(this)) _host.SelectContentWithPointer();
                if (_host.RailHasCursor(this)) _host.MoveCursor();
                _host.UpdateFooter();
            };
            _downloadsScroll = downloadsScroll;
            _downloadsList = downloadsList;
            // Before the collections, whose lists follow it: raised on whichever thread changed the numbers.
            Action played = () => System.Threading.Interlocked.Increment(ref _playVersion);
            host.Lifetime.On(() => PlayStats.Changed += played, () => PlayStats.Changed -= played, "PlayStats.Changed");
            // The built-in lists are kept while the titles, the apps, the hidden games and time played stay the same objects
            // and numbers (LibraryFeed and LibraryService hand out the same lists until something changes): a move along the
            // rail then sorts nothing.
            LibraryCollections.Register(registry, ShellContributions.LibraryCollections, () => feed.Entries,
                () => LibraryService.Apps.Where(a => !LibraryService.IsHidden(a)), () => LibraryService.Hidden, PlayStats.SecondsPlayed,
                L10n.Get, () => (feed.Entries, LibraryService.Apps, LibraryService.Hidden, RemotePlayShows, System.Threading.Interlocked.Read(ref _playVersion)),
                () => RemotePlayShows);
            _model = new LibraryViewModel(registry, ShellContributions.LibraryCollections, () => feed.Entries, () => LibraryService.Hidden,
                () => SettingsStore.Data.HidePlayStats ? null : AchievementGamesInLibrary(), () => Services.Updates.GameUpdates.Listed().Count, () => DownloadManager.Jobs.Count,
                OpenTitle, OpenGame, host.OpenAchievements, host.OpenRecentUnlocks, host.OpenAddProgram, host.OpenAddEmulated,
                LibraryViewModel.SortNamed(SettingsStore.Data.LibrarySort),
                sort => { SettingsStore.Data.LibrarySort = sort.ToString(); SettingsStore.Save(); },
                () => SettingsStore.Data.EmulatedBySystem, Build, OpenRemotePlay);
            var drawn = arrange(_model);
            var layout = drawn?.Plan ?? LibraryLayout.LastResort();
            _drawn = DrawnRegions.Of(drawn);
            Focus = _drawn != null
                ? DrawnRegions.Focus(layout, _model, () => _drawn, id => id != ScreenRegions.Search || _search.Visibility == Visibility.Visible)
                : LibraryLayout.Focus(layout, () => _search.Visibility == Visibility.Visible);
            // The feed outlives the page (ShellSession): the subscription goes with the page's lifetime.
            host.Lifetime.On(() => feed.OwnedChanged += Build, () => feed.OwnedChanged -= Build, "LibraryFeed.OwnedChanged");
            FollowConsoles();
            // Plugins' collections came, went or listed other games: the rail and the grid follow, now or the next time they show.
            host.Lifetime.On(() => plugins.CollectionsChanged += Build, () => plugins.CollectionsChanged -= Build, "PluginHost.CollectionsChanged");
            // Time played and achievements, turned on or off in Settings: the tiles and the Achievements section follow.
            host.Lifetime.Add(HostEvents.Bus.Subscribe<SettingChanged>(e => { if (e.Setting == nameof(ScarlettSettingsData.HidePlayStats)) Build(); }), "setting.changed");

            railIndicator.TranslationTransition = new Vector3Transition { Duration = Motion.Normal };
            grid.Activated += item => _model.Run(LibraryViewModel.Open, item.Tag);
            search.Placeholder = L10n.Get("SearchLibrary");
            search.QueryChanged += () =>
            {
                _model.Run(LibraryViewModel.Search, _search.Query);
                Build();
            };
            search.ExitRequested += up => host.LeaveSearch(up);
            search.FocusChanged += host.RefreshFocus;
            sortHint.Tapped += (_, _) => { if (_model.HasSort) OpenSortAndFilter(); };
        }

        public string Id => "library";
        public FrameworkElement View => _view;

        public string? FocusId => InDownloads ? FocusedJob?.Item.Id : InUpdates ? FocusedUpdate?.Key : LibraryViewModel.TileKey(_grid.Current?.Tag);

        /// <summary>What's under the cursor, for ≡ Options: a game, an owned store copy, or a download's game.</summary>
        public object? OptionsItem => InDownloads ? (object?)FocusedJob?.Updates ?? FocusedJob?.Item : InUpdates ? FocusedUpdate : _grid.Current?.Tag is LibraryEntry le ? (object?)le.Primary ?? le.Owned.FirstOrDefault()
            : _grid.Current?.Tag is AchievementTile tile ? tile.Game : _grid.Current?.Tag;

        private bool InDownloads => _host.IsShowing(this) && _model.Section == LibraryViewModel.Downloads;

        /// <summary>Library → Achievements is in view (its tiles open a game's achievements rather than the game).</summary>
        private bool InAchievements => _host.IsShowing(this) && _model.Section == LibraryViewModel.Achievements;

        public void Activate() => LookAtConsoles();

        public void Deactivate() { }

        public void Warm()
        {
            if (!_dirty || !_host.LauncherIsActive || _host.IsShowing(this)) return;
            _dirty = false;
            _warmNext = WarmPiece.Start;
            try { BuildCore(); }
            catch (Exception ex) { DebugLogger.Log($"[CRASH/library] {ex}"); }
            // Not on screen: as for a tab you have switched away from, what was decoded for it stays.
            _grid.SetActive(false, keepArtwork: true);
        }

        // ── Built ahead in pieces ───────────────────────────────────────
        //
        // Building the page in one go behind Home took 50 ms in the VM (several frames at 7 W), and a press that came
        // meanwhile waited for all of it. The shell's warm-up (WarmStep) now builds it in pieces a frame or so apart, each a
        // few ms: the lists of games and the record's achievements read off the UI thread, the model laid out, the titles
        // grouped, the rail's counts, the rail, the listing, its tiles (made and kept a couple of ms at a time, so the grid
        // finds them kept), and last the grid given its tiles. The page stays out of date (_dirty) until the last piece,
        // so a tab shown partway is built in one go as it shows, exactly as without the warm-up. Every change that makes
        // the page out of date (Build, ShowNext, LeaveDownloads) is counted (_changes): pieces begun before one start over.

        private enum WarmPiece { Start, Data, LayOut, Titles, Counts, Rail, List, Items, Grid }

        // About this much of the UI thread for a piece that works through a list (the rail's counts, the tiles).
        private const double WarmPieceMs = 2;
        // The lists and achievements read off the UI thread are waited for at most this long, then read as a build reads them.
        private const long WarmDataWaitMs = 2000;

        private WarmPiece _warmNext;
        private int _changes, _warmFor;
        private Task<KeptAchievements?>? _warmData;
        private long _warmDataAt;
        /// <summary>How many times this round read ahead (once more when a press held the rest back until what was read is stale).</summary>
        private int _warmDataReads;
        /// <summary>The last piece only waited for what is read off the UI thread (timed as warm:library:wait).</summary>
        private bool _warmWaited;
        private int _warmCount, _warmTile;
        private LibraryListing? _warmListing;
        private string? _warmFocusKey;

        public bool WarmStep()
        {
            if (!_dirty || !_host.LauncherIsActive || _host.IsShowing(this))
            {
                _warmNext = WarmPiece.Start;
                return false;
            }
            if (_warmNext == WarmPiece.Start || _warmFor != _changes)
            {
                _warmFor = _changes;
                _warmNext = WarmPiece.Data;
                _warmData = null;
                _warmDataReads = 0;
                _warmListing = null;
            }
            long t = FrameProbe.Stamp();
            var piece = _warmNext;
            _warmWaited = false;
            bool more;
            try { more = BuildPiece(); }
            catch (Exception ex)
            {
                DebugLogger.Log($"[CRASH/library] {ex}");
                // As a build that failed in one go: not tried again until something changes.
                _dirty = false;
                _warmNext = WarmPiece.Start;
                more = false;
            }
            // Not on screen: as for a tab you have switched away from, what was decoded for it stays.
            _grid.SetActive(false, keepArtwork: true);
            FrameProbe.AddWorkSince(_warmWaited ? "warm:library:wait" : "warm:library:" + piece.ToString().ToLowerInvariant(), t);
            return more;
        }

        /// <summary>The next piece of the page built ahead (<see cref="_warmNext"/>). Returns whether there is more.</summary>
        private bool BuildPiece()
        {
            switch (_warmNext)
            {
                case WarmPiece.Data:
                {
                    // The lists of games are made again after a library change (names looked up in the registry and Steam's
                    // files), and the achievements read the record and the accounts' files: both away from the UI thread.
                    bool achievements = !SettingsStore.Data.HidePlayStats;
                    long plays = System.Threading.Interlocked.Read(ref _playVersion), at = Environment.TickCount64;
                    _warmDataAt = at;
                    _warmDataReads++;
                    _warmData = Task.Run<KeptAchievements?>(() =>
                    {
                        var games = LibraryService.Games;
                        _ = LibraryService.Hidden;
                        return achievements ? new KeptAchievements(games, plays, at, AchievementGamesIn(games)) : null;
                    });
                    _warmNext = WarmPiece.LayOut;
                    return true;
                }
                case WarmPiece.LayOut:
                {
                    if (_warmData is { IsCompleted: false } && Environment.TickCount64 - _warmDataAt < WarmDataWaitMs)
                    {
                        _warmWaited = true;
                        return true;
                    }
                    if (_warmData is { IsCompletedSuccessfully: true, Result: { } read })
                    {
                        // A press held this piece back until the achievements read are about to be read again anyway:
                        // read them again ahead (once), rather than on the UI thread as the model lays out.
                        if (Environment.TickCount64 - read.At > AchievementRecheckMs / 2 && _warmDataReads < 2)
                        {
                            _warmNext = WarmPiece.Data;
                            return true;
                        }
                        // Kept as AchievementGamesInLibrary keeps its own, so laying out finds it (unless the games or the
                        // record changed meanwhile: then it reads them again itself, as it always did).
                        _keptAchievements = read;
                    }
                    else if (_warmData is { IsFaulted: true } failed) DebugLogger.Log($"[Library] reading ahead failed: {failed.Exception?.GetBaseException().Message}");
                    _warmData = null;
                    LayOutModel();
                    _warmNext = WarmPiece.Titles;
                    return true;
                }
                case WarmPiece.Titles:
                    _ = _feed.Entries; // grouped once per library change
                    _warmCount = 0;
                    _warmNext = WarmPiece.Counts;
                    return true;
                case WarmPiece.Counts:
                {
                    // The built-in collections keep their counts (LibraryListingMemo), so the rail finds them counted. A
                    // plugin's collection isn't counted here: its code would run twice.
                    long started = System.Diagnostics.Stopwatch.GetTimestamp();
                    var sections = _model.Sections;
                    while (_warmCount < sections.Count)
                    {
                        string id = sections[_warmCount++];
                        if (_model.IsBuiltIn(id)) _model.Count(id);
                        if (System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds >= WarmPieceMs) break;
                    }
                    if (_warmCount >= sections.Count) _warmNext = WarmPiece.Rail;
                    return true;
                }
                case WarmPiece.Rail:
                    if (!BuildHead())
                    {
                        WarmBuilt(); // Downloads: its list was drawn with the rail
                        return false;
                    }
                    _warmNext = WarmPiece.List;
                    return true;
                case WarmPiece.List:
                    (_warmListing, _warmFocusKey) = ListGrid();
                    _warmTile = 0;
                    _warmNext = WarmPiece.Items;
                    return true;
                case WarmPiece.Items:
                {
                    var listing = _warmListing!;
                    _warmTile = KeepItems(_model.Section ?? LibraryViewModel.Installed, listing, _warmTile, WarmPieceMs);
                    if (_warmTile >= listing.Tiles.Count) _warmNext = WarmPiece.Grid;
                    return true;
                }
                case WarmPiece.Grid:
                    BuildGrid(_warmListing!, _warmFocusKey);
                    WarmBuilt();
                    // A download's count that changed after the rail was drawn (written in place only once the page is built).
                    UpdateRailCount(LibraryViewModel.Updates);
                    UpdateRailCount(LibraryViewModel.Downloads);
                    return false;
                default:
                    _warmNext = WarmPiece.Start;
                    return false;
            }
        }

        /// <summary>The last piece is through: the page is up to date.</summary>
        private void WarmBuilt()
        {
            _dirty = false;
            _warmNext = WarmPiece.Start;
            _warmListing = null;
        }

        /// <summary>Home and End: the first and the last tile.</summary>
        internal bool JumpToEnd(bool last) => !InDownloads && _host.CursorInContent && _grid.JumpToEnd(last);

        public bool HandleInput(PadButton b)
        {
            // B inside a system goes back to the systems (a search in it is cleared first).
            if (b == PadButton.B && !InList && _search.Query.Length == 0 && CloseSystem()) return true;
            if (_drawn != null && _drawn.Input(_host, this, b)) return true;
            switch (b)
            {
                case PadButton.LT: StepSection(LibraryViewModel.PreviousSection); break;
                case PadButton.RT: StepSection(LibraryViewModel.NextSection); break;
                case PadButton.X when !InList && _model.HasSort: OpenSortAndFilter(); break;
                case PadButton.Y when !InList: _host.BeginSearch(); break;
                case PadButton.B when !InList && _search.Query.Length > 0: _search.Clear(); break;
                case PadButton.B: _host.GoHome(); break;
                default:
                    // Up from the top reaches the search bar (the header in Downloads, where it hides); Left reaches the rail.
                    if (InDownloads) { if (!DownloadInput(b)) _host.Leave(b); }
                    else if (InUpdates) { if (!UpdateInput(b)) _host.Leave(b); }
                    else
                    {
                        string press = PressLabel;
                        if (!_grid.Handle(b)) _host.Leave(b);
                        else if (press != PressLabel) _host.UpdateFooter();
                        if (Scarlett.Theming.LiquidGlass.Enabled) _host.UpdateAmbient();
                    }
                    break;
            }
            return true;
        }

        /// <summary>Back from a system to Emulated's tiles, with the cursor on the one it was. Returns whether one was open.</summary>
        private bool CloseSystem()
        {
            if (_model.OpenSystem is not { } system || !_model.CloseSystem()) return false;
            _focusNext = LibraryViewModel.SystemKey(system);
            Build();
            UiSound.Play(ElementSoundKind.GoBack);
            return true;
        }

        /// <summary>
        /// The string for what A does on the tile the cursor is on: Play where it starts the game, Open where it opens its
        /// page (and for an app, which opens either way), Select on a tile that adds a game and in the achievements.
        /// </summary>
        private string PressLabel => InAchievements ? "Select" : _grid.Current?.Tag switch
        {
            LibraryViewModel.RemotePlayTag => "Open",
            string => "Select",
            LibraryEntry entry when GamePress.Starting(entry, HomeFeed.RunState, SettingsStore.Data, Services.Updates.GameUpdates.NeedsUpdate) != null => "Play",
            Game game when !game.IsApp && StartsHere(game) => "Play",
            _ => "Open",
        };

        /// <summary>A title: its page, or its copy played last is started when Settings say so (GamePress).</summary>
        private void OpenTitle(LibraryEntry entry)
        {
            HomeFeed.ConfirmOpen(); // ended since: it counts as closed
            // One that is starting: its loading screen again.
            if (entry.Games.FirstOrDefault(copy => HomeFeed.RunState(copy) == GameRunState.Starting) is { } starting) { _host.StartGame(starting); return; }
            if (GamePress.Starting(entry, HomeFeed.RunState, SettingsStore.Data, Services.Updates.GameUpdates.NeedsUpdate) is { } game) _host.StartGame(game);
            else _host.OpenEntry(entry);
        }

        /// <summary>An app or a hidden game: as a title.</summary>
        private void OpenGame(Game game)
        {
            HomeFeed.ConfirmOpen();
            if (HomeFeed.RunState(game) == GameRunState.Starting || StartsHere(game)) _host.StartGame(game);
            else _host.OpenGame(game);
        }

        /// <summary>
        /// A starts this app or hidden game. Not a hidden copy of a title whose other copy is in the Library: the title's
        /// page has only that other copy, so A opens it rather than promise to start this one.
        /// </summary>
        private bool StartsHere(Game game) =>
            GamePress.Starts(HomeFeed.RunState(game), SettingsStore.Data, Services.Updates.GameUpdates.NeedsUpdate(game))
            && (game.IsApp || _feed.EntryFor(game).Games.Any(copy => copy.Key == game.Key));

        public void AddHints(List<(string Glyph, string Label)> hints)
        {
            if (InUpdates) { AddUpdateHints(hints); return; }
            if (InDownloads)
            {
                if (_dlCol != FirstColumn) hints.Add(("A", _dlCol == MainColumn && FocusedJob is { NeedsSteamSignIn: true } waiting ? waiting.SteamSignInLabel : L10n.Get("PauseResume")));
                else if (FocusedCanGoFirst) hints.Add(("A", L10n.Get("DownloadFirst")));
                hints.Add(("X", L10n.Get("Cancel")));
                if (FocusedJob is { } focusedJob && NeedsSpace(focusedJob)) hints.Add(("Y", L10n.Get("FreeUpSpace")));
                else if (FocusedCanGoFirst) hints.Add(("Y", L10n.Get("DownloadFirst")));
                hints.Add(("B", L10n.Get("Home")));
                return;
            }
            hints.Add(("A", L10n.Get(PressLabel)));
            if (_model.HasSort) hints.Add(("X", L10n.Get("SortAndFilter")));
            hints.Add(("Y", L10n.Get("Search"))); hints.Add(("B", L10n.Get(_search.Query.Length > 0 ? "ClearSearch" : _model.OpenSystem != null ? "AllSystems" : "Home")));
        }

        public void RefreshFocus()
        {
            bool rail = _host.RailHasCursor(this);
            for (int i = 0; i < _railRows.Count; i++)
                SetRing(_railRows[i], rail && i == _model.Index);
            // One cursor: while the search bar has it, the grid's ring steps aside.
            _search.Selected = _host.SearchHasCursor(this);
            _grid.SetRingVisible(_host.CursorInContent);
            if (InDownloads) UpdateDownloadRows();
            else if (InUpdates) RefreshUpdateRows();
            _drawn?.ShowCursor(_host, this);
        }

        private static void SetRing(FrameworkElement el, bool on)
        {
            if (el is Grid g) g.BorderBrush = on ? Palette.FocusRingBrush : NoRing;
            else if (el is Border b) b.BorderBrush = on ? Palette.FocusRingBrush : NoRing;
        }

        public void Present(bool browsing, bool launcher)
        {
            _grid.SetActive(browsing && !InList, keepArtwork: launcher);
            if (browsing && _dirty) Build();
            // Plugins' collections show the games they last gave; each plugin is asked for a fresh list in the background.
            if (browsing && !_browsing) _plugins.ShowLists(Plugins.PluginListKind.Collection);
            _browsing = browsing;
        }

        // ── Asked for by the shell ──────────────────────────────────────

        /// <summary>Lays the page out again now if it's in view, otherwise the next time it is.</summary>
        public void Build()
        {
            _dirty = true;
            _changes++;
            if (!_host.IsShowing(this)) _host.WarmSoon(this);
            if (!_host.IsShowing(this) || !_host.LauncherIsActive || _host.PageOrMenuOpen) return;
            _dirty = false;
            try { BuildCore(); }
            catch (Exception ex) { DebugLogger.Log($"[CRASH/library] {ex}"); }
        }

        /// <summary>New unlocks in the record: Library → Achievements, if it's in view, shows them.</summary>
        public void RefreshAchievements()
        {
            if (InAchievements) Build();
        }

        /// <summary>
        /// The next time the page is laid out it shows this rail entry, by its ID (where something just added landed), with
        /// <paramref name="system"/> open in Emulated when that shows its games by system.
        /// </summary>
        public void ShowNext(string id, string? system = null)
        {
            _model.ShowNext(id, system);
            _dirty = true;
            _changes++;
        }

        /// <summary>The Library's own pick, for a live rebuild to put back: its section, sort, store filter, search text and system.</summary>
        internal LibraryState SavePick() => new(_model.Section, _model.Sort.ToString(), _model.StoreFilter?.ToString(), _model.Query, _model.OpenSystem);

        /// <summary>
        /// Puts back a pick saved by <see cref="SavePick"/> on a Library just built: the sort and filter by name, the
        /// section by ID (or where the rail starts when this Library has no such section), then the search text.
        /// </summary>
        internal void RestorePick(LibraryState pick)
        {
            if (Enum.TryParse<LibrarySort>(pick.Sort, out var sort)) _model.Run(LibraryViewModel.SortBy, sort);
            if (pick.StoreFilter != null && Enum.TryParse<GameSource>(pick.StoreFilter, out var store)) _model.Run(LibraryViewModel.FilterStore, store);
            if (pick.Section != null) ShowNext(pick.Section, pick.System);
            // As if typed: the box's change runs the search and builds the page.
            if (pick.Query.Length > 0) _search.SetQuery(pick.Query);
            Build();
        }

        /// <summary>Back to the games when Updates or Downloads is in view (the Library button goes to the games).</summary>
        public void LeaveDownloads()
        {
            if (!InList) return;
            _model.Run(LibraryViewModel.SelectSection, 0);
            _dirty = true;
            _changes++;
        }

        /// <summary>
        /// A download started, moved on or finished: Downloads' rows or the rail's count follow. Downloads' list is the
        /// only part of the page that shows a download's progress, and the rail's Downloads count the only part elsewhere
        /// that shows downloads at all, so a progress update changes those in place and leaves the rest of the page as
        /// it is (it used to have the whole page laid out again).
        /// </summary>
        public void DownloadsChanged()
        {
            if (_model.Section == LibraryViewModel.Downloads)
            {
                if (!_host.LauncherIsActive || !_host.IsShowing(this)) _dirty = true; // Downloads' list is drawn again when it shows
                else if (_dlRows.Select(r => r.Job).SequenceEqual(ListedDownloads())) UpdateDownloadRows(follow: false);
                else Build();
                return;
            }
            if (InUpdates && !_dirty && _host.LauncherIsActive) RefreshUpdateRows();
            UpdateRailCount(LibraryViewModel.Downloads);
        }

        /// <summary>The rail's count of a list, written in place (when the rail isn't waiting to be drawn anew anyway).</summary>
        private void UpdateRailCount(string section)
        {
            if (_dirty || _railRows.Count != _model.Sections.Count) return;
            int row = -1;
            for (int i = 0; i < _model.Sections.Count; i++)
                if (_model.Sections[i] == section) { row = i; break; }
            if (row < 0) return;
            int count = _model.Count(section);
            string? text = count == 0 ? null : count.ToString();
            SetRailCount(row, text);
            // Kept in step with what's drawn, so the next rail build compares with it.
            for (int i = 0, entry = -1; i < _railLines.Count; i++)
                if (!_railLines[i].Header && ++entry == row) { _railLines[i] = _railLines[i] with { Count = text }; break; }
        }

        // ── Rail ────────────────────────────────────────────────────────

        public int RailIndex => _model.Index;

        public int RailCount => _model.Sections.Count;

        public void SelectRail(int index)
        {
            _model.Run(LibraryViewModel.SelectSection, index);
            Build();
        }

        private void StepSection(string action)
        {
            _model.Run(action);
            Build();
            UiSound.Play(ElementSoundKind.MoveNext);
        }

        /// <summary>The rail's name for an entry: a collection's own label, the fixed pages' names.</summary>
        private string Label(string id)
        {
            switch (id)
            {
                case LibraryViewModel.Achievements: return L10n.Get("Achievements");
                case LibraryViewModel.Updates: return L10n.Get("Updates");
                case LibraryViewModel.Downloads: return L10n.Get("Downloads");
            }
            try { return _model.Collection(id)?.Label() ?? id; }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Library] collection {id}'s label failed: {ex.Message}");
                return id;
            }
        }

        /// <summary>A line of the rail: a header, or a section's row with its count (null for none).</summary>
        private readonly record struct RailLine(string Label, string? Count, bool Header);

        /// <summary>
        /// The rail as the model lays it out. When it has the same sections under the same names as the rail drawn now,
        /// which is every move along it, the rows stay and only a count that changed is written again; otherwise it is
        /// drawn anew. Then the indicator glides to the picked row and the rows' rings follow.
        /// </summary>
        private void BuildRail()
        {
            long t = FrameProbe.Stamp();
            var lines = new List<RailLine> { new(L10n.Get("Games"), null, true) };
            foreach (var id in _model.Sections)
            {
                if (id == LibraryViewModel.Apps) lines.Add(new(L10n.Get("Apps"), null, true));
                if (id == LibraryViewModel.Updates) lines.Add(new(L10n.Get("Manage"), null, true));
                int count = _model.Count(id);
                lines.Add(new(Label(id), id is LibraryViewModel.Updates or LibraryViewModel.Downloads && count == 0 ? null : count.ToString(), false));
            }
            if (SameRail(lines))
            {
                int row = 0;
                foreach (var line in lines)
                    if (!line.Header) SetRailCount(row++, line.Count);
            }
            else DrawRail(lines);
            _railLines = lines;
            PlaceRailIndicator();
            // This page's rings: the rows' and the grid's. The shell draws the other pages' when the cursor moves.
            RefreshFocus();
            FrameProbe.AddWorkSince("lib:rail", t);
        }

        /// <summary>The rail drawn now has these lines' headers and names in this order (their counts may differ).</summary>
        private bool SameRail(List<RailLine> lines)
        {
            if (_railLines.Count != lines.Count || _rail.Children.Count != lines.Count) return false;
            int rows = 0;
            for (int i = 0; i < lines.Count; i++)
            {
                if (lines[i].Header != _railLines[i].Header || lines[i].Label != _railLines[i].Label) return false;
                if (!lines[i].Header) rows++;
            }
            return rows == _railRows.Count && rows > 0;
        }

        /// <summary>Draws the rail's lines: headers, and rows the cursor can pick (in <see cref="_railRows"/>).</summary>
        private void DrawRail(List<RailLine> lines)
        {
            _rail.Children.Clear();
            _railRows = new List<Grid>();
            _railCounts.Clear();
            int entry = -1;
            foreach (var (label, count, header) in lines)
            {
                if (header)
                {
                    _rail.Children.Add(new TextBlock { Text = label, FontSize = TypeRamp.Label, FontWeight = TypeRamp.SemiBold, Opacity = 0.55, Height = RailHeader, Padding = new Thickness(14, 12, 0, 0) });
                    continue;
                }
                int index = ++entry;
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
                _railRows.Add(row);
                var countText = count != null ? RailCountText(count) : null;
                if (countText != null) row.Children.Add(countText);
                _railCounts.Add(countText);
                row.Tapped += (_, _) => { _model.Run(LibraryViewModel.SelectSection, index); Build(); };
                _rail.Children.Add(row);
            }
        }

        private static TextBlock RailCountText(string count) =>
            new() { Text = count, FontSize = TypeRamp.BodyLarge, Opacity = 0.6, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };

        /// <summary>Writes a rail row's count in place: added, changed or taken away.</summary>
        private void SetRailCount(int row, string? count)
        {
            if (row < 0 || row >= _railRows.Count) return;
            var shown = _railCounts[row];
            if (count == null)
            {
                if (shown == null) return;
                _railRows[row].Children.Remove(shown);
                _railCounts[row] = null;
            }
            else if (shown == null)
            {
                shown = RailCountText(count);
                _railRows[row].Children.Add(shown);
                _railCounts[row] = shown;
            }
            else if (shown.Text != count) shown.Text = count;
        }

        /// <summary>The indicator glides to the picked (non-header) row.</summary>
        private void PlaceRailIndicator()
        {
            double y = 0, selectedY = 0;
            int entry = -1;
            foreach (var line in _railLines)
            {
                if (line.Header) { y += RailHeader; continue; }
                if (++entry == _model.Index) selectedY = y;
                y += RailRow + RailGap;
            }
            var at = new Vector3(0, (float)selectedY, 0);
            if (_railIndicator.Translation != at) _railIndicator.Translation = at;
        }

        // ── Grid ────────────────────────────────────────────────────────

        private void BuildCore()
        {
            long started = FrameProbe.Stamp();
            LayOutModel();
            if (BuildHead())
            {
                var (listing, focusKey) = ListGrid();
                BuildGrid(listing, focusKey);
            }
            FrameProbe.AddWorkSince("lib:build", started);
        }

        /// <summary>The model lays the rail out again from the registry and the library as they are now.</summary>
        private void LayOutModel()
        {
            long t = FrameProbe.Stamp();
            _model.LayOut();
            FrameProbe.AddWorkSince("lib:layout", t);
        }

        /// <summary>
        /// The rail, and the grid or Updates' or Downloads' list in its place, for the picked entry. Returns whether the grid
        /// follows (it doesn't with a list, which is drawn here).
        /// </summary>
        private bool BuildHead()
        {
            // What the view does specially goes by the entry's ID; a collection it doesn't know is drawn as Installed is.
            var section = _model.Section ?? LibraryViewModel.Installed;
            BuildRail();

            bool list = section is LibraryViewModel.Updates or LibraryViewModel.Downloads;
            _grid.SetActive(!list);
            _grid.Visibility = list ? Visibility.Collapsed : Visibility.Visible;
            _downloadsScroll.Visibility = list ? Visibility.Visible : Visibility.Collapsed;
            _sortHint.Visibility = list ? Visibility.Collapsed : Visibility.Visible;
            _search.Visibility = list ? Visibility.Collapsed : Visibility.Visible;
            _host.UpdateFooter();
            if (!list) return true;
            if (section == LibraryViewModel.Updates) BuildUpdates();
            else BuildDownloads();
            return false;
        }

        /// <summary>The key of the tile the next build puts the cursor on, in place of the one it is on (a system just closed).</summary>
        private string? _focusNext;

        /// <summary>What the picked entry lists now, and the key of the tile the cursor is on (it stays on it).</summary>
        private (LibraryListing Listing, string? FocusKey) ListGrid()
        {
            string? focusKey = _focusNext ?? LibraryViewModel.TileKey(_grid.Current?.Tag);
            _focusNext = null;
            long t = FrameProbe.Stamp();
            var listing = _model.List();
            FrameProbe.AddWorkSince("lib:list", t);
            return (listing, focusKey);
        }

        /// <summary>The grid's tiles for <paramref name="listing"/>, the line above it, and X Sort and filter's words.</summary>
        private void BuildGrid(LibraryListing listing, string? focusKey)
        {
            var section = _model.Section ?? LibraryViewModel.Installed;
            string query = _model.Query;
            // Cartridges and cases come wide and tall: the Emulated list uses square cells so both fit.
            bool cellsChanged = LayOutCells(listing.Shape == LibraryTileShape.Icon ? GridCells.Icons : listing.Shape == LibraryTileShape.System ? GridCells.Systems
                : section == LibraryViewModel.Emulated && !SettingsStore.Data.HideEmulatedCartridges ? GridCells.Squares : GridCells.Covers);
            long t = FrameProbe.Stamp();
            var items = Items(section, listing);
            FrameProbe.AddWorkSince("lib:items", t);
            // The titles may be new objects (a change to the library groups them again): the cursor stays on the same one by its key.
            object? focusTag = listing.Find(focusKey)?.Tag;
            int count = listing.Count;
            SetText(_count, section switch
            {
                LibraryViewModel.Hidden => (count == 1 ? L10n.Format("OneHidden", count) : L10n.Format("HiddenCount", count)) + L10n.Get("ShowInLibraryHint"),
                LibraryViewModel.Apps => L10n.Format(count == 1 ? "OneApp" : "AppCount", count),
                LibraryViewModel.Achievements => L10n.Format(count == 1 ? "OneGame" : "GameCount", count) + "  ·  " + L10n.Get("Achievements"),
                LibraryViewModel.Emulated => GameCount(count) + "  ·  " + EmulatedCaption(listing),
                // A plugin's collection: its own order, with no store filter to name.
                _ when !_model.IsBuiltIn(section) && _model.Collection(section) != null =>
                    L10n.Format(count == 1 ? "OneGame" : "GameCount", count) + "  ·  " + Label(section),
                _ => L10n.Format(count == 1 ? "OneGame" : "GameCount", count) + "  ·  " + (_model.StoreFilter is GameSource sf ? StoreName(sf) : L10n.Get("AllStores")),
            });
            string searches = SearchWords(section);
            if (_search.Placeholder != searches) _search.Placeholder = searches;
            string empty = query.Length > 0 ? L10n.Format("NoMatchesFor0", query) :
                section == LibraryViewModel.Apps ? L10n.Get("NoAppsYet") : section == LibraryViewModel.Hidden ? L10n.Get("NothingHidden") : L10n.Get("NoGamesHereYet");
            t = FrameProbe.Stamp();
            // The grid is given the tiles only when they aren't the ones it shows: giving it the same ones again would
            // make every tile anew for nothing. Its cursor is on the same tile either way (it was found by its key).
            if (cellsChanged || !GridShows(items, empty))
            {
                _grid.SetItems(items, empty, focusTag);
                _gridEmptyText = empty;
            }
            FrameProbe.AddWorkSince("lib:setitems", t);
            // X Sort and filter shows where X opens it.
            _sortHint.Visibility = _model.HasSort ? Visibility.Visible : Visibility.Collapsed;
            SetText(_sortText, SortName(_model.Sort) + (_model.StoreFilter is GameSource sfx && section != LibraryViewModel.Emulated ? "  ·  " + StoreName(sfx) : ""));
            // The head's own call came before these tiles, and what A does depends on the one under the cursor.
            if (_host.IsShowing(this)) _host.UpdateFooter();
        }

        private static string GameCount(int count) => L10n.Format(count == 1 ? "OneGame" : "GameCount", count);

        /// <summary>What the line above Emulated's grid says after the number of games: how many systems (those Scarlett knows), the one open, or Emulated.</summary>
        private string EmulatedCaption(LibraryListing listing)
        {
            if (OpenSystemName() is { } name) return name;
            int systems = listing.Shape != LibraryTileShape.System ? 0
                : listing.Tiles.Count(tile => tile.Tag is EmulatedSystem { Id: var id } && id != EmulatedSystems.All && id != EmuPlatforms.Other.Id);
            return systems > 1 ? L10n.Format("SystemCount", systems) : L10n.Get("Emulated");
        }

        /// <summary>The name of the one system open in Emulated; null for the tiles, all games and everywhere else.</summary>
        private string? OpenSystemName() => _model.OpenSystem is { } open && open != EmulatedSystems.All
            ? _model.Systems().FirstOrDefault(system => system.Id == open)?.Name : null;

        /// <summary>The search bar's words: the Library, or what a search in Emulated by system looks through.</summary>
        private string SearchWords(string section) =>
            section != LibraryViewModel.Emulated || !_model.BySystem ? L10n.Get("SearchLibrary")
            : OpenSystemName() is { } name ? L10n.Format("SearchIn0", name) : L10n.Get("SearchEmulatedGames");

        private static void SetText(TextBlock block, string text)
        {
            if (block.Text != text) block.Text = text;
        }

        /// <summary>What the grid was last given to say when it has no tiles.</summary>
        private string? _gridEmptyText;

        /// <summary>
        /// The grid shows exactly these tiles, the same objects in the same order (and, with none, the same words). With
        /// tiles, the words for none don't show, so they don't count.
        /// </summary>
        private bool GridShows(List<CoverItem> items, string empty)
        {
            var shown = _grid.Items;
            if (shown.Count != items.Count) return false;
            for (int i = 0; i < items.Count; i++)
                if (!ReferenceEquals(shown[i], items[i])) return false;
            return items.Count > 0 || empty == _gridEmptyText;
        }

        /// <summary>
        /// Lays the grid out in these cells, when it isn't already: six across for covers and icon tiles, five for squares and systems.
        /// Returns whether it changed.
        /// </summary>
        private bool LayOutCells(GridCells cells)
        {
            if (cells == _cells) return false;
            _cells = cells;
            _grid.CaptionHeight = cells == GridCells.Systems ? Metrics.CoverGrid.CaptionHeight : 0;
            switch (cells)
            {
                case GridCells.Systems: _grid.SetAspectColumns(5, 8.0 / 5); break; // the pictures' shape (scripts/cartridges.py)
                case GridCells.Squares: _grid.SetAspectColumns(5, 1); break;
                case GridCells.Icons: _grid.SetColumns(6, Metrics.CoverGrid.TileMinWidth, Metrics.CoverGrid.IconTileHeight); break;
                default: _grid.SetCoverColumns(6); break;
            }
            return true;
        }

        // ── Tiles kept across builds ────────────────────────────────────
        //
        // A tile (CoverItem) shows what its title, game or achievement record is, in the way its section draws it. The
        // tiles made for a build are kept by what they show, so the next build (a move along the rail, a search, a sort)
        // hands the grid the same objects, and their art lookups are not made again. What a tile shows can only change
        // when the titles are grouped again (every library change, new owned games, an artwork change: they all regroup
        // LibraryFeed) or with the cartridges setting, so a change to either drops every kept tile. A tile whose art
        // lookup found nothing isn't kept, so the art is looked for again next time, as a new tile always did.

        private enum CoverKind { Hidden, Game, Achievement, Emulated, Entry, Extra }

        /// <summary>What a tile shows: drawn in which shape, in which way, for what, and an achievement tile's progress.</summary>
        private readonly record struct CoverKey(LibraryTileShape Shape, CoverKind Kind, object Tag, int Unlocked, int Total);

        private const int MaxKeptItems = 4096;
        private readonly Dictionary<CoverKey, CoverItem> _keptItems = new();
        private List<LibraryEntry>? _keptItemsEntries;
        private bool _keptItemsCartridges;

        /// <summary>The grid's tiles for a listing, kept ones where they show the same thing.</summary>
        private List<CoverItem> Items(string section, LibraryListing listing)
        {
            FollowKeptItems();
            var items = new List<CoverItem>(listing.Tiles.Count);
            var used = new HashSet<CoverItem>(listing.Tiles.Count);
            foreach (var tile in listing.Tiles)
            {
                var item = KeptItem(section, tile, listing.Shape);
                // A tile listed twice gets an object of its own the second time: the grid finds a tapped tile by its object.
                if (!used.Add(item))
                {
                    item = Tile(section, tile, listing.Shape);
                    used.Add(item);
                }
                items.Add(item);
            }
            return items;
        }

        /// <summary>The kept tiles go when the titles are grouped again or the cartridges setting changes (see above), or past a few thousand (in a larger library, past twice its titles, so its longest list still fits).</summary>
        private void FollowKeptItems()
        {
            var entries = _feed.Entries;
            bool cartridges = !SettingsStore.Data.HideEmulatedCartridges;
            if (!ReferenceEquals(entries, _keptItemsEntries) || cartridges != _keptItemsCartridges || _keptItems.Count > Math.Max(MaxKeptItems, 2 * entries.Count))
            {
                _keptItems.Clear();
                _keptItemsEntries = entries;
                _keptItemsCartridges = cartridges;
            }
        }

        /// <summary>The kept tile for <paramref name="tile"/>, made and kept when there is none that can be shown again.</summary>
        private CoverItem KeptItem(string section, LibraryTile tile, LibraryTileShape shape)
        {
            var key = KeyOf(section, tile, shape);
            if (!_keptItems.TryGetValue(key, out var item) || !Keepable(item))
            {
                item = Tile(section, tile, shape);
                _keptItems[key] = item;
            }
            return item;
        }

        private CoverItem Tile(string section, LibraryTile tile, LibraryTileShape shape) => shape switch
        {
            LibraryTileShape.Icon => IconItem(section, tile),
            LibraryTileShape.System => SystemItem(section, tile),
            _ => Cover(section, tile),
        };

        /// <summary>
        /// Makes and keeps a listing's tiles from <paramref name="from"/> on, for about <paramref name="budgetMs"/>, so that
        /// <see cref="Items"/> finds them kept; returns where it stopped (the listing's length when it got through).
        /// </summary>
        private int KeepItems(string section, LibraryListing listing, int from, double budgetMs)
        {
            FollowKeptItems();
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            int at = from;
            while (at < listing.Tiles.Count)
            {
                KeptItem(section, listing.Tiles[at++], listing.Shape);
                if (System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds >= budgetMs) break;
            }
            return at;
        }

        /// <summary>A kept tile can be shown again unless its art was looked for and not found (then it's looked for again).</summary>
        private static bool Keepable(CoverItem item) => item.Artwork == null || !item.ArtSettled || item.ArtPath != null;

        /// <summary>The key a tile is kept by: the same as <see cref="Cover"/>'s cases, with what each one's tile shows.</summary>
        private static CoverKey KeyOf(string section, LibraryTile tile, LibraryTileShape shape) => tile.Tag switch
        {
            Game g when section == LibraryViewModel.Hidden => new(shape, CoverKind.Hidden, g, 0, 0),
            Game g => new(shape, CoverKind.Game, g, 0, 0),
            AchievementTile a => new(shape, CoverKind.Achievement, a.Game, tile.Achievements?.Unlocked ?? -1, tile.Achievements?.Total ?? -1),
            LibraryEntry e when section == LibraryViewModel.Emulated => new(shape, CoverKind.Emulated, e, 0, 0),
            LibraryEntry e => new(shape, CoverKind.Entry, e, 0, 0),
            _ => new(shape, CoverKind.Extra, tile.Tag, 0, 0),
        };

        // An icon tile's art is decoded at twice the icon's size, for a sharp picture on a dense screen.
        private static int IconPixels => (int)Math.Ceiling(Metrics.CoverGrid.IconSize * 2);

        /// <summary>
        /// A tile of a collection drawn as icons (Apps): what its cover would be (its name, what it opens, an extra's glyph),
        /// drawn as an icon with the name under it. A game or app shows its own icon (ArtKind.Icon), with the app mark in
        /// its place until it is there (and for good where there is none: a game has no bare icon).
        /// </summary>
        private CoverItem IconItem(string section, LibraryTile tile)
        {
            var cover = Cover(section, tile);
            var game = tile.Tag switch { Game g => g, LibraryEntry e => e.Primary, AchievementTile a => a.Game, _ => null };
            return new CoverItem
            {
                Shape = CoverTileShape.Icon, Title = cover.Title, Tag = cover.Tag, Opacity = cover.Opacity,
                Icon = cover.Icon.Length > 0 ? cover.Icon : "\uECAA" /* AppIconDefault */, DecodeWidth = IconPixels,
                Artwork = game != null ? () => LibraryFeed.IconArtAsync(game) : null,
            };
        }

        /// <summary>
        /// A tile of Emulated by system: the system's picture (bundled, nothing to look up) with its name and number of
        /// games under it, or the Add tile in the same shape.
        /// </summary>
        private CoverItem SystemItem(string section, LibraryTile tile)
        {
            if (tile.Tag is EmulatedSystem system)
                return new CoverItem
                {
                    Shape = CoverTileShape.Captioned, Title = system.Name, Byline = GameCount(system.Count), Tag = system, Glows = false, DecodeWidth = 360,
                    Artwork = () => Task.FromResult<string?>(CartridgeArt.SystemPicture(system.Id)),
                };
            var cover = Cover(section, tile);
            return new CoverItem { Shape = CoverTileShape.Captioned, Title = cover.Title, TitleLines = 2, Icon = cover.Icon, Tag = cover.Tag };
        }

        /// <summary>A tile of the grid: a game or app (hidden ones dimmed), a title with its stores, a game's achievements, or an extra.</summary>
        private CoverItem Cover(string section, LibraryTile tile) => tile.Tag switch
        {
            Game g when section == LibraryViewModel.Hidden => new CoverItem
            {
                Title = g.Name, Tag = g, Badge = L10n.Get("Hidden"), Opacity = 0.7, Cartridge = LibraryFeed.CartridgeFor(g), Artwork = () => LibraryFeed.TileArtAsync(g),
            },
            Game g => new CoverItem { HasUpdate = HasUpdate(g), Title = g.Name, Tag = g, Artwork = () => LibraryFeed.CoverArtAsync(g) },
            AchievementTile a => new CoverItem
            {
                Title = a.Game.Name, Tag = a,
                Badge = tile.Achievements is not { } s ? "" : s.Total > 0 ? L10n.Format("AchievementsCount", s.Unlocked, s.Total) : L10n.Format("Unlocked0", s.Unlocked),
                Artwork = () => LibraryFeed.CoverArtAsync(a.Game),
            },
            LibraryEntry e when section == LibraryViewModel.Emulated => new CoverItem
            {
                Title = e.Name, Tag = e, Cartridge = LibraryFeed.CartridgeFor(e.Primary), DecodeWidth = 360, Artwork = () => LibraryFeed.TileArtAsync(e.Primary!),
            },
            LibraryEntry { OnConsoleOnly: true } e => ConsoleCover(e),
            LibraryEntry e => new CoverItem
            {
                HasUpdate = HasUpdate(e), Title = e.Name, Tag = e, Opacity = e.Installed ? 1 : 0.45, Badge = e.Installed ? "" : L10n.Get(e.Owned.Any(EpicHandovers.EpicInstalls) ? "DownloadBadgeInstalling" : "NotInstalled"),
                StoreIcons = e.Sources.Where(LibraryFeed.StoreIconUrls.ContainsKey).Select(MakeStoreIcon).ToList(),
                Artwork = e.Primary is Game game ? () => LibraryFeed.CoverArtAsync(game) : e.Owned.FirstOrDefault() is StoreItem owned
                    ? () => ArtworkService.StoreArtAsync(owned.CoverUrl, e.MatchName, ArtKind.Cover, $"store_{owned.Source}_{owned.Id}_cover") : null,
            },
            LibraryViewModel.RecentUnlocksTag => new CoverItem { Title = L10n.Get("RecentUnlocks"), Icon = "", Tag = tile.Tag },
            LibraryViewModel.AddAppTag => new CoverItem { FrostedAction = true, Title = L10n.Get("AddAnApp"), Icon = "", Tag = tile.Tag },
            LibraryViewModel.AddEmulatedTag => new CoverItem { FrostedAction = true, Title = L10n.Get("AddEmulatedGames"), Icon = "", Tag = tile.Tag },
            LibraryViewModel.RemotePlayTag => new CoverItem { Title = L10n.Get("XboxRemotePlay"), Icon = "\uE7FC" /* Game */, Tag = tile.Tag },
            _ => new CoverItem { FrostedAction = true, Title = L10n.Get("AddAGame"), Icon = "", Tag = tile.Tag },
        };

        private StoreIcon MakeStoreIcon(GameSource source)
        {
            if (_storeIcons.TryGetValue(source, out var cached)) return cached;
            var icon = new StoreIcon();
            if (LibraryFeed.StoreIconUrls.TryGetValue(source, out var url))
                _ = ArtworkService.GetUrlAsync(url, $"storeicon_{source}").ContinueWith(t => _view.DispatcherQueue.TryEnqueue(() =>
                {
                    if (t.Result != null) icon.Image = new BitmapImage { UriSource = new Uri(t.Result), DecodePixelWidth = 32 };
                }), TaskScheduler.Default);
            return _storeIcons[source] = icon;
        }

        private static string StoreName(GameSource s) => UnifiedStore.StoreName(s);

        // The rail lays out with these on every move. Kept while the games are the same list (LibraryService hands out the
        // same one until the library changes) and nothing new was recorded (PlayStats.Changed), and for a few seconds at
        // most: the record can also take in old unlocks quietly, and whose accounts count can change with a sign-in.
        private const long AchievementRecheckMs = 10_000;
        private sealed record KeptAchievements(IReadOnlyList<Game> Games, long Plays, long At, List<(Game Game, AchievementGameSummary Summary)> Shown);
        private KeptAchievements? _keptAchievements;

        /// <summary>The record's games that are in the library (for their art and their achievement list), the latest first.</summary>
        private List<(Game Game, AchievementGameSummary Summary)> AchievementGamesInLibrary()
        {
            var games = LibraryService.Games;
            long plays = System.Threading.Interlocked.Read(ref _playVersion), now = Environment.TickCount64;
            if (_keptAchievements is { } kept && ReferenceEquals(kept.Games, games) && kept.Plays == plays && now - kept.At < AchievementRecheckMs)
                return kept.Shown;
            var shown = AchievementGamesIn(games);
            _keptAchievements = new KeptAchievements(games, plays, now, shown);
            return shown;
        }

        /// <summary>
        /// The record's games among <paramref name="games"/>, the latest first. Touches no view and nothing of this page
        /// but what it is given: the warm-up runs it off the UI thread (the record and the lists of games lock themselves;
        /// the accounts it looks for read a few files).
        /// </summary>
        private static List<(Game Game, AchievementGameSummary Summary)> AchievementGamesIn(IReadOnlyList<Game> games)
        {
            var byKey = new Dictionary<string, Game>();
            foreach (var g in games)
                if (PlayStats.AchievementKey(g) is string key) byKey.TryAdd(key, g);
            var shown = new List<(Game, AchievementGameSummary)>();
            var seen = new HashSet<string>();
            foreach (var s in PlayStats.AchievementGames())
                if (byKey.TryGetValue(s.GameKey, out var g) && seen.Add(s.GameKey)) shown.Add((g, s));
            return shown;
        }

        // ── Sort and filter ─────────────────────────────────────────────

        private static string SortName(LibrarySort mode) => mode switch
        {
            LibrarySort.Alphabetical => L10n.Get("AZ"),
            LibrarySort.MostPlayed => L10n.Get("MostPlayed"),
            LibrarySort.DateAdded => L10n.Get("DateAdded"),
            _ => L10n.Get("RecentlyPlayed"),
        };

        /// <summary>
        /// X in the Library: how the games are sorted and which store they're from, or, in Emulated by system, how they are
        /// shown (no store sells those: the store does nothing there). While Emulated is one list, the choice to show it by system
        /// comes after the stores, once there are two systems. A applies a choice straight away
        /// (the list updates behind the panel); B closes it.
        /// </summary>
        private void OpenSortAndFilter()
        {
            var panel = new PadPanel(PanelSide.Right, L10n.Get("Library"), L10n.Get("SortAndFilter"));
            void Fill(int focus, bool onShow = false)
            {
                var rows = new List<PadRow> { PadRow.Section(L10n.Get("SortBy")) };
                foreach (var mode in LibraryViewModel.Sorts)
                    rows.Add(new PadRow
                    {
                        Label = SortName(mode), Glyph = _model.Sort == mode ? "" : "",
                        Detail = mode switch
                        {
                            LibrarySort.MostPlayed => L10n.Get("ByTimePlayedFromYourLaunchersAndScarlett"),
                            LibrarySort.DateAdded => L10n.Get("ByWhenAGameWasFirstInstalledOrAdded"),
                            _ => null,
                        },
                        Invoke = () => { int at = panel.List.Index; _model.Run(LibraryViewModel.SortBy, mode); Build(); _host.UpdateFooter(); Fill(at); },
                    });
                if (!_model.BySystem)
                {
                    rows.Add(PadRow.Section(L10n.Get("Store")));
                    foreach (var store in _model.Stores())
                        rows.Add(new PadRow
                        {
                            Label = store is GameSource s ? StoreName(s) : L10n.Get("AllStores"), Glyph = _model.StoreFilter == store ? "" : "",
                            Invoke = () => { int at = panel.List.Index; _model.Run(LibraryViewModel.FilterStore, store); Build(); _host.UpdateFooter(); Fill(at); },
                        });
                }
                if (_model.Section == LibraryViewModel.Emulated && (_model.BySystem || _model.Systems().Count > 0))
                {
                    rows.Add(PadRow.Section(L10n.Get("Show")));
                    if (onShow) focus = rows.Count + (SettingsStore.Data.EmulatedBySystem ? 1 : 0); // the stores above came or went
                    foreach (bool bySystem in new[] { false, true })
                        rows.Add(new PadRow
                        {
                            Label = L10n.Get(bySystem ? "BySystem" : "OneList"), Glyph = SettingsStore.Data.EmulatedBySystem == bySystem ? "" : "",
                            Invoke = () => { ShowBySystem(bySystem); Fill(0, onShow: true); },
                        });
                }
                // Last, so that the rows above keep their places. Without a Steam Family there is nothing to choose.
                if (_model.Section == LibraryViewModel.AllGames && _feed.HasFamilyGames)
                {
                    rows.Add(PadRow.Section("Steam"));
                    rows.Add(LibrarySettingsRows.FamilyGamesRow(_feed, indent: false));
                }
                panel.List.SetRows(rows, focus);
            }
            Fill(1 + Array.IndexOf(LibraryViewModel.Sorts, _model.Sort));
            panel.SetHints(("A", L10n.Get("Choose")), ("B", L10n.Get("Done")));
            _host.OpenPanel(panel);
        }

        /// <summary>Emulated as its systems' tiles or as one list, as Settings → Library → Display has it too.</summary>
        private void ShowBySystem(bool bySystem)
        {
            SettingsStore.Data.EmulatedBySystem = bySystem;
            SettingsStore.Save();
            Build();
            _host.UpdateFooter();
        }

        // ── Search: the bar filters the list as you type ────────────────

        public bool SearchEditing => _search.IsEditing;

        public void BeginTyping() => _search.Begin();

        // The grid follows every keystroke: there's nothing left to search for.
        public void SubmitSearch() { }

        // ── Downloads ───────────────────────────────────────────────────

        private int _dlRow;   // -1 = "Pause all / Cancel all" bar, 0.. = downloads
        private int _dlCol;   // MainColumn, FirstColumn or CancelColumn; the bar on top has the first and the last
        /// <summary>Pause, Resume or Download now; Download first, on a waiting download that isn't next; Cancel.</summary>
        private const int MainColumn = 0, FirstColumn = 1, CancelColumn = 2;
        private readonly List<(DownloadJob Job, Border Frame, TextBlock Status, ProgressBar Bar, Border Pause, TextBlock PauseText, FontIcon PauseIcon, Border First, TextBlock FirstText, FontIcon FirstIcon, Border Cancel, Border FreeSpace)> _dlRows = new();
        private Border? _pauseAll, _cancelAll;
        private TextBlock? _pauseAllText;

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

        /// <summary>The downloads in the order the page lists them.</summary>
        private static List<DownloadJob> ListedDownloads() => DownloadQueue.Listed(DownloadManager.Jobs, job => job.State);

        /// <summary>"Pause all / Cancel all" on top, the active download as a large card, then the queue.</summary>
        private void BuildDownloads()
        {
            var jobs = ListedDownloads();
            // The cursor stays on its download when the order changes (Download first), or the next press would act on another.
            if (FocusedJob is DownloadJob focused && jobs.IndexOf(focused) is >= 0 and int at) _dlRow = at;
            _dlRow = Math.Clamp(_dlRow, -1, jobs.Count - 1);
            _downloadsList.Children.Clear();
            _dlRows.Clear();
            int active = jobs.Count(j => j.Active);
            _count.Text = jobs.Count == 0 ? "" : L10n.Format(active == 1 ? "OneDownload" : "DownloadCount", active);

            _pauseAll = ActionButton("", L10n.Get("PauseAll"), out _pauseAllText, out _, () => { _dlRow = -1; _dlCol = MainColumn; DownloadInput(PadButton.A); });
            _cancelAll = ActionButton("", L10n.Get("CancelAll"), out _, out _, () => { _dlRow = -1; _dlCol = CancelColumn; DownloadInput(PadButton.A); });
            var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 0, 0, 6), Children = { _pauseAll, _cancelAll } };
            _downloadsList.Children.Add(bar);

            if (jobs.Count == 0)
            {
                bar.Opacity = 0.4;
                var none = new TextBlock { FontSize = TypeRamp.Subtitle, Opacity = 0.75, TextWrapping = TextWrapping.WrapWholeWords, Margin = new Thickness(0, 30, 0, 0) };
                ButtonGlyph.Say(none, L10n.Marked("NothingDownloadingPickGameGamePass"));
                _downloadsList.Children.Add(none);
                UpdateDownloadRows();
                return;
            }

            for (int i = 0; i < jobs.Count; i++)
            {
                var job = jobs[i];
                bool big = i == 0;
                if (i == 1) _downloadsList.Children.Add(new TextBlock { Text = L10n.Get("UpNext"), FontSize = TypeRamp.BodySmall, FontWeight = TypeRamp.SemiBold, Opacity = 0.6, Margin = new Thickness(4, 12, 0, 0) });

                var art = new Image { Stretch = Stretch.UniformToFill };
                var artBox = new Grid
                {
                    Width = big ? 320 : 128, Height = big ? 180 : 72, CornerRadius = Shape.CornerMedium,
                    Background = new SolidColorBrush(Palette.ArtPlaceholder), Children = { art },
                };
                var url = job.Item.HeroUrl ?? job.Item.CoverUrl;
                if (job.Updates is { } installed) ShowWideArt(installed, art, big ? 640 : 256);
                else if (url != null)
                    _ = ArtworkService.GetUrlAsync(url, $"store_{job.Source}_{job.Item.Id}_{(job.Item.HeroUrl != null ? "hero" : "cover")}")
                        .ContinueWith(t => _view.DispatcherQueue.TryEnqueue(() => { if (t.Result != null) art.Source = new BitmapImage { UriSource = new Uri(t.Result), DecodePixelWidth = big ? 640 : 256 }; }), TaskScheduler.Default);

                var status = new TextBlock { FontSize = big ? TypeRamp.BodyLarge : TypeRamp.BodySmall, Opacity = 0.8, TextTrimming = TextTrimming.CharacterEllipsis };
                var progress = new ProgressBar { Height = big ? 6 : 4, Minimum = 0, Maximum = 1, Foreground = new SolidColorBrush(Palette.OverlayLight), Background = new SolidColorBrush(Palette.LightAt(Theming.Opacity.Strong)) };
                var info = new StackPanel { Spacing = big ? 10 : 6, VerticalAlignment = VerticalAlignment.Center };
                info.Children.Add(new TextBlock { Text = (job.Item.Source == GameSource.Xbox ? "Xbox" : job.Item.Source.ToString()) + (job.Updates != null ? " · " + L10n.Get("UpdateGame") : ""), FontSize = TypeRamp.Label, Opacity = 0.6 });
                info.Children.Add(new TextBlock { Text = job.Title, FontSize = big ? TypeRamp.TitleLarge : TypeRamp.Subtitle, FontWeight = TypeRamp.Bold, TextTrimming = TextTrimming.CharacterEllipsis });
                info.Children.Add(status);
                info.Children.Add(progress);

                int row = i;
                var pause = ActionButton("", L10n.Get("Pause"), out var pauseText, out var pauseIcon, () => { _dlRow = row; _dlCol = MainColumn; DownloadInput(PadButton.A); });
                var cancel = ActionButton("", L10n.Get("Cancel"), out _, out _, () => { _dlRow = row; _dlCol = CancelColumn; DownloadInput(PadButton.A); });
                var first = ActionButton("\uE74A", L10n.Get("DownloadFirst"), out var firstText, out var firstIcon, () => { _dlRow = row; _dlCol = FirstColumn; DownloadInput(PadButton.A); });
                // Touch only: on the controller it is Y, so it stays out of the ←/→ columns.
                var freeSpace = ActionButton("", L10n.Get("FreeUpSpace"), out _, out _, _host.OpenStorageToFreeSpace);
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center, Children = { pause, first, cancel, freeSpace } };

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
                _downloadsList.Children.Add(frame);
                _dlRows.Add((job, frame, status, progress, pause, pauseText, pauseIcon, first, firstText, firstIcon, cancel, freeSpace));
            }
            UpdateDownloadRows();
        }

        /// <summary>Refresh progress, button labels and focus rings in place (called on every download update).</summary>
        /// <param name="follow">Scroll to the cursor's row. Not for a progress update: it pulled a list the wheel had moved back.</param>
        private void UpdateDownloadRows(bool follow = true)
        {
            bool content = _host.HasFocus(this) && InDownloads;
            // Its button has gone (the download runs now). On the mark that took the button's place the cursor stays: a second
            // press there does nothing, where on Download now it would pause the running download.
            if (_dlCol == FirstColumn && !(FocusedJob is { } at && (DownloadManager.CanGoFirst(at) || DownloadManager.IsNext(at)))) _dlCol = MainColumn;
            if (_pauseAllText != null) _pauseAllText.Text = L10n.Get(DownloadManager.ResumesAll ? "ResumeAll" : "PauseAll");
            if (_pauseAll != null) _pauseAll.BorderBrush = content && _dlRow == -1 && _dlCol == MainColumn ? Palette.FocusRingBrush : NoRing;
            if (_cancelAll != null) _cancelAll.BorderBrush = content && _dlRow == -1 && _dlCol == CancelColumn ? Palette.FocusRingBrush : NoRing;

            for (int i = 0; i < _dlRows.Count; i++)
            {
                var (job, frame, status, bar, pause, pauseText, pauseIcon, first, firstText, firstIcon, cancel, freeSpace) = _dlRows[i];
                var text = job.Status;
                if (job.State == DownloadState.Downloading && job.Remaining is TimeSpan left) text += " · " + DownloadJob.Eta(left);
                status.Text = text;
                bar.Value = job.Progress;
                bar.IsIndeterminate = job.State is DownloadState.Starting or DownloadState.Installing;
                bar.Opacity = job.State == DownloadState.Queued ? 0.4 : 1;

                bool paused = job.State == DownloadState.Paused, failed = job.State == DownloadState.Failed, queued = job.InLine;
                pauseText.Text = job.NeedsSteamSignIn ? job.SteamSignInLabel : failed ? L10n.Get("Retry") : queued ? L10n.Get("DownloadNow") : paused ? L10n.Get("Resume") : L10n.Get("Pause");
                pauseIcon.Glyph = job.NeedsSteamSignIn ? "\uE77B" : failed ? "" : queued ? "" : paused ? "" : "";
                pause.Opacity = job.CanPause || job.NeedsSteamSignIn || failed || paused || queued ? 1 : 0.35;
                // "Download first", or the mark that it is next: accent, and without a button's fill.
                bool next = DownloadManager.IsNext(job);
                first.Visibility = next || DownloadManager.CanGoFirst(job) ? Visibility.Visible : Visibility.Collapsed;
                first.Background = next ? NoRing : new SolidColorBrush(Palette.LightAt(Theming.Opacity.Fill));
                firstText.Text = L10n.Get(next ? "DownloadIsNext" : "DownloadFirst");
                firstIcon.Glyph = next ? "\uE73E" : "\uE74A";
                if (next) firstText.Foreground = firstIcon.Foreground = new SolidColorBrush(Palette.Accent);
                else
                {
                    firstText.ClearValue(TextBlock.ForegroundProperty);
                    firstIcon.ClearValue(IconElement.ForegroundProperty);
                }
                freeSpace.Visibility = NeedsSpace(job) ? Visibility.Visible : Visibility.Collapsed;

                frame.BorderBrush = content && i == _dlRow ? new SolidColorBrush(Palette.LightAt(Theming.Opacity.FocusDim)) : NoRing;
                pause.BorderBrush = content && i == _dlRow && _dlCol == MainColumn ? Palette.FocusRingBrush : NoRing;
                cancel.BorderBrush = content && i == _dlRow && _dlCol == CancelColumn ? Palette.FocusRingBrush : NoRing;
                first.BorderBrush = content && i == _dlRow && _dlCol == FirstColumn ? Palette.FocusRingBrush : NoRing;
            }
            if (follow && _dlRow >= 0 && _dlRow < _dlRows.Count)
                _dlRows[_dlRow].Frame.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = true, VerticalAlignmentRatio = 0.3 });
            // Y's hint follows the focused job (Free up space for one that ran out of room).
            if (_host.IsShowing(this)) _host.UpdateFooter();
        }

        private DownloadJob? FocusedJob => _dlRow >= 0 && _dlRow < _dlRows.Count ? _dlRows[_dlRow].Job : null;

        private bool FocusedCanGoFirst => FocusedJob is { } job && DownloadManager.CanGoFirst(job);

        private void PutFirst(DownloadJob job)
        {
            DownloadManager.DownloadFirst(job);
            UpdateDownloadRows(); // a tap on the mark changes nothing in the queue, but moves the cursor there
        }

        /// <summary>To the next button of the row; Download first is passed over where it isn't offered.</summary>
        private void StepColumn(int by)
        {
            _dlCol += by;
            if (_dlCol == FirstColumn && !FocusedCanGoFirst) _dlCol += by;
        }

        /// <summary>To another row, on the same button if it has that one.</summary>
        private void StepRow(int by)
        {
            _dlRow += by;
            if (_dlCol == FirstColumn && !FocusedCanGoFirst) _dlCol = MainColumn;
        }

        /// <summary>Returns false when focus should leave the list (left edge / top).</summary>
        private bool DownloadInput(PadButton b)
        {
            var job = FocusedJob;
            // A theme preview starts, pauses, cancels, clears and reorders no download (docs/theme-packages.md, section 4);
            // Y on one that ran out of room still opens Storage.
            bool changes = b == PadButton.A && (_dlRow == -1 || job != null) || b == PadButton.X && job != null
                || b == PadButton.Y && FocusedCanGoFirst;
            if (changes && ThemePreview.Holds(PreviewGate.Install)) return true;
            switch (b)
            {
                case PadButton.Up when _dlRow > -1: StepRow(-1); break;
                case PadButton.Up: return false;
                case PadButton.Down when _dlRow < _dlRows.Count - 1: StepRow(1); break;
                case PadButton.Left when _dlCol > MainColumn: StepColumn(-1); break;
                case PadButton.Left: return false;
                case PadButton.Right when _dlCol < CancelColumn: StepColumn(1); break;
                case PadButton.A when _dlRow == -1:
                    if (_dlCol == MainColumn)
                    {
                        if (DownloadManager.ResumesAll) DownloadManager.ResumeAll();
                        else if (DownloadManager.PauseAll() is { } cantPause) _host.ShowToast(cantPause);
                    }
                    else if (DownloadManager.Jobs.Any(j => j.Active))
                        _host.Confirm(PanelSide.Right, L10n.Get("CancelAllDownloads"), L10n.Get("CancelAll"), () => { foreach (var j in DownloadManager.Jobs.ToList()) DownloadManager.Cancel(j); });
                    return true;
                case PadButton.A when job != null && _dlCol == MainColumn:
                    if (job.NeedsSteamSignIn) _host.OpenSteamAccount();
                    else if (job.InLine) DownloadManager.StartNow(job);
                    else if (job.State == DownloadState.Paused) DownloadManager.Resume(job);
                    else if (job.State == DownloadState.Failed) DownloadManager.Retry(job);
                    else if (job.CanPause) DownloadManager.Pause(job);
                    else _host.ShowToast(job.CantPauseText);
                    return true;
                case PadButton.A when job != null && _dlCol == FirstColumn: PutFirst(job); return true;
                case PadButton.A or PadButton.X when job != null:
                    if (!job.Active) DownloadManager.Remove(job);
                    else if (job.Updates != null) _host.StopUpdate(job);
                    else _host.Confirm(PanelSide.Right, L10n.Format("CancelDownloading0", job.Title), L10n.Get("CancelDownload"), () => DownloadManager.Cancel(job));
                    return true;
                // Before Download first: a job that failed for space may never have started.
                case PadButton.Y when job != null && NeedsSpace(job): _host.OpenStorageToFreeSpace(); return true;
                case PadButton.Y when job != null: PutFirst(job); return true;
                default: return true;
            }
            UiSound.Play(ElementSoundKind.Focus);
            UpdateDownloadRows();
            return true;
        }
    }
}
