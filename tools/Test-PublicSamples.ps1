[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('windows', 'linux')][string] $HostPlatform,
    [Parameter()][string] $SdkZip,
    [Parameter(Mandatory)][string] $OutputRoot,
    [Parameter()][string] $ManifestPath,
    [Parameter()][string] $ChecksumsPath,
    [Parameter()][string] $ExpectedSourceCommit,
    [Parameter()][string] $ExpectedPackSha256,
    [Parameter()][string] $ExpectedSdkVersion,
    [Parameter()][string] $ExpectedReleaseCommit,
    [Parameter()][switch] $PackagesOnly,
    [Parameter()][switch] $CleanupProjectOutput
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$sampleCommit = (& git -C $repoRoot rev-parse HEAD).Trim()
if ($LASTEXITCODE -ne 0 -or $sampleCommit -cnotmatch '^[0-9a-f]{40}$') { throw 'Could not identify the checked sample source commit.' }
$inventory = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'public-samples.json') -Raw | ConvertFrom-Json
$hostToken = if ($HostPlatform -ceq 'windows') { 'Win32' } else { 'Linux' }
$runtimeId = if ($HostPlatform -ceq 'windows') { 'win-x64' } else { 'linux-x64' }
$sdkVersion = [string]$inventory.sdkVersion
if ($PackagesOnly) {
    if ([string]::IsNullOrWhiteSpace($ExpectedSdkVersion)) {
        throw 'Package-only verification requires the expected released SDK version.'
    }
    if ([string]::IsNullOrWhiteSpace($ExpectedReleaseCommit) -or $ExpectedReleaseCommit -cnotmatch '^[0-9a-f]{40}$') {
        throw 'Package-only verification requires a full lowercase released SDK source commit.'
    }
}
if ($ExpectedSdkVersion -and $ExpectedSdkVersion -cne $sdkVersion) {
    throw "Requested released SDK $ExpectedSdkVersion does not match the public sample pin $sdkVersion."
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
    $projectDirectory = Split-Path -Parent (Resolve-Path -LiteralPath $projectPath).Path
    $forms = [Collections.Generic.List[string]]::new()

    foreach ($form in $project.SelectNodes("//*[local-name()='GubbForm' or local-name()='GubbStarterForm']")) {
        $resourceName = $form.GetAttribute('ResourceName')
        if (-not [string]::IsNullOrWhiteSpace($resourceName)) {
            $forms.Add($resourceName.Replace('$(RootNamespace)', $rootNamespace))
            continue
        }

        if ($form.LocalName -cne 'GubbForm') { continue }

        $inputPath = $form.GetAttribute('Include')
        if ([string]::IsNullOrWhiteSpace($inputPath)) {
            throw "$projectPath has a GubbForm without ResourceName or Include."
        }
        if ($inputPath -match '\$|@\(|%\(|[*?;]') {
            # MSBuild resolves dynamic includes; their explicit starter-route names remain checked.
            continue
        }

        $absoluteInputPath = [IO.Path]::GetFullPath($inputPath, $projectDirectory)
        $projectRelativePath = [IO.Path]::GetRelativePath($projectDirectory, $absoluteInputPath)
        $resourceName = [IO.Path]::ChangeExtension($projectRelativePath, '.gubb').Replace('\', '/')
        $forms.Add($resourceName)
    }

    return @($forms | Sort-Object -CaseSensitive -Unique)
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
        $patterns = if ($sourceKey -ceq 'sdk') { @('Gubb.Windows', 'Gubb.Linux', 'Gubb.Build', 'Gubb.UiPilot') } else { @('*') }
        foreach ($pattern in $patterns) {
            $package = $xml.CreateElement('package')
            $package.SetAttribute('pattern', $pattern)
            $packageSource.AppendChild($package) | Out-Null
        }
    }
    $xml.Save($configPath)
}

function Remove-OwnedDirectory([string] $path, [string] $parentPath, [string] $leafName) {
    if ([IO.Path]::GetFileName($leafName) -cne $leafName -or $leafName -cin @('.', '..')) {
        throw "Refusing to remove an invalid project directory name: $leafName"
    }
    if (-not (Test-Path -LiteralPath $path -PathType Container)) { return }

    $resolvedParent = (Resolve-Path -LiteralPath $parentPath).Path
    $resolvedPath = (Resolve-Path -LiteralPath $path).Path
    $relativePath = [IO.Path]::GetRelativePath($resolvedParent, $resolvedPath)
    if ($relativePath -cne $leafName) {
        throw "Refusing to remove a directory outside its intended project path: $resolvedPath"
    }

    Remove-Item -LiteralPath $path -Recurse -Force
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
    if ($project.forms -and $expectedForms.Count -eq 0) { throw "$($project.path) has no expected form resource names." }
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
    & (Join-Path $PSScriptRoot 'Test-PublicSamplePins.ps1') -RepositoryRoot $repoRoot -SdkVersion $sdkVersion

    if ([string]::IsNullOrWhiteSpace($SdkZip) -or -not (Test-Path -LiteralPath $SdkZip -PathType Leaf)) {
        throw "The public release does not provide the pinned Gubb-SDK-$sdkVersion.zip."
    }

    $resolvedZip = (Resolve-Path -LiteralPath $SdkZip).Path
    $manifest = & (Join-Path $PSScriptRoot 'Test-SdkReleaseAssets.ps1') `
        -SdkZip $resolvedZip -SdkVersion $sdkVersion -ManifestPath $ManifestPath -ChecksumsPath $ChecksumsPath `
        -ExpectedSourceCommit $ExpectedSourceCommit -ExpectedPackSha256 $ExpectedPackSha256
    if ($ExpectedReleaseCommit -and $null -eq $manifest) {
        throw 'Released SDK source commit cannot be verified without manifest.json and SHA256SUMS.txt.'
    }
    if ($ExpectedReleaseCommit -and $null -ne $manifest -and $manifest.SourceCommit -ine $ExpectedReleaseCommit) {
        throw 'Released SDK manifest source commit does not match the requested release commit.'
    }
    if ($null -ne $manifest) { $sdkCommit = [string]$manifest.SourceCommit }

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
    if ($PackagesOnly -and $project.kind -cne 'package') {
        $results.Add([pscustomobject]@{ Project = $project.path; Status = 'Unselected'; Host = $HostPlatform; Detail = 'Released SDK verification checks package consumers only.' })
        continue
    }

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

    $publishParent = Join-Path $OutputRoot "publish/$runtimeId"
    New-Item -ItemType Directory -Force -Path $publishParent | Out-Null
    $outputPath = Join-Path $publishParent $name
    New-Item -ItemType Directory -Path $outputPath | Out-Null
    $arguments = @('publish', (Join-Path $repoRoot ([string]$project.path)), '--configuration', 'Release', '--runtime', $runtimeId, '--self-contained', 'false', '--output', $outputPath)
    if ($project.kind -ceq 'source') { $arguments += '-p:GubbPackageVersion=' }
    $platformProperty = Read-OptionalProperty $project 'platformProperty'
    if ($platformProperty) {
        $platformToken = if ($HostPlatform -ceq 'windows') { 'Win32' } else {
            $linuxPlatformValue = Read-OptionalProperty $project 'linuxPlatformValue'
            if ($linuxPlatformValue) { [string]$linuxPlatformValue } else { $hostToken }
        }
        $arguments += "-p:$platformProperty=$platformToken"
    }
    $versionProperty = Read-OptionalProperty $project 'versionProperty'
    if ($project.kind -ceq 'package' -and $versionProperty) { $arguments += "-p:$versionProperty=$sdkVersion" }
    $savedPackageEnvironment = @{
        DOTNET_CLI_HOME = $env:DOTNET_CLI_HOME
        DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = $env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH
        NUGET_PACKAGES = $env:NUGET_PACKAGES
        NUGET_HTTP_CACHE_PATH = $env:NUGET_HTTP_CACHE_PATH
        GUBB_PACKAGE_FEED = $env:GUBB_PACKAGE_FEED
    }
    if ($project.kind -ceq 'package') {
        $packageCachePath = Join-Path $packageCacheRoot $name
        New-Item -ItemType Directory -Force -Path $packageCachePath | Out-Null
        $env:DOTNET_CLI_HOME = Join-Path $packageCachePath 'dotnet-home'
        $env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
        $env:NUGET_PACKAGES = Join-Path $packageCachePath 'packages'
        $env:NUGET_HTTP_CACHE_PATH = Join-Path $packageCachePath 'http-cache'
        $env:GUBB_PACKAGE_FEED = $feedPath
        New-Item -ItemType Directory -Force -Path $env:DOTNET_CLI_HOME, $env:NUGET_PACKAGES, $env:NUGET_HTTP_CACHE_PATH | Out-Null
        $arguments += "-p:RestoreConfigFile=$packageConfigPath"
    }
    $projectFailure = $null
    $cleanupFailure = $null
    try {
        Invoke-LoggedCommand $name 'dotnet' $arguments $logDirectory
        Confirm-PublishedApplication $project $outputPath
    }
    catch {
        $projectFailure = $_.Exception.Message
        Write-Warning $projectFailure
    }
    finally {
        foreach ($environmentName in $savedPackageEnvironment.Keys) {
            $value = $savedPackageEnvironment[$environmentName]
            if ($null -eq $value) {
                Remove-Item "Env:$environmentName" -ErrorAction SilentlyContinue
            }
            else {
                Set-Item "Env:$environmentName" $value
            }
        }
        if ($CleanupProjectOutput) {
            try {
                Remove-OwnedDirectory $outputPath $publishParent $name
                if ($project.kind -ceq 'package') {
                    Remove-OwnedDirectory $packageCachePath $packageCacheRoot $name
                }
            }
            catch {
                $cleanupFailure = $_.Exception.Message
                Write-Warning $cleanupFailure
            }
        }
    }

    if ($projectFailure -or $cleanupFailure) {
        $details = [Collections.Generic.List[string]]::new()
        if ($projectFailure) { $details.Add($projectFailure) }
        if ($cleanupFailure) { $details.Add("Cleanup failed: $cleanupFailure") }
        $result = [pscustomobject]@{ Project = $project.path; Status = 'Failed'; Host = $HostPlatform; RuntimeIdentifier = $runtimeId; Detail = ($details -join ' ') }
    }
    elseif ($CleanupProjectOutput) {
        $result = [pscustomobject]@{ Project = $project.path; Status = 'Passed'; Host = $HostPlatform; RuntimeIdentifier = $runtimeId }
    }
    else {
        $result = [pscustomobject]@{ Project = $project.path; Status = 'Passed'; Host = $HostPlatform; RuntimeIdentifier = $runtimeId; Output = $outputPath }
    }
    $results.Add($result)
    $resultsByPath[[string]$project.path] = $result
}

if (-not $PackagesOnly) {
    foreach ($project in ($inventory.projects | Where-Object kind -eq 'dependency')) {
        $consumerResult = $resultsByPath[[string]$project.consumer]
        $dependencyStatus = if ($null -ne $consumerResult -and $consumerResult.Status -ceq 'Passed') { 'BuiltByConsumer' } else { 'NotBuilt' }
        $results.Add([pscustomobject]@{ Project = $project.path; Status = $dependencyStatus; Host = $HostPlatform; Detail = $project.consumer })
    }
}

$summary = [pscustomobject]@{
    Host = $HostPlatform
    RuntimeIdentifier = $runtimeId
    SourceCommit = $sampleCommit
    SdkSource = if ([string]::IsNullOrWhiteSpace($ExpectedPackSha256)) { 'published release' } else { 'candidate pack' }
    SdkSourceCommit = $sdkCommit
    SdkVersion = $sdkVersion
    ReleasedSdkStatus = if ($sdkFailure) { 'Unavailable' } else { 'Passed' }
    ReleasedSdkDetail = $sdkFailure
    VerificationScope = if ($PackagesOnly) { 'released SDK and package consumers' } else { 'all classified samples and released SDK' }
    Projects = @($results)
}
$summary | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $OutputRoot 'summary.json') -Encoding utf8
$summary | ConvertTo-Json -Depth 8
if ($sdkFailure -or @($results | Where-Object { $_.Status -in @('Failed', 'Unavailable', 'NotBuilt') }).Count -gt 0) {
    throw 'One or more public sample or released-package checks failed or could not run.'
}
