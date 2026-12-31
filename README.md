# Gubb

[![Core tests](https://github.com/tomp502/Gubb/actions/workflows/core-tests.yml/badge.svg?branch=main&event=push)](https://github.com/tomp502/Gubb/actions/workflows/core-tests.yml)
[![Windows project tests](https://github.com/tomp502/Gubb/actions/workflows/windows-tests.yml/badge.svg?branch=main&event=push)](https://github.com/tomp502/Gubb/actions/workflows/windows-tests.yml)
[![Linux project tests](https://github.com/tomp502/Gubb/actions/workflows/linux-project-tests.yml/badge.svg?branch=main&event=push)](https://github.com/tomp502/Gubb/actions/workflows/linux-project-tests.yml)

**Build native desktop applications with HTML and CSS, XAML, Qt Designer or plain C#.**

Gubb is a .NET 10 UI framework for Windows and Linux (X11 and Wayland). It is under active development, with additional platforms and rendering backends planned.

Define your interface in markup, write your application logic in C# and use CSS for layout and styling.

Gubb compiles your markup and stylesheets into compact `.gubb` resources at build time. At runtime, Gubb handles layout, rendering and input itself.

**No browser, WebView, JavaScript or Qt runtime required.**

[Getting started](https://tomp502.github.io/Gubb/first-application.html) · [Documentation](https://tomp502.github.io/Gubb/) · [Samples](https://tomp502.github.io/Gubb/samples.html) · [API reference](https://tomp502.github.io/Gubb/api/) · [Download Gubb 0.8.2 SDK (ZIP)](https://github.com/tomp502/Gubb/releases/download/v0.8.2/Gubb-SDK-0.8.2.zip)

## One form, four ways to build it

The Calculator sample builds the same keypad from HTML, Gubb XAML, Qt Designer or C#.

<a href="docs/assets/calculator-readme-themes.gif"><img align="right" width="290" alt="Calculator displaying 84 in Gubb Dark, Gubb Light, Windows 7 and Windows XP Blue" src="docs/assets/calculator-readme-themes.gif"></a>

| | Source |
|---|---|
| HTML and CSS | [calculator.html](samples/Calculator/calculator.html) |
| Gubb XAML | [calculator.xaml](samples/Calculator/calculator.xaml) |
| Qt Designer | [calculator.ui](samples/Calculator/calculator.ui) |
| C# | [CalculatorForm.cs](samples/Calculator/CalculatorForm.cs) |

All four share the same calculation logic, event handlers and appearance rules.

Press **F6** to switch themes while the application is running. Calculator also includes its own custom theme, defined in CSS.

Gubb supports a subset of each markup language. Qt Designer support is currently experimental.

[Build and run Calculator](samples/Calculator/README.md) · [Follow the walkthrough](https://tomp502.github.io/Gubb/calculator.html)

<br clear="both">

## Getting started

Download the SDK to create a project without cloning the Gubb repository. It includes a project template and local NuGet packages.

**[Download Gubb 0.8.2 SDK (ZIP)](https://github.com/tomp502/Gubb/releases/download/v0.8.2/Gubb-SDK-0.8.2.zip)** · [Build your first application](https://tomp502.github.io/Gubb/first-application.html)

The repository also contains the framework source, samples, development tools and tests.

## As simple or as involved as you need

A small utility might need nothing more than a form and a few event handlers.

The [binding guide](https://tomp502.github.io/Gubb/binding.html) follows two address editors and a list of editable orders. The [form guide](https://tomp502.github.io/Gubb/form-authoring.html#editor) explains how to find HTML names in your selected SDK. Build these examples with the SDK that matches the source. The 0.8.2 download predates the named control tags and binding syntax in this checkout.

You can mix these approaches within the same application.

The [Quote Form samples](samples/QuoteForm/README.md) demonstrate the same interface implemented using ordinary C# events, MVC and MVVM.

## What can you build?

| Sample | What it demonstrates |
|---|---|
| [Contacts](samples/Contacts/) | Data binding, reusable templates, selection and commands. |
| [Jobs Desk](samples/JobsDesk/) | Editable data grids, validation, calculated totals and saving documents. |
| [Project Workbench](samples/ProjectWorkbench/) | File trees, resizable panes, text editing and keyboard shortcuts. |
| [Live Dashboard](samples/LiveDashboard/) | Background processing and frequent updates to a live interface. |
| [Paint](samples/Paint/) | Custom drawing and direct pixel manipulation. |
| [Log Explorer](samples/LogExplorer/) | Background file reading, filtering and cancellation. |
| [Custom controls](samples/Gubb.CustomControls/) | Drawing your own controls, composing existing ones and distributing them as a library. |

[Explore all samples](https://tomp502.github.io/Gubb/samples.html)

## What's included?

- **Controls** — Buttons, menus, toolbars, tree views, tabs, virtualised data grids, syntax-highlighting text editors and more.
- **Layout** — CSS Grid, flexbox, media queries and container queries. Rearrange a window as it resizes, or an individual pane as its splitter moves.
- **Styling** — Themes, CSS variables, transitions, animations, SVG and raster images.
- **Data binding** — Strongly typed bindings generated at build time, with ordinary C# properties and events.
- **Windowing** — Multiple windows, dialogues, native or Gubb-drawn window decorations and frameless windows.
- **Rendering** — Vulkan by default, with explicit Software and OpenGL choices on Windows and Linux. Windows also offers GDI, Direct3D 11 and Direct3D 12. Embedding application-rendered Vulkan content requires a Vulkan window; the other renderers do not substitute for it. See [host and renderer choices](https://tomp502.github.io/Gubb/windows.html#renderer-heading).

## Development tools

### Designer

Edit HTML and CSS alongside a live preview. Select controls, inspect their properties and see which CSS declarations determine their appearance.

Available as a standalone application for Windows and Linux, with a Visual Studio extension for Windows.

| Standalone | Visual Studio extension |
|---|---|
| [![Standalone Designer showing the Calculator display](docs/assets/screenshots/01-designer-calculator-display.png)](docs/assets/screenshots/01-designer-calculator-display.png) | [![Visual Studio Designer showing the Calculator form](docs/assets/screenshots/73-visual-studio-designer.png)](docs/assets/screenshots/73-visual-studio-designer.png) |

[Designer documentation](https://tomp502.github.io/Gubb/designer.html)

### UiPilot

Write automated tests against a running Gubb application using C#.

Inspect controls, interact with them through keyboard and mouse input, and check the resulting application state. Custom controls can expose their own properties and interactive regions to UiPilot.

The [UiPilot examples](samples/UiPilot.Examples/) include selecting the correct contact when two people have the same name.

[Testing with UiPilot](https://tomp502.github.io/Gubb/testing.html)

## Project status

Gubb is in active development. APIs and compiled form formats may change between prereleases.

Gubb began as a private project on [17 October 2026](docs/assets/first-commits.png) and is developed with extensive AI assistance.

[Changelog](CHANGELOG.md) · [Build and distribution](https://tomp502.github.io/Gubb/build-and-distribute.html)

## Licence

Gubb’s original work is distributed under [GNU GPL version 3 only](LICENSE). GPLv3 permits commercial use under its terms.

**Commercial licensing** — for proprietary distribution under non-GPL terms, a separate commercial licence can be agreed in writing with Gubb’s copyright holders.

Bundled third-party materials retain their own licences. See [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
