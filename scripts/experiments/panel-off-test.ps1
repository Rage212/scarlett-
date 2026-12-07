# Experiment: can the built-in panel be truly off while Windows stays awake (no standby)?
#
# Needs a second display that Windows can keep the desktop on: a virtual display driver, or a real monitor.
# The script moves the desktop to "second screen only" (which takes the built-in panel out of the desktop), watches
# for N seconds whether the system keeps running and the network stays up, then puts the display back by itself.
#
# Usage (in the signed-in desktop session, not a plain SSH session):
#   panel-off-test.ps1 -Status           list the displays and the current layout, change nothing
#   panel-off-test.ps1 [-OffSeconds 20]  run the experiment
#   panel-off-test.ps1 -Restore          put the desktop back on the built-in panel (rescue)
#
# Safety nets, in order: the script restores the layout itself; a separate watchdog process restores it 15 s later
# if the script died; a run-once entry and a logon task restore it at the next sign-in; -Restore does it by hand.
# It changes no power settings and installs nothing. Log: %USERPROFILE%\power-probe\paneloff.log
#
# Virtual display: when the Virtual Display Driver device (hardware id Root\MttVDD) and the two scheduled tasks
# ScarlettVirtualDisplayOn / ScarlettVirtualDisplayOff are installed, the device is kept disabled (Windows sees no
# second monitor). Order then: safety nets, baseline with the panel on, virtual display on (Windows may switch to
# 'second screen only' by itself at that moment; that is logged), the timed test, layout back to the built-in panel,
# virtual display off. The watchdog and -Restore do the same: layout back first, then off, because Windows vetoes
# disabling the display the desktop is on (the device then needs a reboot). The On task also marks the device
# "disabled at next start", so a reboot always comes back with it off. Without the device and both tasks the script
# behaves as before and needs a second display that is already there.
param(
    [int]$OffSeconds = 20,
    [switch]$Status,
    [switch]$Restore,
    [int]$WatchdogAfter = 0
)

$dir = Join-Path $env:USERPROFILE 'power-probe'
New-Item -ItemType Directory -Force $dir | Out-Null
$logFile = Join-Path $dir 'paneloff.log'
$clock = [Diagnostics.Stopwatch]::StartNew()

function Log([string]$text) {
    $line = '{0:HH:mm:ss.fff} +{1,6} ms  {2}' -f (Get-Date), $clock.ElapsedMilliseconds, $text
    Add-Content -Path $logFile -Value $line
    Write-Host $line # not the pipeline: functions here return values
}

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

public static class PanelTopology
{
    [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint numPaths, IntPtr paths, ref uint numModes, IntPtr modes, out uint topology);
    [DllImport("user32.dll")] static extern int SetDisplayConfig(uint numPaths, IntPtr paths, uint numModes, IntPtr modes, uint flags);
    [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);

    const uint QdcDatabaseCurrent = 4, SdcApply = 0x80;
    public static int LastError;

    // The current layout: 1 built-in only, 2 duplicate, 4 extend, 8 second screen only. 0 when it can't be read.
    public static uint Current()
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            uint paths, modes;
            LastError = GetDisplayConfigBufferSizes(QdcDatabaseCurrent, out paths, out modes);
            if (LastError != 0) return 0;
            // 72 and 64 are the sizes of DISPLAYCONFIG_PATH_INFO and DISPLAYCONFIG_MODE_INFO; only the layout id is read.
            IntPtr p = Marshal.AllocHGlobal((int)Math.Max(1u, paths) * 72), m = Marshal.AllocHGlobal((int)Math.Max(1u, modes) * 64);
            try
            {
                uint topology;
                LastError = QueryDisplayConfig(QdcDatabaseCurrent, ref paths, p, ref modes, m, out topology);
                if (LastError == 0) return topology;
                if (LastError != 122) return 0; // 122: the buffers were too small, ask again
            }
            finally { Marshal.FreeHGlobal(p); Marshal.FreeHGlobal(m); }
        }
        return 0;
    }

    // Switch to one of the four layouts above, as Win+P does. 0 on success, else a Windows error code.
    public static int Apply(uint topology) { return SetDisplayConfig(0, IntPtr.Zero, 0, IntPtr.Zero, topology | SdcApply); }

    // Keep the system and the "display" on for this thread, so idle timers don't blur the result.
    public static void KeepAwake(bool on) { SetThreadExecutionState(on ? 0x80000000u | 0x1u | 0x2u : 0x80000000u); }
}
'@

function LayoutName([uint32]$id) {
    switch ($id) {
        1 { 'built-in panel only' } 2 { 'duplicate' } 4 { 'extend' } 8 { 'second screen only' }
        default { "unreadable (error $([PanelTopology]::LastError))" }
    }
}

function OutputName($technology) {
    switch ([uint32]$technology) {
        2147483648 { 'built-in' } 11 { 'built-in (eDP)' } 6 { 'built-in (LVDS)' } 5 { 'HDMI' } 10 { 'DisplayPort' }
        15 { 'Miracast' } 16 { 'indirect (wired)' } 17 { 'indirect (virtual)' } default { "type $technology" }
    }
}

# The monitors Windows is driving right now (a deactivated panel is not in this list).
function ActiveMonitors {
    try {
        $all = @(Get-CimInstance -Namespace root\wmi -ClassName WmiMonitorConnectionParams -ErrorAction Stop | Where-Object { $_.Active })
        if ($all.Count -eq 0) { return 'none reported' }
        ($all | ForEach-Object { '{0} [{1}]' -f (($_.InstanceName -split '\\')[1]), (OutputName $_.VideoOutputTechnology) }) -join ', '
    } catch { 'unreadable (' + $_.Exception.Message + ')' }
}

function PresentMonitors {
    try { @(Get-PnpDevice -Class Monitor -PresentOnly -ErrorAction Stop) } catch { @() }
}

# ---- virtual display (optional) ------------------------------------------------------------------------------------
$vdHardwareId = 'Root\MttVDD'
$vdOnTask = 'ScarlettVirtualDisplayOn'
$vdOffTask = 'ScarlettVirtualDisplayOff'

function VirtualDisplayDevice {
    try {
        @(Get-PnpDevice -Class Display -ErrorAction Stop | Where-Object { $_.HardwareID -contains $vdHardwareId }) | Select-Object -First 1
    } catch { $null }
}

# Installed means the device and both tasks exist; anything less and the script works as if it weren't there.
function VirtualDisplayInstalled {
    if (-not (VirtualDisplayDevice)) { return $false }
    foreach ($name in @($vdOnTask, $vdOffTask)) {
        if (-not (Get-ScheduledTask -TaskName $name -ErrorAction SilentlyContinue)) { return $false }
    }
    $true
}

# 'off' (device disabled), 'on' (device running), 'missing', or 'problem N' (a Device Manager problem code).
function VirtualDisplayState {
    $device = VirtualDisplayDevice
    if (-not $device) { return 'missing' }
    $code = [int]$device.ConfigManagerErrorCode
    if ($code -eq 22) { return 'off' }
    if ($code -eq 0 -and $device.Status -eq 'OK') { return 'on' }
    "problem $code"
}

# Starts the On or Off task (they run elevated, so no UAC prompt here) and waits up to 15 s for the device to follow.
function Set-VirtualDisplay([bool]$on) {
    $name = $vdOffTask; $wanted = 'off'
    if ($on) { $name = $vdOnTask; $wanted = 'on' }
    $sw = [Diagnostics.Stopwatch]::StartNew()
    try { Start-ScheduledTask -TaskName $name -ErrorAction Stop }
    catch { Log "virtual display: task $name could not be started ($($_.Exception.Message))"; return $false }
    do { Start-Sleep -Milliseconds 300; $state = VirtualDisplayState } while ($state -ne $wanted -and $sw.ElapsedMilliseconds -lt 15000)
    Log "virtual display: asked for '$wanted'; device is '$state' after $($sw.ElapsedMilliseconds) ms"
    $state -eq $wanted
}

# Waits until the number of present monitors is at least (or, with -AtMost, at most) $count. Returns the last count.
function Wait-Monitors([int]$count, [int]$seconds, [switch]$AtMost) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ($true) {
        $n = @(PresentMonitors).Count
        if ((-not $AtMost -and $n -ge $count) -or ($AtMost -and $n -le $count)) { break }
        if ($sw.ElapsedMilliseconds -ge $seconds * 1000) { break }
        Start-Sleep -Milliseconds 500
    }
    Log "monitors present: $n after $($sw.ElapsedMilliseconds) ms"
    $n
}

# Puts the desktop on the built-in panel only, then turns the virtual display off and checks that only the panel is
# left. Returns the layout it ended on. The order matters: Windows (dwm) vetoes disabling the display the desktop is on,
# and the device then can't be changed again until a reboot. So it refuses to turn the display off unless the layout
# is 'built-in panel only' (the Off task checks this again itself).
function VirtualDisplay-Off {
    $now = [PanelTopology]::Current()
    if ($now -ne 1) {
        $result = [PanelTopology]::Apply(1)
        Start-Sleep -Milliseconds 1000
        $now = [PanelTopology]::Current()
        Log "virtual display off: first the layout: asked for 'built-in panel only' (result $result); layout is now '$(LayoutName $now)'"
    }
    if ($now -ne 1) {
        Log "NOT turning the virtual display off: the layout is '$(LayoutName $now)', and Windows would veto it. Run this script with -Restore."
        return $now
    }
    Set-VirtualDisplay $false | Out-Null
    $n = Wait-Monitors 1 15 -AtMost
    $now = [PanelTopology]::Current()
    if ($n -eq 1 -and $now -eq 1) { Log "virtual display off: one monitor present, layout '$(LayoutName $now)'" }
    else { Log "WARNING: after turning the virtual display off: $n monitor(s) present, layout '$(LayoutName $now)'" }
    $now
}

function Brightness {
    try { '{0}%' -f (Get-CimInstance -Namespace root\wmi -ClassName WmiMonitorBrightness -ErrorAction Stop | Select-Object -First 1).CurrentBrightness }
    catch { 'not available' }
}

# Battery drain in mW (0 when plugged in), or $null when it can't be read.
function Drain {
    try {
        $b = Get-CimInstance -Namespace root\wmi -ClassName BatteryStatus -ErrorAction Stop | Select-Object -First 1
        if ($b.PowerOnline) { return 0 }
        [int]$b.DischargeRate
    } catch { $null }
}

function Network {
    $client = New-Object Net.Sockets.TcpClient
    try {
        $sw = [Diagnostics.Stopwatch]::StartNew()
        if ($client.ConnectAsync('1.1.1.1', 443).Wait(1500)) { "ok in $($sw.ElapsedMilliseconds) ms" } else { 'TIMEOUT' }
    } catch { 'FAILED' } finally { $client.Close() }
}

function Average($values) {
    $numbers = @($values | Where-Object { $_ -ne $null -and $_ -gt 0 })
    if ($numbers.Count -eq 0) { return 'n/a' }
    '{0:N1} W' -f ((($numbers | Measure-Object -Average).Average) / 1000)
}

$rescueName = 'ScarlettPanelRescue'
$rescueCommand = "powershell.exe -NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Restore"

function Add-Rescue {
    try {
        New-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\RunOnce' -Name $rescueName -Value $rescueCommand -Force -ErrorAction Stop | Out-Null
        Log 'safety net: run-once entry set for the next sign-in'
    } catch { Log "safety net: run-once entry not set ($($_.Exception.Message))" }
    try {
        $action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument "-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Restore"
        $trigger = New-ScheduledTaskTrigger -AtLogOn -User "$env:USERDOMAIN\$env:USERNAME"
        Register-ScheduledTask -TaskName $rescueName -Action $action -Trigger $trigger -Force -ErrorAction Stop | Out-Null
        Log 'safety net: logon task registered'
    } catch { Log "safety net: logon task not registered ($($_.Exception.Message)); the other nets still apply" }
}

function Remove-Rescue {
    Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\RunOnce' -Name $rescueName -ErrorAction SilentlyContinue
    Unregister-ScheduledTask -TaskName $rescueName -Confirm:$false -ErrorAction SilentlyContinue
}

# Back to a layout that includes the built-in panel. Returns the layout it ended on.
function Restore-Panel([uint32]$wanted) {
    foreach ($layout in @($wanted, 1, 4)) {
        if ($layout -eq 0 -or $layout -eq 8) { continue }
        $result = [PanelTopology]::Apply($layout)
        Start-Sleep -Milliseconds 800
        $now = [PanelTopology]::Current()
        Log "restore: asked for '$(LayoutName $layout)' (result $result); layout is now '$(LayoutName $now)'"
        if ($result -eq 0 -and $now -ne 8 -and $now -ne 0) { return $now }
    }
    [PanelTopology]::Current()
}

# ---- watchdog: started by the experiment; restores the panel if the experiment didn't ------------------------------
if ($WatchdogAfter -gt 0) {
    Start-Sleep -Seconds $WatchdogAfter
    if ([PanelTopology]::Current() -eq 8) {
        Log 'WATCHDOG: the desktop is still on the second screen only; restoring the built-in panel'
        Restore-Panel 1 | Out-Null
    }
    if ((VirtualDisplayInstalled) -and (VirtualDisplayState) -ne 'off') {
        Log 'WATCHDOG: the virtual display is still on; turning it off'
        VirtualDisplay-Off | Out-Null
    }
    return
}

# ---- rescue ----------------------------------------------------------------------------------------------------
if ($Restore) {
    $now = [PanelTopology]::Current()
    Log "---- restore requested; layout is '$(LayoutName $now)'"
    if ($now -eq 8) { Restore-Panel 1 | Out-Null } else { Log 'nothing to do: the built-in panel is part of the desktop' }
    if (VirtualDisplayInstalled) {
        if ((VirtualDisplayState) -ne 'off') { VirtualDisplay-Off | Out-Null } else { Log 'virtual display: already off' }
    }
    Remove-Rescue
    return
}

# ---- status ----------------------------------------------------------------------------------------------------
$before = [PanelTopology]::Current()
$present = PresentMonitors
$virtual = VirtualDisplayInstalled
Log "---- start on $env:COMPUTERNAME; layout '$(LayoutName $before)'; brightness $(Brightness); drain $(Average @(Drain))"
Log "monitors Windows is driving: $(ActiveMonitors)"
foreach ($m in $present) { Log "monitor present: $($m.FriendlyName) ($($m.InstanceId)), status $($m.Status)" }
if ($virtual) { Log "virtual display: installed ($((VirtualDisplayDevice).InstanceId)); currently $(VirtualDisplayState)" }
elseif (VirtualDisplayDevice) { Log "virtual display: device found ($((VirtualDisplayDevice).InstanceId), $(VirtualDisplayState)) but its tasks $vdOnTask / $vdOffTask are missing; not used" }
else { Log 'virtual display: not installed' }
if ($Status) { return }

# ---- checks ----------------------------------------------------------------------------------------------------
function Refusal {
    if ($before -eq 0) { return 'STOPPED: the current layout cannot be read; nothing was changed.' }
    if ($before -eq 8) { return 'STOPPED: the desktop is already on the second screen only. Run with -Restore first; nothing was changed.' }
    if ($OffSeconds -lt 5 -or $OffSeconds -gt 900) { return 'STOPPED: -OffSeconds must be between 5 and 900.' }
    $null
}

function Start-Nets([int]$after) {
    Add-Rescue
    Start-Process powershell.exe -WindowStyle Hidden -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"", '-WatchdogAfter', $after)
    Log "watchdog started: restores the panel after $after s if this script hasn't"
}

# With the virtual display mechanism, the second display is switched on only for the test itself.
$useVirtual = $virtual -and $present.Count -lt 2
if ($useVirtual) {
    $refusal = Refusal
    if ($refusal) { Log $refusal; return }
} else {
    if ($present.Count -lt 2) {
        Log 'STOPPED: only one display is present. Install the virtual display driver (or plug in a monitor) first; nothing was changed.'
        return
    }
    $refusal = Refusal
    if ($refusal) {
        Log $refusal
        if ($virtual) { VirtualDisplay-Off | Out-Null }
        return
    }
}

# ---- the experiment ------------------------------------------------------------------------------------------------
$started = Get-Date
$drainBefore = @(); $drainOff = @(); $drainAfter = @()
$worstGap = 0; $frozen = 0; $networkFailures = 0; $networkChecks = 0
$panelSeenWhileOff = $false; $monitorsWhileOff = ''

# The safety nets go up before the virtual display does: a crash from then on still ends with the panel back and the
# virtual display off (watchdog now, logon task and run-once entry at the next sign-in).
if ($useVirtual) { Start-Nets ($OffSeconds + 80) }

Log 'baseline: 5 s with the panel on'
for ($i = 0; $i -lt 5; $i++) { $drainBefore += Drain; Start-Sleep -Seconds 1 }
Log "baseline network: $(Network)"

if (-not $useVirtual) { Start-Nets ($OffSeconds + 15) }

$final = 0
try {
    [PanelTopology]::KeepAwake($true)
    $result = -1
    if ($useVirtual) {
        Log 'turning the virtual display on'
        Set-VirtualDisplay $true | Out-Null
        $n = Wait-Monitors 2 20
        if ($n -lt 2) {
            Log 'STOPPED: the virtual monitor did not appear within 20 s; the panel was never turned off.'
        } else {
            Start-Sleep -Seconds 2 # Windows re-plans the layout when a monitor appears; let it settle
            $now = [PanelTopology]::Current()
            Log "virtual display on: layout is now '$(LayoutName $now)'; driving: $(ActiveMonitors)"
            if ($now -eq 8) {
                Log "Windows switched to 'second screen only' BY ITSELF when the virtual monitor appeared (its saved layout); not applied by this script"
                $result = 0
            }
        }
    }
    if ($result -ne 0 -and (-not $useVirtual -or $n -ge 2)) {
        $result = [PanelTopology]::Apply(8)
        Log "asked for 'second screen only': result $result (0 means done)"
    }
    if ($result -ne 0) {
        if (-not $useVirtual -or $n -ge 2) { Log 'STOPPED: Windows refused the layout; the panel was never turned off.' }
    } else {
        $tick = [Diagnostics.Stopwatch]::StartNew()
        $last = 0
        for ($second = 1; $tick.ElapsedMilliseconds -lt $OffSeconds * 1000; $second++) {
            [PanelTopology]::KeepAwake($true)
            $now = $tick.ElapsedMilliseconds
            $gap = $now - $last; $last = $now
            if ($gap -gt $worstGap) { $worstGap = $gap }
            # Each round takes about a second. A much longer one means this process was frozen: standby.
            if ($gap -gt 4000) { $frozen++; Log "FROZEN for $gap ms: the system very likely went to standby" }
            $drain = Drain; $drainOff += $drain
            $line = "off $second s: layout '$(LayoutName ([PanelTopology]::Current()))'"
            if ($second % 2 -eq 1) {
                $net = Network; $networkChecks++
                if ($net -notlike 'ok*') { $networkFailures++ }
                $line += "; network $net"
            }
            if ($second -eq 2 -or $second % 5 -eq 0) {
                $monitorsWhileOff = ActiveMonitors
                if ($monitorsWhileOff -match 'built-in') { $panelSeenWhileOff = $true }
                $line += "; driving: $monitorsWhileOff; brightness $(Brightness)"
            }
            if ($drain -ne $null) { $line += "; drain $drain mW" }
            Log $line
            $spent = $tick.ElapsedMilliseconds - $now
            if ($spent -lt 1000) { Start-Sleep -Milliseconds (1000 - $spent) }
        }
    }
} finally {
    $final = Restore-Panel $before
    if ($virtual) {
        # Off is the normal state; losing the only other display also brings the desktop back to the panel.
        $final = VirtualDisplay-Off
    }
    [PanelTopology]::KeepAwake($false)
    if ($final -eq 8 -or $final -eq 0) { Log 'THE PANEL IS STILL OUT OF THE DESKTOP: the safety nets stay in place; run this script with -Restore' }
    elseif ($virtual -and (VirtualDisplayState) -ne 'off') { Log 'THE VIRTUAL DISPLAY IS STILL ON: the safety nets stay in place; run this script with -Restore' }
    else { Remove-Rescue; Log 'safety nets removed' }
}

Log 'after: 5 s with the panel back'
for ($i = 0; $i -lt 5; $i++) { $drainAfter += Drain; Start-Sleep -Seconds 1 }

$standby = @()
try {
    $standby = @(Get-WinEvent -FilterHashtable @{ LogName = 'System'; ProviderName = 'Microsoft-Windows-Kernel-Power'; Id = 506, 507; StartTime = $started } -ErrorAction Stop)
} catch { }

Log '---- result'
Log "layout before '$(LayoutName $before)', after '$(LayoutName $final)'; brightness now $(Brightness)"
Log "standby records from Windows during the test: $($standby.Count) (0 means it never went to standby)"
foreach ($e in $standby) { Log ("  {0:HH:mm:ss} event {1}: {2}" -f $e.TimeCreated, $e.Id, (($e.Message -split "`n")[0]).Trim()) }
Log "longest pause of this script: $worstGap ms (about 1000 to 2500 is normal); frozen rounds: $frozen"
Log "network while off: $($networkChecks - $networkFailures) of $networkChecks checks ok"
Log "Windows was driving while off: $monitorsWhileOff; built-in panel still listed: $panelSeenWhileOff"
Log "battery drain: before $(Average $drainBefore), while off $(Average $drainOff), after $(Average $drainAfter) (rough: Windows updates this figure slowly; n/a when plugged in)"
Log 'What only you can tell: was the panel completely dark, with no glow, while it was off?'
