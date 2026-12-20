using Gubb.UiPilot;

internal static class CalculatorXpCaptionCase
{
    internal static async Task RunNavigationAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestElement display = window.ById("display");
        GubbTestWindowGeometry initial = await window.ReadGeometryAsync(token);
        if (initial.Host != "Win32" || initial.Renderer != "Vulkan" || initial.Frame != "Gubb-drawn")
            throw new InvalidOperationException($"The Calculator navigation case requires Win32 Vulkan with a Gubb-drawn frame; observed {initial.Host}/{initial.Renderer}/{initial.Frame}.");
        if (initial.ThemeAppearance is not ("Light" or "Dark") || initial.ContentWidth <= 352)
            throw new InvalidOperationException($"The Calculator did not start with a supported theme and room to resize above its 320-unit minimum; observed {initial.ThemeAppearance}/{initial.ContentWidth:0.##}.");

        GubbTestElement digit7 = window.ById("digit7");
        await digit7.ClickAsync(token);
        await digit7.ExpectFocusedAsync(token);
        await window.PressAsync(GubbTestKey.Tab, token);
        await window.ById("digit8").ExpectFocusedAsync(token);
        await window.PressAsync(GubbTestKey.Tab, token);
        await window.ById("digit9").ExpectFocusedAsync(token);
        await window.PressAsync(GubbTestKey.Tab, token);
        await window.ById("multiply").ExpectFocusedAsync(token);
        await window.PressAsync(GubbTestKey.Tab, token);
        await window.ById("digit4").ExpectFocusedAsync(token);

        await window.ById("digit0").ClickAsync(token);
        await display.ExpectTextAsync("70", token);
        await window.PressAsync(GubbTestKey.Tab, token);
        await window.ById("decimal").ExpectFocusedAsync(token);
        await window.PressAsync(GubbTestKey.Tab, token);
        GubbTestElement equals = window.ById("equals");
        await equals.ExpectFocusedAsync(token);

        double targetWidth = initial.ContentWidth - 32;
        if (targetWidth <= 320 || targetWidth >= initial.ContentWidth)
            throw new InvalidOperationException($"The Calculator resize target {targetWidth:0.##} is not a shrink above its 320-unit minimum.");
        GubbTestWindowGeometry resized = await window.ResizeRightEdgeAsync(targetWidth, token);
        double pixelTolerance = 1 / initial.Scale;
        if (resized.Id != initial.Id || resized.Handle != initial.Handle || resized.Renderer != initial.Renderer ||
            resized.Frame != initial.Frame || Math.Abs(resized.ContentWidth - targetWidth) > pixelTolerance ||
            Math.Abs(resized.ContentHeight - initial.ContentHeight) > pixelTolerance)
            throw new InvalidOperationException($"The Calculator right-edge resize did not keep the same window and height at the requested width; observed {resized.ContentWidth:0.##}x{resized.ContentHeight:0.##}.");
        await display.ExpectTextAsync("70", token);
        await equals.ExpectFocusedAsync(token);

        int pressesToInstrument = initial.ThemeAppearance == "Light" ? 2 : 1;
        for (int press = 0; press < pressesToInstrument; press++)
            await window.PressAsync(GubbTestKey.F6, token);
        await display.ExpectTextAsync("70", token);
        await equals.ExpectFocusedAsync(token);
        await CaptureInstrumentFillAsync(window, display, resized, token);
    }

    private static readonly RunnerScreenshotSupport.Rgb InstrumentDisplayFill = new(0x07, 0x10, 0x19);

    private static async Task CaptureInstrumentFillAsync(
        GubbTestWindow window, GubbTestElement display, GubbTestWindowGeometry expectedGeometry,
        CancellationToken token)
    {
        const double patchSize = 8;
        GubbTestWindowInfo content = window.WindowInfo
            ?? throw new InvalidDataException("The Calculator window did not expose its authenticated content offset.");
        GubbTestElementObservation observed = await display.ObserveForCaseAsync(token);
        if (!observed.Visible || observed.Left is not { } displayLeft || observed.Top is not { } displayTop ||
            observed.Width is not { } displayWidth || observed.Height is not { } displayHeight ||
            displayWidth <= patchSize || displayHeight < patchSize)
            throw new InvalidDataException("The Calculator display did not publish visible bounds for its background check.");

        double patchTop = displayTop + (displayHeight - patchSize) / 2;
        double patchLeft = displayLeft + displayWidth * 0.15;
        if (displayLeft < 0 || displayTop < 0 ||
            displayLeft + displayWidth > expectedGeometry.ContentWidth + 1 ||
            displayTop + displayHeight > expectedGeometry.ContentHeight + 1 ||
            patchLeft < displayLeft || patchLeft + patchSize > displayLeft + displayWidth ||
            patchTop < displayTop || patchTop + patchSize > displayTop + displayHeight)
            throw new InvalidDataException("The Calculator display background patch fell outside its observed bounds.");

        await RunnerScreenshotSupport.CaptureUntilAsync(window, expectedGeometry,
            (currentGeometry, currentScreenshot) =>
            {
                if (currentGeometry.ThemeAppearance != "Dark")
                    return false;

                RunnerScreenshotSupport.PixelPatch patch = RunnerScreenshotSupport.CapturePatch(
                    currentScreenshot, currentGeometry, content, patchLeft, patchTop, patchSize, patchSize);
                return patch.IsSolidColour(InstrumentDisplayFill);
            }, "Dark Instrument display", token);
    }

    internal static async Task RunAsync(GubbTestApp app, int pressesToXp, CancellationToken token,
        bool requireXpCaptionGeometry = false)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestElement display = window.ById("display");

        await display.ExpectTextAsync("0", token);
        await window.ById("digit1").ClickAsync(token);
        await window.ById("digit2").ClickAsync(token);
        await display.ExpectTextAsync("12", token);

        for (int i = 0; i < pressesToXp; i++)
        {
            await window.PressAsync(GubbTestKey.F6, token);
            await display.ExpectTextAsync("12", token);
        }

        GubbTestWindowGeometry geometry = await window.ReadGeometryAsync(token);
        bool wayland = geometry.Host == "Wayland";
        bool validWindowHandle = wayland ? geometry.Handle == 0 : geometry.Handle != 0;
        GubbTestElementObservation initialDisplay = await display.ObserveForCaseAsync(token);
        if (initialDisplay.Width is not { } initialDisplayWidth || initialDisplay.Height is not { } initialDisplayHeight ||
            initialDisplay.Left is not { } initialDisplayLeft || initialDisplay.Top is not { } initialDisplayTop ||
            initialDisplayWidth <= 0 || initialDisplayHeight <= 0 || initialDisplayLeft < 0 || initialDisplayTop < 0 ||
            initialDisplayLeft + initialDisplayWidth > geometry.ContentWidth + 1 ||
            initialDisplayTop + initialDisplayHeight > geometry.ContentHeight + 1)
            throw new InvalidOperationException("The initial Calculator display did not publish valid bounds inside its window content.");
        GubbTestCaptionButtonReceipt hit = await window.ReadCaptionButtonHitAsync(
            GubbTestCaptionButton.Maximise, token);
        bool validHitCodes = wayland
            ? hit.ExpectedHitCode == -1 && hit.ActualHitCode == -1
            : hit.ExpectedHitCode == hit.ActualHitCode;
        double expectedXpTop = Math.Round(4 * hit.Scale) / hit.Scale;
        double expectedXpHeight = Math.Round(32 * hit.Scale) / hit.Scale - expectedXpTop;
        bool validXpGeometry = !requireXpCaptionGeometry ||
            geometry.ThemeAppearance == "Light" && Math.Abs(hit.Width - 32) <= 0.01 &&
            Math.Abs(hit.Top - expectedXpTop) <= 0.01 && Math.Abs(hit.Height - expectedXpHeight) <= 0.01;
        if (hit.Button != GubbTestCaptionButton.Maximise || hit.WindowId != geometry.Id || hit.WindowHandle != geometry.Handle ||
            !validWindowHandle || !validHitCodes || !validXpGeometry ||
            hit.AttemptedInputEvents != 0 || hit.InsertedInputEvents != 0)
            throw new InvalidOperationException("The Calculator Maximise hit did not match its observed window or remain a zero-input check.");

        GubbTestCaptionButtonActionReceipt cancelled = await window.CancelCaptionButtonDragAsync(
            GubbTestCaptionButton.Maximise, token);
        bool validCancelHitCodes = wayland
            ? cancelled.ExpectedHitCode == -1 && cancelled.ActualHitCode == -1
            : cancelled.ExpectedHitCode == cancelled.ActualHitCode;
        if (cancelled.Button != GubbTestCaptionButton.Maximise || cancelled.WindowId != hit.WindowId ||
            cancelled.WindowHandle != hit.WindowHandle || !cancelled.Cancelled ||
            cancelled.MaximisedBefore || cancelled.MaximisedAfter != false ||
            !validCancelHitCodes ||
            cancelled.AttemptedInputEvents != 2 || cancelled.InsertedInputEvents != 2)
            throw new InvalidOperationException("The Calculator Maximise drag-off did not cancel on the same window with two admitted events.");

        GubbTestCaptionButtonActionReceipt maximised = await window.ToggleCaptionMaximiseAsync(token);
        bool validMaximiseHitCodes = wayland
            ? maximised.ExpectedHitCode == -1 && maximised.ActualHitCode == -1
            : maximised.ExpectedHitCode == maximised.ActualHitCode;
        if (maximised.Button != GubbTestCaptionButton.Maximise || maximised.MaximisedBefore ||
            maximised.MaximisedAfter != true || maximised.Cancelled ||
            !validMaximiseHitCodes ||
            maximised.AttemptedInputEvents != 2 || maximised.InsertedInputEvents != 2 ||
            maximised.WindowId != geometry.Id || maximised.WindowHandle != geometry.Handle)
            throw new InvalidOperationException("The Calculator Maximise action did not use two admitted events on the observed window.");

        GubbTestWindowGeometry maximisedGeometry = await window.ReadGeometryAsync(token);
        GubbTestElementObservation maximisedDisplay = await display.ObserveForCaseAsync(token);
        if (maximisedDisplay.Left is not { } displayLeft || maximisedDisplay.Top is not { } displayTop ||
            maximisedDisplay.Width is not { } displayWidth || maximisedDisplay.Height is not { } displayHeight)
            throw new InvalidOperationException("The maximised Calculator display did not publish its bounds.");
        if (maximisedGeometry.Id != geometry.Id || maximisedGeometry.Handle != geometry.Handle ||
            maximisedGeometry.ContentWidth <= geometry.ContentWidth || maximisedGeometry.ContentHeight <= geometry.ContentHeight ||
            displayWidth <= initialDisplayWidth || displayHeight <= 0 ||
            displayLeft < 0 || displayTop < 0 ||
            displayLeft + displayWidth > maximisedGeometry.ContentWidth + 1 ||
            displayTop + displayHeight > maximisedGeometry.ContentHeight + 1)
            throw new InvalidOperationException("The maximised Calculator did not publish larger same-window geometry with a visible display inside its content bounds.");

        GubbTestCaptionButtonActionReceipt restored = await window.ToggleCaptionMaximiseAsync(token);
        bool validRestoreHitCodes = wayland
            ? restored.ExpectedHitCode == -1 && restored.ActualHitCode == -1
            : restored.ExpectedHitCode == restored.ActualHitCode;
        if (restored.Button != GubbTestCaptionButton.Maximise || !restored.MaximisedBefore ||
            restored.MaximisedAfter != false || restored.Cancelled ||
            !validRestoreHitCodes ||
            restored.AttemptedInputEvents != 2 || restored.InsertedInputEvents != 2 ||
            restored.WindowId != geometry.Id || restored.WindowHandle != geometry.Handle)
            throw new InvalidOperationException("The Calculator Restore action did not use two admitted events on the same window.");
        GubbTestWindowGeometry restoredGeometry = await window.ReadGeometryAsync(token);
        double physicalPixelTolerance = 1 / geometry.Scale;
        if (restoredGeometry.Id != geometry.Id || restoredGeometry.Handle != geometry.Handle ||
            Math.Abs(restoredGeometry.ContentWidth - geometry.ContentWidth) > physicalPixelTolerance ||
            Math.Abs(restoredGeometry.ContentHeight - geometry.ContentHeight) > physicalPixelTolerance)
            throw new InvalidOperationException("The Calculator Restore action did not return to its original geometry within one physical pixel.");

        await display.ExpectTextAsync("12", token);
        await window.ById("digit7").ClickAsync(token);
        await display.ExpectTextAsync("127", token);

        await window.PressAsync(GubbTestKey.Escape, token);
        await display.ExpectTextAsync("0", token);
        await window.PressAsync(GubbTestKey.Digit7, token);
        await display.ExpectTextAsync("7", token);
        await window.ById("add").ClickAsync(token);
        await window.PressAsync(GubbTestKey.Digit7, token);
        await display.ExpectTextAsync("7", token);
        await window.PressAsync(GubbTestKey.Enter, token);
        await display.ExpectTextAsync("14", token);
        await window.PressAsync(GubbTestKey.Escape, token);
        await display.ExpectTextAsync("0", token);
        await window.ActivateCaptionCloseAsync(token);
    }
}
