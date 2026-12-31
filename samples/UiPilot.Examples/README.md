# Drive two Windows apps with UiPilot

Check that the second Alex Morgan in [Contacts](../Contacts/README.md)
stays selected after a move, then exercise the custom rating and address
editor in [SearchField.Consumer](../SearchField.Consumer/README.md).

[![Independent Rating and component controls](../../docs/assets/screenshots/69-independent-controls.png)](../../docs/assets/screenshots/69-independent-controls.png)

**Use a free interactive Windows x64 desktop.** UiPilot opens real windows,
moves the pointer and sends keystrokes. Leave the mouse and keyboard alone
until it exits.

Use the .NET 10 SDK and add the matching Gubb SDK's `packages` folder
as a NuGet source alongside NuGet.org for `Gubb.UiPilot`. Build the two
apps from the same source release. See the [source build prerequisites](https://tomp502.github.io/Gubb/build-and-distribute.html#source-heading) for Win32 build tools.
The component sample also needs a working Vulkan driver.

From the repository root in PowerShell, publish into two separate folders
and pass the full paths to the executables in this order.

```powershell
dotnet publish samples/Contacts -c Release -r win-x64 --self-contained false -o ./artifacts/contacts
dotnet publish samples/SearchField.Consumer -c Release -r win-x64 --self-contained false -o ./artifacts/components
$contacts = (Resolve-Path ./artifacts/contacts/Gubb.Contacts.exe).Path
$components = (Resolve-Path ./artifacts/components/Gubb.SearchField.Consumer.exe).Path
dotnet run --project samples/UiPilot.Examples -- $contacts $components
```

[Program.cs](Program.cs) supplies `--component-layout` to the second app.
Read `RunContactsAsync` and `RunComponentLayoutAsync` alongside the JSON
results printed for each run. The runner exits with 0 when both pass,
1 on failure or 2 for the wrong number of arguments. Try changing the
text typed into Town in `RunComponentLayoutAsync` from `York` to `Bath`,
along with its matching expectation. The runner types the new town and
checks that Street keeps its original value.
