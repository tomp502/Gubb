# Qt Quote form

`../Shared/QuoteForm/QuoteForm.Qt.ui` is a flat Qt Widgets Designer grid. The Qt compiler maps its
fields to the same generated binding helper used by HTML and XAML. `QuoteForm.css`
styles the Gubb controls; the application has no Qt runtime dependency.

The quantity and gift-wrap fields update `QuoteViewModel` two ways. The total
and validation labels read its calculated properties one way. Reset is an
ordinary C# click handler. Quantity starts at 1, gift wrap is off, invalid or
unfinished quantities clear the total, and Reset restores both inputs.

The Qt and MVVM forms share the same `QuoteViewModel` and `QuotePricing` source.
The Qt form uses a separate object-name set and a grid layout, while both forms
keep their own Gubb controls, click handling and generated bindings.

Build the source project with `dotnet build samples/QuoteForm.Qt/Gubb.QuoteForm.Qt.csproj`.
For a package-only copy, include this project, `Program.cs`, the shared C# files
`QuoteViewModel.cs` and `QuotePricing.cs` at the project root, and
`QuoteForm.Qt.ui` and `QuoteForm.css` under `Forms/`; restore the explicitly selected matching
`Gubb.Qt.Compiler` and platform package versions from the project-local feed.

The current form uses one dense grid, QLabel, QLineEdit, QCheckBox and
QPushButton, object names, simple text, tab stops, the gubb binding properties,
and Gubb CSS. Qt connections, nested layouts, QSS, Designer resource references
and arbitrary Qt widgets remain outside the supported subset.
