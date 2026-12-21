# Gubb Project Workbench

A project browsing and editing prototype using Gubb-drawn controls and the Vulkan renderer. It runs through Win32 on Windows and Wayland on Linux. It starts with a writable sample project. Folders selected with Open Folder are shown as read-only snapshots.

## Build requirements

The repository uses stable SDK `10.0.401` or a later patch in that feature band. The Vulkan renderer needs the Vulkan SDK's `glslc` compiler, available through `VULKAN_SDK` or `PATH`. MSBuild also accepts an optional explicit override with `-p:GubbShaderCompiler=<path>`. Running the published app requires the Vulkan loader and a compatible Vulkan driver.

The project defaults to `net10.0-windows` on Windows and `net10.0` elsewhere. It builds as a GUI executable on Windows and a console-subsystem executable on Linux. `win-x64` selects the Windows target; `linux-x64` selects the Wayland target, including when cross-publishing from Windows. Framework-dependent publishes require the .NET 10 runtime on the target machine.

## Authored UI

`workbench.html` and its relative stylesheet `workbench.css` are the authoring sources. A normal build compiles them into the intermediate directory and embeds the form as `Gubb.ProjectWorkbench.workbench.gubb`; Visual Studio Build/F5 and CLI build/publish use this route. The tracked `workbench.gubb` remains a snapshot for existing fixtures. To manually regenerate that snapshot for inspection or fixture updates, run from the repository root:

```powershell
dotnet run --project tools/Gubb.Build/Gubb.Build.csproj -c Release -- compile-html samples/ProjectWorkbench/workbench.html samples/ProjectWorkbench/workbench.gubb --no-source-map --document-id samples/ProjectWorkbench/workbench.html --css samples/ProjectWorkbench/workbench.css samples/ProjectWorkbench/workbench.css
```

To embed a different compiled form, pass `GubbWorkbenchFormResource` to build or publish. The supplied path must exist; it is embedded as `Gubb.ProjectWorkbench.workbench.gubb` and bypasses normal source compilation. With no override, the project compiles `workbench.html` and `workbench.css` during the build.

```powershell
dotnet publish samples/ProjectWorkbench/Gubb.ProjectWorkbench.csproj -c Release -r win-x64 --self-contained false -p:GubbWorkbenchFormResource="C:\absolute\path\workbench.gubb"
# For a Wayland publish, replace win-x64 with linux-x64.
```

## Publish and run

From the repository root, publish to a unique, fresh directory under the system temporary directory.

```powershell
$publishDir = Join-Path ([IO.Path]::GetTempPath()) ("Gubb-ProjectWorkbench-" + [Guid]::NewGuid().ToString("N"))
dotnet publish samples/ProjectWorkbench/Gubb.ProjectWorkbench.csproj -c Release -r win-x64 --self-contained false -o $publishDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }
Push-Location -LiteralPath $publishDir -ErrorAction Stop
try {
    .\Gubb.ProjectWorkbench.exe
}
finally {
    Pop-Location
}
```

For a Linux x64 Wayland publish, use `-r linux-x64`; the published executable is
`Gubb.ProjectWorkbench` and must be run in a Wayland desktop session.

## Sample behaviour

At startup the app provisions a writable sample under the platform's local application data directory at `Gubb/ProjectWorkbench/SampleProject`. It contains `notes.txt` and `docs/overview.txt`; the sample persists between runs and is not automatically cleaned up. This project data is separate from the app's settings. Open Folder uses the Gubb-drawn folder chooser by default and loads a read-only snapshot. Pass `--native-folder-picker` to request the platform folder chooser instead; this selects folders only, not files. Its folders are navigation labels and do not open as files; files in the snapshot cannot be edited or saved. Open Folder refuses to switch away from a modified sample until it is saved or reverted. Cancel Scan appears while a folder listing is running; it requests cancellation, and the current view stays open while the scan finishes cancelling. Open Sample returns from a folder snapshot to the writable sample and reopens the last selected sample file (default `notes.txt`); if that file cannot be read, the current view remains open. Save and Revert apply only to the sample.

The tree selection can move through folders while a document is open. A folder shows navigation guidance; it does not replace the editor contents. Selecting the open file again leaves its text, caret and undo history alone. Selecting a different file while a sample draft is modified asks Save, Discard or Cancel. Save writes the current sample file before opening the selected file. Discard leaves the sample file unchanged and opens the target only after it has been read successfully; if reading fails, the saved baseline and editor remain open. Cancel keeps the current file and draft active. Closing with a modified sample draft asks the same choices: Save writes the file and requests an ordinary close, Discard closes without writing, and Cancel keeps the window open. Other close handlers can still refuse a close after Save or Discard.

Ctrl+S saves a modified sample file. Ctrl+F opens Find. F3 searches for the next match and Shift+F3 the previous match; either opens the Find bar with an empty query if it is closed, and otherwise searches with the current query, wrapping at the document ends. Find reports “Match found.” or “No match.” while keeping the full query in the Find field.

The app saves two preferences after the window loop exits normally, and only when they have changed: the Explorer pane width and the last selected sample file. Folder-snapshot selection is not persisted. `SettingsLocation.UserConfiguration` stores these settings under LocalApplicationData on Windows. On Linux it uses an absolute `XDG_CONFIG_HOME`, or falls back to `~/.config` when `XDG_CONFIG_HOME` is unset, empty, or relative. The settings file is `gubb.project-workbench/settings.json` beneath that configuration directory; it is not stored beside the sample project.
