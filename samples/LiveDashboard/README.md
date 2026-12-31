# Live Dashboard

Compare posting each price update separately with sending updates in
batches. The benchmark reports work done by the app and host. GPU time
and screen presentation are outside that measurement.

[![Live Dashboard with its price table](../../docs/assets/screenshots/72-live-dashboard.png)](../../docs/assets/screenshots/72-live-dashboard.png)

From the repository root, use the .NET 10 SDK. Choose HTML or XAML. Both
use Vulkan by default on Windows and Linux Wayland, so need a working driver.
See the [source build prerequisites](https://tomp502.github.io/Gubb/build-and-distribute.html#source-heading) for Win32 build tools.

```sh
dotnet run --project samples/LiveDashboard
dotnet run --project samples/XAMpLes/LiveDashboard
```

On Windows, append `-- --renderer <renderer>` to either command, replacing `<renderer>` with `gdi`, `d3d11`, `d3d12`, `opengl`, `software` or `vulkan`. The default remains Vulkan. Linux Wayland keeps its Vulkan default. It does not accept the Windows renderer selection option.
For a matched package build, add `-p:GubbUsePackages=true -p:GubbPackageVersion=<version>` before any `--` application arguments. Replace `<version>` with the SDK package version.

## Try it

Open **Benchmark Control Panel**, choose a workload and update mode, then press **Start**. Type in the main window while updates run to confirm that input remains available.

- The run lasts 30 seconds. **Start** stays disabled until it finishes.
- Closing the panel does not stop the run. Wait for it to finish or close the main application.
- Results are not saved automatically. After the run, open or reopen the panel and copy the text from **Latest receipt** if you need to keep it.

Run **One post per update** and **Bounded inbox (batch)** with the same
workload. Look for **Inbox drain** in the batch receipt. It shows the
number of slices, updates dequeued and updates abandoned.

In a disposable copy, change `MaxInboxItemsPerWake` in [Program.cs](Program.cs)
from `16` to `1`. Rebuild and repeat the batch run. `DrainInboxSlice` can
now dequeue at most one update in each slice, so the dequeued count can
never exceed the slice count. At the default of 16 it can process another
update only while the queue has work and less than 4 ms has elapsed since
the slice started. That time check happens between updates, so one update
can take a slice past 4 ms. The one-post route bypasses the inbox. Compare
these counts to understand the amount of work per callback, then restore
`16`.

The main layout is [dashboard.html](dashboard.html) with [dashboard.css](dashboard.css) and [dashboard.xaml](dashboard.xaml). Panel authoring is in [benchmark-panel.html](benchmark-panel.html) and [benchmark-panel.xaml](benchmark-panel.xaml). The timing tool is in [timing-monitor.html](timing-monitor.html) and [timing-monitor.xaml](timing-monitor.xaml). Host and renderer options are in [Program.cs](Program.cs). See [DashboardView.cs](DashboardView.cs) for the live updates and [PriceTable.cs](PriceTable.cs) for the table.
