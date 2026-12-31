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
    public void DataGrid_cell_text_replacement_captures_fresh_prepared_glyphs()
    {
        var (root, grid, coordinator) = CreateGrid(["Value"], ["before"]);
        using (coordinator)
        {
            var viewport = new LogicalBounds(0, 0, 600, 180);
            coordinator.Update(viewport);
            Control cellElement = grid.GetFocusCellTarget(0, 0)!;
            grid.SetCellText(0, 0, "after!");
            coordinator.Update(viewport);

            ControlFrame actual = coordinator.Capture();
            CapturedControl actualCell = actual.Controls.Single(control =>
                control.Drawing is PreparedLabelDrawing && ReferenceEquals(control.Origin, cellElement));
            uint[] actualGlyphs = ((PreparedLabelDrawing)actualCell.Drawing!).Layout.Lines
                .SelectMany(line => line.Glyphs).Select(glyph => glyph.Index).ToArray();

            root.UpdateLayout();
            coordinator.Update(viewport);
            CapturedControl forcedCell = coordinator.Capture().Controls.Single(control =>
                control.Drawing is PreparedLabelDrawing && ReferenceEquals(control.Origin, cellElement));
            Assert.That(actualGlyphs, Is.EqualTo(((PreparedLabelDrawing)forcedCell.Drawing!).Layout.Lines
                .SelectMany(line => line.Glyphs).Select(glyph => glyph.Index)));
            Assert.That(actualGlyphs, Is.EqualTo("after!".Select(character => (uint)character)));
        }
    }

    [Test]
    public void DataGrid_owns_wheel_over_current_private_parts_and_keeps_bar_default()
    {
        var rows = Enumerable.Range(0, 20).Select(index => $"row-{index}").ToArray();
        var (root, grid, coordinator) = CreateGrid(["First", "Second"], rows);
        using (coordinator)
        {
            var viewport = new LogicalBounds(0, 0, 260, 160);
            grid.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(190));
            grid.SetAllocatedHeight(120);
            coordinator.Update(viewport);

            Assert.That(grid.TryGetTestingHeader(0, out Label? header), Is.True);
            Assert.That(grid.TryGetTestingCell(0, 0, out Control? cell, out _), Is.True);
            Assert.That(grid.TryGetTestingRowElement(0, out UiElement? rowSurface, out _), Is.True);
            Assert.That(header, Is.Not.Null);
            Assert.That(cell, Is.Not.Null);
            Assert.That(rowSurface, Is.Not.Null);
            Assert.That(grid.OwnsPointerWheelPart(header!), Is.True);
            Assert.That(grid.OwnsPointerWheelPart(cell!), Is.True);
            Assert.That(grid.OwnsPointerWheelPart(rowSurface!), Is.True);
            Assert.That(grid.OwnsPointerWheelPart(grid.TestingRowsViewport), Is.True);

            ScrollBar verticalBar = UiNode.EnumerateAllElements(grid).OfType<ScrollBar>()
                .Single(bar => bar.Orientation == ScrollBarOrientation.Vertical);
            Assert.That(grid.OwnsPointerWheelPart(verticalBar), Is.True);
            int gridOffers = 0;
            int barOffers = 0;
            UiPointerWheelEventArgs? lastOffer = null;
            bool handleOffer = true;
            grid.PointerWheel += (_, args) =>
            {
                gridOffers++;
                lastOffer = args;
                args.Handled = handleOffer;
            };
            verticalBar.PointerWheel += (_, _) => barOffers++;

            Assert.That(coordinator.TryGetDisplayPlacement(header!, out LogicalBounds headerBounds, out _), Is.True);
            double headerX = headerBounds.X + headerBounds.Width / 2;
            double headerY = headerBounds.Y + headerBounds.Height / 2;
            Assert.That(root.TryGetLayoutBounds(grid, out LayoutBox gridBox), Is.True);
            LogicalBounds gridContent = gridBox.ContentBox;
            coordinator.PointerWheelDistance(headerX, headerY, 0, 12, control: true);

            Assert.That(gridOffers, Is.EqualTo(1));
            Assert.That(lastOffer, Is.Not.Null);
            UiPointerWheelEventArgs offer = lastOffer!;
            Assert.That(offer.X, Is.EqualTo(headerX - gridContent.X).Within(0.01));
            Assert.That(offer.Y, Is.EqualTo(headerY - gridContent.Y).Within(0.01));

            Assert.That(coordinator.TryGetDisplayPlacement(verticalBar, out LogicalBounds barBounds, out _), Is.True);
            double barX = barBounds.X + barBounds.Width / 2;
            double barY = barBounds.Y + barBounds.Height / 2;
            double initialOffset = grid.TestingVerticalOffset;
            coordinator.PointerWheelDistance(barX, barY, 0, 12, control: true);
            coordinator.Update(viewport);

            Assert.That(gridOffers, Is.EqualTo(2));
            Assert.That(barOffers, Is.Zero, "The grid gets the single public event over its private scrollbar.");
            Assert.That(grid.TestingVerticalOffset, Is.EqualTo(initialOffset),
                "A handled grid offer stops the scrollbar's default action.");

            handleOffer = false;
            coordinator.PointerWheelDistance(barX, barY, 0, 12, control: true);
            coordinator.Update(viewport);
            Assert.That(gridOffers, Is.EqualTo(3));
            Assert.That(barOffers, Is.Zero);
            Assert.That(grid.TestingVerticalOffset, Is.EqualTo(initialOffset + 12),
                "An unhandled offer keeps the original scrollbar action.");

            Assert.That(grid.SelectCell(0, 1, beginEdit: true), Is.True);
            Control editor = grid.GetFocusCellTarget(0, 1)!;
            Assert.That(grid.OwnsPointerWheelPart(editor), Is.True);
            grid.CancelEdit();
            Assert.That(grid.OwnsPointerWheelPart(editor), Is.False,
                "A replaced editor is no longer a current private part.");

            var independent = new UiElement();
            root.AddChild(independent);
            Assert.That(grid.OwnsPointerWheelPart(independent), Is.False);

            var headerChild = new UiElement();
            header!.AddChild(headerChild);
            Assert.That(grid.OwnsPointerWheelPart(headerChild), Is.False,
                "An application child of the generated label remains independently owned.");
        }
    }

    [Test]
    public void DataGrid_owns_closed_choice_wheel_before_an_outside_composite_and_rechecks_replacement()
    {
        var root = new UiRoot();
        var grid = new DataGrid([DataGridColumn.FixedChoice("Status", 160, ["New", "Sent"])], [["New"]]);
        var outside = new OutsideWheelOwner();
        outside.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        outside.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(220));
        outside.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(140));
        grid.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(200));
        grid.SetAllocatedHeight(120);
        outside.AddChild(grid);
        root.AddChild(outside);
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareText: MeasureText, measureText: MeasureMetrics);
        coordinator.Update(new LogicalBounds(0, 0, 220, 140));

        Assert.That(grid.SelectCell(0, 0, beginEdit: true), Is.True);
        var choice = (DropDownList)grid.GetFocusCellTarget(0, 0)!;
        Assert.That(choice.HasOpenInteraction, Is.False, "The choice remains closed during wheel dispatch.");
        outside.ClaimedPart = choice;

        int gridOffers = 0;
        int outsideOffers = 0;
        bool cancelEdit = false;
        grid.PointerWheel += (_, args) =>
        {
            gridOffers++;
            if (cancelEdit) grid.CancelEdit();
            else args.Handled = true;
        };
        outside.PointerWheel += (_, _) => outsideOffers++;
        coordinator.Update(new LogicalBounds(0, 0, 220, 140));

        Assert.That(coordinator.TryGetDisplayPlacement(choice, out LogicalBounds choiceBounds, out _), Is.True);
        double x = choiceBounds.X + choiceBounds.Width / 2;
        double y = choiceBounds.Y + choiceBounds.Height / 2;
        coordinator.PointerWheelDistance(x, y, 0, 12, control: true);
        Assert.That(gridOffers, Is.EqualTo(1), "The nearest grid owns the generated closed-choice editor hit.");
        Assert.That(outsideOffers, Is.Zero, "The outer composite also claims the hit but is farther away.");
        Assert.That(choice.HasOpenInteraction, Is.False);

        cancelEdit = true;
        coordinator.PointerWheelDistance(x, y, 0, 12, control: true);
        Assert.That(gridOffers, Is.EqualTo(2));
        Assert.That(outsideOffers, Is.Zero);
        Assert.That(grid.HasPendingEdit, Is.False, "The unhandled callback retires the original editor.");
        Assert.That(choice.IsDisposed, Is.True);
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("New"));
    }

    [Test]
    public void DataGrid_boolean_and_fixed_choice_columns_edit_one_validated_string_draft()
    {
        string[] choices = ["New", "Sent"];
        var grid = new DataGrid(
            [new DataGridColumn("Name", 120), DataGridColumn.CheckBox("Enabled", 80),
                DataGridColumn.FixedChoice("Status", 120, choices)],
            [["Ada", "false", "New"]]);
        choices[0] = "Changed after construction";
        var root = new UiRoot();
        root.AddChild(grid);
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareText: MeasureText, measureText: MeasureMetrics);
        coordinator.SetKeyboardFocus(true);
        coordinator.Update(new LogicalBounds(0, 0, 400, 180));

        int validations = 0;
        int changes = 0;
        bool rejectSent = true;
        grid.CellValidating += (_, args) =>
        {
            validations++;
            if (rejectSent && args.DraftText == "Sent") args.Reject("Choose a different status.");
        };
        grid.CellChanged += (_, _) => changes++;

        Assert.That(grid.SelectCell(0, 1), Is.True);
        Assert.That(grid.GetCellText(0, 1), Is.EqualTo("false"));
        Assert.That(grid.SelectCell(0, 1, beginEdit: true), Is.True);
        Assert.That(grid.TestingMountedCellEditorCount, Is.EqualTo(1));
        CheckBox checkboxEditor = (CheckBox)grid.GetFocusCellTarget(0, 1)!;
        Focus(coordinator, checkboxEditor);
        coordinator.SpacePressed(isRepeat: false);
        Assert.That(checkboxEditor.IsInputPressPressed, Is.True);
        coordinator.SpaceReleased();
        Assert.That(checkboxEditor.IsInputPressPressed, Is.False);
        Assert.That(grid.GetCellText(0, 1), Is.EqualTo("false"));
        Assert.That(grid.TestingDraftText, Is.EqualTo("true"));
        Assert.That(validations, Is.Zero);
        Assert.That(changes, Is.Zero);
        Assert.That(grid.TryCommitEdit(), Is.True);
        Assert.That(grid.GetCellText(0, 1), Is.EqualTo("true"));
        Assert.That(grid.TestingMountedCellEditorCount, Is.Zero);
        Assert.That(changes, Is.EqualTo(1));

        Assert.That(grid.SelectCell(0, 2, beginEdit: true), Is.True);
        Assert.That(grid.TestingMountedCellEditorCount, Is.EqualTo(1));
        Assert.That(coordinator.TryRequestFocus(grid, static () => true), Is.True);
        var dropDown = (DropDownList)grid.GetFocusCellTarget(0, 2)!;
        Assert.That(dropDown.Options.Select(option => option.Text), Is.EqualTo(new[] { "New", "Sent" }));
        Assert.That(dropDown.SelectedIndex, Is.Zero);
        dropDown.SelectedIndex = 1;
        Assert.That(grid.GetCellText(0, 2), Is.EqualTo("New"));
        Assert.That(grid.TestingDraftText, Is.EqualTo("Sent"));
        Assert.That(validations, Is.EqualTo(1));
        Assert.That(changes, Is.EqualTo(1));
        Assert.That(grid.TryCommitEdit(), Is.False);
        Assert.That(grid.HasPendingEdit, Is.True);
        Assert.That(grid.GetCellText(0, 2), Is.EqualTo("New"));
        Assert.Throws<ArgumentException>(() => grid.SetRows([["Grace", "true", "Unknown"]]));
        Assert.Throws<ArgumentException>(() => grid.AddRow(["Grace", "yes", "Sent"]));
        Assert.Throws<ArgumentException>(() => grid.SetCellText(0, 2, "Unknown"));
        Assert.Throws<ArgumentException>(() => grid.TrySetKeyedRows(
            [new DataGridKeyedRow("row-1", ["Grace", "true", "Unknown"])]));
        Assert.That(grid.HasPendingEdit, Is.True);
        Assert.That(grid.TestingDraftText, Is.EqualTo("Sent"));
        Assert.That(grid.GetCellText(0, 2), Is.EqualTo("New"));
        Assert.That(grid.RowCount, Is.EqualTo(1));

        rejectSent = false;
        dropDown.SelectedIndex = 0;
        Assert.That(grid.TestingDraftText, Is.EqualTo("New"));
        Assert.That(grid.TryCommitEdit(), Is.True);
        Assert.That(grid.GetCellText(0, 2), Is.EqualTo("New"));
        Assert.That(grid.TestingMountedCellEditorCount, Is.Zero);
        Assert.That(validations, Is.EqualTo(3));
        Assert.That(changes, Is.EqualTo(1));

        Assert.Throws<ArgumentException>(() => grid.SetCellText(0, 1, "yes"));
        Assert.Throws<ArgumentException>(() => grid.SetCellText(0, 2, "Unknown"));
        Assert.That(grid.GetCellText(0, 1), Is.EqualTo("true"));
        Assert.That(grid.GetCellText(0, 2), Is.EqualTo("New"));

        Assert.That(grid.SelectCell(0, 2, beginEdit: true), Is.True);
        var firstReopenedChoice = (DropDownList)grid.GetFocusCellTarget(0, 2)!;
        Assert.That(firstReopenedChoice.SelectedIndex, Is.Zero);
        grid.CancelEdit();
        Assert.That(grid.HasPendingEdit, Is.False);

        Assert.That(grid.SelectCell(0, 2, beginEdit: true), Is.True);
        var secondReopenedChoice = (DropDownList)grid.GetFocusCellTarget(0, 2)!;
        Assert.That(secondReopenedChoice.SelectedIndex, Is.Zero);
        grid.CancelEdit();
    }

    [Test]
    public void DataGrid_idle_boolean_cell_uses_checkbox_drawing_and_checked_theme_state()
    {
        RgbaColor checkedMark = new(19, 137, 211, byte.MaxValue);
        RgbColor face = new(239, 241, 245);
        RgbColor edge = new(47, 61, 78);
        RgbColor checkedArtworkMark = new(153, 72, 194);
        RgbColor disabledArtworkMark = new(105, 112, 121);
        const double markerSize = 24;
        var root = new UiRoot();
        root.SetStyleSheets([new StyleSheet(
        [
            new StyleRule("input.gubb-choice:checked:enabled",
                new StyleDeclaration<RgbaColor>(StyleProperties.Color,
                    StyleValue<RgbaColor>.From(checkedMark))),
            new StyleRule("input.gubb-choice:checked:enabled",
                new StyleDeclaration<double>(StyleProperties.ChoiceMarkerSize, StyleValue<double>.From(markerSize))),
            new StyleRule("input.gubb-choice:checked:enabled",
                new StyleDeclaration<RgbColor?>(StyleProperties.ChoiceFaceColor, StyleValue<RgbColor?>.From(face)),
                new StyleDeclaration<RgbColor?>(StyleProperties.ChoiceEdgeColor, StyleValue<RgbColor?>.From(edge)),
                new StyleDeclaration<RgbColor?>(StyleProperties.ChoiceMarkColor,
                    StyleValue<RgbColor?>.From(checkedArtworkMark))),
            new StyleRule("input.gubb-choice:disabled",
                new StyleDeclaration<RgbColor?>(StyleProperties.ChoiceMarkColor,
                    StyleValue<RgbColor?>.From(disabledArtworkMark)))
        ])]);
        var grid = new DataGrid([DataGridColumn.CheckBox("Enabled", 100)], [["false"]]);
        root.AddChild(grid);
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareText: MeasureText, measureText: MeasureMetrics);
        coordinator.Update(new LogicalBounds(0, 0, 240, 160));

        Control display = grid.GetFocusCellTarget(0, 0)!;
        Assert.That(display.HasClass("gubb-choice"), Is.True);
        Assert.That(grid.SelectCell(0, 0), Is.True);
        coordinator.Update(new LogicalBounds(0, 0, 240, 160));
        Assert.That(display.HasClass("datagrid-cell-selected"), Is.True);
        var uncheckedDrawing = (CheckBoxDrawing)display.CaptureDrawing();
        Assert.That(uncheckedDrawing.IsChecked, Is.False);

        grid.SetCellText(0, 0, "true");
        coordinator.Update(new LogicalBounds(0, 0, 240, 160));
        Assert.That(display.CheckedSelectorState, Is.True);
        Assert.That(display.TryGetEffectiveStyle(StyleProperties.Color,
            out EffectiveStyle<RgbaColor> colourStyle), Is.True);
        Assert.That(colourStyle.Value, Is.EqualTo(checkedMark));
        var checkedDrawing = (CheckBoxDrawing)display.CaptureDrawing();
        Assert.That(checkedDrawing.IsChecked, Is.True);
        Assert.That(checkedDrawing.Foreground, Is.EqualTo(checkedMark));
        Assert.That(checkedDrawing.MarkerSize, Is.EqualTo(markerSize));
        Assert.That(checkedDrawing.ChoiceArtwork?.Face, Is.EqualTo(face));
        Assert.That(checkedDrawing.ChoiceArtwork?.Edge, Is.EqualTo(edge));
        Assert.That(checkedDrawing.ChoiceArtwork?.Mark, Is.EqualTo(checkedArtworkMark));

        grid.IsEnabled = false;
        coordinator.Update(new LogicalBounds(0, 0, 240, 160));
        var disabledDrawing = (CheckBoxDrawing)display.CaptureDrawing();
        Assert.That(disabledDrawing.IsChecked, Is.True);
        Assert.That(disabledDrawing.ChoiceArtwork?.Mark, Is.EqualTo(disabledArtworkMark));
    }

    [Test]
    public void DataGrid_keyed_reveal_scrolls_both_viewports_without_changing_focus_or_selection()
    {
        var root = new UiRoot();
        var grid = new DataGrid(
            [new DataGridColumn("First", 120), new DataGridColumn("Second", 120)],
            []);
        grid.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(200));
        grid.SetAllocatedHeight(120);

        DataGridKeyedRow[] rows = Enumerable.Range(0, 30)
            .Select(index => new DataGridKeyedRow(
                $"row-{index}",
                [$"first-{index}", $"second-{index}"]))
            .ToArray();
        Assert.That(grid.TrySetKeyedRows(rows), Is.True);

        root.AddChild(grid);
        using var coordinator = new ControlCoordinator(
            root, static () => { }, prepareText: MeasureText, measureText: MeasureMetrics);
        coordinator.SetKeyboardFocus(true);
        coordinator.Update(new LogicalBounds(0, 0, 260, 180));

        Control firstCell = grid.GetFocusCellTarget(0, 0)!;
        Focus(coordinator, firstCell);
        Assert.That(grid.TrySelectCell("row-0", 0), Is.True);

        Assert.That(grid.TryRevealCell("row-25", 1), Is.True);
        coordinator.Update(new LogicalBounds(0, 0, 260, 180));
        coordinator.Update(new LogicalBounds(0, 0, 260, 180));
        coordinator.Update(new LogicalBounds(0, 0, 260, 180));

        Assert.That(grid.TestingVerticalOffset, Is.GreaterThan(0));
        Assert.That(grid.TestingHorizontalOffset, Is.GreaterThan(0));
        Assert.That(grid.TryGetTestingCell(25, 1, out Control? revealedCell, out _), Is.True);
        Assert.That(revealedCell, Is.Not.Null);
        Assert.That(grid.TryGetTestingHeader(1, out Label? header), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(revealedCell!, out LogicalBounds cellBounds, out _, requireEnabled: false), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(header!, out LogicalBounds headerBounds, out _, requireEnabled: false), Is.True);
        Assert.That(cellBounds.X, Is.EqualTo(headerBounds.X).Within(1));
        Assert.That(cellBounds.Right, Is.LessThanOrEqualTo(200));
        Assert.That(grid.SelectedCell, Is.EqualTo((0, 0)));
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(firstCell));
        Assert.That(grid.TestingRealisedRowCount, Is.LessThan(30));

        coordinator.Update(new LogicalBounds(0, 0, 260, 180));

        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(firstCell));
        Assert.That(grid.SelectedCell, Is.EqualTo((0, 0)));
    }

    [Test]
    public void DataGrid_keyed_reveal_uses_the_displayed_clip_under_scale_and_keeps_the_active_draft()
    {
        const double scale = 1.5;
        var root = new UiRoot();
        var grid = new DataGrid(
            [new DataGridColumn("First", 120), new DataGridColumn("Second", 120), new DataGridColumn("Third", 120)],
            []);
        grid.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(200));
        grid.SetAllocatedHeight(120);
        grid.LocalStyle.Set(StyleProperties.Transform,
            new TransformList(TransformOperation.Scale(scale)));
        Assert.That(grid.TrySetKeyedRows(Enumerable.Range(0, 30)
            .Select(index => new DataGridKeyedRow(
                $"row-{index}", [$"first-{index}", $"second-{index}", $"third-{index}"]))), Is.True);

        root.AddChild(grid);
        using var coordinator = new ControlCoordinator(
            root, static () => { }, prepareText: MeasureText, measureText: MeasureMetrics);
        coordinator.SetKeyboardFocus(true);
        LogicalBounds viewport = new(0, 0, 200, 120);
        coordinator.Update(viewport);

        Assert.That(grid.TryGetTestingCell(2, 1, out Control? target, out _), Is.True);
        Assert.That(target, Is.Not.Null);
        Assert.That(coordinator.TryGetDisplayPlacement(target!, out LogicalBounds beforeBounds,
            out LogicalBounds beforeClip, requireEnabled: false), Is.True);
        double expectedHorizontalOffset = (beforeBounds.Right - beforeClip.Right) / scale;
        double expectedVerticalOffset = (beforeBounds.Bottom - beforeClip.Bottom) / scale;
        Assert.That(expectedHorizontalOffset, Is.GreaterThan(0));
        Assert.That(expectedVerticalOffset, Is.GreaterThan(0));

        Assert.That(grid.SelectCell(0, 0, beginEdit: true), Is.True);
        TextBox editor = grid.GetFocusCellEditor(0, 0)!;
        Focus(coordinator, editor);
        editor.Text = "keep this draft";
        int selectionStart = editor.SelectionStart;
        int selectionLength = editor.SelectionLength;
        var selectionEvents = new List<DataGridSelectionChangedEventArgs>();
        grid.SelectionChanged += (_, args) => selectionEvents.Add(args);

        Assert.That(grid.TryRevealCell("row-2", 1), Is.True);
        for (int pass = 0; pass < 4; pass++) coordinator.Update(viewport);

        Assert.Multiple(() =>
        {
            Assert.That(grid.TestingHorizontalOffset, Is.EqualTo(expectedHorizontalOffset).Within(0.1),
                "displayed overflow is mapped back to logical scroll units exactly once");
            Assert.That(grid.TestingVerticalOffset, Is.EqualTo(expectedVerticalOffset).Within(0.1),
                "displayed overflow is mapped back to logical scroll units exactly once");
        });
        Assert.That(grid.TryGetTestingCell(2, 1, out Control? revealedCell, out _), Is.True);
        Assert.That(revealedCell, Is.Not.Null);
        Assert.That(coordinator.TryGetDisplayPlacement(revealedCell!, out LogicalBounds afterBounds,
            out LogicalBounds afterClip, requireEnabled: false), Is.True);
        Assert.That(afterBounds.X, Is.GreaterThanOrEqualTo(afterClip.X - 0.01));
        Assert.That(afterBounds.Right, Is.LessThanOrEqualTo(afterClip.Right + 0.01));
        Assert.That(afterBounds.Y, Is.GreaterThanOrEqualTo(afterClip.Y - 0.01));
        Assert.That(afterBounds.Bottom, Is.LessThanOrEqualTo(afterClip.Bottom + 0.01));
        Assert.That(grid.SelectedCell, Is.EqualTo((0, 0)));
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(editor));
        Assert.That(grid.HasPendingEdit, Is.True);
        Assert.That(grid.TestingDraftText, Is.EqualTo("keep this draft"));
        Assert.That(editor.SelectionStart, Is.EqualTo(selectionStart));
        Assert.That(editor.SelectionLength, Is.EqualTo(selectionLength));
        Assert.That(selectionEvents, Is.Empty);

        double horizontalOffset = grid.TestingHorizontalOffset;
        double verticalOffset = grid.TestingVerticalOffset;
        coordinator.Update(viewport);
        Assert.That(grid.TestingHorizontalOffset, Is.EqualTo(horizontalOffset));
        Assert.That(grid.TestingVerticalOffset, Is.EqualTo(verticalOffset));
        Assert.That(grid.HasPendingEdit, Is.True);
    }

    [TestCase(1, 1)]
    [TestCase(-1, 2)]
    public void DataGrid_pending_keyed_reveal_waits_for_the_grid_to_cross_each_host_edge(
        int direction, int column)
    {
        var root = new UiRoot();
        var grid = new DataGrid(
            [new DataGridColumn("First", 80), new DataGridColumn("Second", 80),
                new DataGridColumn("Third", 80), new DataGridColumn("Fourth", 80)],
            []);
        grid.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(200));
        grid.SetAllocatedHeight(120);
        Assert.That(grid.TrySetKeyedRows(Enumerable.Range(0, 30)
            .Select(index => new DataGridKeyedRow(
                $"row-{index}", [$"first-{index}", $"second-{index}", $"third-{index}", $"fourth-{index}"]))), Is.True);
        root.AddChild(grid);
        using var coordinator = new ControlCoordinator(
            root, static () => { }, prepareText: MeasureText, measureText: MeasureMetrics);
        coordinator.SetKeyboardFocus(true);
        LogicalBounds viewport = new(0, 0, 200, 120);
        coordinator.Update(viewport);

        Assert.That(grid.SelectCell(0, 0, beginEdit: true), Is.True);
        TextBox editor = grid.GetFocusCellEditor(0, 0)!;
        Focus(coordinator, editor);
        editor.Text = "keep this draft";
        int selectionStart = editor.SelectionStart;
        int selectionLength = editor.SelectionLength;
        var selectionEvents = new List<DataGridSelectionChangedEventArgs>();
        grid.SelectionChanged += (_, args) => selectionEvents.Add(args);

        grid.LocalStyle.Set(StyleProperties.Transform, new TransformList(
            TransformOperation.TranslateX(TransformLength.Pixels(direction * 100))));
        coordinator.Update(viewport);
        Assert.That(grid.TryGetTestingCell(2, column, out Control? partialCell, out _), Is.True);
        Assert.That(partialCell, Is.Not.Null);
        Assert.That(coordinator.TryGetDisplayPlacement(partialCell!, out LogicalBounds partialBounds,
            out LogicalBounds partialClip, requireEnabled: false), Is.True);
        double expectedHorizontalOffset = Math.Max(
            partialClip.X - partialBounds.X, partialBounds.Right - partialClip.Right);
        Assert.That(expectedHorizontalOffset, Is.GreaterThan(0));

        grid.LocalStyle.Set(StyleProperties.Transform, new TransformList(
            TransformOperation.TranslateX(TransformLength.Pixels(direction * 200))));
        coordinator.Update(viewport);
        Assert.That(grid.TryRevealCell("row-2", column), Is.True);
        coordinator.Update(viewport);
        Assert.That(grid.TestingHorizontalOffset, Is.Zero,
            "a request waits while its grid is wholly outside the host viewport");

        grid.LocalStyle.Set(StyleProperties.Transform, new TransformList(
            TransformOperation.TranslateX(TransformLength.Pixels(direction * 100))));
        for (int pass = 0; pass < 4; pass++) coordinator.Update(viewport);

        Assert.That(grid.TestingHorizontalOffset, Is.EqualTo(expectedHorizontalOffset).Within(0.01));
        Assert.That(grid.TryGetTestingCell(2, column, out Control? revealedCell, out _), Is.True);
        Assert.That(revealedCell, Is.Not.Null);
        Assert.That(coordinator.TryGetDisplayPlacement(revealedCell!, out LogicalBounds bounds,
            out LogicalBounds clip, requireEnabled: false), Is.True);
        Assert.That(bounds.X, Is.GreaterThanOrEqualTo(clip.X - 0.01));
        Assert.That(bounds.Right, Is.LessThanOrEqualTo(clip.Right + 0.01));
        Assert.That(grid.SelectedCell, Is.EqualTo((0, 0)));
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(editor));
        Assert.That(grid.HasPendingEdit, Is.True);
        Assert.That(grid.TestingDraftText, Is.EqualTo("keep this draft"));
        Assert.That(editor.SelectionStart, Is.EqualTo(selectionStart));
        Assert.That(editor.SelectionLength, Is.EqualTo(selectionLength));
        Assert.That(selectionEvents, Is.Empty);

        coordinator.Update(viewport);
        Assert.That(grid.TestingHorizontalOffset, Is.EqualTo(expectedHorizontalOffset).Within(0.01));
        Assert.That(grid.HasPendingEdit, Is.True);
    }

    [Test]
    public void DataGrid_clipped_reveal_settles_when_visible_slice_is_smaller_than_cell()
    {
        var root = new UiRoot();
        var grid = new DataGrid(
            [new DataGridColumn("First", 80), new DataGridColumn("Second", 80),
                new DataGridColumn("Third", 80), new DataGridColumn("Fourth", 80)],
            []);
        grid.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(200));
        grid.SetAllocatedHeight(120);
        Assert.That(grid.TrySetKeyedRows(Enumerable.Range(0, 30)
            .Select(index => new DataGridKeyedRow(
                $"row-{index}", [$"first-{index}", $"second-{index}", $"third-{index}", $"fourth-{index}"]))), Is.True);
        root.AddChild(grid);
        using var coordinator = new ControlCoordinator(
            root, static () => { }, prepareText: MeasureText, measureText: MeasureMetrics);
        coordinator.SetKeyboardFocus(true);
        LogicalBounds viewport = new(0, 0, 200, 120);
        coordinator.Update(viewport);

        Assert.That(grid.SelectCell(0, 0, beginEdit: true), Is.True);
        TextBox editor = grid.GetFocusCellEditor(0, 0)!;
        Focus(coordinator, editor);
        editor.Text = "keep this draft";
        int selectionStart = editor.SelectionStart;
        int selectionLength = editor.SelectionLength;
        var selectionEvents = new List<DataGridSelectionChangedEventArgs>();
        grid.SelectionChanged += (_, args) => selectionEvents.Add(args);

        grid.LocalStyle.Set(StyleProperties.Transform, new TransformList(
            TransformOperation.TranslateX(TransformLength.Pixels(140))));
        coordinator.Update(viewport);
        Assert.That(coordinator.TryGetDisplayPlacement(grid, out LogicalBounds gridBounds,
            out LogicalBounds gridClip), Is.True);
        Assert.That(gridBounds.Width, Is.EqualTo(200));
        Assert.That(gridClip.Width, Is.EqualTo(60));

        Assert.That(grid.TryRevealCell("row-0", 1), Is.True);
        coordinator.Update(viewport);
        coordinator.Update(viewport);
        Assert.That(grid.TestingHorizontalOffset, Is.EqualTo(80).Within(0.01),
            "align the nearest leading edge when the cell is to the right of the visible slice");
        coordinator.Update(viewport);
        Assert.That(grid.TestingHorizontalOffset, Is.EqualTo(80).Within(0.01),
            "a visible slice contained by the cell must settle on the next pass");

        var horizontalViewport = (ScrollViewport)grid.TestingRowsViewport.Parent!.Parent!;
        horizontalViewport.ScrollTo(90, horizontalViewport.ScrollOffsetY);
        coordinator.Update(viewport);
        double manuallyScrolledOffset = grid.TestingHorizontalOffset;
        Assert.That(manuallyScrolledOffset, Is.EqualTo(90).Within(0.01));
        coordinator.Update(viewport);
        Assert.That(grid.TestingHorizontalOffset, Is.EqualTo(manuallyScrolledOffset).Within(0.01),
            "a consumed reveal must not override a later manual scroll");

        grid.LocalStyle.Set(StyleProperties.Transform, new TransformList(
            TransformOperation.TranslateX(TransformLength.Pixels(-140))));
        coordinator.Update(viewport);
        Assert.That(coordinator.TryGetDisplayPlacement(grid, out _, out gridClip), Is.True);
        Assert.That(gridClip.Width, Is.EqualTo(60));
        BlockLayoutResult layout = coordinator.SettledBlockLayout!;
        Assert.That(coordinator.TryGetCompletedInputScrollState(layout, horizontalViewport,
            out bool isHorizontalViewport, out LayoutBox horizontalBox, out _,
            out var horizontalState), Is.True);
        Assert.That(isHorizontalViewport, Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(horizontalViewport,
            out LogicalBounds horizontalViewportBounds, out LogicalBounds horizontalViewportClip), Is.True);
        Assert.That(coordinator.TryGetSourceBoundsForOwner(horizontalViewport, horizontalViewportClip,
            out LogicalBounds horizontalSourceClip), Is.True);

        const double targetColumnStart = 160;
        const double targetColumnEnd = 240;
        double visibleStart = horizontalState.OffsetX + horizontalSourceClip.X - horizontalBox.ContentBox.X;
        double visibleEnd = horizontalState.OffsetX + horizontalSourceClip.Right - horizontalBox.ContentBox.X;
        Assert.That(targetColumnStart, Is.LessThan(visibleStart));
        Assert.That(visibleStart, Is.LessThan(targetColumnEnd));
        Assert.That(targetColumnEnd, Is.LessThan(visibleEnd),
            "the clipped slice crosses the target cell's trailing edge");
        Assert.That(visibleEnd - visibleStart, Is.LessThan(horizontalViewportBounds.Width));

        Assert.That(grid.TryRevealCell("row-0", 2), Is.True);
        for (int pass = 0; pass < 4; pass++) coordinator.Update(viewport);
        double expectedLeftRevealOffset = targetColumnEnd - horizontalViewportBounds.Width;
        Assert.That(grid.TestingHorizontalOffset, Is.EqualTo(expectedLeftRevealOffset).Within(0.01),
            "align the nearest trailing edge when the cell is to the left of the visible slice");
        coordinator.Update(viewport);
        Assert.That(grid.TestingHorizontalOffset, Is.EqualTo(expectedLeftRevealOffset).Within(0.01),
            "the clipped leading edge also settles on the next pass");

        Assert.That(grid.SelectedCell, Is.EqualTo((0, 0)));
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(editor));
        Assert.That(grid.HasPendingEdit, Is.True);
        Assert.That(grid.TestingDraftText, Is.EqualTo("keep this draft"));
        Assert.That(editor.SelectionStart, Is.EqualTo(selectionStart));
        Assert.That(editor.SelectionLength, Is.EqualTo(selectionLength));
        Assert.That(selectionEvents, Is.Empty);
    }

    [Test]
    public void DataGrid_keyed_reveal_retains_identity_and_failed_requests_do_not_replace_it()
    {
        var root = new UiRoot();
        var grid = new DataGrid([new DataGridColumn("Value", 120)], []);
        grid.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(200));
        grid.SetAllocatedHeight(120);

        DataGridKeyedRow[] rows = Enumerable.Range(0, 30)
            .Select(index => new DataGridKeyedRow($"row-{index}", [$"value-{index}"]))
            .ToArray();
        Assert.That(grid.TrySetKeyedRows(rows), Is.True);

        Assert.That(grid.TryRevealCell("row-20", 0), Is.True);
        Assert.That(grid.TryRevealCell("missing", 0), Is.False);

        root.AddChild(grid);
        using var coordinator = new ControlCoordinator(
            root, static () => { }, prepareText: MeasureText, measureText: MeasureMetrics);
        coordinator.SetKeyboardFocus(true);
        coordinator.Update(new LogicalBounds(0, 0, 260, 180));
        coordinator.Update(new LogicalBounds(0, 0, 260, 180));

        Assert.That(grid.TestingVerticalOffset, Is.GreaterThan(0));
        Assert.That(grid.TryGetTestingCell(20, 0, out Control? revealedCell, out _), Is.True);
        Assert.That(revealedCell, Is.Not.Null);
        Assert.That(coordinator.TryGetDisplayPlacement(revealedCell!, out _, out _, requireEnabled: false), Is.True);

        Assert.That(grid.TryRevealCell("row-20", 0), Is.True);
        DataGridKeyedRow[] reordered = [rows[20], .. rows.Where((_, index) => index != 20)];
        Assert.That(grid.TrySetKeyedRows(reordered), Is.True);

        coordinator.Update(new LogicalBounds(0, 0, 260, 180));
        coordinator.Update(new LogicalBounds(0, 0, 260, 180));

        Assert.That(grid.TryGetTestingCell(0, 0, out Control? movedCell, out _), Is.True);
        Assert.That(movedCell, Is.Not.Null);
        Assert.That(coordinator.TryGetDisplayPlacement(movedCell!, out _, out _, requireEnabled: false), Is.True);
        Assert.That(grid.TestingVerticalOffset, Is.Zero);
    }

    [Test]
    public void DataGrid_pending_keyed_reveal_uses_the_latest_live_row_when_shown()
    {
        var root = new UiRoot();
        var grid = new DataGrid([new DataGridColumn("Value", 120)], []);
        grid.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(200));
        grid.SetAllocatedHeight(120);

        DataGridKeyedRow[] rows = Enumerable.Range(0, 30)
            .Select(index => new DataGridKeyedRow($"row-{index}", [$"value-{index}"]))
            .ToArray();
        Assert.That(grid.TrySetKeyedRows(rows), Is.True);

        root.AddChild(grid);
        using var coordinator = new ControlCoordinator(
            root, static () => { }, prepareText: MeasureText, measureText: MeasureMetrics);
        LogicalBounds viewport = new(0, 0, 260, 180);
        coordinator.Update(viewport);
        coordinator.Update(viewport);

        grid.LocalStyle.Set(StyleProperties.Visibility, VisibilityMode.Hidden);
        coordinator.Update(viewport);
        Assert.That(grid.TryRevealCell("row-25", 0), Is.True);
        Assert.That(grid.TryRevealCell("row-10", 0), Is.True);
        coordinator.Update(viewport);
        coordinator.Update(viewport);

        Assert.That(grid.TestingVerticalOffset, Is.Zero,
            "hidden owners keep the accepted request pending until they can be presented");

        grid.LocalStyle.Set(StyleProperties.Visibility, VisibilityMode.Visible);
        for (int pass = 0; pass < 4; pass++) coordinator.Update(viewport);

        Assert.That(grid.TestingVerticalOffset, Is.GreaterThan(0));
        Assert.That(grid.TestingVerticalOffset, Is.LessThan(25 * 32d),
            "the later row-10 request supersedes the earlier row-25 request");
        Assert.That(grid.TryGetTestingCell(10, 0, out Control? revealedCell, out _), Is.True);
        Assert.That(revealedCell, Is.Not.Null);
        Assert.That(coordinator.TryGetDisplayPlacement(revealedCell!, out LogicalBounds cellBounds,
            out LogicalBounds cellClip, requireEnabled: false), Is.True);
        Assert.That(cellBounds.Y, Is.GreaterThanOrEqualTo(cellClip.Y - 0.01));
        Assert.That(cellBounds.Bottom, Is.LessThanOrEqualTo(cellClip.Bottom + 0.01));

        grid.TestingRowsViewport.ScrollTo(0);
        coordinator.Update(viewport);
        grid.LocalStyle.Set(StyleProperties.Visibility, VisibilityMode.Hidden);
        coordinator.Update(viewport);

        long removedRowIdentity = grid.GetCellRowIdentity(20);
        Assert.That(grid.TryRevealCell("row-20", 0), Is.True);
        grid.RemoveRow(20);
        Assert.That(grid.TrySetKeyedRows(rows), Is.True);
        Assert.That(grid.GetCellRowIdentity(20), Is.Not.EqualTo(removedRowIdentity));

        grid.LocalStyle.Set(StyleProperties.Visibility, VisibilityMode.Visible);
        for (int pass = 0; pass < 4; pass++) coordinator.Update(viewport);

        Assert.That(grid.TestingVerticalOffset, Is.Zero,
            "re-adding the same key does not restore a request owned by the removed row");
    }

    [Test]
    public void DataGrid_keyed_reveal_keeps_a_rejected_draft_selection_and_validation_message()
    {
        var root = new UiRoot();
        var grid = new DataGrid([new DataGridColumn("Value", 120)], []);
        grid.SetAllocatedHeight(180);
        Assert.That(grid.TrySetKeyedRows(Enumerable.Range(0, 30)
            .Select(index => new DataGridKeyedRow($"row-{index}", [$"value-{index}"]))), Is.True);
        root.AddChild(grid);
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareText: MeasureText, measureText: MeasureMetrics);
        LogicalBounds viewport = new(0, 0, 320, 240);
        coordinator.SetKeyboardFocus(true);
        coordinator.Update(viewport);

        Assert.That(grid.SelectCell(2, 0, beginEdit: true), Is.True);
        TextBox editor = grid.GetFocusCellEditor(2, 0)!;
        Focus(coordinator, editor);
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(editor));
        editor.Text = "correct this value";
        editor.Select(8, 4);
        int selectionStart = editor.SelectionStart;
        int selectionLength = editor.SelectionLength;
        grid.CellValidating += (_, args) => args.Reject("Keep editing.");

        Assert.That(grid.TryCommitEdit(), Is.False);
        Assert.That(grid.HasPendingEdit, Is.True);
        coordinator.Update(viewport);
        Label validation = UiNode.EnumerateAllElements(grid).OfType<Label>()
            .Single(label => label.HasClass("datagrid-validation"));
        Assert.That(validation.Text, Is.EqualTo("Keep editing."));

        Assert.That(grid.TryRevealCell("row-25", 0), Is.True);
        coordinator.Update(viewport);
        coordinator.Update(viewport);

        Assert.That(grid.TryGetTestingCell(25, 0, out Control? revealedCell, out _), Is.True);
        Assert.That(revealedCell, Is.Not.Null);
        Assert.That(coordinator.TryGetDisplayPlacement(revealedCell!, out _, out _, requireEnabled: false), Is.True);
        Assert.That(grid.TestingVerticalOffset, Is.GreaterThan(0));
        Assert.That(grid.SelectedCell, Is.EqualTo((2, 0)));
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(editor));
        Assert.That(grid.GetFocusCellEditor(2, 0), Is.SameAs(editor));
        Assert.That(grid.GetCellText(2, 0), Is.EqualTo("value-2"));
        Assert.That(grid.TestingDraftText, Is.EqualTo("correct this value"));
        Assert.That(editor.SelectionStart, Is.EqualTo(selectionStart));
        Assert.That(editor.SelectionLength, Is.EqualTo(selectionLength));
        Assert.That(validation.Text, Is.EqualTo("Keep editing."));
    }

    [Test]
    public void DataGrid_explicit_focus_rejects_empty_grid_without_publishing_selection()
    {
        var root = new UiRoot();
        var grid = new DataGrid([new DataGridColumn("Value", 120)], []);
        root.AddChild(grid);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareText: MeasureText, measureText: MeasureMetrics);
        coordinator.SetKeyboardFocus(true);
        coordinator.Update(new LogicalBounds(0, 0, 600, 180));

        Assert.That(coordinator.TryRequestFocus(grid, static () => true), Is.False);
        Assert.That(grid.SelectedCell, Is.Null);
        Assert.That(coordinator.TestingFocusedControl, Is.Null);
    }

    [Test]
    public void DataGrid_repeated_down_moves_selection_and_focus_through_current_rows()
    {
        var root = new UiRoot();
        var grid = new DataGrid([new DataGridColumn("Value", 120)],
            Enumerable.Range(0, 4).Select(row => (IReadOnlyList<string>)[$"row {row}"]));
        root.AddChild(grid);
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareText: MeasureText, measureText: MeasureMetrics);
        coordinator.Update(new LogicalBounds(0, 0, 600, 320));
        Assert.That(grid.SelectCell(0, 0), Is.True);
        coordinator.SetKeyboardFocus(true);
        Control focusedCell = grid.GetFocusCellTarget(0, 0)!;
        Assert.That(coordinator.SetKeyboardTarget(focusedCell), Is.True);

        foreach (int expectedRow in new[] { 1, 2, 3 })
        {
            Assert.That(coordinator.HandleFocusedKey(EditorKey.Down, repeat: expectedRow != 1,
                shift: false, control: false, alt: false, super: false, shortcut: false), Is.True);
            Assert.That(grid.SelectedCell, Is.EqualTo((expectedRow, 0)));
            focusedCell = grid.GetFocusCellTarget(expectedRow, 0)!;
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(focusedCell));
            Assert.That(coordinator.HasKeyboardFocus, Is.True);
        }
    }

    [Test]
    public void DataGrid_arrow_repeat_keeps_idle_navigation_and_live_editor_movement_separate()
    {
        var (_, grid, coordinator) = CreateGrid(["Value"], ["abcd", "next"]);
        using (coordinator)
        {
            coordinator.Update(new LogicalBounds(0, 0, 600, 180));
            Assert.That(grid.SelectCell(0, 0), Is.True);
            Control display = grid.GetFocusCellTarget(0, 0)!;
            Focus(coordinator, display);
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(display));
            Assert.That(grid.GetMovementRepeatTarget(display, EditorKey.Down), Is.EqualTo(MovementRepeatTarget.Owner));
            Assert.That(coordinator.HandleFocusedKey(EditorKey.F2, repeat: false, shift: false, control: false,
                alt: false, super: false, shortcut: false), Is.True);

            TextBox editor = grid.GetFocusCellEditor(0, 0)!;
            Assert.That(grid.GetMovementRepeatTarget(editor, EditorKey.Down), Is.EqualTo(MovementRepeatTarget.None));
            editor.Select(2, 0);
            Assert.That(coordinator.HandleFocusedKey(EditorKey.Down, repeat: true, shift: false, control: false,
                alt: false, super: false, shortcut: false), Is.False,
                "The grid leaves Down unhandled while the cell editor owns the draft.");
            Assert.That(grid.SelectedCell, Is.EqualTo((0, 0)),
                "Repeating the idle grid's Down key while editing keeps the draft on its current cell.");
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(editor));
            Assert.That(editor.CaretIndex, Is.EqualTo(2));
            Assert.That(editor.Text, Is.EqualTo("abcd"));
            Assert.That(grid.HasPendingEdit, Is.True);

            Assert.That(grid.GetMovementRepeatTarget(editor, EditorKey.Left), Is.EqualTo(MovementRepeatTarget.None));
            editor.Select(2, 0);
            Assert.That(coordinator.HandleFocusedKey(EditorKey.Left, repeat: true, shift: false, control: false,
                alt: false, super: false, shortcut: false), Is.True);

            Assert.That(grid.SelectedCell, Is.EqualTo((0, 0)),
                "Caret movement in a live draft must not navigate the grid selection.");
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(editor));
            Assert.That(editor.SelectionStart, Is.EqualTo(1));
            Assert.That(editor.Text, Is.EqualTo("abcd"));
            Assert.That(grid.HasPendingEdit, Is.True);
        }
    }

    [Test]
    public void DataGrid_realises_rows_after_its_final_flex_slot_is_allocated()
    {
        var root = new UiRoot();
        var column = new UiElement { Tag = "div" };
        column.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        column.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        column.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(600));
        column.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(320));

        var sibling = new UiElement { Tag = "div" };
        sibling.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
        sibling.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(96));
        sibling.LocalStyle.Set(LayoutProperties.FlexShrink, 0);

        var grid = new DataGrid([new DataGridColumn("Value", 120)],
            Enumerable.Range(0, 100).Select(row => (IReadOnlyList<string>)[$"row {row}"]));
        grid.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
        grid.LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
        grid.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(0));
        grid.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        grid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);

        column.AddChild(sibling);
        column.AddChild(grid);
        root.AddChild(column);
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareText: MeasureText, measureText: MeasureMetrics);
        LogicalBounds viewport = new(0, 0, 600, 320);

        long initialCalculations = coordinator.FullBlockCalculationCount;
        coordinator.Update(viewport);
        Assert.That(coordinator.FullBlockCalculationCount, Is.EqualTo(initialCalculations + 1));
        Assert.That(grid.TestingRealisedRowCount, Is.Zero);
        Assert.That(root.TryGetLayoutBounds(grid, out _), Is.False);

        grid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        coordinator.Update(viewport);
        Assert.That(coordinator.FullBlockCalculationCount, Is.EqualTo(initialCalculations + 2));
        Assert.That(grid.TestingRealisedRowCount, Is.GreaterThan(0));
        Assert.That(Bounds(grid), Is.EqualTo(new LogicalBounds(0, 0, 600, 320)));
        Assert.That(Bounds(grid.TestingRowsViewport).Height, Is.EqualTo(274).Within(0.01));
        Assert.That(Bounds(VerticalBar()).Height, Is.EqualTo(274).Within(0.01));
        Assert.That(Bounds(HorizontalBar()).Y, Is.EqualTo(306).Within(0.01));

        long fullCalculations = coordinator.FullBlockCalculationCount;
        sibling.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        coordinator.Update(viewport);

        Assert.That(coordinator.FullBlockCalculationCount, Is.EqualTo(fullCalculations + 1));
        Assert.That(Bounds(sibling).Height, Is.EqualTo(96).Within(0.01));
        Assert.That(Bounds(grid), Is.EqualTo(new LogicalBounds(0, 96, 600, 224)));
        Assert.That(Bounds(grid.TestingRowsViewport).Height, Is.EqualTo(178).Within(0.01));
        Assert.That(Bounds(VerticalBar()).Height, Is.EqualTo(178).Within(0.01));
        Assert.That(Bounds(HorizontalBar()).Y, Is.EqualTo(306).Within(0.01));
        Assert.That(grid.TestingVerticalExtent, Is.EqualTo(3200).Within(0.01));
        Assert.That(grid.TestingRealisedRowCount, Is.EqualTo(8));
        Assert.That(grid.TryGetTestingRowElement(5, out UiElement? partialRow, out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(partialRow!, out _, out _), Is.True);
        if (grid.TryGetTestingRowElement(6, out UiElement? clippedRow, out _))
            Assert.That(coordinator.TryGetDisplayPlacement(clippedRow!, out _, out _), Is.False);

        Assert.That(grid.SelectCell(5, 0), Is.True);
        grid.TestingRowsViewport.ScrollTo(double.MaxValue);
        coordinator.Update(viewport);
        Assert.That(grid.TestingVerticalOffset, Is.EqualTo(3200 - 178).Within(0.01));
        Assert.That(grid.TryGetTestingRowElement(99, out UiElement? lastRow, out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(lastRow!, out LogicalBounds lastRowBounds,
            out LogicalBounds lastRowClip), Is.True);
        Assert.That(lastRowBounds.Bottom, Is.LessThanOrEqualTo(lastRowClip.Bottom + 0.01));

        sibling.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
        coordinator.Update(viewport);
        Assert.That(Bounds(grid.TestingRowsViewport).Height, Is.EqualTo(274).Within(0.01));
        Assert.That(Bounds(VerticalBar()).Height, Is.EqualTo(274).Within(0.01));
        Assert.That(grid.TestingVerticalOffset, Is.EqualTo(3200 - 274).Within(0.01));
        Assert.That(grid.SelectedCell, Is.EqualTo((5, 0)));

        sibling.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        sibling.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(274));
        grid.TestingRowsViewport.ScrollTo(0);
        coordinator.Update(viewport);
        Assert.That(Bounds(grid).Height, Is.EqualTo(46).Within(0.01));
        Assert.That(root.TryGetLayoutBounds(grid.TestingRowsViewport, out LayoutBox emptyRows), Is.True);
        Assert.That(emptyRows.BorderBox.Height, Is.Zero);
        LogicalBounds zeroHeightGrid = Bounds(grid);
        coordinator.PointerPressed(50, zeroHeightGrid.Y + 40);
        coordinator.PointerReleased(50, zeroHeightGrid.Y + 40);
        Assert.That(grid.SelectedCell, Is.EqualTo((5, 0)));

        sibling.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(273));
        coordinator.Update(viewport);
        Assert.That(Bounds(grid).Height, Is.EqualTo(47).Within(0.01));
        Assert.That(root.TryGetLayoutBounds(grid.TestingRowsViewport, out LayoutBox onePixelRows), Is.True);
        Assert.That(onePixelRows.BorderBox.Height, Is.EqualTo(1).Within(0.01));
        Assert.That(grid.TryGetTestingRowElement(0, out UiElement? firstRow, out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(firstRow!, out _, out LogicalBounds firstRowClip), Is.True);
        Assert.That(firstRowClip.Height, Is.EqualTo(1).Within(0.01));
        LogicalBounds onePixelGrid = Bounds(grid);
        coordinator.PointerPressed(50, onePixelGrid.Y + 40);
        coordinator.PointerReleased(50, onePixelGrid.Y + 40);
        Assert.That(grid.SelectedCell, Is.EqualTo((5, 0)));

        sibling.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
        coordinator.Update(viewport);
        Assert.That(Bounds(grid.TestingRowsViewport).Height, Is.EqualTo(274).Within(0.01));
        Assert.That(grid.TryGetTestingRowElement(8, out UiElement? recoveredRow, out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(recoveredRow!, out LogicalBounds recoveredBounds,
            out LogicalBounds recoveredClip), Is.True);
        Assert.That(recoveredBounds.Intersect(recoveredClip).Height, Is.EqualTo(18).Within(0.01));
        if (grid.TryGetTestingRowElement(9, out UiElement? nextRow, out _))
            Assert.That(coordinator.TryGetDisplayPlacement(nextRow!, out _, out _), Is.False);
        Assert.That(grid.SelectedCell, Is.EqualTo((5, 0)));

        LogicalBounds Bounds(UiElement element)
        {
            Assert.That(coordinator.TryGetDisplayPlacement(element, out LogicalBounds bounds, out _), Is.True);
            return bounds;
        }

        ScrollBar VerticalBar() => UiNode.EnumerateAllElements(grid).OfType<ScrollBar>()
            .Single(bar => bar.Orientation == ScrollBarOrientation.Vertical);

        ScrollBar HorizontalBar() => UiNode.EnumerateAllElements(grid).OfType<ScrollBar>()
            .Single(bar => bar.Orientation == ScrollBarOrientation.Horizontal);
    }

    [Test]
    public void DataGrid_repeated_shift_right_extends_the_live_editor_selection_from_its_caret()
    {
        var (_, grid, coordinator) = CreateGrid(["Value"], ["abcd"]);
        using (coordinator)
        {
            coordinator.Update(new LogicalBounds(0, 0, 600, 180));
            Assert.That(grid.SelectCell(0, 0), Is.True);
            Control display = grid.GetFocusCellTarget(0, 0)!;
            Focus(coordinator, display);
            Assert.That(coordinator.HandleFocusedKey(EditorKey.F2, repeat: false, shift: false, control: false,
                alt: false, super: false, shortcut: false), Is.True);

            TextBox editor = grid.GetFocusCellEditor(0, 0)!;
            editor.Select(1, 0);
            Assert.That(coordinator.HandleFocusedKey(EditorKey.Right, repeat: false, shift: true, control: false,
                alt: false, super: false, shortcut: false), Is.True);
            Assert.That((editor.SelectionStart, editor.SelectionLength, editor.CaretIndex), Is.EqualTo((1, 1, 2)));

            Assert.That(coordinator.HandleFocusedKey(EditorKey.Right, repeat: true, shift: true, control: false,
                alt: false, super: false, shortcut: false), Is.True);
            Assert.That(grid.SelectedCell, Is.EqualTo((0, 0)));
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(editor));
            Assert.That((editor.SelectionStart, editor.SelectionLength, editor.CaretIndex), Is.EqualTo((1, 2, 3)));
            Assert.That(editor.Text, Is.EqualTo("abcd"));
            Assert.That(grid.HasPendingEdit, Is.True);
        }
    }

    [Test]
    public void DataGrid_same_value_refresh_preserves_draft_until_explicit_commit()
    {
        var (root, grid, coordinator) = CreateGrid(["Value"], ["before"]);
        using (coordinator)
        {
            coordinator.Update(new LogicalBounds(0, 0, 600, 180));
            Control display = grid.GetFocusCellTarget(0, 0)!;
            Focus(coordinator, display);
            Assert.That(coordinator.HandleFocusedKey(EditorKey.F2, repeat: false, shift: false, control: false,
                alt: false, super: false, shortcut: false), Is.True);

            TextBox editor = grid.GetFocusCellEditor(0, 0)!;
            editor.Text = "draft value";
            editor.Select(2, 4);
            int selectionStart = editor.SelectionStart;
            int selectionLength = editor.SelectionLength;
            var changes = new List<DataGridCellChangedEventArgs>();
            grid.CellChanged += (_, args) => changes.Add(args);

            grid.SetCellText(0, 0, "before");

            Assert.That(grid.GetFocusCellEditor(0, 0), Is.SameAs(editor));
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(editor));
            Assert.That(editor.Text, Is.EqualTo("draft value"));
            Assert.That(editor.SelectionStart, Is.EqualTo(selectionStart));
            Assert.That(editor.SelectionLength, Is.EqualTo(selectionLength));
            Assert.That(grid.TestingDraftText, Is.EqualTo("draft value"));
            Assert.That(grid.GetCellText(0, 0), Is.EqualTo("before"));
            Assert.That(changes, Is.Empty);

            Assert.That(grid.TryCommitEdit(), Is.True);

            Assert.That(grid.HasPendingEdit, Is.False);
            Assert.That(grid.GetCellText(0, 0), Is.EqualTo("draft value"));
            Assert.That(changes, Has.Count.EqualTo(1));
            Assert.That((changes[0].Row, changes[0].Column, changes[0].OldText, changes[0].NewText),
                Is.EqualTo((0, 0, "before", "draft value")));
        }
    }

    [Test]
    public void DataGrid_remains_editable_after_transfer_and_previous_coordinator_reconciliation()
    {
        var (createdRootA, grid, coordinatorA) = CreateGrid(["Value"], ["before"]);
        using var rootA = createdRootA;
        using var previousCoordinator = coordinatorA;
        using var rootB = new UiRoot();
        using var currentCoordinator = new ControlCoordinator(rootB, static () => { }, prepareText: MeasureText, measureText: MeasureMetrics);
        var viewport = new LogicalBounds(0, 0, 600, 180);

        previousCoordinator.SetKeyboardFocus(true);
        previousCoordinator.Update(viewport);
        Assert.That(grid.SelectCell(0, 0), Is.True);
        previousCoordinator.Update(viewport);
        Control firstCell = grid.GetFocusCellTarget(0, 0)!;
        Focus(previousCoordinator, firstCell);
        Assert.That(previousCoordinator.TestingFocusedControl, Is.SameAs(firstCell));

        Assert.That(rootA.RemoveChild(grid), Is.True);
        rootB.AddChild(grid);
        currentCoordinator.SetKeyboardFocus(true);
        currentCoordinator.Update(viewport);
        previousCoordinator.Update(viewport);

        Focus(currentCoordinator, grid.GetFocusCellTarget(0, 0)!);
        Assert.That(currentCoordinator.HandleFocusedKey(EditorKey.Enter, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);
        currentCoordinator.Update(viewport);

        TextBox editor = grid.GetFocusCellEditor(0, 0)!;
        Assert.That(currentCoordinator.TestingFocusedControl, Is.SameAs(editor));
        Assert.That(currentCoordinator.HasKeyboardFocus, Is.True);
        Assert.That(grid.TestingMountedCellEditorCount, Is.EqualTo(1));
        Assert.That(editor.Text, Is.EqualTo("before"));
        Assert.That(grid.TestingDraftText, Is.EqualTo("before"));

        currentCoordinator.InputText("draft from current owner");
        Assert.That(grid.TestingDraftText, Is.EqualTo("beforedraft from current owner"));
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("before"));
    }

    [Test]
    public void Draft_PropertyGrid_Enter_and_Escape_act_on_the_current_focused_staged_editor()
    {
        var item = new PropertyGridItem("value", "Value", "before", draftPolicy: new UiTextDraftPolicy(
            parseAndValidate: static draft => draft == "invalid"
                ? UiTextDraftResult.Reject("Correct the value.")
                : UiTextDraftResult.Accept(draft)));
        var grid = new PropertyGrid([item]);
        grid.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(420));
        grid.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(72));
        grid.EnableTestingProof();
        var root = new UiRoot();
        root.AddChild(grid);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareText: MeasureText, measureText: MeasureMetrics);
        coordinator.Update(new LogicalBounds(0, 0, 420, 72));
        Assert.That(grid.TryGetTestingEditor("value", out TextBox? editor), Is.True);
        int valueChanges = 0;
        grid.ValueChanged += (_, _) => valueChanges++;
        Focus(coordinator, editor!);
        editor!.Text = "invalid";

        Assert.That(coordinator.PriorityCommandKeyPressed(EditorKey.Enter, repeat: false), Is.True);
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(editor));
        Assert.That(item.DraftBinding!.Draft, Is.EqualTo("invalid"));
        Assert.That(item.DraftBinding.ValidationError, Is.EqualTo("Correct the value."));
        Assert.That(item.Value, Is.EqualTo("before"));
        Assert.That(valueChanges, Is.Zero);

        editor.Text = "accepted";
        Assert.That(coordinator.PriorityCommandKeyPressed(EditorKey.Enter, repeat: true), Is.True);
        Assert.That(item.Value, Is.EqualTo("before"));
        Assert.That(coordinator.PriorityCommandKeyPressed(EditorKey.Enter, repeat: false), Is.True);
        Assert.That(item.Value, Is.EqualTo("accepted"));
        Assert.That(valueChanges, Is.EqualTo(1));

        editor.Text = "cancel me";
        Assert.That(coordinator.PriorityCommandKeyPressed(EditorKey.Escape, repeat: false), Is.True);
        Assert.That(item.Value, Is.EqualTo("accepted"));
        Assert.That(item.DraftBinding.Draft, Is.EqualTo("accepted"));
        Assert.That(item.DraftBinding.IsDirty, Is.False);
        Assert.That(valueChanges, Is.EqualTo(1));
    }

    [Test]
    public void Draft_PropertyGrid_keeps_draft_on_focus_loss_and_refuses_stale_or_ineligible_routes()
    {
        var staged = new PropertyGridItem("staged", "Staged", "before", draftPolicy: UiTextDraftPolicy.Identity);
        var immediate = new PropertyGridItem("immediate", "Immediate", "ordinary");
        var grid = new PropertyGrid([staged, immediate]);
        grid.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(420));
        grid.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(100));
        grid.EnableTestingProof();
        var root = new UiRoot();
        root.AddChild(grid);
        var other = new TextBox();
        other.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        other.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(420));
        other.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(28));
        root.AddChild(other);
        var slider = new Slider();
        slider.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        slider.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(300));
        slider.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        root.AddChild(slider);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareText: MeasureText, measureText: MeasureMetrics);
        coordinator.Update(new LogicalBounds(0, 0, 420, 220));
        Assert.That(grid.TryGetTestingEditor("staged", out TextBox? stagedEditor), Is.True);
        Assert.That(grid.TryGetTestingEditor("immediate", out TextBox? immediateEditor), Is.True);
        UiTextDraftBinding binding = staged.DraftBinding!;
        int valueChanges = 0;
        grid.ValueChanged += (_, _) => valueChanges++;
        Focus(coordinator, stagedEditor!);
        stagedEditor!.Text = "uncommitted";

        Assert.That(coordinator.SetKeyboardTarget(immediateEditor!), Is.True);
        Assert.That(coordinator.PriorityCommandKeyPressed(EditorKey.Enter, repeat: false), Is.False);
        Assert.That(binding.Draft, Is.EqualTo("uncommitted"));
        Assert.That(staged.Value, Is.EqualTo("before"));
        Assert.That(valueChanges, Is.Zero);

        Focus(coordinator, stagedEditor);
        staged.IsReadOnly = true;
        Assert.That(coordinator.PriorityCommandKeyPressed(EditorKey.Enter, repeat: false), Is.False);
        Assert.That(binding.Draft, Is.EqualTo("before"));
        Assert.That(staged.Value, Is.EqualTo("before"));
        staged.IsReadOnly = false;
        stagedEditor.Text = "uncommitted";

        Assert.That(coordinator.TryGetDisplayPlacement(slider, out LogicalBounds sliderBounds, out _), Is.True);
        double sliderX = sliderBounds.X + sliderBounds.Width / 2;
        double sliderY = sliderBounds.Y + sliderBounds.Height / 2;
        Assert.That(coordinator.PointerPressed(sliderX, sliderY), Is.True);
        Assert.That(coordinator.HasSliderMouseInteraction, Is.True);
        Assert.That(coordinator.PriorityCommandKeyPressed(EditorKey.Enter, repeat: false), Is.False);
        Assert.That(staged.Value, Is.EqualTo("before"));
        Assert.That(binding.Draft, Is.EqualTo("uncommitted"));
        coordinator.PointerReleased(sliderX, sliderY);
        Assert.That(coordinator.HasInputOwner, Is.False);

        Focus(coordinator, stagedEditor);
        grid.IsEnabled = false;
        Assert.That(coordinator.PriorityCommandKeyPressed(EditorKey.Enter, repeat: false), Is.False);
        Assert.That(binding.Draft, Is.EqualTo("uncommitted"));
        Assert.That(staged.Value, Is.EqualTo("before"));
        grid.IsEnabled = true;

        Assert.That(coordinator.SetKeyboardTarget(other), Is.True);
        Assert.That(coordinator.PriorityCommandKeyPressed(EditorKey.Enter, repeat: false), Is.False);
        Assert.That(binding.Draft, Is.EqualTo("uncommitted"));

        Focus(coordinator, stagedEditor);
        Assert.That(grid.ReplaceItems([immediate]), Is.True);
        Assert.That(staged.DraftBinding, Is.Null);
        Assert.That(coordinator.PriorityCommandKeyPressed(EditorKey.Enter, repeat: false), Is.False);
        Assert.That(staged.Value, Is.EqualTo("before"));
        Assert.That(valueChanges, Is.Zero);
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
            Assert.That(coordinator.HasKeyboardFocus, Is.True);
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
    public void DataGrid_explicit_focus_reveals_a_distant_selection_after_recycling_the_old_cell()
    {
        var root = new UiRoot();
        var grid = new DataGrid([new DataGridColumn("Value", 120)], []);
        grid.SetAllocatedHeight(120);
        grid.TrySetKeyedRows(Enumerable.Range(0, 30)
            .Select(index => new DataGridKeyedRow($"row-{index}", [$"value-{index}"])));
        root.AddChild(grid);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareText: MeasureText, measureText: MeasureMetrics);
        var viewport = new LogicalBounds(0, 0, 600, 180);
        coordinator.SetKeyboardFocus(true);
        coordinator.Update(viewport);

        Control oldDisplay = grid.GetFocusCellTarget(0, 0)!;
        Focus(coordinator, oldDisplay);
        var changes = new List<DataGridSelectionChangedEventArgs>();
        grid.SelectionChanged += (_, args) => changes.Add(args);
        Assert.That(grid.TrySelectCell("row-25", 0), Is.True);

        Assert.That(grid.TestingVerticalOffset, Is.Zero);
        Assert.That(grid.GetFocusCellTarget(25, 0), Is.Null);
        Assert.That(changes, Has.Count.EqualTo(1));
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(oldDisplay));

        Assert.That(coordinator.TryRequestFocus(grid, static () => true), Is.True);

        Control selectedDisplay = grid.GetFocusCellTarget(25, 0)!;
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(selectedDisplay));
        Assert.That(selectedDisplay.IsDisposed, Is.False);
        Assert.That(oldDisplay.IsDisposed, Is.True);
        Assert.That(grid.TestingVerticalOffset, Is.GreaterThan(0));
        Assert.That(grid.TestingVerticalOffset, Is.GreaterThanOrEqualTo(25 * 32));
        Assert.That(grid.IsLogicalFocusTargetOffscreen(), Is.False);
        Assert.That(changes, Has.Count.EqualTo(1));
        Assert.That(grid.HasPendingEdit, Is.False);

        long selectedRowIdentity = grid.GetCellRowIdentity(25);
        coordinator.Update(viewport);

        Assert.That(grid.SelectedCell, Is.EqualTo((25, 0)));
        Assert.That(grid.GetCellRowIdentity(25), Is.EqualTo(selectedRowIdentity));
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(selectedDisplay));
        Assert.That(changes, Has.Count.EqualTo(1));
        Assert.That(grid.HasPendingEdit, Is.False);
    }

    [Test]
    public void DataGrid_first_arrow_after_application_selection_moves_from_the_selected_cell()
    {
        var root = new UiRoot();
        var grid = new DataGrid([new DataGridColumn("Value", 120)], []);
        grid.TrySetKeyedRows(Enumerable.Range(0, 5)
            .Select(index => new DataGridKeyedRow($"row-{index}", [$"value-{index}"])));
        root.AddChild(grid);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareText: MeasureText, measureText: MeasureMetrics);
        var viewport = new LogicalBounds(0, 0, 600, 180);
        coordinator.SetKeyboardFocus(true);
        coordinator.Update(viewport);
        Control originalDisplay = grid.GetFocusCellTarget(0, 0)!;
        Focus(coordinator, originalDisplay);
        int selectionChanges = 0;
        grid.SelectionChanged += (_, _) => selectionChanges++;

        Assert.That(grid.TrySelectCell("row-2", 0), Is.True);
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(originalDisplay));
        Assert.That(grid.TestingVerticalOffset, Is.Zero);
        Assert.That(selectionChanges, Is.EqualTo(1));

        Assert.That(coordinator.HandleFocusedKey(EditorKey.Down, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);

        Assert.That(grid.SelectedCell, Is.EqualTo((3, 0)));
        Assert.That(selectionChanges, Is.EqualTo(2));
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(grid.GetFocusCellTarget(3, 0)));
        Assert.That(grid.GetFocusCellTarget(0, 0), Is.SameAs(originalDisplay));

        UiElement previousFocus = coordinator.TestingFocusedControl!;
        Assert.That(grid.TrySelectCell("row-4", 0), Is.True);
        Assert.That(coordinator.HandleFocusedKey(EditorKey.Down, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);
        Assert.That(grid.SelectedCell, Is.EqualTo((4, 0)));
        Assert.That(selectionChanges, Is.EqualTo(3));
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(previousFocus));
    }

    [Test]
    [TestCase(2, true)]
    [TestCase(2, false)]
    [TestCase(25, true)]
    [TestCase(25, false)]
    public void DataGrid_first_edit_key_after_application_selection_edits_the_selected_row(int selectedRow, bool useEnter)
    {
        var root = new UiRoot();
        var grid = new DataGrid([new DataGridColumn("Value", 120)], []);
        grid.SetAllocatedHeight(120);
        grid.TrySetKeyedRows(Enumerable.Range(0, 30)
            .Select(index => new DataGridKeyedRow($"row-{index}", [$"value-{index}"])));
        root.AddChild(grid);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareText: MeasureText, measureText: MeasureMetrics);
        var viewport = new LogicalBounds(0, 0, 600, 180);
        coordinator.SetKeyboardFocus(true);
        coordinator.Update(viewport);
        Control originalDisplay = grid.GetFocusCellTarget(0, 0)!;
        Focus(coordinator, originalDisplay);

        Assert.That(grid.TrySelectCell($"row-{selectedRow}", 0), Is.True);
        if (selectedRow == 25) Assert.That(grid.GetFocusCellTarget(selectedRow, 0), Is.Null);
        else Assert.That(grid.GetFocusCellTarget(selectedRow, 0), Is.Not.Null);
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(originalDisplay));
        Assert.That(grid.TestingVerticalOffset, Is.Zero);

        EditorKey key = useEnter ? EditorKey.Enter : EditorKey.F2;
        Assert.That(coordinator.HandleFocusedKey(key, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);

        TextBox editor = grid.GetFocusCellEditor(selectedRow, 0)!;
        Assert.That(grid.SelectedCell, Is.EqualTo((selectedRow, 0)));
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(editor));
        Assert.That(grid.GetFocusCellEditor(selectedRow, 0), Is.SameAs(editor));
        Assert.That(grid.IsLogicalFocusTargetOffscreen(), Is.False);
        Assert.That(grid.HasPendingEdit, Is.True);
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("value-0"));

        coordinator.InputText("edited");
        Assert.That(editor.Text, Is.EqualTo($"value-{selectedRow}edited"));
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("value-0"));

        coordinator.Update(viewport);

        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(editor));
        Assert.That(grid.GetFocusCellEditor(selectedRow, 0), Is.SameAs(editor));
        Assert.That(editor.Text, Is.EqualTo($"value-{selectedRow}edited"));
        Assert.That(grid.TestingDraftText, Is.EqualTo($"value-{selectedRow}edited"));
        Assert.That(grid.SelectedCell, Is.EqualTo((selectedRow, 0)));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void DataGrid_edit_key_on_application_selected_read_only_cell_does_not_scroll_or_steal_focus(bool useEnter)
    {
        var root = new UiRoot();
        var grid = new DataGrid([new DataGridColumn("Value", 120)], []);
        grid.SetAllocatedHeight(120);
        grid.TrySetKeyedRows(Enumerable.Range(0, 30)
            .Select(index => new DataGridKeyedRow($"row-{index}", [$"value-{index}"])));
        grid.SetCellReadOnly(25, 0, true);
        root.AddChild(grid);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareText: MeasureText, measureText: MeasureMetrics);
        var viewport = new LogicalBounds(0, 0, 600, 180);
        coordinator.SetKeyboardFocus(true);
        coordinator.Update(viewport);
        Control source = grid.GetFocusCellTarget(0, 0)!;
        Focus(coordinator, source);
        Assert.That(grid.TrySelectCell("row-25", 0), Is.True);
        Assert.That(grid.TestingVerticalOffset, Is.Zero);

        EditorKey key = useEnter ? EditorKey.Enter : EditorKey.F2;
        Assert.That(coordinator.HandleFocusedKey(key, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.False);

        Assert.That(grid.TestingVerticalOffset, Is.Zero);
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(source));
        Assert.That(grid.HasPendingEdit, Is.False);
    }

    [Test]
    public void DataGrid_disabling_a_focused_draft_preserves_text_and_refuses_input_until_reenabled()
    {
        var (root, grid, coordinator) = CreateGrid(["Value"], ["before"]);
        using (root)
        using (coordinator)
        {
            var viewport = new LogicalBounds(0, 0, 600, 180);
            coordinator.SetKeyboardFocus(true);
            Assert.That(grid.SelectCell(0, 0, beginEdit: true), Is.True);
            coordinator.Update(viewport);
            TextBox editor = grid.GetFocusCellEditor(0, 0)!;
            Assert.That(coordinator.TryRequestFocus(grid, static () => true), Is.True);
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(editor));
            Assert.That(coordinator.HasKeyboardFocus, Is.True);
            Assert.That(coordinator.HasTextFocus, Is.True);

            editor.Text = "draft";
            editor.Select(5, 0);
            Assert.That(grid.HasPendingEdit, Is.True);
            Assert.That(grid.GetCellText(0, 0), Is.EqualTo("before"));
            Assert.That(grid.TestingDraftText, Is.EqualTo("draft"));
            Assert.That(grid.SelectedCell, Is.EqualTo((0, 0)));

            var validations = new List<DataGridCellValidatingEventArgs>();
            var changes = new List<DataGridCellChangedEventArgs>();
            grid.CellValidating += (_, args) => validations.Add(args);
            grid.CellChanged += (_, args) => changes.Add(args);

            grid.IsEnabled = false;
            _ = coordinator.HandleFocusedKey(EditorKey.Enter, repeat: false, shift: false, control: false,
                alt: false, super: false, shortcut: false);
            Assert.That(validations, Is.Empty);
            Assert.That(changes, Is.Empty);
            Assert.That(grid.GetCellText(0, 0), Is.EqualTo("before"));
            Assert.That(grid.HasPendingEdit, Is.True);
            Assert.That(grid.GetFocusCellEditor(0, 0), Is.SameAs(editor));
            Assert.That(editor.Text, Is.EqualTo("draft"));
            Assert.That(grid.TestingDraftText, Is.EqualTo("draft"));
            Assert.That(grid.SelectedCell, Is.EqualTo((0, 0)));
            Assert.That(coordinator.HasKeyboardFocus, Is.True,
                "Disabling the grid keeps the window's managed keyboard focus.");
            Assert.That(coordinator.TestingFocusedControl, Is.Null,
                "Disabling the grid clears the focused control while preserving its draft.");
            Assert.That(coordinator.HasTextFocus, Is.False);

            coordinator.InputText("stale");
            Assert.That(editor.Text, Is.EqualTo("draft"));
            Assert.That(editor.SelectionStart, Is.EqualTo(5));
            Assert.That(editor.SelectionLength, Is.Zero);
            Assert.That(grid.TestingDraftText, Is.EqualTo("draft"));
            Assert.That(grid.HasPendingEdit, Is.True);
            Assert.That(grid.GetCellText(0, 0), Is.EqualTo("before"));
            Assert.That(validations, Is.Empty);
            Assert.That(changes, Is.Empty);

            grid.IsEnabled = true;
            Assert.That(coordinator.TryRequestFocus(grid, static () => true), Is.True);
            Assert.That(coordinator.HasKeyboardFocus, Is.True);
            Assert.That(coordinator.HasTextFocus, Is.True);
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(editor));
            Assert.That(editor.Text, Is.EqualTo("draft"));
            Assert.That(editor.SelectionStart, Is.EqualTo(5));
            Assert.That(editor.SelectionLength, Is.Zero);
            coordinator.InputText("!");
            Assert.That(editor.Text, Is.EqualTo("draft!"));
            Assert.That(grid.TestingDraftText, Is.EqualTo("draft!"));
            Assert.That(grid.GetCellText(0, 0), Is.EqualTo("before"));
            Assert.That(validations, Is.Empty);
            Assert.That(changes, Is.Empty);

            Assert.That(coordinator.HandleFocusedKey(EditorKey.Enter, repeat: false, shift: false, control: false,
                alt: false, super: false, shortcut: false), Is.True);
            Assert.That(grid.HasPendingEdit, Is.False);
            Assert.That(grid.GetCellText(0, 0), Is.EqualTo("draft!"));
            Assert.That(validations, Has.Count.EqualTo(1));
            Assert.That((validations[0].Row, validations[0].Column, validations[0].OldText,
                validations[0].DraftText), Is.EqualTo((0, 0, "before", "draft!")));
            Assert.That(changes, Has.Count.EqualTo(1));
            Assert.That((changes[0].Row, changes[0].Column, changes[0].OldText, changes[0].NewText),
                Is.EqualTo((0, 0, "before", "draft!")));
        }
    }

    [Test]
    public void DataGrid_disabling_a_pressed_cell_releases_capture_once_and_stale_up_cannot_select()
    {
        using var root = new UiRoot();
        var grid = new DataGrid([new DataGridColumn("Value", 120)],
            Enumerable.Range(0, 2).Select(row => (IReadOnlyList<string>)[row == 0 ? "one" : "two"]));
        root.AddChild(grid);
        int hostReleases = 0;
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareText: MeasureText,
            measureText: MeasureMetrics, releaseContentPointerCapture: () => hostReleases++);
        var viewport = new LogicalBounds(0, 0, 600, 180);
        int selections = 0;
        int changes = 0;
        grid.SelectionChanged += (_, _) => selections++;
        grid.CellChanged += (_, _) => changes++;

        coordinator.SetKeyboardFocus(true);
        coordinator.Update(viewport);
        Assert.That(grid.TryGetTestingCell(0, 0, out Control? firstCell, out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(firstCell!, out LogicalBounds firstBounds, out _), Is.True);
        double x = firstBounds.X + firstBounds.Width / 2;
        double y = firstBounds.Y + firstBounds.Height / 2;
        Assert.That(grid.SelectedCell, Is.Null);
        Assert.That(grid.HasPendingEdit, Is.False);
        Assert.That(coordinator.PointerPressed(x, y), Is.True);
        Assert.That(coordinator.HasInputOwner, Is.True);
        Assert.That(hostReleases, Is.Zero);

        grid.IsEnabled = false;
        coordinator.PointerMoved(x, y);
        Assert.That(hostReleases, Is.EqualTo(1));
        Assert.That(coordinator.HasInputOwner, Is.False);
        Assert.That(grid.SelectedCell, Is.Null);
        Assert.That(grid.HasPendingEdit, Is.False);
        Assert.That(selections, Is.Zero);
        Assert.That(changes, Is.Zero);
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("one"));
        Assert.That(grid.GetCellText(1, 0), Is.EqualTo("two"));

        coordinator.PointerReleased(x, y);
        Assert.That(hostReleases, Is.EqualTo(1));
        Assert.That(coordinator.HasInputOwner, Is.False);
        Assert.That(grid.SelectedCell, Is.Null);
        Assert.That(grid.HasPendingEdit, Is.False);
        Assert.That(selections, Is.Zero);
        Assert.That(changes, Is.Zero);
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("one"));
        Assert.That(grid.GetCellText(1, 0), Is.EqualTo("two"));

        grid.IsEnabled = true;
        Assert.That(grid.TryGetTestingCell(0, 0, out Control? currentCell, out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(currentCell!, out LogicalBounds currentBounds, out _), Is.True);
        double currentX = currentBounds.X + currentBounds.Width / 2;
        double currentY = currentBounds.Y + currentBounds.Height / 2;
        Assert.That(coordinator.PointerPressed(currentX, currentY), Is.True);
        coordinator.PointerReleased(currentX, currentY);
        Assert.That(grid.SelectedCell, Is.EqualTo((0, 0)));
        Assert.That(grid.HasPendingEdit, Is.False);
        Assert.That(selections, Is.EqualTo(1));
        Assert.That(changes, Is.Zero);
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("one"));
        Assert.That(grid.GetCellText(1, 0), Is.EqualTo("two"));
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
            Assert.That(coordinator.HasKeyboardFocus, Is.True);
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(display));
            Assert.That(grid.HasPendingEdit, Is.False);
            Assert.That(grid.TestingMountedCellEditorCount, Is.Zero);

            Assert.That(coordinator.PointerPressed(x, y), Is.True);
            coordinator.PointerReleased(x, y);
            Assert.That(grid.HasPendingEdit, Is.True);
            Assert.That(grid.GetFocusCellEditor(0, 0)?.Text, Is.EqualTo("before"));
            Assert.That(grid.TestingMountedCellEditorCount, Is.EqualTo(1));
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(grid.GetFocusCellEditor(0, 0)));
            Assert.That(coordinator.HasKeyboardFocus, Is.True);
        }
    }

    [Test]
    public void DataGrid_pointer_movement_cancels_the_pending_same_cell_click()
    {
        var (_, grid, coordinator) = CreateGrid(["Value"], ["before"]);
        using (coordinator)
        {
            coordinator.SetKeyboardFocus(true);
            coordinator.Update(new LogicalBounds(0, 0, 600, 180));
            Control display = grid.GetFocusCellTarget(0, 0)!;
            Assert.That(coordinator.TryGetDisplayPlacement(display, out LogicalBounds bounds, out _), Is.True);
            double x = bounds.X + bounds.Width / 2, y = bounds.Y + bounds.Height / 2;

            Assert.That(coordinator.PointerPressed(x, y), Is.True);
            coordinator.PointerReleased(x, y);
            Assert.That(grid.HasPendingEdit, Is.False);

            coordinator.PointerMoved(x + 9, y);
            coordinator.PointerMoved(x, y);
            Assert.That(coordinator.PointerPressed(x, y), Is.True);
            coordinator.PointerReleased(x, y);
            Assert.That(grid.HasPendingEdit, Is.False,
                "Returning to the cell after crossing its movement threshold starts a new click sequence.");

            Assert.That(coordinator.PointerPressed(x, y), Is.True);
            coordinator.PointerReleased(x, y);
            Assert.That(grid.HasPendingEdit, Is.True,
                "A fresh same-cell double click still opens the editor.");
        }
    }

    [Test]
    public void DataGrid_focus_change_cancels_the_pending_same_cell_click()
    {
        var (_, grid, coordinator) = CreateGrid(["Value"], ["before"]);
        using (coordinator)
        {
            coordinator.SetKeyboardFocus(true);
            coordinator.Update(new LogicalBounds(0, 0, 600, 180));
            Control display = grid.GetFocusCellTarget(0, 0)!;
            Assert.That(coordinator.TryGetDisplayPlacement(display, out LogicalBounds cellBounds, out _), Is.True);
            double cellX = cellBounds.X + cellBounds.Width / 2, cellY = cellBounds.Y + cellBounds.Height / 2;

            Assert.That(coordinator.PointerPressed(cellX, cellY), Is.True);
            coordinator.PointerReleased(cellX, cellY);
            Assert.That(grid.HasPendingEdit, Is.False);

            coordinator.SetKeyboardFocus(false);
            coordinator.SetKeyboardFocus(true);
            Assert.That(coordinator.PointerPressed(cellX, cellY), Is.True);
            coordinator.PointerReleased(cellX, cellY);
            Assert.That(grid.HasPendingEdit, Is.False,
                "Returning focus to the grid does not reuse a click from before the focus change.");

            Assert.That(coordinator.PointerPressed(cellX, cellY), Is.True);
            coordinator.PointerReleased(cellX, cellY);
            Assert.That(grid.HasPendingEdit, Is.True);
        }
    }

    [Test]
    public void DataGrid_movement_over_another_grid_and_held_button_cancels_the_previous_click()
    {
        var root = new UiRoot();
        var first = new DataGrid([new DataGridColumn("Value", 120)], [ (IReadOnlyList<string>)["first"] ]);
        var second = new DataGrid([new DataGridColumn("Value", 120)], [ (IReadOnlyList<string>)["second"] ]);
        var button = new Button("held");
        root.AddChild(first);
        root.AddChild(second);
        root.AddChild(button);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareText: MeasureText, measureText: MeasureMetrics);
        coordinator.SetKeyboardFocus(true);
        coordinator.Update(new LogicalBounds(0, 0, 600, 800));

        Control firstCell = first.GetFocusCellTarget(0, 0)!;
        Control secondCell = second.GetFocusCellTarget(0, 0)!;
        Assert.That(coordinator.TryGetDisplayPlacement(firstCell, out LogicalBounds firstBounds, out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(secondCell, out LogicalBounds secondBounds, out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(button, out LogicalBounds buttonBounds, out _), Is.True);
        double firstX = firstBounds.X + firstBounds.Width / 2, firstY = firstBounds.Y + firstBounds.Height / 2;
        double secondX = secondBounds.X + secondBounds.Width / 2, secondY = secondBounds.Y + secondBounds.Height / 2;
        double buttonX = buttonBounds.X + buttonBounds.Width / 2, buttonY = buttonBounds.Y + buttonBounds.Height / 2;

        Assert.That(coordinator.PointerPressed(firstX, firstY), Is.True);
        coordinator.PointerReleased(firstX, firstY);
        Assert.That(first.HasPendingEdit, Is.False);

        Assert.That(coordinator.PointerPressed(secondX, secondY), Is.True);
        coordinator.PointerReleased(secondX, secondY);
        Assert.That(second.HasPendingEdit, Is.False);

        Assert.That(coordinator.PointerPressed(buttonX, buttonY), Is.True);
        coordinator.PointerMoved(firstX, firstY);
        coordinator.PointerReleased(firstX, firstY);
        Assert.That(first.HasPendingEdit, Is.False);
        Assert.That(second.HasPendingEdit, Is.False);

        Assert.That(coordinator.PointerPressed(firstX, firstY), Is.True);
        coordinator.PointerReleased(firstX, firstY);
        Assert.That(first.HasPendingEdit, Is.False,
            "The movement and intervening press leave the next first-grid click as a fresh click.");

        Assert.That(coordinator.PointerPressed(firstX, firstY), Is.True);
        coordinator.PointerReleased(firstX, firstY);
        Assert.That(first.HasPendingEdit, Is.True);
    }

    [Test]
    public void DataGrid_recycled_pressed_cell_releases_host_capture_and_stale_up_cannot_select_replacement()
    {
        var root = new UiRoot();
        var grid = new DataGrid([new DataGridColumn("Value", 120)],
            Enumerable.Range(0, 100).Select(row => (IReadOnlyList<string>)[ $"row-{row}" ]));
        root.AddChild(grid);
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
        root.AddChild(grid);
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
        Assert.That(coordinator.HasKeyboardFocus, Is.True);
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(grid.GetFocusCellTarget(0, 0)));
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

            Assert.That(coordinator.ClipboardKeyPressed(EditorKey.Copy, null,
                text => { copied = text; return null; }), Is.True);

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
        root.AddChild(other);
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

            Assert.That(coordinator.ClipboardKeyPressed(EditorKey.Copy, null, writer,
                stillAdmissible: static () => false), Is.False);
            Assert.That(writes, Is.Zero);
            Assert.That(coordinator.ClipboardKeyPressed(EditorKey.Copy, null, writer, stillAdmissible: () =>
            {
                Assert.That(coordinator.SetKeyboardTarget(other), Is.True);
                return true;
            }), Is.False);
            Assert.That(writes, Is.Zero);

            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(other));
            Assert.That(other.Text, Is.Empty);
            Assert.That(other.SelectionStart, Is.Zero);
            Assert.That(other.SelectionLength, Is.Zero);
            // The newly focused ordinary TextBox handles Copy even though it has no selection to write.
            Assert.That(coordinator.ClipboardKeyPressed(EditorKey.Copy, null, writer), Is.True);
            Assert.That(writes, Is.Zero);

            Focus(coordinator, display);
            grid.SetRows([new[] { "replacement" }, new[] { "second" }]);
            coordinator.Update(new LogicalBounds(0, 0, 600, 180));
            Assert.That(coordinator.ClipboardKeyPressed(EditorKey.Copy, null, writer), Is.False);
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
            Assert.That(coordinator.HasKeyboardFocus, Is.True);
            Assert.That(coordinator.HandleFocusedKey(EditorKey.Right, repeat: false, shift: false, control: false,
                alt: false, super: false, shortcut: false), Is.True);
            Assert.That(grid.SelectedCell, Is.EqualTo((0, 2)));
            Assert.That(coordinator.HasKeyboardFocus, Is.True);
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(grid.GetFocusCellTarget(0, 2)));
        }
    }

    [Test]
    public void DataGrid_pointer_click_after_resize_and_virtualisation_commits_the_pinned_draft_once()
    {
        const int rowCount = 100;
        const int clickedRow = 40;
        var root = new UiRoot();
        var grid = new DataGrid([new DataGridColumn("First", 120), new DataGridColumn("Second", 120)],
            Enumerable.Range(0, rowCount).Select(row => (IReadOnlyList<string>)[$"first-{row}", $"second-{row}"]));
        grid.SetAllocatedHeight(320);
        root.AddChild(grid);
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareText: MeasureText, measureText: MeasureMetrics);
        var viewport = new LogicalBounds(0, 0, 600, 360);
        var changes = new List<DataGridCellChangedEventArgs>();
        grid.CommitOnCellClick = true;
        grid.CellChanged += (_, args) => changes.Add(args);

        coordinator.SetKeyboardFocus(true);
        coordinator.Update(viewport);
        Assert.That(grid.SelectCell(0, 0, beginEdit: true), Is.True);
        coordinator.Update(viewport);
        TextBox editor = grid.GetFocusCellEditor(0, 0)!;
        editor.Text = "draft";
        Focus(coordinator, editor);
        Assert.That(grid.TryGetTestingRowElement(1, out _, out _), Is.True);

        grid.SetAllocatedHeight(96);
        coordinator.Update(viewport);
        Assert.That(root.TryGetLayoutBounds(grid.TestingRowsViewport, out LayoutBox small), Is.True);
        grid.SetAllocatedHeight(192);
        coordinator.Update(viewport);
        Assert.That(root.TryGetLayoutBounds(grid.TestingRowsViewport, out LayoutBox large), Is.True);
        Assert.That(large.BorderBox.Height, Is.GreaterThan(small.BorderBox.Height));
        grid.TestingRowsViewport.ScrollTo(clickedRow * 32d);
        coordinator.Update(viewport);

        Assert.That(grid.GetFocusCellEditor(0, 0), Is.SameAs(editor));
        Assert.That(grid.TestingDraftText, Is.EqualTo("draft"));
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("first-0"));
        Assert.That(grid.TryGetTestingRowElement(1, out _, out _), Is.False);
        Assert.That(grid.TryGetTestingRowElement(clickedRow, out _, out _), Is.True);

        Control clickedCell = grid.GetFocusCellTarget(clickedRow, 1)!;
        Assert.That(coordinator.TryGetDisplayPlacement(clickedCell, out LogicalBounds cellBounds,
            out LogicalBounds clipBounds), Is.True);
        LogicalBounds visible = cellBounds.Intersect(clipBounds);
        Assert.That(visible.Width, Is.Positive);
        Assert.That(visible.Height, Is.Positive);
        double clickX = visible.X + visible.Width / 2;
        double clickY = visible.Y + visible.Height / 2;

        Assert.That(coordinator.PointerPressed(clickX, clickY), Is.True);
        coordinator.PointerReleased(clickX, clickY);

        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("draft"));
        Assert.That(grid.HasPendingEdit, Is.False);
        Assert.That(changes, Has.Count.EqualTo(1));
        Assert.That((changes[0].Row, changes[0].Column, changes[0].OldText, changes[0].NewText),
            Is.EqualTo((0, 0, "first-0", "draft")));
        Assert.That(grid.SelectedCell, Is.EqualTo((clickedRow, 1)));
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(clickedCell));
        Assert.That(coordinator.HasKeyboardFocus, Is.True);
        Assert.That(clickedCell.IsFocused, Is.True);
        Assert.That(clickedCell.IsFocusVisible, Is.False);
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
            Assert.That(coordinator.HasKeyboardFocus, Is.True);
            Assert.That(editor.IsFocused, Is.True);
            Assert.That(editor.IsFocusVisible, Is.False);
            Assert.That(clicked.IsFocused, Is.False);
        }
    }

    [Test]
    public void DataGrid_commit_on_cell_click_preserves_focus_taken_by_cell_changed_callback()
    {
        var (root, grid, coordinator) = CreateGrid(["First", "Second"], ["a", "b"]);
        grid.CommitOnCellClick = true;
        var other = new TextBox();
        other.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        root.AddChild(other);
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
        root.AddChild(other);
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
                root.RemoveChild(other);
            };

            double x = bounds.X + bounds.Width / 2, y = bounds.Y + bounds.Height / 2;
            Assert.That(coordinator.PointerPressed(x, y), Is.True);
            coordinator.PointerReleased(x, y);

            Assert.That(grid.GetCellText(0, 0), Is.EqualTo("committed"));
            Assert.That(coordinator.TestingFocusedControl, Is.Null);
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
            Assert.That(coordinator.HandleFocusedKey(EditorKey.F2, repeat: false, shift: false, control: false,
                alt: false, super: false, shortcut: false), Is.True);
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
            Assert.That(coordinator.HasKeyboardFocus, Is.True);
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
        root.AddChild(other);
        using (coordinator)
        {
            coordinator.Update(new LogicalBounds(0, 0, 600, 180));
            Focus(coordinator, grid.GetFocusCellTarget(0, 0)!);
            Assert.That(coordinator.HandleFocusedKey(EditorKey.F2, repeat: false, shift: false, control: false,
                alt: false, super: false, shortcut: false), Is.True);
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
            Assert.That(coordinator.HandleFocusedKey(EditorKey.F2, repeat: false, shift: false, control: false,
                alt: false, super: false, shortcut: false), Is.True);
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
            Assert.That(coordinator.HandleFocusedKey(EditorKey.F2, repeat: false, shift: false, control: false,
                alt: false, super: false, shortcut: false), Is.True);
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
            Assert.That(coordinator.HandleFocusedKey(EditorKey.F2, repeat: false, shift: false, control: false,
                alt: false, super: false, shortcut: false), Is.True);

            grid.SetCellText(0, 0, "external");
            coordinator.Update(new LogicalBounds(0, 0, 600, 180));

            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(display));
            Assert.That(grid.GetCellText(0, 0), Is.EqualTo("external"));
            Assert.That(grid.HasPendingEdit, Is.False);
        }
    }

    [Test]
    public void DataGrid_keyboard_selection_survives_unrelated_text_change_from_SelectionChanged()
    {
        var (root, grid, coordinator) = CreateGrid(["First", "Second"], ["row0", "row1"]);
        using (coordinator)
        {
            coordinator.Update(new LogicalBounds(0, 0, 600, 180));
            Assert.That(grid.SelectCell(0, 0), Is.True);
            Control first = grid.GetFocusCellTarget(0, 0)!;
            Focus(coordinator, first);

            int callbackCount = 0;
            var committedChanges = new List<DataGridCellChangedEventArgs>();
            grid.SelectionChanged += (_, _) =>
            {
                callbackCount++;
                grid.SetCellText(1, 1, $"callback-{callbackCount}");
            };
            grid.CellChanged += (_, args) =>
            {
                if (args.Row == 0 && args.Column == 1) committedChanges.Add(args);
            };

            Assert.That(coordinator.HandleFocusedKey(EditorKey.Right, repeat: false, shift: false, control: false,
                alt: false, super: false, shortcut: false, ownerOnly: true), Is.True);

            Control second = grid.GetFocusCellTarget(0, 1)!;
            Assert.That(callbackCount, Is.EqualTo(1));
            Assert.That(grid.GetCellText(1, 1), Is.EqualTo("callback-1"));
            Assert.That(grid.SelectedCell, Is.EqualTo((0, 1)));
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(second));

            Assert.That(coordinator.HandleFocusedKey(EditorKey.F2, repeat: false, shift: false, control: false,
                alt: false, super: false, shortcut: false, ownerOnly: true), Is.True);
            TextBox editor = grid.GetFocusCellEditor(0, 1)!;
            editor.Text = "draft";
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(editor));

            Assert.That(coordinator.HandleFocusedKey(EditorKey.Tab, repeat: false, shift: false, control: false,
                alt: false, super: false, shortcut: false, ownerOnly: true), Is.True);

            Assert.That(callbackCount, Is.EqualTo(2));
            Assert.That(grid.GetCellText(1, 1), Is.EqualTo("callback-2"));
            Assert.That(grid.SelectedCell, Is.EqualTo((1, 0)));
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(grid.GetFocusCellTarget(1, 0)));
            Assert.That(grid.GetCellText(0, 1), Is.EqualTo("draft"));
            Assert.That(grid.HasPendingEdit, Is.False);
            Assert.That(committedChanges, Has.Count.EqualTo(1));
            Assert.That(committedChanges[0].OldText, Is.EqualTo("row0-1"));
            Assert.That(committedChanges[0].NewText, Is.EqualTo("draft"));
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
        root.AddChild(grid);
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
        root.AddChild(grid);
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

        long calculations = coordinator.FullBlockCalculationCount;
        grid.TestingRowsViewport.ScrollTo(30);
        coordinator.Update(viewport);
        Assert.That(grid.TestingVerticalOffset, Is.EqualTo(30));
        Assert.That(coordinator.FullBlockCalculationCount, Is.EqualTo(calculations),
            "The same rows and tab target can move without another full layout.");

        grid.TestingRowsViewport.ScrollTo(33);
        coordinator.Update(viewport);
        Assert.That(coordinator.FullBlockCalculationCount, Is.GreaterThan(calculations),
            "Crossing the row boundary requires a new tab target even with the same row count.");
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
        root.AddChild(grid);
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

        Assert.That(coordinator.HandleFocusedKey(EditorKey.Right, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);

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
        root.AddChild(grid);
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
        root.AddChild(grid);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareText: MeasureText, measureText: MeasureMetrics,
            prepareTextBox: PrepareTextBox);
        coordinator.Update(new LogicalBounds(0, 0, 600, 320));
        Assert.That(grid.GetFocusCellTarget(90, 0), Is.Null);
        grid.TestingRowsViewport.ScrollTo(90 * 32d);
        coordinator.Update(new LogicalBounds(0, 0, 90, 320));

        Control display = grid.GetFocusCellTarget(90, 0)!;
        ContentMeasurementContext context = new(MeasureText, MeasureMetrics, null, null, PrepareTextBox);
        ContentMeasurement measurement = display.MeasureContent(context, 24);
        PreparedTextLayout prepared = display.PrepareLayoutContent(context, 24, fixedContentHeight: 32)!;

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
        root.AddChild(grid);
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
        root.AddChild(grid);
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
        Assert.That(coordinator.HasKeyboardFocus, Is.True);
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
        var after = new Button("After");
        after.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        root.AddChild(before);
        root.AddChild(grid);
        root.AddChild(after);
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
        Assert.That(coordinator.HasKeyboardFocus, Is.True);

        Assert.That(coordinator.HandleFocusedKey(EditorKey.Down, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);
        Assert.That(grid.SelectedCell, Is.EqualTo((51, 0)));
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(grid.GetFocusCellTarget(51, 0)));

        Assert.That(grid.SelectCell(50, 0), Is.True);
        Assert.That(coordinator.SetKeyboardTarget(after), Is.True);
        grid.TestingRowsViewport.ScrollTo(0);
        coordinator.Update(viewport);
        Assert.That(grid.GetFocusCellTarget(50, 0), Is.Null);

        Assert.That(coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, isRepeat: false, shift: true,
            control: false, alt: false, super: false), Is.True);
        Assert.That(grid.TestingVerticalOffset, Is.EqualTo(50 * 32d).Within(0.01));
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(grid.GetFocusCellTarget(50, 0)));
        Assert.That(coordinator.HandleFocusedKey(EditorKey.Down, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);
        Assert.That(grid.SelectedCell, Is.EqualTo((51, 0)));
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(grid.GetFocusCellTarget(51, 0)));
    }

    [Test]
    public void DataGrid_tab_entry_reveals_row_zero_when_fresh_grid_is_scrolled_away()
    {
        var root = new UiRoot();
        var before = new Button("Before");
        before.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var grid = new DataGrid([new DataGridColumn("Value", 120)],
            Enumerable.Range(0, 100).Select(row => (IReadOnlyList<string>)[row.ToString()]));
        root.AddChild(before);
        root.AddChild(grid);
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
    public void DataGrid_tab_reveal_keeps_focus_changed_by_the_scroll_notification()
    {
        var root = new UiRoot();
        var before = new Button("Before");
        before.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var grid = new DataGrid([new DataGridColumn("Value", 120)],
            Enumerable.Range(0, 100).Select(row => (IReadOnlyList<string>)[row.ToString()]));
        var replacement = new Button("Replacement");
        replacement.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        root.AddChild(before);
        root.AddChild(grid);
        root.AddChild(replacement);

        ControlCoordinator? coordinator = null;
        bool armed = false;
        bool focusChangedDuringReveal = false;
        using var ownedCoordinator = new ControlCoordinator(root, static () => { },
            prepareText: MeasureText, measureText: MeasureMetrics, classifiedChanged: (node, kind) =>
            {
                if (!armed || focusChangedDuringReveal || !ReferenceEquals(node, grid.TestingRowsViewport) ||
                    (kind & UiChangeKind.Layout) == 0) return;

                focusChangedDuringReveal = true;
                Assert.That(coordinator!.SetKeyboardTarget(replacement), Is.True);
            });
        coordinator = ownedCoordinator;

        LogicalBounds viewport = new(0, 0, 600, 400);
        coordinator.Update(viewport);
        Focus(coordinator, before);
        Assert.That(grid.SelectCell(50, 0), Is.True);
        grid.TestingRowsViewport.ScrollTo(0);
        coordinator.Update(viewport);
        Assert.That(grid.GetFocusCellTarget(50, 0), Is.Null);
        armed = true;

        coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, isRepeat: false, shift: false,
            control: false, alt: false, super: false);

        Assert.That(focusChangedDuringReveal, Is.True);
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(replacement));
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

            Assert.That(coordinator.HandleFocusedKey(EditorKey.F2, repeat: true, shift: false, control: false,
                alt: false, super: false, shortcut: false), Is.True);
            Assert.That(grid.HasPendingEdit, Is.False);
            Assert.That(coordinator.HandleFocusedKey(EditorKey.F2, repeat: false, shift: false, control: false,
                alt: false, super: false, shortcut: false), Is.True);
            Assert.That(grid.HasPendingEdit, Is.True);
            Assert.That(grid.SelectedCell, Is.EqualTo((0, 0)));
            TextBox editor = grid.GetFocusCellEditor(0, 0)!;
            Assert.That(editor.Text, Is.EqualTo("before"));
            Assert.That(grid.TestingMountedCellEditorCount, Is.EqualTo(1));
        }
    }

    [Test]
    public void DataGrid_f2_draft_survives_until_its_first_published_placement()
    {
        var (root, grid, coordinator) = CreateGrid(["Value"], ["before"]);
        using (coordinator)
        {
            coordinator.Update(new LogicalBounds(0, 0, 600, 180));
            Assert.That(grid.SelectCell(0, 0), Is.True);
            Control display = grid.GetFocusCellTarget(0, 0)!;
            Focus(coordinator, display);
            Assert.That(display.IsFocused, Is.True);
            Assert.That(display.IsFocusVisible, Is.True);

            Assert.That(coordinator.HandleFocusedKey(EditorKey.F2, repeat: false, shift: false, control: false,
                alt: false, super: false, shortcut: false), Is.True);
            TextBox editor = grid.GetFocusCellEditor(0, 0)!;
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(editor));
            Assert.That(editor.IsFocused, Is.False, "The editor is not focus-published before its first placement.");
            editor.Text = "draft before first layout";
            Assert.That(coordinator.TryGetObservationPlacement(editor, out _, out _), Is.False,
                "The completed layout snapshot does not yet contain the new editor.");

            coordinator.Update(new LogicalBounds(0, 0, 600, 180));

            Assert.That(coordinator.TryGetDisplayPlacement(editor, out _, out _), Is.True);
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(editor));
            Assert.That(editor.IsFocused, Is.True);
            Assert.That(editor.IsFocusVisible, Is.True);
            Assert.That(display.IsFocused, Is.False);
            Assert.That(grid.TestingDraftText, Is.EqualTo("draft before first layout"));
            var changes = new List<DataGridCellChangedEventArgs>();
            grid.CellChanged += (_, args) => changes.Add(args);

            Assert.That(coordinator.HandleFocusedKey(EditorKey.Enter, repeat: false, shift: false, control: false,
                alt: false, super: false, shortcut: false), Is.True);

            Assert.That(grid.GetCellText(0, 0), Is.EqualTo("draft before first layout"));
            Assert.That(grid.HasPendingEdit, Is.False);
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(display));
            Assert.That(display.IsFocused, Is.True);
            Assert.That(display.IsFocusVisible, Is.True);
            Assert.That(editor.IsDisposed, Is.True);
            Assert.That(changes.Select(change => (change.Row, change.Column, change.OldText, change.NewText)),
                Is.EqualTo(new[] { (0, 0, "before", "draft before first layout") }));
        }
    }

    [Test]
    public void DataGrid_focus_loss_during_first_editor_publication_wins_and_later_input_works()
    {
        using var root = new UiRoot();
        var grid = new DataGrid([new DataGridColumn("Value", 120), new DataGridColumn("Next", 120)],
            [["before", "next"]]);
        root.AddChild(grid);
        ControlCoordinator? callbackCoordinator = null;
        TextBox? editor = null;
        bool focusLossPublished = false;
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareText: MeasureText, measureText: MeasureMetrics, classifiedChanged: (node, kind) =>
            {
                if (focusLossPublished || !ReferenceEquals(node, editor) ||
                    (kind & UiChangeKind.State) == 0 || editor?.IsFocused != true) return;

                focusLossPublished = true;
                callbackCoordinator!.SetKeyboardFocus(false);
            });
        callbackCoordinator = coordinator;
        var viewport = new LogicalBounds(0, 0, 600, 180);
        coordinator.Update(viewport);
        Assert.That(grid.SelectCell(0, 0), Is.True);
        Control display = grid.GetFocusCellTarget(0, 0)!;
        Focus(coordinator, display);

        Assert.That(coordinator.HandleFocusedKey(EditorKey.F2, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);
        editor = grid.GetFocusCellEditor(0, 0)!;
        editor.Text = "draft";
        Assert.That(coordinator.TryGetObservationPlacement(editor, out _, out _), Is.False);

        coordinator.Update(viewport);

        Assert.That(focusLossPublished, Is.True);
        Assert.That(coordinator.HasKeyboardFocus, Is.False);
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(editor));
        Assert.That(editor.IsFocused, Is.False);
        Assert.That(editor.IsFocusVisible, Is.False);
        Assert.That(grid.TestingDraftText, Is.EqualTo("draft"));

        Focus(coordinator, editor);
        coordinator.Update(viewport);
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(editor));
        Assert.That(coordinator.TryGetDisplayPlacement(editor, out _, out _), Is.True);
        Assert.That(coordinator.HasKeyboardFocus, Is.True);
        Assert.That(editor.IsFocused, Is.True);
        Assert.That(editor.IsFocusVisible, Is.True);
        Assert.That(coordinator.HandleFocusedKey(EditorKey.Enter, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);

        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("draft"));
        Assert.That(grid.HasPendingEdit, Is.False);
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(display));
        Assert.That(display.IsFocused, Is.True);
        Assert.That(display.IsFocusVisible, Is.True);
        Control nextCell = grid.GetFocusCellTarget(0, 1)!;
        Assert.That(coordinator.TryGetDisplayPlacement(nextCell, out LogicalBounds bounds, out _), Is.True);
        double x = bounds.X + bounds.Width / 2;
        double y = bounds.Y + bounds.Height / 2;
        Assert.That(coordinator.PointerPressed(x, y), Is.True);
        coordinator.PointerReleased(x, y);
        Assert.That(grid.SelectedCell, Is.EqualTo((0, 1)));
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(nextCell));
        Assert.That(nextCell.IsFocused, Is.True);
        Assert.That(nextCell.IsFocusVisible, Is.False);
    }

    [Test]
    public void DataGrid_pointer_click_reveals_the_partially_visible_focused_cell()
    {
        var root = new UiRoot();
        var grid = new DataGrid([new DataGridColumn("Value", 120)],
            Enumerable.Range(0, 100).Select(row => (IReadOnlyList<string>)[row.ToString()]));
        grid.SetAllocatedHeight(260);
        root.AddChild(grid);
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareText: MeasureText, measureText: MeasureMetrics);
        var viewport = new LogicalBounds(0, 0, 600, 320);
        coordinator.Update(viewport);
        Assert.That(grid.SelectCell(6, 0), Is.True);
        Control target = grid.GetFocusCellTarget(6, 0)!;
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(target), Is.True);
        Assert.That(grid.TestingVerticalOffset, Is.Zero);
        Assert.That(coordinator.TryGetDisplayPlacement(target, out LogicalBounds cellBounds,
            out LogicalBounds clipBounds), Is.True);
        LogicalBounds visible = cellBounds.Intersect(clipBounds);
        Assert.That(visible.Height, Is.Positive);
        Assert.That(visible.Height, Is.LessThan(cellBounds.Height));
        double x = visible.X + visible.Width / 2;
        double y = visible.Y + visible.Height / 2;

        Assert.That(coordinator.PointerPressed(x, y), Is.True);
        coordinator.PointerReleased(x, y);

        Assert.That(grid.TestingVerticalOffset, Is.EqualTo(10));
        Assert.That(grid.SelectedCell, Is.EqualTo((6, 0)));
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(target));
        Assert.That(target.IsFocused, Is.True);
        Assert.That(target.IsFocusVisible, Is.False);
        Assert.That(coordinator.TryGetDisplayPlacement(target, out cellBounds, out clipBounds), Is.True);
        Assert.That(cellBounds.Intersect(clipBounds).Height, Is.EqualTo(cellBounds.Height));

        Assert.That(coordinator.HandleFocusedKey(EditorKey.Up, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);
        Control previousRow = grid.GetFocusCellTarget(5, 0)!;
        Assert.That(grid.SelectedCell, Is.EqualTo((5, 0)));
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(previousRow));
        Assert.That(previousRow.IsFocused, Is.True);
        Assert.That(previousRow.IsFocusVisible, Is.True);
        Assert.That(target.IsFocused, Is.False);
    }

    [TestCase(true, false)]
    [TestCase(true, true)]
    [TestCase(false, false)]
    [TestCase(false, true)]
    public void DataGrid_non_text_draft_focus_survives_first_placement_for_a_distant_selection(bool checkBoxColumn,
        bool useEnter)
    {
        DataGridColumn column = checkBoxColumn
            ? DataGridColumn.CheckBox("Enabled", 100)
            : DataGridColumn.FixedChoice("Status", 120, ["New", "Sent"]);
        EditorKey key = useEnter ? EditorKey.Enter : EditorKey.F2;
        string initialValue = checkBoxColumn ? "false" : "New";
        var grid = new DataGrid([column], []);
        grid.SetAllocatedHeight(120);
        grid.TrySetKeyedRows(Enumerable.Range(0, 30)
            .Select(index => new DataGridKeyedRow($"row-{index}", [initialValue])));
        var root = new UiRoot();
        root.AddChild(grid);
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareText: MeasureText, measureText: MeasureMetrics);
        LogicalBounds viewport = new(0, 0, 320, 180);
        coordinator.SetKeyboardFocus(true);
        coordinator.Update(viewport);
        Control originalCell = grid.GetFocusCellTarget(0, 0)!;
        Focus(coordinator, originalCell);
        Assert.That(grid.TrySelectCell("row-25", 0), Is.True);
        Assert.That(grid.GetFocusCellTarget(25, 0), Is.Null, "The selected row is outside the realised viewport.");

        Assert.That(coordinator.HandleFocusedKey(key, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);
        Assert.That(grid.HasPendingEdit, Is.True);
        Control editor = grid.GetFocusCellTarget(25, 0)!;
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(editor), "The owner focuses the draft editor before layout.");

        coordinator.Update(viewport);

        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(editor));
        Assert.That(coordinator.TryGetDisplayPlacement(editor, out _, out _), Is.True);
        if (editor is CheckBox checkbox)
        {
            coordinator.SpacePressed(isRepeat: false);
            Assert.That(checkbox.IsInputPressPressed, Is.True);
            coordinator.SpaceReleased();
            Assert.That(checkbox.IsInputPressPressed, Is.False);
            Assert.That(grid.TestingDraftText, Is.EqualTo("true"));
        }
        else
        {
            var dropDown = (DropDownList)editor;
            dropDown.SelectedIndex = 1;
            Assert.That(grid.TestingDraftText, Is.EqualTo("Sent"));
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

            Assert.That(coordinator.HandleFocusedKey(EditorKey.Enter, repeat: false, shift: false, control: false,
                alt: false, super: false, shortcut: false), Is.True);
            coordinator.Update(viewport);

            TextBox editor = grid.GetFocusCellEditor(0, 1)!;
            Assert.That(grid.HasPendingEdit, Is.True);
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(editor));
            Assert.That(coordinator.HasKeyboardFocus, Is.True);
            Assert.That(coordinator.TryGetDisplayPlacement(editor, out _, out _), Is.True);

            Assert.That(coordinator.EditorKeyPressed(EditorKey.SelectAll, shift: false, control: true,
                expectedTarget: editor), Is.True);
            coordinator.InputText("replacement");
            Assert.That(grid.TestingDraftText, Is.EqualTo("replacement"));
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(editor));
            Assert.That(coordinator.HasKeyboardFocus, Is.True);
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

            Assert.That(coordinator.HandleFocusedKey(EditorKey.Enter, repeat: false, shift: false, control: false,
                alt: false, super: false, shortcut: false), Is.True);
            Assert.That(rejected, Is.True);
            Assert.That(grid.GetCellText(0, 0), Is.EqualTo("before"));
            Assert.That(grid.HasPendingEdit, Is.True);
            Assert.That(grid.TestingDraftText, Is.EqualTo("candidate"));
            Assert.That(grid.SelectedCell, Is.EqualTo((0, 0)));
            Assert.That(coordinator.HasKeyboardFocus, Is.True);
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(grid.GetFocusCellEditor(0, 0)));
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

            Assert.That(coordinator.HandleFocusedKey(EditorKey.Tab, repeat: false, shift: false, control: false,
                alt: false, super: false, shortcut: false), Is.True);
            Assert.That(grid.GetCellText(0, 1), Is.EqualTo("edited"));
            Assert.That(grid.SelectedCell, Is.EqualTo((1, 0)));
            Assert.That(grid.HasPendingEdit, Is.False);
            Assert.That(coordinator.HasKeyboardFocus, Is.True);
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(grid.GetFocusCellTarget(1, 0)));
        }
    }

    [Test]
    public void DataGrid_tab_from_final_cell_commits_then_yields_for_traversal()
    {
        var (root, grid, coordinator) = CreateGrid(["Value"], ["last"]);
        var next = new Button("Next");
        next.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        root.AddChild(next);
        grid.SetAllocatedHeight(120);
        using (coordinator)
        {
            Assert.That(grid.SelectCell(0, 0, beginEdit: true), Is.True);
            coordinator.Update(new LogicalBounds(0, 0, 600, 180));
            Focus(coordinator, grid.GetFocusCellEditor(0, 0)!);
            grid.GetFocusCellEditor(0, 0)!.Text = "committed";

            Assert.That(coordinator.HandleFocusedKey(EditorKey.Tab, repeat: false, shift: false, control: false,
                alt: false, super: false, shortcut: false), Is.True);
            Assert.That(grid.GetCellText(0, 0), Is.EqualTo("committed"));
            Assert.That(grid.HasPendingEdit, Is.False);
            Assert.That(grid.SelectedCell, Is.EqualTo((0, 0)));
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(next));
            Assert.That(grid.TestingMountedCellEditorCount, Is.Zero);
        }
    }

    [Test]
    public void DataGrid_unchanged_reverse_tab_commits_without_change_and_yields_at_the_first_cell()
    {
        var (root, grid, coordinator) = CreateGrid(["First", "Second"], ["a", "b"]);
        var previous = new Button("Previous");
        previous.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        root.InsertChild(0, previous);
        grid.SetAllocatedHeight(120);
        using (root)
        using (coordinator)
        {
            var viewport = new LogicalBounds(0, 0, 600, 220);
            var validations = new List<DataGridCellValidatingEventArgs>();
            int changes = 0;
            grid.CellValidating += (_, args) => validations.Add(args);
            grid.CellChanged += (_, _) => changes++;

            coordinator.SetKeyboardFocus(true);
            Assert.That(grid.SelectCell(1, 0, beginEdit: true), Is.True);
            coordinator.Update(viewport);
            TextBox lastRowFirstColumn = grid.GetFocusCellEditor(1, 0)!;
            Assert.That(lastRowFirstColumn.Text, Is.EqualTo("b-0"));
            Assert.That(coordinator.TryRequestFocus(grid, static () => true), Is.True);
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(lastRowFirstColumn));

            Assert.That(coordinator.HandleFocusedKey(EditorKey.Tab, repeat: false, shift: true, control: false,
                alt: false, super: false, shortcut: false), Is.True);
            Assert.That(grid.HasPendingEdit, Is.False);
            Assert.That(grid.GetCellText(0, 0), Is.EqualTo("a-0"));
            Assert.That(grid.GetCellText(0, 1), Is.EqualTo("a-1"));
            Assert.That(grid.GetCellText(1, 0), Is.EqualTo("b-0"));
            Assert.That(grid.GetCellText(1, 1), Is.EqualTo("b-1"));
            Assert.That(grid.SelectedCell, Is.EqualTo((0, 1)));
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(grid.GetFocusCellTarget(0, 1)));
            Assert.That(validations, Has.Count.EqualTo(1));
            Assert.That((validations[0].Row, validations[0].Column, validations[0].OldText,
                validations[0].DraftText), Is.EqualTo((1, 0, "b-0", "b-0")));
            Assert.That(changes, Is.Zero);

            Assert.That(grid.SelectCell(0, 0, beginEdit: true), Is.True);
            TextBox firstCellEditor = grid.GetFocusCellEditor(0, 0)!;
            Assert.That(coordinator.TryRequestFocus(grid, static () => true), Is.True);
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(firstCellEditor));
            Assert.That(coordinator.HandleFocusedKey(EditorKey.Tab, repeat: false, shift: true, control: false,
                alt: false, super: false, shortcut: false), Is.True);

            Assert.That(grid.HasPendingEdit, Is.False);
            Assert.That(grid.GetCellText(0, 0), Is.EqualTo("a-0"));
            Assert.That(grid.SelectedCell, Is.EqualTo((0, 0)));
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(previous));
            Assert.That(validations, Has.Count.EqualTo(2));
            Assert.That((validations[1].Row, validations[1].Column, validations[1].OldText,
                validations[1].DraftText), Is.EqualTo((0, 0, "a-0", "a-0")));
            Assert.That(changes, Is.Zero);
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void DataGrid_returning_to_another_cell_applies_the_pending_edit_click_policy(bool commitOnClick)
    {
        var (root, grid, coordinator) = CreateGrid(["First", "Second"], ["a"]);
        using (root)
        using (coordinator)
        {
            var parkDraft = new CheckBox();
            parkDraft.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            root.AddChild(parkDraft);
            grid.CommitOnCellClick = commitOnClick;
            var viewport = new LogicalBounds(0, 0, 600, 360);
            int changes = 0;
            DataGridCellChangedEventArgs? changed = null;
            grid.CellChanged += (_, args) =>
            {
                changes++;
                changed = args;
            };

            coordinator.SetKeyboardFocus(true);
            Assert.That(grid.SelectCell(0, 0, beginEdit: true), Is.True);
            coordinator.Update(viewport);
            TextBox editor = grid.GetFocusCellEditor(0, 0)!;
            Assert.That(coordinator.TryRequestFocus(grid, static () => true), Is.True);
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(editor));
            editor.Text = "draft";
            Assert.That(grid.TestingDraftText, Is.EqualTo("draft"));
            Assert.That(grid.GetCellText(0, 0), Is.EqualTo("a-0"));
            Assert.That(grid.SelectedCell, Is.EqualTo((0, 0)));

            Click(parkDraft);
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(parkDraft));
            Assert.That(parkDraft.IsChecked, Is.True);
            Assert.That(grid.SelectedCell, Is.EqualTo((0, 0)));
            Assert.That(grid.HasPendingEdit, Is.True);
            Assert.That(grid.GetFocusCellEditor(0, 0), Is.SameAs(editor));
            Assert.That(grid.TestingDraftText, Is.EqualTo("draft"));
            Assert.That(grid.GetCellText(0, 0), Is.EqualTo("a-0"));
            Assert.That(changes, Is.Zero);

            Control otherCell = grid.GetFocusCellTarget(0, 1)!;
            Click(otherCell);
            if (commitOnClick)
            {
                Assert.That(grid.SelectedCell, Is.EqualTo((0, 0)));
                Assert.That(grid.HasPendingEdit, Is.True);
                Assert.That(grid.GetFocusCellEditor(0, 0), Is.SameAs(editor));
                Assert.That(grid.TestingDraftText, Is.EqualTo("draft"));
                Assert.That(grid.GetCellText(0, 0), Is.EqualTo("a-0"));
                Assert.That(coordinator.TestingFocusedControl, Is.SameAs(editor));
                Assert.That(changes, Is.Zero);

                Click(otherCell);
                Assert.That(grid.HasPendingEdit, Is.False);
                Assert.That(grid.GetCellText(0, 0), Is.EqualTo("draft"));
                Assert.That(grid.SelectedCell, Is.EqualTo((0, 1)));
                Assert.That(coordinator.TestingFocusedControl, Is.SameAs(grid.GetFocusCellTarget(0, 1)));
                Assert.That(changes, Is.EqualTo(1));
                Assert.That(changed, Is.Not.Null);
                Assert.That((changed!.Row, changed.Column, changed.OldText, changed.NewText),
                    Is.EqualTo((0, 0, "a-0", "draft")));
            }
            else
            {
                Assert.That(grid.SelectedCell, Is.EqualTo((0, 1)));
                Assert.That(grid.HasPendingEdit, Is.False);
                Assert.That(grid.GetCellText(0, 0), Is.EqualTo("a-0"));
                Assert.That(coordinator.TestingFocusedControl, Is.SameAs(grid.GetFocusCellTarget(0, 1)));
                Assert.That(changes, Is.Zero);
            }
        }

        void Click(Control target)
        {
            Assert.That(coordinator.TryGetDisplayPlacement(target, out LogicalBounds bounds, out _), Is.True);
            double x = bounds.X + bounds.Width / 2;
            double y = bounds.Y + bounds.Height / 2;
            Assert.That(coordinator.PointerPressed(x, y), Is.True);
            coordinator.PointerReleased(x, y);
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

            Assert.That(coordinator.HandleFocusedKey(EditorKey.Tab, repeat: false, shift: false, control: false,
                alt: false, super: false, shortcut: false), Is.True);
            Assert.That(grid.GetCellText(0, 0), Is.EqualTo("before"));
            Assert.That(grid.HasPendingEdit, Is.True);
            Assert.That(grid.TestingDraftText, Is.EqualTo("draft"));
            Assert.That(grid.SelectedCell, Is.EqualTo((0, 0)));
            Assert.That(coordinator.HasKeyboardFocus, Is.True);
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(editor));
        }
    }

    [Test]
    public void DataGrid_keyboard_moves_reveal_the_selected_cell_through_its_viewports()
    {
        var root = new UiRoot();
        int rowCount = 8;
        var grid = new DataGrid(
            [new DataGridColumn("First", 120), new DataGridColumn("Second", 120), new DataGridColumn("Note", 120)],
            Enumerable.Range(0, rowCount).Select(row => (IReadOnlyList<string>)["a", "b", $"note-{row}"]));
        grid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        grid.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(240));
        grid.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(150));
        var panel = new ScrollPanel(100);
        var spacer = new UiElement();
        spacer.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        spacer.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(90));
        panel.Content.AddChild(spacer);
        panel.Content.AddChild(grid);
        root.AddChild(panel);

        using var coordinator = new ControlCoordinator(root, static () => { }, prepareText: MeasureText,
            measureText: MeasureMetrics);
        LogicalBounds viewport = new(0, 0, 260, 200);
        coordinator.Update(viewport);
        coordinator.SetKeyboardFocus(true);
        Assert.That(grid.SelectCell(0, 1), Is.True);
        Assert.That(grid.TryGetTestingCell(0, 1, out Control? second, out _), Is.True);
        Assert.That(second, Is.Not.Null);
        Focus(coordinator, second!);

        Assert.That(coordinator.HandleFocusedKey(EditorKey.Right, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);

        Assert.That(grid.SelectedCell, Is.EqualTo((0, 2)));
        Assert.That(grid.TestingHorizontalOffset, Is.GreaterThan(0));
        Assert.That(grid.TryGetTestingCell(0, 2, out Control? note, out _), Is.True);
        Assert.That(note, Is.Not.Null);
        Assert.That(coordinator.TryGetDisplayPlacement(note!, out LogicalBounds noteBounds, out LogicalBounds noteClip), Is.True);
        Assert.That(noteBounds.Right, Is.LessThanOrEqualTo(noteClip.Right + 0.01));
        Assert.That(grid.TryGetTestingHeader(2, out Label? noteHeader), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(noteHeader!, out LogicalBounds headerBounds, out LogicalBounds headerClip), Is.True);
        Assert.That(headerBounds.X, Is.EqualTo(noteBounds.X).Within(0.01));
        Assert.That(headerBounds.Right, Is.LessThanOrEqualTo(headerClip.Right + 0.01));
        Assert.That(panel.Viewport.ScrollOffsetY, Is.GreaterThan(0));

        grid.TestingRowsViewport.ScrollTo(55);
        coordinator.Update(viewport);
        Assert.That(grid.TestingVerticalOffset, Is.EqualTo(55).Within(0.01));
        Assert.That(grid.TryGetTestingCell(1, 2, out Control? partlyClippedNote, out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(partlyClippedNote!, out LogicalBounds beforeDownBounds,
            out LogicalBounds beforeDownClip), Is.True);
        Assert.That(beforeDownBounds.Y < beforeDownClip.Y - 0.01 ||
            beforeDownBounds.Bottom > beforeDownClip.Bottom + 0.01, Is.True,
            "The row selected by Down must start partly outside the rows viewport.");
        Assert.That(coordinator.HandleFocusedKey(EditorKey.Down, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);

        Assert.That(grid.SelectedCell, Is.EqualTo((1, 2)));
        Assert.That(grid.TryGetTestingCell(1, 2, out Control? lowerNote, out _), Is.True);
        Assert.That(lowerNote, Is.Not.Null);
        Assert.That(coordinator.TryGetDisplayPlacement(lowerNote!, out LogicalBounds lowerBounds, out LogicalBounds lowerClip), Is.True);
        Assert.That(lowerBounds.Y, Is.GreaterThanOrEqualTo(lowerClip.Y - 0.01));
        Assert.That(lowerBounds.Bottom, Is.LessThanOrEqualTo(lowerClip.Bottom + 0.01));

        panel.Viewport.ScrollTo(panel.Viewport.ScrollOffsetX, double.MaxValue);
        coordinator.Update(viewport);
        grid.TestingRowsViewport.ScrollTo(double.MaxValue);
        coordinator.Update(viewport);

        int previousRow = rowCount - 2;
        int lastRow = rowCount - 1;
        Assert.That(grid.SelectCell(previousRow, 2), Is.True);
        coordinator.Update(viewport);
        Assert.That(grid.TryGetTestingCell(previousRow, 2, out Control? previousNote, out _), Is.True);
        Assert.That(previousNote, Is.Not.Null);
        Focus(coordinator, previousNote!);
        Assert.That(grid.TryGetTestingCell(lastRow, 2, out Control? lastNote, out _), Is.True);
        Assert.That(lastNote, Is.Not.Null);
        Assert.That(coordinator.TryGetDisplayPlacement(previousNote!, out LogicalBounds previousBounds, out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(lastNote!, out LogicalBounds lastBounds, out _), Is.True);
        double rowHeight = lastBounds.Y - previousBounds.Y;
        Assert.That(rowHeight, Is.GreaterThan(0));

        grid.TestingRowsViewport.ScrollTo(Math.Max(0, grid.TestingVerticalOffset - rowHeight / 2));
        coordinator.Update(viewport);

        Assert.That(coordinator.TryGetDisplayPlacement(lastNote!, out LogicalBounds beforeDownBottomBounds,
            out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(grid.TestingRowsViewport,
            out LogicalBounds rowsViewportBounds, out _), Is.True);
        Assert.That(beforeDownBottomBounds.Y, Is.GreaterThanOrEqualTo(rowsViewportBounds.Y - 0.01));
        Assert.That(beforeDownBottomBounds.Bottom, Is.GreaterThan(rowsViewportBounds.Bottom + 0.01),
            "The row below the selected cell must be visible at the top and clipped at the bottom before Down.");

        Assert.That(coordinator.HandleFocusedKey(EditorKey.Down, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);

        Assert.That(grid.SelectedCell, Is.EqualTo((lastRow, 2)));
        Assert.That(coordinator.TryGetDisplayPlacement(lastNote!, out LogicalBounds revealedBottomBounds,
            out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(grid.TestingRowsViewport,
            out rowsViewportBounds, out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(panel.Viewport,
            out LogicalBounds panelViewportBounds, out _), Is.True);
        Assert.That(revealedBottomBounds.Y, Is.GreaterThanOrEqualTo(rowsViewportBounds.Y - 0.01));
        Assert.That(revealedBottomBounds.Bottom, Is.LessThanOrEqualTo(rowsViewportBounds.Bottom + 0.01));
        Assert.That(revealedBottomBounds.Y, Is.GreaterThanOrEqualTo(panelViewportBounds.Y - 0.01));
        Assert.That(revealedBottomBounds.Bottom, Is.LessThanOrEqualTo(panelViewportBounds.Bottom + 0.01));

        Assert.That(grid.SelectCell(0, 1, beginEdit: true), Is.True);
        coordinator.Update(viewport);
        TextBox forwardEditor = grid.GetFocusCellEditor(0, 1)!;
        Focus(coordinator, forwardEditor);
        forwardEditor.Text = "forward";
        Assert.That(coordinator.HandleFocusedKey(EditorKey.Tab, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);
        Assert.That(grid.SelectedCell, Is.EqualTo((0, 2)));
        Assert.That(grid.GetCellText(0, 1), Is.EqualTo("forward"));
        Assert.That(grid.TryGetTestingCell(0, 2, out Control? forwardTarget, out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(forwardTarget!, out LogicalBounds forwardBounds,
            out LogicalBounds forwardClip), Is.True);
        Assert.That(forwardBounds.Right, Is.LessThanOrEqualTo(forwardClip.Right + 0.01));

        Assert.That(grid.SelectCell(0, 2, beginEdit: true), Is.True);
        coordinator.Update(viewport);
        TextBox reverseEditor = grid.GetFocusCellEditor(0, 2)!;
        Focus(coordinator, reverseEditor);
        reverseEditor.Text = "reverse";
        Assert.That(coordinator.HandleFocusedKey(EditorKey.Tab, repeat: false, shift: true, control: false,
            alt: false, super: false, shortcut: false), Is.True);
        Assert.That(grid.SelectedCell, Is.EqualTo((0, 1)));
        Assert.That(grid.GetCellText(0, 2), Is.EqualTo("reverse"));
        Assert.That(grid.TryGetTestingCell(0, 1, out Control? reverseTarget, out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(reverseTarget!, out LogicalBounds reverseBounds,
            out LogicalBounds reverseClip), Is.True);
        Assert.That(reverseBounds.X, Is.GreaterThanOrEqualTo(reverseClip.X - 0.01));
        Assert.That(reverseBounds.Right, Is.LessThanOrEqualTo(reverseClip.Right + 0.01));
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

            Assert.That(coordinator.HandleFocusedKey(EditorKey.Right, repeat: false, shift: false, control: false,
                alt: false, super: false, shortcut: false), Is.True);
            coordinator.SpacePressed(isRepeat: false);
            coordinator.SpaceReleased();
            Assert.That(clicks, Is.EqualTo(new[] { 0, 0, 1 }));

            Assert.That(coordinator.HandleFocusedKey(EditorKey.Home, repeat: false, shift: false, control: false,
                alt: false, super: false, shortcut: false), Is.True);
            coordinator.SpacePressed(isRepeat: false);
            coordinator.SpaceReleased();
            Assert.That(clicks, Is.EqualTo(new[] { 1, 0, 1 }));

            Assert.That(coordinator.HandleFocusedKey(EditorKey.End, repeat: false, shift: false, control: false,
                alt: false, super: false, shortcut: false), Is.True);
            coordinator.SpacePressed(isRepeat: false);
            coordinator.SpaceReleased();
            Assert.That(clicks, Is.EqualTo(new[] { 1, 0, 2 }));
        }
    }

    [Test]
    public void Toolbar_semantic_invocation_checks_the_current_button_without_a_press()
    {
        var (_, toolbar, buttons, coordinator) = CreateToolbar("Target");
        using (coordinator)
        {
            Button original = buttons[0];
            int originalClicks = 0;
            original.Click += (_, _) => originalClicks++;
            coordinator.Update(new LogicalBounds(0, 0, 480, 80));

            Assert.That(coordinator.TryInvoke(original), Is.True);
            Assert.That(originalClicks, Is.EqualTo(1));
            Assert.That(original.IsPressed, Is.False);
            Assert.That(coordinator.HasMouseInteraction, Is.False);
            Assert.That(coordinator.TestingFocusedControl, Is.Null);

            original.IsEnabled = false;
            Assert.That(coordinator.TryInvoke(original), Is.False);
            Assert.That(originalClicks, Is.EqualTo(1));
            Assert.That(coordinator.TestingFocusedControl, Is.Null);

            original.IsEnabled = true;
            var replacement = new Button("Replacement");
            toolbar.RemoveChild(original);
            toolbar.AddChild(replacement);
            int replacementClicks = 0;
            replacement.Click += (_, _) => replacementClicks++;

            Assert.That(coordinator.TryInvoke(replacement), Is.True);
            Assert.That(coordinator.TryInvoke(original), Is.False);
            Assert.That(originalClicks, Is.EqualTo(1));
            Assert.That(replacementClicks, Is.EqualTo(1));
            Assert.That(replacement.IsPressed, Is.False);
            Assert.That(coordinator.HasMouseInteraction, Is.False);
            Assert.That(coordinator.TestingFocusedControl, Is.Null);
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Toolbar_mouse_press_cancelled_by_disable_or_replacement_does_not_click(bool replaceButton)
    {
        var (_, toolbar, buttons, coordinator) = CreateToolbar("Target");
        using (coordinator)
        {
            Button pressedButton = buttons[0];
            Button currentButton = pressedButton;
            int clicks = 0;
            pressedButton.Click += (_, _) => clicks++;
            coordinator.Update(new LogicalBounds(0, 0, 480, 80));
            LogicalBounds bounds = Bounds(coordinator, pressedButton);
            double x = bounds.X + bounds.Width / 2;
            double y = bounds.Y + bounds.Height / 2;

            Assert.That(coordinator.PointerPressed(x, y), Is.True);
            Assert.That(coordinator.HasMouseInteraction, Is.True);

            if (replaceButton)
            {
                var replacement = new Button("Replacement");
                replacement.Click += (_, _) => clicks++;
                toolbar.RemoveChild(pressedButton);
                toolbar.AddChild(replacement);
                currentButton = replacement;
            }
            else
            {
                toolbar.IsEnabled = false;
                toolbar.IsEnabled = true;
            }

            coordinator.Update(new LogicalBounds(0, 0, 480, 80));
            coordinator.PointerReleased(x, y);

            Assert.That(clicks, Is.Zero);
            Assert.That(pressedButton.IsPressed, Is.False);
            Assert.That(currentButton.IsPressed, Is.False);
            Assert.That(coordinator.HasMouseInteraction, Is.False);

            LogicalBounds currentBounds = Bounds(coordinator, currentButton);
            double currentX = currentBounds.X + currentBounds.Width / 2;
            double currentY = currentBounds.Y + currentBounds.Height / 2;
            Assert.That(coordinator.PointerPressed(currentX, currentY), Is.True);
            coordinator.PointerReleased(currentX, currentY);

            Assert.That(clicks, Is.EqualTo(1));
            Assert.That(currentButton.IsPressed, Is.False);
            Assert.That(coordinator.HasMouseInteraction, Is.False);
        }
    }

    [Test]
    public void Toolbar_navigation_remembers_live_button_when_target_is_removed_during_focus()
    {
        var fixture = CreateButtonReleaseParts(inToolbar: true);
        var toolbar = (ToolBar)fixture.Button.Parent!;
        var removedButton = new Button("Removed");
        toolbar.AddChild(removedButton);

        bool removeWhenFocused = false;
        bool removedDuringFocus = false;
        ControlCoordinator coordinator = null!;
        coordinator = CreateButtonReleaseCoordinator(fixture,
            (node, kind) =>
            {
                if (!removeWhenFocused || removedDuringFocus || !ReferenceEquals(node, removedButton) ||
                    kind != UiChangeKind.State || !ReferenceEquals(coordinator.TestingFocusedControl, removedButton))
                    return;

                removedDuringFocus = true;
                toolbar.RemoveChild(removedButton);
            });
        using (coordinator)
        {
            LogicalBounds viewport = new(0, 0, 400, 160);
            coordinator.Update(viewport);
            Focus(coordinator, fixture.Button);
            int removedClicks = 0;
            int liveClicks = 0;
            removedButton.Click += (_, _) => removedClicks++;
            fixture.Button.Click += (_, _) => liveClicks++;
            removeWhenFocused = true;

            coordinator.HandleFocusedKey(EditorKey.Right, repeat: false, shift: false, control: false,
                alt: false, super: false, shortcut: false);

            Assert.That(removedDuringFocus, Is.True);
            Assert.That(removedButton.Parent, Is.Null);
            Assert.That(coordinator.IsFocusedControlForOwner(removedButton), Is.False);
            Assert.That(coordinator.TryInvoke(removedButton), Is.False);
            Assert.That(removedClicks, Is.Zero);

            Assert.That(coordinator.SetKeyboardTarget(fixture.Other), Is.True);
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(fixture.Other));
            Assert.That(coordinator.FocusNext(backwards: true), Is.True);
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(fixture.Button));
            coordinator.SpacePressed(isRepeat: false);
            coordinator.SpaceReleased();

            Assert.That(liveClicks, Is.EqualTo(1));
            Assert.That(fixture.Button.IsPressed, Is.False);
        }
    }

    [Test]
    public void Toolbar_overflow_keeps_original_buttons_and_moves_focus_with_the_committed_prefix()
    {
        var (_, toolbar, buttons, coordinator) = CreateToolbar("One", "Two", "Three");
        using (coordinator)
        {
            toolbar.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
            toolbar.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
            toolbar.LocalStyle.Set(LayoutProperties.Wrap, FlexWrap.NoWrap);
            toolbar.LocalStyle.Set(LayoutProperties.ColumnGap, 0d);
            toolbar.LocalStyle.Set(LayoutProperties.PaddingLeft, 0d);
            toolbar.LocalStyle.Set(LayoutProperties.PaddingRight, 0d);
            toolbar.LocalStyle.Set(LayoutProperties.BorderLeftWidth, LayoutLength.Pixels(0));
            toolbar.LocalStyle.Set(LayoutProperties.BorderRightWidth, LayoutLength.Pixels(0));
            toolbar.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
            toolbar.IsOverflowEnabled = true;
            Button more = toolbar.OverflowButton!;
            more.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
            more.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(50));
            more.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
            more.LocalStyle.Set(LayoutProperties.MarginLeft, 0d);
            more.LocalStyle.Set(LayoutProperties.MarginRight, 0d);
            foreach (Button button in buttons) StyleCommand(button);

            void Arrange(double width)
            {
                toolbar.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width));
                coordinator.Update(new LogicalBounds(0, 0, 320, 80));
            }

            Arrange(210);
            foreach (Button button in buttons)
                Assert.That(coordinator.TryGetDisplayPlacement(button, out _, out _), Is.True);
            Assert.That(coordinator.TryGetDisplayPlacement(more, out _, out _), Is.False);

            coordinator.SetKeyboardFocus(true);
            Focus(coordinator, buttons[1]);
            Arrange(209);
            Assert.That(coordinator.TryGetDisplayPlacement(buttons[0], out _, out _), Is.True);
            Assert.That(coordinator.TryGetDisplayPlacement(buttons[1], out _, out _), Is.True);
            Assert.That(coordinator.TryGetDisplayPlacement(buttons[2], out _, out _), Is.False);
            Assert.That(coordinator.TryGetDisplayPlacement(more, out _, out _), Is.True);

            Arrange(50);
            Assert.That(buttons.All(button => !coordinator.TryGetDisplayPlacement(button, out _, out _)), Is.True);
            Assert.That(coordinator.TryGetDisplayPlacement(more, out _, out _), Is.True);
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(more));
            Assert.That(buttons.All(button => ReferenceEquals(button.Parent, toolbar)), Is.True);

            Arrange(25);
            Assert.That(coordinator.TryGetDisplayPlacement(more, out LogicalBounds moreBounds, out LogicalBounds moreClip), Is.True);
            LogicalBounds visibleMoreBounds = moreBounds.Intersect(moreClip);
            Assert.That(visibleMoreBounds.Width, Is.EqualTo(25));
            Assert.That(visibleMoreBounds.Height, Is.GreaterThan(0));
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(more));
            Assert.That(more.Parent, Is.SameAs(toolbar));
            Assert.That(buttons.All(button => button.Parent == toolbar), Is.True);

            Arrange(210);
            Assert.That(coordinator.TryGetDisplayPlacement(more, out _, out _), Is.False);
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(buttons[1]));
            Assert.That(buttons.All(button => ReferenceEquals(button.Parent, toolbar)), Is.True);

            buttons[1].LocalStyle.Set(StyleProperties.Visibility, VisibilityMode.Hidden);
            Arrange(140);
            Assert.That(coordinator.HasPlacement(more), Is.False);

            Arrange(120);
            Assert.That(coordinator.HasPlacement(buttons[0]), Is.True);
            Assert.That(coordinator.HasPlacement(buttons[2]), Is.False);
            Assert.That(toolbar.GetOverflowCommands(coordinator.HasPlacement, static _ => true)
                    .Select(command => command.Button),
                Is.EqualTo(new[] { buttons[2] }));

            Button addedAfterMore = AddCommand("Later");
            Button addedAfterMoreToo = AddCommand("Later too");
            Arrange(260);
            Assert.That(coordinator.HasPlacement(buttons[0]), Is.True);
            Assert.That(coordinator.HasPlacement(buttons[2]), Is.True);
            Assert.That(coordinator.HasPlacement(addedAfterMore), Is.True);
            Assert.That(coordinator.HasPlacement(addedAfterMoreToo), Is.False);
            Assert.That(coordinator.HasPlacement(more), Is.True);
            Assert.That(coordinator.TryGetDisplayBounds(addedAfterMore, out LogicalBounds laterBounds), Is.True);
            Assert.That(coordinator.TryGetDisplayBounds(more, out LogicalBounds addedMoreBounds), Is.True);
            Assert.That(laterBounds.X, Is.LessThan(addedMoreBounds.X));
            Assert.That(toolbar.GetOverflowCommands(coordinator.HasPlacement, static _ => true)
                    .Select(command => command.Button),
                Is.EqualTo(new[] { addedAfterMoreToo }));

            void StyleCommand(Button button)
            {
                button.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(70));
                button.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
                button.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
                button.LocalStyle.Set(LayoutProperties.MarginLeft, 0d);
                button.LocalStyle.Set(LayoutProperties.MarginRight, 0d);
                button.LocalStyle.Set(LayoutProperties.FlexShrink, 0);
            }

            Button AddCommand(string caption)
            {
                var button = new Button(caption);
                StyleCommand(button);
                toolbar.AddChild(button);
                return button;
            }
        }
    }

    [TestCase(LayoutDisplay.Flex)]
    [TestCase(LayoutDisplay.Block)]
    public void Toolbar_overflow_rejects_an_incompatible_layout(LayoutDisplay display)
    {
        var (_, toolbar, _, coordinator) = CreateToolbar("Save");
        using (coordinator)
        {
            toolbar.LocalStyle.Set(LayoutProperties.Display, display);
            toolbar.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
            toolbar.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(160));
            toolbar.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(80));
            toolbar.IsOverflowEnabled = true;

            LayoutValidationException error = Assert.Throws<LayoutValidationException>(() =>
                coordinator.Update(new LogicalBounds(0, 0, 160, 80)))!;
            Assert.That(error.Message, Does.Contain("horizontal, non-wrapping row"));
        }
    }

    [Test]
    public void Toolbar_overflow_and_menu_bar_header_are_mutually_exclusive()
    {
        var (_, headerFirstToolbar, headerFirstButtons, headerFirstCoordinator) = CreateToolbar("Save");
        using (headerFirstCoordinator)
        {
            Assert.That(headerFirstCoordinator.SetMenuBarHeaders([headerFirstButtons[0]], registrationId: 1), Is.True);
            Assert.That(headerFirstButtons[0].IsMenuBarHeaderRole, Is.True);

            Assert.That(() => headerFirstToolbar.IsOverflowEnabled = true,
                Throws.TypeOf<InvalidOperationException>());
            Assert.That(headerFirstToolbar.IsOverflowEnabled, Is.False);
            Assert.That(headerFirstToolbar.OverflowButton, Is.Null);
            Assert.That(headerFirstButtons[0].IsMenuBarHeaderRole, Is.True);
        }

        var (_, overflowFirstToolbar, overflowFirstButtons, overflowFirstCoordinator) = CreateToolbar("Save");
        using (overflowFirstCoordinator)
        {
            overflowFirstToolbar.IsOverflowEnabled = true;
            Button moreButton = overflowFirstToolbar.OverflowButton!;

            Assert.That(overflowFirstCoordinator.SetMenuBarHeaders([overflowFirstButtons[0]], registrationId: 1), Is.False);
            Assert.That(overflowFirstToolbar.IsOverflowEnabled, Is.True);
            Assert.That(overflowFirstToolbar.OverflowButton, Is.SameAs(moreButton));
            Assert.That(overflowFirstButtons[0].IsMenuBarHeaderRole, Is.False);
        }
    }

    [Test]
    public void Toolbar_click_callback_can_start_a_sibling_press_that_survives_old_release_cleanup()
    {
        var (root, toolbar, buttons, coordinator) = CreateToolbar("First", "Successor");
        using (coordinator)
        {
            coordinator.Update(new LogicalBounds(0, 0, 480, 80));
            Button original = buttons[0];
            Button successor = buttons[1];
            Assert.That(original.Parent, Is.SameAs(toolbar));
            Assert.That(successor.Parent, Is.SameAs(toolbar));
            Assert.That(coordinator.TryGetDisplayPlacement(original, out LogicalBounds originalBounds, out _), Is.True);
            Assert.That(coordinator.TryGetDisplayPlacement(successor, out LogicalBounds successorBounds, out _), Is.True);
            double originalX = originalBounds.X + originalBounds.Width / 2;
            double originalY = originalBounds.Y + originalBounds.Height / 2;
            double successorX = successorBounds.X + successorBounds.Width / 2;
            double successorY = successorBounds.Y + successorBounds.Height / 2;
            long originalAttachment = original.AttachmentVersion;
            long successorAttachment = successor.AttachmentVersion;
            int originalClicks = 0;
            int successorClicks = 0;
            bool successorPressAccepted = false;
            original.Click += (_, _) =>
            {
                originalClicks++;
                successorPressAccepted = coordinator.PointerPressed(successorX, successorY);
            };
            successor.Click += (_, _) => successorClicks++;

            Assert.That(coordinator.PointerPressed(originalX, originalY), Is.True);
            Assert.That(original.IsPressed, Is.True);
            coordinator.PointerReleased(originalX, originalY);

            Assert.That(originalClicks, Is.EqualTo(1));
            Assert.That(successorPressAccepted, Is.True);
            Assert.That(original.IsPressed, Is.False);
            Assert.That(successor.IsPressed, Is.True);
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(successor));
            Assert.That(coordinator.HasMouseInteraction, Is.True);
            Assert.That(original.Parent, Is.SameAs(toolbar));
            Assert.That(successor.Parent, Is.SameAs(toolbar));
            Assert.That(original.AttachmentVersion, Is.EqualTo(originalAttachment));
            Assert.That(successor.AttachmentVersion, Is.EqualTo(successorAttachment));
            Assert.That(successorClicks, Is.Zero);

            coordinator.PointerReleased(successorX, successorY);

            Assert.That(originalClicks, Is.EqualTo(1));
            Assert.That(successorClicks, Is.EqualTo(1));
            Assert.That(original.IsPressed, Is.False);
            Assert.That(successor.IsPressed, Is.False);
            Assert.That(coordinator.HasMouseInteraction, Is.False);
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Button_mouse_release_survives_same_window_focus_transfer(bool inToolbar)
    {
        var fixture = CreateButtonReleaseParts(inToolbar);
        using var coordinator = CreateButtonReleaseCoordinator(fixture);
        LogicalBounds viewport = new(0, 0, 400, 160);
        coordinator.Update(viewport);
        Focus(coordinator, fixture.Button);
        LogicalBounds bounds = Bounds(coordinator, fixture.Button);
        double x = bounds.X + bounds.Width / 2;
        double y = bounds.Y + bounds.Height / 2;
        int clicks = 0;
        fixture.Button.Click += (_, _) => clicks++;

        Assert.That(coordinator.PointerPressed(x, y), Is.True);
        Assert.That(coordinator.FocusNext(backwards: false), Is.True);
        coordinator.PointerReleased(x, y);

        Assert.That(clicks, Is.EqualTo(1));
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(fixture.Other),
            "completing a mouse click must not take focus back from the control chosen by the application");
        Assert.That(fixture.Button.IsPressed, Is.False);

        Assert.That(coordinator.PointerPressed(x, y), Is.True);
        coordinator.PointerReleased(x, y);
        Assert.That(clicks, Is.EqualTo(2), "the next press remains available after focus moved during the first");
    }

    [TestCase(true)]
    [TestCase(false)]
    public void Registered_file_header_replacement_during_first_hover_or_active_publication_retires_only_the_old_press(
        bool duringFirstHover)
    {
        var fixture = CreateButtonReleaseParts(inToolbar: true);
        fixture.Button.Caption = "File";
        ControlCoordinator coordinator = null!;
        bool watchCallback = false;
        bool replacementCallbackEntered = false;
        bool oldRegistrationCleared = false;
        bool successorRegistered = false;
        coordinator = CreateButtonReleaseCoordinator(fixture, (node, kind) =>
        {
            if (!watchCallback || replacementCallbackEntered || !ReferenceEquals(node, fixture.Button) ||
                kind != UiChangeKind.State ||
                duringFirstHover && !fixture.Button.IsHovered || !duringFirstHover && !fixture.Button.IsActive)
                return;

            replacementCallbackEntered = true;
            watchCallback = false;
            oldRegistrationCleared = coordinator.ClearMenuBarHeader(fixture.Button, registrationId: 1);
            successorRegistered = coordinator.SetMenuBarHeaders([fixture.Button], registrationId: 2);
        });
        using (coordinator)
        {
            LogicalBounds viewport = new(0, 0, 400, 160);
            coordinator.Update(viewport);
            coordinator.SetKeyboardFocus(true);
            Assert.That(coordinator.SetMenuBarHeaders([fixture.Button], registrationId: 1), Is.True);
            Focus(coordinator, fixture.Button);

            LogicalBounds bounds = Bounds(coordinator, fixture.Button);
            double x = bounds.X + bounds.Width / 2;
            double y = bounds.Y + bounds.Height / 2;
            int clicks = 0;
            fixture.Button.Click += (_, _) => clicks++;
            watchCallback = true;

            Assert.That(coordinator.PointerPressed(x, y), Is.True);
            Assert.That(replacementCallbackEntered, Is.True,
                duringFirstHover
                    ? "Replacing the header on the first hover runs before press admission."
                    : "Replacing the header in its active-state notification runs during press admission.");
            Assert.That(oldRegistrationCleared, Is.True);
            Assert.That(successorRegistered, Is.True);
            Assert.That(fixture.Button.IsPressed, Is.False,
                "Clearing the original registration retires its in-progress press.");
            coordinator.PointerReleased(x, y);
            Assert.That(clicks, Is.Zero,
                "The stale release cannot invoke a click, whether replacement happened on hover or active-path publication.");
            Assert.That(coordinator.ClearMenuBarHeader(fixture.Button, registrationId: 1), Is.False,
                "An old registration id cannot clear its successor.");

            Assert.That(coordinator.PointerPressed(x, y), Is.True);
            coordinator.PointerReleased(x, y);
            Assert.That(clicks, Is.EqualTo(1), "A fresh press is handled by the successor registration once.");
            Assert.That(fixture.Button.IsPressed, Is.False);
            Assert.That(coordinator.ClearMenuBarHeader(fixture.Button, registrationId: 2), Is.True);
        }
    }

    [Test]
    public void Registered_file_header_disable_during_press_start_cancels_the_click()
    {
        var fixture = CreateButtonReleaseParts(inToolbar: true);
        fixture.Button.Caption = "File";
        ToolBar toolbar = (ToolBar)fixture.Button.Parent!;
        bool disabledDuringFirstPress = false;
        using var coordinator = CreateButtonReleaseCoordinator(fixture, (node, kind) =>
        {
            if (disabledDuringFirstPress || !ReferenceEquals(node, fixture.Button) ||
                kind != UiChangeKind.State || !fixture.Button.IsActive)
                return;

            disabledDuringFirstPress = true;
            toolbar.IsEnabled = false;
            toolbar.IsEnabled = true;
        });
        LogicalBounds viewport = new(0, 0, 400, 160);
        coordinator.Update(viewport);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetMenuBarHeaders([fixture.Button], registrationId: 1), Is.True);
        Focus(coordinator, fixture.Button);

        LogicalBounds bounds = Bounds(coordinator, fixture.Button);
        double x = bounds.X + bounds.Width / 2;
        double y = bounds.Y + bounds.Height / 2;
        int clicks = 0;
        fixture.Button.Click += (_, _) => clicks++;

        Assert.That(coordinator.PointerPressed(x, y), Is.True);

        Assert.That(disabledDuringFirstPress, Is.True,
            "The ToolBar must disable and re-enable as the File header becomes active.");
        Assert.That(fixture.Button.IsPressed, Is.False,
            "The interrupted press must be retired before pointer-down returns.");
        Assert.That(coordinator.HasMouseInteraction, Is.False);

        coordinator.PointerReleased(x, y);

        Assert.That(clicks, Is.Zero, "A release for the retired press cannot click the File header.");
        Assert.That(coordinator.IsRegisteredMenuBarHeader(fixture.Button, registrationId: 1), Is.True);

        Assert.That(coordinator.PointerPressed(x, y), Is.True);
        coordinator.PointerReleased(x, y);

        Assert.That(clicks, Is.EqualTo(1), "A fresh click uses the same registered File header once.");
        Assert.That(fixture.Button.IsPressed, Is.False);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Button_mouse_release_keeps_focus_transfer_from_pressed_clear_callback(bool inToolbar)
    {
        var fixture = CreateButtonReleaseParts(inToolbar);
        bool watchPressedClear = false;
        bool callbackEntered = false;
        bool focusTransferred = false;
        ControlCoordinator coordinator = null!;
        coordinator = CreateButtonReleaseCoordinator(fixture,
            (node, kind) =>
            {
                if (!watchPressedClear || callbackEntered || !ReferenceEquals(node, fixture.Button) ||
                    kind != UiChangeKind.State || fixture.Button.IsPressed)
                    return;

                callbackEntered = true;
                focusTransferred = coordinator.SetKeyboardTarget(fixture.Other);
            });
        using (coordinator)
        {
            coordinator.Update(new LogicalBounds(0, 0, 400, 160));
            Focus(coordinator, fixture.Button);
            LogicalBounds bounds = Bounds(coordinator, fixture.Button);
            double x = bounds.X + bounds.Width / 2;
            double y = bounds.Y + bounds.Height / 2;
            int clicks = 0;
            fixture.Button.Click += (_, _) => clicks++;

            Assert.That(coordinator.PointerPressed(x, y), Is.True);
            watchPressedClear = true;
            coordinator.PointerReleased(x, y);

            Assert.That(callbackEntered, Is.True);
            Assert.That(focusTransferred, Is.True);
            Assert.That(clicks, Is.EqualTo(1));
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(fixture.Other));
            Assert.That(fixture.Button.IsPressed, Is.False);
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Button_space_release_is_cancelled_after_same_window_focus_transfer(bool inToolbar)
    {
        var fixture = CreateButtonReleaseParts(inToolbar);
        using var coordinator = CreateButtonReleaseCoordinator(fixture);
        coordinator.Update(new LogicalBounds(0, 0, 400, 160));
        Focus(coordinator, fixture.Button);
        int clicks = 0;
        fixture.Button.Click += (_, _) => clicks++;

        coordinator.SpacePressed(isRepeat: false);
        Assert.That(fixture.Button.IsPressed, Is.True);
        Assert.That(coordinator.SetKeyboardTarget(fixture.Other), Is.True);
        coordinator.SpaceReleased();

        Assert.That(clicks, Is.Zero);
        Assert.That(fixture.Button.IsPressed, Is.False);
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(fixture.Other));

        LogicalBounds bounds = Bounds(coordinator, fixture.Button);
        double x = bounds.X + bounds.Width / 2;
        double y = bounds.Y + bounds.Height / 2;
        Assert.That(coordinator.PointerPressed(x, y), Is.True);
        coordinator.PointerReleased(x, y);
        Assert.That(clicks, Is.EqualTo(1), "a cancelled Space press does not poison the next pointer activation");
    }

    [TestCase(false, true)]
    [TestCase(false, false)]
    [TestCase(true, true)]
    [TestCase(true, false)]
    public void Button_mouse_release_rechecks_original_point_after_pressed_clear(bool inToolbar, bool releaseInitiallyHits)
    {
        var fixture = CreateButtonReleaseParts(inToolbar);
        bool watchPressedClear = false;
        bool moved = false;
        double marginAfterClear = 0;
        using var coordinator = CreateButtonReleaseCoordinator(fixture,
            (node, kind) =>
            {
                if (!watchPressedClear || moved || !ReferenceEquals(node, fixture.Button) ||
                    kind != UiChangeKind.State || fixture.Button.IsPressed)
                    return;

                moved = true;
                fixture.Button.LocalStyle.Set(LayoutProperties.MarginLeft, marginAfterClear);
            });
        LogicalBounds viewport = new(0, 0, 400, 160);
        coordinator.Update(viewport);
        Focus(coordinator, fixture.Button);
        LogicalBounds original = Bounds(coordinator, fixture.Button);
        double releaseX = releaseInitiallyHits ? original.X + original.Width / 2 : original.Right + 40;
        double y = original.Y + original.Height / 2;
        marginAfterClear = releaseInitiallyHits ? 100 : releaseX - original.X - original.Width / 2;
        int clicks = 0;
        fixture.Button.Click += (_, _) => clicks++;

        Assert.That(coordinator.PointerPressed(original.X + original.Width / 2, y), Is.True);
        watchPressedClear = true;
        coordinator.PointerReleased(releaseX, y);

        Assert.That(moved, Is.True);
        Assert.That(clicks, Is.Zero);
        coordinator.Update(viewport);
        LogicalBounds current = Bounds(coordinator, fixture.Button);
        Assert.That(current.X, Is.GreaterThan(original.X));
        Assert.That(current.Contains(releaseX, y), Is.EqualTo(!releaseInitiallyHits),
            "a previously missed point cannot become a click when cleanup moves the command underneath it");
        double currentX = current.X + current.Width / 2;
        Assert.That(coordinator.PointerPressed(currentX, y), Is.True);
        coordinator.PointerReleased(currentX, y);
        Assert.That(clicks, Is.EqualTo(1));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Button_mouse_release_disposes_during_cleanup_or_propagates_live_callback_exception(
        bool throwObjectDisposedException)
    {
        var fixture = CreateButtonReleaseParts(inToolbar: false);
        ControlCoordinator? coordinatorForCallback = null;
        bool armed = false;
        bool handledCleanup = false;
        var callbackError = new ObjectDisposedException("live application callback");
        using var coordinator = CreateButtonReleaseCoordinator(fixture, (node, kind) =>
        {
            if (!armed || handledCleanup || !ReferenceEquals(node, fixture.Button) || kind != UiChangeKind.State ||
                fixture.Button.IsPressed) return;
            handledCleanup = true;
            if (throwObjectDisposedException)
                throw callbackError;
            coordinatorForCallback!.Dispose();
        });
        coordinatorForCallback = coordinator;
        coordinator.Update(new LogicalBounds(0, 0, 400, 160));
        Focus(coordinator, fixture.Button);
        LogicalBounds bounds = Bounds(coordinator, fixture.Button);
        double x = bounds.X + bounds.Width / 2;
        double y = bounds.Y + bounds.Height / 2;
        int clicks = 0;
        fixture.Button.Click += (_, _) => clicks++;

        Assert.That(coordinator.PointerPressed(x, y), Is.True);
        armed = true;
        if (throwObjectDisposedException)
        {
            ObjectDisposedException thrown = Assert.Throws<ObjectDisposedException>(() => coordinator.PointerReleased(x, y))!;
            Assert.That(thrown, Is.SameAs(callbackError),
                "An ObjectDisposedException from a live application callback must escape the release route.");
            Assert.That(fixture.Root.IsDisposed, Is.False);
        }
        else
        {
            Assert.DoesNotThrow(() => coordinator.PointerReleased(x, y));
            Assert.That(coordinator.IsDisposedForOwner, Is.True);
        }

        Assert.That(handledCleanup, Is.True);
        Assert.That(fixture.Button.IsPressed, Is.False);
        Assert.That(clicks, Is.Zero);

        if (throwObjectDisposedException)
        {
            Assert.That(coordinator.PointerPressed(x, y), Is.True,
                "A live coordinator can accept the next press after the callback exception.");
            coordinator.PointerReleased(x, y);
            Assert.That(clicks, Is.EqualTo(1), "Only the fresh press may activate the Button.");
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

            if (detach) toolbar.RemoveChild(buttons[0]);
            else buttons[0].IsEnabled = false;
            coordinator.SpaceReleased();

            Assert.That(clicks, Is.Zero);
            Assert.That(buttons[0].IsPressed, Is.False);
        }
    }

    [Test]
    public void Keyed_selection_events_do_not_move_focus_or_scroll_and_pending_edit_blocks_changes()
    {
        var root = new UiRoot();
        var grid = new DataGrid([new DataGridColumn("Value", 120)], []);
        grid.SetAllocatedHeight(120);
        grid.TrySetKeyedRows(Enumerable.Range(0, 30)
            .Select(index => new DataGridKeyedRow($"row-{index}", [$"value-{index}"])));
        var other = new TextBox { Text = "other target" };
        other.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        root.AddChild(grid);
        root.AddChild(other);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareText: MeasureText, measureText: MeasureMetrics);
        var viewport = new LogicalBounds(0, 0, 600, 180);
        coordinator.SetKeyboardFocus(true);
        coordinator.Update(viewport);
        Focus(coordinator, other);
        grid.TestingRowsViewport.ScrollTo(0);
        coordinator.Update(viewport);
        double offset = grid.TestingVerticalOffset;
        var changes = new List<DataGridSelectionChangedEventArgs>();
        grid.SelectionChanged += (_, args) => changes.Add(args);

        Assert.That(grid.TrySelectCell("row-25", 0), Is.True);
        Assert.That(grid.SelectedCell, Is.EqualTo((25, 0)));
        Assert.That(grid.SelectedRowKey, Is.EqualTo("row-25"));
        Assert.That(changes[0].Cell, Is.EqualTo((25, 0)));
        Assert.That(changes[0].RowKey, Is.EqualTo("row-25"));
        Assert.That(grid.TrySelectCell("row-25", 0), Is.True, "selecting the current identity is a quiet no-op");
        Assert.That(grid.TrySelectCell("missing", 0), Is.False);
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(other));
        Assert.That(grid.TestingVerticalOffset, Is.EqualTo(offset));
        Assert.That(changes, Has.Count.EqualTo(1));

        Assert.That(grid.TryClearSelection(), Is.True);
        Assert.That(changes, Has.Count.EqualTo(2));
        Assert.That(changes[1].Cell, Is.Null);
        Assert.That(changes[1].RowKey, Is.Null);
        Assert.That(grid.TryClearSelection(), Is.True, "clearing an empty selection is a quiet no-op");
        Assert.That(changes, Has.Count.EqualTo(2));

        Control firstCell = grid.GetFocusCellTarget(0, 0)!;
        Focus(coordinator, firstCell);
        Assert.That(grid.TrySelectCell("row-25", 0), Is.True);
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(firstCell));
        Assert.That(coordinator.HandleFocusedKey(EditorKey.Tab, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.False,
            "an idle grid declines Tab even when application selection differs from its focused cell");
        Assert.That(coordinator.FocusNext(backwards: false), Is.True);
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(other));

        grid.TestingRowsViewport.ScrollTo(25 * 32);
        coordinator.Update(viewport);
        Control laterCell = grid.GetFocusCellTarget(25, 0)!;
        Focus(coordinator, laterCell);
        Assert.That(grid.TrySelectCell("row-2", 0), Is.True);
        Assert.That(coordinator.HandleFocusedKey(EditorKey.Tab, repeat: false, shift: true, control: false,
            alt: false, super: false, shortcut: false), Is.False);
        Assert.That(coordinator.FocusNext(backwards: true), Is.True);
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(other));
        grid.TestingRowsViewport.ScrollTo(0);
        coordinator.Update(viewport);

        Assert.That(grid.TrySelectCell("row-2", 0), Is.True);
        Assert.That(grid.SelectCell(2, 0, beginEdit: true), Is.True);
        coordinator.Update(viewport);
        TextBox editor = grid.GetFocusCellEditor(2, 0)!;
        editor.Text = "pending draft";
        Assert.That(grid.TrySelectCell("row-2", 0), Is.True, "the current cell remains an accepted no-op during editing");
        Assert.That(grid.TrySelectCell("row-3", 0), Is.False);
        Assert.That(grid.TryClearSelection(), Is.False);
        Assert.That(grid.SelectedRowKey, Is.EqualTo("row-2"));
        Assert.That(grid.GetFocusCellEditor(2, 0), Is.SameAs(editor));
        Assert.That(editor.Text, Is.EqualTo("pending draft"));
    }

    [Test]
    public void Keyed_reorder_retains_focused_draft_and_commit_reports_the_current_index()
    {
        var root = new UiRoot();
        var grid = new DataGrid([new DataGridColumn("Value", 120)], []);
        grid.TrySetKeyedRows([
            new DataGridKeyedRow("first", ["one"]),
            new DataGridKeyedRow("edited", ["before"]),
            new DataGridKeyedRow("last", ["three"])
        ]);
        root.AddChild(grid);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareText: MeasureText, measureText: MeasureMetrics);
        var viewport = new LogicalBounds(0, 0, 600, 180);
        coordinator.SetKeyboardFocus(true);
        coordinator.Update(viewport);
        Assert.That(grid.SelectCell(1, 0), Is.True);
        coordinator.Update(viewport);
        Control display = grid.GetFocusCellTarget(1, 0)!;
        Focus(coordinator, display);
        Assert.That(coordinator.HandleFocusedKey(EditorKey.F2, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);
        TextBox editor = grid.GetFocusCellEditor(1, 0)!;
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(editor));
        editor.Text = "edited draft";
        editor.Select(3, 5);
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(editor));
        DataGridCellChangedEventArgs? committed = null;
        grid.CellChanged += (_, args) => committed = args;

        Assert.That(grid.TrySetKeyedRows([
            new DataGridKeyedRow("last", ["three"]),
            new DataGridKeyedRow("first", ["one"]),
            new DataGridKeyedRow("edited", ["before"])
        ]), Is.True);
        coordinator.Update(viewport);

        Assert.That(grid.SelectedRowKey, Is.EqualTo("edited"));
        Assert.That(grid.SelectedCell, Is.EqualTo((2, 0)));
        Assert.That(grid.GetFocusCellEditor(2, 0), Is.SameAs(editor));
        Assert.That(editor.Text, Is.EqualTo("edited draft"));
        Assert.That(editor.SelectionStart, Is.EqualTo(3));
        Assert.That(editor.SelectionLength, Is.EqualTo(5));
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(editor));
        Assert.That(coordinator.HandleFocusedKey(EditorKey.Enter, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);
        Assert.That(grid.GetCellText(2, 0), Is.EqualTo("edited draft"));
        Assert.That(committed, Is.Not.Null);
        Assert.That(committed!.Row, Is.EqualTo(2));
        Assert.That(committed.Column, Is.Zero);
        Assert.That(committed.OldText, Is.EqualTo("before"));
        Assert.That(committed.NewText, Is.EqualTo("edited draft"));
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(grid.GetFocusCellTarget(2, 0)));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Keyed_initial_grid_key_selection_stops_when_SelectionChanged_clears_or_replaces_it(bool replace)
    {
        var root = new UiRoot();
        var grid = new DataGrid([new DataGridColumn("Value", 120)], []);
        grid.TrySetKeyedRows([
            new DataGridKeyedRow("first", ["one"]),
            new DataGridKeyedRow("replacement", ["two"])
        ]);
        root.AddChild(grid);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareText: MeasureText, measureText: MeasureMetrics);
        var viewport = new LogicalBounds(0, 0, 600, 180);
        coordinator.SetKeyboardFocus(true);
        coordinator.Update(viewport);
        Control original = grid.GetFocusCellTarget(0, 0)!;
        Assert.That(coordinator.SetKeyboardTarget(original), Is.True);
        Assert.That(grid.TryClearSelection(), Is.True, "HandleGridKey must start with no selected cell.");
        int notifications = 0;
        grid.SelectionChanged += (_, _) =>
        {
            notifications++;
            if (notifications != 1) return;
            if (replace) Assert.That(grid.TrySelectCell("replacement", 0), Is.True);
            else Assert.That(grid.TryClearSelection(), Is.True);
        };

        Assert.That(grid.HandleGridKey(EditorKey.Enter, shift: false, continuationCurrent: static () => true), Is.True);

        Assert.That(notifications, Is.EqualTo(2), "the explicit clear or replacement publishes its own selection change");
        Assert.That(grid.HasPendingEdit, Is.False, "stale Enter continuation must not begin editing after the callback changes selection");
        Assert.That(grid.SelectedRowKey, Is.EqualTo(replace ? "replacement" : null));
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(original));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Keyed_pointer_selection_stops_stale_focus_and_edit_after_SelectionChanged_mutation(bool replace)
    {
        var root = new UiRoot();
        var grid = new DataGrid([new DataGridColumn("Value", 120)], []);
        grid.TrySetKeyedRows([
            new DataGridKeyedRow("clicked", ["one"]),
            new DataGridKeyedRow("replacement", ["two"])
        ]);
        var other = new TextBox { Text = "other" };
        other.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        root.AddChild(grid);
        root.AddChild(other);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareText: MeasureText, measureText: MeasureMetrics);
        var viewport = new LogicalBounds(0, 0, 600, 180);
        coordinator.SetKeyboardFocus(true);
        coordinator.Update(viewport);
        Focus(coordinator, other);
        Control clicked = grid.GetFocusCellTarget(0, 0)!;
        Assert.That(coordinator.TryGetDisplayPlacement(clicked, out LogicalBounds bounds, out _), Is.True);
        double x = bounds.X + bounds.Width / 2, y = bounds.Y + bounds.Height / 2;
        int notifications = 0;
        grid.SelectionChanged += (_, _) =>
        {
            notifications++;
            if (notifications != 1) return;
            if (replace) Assert.That(grid.TrySelectCell("replacement", 0), Is.True);
            else Assert.That(grid.TryClearSelection(), Is.True);
        };

        Assert.That(coordinator.PointerPressed(x, y), Is.True);
        coordinator.PointerReleased(x, y);

        Assert.That(notifications, Is.EqualTo(2), "the explicit clear or replacement publishes its own selection change");
        Assert.That(grid.SelectedRowKey, Is.EqualTo(replace ? "replacement" : null));
        Assert.That(grid.HasPendingEdit, Is.False, "a stale pointer continuation must not mount an editor");
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(other), "the callback mutation must not steal focus for the stale pointer target");
    }

    private static (UiRoot Root, DataGrid Grid, ControlCoordinator Coordinator) CreateGrid(string[] headers, string[] values)
    {
        var root = new UiRoot();
        var grid = new DataGrid(headers.Select(header => new DataGridColumn(header, 120)),
            values.Select(value => (IReadOnlyList<string>)headers.Select((_, column) => headers.Length == 1 ? value : value + "-" + column).ToArray()));
        root.AddChild(grid);
        return (root, grid, new ControlCoordinator(root, static () => { }, prepareText: MeasureText, measureText: MeasureMetrics));
    }

    private sealed class OutsideWheelOwner : UiElement
    {
        internal UiElement? ClaimedPart { get; set; }

        protected internal override bool OwnsPointerWheelPart(UiElement hit) => ReferenceEquals(hit, ClaimedPart);
    }

    private static (UiRoot Root, ToolBar Toolbar, Button[] Buttons, ControlCoordinator Coordinator) CreateToolbar(params string[] captions)
    {
        var root = new UiRoot();
        var toolbar = new ToolBar();
        Button[] buttons = captions.Select(caption => new Button(caption)).ToArray();
        foreach (Button button in buttons)
        {
            toolbar.AddChild(button);
        }
        root.AddChild(toolbar);
        return (root, toolbar, buttons, new ControlCoordinator(root, static () => { }, prepareText: MeasureText, measureText: MeasureMetrics));
    }

    private static (UiRoot Root, Button Button, TextBox Other) CreateButtonReleaseParts(bool inToolbar)
    {
        var root = new UiRoot();
        var button = new Button("Run") { IsTabStop = true };
        button.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        button.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(80));
        button.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));

        if (inToolbar)
        {
            var toolbar = new ToolBar();
            toolbar.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(300));
            toolbar.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
            toolbar.AddChild(button);
            root.AddChild(toolbar);
        }
        else
        {
            root.AddChild(button);
        }

        var other = new TextBox { IsTabStop = true };
        other.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        other.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        other.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        root.AddChild(other);
        return (root, button, other);
    }

    private static ControlCoordinator CreateButtonReleaseCoordinator(
        (UiRoot Root, Button Button, TextBox Other) fixture,
        Action<UiNode, UiChangeKind>? classifiedChanged = null) =>
        new(fixture.Root, static () => { }, prepareText: MeasureText, measureText: MeasureMetrics,
            classifiedChanged: classifiedChanged);

    private static LogicalBounds Bounds(ControlCoordinator coordinator, UiElement element)
    {
        Assert.That(coordinator.TryGetDisplayPlacement(element, out LogicalBounds bounds, out _), Is.True);
        return bounds;
    }

    private static PreparedTextLayout MeasureText(string text, string? fontFamily, double fontSize, double availableWidth, FontWeight weight = default, TextSpacing spacing = default)
    {
        double advance = fontSize * 0.55;
        var glyphs = text.Select((character, index) => new PreparedGlyph(character, advance, 0, 0, 0,
            SourceCluster: index, LogicalFontSize: fontSize)).ToArray();
        double lineHeight = fontSize * 1.2;
        return new PreparedTextLayout(fontSize, availableWidth, lineHeight,
            [new PreparedTextLine(fontSize * 0.8, glyphs, lineHeight)]);
    }

    [Test]
    public void DataGrid_rejected_last_visible_draft_stays_visible_when_validation_band_opens()
    {
        var root = new UiRoot();
        var grid = new DataGrid([new DataGridColumn("Note", 120)],
            Enumerable.Range(0, 100).Select(index => (IReadOnlyList<string>)[$"note-{index}"]));
        grid.SetAllocatedHeight(320);
        root.AddChild(grid);
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareText: MeasureText, measureText: MeasureMetrics);
        LogicalBounds viewport = new(0, 0, 600, 320);
        coordinator.Update(viewport);

        grid.TestingRowsViewport.ScrollTo(double.MaxValue);
        coordinator.Update(viewport);
        int lastRow = 99;
        Assert.That(grid.SelectCell(lastRow, 0, beginEdit: true), Is.True);
        TextBox editor = grid.GetFocusCellEditor(lastRow, 0)!;
        editor.Text = "correct this note";
        grid.CellValidating += (_, args) => args.Reject("Keep editing.");

        double priorOffset = grid.TestingVerticalOffset;
        double priorRowsHeight = Bounds(grid.TestingRowsViewport).Height;
        Assert.That(grid.TryCommitEdit(), Is.False);
        coordinator.Update(viewport);

        Assert.That(grid.HasPendingEdit, Is.True);
        Assert.That(grid.GetCellText(lastRow, 0), Is.EqualTo("note-99"));
        Assert.That(grid.TestingDraftText, Is.EqualTo("correct this note"));
        Assert.That(Bounds(grid.TestingRowsViewport).Height, Is.LessThan(priorRowsHeight));
        Assert.That(grid.TestingVerticalOffset, Is.GreaterThan(priorOffset));
        Assert.That(grid.TryGetTestingRowElement(lastRow, out UiElement? row, out _), Is.True);
        LogicalBounds rowBounds = Bounds(row!);
        LogicalBounds viewportBounds = Bounds(grid.TestingRowsViewport);
        Assert.That(rowBounds.Y, Is.GreaterThanOrEqualTo(viewportBounds.Y));
        Assert.That(rowBounds.Y + rowBounds.Height,
            Is.LessThanOrEqualTo(viewportBounds.Y + viewportBounds.Height).Within(0.01));

        double visibleOffset = grid.TestingVerticalOffset;
        Assert.That(grid.TryCommitEdit(), Is.False);
        Assert.That(grid.TestingVerticalOffset, Is.EqualTo(visibleOffset));

        LogicalBounds Bounds(UiElement element)
        {
            Assert.That(coordinator.TryGetDisplayPlacement(element, out LogicalBounds bounds, out _), Is.True);
            return bounds;
        }
    }

    [Test]
    public void DataGrid_metric_overrides_preserve_a_rejected_edit_through_scroll_and_reset()
    {
        var root = new UiRoot();
        var grid = new DataGrid(
            [new DataGridColumn("Name", 120), new DataGridColumn("Value", 120)],
            Enumerable.Range(0, 100).Select(row => (IReadOnlyList<string>)[ $"row-{row}", $"value-{row}" ]));
        root.AddChild(grid);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareText: MeasureText, measureText: MeasureMetrics);
        LogicalBounds viewport = new(0, 0, 600, 320);

        coordinator.Update(viewport);
        Assert.That(grid.SelectedCell, Is.Null, "the ordinary initial layout completes before editing");
        Assert.That(grid.TestingVerticalExtent, Is.EqualTo(3200).Within(0.01));

        SetMetrics(40, 36, 18, 180, 26);
        coordinator.Update(viewport);
        Assert.That(grid.TryGetTestingHeader(0, out Label? header), Is.True);
        Assert.That(Bounds(header!).Height, Is.EqualTo(36).Within(0.01));
        Assert.That(Bounds(header!).Width, Is.EqualTo(120).Within(0.01));
        Assert.That(Bounds(grid.TestingRowsViewport).Height, Is.EqualTo(180).Within(0.01));
        Assert.That(Bounds(VerticalBar()).Width, Is.EqualTo(18).Within(0.01));
        Assert.That(Bounds(Corner()).Width, Is.EqualTo(18).Within(0.01));
        Assert.That(Bounds(Corner()).Height, Is.EqualTo(18).Within(0.01));
        Assert.That(grid.TestingVerticalExtent, Is.EqualTo(4000).Within(0.01));

        Assert.That(grid.SelectCell(1, 0, beginEdit: true), Is.True);
        TextBox editor = grid.GetFocusCellEditor(1, 0)!;
        Assert.That(grid.SelectedCell, Is.EqualTo((1, 0)));
        Assert.That(grid.HasPendingEdit, Is.True);
        Assert.That(grid.TestingDraftCell!.Value.RowIdentity, Is.EqualTo(grid.GetCellRowIdentity(1)));
        editor.Text = "row-1-draft";
        editor.Select(editor.Text.Length - 5, 5);
        int draftSelectionStart = editor.SelectionStart;
        int draftSelectionLength = editor.SelectionLength;
        string draftText = editor.Text;
        long rowIdentity = grid.GetCellRowIdentity(1);
        bool reject = true;
        grid.CellValidating += (_, args) =>
        {
            if (reject) args.Reject("Keep editing.");
        };

        Assert.That(grid.TryCommitEdit(), Is.False);
        Assert.That(grid.GetCellText(1, 0), Is.EqualTo("row-1"));
        Assert.That(grid.TestingDraftText, Is.EqualTo(draftText));
        Assert.That(grid.HasPendingEdit, Is.True);
        coordinator.Update(viewport);

        Assert.That(Bounds(grid.TestingRowsViewport).Height, Is.EqualTo(154).Within(0.01),
            "the visible validation band uses 26 pixels from the allocated 234-pixel grid height");
        Label validation = UiNode.EnumerateAllElements(grid).OfType<Label>()
            .Single(label => label.HasClass("datagrid-validation"));
        Assert.That(Bounds(validation).Height, Is.EqualTo(26).Within(0.01));
        Assert.That(validation.Text, Is.EqualTo("Keep editing."));
        Assert.That(Bounds(editor).Height, Is.EqualTo(40).Within(0.01));
        Assert.That(Bounds(editor).Width, Is.EqualTo(120).Within(0.01));
        Assert.That(grid.TryGetTestingRowElement(1, out UiElement? editedRowElement, out _), Is.True);
        Assert.That(Bounds(editedRowElement!).Height, Is.EqualTo(40).Within(0.01));

        Assert.That(root.TryGetLayoutBounds(grid, out LayoutBox completedGridBox), Is.True);
        Assert.That(root.TryGetLayoutBounds(editedRowElement!, out LayoutBox completedRowBox), Is.True);
        Assert.That(root.TryGetLayoutBounds(editor, out LayoutBox completedEditorBox), Is.True);
        double completedExtent = grid.TestingVerticalExtent;
        grid.LocalStyle.Set(StyleProperties.DataGridHeaderHeight, LayoutLength.Pixels(1e308));
        grid.LocalStyle.Set(StyleProperties.DataGridBaselineRowsViewportHeight, LayoutLength.Pixels(1e308));
        Assert.Throws<InvalidDataException>(() => coordinator.Update(viewport));
        Assert.That(root.TryGetLayoutBounds(grid, out LayoutBox retainedGridBox), Is.True);
        Assert.That(root.TryGetLayoutBounds(editedRowElement!, out LayoutBox retainedRowBox), Is.True);
        Assert.That(root.TryGetLayoutBounds(editor, out LayoutBox retainedEditorBox), Is.True);
        Assert.That(retainedGridBox.BorderBox, Is.EqualTo(completedGridBox.BorderBox));
        Assert.That(retainedRowBox.BorderBox, Is.EqualTo(completedRowBox.BorderBox));
        Assert.That(retainedEditorBox.BorderBox, Is.EqualTo(completedEditorBox.BorderBox));
        Assert.That(grid.TestingVerticalExtent, Is.EqualTo(completedExtent));
        Assert.That(grid.GetFocusCellEditor(1, 0), Is.SameAs(editor));
        Assert.That(editor.Text, Is.EqualTo(draftText));
        Assert.That(editor.SelectionStart, Is.EqualTo(draftSelectionStart));
        Assert.That(editor.SelectionLength, Is.EqualTo(draftSelectionLength));
        Assert.That(grid.GetCellRowIdentity(1), Is.EqualTo(rowIdentity));
        Assert.That(grid.SelectedCell, Is.EqualTo((1, 0)));

        grid.LocalStyle.Set(StyleProperties.DataGridHeaderHeight, LayoutLength.Pixels(36));
        grid.LocalStyle.Set(StyleProperties.DataGridBaselineRowsViewportHeight, LayoutLength.Pixels(180));
        coordinator.Update(viewport);
        grid.TestingRowsViewport.ScrollTo(400);
        coordinator.Update(viewport);
        Assert.That(grid.TestingVerticalOffset, Is.EqualTo(400).Within(0.01));
        Assert.That(grid.TestingVerticalExtent, Is.EqualTo(4000).Within(0.01));
        Assert.That(grid.TryGetTestingRow(rowIdentity, out int editedRow), Is.True);
        Assert.That(editedRow, Is.EqualTo(1));
        Assert.That(grid.TryGetTestingRowElement(editedRow, out _, out long retainedRowIdentity), Is.True);
        Assert.That(retainedRowIdentity, Is.EqualTo(rowIdentity));
        Assert.That(grid.GetFocusCellEditor(editedRow, 0), Is.SameAs(editor));
        Assert.That(root.TryGetLayoutBounds(editor, out LayoutBox pinnedEditorBox), Is.True);
        Assert.That(pinnedEditorBox.BorderBox.Width, Is.EqualTo(120).Within(0.01));
        Assert.That(pinnedEditorBox.BorderBox.Height, Is.EqualTo(40).Within(0.01),
            "the retained editor has committed bounds while pinned outside the viewport");
        Assert.That(editor.Text, Is.EqualTo(draftText));
        Assert.That(editor.SelectionStart, Is.EqualTo(draftSelectionStart));
        Assert.That(editor.SelectionLength, Is.EqualTo(draftSelectionLength));
        Assert.That(grid.TestingDraftText, Is.EqualTo(draftText));

        ClearMetrics();
        coordinator.Update(viewport);
        Assert.That(grid.TryGetTestingHeader(0, out header), Is.True);
        Assert.That(Bounds(header!).Height, Is.EqualTo(32).Within(0.01));
        Assert.That(Bounds(grid.TestingRowsViewport).Height, Is.EqualTo(186).Within(0.01),
            "the reset 208-pixel baseline is reduced by the still-visible 22-pixel validation band");
        Assert.That(Bounds(VerticalBar()).Width, Is.EqualTo(14).Within(0.01));
        Assert.That(Bounds(Corner()).Width, Is.EqualTo(14).Within(0.01));
        Assert.That(Bounds(Corner()).Height, Is.EqualTo(14).Within(0.01));
        Assert.That(root.TryGetLayoutBounds(editor, out LayoutBox resetPinnedEditorBox), Is.True);
        Assert.That(resetPinnedEditorBox.BorderBox.Height, Is.EqualTo(32).Within(0.01));
        Assert.That(resetPinnedEditorBox.BorderBox.Width, Is.EqualTo(120).Within(0.01));
        Assert.That(Bounds(validation).Height, Is.EqualTo(22).Within(0.01));
        Assert.That(coordinator.TryGetDisplayPlacement(grid, out LogicalBounds resetGridBounds, out _), Is.True);
        Assert.That(resetGridBounds.Height, Is.EqualTo(254).Within(0.01));
        Assert.That(grid.TestingVerticalExtent, Is.EqualTo(3200).Within(0.01));
        Assert.That(grid.GetFocusCellEditor(1, 0), Is.SameAs(editor));
        Assert.That(editor.Text, Is.EqualTo(draftText));
        Assert.That(editor.SelectionStart, Is.EqualTo(draftSelectionStart));
        Assert.That(editor.SelectionLength, Is.EqualTo(draftSelectionLength));
        Assert.That(grid.TestingDraftText, Is.EqualTo(draftText));
        Assert.That(grid.GetCellRowIdentity(1), Is.EqualTo(rowIdentity));

        reject = false;
        Assert.That(grid.TryCommitEdit(), Is.True);
        coordinator.Update(viewport);
        Assert.That(grid.HasPendingEdit, Is.False);
        Assert.That(grid.GetCellText(1, 0), Is.EqualTo(draftText));
        Assert.That(Bounds(grid.TestingRowsViewport).Height, Is.EqualTo(208).Within(0.01));
        Assert.That(grid.TestingVerticalExtent, Is.EqualTo(3200).Within(0.01));

        LogicalBounds Bounds(UiElement element)
        {
            Assert.That(coordinator.TryGetDisplayPlacement(element, out LogicalBounds bounds, out _), Is.True);
            return bounds;
        }

        ScrollBar VerticalBar() => UiNode.EnumerateAllElements(grid).OfType<ScrollBar>()
            .Single(bar => bar.Orientation == ScrollBarOrientation.Vertical);

        UiElement Corner()
        {
            ScrollBar horizontal = UiNode.EnumerateAllElements(grid).OfType<ScrollBar>()
                .Single(bar => bar.Orientation == ScrollBarOrientation.Horizontal);
            return (UiElement)horizontal.Parent!.InternalChildren[^1];
        }

        void SetMetrics(double row, double headerHeight, double bar, double baseline, double validationHeight)
        {
            grid.LocalStyle.Set(StyleProperties.DataGridRowHeight, LayoutLength.Pixels(row));
            grid.LocalStyle.Set(StyleProperties.DataGridHeaderHeight, LayoutLength.Pixels(headerHeight));
            grid.LocalStyle.Set(StyleProperties.DataGridScrollBarThickness, LayoutLength.Pixels(bar));
            grid.LocalStyle.Set(StyleProperties.DataGridBaselineRowsViewportHeight, LayoutLength.Pixels(baseline));
            grid.LocalStyle.Set(StyleProperties.DataGridValidationBandHeight, LayoutLength.Pixels(validationHeight));
        }

        void ClearMetrics()
        {
            Assert.That(grid.LocalStyle.Clear(StyleProperties.DataGridRowHeight), Is.True);
            Assert.That(grid.LocalStyle.Clear(StyleProperties.DataGridHeaderHeight), Is.True);
            Assert.That(grid.LocalStyle.Clear(StyleProperties.DataGridScrollBarThickness), Is.True);
            Assert.That(grid.LocalStyle.Clear(StyleProperties.DataGridBaselineRowsViewportHeight), Is.True);
            Assert.That(grid.LocalStyle.Clear(StyleProperties.DataGridValidationBandHeight), Is.True);
        }
    }

    private static TextContentMetrics MeasureMetrics(string text, string? fontFamily, double fontSize, bool wrap,
        FontWeight weight = default, object? fontFamilyRequestIdentity = null, bool includeBaseline = false, TextSpacing spacing = default)
    {
        double width = text.Length * fontSize * 0.55;
        return new TextContentMetrics(width, width, fontSize * 1.2);
    }

    private static TextEditorGeometry PrepareTextBox(string text, string? fontFamily, double fontSize, bool isPassword,
        FontWeight weight = default, TextSpacing spacing = default)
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
