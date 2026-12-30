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
        ExpectNear(240, 174, Blend(surface.Canvas, surface.Route, 128), 6,
            "the straight route section blends once over the known canvas");
        ExpectNear(299, 175, Blend(surface.Canvas, surface.Route, 128), 6,
            "the inside of the route bend blends once over the known canvas");
        Expect(400, 190, surface.RouteHighlight, "the separate highlight remains on the later route arm");
        Expect(280, 179, surface.Canvas, "the area between route arms stays clear instead of drawing a chord");
        ExpectNear(328, 175, Blend(surface.Canvas, surface.Contour, 192), 6,
            "the reflected, translated non-zero contour paints its interior");
        ExpectNear(334, 175, Blend(surface.Canvas, surface.Contour, 192), 6,
            "the reflected contour fills beside the offset hole");
        Expect(338, 175, surface.Canvas, "the opposite-winding contour remains a hole");
        ExpectNear(346, 175, Blend(surface.Canvas, surface.Contour, 192), 6,
            "the reflected contour fills on the other side of the offset hole");
        Expect(360, 175, surface.Canvas, "the transformed contour leaves the outside clear");
        Expect(386, 174, surface.Dashed, "the first dashed section is painted");
        Expect(396, 174, surface.Canvas, "the first dash gap remains clear");

        Rgb contrastSideJoin = Read(34, 329, "radius 32 contrasting side join");
        Rgb contrastBottomJoin = Read(34, 331, "radius 32 contrasting bottom join");
        Rgb filledSideJoin = Read(292, 153, "radius 32 filled side join");
        Rgb filledBottomJoin = Read(292, 155, "radius 32 filled bottom join");
        Rgb unfilledSideJoin = Read(294, 341, "radius 38 unfilled side join");
        Rgb unfilledBottomJoin = Read(294, 343, "radius 38 unfilled bottom join");
        Rgb tightSideJoin = Read(515, 105, "radius 16 contrasting side join");
        Rgb tightBottomJoin = Read(515, 107, "radius 16 contrasting bottom join");
        string textClipSamples = CheckSelectedTextClip(renderer);
        string gradientSamples = CheckGradientPixels();
        var rotatedCaption = FindBrightInk(522, 127, 24, 48, "rotated caption");
        if (rotatedCaption.Width >= rotatedCaption.Height || rotatedCaption.Height < 24)
            throw new InvalidOperationException($"The transformed GUB caption did not keep its vertical pixel orientation: {rotatedCaption.Width}×{rotatedCaption.Height} pixels.");

        var uprightCaption = FindBrightInk(508, 184, 52, 24, "upright caption after the transform");
        if (uprightCaption.Width <= uprightCaption.Height)
            throw new InvalidOperationException($"The fixed UP caption inherited the preceding transform: {uprightCaption.Width}×{uprightCaption.Height} pixels.");

        Expect(534, 209, surface.ImageFirstColour, "the rotated image's first half at the top");
        Expect(534, 229, surface.ImageSecondColour, "the rotated image's second half at the bottom");
        Expect(555, 314, surface.TransformedFillColour, "the transformed fill inside the proof surface");
        Expect(565, 314, new Rgb(80, 16, 80), "the transformed fill clipped at the proof surface edge");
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
                throw new InvalidOperationException($"The {part} pixel was {Format(actual)}; expected {Format(colour)} at client pixel ({Pixel(logicalX)},{Pixel(logicalY)}).");
        }

        int Pixel(double coordinate) => checked((int)Math.Round(coordinate * scale, MidpointRounding.AwayFromZero));

        Rgb Read(double logicalX, double logicalY, string part)
        {
            int px = Pixel(logicalX);
            int py = Pixel(logicalY);
            if ((uint)px >= (uint)screenshot.Width || (uint)py >= (uint)screenshot.Height)
                throw new InvalidDataException($"The {part} sample ({px},{py}) falls outside the captured client pixels.");
            int offset = checked((py * screenshot.Width + px) * 4);
            return new Rgb(screenshot.Pixels[offset + 2], screenshot.Pixels[offset + 1], screenshot.Pixels[offset]);
        }

        static string Format(Rgb colour) => $"RGB({colour.R},{colour.G},{colour.B})";

        string CheckGradientPixels()
        {
            Rgb ellipseCentre = Read(94, 436, "ellipse centre plateau");
            Rgb ellipsePlateau = Read(220, 436, "ellipse end plateau");
            var ellipseRamp = ReadGradientAt(170, 436, "ellipse ramp");
            var linearRamp = ReadGradientAt(410, 401, "angled linear ramp");

            double ellipsePosition = EllipsePosition(ellipseRamp.X, ellipseRamp.Y);
            double linearPosition = .5 + ((linearRamp.X - 380) - (linearRamp.Y - 426)) / 300;
            Rgb expectedEllipseRamp = Interpolate(new Rgb(255, 255, 255), new Rgb(220, 50, 20),
                (ellipsePosition - .15) / .5);
            Rgb expectedLinearRamp = Interpolate(new Rgb(20, 40, 80), new Rgb(220, 180, 120),
                (linearPosition - .5) / .5);

            ExpectWithinOneChannel(ellipseCentre, new Rgb(255, 255, 255), "ellipse white plateau");
            ExpectWithinOneChannel(ellipsePlateau, new Rgb(220, 50, 20), "ellipse end plateau");
            ExpectWithinOneChannel(ellipseRamp.Colour, expectedEllipseRamp, "ellipse interpolation");
            ExpectWithinOneChannel(linearRamp.Colour, expectedLinearRamp, "angled linear interpolation");
            string linearPair = CompareGradientPair("horizontal linear", 376, centredRadial: false);
            string radialPair = CompareGradientPair("centred radial", 440, centredRadial: true);
            return $"ellipse white/end plateaux={Format(ellipseCentre)}/{Format(ellipsePlateau)}, " +
                $"ellipse ramp p={ellipsePosition:F3} {Format(ellipseRamp.Colour)}, " +
                $"angled linear ramp p={linearPosition:F3} {Format(linearRamp.Colour)}, " +
                $"gradient fast-path/CPU pairs={linearPair}; {radialPair}";
        }

        string CompareGradientPair(string description, double top, bool centredRadial)
        {
            const double fastLeft = 512;
            const double cpuLeft = 624;
            const double swatchWidth = 96;
            const double swatchHeight = 56;
            const double centreX = 48;
            const double comparisonX = 80;
            const double centreY = 28;

            int fastX = Pixel(fastLeft);
            int cpuX = Pixel(cpuLeft);
            int firstY = Pixel(top);
            int pixelWidth = Pixel(fastLeft + swatchWidth) - fastX;
            int pixelHeight = Pixel(top + swatchHeight) - firstY;
            int cpuPixelWidth = Pixel(cpuLeft + swatchWidth) - cpuX;
            double horizontalOffset = (cpuLeft - fastLeft) * scale;
            int expectedHorizontalOffset = (int)Math.Round(horizontalOffset);
            bool originsAlign = Math.Abs(horizontalOffset - expectedHorizontalOffset) <= 1e-8 &&
                cpuX - fastX == expectedHorizontalOffset && pixelWidth == cpuPixelWidth &&
                pixelHeight > 0;

            Rgb fastFirst = Read(fastLeft + centreX, top + centreY, $"{description} fast centre");
            Rgb fastSecond = Read(fastLeft + comparisonX, top + centreY, $"{description} fast comparison");
            Rgb cpuFirst = Read(cpuLeft + centreX, top + centreY, $"{description} CPU centre");
            Rgb cpuSecond = Read(cpuLeft + comparisonX, top + centreY, $"{description} CPU comparison");
            RequireGradientVariation(fastFirst, fastSecond, $"{description} fast-path swatch");
            RequireGradientVariation(cpuFirst, cpuSecond, $"{description} CPU swatch");

            if (!centredRadial)
            {
                RequirePartialLinearCorner(fastLeft, top, description + " fast-path");
                if (!originsAlign)
                    RequirePartialLinearCorner(cpuLeft, top, description + " CPU");
            }

            if (!originsAlign)
                return $"whole-swatch comparison skipped at non-pixel-aligned scale {scale:R}; both swatches vary";

            int maximumDifference = 0;
            for (int row = 0; row < pixelHeight; row++)
            for (int column = 0; column < pixelWidth; column++)
            {
                int fastOffset = ((firstY + row) * screenshot.Width + fastX + column) * 4;
                int cpuOffset = ((firstY + row) * screenshot.Width + cpuX + column) * 4;
                for (int channel = 0; channel < 4; channel++)
                {
                    int difference = Math.Abs(screenshot.Pixels[fastOffset + channel] -
                        screenshot.Pixels[cpuOffset + channel]);
                    maximumDifference = Math.Max(maximumDifference, difference);
                    if (difference > 1)
                        throw new InvalidOperationException($"The {description} fast-path/CPU pixels differed by {difference} at swatch pixel ({column},{row}), channel {channel}; the allowed difference is one channel step.");
                }
            }

            return $"{pixelWidth}x{pixelHeight}, max channel difference={maximumDifference}";
        }

        void RequirePartialLinearCorner(double left, double top, string description)
        {
            const double radius = 14.25;
            int firstColumn = Math.Max(1, (int)Math.Ceiling(radius * .25 * scale));
            int lastColumn = (int)Math.Floor(radius * .95 * scale);
            int lastRow = (int)Math.Ceiling(radius * .75 * scale);
            double fullRow = radius + 8;

            for (int column = firstColumn; column <= lastColumn; column++)
            {
                double sampleX = left + column / scale;
                Rgb outside = Read(sampleX, top - 1 / scale, $"{description} outside corner");
                Rgb full = Read(sampleX, top + fullRow, $"{description} full corner interior");

                for (int row = 0; row <= lastRow; row++)
                {
                    Rgb edge = Read(sampleX, top + row / scale, $"{description} rounded corner");
                    if (IsBetween(edge.R, outside.R, full.R) || IsBetween(edge.G, outside.G, full.G) ||
                        IsBetween(edge.B, outside.B, full.B))
                        return;
                }
            }

            throw new InvalidOperationException($"The {description} swatch has no partially covered top-left corner pixel at scale {scale:R}.");
        }

        static void RequireGradientVariation(Rgb first, Rgb second, string description)
        {
            if (Math.Max(Math.Abs(first.R - second.R), Math.Max(Math.Abs(first.G - second.G),
                    Math.Abs(first.B - second.B))) < 32)
                throw new InvalidOperationException($"The {description} is absent or has no visible gradient variation.");
        }

        static bool IsBetween(byte value, byte first, byte second)
        {
            int minimum = Math.Min(first, second);
            int maximum = Math.Max(first, second);
            return maximum - minimum >= 8 && value > minimum + 1 && value < maximum - 1;
        }

        (Rgb Colour, double X, double Y) ReadGradientAt(double logicalX, double logicalY, string part)
        {
            return (Read(logicalX, logicalY, part), (Pixel(logicalX) + .5) / scale, (Pixel(logicalY) + .5) / scale);
        }

        static double EllipsePosition(double x, double y)
        {
            double dx = (x - 94) / (Math.Sqrt(2) * 130);
            double dy = (y - 436) / (Math.Sqrt(2) * 60);
            return Math.Sqrt(dx * dx + dy * dy);
        }

        static Rgb Interpolate(Rgb start, Rgb end, double amount) => new(
            (byte)Math.Round(start.R + (end.R - start.R) * amount, MidpointRounding.AwayFromZero),
            (byte)Math.Round(start.G + (end.G - start.G) * amount, MidpointRounding.AwayFromZero),
            (byte)Math.Round(start.B + (end.B - start.B) * amount, MidpointRounding.AwayFromZero));

        static void ExpectWithinOneChannel(Rgb actual, Rgb expected, string part)
        {
            if (Math.Abs(actual.R - expected.R) > 1 || Math.Abs(actual.G - expected.G) > 1 ||
                Math.Abs(actual.B - expected.B) > 1)
                throw new InvalidOperationException($"The {part} pixel was {Format(actual)}; expected {Format(expected)} within one channel value.");
        }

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

        void ExpectNear(double logicalX, double logicalY, Rgb expected, int tolerance, string part)
        {
            Rgb actual = Read(logicalX, logicalY, part);
            if (Math.Abs(actual.R - expected.R) > tolerance || Math.Abs(actual.G - expected.G) > tolerance ||
                Math.Abs(actual.B - expected.B) > tolerance)
                throw new InvalidOperationException($"The {part} pixel was RGB({actual.R},{actual.G},{actual.B}); expected RGB({expected.R},{expected.G},{expected.B}) within {tolerance} per channel.");
        }

        static Rgb Blend(Rgb background, Rgb foreground, byte alpha) => new(
            (byte)((background.R * (255 - alpha) + foreground.R * alpha + 127) / 255),
            (byte)((background.G * (255 - alpha) + foreground.G * alpha + 127) / 255),
            (byte)((background.B * (255 - alpha) + foreground.B * alpha + 127) / 255));

        (int Width, int Height) FindBrightInk(double logicalX, double logicalY, double logicalWidth,
            double logicalHeight, string part)
        {
            int left = checked((int)Math.Floor(logicalX * scale));
            int top = checked((int)Math.Floor(logicalY * scale));
            int right = Math.Min(screenshot.Width, checked((int)Math.Ceiling((logicalX + logicalWidth) * scale)));
            int bottom = Math.Min(screenshot.Height, checked((int)Math.Ceiling((logicalY + logicalHeight) * scale)));
            int inkLeft = right;
            int inkTop = bottom;
            int inkRight = -1;
            int inkBottom = -1;

            for (int y = top; y < bottom; y++)
            for (int x = left; x < right; x++)
            {
                int offset = checked((y * screenshot.Width + x) * 4);
                if (screenshot.Pixels[offset + 2] < 100 || screenshot.Pixels[offset + 1] < 100 || screenshot.Pixels[offset] < 100)
                    continue;

                inkLeft = Math.Min(inkLeft, x);
                inkTop = Math.Min(inkTop, y);
                inkRight = Math.Max(inkRight, x);
                inkBottom = Math.Max(inkBottom, y);
            }

            if (inkRight < inkLeft)
                throw new InvalidOperationException($"The {part} has no bright text pixels in its expected region.");

            return (inkRight - inkLeft + 1, inkBottom - inkTop + 1);
        }

        return $"{joinSamples}; route={Format(Read(240, 174, "route straight"))}/" +
            $"{Format(Read(299, 175, "route bend"))}, highlight={Format(Read(400, 190, "route highlight"))}; " +
            $"transformed fill={Format(Read(328, 175, "transformed fill"))}, hole={Format(Read(338, 175, "fill hole"))}; " +
            $"dashes={Format(Read(386, 174, "painted dash"))}/{Format(Read(396, 174, "dash gap"))}; " +
            $"nested text clip={textClipSamples}; gradients={gradientSamples}; affine text rotated={rotatedCaption.Width}×{rotatedCaption.Height}, upright={uprightCaption.Width}×{uprightCaption.Height}; " +
            $"asymmetric image={Format(Read(534, 209, "rotated image top"))}/{Format(Read(534, 229, "rotated image bottom"))}, clipped fill boundary verified";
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
        internal static readonly (Rgb Canvas, Rgb Fill, Rgb Outline, Rgb Accent, Rgb Contrast, Rgb Motion,
            Rgb Route, Rgb RouteHighlight, Rgb Contour, Rgb Dashed, Rgb ImageFirstColour,
            Rgb ImageSecondColour, Rgb TransformedFillColour) Value =
            (new(24, 24, 24), new(32, 48, 64), new(224, 56, 48), new(40, 200, 96), new(40, 110, 230),
                new(5, 122, 209), new(224, 80, 160), new(255, 210, 40), new(40, 190, 220), new(255, 150, 40),
                new(224, 80, 160), new(40, 200, 96), new(245, 70, 190));
    }
}
