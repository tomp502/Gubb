<#
.SYNOPSIS
Builds and verifies a local Gubb SDK package set and optional SDK ZIP.

.DESCRIPTION
Requires PowerShell 7.4 or later on Windows, the .NET 10 SDK selected by
global.json, Git, and Vulkan SDK glslc. NuGet.org is used for dependencies.
Building Gubb.Hosting.Win32 from source also requires the Windows SDK Desktop
C++ x64 tools, including fxc.exe; packaged consumers use the embedded shaders.
The builder packages local main by default. Use -SourceCommit to select an
exact commit instead.

Use a stable -Version such as 0.8.2 for the public SDK ZIP. Use a fresh, short -FeedRoot
directory outside the repository. The builder writes packages, receipts and
the SDK ZIP there. It does not upload anything.

.EXAMPLE
./tools/Make-NewNuGet.ps1 -Version 0.8.2 -FeedRoot ../GubbRelease

Builds the public SDK from local main and writes the packages and SDK ZIP to
the external GubbRelease directory.

.PARAMETER Version
Package version. Stable x.y.z versions also produce the versioned SDK ZIP.

.PARAMETER FeedRoot
Output directory for local packages, receipts and SDK ZIP. Defaults to the
GubbNuGet directory beside the checkout.

.PARAMETER SourceCommit
Local Git commit or ref to package. Defaults to refs/heads/main.
#>
[CmdletBinding()]
param(
    [string] $Version,
    [string] $FeedRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\GubbNuGet')),
    [string] $SourceCommit = 'refs/heads/main'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$sourceRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$verifierPath = Join-Path $PSScriptRoot 'Make-NewNuGet.Verify.ps1'
if (-not (Test-Path -LiteralPath $verifierPath -PathType Leaf)) { throw "The candidate verifier is missing: $verifierPath" }
. $verifierPath
$packageIds = @($script:GubbSdkPackageIds)
$recognizedPackageIds = @($packageIds + 'Gubb.Testing')
$versionPattern = $script:GubbSdkDevelopmentVersionPattern
$feedRootPath = [System.IO.Path]::GetFullPath($FeedRoot)
$packagesPath = Join-Path $feedRootPath 'packages'
$stagingPath = Join-Path $feedRootPath 'staging'
$receiptsPath = Join-Path $feedRootPath 'receipts'
$runId = [guid]::NewGuid().ToString('N')
$scratchPath = Join-Path $stagingPath "gubb-sdk-$runId"
$candidateFeed = $null
$worktreePath = Join-Path $scratchPath 'source'
$logPath = Join-Path $scratchPath 'logs'
$cachePath = Join-Path $scratchPath 'nuget-packages'
$httpCachePath = Join-Path $scratchPath 'nuget-http-cache'
$verificationPath = Join-Path $scratchPath 'verification'
$nugetConfigPath = Join-Path $scratchPath 'NuGet.Config'
$sdkZipPath = $null
$publishedArchives = [System.Collections.Generic.List[object]]::new()
$rollbackIssues = [System.Collections.Generic.List[string]]::new()
$worktreeAdded = $false
$success = $false
$preserveFailureScratch = $false
$proof = $null
$failureReceiptPath = $null
$failureDiagnosticPath = $null
$lockStream = $null

function Invoke-Git {
    param([Parameter(Mandatory)][string[]] $Arguments)

    $output = & git -C $sourceRoot @Arguments 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw "git $($Arguments -join ' ') failed: $($output -join [Environment]::NewLine)"
    }
    return (($output | Out-String).Trim())
}

function Get-NextVersion {
    param([Parameter(Mandatory)][string] $PackageDirectory)

    $highestSeries = -1L
    $highestRevision = -1L
    if (Test-Path -LiteralPath $PackageDirectory -PathType Container) {
        foreach ($archive in Get-ChildItem -LiteralPath $PackageDirectory -Filter '*.nupkg' -File) {
            $archiveVersion = $null
            foreach ($id in $recognizedPackageIds) {
                $prefix = $id + '.'
                if ($archive.Name.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase) -and $archive.Name.EndsWith('.nupkg', [StringComparison]::OrdinalIgnoreCase)) {
                    $versionLength = $archive.Name.Length - $prefix.Length - '.nupkg'.Length
                    if ($versionLength -le 0) { continue }
                    $archiveVersion = $archive.Name.Substring($prefix.Length, $versionLength)
                    break
                }
            }
            if ($null -eq $archiveVersion -or $archiveVersion -cnotmatch $versionPattern) { continue }
            $series = [long]::Parse($Matches.series, [Globalization.CultureInfo]::InvariantCulture)
            $revision = [long]::Parse($Matches.revision, [Globalization.CultureInfo]::InvariantCulture)
            if ($series -gt $highestSeries -or ($series -eq $highestSeries -and $revision -gt $highestRevision)) {
                $highestSeries = $series
                $highestRevision = $revision
            }
        }
    }
    if ($highestSeries -lt 0) { return '0.1.0-dev.1.1' }
    if ($highestRevision -eq [long]::MaxValue) { throw "No revision remains for series $highestSeries." }
    return "0.1.0-dev.$highestSeries.$($highestRevision + 1)"
}

function Assert-NoTargetCollision {
    param([Parameter(Mandatory)][string] $PackageDirectory, [Parameter(Mandatory)][string] $TargetVersion)

    if (-not (Test-Path -LiteralPath $PackageDirectory -PathType Container)) { return }
    $recognizedIds = ($recognizedPackageIds | ForEach-Object { [regex]::Escape($_) }) -join '|'
    $targetPattern = '(?i)^(' + $recognizedIds + ')\.' + [regex]::Escape($TargetVersion) + '\.nupkg$'
    foreach ($archive in Get-ChildItem -LiteralPath $PackageDirectory -Filter '*.nupkg') {
        if ($archive.Name -match $targetPattern) {
            throw "A package archive already occupies $($archive.FullName); no SDK files were published."
        }
    }
}

function New-CandidateNuGetConfig {
    param(
        [Parameter(Mandatory)][string] $Path,
        [Parameter(Mandatory)][string] $CandidatePath,
        [Parameter(Mandatory)][string] $GlobalPackagesPath
    )

    $document = [System.Xml.XmlDocument]::new()
    $document.AppendChild($document.CreateElement('configuration')) | Out-Null
    $root = $document.DocumentElement
    $sources = $document.CreateElement('packageSources')
    $root.AppendChild($sources) | Out-Null
    $clear = $document.CreateElement('clear')
    $sources.AppendChild($clear) | Out-Null
    $sourceDefinitions = @([pscustomobject]@{ Key = 'GubbCandidate'; Value = $CandidatePath },
                           [pscustomobject]@{ Key = 'nuget.org'; Value = 'https://api.nuget.org/v3/index.json' })
    $useGlobalCache = Test-Path -LiteralPath $GlobalPackagesPath -PathType Container
    if ($useGlobalCache) {
        $sourceDefinitions += [pscustomobject]@{ Key = 'original-global-packages'; Value = $GlobalPackagesPath }
    }
    foreach ($definition in $sourceDefinitions) {
        $source = $document.CreateElement('add')
        $source.SetAttribute('key', $definition.Key)
        $source.SetAttribute('value', $definition.Value)
        $sources.AppendChild($source) | Out-Null
    }
    $mapping = $document.CreateElement('packageSourceMapping')
    $root.AppendChild($mapping) | Out-Null
    $candidateMapping = $document.CreateElement('packageSource')
    $candidateMapping.SetAttribute('key', 'GubbCandidate')
    $mapping.AppendChild($candidateMapping) | Out-Null
    foreach ($id in $packageIds) {
        $pattern = $document.CreateElement('package')
        $pattern.SetAttribute('pattern', $id)
        $candidateMapping.AppendChild($pattern) | Out-Null
    }
    $dependencySourceKeys = @('nuget.org')
    if ($useGlobalCache) { $dependencySourceKeys += 'original-global-packages' }
    foreach ($key in $dependencySourceKeys) {
        $dependencyMapping = $document.CreateElement('packageSource')
        $dependencyMapping.SetAttribute('key', $key)
        $mapping.AppendChild($dependencyMapping) | Out-Null
        $pattern = $document.CreateElement('package')
        $pattern.SetAttribute('pattern', '*')
        $dependencyMapping.AppendChild($pattern) | Out-Null
    }
    $settings = [System.Xml.XmlWriterSettings]::new()
    $settings.Indent = $true
    $writer = [System.Xml.XmlWriter]::Create($Path, $settings)
    try { $document.Save($writer) } finally { $writer.Dispose() }
}

function Invoke-DotNetPack {
    param(
        [Parameter(Mandatory)][string] $Project,
        [Parameter(Mandatory)][string] $LogFile,
        [Parameter()][AllowEmptyCollection()][string[]] $AdditionalArguments = @()
    )

    $arguments = @('pack', $Project, '--configuration', 'Release',
        "-p:RestoreConfigFile=$nugetConfigPath", "-p:PackageVersion=$Version", "-p:RepositoryCommit=$sourceCommit", "-p:SourceRevisionId=$sourceCommit",
        '--output', $candidateFeed) + $AdditionalArguments
    if ($isStableSdk) { $arguments += '-p:ContinuousIntegrationBuild=true' }
    Write-Host "Packing $([System.IO.Path]::GetFileName($Project))"
    Push-Location $worktreePath
    try {
        & dotnet @arguments 2>&1 | Tee-Object -FilePath $LogFile
        if ($LASTEXITCODE -ne 0) { throw "dotnet pack failed for $Project (exit $LASTEXITCODE). See $LogFile" }
    } finally { Pop-Location }
}

function Get-ProofField {
    param([Parameter(Mandatory)] $Object, [Parameter(Mandatory)][string] $Name)
    $property = $Object.PSObject.Properties[$Name]
    if ($null -eq $property) { throw "Verifier proof is missing required field '$Name'." }
    return $property.Value
}

function Test-ScratchWithinStaging {
    $stagingPrefix = [System.IO.Path]::GetFullPath($stagingPath).TrimEnd([System.IO.Path]::DirectorySeparatorChar) + [System.IO.Path]::DirectorySeparatorChar
    $scratchFullPath = [System.IO.Path]::GetFullPath($scratchPath)
    return $scratchFullPath.StartsWith($stagingPrefix, [System.StringComparison]::OrdinalIgnoreCase)
}

try {
    if (-not (Test-Path -LiteralPath $sourceRoot -PathType Container)) { throw "Source root not found: $sourceRoot" }
    # Capture main once; all package builds and proof inputs use this immutable commit.
    $sourceCommit = Invoke-Git -Arguments @('rev-parse', '--verify', '--end-of-options', "$SourceCommit^{commit}")
    if ($sourceCommit -notmatch '^[0-9a-f]{40,64}$') { throw "Could not resolve source commit '$SourceCommit': $sourceCommit" }

    if ($Version) {
        if ($Version -cnotmatch '\A(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\z' -and $Version -cnotmatch $versionPattern) { throw "Version must be a stable x.y.z or canonical 0.1.0-dev.<series>.<revision>: $Version" }
        $isStableSdk = $Version -cnotmatch '-'
    } else {
        $Version = Get-NextVersion -PackageDirectory $packagesPath
        $isStableSdk = $false
    }
    $sdkZipPath = Join-Path $feedRootPath "Gubb-SDK-$Version.zip"
    $candidateFeed = if ($isStableSdk) { Join-Path $scratchPath 'kit/packages' } else { Join-Path $scratchPath 'candidate' }
    Assert-NoTargetCollision -PackageDirectory $packagesPath -TargetVersion $Version
    if ($isStableSdk -and (Test-Path -LiteralPath $sdkZipPath)) { throw "SDK archive path is already occupied; no SDK files were published: $sdkZipPath" }

    New-Item -ItemType Directory -Path $scratchPath -Force | Out-Null
    New-Item -ItemType Directory -Path $candidateFeed, $logPath, $verificationPath -Force | Out-Null
    $globalPackagesPath = if ($env:NUGET_PACKAGES) { [System.IO.Path]::GetFullPath($env:NUGET_PACKAGES) } else { Join-Path $env:USERPROFILE '.nuget\packages' }
    New-CandidateNuGetConfig -Path $nugetConfigPath -CandidatePath $candidateFeed -GlobalPackagesPath $globalPackagesPath

    $worktreeOutput = & git -c core.longpaths=true -C $sourceRoot worktree add --detach $worktreePath $sourceCommit 2>&1
    if ($LASTEXITCODE -ne 0) { throw "Could not create detached source worktree: $($worktreeOutput -join [Environment]::NewLine)" }
    $worktreeAdded = $true
    $dirty = & git -C $worktreePath status --porcelain 2>&1
    if ($LASTEXITCODE -ne 0 -or $dirty) { throw "Detached package source is not clean: $($dirty -join [Environment]::NewLine)" }

    $previousEnvironment = @{
        NUGET_PACKAGES = $env:NUGET_PACKAGES
        NUGET_HTTP_CACHE_PATH = $env:NUGET_HTTP_CACHE_PATH
        MSBUILDDISABLENODEREUSE = $env:MSBUILDDISABLENODEREUSE
    }
    New-Item -ItemType Directory -Path $cachePath, $httpCachePath | Out-Null
    $env:NUGET_PACKAGES = $cachePath
    $env:NUGET_HTTP_CACHE_PATH = $httpCachePath
    $env:MSBUILDDISABLENODEREUSE = '1'
    try {
        Invoke-DotNetPack -Project (Join-Path $worktreePath 'tools/Gubb.Packaging.Windows/Gubb.Packaging.Windows.csproj') -LogFile (Join-Path $logPath 'pack-windows.log') -AdditionalArguments @()
        Invoke-DotNetPack -Project (Join-Path $worktreePath 'tools/Gubb.Packaging.Linux/Gubb.Packaging.Linux.csproj') -LogFile (Join-Path $logPath 'pack-linux.log') -AdditionalArguments @('-r', 'linux-x64')
        Invoke-DotNetPack -Project (Join-Path $worktreePath 'tools/Gubb.Build/Gubb.Build.csproj') -LogFile (Join-Path $logPath 'pack-build.log') -AdditionalArguments @()
        Invoke-DotNetPack -Project (Join-Path $worktreePath 'tools/Gubb.Packaging.UiPilot.Windows/Gubb.Packaging.UiPilot.Windows.csproj') -LogFile (Join-Path $logPath 'pack-uipilot.log') -AdditionalArguments @()

        if (-not (Get-Command Test-GubbSdkCandidate -CommandType Function -ErrorAction SilentlyContinue)) {
            throw 'Make-NewNuGet.Verify.ps1 did not define Test-GubbSdkCandidate.'
        }
        Push-Location $worktreePath
        try {
            $verificationFeed = $candidateFeed
            $preparedStarter = $null
            $sdkArchiveProof = $null
            if ($isStableSdk) {
                Add-Type -AssemblyName System.IO.Compression.FileSystem
                $kitRoot = Join-Path $scratchPath 'kit'
                $kitStarter = Join-Path $kitRoot 'starter'
                New-Item -ItemType Directory -Path $kitStarter | Out-Null
                New-GubbPreparedStarter -SourceRoot $worktreePath -Destination $kitStarter -Version $Version | Out-Null
                $sdkReadme = Get-Content -LiteralPath (Join-Path $worktreePath 'tools/SDK-README.md') -Raw
                $versionMatch = [regex]::Match($sdkReadme, '(?m)^# Gubb SDK ([0-9]+\.[0-9]+\.[0-9]+)\r?$')
                if (-not $versionMatch.Success) { throw 'SDK README is missing its stable version heading.' }
                $sdkReadme = $sdkReadme.Replace($versionMatch.Groups[1].Value, $Version)
                Set-Content -LiteralPath (Join-Path $kitRoot 'README.md') -Value $sdkReadme -NoNewline
                Copy-Item -LiteralPath (Join-Path $worktreePath 'LICENSE') -Destination $kitRoot
                Copy-Item -LiteralPath (Join-Path $worktreePath 'THIRD-PARTY-NOTICES.txt') -Destination $kitRoot
                foreach ($noticeRoot in @('src/Gubb.Assets/THIRD-PARTY-NOTICES', 'src/Gubb.Html/THIRD-PARTY-NOTICES', 'src/Gubb.Rendering.Text/THIRD-PARTY-NOTICES')) {
                    $sourceNotices = Join-Path $worktreePath $noticeRoot
                    if (-not (Test-Path -LiteralPath $sourceNotices -PathType Container)) { throw "SDK notice directory is missing: $sourceNotices" }
                    $targetNotices = Join-Path $kitRoot $noticeRoot
                    New-Item -ItemType Directory -Path $targetNotices -Force | Out-Null
                    Get-ChildItem -LiteralPath $sourceNotices -Force | Copy-Item -Destination $targetNotices -Recurse -Force
                }

                $zipStagePath = Join-Path $scratchPath "Gubb-SDK-$Version.zip"
                [System.IO.Compression.ZipFile]::CreateFromDirectory($kitRoot, $zipStagePath)
                $extractedRoot = Join-Path $scratchPath 'sdk-extracted'
                [System.IO.Directory]::CreateDirectory($extractedRoot) | Out-Null
                [System.IO.Compression.ZipFile]::ExtractToDirectory($zipStagePath, $extractedRoot)
                $stagedFiles = @(Get-ChildItem -LiteralPath $kitRoot -File -Recurse -Force | ForEach-Object { $_.FullName.Substring($kitRoot.Length).TrimStart('\', '/') } | Sort-Object)
                $extractedFiles = @(Get-ChildItem -LiteralPath $extractedRoot -File -Recurse -Force | ForEach-Object { $_.FullName.Substring($extractedRoot.Length).TrimStart('\', '/') } | Sort-Object)
                if (($stagedFiles -join "`n") -cne ($extractedFiles -join "`n")) { throw 'Extracted SDK ZIP file list differs from its staged kit.' }
                foreach ($relative in $stagedFiles) {
                    $stagedFile = Join-Path $kitRoot $relative
                    $extractedFile = Join-Path $extractedRoot $relative
                    if ((Get-FileHash -LiteralPath $stagedFile -Algorithm SHA256).Hash -cne (Get-FileHash -LiteralPath $extractedFile -Algorithm SHA256).Hash) { throw "Extracted SDK ZIP content differs at '$relative'." }
                }
                $verificationFeed = Join-Path $extractedRoot 'packages'
                $preparedStarter = Join-Path $extractedRoot 'starter'
                New-CandidateNuGetConfig -Path $nugetConfigPath -CandidatePath $verificationFeed -GlobalPackagesPath $globalPackagesPath
                $sdkArchiveProof = [pscustomobject]@{ Name = [IO.Path]::GetFileName($zipStagePath); Sha256 = (Get-FileHash -LiteralPath $zipStagePath -Algorithm SHA256).Hash }
            }
            $proof = Test-GubbSdkCandidate -SourceRoot $worktreePath -CandidateFeed $verificationFeed -Version $Version -Commit $sourceCommit -VerificationRoot $verificationPath -NuGetConfig $nugetConfigPath -LogRoot $logPath -PreparedStarter $preparedStarter
        } finally { Pop-Location }
        $verifiedPackages = @(Get-ProofField -Object $proof -Name 'Packages')
        $consumers = Get-ProofField -Object $proof -Name 'Consumers'
        $driver = Get-ProofField -Object $proof -Name 'Driver'
        if ($verifiedPackages.Count -ne $packageIds.Count) { throw "Verifier returned $($verifiedPackages.Count) packages; expected exactly $($packageIds.Count)." }

        $seenIds = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
        foreach ($package in $verifiedPackages) {
            foreach ($field in @('Id', 'Version', 'SourceCommit', 'ArchiveName', 'Sha256')) {
                if ($null -eq $package.PSObject.Properties[$field]) { throw "Verifier package is missing '$field'." }
            }
            if ($package.Id -notin $packageIds -or -not $seenIds.Add([string]$package.Id)) { throw "Verifier returned unexpected or duplicate package id '$($package.Id)'." }
            if ($package.Version -cne $Version -or $package.SourceCommit -cne $sourceCommit) { throw "Verifier package $($package.Id) has a mismatched version or source commit." }
            if ([System.IO.Path]::GetFileName([string]$package.ArchiveName) -cne [string]$package.ArchiveName) { throw "Verifier returned a non-local archive name: $($package.ArchiveName)" }
            $expectedArchiveName = [string]$package.Id + ".$Version.nupkg"
            if ([string]$package.ArchiveName -ine $expectedArchiveName) { throw "Verifier returned an unexpected archive name for $($package.Id): $($package.ArchiveName)" }
            if ($package.Sha256 -notmatch '^[0-9a-fA-F]{64}$') { throw "Verifier returned an invalid SHA-256 for $($package.Id)." }
            $candidateArchive = Join-Path $verificationFeed $package.ArchiveName
            if (-not (Test-Path -LiteralPath $candidateArchive -PathType Leaf)) { throw "Verified package archive is missing: $candidateArchive" }
            $actualHash = (Get-FileHash -LiteralPath $candidateArchive -Algorithm SHA256).Hash
            if ($actualHash -ine $package.Sha256) { throw "Verified package hash changed for $($package.Id)." }
        }
        foreach ($id in $packageIds) { if (-not $seenIds.Contains($id)) { throw "Verifier omitted required package $id." } }

        $stamp = [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss-fff', [Globalization.CultureInfo]::InvariantCulture)
        $receiptName = "sdk-$Version-$stamp"
        $receiptFinalPath = Join-Path $receiptsPath $receiptName
        $receiptTempPath = Join-Path $scratchPath 'receipt'
        New-Item -ItemType Directory -Path $receiptTempPath | Out-Null
        $receiptProof = [ordered]@{
            Version = $Version
            SourceCommit = $sourceCommit
            CreatedUtc = [DateTime]::UtcNow.ToString('o', [Globalization.CultureInfo]::InvariantCulture)
            Packages = $verifiedPackages
            Consumers = $consumers
            Driver = $driver
            SdkArchive = $sdkArchiveProof
        }
        $proofJson = $receiptProof | ConvertTo-Json -Depth 40
        [System.IO.File]::WriteAllText((Join-Path $receiptTempPath 'proof.json'), $proofJson + [Environment]::NewLine, [System.Text.UTF8Encoding]::new($false))
        Copy-Item -LiteralPath $logPath -Destination (Join-Path $receiptTempPath 'logs') -Recurse

        New-Item -ItemType Directory -Path $packagesPath, $receiptsPath -Force | Out-Null
        $lockPath = Join-Path $feedRootPath '.gubb-sdk-publication.lock'
        $lockDeadline = [DateTime]::UtcNow.AddSeconds(30)
        while ($null -eq $lockStream -and [DateTime]::UtcNow -lt $lockDeadline) {
            try { $lockStream = [System.IO.File]::Open($lockPath, [System.IO.FileMode]::OpenOrCreate, [System.IO.FileAccess]::ReadWrite, [System.IO.FileShare]::None) }
            catch [System.IO.IOException] { Start-Sleep -Milliseconds 200 }
        }
        if ($null -eq $lockStream) { throw "Could not acquire SDK feed publication lock: $lockPath" }
        Assert-NoTargetCollision -PackageDirectory $packagesPath -TargetVersion $Version
        if ($isStableSdk -and (Test-Path -LiteralPath $sdkZipPath)) { throw "SDK archive path is already occupied; no SDK files were published: $sdkZipPath" }

        foreach ($package in $verifiedPackages) {
            $sourceArchive = Join-Path $verificationFeed $package.ArchiveName
            $targetArchive = Join-Path $packagesPath $package.ArchiveName
            $temporaryArchive = Join-Path $packagesPath ('.' + $package.ArchiveName + '.' + $runId + '.partial')
            try {
                [System.IO.File]::Copy($sourceArchive, $temporaryArchive, $false)
                if ((Get-FileHash -LiteralPath $temporaryArchive -Algorithm SHA256).Hash -ine $package.Sha256) { throw "Copied package hash mismatch: $($package.Id)" }
                [System.IO.File]::Move($temporaryArchive, $targetArchive)
                $publishedArchives.Add([pscustomobject]@{ Path = $targetArchive; Sha256 = [string]$package.Sha256 })
            } finally {
                if (Test-Path -LiteralPath $temporaryArchive -PathType Leaf) { [System.IO.File]::Delete($temporaryArchive) }
            }
        }
        if ($isStableSdk) {
            $sourceZip = Join-Path $scratchPath "Gubb-SDK-$Version.zip"
            $temporaryZip = Join-Path $feedRootPath ('.Gubb-SDK-' + $Version + '.' + $runId + '.partial')
            try {
                [IO.File]::Copy($sourceZip, $temporaryZip, $false)
                if ((Get-FileHash -LiteralPath $temporaryZip -Algorithm SHA256).Hash -ine $sdkArchiveProof.Sha256) { throw 'Copied SDK ZIP hash mismatch.' }
                [IO.File]::Move($temporaryZip, $sdkZipPath)
                $publishedArchives.Add([pscustomobject]@{ Path = $sdkZipPath; Sha256 = [string]$sdkArchiveProof.Sha256 })
            } finally {
                if (Test-Path -LiteralPath $temporaryZip -PathType Leaf) { [IO.File]::Delete($temporaryZip) }
            }
        }
        if (Test-Path -LiteralPath $receiptFinalPath) { throw "Receipt already exists: $receiptFinalPath" }
        [System.IO.Directory]::Move($receiptTempPath, $receiptFinalPath)
        $success = $true
        Write-Host "Published Gubb SDK $Version from $sourceCommit"
        Write-Host "Packages: $packagesPath"
        Write-Host "Receipt: $(Join-Path $receiptFinalPath 'proof.json')"
    } catch {
        if ($null -ne $lockStream) {
            foreach ($published in $publishedArchives) {
                try {
                    if (Test-Path -LiteralPath $published.Path -PathType Leaf) {
                        if ((Get-FileHash -LiteralPath $published.Path -Algorithm SHA256).Hash -ieq $published.Sha256) {
                            [System.IO.File]::Delete($published.Path)
                        } else {
                            $rollbackIssues.Add("Kept changed archive during rollback: $($published.Path)")
                        }
                    }
                } catch {
                    $rollbackIssues.Add("Could not roll back $($published.Path): $($_.Exception.Message)")
                }
            }
        }
        throw
    } finally {
        foreach ($name in $previousEnvironment.Keys) {
            $value = $previousEnvironment[$name]
            if ($null -eq $value) { Remove-Item -LiteralPath "Env:$name" -ErrorAction SilentlyContinue }
            else { Set-Item -LiteralPath "Env:$name" -Value $value }
        }
    }
} catch {
    $failure = $_
    if (Test-Path -LiteralPath $scratchPath -PathType Container) {
        $stamp = [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss-fff', [Globalization.CultureInfo]::InvariantCulture)
        $failureReceiptPath = Join-Path $receiptsPath "sdk-$Version-$stamp-failed"
        $failureText = $failure.ToString()
        if ($rollbackIssues.Count -gt 0) { $failureText += "`nRollback issues:`n - " + ($rollbackIssues -join "`n - ") }
        $diagnosticPath = $failureReceiptPath
        try {
            New-Item -ItemType Directory -Path $receiptsPath -Force | Out-Null
            New-Item -ItemType Directory -Path $failureReceiptPath | Out-Null
            foreach ($name in @('logs', 'NuGet.Config')) {
                $source = Join-Path $scratchPath $name
                if (Test-Path -LiteralPath $source) { Copy-Item -LiteralPath $source -Destination $failureReceiptPath -Recurse -ErrorAction Stop }
            }
            if ($null -ne $proof) {
                [System.IO.File]::WriteAllText((Join-Path $failureReceiptPath 'candidate-proof.json'), ($proof | ConvertTo-Json -Depth 40) + [Environment]::NewLine, [System.Text.UTF8Encoding]::new($false))
            }
            [System.IO.File]::WriteAllText((Join-Path $failureReceiptPath 'failure.txt'), $failureText, [System.Text.UTF8Encoding]::new($false))
        } catch {
            $receiptError = $_.Exception.Message
            $failureText += "`nCould not place failure receipt at $failureReceiptPath`: $receiptError"
            $diagnosticPath = Join-Path $stagingPath "gubb-sdk-$runId-failed"
            try {
                New-Item -ItemType Directory -Path $diagnosticPath | Out-Null
                foreach ($name in @('logs', 'NuGet.Config')) {
                    $source = Join-Path $scratchPath $name
                    if (Test-Path -LiteralPath $source) { Copy-Item -LiteralPath $source -Destination $diagnosticPath -Recurse -ErrorAction Stop }
                }
                if ($null -ne $proof) {
                    [System.IO.File]::WriteAllText((Join-Path $diagnosticPath 'candidate-proof.json'), ($proof | ConvertTo-Json -Depth 40) + [Environment]::NewLine, [System.Text.UTF8Encoding]::new($false))
                }
                [System.IO.File]::WriteAllText((Join-Path $diagnosticPath 'failure.txt'), $failureText, [System.Text.UTF8Encoding]::new($false))
            } catch {
                $diagnosticPath = $scratchPath
                $failureText += "`nCould not copy diagnostics to staging: $($_.Exception.Message)"
                [System.IO.File]::WriteAllText((Join-Path $scratchPath 'failure.txt'), $failureText, [System.Text.UTF8Encoding]::new($false))
                $preserveFailureScratch = $true
            }
        }
        $failureDiagnosticPath = $diagnosticPath
        Write-Error "SDK packaging failed. Diagnostics: $diagnosticPath`n$failureText"
    } else {
        Write-Error $failure
    }
} finally {
    $preserveScratch = $preserveFailureScratch
    $scratchIsSafe = Test-ScratchWithinStaging
    if ($null -ne $lockStream) { $lockStream.Dispose() }
    if (-not $scratchIsSafe) {
        Write-Warning "Scratch cleanup refused outside the selected staging directory: $scratchPath"
        $preserveScratch = $true
    }
    if ($scratchIsSafe -and $worktreeAdded -and (Test-Path -LiteralPath $worktreePath -PathType Container)) {
        $removeOutput = & git -c core.longpaths=true -C $sourceRoot worktree remove --force $worktreePath 2>&1
        $removeExitCode = $LASTEXITCODE
        if ($removeExitCode -ne 0) {
            $removeText = "git worktree remove exited $removeExitCode`n" + ($removeOutput -join [Environment]::NewLine)
            $removeLog = Join-Path $logPath 'worktree-cleanup.log'
            [System.IO.File]::WriteAllText($removeLog, $removeText, [System.Text.UTF8Encoding]::new($false))

            $registeredPaths = & git -c core.longpaths=true -C $sourceRoot worktree list --porcelain 2>&1
            $listExitCode = $LASTEXITCODE
            $expectedWorktree = [System.IO.Path]::GetFullPath($worktreePath).TrimEnd([System.IO.Path]::DirectorySeparatorChar)
            $isRegistered = $false
            if ($listExitCode -eq 0) {
                foreach ($line in $registeredPaths) {
                    if ($line -like 'worktree *') {
                        $registeredPath = [System.IO.Path]::GetFullPath($line.Substring(9)).TrimEnd([System.IO.Path]::DirectorySeparatorChar)
                        if ($registeredPath.Equals($expectedWorktree, [System.StringComparison]::OrdinalIgnoreCase)) { $isRegistered = $true; break }
                    }
                }
            }

            $expectedScratchSource = [System.IO.Path]::GetFullPath((Join-Path $scratchPath 'source')).TrimEnd([System.IO.Path]::DirectorySeparatorChar)
            if ($listExitCode -eq 0 -and -not $isRegistered -and
                $expectedWorktree.Equals($expectedScratchSource, [System.StringComparison]::OrdinalIgnoreCase) -and
                (Test-ScratchWithinStaging)) {
                try {
                    Remove-Item -LiteralPath $expectedWorktree -Recurse -Force -ErrorAction Stop
                } catch {
                    $removeText += "`nScoped PowerShell cleanup also failed: $($_.Exception.Message)"
                    [System.IO.File]::WriteAllText($removeLog, $removeText, [System.Text.UTF8Encoding]::new($false))
                    $preserveScratch = $true
                }
            } else {
                $listing = if ($listExitCode -eq 0) { $registeredPaths -join [Environment]::NewLine } else { "git worktree list exited $listExitCode`n$($registeredPaths -join [Environment]::NewLine)" }
                $removeText += "`nWorktree registration remains or could not be checked; left scratch intact.`n$listing"
                [System.IO.File]::WriteAllText($removeLog, $removeText, [System.Text.UTF8Encoding]::new($false))
                $preserveScratch = $true
            }

            $retainedLogs = if ($success) { Join-Path $receiptFinalPath 'logs' } elseif ($failureDiagnosticPath) { Join-Path $failureDiagnosticPath 'logs' } else { $null }
            if ($retainedLogs -and (Test-Path -LiteralPath $retainedLogs -PathType Container)) {
                try {
                    Copy-Item -LiteralPath $removeLog -Destination (Join-Path $retainedLogs 'worktree-cleanup.log') -Force -ErrorAction Stop
                } catch {
                    $preserveScratch = $true
                    Write-Warning "Could not retain the Git cleanup diagnostic with the receipt. Scratch remains at $scratchPath"
                }
            }
            Write-Warning "git worktree remove failed for the task scratch path. See $removeLog"
        }
    }
    if (-not $preserveScratch) {
        if (Test-Path -LiteralPath $scratchPath -PathType Container) { Remove-Item -LiteralPath $scratchPath -Recurse -Force }
    }
}

if (-not $success) { exit 1 }
