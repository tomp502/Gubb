using System.Text;
using System.Text.Json;
using Gubb.UiPilot;

internal static class JobsDeskFilePickerCase
{
    private const string SavedFileName = "jobs-desk-round-trip.json";
    private const string InvalidQuantity = "77777";
    private const string SavedQuantity = "7";
    private const string SavedAmount = "£87.50";
    private const string SavedTotal = "£127.45";

    internal static async Task<GubbTestReceipt> RunAsync(string executable, CancellationToken token,
        bool wayland = false)
    {
        DirectoryInfo fixture = Directory.CreateTempSubdirectory("Gubb.UiPilot.Runner-jobs-desk-picker-");
        string root = fixture.FullName;
        string seedPath = Path.Combine(root, "seed.json");
        string savedPath = Path.Combine(root, SavedFileName);
        byte[] seedBytes = Encoding.UTF8.GetBytes("picker-owned seed");

        try
        {
            await File.WriteAllBytesAsync(seedPath, seedBytes, token);
            GubbTestOptions options = new()
            {
                WorkingDirectory = root,
                AllowInitialCaptionClick = !wayland
            };
            GubbTestReceipt receipt = await GubbTest.RunAsync(executable, async (app, caseToken) =>
            {
                GubbTestWindow window = app.MainWindow;
                bool qt = Path.GetFileName(executable) is "Gubb.JobsDesk.Qt" or "Gubb.JobsDesk.Qt.exe";
                GubbTestDataGrid grid = window.DataGrid(qt ? "line_grid" : "line-grid");
                GubbTestElement total = window.ById(qt ? "quote_total" : "quote-total");
                GubbTestElement status = window.ById("status");

                await PrepareQuantityForSaveAsync(window, grid, caseToken);

                GubbTestDialog save = await OpenPickerAsync(window, qt ? "save_quote" : "save-quote", "Save as", wayland, caseToken);
                await NavigateToFixtureAsync(save, root, caseToken);
                GubbTestElement saveName = save.ByFileName();
                await saveName.ClickAsync(caseToken);
                await save.PressChordAsync(GubbTestChord.ControlA, caseToken);
                await saveName.TypeTextAsync(SavedFileName, caseToken);
                await save.ByButtonLabel("Save").ClickAsync(caseToken);
                await save.WaitForRetirementAsync(caseToken);
                await status.ExpectTextAsync($"Saved Alder & Finch to {savedPath}.", caseToken);
                await total.ExpectTextAsync(SavedTotal, caseToken);

                int amountColumn = (await grid.ReadStateAsync(cancellationToken: caseToken))
                    .Headers.Single(header => header.Header == "Amount").Index;
                GubbTestDataGridState saved = await grid.ReadStateAsync(
                    [new GubbTestDataGridCellAddress(0, 1), new GubbTestDataGridCellAddress(0, amountColumn)], caseToken);
                Require(CellText(saved, 0, 1) == SavedQuantity && CellText(saved, 0, amountColumn) == SavedAmount,
                    "Saving the active quantity editor did not commit seven units and the £87.50 line amount.");

                byte[] savedBytes = await File.ReadAllBytesAsync(savedPath, caseToken);
                using JsonDocument savedQuote = JsonDocument.Parse(savedBytes);
                JsonElement quoteRoot = savedQuote.RootElement;
                JsonElement lines = quoteRoot.GetProperty("lines");
                JsonElement firstLine = lines[0];
                Require(quoteRoot.GetProperty("customerId").GetString() == "customer-001",
                    "Save quote did not write the current customer's ID to the selected temporary file.");
                Require(lines.GetArrayLength() == 9,
                    $"Save quote wrote {lines.GetArrayLength()} lines instead of the nine-line customer draft.");
                Require(firstLine.GetProperty("description").GetString() == "Call-out" &&
                    firstLine.GetProperty("quantity").GetInt32() == 7 &&
                    firstLine.GetProperty("unitPrice").GetDecimal() == 12.50m,
                    "Save quote did not write the edited first line to the selected temporary file.");
                Require((await File.ReadAllBytesAsync(seedPath, caseToken)).AsSpan().SequenceEqual(seedBytes),
                    "Save quote changed the unrelated seed file in the temporary directory.");

                GubbTestElement customer = window.ById("customer");
                GubbTestElement label = window.ById(qt ? "customer_label" : "customer-label");
                await label.ClickAsync(caseToken);
                await customer.ExpectFocusedAsync(caseToken);
                await window.PressAsync(GubbTestKey.Down, caseToken);
                await total.ExpectTextAsync("£62.00", caseToken);
                GubbTestDataGridState secondCustomer = await grid.ReadStateAsync(
                    [new GubbTestDataGridCellAddress(0, 0)], caseToken);
                Require(secondCustomer.RowCount == 2 &&
                    secondCustomer.Cells.Any(cell => cell.Row == 0 && cell.Column == 0 && cell.CommittedText == "Site visit"),
                    "Selecting the second customer did not replace the grid with its draft.");

                await OpenQuoteAsync(SavedFileName);
                await status.ExpectTextAsync($"Opened Alder & Finch from {savedPath}.", caseToken);
                await total.ExpectTextAsync(SavedTotal, caseToken);

                GubbTestDataGridState reopened = await grid.ReadStateAsync(
                [
                    new GubbTestDataGridCellAddress(0, 0),
                    new GubbTestDataGridCellAddress(0, 1),
                    new GubbTestDataGridCellAddress(0, 2),
                    new GubbTestDataGridCellAddress(0, amountColumn),
                    new GubbTestDataGridCellAddress(8, 0),
                    new GubbTestDataGridCellAddress(8, 1),
                    new GubbTestDataGridCellAddress(8, 2)
                ], caseToken);
                Require(reopened.RowCount == 9, "Opening the saved quote did not restore its nine lines.");
                Require(CellText(reopened, 0, 0) == "Call-out" && CellText(reopened, 0, 1) == "7" &&
                    CellText(reopened, 0, 2) == "12.5" && CellText(reopened, 8, 0) == "Frame clips" &&
                    CellText(reopened, 0, amountColumn) == SavedAmount && CellText(reopened, 8, 1) == "3" &&
                    CellText(reopened, 8, 2) == "0.55",
                    "Opening the saved quote did not restore the edited Call-out and final Frame clips rows.");

                // Dirty the destination, then open its saved file from a different customer.
                await grid.ClickAsync(await grid.FindUniqueCellAsync("Description", "Call-out", "Qty", caseToken), caseToken);
                await window.ById(qt ? "remove_line" : "remove-line").ClickAsync(caseToken);
                await total.ExpectTextAsync("£39.95", caseToken);

                const string survey = "morrow.json";
                await File.WriteAllTextAsync(Path.Combine(root, survey),
                    """{"customerId":"customer-003","lines":[{"description":"Survey","quantity":2,"unitPrice":32}]}""", caseToken);
                await OpenQuoteAsync(survey);
                await status.ExpectTextAsync($"Opened Morrow & Co from {Path.Combine(root, survey)}.", caseToken);
                var surveyLine = await grid.ReadStateAsync(
                    [new GubbTestDataGridCellAddress(0, 0), new GubbTestDataGridCellAddress(0, 1)], caseToken);
                Require(surveyLine.RowCount == 1 && CellText(surveyLine, 0, 0) == "Survey" && CellText(surveyLine, 0, 1) == "2",
                    "Opening Morrow & Co did not select its two-unit Survey.");
                await total.ExpectTextAsync("£64.00", caseToken);
                await OpenQuoteAsync(SavedFileName);
                var cancel = await window.ObservePromptActionAsync("cancel", "Cancel", caseToken);
                await cancel.ClickAsync(caseToken);
                await status.ExpectTextAsync("Opening the quote was cancelled; its existing draft remains.", caseToken);
                await total.ExpectTextAsync("£64.00", caseToken);

                await label.ClickAsync(caseToken);
                await window.PressAsync(GubbTestKey.Up, caseToken);
                await window.PressAsync(GubbTestKey.Up, caseToken);
                await total.ExpectTextAsync("£39.95", caseToken);
                await OpenQuoteAsync(SavedFileName);
                var discard = await window.ObservePromptActionAsync("discard", "Discard", caseToken);
                await discard.ClickAsync(caseToken);
                await status.ExpectTextAsync($"Opened Alder & Finch from {savedPath}; its previous draft was discarded.", caseToken);
                await total.ExpectTextAsync("£127.45", caseToken);
                Require((await File.ReadAllBytesAsync(savedPath, caseToken)).AsSpan().SequenceEqual(savedBytes),
                    "Opening or declining to replace the quote changed its saved file.");

                async Task OpenQuoteAsync(string fileName)
                {
                    var open = await OpenPickerAsync(window, qt ? "open_quote" : "open-quote", "Open file", wayland, caseToken);
                    await NavigateToFixtureAsync(open, root, caseToken);
                    await open.FileRow(fileName).ClickAsync(caseToken);
                    await open.ByButtonLabel("Open").ClickAsync(caseToken);
                    await open.WaitForRetirementAsync(caseToken);
                }
            }, options, token);

            if (wayland && receipt.Window is not { Host: "Wayland", Handle: 0 })
                throw new InvalidDataException("The Jobs Desk picker case did not run in an authenticated Wayland window.");
            if (!wayland && receipt.Window is not { Host: "Win32", Handle: not 0 })
                throw new InvalidDataException("The Jobs Desk picker case did not run in an authenticated Win32 window.");

            Require((await File.ReadAllBytesAsync(seedPath, token)).AsSpan().SequenceEqual(seedBytes),
                "The completed Jobs Desk picker journey changed the unrelated seed file.");
            return receipt;
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static Task<GubbTestDialog> OpenPickerAsync(GubbTestWindow window, string openerId,
        string title, bool wayland, CancellationToken token)
    {
        if (wayland)
            return window.ClickAndWaitForDialogAsync(openerId, GubbTestDialogRole.FilePicker, title, token);

        return OpenAfterClickAsync();

        async Task<GubbTestDialog> OpenAfterClickAsync()
        {
            await window.ById(openerId).ClickAsync(token);
            return await window.WaitForDialogAsync(GubbTestDialogRole.FilePicker, title, token);
        }
    }

    private static async Task NavigateToFixtureAsync(GubbTestDialog picker, string directory,
        CancellationToken token)
    {
        GubbTestElement location = picker.ByLocation();
        await location.ClickAsync(token);
        await picker.PressChordAsync(GubbTestChord.ControlA, token);
        await location.TypeTextAsync(directory, token);
        await picker.PressAsync(GubbTestKey.Enter, token);

        GubbTestDialogPartState seed = await picker.FileRow("seed.json").ReadDialogPartStateAsync(token);
        Require(seed.Visible && seed.Enabled,
            "The file picker did not navigate to the owned temporary directory containing seed.json.");
    }

    private static async Task PrepareQuantityForSaveAsync(GubbTestWindow window, GubbTestDataGrid grid,
        CancellationToken token)
    {
        GubbTestDataGridCellLocator cell = await grid.FindUniqueCellAsync("Description", "Call-out", "Qty", token);
        await grid.ClickAsync(cell, token);
        await window.PressAsync(GubbTestKey.Enter, token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        for (int digit = 0; digit < InvalidQuantity.Length; digit++)
            await window.PressAsync(GubbTestKey.Digit7, token);

        await window.PressAsync(GubbTestKey.Enter, token);

        GubbTestDataGridState rejected = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(cell.Row, cell.Column)], token);
        GubbTestDataGridCell rejectedQuantity = rejected.Cells.Single();
        Require(rejected.DraftCell == cell && rejected.DraftText == InvalidQuantity &&
            rejectedQuantity.CommittedText == "2",
            "Committing the out-of-range quantity changed its original value or dismissed the rejected draft.");

        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await window.PressAsync(GubbTestKey.Digit7, token);

        GubbTestDataGridState corrected = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(cell.Row, cell.Column)], token);
        GubbTestDataGridCell correctedQuantity = corrected.Cells.Single();
        Require(corrected.DraftCell == cell && corrected.DraftText == SavedQuantity &&
            correctedQuantity.CommittedText == "2",
            "Correcting the quantity did not leave seven as an active draft for Save to commit.");
    }

    private static string? CellText(GubbTestDataGridState state, int row, int column) =>
        state.Cells.Single(cell => cell.Row == row && cell.Column == column).CommittedText;

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
