using Gubb.UiPilot;

internal static class RoundedRendererPixelsCase
{
    private const int MaximumMotionObservations = 10;
    private static readonly TimeSpan MotionObservationInterval = TimeSpan.FromMilliseconds(120);

    internal static async Task RunAsync(GubbTestApp app, string expectedRenderer, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestWindowGeometry initial = await window.ReadGeometryAsync(token);
        string expectedRendererName = expectedRenderer switch
        {
            "gdi" => "GDI",
            "software" => "Software",
            "d3d11" => "Direct3D11",
            "d3d12" => "Direct3D12",
            "opengl" => "OpenGL",
            "vulkan" => "Vulkan",
            _ => throw new ArgumentOutOfRangeException(nameof(expectedRenderer))
        };
        string expectedHost = OperatingSystem.IsLinux() ? "Wayland" : "Win32";
        bool validFrame = OperatingSystem.IsWindows()
            ? initial.Frame == "frameless"
            : initial.Handle == 0 && initial.Frame.StartsWith("Frameless", StringComparison.Ordinal);
        if (initial.Host != expectedHost || !string.Equals(initial.Renderer, expectedRendererName, StringComparison.OrdinalIgnoreCase) ||
            !validFrame || !double.IsFinite(initial.Scale) || initial.Scale <= 0)
            throw new InvalidOperationException($"Expected the exact {expectedHost} {expectedRendererName} frameless proof window; observed host={initial.Host}, handle={initial.Handle}, renderer={initial.Renderer}, frame={initial.Frame}, scale={initial.Scale:R}.");

        GubbTestScreenshot first = await CaptureAndCheckGeometryAsync(window, initial, token);
        string roundedSamples = CheckRoundedPixels(first, initial.Scale, expectedRendererName);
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
        Console.WriteLine($"Rounded renderer pixels: renderer={initial.Renderer}; scale={initial.Scale:R}; joins and nested text clip={roundedSamples}; motion marker x={firstMotionX}->{secondMotionX} physical pixels.");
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

    private static string CheckRoundedPixels(GubbTestScreenshot screenshot, double scale, string renderer)
    {
        var surface = RoundedRendererProofSamplePixelConstants.Value;
        const int width = 220;

        CheckBox(24, 24, 140, surface.Outline, surface.Outline, surface.Fill, "normal outline without a bottom override");
        CheckBox(280, 24, 140, surface.Fill, surface.Accent, surface.Fill, "bottom-only accent");
        CheckBox(24, 200, 140, surface.Outline, surface.Contrast, surface.Fill, "contrasting bottom override");
        CheckBox(280, 276, 76, surface.Canvas, surface.Accent, surface.Canvas, "unfilled bottom-only accent");
        Expect(528, 42, new Rgb(84, 54, 34), "translucent rounded fill centre");

        Rgb contrastSideJoin = Read(34, 329, "radius 32 contrasting side join");
        Rgb contrastBottomJoin = Read(34, 331, "radius 32 contrasting bottom join");
        Rgb filledSideJoin = Read(292, 153, "radius 32 filled side join");
        Rgb filledBottomJoin = Read(292, 155, "radius 32 filled bottom join");
        Rgb unfilledSideJoin = Read(294, 341, "radius 38 unfilled side join");
        Rgb unfilledBottomJoin = Read(294, 343, "radius 38 unfilled bottom join");
        Rgb tightSideJoin = Read(515, 105, "radius 16 contrasting side join");
        Rgb tightBottomJoin = Read(515, 107, "radius 16 contrasting bottom join");
        string textClipSamples = CheckSelectedTextClip(renderer);
        string joinSamples = $"r32 contrast side/bottom={Format(contrastSideJoin)}/{Format(contrastBottomJoin)}, r32 filled side/bottom={Format(filledSideJoin)}/{Format(filledBottomJoin)}, r38 unfilled side/bottom={Format(unfilledSideJoin)}/{Format(unfilledBottomJoin)}, r16 contrast side/bottom={Format(tightSideJoin)}/{Format(tightBottomJoin)}";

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
            Rgb actual = Read(logicalX, logicalY, part);
            if (actual != colour)
                throw new InvalidOperationException($"The {part} pixel was RGB({actual.R},{actual.G},{actual.B}); expected RGB({colour.R},{colour.G},{colour.B}) at client pixel ({checked((int)Math.Round(logicalX * scale, MidpointRounding.AwayFromZero))},{checked((int)Math.Round(logicalY * scale, MidpointRounding.AwayFromZero))}).");
        }

        Rgb Read(double logicalX, double logicalY, string part)
        {
            int px = checked((int)Math.Round(logicalX * scale, MidpointRounding.AwayFromZero));
            int py = checked((int)Math.Round(logicalY * scale, MidpointRounding.AwayFromZero));
            if ((uint)px >= (uint)screenshot.Width || (uint)py >= (uint)screenshot.Height)
                throw new InvalidDataException($"The {part} sample ({px},{py}) falls outside the captured client pixels.");
            int offset = checked((py * screenshot.Width + px) * 4);
            return new Rgb(screenshot.Pixels[offset + 2], screenshot.Pixels[offset + 1], screenshot.Pixels[offset]);
        }

        static string Format(Rgb colour) => $"RGB({colour.R},{colour.G},{colour.B})";

        string CheckSelectedTextClip(string rendererName)
        {
            const double roundedLeft = 24;
            const double textTop = 168;
            const double referenceLeft = 104;
            Rgb selection = new(248, 194, 32);
            Rgb canvas = surface.Canvas;
            bool hardClipRenderer = rendererName is "Vulkan" or "OpenGL" or "Direct3D11" or "Direct3D12";
            Rgb roundedCentre = Read(roundedLeft + 30, textTop + 6, "rounded selected TextBox centre");
            Rgb referenceCentre = Read(referenceLeft + 30, textTop + 6, "following square selected TextBox centre");
            if (roundedCentre != selection)
                throw new InvalidOperationException($"The rounded selected TextBox did not render its known selection colour at its centre: {Format(roundedCentre)}; expected {Format(selection)}.");
            if (referenceCentre != selection)
                throw new InvalidOperationException($"The following square selected TextBox lost its selection after the rounded clip: {Format(referenceCentre)}; expected {Format(selection)}.");

            if (scale != 1)
                return $"rounded and following square centres {Format(roundedCentre)}/{Format(referenceCentre)}; top-left corner witness is 1x-only (scale={scale:R})";

            Rgb corner = Read(roundedLeft, textTop, "rounded selected TextBox top-left pixel");
            double adjacentOffset = rendererName == "Software" || rendererName == "GDI" ? 2 : 1;
            Rgb adjacent = Read(roundedLeft + adjacentOffset, textTop, "rounded selected TextBox adjacent selection pixel");
            if (corner == selection)
                throw new InvalidOperationException($"The rounded selected TextBox drew the full selection colour through its top-left clip at 1x pixel ({roundedLeft:R},{textTop:R}): {Format(corner)}.");
            if (hardClipRenderer && corner != canvas)
                throw new InvalidOperationException($"The hard-clipped rounded selected TextBox corner was {Format(corner)} at 1x pixel ({roundedLeft:R},{textTop:R}); expected canvas {Format(canvas)}.");
            if (rendererName == "Software" && corner.R > 114)
                throw new InvalidOperationException($"The Software rounded selected TextBox corner exceeded the 40% antialias allowance at 1x pixel ({roundedLeft:R},{textTop:R}): {Format(corner)}; expected red <= 114.");
            if (adjacent != selection)
                throw new InvalidOperationException($"The rounded selected TextBox did not render its known selection colour at the 1x interior pixel ({roundedLeft + adjacentOffset:R},{textTop:R}): {Format(adjacent)}; expected {Format(selection)}.");

            return $"rounded corner=({roundedLeft:R},{textTop:R}) {Format(corner)}, adjacent=({roundedLeft + adjacentOffset:R},{textTop:R}) {Format(adjacent)}, rounded and following square centres {Format(roundedCentre)}/{Format(referenceCentre)}";
        }

        return $"{joinSamples}; nested text clip={textClipSamples}";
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
