using Scarlett.Services.Power;
using System;
using System.Text.RegularExpressions;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// The script that switches Armoury Crate off or back on, as administrator. Its service can leave a stop request
    /// unanswered for minutes, so nothing in the script may wait on it without a deadline.
    /// </summary>
    public sealed class ArmouryCrateScriptsTests
    {
        private const string Slot = "if ($true) { Set-ItemProperty 'HKLM:\\SOFTWARE\\Example' Name 'value' }";
        private const string Others = "Step 'g-helper-off'\n$ghTasks = @()";

        private static string Change(bool enabled) => ArmouryCrateScripts.ChangeScript(enabled, Slot, Others);

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void NothingWaitsOnTheServicesWithoutADeadline(bool enabled)
        {
            string script = Change(enabled);
            // Stop-Service waits out the Service Control Manager's 90 s timeout even with -NoWait, and Start-Service waits
            // as long as a service says it is starting; WaitForStatus without a timeout waits forever.
            Assert.DoesNotContain("Stop-Service", script);
            Assert.DoesNotContain("Start-Service", script);
            Assert.DoesNotContain("WaitForStatus", script);
            Assert.DoesNotContain("-Wait", script);
            // Requests go out through sc.exe, a system program by its full path, in its own process.
            Assert.Contains("Join-Path $env:SystemRoot 'System32\\sc.exe'", script);
            Assert.Contains("Start-Process -FilePath $sc -ArgumentList $verb, $name -WindowStyle Hidden", script);
            // Every wait loop has a deadline.
            Assert.Contains("[DateTime]::UtcNow -lt $deadline", script);
        }

        [Fact]
        public void SwitchingOffTakesSecondsWhateverTheServicesDo()
        {
            string off = Change(enabled: false);
            int read = off.IndexOf("Get-CimInstance Win32_Service", StringComparison.Ordinal);
            int disable = off.IndexOf("-StartupType Disabled", StringComparison.Ordinal);
            int stop = off.IndexOf("Send-Control 'stop'", StringComparison.Ordinal);
            int grace = off.IndexOf("Wait-Until { @(Services-Not 'Stopped').Count -eq 0 } 5", StringComparison.Ordinal);
            int end = off.IndexOf("@(Leftovers) | Stop-Process -Force", StringComparison.Ordinal);
            int gone = off.IndexOf("Wait-Until { @(Leftovers).Count -eq 0 } 5", StringComparison.Ordinal);
            // The services' processes are read before anything changes, then: disable, ask, a few seconds, end, confirm.
            Assert.True(read > 0 && read < disable && disable < stop && stop < grace && grace < end && end < gone,
                $"read {read}, disable {disable}, stop {stop}, grace {grace}, end {end}, gone {gone}");
            // Neither wait fails the handoff: a service whose process is gone is stopped, whatever its status says.
            Assert.Contains("$null = Wait-Until { @(Services-Not 'Stopped')", off);
            Assert.Contains("$null = Wait-Until { @(Leftovers)", off);
            // The services' own processes are ended by id only while they are still the same program, never a shared host.
            Assert.Contains("$now.ProcessName -eq $recorded.Name", off);
            Assert.Contains("-ne 'svchost'", off);
            Assert.Contains("'ArmouryCrateSE.Service','ArmouryCrateSE.UserSessionHelper'", off);
            // Bounded: the grace and the confirmation are the only waits switching off (the third is the "on" branch's).
            Assert.Equal(3, Regex.Matches(off, @"Wait-Until \{").Count);
            Assert.True(ArmouryCrateScripts.StopGraceSeconds + ArmouryCrateScripts.EndSeconds <= 10);
        }

        [Fact]
        public void SwitchingOnGivesUpAfterADeadlineAndRollsBack()
        {
            string on = Change(enabled: true);
            Assert.Contains("$enable = $true", on);
            Assert.Contains("Send-Control 'start' $service.Name", on);
            Assert.Contains("if (-not (Wait-Until { @(Services-Not 'Running').Count -eq 0 } 15)) { throw 'Armoury Crate did not start' }", on);
            // The rollback only sends requests too: it can't hang on a service that doesn't answer.
            Assert.Contains("Send-Control $(if ($service.WasRunning) { 'start' } else { 'stop' }) $service.Name", on);
            Assert.Contains("exit 1", on);
        }

        [Fact]
        public void TheStepsAndTheOtherAppsAreInTheirPlaces()
        {
            string off = Change(enabled: false), on = Change(enabled: true);
            Assert.Contains("Step 'maker-off'", off);
            Assert.Contains("Step 'maker-on'", on);
            int others = off.IndexOf(Others, StringComparison.Ordinal);
            int widget = off.IndexOf("Step 'widget'", StringComparison.Ordinal);
            int slot = off.IndexOf(Slot, StringComparison.Ordinal);
            int catchAt = off.IndexOf("} catch {", others, StringComparison.Ordinal);
            // The other apps and the slot run after Armoury Crate's own change, inside the same rollback.
            Assert.True(off.IndexOf("Step 'maker-off'", StringComparison.Ordinal) < others && others < widget && widget < slot && slot < catchAt);
        }

        [Fact]
        public void PowerShellAcceptsBothScripts()
        {
            if (!OperatingSystem.IsWindows()) return;
            Assert.Equal("", LegionScriptsTests.ParseErrors(Change(enabled: false)));
            Assert.Equal("", LegionScriptsTests.ParseErrors(Change(enabled: true)));
        }
    }
}
