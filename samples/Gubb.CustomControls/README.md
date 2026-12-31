# Custom controls

See how to draw a control, combine ordinary controls into one editor or
add a popup to an existing control. This library supplies examples to
[SearchField.Consumer](../SearchField.Consumer/README.md).

[![Independent Rating and component controls](../../docs/assets/screenshots/69-independent-controls.png)](../../docs/assets/screenshots/69-independent-controls.png)

Run the [component layout](../SearchField.Consumer/ComponentLayoutForm.html)
from the repository root. Use the .NET 10 SDK and a Windows or Wayland
desktop with Vulkan. Vulkan runs need a working driver.

```sh
dotnet run --project samples/SearchField.Consumer -- --component-layout
```

Change **Work item rating** and check that the disabled **Unreviewed**
rating stays empty. To try an edit, change the **Work item rating** label
in [ComponentLayoutForm.html](../SearchField.Consumer/ComponentLayoutForm.html).
Rebuild and check the new label beside the same interactive rating. Compare the control registrations and the direct C#
layout in [ComponentLayoutForm.cs](../SearchField.Consumer/ComponentLayoutForm.cs).

- [RatingControl.cs](RatingControl.cs) draws a custom star rating with the SVG assets in this project. It is separate from the stock `Rating` shown in the [Gallery](../Gallery/README.md).
- [AddressEditor.cs](AddressEditor.cs) composes associated Street and Town fields as one address value.
- [TagEditor.cs](TagEditor.cs) keeps each caption beside its own Remove button as rows wrap.
- [IndicatorButton.cs](IndicatorButton.cs) is a drawn state toggle with a change event.
- [ControlExtensionExamples.cs](ControlExtensionExamples.cs) shows adding behaviour to an existing control and opening an anchored popup.

## Preview a drawn control

Designer reads the compiled form for
[IndicatorButton.preview.html](IndicatorButton.preview.html) and shows the off state with the control’s
[stylesheet](indicator-button.css). Only the running app draws the live
indicator. For a control built from HTML and CSS, the
[SearchField example](../SearchField.Library/SearchField.html) uses one
form for both the app and Designer.
