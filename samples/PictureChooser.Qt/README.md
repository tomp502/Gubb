# Picture chooser

Follow a list selection into an image preview in `UpdatePreview`. The app starts with Landscape selected. Choose Portrait to replace the preview and show that image's pixel dimensions. Choose None to clear it. The images are supplied by the `.ui` file and displayed by Gubb's `ListBox` and `Image` controls. The selection handler is in [Program.cs](Program.cs).

[![Picture chooser with the selected preview](../../docs/assets/screenshots/77-picture-chooser-qt.png)](../../docs/assets/screenshots/77-picture-chooser-qt.png)

The project compiles [PictureChooser.ui](../Shared/PictureChooser/PictureChooser.ui) and [PictureChooser.css](../Shared/PictureChooser/PictureChooser.css) from the shared sample folder. The form uses a Qt Designer grid, list items, image paths and scaled image properties. `Gubb.Qt.Compiler` runs at build time. You can edit the grid visually in Qt Widgets Designer.

From the repository root with the .NET 10 SDK, run on Windows or in a Linux
Wayland session with Vulkan and a working driver.
See the [source build prerequisites](https://tomp502.github.io/Gubb/build-and-distribute.html#source-heading) for Win32 build tools.

```sh
dotnet run --project samples/PictureChooser.Qt
```

Change the text of the **Portrait** list item in `PictureChooser.ui`.
Keep the list item in the same position and rebuild. The new caption
still selects the portrait image. `OnLoad` takes the item from its
position and `UpdatePreview` compares the selected item with it.
