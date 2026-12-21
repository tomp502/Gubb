# Gubb Calculator

A small standalone calculator using Gubb-drawn controls, the Vulkan renderer and the existing Win32 or Wayland host.

## Build and run

Build the Windows x64 Release app from the repository root:

```powershell
dotnet build samples/Calculator/Gubb.Calculator.csproj -c Release -r win-x64 --self-contained false
```

Build the Linux x64 Release app for Wayland from the repository root:

```powershell
dotnet build samples/Calculator/Gubb.Calculator.csproj -c Release -r linux-x64 --self-contained false
```

On Windows x64 with the .NET 10 runtime and the Vulkan prerequisites required by the existing Gubb host, launch the GUI executable directly:

```powershell
.\samples\Calculator\bin\Release\net10.0-windows\win-x64\Gubb.Calculator.exe
```

On Linux x64 with the .NET 10 runtime, a Wayland compositor and the Vulkan prerequisites required by the existing Gubb host, launch the apphost:

```sh
./samples/Calculator/bin/Release/net10.0/linux-x64/Gubb.Calculator
```

For development, `dotnet run --project samples/Calculator/Gubb.Calculator.csproj -c Release -r win-x64` selects Win32, while `dotnet run --project samples/Calculator/Gubb.Calculator.csproj -c Release -r linux-x64` selects Wayland. On Linux, omitting the RID also selects the Wayland target.

## Win32 renderer comparison

On Windows, pass `--renderer gdi` or `--renderer vulkan` to select a Win32 renderer. Renderer-only runs request the native system frame by default:

```powershell
.\samples\Calculator\bin\Release\net10.0-windows\win-x64\Gubb.Calculator.exe --renderer gdi
.\samples\Calculator\bin\Release\net10.0-windows\win-x64\Gubb.Calculator.exe --renderer vulkan
```

The window title and startup output identify the selected renderer and requested frame. With no arguments, the app keeps its default Vulkan renderer and GubbDrawn frame on both Win32 and Wayland. Renderer arguments are Win32-only. Win32 GDI supports Native, GubbDrawn and Frameless for ordinary windows; unsupported selections exit with code 2 before creating the UI host or window.

Calculator embeds one transparent PNG window icon and loads it once during setup. The same icon is supplied for Win32 Vulkan, Win32 GDI and Wayland launches; a Gubb-drawn effective frame shows it in the caption.

For the Win32 GDI comparison, set `GUBB_WINDOW_DIAGNOSTICS=1` in the launching PowerShell session before running `--renderer gdi` to opt that window into `UiWindowOptions.ShowDiagnostics`. The flag is sample-only and defaults off:

```powershell
$env:GUBB_WINDOW_DIAGNOSTICS = "1"
.\samples\Calculator\bin\Release\net10.0-windows\win-x64\Gubb.Calculator.exe --renderer gdi
```

## UI construction route

The `Gubb.Calculator` executable defaults to its compiled HTML/CSS form. Pass `--ui csharp` to build the same ordered controls and handlers directly in C#. Pass `--ui html` to select the default explicitly. Both routes load the same compiled Calculator stylesheet and use the same state, keyboard commands, theme changes, window options and renderer. The C# tree follows the authored form's layout rules. It has no inline style overrides.

The solution also contains `Gubb.Calculator.Xaml`, a separate executable that compiles `calculator.xaml` from the Calculator sample folder. In Visual Studio, select that project as the startup project; from the repository root, run it with:

```powershell
dotnet run --project samples/Calculator.Xaml/Gubb.Calculator.Xaml.csproj -c Release -r win-x64
```

It defaults to XAML and accepts `--ui xaml` or `--ui csharp`. The XAML file links the existing `calculator.css`; state, button handlers, keyboard shortcuts, themes, icon, renderer, frame and window lifetime remain in `Gubb.Calculator`. The separate project lets you build and edit the XAML route without changing the original executable's HTML default. The source acceptance fixture checks semantic control order, completed layout bounds, captured drawing and representative input; this is not a native visual acceptance run.

The [Qt Designer Calculator](../Calculator.Qt/README.md) builds the same application from a flat grid in calculator.ui. It shares calculator-appearance.css with HTML and XAML. Its grid comes from the form itself.

Existing renderer and frame arguments work with each UI route.

```powershell
.\samples\Calculator\bin\Release\net10.0-windows\win-x64\Gubb.Calculator.exe --ui csharp
.\samples\Calculator\bin\Release\net10.0-windows\win-x64\Gubb.Calculator.exe --ui html --renderer gdi --frame native
dotnet run --project samples/Calculator.Xaml/Gubb.Calculator.Xaml.csproj -c Release -r win-x64 -- --renderer gdi --frame native
```

## Frame selection

Choose a frame with `--frame native`, `--frame gubb` or `--frame frameless`. The renderer and frame selectors can be combined. Each renderer and frame combination uses the selected UI route and the same application logic. On Win32, GDI draws GubbDrawn chrome through the shared frame operations and supports Frameless on the existing zero-inset popup path. Requested and effective frame values remain separately observable in diagnostics. GDI uses its own rasterisation, so its pixels need not match Vulkan exactly. On Wayland, renderer selection is unavailable and Vulkan remains the renderer. F12 requests the window to close. Each selector may appear once; malformed and unsupported arguments exit with code 2 before the host or window is opened.

```powershell
.\samples\Calculator\bin\Release\net10.0-windows\win-x64\Gubb.Calculator.exe --frame native
.\samples\Calculator\bin\Release\net10.0-windows\win-x64\Gubb.Calculator.exe --frame gubb
.\samples\Calculator\bin\Release\net10.0-windows\win-x64\Gubb.Calculator.exe --frame frameless
```

On Linux x64, run the `linux-x64` apphost:

```sh
./samples/Calculator/bin/Release/net10.0/linux-x64/Gubb.Calculator --frame native
./samples/Calculator/bin/Release/net10.0/linux-x64/Gubb.Calculator --frame gubb
./samples/Calculator/bin/Release/net10.0/linux-x64/Gubb.Calculator --frame frameless
```

On a compositor without `xdg-decoration`, `--frame native` falls back to a Gubb-drawn frame, and the diagnostics footer reports the effective mode. `Native` requests server-side decorations where the protocol is available; the compositor's choice determines the effective frame. `--frame gubb` explicitly requests Gubb's frame. A standard frameless window has no title area for dragging or resizing; use the window manager's own controls or choose a decorated mode.

## Window sizing

Calculator requests a 420 × 500 logical-pixel content area on opening and a conservative host resize minimum of 320 × 432 logical pixels. That height allows 400 pixels for the controls when the optional 32-pixel diagnostics footer is visible.

Win32 applies the minimum when tracking a resize of a decorated window. Wayland sends it as an advisory minimum, so the compositor may configure a smaller viewport. The four-column grid stretches with the viewport and retains its 320 × 380 CSS layout minimum. A smaller viewport can clip the layout.

## Compiled form source

The normal app build compiles `calculator.html` and `calculator.css` into the app's intermediate directory and embeds it as `Gubb.Calculator.calculator.gubb`. The existing HTML/CSS files are the authored source; Visual Studio Build/F5 and CLI build/publish use that source. The tracked `calculator.gubb` remains available as a snapshot for existing fixtures, but is no longer the app build input.

To manually regenerate the tracked snapshot for inspection or fixture updates, run this from the repository root:

```powershell
dotnet run --project tools/Gubb.Build/Gubb.Build.csproj -c Release -- compile-html samples/Calculator/calculator.html samples/Calculator/calculator.gubb --no-source-map --document-id samples/Calculator/calculator.html --css samples/Calculator/calculator.css samples/Calculator/calculator.css --css samples/Calculator/calculator-appearance.css samples/Calculator/calculator-appearance.css
```

This explicitly maps the CSS logical identity used by the HTML link to its physical file. Manual snapshot regeneration is optional; ordinary application builds compile the same source into `obj` and embed it without adding the compiler to the app.

The optional dark instrument-panel author sheet has its own source pair and generated app resource. The ordinary build compiles it too. To refresh the tracked snapshot for inspection or fixture updates, run from the repository root:

```powershell
dotnet run --project tools/Gubb.Build -- compile-html samples/Calculator/calculator-instrument.html samples/Calculator/calculator-instrument.gubb --no-source-map --document-id samples/Calculator/calculator-instrument.html --css samples/Calculator/calculator-instrument.css samples/Calculator/calculator-instrument.css
```

The app loads `calculator-instrument.gubb` once as a style sheet. F6 advances from the current effective appearance through Gubb Light, Gubb Dark, Dark Instrument, Windows XP Blue and Windows 7, then returns to Gubb Light. Dark Instrument is an application stylesheet over Gubb Dark. That stop uses Gubb Dark as its theme sheet, followed by the Calculator author sheet and then the instrument sheet; other stops use only the Calculator author sheet. Before the first manual change, the app follows the host's current system Light or Dark theme. After opening the window, stdout reports the effective starting theme as `Calculator starting theme: <name>`.

## Publish and verify the embedded form

The publish commands compile the authored forms during the normal build. These framework-dependent Release commands follow the Win32 and Wayland targets above:

```powershell
dotnet publish samples/Calculator/Gubb.Calculator.csproj -c Release -r win-x64 --self-contained false -o artifacts/publish/calculator/win-x64
dotnet publish samples/Calculator/Gubb.Calculator.csproj -c Release -r linux-x64 --self-contained false -o artifacts/publish/calculator/linux-x64
```

For a source-only resource check, inspect `Gubb.Calculator.dll` from the publish directory without starting Calculator. From the repository root, set `$publishedAssembly` to `artifacts/publish/calculator/win-x64/Gubb.Calculator.dll` or the corresponding `linux-x64` path, then select the generated form from the matching intermediate directory:

```powershell
$assembly = [Reflection.Assembly]::LoadFile((Resolve-Path $publishedAssembly).Path)
$generatedForm = if ($publishedAssembly -match '[\\/]linux-x64[\\/]') { 'samples/Calculator/obj/Release/net10.0/linux-x64/calculator.gubb' } else { 'samples/Calculator/obj/Release/net10.0-windows/win-x64/calculator.gubb' }
$stream = $assembly.GetManifestResourceStream('Gubb.Calculator.calculator.gubb')
if ($null -eq $stream) { throw 'Compiled Calculator resource is missing.' }
$memory = [IO.MemoryStream]::new()
$stream.CopyTo($memory)
$stream.Dispose()
$embedded = $memory.ToArray()
$source = [IO.File]::ReadAllBytes($generatedForm)
$equal = $embedded.Length -eq $source.Length
for ($i = 0; $equal -and $i -lt $source.Length; $i++) { $equal = $embedded[$i] -eq $source[$i] }
if (-not $equal) { throw 'Published resource differs from the generated obj form.' }
'Published resource matches the generated obj form byte for byte.'
```

The project embeds the generated form under the same logical name, and `Program.cs` requests that resource name. A byte-for-byte match confirms the published assembly contains the compiled authoring source; it does not verify rendering or runtime behaviour.

### Optional ReadyToRun publish on Win32 x64

Use the .NET 10 SDK's [ReadyToRun option](https://learn.microsoft.com/en-us/dotnet/core/deploying/ready-to-run) to publish Calculator with some code compiled ahead of startup. From the repository root, publish to a separate folder and launch the apphost with no arguments for Vulkan with the Gubb-drawn frame.

```powershell
dotnet publish samples/Calculator/Gubb.Calculator.csproj -c Release -r win-x64 --self-contained false -p:PublishReadyToRun=true -o artifacts/publish/calculator/win-x64-r2r
.\artifacts\publish\calculator\win-x64-r2r\Gubb.Calculator.exe
```

This framework-dependent publish uses the installed .NET 10 runtime. Use the ordinary Win32 publish command above for a comparison, or set `$publishedAssembly` to the ReadyToRun DLL to verify its embedded form with the same resource check.

## Input and calculation

The buttons and keyboard use the same calculator state actions. Keyboard digits, `.`, `+`, `-`, `*`, `/` and `=` are registered through Gubb shortcuts; Enter evaluates, Escape clears, Backspace deletes the last digit, and F9 toggles the sign. F6 cycles through the five appearances above without recreating the UI or resetting the calculation. The display is read from the calculator state after each action, including its error text.

The engine applies operations immediately from left to right. Choosing an operator replaces a pending operator; equals evaluates and repeated equals repeats the last operation. Decimal entry, clear, backspace and sign changes operate on the current entry. Division by zero and numeric overflow are reported in the display; entering a digit starts a fresh entry after an error.

The interface follows the framework's system-selected Gubb Light or Dark theme at startup. Its white display surface specifies a dark foreground in compiled CSS so text remains readable in either theme. C# sets the display font to 44px for up to eight characters, then 28px, 20px and 16px as the value grows.
