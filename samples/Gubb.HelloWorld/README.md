# Hello World

See what it takes to open a Gubb window with a compiled form. From the
repository root, use the .NET 10 SDK on Windows or in a Linux Wayland
session with Vulkan available. The source build needs `glslc` on `PATH`
or via `VULKAN_SDK`.

[![Hello World blank window](../../docs/assets/screenshots/74-hello-world.png)](../../docs/assets/screenshots/74-hello-world.png)

```sh
dotnet run --project samples/Gubb.HelloWorld
```

The blank 640 × 400 window is intentional. Change the title in
[HelloForm.cs](HelloForm.cs), then run again. [Program.cs](Program.cs)
starts the form. [Form.html](Form.html) supplies the empty content and
links [Form.css](Form.css). The build compiles both into the app.

To start a separate app, copy this directory without `bin` or `obj`. Add
the matching Gubb SDK's `packages` folder as a NuGet source and keep NuGet.org
enabled. Set `GubbUsePackages` to `true` in the [project](Gubb.HelloWorld.csproj)
and check that `GubbPackageVersion` matches the SDK. Run `dotnet run` in the
copy. The project picks Win32 on Windows and Wayland on Linux.
