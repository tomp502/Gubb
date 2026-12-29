# Jobs Desk

Edit a bound quote grid and switch between three customers. The app keeps
each customer's edits in memory until you close it. **Save quote** writes
the current quote to a JSON file you choose. **Open quote** reads it back.
The app starts with sample data each time.

The HTML, XAML and Qt projects each embed `jobs-desk.gubb`. The shared
`JobsDeskView` passes that name to `UiForm`, which opens the copy in the
assembly containing the view.

[![Jobs Desk quote with selected values and total](../../docs/assets/screenshots/61-jobs-desk.png)](../../docs/assets/screenshots/61-jobs-desk.png)

From the repository root, use the .NET 10 SDK and make `glslc` available
through `VULKAN_SDK` or `PATH`. Choose HTML or XAML on Windows or in a Linux
Wayland session with Vulkan.

```sh
dotnet run --project samples/JobsDesk
dotnet run --project samples/XAMpLes/JobsDesk
```

Select **Morrow & Co**, change the Survey quantity to 2 and commit the edit.
The line amount and quote total should both read £64.00. Save the quote,
change the quantity again, then open the saved file. **Cancel** keeps your
edit. **Discard** replaces that customer's draft with the saved quote.

Compare the customer and grid bindings in [jobs-desk.html](jobs-desk.html)
and [jobs-desk.xaml](jobs-desk.xaml). [QuoteDraft.cs](QuoteDraft.cs)
defines the editable columns and totals. `QuoteLineBindings` is generated from
the `QuoteLine` properties, so each column uses one typed definition for reading
and writing instead of repeating its name and accessors. [JobsDeskView.cs](JobsDeskView.cs)
attaches the generated bindings, validates the file and finds its customer by ID.
Save and Open await the picker directly, then check that the originating window
is still open before applying its result.

## Try the experimental Qt form

From the same checkout, build and run the XML example with the same SDK
and shader compiler.

```sh
dotnet build samples/JobsDesk.Qt
dotnet run --project samples/JobsDesk.Qt --no-build
```

[jobs-desk.ui](../JobsDesk.Qt/jobs-desk.ui) produces the same embedded
form name, `JobsDeskFormView.Bind` and `JobsDeskControls`. It shares
the view, model and [jobs-desk.css](jobs-desk.css). The build stages
the stylesheet below the Qt project's `obj` folder. Edit the original.
The running app uses Gubb controls and needs no Qt installation.

Select **Customer** to focus the picker. Change Call-out to 7 and check
£87.50 for the line and £127.45 for the quote. Save to a temporary file,
remove the first line and open that file. **Cancel** keeps the £39.95
draft. **Discard** restores £127.45.

Edit the native QTableWidget headings and set each `gubbColumnNWidth`
on the table, starting at 1. The widths are 304, 82, 150 and 214.
After moving a heading, check the numbered settings and the order of
`Columns` in QuoteDraft.cs. They stay in position. A swap with the same
column count cannot be detected. See the [Qt compiler guide](../../tools/Gubb.Qt.Compiler/README.md)
for the supported XML and binding properties. Qt Designer save and reopen
remain unverified.

For an isolated package build, copy the Qt project and `.ui` together
with Program.cs, JobsDeskView.cs, QuoteDraft.cs, app.manifest and jobs-desk.css
from JobsDesk. Set `GUBB_PACKAGE_FEED` to a local feed with matching
`Gubb.Qt.Compiler` and `Gubb.Windows` or `Gubb.Linux` packages. Supply
their version as `-p:GubbPackageVersion=VERSION` on build or publish.
The compiler runs at build time. This example needs packages with picker
and grid projection support.

## Extend the grid

[Add a calculated column](https://tomp502.github.io/Gubb/jobs-desk-column.html) shows a read-only value derived from quote line fields while preserving totals and Save/Open behaviour.
