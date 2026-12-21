# External IndicatorButton

`IndicatorButton` is a leaf control in a separate assembly. It supplies intrinsic content size, records one rounded geometric marker during capture, and toggles its state from the framework's normal pointer and keyboard activation path. The host still supplies layout, clipping, focus, capture, cancellation and the CSS box decoration.

The sample stylesheet is compiled into the library and exposed through `IndicatorButton.DefaultStyleSheets` for a `CompiledComponentRegistration`. It owns the face, border, foreground, focus outline and interaction-state colours. The control uses the resolved CSS foreground for its marker; it does not branch on a theme name or choose renderer behaviour.

The SearchField consumer shows authored placement with `data-gubb-component="example.indicator-button"`, default style registration and a live readout. In an ordinary C# app, add `IndicatorButton.ComponentRegistration` to the form's compiled component registrations and add the matching component marker to the compiled form. Its default activation toggles `IsOn`, and changing that property invalidates paint only.

## Extending supplied controls

`ControlExtensionExamples.cs` contains three public declarations in this external assembly:

- `NotifyingButton` derives from `Button`. It calls `base.OnClick(args)` so compiled and C# `Click` handlers run before its additional `AfterClick` event.
- `ViewportLabelEditor` derives from `TextEditor`. It calls the base drawing hook and labels first visual rows using the prepared viewport's logical-line identity and baseline. The app owns those labels; the editor still shapes, wraps, clips and scrolls its text.
- `EditorPanel` derives from `UiElement` and composes those two controls as ordinary children.

`ControlExtensionFactories.Register` demonstrates replacing the existing `button` and `textarea` compiled kinds with fresh derived instances while retaining the authored metadata and stock testing kind. It registers the two kinds with separate statements. Registration replaces that kind's current factory immediately for future loads through the same registry; assigning the same kind again makes the last factory the one used for every matching node. `RegisterKind` remains the route for adding a new kind and rejects duplicate keys. The editor element's `TestingControlKind` remains `TextEditor`. It is intentionally separate from `IndicatorButton`, which is a new component kind registered with `CompiledComponentRegistration`.

`EditorPanel` and `ViewportLabelEditor` declare composition and drawing behaviour; their constructors do not install layout or default CSS. The consuming form must allocate the panel and editor with its ordinary display and size rules, and reserve left padding for the labels. The editor text continues to use the remaining content area.

The existing SearchField consumer has an optional source-build route that adds an `EditorPanel` with two lines of text. Its ordinary two-search start is unchanged when the option is omitted. From the repository root, run:

```powershell
dotnet run --project samples/SearchField.Consumer/Gubb.SearchField.Consumer.csproj -c Release -r win-x64 -- --viewport-editor
```

The panel's Save button reports the current line count through `AfterClick`; it does not write a file. This is a source-checkout route and needs the source prerequisites in the public [first application guide](https://tomp502.github.io/Gubb/first-application.html). See the [CustomControl guide](https://tomp502.github.io/Gubb/custom-control.html) for the drawing example.

## Supplying an anchored popup

`ChoicePicker` is a C# library control that opens a short choice list using `UiWindow.TryOpenPopup`. Its `Button` is both the visible anchor and the focus return target. The factory returns a new detached `UiElement` tree each time; each choice calls `AnchoredPopup.Commit` with its value captured in the callback. Gubb places the popup inside the window, routes its pointer and keyboard input, releases capture, disposes the tree and returns focus before applying the selection. Escape and an outside press dismiss it without changing the selected value. The `bool` result reports admission; a pointer request can still be cancelled before the popup opens.

The popup size is fixed in logical units. Gubb tries below the anchor, then above it, clamps its horizontal position and refuses the request when neither side has enough height. The existing accessible trigger remains the anchor `Button`; custom popup descendants do not receive a separate UI Automation or typed UiPilot mapping.

For an application-owned control, keep the popup's choice state in the control and capture the selected value when calling `Commit`:

```csharp
button.Click += (_, _) => window.TryOpenPopup(button, 168, 96, popup =>
{
    var choices = new UiElement();
    var blue = new Button("Blue");
    blue.Click += (_, _) => popup.Commit(() => SelectedColour = "Blue");
    choices.AddChild(blue);
    return choices;
});
```

See `ControlExtensionExamples.cs` for the complete picker and the public [components](https://tomp502.github.io/Gubb/components.html) and [CustomControl](https://tomp502.github.io/Gubb/custom-control.html) guides for library extension examples.

The TextEditor line-label sample demonstrates Latin text and does not claim support for other scripts.

## Building with SDK packages

`PackageDebug` and `WaylandPackageDebug` use NuGet packages instead of Gubb source project references. Pass the exact `GubbPackageVersion` for `Gubb.Windows` or `Gubb.Wayland` and `Gubb.Build` from one SDK release; these configurations stop with a build error when it is missing, rather than falling back to source references. Set `GUBB_PACKAGE_FEED` to add a local feed for restore, or configure that feed in NuGet Package Sources.

For example, in PowerShell:

```powershell
$env:GUBB_PACKAGE_FEED = Read-Host 'Path to the matched Gubb package feed'
$packageVersion = Read-Host 'Matched GubbPackageVersion'
dotnet build .\Gubb.CustomControls.csproj -c PackageDebug -p:GubbPackageVersion=$packageVersion
dotnet build .\Gubb.CustomControls.csproj -c WaylandPackageDebug -p:GubbPackageVersion=$packageVersion
```

The consumer can still choose source or package references for the SearchField and custom-controls libraries independently with `GubbSearchFieldLibraryVersion` and `GubbCustomControlsLibraryVersion`.
