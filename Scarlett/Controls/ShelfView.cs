using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Library;
using System;
using System.Collections.Generic;
using Windows.Foundation;

namespace Scarlett.Controls
{
    /// <summary>
    /// Store and Game Pass shelves and their optional featured content share a vertical scroller.
    /// Controller: up/down between shelves, left/right along a shelf, A opens the game.
    /// </summary>
    public sealed class ShelfView : Grid
    {
        // Five wide cards and seven ranked covers fit at the reference width, with more games available by scrolling.
        private const double TileW = 230, TileH = 129, CoverW = 158, CoverH = 237, TileGap = 7;
        // Card glows spill past the cards, so the scrollers reach past the page margin (Bleed) and above / below the
        // rows (GlowTop / GlowBottom), with the same amount added back inside so the cards rest where they did.
        // RowInset is where a row's first tile starts inside its scroller.
        private const double Bleed = 32, GlowTop = 14, GlowBottom = 40, RowInset = Bleed + 4;

        private sealed class Row
        {
            public required ScrollViewer Scroll;
            public required double Pitch;
            public readonly List<Tile> Tiles = new();
        }

        private sealed record Tile(Border Border, StoreItem Item, TextBlock Badge, CardArtwork Artwork, CardGlow Glow);

        private readonly ScrollViewer _scroll = new()
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollMode = ScrollMode.Disabled,
            Margin = new Thickness(-Bleed, -GlowTop, -Bleed, 0),
        };
        private readonly StackPanel _content = new() { Padding = new Thickness(0, GlowTop, 0, 0) };
        private readonly StackPanel _rows = new() { Spacing = 8, Padding = new Thickness(0, 0, 0, 24) };
        private readonly TextBlock _empty = new() { FontSize = 16, Opacity = 0.75, TextWrapping = TextWrapping.WrapWholeWords, Margin = new Thickness(6, 30, 6, 0), Visibility = Visibility.Collapsed };
        private readonly List<Row> _data = new();
        private HashSet<Tile> _visible = new();
        private bool _active = true, _artworkQueued;
        private bool _retro;
        internal void SetRetroStyle(bool enabled) { _retro = enabled; }
        private static SolidColorBrush RetroGold => new(ColorHelper.FromArgb(255, 247, 244, 181));
        private static LinearGradientBrush RetroFrame() => new()
        {
            StartPoint = new Point(0, 0), EndPoint = new Point(0, 1),
            GradientStops = {
                new GradientStop { Offset = 0, Color = ColorHelper.FromArgb(145, 255, 255, 255) },
                new GradientStop { Offset = .5, Color = ColorHelper.FromArgb(35, 255, 255, 255) },
                new GradientStop { Offset = 1, Color = ColorHelper.FromArgb(60, 0, 0, 0) }
            }
        };
        private int _row, _col;
        private bool _ringVisible = true, _hasHeader, _inHeader;
        private FrontBlock? _header;
        private Tile? _ringed;
        private object? _artKey;
        private string? _artPath;
        private static readonly SolidColorBrush RingBrush = new(Colors.White), NoRing = new(Colors.Transparent);

        public event Action<StoreItem>? Activated;
        internal event Action? SelectedWithPointer;
        internal bool HeaderFocused => _inHeader;
        public StoreItem? Current => _inHeader ? _header?.Current
            : _row < _data.Count && _col < _data[_row].Tiles.Count ? _data[_row].Tiles[_col].Item : null;
        private Tile? FocusedTile => !_inHeader && _row < _data.Count && _col < _data[_row].Tiles.Count ? _data[_row].Tiles[_col] : null;
        /// <summary>Art file of the focused card (the header's while focus is there); null on "View all" or while the lookup runs.</summary>
        internal string? CurrentArtPath => _inHeader ? _header?.CurrentArtPath
            : FocusedTile is Tile tile && !tile.Item.Id.StartsWith("gpall:", StringComparison.Ordinal) ? tile.Artwork.Path : null;
        /// <summary>Focus moved (header included), or the focused card's art just resolved.</summary>
        internal event Action? CurrentArtChanged;

        public ShelfView()
        {
            _content.Children.Add(_rows);
            _scroll.Content = _content;
            _scroll.ViewChanged += (_, _) => QueueArtwork();
            _content.SizeChanged += (_, _) => QueueArtwork();
            SizeChanged += (_, _) => QueueArtwork();
            Loaded += (_, _) => QueueArtwork();
            Unloaded += (_, _) => HideArtwork();
            Children.Add(_scroll);
            Children.Add(_empty);
        }

        internal void SetHeader(FrontBlock header)
        {
            _header = header;
            header.Margin = new Thickness(Bleed, 0, Bleed, FrontNavigation.Gap);
            header.Visibility = Visibility.Collapsed;
            header.Activated += item => Activated?.Invoke(item);
            header.CurrentArtChanged += () => { if (_inHeader) NotifyArt(force: true); };
            header.SelectedWithPointer += () =>
            {
                _inHeader = true;
                SelectWithPointer();
                UpdateRing(false, scroll: false);
            };
            _content.Children.Insert(0, header);
        }

        internal void ShowHeader(bool show)
        {
            if (_header == null) return;
            bool available = show && _header.HasTargets;
            if (available == _hasHeader) return;
            _hasHeader = _inHeader = available;
            _header.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
            if (available) ScrollToHeader();
            else _header.SetActive(false);
            UpdateRing(false, scroll: false);
            QueueArtwork();
        }

        private void SelectWithPointer()
        {
            // Moving out of search or the page header already plays the content focus sound.
            if (_ringVisible) UiSound.Play(ElementSoundKind.Focus);
            SelectedWithPointer?.Invoke();
        }

        private void ScrollToHeader() => _scroll.ChangeView(null, 0, null, disableAnimation: true);

        public void SetShelves(IEnumerable<Shelf> shelves, string emptyText, Func<StoreItem, string?> badge)
        {
            HideShelfArtwork();
            _rows.Children.Clear();
            _data.Clear();
            _ringed = null;
            foreach (var shelf in shelves)
            {
                if (shelf.Items.Count == 0) continue;
                // The row runs edge to edge and reaches above / below its tiles so their glows aren't cut off; the padding
                // puts the tiles back where they were. Glows get their own layer under all tiles so none tints a neighbour.
                var padding = new Thickness(RowInset, 4 + GlowTop, RowInset, 4 + GlowBottom);
                var tiles = new StackPanel { Orientation = Orientation.Horizontal, Spacing = TileGap, Padding = padding };
                var glows = new StackPanel { Orientation = Orientation.Horizontal, Spacing = TileGap, Padding = padding };
                var hs = new ScrollViewer
                {
                    Content = new Grid { Children = { glows, tiles } }, Margin = new Thickness(0, -GlowTop, 0, -GlowBottom),
                    HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
                    VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                };
                hs.ViewChanged += (_, _) => QueueArtwork();
                hs.SizeChanged += (_, _) => QueueArtwork();
                bool ranked = shelf.RankedCovers;
                var row = new Row { Scroll = hs, Pitch = (ranked ? CoverW : TileW) + 6 + TileGap };
                int r = _data.Count;
                for (int i = 0; i < shelf.Items.Count; i++)
                {
                    var item = shelf.Items[i];
                    int? rank = ranked && !item.Id.StartsWith("gpall:", StringComparison.Ordinal) ? i + 1 : null;
                    var tile = MakeTile(item, badge(item), ranked, rank);
                    int c = i;
                    tile.Artwork.Resolved += () =>
                    {
                        tile.Glow.SetArt(tile.Artwork.Path);
                        if (!_inHeader && _row == r && _col == c) NotifyArt();
                    };
                    tile.Border.Tapped += (_, _) =>
                    {
                        if (!_inHeader && ReferenceEquals(_ringed, tile)) Activated?.Invoke(item);
                        else
                        {
                            _inHeader = false;
                            _row = r; _col = c;
                            SelectWithPointer();
                            UpdateRing(true);
                        }
                    };
                    glows.Children.Add(tile.Glow.Element);
                    tiles.Children.Add(tile.Border);
                    row.Tiles.Add(tile);
                }
                // Added after the previous row, so the title draws over that row's glow.
                var heading = new TextBlock { Text = shelf.Title, FontSize = _retro ? 18 : 17, FontWeight = FontWeights.SemiBold, Margin = new Thickness(RowInset + 2, 7, RowInset, 0) };
                _rows.Children.Add(_retro ? new Border { Margin = new Thickness(RowInset, 3, RowInset, 0), CornerRadius = new CornerRadius(4), Background = RetroFrame(), Child = heading } : heading);
                _rows.Children.Add(hs);
                _data.Add(row);
            }
            _row = Math.Min(_row, Math.Max(0, _data.Count - 1));
            _col = _data.Count == 0 ? 0 : Math.Min(_col, _data[_row].Tiles.Count - 1);
            _empty.Text = emptyText;
            _empty.Visibility = _data.Count == 0 && !_hasHeader ? Visibility.Visible : Visibility.Collapsed;
            UpdateRing(false);
            QueueArtwork();
        }

        /// <param name="keepArtwork">Inactive but likely back soon: keep the decoded art (see CoverGrid.SetActive).</param>
        internal void SetActive(bool active, bool keepArtwork = false)
        {
            if (_active == active)
            {
                if (!active && !keepArtwork) HideArtwork();
                return;
            }
            _active = active;
            if (active) QueueArtwork();
            else if (!keepArtwork) HideArtwork();
            else _header?.SetActive(false, keepArtwork: true);
        }

        private void HideArtwork()
        {
            _header?.SetActive(false);
            HideShelfArtwork();
        }

        private void HideShelfArtwork()
        {
            foreach (var tile in _visible) tile.Artwork.Hide();
            _visible.Clear();
        }

        private void QueueArtwork()
        {
            if (_artworkQueued || !_active || !IsLoaded) return;
            _artworkQueued = DispatcherQueue.TryEnqueue(() =>
            {
                _artworkQueued = false;
                if (_active && IsLoaded) UpdateArtwork();
            });
        }

        private void UpdateArtwork()
        {
            double height = _scroll.ViewportHeight;
            if (height <= 0) return;
            if (_header != null && _hasHeader)
            {
                double top = _header.TransformToVisual(_scroll).TransformPoint(new Point()).Y;
                _header.SetActive(top < height && top + _header.ActualHeight > 0);
            }
            var visible = new HashSet<Tile>();
            foreach (var row in _data)
            {
                double width = row.Scroll.ViewportWidth;
                if (width <= 0 || row.Scroll.ActualHeight <= 0) continue;
                double top = row.Scroll.TransformToVisual(_scroll).TransformPoint(new Point()).Y;
                if (top >= height || top + row.Scroll.ActualHeight <= 0) continue;
                double pitch = row.Pitch, start = row.Scroll.HorizontalOffset - RowInset;
                int first = Math.Max(0, (int)Math.Floor(start / pitch));
                int end = Math.Min(row.Tiles.Count, (int)Math.Ceiling((start + width) / pitch));
                for (int i = first; i < end; i++) visible.Add(row.Tiles[i]);
            }
            foreach (var tile in _visible)
                if (!visible.Contains(tile)) tile.Artwork.Hide();
            foreach (var tile in visible)
                if (!_visible.Contains(tile))
                {
                    tile.Artwork.Show();
                    tile.Glow.SetArt(tile.Artwork.Path);   // already resolved earlier: Show doesn't look it up again
                }
            _visible = visible;
        }

        /// <summary>Refresh price / download badges in place.</summary>
        public void UpdateBadges(Func<StoreItem, string?> badge)
        {
            foreach (var row in _data)
                foreach (var tile in row.Tiles)
                {
                    var text = badge(tile.Item) ?? "";
                    if (text == tile.Badge.Text) continue;
                    tile.Badge.Text = text;
                    ((FrameworkElement)tile.Badge.Parent).Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
                }
        }

        private Tile MakeTile(StoreItem item, string? badge, bool ranked, int? rank)
        {
            var art = new Image { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var title = new TextBlock { Text = item.Title, FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(10, 0, 10, 8), VerticalAlignment = VerticalAlignment.Bottom };
            var badgeText = new TextBlock { Text = badge ?? "", FontSize = 13, FontWeight = FontWeights.SemiBold };
            var badgeBox = BadgeBox(badgeText, ranked ? VerticalAlignment.Bottom : VerticalAlignment.Top);
            if (ranked)
            {
                title.HorizontalAlignment = HorizontalAlignment.Right;
                title.Margin = new Thickness(8, 0, 8, 36);
            }
            var shade = new Border
            {
                Height = 56, VerticalAlignment = VerticalAlignment.Bottom,
                Background = new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 1), EndPoint = new Windows.Foundation.Point(0, 0),
                    GradientStops = { new GradientStop { Color = ColorHelper.FromArgb(0xE0, 0, 0, 0), Offset = 0 }, new GradientStop { Color = ColorHelper.FromArgb(0, 0, 0, 0), Offset = 1 } },
                },
            };
            var inner = new Grid
            {
                CornerRadius = new CornerRadius(_retro ? 3 : 8),
                Background = new SolidColorBrush(ColorHelper.FromArgb(255, 0x2A, 0x2E, 0x31)),
                Children = { art, shade, title, badgeBox },
            };
            if (rank is int number)
                inner.Children.Add(BadgeBox(new TextBlock { Text = number.ToString(), FontSize = 15, FontWeight = FontWeights.Bold }, VerticalAlignment.Top));
            double width = ranked ? CoverW : TileW;
            var tile = new Border
            {
                Width = width + 6, Height = (ranked ? CoverH : TileH) + 6, Padding = new Thickness(3), CornerRadius = new CornerRadius(_retro ? 4 : 11),
                Background = _retro ? RetroFrame() : null, BorderThickness = new Thickness(3), BorderBrush = NoRing, Child = inner,
            };
            // Same slot as the tile, inset by its 3 border and 3 padding to the visible card.
            var glow = new CardGlow();
            glow.Element.Width = tile.Width - 12;
            glow.Element.Height = tile.Height - 12;
            glow.Element.Margin = new Thickness(6);
            var url = ranked ? item.CoverUrl : item.WideUrl ?? item.CoverUrl;
            string cacheKey = ranked ? $"store_{item.Source}_{item.Id}_cover" : $"store_{item.Source}_{item.Id}_wide";
            bool useFallback = false;
            var artwork = new CardArtwork(
                () => ranked && rank == null ? System.Threading.Tasks.Task.FromResult<string?>(null)
                    : ArtworkService.StoreArtAsync(url, item.Title, ranked ? ArtKind.Cover : ArtKind.Landscape, cacheKey, useFallback),
                (int)width * 2, image => art.Source = image);
            // Some store files download successfully but WinUI cannot decode them.
            art.ImageFailed += (_, _) =>
            {
                if (useFallback || art.Source == null) return;
                useFallback = true;
                artwork.Reload();
            };
            return new Tile(tile, item, badgeText, artwork, glow);
        }

        private static Border BadgeBox(TextBlock text, VerticalAlignment alignment) => new()
        {
            Child = text, Background = new SolidColorBrush(ColorHelper.FromArgb(0xD9, 0, 0, 0)), CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(8), HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = alignment, Visibility = text.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible,
        };

        public void SetRingVisible(bool visible)
        {
            _ringVisible = visible;
            UpdateRing(false);
        }

        private void UpdateRing(bool animate, bool scroll = true)
        {
            _header?.SetRingVisible(_ringVisible && _inHeader);
            // Only the tile that had the ring and the one getting it change: re-brushing every tile on every move made
            // the whole page re-render.
            var ringed = _ringVisible ? FocusedTile : null;
            if (!ReferenceEquals(_ringed, ringed))
            {
                if (_ringed != null)
                {
                    _ringed.Border.BorderBrush = NoRing;
                    _ringed.Glow.SetFocused(false);
                }
                if (ringed != null)
                {
                    ringed.Border.BorderBrush = _retro ? RetroGold : RingBrush;
                    ringed.Glow.SetFocused(true);
                }
                _ringed = ringed;
            }
            NotifyArt();
            if (scroll && !_inHeader && _row < _data.Count && _col < _data[_row].Tiles.Count)
            {
                var tile = _data[_row].Tiles[_col].Border;
                // Only scroll sideways when the tile is cut off, so landing on a row never shifts it.
                // The row reaches past the page margin on both sides; "visible" still means inside the margins.
                bool fullyVisible = false;
                double ratio = 0.1;
                try
                {
                    var rs = _data[_row].Scroll;
                    double x = tile.TransformToVisual(rs).TransformPoint(new Windows.Foundation.Point(0, 0)).X;
                    fullyVisible = tile.ActualWidth > 0 && x >= RowInset && x + tile.ActualWidth <= rs.ActualWidth - RowInset;
                    // Rest where a 0.1 ratio put it before the row went edge to edge: 10% into the space between the margins.
                    double room = rs.ActualWidth - tile.ActualWidth;
                    if (room > 2 * RowInset) ratio = (RowInset + 0.1 * (room - 2 * RowInset)) / room;
                }
                catch { }
                tile.StartBringIntoView(new BringIntoViewOptions
                {
                    AnimationDesired = animate, VerticalAlignmentRatio = 0.3,
                    HorizontalAlignmentRatio = fullyVisible ? double.NaN : ratio,
                });
            }
        }

        /// <summary>Raises CurrentArtChanged when the focused card or its art file differs from last time.</summary>
        private void NotifyArt(bool force = false)
        {
            object? key = _inHeader ? _header : FocusedTile;
            var path = CurrentArtPath;
            if (!force && ReferenceEquals(key, _artKey) && path == _artPath) return;
            _artKey = key;
            _artPath = path;
            CurrentArtChanged?.Invoke();
        }

        /// <summary>Returns false when focus should leave the shelves (left edge / top).</summary>
        public bool Handle(PadButton b)
        {
            if (_inHeader && _header != null)
            {
                var exit = _header.Handle(b);
                if (exit == FrontExit.Search) return false;
                if (exit == FrontExit.Shelves && _data.Count > 0)
                {
                    double? from = FocusX();
                    _inHeader = false;
                    EnterRow(0, from);
                    UiSound.Play(ElementSoundKind.Focus);
                    UpdateRing(true);
                }
                return true;
            }
            if (_data.Count == 0) return b is not (PadButton.Left or PadButton.Up);
            // Scrolled away with touch or the mouse? The highlight jumps to what's on screen first.
            if (b is PadButton.Left or PadButton.Right or PadButton.Up or PadButton.Down && !IsOnScreen(_row, _col) && FindOnScreen() is (int vr, int vc))
            {
                _row = vr; _col = vc;
                UiSound.Play(ElementSoundKind.Focus);
                UpdateRing(true);
                return true;
            }
            switch (b)
            {
                case PadButton.Left when _col > 0: _col--; break;
                case PadButton.Left: return false;
                case PadButton.Right when _col < _data[_row].Tiles.Count - 1: _col++; break;
                case PadButton.Up when _row > 0: EnterRow(_row - 1, FocusX()); break;
                case PadButton.Up when _hasHeader:
                    // Read the tile's place before the page scrolls back to the top; sideways it stays the same.
                    if (FocusX() is double x) _header?.EnterFromBelow(x, _scroll);
                    _inHeader = true;
                    ScrollToHeader();
                    break;
                case PadButton.Up: return false;
                case PadButton.Down when _row < _data.Count - 1: EnterRow(_row + 1, FocusX()); break;
                case PadButton.A when Current != null: Activated?.Invoke(Current); return true;
                default: return true;
            }
            UiSound.Play(ElementSoundKind.Focus);
            UpdateRing(true);
            return true;
        }

        /// <summary>Where the focused card's centre is across the page, so a vertical move can stay in line with it.</summary>
        private double? FocusX()
        {
            if (_inHeader) return _header?.SelectedCenterX(_scroll);
            if (_row >= _data.Count || _col >= _data[_row].Tiles.Count) return null;
            return CenterX(_data[_row].Tiles[_col].Border);
        }

        private double? CenterX(FrameworkElement tile)
        {
            if (tile.ActualWidth <= 0) return null;
            try { return tile.TransformToVisual(_scroll).TransformPoint(new Point(tile.ActualWidth / 2, 0)).X; }
            catch { return null; }
        }

        /// <summary>
        /// Moving to another row lands on the game nearest the one focus came from; the row stays scrolled where it
        /// was left. Without a position to line up with, it lands on the row's leftmost visible tile.
        /// </summary>
        private void EnterRow(int row, double? from)
        {
            _row = row;
            _col = 0;
            var r = _data[row];
            double nearest = double.MaxValue;
            for (int c = 0; c < r.Tiles.Count; c++)
            {
                var tile = r.Tiles[c].Border;
                if (tile.ActualWidth <= 0) break;
                if (from is double target)
                {
                    if (CenterX(tile) is not double center) break;
                    double distance = Math.Abs(center - target);
                    // Tiles run left to right, so once they start getting further away the nearest has been found.
                    if (distance >= nearest) break;
                    nearest = distance;
                    _col = c;
                    continue;
                }
                try
                {
                    double x = tile.TransformToVisual(r.Scroll).TransformPoint(new Windows.Foundation.Point(0, 0)).X;
                    if (x - RowInset >= -tile.ActualWidth / 2) { _col = c; break; }
                }
                catch { break; }
            }
        }

        /// <summary>Whether a tile is (at least half) inside both the page's and its row's visible area.</summary>
        private bool IsOnScreen(int row, int col)
        {
            if (row >= _data.Count || col >= _data[row].Tiles.Count) return false;
            var tile = _data[row].Tiles[col].Border;
            if (tile.ActualWidth <= 0 || _scroll.ActualHeight <= 0) return true;   // not laid out yet: nothing to correct
            try
            {
                var inRow = tile.TransformToVisual(_data[row].Scroll).TransformPoint(new Windows.Foundation.Point(tile.ActualWidth / 2, 0));
                var inPage = tile.TransformToVisual(_scroll).TransformPoint(new Windows.Foundation.Point(0, tile.ActualHeight / 2));
                // Both scrollers reach past what counts as on screen (see Bleed / GlowTop).
                return inRow.X >= RowInset && inRow.X <= _data[row].Scroll.ActualWidth - RowInset && inPage.Y >= GlowTop && inPage.Y <= _scroll.ActualHeight;
            }
            catch { return true; }
        }

        /// <summary>The first tile on screen: the top visible row, its leftmost visible tile.</summary>
        private (int Row, int Col)? FindOnScreen()
        {
            for (int r = 0; r < _data.Count; r++)
                for (int c = 0; c < _data[r].Tiles.Count; c++)
                    if (IsOnScreen(r, c)) return (r, c);
            return null;
        }
    }
}
