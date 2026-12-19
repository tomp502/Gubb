using Gubb.UiPilot;

internal static class DataGridWheelCase
{
    private const string GridId = "data-grid";

    internal static async Task RunAsync(GubbTestApp app, CancellationToken token)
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
    }

    private static GubbTestDataGridCell Cell(GubbTestDataGridState state, GubbTestDataGridCellLocator locator) =>
        state.Cells.Single(cell => cell.Row == locator.Row && cell.Column == locator.Column &&
            cell.RowIdentity == locator.RowIdentity);
}
