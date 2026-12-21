using System.Diagnostics;
using Gubb.UiPilot;

internal static class SampleActionsCase
{
    internal static async Task RunQuoteAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestElement quantity = window.ById("quantity");
        GubbTestElement giftWrap = window.ById("gift-wrap");
        GubbTestElement total = window.ById("total");
        GubbTestElement validation = window.ById("validation");
        GubbTestElement reset = window.ById("reset");

        GubbTestTextState initialQuantity = await quantity.ReadTextStateAsync(token);
        Require(initialQuantity.Text == "1", "The quote quantity did not start at one.");
        await total.ExpectTextAsync("Total: £10.00", token);
        await validation.ExpectTextAsync(string.Empty, token);

        await quantity.ClickAsync(token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await quantity.TypeTextAsync("2", token);
        await total.ExpectTextAsync("Total: £20.00", token);

        await giftWrap.ClickAsync(token);
        await total.ExpectTextAsync("Total: £23.00", token);
        GubbTestControlState checkedGift = await giftWrap.ReadStateAsync(token);
        Require(checkedGift.Value?.IsChecked == true, "The quote gift-wrap choice did not become checked.");

        await quantity.ClickAsync(token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await quantity.TypeTextAsync("2x", token);
        await validation.ExpectTextAsync("Enter a whole quantity from 1 to 99.", token);
        await total.ExpectTextAsync(string.Empty, token);
        GubbTestTextState invalidQuantity = await quantity.ReadTextStateAsync(token);
        Require(invalidQuantity.Text == "2x", "The quote quantity did not retain its invalid draft.");

        await reset.ClickAsync(token);
        GubbTestTextState resetQuantity = await quantity.ReadTextStateAsync(token);
        Require(resetQuantity.Text == "1", "Reset did not restore the quote quantity to one.");
        await total.ExpectTextAsync("Total: £10.00", token);
        await validation.ExpectTextAsync(string.Empty, token);
        GubbTestControlState resetGift = await giftWrap.ReadStateAsync(token);
        Require(resetGift.Value?.IsChecked == false, "Reset did not clear the quote gift-wrap choice.");
    }

    internal static async Task RunSearchFieldAsync(GubbTestApp app, CancellationToken token,
        bool viewportEditor = false)
    {
        GubbTestWindow window = app.MainWindow;
        await window.ById("indicator").ClickAsync(token);
        await window.ById("indicator-state").ExpectTextAsync("Indicator is on", token);

        await window.PressAsync(GubbTestKey.Tab, token);
        if (viewportEditor)
            await RunViewportEditorAsync(window, token);

        await SearchAsync(window, "shipping-search", 1, "Shipping search submitted.", token);
        await window.PressAsync(GubbTestKey.Tab, token);
        await SearchAsync(window, "orders-search", 2, "Order search submitted.", token);

        await window.ById("indicator").ClickAsync(token);
        await window.ById("indicator-state").ExpectTextAsync("Indicator is off", token);
    }

    private static async Task RunViewportEditorAsync(GubbTestWindow window, CancellationToken token)
    {
        await window.PressAsync(GubbTestKey.Tab, token);
        await window.PressAsync(GubbTestKey.Enter, token);
        await window.ById("result").ExpectTextAsync("Editor contains 2 lines.", token);

        await window.PressChordAsync(GubbTestChord.ShiftTab, token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await window.PressAsync(GubbTestKey.Digit7, token);
        await window.PressAsync(GubbTestKey.Tab, token);
        await window.PressAsync(GubbTestKey.Enter, token);
        await window.ById("result").ExpectTextAsync("Editor contains 1 lines.", token);
        await window.PressAsync(GubbTestKey.Tab, token);
    }

    private static async Task SearchAsync(GubbTestWindow window, string fieldId, int digitCount,
        string submittedText, CancellationToken token)
    {
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        for (int digit = 0; digit < digitCount; digit++)
            await window.PressAsync(GubbTestKey.Digit7, token);

        await window.PressAsync(GubbTestKey.Tab, token);
        await window.PressAsync(GubbTestKey.Enter, token);
        await window.ById("result").ExpectTextAsync(submittedText, token);

        string resultPrefix = fieldId == "shipping-search" ? "shipping" : "order";
        await window.PressAsync(GubbTestKey.Tab, token);
        await window.PressAsync(GubbTestKey.Enter, token);
        await window.ById("result").ExpectTextAsync($"Previous {resultPrefix} result", token);

        await window.PressAsync(GubbTestKey.Tab, token);
        await window.PressAsync(GubbTestKey.Enter, token);
        await window.ById("result").ExpectTextAsync($"Next {resultPrefix} result", token);
    }

    internal static async Task RunPaintAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;

        await window.ById("selection").ExpectTextAsync("Tool: Pencil   ·   Colour: Ink   ·   Width: 4 px", token);

        await window.ById("eraser").ClickAsync(token);
        await window.ById("selection").ExpectTextAsync("Tool: Eraser   ·   Colour: White   ·   Width: 4 px", token);

        await window.ById("pencil").ClickAsync(token);
        await window.ById("selection").ExpectTextAsync("Tool: Pencil   ·   Colour: Ink   ·   Width: 4 px", token);

        GubbTestElement canvas = window.ById("paint-canvas");
        GubbTestControlState canvasState = await canvas.ReadStateAsync(token);
        GubbTestBounds canvasBounds = canvasState.Bounds
            ?? throw new InvalidDataException("The Paint canvas did not expose its committed bounds.");
        GubbTestBounds canvasClip = canvasState.ClipBounds
            ?? throw new InvalidDataException("The Paint canvas did not expose its visible bounds.");
        Require(canvasState.Status == GubbTestControlStateStatus.Present && canvasState.Visible == true &&
            canvasState.Enabled == true && canvasState.PointerCandidateEligible == true &&
            canvasBounds.Width == 512 && canvasBounds.Height == 384 &&
            canvasClip == canvasBounds,
            "The Paint canvas was not a visible, safely admitted input target with enough room for pixel patches.");

        var (initialGeometry, initialScreenshot) = await RunnerScreenshotSupport.CaptureStableAsync(window, token);
        GubbTestWindowInfo content = window.WindowInfo
            ?? throw new InvalidDataException("The Paint window did not expose its authenticated content offset.");
        Require(canvasState.WindowId == initialGeometry.Id,
            "The Paint canvas bounds were not read from the authenticated window.");

        double markX = canvasClip.Left + canvasClip.Width / 2;
        double markY = canvasClip.Top + canvasClip.Height / 2;
        double markPatchSize = 14;
        var initialMark = RunnerScreenshotSupport.CapturePatch(initialScreenshot, initialGeometry, content,
            markX - markPatchSize / 2, markY - markPatchSize / 2, markPatchSize, markPatchSize);
        double neighbourX = markX + 24;
        double neighbourY = markY + 24;
        var initialNeighbour = RunnerScreenshotSupport.CapturePatch(initialScreenshot, initialGeometry, content,
            neighbourX - 4, neighbourY - 4, 8, 8);

        await canvas.ClickAsync(token);
        var (markedGeometry, markedScreenshot) = await RunnerScreenshotSupport.CaptureUntilAsync(window, initialGeometry,
            (_, screenshot) => RunnerScreenshotSupport.CapturePatch(screenshot, initialGeometry, content,
                markX - markPatchSize / 2, markY - markPatchSize / 2, markPatchSize, markPatchSize)
                .CountChangedPixels(initialMark) >= 8,
            "Paint pencil mark", token);
        var markedPatch = RunnerScreenshotSupport.CapturePatch(markedScreenshot, markedGeometry, content,
            markX - markPatchSize / 2, markY - markPatchSize / 2, markPatchSize, markPatchSize);
        var markedNeighbour = RunnerScreenshotSupport.CapturePatch(markedScreenshot, markedGeometry, content,
            neighbourX - 4, neighbourY - 4, 8, 8);
        Require(initialMark.CountChangedPixels(markedPatch) >= 8,
            "The admitted Pencil click did not change a bounded patch of Paint canvas pixels.");
        Require(initialNeighbour.CountChangedPixels(markedNeighbour) == 0,
            "The Paint canvas pixels changed in the nearby unchanged control patch.");

        await window.ById("clear").ClickAsync(token);
        await window.ById("status").ExpectTextAsync("Canvas cleared", token);
        var (clearedGeometry, clearedScreenshot) = await RunnerScreenshotSupport.CaptureUntilAsync(window, initialGeometry,
            (_, screenshot) => RunnerScreenshotSupport.CapturePatch(screenshot, initialGeometry, content,
                markX - markPatchSize / 2, markY - markPatchSize / 2, markPatchSize, markPatchSize)
                .CountChangedPixels(initialMark) == 0,
            "Paint Clear", token);
        Require(RunnerScreenshotSupport.SameClientGeometry(clearedGeometry, initialGeometry),
            "The Paint window geometry changed while checking Clear.");
        var clearedMark = RunnerScreenshotSupport.CapturePatch(clearedScreenshot, clearedGeometry, content,
            markX - markPatchSize / 2, markY - markPatchSize / 2, markPatchSize, markPatchSize);
        var clearedNeighbour = RunnerScreenshotSupport.CapturePatch(clearedScreenshot, clearedGeometry, content,
            neighbourX - 4, neighbourY - 4, 8, 8);
        Require(clearedMark.CountChangedPixels(initialMark) == 0,
            "Clear did not restore the Paint canvas pixels to their initial values.");
        Require(initialNeighbour.CountChangedPixels(clearedNeighbour) == 0,
            "The Paint canvas neighbour changed after Clear.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    internal static async Task RunLiveDashboardAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestElement status = window.ById("status");
        GubbTestElement typing = window.ById("typing");
        GubbTestElement price = window.ById("dashboard-first-price");

        await status.ExpectTextAsync("Ready · quiet feed active", token);
        await FocusDashboardTypingAsync(window, typing, token);
        await typing.TypeTextAsync("updates retained", token);
        await typing.ExpectFocusedAsync(token);
        RequireText(await typing.ReadTextStateAsync(token), "updates retained", "after typing");

        string initialPrice = (await price.ObserveForCaseAsync(token)).Text
            ?? throw new InvalidDataException("The first Live Dashboard price label did not expose its text.");

        await WaitForPriceUpdateAsync(price, initialPrice, token);

        await typing.ExpectFocusedAsync(token);
        RequireText(await typing.ReadTextStateAsync(token), "updates retained", "after a quiet price update");
        await status.ExpectTextAsync("Ready · quiet feed active", token);
    }

    private static async Task FocusDashboardTypingAsync(GubbTestWindow window, GubbTestElement typing,
        CancellationToken token)
    {
        for (int tabPress = 0; tabPress < 4; tabPress++)
        {
            GubbTestControlState state = await WaitForReadyTypingStateAsync(typing, token);
            if (state.Focused == true)
            {
                await typing.ExpectFocusedAsync(token);
                return;
            }

            await window.PressAsync(GubbTestKey.Tab, token);
        }

        await typing.ExpectFocusedAsync(token);
    }

    private static async Task<GubbTestControlState> WaitForReadyTypingStateAsync(
        GubbTestElement typing, CancellationToken token)
    {
        TimeSpan timeout = TimeSpan.FromSeconds(2);
        Stopwatch elapsed = Stopwatch.StartNew();

        while (elapsed.Elapsed < timeout)
        {
            token.ThrowIfCancellationRequested();
            GubbTestControlState state = await typing.ReadStateAsync(token);
            if (state.Status == GubbTestControlStateStatus.Present)
            {
                if (state.Focused.HasValue)
                    return state;

                throw new InvalidOperationException($"Dashboard typing focus was not reported: {state}.");
            }

            if (state.Status != GubbTestControlStateStatus.NotReady)
                throw new InvalidOperationException($"Dashboard typing state was unavailable: {state}.");

            await Task.Delay(TimeSpan.FromMilliseconds(30), token);
        }

        throw new TimeoutException($"Dashboard typing focus did not become ready within {timeout.TotalSeconds:0} seconds.");
    }

    private static async Task WaitForPriceUpdateAsync(GubbTestElement price, string initialPrice,
        CancellationToken token)
    {
        TimeSpan timeout = TimeSpan.FromSeconds(11);
        TimeSpan interval = TimeSpan.FromMilliseconds(125);
        long start = Stopwatch.GetTimestamp();

        // The quiet feed visits 72 cells in row order, so this cell changes again within nine seconds.
        while (Stopwatch.GetElapsedTime(start) < timeout)
        {
            token.ThrowIfCancellationRequested();
            GubbTestElementObservation observation = await price.ObserveForCaseAsync(token);
            if (observation.Text is { } currentPrice && currentPrice != initialPrice)
                return;

            await Task.Delay(interval, token);
        }

        throw new TimeoutException($"The first Live Dashboard price did not change within {timeout.TotalSeconds:0} seconds.");
    }

    private static void RequireText(GubbTestTextState state, string expected, string operation)
    {
        if (state.Text != expected)
            throw new InvalidOperationException($"The Live Dashboard typing check did not retain its text {operation}.");
    }
}
