namespace Scarlett.Services.Devices
{
    // Hardware command facts: ClawConfigurator docs/hardware-notes.md, gates G1, G2, G3.
    // The script is deliberately a closed command interpreter (not remote PowerShell).
    internal static class ClawExScript
    {
        internal const string Text = """
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Management
$parentId = __PARENT__
$bios = Get-ItemProperty 'HKLM:\HARDWARE\DESCRIPTION\System\BIOS'
if (($bios.SystemManufacturer -notmatch '(^MSI$|Micro-Star)') -or
    (($bios.BaseBoardProduct -ne 'MS-1T91') -and ($bios.SystemProductName -notmatch 'Claw' -or $bios.SystemProductName -notmatch 'CG3EM'))) { exit 2 }
# Stop only known MSI Center M components on this model. Never alter startup types,
# unregister a Store package, disable a driver or change task registration.
$msiTaskNames=@('MSI_Center_M_Server','MSI_Center_M_Updater')
$msiServiceName='MSI Foundation Service'
$restartTasks=@()
$restartService=$false
$serviceVerified=$false
$nextMsiCheck=[DateTime]::MinValue
$msiStopped=0
$msiRestopped=0
function IsMsiProcess([string]$name,[string]$path) {
    if (-not $path) { return $false }
    $knownName=$name -match '^(MSI_Center_M_Server(?:_.*)?|MSI\.CentralServer|MSI_Center_M_Launcher|MSI_Center_M_Updater|MSI Center M|MSI Center OSD Info|MCMOSDInfo|Gamebar_Widget|mongMode|MSIAPService)$'
    if (-not $knownName) { return $false }
    foreach ($root in @($env:ProgramFiles,[Environment]::GetEnvironmentVariable('ProgramFiles(x86)'),$env:ProgramW6432)) {
        if (-not $root) { continue }
        $desk=$root.TrimEnd('\')+'\MSI\MSI Center M\'
        if ($path.StartsWith($desk,[StringComparison]::OrdinalIgnoreCase)) { return $true }
        $apps=$root.TrimEnd('\')+'\WindowsApps\'
        if ($path.StartsWith($apps,[StringComparison]::OrdinalIgnoreCase)) {
            $relative=$path.Substring($apps.Length)
            # MAIN app: exact process name and MSI Store publisher. Quick Settings: exact package family.
            if ($name -eq 'MSI Center M' -and $relative -match '^9426MICRO-STARINTERNATION\.[^\\]+_kzh8wxbdkxb8p\\') { return $true }
            if ($name -in @('Gamebar_Widget','MSI Center OSD Info','MCMOSDInfo') -and
                $relative -match '^9426MICRO-STARINTERNATION\.MSIQuickSettings_[^\\]+_kzh8wxbdkxb8p\\') { return $true }
        }
    }
    return $false
}
function ProcessPath($process) {
    try { if ($process.Path) { return $process.Path } } catch {}
    try { return (Get-CimInstance Win32_Process -Filter ('ProcessId='+[int]$process.Id) -ErrorAction Stop).ExecutablePath } catch { return $null }
}
function OemProcesses {
    Get-Process -Name 'MSI_Center_M_Server','MSI_Center_M_Server_*','MSI.CentralServer','MSI_Center_M_Launcher','MSI_Center_M_Updater','MSI Center M','MSI Center OSD Info','MCMOSDInfo','Gamebar_Widget','mongMode' -ErrorAction SilentlyContinue |
        Where-Object { try { IsMsiProcess $_.ProcessName (ProcessPath $_) } catch { $false } }
}
function ServerRunning {
    return [bool](Get-Process -Name 'MSI_Center_M_Server','MSI_Center_M_Server_*','MSI.CentralServer' -ErrorAction SilentlyContinue | Select-Object -First 1)
}
function MsiLauncherRunning {
    return [bool](Get-Process -Name 'MSI_Center_M_Launcher','MSI Center M','MSI_Center_M_Updater' -ErrorAction SilentlyContinue | Select-Object -First 1)
}
function FoundationRunning {
    $service=Get-Service -Name $script:msiServiceName -ErrorAction SilentlyContinue
    return ($null -ne $service -and $service.Status -ne 'Stopped')
}
function ThirdParty {
    return [bool](Get-Process | Where-Object {
        $_.ProcessName -eq 'HandheldCompanion' -or $_.ProcessName -eq 'XboxGamingBarHelper' -or $_.ProcessName -match 'ClawConfigurator|ClawTweaks'
    } | Select-Object -First 1)
}
function Competing { return ((ServerRunning) -or (FoundationRunning) -or (ThirdParty)) }
function KnownMsiTasks {
    foreach ($name in $script:msiTaskNames) {
        $tasks=@(Get-ScheduledTask -TaskName $name -ErrorAction SilentlyContinue |
            Where-Object { $_.TaskName -eq $name -and $_.State -ne 'Disabled' })
        if ($tasks.Count -gt 1) { throw ('Multiple MSI tasks named '+$name+'; refusing ambiguous handoff') }
        $tasks
    }
}
function StopFoundation {
    $service=Get-Service -Name $script:msiServiceName -ErrorAction SilentlyContinue
    if ($null -eq $service -or $service.Status -eq 'Stopped') { return }
    if (-not $script:serviceVerified) {
        $entry=Get-CimInstance Win32_Service -Filter "Name='MSI Foundation Service'"
        $exe=$null
        if ($entry.PathName -match '^"([^"]+)"') { $exe=$Matches[1] }
        elseif ($entry.PathName -match '^(.+?\.exe)(?:\s|$)') { $exe=$Matches[1] }
        if (-not (IsMsiProcess 'MSIAPService' $exe) -or [IO.Path]::GetFileName($exe) -ne 'MSIAPService.exe') {
            throw 'MSI Foundation Service executable could not be verified'
        }
        $script:serviceVerified=$true
    }
    Stop-Service -InputObject $service -ErrorAction Stop
    if (FoundationRunning) { throw 'MSI Foundation Service did not stop' }
}
function StopMsiProcesses {
    $stopped=0
    foreach ($process in @(OemProcesses)) {
        try {
            Stop-Process -InputObject $process -ErrorAction Stop
            $stopped++
        } catch { if (-not $process.HasExited) { throw } }
    }
    return $stopped
}
function SuspendMsi {
    if (ThirdParty) { throw 'Close other handheld control software first' }
    $servers=ServerRunning
    $tasks=@(KnownMsiTasks)
    if ($servers -and -not ($tasks | Where-Object TaskName -eq 'MSI_Center_M_Server')) {
        throw 'MSI server is running but its enabled supervisor task was not found'
    }
    $script:restartService=FoundationRunning
    foreach ($task in $tasks) {
        if ($task.State -eq 'Running' -or ($servers -and $task.TaskName -eq 'MSI_Center_M_Server')) {
            $script:restartTasks += $task
        }
    }
    StopFoundation
    foreach ($task in $tasks) {
        if ($task.State -eq 'Running') { Stop-ScheduledTask -InputObject $task }
    }
    for ($i=0; $i -lt 20; $i++) {
        $script:msiStopped += (StopMsiProcesses)
        if (-not (ServerRunning) -and -not (MsiLauncherRunning) -and @(OemProcesses).Count -eq 0 -and -not (FoundationRunning)) { return }
        Start-Sleep -Milliseconds 250
    }
    throw 'MSI Center M components are still running'
}
function MaintainMsi {
    if ([DateTime]::UtcNow -lt $script:nextMsiCheck) { return }
    $script:nextMsiCheck=[DateTime]::UtcNow.AddMilliseconds(600)
    $service=FoundationRunning
    $processes=@(OemProcesses)
    if (-not $service -and $processes.Count -eq 0 -and -not (ServerRunning) -and -not (MsiLauncherRunning)) { return }
    if ($service) { StopFoundation }
    $script:msiRestopped += (StopMsiProcesses)
    # The scheduler lookup is only needed on initial handoff or a real restart, never every poll.
    foreach ($task in @(KnownMsiTasks)) {
        if ($task.State -eq 'Running') { Stop-ScheduledTask -InputObject $task }
    }
    $script:msiRestopped += (StopMsiProcesses)
    if ($service) { $script:msiRestopped++ }
    for ($attempt=0; $attempt -lt 4; $attempt++) {
        if (-not (ServerRunning) -and -not (MsiLauncherRunning) -and -not (FoundationRunning) -and @(OemProcesses).Count -eq 0) { return }
        Start-Sleep -Milliseconds 150
        if (FoundationRunning) { StopFoundation }
        $script:msiRestopped += (StopMsiProcesses)
    }
    if ((ServerRunning) -or (MsiLauncherRunning) -or (FoundationRunning) -or @(OemProcesses).Count -gt 0) {
        throw 'MSI Center M restarted and could not be stopped; select Scarlett again'
    }
}
function RestoreMsi {
    # Restore only what was running before selection. Startup settings were never changed.
    $failures=@()
    if ($script:restartService) {
        try {
            if ($script:serviceVerified -and -not (ThirdParty) -and -not (FoundationRunning)) {
                Start-Service -Name $script:msiServiceName -ErrorAction Stop
            }
            $script:restartService=$false
        } catch { $failures += $_.Exception.Message }
    }
    $remaining=@()
    foreach ($task in $script:restartTasks) {
        try {
            $current=Get-ScheduledTask -TaskName $task.TaskName -TaskPath $task.TaskPath -ErrorAction SilentlyContinue
            if ($null -eq $current -or $current.TaskName -notin $script:msiTaskNames -or $current.State -eq 'Disabled') { continue }
            if ($current.State -ne 'Running' -and -not (ThirdParty)) { Start-ScheduledTask -InputObject $current }
        } catch { $remaining += $task; $failures += $_.Exception.Message }
    }
    $script:restartTasks=$remaining
    if ($failures.Count) { throw ('Could not restore MSI: '+($failures -join '; ')) }
}
function Wmi([string]$method, [byte[]]$bytes) {
    $scope = [System.Management.ManagementScope]::new('\\.\root\wmi'); $scope.Connect()
    $search = [System.Management.ManagementObjectSearcher]::new($scope, [System.Management.ObjectQuery]::new('SELECT * FROM MSI_ACPI'))
    $rows = $search.Get()
    try {
        foreach ($obj in $rows) {
            try {
                $cls = [System.Management.ManagementClass]::new($scope,[System.Management.ManagementPath]::new('Package_32'),$null)
                $pkg = $cls.CreateInstance()
                $pkg['Bytes'] = $bytes
                $inputParams = $obj.GetMethodParameters($method)
                $inputParams['Data'] = $pkg
                $result = $obj.InvokeMethod($method,$inputParams,$null)
                [byte[]]$data = $result['Data']['Bytes']
                if ($data.Length -ne 32) { throw 'Bad MSI_ACPI reply length' }
                return ,$data
            } finally {
                if ($result) { $result.Dispose() }; if ($inputParams) { $inputParams.Dispose() }
                if ($pkg) { $pkg.Dispose() }; if ($cls) { $cls.Dispose() }; $obj.Dispose()
            }
        }
        throw 'MSI_ACPI not found'
    } finally { $rows.Dispose(); $search.Dispose() }
}
function GetData([string]$method,[int]$sub) {
    $p = New-Object byte[] 32; $p[0] = [byte]$sub
    return ,(Wmi $method $p)
}
# BEGIN PURE RECOVERY RULES (exercised without hardware by CI)
function ValidPowerPair([int]$pl1,[int]$pl2) {
    return ($pl1 -ge 8 -and $pl1 -le 35 -and $pl2 -ge ($pl1+2) -and $pl2 -le 45)
}
function Test-ClawRecoveryReading([int]$pl1,[int]$pl2,[int]$modeByte) {
    # Observed CG3EM startup reads only. Neither is a valid pair to write.
    return ($modeByte -eq 0xC6 -and $pl2 -eq 12 -and $pl1 -in @(0,35))
}
function SelectRecovery([int]$pl1,[int]$pl2,[int]$modeByte,[int]$savedPl1=-1,[int]$savedPl2=-1) {
    $mode=$modeByte -band 15
    if (($modeByte -band 0xF0) -ne 0xC0 -or $mode -notin @(1,2,6)) {
        throw ('Unsupported initial performance mode: 0x' + $modeByte.ToString('X2'))
    }
    if (ValidPowerPair $pl1 $pl2) {
        return [pscustomobject]@{ Kind='snapshot'; Pl1=$pl1; Pl2=$pl2; Mode=$mode }
    }
    if (-not (Test-ClawRecoveryReading $pl1 $pl2 $modeByte)) {
        throw ('Unsupported initial power state: ' + $pl1 + '/' + $pl2 + ' W, mode ' + $mode)
    }
    if (ValidPowerPair $savedPl1 $savedPl2) {
        return [pscustomobject]@{ Kind='saved'; Pl1=$savedPl1; Pl2=$savedPl2; Mode=6 }
    }
    # Documented EX firmware Endurance mode (2) ignores the manual power pair.
    # The original invalid pair cannot be replayed, so use the firmware's automatic policy.
    return [pscustomobject]@{ Kind='automatic'; Pl1=-1; Pl2=-1; Mode=2 }
}
# END PURE RECOVERY RULES
function GetSavedPowerPair {
    try {
        # Only read MSI's existing documented per-source settings; never modify its registry.
        Add-Type -AssemblyName System.Windows.Forms
        $line=[System.Windows.Forms.SystemInformation]::PowerStatus.PowerLineStatus
        $suffix=if ($line -eq [System.Windows.Forms.PowerLineStatus]::Online) { 'AC' }
            elseif ($line -eq [System.Windows.Forms.PowerLineStatus]::Offline) { 'DC' } else { return $null }
        $saved=Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\WOW6432Node\MSI\MSI Center M\Component\User Scenario'
        $p1=$saved.PSObject.Properties['ManualPL1'+$suffix]
        $p2=$saved.PSObject.Properties['ManualPL2'+$suffix]
        if ($null -eq $p1 -or $null -eq $p2) { return $null }
        if (ValidPowerPair ([int]$p1.Value) ([int]$p2.Value)) {
            return [pscustomobject]@{ Pl1=[int]$p1.Value; Pl2=[int]$p2.Value }
        }
    } catch {}
    return $null
}
function Limits([int]$pl1,[int]$pl2) {
    if (-not (ValidPowerPair $pl1 $pl2)) { throw 'Power range rejected' }
    $p = New-Object byte[] 32; $p[0] = 1; $p[1] = [byte]$pl1; $p[2] = [byte]$pl2
    $null = Wmi 'Set_SlaveBattery' $p
    $r = GetData 'Get_SlaveBattery' 1
    for ($read=0; $read -lt 2 -and ($r[1] -ne $pl1 -or $r[2] -ne $pl2); $read++) {
        Start-Sleep -Milliseconds 150
        $r = GetData 'Get_SlaveBattery' 1
    }
    if ($r[1] -ne $pl1 -or $r[2] -ne $pl2) { throw ('Power read-back differs: requested ' + $pl1 + '/' + $pl2 + ' W, got ' + $r[1] + '/' + $r[2] + ' W') }
}
function Mode([int]$mode) {
    if ($mode -notin @(1,2,6)) { throw 'Unknown mode' }
    $p = GetData 'Get_AP' 0
    if (($p[3] -band 0xF0) -ne 0xC0) { throw 'Unknown mode package' }
    if (($p[3] -band 15) -eq $mode) { return }
    $p[0]=0; $p[3]=[byte](($p[3] -band 0xF0) -bor $mode)
    $null = Wmi 'Set_AP' $p
    $r = GetData 'Get_AP' 0
    if (($r[3] -band 15) -ne $mode) { throw 'Mode read-back differs' }
}
function FanFlag([bool]$custom) {
    $p = GetData 'Get_AP' 1
    if ($p[3] -ne 4) { throw 'Unknown fan flag package' }
    $p[0]=1
    if ($custom) { $p[1]=[byte]($p[1] -bor 128) } else { $p[1]=[byte]($p[1] -band 127) }
    $null = Wmi 'Set_AP' $p
    $r = GetData 'Get_AP' 1
    if (([bool]($r[1] -band 128)) -ne $custom) { throw 'Fan flag read-back differs' }
}
function FanHigh {
    # Never lower a duty or touch the firmware ceiling. Disable the custom flag first; a failed write leaves auto.
    FanFlag $false
    foreach ($n in @(1,2)) {
        $p = GetData 'Get_Fan' $n
        if ($p[8] -lt 80 -or $p[8] -gt 100) { throw 'Unknown fan ceiling' }
        $p[0]=[byte]$n
        for ($i=1; $i -le 7; $i++) { $p[$i]=[byte][Math]::Max($p[$i],$p[8]) }
        $null = Wmi 'Set_Fan' $p
        $r = GetData 'Get_Fan' $n
        for ($i=1; $i -le 7; $i++) { if ($r[$i] -ne $p[$i]) { throw 'Fan table read-back differs' } }
    }
    FanFlag $true
}
function Charge([int]$percent) {
    if ($percent -notin @(60,80,100)) { throw 'Charge range rejected' }
    $p = GetData 'Get_AP' 0
    if (($p[3] -band 0xF0) -ne 0xC0 -or $p[4] -ne 0x80 -or -not ($p[5] -band 128)) { throw 'Unknown charge package' }
    $p[0]=0; $p[5]=[byte]($percent -bor 128)
    $null = Wmi 'Set_AP' $p
    $r = GetData 'Get_AP' 0
    if ($r[5] -ne $p[5]) { throw 'Charge read-back differs' }
}
# Read-only MSI_Event notification queue. The app classifies the two known button ids.
$buttonSource='ScarlettClawFront'
$buttonListening=$false
function StartButtons {
    try {
        $null=Register-WmiEvent -Namespace root\wmi -Query 'SELECT * FROM MSI_Event' -SourceIdentifier $script:buttonSource
        $script:buttonListening=$true
    } catch { $script:buttonListening=$false }
}
function ButtonPoll {
    if (-not $script:buttonListening) {
        $reply='buttons unavailable'
        if ($script:msiRestopped -gt 0) { $reply+=' msi='+$script:msiRestopped; $script:msiRestopped=0 }
        return $reply
    }
    $events=@()
    $codes=@()
    foreach ($eventItem in @(Get-Event -SourceIdentifier $script:buttonSource -ErrorAction SilentlyContinue)) {
        try {
            $when=$eventItem.TimeGenerated
            $age=([DateTime]::Now - $when).TotalMilliseconds
            if ($age -ge 0 -and $age -le 1500) {
                $code=[uint32]$eventItem.SourceEventArgs.NewEvent['MSIEvt']
                $hex='0x'+$code.ToString('X6')
                if ($codes.Count -lt 8 -and $hex -notin $codes) { $codes += $hex }
                # Preserve each notification and its age (including repeated codes), so
                # independent click recognizers can distinguish doubles from interleaved buttons.
                if ($events.Count -lt 16) { $events += ($hex+':'+[int][Math]::Floor($age)) }
            }
        } catch {} finally { Remove-Event -EventIdentifier $eventItem.EventIdentifier -ErrorAction SilentlyContinue }
    }
    $answer='buttons 0'
    if ($codes.Count) { $answer+=' codes='+($codes -join ',') }
    if ($events.Count -gt 0 -and -not (Competing)) { $answer+=' events='+($events -join ',') }
    if ($script:msiRestopped -gt 0) {
        $answer+=' msi='+$script:msiRestopped
        $script:msiRestopped=0
    }
    return $answer
}
function FanCustom([int[]]$speeds) {
    $minimum=@(58,70,74,76,78,80,84)
    $axis=@(47,50,57,64,71,78)
    if ($speeds.Count -ne 7) { throw 'Wrong curve length' }
    for ($i=0;$i -lt 7;$i++) {
        if ($speeds[$i] -lt $minimum[$i] -or $speeds[$i] -gt 100 -or
            ($i -gt 0 -and $speeds[$i] -lt $speeds[$i-1])) { throw 'Unsafe fan curve' }
    }
    # Check the EX's measured fixed breakpoints on both fans before changing either.
    foreach ($n in @(1,2)) {
        $t=GetData 'Get_Temperature' $n
        if ($t[1] -ne $axis[0]) { throw 'Unknown fan temperature table' }
        for ($i=1;$i -lt 6;$i++) { if ($t[$i+3] -ne $axis[$i]) { throw 'Unknown fan temperature table' } }
    }
    FanFlag $false
    try {
        foreach ($n in @(1,2)) {
            $p=GetData 'Get_Fan' $n
            if ($p[8] -lt 80 -or $p[8] -gt 100) { throw 'Unknown fan ceiling' }
            $p[0]=[byte]$n
            for ($i=0;$i -lt 7;$i++) { $p[$i+1]=[byte]$speeds[$i] }
            $null=Wmi 'Set_Fan' $p
            $r=GetData 'Get_Fan' $n
            for ($i=1;$i -le 8;$i++) { if ($r[$i] -ne $p[$i]) { throw 'Fan curve read-back differs' } }
        }
        FanFlag $true
    } catch {
        try { FanFlag $false } catch {}
        throw
    }
}
$initialised=$false
$startupDeadline=[DateTime]::UtcNow.AddSeconds(45)
$endurance=$false; $wrotePower=$false; $wroteFan=$false
$recovery=$null
function RestorePower {
    if (-not $script:wrotePower) { return }
    if ($null -eq $script:recovery) { throw 'No validated power recovery plan' }
    if ($script:recovery.Kind -eq 'automatic') {
        Mode 2
    } else {
        # All pairs recovered here have already passed the same write validation.
        try {
            Limits $script:recovery.Pl1 $script:recovery.Pl2
            Mode $script:recovery.Mode
        } catch {
            # If a previously valid pair no longer reads back, prefer a documented automatic mode
            # over forcing a manual mode with an unconfirmed limit.
            Mode 2
            $script:wrotePower=$false
            throw
        }
    }
    $script:wrotePower=$false
}
$security = [System.IO.Pipes.PipeSecurity]::new()
$sid = [System.Security.Principal.SecurityIdentifier]::new('__SID__')
$security.AddAccessRule([System.IO.Pipes.PipeAccessRule]::new($sid,'ReadWrite','Allow'))
$security.AddAccessRule([System.IO.Pipes.PipeAccessRule]::new([System.Security.Principal.WindowsIdentity]::GetCurrent().User,'FullControl','Allow'))
$quit=$false
try {
    while (-not $quit -and (Get-Process -Id $parentId -ErrorAction SilentlyContinue)) {
        $pipe = [System.IO.Pipes.NamedPipeServerStream]::new('__PIPE__','InOut',1,'Byte','Asynchronous',1024,1024,$security)
        try {
            $waiting=$pipe.BeginWaitForConnection($null,$null)
            while (-not $waiting.AsyncWaitHandle.WaitOne(300)) {
                if (-not (Get-Process -Id $parentId -ErrorAction SilentlyContinue) -or
                    (-not $initialised -and [DateTime]::UtcNow -gt $startupDeadline)) { $quit=$true; break }
                if ($initialised) { MaintainMsi }
            }
            if ($quit) { break }
            $pipe.EndWaitForConnection($waiting)
            $reader=[System.IO.StreamReader]::new($pipe)
            $writer=[System.IO.StreamWriter]::new($pipe); $writer.AutoFlush=$true
            $reading=$reader.ReadLineAsync()
            if (-not $reading.Wait(4000)) { continue }
            $line=$reading.Result
            $answer='error invalid command'
            try {
                if ($initialised -and $line -ne 'quit') {
                    try { MaintainMsi } catch { $quit=$true; throw }
                }
                if ($line -eq 'quit') {
                    $quit=$true
                    try {
                        if (-not (Competing)) {
                            try { if ($wroteFan) { FanFlag $false; $wroteFan=$false } } finally { RestorePower }
                        }
                    } finally { RestoreMsi }
                    $answer='ok'
                } elseif (-not $initialised) {
                    if ($line -ne 'ping') { throw 'Helper must be initialised first' }
                    try {
                        SuspendMsi
                        if (Competing) { throw 'Another hardware control app is running' }
                        $old = GetData 'Get_SlaveBattery' 1
                        $oldAp = GetData 'Get_AP' 0
                        # Give the EC a bounded chance to settle after the OEM supervisor stops.
                        for ($attempt=0; $attempt -lt 2 -and -not (ValidPowerPair $old[1] $old[2]); $attempt++) {
                            Start-Sleep -Milliseconds 250
                            $old = GetData 'Get_SlaveBattery' 1
                            $oldAp = GetData 'Get_AP' 0
                        }
                        $saved=$null
                        if (Test-ClawRecoveryReading $old[1] $old[2] $oldAp[3]) { $saved=GetSavedPowerPair }
                        if ($null -eq $saved) { $recovery=SelectRecovery $old[1] $old[2] $oldAp[3] }
                        else { $recovery=SelectRecovery $old[1] $old[2] $oldAp[3] $saved.Pl1 $saved.Pl2 }
                        if (Competing) { throw 'Another hardware control app resumed during the probe' }
                        $initialised=$true; StartButtons
                        $answer='ok recovery: ' + $recovery.Kind + ' (initial ' + $old[1] + '/' + $old[2] + ' W, restore mode ' + $recovery.Mode + ')'
                        if ($recovery.Kind -ne 'automatic') { $answer+=' ' + $recovery.Pl1 + '/' + $recovery.Pl2 + ' W' }
                        $answer+='; MSI: stopped '+$msiStopped+' processes, '+$restartTasks.Count+' active tasks; Foundation originally running='+$restartService
                    } catch { $quit=$true; throw }
                } elseif ($line -eq 'buttons') { $answer=ButtonPoll }
                elseif (Competing) { $answer='error another hardware control app is running' }
                elseif ($line -eq 'ping') { $answer='ok' }
                elseif ($line -eq 'endurance on') {
                    $wrotePower=$true
                    try { Mode 2; $endurance=$true; $answer='ok' }
                    catch { RestorePower; throw }
                }
                elseif ($line -eq 'endurance off') {
                    if ($endurance) { RestorePower; $endurance=$false }
                    $answer='ok'
                }
                elseif ($endurance -and $line -eq 'restore') { $answer='ok' }
                elseif ($endurance -and $line -like 'power *') { $answer='error Endurance active' }
                elseif ($line -eq 'restore') {
                    RestorePower
                    $answer='ok'
                }
                elseif ($line -match '^power ([0-9]{1,2}) ([0-9]{1,2})$') {
                    $a=[int]$Matches[1]; $b=[int]$Matches[2]
                    if ($a -lt 8 -or $a -gt 35 -or $b -lt ($a+2) -or $b -gt 45) { throw 'Power range rejected' }
                    $wrotePower=$true
                    try { Mode 6; Limits $a $b; $answer='ok' }
                    catch {
                        $failure=$_.Exception.Message
                        try { RestorePower } catch { $failure+='; recovery: ' + $_.Exception.Message }
                        throw $failure
                    }
                } elseif ($line -eq 'fan auto') { $wroteFan=$true; FanFlag $false; $answer='ok' }
                elseif ($line -eq 'fan high') { $wroteFan=$true; FanHigh; $answer='ok' }
                elseif ($line -match '^fan curve ((?:[0-9]{1,3},){6}[0-9]{1,3})$') {
                    [int[]]$speeds=$Matches[1].Split(',')
                    $wroteFan=$true; FanCustom $speeds; $answer='ok'
                } elseif ($line -match '^charge (60|80|100)$') { Charge ([int]$Matches[1]); $answer='ok' }
                elseif ($line -eq 'temp') {
                    $d=GetData 'Get_Temperature' 0
                    if ($d[1] -ge 1 -and $d[1] -le 110) { $answer=[string]$d[1] }
                }
            } catch { $answer='error ' + ($_.Exception.Message -replace '[\r\n]',' ') }
            $writer.WriteLine($answer)
        } finally { $pipe.Dispose() }
    }
} finally {
    if ($buttonListening) {
        Unregister-Event -SourceIdentifier $buttonSource -ErrorAction SilentlyContinue
        Get-Event -SourceIdentifier $buttonSource -ErrorAction SilentlyContinue | Remove-Event -ErrorAction SilentlyContinue
    }
    try {
        if (-not (Competing)) {
            if ($wroteFan) { try { FanFlag $false } catch {} }
            if ($wrotePower) { try { RestorePower } catch {} }
        }
    } finally { RestoreMsi }
}
""";
    }
}
