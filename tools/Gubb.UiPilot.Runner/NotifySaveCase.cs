using Gubb.UiPilot;

internal static class NotifySaveCase
{
    internal static async Task RunAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestElement result = window.ById("notify-result");
        GubbTestElement name = window.ById("notify-name");
        GubbTestElement save = window.ById("notify-save");

        await result.ExpectTextAsync("Idle | 0 | Ada Lovelace | clean", token);

        await window.ById("notify-change").ClickAsync(token);
        await name.ExpectTextAsync("Ada Lovelace 1", token);

        await save.ClickAsync(token);
        await result.ExpectTextAsync("Saving | 1 | Ada Lovelace | dirty", token);

        await save.ExpectStateAsync(new GubbTestControlStateExpectation(Enabled: true), token);
        await save.ClickAsync(token);
        await window.ById("notify-change").ClickAsync(token);
        await name.ExpectTextAsync("Ada 2 Lovelace 1", token);
        await result.ExpectTextAsync("Saving | 1 | Ada Lovelace | dirty", token);

        await window.ById("notify-finish").ClickAsync(token);
        await result.ExpectTextAsync("Idle | 1 | Ada Lovelace 1 | dirty", token);
        await name.ExpectTextAsync("Ada 2 Lovelace 1", token);

        await save.ClickAsync(token);
        await result.ExpectTextAsync("Saving | 2 | Ada Lovelace 1 | dirty", token);
        await window.ById("notify-finish").ClickAsync(token);
        await result.ExpectTextAsync("Idle | 2 | Ada 2 Lovelace 1 | clean", token);
    }
}
