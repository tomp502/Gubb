using Gubb.Testing;

internal static class RetainedTabCommandCase
{
    private const string OriginalText = "alpha beta gamma";
    private const string EditedText = "X";

    internal static async Task RunAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestElement leftTabs = window.ById("dock-left-tabs");
        GubbTestElement rightTabs = window.ById("dock-right-tabs");
        GubbTestElement editor = window.ById("dock-editor-one");

        RequireTabs(await leftTabs.ReadTabStateAsync(token), 0, ("Editor one", "page-editor-one"), ("Notes", "page-notes"));
        RequireTabs(await rightTabs.ReadTabStateAsync(token), null);
        ExpectText(await editor.ReadTextStateAsync(token), OriginalText, 0, 0, 0,
            "initial document");

        await editor.ClickAsync(token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await editor.TypeTextAsync(EditedText, token);
        await window.PressChordAsync(GubbTestChord.ShiftHome, token);
        ExpectText(await editor.ReadTextStateAsync(token), EditedText, 0, 0, EditedText.Length,
            "bounded selection before transfer");

        // The command button moves the selected page; it does not promise to retain editor focus.
        await window.ById("dock-move-right").ClickAsync(token);
        RequireTabs(await leftTabs.ReadTabStateAsync(token), 0, ("Notes", "page-notes"));
        RequireTabs(await rightTabs.ReadTabStateAsync(token), 0, ("Editor one", "page-editor-one"));
        ExpectText(await editor.ReadTextStateAsync(token), EditedText, 0, 0, EditedText.Length,
            "page transfer");

        // Reacquire focus through the exact editor ID before checking its undo history.
        await editor.ClickAsync(token);
        await window.PressChordAsync(GubbTestChord.ControlZ, token);
        GubbTestTextState restored = await editor.ReadTextStateAsync(token);
        if (restored.Kind != "TextEditor" || restored.TextOmitted || restored.Text != OriginalText ||
            restored.TextLength != OriginalText.Length)
            throw new InvalidOperationException($"Undo after transfer did not restore the editor's original document (observed '{restored.Text}', length {restored.TextLength}).");
    }

    private static void RequireTabs(GubbTestTabState state, int? selectedIndex,
        params (string Title, string? Id)[] expectedPages)
    {
        if (state.SelectedIndex != selectedIndex || state.Pages.Count != expectedPages.Length ||
            !state.Pages.Select(page => (page.Title, page.Id)).SequenceEqual(expectedPages))
            throw new InvalidOperationException("Retained tab pages or selected index did not match the expected source or destination group.");
    }

    private static void ExpectText(GubbTestTextState state, string text, int caret, int selectionStart,
        int selectionLength, string operation)
    {
        if (state.Kind != "TextEditor" || state.IsMasked || state.TextOmitted || state.Text != text ||
            state.CaretIndex != caret || state.SelectionStart != selectionStart || state.SelectionLength != selectionLength)
            throw new InvalidOperationException($"The editor text, caret or selection did not survive {operation}.");
    }
}
