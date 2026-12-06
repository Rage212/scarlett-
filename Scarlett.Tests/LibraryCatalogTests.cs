using Scarlett.Models;
using Scarlett.Services.Library;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class LibraryCatalogTests
    {
        [Fact]
        public void GroupsStoreCopiesUnderTheRenamedTitle()
        {
            var steam = Installed("My Hades", GameSource.Steam, "123", lastPlayed: 10);
            steam.StoreName = "Hades II";
            var xbox = Installed("HADES II™", GameSource.Xbox, "xbox-id", lastPlayed: 20);
            var epic = Owned("Hades-II®", GameSource.Epic, "epic-id");
            var duplicate = Owned("Hades II", GameSource.Epic, "epic-id");
            var installed = Owned("Hades II", GameSource.Steam, "123");

            var entries = Build(new[] { steam, xbox }, owned: new[] { epic, duplicate, installed });

            var entry = Assert.Single(entries);
            Assert.Equal("My Hades", entry.Name);
            Assert.Equal("Hades II", entry.MatchName);
            Assert.Equal(new[] { steam, xbox }, entry.Games);
            Assert.Same(epic, Assert.Single(entry.Owned));
            Assert.Equal(new[] { GameSource.Steam, GameSource.Xbox, GameSource.Epic }, entry.Sources);
            Assert.Same(xbox, entry.Primary);
            Assert.Equal(20L, entry.LastPlayed);
            Assert.Same(entry, LibraryCatalog.FindByTitle(entries, "HADES-II™"));
        }

        [Fact]
        public void KeepsAnOwnedCopyWithADifferentStoreId()
        {
            var game = Installed("Hades II", GameSource.Steam, "installed-edition");
            var owned = Owned("Hades II", GameSource.Steam, "other-edition");

            var entry = Assert.Single(Build(new[] { game }, owned: new[] { owned }));

            Assert.Same(game, Assert.Single(entry.Games));
            Assert.Same(owned, Assert.Single(entry.Owned));
        }

        [Fact]
        public void SuppressesOwnedCopiesOfHiddenTitlesAcrossStores()
        {
            var hidden = Installed("Hidden Game", GameSource.Steam, "hidden");
            hidden.StoreName = "Hades II";
            var visible = Installed("Hades II", GameSource.Xbox, "visible");
            var owned = Owned("HADES-II™", GameSource.Epic, "owned");

            Assert.Empty(Build(hidden: new[] { hidden }, owned: new[] { owned }));
            var entry = Assert.Single(Build(new[] { visible }, new[] { hidden }, new[] { owned }));
            Assert.Same(visible, Assert.Single(entry.Games));
            Assert.Empty(entry.Owned);
        }

        [Fact]
        public void FindsTheExistingGameAfterARenameAndCanOpenAGameOutsideTheCatalog()
        {
            var manual = Installed("Old Name", GameSource.Manual, "manual");
            var entries = Build(new[] { manual });
            manual.Name = "New Name";
            var missing = Installed("Missing", GameSource.Steam, "missing");

            Assert.Same(Assert.Single(entries), LibraryCatalog.FindOrCreate(entries, manual));
            var fallback = LibraryCatalog.FindOrCreate(entries, missing);
            Assert.Same(missing, Assert.Single(fallback.Games));
            Assert.Equal("Missing", fallback.Name);
            Assert.Single(entries);
        }

        [Theory]
        [InlineData("", false, null, "Custom Name")]
        [InlineData("", true, null, "Custom Name|Hades II")]
        [InlineData("hades", false, null, "Custom Name|Hades II")]
        [InlineData("CUSTOM", false, null, "Custom Name")]
        [InlineData("hades", false, GameSource.Epic, "Custom Name|Hades II")]
        [InlineData("hades", false, GameSource.Steam, "Custom Name")]
        [InlineData("hades", false, GameSource.Gog, "")]
        public void FiltersInstalledAndOwnedTitles(string query, bool showAllGames, GameSource? source, string names)
        {
            var game = Installed("Custom Name", GameSource.Steam, "123");
            game.StoreName = "Hades";
            var entries = Build(new[] { game }, owned: new[]
            {
                Owned("Hades™", GameSource.Epic, "epic-1"),
                Owned("Hades II", GameSource.Epic, "epic-2"),
            });

            var matches = LibraryCatalog.FilterAndSort(entries, query, showAllGames, source, LibrarySort.Alphabetical, _ => null);

            Assert.Equal(names, string.Join("|", matches.Select(e => e.Name)));
        }

        [Theory]
        [InlineData((int)LibrarySort.Recent, "Zeta|Beta|Delta|Gamma|Alpha|Aardvark")]
        [InlineData((int)LibrarySort.Alphabetical, "Alpha|Beta|Delta|Gamma|Zeta|Aardvark")]
        [InlineData((int)LibrarySort.MostPlayed, "Delta|Gamma|Alpha|Beta|Zeta|Aardvark")]
        public void SortsInstalledGamesFirstWithTheExpectedTieBreakers(int mode, string names)
        {
            var alpha = Installed("Alpha", GameSource.Steam, "alpha", lastPlayed: 10);
            var beta = Installed("Beta", GameSource.Steam, "beta", lastPlayed: 50);
            var betaXbox = Installed("Beta", GameSource.Xbox, "beta-xbox", lastPlayed: 40);
            var delta = Installed("Delta", GameSource.Steam, "delta", lastPlayed: 20);
            var gamma = Installed("Gamma", GameSource.Steam, "gamma", lastPlayed: 20);
            var zeta = Installed("Zeta", GameSource.Steam, "zeta", lastPlayed: 60);
            var entries = Build(new[] { gamma, betaXbox, delta, zeta, beta, alpha },
                owned: new[] { Owned("Aardvark", GameSource.Steam, "aardvark") });
            var seconds = new Dictionary<Game, long> { [alpha] = 90, [beta] = 50, [betaXbox] = 70, [delta] = 90, [gamma] = 90 };

            var matches = LibraryCatalog.FilterAndSort(entries, "", true, null, (LibrarySort)mode,
                game => seconds.TryGetValue(game, out long value) ? value : null);

            Assert.Equal(names, string.Join("|", matches.Select(e => e.Name)));
        }

        [Fact]
        public void StorefrontInstallationStatusUsesTheSelectedStore()
        {
            var entries = Build(
                new[] { Installed("Alpha", GameSource.Steam, "alpha"), Installed("Zeta", GameSource.Epic, "zeta") },
                owned: new[] { Owned("Alpha", GameSource.Epic, "alpha-epic") });

            var results = LibraryCatalog.FilterAndSort(entries, "", true, GameSource.Epic, LibrarySort.Installation, _ => null).ToList();

            Assert.Equal(new[] { "Zeta", "Alpha" }, results.Select(entry => entry.Name));
            Assert.True(results[1].IsInstalledAt(GameSource.Steam));
            Assert.False(results[1].IsInstalledAt(GameSource.Epic));
            Assert.Single(results[1].Owned);
        }

        private static List<LibraryEntry> Build(Game[]? visible = null, Game[]? hidden = null, StoreItem[]? owned = null) =>
            LibraryCatalog.Build(visible ?? [], hidden ?? [],
                (owned ?? []).GroupBy(item => item.Source).ToDictionary(group => group.Key, group => group.ToList()));

        private static Game Installed(string name, GameSource source, string id, long lastPlayed = 0) =>
            new() { Name = name, Source = source, SourceId = id, LastPlayed = lastPlayed };

        private static StoreItem Owned(string title, GameSource source, string id) =>
            new() { Title = title, Source = source, Id = id };
    }
}
