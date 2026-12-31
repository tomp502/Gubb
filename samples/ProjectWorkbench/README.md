# Project Workbench

Project Workbench opens a writable sample project and can inspect another folder as a read-only snapshot. The sample is created under the platform's local application data directory at `Gubb/ProjectWorkbench/SampleProject` and persists between runs.

[![Project Workbench with its file tree and editor](../../docs/assets/screenshots/11-workbench-overview.png)](../../docs/assets/screenshots/11-workbench-overview.png)

From the repository root, use the .NET 10 SDK. Run on Windows or in a Linux
Wayland session with Vulkan and a working driver.
See the [source build prerequisites](https://tomp502.github.io/Gubb/build-and-distribute.html#source-heading) for Win32 build tools.

```sh
dotnet run --project samples/ProjectWorkbench
dotnet run --project samples/ProjectWorkbench -- --native-folder-picker
```

To embed a different compiled form, pass `GubbWorkbenchFormResource` to build or publish. The supplied path must exist; a compiled `.gubb` file is embedded as `workbench.gubb` and bypasses normal source compilation. The Designer's Workbench Run uses the same property for its private `workbench.run.json` snapshot, which is embedded under a separate private name instead of the form resource. With no override, the project compiles `workbench.html` and `workbench.css` during the build.

For a matched package build, add `-p:GubbUsePackages=true -p:GubbPackageVersion=<version>` before any `--` application arguments. Replace `<version>` with the SDK package version.
The default **Open Folder** action uses Gubb's folder chooser. `--native-folder-picker` asks the selected host for its folder chooser. A host may report that provider as unsupported.

## Try it

Edit the disposable sample's `notes.txt` and press Ctrl+S. Use it for practice rather than real project data. **Open Folder** shows a read-only snapshot. **Open Sample** returns to the writable sample. Save or revert edits before switching to a folder. Ctrl+F opens Find. F3 and Shift+F3 move through matches.

Rename **Open Sample** in [workbench.html](workbench.html) and keep
`on-click="open-sample"`. Rebuild and open a read-only folder first.
The renamed button still returns you to the writable sample.

The form is [workbench.html](workbench.html) with [workbench.css](workbench.css). Startup, host selection and folder-picker choice are in [Program.cs](Program.cs). Sample files and read-only snapshots are handled by [SampleProject.cs](SampleProject.cs) and [ReadOnlyProjectFolder.cs](ReadOnlyProjectFolder.cs).
