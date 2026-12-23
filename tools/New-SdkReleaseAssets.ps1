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
$sourceRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))

function Get-SdkArchiveEntrySha256 {
    param(
        [Parameter(Mandatory)][System.IO.Compression.ZipArchive] $Archive,
        [Parameter(Mandatory)][string] $EntryPath
    )

    $entries = @($Archive.Entries | Where-Object FullName -CEQ $EntryPath)
    if ($entries.Count -ne 1) {
        throw "Expected one archive entry '$EntryPath'; found $($entries.Count)."
    }

    $stream = $entries[0].Open()
    try {
        return [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream))
    }
    finally {
        $stream.Dispose()
    }
}

function Assert-SdkArchiveFileMatches {
    param(
        [Parameter(Mandatory)][System.IO.Compression.ZipArchive] $Archive,
        [Parameter(Mandatory)][string] $EntryPath,
        [Parameter(Mandatory)][string] $SourcePath
    )

    if (-not (Test-Path -LiteralPath $SourcePath -PathType Leaf)) {
        throw "Approved distribution source file is missing: $SourcePath"
    }

    $expectedHash = (Get-FileHash -LiteralPath $SourcePath -Algorithm SHA256).Hash
    $actualHash = Get-SdkArchiveEntrySha256 -Archive $Archive -EntryPath $EntryPath
    if ($actualHash -ine $expectedHash) {
        throw "Archive entry '$EntryPath' differs from its approved source file."
    }
}

function Assert-SdkNoticeDirectoryMatches {
    param(
        [Parameter(Mandatory)][System.IO.Compression.ZipArchive] $Archive,
        [Parameter(Mandatory)][string] $EntryPrefix,
        [Parameter(Mandatory)][System.IO.FileInfo[]] $SourceFiles
    )

    $prefix = $EntryPrefix.TrimEnd('/') + '/'
    $expectedEntries = @($SourceFiles | ForEach-Object { $prefix + $_.Name } | Sort-Object -CaseSensitive)
    if (@($expectedEntries | Select-Object -Unique).Count -ne $expectedEntries.Count) {
        throw "Approved notice sources have duplicate file names for '$EntryPrefix'."
    }

    $actualEntries = @($Archive.Entries | Where-Object {
        $_.FullName.StartsWith($prefix, [StringComparison]::Ordinal) -and -not $_.FullName.EndsWith('/')
    } | ForEach-Object FullName | Sort-Object -CaseSensitive)
    if (($actualEntries -join "`n") -cne ($expectedEntries -join "`n")) {
        throw "Notice file inventory differs under '$EntryPrefix'."
    }

    foreach ($sourceFile in $SourceFiles) {
        Assert-SdkArchiveFileMatches -Archive $Archive -EntryPath ($prefix + $sourceFile.Name) -SourcePath $sourceFile.FullName
    }
}

function Open-SdkPackageArchive {
    param(
        [Parameter(Mandatory)][System.IO.Compression.ZipArchive] $Archive,
        [Parameter(Mandatory)][string] $EntryPath
    )

    $entries = @($Archive.Entries | Where-Object FullName -CEQ $EntryPath)
    if ($entries.Count -ne 1) {
        throw "Expected one nested package archive '$EntryPath'; found $($entries.Count)."
    }

    $buffer = [IO.MemoryStream]::new()
    $source = $entries[0].Open()
    try {
        $source.CopyTo($buffer)
    }
    finally {
        $source.Dispose()
    }

    $buffer.Position = 0
    try {
        $package = [System.IO.Compression.ZipArchive]::new($buffer, [System.IO.Compression.ZipArchiveMode]::Read, $true)
        return [pscustomobject]@{ Archive = $package; Buffer = $buffer }
    }
    catch {
        $buffer.Dispose()
        throw
    }
}

function Get-SdkPackageNuspec {
    param([Parameter(Mandatory)][System.IO.Compression.ZipArchive] $Archive)

    $nuspecs = @($Archive.Entries | Where-Object FullName -Match '(^|/)[^/]+\.nuspec$')
    if ($nuspecs.Count -ne 1) {
        throw "Expected one package nuspec; found $($nuspecs.Count)."
    }

    $reader = [IO.StreamReader]::new($nuspecs[0].Open())
    try {
        return [xml] $reader.ReadToEnd()
    }
    finally {
        $reader.Dispose()
    }
}

function Assert-SdkPackageLicenseAndXml {
    param(
        [Parameter(Mandatory)][System.IO.Compression.ZipArchive] $Archive,
        [Parameter(Mandatory)][string] $Id,
        [Parameter(Mandatory)][string] $Version,
        [Parameter(Mandatory)][string] $SourceLicensePath
    )

    Assert-SdkArchiveFileMatches -Archive $Archive -EntryPath 'LICENSE/LICENSE' -SourcePath $SourceLicensePath

    $nuspec = Get-SdkPackageNuspec -Archive $Archive
    $metadata = $nuspec.SelectSingleNode("//*[local-name()='metadata']")
    if ($null -eq $metadata -or $metadata.SelectSingleNode("*[local-name()='id']").InnerText -cne $Id -or
        $metadata.SelectSingleNode("*[local-name()='version']").InnerText -cne $Version) {
        throw "$Id package metadata has the wrong identity or version."
    }

    $license = $metadata.SelectSingleNode("*[local-name()='license']")
    if ($null -eq $license -or $license.GetAttribute('type') -cne 'expression' -or $license.InnerText -cne 'GPL-3.0-only') {
        throw "$Id package must declare GPL-3.0-only as its license expression."
    }

    $libraryAssemblies = @($Archive.Entries | Where-Object {
        $_.FullName -match '^lib/[^/]+/Gubb\.[^/]+\.dll$'
    })
    foreach ($assembly in $libraryAssemblies) {
        $xmlPath = [regex]::Replace($assembly.FullName, '\.dll$', '.xml')
        if (@($Archive.Entries | Where-Object FullName -CEQ $xmlPath).Count -ne 1) {
            throw "$Id package is missing XML documentation for $($assembly.FullName)."
        }
    }
}

function Assert-SdkCompilerInventory {
    param(
        [Parameter(Mandatory)][System.IO.Compression.ZipArchive] $RuntimePackage,
        [Parameter(Mandatory)][System.IO.Compression.ZipArchive] $BuildPackage,
        [Parameter(Mandatory)][string] $RuntimeId
    )

    $runtimePrefix = 'tools/Gubb.Build/'
    $buildPrefix = 'tools/net10.0/any/'
    $compilerFiles = @('Gubb.Build.dll', 'Gubb.Build.deps.json', 'Gubb.Build.runtimeconfig.json')
    foreach ($fileName in $compilerFiles) {
        $runtimePath = $runtimePrefix + $fileName
        $buildPath = $buildPrefix + $fileName
        $runtimeHash = Get-SdkArchiveEntrySha256 -Archive $RuntimePackage -EntryPath $runtimePath
        $buildHash = Get-SdkArchiveEntrySha256 -Archive $BuildPackage -EntryPath $buildPath
        if ($runtimeHash -cne $buildHash) {
            throw "$RuntimeId embedded compiler file '$fileName' differs from Gubb.Build."
        }
    }

    foreach ($archive in @($RuntimePackage, $BuildPackage)) {
        $compilerPrefix = if ($archive -ceq $RuntimePackage) { $runtimePrefix } else { $buildPrefix }
        $assemblies = @($archive.Entries | Where-Object {
            $_.FullName.StartsWith($compilerPrefix, [StringComparison]::Ordinal) -and
            $_.FullName -match '/Gubb\.[^/]+\.dll$' -and $_.FullName -notmatch '/Gubb\.Build\.dll$'
        })
        foreach ($assembly in $assemblies) {
            $xmlPath = [regex]::Replace($assembly.FullName, '\.dll$', '.xml')
            if (@($archive.Entries | Where-Object FullName -CEQ $xmlPath).Count -ne 1) {
                throw "Compiler package is missing XML documentation for $($assembly.FullName)."
            }
        }
    }
}

function Assert-SdkDistributionContents {
    param(
        [Parameter(Mandatory)][string] $ArchivePath,
        [Parameter(Mandatory)][string] $SourcePath,
        [Parameter(Mandatory)][string] $PackageVersion,
        [Parameter(Mandatory)][hashtable] $PackageHashes
    )

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $noticeRoots = @(
        'src/Gubb.Assets/THIRD-PARTY-NOTICES',
        'src/Gubb.Html/THIRD-PARTY-NOTICES',
        'src/Gubb.Rendering.Vulkan/THIRD-PARTY-NOTICES'
    )
    $sourceNotices = @($noticeRoots | ForEach-Object {
        $directory = Join-Path $SourcePath $_
        if (-not (Test-Path -LiteralPath $directory -PathType Container)) {
            throw "Approved notice directory is missing: $directory"
        }
        Get-ChildItem -LiteralPath $directory -File -Force
    })
    $compilerNotices = @($sourceNotices | Where-Object {
        $_.DirectoryName -notlike '*Gubb.Rendering.Vulkan*'
    })

    $archive = [System.IO.Compression.ZipFile]::OpenRead($ArchivePath)
    $packages = @{}
    try {
        $expectedPackageEntries = @($PackageHashes.Keys | ForEach-Object { "packages/$_.${PackageVersion}.nupkg" } | Sort-Object -CaseSensitive)
        $actualPackageEntries = @($archive.Entries | Where-Object {
            $_.FullName.StartsWith('packages/', [StringComparison]::Ordinal) -and -not $_.FullName.EndsWith('/')
        } | ForEach-Object FullName | Sort-Object -CaseSensitive)
        if (($actualPackageEntries -join "`n") -cne ($expectedPackageEntries -join "`n")) {
            throw 'SDK ZIP must contain exactly the four package archives at their expected paths.'
        }

        Assert-SdkArchiveFileMatches -Archive $archive -EntryPath 'LICENSE' -SourcePath (Join-Path $SourcePath 'LICENSE')
        Assert-SdkArchiveFileMatches -Archive $archive -EntryPath 'THIRD-PARTY-NOTICES.txt' -SourcePath (Join-Path $SourcePath 'THIRD-PARTY-NOTICES.txt')
        foreach ($noticeRoot in $noticeRoots) {
            $sourceDirectory = Join-Path $SourcePath $noticeRoot
            Assert-SdkNoticeDirectoryMatches -Archive $archive -EntryPrefix $noticeRoot -SourceFiles @(Get-ChildItem -LiteralPath $sourceDirectory -File -Force)
        }

        foreach ($id in @('Gubb.Windows', 'Gubb.Wayland', 'Gubb.Build', 'Gubb.UiPilot')) {
            $packagePath = "packages/$id.$PackageVersion.nupkg"
            $archivePackageHash = Get-SdkArchiveEntrySha256 -Archive $archive -EntryPath $packagePath
            if (-not $PackageHashes.ContainsKey($id) -or $archivePackageHash -ine $PackageHashes[$id]) {
                throw "$id nested package archive differs from its verified feed package."
            }

            $packageFile = Open-SdkPackageArchive -Archive $archive -EntryPath $packagePath
            $packages[$id] = $packageFile
            Assert-SdkPackageLicenseAndXml -Archive $packageFile.Archive -Id $id -Version $PackageVersion -SourceLicensePath (Join-Path $SourcePath 'LICENSE')
            Assert-SdkArchiveFileMatches -Archive $packageFile.Archive -EntryPath 'THIRD-PARTY-NOTICES.txt' -SourcePath (Join-Path $SourcePath 'THIRD-PARTY-NOTICES.txt')
        }

        foreach ($id in @('Gubb.Windows', 'Gubb.Wayland')) {
            $runtimePackage = $packages[$id].Archive
            Assert-SdkNoticeDirectoryMatches -Archive $runtimePackage -EntryPrefix 'THIRD-PARTY-NOTICES' -SourceFiles $sourceNotices
            Assert-SdkNoticeDirectoryMatches -Archive $runtimePackage -EntryPrefix 'contentFiles/any/any/THIRD-PARTY-NOTICES' -SourceFiles $sourceNotices
            Assert-SdkNoticeDirectoryMatches -Archive $runtimePackage -EntryPrefix 'tools/Gubb.Build/THIRD-PARTY-NOTICES' -SourceFiles $compilerNotices
            Assert-SdkCompilerInventory -RuntimePackage $runtimePackage -BuildPackage $packages['Gubb.Build'].Archive -RuntimeId $id
        }

        $buildPackage = $packages['Gubb.Build'].Archive
        Assert-SdkNoticeDirectoryMatches -Archive $buildPackage -EntryPrefix 'THIRD-PARTY-NOTICES' -SourceFiles $compilerNotices
        Assert-SdkNoticeDirectoryMatches -Archive $buildPackage -EntryPrefix 'contentFiles/any/any/THIRD-PARTY-NOTICES' -SourceFiles $compilerNotices

        $uiPilotNuspec = Get-SdkPackageNuspec -Archive $packages['Gubb.UiPilot'].Archive
        $dependencies = @($uiPilotNuspec.SelectNodes("//*[local-name()='metadata']/*[local-name()='dependencies']//*[local-name()='dependency']"))
        if ($dependencies.Count -ne 1 -or $dependencies[0].GetAttribute('id') -cne 'Gubb.Windows' -or
            $dependencies[0].GetAttribute('version') -cne "[$PackageVersion]") {
            throw 'Gubb.UiPilot must depend on Gubb.Windows at the exact release version.'
        }
    }
    finally {
        foreach ($packageFile in $packages.Values) {
            $packageFile.Archive.Dispose()
            $packageFile.Buffer.Dispose()
        }
        $archive.Dispose()
    }
}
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

$packageHashes = @{}
foreach ($package in $packages) {
    $packageHashes[[string]$package.Id] = [string]$package.Sha256
}
Assert-SdkDistributionContents -ArchivePath $zipPath -SourcePath $sourceRoot -PackageVersion $Version -PackageHashes $packageHashes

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
