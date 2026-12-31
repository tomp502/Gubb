# Settings in the console

Watch how an application combines defaults with saved overrides. From
the repository root, run this console app with the .NET 10 SDK on Windows
or Linux. Pick a fresh filename. The app prints its full path on startup.

```sh
dotnet run --project samples/Gubb.Settings.Sample -- demo demo.settings.json
```

At the prompt, enter these commands one at a time.

```text
page 30
save
remove pageSize
save
quit
```

`page 30` changes only the pending value. The first save reloads the
file, so `saved` and `effective` both show 30. Removing the override
and saving restores the default of 20. Use `load` to discard unsaved
edits.

The first argument is the application ID and the second selects the file.
Omit both to use the sample’s default per-user settings location.

[Program.cs](Program.cs) defines the defaults and checks the page size
before saving. Change the default `pageSize` from `20L` to `25L`, then
repeat the exercise with a fresh filename. The second save now shows an
effective page size of 25. [Preferences](../Preferences/README.md) shows the same
idea in a desktop form.
