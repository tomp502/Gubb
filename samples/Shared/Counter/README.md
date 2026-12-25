# Counter in HTML and XAML

Compare three ways to lay out the same button and label without changing
the C# click handler. From the repository root with the .NET 10 SDK,
choose the command for your desktop. The source build compiles shaders
with `glslc` from `VULKAN_SDK` or `PATH`, even if you run with GDI.

[![Counter showing 8](../../../docs/assets/screenshots/25-counter-count-8.png)](../../../docs/assets/screenshots/25-counter-count-8.png)

**Windows**

```sh
dotnet run --project samples/Gubb.Counter.Win32 -- --ui html
```

**Linux in a Wayland session**

```sh
dotnet run --project samples/Gubb.Counter.Wayland -- --ui xaml
```

Both hosts use Vulkan by default. On Windows you can add `--renderer gdi`
after the `--` separator. Both accept `--frame native`, `--frame gubb`
(the default) or `--frame frameless`.

Click **Increment** twice. [CounterForm.cs](CounterForm.cs) sets the count
to 7 in `OnLoad`, then updates it to 8 and 9. The project generates
`CounterControls` from the HTML. All three forms keep the same `count`
and `increment` names so the same handler works with each one.

Change `--ui` and run again. [HTML](CounterForm.html) is the default.
[XAML](CounterForm.xaml) uses the same [CSS](CounterForm.css). Try
`--ui mixed` and hover over the button. [The mixed form](CounterForm.Mixed.xaml)
combines XAML resource setters and local attributes with a CSS hover rule.

## Copy one host out of the repository

Copy the [Win32](../../Gubb.Counter.Win32/Gubb.Counter.Win32.csproj) or
[Wayland](../../Gubb.Counter.Wayland/Gubb.Counter.Wayland.csproj) project
directory without `bin` or `obj`. Put `CounterForm.cs` beside its project
file and copy `CounterForm.html` and `CounterForm.css` into a new `Forms`
folder there. Copy both XAML files into `Forms` too if you want all three
choices.

Without the shared source directory, the project uses the Gubb package
version in its project file. Add the matching SDK's `packages` directory
as a NuGet source alongside NuGet.org, then run `dotnet run` in the copy.
