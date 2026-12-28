using Gubb.UiPilot;

internal static class CollectionsAcceptanceCase
{
    internal static Task RunAsync(GubbTestApp app, CancellationToken token) =>
        RunCoreAsync(app, token, keyboardOnly: false);

    internal static Task RunKeyboardAsync(GubbTestApp app, CancellationToken token) =>
        RunCoreAsync(app, token, keyboardOnly: true);

    private static async Task RunCoreAsync(GubbTestApp app, CancellationToken token, bool keyboardOnly)
    {
        GubbTestWindow window = app.MainWindow;
        Console.WriteLine("INFO This acceptance case does not exercise ListView divider dragging.");

        await StepAsync("TreeView append/order/expansion/selection", async () =>
        {
            GubbTestElement tree = window.ById("acceptance-tree");
            await window.ById("append-tree-child").ClickAsync(token);
            await window.ById("tree-readout").ExpectTextAsync("Tree order: Child A, Child B; expanded: True", token);
            await window.ById("tree-child-a").ClickAsync(token);
            await window.PressAsync(GubbTestKey.Down, token);
            await window.ById("tree-child-b").ExpectFocusedAsync(token);
            await window.ById("tree-readout").ExpectTextAsync("Tree selected: Child B", token);

            await window.PressAsync(GubbTestKey.Left, token);
            await window.ById("tree-readout").ExpectTextAsync("Tree selected: Branch", token);

            await window.PressAsync(GubbTestKey.Left, token);
            await window.ById("tree-readout").ExpectTextAsync("Tree selected: Branch", token);
            await RequireHiddenRowAsync(window, "tree-child-b", token);

            await window.PressAsync(GubbTestKey.Right, token);
            await RequireVisibleRowAsync(window, "tree-child-a", token);
            await window.PressAsync(GubbTestKey.Right, token);
            await window.ById("tree-child-a").ExpectFocusedAsync(token);
            await window.ById("tree-readout").ExpectTextAsync("Tree selected: Child A", token);

            await window.PressAsync(GubbTestKey.F2, token);
            GubbTestTarget editor = await GetTreeEditorAsync(window, "Child A", token);
            await editor.ExpectFocusedAsync(token);
            await window.PressChordAsync(GubbTestChord.ControlA, token);
            await editor.TypeTextAsync("Oak", token);
            await TypedTextBoxObservation.RequireAsync(editor, "Oak", token);
            await window.PressAsync(GubbTestKey.Enter, token);
            await window.ById("tree-readout").ExpectTextAsync("Tree renamed: Child A → Oak", token);
            await RequireTreeCaptionAsync(window, "Oak", token);

            await window.ById("tree-child-a").ExpectFocusedAsync(token);
            await window.PressAsync(GubbTestKey.F2, token);
            editor = await GetTreeEditorAsync(window, "Oak", token);
            await editor.ExpectFocusedAsync(token);
            await window.PressChordAsync(GubbTestChord.ControlA, token);
            await editor.TypeTextAsync("Discarded draft", token);
            await TypedTextBoxObservation.RequireAsync(editor, "Discarded draft", token);
            await window.PressAsync(GubbTestKey.Escape, token);
            await window.ById("tree-readout").ExpectTextAsync("Tree renamed: Child A → Oak", token);
            await RequireTreeCaptionAsync(window, "Oak", token);
            await window.ById("tree-child-a").ExpectFocusedAsync(token);
        });

        if (keyboardOnly)
        {
            await StepAsync("ListBox arrow selection", async () =>
            {
                await window.ById("acceptance-listbox-row-01").ClickAsync(token);
                await RunListBoxArrowSelectionAsync(window, token);
            });
            return;
        }

        await StepAsync("StatusBar changed/equal/clear/reuse", async () =>
        {
            GubbTestElement status = window.ById("status-readout");
            await window.ById("status-panel-0").ExpectTextAsync("Ready", token);
            await window.ById("status-panel-1").ExpectTextAsync("Line 1", token);
            await window.ById("status-panel-2").ExpectTextAsync("Three-panel stretch", token);
            await window.ById("change-status").ClickAsync(token);
            await window.ById("status-panel-0").ExpectTextAsync("Saved", token);
            await window.ById("status-panel-1").ExpectTextAsync("Line 2", token);
            await window.ById("status-panel-2").ExpectTextAsync("Updated", token);
            await window.ById("change-status").ClickAsync(token);
            await window.ById("status-panel-0").ExpectTextAsync("Saved", token);
            await window.ById("status-panel-1").ExpectTextAsync("Line 2", token);
            await window.ById("status-panel-2").ExpectTextAsync("Updated", token);
            await window.ById("clear-status").ClickAsync(token);
            await window.ById("status-panel-0").ExpectTextAsync("", token);
            await window.ById("status-panel-1").ExpectTextAsync("", token);
            await window.ById("status-panel-2").ExpectTextAsync("", token);
            await window.ById("reuse-status").ClickAsync(token);
            await status.ExpectTextAsync("Status: Ready | Line 1 | Three-panel stretch", token);
            await window.ById("status-panel-0").ExpectTextAsync("Ready", token);
        });

        await StepAsync("authored ListBox initial selection", async () =>
        {
            await window.ById("listbox-readout").ExpectTextAsync("ListBox selected: Entry 01", token);
            await RequireVisibleRowAsync(window, "acceptance-listbox-row-01", token);
        });

        await StepAsync("ListBox native navigation/reveal/append", async () =>
        {
            await window.ById("acceptance-listbox-row-01").ClickAsync(token);

            GubbTestElementObservation beforeWheel = await window.ById("acceptance-listbox-row-03").ObserveForCaseAsync(token);
            await window.ById("acceptance-listbox-row-03").WheelAsync(GubbTestWheelAxis.Vertical, -1, token);
            GubbTestElementObservation afterWheel = await window.ById("acceptance-listbox-row-03").ObserveForCaseAsync(token);
            RequireWheelMovedDown(beforeWheel, afterWheel);
            Console.WriteLine($"INFO ListBox wheel row top moved from {beforeWheel.Top:0.##} to {afterWheel.Top:0.##} logical pixels.");
            await RunListBoxArrowSelectionAsync(window, token);
            for (int i = 0; i < 20; i++) await window.PressAsync(GubbTestKey.Down, token);
            await window.ById("listbox-readout").ExpectTextAsync("ListBox selected: Entry 18", token);
            await RequireVisibleRowAsync(window, "acceptance-listbox-row-18", token);
            await window.ById("append-listbox-item").ClickAsync(token);
            await window.ById("listbox-readout").ExpectTextAsync("ListBox appended once: 19 rows", token);
        });

        await StepAsync("ListBox selected rename", async () =>
        {
            await window.ById("rename-listbox-item").ClickAsync(token);
            await window.ById("listbox-readout").ExpectTextAsync("ListBox renamed: Selected row renamed", token);
            await RequireVisibleRowAsync(window, "acceptance-listbox-row-18", token);
        });

        await StepAsync("ListView native selection/reveal and cell edit", async () =>
        {
            await window.ById("acceptance-listview-row-01").ClickAsync(token);
            await window.ById("listview-readout").ExpectTextAsync("ListView selected: Row 01", token);
            for (int row = 2; row <= 18; row++)
            {
                await window.PressAsync(GubbTestKey.Down, token);
                await window.ById("listview-readout").ExpectTextAsync($"ListView selected: Row {row:00}", token);
            }
            await RequireVisibleRowAsync(window, "acceptance-listview-row-18", token);
            await window.ById("acceptance-listview-row-18").ExpectFocusedAsync(token);
            await window.ById("rename-listview-item").ClickAsync(token);
            await window.ById("listview-readout").ExpectTextAsync("ListView renamed: Selected row renamed", token);
            await RequireVisibleRowAsync(window, "acceptance-listview-row-18", token);
        });

        await StepAsync("DataGrid checkbox and fixed-choice keyboard edit", async () =>
        {
            GubbTestDataGrid grid = window.DataGrid("acceptance-grid");
            GubbTestDataGridCellLocator enabled = await grid.FindUniqueCellAsync("Name", "Ada", "Enabled", token);
            GubbTestDataGridCellLocator status = await grid.FindUniqueCellAsync("Name", "Ada", "Status", token);

            await grid.ClickAsync(enabled, token);
            await window.PressAsync(GubbTestKey.Enter, token);
            await window.PressAsync(GubbTestKey.Space, token);
            await DataGridCaseAssertions.RequireDraftAsync(grid, enabled, "true", "false", token,
                "Space checkbox draft");

            await window.PressAsync(GubbTestKey.Enter, token);
            await DataGridCaseAssertions.RequireSelectedCellAsync(grid, enabled, "true", token,
                "Enter checkbox commit");

            await window.PressAsync(GubbTestKey.Right, token);
            await DataGridCaseAssertions.RequireSelectedCellAsync(grid, status, "New", token,
                "Right from the committed checkbox");
            await window.PressAsync(GubbTestKey.Enter, token);
            await DataGridCaseAssertions.RequireDraftAsync(grid, status, "New", "New", token,
                "fixed-choice editor starts with committed text");

            await grid.OpenChoicePopupAsync(status, token);
            await grid.PressChoicePopupKeyAsync(status, GubbTestKey.Down, token);
            await grid.PressChoicePopupKeyAsync(status, GubbTestKey.Escape, token);
            await DataGridCaseAssertions.RequireDraftAsync(grid, status, "New", "New", token,
                "popup Escape retains the focused choice draft");

            await window.PressAsync(GubbTestKey.Escape, token);
            await DataGridCaseAssertions.RequireSelectedCellAsync(grid, status, "New", token,
                "second Escape cancels the choice draft without committing its tentative highlight");

            await grid.ClickAsync(status, token);
            await window.PressAsync(GubbTestKey.Enter, token);
            await window.PressAsync(GubbTestKey.Down, token);
            await DataGridCaseAssertions.RequireDraftAsync(grid, status, "Sent", "New", token,
                "closed fixed-choice Down draft after popup cancellation");

            await window.PressAsync(GubbTestKey.Tab, token);
            await window.ById("append-tree-child").ExpectFocusedAsync(token);
            GubbTestDataGridState afterTab = await grid.ReadStateAsync(
                [new GubbTestDataGridCellAddress(status.Row, status.Column)], token);
            GubbTestDataGridCell choice = afterTab.Cells.Single(cell =>
                cell.Row == status.Row && cell.Column == status.Column && cell.RowIdentity == status.RowIdentity);
            Require(afterTab.DraftCell is null && afterTab.DraftText is null &&
                !afterTab.SelectedEditorFocused && choice.CommittedText == "Sent",
                $"Tab did not commit Status and leave the grid for the next control: state={afterTab}; " +
                $"committed={choice.CommittedText}.");
        });

        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        static async Task RunListBoxArrowSelectionAsync(GubbTestWindow window, CancellationToken token)
        {
            await window.ById("listbox-readout").ExpectTextAsync("ListBox selected: Entry 01", token);
            await window.PressAsync(GubbTestKey.Down, token);
            await window.ById("listbox-readout").ExpectTextAsync("ListBox selected: Entry 02", token);
            await window.ById("acceptance-listbox-row-02").ExpectFocusedAsync(token);
            await RequireVisibleRowAsync(window, "acceptance-listbox-row-02", token);

            await window.PressAsync(GubbTestKey.Home, token);
            await window.ById("listbox-readout").ExpectTextAsync("ListBox selected: Entry 01", token);
        }

        static async Task StepAsync(string label, Func<Task> body)
        {
            try
            {
                await body();
                Console.WriteLine($"PASS {label}");
            }
            catch (Exception error)
            {
                throw new InvalidOperationException($"{label} failed: {error.Message}", error);
            }
        }

        static async Task RequireVisibleRowAsync(GubbTestWindow window, string id, CancellationToken token)
        {
            GubbTestElementObservation observed = await window.ById(id).ObserveForCaseAsync(token);
            if (!observed.Visible || observed.Left is null || observed.Top is null ||
                observed.Width is not > 0 || observed.Height is not > 0)
                throw new InvalidOperationException($"Expected row '{id}' to have visible non-empty live bounds; observed {observed}.");
        }

        static async Task RequireHiddenRowAsync(GubbTestWindow window, string id, CancellationToken token)
        {
            GubbTestElementObservation observed = await window.ById(id).ObserveForCaseAsync(token);
            if (observed.Visible)
                throw new InvalidOperationException($"Expected row '{id}' to be hidden; observed {observed}.");
        }

        static async Task<GubbTestTarget> GetTreeEditorAsync(
            GubbTestWindow window, string expectedText, CancellationToken token)
        {
            IReadOnlyList<GubbTestInspectionElement> tree = await window.InspectAsync("acceptance-tree", token);
            GubbTestInspectionElement[] editors = tree
                .Where(element => element.Visible && element.Enabled && element.Kind == "TextBox")
                .ToArray();
            if (editors.Length != 1)
                throw new InvalidOperationException($"Expected one visible enabled TreeView edit TextBox; found {editors.Length}.");

            GubbTestTarget editor = window.Target(editors[0]);
            GubbTestTextState state = await editor.ReadTextStateAsync(token);
            if (state.Text != expectedText)
                throw new InvalidOperationException($"The TreeView edit TextBox should begin with '{expectedText}'; observed '{state.Text}'.");

            return editor;
        }

        static async Task RequireTreeCaptionAsync(GubbTestWindow window, string expected, CancellationToken token)
        {
            GubbTestInspectionElement caption = (await window.InspectAsync("tree-child-a", token))
                .Single(element => element.Id == "tree-child-a");
            if (!caption.Visible || caption.CaptionStatus != GubbTestCaptionStatus.Exact || caption.Caption != expected)
                throw new InvalidOperationException($"Expected visible TreeView caption '{expected}', observed {caption}.");
        }

        static void RequireWheelMovedDown(GubbTestElementObservation before, GubbTestElementObservation after)
        {
            if (before.Top is not { } beforeTop || after.Top is not { } afterTop || afterTop >= beforeTop)
                throw new InvalidOperationException($"A downward wheel action did not move the ListBox content up: before={before}; after={after}.");
        }
    }
}
