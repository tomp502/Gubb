# Counter form

See the public [form authoring guide](https://tomp502.github.io/Gubb/form-authoring.html) for the supported XAML subset and CSS precedence.

The same `CounterForm` host is used by the Win32 and Wayland samples.
`GubbApplication.Run(new CounterForm())` selects the target's host and uses
Vulkan by default. Both executables accept an optional
`--frame native|gubb|frameless` request. Win32 also accepts `--renderer gdi`
(`--gdi` remains an alias); Wayland accepts only `--renderer vulkan`.
The Win32 GDI renderer supports all three ordinary frame requests. Both
executables also accept `--ui html|xaml|mixed`; HTML remains the default.

The form's `OnLoad` callback sets the count to 7 and wires the typed C# button
`Click` event. Each form starts at 0 so the initial load value is visible.
`html` selects `CounterForm.html`, `xaml` selects `CounterForm.xaml`, and
`mixed` selects `CounterForm.Mixed.xaml`. All three link `CounterForm.css` and
keep the same IDs, classes, text and event wiring. The mixed form adds
`View.Resources` setters and direct XAML attributes to show their interaction
with CSS; the bespoke hover rule is scoped to the mixed form. No C# local-style override is
used for the layout. A CSS-free runnable XAML layout remains an open authoring
choice and is not selected by these examples.

Open `Gubb.Counter.Win32.csproj` or `Gubb.Counter.Wayland.csproj` in Visual
Studio and use the Win32 `Project` or Wayland `Project (Linux)` profile. The Win32 project has a `GDI renderer`
profile. The checkout's default route builds all three shared forms; the normal
project build compiles them into `obj` and embeds the HTML resource as
`Gubb.Counter.CounterForm.gubb`, plus distinct XAML and mixed resources.
Package consumers use the HTML/CSS copy-out
route below;
when the canonical shared source is absent, choose a matched runtime and form
compiler version from the SDK. Run the Wayland project in a local Wayland
session.

```csharp
GubbApplication.Run(new CounterForm());

// Win32 only: choose GDI while leaving the frame request independent.
GubbApplication.Run(new CounterForm(), Win32Hosting.CreateGdiRendering());
```

Examples:

```powershell
dotnet run --project samples/Gubb.Counter.Win32 -- --renderer gdi --frame gubb
dotnet run --project samples/Gubb.Counter.Win32 -- --frame native --ui xaml
dotnet run --project samples/Gubb.Counter.Win32 -- --ui mixed
dotnet run --project samples/Gubb.Counter.Wayland -- --renderer vulkan --frame gubb
```

In the source checkout, the normal project build compiles the shared HTML and
both XAML forms into the project's `obj` directory. Edit the shared HTML,
XAML or CSS, then use Build or F5 in Visual Studio; no separate form-compiler
command is needed. The two project files keep their normal Win32 and Wayland
defaults:

```powershell
dotnet build samples/Gubb.Counter.Win32/Gubb.Counter.Win32.csproj -c Release
dotnet build samples/Gubb.Counter.Wayland/Gubb.Counter.Wayland.csproj -c Release -r linux-x64
```

The explicit `tools/Gubb.Build compile-html <input.html|input.xaml>` route
remains available when maintaining a checked-in `.gubb` snapshot; it is not
part of the ordinary source build.

The checkout keeps one canonical `CounterForm` and its three source forms under
`samples/Shared/Counter`. For package consumers, copy the C# source into each
project and the editable HTML and `CounterForm.css` into that project's
`Forms` directory. Package integration compiles the project-local HTML/CSS
pair and embeds the same HTML resource name. This copy-out route needs no
checkout path, build tool or checked-in `.gubb` file. The current matched
`0.8.1` compiler supports HTML and XAML. This copy-out recipe deliberately
copies only the HTML/CSS form, so these package projects offer the HTML route.
To use `--ui xaml` or `--ui mixed`, also copy the matching XAML forms into each
project's `Forms` directory; the projects include those forms when the files
exist.

Run this PowerShell block from the repository root. It stages Win32 and
Wayland projects outside the checkout and copies the Visual Studio launch
profiles. Open either copied project in Visual Studio: the Win32 copy uses its
`Project` profile and the Wayland copy uses `Project (Linux)`. Run the Wayland
copy in a local Wayland session with the native Linux runner. The copied
projects use the package version configured in their project files; use a
matching package feed for both platform projects. The commands below publish
both projects; they do not launch them.

```powershell
$packageFeed = Read-Host 'Enter the absolute local package feed path'
if ([string]::IsNullOrWhiteSpace($packageFeed) -or -not [IO.Path]::IsPathRooted($packageFeed)) { throw 'Enter an absolute local package feed path.' }
$sampleRoot = Join-Path ([IO.Path]::GetTempPath()) ("gubb-counter-consumer-" + [guid]::NewGuid().ToString('N'))
$sampleWin32 = Join-Path $sampleRoot 'samples/Gubb.Counter.Win32'
$sampleWayland = Join-Path $sampleRoot 'samples/Gubb.Counter.Wayland'
New-Item -ItemType Directory -Force (Join-Path $sampleWin32 'Forms'), (Join-Path $sampleWayland 'Forms'), (Join-Path $sampleWin32 'Properties'), (Join-Path $sampleWayland 'Properties') | Out-Null
Copy-Item samples/Gubb.Counter.Win32/Gubb.Counter.Win32.csproj, samples/Gubb.Counter.Win32/Program.cs $sampleWin32
Copy-Item samples/Gubb.Counter.Wayland/Gubb.Counter.Wayland.csproj, samples/Gubb.Counter.Wayland/Program.cs $sampleWayland
Copy-Item samples/Gubb.Counter.Win32/Properties/launchSettings.json (Join-Path $sampleWin32 'Properties')
Copy-Item samples/Gubb.Counter.Wayland/Properties/launchSettings.json (Join-Path $sampleWayland 'Properties')
Copy-Item samples/Shared/Counter/CounterForm.cs $sampleWin32
Copy-Item samples/Shared/Counter/CounterForm.cs $sampleWayland
Copy-Item samples/Shared/Counter/CounterForm.html (Join-Path $sampleWin32 'Forms')
Copy-Item samples/Shared/Counter/CounterForm.html (Join-Path $sampleWayland 'Forms')
Copy-Item samples/Shared/Counter/CounterForm.css (Join-Path $sampleWin32 'Forms')
Copy-Item samples/Shared/Counter/CounterForm.css (Join-Path $sampleWayland 'Forms')
dotnet publish (Join-Path $sampleWin32 'Gubb.Counter.Win32.csproj') -c Release -r win-x64 --self-contained false -p:RestoreAdditionalProjectSources=$packageFeed -o (Join-Path $sampleRoot 'out/win32')
dotnet publish (Join-Path $sampleWayland 'Gubb.Counter.Wayland.csproj') -c Release -r linux-x64 --self-contained false -p:RestoreAdditionalProjectSources=$packageFeed -o (Join-Path $sampleRoot 'out/wayland')
```

Edit the copied `Forms/CounterForm.html` to change the consumer's form. The
build uses the compiler bundled with the selected
matched package set.
