[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $SdkZip,
    [Parameter()][string] $Version,
    [Parameter()][string] $Commit,
    [Parameter()][switch] $BuildOnly,
    [Parameter()][string] $WaylandPublishPath
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if (-not $IsWindows -and -not $IsLinux) { throw 'Test-Sdk.ps1 supports only Windows x64 and Linux x64.' }

if ($WaylandPublishPath -and -not $IsWindows) {
    throw '-WaylandPublishPath is only available on Windows.'
}

$waylandOutputDestination = $null
if ($WaylandPublishPath) {
    $waylandOutputDestination = [IO.Path]::GetFullPath($WaylandPublishPath, $PWD.ProviderPath)
    if (Test-Path -LiteralPath $waylandOutputDestination) {
        throw "Wayland publish destination already exists: $waylandOutputDestination"
    }
}

$platform = if ($IsWindows -and -not $WaylandPublishPath) { 'Win32' } else { 'Linux' }
$runtimeId = if ($platform -eq 'Win32') { 'win-x64' } else { 'linux-x64' }
$runtimePackage = if ($platform -eq 'Win32') { 'Gubb.Windows' } else { 'Gubb.Linux' }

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
$generatedPath = Join-Path $scratchRoot 'generated'
$cachePath = Join-Path $scratchRoot 'cache'
$configPath = Join-Path $scratchRoot 'NuGet.Config'
$publishPath = Join-Path $scratchRoot 'publish'
$skiaPattern = '(Svg\.Skia|SkiaSharp|libSkiaSharp)'

function Assert-NoSkiaInArchive {
    param([Parameter(Mandatory)][string] $ArchivePath)

    $archive = [IO.Compression.ZipFile]::OpenRead($ArchivePath)
    try {
        foreach ($entry in $archive.Entries) {
            if ($entry.FullName -match $skiaPattern) {
                throw "Skia file remains in '$ArchivePath': $($entry.FullName)."
            }

            if ($entry.FullName -notmatch '(?i)(\.nuspec|\.deps\.json|project\.assets\.json|packages\.lock\.json|\.props|\.targets|\.config)$') {
                continue
            }

            $entryStream = $entry.Open()
            $reader = [IO.StreamReader]::new($entryStream)
            try {
                $contents = $reader.ReadToEnd()
            }
            finally {
                $reader.Dispose()
            }

            if ($contents -match $skiaPattern) {
                throw "Skia reference remains in '$ArchivePath' entry '$($entry.FullName)'."
            }
        }
    }
    finally {
        $archive.Dispose()
    }
}

function Assert-NoSkiaInDirectory {
    param([Parameter(Mandatory)][string] $DirectoryPath)

    foreach ($file in Get-ChildItem -LiteralPath $DirectoryPath -File -Recurse) {
        if ($file.Name -match $skiaPattern) {
            throw "Skia file remains in '$DirectoryPath': $($file.FullName)."
        }

        if ($file.Name -notmatch '(?i)(\.nuspec|\.deps\.json|project\.assets\.json|packages\.lock\.json|\.props|\.targets|\.config)$') {
            continue
        }

        $contents = Get-Content -LiteralPath $file.FullName -Raw
        if ($contents -match $skiaPattern) {
            throw "Skia reference remains in '$DirectoryPath': $($file.FullName)."
        }
    }
}

$previousEnvironment = @{
    DOTNET_CLI_HOME = $env:DOTNET_CLI_HOME
    DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = $env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH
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

    Assert-NoSkiaInDirectory -DirectoryPath $scratchRoot
    foreach ($archive in Get-ChildItem -LiteralPath $feedPath -Filter '*.nupkg' -File -Recurse) {
        Assert-NoSkiaInArchive -ArchivePath $archive.FullName
    }

    . (Join-Path $PSScriptRoot 'Make-NewNuGet.Verify.ps1')
    $packageIds = @('Gubb.Windows', 'Gubb.Linux', 'Gubb.Build', 'Gubb.UiPilot')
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
    $env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    $env:NUGET_PACKAGES = $cachePath
    $env:NUGET_HTTP_CACHE_PATH = Join-Path $scratchRoot 'http-cache'
    $env:GUBB_PACKAGE_FEED = $feedPath
    New-Item -ItemType Directory -Force -Path $env:DOTNET_CLI_HOME, $cachePath, $env:NUGET_HTTP_CACHE_PATH | Out-Null

    New-Item -ItemType Directory -Force -Path $generatedPath | Out-Null
    Push-Location $starterPath
    try {
        & dotnet new install $starterPath
        if ($LASTEXITCODE -ne 0) { throw 'Starter template install failed.' }

        $templateArguments = @('new', 'gubb-starter', '--name', 'GubbSdkConsumer', '--output', $generatedPath)
        if ($platform -eq 'Linux') {
            $templateArguments += @('--platform', 'Linux')
        }

        & dotnet @templateArguments
        if ($LASTEXITCODE -ne 0) { throw 'Starter template generation failed.' }
    }
    finally {
        Pop-Location
    }

    $projectPath = Join-Path $generatedPath 'GubbSdkConsumer.csproj'
    if (-not (Test-Path -LiteralPath $projectPath -PathType Leaf)) {
        throw 'Generated starter project is missing or was not renamed.'
    }

    $selectionOutput = & dotnet msbuild $projectPath '-getProperty:GubbStarterPlatform,TargetFramework'
    if ($LASTEXITCODE -ne 0) { throw 'Generated starter platform evaluation failed.' }
    $selection = ($selectionOutput -join [Environment]::NewLine) | ConvertFrom-Json
    if ($selection.Properties.GubbStarterPlatform -cne $platform) {
        throw "Generated starter selected $($selection.Properties.GubbStarterPlatform); expected $platform."
    }

    $expectedFramework = if ($platform -eq 'Linux') { 'net10.0' } else { 'net10.0-windows' }
    if ($selection.Properties.TargetFramework -cne $expectedFramework) {
        throw "Generated starter selected $($selection.Properties.TargetFramework); expected $expectedFramework."
    }

    $platformPropsPath = Join-Path $generatedPath 'Platform.props'
    if ($platform -eq 'Linux') {
        if (-not (Test-Path -LiteralPath $platformPropsPath -PathType Leaf)) {
            throw 'Linux starter generation did not create Platform.props.'
        }

        [xml]$platformProps = Get-Content -LiteralPath $platformPropsPath -Raw
        $selectedPlatform = $platformProps.SelectSingleNode("//*[local-name()='GubbStarterPlatform']")
        if ($null -eq $selectedPlatform -or $selectedPlatform.InnerText -cne 'Linux') {
            throw 'Generated Linux Platform.props does not select Linux.'
        }
    }
    elseif (Test-Path -LiteralPath $platformPropsPath -PathType Leaf) {
        throw 'Default Win32 starter generation unexpectedly created Platform.props.'
    }

    $project = [xml](Get-Content -LiteralPath $projectPath -Raw)
    foreach ($id in @('Gubb.Windows', 'Gubb.Linux')) {
        $references = @($project.SelectNodes("//*[local-name()='PackageReference' and @Include='$id']"))
        if ($references.Count -ne 1 -or $references[0].GetAttribute('Version') -cne "[$Version]") {
            throw "Generated starter does not pin $id exactly to $Version."
        }
    }
    $forms = @($project.SelectNodes("//*[local-name()='GubbForm']"))
    if ($forms.Count -ne 1 -or $forms[0].GetAttribute('Include') -cne 'Form.html') {
        throw 'Generated starter must declare exactly one GubbForm for Form.html.'
    }
    $resourceName = $forms[0].GetAttribute('ResourceName')
    if ([string]::IsNullOrWhiteSpace($resourceName)) {
        $resourceName = [IO.Path]::ChangeExtension('Form.html', '.gubb')
    }

    $toolManifestPath = Join-Path $generatedPath '.config/dotnet-tools.json'
    $toolManifest = Get-Content -LiteralPath $toolManifestPath -Raw | ConvertFrom-Json
    if ($toolManifest.tools.'Gubb.Build'.version -cne $Version) {
        throw "Starter does not pin Gubb.Build exactly to $Version."
    }

    Push-Location $generatedPath
    try {
        & dotnet restore $projectPath -r $runtimeId --configfile $configPath --packages $cachePath -p:DisableImplicitNuGetFallbackFolder=true
        if ($LASTEXITCODE -ne 0) { throw 'Starter restore failed.' }

        & dotnet build $projectPath -c Release -r $runtimeId --no-restore
        if ($LASTEXITCODE -ne 0) { throw 'Starter build failed.' }

        & dotnet publish $projectPath -c Release -r $runtimeId --no-restore --self-contained false -o $publishPath
        if ($LASTEXITCODE -ne 0) { throw 'Starter publish failed.' }
    }
    finally {
        Pop-Location
    }

    Push-Location $generatedPath
    try {
        & dotnet tool restore --configfile $configPath --tool-manifest $toolManifestPath
        if ($LASTEXITCODE -ne 0) { throw 'Standalone Gubb.Build tool restore failed after the application build and publish.' }

        & dotnet tool list --local
        if ($LASTEXITCODE -ne 0) { throw 'Standalone Gubb.Build tool list failed after restore.' }
    }
    finally {
        Pop-Location
    }

    $compilerRecord = Get-GubbCachedPackage -Id 'Gubb.Build' -Version $Version -PackageCache $cachePath
    if ($compilerRecord.Sha256 -cne $packageHashes['Gubb.Build']) {
        throw 'Standalone Gubb.Build tool bytes differ from the SDK ZIP.'
    }
    Read-GubbNuGetArchive -Path $compilerRecord.CacheArchive -ExpectedId 'Gubb.Build' -ExpectedVersion $Version -ExpectedCommit $Commit | Out-Null

    $assetsPath = Join-Path $generatedPath 'obj/project.assets.json'
    $assets = Get-Content -LiteralPath $assetsPath -Raw | ConvertFrom-Json
    $resolvedFrameworks = @($assets.project.frameworks.PSObject.Properties | Where-Object Name -CEQ $expectedFramework)
    if ($resolvedFrameworks.Count -ne 1) {
        throw "Generated starter did not resolve the expected $expectedFramework framework."
    }

    $runtimeRecord = Get-GubbRestoredPackage -Assets $assets -Id $runtimePackage -Version $Version -PackageCache $cachePath
    if ($runtimeRecord.Sha256 -cne $packageHashes[$runtimePackage]) {
        throw "Resolved $platform runtime bytes differ from the SDK ZIP."
    }
    Write-Output "Verified restored $runtimePackage $Version package SHA-256 $($runtimeRecord.Sha256)."

    $nativeAssetPackages = if ($platform -eq 'Linux') {
        @('Gubb.Linux', 'HarfBuzzSharp.NativeAssets.Linux')
    }
    else {
        @('Gubb.Windows', 'HarfBuzzSharp.NativeAssets.Win32')
    }
    $expectedNativeFiles = if ($platform -eq 'Linux') {
        @('libGubbFreeType.so', 'libHarfBuzzSharp.so')
    }
    else {
        @('GubbFreeType.dll', 'libHarfBuzzSharp.dll')
    }
    $resolvedNativeFiles = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $resolvedPackageIds = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($target in $assets.targets.PSObject.Properties) {
        foreach ($library in $target.Value.PSObject.Properties) {
            $packageId = ($library.Name -split '/', 2)[0]
            if ($packageId -notin $nativeAssetPackages) { continue }
            $resolvedPackageIds.Add($packageId) | Out-Null

            $runtimeTargets = $library.Value.PSObject.Properties['runtimeTargets']
            if ($null -eq $runtimeTargets) { continue }

            foreach ($runtimeAsset in $runtimeTargets.Value.PSObject.Properties) {
                if ($runtimeAsset.Value.assetType -cne 'native' -or $runtimeAsset.Value.rid -cne $runtimeId) { continue }
                $resolvedNativeFiles.Add([IO.Path]::GetFileName($runtimeAsset.Name)) | Out-Null
            }
        }
    }

    foreach ($packageId in $nativeAssetPackages) {
        if (-not $resolvedPackageIds.Contains($packageId)) {
            throw "$platform restore did not resolve the required text package $packageId."
        }
    }

    foreach ($nativeFile in $expectedNativeFiles) {
        if (-not $resolvedNativeFiles.Contains($nativeFile)) {
            throw "$platform restore did not resolve $nativeFile for $runtimeId."
        }

        $publishedCopies = @(Get-ChildItem -LiteralPath $publishPath -Filter $nativeFile -File -Recurse -ErrorAction SilentlyContinue)
        if ($publishedCopies.Count -ne 1) {
            throw "Expected one resolved $nativeFile in the published $platform starter; found $($publishedCopies.Count)."
        }
    }

    $assemblyPath = Join-Path $publishPath 'GubbSdkConsumer.dll'
    if (-not (Test-Path -LiteralPath $assemblyPath -PathType Leaf)) {
        throw 'Published starter assembly is missing.'
    }

    $formPath = Join-Path $generatedPath 'obj'
    $forms = @(Get-ChildItem -LiteralPath $formPath -Filter Form.gubb -File -Recurse -ErrorAction SilentlyContinue)
    if ($forms.Count -ne 1) {
        throw "Expected one compiled Form.gubb; found $($forms.Count)."
    }

    $assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($assemblyPath))
    $resource = $assembly.GetManifestResourceStream($resourceName)
    if ($null -eq $resource) { throw "Embedded $resourceName is missing." }
    try {
        $embeddedHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($resource))
    }
    finally {
        $resource.Dispose()
    }

    if ($embeddedHash -cne (Get-GubbNuGetSha256 $forms[0].FullName)) {
        throw 'Compiled and embedded starter form bytes differ.'
    }

    Assert-NoSkiaInDirectory -DirectoryPath $generatedPath
    Assert-NoSkiaInDirectory -DirectoryPath $publishPath

    if ($waylandOutputDestination) {
        $outputParent = Split-Path -Parent $waylandOutputDestination
        if (-not (Test-Path -LiteralPath $outputParent -PathType Container)) {
            throw "Wayland publish parent directory is missing: $outputParent"
        }
        if (Test-Path -LiteralPath $waylandOutputDestination) {
            throw "Wayland publish destination already exists: $waylandOutputDestination"
        }
        Copy-Item -LiteralPath $publishPath -Destination $waylandOutputDestination -Recurse
        Write-Output "Verified Wayland starter from $([IO.Path]::GetFileName($zipPath)) ($Version, $Commit)."
        return
    }

    if ($BuildOnly) {
        Write-Output 'Skipped native starter launch because build-only verification was requested.'
        Write-Output "Verified $platform starter from $([IO.Path]::GetFileName($zipPath)) ($Version, $Commit)."
        return
    }

    $waylandEndpointAvailable = $false
    if (-not $IsWindows) {
        if (-not [string]::IsNullOrWhiteSpace($env:WAYLAND_SOCKET)) {
            $waylandEndpointAvailable = $true
        }
        elseif (-not [string]::IsNullOrWhiteSpace($env:WAYLAND_DISPLAY)) {
            $waylandSocket = $env:WAYLAND_DISPLAY
            if (-not [IO.Path]::IsPathRooted($waylandSocket) -and -not [string]::IsNullOrWhiteSpace($env:XDG_RUNTIME_DIR)) {
                $waylandSocket = Join-Path $env:XDG_RUNTIME_DIR $waylandSocket
            }
            $waylandEndpointAvailable = Test-Path -LiteralPath $waylandSocket -PathType Leaf
        }
        elseif (-not [string]::IsNullOrWhiteSpace($env:XDG_RUNTIME_DIR)) {
            $defaultWaylandSocket = Join-Path $env:XDG_RUNTIME_DIR 'wayland-0'
            $waylandEndpointAvailable = Test-Path -LiteralPath $defaultWaylandSocket -PathType Leaf
        }
    }

    $x11DisplayAvailable = -not [string]::IsNullOrWhiteSpace($env:DISPLAY)
    $sessionType = $env:XDG_SESSION_TYPE
    $linuxDisplayAvailable = if ($sessionType -ieq 'x11') {
        $x11DisplayAvailable
    }
    elseif ($sessionType -ieq 'wayland') {
        $waylandEndpointAvailable
    }
    else {
        $waylandEndpointAvailable -or $x11DisplayAvailable
    }
    $displayAvailable = [Environment]::UserInteractive -and ($IsWindows -or $linuxDisplayAvailable)
    if (-not $displayAvailable) {
        Write-Output "Skipped native starter launch: no desktop display is available for $platform."
    }
    elseif ($IsWindows) {
        $starterExecutable = Join-Path $publishPath 'GubbSdkConsumer.exe'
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
        $starterExecutable = Join-Path $publishPath 'GubbSdkConsumer'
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
    $env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = $previousEnvironment.DOTNET_ADD_GLOBAL_TOOLS_TO_PATH
    $env:NUGET_PACKAGES = $previousEnvironment.NUGET_PACKAGES
    $env:NUGET_HTTP_CACHE_PATH = $previousEnvironment.NUGET_HTTP_CACHE_PATH
    $env:GUBB_PACKAGE_FEED = $previousEnvironment.GUBB_PACKAGE_FEED
    Remove-Item -LiteralPath $scratchRoot -Recurse -Force -ErrorAction SilentlyContinue
}
