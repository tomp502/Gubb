using Gubb.UiPilot;

internal static class DataGridBindingCase
{
    private const string InitialModel =
        "Model: Acme = 2 × 5.00 = 10.00; Northwind = 3 × 4.00 = 12.00; Plan=basic";
    private const string UpdatedModel =
        "Model: Acme = 2 × 7.00 = 14.00; Northwind = 3 × 4.00 = 12.00; Plan=basic";
    private const string ChangedPlan =
        "Model: Acme = 2 × 7.00 = 14.00; Northwind = 3 × 4.00 = 12.00; Plan=priority";

    internal static async Task RunAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestDataGrid grid = window.DataGrid("data-grid");
        GubbTestElement readout = window.ById("data-grid-status");
        await readout.ExpectTextAsync(InitialModel, token);

        GubbTestDataGridCellLocator price = await grid.FindUniqueCellAsync(
            "Customer", "Acme", "Price", token);
        GubbTestDataGridCellLocator total = await grid.FindUniqueCellAsync(
            "Customer", "Acme", "Total", token);
        var priceAddress = new GubbTestDataGridCellAddress(price.Row, price.Column);
        var totalAddress = new GubbTestDataGridCellAddress(total.Row, total.Column);
        GubbTestDataGridState initial = await grid.ReadStateAsync([priceAddress, totalAddress], token);
        RequireCell(initial, price, "5.00", "the initial typed price");
        RequireCell(initial, total, "10.00", "the calculated total before editing");

        await grid.ClickAsync(price, token);
        await DataGridCaseAssertions.RequireSelectedCellAsync(grid, price, "5.00", token, "price cell click");
        await window.PressAsync(GubbTestKey.Enter, token);
        await DataGridCaseAssertions.RequireDraftAsync(grid, price, "5.00", "5.00", token,
            "starting the price edit");

        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await grid.TypeLatinKeysAsync(price, "invalid", token);
        await window.PressAsync(GubbTestKey.Enter, token);
        GubbTestDataGridState rejected = await grid.ReadStateAsync([priceAddress, totalAddress], token);
        if (rejected.SelectedCell != price || rejected.DraftCell != price || rejected.DraftText != "invalid")
            throw new InvalidDataException("Invalid price input did not remain in the selected draft.");
        if (!rejected.SelectedEditorFocused || !rejected.DraftEditorFocused)
            throw new InvalidDataException("The rejected price draft did not retain editor focus.");
        RequireCell(rejected, price, "5.00", "the typed price after invalid input");
        RequireCell(rejected, total, "10.00", "the calculated total after invalid input");
        const string validationMessage = "Enter a price as a decimal number.";
        IReadOnlyList<GubbTestInspectionElement> rejectedTree = await window.InspectAsync("data-grid", token);
        GubbTestInspectionElement validationLabel = rejectedTree.Single(element =>
            element.Kind == "Label" && element.CaptionStatus == GubbTestCaptionStatus.Exact &&
            element.Caption == validationMessage);
        if (!validationLabel.Visible || validationLabel.Bounds is not { Width: > 0, Height: > 0 } ||
            validationLabel.ClippedBounds is not { Width: > 0, Height: > 0 })
            throw new InvalidDataException("Invalid Enter did not show the visible DataGrid validation Label.");
        await readout.ExpectTextAsync(InitialModel, token);

        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await window.PressAsync(GubbTestKey.Digit7, token);
        await DataGridCaseAssertions.RequireDraftAsync(grid, price, "7", "5.00", token,
            "typing the corrected price");
        GubbTestDataGridCellLocator nextPrice = await grid.FindUniqueCellAsync(
            "Customer", "Northwind", "Price", token);

        await window.PressAsync(GubbTestKey.Tab, token);
        GubbTestDataGridState committed = await grid.ReadStateAsync(
            [priceAddress, totalAddress, new GubbTestDataGridCellAddress(nextPrice.Row, nextPrice.Column)], token);
        if (committed.SelectedCell != total || committed.DraftCell is not null || committed.DraftText is not null)
            throw new InvalidDataException("Tab did not commit the price edit and move selection to its calculated Total neighbour.");
        RequireCell(committed, price, "7.00", "the committed canonical price");
        RequireCell(committed, total, "14.00", "the refreshed calculated sibling");
        RequireCell(committed, nextPrice, "4.00", "the unchanged neighbouring row price");
        if (committed.Cells.FirstOrDefault(cell => cell.Row == total.Row && cell.Column == total.Column &&
                cell.RowIdentity == total.RowIdentity) is not { Focused: true })
            throw new InvalidDataException("The calculated Total neighbour was selected without receiving focus.");
        await readout.ExpectTextAsync(UpdatedModel, token);
        IReadOnlyList<GubbTestInspectionElement> correctedTree = await window.InspectAsync("data-grid", token);
        if (correctedTree.Any(element => element.Kind == "Label" &&
                element.CaptionStatus == GubbTestCaptionStatus.Exact && element.Caption == validationMessage &&
                element.Visible && element.ClippedBounds is { Width: > 0, Height: > 0 }))
            throw new InvalidDataException("The DataGrid validation Label remained visible after the corrected Tab commit.");

        await window.ById("data-grid-commit-pending").ClickAsync(token);
        await window.PressAsync(GubbTestKey.Tab, token);
        await window.ById("data-grid-bound-plan").ExpectFocusedAsync(token);
        await window.PressAsync(GubbTestKey.Down, token);
        await readout.ExpectTextAsync(ChangedPlan, token);
        await window.CloseAsync(token);
    }

    private static void RequireCell(GubbTestDataGridState state, GubbTestDataGridCellLocator cell,
        string expectedText, string phase)
    {
        if (CellText(state, cell) != expectedText)
            throw new InvalidDataException($"The {phase} was '{CellText(state, cell)}', expected '{expectedText}'.");
    }

    private static string? CellText(GubbTestDataGridState state, GubbTestDataGridCellLocator cell) =>
        state.Cells.FirstOrDefault(candidate => candidate.Row == cell.Row && candidate.Column == cell.Column &&
            candidate.RowIdentity == cell.RowIdentity)?.CommittedText;
}