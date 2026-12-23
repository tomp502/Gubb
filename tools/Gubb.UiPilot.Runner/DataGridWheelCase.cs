using Gubb.UiPilot;

internal static class DataGridWheelCase
{
    private const string GridId = "data-grid";
    private static readonly TimeSpan HeldDownDuration = TimeSpan.FromMilliseconds(1500);
    private static readonly TimeSpan ReleaseCheckDelay = TimeSpan.FromMilliseconds(200);

    internal static async Task RunAsync(GubbTestApp app, CancellationToken token, bool heldKey)
    {
        GubbTestDataGrid grid = app.MainWindow.DataGrid(GridId);
        GubbTestDataGridCellLocator anchor = await grid.FindUniqueCellAsync(
            "Name", "Person 02", "Name", token);
        GubbTestDataGridState before = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(anchor.Row, anchor.Column)], token);
        GubbTestDataGridCell beforeCell = Cell(before, anchor);

        if (before.RowCount != 10_000 || before.VerticalOffset != 0 || before.HorizontalOffset != 0)
            throw new InvalidOperationException("The DataGrid wheel fixture did not start with 10,000 rows and both offsets at zero.");

        if (!beforeCell.Visible || !beforeCell.Enabled || beforeCell.Geometry is not
            { Width: > 0, Height: > 0, ClipWidth: > 0, ClipHeight: > 0, HitX: not null, HitY: not null })
            throw new InvalidOperationException("The DataGrid wheel fixture did not start with the exact Person 02 Name cell visible and hittable at the origin.");

        await grid.WheelAsync(anchor, GubbTestDataGridWheelAxis.Vertical, -1, token);

        GubbTestDataGridState after = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(anchor.Row, anchor.Column)], token);
        GubbTestDataGridCell afterCell = Cell(after, anchor);
        bool sameTarget = after.SessionIdentity == before.SessionIdentity && after.WindowId == before.WindowId &&
            after.GridIdentity == before.GridIdentity && after.GridAttachment == before.GridAttachment &&
            after.RowGeneration == before.RowGeneration && afterCell.RowIdentity == beforeCell.RowIdentity;
        bool verticalOffsetMoved = after.VerticalOffset > before.VerticalOffset;
        bool horizontalOffsetStayed = after.HorizontalOffset == before.HorizontalOffset;
        if (!sameTarget || !verticalOffsetMoved || !horizontalOffsetStayed)
            throw new InvalidOperationException("One vertical wheel action did not move the same DataGrid's vertical offset alone.");

        if (OperatingSystem.IsLinux() && heldKey)
            await RequireHeldMovementAsync(grid, app.MainWindow, token);
    }

    private static async Task RequireHeldMovementAsync(GubbTestDataGrid grid, GubbTestWindow window,
        CancellationToken token)
    {
        GubbTestDataGridCellLocator currentCell = await grid.FindUniqueCellAsync(
            "Name", "Person 03", "Name", token);
        await grid.ClickAsync(currentCell, token);
        GubbTestDataGridState beforeHold = await DataGridCaseAssertions.RequireSelectedCellAsync(
            grid, currentCell, "Person 03", token, "held Down precondition");

        await window.HoldKeyAsync(GubbTestKey.Down, HeldDownDuration, token);
        GubbTestDataGridState afterHold = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(currentCell.Row, currentCell.Column)], token);
        if (afterHold.GridIdentity != beforeHold.GridIdentity || afterHold.GridAttachment != beforeHold.GridAttachment ||
            afterHold.RowGeneration != beforeHold.RowGeneration ||
            afterHold.SelectedCell is not { } moved || moved.Row <= currentCell.Row + 1 ||
            moved.Column != currentCell.Column || moved.RowIdentity == currentCell.RowIdentity ||
            afterHold.DraftCell is not null || afterHold.SelectedEditorFocused != true)
            throw new InvalidOperationException($"Held Down did not repeat idle DataGrid movement within the same grid: {beforeHold.SelectedCell} -> {afterHold.SelectedCell}, grid {beforeHold.GridIdentity}/{afterHold.GridIdentity}, generation {beforeHold.RowGeneration}/{afterHold.RowGeneration}, draft {afterHold.DraftCell}.");

        await Task.Delay(ReleaseCheckDelay, token);
        GubbTestDataGridState afterRelease = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(currentCell.Row, currentCell.Column)], token);
        if (afterRelease.GridIdentity != afterHold.GridIdentity || afterRelease.GridAttachment != afterHold.GridAttachment ||
            afterRelease.SelectedCell != afterHold.SelectedCell || afterRelease.DraftCell is not null ||
            afterRelease.SelectedEditorFocused != true ||
            afterRelease.VerticalOffset != afterHold.VerticalOffset || afterRelease.HorizontalOffset != afterHold.HorizontalOffset)
            throw new InvalidOperationException($"The DataGrid continued moving after key release: {afterHold.SelectedCell} -> {afterRelease.SelectedCell}.");

        GubbTestDataGridCellLocator selectedCell = afterRelease.SelectedCell ??
            throw new InvalidOperationException("Held Down left no current DataGrid cell to edit.");
        GubbTestDataGridState selectedState = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(selectedCell.Row, selectedCell.Column)], token);
        string committedText = Cell(selectedState, selectedCell).CommittedText ??
            throw new InvalidOperationException("The current DataGrid cell had no committed text before editing.");

        await window.PressAsync(GubbTestKey.Enter, token);
        await DataGridCaseAssertions.RequireDraftAsync(grid, selectedCell, committedText, committedText,
            token, "Enter before held Down while editing");

        await window.HoldKeyAsync(GubbTestKey.Down, HeldDownDuration, token);
        await DataGridCaseAssertions.RequireDraftAsync(grid, selectedCell, committedText, committedText,
            token, "held Down while editing");

        await window.PressAsync(GubbTestKey.Escape, token);
        await DataGridCaseAssertions.RequireSelectedCellAsync(grid, selectedCell, committedText,
            token, "Escape after held Down while editing");
    }

    private static GubbTestDataGridCell Cell(GubbTestDataGridState state, GubbTestDataGridCellLocator locator) =>
        state.Cells.Single(cell => cell.Row == locator.Row && cell.Column == locator.Column &&
            cell.RowIdentity == locator.RowIdentity);
}
