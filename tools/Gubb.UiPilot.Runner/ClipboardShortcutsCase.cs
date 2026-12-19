using Gubb.UiPilot;

internal static class ClipboardShortcutsCase
{
    private const string CopyPayload = "Gubb clipboard Copy payload 1188.";
    private const string CutPayload = "Gubb clipboard Cut payload 1188.";

    internal static async Task RunAsync(GubbTestApp app, CancellationToken token, bool seedSentinel = false)
    {
        GubbTestWindow window = app.MainWindow;
        var editor = window.ById("clipboard-editor");
        if (seedSentinel)
        {
            await window.ById("clipboard-seed-sentinel").ClickAsync(token);
            await window.ById("clipboard-status").ExpectTextAsync(
                "Clipboard shortcut proof: sentinel submitted; click again to verify.", token);
            await window.ById("clipboard-seed-sentinel").ClickAsync(token);
        }
        await window.ById("clipboard-status").ExpectTextAsync("Clipboard shortcut proof: armed.", token);
        Expect(await editor.ReadTextStateAsync(token), CopyPayload, CopyPayload.Length, CopyPayload.Length, 0, "initial synthetic seed");
        await editor.ClickAsync(token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        Expect(await editor.ReadTextStateAsync(token), CopyPayload, CopyPayload.Length, 0, CopyPayload.Length, "select all for Copy");

        await window.PressChordAsync(GubbTestChord.ControlC, token);
        Expect(await editor.ReadTextStateAsync(token), CopyPayload, CopyPayload.Length, 0, CopyPayload.Length, "Copy");
        await window.ById("clipboard-verify-copy").ClickAsync(token);
        await window.ById("clipboard-status").ExpectTextAsync("Clipboard shortcut proof: Copy verified.", token);

        await editor.ClickAsync(token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await editor.TypeTextAsync(CutPayload, token);
        Expect(await editor.ReadTextStateAsync(token), CutPayload, CutPayload.Length, CutPayload.Length, 0, "prepare Cut payload");
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        Expect(await editor.ReadTextStateAsync(token), CutPayload, CutPayload.Length, 0, CutPayload.Length, "select all for Cut");

        await window.PressChordAsync(GubbTestChord.ControlX, token);
        Expect(await editor.ReadTextStateAsync(token), string.Empty, 0, 0, 0, "cut");
        await window.ById("clipboard-verify-cut").ClickAsync(token);
        // This exact fixture-side clipboard comparison is the gate before Ctrl+V.
        await window.ById("clipboard-status").ExpectTextAsync("Clipboard shortcut proof: Cut verified.", token);

        await editor.ClickAsync(token);
        await window.PressChordAsync(GubbTestChord.ControlV, token);
        Expect(await editor.ReadTextStateAsync(token), CutPayload, CutPayload.Length, CutPayload.Length, 0, "paste");
        await window.ById("clipboard-verify-paste").ClickAsync(token);
        await window.ById("clipboard-status").ExpectTextAsync("Clipboard shortcut proof: Paste verified.", token);

        await editor.ClickAsync(token);
        await window.PressChordAsync(GubbTestChord.ControlZ, token);
        Expect(await editor.ReadTextStateAsync(token), string.Empty, 0, 0, 0, "undo paste");

        await window.PressChordAsync(GubbTestChord.ControlZ, token);
        Expect(await editor.ReadTextStateAsync(token), CutPayload, CutPayload.Length, 0, CutPayload.Length, "undo cut");

        await window.ById("clipboard-restore").ClickAsync(token);
        await window.ById("clipboard-status").ExpectTextAsync(
            "Clipboard shortcut proof: restoration submitted; click again to verify.", token);
        await window.ById("clipboard-restore").ClickAsync(token);
        await window.ById("clipboard-status").ExpectTextAsync("Clipboard shortcut proof: restored.", token);
    }

    private static void Expect(GubbTestTextState state, string text, int caret, int selectionStart,
        int selectionLength, string operation)
    {
        if (state.Kind != "TextBox" || state.IsMasked || state.TextOmitted || state.Text != text ||
            state.CaretIndex != caret || state.SelectionStart != selectionStart || state.SelectionLength != selectionLength)
            throw new InvalidOperationException($"TextBox state after {operation} did not match the expected text, caret and selection.");
    }
}
