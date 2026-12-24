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

function Read-DefaultProperty([string] $projectPath, [string] $propertyName) {
    [xml]$project = Get-Content -LiteralPath $projectPath -Raw
    $values = @($project.SelectNodes("//*[local-name()='$propertyName']") |
        ForEach-Object { $_.InnerText.Trim() } | Where-Object { $_ })
    if ($values.Count -ne 1) { throw "Expected one default $propertyName value in $projectPath." }
    return $values[0]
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

$inventoryPath = Join-Path $RepositoryRoot 'tools/public-samples.json'
$inventory = Get-Content -LiteralPath $inventoryPath -Raw | ConvertFrom-Json
foreach ($project in ($inventory.projects | Where-Object {
    $_.kind -ceq 'package' -and $null -ne $_.PSObject.Properties['versionProperty']
})) {
    $projectPath = Join-Path $RepositoryRoot ([string]$project.path)
    if ((Read-DefaultProperty $projectPath ([string]$project.versionProperty)) -cne $SdkVersion) {
        throw "public-samples.json does not match the $($project.versionProperty) default in $projectPath."
    }
}
