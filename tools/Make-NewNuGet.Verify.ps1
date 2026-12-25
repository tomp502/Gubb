$script:GubbSdkPackageIds = @('Gubb.Windows', 'Gubb.Wayland', 'Gubb.Build', 'Gubb.UiPilot')
$script:GubbSdkDevelopmentVersionPattern = '^0\.1\.0-dev\.(?<series>0|[1-9][0-9]*)\.(?<revision>0|[1-9][0-9]*)$'

function Get-GubbStarterPlatformReferences {
    [CmdletBinding()]
    param([Parameter(Mandatory)][xml] $Project)

    $references = @($Project.SelectNodes("//*[local-name()='PackageReference']"))
    $platformReferences = @{}
    foreach ($id in @('Gubb.Windows', 'Gubb.Wayland')) {
        $selectedReferences = @($references | Where-Object { $_.GetAttribute('Include') -ceq $id })
        if ($selectedReferences.Count -ne 1) { throw "Starter must contain exactly one conditional $id package reference; found $($selectedReferences.Count)." }
        $reference = $selectedReferences[0]
        $expectedPlatform = if ($id -ceq 'Gubb.Windows') { 'Win32' } else { 'Wayland' }
        $conditionPattern = '^\s*([''""])\$\(GubbStarterPlatform\)\1\s*==\s*([''""])' +
            [regex]::Escape($expectedPlatform) + '\2\s*$'
        if ($reference.GetAttribute('Condition') -cnotmatch $conditionPattern) {
            throw "$id reference is not guarded by its $expectedPlatform platform condition."
        }
        $platformReferences[$id] = $reference
    }

    return $platformReferences
}

function Test-GubbStarterProjectPin {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][xml] $Project,
        [Parameter(Mandatory)][string] $Version
    )

    $platformReferences = Get-GubbStarterPlatformReferences -Project $Project
    foreach ($id in @('Gubb.Windows', 'Gubb.Wayland')) {
        $reference = $platformReferences[$id]
        if ($reference.GetAttribute('Version') -cne "[$Version]") {
            throw "Starter project does not pin $id to [$Version]."
        }
    }
}

function New-GubbPreparedStarter {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string] $SourceRoot,
        [Parameter(Mandatory)][string] $Destination,
        [Parameter(Mandatory)][string] $Version
    )

    $source = [IO.Path]::GetFullPath($SourceRoot)
    $starterSource = Join-Path $source 'samples/Gubb.Starter'
    $destinationRoot = [IO.Path]::GetFullPath($Destination)
    if (-not (Test-Path -LiteralPath (Join-Path $starterSource 'Gubb.Starter.csproj') -PathType Leaf)) {
        throw "Starter project missing under $source."
    }
    if (Test-Path -LiteralPath $destinationRoot) {
        if (@(Get-ChildItem -LiteralPath $destinationRoot -Force).Count -ne 0) { throw "Prepared starter destination must be empty: $destinationRoot" }
    } else {
        New-Item -ItemType Directory -Path $destinationRoot -Force | Out-Null
    }

    $sourcePrefix = $starterSource.TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    $files = [IO.Directory]::EnumerateFiles($starterSource, '*', [IO.SearchOption]::AllDirectories)
    foreach ($file in $files) {
        $relative = $file.Substring($sourcePrefix.Length)
        $parts = $relative -split '[\\/]'
        if ($parts | Where-Object { $_ -in @('bin', 'obj') }) { continue }
        $name = [IO.Path]::GetFileName($relative)
        if ($relative -ieq 'README.md' -or $relative -ieq 'Gubb.Starter.Build.targets' -or
            $name -match '(?i)(\.user|\.suo|\.lock(?:\.json)?|\.filelist(?:absolute)?(?:\.txt)?)$') { continue }

        $target = Join-Path $destinationRoot $relative
        $targetDirectory = Split-Path -Parent $target
        if (-not (Test-Path -LiteralPath $targetDirectory -PathType Container)) { New-Item -ItemType Directory -Path $targetDirectory -Force | Out-Null }
        [IO.File]::Copy($file, $target, $false)
    }

    $globalJson = Join-Path $source 'global.json'
    if (-not (Test-Path -LiteralPath $globalJson -PathType Leaf)) { throw "Source SDK policy file missing: $globalJson" }
    [IO.File]::Copy($globalJson, (Join-Path $destinationRoot 'global.json'), $false)

    $projectPath = Join-Path $destinationRoot 'Gubb.Starter.csproj'
    [xml]$project = Get-Content -LiteralPath $projectPath -Raw
    $platformReferences = Get-GubbStarterPlatformReferences -Project $project
    foreach ($id in @('Gubb.Windows', 'Gubb.Wayland')) {
        $reference = $platformReferences[$id]
        $reference.SetAttribute('Version', "[$Version]")
    }
    $project.Save($projectPath)

    $manifestPath = Join-Path $destinationRoot '.config/dotnet-tools.json'
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    $tool = $manifest.tools.'Gubb.Build'
    if ($null -eq $tool) { throw 'Starter tool manifest does not contain Gubb.Build.' }
    $tool.version = $Version
    $manifest | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath $manifestPath -Encoding utf8
    return $destinationRoot
}

function Get-GubbNuGetSha256 {
    param([Parameter(Mandatory)][string] $Path)
    (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToUpperInvariant()
}

function Read-GubbNuGetArchive {
    param(
        [Parameter(Mandatory)][string] $Path,
        [Parameter(Mandatory)][string] $ExpectedId,
        [Parameter()][string] $ExpectedVersion,
        [Parameter()][string] $ExpectedCommit
    )

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [System.IO.Compression.ZipFile]::OpenRead($Path)
    try {
        $nuspecs = @($archive.Entries | Where-Object { $_.FullName -match '(^|/)[^/]+\.nuspec$' })
        if ($nuspecs.Count -ne 1) { throw "Expected one nuspec in $Path; found $($nuspecs.Count)." }
        $reader = [System.IO.StreamReader]::new($nuspecs[0].Open())
        try { [xml] $nuspec = $reader.ReadToEnd() } finally { $reader.Dispose() }
        $metadata = $nuspec.SelectSingleNode("//*[local-name()='metadata']")
        if ($null -eq $metadata) { throw "Nuspec metadata is missing in $Path." }
        $id = $metadata.SelectSingleNode("*[local-name()='id']").InnerText
        $version = $metadata.SelectSingleNode("*[local-name()='version']").InnerText
        $repository = $metadata.SelectSingleNode("*[local-name()='repository']")
        $commit = if ($null -eq $repository) { $null } else { $repository.GetAttribute('commit') }
        if ($id -cne $ExpectedId -or ($ExpectedVersion -and $version -cne $ExpectedVersion) -or ($ExpectedCommit -and $commit -ine $ExpectedCommit)) {
            throw "Archive metadata mismatch in $Path. Expected $ExpectedId $ExpectedVersion from $ExpectedCommit; found $id $version from '$commit'."
        }
        $dependencies = @($metadata.SelectNodes(".//*[local-name()='dependency']") | ForEach-Object {
            [pscustomobject]@{ Id = $_.GetAttribute('id'); Version = $_.GetAttribute('version') }
        })
        [pscustomobject]@{
            Id = $id; Version = $version; SourceCommit = $commit; ArchiveName = [IO.Path]::GetFileName($Path)
            Sha256 = Get-GubbNuGetSha256 -Path $Path; Dependencies = $dependencies
            Entries = @($archive.Entries | ForEach-Object FullName)
        }
    }
    finally { $archive.Dispose() }
}

function Invoke-GubbNuGetLogged {
    param(
        [Parameter(Mandatory)][string] $FilePath,
        [Parameter(Mandatory)][string[]] $ArgumentList,
        [Parameter(Mandatory)][string] $LogPath,
        [Parameter(Mandatory)][string] $WorkingDirectory
    )
    "PS> $FilePath $($ArgumentList -join ' ')" | Set-Content -LiteralPath $LogPath -Encoding utf8
    Push-Location -LiteralPath $WorkingDirectory
    try {
        & $FilePath @ArgumentList *>&1 | Tee-Object -FilePath $LogPath -Append | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "Command failed with exit code $LASTEXITCODE. See $LogPath" }
    }
    finally { Pop-Location }
}

function Get-GubbRestoredPackage {
    param(
        [Parameter(Mandatory)] $Assets,
        [Parameter(Mandatory)][string] $Id,
        [Parameter(Mandatory)][string] $Version,
        [Parameter(Mandatory)][string] $PackageCache
    )
    $matches = @($Assets.libraries.PSObject.Properties | Where-Object { $_.Name -ceq "$Id/$Version" -and $_.Value.type -ceq 'package' })
    if ($matches.Count -ne 1) { throw "Restore did not resolve exactly one $Id $Version archive." }
    $cacheDirectory = Join-Path $PackageCache (Join-Path $Id.ToLowerInvariant() $Version.ToLowerInvariant())
    $archivePath = Join-Path $cacheDirectory "$($Id.ToLowerInvariant()).$Version.nupkg"
    if (-not (Test-Path -LiteralPath $archivePath -PathType Leaf)) { throw "Restored archive missing: $archivePath" }
    [pscustomobject]@{ Id = $Id; Version = $Version; CacheArchive = $archivePath; Sha256 = Get-GubbNuGetSha256 $archivePath }
}

function Get-GubbCachedPackage {
    param(
        [Parameter(Mandatory)][string] $Id,
        [Parameter(Mandatory)][string] $Version,
        [Parameter(Mandatory)][string] $PackageCache
    )
    $cacheDirectory = Join-Path $PackageCache (Join-Path $Id.ToLowerInvariant() $Version.ToLowerInvariant())
    $archivePath = Join-Path $cacheDirectory "$($Id.ToLowerInvariant()).$Version.nupkg"
    if (-not (Test-Path -LiteralPath $archivePath -PathType Leaf)) { throw "Cached tool archive missing: $archivePath" }
    [pscustomobject]@{ Id = $Id; Version = $Version; CacheArchive = $archivePath; Sha256 = Get-GubbNuGetSha256 $archivePath }
}

function Test-GubbSdkCandidate {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string] $SourceRoot,
        [Parameter(Mandatory)][string] $CandidateFeed,
        [Parameter(Mandatory)][string] $Version,
        [Parameter(Mandatory)][string] $Commit,
        [Parameter(Mandatory)][string] $VerificationRoot,
        [Parameter(Mandatory)][string] $NuGetConfig,
        [Parameter(Mandatory)][string] $LogRoot,
        [Parameter()][string] $PreparedStarter
    )
    $ErrorActionPreference = 'Stop'

    $source = (Resolve-Path -LiteralPath $SourceRoot).Path
    $feed = (Resolve-Path -LiteralPath $CandidateFeed).Path
    $config = (Resolve-Path -LiteralPath $NuGetConfig).Path
    $verification = [IO.Path]::GetFullPath($VerificationRoot)
    $logs = [IO.Path]::GetFullPath($LogRoot)
    if ($Version -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$') { throw "Invalid package version: $Version" }
    if ($Commit -notmatch '^[0-9a-fA-F]{40}$') { throw 'Commit must be a full 40-character Git SHA.' }
    if (-not (Test-Path -LiteralPath (Join-Path $source 'samples/Gubb.Starter/Gubb.Starter.csproj') -PathType Leaf)) { throw "Starter project missing under $source." }
    $sourceHead = (& git -C $source rev-parse HEAD 2>$null).Trim()
    if ($LASTEXITCODE -ne 0 -or $sourceHead -ine $Commit) { throw "SourceRoot HEAD '$sourceHead' does not match candidate commit '$Commit'." }
    if ((Test-Path -LiteralPath $verification) -and @(Get-ChildItem -LiteralPath $verification -Force).Count -ne 0) {
        throw "VerificationRoot must be empty when this proof starts: $verification"
    }
    if (-not (Test-Path -LiteralPath $verification)) { New-Item -ItemType Directory -Path $verification -Force | Out-Null }
    if (-not (Test-Path -LiteralPath $logs)) { New-Item -ItemType Directory -Path $logs -Force | Out-Null }
    if ((Get-Item -LiteralPath $verification -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'VerificationRoot cannot be a reparse point.' }

    $ids = @($script:GubbSdkPackageIds)
    $configXml = [xml](Get-Content -LiteralPath $config -Raw)
    $candidateKeys = @($configXml.configuration.packageSourceMapping.packageSource | Where-Object {
        $patterns = @($_.package | ForEach-Object { [string]$_.pattern })
        @($ids | Where-Object { $_ -notin $patterns }).Count -eq 0
    } | ForEach-Object { [string]$_.key })
    if ($candidateKeys.Count -ne 1) { throw 'NuGet.Config must map all four Gubb package ids to exactly one candidate source.' }
    $candidateSourceKey = $candidateKeys[0]
    $candidateSources = @($configXml.configuration.packageSources.add | Where-Object key -eq $candidateSourceKey | ForEach-Object { [string]$_.value })
    if ($candidateSources.Count -ne 1 -or [IO.Path]::GetFullPath($candidateSources[0]).TrimEnd('\') -ine $feed.TrimEnd('\')) {
        throw 'NuGet.Config candidate source must resolve to CandidateFeed.'
    }
    $mappedIds = @($configXml.configuration.packageSourceMapping.packageSource | Where-Object key -eq $candidateSourceKey |
        ForEach-Object { $_.package } | ForEach-Object { [string]$_.pattern } | Sort-Object -Unique)
    if (($mappedIds -join ',') -cne (($ids | Sort-Object) -join ',')) { throw 'Candidate source must map exactly the four Gubb release package ids.' }

    $candidateFiles = @(Get-ChildItem -LiteralPath $feed -File -Force)
    if ($candidateFiles.Count -ne $ids.Count -or @(Get-ChildItem -LiteralPath $feed -Directory -Force).Count -ne 0) {
        throw "CandidateFeed must contain exactly $($ids.Count) regular .nupkg archives."
    }
    $packages = [System.Collections.Generic.List[object]]::new()
    $packageById = @{}
    foreach ($id in $ids) {
        $archivePath = Join-Path $feed "$id.$Version.nupkg"
        if (-not (Test-Path -LiteralPath $archivePath -PathType Leaf)) { throw "Candidate archive missing: $archivePath" }
        $record = Read-GubbNuGetArchive -Path $archivePath -ExpectedId $id -ExpectedVersion $Version -ExpectedCommit $Commit
        if ((Get-Item -LiteralPath $archivePath -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Candidate archive cannot be a reparse point: $archivePath" }
        $packages.Add([pscustomobject]@{ Id = $record.Id; Version = $record.Version; SourceCommit = $record.SourceCommit; ArchiveName = $record.ArchiveName; Sha256 = $record.Sha256 })
        $packageById[$id] = $record
    }
    if (@($packageById['Gubb.UiPilot'].Dependencies).Count -ne 1 -or
        $packageById['Gubb.UiPilot'].Dependencies[0].Id -cne 'Gubb.Windows' -or
        $packageById['Gubb.UiPilot'].Dependencies[0].Version -cne "[$Version]") {
        throw 'Gubb.UiPilot must depend on exactly Gubb.Windows at the exact candidate version.'
    }
    if (@($packageById['Gubb.UiPilot'].Entries | Where-Object { $_ -match '(^|/)Gubb\.UiPilot\.dll$' }).Count -ne 1) {
        throw 'Gubb.UiPilot archive must contain its driver assembly.'
    }
    if (@($packageById['Gubb.Windows'].Entries | Where-Object { $_ -match '(^|/)Gubb\.(UiPilot|Testing)\.dll$' }).Count -ne 0 -or
        @($packageById['Gubb.Windows'].Dependencies | Where-Object Id -eq 'Gubb.UiPilot').Count -ne 0) {
        throw 'Gubb.Windows must not carry the UiPilot assembly or dependency.'
    }

    $savedLocation = Get-Location
    $savedFeed = $env:GUBB_PACKAGE_FEED
    $savedCliHome = $env:DOTNET_CLI_HOME
    $savedPackages = $env:NUGET_PACKAGES
    $savedHttpCache = $env:NUGET_HTTP_CACHE_PATH
    $savedTelemetry = $env:DOTNET_CLI_TELEMETRY_OPTOUT
    $savedNoLogo = $env:DOTNET_NOLOGO
    $savedFirstTime = $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE
    $savedGlobalTools = $env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH
    $savedCertificate = $env:DOTNET_GENERATE_ASPNET_CERTIFICATE
    $consumers = [System.Collections.Generic.List[object]]::new()
    $driver = $null
    try {
        $env:GUBB_PACKAGE_FEED = $null
        $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
        $env:DOTNET_NOLOGO = '1'
        $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
        $env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
        $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'

        $preparedStarterRoot = if ($PreparedStarter) {
            $resolvedStarter = (Resolve-Path -LiteralPath $PreparedStarter).Path
            if (-not (Test-Path -LiteralPath (Join-Path $resolvedStarter 'Gubb.Starter.csproj') -PathType Leaf)) { throw "Prepared starter project missing: $resolvedStarter" }
            if (-not (Test-Path -LiteralPath (Join-Path $resolvedStarter 'global.json') -PathType Leaf)) { throw "Prepared starter SDK policy missing: $resolvedStarter" }
            $resolvedStarter
        } else {
            $defaultStarter = Join-Path $verification 'prepared-starter'
            New-GubbPreparedStarter -SourceRoot $source -Destination $defaultStarter -Version $Version
        }
        [xml]$preparedProject = Get-Content -LiteralPath (Join-Path $preparedStarterRoot 'Gubb.Starter.csproj') -Raw
        foreach ($id in @('Gubb.Windows', 'Gubb.Wayland')) {
            $platformReferences = @($preparedProject.SelectNodes("//*[local-name()='PackageReference' and @Include='$id']"))
            if ($platformReferences.Count -ne 1 -or $platformReferences[0].GetAttribute('Version') -cne "[$Version]") { throw "Prepared starter must pin exactly one $id reference to $Version." }
            $expectedPlatform = if ($id -ceq 'Gubb.Windows') { 'Win32' } else { 'Wayland' }
            if ($platformReferences[0].GetAttribute('Condition') -notmatch [regex]::Escape($expectedPlatform)) { throw "$id prepared starter reference has the wrong platform condition." }
        }
        $preparedManifest = Get-Content -LiteralPath (Join-Path $preparedStarterRoot '.config/dotnet-tools.json') -Raw | ConvertFrom-Json
        if ($null -eq $preparedManifest.tools.'Gubb.Build' -or $preparedManifest.tools.'Gubb.Build'.version -cne $Version) { throw "Prepared starter must pin Gubb.Build to $Version." }

        foreach ($platform in @('Win32', 'Wayland')) {
            $root = Join-Path $verification "consumer-$platform"
            New-Item -ItemType Directory -Path $root -Force | Out-Null
            Copy-Item -LiteralPath $preparedStarterRoot -Destination (Join-Path $root 'Gubb.Starter') -Recurse -Force
            $projectPath = Join-Path $root 'Gubb.Starter/Gubb.Starter.csproj'
            $expectedRuntime = if ($platform -eq 'Win32') { 'Gubb.Windows' } else { 'Gubb.Wayland' }
            $manifestPath = Join-Path $root 'Gubb.Starter/.config/dotnet-tools.json'
            Copy-Item -LiteralPath $config -Destination (Join-Path $root 'NuGet.Config')

            $rid = if ($platform -eq 'Win32') { 'win-x64' } else { 'linux-x64' }
            $platformArg = "-p:GubbStarterPlatform=$platform"
            $projectDirectory = Split-Path -Parent $projectPath
            $cache = Join-Path $verification "cache-$platform"
            $env:DOTNET_CLI_HOME = Join-Path $cache 'dotnet-home'
            $env:NUGET_PACKAGES = Join-Path $cache 'packages'
            $env:NUGET_HTTP_CACHE_PATH = Join-Path $cache 'http'
            foreach ($path in @($env:DOTNET_CLI_HOME, $env:NUGET_PACKAGES, $env:NUGET_HTTP_CACHE_PATH)) { New-Item -ItemType Directory -Path $path -Force | Out-Null }
            $prefix = Join-Path $logs $platform.ToLowerInvariant()
            Invoke-GubbNuGetLogged dotnet @('restore', $projectPath, $platformArg, '-r', $rid, '--configfile', (Join-Path $root 'NuGet.Config'), '--packages', $env:NUGET_PACKAGES, '-p:DisableImplicitNuGetFallbackFolder=true', '-p:DisableImplicitLibraryPacksFolder=true') "$prefix-restore.log" $projectDirectory
            Invoke-GubbNuGetLogged dotnet @('tool', 'restore', '--configfile', (Join-Path $root 'NuGet.Config'), '--tool-manifest', $manifestPath) "$prefix-tool-restore.log" $projectDirectory
            Invoke-GubbNuGetLogged dotnet @('tool', 'list', '--local') "$prefix-tool-list.log" $projectDirectory
            if ((Get-Content -LiteralPath "$prefix-tool-list.log" -Raw) -notmatch ('Gubb\.Build\s+' + [regex]::Escape($Version))) { throw "Gubb.Build $Version was not installed for $platform." }
            Invoke-GubbNuGetLogged dotnet @('build', $projectPath, '-c', 'Release', $platformArg, '-r', $rid, '--no-restore') "$prefix-build.log" $projectDirectory
            $publish = Join-Path $verification "publish-$platform"
            New-Item -ItemType Directory -Path $publish -Force | Out-Null
            Invoke-GubbNuGetLogged dotnet @('publish', $projectPath, '-c', 'Release', $platformArg, '-r', $rid, '--no-restore', '--self-contained', 'false', '-o', $publish) "$prefix-publish.log" $projectDirectory

            $assetsPath = Join-Path $projectDirectory 'obj/project.assets.json'
            $assets = Get-Content -LiteralPath $assetsPath -Raw | ConvertFrom-Json
            if (@($assets.libraries.PSObject.Properties | Where-Object { $_.Name -like 'Gubb.UiPilot/*' }).Count -ne 0) { throw "$platform starter unexpectedly resolves Gubb.UiPilot." }
            $runtimeId = if ($platform -eq 'Win32') { 'Gubb.Windows' } else { 'Gubb.Wayland' }
            $resolved = [System.Collections.Generic.List[object]]::new()
            $runtimeRecord = Get-GubbRestoredPackage -Assets $assets -Id $runtimeId -Version $Version -PackageCache $env:NUGET_PACKAGES
            $toolRecord = Get-GubbCachedPackage -Id 'Gubb.Build' -Version $Version -PackageCache $env:NUGET_PACKAGES
            foreach ($record in @($runtimeRecord, $toolRecord)) {
                $id = $record.Id
                if ($record.Sha256 -cne $packageById[$id].Sha256) { throw "Resolved $id bytes differ from the candidate archive." }
                $resolved.Add([pscustomobject]@{ Id = $id; Version = $Version; Sha256 = $record.Sha256 })
            }
            $generated = @(Get-ChildItem -LiteralPath (Join-Path $projectDirectory 'obj') -Filter Form.gubb -File -Recurse)
            if ($generated.Count -ne 1) { throw "Expected one compiled Form.gubb for $platform; found $($generated.Count)." }
            $assemblyPath = Join-Path $publish 'Gubb.Starter.dll'
            if (-not (Test-Path -LiteralPath $assemblyPath -PathType Leaf)) { throw "Published starter assembly missing: $assemblyPath" }
            $assembly = [System.Reflection.Assembly]::Load([IO.File]::ReadAllBytes($assemblyPath))
            $resource = $assembly.GetManifestResourceStream('GubbStarter.Form.gubb')
            if ($null -eq $resource) { throw "Embedded GubbStarter.Form.gubb missing for $platform." }
            try { $embeddedHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($resource)) } finally { $resource.Dispose() }
            $generatedHash = Get-GubbNuGetSha256 $generated[0].FullName
            if ($embeddedHash -cne $generatedHash) { throw "Compiled and embedded form bytes differ for $platform." }
            $consumers.Add([pscustomobject]@{
                Platform = $platform; RuntimeIdentifier = $rid; Project = $projectPath; Assets = $assetsPath
                PublishedAssembly = $assemblyPath; ResolvedPackages = @($resolved); TestingExcluded = $true
                GeneratedForm = $generated[0].FullName; GeneratedFormSha256 = $generatedHash; EmbeddedFormSha256 = $embeddedHash
                Logs = @("$($platform.ToLowerInvariant())-restore.log", "$($platform.ToLowerInvariant())-tool-restore.log", "$($platform.ToLowerInvariant())-build.log", "$($platform.ToLowerInvariant())-publish.log")
            })
        }

        foreach ($platform in @('Win32', 'Wayland')) {
            $formRoot = Join-Path $verification "consumer-GubbForm-$platform"
            New-Item -ItemType Directory -Path $formRoot -Force | Out-Null
            Copy-Item -LiteralPath (Join-Path $source 'global.json') -Destination $formRoot
            Copy-Item -LiteralPath $config -Destination (Join-Path $formRoot 'NuGet.Config')
            $runtimeId = if ($platform -eq 'Win32') { 'Gubb.Windows' } else { 'Gubb.Wayland' }
            $tfm = if ($platform -eq 'Win32') { 'net10.0-windows' } else { 'net10.0' }
            $rid = if ($platform -eq 'Win32') { 'win-x64' } else { 'linux-x64' }
            $formProject = @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>__TFM__</TargetFramework><OutputType>Exe</OutputType><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally></PropertyGroup>
  <ItemGroup><PackageReference Include="__RUNTIME__" Version="[__VERSION__]" /></ItemGroup>
  <ItemGroup><GubbForm Include="App.html" ResourceName="ExactForm.App.gubb" /></ItemGroup>
</Project>
'@.Replace('__TFM__', $tfm).Replace('__RUNTIME__', $runtimeId).Replace('__VERSION__', $Version)
            $formProjectPath = Join-Path $formRoot 'ExactForm.csproj'
            Set-Content -LiteralPath $formProjectPath -Value $formProject -Encoding utf8
            Set-Content -LiteralPath (Join-Path $formRoot 'Program.cs') -Value 'internal static class Program { private static void Main() { } }' -Encoding utf8
            Set-Content -LiteralPath (Join-Path $formRoot 'App.html') -Value '<link rel="stylesheet" href="App.css"><div class="proof"><label id="status">Package form</label></div>' -Encoding utf8
            Set-Content -LiteralPath (Join-Path $formRoot 'App.css') -Value '.proof { display: flex; width: 100%; height: 100%; } #status { font-size: 18px; }' -Encoding utf8
            $cache = Join-Path $verification "cache-GubbForm-$platform"
            $env:DOTNET_CLI_HOME = Join-Path $cache 'dotnet-home'
            $env:NUGET_PACKAGES = Join-Path $cache 'packages'
            $env:NUGET_HTTP_CACHE_PATH = Join-Path $cache 'http'
            foreach ($path in @($env:DOTNET_CLI_HOME, $env:NUGET_PACKAGES, $env:NUGET_HTTP_CACHE_PATH)) { New-Item -ItemType Directory -Path $path -Force | Out-Null }
            $prefix = Join-Path $logs "gubbform-$($platform.ToLowerInvariant())"
            Invoke-GubbNuGetLogged dotnet @('restore', $formProjectPath, '-r', $rid, '--configfile', (Join-Path $formRoot 'NuGet.Config'), '--packages', $env:NUGET_PACKAGES, '-p:DisableImplicitNuGetFallbackFolder=true', '-p:DisableImplicitLibraryPacksFolder=true') "$prefix-restore.log" $formRoot
            Invoke-GubbNuGetLogged dotnet @('build', $formProjectPath, '-c', 'Release', '-r', $rid, '--no-restore') "$prefix-build.log" $formRoot
            $buildAssetsPath = Join-Path $formRoot 'obj/project.assets.json'
            $buildAssets = Get-Content -LiteralPath $buildAssetsPath -Raw | ConvertFrom-Json
            if (@($buildAssets.libraries.PSObject.Properties | Where-Object { $_.Name -like 'Gubb.UiPilot/*' -or $_.Name -like 'Gubb.Build/*' }).Count -ne 0) { throw "$platform GubbForm build resolves compiler or UiPilot runtime packages." }
            $runtime = Get-GubbRestoredPackage -Assets $buildAssets -Id $runtimeId -Version $Version -PackageCache $env:NUGET_PACKAGES
            if ($runtime.Sha256 -cne $packageById[$runtimeId].Sha256) { throw "$platform GubbForm runtime bytes differ from candidate archive." }
            $buildGenerated = @(Get-ChildItem -LiteralPath (Join-Path $formRoot 'obj') -Filter App.gubb -File -Recurse)
            if ($buildGenerated.Count -ne 1) { throw "Expected one build-generated App.gubb for $platform; found $($buildGenerated.Count)." }
            $buildAssemblyPath = Join-Path $formRoot "bin/Release/$tfm/$rid/ExactForm.dll"
            if (-not (Test-Path -LiteralPath $buildAssemblyPath -PathType Leaf)) { throw "$platform build consumer assembly missing." }
            $buildAssembly = [System.Reflection.Assembly]::Load([IO.File]::ReadAllBytes($buildAssemblyPath))
            $buildResource = $buildAssembly.GetManifestResourceStream('ExactForm.App.gubb')
            if ($null -eq $buildResource) { throw "$platform build assembly lacks ExactForm.App.gubb." }
            try { $buildEmbeddedHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($buildResource)) } finally { $buildResource.Dispose() }
            $buildGeneratedHash = Get-GubbNuGetSha256 $buildGenerated[0].FullName
            if ($buildEmbeddedHash -cne $buildGeneratedHash) { throw "$platform build-generated and embedded GubbForm bytes differ." }

            $directRoot = Join-Path $verification "consumer-GubbForm-$platform-direct"
            New-Item -ItemType Directory -Path $directRoot -Force | Out-Null
            foreach ($name in @('global.json', 'NuGet.Config', 'ExactForm.csproj', 'Program.cs', 'App.html', 'App.css')) { Copy-Item -LiteralPath (Join-Path $formRoot $name) -Destination $directRoot }
            $directProjectPath = Join-Path $directRoot 'ExactForm.csproj'
            $directPrefix = Join-Path $logs "gubbform-$($platform.ToLowerInvariant())-direct"
            Invoke-GubbNuGetLogged dotnet @('restore', $directProjectPath, '-r', $rid, '--configfile', (Join-Path $directRoot 'NuGet.Config'), '--packages', $env:NUGET_PACKAGES, '-p:DisableImplicitNuGetFallbackFolder=true', '-p:DisableImplicitLibraryPacksFolder=true') "$directPrefix-restore.log" $directRoot
            $directPublish = Join-Path $verification "publish-GubbForm-$platform"
            New-Item -ItemType Directory -Path $directPublish -Force | Out-Null
            Invoke-GubbNuGetLogged dotnet @('publish', $directProjectPath, '-c', 'Release', '-r', $rid, '--no-restore', '--self-contained', 'false', '-o', $directPublish) "$directPrefix-publish.log" $directRoot
            $directAssetsPath = Join-Path $directRoot 'obj/project.assets.json'
            $directAssets = Get-Content -LiteralPath $directAssetsPath -Raw | ConvertFrom-Json
            if (@($directAssets.libraries.PSObject.Properties | Where-Object { $_.Name -like 'Gubb.UiPilot/*' -or $_.Name -like 'Gubb.Build/*' }).Count -ne 0) { throw "$platform direct GubbForm consumer resolves compiler or UiPilot runtime packages." }
            $directRuntime = Get-GubbRestoredPackage -Assets $directAssets -Id $runtimeId -Version $Version -PackageCache $env:NUGET_PACKAGES
            if ($directRuntime.Sha256 -cne $packageById[$runtimeId].Sha256) { throw "$platform direct consumer runtime bytes differ from candidate archive." }
            $publishGenerated = @(Get-ChildItem -LiteralPath (Join-Path $directRoot 'obj') -Filter App.gubb -File -Recurse)
            if ($publishGenerated.Count -ne 1) { throw "Expected one direct-publish-generated App.gubb for $platform; found $($publishGenerated.Count)." }
            $assemblyPath = Join-Path $directPublish 'ExactForm.dll'
            if (-not (Test-Path -LiteralPath $assemblyPath -PathType Leaf)) { throw "$platform published GubbForm consumer assembly missing." }
            $unexpectedCompilerFiles = @(Get-ChildItem -LiteralPath $directPublish -File -Recurse | Where-Object { $_.Name -match '^(Gubb\.Build|Gubb\.Build\.deps|Gubb\.Build\.runtimeconfig|Gubb\.(UiPilot|Testing))(\.|$)' })
            if ($unexpectedCompilerFiles.Count -ne 0) { throw "$platform publish contains compiler or UiPilot files: $($unexpectedCompilerFiles.Name -join ', ')." }
            $depsPath = Join-Path $directPublish 'ExactForm.deps.json'
            if (-not (Test-Path -LiteralPath $depsPath -PathType Leaf)) { throw "$platform published GubbForm dependency manifest missing." }
            $deps = Get-Content -LiteralPath $depsPath -Raw | ConvertFrom-Json
            if (@($deps.libraries.PSObject.Properties | Where-Object { $_.Name -match '^(Gubb\.Build|Gubb\.(UiPilot|Testing))/' }).Count -ne 0) { throw "$platform published dependency manifest contains compiler or UiPilot entries." }
            $assembly = [System.Reflection.Assembly]::Load([IO.File]::ReadAllBytes($assemblyPath))
            $resource = $assembly.GetManifestResourceStream('ExactForm.App.gubb')
            if ($null -eq $resource) { throw "$platform direct publish assembly lacks ExactForm.App.gubb." }
            try { $embeddedHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($resource)) } finally { $resource.Dispose() }
            $generatedHash = Get-GubbNuGetSha256 $publishGenerated[0].FullName
            if ($embeddedHash -cne $generatedHash) { throw "$platform direct-publish-generated and embedded GubbForm bytes differ." }
            if ($generatedHash -cne $buildGeneratedHash) { throw "$platform ordinary build and fresh direct-publish GubbForm bytes differ." }
            $compilerTree = @($packageById[$runtimeId].Entries | Where-Object { $_ -match '^tools/Gubb\.Build/' })
            if ($compilerTree.Count -eq 0) { throw "$runtimeId candidate lacks its packaged tools/Gubb.Build compiler tree." }
            if (@($packageById[$runtimeId].Entries | Where-Object { $_ -match '^lib/[^/]+/Gubb\.Build\.dll$' }).Count -ne 0) { throw "$runtimeId candidate exposes Gubb.Build as a runtime assembly." }
            $consumers.Add([pscustomobject]@{
                Platform = $platform; Kind = 'OrdinaryGubbForm'; Project = $formProjectPath; BuildAssets = $buildAssetsPath
                DirectProject = $directProjectPath; DirectAssets = $directAssetsPath; PublishedAssembly = $assemblyPath; RuntimeIdentifier = $rid
                ResolvedPackages = @([pscustomobject]@{ Id = $runtimeId; Version = $Version; Sha256 = $runtime.Sha256 })
                TestingExcluded = $true; BuildGeneratedFormSha256 = $buildGeneratedHash; BuildEmbeddedFormSha256 = $buildEmbeddedHash
                DirectPublishGeneratedFormSha256 = $generatedHash; DirectPublishEmbeddedFormSha256 = $embeddedHash
                CompilerPackagedUnderTools = $true; CompilerExcludedFromRuntime = $true
                Logs = @("gubbform-$($platform.ToLowerInvariant())-restore.log", "gubbform-$($platform.ToLowerInvariant())-build.log", "gubbform-$($platform.ToLowerInvariant())-direct-restore.log", "gubbform-$($platform.ToLowerInvariant())-direct-publish.log")
            })
        }

        $driverRoot = Join-Path $verification 'consumer-Testing'
        New-Item -ItemType Directory -Path $driverRoot -Force | Out-Null
        Copy-Item -LiteralPath (Join-Path $source 'global.json') -Destination $driverRoot
        Copy-Item -LiteralPath $config -Destination (Join-Path $driverRoot 'NuGet.Config')
        @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net10.0-windows7.0</TargetFramework><OutputType>Library</OutputType><Nullable>enable</Nullable><ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally></PropertyGroup>
  <ItemGroup><PackageReference Include="Gubb.UiPilot" Version="__VERSION__" /></ItemGroup>
</Project>
'@.Replace('__VERSION__', "[$Version]") | Set-Content -LiteralPath (Join-Path $driverRoot 'TestingConsumer.csproj') -Encoding utf8
        'public static class TestingConsumer { public static string PackageApi() => typeof(Gubb.UiPilot.GubbTestOptions).FullName!; }' |
            Set-Content -LiteralPath (Join-Path $driverRoot 'TestingConsumer.cs') -Encoding utf8
        $driverCache = Join-Path $verification 'cache-Testing'
        $env:DOTNET_CLI_HOME = Join-Path $driverCache 'dotnet-home'
        $env:NUGET_PACKAGES = Join-Path $driverCache 'packages'
        $env:NUGET_HTTP_CACHE_PATH = Join-Path $driverCache 'http'
        foreach ($path in @($env:DOTNET_CLI_HOME, $env:NUGET_PACKAGES, $env:NUGET_HTTP_CACHE_PATH)) { New-Item -ItemType Directory -Path $path -Force | Out-Null }
        Invoke-GubbNuGetLogged dotnet @('restore', (Join-Path $driverRoot 'TestingConsumer.csproj'), '-r', 'win-x64', '--configfile', (Join-Path $driverRoot 'NuGet.Config'), '--packages', $env:NUGET_PACKAGES, '-p:DisableImplicitNuGetFallbackFolder=true', '-p:DisableImplicitLibraryPacksFolder=true') (Join-Path $logs 'testing-restore.log') $driverRoot
        Invoke-GubbNuGetLogged dotnet @('build', (Join-Path $driverRoot 'TestingConsumer.csproj'), '-c', 'Release', '-r', 'win-x64', '--no-restore') (Join-Path $logs 'testing-build.log') $driverRoot
        $driverAssetsPath = Join-Path $driverRoot 'obj/project.assets.json'
        $driverAssets = Get-Content -LiteralPath $driverAssetsPath -Raw | ConvertFrom-Json
        $driverResolved = [System.Collections.Generic.List[object]]::new()
        foreach ($id in @('Gubb.UiPilot', 'Gubb.Windows')) {
            $record = Get-GubbRestoredPackage -Assets $driverAssets -Id $id -Version $Version -PackageCache $env:NUGET_PACKAGES
            if ($record.Sha256 -cne $packageById[$id].Sha256) { throw "Testing consumer resolved $id bytes differ from candidate." }
            $driverResolved.Add([pscustomobject]@{ Id = $id; Version = $Version; Sha256 = $record.Sha256 })
        }
        $driverPackageDirectory = Join-Path $env:NUGET_PACKAGES (Join-Path 'gubb.uipilot' $Version.ToLowerInvariant())
        $driverPackageAssembly = @(Get-ChildItem -LiteralPath $driverPackageDirectory -Filter Gubb.UiPilot.dll -File -Recurse)
        if ($driverPackageAssembly.Count -ne 1) { throw 'Resolved Gubb.UiPilot package does not contain exactly one Gubb.UiPilot.dll driver assembly.' }
        $driverAssembly = Join-Path $driverRoot 'bin/Release/net10.0-windows7.0/win-x64/TestingConsumer.dll'
        if (-not (Test-Path -LiteralPath $driverAssembly -PathType Leaf)) { throw 'Testing package API consumer assembly was not compiled.' }
        $driver = [pscustomobject]@{ Project = (Join-Path $driverRoot 'TestingConsumer.csproj'); Assets = $driverAssetsPath; Assembly = $driverAssembly; PackageAssembly = $driverPackageAssembly[0].FullName; RuntimeIdentifier = 'win-x64'; ResolvedPackages = @($driverResolved); AppLaunched = $false; Logs = @('testing-restore.log', 'testing-build.log') }

        foreach ($id in @('Gubb.Windows', 'Gubb.Wayland', 'Gubb.UiPilot')) {
            $entries = @($packageById[$id].Entries)
            $libraryAssemblies = @($entries | Where-Object { $_ -match '^lib/[^/]+/Gubb(?:\.[^/]+)?\.dll$' })
            if ($id -ne 'Gubb.UiPilot' -and $libraryAssemblies.Count -eq 0) { throw "$id archive has no direct framework assemblies under lib/<tfm>." }
            foreach ($assemblyEntry in $libraryAssemblies) {
                $xmlEntry = [regex]::Replace($assemblyEntry, '\.dll$', '.xml')
                if (@($entries | Where-Object { $_ -ceq $xmlEntry }).Count -ne 1) { throw "$id archive must contain exactly one direct XML documentation file for $assemblyEntry." }
            }
        }
        foreach ($id in @('Gubb.Windows', 'Gubb.Wayland')) {
            $entries = @($packageById[$id].Entries)
            foreach ($requiredEntry in @('build/Gubb.Packaging.Forms.targets', 'build/Gubb.Starter.Build.targets', 'tools/Gubb.Build/Gubb.Build.dll', 'tools/Gubb.Build/Gubb.Build.deps.json', 'tools/Gubb.Build/Gubb.Build.runtimeconfig.json', 'tools/Gubb.Notifications.Generator/Gubb.Notifications.Generator.dll')) {
                if ($requiredEntry -notin $entries) { throw "$id archive is missing required build-time payload '$requiredEntry'." }
            }
            $generatorDlls = @($entries | Where-Object { $_ -match '^tools/Gubb\.Notifications\.Generator/[^/]+\.dll$' })
            if ($generatorDlls.Count -ne 1) {
                throw "$id archive must contain exactly one RID-neutral Gubb binding generator DLL under tools/Gubb.Notifications.Generator."
            }
            $runtimeGeneratorDlls = @($entries | Where-Object { $_ -match '^lib/[^/]+/Gubb\.Notifications\.Generator\.dll$' })
            if ($runtimeGeneratorDlls.Count -ne 0) {
                throw "$id archive must not expose the Gubb binding generator as a runtime library."
            }
            $roslynAssemblies = @($entries | Where-Object { $_ -match '(^|/)Microsoft\.CodeAnalysis[^/]*\.dll$' })
            if ($roslynAssemblies.Count -ne 0) {
                throw "$id archive must not package Roslyn compiler assemblies as runtime files."
            }
        }

        foreach ($item in $candidateFiles) {
            $archive = Join-Path $feed $item.Name
            if ((Get-GubbNuGetSha256 $archive) -cne $packages.Where({ $_.ArchiveName -ceq $item.Name }).Sha256) { throw "Candidate archive changed during verification: $archive" }
        }
        [pscustomobject]@{ Packages = @($packages); Consumers = @($consumers); Driver = $driver }
    }
    finally {
        $env:GUBB_PACKAGE_FEED = $savedFeed
        $env:DOTNET_CLI_HOME = $savedCliHome
        $env:NUGET_PACKAGES = $savedPackages
        $env:NUGET_HTTP_CACHE_PATH = $savedHttpCache
        $env:DOTNET_CLI_TELEMETRY_OPTOUT = $savedTelemetry
        $env:DOTNET_NOLOGO = $savedNoLogo
        $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = $savedFirstTime
        $env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = $savedGlobalTools
        $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = $savedCertificate
        Set-Location -LiteralPath $savedLocation
    }
}
