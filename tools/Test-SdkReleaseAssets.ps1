[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $SdkZip,
    [Parameter(Mandatory)][string] $SdkVersion,
    [Parameter()][string] $ManifestPath,
    [Parameter()][string] $ChecksumsPath,
    [Parameter()][string] $ExpectedSourceCommit,
    [Parameter()][string] $ExpectedPackSha256
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if ($SdkVersion -cnotmatch '\A(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\z') {
    throw 'SDK version must be stable x.y.z.'
}
if ($ExpectedSourceCommit -and $ExpectedSourceCommit -cnotmatch '\A[0-9a-fA-F]{40}\z') {
    throw 'Expected source commit must be a full SHA.'
}
if ($ExpectedPackSha256 -and $ExpectedPackSha256 -cnotmatch '\A[0-9a-fA-F]{64}\z') {
    throw 'Expected candidate ZIP hash must be a SHA-256 digest.'
}
if ([bool]$ExpectedSourceCommit -ne [bool]$ExpectedPackSha256) {
    throw 'Candidate source commit and pack hash must be supplied together.'
}

$zipName = "Gubb-SDK-$SdkVersion.zip"
$zipPath = (Resolve-Path -LiteralPath $SdkZip).Path
if ([IO.Path]::GetFileName($zipPath) -cne $zipName) { throw "The SDK archive must be $zipName." }
if (-not (Test-Path -LiteralPath $zipPath -PathType Leaf)) { throw "SDK archive is missing: $zipName" }

$assetsRoot = Split-Path -Parent $zipPath
if ([string]::IsNullOrWhiteSpace($ManifestPath)) { $ManifestPath = Join-Path $assetsRoot 'manifest.json' }
if ([string]::IsNullOrWhiteSpace($ChecksumsPath)) { $ChecksumsPath = Join-Path $assetsRoot 'SHA256SUMS.txt' }
$hasManifest = Test-Path -LiteralPath $manifestPath -PathType Leaf
$hasChecksums = Test-Path -LiteralPath $checksumsPath -PathType Leaf
if ($hasManifest -ne $hasChecksums) { throw 'The SDK release must provide both manifest.json and SHA256SUMS.txt.' }
if (-not $hasManifest) {
    if ($ExpectedSourceCommit -or $SdkVersion -cne '0.8.1') {
        throw 'Candidate verification requires manifest.json and SHA256SUMS.txt.'
    }

    return $null
}

$manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
if ($manifest.Version -cne $SdkVersion -or $manifest.Archive -cne $zipName) {
    throw 'The SDK release manifest does not match the requested version or archive name.'
}
if ([string]$manifest.SourceCommit -cnotmatch '\A[0-9a-fA-F]{40}\z') { throw 'The SDK release manifest source commit is invalid.' }
if ([string]$manifest.Sha256 -cnotmatch '\A[0-9a-fA-F]{64}\z') { throw 'The SDK release manifest hash is invalid.' }

$archiveHash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash
if ($manifest.Sha256 -ine $archiveHash) { throw 'The SDK release manifest does not match the archive bytes.' }

$expectedChecksum = "$($manifest.Sha256)  $zipName"
if (@(Get-Content -LiteralPath $checksumsPath | Where-Object { $_ -ceq $expectedChecksum }).Count -ne 1) {
    throw 'SHA256SUMS.txt does not contain the exact SDK archive checksum.'
}
if ($ExpectedSourceCommit -and $manifest.SourceCommit -ine $ExpectedSourceCommit) {
    throw 'Candidate source commit differs from the pack job.'
}
if ($ExpectedPackSha256 -and $manifest.Sha256 -ine $ExpectedPackSha256) {
    throw 'Candidate ZIP hash differs from the pack job.'
}

return $manifest
