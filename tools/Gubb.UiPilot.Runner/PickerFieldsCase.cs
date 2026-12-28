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
        GubbTestElement minuteField = window.ById("time-picker-minute-field");
        GubbTestElement secondField = window.ById("time-picker-second-field");
        GubbTestElement action = window.ById("time-picker-proof-action");
        GubbTestElement timeReadout = window.ById("time-picker-proof-readout");
        await timeReadout.ExpectTextAsync("Selected: 09:30:00", token);
        await minute.ClickAsync(token);
        await timeReadout.ExpectTextAsync("Selected: 09:31:00; previous: 09:30:00", token);

        await action.ClickAsync(token);
        await timeReadout.ExpectTextAsync("Selected: 17:05:42; application assigned all fields.", token);
        await action.ClickAsync(token);
        await timeReadout.ExpectTextAsync("Selected: 17:05:00; previous: 17:05:42", token);

        bool minuteEditorFocused = false;
        for (int attempt = 0; attempt < 6 && !minuteEditorFocused; attempt++)
        {
            await window.PressAsync(GubbTestKey.Tab, token);
            minuteEditorFocused = (await minuteField.ReadNumericUpDownStateAsync(token)).EditorFocused;
        }
        if (!minuteEditorFocused)
            throw new InvalidOperationException("Tab traversal did not focus the TimePicker minutes editor.");

        await window.PressAsync(GubbTestKey.Tab, token);
        await action.ExpectFocusedAsync(token);
        await action.ClickAsync(token);
        await timeReadout.ExpectTextAsync("Selected: 17:05:00; previous: 17:05:42", token);
        GubbTestNumericUpDownState restoredSeconds = await secondField.ReadNumericUpDownStateAsync(token);
        if (!restoredSeconds.Enabled || restoredSeconds.Value != 0)
            throw new InvalidOperationException($"Restoring seconds precision should retain the zero seconds value: {restoredSeconds}.");
    }

    private static async Task RunColourAsync(GubbTestWindow window, CancellationToken token)
    {
        GubbTestElement red = window.ById("colour-picker-red-channel");
        GubbTestElement hex = window.ById("colour-picker-hex-editor");
        GubbTestElement colourReadout = window.ById("colour-picker-proof-readout");
        GubbTestElement clipboardStatus = window.ById("colour-picker-proof-heading");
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

        await hex.ClickAsync(token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await hex.TypeTextAsync(" #804020 ", token);
        await window.PressAsync(GubbTestKey.Enter, token);
        await ExpectHex(hex, "#804020", token);
        await colourReadout.ExpectTextAsync("Selected colour: R 128, G 64, B 32", token);

        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await window.PressChordAsync(GubbTestChord.ControlC, token);
        await hex.TypeTextAsync("#010203", token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await clipboardStatus.ExpectTextAsync("Clipboard check succeeded for colour picker.", token);
        await ClipboardPasteAssertions.RequireFocusedSelectionAsync(hex, "#010203", "TextBox",
            "colour picker", token);
        await window.PressChordAsync(GubbTestChord.ControlV, token);
        await ClipboardPasteAssertions.WaitForPasteAsync(hex, "#804020", "#010203", "TextBox",
            "colour picker", token);
        await window.PressAsync(GubbTestKey.Enter, token);
        await colourReadout.ExpectTextAsync("Selected colour: R 128, G 64, B 32", token);

        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await hex.TypeTextAsync("#204060", token);
        await window.PressAsync(GubbTestKey.Tab, token);
        await ExpectHex(hex, "#204060", token);
        await colourReadout.ExpectTextAsync("Selected colour: R 32, G 64, B 96", token);

        await hex.ClickAsync(token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await hex.TypeTextAsync("#12", token);
        await window.PressAsync(GubbTestKey.Enter, token);
        GubbTestTextState invalid = await hex.ReadTextStateAsync(token);
        if (invalid.Text != "#12")
            throw new InvalidOperationException($"Invalid hexadecimal text should remain available for correction: {invalid}.");
        await window.PressAsync(GubbTestKey.Escape, token);
        await ExpectHex(hex, "#204060", token);
        await colourReadout.ExpectTextAsync("Selected colour: R 32, G 64, B 96", token);

        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await hex.TypeTextAsync("#104020", token);
        await red.ClickAsync(token);
        GubbTestSliderState clicked = await red.ReadSliderStateAsync(token);
        if (clicked.Value == 32 || clicked.Value == 16)
            throw new InvalidOperationException($"The first red track click did not adjust away from the old and drafted values: {clicked}.");
        await ExpectHex(hex, $"#{clicked.Value:X2}4020", token);
        await colourReadout.ExpectTextAsync($"Selected colour: R {clicked.Value}, G 64, B 32", token);
    }

    private static async Task ExpectHex(GubbTestElement editor, string expected, CancellationToken token)
    {
        GubbTestTextState state = await editor.ReadTextStateAsync(token);
        if (state.Kind != "TextBox" || state.Text != expected || state.TextLength != expected.Length)
            throw new InvalidOperationException($"Expected colour hex editor '{expected}', observed {state}.");
    }

}
