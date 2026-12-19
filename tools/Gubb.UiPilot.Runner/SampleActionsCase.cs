using System.Diagnostics;
using Gubb.UiPilot;

internal static class SampleActionsCase
{
    internal static async Task RunPaintAsync(GubbTestApp app, CancellationToken token)
    {
        // These checks prove tool selection, click delivery and the Clear response, not that pixels changed.
        GubbTestWindow window = app.MainWindow;

        await window.ById("selection").ExpectTextAsync("Tool: Pencil   ·   Colour: Ink   ·   Width: 4 px", token);

        await window.ById("eraser").ClickAsync(token);
        await window.ById("selection").ExpectTextAsync("Tool: Eraser   ·   Colour: White   ·   Width: 4 px", token);

        await window.ById("pencil").ClickAsync(token);
        await window.ById("selection").ExpectTextAsync("Tool: Pencil   ·   Colour: Ink   ·   Width: 4 px", token);

        await window.ById("paint-canvas").ClickAsync(token);

        await window.ById("clear").ClickAsync(token);
        await window.ById("status").ExpectTextAsync("Canvas cleared", token);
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
            GubbTestControlState state = await typing.ReadStateAsync(token);
            if (state.Focused == true)
            {
                await typing.ExpectFocusedAsync(token);
                return;
            }

            await window.PressAsync(GubbTestKey.Tab, token);
        }

        await typing.ExpectFocusedAsync(token);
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
