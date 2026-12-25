# Preferences

Edit a greeting, hint visibility and page size in a modal dialogue. The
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

The main and dialog forms are [Forms/Main/Form.html](Forms/Main/Form.html) and [Forms/Preferences/Form.html](Forms/Preferences/Form.html). Settings loading and refresh are in [MainForm.cs](MainForm.cs). Validation and saving are in [PreferencesDialog.cs](PreferencesDialog.cs). Both forms use [Forms/styles/preferences.css](Forms/styles/preferences.css).

For typed generated controls and a Restore defaults action that leaves Apply and Cancel behaviour intact, see the [advanced Preferences walkthrough](https://tomp502.github.io/Gubb/settings-advanced.html).
