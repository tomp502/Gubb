[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Validate', 'Push', 'VerifyFeed')][string] $Action,
    [Parameter(Mandatory)][string] $Version,
    [Parameter(Mandatory)][string] $AssetDirectory,
    [Parameter()][string] $FeedUrl,
    [Parameter()][string] $ApiKey,
    [Parameter()][string] $ExpectedCommit
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if ($Version -cnotmatch '\A(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\z') {
    throw 'Version must be stable x.y.z.'
}

$assetRoot = [IO.Path]::GetFullPath($AssetDirectory)
$packageIds = @('Gubb.Windows', 'Gubb.Wayland', 'Gubb.Build', 'Gubb.UiPilot')
$expectedProjectUrl = 'https://github.com/tomp502/Gubb'
$manifestPath = Join-Path $assetRoot 'manifest.json'
$sumsPath = Join-Path $assetRoot 'SHA256SUMS.txt'
$zipPath = Join-Path $assetRoot "Gubb-SDK-$Version.zip"

function Get-PackageRecord {
    param([Parameter(Mandatory)] $Manifest, [Parameter(Mandatory)][string] $Id)

    $matches = @($Manifest.Packages | Where-Object { $_.Id -ceq $Id })
    if ($matches.Count -ne 1) { throw "Manifest must contain exactly one $Id package." }
    return $matches[0]
}

function Get-ArchiveContentMap {
    param([Parameter(Mandatory)][string] $Path)

    $archive = [IO.Compression.ZipFile]::OpenRead($Path)
    try {
        $content = [ordered]@{}
        foreach ($entry in ($archive.Entries | Where-Object {
            -not $_.FullName.EndsWith('/') -and $_.FullName -ine '.signature.p7s'
        } | Sort-Object FullName)) {
            $stream = $entry.Open()
            try { $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) }
            finally { $stream.Dispose() }
            $content[$entry.FullName] = $hash
        }
        return $content
    }
    finally {
        $archive.Dispose()
    }
}

function Assert-PackageContentMatches {
    param([Parameter(Mandatory)][string] $ExpectedPath, [Parameter(Mandatory)][string] $ActualPath, [Parameter(Mandatory)][string] $Id)

    $expected = Get-ArchiveContentMap -Path $ExpectedPath
    $actual = Get-ArchiveContentMap -Path $ActualPath
    if (($expected.Keys -join "`n") -cne ($actual.Keys -join "`n")) { throw "$Id feed package contents differ from the checked release asset." }
    foreach ($name in $expected.Keys) {
        if ($expected[$name] -cne $actual[$name]) { throw "$Id feed package content differs at $name." }
    }
}

function Assert-PackageMetadata {
    param([Parameter(Mandatory)][string] $PackagePath, [Parameter(Mandatory)][string] $Id, [Parameter(Mandatory)][string] $Commit)

    $record = Read-GubbNuGetArchive -Path $PackagePath -ExpectedId $Id -ExpectedVersion $Version -ExpectedCommit $Commit
    $archive = [IO.Compression.ZipFile]::OpenRead($PackagePath)
    try {
        foreach ($requiredFile in @('README.md', 'icon.png')) {
            if ($null -eq $archive.GetEntry($requiredFile)) { throw "$Id package is missing $requiredFile." }
        }
        if ($null -eq $archive.GetEntry('LICENSE') -and $null -eq $archive.GetEntry('LICENSE/LICENSE')) {
            throw "$Id package is missing its GPL license file."
        }
        $nuspec = @($archive.Entries | Where-Object { $_.FullName -match '(^|/)[^/]+\.nuspec$' })
        $reader = [IO.StreamReader]::new($nuspec[0].Open())
        try { [xml] $document = $reader.ReadToEnd() } finally { $reader.Dispose() }
        $metadata = $document.SelectSingleNode("//*[local-name()='metadata']")
        $license = $metadata.SelectSingleNode("*[local-name()='license']")
        $readme = $metadata.SelectSingleNode("*[local-name()='readme']")
        $icon = $metadata.SelectSingleNode("*[local-name()='icon']")
        $projectUrl = $metadata.SelectSingleNode("*[local-name()='projectUrl']")
        $tags = $metadata.SelectSingleNode("*[local-name()='tags']")
        if ($null -eq $license -or $license.GetAttribute('type') -cne 'expression' -or $license.InnerText -cne 'GPL-3.0-only') {
            throw "$Id package must declare GPL-3.0-only as its license expression."
        }
        if ($null -eq $readme -or $readme.InnerText -cne 'README.md' -or $null -eq $icon -or $icon.InnerText -cne 'icon.png') {
            throw "$Id package must declare README.md and icon.png package metadata."
        }
        if ($null -eq $projectUrl -or $projectUrl.InnerText.TrimEnd('/') -cne $expectedProjectUrl) {
            throw "$Id package project URL must be $expectedProjectUrl."
        }
        if ($null -eq $tags -or [string]::IsNullOrWhiteSpace($tags.InnerText)) {
            throw "$Id package must include NuGet tags."
        }
    }
    finally {
        $archive.Dispose()
    }
    return $record
}

function Read-And-VerifyAssets {
    param([Parameter(Mandatory)][string] $PackageDirectory)

    if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf) -or
        -not (Test-Path -LiteralPath $sumsPath -PathType Leaf) -or
        -not (Test-Path -LiteralPath $zipPath -PathType Leaf)) {
        throw 'Release download must contain the SDK ZIP, manifest.json and SHA256SUMS.txt.'
    }

    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    if ($manifest.Version -cne $Version -or $manifest.Archive -cne [IO.Path]::GetFileName($zipPath)) {
        throw 'Release manifest version or archive name mismatch.'
    }
    if ($manifest.SourceCommit -cnotmatch '\A[0-9a-fA-F]{40}\z') { throw 'Release manifest source commit is invalid.' }
    if ([string]::IsNullOrWhiteSpace($ExpectedCommit) -or $ExpectedCommit -cnotmatch '\A[0-9a-fA-F]{40}\z') {
        throw 'ExpectedCommit must be the full commit checked from the release tag.'
    }
    if ($manifest.SourceCommit -ine $ExpectedCommit) { throw 'Release manifest commit does not match the checked release tag.' }

    $zipHash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToUpperInvariant()
    if ($zipHash -ine $manifest.Sha256) { throw 'SDK ZIP checksum differs from manifest.json.' }
    $sumLine = "$($manifest.Sha256)  $($manifest.Archive)"
    if (@(Get-Content -LiteralPath $sumsPath | Where-Object { $_ -ceq $sumLine }).Count -ne 1) {
        throw 'SHA256SUMS.txt must contain exactly the manifest SDK ZIP checksum line.'
    }

    $actualIds = @($manifest.Packages | ForEach-Object Id | Sort-Object)
    if (($actualIds -join ',') -cne (($packageIds | Sort-Object) -join ',')) {
        throw 'Manifest must contain exactly the four Gubb package identities.'
    }

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead($zipPath)
    try {
        foreach ($id in $packageIds) {
            $package = Get-PackageRecord -Manifest $manifest -Id $id
            $expectedArchiveName = "$id.$Version.nupkg"
            if ($package.Archive -cne $expectedArchiveName -or $package.Sha256 -cnotmatch '\A[0-9a-fA-F]{64}\z') {
                throw "Manifest archive identity or hash is invalid for $id."
            }
            $entry = $archive.GetEntry("packages/$expectedArchiveName")
            if ($null -eq $entry) { throw "SDK ZIP is missing packages/$expectedArchiveName." }
            $destination = Join-Path $PackageDirectory $expectedArchiveName
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $destination)
            $record = Assert-PackageMetadata -PackagePath $destination -Id $id -Commit $manifest.SourceCommit
            if ($record.Sha256 -ine $package.Sha256) { throw "$id package checksum differs from the release manifest." }
        }
    }
    finally {
        $archive.Dispose()
    }
    return $manifest
}

if ($Action -eq 'Validate') {
    . (Join-Path $PSScriptRoot 'Make-NewNuGet.Verify.ps1')
    $validationRoot = Join-Path ([IO.Path]::GetTempPath()) ("gubb-nuget-validate-$([guid]::NewGuid().ToString('N'))")
    New-Item -ItemType Directory -Path $validationRoot | Out-Null
    try {
        $verified = Read-And-VerifyAssets -PackageDirectory $validationRoot
        Write-Host "Validated $($verified.Packages.Count) packages for v$Version at $($verified.SourceCommit)."
    }
    finally { Remove-Item -LiteralPath $validationRoot -Recurse -Force -ErrorAction SilentlyContinue }
    exit 0
}

if ([string]::IsNullOrWhiteSpace($FeedUrl)) { throw 'FeedUrl is required for Push and VerifyFeed.' }

if ($Action -eq 'Push') {
    if ([string]::IsNullOrWhiteSpace($ApiKey)) { throw 'ApiKey is required for package upload.' }
    if ($FeedUrl -cnotin @('https://api.nuget.org/v3/index.json', 'https://apiint.nugettest.org/v3/index.json')) {
        throw 'Push is restricted to the configured NuGet production and test feeds.'
    }
    if ($FeedUrl -ceq 'https://api.nuget.org/v3/index.json' -and $Version -ceq '0.8.2') {
        throw 'Production upload of 0.8.2 is explicitly disabled.'
    }
    . (Join-Path $PSScriptRoot 'Make-NewNuGet.Verify.ps1')
    $uploadRoot = Join-Path ([IO.Path]::GetTempPath()) ("gubb-nuget-upload-$([guid]::NewGuid().ToString('N'))")
    New-Item -ItemType Directory -Path $uploadRoot | Out-Null
    try {
        $manifest = Read-And-VerifyAssets -PackageDirectory $uploadRoot
        foreach ($id in @('Gubb.Windows', 'Gubb.Wayland', 'Gubb.Build', 'Gubb.UiPilot')) {
            $packageName = "$id.$Version.nupkg"
            $packagePath = Join-Path $uploadRoot $packageName
            # Do not skip duplicates or retry: after a partial upload, rerunning stops at the first occupied version.
            & dotnet nuget push $packagePath --source $FeedUrl --api-key $ApiKey --no-symbols 2>&1 | Write-Host
            if ($LASTEXITCODE -ne 0) { throw "NuGet rejected $id $Version (exit $LASTEXITCODE). No package was retried." }
        }
    }
    finally {
        Remove-Item -LiteralPath $uploadRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
    exit 0
}

if ($Action -eq 'VerifyFeed') {
    if ($FeedUrl -cnotin @('https://api.nuget.org/v3/index.json', 'https://apiint.nugettest.org/v3/index.json') -and
        -not (Test-Path -LiteralPath $FeedUrl -PathType Container)) {
        throw 'VerifyFeed accepts a configured NuGet feed or a local package directory.'
    }
    . (Join-Path $PSScriptRoot 'Make-NewNuGet.Verify.ps1')
    $verificationRoot = Join-Path ([IO.Path]::GetTempPath()) ("gubb-nuget-restore-$([guid]::NewGuid().ToString('N'))")
    $packageCache = Join-Path $verificationRoot 'packages'
    $projectDirectory = Join-Path $verificationRoot 'consumer'
    $sourceFeed = Join-Path $verificationRoot 'source-packages'
    New-Item -ItemType Directory -Path $projectDirectory, $sourceFeed, $packageCache | Out-Null
    $savedPackages = $env:NUGET_PACKAGES
    try {
        $manifest = Read-And-VerifyAssets -PackageDirectory $sourceFeed
        $configPath = Join-Path $projectDirectory 'NuGet.Config'
        $config = if ($FeedUrl -ceq 'https://api.nuget.org/v3/index.json') {
@"
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources><clear /><add key="nuget.org" value="https://api.nuget.org/v3/index.json" /></packageSources>
  <packageSourceMapping><packageSource key="nuget.org"><package pattern="*" /></packageSource></packageSourceMapping>
</configuration>
"@
        } else {
@"
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources><clear /><add key="SelectedFeed" value="$FeedUrl" /><add key="nuget.org" value="https://api.nuget.org/v3/index.json" /></packageSources>
  <packageSourceMapping>
    <packageSource key="SelectedFeed">
      <package pattern="Gubb.Windows" /><package pattern="Gubb.Wayland" /><package pattern="Gubb.Build" /><package pattern="Gubb.UiPilot" />
    </packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
"@
        }
        Set-Content -LiteralPath $configPath -Value $config -Encoding utf8
        $env:NUGET_PACKAGES = $packageCache
        $deadline = [DateTime]::UtcNow.AddMinutes(10)
        do {
            Remove-Item -LiteralPath $packageCache -Recurse -Force -ErrorAction SilentlyContinue
            New-Item -ItemType Directory -Path $packageCache | Out-Null
            $toolPath = Join-Path $verificationRoot 'tools'
            Remove-Item -LiteralPath $toolPath -Recurse -Force -ErrorAction SilentlyContinue
            $restoreSucceeded = $true
            foreach ($restore in @(
                [pscustomobject]@{ Name = 'Windows-and-UiPilot'; TargetFramework = 'net10.0-windows7.0'; Ids = @('Gubb.Windows', 'Gubb.UiPilot') },
                [pscustomobject]@{ Name = 'Wayland'; TargetFramework = 'net10.0'; Ids = @('Gubb.Wayland') }
            )) {
                $restoreDirectory = Join-Path $projectDirectory $restore.Name
                New-Item -ItemType Directory -Path $restoreDirectory -Force | Out-Null
                $projectPath = Join-Path $restoreDirectory "$($restore.Name).csproj"
                $references = ($restore.Ids | ForEach-Object { '    <PackageReference Include="{0}" Version="[{1}]" />' -f $_, $Version }) -join [Environment]::NewLine
                $restoreProject = '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>{0}</TargetFramework><ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally></PropertyGroup><ItemGroup>{1}</ItemGroup></Project>' -f $restore.TargetFramework, $references
                Set-Content -LiteralPath $projectPath -Value $restoreProject -Encoding utf8
                & dotnet restore $projectPath --configfile $configPath --packages $packageCache --force --no-cache 2>&1 | Write-Host
                if ($LASTEXITCODE -ne 0) { $restoreSucceeded = $false; break }
            }

            if ($restoreSucceeded) {
                & dotnet tool install Gubb.Build --version $Version --tool-path $toolPath --configfile $configPath --no-cache 2>&1 | Write-Host
                if ($LASTEXITCODE -eq 0) { break }
            }
            if ([DateTime]::UtcNow -ge $deadline) { throw 'NuGet feed did not expose all four packages within ten minutes.' }
            Start-Sleep -Seconds 15
        } while ($true)

        foreach ($id in @('Gubb.Windows', 'Gubb.UiPilot')) {
            $assets = Get-Content -LiteralPath (Join-Path $projectDirectory 'Windows-and-UiPilot/obj/project.assets.json') -Raw | ConvertFrom-Json
            $restored = Get-GubbRestoredPackage -Assets $assets -Id $id -Version $Version -PackageCache $packageCache
            Assert-PackageContentMatches -ExpectedPath (Join-Path $sourceFeed "$id.$Version.nupkg") -ActualPath $restored.CacheArchive -Id $id
        }
        $waylandAssets = Get-Content -LiteralPath (Join-Path $projectDirectory 'Wayland/obj/project.assets.json') -Raw | ConvertFrom-Json
        $wayland = Get-GubbRestoredPackage -Assets $waylandAssets -Id 'Gubb.Wayland' -Version $Version -PackageCache $packageCache
        Assert-PackageContentMatches -ExpectedPath (Join-Path $sourceFeed "Gubb.Wayland.$Version.nupkg") -ActualPath $wayland.CacheArchive -Id 'Gubb.Wayland'

        $toolCache = Join-Path $toolPath ".store/gubb.build/$Version"
        $toolPackage = Get-GubbCachedPackage -Id 'Gubb.Build' -Version $Version -PackageCache $toolCache
        Assert-PackageContentMatches -ExpectedPath (Join-Path $sourceFeed "Gubb.Build.$Version.nupkg") -ActualPath $toolPackage.CacheArchive -Id 'Gubb.Build'
    }
    finally {
        $env:NUGET_PACKAGES = $savedPackages
        Remove-Item -LiteralPath $verificationRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
