# Gubb desktop starter

This folder is a copyable Win32 project and a `dotnet new` template. Win32 is
the default; choose Wayland when generating a Linux project. The project uses
the package-owned `GubbForm` build integration, so an ordinary package restore
and Visual Studio Build/F5 compile the declared HTML forms. The local
`Gubb.Build` tool manifest is retained for explicit compiler commands, but
ordinary builds do not require `dotnet tool restore`.

The checked-in Windows and Wayland package pins and optional compiler tool use
Gubb SDK `0.8.1`. Keep them on the same exact version from a matched SDK feed.
The package feed must contain the selected release; NuGet.org remains enabled
for its dependencies.

## Set up Visual Studio once

Install the .NET 10 SDK and Visual Studio with the .NET desktop development
workload. Download and extract the [Gubb 0.8.1 SDK ZIP](https://github.com/tomp502/Gubb/releases/download/v0.8.1/Gubb-SDK-0.8.1.zip),
then add its `packages` directory as a NuGet package source:

```text
<extracted-sdk>/packages
```

In Visual Studio, open **Tools > NuGet Package Manager > Package Manager
Settings > Package Sources**, add the path above, and leave NuGet.org enabled for
third-party dependencies. Then open this `.csproj`, allow restore, and use
ordinary **Build** or **F5**. The default target is Win32. The package targets
compile each declared `GubbForm` during the normal build and embed it as the
named resource.

The equivalent CLI setup is:

```powershell
dotnet nuget add source '<extracted-sdk>/packages' --name GubbLocal
dotnet restore
dotnet build
dotnet run
```

Do not add the local feed as the only NuGet source: packages also use
dependencies from NuGet.org. The package feed and exact package version must
come from the same SDK release.

## Create a project

Copy this folder to create a project outside the checkout:

```powershell
Copy-Item .\samples\Gubb.Starter ..\HelloGubb -Recurse
```

Or install this folder as a local template and generate a project in a
different directory:

```powershell
dotnet new install .\samples\Gubb.Starter
dotnet new gubb-starter --name HelloGubb --output ..\HelloGubb
dotnet new gubb-starter --name HelloWayland --platform Wayland --output ..\HelloWayland
```

The generated project is standalone; it does not need the Gubb source checkout
or a copied build-target file. The template excludes repository-only files and
keeps the HTML, CSS and form resource declarations together. Uninstall the
folder template with `dotnet new uninstall <absolute-path-to-samples/Gubb.Starter>`
and install it again to pick up template edits.

## Edit the form

`Form.html` declares the controls and `Form.css` styles them. Keep the IDs used
by `StarterForm.cs` when changing the markup:

```html
<button id="increment" class="starter-increment">Add one</button>
```

```css
.starter-increment { width: 180px; }
```

Build or press F5 again. The package build integration validates form inputs
and output paths, compiles the form in memory, then writes the compiled resource
under `obj` for embedding. Linked CSS and imports remain bounded to the project
directory. Compiler diagnostics fail the normal build. For a form with a root
binding model, declare its helper class on the `GubbForm` item:

```xml
<GubbForm Include="Form.html"
          OutputFile="Form.gubb"
          ResourceName="MyApp.Form.gubb"
          BindingClass="MyApp.FormBindings" />
```

Build once after adding a binding model or changing `BindingClass`, then build
again after later changes. The form target includes an existing generated
helper in its design-time compile; it does not create a new helper just to
update editor suggestions. The default resource name follows the project
relative HTML path with a `.gubb` suffix. Set `ResourceName` explicitly when
the form loads a different manifest name. Changing `OutputFile` changes the
intermediate file name; it does not select the resource name or binding class.

The form links `Form.css` from `Form.html`, so a project-local stylesheet works
without a separate compiler command:

```html
<link rel="stylesheet" href="Form.css">
<label id="summary" class="summary">Ready</label>
```

```css
.summary { font-weight: bold; }
```

If another build step generates `Form.css`, arrange for it to finish before
`CompileStarterForms` and include its own inputs in the project build. The form
target tracks project CSS files for ordinary Visual Studio builds. A Designer
draft is separate: Apply previews it, while Save writes authored files and does
not run an external generator.

## Optional explicit compiler

The project-local `Gubb.Build` manifest is pinned to the matching SDK version.
Restore the tool only when using an explicit compiler command, from the same
local feed configured above:

```powershell
dotnet tool restore --add-source '<extracted-sdk>/packages'
dotnet tool run gubb-build preflight-html --project-root . --intermediate-root .\obj\manual --form Form.html .\obj\manual\Form.gubb
dotnet tool run gubb-build compile-html Form.html .\obj\manual\Form.gubb --project-root .
```

The build-integrated route is preferred for this starter because it also
validates output/resource identity and embeds the resource. The standalone
compiler is useful when producing or inspecting a `.gubb` file outside a
project build.

## Select a platform

Win32 is the default and targets `net10.0-windows`. Wayland targets `net10.0`;
build and run that project on Linux with a Wayland compositor and its Vulkan
runtime libraries. Run the Wayland build from a local Wayland session with the native Linux runner. Visual Studio has no WSL launch profile for the
`WaylandDebug` configuration. Select the package
platform on the command line with
`-p:GubbStarterPlatform=Wayland`. A Windows build does not prove Wayland runtime
behaviour, and a package-only build does not prove native input or compositor
behaviour.

Keep the platform package and optional compiler tool on the same SDK version.
For a new project, follow the public [first application guide](https://tomp502.github.io/Gubb/first-application.html).
