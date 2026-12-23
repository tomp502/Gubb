# Gubb.CustomControls examples

`Gubb.CustomControls.csproj` keeps one source example of each control in this separate library assembly:

- `RatingControl.cs` draws a rating with packaged SVGs, ordinary Gubb input and an event-only score binding.
- `AddressEditor.cs` composes associated Street and Town fields as one address value.
- `TagEditor.cs` keeps each caption with its own Remove button, including when rows wrap.
- `IndicatorButton.cs` shows a small drawn state toggle with a synchronous change event.
- `ControlExtensionExamples.cs` shows extending existing controls and supplying an anchored popup.

`SearchField.Consumer` hosts the rating in both its compiled HTML binding route and its C# binding route. Its responsive component form also uses the tag and indicator examples. The library embeds its example forms and original star SVGs.

The source index is intentionally short:

- This library's public declarations and default styles are in `RatingControl.cs`, `AddressEditor.cs`, `TagEditor.cs` and `IndicatorButton.cs`. `GubbBindable(TwoWay = true)` on `RatingControl.Score` and `IndicatorButton.IsOn` generates their public typed descriptors; each control's existing change event remains the notification source.
- The populated HTML form, its binding declaration and its event handlers are in `samples/SearchField.Consumer/ComponentLayoutForm.html` and `ComponentLayoutForm.cs`; the direct C# form class is in the same `ComponentLayoutForm.cs` file.
- The Gallery shows a captured `RangeSlider` drag in `samples/Shared/PopupControlsSample.cs`. Its four-theme view registers the anchored `SplitButton` menu and includes the segmented Day/Week/Month radio group in `samples/Shared/CombinedThemesFormSample.cs`.
- The `SearchField.Consumer` command-line form choices are `--component-layout` and `--component-layout-csharp`; omit both for its SearchField form. `--viewport-editor` adds the separate editor example to that default form.

To run the existing consumer from the repository root, use the normal source-build route:

```powershell
dotnet run --project samples/SearchField.Consumer/Gubb.SearchField.Consumer.csproj -c Release -r win-x64 -- --component-layout
dotnet run --project samples/SearchField.Consumer/Gubb.SearchField.Consumer.csproj -c Release -r win-x64 -- --component-layout-csharp
```

## Generated binding descriptors

Source projects in this checkout opt in with `<GubbGenerateBindings>true</GubbGenerateBindings>` and reference `tools/Gubb.Notifications.Generator` as an analyser. A package consumer sets the same property; the matched Windows or Wayland package supplies the analyser during compilation. The default is off, so ordinary utility projects do not load the generator.

`[GubbBindable]` allows a compiled form to set a control property one way. Only `[GubbBindable(TwoWay = true)]` emits the public typed target descriptor, and the control must raise its change event when the value changes. For a model in an application or an unchanged business assembly, `[GubbBindingsFor(typeof(Model))]` on an internal partial declaration emits typed source properties in the app. `UiBinding.BindTwoWay` can then take the target and source descriptors directly. The model assembly does not need a Gubb reference. Keep the explicit delegate overload for values that need custom formatting or mapping.

For a package-based build, see the matched package commands below. C# forms add each component's `DefaultStyleSheets` before application styles and use its `ComponentRegistration` when loading compiled forms.

## IndicatorButton

`IndicatorButton` is a leaf control in a separate assembly. It supplies intrinsic content size, records one rounded geometric marker during capture, and toggles its state from the framework's normal pointer and keyboard activation path. The host still supplies layout, clipping, focus, capture, cancellation and the CSS box decoration.

The sample stylesheet is compiled into the library and exposed through `IndicatorButton.DefaultStyleSheets` for a `CompiledComponentRegistration`. It owns the face, border, foreground, focus outline and interaction-state colours. The control uses the resolved CSS foreground for its marker; it does not branch on a theme name or choose renderer behaviour.

The SearchField consumer shows authored placement with `data-gubb-component="example.indicator-button"`, default style registration and a live readout. In an ordinary C# app, return `IndicatorButton.ComponentRegistration` from `GetCompiledComponents` when compiled forms need it, and include `IndicatorButton.DefaultStyleSheets` before application styles when constructing the form. Its default activation toggles `IsOn`, and changing that property invalidates paint only.

## RatingControl

`RatingControl` has one committed integer `Score`, from zero through `Maximum`. Its compiled component parameters default to `maximum="5"` and `score="0"`; it validates `Maximum` before `Score`, so an authored score can use an authored larger maximum. An omitted value uses its default, while an empty or out-of-range explicit value is rejected. The generated public `ScoreProperty` descriptor reads and writes that same value and listens to `ScoreChanged`; inspection reports the current score and maximum. C# code can set `Maximum` before `Score` directly.

The library supplies `--rating-filled`, `--rating-empty` and `--rating-star-size` defaults. Application CSS can override a single instance, for example:

```css
.rating-emphasis {
  --rating-filled: #b42318;
  --rating-empty: #f0a39b;
  --rating-star-size: 28px;
  column-gap: 8px;
}
```

Remove the class to restore the library defaults. Either colour variable can also be set on an ancestor and inherited by each Rating. `column-gap` is the ordinary Gubb layout property; it changes the actual gap between star images and contributes to preferred width. The sample uses `RatingControl.DefaultStyleSheets` for direct C# construction and the component registration for compiled forms.

The same typed style properties are public for ordinary C# overrides. Clearing a local value lets the current CSS value apply again:

```csharp
using Gubb.CustomControls;
using Gubb.Drawing;
using Gubb.Layout;

var rating = new RatingControl();
rating.LocalStyle.Set(RatingControl.FilledColour, new RgbColor(180, 35, 24));
rating.LocalStyle.Set(RatingControl.StarSize, 28);
rating.LocalStyle.Set(LayoutProperties.ColumnGap, 8);

rating.LocalStyle.Clear(RatingControl.FilledColour);
rating.LocalStyle.Clear(RatingControl.StarSize);
rating.LocalStyle.Clear(LayoutProperties.ColumnGap);
```

`RatingControl.EmptyColour` is the corresponding typed property for unfilled stars. `FilledColour`, `EmptyColour` and `StarSize` are the same property instances registered by the control; they do not create another CSS registry.

`AddressEditor` creates its Street and Town labels and fields as direct children and assigns each label's `Target` in C#. The labels do not need HTML IDs or `for` lookups. The component's `gap` controls the space between its four children; apply a class to one instance to change that spacing, for example `.wide-address { gap: 20px; }`.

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
