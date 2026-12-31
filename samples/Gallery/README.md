# Gubb Control Gallery

Try a control, switch themes and compare its setup with the C# code
that uses it. Select **Rating** and click the fifth star. Switch between
HTML, XAML, Qt and C# under **Setup**. The live score stays at **5 of 5**.
Each **Copy** button copies the source in its own pane.

[![Gallery Rating showing three of five stars](../../docs/assets/screenshots/68-rating-gallery.png)](../../docs/assets/screenshots/68-rating-gallery.png)

Use the .NET 10 SDK on Windows or in a Linux Wayland session with Vulkan.
Run the following commands from the repository root.

## Standalone Gallery

Add the matching Gubb SDK's `packages` folder as a NuGet source alongside
NuGet.org. The [project](Gubb.Gallery.csproj) selects the platform package
and embeds the examples from `samples/Shared`. Keep those files alongside
the project when building. [Program.cs](Program.cs) opens the same shared Gallery as Playground.
The executable takes no arguments.

Use a matching SDK build for the Gallery. The shared Gallery and dialog
call `CompiledUiLoader.PrepareForRoot` with an embedded filename. The
released 0.8.2 packages lack that overload.

The binding example uses the generator from the matching SDK. Set
`GubbGenerateBindings` to `true` in a project that copies that example.
Replace `VERSION` below with the package version that matches these sources.

```sh
dotnet run --project samples/Gallery -p:GubbPackageVersion=VERSION
```

## Gallery in Playground

To build against the framework source, use the .NET 10 SDK. The Playground
also compiles its hosted triangle shaders and needs `glslc` on `PATH` or
via `VULKAN_SDK`. See the [source build prerequisites](https://tomp502.github.io/Gubb/build-and-distribute.html#source-heading) for Win32 build tools.
Vulkan runs need a working driver.

[![Playground Inspector showing the Alternate target button](../../docs/assets/screenshots/79-playground.png)](../../docs/assets/screenshots/79-playground.png)

```sh
dotnet run --project samples/Gubb.Playground.Win32 -- --combined-themes
dotnet run --project samples/Gubb.Playground.Wayland -- --combined-themes
```

Both hosts use [CustomCombined.html](../Shared/CombinedThemes/CustomCombined.html).
For Rating, compare its [XAML](../Shared/CombinedThemes/Rating.xaml)
and [Qt](../Shared/CombinedThemes/Rating.ui) setup. The usage pane shows
how `AttachGallerySamples` in [CombinedThemesFormSample.cs](../Shared/CombinedThemesFormSample.cs)
handles `ValueChanged` and updates the score label through `GalleryControls`.
For Button and the other examples, look in [GalleryExamples.cs](../Shared/GalleryExamples.cs).

To change the initial Rating, find `id="gallery-rating"` in
`CustomCombined.html` and change `value="3"` to `value="4"`. Rebuild and
open Rating. It starts at **4 of 5**. The Setup panel shows examples of how to create the control. Switching
panes leaves the live control and its value in place.

For a control that draws its own stars, see the separate
[custom RatingControl](../Gubb.CustomControls/README.md).
