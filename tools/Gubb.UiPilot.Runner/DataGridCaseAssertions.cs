using Gubb.UiPilot;

internal static class DataGridCaseAssertions
{
    private static readonly TimeSpan ObservationLimit = TimeSpan.FromSeconds(1);

    internal static Task<GubbTestDataGridState> RequireSelectedCellAsync(GubbTestDataGrid grid,
        GubbTestDataGridCellLocator cell, string committedText, CancellationToken token, string phase) =>
        ReadUntilAsync(grid, cell, state => state.SelectedCell == cell && state.DraftCell is null &&
            state.DraftText is null && state.SelectedEditorFocused &&
            CommittedText(state, cell) == committedText, token, phase);

    internal static Task<GubbTestDataGridState> RequireDraftAsync(GubbTestDataGrid grid,
        GubbTestDataGridCellLocator cell, string draftText, string committedText,
        CancellationToken token, string phase) =>
        ReadUntilAsync(grid, cell, state => state.SelectedCell == cell && state.DraftCell == cell &&
            state.DraftText == draftText && state.SelectedEditorFocused &&
            state.DraftEditorFocused && !state.DraftParked && CommittedText(state, cell) == committedText,
            token, phase);

    private static async Task<GubbTestDataGridState> ReadUntilAsync(GubbTestDataGrid grid,
        GubbTestDataGridCellLocator cell, Func<GubbTestDataGridState, bool> matches,
        CancellationToken token, string phase)
    {
        using var observation = CancellationTokenSource.CreateLinkedTokenSource(token);
        observation.CancelAfter(ObservationLimit);
        GubbTestDataGridState? state = null;
        try
        {
            while (true)
            {
                state = await grid.ReadStateAsync([new GubbTestDataGridCellAddress(cell.Row, cell.Column)], observation.Token);
                if (matches(state)) return state;
                await Task.Delay(TimeSpan.FromMilliseconds(20), observation.Token);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && observation.IsCancellationRequested)
        {
        }

        if (state is null)
            throw new InvalidOperationException($"DataGrid state was not observed after {phase} within {ObservationLimit.TotalMilliseconds:0} ms.");

        throw new InvalidOperationException($"DataGrid state did not settle after {phase} within {ObservationLimit.TotalMilliseconds:0} ms: " +
            $"selected={Describe(state.SelectedCell)}, draft={Describe(state.DraftCell)}, draftText={Quote(state.DraftText)}, " +
            $"committedText={Quote(CommittedText(state, cell))}, gridFocused={state.GridFocused}, " +
            $"selectedEditorFocused={state.SelectedEditorFocused}, draftEditorFocused={state.DraftEditorFocused}, " +
            $"draftParked={state.DraftParked}.");
    }

    private static string? CommittedText(GubbTestDataGridState state, GubbTestDataGridCellLocator cell) =>
        state.Cells.FirstOrDefault(candidate => candidate.Row == cell.Row && candidate.Column == cell.Column &&
            candidate.RowIdentity == cell.RowIdentity)?.CommittedText;

    private static string Describe(GubbTestDataGridCellLocator? cell) => cell is null ? "none" :
        $"row={cell.Row},column={cell.Column},identity={cell.RowIdentity}";

    private static string Quote(string? text) => text is null ? "null" : $"'{text}'";
}
