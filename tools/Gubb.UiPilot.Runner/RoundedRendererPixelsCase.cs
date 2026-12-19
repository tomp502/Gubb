using Gubb.UiPilot;

internal static class RoundedRendererPixelsCase
{
    private const int MaximumMotionObservations = 10;
    private static readonly TimeSpan MotionObservationInterval = TimeSpan.FromMilliseconds(120);

    internal static async Task RunAsync(GubbTestApp app, string expectedRenderer, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestWindowGeometry initial = await window.ReadGeometryAsync(token);
        if (!string.Equals(expectedRenderer, "gdi", StringComparison.Ordinal) &&
            !string.Equals(expectedRenderer, "vulkan", StringComparison.Ordinal))
            throw new ArgumentOutOfRangeException(nameof(expectedRenderer));
        string expectedRendererName = expectedRenderer == "gdi" ? "GDI" : "Vulkan";
        string expectedHost = OperatingSystem.IsLinux() ? "Wayland" : "Win32";
        bool validFrame = OperatingSystem.IsWindows()
            ? initial.Frame == "frameless"
            : initial.Handle == 0 && initial.Frame.StartsWith("Frameless", StringComparison.Ordinal);
        if (initial.Host != expectedHost || !string.Equals(initial.Renderer, expectedRendererName, StringComparison.OrdinalIgnoreCase) ||
            !validFrame || !double.IsFinite(initial.Scale) || initial.Scale <= 0)
            throw new InvalidOperationException($"Expected the exact {expectedHost} {expectedRendererName} frameless proof window; observed host={initial.Host}, handle={initial.Handle}, renderer={initial.Renderer}, frame={initial.Frame}, scale={initial.Scale:R}.");

        GubbTestScreenshot first = await CaptureAndCheckGeometryAsync(window, initial, token);
        CheckRoundedPixels(first, initial.Scale);
        int firstMotionX = FindMotionLeft(first, initial.Scale);
        int secondMotionX = firstMotionX;
        for (int observation = 0; observation < MaximumMotionObservations && secondMotionX == firstMotionX; observation++)
        {
            await Task.Delay(MotionObservationInterval, token);
            GubbTestScreenshot next = await CaptureAndCheckGeometryAsync(window, initial, token);
            secondMotionX = FindMotionLeft(next, initial.Scale);
        }

        if (secondMotionX == firstMotionX)
            throw new InvalidOperationException($"The RequestNextFrame marker did not move within {MaximumMotionObservations} bounded screenshot observations.");
        Console.WriteLine($"Rounded renderer pixels: renderer={initial.Renderer}; scale={initial.Scale:R}; motion marker x={firstMotionX}->{secondMotionX} physical pixels; rounded edge and fill samples passed.");
    }

    private static async Task<GubbTestScreenshot> CaptureAndCheckGeometryAsync(GubbTestWindow window,
        GubbTestWindowGeometry initial, CancellationToken token)
    {
        GubbTestWindowGeometry before = await window.ReadGeometryAsync(token);
        RequireSameGeometry(initial, before);
        GubbTestScreenshot screenshot = await window.CaptureScreenshotAsync(token);
        if (screenshot.Width != initial.PixelWidth || screenshot.Height != initial.PixelHeight ||
            screenshot.Pixels.Length != checked(screenshot.Width * screenshot.Height * 4))
            throw new InvalidDataException("The exact proof window screenshot did not match its committed client pixel dimensions.");
        GubbTestWindowGeometry after = await window.ReadGeometryAsync(token);
        RequireSameGeometry(initial, after);
        return screenshot;
    }

    private static void RequireSameGeometry(GubbTestWindowGeometry expected, GubbTestWindowGeometry actual)
    {
        if (expected.Id != actual.Id || expected.Handle != actual.Handle || expected.ProcessId != actual.ProcessId ||
            expected.Host != actual.Host || expected.Renderer != actual.Renderer || expected.Frame != actual.Frame ||
            expected.Scale != actual.Scale || expected.ContentWidth != actual.ContentWidth || expected.ContentHeight != actual.ContentHeight ||
            expected.PixelWidth != actual.PixelWidth || expected.PixelHeight != actual.PixelHeight)
            throw new InvalidOperationException("The authenticated renderer proof window or its client geometry changed between observations.");
    }

    private static void CheckRoundedPixels(GubbTestScreenshot screenshot, double scale)
    {
        var surface = RoundedRendererProofSamplePixelConstants.Value;
        const int width = 220;

        CheckBox(24, 24, 140, surface.Outline, surface.Outline, surface.Fill, "normal outline without a bottom override");
        CheckBox(280, 24, 140, surface.Fill, surface.Accent, surface.Fill, "bottom-only accent");
        CheckBox(24, 200, 140, surface.Outline, surface.Contrast, surface.Fill, "contrasting bottom override");
        CheckBox(280, 276, 76, surface.Canvas, surface.Accent, surface.Canvas, "unfilled bottom-only accent");

        void CheckBox(int x, int y, int height, Rgb expectedOtherEdges, Rgb expectedBottom, Rgb expectedInterior, string label)
        {
            Expect(x + width / 2, y + 2, expectedOtherEdges, $"{label} top edge");
            Expect(x + 2, y + height / 2, expectedOtherEdges, $"{label} left edge");
            Expect(x + width - 2, y + height / 2, expectedOtherEdges, $"{label} right edge");
            Expect(x + width / 2, y + height - 2, expectedBottom, $"{label} bottom edge");
            Expect(x + width / 2, y + height / 2, expectedInterior, $"{label} interior");
            Expect(x + 2, y + 2, surface.Canvas, $"{label} rounded corner");
        }

        void Expect(double logicalX, double logicalY, Rgb colour, string part)
        {
            int px = checked((int)Math.Round(logicalX * scale, MidpointRounding.AwayFromZero));
            int py = checked((int)Math.Round(logicalY * scale, MidpointRounding.AwayFromZero));
            if ((uint)px >= (uint)screenshot.Width || (uint)py >= (uint)screenshot.Height)
                throw new InvalidDataException($"The {part} sample ({px},{py}) falls outside the captured client pixels.");
            int offset = checked((py * screenshot.Width + px) * 4);
            var actual = new Rgb(screenshot.Pixels[offset + 2], screenshot.Pixels[offset + 1], screenshot.Pixels[offset]);
            if (actual != colour)
                throw new InvalidOperationException($"The {part} pixel was RGB({actual.R},{actual.G},{actual.B}); expected RGB({colour.R},{colour.G},{colour.B}) at client pixel ({px},{py}).");
        }
    }

    private static int FindMotionLeft(GubbTestScreenshot screenshot, double scale)
    {
        int left = checked((int)Math.Floor(280 * scale));
        int right = checked((int)Math.Ceiling(500 * scale));
        int top = checked((int)Math.Floor(226 * scale));
        int bottom = checked((int)Math.Ceiling(244 * scale));
        var motion = RoundedRendererProofSamplePixelConstants.Value.Motion;
        int found = int.MaxValue;
        for (int y = top; y < Math.Min(bottom, screenshot.Height); y++)
        for (int x = left; x < Math.Min(right, screenshot.Width); x++)
        {
            int offset = checked((y * screenshot.Width + x) * 4);
            if (screenshot.Pixels[offset + 2] == motion.R && screenshot.Pixels[offset + 1] == motion.G && screenshot.Pixels[offset] == motion.B)
                found = Math.Min(found, x);
        }
        if (found == int.MaxValue)
            throw new InvalidOperationException("The RequestNextFrame marker was absent from its expected client-local region.");
        return found;
    }

    private readonly record struct Rgb(byte R, byte G, byte B);

    private static class RoundedRendererProofSamplePixelConstants
    {
        internal static readonly (Rgb Canvas, Rgb Fill, Rgb Outline, Rgb Accent, Rgb Contrast, Rgb Motion) Value =
            (new(24, 24, 24), new(32, 48, 64), new(224, 56, 48), new(40, 200, 96), new(40, 110, 230), new(5, 122, 209));
    }
}
