using Scarlett.Services.Power;
using System;
using System.Diagnostics;
using System.IO;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// The scripts Scarlett runs as administrator on a Legion Go. Nobody can try them on a device here, so at least
    /// Windows PowerShell must accept every one of them, and the helper must refuse anything outside its two jobs.
    /// </summary>
    public sealed class LegionScriptsTests
    {
        private const string Request = @"C:\Users\O'Brien\AppData\Local\Packages\Scarlett_abc\LocalState\legion-power-request.txt";
        private const string HelperPath = @"C:\Program Files\Scarlett\legion-power.ps1";
        private const string Slot = "if ($true) { Set-ItemProperty 'HKLM:\\SOFTWARE\\Example' Name 'value' }";

        private static string Helper => LegionScripts.HelperScript(Request, LegionModel.MinWatts, 30);
        private static string Change(bool enabled) => LegionScripts.ChangeScript(enabled, @"HANDHELD\O'Brien", HelperPath, Helper, Slot);

        [Fact]
        public void HelperKeepsLimitsInsideTheModelsRange()
        {
            Assert.Contains("[Math]::Min(30, [Math]::Max(7, [int]$parts[2]))", Helper);
            Assert.Contains("0x0102FF00,0x0106FF00,0x0101FF00,0x0103FF00", Helper);
            Assert.Contains("SetSmartFanMode([uint32]255)", Helper); // Custom mode first: other modes ignore written limits
        }

        [Fact]
        public void HelperAnswersInTheRegistryNotInAFile()
        {
            Assert.Contains(@"Set-ItemProperty 'HKLM:\SOFTWARE\Scarlett' LegionPowerResult", Helper);
            Assert.DoesNotContain("Set-Content", Helper);
            Assert.DoesNotContain("Out-File", Helper);
        }

        [Fact]
        public void QuotesNamesWithApostrophes()
        {
            Assert.Contains(@"O''Brien\AppData", Helper);
            Assert.Contains(@"-UserId 'HANDHELD\O''Brien'", Change(enabled: false));
        }

        [Fact]
        public void TakingOverInstallsTheHelperAndHandingBackRemovesIt()
        {
            Assert.Contains("Register-ScheduledTask -TaskName 'ScarlettLegionPower'", Change(enabled: false));
            Assert.Contains("-RunLevel Highest", Change(enabled: false));
            Assert.Contains("$enable = $false", Change(enabled: false));
            Assert.Contains("$enable = $true", Change(enabled: true));
            Assert.Contains("Unregister-ScheduledTask -TaskName 'ScarlettLegionPower'", Change(enabled: true));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void NothingWaitsOnLegionSpaceWithoutADeadline(bool enabled)
        {
            string script = Change(enabled);
            // As for Armoury Crate (ServiceScripts): Stop-Service and Start-Service wait on the service itself.
            Assert.DoesNotContain("Stop-Service", script);
            Assert.DoesNotContain("Start-Service", script);
            Assert.DoesNotContain("WaitForStatus", script);
            Assert.DoesNotContain("-Wait", script);
            Assert.Contains("Join-Path $env:SystemRoot 'System32\\sc.exe'", script);
            Assert.Contains("Start-Process -FilePath $sc -ArgumentList $verb, $name -WindowStyle Hidden", script);
            Assert.Contains("[DateTime]::UtcNow -lt $deadline", script);
            Assert.Contains("@('DAService')", script);
            Assert.Contains("'LegionSpace','LSDaemon','LegionGoQuickSettings'", script);
        }

        [Fact]
        public void TakingOverStopsLegionSpaceWithinSecondsThenInstallsTheHelper()
        {
            string off = Change(enabled: false);
            int read = off.IndexOf("Get-CimInstance Win32_Service", StringComparison.Ordinal);
            int disable = off.IndexOf("-StartupType Disabled", StringComparison.Ordinal);
            int stop = off.IndexOf("Send-Control 'stop'", StringComparison.Ordinal);
            int grace = off.IndexOf("$null = Wait-Until { @(Services-Not 'Stopped').Count -eq 0 } 5", StringComparison.Ordinal);
            int end = off.IndexOf("@(Leftovers) | Stop-Process -Force", StringComparison.Ordinal);
            int gone = off.IndexOf("$null = Wait-Until { @(Leftovers).Count -eq 0 } 5", StringComparison.Ordinal);
            int helper = off.IndexOf("Set-Content -LiteralPath $helper", StringComparison.Ordinal);
            int task = off.IndexOf("Register-ScheduledTask -TaskName 'ScarlettLegionPower'", StringComparison.Ordinal);
            int slot = off.IndexOf(Slot, StringComparison.Ordinal);
            Assert.True(read > 0 && read < disable && disable < stop && stop < grace && grace < end && end < gone
                && gone < helper && helper < task && task < slot,
                $"read {read}, disable {disable}, stop {stop}, grace {grace}, end {end}, gone {gone}, helper {helper}, task {task}, slot {slot}");
            Assert.Contains("-ne 'svchost'", off);
            Assert.Contains("$now.ProcessName -eq $recorded.Name", off);
        }

        [Fact]
        public void HandingBackGivesUpAfterADeadlineAndRollsBack()
        {
            string on = Change(enabled: true);
            int start = on.IndexOf("if (-not (Wait-Until { @(Services-Not 'Running').Count -eq 0 } 15)) { throw 'Legion Space did not start' }", StringComparison.Ordinal);
            int unregister = on.IndexOf("Unregister-ScheduledTask -TaskName 'ScarlettLegionPower'", StringComparison.Ordinal);
            // The helper is removed only once Legion Space runs again: otherwise the rollback leaves Scarlett working.
            Assert.True(on.IndexOf("Send-Control 'start' $service.Name", StringComparison.Ordinal) < start && start > 0 && start < unregister);
            int catchAt = on.IndexOf("} catch {", unregister, StringComparison.Ordinal);
            Assert.True(catchAt > 0);
            Assert.Contains("Send-Control $(if ($service.WasRunning) { 'start' } else { 'stop' }) $service.Name", on[catchAt..]);
            Assert.Contains("exit 1", on[catchAt..]);
        }

        [Fact]
        public void PowerShellAcceptsEveryScript()
        {
            if (!OperatingSystem.IsWindows()) return;
            foreach (var script in new[] { Helper, Change(enabled: false), Change(enabled: true) })
                Assert.Equal("", ParseErrors(script));
        }

        [Fact]
        public void TheInstalledHelperIsTheHelperScript()
        {
            if (!OperatingSystem.IsWindows()) return;
            // Run only the part of the handoff that writes the helper file, pointed at a temporary folder.
            string folder = Path.Combine(Path.GetTempPath(), "scarlett-legion-" + Guid.NewGuid().ToString("N"));
            string target = Path.Combine(folder, "legion-power.ps1");
            try
            {
                string script = LegionScripts.ChangeScript(false, "user", target, Helper, Slot);
                int from = script.IndexOf("New-Item -ItemType Directory", StringComparison.Ordinal);
                int to = script.IndexOf("# conhost --headless", StringComparison.Ordinal);
                Assert.True(from > 0 && to > from);
                Run("$helper = '" + target + "'\n" + script[from..to]);
                Assert.Equal(Normalize(Helper), Normalize(File.ReadAllText(target)));
                Assert.Equal("", ParseErrors(File.ReadAllText(target)));
            }
            finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
        }

        private static string Normalize(string text) => text.Replace("\r\n", "\n").Trim('\uFEFF', '\n', ' ');

        internal static string ParseErrors(string script)
        {
            string file = Path.Combine(Path.GetTempPath(), "scarlett-" + Guid.NewGuid().ToString("N") + ".ps1");
            File.WriteAllText(file, script, new System.Text.UTF8Encoding(true));
            try
            {
                return Run("$errors = $null; [void][System.Management.Automation.Language.Parser]::ParseFile('" + file
                    + "', [ref]$null, [ref]$errors); $errors | ForEach-Object { \"$($_.Extent.StartLineNumber): $($_.Message)\" }");
            }
            finally { File.Delete(file); }
        }

        private static string Run(string command)
        {
            string encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(command));
            using var process = Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -EncodedCommand " + encoded)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            })!;
            string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
            process.WaitForExit();
            return output.Trim();
        }
    }
}
