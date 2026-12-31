# Preferences

Edit a greeting, hint visibility and page size in a modal dialog. The
main window shows where the app stores your settings. It starts with
defaults if the file is missing and disables editing if it cannot read it.

Add the matching Gubb SDK's `packages` folder as a NuGet source alongside
NuGet.org. Use the .NET 10 SDK on Windows or in a Linux Wayland session
with Vulkan. Run from the repository root.

```sh
dotnet run --project samples/Preferences
```

Choose **Change preferences**, change the greeting, set the page size to
`3` and choose **Apply**. Three items should remain visible after a
restart. Change the greeting again and choose **Cancel** to keep the saved
value.

[Program.cs](Program.cs) opens the main form. Rename **Change preferences**
in `Forms/Main/Form.html`, rebuilding before you try it. Keep the button's
ID so the renamed button still opens the dialogue.

The main and dialog forms are [Forms/Main/Form.html](Forms/Main/Form.html) and [Forms/Preferences/Form.html](Forms/Preferences/Form.html). Settings loading and refresh are in [MainForm.cs](MainForm.cs). Validation and saving are in [PreferencesDialog.cs](PreferencesDialog.cs). Both forms use [Forms/styles/preferences.css](Forms/styles/preferences.css).

## Try the same fields inside two collapsible sections

The default [plain dialog](Forms/Preferences/Form.html) uses stock controls
and C# event handlers. The optional [sectioned dialog](Forms/Preferences/Sections.html)
binds Greeting in Account and Show hints and Page size in Editor. Both use
the same Apply validation, Cancel behaviour and settings store.

In the sectioned dialog, type `0037` in Page size. The model holds 37 while
the field keeps the spelling. Clear the field and press Escape to restore 37.
Press Escape again to discard the dialog. Apply checks pending edits before
saving, so an invalid draft cannot save the previous number by mistake.

Use a matching SDK with wrapper support from your NuGet sources. Run one
of these commands from the repository root.

```powershell
$version = Read-Host "Matched Gubb package version"
dotnet run --project samples/Preferences -c Release "-p:GubbPackageVersion=$version" -p:GubbPreferencesSections=Registered
dotnet run --project samples/Preferences -c Release "-p:GubbPackageVersion=$version" -p:GubbPreferencesSections=Forms/SettingsSection.html
dotnet run --project samples/Preferences -c Release "-p:GubbPackageVersion=$version" -p:GubbPreferencesSections=Forms/SettingsSection.xaml
```

`Registered` requires the matching `Gubb.CustomControls` package. Its
`SettingsSection` inherits disclosure from `Expander` and accepts the form's
fields through `ICompiledContentHost.Content`. The next two commands use
[SettingsSection.html](Forms/SettingsSection.html) or
[SettingsSection.xaml](Forms/SettingsSection.xaml) with the same linked CSS.
The build inserts the wrapper into the form. To try a compiled definition
alone, supply the project-relative path to a library's `SettingsSection.gubb`
instead of either source path. The form's markup and bindings stay the same.

For typed generated controls and a Restore defaults action that leaves Apply and Cancel behaviour intact, see the [advanced Preferences walkthrough](https://tomp502.github.io/Gubb/settings-advanced.html).
