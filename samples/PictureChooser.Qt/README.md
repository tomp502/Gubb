# Picture chooser

`../Shared/PictureChooser/PictureChooser.ui` uses a Qt Widgets Designer `.ui` file to author a Gubb form. The supported subset in this sample is a `QGridLayout`, a `QListWidget` with text items and `currentRow`, and `QLabel` text or PNG `pixmap` properties with `scaledContents`. The form embeds the two PNG files under `samples/Shared/Assets`; the preview starts on the landscape image and the thumbnails show their corresponding images.

The list offers Landscape, Portrait and None. Selecting either image updates the preview and its pixel dimensions. Selecting None clears the preview. Qt `QListWidget` compiles to Gubb `ListBox`, and a `QLabel` with a `pixmap` compiles to Gubb `Image`; the preview and thumbnails use Gubb's drawn controls and the application has no Qt runtime dependency. This sample does not imply general Qt Widgets support.

Build the source project with `dotnet build samples/PictureChooser.Qt/Gubb.PictureChooser.Qt.csproj`. The sample uses the same local source compiler target and package references as the other Qt form samples.
