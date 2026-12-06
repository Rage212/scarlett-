# Runs only on a disposable Windows CI runner. Does not change a player's installation.
param([Parameter(Mandatory = $true)][string]$Installer)
$ErrorActionPreference = 'Stop'
$family = 'Rage212.Scarlett_mt2c4tj1hzty2'
$root = Join-Path $env:RUNNER_TEMP 'scarlett-update-test'
New-Item -Path $root -ItemType Directory -Force | Out-Null
$Installer = (Resolve-Path -LiteralPath $Installer).Path
$baseline = Join-Path $root 'baseline.exe'
$baselineVersion = [version]'0.2.1.0'
$lock = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock'
$developerMode = (Get-ItemProperty -LiteralPath $lock -Name AllowDevelopmentWithoutDevLicense -ErrorAction SilentlyContinue).AllowDevelopmentWithoutDevLicense

function Wait-Until([int]$Seconds, [scriptblock]$Condition) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while ($clock.Elapsed.TotalSeconds -lt $Seconds) {
        if (& $Condition) { return $true }
        Start-Sleep -Milliseconds 250
    }
    return $false
}

function Expand-Installer([string]$Exe, [string]$Folder) {
    # Both installers have the same .NET assembly name. Extract in a fresh process to avoid binding to the wrong one.
    $extract = Join-Path $root 'extract.ps1'
    @'
param([string]$Exe, [string]$Folder)
$ErrorActionPreference = 'Stop'
$assembly = [Reflection.Assembly]::LoadFile($Exe)
$payload = $assembly.GetManifestResourceStream('payload.zip')
if (-not $payload) { throw 'Missing installer payload.' }
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipArchive]::new($payload)
try { [IO.Compression.ZipFileExtensions]::ExtractToDirectory($archive, $Folder) }
finally { $archive.Dispose() }
'@ | Set-Content -LiteralPath $extract -Encoding UTF8
    powershell -NoProfile -ExecutionPolicy Bypass -File $extract -Exe $Exe -Folder $Folder
    if ($LASTEXITCODE -ne 0) { throw 'The installer payload could not be read.' }
}

$window = Start-Process -FilePath $Installer -PassThru
try {
    if (-not (Wait-Until 25 { $window.Refresh(); !$window.HasExited -and $window.MainWindowHandle -ne 0 })) {
        throw 'The Windows installer did not open a window.'
    }
    Write-Host '::notice::Verified that the signed installer opens its Windows UI.'
} finally {
    if (!$window.HasExited) {
        $null = $window.CloseMainWindow()
        if (!$window.WaitForExit(10000)) { $window.Kill() }
    }
    $window.Dispose()
}

# Windows Server is not a supported Scarlett OS. Attempt deployment and launch, and report an OS deployment
# rejection distinctly from a failure to launch an installed package.
Invoke-WebRequest -UseBasicParsing 'https://github.com/Rage212/scarlett-/releases/download/v0.2.1-experimental/ScarlettForkSetup-0.2.1-x64.exe' -OutFile $baseline
if ((Get-FileHash $baseline -Algorithm SHA256).Hash -ne 'c654020abf740ef2c30ab3d0006f7889753fd84a85ff6bb324a1600de860f34b') {
    throw 'The baseline installer digest is unexpected.'
}
$oldPayload = Join-Path $root 'old'
$newPayload = Join-Path $root 'new'
Expand-Installer $baseline $oldPayload
Expand-Installer $Installer $newPayload
$oldApp = Get-ChildItem -Path $oldPayload -Filter 'Scarlett_*.msix'
$oldWidget = Get-ChildItem -Path $oldPayload -Filter 'ScarlettWidget_*.msix'

try {
    New-Item $lock -Force | Out-Null
    New-ItemProperty $lock -Name AllowDevelopmentWithoutDevLicense -Value 1 -PropertyType DWord -Force | Out-Null
    foreach ($payload in @($oldPayload, $newPayload)) {
        Import-Certificate -FilePath (Join-Path $payload 'Scarlett.cer') -CertStoreLocation Cert:\LocalMachine\TrustedPeople | Out-Null
    }

    try {
        Get-ChildItem (Join-Path $oldPayload 'Dependencies') -File | ForEach-Object {
            try { Add-AppxPackage -Path $_.FullName -ErrorAction Stop }
            catch { if ($_ -notmatch '0x80073D06') { throw } }
        }
        Add-AppxPackage -Path $oldApp.FullName -ErrorAction Stop
        Add-AppxPackage -Path $oldWidget.FullName -ErrorAction Stop
    } catch {
        $isServer = (Get-CimInstance Win32_OperatingSystem).ProductType -ne 1
        if (!$isServer) { throw }
        Write-Host "::warning::Windows Server could not deploy the baseline MSIX: $_"
        'Installer window verified. The hosted Windows Server runner could not deploy the Scarlett baseline. Client launch and upgrades remain unverified.' >> $env:GITHUB_STEP_SUMMARY
        return
    }

    $installed = Get-AppxPackage -Name Rage212.Scarlett
    if ($installed.Version -ne $baselineVersion) { throw 'Baseline version did not register.' }
    $data = Join-Path $env:LOCALAPPDATA "Packages\$family\LocalState"
    New-Item $data -ItemType Directory -Force | Out-Null
    $settings = Join-Path $data 'scarlett-settings.json'
    '{"Colourway":"midnight","EnhancedSleep":true,"DefaultControllerMap":{"BackLeft":65}}' |
        Set-Content -LiteralPath $settings -Encoding ascii

    $ready = [Threading.EventWaitHandle]::new($false, [Threading.EventResetMode]::ManualReset, 'Local\ScarlettFork.Shown')
    try {
        $null = $ready.Reset()
        Start-Process explorer.exe -ArgumentList 'scarlett-fork://home'
        if (!$ready.WaitOne(45000)) {
            $isServer = (Get-CimInstance Win32_OperatingSystem).ProductType -ne 1
            if (!$isServer) { throw 'Baseline did not signal that its window opened.' }
            Write-Host '::warning::The unchanged baseline could not activate on Windows Server. Scarlett client startup and in-place upgrade remain unverified.'
            'Installer window and baseline deployment verified. The unchanged baseline did not activate on the hosted Windows Server runner. In-place launch remains unverified.' >> $env:GITHUB_STEP_SUMMARY
            return
        }

        $null = $ready.Reset()
        $update = Start-Process -FilePath $Installer -ArgumentList '--update' -PassThru
        try {
            if (!$update.WaitForExit(150000)) {
                Get-Content (Join-Path $env:TEMP 'ScarlettSetup.log') -Tail 30 -ErrorAction SilentlyContinue | Write-Host
                throw 'Setup did not complete the upgrade and relaunch.'
            }
            $after = Get-AppxPackage -Name Rage212.Scarlett
            $widget = Get-AppxPackage -Name Rage212.ScarlettWidget
            if ($update.ExitCode -ne 0 -or $after.PackageFamilyName -ne $family -or [version]$after.Version -le $baselineVersion -or
                $widget.Version -ne $after.Version -or !$ready.WaitOne(0)) {
                throw 'The app and widget were not updated and relaunched as expected.'
            }
            $saved = Get-Content $settings -Raw | ConvertFrom-Json
            if ($saved.Colourway -ne 'midnight' -or !$saved.EnhancedSleep -or $saved.DefaultControllerMap.BackLeft -ne 65) {
                throw 'The test preferences did not survive the in-place update.'
            }
            $verified = "Verified a signed in-place update from $baselineVersion to $($after.Version), app relaunch, widget version, and retained test preferences."
            Write-Host "::notice::$verified"
            $verified >> $env:GITHUB_STEP_SUMMARY
        } finally { $update.Dispose() }
    } finally { $ready.Dispose() }
} finally {
    if ($null -eq $developerMode) {
        Remove-ItemProperty $lock -Name AllowDevelopmentWithoutDevLicense -ErrorAction SilentlyContinue
    } else {
        Set-ItemProperty $lock -Name AllowDevelopmentWithoutDevLicense -Value $developerMode
    }
}
