# Gubb SDK 0.8.3

This SDK contains four matched local NuGet packages and one HTML/CSS starter:

- `Gubb.Windows` for Windows x64 applications.
- `Gubb.Linux` for Linux x64 desktop applications using X11 or Wayland.
- `Gubb.Build` for optional explicit HTML compilation.
- `Gubb.UiPilot` for Windows x64 test projects.

The packages share the same source revision. The SDK does not include the .NET
runtime, Vulkan driver or third-party NuGet dependencies. Restore those
dependencies from NuGet.org. Development requires the .NET 10 SDK. The starter
uses Vulkan by default and needs a working Vulkan driver. In a Wayland session, install `libwayland-client`,
`libwayland-cursor` and `libxkbcommon`. An X11 session needs an X server,
a window manager, `libxcb.so.1`, `libxkbcommon.so.0` and
`libxkbcommon-x11.so.0` (the `libxkbcommon-x11-0` package on Ubuntu).
See the [host and renderer guide](https://tomp502.github.io/Gubb/windows.html#renderer-heading)
for Software and OpenGL alternatives and their requirements.

## Restore the local packages

Extract the archive, then configure its `packages` directory as a NuGet source.
Use the absolute path in Visual Studio's NuGet package-source settings, and
leave NuGet.org enabled. For command-line restores, set the environment
variable to the same directory:

```powershell
$env:GUBB_PACKAGE_FEED = 'C:\path\to\Gubb-SDK-0.8.3\packages'
```

Keep NuGet.org enabled for dependencies which are not included in the local
feed. A local source does not make this an offline SDK.

## Create a project

Copy `starter` to a working directory or install it as a `dotnet new` template:

```powershell
dotnet new install C:\path\to\Gubb-SDK-0.8.3\starter
dotnet new gubb-starter --name HelloGubb --output C:\work\HelloGubb
```

The default project targets Windows. To create a Linux desktop project, select
the template platform. Its single Linux output chooses X11 or Wayland from the
local desktop session; it does not switch to the other host if opening fails:

```powershell
dotnet new gubb-starter --name HelloLinux --platform Linux --output C:\work\HelloLinux
```

The project references exactly `Gubb.Windows` or `Gubb.Linux` at version
`0.8.3`. The included local tool manifest also pins `Gubb.Build` to `0.8.3`.
Changing either pin requires a matching package source.

## Build and publish

The package-owned MSBuild targets compile the declared HTML and CSS forms during
ordinary builds and embed the result. No separate `dotnet tool restore` is
needed for Build, Visual Studio Build/F5 or publish:

```powershell
Set-Location C:\work\HelloGubb
dotnet restore
dotnet build -c Release
dotnet publish -c Release -r win-x64 --self-contained false -o .\publish\win-x64
```

For a Linux project, select the Linux target and Linux runtime identifier:

```powershell
dotnet restore -p:GubbStarterPlatform=Linux -r linux-x64
dotnet build -c Release -p:GubbStarterPlatform=Linux -r linux-x64 --no-restore
dotnet publish -c Release -p:GubbStarterPlatform=Linux -r linux-x64 --no-restore --self-contained false -o .\publish\linux-x64
```

Cross-publishing on Windows creates Linux output; it does not run or validate
the application on Linux. Run the application on a suitable Linux desktop system to
check its native libraries, compositor and graphics driver.

To verify a downloaded SDK ZIP on the current Windows x64 or Linux x64
machine, run the consumer check from the repository root:

```powershell
./tools/Test-Sdk.ps1 -SdkZip C:\path\to\Gubb-SDK-0.8.3.zip
```

The script reads the package version and source commit from the ZIP. CI may
also pass `-Version` and `-Commit` to require an exact release identity. The
check builds and publishes the shipped starter against the matching local
packages; it does not establish that a Linux application runs on a native
Wayland desktop when run elsewhere.

## Optional tools

Ordinary form builds use the compiler included by the runtime package's build
targets. To invoke the standalone HTML compiler, restore the starter's local
tool manifest from the same feed and run `gubb-build`:

```powershell
dotnet tool restore --add-source $env:GUBB_PACKAGE_FEED
dotnet tool run gubb-build compile-html Form.html Form.gubb --project-root .
```

`Gubb.UiPilot` is a separate Windows-only package for test projects. Linux
automation uses the source-built runner in a local desktop session; no Linux
UiPilot NuGet package is included. The Windows driver depends on the matching
`Gubb.Windows` package and is not required by applications.
