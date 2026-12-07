using Scarlett.Services.Library;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Scarlett.Services.Downloads
{
    /// <summary>
    /// Developer check of Steam's remote-install service without installing anything. A file named dev-steam-remote in
    /// LocalState, holding "sessions" or "apps &lt;appid&gt;", is read (and deleted) once the Steam session has been loaded
    /// after startup; the answers go to the log as [SteamRemote] lines. Read-only calls only.
    /// </summary>
    internal static class SteamRemoteProbe
    {
        private static bool _ran;

        public static void RunIfAsked()
        {
            if (_ran) return;
            _ran = true;
            string command;
            try
            {
                var flag = Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "dev-steam-remote");
                if (!File.Exists(flag)) return;
                command = File.ReadAllText(flag).Trim();
                File.Delete(flag);
            }
            catch (Exception ex) { DebugLogger.Log($"[SteamRemote] probe file unreadable: {ex.Message}"); return; }
            _ = RunAsync(command);
        }

        private static async Task RunAsync(string command)
        {
            try
            {
                var parts = command.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                string? appId = parts is ["apps", var id] && uint.TryParse(id, out _) ? id : null;
                if (parts is not ["sessions"] && appId == null)
                {
                    DebugLogger.Log($"[SteamRemote] probe: unknown command '{command}' (use: sessions, or apps <appid>)");
                    return;
                }
                DebugLogger.Log($"[SteamRemote] probe: {command}");
                if (SteamRemoteClient.Account is not string user) { DebugLogger.Log("[SteamRemote] no Steam account on this PC or linked in Scarlett"); return; }

                var sessions = await SteamRemoteClient.SessionsAsync(user);
                DebugLogger.Log($"[SteamRemote] token from {SteamCommunity.TokenSource ?? "nowhere"} ({SteamCommunity.TokenState})");
                DebugLogger.Log($"[SteamRemote] sessions: {sessions.Status}, {sessions.Detail}");
                if (sessions.Value == null) return;
                foreach (var s in sessions.Value)
                    DebugLogger.Log($"[SteamRemote]   session {s.InstanceId}: machine '{s.MachineName}', os '{s.OsName}' (type {s.OsType}), device type {s.DeviceType}, realm {s.Realm}, protocol {s.ProtocolVersion}");
                var match = SteamRemoteData.MatchThisPc(sessions.Value, Environment.MachineName);
                DebugLogger.Log($"[SteamRemote] this PC '{Environment.MachineName}' vs Steam [{string.Join(", ", match.MachineNames.Select(n => $"'{n}'"))}]: "
                    + (match.InstanceId is ulong found ? $"matched session {found}" : match.Matches > 1 ? "more than one match, unusable" : "no match"));
                if (appId == null || match.InstanceId is not ulong instance) return;

                var list = await SteamRemoteClient.AppListAsync(user, instance, appId);
                DebugLogger.Log($"[SteamRemote] app list: {list.Status}, {list.Detail}");
                if (list.Value == null) return;
                DebugLogger.Log($"[SteamRemote] client '{list.Value.MachineName}', bytes available {list.Value.BytesAvailable}, apps returned {list.Value.Apps.Count}");
                foreach (var a in list.Value.Apps.Where(a => a.AppId.ToString() == appId))
                    DebugLogger.Log($"[SteamRemote]   {a.AppId} '{a.Name}' ({a.AppType}): installed {a.Installed}, changing {a.Changing}, running {a.Running}, "
                        + $"uninstalling {a.Uninstalling}, auto update {a.AutoUpdate}, paused {a.DownloadPaused}, queue {a.QueuePosition}, downloading {a.NumDownloading}, "
                        + $"rate {a.BytesDownloadRate} B/s, downloaded {a.BytesDownloaded} of {a.BytesToDownload}, staged {a.BytesStaged} of {a.BytesToStage}, "
                        + $"required {a.BytesRequired}, {a.EstimatedSecondsRemaining} s left, update {a.UpdatePercentage}%");
                if (!list.Value.Apps.Any(a => a.AppId.ToString() == appId)) DebugLogger.Log($"[SteamRemote]   {appId} isn't in the list");
                DebugLogger.Log($"[SteamRemote] running games: [{string.Join(", ", list.Value.RunningGames.Select(g => $"{g.AppId} '{g.Info}' {g.SecondsRunning} s"))}]");
            }
            catch (Exception ex) { DebugLogger.Log($"[SteamRemote] probe failed: {ex.GetType().Name} {ex.Message}"); }
        }
    }
}
