# Changelog

## Unreleased

### Window icons

- UiWindowOptions.Icon accepts SVG and PNG sources for Gubb-drawn window captions. SVG currentColor follows the resolved title colour. Code that reads the property as RasterImage must use IconImage or check the type. Rebuild binaries that use the previous property signature.

### Samples and HTML authoring

- `<fieldset>` now defaults to block layout like `<gubb-group-box>`. You can set its width and height without having to specify `display: block`. An explicit CSS display rule still takes precedence.

- Use `CompiledUiLoader.Prepare("CustomerCard.gubb")` to load an embedded form from the entry assembly. Pass `assembly:` for a library or plug-in. `PrepareForRoot` accepts the same names for forms with radio groups.

- When upgrading HTML forms, replace `data-gubb-model` with `gubb-model` and `data-gubb-bind-*` with `bind-*`. Use stock elements such as `gubb-tab-view`, `gubb-tree-view` and `gubb-numeric-up-down`. Use `on-click` for a handler key or `bind-command` for a model command.
- Rebuild with the matching SDK. Use the generated class named by `BindingClass` to bind a model, for example `Own(QuoteFormView.Bind(Instance, viewModel))`. Jobs Desk and Shipping and Billing use `JobsDeskFormView` and `OrdersView`. Keep `ControlsClass` for looking up controls.
- Quote now shares a generated Reset command across MVVM, C# and Qt. Direct and MVC keep their event handlers. For an editable input, `bind-value` writes changes back and `bind-value.one-way` keeps them local.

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
