# Changelog

## Unreleased

### Building a form

- Set `ControlsClass` on a `GubbForm` item to generate typed properties for named controls. The Counter starter uses `controls.Increment` to connect the button to its click handler. You can still look up controls by ID when the form is chosen at runtime.
- A bound `DropDownList` can display a name while storing the selected ID. A `DataGrid` can bind to rows, typed column definitions and the selected item. [Jobs Desk](https://tomp502.github.io/Gubb/jobs-desk.html) uses both to switch customers and edit quote lines.
- A CSS `@container` rule can respond to a pane’s width as a splitter moves. Grid layouts can fit columns with `repeat(auto-fit, minmax(100px, 1fr))`. The window can stay the same size while the contents of a pane rearrange.
- A custom control can describe values and named hit regions through `DescribeInspection`. A UiPilot test can read the score with `ReadDetailsAsync` and click a specific star with `ClickRegionAsync`. The control library needs no UiPilot dependency.
- [Calculator](https://tomp502.github.io/Gubb/calculator.html) shares its C# logic across HTML, XAML, Qt Designer and C# forms. The [sample catalogue](https://tomp502.github.io/Gubb/samples.html) links to the guides and source.

### Fixes

- Opening and accepting a bound `DataGrid` price without editing it keeps the original decimal precision, even when the cell displays only two decimal places. If the rows move during an edit, the change event reports the row’s current position.
- Generated bindings refuse to replace a model while its grid has a pending edit. Commit or cancel the edit before switching models.
- Flex layouts now take the child’s aspect ratio into account when calculating its automatic size. A `max-content` container measures a calculated `border-box` width the same way as a literal width.
- Resizing or restyling a `Rating` updates the preview under a stationary pointer without changing the selected score.
- The sample tag editor keeps an oversized paste in the input so you can shorten it before adding the tag.

### Bindings

- HTML, XAML and Qt forms cannot set both a general binding mode and the matching property mode, even when the values match. Remove the general mode or keep only the property-specific mode.
- `UiBindingProperty<TTarget, TValue>` now has a four-argument constructor for targets whose setter notifies listeners for every effective change, including nested edits. The five-argument form remains available when a binding must distinguish repeated or out-of-order notifications about the same change.
- `UiBindingProperty` subscription delegates now return the action that removes their listener instead of an `IDisposable` wrapper. Library authors defining custom two-way properties must update and rebuild those descriptors; application calls to `UiBinding.BindTwoWay` and the returned binding `IDisposable` are unchanged.

### HTML authoring

- Static literal `<label>` and heading elements can omit `id` unless an ID-based selector, binding or lookup uses them. A Label's `for` still names its control, and supplied IDs are preserved.

### Hosting

- Window-scoped shortcut registration now ships in `Gubb.Hosting` under the existing `Gubb.Shortcuts` namespace. Applications using project references should reference Hosting; the separate `Gubb.Shortcuts.dll` is no longer produced. This changes the assembly required by applications that previously referenced that DLL directly.
- A `UiForm` can create its content from a C# factory. Its protected `GetControl<T>` and `UiInstance.GetControl<T>` resolve controls by ID in the active form or instance scope, so nested forms do not require a whole-tree ID search.
- `UiBinding.BindOneWayAttachment` accepts an optional fault callback. `UiBindingFault` reports the target, model member and failure direction, with the owning scope added for compiled partials. The callback receives the original exception; a callback failure is combined with it. Compiled forms can use `data-gubb-bind-visible` to hide an element from layout without removing its subtree. Releasing the binding leaves current CSS and ancestor visibility in control.
- A binding attachment can report that replacement is already in progress without disconnecting its current source. A dirty staged text draft can refuse a source change and remains editable.

### Linux and UiPilot

- Removed the Visual Studio WSL launch profiles, the WSLg target, projection receipt and relay API from `Gubb.UiPilot`, and the runner's `--wslg` command-line form. This is a breaking API and CLI change. WSLg runtime evidence remains historical.
- UiPilot can launch an application by its executable path in a local Wayland session. The source-built Linux runner supports shared journeys for keyboard and clipboard input, collections, menus, editor selection, scrolling, dialogs and window startup. Native input requires access to `/dev/uinput` as the logged-in desktop user. No Linux UiPilot NuGet package is provided.
- The Linux `window-screenshot` case captures the presented Vulkan client surface as a PNG, including its alpha channel. It captures no compositor decorations or overlapping windows.
- The standalone Designer, Project Workbench, Jobs Desk, Paint and Live Dashboard now have native Wayland Vulkan hosts. More Playground fixtures run on Wayland, including the C# startup sample and rounded renderer and tool-window examples.
- Hosted contexts can follow system appearance between Gubb Light and Gubb Dark. Win32 reads Windows appearance settings; Wayland reads the desktop appearance setting over the user message bus when available. An unavailable setting keeps the last valid choice, which starts at Gubb Light. Runtime acceptance depends on the host desktop.
- The optional native folder picker selects one existing folder on Win32 and Wayland. Multiple-file selection and file-open/save modes remain on the Gubb-drawn picker; the Win32 native picker cannot be cancelled with a cancellation token.
- UiPilot's `ReadGeometryAsync` now reads committed main-window geometry on Win32 and Wayland. Wayland checks use the local desktop and require the source-built Linux runner; no Linux UiPilot package is provided.
- The Linux UiPilot runner checks dialog ownership before delivering input, uses the current Wayland keymap for key input, and includes assertion failures alongside the run receipt. These routes still require a local Wayland desktop; this source change is not a runtime acceptance claim.
- UiPilot keeps the completed input receipt when a later assertion fails, so the attempted and inserted input counts remain available with the failure.
- UiPilot `ListBox.ReadRowAsync(index)` without a label ID now returns the item text and the visible clipped row bounds. A read does not grant click permission; guarded row clicks still require a named card Label.
- Public workflow files now define a portable Project test job on Ubuntu and classified sample build/publish checks for Windows and Ubuntu. These are CI configuration changes; no hosted result is claimed here.

### Performance

- In the Live Dashboard benchmark on Windows with Vulkan, the 95th-percentile gap between successful draws during the price burst fell from 40 to 28 ms. Estimated allocation was 260 MiB/s, compared with 463 MiB/s originally and 42 MiB/s after the initial changes. [See the measured settings and results](https://tomp502.github.io/Gubb/dashboard-benchmark.html).
- Fixed-height Labels can repaint locally when replacement text measures the same width, even when the background changes.
- Gubb skips fully clipped drawings during capture, reuses captured drawing lists and avoids a second Win32 paint when the current frame covers the change. Vulkan collects glyph requirements in one pass.
- GDI resolves the selected TextEditor font family directly, preserving its installed spelling, and skips the caret-only eligibility walk for framed windows.

### Drawing and animation

- Custom controls in the main window content can use `CustomControlPaintInput.PaintTimestamp` to time animations and call `CustomDrawingBuilder.RequestNextFrame()` on each paint while the animation is running.
- Live Dashboard now runs with `--renderer gdi` as well as `--renderer vulkan` on Windows. Both use the same animated marker. The saved results and console output identify the selected renderer.
- `CustomDrawingBuilder.DrawRoundedBox` now uses the outline colour for the bottom edge when no override is supplied. A bottom edge specified on its own is visible on both GDI and Vulkan.
- Gubb-drawn Wayland frames share the fallback stylesheet with Win32. Vulkan draws transparent rounded corners and Wayland uses the frame contour for pointer input when the surface supports premultiplied alpha. Otherwise the frame has square, opaque corners.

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
- An HTML `ScrollPanel` can request its horizontal scrollbar with a fixed viewport height. Designer exposes that inner viewport separately from the panel's outer CSS height and keeps the previous preview when the viewport edit is invalid.
- CSS resets and inheritance now use values from the current style pass.
- CSS `inset` accepts one to four offsets, `background` accepts `none` and a supported vertical `linear-gradient()`, and border shorthands use `currentColor` when the colour is omitted. More supported properties accept `initial`, `inherit` and `unset`.
- Mixed CheckBoxes match `:indeterminate` as well as `:checked`. Repeating `true` through a Boolean binding preserves a mixed CheckBox, and an explicit `CheckState` can select the requested state.
- A public anchored popup sends ordinary pointer, keyboard, text and wheel input through the focused control path. Text editing keeps its click position, selection and submit behaviour, and wheel scrolling uses the same logical distance as the main window.
- Compiled Calendar state is checked against the authored month and selected date, not its private highlight candidate. Compiled RangeSlider changes check factory ownership after each callback-bearing value update.
- Dropdowns and context menus honour different padding on each edge. Rounded borders keep individual edge colours, and the selected tab joins its page beneath the visible header. An explicitly inherited or unset ProgressBar fill colour suppresses the supplied theme gradient.
- DataGrid keeps keyboard navigation when a selection callback updates another cell, preserves a new editor draft through its first layout and keeps a rejected edit visible when its validation message takes space.
- Typing, Undo and Redo reach the focused ComboBox editor while suggestions are open. If a value-change handler updates unselected items without changing the typed text, the matching suggestion request survives; changes to the text, editor or item state still retire it.
- The Wayland input route supports held movement keys in text editors, arrow navigation in DataGrid, arrow and page steps in Slider and ScrollBar, Left/Right in RangeSlider, and Backspace in an editable ComboBox suggestion field. RangeSlider Up/Down, Tab, Home, End, Enter and F2 remain single actions. Sustained native held-key acceptance remains unverified. Opening a Windows dropdown through accessibility leaves the next physical Space press available.
- A FileBrowser row gets one chance to handle Enter before the form default, and a list gets one chance to handle Ctrl+A. Escape cancels an active tab drag. Exposed controls can receive hover and wheel input alongside a non-blocking prompt.
- Shared Undo history survives closing an editor.
- `Rating` commits whole-star values by pointer or keyboard and previews the hovered score. Keyboard changes use the committed score even after an earlier hover. `Value` is the committed score, `Maximum` sets the number of stars, and `ValueChanged` reports a changed score. Its SVG artwork can be replaced through the existing artwork styles, including with PNG images.
- `RangeSlider` selects an inclusive integer interval. Set both ends together with `SetSelection`; pointer and keyboard input can bring the ends together but will not cross them. `SplitButton` keeps its primary action separate from its menu arrow, with menus registered through `UiWindow.RegisterSplitButton`.
- Applications can open an in-window popup next to a focusable control with `UiWindow.TryOpenPopup`. `AnchoredPopup.Commit` closes it before applying the selected value; Escape and an outside press dismiss it without changing the selection.
- The Combined Themes gallery and control guides now show Rating, RangeSlider and SplitButton, plus a segmented Day/Week/Month choice built from associated labels, a `RadioButtonGroup` and scoped CSS.
- A captured Windows popup release over the status bar reaches its owner, and resizing a window closes an open DatePicker calendar popup. Repeating `DropDownList.SelectedIndex` at its current value preserves type-ahead text; filtered ComboBox accessibility actions select the displayed source item, and blank Calendar cells do not receive the selected-day style.
- Message dialogs size themselves for wrapped action rows and honour an authored action-row height after style changes.
- The file picker includes Drives, Home and Documents. During overwrite confirmation, Save As rechecks the destination if it changes. Formatted text that the target editor cannot accept leaves its draft intact; a failed binding Cancel reload preserves the draft.
- Tooltip hit testing uses the current target after layout changes. UiPilot can read Rating and RangeSlider values and report a TextEditor’s styled viewport and horizontal range even when the scroll bar is hidden.
- Derived controls created by compiled factories can subscribe to events in their constructors. Initial property notifications are sent before the entire form is ready, so handlers should not assume sibling controls have already been created.
- The Gubb file picker supports `UiFilePickerMode.OpenFolder` through `UiWindow.PickFileAsync`. Users can navigate and select an existing folder, including an empty one. File filters and suggested file names are unsupported in this mode.
- Win32 accessibility point queries honour painted order and visible clipped bounds, including open dropdown rows, overlapping controls and synthetic radio or toolbar groups. TextEditor text-range bounds follow the displayed text after ancestor and editor scrolling.

### Custom and library controls

- Forms can assign `MenuOpeningResolver` once during construction to resolve a fresh authored menu snapshot on each opening. This replaces overriding `GetMenuOpeningResolver`.
- `CustomControl` offers content-local pointer activation and movement, hover and opt-in captured dragging. Focused controls can handle navigation keys through `OnNavigationKey`. Custom drawing can fit an `IconImage` inside a rectangle with `CustomDrawingBuilder.DrawImage`, optionally tinting it with the current colour.
- A composite can choose a focus target with `GetFocusTarget`, including for compiled autofocus, and opt into propagating its enabled state to its children without overwriting their local values. `UiWindow.RegisterAnchoredMenu` gives a composite the same anchored menu behaviour used by SplitButton.
- Compiled controls retain compatible constructor defaults, classes and owned children. Both component registration routes add registered style sheets once, in registration order before the form's author sheet. Component styles use the shared form cascade, so libraries should qualify their selectors. The SearchField consumer can use version-matched SearchField and CustomControls library packages in place of their source projects.
- Children added during owner attachment are attached once. Derived flex-item measurements contribute to the parent's intrinsic size, and derived element containers can use paired `overflow: clip` for drawing and hit testing.

### Designer and samples

- If Designer cannot compile an opened HTML file at startup, the source editor remains available for correction and Save still checks for external file changes.
- Designer Inspector edits can change linked form field values and headings. Saving and reopening preserves switch and mixed CheckBoxes, ComboBox suggestions and options. Stale Inspector edits require a preview refresh.
- Designer Inspector shows and preserves Unicode TextBox values through a colour-only edit; clearing the field writes an empty value.
- Designer Run honours authored autofocus when run from the current draft or a compiled form. Apply still updates the preview without moving focus from the Designer.
- Designer keeps Add placement in source order when the insertion gap is beside hidden children. It refuses to move an element whose paragraph end tag was omitted, because moving that source range can capture following content.
- Edit and save a shared HTML partial from its containing form in Designer. Applying the containing form refreshes every placement of the partial.
- Project Workbench resets Undo when switching files, even when the text is identical.
- Project Workbench can cancel a folder scan and open a folder again after cancelling the picker. A successful retry replaces the folder tree and clears the sample editor without changing the sample file; closing the window cancels the scan and prevents a late result from changing the view.
- Project binding preflight identifies the `BindingClass` form item that needs attention, and unsupported CSS at-rule diagnostics name the actual rule.
- Shipping/Billing shows how to replace the order behind a form and use the default and cancel keys. It builds from source by default. Set `GubbUsePackages=true` to use the matching SDK packages instead.
- Designer can edit the new control examples in HTML. The current `Gubb.CustomControls` source sample demonstrates an application-owned popup through `UiWindow.TryOpenPopup` and `AnchoredPopup`. Build it from current source or with matching packages. The 0.8.1 SDK predates this API.
- The documentation site includes a generated reference for public and protected APIs. The optional SearchField editor can be opened for in-place edits.
- The source includes a Gubb Designer VSIX project for 64-bit Visual Studio Community 2026. It provides Design, Split and Source views, dockable Toolbox, Properties and Document Tree windows, supported HTML and CSS edits and bounded C# control and event-handler generation through Visual Studio undo and save. Build the extension from source; code-behind actions require a resolved target framework.
- The Visual Studio extension can be built and installed into an existing Visual Studio 2026 Community instance. The build and install steps are documented in the Designer guide; installation requires the instance ID reported by `vswhere` on the developer's machine.
- Standalone Designer can insert a `Rating` control, edit its values in the source editor and save and reopen them. Its preserve-source mode offers a single Label drag source without palette paging. Visual Studio Designer keeps an unapplied Properties edit for the same selected control after resize, reports the full measured border box in Properties rather than its clipped visible size, tracks only CSS files resolved by the form compiler, applies both corner-resize dimensions, and remaps a copied scrollbar to its copied viewport. Generated C# updates refuse malformed region markers instead of replacing nearby handwritten members.
- Project Workbench's `--native-folder-picker` option requests the platform folder chooser. On Windows it omits a cancellation token because the native dialog cannot be cancelled while open; Workbench retains its own cancellation for folder scans and result delivery.
- SearchField package configurations now require an explicit SDK version and package feed. The sample uses source project references by default; public 0.8.1 packages do not contain APIs required by the current source examples.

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
