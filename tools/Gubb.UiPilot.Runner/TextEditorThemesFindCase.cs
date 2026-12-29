using Gubb.UiPilot;

internal static class TextEditorThemesFindCase
{
    internal static async Task RunX11PromptAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        var x11 = (X11GubbTestSession)window.Session;
        const string editorId = "text-editor-theme-editor";
        GubbTestElement editor = window.ById(editorId);
        await editor.ClickAsync(token);
        await editor.ExpectFocusedAsync(token);
        GubbTestTextEditorScrollState top = await editor.ReadTextEditorScrollAsync(token);
        await editor.WheelAsync(GubbTestWheelAxis.Vertical, -1, token);
        double offset = (await editor.ReadTextEditorScrollAsync(token)).VerticalOffset;
        if (offset <= top.VerticalOffset || offset >= top.VerticalUpperBound)
            throw new InvalidOperationException("The editor needs room to scroll beneath the prompt.");

        await x11.CheckPromptIsolationAsync(editorId, token);
        await window.ById("text-editor-theme-status").ExpectTextAsync("Confirmation result: cancel.", token);
        if ((await editor.ReadTextEditorScrollAsync(token)).VerticalOffset != offset)
            throw new InvalidOperationException("Wheel input reached the editor beneath the blocking prompt.");

        await editor.ExpectFocusedAsync(token);
        await editor.WheelAsync(GubbTestWheelAxis.Vertical, 1, token);
        if ((await editor.ReadTextEditorScrollAsync(token)).VerticalOffset != top.VerticalOffset)
            throw new InvalidOperationException("The editor did not scroll back after the prompt closed.");
    }

    internal static async Task RunAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestElement status = window.ById("text-editor-theme-status");
        await status.ExpectTextAsync("Theme: Gubb Light. Local editor colours are clear.", token);
        GubbTestElement editor = window.ById("text-editor-theme-editor");
        await editor.ClickAsync(token);
        await editor.ExpectFocusedAsync(token);
        GubbTestTextState original = await editor.ReadTextStateAsync(token);
        if (original.Kind != "TextEditor")
            throw new InvalidOperationException("The focused element did not report TextEditor state.");

        await window.PressChordAsync(GubbTestChord.ControlF, token);
        await status.ExpectTextAsync("Save requests 0 · Find requests 1.", token);
        await editor.ExpectFocusedAsync(token);
        RequireEditorState(original, await editor.ReadTextStateAsync(token), "after Ctrl+F");

        await window.PressChordAsync(GubbTestChord.ControlS, token);
        await status.ExpectTextAsync("Save requests 1 · Find requests 1.", token);
        await editor.ExpectFocusedAsync(token);
        RequireEditorState(original, await editor.ReadTextStateAsync(token), "after Ctrl+S");

        await window.PressChordAsync(GubbTestChord.ControlF, token);
        await window.PressChordAsync(GubbTestChord.ControlS, token);
        await status.ExpectTextAsync("Save requests 2 · Find requests 2.", token);
        await editor.ExpectFocusedAsync(token);
        RequireEditorState(original, await editor.ReadTextStateAsync(token), "after repeated shortcuts");

        await window.PressChordAsync(GubbTestChord.ShiftTab, token);
        GubbTestElement localColours = window.ById("editor-local-colours");
        await localColours.ExpectFocusedAsync(token);
        await window.PressAsync(GubbTestKey.Tab, token);
        await editor.ExpectFocusedAsync(token);
        await status.ExpectTextAsync("Save requests 2 · Find requests 2.", token);
        RequireEditorState(original, await editor.ReadTextStateAsync(token), "after Tab traversal");

        await window.ById("text-editor-confirmation-prompt").ClickAsync(token);
        GubbTestPromptAction cancel = await window.ObservePromptActionAsync("cancel", "Cancel", token);
        await cancel.ClickAsync(token);
        await status.ExpectTextAsync("Confirmation result: cancel.", token);
        RequireEditorState(original, await editor.ReadTextStateAsync(token), "after cancelling the confirmation prompt");
    }

    private static void RequireEditorState(GubbTestTextState expected, GubbTestTextState actual, string action)
    {
        if (expected.Kind != "TextEditor" || actual.Kind != "TextEditor" ||
            expected.Text != actual.Text || expected.CaretIndex != actual.CaretIndex ||
            expected.SelectionStart != actual.SelectionStart || expected.SelectionLength != actual.SelectionLength)
            throw new InvalidOperationException($"The editor text, caret or selection changed {action}.");
    }
}
