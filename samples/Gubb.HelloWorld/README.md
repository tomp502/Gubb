# Gubb Hello World

The project opens a blank 640×400 Gubb window with an empty authored form.

## Build from the checkout

Open `Gubb.slnx`, set `Gubb.HelloWorld` as the startup project, and press F5. On Windows the default is Win32; `WaylandDebug` selects the Wayland target and run it from a local Wayland session using the native Linux runner. The default build uses Gubb source projects and compiles `Form.html` during the normal build.

From this directory, build the source-backed targets with:

```powershell
dotnet build Gubb.HelloWorld.csproj -c Release -p:GubbPlatform=Win32
dotnet build Gubb.HelloWorld.csproj -c Release -p:GubbPlatform=Wayland
```

## Build a package-only copy

Copy this directory outside the checkout, excluding `bin` and `obj`. Set `<GubbUsePackages>true</GubbUsePackages>` in the project file for ordinary Visual Studio restore/build, or pass `-p:GubbUsePackages=true` to the CLI. Register the package source that contains the selected matched SDK, leaving NuGet.org enabled for dependencies. The package mode uses the package-owned `GubbForm` integration and has no source-project or shared-target dependency.

Set `GubbPackageVersion` to an exact matched SDK version available from your configured package sources. `GUBB_PACKAGE_FEED` can add a local package source for restore. For example:

```powershell
dotnet build Gubb.HelloWorld.csproj -c Release -p:GubbUsePackages=true -p:GubbPlatform=Win32
dotnet build Gubb.HelloWorld.csproj -c Release -p:GubbUsePackages=true -p:GubbPlatform=Wayland
```

Package mode requires the version pinned in `GubbPackageVersion` to exist in your configured sources.
