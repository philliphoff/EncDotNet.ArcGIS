<#
.SYNOPSIS
Builds the pinned s100 chart server that the add-in bundles.

.DESCRIPTION
SoundCharts draws charts from `s100 tiles serve`, run out of process. The
add-in ships a pinned s100 build (design brief D21), one for each Windows
runtime: win-arm64 runs natively on Arm64 Windows, win-x64 everywhere else.

The pin is a commit, so it can run ahead of the latest EncDotNet.S100
release when the add-in needs a `tiles serve` change before it ships, and
the nightly release's assets are replaced every night:
tools/s100-server.json names the repository, the commit and the version to
stamp. This script fetches that commit and publishes the CLI self-contained
for each runtime into artifacts/server/<rid>/. The add-in project packages
whatever it finds there as server/<rid>/ in the .esriAddinX.

Unlike EncDotNet.S100's release archives, the publish is a compressed single
file with English resources only and no symbols or XML docs: about 80 MB a
runtime instead of 250 MB, since the add-in carries two. The native
libraries (SkiaSharp, SQLite) stay beside s100.exe rather than being
extracted to a temporary folder at start.

When the add-in also needs library code that no EncDotNet.S100 release has
yet, the pin lists those packages under `packages` and its `version` is a
prerelease, such as 0.31.0-pin.2050be0. The script then packs them, and the
projects they reference, from the pinned commit into
artifacts/s100-packages, which nuget.config restores EncDotNet.S100.*
packages from. EncDotNetS100Version in Directory.Packages.props must equal
the pin's version. When a release has the code, set both to the release and
remove `packages`.

Run it once before building the add-in; it does nothing for what is already
built at the pinned commit. With `packages` in the pin, run it before the
first restore too. CI runs it, and caches the result by commit.

.PARAMETER RuntimeIdentifier
The runtimes to build. Defaults to every runtime in tools/s100-server.json.

.PARAMETER Output
The folder to publish into, one subfolder per runtime. Defaults to
artifacts/server.

.PARAMETER SourceDirectory
Where to fetch EncDotNet.S100. Defaults to artifacts/s100-src. Keep it short:
the upstream build writes deep paths, and Windows paths stop at 260
characters unless long paths are enabled.

.PARAMETER RestoreConfigFile
A NuGet.config to restore with, for machines that reach NuGet through a
mirror instead of api.nuget.org.

.PARAMETER RollForwardLatestMajor
Lets the upstream global.json roll forward to a newer major SDK, for machines
with only a later .NET SDK installed. The change stays in the fetched copy.

.PARAMETER PackageOutput
The folder to pack the pin's `packages` into. Defaults to
artifacts/s100-packages, the folder nuget.config reads.

.PARAMETER PackagesOnly
Packs the pin's packages and doesn't publish the CLI: enough to restore and
build the solution.

.PARAMETER Force
Rebuilds even when the output is already at the pinned commit.

.EXAMPLE
tools/build-server.ps1

.EXAMPLE
tools/build-server.ps1 -RuntimeIdentifier win-x64 -RestoreConfigFile ~/mirror.nuget.config -RollForwardLatestMajor
#>
[CmdletBinding()]
param(
    [string[]] $RuntimeIdentifier,
    [string] $Output,
    [string] $SourceDirectory,
    [string] $RestoreConfigFile,
    [switch] $RollForwardLatestMajor,
    [string] $PackageOutput,
    [switch] $PackagesOnly,
    [switch] $Force
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$pin = Get-Content -Raw (Join-Path $PSScriptRoot 's100-server.json') | ConvertFrom-Json

if (-not $RuntimeIdentifier) { $RuntimeIdentifier = $pin.runtimeIdentifiers }
if (-not $Output) { $Output = Join-Path $repoRoot 'artifacts/server' }
if (-not $SourceDirectory) { $SourceDirectory = Join-Path $repoRoot 'artifacts/s100-src' }
if (-not $PackageOutput) { $PackageOutput = Join-Path $repoRoot 'artifacts/s100-packages' }

# The marker each runtime folder carries: the commit it was built from.
$markerName = 's100-server.commit'
# The package folder's marker: the commit and version it was packed from.
$packageMarkerName = 's100-packages.commit'

$packageIds = @()
if ($pin.PSObject.Properties['packages']) { $packageIds = @($pin.packages) }
$packageStamp = "$($pin.commit) $($pin.version)"

if ($packageIds.Count -gt 0) {
    # Restoring the pin's packages needs EncDotNetS100Version to be the pin's
    # version; catch a mismatch here rather than as a restore error.
    $props = Get-Content -Raw -LiteralPath (Join-Path $repoRoot 'Directory.Packages.props')
    if ($props -notmatch [regex]::Escape(">$($pin.version)</EncDotNetS100Version>")) {
        throw "Directory.Packages.props must set EncDotNetS100Version to $($pin.version), the version in tools/s100-server.json."
    }
}

function Invoke-Native {
    param([string] $FilePath, [string[]] $Arguments)
    # Native tools write progress to stderr; only the exit code means failure.
    $ErrorActionPreference = 'Continue'
    & $FilePath @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "$FilePath $($Arguments -join ' ') failed with exit code $LASTEXITCODE."
    }
}

$pending = @()
if (-not $PackagesOnly) {
    $pending = @($RuntimeIdentifier | Where-Object {
        $marker = Join-Path (Join-Path $Output $_) $markerName
        $Force -or -not (Test-Path -LiteralPath $marker) -or ((Get-Content -Raw -LiteralPath $marker).Trim() -ne $pin.commit)
    })
}

$packageMarker = Join-Path $PackageOutput $packageMarkerName
$packPending = $packageIds.Count -gt 0 -and ($Force -or -not (Test-Path -LiteralPath $packageMarker) -or ((Get-Content -Raw -LiteralPath $packageMarker).Trim() -ne $packageStamp))

if ($pending.Count -eq 0 -and -not $packPending) {
    Write-Host "s100 $($pin.version) ($($pin.commit.Substring(0, 7))) is already built."
    return
}

# Fetch only the pinned commit.
if (-not (Test-Path -LiteralPath (Join-Path $SourceDirectory '.git'))) {
    New-Item -ItemType Directory -Force -Path $SourceDirectory | Out-Null
    Invoke-Native git @('-C', $SourceDirectory, 'init', '--quiet')
    Invoke-Native git @('-C', $SourceDirectory, 'remote', 'add', 'origin', $pin.repository)
    # Upstream test snapshots have paths longer than Windows' 260 characters.
    Invoke-Native git @('-C', $SourceDirectory, 'config', 'core.longpaths', 'true')
}

$head = (& git -C $SourceDirectory rev-parse --verify --quiet HEAD) 2>$null
if ($head -ne $pin.commit) {
    Invoke-Native git @('-C', $SourceDirectory, 'fetch', '--quiet', '--depth', '1', 'origin', $pin.commit)
    Invoke-Native git @('-C', $SourceDirectory, 'checkout', '--quiet', '--force', 'FETCH_HEAD')
}

if ($RollForwardLatestMajor) {
    $globalJson = Join-Path $SourceDirectory 'global.json'
    $sdk = Get-Content -Raw -LiteralPath $globalJson | ConvertFrom-Json
    $sdk.sdk.rollForward = 'latestMajor'
    $sdk | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $globalJson -Encoding utf8
}

$restoreArgument = @()
if ($RestoreConfigFile) {
    $restoreArgument = @("-p:RestoreConfigFile=$((Resolve-Path -LiteralPath $RestoreConfigFile).Path)")
}

if ($packPending) {
    # The listed packages and every project they reference: a package's
    # project references become dependencies on packages of the same version.
    $projects = [System.Collections.Generic.List[string]]::new()
    $queue = [System.Collections.Generic.Queue[string]]::new()
    foreach ($id in $packageIds) {
        $found = @(Get-ChildItem -LiteralPath (Join-Path $SourceDirectory 'src') -Recurse -File -Filter "$id.csproj")
        if ($found.Count -ne 1) { throw "Found $($found.Count) projects named $id.csproj in $SourceDirectory/src." }
        $queue.Enqueue($found[0].FullName)
    }
    while ($queue.Count -gt 0) {
        $path = [System.IO.Path]::GetFullPath($queue.Dequeue())
        if ($projects.Contains($path)) { continue }
        $projects.Add($path)
        foreach ($reference in ([xml](Get-Content -Raw -LiteralPath $path)).SelectNodes('//ProjectReference')) {
            $queue.Enqueue((Join-Path (Split-Path -Parent $path) ($reference.Include -replace '\\', '/')))
        }
    }

    if (Test-Path -LiteralPath $PackageOutput) {
        Remove-Item -LiteralPath $PackageOutput -Recurse -Force
    }
    New-Item -ItemType Directory -Force -Path $PackageOutput | Out-Null
    foreach ($path in $projects) {
        Write-Host "Packing $([System.IO.Path]::GetFileNameWithoutExtension($path)) $($pin.version)..."
        Invoke-Native dotnet (@(
            'pack', $path,
            '--configuration', 'Release',
            '--output', $PackageOutput,
            "-p:Version=$($pin.version)",
            "-p:SourceRevisionId=$($pin.commit)",
            '-p:IncludeSymbols=false',
            '-nologo', '-v:q'
        ) + $restoreArgument)
    }
    Set-Content -LiteralPath $packageMarker -Value $packageStamp -Encoding ascii
    Write-Host "Packed $($projects.Count) EncDotNet.S100 packages into $PackageOutput."
}

$project = Join-Path $SourceDirectory 'tools/EncDotNet.S100.Cli/EncDotNet.S100.Cli.csproj'
foreach ($rid in $pending) {
    $target = Join-Path $Output $rid
    if (Test-Path -LiteralPath $target) {
        Remove-Item -LiteralPath $target -Recurse -Force
    }

    $arguments = @(
        'publish', $project,
        '--configuration', 'Release',
        '--runtime', $rid,
        '--self-contained', 'true',
        '-p:PublishSingleFile=true',
        '-p:EnableCompressionInSingleFile=true',
        '-p:SatelliteResourceLanguages=en',
        '-p:DebugType=none',
        '--output', $target,
        "-p:Version=$($pin.version)",
        "-p:SourceRevisionId=$($pin.commit)",
        '-nologo'
    )
    $arguments += $restoreArgument

    Write-Host "Publishing s100 $($pin.version) ($($pin.commit.Substring(0, 7))) for $rid..."
    Invoke-Native dotnet $arguments
    # Symbols and XML docs of the referenced libraries aren't needed to run.
    Get-ChildItem -LiteralPath $target -File -Recurse |
        Where-Object { $_.Extension -in '.pdb', '.xml' } |
        Remove-Item -Force
    Set-Content -LiteralPath (Join-Path $target $markerName) -Value $pin.commit -Encoding ascii
}

Write-Host "Built s100 into $Output."
