using Gubb.Testing;

internal static class DataGridEditingCase
{
    private const string GridId = "data-grid";
    private const string InitialText = "Edit this cell with the keyboard";
    private const string AcceptedText = "updated note";
    private const string CorrectedText = "correct note";
    private const string CancelledText = "cancel note";
    private const string RejectionStatus = "CellChanged +0. Rejected Note 'reject'.";

    internal static async Task RunAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestDataGrid grid = window.DataGrid(GridId);
        GubbTestDataGridCellLocator cell = await grid.FindUniqueCellAsync("Name", "Person 02", "Note", token);
        GubbTestDataGridState initial = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(cell.Row, cell.Column)], token);
        GubbTestDataGridCell initialCell = ReadCell(initial, cell.Row, cell.Column);
        Require(initialCell.CommittedText == InitialText, $"Expected the initial Note to be '{InitialText}'.");

        await grid.ClickAsync(cell, token);
        await DataGridCaseAssertions.RequireSelectedCellAsync(grid, cell, InitialText, token, "cell click");
        await window.PressAsync(GubbTestKey.Enter, token);
        await DataGridCaseAssertions.RequireDraftAsync(grid, cell, InitialText, InitialText, token, "Enter");
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await DataGridCaseAssertions.RequireDraftAsync(grid, cell, InitialText, InitialText, token, "Ctrl+A");
        await grid.TypeLatinKeysAsync(cell, AcceptedText, token);
        await DataGridCaseAssertions.RequireDraftAsync(grid, cell, AcceptedText, InitialText, token, "typing accepted text");
        await window.PressAsync(GubbTestKey.Enter, token);
        await RequireCommittedAsync(grid, cell, AcceptedText, token);
        await window.ById("data-grid-status").ExpectTextAsync("CellChanged +1. Changed row 2 (Person 02), Note.", token);

        await window.PressAsync(GubbTestKey.Enter, token);
        await DataGridCaseAssertions.RequireDraftAsync(grid, cell, AcceptedText, AcceptedText, token, "second Enter");
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await grid.TypeLatinKeysAsync(cell, "reject", token);
        await window.PressAsync(GubbTestKey.Enter, token);
        GubbTestDataGridState rejected = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(cell.Row, cell.Column)], token);
        RequireDraft(rejected, cell, "reject");
        Require(ReadCell(rejected, cell.Row, cell.Column).CommittedText == AcceptedText,
            "Rejected text changed the committed Note.");
        await window.ById("data-grid-status").ExpectTextAsync(RejectionStatus, token);

        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await grid.TypeLatinKeysAsync(cell, CorrectedText, token);
        await window.PressAsync(GubbTestKey.Enter, token);
        await RequireCommittedAsync(grid, cell, CorrectedText, token);
        await window.ById("data-grid-status").ExpectTextAsync("CellChanged +1. Changed row 2 (Person 02), Note.", token);

        await window.PressAsync(GubbTestKey.Enter, token);
        await DataGridCaseAssertions.RequireDraftAsync(grid, cell, CorrectedText, CorrectedText, token, "third Enter");
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await grid.TypeLatinKeysAsync(cell, CancelledText, token);
        await window.PressAsync(GubbTestKey.Escape, token);
        await RequireCommittedAsync(grid, cell, CorrectedText, token);
    }

    private static void RequireDraft(GubbTestDataGridState state, GubbTestDataGridCellLocator cell, string draftText)
    {
        Require(state.SelectedCell == cell && state.DraftCell == cell && state.DraftEditorFocused &&
            state.SelectedEditorFocused && !state.DraftParked && state.DraftText == draftText,
            $"Expected selected/draft cell row={cell.Row}, column={cell.Column}, identity={cell.RowIdentity}; " +
            $"observed selected={state.SelectedCell}, draft={state.DraftCell}, draftText='{state.DraftText}', " +
            $"gridFocused={state.GridFocused}, selectedEditorFocused={state.SelectedEditorFocused}, " +
            $"draftEditorFocused={state.DraftEditorFocused}.");
    }

    private static async Task RequireCommittedAsync(GubbTestDataGrid grid, GubbTestDataGridCellLocator cell,
        string committedText, CancellationToken token)
    {
        GubbTestDataGridState state = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(cell.Row, cell.Column)], token);
        Require(state.DraftCell is null && state.DraftText is null,
            "Expected no DataGrid draft after the commit or cancellation.");
        Require(ReadCell(state, cell.Row, cell.Column).CommittedText == committedText,
            $"Expected the committed Note to be '{committedText}'.");
    }

    private static GubbTestDataGridCell ReadCell(GubbTestDataGridState state, int row, int column) =>
        state.Cells.Single(candidate => candidate.Row == row && candidate.Column == column);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
