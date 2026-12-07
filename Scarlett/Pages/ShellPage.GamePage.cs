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
using System.Linq;
using System.Threading.Tasks;
using Windows.Media.Core;

namespace Scarlett.Pages
{
    // The game page: one page for every game, opened from Home, Library, Game Pass or the Store.
    // Same layout in every case (art, title, what you own, one main button, store picker, about, media);
    // only the main button follows the selected copy: Play / Install / Install with Game Pass / Buy.
    // A download shows inline; pressing Play turns the page itself into the loading screen.
    public sealed partial class ShellPage
    {
        private enum CopyState { Installed, Owned, GamePass, NotOwned }

        /// <summary>One way to have the game: installed, owned (not installed), Game Pass, or for sale on a store.</summary>
        private sealed record GameCopy(GameSource Source, CopyState State, Game? Game, StoreItem? Item, StoreOffer? Offer);

        private bool _pageOpen;
        private LibraryEntry? _pageEntry;
        private StoreGame? _product;              // store data: offers, description, media
        private string _pageKey = "";
        private List<GameCopy> _copies = new();
        private int _copyIndex;
        private Game? _launchGame;                 // the installed copy that Play would start

        private int _pageZone;                     // 0 actions, 1 media, 2 about
        private int _pageCol;
        private readonly List<(bool Video, string Thumb, string Url, Border Frame)> _media = new();
        private int _mediaIndex;

        private GameCopy? CurrentCopy => _copyIndex < _copies.Count ? _copies[_copyIndex] : null;
        private StoreItem? CurrentVersionItem => _pageOpen ? CurrentCopy?.Item : null;
        private DownloadJob? CurrentJob => CurrentCopy?.Item is StoreItem i && DownloadManager.Find(i) is { Active: true } j ? j : null;

        // ── Opening ─────────────────────────────────────────────────────

        private void OpenLaunch(Game g) => OpenLaunchEntry(EntryFor(g), g);

        private void OpenLaunchEntry(LibraryEntry e, Game? preferred = null) => OpenGamePage(e, null, preferred);

        private void OpenStoreProduct(StoreGame g)
        {
            var entry = EntryForTitle(g.Title);
            OpenGamePage(entry, g, null);
        }

        private void OpenGamePage(LibraryEntry? entry, StoreGame? store, Game? preferred)
        {
            _copies = new List<GameCopy>();
            _launchGame = null;
            _pageOpen = true;
            RefreshPresentation();
            _pageEntry = entry;
            var title = entry?.Name ?? store?.Title ?? "";
            var match = entry?.MatchName is { Length: > 0 } m ? m : store?.Title ?? title; // store data and art follow the store's title
            _pageKey = UnifiedStore.Key(match);
            _product = store ?? (_storeGames.TryGetValue(_pageKey, out var known) ? known : NewStoreGame(entry));
            _pageZone = 0;
            _pageCol = 0;
            BuildCopies(preferred);

            GpTitle.Text = title;
            GpTitle.Visibility = Visibility.Visible;
            GpLogo.Visibility = Visibility.Collapsed;
            GpLogo.Source = null;
            GpArt.Source = null;
            GpDesc.Text = _product?.Description ?? L10n.Get("LoadingDetails");
            GpDescScroll.ChangeView(null, 0, null, true);
            GpBackText.Text = L10n.Get(_catalogBehindGame != null ? "Back" : _tab switch
            {
                Tab.Home => "Home", Tab.GamePass => "GamePass", Tab.Store => "Store", Tab.Friends => "Friends", _ => "Library",
            });
            GpActions.Visibility = Visibility.Visible;
            GpDetails.Visibility = Visibility.Visible;
            GpLaunch.Visibility = Visibility.Collapsed;
            BuildMedia();
            RefreshGamePage();

            GamePageOverlay.IsHitTestVisible = true;
            GamePageOverlay.Opacity = 1;
            UiSound.Play(ElementSoundKind.Show);

            LoadPageArt(entry?.Primary, store, match);
            if (_product != null && !_product.Enriched)
            {
                var p = _product;
                _ = UnifiedStore.EnrichAsync(p).ContinueWith(_ => DispatcherQueue.TryEnqueue(() =>
                {
                    if (!_pageOpen || _product != p) return;
                    GpDesc.Text = p.Description ?? L10n.Get("NoDescriptionAvailable");
                    BuildMedia();
                    BuildCopies(_launchGame);
                    RefreshGamePage();
                    RefreshStorePrices();
                }), TaskScheduler.Default);
            }
        }

        /// <summary>Store data for a library game (description, media) when the Store hasn't loaded it yet.</summary>
        private static StoreGame? NewStoreGame(LibraryEntry? e)
        {
            if (e == null) return null;
            var steam = e.Games.FirstOrDefault(g => g.Source == GameSource.Steam)?.SourceId
                        ?? e.Owned.FirstOrDefault(o => o.Source == GameSource.Steam)?.Id;
            var title = e.MatchName is { Length: > 0 } m ? m : e.Name;
            return new StoreGame { Key = UnifiedStore.Key(title), Title = title, SteamAppId = steam };
        }

        private void LoadPageArt(Game? game, StoreGame? store, string title)
        {
            _ = Task.Run(async () =>
            {
                string? hero = null, logo = null;
                if (game != null)
                {
                    hero = await ArtworkService.GetAsync(game, ArtKind.Hero) ?? await ArtworkService.GetAsync(game, ArtKind.Landscape);
                    logo = await ArtworkService.GetAsync(game, ArtKind.Logo);
                }
                var url = store?.HeroUrl ?? store?.WideUrl ?? store?.CoverUrl ?? _pageEntry?.Owned.FirstOrDefault()?.HeroUrl;
                hero ??= await ArtworkService.StoreArtAsync(url, title, ArtKind.Hero, $"store_u_{UnifiedStore.Key(title)}_hero");
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (!_pageOpen || _pageKey != UnifiedStore.Key(title)) return;
                    if (hero != null) GpArt.Source = new BitmapImage { UriSource = new Uri(hero), DecodePixelWidth = 1920 };
                    if (logo != null)
                    {
                        GpLogo.Source = new BitmapImage { UriSource = new Uri(logo), DecodePixelHeight = 260 };
                        GpLogo.Visibility = Visibility.Visible;
                        GpTitle.Visibility = Visibility.Collapsed;
                    }
                });
            });
        }

        /// <summary>
        /// The ways you can have this game. If you own it anywhere, only owned copies are offered (play / install
        /// from each store). If you don't, every store that sells it, cheapest first, plus Game Pass.
        /// </summary>
        private void BuildCopies(Game? preferred)
        {
            var previousCopy = _pageOpen ? CurrentCopy : null;
            var copies = new List<GameCopy>();
            var e = _pageEntry != null ? Entries.FirstOrDefault(x => x.Key == _pageEntry.Key) ?? _pageEntry : null;
            _pageEntry = e;
            if (e != null)
            {
                foreach (var g in e.Games.OrderByDescending(g => g.LastPlayed)) copies.Add(new GameCopy(g.Source, CopyState.Installed, g, null, null));
                foreach (var o in e.Owned) copies.Add(new GameCopy(o.Source, CopyState.Owned, null, o, null));
            }
            if (_product != null)
            {
                bool ownsAny = copies.Count > 0;
                foreach (var o in _product.Offers)
                {
                    if (copies.Any(c => c.Source == o.Source)) continue;
                    if (o.GamePass && o.Item != null)
                    {
                        if (!ownsAny || copies.All(c => c.State != CopyState.Installed)) copies.Add(new GameCopy(o.Source, CopyState.GamePass, null, o.Item, o));
                        if (!ownsAny && o.Price != null && o.CheckoutUri != null) copies.Add(new GameCopy(o.Source, CopyState.NotOwned, null, null, o));
                    }
                    else if (!ownsAny) copies.Add(new GameCopy(o.Source, CopyState.NotOwned, null, null, o));
                }
            }
            // Installed, then owned, then Game Pass, then for sale (cheapest first).
            _copies = copies.OrderBy(c => c.State).ThenBy(c => c.Offer?.Price ?? decimal.MaxValue).ToList();

            int keep = -1;
            if (preferred != null) keep = _copies.FindIndex(c => c.Game == preferred);
            if (keep < 0 && _launchGame != null) keep = _copies.FindIndex(c => c.Game == _launchGame);
            if (keep < 0 && previousCopy != null)
                keep = _copies.FindIndex(c => c.Source == previousCopy.Source && c.State == previousCopy.State);
            _copyIndex = Math.Max(0, keep);
            _launchGame = CurrentCopy?.Game;
        }

        // ── Rendering the current state ─────────────────────────────────

        private static readonly SolidColorBrush XboxGreen = new(ColorHelper.FromArgb(255, 0x10, 0x7C, 0x10));
        private static readonly SolidColorBrush PlayWhite = new(ColorHelper.FromArgb(255, 0xF2, 0xF2, 0xF2));
        private static readonly SolidColorBrush Ink = new(ColorHelper.FromArgb(255, 0x0D, 0x0F, 0x0E));

        /// <summary>Main button, store picker, chips, status, download panel and hints for the selected copy.</summary>
        private void RefreshGamePage()
        {
            if (!_pageOpen) return;
            if (!_launching && _pageEntry != null && Entries.FirstOrDefault(x => x.Key == _pageEntry.Key) is LibraryEntry fresh && fresh != _pageEntry)
            {
                _pageEntry = fresh;
                BuildCopies(_launchGame); // an install finished, or the library changed
            }
            var c = CurrentCopy;
            _launchGame = c?.Game;
            var job = CurrentJob;
            bool downloading = job != null && !_launching;

            // Chips: what you have, and where
            GpChips.Children.Clear();
            foreach (var copy in _copies.Where(x => x.State != CopyState.NotOwned))
                GpChips.Children.Add(Chip((copy.Game is { Source: GameSource.Emulated } emulated ? EmuPlatforms.Get(emulated.Platform).Name : StoreName(copy.Source)) + " · " + copy.State switch
                {
                    CopyState.Installed => L10n.Get("Installed"),
                    CopyState.Owned => L10n.Get("InYourLibrary"),
                    _ => L10n.Get("GamePass"),
                }, StoreColor(copy.Source)));
            var cheapest = _copies.Where(x => x.State == CopyState.NotOwned && x.Offer?.Price != null).OrderBy(x => x.Offer!.Price).FirstOrDefault();
            if (cheapest?.Offer is StoreOffer co && co.RegularText != null && co.RegularText != co.PriceText)
                GpChips.Children.Insert(0, Chip(L10n.Format("OnSaleOn0", StoreName(co.Source)), ColorHelper.FromArgb(255, 0xFA, 0xCC, 0x15)));
            if (c?.Game is Game ag && !ag.IsApp && !SettingsStore.Data.HidePlayStats && PlayStats.AchievementSummary(ag) is { } earned)
                GpChips.Children.Add(Chip(L10n.Get("Achievements") + " · " + L10n.Format("AchievementsCount", earned.Unlocked, earned.Total), ColorHelper.FromArgb(255, 0xFA, 0xCC, 0x15)));
            if (c?.Game is Game pg && PowerService.Supported && !pg.IsApp)
                GpChips.Children.Add(Chip(PowerService.ScarlettControl
                        ? L10n.Get("Performance") + " · " + PowerService.Describe(PowerService.EffectiveWatts(pg, PowerService.Source)) + " " + PowerService.SourceName(PowerService.Source)
                        : L10n.Get("Performance") + " · " + PowerService.OemSoftware,
                    ColorHelper.FromArgb(255, 0xFA, 0xCC, 0x15)));

            // Status line
            GpStatus.Text = downloading ? L10n.Format("InstallingFrom0YouCanLeaveThisPage", StoreName(c!.Source))
                : c?.State switch
                {
                    CopyState.Installed when QuickResume.IsSuspended(c.Game!.Key) => L10n.Get("SuspendedWithQuickResumePicksUpWhereYouLeft"),
                    CopyState.Installed => (c.Game!.LastPlayed > 0 ? L10n.Get("LastPlayed2") + Ago(c.Game.LastPlayed) : L10n.Get("InstalledNotPlayedYet"))
                                           + (!SettingsStore.Data.HidePlayStats && PlayStats.Describe(c.Game) is string played ? L10n.Format("0Played", played) : ""),
                    CopyState.Owned => L10n.Get("InYourLibraryNotInstalled"),
                    CopyState.GamePass => L10n.Get("IncludedWithYourGamePassMembership"),
                    CopyState.NotOwned => cheapest?.Offer is StoreOffer lo && lo.PriceText != null
                        ? L10n.Format("LowestPrice0On1", lo.PriceText, StoreName(lo.Source)) + (lo.RegularText != null && lo.RegularText != lo.PriceText ? L10n.Format("Was0", lo.RegularText) : "")
                        : L10n.Format("AvailableOn0", string.Join(", ", _copies.Select(x => StoreName(x.Source)).Distinct())),
                    _ => L10n.Get("NotAvailableOnYourStores"),
                };

            // Main button
            GpActions.Visibility = downloading || _launching ? Visibility.Collapsed : Visibility.Visible;
            GpDownload.Visibility = downloading ? Visibility.Visible : Visibility.Collapsed;
            bool play = c?.State == CopyState.Installed;
            GpPrimary.Background = play ? PlayWhite : XboxGreen;
            GpPrimaryText.Foreground = play ? Ink : new SolidColorBrush(Colors.White);
            GpPrimaryGlyphText.Foreground = play ? Ink : new SolidColorBrush(Colors.White);
            GpPrimaryGlyph.BorderBrush = play ? Ink : new SolidColorBrush(Colors.White);
            GpPrimaryText.Text = c?.State switch
            {
                CopyState.Installed when QuickResume.IsSuspended(c.Game!.Key) => "Resume",
                CopyState.Installed => c.Game!.IsApp ? L10n.Get("Open") : L10n.Get("Play"),
                CopyState.Owned => L10n.Get("Install"),
                CopyState.GamePass => L10n.Get("InstallWithGamePass"),
                CopyState.NotOwned => c.Offer?.Price == 0 ? L10n.Get("GetForFree") : L10n.Get("Buy") + (c.Offer?.PriceText is string price ? " · " + price : ""),
                _ => L10n.Get("NotAvailable"),
            };

            // Store picker (which copy)
            GpStore.Visibility = c != null ? Visibility.Visible : Visibility.Collapsed;
            if (c != null)
            {
                GpStoreText.Text = StoreName(c.Source) + (c == cheapest && _copies.Count(x => x.State == CopyState.NotOwned) > 1 ? L10n.Get("Lowest") : "")
                                   + (_copies.Count > 1 ? L10n.Format("0Options", _copies.Count) : "");
                GpStoreIcon.Source = null;
                if (StoreIconUrls.TryGetValue(c.Source, out var url))
                    _ = ArtworkService.GetUrlAsync(url, $"storeicon_{c.Source}").ContinueWith(t => DispatcherQueue.TryEnqueue(() =>
                    {
                        if (t.Result != null && CurrentCopy == c) GpStoreIcon.Source = new BitmapImage { UriSource = new Uri(t.Result), DecodePixelWidth = 32 };
                    }), TaskScheduler.Default);
            }

            // Download panel
            if (downloading)
            {
                // Waiting for a game to close isn't downloading: say so, and keep the bar still and empty.
                GpDlTitle.Text = job!.State == DownloadState.WaitingForGame ? L10n.Get("WaitingToStart")
                    : L10n.Get(job.State == DownloadState.Paused ? "PausedStatus" : job.State == DownloadState.Installing ? "InstallingStatus" : "DownloadingStatus") + $"{job.Progress:P0}";
                GpDlDetail.Text = job.State == DownloadState.Downloading
                    ? (job.BytesPerSecond > 0 ? DownloadJob.Size(job.BytesPerSecond) + "/s" : "") + (job.Remaining is TimeSpan left ? " · " + DownloadJob.Eta(left) : "")
                    : job.Status;
                GpDlBar.Value = job.Progress;
                GpDlBar.IsIndeterminate = job.State is DownloadState.Starting or DownloadState.Installing;
                GpDlPauseText.Text = job.State == DownloadState.Paused ? L10n.Get("Resume") : L10n.Get("Pause");
                GpDlPause.Opacity = job.CanPause || job.State == DownloadState.Paused ? 1 : 0.4;
            }

            // Hints
            var hints = new List<(string, string)>();
            if (_launching) hints.Add(("B", L10n.Get("Cancel")));
            else if (downloading) { hints.Add(("A", GpDlPauseText.Text)); hints.Add(("X", L10n.Get("Cancel"))); hints.Add(("B", L10n.Get("Back"))); }
            else
            {
                hints.Add(("A", GpPrimaryText.Text.Split(" ·")[0]));
                if (_copies.Count > 1) hints.Add(("Y", L10n.Get("ChooseStore")));
                hints.Add(("≡", L10n.Get("Options")));
                hints.Add(("B", L10n.Get("Back")));
            }
            GpHints.Children.Clear();
            foreach (var (g, l) in hints)
            {
                var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
                sp.Children.Add(PadPanel.Glyph(g));
                sp.Children.Add(new TextBlock { Text = l, FontSize = 12, Foreground = (Brush)Resources["Muted"], VerticalAlignment = VerticalAlignment.Center });
                GpHints.Children.Add(sp);
            }
            ApplyBladeGamePageStyle(play);
            UpdatePageFocus();
        }

        private void ApplyBladeGamePageStyle(bool play)
        {
            bool retro = SettingsStore.Data.BladesLayout;
            var color = BladeBrush(RetroBladeColors[(int)_tab]).Color;
            var secondary = retro ? RetroGloss(Shade(color, .65)) : (Brush)BladeBrush(0x24FFFFFF);
            GpPrimary.CornerRadius = GpStore.CornerRadius = GpMore.CornerRadius = new CornerRadius(retro ? 6 : 10);
            GpDlPause.CornerRadius = GpDlCancel.CornerRadius = new CornerRadius(retro ? 6 : 10);
            GpBack.CornerRadius = new CornerRadius(retro ? 6 : 10);
            GpBack.Background = retro ? RetroGloss(Shade(color, .65)) : BladeBrush(0x59000000);
            GpStore.Background = GpMore.Background = GpDlPause.Background = GpDlCancel.Background = secondary;
            GpDlBar.Height = retro ? 11 : 8;
            GpDlBar.Foreground = BladeBrush(retro ? 0xFFCEE68Eu : 0xFFFFFFFFu);
            GpDlBar.Background = BladeBrush(retro ? 0xFF29451Du : 0x33FFFFFFu);
            if (!retro) return;
            GpPrimary.Background = RetroGloss(play ? BladeBrush(0xFFE0E9CC).Color : Shade(color, .65));
        }

        private static Windows.UI.Color StoreColor(GameSource s) => s switch
        {
            GameSource.Steam => ColorHelper.FromArgb(255, 0x66, 0xC0, 0xF4),
            GameSource.Xbox => ColorHelper.FromArgb(255, 0x3C, 0xB0, 0x43),
            GameSource.Epic => ColorHelper.FromArgb(255, 0xE5, 0xE5, 0xE5),
            GameSource.Gog => ColorHelper.FromArgb(255, 0xB3, 0x88, 0xFF),
            _ => ColorHelper.FromArgb(255, 0x9A, 0xA3, 0x9D),
        };

        private static Border Chip(string text, Windows.UI.Color dot) => new()
        {
            Height = 26, Padding = new Thickness(10, 0, 10, 0), CornerRadius = new CornerRadius(13),
            Background = new SolidColorBrush(ColorHelper.FromArgb(0x8C, 0, 0, 0)),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 8, Height = 8, Fill = new SolidColorBrush(dot), VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(ColorHelper.FromArgb(255, 0xED, 0xED, 0xED)) },
                },
            },
        };

        // ── Media ───────────────────────────────────────────────────────

        private void BuildMedia()
        {
            GpMedia.Children.Clear();
            _media.Clear();
            var p = _product;
            if (p != null)
            {
                foreach (var (_, thumb, url) in p.Videos) AddMedia(true, thumb, url);
                foreach (var shot in p.Screenshots) AddMedia(false, shot.Replace(".1920x1080", ".600x338"), shot);
            }
            GpMediaLabel.Visibility = _media.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            _mediaIndex = Math.Min(_mediaIndex, Math.Max(0, _media.Count - 1));
        }

        private void AddMedia(bool video, string thumb, string url)
        {
            var img = new Image { Stretch = Stretch.UniformToFill };
            var inner = new Grid { Width = 176, Height = 99, CornerRadius = new CornerRadius(7), Background = new SolidColorBrush(ColorHelper.FromArgb(255, 0x2A, 0x2E, 0x31)), Children = { img } };
            if (video) inner.Children.Add(new FontIcon { Glyph = "", FontSize = 24 });
            var frame = new Border { Child = inner, BorderThickness = new Thickness(3), CornerRadius = new CornerRadius(10), BorderBrush = NoRing };
            int index = _media.Count;
            frame.Tapped += (_, _) => { _mediaIndex = index; OpenMedia(); };
            _media.Add((video, thumb, url, frame));
            GpMedia.Children.Add(frame);
            if (thumb.Length > 0)
                _ = ArtworkService.GetUrlAsync(thumb, "media_" + thumb.GetHashCode().ToString("X8")).ContinueWith(t => DispatcherQueue.TryEnqueue(() =>
                {
                    if (t.Result != null) img.Source = new BitmapImage { UriSource = new Uri(t.Result), DecodePixelWidth = 352 };
                }), TaskScheduler.Default);
        }

        // ── Focus and input ─────────────────────────────────────────────

        private List<Border> ActionItems() => CurrentJob != null && !_launching
            ? new List<Border> { GpDlPause, GpDlCancel }
            : new[] { GpPrimary, GpStore, GpMore }.Where(b => b.Visibility == Visibility.Visible).ToList();

        private void UpdatePageFocus()
        {
            var items = ActionItems();
            _pageCol = Math.Clamp(_pageCol, 0, Math.Max(0, items.Count - 1));
            foreach (var b in new[] { GpPrimary, GpStore, GpMore, GpDlPause, GpDlCancel })
                b.BorderBrush = _pageZone == 0 && !_launching && items.IndexOf(b) == _pageCol ? RingBrush : NoRing;
            GpDescFrame.BorderBrush = _pageZone == 2 ? new SolidColorBrush(ColorHelper.FromArgb(0x66, 255, 255, 255)) : NoRing;
            for (int i = 0; i < _media.Count; i++)
                _media[i].Frame.BorderBrush = _pageZone == 1 && i == _mediaIndex ? RingBrush : NoRing;
            if (_pageZone == 1 && _mediaIndex < _media.Count)
                _media[_mediaIndex].Frame.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = true, HorizontalAlignmentRatio = 0.3 });
        }

        private void GamePageInput(PadButton b)
        {
            if (_launching) { LaunchingInput(b); return; }
            switch (_pageZone, b)
            {
                case (_, PadButton.B): CloseLaunch(returnToCatalog: true); return;
                case (_, PadButton.Menu): OpenOptions(); return;
                case (_, PadButton.Y) when _copies.Count > 1: OpenCopyPicker(); return;
                case (_, PadButton.X) when CurrentJob is DownloadJob xj: CancelPageDownload(xj); return;
                case (0, PadButton.Left) when _pageCol > 0: _pageCol--; break;
                case (0, PadButton.Right) when _pageCol < ActionItems().Count - 1: _pageCol++; break;
                case (0, PadButton.A): ActivateAction(ActionItems().ElementAtOrDefault(_pageCol)); return;
                case (0, PadButton.Down): _pageZone = _media.Count > 0 ? 1 : 2; break;
                case (1, PadButton.Left) when _mediaIndex > 0: _mediaIndex--; break;
                case (1, PadButton.Right) when _mediaIndex < _media.Count - 1: _mediaIndex++; break;
                case (1, PadButton.Up): _pageZone = 0; break;
                case (1, PadButton.Down): _pageZone = 2; break;
                case (1, PadButton.A): OpenMedia(); return;
                case (2, PadButton.Up) when GpDescScroll.VerticalOffset > 1:
                    GpDescScroll.ChangeView(null, Math.Max(0, GpDescScroll.VerticalOffset - 110), null); return;
                case (2, PadButton.Up): _pageZone = _media.Count > 0 ? 1 : 0; break;
                case (2, PadButton.Down): GpDescScroll.ChangeView(null, GpDescScroll.VerticalOffset + 110, null); return;
                default: return;
            }
            UiSound.Play(ElementSoundKind.Focus);
            UpdatePageFocus();
        }

        private void ActivateAction(Border? item)
        {
            if (item == GpPrimary) PagePrimary();
            else if (item == GpStore) OpenCopyPicker();
            else if (item == GpMore) OpenOptions();
            else if (item == GpDlPause) TogglePageDownload();
            else if (item == GpDlCancel && CurrentJob is DownloadJob j) CancelPageDownload(j);
        }

        private void GpBack_Tapped(object sender, TappedRoutedEventArgs e) { if (_launching) LaunchingInput(PadButton.B); else CloseLaunch(returnToCatalog: true); }
        private void GpPrimary_Tapped(object sender, TappedRoutedEventArgs e) => PagePrimary();
        private void GpStore_Tapped(object sender, TappedRoutedEventArgs e) => OpenCopyPicker();
        private void GpMore_Tapped(object sender, TappedRoutedEventArgs e) => OpenOptions();
        private void GpDlPause_Tapped(object sender, TappedRoutedEventArgs e) => TogglePageDownload();
        private void GpDlCancel_Tapped(object sender, TappedRoutedEventArgs e) { if (CurrentJob is DownloadJob j) CancelPageDownload(j); }

        /// <summary>A: Play (installed) · Install (owned / Game Pass, downloads right here) · Buy (store checkout).</summary>
        private async void PagePrimary()
        {
            // async void: an error escaping here would end the app. Log it and stay up.
            try { await PagePrimaryAsync(); }
            catch (Exception ex) { DebugLogger.Log($"[CRASH] game page action: {ex}"); }
        }

        private async Task PagePrimaryAsync()
        {
            var c = CurrentCopy;
            if (c == null) return;
            switch (c.State)
            {
                case CopyState.Installed when c.Game != null && QuickResume.IsSuspended(c.Game.Key):
                    await ResumeSuspendedAsync(c.Game);
                    break;
                case CopyState.Installed:
                    ConfirmLaunch();
                    break;
                case CopyState.Owned or CopyState.GamePass when c.Item != null:
                    await GetStoreItemAsync(c.Item);
                    RefreshGamePage();
                    break;
                case CopyState.NotOwned when c.Offer?.CheckoutUri != null:
                    if (DeviceProfile.IsLivingRoom) { OpenPhoneCheckout(c.Offer.CheckoutUri); break; }
                    // Buying is the one hand-off to a store: its checkout. Come back and the game shows as owned.
                    ShowToast(L10n.Format("OpeningCheckoutOn0", StoreName(c.Source)), spinner: true);
                    await OpenUriAsync(c.Offer.CheckoutUri);
                    break;
            }
        }

        private void TogglePageDownload()
        {
            if (CurrentJob is not DownloadJob j) return;
            if (j.State == DownloadState.Paused) DownloadManager.Resume(j);
            else if (j.CanPause) DownloadManager.Pause(j);
            else ShowToast(L10n.Get("SteamDownloadsCanTBePausedFromScarlettYet"));
            RefreshGamePage();
        }

        private void CancelPageDownload(DownloadJob j) =>
            Confirm(PanelSide.Right, L10n.Format("CancelDownloading0", j.Title), L10n.Get("CancelDownload"), () => { DownloadManager.Cancel(j); RefreshGamePage(); });

        /// <summary>The store picker: every copy (play / install from a store, or buy), cheapest first for buying.</summary>
        private void OpenCopyPicker()
        {
            if (_copies.Count == 0) return;
            bool buying = _copies.All(c => c.State == CopyState.NotOwned || c.State == CopyState.GamePass);
            var cheapest = _copies.Where(x => x.State == CopyState.NotOwned && x.Offer?.Price != null).OrderBy(x => x.Offer!.Price).FirstOrDefault();
            var rows = _copies.Select((c, i) => new PadRow
            {
                Label = StoreName(c.Source),
                Detail = c.State switch
                {
                    CopyState.Installed => L10n.Get("Installed"),
                    CopyState.Owned => L10n.Get("InYourLibraryNotInstalled"),
                    CopyState.GamePass => L10n.Get("IncludedWithGamePass"),
                    _ => c == cheapest ? L10n.Get("LowestPrice") : null,
                },
                Value = () => (i == _copyIndex ? "✓  " : "") + (c.State == CopyState.NotOwned ? c.Offer?.PriceText ?? "" : ""),
                Glyph = "",
                Invoke = () => { _copyIndex = i; Pop(); RefreshGamePage(); },
            }).ToList();
            var p = new PadPanel(PanelSide.Right, L10n.Get(buying ? "BuyFrom" : "PlayOrInstallFrom"), GpTitle.Text, 440);
            p.List.SetRows(rows, _copyIndex);
            Push(p);
        }

        // ── Closing ─────────────────────────────────────────────────────

        private void CloseLaunch(bool returnToCatalog = false)
        {
            if (!_pageOpen) return;
            _pageOpen = false;
            RefreshPresentation();
            _launchGame = null;
            _pageEntry = null;
            _product = null;
            GamePageOverlay.Opacity = 0;
            GamePageOverlay.IsHitTestVisible = false;
            FinishCatalogGame(returnToCatalog);
            UiSound.Play(ElementSoundKind.Hide);
        }

        /// <summary>Downloads / library changed while the page is open.</summary>
        private void UpdateProductButtons() => RefreshGamePage();

        // ── Launching: the page becomes the loading screen ──────────────

        private bool _launching;
        private LaunchPrompt? _relayed;
        private int _promptIndex;
        private readonly List<Border> _promptButtons = new();
        private IntPtr _surfaced;
        private DateTime _surfacedAt;
        private LaunchPrompt? _pendingWindow;   // a launcher window the player can choose to show (Y)
        private IntPtr _loadingWindow;
        private GameSurfaceWindow? _loadingSurface;
        private int _loadingPageIndex = -1;
        internal bool GameStarting => _loadingWindow != IntPtr.Zero;

        /// <summary>
        /// Start the game and keep this page (now the loading screen) on top of everything (store clients,
        /// intermediate launchers) with real stages until the game's own window is ready, then hand over.
        /// Windows dialogs are relayed here; custom launcher windows that wait for input are shown on top.
        /// </summary>
        private async void ConfirmLaunch()
        {
            var g = _launchGame;
            if (g == null || _launching) return;
            if (QuickResume.IsSuspended(g.Key)) { await ResumeSuspendedAsync(g); return; }
            if (RunState(g) == GameRunState.Running) { CloseLaunch(); ReturnToRunning(g); return; }
            SuspendRunningOtherThan(g); // another game in the background is suspended first
            _launching = true;
            _relayed = null;
            _surfaced = IntPtr.Zero;
            _pendingWindow = null;
            GpActions.Visibility = Visibility.Collapsed;
            GpDownload.Visibility = Visibility.Collapsed;
            GpDetails.Visibility = Visibility.Collapsed;
            GpLaunch.Visibility = Visibility.Visible;
            GpPromptCard.Visibility = Visibility.Collapsed;
            GpHint.Visibility = Visibility.Collapsed;
            GpStatus.Text = "";
            GpStageText.Text = L10n.Get("Starting");
            GpStageBar.Value = 0.05;
            RefreshGamePage();
            var hwnd = App.MainHwnd;
            KeepLoadingWindowOnTop(hwnd);
            if (g.IsApp) LaunchMonitor.LockForeground(false); // the app must be free to come to the front
            int launchId = ++_launchId;
            bool handedOver = false;
            string? failure = null;
            string lastStep = "";
            var coveredBy = new HashSet<IntPtr>();
            LaunchMonitor? monitor = null;
            // Apps have no launchers or anti-cheat to hide, so their loading screen never holds the front: it steps aside
            // for whatever the player (or the app) brings up, and gives up soon if nothing shows.
            bool app = g.IsApp;
            var limit = app ? TimeSpan.FromSeconds(30) : TimeSpan.FromMinutes(10);
            IntPtr otherFront = IntPtr.Zero;
            try
            {
                UiSound.Play(ElementSoundKind.Invoke);
                var launchedAt = DateTime.UtcNow;
                int? started = await LibraryService.LaunchAsync(g);
                monitor = new LaunchMonitor(g, started, launchedAt);
                // Compare by key: the library refreshes while a game starts (last played changes), which
                // replaces the Game objects; that must not end the loading screen.
                bool Still() => launchId == _launchId && _launching && _pageOpen && _launchGame?.Key == g.Key;
                while (Still() && monitor.Elapsed < limit)
                {
                    await Task.Delay(350);
                    var stage = await Task.Run(monitor.Poll);
                    if (!Still()) break;
                    if (stage.Failure != null)
                    {
                        failure = stage.Failure;
                        DebugLogger.Log($"[Launch] {g.Name} failed: {failure}");
                        break;
                    }
                    GpStageText.Text = stage.Text;
                    GpStageBar.Value = Math.Max(GpStageBar.Value, stage.Progress);
                    var step = new string(stage.Text.Where(c => !char.IsDigit(c)).ToArray());
                    if (step != lastStep) { lastStep = step; DebugLogger.Log($"[Launch] {g.Name}: {stage.Text}"); }

                    if (stage.GameWindow != IntPtr.Zero)
                    {
                        handedOver = true;
                        ReleaseSurfaced();
                        LaunchMonitor.LockForeground(false);
                        LaunchMonitor.BringToFront(stage.GameWindow);
                        ReleaseLoadingWindow();
                        DebugLogger.Log($"[Launch] {g.Name} is up; handing over");
                        NoteProgram(g, monitor.GameProgram);
                        ReturnHomeWhenClosed(monitor, g, launchId);
                        await Task.Delay(300);
                        break;
                    }

                    if (app)
                    {
                        // Another window in front for two polls in a row (the app, under a process we couldn't match, or one
                        // the player picked in the app switcher): hand over to it. It can't be watched, so no return to Home.
                        var front = LaunchMonitor.Foreground;
                        bool other = front != hwnd && front != (_loadingSurface?.Handle ?? IntPtr.Zero) && LaunchMonitor.IsOtherAppWindow(front);
                        if (other && front == otherFront)
                        {
                            handedOver = true;
                            ReleaseLoadingWindow();
                            DebugLogger.Log($"[Launch] {g.Name}: another window came to the front; handing over");
                            break;
                        }
                        otherFront = other ? front : IntPtr.Zero;
                        continue;
                    }

                    // Back in Scarlett while a window is shown (app switcher, Xbox button, or the window closed): put the
                    // loading screen back, with its controller input, instead of leaving a half-shown state.
                    if (_surfaced != IntPtr.Zero && DateTime.UtcNow - _surfacedAt > TimeSpan.FromSeconds(1))
                    {
                        var front = LaunchMonitor.Foreground;
                        if (front == hwnd || (_loadingSurface != null && front == _loadingSurface.Handle))
                        {
                            DebugLogger.Log($"[Launch] {g.Name}: back in Scarlett; showing the loading screen again");
                            ReleaseSurfaced();
                            ReturnToLoadingSurface(restoreFocus: false);
                        }
                    }

                    HandlePrompt(stage.Prompt);

                    if (_surfaced == IntPtr.Zero)
                    {
                        LaunchMonitor.PushBehind(monitor.OtherWindows);
                        if (_loadingPageIndex >= 0)
                        {
                            if (_loadingSurface?.IsOnScreen == true)
                            {
                                LaunchMonitor.KeepLoadingAboveCover(_loadingSurface.Handle);
                                continue;
                            }
                            RestoreLoadingPage();
                            SetMainLoadingTopmost(hwnd);
                        }
                        LaunchMonitor.KeepLoadingAboveCover(hwnd);
                        var foreground = LaunchMonitor.Foreground;
                        if (LaunchMonitor.IsCloaked(hwnd) && monitor.OtherWindows.Contains(foreground) && coveredBy.Add(foreground))
                        {
                            // Xbox mode hides inactive apps even when they are topmost. Recover once
                            // for each launcher that actually covered us, then keep focus during startup.
                            DebugLogger.Log($"[Launch] {g.Name}: restoring the loading screen after a launcher covered it");
                            LaunchMonitor.BringToFront(hwnd);
                            if (LaunchMonitor.Foreground != hwnd) App.ForceForeground();
                            LaunchMonitor.LockForeground(true);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Launch] {g.Key} failed: {ex.Message}");
                failure = L10n.Format("CouldNotStartGame", g.Name, ex.Message);
            }
            finally
            {
                if (launchId == _launchId)
                {
                    ReleaseSurfaced();
                    ReleaseLoadingWindow();
                    bool wasLaunching = _launching;
                    _launching = false;
                    _relayed = null;
                    if (handedOver && _launchGame?.Key == g.Key) CloseLaunch();
                    else if (_pageOpen)
                    {
                        // Gave up or cancelled: return to the game page.
                        GpLaunch.Visibility = Visibility.Collapsed;
                        GpDetails.Visibility = Visibility.Visible;
                        RefreshGamePage();
                        if (failure != null) ShowToast(failure, ms: 7000);
                        else if (wasLaunching)
                        {
                            DebugLogger.Log($"[Launch] {g.Name}: no game window after {monitor?.Elapsed.TotalSeconds:0} s; back to the game page");
                            ShowToast(L10n.Format("Message0DidnOpenWindowCheckApp", g.Name), ms: 6000);
                        }
                    }
                }
            }
        }

        private void KeepLoadingWindowOnTop(IntPtr hwnd)
        {
            if (_loadingWindow == hwnd) return;
            _loadingWindow = hwnd;
            try
            {
                _loadingSurface ??= new GameSurfaceWindow();
                _loadingPageIndex = Root.Children.IndexOf(GamePageOverlay);
                Root.Children.RemoveAt(_loadingPageIndex);
                _loadingSurface.Content = GamePageOverlay;
                _loadingSurface.ShowOver(hwnd);
                ClipRecorder.LoadingOver = true;
                RefreshPresentation();
                return;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Launch] loading surface unavailable: {ex.Message}");
                RestoreLoadingPage();
            }
            SetMainLoadingTopmost(hwnd);
        }

        private static void SetMainLoadingTopmost(IntPtr hwnd)
        {
            App.KeepOnTop = true;
            LaunchMonitor.SetTopmost(hwnd, true);
            LaunchMonitor.LockForeground(true);
        }

        private void RestoreLoadingPage()
        {
            if (_loadingPageIndex < 0) return;
            ClipRecorder.LoadingOver = false;
            _loadingSurface?.Hide();
            if (_loadingSurface != null) _loadingSurface.Content = null;
            if (!Root.Children.Contains(GamePageOverlay)) Root.Children.Insert(_loadingPageIndex, GamePageOverlay);
            _loadingPageIndex = -1;
            RefreshPresentation();
        }

        private void ReleaseLoadingWindow()
        {
            if (_loadingWindow == IntPtr.Zero) return;
            RestoreLoadingPage();
            if (App.KeepOnTop)
            {
                LaunchMonitor.LockForeground(false);
                LaunchMonitor.SetTopmost(_loadingWindow, false);
                App.KeepOnTop = false;
            }
            _loadingWindow = IntPtr.Zero;
        }

        internal void CloseLoadingSurface()
        {
            ReleaseLoadingWindow();
            _loadingSurface?.Dispose();
            _loadingSurface = null;
        }

        private int _launchId;

        /// <summary>When the game closes, come back to the Home screen (not the page you launched from).</summary>
        private async void ReturnHomeWhenClosed(LaunchMonitor monitor, Game g, int launchId)
        {
            await Task.Delay(TimeSpan.FromSeconds(10));
            int notRunning = 0;
            while (launchId == _launchId)
            {
                await Task.Delay(TimeSpan.FromSeconds(2));
                bool running;
                try { running = await Task.Run(monitor.GameRunning); }
                catch { running = true; }
                // The window handed over may have been a launcher's; the game it starts is noted once it's in front.
                if (running && launchId == _launchId) NoteProgram(g, monitor.ForegroundProgram());
                notRunning = running ? 0 : notRunning + 1;
                if (notRunning < 2) continue; // gone for ~4 s (not just restarting into another process)
                if (launchId != _launchId) return;
                DebugLogger.Log($"[Launch] {g.Name} closed; returning to Home");
                GoTo("home");
                App.ForceForeground();
                return;
            }
        }

        /// <summary>
        /// A game added by hand is often not the program that was added: that one is a launcher, a batch file or a shortcut,
        /// and the game is what it starts. Keep the program the game really runs as, so the in-game menu, time played and
        /// closing the game recognise it from now on.
        /// </summary>
        private static void NoteProgram(Game g, string? program)
        {
            if (g.Source != GameSource.Manual || g.IsApp || program == null || !GameIdentity.CanRunAs(program)) return;
            if (GameIdentity.Programs(g).Contains(program, StringComparer.OrdinalIgnoreCase)) return;
            LibraryService.RememberProgram(g, program);
        }

        private void LaunchingInput(PadButton b)
        {
            // A launcher window shown above the loading screen gets the controller; only Y (back to the loading screen) is ours.
            if (_surfaced != IntPtr.Zero && b != PadButton.Y) return;
            switch (b)
            {
                case PadButton.Left when _relayed != null && _promptIndex > 0: _promptIndex--; UpdatePromptFocus(); break;
                case PadButton.Right when _relayed != null && _promptIndex < _relayed.Buttons.Count - 1: _promptIndex++; UpdatePromptFocus(); break;
                case PadButton.A when _relayed is { Native: false }: ShowPendingWindow(); break;
                case PadButton.A when _relayed != null: AnswerPrompt(_relayed.Buttons[_promptIndex]); break;
                case PadButton.Y when _surfaced != IntPtr.Zero:
                    ReleaseSurfaced();
                    ReturnToLoadingSurface(restoreFocus: true);
                    break;
                case PadButton.Y when _pendingWindow != null:
                    ShowPendingWindow();
                    break;
                case PadButton.B:
                    // Stop covering the screen and go back to the game page (the game may still start).
                    _launching = false;
                    ReleaseSurfaced();
                    ReleaseLoadingWindow();
                    GpLaunch.Visibility = Visibility.Collapsed;
                    GpDetails.Visibility = Visibility.Visible;
                    RefreshGamePage();
                    break;
            }
        }

        /// <summary>Put the window that may need the player above the loading screen (Y returns).</summary>
        private void ShowPendingWindow()
        {
            if (_pendingWindow is not LaunchPrompt w || !LaunchMonitor.IsAlive(w.Hwnd)) return;
            _surfaced = w.Hwnd;
            _surfacedAt = DateTime.UtcNow;
            if (_relayed is { Native: false }) { _relayed = null; GpPromptCard.Visibility = Visibility.Collapsed; }
            if (_loadingPageIndex >= 0) _loadingSurface?.Hide();
            LaunchMonitor.LockForeground(false);
            LaunchMonitor.Surface(w.Hwnd);
            GpHint.Text = L10n.Format("Message0UseTouchControllerYReturns", w.Owner);
            GpHint.Visibility = Visibility.Visible;
            DebugLogger.Log($"[Launch] player asked to see {w.Owner} window \"{w.Title}\"");
        }

        private void ReturnToLoadingSurface(bool restoreFocus)
        {
            if (_loadingPageIndex >= 0)
            {
                _loadingSurface?.ShowOver(_loadingWindow);
                return;
            }
            if (restoreFocus)
            {
                LaunchMonitor.BringToFront(App.MainHwnd);
                if (LaunchMonitor.Foreground != App.MainHwnd) App.ForceForeground();
            }
            LaunchMonitor.LockForeground(true);
        }

        /// <summary>Show / update / clear whatever needs the player right now.</summary>
        private void HandlePrompt(LaunchPrompt? p)
        {
            if (_surfaced != IntPtr.Zero && (p == null || p.Hwnd != _surfaced) && !LaunchMonitor.IsAlive(_surfaced))
            {
                ReleaseSurfaced();
                ReturnToLoadingSurface(restoreFocus: LaunchMonitor.IsCloaked(App.MainHwnd));
            }

            if (p == null || p.Native) _pendingWindow = null;
            if (p == null)
            {
                if (_relayed != null) { _relayed = null; GpPromptCard.Visibility = Visibility.Collapsed; }
                if (_surfaced == IntPtr.Zero) GpHint.Visibility = Visibility.Collapsed;
                return;
            }

            if (p.Native)
            {
                if (_relayed?.Hwnd != p.Hwnd || _relayed.Buttons.Count != p.Buttons.Count) ShowRelayedPrompt(p);
                return;
            }

            // A launcher's own window has been up a while: it may want input (sign-in, update), or it may
            // just be its normal UI. Never cover the loading screen with it; offer it instead.
            _pendingWindow = p;
            if (p.Alert)
            {
                // Probably an error or a question (from the game itself, or Xbox): say so on the loading screen.
                if (_surfaced == IntPtr.Zero && _relayed?.Hwnd != p.Hwnd) ShowRelayedPrompt(p);
                return;
            }
            if (_relayed is { Native: false }) { _relayed = null; GpPromptCard.Visibility = Visibility.Collapsed; }
            if (_surfaced == IntPtr.Zero)
            {
                GpHint.Text = p.Hint ?? L10n.Format("0IsOpenAndMayNeedYouPressY", p.Owner);
                GpHint.Visibility = Visibility.Visible;
            }
        }

        private void ShowRelayedPrompt(LaunchPrompt p)
        {
            _relayed = p;
            _promptIndex = 0;
            GpPromptOwner.Text = p.Native ? L10n.Format("0RelayedByScarlett", p.Owner) : L10n.Format("0NeedsYou", p.Owner);
            GpPromptTitle.Text = p.Native ? (p.Title.Length > 0 ? p.Title : p.Owner)
                : L10n.Format("0OpenedAWindow", p.Title.Length > 0 && p.Title != p.Owner ? p.Title : p.Owner);
            GpPromptText.Text = p.Native ? p.Text
                : L10n.Get("ItMayBeAnErrorSignInOrAQuestion");
            GpPromptText.Visibility = p.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            GpPromptButtons.Children.Clear();
            _promptButtons.Clear();
            var labels = p.Native ? p.Buttons : new List<PromptButton> { new(L10n.Get("ShowIt"), IntPtr.Zero) };
            foreach (var button in labels)
            {
                var b = new Border
                {
                    Height = 44, Padding = new Thickness(20, 0, 20, 0), CornerRadius = new CornerRadius(8),
                    Background = new SolidColorBrush(ColorHelper.FromArgb(0x24, 255, 255, 255)),
                    BorderThickness = new Thickness(2), BorderBrush = NoRing,
                    Child = new TextBlock { Text = button.Label, FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center },
                };
                b.Tapped += (_, _) => { if (p.Native) AnswerPrompt(button); else ShowPendingWindow(); };
                _promptButtons.Add(b);
                GpPromptButtons.Children.Add(b);
            }
            UpdatePromptFocus();
            GpPromptCard.Visibility = Visibility.Visible;
            UiSound.Play(ElementSoundKind.Show);
            DebugLogger.Log(p.Native
                ? $"[Launch] relaying dialog from {p.Owner}: \"{p.Title}\" ({p.Buttons.Count} buttons)"
                : $"[Launch] {p.Owner} window may need the player: \"{p.Title}\"");
        }

        private void UpdatePromptFocus()
        {
            for (int i = 0; i < _promptButtons.Count; i++)
                _promptButtons[i].BorderBrush = i == _promptIndex ? RingBrush : NoRing;
        }

        private void AnswerPrompt(PromptButton button)
        {
            DebugLogger.Log($"[Launch] answering dialog: {button.Label}");
            LaunchMonitor.Click(button);
            UiSound.Play(ElementSoundKind.Invoke);
            _relayed = null;
            GpPromptCard.Visibility = Visibility.Collapsed;
        }

        private void ReleaseSurfaced()
        {
            if (_surfaced == IntPtr.Zero) return;
            LaunchMonitor.Unsurface(_surfaced);
            _surfaced = IntPtr.Zero;
            GpHint.Visibility = Visibility.Collapsed;
        }

        // ── Screenshot / trailer viewer ─────────────────────────────────

        private bool _mediaOpen;
        private MediaPlayerElement? _video;

        /// <summary>Trailer player, created only when first needed (it pulls in Windows media components).</summary>
        private MediaPlayerElement? Video()
        {
            if (_video != null) return _video;
            try
            {
                _video = new MediaPlayerElement { AreTransportControlsEnabled = true, AutoPlay = true, Stretch = Stretch.Uniform };
                MediaVideoHost.Children.Add(_video);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Media] video player unavailable: {ex.Message}");
                _video = null;
            }
            return _video;
        }

        private void OpenMedia()
        {
            if (_mediaIndex >= _media.Count) return;
            _mediaOpen = true;
            ShowMediaItem();
            MediaViewer.IsHitTestVisible = true;
            MediaViewer.Opacity = 1;
        }

        private void ShowMediaItem()
        {
            var m = _media[_mediaIndex];
            if (m.Video && Video() is MediaPlayerElement video)
            {
                MediaImage.Source = null;
                video.Visibility = Visibility.Visible;
                try { video.Source = MediaSource.CreateFromUri(new Uri(m.Url)); }
                catch (Exception ex) { DebugLogger.Log($"[Media] can't play trailer: {ex.Message}"); ShowToast(L10n.Get("ThisTrailerCanTBePlayed")); }
            }
            else
            {
                StopVideo();
                if (_video != null) _video.Visibility = Visibility.Collapsed;
                MediaImage.Source = new BitmapImage { UriSource = new Uri(m.Video ? m.Thumb : m.Url) };
            }
        }

        private void StopVideo()
        {
            if (_video == null) return;
            try { _video.MediaPlayer?.Pause(); } catch { }
            _video.Source = null;
        }

        private void CloseMedia()
        {
            _mediaOpen = false;
            StopVideo();
            MediaViewer.Opacity = 0;
            MediaViewer.IsHitTestVisible = false;
            UpdatePageFocus();
        }

        private void MediaInput(PadButton b)
        {
            switch (b)
            {
                case PadButton.B: CloseMedia(); break;
                case PadButton.Left or PadButton.LB when _mediaIndex > 0: _mediaIndex--; ShowMediaItem(); break;
                case PadButton.Right or PadButton.RB when _mediaIndex < _media.Count - 1: _mediaIndex++; ShowMediaItem(); break;
                case PadButton.A when _media[_mediaIndex].Video && _video?.MediaPlayer is { } player:
                    if (player.PlaybackSession.PlaybackState == Windows.Media.Playback.MediaPlaybackState.Playing) player.Pause(); else player.Play();
                    break;
            }
        }
    }
}
