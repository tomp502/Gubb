using Gubb.UiPilot;

internal static class DataGridStateCase
{
    private const string GridId = "data-grid";
    private const string InitialText = "Edit this cell with the keyboard";
    private const string DraftText = "state draft";
    private const string StaleIdentityError = "The requested DataGrid cell for grid 'data-grid' is stale. The DataGrid, row, or column identity no longer resolves; no native input is admitted. Resolve the current grid and cell, then rerun the script; this action failure ends the session.";

    internal static async Task<GubbTestReceipt> RunAsync(string executable, CancellationToken token)
    {
        string marker = Guid.NewGuid().ToString("N");
        string? reachedFinalRefusalMarker = null;
        var options = new GubbTestOptions { Arguments = ["--data-grid-form"], AllowInitialCaptionClick = true };
        try
        {
            _ = await GubbTest.RunAsync(executable,
                (app, cancellation) => ExerciseAsync(app, cancellation, () => reachedFinalRefusalMarker = marker), options, token);
            throw new InvalidOperationException("Clicking the retired DataGrid locator unexpectedly succeeded.");
        }
        catch (Exception error) when (GubbTest.GetReceipt(error) is { } receipt)
        {
            if (!IsExpectedStaleRefusal(receipt, reachedFinalRefusalMarker == marker, error))
            {
                throw;
            }
            return receipt;
        }
    }

    private static async Task ExerciseAsync(GubbTestApp app, CancellationToken token, Action markFinalRefusal)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestDataGrid grid = window.DataGrid(GridId);
        GubbTestDataGridState initialState = await grid.ReadStateAsync(cancellationToken: token);
        GubbTestDataGridCellLocator original = await grid.FindUniqueCellAsync(
            "Name", "Person 02", "Note", token);

        await grid.ClickAsync(original, token);
        await DataGridCaseAssertions.RequireSelectedCellAsync(grid, original, InitialText, token, "cell click");
        await window.PressAsync(GubbTestKey.Enter, token);
        await DataGridCaseAssertions.RequireDraftAsync(grid, original, InitialText, InitialText, token, "Enter");
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await grid.TypeLatinKeysAsync(original, DraftText, token);
        await DataGridCaseAssertions.RequireDraftAsync(grid, original, DraftText, InitialText,
            token, "Ctrl+A and typing draft text");

        await window.ById("data-grid-remove-above-draft").ClickAsync(token);
        GubbTestDataGridCellLocator moved = await grid.FindUniqueCellAsync(
            "Name", "Person 02", "Note", token);
        GubbTestDataGridState afterMove = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(moved.Row, moved.Column)], token);
        Require(moved.Row == original.Row - 1 && moved.RowIdentity == original.RowIdentity,
            "Removing the preceding row changed the drafted row identity or did not change its ordinal.");
        RequireDraft(afterMove, moved, DraftText, requireFocus: false);

        await window.ById("data-grid-remove-drafted").ClickAsync(token);
        GubbTestDataGridState afterRemoval = await grid.ReadStateAsync(cancellationToken: token);
        Require(afterRemoval.RowCount == initialState.RowCount - 2 && afterRemoval.DraftCell is null && afterRemoval.DraftText is null,
            "Removing the drafted row did not retire the editor and draft.");

        await window.ById("data-grid-replace-rows").ClickAsync(token);
        GubbTestDataGridCellLocator first = await grid.FindUniqueCellAsync(
            "Name", "New sample", "Note", token);
        GubbTestDataGridCellLocator second = await grid.FindUniqueCellAsync(
            "Name", "Second sample", "Note", token);
        GubbTestDataGridState replaced = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(first.Row, first.Column),
             new GubbTestDataGridCellAddress(second.Row, second.Column)], token);
        Require(replaced.RowCount == 2 && first.Row == 0 && second.Row == 1 && first.RowIdentity != second.RowIdentity &&
            first.RowIdentity != original.RowIdentity && second.RowIdentity != original.RowIdentity,
            "Replacing rows did not publish the two unique replacement identities.");
        Require(replaced.DraftCell is null && replaced.DraftText is null,
            "Replacing rows left a draft editor active.");

        // This is deliberately last: a stale locator failure is sticky in the driver and ends the case.
        markFinalRefusal();
        await grid.ClickAsync(original, token);
    }

    private static bool IsExpectedStaleRefusal(GubbTestReceipt receipt, bool reachedFinalRefusal, Exception error)
    {
        GubbTestStep? finalStep = receipt.Steps.LastOrDefault();
        return reachedFinalRefusal && receipt.Outcome == "failed" && receipt.Phase == "script" &&
            string.Equals(receipt.Error, StaleIdentityError, StringComparison.Ordinal) &&
            error.Message == StaleIdentityError &&
            finalStep is
            {
                Action: "click DataGrid cell",
                Locator: GridId,
                Status: "stale",
                Error: StaleIdentityError,
                AttemptedInputEvents: 0,
                InsertedInputEvents: 0
            } && receipt.CloseRequested && !receipt.ForcedTermination && receipt.ChildExitCode == 0 &&
            receipt.CleanupErrors.Count == 0;
    }

    private static void RequireDraft(GubbTestDataGridState state, GubbTestDataGridCellLocator cell, string text,
        bool requireFocus)
    {
        Require(state.DraftCell == cell && state.SelectedCell == cell && state.DraftText == text &&
            (!requireFocus || state.SelectedEditorFocused && state.DraftEditorFocused && !state.DraftParked),
            $"Expected selected/draft cell row={cell.Row}, column={cell.Column}, identity={cell.RowIdentity} " +
            $"to retain '{text}'; observed selected={state.SelectedCell}, draft={state.DraftCell}, " +
            $"draftText='{state.DraftText}', gridFocused={state.GridFocused}, " +
            $"selectedEditorFocused={state.SelectedEditorFocused}, draftEditorFocused={state.DraftEditorFocused}.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
