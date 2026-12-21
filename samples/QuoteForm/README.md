# Quote form samples

The three projects use one visible HTML partial, [QuoteFields.html](../Shared/QuoteForm/QuoteFields.html), and one stylesheet, [QuoteForm.css](../Shared/QuoteForm/QuoteForm.css). Each has a short entry wrapper: [Direct](../Shared/QuoteForm/QuoteForm.Direct.html), [MVC](../Shared/QuoteForm/QuoteForm.Mvc.html) or [MVVM](../Shared/QuoteForm/QuoteForm.Mvvm.html). Build and Publish compile the selected wrapper, its partial and linked CSS into each project's intermediate directory before embedding it. The shared target registers those inputs so Visual Studio's fast up-to-date check sees edits before F5. The projects keep their existing resource names and separate code patterns. Quantity starts at 1. Gift wrap is unchecked. Each item costs £10, gift wrap adds £3 once, and quantity accepts whole numbers from 1 to 99. Invalid or unfinished input clears the total. Reset restores both inputs.

For a source build of Direct or MVVM with XAML, add `-p:GubbSampleMarkup=xaml`. [Direct](../Shared/QuoteForm/QuoteForm.Direct.xaml) and [MVVM](../Shared/QuoteForm/QuoteForm.Mvvm.xaml) include the same [fields](../Shared/QuoteForm/QuoteFields.Mvvm.xaml). Only MVVM selects a model for the fields. Direct keeps its C# event handlers. MVC uses HTML.

| Project | Code path | Trade-off |
| --- | --- | --- |
| Direct | [Program.cs](../QuoteForm.Direct/Program.cs) | Events read controls and update labels in one place. Event handlers also hold presentation logic. |
| MVC | [Program.cs](../QuoteForm.Mvc/Program.cs) | A controller and plain C# model separate calculations from the Gubb view. The view exposes a small event surface. |
| MVVM | [Program.cs](../QuoteForm.Mvvm/Program.cs) | HTML declares two-way input bindings and one-way result bindings; a generated helper connects the Gubb-free ViewModel. C# still owns Reset and its event lifetime. |

The shared partial declares `QuantityDraft` and `AddGiftWrap` as two-way bindings and `TotalText` and `ValidationMessage` as one-way bindings. Direct and MVC include it without opting into model binding, so their controls remain connected by their own event/controller code. MVVM declares `QuoteViewModel` on the form and opts the same partial into binding through its `Self` property. Its build generates `QuoteFormBindings` under `obj`; no generated helper is checked in.

## Visual Studio

Open any of the three project files in the checkout and select its `Project`
launch profile for the default Win32 source build. Build/F5 compiles the shared
entry wrapper, partial and CSS into that project's `obj` directory before the
form is embedded. `WaylandDebug` selects the source
Wayland route. Run the built application in a local Wayland session with the native Linux runner; see the
For IDE setup, see the public [first application guide](https://tomp502.github.io/Gubb/first-application.html).

The project files also support a package-only copy-out route described below.
After copying the listed project, C# and `Forms` inputs, the absence of the
canonical `samples/Shared/QuoteForm` source makes the copied project select
matched kit `0.8.1` by default. Its `Project` profile uses the
Windows package; choose `WaylandDebug` and run it in a local Wayland session. Set
`GubbPackageVersion` explicitly only when comparing another matched kit.

## Build and publish

By default the projects reference the matching source projects and build the checkout's `Gubb.Build` project as an MSBuild dependency. Each ordinary Build or Publish compiles the shared form into the project's `obj` directory. The generated file is not source-controlled; edits to the HTML, CSS or imported CSS are picked up on the next build.

On Windows x64, publish all three as Win32 applications:

```powershell
$env:GUBB_PACKAGE_FEED = Read-Host 'Path to the selected matched package feed'
$apps = @('Direct', 'Mvc', 'Mvvm')
foreach ($app in $apps) {
  dotnet publish "samples/QuoteForm.$app/Gubb.QuoteForm.$app.csproj" -c Release -r win-x64 --self-contained false -p:GubbQuotePlatform=Win32 -p:RestoreAdditionalProjectSources=$env:GUBB_PACKAGE_FEED -o "artifacts/publish/quote-form/win32/$app"
}
```

On Linux x64, publish all three as Wayland applications:

```sh
export GUBB_PACKAGE_FEED=/path/to/extracted-sdk/packages
for app in Direct Mvc Mvvm; do
  dotnet publish "samples/QuoteForm.$app/Gubb.QuoteForm.$app.csproj" -c Release -r linux-x64 --self-contained false -p:GubbQuotePlatform=Wayland -p:RestoreAdditionalProjectSources="$GUBB_PACKAGE_FEED" -o "artifacts/publish/quote-form/wayland/$app"
done
```

The Windows launch names are `Gubb.QuoteForm.Direct.exe`, `Gubb.QuoteForm.Mvc.exe` and `Gubb.QuoteForm.Mvvm.exe`. Linux publishes use the same names without `.exe`. These are builds and publishes only. Run each on its target OS for native acceptance.

### Package-only copy-out

The checkout keeps one canonical authoring set under `samples/Shared/QuoteForm`. For a package consumer, copy each project directory, all three HTML entry wrappers, `QuoteFields.html` and `QuoteForm.css` into each project's `Forms` directory, and place `QuotePricing.cs` at the project root. The MVVM project also needs the shared `QuoteViewModel.cs` at its root. Each project selects its wrapper and compiles it and the shared partial with the package compiler; only MVVM requests a generated binding helper. No shared-folder path, local tool manifest or checked-in `.gubb` file is needed.

The following PowerShell route stages all three consumers outside the checkout. Register the extracted SDK's `packages` directory as a NuGet source, keep NuGet.org enabled for dependencies, and use matching versions for the runtime and form compiler:

```powershell
$env:GUBB_PACKAGE_FEED = Read-Host 'Path to the selected matched package feed'
$copyRoot = Join-Path ([IO.Path]::GetTempPath()) ("gubb-quote-consumer-" + [guid]::NewGuid().ToString('N'))
$apps = @('Direct', 'Mvc', 'Mvvm')
foreach ($app in $apps) {
  $projectDir = Join-Path $copyRoot "samples/QuoteForm.$app"
  New-Item -ItemType Directory -Force (Join-Path $projectDir 'Forms'), (Join-Path $projectDir 'Properties') | Out-Null
  Copy-Item "samples/QuoteForm.$app/Gubb.QuoteForm.$app.csproj", "samples/QuoteForm.$app/Program.cs" $projectDir
  Copy-Item "samples/QuoteForm.$app/Properties/launchSettings.json" (Join-Path $projectDir 'Properties')
  Copy-Item samples/Shared/QuoteForm/QuoteForm.Direct.html, samples/Shared/QuoteForm/QuoteForm.Mvc.html, samples/Shared/QuoteForm/QuoteForm.Mvvm.html, samples/Shared/QuoteForm/QuoteFields.html, samples/Shared/QuoteForm/QuoteForm.css (Join-Path $projectDir 'Forms')
  Copy-Item samples/Shared/QuoteForm/QuotePricing.cs $projectDir
  if ($app -eq 'Mvvm') { Copy-Item samples/Shared/QuoteForm/QuoteViewModel.cs $projectDir }
}
foreach ($app in $apps) {
  $project = Join-Path $copyRoot "samples/QuoteForm.$app/Gubb.QuoteForm.$app.csproj"
  dotnet restore $project -p:GubbQuotePlatform=Win32
  dotnet build $project -p:GubbQuotePlatform=Win32
  dotnet publish $project -c Release -r win-x64 --self-contained false -p:GubbQuotePlatform=Win32 -o (Join-Path $copyRoot "out/$app")
}
```

For Linux x64, copy the same inputs and set the Wayland target:

```sh
export GUBB_PACKAGE_FEED=/path/to/the/selected/matched/package-feed
copyRoot=$(mktemp -d)
for app in Direct Mvc Mvvm; do
  projectDir="$copyRoot/samples/QuoteForm.$app"
  mkdir -p "$projectDir/Forms" "$projectDir/Properties"
  cp "samples/QuoteForm.$app/Gubb.QuoteForm.$app.csproj" "samples/QuoteForm.$app/Program.cs" "$projectDir/"
  cp "samples/QuoteForm.$app/Properties/launchSettings.json" "$projectDir/Properties/"
  cp samples/Shared/QuoteForm/QuoteForm.Direct.html samples/Shared/QuoteForm/QuoteForm.Mvc.html samples/Shared/QuoteForm/QuoteForm.Mvvm.html samples/Shared/QuoteForm/QuoteFields.html samples/Shared/QuoteForm/QuoteForm.css "$projectDir/Forms/"
  cp samples/Shared/QuoteForm/QuotePricing.cs "$projectDir/"
  if [ "$app" = Mvvm ]; then cp samples/Shared/QuoteForm/QuoteViewModel.cs "$projectDir/"; fi
  project="$projectDir/Gubb.QuoteForm.$app.csproj"
  dotnet restore "$project" -p:GubbQuotePlatform=Wayland
  dotnet build "$project" -p:GubbQuotePlatform=Wayland
  dotnet publish "$project" -c Release -r linux-x64 --self-contained false -p:GubbQuotePlatform=Wayland -o "$copyRoot/out/$app"
done
```

The package compiler produces each project's resource using its existing manifest name. Edit the selected `Forms/QuoteForm.Direct.html`, `Forms/QuoteForm.Mvc.html` or `Forms/QuoteForm.Mvvm.html`, together with `Forms/QuoteFields.html` and `Forms/QuoteForm.css`, to change the application; keep the shared checkout sources canonical for normal source-project builds.
