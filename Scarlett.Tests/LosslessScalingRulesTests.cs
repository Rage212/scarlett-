using Scarlett.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    public class LosslessScalingRulesTests
    {
        // The shape of Lossless Scaling 3.x's Settings.xml as its users have shared it (trimmed), written by .NET's XmlSerializer.
        private const string Settings = """
            <?xml version="1.0" encoding="utf-8"?>
            <Settings xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns:xsd="http://www.w3.org/2001/XMLSchema">
              <WindowMaximized>true</WindowMaximized>
              <Hotkey>S</Hotkey>
              <HotkeyModifierKeys>Alt Control</HotkeyModifierKeys>
              <StartAsAdmin>false</StartAsAdmin>
              <GameProfiles>
                <Profile>
                  <Title>Default</Title>
                  <AutoScale>false</AutoScale>
                  <FrameGeneration>LSFG3</FrameGeneration>
                </Profile>
              </GameProfiles>
            </Settings>
            """;

        private static string With(string key, string modifiers) =>
            Settings.Replace("<Hotkey>S</Hotkey>", $"<Hotkey>{key}</Hotkey>")
                    .Replace("<HotkeyModifierKeys>Alt Control</HotkeyModifierKeys>", $"<HotkeyModifierKeys>{modifiers}</HotkeyModifierKeys>");

        [Fact]
        public void ReadsTheShortcutFromTheSettings()
        {
            var shortcut = LosslessScalingRules.ShortcutFrom(Settings);
            Assert.Equal(LosslessShortcutSource.Settings, shortcut.Source);
            Assert.Equal(KeyCombo.Pack(0x53, ctrl: true, alt: true), shortcut.Combo);
            Assert.Equal(LosslessScalingRules.DefaultCombo, shortcut.Combo);
            Assert.Equal("Alt Control + S", shortcut.Raw);
            Assert.Equal(new ushort[] { 0xA2, 0xA4, 0x53 }, KeyCombo.Keys(shortcut.Combo));
        }

        [Fact]
        public void ReadsOtherKeysAndModifiers()
        {
            Assert.Equal(KeyCombo.Pack(0x31, shift: true), LosslessScalingRules.ShortcutFrom(With("D1", "Shift")).Combo);
            Assert.Equal(KeyCombo.Pack(0x7A, ctrl: true, win: true), LosslessScalingRules.ShortcutFrom(With("F11", "Control Windows")).Combo);
            Assert.Equal(KeyCombo.Pack(0x87), LosslessScalingRules.ShortcutFrom(With("F24", "None")).Combo);
            Assert.Equal(KeyCombo.Pack(0x62, alt: true), LosslessScalingRules.ShortcutFrom(With("NumPad2", "Alt")).Combo);
            Assert.Equal(KeyCombo.Pack(0x24, ctrl: true, shift: true), LosslessScalingRules.ShortcutFrom(With("Home", "Control, Shift")).Combo);
            Assert.Equal(KeyCombo.Pack(0x4C), LosslessScalingRules.ShortcutFrom(With("L", "")).Combo);
        }

        [Fact]
        public void KeysItCantPressAreUnsupported()
        {
            foreach (var (key, modifiers) in new[] { ("LeftCtrl", "Alt"), ("VolumeUp", ""), ("S", "Alt Hyper"), ("F25", ""), ("None", "Control") })
            {
                var shortcut = LosslessScalingRules.ShortcutFrom(With(key, modifiers));
                Assert.Equal(LosslessShortcutSource.Unsupported, shortcut.Source);
                Assert.Equal(0, shortcut.Combo);
                Assert.Contains(key, shortcut.Raw ?? "");
            }
        }

        [Fact]
        public void FallsBackToTheDefaultWhenTheSettingsCantTell()
        {
            foreach (var text in new[] { null, "", "   ", "\0\0\0", "<Settings><Hotkey>", "<Settings><WindowMaximized>true</WindowMaximized></Settings>", With(" ", "Alt") })
            {
                var shortcut = LosslessScalingRules.ShortcutFrom(text);
                Assert.Equal(LosslessShortcutSource.Default, shortcut.Source);
                Assert.Equal(LosslessScalingRules.DefaultCombo, shortcut.Combo);
            }
        }

        [Fact]
        public void ReadsWhetherItStartsAsAdmin()
        {
            Assert.False(LosslessScalingRules.StartsAsAdmin(Settings));
            Assert.True(LosslessScalingRules.StartsAsAdmin(Settings.Replace("<StartAsAdmin>false", "<StartAsAdmin>true")));
            Assert.False(LosslessScalingRules.StartsAsAdmin(null));
            Assert.False(LosslessScalingRules.StartsAsAdmin("<Settings>"));
        }

        [Fact]
        public void LooksInTheManifestFolderFirstThenTheUsualOne()
        {
            var main = Path.Combine("C:", "Steam", "steamapps");
            var other = Path.Combine("D:", "SteamLibrary", "steamapps");
            var paths = LosslessScalingRules.ExeCandidates(new (string, string?)[] { (main, null), (other, "Lossless Scaling Beta") });
            Assert.Equal(new[]
            {
                Path.Combine(other, "common", "Lossless Scaling Beta", "LosslessScaling.exe"),
                Path.Combine(main, "common", "Lossless Scaling", "LosslessScaling.exe"),
                Path.Combine(other, "common", "Lossless Scaling", "LosslessScaling.exe"),
            }, paths);
        }

        [Fact]
        public void ListsEachPlaceOnce()
        {
            var apps = Path.Combine("C:", "Steam", "steamapps");
            var paths = LosslessScalingRules.ExeCandidates(new (string, string?)[] { (apps, "Lossless Scaling"), (apps.ToUpperInvariant(), "  ") });
            Assert.Single(paths);
            Assert.Empty(LosslessScalingRules.ExeCandidates(Array.Empty<(string, string?)>()));
        }

        [Fact]
        public void NeverScalesALauncherByItself()
        {
            Assert.True(LosslessScalingRules.LooksLikeLauncher(@"C:\Games\Witcher\REDprelauncher.exe"));
            Assert.True(LosslessScalingRules.LooksLikeLauncher(@"C:\Games\Game\Game_Launcher.exe"));
            Assert.True(LosslessScalingRules.LooksLikeLauncher(@"C:\Games\Game\UnityCrashHandler64.exe"));
            Assert.True(LosslessScalingRules.LooksLikeLauncher(@"C:\Games\Game\Bootstrapper.exe"));
            Assert.False(LosslessScalingRules.LooksLikeLauncher(@"C:\Games\Hades\Hades.exe"));
            Assert.False(LosslessScalingRules.LooksLikeLauncher(null));
        }

        [Fact]
        public void ScalesWindowsAtLeastHalfTheDisplay()
        {
            var display = new ScreenBox(0, 0, 1920, 1080);
            Assert.True(LosslessScalingRules.BigEnough(display, display));
            Assert.True(LosslessScalingRules.BigEnough(new ScreenBox(320, 180, 1280, 720), display));
            Assert.True(LosslessScalingRules.BigEnough(new ScreenBox(0, 0, 960, 540), display));
            Assert.False(LosslessScalingRules.BigEnough(new ScreenBox(0, 0, 800, 600), display));
            Assert.False(LosslessScalingRules.BigEnough(display, new ScreenBox(0, 0, 0, 0)));
        }

        [Fact]
        public void PressesByItselfOnceTheGameHasSettled()
        {
            var settled = LosslessScalingRules.SettleTime;
            Assert.True(LosslessScalingRules.AutoScaleDue(wanted: true, handledThisSession: false, settled, minimized: false, bigEnough: true, launcher: false));
            Assert.False(LosslessScalingRules.AutoScaleDue(wanted: false, handledThisSession: false, settled, minimized: false, bigEnough: true, launcher: false));
            Assert.False(LosslessScalingRules.AutoScaleDue(wanted: true, handledThisSession: true, settled, minimized: false, bigEnough: true, launcher: false));
            Assert.False(LosslessScalingRules.AutoScaleDue(wanted: true, handledThisSession: false, settled - TimeSpan.FromSeconds(1), minimized: false, bigEnough: true, launcher: false));
            Assert.False(LosslessScalingRules.AutoScaleDue(wanted: true, handledThisSession: false, settled, minimized: true, bigEnough: true, launcher: false));
            Assert.False(LosslessScalingRules.AutoScaleDue(wanted: true, handledThisSession: false, settled, minimized: false, bigEnough: false, launcher: false));
            Assert.False(LosslessScalingRules.AutoScaleDue(wanted: true, handledThisSession: false, settled, minimized: false, bigEnough: true, launcher: true));
        }

        [Fact]
        public void SessionsAreTheGameAndItsProcess()
        {
            Assert.Equal(LosslessScalingRules.SessionKey("steam:1145360", 4242), LosslessScalingRules.SessionKey("steam:1145360", 4242));
            Assert.NotEqual(LosslessScalingRules.SessionKey("steam:1145360", 4242), LosslessScalingRules.SessionKey("steam:1145360", 4243));
        }

        [Fact]
        public void AnOutputWindowCoversTheDisplayOnTop()
        {
            var display = new ScreenBox(0, 0, 1920, 1080);
            Assert.True(LosslessScalingRules.LooksLikeScalingOutput(true, false, true, display, display));
            Assert.True(LosslessScalingRules.LooksLikeScalingOutput(true, false, true, new ScreenBox(-8, -8, 1936, 1096), display));
            Assert.False(LosslessScalingRules.LooksLikeScalingOutput(true, false, false, display, display));
            Assert.False(LosslessScalingRules.LooksLikeScalingOutput(false, false, true, display, display));
            Assert.False(LosslessScalingRules.LooksLikeScalingOutput(true, true, true, display, display));
            Assert.False(LosslessScalingRules.LooksLikeScalingOutput(true, false, true, new ScreenBox(0, 0, 1280, 720), display));
            Assert.False(LosslessScalingRules.LooksLikeScalingOutput(true, false, true, new ScreenBox(1920, 0, 1920, 1080), display));
        }

        [Fact]
        public void OddPressesAskToScale()
        {
            Assert.False(LosslessScalingRules.AskedToScale(0));
            Assert.True(LosslessScalingRules.AskedToScale(1));
            Assert.False(LosslessScalingRules.AskedToScale(2));
            Assert.True(LosslessScalingRules.AskedToScale(3));
        }

        // ── Frame generation in its settings file ───────────────────────

        // A complete Settings.xml from Lossless Scaling 3.2.2 on a ROG Xbox Ally X: frame generation and scaling both off.
        private static readonly string Real = RealText.Replace("\r\n", "\n"); // whatever line endings this file was checked out with

        private const string RealText = """
            <?xml version="1.0" encoding="utf-8"?>
            <Settings xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns:xsd="http://www.w3.org/2001/XMLSchema">
              <WindowMaximized>false</WindowMaximized>
              <WindowHeight>650</WindowHeight>
              <WindowWidth>1150</WindowWidth>
              <ProfileListWidth>250</ProfileListWidth>
              <Hotkey>S</Hotkey>
              <HotkeyModifierKeys>Alt Control</HotkeyModifierKeys>
              <GpuPreference>0</GpuPreference>
              <GpuPreferenceChangeCount>0</GpuPreferenceChangeCount>
              <SetupPhase>0</SetupPhase>
              <StartAsAdmin>false</StartAsAdmin>
              <StartAtWindowsStartup>false</StartAtWindowsStartup>
              <MinimizeToTray>false</MinimizeToTray>
              <CloseToTray>false</CloseToTray>
              <Language>System</Language>
              <Theme>System</Theme>
              <FrameGenerationCollapsed>false</FrameGenerationCollapsed>
              <CursorOptionsCollapsed>false</CursorOptionsCollapsed>
              <RenderingOptionsCollapsed>false</RenderingOptionsCollapsed>
              <CaptureOptionsCollapsed>false</CaptureOptionsCollapsed>
              <GpuDisplayOptionsCollapsed>false</GpuDisplayOptionsCollapsed>
              <CropInputOptionsCollapsed>false</CropInputOptionsCollapsed>
              <BehaviorCollapsed>false</BehaviorCollapsed>
              <LegacyOptionsCollapsed>false</LegacyOptionsCollapsed>
              <GameProfiles>
                <Profile>
                  <Title>Default</Title>
                  <AutoScale>false</AutoScale>
                  <AutoScaleDelay>0</AutoScaleDelay>
                  <ScalingMode>Auto</ScalingMode>
                  <ScalingFitMode>AspectRatio</ScalingFitMode>
                  <ScaleFactor>1.5</ScaleFactor>
                  <ResizeBeforeScaling>false</ResizeBeforeScaling>
                  <WindowedMode>false</WindowedMode>
                  <ScalingType>Off</ScalingType>
                  <FSRType>ORIGINAL</FSRType>
                  <LS1Type>BALANCED</LS1Type>
                  <LSFG2Mode>X2</LSFG2Mode>
                  <LSFG3Mode1>FIXED</LSFG3Mode1>
                  <LSFG3Multiplier>2</LSFG3Multiplier>
                  <LSFG3Target>120</LSFG3Target>
                  <LSFGFlowScale>100</LSFGFlowScale>
                  <LSFGSize>BALANCED</LSFGSize>
                  <Anime4kType>S</Anime4kType>
                  <Sharpness>5</Sharpness>
                  <LS1Sharpness>1</LS1Sharpness>
                  <VRS>false</VRS>
                  <FrameGeneration>Off</FrameGeneration>
                  <ClipCursor>true</ClipCursor>
                  <AdjustCursorSpeed>false</AdjustCursorSpeed>
                  <HideCursor>false</HideCursor>
                  <ScaleCursor>false</ScaleCursor>
                  <SyncMode>DEFAULT</SyncMode>
                  <MaxFrameLatency>3</MaxFrameLatency>
                  <GsyncSupport>true</GsyncSupport>
                  <HdrSupport>false</HdrSupport>
                  <DrawFps>true</DrawFps>
                  <CaptureApi>DXGI</CaptureApi>
                  <QueueTarget>1</QueueTarget>
                  <PreferredGpuId>0</PreferredGpuId>
                  <OutputDisplayId>0</OutputDisplayId>
                  <CropInput>false</CropInput>
                  <CropInputLeft>0</CropInputLeft>
                  <CropInputTop>0</CropInputTop>
                  <CropInputRight>0</CropInputRight>
                  <CropInputBottom>0</CropInputBottom>
                  <MultiDisplayMode>false</MultiDisplayMode>
                </Profile>
              </GameProfiles>
            </Settings>
            """;

        private const string HadesExe = @"C:\Games\Hades\x64\Hades.exe";

        // The real file with a second profile for one game, as Lossless Scaling's profile list adds it.
        private static string WithGameProfile(string filter) => Real.Replace("    </Profile>\n  </GameProfiles>", $"""
                </Profile>
                <Profile>
                  <Title>Hades</Title>
                  <Filter>{filter}</Filter>
                  <ScalingType>LS1</ScalingType>
                  <LSFG3Mode1>FIXED</LSFG3Mode1>
                  <LSFG3Multiplier>2</LSFG3Multiplier>
                  <FrameGeneration>Off</FrameGeneration>
                  <DrawFps>true</DrawFps>
                </Profile>
              </GameProfiles>
            """.Replace("\r\n", "\n"));

        private static void Same((int? Multiplier, bool? DrawFps, string? Profile) expected, (int? Multiplier, bool? DrawFps, string? Profile) actual)
        {
            Assert.Equal(expected.Multiplier, actual.Multiplier);
            Assert.Equal(expected.DrawFps, actual.DrawFps);
            Assert.Equal(expected.Profile, actual.Profile);
        }

        /// <summary>The lines of two texts that differ, as (before, after) pairs; both must have as many lines.</summary>
        private static (string, string)[] Differences(string before, string after)
        {
            var a = before.Split('\n');
            var b = after.Split('\n');
            Assert.Equal(a.Length, b.Length);
            return a.Zip(b).Where(p => p.First != p.Second).ToArray();
        }

        [Theory]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(4)]
        public void SetsEachMultiplierInTheDefaultProfile(int multiplier)
        {
            var edit = LosslessScalingRules.WithFrameGeneration(Real, HadesExe, "Hades", multiplier);
            Assert.Null(edit.Problem);
            Assert.True(edit.Changed);
            Assert.Equal("Default", edit.Profile);
            Assert.False(edit.Upscales);
            Same((multiplier, false, "Default"), LosslessScalingRules.FrameGenerationIn(edit.Xml, HadesExe, "Hades"));
            // Only the lines Scarlett sets changed: everything else (the declaration, indentation, other options) is as it was.
            var expected = new List<(string, string)>
            {
                ("      <FrameGeneration>Off</FrameGeneration>", "      <FrameGeneration>LSFG3</FrameGeneration>"),
                ("      <DrawFps>true</DrawFps>", "      <DrawFps>false</DrawFps>"),
            };
            if (multiplier != 2) expected.Insert(0, ("      <LSFG3Multiplier>2</LSFG3Multiplier>", $"      <LSFG3Multiplier>{multiplier}</LSFG3Multiplier>"));
            Assert.Equal(expected, Differences(Real, edit.Xml!));
            Assert.StartsWith("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<Settings xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xmlns:xsd=\"http://www.w3.org/2001/XMLSchema\">", edit.Xml);
            Assert.Equal(LosslessScalingRules.ShortcutFrom(Real), LosslessScalingRules.ShortcutFrom(edit.Xml));
        }

        [Fact]
        public void OffTurnsFrameGenerationOffAndLeavesTheRest()
        {
            var on = LosslessScalingRules.WithFrameGeneration(Real, null, null, 3).Xml!;
            var off = LosslessScalingRules.WithFrameGeneration(on, null, null, 0);
            Assert.True(off.Changed);
            Assert.Equal(new[] { ("      <FrameGeneration>LSFG3</FrameGeneration>", "      <FrameGeneration>Off</FrameGeneration>") }, Differences(on, off.Xml!));
            // The multiplier and the frame counter stay as they were (Scarlett doesn't turn the counter back on).
            Same((0, false, "Default"), LosslessScalingRules.FrameGenerationIn(off.Xml, null, null));
            Assert.Contains("<LSFG3Multiplier>3</LSFG3Multiplier>", off.Xml);
        }

        [Fact]
        public void ChangingToWhatItAlreadyHoldsChangesNothing()
        {
            var off = LosslessScalingRules.WithFrameGeneration(Real, null, null, 0);
            Assert.False(off.Changed);
            Assert.Equal(Real, off.Xml);
            var once = LosslessScalingRules.WithFrameGeneration(Real, null, null, 4);
            var twice = LosslessScalingRules.WithFrameGeneration(once.Xml, null, null, 4);
            Assert.True(once.Changed);
            Assert.False(twice.Changed);
            Assert.Equal(once.Xml, twice.Xml);
        }

        [Fact]
        public void KeepsWindowsLineEndings()
        {
            var crlf = Real.Replace("\n", "\r\n");
            var edit = LosslessScalingRules.WithFrameGeneration(crlf, null, null, 2);
            Assert.True(edit.Changed);
            Assert.DoesNotContain("\n", edit.Xml!.Replace("\r\n", ""));
            Assert.Equal(Real.Split('\n').Length, edit.Xml.Split("\r\n").Length);
            Assert.Equal(LosslessScalingRules.WithFrameGeneration(Real, null, null, 2).Xml, edit.Xml.Replace("\r\n", "\n"));
        }

        [Fact]
        public void LeavesUpscalingAsItIs()
        {
            var upscaling = Real.Replace("<ScalingType>Off</ScalingType>", "<ScalingType>LS1</ScalingType>");
            var edit = LosslessScalingRules.WithFrameGeneration(upscaling, null, null, 3);
            Assert.True(edit.Upscales);
            Assert.Contains("<ScalingType>LS1</ScalingType>", edit.Xml);
            Assert.True(LosslessScalingRules.WithFrameGeneration(upscaling, null, null, 0).Upscales);
        }

        [Fact]
        public void ChangesTheGamesOwnProfileWhenItHasOne()
        {
            foreach (var (filter, exe, title) in new[]
            {
                ("Hades.exe", HadesExe, "Something else"),
                ("hades.EXE", HadesExe, null),
                (HadesExe, HadesExe, null),
                ("Other.exe; Hades.exe ;Third.exe", HadesExe, null),
                ("Hades", null, "Hades"),
            })
            {
                var settings = WithGameProfile(filter);
                var edit = LosslessScalingRules.WithFrameGeneration(settings, exe, title, 3);
                Assert.Equal("Hades", edit.Profile);
                Assert.True(edit.Upscales);
                Same((3, false, "Hades"), LosslessScalingRules.FrameGenerationIn(edit.Xml, exe, title));
                // Default is untouched.
                Same((0, true, "Default"), LosslessScalingRules.FrameGenerationIn(edit.Xml, @"C:\Games\Other\Game.exe", "Game"));
                Assert.Contains("<LSFG3Multiplier>2</LSFG3Multiplier>", edit.Xml);
            }
            // Another game, or none named: Default.
            Assert.Equal("Default", LosslessScalingRules.WithFrameGeneration(WithGameProfile("Hades.exe"), @"C:\Games\Celeste\Celeste.exe", "Celeste", 2).Profile);
            Assert.Equal("Default", LosslessScalingRules.WithFrameGeneration(WithGameProfile("Hades.exe"), null, null, 2).Profile);
            Assert.Equal("Default", LosslessScalingRules.WithFrameGeneration(WithGameProfile(""), HadesExe, "Hades", 2).Profile);
        }

        [Fact]
        public void AddsMissingElementsBesideTheirNeighbours()
        {
            var missing = Real.Replace("      <LSFG3Mode1>FIXED</LSFG3Mode1>\n", "")
                              .Replace("      <LSFG3Multiplier>2</LSFG3Multiplier>\n", "")
                              .Replace("      <DrawFps>true</DrawFps>\n", "");
            var edit = LosslessScalingRules.WithFrameGeneration(missing, null, null, 3);
            Assert.True(edit.Changed);
            Same((3, false, "Default"), LosslessScalingRules.FrameGenerationIn(edit.Xml, null, null));
            var lines = edit.Xml!.Split('\n');
            int i = Array.IndexOf(lines, "      <LSFG2Mode>X2</LSFG2Mode>");
            Assert.Equal("      <LSFG3Mode1>FIXED</LSFG3Mode1>", lines[i + 1]);
            Assert.Equal("      <LSFG3Multiplier>3</LSFG3Multiplier>", lines[i + 2]);
            Assert.Equal("      <LSFG3Target>120</LSFG3Target>", lines[i + 3]);
            int h = Array.IndexOf(lines, "      <HdrSupport>false</HdrSupport>");
            Assert.Equal("      <DrawFps>false</DrawFps>", lines[h + 1]);
            Assert.Equal("      <CaptureApi>DXGI</CaptureApi>", lines[h + 2]);
            Assert.Equal(Real.Split('\n').Length, lines.Length);
        }

        [Fact]
        public void AddsToAProfileWithNothingAroundThem()
        {
            const string bare = "<?xml version=\"1.0\"?>\n<Settings>\n  <GameProfiles>\n    <Profile>\n      <Title>Default</Title>\n    </Profile>\n  </GameProfiles>\n</Settings>";
            var edit = LosslessScalingRules.WithFrameGeneration(bare, null, null, 2);
            Same((2, false, "Default"), LosslessScalingRules.FrameGenerationIn(edit.Xml, null, null));
            Assert.Contains("      <Title>Default</Title>\n      <LSFG3Mode1>FIXED</LSFG3Mode1>\n      <LSFG3Multiplier>2</LSFG3Multiplier>\n      <FrameGeneration>LSFG3</FrameGeneration>\n      <DrawFps>false</DrawFps>\n    </Profile>", edit.Xml);
        }

        [Fact]
        public void NeverChangesWhatIsntItsSettings()
        {
            foreach (var text in new[]
            {
                null, "", "  ", "\0\0", "<Settings><GameProfiles>", "<Other><GameProfiles><Profile><Title>Default</Title></Profile></GameProfiles></Other>",
                "<Settings><Hotkey>S</Hotkey></Settings>", "<Settings><GameProfiles /></Settings>",
                Real.Replace("<FrameGeneration>Off</FrameGeneration>", "<FrameGeneration><Mode>Off</Mode></FrameGeneration>"),
            })
            {
                var edit = LosslessScalingRules.WithFrameGeneration(text, null, null, 2);
                Assert.Null(edit.Xml);
                Assert.False(edit.Changed);
                Assert.NotNull(edit.Problem);
            }
            Assert.False(LosslessScalingRules.CanEditFrameGeneration(null));
            Assert.False(LosslessScalingRules.CanEditFrameGeneration("<Settings><Hotkey>S</Hotkey></Settings>"));
            Assert.True(LosslessScalingRules.CanEditFrameGeneration(Real));
        }

        [Fact]
        public void ReadsOnlyTheFrameGenerationItOffers()
        {
            Same((0, true, "Default"), LosslessScalingRules.FrameGenerationIn(Real, null, null));
            Assert.Null(LosslessScalingRules.FrameGenerationIn(Real.Replace("<FrameGeneration>Off", "<FrameGeneration>LSFG2"), null, null).Multiplier);
            var adaptive = Real.Replace("<FrameGeneration>Off", "<FrameGeneration>LSFG3").Replace("<LSFG3Mode1>FIXED", "<LSFG3Mode1>ADAPTIVE");
            Assert.Null(LosslessScalingRules.FrameGenerationIn(adaptive, null, null).Multiplier);
            Same((null, null, null), LosslessScalingRules.FrameGenerationIn("<Settings>", null, null));
        }

        [Fact]
        public void TheTileTogglesAndTheMenuSteps()
        {
            Assert.Equal(2, LosslessScalingRules.ToggledFrameGen(0));
            Assert.Equal(0, LosslessScalingRules.ToggledFrameGen(2));
            Assert.Equal(0, LosslessScalingRules.ToggledFrameGen(3));
            Assert.Equal(0, LosslessScalingRules.ToggledFrameGen(4));
            Assert.Equal(2, LosslessScalingRules.SteppedFrameGen(0, +1));
            Assert.Equal(4, LosslessScalingRules.SteppedFrameGen(4, +1));
            Assert.Equal(0, LosslessScalingRules.SteppedFrameGen(0, -1));
            Assert.Equal(2, LosslessScalingRules.SteppedFrameGen(3, -1));
            Assert.Equal(0, LosslessScalingRules.FrameGenChoice(1));
            Assert.Equal(4, LosslessScalingRules.FrameGenChoice(20));
        }
    }
}
