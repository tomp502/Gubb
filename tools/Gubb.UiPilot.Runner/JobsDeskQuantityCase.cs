using Gubb.UiPilot;

internal static class JobsDeskQuantityCase
{
    private const int InitialLineCount = 9;
    private const string LineDescription = "Call-out";
    private const string InitialQuantity = "2";
    private const string InitialAmount = "£25.00";
    private const string UpdatedQuantity = "7";
    private const string UpdatedAmount = "£87.50";
    private const string UpdatedTotal = "£127.45";
    private const string InvalidQuantityDraft = "77777";

    internal static async Task RunAsync(GubbTestApp app, string executable, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        bool qt = Path.GetFileName(executable) is "Gubb.JobsDesk.Qt" or "Gubb.JobsDesk.Qt.exe";
        GubbTestDataGrid grid = window.DataGrid(qt ? "line_grid" : "line-grid");
        GubbTestElement total = window.ById(qt ? "quote_total" : "quote-total");
        GubbTestElement add = window.ById(qt ? "add_line" : "add-line");
        GubbTestElement remove = window.ById(qt ? "remove_line" : "remove-line");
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
        await total.ExpectTextAsync("£64.95", token);

        await grid.ClickAsync(quantity, token);
        await DataGridCaseAssertions.RequireSelectedCellAsync(grid, quantity, InitialQuantity, token, "quantity click");
        await window.PressAsync(GubbTestKey.Enter, token);
        await DataGridCaseAssertions.RequireDraftAsync(grid, quantity, InitialQuantity, InitialQuantity,
            token, "Enter on quantity cell");
        await window.PressAsync(GubbTestKey.End, token);
        await DataGridCaseAssertions.RequireDraftAsync(grid, quantity, InitialQuantity, InitialQuantity,
            token, "End before the quantity pixel baseline");

        GubbTestDataGridState pixelState = await grid.ReadStateAsync(requestedCells, token);
        GubbTestDataGridGeometry quantityGeometry = ReadCell(pixelState, quantity.Row, quantity.Column).Geometry
            ?? throw new InvalidDataException("The quantity cell did not expose its committed pixel-check geometry.");
        GubbTestDataGridGeometry amountGeometry = ReadCell(pixelState, quantity.Row, amountColumn).Geometry
            ?? throw new InvalidDataException("The Amount cell did not expose its committed control geometry.");
        GubbTestWindowInfo content = window.WindowInfo
            ?? throw new InvalidDataException("The Jobs Desk window did not expose its authenticated content offset.");
        var (windowGeometry, endScreenshot) = await RunnerScreenshotSupport.CaptureStableAsync(window, token);
        var endPatch = CaptureCellPatch(endScreenshot, windowGeometry, content, quantityGeometry);
        var amountPatch = CaptureCellPatch(endScreenshot, windowGeometry, content, amountGeometry);

        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await DataGridCaseAssertions.RequireDraftAsync(grid, quantity, InitialQuantity, InitialQuantity,
            token, "Ctrl+A selecting the original quantity");
        var (_, selectedScreenshot) = await RunnerScreenshotSupport.CaptureUntilAsync(window, windowGeometry,
            (_, screenshot) => HasSelectionPixels(endPatch,
                CaptureCellPatch(screenshot, windowGeometry, content, quantityGeometry)),
            "quantity selection", token);
        var selectedPatch = CaptureCellPatch(selectedScreenshot, windowGeometry, content, quantityGeometry);
        var selectedAmountPatch = CaptureCellPatch(selectedScreenshot, windowGeometry, content, amountGeometry);
        Require(HasSelectionPixels(endPatch, selectedPatch),
            "The quantity selection pixels did not remain visible in the accepted screenshot.");
        Require(amountPatch.CountChangedPixels(selectedAmountPatch) == 0,
            "The unchanged Amount cell pixels changed while the quantity text was selected.");

        await window.PressAsync(GubbTestKey.End, token);
        await DataGridCaseAssertions.RequireDraftAsync(grid, quantity, InitialQuantity, InitialQuantity,
            token, "End restoring the quantity draft after pixel selection");

        await window.PressChordAsync(GubbTestChord.ControlA, token);
        for (int digit = 0; digit < InvalidQuantityDraft.Length; digit++)
            await window.PressAsync(GubbTestKey.Digit7, token);

        await DataGridCaseAssertions.RequireDraftAsync(grid, quantity, InvalidQuantityDraft, InitialQuantity,
            token, "entering an out-of-range quantity before Add line");
        await add.ClickAsync(token);
        await RequireRejectedQuantityStateAsync(total, grid, quantity, requestedCells, amountColumn,
            token, "Add line");

        await remove.ClickAsync(token);
        await RequireRejectedQuantityStateAsync(total, grid, quantity, requestedCells, amountColumn,
            token, "Remove selected line");

        await grid.ClickAsync(quantity, token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await window.PressAsync(GubbTestKey.Digit7, token);
        await DataGridCaseAssertions.RequireDraftAsync(grid, quantity, UpdatedQuantity, InitialQuantity,
            token, "correcting the rejected quantity draft");
        await window.PressAsync(GubbTestKey.Enter, token);

        GubbTestDataGridState committed = await grid.ReadStateAsync(requestedCells, token);
        Require(committed.DraftCell is null && committed.DraftText is null,
            "Expected the quantity draft to be cleared after commit.");
        Require(ReadCell(committed, quantity.Row, quantity.Column).CommittedText == UpdatedQuantity,
            $"Expected the committed quantity to be {UpdatedQuantity}.");
        Require(ReadCell(committed, quantity.Row, amountColumn).CommittedText == UpdatedAmount,
            $"Expected the calculated line amount to be {UpdatedAmount}.");
        await total.ExpectTextAsync(UpdatedTotal, token);

        await remove.ClickAsync(token);
        GubbTestDataGridState remaining = await grid.ReadStateAsync(cancellationToken: token);
        Require(remaining.RowCount == InitialLineCount - 1,
            $"Removing the selected Call-out line left {remaining.RowCount} rows instead of eight.");
        await total.ExpectTextAsync("£39.95", token);

        await add.ClickAsync(token);
        GubbTestDataGridState added = await grid.ReadStateAsync(cancellationToken: token);
        Require(added.RowCount == InitialLineCount, "Add line did not append a new row.");
        await total.ExpectTextAsync("£39.95", token);
    }

    private static async Task RequireRejectedQuantityStateAsync(GubbTestElement total, GubbTestDataGrid grid,
        GubbTestDataGridCellLocator quantity, IReadOnlyList<GubbTestDataGridCellAddress> requestedCells,
        int amountColumn, CancellationToken token, string action)
    {
        GubbTestDataGridState state = await grid.ReadStateAsync(requestedCells, token);
        Require(state.RowCount == InitialLineCount && state.DraftCell == quantity && state.DraftText == InvalidQuantityDraft,
            $"{action} changed the rejected quantity draft or row count: rows={state.RowCount}, draft={state.DraftCell}, text={state.DraftText ?? "<null>"}.");
        Require(ReadCell(state, quantity.Row, quantity.Column).CommittedText == InitialQuantity,
            $"{action} changed the committed quantity while its draft was rejected.");
        Require(ReadCell(state, quantity.Row, amountColumn).CommittedText == InitialAmount,
            $"{action} changed the Call-out amount while its draft was rejected.");
        await total.ExpectTextAsync("£64.95", token);
    }

    private static GubbTestDataGridCell ReadCell(GubbTestDataGridState state, int row, int column) =>
        state.Cells.Single(candidate => candidate.Row == row && candidate.Column == column);

    private static RunnerScreenshotSupport.PixelPatch CaptureCellPatch(GubbTestScreenshot screenshot,
        GubbTestWindowGeometry window, GubbTestWindowInfo content, GubbTestDataGridGeometry cell)
    {
        const double inset = 3;
        double left = cell.ClipLeft + inset;
        double top = cell.ClipTop + inset;
        double width = cell.ClipWidth - inset * 2;
        double height = cell.ClipHeight - inset * 2;
        if (width <= 0 || height <= 0)
            throw new InvalidDataException("The visible DataGrid cell is too small for an interior pixel check.");

        return RunnerScreenshotSupport.CapturePatch(screenshot, window, content, left, top, width, height);
    }

    private static bool HasSelectionPixels(RunnerScreenshotSupport.PixelPatch end,
        RunnerScreenshotSupport.PixelPatch selected)
    {
        int changedPixels = end.CountChangedPixels(selected);
        var (background, backgroundPixels) = selected.MostCommonChangedColour(end);
        if (changedPixels < 20 || backgroundPixels < 12)
            return false;

        // The caret sits at the selection edge; require the glyph evidence inside the fill.
        int glyphPixels = selected.CountContrastingPixelsWithinChangedColour(end, background, 2,
            out int glyphColumns, out int glyphRows);
        return glyphPixels >= 6 && glyphColumns >= 3 && glyphRows >= 4;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
