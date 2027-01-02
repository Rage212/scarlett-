using Scarlett.Services.Devices;
using System;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class ClawExHandoffTests
    {
        [Fact]
        public void HandoffStopsTheMsiStackWithoutPermanentStartupChanges()
        {
            var script = ClawExScript.Text;
            Assert.Contains("@('MSI_Center_M_Server','MSI_Center_M_Updater')", script);
            Assert.Contains("'MSI Foundation Service'", script);
            Assert.Contains("MSI_Center_M_Launcher", script);
            Assert.Contains("Stop-ScheduledTask -InputObject $task", script);
            Assert.Contains("Start-ScheduledTask -InputObject $current", script);
            Assert.Contains("Stop-Service -InputObject $service", script);
            Assert.Contains("Start-Service -Name $script:msiServiceName", script);
            Assert.Contains("IsMsiProcess", script);
            Assert.Contains("if ($initialised) { MaintainMsi }", script);
            Assert.Contains("try { MaintainMsi } catch { $quit=$true; throw }", script);
            Assert.DoesNotContain("Disable-ScheduledTask", script);
            Assert.DoesNotContain("Unregister-ScheduledTask", script);
            Assert.DoesNotContain("Set-Service", script);
            Assert.DoesNotContain("Remove-AppxPackage", script);
            Assert.Contains("finally { RestoreMsi }", script);
        }

        [Fact]
        public void ButtonNotificationQueueIsReadOnlyAndGatedAgainstCompetingSoftware()
        {
            var script=ClawExScript.Text;
            Assert.Contains("$codes += $hex", script);
            Assert.Contains("events=", script);
            Assert.Contains("$events.Count -gt 0 -and -not (Competing)",script);
            Assert.Contains("codes=", script);
        }

        [Fact]
        public void ObservedStartupReadingsUseRecoveryWithoutReplayingInvalidPairs()
        {
            var script = ClawExScript.Text;
            Assert.Contains("$modeByte -eq 0xC6 -and $pl2 -eq 12 -and $pl1 -in @(0,35)", script);
            Assert.Contains("Test-ClawRecoveryReading $old[1] $old[2] $oldAp[3]", script);
            Assert.Contains("if (-not (Test-ClawRecoveryReading $pl1 $pl2 $modeByte))", script);
            Assert.Contains("Kind='automatic'; Pl1=-1; Pl2=-1; Mode=2", script);
            Assert.Contains("Kind='saved'; Pl1=$savedPl1; Pl2=$savedPl2; Mode=6", script);
            Assert.Contains("if (-not (ValidPowerPair $pl1 $pl2))", script);
            Assert.Contains("RestorePower", script);
            Assert.DoesNotContain("Limits $old[1] $old[2]", script);
        }

        [Fact]
        public void HandoffDoesNotWriteFirmwareWithoutAProbe()
        {
            var script = ClawExScript.Text.Replace("\r\n", "\n");
            int handoff = script.IndexOf("SuspendMsi\n", StringComparison.Ordinal);
            int probe = script.IndexOf("$old = GetData 'Get_SlaveBattery' 1", StringComparison.Ordinal);
            int ready = script.IndexOf("$initialised=$true", StringComparison.Ordinal);
            Assert.True(handoff > 0 && probe > handoff && ready > probe);
            Assert.Contains("elseif (-not $initialised)", script);
            Assert.Contains("elseif (Competing)", script);
        }
    }
}
