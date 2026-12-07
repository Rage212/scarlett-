# Experiment: can the Ally wake itself from hibernate on a timer, and what does that look like?
# Runs on the Ally (scripts/experiments/hibernate-wake-test.sh copies it over and runs it).
#
#   arm [minutes]  Allow wake timers in every power plan (the values they had are saved first) and schedule a
#                  task that wakes the device <minutes> from now (default 10). Then put the device to sleep with
#                  Hibernate set to Standard: it hibernates a minute later and should power on at the time printed.
#   result         What happened: the task's own note and Windows' power events since arming.
#   cleanup        Remove the task and put the wake timer settings back.
#   disable        Remove the task and switch wake timers off in every power plan, whatever was saved (the Ally
#                  had them off everywhere before the first test).
#   status         What is set right now. Changes nothing.
param(
    [ValidateSet('arm', 'result', 'cleanup', 'disable', 'status')][string]$Action = 'status',
    [int]$Minutes = 10
)
$ErrorActionPreference = 'Stop'

$TaskName = 'ScarlettHibernateWakeTest'
$State = Join-Path $env:LOCALAPPDATA 'ScarlettWakeTest'
$Saved = Join-Path $State 'wake-timers.json'
$Armed = Join-Path $State 'armed.txt'
$Woke = Join-Path $State 'woke.log'
# Power plan setting "Allow wake timers" (Sleep subgroup): 0 disable, 1 enable, 2 important wake timers only.
$Sleep = '238c9fa8-0aad-41ed-83f4-97be242c8f20'
$WakeTimers = 'bd3b718a-0680-4d9d-8ab2-e1d2b4ac806d'

function Get-Plans {
    powercfg /list | ForEach-Object { if ($_ -match '([0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12})') { $Matches[1] } }
}

function Get-ActivePlan {
    if ((powercfg /getactivescheme) -match '([0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12})') { $Matches[1] }
}

function Get-WakeTimers($plan) {
    $out = (powercfg /query $plan $Sleep $WakeTimers) -join "`n"
    $ac = if ($out -match 'Current AC Power Setting Index: 0x([0-9a-f]+)') { [Convert]::ToInt32($Matches[1], 16) } else { $null }
    $dc = if ($out -match 'Current DC Power Setting Index: 0x([0-9a-f]+)') { [Convert]::ToInt32($Matches[1], 16) } else { $null }
    [pscustomobject]@{ plan = $plan; ac = $ac; dc = $dc }
}

function Set-WakeTimers($plan, $ac, $dc) {
    if ($null -ne $ac) { powercfg /setacvalueindex $plan $Sleep $WakeTimers $ac | Out-Null }
    if ($null -ne $dc) { powercfg /setdcvalueindex $plan $Sleep $WakeTimers $dc | Out-Null }
}

function Show-Status {
    $active = Get-ActivePlan
    'Allow wake timers (0 off, 1 on, 2 important only):'
    foreach ($plan in Get-Plans) {
        $now = Get-WakeTimers $plan
        '  {0}{1}  plugged in {2}, on battery {3}' -f $plan, $(if ($plan -eq $active) { ' (active)' } else { '         ' }), $now.ac, $now.dc
    }
    $task = Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
    if ($task) {
        $info = $task | Get-ScheduledTaskInfo
        'Wake task: {0}, next run {1}, last run {2} (result {3})' -f $task.State, $info.NextRunTime, $info.LastRunTime, $info.LastTaskResult
    }
    else { 'Wake task: none' }
    'Saved originals: ' + $(if (Test-Path $Saved) { 'yes' } else { 'no' })
}

switch ($Action) {
    'status' { Show-Status }

    'arm' {
        if ($Minutes -lt 3) { throw 'Give it at least 3 minutes: the device needs a minute of standby and the time to hibernate first.' }
        New-Item -ItemType Directory -Force $State | Out-Null
        # The originals are only written once, so arming twice can't save the test's own values over them.
        if (-not (Test-Path $Saved)) {
            @(Get-Plans | ForEach-Object { Get-WakeTimers $_ }) | ConvertTo-Json | Set-Content -Encoding UTF8 $Saved
        }
        foreach ($plan in Get-Plans) { Set-WakeTimers $plan 1 1 }
        $active = Get-ActivePlan
        if ($active) { powercfg /setactive $active | Out-Null }

        $at = (Get-Date).AddMinutes($Minutes)
        $note = "Add-Content -Path '$Woke' -Value ('task ran ' + (Get-Date -Format o))"
        $taskAction = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument "-NoProfile -WindowStyle Hidden -Command `"$note`""
        $trigger = New-ScheduledTaskTrigger -Once -At $at
        $settings = New-ScheduledTaskSettingsSet -WakeToRun -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable
        Register-ScheduledTask -TaskName $TaskName -Action $taskAction -Trigger $trigger -Settings $settings -Force | Out-Null
        Remove-Item $Woke -ErrorAction SilentlyContinue
        (Get-Date -Format o) | Set-Content -Encoding UTF8 $Armed

        Show-Status
        ''
        'Wake timers Windows has armed:'
        try { powercfg /waketimers } catch { '  (not readable from this session)' }
        ''
        'ARMED. The device should power itself on at {0:HH:mm:ss}. Put it to sleep now.' -f $at
    }

    'result' {
        if (Test-Path $Armed) {
            $since = [datetime](Get-Content $Armed -Raw).Trim()
            'Armed at {0:HH:mm:ss}' -f $since
        }
        else {
            $since = (Get-Date).AddHours(-2)
            'NOT ARMED: the test has not been started (run "arm" first). Power events of the last two hours, for reference:'
        }
        'Task note: ' + $(if (Test-Path $Woke) { (Get-Content $Woke) -join '; ' } else { 'none (the task has not run)' })
        ''
        Get-WinEvent -FilterHashtable @{ LogName = 'System'; StartTime = $since } -ErrorAction SilentlyContinue |
            Where-Object {
                ($_.ProviderName -eq 'Microsoft-Windows-Kernel-Power' -and $_.Id -in 42, 107, 506, 507) -or
                ($_.ProviderName -eq 'Microsoft-Windows-Kernel-Boot' -and $_.Id -in 16, 27) -or
                ($_.ProviderName -eq 'Microsoft-Windows-Power-Troubleshooter')
            } | Sort-Object TimeCreated | ForEach-Object {
                $text = (($_.Message -split "`r?`n") | Where-Object { $_.Trim() } | Select-Object -First 8) -join ' | '
                '{0:HH:mm:ss} {1} {2}: {3}' -f $_.TimeCreated, ($_.ProviderName -replace 'Microsoft-Windows-', ''), $_.Id, $text
            }
    }

    'cleanup' {
        Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false -ErrorAction SilentlyContinue
        if (Test-Path $Saved) {
            $plans = @(Get-Plans)
            # Into a variable first: Windows PowerShell hands a JSON array down the pipeline as one object, and
            # looping over that restored nothing.
            $originals = Get-Content $Saved -Raw | ConvertFrom-Json
            $restored = 0
            foreach ($original in $originals) {
                if ($plans -contains $original.plan) { Set-WakeTimers $original.plan $original.ac $original.dc; $restored++ }
            }
            $active = Get-ActivePlan
            if ($active) { powercfg /setactive $active | Out-Null }
            if ($restored -gt 0) { Remove-Item $Saved } else { 'Nothing was restored; the saved values are kept.' }
        }
        else { 'No saved values to restore. Use "disable" to switch wake timers off in every plan.' }
        Remove-Item $Armed, $Woke -ErrorAction SilentlyContinue
        Show-Status
    }

    'disable' {
        Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false -ErrorAction SilentlyContinue
        foreach ($plan in Get-Plans) { Set-WakeTimers $plan 0 0 }
        $active = Get-ActivePlan
        if ($active) { powercfg /setactive $active | Out-Null }
        Remove-Item $Saved, $Armed, $Woke -ErrorAction SilentlyContinue
        Show-Status
    }
}
