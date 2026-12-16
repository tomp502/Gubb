using Gubb.UiPilot;

internal static class CalculatorXpCaptionCase
{
    internal static async Task RunAsync(GubbTestApp app, int pressesToXp, CancellationToken token)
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
        GubbTestElementObservation initialDisplay = await display.ObserveForCaseAsync(token);
        if (initialDisplay.Width is not { } initialDisplayWidth || initialDisplay.Height is not { } initialDisplayHeight ||
            initialDisplay.Left is not { } initialDisplayLeft || initialDisplay.Top is not { } initialDisplayTop ||
            initialDisplayWidth <= 0 || initialDisplayHeight <= 0 || initialDisplayLeft < 0 || initialDisplayTop < 0 ||
            initialDisplayLeft + initialDisplayWidth > geometry.ContentWidth + 1 ||
            initialDisplayTop + initialDisplayHeight > geometry.ContentHeight + 1)
            throw new InvalidOperationException("The initial Calculator display did not publish valid bounds inside its window content.");
        GubbTestCaptionButtonReceipt hit = await window.ReadCaptionButtonHitAsync(
            GubbTestCaptionButton.Maximise, token);
        if (hit.Button != GubbTestCaptionButton.Maximise || hit.WindowId != geometry.Id || hit.WindowHandle != geometry.Handle ||
            hit.WindowHandle == 0 || hit.ExpectedHitCode != hit.ActualHitCode ||
            hit.AttemptedInputEvents != 0 || hit.InsertedInputEvents != 0)
            throw new InvalidOperationException("The Calculator Maximise hit did not match its observed window or remain a zero-input check.");

        GubbTestCaptionButtonActionReceipt cancelled = await window.CancelCaptionButtonDragAsync(
            GubbTestCaptionButton.Maximise, token);
        if (cancelled.Button != GubbTestCaptionButton.Maximise || cancelled.WindowId != hit.WindowId ||
            cancelled.WindowHandle != hit.WindowHandle || !cancelled.Cancelled ||
            cancelled.MaximisedBefore || cancelled.MaximisedAfter != false ||
            cancelled.ExpectedHitCode != cancelled.ActualHitCode ||
            cancelled.AttemptedInputEvents != 2 || cancelled.InsertedInputEvents != 2)
            throw new InvalidOperationException("The Calculator Maximise drag-off did not cancel on the same window with two admitted events.");

        GubbTestCaptionButtonActionReceipt maximised = await window.ToggleCaptionMaximiseAsync(token);
        if (maximised.Button != GubbTestCaptionButton.Maximise || maximised.MaximisedBefore ||
            maximised.MaximisedAfter != true || maximised.Cancelled ||
            maximised.ExpectedHitCode != maximised.ActualHitCode ||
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
        if (restored.Button != GubbTestCaptionButton.Maximise || !restored.MaximisedBefore ||
            restored.MaximisedAfter != false || restored.Cancelled ||
            restored.ExpectedHitCode != restored.ActualHitCode ||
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
