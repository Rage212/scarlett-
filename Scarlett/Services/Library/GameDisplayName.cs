using Scarlett.Models;
using System;
using System.Collections.Generic;

namespace Scarlett.Services.Library
{
    /// <summary>
    /// The name to show for a game. Steam keeps a name per language in <c>appinfo.vdf</c>, so a Steam game can read exactly
    /// like it does in the Steam client; every other store writes one name into its files and has no second language to
    /// offer, so those keep the store's own spelling.
    /// </summary>
    /// <remarks>
    /// Only what's shown changes. <see cref="Game.MatchName"/> stays the store's own (English) name, because SteamGridDB and
    /// the store searches are indexed by it — searching "哈迪斯" there finds nothing, searching "Hades" finds the art.
    /// </remarks>
    internal static class GameDisplayName
    {
        /// <summary>Steam's language code for the language in use, or null when Steam has no names in it.</summary>
        public static string? Code() => Code(AppLanguage.Tag);

        /// <summary>
        /// The language suffix of Steam's art files ("library_600x900_schinese.jpg"), or null when they carry none: Steam
        /// publishes English art without a suffix, so "english" must never be appended to a file name.
        /// </summary>
        public static string? ArtCode() => Code() is string code && code != "english" ? code : null;

        /// <summary>
        /// The value for Steam's <c>l=</c> parameter when asking for store text, which is the language the store answers
        /// its description in. English when Steam has no translation for the tag, so a request always names its language
        /// instead of leaving Steam to pick one.
        /// </summary>
        /// <remarks>
        /// Only the store's prose follows this. Its titles stay English on purpose: they are what games are matched and
        /// looked up by (see <see cref="Game.MatchName"/>), so translating them breaks the library apart.
        /// </remarks>
        public static string StoreCode() => Code() ?? "english";

        /// <summary>Every app Steam knows about, or null when Steam isn't installed. Read once per scan, not per game.</summary>
        public static IReadOnlyDictionary<string, SteamAppInfo.App>? Apps()
        {
            try
            {
                return GameSources.SteamPath() is string steam ? SteamAppInfo.All(steam) : null;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Library] Steam names unavailable: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// The name to show: Steam's name for <paramref name="code"/> when it has one, else the store's own name. Pass
        /// <paramref name="apps"/> when resolving a whole library so the file is looked up once.
        /// </summary>
        public static string Of(Game game, string storeName, string? code, IReadOnlyDictionary<string, SteamAppInfo.App>? apps)
        {
            if (code == null || game.Source != GameSource.Steam) return storeName;
            apps ??= Apps();
            if (apps == null || !apps.TryGetValue(game.SourceId, out var app)) return storeName;
            return app.LocalizedNames?.GetValueOrDefault(code) ?? storeName;
        }

        /// <summary>
        /// Steam's own language code for a BCP-47 tag ("schinese" rather than "zh-Hans"), or null when Steam doesn't
        /// translate names into that language — the caller then keeps the English one, which is the safest fallback.
        /// </summary>
        internal static string? Code(string tag)
        {
            var t = tag.Replace('_', '-').Trim();
            if (t.Length == 0) return null;
            int dash = t.IndexOf('-');
            string language = (dash < 0 ? t : t[..dash]).ToLowerInvariant();
            string region = dash < 0 ? "" : t[(dash + 1)..].ToUpperInvariant();
            return language switch
            {
                "en" => "english",
                "de" => "german",
                "fr" => "french",
                "it" => "italian",
                "ja" => "japanese",
                "ko" => "koreana",
                "ru" => "russian",
                "pl" => "polish",
                "tr" => "turkish",
                "th" => "thai",
                "vi" => "vietnamese",
                "uk" => "ukrainian",
                "cs" => "czech",
                "da" => "danish",
                "nl" => "dutch",
                "fi" => "finnish",
                "nb" or "nn" or "no" => "norwegian",
                "sv" => "swedish",
                "hu" => "hungarian",
                "ro" => "romanian",
                "bg" => "bulgarian",
                "el" => "greek",
                "id" => "indonesian",
                "ar" => "arabic",
                "he" => "hebrew",
                "zh" => region is "TW" or "HK" or "MO" ? "tchinese" : "schinese",
                "pt" => region is "BR" ? "brazilian" : "portuguese",
                "es" => region is "ES" ? "spanish" : "latam",
                _ => null,
            };
        }
    }
}
