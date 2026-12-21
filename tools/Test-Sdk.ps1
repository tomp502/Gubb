[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $SdkZip,
    [Parameter()][string] $Version,
    [Parameter()][string] $Commit,
    [Parameter()][switch] $BuildOnly
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if (-not $IsWindows -and -not $IsLinux) { throw 'Test-Sdk.ps1 supports only Windows x64 and Linux x64.' }

$platform = if ($IsWindows) { 'Win32' } else { 'Wayland' }
$runtimeId = if ($IsWindows) { 'win-x64' } else { 'linux-x64' }
$runtimePackage = if ($IsWindows) { 'Gubb.Windows' } else { 'Gubb.Wayland' }

if ($Version -and $Version -cnotmatch '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$') {
    throw 'Version must be stable x.y.z.'
}

if ($Commit -and $Commit -cnotmatch '^[0-9a-fA-F]{40}$') {
    throw 'Commit must be a full SHA.'
}

$resolvedZip = Resolve-Path -LiteralPath $SdkZip
$zipPath = $resolvedZip.Path
$scratchRoot = Join-Path ([IO.Path]::GetTempPath()) ('gubb-sdk-' + [guid]::NewGuid().ToString('N'))
$feedPath = Join-Path $scratchRoot 'packages'
$starterPath = Join-Path $scratchRoot 'starter'
$cachePath = Join-Path $scratchRoot 'cache'
$configPath = Join-Path $scratchRoot 'NuGet.Config'
$publishPath = Join-Path $scratchRoot 'publish'

$previousEnvironment = @{
    DOTNET_CLI_HOME = $env:DOTNET_CLI_HOME
    NUGET_PACKAGES = $env:NUGET_PACKAGES
    NUGET_HTTP_CACHE_PATH = $env:NUGET_HTTP_CACHE_PATH
    GUBB_PACKAGE_FEED = $env:GUBB_PACKAGE_FEED
}

try {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::ExtractToDirectory($zipPath, $scratchRoot)

    if (-not (Test-Path -LiteralPath $feedPath -PathType Container)) {
        throw 'SDK ZIP is missing its packages directory.'
    }

    if (-not (Test-Path -LiteralPath $starterPath -PathType Container)) {
        throw 'SDK ZIP is missing its starter directory.'
    }

    . (Join-Path $PSScriptRoot 'Make-NewNuGet.Verify.ps1')
    $packageIds = @('Gubb.Windows', 'Gubb.Wayland', 'Gubb.Build', 'Gubb.UiPilot')
    $packageHashes = @{}

    $firstArchive = @(Get-ChildItem -LiteralPath $feedPath -Filter 'Gubb.Windows.*.nupkg' -File)
    if ($firstArchive.Count -ne 1) { throw 'SDK ZIP must contain exactly one Gubb.Windows package.' }
    $firstPackage = Read-GubbNuGetArchive -Path $firstArchive[0].FullName -ExpectedId 'Gubb.Windows'
    if ($Version -and $firstPackage.Version -cne $Version) { throw "SDK package version mismatch. Expected $Version; found $($firstPackage.Version)." }
    if ($Commit -and $firstPackage.SourceCommit -ine $Commit) { throw "SDK package source commit mismatch. Expected $Commit; found '$($firstPackage.SourceCommit)'." }
    if ($firstPackage.Version -cnotmatch '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$') { throw 'SDK package version must be stable x.y.z.' }
    if ($firstPackage.SourceCommit -cnotmatch '^[0-9a-fA-F]{40}$') { throw 'SDK package metadata must contain a full source commit.' }
    if (-not $Version) { $Version = $firstPackage.Version }
    if (-not $Commit) { $Commit = $firstPackage.SourceCommit }

    foreach ($id in $packageIds) {
        $archivePath = Join-Path $feedPath "$id.$Version.nupkg"
        $record = Read-GubbNuGetArchive -Path $archivePath -ExpectedId $id -ExpectedVersion $Version -ExpectedCommit $Commit
        $packageHashes[$id] = $record.Sha256
    }

    $xml = [Xml.XmlDocument]::new()
    $xml.AppendChild($xml.CreateXmlDeclaration('1.0', 'utf-8', $null)) | Out-Null
    $configuration = $xml.CreateElement('configuration')
    $xml.AppendChild($configuration) | Out-Null
    $sources = $xml.CreateElement('packageSources')
    $configuration.AppendChild($sources) | Out-Null
    $clear = $xml.CreateElement('clear')
    $sources.AppendChild($clear) | Out-Null

    $localSource = $xml.CreateElement('add')
    $localSource.SetAttribute('key', 'sdk')
    $localSource.SetAttribute('value', $feedPath)
    $sources.AppendChild($localSource) | Out-Null

    $nugetSource = $xml.CreateElement('add')
    $nugetSource.SetAttribute('key', 'nuget.org')
    $nugetSource.SetAttribute('value', 'https://api.nuget.org/v3/index.json')
    $sources.AppendChild($nugetSource) | Out-Null

    $mapping = $xml.CreateElement('packageSourceMapping')
    $configuration.AppendChild($mapping) | Out-Null
    foreach ($sourceKey in @('sdk', 'nuget.org')) {
        $packageSource = $xml.CreateElement('packageSource')
        $packageSource.SetAttribute('key', $sourceKey)
        $mapping.AppendChild($packageSource) | Out-Null
        $patterns = if ($sourceKey -ceq 'sdk') { $packageIds } else { @('*') }
        foreach ($pattern in $patterns) {
            $patternElement = $xml.CreateElement('package')
            $patternElement.SetAttribute('pattern', $pattern)
            $packageSource.AppendChild($patternElement) | Out-Null
        }
    }
    $xml.Save($configPath)

    $env:DOTNET_CLI_HOME = Join-Path $scratchRoot 'dotnet-home'
    $env:NUGET_PACKAGES = $cachePath
    $env:NUGET_HTTP_CACHE_PATH = Join-Path $scratchRoot 'http-cache'
    $env:GUBB_PACKAGE_FEED = $feedPath
    New-Item -ItemType Directory -Force -Path $env:DOTNET_CLI_HOME, $cachePath, $env:NUGET_HTTP_CACHE_PATH | Out-Null

    $projectPath = Join-Path $starterPath 'Gubb.Starter.csproj'
    $project = [xml](Get-Content -LiteralPath $projectPath -Raw)
    foreach ($id in @('Gubb.Windows', 'Gubb.Wayland')) {
        $references = @($project.SelectNodes("//*[local-name()='PackageReference' and @Include='$id']"))
        if ($references.Count -ne 1 -or $references[0].GetAttribute('Version') -cne "[$Version]") {
            throw "Starter does not pin $id exactly to $Version."
        }
    }

    $toolManifestPath = Join-Path $starterPath '.config/dotnet-tools.json'
    $toolManifest = Get-Content -LiteralPath $toolManifestPath -Raw | ConvertFrom-Json
    if ($toolManifest.tools.'Gubb.Build'.version -cne $Version) {
        throw "Starter does not pin Gubb.Build exactly to $Version."
    }

    Push-Location $starterPath
    try {
        & dotnet restore $projectPath "-p:GubbStarterPlatform=$platform" -r $runtimeId --configfile $configPath --packages $cachePath -p:DisableImplicitNuGetFallbackFolder=true
        if ($LASTEXITCODE -ne 0) { throw 'Starter restore failed.' }

        & dotnet tool restore --configfile $configPath --tool-manifest $toolManifestPath
        if ($LASTEXITCODE -ne 0) { throw 'Starter tool restore failed.' }

        & dotnet build $projectPath -c Release "-p:GubbStarterPlatform=$platform" -r $runtimeId --no-restore
        if ($LASTEXITCODE -ne 0) { throw 'Starter build failed.' }

        & dotnet publish $projectPath -c Release "-p:GubbStarterPlatform=$platform" -r $runtimeId --no-restore --self-contained false -o $publishPath
        if ($LASTEXITCODE -ne 0) { throw 'Starter publish failed.' }
    }
    finally {
        Pop-Location
    }

    foreach ($id in @($runtimePackage, 'Gubb.Build')) {
        $restored = Get-GubbCachedPackage -Id $id -Version $Version -PackageCache $cachePath
        if ($restored.Sha256 -cne $packageHashes[$id]) {
            throw "Restored $id archive differs from the SDK ZIP."
        }

        Read-GubbNuGetArchive -Path $restored.CacheArchive -ExpectedId $id -ExpectedVersion $Version -ExpectedCommit $Commit | Out-Null
    }

    $assetsPath = Join-Path $starterPath 'obj/project.assets.json'
    $assets = Get-Content -LiteralPath $assetsPath -Raw | ConvertFrom-Json
    $runtimeRecord = Get-GubbRestoredPackage -Assets $assets -Id $runtimePackage -Version $Version -PackageCache $cachePath
    if ($runtimeRecord.Sha256 -cne $packageHashes[$runtimePackage]) {
        throw "Resolved $platform runtime bytes differ from the SDK ZIP."
    }

    $assemblyPath = Join-Path $publishPath 'Gubb.Starter.dll'
    if (-not (Test-Path -LiteralPath $assemblyPath -PathType Leaf)) {
        throw 'Published starter assembly is missing.'
    }

    $formPath = Join-Path $starterPath 'obj'
    $forms = @(Get-ChildItem -LiteralPath $formPath -Filter Form.gubb -File -Recurse -ErrorAction SilentlyContinue)
    if ($forms.Count -ne 1) {
        throw "Expected one compiled Form.gubb; found $($forms.Count)."
    }

    $assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($assemblyPath))
    $resource = $assembly.GetManifestResourceStream('GubbStarter.Form.gubb')
    if ($null -eq $resource) { throw 'Embedded GubbStarter.Form.gubb is missing.' }
    try {
        $embeddedHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($resource))
    }
    finally {
        $resource.Dispose()
    }

    if ($embeddedHash -cne (Get-GubbNuGetSha256 $forms[0].FullName)) {
        throw 'Compiled and embedded starter form bytes differ.'
    }

    if ($BuildOnly) {
        Write-Output 'Skipped native starter launch because build-only verification was requested.'
        Write-Output "Verified $platform starter from $([IO.Path]::GetFileName($zipPath)) ($Version, $Commit)."
        return
    }

    $waylandSocket = $null
    if (-not $IsWindows -and -not [string]::IsNullOrWhiteSpace($env:WAYLAND_DISPLAY)) {
        $waylandSocket = $env:WAYLAND_DISPLAY
        if (-not [IO.Path]::IsPathRooted($waylandSocket) -and -not [string]::IsNullOrWhiteSpace($env:XDG_RUNTIME_DIR)) {
            $waylandSocket = Join-Path $env:XDG_RUNTIME_DIR $waylandSocket
        }
    }
    $displayAvailable = [Environment]::UserInteractive -and ($IsWindows -or ($waylandSocket -and (Test-Path -LiteralPath $waylandSocket -PathType Leaf)))
    if (-not $displayAvailable) {
        Write-Output "Skipped native starter launch: no desktop display is available for $platform."
    }
    elseif ($IsWindows) {
        $starterExecutable = Join-Path $publishPath 'Gubb.Starter.exe'
        if (-not (Test-Path -LiteralPath $starterExecutable -PathType Leaf)) { throw 'Published Windows starter executable is missing.' }
        $starterProcess = Start-Process -FilePath $starterExecutable -WorkingDirectory $publishPath -PassThru
        try {
            $windowFound = $false
            for ($attempt = 0; $attempt -lt 30; $attempt++) {
                Start-Sleep -Milliseconds 500
                $starterProcess.Refresh()
                if ($starterProcess.HasExited) { throw "Windows starter exited before showing a window (exit $($starterProcess.ExitCode))." }
                if ($starterProcess.MainWindowHandle -ne 0 -and -not [string]::IsNullOrWhiteSpace($starterProcess.MainWindowTitle)) { $windowFound = $true; break }
            }
            if (-not $windowFound) { throw 'Windows starter did not show a main window within 15 seconds.' }
            if (-not $starterProcess.CloseMainWindow()) { throw 'Windows starter main window could not be closed.' }
            if (-not $starterProcess.WaitForExit(5000)) { throw 'Windows starter did not exit after its main window was closed.' }
            if ($starterProcess.ExitCode -ne 0) { throw "Windows starter exited with code $($starterProcess.ExitCode) after normal close." }
        }
        finally {
            $starterProcess.Refresh()
            if (-not $starterProcess.HasExited) { $starterProcess.Kill($true); $starterProcess.WaitForExit() }
            $starterProcess.Dispose()
        }
        Write-Output 'Verified Windows starter window launch and close.'
    }
    else {
        $starterExecutable = Join-Path $publishPath 'Gubb.Starter'
        if (-not (Test-Path -LiteralPath $starterExecutable -PathType Leaf)) { throw 'Published Linux starter executable is missing.' }
        $starterProcess = Start-Process -FilePath $starterExecutable -WorkingDirectory $publishPath -PassThru
        try {
            if (-not $starterProcess.WaitForExit(3000)) {
                Write-Output 'Verified Linux starter startup did not exit early; terminating the launched process after 3 seconds.'
            }
            else {
                throw "Linux starter exited during its 3-second startup check (exit $($starterProcess.ExitCode))."
            }
        }
        finally {
            $starterProcess.Refresh()
            if (-not $starterProcess.HasExited) { $starterProcess.Kill($true); $starterProcess.WaitForExit() }
            $starterProcess.Dispose()
        }
    }

    Write-Output "Verified $platform starter from $([IO.Path]::GetFileName($zipPath)) ($Version, $Commit)."
}
finally {
    $env:DOTNET_CLI_HOME = $previousEnvironment.DOTNET_CLI_HOME
    $env:NUGET_PACKAGES = $previousEnvironment.NUGET_PACKAGES
    $env:NUGET_HTTP_CACHE_PATH = $previousEnvironment.NUGET_HTTP_CACHE_PATH
    $env:GUBB_PACKAGE_FEED = $previousEnvironment.GUBB_PACKAGE_FEED
    Remove-Item -LiteralPath $scratchRoot -Recurse -Force -ErrorAction SilentlyContinue
}
