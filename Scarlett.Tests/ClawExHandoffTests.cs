using Scarlett.Services.Devices;
using System;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class ClawExHandoffTests
    {
        [Fact]
        public void HandoffOnlyStopsAndRestartsTheKnownSupervisor()
        {
            var script = ClawExScript.Text;
            Assert.Contains("Get-ScheduledTask -TaskName 'MSI_Center_M_Server'", script);
            Assert.Contains("Stop-ScheduledTask -InputObject $task", script);
            Assert.Contains("Start-ScheduledTask -InputObject $current", script);
            Assert.DoesNotContain("Disable-ScheduledTask", script);
            Assert.DoesNotContain("Unregister-ScheduledTask", script);
            Assert.DoesNotContain("Stop-Service", script);
            Assert.Contains("finally { RestoreMsi }", script);
        }

        [Fact]
        public void ObservedZeroPl1HasRecoveryWithoutWritingZero()
        {
            var script = ClawExScript.Text;
            Assert.Contains("if ($pl1 -ne 0 -or $pl2 -ne 12 -or $mode -ne 6)", script);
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
