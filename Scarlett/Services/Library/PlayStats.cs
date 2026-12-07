using Microsoft.UI.Dispatching;
using Scarlett.Models;
using Scarlett.Services.Power;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Windows.Storage;

namespace Scarlett.Services.Library
{
    /// <summary>
    /// Time played and achievements, taken from the launchers so Scarlett shows the same numbers they do.
    /// <list type="bullet">
    /// <item>Steam: total minutes from Steam's own config (localconfig.vdf), achievements from Steam's stats cache.</item>
    /// <item>Epic achievements: from Epic's store API, the way the Epic Games Launcher reads them.</item>
    /// <item>Epic: total seconds from Epic's playtime service, with the Legendary sign-in Scarlett already uses.</item>
    /// <item>Everything else, and any session a launcher doesn't see (Epic games started through Legendary): Scarlett
    /// times it while the game runs, and adds that on top. Sessions the launcher counts are never added, so the
    /// totals don't drift apart.</item>
    /// </list>
    /// </summary>
    internal static class PlayStats
    {
        private static readonly string OwnPath = Path.Combine(ApplicationData.Current.LocalFolder.Path, "playtime.json");
        private static readonly string LauncherPath = Path.Combine(ApplicationData.Current.LocalFolder.Path, "playtime-launchers.json");

        /// <summary>Seconds Scarlett timed that no launcher counts, by game key.</summary>
        private static Dictionary<string, long> _own = Load(OwnPath);
        /// <summary>The launchers' own totals in seconds: "steam:appid" and "epic:AppName".</summary>
        private static ConcurrentDictionary<string, long> _launcher = new(Load(LauncherPath));
        private static readonly object _lock = new();

        public static event Action? Changed;

        // ── Playtime ───────────────────────────────────────────────────

        /// <summary>The game's total time played in seconds, or null when nothing has been recorded anywhere.</summary>
        /// <summary>The game's total time played in seconds, or null when nothing has been recorded anywhere.</summary>
        public static long? SecondsPlayed(Game g) => Seconds(g);

        private static long? Seconds(Game g)
        {
            bool known = LauncherKey(g) is string k && _launcher.ContainsKey(k);
            long launcher = known ? _launcher[LauncherKey(g)!] : 0;
            long own;
            lock (_lock) own = _own.GetValueOrDefault(g.Key);
            return known || own > 0 ? launcher + own : null;
        }

        /// <summary>"Played 12 h 30 min", "Played 5 min"… or null when nothing is recorded.</summary>
        public static string? Describe(Game g) => Seconds(g) is long s ? Format(s) : null;

        private static string Format(long seconds)
        {
            long minutes = seconds / 60;
            if (minutes < 1) return L10n.Get("LessThanAMinute");
            if (minutes < 60) return L10n.Format("PlaytimeMinutes", minutes);
            long h = minutes / 60, m = minutes % 60;
            return h >= 10 || m == 0 ? L10n.Format("PlaytimeHours", h) : L10n.Format("PlaytimeHoursMinutes", h, m);
        }

        /// <summary>Where a launcher keeps this game's total. Steam shortcuts added by hand use their Steam game's.</summary>
        private static string? LauncherKey(Game g) => g.Source switch
        {
            GameSource.Steam => "steam:" + g.SourceId,
            GameSource.Epic => "epic:" + g.SourceId,
            GameSource.Manual when ArtworkService.SteamShortcutAppId(g.LaunchTarget) is string app => "steam:" + app,
            _ => null,
        };

        /// <summary>Whether the launcher records this session itself (so Scarlett mustn't add it again).</summary>
        private static bool LauncherCounts(Game g, bool viaLegendary) => g.Source switch
        {
            GameSource.Steam => true,
            GameSource.Epic => !viaLegendary,
            GameSource.Manual => ArtworkService.SteamShortcutAppId(g.LaunchTarget) != null,
            _ => false,
        };

        /// <summary>Read the launchers' totals again (Steam's file, Epic's service). Cheap; run after games close.</summary>
        private static async Task RefreshAsync()
        {
            var fresh = new Dictionary<string, long>();
            try { await Task.Run(() => ReadSteamPlaytime(fresh)); }
            catch (Exception ex) { DebugLogger.Log($"[Playtime] Steam read failed: {ex.Message}"); }
            bool epicOk = false;
            try { epicOk = await ReadEpicPlaytimeAsync(fresh); }
            catch (Exception ex) { DebugLogger.Log($"[Playtime] Epic read failed: {ex.GetType().Name} {ex.Message}"); }
            // Keep Epic's last known numbers when its service can't be reached (offline, signed out).
            if (!epicOk) foreach (var (k, v) in _launcher) if (k.StartsWith("epic:", StringComparison.Ordinal)) fresh.TryAdd(k, v);
            _launcher = new ConcurrentDictionary<string, long>(fresh);
            Store(LauncherPath, fresh);
            DebugLogger.Log($"[Playtime] launcher totals: {fresh.Count(k => k.Key.StartsWith("steam:"))} Steam, {fresh.Count(k => k.Key.StartsWith("epic:"))} Epic{(epicOk ? "" : " (cached)")}");
            Changed?.Invoke();
        }

        private static void ReadSteamPlaytime(Dictionary<string, long> into)
        {
            if (SteamConfig() is not string config) return;
            var apps = VdfNode.Parse(File.ReadAllText(config)).Child("UserLocalConfigStore")?.Child("Software")?.Child("Valve")?.Child("Steam")?.Child("apps");
            if (apps == null) return;
            foreach (var (id, app) in apps.Children)
                if (long.TryParse(app.Get("Playtime"), out var minutes) && minutes > 0) into["steam:" + id] = minutes * 60;
        }

        private static async Task<bool> ReadEpicPlaytimeAsync(Dictionary<string, long> into)
        {
            if (!File.Exists(Path.Combine(Downloads.Legendary.ConfigDir, "user.json"))) return false;
            if (await EpicFriends.SessionAsync() is not { } session) return false;
            var (token, account) = session;
            using var doc = await EpicFriends.GetAsync($"https://library-service.live.use1a.on.epicgames.com/library/api/public/playtime/account/{account}/all", token);
            foreach (var item in doc.RootElement.EnumerateArray())
                if (item.TryGetProperty("artifactId", out var id) && item.TryGetProperty("totalTime", out var t) && t.TryGetInt64(out var seconds) && seconds > 0)
                    into["epic:" + id.GetString()] = seconds;
            return true;
        }

        // ── Timing sessions ────────────────────────────────────────────

        private sealed class Session
        {
            public required Game Game;
            public bool LauncherCounts;
            public DateTime Started = DateTime.UtcNow, LastTick = DateTime.UtcNow;
            public bool SeenRunning;
        }

        private static readonly Dictionary<string, Session> _sessions = new();
        private static DispatcherQueueTimer? _timer;
        private static readonly TimeSpan Tick = TimeSpan.FromSeconds(30), StartGrace = TimeSpan.FromMinutes(3);

        /// <summary>Start timing (call once, on the UI thread). Reads the launchers' totals in the background.</summary>
        public static void Start(DispatcherQueue dispatcher)
        {
            _timer = dispatcher.CreateTimer();
            _timer.Interval = Tick;
            _timer.Tick += (_, _) => OnTick();
            _timer.Start();
            _ = RefreshAsync();
        }

        /// <summary>A game Scarlett just started. <paramref name="viaLegendary"/>: started without the Epic launcher.</summary>
        public static void Started(Game g, bool viaLegendary = false)
        {
            if (g.IsApp) return;
            _sessions[g.Key] = new Session { Game = g, LauncherCounts = LauncherCounts(g, viaLegendary) };
        }

        private static void OnTick()
        {
            var now = DateTime.UtcNow;
            // A game started some other way (the Xbox app, a shortcut) that's in front: time it too.
            if (PowerService.GameForForegroundProcess(GameSession.ForegroundProcessId) is Game front && !_sessions.ContainsKey(front.Key) && !front.IsApp)
                _sessions[front.Key] = new Session { Game = front, LauncherCounts = LauncherCounts(front, viaLegendary: false), SeenRunning = true };

            bool ended = false, added = false;
            foreach (var s in _sessions.Values.ToList())
            {
                bool running = PowerService.GameProcessIds(s.Game).Count > 0;
                // Sleep or a long stall: count at most one tick and a half, so a night asleep isn't playtime.
                var elapsed = TimeSpan.FromTicks(Math.Min((now - s.LastTick).Ticks, Tick.Ticks * 3 / 2));
                s.LastTick = now;
                if (running)
                {
                    s.SeenRunning = true;
                    if (!s.LauncherCounts && !QuickResume.IsSuspended(s.Game.Key))
                    {
                        lock (_lock) _own[s.Game.Key] = _own.GetValueOrDefault(s.Game.Key) + (long)elapsed.TotalSeconds;
                        added = true;
                    }
                }
                else if (s.SeenRunning || now - s.Started > StartGrace)
                {
                    _sessions.Remove(s.Game.Key);
                    if (s.Game.Source == GameSource.Epic) _epic.TryRemove(s.Game.SourceId, out _);   // fetch the new unlocks
                    DebugLogger.Log($"[Playtime] {s.Game.Name} closed{(s.LauncherCounts ? "" : $"; Scarlett's time: {Format(_own.GetValueOrDefault(s.Game.Key))}")}");
                    ended = true;
                }
            }
            if (added) { lock (_lock) Store(OwnPath, _own); Changed?.Invoke(); }
            // Launchers write their totals when the game closes: read them again (and once more shortly after, for Epic's service).
            if (ended)
            {
                _ = RefreshAsync();
                _ = Task.Delay(TimeSpan.FromMinutes(2)).ContinueWith(_ => RefreshAsync());
            }
        }

        // ── Achievements ───────────────────────────────────────────────

        public sealed record Achievement(string Name, string Description, bool Unlocked, DateTimeOffset? UnlockedAt, bool Hidden);

        private static readonly ConcurrentDictionary<string, (DateTime Stamp, long CheckedAt, List<Achievement>? List)> _achievementCache = new();
        /// <summary>
        /// Home asks on every move along the row: finding Steam's files (registry, folder scans) is only redone after this
        /// many milliseconds. A new unlock still shows within a few seconds.
        /// </summary>
        private const long AchievementRecheckMs = 5000;

        /// <summary>
        /// The game's achievements as its launcher has them, or null when there are none to show (not a Steam game,
        /// no achievements, or Steam hasn't cached them on this PC yet). Steam: read from Steam's stats cache, which it
        /// keeps in step with your account while it runs.
        /// </summary>
        /// <summary>
        /// What's known without reading any file: whether a list is cached, whether it's recent enough not to check
        /// again, and the list. Epic's never blocks, so it always counts as known.
        /// </summary>
        public static (bool Known, bool Fresh, List<Achievement>? List) CachedAchievements(Game g)
        {
            if (g.Source == GameSource.Epic) return (true, true, EpicAchievements(g));
            string? app = g.Source == GameSource.Steam ? g.SourceId : g.Source == GameSource.Manual ? ArtworkService.SteamShortcutAppId(g.LaunchTarget) : null;
            if (app == null) return (true, true, null);
            if (!_achievementCache.TryGetValue(app, out var hit)) return (false, false, null);
            return (true, Environment.TickCount64 - hit.CheckedAt < AchievementRecheckMs, hit.List);
        }

        public static List<Achievement>? Achievements(Game g)
        {
            if (g.Source == GameSource.Epic) return EpicAchievements(g);
            string? app = g.Source == GameSource.Steam ? g.SourceId : g.Source == GameSource.Manual ? ArtworkService.SteamShortcutAppId(g.LaunchTarget) : null;
            if (app == null) return null;
            if (_achievementCache.TryGetValue(app, out var recent) && Environment.TickCount64 - recent.CheckedAt < AchievementRecheckMs) return recent.List;
            if (GameSources.SteamPath() is not string steam || SteamAccount() is not string account) return null;
            var schema = Path.Combine(steam, "appcache", "stats", $"UserGameStatsSchema_{app}.bin");
            var mine = Path.Combine(steam, "appcache", "stats", $"UserGameStats_{account}_{app}.bin");
            if (!File.Exists(schema)) { _achievementCache[app] = (default, Environment.TickCount64, null); return null; }
            var stamp = new[] { File.GetLastWriteTimeUtc(schema), File.Exists(mine) ? File.GetLastWriteTimeUtc(mine) : default }.Max();
            if (_achievementCache.TryGetValue(app, out var hit) && hit.Stamp == stamp)
            {
                _achievementCache[app] = hit with { CheckedAt = Environment.TickCount64 };
                return hit.List;
            }
            List<Achievement>? list = null;
            try { list = ReadSteamAchievements(app, schema, mine); }
            catch (Exception ex) { DebugLogger.Log($"[Achievements] Steam {app}: {ex.Message}"); }
            _achievementCache[app] = (stamp, Environment.TickCount64, list);
            return list;
        }

        /// <summary>How many achievements are unlocked out of how many, or null.</summary>
        public static (int Unlocked, int Total)? AchievementSummary(Game g) =>
            Achievements(g) is { Count: > 0 } a ? (a.Count(x => x.Unlocked), a.Count) : null;

        private static List<Achievement>? ReadSteamAchievements(string app, string schemaFile, string userFile)
        {
            var schema = BinaryKv.Parse(File.ReadAllBytes(schemaFile));
            var stats = (schema.Values.FirstOrDefault() as Dictionary<string, object>)?.GetValueOrDefault("stats") as Dictionary<string, object>;
            if (stats == null) return null;
            var user = File.Exists(userFile) ? BinaryKv.Parse(File.ReadAllBytes(userFile)).GetValueOrDefault("cache") as Dictionary<string, object> : null;
            var list = new List<Achievement>();
            foreach (var (statId, statObj) in stats)
            {
                if (statObj is not Dictionary<string, object> stat || stat.GetValueOrDefault("bits") is not Dictionary<string, object> bits) continue;
                var mineStat = user?.GetValueOrDefault(statId) as Dictionary<string, object>;
                long data = mineStat?.GetValueOrDefault("data") is int d ? (uint)d : 0;
                var times = mineStat?.GetValueOrDefault("AchievementTimes") as Dictionary<string, object>;
                foreach (var (bitId, bitObj) in bits.OrderBy(b => int.TryParse(b.Key, out var n) ? n : 0))
                {
                    if (bitObj is not Dictionary<string, object> bit || !int.TryParse(bitId, out var index)) continue;
                    var display = bit.GetValueOrDefault("display") as Dictionary<string, object>;
                    string name = Localized(display?.GetValueOrDefault("name")) ?? bit.GetValueOrDefault("name") as string ?? "Achievement";
                    string desc = Localized(display?.GetValueOrDefault("desc")) ?? "";
                    bool hidden = display?.GetValueOrDefault("hidden") is int h && h != 0 || display?.GetValueOrDefault("hidden") is "1";
                    bool unlocked = (data >> index & 1) == 1;
                    DateTimeOffset? at = unlocked && times?.GetValueOrDefault(bitId) is int t && t > 0 ? DateTimeOffset.FromUnixTimeSeconds((uint)t) : null;
                    list.Add(new Achievement(name, desc, unlocked, at, hidden));
                }
            }
            return list.Count > 0 ? list : null;

            static string? Localized(object? node) => node switch
            {
                string s => s,
                Dictionary<string, object> langs => langs.GetValueOrDefault("english") as string ?? langs.Values.OfType<string>().FirstOrDefault(),
                _ => null,
            };
        }

        // ── Epic achievements ──────────────────────────────────────────

        // Epic's store API, as the Epic Games Launcher uses it (not a documented API): the game's achievement list by its
        // sandbox (catalog namespace), and your unlocks in it, with the Legendary sign-in Scarlett already has.
        private const string EpicGraphQl = "https://launcher.store.epicgames.com/graphql";
        private const string EpicListQuery = "query($sandboxId:String!,$locale:String){Achievement{productAchievementsRecordBySandbox(sandboxId:$sandboxId,locale:$locale){achievements{achievement{name hidden unlockedDisplayName unlockedDescription}}}}}";
        private const string EpicMineQuery = "query($epicAccountId:String!,$sandboxId:String!){PlayerAchievement{playerAchievementGameRecordsBySandbox(epicAccountId:$epicAccountId,sandboxId:$sandboxId){records{playerAchievements{playerAchievement{achievementName unlocked unlockDate}}}}}}";
        private static readonly System.Net.Http.HttpClient EpicHttp = new() { Timeout = TimeSpan.FromSeconds(15) };
        private static readonly ConcurrentDictionary<string, (DateTime Fetched, List<Achievement>? List)> _epic = new();
        private static readonly ConcurrentDictionary<string, byte> _epicLoading = new();
        private static readonly TimeSpan EpicFresh = TimeSpan.FromMinutes(10);

        /// <summary>What's known now; fetches in the background (and raises Changed) when it's missing or old.</summary>
        private static List<Achievement>? EpicAchievements(Game g)
        {
            string key = g.SourceId;
            _epic.TryGetValue(key, out var hit);
            if ((hit.Fetched == default || DateTime.UtcNow - hit.Fetched > EpicFresh) && _epicLoading.TryAdd(key, 0))
                _ = Task.Run(async () =>
                {
                    List<Achievement>? list = hit.List;
                    try { list = await FetchEpicAchievementsAsync(g); }
                    catch (Exception ex) { DebugLogger.Log($"[Achievements] Epic {g.Name}: {ex.GetType().Name} {ex.Message}"); }
                    finally
                    {
                        _epic[key] = (DateTime.UtcNow, list);
                        _epicLoading.TryRemove(key, out _);
                    }
                    if (list != null) Changed?.Invoke();
                });
            return hit.List;
        }

        private static async Task<List<Achievement>?> FetchEpicAchievementsAsync(Game g)
        {
            if (EpicNamespace(g) is not string sandbox) return null;
            if (await EpicFriends.SessionAsync() is not { } session) return null;
            var (token, account) = session;
            using var defs = await EpicQueryAsync(token, EpicListQuery, new() { ["sandboxId"] = sandbox, ["locale"] = "en-US" });
            var list = defs.RootElement.GetProperty("data").GetProperty("Achievement").GetProperty("productAchievementsRecordBySandbox");
            if (!list.TryGetProperty("achievements", out var items) || items.ValueKind != JsonValueKind.Array) return null;

            var mine = new Dictionary<string, DateTimeOffset?>();
            using (var me = await EpicQueryAsync(token, EpicMineQuery, new() { ["epicAccountId"] = account, ["sandboxId"] = sandbox }))
            {
                var records = me.RootElement.GetProperty("data").GetProperty("PlayerAchievement").GetProperty("playerAchievementGameRecordsBySandbox");
                if (records.TryGetProperty("records", out var recs) && recs.ValueKind == JsonValueKind.Array)
                    foreach (var rec in recs.EnumerateArray())
                        foreach (var pa in rec.GetProperty("playerAchievements").EnumerateArray())
                        {
                            var a = pa.GetProperty("playerAchievement");
                            if (a.GetProperty("unlocked").GetBoolean())
                                mine[a.GetProperty("achievementName").GetString()!] =
                                    DateTimeOffset.TryParse(a.GetProperty("unlockDate").GetString(), out var at) ? at : null;
                        }
            }

            var result = new List<Achievement>();
            foreach (var item in items.EnumerateArray())
            {
                var a = item.GetProperty("achievement");
                string id = a.GetProperty("name").GetString() ?? "";
                bool unlocked = mine.TryGetValue(id, out var when);
                result.Add(new Achievement(Str(a, "unlockedDisplayName") ?? id, Str(a, "unlockedDescription") ?? "", unlocked, when,
                    a.TryGetProperty("hidden", out var h) && h.ValueKind == JsonValueKind.True));
            }
            DebugLogger.Log($"[Achievements] Epic {g.Name}: {mine.Count} of {result.Count}");
            return result.Count > 0 ? result : null;

            static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
        }

        private static async Task<JsonDocument> EpicQueryAsync(string token, string query, Dictionary<string, string> variables)
        {
            var body = new System.Text.Json.Nodes.JsonObject
            {
                ["query"] = query,
                ["variables"] = new System.Text.Json.Nodes.JsonObject(variables.Select(v => new KeyValuePair<string, System.Text.Json.Nodes.JsonNode?>(v.Key, v.Value))),
            };
            using var request = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Post, EpicGraphQl)
            {
                Content = new System.Net.Http.StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
            };
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("bearer", token);
            request.Headers.UserAgent.ParseAdd("EpicGamesLauncher/16.0.0");
            using var response = await EpicHttp.SendAsync(request);
            response.EnsureSuccessStatusCode();
            return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        }

        /// <summary>The game's catalog namespace (Epic's achievement sandbox): from its launch link, Legendary, or the Epic launcher.</summary>
        private static string? EpicNamespace(Game g)
        {
            const string prefix = "com.epicgames.launcher://apps/";
            if (g.LaunchTarget?.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) == true)
            {
                var parts = Uri.UnescapeDataString(g.LaunchTarget[prefix.Length..].Split('?')[0]).Split(':');
                if (parts.Length == 3 && parts[0].Length > 0) return parts[0];
            }
            try
            {
                var meta = Path.Combine(Downloads.Legendary.ConfigDir, "metadata", g.SourceId + ".json");
                if (File.Exists(meta))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(meta));
                    if (doc.RootElement.TryGetProperty("metadata", out var m) && m.TryGetProperty("namespace", out var ns) && ns.GetString() is { Length: > 0 } n) return n;
                }
                var manifests = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Epic", "EpicGamesLauncher", "Data", "Manifests");
                if (Directory.Exists(manifests))
                    foreach (var item in Directory.EnumerateFiles(manifests, "*.item"))
                    {
                        using var doc = JsonDocument.Parse(File.ReadAllText(item));
                        var r = doc.RootElement;
                        if (r.TryGetProperty("AppName", out var app) && app.GetString() == g.SourceId
                            && r.TryGetProperty("CatalogNamespace", out var ns) && ns.GetString() is { Length: > 0 } n) return n;
                    }
            }
            catch (Exception ex) { DebugLogger.Log($"[Achievements] Epic namespace for {g.Name}: {ex.Message}"); }
            return null;
        }

        // ── Steam account files ────────────────────────────────────────

        /// <summary>The signed-in Steam account's folder number (userdata\&lt;n&gt;): the one whose config changed last.</summary>
        private static string? SteamAccount() => SteamConfig() is string c ? new DirectoryInfo(c).Parent?.Parent?.Name : null;

        private static string? SteamConfig()
        {
            if (GameSources.SteamPath() is not string steam) return null;
            var userdata = Path.Combine(steam, "userdata");
            if (!Directory.Exists(userdata)) return null;
            return Directory.EnumerateDirectories(userdata)
                .Select(d => Path.Combine(d, "config", "localconfig.vdf"))
                .Where(File.Exists)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
        }

        // ── Files ──────────────────────────────────────────────────────

        private static Dictionary<string, long> Load(string path)
        {
            try
            {
                if (File.Exists(path))
                    return JsonSerializer.Deserialize(File.ReadAllText(path), ScarlettJsonContext.Default.DictionaryStringInt64) ?? new();
            }
            catch (Exception ex) { DebugLogger.Log($"[Playtime] read {Path.GetFileName(path)} failed: {ex.Message}"); }
            return new();
        }

        private static void Store(string path, Dictionary<string, long> data)
        {
            try { File.WriteAllText(path, JsonSerializer.Serialize(data, ScarlettJsonContext.Default.DictionaryStringInt64)); }
            catch (Exception ex) { DebugLogger.Log($"[Playtime] save {Path.GetFileName(path)} failed: {ex.Message}"); }
        }
    }

    /// <summary>Valve's binary KeyValues (Steam's appcache files): nested dictionaries of strings and numbers.</summary>
    internal static class BinaryKv
    {
        public static Dictionary<string, object> Parse(byte[] b)
        {
            int i = 0;
            return Node(b, ref i);
        }

        private static Dictionary<string, object> Node(byte[] b, ref int i)
        {
            var d = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            while (i < b.Length)
            {
                byte type = b[i++];
                if (type is 8 or 11) return d;   // end of this node
                string key = Text(b, ref i);
                object value = type switch
                {
                    0 => Node(b, ref i),
                    1 => Text(b, ref i),
                    2 or 4 or 6 => BitConverter.ToInt32(b, (i += 4) - 4),
                    3 => BitConverter.ToSingle(b, (i += 4) - 4),
                    7 or 10 => BitConverter.ToInt64(b, (i += 8) - 8),
                    _ => throw new InvalidDataException($"unknown value type {type} at {i}"),
                };
                d[key] = value;
            }
            return d;
        }

        private static string Text(byte[] b, ref int i)
        {
            int end = Array.IndexOf(b, (byte)0, i);
            if (end < 0) throw new InvalidDataException("unterminated string");
            var s = Encoding.UTF8.GetString(b, i, end - i);
            i = end + 1;
            return s;
        }
    }
}
