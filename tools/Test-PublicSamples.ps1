[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('windows', 'linux')][string] $HostPlatform,
    [Parameter()][string] $SdkZip,
    [Parameter(Mandatory)][string] $OutputRoot,
    [Parameter()][string] $ManifestPath,
    [Parameter()][string] $ChecksumsPath
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$sampleCommit = (& git -C $repoRoot rev-parse HEAD).Trim()
if ($LASTEXITCODE -ne 0 -or $sampleCommit -cnotmatch '^[0-9a-f]{40}$') { throw 'Could not identify the checked sample source commit.' }
$inventory = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'public-samples.json') -Raw | ConvertFrom-Json
$hostToken = if ($HostPlatform -ceq 'windows') { 'Win32' } else { 'Wayland' }
$runtimeId = if ($HostPlatform -ceq 'windows') { 'win-x64' } else { 'linux-x64' }
$sdkVersion = [string]$inventory.sdkVersion

function Read-PackagePin([string] $projectPath, [string] $packageId) {
    $project = [xml](Get-Content -LiteralPath $projectPath -Raw)
    $references = @($project.SelectNodes("//*[local-name()='PackageReference' and @Include='$packageId']"))
    if ($references.Count -ne 1) { throw "Expected one $packageId package pin in $projectPath." }

    $version = $references[0].GetAttribute('Version')
    if ($version -cnotmatch '^\[([0-9]+\.[0-9]+\.[0-9]+)\]$') { throw "Expected an exact stable $packageId pin in $projectPath; found '$version'." }
    return $Matches[1]
}

function Invoke-LoggedCommand([string] $name, [string] $executable, [string[]] $arguments, [string] $logDirectory) {
    $logPath = Join-Path $logDirectory "$name.log"
    & $executable @arguments 2>&1 | Tee-Object -FilePath $logPath
    if ($LASTEXITCODE -ne 0) { throw "$name failed with exit code $LASTEXITCODE. See $logPath." }
}

function Read-OptionalProperty([object] $object, [string] $name) {
    $property = $object.PSObject.Properties[$name]
    if ($null -eq $property) { return $null }
    return $property.Value
}

function Get-ExpectedFormResources([string] $projectPath) {
    [xml]$project = Get-Content -LiteralPath $projectPath -Raw
    $rootNode = $project.SelectSingleNode("//*[local-name()='RootNamespace']")
    $rootNamespace = if ($null -eq $rootNode) { [IO.Path]::GetFileNameWithoutExtension($projectPath) } else { $rootNode.InnerText.Trim() }
    $forms = @($project.SelectNodes("//*[local-name()='GubbForm' or local-name()='GubbStarterForm']") |
        ForEach-Object {
            $name = $_.GetAttribute('ResourceName')
            if ($name) { $name.Replace('$(RootNamespace)', $rootNamespace) }
        } | Where-Object { $_ } | Sort-Object -Unique)
    return $forms
}

function Write-SdkPackageConfig([string] $feedPath, [string] $configPath) {
    $xml = [Xml.XmlDocument]::new()
    $xml.AppendChild($xml.CreateXmlDeclaration('1.0', 'utf-8', $null)) | Out-Null
    $configuration = $xml.CreateElement('configuration')
    $xml.AppendChild($configuration) | Out-Null
    $sources = $xml.CreateElement('packageSources')
    $configuration.AppendChild($sources) | Out-Null
    $clear = $xml.CreateElement('clear')
    $sources.AppendChild($clear) | Out-Null

    foreach ($source in @(@{ Key = 'sdk'; Value = $feedPath }, @{ Key = 'nuget.org'; Value = 'https://api.nuget.org/v3/index.json' })) {
        $element = $xml.CreateElement('add')
        $element.SetAttribute('key', $source.Key)
        $element.SetAttribute('value', $source.Value)
        $sources.AppendChild($element) | Out-Null
    }

    $mapping = $xml.CreateElement('packageSourceMapping')
    $configuration.AppendChild($mapping) | Out-Null
    foreach ($sourceKey in @('sdk', 'nuget.org')) {
        $packageSource = $xml.CreateElement('packageSource')
        $packageSource.SetAttribute('key', $sourceKey)
        $mapping.AppendChild($packageSource) | Out-Null
        $patterns = if ($sourceKey -ceq 'sdk') { @('Gubb.Windows', 'Gubb.Wayland', 'Gubb.Build', 'Gubb.UiPilot') } else { @('*') }
        foreach ($pattern in $patterns) {
            $package = $xml.CreateElement('package')
            $package.SetAttribute('pattern', $pattern)
            $packageSource.AppendChild($package) | Out-Null
        }
    }
    $xml.Save($configPath)
}

function Confirm-PublishedApplication([object] $project, [string] $outputPath) {
    [xml]$projectFile = Get-Content -LiteralPath (Join-Path $repoRoot ([string]$project.path)) -Raw
    $assemblyNameNode = $projectFile.SelectSingleNode("//*[local-name()='AssemblyName']")
    $assemblyName = if ($null -ne $assemblyNameNode) { $assemblyNameNode.InnerText.Trim() } else { [IO.Path]::GetFileNameWithoutExtension([string]$project.path) }
    $runtimeConfigPath = Join-Path $outputPath "$assemblyName.runtimeconfig.json"
    if (-not (Test-Path -LiteralPath $runtimeConfigPath -PathType Leaf)) { throw "$($project.path) did not publish $assemblyName.runtimeconfig.json." }
    $assemblyPath = Join-Path $outputPath "$assemblyName.dll"
    if (-not (Test-Path -LiteralPath $assemblyPath -PathType Leaf)) { throw "$($project.path) did not publish $assemblyName.dll." }

    $appHostName = if ($HostPlatform -ceq 'windows') { "$assemblyName.exe" } else { $assemblyName }
    if (-not (Test-Path -LiteralPath (Join-Path $outputPath $appHostName) -PathType Leaf)) { throw "$($project.path) did not publish its $runtimeId app host." }

    $assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($assemblyPath))
    $resourceNames = @($assembly.GetManifestResourceNames())
    $projectPath = Join-Path $repoRoot ([string]$project.path)
    $expectedForms = @()
    if ($project.forms) {
        $expectedForms = @(Get-ExpectedFormResources $projectPath)
    }
    if ($project.forms -and $expectedForms.Count -eq 0) { throw "$($project.path) has no explicit expected form resource names." }
    foreach ($form in $expectedForms) {
        if ($form -cnotin $resourceNames) { throw "$($project.path) did not embed expected form resource $form." }
    }

    foreach ($resource in (Read-OptionalProperty $project 'resources')) {
        if ($resource -cnotin $resourceNames) { throw "$($project.path) is missing embedded resource $resource." }
    }

    foreach ($assemblyFile in (Read-OptionalProperty $project 'assemblies')) {
        if (-not (Test-Path -LiteralPath (Join-Path $outputPath $assemblyFile) -PathType Leaf)) { throw "$($project.path) is missing referenced assembly $assemblyFile." }
    }

    foreach ($asset in (Read-OptionalProperty $project 'assets')) {
        if (-not (Test-Path -LiteralPath (Join-Path $outputPath $asset) -PathType Leaf)) { throw "$($project.path) is missing published asset $asset." }
    }
}

$actualProjects = @(Get-ChildItem -LiteralPath (Join-Path $repoRoot 'samples') -Filter '*.csproj' -File -Recurse |
    ForEach-Object { [IO.Path]::GetRelativePath($repoRoot, $_.FullName).Replace('\', '/') } | Sort-Object)
$listedProjects = @($inventory.projects | ForEach-Object { [string]$_.path } | Sort-Object)
$uniqueProjects = @($listedProjects | Select-Object -Unique)
$unclassified = @($actualProjects | Where-Object { $_ -cnotin $listedProjects })
$missingProjects = @($listedProjects | Where-Object { $_ -cnotin $actualProjects })
if ($unclassified.Count -or $missingProjects.Count -or $uniqueProjects.Count -ne $listedProjects.Count) {
    throw "Sample inventory differs from samples/**/*.csproj. Unclassified: $($unclassified -join ', '). Missing: $($missingProjects -join ', ')."
}

if (Test-Path -LiteralPath $OutputRoot) { throw "OutputRoot must be a new path: $OutputRoot" }
New-Item -ItemType Directory -Path $OutputRoot | Out-Null
$OutputRoot = (Resolve-Path -LiteralPath $OutputRoot).Path
$logDirectory = Join-Path $OutputRoot 'logs'
$kitRoot = Join-Path $OutputRoot 'sdk-kit'
$feedPath = Join-Path $kitRoot 'packages'
New-Item -ItemType Directory -Force -Path $logDirectory, $kitRoot | Out-Null
$sdkFailure = $null
$sdkCommit = $null
$resolvedZip = $null
try {
    foreach ($starterPath in @('samples/Gubb.Starter/Gubb.Starter.csproj', 'samples/Gubb.Starter.TwoForm/Gubb.Starter.TwoForm.csproj')) {
        foreach ($packageId in @('Gubb.Windows', 'Gubb.Wayland')) {
            if ((Read-PackagePin (Join-Path $repoRoot $starterPath) $packageId) -cne $sdkVersion) {
                throw "public-samples.json does not match the $packageId pin in $starterPath."
            }
        }
    }

    $backgroundPath = Join-Path $repoRoot 'samples/BackgroundWork.Consumer/Gubb.BackgroundWork.Consumer.csproj'
    [xml]$backgroundProject = Get-Content -LiteralPath $backgroundPath -Raw
    $backgroundPins = @($backgroundProject.SelectNodes("//*[local-name()='GubbPackageVersion']") | ForEach-Object { $_.InnerText.Trim() } | Where-Object { $_ })
    if ($sdkVersion -cnotin $backgroundPins) { throw 'public-samples.json does not match the BackgroundWork.Consumer package version.' }

    if ([string]::IsNullOrWhiteSpace($SdkZip) -or -not (Test-Path -LiteralPath $SdkZip -PathType Leaf)) {
        throw "The public release does not provide the pinned Gubb-SDK-$sdkVersion.zip."
    }

    $resolvedZip = (Resolve-Path -LiteralPath $SdkZip).Path
    if ([IO.Path]::GetFileName($resolvedZip) -cne "Gubb-SDK-$sdkVersion.zip") { throw "The SDK archive must be Gubb-SDK-$sdkVersion.zip." }
    $hasManifest = -not [string]::IsNullOrWhiteSpace($ManifestPath) -and (Test-Path -LiteralPath $ManifestPath -PathType Leaf)
    $hasChecksums = -not [string]::IsNullOrWhiteSpace($ChecksumsPath) -and (Test-Path -LiteralPath $ChecksumsPath -PathType Leaf)
    if ($hasManifest -ne $hasChecksums) { throw 'The SDK release must provide both manifest.json and SHA256SUMS.txt.' }
    if ($hasManifest) {
        $manifest = Get-Content -LiteralPath $ManifestPath -Raw | ConvertFrom-Json
        $archiveHash = (Get-FileHash -LiteralPath $resolvedZip -Algorithm SHA256).Hash
        if ($manifest.Version -cne $sdkVersion -or $manifest.Archive -cne [IO.Path]::GetFileName($resolvedZip) -or $manifest.Sha256 -ine $archiveHash) {
            throw 'The SDK release manifest does not match the requested version or archive bytes.'
        }
        $expectedChecksum = "$($manifest.Sha256)  $($manifest.Archive)"
        if (@(Get-Content -LiteralPath $ChecksumsPath | Where-Object { $_ -ceq $expectedChecksum }).Count -ne 1) {
            throw 'SHA256SUMS.txt does not contain the exact SDK archive checksum.'
        }
        if ([string]::IsNullOrWhiteSpace($manifest.SourceCommit)) { throw 'The SDK release manifest has no source commit.' }
        $sdkCommit = [string]$manifest.SourceCommit
    }
    elseif ($sdkVersion -cne '0.8.1') {
        throw 'A release without manifest and checksum files is supported only for SDK version 0.8.1.'
    }

    $testSdkArguments = @('-NoProfile', '-File', (Join-Path $repoRoot 'tools/Test-Sdk.ps1'), '-SdkZip', $resolvedZip, '-Version', $sdkVersion, '-BuildOnly')
    if ($sdkCommit) { $testSdkArguments += @('-Commit', $sdkCommit) }
    Invoke-LoggedCommand 'released-sdk-consumer' 'pwsh' $testSdkArguments $logDirectory

    Expand-Archive -LiteralPath $resolvedZip -DestinationPath $kitRoot -Force
    if (-not (Test-Path -LiteralPath $feedPath -PathType Container)) { throw 'SDK archive is missing its packages directory.' }
    $packageCacheRoot = Join-Path $OutputRoot 'package-cache'
    New-Item -ItemType Directory -Force -Path $packageCacheRoot | Out-Null
    $packageConfigPath = Join-Path $packageCacheRoot 'NuGet.Config'
    Write-SdkPackageConfig $feedPath $packageConfigPath
}
catch {
    $sdkFailure = $_.Exception.Message
    Write-Warning "Released SDK consumers are unavailable: $sdkFailure"
}

$results = [Collections.Generic.List[object]]::new()
$resultsByPath = @{}
foreach ($project in $inventory.projects) {
    $name = [IO.Path]::GetFileNameWithoutExtension([string]$project.path)
    if ($project.kind -ceq 'dependency') {
        continue
    }

    if ($HostPlatform -cnotin @($project.hosts)) {
        $results.Add([pscustomobject]@{ Project = $project.path; Status = 'Excluded'; Host = $HostPlatform; Detail = 'Project targets another host.' })
        continue
    }

    if ($project.kind -ceq 'package' -and $sdkFailure) {
        $results.Add([pscustomobject]@{ Project = $project.path; Status = 'Unavailable'; Host = $HostPlatform; Detail = $sdkFailure })
        continue
    }

    $outputPath = Join-Path $OutputRoot "publish/$runtimeId/$name"
    New-Item -ItemType Directory -Path $outputPath | Out-Null
    $arguments = @('publish', (Join-Path $repoRoot ([string]$project.path)), '--configuration', 'Release', '--runtime', $runtimeId, '--self-contained', 'false', '--output', $outputPath)
    if ($project.kind -ceq 'source') { $arguments += '-p:GubbPackageVersion=' }
    $platformProperty = Read-OptionalProperty $project 'platformProperty'
    if ($platformProperty) { $arguments += "-p:$platformProperty=$hostToken" }
    if ($project.kind -ceq 'package' -and $name -ceq 'Gubb.BackgroundWork.Consumer') { $arguments += "-p:GubbPackageVersion=$sdkVersion" }
    $savedPackageEnvironment = @{
        DOTNET_CLI_HOME = $env:DOTNET_CLI_HOME
        NUGET_PACKAGES = $env:NUGET_PACKAGES
        NUGET_HTTP_CACHE_PATH = $env:NUGET_HTTP_CACHE_PATH
        GUBB_PACKAGE_FEED = $env:GUBB_PACKAGE_FEED
    }
    if ($project.kind -ceq 'package') {
        $packageCachePath = Join-Path $packageCacheRoot $name
        New-Item -ItemType Directory -Force -Path $packageCachePath | Out-Null
        $env:DOTNET_CLI_HOME = Join-Path $packageCachePath 'dotnet-home'
        $env:NUGET_PACKAGES = Join-Path $packageCachePath 'packages'
        $env:NUGET_HTTP_CACHE_PATH = Join-Path $packageCachePath 'http-cache'
        $env:GUBB_PACKAGE_FEED = $feedPath
        New-Item -ItemType Directory -Force -Path $env:DOTNET_CLI_HOME, $env:NUGET_PACKAGES, $env:NUGET_HTTP_CACHE_PATH | Out-Null
        $arguments += "-p:RestoreConfigFile=$packageConfigPath"
    }
    try {
        Invoke-LoggedCommand $name 'dotnet' $arguments $logDirectory
        Confirm-PublishedApplication $project $outputPath
        $result = [pscustomobject]@{ Project = $project.path; Status = 'Passed'; Host = $HostPlatform; RuntimeIdentifier = $runtimeId; Output = $outputPath }
    }
    catch {
        $result = [pscustomobject]@{ Project = $project.path; Status = 'Failed'; Host = $HostPlatform; RuntimeIdentifier = $runtimeId; Detail = $_.Exception.Message }
        Write-Warning $result.Detail
    }
    finally {
        foreach ($name in $savedPackageEnvironment.Keys) {
            $value = $savedPackageEnvironment[$name]
            if ($null -eq $value) { Remove-Item "Env:$name" -ErrorAction SilentlyContinue } else { Set-Item "Env:$name" $value }
        }
    }
    $results.Add($result)
    $resultsByPath[[string]$project.path] = $result
}

foreach ($project in ($inventory.projects | Where-Object kind -eq 'dependency')) {
    $consumerResult = $resultsByPath[[string]$project.consumer]
    $dependencyStatus = if ($null -ne $consumerResult -and $consumerResult.Status -ceq 'Passed') { 'BuiltByConsumer' } else { 'NotBuilt' }
    $results.Add([pscustomobject]@{ Project = $project.path; Status = $dependencyStatus; Host = $HostPlatform; Detail = $project.consumer })
}

$summary = [pscustomobject]@{
    Host = $HostPlatform
    RuntimeIdentifier = $runtimeId
    SourceCommit = $sampleCommit
    SdkSourceCommit = $sdkCommit
    SdkVersion = $sdkVersion
    ReleasedSdkStatus = if ($sdkFailure) { 'Unavailable' } else { 'Passed' }
    ReleasedSdkDetail = $sdkFailure
    Projects = @($results)
}
$summary | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $OutputRoot 'summary.json') -Encoding utf8
$summary | ConvertTo-Json -Depth 8
if ($sdkFailure -or @($results | Where-Object { $_.Status -in @('Failed', 'Unavailable', 'NotBuilt') }).Count -gt 0) {
    throw 'One or more public sample or released-package checks failed or could not run.'
}
