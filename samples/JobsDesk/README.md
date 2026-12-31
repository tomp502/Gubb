# Jobs Desk

Edit a bound quote grid and switch between three customers. The app keeps
each customer's edits in memory until you close it. **Save quote** writes
the current quote to a JSON file you choose. **Open quote** reads it back.
The app starts with sample data each time.

Start in [Program.cs](Program.cs), which creates the sample drafts and
opens `JobsDeskView`. The HTML, XAML and Qt projects each embed
`jobs-desk.gubb`. The shared view loads the copy in its own assembly.

[![Jobs Desk quote with selected values and total](../../docs/assets/screenshots/61-jobs-desk.png)](../../docs/assets/screenshots/61-jobs-desk.png)

From the repository root, use the .NET 10 SDK and a working Vulkan driver.
Choose HTML or XAML on Windows or in a Linux Wayland session.
See the [source build prerequisites](https://tomp502.github.io/Gubb/build-and-distribute.html#source-heading) for Win32 build tools.

```sh
dotnet run --project samples/JobsDesk
dotnet run --project samples/XAMpLes/JobsDesk
```

Select **Morrow & Co**, change the Survey quantity to 2 and commit the edit.
The line amount and quote total should both read £64.00. Save the quote,
change the quantity again, then open the saved file. **Cancel** keeps your
edit. **Discard** replaces that customer's draft with the saved quote.

## Follow Add line

1. In [jobs-desk.html](jobs-desk.html), `bind-command="AddLineCommand"`
   connects the button to the model. [jobs-desk.xaml](jobs-desk.xaml) uses
   `BindCommand="AddLineCommand"` for the same action.
2. In [QuoteDraft.cs](QuoteDraft.cs), find `JobsDeskModel.AddLine`. Its
   `[Command(CanExecute = nameof(CanAddLine))]` generates `AddLineCommand`.
   `CanAddLine` allows an addition when no file action is pending and the
   current draft has room for another row. The button binds its enabled
   state to the same property.
3. [JobsDeskView.cs](JobsDeskView.cs) owns the model for this window and
   calls `Own(JobsDeskFormView.Bind(Instance, _model))` to detach the
   generated bindings when the form closes. It gives the model a
   `CommitPendingEdit` callback so the command can ask the grid to commit
   the current editor before changing the draft's row collection.

With **Morrow & Co** selected, start editing the Survey quantity, type
`0` and click **Add line** while the editor is still open. The grid
rejects the draft, leaves the previous total in place and adds no row.
Correct the quantity to `2` and click **Add line** again. The quantity
commits and `QuoteDraft.AddLine` appends a blank row with quantity 1
and unit price zero. The total stays at £64.00.

The grid columns in `JobsDeskModel` use generated `QuoteLineBindings`
for typed access to `QuoteLine` properties. A quantity update changes the
line's `Amount` and the draft's `TotalText`, which the form displays.
**Save quote** copies the committed line values and customer ID into a
`QuoteFile` and writes JSON. **Open quote** validates the file and finds
its destination draft by customer ID. Both actions check that the window
is still open when the file picker returns.

In a disposable source copy, change `QuoteDraft.MaximumLineCount` from
`10_000` to `10`. All three seed quotes fit. Rebuild, select **Alder & Finch**
and click **Add line** once. It has nine seeded lines, so the tenth row
makes `CanAddLine` false and disables the button. Select the new row and
remove it to enable the button again. Use the seeded data for this check.
The limit also applies to JSON files opened by this build, so restore it
to `10_000` before working with existing saved quotes.

## Try the experimental Qt form

From the same checkout, build and run the XML example with the same SDK.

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
column count cannot be detected. See the [Qt form authoring guide](https://tomp502.github.io/Gubb/form-authoring.html#qt)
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
