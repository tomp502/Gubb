using Gubb.UiPilot;

internal static class ToolTipCase
{
    internal static async Task RunAsync(GubbTestApp app, CancellationToken token)
    {
        var window = app.MainWindow;
        var preset = window.ById("preset");
        await preset.ExpectTextAsync("Current quote: Preset A", token);
        await window.ById("select-b").ClickAsync(token);
        await preset.ExpectTextAsync("Current quote: Preset B", token);

        await window.RunToolTipProofAsync(token);
    }
}
