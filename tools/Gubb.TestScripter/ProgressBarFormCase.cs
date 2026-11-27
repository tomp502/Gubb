using Gubb.Testing;

internal static class ProgressBarFormCase
{
    internal static async Task RunAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestElement progress = window.ById("progress-bar");
        GubbTestElement readout = window.ById("progress-readout");
        Require(await progress.ReadProgressBarValueAsync(token) == 0, "ProgressBar did not start at zero.");
        await readout.ExpectTextAsync("Value: 0. Theme: WinForms Light. CSS: theme.", token);

        await ClickActionAsync(window, "progress-set-quarter", token);
        Require(await progress.ReadProgressBarValueAsync(token) == 25, "Set 25 did not update the ProgressBar value.");
        await readout.ExpectTextAsync("Value: 25. Theme: WinForms Light. CSS: theme. Set 25 -> effective value 25.", token);

        await ClickActionAsync(window, "progress-set-below", token);
        Require(await progress.ReadProgressBarValueAsync(token) == 0, "Set -20 did not clamp the ProgressBar to zero.");
        await readout.ExpectTextAsync("Value: 0. Theme: WinForms Light. CSS: theme. Set -20 -> effective value 0.", token);

        await ClickActionAsync(window, "progress-set-above", token);
        Require(await progress.ReadProgressBarValueAsync(token) == 100, "Set 120 did not clamp the ProgressBar to 100.");
        await readout.ExpectTextAsync("Value: 100. Theme: WinForms Light. CSS: theme. Set 120 -> effective value 100.", token);

        await ClickActionAsync(window, "progress-repeat", token);
        Require(await progress.ReadProgressBarValueAsync(token) == 100, "Repeating the current ProgressBar value changed it.");
        await readout.ExpectTextAsync(
            "Value: 100. Theme: WinForms Light. CSS: theme. Repeated the effective value; no value change was published.", token);
    }

    private static async Task ClickActionAsync(GubbTestWindow window, string id, CancellationToken token)
    {
        GubbTestElement action = window.ById(id);
        GubbTestControlState state = await action.ReadStateAsync(token);
        if (state is not { Status: GubbTestControlStateStatus.Present, Kind: "Button", Enabled: true, Visible: true })
            throw new InvalidOperationException($"Action '{id}' is not a present, enabled button.");
        await action.ClickAsync(token);
    }

    private static void Require(bool condition, string detail)
    {
        if (!condition) throw new InvalidOperationException(detail);
    }
}
