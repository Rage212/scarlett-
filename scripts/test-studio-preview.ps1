param([Parameter(Mandatory)][string]$Zip, [Parameter(Mandatory)][string]$Installer, [string]$Screenshots)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true') { throw 'This smoke script is for a disposable Windows Actions runner.' }
$unlock = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock'
$prior = (Get-ItemProperty -LiteralPath $unlock -Name AllowDevelopmentWithoutDevLicense -ErrorAction SilentlyContinue).AllowDevelopmentWithoutDevLicense
function Invoke-Smoke {
    $root = Join-Path $env:RUNNER_TEMP 'ScarlettStudioPreview'
    Expand-Archive -LiteralPath $Zip -DestinationPath $root
    Import-Certificate -FilePath (Join-Path $root 'Scarlett.cer') -CertStoreLocation Cert:\LocalMachine\TrustedPeople | Out-Null
    $setup = Start-Process -FilePath $Installer -ArgumentList '--update' -PassThru
    try {
        $timer = [Diagnostics.Stopwatch]::StartNew()
        do {
            $setup.Refresh()
            if ($setup.HasExited) { throw 'Studio installer exited before registering both packages.' }
            $app = Get-AppxPackage -Name Rage212.ScarlettStudio
            $widget = Get-AppxPackage -Name Rage212.ScarlettStudioWidget
            if ($app -and $widget) { break }
            Start-Sleep -Milliseconds 500
        } while ($timer.Elapsed.TotalSeconds -lt 120)
        if (!$app -or !$widget) { throw 'Studio installer did not register both preview packages.' }
        Write-Host '::notice::Signed Studio Setup installed both preview packages.'
    }
    catch {
        $log = Join-Path $env:TEMP 'ScarlettStudioPreviewSetup.log'
        if (Test-Path $log) {
            Get-Content $log -Tail 10 | ForEach-Object { Write-Host "::warning::$_" }
        }
        throw
    }
    finally {
        if (!$setup.HasExited) { $setup.Kill() }
        $setup.Dispose()
    }
    $data = Join-Path $env:LOCALAPPDATA "Packages\$($app.PackageFamilyName)\LocalState"
    New-Item $data -ItemType Directory -Force | Out-Null
    $profile = Join-Path $data 'appearance-studio.json'
    $signal = [Threading.EventWaitHandle]::new($false, [Threading.EventResetMode]::ManualReset, 'Local\ScarlettStudioPreview.Shown')
    function Save-PreviewScreenshot([string]$name) {
        if (!$Screenshots -or !$name) { return }
        try {
            Add-Type -AssemblyName System.Windows.Forms, System.Drawing
            if (-not ('StudioScreenshot.Native' -as [type])) {
                Add-Type -Name Native -Namespace StudioScreenshot -MemberDefinition @'
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
'@
            }
            $active = [StudioScreenshot.Native]::GetForegroundWindow()
            [uint32]$windowProcess = 0
            [StudioScreenshot.Native]::GetWindowThreadProcessId($active, [ref]$windowProcess) | Out-Null
            if (!$windowProcess) { return }
            $process = Get-Process -Id $windowProcess -ErrorAction SilentlyContinue
            if (!$process -or $process.Path -notlike "$($app.InstallLocation)\*") { return }
            $screen = [System.Windows.Forms.Screen]::FromHandle($active).Bounds
            New-Item $Screenshots -ItemType Directory -Force | Out-Null
            $image = [System.Drawing.Bitmap]::new($screen.Width, $screen.Height)
            try {
                $graphics = [System.Drawing.Graphics]::FromImage($image)
                try { $graphics.CopyFromScreen($screen.Location, [System.Drawing.Point]::Empty, $screen.Size) }
                finally { $graphics.Dispose() }
                $image.Save((Join-Path $Screenshots "$name.png"), [System.Drawing.Imaging.ImageFormat]::Png)
            }
            finally { $image.Dispose() }
        }
        catch { Write-Host "::notice::No screenshot available from the hosted desktop." }
    }

    function Check-Launch([string]$label, [string]$screenshot) {
        $null = $signal.Reset()
        Start-Process explorer.exe -ArgumentList "scarlett-studio://home"
        if (!$signal.WaitOne(45000)) {
            $log = Join-Path $env:LOCALAPPDATA "Packages\$($app.PackageFamilyName)\LocalCache\Local\Scarlett\LaunchTrace.log"
            if (Test-Path $log) { Get-Content $log -Tail 30 | Write-Host }
            throw "Scarlett did not signal a visible shell with $label."
        }
        Write-Host "::notice::Scarlett opened its shell with $label."
        if ($screenshot) { Save-PreviewScreenshot $screenshot }
        Get-Process Scarlett -ErrorAction SilentlyContinue |
            Where-Object { $_.Path -like "$($app.InstallLocation)\*" } | ForEach-Object {
                Stop-Process -Id $_.Id -Force
                Wait-Process -Id $_.Id -Timeout 10 -ErrorAction SilentlyContinue
            }
    }
    try {
        Check-Launch 'fresh settings'
        '{"OnboardingCompleted":true}' | Set-Content (Join-Path $data 'scarlett-settings.json') -Encoding ascii
        '{"version":1,"active":{"name":"Smoke","background":0,"surface":1381653,"accent":11528191,"focus":16777215},"profiles":[]}' |
            Set-Content $profile -Encoding ascii
        Check-Launch 'a saved custom profile' 'home-custom'
        'corrupt JSON' | Set-Content $profile -Encoding ascii
        Check-Launch 'a corrupt profile' 'home-recovery'
    } finally { $signal.Dispose() }
}

try {
    New-Item $unlock -Force | Out-Null
    New-ItemProperty $unlock -Name AllowDevelopmentWithoutDevLicense -Value 1 -PropertyType DWord -Force | Out-Null
    Invoke-Smoke
} finally {
    if ($null -eq $prior) { Remove-ItemProperty $unlock -Name AllowDevelopmentWithoutDevLicense -ErrorAction SilentlyContinue }
    else { Set-ItemProperty $unlock -Name AllowDevelopmentWithoutDevLicense -Value $prior }
}
