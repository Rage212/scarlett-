using System.Linq;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// The PowerShell that <see cref="LegionSpace"/> runs as administrator: the handoff itself, and the helper it
    /// installs. Kept apart from the code that runs them so the scripts can be checked without a Legion Go.
    /// </summary>
    internal static class LegionScripts
    {
        // Legion Space's background pieces, as Handheld Companion's LegionSpaceWatcher lists them.
        internal static readonly string[] Services = { "DAService" };
        internal static readonly string[] Processes = { "LegionSpace", "LSDaemon", "LegionGoQuickSettings" };

        internal const string HelperTask = "ScarlettLegionPower";
        internal const string RequestFile = "legion-power-request.txt";
        internal const string ResultKey = @"SOFTWARE\Scarlett", ResultValue = "LegionPowerResult";

        /// <summary>
        /// The helper: reads one request, checks it strictly, makes the firmware calls, records the outcome.
        /// The firmware calls are Handheld Companion's: Custom mode first, then the four limits.
        /// </summary>
        internal static string HelperScript(string requestPath, int minWatts, int maxWatts)
        {
            string limits = string.Join(",", LenovoFirmware.PowerLimits.Select(id => "0x" + id.ToString("X8")));
            return $$"""
                $ErrorActionPreference = 'Stop'
                $id = '0'
                $out = 'error no request'
                try {
                    $parts = @((Get-Content -LiteralPath '{{Quote(requestPath)}}' -TotalCount 1).Trim() -split ' ')
                    if ($parts.Count -ne 3 -or $parts[0] -notmatch '^\d{1,9}$') { throw 'bad request' }
                    $id = $parts[0]
                    $zone = Get-WmiObject -Namespace root\WMI -Class LENOVO_GAMEZONE_DATA | Select-Object -First 1
                    if (-not $zone) { throw 'LENOVO_GAMEZONE_DATA not found' }
                    if ($parts[1] -eq 'watts' -and $parts[2] -match '^\d{1,2}$') {
                        $watts = [Math]::Min({{maxWatts}}, [Math]::Max({{minWatts}}, [int]$parts[2]))
                        $other = Get-WmiObject -Namespace root\WMI -Class LENOVO_OTHER_METHOD | Select-Object -First 1
                        if (-not $other) { throw 'LENOVO_OTHER_METHOD not found' }
                        $before = $zone.GetSmartFanMode().Data
                        if ($before -ne {{LenovoFirmware.ModeCustom}}) { $zone.SetSmartFanMode([uint32]{{LenovoFirmware.ModeCustom}}) | Out-Null }
                        foreach ($limit in @({{limits}})) { $other.SetFeatureValue([uint32]$limit, [uint32]$watts) | Out-Null }
                        $read = $other.GetFeatureValue([uint32]0x{{LenovoFirmware.SustainedLimit:X8}}).value
                        $out = "ok watts $watts, mode was $before, sustained limit reads $read"
                    } elseif ($parts[1] -eq 'mode' -and $parts[2] -match '^[123]$') {
                        $zone.SetSmartFanMode([uint32]$parts[2]) | Out-Null
                        $out = "ok mode $($parts[2])"
                    } else { throw 'bad request' }
                } catch { $out = "error $($_.Exception.Message)" }
                if (-not (Test-Path 'HKLM:\{{ResultKey}}')) { New-Item 'HKLM:\{{ResultKey}}' -Force | Out-Null }
                Set-ItemProperty 'HKLM:\{{ResultKey}}' {{ResultValue}} "$id $out"
                """;
        }

        /// <param name="enabled">True hands power back to Legion Space; false switches it off and installs the helper.</param>
        /// <param name="user">The signed-in user (DOMAIN\name): the helper task runs as them, elevated.</param>
        /// <param name="helperPath">Where the helper script is kept: a folder only administrators can write to.</param>
        /// <param name="slotScript">Puts Scarlett's widget in Game Bar's device slot, or what was there before back.</param>
        /// <remarks>
        /// Legion Space's services are switched with <see cref="ServiceScripts"/>, which never waits on their cooperation
        /// (as for Armoury Crate); its programs are ended with them when switching off.
        /// </remarks>
        internal static string ChangeScript(bool enabled, string user, string helperPath, string helperScript, string slotScript)
        {
            return $$"""
                $ErrorActionPreference = 'Stop'
                {{ServiceScripts.Setup(Services, Processes)}}
                $enable = {{(enabled ? "$true" : "$false")}}
                $helper = '{{Quote(helperPath)}}'
                try {
                    if ($enable) {
                        {{ServiceScripts.Start("Legion Space did not start")}}
                    } else {
                        {{ServiceScripts.Stop}}
                    }
                    if ($enable) {
                        Unregister-ScheduledTask -TaskName '{{HelperTask}}' -Confirm:$false -ErrorAction SilentlyContinue
                        Remove-Item -LiteralPath $helper -Force -ErrorAction SilentlyContinue
                        # Leave Custom mode, so the firmware's own limits apply again until Legion Space sets its mode.
                        try { (Get-WmiObject -Namespace root\WMI -Class LENOVO_GAMEZONE_DATA | Select-Object -First 1).SetSmartFanMode([uint32]{{LenovoFirmware.ModeBalanced}}) | Out-Null } catch { }
                    } else {
                        New-Item -ItemType Directory -Force (Split-Path $helper) | Out-Null
                        Set-Content -LiteralPath $helper -Encoding UTF8 -Value @'
                {{helperScript}}
                '@
                        # conhost --headless: no console window flashes over the game each time the helper runs.
                        $action = New-ScheduledTaskAction -Execute 'conhost.exe' -Argument "--headless powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File `"$helper`""
                        $principal = New-ScheduledTaskPrincipal -UserId '{{Quote(user)}}' -LogonType Interactive -RunLevel Highest
                        $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -MultipleInstances Queue -ExecutionTimeLimit (New-TimeSpan -Minutes 2)
                        Register-ScheduledTask -TaskName '{{HelperTask}}' -Action $action -Principal $principal -Settings $settings -Force | Out-Null
                    }
                } catch {
                    {{ServiceScripts.Rollback}}
                    exit 1
                }
                # The Game Bar slot is a nicety: not every Legion has the setting, and it can't undo the handoff.
                try { {{slotScript}} } catch { }
                Get-Process -Name GameBar -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
                exit 0
                """;
        }

        /// <summary>A value inside a single-quoted PowerShell string.</summary>
        private static string Quote(string value) => value.Replace("'", "''");
    }
}
