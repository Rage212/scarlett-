# Turns the Virtual Display Driver device (hardware id Root\MttVDD) on or off. Run by the scheduled tasks
# ScarlettVirtualDisplayOn / ScarlettVirtualDisplayOff (elevated, in the signed-in user's desktop session), so that
# panel-off-test.ps1 can switch it without a UAC prompt. Installed copy: C:\VirtualDisplayDriver\control\.
#
#   -On   enables the device, then marks it "disabled at the next start" again (CONFIGFLAG_DISABLED). The running
#         device is not affected by that flag, but a reboot (or crash) while it is on brings Windows back with the
#         device disabled, before anyone signs in: off is the state after every boot. After a boot the root enumerator
#         does not even create the device node for it (pnputil lists it as Disconnected), so turning it on means
#         clearing the flag and rescanning the root enumerator (HTREE\ROOT\0) instead of pnputil /enable-device.
#   -Off  first makes sure the desktop is on the built-in panel only (applies it if needed), and refuses to disable the
#         device if it is not: disabling the display the desktop is on gets vetoed by Windows (dwm), and the device
#         then needs a reboot before it can be changed again.
# Log: C:\VirtualDisplayDriver\control\switch.log
param([switch]$On, [switch]$Off)

$hardwareId = 'Root\MttVDD'
$logFile = Join-Path $PSScriptRoot 'switch.log'

function Log([string]$text) {
    $line = '{0:yyyy-MM-dd HH:mm:ss.fff}  {1}' -f (Get-Date), $text
    Add-Content -Path $logFile -Value $line -ErrorAction SilentlyContinue
    Write-Host $line
}

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

public static class VddSwitch
{
    [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint numPaths, IntPtr paths, ref uint numModes, IntPtr modes, out uint topology);
    [DllImport("user32.dll")] static extern int SetDisplayConfig(uint numPaths, IntPtr paths, uint numModes, IntPtr modes, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    struct SP_DEVINFO_DATA { public uint cbSize; public Guid ClassGuid; public uint DevInst; public IntPtr Reserved; }
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr SetupDiGetClassDevsW(ref Guid cls, string enumerator, IntPtr hwnd, uint flags);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool SetupDiOpenDeviceInfoW(IntPtr set, string id, IntPtr hwnd, uint flags, ref SP_DEVINFO_DATA data);
    [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiGetDeviceRegistryPropertyW(IntPtr set, ref SP_DEVINFO_DATA data, uint prop, out uint type, byte[] buffer, uint size, out uint needed);
    [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiSetDeviceRegistryPropertyW(IntPtr set, ref SP_DEVINFO_DATA data, uint prop, byte[] buffer, uint size);
    [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

    // 1 built-in only, 2 duplicate, 4 extend, 8 second screen only; 0 when it can't be read.
    public static uint Current()
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            uint paths, modes;
            if (GetDisplayConfigBufferSizes(4, out paths, out modes) != 0) return 0;
            IntPtr p = Marshal.AllocHGlobal((int)Math.Max(1u, paths) * 72), m = Marshal.AllocHGlobal((int)Math.Max(1u, modes) * 64);
            try
            {
                uint topology;
                int error = QueryDisplayConfig(4, ref paths, p, ref modes, m, out topology);
                if (error == 0) return topology;
                if (error != 122) return 0;
            }
            finally { Marshal.FreeHGlobal(p); Marshal.FreeHGlobal(m); }
        }
        return 0;
    }

    public static int Apply(uint topology) { return SetDisplayConfig(0, IntPtr.Zero, 0, IntPtr.Zero, topology | 0x80); }

    // Sets or clears CONFIGFLAG_DISABLED (1) in the device's ConfigFlags: read when the device next starts, e.g. at boot.
    public static string SetDisabledFlag(string instanceId, bool disabled)
    {
        Guid display = new Guid("4D36E968-E325-11CE-BFC1-08002BE10318");
        IntPtr set = SetupDiGetClassDevsW(ref display, null, IntPtr.Zero, 0);
        if (set == new IntPtr(-1)) return "failed: SetupDiGetClassDevs " + Marshal.GetLastWin32Error();
        try
        {
            SP_DEVINFO_DATA d = new SP_DEVINFO_DATA();
            d.cbSize = (uint)Marshal.SizeOf(typeof(SP_DEVINFO_DATA));
            if (!SetupDiOpenDeviceInfoW(set, instanceId, IntPtr.Zero, 0, ref d)) return "failed: SetupDiOpenDeviceInfo " + Marshal.GetLastWin32Error();
            byte[] buffer = new byte[4]; uint type, needed, flags = 0;
            if (SetupDiGetDeviceRegistryPropertyW(set, ref d, 0x0A, out type, buffer, 4, out needed)) flags = BitConverter.ToUInt32(buffer, 0);
            if (disabled) flags |= 1; else flags &= ~1u;
            if (!SetupDiSetDeviceRegistryPropertyW(set, ref d, 0x0A, BitConverter.GetBytes(flags), 4)) return "failed: set ConfigFlags " + Marshal.GetLastWin32Error();
            return "ConfigFlags now 0x" + flags.ToString("X");
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
    }
}
'@

function Device { @(Get-PnpDevice -Class Display -ErrorAction SilentlyContinue | Where-Object { $_.HardwareID -contains $hardwareId }) | Select-Object -First 1 }
function DeviceState($d) { if (-not $d) { 'missing' } elseif ([int]$d.ConfigManagerErrorCode -eq 22) { 'off' } elseif ($d.Status -eq 'OK') { 'on' } else { "problem $([int]$d.ConfigManagerErrorCode)" } }

$device = Device
if (-not $device) { Log "no $hardwareId device; nothing to do"; exit 2 }
$id = $device.InstanceId
$state = DeviceState $device

function WaitState([string]$wanted, [int]$ms) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    do { $now = DeviceState (Device); if ($now -eq $wanted) { break }; Start-Sleep -Milliseconds 250 } while ($sw.ElapsedMilliseconds -lt $ms)
    $now
}

if ($On) {
    if ($state -ne 'on') {
        Log "on: cleared the disabled flag: $([VddSwitch]::SetDisabledFlag($id, $false))"
        $out = (pnputil /enable-device "$id" 2>&1 | Out-String).Trim() -replace '\s+', ' '
        Log "on: pnputil /enable-device exit $LASTEXITCODE ($out)"
        if ($LASTEXITCODE -ne 0) {
            # No device node since boot: let the root enumerator create it now that the flag is clear.
            $out = (pnputil /scan-devices /instanceid 'HTREE\ROOT\0' 2>&1 | Out-String).Trim() -replace '\s+', ' '
            Log "on: pnputil /scan-devices of the root enumerator exit $LASTEXITCODE ($out)"
        }
        Log "on: device is $(WaitState 'on' 10000)"
    } else { Log 'on: already on' }
    Log "on: marked disabled at the next start: $([VddSwitch]::SetDisabledFlag($id, $true))"
    Log "on: device is now $(DeviceState (Device)); layout $([VddSwitch]::Current())"
    exit 0
}

if ($Off) {
    if ($state -eq 'off') { Log 'off: already off'; exit 0 }
    $layout = [VddSwitch]::Current()
    if ($layout -ne 1) {
        $result = [VddSwitch]::Apply(1)
        Start-Sleep -Milliseconds 1000
        $layout = [VddSwitch]::Current()
        Log "off: layout was not 'built-in panel only'; applied it (result $result), layout now $layout"
    }
    if ($layout -ne 1) {
        Log "off: REFUSED: the layout is $layout, not 1 (built-in panel only); disabling now could be vetoed by Windows and need a reboot"
        exit 3
    }
    $out = (pnputil /disable-device "$id" 2>&1 | Out-String).Trim() -replace '\s+', ' '
    Log "off: pnputil /disable-device exit $LASTEXITCODE ($out)"
    Log "off: device is now $(WaitState 'off' 10000); layout $([VddSwitch]::Current())"
    exit 0
}

Log 'usage: virtual-display-switch.ps1 -On | -Off'
exit 1
