using System.Reflection;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Hosting.Vulkan;
#if WINDOWS
using Gubb.Hosting.Win32;
#else
using Gubb.Hosting.Wayland;
#endif
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Themes;
using Gubb.Ui;
using Silk.NET.Vulkan;

namespace Gubb.Paint;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (!TrySelectOptions(args, out bool useGdi, out UiFrameMode frame, out string? optionError))
        {
            Console.Error.WriteLine($"{optionError} Usage: Paint [--renderer gdi|vulkan] [--frame native|gubb|frameless]");
            return 2;
        }
        PaintApplication? app = null;
        UiContext? context = null;
        int exitCode = 1;
        bool contextDisposed = true;
        try
        {
            app = new PaintApplication(useGdi);
#if WINDOWS
            context = Win32Hosting.CreateContext(useGdi ? Win32Hosting.CreateGdiRendering() : VulkanHosting.CreateRendering(),
                new UiContextOptions());
#else
            context = WaylandHosting.CreateContext(VulkanHosting.CreateRendering(), new UiContextOptions());
#endif
            UiWindow window = context.OpenWindow(UiContent.Automatic(app.Root), new UiWindowOptions(useGdi ? "Gubb Paint (GDI)" : "Gubb Paint (Vulkan)", 584, 660,
                Frame: frame)
            {
                MinimumContentWidth = 584,
                MinimumContentHeight = 640
            });
            using var testing = GubbTestHost.ConnectIfRequested(window);
            context.Run();
            exitCode = 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
        }
        finally
        {
            if (context is not null)
            {
                contextDisposed = false;
                try { context.Dispose(); contextDisposed = true; }
                catch (Exception error) { Console.Error.WriteLine(error); exitCode = 1; }
            }
            if (contextDisposed)
            {
                try { app?.Dispose(); }
                catch (Exception error) { Console.Error.WriteLine(error); exitCode = 1; }
            }
        }
        return exitCode;
    }

    private static bool TrySelectOptions(string[] args, out bool useGdi, out UiFrameMode frame, out string? error)
    {
        useGdi = false;
        frame = UiFrameMode.GubbDrawn;
        string? renderer = null;
        UiFrameMode? selectedFrame = null;
        error = null;

        for (int i = 0; i < args.Length; i++)
        {
            string option = args[i];
            bool isRenderer = StringComparer.OrdinalIgnoreCase.Equals(option, "--renderer");
            bool isFrame = StringComparer.OrdinalIgnoreCase.Equals(option, "--frame");
            if (!isRenderer && !isFrame)
            {
                error = $"Unknown option '{option}'.";
                return false;
            }

            if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                error = $"{option} requires a value.";
                return false;
            }

            string value = args[++i];
            if (isRenderer)
            {
                if (renderer is not null)
                {
                    error = "--renderer may be specified once.";
                    return false;
                }
                if (StringComparer.OrdinalIgnoreCase.Equals(value, "gdi"))
                    renderer = "gdi";
                else if (StringComparer.OrdinalIgnoreCase.Equals(value, "vulkan"))
                    renderer = "vulkan";
                else
                {
                    error = $"Unsupported renderer '{value}'. Choose 'gdi' or 'vulkan'.";
                    return false;
                }
            }
            else
            {
                if (selectedFrame.HasValue)
                {
                    error = "--frame may be specified once.";
                    return false;
                }
                selectedFrame = StringComparer.OrdinalIgnoreCase.Equals(value, "native") ? UiFrameMode.Native :
                    StringComparer.OrdinalIgnoreCase.Equals(value, "gubb") ? UiFrameMode.GubbDrawn :
                    StringComparer.OrdinalIgnoreCase.Equals(value, "frameless") ? UiFrameMode.Frameless : null;
                if (!selectedFrame.HasValue)
                {
                    error = $"Unsupported frame '{value}'. Choose 'native', 'gubb' or 'frameless'.";
                    return false;
                }
            }
        }

#if !WINDOWS
        if (renderer == "gdi")
        {
            error = "The GDI renderer is available only on Windows.";
            return false;
        }
#endif
        useGdi = renderer == "gdi";
        frame = selectedFrame ?? (useGdi ? UiFrameMode.Native : UiFrameMode.GubbDrawn);
        return true;
    }
}

internal sealed class PaintApplication : IDisposable
{
    private const int CanvasWidth = PaintVulkanDrawing.CanvasWidth;
    private const int CanvasHeight = PaintVulkanDrawing.CanvasHeight;
    private const uint White = 0x00FFFFFF;
    private readonly uint[] _pixels = new uint[CanvasWidth * CanvasHeight];
    private readonly UiRoot _root = new();
    private readonly PreparedUi _prepared;
    private readonly Label _selection;
    private readonly Label _status;
    private readonly Label _widthLabel;
    private readonly Slider _widthSlider;
    private readonly PaintCanvasHost _canvas;
    private readonly PaintVulkanDrawing _vulkanDrawing = new();
    private readonly PaintVulkanDrawing _snapshotDrawing = new();
    private readonly PaletteEntry[] _palette;
    private uint[] _vulkanPalette = [];
    private long _snapshotRevision;
    private PaintTool _tool = PaintTool.Pencil;
    private RgbColor _selectedColour = new(32, 36, 42);
    private string _selectedName = "Ink";
    private bool _drawing;
    private bool _hasPreviousPoint;
    private bool _disposed;
    private int _lastX, _lastY;

    internal UiRoot Root => _root;

    internal PaintVulkanSnapshot CaptureSnapshot() => new(_snapshotRevision, (uint[])_pixels.Clone());

    internal void RecordSnapshot(PaintVulkanSnapshotDrawContext context)
    {
        var viewport = new Viewport(0, 0, context.PixelSize.Width, context.PixelSize.Height, 0, 1);
        var scissor = new Rect2D { Offset = new Offset2D(0, 0), Extent = context.PixelSize };
        _snapshotDrawing.Record(context.Api, context.CommandBuffer, context.Pixels.Span, _vulkanPalette, viewport, scissor);
    }

    internal PaintApplication(bool useGdi)
    {
        Array.Fill(_pixels, White);
        PreparedUi? prepared = null;
        PaintCanvasHost? unattachedCanvas = null;
        PaletteEntry[]? palette = null;
        try
        {
            using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Gubb.Paint.paint.gubb")
                ?? throw new InvalidOperationException("The embedded compiled Paint UI resource is missing.");
            CompiledUiDescription description = CompiledUiCodec.Read(stream);
            var handlers = new Dictionary<string, EventHandler>(StringComparer.Ordinal)
            {
                ["select-pencil"] = (_, _) => { _tool = PaintTool.Pencil; RefreshSelection(); },
                ["select-eraser"] = (_, _) => { _tool = PaintTool.Eraser; RefreshSelection(); },
                ["clear-canvas"] = (_, _) => ClearCanvas(),
                ["save-bmp"] = (_, _) => SaveCanvas()
            };
            prepared = CompiledUiLoader.PrepareForRoot(_root, description, handlers);
            _prepared = prepared;
            _root.SetThemeStyleSheets([SuppliedThemes.GubbLight]);
            _root.SetStyleSheets([prepared.StyleSheet]);
            _root.AddChild(prepared.Instance);

            UiInstance ui = prepared.Instance;
            _ = ui.Find<Button>("pencil")
                ?? throw new InvalidOperationException("The authored Paint Pencil button is missing.");
            _ = ui.Find<Button>("eraser")
                ?? throw new InvalidOperationException("The authored Paint Eraser button is missing.");
            _ = ui.Find<Button>("clear")
                ?? throw new InvalidOperationException("The authored Paint Clear button is missing.");
            _ = ui.Find<Button>("save-bmp")
                ?? throw new InvalidOperationException("The authored Paint Save BMP button is missing.");
            _selection = ui.Find<Label>("selection")
                ?? throw new InvalidOperationException("The authored Paint selection label is missing.");
            _status = ui.Find<Label>("status")
                ?? throw new InvalidOperationException("The authored Paint status label is missing.");
            _widthLabel = ui.Find<Label>("brush-width-label")
                ?? throw new InvalidOperationException("The authored Paint brush width label is missing.");
            _widthSlider = ui.Find<Slider>("brush-width")
                ?? throw new InvalidOperationException("The authored Paint brush width slider is missing.");
            UiElement paletteSlot = ui.Find<UiElement>("palette")
                ?? throw new InvalidOperationException("The authored Paint palette slot is missing.");
            UiElement canvasFrame = ui.Find<UiElement>("canvas-frame")
                ?? throw new InvalidOperationException("The authored Paint canvas frame is missing.");

            palette =
            [
                MakeSwatch("Ink", new RgbColor(32, 36, 42)),
                MakeSwatch("Red", new RgbColor(213, 70, 63)),
                MakeSwatch("Amber", new RgbColor(235, 161, 57)),
                MakeSwatch("Green", new RgbColor(54, 148, 104)),
                MakeSwatch("Blue", new RgbColor(54, 117, 196)),
                MakeSwatch("Violet", new RgbColor(135, 89, 186))
            ];
            _palette = palette;
            _vulkanPalette = _palette.Select(swatch => PaintVulkanDrawing.ToPixel(swatch.Colour)).ToArray();
            foreach (PaletteEntry swatch in _palette)
            {
                SetSize(swatch.Button, 68, 34);
                swatch.Button.Click += (_, _) =>
                {
                    _selectedColour = swatch.Colour;
                    _selectedName = swatch.Name;
                    _tool = PaintTool.Pencil;
                    RefreshSelection();
                };
                paletteSlot.AddChild(swatch.Button);
            }

            _widthSlider.SetRange(1, 24);
            _widthSlider.SmallChange = 1;
            _widthSlider.LargeChange = 4;
            _widthLabel.Target = _widthSlider;
            _widthSlider.ValueChanged += (_, _) => RefreshSelection();

            _canvas = new PaintCanvasHost(useGdi, CaptureSnapshot, Draw, RecordSnapshot);
            unattachedCanvas = _canvas;
            _canvas.Element.Id = "paint-canvas";
            SetSize(_canvas.Element, CanvasWidth, CanvasHeight);
            _canvas.Element.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            _canvas.Element.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.ContentBox);
            _canvas.Element.LocalStyle.Set(LayoutProperties.BorderTopWidth, LayoutLength.Pixels(0));
            _canvas.Element.LocalStyle.Set(LayoutProperties.BorderRightWidth, LayoutLength.Pixels(0));
            _canvas.Element.LocalStyle.Set(LayoutProperties.BorderBottomWidth, LayoutLength.Pixels(0));
            _canvas.Element.LocalStyle.Set(LayoutProperties.BorderLeftWidth, LayoutLength.Pixels(0));
            _canvas.Element.LocalStyle.Set(LayoutProperties.PaddingTop, 0d);
            _canvas.Element.LocalStyle.Set(LayoutProperties.PaddingRight, 0d);
            _canvas.Element.LocalStyle.Set(LayoutProperties.PaddingBottom, 0d);
            _canvas.Element.LocalStyle.Set(LayoutProperties.PaddingLeft, 0d);
            _canvas.PointerPressed += OnPointerPressed;
            _canvas.PointerMoved += OnPointerMoved;
            _canvas.PointerReleased += OnPointerReleased;
            _canvas.PointerCancelled += OnPointerCancelled;
            canvasFrame.AddChild(_canvas.Element);
            _canvas.MarkAddedToTree();

            _status.Text = "Ready · 512 × 384 canvas";
            RefreshSelection();
            unattachedCanvas = null;
        }
        catch
        {
            try { _root.Dispose(); }
            finally
            {
                try { prepared?.Dispose(); }
                finally
                {
                    try { unattachedCanvas?.Dispose(); }
                    finally
                    {
                        if (palette is not null)
                            foreach (PaletteEntry swatch in palette)
                                if (!swatch.Button.IsDisposed) swatch.Button.Dispose();
                    }
                }
            }
            throw;
        }
    }

    private static void SetSize(UiElement element, double width, double height)
    {
        element.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width));
        element.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height));
    }

    private PaletteEntry MakeSwatch(string name, RgbColor colour)
    {
        var button = new Button(name);
        button.LocalStyle.Set(StyleProperties.BackgroundColor, new RgbaColor(colour.R, colour.G, colour.B, byte.MaxValue));
        button.LocalStyle.Set(StyleProperties.Color, IsLight(colour) ? new RgbColor(32, 36, 42) : new RgbColor(255, 255, 255));
        return new PaletteEntry(name, colour, button);
    }

    private void RefreshSelection()
    {
        _widthLabel.Text = $"Brush width: {_widthSlider.Value} px";
        string colour = _tool == PaintTool.Eraser ? "White" : _selectedName;
        _selection.Text = $"Tool: {_tool}   ·   Colour: {colour}   ·   Width: {_widthSlider.Value} px";
    }

    private void OnPointerPressed(object? sender, HostedVulkanPointerEventArgs args)
    {
        if (!TryPixel(args.X, args.Y, out int x, out int y)) return;
        _drawing = true;
        _hasPreviousPoint = true;
        _lastX = x;
        _lastY = y;
        PaintLine(x, y, x, y);
    }

    private void OnPointerMoved(object? sender, HostedVulkanPointerEventArgs args)
    {
        if (!_drawing) return;
        if (!TryPixel(args.X, args.Y, out int x, out int y))
        {
            _hasPreviousPoint = false;
            return;
        }
        if (!_hasPreviousPoint)
        {
            PaintLine(x, y, x, y);
            _lastX = x;
            _lastY = y;
            _hasPreviousPoint = true;
            return;
        }
        PaintLine(_lastX, _lastY, x, y);
        _lastX = x;
        _lastY = y;
    }

    private void OnPointerReleased(object? sender, HostedVulkanPointerEventArgs args)
    {
        OnPointerMoved(sender, args);
        _drawing = false;
        _hasPreviousPoint = false;
    }

    private void OnPointerCancelled(object? sender, EventArgs args)
    {
        _drawing = false;
        _hasPreviousPoint = false;
    }

    private static bool TryPixel(double x, double y, out int pixelX, out int pixelY)
    {
        pixelX = pixelY = 0;
        if (!double.IsFinite(x) || !double.IsFinite(y) || x < 0 || y < 0 || x >= CanvasWidth || y >= CanvasHeight)
            return false;
        pixelX = (int)x;
        pixelY = (int)y;
        return true;
    }

    private void PaintLine(int x0, int y0, int x1, int y1)
    {
        int dx = Math.Abs(x1 - x0), sx = x0 < x1 ? 1 : -1;
        int dy = -Math.Abs(y1 - y0), sy = y0 < y1 ? 1 : -1;
        int error = dx + dy;
        uint colour = PaintVulkanDrawing.ToPixel(_tool == PaintTool.Eraser ? new RgbColor(255, 255, 255) : _selectedColour);
        while (true)
        {
            PaintDisc(x0, y0, colour);
            if (x0 == x1 && y0 == y1) break;
            int twiceError = 2 * error;
            if (twiceError >= dy) { error += dy; x0 += sx; }
            if (twiceError <= dx) { error += dx; y0 += sy; }
        }
        _snapshotRevision++;
        _canvas.RequestRedraw();
    }

    private void PaintDisc(int centreX, int centreY, uint colour)
    {
        int brushWidth = _widthSlider.Value;
        double brushRadius = brushWidth / 2d;
        double brushRadiusSquared = brushRadius * brushRadius;
        double half = (brushWidth - 1) / 2d;
        int left = (int)Math.Floor(centreX - half), top = (int)Math.Floor(centreY - half);
        double discCentreX = left + half, discCentreY = top + half;
        for (int y = Math.Max(0, top); y <= Math.Min(CanvasHeight - 1, top + brushWidth - 1); y++)
        for (int x = Math.Max(0, left); x <= Math.Min(CanvasWidth - 1, left + brushWidth - 1); x++)
        {
            double dx = x - discCentreX, dy = y - discCentreY;
            if (dx * dx + dy * dy <= brushRadiusSquared) _pixels[y * CanvasWidth + x] = colour;
        }
    }

    private void ClearCanvas()
    {
        Array.Fill(_pixels, White);
        _snapshotRevision++;
        _drawing = false;
        _hasPreviousPoint = false;
        _canvas.RequestRedraw();
        _status.Text = "Canvas cleared";
    }

    private void SaveCanvas()
    {
        string? tempPath = null;
        bool ownsTemp = false;
        try
        {
            string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(root)) throw new IOException("LocalApplicationData is unavailable.");
            string directory = Path.Combine(root, "Gubb", "Paint");
            string path = Path.Combine(directory, "painting.bmp");
            Directory.CreateDirectory(directory);
            tempPath = Path.Combine(directory, $".painting.bmp.{Guid.NewGuid():N}.tmp");
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsTemp = true;
                WriteBitmap(stream);
                stream.Flush(flushToDisk: true);
            }
            File.Move(tempPath, path, overwrite: true);
            ownsTemp = false;
            _status.Text = $"Saved {path}";
        }
        catch (Exception error)
        {
            _status.Text = $"Save failed: {error.Message}";
        }
        finally
        {
            try { if (ownsTemp && tempPath is not null) File.Delete(tempPath); }
            catch { }
        }
    }

    private void WriteBitmap(Stream stream)
    {
        const int bytesPerPixel = 3;
        int rowBytes = CanvasWidth * bytesPerPixel;
        int stride = (rowBytes + 3) & ~3;
        int imageSize = checked(stride * CanvasHeight);
        using var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        writer.Write((byte)'B'); writer.Write((byte)'M');
        writer.Write(checked(54 + imageSize));
        writer.Write(0); writer.Write(54);
        writer.Write(40); writer.Write(CanvasWidth); writer.Write(CanvasHeight);
        writer.Write((short)1); writer.Write((short)24); writer.Write(0);
        writer.Write(imageSize); writer.Write(2835); writer.Write(2835); writer.Write(0); writer.Write(0);
        for (int y = CanvasHeight - 1; y >= 0; y--)
        {
            for (int x = 0; x < CanvasWidth; x++)
            {
                uint pixel = _pixels[y * CanvasWidth + x];
                writer.Write((byte)pixel);
                writer.Write((byte)(pixel >> 8));
                writer.Write((byte)(pixel >> 16));
            }
            for (int pad = rowBytes; pad < stride; pad++) writer.Write((byte)0);
        }
    }

    private unsafe void Draw(VulkanDrawContext context)
    {
        Vk vk = context.Resources.Api;
        CommandBuffer commandBuffer = context.CommandBuffer;
        Rect2D scissor = context.Scissor;
        Viewport viewport = context.Viewport;
        if (scissor.Extent.Width == 0 || scissor.Extent.Height == 0 || viewport.Width <= 0 || viewport.Height <= 0) return;
        _vulkanDrawing.Record(vk, commandBuffer, _pixels, _vulkanPalette, viewport, scissor);
    }

    private static bool IsLight(RgbColor c) => (c.R * 299 + c.G * 587 + c.B * 114) / 1000 >= 150;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _canvas.Dispose(); }
        finally
        {
            try { _root.Dispose(); }
            finally { _prepared.Dispose(); }
        }
    }

    private enum PaintTool { Pencil, Eraser }
    private sealed record PaletteEntry(string Name, RgbColor Colour, Button Button);
}

internal readonly record struct PaintVulkanSnapshot(long Revision, uint[] Pixels);
