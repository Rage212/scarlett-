using Scarlett.Services.Library;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Downloads
{
    /// <summary>
    /// Steam's remote-install web service (IClientCommService on api.steampowered.com, what the Steam mobile app and the
    /// store use to install on a PC), called with the signed-in session's Web API token from <see cref="SteamCommunity"/>.
    /// Read methods are GET; write methods are POST, as form fields, or input_json when Steam answers 400 to those
    /// (whichever worked is remembered and logged). Never logs a token or a URL.
    /// </summary>
    internal static class SteamRemoteClient
    {
        private const string Api = "https://api.steampowered.com/IClientCommService/";
        private static bool _postAsJson;

        /// <summary>The Steam account to use: the one signed in to the Steam client on this PC, else Scarlett's Steam link.</summary>
        public static string? Account => SteamCommunity.LocalUserId() ?? SettingsStore.Data.LinkedSteamId;

        public static async Task<SteamRemoteResult<List<SteamClientSession>>> SessionsAsync(string user, CancellationToken ct = default)
        {
            var result = await GetAsync(user, "GetAllClientLogonInfo", Array.Empty<(string, string)>(), ct);
            if (result.Status != SteamRemoteStatus.Ok) return new(result.Status, null, result.Detail);
            return SteamRemoteData.ParseSessions(result.Value) is { } sessions
                ? new(SteamRemoteStatus.Ok, sessions, result.Detail)
                : new(SteamRemoteStatus.HttpError, null, result.Detail + ", unreadable answer");
        }

        /// <summary>This PC's session: Ok with its instance id, or NoMatchingPc (the names seen are in Detail).</summary>
        public static async Task<SteamRemoteResult<ulong?>> ThisPcAsync(string user, CancellationToken ct = default)
        {
            var sessions = await SessionsAsync(user, ct);
            if (sessions.Status != SteamRemoteStatus.Ok) return new(sessions.Status, null, sessions.Detail);
            var match = SteamRemoteData.MatchThisPc(sessions.Value!, Environment.MachineName);
            string seen = $"this PC is '{Environment.MachineName}', Steam sees [{string.Join(", ", match.MachineNames.Select(n => $"'{n}'"))}]";
            return match.InstanceId is ulong id
                ? new(SteamRemoteStatus.Ok, id, seen)
                : new(SteamRemoteStatus.NoMatchingPc, null, match.Matches > 1 ? $"{seen}: more than one matches" : $"{seen}: none matches");
        }

        public static async Task<SteamRemoteResult<SteamClientAppList>> AppListAsync(string user, ulong instance, string appId, CancellationToken ct = default)
        {
            var result = await GetAsync(user, "GetClientAppList", new[]
            {
                ("fields", "all"), ("filters", "none"), ("client_instanceid", SteamRemoteData.Format(instance)),
                ("include_client_info", "true"), ("language", "english"), ("filter_appids[0]", appId),
            }, ct);
            if (result.Status != SteamRemoteStatus.Ok) return new(result.Status, null, result.Detail);
            return SteamRemoteData.ParseAppList(result.Value) is { } list
                ? new(SteamRemoteStatus.Ok, list, result.Detail)
                : new(SteamRemoteStatus.HttpError, null, result.Detail + ", unreadable answer");
        }

        public static Task<SteamRemoteResult<string>> InstallAsync(string user, ulong instance, string appId, CancellationToken ct = default) =>
            PostAsync(user, "InstallClientApp", new[] { ("appid", appId), ("client_instanceid", SteamRemoteData.Format(instance)) }, ct);

        /// <summary>action 1 resumes downloading, 0 pauses. Not used by the installer yet.</summary>
        public static Task<SteamRemoteResult<string>> SetUpdateStateAsync(string user, ulong instance, string appId, bool resume, CancellationToken ct = default) =>
            PostAsync(user, "SetClientAppUpdateState", new[] { ("appid", appId), ("action", resume ? "1" : "0"), ("client_instanceid", SteamRemoteData.Format(instance)) }, ct);

        public static Task<SteamRemoteResult<string>> UninstallAsync(string user, ulong instance, string appId, CancellationToken ct = default) =>
            PostAsync(user, "UninstallClientApp", new[] { ("appid", appId), ("client_instanceid", SteamRemoteData.Format(instance)) }, ct);

        private static async Task<SteamRemoteResult<string>> GetAsync(string user, string method, IEnumerable<(string Name, string Value)> fields, CancellationToken ct)
        {
            string query = string.Concat(fields.Select(f => $"&{Uri.EscapeDataString(f.Name)}={Uri.EscapeDataString(f.Value)}"));
            var result = await SteamCommunity.WebApiAsync(user, token =>
                new HttpRequestMessage(HttpMethod.Get, $"{Api}{method}/v1/?access_token={Uri.EscapeDataString(token)}{query}"), ct);
            return Map(method, result);
        }

        private static async Task<SteamRemoteResult<string>> PostAsync(string user, string method, (string Name, string Value)[] fields, CancellationToken ct)
        {
            bool asJson = _postAsJson;
            var result = await SteamCommunity.WebApiAsync(user, token => Post(method, token, fields, asJson), ct);
            if (result.Status == SteamCommunity.WebApiStatus.HttpError && result.HttpStatus == 400)
            {
                asJson = !asJson;
                DebugLogger.Log($"[SteamRemote] {method}: HTTP 400 with {(asJson ? "form fields" : "input_json")}; trying {(asJson ? "input_json" : "form fields")}");
                result = await SteamCommunity.WebApiAsync(user, token => Post(method, token, fields, asJson), ct);
                if (result.Status == SteamCommunity.WebApiStatus.Ok)
                {
                    _postAsJson = asJson;
                    DebugLogger.Log($"[SteamRemote] {method} works with {(asJson ? "input_json" : "form fields")}");
                }
            }
            return Map(method, result);
        }

        private static HttpRequestMessage Post(string method, string token, (string Name, string Value)[] fields, bool asJson)
        {
            var body = asJson
                ? new[] { new KeyValuePair<string, string>("input_json", SteamRemoteData.InputJson(fields)) }
                : fields.Select(f => new KeyValuePair<string, string>(f.Name, f.Value)).ToArray();
            return new HttpRequestMessage(HttpMethod.Post, $"{Api}{method}/v1/?access_token={Uri.EscapeDataString(token)}")
            {
                Content = new FormUrlEncodedContent(body),
            };
        }

        private static SteamRemoteResult<string> Map(string method, SteamCommunity.WebApiResult result) => result.Status switch
        {
            SteamCommunity.WebApiStatus.Ok => new(SteamRemoteStatus.Ok, result.Body, $"{method}: {result.Detail}"),
            SteamCommunity.WebApiStatus.NotSignedIn or SteamCommunity.WebApiStatus.Unauthorized => new(SteamRemoteStatus.NotSignedIn, null, $"{method}: not signed in ({result.Detail})"),
            _ => new(SteamRemoteStatus.HttpError, null, $"{method}: {result.Detail}"),
        };
    }
}
