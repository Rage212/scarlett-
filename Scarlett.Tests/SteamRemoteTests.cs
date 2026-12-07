using Scarlett.Services.Downloads;
using Scarlett.Services.Library;
using System;
using System.Collections.Generic;
using System.Text;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class SteamWebTokenTests
    {
        private static readonly DateTimeOffset Now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

        private static string B64(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        private static string Jwt(string payload) => $"{B64("{\"typ\":\"JWT\",\"alg\":\"EdDSA\"}")}.{B64(payload)}.c2ln";
        private static string Expiring(DateTimeOffset at) => Jwt($"{{\"iss\":\"steam\",\"sub\":\"76561198000000000\",\"aud\":[\"web:community\"],\"exp\":{at.ToUnixTimeSeconds()}}}");

        [Fact]
        public void ReadsTheExpiry() => Assert.Equal(Now.AddHours(20), SteamWebToken.Expiry(Expiring(Now.AddHours(20))));

        [Fact]
        public void AValidTokenIsUsable()
        {
            Assert.Equal(SteamTokenState.Valid, SteamWebToken.State(Expiring(Now.AddHours(20)), Now));
            Assert.True(SteamWebToken.Usable(Expiring(Now.AddMinutes(11)), Now));
        }

        [Fact]
        public void AnExpiredTokenIsNot()
        {
            Assert.Equal(SteamTokenState.Expired, SteamWebToken.State(Expiring(Now.AddHours(-3)), Now));
            Assert.False(SteamWebToken.Usable(Expiring(Now.AddHours(-3)), Now));
            Assert.Equal("expired 3 h 0 min ago", SteamWebToken.Describe(Expiring(Now.AddHours(-3)), Now));
        }

        [Fact]
        public void ATokenExpiringWithinTenMinutesIsNot()
        {
            Assert.Equal(SteamTokenState.ExpiringSoon, SteamWebToken.State(Expiring(Now.AddMinutes(9)), Now));
            Assert.False(SteamWebToken.Usable(Expiring(Now.AddMinutes(10)), Now));
        }

        [Theory]
        [InlineData("garbage")]
        [InlineData("a.b.c")]
        [InlineData("a..c")]
        [InlineData("eyJhIjoxfQ.eyJub19leHAiOjF9.c2ln")]   // no exp
        [InlineData("eyJhIjoxfQ.bm90IGpzb24.c2ln")]         // payload isn't JSON
        public void GarbageIsUnreadable(string token)
        {
            Assert.Null(SteamWebToken.Expiry(token));
            Assert.Equal(SteamTokenState.Unreadable, SteamWebToken.State(token, Now));
            Assert.False(SteamWebToken.Usable(token, Now));
        }

        [Fact]
        public void NothingIsMissing()
        {
            Assert.Equal(SteamTokenState.Missing, SteamWebToken.State(null, Now));
            Assert.Equal(SteamTokenState.Missing, SteamWebToken.State(" ", Now));
        }

        [Fact]
        public void ReadsTheCookieForThisAccountOnly()
        {
            string token = Expiring(Now.AddHours(5));
            Assert.Equal(token, SteamWebToken.FromCookie("76561198000000000%7C%7C" + token, "76561198000000000"));
            Assert.Null(SteamWebToken.FromCookie("76561198000000001%7C%7C" + token, "76561198000000000"));
            Assert.Null(SteamWebToken.FromCookie("nonsense", "76561198000000000"));
        }

        [Fact]
        public void ReadsTheChatTokenPage()
        {
            Assert.Equal((true, "76561198000000000", "abc.def.ghi"),
                SteamWebToken.ParseClientJsToken("""{"logged_in":true,"steamid":"76561198000000000","accountid":40000000,"account_name":"x","token":"abc.def.ghi"}"""));
            Assert.Equal((false, null, null), SteamWebToken.ParseClientJsToken("""{"logged_in":false}"""));
            Assert.Equal((false, null, null), SteamWebToken.ParseClientJsToken("<html>"));
        }
    }

    public sealed class SteamRemoteDataTests
    {
        private static SteamClientSession Session(ulong id, string name) => new(id, name, "Windows 11", "20", "1", "1", "1");

        [Fact]
        public void NoSessionMatchesNothing()
        {
            var match = SteamRemoteData.MatchThisPc(new List<SteamClientSession>(), "ROG-Xbox-Ally-X");
            Assert.Null(match.InstanceId);
            Assert.Equal(0, match.Matches);
        }

        [Fact]
        public void OneSessionWithThisNameMatchesIgnoringCase()
        {
            var sessions = new List<SteamClientSession> { Session(1, "DESKTOP-PC"), Session(18446744073709551615, "rog-xbox-ally-x") };
            var match = SteamRemoteData.MatchThisPc(sessions, "ROG-Xbox-Ally-X");
            Assert.Equal(18446744073709551615UL, match.InstanceId);
            Assert.Equal(new[] { "DESKTOP-PC", "rog-xbox-ally-x" }, match.MachineNames);
        }

        [Fact]
        public void TwoSessionsWithTheSameNameAreUnusable()
        {
            var match = SteamRemoteData.MatchThisPc(new List<SteamClientSession> { Session(1, "ALLY"), Session(2, "Ally") }, "ally");
            Assert.Null(match.InstanceId);
            Assert.Equal(2, match.Matches);
        }

        [Fact]
        public void AnotherPcDoesNotMatch() =>
            Assert.Null(SteamRemoteData.MatchThisPc(new List<SteamClientSession> { Session(1, "DESKTOP-PC") }, "ROG-Xbox-Ally-X").InstanceId);

        [Fact]
        public void ParsesSessionsWithIdsAsStringsOrNumbers()
        {
            var sessions = SteamRemoteData.ParseSessions("""
                {"response":{"sessions":[
                  {"client_instanceid":"9223372036854775809","protocol_version":3,"os_name":"Windows 11","machine_name":"ROG-Xbox-Ally-X","os_type":20,"device_type":1,"realm":1},
                  {"client_instanceid":12345,"machine_name":"Steam Deck","os_name":"Linux"},
                  {"machine_name":"no id"}
                ],"refetch_interval_sec":60}}
                """);
            Assert.NotNull(sessions);
            Assert.Equal(2, sessions!.Count);
            Assert.Equal(9223372036854775809UL, sessions[0].InstanceId);
            Assert.Equal("ROG-Xbox-Ally-X", sessions[0].MachineName);
            Assert.Equal("20", sessions[0].OsType);
            Assert.Equal(12345UL, sessions[1].InstanceId);
            Assert.Equal("", sessions[1].DeviceType);
        }

        [Fact]
        public void NoSessionsIsAnEmptyListAndGarbageIsNull()
        {
            Assert.Empty(SteamRemoteData.ParseSessions("""{"response":{}}""")!);
            Assert.Null(SteamRemoteData.ParseSessions("<html>"));
            Assert.Null(SteamRemoteData.ParseSessions(null));
        }

        [Fact]
        public void ParsesTheAppList()
        {
            var list = SteamRemoteData.ParseAppList("""
                {"response":{"bytes_available":"512110190592","apps":[
                  {"appid":49520,"app":"Borderlands 2","app_type":"game","num_downloading":1,"bytes_download_rate":"31457280",
                   "bytes_downloaded":"1073741824","bytes_to_download":"21474836480","auto_update":true,"changing":true,
                   "bytes_staged":"0","bytes_to_stage":"0","bytes_required":"21474836480","estimated_seconds_remaining":650,"queue_position":0},
                  {"appid":"1796470","app":"Haste","installed":true,"running":true}
                ],"client_info":{"package_version":1,"os":"Windows 11","machine_name":"ROG-Xbox-Ally-X","bytes_available":"512110190592",
                  "running_games":[{"appid":1796470,"extra_info":"","time_running_sec":"3600"}]}}}
                """);
            Assert.NotNull(list);
            Assert.Equal(512110190592UL, list!.BytesAvailable);
            Assert.Equal("ROG-Xbox-Ally-X", list.MachineName);
            var b2 = list.Apps[0];
            Assert.Equal(49520u, b2.AppId);
            Assert.Equal(21474836480UL, b2.BytesToDownload);
            Assert.Equal(1073741824UL, b2.BytesDownloaded);
            Assert.Equal(31457280UL, b2.BytesDownloadRate);
            Assert.Equal(650, b2.EstimatedSecondsRemaining);
            Assert.True(b2.Changing && b2.AutoUpdate && !b2.Installed);
            Assert.Equal(0, b2.QueuePosition);
            Assert.True(b2.InSteamsQueue);
            var haste = list.Apps[1];
            Assert.Equal(1796470u, haste.AppId);
            Assert.True(haste.Installed && haste.Running);
            Assert.Equal(-1, haste.QueuePosition); // absent: Steam's default
            Assert.False(haste.InSteamsQueue);
            Assert.Equal(1796470u, Assert.Single(list.RunningGames).AppId);
            Assert.Equal(3600, list.RunningGames[0].SecondsRunning);
        }

        [Fact]
        public void AnEmptyAppListParses()
        {
            var list = SteamRemoteData.ParseAppList("""{"response":{}}""");
            Assert.NotNull(list);
            Assert.Empty(list!.Apps);
            Assert.Null(list.MachineName);
            Assert.Null(SteamRemoteData.ParseAppList("[]"));
        }

        [Fact]
        public void BigIdsDontGoThroughDoubles()
        {
            Assert.Equal("18446744073709551615", SteamRemoteData.Format(ulong.MaxValue));
            Assert.Equal("""{"appid":49520,"client_instanceid":"9223372036854775809"}""",
                SteamRemoteData.InputJson(new[] { ("appid", "49520"), ("client_instanceid", "9223372036854775809") }));
        }

        [Theory]
        [InlineData(false, true, "Ok", 1UL, "Ok", "SteamNotRunning")]
        [InlineData(true, false, null, null, null, "NoAccount")]
        [InlineData(true, true, "NotSignedIn", null, null, "NotSignedIn")]
        [InlineData(true, true, "HttpError", null, null, "SessionsFailed")]
        [InlineData(true, true, "Ok", null, null, "NoMatchingPc")]
        [InlineData(true, true, "Ok", 7UL, "HttpError", "InstallFailed")]
        [InlineData(true, true, "Ok", 7UL, "NotSignedIn", "NotSignedIn")]
        [InlineData(true, true, "Ok", 7UL, "Ok", "None")]
        public void TheRoute(bool steamRunning, bool account, string? sessions, ulong? instance, string? install, string expected)
        {
            var match = instance == null ? new SteamSessionMatch(null, new[] { "DESKTOP-PC" }, 0) : new SteamSessionMatch(instance, new[] { "ALLY" }, 1);
            var route = SteamRemoteData.Route(steamRunning, account,
                sessions == null ? null : Enum.Parse<SteamRemoteStatus>(sessions), match,
                install == null ? null : Enum.Parse<SteamRemoteStatus>(install));
            Assert.Equal(expected, route.ToString());
        }

        [Fact]
        public void AfterInstallWaitsThenWaitsLongerThenFails()
        {
            Assert.Equal(SteamRemoteWait.Monitor, SteamRemoteData.AfterInstall(TimeSpan.FromSeconds(2), steamHasIt: true));
            Assert.Equal(SteamRemoteWait.Wait, SteamRemoteData.AfterInstall(TimeSpan.FromSeconds(30), false));
            Assert.Equal(SteamRemoteWait.WaitLonger, SteamRemoteData.AfterInstall(TimeSpan.FromMinutes(2), false));
            Assert.Equal(SteamRemoteWait.Fail, SteamRemoteData.AfterInstall(TimeSpan.FromMinutes(5), false));
            Assert.Equal(SteamRemoteWait.Monitor, SteamRemoteData.AfterInstall(TimeSpan.FromMinutes(5), true));
        }

        // The old method's manifest, as found on the Ally (Borderlands 2).
        private const string OurStub = "\"AppState\"\n{\n\t\"appid\"\t\t\"49520\"\n\t\"Universe\"\t\t\"1\"\n\t\"name\"\t\t\"Borderlands 2\"\n\t\"StateFlags\"\t\t\"1026\"\n"
            + "\t\"installdir\"\t\t\"Borderlands 2\"\n\t\"LastUpdated\"\t\t\"0\"\n\t\"SizeOnDisk\"\t\t\"0\"\n\t\"buildid\"\t\t\"0\"\n\t\"BytesToDownload\"\t\t\"0\"\n"
            + "\t\"BytesDownloaded\"\t\t\"0\"\n\t\"AutoUpdateBehavior\"\t\t\"0\"\n\t\"AllowOtherDownloadsWhileRunning\"\t\t\"0\"\n\t\"ScheduledAutoUpdate\"\t\t\"0\"\n}\n";

        private static string Steams(string flags = "1026", string build = "8571450", string toDownload = "21474836480") =>
            OurStub.Replace("\"StateFlags\"\t\t\"1026\"", $"\"StateFlags\"\t\t\"{flags}\"").Replace("\"buildid\"\t\t\"0\"", $"\"buildid\"\t\t\"{build}\"")
                   .Replace("\"BytesToDownload\"\t\t\"0\"", $"\"BytesToDownload\"\t\t\"{toDownload}\"");

        [Fact]
        public void RecognisesOurUntouchedStub()
        {
            Assert.True(SteamRemoteData.IsUntouchedStub(OurStub, "49520"));
            Assert.False(SteamRemoteData.IsUntouchedStub(OurStub, "49521"));
            Assert.False(SteamRemoteData.IsUntouchedStub(Steams(), "49520"));
            Assert.False(SteamRemoteData.IsUntouchedStub(Steams(build: "0", toDownload: "5"), "49520"));
            Assert.False(SteamRemoteData.IsUntouchedStub(OurStub.Replace("\"LastUpdated\"\t\t\"0\"", "\"LastUpdated\"\t\t\"1733400000\""), "49520"));
            Assert.False(SteamRemoteData.IsUntouchedStub(null, "49520"));
        }

        [Fact]
        public void OurUntouchedStubIsNotEvidence()
        {
            // Left over from the old method, still there when the remote install was asked for.
            Assert.False(SteamRemoteData.SteamHasIt(OurStub, OurStub, "49520", null));
            // Or written again after it: still ours, still not Steam's.
            Assert.False(SteamRemoteData.SteamHasIt(OurStub, null, "49520", null));
            Assert.False(SteamRemoteData.SteamHasIt(null, null, "49520", null));
        }

        [Fact]
        public void SteamsManifestIsEvidence()
        {
            Assert.True(SteamRemoteData.SteamHasIt(Steams(), null, "49520", null));                      // new file, Steam's values
            Assert.True(SteamRemoteData.SteamHasIt(Steams(build: "0", flags: "1030"), OurStub, "49520", null)); // flags and bytes moved
            Assert.True(SteamRemoteData.SteamHasIt(Steams(build: "123", toDownload: "0"), Steams(build: "123", toDownload: "0"), "49520", null)); // a real build id
        }

        [Fact]
        public void AChangedFileIsEvidence()
        {
            string before = Steams(build: "0", flags: "1026", toDownload: "0").Replace("\"name\"\t\t\"Borderlands 2\"", "\"name\"\t\t\"BL2\"");
            Assert.True(SteamRemoteData.SteamHasIt(OurStub.Replace("\"Universe\"\t\t\"1\"", "\"Universe\"\t\t\"1\"\n\t\"LauncherPath\"\t\t\"x\""), before, "49520", null));
        }

        [Fact]
        public void SteamsClientReportingTheAppIsEvidence()
        {
            var queued = new SteamClientApp(49520, "Borderlands 2", "game", 0, 0, 0, 0, true, false, false, false, 0, 0, 0, 0, 2, false, false, 0);
            var unknown = queued with { QueuePosition = -1 };
            Assert.True(SteamRemoteData.SteamHasIt(OurStub, OurStub, "49520", queued));
            Assert.False(SteamRemoteData.SteamHasIt(OurStub, OurStub, "49520", unknown));
            Assert.True(SteamRemoteData.SteamHasIt(null, null, "49520", unknown with { Changing = true }));
        }

        private static string Manifest(int flags, int result, string toDownload = "57100126736", string toStage = "72101130995") =>
            "\"AppState\"\n{\n\t\"appid\"\t\t\"3751950\"\n\t\"StateFlags\"\t\t\"" + flags + "\"\n\t\"UpdateResult\"\t\t\"" + result
            + "\"\n\t\"BytesToDownload\"\t\t\"" + toDownload + "\"\n\t\"BytesToStage\"\t\t\"" + toStage + "\"\n}\n";

        [Fact]
        public void A_full_disk_is_seen_in_the_manifest()
        {
            // What Steam left on the Ally: update required + paused (514), result 12.
            Assert.Equal(SteamRemoteData.DiskFull, SteamRemoteData.SteamGaveUp(Manifest(514, 12)));
            Assert.Equal(72101130995UL, SteamRemoteData.BytesNeeded(Manifest(514, 12)));
            Assert.Equal(5UL, SteamRemoteData.BytesNeeded(Manifest(514, 12, toDownload: "5", toStage: "0")));
        }

        [Theory]
        [InlineData(1282, 0)]   // downloading
        [InlineData(514, 0)]    // paused, no error
        [InlineData(514, 2)]    // paused by the user
        [InlineData(514, 4)]    // suspended while a game runs
        [InlineData(4, 12)]     // installed: an old result doesn't matter
        [InlineData(1026, 12)]  // not paused: Steam is trying again
        public void Steam_still_working_or_paused_is_not_a_failure(int flags, int result) =>
            Assert.Null(SteamRemoteData.SteamGaveUp(Manifest(flags, result)));

        [Fact]
        public void Other_errors_and_unreadable_manifests()
        {
            Assert.Equal(11, SteamRemoteData.SteamGaveUp(Manifest(514, 11)));
            Assert.Null(SteamRemoteData.SteamGaveUp(null));
            Assert.Null(SteamRemoteData.SteamGaveUp("garbage"));
            Assert.Equal(0UL, SteamRemoteData.BytesNeeded(null));
        }
    }
}
