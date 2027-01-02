using Scarlett.Layout;
using Scarlett.Services;
using Scarlett.Surfaces;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// The one cursor (docs/layout-renderer.md, section 7) fed Scarlett Default's frame, Home, the Library, Game Pass and
    /// the Store, and the code-defined regions of the other tabs, makes the moves the shell's own code made before the focus manager. The expected moves
    /// here were written down from that code (ShellPage.Focus.cs's zones, ShellPage.Search.cs, HomeSurface's HomeInput,
    /// HeroInput and StripInput, and the Library's, Game Pass's, the Store's and Friends' input) before it was removed:
    /// for each press a region can't use itself, where the cursor went, in every state that changes the answer.
    /// </summary>
    public sealed class FocusManagerTests
    {
        // ── The layouts and the states ───────────────────────────────────────

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void CombinedHeaderIsReachableAndReturnsToContent(bool fallback)
        {
            var plan = fallback ? ShellLayout.LastResort() : DefaultShell();
            var focus = new FocusManager(ShellLayout.HeaderFocus(plan, true, id => id != "power" && id != "downloads"));
            focus.Show(ScreenRegions.Plain);
            Assert.Equal("settings", Go(focus, OnScreen("main"), PadButton.Up));
            Assert.Equal("stay", Go(focus, OnHeader("settings"), PadButton.Right));
            Assert.Equal("main", Go(focus, OnHeader("settings"), PadButton.Down));
            Assert.Equal("main", Go(focus, OnHeader("settings"), PadButton.B));
            focus.Show(LibraryGraph(true));
            Assert.Equal("search", Go(focus, OnScreen("main"), PadButton.Up));
            Assert.Equal("settings", Go(focus, OnScreen("search"), PadButton.Up));
        }

        internal static LayoutPlan DefaultShell()
        {
            var package = new FolderPackageFiles(LayoutCatalogTests.DefaultPackageFolder());
            var result = ShellLayout.Build(package, id => id == ThemeLoader.DefaultId ? package : null);
            Assert.Empty(result.Problems.Select(p => p.ToString()));
            return result.Plan!;
        }

        internal static LayoutPlan DefaultHome()
        {
            var result = HomeLayout.Build(new FolderPackageFiles(LayoutCatalogTests.DefaultPackageFolder()));
            Assert.Empty(result.Problems.Select(p => p.ToString()));
            return result.Plan!;
        }

        internal static LayoutPlan DefaultLibrary()
        {
            var package = new FolderPackageFiles(LayoutCatalogTests.DefaultPackageFolder());
            var result = LibraryLayout.Build(package, id => id == ThemeLoader.DefaultId ? package : null);
            Assert.Empty(result.Problems.Select(p => p.ToString()));
            return result.Plan!;
        }

        /// <summary>
        /// The Library's regions as LibrarySurface gives them to the cursor, from Scarlett Default's <c>library.json</c>:
        /// the search bar counts as showing only while <paramref name="searchShowing"/> (it hides in Downloads).
        /// </summary>
        internal static FocusGraph LibraryGraph(bool searchShowing) => LibraryLayout.Focus(DefaultLibrary(), () => searchShowing);

        internal static LayoutPlan DefaultStore()
        {
            var package = new FolderPackageFiles(LayoutCatalogTests.DefaultPackageFolder());
            var result = StoreLayout.Build(package, id => id == ThemeLoader.DefaultId ? package : null);
            Assert.Empty(result.Problems.Select(p => p.ToString()));
            return result.Plan!;
        }

        /// <summary>The Store's regions as StoreSurface gives them to the cursor, from Scarlett Default's <c>store.json</c>.</summary>
        internal static FocusGraph StoreGraph() => StoreLayout.Focus(DefaultStore());

        internal static LayoutPlan DefaultGamePass()
        {
            var package = new FolderPackageFiles(LayoutCatalogTests.DefaultPackageFolder());
            var result = GamePassLayout.Build(package, id => id == ThemeLoader.DefaultId ? package : null);
            Assert.Empty(result.Problems.Select(p => p.ToString()));
            return result.Plan!;
        }

        /// <summary>Game Pass's regions as GamePassSurface gives them to the cursor, from Scarlett Default's <c>game-pass.json</c>.</summary>
        internal static FocusGraph GamePassGraph() => GamePassLayout.Focus(DefaultGamePass());

        /// <summary>
        /// What Home's moves depend on: where Quick Resume goes, whether it has games, whether the row's pick is a game
        /// (<c>home.on-game</c>), and whether the hero shows a Quick Resume card rather than the row's pick (which it does
        /// once the cursor has been on the cards, until it is back on the row). The hero shows a game (<c>home.hero</c>,
        /// and Options shows) when the row's pick is one, or when it shows a card.
        /// </summary>
        internal sealed record HomeState(QuickResumePlacement Placement, bool Cards, bool OnGame, bool FromQuickResume)
        {
            public bool Strip => Placement == QuickResumePlacement.Strip && Cards;
            public bool Dock => Placement == QuickResumePlacement.Dock && Cards;
            public bool Hero => OnGame || FromQuickResume && Cards && Placement != QuickResumePlacement.Row;
            public bool Options => Hero;

            public override string ToString() => $"{Placement}, cards {Cards}, on a game {OnGame}, hero from Quick Resume {FromQuickResume}";
        }

        public static IEnumerable<object[]> HomeStates() =>
            from placement in new[] { "Row", "Strip", "Dock" }
            from cards in new[] { true, false }
            from onGame in new[] { true, false }
            from fromQuickResume in new[] { true, false }
            select new object[] { placement, cards, onGame, fromQuickResume };

        internal static HomeState State(string placement, bool cards, bool onGame, bool fromQuickResume) =>
            new(Enum.Parse<QuickResumePlacement>(placement), cards, onGame, fromQuickResume);

        /// <summary>
        /// Home's regions as HomeSurface gives them to the cursor: the strip and the panel show only in their own
        /// position with games in Quick Resume, a move's <c>when</c> reads the feed's value (the hero's game, or whether
        /// the row's pick is a game), and the buttons have two places while Options shows.
        /// </summary>
        internal static FocusGraph HomeGraph(LayoutPlan plan, HomeState state)
        {
            var regions = new HomeRegions(plan);
            return FocusGraph.FromPlan(plan, start: regions.Main,
                showing: id => id == regions.Strip ? state.Strip : id == regions.Dock ? state.Dock : true,
                holds: when => LayoutValues.Shows(when.Is, when.Not, when.Feed switch
                {
                    HomeViewModel.HeroFeed => state.Hero ? "a game" : null,
                    HomeViewModel.OnGameFeed => state.OnGame,
                    _ => throw new InvalidOperationException($"Home's moves don't read {when.Feed}"),
                }),
                places: id => id == regions.Buttons && state.Options ? 2 : 1);
        }

        /// <summary>The cursor with Scarlett Default's frame (Downloads showing or not) and <paramref name="screen"/> showing.</summary>
        internal static FocusManager Cursor(FocusGraph screen, bool downloads = false)
        {
            var focus = new FocusManager(FocusGraph.FromPlan(DefaultShell(), showing: id => id != "downloads" || downloads));
            focus.Show(screen);
            return focus;
        }

        /// <summary>Where a move goes, as the tables write it: the region ("buttons:1" for a place past the first), or "stay".</summary>
        private static string Go(FocusManager focus, FocusSpot from, PadButton button) =>
            focus.Find(from, FocusManager.MoveOf(button)!) is { } to ? to.ToString() : "stay";

        private static FocusSpot OnScreen(string region, int place = 0) => new(false, region, place);
        private static FocusSpot OnHeader(string region) => new(true, region);

        // ── Home ─────────────────────────────────────────────────────────────

        /// <summary>
        /// Today's moves on Home, for the presses its regions send on (the ones the region can't use itself), written from
        /// HomeSurface before the focus manager: "power" is the header's last button (LeaveContent(Up)).
        /// </summary>
        private static string TodayOnHome(string from, int place, PadButton button, HomeState s) => (from, button) switch
        {
            // HomeInput: Up to the strip when it shows; otherwise (SelectAboveRow) to Play on a game, the header on the Full library tile.
            ("row", PadButton.Up) => s.Strip ? "strip" : s.OnGame ? "buttons" : "power",
            // HeroInput: Left from Play does nothing; Right past the last button to the panel when it shows; Up to the
            // header; Down to the strip when it shows, otherwise the row; B to the row.
            ("buttons", PadButton.Left) => "stay",
            ("buttons", PadButton.Right) => s.Dock ? "dock" : "stay",
            ("buttons", PadButton.Up) => "power",
            ("buttons", PadButton.Down) => s.Strip ? "strip" : "row",
            ("buttons", PadButton.B) => "row",
            // StripInput on the strip: Up as from the row (SelectAboveRow); Down and B to the row.
            ("strip", PadButton.Up) => s.OnGame ? "buttons" : "power",
            ("strip", PadButton.Down or PadButton.B) => "row",
            // StripInput on the panel: Up past the first card to the header, Down past the last to the row, Left to the
            // buttons (Options when it shows), B to the row.
            ("dock", PadButton.Up) => "power",
            ("dock", PadButton.Down or PadButton.B) => "row",
            ("dock", PadButton.Left) => s.Options ? "buttons:1" : "buttons",
            _ => throw new InvalidOperationException($"{from} doesn't send {button} on"),
        };

        /// <summary>The presses each Home region sends on to the cursor under Scarlett Default, at a place.</summary>
        private static IEnumerable<PadButton> SentOn(string region, int place, HomeState s) => region switch
        {
            "row" => new[] { PadButton.Up },
            // Between Play and Options Home moves itself: Left from Options, Right from Play while Options shows.
            "buttons" => new[] { PadButton.Up, PadButton.Down, PadButton.B }
                .Concat(place == 0 ? new[] { PadButton.Left } : Array.Empty<PadButton>())
                .Concat(place == 0 && s.Options ? Array.Empty<PadButton>() : new[] { PadButton.Right }),
            "strip" => new[] { PadButton.Up, PadButton.Down, PadButton.B },
            "dock" => new[] { PadButton.Up, PadButton.Down, PadButton.Left, PadButton.B },
            _ => Array.Empty<PadButton>(),
        };

        [Theory]
        [MemberData(nameof(HomeStates))]
        public void HomeMakesTodaysMovesInEveryState(string placement, bool cards, bool onGame, bool fromQuickResume)
        {
            var s = State(placement, cards, onGame, fromQuickResume);
            var plan = DefaultHome();
            var regions = new HomeRegions(plan);
            Assert.Equal(("row", "buttons", "strip", "dock"), (regions.Main, regions.Buttons, regions.Strip, regions.Dock));
            var focus = Cursor(HomeGraph(plan, s));
            Assert.Equal(OnScreen("row"), focus.Cursor);

            var on = new List<string> { "row", "buttons" };
            if (s.Strip) on.Add("strip");
            if (s.Dock) on.Add("dock");
            foreach (var region in on)
                for (int place = 0; place < (region == "buttons" && s.Options ? 2 : 1); place++)
                    foreach (var button in SentOn(region, place, s))
                    {
                        string today = TodayOnHome(region, place, button, s);
                        string now = Go(focus, OnScreen(region, place), button);
                        Assert.True(today == now, $"{region}:{place} {button} ({s}): today {today}, now {now}");
                    }
        }

        [Theory]
        [MemberData(nameof(HomeStates))]
        public void FromTheHeaderDownAndBGoToPlayWhileTheHeroShowsAGameOtherwiseTheRow(string placement, bool cards, bool onGame, bool fromQuickResume)
        {
            var s = State(placement, cards, onGame, fromQuickResume);
            foreach (bool downloads in new[] { true, false })
            {
                var focus = Cursor(HomeGraph(DefaultHome(), s), downloads);
                foreach (var button in downloads ? new[] { "downloads", "settings", "power" } : new[] { "settings", "power" })
                    foreach (var press in new[] { PadButton.Down, PadButton.B })
                        Assert.Equal(s.Hero ? "buttons" : "row", Go(focus, OnHeader(button), press));
            }
        }

        [Fact]
        public void HomesRegionsStepAlongTheirOwnAxis()
        {
            // As Home steps today: the row and the strip across, the panel down; the buttons step between Play and Options itself.
            var regions = new HomeRegions(DefaultHome());
            Assert.Equal(("previous", "next"), (regions.Inside("row", PadButton.Left), regions.Inside("row", PadButton.Right)));
            Assert.Equal(("previous", "next"), (regions.Inside("strip", PadButton.Left), regions.Inside("strip", PadButton.Right)));
            Assert.Equal(("previous", "next"), (regions.Inside("dock", PadButton.Up), regions.Inside("dock", PadButton.Down)));
            Assert.Null(regions.Inside("row", PadButton.Up));
            Assert.Null(regions.Inside("buttons", PadButton.Right));
            Assert.True(regions.IsQuickResume("strip") && regions.IsQuickResume("dock"));
            Assert.False(regions.IsQuickResume("row") || regions.IsQuickResume("buttons") || regions.IsQuickResume(null));
        }

        // ── The header ───────────────────────────────────────────────────────

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void TheHeaderStepsAlongItsShowingButtonsAndGoesDownIntoTheTab(bool downloads)
        {
            var focus = Cursor(ScreenRegions.Plain, downloads);
            var buttons = downloads ? new[] { "downloads", "settings", "power" } : new[] { "settings", "power" };
            for (int i = 0; i < buttons.Length; i++)
            {
                var from = OnHeader(buttons[i]);
                // ZoneInput's Header: Left and Right by place among the buttons showing, stopping at the ends; Up nothing;
                // Down and B into the tab, where it starts.
                Assert.Equal(i > 0 ? buttons[i - 1] : "stay", Go(focus, from, PadButton.Left));
                Assert.Equal(i < buttons.Length - 1 ? buttons[i + 1] : "stay", Go(focus, from, PadButton.Right));
                Assert.Equal("stay", Go(focus, from, PadButton.Up));
                Assert.Equal("main", Go(focus, from, PadButton.Down));
                Assert.Equal("main", Go(focus, from, PadButton.B));
                Assert.True(focus.Find(from, FocusManager.Down)!.Value is { InFrame: false });
            }
        }

        // ── The Library ──────────────────────────────────────────────────────

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void TheLibraryMakesTodaysMoves(bool searchShowing)
        {
            // searchShowing is false in Downloads, where the search bar is collapsed.
            var focus = Cursor(LibraryGraph(searchShowing));
            var main = OnScreen(ScreenRegions.Main);
            Assert.Equal(main, focus.Cursor);

            // The grid (or Downloads' list) past its edge: Up to the search bar (SelectSearch), or to the header in
            // Downloads (LeaveContent(Up)); Left to the rail; Down and Right nothing.
            Assert.Equal(searchShowing ? "search" : "power", Go(focus, main, PadButton.Up));
            Assert.Equal("rail", Go(focus, main, PadButton.Left));
            Assert.Equal("stay", Go(focus, main, PadButton.Down));
            Assert.Equal("stay", Go(focus, main, PadButton.Right));

            // The rail (ZoneInput's Rail) past its ends: Up from the top to the header, Down from the bottom nothing;
            // Right and A into the section; B into the section (then Home); Left nothing.
            var rail = OnScreen(ScreenRegions.Rail);
            Assert.Equal("power", Go(focus, rail, PadButton.Up));
            Assert.Equal("stay", Go(focus, rail, PadButton.Down));
            Assert.Equal("main", Go(focus, rail, PadButton.Right));
            Assert.Equal("main", Go(focus, rail, PadButton.B));
            Assert.Equal("stay", Go(focus, rail, PadButton.Left));

            // Up from the rail lands on the header's last button whether Downloads shows or not.
            Assert.Equal("power", Go(Cursor(LibraryGraph(searchShowing), downloads: true), rail, PadButton.Up));

            // From the header, Down and B go into the Library where it starts: the grid (or Downloads' list).
            Assert.Equal("main", Go(focus, OnHeader("settings"), PadButton.Down));
            Assert.Equal("main", Go(focus, OnHeader("power"), PadButton.B));
        }

        // ── The search bars ──────────────────────────────────────────────────

        public static IEnumerable<object[]> SearchScreens() => new[] { new object[] { "library" }, new object[] { "gamepass" }, new object[] { "store" } };

        private static FocusGraph SearchScreen(string screen) => screen switch
        {
            "library" => LibraryGraph(searchShowing: true),
            "store" => StoreGraph(),
            _ => GamePassGraph(),
        };

        [Theory]
        [MemberData(nameof(SearchScreens))]
        public void TheSearchBarsAreReachedAndLeftAsToday(string screen)
        {
            var focus = Cursor(SearchScreen(screen));
            // Onto the bar: Up from the top of the content (SelectSearch).
            Assert.Equal("search", Go(focus, OnScreen(ScreenRegions.Main), PadButton.Up));
            // Off it (LeaveSearch): Up on to the header's last button, Down and B back to the content.
            var search = OnScreen(ScreenRegions.Search);
            Assert.Equal("power", Go(focus, search, PadButton.Up));
            Assert.Equal("main", Go(focus, search, PadButton.Down));
            Assert.Equal("main", Go(focus, search, PadButton.B));
            // Game Pass and the Store have no rail: Left from their content goes nowhere.
            if (screen != "library") Assert.Equal("stay", Go(focus, OnScreen(ScreenRegions.Main), PadButton.Left));
        }

        // ── Friends and the other tabs ───────────────────────────────────────

        [Fact]
        public void APlainTabGoesUpToTheHeaderAndNowhereElse()
        {
            var focus = Cursor(ScreenRegions.Plain);
            var main = OnScreen(ScreenRegions.Main);
            Assert.Equal("power", Go(focus, main, PadButton.Up));
            foreach (var button in new[] { PadButton.Down, PadButton.Left, PadButton.Right, PadButton.B })
                Assert.Equal("stay", Go(focus, main, button));
            // A press that isn't a move moves nothing.
            Assert.Null(FocusManager.MoveOf(PadButton.A));
            Assert.Null(FocusManager.MoveOf(PadButton.LB));
        }

        // ── Tab switches ─────────────────────────────────────────────────────

        [Fact]
        public void ShowingATabPutsTheCursorWhereItStartsButKeepsTheSameTabsSearchBar()
        {
            var home = HomeGraph(DefaultHome(), State("Strip", true, true, false));
            var library = LibraryGraph(searchShowing: true);
            var gamePass = GamePassGraph();
            var focus = Cursor(home);
            Assert.Equal(OnScreen("row"), focus.Cursor);

            // From the header, the strip or the buttons: the next tab starts on its content.
            foreach (var spot in new[] { OnHeader("power"), OnScreen("strip"), OnScreen("buttons", 1) })
            {
                focus.Show(home);
                focus.Put(spot);
                focus.Show(library, keep: ScreenRegions.Search);
                Assert.Equal(OnScreen(ScreenRegions.Main), focus.Cursor);
            }

            // The same tab shown again with the cursor on its search bar: it stays there; anywhere else, back to the start.
            focus.Put(OnScreen(ScreenRegions.Search));
            focus.Show(library, keep: ScreenRegions.Search);
            Assert.Equal(OnScreen(ScreenRegions.Search), focus.Cursor);
            focus.Put(OnScreen(ScreenRegions.Rail));
            focus.Show(library, keep: ScreenRegions.Search);
            Assert.Equal(OnScreen(ScreenRegions.Main), focus.Cursor);
            focus.Put(OnHeader("settings"));
            focus.Show(library, keep: ScreenRegions.Search);
            Assert.Equal(OnScreen(ScreenRegions.Main), focus.Cursor);

            // Another tab with a search bar of its own doesn't keep the Library's.
            focus.Put(OnScreen(ScreenRegions.Search));
            focus.Show(gamePass, keep: ScreenRegions.Search);
            Assert.Equal(OnScreen(ScreenRegions.Main), focus.Cursor);

            // Back on Home it starts on the row, and the header leads into Home's own regions again.
            focus.Show(home);
            Assert.Equal(OnScreen("row"), focus.Cursor);
            Assert.Equal("buttons", Go(focus, OnHeader("power"), PadButton.Down));

            // Drawn again from another layout, the regions change and the cursor stays put.
            focus.Put(OnScreen("buttons", 1));
            focus.Redraw(HomeGraph(DefaultHome(), State("Dock", true, true, false)));
            Assert.Equal(OnScreen("buttons", 1), focus.Cursor);
        }

        // ── The manager itself ───────────────────────────────────────────────

        [Fact]
        public void AMoveTakesTheFirstTargetThatShowsAndHoldsAndLandsOnTheLastPlaceComingFromTheRight()
        {
            static IReadOnlyDictionary<string, IReadOnlyList<MoveTarget>> Moves(string move, params MoveTarget[] targets) =>
                new Dictionary<string, IReadOnlyList<MoveTarget>> { [move] = targets };
            var when = new LayoutWhen("home.on-game", null, "test");
            bool showsA = true, holds = true;
            var screen = new FocusGraph(new[]
            {
                new FocusRegion("start", null, Moves("left", new MoveTarget("a", when), new MoveTarget("b"))),
                new FocusRegion("a", null, LayoutNode.NoMoves),
                new FocusRegion("b", null, LayoutNode.NoMoves),
            }, "start", showing: id => id != "a" || showsA, holds: _ => holds, places: id => id == "a" ? 3 : 1);
            var focus = Cursor(screen);

            Assert.Equal(new FocusSpot(false, "a", 2), focus.Find(FocusManager.Left));
            holds = false;
            Assert.Equal(new FocusSpot(false, "b"), focus.Find(FocusManager.Left));
            (holds, showsA) = (true, false);
            Assert.Equal(new FocusSpot(false, "b"), focus.Find(FocusManager.Left));
            // A move the screen doesn't name goes on from the frame's content: Up to the header.
            Assert.Equal(new FocusSpot(true, "power"), focus.Find(FocusManager.Up));
            Assert.Null(focus.Find(FocusManager.Right));
            // A region the screen doesn't have (or a move to one) leaves the cursor where it is.
            Assert.Null(focus.Find(new FocusSpot(false, "nowhere"), FocusManager.Left));
        }

        /// <summary>A tab with "top", a list in the middle and "end" below it, one above the other.</summary>
        private static FocusGraph Column(Func<bool> empty, Func<bool> showing, bool spatial = false, string start = "top")
        {
            static IReadOnlyDictionary<string, IReadOnlyList<MoveTarget>> Moves(params (string Move, string To)[] moves) =>
                moves.ToDictionary(m => m.Move, m => (IReadOnlyList<MoveTarget>)new[] { new MoveTarget(m.To) });
            var y = new Dictionary<string, double> { ["top"] = 0, ["list"] = 100, ["end"] = 200 };
            return new FocusGraph(new[]
            {
                new FocusRegion("top", null, spatial ? LayoutNode.NoMoves : Moves(("down", "list"))),
                new FocusRegion("list", null, spatial ? LayoutNode.NoMoves : Moves(("up", "top"), ("down", "end"))),
                new FocusRegion("end", null, spatial ? LayoutNode.NoMoves : Moves(("up", "list"), ("back", "list"))),
            }, start, showing: id => id != "list" || showing(), spatial: spatial,
                bounds: id => new FocusRect(0, y[id], 100, 50), empty: id => id == "list" && empty());
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AMoveGoesPastAListWithNoItems(bool spatial)
        {
            bool empty = false;
            var focus = Cursor(Column(() => empty, () => true, spatial));
            Assert.Equal(OnScreen("list"), focus.Find(FocusManager.Down));
            empty = true;
            Assert.Equal(OnScreen("end"), focus.Find(FocusManager.Down));
            Assert.Equal(OnScreen("top"), focus.Find(OnScreen("end"), FocusManager.Up));
            // B still lands on it: its own B is what leaves the tab.
            if (!spatial) Assert.Equal(OnScreen("list"), focus.Find(OnScreen("end"), FocusManager.Back));
        }

        private static FocusRegion Region(string id, string move, params string[] to) =>
            new(id, null, new Dictionary<string, IReadOnlyList<MoveTarget>> { [move] = to.Select(t => new MoveTarget(t)).ToArray() });

        [Fact]
        public void BackTakesTheFirstShowingTargetEvenAnEmptyListSoItNeverBounces()
        {
            bool showing = true;
            var focus = Cursor(new FocusGraph(new[]
            {
                new FocusRegion("main", null, LayoutNode.NoMoves), Region("a", "back", "main", "b"), Region("b", "back", "main", "a"),
            }, "main", showing: id => id != "main" || showing, empty: id => id == "main"));
            Assert.Equal(OnScreen("main"), focus.Find(OnScreen("a"), FocusManager.Back));
            Assert.Equal(OnScreen("main"), focus.Find(OnScreen("b"), FocusManager.Back));
            // One that is hidden is still passed over.
            showing = false;
            Assert.Equal(OnScreen("b"), focus.Find(OnScreen("a"), FocusManager.Back));
        }

        [Fact]
        public void AMoveTriesTheWayPastEachEmptyListInOrder()
        {
            // The first empty list leads nowhere (it names no way down, or only one back to itself); the second leads on.
            foreach (var first in new[] { new FocusRegion("a", null, LayoutNode.NoMoves), Region("a", "down", "a"), Region("a", "down", "b", "a") })
            {
                var focus = Cursor(new FocusGraph(new[]
                {
                    Region("top", "down", "a", "b"), first, Region("b", "down", "a", "end"), new FocusRegion("end", null, LayoutNode.NoMoves),
                }, "top", empty: id => id is "a" or "b"));
                Assert.Equal(OnScreen("end"), focus.Find(FocusManager.Down));
            }
            // A target with something in it comes before any way past an empty one.
            var direct = Cursor(new FocusGraph(new[]
            {
                Region("top", "down", "a", "b"), Region("a", "down", "end"), new FocusRegion("b", null, LayoutNode.NoMoves), new FocusRegion("end", null, LayoutNode.NoMoves),
            }, "top", empty: id => id == "a"));
            Assert.Equal(OnScreen("b"), direct.Find(FocusManager.Down));
        }

        [Fact]
        public void EmptyListsNamingEachOtherLeaveTheCursorWhereItIs()
        {
            static IReadOnlyDictionary<string, IReadOnlyList<MoveTarget>> Down(string to) =>
                new Dictionary<string, IReadOnlyList<MoveTarget>> { ["down"] = new[] { new MoveTarget(to) } };
            var focus = Cursor(new FocusGraph(new[]
            {
                new FocusRegion("top", null, Down("a")), new FocusRegion("a", null, Down("b")), new FocusRegion("b", null, Down("a")),
            }, "top", empty: id => id != "top"));
            Assert.Null(focus.Find(FocusManager.Down));
        }

        [Fact]
        public void ACursorWhoseRegionHidOrEmptiedGoesBackToTheStart()
        {
            bool empty = false, showing = true;
            var focus = Cursor(Column(() => empty, () => showing));
            focus.Put(OnScreen("list"));
            Assert.Null(focus.Lost);
            showing = false;
            Assert.Equal(OnScreen("top"), focus.Lost);
            (showing, empty) = (true, true);
            Assert.Equal(OnScreen("top"), focus.Lost);
            focus.Put(OnHeader("power"));
            Assert.Null(focus.Lost);

            // The start itself is the empty list: nowhere better to go.
            focus.Show(Column(() => true, () => true, start: "list"));
            Assert.Null(focus.Lost);
        }
    }
}
