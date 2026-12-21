using Gubb.UiPilot;
using System.Diagnostics;

internal static class ImageFitCase
{
    private static readonly RunnerScreenshotSupport.Rgb Background = new(35, 75, 125);

    internal static async Task RunAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestWindowGeometry initialGeometry = await window.ReadGeometryAsync(token);
        GubbTestWindowInfo info = window.WindowInfo
            ?? throw new InvalidDataException("The authenticated image form window information was unavailable.");
        bool frameIsGubbDrawn = info.Host switch
        {
            "Win32" => info.Frame == "Gubb-drawn",
            "Wayland" => info.Frame.StartsWith("Gubb-drawn", StringComparison.Ordinal),
            _ => false
        };
        Require(frameIsGubbDrawn, "The image-fit case requires its opt-in Gubb-drawn frame.");
        Require(info.Renderer is "GDI" or "Vulkan", $"The image form reported unsupported renderer '{info.Renderer}'.");

        GubbTestElement image = window.ById("raster-image");
        GubbTestElement sourceState = window.ById("raster-source-state");
        GubbTestElement fitState = window.ById("raster-fit-state");
        GubbTestElement fitCycle = window.ById("raster-fit-cycle");
        GubbTestElement sourceCycle = window.ById("raster-source-cycle");

        await sourceState.ExpectTextAsync(
            "Image A: 128 × 80; opaque, transparent and half-transparent markers", token);
        await fitState.ExpectTextAsync("Fit: contain", token);
        GubbTestControlState initialImage = await image.ReadStateAsync(token);
        GubbTestBounds initialBounds = RequireImageBounds(initialImage);
        Require(Math.Abs(initialBounds.Width - 420) < 1,
            $"The image sample changed its original 420-pixel image placement: {initialBounds}.");

        if (info.Host == "Win32")
            await fitCycle.MovePointerToAsync(TimeSpan.Zero, token);
        var (stableGeometry, initialScreenshot) = await RunnerScreenshotSupport.CaptureStableAsync(window, token);
        Require(RunnerScreenshotSupport.SameClientGeometry(initialGeometry, stableGeometry),
            "The image form window changed during its initial screenshot.");
        AssertLandscapeMarkers(initialScreenshot, stableGeometry, info, initialBounds, expectSideBars: true);

        await fitCycle.ClickAsync(token);
        await fitState.ExpectTextAsync("Fit: cover", token);
        var (coverGeometry, coverScreenshot) = await RunnerScreenshotSupport.CaptureUntilAsync(window, stableGeometry,
            (_, screenshot) => HasLandscapeMarkers(screenshot, stableGeometry, info, initialBounds,
                expectSideBars: false), "Raster A cover fit", token);
        AssertLandscapeMarkers(coverScreenshot, coverGeometry, info, initialBounds, expectSideBars: false);

        RunnerScreenshotSupport.PixelPatch coverMarker = CapturePatch(coverScreenshot, coverGeometry, info,
            initialBounds.Left + 39, initialBounds.Top + 11, 4, 4);
        Require(coverMarker.CountPixels(IsWhite) >= 12,
            "The upper-left white marker did not appear at its centred-crop position in Cover mode.");

        await fitCycle.ClickAsync(token);
        await fitState.ExpectTextAsync("Fit: fill", token);
        var (fillGeometry, fillScreenshot) = await RunnerScreenshotSupport.CaptureUntilAsync(window, stableGeometry,
            (_, screenshot) => CapturePatch(screenshot, stableGeometry, info,
                initialBounds.Left + 39, initialBounds.Top + 11, 4, 4).CountPixels(IsRed) >= 12,
            "Raster A fill fit", token);
        RunnerScreenshotSupport.PixelPatch fillMarker = CapturePatch(fillScreenshot, fillGeometry, info,
            initialBounds.Left + 39, initialBounds.Top + 11, 4, 4);
        Require(fillMarker.CountPixels(IsWhite) == 0 && fillMarker.CountPixels(IsRed) >= 12,
            "Fill did not stretch Raster A's upper-left marker below its Cover position.");

        await fitCycle.ClickAsync(token);
        await fitState.ExpectTextAsync("Fit: contain", token);
        await fitCycle.ClickAsync(token);
        await fitState.ExpectTextAsync("Fit: cover", token);
        var (restoredCoverGeometry, restoredCoverScreenshot) = await RunnerScreenshotSupport.CaptureUntilAsync(
            window, stableGeometry,
            (_, screenshot) => HasLandscapeMarkers(screenshot, stableGeometry, info, initialBounds,
                    expectSideBars: false) && HasWhiteCoverMarker(screenshot, stableGeometry, info, initialBounds),
            "Raster A Cover after Fill", token);
        AssertLandscapeMarkers(restoredCoverScreenshot, restoredCoverGeometry, info, initialBounds,
            expectSideBars: false);
        Require(HasWhiteCoverMarker(restoredCoverScreenshot, restoredCoverGeometry, info, initialBounds),
            "The white marker did not return to its centred-crop position after Fill.");

        RunnerScreenshotSupport.PixelPatch neighbourBeforeResize = CapturePatch(restoredCoverScreenshot,
            restoredCoverGeometry,
            info, 260, 350, 12, 12);
        GubbTestWindowGeometry resizedGeometry = await window.ResizeRightEdgeAsync(460, token);
        GubbTestControlState resizedImage = await image.ReadStateAsync(token);
        GubbTestBounds resizedBounds = RequireImageBounds(resizedImage);
        Require(Math.Abs(resizedBounds.Width - (resizedGeometry.ContentWidth - 68)) < 1,
            $"The image placement did not follow the resized content width: image={resizedBounds.Width:0.##}, content={resizedGeometry.ContentWidth:0.##}.");

        var (stableResizedGeometry, resizedScreenshot) = await CaptureAfterResizeAsync(window, token);
        Require(RunnerScreenshotSupport.SameClientGeometry(resizedGeometry, stableResizedGeometry),
            "The image form window changed during its resized screenshot.");
        AssertLandscapeMarkers(resizedScreenshot, stableResizedGeometry, info, resizedBounds, expectSideBars: false);
        RunnerScreenshotSupport.PixelPatch neighbourAfterResize = CapturePatch(resizedScreenshot,
            stableResizedGeometry, info, 260, 350, 12, 12);
        Require(neighbourBeforeResize.CountChangedPixels(neighbourAfterResize) == 0,
            "Resizing the image changed pixels in the unchanged source-cycle button.");

        await sourceCycle.ClickAsync(token);
        await sourceState.ExpectTextAsync("Image B: 80 × 128; tall asymmetric colour and alpha markers", token);
        GubbTestBounds portraitBounds = RequireImageBounds(await image.ReadStateAsync(token));
        var (portraitGeometry, portraitScreenshot) = await CaptureAfterResizeAsync(window, token);
        RunnerScreenshotSupport.PixelPatch centre = CapturePortraitCentre(portraitScreenshot,
            portraitGeometry, info, portraitBounds);
        Stopwatch captureTime = Stopwatch.StartNew();
        while (centre.CountPixels(IsOrange) < 20 && captureTime.Elapsed < TimeSpan.FromSeconds(1))
        {
            await Task.Delay(TimeSpan.FromMilliseconds(25), token);
            (portraitGeometry, portraitScreenshot) = await CaptureAfterResizeAsync(window, token);
            centre = CapturePortraitCentre(portraitScreenshot, portraitGeometry, info, portraitBounds);
        }

        Require(centre.CountPixels(IsOrange) >= 20,
            "Cycling to Raster B did not show its orange centre marker under cover fit.");
    }

    private static bool HasLandscapeMarkers(GubbTestScreenshot screenshot, GubbTestWindowGeometry geometry,
        GubbTestWindowInfo info, GubbTestBounds image, bool expectSideBars)
    {
        RunnerScreenshotSupport.PixelPatch leftEdge = CapturePatch(screenshot, geometry, info,
            image.Left + 2, image.Top + image.Height / 2 - 8, 6, 16);
        RunnerScreenshotSupport.PixelPatch rightEdge = CapturePatch(screenshot, geometry, info,
            image.Left + image.Width - 8, image.Top + image.Height / 2 - 8, 6, 16);
        int leftBackground = leftEdge.CountPixels(IsBackground);
        int rightBackground = rightEdge.CountPixels(IsBackground);
        int minimumBackground = leftEdge.Width * leftEdge.Height * 4 / 5;
        return expectSideBars
            ? leftBackground >= minimumBackground && rightBackground >= minimumBackground
            : leftBackground < minimumBackground && rightBackground < minimumBackground;
    }

    private static void AssertLandscapeMarkers(GubbTestScreenshot screenshot, GubbTestWindowGeometry geometry,
        GubbTestWindowInfo info, GubbTestBounds image, bool expectSideBars)
    {
        RunnerScreenshotSupport.PixelPatch top = CapturePatch(screenshot, geometry, info,
            image.Left + image.Width * 0.35 - 4, image.Top + 8, 8, 8);
        RunnerScreenshotSupport.PixelPatch bottom = CapturePatch(screenshot, geometry, info,
            image.Left + image.Width * 0.65 - 4, image.Top + image.Height - 16, 8, 8);
        Require(top.CountPixels(IsRed) >= 48,
            "Raster A's red upper marker was not visible inside the image clip.");
        Require(bottom.CountPixels(IsYellow) >= 48,
            "Raster A's yellow lower marker was not visible inside the image clip.");

        RunnerScreenshotSupport.PixelPatch leftEdge = CapturePatch(screenshot, geometry, info,
            image.Left + 2, image.Top + image.Height / 2 - 8, 6, 16);
        RunnerScreenshotSupport.PixelPatch rightEdge = CapturePatch(screenshot, geometry, info,
            image.Left + image.Width - 8, image.Top + image.Height / 2 - 8, 6, 16);
        int leftBackground = leftEdge.CountPixels(IsBackground);
        int rightBackground = rightEdge.CountPixels(IsBackground);
        int minimumBackground = leftEdge.Width * leftEdge.Height * 4 / 5;
        if (expectSideBars)
        {
            Require(leftBackground >= minimumBackground && rightBackground >= minimumBackground,
                "Contain did not leave the blue background visible at both sides of Raster A.");
            return;
        }

        Require(leftBackground < minimumBackground && rightBackground < minimumBackground,
            "Cover did not crop Raster A to both sides of the image clip.");
    }

    private static RunnerScreenshotSupport.PixelPatch CapturePatch(GubbTestScreenshot screenshot,
        GubbTestWindowGeometry geometry, GubbTestWindowInfo info,
        double left, double top, double width, double height) =>
        RunnerScreenshotSupport.CapturePatch(screenshot, geometry, info, left, top, width, height);

    private static bool HasWhiteCoverMarker(GubbTestScreenshot screenshot, GubbTestWindowGeometry geometry,
        GubbTestWindowInfo info, GubbTestBounds image) =>
        CapturePatch(screenshot, geometry, info, image.Left + 39, image.Top + 11, 4, 4)
            .CountPixels(IsWhite) >= 12;

    private static RunnerScreenshotSupport.PixelPatch CapturePortraitCentre(GubbTestScreenshot screenshot,
        GubbTestWindowGeometry geometry, GubbTestWindowInfo info, GubbTestBounds image) =>
        CapturePatch(screenshot, geometry, info, image.Left + image.Width / 2 - 3,
            image.Top + image.Height / 2 - 3, 6, 6);

    private static async Task<(GubbTestWindowGeometry Geometry, GubbTestScreenshot Screenshot)> CaptureAfterResizeAsync(
        GubbTestWindow window, CancellationToken token)
    {
        GubbTestWindowGeometry before = await window.ReadGeometryAsync(token);
        GubbTestScreenshot screenshot = await window.CaptureScreenshotAsync(token);
        GubbTestWindowGeometry after = await window.ReadGeometryAsync(token);
        Require(RunnerScreenshotSupport.SameClientGeometry(before, after),
            "The image form geometry changed during its screenshot.");
        Require(screenshot.Width == before.PixelWidth && screenshot.Height == before.PixelHeight &&
            screenshot.Pixels.Length == checked(screenshot.Width * screenshot.Height * 4),
            "The resized image screenshot did not match the authenticated client pixels.");
        return (before, screenshot);
    }

    private static GubbTestBounds RequireImageBounds(GubbTestControlState state) =>
        state.Status == GubbTestControlStateStatus.Present && state.Visible == true && state.Bounds is { } bounds
            ? bounds
            : throw new InvalidDataException($"The raster image was not visible with committed bounds: {state}.");

    private static bool IsBackground(RunnerScreenshotSupport.Rgb pixel) =>
        pixel.DistanceSquared(Background) <= 48;

    private static bool IsRed(RunnerScreenshotSupport.Rgb pixel) =>
        pixel.Red > 150 && pixel.Red > pixel.Green * 1.5 && pixel.Red > pixel.Blue * 1.5;

    private static bool IsYellow(RunnerScreenshotSupport.Rgb pixel) =>
        pixel.Red > 150 && pixel.Green > 120 && pixel.Blue < 100;

    private static bool IsWhite(RunnerScreenshotSupport.Rgb pixel) =>
        pixel.Red > 215 && pixel.Green > 215 && pixel.Blue > 215;

    private static bool IsOrange(RunnerScreenshotSupport.Rgb pixel) =>
        pixel.Red > 150 && pixel.Green is > 50 and < 180 && pixel.Blue < 100;

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
