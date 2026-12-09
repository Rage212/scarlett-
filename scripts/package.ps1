# Builds an isolated Scarlett Studio ZIP containing signed MSIX packages, dependencies and the public preview certificate.
# Requires Windows with .NET 9 and Visual Studio with UWP tooling.
# Run: powershell -File scripts\package.ps1 -Platform x64 -PreviewPackages
param(
    [ValidateSet('x64', 'ARM64')] [string]$Platform = 'x64',
    [switch]$PreviewPackages
)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$publisher = 'CN=Rage212 Scarlett Studio Preview'
if (-not $PreviewPackages) { throw 'Use -PreviewPackages for the isolated Appearance Studio build.' }

# ── Version (from the app manifest) ─────────────────────────────────────────
[xml]$manifest = Get-Content (Join-Path $root 'Scarlett\Package.appxmanifest')
$version = $manifest.Package.Identity.Version
[xml]$widgetManifest = Get-Content (Join-Path $root 'ScarlettWidget\Package.appxmanifest')
if ($widgetManifest.Package.Identity.Version -ne $version) {
    throw "Version mismatch: app $version, widget $($widgetManifest.Package.Identity.Version). Keep both manifests on the same version."
}
$packageVersion = [version]$version
if ($packageVersion.Revision -ne 0) {
    throw "Public releases use a package version ending in .0 (for example 0.2.0.0 for tag v0.2.0)."
}
$short = $packageVersion.ToString(3)
$arch = $Platform.ToLower()
Write-Host "==> Scarlett $short ($Platform)"

# ── Tools ───────────────────────────────────────────────────────────────────
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs = & $vswhere -latest -products * -requires Microsoft.Component.MSBuild -property installationPath
$msbuild = Join-Path $vs 'MSBuild\Current\Bin\MSBuild.exe'
if (-not (Test-Path $msbuild)) { throw 'MSBuild not found. Install Visual Studio or Build Tools.' }

# ── Signing certificate ─────────────────────────────────────────────────────
$cert = Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert |
    Where-Object { $_.Subject -eq $publisher -and $_.NotAfter -gt (Get-Date).AddDays(30) } |
    Sort-Object NotAfter | Select-Object -Last 1
if (-not $cert -and $env:CI) {
    # A new certificate would change the publisher, and Windows couldn't update existing installs.
    throw "No $publisher signing certificate in Cert:\CurrentUser\My. Releases built on GitHub import it from the SIGNING_PFX_BASE64 secret."
}
if (-not $cert) {
    Write-Host "==> Creating signing certificate $publisher (back it up, see the top of this script)"
    $cert = New-SelfSignedCertificate -Type Custom -Subject $publisher -FriendlyName 'Scarlett package signing' `
        -KeyUsage DigitalSignature -CertStoreLocation Cert:\CurrentUser\My -NotAfter (Get-Date).AddYears(5) `
        -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}')
}
Write-Host "    signing with $($cert.Thumbprint), valid until $($cert.NotAfter.ToString('yyyy-MM-dd'))"

# ── Output folders ──────────────────────────────────────────────────────────
$dist = Join-Path $root 'dist'
$work = Join-Path $dist 'build'
$out = Join-Path $work 'payload'
Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $out, (Join-Path $out 'Dependencies'), $work | Out-Null

function Invoke-Build([string]$project, [string]$packageDir, [string[]]$extra) {
    $msbuildArgs = @($project, '/restore', '/m', '/v:minimal', '/nologo',
        '/p:Configuration=Release', "/p:Platform=$Platform",
        '/p:GenerateAppxPackageOnBuild=true', '/p:AppxBundle=Never', '/p:UapAppxPackageBuildMode=SideloadOnly',
        '/p:AppxPackageSigningEnabled=true', "/p:PackageCertificateThumbprint=$($cert.Thumbprint)",
        "/p:AppxPackageDir=$packageDir\") + $extra
    $log = Join-Path $work ([IO.Path]::GetFileNameWithoutExtension($project) + '.errors.log')
    & $msbuild @msbuildArgs '/fl' "/flp:logfile=$log;errorsonly"
    if ($LASTEXITCODE -ne 0) {
        if (Test-Path $log) {
            Get-Content $log | Where-Object { $_ -match 'error ' } | Select-Object -First 12 | ForEach-Object {
                Write-Host ('::error::' + $_)
            }
        }
        throw "Build failed: $project"
    }
}

# ── App ─────────────────────────────────────────────────────────────────────
Write-Host '==> Building the app'
Invoke-Build (Join-Path $root 'Scarlett\Scarlett.csproj') (Join-Path $work 'app') @("/p:RuntimeIdentifier=win-$arch")

# ── Widget ──────────────────────────────────────────────────────────────────
Write-Host '==> Building the Command Center widget'
Invoke-Build (Join-Path $root 'ScarlettWidget\ScarlettWidget.csproj') (Join-Path $work 'widget') @()

# ── Collect ─────────────────────────────────────────────────────────────────
Add-Type -AssemblyName System.IO.Compression.FileSystem
function Find-Package([string]$dir, [string]$identity) {
    $signed = @(Get-ChildItem $dir -Recurse -Filter "*_$arch.msix" |
        Where-Object { $_.FullName -notmatch '\\Dependencies\\' })
    foreach ($candidate in $signed) {
        $archive = [IO.Compression.ZipFile]::OpenRead($candidate.FullName)
        try {
            $entry = $archive.GetEntry('AppxManifest.xml')
            if (-not $entry) { continue }
            $reader = New-Object System.IO.StreamReader($entry.Open())
            try { [xml]$candidateManifest = $reader.ReadToEnd() }
            finally { $reader.Dispose() }
            if ($candidateManifest.Package.Identity.Name -eq $identity) { return $candidate }
        }
        finally { $archive.Dispose() }
    }
    throw "No $arch package with identity $identity in $dir."
}
Copy-Item (Find-Package (Join-Path $work 'app') $manifest.Package.Identity.Name).FullName (Join-Path $out "Scarlett_${short}_$arch.msix")
Copy-Item (Find-Package (Join-Path $work 'widget') $widgetManifest.Package.Identity.Name).FullName (Join-Path $out "ScarlettWidget_${short}_$arch.msix")

# Framework packages both need (Windows App Runtime, VC libs, .NET Native): only this architecture.
Get-ChildItem $work -Recurse -Include *.appx, *.msix |
    Where-Object { $_.FullName -match "\\Dependencies\\$arch\\" } |
    Sort-Object Name -Unique |
    ForEach-Object { Copy-Item $_.FullName (Join-Path $out 'Dependencies') -Force }

Export-Certificate -Cert $cert -FilePath (Join-Path $out 'Scarlett.cer') | Out-Null

Copy-Item (Join-Path $root 'docs\appearance-studio-testing.md') $out
$archive = Join-Path $dist "ScarlettStudioPreview-$short-$arch.zip"
Remove-Item $archive -Force -ErrorAction SilentlyContinue
Compress-Archive -Path (Join-Path $out '*') -DestinationPath $archive
Write-Host "Preview packages: $archive"

$setupOut = Join-Path $work 'setup'
& dotnet build (Join-Path $root 'Installer\ScarlettSetup.csproj') -c Release -nologo -v:minimal "-p:Payload=$archive" "-p:Version=$short" -o $setupOut
if ($LASTEXITCODE -ne 0) { throw 'Build failed: Scarlett Studio installer.' }
$exe = Join-Path $dist "ScarlettStudioSetup-$short-$arch.exe"
Copy-Item (Join-Path $setupOut 'ScarlettSetup.exe') $exe -Force
$kitBin = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
$signTool = Get-ChildItem $kitBin -Directory | Sort-Object Name -Descending |
    ForEach-Object { Join-Path $_.FullName 'x64\signtool.exe' } |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $signTool) { throw 'SignTool was not found in the Windows SDK.' }
& $signTool sign /fd SHA256 /sha1 $cert.Thumbprint $exe
if ($LASTEXITCODE -ne 0) { throw 'Signing failed: Scarlett Studio installer.' }
