using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Scarlett.Services.Downloads
{
    /// <summary>A Steam remote-install call's outcome, kept apart so the installer can say why it fell back.</summary>
    internal enum SteamRemoteStatus { Ok, NotSignedIn, NoMatchingPc, HttpError }

    internal sealed record SteamRemoteResult<T>(SteamRemoteStatus Status, T? Value, string Detail);

    /// <summary>One signed-in Steam client (IClientCommService/GetAllClientLogonInfo).</summary>
    internal sealed record SteamClientSession(ulong InstanceId, string MachineName, string OsName, string OsType, string DeviceType, string Realm, string ProtocolVersion);

    /// <summary>Which session is this PC: InstanceId only when exactly one machine name matches.</summary>
    internal sealed record SteamSessionMatch(ulong? InstanceId, IReadOnlyList<string> MachineNames, int Matches);

    /// <summary>One app in GetClientAppList.</summary>
    internal sealed record SteamClientApp(
        uint AppId, string Name, string AppType, int NumDownloading, ulong BytesDownloadRate, ulong BytesDownloaded, ulong BytesToDownload,
        bool AutoUpdate, bool Installed, bool DownloadPaused, bool Changing, ulong BytesStaged, ulong BytesToStage, ulong BytesRequired,
        long EstimatedSecondsRemaining, int QueuePosition, bool Uninstalling, bool Running, int UpdatePercentage)
    {
        /// <summary>Steam has the app in its download queue or is working on it.</summary>
        public bool InSteamsQueue => Changing || NumDownloading > 0 || QueuePosition >= 0 || BytesToDownload > 0 || BytesDownloaded > 0;
    }

    internal sealed record SteamRunningGame(uint AppId, string Info, long SecondsRunning);

    internal sealed record SteamClientAppList(ulong BytesAvailable, IReadOnlyList<SteamClientApp> Apps, string? MachineName, IReadOnlyList<SteamRunningGame> RunningGames);

    /// <summary>Why the remote route wasn't used (None: it was).</summary>
    internal enum SteamRemoteFallback { None, SteamNotRunning, NoAccount, NotSignedIn, SessionsFailed, NoMatchingPc, InstallFailed }

    /// <summary>After InstallClientApp was accepted: what to do while waiting for Steam to take the game on.</summary>
    internal enum SteamRemoteWait { Monitor, Wait, WaitLonger, Fail }

    /// <summary>
    /// The pure side of installing through the running Steam client (IClientCommService, undocumented by Valve: field
    /// names from SteamDatabase/Protobufs webui/service_clientcomm.proto). Parsing is lenient: the Web API wraps results
    /// in {"response":{…}}, uint64s come as strings or numbers, and false/0 fields are often left out. No WinUI here.
    /// </summary>
    internal static class SteamRemoteData
    {
        /// <summary>How long Steam gets to show it took the game on, and how long more before the job fails (never falls back).</summary>
        public static readonly TimeSpan ManifestWait = TimeSpan.FromSeconds(45), LongWait = TimeSpan.FromMinutes(4);

        // ── uint64 without doubles ──────────────────────────────────────

        public static ulong? U64(JsonElement e) => e.ValueKind switch
        {
            JsonValueKind.Number when e.TryGetUInt64(out ulong n) => n,
            JsonValueKind.String when ulong.TryParse(e.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out ulong s) => s,
            _ => null,
        };

        public static string Format(ulong value) => value.ToString(CultureInfo.InvariantCulture);

        private static ulong U64(JsonElement o, string name) => o.TryGetProperty(name, out var e) && U64(e) is ulong v ? v : 0;

        private static long I64(JsonElement o, string name, long fallback = 0) =>
            !o.TryGetProperty(name, out var e) ? fallback
            : e.ValueKind == JsonValueKind.Number && e.TryGetInt64(out long n) ? n
            : e.ValueKind == JsonValueKind.String && long.TryParse(e.GetString(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long s) ? s
            : fallback;

        private static bool Bool(JsonElement o, string name) =>
            o.TryGetProperty(name, out var e) && (e.ValueKind == JsonValueKind.True || e.ValueKind == JsonValueKind.Number && e.TryGetInt64(out long n) && n != 0);

        private static string Text(JsonElement o, string name) =>
            !o.TryGetProperty(name, out var e) ? "" : e.ValueKind == JsonValueKind.String ? e.GetString() ?? "" : e.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? "" : e.GetRawText();

        /// <summary>The object inside {"response":…}, or the root when there is no wrapper.</summary>
        private static JsonElement? Response(JsonDocument doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (root.TryGetProperty("response", out var r)) return r.ValueKind == JsonValueKind.Object ? r : null;
            return root;
        }

        // ── Responses ───────────────────────────────────────────────────

        /// <summary>GetAllClientLogonInfo. Null when the body isn't a response; sessions without an instance id are skipped.</summary>
        public static List<SteamClientSession>? ParseSessions(string? body)
        {
            try
            {
                using var doc = JsonDocument.Parse(body ?? "");
                if (Response(doc) is not JsonElement r) return null;
                var list = new List<SteamClientSession>();
                if (!r.TryGetProperty("sessions", out var sessions) || sessions.ValueKind != JsonValueKind.Array) return list;
                foreach (var s in sessions.EnumerateArray())
                {
                    if (s.ValueKind != JsonValueKind.Object || !s.TryGetProperty("client_instanceid", out var idElement) || U64(idElement) is not ulong id || id == 0) continue;
                    list.Add(new(id, Text(s, "machine_name"), Text(s, "os_name"), Text(s, "os_type"), Text(s, "device_type"), Text(s, "realm"), Text(s, "protocol_version")));
                }
                return list;
            }
            catch (JsonException) { return null; }
        }

        /// <summary>GetClientAppList. Null when the body isn't a response.</summary>
        public static SteamClientAppList? ParseAppList(string? body)
        {
            try
            {
                using var doc = JsonDocument.Parse(body ?? "");
                if (Response(doc) is not JsonElement r) return null;
                var apps = new List<SteamClientApp>();
                if (r.TryGetProperty("apps", out var array) && array.ValueKind == JsonValueKind.Array)
                    foreach (var a in array.EnumerateArray())
                    {
                        if (a.ValueKind != JsonValueKind.Object) continue;
                        ulong id = U64(a, "appid");
                        if (id == 0 || id > uint.MaxValue) continue;
                        apps.Add(new((uint)id, Text(a, "app"), Text(a, "app_type"), (int)I64(a, "num_downloading"), U64(a, "bytes_download_rate"),
                            U64(a, "bytes_downloaded"), U64(a, "bytes_to_download"), Bool(a, "auto_update"), Bool(a, "installed"), Bool(a, "download_paused"),
                            Bool(a, "changing"), U64(a, "bytes_staged"), U64(a, "bytes_to_stage"), U64(a, "bytes_required"),
                            I64(a, "estimated_seconds_remaining"), (int)I64(a, "queue_position", -1), Bool(a, "uninstalling"), Bool(a, "running"),
                            (int)I64(a, "update_percentage")));
                    }
                string? machine = null;
                var running = new List<SteamRunningGame>();
                if (r.TryGetProperty("client_info", out var info) && info.ValueKind == JsonValueKind.Object)
                {
                    machine = Text(info, "machine_name");
                    if (info.TryGetProperty("running_games", out var games) && games.ValueKind == JsonValueKind.Array)
                        foreach (var g in games.EnumerateArray())
                            if (g.ValueKind == JsonValueKind.Object && U64(g, "appid") is var gid && gid > 0 && gid <= uint.MaxValue)
                                running.Add(new((uint)gid, Text(g, "extra_info"), I64(g, "time_running_sec")));
                }
                return new(U64(r, "bytes_available"), apps, machine, running);
            }
            catch (JsonException) { return null; }
        }

        // ── This PC ─────────────────────────────────────────────────────

        /// <summary>The session whose machine_name is this PC's name, ignoring case. None, or more than one, means no match.</summary>
        public static SteamSessionMatch MatchThisPc(IReadOnlyList<SteamClientSession> sessions, string machineName)
        {
            var names = sessions.Select(s => s.MachineName).ToList();
            var matches = sessions.Where(s => string.Equals(s.MachineName.Trim(), machineName.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            return new(matches.Count == 1 ? matches[0].InstanceId : null, names, matches.Count);
        }

        // ── Requests ────────────────────────────────────────────────────

        /// <summary>
        /// A write method's fields as input_json (Steam's alternative to plain form fields): 64-bit ids as strings, so
        /// nothing goes through a double; other numbers as numbers.
        /// </summary>
        public static string InputJson(IEnumerable<(string Name, string Value)> fields)
        {
            var sb = new StringBuilder("{");
            bool first = true;
            foreach (var (name, value) in fields)
            {
                if (!first) sb.Append(',');
                first = false;
                sb.Append('"').Append(JsonEncodedText.Encode(name)).Append("\":");
                bool small = value.Length > 0 && value.Length <= 9 && value.All(char.IsAsciiDigit);
                if (small) sb.Append(value);
                else sb.Append('"').Append(JsonEncodedText.Encode(value)).Append('"');
            }
            return sb.Append('}').ToString();
        }

        // ── Decisions ───────────────────────────────────────────────────

        /// <summary>Whether the remote route goes ahead (None), or the first reason it can't. Null steps weren't reached.</summary>
        public static SteamRemoteFallback Route(bool steamRunning, bool hasAccount, SteamRemoteStatus? sessions, SteamSessionMatch? match, SteamRemoteStatus? install)
        {
            if (!steamRunning) return SteamRemoteFallback.SteamNotRunning;
            if (!hasAccount) return SteamRemoteFallback.NoAccount;
            if (sessions is not SteamRemoteStatus s) return SteamRemoteFallback.SessionsFailed;
            if (s == SteamRemoteStatus.NotSignedIn) return SteamRemoteFallback.NotSignedIn;
            if (s != SteamRemoteStatus.Ok) return SteamRemoteFallback.SessionsFailed;
            if (match?.InstanceId == null) return SteamRemoteFallback.NoMatchingPc;
            if (install is not SteamRemoteStatus i) return SteamRemoteFallback.InstallFailed;
            if (i == SteamRemoteStatus.NotSignedIn) return SteamRemoteFallback.NotSignedIn;
            return i == SteamRemoteStatus.Ok ? SteamRemoteFallback.None : SteamRemoteFallback.InstallFailed;
        }

        public static SteamRemoteWait AfterInstall(TimeSpan waited, bool steamHasIt) =>
            steamHasIt ? SteamRemoteWait.Monitor
            : waited < ManifestWait ? SteamRemoteWait.Wait
            : waited < LongWait ? SteamRemoteWait.WaitLonger
            : SteamRemoteWait.Fail;

        // ── Manifests ───────────────────────────────────────────────────

        private static readonly Regex Pair = new("\"(?<k>[^\"]+)\"[ \\t]+\"(?<v>[^\"]*)\"", RegexOptions.Compiled);

        /// <summary>A manifest's key/value pairs (first occurrence of each key, any depth), case-insensitive keys.</summary>
        public static Dictionary<string, string> ManifestFields(string? text)
        {
            var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (text == null) return fields;
            foreach (Match m in Pair.Matches(text)) fields.TryAdd(m.Groups["k"].Value, m.Groups["v"].Value);
            return fields;
        }

        /// <summary>The values Scarlett's own manifest (the old method) starts with; Steam changes them once it loads it.</summary>
        private static readonly (string Key, string Value)[] StubValues =
        {
            ("StateFlags", "1026"), ("buildid", "0"), ("LastUpdated", "0"), ("SizeOnDisk", "0"), ("BytesToDownload", "0"), ("BytesDownloaded", "0"),
        };

        /// <summary>The manifest is Scarlett's own, for this app, exactly as written, so Steam never loaded it.</summary>
        public static bool IsUntouchedStub(string? text, string appId)
        {
            var f = ManifestFields(text);
            return f.TryGetValue("appid", out var id) && id == appId
                && StubValues.All(p => f.TryGetValue(p.Key, out var v) && v == p.Value);
        }

        /// <summary>Steam's result code for "not enough disk space" (the manifest's UpdateResult).</summary>
        public const int DiskFull = 12;

        /// <summary>
        /// Steam gave up on the download: its manifest shows the update paused (state flag 512) with an error result, e.g.
        /// 12 when the disk is too full. Null while it is installed, still going, or stopped for something that isn't a
        /// failure (paused or canceled by the user, suspended while a game runs, busy: results 2, 3, 4, 16, 19, 20).
        /// </summary>
        public static int? SteamGaveUp(string? manifest)
        {
            var f = ManifestFields(manifest);
            if (!f.TryGetValue("StateFlags", out var s) || !int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out int flags)) return null;
            if (!f.TryGetValue("UpdateResult", out var r) || !int.TryParse(r, NumberStyles.None, CultureInfo.InvariantCulture, out int result)) return null;
            if ((flags & 4) != 0 || (flags & 512) == 0) return null;
            return result is 0 or 2 or 3 or 4 or 16 or 19 or 20 ? null : result;
        }

        /// <summary>The space the update needs according to the manifest (what Steam stages, else what it downloads); 0 when unknown.</summary>
        public static ulong BytesNeeded(string? manifest)
        {
            var f = ManifestFields(manifest);
            ulong Read(string key) => f.TryGetValue(key, out var v) && ulong.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out ulong n) ? n : 0;
            return Math.Max(Read("BytesToStage"), Read("BytesToDownload"));
        }

        /// <summary>
        /// Evidence Steam has taken the game on after InstallClientApp: its client reports the app in its queue, or the
        /// manifest is Steam's (a real build id, other state flags with byte counts, or content that changed since the
        /// call). Our own untouched manifest, there before the call or appearing after it, never counts.
        /// </summary>
        public static bool SteamHasIt(string? manifestNow, string? manifestAtInstall, string appId, SteamClientApp? app)
        {
            if (app != null && (app.InSteamsQueue || app.Installed)) return true;
            if (manifestNow == null) return false;
            if (manifestAtInstall != null && manifestNow != manifestAtInstall) return true; // changed since the call: only Steam writes it now
            if (manifestAtInstall == null && !IsUntouchedStub(manifestNow, appId)) return true;
            var f = ManifestFields(manifestNow);
            if (f.TryGetValue("buildid", out var build) && build != "0" && build.Length > 0) return true;
            bool bytes = new[] { "BytesToDownload", "BytesDownloaded", "SizeOnDisk" }.Any(k => f.TryGetValue(k, out var v) && v != "0" && v.Length > 0);
            return f.TryGetValue("StateFlags", out var flags) && flags != "1026" && bytes;
        }
    }
}
