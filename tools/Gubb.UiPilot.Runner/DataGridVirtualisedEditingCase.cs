using Gubb.UiPilot;

internal static class DataGridVirtualisedEditingCase
{
    private const string GridId = "data-grid";
    private const string InitialText = "Edit this cell with the keyboard";
    private const string DraftText = "scroll draft";
    private const string OffscreenClickError = "The resolved DataGrid cell is not currently visible and hittable; no native input was sent.";
    private const double LargeGridColumnExtent = 210 + 210 + 600;

    internal static async Task<GubbTestReceipt> RunAsync(string executable, Action<GubbTestReceipt> writeReceipt,
        CancellationToken token, bool wayland = false)
    {
        var options = new GubbTestOptions
        {
            Arguments = ["--data-grid-form", "--large"],
            AllowInitialCaptionClick = !wayland
        };
        GubbTestReceipt walkthrough = await GubbTest.RunAsync(executable,
            (app, cancellation) => ExerciseAsync(app, cancellation, wayland), options, token);
        writeReceipt(walkthrough);
        GubbTestReceipt refusal = await RequireOffscreenClickRefusalAsync(executable, options, token, wayland);
        return refusal;
    }

    private static async Task ExerciseAsync(GubbTestApp app, CancellationToken token, bool wayland)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestDataGrid grid = window.DataGrid(GridId);
        GubbTestDataGridCellLocator draftCell = await grid.FindUniqueCellAsync(
            "Name", "Person 02", "Note", token);

        GubbTestDataGridState initial = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(draftCell.Row, draftCell.Column)], token);
        Require(initial.RowCount == 10_000 && initial.ViewportClipWidth > 0 && initial.ViewportClipHeight > 0 &&
            Cell(initial, draftCell).CommittedText == InitialText,
            "Expected the large fixture's stable Person 02 Note cell and initial committed value.");
        await window.ById("data-grid-status").ExpectTextAsync("CellChanged total 0. Choose a cell to edit.", token);

        await grid.ClickAsync(draftCell, token);
        await DataGridCaseAssertions.RequireSelectedCellAsync(grid, draftCell, InitialText, token, "cell click");
        await window.PressAsync(GubbTestKey.Enter, token);
        await DataGridCaseAssertions.RequireDraftAsync(grid, draftCell, InitialText, InitialText, token, "Enter");
        await BeginAndTypeDraftAsync(grid, draftCell, window, token);
        await window.ById("data-grid-status").ExpectTextAsync("CellChanged total 0. Choose a cell to edit.", token);

        GubbTestDataGridState beforeHorizontalWheel = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(draftCell.Row, draftCell.Column)], token);
        double rangeBefore = HorizontalRange(beforeHorizontalWheel);
        double availableHorizontal = rangeBefore - beforeHorizontalWheel.HorizontalOffset;
        Require(wayland ? availableHorizontal > 0 : availableHorizontal >= 48,
            $"The horizontal wheel cannot move right from the current position; available range={availableHorizontal:R}. " +
            $"Actual X={beforeHorizontalWheel.HorizontalOffset:R}, Y={beforeHorizontalWheel.VerticalOffset:R}; detents=+1. " +
            DescribeHorizontal(beforeHorizontalWheel));

        GubbTestDataGridCellLocator positiveAnchor = await FindVisibleAnchorAsync(grid, beforeHorizontalWheel, token);
        await grid.WheelAsync(positiveAnchor, GubbTestDataGridWheelAxis.Horizontal, 1, token);
        GubbTestDataGridState horizontalMoved = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(draftCell.Row, draftCell.Column)], token);
        if (wayland)
            RequireWaylandHorizontalStep(beforeHorizontalWheel, horizontalMoved, true, "positive detent");
        else
            RequireHorizontalStep(beforeHorizontalWheel, horizontalMoved, 48, 1, "positive detent");

        Require(wayland ? horizontalMoved.HorizontalOffset > beforeHorizontalWheel.HorizontalOffset : horizontalMoved.HorizontalOffset >= 48,
            $"The negative return detent cannot return within the horizontal range; available range={HorizontalRange(horizontalMoved):R}. " +
            $"Actual X={horizontalMoved.HorizontalOffset:R}, Y={horizontalMoved.VerticalOffset:R}; detents=-1. " +
            DescribeHorizontal(horizontalMoved));
        GubbTestDataGridCellLocator negativeAnchor = await FindVisibleAnchorAsync(grid, horizontalMoved, token);
        await grid.WheelAsync(negativeAnchor, GubbTestDataGridWheelAxis.Horizontal, -1, token);
        GubbTestDataGridState horizontalReturned = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(draftCell.Row, draftCell.Column)], token);
        if (wayland)
            RequireWaylandHorizontalStep(horizontalMoved, horizontalReturned, false, "negative return detent");
        else
            RequireHorizontalStep(horizontalMoved, horizontalReturned, -48, -1, "negative return detent");
        Require(horizontalReturned.HorizontalOffset == beforeHorizontalWheel.HorizontalOffset &&
            horizontalReturned.VerticalOffset == beforeHorizontalWheel.VerticalOffset,
            $"The horizontal detent round trip did not restore its starting coordinates; signed detents=+1 then -1. " +
            $"before={DescribeHorizontal(beforeHorizontalWheel)}; moved={DescribeHorizontal(horizontalMoved)}; " +
            $"returned={DescribeHorizontal(horizontalReturned)}.");
        GubbTestDataGridState horizontalRestored = await RequireActiveDraftSurvivesResizeAsync(
            window, grid, draftCell, horizontalReturned, token);

        GubbTestDataGridState parked = await ScrollUntilCellHiddenAsync(grid, draftCell, horizontalRestored,
            wayland, token);
        GubbTestDataGridCell parkedCell = Cell(parked, draftCell);
        Require(parked.VerticalOffset > initial.VerticalOffset && parked.DraftCell == draftCell &&
            parked.SelectedCell == draftCell && parked.DraftText == DraftText && parked.DraftEditorFocused &&
            !parked.DraftParked && !parkedCell.Visible && parkedCell.Geometry is null &&
            parked.ViewportClipWidth == horizontalRestored.ViewportClipWidth &&
            parked.ViewportClipHeight == horizontalRestored.ViewportClipHeight &&
            parkedCell.CommittedText == InitialText,
            "Scrolling away did not retain the exact offscreen draft and unchanged committed value with no cell geometry.");
        await window.ById("data-grid-status").ExpectTextAsync("CellChanged total 0. Choose a cell to edit.", token);

        GubbTestDataGridState returned = await ScrollBackToOffsetAsync(grid, draftCell, parked,
            initial.VerticalOffset, wayland, token);
        GubbTestDataGridCell returnedCell = Cell(returned, draftCell);
        Require(returned.DraftCell == draftCell && returned.SelectedCell == draftCell &&
            returned.DraftText == DraftText && returned.DraftEditorFocused && !returned.DraftParked && returnedCell.Visible &&
            returnedCell.Geometry is { Width: > 0, Height: > 0, ClipWidth: > 0, ClipHeight: > 0 } &&
            returnedCell.CommittedText == InitialText,
            "Scrolling back did not reattach the same logical draft with its original committed value.");

        await window.PressAsync(GubbTestKey.Enter, token);
        GubbTestDataGridState committed = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(draftCell.Row, draftCell.Column)], token);
        Require(committed.RowCount == 10_000 && committed.DraftCell is null && committed.DraftText is null &&
            Cell(committed, draftCell).RowIdentity == draftCell.RowIdentity &&
            Cell(committed, draftCell).CommittedText == DraftText,
            "The returned draft did not commit once to its original logical row.");
        await window.ById("data-grid-status").ExpectTextAsync(
            "CellChanged total 1. Changed row 2 (Person 02), Note.", token);
        await window.ById("data-grid-selection-status").ExpectTextAsync(
            "After action: pending edit no. Selected row 2 (Person 02), Note. Committed text 'scroll draft'.", token);
    }

    private static async Task<GubbTestDataGridState> RequireActiveDraftSurvivesResizeAsync(
        GubbTestWindow window, GubbTestDataGrid grid, GubbTestDataGridCellLocator draftCell,
        GubbTestDataGridState beforeResize, CancellationToken token)
    {
        Require(beforeResize.DraftCell == draftCell && beforeResize.DraftText == DraftText &&
            beforeResize.DraftEditorFocused && beforeResize.SelectedEditorFocused &&
            Cell(beforeResize, draftCell).CommittedText == InitialText,
            "The active draft was not ready for the window-resize check.");
        await window.PressChordAsync(GubbTestChord.ShiftHome, token);

        GubbTestWindowGeometry originalGeometry = await window.ReadGeometryAsync(token);
        double narrowWidth = Math.Max(500, originalGeometry.ContentWidth - 80);
        GubbTestWindowGeometry narrowedGeometry = await window.ResizeRightEdgeAsync(narrowWidth, token);
        GubbTestDataGridState narrowed = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(draftCell.Row, draftCell.Column)], token);
        Require(narrowedGeometry.ContentWidth < originalGeometry.ContentWidth - 1 &&
            narrowed.ViewportClipWidth < beforeResize.ViewportClipWidth - 20 &&
            narrowed.DraftCell == draftCell && narrowed.SelectedCell == draftCell &&
            narrowed.DraftText == DraftText && narrowed.DraftEditorFocused && narrowed.SelectedEditorFocused &&
            !narrowed.DraftParked && Cell(narrowed, draftCell).CommittedText == InitialText,
            $"Narrowing the window did not change the DataGrid viewport while retaining the active selected draft: " +
            $"window={originalGeometry.ContentWidth:R}->{narrowedGeometry.ContentWidth:R}, " +
            $"viewport={beforeResize.ViewportClipWidth:R}->{narrowed.ViewportClipWidth:R}, draft={narrowed.DraftText}, " +
            $"focused={narrowed.DraftEditorFocused}/{narrowed.SelectedEditorFocused}.");

        await grid.TypeLatinKeysAsync(draftCell, "ab", token);
        GubbTestDataGridState selectionReplaced = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(draftCell.Row, draftCell.Column)], token);
        Require(selectionReplaced.DraftText == "ab" && selectionReplaced.DraftCell == draftCell &&
            selectionReplaced.DraftEditorFocused && Cell(selectionReplaced, draftCell).CommittedText == InitialText,
            "Typing after resize did not replace the pre-resize selected draft with the new text exactly once.");

        await window.PressAsync(GubbTestKey.Left, token);
        await grid.TypeLatinKeysAsync(draftCell, "x", token);
        GubbTestDataGridState caretInserted = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(draftCell.Row, draftCell.Column)], token);
        const string caretText = "axb";
        Require(caretInserted.DraftText == caretText && caretInserted.DraftCell == draftCell &&
            caretInserted.DraftEditorFocused && Cell(caretInserted, draftCell).CommittedText == InitialText,
            $"The draft caret did not remain at the expected position after resize: observed '{caretInserted.DraftText}'.");

        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await grid.TypeLatinKeysAsync(draftCell, DraftText, token);
        await DataGridCaseAssertions.RequireDraftAsync(
            grid, draftCell, DraftText, InitialText, token, "restoring the draft after resize selection and caret checks");

        GubbTestWindowGeometry restoredGeometry = await window.ResizeRightEdgeAsync(originalGeometry.ContentWidth, token);
        GubbTestDataGridState restored = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(draftCell.Row, draftCell.Column)], token);
        Require(Math.Abs(restoredGeometry.ContentWidth - originalGeometry.ContentWidth) <= 1 &&
            Math.Abs(restored.ViewportClipWidth - beforeResize.ViewportClipWidth) <= 1 &&
            restored.DraftCell == draftCell && restored.SelectedCell == draftCell &&
            restored.DraftText == DraftText && restored.DraftEditorFocused && restored.SelectedEditorFocused &&
            Cell(restored, draftCell).CommittedText == InitialText,
            $"Restoring the window did not restore the original DataGrid viewport and draft: " +
            $"window={restoredGeometry.ContentWidth:R}/{originalGeometry.ContentWidth:R}, " +
            $"viewport={restored.ViewportClipWidth:R}/{beforeResize.ViewportClipWidth:R}.");
        return restored;
    }

    private static async Task<GubbTestReceipt> RequireOffscreenClickRefusalAsync(string executable,
        GubbTestOptions options, CancellationToken token, bool wayland)
    {
        string marker = Guid.NewGuid().ToString("N");
        string? reachedFinalRefusal = null;
        try
        {
            _ = await GubbTest.RunAsync(executable, async (app, cancellation) =>
            {
                GubbTestWindow window = app.MainWindow;
                GubbTestDataGrid grid = window.DataGrid(GridId);
                GubbTestDataGridCellLocator cell = await grid.FindUniqueCellAsync(
                    "Name", "Person 02", "Note", cancellation);
                await grid.ClickAsync(cell, cancellation);
                await DataGridCaseAssertions.RequireSelectedCellAsync(grid, cell, InitialText, cancellation, "cell click");
                await window.PressAsync(GubbTestKey.Enter, cancellation);
                await DataGridCaseAssertions.RequireDraftAsync(grid, cell, InitialText, InitialText,
                    cancellation, "Enter");
                await window.ById("data-grid-status").ExpectTextAsync(
                    "CellChanged total 0. Choose a cell to edit.", cancellation);
                GubbTestDataGridState beforeWheel = await grid.ReadStateAsync(
                    [new GubbTestDataGridCellAddress(cell.Row, cell.Column)], cancellation);
                Require(beforeWheel.DraftCell == cell && beforeWheel.DraftEditorFocused && !beforeWheel.DraftParked &&
                    Cell(beforeWheel, cell) is { Visible: true, Geometry: not null, CommittedText: InitialText },
                    "The terminal click case did not retain its exact visible draft before scrolling.");
                GubbTestDataGridState parked = await ScrollUntilCellHiddenAsync(grid, cell, beforeWheel,
                    wayland, cancellation);
                Require(parked.DraftCell == cell && parked.DraftEditorFocused && !parked.DraftParked &&
                    Cell(parked, cell) is { Visible: false, Geometry: null, CommittedText: InitialText },
                    "The terminal click case did not park the exact original cell before clicking it.");

                reachedFinalRefusal = marker;
                await grid.ClickAsync(cell, cancellation);
            }, options, token);
            throw new InvalidOperationException("Clicking the offscreen DataGrid cell unexpectedly succeeded.");
        }
        catch (Exception error) when (GubbTest.GetReceipt(error) is { } receipt)
        {
            GubbTestStep? step = receipt.Steps.LastOrDefault();
            if (reachedFinalRefusal != marker || receipt.Outcome != "failed" || receipt.Phase != "script" ||
                receipt.Error != OffscreenClickError || error.Message != OffscreenClickError ||
                step is not { Action: "click DataGrid cell", Locator: GridId, Phase: "locate click target",
                    Status: "ok", Error: OffscreenClickError, AttemptedInputEvents: 0, InsertedInputEvents: 0 } ||
                !receipt.CloseRequested || receipt.ForcedTermination || receipt.ChildExitCode != 0 ||
                receipt.CleanupErrors.Count != 0)
                throw;
            return receipt;
        }
    }

    private static async Task<GubbTestDataGridCellLocator> FindVisibleAnchorAsync(GubbTestDataGrid grid,
        GubbTestDataGridState state, CancellationToken token)
    {
        Require(state.RowCount > 0, "The large DataGrid fixture has no rows for a wheel anchor.");
        int first = Math.Max(0, (int)Math.Floor(state.VerticalOffset / 32));
        int firstFullyVisible = Math.Min(state.RowCount - 1, first + 1);
        int nextAdjacent = Math.Min(state.RowCount - 1, firstFullyVisible + 1);
        int[] candidateRows = firstFullyVisible == nextAdjacent
            ? [firstFullyVisible]
            : [firstFullyVisible, nextAdjacent];
        string[] expectedHeaders = ["Name", "Department", "Note"];
        Require(state.Headers.Select(header => header.Header).SequenceEqual(expectedHeaders),
            "The large DataGrid fixture no longer has its expected three columns.");
        GubbTestDataGridCellAddress[] addresses = candidateRows
            .SelectMany(row => state.Headers.Select(header => new GubbTestDataGridCellAddress(row, header.Index)))
            .ToArray();
        GubbTestDataGridState observed = await grid.ReadStateAsync(addresses, token);
        GubbTestDataGridCell? anchor = observed.Cells.OrderBy(cell => cell.Row).ThenBy(cell => cell.Column).FirstOrDefault(cell =>
            cell.Visible && cell.Geometry is { Width: > 0, Height: > 0, HitX: not null, HitY: not null } &&
            (observed.DraftCell is not { } draft || draft.Row != cell.Row || draft.Column != cell.Column));
        if (anchor is null)
        {
            string draftAddress = observed.DraftCell is { } draft ? $"({draft.Row},{draft.Column})" : "none";
            string candidates = string.Join(", ", observed.Cells.OrderBy(cell => cell.Row).ThenBy(cell => cell.Column)
                .Select(cell => $"({cell.Row},{cell.Column}) visible={cell.Visible} " +
                    $"hasHit={cell.Geometry is { HitX: not null, HitY: not null }}"));
            throw new InvalidOperationException($"Could not resolve a fresh visible committed non-editor DataGrid cell for a wheel action " +
                $"(offsets={observed.HorizontalOffset:R},{observed.VerticalOffset:R}; draft={draftAddress}; " +
                $"candidates=[{candidates}]).");
        }
        return new GubbTestDataGridCellLocator(GridId, observed.SessionIdentity, observed.WindowId,
            observed.GridIdentity, observed.GridAttachment, observed.RowGeneration, anchor.RowIdentity,
            anchor.Row, anchor.Column, anchor.Header);
    }

    private static async Task<GubbTestDataGridState> ScrollUntilCellHiddenAsync(GubbTestDataGrid grid,
        GubbTestDataGridCellLocator target, GubbTestDataGridState state, bool wayland, CancellationToken token)
    {
        int maximumWheelActions = wayland ? 64 : 1;
        for (int action = 0; action < maximumWheelActions; action++)
        {
            if (!Cell(state, target).Visible) return state;

            GubbTestDataGridCellLocator anchor = await FindVisibleAnchorAsync(grid, state, token);
            double previousOffset = state.VerticalOffset;
            await grid.WheelAsync(anchor, GubbTestDataGridWheelAxis.Vertical, -8, token);
            state = await grid.ReadStateAsync(
                [new GubbTestDataGridCellAddress(target.Row, target.Column)], token);
            if (wayland && state.VerticalOffset <= previousOffset)
                throw new InvalidOperationException("The visible Wayland DataGrid wheel anchor did not move the viewport down.");
        }

        if (Cell(state, target).Visible)
            throw new InvalidOperationException("The DataGrid draft cell did not become hidden within the bounded wheel actions.");
        return state;
    }

    private static async Task<GubbTestDataGridState> ScrollBackToOffsetAsync(GubbTestDataGrid grid,
        GubbTestDataGridCellLocator target, GubbTestDataGridState state, double targetOffset, bool wayland,
        CancellationToken token)
    {
        int maximumWheelActions = wayland ? 64 : 1;
        for (int action = 0; action < maximumWheelActions; action++)
        {
            if (state.VerticalOffset == targetOffset) return state;

            GubbTestDataGridCellLocator anchor = await FindVisibleAnchorAsync(grid, state, token);
            double previousOffset = state.VerticalOffset;
            await grid.WheelAsync(anchor, GubbTestDataGridWheelAxis.Vertical, 8, token);
            state = await grid.ReadStateAsync(
                [new GubbTestDataGridCellAddress(target.Row, target.Column)], token);
            if (wayland && state.VerticalOffset >= previousOffset)
                throw new InvalidOperationException("The visible Wayland DataGrid wheel anchor did not move the viewport up.");
        }

        if (wayland && state.VerticalOffset != targetOffset)
            throw new InvalidOperationException($"The DataGrid viewport did not return to its original vertical offset {targetOffset:R}.");
        return state;
    }

    private static async Task BeginAndTypeDraftAsync(GubbTestDataGrid grid, GubbTestDataGridCellLocator cell,
        GubbTestWindow window, CancellationToken token)
    {
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await grid.TypeLatinKeysAsync(cell, DraftText, token);
        await DataGridCaseAssertions.RequireDraftAsync(grid, cell, DraftText, InitialText,
            token, "Ctrl+A and typing draft text");
    }

    private static GubbTestDataGridCell Cell(GubbTestDataGridState state, GubbTestDataGridCellLocator locator) =>
        state.Cells.Single(cell => cell.Row == locator.Row && cell.Column == locator.Column &&
            cell.RowIdentity == locator.RowIdentity);

    private static double HorizontalRange(GubbTestDataGridState state) =>
        Math.Max(0, LargeGridColumnExtent - state.ViewportClipWidth);

    private static void RequireHorizontalStep(GubbTestDataGridState before, GubbTestDataGridState after,
        double expectedDelta, int detents, string phase)
    {
        double delta = after.HorizontalOffset - before.HorizontalOffset;
        if (delta != expectedDelta || after.VerticalOffset != before.VerticalOffset)
            throw new InvalidOperationException(
                $"The {phase} ({detents:+#;-#;0} detent) moved by X={delta:R}, Y={after.VerticalOffset - before.VerticalOffset:R}; " +
                $"expected X={expectedDelta:R}, Y=0. before={DescribeHorizontal(before)}; after={DescribeHorizontal(after)}.");
    }

    private static void RequireWaylandHorizontalStep(GubbTestDataGridState before, GubbTestDataGridState after,
        bool positive, string phase)
    {
        double delta = after.HorizontalOffset - before.HorizontalOffset;
        if ((positive ? delta <= 0 : delta >= 0) || after.VerticalOffset != before.VerticalOffset)
            throw new InvalidOperationException(
                $"The Wayland {phase} moved by X={delta:R}, Y={after.VerticalOffset - before.VerticalOffset:R}; " +
                $"expected a {(positive ? "positive" : "negative")} horizontal change and no vertical movement. " +
                $"before={DescribeHorizontal(before)}; after={DescribeHorizontal(after)}.");
    }

    private static string DescribeHorizontal(GubbTestDataGridState? state) => state is null
        ? "unobserved"
        : $"X={state.HorizontalOffset:R}, Y={state.VerticalOffset:R}, range=0..{HorizontalRange(state):R}, " +
          $"clip={state.ViewportClipWidth:R}x{state.ViewportClipHeight:R}";

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
