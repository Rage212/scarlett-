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
function OemProcesses {
    Get-Process | Where-Object { $_.ProcessName -match '^(MSI_Center_M_Server(?:_|$)|MSI\.CentralServer$)' }
}
function ThirdParty {
    return [bool](Get-Process | Where-Object {
        $_.ProcessName -eq 'HandheldCompanion' -or $_.ProcessName -eq 'XboxGamingBarHelper' -or $_.ProcessName -match 'ClawConfigurator|ClawTweaks'
    } | Select-Object -First 1)
}
function Competing { return ((@(OemProcesses).Count -gt 0) -or (ThirdParty)) }
# Stop only the known MSI supervisor for this session. Never disable its triggers or remove
# the task: logon/reboot can recover MSI Center M even if the helper is forcibly terminated.
$restartTasks=@()
function SuspendMsi {
    if (ThirdParty) { throw 'Close other handheld control software first' }
    $servers=@(OemProcesses)
    $tasks=@(Get-ScheduledTask -TaskName 'MSI_Center_M_Server' -ErrorAction SilentlyContinue |
        Where-Object { $_.TaskName -eq 'MSI_Center_M_Server' -and $_.State -ne 'Disabled' })
    if ($servers.Count -gt 0 -and $tasks.Count -eq 0) { throw 'MSI server is running but its enabled supervisor task was not found' }
    if ($tasks.Count -gt 1) { throw 'Multiple MSI supervisor tasks; refusing ambiguous handoff' }
    foreach ($task in $tasks) {
        if ($task.State -eq 'Running' -or $servers.Count -gt 0) { $script:restartTasks += $task }
        if ($task.State -eq 'Running') {
            Stop-ScheduledTask -InputObject $task
        }
    }
    for ($i=0; $i -lt 20; $i++) {
        $servers=@(OemProcesses)
        if ($servers.Count -eq 0) { return }
        foreach ($server in $servers) {
            try { Stop-Process -InputObject $server -ErrorAction Stop } catch {
                if (-not $server.HasExited) { throw }
            }
        }
        Start-Sleep -Milliseconds 250
    }
    if (@(OemProcesses).Count -gt 0) { throw 'MSI Center M server is still running' }
}
function RestoreMsi {
    foreach ($task in $script:restartTasks) {
        $current=Get-ScheduledTask -TaskName 'MSI_Center_M_Server' -TaskPath $task.TaskPath
        if ($current.TaskName -ne 'MSI_Center_M_Server' -or $current.State -eq 'Disabled') { continue }
        if ($current.State -ne 'Running' -and @(OemProcesses).Count -eq 0 -and -not (ThirdParty)) { Start-ScheduledTask -InputObject $current }
    }
    $script:restartTasks=@()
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
function Limits([int]$pl1,[int]$pl2) {
    if ($pl1 -lt 8 -or $pl1 -gt 35 -or $pl2 -lt ($pl1+2) -or $pl2 -gt 45) { throw 'Power range rejected' }
    $p = New-Object byte[] 32; $p[0] = 1; $p[1] = [byte]$pl1; $p[2] = [byte]$pl2
    $null = Wmi 'Set_SlaveBattery' $p
    $r = GetData 'Get_SlaveBattery' 1
    if ($r[1] -ne $pl1 -or $r[2] -ne $pl2) { throw 'Power read-back differs' }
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
# A native firmware WMI event. Do not invent additional button codes.
$buttonSource='ScarlettClawFront'
$buttonListening=$false
$lastButton=[DateTime]::MinValue
function StartButtons {
    try {
        $null=Register-WmiEvent -Namespace root\wmi -Query 'SELECT * FROM MSI_Event' -SourceIdentifier $script:buttonSource
        $script:buttonListening=$true
    } catch { $script:buttonListening=$false }
}
function ButtonPoll {
    if (-not $script:buttonListening) { return 'buttons unavailable' }
    $count=0
    foreach ($eventItem in @(Get-Event -SourceIdentifier $script:buttonSource -ErrorAction SilentlyContinue)) {
        try {
            $when=$eventItem.TimeGenerated
            $age=([DateTime]::Now - $when).TotalMilliseconds
            if ($age -ge 0 -and $age -le 1000 -and
                [uint32]$eventItem.SourceEventArgs.NewEvent['MSIEvt'] -eq 0x220029 -and
                ($when - $script:lastButton).TotalMilliseconds -ge 120) {
                $script:lastButton=$when
                $count++
            }
        } catch {} finally { Remove-Event -EventIdentifier $eventItem.EventIdentifier -ErrorAction SilentlyContinue }
    }
    if ($count -gt 0 -and (Competing)) { return 'buttons 0' }
    return ('buttons ' + [Math]::Min(2,$count))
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
$wrotePower=$false; $wroteFan=$false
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
                if ($line -eq 'quit') {
                    try {
                        if (-not (Competing)) {
                            if ($wroteFan) { FanFlag $false; $wroteFan=$false }
                            if ($wrotePower) { Limits $old[1] $old[2]; Mode $oldMode; $wrotePower=$false }
                        }
                    } finally { RestoreMsi }
                    $quit=$true; $answer='ok'
                } elseif (-not $initialised) {
                    if ($line -ne 'ping') { throw 'Helper must be initialised first' }
                    try {
                        SuspendMsi
                        if (Competing) { throw 'Another hardware control app is running' }
                        $old = GetData 'Get_SlaveBattery' 1
                        $oldAp = GetData 'Get_AP' 0
                        $oldMode = $oldAp[3] -band 15
                        if ($old[1] -lt 8 -or $old[1] -gt 35 -or $old[2] -lt ($old[1]+2) -or $old[2] -gt 45 -or
                            ($oldAp[3] -band 0xF0) -ne 0xC0 -or $oldMode -notin @(1,2,6)) {
                            throw ('Unsupported initial power state: ' + $old[1] + '/' + $old[2] + ' W, mode ' + $oldMode)
                        }
                        $initialised=$true; StartButtons; $answer='ok'
                    } catch { $quit=$true; throw }
                } elseif ($line -eq 'buttons') { $answer=ButtonPoll }
                elseif (Competing) { $answer='error another hardware control app is running' }
                elseif ($line -eq 'ping') { $answer='ok' }
                elseif ($line -eq 'restore') {
                    if ($wrotePower) { Limits $old[1] $old[2]; Mode $oldMode; $wrotePower=$false }
                    $answer='ok'
                }
                elseif ($line -match '^power ([0-9]{1,2}) ([0-9]{1,2})$') {
                    $a=[int]$Matches[1]; $b=[int]$Matches[2]
                    if ($a -lt 8 -or $a -gt 35 -or $b -lt ($a+2) -or $b -gt 45) { throw 'Power range rejected' }
                    $wrotePower=$true
                    Mode 6; Limits $a $b; $answer='ok'
                } elseif ($line -eq 'fan auto') { $wroteFan=$true; FanFlag $false; $answer='ok' }
                elseif ($line -eq 'fan high') { $wroteFan=$true; FanHigh; $answer='ok' }
                elseif ($line -match '^fan curve ((?:[0-9]{1,3},){6}[0-9]{1,3}) { Charge ([int]$Matches[1]); $answer='ok' }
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
            if ($wrotePower) { try { Limits $old[1] $old[2]; Mode $oldMode } catch {} }
        }
    } finally { RestoreMsi }
}
""";
    }
}
) {
                    [int[]]$speeds=$Matches[1].Split(',')
                    $wroteFan=$true; FanCustom $speeds; $answer='ok'
                } elseif ($line -match '^charge (60|80|100) { Charge ([int]$Matches[1]); $answer='ok' }
                elseif ($line -eq 'temp') {
                    $d=GetData 'Get_Temperature' 0
                    if ($d[1] -ge 1 -and $d[1] -le 110) { $answer=[string]$d[1] }
                }
            } catch { $answer='error ' + ($_.Exception.Message -replace '[\r\n]',' ') }
            $writer.WriteLine($answer)
        } finally { $pipe.Dispose() }
    }
} finally {
    try {
        if (-not (Competing)) {
            if ($wroteFan) { try { FanFlag $false } catch {} }
            if ($wrotePower) { try { Limits $old[1] $old[2]; Mode $oldMode } catch {} }
        }
    } finally { RestoreMsi }
}
""";
    }
}
) { Charge ([int]$Matches[1]); $answer='ok' }
                elseif ($line -eq 'temp') {
                    $d=GetData 'Get_Temperature' 0
                    if ($d[1] -ge 1 -and $d[1] -le 110) { $answer=[string]$d[1] }
                }
            } catch { $answer='error ' + ($_.Exception.Message -replace '[\r\n]',' ') }
            $writer.WriteLine($answer)
        } finally { $pipe.Dispose() }
    }
} finally {
    try {
        if (-not (Competing)) {
            if ($wroteFan) { try { FanFlag $false } catch {} }
            if ($wrotePower) { try { Limits $old[1] $old[2]; Mode $oldMode } catch {} }
        }
    } finally { RestoreMsi }
}
""";
    }
}
