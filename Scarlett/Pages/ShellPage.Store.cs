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
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.Core;
using Windows.System;

namespace Scarlett.Pages
{
    // The unified Store: every game listed once with its lowest price; a product page with every store's
    // offer, description, screenshots and trailers. Buying is the only hand-off to a store (checkout).
    public sealed partial class ShellPage
    {
        private const int ShelfPreview = 5;

        private readonly Dictionary<string, StoreGame> _storeGames = new();
        private List<(string Title, List<StoreGame> Games)> _shelves = new();
        private (string Query, List<StoreGame> Results)? _search;
        private readonly FrontBlock _storeFront = new("store_u");
        private FrontPicks.Store<StoreGame>? _storePicks;
        private HashSet<string> _storeFrontKeys = new();
        private bool _storeLoading;
        private string? _storeSearchStatus;

        // ── Shelves ─────────────────────────────────────────────────────

        private async void EnsureStoreLoaded(bool force = false)
        {
            if (_storeLoading) return;
            // Keep the laid-out cards when revisiting. Only their prices and statuses may have changed.
            if (_storeLoaded && !force) { RefreshStorePrices(); return; }
            _storeLoading = true;
            ShowStore();
            UpdateStoreInfo();
            try
            {
                var gamePass = _gpLoaded && _gpReady ? _gamePass : await LoadGamePassCatalogAsync(force);
                var installed = InstalledStoreIds();
                _shelves = await UnifiedStore.ShelvesAsync(gamePass.Where(g => !installed.Contains(g.Id)));
                foreach (var (_, games) in _shelves) foreach (var g in games) _storeGames[g.Key] = g;
            }
            catch (Exception ex) { DebugLogger.Log($"[Store] load failed: {ex.Message}"); }
            _storeLoaded = true;
            _storeLoading = false;
            PickStoreFront();
            ShowStore();
            UpdateStoreInfo();
            _ = EnrichVisibleAsync();
        }

        private void AlignStoreInfo() => StoreInfoText.Translation =
            new System.Numerics.Vector3(0, (float)(StoreHeaderTitle.BaselineOffset - StoreInfoText.BaselineOffset), 0);

        private void UpdateStoreInfo() => StoreInfoText.Text =
            _storeSearchStatus ?? L10n.Get(_storeLoading ? "LoadingTheStore" : "StoreFrontSubtitle");

        private void PickStoreFront()
        {
            _storePicks = FrontPicks.ForStore(_shelves, game => game.Key);
            _storeFrontKeys = _storePicks.Games.Select(game => game.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            UpdateStoreFront();
        }

        private void UpdateStoreFront()
        {
            if (_storePicks is not { Feature: { } feature } picks) { _storeFront.Update(new(null)); return; }

            static string Label(string shelf) => shelf switch
            {
                "Top sellers" => L10n.Get("FrontTopSeller"),
                "New releases" => L10n.Get("FrontNewRelease"),
                _ => UnifiedStore.ShelfLabel(shelf),
            };

            FrontCard? Spot(FrontPicks.Pick<StoreGame>? pick)
            {
                if (pick == null) return null;
                var game = pick.Game;
                var label = pick.Shelf == "Free games"
                    ? PriceWithStore(UnifiedStore.PriceLabel(game.EpicPromotion), GameSource.Epic) : Label(pick.Shelf);
                return new FrontCard(FrontStoreItem(game), Label: label, Detail: OfferPrice(game.Cheapest), Regular: RegularPrice(game.Cheapest));
            }

            var chips = new List<FrontChip>();
            bool included = feature.Game.Offers.Any(offer => offer.GamePass);
            foreach (var offer in feature.Game.Offers.Where(offer => offer.Price != null).OrderBy(offer => offer.Price).Take(included ? 3 : 4))
            {
                bool lowest = chips.Count == 0;
                chips.Add(new FrontChip(StoreName(offer.Source), OfferPrice(offer), lowest ? RegularPrice(offer) : null, Lowest: lowest));
            }
            if (included) chips.Add(new FrontChip(L10n.Get("GamePass"), L10n.Get("Included"), Included: true));

            FrontPanel? deals = null;
            if (picks.Deals.Count > 0)
            {
                int index = _shelves.FindIndex(shelf => shelf.Title == "Deals");
                var rows = picks.Deals.Select(game =>
                {
                    var best = game.Cheapest;
                    bool local = best?.Price != null;
                    var quote = game.FeaturedDeal;
                    int? percent = local ? FrontPicks.Discount(best!.Price, best.Regular) : quote?.Savings;
                    var detail = local ? PriceWithStore(OfferPrice(best), best!.Source)
                        : quote is { Price: string price } deal ? PriceWithStore(price, deal.Source) : null;
                    return new FrontCard(FrontStoreItem(game), Detail: detail,
                        Accent: percent is int value ? L10n.Format("PercentOff", value) : null);
                }).ToList();
                deals = new FrontPanel(UnifiedStore.ShelfLabel("Deals"), ViewAllTile(index, _shelves[index].Games.Count), rows);
            }

            var label = feature.Shelf == "Top sellers" ? L10n.Get("FrontTopSeller") : UnifiedStore.ShelfLabel(feature.Shelf);
            _storeFront.Update(new(new FrontCard(FrontStoreItem(feature.Game), Label: label, Chips: chips),
                Spot(picks.TopSpot), Spot(picks.BottomSpot), Right: deals));
        }

        private static string OfferPrice(StoreOffer? offer) =>
            offer is { GamePass: true, Price: null, PriceText: "Game Pass" } ? L10n.Get("GamePass") : UnifiedStore.PriceLabel(offer?.PriceText);

        private static string? RegularPrice(StoreOffer? offer) =>
            offer?.RegularText != offer?.PriceText ? offer?.RegularText : null;

        private static string? PriceWithStore(string price, GameSource source) =>
            price.Length == 0 ? null : $"{price} · {StoreName(source)}";

        private static StoreItem FrontStoreItem(StoreGame game) => new()
        {
            Id = game.Key, Title = game.Title, HeroUrl = game.HeroUrl, WideUrl = game.WideUrl, CoverUrl = game.CoverUrl,
        };

        private static StoreItem Tile(StoreGame g) => new()
        {
            Id = g.Key, Title = g.Title, WideUrl = g.WideUrl ?? g.HeroUrl ?? g.CoverUrl, Source = g.Cheapest?.Source ?? GameSource.Steam,
        };

        private void ShowStore()
        {
            StoreShelves.SetRetroStyle(SettingsStore.Data.BladesLayout);
            bool showFront = _search == null && !_storeLoading;
            StoreShelves.ShowHeader(showFront);
            var shelves = new List<Shelf>();
            if (_search is (string query, List<StoreGame> results))
                shelves.Add(new Shelf(L10n.Format("ResultsFor0", query), results.Take(ShelfPreview).Select(Tile).Append(ViewAllTile(-1, results.Count)).ToList()));
            for (int i = 0; i < _shelves.Count; i++)
            {
                var (title, games) = _shelves[i];
                var tiles = (showFront ? StorePreview(games) : games.Take(ShelfPreview)).Select(Tile).ToList();
                if (games.Count > tiles.Count) tiles.Add(ViewAllTile(i, games.Count));
                shelves.Add(new Shelf(UnifiedStore.ShelfLabel(title), tiles));
            }
            StoreShelves.SetShelves(shelves, _storeLoaded ? L10n.Get("CouldnTLoadTheStoreCheckConnection") : L10n.Get("Loading"), StoreBadge);
        }

        private IEnumerable<StoreGame> StorePreview(IEnumerable<StoreGame> games) =>
            games.Where(game => !_storeFrontKeys.Contains(game.Key)).Take(ShelfPreview);

        private static StoreItem ViewAllTile(int shelf, int count) => new() { Id = $"viewall:{shelf}", Title = L10n.Format("ViewAll0", count) };

        /// <summary>Price (lowest across stores) or your status for a game tile.</summary>
        private string? StoreBadge(StoreItem tile)
        {
            if (tile.Id.StartsWith("viewall:")) return null;
            if (!_storeGames.TryGetValue(tile.Id, out var g)) return null;
            var entry = EntryForTitle(g.Title);
            if (entry?.Installed == true) return L10n.Get("Installed");
            var job = g.Offers.Select(o => o.Item).Where(i => i != null).Select(i => DownloadManager.Find(i!)).FirstOrDefault(j => j is { Active: true });
            if (job != null) return job.Badge;
            if (entry?.Owned.Count > 0) return L10n.Get("Owned");
            var best = g.Cheapest;
            if (best == null) return null;
            if (best.GamePass && best.Price == null) return L10n.Get("GamePass");
            var text = UnifiedStore.PriceLabel(best.PriceText);
            if (best.RegularText != null && best.RegularText != best.PriceText) text += L10n.Format("WasPrice", best.RegularText);
            return text.Length > 0 ? text : null;
        }

        /// <summary>Fill in every store's price for the tiles on screen, a few at a time.</summary>
        private async Task EnrichVisibleAsync()
        {
            var attempted = new HashSet<StoreGame>();
            while (true)
            {
                var shelves = _shelves;
                var visible = (_storePicks?.Games ?? Enumerable.Empty<StoreGame>())
                    .Concat(shelves.SelectMany(shelf => StorePreview(shelf.Games)))
                    .Where(game => !game.Enriched && attempted.Add(game)).ToList();
                foreach (var batch in visible.Chunk(2))
                {
                    await Task.WhenAll(batch.Select(UnifiedStore.EnrichAsync));
                    if (!ReferenceEquals(shelves, _shelves) || _storeLoading) return;
                    RefreshStorePrices();
                    await Task.Delay(400); // spread requests out so price services don't rate-limit us
                    if (!ReferenceEquals(shelves, _shelves) || _storeLoading) return;
                }
                // Details can identify hardware omitted by the name filter. The replacement games need prices too.
                if (!shelves.Any(shelf => shelf.Games.Any(game => game.IsHardware))) return;
                _shelves = shelves.Select(shelf => (shelf.Title, shelf.Games.Where(game => !game.IsHardware).ToList())).ToList();
                PickStoreFront();
                ShowStore();
            }
        }

        private void RefreshStorePrices()
        {
            UpdateStoreFront();
            StoreShelves.UpdateBadges(StoreBadge);
        }

        private StoreGame? StoreGameForTile(StoreItem tile) =>
            StoreShelves.HeaderFocused ? _storePicks?.Games.FirstOrDefault(game => game.Key == tile.Id)
                : _storeGames.GetValueOrDefault(tile.Id);

        private void OnShelfActivated(StoreItem tile)
        {
            if (tile.Id.StartsWith("viewall:"))
            {
                int i = int.Parse(tile.Id["viewall:".Length..]);
                (string title, List<StoreGame> games) = i < 0 && _search is (string q, List<StoreGame> r) ? (L10n.Format("ResultsFor0", q), r) : _shelves[Math.Max(0, i)];
                OpenViewAll(title, games);
                return;
            }
            if (StoreGameForTile(tile) is StoreGame game) OpenStoreProduct(game);
        }

        private void OpenViewAll(string title, List<StoreGame> games)
        {
            var items = games.Select(g => new CoverItem
            {
                Title = g.Title, Tag = g, Badge = StoreBadge(Tile(g)) ?? "",
                Artwork = () => ArtworkService.StoreArtAsync(g.CoverUrl ?? g.WideUrl, g.Title, ArtKind.Cover, $"store_u_{g.Key}_cover"),
            });
            OpenCatalogGrid<StoreGame>(L10n.Get("Store"), title, items, OpenStoreProduct);
        }

        private void StoreInput(PadButton b)
        {
            switch (b)
            {
                case PadButton.Y: BeginSearch(); break;
                case PadButton.B when _search != null: StoreSearchBox.Text = ""; break;
                case PadButton.B: ShowTab(Tab.Home); break;
                default:
                    // Up from the top shelf reaches the search box, like the Library and Game Pass.
                    if (!StoreShelves.Handle(b))
                    {
                        if (b == PadButton.Up) SelectSearch();
                        else LeaveContent(b, hasRail: false);
                    }
                    break;
            }
        }

        // ── Search: a box at the top of the Store; results appear as you type ──

        private CancellationTokenSource? _searchCts;
        private bool SearchFocused => StoreSearchBox.FocusState != FocusState.Unfocused;

        /// <summary>Start typing in the Store's search box, with the touch keyboard.</summary>
        private void OpenStoreSearch()
        {
            StoreSearchBox.Focus(FocusState.Keyboard);
            StoreSearchBox.SelectAll();
            OnScreenKeyboard.Show();
        }

        private void StoreSearchBox_FocusChanged(object sender, RoutedEventArgs e) => RefreshFocusVisuals();

        private void StoreSearchBox_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Enter) { e.Handled = true; _ = RunSearchAsync(StoreSearchBox.Text, 0); LeaveSearch(false); }
            else if (e.Key is VirtualKey.Escape or VirtualKey.Down) { e.Handled = true; LeaveSearch(false); }
            else if (e.Key == VirtualKey.Up) { e.Handled = true; LeaveSearch(true); }
        }

        private void StoreSearchBox_TextChanged(object sender, TextChangedEventArgs e) => _ = RunSearchAsync(StoreSearchBox.Text, 450);

        /// <summary>Search every store (debounced while typing). An empty box goes back to the shelves.</summary>
        private async Task RunSearchAsync(string text, int delayMs)
        {
            _searchCts?.Cancel();
            var cts = _searchCts = new CancellationTokenSource();
            var q = text.Trim();
            try
            {
                if (q.Length == 0)
                {
                    _storeSearchStatus = null;
                    UpdateStoreInfo();
                    if (_search != null) { _search = null; ShowStore(); }
                    return;
                }
                if (delayMs > 0) await Task.Delay(delayMs, cts.Token);
                if (q.Length < 2 || _search?.Query == q) return;
                _storeSearchStatus = L10n.Format("SearchingFor0", q);
                UpdateStoreInfo();
                var results = await UnifiedStore.SearchAsync(q);
                if (cts.IsCancellationRequested) return;
                foreach (var g in results) _storeGames[g.Key] = g;
                _search = (q, results);
                ShowStore();
                _storeSearchStatus = results.Count == 0 ? L10n.Format("NothingFoundFor0", q) : L10n.Format("0ResultsFor1", results.Count, q);
                UpdateStoreInfo();
            }
            catch (TaskCanceledException) { }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Store] search failed: {ex.Message}");
                if (cts.IsCancellationRequested) return;
                _storeSearchStatus = L10n.Get("SearchFailedCheckYourConnection");
                UpdateStoreInfo();
            }
        }

    }
}
