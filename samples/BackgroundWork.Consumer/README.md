# Background work consumer

Run a calculation on a worker and post its result to a window. Starting
another request cancels the old one. Only the latest result reaches the label.

[![Background Work calculation](../../docs/assets/screenshots/76-background-work.png)](../../docs/assets/screenshots/76-background-work.png)

Add the matching Gubb SDK's `packages` folder as a NuGet source alongside
NuGet.org. Use the .NET 10 SDK on Windows or in a Linux Wayland session
with Vulkan. Run from the repository root.

```sh
dotnet run --project samples/BackgroundWork.Consumer
```

Enter `10` and choose **Start**. The sum should be 55. Tick **Fail this
run deliberately** and start again. The error appears in the status line
and 55 stays visible. Untick the box and try **Cancel** during a run.

[Program.cs](Program.cs) opens the form. Try changing the completion
message in `ApplyOutcome`. Run the calculation for `10` again to see the
new status text beside the same result of 55.

The controls are authored in [BackgroundWork.html](BackgroundWork.html) and [BackgroundWork.css](BackgroundWork.css). Follow `RunWorkerAsync` and `ApplyOutcome` in [BackgroundWorkForm.cs](BackgroundWorkForm.cs).
