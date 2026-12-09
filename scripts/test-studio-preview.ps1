param([Parameter(Mandatory)][string]$Zip)
$ErrorActionPreference = 'Stop'
$root = Join-Path $env:RUNNER_TEMP 'ScarlettStudioPreview'
Expand-Archive -LiteralPath $Zip -DestinationPath $root
Import-Certificate -FilePath (Join-Path $root 'Scarlett.cer') -CertStoreLocation Cert:\LocalMachine\TrustedPeople | Out-Null
$dependencies = @(Get-ChildItem (Join-Path $root 'Dependencies') -File -ErrorAction SilentlyContinue |
    Where-Object Extension -in '.appx','.msix' | ForEach-Object FullName)
foreach ($pattern in 'Scarlett_*.msix','ScarlettWidget_*.msix') {
    $package = Get-ChildItem $root -Filter $pattern
    if (@($package).Count -ne 1) { throw "Expected one package matching $pattern." }
    if ($dependencies.Count) { Add-AppxPackage -Path $package.FullName -DependencyPath $dependencies }
    else { Add-AppxPackage -Path $package.FullName }
}

$app = Get-AppxPackage -Name Rage212.ScarlettStudio
$widget = Get-AppxPackage -Name Rage212.ScarlettStudioWidget
if (!$app -or !$widget) { throw 'Preview packages did not register.' }
$data = Join-Path $env:LOCALAPPDATA "Packages\$($app.PackageFamilyName)\LocalState"
New-Item $data -ItemType Directory -Force | Out-Null
$profile = Join-Path $data 'appearance-studio.json'
$signal = [Threading.EventWaitHandle]::new($false, [Threading.EventResetMode]::ManualReset, 'Local\ScarlettStudioPreview.Shown')
function Check-Launch([string]$label) {
    $null = $signal.Reset()
    Start-Process explorer.exe -ArgumentList "shell:AppsFolder\$($app.PackageFamilyName)!App"
    if (!$signal.WaitOne(45000)) {
        $log = Join-Path $env:LOCALAPPDATA "Packages\$($app.PackageFamilyName)\LocalCache\Local\Scarlett\LaunchTrace.log"
        if (Test-Path $log) { Get-Content $log -Tail 30 | Write-Host }
        throw "Scarlett did not signal a visible shell with $label."
    }
    Write-Host "::notice::Scarlett opened its shell with $label."
    Get-Process Scarlett -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -like "$($app.InstallLocation)\*" } | Stop-Process -Force
}
try {
    Check-Launch 'fresh settings'
    '{"OnboardingCompleted":true}' | Set-Content (Join-Path $data 'scarlett-settings.json') -Encoding ascii
    '{"version":1,"active":{"name":"Smoke","background":0,"surface":1381653,"accent":11528191,"focus":16777215},"profiles":[]}' |
        Set-Content $profile -Encoding ascii
    Check-Launch 'a saved custom profile'
    'corrupt JSON' | Set-Content $profile -Encoding ascii
    Check-Launch 'a corrupt profile'
} finally { $signal.Dispose() }
