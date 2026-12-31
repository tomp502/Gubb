# Calculator forms

Follow a key from the form to [CalculatorState.cs](CalculatorState.cs)
and back to the display. HTML, C#, XAML and Qt Designer use the same
calculation and input handlers.

[![Calculator showing 84](../../docs/assets/screenshots/04-calculator-readme-84.png)](../../docs/assets/screenshots/04-calculator-readme-84.png)

## Run from the repository root

Use the .NET 10 SDK on Windows or in a local Linux X11 or Wayland session.
The Linux Desktop target chooses the host from the session. Vulkan runs need
a working driver; GDI and Software runs do not need a Vulkan driver.
See the [source build prerequisites](https://tomp502.github.io/Gubb/build-and-distribute.html#source-heading) for Win32 build tools.
Pick one command. The examples below use HTML, C#, XAML and Qt Designer
respectively.

```sh
dotnet run --project samples/Calculator
dotnet run --project samples/Calculator -- --ui csharp
dotnet run --project samples/Calculator.Xaml
dotnet run --project samples/Calculator.Qt
```

Each project accepts its own form name (`--ui html`, `--ui xaml` or `--ui qt`)
or `--ui csharp`. The C# option calls `CalculatorForm.Create` in
[CalculatorForm.cs](CalculatorForm.cs).

## Follow the 8 key

Click **8**, **+**, **2** and **=**. The display shows `10`. Press
Escape to clear it, then type `8+2` and press Enter for the same result.

1. Find `digit8` in [HTML](calculator.html), [C#](CalculatorForm.cs),
   [XAML](calculator.xaml) or [Qt Designer XML](calculator.ui). HTML
   uses `on-click`, XAML uses `Click` and Qt uses `gubbClick`. The compiled
   forms resolve those names against the handler dictionary. The C# form
   attaches `handlers[id]` when it constructs each button.
2. `CreateHandlers` in [Program.cs](Program.cs) registers `digit8` to
   call `state.EnterDigit(8)` through `Perform`. `RegisterKeyboard`
   registers the character `8` through the same `Perform` callback.
   The **=** button and Enter both call `CalculatorState.Evaluate`.
3. After each action, `Perform` calls `RefreshDisplay`, which copies
   `CalculatorState.Display` to the generated `CalculatorControls.Display`
   label and reduces its font size for longer values.

Start at `Run` in [Program.cs](Program.cs) for the application path: it creates
the root and selected form, opens the window, registers keyboard input and
enters `context.Run()`. Optional command-line parsing lives in
[CalculatorOptions.cs](CalculatorOptions.cs). Theme setup and the F6 appearance
cycle live in [CalculatorAppearance.cs](CalculatorAppearance.cs); changing
appearance does not replace or reset the calculator state.

The [XAML entry point](../Calculator.Xaml/Program.cs) and
[Qt entry point](../Calculator.Qt/QtProgram.cs) call the same `Program.Run`
with their own embedded form. To change the calculation, start with
`CreateHandlers` and `CalculatorState`, or follow the
[remainder exercise](https://tomp502.github.io/Gubb/calculator-operation.html)
to add a `rem` key. Enter `17 rem 5` to see `2`.

## Compare renderers, frames and themes

`TrySelectOptions` and the renderer selection in `Program.Run` support
comparison runs. `CycleAppearance` changes styles and leaves the
current `CalculatorState` in place. The UiPilot connection beside
`context.Run()` is optional and only opens when a runner requests it.

`dotnet run` forwards everything after `--` to the app. Without options, the
app uses Vulkan with a Gubb-drawn frame and starts in Gubb Vivid. F6 cycles
through Gubb Light, Gubb Dark, Dark Instrument, Windows XP Blue and Windows 7
before returning to Gubb Vivid. The current calculation stays in place.
F9 toggles the sign, Escape clears and Backspace deletes the last digit.

Both Windows and Linux desktop targets accept `--renderer software`, `opengl` and
`vulkan`. Windows also accepts `gdi`, `d3d11` and `d3d12`. An unsupported
selection exits with code 2 before opening a window. Renderer selection does
not change the frame. Use `--frame native`, `gubb` or `frameless` explicitly.
No renderer falls back to another renderer.

When you pass `--renderer`, startup output names the selected renderer and
requested frame. Passing `--frame` also prints the requested frame.

```powershell
dotnet run --project samples/Calculator -- --ui csharp --renderer gdi --frame native
```

Software uses Gubb’s CPU rasteriser. Direct3D 11 uses a hardware DXGI swap
chain and embedded HLSL shaders. Direct3D 12 is a Win32 route through the shared
GPU drawing and text preparation. OpenGL 3.3 uses GLSL with WGL on Windows and
EGL 1.5 plus `libwayland-egl` on Wayland. X11 uses EGL with
`EGL_EXT_platform_xcb` and a matching window configuration. See the
[host and renderer requirements](https://tomp502.github.io/Gubb/windows.html#renderer-heading).
Software, Direct3D, OpenGL and
Vulkan use HarfBuzz and FreeType for text. The default renderer needs a working Vulkan driver.

Calculator embeds one path-only SVG window icon and loads it once during setup.
A Gubb-drawn effective frame shows it in the caption. The SVG keeps a
transparent surround, the turquoise display and orange keys while scaling to
the caption slot.

On Win32, set `GUBB_WINDOW_DIAGNOSTICS=1` in the launching PowerShell session
to opt into `UiWindowOptions.ShowDiagnostics`. Diagnostics are off by default.

```powershell
$env:GUBB_WINDOW_DIAGNOSTICS = "1"
dotnet run --project samples/Calculator -- --renderer gdi
```

## Compare the forms

| Route | Form source | What changes |
| --- | --- | --- |
| HTML | [calculator.html](calculator.html) and [calculator.css](calculator.css) | The `GubbStarterForm` build compiles HTML and CSS with `Gubb.Build`. The CSS imports [calculator-appearance.css](calculator-appearance.css). |
| C# | [CalculatorForm.cs](CalculatorForm.cs) | `--ui csharp` creates the display and buttons in C#. It uses the selected project's compiled stylesheet and the same state and handlers. |
| XAML | [calculator.xaml](calculator.xaml) | The separate XAML project links this file from the Calculator folder. `Gubb.Build` compiles it with the same CSS, state and handlers. |
| Qt `.ui` | [calculator.ui](calculator.ui) | The Qt project runs `Gubb.Qt.Compiler` at build time. The form supplies the grid and tab order and uses `calculator-appearance.css` directly. |

All four forms use the [Gubb Vivid theme](https://tomp502.github.io/Gubb/themes-and-frames.html)
from the Gubb assembly. Ordinary keys are cyan. Calculator gives editing
keys the `vivid-amber` class, operators `vivid-violet` and equals `vivid-lime`.
Dark Instrument still uses a Calculator stylesheet over Gubb Dark.

The projects build the Gubb form compilers automatically. You can edit the
[Qt form](../Calculator.Qt/README.md) visually with Qt Widgets Designer.
The running calculator needs no Qt runtime.

The calculator evaluates operations from left to right. Digits, decimal point, operators and equals work through both buttons and keyboard shortcuts. Division by zero and numeric overflow appear in the display. A digit after an error starts a new entry.
