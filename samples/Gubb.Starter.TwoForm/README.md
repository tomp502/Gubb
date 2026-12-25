# Two windows in one application

Compare an owned window with an independent one. Both use the same
Status form. The difference is which window, if any, you pass as its owner.

[![Counter window with options to open Status](../../docs/assets/screenshots/75-two-form.png)](../../docs/assets/screenshots/75-two-form.png)

Use the .NET 10 SDK and add the matching Gubb SDK's `packages` directory
as a NuGet source alongside NuGet.org. Run `dotnet run` in this folder
on Windows or `dotnet run -c WaylandDebug` in a Linux Wayland session
with Vulkan. You can also copy this folder on its own, keeping `Forms`
intact.

1. Choose **Open owned Status**, then close Counter. Status cancels the
   first attempt and Counter asks you to retry. Close Counter again and
   both windows close.
2. Run again and choose **Open independent Status**. Close Counter.
   The action button in Status still works. Close Status to exit.

Choose **Try Status with failing OnLoad** while Counter is open to see
how it catches a deliberate startup failure and stays usable.

[CounterForm.cs](CounterForm.cs) opens the windows and catches the load
error. [StatusForm.cs](StatusForm.cs) handles `CloseRequested`. The
[project](Gubb.Starter.TwoForm.csproj) gives [Counter](Forms/Counter/Form.html)
and [Status](Forms/Status/Form.html) distinct resource names even though
both files are called `Form.html`. They share [one stylesheet](Forms/styles/shared.css).
