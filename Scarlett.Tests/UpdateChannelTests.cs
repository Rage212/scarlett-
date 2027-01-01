using Scarlett.Services;
using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using Xunit;
using State = Scarlett.Services.UpdateCheck.State;

namespace Scarlett.Tests
{
    public class UpdateChannelTests
    {
        private const string Digest = "sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

        private static string Release(string tag, bool prerelease = false, bool draft = false, bool installer = true)
        {
            string version = tag.TrimStart('v');
            string assets = installer
                ? $$"""[{ "name": "ScarlettSetup-{{version}}-x64.exe", "state": "uploaded", "digest": "{{Digest}}", "size": 1000 }]"""
                : "[]";
            return $$"""{ "tag_name": "{{tag}}", "prerelease": {{(prerelease ? "true" : "false")}}, "draft": {{(draft ? "true" : "false")}}, "assets": {{assets}} }""";
        }

        private static (State State, UpdateCheck.Release? Release) Check(string json, string installed, bool allowCurrent = false)
        {
            using var doc = JsonDocument.Parse(json);
            return UpdateCheck.ReadAnswer(doc.RootElement, Version.Parse(installed), Architecture.X64, allowCurrent);
        }

        private static string List(params string[] releases) => "[" + string.Join(",", releases) + "]";

        [Fact]
        public void StableAsksForTheLatestFullReleaseAndExperimentalForTheList()
        {
            Assert.Equal("https://api.github.com/repos/Rage212/scarlett-/releases/latest", UpdateCheck.ReleasesUrl(UpdateChannel.Stable));
            Assert.Equal("https://api.github.com/repos/Rage212/scarlett-/releases?per_page=30", UpdateCheck.ReleasesUrl(UpdateChannel.Experimental));
            var offer = Check(List(Release("v0.3.0.3", prerelease: true)), "0.3.0.2").Release!;
            Assert.Equal("https://github.com/Rage212/scarlett-/releases/download/v0.3.0.3/ScarlettSetup-0.3.0.3-x64.exe", offer.InstallerUrl.AbsoluteUri);
        }

        [Fact]
        public void StableOffersANewerRelease()
        {
            var (state, release) = Check(Release("v0.2.9"), "0.2.8.0");
            Assert.Equal(State.Available, state);
            Assert.Equal(new Version(0, 2, 9), release!.Version);
            Assert.EndsWith("/v0.2.9/ScarlettSetup-0.2.9-x64.exe", release.InstallerUrl.AbsoluteUri);
        }

        [Fact]
        public void ExperimentalPicksTheHighestVersionPreReleaseOrNot()
        {
            var list = List(Release("v0.2.8"), Release("v0.2.8.2", prerelease: true), Release("v0.2.8.1", prerelease: true), Release("v0.2.7"));
            var (state, release) = Check(list, "0.2.8.0");
            Assert.Equal(State.Available, state);
            Assert.Equal(new Version(0, 2, 8, 2), release!.Version);
            Assert.EndsWith("/v0.2.8.2/ScarlettSetup-0.2.8.2-x64.exe", release.InstallerUrl.AbsoluteUri);
        }

        [Fact]
        public void ExperimentalAlsoOffersANewerStable()
        {
            // GitHub lists by date: the stable 0.2.9 is above every 0.2.8.N build.
            var list = List(Release("v0.2.8.3", prerelease: true), Release("v0.2.9"), Release("v0.2.8.2", prerelease: true));
            var (state, release) = Check(list, "0.2.8.3");
            Assert.Equal(State.Available, state);
            Assert.Equal(new Version(0, 2, 9), release!.Version);
        }

        [Fact]
        public void ExperimentalNeverOffersADraft()
        {
            var list = List(Release("v0.2.8.4", prerelease: true, draft: true), Release("v0.2.8.3", prerelease: true));
            var (_, release) = Check(list, "0.2.8.0");
            Assert.Equal(new Version(0, 2, 8, 3), release!.Version);
        }

        [Fact]
        public void BackOnStableAnExperimentalBuildIsKeptUntilAHigherStable()
        {
            // Windows can't install an older version: 0.2.8 is below 0.2.8.3.
            Assert.Equal(State.UpToDate, Check(Release("v0.2.8"), "0.2.8.3").State);
            Assert.Equal(State.Available, Check(Release("v0.2.9"), "0.2.8.3").State);
        }

        [Fact]
        public void TheSameVersionIsUpToDateWithThreeOrFourParts()
        {
            Assert.Equal(State.UpToDate, Check(Release("v0.2.8"), "0.2.8.0").State);
            Assert.Equal(State.UpToDate, Check(Release("v0.2.8"), "0.2.8").State);
            Assert.Equal(State.UpToDate, Check(List(Release("v0.2.8.1", prerelease: true)), "0.2.8.1").State);
            // Repair takes the installed version's own installer.
            Assert.Equal(State.Available, Check(Release("v0.2.8.1", prerelease: true), "0.2.8.1", allowCurrent: true).State);
        }

        [Theory]
        [InlineData("0.2.9.0")]
        [InlineData("0.2.9.1")]
        [InlineData("0.2.9.2")]
        [InlineData("0.2.9.3")]
        public void ZeroPointThreeIsOfferedToEverybodyBeforeIt(string installed)
        {
            var stable = Check(Release("v0.3.0"), installed);
            var experimental = Check(List(Release("v0.2.9.3", prerelease: true), Release("v0.3.0"), Release("v0.2.9")), installed);
            Assert.All(new[] { stable, experimental }, offer =>
            {
                Assert.Equal(State.Available, offer.State);
                Assert.Equal(new Version(0, 3, 0), offer.Release!.Version);
            });
        }

        [Theory]
        [InlineData("0.2.8", "0.2.8.1", true)]
        [InlineData("0.2.8.1", "0.2.8.2", true)]
        [InlineData("0.2.8.9", "0.2.9", true)]
        [InlineData("0.2.8.10", "0.2.8.9", false)]
        [InlineData("0.2.9", "0.2.8.99", false)]
        public void ComparesStableAndExperimentalVersions(string lower, string higher, bool ordered)
        {
            Assert.Equal(ordered, UpdateCheck.Comparable(Version.Parse(lower)) < UpdateCheck.Comparable(Version.Parse(higher)));
        }

        [Theory]
        [InlineData("v0.2.8", "0.2.8")]
        [InlineData("v0.2.8.1", "0.2.8.1")]
        [InlineData("v1.0.0", "1.0.0")]
        public void ReadsStableAndExperimentalTags(string tag, string version)
        {
            Assert.Equal(Version.Parse(version), UpdateCheck.TagVersion(tag));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("0.2.8")]
        [InlineData("v0.2")]
        [InlineData("v0.2.8.0")] // a stable release is tagged with three parts
        [InlineData("v0.2.08")]
        [InlineData("v0.2.8-beta")]
        [InlineData("v0.2.8.1.2")]
        public void RefusesOtherTags(string? tag)
        {
            Assert.Null(UpdateCheck.TagVersion(tag));
        }

        [Fact]
        public void AListWithNothingUsableFails()
        {
            Assert.Equal(State.Failed, Check("[]", "0.2.8.0").State);
            Assert.Equal(State.Failed, Check(List(Release("nightly", prerelease: true)), "0.2.8.0").State);
        }

        [Fact]
        public void APreReleaseWithoutItsInstallerSaysSo()
        {
            Assert.Equal(State.MissingInstaller, Check(List(Release("v0.2.8.1", prerelease: true, installer: false)), "0.2.8.0").State);
        }

        [Theory]
        [InlineData("\"uploaded\"", "\"starter\"")]                   // still being uploaded
        [InlineData("\"digest\": \"sha256:", "\"other\": \"sha256:")] // no digest
        [InlineData("sha256:", "sha512:")]
        [InlineData("cdef\"", "\"")]                                  // a digest cut short
        [InlineData("sha256:0123", "sha256:zzzz")]
        [InlineData("\"size\": 1000", "\"size\": 0")]
        [InlineData("ScarlettSetup-", "Setup-")]
        public void AnInstallerThatCantBeCheckedIsNotOffered(string good, string bad)
        {
            string release = Release("v0.2.9"), broken = release.Replace(good, bad);
            Assert.NotEqual(release, broken);
            var (state, offered) = Check(broken, "0.2.8.0");
            Assert.Equal(State.MissingInstaller, state);
            Assert.Null(offered);
        }

        [Fact]
        public void TheInstallerIsTheOneForThisProcessor()
        {
            string both = Release("v0.2.9").Replace("\"assets\": [", $$"""
                "assets": [{ "name": "ScarlettSetup-0.2.9-arm64.exe", "state": "uploaded", "digest": "sha256:{{new string('a', 64)}}", "size": 2000 },
                """);
            using var doc = JsonDocument.Parse(both);
            UpdateCheck.Release For(Architecture processor) => UpdateCheck.ReadAnswer(doc.RootElement, new Version(0, 2, 8, 0), processor).Item2!;
            Assert.EndsWith("-x64.exe", For(Architecture.X64).InstallerUrl.AbsoluteUri);
            Assert.Equal((1000L, (byte)0x01, (byte)0xEF), (For(Architecture.X64).Size, For(Architecture.X64).Sha256[0], For(Architecture.X64).Sha256[31]));
            Assert.EndsWith("-arm64.exe", For(Architecture.Arm64).InstallerUrl.AbsoluteUri);
            Assert.Equal(2000, For(Architecture.Arm64).Size);

            // A release for the other processor only: said, not installed.
            using var x64 = JsonDocument.Parse(Release("v0.2.9"));
            Assert.Equal(State.MissingInstaller, UpdateCheck.ReadAnswer(x64.RootElement, new Version(0, 2, 8, 0), Architecture.Arm64).Item1);
        }

        [Fact]
        public void AReleaseWithATagOfItsOwnKindDoesNotHideTheOthers()
        {
            var list = List(Release("nightly", prerelease: true), Release("v0.2.9").Replace("\"v0.2.9\"", "null"), Release("v9.9"), Release("v0.2.8.4", prerelease: true));
            var (state, release) = Check(list, "0.2.8.3");
            Assert.Equal(State.Available, state);
            Assert.Equal(new Version(0, 2, 8, 4), release!.Version);
        }

        [Fact]
        public void NamesTheNewestTagInTheLog()
        {
            using var doc = JsonDocument.Parse(List(Release("v0.2.8"), Release("v0.2.8.2", prerelease: true), Release("v0.2.9.0")));
            Assert.Equal("v0.2.8.2", UpdateCheck.NewestTag(doc.RootElement));
        }
    }
}
