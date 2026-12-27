# Jobs Desk

Edit a bound quote grid and switch between three customers. The app keeps
each customer's edits in memory until you close it. **Save quote** writes
the current quote to a JSON file you choose. **Open quote** reads it back.
The app starts with sample data each time.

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
defines the editable columns and totals. [JobsDeskView.cs](JobsDeskView.cs)
attaches the generated bindings, validates the file and finds its customer by ID.
Save and Open await the picker directly, then check that the originating window
is still open before applying its result.

## Extend the grid

[Add a calculated column](https://tomp502.github.io/Gubb/jobs-desk-column.html) shows a read-only value derived from quote line fields while preserving totals and Save/Open behaviour.
