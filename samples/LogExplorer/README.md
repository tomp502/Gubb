# Log Explorer

Follow a UTF-8 log as lines arrive. The reader opens the file for reading
only and retains the latest 10,000 records in memory. Append to the same
open file to add records. If the file is replaced, choose **Open…** again
to follow the replacement.

[![Log Explorer with a selected record](../../docs/assets/screenshots/67-log-explorer.png)](../../docs/assets/screenshots/67-log-explorer.png)

This is a package-only sample. Add the matching Gubb SDK's `packages`
folder as a NuGet source alongside NuGet.org. Use the .NET 10 SDK on
Windows or in a Linux Wayland session with Vulkan. Run from the repository
root. To use a different matched SDK version, pass
`-p:GubbPackageVersion=<version>` to the command, replacing `<version>` with
the package version.

```sh
dotnet run --project samples/LogExplorer
```

First filter the fictional rows by severity or search for text in a whole
record. Select a row to see the original line in the details editor.

To try a file, choose **Open…** and select a `.log` or `.txt` file. Append
this line in another editor with tabs between fields and a newline at the end.

```text
2026-01-15T10:30:00Z	Info	Orders	Parcel collected
```

With filters cleared, choose **Go to latest**. The message should be
`Parcel collected`. A line that fails to parse appears as **Raw line**.

[Program.cs](Program.cs) opens the view. Try changing `Parcel collected`
to `Parcel delivered` in a second appended record. With filters cleared
and **Go to latest** selected, the new message appears at the end.

The authored layout is [LogExplorer.html](LogExplorer.html) and [LogExplorer.css](LogExplorer.css). File selection, filtering and record details are in [LogExplorerView.cs](LogExplorerView.cs).
