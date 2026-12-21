# Jobs Desk

A desktop quote editing example with Gubb-drawn controls, a Gubb-drawn window frame, Gubb Light and the Vulkan renderer. It starts with three fictional customers, each with a separate in-memory draft. Changing the customer switches to that customer's draft and preserves its committed edits; the total is the sum of quantity times unit price with no tax or discount.

## Build and run

From the repository root, build for either desktop host with the .NET 10 SDK and Vulkan prerequisites required by Gubb:

```powershell
dotnet build samples/JobsDesk/Gubb.JobsDesk.csproj -c Release -r win-x64 --self-contained false
dotnet run --project samples/JobsDesk/Gubb.JobsDesk.csproj -c Release -r win-x64
dotnet build samples/JobsDesk/Gubb.JobsDesk.csproj -c Release -r linux-x64
dotnet run --project samples/JobsDesk/Gubb.JobsDesk.csproj -c Release -r linux-x64
```

The first workflow is to select a customer, edit a description, quantity or unit price, then add lines or remove the selected line and review the updated total. Remove is enabled only when a line is selected. Quantity and price are checked when a cell edit is committed; rejected values leave the quote unchanged. The app keeps each draft in memory; it does not save or reload quotes.

The quote header, customer picker shell, fixed-width grid columns, empty state and footer are authored in `jobs-desk.html` and `jobs-desk.css`. A normal build compiles these sources into the intermediate directory and embeds `Gubb.JobsDesk.jobs-desk.gubb`; Visual Studio Build/F5 and CLI build/publish use the same route. The tracked `jobs-desk.gubb` remains a snapshot for existing fixtures. To manually regenerate it for inspection or fixture updates, run from the repository root:

```powershell
dotnet run --project tools/Gubb.Build/Gubb.Build.csproj -c Release -- compile-html samples/JobsDesk/jobs-desk.html samples/JobsDesk/jobs-desk.gubb --no-source-map --document-id samples/JobsDesk/jobs-desk.html --css samples/JobsDesk/jobs-desk.css samples/JobsDesk/jobs-desk.css
```

C# supplies the customer options and selection behaviour, grid row values, numeric validation, totals and selected-line removal. It updates the in-memory quote only after the grid accepts a cell commit. Changing customers replaces the grid rows, discarding any uncommitted editor text while keeping committed edits in each customer draft. The app is a `UiForm`; `GubbApplication` selects Win32 for `win-x64` and Wayland for `linux-x64`, with Vulkan as the renderer. The `line-grid` CSS fills the remaining `line-slot`; DataGrid uses that allocated height for its rows and scrolling.
