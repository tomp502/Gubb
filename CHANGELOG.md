# Changelog

## Unreleased

## 0.8.3 — 2027-01-01

Performance is the main focus of this release. Gubb does less work when resizing windows, scrolling through content, updating controls and drawing successive frames.

This release also introduces four additional Windows renderers, X11 support, a 2D drawing API for custom controls, editable repeating forms and improvements to binding and HTML authoring.

### Performance

**Live Dashboard on Windows.** The 0.8.3 release candidate applied all 796 price updates across 64 rows in 30 seconds on each of six renderers, with typing, scrolling and price flashes enabled. Compared with the 30 December development build, all six completed fewer draws and allocated **5.8% to 14.1% less managed memory per successful draw**.

| Live Dashboard measurement | 30 December | 31 December candidate | Change |
|---|---:|---:|---:|
| Vulkan allocation per successful draw | 25.72 kB | 22.93 kB | −11% |
| Vulkan draw time (95th percentile) | 0.84 ms | 0.65 ms | −23% |
| Direct3D 12 draw time (95th percentile) | 3.87 ms | 4.04 ms | +4% |

Software draw time at the 95th percentile fell from 7.66 to 3.27 ms. An intervening build recorded 2.35 ms, so the earlier slowdown may still recur.

We ran each renderer once per build with the same workload and input. The test runner changed, so the comparison tool marks these observations as unverified. Percentages use the unrounded measurements. There is no equivalent six-renderer baseline for 0.8.2.

**Resizing and scrolling during development.** In separate Windows tests on 30 and 31 December 2026, resizing a responsive window from 1,280 pixels to 390 and back four times took **6.03 seconds on Vulkan**, down from 14.49 seconds, and **7.44 seconds on GDI**, down from 12.04 seconds. These totals include a 100 ms pause after each drag. Gubb reuses style calculations between layout changes and can draw gradients directly on supported GPUs.

Once a layout has settled, Gubb can reposition its contents without measuring everything again. The 31 December development build handled **1,810 mouse wheel events without a single full layout** across six renderers. We measured resizing and scrolling separately from the release candidate.

See the [performance guide](https://tomp502.github.io/Gubb/performance.html) for the six-renderer results, charts and test conditions.

### Rendering and Linux

| Renderer | Windows | Linux |
|---|:---:|:---:|
| Vulkan | ✓ | ✓ |
| Software | ✓ | ✓ |
| OpenGL | ✓ | ✓ |
| Direct3D 11 | ✓ | |
| Direct3D 12 | ✓ | |
| GDI | ✓ | |

Vulkan remains the default. To render on the CPU, pass `Renderer.Software` when starting the application.

```csharp
GubbApplication.Run(form, Renderer.Software);
```

- Linux applications support both X11 and Wayland. A single `linux-x64` publication includes both hosts. `GubbApplication.Run(form)` selects one from the desktop session.
- Gubb now rasterises supported SVG paths itself, removing its dependency on Skia.
- FreeType has been updated to 2.15.0.
- The Vulkan renderer includes its compiled shaders. Building it from source no longer requires the Vulkan SDK or `glslc`.

### Building applications

- Load an embedded form by filename using `CompiledUiLoader.Prepare("CustomerCard.gubb")`. Gubb looks in the entry assembly by default. Supply `assembly:` for a library or plug-in. `PrepareForRoot` accepts the same names for forms with radio groups.
- Ordinary `await` expressions in hosted UI callbacks resume on the UI thread.
- `DataGrid` supports checkbox and fixed-choice columns. `TryRevealCell` scrolls a cell into view without changing the selection.
- Edit `TreeView` labels in place, collapse either pane of a `SplitContainer` and enable overflow menus on a `ToolBar`.
- Register file drops against individual elements and enable automatic scrolling when a drag reaches the edge of a scroll panel.
- Use SVG or PNG icons in Gubb-drawn window captions. SVG `currentColor` follows the resolved title colour.

### Binding and reusable forms

Repeat a compiled form for each item in a collection.

```html
<div id="lines" bind-items="Lines" gubb-item-template="Line.gubb"></div>
```

Each line can contain editable controls and invoke commands on its parent.

```html
<input id="quantity" type="number" bind-value="Quantity">

<button id="remove" bind-command="$parent.RemoveCommand"
        bind-command-parameter="$item">Remove</button>
```

Moving an item preserves its controls and unfinished edits. Each item has a live control tree, so use this for collections that fit comfortably in memory.

- Call `TryCommitEdits(out var error)` on the generated binding before saving the model. On failure, `error.Control` identifies the affected control or view and `error.Message` explains the problem. Earlier accepted edits stay applied.
- Generated property notifications support dependencies on child objects and collections.
- `[Command]` supports asynchronous methods returning `Task`. An asynchronous `Save` command exposes `IsSaveRunning` and prevents a second execution while the first is running.
- Custom controls can declare bindable properties using `[GubbBindable]`.
- Registered compiled components can accept content supplied by the containing form when their factory returns an `ICompiledContentHost`.

### Styling and drawing

- CSS supports opacity, transforms, layered shadows, linear and radial gradients, blur and backdrop blur.
- Transitions can animate colours, shadows, opacity, transforms and border radii.
- Text styling supports numeric font weights, line height and letter spacing.
- `SuppliedThemes.GubbVivid` joins the supplied themes. Gubb Dark has been revised and keyboard focus is clearer across themes.
- `CustomDrawingBuilder` supports lines, polylines, dashed polylines, filled polygons and coordinate transforms. Prepare reusable `Polyline` geometry once and draw it repeatedly.

### Input and fixes

- Focused editors decide whether Enter can invoke the form's default button.
- Rapid keyboard navigation in lists preserves pending movements when layout changes.
- Tab selection and focus remain consistent when pages change.
- X11 menus release their input grabs when closed. Windows menu bars support F10.
- Nested scrolling, checkbox clicks and composite controls retain the intended input target as their contents change.

### Samples

- **Junction** demonstrates a custom interactive drawing surface created from HTML or C#.
- **Shipping and Billing** demonstrates editable repeating forms, parent commands and committing outstanding edits.
- **Jobs Desk** demonstrates generated bindings for editable grid columns.
- **Quote** compares direct event handling, MVC, MVVM, C# and Qt authoring. The MVVM, C# and Qt examples share a generated Reset command.
- Existing samples use the new form-loading and authoring conventions.

### Upgrading from 0.8.2

**Packages and builds**

- Update the Gubb runtime and build packages together. Rebuild generated C# and compiled `.gubb` resources, including those supplied by control libraries.
- Replace `Gubb.Wayland` with `Gubb.Linux`. In existing starter projects, change `GubbStarterPlatform` from `Wayland` to `Linux` and `WaylandDebug` to `LinuxDebug`. New projects use `--platform Linux`.

**HTML and XAML**

| 0.8.2 | 0.8.3 |
|---|---|
| `data-gubb-model` | `gubb-model` |
| `data-gubb-bind-value` | `bind-value` |
| `data-gubb-bind-text` | `bind-text` |
| `data-gubb-include` | `gubb-include` |
| `data-gubb-component` | `gubb-component` |
| `data-gubb-bind-model` | `gubb-bind-model` |
| `onclick="Save"` | `on-click="Save"` |

Editable values default to two-way binding. For example, this 0.8.2 input explicitly requested two-way binding.

```html
<input id="postcode" data-gubb-bind-value="Postcode"
       data-gubb-bind-mode="two-way">
```

In 0.8.3 the same input needs only the property name.

```html
<input id="postcode" bind-value="Postcode">
```

Use `bind-value.one-way` to keep edits local. In XAML, remove `BindMode` or `BindValueMode` when the default applies. To override the direction, put it on the binding itself, for example `BindValue.OneWay="Postcode"`.

- Use `on-click` for a handler key or `bind-command` for a model command.
- Replace marked-up stock controls with named elements such as `<gubb-data-grid>`, `<gubb-tab-view>` and `<gubb-tree-view>`. Supply closing tags and update CSS selectors that relied on the previous host element.
- `<fieldset>` now defaults to block layout. Explicit CSS display rules still take precedence.
- Move registered component stylesheet rules intended to affect the wider application into the application stylesheet.

**Generated bindings**

Replace calls to generated `Attach` methods with `Bind`. Jobs Desk now binds its model in the form's load handler.

```csharp
Own(JobsDeskFormView.Bind(Instance, _model));
```

`BindingClass` determines the generated class name. `ControlsClass` continues to provide named control accessors. Change the `Attach` prefix to `Bind` on `AttachReplaceable`, `AttachWithDiagnostics`, `AttachReplaceableWithDiagnostics` and `AttachPartial_*` too.

**C# API changes**

| Previous API | Replacement |
|---|---|
| `UiWindowOptions.Icon` read as `RasterImage` | Read as `IconImage` or check for `RasterImage` |
| `RgbColor` for label foreground, border and gradient colours | `RgbaColor`, using alpha `255` for opaque colours |
| Numeric casts to `FontWeight` | `new FontWeight(value)` |
| Numeric casts from `FontWeight` | `weight.Value` |
| `CssVerticalGradient` | `CssGradient` |
| `InsetBoxShadow` | `BoxShadowList` containing a `BoxShadow` with `inset: true` |
| `BorderRadiusTransition` | `TransitionList` containing a `TransitionEntry` |

`Click` and `IsTabStop` are now declared on `UiElement`. Ordinary event subscriptions and property assignments continue to use the same syntax. Update reflection code that assumes the previous declaring type or uses `BindingFlags.DeclaredOnly`. Rebuild assemblies that use changed signatures.

## 0.8.2 — 2026-12-26

### Building applications

- Generate typed properties for named controls by setting `ControlsClass` on a `GubbForm` item. The Counter starter uses `controls.Increment` to wire up its button.
- Bind a `DropDownList` to a display name and a stored ID, or bind a `DataGrid` to rows, typed columns and a selection. [Jobs Desk](https://tomp502.github.io/Gubb/jobs-desk.html) shows both in an editable quote.
- Use CSS `@container` rules to rearrange a pane as its splitter moves. Grid layouts can fit as many columns as the pane allows with `repeat(auto-fit, minmax(100px, 1fr))`.
- Add a star rating, select a range or give a button a menu with `Rating`, `RangeSlider` and `SplitButton`. Use `UiWindow.TryOpenPopup` to open your own picker beside a control.
- Custom controls can capture drags, handle navigation keys and request animation frames. They can also expose values and clickable regions to UiPilot without taking a dependency on it.

### Designer and Linux

- Edit a shared HTML partial in Designer and refresh every instance in the containing form. If a form fails to compile on opening, you can still edit its source.
- Build the [Designer extension](https://tomp502.github.io/Gubb/designer.html) from source for Visual Studio 2026 Community on Windows. It offers Design, Split and Source views and can generate C# control references and event handlers.
- The standalone Designer, Project Workbench, Jobs Desk, Paint and Live Dashboard now run on Wayland using Vulkan.

### Fixes and performance

- Accepting an unchanged grid price preserves its full precision. Rejected edits stay visible, and generated bindings require you to commit or cancel a pending grid edit before switching models.
- Updating a numeric or time field with its current value preserves unfinished input and Undo history. If cancelling a binding edit fails to reload the original value, the draft stays editable.
- Flex layouts respect a child’s aspect ratio when calculating its automatic size. When a pane reaches the end of its scroll range, the mouse wheel scrolls the nearest parent that can move.
- In the [Live Dashboard benchmark](https://tomp502.github.io/Gubb/dashboard-benchmark.html) on Windows with Vulkan, the 95th-percentile gap between successful draws during a burst of price updates fell from 40 to 28 ms.

### Upgrading from 0.8.1

- Replace direct references to `Gubb.Shortcuts.dll` with `Gubb.Hosting`. Keep the `Gubb.Shortcuts` namespace.
- In HTML, XAML and Qt forms, choose either the general binding mode or the corresponding property-specific mode. Specifying both now fails even when they agree.
- If you define custom two-way properties, change `UiBindingProperty` subscription delegates to return an unsubscribe action and rebuild. Calls to `UiBinding.BindTwoWay` still return `IDisposable`.
- Replace overrides of `GetMenuOpeningResolver` with an assignment to `MenuOpeningResolver` during form construction.
- Return a fresh, detached control from `UseControlFactory`. If loading fails, Gubb disposes the controls it still owns. Date and time picker factories must match the requested input mode.
- The Visual Studio WSL launch profiles and UiPilot’s WSLg target, projection receipt, relay API and `--wslg` option have been removed. Use the source-built Linux runner in a local Wayland session. Native input requires access to `/dev/uinput`. There is no Linux UiPilot package.
- Qualify selectors in component stylesheets. They share the form’s CSS cascade and can affect controls outside the component.
- Build the CustomControls and SearchField samples from source or use matching packages. SearchField package builds require an explicit SDK version and feed. The 0.8.1 SDK predates `TryOpenPopup`.

## 0.8.1 — 2026-12-16

### Designer

- Reorganised the workspace into Toolbox and Files tabs, a preview canvas, source editor, document tree and Properties panel.
- Separated the form preview from its surrounding canvas, with clearer panel boundaries and preview frame controls.
- Improved splitter responsiveness by reducing repeated style and layout work and reusing unchanged preview drawing data.
- Improved HTML and CSS syntax colours, including separate tag, attribute and value colours and CSS highlighting inside HTML style blocks.
- Added source-editor scrollbars and improved Properties spacing.

### Controls and fixes

- Added immutable SVG icon sources. `Button.Icon`, `Label.Icon`, `TreeNode.Icon` and the existing `ArtworkStyles` factories now accept `IconImage`; PNG loading remains available through `RasterImage.LoadPng`. Rebuild consumers against the changed property and factory signatures.
- HTML icon images and the five CSS artwork properties accept bounded self-contained SVG data or project-relative `.svg` files. Standalone `<img>`/`Image.Source` remains PNG-only; external SVG resources and general browser SVG are not supported.
- Added shallow inheritance hooks to supplied controls. `CustomControl` supplies the existing base for a new drawn leaf; tree ownership, focus and input handling remain with Gubb.
- Runtime tree and inspection calls are now named `AddChild`, `InsertChild`, `RemoveChild`, `TryGetEffectiveStyle` and `TryGetLayoutBounds`. Update code that used the earlier `Add`, `Insert`, `Remove`, `TryGetEffective` or `TryGetLayout` names.
- Added bounded Gubb XAML authoring with shared CSS and the same retained runtime form.
- Added a separate XAML Calculator executable that uses the existing Calculator state, handlers, keyboard shortcuts and stylesheet; the original executable still defaults to HTML.
- Added `ArtworkStyles` factories for button, caption, choice-mark and ListBox file/folder images.
- Added TextBox and TextEditor selection positions and `SelectionChanged`, renderer-reported TextEditor font-family selection, and a prepared visible-row snapshot for derived drawing.
- Added Control zoom shortcuts and owner-local wheel events; an unhandled wheel continues through the existing editor and ancestor scrolling path.
- Added an owned Win32 modal operation for application dialogs such as print setup; Gubb keeps ownership of the native window lifetime while the application supplies the modal operation.
- Added compact GDI Gubb-drawn tool windows, switching an open menu-bar popup by pointer hover, and a final frame edge over caption artwork.
- Windows 11 Gubb-drawn frames use system corner preferences for standard 0px, 4px and 8px radii, while keeping the CSS border as their only visible stroke. Other radii and older Windows versions use a custom window region.
- Updated the Gubb Light and Gubb Dark scrollbars with a quieter rail and clearer hover and drag states. Scrollbars hide when scrolling is unnecessary.
- Corrected scrollbar behaviour for bound TreeView controls and fixed Combined Themes gallery paint and nested slider layout errors.
- Built-in CSS and HTML highlighting now use bounded lexical matching. Custom highlighting profiles retain regex matching.

- Renamed the optional Windows test-driver package and namespace to `Gubb.UiPilot`, and the case runner to `Gubb.UiPilot.Runner`. Update package references, namespaces and runner paths when upgrading.

### Documentation

- Removed the standalone Gubb theme. The four supplied themes are Gubb Light, Gubb Dark, Windows XP Blue and Windows 7. Calculator's Dark Instrument is an application stylesheet over Gubb Dark. Updated the theme galleries and public media to show these themes.
- Added the version-matched Gubb 0.8.1 SDK ZIP with the starter template and local NuGet packages.
- Added the source-first Shipping/Billing binding route and documented its separate package-only project configuration.
- Updated the Designer guide and Calculator workspace screenshot.
- Removed the supplied WinForms Light and Dark themes and the dedicated sample. Replace `SuppliedThemes.WinFormsLight` with `SuppliedThemes.GubbLight`, and `SuppliedThemes.WinFormsDark` with `SuppliedThemes.GubbDark`; hosted contexts keep light/dark appearance following with Gubb's palette.
