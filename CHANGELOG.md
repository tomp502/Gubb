# Changelog

## Unreleased

### Visual Studio and Linux launch

- Removed the Visual Studio WSL launch profiles from the sample projects. Linux samples run directly in a local Wayland session; automated Linux checks use the source-built runner. WSLg runtime evidence remains historical.
- Removed the WSLg target, projection receipt and relay path from `Gubb.UiPilot`, along with the runner's `--wslg` command-line form. This is a breaking API and CLI change; native Win32 and local Linux runner paths remain.

### Performance

- In the Live Dashboard benchmark on Windows with Vulkan, the 95th-percentile gap between successful draws during the price burst fell from 40 to 28 ms. Estimated allocation was 260 MiB/s, compared with 463 MiB/s originally and 42 MiB/s after the initial changes. [See the measured settings and results](https://tomp502.github.io/Gubb/dashboard-benchmark.html).
- Fixed-height Labels can repaint locally when replacement text measures the same width, even when the background changes.
- Gubb skips fully clipped drawings during capture, reuses captured drawing lists and avoids a second Win32 paint when the current frame covers the change. Vulkan collects glyph requirements in one pass.

### Drawing and animation

- Custom controls in the main window content can use `CustomControlPaintInput.PaintTimestamp` to time animations and call `CustomDrawingBuilder.RequestNextFrame()` on each paint while the animation is running.
- Live Dashboard now runs with `--renderer gdi` as well as `--renderer vulkan` on Windows. Both use the same animated marker. The saved results and console output identify the selected renderer.
- `CustomDrawingBuilder.DrawRoundedBox` now uses the outline colour for the bottom edge when no override is supplied. A bottom edge specified on its own is visible on both GDI and Vulkan.

### Styling and controls

- Assigning the current `NumericUpDown.Value` or `TimePicker.SelectedTime` leaves unfinished field text and Undo history alone. A different value replaces the draft. Changing a numeric range preserves the draft unless it clamps the committed value. Masked DatePicker drafts survive format and range changes while the selected date remains valid.
- If the control under the pointer cannot scroll any further, the mouse wheel now scrolls the nearest parent that can. A covered pane stays put.
- GDI now measures and draws text with the same fallback font when an app requests only `JetBrains Mono` and it is missing.
- `Button` and `ToggleButton` now measure and draw the first line of a caption consistently on GDI and Vulkan. Tabs and form feeds display as spaces. The stored caption is unchanged.
- A control directly under the form root can use `display: inherit` to take the root's display value.
- Controls in a `display: none` branch keep their values while Gubb skips work on hidden descendants and stops hidden style transitions.
- TextEditor hides the caret when it moves outside the visible text as you scroll sideways.
- DataGrid does less preparation while scrolling or moving between cells, including when keyboard focus stays on the grid.
- Gubb ignores temporary size reports while a Windows window is minimised.
- UiPilot waits for pending window layout before looking up a TreeView leaf.
- The Playground TextArea sample opens taller so the **Read** result is visible on Win32 and Wayland.
- A fresh detached control returned by `UseControlFactory` transfers its current child tree to Gubb. If compiled loading rejects that control, Gubb disposes the returned tree; an attached or reused control remains with its existing owner.
- If a later compiled-loading step fails after a factory control is accepted, Gubb disposes the prepared controls it still owns, including detached owned parts, while controls moved under another owner survive.
- Compiled DatePicker and TimePicker factories must return the requested masked or standard input mode. An HTML input without a type now compiles as a TextBox.
- A scroll pane with flex: 1 in a definite-height column can use its allocated space even when its percentage basis is zero.
- CSS `inset` accepts one to four offsets, `background` accepts `none` and a supported vertical `linear-gradient()`, and border shorthands use `currentColor` when the colour is omitted. More supported properties accept `initial`, `inherit` and `unset`.
- Mixed CheckBoxes match `:indeterminate` as well as `:checked`. Repeating `true` through a Boolean binding preserves a mixed CheckBox, and an explicit `CheckState` can select the requested state.
- Dropdowns and context menus honour different padding on each edge. Rounded borders keep individual edge colours, and the selected tab joins its page beneath the visible header. An explicitly inherited or unset ProgressBar fill colour suppresses the supplied theme gradient.
- DataGrid keeps keyboard navigation when a selection callback updates another cell and preserves a new editor draft through its first layout.
- Typing, Undo and Redo reach the focused ComboBox editor while suggestions are open. Wayland repeats held movement keys in ordinary text editors, and opening a Windows dropdown through accessibility leaves the next physical Space press available.
- A FileBrowser row gets one chance to handle Enter before the form default, and a list gets one chance to handle Ctrl+A. Escape cancels an active tab drag. Exposed controls can receive hover and wheel input alongside a non-blocking prompt.
- Shared Undo history survives closing an editor.
- `Rating` commits whole-star values by pointer or keyboard and previews the hovered score. `Value` is the committed score, `Maximum` sets the number of stars, and `ValueChanged` reports a changed score. Its SVG artwork can be replaced through the existing artwork styles, including with PNG images.
- `RangeSlider` selects an inclusive integer interval. Set both ends together with `SetSelection`; pointer and keyboard input can bring the ends together but will not cross them. `SplitButton` keeps its primary action separate from its menu arrow, with menus registered through `UiWindow.RegisterSplitButton`.
- Applications can open an in-window popup next to a focusable control with `UiWindow.TryOpenPopup`. `AnchoredPopup.Commit` closes it before applying the selected value; Escape and an outside press dismiss it without changing the selection.
- The Combined Themes gallery and control guides now show Rating, RangeSlider and SplitButton, plus a segmented Day/Week/Month choice built from associated labels, a `RadioButtonGroup` and scoped CSS.
- A captured Windows popup release over the status bar reaches its owner, and resizing a window closes an open DatePicker calendar popup. Repeating `DropDownList.SelectedIndex` at its current value preserves type-ahead text; filtered ComboBox accessibility actions select the displayed source item, and blank Calendar cells do not receive the selected-day style.
- The file picker includes Drives, Home and Documents. During overwrite confirmation, Save As rechecks the destination if it changes. Formatted text that the target editor cannot accept leaves its draft intact; a failed binding Cancel reload preserves the draft.
- Tooltip hit testing uses the current target after layout changes. UiPilot can read Rating and RangeSlider values and report a TextEditor’s styled viewport and horizontal range even when the scroll bar is hidden.
- Derived controls created by compiled factories can subscribe to events in their constructors. Initial property notifications are sent before the entire form is ready, so handlers should not assume sibling controls have already been created.

### Designer and samples

- If Designer cannot compile an opened HTML file at startup, the source editor remains available for correction and Save still checks for external file changes.
- Designer Inspector edits can change linked form field values and headings. Saving and reopening preserves switch and mixed CheckBoxes, ComboBox suggestions and options. Stale Inspector edits require a preview refresh.
- Edit and save a shared HTML partial from its containing form in Designer. Applying the containing form refreshes every placement of the partial.
- Project Workbench resets Undo when switching files, even when the text is identical.
- Project binding preflight identifies the `BindingClass` form item that needs attention, and unsupported CSS at-rule diagnostics name the actual rule.
- The Shipping/Billing sample uses replaceable bindings, default and cancel keys and Replace order in package mode with Gubb 0.8.1.
- Designer can edit the new control examples in HTML. The current `Gubb.CustomControls` source sample demonstrates an application-owned popup through `UiWindow.TryOpenPopup` and `AnchoredPopup`. Build it from current source or with matching packages. The 0.8.1 SDK predates this API.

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
