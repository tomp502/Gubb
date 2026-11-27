using Gubb.Testing;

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

        await display.ExpectTextAsync("12", token);
        await window.ById("digit7").ClickAsync(token);
        await display.ExpectTextAsync("127", token);
        await window.ActivateCaptionCloseAsync(token);
    }
}
