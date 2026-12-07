using System;
using System.Text;
using System.Text.Json;

namespace Scarlett.Services.Library
{
    /// <summary>How usable a Steam Web API token is right now.</summary>
    internal enum SteamTokenState { Missing, Unreadable, Expired, ExpiringSoon, Valid }

    /// <summary>
    /// Steam's Web API tokens are JWTs (the one in the steamLoginSecure cookie lasts about a day). Their expiry is read
    /// locally, so an old one is never sent. Never log a token. No WinUI here.
    /// </summary>
    internal static class SteamWebToken
    {
        /// <summary>A token this close to expiring is treated as expired: a download outlives it.</summary>
        public static readonly TimeSpan Margin = TimeSpan.FromMinutes(10);

        /// <summary>The token's "exp" claim, or null when it isn't a readable JWT.</summary>
        public static DateTimeOffset? Expiry(string? jwt)
        {
            if (string.IsNullOrWhiteSpace(jwt)) return null;
            var parts = jwt.Split('.');
            if (parts.Length != 3 || parts[1].Length == 0) return null;
            try
            {
                string payload = parts[1].Replace('-', '+').Replace('_', '/');
                payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');
                using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(payload)));
                if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("exp", out var exp)) return null;
                long seconds = exp.ValueKind switch
                {
                    JsonValueKind.Number when exp.TryGetInt64(out long n) => n,
                    JsonValueKind.String when long.TryParse(exp.GetString(), out long s) => s,
                    _ => -1,
                };
                return seconds > 0 ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;
            }
            catch (Exception ex) when (ex is FormatException or JsonException or ArgumentException) { return null; }
        }

        public static SteamTokenState State(string? jwt, DateTimeOffset now)
        {
            if (string.IsNullOrWhiteSpace(jwt)) return SteamTokenState.Missing;
            if (Expiry(jwt) is not DateTimeOffset expires) return SteamTokenState.Unreadable;
            if (expires <= now) return SteamTokenState.Expired;
            return expires - now <= Margin ? SteamTokenState.ExpiringSoon : SteamTokenState.Valid;
        }

        public static bool Usable(string? jwt, DateTimeOffset now) => State(jwt, now) == SteamTokenState.Valid;

        /// <summary>The token in a steamLoginSecure cookie value ("&lt;steam id&gt;||&lt;token&gt;", URL-encoded) for this account.</summary>
        public static string? FromCookie(string? value, string userId) =>
            value != null && Uri.UnescapeDataString(value).Split("||") is [var id, var jwt] && id == userId && jwt.Length > 0 ? jwt : null;

        /// <summary>https://steamcommunity.com/chat/clientjstoken: { logged_in, steamid, token, … }.</summary>
        public static (bool LoggedIn, string? SteamId, string? Token) ParseClientJsToken(string? body)
        {
            if (string.IsNullOrWhiteSpace(body)) return (false, null, null);
            try
            {
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return (false, null, null);
                bool loggedIn = root.TryGetProperty("logged_in", out var l) && l.ValueKind == JsonValueKind.True;
                string? id = root.TryGetProperty("steamid", out var s) ? s.ValueKind == JsonValueKind.String ? s.GetString() : s.GetRawText() : null;
                string? token = root.TryGetProperty("token", out var t) && t.ValueKind == JsonValueKind.String && t.GetString() is { Length: > 0 } v ? v : null;
                return (loggedIn, id, loggedIn ? token : null);
            }
            catch (JsonException) { return (false, null, null); }
        }

        /// <summary>"expires in 21 h 4 min" / "expired 3 h ago" / "unreadable", for logs (never the token).</summary>
        public static string Describe(string? jwt, DateTimeOffset now)
        {
            if (string.IsNullOrWhiteSpace(jwt)) return "missing";
            if (Expiry(jwt) is not DateTimeOffset expires) return "unreadable";
            var left = expires - now;
            static string Span(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes} min" : $"{Math.Max(0, (int)t.TotalMinutes)} min";
            return left > TimeSpan.Zero ? $"expires in {Span(left)}" : $"expired {Span(-left)} ago";
        }
    }
}
