# Gubb

[![Core tests](https://github.com/tomp502/Gubb/actions/workflows/core-tests.yml/badge.svg?branch=main&event=push)](https://github.com/tomp502/Gubb/actions/workflows/core-tests.yml)
[![Windows project tests](https://github.com/tomp502/Gubb/actions/workflows/windows-tests.yml/badge.svg?branch=main&event=push)](https://github.com/tomp502/Gubb/actions/workflows/windows-tests.yml)

**Build native desktop applications with HTML, CSS and C#.**

Gubb is a cross-platform .NET 10 GUI framework for Windows and Linux/Wayland. Write your forms in HTML and CSS and handle events in C#. At build time, Gubb compiles each form and its styles into a compact `.gubb` file.

Gubb opens native windows and draws its own controls. Your app needs no browser, embedded web view or JavaScript runtime.

You can also write forms in Gubb XAML or build them directly in C#. Both markup formats compile to the same `.gubb` format. All three approaches share the same controls, layout engine and rendering backends.

![Gubb Designer with Calculator display selected, showing its source, Gubb Dark preview and inspector.](docs/assets/designer-workspace.png)

Calculator open in the Designer with its display selected in the Gubb Dark preview.

**Linux status** — Selected GNOME Wayland runtime checks use the source-built runner and software Vulkan. They cover specific startup and input cases only; they do not establish native GPU performance, KDE behaviour or broad compositor support.

## Main features

- **Forms and layout** — use CSS grid for a keypad, flex layout for a toolbar and media queries to adapt a form to the window’s width or height. Gubb implements a subset of HTML and CSS for desktop forms. Gubb XAML currently covers `View`, `Panel`, `Label` and `Button`, with resource styles and shared CSS.
- **Desktop controls** — combine text editors, trees, grids, tabs, splitters, menus and dialogues. The [Project Workbench](samples/ProjectWorkbench/) sample puts a file tree and editor on either side of a draggable splitter.
- **Compiled data binding** — declare a two-way binding in HTML and the build generates typed C# getters, setters and change subscriptions. A missing model property or incompatible type becomes a compiler error. [Shipping and billing](samples/ShippingBilling.Binding/) shows how to validate edits.
- **Reusable controls** — package HTML/CSS components in a .NET library, derive from a supplied control to customise its behaviour or measure and draw your own [`CustomControl`](https://tomp502.github.io/Gubb/custom-control.html).
- **Visual Designer** — edit HTML and CSS in the standalone Windows Designer, add controls from the toolbox and inspect the selected control’s properties beside a live preview.
- **UiPilot** — launch a test-enabled Windows app, find controls by ID, send keyboard or pointer input and check the resulting selection, text or focus.
- **Themes and window frames** — apply a supplied theme, override it with application CSS and choose native, Gubb-drawn or frameless windows.
- **Rendering** — choose GDI or Vulkan on Windows. Linux/Wayland uses Vulkan. An application can also [embed its own Vulkan content](https://tomp502.github.io/Gubb/hosted-vulkan-control.html) alongside Gubb controls.

## One keypad, three ways to build it

The [stylesheet](samples/Calculator/calculator.css) lays out four equal columns and spans the display across all four. Each form connects its equals button to the same C# handler and calculation logic in [Program.cs](samples/Calculator/Program.cs) and [CalculatorState.cs](samples/Calculator/CalculatorState.cs).

The HTML button names the handler with `onclick`.

```html
<button id="equals" onclick="equals">=</button>
```

XAML names the same C# handler with `Click`.

```xml
<Button x:Name="equals" Text="=" Click="equals" />
```

Calculator registers the handler once in C#.

```csharp
handlers.Add("equals", (_, _) => perform(state.Evaluate));
```

The C# version builds each button directly and connects it with `button.Click += handlers[id];`.

| Form | Where to look | How to run it |
| --- | --- | --- |
| HTML/CSS | [calculator.html](samples/Calculator/calculator.html) | Run the [Windows command below](#try-calculator-on-windows) as written. |
| C# | [`CreateCSharpUi`](samples/Calculator/Program.cs) | Append `--ui csharp` to the command below, after `--frame gubb`. |
| XAML/CSS | [calculator.xaml](samples/Calculator/calculator.xaml) | Replace the project path with `samples/Calculator.Xaml/Gubb.Calculator.Xaml.csproj`. |

## Try Calculator on Windows

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (10.0.401 or a later 10.0.4xx patch) and the [Vulkan SDK](https://vulkan.lunarg.com/). The source build compiles shaders even when you run with GDI. It finds `glslc` under `VULKAN_SDK` or on `PATH`. Leave NuGet.org enabled for restore.

From the repository root, run Calculator with GDI on Windows x64.

```powershell
dotnet run --project samples/Calculator/Gubb.Calculator.csproj -c Release -r win-x64 -- --renderer gdi --frame gubb
```

For Visual Studio, install the **.NET desktop development** workload with .NET 10 support. Open `Gubb.slnx`, set **Gubb.Calculator** as the startup project, select the **Project** launch profile and press **F5**. This starts Vulkan with a Gubb-drawn frame and requires a Vulkan graphics driver.

Type `12*7` and press **Enter**. Press **F6** to cycle through Gubb Light, Gubb Dark, Dark Instrument, Windows XP Blue and Windows 7. The display keeps the result. Dark Instrument adds Calculator’s own stylesheet over Gubb Dark.

![Calculator showing 84 in Gubb Dark, Gubb Light, Windows 7 and Windows XP Blue, with the same Gubb-drawn frame.](docs/assets/calculator-readme-themes.gif)

Calculator keeps 84 while cycling through four themes. [View the Gubb Dark still](docs/assets/04-calculator-readme-84.png).

## Documentation

Start with the [first application guide](https://tomp502.github.io/Gubb/first-application.html), [browse the samples](https://tomp502.github.io/Gubb/samples.html), or [browse the documentation](https://tomp502.github.io/Gubb/). Download the [Gubb 0.8.1 SDK ZIP](https://github.com/tomp502/Gubb/releases/download/v0.8.1/Gubb-SDK-0.8.1.zip) for the starter template and local NuGet packages. The Calculator commands above build from source.

[Form authoring](https://tomp502.github.io/Gubb/form-authoring.html) · [Binding](https://tomp502.github.io/Gubb/binding.html) · [Components](https://tomp502.github.io/Gubb/components.html) · [Designer](https://tomp502.github.io/Gubb/designer.html) · [Themes and frames](https://tomp502.github.io/Gubb/themes-and-frames.html) · [UiPilot](https://tomp502.github.io/Gubb/testing.html) · [API reference](https://tomp502.github.io/Gubb/api/) · [Build and distribute](https://tomp502.github.io/Gubb/build-and-distribute.html) · [Changes](CHANGELOG.md)

## Testing

GitHub Actions runs the core test projects on Windows and Linux, and the Windows project tests on Windows with the Vulkan SDK installed. Both workflows run on pushes and pull requests targeting `main`. You can also start them from the Actions tab and download the `.trx` results. These workflows exclude interactive GUI tests and explicitly marked acceptance checks.

## Licence

Gubb’s original work is distributed under [GNU GPL version 3 only](LICENSE). GPLv3 permits commercial use under its terms.

**Commercial licensing** — for proprietary distribution under non-GPL terms, a separate commercial licence can be agreed in writing with Gubb’s copyright holders.

Bundled third-party materials retain their own licences. See [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).

## Origins

Gubb began in a private repository. Its [first recorded commit](docs/assets/first-commits.png) is dated **17 October 2026**.

## Roadmap

Planned work includes bringing the standalone Designer into Visual Studio, extending HTML/CSS layout and styling, testing Wayland on native Linux desktops and creating controls on demand for large collections.

## Under construction

**Gubb 0.8.1 is an early development release built with AI assistance.** Expect bugs, incomplete features and breaking changes. APIs and compiled form formats may change. Rebuild forms with the compiler that matches your runtime.
