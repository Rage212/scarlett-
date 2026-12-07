using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Library;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.UI;

namespace Scarlett.Pages
{
    // The Friends page: Steam, Epic and Xbox friends in one list, grouped into playing, online and offline, with the
    // selected friend's current or last game filling the right side. Offline friends with a known last game come
    // first, so the page opens on a game even when nobody is online. LT/RT filters by service.
    public sealed partial class ShellPage
    {
        private enum FriendService { Steam, Epic, Xbox }

        private sealed record Person(FriendService Service, string Id, string Name, string? Avatar, bool Online,
            string? Game, string? LastGame, DateTimeOffset? LastSeen)
        {
            public string Key => Service.ToString().ToLowerInvariant() + ":" + Id;
            public string ServiceName => Service.ToString();
            public string? ShownGame => Game ?? LastGame;
            public string ProfileUrl => Service switch
            {
                FriendService.Steam => $"https://steamcommunity.com/profiles/{Id}/",
                FriendService.Epic => $"https://store.epicgames.com/u/{Id}",
                _ => $"https://www.xbox.com/play/user/{Uri.EscapeDataString(Name)}",
            };
        }

        private static readonly TimeSpan FriendActivityWindow = TimeSpan.FromHours(24);
        private static readonly TimeSpan RecentWindow = TimeSpan.FromDays(30);
        private static readonly string FriendsPlayedFile = System.IO.Path.Combine(ApplicationData.Current.LocalFolder.Path, "friends-played.json");
        private static readonly string FriendsSeenFile = System.IO.Path.Combine(ApplicationData.Current.LocalFolder.Path, "friends-seen.json");

        private List<Person> _people = new();
        private List<FriendPlay>? _played;
        private Dictionary<string, long>? _seen;
        private bool _steamLinked, _epicLinked, _xboxLinked;
        private DateTimeOffset _nextFriendsRefresh;
        private bool _refreshingFriends;
        private bool _friendsLoaded;

        private DateTimeOffset _nextSteamSession, _nextSteamRecent;
        private readonly Dictionary<string, (string Game, DateTimeOffset? When)> _steamRecent = new();

        // Page state
        private FriendService? _frFilter;
        private int _frIndex;
        private string? _frSelectedKey;
        private List<Person> _frList = new();
        private readonly List<Border> _frRows = new();
        private ScrollViewer? _frScroll;
        private Grid? _frSpotlight;

        private async Task RefreshFriendsAsync()
        {
            var now = DateTimeOffset.UtcNow;
            if (_refreshingFriends || now < _nextFriendsRefresh) return;
            _refreshingFriends = true;
            _nextFriendsRefresh = now.AddMinutes(2);
            try
            {
                LoadFriendHistory();
                string? user = SettingsStore.Data.LinkedSteamId ?? SteamCommunity.LocalUserId();
                var steamTask = user == null ? Task.FromResult<IReadOnlyList<SteamCommunity.Friend>?>(null) : SafeAsync(SteamCommunity.FriendsAsync(user), "Steam");
                var epicTask = SafeAsync(EpicFriends.FriendsAsync(), "Epic");
                var xboxTask = SafeAsync(XboxFriends.FriendsAsync(), "Xbox");
                var steam = await steamTask;
                if (steam != null) await RefreshSteamRecentAsync(steam);
                var epic = await epicTask;
                var xbox = await xboxTask;
                _steamLinked = steam != null;
                _epicLinked = epic != null;
                _xboxLinked = xbox != null;

                var people = new List<Person>();
                if (steam != null)
                    people.AddRange(steam.Select(f => _steamRecent.TryGetValue(f.Id, out var recent)
                        ? new Person(FriendService.Steam, f.Id, f.Name, f.Avatar, f.Online, f.Game, recent.Game, recent.When)
                        : new Person(FriendService.Steam, f.Id, f.Name, f.Avatar, f.Online, f.Game, null, null)));
                if (epic != null)
                    // Epic doesn't say who's online or what they play, only when they were last online.
                    people.AddRange(epic.Select(f => new Person(FriendService.Epic, f.Id, f.Name, null, false, null, null, f.LastOnline)));
                if (xbox != null)
                    people.AddRange(xbox.Select(f => new Person(FriendService.Xbox, f.Xuid, f.Gamertag, f.Picture, f.Online, f.Playing, f.LastGame, f.LastSeen)));

                // Remember who was online and what they played, for friends whose service doesn't keep that.
                long stamp = now.ToUnixTimeSeconds();
                foreach (var p in people.Where(p => p.Online)) _seen![p.Key] = stamp;
                foreach (var p in people.Where(p => p.Game != null))
                {
                    var key = UnifiedStore.Key(p.Game!);
                    var entry = _played!.FirstOrDefault(e => e.Friend == p.Key && UnifiedStore.Key(e.Game) == key);
                    if (entry == null) _played!.Add(entry = new FriendPlay { Friend = p.Key, Game = p.Game! });
                    entry.Name = p.Name;
                    entry.Avatar = p.Avatar;
                    entry.At = stamp;
                }
                long cutoff = now.Subtract(RecentWindow).ToUnixTimeSeconds();
                _played!.RemoveAll(e => e.At < cutoff);
                SaveFriendHistory();

                _people = people.Select(p =>
                {
                    if (p.Online) return p;
                    var seen = p.LastSeen ?? (_seen!.TryGetValue(p.Key, out var s) ? DateTimeOffset.FromUnixTimeSeconds(s) : null);
                    var last = p.LastGame ?? _played!.Where(e => e.Friend == p.Key).OrderByDescending(e => e.At).FirstOrDefault()?.Game;
                    return p with { LastSeen = seen, LastGame = last };
                }).ToList();
                _friendsLoaded = true;
            }
            catch (Exception ex) { DebugLogger.Log($"[Friends] refresh failed: {ex.GetType().Name}"); }
            finally { _refreshingFriends = false; }
            if (_tab == Tab.Home) UpdateHeroMeta();
            if (_tab == Tab.Friends) BuildFriendsPage();
        }

        /// <summary>
        /// Each Steam friend's most recent game from their profile, every 30 minutes. Uses the steamcommunity.com
        /// sign-in left in Scarlett's browser by the Steam link: Steam shows friends' games to friends only by default.
        /// </summary>
        private async Task RefreshSteamRecentAsync(IReadOnlyList<SteamCommunity.Friend> friends)
        {
            var now = DateTimeOffset.UtcNow;
            if (now >= _nextSteamSession && SettingsStore.Data.LinkedSteamId != null)
            {
                _nextSteamSession = now.AddHours(6);
                await LoadSteamSessionAsync();
            }
            if (now < _nextSteamRecent) return;
            _nextSteamRecent = now.AddMinutes(30);
            int found = 0;
            foreach (var friend in friends)
            {
                try
                {
                    if (await SteamCommunity.RecentGameAsync(friend.Id) is { } recent) { _steamRecent[friend.Id] = recent; found++; }
                }
                catch (Exception ex) { DebugLogger.Log($"[Friends] Steam profile read failed: {ex.GetType().Name}"); }
            }
            DebugLogger.Log($"[Friends] Steam recent games: {found} of {friends.Count} (signed in: {SteamCommunity.HasSession})");
        }

        /// <summary>
        /// Reads Steam's sign-in from Scarlett's browser. With renew, first loads steamcommunity.com pages in it, so Steam
        /// renews an expired sign-in (its renewal cookie lives in that browser), and returns /chat/clientjstoken's token.
        /// </summary>
        private async Task<string?> LoadSteamSessionAsync(bool renew = false)
        {
            string? chatToken = null;
            var web = new WebView2 { Width = 1, Height = 1, Opacity = 0, IsHitTestVisible = false };
            try
            {
                Root.Children.Add(web);
                await web.EnsureCoreWebView2Async();
                if (renew) chatToken = await RenewSteamSignInAsync(web.CoreWebView2);
                var cookies = await web.CoreWebView2.CookieManager.GetCookiesAsync("https://steamcommunity.com");
                SteamCommunity.UseSession(cookies.Select(c => new System.Net.Cookie(c.Name, c.Value, c.Path, c.Domain) { Secure = c.IsSecure, HttpOnly = c.IsHttpOnly }));
                DebugLogger.Log($"[Friends] Steam session: {cookies.Count} cookies, signed in: {SteamCommunity.HasSession}");
                _ = RefreshSteamOwnedWithSessionAsync();
                if (!renew) Services.Downloads.SteamRemoteProbe.RunIfAsked();
            }
            catch (Exception ex) { DebugLogger.Log($"[Friends] Steam session unavailable: {ex.GetType().Name} {ex.Message}"); }
            finally
            {
                Root.Children.Remove(web);
                web.Close();
            }
            return chatToken;
        }

        /// <summary>For SteamCommunity.RenewSession: renew Steam's sign-in in Scarlett's browser, on the UI thread.</summary>
        private Task<string?> RenewSteamSessionAsync()
        {
            if (SettingsStore.Data.LinkedSteamId == null) return Task.FromResult<string?>(null);
            var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!DispatcherQueue.TryEnqueue(async () =>
                {
                    try { done.TrySetResult(await LoadSteamSessionAsync(renew: true)); }
                    catch (Exception ex) { done.TrySetException(ex); }
                }))
                done.TrySetResult(null);
            return done.Task;
        }

        /// <summary>The chat token endpoint first (light); if that isn't signed in, a real page (Steam renews there), then again.</summary>
        private static async Task<string?> RenewSteamSignInAsync(Microsoft.Web.WebView2.Core.CoreWebView2 web)
        {
            const string chat = "https://steamcommunity.com/chat/clientjstoken";
            if (await SteamChatTokenAsync(web, chat) is string token) return token;
            await NavigateQuietlyAsync(web, "https://steamcommunity.com/my/");
            return await SteamChatTokenAsync(web, chat);
        }

        private static async Task<string?> SteamChatTokenAsync(Microsoft.Web.WebView2.Core.CoreWebView2 web, string url)
        {
            if (!await NavigateQuietlyAsync(web, url)) return null;
            try
            {
                var script = await web.ExecuteScriptAsync("document.body ? document.body.innerText : ''");
                using var doc = JsonDocument.Parse(script);
                var (loggedIn, _, token) = SteamWebToken.ParseClientJsToken(doc.RootElement.ValueKind == JsonValueKind.String ? doc.RootElement.GetString() : null);
                DebugLogger.Log($"[Steam] chat token page: signed in {loggedIn}, token {SteamWebToken.Describe(token, DateTimeOffset.UtcNow)}");
                return SteamWebToken.Usable(token, DateTimeOffset.UtcNow) ? token : null;
            }
            catch (Exception ex) { DebugLogger.Log($"[Steam] chat token page unreadable: {ex.GetType().Name}"); return null; }
        }

        /// <summary>Navigate and wait for it to finish, at most 15 s. Logs the address without its query.</summary>
        private static async Task<bool> NavigateQuietlyAsync(Microsoft.Web.WebView2.Core.CoreWebView2 web, string url)
        {
            var finished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void Done(Microsoft.Web.WebView2.Core.CoreWebView2 sender, Microsoft.Web.WebView2.Core.CoreWebView2NavigationCompletedEventArgs e) => finished.TrySetResult(e.IsSuccess);
            web.NavigationCompleted += Done;
            try
            {
                web.Navigate(url);
                bool inTime = await Task.WhenAny(finished.Task, Task.Delay(TimeSpan.FromSeconds(15))) == finished.Task;
                bool ok = inTime && finished.Task.Result;
                DebugLogger.Log($"[Steam] renewing the sign-in: {new Uri(url).GetLeftPart(UriPartial.Path)} {(inTime ? ok ? "loaded" : "failed" : "timed out")}");
                return ok;
            }
            finally { web.NavigationCompleted -= Done; }
        }

        private static async Task<T?> SafeAsync<T>(Task<T?> task, string service) where T : class
        {
            try { return await task; }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Friends] {service} friends failed: {ex.GetType().Name} {ex.Message}");
                return null;
            }
        }

        private void LoadFriendHistory()
        {
            if (_played != null) return;
            _played = new();
            _seen = new();
            try
            {
                if (File.Exists(FriendsPlayedFile))
                    _played = JsonSerializer.Deserialize(File.ReadAllText(FriendsPlayedFile), ScarlettJsonContext.Default.ListFriendPlay) ?? new();
                if (File.Exists(FriendsSeenFile))
                    _seen = JsonSerializer.Deserialize(File.ReadAllText(FriendsSeenFile), ScarlettJsonContext.Default.DictionaryStringInt64) ?? new();
            }
            catch (Exception ex) { DebugLogger.Log($"[Friends] history unreadable: {ex.GetType().Name}"); }
        }

        private void SaveFriendHistory()
        {
            try
            {
                File.WriteAllText(FriendsPlayedFile, JsonSerializer.Serialize(_played!, ScarlettJsonContext.Default.ListFriendPlay));
                File.WriteAllText(FriendsSeenFile, JsonSerializer.Serialize(_seen!, ScarlettJsonContext.Default.DictionaryStringInt64));
            }
            catch (Exception ex) { DebugLogger.Log($"[Friends] history not saved: {ex.GetType().Name}"); }
        }

        /// <summary>Home's hero line: "Kestrel is playing on Steam" / "Kestrel played recently on Xbox".</summary>
        private string? FriendActivity(string title)
        {
            string key = UnifiedStore.Key(title);
            var current = _people.FirstOrDefault(p => p.Game != null && UnifiedStore.Key(p.Game) == key);
            if (current != null) return L10n.Format("0IsPlayingOn1", current.Name, current.ServiceName);
            var cutoff = DateTimeOffset.UtcNow - FriendActivityWindow;
            var recent = _people.Where(p => p.LastGame != null && UnifiedStore.Key(p.LastGame) == key && p.LastSeen >= cutoff)
                .OrderByDescending(p => p.LastSeen).FirstOrDefault();
            return recent == null ? null : L10n.Format("0PlayedRecentlyOn1", recent.Name, recent.ServiceName);
        }

        // ── Page ────────────────────────────────────────────────────────

        private void ShowFriendsPage()
        {
            if (!_friendsLoaded) _nextFriendsRefresh = DateTimeOffset.MinValue;
            // Rebuilding the page (rows, avatars) on every visit cost 100+ ms at low power: only when what it shows changed.
            if (_frBuiltKey != FriendsPageKey() || FriendsView.Children.Count == 0) BuildFriendsPage();
            _ = RefreshFriendsAsync();
        }

        private string? _frBuiltKey;

        /// <summary>Everything the page shows, to the minute (it says "5 minutes ago").</summary>
        private string FriendsPageKey() =>
            $"{_frFilter}|{DateTime.UtcNow.Ticks / TimeSpan.TicksPerMinute}|{_people.Count}|{string.Join("\n", _people)}";

        private IEnumerable<Person> FilteredPeople => _frFilter is FriendService s ? _people.Where(p => p.Service == s) : _people;

        private void BuildFriendsPage()
        {
            var people = FilteredPeople.ToList();
            var byName = StringComparer.CurrentCultureIgnoreCase;
            var playing = people.Where(p => p.Game != null).OrderBy(p => p.Name, byName).ToList();
            var online = people.Where(p => p.Online && p.Game == null).OrderBy(p => p.Name, byName).ToList();
            // Offline: friends with a known last game first (most recent first), then the rest by when they were last seen.
            var offline = people.Where(p => !p.Online)
                .OrderBy(p => p.LastGame == null)
                .ThenByDescending(p => p.LastSeen ?? DateTimeOffset.MinValue)
                .ThenBy(p => p.Name, byName).ToList();
            _frList = playing.Concat(online).Concat(offline).ToList();

            bool retro = SettingsStore.Data.BladesLayout;
            var root = new Grid { ColumnSpacing = retro ? 12 : 28 };
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = retro ? new GridLength(1.05, GridUnitType.Star) : new GridLength(430) });
            root.ColumnDefinitions.Add(new ColumnDefinition());

            var left = new Grid { RowSpacing = 12 };
            left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            left.RowDefinitions.Add(new RowDefinition());
            if (_people.Count > 0) left.Children.Add(FilterChips());

            _frRows.Clear();
            var list = new StackPanel { Spacing = 2, Padding = new Thickness(0, 0, 8, 8) };
            void Section(string title, List<Person> group, bool green = false)
            {
                if (group.Count == 0) return;
                list.Children.Add(new TextBlock
                {
                    Text = $"{title} · {group.Count}", FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(12, 10, 0, 4),
                    Foreground = green ? new SolidColorBrush(Color.FromArgb(255, 0x84, 0xE0, 0x8C)) : (Brush)Resources["Muted"],
                });
                foreach (var p in group) list.Children.Add(FriendRow(p));
            }
            Section(L10n.Get("PlayingNow"), playing, green: true);
            Section(L10n.Get("Online"), online);
            Section(L10n.Get("Offline"), offline);
            _frScroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollMode = ScrollMode.Enabled };
            Grid.SetRow(_frScroll, 1);
            left.Children.Add(_frScroll);
            root.Children.Add(left);

            _frSpotlight = new Grid { CornerRadius = new CornerRadius(retro ? 5 : 16), Background = retro ? RetroGloss(BladeBrush(0xFF407D9D).Color) : new SolidColorBrush(Color.FromArgb(255, 0x16, 0x1C, 0x19)) };
            Grid.SetColumn(_frSpotlight, 1);
            root.Children.Add(_frSpotlight);

            FriendsView.Children.Clear();
            FriendsView.Children.Add(root);

            // Keep the same friend selected across refreshes.
            int kept = _frSelectedKey == null ? -1 : _frList.FindIndex(p => p.Key == _frSelectedKey);
            _frIndex = kept >= 0 ? kept : Math.Clamp(_frIndex, 0, Math.Max(0, _frList.Count - 1));
            ShowSpotlight();
            RefreshFriendsFocus();
            _frBuiltKey = FriendsPageKey();
        }

        private Border FriendRow(Person p)
        {
            var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(10, 7, 10, 7) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var face = Avatar(p, 40);
            if (!p.Online) face.Opacity = 0.7;
            row.Children.Add(face);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = p.Name, FontSize = 15, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(new TextBlock { Text = StatusLine(p), FontSize = 13, Foreground = (Brush)Resources["Muted"], TextTrimming = TextTrimming.CharacterEllipsis });
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            var badge = new Border
            {
                BorderBrush = new SolidColorBrush(Color.FromArgb(255, 0x4A, 0x52, 0x4D)), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 2, 8, 2), VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = p.ServiceName, FontSize = 11, Foreground = (Brush)Resources["Muted"] },
            };
            Grid.SetColumn(badge, 2);
            row.Children.Add(badge);
            var view = new Border { CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(2), BorderBrush = NoRing, Child = row, Tag = p };
            int index = _frRows.Count;
            view.Tapped += (_, _) => { _frIndex = index; ShowSpotlight(); RefreshFriendsFocus(); };
            _frRows.Add(view);
            return view;
        }

        private static string StatusLine(Person p)
        {
            if (p.Game != null) return L10n.Format("Playing0", p.Game);
            if (p.Online) return L10n.Get("Online");
            if (p.LastGame != null) return p.LastSeen is DateTimeOffset s ? $"{p.LastGame} · {AgoLower(s)}" : L10n.Format("LastPlayed0", p.LastGame);
            return p.LastSeen is DateTimeOffset seen ? L10n.Format("LastOnline0", AgoLower(seen)) : L10n.Get("Offline");
        }

        private void ShowSpotlight()
        {
            if (_frSpotlight is not { } host) return;
            host.Children.Clear();
            if (_frList.Count == 0)
            {
                string message = !_friendsLoaded ? L10n.Get("CheckingYourFriends")
                    : _steamLinked || _epicLinked || _xboxLinked ? L10n.Get("NoFriendsToShowYet")
                    : L10n.Get("LinkSteamEpicOrXboxInSettings");
                host.Children.Add(new TextBlock
                {
                    Text = message, FontSize = 16, Foreground = (Brush)Resources["Muted"], TextWrapping = TextWrapping.Wrap,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(40),
                });
                _frSelectedKey = null;
                return;
            }
            var p = _frList[Math.Clamp(_frIndex, 0, _frList.Count - 1)];
            _frSelectedKey = p.Key;

            if (p.ShownGame is string game)
            {
                // A faint copy of the game's background fills the panel; the game itself is shown as square art.
                var backdrop = new Image { Stretch = Stretch.UniformToFill, Opacity = 0 };
                backdrop.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(250) };
                host.Children.Add(backdrop);
                string key = UnifiedStore.Key(game);
                _ = Task.Run(async () =>
                {
                    var path = await ArtworkService.StoreArtAsync(null, game, ArtKind.Hero, $"store_u_{key}_hero");
                    if (path != null) DispatcherQueue.TryEnqueue(() =>
                    {
                        if (_frSelectedKey != p.Key) return;
                        backdrop.Source = new BitmapImage { UriSource = new Uri(path), DecodePixelWidth = 960 };
                        backdrop.Opacity = 0.18;
                    });
                });
            }

            var layout = new Grid { Padding = new Thickness(32), RowSpacing = 24 };
            layout.RowDefinitions.Add(new RowDefinition());
            layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            if (p.ShownGame is string shown)
            {
                var entry = EntryForTitle(shown);
                var gameRow = new Grid { ColumnSpacing = 28, VerticalAlignment = VerticalAlignment.Top };
                gameRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                gameRow.ColumnDefinitions.Add(new ColumnDefinition());
                var tile = new Grid
                {
                    Width = 300, Height = 300, CornerRadius = new CornerRadius(14),
                    Background = new SolidColorBrush(Color.FromArgb(255, 0x1D, 0x23, 0x20)),
                };
                // Home's square tiles: SteamGridDB's square art, or the game's background with its logo on top.
                var probe = entry?.Primary ?? new Game { Name = shown, Source = GameSource.Manual, Key = "friend:" + UnifiedStore.Key(shown) };
                _ = LoadSquareArtAsync(probe, tile);
                gameRow.Children.Add(tile);

                var about = new StackPanel { Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
                about.Children.Add(new TextBlock
                {
                    Text = L10n.Get(p.Game != null ? "PlayingNowUpper" : "LastPlayedUpper"), FontSize = 12, FontWeight = FontWeights.SemiBold, CharacterSpacing = 80,
                    Foreground = p.Game != null ? new SolidColorBrush(Color.FromArgb(255, 0x84, 0xE0, 0x8C)) : (Brush)Resources["Muted"],
                });
                about.Children.Add(new TextBlock { Text = shown, FontSize = 32, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis });
                about.Children.Add(new TextBlock
                {
                    Text = entry == null ? L10n.Get("NotInYourLibrary") : entry.Installed ? L10n.Get("Installed") : L10n.Get("YouOwnIt"),
                    FontSize = 15, Foreground = (Brush)Resources["Muted"],
                });
                Grid.SetColumn(about, 1);
                gameRow.Children.Add(about);
                layout.Children.Add(gameRow);
            }

            var who = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, VerticalAlignment = VerticalAlignment.Bottom };
            var face = Avatar(p, 72);
            who.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(39), Padding = new Thickness(3), Child = face,
                BorderThickness = new Thickness(3), BorderBrush = p.Online ? new SolidColorBrush(Color.FromArgb(255, 0x84, 0xE0, 0x8C)) : NoRing,
            });
            var name = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
            name.Children.Add(new TextBlock { Text = p.Name, FontSize = 30, FontWeight = FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis });
            name.Children.Add(new TextBlock { Text = p.ServiceName + " · " + SpotlightStatus(p), FontSize = 15, Foreground = (Brush)Resources["Muted"], TextWrapping = TextWrapping.Wrap });
            who.Children.Add(name);
            Grid.SetRow(who, 1);
            layout.Children.Add(who);
            var info = layout;
            host.Children.Add(info);
            UpdateFooter();
        }

        private static string SpotlightStatus(Person p)
        {
            if (p.Game != null) return L10n.Format("Playing0", p.Game);
            if (p.Online) return L10n.Get("Online");
            string when = p.LastSeen is DateTimeOffset s ? AgoLower(s) : "";
            if (p.LastGame != null) return when.Length > 0 ? L10n.Format("LastPlayed0On1", p.LastGame, when) : L10n.Format("LastPlayed0", p.LastGame);
            return when.Length > 0 ? L10n.Format("LastOnline0", when) : L10n.Get("Offline");
        }

        private FrameworkElement FilterChips()
        {
            var chips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            chips.Children.Add(PadPanel.Glyph("LT"));
            foreach (var (filter, label) in FilterOptions())
            {
                bool on = filter == _frFilter;
                var chip = new Border
                {
                    CornerRadius = new CornerRadius(16), Padding = new Thickness(14, 6, 14, 6),
                    Background = new SolidColorBrush(on ? Color.FromArgb(255, 0xEC, 0xEE, 0xED) : Color.FromArgb(0x1F, 255, 255, 255)),
                    Child = new TextBlock
                    {
                        Text = label, FontSize = 13, FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal,
                        Foreground = new SolidColorBrush(on ? Color.FromArgb(255, 0x0E, 0x12, 0x10) : Color.FromArgb(255, 0xC9, 0xCF, 0xCB)),
                    },
                };
                chip.Tapped += (_, _) => SetFriendsFilter(filter);
                chips.Children.Add(chip);
            }
            chips.Children.Add(PadPanel.Glyph("RT"));
            return chips;
        }

        private List<(FriendService? Filter, string Label)> FilterOptions()
        {
            var list = new List<(FriendService?, string)> { (null, L10n.Format("All0", _people.Count)) };
            foreach (var s in Enum.GetValues<FriendService>())
            {
                int n = _people.Count(p => p.Service == s);
                if (n > 0) list.Add((s, $"{s} {n}"));
            }
            return list;
        }

        private void SetFriendsFilter(FriendService? filter)
        {
            if (_frFilter == filter) return;
            _frFilter = filter;
            _frIndex = 0;
            _frSelectedKey = null;
            BuildFriendsPage();
            UiSound.Play(ElementSoundKind.MoveNext);
        }

        private void StepFriendsFilter(int delta)
        {
            var options = FilterOptions();
            if (options.Count < 2) return;
            int i = Math.Max(0, options.FindIndex(o => o.Filter == _frFilter));
            SetFriendsFilter(options[(i + delta + options.Count) % options.Count].Filter);
        }

        private static readonly Color[] AvatarColors =
        {
            Color.FromArgb(255, 0x6F, 0x5B, 0xD6), Color.FromArgb(255, 0x3E, 0x8E, 0x5E), Color.FromArgb(255, 0xB0, 0x56, 0x3E),
            Color.FromArgb(255, 0x2F, 0x6F, 0x8F), Color.FromArgb(255, 0x8F, 0x6A, 0x2F), Color.FromArgb(255, 0x7A, 0x3E, 0x6E),
        };

        /// <summary>The friend's picture over a coloured initial (shown while it loads, or when there's no picture).</summary>
        private static Grid Avatar(Person p, double size)
        {
            var face = new Grid { Width = size, Height = size };
            int hash = 0;
            foreach (char c in p.Key) hash = unchecked(hash * 31 + c);
            face.Children.Add(new Ellipse { Fill = new SolidColorBrush(AvatarColors[(hash & int.MaxValue) % AvatarColors.Length]) });
            var initial = p.Name.FirstOrDefault(char.IsLetterOrDigit);
            face.Children.Add(new TextBlock
            {
                Text = initial == default ? "?" : char.ToUpperInvariant(initial).ToString(), FontSize = size * 0.38, FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            });
            if (p.Avatar is string url && Uri.TryCreate(url, UriKind.Absolute, out var uri))
                face.Children.Add(new Ellipse
                {
                    Fill = new ImageBrush { ImageSource = new BitmapImage(uri) { DecodePixelWidth = (int)(size * 2) }, Stretch = Stretch.UniformToFill },
                });
            if (p.Online && size < 60)
                face.Children.Add(new Ellipse
                {
                    Width = 12, Height = 12, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(0, 0, -1, -1),
                    Fill = new SolidColorBrush(Color.FromArgb(255, 0x84, 0xE0, 0x8C)), Stroke = new SolidColorBrush(Color.FromArgb(255, 0x0E, 0x12, 0x10)), StrokeThickness = 2,
                });
            return face;
        }

        /// <summary>Ago() for mid-sentence use: "3 h ago", "on 3 Mar".</summary>
        private static string AgoLower(DateTimeOffset when) { var a = Ago(when); return char.ToLowerInvariant(a[0]) + a[1..]; }

        private static string Ago(DateTimeOffset when) => Ago(when.ToUnixTimeSeconds());

        // ── Focus and input ─────────────────────────────────────────────

        private void RefreshFriendsFocus()
        {
            bool content = _zone == Zone.Content && _tab == Tab.Friends;
            for (int i = 0; i < _frRows.Count; i++)
            {
                bool selected = i == _frIndex;
                _frRows[i].BorderBrush = selected && content ? RingBrush : NoRing;
                _frRows[i].Background = SettingsStore.Data.BladesLayout ? RetroGradient(new Windows.Foundation.Point(0, 0), new Windows.Foundation.Point(0, 1), (0, Color.FromArgb(selected ? (byte)155 : (byte)65, 255, 255, 255)), (1, Color.FromArgb(25, 0, 0, 0))) : selected ? new SolidColorBrush(Color.FromArgb(0x1F, 255, 255, 255)) : null;
            }
            if (_frIndex < _frRows.Count && _frScroll is { } scroll)
            {
                var row = _frRows[_frIndex];
                void Follow()
                {
                    if (scroll.Content is not UIElement list || scroll.ViewportHeight <= 0) return;
                    double y = row.TransformToVisual(list).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
                    // Keep the selected friend about a third of the way down the list.
                    scroll.ChangeView(null, Math.Max(0, y - scroll.ViewportHeight * 0.35), null, false);
                }
                if (scroll.ViewportHeight > 0) Follow();
                else scroll.Loaded += (_, _) => Follow();
            }
            if (_tab == Tab.Friends) UpdateFooter();
        }

        private void FriendsInput(PadButton b)
        {
            switch (b)
            {
                case PadButton.LT: StepFriendsFilter(-1); return;
                case PadButton.RT: StepFriendsFilter(+1); return;
                case PadButton.B: ShowTab(Tab.Home); return;
                case PadButton.Up when _frIndex > 0: _frIndex--; break;
                case PadButton.Up: LeaveContent(b, hasRail: false); return;
                case PadButton.Down when _frIndex < _frList.Count - 1: _frIndex++; break;
                case PadButton.A: FriendsPlay(); return;
                case PadButton.Y when SelectedFriend is Person p: _ = OpenUriAsync(p.ProfileUrl); return;
                default: return;
            }
            UiSound.Play(ElementSoundKind.Focus);
            ShowSpotlight();
            RefreshFriendsFocus();
        }

        private Person? SelectedFriend => _frIndex < _frList.Count ? _frList[_frIndex] : null;

        private void FriendsPlay()
        {
            if (SelectedFriend?.ShownGame is not string game) return;
            if (EntryForTitle(game) is LibraryEntry entry) OpenLaunchEntry(entry);
            else OpenStoreProduct(new StoreGame { Key = UnifiedStore.Key(game), Title = game });
        }

        private void AddFriendsHints(List<(string, string)> hints)
        {
            if (SelectedFriend is Person p)
            {
                if (p.ShownGame is string game) hints.Add(("A", L10n.Get(EntryForTitle(game)?.Installed == true ? "Play" : "Open") + " " + game));
                hints.Add(("Y", L10n.Get("Profile")));
            }
            if (FilterOptions().Count > 1) hints.Add(("LT RT", L10n.Get("Filter")));
            hints.Add(("B", L10n.Get("Home")));
        }
    }
}
