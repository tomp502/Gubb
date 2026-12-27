using Gubb.UiPilot;

internal static class CssEffectsCase
{
    private const int MinimumChangedPixels = 100;
    private const int MaximumRestoredPixelDifferences = 100;

    internal static async Task RunAsync(GubbTestApp app, string expectedRenderer, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        await window.ActivateMainWindowForScreenshotAsync(token);

        GubbTestWindowGeometry initial = await window.ReadGeometryAsync(token);
        string rendererName = expectedRenderer switch
        {
            "gdi" => "GDI",
            "software" => "Software",
            "d3d11" => "Direct3D11",
            "d3d12" => "Direct3D12",
            "opengl" => "OpenGL",
            "vulkan" => "Vulkan",
            _ => throw new ArgumentOutOfRangeException(nameof(expectedRenderer))
        };
        if (initial.Host != "Win32" || !string.Equals(initial.Renderer, rendererName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Expected the Win32 {rendererName} CSS blur sample; observed host={initial.Host}, renderer={initial.Renderer}.");

        GubbTestElement status = window.ById("blur-status");
        GubbTestElement off = window.ById("blur-off");
        GubbTestElement control = window.ById("control-blur");
        GubbTestElement backdrop = window.ById("backdrop-blur");

        await status.ExpectTextAsync("Backdrop | centre | compact", token);
        RunnerScreenshotSupport.PixelPatch backdropPixels = await CapturePatchAsync(window, initial,
            left: 180, top: 190, width: 420, height: 150, description: "CSS blur panel", token: token);

        await off.ClickAsync(token);
        await status.ExpectTextAsync("Off | centre | compact", token);
        RunnerScreenshotSupport.PixelPatch offPixels = await CaptureChangedPatchAsync(window, initial,
            backdropPixels, left: 180, top: 190, width: 420, height: 150, description: "Off blur mode", token);

        await control.ClickAsync(token);
        await status.ExpectTextAsync("Control | centre | compact", token);
        RunnerScreenshotSupport.PixelPatch controlPixels = await CaptureChangedPatchAsync(window, initial,
            offPixels, left: 180, top: 190, width: 420, height: 150, description: "Control blur mode", token);

        int backdropChanged = backdropPixels.CountChangedPixels(offPixels);
        int controlChanged = backdropPixels.CountChangedPixels(controlPixels);
        if (backdropChanged < MinimumChangedPixels || controlChanged < MinimumChangedPixels)
            throw new InvalidOperationException($"CSS blur did not change enough pixels in the same panel interior: Backdrop-to-Off={backdropChanged}, Backdrop-to-Control={controlChanged}, minimum={MinimumChangedPixels}.");

        await backdrop.ClickAsync(token);
        await status.ExpectTextAsync("Backdrop | centre | compact", token);
        RunnerScreenshotSupport.PixelPatch restoredBackdropPixels = await CaptureChangedPatchAsync(window, initial,
            controlPixels, left: 180, top: 190, width: 420, height: 150,
            description: "restored Backdrop blur mode", token: token);
        int restoredDifferences = backdropPixels.CountChangedPixels(restoredBackdropPixels);
        if (restoredDifferences > MaximumRestoredPixelDifferences)
            throw new InvalidOperationException($"Restored Backdrop pixels differ from the initial Backdrop capture: changed={restoredDifferences}, maximum={MaximumRestoredPixelDifferences}.");

        RunnerScreenshotSupport.PixelPatch logBeforeScroll = await CapturePatchAsync(window, initial,
            left: 26, top: 126, width: 100, height: 36, description: "exposed build log", token: token);
        await window.ById("css-blur-scroll-witness").WheelAsync(GubbTestWheelAxis.Vertical, -1, token);
        RunnerScreenshotSupport.PixelPatch logAfterScroll = await CaptureChangedPatchAsync(window, initial,
            logBeforeScroll, left: 26, top: 126, width: 100, height: 36, description: "exposed build log scroll", token);
        int scrollChanged = logBeforeScroll.CountChangedPixels(logAfterScroll);

        await window.ById("move-edge").ClickAsync(token);
        await status.ExpectTextAsync("Backdrop | edge | compact", token);
        await window.ById("move-edge").ClickAsync(token);
        await status.ExpectTextAsync("Backdrop | centre | compact", token);

        Console.WriteLine($"CSS blur renderer pixels: renderer={initial.Renderer}; Backdrop-to-Off changed {backdropChanged} pixels and Backdrop-to-Control changed {controlChanged} pixels in the same interior patch; one wheel detent changed {scrollChanged} pixels in the exposed log; Backdrop and move/restore remained operable.");
    }

    private static async Task<RunnerScreenshotSupport.PixelPatch> CapturePatchAsync(GubbTestWindow window,
        GubbTestWindowGeometry initial, double left, double top, double width, double height,
        string description, CancellationToken token)
    {
        var (geometry, screenshot) = await RunnerScreenshotSupport.CaptureCurrentClientAsync(window, token);
        if (!RunnerScreenshotSupport.SameClientGeometry(initial, geometry))
            throw new InvalidOperationException($"The CSS blur window geometry changed while capturing the {description}.");

        GubbTestWindowInfo content = window.WindowInfo
            ?? throw new InvalidDataException("The authenticated CSS blur window content offset was not available.");
        return RunnerScreenshotSupport.CapturePatch(screenshot, geometry, content,
            left, top, width, height);
    }

    private static async Task<RunnerScreenshotSupport.PixelPatch> CaptureChangedPatchAsync(GubbTestWindow window,
        GubbTestWindowGeometry initial, RunnerScreenshotSupport.PixelPatch baseline,
        double left, double top, double width, double height, string description, CancellationToken token)
    {
        GubbTestWindowInfo content = window.WindowInfo
            ?? throw new InvalidDataException("The authenticated CSS blur window content offset was not available.");
        var (_, screenshot) = await RunnerScreenshotSupport.CaptureUntilAsync(window, initial,
            (_, currentScreenshot) => RunnerScreenshotSupport.CapturePatch(currentScreenshot, initial, content,
                left, top, width, height).CountChangedPixels(baseline) >= MinimumChangedPixels,
            operation: description, token: token);
        return RunnerScreenshotSupport.CapturePatch(screenshot, initial, content,
            left, top, width, height);
    }
}
