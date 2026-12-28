using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class DataGridBindingTests
{
    private static readonly UiWritableSourceProperty<RowModel, string> NameProperty = new(
        nameof(RowModel.Name), static row => row.Name, static (row, value) => row.Name = value);

    private static readonly UiWritableSourceProperty<Model, RowModel?> SelectedItemProperty = new(
        nameof(Model.SelectedItem), static model => model.SelectedItem, static (model, value) => model.SelectedItem = value);

    private static readonly UiWritableSourceProperty<Model, string?> SelectedKeyProperty = new(
        nameof(Model.SelectedKey), static model => model.SelectedKey, static (model, value) => model.SelectedKey = value);

    private static readonly UiWritableSourceProperty<PriceRow, decimal> PriceProperty = new(
        nameof(PriceRow.Price), static row => row.Price, static (row, value) => row.Price = value);

    private static readonly UiWritableSourceProperty<ThrowingPriceRow, decimal> ThrowingPriceProperty = new(
        nameof(ThrowingPriceRow.Price), static row => row.Price, static (row, value) => row.SetPrice(value));

    [Test]
    public void Bound_fixed_choice_rejects_invalid_formatted_model_updates()
    {
        var row = new RowModel("one", 1);
        var grid = new DataGrid([DataGridColumn.FixedChoice("Name", 180, ["one", "two"])], []);
        using DataGridBinding<RowModel> binding = UiBinding.BindItems(grid, [row],
            [DataGridColumnBinding<RowModel>.ReadOnly(NameProperty, static value => value)]);

        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("one"));
        Assert.Throws<ArgumentException>(() => row.Name = "outside choices");
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("one"));
    }

    [Test]
    public void Typed_rows_update_calculated_cells_and_follow_collection_moves_and_replacements()
    {
        var first = new RowModel("one", 3);
        var second = new RowModel("two", 4);
        var rows = new ObservableCollection<RowModel> { first, second };
        var grid = CreateGrid();
        using DataGridBinding<RowModel> binding = UiBinding.BindItems(grid, rows, Columns());

        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("one"));
        Assert.That(grid.GetCellText(0, 1), Is.EqualTo("3"));

        first.Name = "longer";
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("longer"));
        Assert.That(grid.GetCellText(0, 1), Is.EqualTo("6"));

        rows.Move(0, 1);
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("two"));
        Assert.That(grid.GetCellText(1, 0), Is.EqualTo("longer"));

        rows[0] = new RowModel("replacement", 7);
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("replacement"));
        Assert.That(grid.GetCellText(0, 1), Is.EqualTo("11"));
        Assert.Throws<InvalidOperationException>(() => grid.AddRow(["manual", "1"]));
        Assert.Throws<InvalidOperationException>(() => grid.SetCellText(0, 0, "manual"));
    }

    [Test]
    public void Offscreen_row_notifications_refresh_calculated_cells_before_the_row_is_revealed()
    {
        var rows = Enumerable.Range(0, 24)
            .Select(index => new RowModel($"row-{index}", index))
            .ToArray();
        DataGrid grid = CreateGrid();
        grid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        grid.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(120));
        using var root = new UiRoot();
        root.AddChild(grid);
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareText: MeasureText, measureText: MeasureMetrics);
        using DataGridBinding<RowModel> binding = UiBinding.BindItems(grid, rows, Columns());
        LogicalBounds viewport = new(0, 0, 420, 180);
        coordinator.Update(viewport);

        Assert.That(grid.SelectCell(20, 1), Is.True);
        grid.TestingRowsViewport.ScrollTo(0);
        coordinator.Update(viewport);
        Assert.That(grid.GetFocusCellTarget(20, 1), Is.Null,
            "The selected calculated cell is unmounted while its row is outside the DataGrid's bounded viewport.");

        RowModel offscreen = rows[20];
        offscreen.Name = "calculated after notification";

        Assert.That(grid.GetCellText(20, 0), Is.EqualTo("calculated after notification"));
        Assert.That(grid.GetCellText(20, 1), Is.EqualTo("29"));
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.TryRequestFocus(grid, static () => true), Is.True);
        coordinator.Update(viewport);

        Control revealedCell = grid.GetFocusCellTarget(20, 1)!;
        Assert.That(revealedCell, Is.Not.Null);
        Assert.That(coordinator.TryGetDisplayPlacement(revealedCell, out LogicalBounds bounds,
            out LogicalBounds clip), Is.True);
        Assert.That(bounds.Y, Is.GreaterThanOrEqualTo(clip.Y));
        Assert.That(bounds.Y + bounds.Height, Is.LessThanOrEqualTo(clip.Y + clip.Height));

        using ControlFrame frame = coordinator.Capture();
        CapturedControl cell = frame.DrawOrder.Single(item => ReferenceEquals(item.Origin, revealedCell));
        Assert.That(cell.Drawing, Is.TypeOf<PreparedLabelDrawing>());
        PreparedLabelDrawing drawing = (PreparedLabelDrawing)cell.Drawing!;
        PreparedTextLine line = drawing.Layout.Lines.Single();
        Assert.That(line.Glyphs.Select(glyph => (char)glyph.Index),
            Is.EqualTo("29"), "The remounted calculated cell draws the updated value.");
        Assert.That(line.LogicalAdvance(), Is.LessThanOrEqualTo(cell.ContentBounds.Width));
        Assert.That(line.LineHeight, Is.LessThanOrEqualTo(cell.ContentBounds.Height));

        LogicalBounds visibleCellBounds = cell.Bounds.Intersect(cell.Clip);
        Assert.That(visibleCellBounds.Width, Is.GreaterThan(0));
        Assert.That(visibleCellBounds.Height, Is.GreaterThan(0));
        Assert.That(visibleCellBounds, Is.EqualTo(cell.Bounds), "The remounted cell is wholly visible after focus reveal.");
    }

    [Test]
    public void Bound_edit_reports_a_setter_that_stored_then_threw_without_writing_again()
    {
        var row = new ThrowingPriceRow(1m);
        var model = new ThrowingGridModel([row]);
        var grid = new DataGrid([new DataGridColumn("Price", 120)], []) { Id = "price-grid" };
        var faults = new List<UiBindingFault>();
        using DataGridBinding<ThrowingPriceRow> binding = UiBinding.BindItemsOwned(grid, model,
            nameof(model.Rows), source => source.Rows,
            [DataGridColumnBinding<ThrowingPriceRow>.Editable(ThrowingPriceProperty,
                static value => value.ToString("F2", CultureInfo.InvariantCulture),
                static text => decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture,
                    out decimal value) ? (value, null) : (default, "Enter a price."))],
            rowKey: null, static () => true, faults.Add);
        using var root = new UiRoot();
        root.AddChild(grid);
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareText: MeasureText, measureText: MeasureMetrics);
        coordinator.Update(new LogicalBounds(0, 0, 420, 180));
        Assert.That(grid.SelectCell(0, 0, beginEdit: true), Is.True);
        TextBox editor = grid.GetFocusCellEditor(0, 0)!;
        Focus(coordinator, editor);
        editor.Text = "2.00";

        var failure = new InvalidOperationException("setter stored the price before failing");
        row.ThrowAfterStore = failure;

        Assert.That(Assert.Throws<InvalidOperationException>(() => grid.TryCommitEdit()), Is.SameAs(failure));
        Assert.That(row.Price, Is.EqualTo(2m));
        Assert.That(row.WriteCount, Is.EqualTo(1));
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("2.00"));
        Assert.That(grid.HasPendingEdit, Is.True);
        Assert.That(faults, Has.Count.EqualTo(1));
        Assert.That(faults[0].Error, Is.SameAs(failure));
        Assert.That(faults[0].TargetId, Is.EqualTo("price-grid"));
        Assert.That(faults[0].TargetType, Is.EqualTo(typeof(DataGrid)));
        Assert.That(faults[0].MemberName, Is.EqualTo(nameof(model.Rows)));
        Assert.That(faults[0].Direction, Is.EqualTo(UiBindingFaultDirection.TargetToModel));

        row.ThrowAfterStore = null;
        Assert.That(grid.TryCommitEdit(), Is.False,
            "The stored value no longer matches the value captured when this edit began.");
        Assert.That(row.WriteCount, Is.EqualTo(1));
        Assert.That(grid.HasPendingEdit, Is.True);
        Assert.That(coordinator.HandleFocusedKey(EditorKey.Escape, repeat: false, shift: false,
            control: false, alt: false, super: false, shortcut: false), Is.True);
        Assert.That(grid.HasPendingEdit, Is.False);
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("2.00"), "Escape restores the latest stored value.");
        Assert.That(row.WriteCount, Is.EqualTo(1));

        Assert.That(grid.SelectCell(0, 0, beginEdit: true), Is.True);
        editor = grid.GetFocusCellEditor(0, 0)!;
        Focus(coordinator, editor);
        editor.Text = "3.00";
        Assert.That(grid.TryCommitEdit(), Is.True);
        Assert.That(row.Price, Is.EqualTo(3m));
        Assert.That(row.WriteCount, Is.EqualTo(2));
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("3.00"));
        Assert.That(faults, Has.Count.EqualTo(1));
    }

    [Test]
    public void Keyed_rows_keep_key_selection_but_item_selection_tracks_object_replacement()
    {
        var original = new RowModel("same", 1);
        var rows = new ObservableCollection<RowModel> { original };
        var model = new Model { SelectedItem = original };
        DataGrid grid = CreateGrid();
        using DataGridBinding<RowModel> binding = UiBinding.BindItems(grid, rows, Columns(), static row => row.Key);
        using IDisposable selection = UiBinding.BindSelectedItem(binding, model, SelectedItemProperty);
        Assert.That(grid.TrySelectCell("same", 0), Is.True);

        var replacement = new RowModel("same", 2);
        rows[0] = replacement;

        Assert.That(grid.SelectedCell, Is.Null);
        Assert.That(model.SelectedItem, Is.Null);
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("same"));

        binding.Dispose();
        model.SelectedKey = "same";
        using DataGridBinding<RowModel> keyedBinding = UiBinding.BindItems(grid, rows, Columns(), static row => row.Key);
        using IDisposable keySelection = UiBinding.BindSelectedRowKey(keyedBinding, model, SelectedKeyProperty);
        Assert.That(grid.SelectedCell, Is.EqualTo((0, 0)));
        Assert.That(grid.TrySelectCell("next", 0), Is.False);
        var next = new RowModel("next", 5);
        rows.Add(next);
        Assert.That(grid.TrySelectCell("next", 0), Is.True);
        Assert.That(model.SelectedKey, Is.EqualTo("next"));
    }

    [Test]
    public void Typed_edit_commits_once_and_keeps_a_draft_when_the_model_changes_first()
    {
        var row = new RowModel("before", 1);
        DataGrid grid = CreateGrid();
        using DataGridBinding<RowModel> binding = UiBinding.BindItems(grid, [row], Columns());
        Assert.That(grid.SelectCell(0, 0, beginEdit: true), Is.True);
        TextBox editor = grid.GetFocusCellEditor(0, 0)!;
        editor.Text = "x";
        Assert.That(grid.TryCommitEdit(), Is.False);
        Assert.That(grid.HasPendingEdit, Is.True);
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("before"));

        editor.Text = " after ";

        var changes = new List<DataGridCellChangedEventArgs>();
        grid.CellChanged += (_, args) => changes.Add(args);
        int writesBeforeCommit = row.NameWrites;
        Assert.That(grid.TryCommitEdit(), Is.True);
        Assert.That(row.Name, Is.EqualTo("after"));
        Assert.That(row.NameWrites, Is.EqualTo(writesBeforeCommit + 1));
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("after"));
        Assert.That(changes, Has.Count.EqualTo(1));
        Assert.That(changes[0].NewText, Is.EqualTo("after"));

        Assert.That(grid.SelectCell(0, 0, beginEdit: true), Is.True);
        editor = grid.GetFocusCellEditor(0, 0)!;
        editor.Text = "draft";
        row.Name = "outside";
        Assert.That(grid.TryCommitEdit(), Is.False);
        Assert.That(grid.HasPendingEdit, Is.True);
        Assert.That(grid.TestingDraftText, Is.EqualTo("draft"));
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("outside"));
        grid.CancelEdit();
        binding.Dispose();

        var replacement = new RowModel("replacement", 1);
        var rows = new ObservableCollection<RowModel> { replacement };
        using DataGridBinding<RowModel> replacedBinding = UiBinding.BindItems(grid, rows, Columns());
        Assert.That(grid.SelectCell(0, 0, beginEdit: true), Is.True);
        editor = grid.GetFocusCellEditor(0, 0)!;
        editor.Text = "must not write";
        rows[0] = new RowModel("new row", 1);
        Assert.That(grid.TryCommitEdit(), Is.False);
        Assert.That(rows[0].Name, Is.EqualTo("new row"));
        Assert.That(grid.HasPendingEdit, Is.True);
        grid.CancelEdit();
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("new row"));
        Assert.That(grid.SelectCell(0, 0, beginEdit: true), Is.True);
        Assert.That(grid.HasPendingEdit, Is.True);
        replacedBinding.Dispose();
        Assert.That(grid.HasPendingEdit, Is.False);
        using DataGridBinding<RowModel> rebound = UiBinding.BindItems(grid, rows, Columns());
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("new row"));
    }

    [Test]
    public void Failed_initial_binding_does_not_cancel_an_existing_unbound_draft()
    {
        DataGrid grid = new([new DataGridColumn("Name", 180)], [["before"]]);
        Assert.That(grid.SelectCell(0, 0, beginEdit: true), Is.True);
        TextBox editor = grid.GetFocusCellEditor(0, 0)!;
        editor.Text = "draft";

        Assert.Throws<InvalidOperationException>(() => UiBinding.BindItems(grid,
            [new RowModel("source", 1)], [DataGridColumnBinding<RowModel>.ReadOnly(NameProperty, static value => value)]));
        Assert.That(grid.HasPendingEdit, Is.True);
        Assert.That(grid.TestingDraftText, Is.EqualTo("draft"));
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("before"));
    }

    [Test]
    public void Removed_unkeyed_row_can_return_and_finish_its_existing_draft()
    {
        var row = new RowModel("before", 1);
        var rows = new ObservableCollection<RowModel> { row };
        DataGrid grid = CreateGrid();
        using DataGridBinding<RowModel> binding = UiBinding.BindItems(grid, rows, Columns());
        Assert.That(grid.SelectCell(0, 0, beginEdit: true), Is.True);
        TextBox editor = grid.GetFocusCellEditor(0, 0)!;
        editor.Text = "returned";

        rows.Remove(row);
        Assert.That(grid.TryCommitEdit(), Is.False);
        Assert.That(grid.HasPendingEdit, Is.True);
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("before"));

        rows.Add(row);
        Assert.That(grid.TryCommitEdit(), Is.True);
        Assert.That(row.Name, Is.EqualTo("returned"));
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("returned"));
    }

    [Test]
    public void Selection_callback_disposal_does_not_resubscribe_remaining_rows()
    {
        var selected = new RowModel("selected", 1);
        var survivor = new RowModel("survivor", 2);
        var rows = new ObservableCollection<RowModel> { selected, survivor };
        DataGrid grid = CreateGrid();
        DataGridBinding<RowModel> binding = UiBinding.BindItems(grid, rows, Columns(), static row => row.Key);
        Assert.That(grid.TrySelectCell("selected", 0), Is.True);
        grid.SelectionChanged += (_, _) => binding.Dispose();

        rows.Remove(selected);

        Assert.That(selected.ListenerCount, Is.Zero);
        Assert.That(survivor.ListenerCount, Is.Zero);
        survivor.Name = "changed after detach";
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("survivor"));
    }

    [Test]
    public void Decimal_draft_compares_raw_values_and_Tab_hands_off_after_formatted_commit()
    {
        var first = new PriceRow(10.251m);
        var second = new PriceRow(3m);
        DataGrid grid = new([new DataGridColumn("Price", 120)], []);
        using var root = new UiRoot();
        root.AddChild(grid);
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareText: MeasureText, measureText: MeasureMetrics);
        using DataGridBinding<PriceRow> binding = UiBinding.BindItems(grid, [first, second], PriceColumns());
        LogicalBounds viewport = new(0, 0, 420, 180);
        coordinator.Update(viewport);

        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("10.25"));
        Assert.That(grid.SelectCell(0, 0, beginEdit: true), Is.True);
        TextBox editor = grid.GetFocusCellEditor(0, 0)!;
        Focus(coordinator, editor);
        editor.Text = "not a number";
        Assert.That(grid.TryCommitEdit(), Is.False);
        Assert.That(grid.HasPendingEdit, Is.True);

        first.Price = 10.254m;
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("10.25"));
        editor.Text = "10.254";
        Assert.That(grid.TryCommitEdit(), Is.False);
        Assert.That(grid.HasPendingEdit, Is.True);

        first.Price = 10.251m;
        editor.Text = "10.250";
        var changes = new List<DataGridCellChangedEventArgs>();
        grid.CellChanged += (_, args) => changes.Add(args);
        int writesBeforeCommit = first.Writes;
        Assert.That(coordinator.HandleFocusedKey(EditorKey.Tab, repeat: false, shift: false,
            control: false, alt: false, super: false, shortcut: false), Is.True);

        Assert.That(first.Price, Is.EqualTo(10.25m));
        Assert.That(first.Writes, Is.EqualTo(writesBeforeCommit + 1));
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("10.25"));
        Assert.That(changes, Is.Empty, "The committed and previous cell text are both 10.25, so the text-change event stays quiet.");
        Assert.That(grid.SelectedCell, Is.EqualTo((1, 0)));
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(grid.GetFocusCellTarget(1, 0)));
        Assert.That(grid.HasPendingEdit, Is.False);

        Assert.That(grid.SelectCell(1, 0, beginEdit: true), Is.True);
        editor = grid.GetFocusCellEditor(1, 0)!;
        Assert.That(coordinator.SetKeyboardTarget(editor), Is.True);
        editor.Text = "3.000";
        Assert.That(coordinator.HandleFocusedKey(EditorKey.Enter, repeat: false, shift: false,
            control: false, alt: false, super: false, shortcut: false), Is.True);
        Assert.That(grid.HasPendingEdit, Is.False);
        Assert.That(grid.GetCellText(1, 0), Is.EqualTo("3.00"));
    }

    [Test]
    public void Decimal_draft_committed_untouched_preserves_unrounded_model_value()
    {
        var price = new PriceRow(10.251m);
        DataGrid grid = new([new DataGridColumn("Price", 120)], []);
        using var root = new UiRoot();
        root.AddChild(grid);
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareText: MeasureText, measureText: MeasureMetrics);
        using DataGridBinding<PriceRow> binding = UiBinding.BindItems(grid, [price], PriceColumns());
        coordinator.Update(new LogicalBounds(0, 0, 420, 180));

        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("10.25"));
        Assert.That(grid.SelectCell(0, 0, beginEdit: true), Is.True);
        var changes = new List<DataGridCellChangedEventArgs>();
        grid.CellChanged += (_, args) => changes.Add(args);
        int writesBeforeCommit = price.Writes;

        Assert.That(grid.TryCommitEdit(), Is.True);

        Assert.That(price.Price, Is.EqualTo(10.251m));
        Assert.That(price.Writes, Is.EqualTo(writesBeforeCommit));
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("10.25"));
        Assert.That(changes, Is.Empty);
        Assert.That(grid.HasPendingEdit, Is.False);
    }

    [Test]
    public void Bound_edit_reports_the_pre_write_cell_after_its_row_moves_during_the_setter()
    {
        var first = new PriceRow(1m);
        var second = new PriceRow(2m);
        var rows = new ObservableCollection<PriceRow> { first, second };
        DataGrid grid = new([new DataGridColumn("Price", 120)], []);
        using var root = new UiRoot();
        root.AddChild(grid);
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareText: MeasureText, measureText: MeasureMetrics);
        using DataGridBinding<PriceRow> binding = UiBinding.BindItems(grid, rows, PriceColumns());
        coordinator.Update(new LogicalBounds(0, 0, 420, 180));

        Assert.That(grid.SelectCell(0, 0, beginEdit: true), Is.True);
        TextBox editor = grid.GetFocusCellEditor(0, 0)!;
        editor.Text = "3.00";
        first.AfterWrite = () => rows.Move(0, 1);
        var changes = new List<DataGridCellChangedEventArgs>();
        grid.CellChanged += (_, args) => changes.Add(args);

        Assert.That(grid.TryCommitEdit(), Is.True);

        Assert.That(rows[1], Is.SameAs(first));
        Assert.That(first.Price, Is.EqualTo(3m));
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("2.00"));
        Assert.That(grid.GetCellText(1, 0), Is.EqualTo("3.00"));
        Assert.That(changes, Has.Count.EqualTo(1));
        Assert.That(changes[0].Row, Is.EqualTo(1));
        Assert.That(changes[0].OldText, Is.EqualTo("1.00"));
        Assert.That(changes[0].NewText, Is.EqualTo("3.00"));
    }

    [Test]
    public void Canonical_typed_edit_hands_focus_to_the_cell_clicked_after_the_editor()
    {
        var first = new PriceRow(1.25m);
        var second = new PriceRow(3m);
        DataGrid grid = new([new DataGridColumn("Price", 120)], []);
        using var root = new UiRoot();
        root.AddChild(grid);
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareText: MeasureText, measureText: MeasureMetrics);
        using DataGridBinding<PriceRow> binding = UiBinding.BindItems(grid, [first, second], PriceColumns());
        LogicalBounds viewport = new(0, 0, 420, 180);
        coordinator.Update(viewport);

        Assert.That(grid.SelectCell(0, 0, beginEdit: true), Is.True);
        TextBox editor = grid.GetFocusCellEditor(0, 0)!;
        Focus(coordinator, editor);
        editor.Text = "1.250";
        Control nextCell = grid.GetFocusCellTarget(1, 0)!;
        Assert.That(coordinator.TryGetDisplayPlacement(nextCell, out LogicalBounds bounds, out LogicalBounds clip), Is.True);
        double x = Math.Max(bounds.X, clip.X) + Math.Min(bounds.Width, clip.Width) / 2;
        double y = Math.Max(bounds.Y, clip.Y) + Math.Min(bounds.Height, clip.Height) / 2;

        Assert.That(coordinator.PointerPressed(x, y), Is.True);
        coordinator.PointerReleased(x, y);

        Assert.That(first.Price, Is.EqualTo(1.25m));
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("1.25"));
        Assert.That(grid.SelectedCell, Is.EqualTo((1, 0)));
        Assert.That(grid.HasPendingEdit, Is.False);
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(nextCell));
    }

    private static IReadOnlyList<DataGridColumnBinding<RowModel>> Columns() =>
    [
        DataGridColumnBinding<RowModel>.Editable(NameProperty, static value => value,
            static text => (text.Trim(), text.Length < 2 ? "Use at least two characters." : null)),
        DataGridColumnBinding<RowModel>.ReadOnly(
            new UiSourceProperty<RowModel, int>("NameLength", static row => row.Name.Length),
            static value => value.ToString(System.Globalization.CultureInfo.InvariantCulture))
    ];

    private static DataGrid CreateGrid() => new(
        [new DataGridColumn("Name", 180), new DataGridColumn("Length", 80)], []);

    private static IReadOnlyList<DataGridColumnBinding<PriceRow>> PriceColumns() =>
    [
        DataGridColumnBinding<PriceRow>.Editable(PriceProperty,
            static value => value.ToString("F2", CultureInfo.InvariantCulture),
            static text => decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal value)
                ? (value, null) : (default, "Enter a price.") )
    ];

    private static PreparedTextLayout MeasureText(string text, string? fontFamily, double fontSize,
        double availableWidth, FontWeight weight = default, TextSpacing spacing = default)
    {
        double advance = fontSize * 0.55;
        var glyphs = text.Select((character, index) => new PreparedGlyph(character, advance, 0, 0, 0,
            SourceCluster: index, LogicalFontSize: fontSize)).ToArray();
        double lineHeight = fontSize * 1.2;
        return new PreparedTextLayout(fontSize, availableWidth, lineHeight,
            [new PreparedTextLine(fontSize * 0.8, glyphs, lineHeight)]);
    }

    private static TextContentMetrics MeasureMetrics(string text, string? fontFamily, double fontSize, bool wrap,
        FontWeight weight = default, object? fontFamilyRequestIdentity = null, bool includeBaseline = false, TextSpacing spacing = default)
    {
        double width = text.Length * fontSize * 0.55;
        return new TextContentMetrics(width, width, fontSize * 1.2);
    }

    private static void Focus(ControlCoordinator coordinator, Control control)
    {
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(control), Is.True);
    }

    private sealed class Model : INotifyPropertyChanged
    {
        private RowModel? _selectedItem;
        private string? _selectedKey;
        public event PropertyChangedEventHandler? PropertyChanged;
        public RowModel? SelectedItem
        {
            get => _selectedItem;
            set
            {
                if (ReferenceEquals(_selectedItem, value)) return;
                _selectedItem = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedItem)));
            }
        }
        public string? SelectedKey
        {
            get => _selectedKey;
            set
            {
                if (StringComparer.Ordinal.Equals(_selectedKey, value)) return;
                _selectedKey = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedKey)));
            }
        }
    }

    private sealed class RowModel(string name, int count) : INotifyPropertyChanged
    {
        private string _name = name;
        private PropertyChangedEventHandler? _propertyChanged;
        internal int NameWrites { get; private set; }
        internal int ListenerCount => _propertyChanged?.GetInvocationList().Length ?? 0;
        public event PropertyChangedEventHandler? PropertyChanged
        {
            add => _propertyChanged += value;
            remove => _propertyChanged -= value;
        }
        public string Key { get; } = name;
        public string Name
        {
            get => _name;
            set
            {
                if (StringComparer.Ordinal.Equals(_name, value)) return;
                NameWrites++;
                _name = value;
                _propertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
            }
        }
        public int Count { get; } = count;
    }

    private sealed class PriceRow(decimal price) : INotifyPropertyChanged
    {
        private decimal _price = price;
        internal int Writes { get; private set; }
        internal Action? AfterWrite { get; set; }
        public event PropertyChangedEventHandler? PropertyChanged;
        public decimal Price
        {
            get => _price;
            set
            {
                if (_price == value) return;
                Writes++;
                _price = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Price)));
                AfterWrite?.Invoke();
            }
        }
    }

    private sealed class ThrowingGridModel(IReadOnlyList<ThrowingPriceRow> rows) : INotifyPropertyChanged
    {
        public IReadOnlyList<ThrowingPriceRow> Rows { get; } = rows;
        public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
    }

    private sealed class ThrowingPriceRow(decimal price)
    {
        public decimal Price { get; private set; } = price;
        public int WriteCount { get; private set; }
        public Exception? ThrowAfterStore { get; set; }

        public void SetPrice(decimal value)
        {
            WriteCount++;
            Price = value;
            if (ThrowAfterStore is { } failure) throw failure;
        }
    }
}
