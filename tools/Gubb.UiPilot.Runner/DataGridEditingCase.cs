using Gubb.UiPilot;

internal static class DataGridEditingCase
{
    private const string GridId = "data-grid";
    private const string InitialText = "Edit this cell with the keyboard";
    private const string AcceptedText = "updated note";
    private const string CorrectedText = "correct note";
    private const string TabCorrectedText = "tab corrected";
    private const string CancelledText = "cancel note";
    private const string RejectionStatus = "CellChanged +0. Rejected Note 'reject'.";
    private const string InitialEventStatus = "CellChanged +0. Choose a cell to edit.";

    internal static async Task RunDoubleClickAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestDataGrid grid = window.DataGrid(GridId);

        // The state read waits for the first layout. The exact cell lookup requires it.
        await grid.ReadStateAsync(cancellationToken: token);
        GubbTestDataGridCellLocator cell = await grid.FindUniqueCellAsync("Name", "Person 02", "Note", token);
        var address = new GubbTestDataGridCellAddress(cell.Row, cell.Column);
        GubbTestDataGridState initial = await grid.ReadStateAsync([address], token);
        GubbTestDataGridCell initialCell = ReadCell(initial, cell.Row, cell.Column);
        Require(initialCell.CommittedText == InitialText && initial.SelectedCell is null && initial.DraftCell is null &&
            initial.DraftText is null && !initial.SelectedEditorFocused && !initial.DraftEditorFocused,
            "Expected the fresh Person 02 Note cell to be unselected, without a draft, and retain its committed text.");
        await window.ById("data-grid-status").ExpectTextAsync(InitialEventStatus, token);

        await grid.DoubleClickAsync(cell, token);
        GubbTestDataGridState editing = await grid.ReadStateAsync([address], token);
        GubbTestDataGridCell editingCell = ReadCell(editing, cell.Row, cell.Column);
        Require(editing.SelectedCell == cell && editing.DraftCell == cell && editing.DraftText == InitialText &&
            editing.SelectedEditorFocused && editing.DraftEditorFocused && !editing.DraftParked && editingCell.Focused,
            "A double-click did not open one focused editor for the exact Person 02 Note cell with its original draft.");
        Require(editingCell.CommittedText == InitialText,
            "Opening the editor by double-click changed the committed Note.");
        await window.ById("data-grid-status").ExpectTextAsync(InitialEventStatus, token);

        await grid.TypeLatinKeysAsync(cell, CancelledText, token);
        await window.PressAsync(GubbTestKey.Escape, token);
        GubbTestDataGridState cancelled = await grid.ReadStateAsync([address], token);
        GubbTestDataGridCell cancelledCell = ReadCell(cancelled, cell.Row, cell.Column);
        Require(cancelled.SelectedCell == cell && cancelled.DraftCell is null && cancelled.DraftText is null &&
            !cancelled.DraftEditorFocused && !cancelled.DraftParked && cancelledCell.CommittedText == InitialText,
            "Escape after the double-click editor changed the committed Note or left a pending draft.");
        await window.ById("data-grid-status").ExpectTextAsync(InitialEventStatus, token);
        await window.CloseAsync(token);
    }

    internal static async Task RunAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestDataGrid grid = window.DataGrid(GridId);
        await grid.ReadStateAsync(cancellationToken: token);
        GubbTestDataGridCellLocator cell = await grid.FindUniqueCellAsync("Name", "Person 02", "Note", token);
        GubbTestDataGridState initial = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(cell.Row, cell.Column)], token);
        GubbTestDataGridCell initialCell = ReadCell(initial, cell.Row, cell.Column);
        Require(initialCell.CommittedText == InitialText, $"Expected the initial Note to be '{InitialText}'.");

        await grid.ClickAsync(cell, token);
        await DataGridCaseAssertions.RequireSelectedCellAsync(grid, cell, InitialText, token, "cell click");
        await window.PressAsync(GubbTestKey.Enter, token);
        await DataGridCaseAssertions.RequireDraftAsync(grid, cell, InitialText, InitialText, token, "Enter");
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await DataGridCaseAssertions.RequireDraftAsync(grid, cell, InitialText, InitialText, token, "Ctrl+A");
        await grid.TypeLatinKeysAsync(cell, AcceptedText, token);
        await DataGridCaseAssertions.RequireDraftAsync(grid, cell, AcceptedText, InitialText, token, "typing accepted text");
        await window.PressAsync(GubbTestKey.Enter, token);
        await RequireCommittedAsync(grid, cell, AcceptedText, token);
        await window.ById("data-grid-status").ExpectTextAsync("CellChanged +1. Changed row 2 (Person 02), Note.", token);

        await window.PressAsync(GubbTestKey.Enter, token);
        await DataGridCaseAssertions.RequireDraftAsync(grid, cell, AcceptedText, AcceptedText, token, "second Enter");
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await grid.TypeLatinKeysAsync(cell, "reject", token);
        await window.PressAsync(GubbTestKey.Enter, token);
        GubbTestDataGridState rejected = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(cell.Row, cell.Column)], token);
        RequireDraft(rejected, cell, "reject");
        Require(ReadCell(rejected, cell.Row, cell.Column).CommittedText == AcceptedText,
            "Rejected text changed the committed Note.");
        await window.ById("data-grid-status").ExpectTextAsync(RejectionStatus, token);

        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await grid.TypeLatinKeysAsync(cell, CorrectedText, token);
        await window.PressAsync(GubbTestKey.Enter, token);
        await RequireCommittedAsync(grid, cell, CorrectedText, token);
        await window.ById("data-grid-status").ExpectTextAsync("CellChanged +1. Changed row 2 (Person 02), Note.", token);

        await window.PressAsync(GubbTestKey.Enter, token);
        await DataGridCaseAssertions.RequireDraftAsync(grid, cell, CorrectedText, CorrectedText, token, "third Enter");
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await grid.TypeLatinKeysAsync(cell, CancelledText, token);
        await window.PressAsync(GubbTestKey.Escape, token);
        await RequireCommittedAsync(grid, cell, CorrectedText, token);

        GubbTestDataGridCellLocator nextCell = await grid.FindUniqueCellAsync(
            "Name", "Person 03", "Name", token);
        await window.PressAsync(GubbTestKey.Enter, token);
        await DataGridCaseAssertions.RequireDraftAsync(
            grid, cell, CorrectedText, CorrectedText, token, "starting the Tab edit");
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await grid.TypeLatinKeysAsync(cell, "reject", token);
        await window.PressAsync(GubbTestKey.Tab, token);

        GubbTestDataGridState rejectedTab = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(cell.Row, cell.Column)], token);
        RequireDraft(rejectedTab, cell, "reject");
        Require(ReadCell(rejectedTab, cell.Row, cell.Column).CommittedText == CorrectedText,
            "A rejected Tab draft changed the committed Note or moved away from Person 02.");
        await window.ById("data-grid-status").ExpectTextAsync(RejectionStatus, token);

        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await grid.TypeLatinKeysAsync(cell, TabCorrectedText, token);
        await DataGridCaseAssertions.RequireDraftAsync(
            grid, cell, TabCorrectedText, CorrectedText, token, "correcting the Tab draft");
        await window.PressAsync(GubbTestKey.Tab, token);

        GubbTestDataGridState committedByTab = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(cell.Row, cell.Column),
             new GubbTestDataGridCellAddress(nextCell.Row, nextCell.Column)], token);
        GubbTestDataGridCell committedNote = ReadCell(committedByTab, cell.Row, cell.Column);
        GubbTestDataGridCell focusedName = ReadCell(committedByTab, nextCell.Row, nextCell.Column);
        Require(committedByTab.DraftCell is null && committedByTab.DraftText is null,
            $"Tab left a draft after commit: draft={committedByTab.DraftCell}, text='{committedByTab.DraftText}'.");
        Require(committedByTab.SelectedCell == nextCell,
            $"Tab selected {committedByTab.SelectedCell}, expected Person 03's Name cell {nextCell}.");
        Require(committedByTab.SelectedEditorFocused && focusedName.Focused,
            $"Tab did not focus Person 03's Name cell: selectedEditorFocused={committedByTab.SelectedEditorFocused}, " +
            $"cellFocused={focusedName.Focused}, cell={focusedName.Row}/{focusedName.Column} {focusedName.Header}.");
        Require(committedNote.CommittedText == TabCorrectedText,
            $"Tab committed Note as '{committedNote.CommittedText}', expected '{TabCorrectedText}'.");
        await window.ById("data-grid-status").ExpectTextAsync(
            "CellChanged +1. Changed row 2 (Person 02), Note.", token);
    }

    internal static async Task RunEmptyExitAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestDataGrid grid = window.DataGrid(GridId);
        GubbTestElement replaceRows = window.ById("data-grid-replace-rows");
        GubbTestElement removeSelected = window.ById("data-grid-remove-selected");
        GubbTestElement removeAboveDraft = window.ById("data-grid-remove-above-draft");
        GubbTestElement addRow = window.ById("data-grid-add-row");

        await replaceRows.ClickAsync(token);
        GubbTestDataGridState replaced = await grid.ReadStateAsync(cancellationToken: token);
        Require(replaced.RowCount == 2 && replaced.DraftCell is null && replaced.DraftText is null,
            $"Replace rows did not create exactly two rows without a draft: rows={replaced.RowCount}, draft={replaced.DraftCell}.");

        GubbTestDataGridCellLocator firstName = await grid.FindUniqueCellAsync("Name", "New sample", "Name", token);
        await grid.ClickAsync(firstName, token);
        await window.PressAsync(GubbTestKey.Enter, token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await grid.TypeLatinKeysAsync(firstName, "first sample", token);
        GubbTestDataGridState firstDraft = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(firstName.Row, firstName.Column)], token);
        Require(firstDraft.DraftCell == firstName && firstDraft.DraftText == "first sample" &&
            ReadCell(firstDraft, firstName.Row, firstName.Column).CommittedText == "New sample",
            "Editing the first Name cell did not preserve its committed value and selected draft.");

        await window.PressChordAsync(GubbTestChord.ShiftTab, token);
        await removeAboveDraft.ExpectFocusedAsync(token);
        GubbTestDataGridState committedFirstName = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(firstName.Row, firstName.Column)], token);
        Require(committedFirstName.DraftCell is null && !committedFirstName.SelectedEditorFocused &&
            ReadCell(committedFirstName, firstName.Row, firstName.Column).CommittedText == "first sample",
            "Shift+Tab did not commit the first Name draft and leave the grid for the preceding row action.");
        await window.ById("data-grid-status").ExpectTextAsync(
            "CellChanged +1. Changed row 1 (first sample), Name.", token);

        await window.PressAsync(GubbTestKey.Tab, token);
        GubbTestDataGridState returnedToGrid = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(firstName.Row, firstName.Column)], token);
        Require(returnedToGrid.SelectedCell == firstName && returnedToGrid.SelectedEditorFocused &&
            ReadCell(returnedToGrid, firstName.Row, firstName.Column).Focused,
            $"Tab from the preceding row action did not return focus to the first Name cell: selected={returnedToGrid.SelectedCell}.");

        await window.PressAsync(GubbTestKey.Right, token);
        await window.PressAsync(GubbTestKey.Right, token);
        GubbTestDataGridCellLocator firstNote = await grid.FindUniqueCellAsync("Name", "first sample", "Note", token);
        GubbTestDataGridState noteFocus = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(firstNote.Row, firstNote.Column)], token);
        GubbTestDataGridCell noteCell = ReadCell(noteFocus, firstNote.Row, firstNote.Column);
        GubbTestDataGridHeader noteHeader = noteFocus.Headers.Single(header => header.Index == firstNote.Column);
        Require(noteFocus.SelectedCell == firstNote && noteFocus.SelectedEditorFocused && noteCell.Focused &&
            noteCell.Geometry is { } noteGeometry && noteGeometry.ClipWidth > 0 && noteGeometry.ClipHeight > 0 &&
            noteGeometry.Left + noteGeometry.Width <= noteGeometry.ClipLeft + noteGeometry.ClipWidth + 0.01 &&
            noteHeader.Geometry is { } headerGeometry && Math.Abs(headerGeometry.Left - noteGeometry.Left) <= 0.01 &&
            headerGeometry.Left + headerGeometry.Width <= headerGeometry.ClipLeft + headerGeometry.ClipWidth + 0.01,
            $"Right navigation did not reveal the focused Note cell and aligned header: cell={noteCell}, header={noteHeader}.");
        Require(noteFocus.HorizontalOffset > 0,
            $"The grid did not scroll horizontally to reveal Note: offset={noteFocus.HorizontalOffset}.");

        GubbTestDataGridCellLocator lastNote = await grid.FindUniqueCellAsync("Name", "Second sample", "Note", token);
        await grid.ClickAsync(lastNote, token);
        await window.PressAsync(GubbTestKey.Enter, token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await grid.TypeLatinKeysAsync(lastNote, "updated final note", token);
        GubbTestDataGridState lastDraft = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(lastNote.Row, lastNote.Column)], token);
        Require(lastDraft.DraftCell == lastNote && lastDraft.DraftText == "updated final note" &&
            ReadCell(lastDraft, lastNote.Row, lastNote.Column).CommittedText != "updated final note",
            "The final Note cell did not hold the changed text as a draft before Tab.");

        await window.PressAsync(GubbTestKey.Tab, token);
        await addRow.ExpectFocusedAsync(token);
        GubbTestDataGridState committedLastNote = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(lastNote.Row, lastNote.Column)], token);
        Require(committedLastNote.DraftCell is null && committedLastNote.DraftText is null &&
            !committedLastNote.SelectedEditorFocused &&
            ReadCell(committedLastNote, lastNote.Row, lastNote.Column).CommittedText == "updated final note",
            "Tab from the final Note did not commit once and leave the grid for Add row.");
        await window.ById("data-grid-status").ExpectTextAsync(
            "CellChanged +1. Changed row 2 (Second sample), Note.", token);

        await replaceRows.ClickAsync(token);
        GubbTestDataGridState resetRows = await grid.ReadStateAsync(cancellationToken: token);
        Require(resetRows.RowCount == 2 && resetRows.DraftCell is null && resetRows.DraftText is null,
            "Resetting rows after the keyboard exit checks did not restore two committed rows.");

        GubbTestDataGridCellLocator first = await grid.FindUniqueCellAsync("Name", "New sample", "Name", token);
        await grid.ClickAsync(first, token);
        await DataGridCaseAssertions.RequireSelectedCellAsync(grid, first, "New sample", token, "selecting the first replacement row");
        GubbTestDataGridCellLocator secondBeforeRemoval = await grid.FindUniqueCellAsync("Name", "Second sample", "Name", token);
        await removeSelected.ClickAsync(token);
        GubbTestDataGridState oneRow = await grid.ReadStateAsync(cancellationToken: token);
        Require(oneRow.RowCount == 1 && oneRow.SelectedCell is { Row: 0, Column: 0, Header: "Name" } selectedSecond &&
            selectedSecond.RowIdentity == secondBeforeRemoval.RowIdentity && oneRow.DraftCell is null && oneRow.DraftText is null,
            $"Removing New sample did not select the surviving Second sample identity at Name row 0 without a draft: rows={oneRow.RowCount}, selected={oneRow.SelectedCell}, draft={oneRow.DraftCell}.");

        GubbTestDataGridCellLocator second = await grid.FindUniqueCellAsync("Name", "Second sample", "Name", token);
        await grid.ClickAsync(second, token);
        await DataGridCaseAssertions.RequireSelectedCellAsync(grid, second, "Second sample", token, "selecting the remaining replacement row");
        await removeSelected.ClickAsync(token);
        GubbTestDataGridState empty = await grid.ReadStateAsync(cancellationToken: token);
        Require(empty.RowCount == 0 && empty.SelectedCell is null && empty.DraftCell is null && empty.DraftText is null,
            $"Removing Second sample did not leave an empty, unselected, non-draft DataGrid: rows={empty.RowCount}, selected={empty.SelectedCell}, draft={empty.DraftCell}.");

        await removeAboveDraft.ClickAsync(token);
        await removeAboveDraft.ExpectFocusedAsync(token);
        await window.ById("data-grid-status").ExpectTextAsync(
            "CellChanged +0. Begin editing a cell before using a draft row action.", token);
        GubbTestDataGridState afterNoOp = await grid.ReadStateAsync(cancellationToken: token);
        Require(afterNoOp.RowCount == 0 && afterNoOp.SelectedCell is null && afterNoOp.DraftCell is null &&
            afterNoOp.DraftText is null && !afterNoOp.GridFocused,
            $"The no-draft row action changed the empty grid: rows={afterNoOp.RowCount}, selected={afterNoOp.SelectedCell}, draft={afterNoOp.DraftCell}, gridFocused={afterNoOp.GridFocused}.");

        await window.PressAsync(GubbTestKey.Tab, token);
        await addRow.ExpectFocusedAsync(token);
        await window.PressChordAsync(GubbTestChord.ShiftTab, token);
        await removeAboveDraft.ExpectFocusedAsync(token);
        await window.PressAsync(GubbTestKey.Tab, token);
        await addRow.ExpectFocusedAsync(token);

        await addRow.ClickAsync(token);
        GubbTestDataGridState added = await grid.ReadStateAsync(cancellationToken: token);
        Require(added.RowCount == 1 && added.SelectedCell is null && added.DraftCell is null && added.DraftText is null,
            $"Add row did not add one committed row without selecting or drafting it: rows={added.RowCount}, selected={added.SelectedCell}, draft={added.DraftCell}.");
        GubbTestDataGridCellLocator newRow = await grid.FindUniqueCellAsync("Name", "New person 01", "Name", token);
        await grid.ClickAsync(newRow, token);
        GubbTestDataGridState selected = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(newRow.Row, newRow.Column)], token);
        Require(selected.RowCount == 1 && selected.SelectedCell == newRow && selected.DraftCell is null &&
            selected.DraftText is null && ReadCell(selected, newRow.Row, newRow.Column).CommittedText == "New person 01",
            $"The new Name cell was not strictly selectable without a draft: selected={selected.SelectedCell}, draft={selected.DraftCell}.");
    }

    internal static async Task RunLocksAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestDataGrid grid = window.DataGrid(GridId);
        GubbTestDataGridCellLocator note = await grid.FindUniqueCellAsync("Name", "Person 02", "Note", token);
        GubbTestDataGridState initial = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(note.Row, note.Column)], token);
        Require(ReadCell(initial, note.Row, note.Column) is { CommittedText: InitialText, ReadOnly: false },
            "Expected Person 02's Note to start editable with its sample text.");

        await grid.ClickAsync(note, token);
        await DataGridCaseAssertions.RequireSelectedCellAsync(grid, note, InitialText, token, "Note selection");
        await window.PressAsync(GubbTestKey.Enter, token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await grid.TypeLatinKeysAsync(note, "lock draft", token);
        await DataGridCaseAssertions.RequireDraftAsync(grid, note, "lock draft", InitialText, token, "temporary-lock draft");

        await window.PressAsync(GubbTestKey.F6, token);
        GubbTestDataGridState lockedDraft = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(note.Row, note.Column)], token);
        Require(lockedDraft.DraftCell is null && lockedDraft.DraftText is null &&
            ReadCell(lockedDraft, note.Row, note.Column) is { ReadOnly: true, CommittedText: InitialText },
            "F6 should lock the selected Note, cancel its draft and retain the committed value.");
        await window.ById("data-grid-status").ExpectTextAsync(
            "CellChanged +0. Locked row 2 (Person 02), Note.", token);

        await window.PressAsync(GubbTestKey.F6, token);
        GubbTestDataGridState unlocked = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(note.Row, note.Column)], token);
        Require(ReadCell(unlocked, note.Row, note.Column) is { ReadOnly: false, CommittedText: InitialText },
            "The second F6 should remove the temporary Note lock without changing its value.");
        await window.ById("data-grid-status").ExpectTextAsync(
            "CellChanged +0. Unlocked row 2 (Person 02), Note.", token);

        await window.PressAsync(GubbTestKey.Enter, token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await grid.TypeLatinKeysAsync(note, "parked lock", token);
        await DataGridCaseAssertions.RequireDraftAsync(grid, note, "parked lock", InitialText, token, "parked-lock draft");
        await window.ById("data-grid-commit-on-click").ClickAsync(token);
        GubbTestDataGridState parked = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(note.Row, note.Column)], token);
        Require(parked.DraftCell == note && parked.DraftText == "parked lock" && parked.DraftParked &&
            ReadCell(parked, note.Row, note.Column).CommittedText == InitialText,
            "Clicking Commit on cell click should park the real Note draft without committing it.");

        await window.PressAsync(GubbTestKey.F6, token);
        GubbTestDataGridState lockedParked = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(note.Row, note.Column)], token);
        Require(lockedParked.DraftCell is null && lockedParked.DraftText is null &&
            ReadCell(lockedParked, note.Row, note.Column) is { ReadOnly: true, CommittedText: InitialText },
            "F6 should cancel and lock the externally parked Note draft.");
        await window.ById("data-grid-status").ExpectTextAsync(
            "CellChanged +0. Locked row 2 (Person 02), Note.", token);

        await window.PressAsync(GubbTestKey.F6, token);
        GubbTestDataGridState unlockedParked = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(note.Row, note.Column)], token);
        Require(ReadCell(unlockedParked, note.Row, note.Column) is { ReadOnly: false, CommittedText: InitialText },
            "F6 should unlock the Note after cancelling its parked draft.");
        await window.ById("data-grid-status").ExpectTextAsync(
            "CellChanged +0. Unlocked row 2 (Person 02), Note.", token);

        GubbTestDataGridCellLocator department = await grid.FindUniqueCellAsync(
            "Name", "Person 01", "Department", token);
        GubbTestDataGridState initialDepartment = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(department.Row, department.Column)], token);
        Require(ReadCell(initialDepartment, department.Row, department.Column) is
            { CommittedText: "Design", ReadOnly: true },
            "Person 01's Department should be permanently locked at Design.");
        await grid.ClickAsync(department, token);
        GubbTestDataGridState selectedDepartment = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(department.Row, department.Column)], token);
        Require(selectedDepartment.SelectedCell == department && selectedDepartment.DraftCell is null &&
            ReadCell(selectedDepartment, department.Row, department.Column) is
                { CommittedText: "Design", ReadOnly: true },
            "Clicking the permanently locked Department should select it without starting a draft.");
        await window.PressAsync(GubbTestKey.Enter, token);
        GubbTestDataGridState refusedEdit = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(department.Row, department.Column)], token);
        Require(refusedEdit.SelectedCell == department && refusedEdit.DraftCell is null && refusedEdit.DraftText is null &&
            ReadCell(refusedEdit, department.Row, department.Column) is { CommittedText: "Design", ReadOnly: true },
            "Enter should not begin a draft in the permanently locked Department cell.");

        await window.ById("data-grid-set-locked-department").ClickAsync(token);
        GubbTestDataGridState updatedDepartment = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(department.Row, department.Column)], token);
        Require(updatedDepartment.DraftCell is null && updatedDepartment.DraftText is null &&
            ReadCell(updatedDepartment, department.Row, department.Column) is
                { CommittedText: "Facilities", ReadOnly: true },
            "The existing application action should update the permanently locked Department without making it editable.");
        await window.ById("data-grid-status").ExpectTextAsync(
            "CellChanged +1. Set the locked Department in row 1 (Person 01) to 'Facilities'.", token);
    }

    private static void RequireDraft(GubbTestDataGridState state, GubbTestDataGridCellLocator cell, string draftText)
    {
        Require(state.SelectedCell == cell && state.DraftCell == cell && state.DraftEditorFocused &&
            state.SelectedEditorFocused && !state.DraftParked && state.DraftText == draftText,
            $"Expected selected/draft cell row={cell.Row}, column={cell.Column}, identity={cell.RowIdentity}; " +
            $"observed selected={state.SelectedCell}, draft={state.DraftCell}, draftText='{state.DraftText}', " +
            $"gridFocused={state.GridFocused}, selectedEditorFocused={state.SelectedEditorFocused}, " +
            $"draftEditorFocused={state.DraftEditorFocused}.");
    }

    private static async Task RequireCommittedAsync(GubbTestDataGrid grid, GubbTestDataGridCellLocator cell,
        string committedText, CancellationToken token)
    {
        GubbTestDataGridState state = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(cell.Row, cell.Column)], token);
        Require(state.DraftCell is null && state.DraftText is null,
            "Expected no DataGrid draft after the commit or cancellation.");
        Require(ReadCell(state, cell.Row, cell.Column).CommittedText == committedText,
            $"Expected the committed Note to be '{committedText}'.");
    }

    private static GubbTestDataGridCell ReadCell(GubbTestDataGridState state, int row, int column) =>
        state.Cells.Single(candidate => candidate.Row == row && candidate.Column == column);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
