param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('win-x64', 'linux-x64')]
    [string] $Target
)

$ErrorActionPreference = 'Stop'

$version = '2.15.0'
$archiveName = "freetype-$version.tar.xz"
$archivePath = Join-Path $PSScriptRoot "..\artifacts\freetype\$archiveName"
$sourceUrl = "https://download.savannah.gnu.org/releases/freetype/$archiveName"
$expectedHash = '93CD47EB719C325107F2D3CF087D06299E944C3B48A40B55537302304DEA1DD5'
$artifactsRoot = Join-Path $PSScriptRoot '..\artifacts\freetype'
$sourceDirectory = Join-Path $artifactsRoot "source-$version"
$buildDirectory = Join-Path $artifactsRoot "build-$version-$Target"

New-Item -ItemType Directory -Force -Path $sourceDirectory, $buildDirectory | Out-Null
if (-not (Test-Path -LiteralPath $archivePath -PathType Leaf)) {
    $downloadPath = "$archivePath.download"
    Invoke-WebRequest -Uri $sourceUrl -OutFile $downloadPath
    Move-Item -LiteralPath $downloadPath -Destination $archivePath
}

$actualHash = (Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash
if ($actualHash -ne $expectedHash) {
    throw "Unexpected FreeType $version source hash at $archivePath. Remove the invalid archive before retrying."
}

# Build the checked release even when an earlier extraction was interrupted.
& tar -xJf $archivePath -C $sourceDirectory --strip-components=1
if ($LASTEXITCODE -ne 0) {
    throw "Could not extract $archivePath."
}

$cmakeArguments = @(
    '-S', $sourceDirectory,
    '-B', $buildDirectory,
    '-G', 'Ninja',
    '-DCMAKE_BUILD_TYPE=Release',
    '-DFT_DISABLE_HARFBUZZ=ON',
    '-DFT_DISABLE_BZIP2=ON',
    '-DFT_DISABLE_BROTLI=ON',
    '-DFT_DISABLE_PNG=ON',
    '-DFT_DISABLE_ZLIB=ON',
    '-DFT_DISABLE_HVF=ON'
)

$cmakeProjectInclude = Join-Path $buildDirectory 'gubb-freetype.cmake'
[System.IO.File]::WriteAllText(
    $cmakeProjectInclude,
    @"
# The private Linux asset must not supply the system libfreetype.so.6 identity.
cmake_language(DEFER CALL set_target_properties freetype PROPERTIES OUTPUT_NAME GubbFreeType)
cmake_language(DEFER CALL set_property TARGET freetype PROPERTY VERSION)
cmake_language(DEFER CALL set_property TARGET freetype PROPERTY SOVERSION)
"@
)
$cmakeArguments += "-DCMAKE_PROJECT_INCLUDE=$cmakeProjectInclude"

$cmakeArguments += '-DBUILD_SHARED_LIBS=ON'

if ($env:CMAKE_TOOLCHAIN_FILE) {
    $cmakeArguments += "-DCMAKE_TOOLCHAIN_FILE=$env:CMAKE_TOOLCHAIN_FILE"
}

if ($Target -eq 'win-x64') {
    $cmakeArguments += '-DCMAKE_MSVC_RUNTIME_LIBRARY=MultiThreaded$<$<CONFIG:Debug>:Debug>'
}
else {
    $cmakeArguments += '-DCMAKE_SHARED_LINKER_FLAGS=-s'
}

& cmake @cmakeArguments
if ($LASTEXITCODE -ne 0) {
    throw "CMake configuration failed for $Target with exit code $LASTEXITCODE."
}

& cmake --build $buildDirectory --config Release
if ($LASTEXITCODE -ne 0) {
    throw "CMake build failed for $Target with exit code $LASTEXITCODE."
}

$outputDirectory = Join-Path $PSScriptRoot '..\src\Gubb.Rendering.Text\Native' $Target
switch ($Target) {
    'win-x64' { $outputName = 'GubbFreeType.dll' }
    'linux-x64' { $outputName = 'libGubbFreeType.so' }
}

New-Item -ItemType Directory -Force -Path $outputDirectory | Out-Null
$destination = Join-Path $outputDirectory $outputName
Copy-Item -LiteralPath (Join-Path $buildDirectory $outputName) -Destination $destination -Force
Write-Host "Prepared $destination."
