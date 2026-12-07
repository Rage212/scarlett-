# Development only. Installs the current Debug build next to any other Scarlett as its own app,
# "Scarlett Update Preview", and opens it on the "Scarlett updated" screen, pretending to be a handheld
# (see Scarlett/Services/DevPreview.cs). Nothing is sent to hardware in this mode, and the screen comes back
# at every start. Run on the Windows machine, from the repository folder, after:
#   dotnet build Scarlett\Scarlett.csproj -c Debug -p:Platform=ARM64     (or x64)
# Usage: scripts\preview-update.ps1 [-Device RC71L] [-From 0.1.9] [-Platform ARM64] [-Fresh] [-Setup]
#   -Device  an Ally's board code (RC71L ROG Ally, RC72L ROG Ally X, RC73X ROG Xbox Ally X) or a Legion Go's
#            product id (83E1, 83N0, 83L3)
#   -From    the version the screen says Scarlett was updated from
#   -Fresh   forget the preview's settings first, so its answers start from the defaults again
#   -Setup   show first-run setup as a new install on that device instead of the update screen
param(
    [string]$Device = 'RC71L',
    [string]$From = '0.1.9',
    [ValidateSet('ARM64', 'x64')][string]$Platform = 'ARM64',
    [switch]$Fresh,
    [switch]$Setup
)
$ErrorActionPreference = 'Stop'
$name = 'ScarlettUpdatePreview'
$rid = if ($Platform -eq 'ARM64') { 'win-arm64' } else { 'win-x64' }
$src = Join-Path (Get-Location) "Scarlett\bin\$Platform\Debug\net9.0-windows10.0.26100.0\$rid"
if (-not (Test-Path (Join-Path $src 'AppxManifest.xml'))) { throw "No build at $src" }

Get-Process Scarlett -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -like "*Scarlett-Update-Preview*" } | Stop-Process -Force

# A fresh layout folder each time: the registered app never locks the build folder, and Windows
# never sees the same version with a changed manifest.
$root = Join-Path $env:LOCALAPPDATA 'Scarlett-Update-Preview'
New-Item -ItemType Directory -Force $root | Out-Null
$n = 1 + [int](Get-Content "$root\counter" -ErrorAction SilentlyContinue)
$dst = Join-Path $root $n
robocopy $src $dst /MIR /NFL /NDL /NJH /NJS /NP | Out-Null
if ($LASTEXITCODE -ge 8) { throw "robocopy failed ($LASTEXITCODE)" }

$manifest = Join-Path $dst 'AppxManifest.xml'
[xml]$m = Get-Content $manifest
$v = [version]$m.Package.Identity.Version
$m.Package.Identity.Name = $name
$m.Package.Identity.Version = '{0}.{1}.{2}.{3}' -f $v.Major, $v.Minor, $v.Build, $n
$m.Package.Properties.DisplayName = 'Scarlett Update Preview'
$m.Package.Applications.Application.VisualElements.DisplayName = 'Scarlett Update Preview'
$m.Save($manifest)

Add-AppxPackage -Register $manifest -ForceUpdateFromAnyVersion -ForceApplicationShutdown
Set-Content "$root\counter" $n
$package = Get-AppxPackage $name
Get-ChildItem $root -Directory | Where-Object { $_.Name -ne "$n" } |
    ForEach-Object { Remove-Item $_.FullName -Recurse -Force -ErrorAction SilentlyContinue }

$state = Join-Path $env:LOCALAPPDATA "Packages\$($package.PackageFamilyName)\LocalState"
New-Item -ItemType Directory -Force $state | Out-Null
$settings = Join-Path $state 'scarlett-settings.json'
if ($Fresh -or $Setup) { Remove-Item $settings -ErrorAction SilentlyContinue }
Set-Content (Join-Path $state 'dev-device') $Device
if ($Setup) {
    # No settings at all: Scarlett starts as a new install, on first-run setup.
    Remove-Item (Join-Path $state 'dev-update-screen') -ErrorAction SilentlyContinue
}
else {
    # First-run setup is already done, and Scarlett controls performance (the Command Center hold needs that on the
    # original Ally and the Ally X), so the update screen is the first thing shown and has every row it can have.
    if (-not (Test-Path $settings)) { Set-Content $settings '{ "OnboardingCompleted": true, "ScarlettPowerControl": true }' }
    Set-Content (Join-Path $state 'dev-update-screen') $From
}

Start-Process explorer.exe "shell:AppsFolder\$($package.PackageFamilyName)!App"
$what = if ($Setup) { 'first-run setup' } else { "update screen, updated from $From" }
"$what as ${Device}: $($package.PackageFamilyName) v$($package.Version)"
