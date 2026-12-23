[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $RepositoryRoot,
    [Parameter(Mandatory)][string] $SdkVersion
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if ($SdkVersion -cnotmatch '\A(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\z') {
    throw 'SDK version must be stable x.y.z.'
}

function Read-PackagePin([string] $projectPath, [string] $packageId) {
    [xml]$project = Get-Content -LiteralPath $projectPath -Raw
    $references = @($project.SelectNodes("//*[local-name()='PackageReference' and @Include='$packageId']"))
    if ($references.Count -ne 1) { throw "Expected one $packageId package pin in $projectPath." }

    $version = $references[0].GetAttribute('Version')
    if ($version -cnotmatch '^\[([0-9]+\.[0-9]+\.[0-9]+)\]$') { throw "Expected an exact stable $packageId pin in $projectPath; found '$version'." }
    return $Matches[1]
}

foreach ($starterPath in @('samples/Gubb.Starter', 'samples/Gubb.Starter.TwoForm')) {
    $projectPath = Join-Path $RepositoryRoot (Join-Path $starterPath ((Split-Path $starterPath -Leaf) + '.csproj'))
    foreach ($packageId in @('Gubb.Windows', 'Gubb.Wayland')) {
        if ((Read-PackagePin $projectPath $packageId) -cne $SdkVersion) {
            throw "public-samples.json does not match the $packageId pin in $projectPath."
        }
    }

    $toolManifestPath = Join-Path $RepositoryRoot (Join-Path $starterPath '.config/dotnet-tools.json')
    $toolManifest = Get-Content -LiteralPath $toolManifestPath -Raw | ConvertFrom-Json
    if ($toolManifest.tools.'Gubb.Build'.version -cne $SdkVersion) {
        throw "public-samples.json does not match the Gubb.Build pin in $toolManifestPath."
    }
}

$backgroundPath = Join-Path $RepositoryRoot 'samples/BackgroundWork.Consumer/Gubb.BackgroundWork.Consumer.csproj'
[xml]$backgroundProject = Get-Content -LiteralPath $backgroundPath -Raw
$backgroundPins = @($backgroundProject.SelectNodes("//*[local-name()='GubbPackageVersion']") |
    ForEach-Object { $_.InnerText.Trim() } | Where-Object { $_ })
if ($backgroundPins.Count -ne 1 -or $backgroundPins[0] -cne $SdkVersion) {
    throw 'public-samples.json does not match the single BackgroundWork.Consumer package version.'
}
