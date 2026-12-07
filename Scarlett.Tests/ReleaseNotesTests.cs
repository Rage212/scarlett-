using Scarlett.Services;
using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class ReleaseNotesTests
    {
        private const string Sample =
            "# Changelog\n" +
            "\n" +
            "Intro text with a - dash and [a link](https://example.com).\n" +
            "- not a note: it comes before the first section\n" +
            "\n" +
            "## Unreleased\n" +
            "\n" +
            "- **Download mode.** Hold the device at 7 W\n" +
            "  until the downloads finish.\n" +
            "\n" +
            "## 0.1.10 (2026-12-10)\n" +
            "\n" +
            "- Ten.\n" +
            "\n" +
            "## 0.1.9 (2026-12-05)\n" +
            "\n" +
            "- Nine.\n" +
            "\n" +
            "## 0.1.8 (2026-12-04)\n" +
            "\n" +
            "- Eight.\n" +
            "\n" +
            "## 0.1.7 (2026-12-04)\n" +
            "\n" +
            "- Seven.\n";

        private static ReleaseNote OnlyNote(string bullets) =>
            Assert.Single(Assert.Single(ReleaseNotes.Parse("## 0.1.0\n" + bullets)).Notes);

        [Fact]
        public void ATitledBulletSplitsTheBoldLeadInFromTheBody()
        {
            var note = OnlyNote("- **Enhanced sleep on the ROG Ally.** Turn on Enhanced sleep. Off by default.\n");
            Assert.Equal("Enhanced sleep on the ROG Ally", note.Title);
            Assert.Equal("Turn on Enhanced sleep. Off by default.", note.Body);
        }

        [Fact]
        public void APlainBulletHasNoTitle()
        {
            var note = OnlyNote("- A download that fails now says so.\n");
            Assert.Null(note.Title);
            Assert.Equal("A download that fails now says so.", note.Body);
        }

        [Fact]
        public void ATitleWithNothingAfterItHasAnEmptyBody()
        {
            var note = OnlyNote("- **Game Bar in the menu.**\n");
            Assert.Equal("Game Bar in the menu", note.Title);
            Assert.Equal("", note.Body);
        }

        [Theory]
        [InlineData("- **Rename games** from Game options (≡ → Rename).", "Rename games from Game options (≡ → Rename).")]
        [InlineData("- **Xbox artwork from the Microsoft Store:** Xbox games now use store art.", "Xbox artwork from the Microsoft Store: Xbox games now use store art.")]
        [InlineData("- **Something**, more.", "Something, more.")]
        public void BoldWithoutAPeriodIsPartOfTheSentence(string bullet, string body)
        {
            var note = OnlyNote(bullet + "\n");
            Assert.Null(note.Title);
            Assert.Equal(body, note.Body);
        }

        [Fact]
        public void WrappedLinesAreJoinedWithSingleSpaces()
        {
            var note = OnlyNote(
                "- **Sleep animations.** **Settings → Home → Sleep animation** chooses what plays when the device goes to sleep or\n" +
                "  enters download mode:   Lights out (the default),\n" +
                "  Breathe or Moon.\n");
            Assert.Equal("Sleep animations", note.Title);
            Assert.Equal(
                "Settings → Home → Sleep animation chooses what plays when the device goes to sleep or enters download mode: Lights out (the default), Breathe or Moon.",
                note.Body);
        }

        [Fact]
        public void NestedBulletsAreDroppedAndTheTrailingColonBecomesAPeriod()
        {
            var notes = Assert.Single(ReleaseNotes.Parse(
                "## 0.1.5 (2026-12-03)\n" +
                "\n" +
                "- **Your whole Steam library in Library → All games**, installed or not,\n" +
                "  with no key needed:\n" +
                "  - Signed in to Steam, the list comes from your account,\n" +
                "    so every game shows up.\n" +
                "  - Only games.\n" +
                "- **Search works the same everywhere.** With one cursor:\n" +
                "  - Moving up reaches the search bar.\n" +
                "- Next one.\n")).Notes;

            Assert.Equal(3, notes.Count);
            Assert.Null(notes[0].Title);
            Assert.Equal("Your whole Steam library in Library → All games, installed or not, with no key needed.", notes[0].Body);
            Assert.Equal("Search works the same everywhere", notes[1].Title);
            Assert.Equal("With one cursor.", notes[1].Body);
            Assert.Equal("Next one.", notes[2].Body);
        }

        [Fact]
        public void AColonIsKeptWhenNothingWasDropped()
        {
            Assert.Equal("Two things: this and that:", OnlyNote("- Two things: this and that:\n").Body);
        }

        [Fact]
        public void LinksCodeAndBoldAreStripped()
        {
            var note = OnlyNote(
                "- **Language.** Translated by [TigerBeanst](https://github.com/TigerBeanst); see `0x80073CFD`, any ASUS `RC7x`\n" +
                "  model and **B** cancels, in [#18](https://github.com/Eltarras/scarlett/issues/18). 460 × 215 \"art\".\n");
            Assert.Equal("Language", note.Title);
            Assert.Equal(
                "Translated by TigerBeanst; see 0x80073CFD, any ASUS RC7x model and B cancels, in #18. 460 × 215 \"art\".",
                note.Body);
        }

        [Fact]
        public void MarkupInsideATitleIsStripped()
        {
            var note = OnlyNote("- **Library: X opens `Sort` and filter.** Sort by Recently played.\n");
            Assert.Equal("Library: X opens Sort and filter", note.Title);
        }

        [Fact]
        public void WindowsLineEndingsAndAMissingFinalNewlineAreRead()
        {
            var crlf = Sample.Replace("\n", "\r\n").TrimEnd();
            var sections = ReleaseNotes.Parse(crlf);
            Assert.Equal(ReleaseNotes.Parse(Sample), sections, new SectionComparer());
            Assert.Equal("Hold the device at 7 W until the downloads finish.", sections[0].Notes[0].Body);
            Assert.Equal("Seven.", sections[^1].Notes.Single().Body);
        }

        [Fact]
        public void SectionsComeInFileOrderWithUnreleasedAsNull()
        {
            var sections = ReleaseNotes.Parse(Sample);
            Assert.Equal(
                new Version?[] { null, new(0, 1, 10), new(0, 1, 9), new(0, 1, 8), new(0, 1, 7) },
                sections.Select(s => s.Version));
            Assert.Equal("Download mode", sections[0].Notes.Single().Title);
        }

        [Theory]
        [InlineData("## Unreleased")]
        [InlineData("## UNRELEASED")]
        [InlineData("## unreleased")]
        public void UnreleasedIsMatchedWhateverTheCase(string heading)
        {
            var section = Assert.Single(ReleaseNotes.Parse(heading + "\n- Coming.\n"));
            Assert.Null(section.Version);
        }

        [Fact]
        public void VersionsAreNormalizedToThreeParts()
        {
            var version = Assert.Single(ReleaseNotes.Parse("## 0.1.9 (2026-12-05)\n- Nine.\n")).Version;
            Assert.Equal(new Version(0, 1, 9), version);
            Assert.Equal(-1, version!.Revision);
        }

        [Fact]
        public void SectionsWithoutBulletsAreLeftOut()
        {
            var sections = ReleaseNotes.Parse("## Unreleased\n\n## 0.2.0\nJust a paragraph.\n## 0.1.0\n- One.\n");
            Assert.Equal(new Version(0, 1, 0), Assert.Single(sections).Version);
        }

        [Theory]
        [InlineData("## Notes")]
        [InlineData("## v0.1.9")]
        [InlineData("## 0.1")]
        [InlineData("## 0.1.9.1")]
        [InlineData("## 0.x.9")]
        [InlineData("##0.1.9")]
        public void MalformedHeadingsAreSkippedWithTheirBullets(string heading)
        {
            var sections = ReleaseNotes.Parse(heading + "\n- Skipped.\n## 0.1.0\n- Kept.\n");
            Assert.Equal("Kept.", Assert.Single(Assert.Single(sections).Notes).Body);
        }

        [Fact]
        public void SubHeadingsAndParagraphsEndABullet()
        {
            var notes = Assert.Single(ReleaseNotes.Parse(
                "## 0.1.0 (2026-12-02)\n" +
                "\n" +
                "First public preview.\n" +
                "\n" +
                "### First run\n" +
                "- Setup recognizes your Ally.\n" +
                "### Library\n" +
                "- Every store.\n" +
                "\n" +
                "Scarlett started as a fork.\n")).Notes;
            Assert.Equal(new[] { "Setup recognizes your Ally.", "Every store." }, notes.Select(n => n.Body));
        }

        [Theory]
        [InlineData("")]
        [InlineData("garbage")]
        [InlineData("## \n- \n-\n  \n**")]
        [InlineData("- loose bullet\n  - nested\n")]
        public void GarbageGivesNothing(string markdown)
        {
            Assert.Empty(ReleaseNotes.Parse(markdown));
            Assert.Empty(ReleaseNotes.Between(markdown, new Version(0, 0, 0), new Version(9, 9, 9), includeUnreleased: true));
        }

        [Fact]
        public void BetweenExcludesAfterAndIncludesUpTo()
        {
            var sections = ReleaseNotes.Between(Sample, new Version(0, 1, 8), new Version(0, 1, 9));
            Assert.Equal(new Version(0, 1, 9), Assert.Single(sections).Version);
        }

        [Fact]
        public void BetweenCoversSeveralSkippedVersionsNewestFirst()
        {
            var sections = ReleaseNotes.Between(Sample, new Version(0, 1, 7), new Version(0, 1, 10));
            Assert.Equal(new Version?[] { new(0, 1, 10), new(0, 1, 9), new(0, 1, 8) }, sections.Select(s => s.Version));
        }

        [Fact]
        public void BetweenPutsUnreleasedFirstWhenAskedFor()
        {
            var sections = ReleaseNotes.Between(Sample, new Version(0, 1, 9), new Version(0, 1, 10), includeUnreleased: true);
            Assert.Equal(new Version?[] { null, new(0, 1, 10) }, sections.Select(s => s.Version));
            Assert.DoesNotContain(ReleaseNotes.Between(Sample, new Version(0, 1, 9), new Version(0, 1, 10)), s => s.Version == null);
        }

        [Theory]
        [InlineData("0.1.9", "0.1.9")]
        [InlineData("0.1.10", "0.1.9")]
        [InlineData("0.1.10", "0.1.10")]
        [InlineData("0.2.0", "0.3.0")]
        public void BetweenGivesNothingWhenNoReleaseIsInRange(string after, string upTo)
        {
            Assert.Empty(ReleaseNotes.Between(Sample, Version.Parse(after), Version.Parse(upTo)));
            Assert.Null(Assert.Single(ReleaseNotes.Between(Sample, Version.Parse(after), Version.Parse(upTo), includeUnreleased: true)).Version);
        }

        [Fact]
        public void BetweenTreatsFourPartVersionsLikeThreePartOnes()
        {
            var sections = ReleaseNotes.Between(Sample, new Version(0, 1, 8, 0), new Version(0, 1, 9, 0));
            Assert.Equal(new Version(0, 1, 9), Assert.Single(sections).Version);
        }

        [Fact]
        public void BetweenLeavesOutAnEmptyUnreleased()
        {
            var sections = ReleaseNotes.Between("## Unreleased\n\n## 0.1.9\n- Nine.\n", new Version(0, 1, 8), new Version(0, 1, 9), includeUnreleased: true);
            Assert.Equal(new Version(0, 1, 9), Assert.Single(sections).Version);
        }

        [Fact]
        public void TheRepositorysChangelogParsesCleanly()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "CHANGELOG.md"))) dir = dir.Parent;
            if (dir == null) return;

            var sections = ReleaseNotes.Parse(File.ReadAllText(Path.Combine(dir.FullName, "CHANGELOG.md")));
            Assert.NotEmpty(sections);
            Assert.NotEmpty(Assert.Single(sections, s => s.Version == new Version(0, 1, 9)).Notes);

            foreach (var note in sections.SelectMany(s => s.Notes))
            {
                Assert.False(string.IsNullOrEmpty(note.Title) && note.Body.Length == 0);
                foreach (var text in new[] { note.Title ?? "", note.Body })
                {
                    Assert.DoesNotContain("**", text);
                    Assert.DoesNotMatch("`[^`]+`", text);
                    Assert.DoesNotContain("](", text);
                }
            }
        }

        // ── Lead ────────────────────────────────────────────────────────

        // Bodies of the Unreleased notes as they read when these tests were written (markup already stripped).
        private const string EnhancedSleepBody =
            "Turn on Settings → Home → Enhanced sleep and the power button goes through Scarlett: it suspends your games, shows \"Going to sleep\", then sleeps the device. Scarlett changes the Windows power button setting while it runs and puts it back when it closes; if Scarlett stops answering, the button still puts the device to sleep. Off by default.";
        private const string HoldShortcutsBody =
            "On the Xbox Allys, while Scarlett controls performance, holding the Library button opens Task View and holding the Command Center button opens Game Bar. On the Ally and Ally X, which have no Xbox button, holding the Armoury Crate button opens Task View. A short rumble tells you the hold registered, and short presses work as before. Each hold can be changed under Settings → In game to Task View, Game Bar, a screenshot, a recording of what just happened, the on-screen keyboard, Task Manager or nothing. Suggested by Oye.5ive on Discord.";
        private const string EmulatedGamesBody =
            "The Library has an Emulated section for games you play through an emulator. Add emulated games there (also under Settings → Library) finds the emulators on the device and their games: EmuDeck's folders, RetroArch playlists and cores, and the game folders set up in Dolphin, PCSX2, DuckStation, PPSSPP, RPCS3, Cemu, xemu, Ryujinx and others. Games are listed by platform; press A on one to add it, or add everything at once. An added game is drawn as its platform's cartridge or disc case with the game's art, starts full-screen in its emulator, and shows up on Home, in search and in the in-game menu like any other game. Settings → Library → Cartridges and cases switches them to ordinary cover art. Scarlett doesn't install emulators or download games. Suggested by u/MusicianOutside810 on Reddit.";
        private const string SleepAnimationsBody =
            "Settings → Home → Sleep animation chooses what plays when the device goes to sleep or enters download mode: Lights out (the default), Breathe, Sundown, From the button or Moon, with a preview of each.";

        [Fact]
        public void LeadIsTheFirstSentenceOfARealNote()
        {
            Assert.Equal("Turn on Settings → Home → Enhanced sleep and the power button goes through Scarlett: it suspends your games, shows \"Going to sleep\", then sleeps the device.",
                ReleaseNotes.Lead(EnhancedSleepBody));
            Assert.Equal("On the Xbox Allys, while Scarlett controls performance, holding the Library button opens Task View and holding the Command Center button opens Game Bar.",
                ReleaseNotes.Lead(HoldShortcutsBody));
            Assert.Equal("The Library has an Emulated section for games you play through an emulator.",
                ReleaseNotes.Lead(EmulatedGamesBody));
        }

        [Fact]
        public void ALeadKeepsColonsAndBracketsInsideTheSentence()
        {
            Assert.Equal(SleepAnimationsBody, ReleaseNotes.Lead(SleepAnimationsBody));
        }

        [Fact]
        public void AShortFirstSentenceTakesTheNextOneToo()
        {
            Assert.Equal("Off by default. Turn it on in Settings → Home.", ReleaseNotes.Lead("Off by default. Turn it on in Settings → Home. It needs an Ally."));
        }

        [Fact]
        public void AShortOnlySentenceIsReturnedAsItIs()
        {
            Assert.Equal("Off by default.", ReleaseNotes.Lead("Off by default."));
        }

        [Fact]
        public void ABodyWithoutASentenceBreakComesBackWhole()
        {
            Assert.Equal("Suggested by Oye.5ive on Discord", ReleaseNotes.Lead("  Suggested by Oye.5ive on Discord "));
            Assert.Equal("", ReleaseNotes.Lead(""));
        }

        [Theory]
        [InlineData("Scarlett 0.1.9 brought living-room PCs to every display you have. They work now.", "Scarlett 0.1.9 brought living-room PCs to every display you have.")]
        [InlineData("Some emulators, e.g. the ones set up by EmuDeck, are found right away. Others aren't.", "Some emulators, e.g. the ones set up by EmuDeck, are found right away.")]
        [InlineData("Scarlett waits for the game to close… and then installs it in the background.", "Scarlett waits for the game to close… and then installs it in the background.")]
        public void NumbersAbbreviationsAndEllipsesDontEndASentence(string body, string lead)
        {
            Assert.Equal(lead, ReleaseNotes.Lead(body));
        }

        [Theory]
        [InlineData("The download stops when the drive is full. 7 GB more would be needed.", "The download stops when the drive is full.")]
        [InlineData("It shows the download queue for a few seconds! \"Going to sleep\" follows.", "It shows the download queue for a few seconds!")]
        [InlineData("Is this the device you have in your hands today? (Pick another one below.)", "Is this the device you have in your hands today?")]
        public void ASentenceEndsBeforeACapitalADigitOrAnOpeningQuote(string body, string lead)
        {
            Assert.Equal(lead, ReleaseNotes.Lead(body));
        }

        private sealed class SectionComparer : System.Collections.Generic.IEqualityComparer<ReleaseSection>
        {
            public bool Equals(ReleaseSection? x, ReleaseSection? y) =>
                x != null && y != null && x.Version == y.Version && x.Notes.SequenceEqual(y.Notes);

            public int GetHashCode(ReleaseSection obj) => obj.Version?.GetHashCode() ?? 0;
        }
    }
}
