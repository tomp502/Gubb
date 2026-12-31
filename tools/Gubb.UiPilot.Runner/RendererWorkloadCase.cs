using System.Diagnostics;
using Gubb.UiPilot;

internal static class RendererWorkloadCase
{
    private const double GradientSampleFraction = 0.1;

    private static readonly RunnerScreenshotSupport.Rgb[] GradientZeroTop =
        [new(220, 20, 20), new(20, 180, 40), new(190, 30, 180)];
    private static readonly RunnerScreenshotSupport.Rgb[] GradientZeroBottom =
        [new(20, 20, 220), new(220, 200, 20), new(20, 180, 180)];
    private static readonly RunnerScreenshotSupport.Rgb[] GradientOneTop = GradientZeroBottom;
    private static readonly RunnerScreenshotSupport.Rgb[] GradientOneBottom = GradientZeroTop;

    internal static async Task RunImagesAsync(GubbTestApp app, string expectedRenderer, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestWindowGeometry geometry = await RequireWindowAsync(window, expectedRenderer, token);
        GubbTestWindowInfo info = window.WindowInfo ?? throw new InvalidDataException("The workload window information was unavailable.");
        GubbTestElement first = window.ById("workload-image-first");
        GubbTestElement repeated = window.ById("workload-image-repeated");
        GubbTestElement distinct = window.ById("workload-image-distinct");
        GubbTestElement cycle = window.ById("workload-cycle");

        await cycle.MovePointerToAsync(TimeSpan.Zero, token);
        await AssertImagesAsync(window, geometry, info, first, repeated, distinct, firstIsA: true, token);
        for (int change = 0; change < 4; change++)
        {
            await cycle.ClickAsync(token);
            await AssertImagesAsync(window, geometry, info, first, repeated, distinct,
                firstIsA: change % 2 == 1, token);
        }
    }

    internal static async Task RunGradientsAsync(GubbTestApp app, string expectedRenderer, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestWindowGeometry geometry = await RequireWindowAsync(window, expectedRenderer, token);
        GubbTestWindowInfo info = window.WindowInfo ?? throw new InvalidDataException("The workload window information was unavailable.");
        GubbTestElement[] gradients =
        [window.ById("workload-gradient-one"), window.ById("workload-gradient-two"), window.ById("workload-gradient-three")];
        GubbTestElement cycle = window.ById("workload-gradient-cycle");

        await cycle.MovePointerToAsync(TimeSpan.Zero, token);
        await AssertGradientsAsync(window, geometry, info, gradients, variant: 0, token);
        for (int change = 0; change < 4; change++)
        {
            await cycle.ClickAsync(token);
            await AssertGradientsAsync(window, geometry, info, gradients, variant: (change + 1) % 2, token);
        }
    }

    private static async Task<GubbTestWindowGeometry> RequireWindowAsync(GubbTestWindow window,
        string expectedRenderer, CancellationToken token)
    {
        GubbTestWindowGeometry geometry = await window.ReadGeometryAsync(token);
        string rendererName = expectedRenderer == "gdi" ? "GDI" : "Vulkan";
        if (geometry.Host != "Win32" || geometry.Renderer != rendererName || geometry.Frame != "Gubb-drawn" ||
            geometry.ProcessId == 0 || geometry.ContentWidth != 640 || geometry.ContentHeight != 270)
            throw new InvalidDataException($"Expected a 640x270 Win32 Gubb-drawn {rendererName} workload window; observed {geometry.Host}/{geometry.Renderer}/{geometry.Frame} {geometry.ContentWidth}x{geometry.ContentHeight}.");
        return geometry;
    }

    private static async Task AssertImagesAsync(GubbTestWindow window, GubbTestWindowGeometry geometry,
        GubbTestWindowInfo info, GubbTestElement first, GubbTestElement repeated, GubbTestElement distinct, bool firstIsA,
        CancellationToken token)
    {
        GubbTestBounds firstBounds = await ReadBoundsAsync(first, "first image", token);
        GubbTestBounds repeatedBounds = await ReadBoundsAsync(repeated, "repeated image", token);
        GubbTestBounds distinctBounds = await ReadBoundsAsync(distinct, "distinct image", token);
        (GubbTestWindowGeometry readyGeometry, GubbTestScreenshot screenshot) =
            await RunnerScreenshotSupport.CaptureUntilAsync(window, geometry,
                (_, pixels) => firstIsA
                    ? HasRasterA(pixels, geometry, info, firstBounds)
                    : HasRasterB(pixels, geometry, info, firstBounds),
                $"first image {(firstIsA ? "A" : "B")}", token);
        if (!RunnerScreenshotSupport.SameClientGeometry(geometry, readyGeometry))
            throw new InvalidDataException("The workload window geometry changed while waiting for image pixels.");

        if (firstIsA)
            AssertRasterA(screenshot, geometry, info, firstBounds, "first image");
        else
            AssertRasterB(screenshot, geometry, info, firstBounds, "first image");
        AssertRasterA(screenshot, geometry, info, repeatedBounds, "repeated image");
        AssertRasterB(screenshot, geometry, info, distinctBounds, "distinct image");
    }

    private static async Task AssertGradientsAsync(GubbTestWindow window, GubbTestWindowGeometry geometry,
        GubbTestWindowInfo info, GubbTestElement[] controls, int variant, CancellationToken token)
    {
        RunnerScreenshotSupport.Rgb[] expectedTop = variant == 0 ? GradientZeroTop : GradientOneTop;
        RunnerScreenshotSupport.Rgb[] expectedBottom = variant == 0 ? GradientZeroBottom : GradientOneBottom;
        GubbTestBounds firstBounds = await ReadBoundsAsync(controls[0], "gradient 1", token);
        (GubbTestWindowGeometry readyGeometry, GubbTestScreenshot screenshot) =
            await RunnerScreenshotSupport.CaptureUntilAsync(window, geometry,
                (_, pixels) => HasGradientSamples(pixels, geometry, info, firstBounds,
                    expectedTop[0], expectedBottom[0]),
                $"gradient variant {variant}", token);
        if (!RunnerScreenshotSupport.SameClientGeometry(geometry, readyGeometry))
            throw new InvalidDataException("The workload window geometry changed while waiting for gradient pixels.");
        for (int index = 1; index < controls.Length; index++)
        {
            GubbTestBounds bounds = await ReadBoundsAsync(controls[index], $"gradient {index + 1}", token);
            if (!HasGradientSamples(screenshot, geometry, info, bounds, expectedTop[index], expectedBottom[index]))
                throw new InvalidDataException($"Gradient {index + 1}, variant {variant}, did not match its 10% and 90% colours.");
        }
    }

    private static void AssertRasterA(GubbTestScreenshot screenshot, GubbTestWindowGeometry geometry,
        GubbTestWindowInfo info, GubbTestBounds bounds, string name)
    {
        AssertPatch(screenshot, geometry, info, bounds.Left + bounds.Width * 0.35 - 4, bounds.Top + 10,
            8, 8, IsRed, $"{name} Raster A red marker");
        AssertPatch(screenshot, geometry, info, bounds.Left + bounds.Width * 0.65 - 4, bounds.Top + bounds.Height - 20,
            8, 8, IsYellow, $"{name} Raster A yellow marker");
    }

    private static void AssertRasterB(GubbTestScreenshot screenshot, GubbTestWindowGeometry geometry,
        GubbTestWindowInfo info, GubbTestBounds bounds, string name) =>
        AssertPatch(screenshot, geometry, info, bounds.Left + bounds.Width / 2 - 6,
            bounds.Top + bounds.Height / 2 - 6, 12, 12, IsOrange, $"{name} Raster B orange marker");

    private static void AssertPatch(GubbTestScreenshot screenshot, GubbTestWindowGeometry geometry,
        GubbTestWindowInfo info, double x, double y, double width, double height, Func<RunnerScreenshotSupport.Rgb, bool> matches,
        string description)
    {
        RunnerScreenshotSupport.PixelPatch patch = RunnerScreenshotSupport.CapturePatch(screenshot, geometry,
            info, x, y, width, height);
        if (patch.CountPixels(matches) < patch.Width * patch.Height * 3 / 4)
            throw new InvalidDataException($"The {description} did not match in its screenshot patch.");
    }

    private static bool HasGradientSamples(GubbTestScreenshot screenshot, GubbTestWindowGeometry geometry,
        GubbTestWindowInfo info, GubbTestBounds bounds, RunnerScreenshotSupport.Rgb top,
        RunnerScreenshotSupport.Rgb bottom)
    {
        double edgeOffset = Math.Round(bounds.Height * GradientSampleFraction - 2.5);
        double nearTop = bounds.Top + edgeOffset;
        double farTop = bounds.Top + bounds.Height - edgeOffset - 5;
        double patchLeft = bounds.Left + bounds.Width / 2;

        return HasColour(screenshot, geometry, info, patchLeft, nearTop,
                ColourInside(top, bottom, GradientSampleFraction)) &&
            HasColour(screenshot, geometry, info, patchLeft, farTop,
                ColourInside(bottom, top, GradientSampleFraction));
    }

    private static bool HasRasterA(GubbTestScreenshot screenshot, GubbTestWindowGeometry geometry,
        GubbTestWindowInfo info, GubbTestBounds bounds) =>
        HasPatch(screenshot, geometry, info, bounds.Left + bounds.Width * 0.35 - 4,
            bounds.Top + 10, 8, 8, IsRed) &&
        HasPatch(screenshot, geometry, info, bounds.Left + bounds.Width * 0.65 - 4,
            bounds.Top + bounds.Height - 20, 8, 8, IsYellow);

    private static bool HasRasterB(GubbTestScreenshot screenshot, GubbTestWindowGeometry geometry,
        GubbTestWindowInfo info, GubbTestBounds bounds) =>
        HasPatch(screenshot, geometry, info, bounds.Left + bounds.Width / 2 - 6,
            bounds.Top + bounds.Height / 2 - 6, 12, 12, IsOrange);

    private static bool HasPatch(GubbTestScreenshot screenshot, GubbTestWindowGeometry geometry,
        GubbTestWindowInfo info, double x, double y, double width, double height,
        Func<RunnerScreenshotSupport.Rgb, bool> matches)
    {
        RunnerScreenshotSupport.PixelPatch patch = RunnerScreenshotSupport.CapturePatch(screenshot, geometry,
            info, x, y, width, height);
        return patch.CountPixels(matches) >= patch.Width * patch.Height * 3 / 4;
    }

    private static bool HasColour(GubbTestScreenshot screenshot, GubbTestWindowGeometry geometry,
        GubbTestWindowInfo info, double x, double y, RunnerScreenshotSupport.Rgb expected)
    {
        RunnerScreenshotSupport.PixelPatch patch = RunnerScreenshotSupport.CapturePatch(screenshot, geometry,
            info, x, y, 5, 5);
        return patch.CountPixels(pixel => pixel.DistanceSquared(expected) <= 225) >= patch.Width * patch.Height * 4 / 5;
    }

    private static RunnerScreenshotSupport.Rgb ColourInside(RunnerScreenshotSupport.Rgb start,
        RunnerScreenshotSupport.Rgb end, double fraction) =>
        new((byte)Math.Round(start.Red + (end.Red - start.Red) * fraction),
            (byte)Math.Round(start.Green + (end.Green - start.Green) * fraction),
            (byte)Math.Round(start.Blue + (end.Blue - start.Blue) * fraction));

    private static GubbTestBounds RequireBounds(GubbTestControlState state, string name) =>
        state.Status == GubbTestControlStateStatus.Present && state.Visible == true && state.Bounds is { } bounds
            ? bounds
            : throw new InvalidDataException($"The {name} control was not visible with committed bounds: {state}.");

    private static async Task<GubbTestBounds> ReadBoundsAsync(GubbTestElement element, string name,
        CancellationToken token)
    {
        TimeSpan limit = TimeSpan.FromSeconds(1);
        long started = Stopwatch.GetTimestamp();
        GubbTestControlState state;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            state = await element.ReadStateAsync(token);
            if (state.Status != GubbTestControlStateStatus.NotReady)
                return RequireBounds(state, name);

            if (Stopwatch.GetElapsedTime(started) >= limit)
                break;

            await Task.Delay(TimeSpan.FromMilliseconds(25), token);
        }

        throw new TimeoutException($"The {name} control did not report committed bounds within {limit.TotalMilliseconds:0} ms.");
    }

    private static bool IsRed(RunnerScreenshotSupport.Rgb pixel) =>
        pixel.Red > 150 && pixel.Red > pixel.Green * 1.5 && pixel.Red > pixel.Blue * 1.5;

    private static bool IsYellow(RunnerScreenshotSupport.Rgb pixel) =>
        pixel.Red > 150 && pixel.Green > 120 && pixel.Blue < 100;

    private static bool IsOrange(RunnerScreenshotSupport.Rgb pixel) =>
        pixel.Red > 150 && pixel.Green is > 50 and < 180 && pixel.Blue < 100;
}
