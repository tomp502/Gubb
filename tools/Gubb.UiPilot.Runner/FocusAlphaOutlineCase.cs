using Gubb.UiPilot;

internal static class FocusAlphaOutlineCase
{
    private const string TextToType = "Alpha";

    internal static async Task RunAsync(GubbTestApp app, string expectedRenderer, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestWindowGeometry geometry = await window.ReadGeometryAsync(token);
        if (geometry.Host != "Win32")
            throw new InvalidOperationException($"Expected the Win32 native-frame {expectedRenderer} proof window; observed {geometry.Host}/{geometry.Renderer}/{geometry.Frame}.");
        if (!string.Equals(geometry.Renderer, expectedRenderer, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Expected the {expectedRenderer} renderer; observed {geometry.Renderer}.");
        if (!string.Equals(geometry.Frame, "Native", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Expected a native-frame proof window; observed {geometry.Frame}.");
        if (!double.IsFinite(geometry.Scale) || geometry.Scale <= 0 || geometry.PixelWidth <= 0 || geometry.PixelHeight <= 0)
            throw new InvalidOperationException($"The authenticated proof window has invalid scale or pixel dimensions: {geometry}.");

        GubbTestElement input = window.ById("focus-alpha-textbox");
        GubbTestControlState initial = await input.ReadStateAsync(token);
        if (initial.Status != GubbTestControlStateStatus.Present || initial.Kind != "TextBox" ||
            initial.Bounds is not { } bounds || initial.Visible != true)
            throw new InvalidOperationException($"The alpha-outline TextBox was not present and visible: {initial}.");
        double layoutTolerance = 1 / geometry.Scale;
        if (Math.Abs(bounds.Left - 280) > layoutTolerance || Math.Abs(bounds.Top - 170) > layoutTolerance ||
            Math.Abs(bounds.Width - 160) > layoutTolerance || Math.Abs(bounds.Height - 24) > layoutTolerance)
            throw new InvalidOperationException($"The alpha-outline TextBox did not keep its authored logical bounds: {bounds}.");

        await input.ClickAsync(token);
        await input.ExpectFocusedAsync(token);
        if ((await input.ReadStateAsync(token)).Focused != true)
            throw new InvalidOperationException("The alpha-outline TextBox did not report actual keyboard focus after its pointer press and release.");
        await input.TypeTextAsync(TextToType, token);
        GubbTestTextState edited = await input.ReadTextStateAsync(token);
        if (edited.Text != TextToType || edited.CaretIndex != TextToType.Length || edited.SelectionLength != 0)
            throw new InvalidOperationException($"The focused TextBox did not retain typed text and caret: {edited}.");

        await window.PressChordAsync(GubbTestChord.ControlA, token);
        GubbTestTextState selected = await input.ReadTextStateAsync(token);
        if (selected.Text != TextToType || selected.SelectionStart != 0 || selected.SelectionLength != TextToType.Length)
            throw new InvalidOperationException($"The focused TextBox did not select its actual edited text: {selected}.");

        GubbTestWindowInfo content = window.WindowInfo ??
            throw new InvalidDataException("The authenticated window content offset was not available.");
        Pixel expectedBlend = Blend(new Pixel(24, 24, 24), new Pixel(210, 80, 30), 128);
        var focusedCapture = await RunnerScreenshotSupport.CaptureUntilAsync(window, geometry,
            (captureGeometry, screenshot) => IsNear(ReadOutlinePixel(screenshot, captureGeometry, content, bounds), expectedBlend, 2),
            "focused semi-transparent outline", token);
        Pixel focusPixel = ReadOutlinePixel(focusedCapture.Screenshot, focusedCapture.Geometry, content, bounds);

        await window.PressAsync(GubbTestKey.Tab, token);
        GubbTestElement next = window.ById("focus-alpha-next");
        await next.ExpectFocusedAsync(token);
        if ((await input.ReadStateAsync(token)).Focused != false)
            throw new InvalidOperationException("The alpha-outline TextBox retained keyboard focus after Tab moved focus to its sibling.");
        Pixel background = new(24, 24, 24);
        var unfocusedCapture = await RunnerScreenshotSupport.CaptureUntilAsync(window, geometry,
            (captureGeometry, screenshot) => ReadOutlinePixel(screenshot, captureGeometry, content, bounds) == background,
            "cleared focus outline", token);
        Pixel canvasPixel = ReadOutlinePixel(unfocusedCapture.Screenshot, unfocusedCapture.Geometry, content, bounds);

        Console.WriteLine($"Focused alpha outline: renderer={geometry.Renderer}; text={edited.Text}; selection={selected.SelectionStart}+{selected.SelectionLength}; focused pixel={focusPixel}; unfocused pixel={canvasPixel}.");
    }

    private static Pixel ReadOutlinePixel(GubbTestScreenshot screenshot, GubbTestWindowGeometry geometry,
        GubbTestWindowInfo content, GubbTestBounds bounds)
    {
        int x = checked((int)Math.Round((bounds.Left + bounds.Width / 2 + content.ContentX) * geometry.Scale,
            MidpointRounding.AwayFromZero));
        int y = checked((int)Math.Round((bounds.Top - 4 + content.ContentY) * geometry.Scale,
            MidpointRounding.AwayFromZero));
        if ((uint)x >= (uint)screenshot.Width || (uint)y >= (uint)screenshot.Height)
            throw new InvalidDataException($"The outline sample ({x},{y}) falls outside the captured native client pixels.");

        int offset = checked((y * screenshot.Width + x) * 4);
        return new Pixel(screenshot.Pixels[offset + 2], screenshot.Pixels[offset + 1], screenshot.Pixels[offset]);
    }

    private static Pixel Blend(Pixel backdrop, Pixel foreground, byte alpha)
    {
        int inverse = byte.MaxValue - alpha;
        return new Pixel(
            (byte)((foreground.Red * alpha + backdrop.Red * inverse + 127) / 255),
            (byte)((foreground.Green * alpha + backdrop.Green * inverse + 127) / 255),
            (byte)((foreground.Blue * alpha + backdrop.Blue * inverse + 127) / 255));
    }

    private static bool IsNear(Pixel actual, Pixel expected, int tolerance) =>
        Math.Abs(actual.Red - expected.Red) <= tolerance &&
        Math.Abs(actual.Green - expected.Green) <= tolerance &&
        Math.Abs(actual.Blue - expected.Blue) <= tolerance;

    private readonly record struct Pixel(byte Red, byte Green, byte Blue);
}
