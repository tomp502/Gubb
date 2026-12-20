[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $FeedRoot,
    [Parameter(Mandatory)][string] $OutputDirectory,
    [Parameter(Mandatory)][string] $Version,
    [Parameter(Mandatory)][string] $Commit,
    [switch] $Draft,
    [string] $ChangeLog = (Join-Path $PSScriptRoot '..\CHANGELOG.md')
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if ($Version -cnotmatch '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$') {
    throw 'Version must be stable x.y.z.'
}

if ($Commit -cnotmatch '^[0-9a-fA-F]{40}$') {
    throw 'Commit must be a full SHA.'
}

$feedPath = [IO.Path]::GetFullPath($FeedRoot)
$outputPath = [IO.Path]::GetFullPath($OutputDirectory)
$receiptRoot = Join-Path $feedPath 'receipts'
$zipName = "Gubb-SDK-$Version.zip"
$zipPath = Join-Path $feedPath $zipName
$proofFiles = @(Get-ChildItem -LiteralPath $receiptRoot -Filter proof.json -File -Recurse | Where-Object {
    $proof = Get-Content -LiteralPath $_.FullName -Raw | ConvertFrom-Json
    $proof.Version -ceq $Version -and $proof.SourceCommit -ieq $Commit -and $proof.SdkArchive.Name -ceq $zipName
})

if ($proofFiles.Count -ne 1) {
    throw "Expected one matching SDK proof receipt; found $($proofFiles.Count)."
}

$proof = Get-Content -LiteralPath $proofFiles[0].FullName -Raw | ConvertFrom-Json
if (-not (Test-Path -LiteralPath $zipPath -PathType Leaf)) {
    throw "SDK archive is missing: $zipName"
}

$actualZipHash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToUpperInvariant()
if ($actualZipHash -cne $proof.SdkArchive.Sha256.ToUpperInvariant()) {
    throw 'SDK archive hash differs from its proof receipt.'
}

$expectedIds = @('Gubb.Windows', 'Gubb.Wayland', 'Gubb.Build', 'Gubb.UiPilot')
$packages = @($proof.Packages)
if ($packages.Count -ne $expectedIds.Count) {
    throw "Proof contains $($packages.Count) packages; expected $($expectedIds.Count)."
}

foreach ($id in $expectedIds) {
    $records = @($packages | Where-Object { $_.Id -ceq $id })
    if ($records.Count -ne 1) { throw "Proof must contain exactly one $id package." }
    $record = $records[0]
    if ($record.Version -cne $Version -or $record.SourceCommit -ine $Commit) {
        throw "Proof metadata differs for $id."
    }
    $archivePath = Join-Path (Join-Path $feedPath 'packages') "$id.$Version.nupkg"
    if ((Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash -ine $record.Sha256) {
        throw "$id archive hash differs from its proof receipt."
    }
}

if (Test-Path -LiteralPath $outputPath) {
    if (@(Get-ChildItem -LiteralPath $outputPath -Force).Count -ne 0) {
        throw "Output directory must be empty: $outputPath"
    }
} else {
    New-Item -ItemType Directory -Path $outputPath -Force | Out-Null
}

$safeManifest = [ordered]@{
    Version = $Version
    SourceCommit = $Commit.ToLowerInvariant()
    Archive = $zipName
    Sha256 = $actualZipHash
    Packages = @($packages | Sort-Object Id | ForEach-Object {
        [ordered]@{ Id = $_.Id; Archive = "$($_.Id).$Version.nupkg"; Sha256 = $_.Sha256.ToUpperInvariant() }
    })
}
if ($Draft) {
    $log = Get-Content -LiteralPath $ChangeLog -Raw
    $headingPattern = [regex]::new('(?m)^## ' + [regex]::Escape($Version) + '(?:\s|$)')
    $heading = $headingPattern.Match($log)
    if (-not $heading.Success) {
        $headingPattern = [regex]::new('(?m)^## Unreleased\s*$')
        $heading = $headingPattern.Match($log)
        if (-not $heading.Success) { throw 'CHANGELOG.md has no Unreleased section.' }
        $sectionStart = $heading.Index
        $sectionHeader = "## $Version"
    } else {
        $sectionStart = $heading.Index
        $sectionHeader = $heading.Value
    }
    $nextHeading = [regex]::new('(?m)^## ').Match($log, $heading.Index + $heading.Length)
    $sectionEnd = if ($nextHeading.Success) { $nextHeading.Index } else { $log.Length }
    $section = $log.Substring($sectionStart, $sectionEnd - $sectionStart)
    $notes = ($sectionHeader + $section.Substring($heading.Length)).Trim()
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead($zipPath)
    try {
        $readmeEntry = $archive.GetEntry('README.md')
        $starterEntry = $archive.GetEntry('starter/.config/dotnet-tools.json')
        $projectEntry = $archive.GetEntry('starter/Gubb.Starter.csproj')
        if ($null -eq $readmeEntry -or $null -eq $starterEntry -or $null -eq $projectEntry) { throw 'SDK ZIP is missing its README, starter project or tool manifest.' }
        $readmeReader = [IO.StreamReader]::new($readmeEntry.Open())
        try { $readme = $readmeReader.ReadToEnd() } finally { $readmeReader.Dispose() }
        $manifestReader = [IO.StreamReader]::new($starterEntry.Open())
        try { $toolManifest = $manifestReader.ReadToEnd() | ConvertFrom-Json } finally { $manifestReader.Dispose() }
        $projectReader = [IO.StreamReader]::new($projectEntry.Open())
        try { $projectText = $projectReader.ReadToEnd() } finally { $projectReader.Dispose() }
        if ($readme -notmatch ('(?m)^# Gubb SDK ' + [regex]::Escape($Version) + '\r?$')) { throw 'SDK README version differs from the selected release.' }
        if ($toolManifest.tools.'Gubb.Build'.version -cne $Version) { throw 'Starter tool version differs from the selected release.' }
        foreach ($id in @('Gubb.Windows', 'Gubb.Wayland')) {
            if ($projectText -notmatch ('Include="' + [regex]::Escape($id) + '" Version="\[' + [regex]::Escape($Version) + '\]"')) { throw "Starter project does not pin $id to $Version." }
        }
    }
    finally { $archive.Dispose() }
}

Copy-Item -LiteralPath $zipPath -Destination (Join-Path $outputPath $zipName)
$safeManifest | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $outputPath 'manifest.json') -Encoding utf8
"$actualZipHash  $zipName" | Set-Content -LiteralPath (Join-Path $outputPath 'SHA256SUMS.txt') -Encoding ascii
if ($Draft) { Set-Content -LiteralPath (Join-Path $outputPath 'release-notes.md') -Value $notes -Encoding utf8 }
