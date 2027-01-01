using Scarlett.Services.Devices;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// What Scarlett's administrator scripts may delete. Run as administrator, one wrong path takes somebody's files, so every
    /// removal in every script is on a reviewed list here with what it takes, and every variable in it holds only the reviewed
    /// values, back to a constant or to Program Files. <see cref="ElevatedScriptRunTests"/> runs the ones that delete folders.
    /// </summary>
    public sealed class ElevatedScriptDeletionTests
    {
        /// <param name="Builder">The source file that builds the script.</param>
        /// <param name="Statement">The removal as the script has it, with the pipeline that feeds it.</param>
        /// <param name="Takes">What goes, and why that is Scarlett's to take.</param>
        /// <param name="Source">For a removal of "$_": the variable whose contents it goes through.</param>
        /// <param name="When">For a removal that is only right on a condition: what must be before it on its line.</param>
        /// <param name="In">For a removal that is only right in one function of the script: its name.</param>
        private sealed record Reviewed(string Builder, string Statement, string Takes, string? Source = null, string? When = null, string? In = null)
        {
            public bool Is((string Statement, string Before, string Line, string? Function) removal) =>
                ElevatedScripts.Normal(Statement) == removal.Statement && (When == null || removal.Before.Contains(When, StringComparison.Ordinal)) && (In == null || In == removal.Function);
        }

        private const string Drivers = "DriverScripts.cs", Repair = "DriverScripts.Repair.cs", WindowsUpdate = "WindowsUpdateScripts.cs", PanelOff = "PanelOffSetupScript.cs", HidHide = "HidHideSetupScript.cs", PowerButton = "PowerButtonAccess.cs", MakerReturn = "MakerReturnScripts.cs";
        private const string GameBarSlot = @"Remove-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\GamingConfiguration' OEMGameBarWidget -ErrorAction SilentlyContinue";

        private const string Empty = "@(Get-ChildItem -LiteralPath $parent -Force).Count -eq 0) {";

        private static readonly Reviewed[] List =
        [
            new("ArmouryCrateScripts.cs", GameBarSlot, "Game Bar's device slot, one value, where the maker has no widget to put back"),
            new("LegionScripts.cs", GameBarSlot, "the same value on a Legion Go"),
            new(MakerReturn, GameBarSlot, "the same value on a Legion Go, while Scarlett's widget is still in it"),
            new(MakerReturn, @"Unregister-ScheduledTask -TaskName 'ScarlettReturnDevice' -TaskPath '\' -Confirm:$false", "the return's own task"),
            new(MakerReturn, "Get-AppxPackage -AllUsers -ErrorAction Stop | Where-Object { $_.PackageFamilyName -eq $widget } | Remove-AppxPackage -AllUsers -ErrorAction Stop",
                "Scarlett's own Game Bar widget, by its whole package family name, once Scarlett is uninstalled for every user"),
            new(MakerReturn, "Remove-Item -LiteralPath $returnFolder -Recurse -Force -ErrorAction SilentlyContinue", "the folder of the return's script, once the device is given back"),
            new(MakerReturn, "Remove-Item -LiteralPath $folder -Recurse -Force -ErrorAction SilentlyContinue", "the folder the return's script itself is in"),
            new(MakerReturn, "Remove-Item -LiteralPath $parent -Force -ErrorAction SilentlyContinue", @"Program Files\Scarlett, only when it is empty", When: Empty),
            new("LegionScripts.cs", "Remove-Item -LiteralPath $helper -Force -ErrorAction SilentlyContinue", "Scarlett's own helper script, one file"),
            new("LegionScripts.cs", "Unregister-ScheduledTask -TaskName 'ScarlettLegionPower' -Confirm:$false", "the helper's own task"),
            new("GamepadRestartScript.cs", "Unregister-ScheduledTask -TaskName $t -Confirm:$false", "the three tasks that switch the gamepad"),
            new("FpsSetup.cs", "Remove-ItemProperty -LiteralPath $ftKey -Name $ftName", "a trace rule this run wrote where there was none"),
            new(PowerButton, "Remove-ItemProperty -LiteralPath $ftKey -Name $ftName", "the same, inside the set-up"),
            new(PowerButton, "$kpSd.DiscretionaryAcl.RemoveAce($kpI)", "Scarlett's own entry (the group, exactly that right) in the power button's rule",
                When: "if (Test-ScarlettPowerAce ($kpSd.DiscretionaryAcl[$kpI]) $true) {"),

            .. DriverCleanUp(Drivers),
            new(Drivers, "Remove-Item -LiteralPath $_.FullName -Recurse -Force", "the same device's earlier kept driver, once the new one is kept", Source: "backups", When: ".instanceId -eq $device) {"),

            // Windows updates delete nothing of their own: they only share the drivers' result files and folders.
            .. DriverCleanUp(WindowsUpdate).Where(r => !r.Statement.Contains("$stage ", StringComparison.Ordinal)),

            .. DriverCleanUp(Repair),
            new(Repair, "Remove-Item -LiteralPath $script:copy.dir -Recurse -Force -ErrorAction SilentlyContinue", "the copy this run made of the driver in use, when nothing was removed", When: "if ($script:copy) {", In: "Stop-Repair"),
            new(Repair, "Remove-Item -LiteralPath $script:copy.dir -Recurse -Force -ErrorAction SilentlyContinue", "the same copy, once the new driver works", When: "if ($code -eq 0) {"),
            new(Repair, "Remove-Item -LiteralPath $d.FullName -Recurse -Force", "an earlier copy of the driver the device has now, once this run has its own",
                When: "if ($m.instanceId -eq $device -and $m.version -eq $present.DriverVersion) {"),
            // Real driver packages. DriverRepairRunTests runs the script against a store with others in it.
            new(Repair, "/delete-driver $o.Driver", "AMD's other display drivers for this device; without /force, so Windows keeps one that is in use"),
            new(Repair, "/delete-driver $present.InfName /uninstall /force", "the device's own graphics driver, which a new one replaces: the only working driver any script takes away"),

            new(PanelOff, "'/delete-driver', $package, '/uninstall'", "the virtual display's own driver package"),
            new(PanelOff, "Retire $did.Device", "the virtual display this run made"),
            new(PanelOff, "Retire $d.InstanceId", "the virtual display, once the record or the tasks say it is Scarlett's"),
            new(PanelOff, "'/remove-device', $id", "the device Retire is given"),
            new(PanelOff, @"Unregister-ScheduledTask -TaskName $name -TaskPath '\' -Confirm:$false", "the two tasks this run made"),
            new(PanelOff, "Unregister-ScheduledTask -TaskName $task.TaskName -TaskPath $task.TaskPath -Confirm:$false", "tasks of the same two names"),
            new(PanelOff, @"Remove-Item -LiteralPath ""Cert:\LocalMachine\TrustedPublisher\$thumbprint"" -ErrorAction SilentlyContinue", "the pinned signer, when this run added it"),
            new(PanelOff, "Remove-Item -LiteralPath $certPath", "the pinned signer, when the set-up recorded adding it"),
            new(PanelOff, "Remove-ItemProperty -LiteralPath $markerKey -Name 'CertificateAdded' -ErrorAction SilentlyContinue", "a value of Scarlett's record"),
            new(PanelOff, "Remove-ItemProperty -LiteralPath $markerKey -Name 'DriverVersion', 'Layout' -ErrorAction SilentlyContinue", "values of Scarlett's record"),
            new(PanelOff, "Remove-ItemProperty -LiteralPath $vendorKey -Name 'VDDPATH' -ErrorAction SilentlyContinue", "the driver's settings path this run wrote"),
            new(PanelOff, "Remove-ItemProperty -LiteralPath $vendorKey -Name 'VDDPATH'", "the driver's settings path, when it is Scarlett's folder"),
            new(PanelOff, "RemoveEmptyKey $vendorKey", "the driver's key, only when nothing is in it"),
            new(PanelOff, "RemoveEmptyKey (Split-Path $vendorKey)", "the key above it, only when nothing is in it"),
            new(PanelOff, "Remove-Item -LiteralPath $path", "an empty registry key, without -Recurse (RemoveEmptyKey)", When: "if ($key.ValueCount -eq 0 -and $key.SubKeyCount -eq 0) {"),
            new(PanelOff, "Get-ChildItem -LiteralPath $folder -Force | Where-Object { $_.Name -notlike 'setup*.log' } | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue",
                "what a failed set-up put in its own folder, but not its log"),
            new(PanelOff, "Remove-Item -LiteralPath $folder -Recurse -Force", "the set-up's own folder"),
            new(PanelOff, "Remove-Item -LiteralPath $parent -Force", @"Program Files\Scarlett, only when it is empty", When: Empty),
            new(PanelOff, "Remove-Item -LiteralPath $markerKey -Recurse -Force", "Scarlett's record of the set-up"),

            new(HidHide, "Remove-Item -LiteralPath $copy -Force -ErrorAction SilentlyContinue", "the checked copy of HidHide's installer, one file"),
            new(HidHide, $"Remove-Item -LiteralPath (Join-Path $folder '{HidHideSetupScript.InstallerName}') -Force -ErrorAction SilentlyContinue", "the same copy, left by an earlier run"),
            new(HidHide, @"Remove-Item -LiteralPath 'HKLM:\SOFTWARE\Scarlett\HidHide' -Recurse -Force -ErrorAction SilentlyContinue", "Scarlett's record of the set-up"),
            new(HidHide, @"Unregister-ScheduledTask -TaskName 'ScarlettHidHideCleanup' -TaskPath '\' -Confirm:$false", "the clean-up's own task"),
            new(HidHide, "Remove-Item -LiteralPath $logFile -Force", "the clean-up's own log, once it is long"),
            new(HidHide, "Remove-Item -LiteralPath $folder -Recurse -Force -ErrorAction SilentlyContinue", "the folder the clean-up script itself is in"),
            new(HidHide, "Remove-Item -LiteralPath $parent -Force -ErrorAction SilentlyContinue", @"Program Files\Scarlett, only when it is empty", When: Empty),
            new(HidHide, "$key.DeleteValue('InstalledAt', $false)", "a value of Scarlett's record"),
            new(HidHide, "$key.DeleteValue('InstalledVersion', $false)", "a value of Scarlett's record"),
            new(HidHide, "$key.DeleteValue('WasInEffect', $false)", "a value of Scarlett's record"),
        ];

        /// <summary>What every driver script clears away of Scarlett's own.</summary>
        private static Reviewed[] DriverCleanUp(string builder) => new Reviewed[]
        {
            new(builder, "Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue", "the checked copy of one driver's installer, in a folder named after this run"),
            new(builder, "Get-ChildItem -LiteralPath $staging -Directory -ErrorAction SilentlyContinue | Where-Object { $_.LastWriteTime -lt (Get-Date).AddDays(-1) } | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue",
                "such folders left by scripts that were ended, over a day old"),
            new(builder, "Get-ChildItem -LiteralPath $results -Filter *.txt -File -ErrorAction SilentlyContinue | Where-Object { $_.LastWriteTime -lt (Get-Date).AddDays(-14) } | Remove-Item -Force -ErrorAction SilentlyContinue",
                "result files of runs over two weeks old"),
            new(builder, "Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue", "the backup folder this run just made, when Windows couldn't fill it", When: "if ($LASTEXITCODE -ne 0) {", In: "KeepCopy"),
        };

        /// <summary>Every value a variable in a removal may have, by builder. "parameter": the function's callers are reviewed above.</summary>
        private static readonly Dictionary<string, Dictionary<string, string[]>> Values = new()
        {
            ["LegionScripts.cs"] = new() { ["helper"] = new[] { @"'C:\Program Files\Scarlett\legion-power.ps1'" } },
            [MakerReturn] = new()
            {
                ["widget"] = new[] { "'ScarlettWidget_33vtajdqryaqa'" },
                ["returnFolder"] = new[] { @"Join-Path $env:ProgramFiles 'Scarlett\ReturnDevice'" },
                ["folder"] = new[] { "$PSScriptRoot" },
                ["parent"] = new[] { "Split-Path $folder" },
            },
            ["GamepadRestartScript.cs"] = new() { ["t"] = new[] { "in 'ScarlettRestartController', 'ScarlettControllerOff', 'ScarlettControllerOn'" } },
            ["FpsSetup.cs"] = TraceRule,
            [PowerButton] = new(TraceRule)
            {
                ["kpKey"] = new[] { @"'HKLM:\SYSTEM\CurrentControlSet\Control\WMI\Security'" },
                ["kpName"] = new[] { "'331c3b3a-2005-44c2-ac5e-77220c37d6b4'" },
                ["kpItem"] = new[] { "Get-Item -LiteralPath $kpKey" },
                ["kpOld"] = new[] { "$kpItem.GetValue($kpName)", "[byte[]]$kpOld" },
                ["kpSd"] = new[] { "[System.Security.AccessControl.RawSecurityDescriptor]::new($kpOld, 0)" },
                ["kpI"] = new[] { "$kpSd.DiscretionaryAcl.Count - 1" },
            },
            [Drivers] = new(DriverFolders)
            {
                ["item"] = new[] { "0", "$n" },
                ["n"] = new[] { "parameter" },
                // Putting one back reads its folder as $dir; the removal is of the $dir KeepCopy sets, which hides it.
                ["dir"] = new[] { NewBackup, "Join-Path $backups '20260101-000000-ffffffff'" },
            },
            [WindowsUpdate] = new(DriverFolders) { ["dir"] = new[] { NewBackup } },
            [Repair] = new(DriverFolders)
            {
                ["item"] = new[] { "'repair'" },
                ["dir"] = new[] { NewBackup },
                ["stage"] = new[] { "$null", "Join-Path $staging \"$run-$item\"" },
                ["copy"] = new[] { "$null", "KeepCopy $device $present @($entity.HardwareID) $title $version" },
                ["title"] = new[] { "'AMD Graphics Driver'" },
                ["version"] = new[] { "'32.0.1.2'" },
                // The same letter goes through the four folders at the start, which are texts without a FullName.
                ["d"] = new[] { "in @($root, $staging, $backups, $results)", "in @(Get-ChildItem -LiteralPath $backups -Directory | Where-Object { $_.FullName -ne $script:copy.dir })" },
                // The device, and the drivers taken off it.
                ["device"] = new[] { @"'PCI\VEN_1002&DEV_150E\4&1'", "parameter" },
                ["filter"] = new[] { @"""DeviceID='"" + $device.Replace('\', '\\') + ""'""", @"""DeviceID='"" + $id.Replace('\', '\\') + ""'""" },
                ["entity"] = new[] { "Get-CimInstance Win32_PnPEntity -Filter $filter | Select-Object -First 1" },
                ["present"] = new[] { "Get-CimInstance Win32_PnPSignedDriver -Filter $filter | Select-Object -First 1", "parameter" },
                ["ids"] = new[] { "@(@($entity.HardwareID) + @($entity.CompatibleID) | Where-Object { $_ -match '&DEV_' })" },
                ["id"] = new[] { "in $ids", "parameter" },
                ["o"] = new[] { "in $old" },
                ["old"] = new[] { "@($stored | Where-Object { $_.Driver -ne $present.InfName -and $others -notcontains $_.Driver })" },
                ["stored"] = new[] { "@(Get-WindowsDriver -Online | Where-Object { $_.ProviderName -like 'Advanced Micro Devices*' -and (Shows $_.OriginalFileName) -and (Names $_.OriginalFileName) })" },
                ["display"] = new[] { "'4d36e968-e325-11ce-bfc1-08002be10318'" },
                ["shown"] = new[] { "@(Get-PnpDevice -Class Display)" },
                ["chip"] = new[] { "($device.Split('&') | Select-Object -First 2) -join '&'" },
                ["others"] = new[] { "@($shown | Where-Object { -not $_.InstanceId.StartsWith($chip, [StringComparison]::OrdinalIgnoreCase) } | ForEach-Object { (Get-PnpDeviceProperty -InstanceId $_.InstanceId -KeyName DEVPKEY_Device_DriverInfPath).Data } | Where-Object { $_ })" },
                // What Shows and Names read: the INF they are given. KeepCopy and the unpacked package use the same names.
                ["inf"] = new[]
                {
                    "parameter", "$infs[0]",
                    "$infs | Where-Object { $f = $_.FullName; @($hardware | Where-Object { $_ -and (Select-String -LiteralPath $f -SimpleMatch $_ -Quiet) }).Count -gt 0 } | Select-Object -First 1",
                },
                ["f"] = new[] { "$_.FullName" },
                ["hardware"] = new[] { "parameter" },
                ["infs"] = new[] { "@(Get-ChildItem -LiteralPath $dir -Filter *.inf -File)" },
                ["text"] = new[] { "[IO.File]::ReadAllText($inf)", "[IO.File]::ReadAllText($new.FullName)" },
                ["new"] = new[] { "$found[0]" },
                ["found"] = new[] { "@(Get-ChildItem -LiteralPath $open -Recurse -Filter *.inf -File | Where-Object { (Shows $_.FullName) -and (Names $_.FullName) })" },
                ["open"] = new[] { "Join-Path $stage 'open'" },
            },
            [PanelOff] = new()
            {
                ["folder"] = new[] { @"Join-Path $env:ProgramFiles 'Scarlett\VirtualDisplay'" },
                ["parent"] = new[] { "Split-Path $folder" },
                ["markerKey"] = new[] { @"'HKLM:\SOFTWARE\Scarlett\VirtualDisplay'" },
                ["vendorKey"] = new[] { @"'HKLM:\SOFTWARE\MikeTheTech\VirtualDisplayDriver'" },
                ["thumbprint"] = new[] { "'3CF8CF26D8BA266C3A483AB7D26D4A818E317D76'" },
                ["certPath"] = new[] { @"""Cert:\LocalMachine\TrustedPublisher\$thumbprint""" },
                ["package"] = new[] { "in $did.Packages", "in @(MttPackages)" },
                ["taskNames"] = new[] { "@('ScarlettVirtualDisplayOn', 'ScarlettVirtualDisplayOff')" },
                // The set-up also goes through the earlier tasks it puts back and the files it copies as $name.
                ["name"] = new[] { "in $taskNames", "in @($did.Tasks.Keys)", "in @($pinned.Keys)" },
                ["task"] = new[] { "in @(TasksThere)", "in $tasks" },
                ["tasks"] = new[] { "@(TasksThere)" },
                ["vddId"] = new[] { @"'Root\MttVDD'" },
                ["devices"] = new[] { "@(Vdd)" },
                ["d"] = new[] { "in $devices", "VddById $id", "parameter" },
                ["id"] = new[] { "parameter", "$device.InstanceId" },
                ["device"] = new[] { "@(Vdd) | Select-Object -First 1", "@(Get-PnpDevice | Where-Object { $_.HardwareID -contains $vddId }) | Select-Object -First 1" },
                // The removal also reads VDDPATH into a $path of its own, which RemoveEmptyKey's parameter hides.
                ["path"] = new[] { "parameter", "(Get-Item -LiteralPath $vendorKey).GetValue('VDDPATH')" },
            },
            [HidHide] = new()
            {
                ["folder"] = new[] { @"Join-Path $env:ProgramFiles 'Scarlett\HidHide'", "$PSScriptRoot" },
                ["parent"] = new[] { "Split-Path $folder" },
                ["copy"] = new[] { "$null", $"Join-Path $folder '{HidHideSetupScript.InstallerName}'" },
                ["logFile"] = new[] { "Join-Path $folder 'cleanup.log'" },
                ["key"] = new[] { @"[Microsoft.Win32.Registry]::LocalMachine.CreateSubKey('SOFTWARE\Scarlett\HidHide')" },
            },
        };

        private const string NewBackup = "Join-Path $backups ((Get-Date).ToString('yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N').Substring(0, 8))";

        private static Dictionary<string, string[]> DriverFolders => new()
        {
            ["root"] = new[] { "Join-Path $env:ProgramFiles 'Scarlett'" },
            ["staging"] = new[] { "Join-Path $root 'Drivers'" },
            ["backups"] = new[] { "Join-Path $root 'DriverBackups'" },
            ["results"] = new[] { "Join-Path $root 'DriverResults'" },
            ["stage"] = new[] { "Join-Path $staging \"$run-$item\"" },
            ["run"] = new[] { "'11111111-2222-3333-4444-555555555555'" },
        };

        /// <summary>
        /// The scripts' functions that find what is removed, which the values above call, whole: another line in one could
        /// give back something else. Of what KeepCopy gives back only the folder is ever removed.
        /// </summary>
        private static readonly Dictionary<string, string> Finders = new()
        {
            ["Shows"] = @"function Shows([string]$inf) { [IO.File]::ReadAllText($inf) -match ""(?im)^[ \t]*ClassGUID[ \t]*=[ \t]*\{$display\}"" }",
            ["Names"] = """
                function Names([string]$inf) {
                $text = [IO.File]::ReadAllText($inf)
                foreach ($id in $ids) { if ($text -match ('(?im),[ \t]*' + [regex]::Escape($id) + '[ \t]*(;.*)?\r?$')) { return $true } }
                return $false
                }
                """,
            ["KeepCopy"] = """
                function KeepCopy([string]$device, $present, $hardware, [string]$name, [string]$by) {
                $dir = Join-Path $backups ((Get-Date).ToString('yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
                New-Item -ItemType Directory -Path $dir -Force | Out-Null
                & pnputil.exe /export-driver $present.InfName $dir | Out-Null
                if ($LASTEXITCODE -ne 0) { Remove-Item -LiteralPath $dir -Recurse -Force; Result "backup=failed $LASTEXITCODE"; return $null }
                $infs = @(Get-ChildItem -LiteralPath $dir -Filter *.inf -File)
                $inf = $infs | Where-Object { $f = $_.FullName; @($hardware | Where-Object { $_ -and (Select-String -LiteralPath $f -SimpleMatch $_ -Quiet) }).Count -gt 0 } | Select-Object -First 1
                if (-not $inf -and $infs.Count -eq 1) { $inf = $infs[0] }
                $exact = $null
                if ($inf) { $exact = $hardware | Where-Object { $_ -and (Select-String -LiteralPath $inf.FullName -SimpleMatch $_ -Quiet) } | Select-Object -First 1 }
                if (-not $exact) { $exact = $hardware | Select-Object -First 1 }
                [ordered]@{
                title = $name; replacedBy = $by; device = $present.DeviceName; version = $present.DriverVersion
                instanceId = $device; hardwareId = $exact; infFile = $(if ($inf) { $inf.Name } else { '' })
                made = (Get-Date).ToString('o')
                } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $dir 'backup.json') -Encoding UTF8
                Result "backup=$dir"
                if ($inf) { return [pscustomobject]@{ hardwareId = [string]$exact; inf = $inf.FullName; dir = $dir } }
                return $null
                }
                """,
            ["TasksThere"] = "function TasksThere { @(foreach ($name in $taskNames) { Get-ScheduledTask -TaskName $name }) }",
            ["Vdd"] = "function Vdd { @(Get-PnpDevice -Class Display | Where-Object { $_.HardwareID -contains $vddId }) }",
            ["MttPackages"] = "function MttPackages { @(Get-WindowsDriver -Online | Where-Object { (Split-Path $_.OriginalFileName -Leaf) -ieq 'MttVDD.inf' } | ForEach-Object { $_.Driver }) }",
        };

        private static Dictionary<string, string[]> TraceRule => new()
        {
            ["ftKey"] = new[] { @"'HKLM:\SYSTEM\CurrentControlSet\Control\WMI\Security'" },
            ["ftName"] = new[] { "in @($ftRules.Keys)" },
            // The frame counter's own session and the three graphics providers, each with the right the player gets.
            ["ftRules"] = new[] { "[ordered]@{ '5c2f6d0e-8a41-4f7b-b9d3-6e1a27c4f0a9' = 1185 'ca11c036-0102-4a2d-a6ad-f03cfed5d3c9' = 128"
                + " '783aca0a-790e-4d7f-8451-aa850511c6b9' = 128 '802ec45a-1e99-4b83-9920-87c98277ba9d' = 128 }" },
        };

        // PowerShell's own, the record of what a run added (which is what its undo takes back), and the files the set-up copies.
        private static readonly string[] Given = { "_", "null", "false", "true", "PSScriptRoot", "did", "pinned" };

        private const string WhatToDo = "\nIf it is meant, check that it can only take what Scarlett put there, then add it to the list in ElevatedScriptDeletionTests"
            + " with what it takes, and run it beside other files in ElevatedScriptRunTests when it deletes a folder.";

        [Fact]
        public void EveryRemovalInAnAdministratorScriptIsReviewed()
        {
            var problems = new List<string>();
            foreach (var script in ElevatedScripts.All)
                foreach (var removal in ElevatedScripts.Removals(script.Text))
                {
                    if (List.Any(r => r.Builder == script.Builder && r.Is(removal))) continue;
                    problems.Add($"{script.Builder}, {script.Name}: a removal nobody reviewed{(List.Any(r => r.Builder == script.Builder && ElevatedScripts.Normal(r.Statement) == removal.Statement) ? " without its condition, or somewhere else in the script" : "")}: "
                        + $"{removal.Statement}\n    in: {removal.Line}");
                }
            Assert.True(problems.Count == 0, string.Join("\n", problems.Distinct()) + WhatToDo);

            var gone = List.Where(r => !ElevatedScripts.All.Any(s => r.Builder == s.Builder && ElevatedScripts.Removals(s.Text).Any(r.Is))).ToList();
            Assert.True(gone.Count == 0, "No script has these removals any more; take them off the list in ElevatedScriptDeletionTests:\n"
                + string.Join("\n", gone.Select(r => $"{r.Builder}: {r.Statement}")));
        }

        [Fact]
        public void EveryRemovalNamesALiteralPathThatHoldsOnlyReviewedValues()
        {
            var problems = new List<string>();
            foreach (var script in ElevatedScripts.All)
                foreach (var removal in ElevatedScripts.Removals(script.Text))
                {
                    string statement = removal.Statement;
                    string at = $"{script.Builder}, {script.Name}: \"{statement}\"";
                    // Without -LiteralPath a [ or * in a path is a pattern. A registry value's constant key has neither.
                    if (Regex.IsMatch(statement, @"^(Remove-Item|Get-ChildItem)\b") && !statement.Contains(" -LiteralPath ", StringComparison.Ordinal))
                        problems.Add($"{at} doesn't use -LiteralPath, so a path with [ ] or * in it takes other files too");
                    var reviewed = List.FirstOrDefault(r => r.Builder == script.Builder && r.Is(removal));
                    var next = new Queue<string>(VariablesIn(statement));
                    if (reviewed?.Source is { } source) next.Enqueue(source);
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    while (next.TryDequeue(out var variable))
                    {
                        if (Given.Contains(variable, StringComparer.OrdinalIgnoreCase) || !seen.Add(variable)) continue;
                        var allowed = Values.GetValueOrDefault(script.Builder)?.GetValueOrDefault(variable) ?? Array.Empty<string>();
                        var values = ElevatedScripts.ValuesOf(script.Text, variable).ToList();
                        if (values.Count == 0) problems.Add($"{at}: ${variable} is never set in the script, so what goes is unknown");
                        foreach (var value in values)
                        {
                            if (!allowed.Contains(value)) problems.Add($"{at}: ${variable} can be {value}, which nobody reviewed");
                            foreach (var inside in VariablesIn(value)) next.Enqueue(inside);
                            foreach (var (finder, reviewedText) in Finders.Where(f => Regex.IsMatch(value, $@"(?<![$\w.]){f.Key}\b")))
                            {
                                string written = WholeFunction(script.Text, finder);
                                if (written != reviewedText.ReplaceLineEndings("\n")) problems.Add($"{at}: {finder} isn't as it was reviewed, so it may find something else:\n{written}");
                                foreach (var inside in finder == "KeepCopy" ? new[] { "dir" } : VariablesIn(reviewedText)) next.Enqueue(inside);
                            }
                        }
                    }
                }
            Assert.True(problems.Count == 0, string.Join("\n", problems.Distinct()) + WhatToDo);
            // The two lists take HidHide's version from the code, so they hold for the next one; the name stays one file's.
            Assert.Matches(@"^HidHide_[0-9.]+_x64\.exe$", HidHideSetupScript.InstallerName);
        }

        /// <summary>A function without its comments, up to the bracket that closes it at the margin it started at. Nothing for one the script has twice: PowerShell uses the last.</summary>
        private static string WholeFunction(string script, string function)
        {
            var lines = script.Replace("\r", "").Split('\n').ToList();
            var starts = Enumerable.Range(0, lines.Count).Where(i => Regex.IsMatch(lines[i], $@"\bfunction {function}\b", RegexOptions.IgnoreCase)).ToList();
            if (starts.Count != 1) return $"(the script has it {starts.Count} times)";
            string margin = Regex.Match(lines[starts[0]], @"^\s*").Value;
            int end = lines[starts[0]].TrimEnd().EndsWith('}') ? starts[0] : lines.FindIndex(starts[0], l => l == margin + "}");
            return string.Join("\n", lines.Skip(starts[0]).Take(end - starts[0] + 1).Select(l => ElevatedScripts.Normal(ElevatedScripts.Uncommented(l))).Where(l => l.Length > 0));
        }

        private static IEnumerable<string> VariablesIn(string text) =>
            Regex.Matches(text, @"\$(?:script:|global:)?([A-Za-z_]\w*)\b(?!:)").Select(m => m.Groups[1].Value);

        // ── Nothing builds a script unseen ───────────────────────────────

        /// <summary>The files with PowerShell in them. True: builds scripts that <see cref="ElevatedScripts"/> has. False: only starts one, or has a line or two of its own that remove nothing.</summary>
        private static readonly Dictionary<string, bool> PowerShellFiles = new(StringComparer.Ordinal)
        {
            ["Scarlett/Services/Devices/Claw/ClawExBridge.cs"] = false,
            ["Scarlett/Services/Devices/Claw/ClawExScript.cs"] = true,
            ["Scarlett/Services/Devices/HidHide/HidHideSetup.cs"] = false,
            ["Scarlett/Services/Devices/HidHide/HidHideSetupScript.cs"] = true,
            ["Scarlett/Services/Drivers/DriverScripts.cs"] = true,
            ["Scarlett/Services/Drivers/DriverScripts.Repair.cs"] = true,
            ["Scarlett/Services/Drivers/DriverUpdates.cs"] = false,
            ["Scarlett/Services/ElevatedCommand.cs"] = true,
            ["Scarlett/Services/ElevatedScripts.cs"] = false,
            ["Scarlett/Services/FpsService.cs"] = false,
            ["Scarlett/Services/FpsSetup.cs"] = true,
            ["Scarlett/Services/GamepadRestartScript.cs"] = true,
            ["Scarlett/Services/Power/ArmouryCrateScripts.cs"] = true,
            ["Scarlett/Services/Power/ArmouryCrateServices.cs"] = false,
            ["Scarlett/Services/Power/ControlSoftware.cs"] = true,
            ["Scarlett/Services/Power/LegionScripts.cs"] = true,
            ["Scarlett/Services/Power/MakerReturnScripts.cs"] = true,
            ["Scarlett/Services/Power/ServiceScripts.cs"] = true,
            ["Scarlett/Services/Sleep/PanelOffSetup.cs"] = false,
            ["Scarlett/Services/Sleep/PanelOffSetupScript.cs"] = true,
            ["Scarlett/Services/Sleep/PowerButtonAccess.cs"] = true,
            ["Scarlett/Services/WindowsUpdates/WindowsUpdateScripts.cs"] = true,
            ["Installer/Setup.cs"] = false,
        };

        private static readonly Regex PowerShell = new(
            @"\$ErrorActionPreference|-LiteralPath|Out-Null|New-Object |ElevatedCommand\.|(powershell|pwsh|cmd)\.exe""|Verb\s*=\s*""runas"""
            + @"|\b(Get|Set|New|Remove|Start|Stop|Copy|Move|Clear|Register|Unregister|Enable|Disable)-(Item|ItemProperty|ChildItem|Content|Process|Service|ScheduledTask|CimInstance|WmiObject|AppxPackage|PnpDevice)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        [Fact]
        public void EveryFileWithPowerShellInItIsKnown()
        {
            var found = ElevatedScripts.Sources().Where(f => f.Lines.Any(PowerShell.IsMatch)).Select(f => f.Path).ToList();
            var unknown = found.Where(f => !PowerShellFiles.ContainsKey(f)).ToList();
            Assert.True(unknown.Count == 0, "These files build or start a PowerShell script that no test looks at:\n" + string.Join("\n", unknown)
                + "\nAdd each to PowerShellFiles in ElevatedScriptDeletionTests, and every script it builds to ElevatedScripts.");
            foreach (var (file, builds) in PowerShellFiles)
            {
                Assert.True(found.Contains(file), $"{file} has no PowerShell in it any more; take it off the list in ElevatedScriptDeletionTests.");
                Assert.True(!builds || ElevatedScripts.All.Any(s => file.EndsWith("/" + s.Builder, StringComparison.Ordinal)), $"{file} builds scripts, but ElevatedScripts has none of them.");
            }
        }

        private const string Filled = "a value only known when it runs";

        /// <summary>
        /// A removal written in a builder that none of the listed scripts has (a variant nobody added to ElevatedScripts)
        /// would pass the tests above unseen, and so would one in a file that isn't a builder.
        /// </summary>
        [Fact]
        public void EveryRemovalInTheSourceIsInAScriptTheTestsRead()
        {
            var sources = ElevatedScripts.Sources().ToList();
            var problems = sources.Where(f => PowerShellFiles.ContainsKey(f.Path)).SelectMany(f => Unread(f.Path, f.Lines, sources)).ToList();
            Assert.True(problems.Count == 0, "No script in ElevatedScripts has these removals, so nothing checks what they take:\n" + string.Join("\n", problems)
                + "\nAdd the script (or the variant) that has them to ElevatedScripts. A path the C# puts into the removal itself can't be checked: give it to a variable of the script, and review its values.");
        }

        /// <summary>The same path in a listed script and one the code fills in look alike up to the value, and only one of them was reviewed.</summary>
        [Fact]
        public void ARemovalOfWhatTheCodeFillsInIsNotTakenForAReviewedOne()
        {
            const string path = "Scarlett/Services/Sleep/PanelOffSetupScript.cs";
            var sources = ElevatedScripts.Sources().ToList();
            foreach (string line in new[]
            {
                "Remove-Item -LiteralPath {{path}}", "Remove-Item -LiteralPath '{{path}}' -Recurse -Force", "Remove-Item -LiteralPath {{Quoted(path)}} -Recurse -Force", "Remove-Item {{path}}",
                @"script += $""Remove-Item -LiteralPath {path} -Recurse -Force"";", @"script += $""if ($gone) {{ Remove-Item -LiteralPath '{path}' }}"";",
                "Get-ChildItem -LiteralPath '{{path}}' | Remove-Item -Recurse -Force", "Unregister-ScheduledTask -TaskName '{{name}}' -Confirm:$false", "Native 'pnputil.exe' @('/delete-driver', '{{package}}', '/uninstall')",
            })
                Assert.Contains(Filled, Assert.Single(Unread(path, new[] { line }, sources)));
            Assert.Single(Unread(path, new[] { "Remove-Item -LiteralPath $elsewhere -Recurse -Force" }, sources));
            // The builder's own constants are filled in, so these are the reviewed ones.
            Assert.Empty(Unread(path, new[] { "Remove-ItemProperty -LiteralPath $markerKey -Name '{{CertificateAddedValue}}' -ErrorAction SilentlyContinue" }, sources));
        }

        /// <summary>The removals in a file's lines that no listed script of that file has, word for word with the constants filled in.</summary>
        private static IEnumerable<string> Unread(string path, IEnumerable<string> lines, IReadOnlyList<(string Path, string[] Lines)> sources)
        {
            var read = ElevatedScripts.All.Where(s => path.EndsWith("/" + s.Builder, StringComparison.Ordinal)).SelectMany(s => ElevatedScripts.Removals(s.Text)).Select(r => r.Statement).ToHashSet(StringComparer.Ordinal);
            foreach (string line in lines)
                foreach (var (statement, _, _, _) in ElevatedScripts.Removals(WithConstants(line, path, sources)))
                {
                    // The C#'s own File.Delete and the like, where the file builds no script.
                    if (statement.StartsWith('[') && !PowerShellFiles[path]) continue;
                    if (!read.Contains(statement)) yield return $"{path}: {statement}\n    in: {line}";
                }
        }

        /// <summary>A line of the C# with the constants it fills in as the script has them; anything else it fills in as <see cref="Filled"/>.</summary>
        private static string WithConstants(string line, string path, IReadOnlyList<(string Path, string[] Lines)> sources)
        {
            // In $"…" a value is {value} and a bracket {{; in the $$ raw strings a value is {{value}} and a bracket {.
            if (!Regex.IsMatch(line, @"\$@?""(?!"")")) return Regex.Replace(line, @"\{\{([^{}]+)\}\}", m => Constant(m.Groups[1].Value));
            line = line.Replace("{{", "\u0001").Replace("}}", "\u0002");
            return Regex.Replace(line, @"\{([^{}]+)\}", m => Constant(m.Groups[1].Value)).Replace('\u0001', '{').Replace('\u0002', '}');

            string Constant(string name)
            {
                if (!Regex.IsMatch(name, @"^(\w+\.)?\w+$")) return $"«{name}: {Filled}»";
                string own = name.Split('.')[^1];
                var files = name.Contains('.', StringComparison.Ordinal)
                    ? sources.Where(f => f.Lines.Any(l => Regex.IsMatch(l, $@"\b(class|record|struct) {name.Split('.')[0]}\b")))
                    : sources.Where(f => f.Path == path);
                var values = files.SelectMany(f => f.Lines).Where(l => l.Contains("const string ", StringComparison.Ordinal))
                    .SelectMany(l => Regex.Matches(l, $@"\b{own} = (@""[^""]*""|""[^""\\]*"")")).Select(m => m.Groups[1].Value.TrimStart('@').Trim('"')).Distinct().ToList();
                return values.Count == 1 ? values[0] : $"«{name}: {Filled}»";
            }
        }
    }
}
