using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Scarlett.Controls;
using Scarlett.HostApi;
using Scarlett.Layout;
using Scarlett.Layout.Rendering;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Library;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// The Friends tab: the friends on the left, those with new messages first (LT and RT filter by service); on the right
    /// the picked friend under a banner of their game, with the messages between you below it (<see cref="ChatView"/>). X
    /// gives the conversation the controller, B takes it back to the list. The view for <see cref="FriendsViewModel"/>; the
    /// friends come from <see cref="FriendsFeed"/> and the messages from <see cref="ChatFeed"/>. Its parts are arranged from
    /// the theme's <c>friends.json</c> the first time the page is built, and filled again on every build after. The panel on
    /// the right is in FriendsSurface.Spotlight.cs.
    /// </summary>
    internal sealed partial class FriendsSurface : IShelfSurface, ISurface, IWarmSurface, IFocusSurface, ILayoutSurface, ITypingSurface
    {
        /// <summary>The list, as the tab's layout names it: the one region, where the cursor starts.</summary>
        public FocusGraph Focus { get; }

        /// <summary>The regions a theme's Friends layout draws itself (a list of friends, a button), once it is drawn; null under Scarlett Default.</summary>
        private DrawnRegions? _drawn;

        public RenderedLayout? Drawn => _drawn?.Layout;

        private static readonly SolidColorBrush NoRing = new(Colors.Transparent);

        private readonly IShellHost _host;
        private readonly FriendsFeed _feed;
        private readonly ChatFeed _chatFeed;
        private readonly Grid _view;
        private readonly FriendsViewModel _model;
        private readonly SurfaceLayoutResult _layout;

        private readonly List<Border> _rows = new();
        /// <summary>Each row's status line ("Hades · 3 h ago") and the words it shows, so a time can change in place.</summary>
        private readonly List<(TextBlock View, string Text)> _statuses = new();
        private ScrollViewer? _scroll;
        // The parts, made and arranged the first time the page is built: the chips, the list's place (it holds the list's
        // scroll, which is made again on every build, as before) and the panel beside it.
        private StackPanel? _filters;
        private Grid? _titleRow;
        private Grid? _list;
        private Grid? _spotlight;
        private TextBlock? _title;
        /// <summary>Over the whole page while there is nobody to list: what to do about it, and its button.</summary>
        private Grid? _nobody;
        private (Border Button, Action Press)? _nobodyButton;
        /// <summary>The list's last line, an offer to sign in to the services that aren't, and whether the cursor is on it.</summary>
        private Border? _more;
        private bool _onMore;
        /// <summary>The line over the list about a service whose friends are missing (FriendsStatus.Notice), and the cursor on it.</summary>
        private Border? _notice;
        private bool _onNotice;
        private bool OnFriend => !_onMore && !_onNotice;
        /// <summary>The rows' game pictures still to load: only near the cursor or where the list was scrolled to.</summary>
        private readonly Dictionary<int, (Border Tile, string Game)> _thumbs = new();
        private string? _builtKey;
        /// <summary>The build's key without the new messages, and the new message each row shows ("" for none): a message read or come in changes only its row.</summary>
        private string? _restKey;
        private readonly List<string> _rowMessages = new();

        // The selected row's look, set on the rows that change rather than on every row each time.
        private int _ringRow = -1, _fillRow = -1;
        private SolidColorBrush? _fill;
        private Windows.UI.Color _fillColor;
        /// <summary>The list that already follows the selection once it has a size (one Loaded handler per list).</summary>
        private ScrollViewer? _followOnLoad;

        /// <param name="view">The tab's page (ShellPage.xaml), arranged from its layout when the page is first built.</param>
        /// <param name="layouts">Where the shell's screens take their layouts from at start-up (the start's theme and Scarlett Default), which the tab's layout is resolved from.</param>
        public FriendsSurface(IShellHost host, FriendsFeed feed, ChatFeed chatFeed, Grid view, LayoutSources layouts)
        {
            _host = host;
            _feed = feed;
            _chatFeed = chatFeed;
            _view = view;
            _model = new FriendsViewModel(() => feed.People, host.OpenTitle, host.OpenUri, chatFeed.Peek, p => OpenChat(p), () => feed.CanSignIn);
            // Resolved now, as the cursor needs the regions before the tab is first shown; drawn when the page is first built.
            _layout = layouts.Resolve(FriendsLayout.Surface, FriendsLayout.Resolve);
            var plan = _layout.Plan ?? FriendsLayout.LastResort();
            Focus = DrawnRegions.HasGeneric(plan) ? DrawnRegions.Focus(plan, _model, () => _drawn) : FriendsLayout.Focus(plan);
            Action changed = () =>
            {
                _chat?.ShowStop();
                if (_host.IsShowing(this)) Show();
                else
                {
                    _changes++; // a build ahead under way starts over
                    _host.WarmSoon(this);
                }
            };
            // The feed outlives the page (ShellSession): the subscription goes with the page's lifetime.
            host.Lifetime.On(() => feed.Changed += changed, () => feed.Changed -= changed, "FriendsFeed.Changed");
            // Messages: a friend moves to New messages, and the conversation on screen reads itself again.
            host.Lifetime.On(() => chatFeed.Changed += changed, () => chatFeed.Changed -= changed, "ChatFeed.Changed (friends)");
            Action<FriendService> read = service =>
            {
                if (_chat is { } chat && chat.Friend.Service == service && (_host.IsShowing(this) || chat.HasUnconfirmed)) chat.InboxRead();
                // Put aside before it was known whether a message arrived: found out now, and said if it didn't.
                foreach (var aside in _kept.Values.Where(k => k.Friend.Service == service && k.HasUnconfirmed).ToList()) aside.InboxRead();
            };
            host.Lifetime.On(() => chatFeed.Read += read, () => chatFeed.Read -= read, "ChatFeed.Read (friends)");
            Action<string, ChatEvent> arrived = (key, e) =>
            {
                if (_chat is { } chat && chat.Friend.Key == key) chat.Arrived(e);
                else if (_kept.TryGetValue(key, out var aside)) aside.Arrived(e);
            };
            host.Lifetime.On(() => chatFeed.Arrived += arrived, () => chatFeed.Arrived -= arrived, "ChatFeed.Arrived (friends)");
            host.Lifetime.Add(HostEvents.Bus.Subscribe<SettingChanged>(e =>
            {
                if (e.Setting == nameof(ScarlettSettingsData.SteamChatAccount)) ChatTurned(FriendService.Steam);
                else if (e.Setting == nameof(ScarlettSettingsData.EpicChatAccount)) ChatTurned(FriendService.Epic);
                else if (e.Setting == nameof(ScarlettSettingsData.XboxChatOff)) ChatTurned(FriendService.Xbox);
                else if (e.Setting == nameof(ScarlettSettingsData.SteamChatKeepStatus)) _chatFeed.SettingChanged(FriendService.Steam);
                // Steam's and Epic's messages are on the Experimental channel only: on Stable an open connection ends now.
                else if (e.Setting == nameof(ScarlettSettingsData.UpdateChannel))
                {
                    ChatTurned(FriendService.Steam, channel: true);
                    ChatTurned(FriendService.Epic, channel: true);
                    _ = EpicChat.TidyAsync(); // and Epic's signing key goes
                }
            }), "setting.changed (friends)");
            host.Lifetime.Defer(() => { _settle?.Stop(); EndChat(); chatFeed.SetShowing(false); }, "the Friends page's conversation");
        }

        public string Id => "friends";
        public FrameworkElement View => _view;
        public string? FocusId => _onMore ? "friends:more" : _onNotice ? "friends:notice" : _model.SelectedKey;

        public void Activate()
        {
            long t = FrameProbe.Stamp();
            if (!_feed.Loaded) _feed.RefreshSoon();
            Show();
            _ = _feed.RefreshAsync();
            _chatFeed.SetShowing(true);
            _chatFeed.Nudge();
            FrameProbe.AddWorkSince("friends:activate", t);
        }

        public void Deactivate()
        {
            EndChat();
            _chatFeed.SetShowing(false);
            if (_model.Held == null) return;
            _model.Held = null; // read: back in their own group the next time the page shows
            _changes++;
            _host.WarmSoon(this);
        }

        // ── The game's art ──────────────────────────────────────────────

        /// <summary>The picked friend's game, for the wash behind the page.</summary>
        public string? AmbientArt { get; private set; }

        /// <summary>The banner's picture is let go once a game (or anything else) takes the screen, and read again after.</summary>
        public void Present(bool browsing, bool launcher)
        {
            if (!launcher) DropBannerArt();
            else if (browsing) RestoreBannerArt();
        }

        // With the friends Scarlett already has: the lists themselves are only asked for when the tab is opened.
        // Times are left for Show, as they are out of date again by the time the tab is opened.
        public void Warm()
        {
            if (!IsBuilt()) Build();
        }

        // ── Built ahead in pieces ───────────────────────────────────────
        //
        // Building the page behind Home took 25–36 ms in the VM in one go (more with a long list, and several frames at
        // 7 W), and a press that came meanwhile waited for all of it. The shell's warm-up (WarmStep) builds it in pieces a
        // frame or so apart instead: whether it needs building (the friends' key), the frame (chips, the empty list, the
        // spotlight) put in the page, the list's lines a couple of ms at a time (each lot laid out in its own frame), and
        // last the spotlight and the selection. The page doesn't count as built (_builtKey) until the last piece, so a tab
        // shown partway is built in one go as it shows (Show), exactly as without the warm-up. The friends changing
        // (_changes) starts the pieces over; a build in one go overtakes them.

        private enum WarmPiece { Start, Key, Frame, Rows, Finish }

        // About this much of the UI thread for each lot of the list's lines.
        private const double WarmPieceMs = 2;

        private WarmPiece _warmNext;
        private int _changes, _warmFor;
        private string? _warmKey;
        private StackPanel? _warmList;
        private List<FriendLine>? _warmLines;
        private int _warmLine;

        public bool WarmStep()
        {
            if (_host.IsShowing(this))
            {
                _warmNext = WarmPiece.Start;
                return false;
            }
            if (_warmNext == WarmPiece.Start || _warmFor != _changes)
            {
                _warmFor = _changes;
                _warmNext = WarmPiece.Key;
            }
            long t = FrameProbe.Stamp();
            var piece = _warmNext;
            bool more;
            try { more = BuildPiece(); }
            catch (Exception ex)
            {
                DebugLogger.Log($"[CRASH/friends] {ex}");
                more = false;
            }
            if (!more)
            {
                _warmNext = WarmPiece.Start;
                _warmList = null;
                _warmLines = null;
            }
            FrameProbe.AddWorkSince("warm:friends:" + piece.ToString().ToLowerInvariant(), t);
            return more;
        }

        /// <summary>The next piece of the page built ahead (<see cref="_warmNext"/>). Returns whether there is more.</summary>
        private bool BuildPiece()
        {
            switch (_warmNext)
            {
                case WarmPiece.Key:
                    _warmKey = BuiltKey();
                    if (_warmKey == _builtKey && _spotlight != null) return false; // built from the friends as they are
                    _warmNext = WarmPiece.Frame;
                    return true;
                case WarmPiece.Frame:
                {
                    _model.Refresh();
                    _warmKey = BuiltKey(); // the refresh may have dropped a filter whose service is gone
                    _builtKey = null; // partway: showing the tab now builds it in one go
                    _warmList = NewFrame();
                    _warmLines = Lines();
                    _warmLine = 0;
                    _warmNext = WarmPiece.Rows;
                    return true;
                }
                case WarmPiece.Rows:
                {
                    long started = System.Diagnostics.Stopwatch.GetTimestamp();
                    var lines = _warmLines!;
                    while (_warmLine < lines.Count)
                    {
                        _warmList!.Children.Add(Line(lines[_warmLine++]));
                        if (System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds >= WarmPieceMs) break;
                    }
                    if (_warmLine >= lines.Count) _warmNext = WarmPiece.Finish;
                    return true;
                }
                case WarmPiece.Finish:
                    ShowSpotlight();
                    RefreshFocus();
                    _builtKey = _warmKey;
                    return false;
                default:
                    return false;
            }
        }

        /// <summary>
        /// The page up to date for showing. Rebuilding it (rows, avatars) cost 100+ ms at low power, so only when what it
        /// shows changed; times alone ("5 minutes ago" becoming "7 minutes ago", which made nearly every visit rebuild)
        /// change only the words of the lines that have them.
        /// </summary>
        private void Show()
        {
            if (!IsBuilt() && !SwapMessages()) { Build(); return; }
            _model.Refresh(); // the same friends in the same order (the key says so), with their latest times
            UpdateTimes();
            _settle?.Start(); // built ahead: the picked friend's art and messages were left for now
        }

        /// <summary>
        /// Only new messages differ from what was built, with every friend still in their place (one opened and read): those
        /// friends' rows are drawn again, not the page. False when more than that changed.
        /// </summary>
        private bool SwapMessages()
        {
            if (_builtKey == null || _spotlight == null || _restKey != RestKey()) return false;
            _model.Refresh();
            var people = _model.List;
            if (people.Count != _rows.Count || people.Count != _rowMessages.Count) return false;
            for (int i = 0; i < people.Count; i++)
            {
                if (MessageOf(people[i]) == _rowMessages[i]) continue;
                if (_rows[i].Parent is not StackPanel list) return false;
                int at = list.Children.IndexOf(_rows[i]);
                _thumbs.Remove(i);
                list.Children[at] = FriendRow(people[i], i);
                if (_ringRow == i) _ringRow = -1;
                if (_fillRow == i) _fillRow = -1;
            }
            _builtKey = BuiltKey();
            LoadThumbs(_model.Index);
            RefreshFocus();
            return true;
        }

        private string MessageOf(Person p) => _model.Peek(p) is { Unread: true } peek ? peek.MessageId ?? "new" : "";

        /// <summary>Built, and from the friends as they are now (all but their times).</summary>
        private bool IsBuilt() => _builtKey == BuiltKey() && _spotlight != null;

        /// <summary>
        /// What the page is built from: the friends and their order (FriendsViewModel.ContentKey, without times), and
        /// whether the friends have been asked for and any service answered (the spotlight's message when there are none).
        /// </summary>
        private string BuiltKey() => $"{FeedKey()}|{_model.ContentKey()}";

        private string RestKey() => $"{FeedKey()}|{_model.ContentKey(messages: false)}";

        // Only the states that the page says something about: a list kept from minutes ago looks like one just read.
        private string FeedKey() => $"{_feed.Loaded}|{_feed.AnyLinked}|{string.Join(",", _feed.States.Where(s =>
            s.Value is not (FriendServiceState.Listed or FriendServiceState.Kept or FriendServiceState.NoList)))}";

        /// <summary>Set the words of the time-bearing lines that read differently now, on the page as built.</summary>
        private void UpdateTimes()
        {
            var people = _model.List;
            for (int i = 0; i < _statuses.Count && i < people.Count; i++)
            {
                string text = RowLine(people[i]);
                if (text == _statuses[i].Text) continue;
                _statuses[i].View.Text = text;
                _statuses[i] = (_statuses[i].View, text);
            }
            if (_model.Selected is Person p) ShowStatus(p);
        }

        public bool HandleInput(PadButton button)
        {
            if (_chat is { Active: true } chat) return chat.HandleInput(button);
            if (_offer is { Active: true } offer) return offer.HandleInput(button);
            if (_nobodyButton is { } nobody && button == PadButton.A) { nobody.Press(); return true; }
            if (_drawn != null && _drawn.Input(_host, this, button)) return true;
            switch (button)
            {
                case PadButton.LT: if (_model.Run(FriendsViewModel.FilterPrevious)) Filtered(); return true;
                case PadButton.RT: if (_model.Run(FriendsViewModel.FilterNext)) Filtered(); return true;
                case PadButton.B: _host.GoHome(); return true;
                case PadButton.Up when _onMore: _onMore = false; break;
                case PadButton.Up when _onNotice: _host.Leave(button); return true;
                case PadButton.Up when _model.Run(FriendsViewModel.SelectPrevious): break;
                case PadButton.Up when _notice != null: _onNotice = true; break;
                case PadButton.Up: _host.Leave(button); return true;
                case PadButton.Down when _onMore: return true;
                case PadButton.Down when _onNotice: _onNotice = false; break;
                case PadButton.Down when _model.Run(FriendsViewModel.SelectNext): break;
                case PadButton.Down when _more != null && _model.List.Count > 0: _onMore = true; break;
                case PadButton.Down: return true;
                case PadButton.A when _onMore: OpenAccounts(); return true;
                case PadButton.A when _onNotice: PressNotice(); return true;
                case PadButton.X or PadButton.Y when !OnFriend: return true;
                case PadButton.A: _model.Run(FriendsViewModel.Play); return true;
                case PadButton.X: if (_model.Run(FriendsViewModel.Chat)) UiSound.Play(ElementSoundKind.Invoke); return true;
                case PadButton.Y: _model.Run(FriendsViewModel.Profile); return true;
                default: return false;
            }
            UiSound.Play(ElementSoundKind.Focus);
            ShowSpotlight();
            RefreshFocus();
            return true;
        }

        public void AddHints(List<(string Glyph, string Label)> hints)
        {
            if (_chat is { Active: true } chat) { chat.AddHints(hints, _shortHints); return; }
            if (_offer is { Active: true } offer) { offer.AddHints(hints, _shortHints); return; }
            if (_nobodyButton != null) hints.Add(("A", L10n.Get("Select")));
            else if (_onMore) hints.Add(("A", L10n.Get("FriendsOpenAccounts")));
            else if (_onNotice) hints.Add(("A", NoticeWords().Button));
            else if (_model.Selected is Person p)
            {
                if (p.ShownGame is string game) hints.Add(("A", _shortHints ? GameVerb(game) : GameLabel(game)));
                if (ChatLabel(p) is string label) hints.Add(("X", _shortHints ? L10n.Get("Chat") : label));
                hints.Add(("Y", L10n.Get("Profile")));
            }
            if (_model.FilterOptions().Count > 1) hints.Add(("LT RT", L10n.Get("Filter")));
            hints.Add(("B", L10n.Get("Home")));
        }

        /// <summary>"Play Hades" for an installed game, "Open Hades" otherwise.</summary>
        private string GameLabel(string game) => GameVerb(game) + " " + game;

        private string GameVerb(string game) => L10n.Get(_host.EntryForTitle(game)?.Installed == true ? "Play" : "Open");

        /// <summary>
        /// The selected row's ring (while the cursor is in the list) and fill, and the list following it. Called on every
        /// tab switch and cursor move, for every tab: the rows' look is set only on the rows whose look changes (one
        /// shared fill brush, new only with the theme's colour), and the list follows only while Friends is showing
        /// (showing it calls this again).
        /// </summary>
        public void RefreshFocus()
        {
            long t = FrameProbe.Stamp();
            bool showing = _host.IsShowing(this);
            bool focused = _host.HasFocus(this);
            int index = OnFriend ? _model.Index : -1;
            // While the conversation has the controller the row keeps its fill and the ring is in there.
            int ring = focused && !Chatting ? index : -1;
            var fillColor = Palette.LightAt(Theming.Opacity.Fill);
            bool newFill = _fill == null || fillColor != _fillColor;
            if (newFill)
            {
                _fill = new SolidColorBrush(fillColor);
                _fillColor = fillColor;
            }
            if (ring != _ringRow)
            {
                if (Row(_ringRow) is { } was) was.BorderBrush = NoRing;
                if (Row(ring) is { } now) now.BorderBrush = Palette.FocusRingBrush;
                _ringRow = ring;
            }
            if (index != _fillRow || newFill)
            {
                if (index != _fillRow && Row(_fillRow) is { } was) was.Background = null;
                if (Row(index) is { } now) now.Background = _fill;
                _fillRow = index;
            }
            if (_more is { } more)
            {
                more.BorderBrush = focused && _onMore ? Palette.FocusRingBrush : NoRing;
                more.Background = _onMore ? _fill : null;
            }
            if (_notice is { } notice)
            {
                notice.BorderBrush = focused && _onNotice ? Palette.FocusRingBrush : NoRing;
                notice.Background = _onNotice ? _fill : null;
            }
            if (_nobodyButton is { } nobody) nobody.Button.BorderBrush = focused ? Palette.FocusRingBrush : NoRing;
            _chat?.RefreshFocus();
            _offer?.RefreshFocus();
            if (showing && _rows.Count > 0 && _scroll is { } scroll)
            {
                if (scroll.ViewportHeight > 0) Follow(scroll);
                else if (_followOnLoad != scroll)
                {
                    _followOnLoad = scroll;
                    scroll.Loaded += (_, _) => Follow(scroll);
                }
            }
            _drawn?.ShowCursor(_host, this);
            if (showing) _host.UpdateFooter();
            FrameProbe.AddWorkSince("friends:focus", t);
        }

        private Border? Row(int index) => index >= 0 && index < _rows.Count ? _rows[index] : null;

        /// <summary>
        /// Rest while playing (ShellPage.Rest.cs), with the tab hidden: the rows and the panel's friend go, and with them
        /// the friends' pictures and the games' art. The page is built again ahead (WarmSoon), or as it next shows. An open
        /// conversation is left as it is; one with something not sent yet is put aside, as for another friend.
        /// </summary>
        internal void ReleaseArt()
        {
            if (_spotlight == null || _list == null || _banner == null || _body == null || _host.IsShowing(this) || Chatting) return;
            _changes++; // a build ahead under way starts over
            _builtKey = null;
            _thumbs.Clear();
            _rows.Clear();
            _statuses.Clear();
            _rowMessages.Clear();
            _more = _notice = null;
            _ringRow = _fillRow = -1;
            _scroll = null;
            _list.Children.Clear();
            PutChatAside();
            _settle?.Stop();
            _bodyFor = _shownPerson = _statusText = _artFor = null;
            _status = null;
            _bannerArt = null;
            _playLabel = _chatLabel = null;
            _shade = null;
            _banner.Children.Clear();
            _body.Children.Clear();
            _host.WarmSoon(this);
        }

        /// <summary>Keep the selected friend about a third of the way down the list, and load the game pictures around them.</summary>
        private void Follow(ScrollViewer scroll)
        {
            if (scroll != _scroll || _model.Index >= _rows.Count || scroll.Content is not UIElement list || scroll.ViewportHeight <= 0) return;
            LoadThumbs(_model.Index);
            var row = _onMore && _more != null ? _more : _onNotice && _notice != null ? _notice : _rows[_model.Index];
            double y = row.TransformToVisual(list).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
            scroll.ChangeView(null, Math.Max(0, y - scroll.ViewportHeight * 0.35), null, false);
        }

        private void Filtered()
        {
            _onMore = _onNotice = false;
            Build();
            UiSound.Play(ElementSoundKind.MoveNext);
        }

        // ── Page ────────────────────────────────────────────────────────

        private void Build()
        {
            _warmNext = WarmPiece.Start; // overtakes a build ahead under way
            _model.Refresh();
            var list = NewFrame();
            foreach (var line in Lines()) list.Children.Add(Line(line));

            ShowSpotlight();
            RefreshFocus();
            _builtKey = BuiltKey();
        }

        /// <summary>
        /// The page's frame for a build: the parts arranged the first time (<see cref="Arrange"/>), the filter chips filled
        /// again, and a new, empty list in the list's part (the caller fills it, see <see cref="Lines"/>). The rows of the
        /// build before are let go.
        /// </summary>
        private StackPanel NewFrame()
        {
            if (_spotlight == null) Arrange();

            _filters!.Children.Clear();
            if (_feed.People.Count > 0) FilterChips(_filters);

            ShowTitle();
            ShowNobody();
            _more = _notice = null;
            if (_feed.SignedOut.Count == 0) _onMore = false;
            if (FriendsStatus.Notice(_feed.States) == null) _onNotice = false;
            _thumbs.Clear();
            _rows.Clear();
            _statuses.Clear();
            _rowMessages.Clear();
            _restKey = RestKey();
            _ringRow = _fillRow = -1; // the new rows have neither
            var list = new StackPanel { Spacing = 2, Padding = new Thickness(8, 4, 8, 12) };
            _scroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollMode = ScrollMode.Enabled };
            var scroll = _scroll;
            scroll.ViewChanged += (_, e) =>
            {
                // Scrolled by touch: the pictures of the rows in view. The rows are near enough the same height for a guess.
                if (!e.IsIntermediate && _rows.Count > 0 && scroll.ExtentHeight > 0)
                    LoadThumbs((int)((scroll.VerticalOffset + scroll.ViewportHeight / 2) / scroll.ExtentHeight * _rows.Count));
            };
            _list!.Children.Clear();
            _list.Children.Add(_scroll);
            return list;
        }

        /// <summary>A line of the list: a group's header (its title, green for new messages), a friend's row, or the offer to sign in to more services.</summary>
        private readonly record struct FriendLine(string Header, bool Green, Person? Person, bool More = false, bool Notice = false);

        /// <summary>The list's lines in order: each group's header and its friends, then the services that aren't signed in to.</summary>
        private List<FriendLine> Lines()
        {
            var lines = new List<FriendLine>();
            // First, not after everyone else: a service's friends that are missing look like friends that are gone.
            if (_model.List.Count > 0 && FriendsStatus.Notice(_feed.States) != null) lines.Add(new FriendLine("", false, null, Notice: true));
            foreach (var (section, people) in _model.Sections)
            {
                string title = L10n.Get(section switch
                {
                    FriendSection.NewMessages => "NewMessages",
                    FriendSection.Playing => "PlayingNow",
                    FriendSection.Online => "Online",
                    FriendSection.Offline => "Offline",
                    _ => "StatusUnknown",
                });
                lines.Add(new FriendLine($"{title} · {people.Count}", section == FriendSection.NewMessages, null));
                foreach (var p in people) lines.Add(new FriendLine("", false, p));
            }
            if (lines.Count > 0 && _model.Filter == null)
                foreach (var service in FriendsStatus.With(_feed.States, FriendServiceState.Empty)) lines.Add(new FriendLine(L10n.Format("FriendsNoneOn", service), false, null));
            if (lines.Count > 0 && _feed.SignedOut.Count > 0) lines.Add(new FriendLine("", false, null, More: true));
            return lines;
        }

        /// <summary>A line's view: the header's words, the friend's row (which <see cref="_rows"/> takes in), or the offer to sign in.</summary>
        private FrameworkElement Line(FriendLine line) => line.Person is { } p ? FriendRow(p, _rows.Count) : line.More ? MoreRow() : line.Notice ? NoticeRow() : new TextBlock
        {
            Text = line.Header, FontSize = TypeRamp.Label, FontWeight = TypeRamp.SemiBold, Margin = new Thickness(10, 10, 0, 4),
            Foreground = line.Green ? Palette.AccentBrush : new SolidColorBrush(Palette.TextSecondary),
        };

        /// <summary>"Friends", with how many are playing and online beside it.</summary>
        private void ShowTitle()
        {
            int playing = _model.Playing.Count, online = _model.Online.Count;
            var counts = new List<string>();
            if (playing > 0) counts.Add(L10n.Format("FriendsPlayingCount", playing));
            if (online > 0) counts.Add(L10n.Format("FriendsOnlineCount", online));
            _title!.Text = string.Join(" · ", counts);
        }

        /// <summary>
        /// Makes the parts and moves them where the tab's layout puts them in the view, once, the first time the page
        /// is built (nothing is made before then, as before). Logged as "[Layout] friends: … ms"; the resolve was done
        /// when the tab was made, so it shows as 0.
        /// </summary>
        private void Arrange()
        {
            _titleRow = new Grid { ColumnSpacing = 12 };
            _titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _titleRow.ColumnDefinitions.Add(new ColumnDefinition());
            _titleRow.Children.Add(new TextBlock { Text = L10n.Get("Friends"), FontSize = TypeRamp.TitleLarge, FontWeight = TypeRamp.Bold, VerticalAlignment = VerticalAlignment.Center });
            _title = new TextBlock { FontSize = TypeRamp.Body, Foreground = new SolidColorBrush(Palette.TextSecondary), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(_title, 1);
            _titleRow.Children.Add(_title);
            _filters = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            _list = new Grid { CornerRadius = Theming.Shape.CornerXXL, Background = new SolidColorBrush(Palette.LightAt(Theming.Opacity.Subtle)) };
            _spotlight = MakeSpotlight();
            var drawn = SurfaceArrangement.Draw(FriendsLayout.Surface, _layout, FriendsLayout.LastResort, _view,
                new SurfaceBinding
                {
                    Model = _model,
                    Items = Items,
                    Parts = new Dictionary<string, FrameworkElement>
                    {
                        [FriendsLayout.Title] = _titleRow, [FriendsLayout.Filters] = _filters, [FriendsLayout.List] = _list, [FriendsLayout.Spotlight] = _spotlight,
                    },
                    Dispatcher = _view.DispatcherQueue,
                });
            _drawn = DrawnRegions.Of(drawn);
            // Over the page whatever its layout, in every row and column it may have.
            _nobody = new Grid { Visibility = Visibility.Collapsed };
            Grid.SetRowSpan(_nobody, 20);
            Grid.SetColumnSpan(_nobody, 20);
            _view.Children.Add(_nobody);
        }

        /// <summary>A friend's row at a place in the list: a new one at its end, or in place of the one there.</summary>
        private Border FriendRow(Person p, int index)
        {
            var peek = _model.Peek(p) is { Unread: true } unread ? unread : null;
            var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(8, 5, 8, 5), MinHeight = 46 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(Avatar(p, 34));
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = p.Name, FontSize = TypeRamp.Body, FontWeight = TypeRamp.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            string statusText = RowLine(p);
            var status = new TextBlock
            {
                Text = statusText, FontSize = TypeRamp.Label, FontWeight = peek != null ? TypeRamp.SemiBold : TypeRamp.Regular, TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = new SolidColorBrush(peek != null ? Palette.Text : Palette.TextSecondary),
            };
            text.Children.Add(status);
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            if (peek == null && p.ShownGame is string game)
            {
                // The game's picture comes in once the row is near the cursor or in view; until then, and for a game nobody
                // has art of, there is only the space.
                var tile = new Border { Width = 50, Height = 28, CornerRadius = Theming.Shape.CornerSmall, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(tile, 2);
                row.Children.Add(tile);
                _thumbs[index] = (tile, game);
            }
            var end = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            end.Children.Add(new TextBlock
            {
                Text = peek != null ? ChatView.When(peek.At) : p.ServiceName, FontSize = TypeRamp.Caption, Foreground = new SolidColorBrush(Palette.TextTertiary),
                VerticalAlignment = VerticalAlignment.Center,
            });
            if (peek != null) end.Children.Add(new Ellipse { Width = 10, Height = 10, Fill = Palette.AccentBrush, VerticalAlignment = VerticalAlignment.Center });
            Grid.SetColumn(end, 3);
            row.Children.Add(end);
            var view = new Border { CornerRadius = Theming.Shape.CornerLarge, BorderThickness = Theming.Shape.FocusRingThickness, BorderBrush = NoRing, Child = row, Tag = p };
            view.Tapped += (_, _) =>
            {
                EndChat();
                _onMore = _onNotice = false;
                // Leaving the conversation may have moved the rows (a message that came in it unread).
                int now = _model.List.ToList().FindIndex(f => f.Key == p.Key);
                if (now >= 0) _model.Run(FriendsViewModel.SelectAt, now);
                ShowSpotlight();
                RefreshFocus();
            };
            if (index < _rows.Count)
            {
                _rows[index] = view;
                _statuses[index] = (status, statusText);
                _rowMessages[index] = MessageOf(p);
            }
            else
            {
                _rows.Add(view);
                _statuses.Add((status, statusText));
                _rowMessages.Add(MessageOf(p));
            }
            return view;
        }

        /// <summary>What the line over the list says, what it means, and what A does there.</summary>
        private (string Title, string Short, string Body, string Button) NoticeWords()
        {
            if (FriendsStatus.Notice(_feed.States) is not var (state, services)) return ("", "", "", "");
            string names = string.Join(", ", services);
            return state == FriendServiceState.SignInLost
                ? (L10n.Format("FriendsSignInAgain", names), L10n.Get("FriendsSignInEnded"), L10n.Format("FriendsSignInAgainBody", names), L10n.Get("FriendsOpenAccounts"))
                : (L10n.Format("FriendsNotRead", names), L10n.Get("FriendsTryingAgain"), L10n.Get("FriendsNotReadBody"), L10n.Get("TryAgain"));
        }

        /// <summary>Settings → Accounts, on the row of the service to sign in to when there is only one.</summary>
        private void OpenAccounts() => _host.OpenAccounts(_model.SignInTo ?? (_feed.CanSignIn.Count == 1 ? _feed.CanSignIn[0] : null));

        private void PressNotice()
        {
            UiSound.Play(ElementSoundKind.Invoke);
            // The service the notice names, whichever others could be signed in to as well.
            if (FriendsStatus.Notice(_feed.States) is (FriendServiceState.SignInLost, var services)) _host.OpenAccounts(services[0]);
            else TryAgain();
        }

        /// <summary>The list's first line while a service's friends are missing: its sign-in ended, or its list couldn't be read.</summary>
        private Border NoticeRow()
        {
            var words = NoticeWords();
            _notice = OfferRow("\uE7BA", words.Title, words.Short); // Warning
            _notice.Margin = new Thickness(0, 6, 0, 0);
            _notice.Tapped += (_, _) => PressNotice();
            return _notice;
        }

        /// <summary>The list's last line while a service isn't signed in to: "Find more friends", and which.</summary>
        private Border MoreRow()
        {
            _more = OfferRow("\uE710", L10n.Get("FriendsMore"), L10n.Format("FriendsNotSignedIn", string.Join(", ", _feed.SignedOut)));
            _more.Margin = new Thickness(0, 10, 0, 0);
            _more.Tapped += (_, _) => OpenAccounts();
            return _more;
        }

        /// <summary>A line of the list that isn't a friend: something to do, drawn like a friend's row.</summary>
        private static Border OfferRow(string glyph, string title, string detail)
        {
            var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(8, 5, 8, 5), MinHeight = 46 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            var plus = new Grid { Width = 34, Height = 34 };
            plus.Children.Add(new Ellipse { Fill = new SolidColorBrush(Palette.LightAt(Theming.Opacity.Fill)) });
            plus.Children.Add(new FontIcon { Glyph = glyph, FontSize = TypeRamp.Body });
            row.Children.Add(plus);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = title, FontSize = TypeRamp.Body, FontWeight = TypeRamp.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(new TextBlock
            {
                Text = detail, FontSize = TypeRamp.Label,
                Foreground = new SolidColorBrush(Palette.TextSecondary), TextTrimming = TextTrimming.CharacterEllipsis,
            });
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            return new Border
            {
                CornerRadius = Theming.Shape.CornerLarge, BorderThickness = Theming.Shape.FocusRingThickness, BorderBrush = NoRing, Child = row,
                Background = new SolidColorBrush(Colors.Transparent),
            };
        }

        /// <summary>The pictures of the games beside the rows from a little before <paramref name="around"/> to a screen after it.</summary>
        private void LoadThumbs(int around)
        {
            if (_thumbs.Count == 0) return;
            foreach (int index in _thumbs.Keys.Where(i => i >= around - 10 && i <= around + 12).ToList())
            {
                var (tile, game) = _thumbs[index];
                _thumbs.Remove(index);
                _ = LoadThumbAsync(tile, game);
            }
        }

        private static async Task LoadThumbAsync(Border tile, string game)
        {
            try
            {
                var path = await Task.Run(() => ArtworkService.StoreArtAsync(null, game, ArtKind.Landscape, $"store_u_{UnifiedStore.Key(game)}_wide"));
                if (path == null) return;
                tile.Background = new ImageBrush { ImageSource = new BitmapImage { DecodePixelWidth = 100, UriSource = new Uri(path) }, Stretch = Stretch.UniformToFill };
            }
            catch (Exception ex) { DebugLogger.Log($"[Friends] a game's picture didn't load: {ex.GetType().Name}"); }
        }

        /// <summary>A row's second line: the new message, or what they are doing.</summary>
        private string RowLine(Person p) => _model.Peek(p) is { Unread: true } peek
            ? peek.Text is { Length: > 0 } text ? ChatText.Preview(text) : L10n.Get("ChatNewMessage") : StatusLine(p);

        /// <summary>A friend's fields (<c>friends.people</c> and the groups, <c>friends.selected</c>) for a layout's templates, in the tab's own words.</summary>
        public static readonly IItemProjection Items = new FriendProjection(StatusLine);

        private static string StatusLine(Person p)
        {
            if (p.Game != null) return L10n.Format("Playing0", p.Game);
            if (p.Online) return L10n.Get("Online");
            if (p.LastGame != null) return p.LastSeen is DateTimeOffset s ? $"{p.LastGame} · {RelativeTime.AgoLower(s)}" : L10n.Format("LastPlayed0", p.LastGame);
            return p.LastSeen is DateTimeOffset seen ? L10n.Format("LastOnline0", RelativeTime.AgoLower(seen)) : L10n.Get(p.StatusKnown ? "Offline" : "StatusUnknown");
        }

        /// <summary>LT, a chip per filter with how many friends it shows, and RT, into the chips' part.</summary>
        private void FilterChips(StackPanel chips)
        {
            chips.Children.Add(PadPanel.Glyph("LT"));
            foreach (var (filter, count) in _model.FilterOptions())
            {
                bool on = filter == _model.Filter;
                bool signIn = filter != null && count == 0; // not signed in to: says so at a glance, and offers it when picked
                var chip = new Border
                {
                    CornerRadius = Theming.Shape.CornerXXL, Padding = new Thickness(14, 5, 14, 6),
                    Background = new SolidColorBrush(on ? Palette.Selection : Palette.LightAt(Theming.Opacity.Fill)),
                    Child = new TextBlock
                    {
                        Text = signIn ? L10n.Format("FriendsSignInChip", filter!) : filter is FriendService s ? $"{s} {count}" : L10n.Format("All0", count),
                        FontSize = TypeRamp.BodySmall, FontWeight = on ? TypeRamp.SemiBold : TypeRamp.Regular,
                        Foreground = new SolidColorBrush(on ? Palette.TextOnLight : Palette.TextSecondary),
                    },
                };
                if (signIn && !on)
                {
                    // An outline rather than a fill: a way in, not a list.
                    chip.Background = new SolidColorBrush(Colors.Transparent);
                    chip.BorderBrush = new SolidColorBrush(Palette.LightAt(Theming.Opacity.Strong));
                    chip.BorderThickness = new Thickness(1);
                }
                if (LiquidGlass.Enabled)
                {
                    // The label sets the width. Only the measured height should determine the end caps.
                    chip.VerticalAlignment = VerticalAlignment.Center;
                    chip.MinHeight = 32;
                    chip.CornerRadius = Theming.Shape.PillCorner(32);
                    if (chip.Child is TextBlock label) label.VerticalAlignment = VerticalAlignment.Center;
                    chip.SizeChanged += static (sender, args) =>
                    {
                        var border = (Border)sender;
                        var size = args.NewSize;
                        double diameter = Math.Min(size.Width, size.Height);
                        if (diameter > 0 && border.CornerRadius.TopLeft != diameter / 2)
                            border.CornerRadius = Theming.Shape.PillCorner(diameter);
                    };
                }
                chip.Tapped += (_, _) => { if (_model.Run(FriendsViewModel.FilterSet, filter)) Filtered(); };
                chips.Children.Add(chip);
            }
            chips.Children.Add(PadPanel.Glyph("RT"));
        }

        /// <summary>The colour behind a friend's initial, always the same for them.</summary>
        private static Windows.UI.Color ColourOf(Person p)
        {
            int hash = 0;
            foreach (char c in p.Key) hash = unchecked(hash * 31 + c);
            return Palette.Avatars[(hash & int.MaxValue) % Palette.Avatars.Length];
        }

        /// <summary>The friend's picture over a coloured initial (shown while it loads, or when there's no picture), and whether they are online where that is known.</summary>
        private static Grid Avatar(Person p, double size)
        {
            var face = new Grid { Width = size, Height = size };
            face.Children.Add(new Ellipse { Fill = new SolidColorBrush(ColourOf(p)) });
            var initial = p.Name.FirstOrDefault(char.IsLetterOrDigit);
            face.Children.Add(new TextBlock
            {
                Text = initial == default ? "?" : char.ToUpperInvariant(initial).ToString(), FontSize = size * 0.38, FontWeight = TypeRamp.Bold,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            });
            if (p.Avatar is string url && Uri.TryCreate(url, UriKind.Absolute, out var uri))
                face.Children.Add(new Ellipse
                {
                    Fill = new ImageBrush { ImageSource = new BitmapImage(uri) { DecodePixelWidth = (int)(size * 2) }, Stretch = Stretch.UniformToFill },
                });
            if (p.StatusKnown)
            {
                double dot = Math.Max(11, size * 0.22);
                face.Children.Add(new Ellipse
                {
                    Width = dot, Height = dot, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(0, 0, -1, -1), Fill = p.Online ? Palette.AccentBrush : new SolidColorBrush(Palette.TextDim),
                    Stroke = new SolidColorBrush(Palette.TextOnLight), StrokeThickness = size < 60 ? 2 : 3,
                });
            }
            return face;
        }
    }
}
