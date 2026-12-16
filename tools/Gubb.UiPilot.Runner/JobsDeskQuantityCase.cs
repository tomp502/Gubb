using Gubb.UiPilot;

internal static class JobsDeskQuantityCase
{
    private const string GridId = "line-grid";
    private const string LineDescription = "Call-out";
    private const string InitialQuantity = "2";
    private const string InitialAmount = "£25.00";
    private const string UpdatedQuantity = "7";
    private const string UpdatedAmount = "£87.50";
    private const string UpdatedTotal = "£127.45";

    internal static async Task RunAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestDataGrid grid = window.DataGrid(GridId);
        GubbTestDataGridCellLocator quantity = await grid.FindUniqueCellAsync(
            "Description", LineDescription, "Qty", token);
        GubbTestDataGridState layout = await grid.ReadStateAsync(cancellationToken: token);
        int amountColumn = layout.Headers.Single(header => header.Header == "Amount").Index;
        var requestedCells = new[]
        {
            new GubbTestDataGridCellAddress(quantity.Row, quantity.Column),
            new GubbTestDataGridCellAddress(quantity.Row, amountColumn)
        };
        GubbTestDataGridState initial = await grid.ReadStateAsync(requestedCells, token);
        Require(ReadCell(initial, quantity.Row, quantity.Column).CommittedText == InitialQuantity,
            $"Expected the seeded '{LineDescription}' quantity to be {InitialQuantity}.");
        Require(ReadCell(initial, quantity.Row, amountColumn).CommittedText == InitialAmount,
            $"Expected the seeded '{LineDescription}' amount to be {InitialAmount}.");
        await window.ById("quote-total").ExpectTextAsync("£64.95", token);

        await grid.ClickAsync(quantity, token);
        await DataGridCaseAssertions.RequireSelectedCellAsync(grid, quantity, InitialQuantity, token, "quantity click");
        await window.PressAsync(GubbTestKey.Enter, token);
        await DataGridCaseAssertions.RequireDraftAsync(grid, quantity, InitialQuantity, InitialQuantity,
            token, "Enter on quantity cell");
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await window.PressAsync(GubbTestKey.Digit7, token);
        await DataGridCaseAssertions.RequireDraftAsync(grid, quantity, UpdatedQuantity, InitialQuantity,
            token, "Ctrl+A and digit input");
        await window.PressAsync(GubbTestKey.Enter, token);

        GubbTestDataGridState committed = await grid.ReadStateAsync(requestedCells, token);
        Require(committed.DraftCell is null && committed.DraftText is null,
            "Expected the quantity draft to be cleared after commit.");
        Require(ReadCell(committed, quantity.Row, quantity.Column).CommittedText == UpdatedQuantity,
            $"Expected the committed quantity to be {UpdatedQuantity}.");
        Require(ReadCell(committed, quantity.Row, amountColumn).CommittedText == UpdatedAmount,
            $"Expected the calculated line amount to be {UpdatedAmount}.");
        await window.ById("quote-total").ExpectTextAsync(UpdatedTotal, token);
    }

    private static GubbTestDataGridCell ReadCell(GubbTestDataGridState state, int row, int column) =>
        state.Cells.Single(candidate => candidate.Row == row && candidate.Column == column);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
