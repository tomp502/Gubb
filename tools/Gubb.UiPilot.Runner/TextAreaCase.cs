using Gubb.UiPilot;

internal static class TextAreaCase
{
    private const string NotesText = "Draft note";
    private const string ArchivedText = "Do not edit this note.\nIts second line is part of the initial value.";
    private static readonly TimeSpan WordSelectionObservationLimit = TimeSpan.FromSeconds(1);

    internal static async Task RunAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestElement notesCaption = window.ById("notes-caption");
        GubbTestElement notes = window.ById("notes");
        GubbTestElement archivedCaption = window.ById("locked-notes-caption");
        GubbTestElement archived = window.ById("locked-notes");

        await FocusEmptyNotesAsync(notesCaption, notes, token);
        await notes.TypeTextAsync(NotesText, token);

        GubbTestTextState edited = await notes.ReadTextStateAsync(token);
        RequireCollapsedText(edited, NotesText, "Working notes did not retain the typed text and collapsed end selection.");

        await notes.ExpectFocusedAsync(token);
        await window.PressAsync(GubbTestKey.Home, token);
        GubbTestTextState home = await notes.ReadTextStateAsync(token);
        if (home.Text != NotesText || home.CaretIndex != 0 || home.SelectionStart != 0 || home.SelectionLength != 0)
            throw new InvalidOperationException("Home did not move the working notes caret to the start.");

        await notes.ExpectFocusedAsync(token);
        await window.PressAsync(GubbTestKey.End, token);
        await notes.ExpectFocusedAsync(token);
        await window.PressChordAsync(GubbTestChord.ShiftHome, token);
        GubbTestTextState selected = await notes.ReadTextStateAsync(token);
        if (selected.Text != NotesText || selected.CaretIndex != 0 || selected.SelectionStart != 0 || selected.SelectionLength != NotesText.Length)
            throw new InvalidOperationException("Shift+Home did not select the working notes from the end to the start.");

        await notes.ExpectFocusedAsync(token);
        await notes.TypeTextAsync("x", token);
        GubbTestTextState replaced = await notes.ReadTextStateAsync(token);
        if (replaced.Text != "x" || replaced.TextLength != 1 || replaced.CaretIndex != 1 ||
            replaced.SelectionStart != 1 || replaced.SelectionLength != 0)
            throw new InvalidOperationException("Typing over the selected working notes did not replace that range.");

        await notes.ExpectFocusedAsync(token);
        await window.PressChordAsync(GubbTestChord.ControlZ, token);
        GubbTestTextState undone = await notes.ReadTextStateAsync(token);
        if (undone.Text != NotesText || undone.CaretIndex != 0 || undone.SelectionStart != 0 || undone.SelectionLength != NotesText.Length)
            throw new InvalidOperationException("Undo did not restore the replaced working notes text and selection.");

        await notes.ExpectFocusedAsync(token);
        await window.PressChordAsync(GubbTestChord.ControlY, token);
        edited = await notes.ReadTextStateAsync(token);
        if (edited.Text != "x" || edited.CaretIndex != 1 || edited.SelectionStart != 1 || edited.SelectionLength != 0)
            throw new InvalidOperationException("Redo did not restore the replacement text and caret.");

        await notes.ExpectFocusedAsync(token);
        await window.PressChordAsync(GubbTestChord.ControlZ, token);
        await notes.ExpectFocusedAsync(token);
        await window.PressAsync(GubbTestKey.End, token);
        edited = await notes.ReadTextStateAsync(token);
        if (edited.Text != NotesText || edited.CaretIndex != NotesText.Length || edited.SelectionStart != NotesText.Length || edited.SelectionLength != 0)
            throw new InvalidOperationException("Undo and End did not restore the original working notes and final caret.");

        await notes.ExpectFocusedAsync(token);
        GubbTestTextEditorScrollState textViewport = await notes.ReadTextEditorScrollAsync(token);
        double textY = textViewport.ViewportClipTop - textViewport.ViewportTop + 9;
        double textLeft = textViewport.ViewportClipLeft - textViewport.ViewportLeft;
        double textRight = textLeft + textViewport.ViewportClipWidth;
        double selectionStartX = textLeft + 1;
        double selectionEndX = textRight - 1;
        // This fixture's 15px "Draft note" line puts x=20 inside the first word, away from the viewport edge.
        double wordClickX = textLeft + 20;
        await notes.DoubleClickTextEditorAsync(wordClickX, textY, token);
        GubbTestTextState word = await ReadWordSelectionAsync(notes, token);
        if (word.Text != NotesText || word.SelectionStart is not int wordStart || word.SelectionLength != 5 ||
            wordStart < 0 || wordStart + 5 > NotesText.Length || NotesText.Substring(wordStart, 5) != "Draft")
            throw new InvalidOperationException($"A double click did not select the expected first word in working notes " +
                $"(viewport={textViewport.ViewportLeft:R},{textViewport.ViewportTop:R},{textViewport.ViewportWidth:R},{textViewport.ViewportHeight:R}; " +
                $"clip={textViewport.ViewportClipLeft:R},{textViewport.ViewportClipTop:R},{textViewport.ViewportClipWidth:R},{textViewport.ViewportClipHeight:R}; " +
                $"viewportPoint={wordClickX:R},{textY:R}; logicalPoint={textViewport.ViewportLeft + wordClickX:R}," +
                $"{textViewport.ViewportTop + textY:R}; caret={word.CaretIndex?.ToString() ?? "null"}; " +
                $"selection={word.SelectionStart?.ToString() ?? "null"}+{word.SelectionLength?.ToString() ?? "null"}; " +
                $"expected=Draft).");

        await notes.DragTextEditorSelectionAsync(selectionStartX, textY, selectionEndX, textY, token);
        GubbTestTextState range = await notes.ReadTextStateAsync(token);
        if (range.Text != NotesText || range.SelectionStart != 0 || range.SelectionLength != NotesText.Length ||
            range.CaretIndex != NotesText.Length)
            throw new InvalidOperationException($"A pointer drag from the clipped line start to its far edge did not select the complete working notes line " +
                $"(priorSelection={word.SelectionStart?.ToString() ?? "null"}+{word.SelectionLength?.ToString() ?? "null"}; " +
                $"priorCaret={word.CaretIndex?.ToString() ?? "null"}; " +
                $"actualSelection={range.SelectionStart?.ToString() ?? "null"}+{range.SelectionLength?.ToString() ?? "null"}; " +
                $"actualCaret={range.CaretIndex?.ToString() ?? "null"}; " +
                $"viewportStart={selectionStartX:R},{textY:R}; viewportEnd={selectionEndX:R},{textY:R}; " +
                $"expectedSelection=0+{NotesText.Length}; expectedCaret={NotesText.Length}).");

        await notes.ExpectFocusedAsync(token);
        await window.PressAsync(GubbTestKey.End, token);
        edited = await notes.ReadTextStateAsync(token);
        if (edited.Text != NotesText || edited.CaretIndex != NotesText.Length || edited.SelectionStart != NotesText.Length || edited.SelectionLength != 0)
            throw new InvalidOperationException("End did not restore a collapsed caret after pointer selection.");

        await archivedCaption.ExpectTextAsync("Archived note (read-only)", token);
        await archivedCaption.ClickAsync(token);
        await archived.ExpectFocusedAsync(token);
        GubbTestTextState archivedState = await archived.ReadTextStateAsync(token);
        if (archivedState.Kind != "TextEditor" || archivedState.Text != ArchivedText || archivedState.TextLength != ArchivedText.Length)
            throw new InvalidOperationException("The archived note did not retain its read-only authored contents.");

        await window.ById("read").ClickAsync(token);
        await window.ById("status").ExpectTextAsync(
            $"Record ; read {NotesText.Length} UTF-16 code units: {NotesText}", token);
        archivedState = await archived.ReadTextStateAsync(token);
        if (archivedState.Text != ArchivedText || archivedState.TextLength != ArchivedText.Length)
            throw new InvalidOperationException("Reading the working note changed the archived note contents.");
    }

    internal static async Task RunKeyAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestElement notes = window.ById("notes");

        await FocusEmptyNotesAsync(window.ById("notes-caption"), notes, token);
        await window.PressAsync(GubbTestKey.Digit7, token);

        GubbTestTextState state = await notes.ReadTextStateAsync(token);
        RequireCollapsedText(state, "7", "The focused TextArea did not retain physical Digit7 input with a collapsed caret at the end.");
    }

    internal static async Task RunX11KeyboardAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestElement notes = window.ById("notes");
        await FocusEmptyNotesAsync(window.ById("notes-caption"), notes, token);

        await notes.TypeTextAsync(NotesText, token);
        RequireCollapsedText(await notes.ReadTextStateAsync(token), NotesText,
            "X11 text input did not retain the typed TextEditor contents and end caret.");

        await window.PressAsync(GubbTestKey.Home, token);
        await window.PressChordAsync(GubbTestChord.ShiftEnd, token);
        GubbTestTextState selected = await notes.ReadTextStateAsync(token);
        if (selected.Text != NotesText || selected.CaretIndex != NotesText.Length ||
            selected.SelectionStart != 0 || selected.SelectionLength != NotesText.Length)
            throw new InvalidOperationException("X11 Shift+End did not select the complete TextEditor line.");

        await window.PressAsync(GubbTestKey.End, token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await notes.TypeTextAsync("7", token);
        RequireCollapsedText(await notes.ReadTextStateAsync(token), "7",
            "X11 typing did not replace the selected TextEditor contents with one character.");

        await window.PressChordAsync(GubbTestChord.ControlZ, token);
        GubbTestTextState undone = await notes.ReadTextStateAsync(token);
        if (undone.Text != NotesText || undone.SelectionStart != 0 || undone.SelectionLength != NotesText.Length)
            throw new InvalidOperationException("X11 Control+Z did not restore the selected TextEditor contents and selection.");

        await window.PressChordAsync(GubbTestChord.ControlY, token);
        RequireCollapsedText(await notes.ReadTextStateAsync(token), "7",
            "X11 Control+Y did not restore the one-character TextEditor replacement.");

        const string remainingText = " + 9 = 16!";
        await notes.TypeTextAsync(remainingText, token);
        RequireCollapsedText(await notes.ReadTextStateAsync(token), "7" + remainingText,
            "X11 layout-based typing did not retain the complete TextEditor text and end caret.");
    }

    private static async Task FocusEmptyNotesAsync(GubbTestElement caption, GubbTestElement notes,
        CancellationToken token)
    {
        await caption.ClickAsync(token);
        await notes.ExpectFocusedAsync(token);

        GubbTestTextState state = await notes.ReadTextStateAsync(token);
        if (state.Kind != "TextEditor" || state.Text != string.Empty || state.TextLength != 0 ||
            state.CaretIndex != 0 || state.SelectionStart != 0 || state.SelectionLength != 0)
            throw new InvalidOperationException("The working notes editor did not start empty with a collapsed caret at the beginning.");
    }

    private static void RequireCollapsedText(GubbTestTextState state, string expectedText, string errorMessage)
    {
        if (state.Kind != "TextEditor" || state.Text != expectedText || state.TextLength != expectedText.Length ||
            state.CaretIndex != expectedText.Length || state.SelectionStart != expectedText.Length || state.SelectionLength != 0)
            throw new InvalidOperationException(errorMessage);
    }

    private static async Task<GubbTestTextState> ReadWordSelectionAsync(GubbTestElement notes, CancellationToken token)
    {
        long startedAt = System.Diagnostics.Stopwatch.GetTimestamp();
        GubbTestTextState state = await notes.ReadTextStateAsync(token);

        while (state.Kind == "TextEditor" && state.Text == NotesText && state.TextLength == NotesText.Length &&
            state.SelectionLength == 0 && state.SelectionStart == state.CaretIndex &&
            System.Diagnostics.Stopwatch.GetElapsedTime(startedAt) < WordSelectionObservationLimit)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20), token);
            state = await notes.ReadTextStateAsync(token);
        }

        return state;
    }

}
