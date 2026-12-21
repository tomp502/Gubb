# Gubb Paint

A drawing prototype for Win32 and native Wayland using Gubb-drawn controls and a fixed 512 × 384 CPU pixel canvas. Vulkan is the default renderer and draws grouped clear rectangles. On Win32, pass `--renderer gdi` to present the same Paint canvas and controls through the GDI renderer. Both modes use the same Paint actions, pointer handlers, authored form and layout.

## Build and run

From the repository root:

```powershell
dotnet build samples/Paint/Gubb.Paint.csproj -c Release -r win-x64 --self-contained false
dotnet run --project samples/Paint/Gubb.Paint.csproj -c Release -r win-x64
dotnet run --project samples/Paint/Gubb.Paint.csproj -c Release -r win-x64 -- --renderer gdi
dotnet run --project samples/Paint/Gubb.Paint.csproj -c Release -r win-x64 -- --renderer vulkan
```

The app uses the Gubb Light theme. Choose Pencil or Eraser, select one of the labelled palette buttons, set brush width with the slider, then draw on the white canvas. Clear resets the canvas. Save BMP writes a 24-bit bitmap to `%LOCALAPPDATA%\Gubb\Paint\painting.bmp`, replacing the previous file. The existing painting is replaced only after the full BMP write succeeds, so a failed save preserves it. The preset path avoids a file dialog and does not provide import or undo.

The toolbar, brush row, palette slot, canvas frame and status layout are authored in `paint.html` and `paint.css`. A normal build compiles these sources into the intermediate directory and embeds `Gubb.Paint.paint.gubb`; Visual Studio Build/F5 and CLI build/publish use the same route. The tracked `paint.gubb` remains a snapshot for existing fixtures. To manually regenerate it for inspection or fixture updates, run from the repository root:

```powershell
dotnet run --project tools/Gubb.Build/Gubb.Build.csproj -c Release -- compile-html samples/Paint/paint.html samples/Paint/paint.gubb --no-source-map --document-id samples/Paint/paint.html --css samples/Paint/paint.css samples/Paint/paint.css
```

C# keeps the button actions, brush-width `ValueChanged` handling, six swatch controls and their colours, status updates, canvas pixels and pointer drawing. It attaches the swatches to the authored palette slot and the selected renderer's canvas control to the canvas frame. HTML supplies the four button callback keys; it does not create or configure the renderer canvas.
