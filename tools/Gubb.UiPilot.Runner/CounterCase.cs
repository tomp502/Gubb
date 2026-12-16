using Gubb.UiPilot;

internal static class CounterCase
{
    internal static async Task RunAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestElement count = window.ById("count");
        GubbTestElement increment = window.ById("increment");

        await count.ExpectTextAsync("Count: 7", token);
        await increment.ClickAsync(token);
        await count.ExpectTextAsync("Count: 8", token);
        await increment.ClickAsync(token);
        await count.ExpectTextAsync("Count: 9", token);
    }
}
