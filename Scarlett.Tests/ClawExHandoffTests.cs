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
