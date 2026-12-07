# Removes the Virtual Display Driver set up for panel-off-test.ps1, and everything that came with it:
#   the Root\MttVDD device(s), the MttVDD driver package in the driver store, the scheduled tasks
#   ScarlettVirtualDisplayOn / ScarlettVirtualDisplayOff, C:\VirtualDisplayDriver, %USERPROFILE%\vdd-download, the
#   driver's registry key HKLM\SOFTWARE\MikeTheTech\VirtualDisplayDriver (if it exists), the install helper
#   %USERPROFILE%\power-probe\vdd-node.ps1, and the SignPath Foundation
#   certificate in LocalMachine\TrustedPublisher (by its thumbprint only).
# Run it from an elevated PowerShell in the signed-in desktop session (not plain SSH): if the virtual display is on,
# the desktop has to be put back on the built-in panel first, because Windows vetoes removing the display the desktop
# is on (the device then needs a reboot). It prints what it removed. It does not reboot.
param([switch]$KeepCertificate)

$ErrorActionPreference = 'Continue'
$hardwareId = 'Root\MttVDD'
$tasks = @('ScarlettVirtualDisplayOn', 'ScarlettVirtualDisplayOff')
$thumbprint = '3CF8CF26D8BA266C3A483AB7D26D4A818E317D76' # CN=SignPath Foundation, the signer of MttVDD.cat 26.12.3
$folders = @('C:\VirtualDisplayDriver', (Join-Path $env:USERPROFILE 'vdd-download'))
$files = @((Join-Path $env:USERPROFILE 'power-probe\vdd-node.ps1')) # one-off install helper
$registryKey = 'HKLM:\SOFTWARE\MikeTheTech\VirtualDisplayDriver'

$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $admin) { Write-Host 'STOPPED: run this from an elevated PowerShell; nothing was removed.'; return }

function Say([string]$text) { Write-Host $text }

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class UninstallLayout
{
    [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint numPaths, IntPtr paths, ref uint numModes, IntPtr modes, out uint topology);
    [DllImport("user32.dll")] static extern int SetDisplayConfig(uint numPaths, IntPtr paths, uint numModes, IntPtr modes, uint flags);
    // 1 built-in only, 2 duplicate, 4 extend, 8 second screen only; 0 when it can't be read (e.g. no desktop session).
    public static uint Current()
    {
        uint paths, modes;
        if (GetDisplayConfigBufferSizes(4, out paths, out modes) != 0) return 0;
        IntPtr p = Marshal.AllocHGlobal((int)Math.Max(1u, paths) * 72), m = Marshal.AllocHGlobal((int)Math.Max(1u, modes) * 64);
        try { uint topology; return QueryDisplayConfig(4, ref paths, p, ref modes, m, out topology) == 0 ? topology : 0; }
        finally { Marshal.FreeHGlobal(p); Marshal.FreeHGlobal(m); }
    }
    public static int Apply(uint topology) { return SetDisplayConfig(0, IntPtr.Zero, 0, IntPtr.Zero, topology | 0x80); }
}
'@

# 0. If the virtual display is running, the desktop must be on the built-in panel only before anything is removed.
$running = @(Get-PnpDevice -Class Display -ErrorAction SilentlyContinue | Where-Object { $_.HardwareID -contains $hardwareId -and $_.Status -eq 'OK' })
if ($running.Count -gt 0) {
    $layout = [UninstallLayout]::Current()
    if ($layout -ne 1) {
        $result = [UninstallLayout]::Apply(1)
        Start-Sleep -Milliseconds 1000
        $layout = [UninstallLayout]::Current()
        Say "the virtual display is on; asked for 'built-in panel only' (result $result), layout now $layout"
    }
    if ($layout -ne 1) {
        Say 'STOPPED: the virtual display is on and the desktop is not on the built-in panel only (or this is not the desktop session). Run panel-off-test.ps1 -Restore in the desktop session first; nothing was removed.'
        return
    }
}

# 1. Tasks first, so nothing turns the device back on while it is being removed.
foreach ($name in $tasks) {
    if (Get-ScheduledTask -TaskName $name -ErrorAction SilentlyContinue) {
        Unregister-ScheduledTask -TaskName $name -Confirm:$false
        Say "removed scheduled task $name"
    } else { Say "scheduled task ${name}: not there" }
}

# 2. The device(s), disabled first (the desktop is on the built-in panel by now, so Windows has no reason to veto it).
$devices = @(Get-PnpDevice -Class Display -ErrorAction SilentlyContinue | Where-Object { $_.HardwareID -contains $hardwareId })
if ($devices.Count -eq 0) { Say "device ${hardwareId}: not there" }
foreach ($d in $devices) {
    if ($d.Status -eq 'OK') { pnputil /disable-device "$($d.InstanceId)" | Out-Null }
    $out = pnputil /remove-device "$($d.InstanceId)" 2>&1 | Out-String
    if ($LASTEXITCODE -eq 0) { Say "removed device $($d.InstanceId)" }
    else { Say "device $($d.InstanceId) NOT removed (pnputil exit $LASTEXITCODE): $($out.Trim())" }
}

# 3. The driver package(s): every oemNN.inf in the driver store whose original name is MttVDD.inf.
$packages = @(Get-WindowsDriver -Online -ErrorAction SilentlyContinue | Where-Object { (Split-Path $_.OriginalFileName -Leaf) -ieq 'MttVDD.inf' })
if ($packages.Count -eq 0) { Say 'driver package MttVDD.inf: not in the driver store' }
foreach ($p in $packages) {
    $out = pnputil /delete-driver $p.Driver /uninstall 2>&1 | Out-String
    if ($LASTEXITCODE -eq 0) { Say "removed driver package $($p.Driver) ($($p.OriginalFileName), version $($p.Version))" }
    else { Say "driver package $($p.Driver) NOT removed (pnputil exit $LASTEXITCODE): $($out.Trim())" }
}

# 4. Files and the driver's own registry key.
foreach ($f in $folders) {
    if (Test-Path $f) {
        Remove-Item $f -Recurse -Force
        if (Test-Path $f) { Say "folder $f NOT fully removed" } else { Say "removed folder $f" }
    } else { Say "folder ${f}: not there" }
}
foreach ($f in $files) {
    if (Test-Path $f) { Remove-Item $f -Force; Say "removed file $f" } else { Say "file ${f}: not there" }
}
if (Test-Path $registryKey) { Remove-Item $registryKey -Recurse -Force; Say "removed registry key $registryKey" }
else { Say "registry key ${registryKey}: not there" }

# 5. The trusted-publisher certificate, by thumbprint only.
if ($KeepCertificate) { Say 'certificate: kept (-KeepCertificate)' }
else {
    $path = "Cert:\LocalMachine\TrustedPublisher\$thumbprint"
    if (Test-Path $path) {
        $subject = (Get-Item $path).Subject
        Remove-Item $path
        if (Test-Path $path) { Say "certificate $thumbprint NOT removed" } else { Say "removed certificate $thumbprint ($subject) from LocalMachine\TrustedPublisher" }
    } else { Say "certificate ${thumbprint}: not in LocalMachine\TrustedPublisher" }
}

Say "monitors present now: $((@(Get-PnpDevice -Class Monitor -PresentOnly -ErrorAction SilentlyContinue) | ForEach-Object { $_.FriendlyName }) -join ', ')"
