using Scarlett.Models;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;

namespace Scarlett.Services.Library
{
    public enum ArtKind { Cover, Landscape, Hero, Logo, Square }

    /// <summary>One artwork option offered in the artwork picker.</summary>
    public sealed record ArtChoice(string Label, string ThumbUrl, string Url, bool CropToFill = false);

    /// <summary>
    /// Finds and caches art: cover (600x900, library), landscape (920x430, home cards), hero (wide banner)
    /// logo (transparent title art) and square (1:1 tiles for the Square Home themes).
    /// Picks override the defaults. Rectangle tiles prefer official Steam headers and matching SteamGridDB grids.
    /// Other artwork gives Microsoft Store images priority for Xbox games. Automatic title matches must be exact.
    /// </summary>
    public static class ArtworkService
    {
        private const int LandscapeWidth = 920, LandscapeHeight = 430;
        internal const double LandscapeAspect = (double)LandscapeWidth / LandscapeHeight;
        internal const double CoverAspect = 2.0 / 3;

        internal static double TileAspect(ArtKind kind) => kind switch
        {
            ArtKind.Cover => CoverAspect,
            ArtKind.Square => 1,
            _ => LandscapeAspect,
        };

        private static readonly string CacheDir = Path.Combine(ApplicationData.Current.LocalCacheFolder.Path, "art");
        private static readonly string OverridesPath = Path.Combine(ApplicationData.Current.LocalFolder.Path, "art-overrides.json");
        private static readonly TimeSpan MissRetry = TimeSpan.FromDays(3);

        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
        private static readonly SemaphoreSlim Gate = new(4, 4);
        private static readonly ConcurrentDictionary<string, Lazy<Task<string?>>> InFlight = new();
        private static readonly ConcurrentDictionary<string, int?> SgdbIds = new();
        private static readonly ConcurrentDictionary<int, string?> SteamIdsForSgdb = new();
        private static readonly ConcurrentDictionary<string, Lazy<Task<string?>>> SteamTitleMatches = new();
        private static readonly ConcurrentDictionary<string, Lazy<Task<Dictionary<string, string>?>>> XboxImages = new();
        private static readonly Lazy<ConcurrentDictionary<string, string>> ArtOverrides = new(LoadOverrides);

        static ArtworkService()
        {
            Directory.CreateDirectory(CacheDir);
            Http.DefaultRequestHeaders.UserAgent.ParseAdd("Scarlett-Launcher/1.0");
            DropLooseMatches();
        }

        /// <summary>
        /// Once: forget art found by name for non-Steam games, which older versions matched loosely (an Xbox game could get
        /// another game's cover). It's fetched again with exact matching; art you picked is kept and downloaded again.
        /// </summary>
        private static void DropLooseMatches()
        {
            var marker = Path.Combine(CacheDir, "exact-matches-v1");
            if (File.Exists(marker)) return;
            try
            {
                foreach (var f in Directory.EnumerateFiles(CacheDir))
                {
                    var name = Path.GetFileName(f);
                    if (name.StartsWith("xbox_") || name.StartsWith("epic_") || name.StartsWith("gog_") || name.StartsWith("manual_")
                        || name.StartsWith("friend_") || name.EndsWith("_sgdb"))
                        TryDelete(f);
                }
                File.WriteAllText(marker, "");
            }
            catch (Exception ex) { DebugLogger.Log($"[Art] cache cleanup failed: {ex.Message}"); }
        }

        public static string? ApiKey => SettingsStore.Clean(SettingsStore.Data.SteamGridDbApiKey);

        // ── Public API ──────────────────────────────────────────────────

        /// <summary>Returns a local file path for the art, or null if none could be found.</summary>
        public static async Task<string?> GetAsync(Game game, ArtKind kind)
        {
            if (Overrides.TryGetValue(OverrideKey(game, kind), out var url))
            {
                if (await GetUrlAsync(url, PickedCacheKey(url)) is string picked) return picked;
                var legacyPick = LegacyCachePath(game, kind);
                if (File.Exists(legacyPick)) return legacyPick;
            }

            var file = CachePath(game, kind);
            if (File.Exists(file)) return file;
            if (kind == ArtKind.Landscape)
            {
                var legacy = LegacyCachePath(game, kind);
                if (File.Exists(legacy)) return legacy;
            }
            return await InFlight.GetOrAdd(file, f => new Lazy<Task<string?>>(() => Task.Run(() => FetchAsync(game, kind, f)))).Value;
        }

        /// <summary>
        /// An emulated game's tile: its platform's cartridge or case with the game's art on the label (see
        /// <see cref="CartridgeArt"/>). Drawn once per game and art, then served from the cache.
        /// </summary>
        /// <param name="early">
        /// Called with a tile that has the game's name on its label when the art still has to be downloaded, so there is
        /// something to show meanwhile.
        /// </param>
        public static async Task<string?> CartridgeAsync(Game game, Action<string>? early = null)
        {
            var template = CartridgeTemplates.For(EmuPlatforms.Get(game.Platform));
            var kinds = CartridgeArt.ArtOrder(template);
            if (early != null && !kinds.Any(k => File.Exists(CachePath(game, k))) && await DrawCartridgeAsync(game, template, null) is string plain)
                early(plain);

            string? art = null;
            foreach (var kind in kinds)
                if ((art = await GetAsync(game, kind)) != null) break;
            return await DrawCartridgeAsync(game, template, art);
        }

        private static async Task<string?> DrawCartridgeAsync(Game game, CartridgeTemplate template, string? art)
        {
            // Named for everything that's drawn, so new art, a new name or a changed drawing gets a new tile.
            string drawn = $"{CartridgeArt.Version}|{template.Id}|{game.Name}|{art}|{(art == null ? 0 : File.GetLastWriteTimeUtc(art).Ticks)}";
            string prefix = Safe(game.Key) + (art == null ? "_cartname_" : "_cart_");
            string file = Path.Combine(CacheDir, prefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(drawn)), 0, 6) + ".png");
            if (File.Exists(file)) return file;
            return await InFlight.GetOrAdd(file, f => new Lazy<Task<string?>>(() => Task.Run(() =>
            {
                try
                {
                    foreach (var old in Directory.EnumerateFiles(CacheDir, prefix + "*")) TryDelete(old);
                    CartridgeArt.Render(template, game.Name, art, f);
                    return (string?)f;
                }
                catch (Exception ex)
                {
                    DebugLogger.Log($"[Art] cartridge for {game.Key} failed: {ex.Message}");
                    return null;
                }
                finally { InFlight.TryRemove(f, out _); }
            }))).Value;
        }

        /// <summary>Official store and SteamGridDB choices for a game or an explicit artwork search.</summary>
        public static async Task<List<ArtChoice>> GetChoicesAsync(Game game, ArtKind kind, string? search = null)
        {
            if (game.IsApp) return new();
            var xbox = XboxChoiceAsync(game, kind, search);
            var steam = SteamChoiceAsync(game, kind, search);
            var community = ApiKey == null ? Task.FromResult(new List<ArtChoice>())
                : search == null ? SgdbPickerChoicesAsync(game, kind) : SgdbSearchChoicesAsync(search, kind);
            var choices = await community;
            if (await steam is { } steamChoice) choices.Insert(0, steamChoice);
            if (await xbox is { } xboxChoice) choices.Insert(kind == ArtKind.Landscape ? choices.Count : 0, xboxChoice);
            return choices.DistinctBy(choice => choice.Url).ToList();
        }

        private static async Task<ArtChoice?> XboxChoiceAsync(Game game, ArtKind kind, string? search)
        {
            if (kind == ArtKind.Logo) return null;
            string label = kind == ArtKind.Landscape ? "Microsoft Store · cropped to fit" : "Microsoft Store";
            if (search == null && await XboxArtUrlAsync(game, kind) is string known)
                return new ArtChoice(label, known, known, CropToFill: true);

            var name = search ?? game.MatchName;
            var key = UnifiedStore.Key(name);
            if (key.Length == 0) return null;
            try
            {
                var ids = (await StoreBrowse.XboxSearchAsync(name))
                    .Where(result => result.Id.Length > 0 && UnifiedStore.Key(result.Title) == key)
                    .Select(result => result.Id).Distinct().Take(2).ToArray();
                if (ids is [var id] && await XboxArtUrlAsync(id, kind) is string matched)
                    return new ArtChoice(label, matched, matched, CropToFill: true);
            }
            catch (Exception ex) { DebugLogger.Log($"[Art] Microsoft Store title search failed: {ex.Message}"); }
            return null;
        }

        private static async Task<ArtChoice?> SteamChoiceAsync(Game game, ArtKind kind, string? search)
        {
            if (kind == ArtKind.Square) return null;
            var steamId = search == null ? await SteamAppIdAsync(game) : null;
            steamId ??= await SteamTitleAppIdAsync(search ?? game.MatchName);
            if (steamId != null)
                foreach (var url in SteamCdnUrls(steamId, kind))
                    if (await ExistsAsync(url)) return new ArtChoice("Steam", url, url);
            return null;
        }

        /// <summary>Use a specific image from now on (kept until reset).</summary>
        public static async Task<string?> SetChoiceAsync(Game game, ArtKind kind, string url)
        {
            // A new choice needs its own path for WinUI's image cache, and a default fetch may still be running.
            var file = await GetUrlAsync(url, PickedCacheKey(url));
            if (file == null) return null;
            Overrides[OverrideKey(game, kind)] = url;
            SaveOverrides();
            return file;
        }

        /// <summary>Go back to the default choice for one kind (or all kinds when null).</summary>
        public static void Reset(Game game, ArtKind? kind = null)
        {
            foreach (var k in kind is ArtKind one ? new[] { one } : Enum.GetValues<ArtKind>())
            {
                Overrides.TryRemove(OverrideKey(game, k), out _);
                DeleteCached(game, k);
            }
            SaveOverrides();
        }

        /// <summary>Fetch art again (your picks are kept).</summary>
        public static void Forget(Game game)
        {
            SgdbIds.TryRemove(game.MatchName, out _);
            SteamTitleMatches.TryRemove(UnifiedStore.Key(game.MatchName), out _);
            if (!string.IsNullOrWhiteSpace(game.StoreId)) XboxImages.TryRemove(game.StoreId.Trim().ToUpperInvariant(), out _);
            foreach (var k in Enum.GetValues<ArtKind>()) DeleteCached(game, k);
        }

        /// <summary>Download (once) and cache an image from a URL, e.g. store catalog art.</summary>
        public static Task<string?> GetUrlAsync(string url, string cacheKey)
        {
            var file = Path.Combine(CacheDir, Safe(cacheKey));
            if (File.Exists(file)) return Task.FromResult<string?>(file);
            return InFlight.GetOrAdd(file, f => new Lazy<Task<string?>>(() => Task.Run(async () =>
            {
                await Gate.WaitAsync();
                try { return await DownloadAsync(url, f) ? f : null; }
                finally { Gate.Release(); InFlight.TryRemove(f, out _); }
            }))).Value;
        }

        /// <summary>
        /// Store art, with Steam or community art as fallbacks. <paramref name="skipStore"/> forces the fallback.
        /// </summary>
        public static async Task<string?> StoreArtAsync(string? url, string title, ArtKind kind, string cacheKey, bool skipStore = false)
        {
            if (!skipStore && url != null && await GetUrlAsync(url, cacheKey) is string got) return got;
            var file = Path.Combine(CacheDir, Safe(cacheKey + "_sgdb"));
            if (File.Exists(file)) return file;
            if (string.IsNullOrWhiteSpace(title)) return null;
            try
            {
                await Gate.WaitAsync();
                try
                {
                    var probe = new Game { Name = title, Source = GameSource.Manual, Key = "store:" + title };
                    if (await DownloadSteamArtAsync(await SteamAppIdAsync(probe), kind, file)) return file;
                    if (ApiKey == null) return null;
                    foreach (var choice in (await SgdbListAsync(probe, kind)).Take(3))
                        if (await DownloadAsync(choice.Url, file)) return file;
                    // A wide slot can use a hero, a tall one a wide grid, rather than nothing
                    var alt = kind == ArtKind.Cover ? ArtKind.Landscape : ArtKind.Hero;
                    foreach (var choice in (await SgdbListAsync(probe, alt)).Take(2))
                        if (await DownloadAsync(choice.Url, file)) return file;
                    return null;
                }
                finally { Gate.Release(); }
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Art] store fallback for {title} failed: {ex.Message}");
                return null;
            }
        }

        public static void ClearMisses()
        {
            foreach (var f in Directory.EnumerateFiles(CacheDir, "*.miss")) TryDelete(f);
            SgdbIds.Clear();
            SteamTitleMatches.Clear();
            XboxImages.Clear();
        }

        public static void ClearAll()
        {
            foreach (var f in Directory.EnumerateFiles(CacheDir))
                if (!f.EndsWith(".tmp", StringComparison.Ordinal)) TryDelete(f);
            SgdbIds.Clear();
            SteamIdsForSgdb.Clear();
            SteamTitleMatches.Clear();
            XboxImages.Clear();
        }

        public static async Task<int> RefreshXboxTileArtAsync(IEnumerable<Game> games)
        {
            var results = await Task.WhenAll(games.Where(game => game.Source == GameSource.Xbox && !game.IsApp)
                .DistinctBy(game => game.Key).Select(RefreshXboxTileAsync));
            return results.Count(updated => updated);
        }

        private static async Task<bool> RefreshXboxTileAsync(Game game)
        {
            const ArtKind kind = ArtKind.Landscape;
            if (Overrides.ContainsKey(OverrideKey(game, kind))) return false;
            var file = CachePath(game, kind);
            var existing = new[] { file, LegacyCachePath(game, kind), file + "_store", file + "_local", LocalSource(game, kind) }
                .FirstOrDefault(File.Exists);
            if (existing == null || await MatchesWideTileAsync(existing) != false) return false;

            var candidate = file + ".repair.tmp";
            await Gate.WaitAsync();
            try
            {
                if (!await DownloadSteamOrCommunityArtAsync(game, kind, candidate)
                    || await MatchesWideTileAsync(candidate) != true
                    || Overrides.ContainsKey(OverrideKey(game, kind)))
                    return false;
                File.Move(candidate, file, overwrite: true);
                TryDelete(file + ".miss");
                return true;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Art] Xbox tile refresh failed for {game.Key}: {ex.Message}");
                return false;
            }
            finally
            {
                TryDelete(candidate);
                TryDelete(candidate + ".tmp");
                Gate.Release();
            }
        }

        private static async Task<bool?> MatchesWideTileAsync(string path)
        {
            try
            {
                var art = await StorageFile.GetFileFromPathAsync(path);
                using var stream = await art.OpenReadAsync();
                var bitmap = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream);
                return Math.Abs(bitmap.PixelWidth - bitmap.PixelHeight * LandscapeAspect) <= 1;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Art] couldn't read rectangle art dimensions: {ex.Message}");
                return null;
            }
        }

        // ── Default lookup ──────────────────────────────────────────────

        private static async Task<string?> FetchAsync(Game game, ArtKind kind, string file)
        {
            try
            {
                await Gate.WaitAsync();
                try
                {
                    // Apps you added aren't games: looking them up by name only finds some game's art. They get their own icon.
                    if (game.IsApp) return await IconTileAsync(game, kind, file);

                    bool landscape = kind == ArtKind.Landscape;
                    if (landscape && game.Source == GameSource.Steam && game.LocalLandscape is string header
                        && CopyLocal(header, file)) return file;
                    // An emulated game's box art that ES-DE or RetroArch already scraped is the right edition of the game.
                    if (kind == ArtKind.Cover && game.Source == GameSource.Emulated && game.LocalCover is string scraped
                        && CopyLocal(scraped, file + "_local")) return file + "_local";

                    var miss = file + ".miss";
                    bool recentlyMissed = File.Exists(miss) && DateTime.UtcNow - File.GetLastWriteTimeUtc(miss) < MissRetry;
                    if (!recentlyMissed)
                    {
                        if (!landscape && await XboxArtUrlAsync(game, kind) is string xbox && await DownloadAsync(xbox, file))
                            return file;

                        if (!landscape && game.Source == GameSource.Steam && LocalSource(game, kind) is string steamLocal
                            && CopyLocal(steamLocal, file)) return file;
                        if (await DownloadSteamOrCommunityArtAsync(game, kind, file)) return file;
                        if (kind == ArtKind.Cover && game.Source == GameSource.Emulated && await DownloadLibretroBoxArtAsync(game, file)) return file;
                        File.WriteAllText(miss, "");
                    }

                    if (landscape)
                    {
                        // Keep the Store fallback separate so it can be replaced when a Steam or community header is found.
                        var fallback = file + "_store";
                        if (File.Exists(fallback)) return fallback;
                        if (await XboxArtUrlAsync(game, kind) is string store && await DownloadAsync(store, fallback)) return fallback;

                        var old = LegacyCachePath(game, kind);
                        if (File.Exists(old)) return old;
                    }

                    // Whatever the store keeps on disk (e.g. Xbox splash screens)
                    if (LocalSource(game, kind) is string local && CopyLocal(local, file + "_local")) return file + "_local";

                    // A game you added yourself that has no art anywhere: its own icon
                    return game.Source == GameSource.Manual ? await IconTileAsync(game, kind, file) : null;
                }
                finally
                {
                    Gate.Release();
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Art] {game.Key} {kind} failed: {ex.Message}");
                return null;
            }
            finally
            {
                InFlight.TryRemove(file, out _);
            }
        }

        private static async Task<bool> DownloadSteamOrCommunityArtAsync(Game game, ArtKind kind, string file)
        {
            bool landscape = kind == ArtKind.Landscape;
            var steamId = await SteamAppIdAsync(game);
            if (await DownloadSteamArtAsync(steamId, kind, file)) return true;
            if (landscape && game.Source != GameSource.Steam
                && await SteamTitleAppIdAsync(game.MatchName) is string exact && exact != steamId
                && await DownloadSteamArtAsync(exact, kind, file)) return true;

            if (ApiKey != null)
                foreach (var choice in (await SgdbListAsync(game, kind)).Take(landscape ? 3 : 1))
                    if (await DownloadAsync(choice.Url, file)) return true;
            return false;
        }

        /// <summary>
        /// Box art from the libretro thumbnail set (the one RetroArch downloads from), found by the ROM's file name. It
        /// needs no account, so emulated games get art even without a SteamGridDB key.
        /// </summary>
        private static async Task<bool> DownloadLibretroBoxArtAsync(Game game, string file)
        {
            if (EmuPlatforms.Get(game.Platform).Libretro is not string system) return false;
            // The set is named after ROM files. A PS3 or Wii U game's file is a program inside its folder (EBOOT.BIN), so
            // only its title can match.
            string rom = game.SourceId.Split('#')[0];
            bool namedFile = Path.GetExtension(rom).ToLowerInvariant() is not (".rpx" or ".xex")
                             && !Path.GetFileName(rom).Equals("EBOOT.BIN", StringComparison.OrdinalIgnoreCase);
            foreach (var name in new[] { namedFile ? Path.GetFileNameWithoutExtension(rom) : game.MatchName, game.MatchName }.Distinct())
            {
                var url = $"https://thumbnails.libretro.com/{Uri.EscapeDataString(system)}/Named_Boxarts/{Uri.EscapeDataString(RomNames.ThumbnailName(name))}.png";
                if (await DownloadAsync(url, file)) return true;
            }
            return false;
        }

        private static string? LocalSource(Game game, ArtKind kind) => kind switch
        {
            ArtKind.Cover => game.LocalCover,
            ArtKind.Landscape => game.LocalLandscape ?? game.LocalHero,
            ArtKind.Hero => game.LocalHero,
            ArtKind.Logo => game.LocalLogo,
            _ => null,
        };

        private static bool CopyLocal(string src, string dest)
        {
            try
            {
                if (!File.Exists(dest) || File.GetLastWriteTimeUtc(dest) < File.GetLastWriteTimeUtc(src))
                    File.Copy(src, dest, overwrite: true);
                return true;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Art] can't copy {src}: {ex.Message}");
                return false;
            }
        }

        // ── Icons (apps you added) ──────────────────────────────────────

        /// <summary>A tile for an app: its own icon, centred on a dark background, in the shape of the art kind.</summary>
        private static async Task<string?> IconTileAsync(Game game, ArtKind kind, string file)
        {
            var (w, h) = kind switch
            {
                ArtKind.Cover => (600, 900),
                ArtKind.Landscape => (LandscapeWidth, LandscapeHeight),
                ArtKind.Hero => (1920, 1080),
                ArtKind.Square => (512, 512),
                _ => (0, 0), // no logo: the name is shown instead
            };
            if (w == 0) return null;
            try
            {
                using var icon = await AppIconAsync(game);
                if (icon == null) return null;
                var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(icon);
                int box = Math.Min(256, (int)(Math.Min(w, h) * 0.42));
                double scale = (double)box / Math.Max(decoder.PixelWidth, decoder.PixelHeight);
                uint iw = (uint)Math.Max(1, Math.Round(decoder.PixelWidth * scale)), ih = (uint)Math.Max(1, Math.Round(decoder.PixelHeight * scale));
                var data = await decoder.GetPixelDataAsync(
                    Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied,
                    new Windows.Graphics.Imaging.BitmapTransform { ScaledWidth = iw, ScaledHeight = ih, InterpolationMode = Windows.Graphics.Imaging.BitmapInterpolationMode.Fant },
                    Windows.Graphics.Imaging.ExifOrientationMode.IgnoreExifOrientation, Windows.Graphics.Imaging.ColorManagementMode.DoNotColorManage);
                var px = data.DetachPixelData();

                // Background #2A2E31 (the tile colour), then the icon blended on top (premultiplied alpha).
                var canvas = new byte[w * h * 4];
                for (int i = 0; i < canvas.Length; i += 4) { canvas[i] = 0x31; canvas[i + 1] = 0x2E; canvas[i + 2] = 0x2A; canvas[i + 3] = 0xFF; }
                int ox = (w - (int)iw) / 2, oy = (h - (int)ih) / 2;
                for (int y = 0; y < ih; y++)
                    for (int x = 0; x < iw; x++)
                    {
                        int s = (y * (int)iw + x) * 4, d = ((oy + y) * w + ox + x) * 4;
                        int a = px[s + 3];
                        for (int c = 0; c < 3; c++) canvas[d + c] = (byte)Math.Min(255, px[s + c] + canvas[d + c] * (255 - a) / 255);
                    }

                var tmp = file + ".tmp";
                using (var output = new Windows.Storage.Streams.InMemoryRandomAccessStream())
                {
                    var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, output);
                    encoder.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied, (uint)w, (uint)h, 96, 96, canvas);
                    await encoder.FlushAsync();
                    output.Seek(0);
                    await using var fs = File.Create(tmp);
                    await output.AsStreamForRead().CopyToAsync(fs);
                }
                File.Move(tmp, file, overwrite: true);
                return file;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Art] icon for {game.Key} failed: {ex.Message}");
                return null;
            }
        }

        /// <summary>The app's own icon: a Store app's logo, or the icon of the program or shortcut.</summary>
        private static async Task<Windows.Storage.Streams.IRandomAccessStream?> AppIconAsync(Game game)
        {
            if (game.LaunchKind == LaunchKind.Aumid)
            {
                var family = game.LaunchTarget.Split('!')[0];
                var pm = new Windows.Management.Deployment.PackageManager();
                foreach (var pkg in pm.FindPackagesForUser(string.Empty, family))
                    foreach (var entry in await pkg.GetAppListEntriesAsync())
                        if (entry.AppUserModelId.Equals(game.LaunchTarget, StringComparison.OrdinalIgnoreCase))
                            return await entry.DisplayInfo.GetLogo(new Windows.Foundation.Size(256, 256)).OpenReadAsync();
                return null;
            }
            if (game.LaunchKind == LaunchKind.Exe && File.Exists(game.LaunchTarget))
            {
                var f = await StorageFile.GetFileFromPathAsync(game.LaunchTarget);
                return await f.GetThumbnailAsync(Windows.Storage.FileProperties.ThumbnailMode.SingleItem, 256,
                    Windows.Storage.FileProperties.ThumbnailOptions.ResizeThumbnail);
            }
            return null;
        }

        // ── Microsoft Store ─────────────────────────────────────────────

        /// <summary>Official art for an Xbox game from the Microsoft Store catalog, by its product ID.</summary>
        private static Task<string?> XboxArtUrlAsync(Game game, ArtKind kind) =>
            game.Source == GameSource.Xbox && !string.IsNullOrWhiteSpace(game.StoreId)
                ? XboxArtUrlAsync(game.StoreId, kind) : Task.FromResult<string?>(null);

        private static async Task<string?> XboxArtUrlAsync(string productId, ArtKind kind)
        {
            var images = await XboxImages.GetOrAdd(productId.Trim().ToUpperInvariant(),
                id => new Lazy<Task<Dictionary<string, string>?>>(() => XboxImagesAsync(id))).Value;
            if (images == null) return null;
            string? Pick(params string[] purposes) => purposes.Select(p => images.GetValueOrDefault(p)).FirstOrDefault(u => u != null);
            return kind switch
            {
                ArtKind.Cover => Pick("Poster") is string c ? c + "?w=600" : null,
                ArtKind.Landscape => Pick("TitledHeroArt", "SuperHeroArt") is string l ? l + "?w=920" : null,
                ArtKind.Hero => Pick("SuperHeroArt", "TitledHeroArt") is string h ? h + "?w=1920" : null,
                ArtKind.Square => Pick("BoxArt", "FeaturePromotionalSquareArt") is string q ? q + "?w=512" : null,
                _ => null, // the store's "Logo" is a square icon, not title art
            };
        }

        private static async Task<Dictionary<string, string>?> XboxImagesAsync(string productId)
        {
            try
            {
                var url = $"https://displaycatalog.mp.microsoft.com/v7.0/products?bigIds={Uri.EscapeDataString(productId)}&market={UnifiedStore.Country}&languages=en-us&MS-CV=DGU1mcuYo0WMMp+F.1";
                using var doc = JsonDocument.Parse(await Http.GetStringAsync(url));
                var images = new Dictionary<string, string>();
                foreach (var p in doc.RootElement.GetProperty("Products").EnumerateArray())
                {
                    if (!string.Equals(p.GetProperty("ProductId").GetString(), productId, StringComparison.OrdinalIgnoreCase)) continue;
                    foreach (var lp in p.GetProperty("LocalizedProperties").EnumerateArray())
                        foreach (var i in lp.GetProperty("Images").EnumerateArray())
                        {
                            var purpose = i.GetProperty("ImagePurpose").GetString();
                            var uri = i.GetProperty("Uri").GetString();
                            if (purpose != null && !string.IsNullOrEmpty(uri) && !images.ContainsKey(purpose))
                                images[purpose] = uri.StartsWith("//") ? "https:" + uri : uri;
                        }
                }
                DebugLogger.Log($"[Art] Microsoft Store {productId}: {images.Count} image kinds");
                return images;
            }
            catch (Exception ex)
            {
                XboxImages.TryRemove(productId, out _); // try again next time
                DebugLogger.Log($"[Art] Microsoft Store lookup for {productId} failed: {ex.Message}");
                return null;
            }
        }

        // ── Steam ───────────────────────────────────────────────────────

        private static async Task<bool> DownloadSteamArtAsync(string? appId, ArtKind kind, string file)
        {
            if (string.IsNullOrEmpty(appId)) return false;
            foreach (var url in SteamCdnUrls(appId, kind))
                if (await DownloadAsync(url, file)) return true;
            return false;
        }

        private static IEnumerable<string> SteamCdnUrls(string appId, ArtKind kind)
        {
            var root = $"https://cdn.cloudflare.steamstatic.com/steam/apps/{appId}/";
            var language = GameDisplayName.ArtCode();
            return kind switch
            {
                ArtKind.Cover => SteamArtUrls(root, "library_600x900", ".jpg", language, true),
                ArtKind.Landscape => SteamArtUrls(root, "header", ".jpg", language, false),
                ArtKind.Hero => SteamArtUrls(root, "library_hero", ".jpg", language, true),
                ArtKind.Logo => SteamArtUrls(root, "logo", ".png", language, true),
                _ => Array.Empty<string>(), // Steam has no square art
            };
        }

        /// <summary>
        /// One image in the languages Steam may have it in, then in English: only some games ship translated art, so a
        /// missing file answers 404 and the next name is tried. A translated picture wins over a sharper one, and 2x over
        /// 1x when the language is the same.
        /// </summary>
        private static IEnumerable<string> SteamArtUrls(string root, string name, string extension, string? language, bool twoX)
        {
            if (language != null && twoX) yield return $"{root}{name}_{language}_2x{extension}";
            if (language != null) yield return $"{root}{name}_{language}{extension}";
            if (twoX) yield return $"{root}{name}_2x{extension}";
            yield return $"{root}{name}{extension}";
        }

        /// <summary>Finds the Steam app ID for Steam games and exact matches from other stores.</summary>
        private static async Task<string?> SteamAppIdAsync(Game game)
        {
            if (game.Source == GameSource.Steam) return game.SourceId;
            if (game.IsApp) return null;
            if (SteamShortcutAppId(game.LaunchTarget) is string shortcut) return shortcut;
            if (ApiKey == null || await SgdbGameIdAsync(game.MatchName) is not int gid)
                return await SteamTitleAppIdAsync(game.MatchName);
            if (SteamIdsForSgdb.TryGetValue(gid, out var cached)) return cached;
            string? steam = null;
            using (var doc = await GetJsonAsync($"https://www.steamgriddb.com/api/v2/games/id/{gid}?platformdata=steam"))
            {
                if (doc != null && doc.RootElement.TryGetProperty("data", out var d)
                    && d.TryGetProperty("external_platform_data", out var ext) && ext.TryGetProperty("steam", out var s)
                    && s.ValueKind == JsonValueKind.Array && s.GetArrayLength() > 0 && s[0].TryGetProperty("id", out var sid))
                    steam = sid.ValueKind == JsonValueKind.String ? sid.GetString() : sid.GetRawText();
            }
            SteamIdsForSgdb[gid] = steam;
            return steam;
        }

        /// <summary>
        /// The Steam app in a steam://rungameid/ link (added Steam shortcuts). Shortcuts to non-Steam games use
        /// 64-bit ids with no store art, so only real app ids (below 2^32) count.
        /// </summary>
        public static string? SteamShortcutAppId(string? target)
        {
            const string prefix = "steam://rungameid/";
            if (target == null || !target.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
            var id = new string(target[prefix.Length..].TakeWhile(char.IsDigit).ToArray());
            return ulong.TryParse(id, out var n) && n > 0 && n <= uint.MaxValue ? n.ToString() : null;
        }

        private static async Task<string?> FindSteamTitleAsync(string name, string title)
        {
            try
            {
                var results = await StoreBrowse.SteamSearchAsync(name);
                return results.Where(result => UnifiedStore.Key(result.Title) == title)
                    .Select(result => result.Id).Distinct().Take(2).ToArray() is [var appId] ? appId : null;
            }
            catch (Exception ex)
            {
                SteamTitleMatches.TryRemove(title, out _);
                DebugLogger.Log($"[Art] Steam title lookup failed: {ex.Message}");
                return null;
            }
        }

        private static Task<string?> SteamTitleAppIdAsync(string name)
        {
            string title = UnifiedStore.Key(name);
            return title.Length == 0 ? Task.FromResult<string?>(null) : SteamTitleMatches.GetOrAdd(title,
                _ => new Lazy<Task<string?>>(() => FindSteamTitleAsync(name, title))).Value;
        }

        // ── SteamGridDB ─────────────────────────────────────────────────

        private static async Task<List<ArtChoice>> SgdbListAsync(Game game, ArtKind kind)
        {
            if (game.Source == GameSource.Steam)
                return await SgdbArtAsync("steam/" + game.SourceId, kind);
            return await SgdbTitleChoicesAsync(game.MatchName, kind);
        }

        private static async Task<List<ArtChoice>> SgdbPickerChoicesAsync(Game game, ArtKind kind)
        {
            var steam = game.Source == GameSource.Steam ? game.SourceId : SteamShortcutAppId(game.LaunchTarget);
            if (!string.IsNullOrEmpty(steam))
            {
                var choices = await SgdbArtAsync("steam/" + steam, kind);
                if (choices.Count > 0) return choices;
            }
            return await SgdbTitleChoicesAsync(game.MatchName, kind);
        }

        private static async Task<List<ArtChoice>> SgdbTitleChoicesAsync(string name, ArtKind kind) =>
            await SgdbGameIdAsync(name) is int id
                ? await SgdbArtAsync("game/" + id, kind) : new();

        private static async Task<List<ArtChoice>> SgdbSearchChoicesAsync(string name, ArtKind kind)
        {
            var key = UnifiedStore.Key(name);
            if (key.Length == 0) return new();
            var matches = (await SgdbSearchAsync(name)).OrderByDescending(match => UnifiedStore.Key(match.Name) == key)
                .DistinctBy(match => match.Id).Take(5);
            var choices = await Task.WhenAll(matches.Select(async match =>
                (await SgdbArtAsync("game/" + match.Id, kind)).Take(12)
                    .Select(choice => choice with { Label = match.Name + " · SteamGridDB" })));
            return choices.SelectMany(result => result).ToList();
        }

        private static async Task<List<ArtChoice>> SgdbArtAsync(string gamePath, ArtKind kind)
        {
            var (path, query) = kind switch
            {
                ArtKind.Cover => ("grids", "?dimensions=600x900&nsfw=false&humor=false"),
                ArtKind.Landscape => ("grids", $"?dimensions={LandscapeWidth}x{LandscapeHeight},{LandscapeWidth / 2}x{LandscapeHeight / 2}&nsfw=false&humor=false"),
                ArtKind.Hero => ("heroes", "?nsfw=false&humor=false"),
                ArtKind.Square => ("grids", "?dimensions=512x512,1024x1024&nsfw=false&humor=false"),
                _ => ("logos", "?nsfw=false&humor=false"),
            };
            using var doc = await GetJsonAsync($"https://www.steamgriddb.com/api/v2/{path}/{gamePath}{query}");
            if (doc == null || !doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return new();
            var items = new List<(int Rank, int Score, ArtChoice Choice)>();
            foreach (var i in data.EnumerateArray())
            {
                var url = i.TryGetProperty("url", out var u) ? u.GetString() : null;
                if (string.IsNullOrEmpty(url) || url.EndsWith(".webm") || url.EndsWith(".mp4")) continue;
                var thumb = i.TryGetProperty("thumb", out var t) ? t.GetString() ?? url : url;
                int score = i.TryGetProperty("score", out var sc) && sc.ValueKind == JsonValueKind.Number ? sc.GetInt32() : 0;
                int up = i.TryGetProperty("upvotes", out var uv) && uv.ValueKind == JsonValueKind.Number ? uv.GetInt32() : 0;
                var style = i.TryGetProperty("style", out var st) ? st.GetString() : null;
                // A logo has the game's title in it, so the ones in the language in use come first (Steam itself ships no
                // logo for newer games, which leaves the community's).
                var language = i.TryGetProperty("language", out var lg) && lg.ValueKind == JsonValueKind.String ? lg.GetString() : null;
                items.Add((kind == ArtKind.Logo ? LanguageRank(language) : 0, score * 1000 + up,
                    new ArtChoice($"SteamGridDB · {style ?? "art"} · ▲{up}", thumb, url)));
            }
            return items.OrderByDescending(x => x.Rank).ThenByDescending(x => x.Score).Select(x => x.Choice).ToList();
        }

        /// <summary>
        /// Where a SteamGridDB logo's language ("en", "zh-cn", …) stands for us: 2 for the language in use, 1 for a logo
        /// that names none, 0 for another language. Chinese counts as the language in use for both scripts, since a title
        /// in Traditional characters is closer than an English one.
        /// </summary>
        private static int LanguageRank(string? language)
        {
            if (language == null) return 1;
            var tag = AppLanguage.Tag.Replace('_', '-');
            int dash = tag.IndexOf('-');
            return language.StartsWith(dash < 0 ? tag : tag[..dash], StringComparison.OrdinalIgnoreCase) ? 2 : 0;
        }

        private static async Task<int?> SgdbGameIdAsync(string name)
        {
            if (SgdbIds.TryGetValue(name, out var cached)) return cached;
            var wanted = UnifiedStore.Key(name);
            if (wanted.Length == 0) return null;
            var exact = (await SgdbSearchAsync(name)).FirstOrDefault(match => UnifiedStore.Key(match.Name) == wanted);
            int? id = exact.Id > 0 ? exact.Id : null;
            if (id == null) DebugLogger.Log($"[Art] SteamGridDB has no exact match for \"{name}\"");
            SgdbIds[name] = id;
            return id;
        }

        private static async Task<List<(int Id, string Name)>> SgdbSearchAsync(string name)
        {
            var matches = new List<(int, string)>();
            using var doc = await GetJsonAsync("https://www.steamgriddb.com/api/v2/search/autocomplete/" + Uri.EscapeDataString(name));
            if (doc == null || !doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return matches;
            foreach (var row in data.EnumerateArray())
                if (row.TryGetProperty("name", out var title) && title.GetString() is string found
                    && row.TryGetProperty("id", out var id) && id.TryGetInt32(out int value))
                    matches.Add((value, found));
            return matches;
        }

        private static async Task<JsonDocument?> GetJsonAsync(string url)
        {
            if (ApiKey == null) return null;
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ApiKey);
                using var res = await Http.SendAsync(req);
                if (!res.IsSuccessStatusCode)
                {
                    DebugLogger.Log($"[Art] SGDB {(int)res.StatusCode} for {url}");
                    return null;
                }
                return JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Art] SGDB request failed: {ex.Message}");
                return null;
            }
        }

        // ── Files ───────────────────────────────────────────────────────

        private static async Task<bool> ExistsAsync(string url)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Head, url);
                using var res = await Http.SendAsync(req);
                return res.IsSuccessStatusCode;
            }
            catch { return false; }
        }

        private static async Task<bool> DownloadAsync(string url, string file)
        {
            try
            {
                using var res = await Http.GetAsync(url);
                if (!res.IsSuccessStatusCode) return false;
                var tmp = file + ".tmp";
                await using (var fs = File.Create(tmp))
                    await res.Content.CopyToAsync(fs);
                File.Move(tmp, file, overwrite: true);
                return true;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Art] download {url} failed: {ex.Message}");
                return false;
            }
        }

        private static string LegacyCachePath(Game game, ArtKind kind) =>
            Path.Combine(CacheDir, Safe(game.Key) + "_" + kind.ToString().ToLowerInvariant());

        // Keep new Steam-sized results separate so a refresh can replace old Store art without losing its fallback.
        private static string CachePath(Game game, ArtKind kind) =>
            LegacyCachePath(game, kind) + LanguagePart(game) + (kind == ArtKind.Landscape ? "_steam_header" : "");

        /// <summary>
        /// Steam has some art per language, so the language belongs in the file name: without it, changing the language
        /// would keep showing the picture found for the old one. English art has no suffix, so English keeps the old names.
        /// </summary>
        private static string LanguagePart(Game game) =>
            game.Source == GameSource.Steam && GameDisplayName.ArtCode() is string language ? "_" + language : "";

        private static void DeleteCached(Game game, ArtKind kind)
        {
            var file = CachePath(game, kind);
            foreach (var f in new[] { file, file + "_local", file + "_store", file + ".miss" }) TryDelete(f);
            if (kind == ArtKind.Landscape && !Overrides.ContainsKey(OverrideKey(game, kind)))
                TryDelete(LegacyCachePath(game, kind));
        }

        private static void TryDelete(string f)
        {
            try { if (File.Exists(f)) File.Delete(f); } catch (Exception ex) { DebugLogger.Log($"[Art] can't delete {f}: {ex.Message}"); }
        }

        private static string OverrideKey(Game game, ArtKind kind) => game.Key + "|" + kind;
        private static string PickedCacheKey(string url) => "picked_" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)));

        private static ConcurrentDictionary<string, string> Overrides => ArtOverrides.Value;

        private static ConcurrentDictionary<string, string> LoadOverrides()
        {
            try
            {
                if (File.Exists(OverridesPath)
                    && JsonSerializer.Deserialize(File.ReadAllText(OverridesPath), ScarlettJsonContext.Default.DictionaryStringString) is { } saved)
                    return new ConcurrentDictionary<string, string>(saved);
            }
            catch (Exception ex) { DebugLogger.Log($"[Art] read overrides failed: {ex.Message}"); }
            return new();
        }

        private static void SaveOverrides()
        {
            try { File.WriteAllText(OverridesPath, JsonSerializer.Serialize(new Dictionary<string, string>(Overrides), ScarlettJsonContext.Default.DictionaryStringString)); }
            catch (Exception ex) { DebugLogger.Log($"[Art] save overrides failed: {ex.Message}"); }
        }

        private static string Safe(string key)
        {
            foreach (var c in Path.GetInvalidFileNameChars()) key = key.Replace(c, '_');
            return key;
        }
    }
}
