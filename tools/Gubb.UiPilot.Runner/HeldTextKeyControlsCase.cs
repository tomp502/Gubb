using Gubb.UiPilot;

internal static class HeldTextKeyControlsCase
{
    private static readonly TimeSpan HoldDuration = TimeSpan.FromMilliseconds(1500);
    private static readonly TimeSpan ReleaseCheckDelay = TimeSpan.FromMilliseconds(200);

    internal static async Task RunAsync(GubbTestWindow window, CancellationToken token)
    {
        await RequireLongTextBoxLeftRepeatAsync(window, token);
        await RequireLongTextBoxShiftRightSelectionAsync(window, token);
        await RequireMultilineTextEditorDownRepeatAsync(window, token);
    }

    private static async Task RequireLongTextBoxLeftRepeatAsync(GubbTestWindow window, CancellationToken token)
    {
        GubbTestElement field = window.ById("popup-controls-text-box");
        const string text = "0123456789abcdefghijklmnopqrstuvwxyz";
        await field.ClickAsync(token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await field.TypeTextAsync(text, token);
        await window.PressAsync(GubbTestKey.End, token);

        GubbTestTextState beforeLeft = await field.ReadTextStateAsync(token);
        GubbTestControlState fieldFocus = await field.ReadStateAsync(token);
        if (beforeLeft.Text != text || beforeLeft.CaretIndex is not { } endCaret || endCaret != text.Length ||
            beforeLeft.SelectionLength != 0 ||
            fieldFocus is not { Status: GubbTestControlStateStatus.Present, Kind: "TextBox", Focused: true })
            throw new InvalidOperationException($"The long TextBox did not start with its caret at the end: text {beforeLeft}, focus {fieldFocus}.");

        await window.PressAsync(GubbTestKey.Left, token);
        GubbTestTextState afterTap = await field.ReadTextStateAsync(token);
        if (afterTap.Text != text || afterTap.SelectionLength != 0 ||
            afterTap.CaretIndex is not { } tappedLeftCaret || tappedLeftCaret != text.Length - 1)
            throw new InvalidOperationException($"One Left tap did not move the long TextBox caret by one character: {afterTap}.");

        await window.HoldKeyAsync(GubbTestKey.Left, HoldDuration, token);
        GubbTestTextState afterHold = await field.ReadTextStateAsync(token);
        if (afterHold.Text != text || afterHold.SelectionLength != 0 ||
            afterHold.CaretIndex is not { } heldCaret || heldCaret >= tappedLeftCaret - 1)
            throw new InvalidOperationException($"Held Left did not move the TextBox caret beyond one tapped step without changing text: tap {afterTap}, held {afterHold}.");

        await Task.Delay(ReleaseCheckDelay, token);
        GubbTestTextState afterRelease = await field.ReadTextStateAsync(token);
        GubbTestControlState releaseFocus = await field.ReadStateAsync(token);
        if (afterRelease != afterHold ||
            releaseFocus is not { Status: GubbTestControlStateStatus.Present, Kind: "TextBox", Focused: true })
            throw new InvalidOperationException($"The long TextBox caret or focus changed after held Left was released: {afterHold} -> {afterRelease}, focus {releaseFocus}.");

        string expectedEdit = text.Insert(heldCaret, "X");
        await field.TypeTextAsync("X", token);
        GubbTestTextState afterEdit = await field.ReadTextStateAsync(token);
        if (afterEdit.Text != expectedEdit || afterEdit.CaretIndex != heldCaret + 1 || afterEdit.SelectionLength != 0)
            throw new InvalidOperationException($"Typing after held Left did not edit at the released caret: expected '{expectedEdit}' at {heldCaret + 1}, observed {afterEdit}.");
    }

    private static async Task RequireLongTextBoxShiftRightSelectionAsync(GubbTestWindow window,
        CancellationToken token)
    {
        GubbTestElement field = window.ById("popup-controls-text-box");
        string text = string.Concat(Enumerable.Repeat("0123456789", 12));
        const int anchor = 8;

        await field.ClickAsync(token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await field.TypeTextAsync(text, token);
        await window.PressAsync(GubbTestKey.Home, token);
        for (int index = 0; index < anchor; index++)
            await window.PressAsync(GubbTestKey.Right, token);

        GubbTestTextState beforeHold = await field.ReadTextStateAsync(token);
        GubbTestControlState beforeFocus = await field.ReadStateAsync(token);
        if (beforeHold.Text != text || beforeHold.CaretIndex != anchor || beforeHold.SelectionLength != 0 ||
            beforeFocus is not { Status: GubbTestControlStateStatus.Present, Kind: "TextBox", Focused: true })
            throw new InvalidOperationException($"The long TextBox did not start at the requested unselected caret: {beforeHold}, focus {beforeFocus}.");

        await window.HoldShiftRightAsync(TimeSpan.FromMilliseconds(1300), token);
        GubbTestTextState afterHold = await field.ReadTextStateAsync(token);
        GubbTestControlState heldFocus = await field.ReadStateAsync(token);
        if (afterHold.Text != text || afterHold.CaretIndex is not { } heldCaret || heldCaret < anchor + 2 ||
            afterHold.SelectionStart != anchor || afterHold.SelectionLength != heldCaret - anchor ||
            heldFocus is not { Status: GubbTestControlStateStatus.Present, Kind: "TextBox", Focused: true })
            throw new InvalidOperationException($"Held Shift+Right did not extend the long TextBox selection from its original anchor: start {beforeHold}, held {afterHold}, focus {heldFocus}.");

        await Task.Delay(ReleaseCheckDelay, token);
        GubbTestTextState afterRelease = await field.ReadTextStateAsync(token);
        GubbTestControlState releaseFocus = await field.ReadStateAsync(token);
        if (afterRelease != afterHold || releaseFocus != heldFocus)
            throw new InvalidOperationException($"The long TextBox selection or focus changed after Shift+Right was released: {afterHold} -> {afterRelease}, focus {heldFocus} -> {releaseFocus}.");

        string expectedEdit = text.Remove(anchor, afterHold.SelectionLength!.Value).Insert(anchor, "X");
        await field.TypeTextAsync("X", token);
        GubbTestTextState afterEdit = await field.ReadTextStateAsync(token);
        if (afterEdit.Text != expectedEdit || afterEdit.CaretIndex != anchor + 1 || afterEdit.SelectionLength != 0)
            throw new InvalidOperationException($"Typing after held Shift+Right did not replace the selected text at its original anchor: expected caret {anchor + 1} in '{expectedEdit}', observed {afterEdit}.");
    }

    private static async Task RequireMultilineTextEditorDownRepeatAsync(GubbTestWindow window, CancellationToken token)
    {
        GubbTestElement editor = window.ById("popup-controls-editor");
        await editor.ClickAsync(token);
        GubbTestTextState beforeDown = await editor.ReadTextStateAsync(token);
        GubbTestControlState editorFocus = await editor.ReadStateAsync(token);
        if (beforeDown.Text is not { } editorText || beforeDown.CaretIndex is null || beforeDown.SelectionLength != 0 ||
            editorFocus is not { Status: GubbTestControlStateStatus.Present, Kind: "TextEditor", Focused: true })
            throw new InvalidOperationException($"The multiline TextEditor did not receive focus with an unselected caret: text {beforeDown}, focus {editorFocus}.");

        GubbTestTextEditorScrollState editorLayout = await editor.ReadTextEditorScrollAsync(token);
        if (editorLayout.WordWrap)
            throw new InvalidOperationException("The held Down proof requires the sample's unwrapped multiline TextEditor.");

        await window.PressAsync(GubbTestKey.Home, token);
        GubbTestTextState lineStart = await editor.ReadTextStateAsync(token);
        if (lineStart.Text != editorText || lineStart.CaretIndex is not { } lineStartCaret || lineStart.SelectionLength != 0)
            throw new InvalidOperationException($"Home did not place the TextEditor caret at a line start: {lineStart}.");

        int nextLineBreak = editorText.IndexOf('\n', lineStartCaret);
        if (nextLineBreak < 0)
            throw new InvalidOperationException("The TextEditor caret did not start on a line with a following line.");
        int lineStride = nextLineBreak - lineStartCaret + 1;

        await window.PressAsync(GubbTestKey.Down, token);
        GubbTestTextState afterDownTap = await editor.ReadTextStateAsync(token);
        if (afterDownTap.Text != editorText || afterDownTap.CaretIndex is not { } tappedCaret ||
            tappedCaret != lineStartCaret + lineStride || afterDownTap.SelectionLength != 0)
            throw new InvalidOperationException($"One Down tap did not move the multiline TextEditor caret to a later line: {lineStart} -> {afterDownTap}.");

        await window.HoldKeyAsync(GubbTestKey.Down, HoldDuration, token);
        GubbTestTextState afterDownHold = await editor.ReadTextStateAsync(token);
        GubbTestControlState heldEditorFocus = await editor.ReadStateAsync(token);
        if (afterDownHold.Text != editorText || afterDownHold.CaretIndex is not { } heldDownCaret ||
            heldDownCaret < tappedCaret + lineStride * 2 || afterDownHold.SelectionLength != 0 ||
            heldEditorFocus is not { Status: GubbTestControlStateStatus.Present, Kind: "TextEditor", Focused: true })
            throw new InvalidOperationException($"Held Down did not move the unwrapped TextEditor caret by at least two more lines after one tap: stride {lineStride}, tap {afterDownTap}, held {afterDownHold}, focus {heldEditorFocus}.");

        await Task.Delay(ReleaseCheckDelay, token);
        GubbTestTextState afterDownRelease = await editor.ReadTextStateAsync(token);
        if (afterDownRelease != afterDownHold)
            throw new InvalidOperationException($"The multiline TextEditor caret changed after held Down was released: {afterDownHold} -> {afterDownRelease}.");
    }
}
