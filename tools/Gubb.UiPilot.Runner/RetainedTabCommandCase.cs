using Gubb.UiPilot;

internal static class RetainedTabCommandCase
{
    private const string OriginalText = "alpha beta gamma";
    private const string EditedText = "X";
    private const string DraggedText = "drag proof";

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

    internal static async Task RunDragAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestTabView leftTabs = window.ById("dock-left-tabs").AsTabView();
        GubbTestTabView rightTabs = window.ById("dock-right-tabs").AsTabView();
        GubbTestElement editor = window.ById("dock-editor-one");

        GubbTestControlState initialEditor = await editor.ReadStateAsync(token);
        if (initialEditor.Status != GubbTestControlStateStatus.Present || initialEditor.Kind != "TextEditor" ||
            initialEditor.Identity is not { } editorIdentity)
            throw new InvalidOperationException("The initial retained document is not the expected live TextEditor.");

        GubbTestTabActionSnapshot initialLeft = await leftTabs.ReadStateAsync(token);
        GubbTestTabActionSnapshot initialRight = await rightTabs.ReadStateAsync(token);
        RequireActionTabs(initialLeft, 0, ("Editor one", "page-editor-one"), ("Notes", "page-notes"));
        RequireActionTabs(initialRight, 0, ("Editor two", null), ("Scratch", null));
        ExpectText(await editor.ReadTextStateAsync(token), OriginalText, 0, 0, 0,
            "initial document before linked drag");

        await editor.ClickAsync(token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await editor.TypeTextAsync(DraggedText, token);
        await window.PressAsync(GubbTestKey.End, token);
        ExpectText(await editor.ReadTextStateAsync(token), DraggedText, DraggedText.Length,
            DraggedText.Length, 0, "native edit before linked drag");

        GubbTestTabActionSnapshot beforeAbortLeft = await leftTabs.ReadStateAsync(token);
        GubbTestTabActionSnapshot beforeAbortRight = await rightTabs.ReadStateAsync(token);
        RequireActionTabs(beforeAbortLeft, 0, ("Editor one", "page-editor-one"), ("Notes", "page-notes"));
        RequireActionTabs(beforeAbortRight, 0, ("Editor two", null), ("Scratch", null));
        GubbTestTabPageLocator abortSource = leftTabs.PageAt(beforeAbortLeft, 0);
        GubbTestTabPageLocator abortDestination = rightTabs.PageAt(beforeAbortRight, 0);
        await leftTabs.TransferPageToAsync(rightTabs, abortSource, abortDestination, token, abortAfterMove: true);

        GubbTestTabActionSnapshot afterAbortLeft = await leftTabs.ReadStateAsync(token);
        GubbTestTabActionSnapshot afterAbortRight = await rightTabs.ReadStateAsync(token);
        RequireActionTabs(afterAbortLeft, 0, ("Editor one", "page-editor-one"), ("Notes", "page-notes"));
        RequireActionTabs(afterAbortRight, 0, ("Editor two", null), ("Scratch", null));
        RequireEditorIdentity(await editor.ReadStateAsync(token), editorIdentity, "cancelled linked drag");
        ExpectText(await editor.ReadTextStateAsync(token), DraggedText, DraggedText.Length,
            DraggedText.Length, 0,
            "cancelled linked drag");

        GubbTestTabActionSnapshot beforeDropLeft = await leftTabs.ReadStateAsync(token);
        GubbTestTabActionSnapshot beforeDropRight = await rightTabs.ReadStateAsync(token);
        RequireActionTabs(beforeDropLeft, 0, ("Editor one", "page-editor-one"), ("Notes", "page-notes"));
        RequireActionTabs(beforeDropRight, 0, ("Editor two", null), ("Scratch", null));
        GubbTestTabPageLocator sourcePage = leftTabs.PageAt(beforeDropLeft, 0);
        GubbTestTabPageLocator destinationPage = rightTabs.PageAt(beforeDropRight, 0);
        await leftTabs.TransferPageToAsync(rightTabs, sourcePage, destinationPage, token);

        GubbTestTabActionSnapshot finalLeft = await leftTabs.ReadStateAsync(token);
        GubbTestTabActionSnapshot finalRight = await rightTabs.ReadStateAsync(token);
        RequireActionTabs(finalLeft, 0, ("Notes", "page-notes"));
        RequireActionTabs(finalRight, 2, ("Editor two", null), ("Scratch", null), ("Editor one", "page-editor-one"));
        RequireEditorIdentity(await editor.ReadStateAsync(token), editorIdentity, "successful linked drag");
        ExpectText(await editor.ReadTextStateAsync(token), DraggedText, DraggedText.Length,
            DraggedText.Length, 0,
            "successful linked drag");
        await editor.ExpectFocusedAsync(token);
        await editor.TypeTextAsync("x", token);
        ExpectText(await editor.ReadTextStateAsync(token), DraggedText + "x", DraggedText.Length + 1,
            DraggedText.Length + 1, 0,
            "typing after successful linked drag");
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

    private static void RequireActionTabs(GubbTestTabActionSnapshot state, int? selectedIndex,
        params (string Title, string? Id)[] expectedPages)
    {
        if (state.SelectedIndex != selectedIndex || state.Pages.Count != expectedPages.Length ||
            !state.Pages.Select(page => (page.Title, page.Id)).SequenceEqual(expectedPages))
            throw new InvalidOperationException("Retained tab pages or selected index did not match the expected source or destination group.");
    }

    private static void RequireEditorIdentity(GubbTestControlState state, long identity, string operation)
    {
        if (state.Status != GubbTestControlStateStatus.Present || state.Kind != "TextEditor" || state.Identity != identity)
            throw new InvalidOperationException($"The retained TextEditor identity changed during {operation}.");
    }
}
