# Live Dashboard

Live Dashboard displays a changing price table and a benchmark panel. The main window keeps the sample feed and controls; the panel selects a workload, starts or cancels a run and displays its result. The update modes show one UI post per update or a bounded batch. Results describe the sample run and host draw calls; they do not measure GPU execution or screen presentation.

The source form is [dashboard.html](dashboard.html) with [dashboard.css](dashboard.css). The benchmark panel is [benchmark-panel.html](benchmark-panel.html) and [benchmark-panel.css](benchmark-panel.css). C# application behaviour and the two windows are in [Program.cs](Program.cs) and [DashboardView.cs](DashboardView.cs).

## Build and run

Build from the repository root with the .NET 10 SDK and Vulkan SDK installed. The form compiler uses `glslc` from `VULKAN_SDK` or `PATH`.

On Windows, run with the default Vulkan renderer:

```powershell
dotnet run --project samples/LiveDashboard/Gubb.LiveDashboard.csproj -c Release -r win-x64
```

To choose GDI on Windows:

```powershell
dotnet run --project samples/LiveDashboard/Gubb.LiveDashboard.csproj -c Release -r win-x64 -- --renderer gdi
```

On Linux, run the Wayland target in a local Wayland session:

```sh
dotnet run --project samples/LiveDashboard/Gubb.LiveDashboard.csproj -c Release -r linux-x64
```

## Try the sample

Open **Benchmark Control Panel**, select a workload and update mode, then press **Start**. Toggle motion and price flashes to change the visible sample while it runs. Type in the main window to check that ordinary input remains available during updates. A completed run is shown in the panel; cancelling or closing the main window ends the current run.

Change the sample data in `DashboardView.cs` or the presentation in `dashboard.css`. For general layout and control details, use the public [DataGrid guide](https://tomp502.github.io/Gubb/data-grid.html) and [layout guide](https://tomp502.github.io/Gubb/layout.html).
