# Contacts compiled template sample

Contacts compiles `ContactCard.html` and its CSS into one embedded `ContactCard.gubb`. The form names that file on the ListBox and details card, then declares typed bindings for the contact collection, selected contact and commands. The compiler resolves the card fields and generates `ContactsFormBindings`; the form attaches it with one `Own(ContactsFormBindings.Attach(Instance, model))` call. The same asset supplies a separate details instance. ListBox keeps whole-row selection, keyboard, type-ahead, search text, accessibility, checks and scrolling.

Edit is independently bound to its caption, enabled state, generated command and selected-contact parameter. The notification generator supplies `INotifyPropertyChanged` for the contact and view-model properties and generates Add, Edit, Remove and Move commands from their methods. Add is always available. Edit, Remove and Move use `CanEdit`, which follows selection. The view model still owns collection changes, selection and the modal edit callback, including rejecting an Edit request for a contact that is no longer selected. Gubb owns ListBox rows, the details card and subscriptions. Two contacts share a name to show why selection follows the item model rather than its caption.

The edit form declares its own model and binds Name, Email and Telephone in both directions. `EditFormBindings.Attach` owns those bindings and the Save and Cancel commands. Saving trims the name and shows a validation message when it is blank. It updates the original contact only when the modal close request succeeds. Cancel and normal close discard the draft. Save and Cancel remain the form's default and cancel buttons. The existing field IDs, labels, styling and 4096-character limits remain in the markup.

## Build from source

The default project route references the source projects and compiles all three form resources during the build. Windows selects Win32 with GDI; the Wayland target uses the normal Wayland renderer.

```powershell
dotnet build samples/Contacts/Gubb.Contacts.csproj -c Release -p:GubbContactsPlatform=Win32
dotnet build samples/Contacts/Gubb.Contacts.csproj -c Release -p:GubbContactsPlatform=Wayland -r linux-x64
```

Run the Wayland app directly in a local Wayland session. These builds do not establish desktop interaction or native Wayland runtime behaviour.

## Package route

A package build must name an exact version whose compiler and runtime packages contain these APIs and come from the same matched current kit. The sample still uses the notification analyser from this source tree at build time. There is no default version for the package route:

```powershell
dotnet build samples/Contacts/Gubb.Contacts.csproj -p:GubbUsePackages=true -p:GubbPackageVersion=<matched-version> -p:GubbContactsPlatform=Win32
```

The package route has not been verified for this batch.

See the public [components guide](https://tomp502.github.io/Gubb/components.html) for the compiled template and ownership examples.
