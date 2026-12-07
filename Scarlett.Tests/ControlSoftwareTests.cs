using Scarlett.Services.Power;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// Which device control software has the hardware when Scarlett doesn't (Armoury Crate, or G-Helper or Handheld
    /// Companion run in its place), what Scarlett can hand the device to, and the G-Helper pieces of the handoff.
    /// </summary>
    public sealed class ControlSoftwareTests
    {
        private static ControlAppState ArmouryCrate(bool installed = true, bool running = false) =>
            new(ControlSoftware.ArmouryCrate, "Armoury Crate", installed, running, Scripted: true, Maker: true);
        private static ControlAppState GHelper(bool installed = false, bool running = false) =>
            new(ControlSoftware.GHelper, "G-Helper", installed || running, running, Scripted: true);
        private static ControlAppState HandheldCompanion(bool running = false) =>
            new(ControlSoftware.HandheldCompanion, "Handheld Companion", running, running, Scripted: false);

        private const string Sid = "S-1-5-21-1004336348-1177238915-682003330-1001";

        [Fact]
        public void TheMakersSoftwareOwnsTheDeviceByDefault()
        {
            var apps = new[] { ArmouryCrate(running: true), GHelper(), HandheldCompanion() };
            Assert.Equal(ControlSoftware.ArmouryCrate, ControlSoftware.Owner(apps, remembered: null).Id);
            // Nothing found at all (Armoury Crate removed): still the maker's, so the texts have a name.
            Assert.Equal(ControlSoftware.ArmouryCrate, ControlSoftware.Owner(new[] { ArmouryCrate(installed: false), GHelper() }, null).Id);
        }

        [Fact]
        public void ARunningThirdPartyAppOwnsTheDeviceEvenBesideTheMakers()
        {
            var apps = new[] { ArmouryCrate(running: true), GHelper(running: true), HandheldCompanion() };
            Assert.Equal(ControlSoftware.GHelper, ControlSoftware.Owner(apps, remembered: null).Id);
            Assert.Equal(ControlSoftware.GHelper, ControlSoftware.Owner(apps, remembered: ControlSoftware.GHelper).Id);
        }

        [Fact]
        public void TheRememberedAppKeepsTheDeviceWhileItRuns()
        {
            // Scarlett handed the device to Armoury Crate; G-Helper started since for fans or lighting doesn't take it over.
            var apps = new[] { ArmouryCrate(running: true), GHelper(running: true), HandheldCompanion() };
            Assert.Equal(ControlSoftware.ArmouryCrate, ControlSoftware.Owner(apps, remembered: ControlSoftware.ArmouryCrate).Id);
            // Remembered but not running: a running app has the device.
            Assert.Equal(ControlSoftware.GHelper,
                ControlSoftware.Owner(new[] { ArmouryCrate(), GHelper(running: true) }, ControlSoftware.ArmouryCrate).Id);
        }

        private static string Describe(ControlConflict conflict) => conflict.Resource + ": " + string.Join(" + ", conflict.Apps);

        [Fact]
        public void GHelperBesideArmouryCrateIsAlsoRunningAndOverlapsEverywhere()
        {
            var apps = new[] { ArmouryCrate(running: true), GHelper(running: true), HandheldCompanion() };
            var status = ControlSoftware.Status(false, apps, ControlSoftware.ArmouryCrate, GHelperScripts.ModeAuto);
            Assert.False(status.Scarlett);
            Assert.Equal(ControlSoftware.ArmouryCrate, status.Owner.Id);
            Assert.Equal(new[] { ControlSoftware.GHelper }, status.AlsoRunning.Select(app => app.Id));
            Assert.Equal(new[] { "Power: Armoury Crate + G-Helper", "Controller: Armoury Crate + G-Helper", "Buttons: Armoury Crate + G-Helper" },
                status.Conflicts.Select(Describe));
        }

        [Theory]
        [InlineData(GHelperScripts.ModeAuto, true)]
        [InlineData(GHelperScripts.ModeWasd, true)]
        [InlineData(GHelperScripts.ModeMouse, true)]
        [InlineData(null, true)]                       // settings unreadable: assume it does
        [InlineData(7, true)]                          // a mode Scarlett doesn't know
        [InlineData(GHelperScripts.ModeGamepad, false)]
        [InlineData(GHelperScripts.ModeSkip, false)]
        public void GHelperUnderScarlettControlOverlapsOnTheControllerUnlessItLeavesItAlone(int? mode, bool controller)
        {
            var apps = new[] { ArmouryCrate(), GHelper(running: true), HandheldCompanion() };
            var status = ControlSoftware.Status(true, apps, ControlSoftware.ArmouryCrate, mode);
            Assert.True(status.Scarlett);
            // Handing back goes to the app that runs (Owner's rules), not to Armoury Crate, which Scarlett took it from.
            Assert.Equal(ControlSoftware.GHelper, status.Owner.Id);
            Assert.Equal(new[] { ControlSoftware.GHelper }, status.AlsoRunning.Select(app => app.Id));
            var expected = controller
                ? new[] { "Power: Scarlett + G-Helper", "Controller: Scarlett + G-Helper", "Buttons: Scarlett + G-Helper" }
                : new[] { "Power: Scarlett + G-Helper", "Buttons: Scarlett + G-Helper" };
            Assert.Equal(expected, status.Conflicts.Select(Describe));
        }

        [Fact]
        public void HandheldCompanionBesideGHelperOverlapsWithIt()
        {
            var apps = new[] { ArmouryCrate(), GHelper(running: true), HandheldCompanion(running: true) };
            var status = ControlSoftware.Status(false, apps, ControlSoftware.GHelper, GHelperScripts.ModeGamepad);
            Assert.Equal(ControlSoftware.GHelper, status.Owner.Id);
            Assert.Equal(new[] { ControlSoftware.HandheldCompanion }, status.AlsoRunning.Select(app => app.Id));
            // G-Helper in Gamepad mode leaves the controller to Handheld Companion alone.
            Assert.Equal(new[] { "Power: G-Helper + Handheld Companion", "Buttons: G-Helper + Handheld Companion" },
                status.Conflicts.Select(Describe));
        }

        [Fact]
        public void WithNothingRunningThereIsNothingElseAndNoConflict()
        {
            var apps = new[] { ArmouryCrate(), GHelper(installed: true), HandheldCompanion() };
            var handedBack = ControlSoftware.Status(false, apps, null, null);
            Assert.Equal(ControlSoftware.ArmouryCrate, handedBack.Owner.Id);
            Assert.Empty(handedBack.AlsoRunning);
            Assert.Empty(handedBack.Conflicts);
            // Scarlett alone in control: nobody to overlap with.
            var scarlett = ControlSoftware.Status(true, apps, ControlSoftware.GHelper, null);
            Assert.Equal(ControlSoftware.GHelper, scarlett.Owner.Id);
            Assert.Empty(scarlett.AlsoRunning);
            Assert.Empty(scarlett.Conflicts);
            Assert.Equal("Scarlett in control (hands back to G-Helper)", scarlett.Describe());
        }

        [Fact]
        public void TheDescriptionTellsStatusesApart()
        {
            var apps = new[] { ArmouryCrate(running: true), GHelper(running: true) };
            Assert.Equal("Armoury Crate in control; also running: G-Helper; Power: Armoury Crate + G-Helper; Buttons: Armoury Crate + G-Helper",
                ControlSoftware.Status(false, apps, ControlSoftware.ArmouryCrate, GHelperScripts.ModeGamepad).Describe());
            Assert.NotEqual(ControlSoftware.Status(false, apps, ControlSoftware.ArmouryCrate, GHelperScripts.ModeGamepad).Describe(),
                ControlSoftware.Status(false, apps, ControlSoftware.ArmouryCrate, GHelperScripts.ModeAuto).Describe());
        }

        [Fact]
        public void WithNothingRunningTheRememberedAppGetsTheDeviceBack()
        {
            // Scarlett in control: everything is off. It took the device from G-Helper, so that is where it goes back.
            var apps = new[] { ArmouryCrate(), GHelper(installed: true), HandheldCompanion() };
            Assert.Equal(ControlSoftware.GHelper, ControlSoftware.Owner(apps, ControlSoftware.GHelper).Id);
            // Unless it is gone since.
            Assert.Equal(ControlSoftware.ArmouryCrate, ControlSoftware.Owner(new[] { ArmouryCrate(), GHelper() }, ControlSoftware.GHelper).Id);
        }

        [Fact]
        public void ChoicesAreTheInstalledAppsScarlettCanSwitch()
        {
            var both = ControlSoftware.Choices(new[] { ArmouryCrate(), GHelper(installed: true), HandheldCompanion(running: true) });
            Assert.Equal(new[] { ControlSoftware.ArmouryCrate, ControlSoftware.GHelper }, both.Select(app => app.Id));

            // Armoury Crate removed for G-Helper: only G-Helper is offered.
            var gHelperOnly = ControlSoftware.Choices(new[] { ArmouryCrate(installed: false), GHelper(installed: true) });
            Assert.Equal(new[] { ControlSoftware.GHelper }, gHelperOnly.Select(app => app.Id));

            // Nothing found: the maker's stays, so handing back is always possible.
            var none = ControlSoftware.Choices(new[] { ArmouryCrate(installed: false), GHelper() });
            Assert.Equal(new[] { ControlSoftware.ArmouryCrate }, none.Select(app => app.Id));
        }

        [Fact]
        public void SetupOffersEveryChoiceAndKeepsARunningOwnerOutsideThem()
        {
            // Armoury Crate and G-Helper installed, G-Helper in control: both offered, as in Settings.
            var both = new[] { ArmouryCrate(), GHelper(running: true), HandheldCompanion() };
            Assert.Equal(new[] { ControlSoftware.ArmouryCrate, ControlSoftware.GHelper },
                ControlSoftware.SetupChoices(both, ControlSoftware.Owner(both, null)).Select(app => app.Id));

            // Handheld Companion has the device: offered last, so it can be kept, though Settings doesn't list it.
            var companion = new[] { ArmouryCrate(), GHelper(), HandheldCompanion(running: true) };
            var owner = ControlSoftware.Owner(companion, null);
            Assert.Equal(ControlSoftware.HandheldCompanion, owner.Id);
            Assert.Equal(new[] { ControlSoftware.ArmouryCrate, ControlSoftware.HandheldCompanion },
                ControlSoftware.SetupChoices(companion, owner).Select(app => app.Id));

            // An owner that isn't there (Armoury Crate removed, nothing running) isn't offered.
            var gone = new[] { ArmouryCrate(installed: false), GHelper(installed: true) };
            Assert.Equal(new[] { ControlSoftware.GHelper },
                ControlSoftware.SetupChoices(gone, ControlSoftware.Owner(gone, null)).Select(app => app.Id));
        }

        [Fact]
        public void AnAppScarlettCannotSwitchOffBlocksTheSwitchWhileItRuns()
        {
            var apps = new[] { ArmouryCrate(), GHelper(running: true), HandheldCompanion(running: true) };
            Assert.Equal(ControlSoftware.HandheldCompanion, ControlSoftware.Blocking(apps, target: null)?.Id);
            Assert.Equal(ControlSoftware.HandheldCompanion, ControlSoftware.Blocking(apps, ControlSoftware.ArmouryCrate)?.Id);
            // Stepping back for it is fine, and so is any switch once it is closed (G-Helper is switched off by Scarlett).
            Assert.Null(ControlSoftware.Blocking(apps, ControlSoftware.HandheldCompanion));
            Assert.Null(ControlSoftware.Blocking(new[] { ArmouryCrate(), GHelper(running: true), HandheldCompanion() }, null));
        }

        [Fact]
        public void AThirdPartyAppRunningUnderScarlettControlIsNoticed()
        {
            Assert.Equal(ControlSoftware.GHelper, ControlSoftware.RunningThirdParty(new[] { ArmouryCrate(), GHelper(running: true) })?.Id);
            // The maker's own coming back is the backend's to notice (its services), not this.
            Assert.Null(ControlSoftware.RunningThirdParty(new[] { ArmouryCrate(running: true), GHelper(installed: true) }));
        }

        [Fact]
        public void GHelperIsSwitchedThroughItsOwnStartupTask()
        {
            string off = GHelperScripts.Off(Sid), on = GHelperScripts.On(Sid);
            // Its "Run on startup" task: per user, and the plain name older versions used. Not the charge-limit task.
            Assert.Contains($"'GHelper_{Sid}','GHelper'", off);
            Assert.DoesNotContain("GHelperCharge", off);
            Assert.Contains("Disable-ScheduledTask", off);
            Assert.Contains("Stop-Process -Force", off);
            Assert.Contains("Enable-ScheduledTask", on);
            Assert.Contains("Start-ScheduledTask", on);
            // The handoff runs as administrator: it never starts a program itself, only the task as it was registered.
            Assert.DoesNotContain("Start-Process", on);
            // Each marks its step first, for the progress window.
            Assert.StartsWith("Step 'g-helper-off'\n", off);
            Assert.StartsWith("Step 'g-helper-on'\n", on);
        }

        private static ControlAppState LegionSpace(bool installed = true, bool running = false) =>
            new(ControlSoftware.LegionSpace, "Legion Space", installed, running, Scripted: true, Maker: true);

        [Fact]
        public void TakingTheDeviceFromGHelperSwitchesBothOffAndResetsAnAllysControls()
        {
            var apps = new[] { ArmouryCrate(), GHelper(running: true), HandheldCompanion() };
            Assert.Equal(new[]
            {
                ControlSwitchStep.Approve, ControlSwitchStep.MakerOff, ControlSwitchStep.GHelperOff,
                ControlSwitchStep.Widget, ControlSwitchStep.Controls, ControlSwitchStep.Finish,
            }, ControlSoftware.Steps(apps, target: null, allyControls: true));
            // G-Helper installed but not running: it is still switched off (its startup task), but left no controls to reset.
            Assert.DoesNotContain(ControlSwitchStep.Controls,
                ControlSoftware.Steps(new[] { ArmouryCrate(), GHelper(installed: true) }, null, allyControls: true));
        }

        [Fact]
        public void HandingTheDeviceToGHelperSwitchesArmouryCrateOff()
        {
            var apps = new[] { ArmouryCrate(), GHelper(installed: true), HandheldCompanion() };
            Assert.Equal(new[]
            {
                ControlSwitchStep.Approve, ControlSwitchStep.MakerOff, ControlSwitchStep.GHelperOn,
                ControlSwitchStep.Widget, ControlSwitchStep.Finish,
            }, ControlSoftware.Steps(apps, ControlSoftware.GHelper, allyControls: true));
            // Armoury Crate removed for G-Helper: nothing of it to switch off.
            Assert.Equal(new[] { ControlSwitchStep.Approve, ControlSwitchStep.GHelperOn, ControlSwitchStep.Widget, ControlSwitchStep.Finish },
                ControlSoftware.Steps(new[] { ArmouryCrate(installed: false), GHelper(installed: true) }, ControlSoftware.GHelper, true));
        }

        [Fact]
        public void WithOnlyArmouryCrateTheSwitchIsItsServicesAndTheWidget()
        {
            var apps = new[] { ArmouryCrate(running: true), GHelper(), HandheldCompanion() };
            Assert.Equal(new[] { ControlSwitchStep.Approve, ControlSwitchStep.MakerOff, ControlSwitchStep.Widget, ControlSwitchStep.Finish },
                ControlSoftware.Steps(apps, null, allyControls: true));
            Assert.Equal(new[] { ControlSwitchStep.Approve, ControlSwitchStep.MakerOn, ControlSwitchStep.Widget, ControlSwitchStep.Finish },
                ControlSoftware.Steps(new[] { ArmouryCrate(), GHelper(), HandheldCompanion() }, ControlSoftware.ArmouryCrate, true));
        }

        [Fact]
        public void ControlsAreOnlyResetOnAnAlly()
        {
            // A non-Ally ASUS device with G-Helper: there is no Ally controller to put back in gamepad mode.
            var apps = new[] { ArmouryCrate(), GHelper(running: true) };
            Assert.Equal(new[]
            {
                ControlSwitchStep.Approve, ControlSwitchStep.MakerOff, ControlSwitchStep.GHelperOff,
                ControlSwitchStep.Widget, ControlSwitchStep.Finish,
            }, ControlSoftware.Steps(apps, null, allyControls: false));
            // A Legion Go: Legion Space is the maker's, and there is no G-Helper.
            Assert.Equal(new[] { ControlSwitchStep.Approve, ControlSwitchStep.MakerOn, ControlSwitchStep.Widget, ControlSwitchStep.Finish },
                ControlSoftware.Steps(new[] { LegionSpace(), HandheldCompanion() }, ControlSoftware.LegionSpace, allyControls: false));
        }

        [Theory]
        [InlineData("maker-off", ControlSwitchStep.MakerOff)]
        [InlineData("maker-on", ControlSwitchStep.MakerOn)]
        [InlineData("g-helper-off", ControlSwitchStep.GHelperOff)]
        [InlineData("g-helper-on", ControlSwitchStep.GHelperOn)]
        [InlineData("widget", ControlSwitchStep.Widget)]
        public void HandoffMarkersStandForTheirSteps(string marker, ControlSwitchStep step) =>
            Assert.Equal(step, ControlSoftware.StepFor(marker));

        [Theory]
        [InlineData("approved")]   // the prompt was answered: no step of its own, the next marker follows at once
        [InlineData("Widget")]
        [InlineData("")]
        [InlineData(null)]
        public void OtherMarkersAreNoStep(string? marker) => Assert.Null(ControlSoftware.StepFor(marker));

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("S-1-5'; Remove-Item C:\\ -Recurse #")]
        [InlineData("Administrator")]
        public void OnlyASidGoesIntoTheScript(string? sid)
        {
            Assert.Null(GHelperScripts.UserTask(sid));
            Assert.Equal(new[] { "GHelper" }, GHelperScripts.TaskNames(sid));
            Assert.DoesNotContain("Remove-Item", GHelperScripts.Off(sid));
        }

        [Theory]
        [InlineData("{}", true)]                                    // Auto is G-Helper's default
        [InlineData("{\"controller_mode\":0}", true)]               // Auto
        [InlineData("{\"controller_mode\":1,\"fan_rpm\":1}", false)] // Gamepad
        [InlineData("{\"controller_mode\":3}", false)]              // Mouse, chosen on purpose
        [InlineData("{\"controller_mode\":-1}", false)]             // Skip
        [InlineData("not json", false)]
        [InlineData("[]", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void AutoControllerModeIsReadFromGHelpersSettings(string? config, bool auto) =>
            Assert.Equal(auto, GHelperScripts.ControllerModeAuto(config));

        private static readonly string[] KeepGHelper = { ControlSoftware.GHelper };

        [Fact]
        public void AKeptAppIsListedButStillConflicts()
        {
            var apps = new[] { ArmouryCrate(), GHelper(running: true), HandheldCompanion() };
            var status = ControlSoftware.Status(true, apps, ControlSoftware.ArmouryCrate, GHelperScripts.ModeGamepad, KeepGHelper);
            Assert.Equal(new[] { ControlSoftware.GHelper }, status.Kept.Select(app => app.Id));
            Assert.Equal(new[] { ControlSoftware.GHelper }, status.AlsoRunning.Select(app => app.Id));
            Assert.Equal(new[] { "Power: Scarlett + G-Helper", "Buttons: Scarlett + G-Helper" }, status.Conflicts.Select(Describe));
            // Kept beside Scarlett, it isn't where the device goes back: that is still what Scarlett took it from.
            Assert.Equal(ControlSoftware.ArmouryCrate, status.Owner.Id);
            Assert.Contains("kept: G-Helper", status.Describe());
            // Not running: nothing kept to list.
            Assert.Empty(ControlSoftware.Status(true, new[] { ArmouryCrate(), GHelper(installed: true) }, null, null, KeepGHelper).Kept);
        }

        [Fact]
        public void AKeptAppBesideArmouryCrateDoesNotTakeItsPlace()
        {
            var apps = new[] { ArmouryCrate(running: true), GHelper(running: true) };
            var status = ControlSoftware.Status(false, apps, null, GHelperScripts.ModeAuto, KeepGHelper);
            Assert.Equal(ControlSoftware.ArmouryCrate, status.Owner.Id);
            Assert.Equal(new[] { ControlSoftware.GHelper }, status.Kept.Select(app => app.Id));
            // Armoury Crate removed and nothing else there: the kept app is all that has the device.
            Assert.Equal(ControlSoftware.GHelper,
                ControlSoftware.Owner(new[] { ArmouryCrate(installed: false), GHelper(running: true) }, ControlSoftware.ArmouryCrate, KeepGHelper).Id);
        }

        [Fact]
        public void TheMakersSoftwareCannotBeKept()
        {
            var keepAll = new[] { ControlSoftware.ArmouryCrate, ControlSoftware.GHelper };
            Assert.False(ControlSoftware.IsKept(ArmouryCrate(running: true), keepAll));
            Assert.True(ControlSoftware.IsKept(GHelper(running: true), keepAll));
            Assert.False(ControlSoftware.CanKeep(ArmouryCrate()));
            Assert.True(ControlSoftware.CanKeep(HandheldCompanion()));
            // Still switched off when Scarlett takes over.
            Assert.Contains(ControlSwitchStep.MakerOff, ControlSoftware.Steps(new[] { ArmouryCrate(running: true) }, null, true, keepAll));
        }

        [Fact]
        public void AKeptAppDoesNotBlockASwitch()
        {
            var apps = new[] { ArmouryCrate(), GHelper(), HandheldCompanion(running: true) };
            var keepCompanion = new[] { ControlSoftware.HandheldCompanion };
            Assert.Equal(ControlSoftware.HandheldCompanion, ControlSoftware.Blocking(apps, null)?.Id);
            Assert.Null(ControlSoftware.Blocking(apps, null, keepCompanion));
            Assert.Null(ControlSoftware.Blocking(apps, ControlSoftware.ArmouryCrate, keepCompanion));
            // Nor does it count as having taken the device back from Scarlett.
            Assert.Equal(ControlSoftware.HandheldCompanion, ControlSoftware.RunningThirdParty(apps)?.Id);
            Assert.Null(ControlSoftware.RunningThirdParty(apps, keepCompanion));
        }

        [Fact]
        public void AKeptGHelperIsLeftAloneBySwitches()
        {
            var apps = new[] { ArmouryCrate(running: true), GHelper(running: true), HandheldCompanion() };
            // Taking control: Armoury Crate off; G-Helper, its startup task and the controls it set are left as they are.
            Assert.Equal(new[] { ControlSwitchStep.Approve, ControlSwitchStep.MakerOff, ControlSwitchStep.Widget, ControlSwitchStep.Finish },
                ControlSoftware.Steps(apps, null, allyControls: true, KeepGHelper));
            var (script, ends) = ControlSoftware.OthersScript(apps, null, Sid, KeepGHelper);
            Assert.Equal("", script);
            Assert.False(ends);
            // Not kept: switched off and ended.
            (script, ends) = ControlSoftware.OthersScript(apps, null, Sid);
            Assert.Contains("Disable-ScheduledTask", script);
            Assert.True(ends);
            // Kept and the target: switched on as usual.
            Assert.Equal(new[] { ControlSwitchStep.Approve, ControlSwitchStep.MakerOff, ControlSwitchStep.GHelperOn, ControlSwitchStep.Widget, ControlSwitchStep.Finish },
                ControlSoftware.Steps(apps, ControlSoftware.GHelper, true, KeepGHelper));
            Assert.Contains("Enable-ScheduledTask", ControlSoftware.OthersScript(apps, ControlSoftware.GHelper, Sid, KeepGHelper).Script);
        }

        [Fact]
        public void AThirdPartyAppInControlHasTheLibraryButtonAndTheMapping()
        {
            var gHelperOnly = new[] { ArmouryCrate(installed: false), GHelper(running: true), HandheldCompanion() };
            Assert.True(ControlSoftware.ThirdPartyHasButtons(ControlSoftware.Status(false, gHelperOnly, ControlSoftware.GHelper, null)));
            var companion = new[] { ArmouryCrate(), GHelper(), HandheldCompanion(running: true) };
            Assert.True(ControlSoftware.ThirdPartyHasButtons(ControlSoftware.Status(false, companion, ControlSoftware.HandheldCompanion, null)));
            // Under Armoury Crate (even with G-Helper kept beside it), under Scarlett, or with the app not running: Scarlett's.
            var both = new[] { ArmouryCrate(running: true), GHelper(running: true) };
            Assert.False(ControlSoftware.ThirdPartyHasButtons(ControlSoftware.Status(false, both, ControlSoftware.ArmouryCrate, null)));
            Assert.False(ControlSoftware.ThirdPartyHasButtons(ControlSoftware.Status(false, both, null, null, KeepGHelper)));
            Assert.False(ControlSoftware.ThirdPartyHasButtons(ControlSoftware.Status(true, gHelperOnly, ControlSoftware.GHelper, null)));
            var stopped = new[] { ArmouryCrate(installed: false), GHelper(installed: true) };
            Assert.False(ControlSoftware.ThirdPartyHasButtons(ControlSoftware.Status(false, stopped, ControlSoftware.GHelper, null)));
        }

        [Theory]
        [InlineData(GHelperScripts.ModeAuto, true)]
        [InlineData(GHelperScripts.ModeGamepad, false)]
        [InlineData(GHelperScripts.ModeSkip, false)]
        public void ScarlettTakesTheControllerBackOnlyFromAnAppThatTookIt(int mode, bool reasserts)
        {
            var apps = new[] { ArmouryCrate(), GHelper(running: true) };
            Assert.Equal(reasserts, ControlSoftware.ReassertsGamepad(ControlSoftware.Status(true, apps, null, mode, KeepGHelper)));
            // Not in control: the controller is the app's business.
            Assert.False(ControlSoftware.ReassertsGamepad(ControlSoftware.Status(false, apps, null, mode)));
        }

        [Theory]
        [InlineData("{}", 0)]                                    // Auto is G-Helper's default
        [InlineData("{\"controller_mode\":1}", 1)]
        [InlineData("{\"controller_mode\":-1}", -1)]
        [InlineData("{\"controller_mode\":3}", 3)]
        [InlineData("{\"controller_mode\":\"1\"}", null)]
        [InlineData("not json", null)]
        [InlineData("[]", null)]
        [InlineData(null, null)]
        public void ControllerModeIsReadFromGHelpersSettings(string? config, int? mode) =>
            Assert.Equal(mode, GHelperScripts.ControllerMode(config));
    }
}
