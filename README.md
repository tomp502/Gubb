# Gubb

[![Core tests](https://github.com/tomp502/Gubb/actions/workflows/core-tests.yml/badge.svg?branch=main&event=push)](https://github.com/tomp502/Gubb/actions/workflows/core-tests.yml)
[![Windows project tests](https://github.com/tomp502/Gubb/actions/workflows/windows-tests.yml/badge.svg?branch=main&event=push)](https://github.com/tomp502/Gubb/actions/workflows/windows-tests.yml)

Gubb is a cross-platform .NET desktop UI toolkit built around a shared UI model and runtime, with native window hosts for Windows and Linux/Wayland. Forms can currently be authored in HTML/CSS or constructed in C#, with application behaviour written in C#. Gubb draws its own controls inside native windows.

HTML/CSS is the first supported markup input. Authored forms compile during the build into a format that the runtime loads into the Gubb UI model. Planned XAML support will target the same model and compiled format. Controls, styling, layout, binding and rendering belong to Gubb and are shared across authoring inputs.

**Linux status:** Linux/Wayland has only been tested through WSLg so far. Testing on native Linux desktops is planned.

![Calculator appearances shown side by side in GDI and Vulkan](docs/assets/calculator-renderers.gif)

The Calculator cycles through six appearances. Each frame pairs GDI on the left with Vulkan on the right; the calculation remains `0`.

## Main features

- **HTML/CSS authoring** — forms use a supported subset of HTML and CSS and compile during the build. C#-constructed forms can use the same compiled CSS.
- **Controls and binding** — inputs, editors, lists, trees, grids, tabs, menus and dialogs, with events, validation and two-way bindings declared in HTML or C#.
- **Compiled data binding** — HTML declarations generate typed C# getters, setters and update subscriptions during the build. Missing model properties and type mismatches become compiler errors; generated bindings use direct property access.
- **Reusable UI** — define reusable HTML/CSS components in separate .NET libraries, and create custom controls in C#.
- **Visual Designer** — a Windows form editor with a control toolbox, HTML/CSS source editing, live preview and property inspection.
- **Automated GUI test driver** — launch test-enabled Gubb applications, find supported controls by ID, send keyboard/pointer actions and check live control state.
- **Themes and frames** — supplied themes, application CSS, and native, Gubb-drawn or frameless window options.
- **Selectable rendering** — choose GDI or Vulkan on Windows while keeping the same forms and application behaviour. Linux/Wayland uses Vulkan. Gubb UI can also share a window with custom Vulkan content.

![Calculator open in the Gubb Designer with Toolbox and Files tabs, HTML source, preview, document tree and properties](docs/assets/designer-workspace.png)

The Calculator preview is framed by Gubb; the source, selected display label and properties are visible alongside it.

![WinForms Dark Calculator in native, Gubb-drawn and frameless Vulkan windows](docs/assets/calculator-frames-vulkan.png)

These three frame modes use Vulkan and WinForms Dark. [View the separate frame cycle](docs/assets/calculator-frames-vulkan.gif).

See [themes and frames](https://tomp502.github.io/Gubb/themes-and-frames.html) for the lossless stills and frame comparison.

## Try it on Windows

Install the .NET 10 SDK and Visual Studio with the .NET desktop development workload. The source build includes Vulkan shaders, so it requires the Vulkan SDK's `glslc` through `VULKAN_SDK` or `PATH`, including when you intend to run with GDI.

Open `Gubb.slnx`, set `Gubb.Calculator` as the startup project, and press **F5**. Press **F6** to cycle through its appearances. On Windows, select the renderer at launch with `--renderer gdi` or `--renderer vulkan`; the default is Vulkan and needs a working Vulkan graphics driver.

The samples include small forms, binding examples and larger desktop applications.

## Documentation

Read the [Gubb documentation](https://tomp502.github.io/Gubb/) for the first-app guide, layout, controls, events, binding, themes and build routes.

## Testing

GitHub Actions runs the core test projects on Windows and Linux, and the Windows project tests on Windows with the Vulkan SDK installed. Both workflows run on pushes and pull requests targeting `main`, and can also be started manually from the Actions tab. Test result `.trx` files are uploaded as downloadable workflow artefacts. Interactive GUI tests and explicitly marked acceptance checks are not included.

## Licence

Gubb’s original work is distributed under [GNU GPL version 3 only](LICENSE). GPLv3 permits commercial use under its terms.

**Commercial licensing:** For proprietary/closed-source distribution under non-GPL terms, a separate commercial licence can be agreed in writing with Gubb’s copyright holders.

Bundled third-party materials retain their own licences; see [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).

## Origins

Gubb began in a private repository. Its first recorded commit is dated **17 October 2026**.

![First commits in the original private Gubb repository, dated 17 October 2026](docs/assets/first-commits.png)

## Roadmap

Planned directions beyond the current release:

- **Visual Studio Designer:** Bring the standalone Designer’s toolbox, live preview and property editing into the IDE.
- **XAML and CSS:** Mix XAML structure with CSS and compile to the same UI format and runtime as HTML/CSS. WPF-style resources and setters come first; Avalonia-style styling comes later.
- **Broader HTML/CSS:** Extend native app authoring across layout, text, selectors, animation and controls.
- **Native Linux desktops:** Test beyond WSLg and refine the Wayland host across desktop environments.
- **Virtualised containers:** Create visible UI on demand for large, template-based collections.

## Under construction

**Gubb 0.8.0 is developed with AI assistance and is still under construction.** Expect bugs, incomplete features and breaking changes. APIs and compiled form formats may change; no compatibility guarantee is made.
