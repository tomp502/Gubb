# Hello World

See what it takes to open a Gubb window with a compiled form. From the
repository root, use the .NET 10 SDK on Windows or in a Linux Wayland
session with a working Vulkan driver.
See the [source build prerequisites](https://tomp502.github.io/Gubb/build-and-distribute.html#source-heading) for Win32 build tools.

[![Hello World blank window](../../docs/assets/screenshots/74-hello-world.png)](../../docs/assets/screenshots/74-hello-world.png)

```sh
dotnet run --project samples/Gubb.HelloWorld
```

The blank 640 × 400 window is intentional. Change the title in
[HelloForm.cs](HelloForm.cs), then run again. [Program.cs](Program.cs)
hands the form to `GubbApplication.Run`, which opens the window and runs
its event loop until the window closes. [Form.html](Form.html) supplies the empty content and
links [Form.css](Form.css). The build embeds the compiled `Form.gubb`
resource named in the `UiForm` constructor. For a first click handler, go
on to the [desktop starter](../Gubb.Starter/README.md).

To start a separate app, copy this directory without `bin` or `obj`. Add
the matching Gubb SDK's `packages` folder as a NuGet source and keep NuGet.org
enabled. Set `GubbUsePackages` to `true` in the [project](Gubb.HelloWorld.csproj)
and check that `GubbPackageVersion` matches the SDK. Run `dotnet run` in the
copy. The project picks Win32 on Windows and Wayland on Linux.
