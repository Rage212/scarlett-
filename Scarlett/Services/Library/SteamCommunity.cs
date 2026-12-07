using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Library
{
    internal static class SteamCommunity
    {
        internal sealed record Friend(string Id, string Name, string Status, string? Game, string? Avatar = null)
        {
            public bool Online => Status != "Offline";
        }

        // Holds the steamcommunity.com sign-in from Scarlett's Steam link, when there is one (see UseSession).
        private static readonly CookieContainer Cookies = new();
        private static readonly HttpClient Http = new(new HttpClientHandler { CookieContainer = Cookies, UseCookies = true }) { Timeout = TimeSpan.FromSeconds(15) };
        private static readonly Regex RecentGame = new(@"class=""recent_game"".*?class=""game_info_details"">\s*(?<details>.*?)</div>.*?class=""game_name""\s*>\s*<a[^>]*>(?<name>[^<]+)</a>", RegexOptions.Compiled | RegexOptions.Singleline);
        private static readonly Regex LastPlayed = new(@"last played on (?<date>[^<\r\n]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>True once a signed-in steamcommunity.com session is in use.</summary>
        public static bool HasSession { get; private set; }

        /// <summary>Uses Steam's sign-in cookies, so friends' pages show what they show you as a friend.</summary>
        public static void UseSession(IEnumerable<Cookie> cookies)
        {
            foreach (var cookie in cookies)
                try { Cookies.Add(cookie); } catch (CookieException) { }
            Cookies.Add(new Cookie("Steam_Language", "english", "/", "steamcommunity.com"));
            HasSession = Cookies.GetCookies(new Uri("https://steamcommunity.com/")).Any(c => c.Name == "steamLoginSecure");
            _good = null; // the sign-in may have changed: work the token out again
        }

        private static readonly Regex WebApiToken = new(@"(?:loyalty_)?webapi_token(?:&quot;|"")\s*:\s*(?:&quot;|"")(?<token>[A-Za-z0-9._\-]+)", RegexOptions.Compiled);

        /// <summary>
        /// Every game the account owns (app id and name), from Steam's Web API with the token Steam's own pages use when
        /// you're signed in. Steam's games page is a React app now: it carries no list of its own, and its XML version is
        /// gone. Needs Scarlett's Steam sign-in; null without one, or when Steam doesn't hand out a token.
        /// </summary>
        public static async Task<List<(string AppId, string Name)>?> OwnedGamesAsync(string userId)
        {
            if (!HasSession) return null;
            try
            {
                var result = await WebApiAsync(userId, token => new HttpRequestMessage(HttpMethod.Get,
                    "https://api.steampowered.com/IPlayerService/GetOwnedGames/v1/?include_appinfo=true&include_played_free_games=true"
                    + $"&steamid={userId}&access_token={Uri.EscapeDataString(token)}"));
                if (result.Status != WebApiStatus.Ok)
                {
                    DebugLogger.Log(result.Status == WebApiStatus.NotSignedIn
                        ? "[Steam] owned games: no Web API token from the signed-in session"
                        : $"[Steam] owned games failed: {result.Detail}");
                    return null;
                }
                using var doc = System.Text.Json.JsonDocument.Parse(result.Body!);
                if (!doc.RootElement.TryGetProperty("response", out var response) || !response.TryGetProperty("games", out var games))
                {
                    DebugLogger.Log("[Steam] owned games: the Web API returned no games");
                    return null;
                }
                var list = new List<(string, string)>();
                foreach (var g in games.EnumerateArray())
                    if (g.TryGetProperty("appid", out var id) && g.TryGetProperty("name", out var name) && name.GetString() is { Length: > 0 } n)
                        list.Add((id.GetInt64().ToString(), n));
                return list;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Steam] owned games failed: {ex.GetType().Name} {ex.Message}");
                return null;
            }
        }

        // ── The Web API token ─────────────────────────────────────────────

        internal enum WebApiStatus { Ok, NotSignedIn, Unauthorized, HttpError, Failed }

        /// <summary>A Web API call's outcome. Detail is for logs: it never holds the token or the URL.</summary>
        internal sealed record WebApiResult(WebApiStatus Status, int HttpStatus, string? Body, string Detail);

        /// <summary>
        /// Set by the shell: loads a steamcommunity.com page in Scarlett's browser so Steam renews its sign-in (only a real
        /// page load does: the renewal cookie lives in that browser), reads the cookies again with <see cref="UseSession"/>,
        /// and returns the token /chat/clientjstoken gave, if any.
        /// </summary>
        public static Func<Task<string?>>? RenewSession { get; set; }

        /// <summary>Where the last token handed out came from, and how long it had left. For logs; never the token.</summary>
        public static string? TokenSource { get; private set; }
        public static string TokenState { get; private set; } = "missing";

        private static readonly object RenewGate = new();
        private static Task<string?>? _renewing;
        private static long _renewedAt = long.MinValue;

        /// <summary>The last token Steam accepted. Reused while it is valid, so a call doesn't work the token out again.</summary>
        private sealed record GoodToken(string UserId, string Token);
        private static volatile GoodToken? _good;

        /// <summary>
        /// A Web API call with the signed-in session's token. Without a usable token, or when Steam answers 401/403, the
        /// session is renewed once (through <see cref="RenewSession"/>) and the call made once more.
        /// </summary>
        public static async Task<WebApiResult> WebApiAsync(string userId, Func<string, HttpRequestMessage> request, CancellationToken ct = default)
        {
            bool renewed = false;
            string? token = await WebApiTokenAsync(userId);
            if (token == null)
            {
                renewed = true;
                token = await TokenAfterRenewingAsync(userId);
            }
            if (token == null) return new(WebApiStatus.NotSignedIn, 0, null, "no usable Web API token");
            var result = await SendAsync(request(token), ct);
            if (result.Status == WebApiStatus.Unauthorized && !renewed)
            {
                _good = null;
                DebugLogger.Log($"[Steam] the Web API refused the token ({result.HttpStatus}); renewing the Steam sign-in");
                token = await TokenAfterRenewingAsync(userId);
                if (token == null) return new(WebApiStatus.NotSignedIn, result.HttpStatus, null, "the token was refused and no new one came");
                result = await SendAsync(request(token), ct);
            }
            if (result.Status == WebApiStatus.Unauthorized) _good = null;
            else if (result.Status == WebApiStatus.Ok) _good = new(userId, token);
            return result;
        }

        private static async Task<WebApiResult> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            using (request)
            {
                try
                {
                    using var response = await Http.SendAsync(request, ct);
                    var body = await response.Content.ReadAsStringAsync(ct);
                    int code = (int)response.StatusCode;
                    if (code is 401 or 403) return new(WebApiStatus.Unauthorized, code, null, $"HTTP {code}");
                    if (!response.IsSuccessStatusCode) return new(WebApiStatus.HttpError, code, body, $"HTTP {code}");
                    // Service methods answer 200 and put Steam's own result code in a header; 1 is OK.
                    if (response.Headers.TryGetValues("x-eresult", out var results) && results.FirstOrDefault() is string eresult && eresult != "1")
                        return new(WebApiStatus.HttpError, code, body, $"HTTP {code}, Steam result {eresult}");
                    return new(WebApiStatus.Ok, code, body, $"HTTP {code}");
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.IO.IOException)
                {
                    return new(WebApiStatus.Failed, 0, null, ex is TaskCanceledException ? "timed out" : ex.GetType().Name);
                }
            }
        }

        private static async Task<string?> TokenAfterRenewingAsync(string userId)
        {
            string? fromChat = await RenewAsync();
            var token = await WebApiTokenAsync(userId);
            if (token == null && SteamWebToken.Usable(fromChat, DateTimeOffset.UtcNow)) token = Note("Steam Community chat", fromChat!);
            return token;
        }

        /// <summary>One renewal at a time: callers that arrive while one runs share it.</summary>
        private static Task<string?> RenewAsync()
        {
            lock (RenewGate)
            {
                if (RenewSession == null) return Task.FromResult<string?>(null);
                if (_renewing != null) return _renewing;
                // A renewal loads pages in a browser: when one has just run, another won't change the answer.
                if (_renewedAt != long.MinValue && Environment.TickCount64 - _renewedAt < 60_000) return Task.FromResult<string?>(null);
                return _renewing = RunRenewalAsync(RenewSession);
            }
        }

        private static async Task<string?> RunRenewalAsync(Func<Task<string?>> renew)
        {
            await Task.Yield(); // _renewing is set before this can finish
            try
            {
                DebugLogger.Log("[Steam] renewing the Steam sign-in in Scarlett's browser");
                return await renew();
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Steam] renewing the Steam sign-in failed: {ex.GetType().Name}");
                return null;
            }
            finally { lock (RenewGate) { _renewing = null; _renewedAt = Environment.TickCount64; } }
        }

        private static string Note(string source, string token)
        {
            TokenSource = source;
            TokenState = SteamWebToken.Describe(token, DateTimeOffset.UtcNow);
            DebugLogger.Log($"[Steam] Web API token from {source} ({TokenState})");
            return token;
        }

        /// <summary>
        /// The signed-in session's Web API token, only when it is valid for a while yet: from the sign-in cookie, the games
        /// page, or the store's config endpoint. An expired one is never used: they last about a day, and only a page
        /// load in Scarlett's browser renews them (see <see cref="RenewSession"/>).
        /// </summary>
        private static async Task<string?> WebApiTokenAsync(string userId)
        {
            var now = DateTimeOffset.UtcNow;
            if (_good is { } good && good.UserId == userId && SteamWebToken.Usable(good.Token, now)) return good.Token;
            // The sign-in cookie is "<steam id>||<access token>": the token works with the Web API as it is.
            foreach (Cookie c in Cookies.GetCookies(new Uri("https://steamcommunity.com/")))
                if (c.Name == "steamLoginSecure" && SteamWebToken.FromCookie(c.Value, userId) is string jwt)
                {
                    if (SteamWebToken.Usable(jwt, now)) return Note("the sign-in cookie", jwt);
                    TokenSource = "the sign-in cookie";
                    TokenState = SteamWebToken.Describe(jwt, now);
                    DebugLogger.Log($"[Steam] the sign-in cookie's token isn't usable ({TokenState})");
                }

            try
            {
                var page = await Http.GetStringAsync($"https://steamcommunity.com/profiles/{userId}/games/?tab=all&l=english");
                if (WebApiToken.Match(page) is { Success: true } m && SteamWebToken.Usable(m.Groups["token"].Value, now))
                    return Note("the games page", m.Groups["token"].Value);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { DebugLogger.Log($"[Steam] games page unavailable: {ex.GetType().Name}"); }

            try
            {
                // The store hands it out too. Steam's sign-in cookie is the same for both sites, so offer it to the store.
                foreach (Cookie c in Cookies.GetCookies(new Uri("https://steamcommunity.com/")))
                    if (c.Name is "steamLoginSecure" or "sessionid")
                        try { Cookies.Add(new Cookie(c.Name, c.Value, "/", "store.steampowered.com") { Secure = true }); } catch (CookieException) { }
                var config = await Http.GetStringAsync("https://store.steampowered.com/pointssummary/ajaxgetasyncconfig");
                if (!config.TrimStart().StartsWith("{")) { DebugLogger.Log("[Steam] the store isn't signed in"); return null; }
                using var doc = System.Text.Json.JsonDocument.Parse(config);
                if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == System.Text.Json.JsonValueKind.Object
                    && data.TryGetProperty("webapi_token", out var t) && t.GetString() is { Length: > 0 } token)
                {
                    if (SteamWebToken.Usable(token, now)) return Note("the store", token);
                    DebugLogger.Log($"[Steam] the store's token isn't usable ({SteamWebToken.Describe(token, now)})");
                    return null;
                }
                DebugLogger.Log($"[Steam] the store gave no Web API token (success={(doc.RootElement.TryGetProperty("success", out var ok) ? ok.ToString() : "?")})");
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
            {
                DebugLogger.Log($"[Steam] the store's token unavailable: {ex.GetType().Name}");
            }
            return null;
        }

        /// <summary>
        /// The game a friend played most recently, from their profile. Steam shows this to friends by default, so it
        /// needs a signed-in session; without one, or when the friend hides it, the result is null.
        /// </summary>
        public static async Task<(string Game, DateTimeOffset? When)?> RecentGameAsync(string friendId)
        {
            var html = await Http.GetStringAsync($"https://steamcommunity.com/profiles/{friendId}/?l=english");
            var match = RecentGame.Match(html);
            if (!match.Success) return null;
            string game = WebUtility.HtmlDecode(match.Groups["name"].Value).Trim();
            DateTimeOffset? when = null;
            var details = match.Groups["details"].Value;
            if (details.Contains("Currently In-Game", StringComparison.OrdinalIgnoreCase)) when = DateTimeOffset.UtcNow;
            else if (LastPlayed.Match(details) is { Success: true } lp)
            {
                var text = WebUtility.HtmlDecode(lp.Groups["date"].Value).Trim().TrimEnd('.');
                var formats = new[] { "d MMM", "d MMM, yyyy", "d MMM yyyy", "MMM d", "MMM d, yyyy" };
                if (DateTime.TryParseExact(text, formats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AllowWhiteSpaces, out var date))
                {
                    if (date > DateTime.Now.AddDays(1)) date = date.AddYears(-1); // "30 Dec" seen in January
                    when = new DateTimeOffset(date.Date.AddHours(12));
                }
            }
            return (game, when);
        }
        private static readonly Regex Cards = new(@"class=""selectable friend_block_v2 persona (?<status>[^""]*)""[^>]*\bdata-steamid=""(?<id>\d{17})""[^>]*>", RegexOptions.Compiled);
        private static readonly Regex Name = new(@"class=""friend_block_content""\s*>(?<text>[^<]+)", RegexOptions.Compiled);
        private static readonly Regex Avatar = new(@"class=""player_avatar[^""]*""\s*>\s*<img src=""(?<text>https://[^""]+)""", RegexOptions.Compiled);
        private static readonly Regex Game = new(@"class=""friend_game_link""\s*>(?<text>[^<]+)", RegexOptions.Compiled);

        public static string? LocalUserId()
        {
            if (GameSources.SteamPath() is not string path) return null;
            var file = Path.Combine(path, "config", "loginusers.vdf");
            if (!File.Exists(file)) return null;
            try
            {
                var users = VdfNode.Parse(File.ReadAllText(file)).Child("users");
                var accounts = users?.Children.Where(pair => pair.Key.Length == 17 && pair.Key.All(char.IsAsciiDigit)).ToArray();
                if (accounts is { Length: 1 }) return accounts[0].Key;
                return accounts?.FirstOrDefault(pair => pair.Value.Get("MostRecent") == "1").Key;
            }
            catch (IOException) { return null; }
        }

        /// <summary>Reads what the account exposes on its public Steam Community friends page.</summary>
        public static async Task<IReadOnlyList<Friend>?> FriendsAsync(string userId)
        {
            var html = await Http.GetStringAsync($"https://steamcommunity.com/profiles/{userId}/friends/");
            var cards = Cards.Matches(html);
            if (cards.Count == 0) return html.Contains("id=\"search_results\"", StringComparison.Ordinal) ? Array.Empty<Friend>() : null;
            var friends = new List<Friend>();
            for (int i = 0; i < cards.Count; i++)
            {
                var card = cards[i];
                int start = card.Index + card.Length;
                int end = i + 1 < cards.Count ? cards[i + 1].Index : html.Length;
                var details = html[start..end];
                string? name = Text(Name, details);
                if (name == null) continue;
                string? game = Text(Game, details);
                string status = card.Groups["status"].Value.Trim() switch
                {
                    "in-game" => game == null ? "In game" : "Playing " + game,
                    "online" => "Online",
                    "offline" => "Offline",
                    _ => "Status unavailable",
                };
                // The page links the 64 px picture; Steam serves the same image at 184 px as _full.
                string? avatar = Text(Avatar, details)?.Replace("_medium.jpg", "_full.jpg", StringComparison.Ordinal);
                friends.Add(new Friend(card.Groups["id"].Value, name, status, game, avatar));
            }
            return friends;
        }

        private static string? Text(Regex pattern, string content)
        {
            var value = WebUtility.HtmlDecode(pattern.Match(content).Groups["text"].Value).Trim();
            return value.Length > 0 ? value : null;
        }
    }
}
