using System.Threading;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class GridToolbarKeyboardCoverageTests
{
    [Test]
    public void DataGrid_explicit_focus_rejects_empty_grid_without_publishing_selection()
    {
        var root = new UiRoot();
        var grid = new DataGrid([new DataGridColumn("Value", 120)], []);
        root.Add(grid);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareText: MeasureText, measureText: MeasureMetrics);
        coordinator.SetKeyboardFocus(true);
        coordinator.Update(new LogicalBounds(0, 0, 600, 180));

        Assert.That(coordinator.TryRequestFocus(grid, static () => true), Is.False);
        Assert.That(grid.SelectedCell, Is.Null);
        Assert.That(coordinator.TestingFocusedControl, Is.Null);
        Assert.That(coordinator.HasDataGridFocus, Is.False);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void DataGrid_explicit_focus_publishes_one_cell_for_fresh_and_read_only_grid(bool readOnly)
    {
        var (root, grid, coordinator) = CreateGrid(["First", "Second"], ["a", "b"]);
        if (readOnly) grid.SetCellReadOnly(0, 0, true);
        using (coordinator)
        {
            coordinator.SetKeyboardFocus(true);
            coordinator.Update(new LogicalBounds(0, 0, 600, 180));
            Assert.That(grid.SelectedCell, Is.Null);

            Assert.That(coordinator.TryRequestFocus(grid, static () => true), Is.True);

            Assert.That(grid.SelectedCell, Is.EqualTo((0, 0)));
            Control selected = grid.GetFocusCellTarget(0, 0)!;
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(selected));
            Assert.That(coordinator.HasDataGridFocus, Is.True);
            Control[] cells = Enumerable.Range(0, grid.RowCount)
                .SelectMany(row => Enumerable.Range(0, 2).Select(column => grid.GetFocusCellTarget(row, column)!))
                .ToArray();
            Assert.That(cells.Count(cell => cell.HasClass("datagrid-cell-selected")), Is.EqualTo(1));
            Assert.That(selected.HasClass("datagrid-cell-selected"), Is.True);
            if (readOnly)
            {
                Assert.That(grid.IsCellReadOnly(0, 0), Is.True);
                Assert.That(grid.HasPendingEdit, Is.False);
                Assert.That(grid.TestingMountedCellEditorCount, Is.Zero);
            }
        }
    }

    [Test]
    public void DataGrid_explicit_focus_does_not_overwrite_selection_changed_by_authority_callback()
    {
        var (root, grid, coordinator) = CreateGrid(["First", "Second"], ["a", "b"]);
        using (coordinator)
        {
            coordinator.SetKeyboardFocus(true);
            coordinator.Update(new LogicalBounds(0, 0, 600, 180));
            bool superseded = false;

            Assert.That(coordinator.TryRequestFocus(grid, () =>
            {
                if (!superseded)
                {
                    superseded = true;
                    Assert.That(grid.SelectCell(1, 1), Is.True);
                }
                return true;
            }), Is.False);

            Assert.That(grid.SelectedCell, Is.EqualTo((1, 1)));
            Assert.That(grid.GetFocusCellTarget(0, 0)!.HasClass("datagrid-cell-selected"), Is.False);
            Assert.That(grid.GetFocusCellTarget(1, 1)!.HasClass("datagrid-cell-selected"), Is.True);
            Assert.That(coordinator.TestingFocusedControl, Is.Null);
        }
    }

    [Test]
    public void DataGrid_idle_display_selects_and_same_cell_double_click_mounts_one_editor()
    {
        var (root, grid, coordinator) = CreateGrid(["Value"], ["before"]);
        using (coordinator)
        {
            coordinator.SetKeyboardFocus(true);
            coordinator.Update(new LogicalBounds(0, 0, 600, 180));
            Control display = grid.GetFocusCellTarget(0, 0)!;
            Assert.That(coordinator.TryGetDisplayPlacement(display, out LogicalBounds bounds, out _), Is.True);
            double x = bounds.X + bounds.Width / 2, y = bounds.Y + bounds.Height / 2;

            Assert.That(coordinator.PointerPressed(x, y), Is.True);
            coordinator.PointerReleased(x, y);
            Assert.That(grid.SelectedCell, Is.EqualTo((0, 0)));
            Assert.That(coordinator.HasDataGridFocus, Is.True);
            Assert.That(grid.HasPendingEdit, Is.False);
            Assert.That(grid.TestingMountedCellEditorCount, Is.Zero);

            Assert.That(coordinator.PointerPressed(x, y), Is.True);
            coordinator.PointerReleased(x, y);
            Assert.That(grid.HasPendingEdit, Is.True);
            Assert.That(grid.GetFocusCellEditor(0, 0)?.Text, Is.EqualTo("before"));
            Assert.That(grid.TestingMountedCellEditorCount, Is.EqualTo(1));
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(grid.GetFocusCellEditor(0, 0)));
            Assert.That(coordinator.HasDataGridFocus, Is.True);
        }
    }

    [Test]
    public void DataGrid_recycled_pressed_cell_releases_host_capture_and_stale_up_cannot_select_replacement()
    {
        var root = new UiRoot();
        var grid = new DataGrid([new DataGridColumn("Value", 120)],
            Enumerable.Range(0, 100).Select(row => (IReadOnlyList<string>)[ $"row-{row}" ]));
        root.Add(grid);
        int hostReleases = 0;
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareText: MeasureText,
            measureText: MeasureMetrics, releaseContentPointerCapture: () => hostReleases++);
        LogicalBounds viewport = new(0, 0, 600, 180);
        coordinator.SetKeyboardFocus(true);
        coordinator.Update(viewport);

        Assert.That(grid.TryGetTestingCell(0, 0, out Control? firstCell, out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(firstCell!, out LogicalBounds firstBounds, out _), Is.True);
        double x = firstBounds.X + firstBounds.Width / 2, y = firstBounds.Y + firstBounds.Height / 2;
        Assert.That(coordinator.PointerPressed(x, y), Is.True);
        Assert.That(hostReleases, Is.Zero);

        grid.TestingRowsViewport.ScrollTo(50 * 32d);
        coordinator.Update(viewport);

        Assert.That(hostReleases, Is.EqualTo(1), "virtualisation must retire the held host capture before the old up arrives");
        Assert.That(grid.TryGetTestingCell(0, 0, out Control? retiredCell, out _), Is.True,
            "the valid model cell remains addressable after its visual row is unmounted");
        Assert.That(retiredCell, Is.Null);
        Assert.That(grid.TryGetTestingRowElement(0, out _, out _), Is.False,
            "virtualisation removes the old row element from the realised tree");
        Assert.That(grid.TryGetTestingCell(50, 0, out Control? replacement, out _), Is.True);
        coordinator.PointerReleased(x, y);
        Assert.That(hostReleases, Is.EqualTo(1), "the stale up must not release the retired capture again");
        Assert.That(grid.SelectedCell, Is.Null);
        Assert.That(grid.HasPendingEdit, Is.False);
        Assert.That(grid.GetCellText(50, 0), Is.EqualTo("row-50"));

        Assert.That(coordinator.TryGetDisplayPlacement(replacement!, out LogicalBounds replacementBounds, out _), Is.True);
        double replacementX = replacementBounds.X + replacementBounds.Width / 2;
        double replacementY = replacementBounds.Y + replacementBounds.Height / 2;
        Assert.That(coordinator.PointerPressed(replacementX, replacementY), Is.True);
        coordinator.PointerReleased(replacementX, replacementY);
        Assert.That(grid.SelectedCell, Is.EqualTo((50, 0)));
        Assert.That(grid.GetCellText(50, 0), Is.EqualTo("row-50"));
    }

    [Test]
    public void DataGrid_no_move_scrollbar_thumb_press_breaks_idle_cell_double_click_candidate()
    {
        var root = new UiRoot();
        var grid = new DataGrid([new DataGridColumn("Value", 120)],
            Enumerable.Range(0, 100).Select(row => (IReadOnlyList<string>)[ $"row-{row}" ]));
        root.Add(grid);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareText: MeasureText, measureText: MeasureMetrics);
        LogicalBounds viewport = new(0, 0, 600, 180);
        coordinator.SetKeyboardFocus(true);
        coordinator.Update(viewport);

        Assert.That(grid.TryGetTestingCell(0, 0, out Control? display, out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(display!, out LogicalBounds cellBounds, out _), Is.True);
        double cellX = cellBounds.X + cellBounds.Width / 2, cellY = cellBounds.Y + cellBounds.Height / 2;
        Assert.That(coordinator.PointerPressed(cellX, cellY), Is.True);
        coordinator.PointerReleased(cellX, cellY);
        Assert.That(grid.SelectedCell, Is.EqualTo((0, 0)));
        Assert.That(grid.HasPendingEdit, Is.False);

        ScrollBar verticalBar = UiNode.EnumerateAllElements(grid).OfType<ScrollBar>()
            .Single(bar => bar.Orientation == ScrollBarOrientation.Vertical);
        Assert.That(coordinator.TryGetDisplayPlacement(verticalBar, out LogicalBounds track, out _), Is.True);
        LogicalBounds thumb = ScrollBar.ThumbBounds(track, verticalBar.Extent, verticalBar.ViewportLength,
            verticalBar.Offset, ScrollBarOrientation.Vertical);
        double thumbX = thumb.X + thumb.Width / 2, thumbY = thumb.Y + thumb.Height / 2;
        double offset = grid.TestingVerticalOffset;
        Assert.That(coordinator.PointerPressed(thumbX, thumbY), Is.True);
        coordinator.PointerReleased(thumbX, thumbY);
        Assert.That(grid.TestingVerticalOffset, Is.EqualTo(offset));
        Assert.That(grid.SelectedCell, Is.EqualTo((0, 0)));
        Assert.That(coordinator.HasDataGridFocus, Is.True);
        Assert.That(grid.HasPendingEdit, Is.False);

        Assert.That(coordinator.PointerPressed(cellX, cellY), Is.True);
        coordinator.PointerReleased(cellX, cellY);
        Assert.That(grid.SelectedCell, Is.EqualTo((0, 0)));
        Assert.That(grid.HasPendingEdit, Is.False, "a cell click after the unrelated scrollbar gesture is a fresh first click");

        Assert.That(coordinator.PointerPressed(cellX, cellY), Is.True);
        coordinator.PointerReleased(cellX, cellY);
        Assert.That(grid.HasPendingEdit, Is.True, "a later qualifying same-cell double click still opens the editor");
        Assert.That(grid.GetFocusCellEditor(0, 0), Is.Not.Null);
    }

    [TestCase(" kept whitespace ", false)]
    [TestCase("", true)]
    public void DataGrid_copy_writes_committed_visible_idle_cell_without_editing(string value, bool locked)
    {
        var (root, grid, coordinator) = CreateGrid(["Value"], [value]);
        if (locked) grid.SetCellReadOnly(0, 0, true);
        using (coordinator)
        {
            coordinator.SetKeyboardFocus(true);
            coordinator.Update(new LogicalBounds(0, 0, 600, 180));
            Assert.That(grid.SelectCell(0, 0), Is.True);
            coordinator.Update(new LogicalBounds(0, 0, 600, 180));
            Control display = grid.GetFocusCellTarget(0, 0)!;
            Focus(coordinator, display);
            int changes = 0;
            grid.CellChanged += (_, _) => changes++;
            string? copied = null;

            Assert.That(coordinator.DataGridCopyKeyPressed(text => { copied = text; return null; }), Is.True);

            Assert.That(copied, Is.EqualTo(value));
            Assert.That(grid.GetCellText(0, 0), Is.EqualTo(value));
            Assert.That(grid.HasPendingEdit, Is.False);
            Assert.That(grid.TestingMountedCellEditorCount, Is.Zero);
            Assert.That(changes, Is.Zero);
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(display));
        }
    }

    [Test]
    public void DataGrid_copy_refuses_changed_focus_and_replaced_row_without_writing()
    {
        var (root, grid, coordinator) = CreateGrid(["Value"], ["first", "second"]);
        var other = new TextBox();
        other.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        root.Add(other);
        using (coordinator)
        {
            coordinator.SetKeyboardFocus(true);
            coordinator.Update(new LogicalBounds(0, 0, 600, 180));
            Assert.That(grid.SelectCell(0, 0), Is.True);
            coordinator.Update(new LogicalBounds(0, 0, 600, 180));
            Control display = grid.GetFocusCellTarget(0, 0)!;
            Focus(coordinator, display);
            int writes = 0;
            Func<string, string?> writer = _ => { writes++; return null; };

            Assert.That(coordinator.DataGridCopyKeyPressed(writer, static () => false), Is.False);
            Assert.That(writes, Is.Zero);
            Assert.That(coordinator.DataGridCopyKeyPressed(writer, () =>
            {
                Assert.That(coordinator.SetKeyboardTarget(other), Is.True);
                return true;
            }), Is.False);
            Assert.That(writes, Is.Zero);

            Assert.That(coordinator.DataGridCopyKeyPressed(writer), Is.False);
            Assert.That(writes, Is.Zero);

            Focus(coordinator, display);
            grid.SetRows([new[] { "replacement" }, new[] { "second" }]);
            coordinator.Update(new LogicalBounds(0, 0, 600, 180));
            Assert.That(coordinator.DataGridCopyKeyPressed(writer), Is.False);
            Assert.That(writes, Is.Zero);
        }
    }

    [Test]
    public void DataGrid_copy_leaves_live_draft_to_text_box_clipboard_route()
    {
        var (root, grid, coordinator) = CreateGrid(["Value"], ["committed"]);
        using (coordinator)
        {
            coordinator.SetKeyboardFocus(true);
            coordinator.Update(new LogicalBounds(0, 0, 600, 180));
            Assert.That(grid.SelectCell(0, 0, beginEdit: true), Is.True);
            coordinator.Update(new LogicalBounds(0, 0, 600, 180));
            TextBox editor = grid.GetFocusCellEditor(0, 0)!;
            editor.Text = "draft value";
            editor.Select(6, 5);
            Focus(coordinator, editor);
            int gridWrites = 0;
            Assert.That(coordinator.DataGridCopyKeyPressed(_ => { gridWrites++; return null; }), Is.False);
            Assert.That(gridWrites, Is.Zero);
            string? copied = null;

            Assert.That(coordinator.ClipboardKeyPressed(EditorKey.Copy, null, text => { copied = text; return null; }), Is.True);

            Assert.That(copied, Is.EqualTo("value"));
            Assert.That(editor.Text, Is.EqualTo("draft value"));
            Assert.That(grid.GetCellText(0, 0), Is.EqualTo("committed"));
            Assert.That(grid.HasPendingEdit, Is.True);
        }
    }

    [Test]
    public void DataGrid_commit_on_cell_click_keeps_focus_on_the_clicked_cell()
    {
        var (root, grid, coordinator) = CreateGrid(["First", "Second", "Third"], ["a", "b", "c"]);
        grid.CommitOnCellClick = true;
        using (coordinator)
        {
            coordinator.SetKeyboardFocus(true);
            coordinator.Update(new LogicalBounds(0, 0, 600, 180));
            Assert.That(grid.SelectCell(0, 0, beginEdit: true), Is.True);
            coordinator.Update(new LogicalBounds(0, 0, 600, 180));
            TextBox editor = grid.GetFocusCellEditor(0, 0)!;
            editor.Text = "committed";
            Control clicked = grid.GetFocusCellTarget(0, 1)!;
            Assert.That(coordinator.TryGetDisplayPlacement(clicked, out LogicalBounds bounds, out _), Is.True);
            Focus(coordinator, editor);

            double x = bounds.X + bounds.Width / 2, y = bounds.Y + bounds.Height / 2;
            Assert.That(coordinator.PointerPressed(x, y), Is.True);
            coordinator.PointerReleased(x, y);

            Assert.That(grid.GetCellText(0, 0), Is.EqualTo("committed"));
            Assert.That(grid.SelectedCell, Is.EqualTo((0, 1)));
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(clicked));
            Assert.That(coordinator.HasDataGridFocus, Is.True);
            Assert.That(coordinator.DataGridKeyPressed(EditorKey.Right, shift: false, repeat: false), Is.True);
            Assert.That(grid.SelectedCell, Is.EqualTo((0, 2)));
            Assert.That(coordinator.HasDataGridFocus, Is.True);
        }
    }

    [Test]
    public void DataGrid_commit_on_cell_click_rejection_keeps_the_draft_and_focus()
    {
        var (root, grid, coordinator) = CreateGrid(["First", "Second"], ["a", "b"]);
        grid.CommitOnCellClick = true;
        grid.CellValidating += (_, args) => args.Reject("Keep editing.");
        using (coordinator)
        {
            coordinator.SetKeyboardFocus(true);
            coordinator.Update(new LogicalBounds(0, 0, 600, 180));
            Assert.That(grid.SelectCell(0, 0, beginEdit: true), Is.True);
            coordinator.Update(new LogicalBounds(0, 0, 600, 180));
            TextBox editor = grid.GetFocusCellEditor(0, 0)!;
            editor.Text = "draft";
            Control clicked = grid.GetFocusCellTarget(0, 1)!;
            Assert.That(coordinator.TryGetDisplayPlacement(clicked, out LogicalBounds bounds, out _), Is.True);
            Focus(coordinator, editor);

            double x = bounds.X + bounds.Width / 2, y = bounds.Y + bounds.Height / 2;
            Assert.That(coordinator.PointerPressed(x, y), Is.True);
            coordinator.PointerReleased(x, y);

            Assert.That(grid.SelectedCell, Is.EqualTo((0, 0)));
            Assert.That(grid.TestingDraftText, Is.EqualTo("draft"));
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(editor));
            Assert.That(coordinator.HasDataGridFocus, Is.True);
        }
    }

    [Test]
    public void DataGrid_commit_on_cell_click_preserves_focus_taken_by_cell_changed_callback()
    {
        var (root, grid, coordinator) = CreateGrid(["First", "Second"], ["a", "b"]);
        grid.CommitOnCellClick = true;
        var other = new TextBox();
        other.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        root.Add(other);
        using (coordinator)
        {
            coordinator.Update(new LogicalBounds(0, 0, 600, 180));
            Assert.That(grid.SelectCell(0, 0, beginEdit: true), Is.True);
            coordinator.Update(new LogicalBounds(0, 0, 600, 180));
            TextBox editor = grid.GetFocusCellEditor(0, 0)!;
            editor.Text = "committed";
            Control clicked = grid.GetFocusCellTarget(0, 1)!;
            Assert.That(coordinator.TryGetDisplayPlacement(clicked, out LogicalBounds bounds, out _), Is.True);
            Focus(coordinator, editor);
            grid.CellChanged += (_, _) => Assert.That(coordinator.SetKeyboardTarget(other), Is.True);

            double x = bounds.X + bounds.Width / 2, y = bounds.Y + bounds.Height / 2;
            Assert.That(coordinator.PointerPressed(x, y), Is.True);
            coordinator.PointerReleased(x, y);

            Assert.That(grid.GetCellText(0, 0), Is.EqualTo("committed"));
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(other));
            Assert.That(grid.SelectedCell, Is.EqualTo((0, 0)));
        }
    }

    [Test]
    public void DataGrid_commit_on_cell_click_does_not_repair_focus_after_callback_clears_it()
    {
        var (root, grid, coordinator) = CreateGrid(["First", "Second"], ["a", "b"]);
        grid.CommitOnCellClick = true;
        var other = new TextBox();
        other.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        root.Add(other);
        using (coordinator)
        {
            coordinator.SetKeyboardFocus(true);
            coordinator.Update(new LogicalBounds(0, 0, 600, 180));
            Assert.That(grid.SelectCell(0, 0, beginEdit: true), Is.True);
            coordinator.Update(new LogicalBounds(0, 0, 600, 180));
            TextBox editor = grid.GetFocusCellEditor(0, 0)!;
            editor.Text = "committed";
            Control clicked = grid.GetFocusCellTarget(0, 1)!;
            Assert.That(coordinator.TryGetDisplayPlacement(clicked, out LogicalBounds bounds, out _), Is.True);
            Focus(coordinator, editor);
            grid.CellChanged += (_, _) =>
            {
                Assert.That(coordinator.SetKeyboardTarget(other), Is.True);
                root.Remove(other);
            };

            double x = bounds.X + bounds.Width / 2, y = bounds.Y + bounds.Height / 2;
            Assert.That(coordinator.PointerPressed(x, y), Is.True);
            coordinator.PointerReleased(x, y);

            Assert.That(grid.GetCellText(0, 0), Is.EqualTo("committed"));
            Assert.That(coordinator.TestingFocusedControl, Is.Null);
            Assert.That(coordinator.HasDataGridFocus, Is.False);
            Assert.That(grid.SelectedCell, Is.EqualTo((0, 0)));
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void DataGrid_public_commit_or_cancel_returns_focus_to_the_idle_cell(bool commit)
    {
        var (root, grid, coordinator) = CreateGrid(["Value"], ["before"]);
        using (coordinator)
        {
            coordinator.Update(new LogicalBounds(0, 0, 600, 180));
            Control display = grid.GetFocusCellTarget(0, 0)!;
            Focus(coordinator, display);
            Assert.That(coordinator.DataGridKeyPressed(EditorKey.F2, shift: false, repeat: false), Is.True);
            TextBox editor = grid.GetFocusCellEditor(0, 0)!;
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(editor));

            if (commit)
            {
                editor.Text = "committed";
                Assert.That(grid.TryCommitEdit(), Is.True);
            }
            else grid.CancelEdit();

            Assert.That(grid.TryGetDraftFocusHandoff(editor, out Control? handoffTarget, out _), Is.True);
            Assert.That(handoffTarget, Is.SameAs(display));

            coordinator.Update(new LogicalBounds(0, 0, 600, 180));
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(display));
            Assert.That(grid.TestingSelectedEditorFocused, Is.True);
            Assert.That(coordinator.HasDataGridFocus, Is.True);
            Assert.That(grid.TestingMountedCellEditorCount, Is.Zero);
            Assert.That(grid.GetCellText(0, 0), Is.EqualTo(commit ? "committed" : "before"));
        }
    }

    [Test]
    public void DataGrid_public_commit_does_not_steal_focus_taken_by_cell_changed_callback()
    {
        var (root, grid, coordinator) = CreateGrid(["Value"], ["before"]);
        var other = new TextBox();
        other.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        root.Add(other);
        using (coordinator)
        {
            coordinator.Update(new LogicalBounds(0, 0, 600, 180));
            Focus(coordinator, grid.GetFocusCellTarget(0, 0)!);
            Assert.That(coordinator.DataGridKeyPressed(EditorKey.F2, shift: false, repeat: false), Is.True);
            grid.GetFocusCellEditor(0, 0)!.Text = "committed";
            grid.CellChanged += (_, _) => Assert.That(coordinator.SetKeyboardTarget(other), Is.True);

            Assert.That(grid.TryCommitEdit(), Is.True);
            coordinator.Update(new LogicalBounds(0, 0, 600, 180));

            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(other));
            Assert.That(grid.TestingMountedCellEditorCount, Is.Zero);
        }
    }

    [Test]
    public void DataGrid_public_commit_does_not_handoff_to_a_replacement_row_from_cell_changed_callback()
    {
        var (root, grid, coordinator) = CreateGrid(["Value"], ["before"]);
        using (coordinator)
        {
            coordinator.Update(new LogicalBounds(0, 0, 600, 180));
            Control oldDisplay = grid.GetFocusCellTarget(0, 0)!;
            Focus(coordinator, oldDisplay);
            Assert.That(coordinator.DataGridKeyPressed(EditorKey.F2, shift: false, repeat: false), Is.True);
            TextBox editor = grid.GetFocusCellEditor(0, 0)!;
            editor.Text = "committed";
            long oldIdentity = grid.GetCellRowIdentity(0);
            grid.CellChanged += (_, _) => grid.SetRows([["replacement"]]);

            Assert.That(grid.TryCommitEdit(), Is.False);
            Assert.That(grid.GetCellText(0, 0), Is.EqualTo("replacement"));
            Assert.That(grid.GetCellRowIdentity(0), Is.Not.EqualTo(oldIdentity));
            Assert.That(grid.TryGetDraftFocusHandoff(editor, out _, out _), Is.False);

            coordinator.Update(new LogicalBounds(0, 0, 600, 180));

            Assert.That(grid.HasPendingEdit, Is.False);
            Assert.That(grid.GetFocusCellTarget(0, 0), Is.Not.SameAs(oldDisplay));
            Assert.That(coordinator.TestingFocusedControl, Is.Null);
            Assert.That(grid.TestingMountedCellEditorCount, Is.Zero);
        }
    }

    [Test]
    public void DataGrid_row_identity_is_stable_for_edits_and_rejects_replaced_rows_and_invalid_access()
    {
        var (root, grid, coordinator) = CreateGrid(["Value"], ["first", "second"]);
        using (coordinator)
        {
            coordinator.Update(new LogicalBounds(0, 0, 600, 180));
            long firstIdentity = grid.GetCellRowIdentity(0);
            long secondIdentity = grid.GetCellRowIdentity(1);
            Assert.That(firstIdentity, Is.GreaterThan(0));
            Assert.That(secondIdentity, Is.GreaterThan(0));
            Assert.That(firstIdentity, Is.Not.EqualTo(secondIdentity));
            Assert.That(grid.TryGetTestingRow(firstIdentity, out int firstRow), Is.True);
            Assert.That(firstRow, Is.Zero);
            Assert.That(grid.TryGetTestingRow(secondIdentity, out int secondRow), Is.True);
            Assert.That(secondRow, Is.EqualTo(1));

            Control display = grid.GetFocusCellTarget(0, 0)!;
            Focus(coordinator, display);
            Assert.That(coordinator.DataGridKeyPressed(EditorKey.F2, shift: false, repeat: false), Is.True);
            TextBox editor = grid.GetFocusCellEditor(0, 0)!;
            editor.Text = "edited";
            Assert.That(grid.TryCommitEdit(), Is.True);
            Assert.That(grid.GetCellText(0, 0), Is.EqualTo("edited"));
            Assert.That(grid.GetCellRowIdentity(0), Is.EqualTo(firstIdentity));
            Assert.That(grid.TryGetTestingRow(firstIdentity, out firstRow), Is.True);
            Assert.That(firstRow, Is.Zero);

            foreach (int invalidRow in new[] { -1, grid.RowCount })
            {
                ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(
                    () => grid.GetCellRowIdentity(invalidRow))!;
                Assert.That(error.ParamName, Is.EqualTo("row"));
            }

            Exception? workerError = null;
            var worker = new Thread(() =>
            {
                try { grid.GetCellRowIdentity(-1); }
                catch (Exception error) { workerError = error; }
            });
            worker.Start();
            Assert.That(worker.Join(TimeSpan.FromSeconds(5)), Is.True);
            Assert.That(workerError, Is.TypeOf<InvalidOperationException>());
            Assert.That(workerError!.Message, Does.Contain("owning thread"),
                "the attached-tree thread guard must run before model index validation");

            grid.SetRows([["replacement"], ["remaining"]]);
            long replacementIdentity = grid.GetCellRowIdentity(0);
            Assert.That(replacementIdentity, Is.Not.EqualTo(firstIdentity));
            Assert.That(grid.TryGetTestingRow(replacementIdentity, out int replacementRow), Is.True);
            Assert.That(replacementRow, Is.Zero);
            Assert.That(grid.TryGetTestingCellByIdentity(firstIdentity, 0, out int staleRow, out Control? staleCell), Is.False);
            Assert.That(staleRow, Is.EqualTo(-1));
            Assert.That(staleCell, Is.Null);
        }
    }

    [Test]
    public void DataGrid_SetCellText_during_a_draft_returns_focus_to_the_idle_cell()
    {
        var (root, grid, coordinator) = CreateGrid(["Value"], ["before"]);
        using (coordinator)
        {
            coordinator.Update(new LogicalBounds(0, 0, 600, 180));
            Control display = grid.GetFocusCellTarget(0, 0)!;
            Focus(coordinator, display);
            Assert.That(coordinator.DataGridKeyPressed(EditorKey.F2, shift: false, repeat: false), Is.True);

            grid.SetCellText(0, 0, "external");
            coordinator.Update(new LogicalBounds(0, 0, 600, 180));

            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(display));
            Assert.That(grid.GetCellText(0, 0), Is.EqualTo("external"));
            Assert.That(grid.HasPendingEdit, Is.False);
        }
    }

    [Test]
    public void DataGrid_virtualises_partial_edges_jumps_resize_and_a_pinned_draft()
    {
        const int rowCount = 100_000;
        const int editedRow = 50_000;
        var root = new UiRoot();
        var grid = new DataGrid([new DataGridColumn("Key", 120), new DataGridColumn("Value", 120)],
            Enumerable.Range(0, rowCount).Select(row => (IReadOnlyList<string>)[$"k{row}", $"v{row}"]));
        root.Add(grid);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareText: MeasureText, measureText: MeasureMetrics);
        LogicalBounds viewport = new(0, 0, 600, 320);
        coordinator.Update(viewport);

        Assert.That(grid.TestingRealisedRowCount, Is.EqualTo(9));
        Assert.That(grid.TestingRealisedCellControlCount, Is.EqualTo(18));
        Assert.That(grid.TestingMountedCellEditorCount, Is.Zero);

        grid.TestingRowsViewport.ScrollTo(16);
        coordinator.Update(viewport);
        Assert.That(grid.TestingVerticalOffset, Is.EqualTo(16).Within(0.01));
        Assert.That(grid.TryGetTestingRowElement(0, out UiElement? firstRow, out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(grid.TestingRowsViewport, out LogicalBounds rowsViewport, out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(firstRow!, out LogicalBounds firstBounds, out _), Is.True);
        Assert.That(firstBounds.Y, Is.EqualTo(rowsViewport.Y - 16).Within(0.01));
        Assert.That(grid.TryGetTestingCell(0, 0, out Control? firstCell, out _), Is.True);
        long firstCellToken = grid.TestingControlAttachment(firstCell!);
        Assert.That(coordinator.TryGetDisplayPlacement(firstCell!, out _, out LogicalBounds firstClip), Is.True);
        Assert.That(firstClip.Height, Is.GreaterThan(0));

        double middleOffset = editedRow * 32d + 16;
        grid.TestingRowsViewport.ScrollTo(middleOffset);
        coordinator.Update(viewport);
        Assert.That(grid.TestingVerticalOffset, Is.EqualTo(middleOffset).Within(0.01));
        Assert.That(grid.TestingRealisedRowCount, Is.LessThanOrEqualTo(11));
        Assert.That(grid.TryGetTestingCell(0, 0, out Control? offscreenCell, out _), Is.True);
        Assert.That(offscreenCell, Is.Null);
        Assert.That(grid.TryGetTestingRowElement(0, out _, out _), Is.False);
        Assert.That(grid.TryGetTestingRowElement(editedRow, out UiElement? editedRowElement, out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(editedRowElement!, out LogicalBounds editedBounds, out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(grid.TestingRowsViewport, out rowsViewport, out _), Is.True);
        Assert.That(editedBounds.Y, Is.EqualTo(rowsViewport.Y - 16).Within(0.01));

        Assert.That(grid.SelectCell(editedRow, 1, beginEdit: true), Is.True);
        TextBox editor = grid.GetFocusCellEditor(editedRow, 1)!;
        editor.Text = "draft";
        coordinator.Update(viewport);
        Focus(coordinator, editor);
        long editorAttachment = editor.AttachmentVersion;
        long draftIdentity = grid.GetCellRowIdentity(editedRow);

        grid.TestingRowsViewport.ScrollTo(90_000 * 32d);
        coordinator.Update(viewport);
        Assert.That(grid.TestingVerticalOffset, Is.EqualTo(90_000 * 32d).Within(0.01));
        Assert.That(grid.GetFocusCellEditor(editedRow, 1), Is.SameAs(editor));
        Assert.That(editor.AttachmentVersion, Is.EqualTo(editorAttachment));
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(editor));
        Assert.That(grid.TestingMountedCellEditorCount, Is.EqualTo(1));
        Assert.That(grid.TestingRealisedRowCount, Is.LessThanOrEqualTo(12));
        Assert.That(grid.TestingVerticalExtent, Is.EqualTo(rowCount * 32d).Within(0.01));
        Assert.That(grid.GetCellText(editedRow, 1), Is.EqualTo("v50000"));

        grid.TestingRowsViewport.ScrollTo(10_000 * 32d);
        coordinator.Update(viewport);
        Assert.That(grid.TestingVerticalOffset, Is.EqualTo(10_000 * 32d).Within(0.01));
        Assert.That(grid.TestingVerticalExtent, Is.EqualTo(rowCount * 32d).Within(0.01));
        Assert.That(grid.TryGetTestingRowElement(editedRow, out editedRowElement, out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(grid.TestingRowsViewport, out rowsViewport, out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(editedRowElement!, out _, out _), Is.False);

        grid.SetAllocatedHeight(46);
        coordinator.Update(viewport);
        Assert.That(grid.TestingRealisedRowCount, Is.EqualTo(1));
        Assert.That(grid.TestingVerticalExtent, Is.EqualTo(rowCount * 32d).Within(0.01));
        Assert.That(grid.GetFocusCellEditor(editedRow, 1), Is.SameAs(editor));

        grid.SetAllocatedHeight(100);
        coordinator.Update(viewport);
        Assert.That(grid.TestingRealisedRowCount, Is.LessThanOrEqualTo(7));
        Assert.That(grid.GetFocusCellEditor(editedRow, 1), Is.SameAs(editor));
        grid.TestingRowsViewport.ScrollTo(0);
        coordinator.Update(viewport);
        Assert.That(grid.GetFocusCellEditor(editedRow, 1), Is.SameAs(editor));
        Assert.That(grid.TestingMountedCellEditorCount, Is.EqualTo(1));

        grid.TestingRowsViewport.ScrollTo(0);
        coordinator.Update(viewport);
        Assert.That(grid.TryGetTestingCell(0, 0, out Control? recreatedCell, out _), Is.True);
        Assert.That(recreatedCell, Is.Not.Null);
        Assert.That(grid.TestingControlAttachment(recreatedCell!), Is.Not.EqualTo(firstCellToken));

        long firstIdentity = grid.GetCellRowIdentity(0);
        grid.RemoveRow(0);
        coordinator.Update(viewport);
        Assert.That(grid.GetFocusCellEditor(editedRow - 1, 1), Is.SameAs(editor));
        Assert.That(grid.TryGetTestingCellByIdentity(firstIdentity, 0, out _, out _), Is.False);
        Assert.That(grid.TestingDraftCell?.RowIdentity, Is.EqualTo(draftIdentity));

        grid.SetRows([["replacement", "value"]]);
        coordinator.Update(viewport);
        Assert.That(grid.HasPendingEdit, Is.False);
        Assert.That(grid.TryGetTestingCellByIdentity(draftIdentity, 1, out _, out _), Is.False);
        Assert.That(grid.TestingRealisedRowCount, Is.EqualTo(1));
    }

    [Test]
    public void DataGrid_refreshes_virtualised_tab_entry_when_scroll_crosses_row_boundary()
    {
        var root = new UiRoot();
        var grid = new DataGrid([new DataGridColumn("Value", 120)],
            Enumerable.Range(0, 100).Select(row => (IReadOnlyList<string>)[$"v{row}"]));
        root.Add(grid);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareText: MeasureText, measureText: MeasureMetrics);
        LogicalBounds viewport = new(0, 0, 600, 320);
        coordinator.Update(viewport);
        Assert.That(grid.SelectCell(50, 0, beginEdit: true), Is.True);
        TextBox draft = grid.GetFocusCellEditor(50, 0)!;
        grid.TestingRowsViewport.ScrollTo(31);
        coordinator.Update(viewport);
        Control firstAt31 = grid.GetFocusCellTarget(0, 0)!;
        Control secondAt31 = grid.GetFocusCellTarget(1, 0)!;
        Assert.That(firstAt31.IsTabStop, Is.True);
        Assert.That(secondAt31.IsTabStop, Is.False);
        int realisedAt31 = grid.TestingRealisedRowCount;

        grid.TestingRowsViewport.ScrollTo(33);
        coordinator.Update(viewport);
        Control firstAt33 = grid.GetFocusCellTarget(0, 0)!;
        Control secondAt33 = grid.GetFocusCellTarget(1, 0)!;

        Assert.That(firstAt33, Is.SameAs(firstAt31));
        Assert.That(secondAt33, Is.SameAs(secondAt31));
        Assert.That(firstAt33.IsTabStop, Is.False);
        Assert.That(secondAt33.IsTabStop, Is.True);
        Assert.That(grid.TestingRealisedRowCount, Is.EqualTo(realisedAt31));
        Assert.That(grid.GetFocusCellEditor(50, 0), Is.SameAs(draft));
        Assert.That(grid.TestingMountedCellEditorCount, Is.EqualTo(1));
        Assert.That(grid.SelectedCell, Is.EqualTo((50, 0)));
    }

    [Test]
    public void DataGrid_changed_realised_column_has_one_tab_stop_and_same_cell_selection_is_quiet()
    {
        var root = new UiRoot();
        var grid = new DataGrid([new DataGridColumn("First", 120), new DataGridColumn("Second", 120)], [["a", "b"]]);
        root.Add(grid);
        var cellTabStops = new Dictionary<Control, bool>(ReferenceEqualityComparer.Instance);
        var tabStopChanges = new List<(Control Cell, bool IsTabStop)>();
        int cellStateNotifications = 0;
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareText: MeasureText,
            measureText: MeasureMetrics, classifiedChanged: (node, kind) =>
            {
                if ((kind & UiChangeKind.State) == 0 || node is not Control control || !cellTabStops.ContainsKey(control)) return;
                cellStateNotifications++;
                bool current = control.IsTabStop;
                if (cellTabStops[control] != current)
                {
                    tabStopChanges.Add((control, current));
                    cellTabStops[control] = current;
                }
            });
        coordinator.Update(new LogicalBounds(0, 0, 600, 180));
        Control first = grid.GetFocusCellTarget(0, 0)!;
        Control second = grid.GetFocusCellTarget(0, 1)!;
        cellTabStops.Add(first, first.IsTabStop);
        cellTabStops.Add(second, second.IsTabStop);
        Assert.That(grid.SelectCell(0, 0), Is.True);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(first), Is.True);
        Assert.That(first.IsTabStop, Is.True);
        Assert.That(second.IsTabStop, Is.False);
        tabStopChanges.Clear();
        int beforeNavigation = cellStateNotifications;

        Assert.That(coordinator.DataGridKeyPressed(EditorKey.Right, shift: false, repeat: false), Is.True);

        Assert.That(grid.SelectedCell, Is.EqualTo((0, 1)));
        Assert.That(first.IsTabStop, Is.False);
        Assert.That(second.IsTabStop, Is.True);
        Assert.That(new[] { first, second }.Count(cell => cell.IsTabStop), Is.EqualTo(1));
        Assert.That(first.HasClass("datagrid-cell-selected"), Is.False);
        Assert.That(second.HasClass("datagrid-cell-selected"), Is.True);
        Assert.That(tabStopChanges, Is.EqualTo(new[] { (first, false), (second, true) }));
        Assert.That(cellStateNotifications, Is.GreaterThan(beforeNavigation));

        int afterNavigation = cellStateNotifications;
        Assert.That(grid.SelectCell(0, 1), Is.True);

        Assert.That(grid.SelectedCell, Is.EqualTo((0, 1)));
        Assert.That(first.IsTabStop, Is.False);
        Assert.That(second.IsTabStop, Is.True);
        Assert.That(first.HasClass("datagrid-cell-selected"), Is.False);
        Assert.That(second.HasClass("datagrid-cell-selected"), Is.True);
        Assert.That(cellStateNotifications, Is.EqualTo(afterNavigation),
            "reselecting the current mapped cell must not publish another cell-state change");
        Assert.That(tabStopChanges, Is.EqualTo(new[] { (first, false), (second, true) }));
    }

    [Test]
    public void DataGrid_refreshes_selected_draft_tab_stop_at_clamped_overscan_edge()
    {
        var root = new UiRoot();
        var grid = new DataGrid([new DataGridColumn("Value", 120)],
            Enumerable.Range(0, 100).Select(row => (IReadOnlyList<string>)[$"v{row}"]));
        root.Add(grid);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareText: MeasureText, measureText: MeasureMetrics);
        LogicalBounds viewport = new(0, 0, 600, 320);
        coordinator.Update(viewport);
        Assert.That(grid.SelectCell(99, 0, beginEdit: true), Is.True);
        TextBox draft = grid.GetFocusCellEditor(99, 0)!;
        grid.TestingRowsViewport.ScrollTo(2959);
        coordinator.Update(viewport);
        Control firstVisible = grid.GetFocusCellTarget(92, 0)!;
        Assert.That(firstVisible.IsTabStop, Is.True);
        Assert.That(draft.IsTabStop, Is.True);
        int realisedAt2959 = grid.TestingRealisedRowCount;

        grid.TestingRowsViewport.ScrollTo(2961);
        coordinator.Update(viewport);

        Assert.That(grid.TestingVerticalOffset, Is.EqualTo(2961).Within(0.01));
        Assert.That(grid.GetFocusCellTarget(92, 0), Is.SameAs(firstVisible));
        Assert.That(firstVisible.IsTabStop, Is.False);
        Assert.That(grid.GetFocusCellEditor(99, 0), Is.SameAs(draft));
        Assert.That(draft.IsTabStop, Is.True);
        Assert.That(grid.TestingRealisedRowCount, Is.EqualTo(realisedAt2959));
        Assert.That(grid.TestingMountedCellEditorCount, Is.EqualTo(1));
    }

    [Test]
    public void DataGrid_prepares_literal_long_idle_text_as_one_clipped_line()
    {
        string original = "A" + new string(' ', 4095) + "B";
        var root = new UiRoot();
        var grid = new DataGrid([new DataGridColumn("Value", 120)],
            Enumerable.Range(0, 100).Select(row => (IReadOnlyList<string>)[row == 90 ? original : $"v{row}"]));
        root.Add(grid);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareText: MeasureText, measureText: MeasureMetrics,
            prepareTextBox: PrepareTextBox);
        coordinator.Update(new LogicalBounds(0, 0, 600, 320));
        Assert.That(grid.GetFocusCellTarget(90, 0), Is.Null);
        grid.TestingRowsViewport.ScrollTo(90 * 32d);
        coordinator.Update(new LogicalBounds(0, 0, 90, 320));

        Control display = grid.GetFocusCellTarget(90, 0)!;
        ContentMeasurementContext context = new(MeasureText, MeasureMetrics, null, null, PrepareTextBox);
        ContentMeasurement measurement = display.MeasureContent(context, 24);
        PreparedTextLayout prepared = display.PrepareLayoutContent(context, 24)!;

        Assert.That(grid.GetCellText(90, 0), Is.EqualTo(original));
        Assert.That(prepared.Lines, Has.Count.EqualTo(1));
        Assert.That(prepared.Lines[0].Glyphs, Has.Count.EqualTo(original.Length));
        Assert.That(prepared.Lines[0].Glyphs.Count(glyph => glyph.Index == ' '), Is.EqualTo(4095));
        Assert.That(measurement.PreparedText?.Lines, Has.Count.EqualTo(1));
        Assert.That(coordinator.TryGetDisplayPlacement(display, out _, out _), Is.True);

        coordinator.Update(new LogicalBounds(0, 0, 640, 320));
        Assert.That(grid.GetFocusCellTarget(90, 0), Is.SameAs(display));
        Assert.That(grid.SelectCell(90, 0, beginEdit: true), Is.True);
        TextBox editor = grid.GetFocusCellEditor(90, 0)!;
        Assert.That(editor.Text, Is.EqualTo(original));
        editor.Text = original + "!";
        Assert.That(grid.TryCommitEdit(), Is.True);
        Assert.That(grid.GetCellText(90, 0), Is.EqualTo(original + "!"));
    }

    [Test]
    public void DataGrid_public_cancel_of_offscreen_focused_draft_reveals_the_idle_cell()
    {
        var root = new UiRoot();
        var grid = new DataGrid([new DataGridColumn("Value", 120)],
            Enumerable.Range(0, 10_000).Select(row => (IReadOnlyList<string>)[$"v{row}"]));
        root.Add(grid);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareText: MeasureText, measureText: MeasureMetrics);
        LogicalBounds viewport = new(0, 0, 600, 320);
        coordinator.Update(viewport);
        Assert.That(grid.SelectCell(50, 0, beginEdit: true), Is.True);
        TextBox editor = grid.GetFocusCellEditor(50, 0)!;
        Focus(coordinator, editor);

        grid.TestingRowsViewport.ScrollTo(9_000 * 32d);
        coordinator.Update(viewport);
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(editor));
        Assert.That(grid.GetFocusCellEditor(50, 0), Is.SameAs(editor));

        grid.CancelEdit();
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(editor));
        Assert.That(grid.TryGetDraftFocusHandoff(editor, out Control? offscreenTarget, out _), Is.True);
        coordinator.Update(viewport);

        Assert.That(grid.HasPendingEdit, Is.False);
        Assert.That(grid.TestingVerticalOffset, Is.EqualTo(50 * 32d).Within(0.01));
        Assert.That(coordinator.TryGetDisplayPlacement(grid.GetFocusCellTarget(50, 0)!, out _, out _), Is.True);
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(grid.GetFocusCellTarget(50, 0)));
        Assert.That(grid.TestingSelectedEditorFocused, Is.True);
    }

    [Test]
    public void DataGrid_reveals_an_offscreen_logical_selection_before_focusing_it()
    {
        var root = new UiRoot();
        var grid = new DataGrid([new DataGridColumn("Value", 120)],
            Enumerable.Range(0, 100).Select(row => (IReadOnlyList<string>)[row.ToString()]));
        root.Add(grid);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareText: MeasureText, measureText: MeasureMetrics);
        LogicalBounds viewport = new(0, 0, 600, 320);
        coordinator.Update(viewport);

        Assert.That(grid.SelectCell(50, 0), Is.True);
        grid.TestingRowsViewport.ScrollTo(0);
        coordinator.Update(viewport);
        Assert.That(grid.GetFocusCellTarget(50, 0), Is.Null);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.TryRequestFocus(grid, static () => true), Is.True);
        coordinator.Update(viewport);

        Control target = grid.GetFocusCellTarget(50, 0)!;
        Assert.That(grid.TestingVerticalOffset, Is.EqualTo(50 * 32d).Within(0.01));
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(target));
        Assert.That(coordinator.HasDataGridFocus, Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(target, out _, out _), Is.True);
    }

    [Test]
    public void DataGrid_tab_entry_reveals_the_selected_row_after_scrolling_it_offscreen()
    {
        var root = new UiRoot();
        var before = new Button("Before");
        before.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var grid = new DataGrid([new DataGridColumn("Value", 120)],
            Enumerable.Range(0, 100).Select(row => (IReadOnlyList<string>)[row.ToString()]));
        root.Add(before);
        root.Add(grid);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareText: MeasureText, measureText: MeasureMetrics);
        LogicalBounds viewport = new(0, 0, 600, 400);
        coordinator.Update(viewport);
        Focus(coordinator, before);

        Assert.That(grid.SelectCell(50, 0), Is.True);
        grid.TestingRowsViewport.ScrollTo(0);
        coordinator.Update(viewport);
        Assert.That(grid.GetFocusCellTarget(50, 0), Is.Null);

        Assert.That(coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, isRepeat: false, shift: false,
            control: false, alt: false, super: false), Is.True);

        Control selected = grid.GetFocusCellTarget(50, 0)!;
        Assert.That(grid.TestingVerticalOffset, Is.EqualTo(50 * 32d).Within(0.01));
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(selected));
        Assert.That(coordinator.HasDataGridFocus, Is.True);
    }

    [Test]
    public void DataGrid_tab_entry_reveals_row_zero_when_fresh_grid_is_scrolled_away()
    {
        var root = new UiRoot();
        var before = new Button("Before");
        before.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var grid = new DataGrid([new DataGridColumn("Value", 120)],
            Enumerable.Range(0, 100).Select(row => (IReadOnlyList<string>)[row.ToString()]));
        root.Add(before);
        root.Add(grid);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareText: MeasureText, measureText: MeasureMetrics);
        LogicalBounds viewport = new(0, 0, 600, 400);
        coordinator.Update(viewport);
        grid.TestingRowsViewport.ScrollTo(80 * 32d);
        coordinator.Update(viewport);
        Assert.That(grid.SelectedCell, Is.Null);
        Assert.That(grid.GetFocusCellTarget(0, 0), Is.Null);
        Control visibleAnchor = grid.GetFocusCellTarget(80, 0)!;
        Assert.That(visibleAnchor.IsTabStop, Is.True);
        Assert.That(visibleAnchor.HasClass("datagrid-cell-selected"), Is.False);
        Focus(coordinator, before);

        Assert.That(coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, isRepeat: false, shift: false,
            control: false, alt: false, super: false), Is.True);

        Assert.That(grid.SelectedCell, Is.EqualTo((0, 0)));
        Assert.That(grid.TestingVerticalOffset, Is.Zero.Within(0.01));
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(grid.GetFocusCellTarget(0, 0)));
    }

    [Test]
    public void DataGrid_f2_ignores_repeat_but_starts_edit_on_initial_press()
    {
        var (root, grid, coordinator) = CreateGrid(["first"], ["before"]);
        using (coordinator)
        {
            Assert.That(grid.SelectCell(0, 0), Is.True);
            coordinator.Update(new LogicalBounds(0, 0, 600, 180));
            Control display = grid.GetFocusCellTarget(0, 0)!;
            Focus(coordinator, display);
            Assert.That(grid.TestingMountedCellEditorCount, Is.Zero);

            Assert.That(coordinator.DataGridKeyPressed(EditorKey.F2, shift: false, repeat: true), Is.True);
            Assert.That(grid.HasPendingEdit, Is.False);
            Assert.That(coordinator.DataGridKeyPressed(EditorKey.F2, shift: false, repeat: false), Is.True);
            Assert.That(grid.HasPendingEdit, Is.True);
            Assert.That(grid.SelectedCell, Is.EqualTo((0, 0)));
            TextBox editor = grid.GetFocusCellEditor(0, 0)!;
            Assert.That(editor.Text, Is.EqualTo("before"));
            Assert.That(grid.TestingMountedCellEditorCount, Is.EqualTo(1));
        }
    }

    [Test]
    public void DataGrid_enter_focuses_the_new_editor_after_committed_placement()
    {
        var (root, grid, coordinator) = CreateGrid(["First", "Second"], ["before"]);
        using (coordinator)
        {
            coordinator.SetKeyboardFocus(true);
            LogicalBounds viewport = new(0, 0, 600, 180);
            coordinator.Update(viewport);
            Control display = grid.GetFocusCellTarget(0, 1)!;
            Assert.That(coordinator.TryGetDisplayPlacement(display, out LogicalBounds bounds, out _), Is.True);

            double x = bounds.X + bounds.Width / 2, y = bounds.Y + bounds.Height / 2;
            Assert.That(coordinator.PointerPressed(x, y), Is.True);
            coordinator.PointerReleased(x, y);
            Assert.That(grid.SelectedCell, Is.EqualTo((0, 1)));
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(display));

            Assert.That(coordinator.DataGridKeyPressed(EditorKey.Enter, shift: false, repeat: false), Is.True);
            coordinator.Update(viewport);

            TextBox editor = grid.GetFocusCellEditor(0, 1)!;
            Assert.That(grid.HasPendingEdit, Is.True);
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(editor));
            Assert.That(coordinator.HasDataGridFocus, Is.True);
            Assert.That(coordinator.TryGetDisplayPlacement(editor, out _, out _), Is.True);

            Assert.That(coordinator.EditorKeyPressed(EditorKey.SelectAll, shift: false, control: true,
                expectedTarget: editor), Is.True);
            coordinator.InputText("replacement");
            Assert.That(grid.TestingDraftText, Is.EqualTo("replacement"));
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(editor));
            Assert.That(coordinator.HasDataGridFocus, Is.True);
        }
    }

    [Test]
    public void DataGrid_enter_validation_rejection_keeps_draft_cell_and_keyboard_focus()
    {
        var (root, grid, coordinator) = CreateGrid(["Value"], ["before"]);
        using (coordinator)
        {
            bool rejected = false;
            grid.CellValidating += (_, args) => { rejected = true; args.Reject("Rejected draft."); };
            Assert.That(grid.SelectCell(0, 0, beginEdit: true), Is.True);
            coordinator.Update(new LogicalBounds(0, 0, 600, 180));
            TextBox editor = grid.GetFocusCellEditor(0, 0)!;
            Focus(coordinator, editor);
            editor.Text = "candidate";

            Assert.That(coordinator.DataGridKeyPressed(EditorKey.Enter, shift: false, repeat: false), Is.True);
            Assert.That(rejected, Is.True);
            Assert.That(grid.GetCellText(0, 0), Is.EqualTo("before"));
            Assert.That(grid.HasPendingEdit, Is.True);
            Assert.That(grid.TestingDraftText, Is.EqualTo("candidate"));
            Assert.That(grid.SelectedCell, Is.EqualTo((0, 0)));
            Assert.That(coordinator.HasDataGridFocus, Is.True);
        }
    }

    [Test]
    public void DataGrid_tab_commits_and_wraps_to_first_column_of_next_row()
    {
        var (root, grid, coordinator) = CreateGrid(["First", "Second"], ["a", "c"]);
        using (coordinator)
        {
            Assert.That(grid.SelectCell(0, 1, beginEdit: true), Is.True);
            coordinator.Update(new LogicalBounds(0, 0, 600, 220));
            Focus(coordinator, grid.GetFocusCellEditor(0, 1)!);
            grid.GetFocusCellEditor(0, 1)!.Text = "edited";

            Assert.That(coordinator.DataGridTabPressed(backwards: false), Is.True);
            Assert.That(grid.GetCellText(0, 1), Is.EqualTo("edited"));
            Assert.That(grid.SelectedCell, Is.EqualTo((1, 0)));
            Assert.That(grid.HasPendingEdit, Is.False);
            Assert.That(coordinator.HasDataGridFocus, Is.True);
        }
    }

    [Test]
    public void DataGrid_tab_from_final_cell_commits_then_yields_for_traversal()
    {
        var (root, grid, coordinator) = CreateGrid(["Value"], ["last"]);
        using (coordinator)
        {
            Assert.That(grid.SelectCell(0, 0, beginEdit: true), Is.True);
            coordinator.Update(new LogicalBounds(0, 0, 600, 180));
            Focus(coordinator, grid.GetFocusCellEditor(0, 0)!);
            grid.GetFocusCellEditor(0, 0)!.Text = "committed";

            Assert.That(coordinator.DataGridTabPressed(backwards: false), Is.False);
            Assert.That(grid.GetCellText(0, 0), Is.EqualTo("committed"));
            Assert.That(grid.HasPendingEdit, Is.False);
            Assert.That(grid.SelectedCell, Is.EqualTo((0, 0)));
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(grid.GetFocusCellTarget(0, 0)));
            Assert.That(grid.TestingSelectedEditorFocused, Is.True);
            Assert.That(coordinator.HasDataGridFocus, Is.True);
            Assert.That(grid.TestingMountedCellEditorCount, Is.Zero);
        }
    }

    [Test]
    public void DataGrid_tab_validation_rejection_keeps_the_pending_editor_selected()
    {
        var (root, grid, coordinator) = CreateGrid(["Value"], ["before"]);
        using (coordinator)
        {
            grid.CellValidating += (_, args) => args.Reject("Keep editing.");
            Assert.That(grid.SelectCell(0, 0, beginEdit: true), Is.True);
            coordinator.Update(new LogicalBounds(0, 0, 600, 180));
            TextBox editor = grid.GetFocusCellEditor(0, 0)!;
            Focus(coordinator, editor);
            editor.Text = "draft";

            Assert.That(coordinator.DataGridTabPressed(backwards: false), Is.True);
            Assert.That(grid.GetCellText(0, 0), Is.EqualTo("before"));
            Assert.That(grid.HasPendingEdit, Is.True);
            Assert.That(grid.TestingDraftText, Is.EqualTo("draft"));
            Assert.That(grid.SelectedCell, Is.EqualTo((0, 0)));
            Assert.That(coordinator.HasDataGridFocus, Is.True);
        }
    }

    [Test]
    public void Toolbar_right_navigation_skips_disabled_button_and_keeps_focus_in_group()
    {
        var (root, toolbar, buttons, coordinator) = CreateToolbar("First", "Unavailable", "Last");
        using (coordinator)
        {
            int[] clicks = new int[buttons.Length];
            for (int index = 0; index < buttons.Length; index++)
            {
                int capturedIndex = index;
                buttons[index].Click += (_, _) => clicks[capturedIndex]++;
            }
            buttons[1].IsEnabled = false;
            coordinator.Update(new LogicalBounds(0, 0, 480, 80));
            Focus(coordinator, buttons[0]);

            Assert.That(coordinator.ToolBarNavigationKeyPressed(EditorKey.Right, false, false, false, false, false), Is.True);
            coordinator.SpacePressed(isRepeat: false);
            coordinator.SpaceReleased();
            Assert.That(clicks, Is.EqualTo(new[] { 0, 0, 1 }));

            Assert.That(coordinator.ToolBarNavigationKeyPressed(EditorKey.Home, false, false, false, false, false), Is.True);
            coordinator.SpacePressed(isRepeat: false);
            coordinator.SpaceReleased();
            Assert.That(clicks, Is.EqualTo(new[] { 1, 0, 1 }));

            Assert.That(coordinator.ToolBarNavigationKeyPressed(EditorKey.End, false, false, false, false, false), Is.True);
            coordinator.SpacePressed(isRepeat: false);
            coordinator.SpaceReleased();
            Assert.That(clicks, Is.EqualTo(new[] { 1, 0, 2 }));
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Toolbar_space_release_does_not_click_disabled_or_detached_press_target(bool detach)
    {
        var (root, toolbar, buttons, coordinator) = CreateToolbar("Run", "Other");
        using (coordinator)
        {
            int clicks = 0;
            buttons[0].Click += (_, _) => clicks++;
            coordinator.Update(new LogicalBounds(0, 0, 360, 80));
            Focus(coordinator, buttons[0]);
            coordinator.SpacePressed(isRepeat: false);
            Assert.That(buttons[0].IsPressed, Is.True);

            if (detach) toolbar.Remove(buttons[0]);
            else buttons[0].IsEnabled = false;
            coordinator.SpaceReleased();

            Assert.That(clicks, Is.Zero);
            Assert.That(buttons[0].IsPressed, Is.False);
        }
    }

    private static (UiRoot Root, DataGrid Grid, ControlCoordinator Coordinator) CreateGrid(string[] headers, string[] values)
    {
        var root = new UiRoot();
        var grid = new DataGrid(headers.Select(header => new DataGridColumn(header, 120)),
            values.Select(value => (IReadOnlyList<string>)headers.Select((_, column) => headers.Length == 1 ? value : value + "-" + column).ToArray()));
        root.Add(grid);
        return (root, grid, new ControlCoordinator(root, static () => { }, prepareText: MeasureText, measureText: MeasureMetrics));
    }

    private static (UiRoot Root, ToolBar Toolbar, Button[] Buttons, ControlCoordinator Coordinator) CreateToolbar(params string[] captions)
    {
        var root = new UiRoot();
        var toolbar = new ToolBar();
        Button[] buttons = captions.Select(caption => new Button(caption)).ToArray();
        foreach (Button button in buttons)
        {
            toolbar.Add(button);
        }
        root.Add(toolbar);
        return (root, toolbar, buttons, new ControlCoordinator(root, static () => { }, prepareText: MeasureText, measureText: MeasureMetrics));
    }

    private static PreparedTextLayout MeasureText(string text, string? fontFamily, double fontSize, double availableWidth, FontWeight weight = FontWeight.Normal)
    {
        double advance = fontSize * 0.55;
        var glyphs = text.Select((character, index) => new PreparedGlyph(character, advance, 0, 0, 0,
            SourceCluster: index, LogicalFontSize: fontSize)).ToArray();
        double lineHeight = fontSize * 1.2;
        return new PreparedTextLayout(fontSize, availableWidth, lineHeight,
            [new PreparedTextLine(fontSize * 0.8, glyphs, lineHeight)]);
    }

    private static TextContentMetrics MeasureMetrics(string text, string? fontFamily, double fontSize, bool wrap,
        FontWeight weight = FontWeight.Normal, object? fontFamilyRequestIdentity = null)
    {
        double width = text.Length * fontSize * 0.55;
        return new TextContentMetrics(width, width, fontSize * 1.2);
    }

    private static TextEditorGeometry PrepareTextBox(string text, string? fontFamily, double fontSize, bool isPassword,
        FontWeight weight = FontWeight.Normal)
    {
        double advance = fontSize * 0.55, lineHeight = fontSize * 1.2;
        PreparedGlyph[] glyphs = text.Select((character, index) => new PreparedGlyph(character, advance, 0, 0, 0,
            SourceCluster: index, LogicalFontSize: fontSize)).ToArray();
        int[] boundaries = Enumerable.Range(0, text.Length + 1).ToArray();
        double[] positions = Enumerable.Range(0, text.Length + 1).Select(index => index * advance).ToArray();
        var line = new TextEditorLineGeometry(0, text.Length, text.Length, fontSize * 0.8,
            text.Length * advance, boundaries, positions, glyphs);
        return new TextEditorGeometry(fontSize, lineHeight, advance, [line]);
    }

    private static void Focus(ControlCoordinator coordinator, Control control)
    {
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(control), Is.True);
    }
}
