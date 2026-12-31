# Gubb Paint

Paint is a small drawing app with a fixed 512 × 384 CPU pixel canvas. The Win32 and Wayland hosts use Vulkan by default. Windows also supports GDI. Changing the renderer keeps the same canvas and input handlers.

[![Paint brush controls and pixel canvas](../../docs/assets/screenshots/78-paint.png)](../../docs/assets/screenshots/78-paint.png)

From the repository root, use the .NET 10 SDK. Run on Windows or in a Linux
Wayland session. Vulkan runs need a working driver. See the [source build prerequisites](https://tomp502.github.io/Gubb/build-and-distribute.html#source-heading) for Win32 build tools.

```sh
dotnet run --project samples/Paint
```

For GDI on Windows, append `-- --renderer gdi`. The default frame is
Gubb-drawn with Vulkan and native with GDI. Choose a frame explicitly
with `--frame gubb`, `--frame native` or `--frame frameless` after `--`.

## Try it

Choose Pencil, a labelled colour and a brush width, then draw on the white canvas. **Clear** resets it. **Save BMP** writes `Gubb/Paint/painting.bmp` under the platform's local application data directory. The existing file is replaced only after the new bitmap is written successfully. The sample has no import or undo.

Change `value="4"` on `brush-width` in [paint.html](paint.html) to `8`.
Rebuild and draw with Pencil. The first stroke uses an 8 px brush.

The form and styles are [paint.html](paint.html) and [paint.css](paint.css). Input handling and the saved bitmap are in [Program.cs](Program.cs). The CPU canvas is presented by [PaintCanvasHost.cs](PaintCanvasHost.cs).
