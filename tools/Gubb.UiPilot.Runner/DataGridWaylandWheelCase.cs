using Gubb.UiPilot;

internal static class DataGridWaylandWheelCase
{
    private const string GridId = "data-grid";

    internal static Task<GubbTestReceipt> RunAsync(GubbTestWslgTarget target, CancellationToken token) =>
        GubbTest.RunAsync(target, ExerciseAsync,
            new GubbTestOptions { Arguments = ["--data-grid-form", "--large"] }, token);

    private static async Task ExerciseAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestDataGrid grid = app.MainWindow.DataGrid(GridId);
        GubbTestDataGridCellLocator anchor = await grid.FindUniqueCellAsync(
            "Name", "Person 02", "Name", token);
        GubbTestDataGridState before = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(anchor.Row, anchor.Column)], token);
        GubbTestDataGridCell beforeCell = Cell(before, anchor);
        Require(before.RowCount == 10_000 && before.VerticalOffset == 0 && before.HorizontalOffset == 0 &&
            beforeCell.Visible && beforeCell.Enabled && beforeCell.Geometry is
                { Width: > 0, Height: > 0, ClipWidth: > 0, ClipHeight: > 0, HitX: not null, HitY: not null },
            "The WSLg wheel fixture did not start with the exact Person 02 cell visible at the origin.");

        await grid.WheelAsync(anchor, GubbTestDataGridWheelAxis.Vertical, -1, token);

        GubbTestDataGridState after = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(anchor.Row, anchor.Column)], token);
        GubbTestDataGridCell afterCell = Cell(after, anchor);
        Require(after.SessionIdentity == before.SessionIdentity && after.WindowId == before.WindowId &&
            after.GridIdentity == before.GridIdentity && after.GridAttachment == before.GridAttachment &&
            after.RowGeneration == before.RowGeneration && afterCell.RowIdentity == beforeCell.RowIdentity &&
            after.VerticalOffset > before.VerticalOffset && after.HorizontalOffset == before.HorizontalOffset,
            "One vertical WSLg wheel action did not move the same DataGrid's vertical offset alone.");
    }

    private static GubbTestDataGridCell Cell(GubbTestDataGridState state, GubbTestDataGridCellLocator locator) =>
        state.Cells.Single(cell => cell.Row == locator.Row && cell.Column == locator.Column &&
            cell.RowIdentity == locator.RowIdentity);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
