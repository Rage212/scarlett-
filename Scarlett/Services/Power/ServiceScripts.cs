using System.Linq;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// The PowerShell pieces both handoff scripts (<see cref="ArmouryCrateScripts"/>, <see cref="LegionScripts"/>) switch the
    /// maker's services with, shared so the two can't drift apart.
    ///
    /// Nothing in them waits on the services' cooperation. A service can leave a stop request unanswered: the Service
    /// Control Manager then waits its full 90 s timeout, and Stop-Service waits with it even with -NoWait (seen on an
    /// Ally: three minutes on "Turning Armoury Crate off"). Start-Service likewise waits for as long as a service says it
    /// is starting. So requests go out through sc.exe in its own process, not waited for, every wait has a deadline,
    /// and what doesn't stop in time is ended.
    /// </summary>
    internal static class ServiceScripts
    {
        /// <summary>Seconds the services get to stop by themselves before they are ended, all of them together.</summary>
        internal const int StopGraceSeconds = 5;
        /// <summary>Seconds to see ended processes gone. Past it the handoff goes on: they are on their way out.</summary>
        internal const int EndSeconds = 5;
        /// <summary>Seconds the services get to be running again when the maker's software gets the device back.</summary>
        internal const int StartSeconds = 15;

        /// <summary>
        /// Reads the services as they are (for the rollback) and defines the helpers: Send-Control, Wait-Until,
        /// Services-Not and Leftovers (<paramref name="processes"/> and the services' own processes that still run).
        /// Goes after $ErrorActionPreference, before the try.
        /// </summary>
        internal static string Setup(string[] services, string[] processes)
        {
            var names = string.Join(",", services.Select(s => $"'{s}'"));
            var programs = string.Join(",", processes.Select(p => $"'{p}'"));
            return $$"""
                $sc = Join-Path $env:SystemRoot 'System32\sc.exe'
                $services = @(Get-Service -Name @({{names}}) -ErrorAction SilentlyContinue)
                $before = @($services | ForEach-Object {
                    [pscustomobject]@{ Name = $_.Name; Startup = $_.StartType; WasRunning = $_.Status -eq 'Running' }
                })
                $serviceProcesses = @()

                # A start or stop request, sent by sc.exe in its own process and not waited for.
                function Send-Control($verb, $name) {
                    Start-Process -FilePath $sc -ArgumentList $verb, $name -WindowStyle Hidden -ErrorAction SilentlyContinue
                }
                # Wait until $done says so or the time is up, and say which.
                function Wait-Until([scriptblock]$done, [int]$seconds) {
                    $deadline = [DateTime]::UtcNow.AddSeconds($seconds)
                    while (-not (& $done) -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 250 }
                    & $done
                }
                function Services-Not($status) {
                    foreach ($service in $services) {
                        try { $service.Refresh(); if ($service.Status -ne $status) { $service } } catch { }
                    }
                }
                # The maker's programs that still run, the services' own processes included (matched by id and name,
                # so a new program that got a recorded id is left alone).
                function Leftovers {
                    Get-Process -Name @({{programs}}) -ErrorAction SilentlyContinue
                    foreach ($recorded in $serviceProcesses) {
                        $now = Get-Process -Id $recorded.Id -ErrorAction SilentlyContinue
                        if ($now -and $now.ProcessName -eq $recorded.Name) { $now }
                    }
                }
                """;
        }

        /// <summary>Services set to start and started; throws <paramref name="failure"/> (into the rollback) when they aren't running in time.</summary>
        internal static string Start(string failure) => $$"""
            foreach ($service in $services) { Set-Service -Name $service.Name -StartupType Automatic }
            foreach ($service in $services) { Send-Control 'start' $service.Name }
            if (-not (Wait-Until { @(Services-Not 'Running').Count -eq 0 } {{StartSeconds}})) { throw '{{failure.Replace("'", "''")}}' }
            """;

        /// <summary>
        /// Services disabled and stopped, and the maker's programs ended, within <see cref="StopGraceSeconds"/> plus
        /// <see cref="EndSeconds"/> whatever the services do. Never fails the handoff for a service that is slow to say so.
        /// </summary>
        internal static string Stop => $$"""
            # The services' processes, read before anything changes: ending one is what stops a service
            # that doesn't answer. A shared host (svchost) is never one of them.
            $serviceProcesses = @(foreach ($service in $services) {
                $id = (Get-CimInstance Win32_Service -Filter "Name='$($service.Name)'" -ErrorAction SilentlyContinue).ProcessId
                if ($id) {
                    $process = Get-Process -Id $id -ErrorAction SilentlyContinue
                    if ($process -and $process.ProcessName -ne 'svchost') { [pscustomobject]@{ Id = $process.Id; Name = $process.ProcessName } }
                }
            })
            # Disable first so the services can't restart while they're being stopped.
            foreach ($service in $services) { Set-Service -Name $service.Name -StartupType Disabled }
            foreach ($service in $services) { Send-Control 'stop' $service.Name }
            $null = Wait-Until { @(Services-Not 'Stopped').Count -eq 0 } {{StopGraceSeconds}}
            # Whatever is left is ended. A service whose process is gone is stopped, whatever its status
            # says a moment longer, so that is not waited for.
            @(Leftovers) | Stop-Process -Force -ErrorAction SilentlyContinue
            $null = Wait-Until { @(Leftovers).Count -eq 0 } {{EndSeconds}}
            """;

        /// <summary>The services put back as they were, by request only: it can't hang on a service that doesn't answer.</summary>
        internal const string Rollback = """
            foreach ($service in $before) {
                try {
                    Set-Service -Name $service.Name -StartupType $service.Startup
                    Send-Control $(if ($service.WasRunning) { 'start' } else { 'stop' }) $service.Name
                } catch { }
            }
            """;
    }
}
