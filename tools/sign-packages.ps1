<#
.SYNOPSIS
Signs the add-in and features plugin packages in place with a .pfx.

.DESCRIPTION
Signs the .esriAddinX and .esriPlugin with tools/PackageSigner, which makes
the same kind of package signature as ArcGIS Pro's ArcGISSignAddIn.exe and
verifies its output. CI runs this on a release tag build, after packaging.

Before signing, checks that the .pfx holds the certificate committed at
tools/signing/SoundCharts.cer, so a release can't be signed with a different
certificate from the one published with it.

PackageSigner is run from its Release build
(tools/PackageSigner/bin/Release), which building EncDotNet.ArcGIS.slnx
produces; it's built first if it isn't there.

.PARAMETER PfxPath
The certificate and private key to sign with.

.PARAMETER PasswordVariable
The environment variable that holds the .pfx password. Defaults to
SIGNING_PFX_PASSWORD.

.PARAMETER Path
The .esriAddinX to sign. Defaults to the Release add-in.

.PARAMETER PluginPath
The .esriPlugin to sign. Defaults to the Release plugin.

.PARAMETER CertificatePath
The public certificate the .pfx must match. Defaults to
tools/signing/SoundCharts.cer.

.EXAMPLE
$env:SIGNING_PFX_PASSWORD = Read-Host -MaskInput
tools/sign-packages.ps1 -PfxPath D:\keys\soundcharts\soundcharts-signing.pfx
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)]
    [string] $PfxPath,
    [string] $PasswordVariable = 'SIGNING_PFX_PASSWORD',
    [string] $Path,
    [string] $PluginPath,
    [string] $CertificatePath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$output = 'bin/Release/net10.0-windows/win-x64'
if (-not $Path) {
    $Path = Join-Path $repoRoot "src/EncDotNet.ArcGIS.SoundCharts/$output/EncDotNet.ArcGIS.SoundCharts.esriAddinX"
}
if (-not $PluginPath) {
    $PluginPath = Join-Path $repoRoot "src/EncDotNet.ArcGIS.SoundCharts.Features/$output/EncDotNet.ArcGIS.SoundCharts.Features.esriPlugin"
}
if (-not $CertificatePath) {
    $CertificatePath = Join-Path $repoRoot 'tools/signing/SoundCharts.cer'
}

$PfxPath = (Resolve-Path $PfxPath).Path
foreach ($file in $Path, $PluginPath) {
    if (-not (Test-Path $file)) {
        throw "$file isn't there; build the packages first."
    }
}
if (-not (Test-Path $CertificatePath)) {
    throw "$CertificatePath isn't there. Create it with tools/new-signing-certificate.ps1 and commit it."
}

# The .pfx must hold the published certificate.
$password = [string] [Environment]::GetEnvironmentVariable($PasswordVariable)
$published = [Security.Cryptography.X509Certificates.X509Certificate2]::new((Resolve-Path $CertificatePath).Path)
$signing = [Security.Cryptography.X509Certificates.X509Certificate2]::new(
    $PfxPath, $password, [Security.Cryptography.X509Certificates.X509KeyStorageFlags]::EphemeralKeySet)
try {
    if ($signing.Thumbprint -ne $published.Thumbprint) {
        throw "The .pfx holds $($signing.Thumbprint), not the published certificate $($published.Thumbprint) in $CertificatePath."
    }
}
finally {
    $signing.Dispose()
    $published.Dispose()
}

$signerDir = Join-Path $repoRoot 'tools/PackageSigner'
$signer = Join-Path $signerDir 'bin/Release/net10.0-windows/EncDotNet.ArcGIS.PackageSigner.dll'
if (-not (Test-Path $signer)) {
    dotnet build $signerDir --configuration Release --nologo
    if ($LASTEXITCODE -ne 0) {
        throw 'Building PackageSigner failed.'
    }
}

foreach ($package in $Path, $PluginPath) {
    $package = (Resolve-Path $package).Path
    if (-not $PSCmdlet.ShouldProcess($package, 'Sign')) {
        continue
    }

    $signed = "$package.signed"
    dotnet $signer $package $signed --pfx $PfxPath --password-env $PasswordVariable
    if ($LASTEXITCODE -ne 0) {
        Remove-Item -Force -ErrorAction SilentlyContinue $signed
        throw "Signing $package failed."
    }
    Move-Item -Force $signed $package
}
