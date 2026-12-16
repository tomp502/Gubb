using Gubb.UiPilot;

internal static class PickerFieldsCase
{
    internal static async Task RunAsync(GubbTestApp app, CancellationToken token)
        => await RunTimeAsync(app.MainWindow, token);

    internal static Task RunColourPickerAsync(GubbTestApp app, CancellationToken token) =>
        RunColourAsync(app.MainWindow, token);

    private static async Task RunTimeAsync(GubbTestWindow window, CancellationToken token)
    {
        GubbTestElement minute = window.ById("time-picker-minute-increment");
        GubbTestElement timeReadout = window.ById("time-picker-proof-readout");
        await timeReadout.ExpectTextAsync("Selected: 09:30:00", token);
        await minute.ClickAsync(token);
        await timeReadout.ExpectTextAsync("Selected: 09:31:00; previous: 09:30:00", token);
    }

    private static async Task RunColourAsync(GubbTestWindow window, CancellationToken token)
    {
        GubbTestElement red = window.ById("colour-picker-red-channel");
        GubbTestElement colourReadout = window.ById("colour-picker-proof-readout");
        await colourReadout.ExpectTextAsync("Selected colour: R 72, G 154, B 218", token);
        GubbTestSliderState before = await red.ReadSliderStateAsync(token);
        if (before.Value != 72 || !before.Enabled || !before.PointerCandidateEligible)
            throw new InvalidOperationException($"The red channel was not current and enabled at 72: {before}.");
        GubbTestSliderState focused = before;
        for (int step = 0; step < 12 && !focused.Focused; step++)
        {
            await window.PressAsync(GubbTestKey.Tab, token);
            focused = await red.ReadSliderStateAsync(token);
            if (focused.Value != 72)
                throw new InvalidOperationException($"Tab navigation changed the red channel before focus: {focused}.");
        }
        if (!focused.Focused)
            throw new InvalidOperationException("The red Slider did not receive focus within 12 guarded Tab presses.");
        await red.PressSliderArrowAsync(GubbTestKey.Right, token);
        GubbTestSliderState after = await red.ReadSliderStateAsync(token);
        if (after.Value != 73 || !after.Enabled || !after.PointerCandidateEligible)
            throw new InvalidOperationException($"The red channel did not advance independently from 72 to 73: {after}.");
        await colourReadout.ExpectTextAsync("Selected colour: R 73, G 154, B 218", token);
    }
}
