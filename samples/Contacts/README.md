# Contacts

See how a bound ListBox tracks the selected contact when two rows have the
same name. The list builds each row from a template. The editor works on a draft.

[![Contacts list and selected contact](../../docs/assets/screenshots/64-contacts.png)](../../docs/assets/screenshots/64-contacts.png)

From the repository root, use the .NET 10 SDK. Windows uses GDI. On Linux
run in a Wayland session with Vulkan and a working driver.
See the [source build prerequisites](https://tomp502.github.io/Gubb/build-and-distribute.html#source-heading) for Win32 build tools.

```sh
dotnet run --project samples/Contacts
```

## Try it

Select the second **Alex Morgan**. Check the address is `alex.second@example.test`,
choose **Edit**, change the name and choose **Save**. Only that contact's
row and details should update. Press F6 to switch between the default and
compact styles in the list and editor.

Try changing `ContactsViewModel.EditCaption` in
[ContactsForm.cs](ContactsForm.cs). The empty **Edit** button in
[Form.html](Form.html) gets its visible text from `bind-caption="EditCaption"`.
Keep the button ID and command binding. Rebuild, select the second Alex Morgan
and click the renamed button. It still opens the editor for that contact.

[Program.cs](Program.cs) starts the application. The list and template names are in [Form.html](Form.html) and [ContactCard.html](ContactCard.html). The editor is [EditForm.html](EditForm.html). C# commands and shared F6 handling are in [ContactsForm.cs](ContactsForm.cs). The card and form styles are in [ContactCard.css](ContactCard.css) and [Form.css](Form.css).

## Control access and binding

In `OnLoad`, `new ContactsControls(Instance)` gives C# typed access to
controls such as `controls.Appearance`. Its Click handler toggles the style.
`Own(ContactsFormView.Bind(Instance, model))` connects the list, selection
and commands declared in the HTML and disconnects them when the form closes.

The editor uses `EditFormControls` and `EditFormView` in the same way.
Change a field and choose **Cancel**. The editor discards its draft and the
selected contact keeps its original details.

## Using the SDK packages

Add the matching SDK's `packages` folder as a NuGet source alongside
NuGet.org. Add `-p:GubbUsePackages=true` and `-p:GubbPackageVersion=VERSION`
to the run command, replacing `VERSION` with the exact SDK version.
The platform package supplies the notification generator in this mode.
