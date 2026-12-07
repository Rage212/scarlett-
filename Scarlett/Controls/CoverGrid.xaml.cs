using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Scarlett.Services;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Windows.Foundation;

namespace Scarlett.Controls
{
    /// <summary>A small store logo shown in a tile's corner.</summary>
    public sealed class StoreIcon : INotifyPropertyChanged
    {
        private ImageSource? _image;
        public ImageSource? Image
        {
            get => _image;
            set { _image = value; PropertyChanged?.Invoke(this, new(nameof(Image))); }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    /// <summary>A tile in a <see cref="CoverGrid"/>.</summary>
    public sealed class CoverItem : INotifyPropertyChanged
    {
        private ImageSource? _art;
        private CardArtwork? _artwork;
        internal Func<Task<string?>>? Artwork { get; init; }
        internal int DecodeWidth { get; init; } = 300;

        public string Title { get; init; } = "";
        private readonly Stretch _artStretch = Stretch.UniformToFill;
        public Stretch ArtStretch { get => Shaped ? Stretch.Uniform : _artStretch; init => _artStretch = value; }
        /// <summary>
        /// Set for an emulated game shown as its cartridge or case: the art is the tile, an image with its own outline,
        /// shown whole on a clear background, with a focus ring that follows the outline.
        /// </summary>
        internal Scarlett.Services.Library.CartridgeTemplate? Cartridge { get; init; }
        private bool Shaped => Cartridge != null;
        private static readonly Brush TileSurface = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x2A, 0x2E, 0x31));
        private static readonly Brush NoSurface = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
        /// <summary>The tile's own rectangle, which a shaped tile drops once its art is in.</summary>
        public Brush Surface => Shaped && _art != null ? NoSurface : TileSurface;
        public Visibility TitleVisibility => Shaped && _art != null ? Visibility.Collapsed : Visibility.Visible;
        private string _badge = "";
        public string Badge
        {
            get => _badge;
            set
            {
                if (_badge == value) return;
                _badge = value;
                PropertyChanged?.Invoke(this, new(nameof(Badge)));
                PropertyChanged?.Invoke(this, new(nameof(BadgeVisibility)));
            }
        }
        /// <summary>Segoe Fluent glyph for tiles without art (e.g. "Add game").</summary>
        public string Icon { get; init; } = "";
        public object? Tag { get; init; }
        /// <summary>1 normally; lower for games that aren't installed.</summary>
        public double Opacity { get; init; } = 1;
        public List<StoreIcon> StoreIcons { get; init; } = new();
        public string StoresText { get; init; } = "";
        public Visibility StoresVisibility => StoresText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        internal Action<CoverItem>? Tapped { get; set; }

        public Visibility BadgeVisibility => Badge.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility IconVisibility => Icon.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public HorizontalAlignment TitleAlignment => Icon.Length > 0 ? HorizontalAlignment.Center : HorizontalAlignment.Left;

        public ImageSource? Art
        {
            get => _art;
            set
            {
                bool shown = _art != null;
                _art = value;
                PropertyChanged?.Invoke(this, new(nameof(Art)));
                if (!Shaped || shown == (value != null)) return;
                PropertyChanged?.Invoke(this, new(nameof(Surface)));
                PropertyChanged?.Invoke(this, new(nameof(TitleVisibility)));
            }
        }

        /// <summary>The local art file once its lookup has finished; null before that or when there is none.</summary>
        internal string? ArtPath => _artwork?.Path;
        /// <summary>Raised on the UI thread each time the art lookup finishes.</summary>
        internal event Action<CoverItem>? ArtResolved;

        internal void ShowArtwork()
        {
            if (Artwork == null) return;
            if (_artwork == null)
            {
                _artwork = new CardArtwork(Artwork, DecodeWidth, image => Art = image);
                _artwork.Resolved += () => ArtResolved?.Invoke(this);
            }
            _artwork.Show();
        }

        internal void HideArtwork() => _artwork?.Hide();

        public void OnTapped() => Tapped?.Invoke(this);

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    /// <summary>
    /// A controller-driven cover grid (Library, Game Pass, Store) with a focus ring that glides between covers.
    /// </summary>
    public sealed partial class CoverGrid : UserControl
    {
        private const double RingSpeed = 18;
        private const double CardInsets = 12; // Six pixels on each side inside the focus ring.
        private List<CoverItem> _items = new();
        private readonly Dictionary<UIElement, CoverItem> _realized = new();
        private bool _active = true, _bringPending;
        private readonly Stopwatch _clock = new();
        private bool _animating, _snap = true;
        private Rect _ring;
        private double _artAspectRatio;
        private readonly CartridgeRing _shapeRing = new();
        // The scroller reaches this far past the control (its content pads back) so glows aren't cut at the covers' edge.
        // Sideways the Library rail is 32 away and the window edge 32 in Game Pass; above, covers scroll under the header.
        private const double SideBleed = 28, TopBleed = 12;
        private readonly Dictionary<UIElement, CardGlow> _glows = new();
        private readonly Stack<CardGlow> _glowPool = new();
        private CardGlow? _focusedGlow;
        private bool _placeQueued;
        private int _placeRetries;

        public int Columns { get; set; } = 6;
        public int Index { get; private set; }
        public IReadOnlyList<CoverItem> Items => _items;
        public CoverItem? Current => Index < _items.Count ? _items[Index] : null;

        /// <summary>A pressed (or a focused tile tapped).</summary>
        public event Action<CoverItem>? Activated;

        public CoverGrid()
        {
            InitializeComponent();
            Scroll.Margin = new Thickness(-SideBleed, -TopBleed, -SideBleed, 0);
            ScrollContent.Padding = new Thickness(SideBleed, TopBleed, SideBleed, 0);
            Repeater.ElementPrepared += (_, e) =>
            {
                if ((uint)e.Index >= (uint)_items.Count) return;
                var item = _items[e.Index];
                if (_realized.TryGetValue(e.Element, out var previous)) previous.ArtResolved -= OnArtResolved;
                _realized[e.Element] = item;
                item.ArtResolved += OnArtResolved;
                if (_active && IsLoaded) item.ShowArtwork();
                if (_glows.TryGetValue(e.Element, out var glow)) glow.SetArt(null); // reused in place: hidden until placed again
                else
                {
                    glow = _glowPool.Count > 0 ? _glowPool.Pop() : NewGlow();
                    _glows[e.Element] = glow;
                    if (e.Element is FrameworkElement fe) fe.SizeChanged += OnCoverSizeChanged;
                }
                if (e.Index == Index) FocusGlow(GlowFocused(item) ? glow : null);
                else if (glow == _focusedGlow) FocusGlow(null);
                if (e.Index == Index) Kick();
                QueuePlaceGlows();
            };
            Repeater.ElementClearing += (_, e) =>
            {
                if (_realized.Remove(e.Element, out var item))
                {
                    item.HideArtwork();
                    item.ArtResolved -= OnArtResolved;
                }
                if (_glows.Remove(e.Element, out var glow))
                {
                    if (e.Element is FrameworkElement fe) fe.SizeChanged -= OnCoverSizeChanged;
                    ReleaseGlow(glow);
                }
                if (item == Current) HideRing();
            };
            Loaded += (_, _) => Resume();
            Unloaded += (_, _) => Suspend();
            Repeater.SizeChanged += (_, _) => { Kick(); QueuePlaceGlows(); };
            Ring.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(200) };
            _shapeRing.Element.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(200) };
            Overlay.Children.Add(_shapeRing.Element);
            SizeChanged += (_, e) =>
            {
                if (_artAspectRatio > 0) SizeAspectColumns(e.NewSize.Width);
                _snap = true;
                Kick();
                QueuePlaceGlows();
            };
            Scroll.ViewChanged += (_, _) => Kick();
        }

        private bool _ringVisible = true;
        private bool _retroList;
        private CoverItem? _retroSelected;
        private (int Columns, double Width, double Height, double Aspect)? _classicGeometry;

        internal void SetRetroList(bool enabled)
        {
            if (_retroList == enabled) return;
            _retroList = enabled;
            if (enabled)
            {
                _classicGeometry = (Columns, Layout.MinItemWidth, Layout.MinItemHeight, _artAspectRatio);
                Repeater.ItemTemplate = (DataTemplate)Resources["RetroListTemplate"];
                SetColumns(1, 180, 42);
                RetroDetailColumn.Width = new GridLength(.92, GridUnitType.Star);
                RetroDetail.Visibility = Visibility.Visible;
                Glows.Visibility = Visibility.Collapsed;
                Ring.BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 245, 255, 205));
                Ring.BorderThickness = new Thickness(2);
                Ring.CornerRadius = new CornerRadius(4);
            }
            else
            {
                Repeater.ItemTemplate = (DataTemplate)Resources["CoverTemplate"];
                RetroDetailColumn.Width = new GridLength(0);
                RetroDetail.Visibility = Visibility.Collapsed;
                Glows.Visibility = Visibility.Visible;
                Ring.BorderBrush = (Brush)Application.Current.Resources["AppearanceFocusFFFFFFFF"];
                Ring.BorderThickness = new Thickness(3);
                Ring.CornerRadius = new CornerRadius(11);
                if (_classicGeometry is { } g)
                {
                    if (g.Aspect > 0) SetAspectColumns(g.Columns, g.Aspect);
                    else SetColumns(g.Columns, g.Width, g.Height);
                }
            }
            UpdateRetroDetail();
            _snap = true;
            QueueBringIntoView();
            Kick();
        }

        private void UpdateRetroDetail()
        {
            if (_retroSelected != null) _retroSelected.PropertyChanged -= RetroItemChanged;
            _retroSelected = _retroList ? Current : null;
            if (_retroSelected != null)
            {
                _retroSelected.PropertyChanged += RetroItemChanged;
                if (_active) _retroSelected.ShowArtwork();
            }
            PaintRetroDetail();
        }

        private void RetroItemChanged(object? sender, PropertyChangedEventArgs e) => PaintRetroDetail();

        private void PaintRetroDetail()
        {
            RetroArt.Source = _retroSelected?.Art;
            RetroTitle.Text = _retroSelected?.Title ?? "";
            RetroStatus.Text = _retroSelected is { } item
                ? string.Join("  ·  ", new[] { item.Badge, item.StoresText }.Where(s => !string.IsNullOrWhiteSpace(s))) : "";
        }


        /// <param name="keepArtwork">
        /// Inactive but likely back soon (another tab while Scarlett is in front): keep the decoded covers, so coming back
        /// doesn't decode them all again in one go. They're released once it's called without this.
        /// </param>
        internal void SetActive(bool active, bool keepArtwork = false)
        {
            if (_active == active)
            {
                if (!active && !keepArtwork) HideRealizedArtwork();
                return;
            }
            _active = active;
            if (active && IsLoaded) Resume();
            else Suspend(keepArtwork);
        }

        private void HideRealizedArtwork()
        {
            foreach (var item in _realized.Values) item.HideArtwork();
        }

        private void Resume()
        {
            if (!_active) return;
            foreach (var item in _realized.Values) item.ShowArtwork();
            if (_retroList) UpdateRetroDetail();
            if (_bringPending) QueueBringIntoView();
            Kick();
            UpdateGlowFocus();
            QueuePlaceGlows();
        }

        private void Suspend(bool keepArtwork = false)
        {
            if (!keepArtwork) HideRealizedArtwork();
            StopRendering();
            _snap = true;
        }

        private void QueueBringIntoView() => DispatcherQueue.TryEnqueue(() =>
        {
            if (!_active || !IsLoaded || !_bringPending) return;
            _bringPending = false;
            BringIntoView(false);
        });

        /// <summary>Hide the focus ring while controller focus is elsewhere (rail, header).</summary>
        public void SetRingVisible(bool visible)
        {
            if (_ringVisible == visible) return;
            _ringVisible = visible;
            if (visible) Kick();
            else { HideRing(); StopRendering(); _snap = true; }
            UpdateGlowFocus();
        }

        public void SetColumns(int columns, double minWidth, double minHeight)
        {
            Columns = columns;
            _artAspectRatio = 0;
            Layout.MaximumRowsOrColumns = columns;
            Layout.ItemsStretch = UniformGridLayoutItemsStretch.Fill;
            Layout.MinItemWidth = minWidth;
            Layout.MinItemHeight = minHeight;
            QueuePlaceGlows();
        }

        public void SetAspectColumns(int columns, double aspectRatio)
        {
            Columns = columns;
            _artAspectRatio = aspectRatio;
            Layout.MaximumRowsOrColumns = columns;
            Layout.ItemsStretch = UniformGridLayoutItemsStretch.None;
            SizeAspectColumns(ActualWidth);
            QueuePlaceGlows();
        }

        private void SizeAspectColumns(double width)
        {
            double cellWidth = Math.Floor((width - Layout.MinColumnSpacing * (Columns - 1)) / Columns);
            if (cellWidth <= CardInsets) return;
            Layout.MinItemWidth = cellWidth;
            Layout.MinItemHeight = (cellWidth - CardInsets) / _artAspectRatio + CardInsets;
        }

        public void SetItems(IEnumerable<CoverItem> items, string emptyText, object? focusTag = null)
        {
            foreach (var old in _realized.Values)
            {
                old.HideArtwork();
                old.ArtResolved -= OnArtResolved;
            }
            _realized.Clear();
            foreach (var (element, glow) in _glows)
            {
                if (element is FrameworkElement fe) fe.SizeChanged -= OnCoverSizeChanged;
                ReleaseGlow(glow);
            }
            _glows.Clear();
            _items = items.ToList();
            int focus = 0;
            for (int i = 0; i < _items.Count; i++)
            {
                _items[i].Tapped = OnTileTapped;
                if (focusTag != null && Equals(_items[i].Tag, focusTag)) focus = i;
            }
            Index = focus;
            UpdateRetroDetail();
            EmptyText.Text = emptyText;
            EmptyText.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            HideRing();
            _snap = true;
            Repeater.ItemsSource = _items;
            _bringPending = true;
            if (_active && IsLoaded) QueueBringIntoView();
            UpdateGlowFocus();
            QueuePlaceGlows();
        }

        private void OnTileTapped(CoverItem item)
        {
            int i = _items.IndexOf(item);
            if (i == Index) Activated?.Invoke(item);
            else SetIndex(i);
        }

        public bool Handle(PadButton b)
        {
            switch (b)
            {
                case PadButton.Left when Index % Columns > 0: return SetIndex(Index - 1);
                case PadButton.Right when Index % Columns < Columns - 1: return SetIndex(Index + 1);
                case PadButton.Up: return SetIndex(Index - Columns);
                case PadButton.Down: return SetIndex(Math.Min(Index + Columns, _items.Count - 1));
                case PadButton.A when Current != null: Activated?.Invoke(Current); return true;
            }
            return false;
        }

        public bool SetIndex(int i)
        {
            if (i < 0 || i >= _items.Count || i == Index) return false;
            Index = i;
            UpdateRetroDetail();
            UiSound.Play(ElementSoundKind.Focus);
            UpdateGlowFocus();
            BringIntoView(true);
            return true;
        }

        public void BringIntoView(bool animate)
        {
            if (!_active || !IsLoaded || Index >= _items.Count) return;
            try
            {
                // Prefer the realized tile; creating one can fail while the repeater is mid-refresh.
                var el = Repeater.TryGetElement(Index) ?? Repeater.GetOrCreateElement(Index);
                // 35% down the visible grid; the viewport also covers the glow's strip above it, so aim past that.
                double h = el is FrameworkElement { ActualHeight: > 0 } fe ? fe.ActualHeight : Layout.MinItemHeight;
                double room = Scroll.ViewportHeight - h;
                double ratio = room > TopBleed ? (TopBleed + 0.35 * (room - TopBleed)) / room : 0.35;
                el.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = animate, VerticalAlignmentRatio = ratio });
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Cover] bring into view skipped: {ex.Message}");
            }
            Kick();
        }

        // ── Glows (one per realized cover, in a layer beneath all of them) ──

        private CardGlow NewGlow()
        {
            var glow = new CardGlow();
            Glows.Children.Add(glow.Element);
            return glow;
        }

        private void ReleaseGlow(CardGlow glow)
        {
            if (glow == _focusedGlow) FocusGlow(null);
            glow.SetArt(null);
            _glowPool.Push(glow);
        }

        // Icon tiles and cartridges (drawn on a clear background) get none.
        private static string? GlowArt(CoverItem item) =>
            item.Artwork != null && item.Icon.Length == 0 && item.Cartridge == null ? item.ArtPath : null;

        // Games that aren't installed keep their glow at rest.
        private bool GlowFocused(CoverItem item) => _ringVisible && _active && item.Opacity >= 1;

        private void FocusGlow(CardGlow? glow)
        {
            if (glow == _focusedGlow) return;
            _focusedGlow?.SetFocused(false);
            _focusedGlow = glow;
            glow?.SetFocused(true);
        }

        private void UpdateGlowFocus()
        {
            CardGlow? glow = null;
            if (Current is { } item && GlowFocused(item) && Repeater.TryGetElement(Index) is { } el) _glows.TryGetValue(el, out glow);
            FocusGlow(glow);
        }

        private void OnArtResolved(CoverItem item) => QueuePlaceGlows();

        private void OnCoverSizeChanged(object sender, SizeChangedEventArgs e) => QueuePlaceGlows();

        private void QueuePlaceGlows()
        {
            _placeRetries = 0;
            QueuePlacement();
        }

        private void QueuePlacement()
        {
            if (_placeQueued || _glows.Count == 0) return;
            _placeQueued = DispatcherQueue.TryEnqueue(PlaceGlows);
        }

        /// <summary>Puts each glow on its cover's card (positions are only known after layout) and gives it the art's colour.</summary>
        private void PlaceGlows()
        {
            _placeQueued = false;
            bool unplaced = false;
            foreach (var (element, glow) in _glows)
            {
                if (!_realized.TryGetValue(element, out var item) || element is not FrameworkElement el) continue;
                double w = el.ActualWidth - CardInsets, h = el.ActualHeight - CardInsets;
                if (w <= 0 || h <= 0) { unplaced = true; continue; }
                Point p;
                try { p = el.TransformToVisual(Glows).TransformPoint(new Point(CardInsets / 2, CardInsets / 2)); }
                catch { unplaced = true; continue; } // not in the visual tree yet
                var g = glow.Element;
                Canvas.SetLeft(g, p.X);
                Canvas.SetTop(g, p.Y);
                g.Width = w;
                g.Height = h;
                glow.SetArt(GlowArt(item));
            }
            // Covers realized but not yet arranged: look again shortly, a few times at most (a hidden grid never arranges).
            if (unplaced && _placeRetries++ < 4) QueuePlacement();
        }

        // ── Ring animation (runs only while moving) ─────────────────────

        private void Kick()
        {
            if (_animating || !_active || !IsLoaded || !_ringVisible || _items.Count == 0) return;
            _animating = true;
            _clock.Restart();
            CompositionTarget.Rendering += OnFrame;
        }

        private void OnFrame(object? sender, object e)
        {
            double dt = Math.Min(_clock.Elapsed.TotalSeconds, 0.05);
            _clock.Restart();
            if (!Step(dt)) StopRendering();
        }

        private void StopRendering()
        {
            if (!_animating) return;
            CompositionTarget.Rendering -= OnFrame;
            _animating = false;
        }

        private void HideRing()
        {
            Ring.Opacity = 0;
            _shapeRing.Element.Opacity = 0;
        }

        private static bool Approach(ref double v, double t, double k)
        {
            double d = t - v;
            if (Math.Abs(d) < 0.3) { v = t; return false; }
            v += d * k;
            return true;
        }

        private bool Step(double dt)
        {
            if (Index >= _items.Count) return false;
            if (Repeater.TryGetElement(Index) is not FrameworkElement el || el.ActualWidth == 0)
            {
                HideRing();
                return false;
            }
            Point p;
            try { p = el.TransformToVisual(Overlay).TransformPoint(new Point(0, 0)); }
            catch { return false; } // not in the visual tree yet
            if (!_retroList && _items[Index].Cartridge is { } cartridge)
            {
                // A cartridge or case: the ring follows its outline. It sits where the image is, inside the tile's margin.
                double boxW = el.ActualWidth - CardInsets, boxH = el.ActualHeight - CardInsets;
                double scale = Math.Min(boxW / cartridge.Width, boxH / cartridge.Height);
                double rw = cartridge.Width * scale, rh = cartridge.Height * scale;
                _ring = new Rect(p.X, p.Y, el.ActualWidth, el.ActualHeight);
                _snap = false;
                _shapeRing.Show(cartridge, rw);
                Canvas.SetLeft(_shapeRing.Element, p.X + (el.ActualWidth - rw) / 2);
                Canvas.SetTop(_shapeRing.Element, p.Y + (el.ActualHeight - rh) / 2);
                _shapeRing.Element.Width = rw;
                _shapeRing.Element.Height = rh;
                _shapeRing.Element.Opacity = 1;
                Ring.Opacity = 0;
                return false;
            }
            _shapeRing.Element.Opacity = 0;
            double k = _snap ? 1 : 1 - Math.Exp(-RingSpeed * dt);
            _snap = false;
            double x = _ring.X, y = _ring.Y, w = _ring.Width, h = _ring.Height;
            bool moving = Approach(ref x, p.X, k) | Approach(ref y, p.Y, k) | Approach(ref w, el.ActualWidth, k) | Approach(ref h, el.ActualHeight, k);
            _ring = new Rect(x, y, w, h);
            Canvas.SetLeft(Ring, x);
            Canvas.SetTop(Ring, y);
            Ring.Width = w;
            Ring.Height = h;
            Ring.Opacity = 1;
            return moving;
        }
    }
}
