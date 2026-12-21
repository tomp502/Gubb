# Two-form starter fixture

This package-only fixture shows two compiled HTML forms in one project. It uses
the same package-owned `GubbForm` integration as the single-form starter, with
stable resource names for both forms even though their source files share the
basename `Form.html`. The project is standalone; it no longer imports build
targets from a sibling checkout directory.

The two forms are authored in `Forms/Counter/Form.html` and
`Forms/Status/Form.html`, with shared and local stylesheets. Counter opens
owned, independent and deliberately failing Status forms. The owned Status
vetoes the first Counter close request; the second request closes both. The
independent form remains open when Counter closes. The failed `OnLoad` action
is caught by Counter, which remains usable.

Use one exact version for the selected Windows or Wayland runtime package and
the optional `Gubb.Build` tool. The public [Gubb 0.8.1 SDK ZIP](https://github.com/tomp502/Gubb/releases/download/v0.8.1/Gubb-SDK-0.8.1.zip)
contains the starter and local package feed.

## Build and edit

After extracting the SDK ZIP, add its `packages` directory as a NuGet package
source in Visual Studio and leave NuGet.org enabled for third-party
dependencies. Open
`Gubb.Starter.TwoForm.csproj`, allow restore, then use ordinary **Build** or
**F5**. The default is Win32. The package target compiles both `GubbForm` items
and embeds them under their explicit resource names; no manual tool restore is
needed for this path.

On the CLI, after configuring the local feed once:

```powershell
dotnet restore
dotnet build
dotnet run
```

To copy this project outside the checkout, copy only `samples/Gubb.Starter.TwoForm`.
It no longer depends on a sibling `Gubb.Starter` folder. Keep both form trees
and the project together so the linked stylesheets stay within the project
root.

Edit the HTML and CSS files, then build normally. The package integration
validates the declared form inputs, output paths and resource names before
compiling the forms into the intermediate directory. Compiler errors fail the
build. A matching local `Gubb.Build` manifest is present for optional explicit
compiler use; ordinary Build/F5 does not restore or invoke the local tool.

For the Wayland route, use the `WaylandDebug` configuration and run the
application in a local Wayland session.

## Manual checks

- Increment the counter, open an owned Status and verify its initial `OnLoad`
  text and named action. Close Counter once to see retry guidance, then close
  Status and reopen it. Close Counter twice; both forms should close.
- Open an independent Status and close Counter. Status should remain usable;
  close it as the last window and confirm the application exits.
- Trigger the deliberate failing `OnLoad`. Counter should report the caught
  sample failure and remain usable.
- Build on Win32 and Wayland and check that both embedded resources retain
  distinct names. Wayland runtime behaviour must be checked on Linux; a
  cross-build does not establish compositor or native input behaviour.
