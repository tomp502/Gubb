# SearchField and custom controls

Use a library component twice in one form and handle its events separately.
From the repository root with the .NET 10 SDK, run on Windows or in a Linux
Wayland session with Vulkan and a working driver.
See the [source build prerequisites](https://tomp502.github.io/Gubb/build-and-distribute.html#source-heading) for Win32 build tools.

[![SearchField in use](../../docs/assets/screenshots/14-searchfield-lit.png)](../../docs/assets/screenshots/14-searchfield-lit.png)

```sh
dotnet run --project samples/SearchField.Consumer
```

Click **Search** in **Shipping**, then **Next** in **Orders**. The result
changes from “Shipping search submitted.” to “Next order result”.
[Program.cs](Program.cs) selects the form. [SearchFieldForm.cs](SearchFieldForm.cs) connects both instances of the
[SearchField library](../SearchField.Library/README.md) in
[SearchFieldForm.html](SearchFieldForm.html). Append `-- --viewport-editor`
to add the optional editor. In `SearchFieldForm.cs`, change the text in
`shipping.Submitted`. Rebuild and click **Search** in **Shipping**.
The new message appears there and **Next** in **Orders** still reports
“Next order result”.

## Compare the component layouts

Try the [custom controls](../Gubb.CustomControls/README.md). Edit an
address or remove a tag. Choose one command for HTML, XAML or C#.

```sh
dotnet run --project samples/SearchField.Consumer -- --component-layout
dotnet run --project samples/SearchField.Consumer -p:GubbSampleMarkup=xaml -- --component-layout
dotnet run --project samples/SearchField.Consumer -- --component-layout-csharp
```

Compare [HTML](ComponentLayoutForm.html), [XAML](ComponentLayoutForm.xaml)
and [C#](ComponentLayoutForm.cs). The build property also selects
[SearchFieldForm.xaml](SearchFieldForm.xaml) for the default window.
The SearchField component keeps its own HTML in both cases.

To use the Gubb SDK, add its `packages` folder as a NuGet source alongside
NuGet.org. Pass `-p:GubbPackageVersion=VERSION` before `--`, replacing
`VERSION` with the exact SDK version. The [project](Gubb.SearchField.Consumer.csproj)
still builds both sample libraries from source. Set `GubbSearchFieldLibraryVersion`
or `GubbCustomControlsLibraryVersion` only if you have separately packaged
that library.

## Reuse the component

[Reuse SearchField in another form](https://tomp502.github.io/Gubb/reuse-search-field.html) shows component registration, generated controls and host-owned event handling.
