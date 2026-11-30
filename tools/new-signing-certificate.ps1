<#
.SYNOPSIS
Creates the self-signed code-signing certificate that CI signs release
packages with.

.DESCRIPTION
Creates an RSA 3072 code-signing certificate in CurrentUser\My, then
exports:

- the certificate with its private key, as a password-protected .pfx and as
  the .pfx in base64 (for the SIGNING_PFX secret), to -OutputDirectory, which
  must be outside the repository;
- the public certificate to tools/signing/SoundCharts.cer, which is committed
  so CI can check the secret is the right certificate and attach it to each
  release.

The certificate is then removed from CurrentUser\My unless -KeepInStore is
given: the .pfx is the copy to keep, offline.

ArcGIS Pro's package signatures have no trusted timestamp, so a package
stops verifying when its certificate expires. Choose a long lifetime.

Windows only (New-SelfSignedCertificate).

.PARAMETER OutputDirectory
Where to write soundcharts-signing.pfx and soundcharts-signing.pfx.base64.
Must be outside the repository and must not already have those files.

.PARAMETER Subject
The certificate's subject. Pro shows it as the signer.

.PARAMETER Years
How long the certificate is valid. Defaults to 15.

.PARAMETER KeepInStore
Keeps the certificate and its private key in CurrentUser\My.

.EXAMPLE
tools/new-signing-certificate.ps1 -OutputDirectory D:\keys\soundcharts
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)]
    [string] $OutputDirectory,
    [string] $Subject = 'CN=SoundCharts for ArcGIS (self-signed)',
    [ValidateRange(1, 50)]
    [int] $Years = 15,
    [switch] $KeepInStore
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# $IsWindows only exists in PowerShell 6 and later; Windows PowerShell is
# always on Windows.
if ($PSVersionTable.PSEdition -eq 'Core' -and -not $IsWindows) {
    throw 'This script needs Windows (New-SelfSignedCertificate).'
}

$repoRoot = Split-Path -Parent $PSScriptRoot
$certificatePath = Join-Path $repoRoot 'tools/signing/SoundCharts.cer'

$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
$root = [IO.Path]::GetFullPath($repoRoot).TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
if (($OutputDirectory.TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar).StartsWith($root, [StringComparison]::OrdinalIgnoreCase)) {
    throw "Write the private key outside the repository, not to $OutputDirectory."
}

$pfxPath = Join-Path $OutputDirectory 'soundcharts-signing.pfx'
$base64Path = "$pfxPath.base64"
foreach ($existing in $pfxPath, $base64Path) {
    if (Test-Path $existing) {
        throw "$existing already exists; move it away or choose another folder."
    }
}
if (Test-Path $certificatePath) {
    Write-Warning "$certificatePath exists and will be replaced. Packages signed with the old certificate stay signed by it."
}

$password = Read-Host -AsSecureString 'Password for the .pfx'
$confirm = Read-Host -AsSecureString 'Password again'
if ([Net.NetworkCredential]::new('', $password).Password -cne [Net.NetworkCredential]::new('', $confirm).Password) {
    throw "The passwords don't match."
}
if ([Net.NetworkCredential]::new('', $password).Password.Length -lt 12) {
    throw 'Use a password of at least 12 characters.'
}

if (-not $PSCmdlet.ShouldProcess($Subject, 'Create a self-signed code-signing certificate')) {
    return
}

# -Type CodeSigningCert sets the Code Signing extended key usage and the
# Digital Signature key usage, which tools/PackageSigner requires.
$certificate = New-SelfSignedCertificate `
    -Type CodeSigningCert `
    -Subject $Subject `
    -KeyAlgorithm RSA `
    -KeyLength 3072 `
    -HashAlgorithm SHA256 `
    -KeyExportPolicy Exportable `
    -NotAfter (Get-Date).AddYears($Years) `
    -CertStoreLocation Cert:\CurrentUser\My

try {
    New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $certificatePath) | Out-Null

    Export-PfxCertificate -Cert $certificate -FilePath $pfxPath -Password $password | Out-Null
    [IO.File]::WriteAllText($base64Path, [Convert]::ToBase64String([IO.File]::ReadAllBytes($pfxPath)))
    Export-Certificate -Cert $certificate -FilePath $certificatePath -Type CERT | Out-Null
}
finally {
    if (-not $KeepInStore) {
        Remove-Item -Path "Cert:\CurrentUser\My\$($certificate.Thumbprint)" -DeleteKey
    }
}

Write-Host @"

Created $Subject
  Thumbprint  $($certificate.Thumbprint)
  Valid until $($certificate.NotAfter.ToString('yyyy-MM-dd'))

  Private key  $pfxPath
  Base64       $base64Path
  Public cert  $certificatePath

Next:
  1. Add the repository secrets SIGNING_PFX (the contents of the .base64 file)
     and SIGNING_PFX_PASSWORD, for example with the GitHub CLI:
       Get-Content -Raw "$base64Path" | gh secret set SIGNING_PFX
       gh secret set SIGNING_PFX_PASSWORD
  2. Commit tools/signing/SoundCharts.cer.
  3. Delete the .base64 file, and keep the .pfx and its password offline.
"@
