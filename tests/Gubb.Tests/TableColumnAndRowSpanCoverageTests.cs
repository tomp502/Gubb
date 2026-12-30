using Gubb.Layout;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class TableColumnAndRowSpanCoverageTests
{
    [Test]
    public void Fitting_label_text_before_first_table_column_background_keeps_table_validation()
    {
        var root = new UiRoot();
        UiElement table = Table(200);
        root.AddChild(table);

        UiElement group = Role(LayoutDisplay.TableColumnGroup);
        UiElement column = Role(LayoutDisplay.TableColumn);
        column.Id = "first-column";
        column.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        group.AddChild(column);
        table.AddChild(group);

        UiElement row = Role(LayoutDisplay.TableRow);
        UiElement cell = Cell(10);
        row.AddChild(cell);
        table.AddChild(row);

        var label = new Label { Text = "short" };
        label.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        label.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(60));
        label.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
        root.AddChild(label);

        PlainTextPreparer prepareText = (text, _, fontSize, width, _, _) =>
            new PreparedTextLayout(fontSize, width, 14,
                [new PreparedTextLine(10, text.Select(c => new PreparedGlyph(c, 4, 0, 0, 0)).ToArray(), 14)]);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareText);
        var viewport = new LogicalBounds(0, 0, 240, 80);
        coordinator.Update(viewport);

        long fullBeforeFittingLabel = coordinator.FullBlockCalculationCount;
        long localBeforeFittingLabel = coordinator.LocalLabelPrepareCount;
        label.Text = "fits";
        coordinator.Update(viewport);
        Assert.That(coordinator.LocalLabelPrepareCount, Is.EqualTo(localBeforeFittingLabel + 1));
        Assert.That(coordinator.FullBlockCalculationCount, Is.EqualTo(fullBeforeFittingLabel));
        Assert.That(root.TryGetLayoutBounds(column, out LayoutBox previousColumn), Is.True);

        label.Text = "fits again";
        column.LocalStyle.Set(StyleProperties.BackgroundColor, (RgbaColor?)new RgbaColor(40, 80, 120, 255));
        NotSupportedException error = Assert.Catch<NotSupportedException>(() => coordinator.Update(viewport))!;

        Assert.That(error.Message, Does.Contain("first-column"));
        Assert.That(error.Message, Does.Contain("background-color"));
        Assert.That(error.Message, Does.Contain("Table structures do not support backgrounds"));
        Assert.That(root.TryGetLayoutBounds(column, out LayoutBox retainedColumn), Is.True);
        Assert.That(retainedColumn, Is.EqualTo(previousColumn));

        column.LocalStyle.Set(StyleProperties.BackgroundColor, (RgbaColor?)null);
        table.LocalStyle.Set(StyleProperties.BackgroundColor, (RgbaColor?)new RgbaColor(20, 30, 40, 255));
        cell.LocalStyle.Set(StyleProperties.BackgroundColor, (RgbaColor?)new RgbaColor(40, 80, 120, 255));
        coordinator.Update(viewport);
        Assert.That(root.TryGetLayoutBounds(column, out LayoutBox recoveredColumn), Is.True);
        Assert.That(recoveredColumn, Is.EqualTo(previousColumn));
        Assert.That(root.TryGetLayoutBounds(cell, out _), Is.True);

        CapturedControl recovered = coordinator.Capture().Controls.Single(control => ReferenceEquals(control.Origin, label));
        var drawing = (PreparedLabelDrawing)recovered.Drawing!;
        Assert.That(drawing.Layout.Lines.Single().Glyphs.Select(glyph => glyph.Index),
            Is.EqualTo("fits again".Select(c => (uint)c)));
    }

    [Test]
    public void Direct_layout_rejects_a_decorated_table_row()
    {
        var root = new UiRoot();
        UiElement table = Table(100);
        UiElement row = Role(LayoutDisplay.TableRow);
        row.LocalStyle.Set(StyleProperties.BorderRadius, 4d);
        row.AddChild(Cell(10));
        table.AddChild(row);
        root.AddChild(table);

        NotSupportedException error = Assert.Catch<NotSupportedException>(() => Layout(root, 120, 80))!;
        Assert.That(error.Message, Does.Contain("rounded corners"));
    }

    [Test]
    public void TableHeaderRequiresDirectTextAlignment()
    {
        var root = new UiRoot();
        UiElement table = Table(100);
        root.AddChild(table);
        UiElement group = Role(LayoutDisplay.TableHeaderGroup);
        UiElement row = Role(LayoutDisplay.TableRow);
        UiElement header = Cell(10);
        header.Id = "header-cell";
        header.Tag = "th";
        row.AddChild(header);
        group.AddChild(row);
        table.AddChild(group);

        NotSupportedException missing = Assert.Catch<NotSupportedException>(() => Layout(root, 100, 100))!;
        Assert.That(missing.Message, Does.Contain("header-cell"));
        Assert.That(missing.Message, Does.Contain("property 'text-align'"));

        table.LocalStyle.Set(StyleProperties.TextAlign, TextAlignment.Center);
        NotSupportedException inherited = Assert.Catch<NotSupportedException>(() => Layout(root, 100, 100))!;
        Assert.That(inherited.Message, Does.Contain("header-cell"));
        Assert.That(inherited.Message, Does.Contain("property 'text-align'"));

        header.LocalStyle.Set(StyleProperties.TextAlign, TextAlignment.Right);
        BlockLayoutResult result = Layout(root, 100, 100);
        Assert.That(Box(result, header).BorderBox.Width, Is.EqualTo(100));
    }

    [Test]
    public void Hover_image_on_table_row_is_refused_before_reusing_layout()
    {
        var root = new UiRoot();
        UiElement table = Table(100);
        root.AddChild(table);
        UiElement row = Role(LayoutDisplay.TableRow);
        row.Id = "prices-row";
        row.AddChild(Cell(20));
        table.AddChild(row);

        var gradient = new CssGradient([new(0, new RgbaColor(1, 2, 3, 255)), new(1, new RgbaColor(4, 5, 6, 255))]);
        root.SetStyleSheets([new StyleSheet([new StyleRule("#prices-row:hover",
            new StyleDeclaration<CssGradient?>(StyleProperties.BackgroundImage,
                StyleValue<CssGradient?>.From(gradient)))])]);
        using var coordinator = new ControlCoordinator(root, static () => { });
        var viewport = new LogicalBounds(0, 0, 100, 100);
        coordinator.Update(viewport);
        Assert.That(root.TryGetLayoutBounds(row, out LayoutBox rowBox), Is.True);

        double x = rowBox.BorderBox.X + rowBox.BorderBox.Width / 2;
        double y = rowBox.BorderBox.Y + rowBox.BorderBox.Height / 2;
        long fullBeforeHover = coordinator.FullBlockCalculationCount;
        coordinator.PointerMoved(x, y);
        Assert.That(row.IsHovered, Is.True);

        NotSupportedException error = Assert.Catch<NotSupportedException>(() => coordinator.Update(viewport))!;
        Assert.That(coordinator.FullBlockCalculationCount, Is.EqualTo(fullBeforeHover));
        Assert.That(error.Message, Does.Contain("prices-row"));
        Assert.That(error.Message, Does.Contain("property 'background-image'"));
    }

    [Test]
    public void Hover_background_on_table_row_is_rejected_by_style_validation()
    {
        var root = new UiRoot();
        UiElement table = Table(200);
        root.AddChild(table);

        UiElement row = Role(LayoutDisplay.TableRow);
        row.Id = "row";
        row.AddChild(Cell(10));
        table.AddChild(row);
        root.SetStyleSheets([new StyleSheet([new StyleRule("#row:hover",
            new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
                StyleValue<RgbaColor?>.From(new RgbaColor(40, 80, 120, 255))))])]);

        using var coordinator = new ControlCoordinator(root, static () => { });
        var viewport = new LogicalBounds(0, 0, 240, 80);
        coordinator.Update(viewport);
        coordinator.PointerMoved(5, 5);

        Assert.That(row.IsHovered, Is.True);
        NotSupportedException error = Assert.Catch<NotSupportedException>(() => coordinator.Update(viewport))!;
        Assert.That(error.Message, Does.Contain("background-color"));
    }

    [Test]
    public void Fixed_table_grows_explicit_column_tracks_by_their_hint_ratio_and_publishes_group_extents()
    {
        var root = new UiRoot();
        UiElement table = Table(200);
        root.AddChild(table);

        UiElement group = Role(LayoutDisplay.TableColumnGroup);
        UiElement firstColumn = Role(LayoutDisplay.TableColumn);
        firstColumn.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(30));
        UiElement secondColumn = Role(LayoutDisplay.TableColumn);
        secondColumn.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(70));
        group.AddChild(firstColumn);
        group.AddChild(secondColumn);
        table.AddChild(group);

        UiElement firstCell = Cell(10);
        UiElement secondCell = Cell(10);
        UiElement row = Role(LayoutDisplay.TableRow);
        row.AddChild(firstCell);
        row.AddChild(secondCell);
        table.AddChild(row);

        BlockLayoutResult result = Layout(root, 200, 100);

        Assert.That(Box(result, firstColumn).BorderBox, Is.EqualTo(new LogicalBounds(0, 0, 60, 10)));
        Assert.That(Box(result, secondColumn).BorderBox, Is.EqualTo(new LogicalBounds(60, 0, 140, 10)));
        Assert.That(Box(result, firstCell).BorderBox.Width, Is.EqualTo(60));
        Assert.That(Box(result, secondCell).BorderBox, Is.EqualTo(new LogicalBounds(60, 0, 140, 10)));
        Assert.That(Box(result, group).BorderBox, Is.EqualTo(new LogicalBounds(0, 0, 200, 10)));
    }

    [Test]
    public void Scrolled_table_column_keeps_logical_bounds_and_projects_displayed_bounds_through_table_clip()
    {
        var root = new UiRoot();
        var viewport = Role(LayoutDisplay.Block);
        viewport.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(30));
        viewport.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        root.AddChild(viewport);

        UiElement content = Role(LayoutDisplay.Block);
        UiElement table = Table(100);
        content.AddChild(table);
        viewport.AddChild(content);
        UiElement column = Role(LayoutDisplay.TableColumn);
        column.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        UiElement group = Role(LayoutDisplay.TableColumnGroup);
        group.AddChild(column);
        table.AddChild(group);
        for (int index = 0; index < 2; index++)
        {
            UiElement row = Role(LayoutDisplay.TableRow);
            row.AddChild(Cell(20));
            table.AddChild(row);
        }

        BlockLayoutResult initial = Layout(root, 100, 30);
        Assert.That(initial.TryGetScrollState(viewport, out var initialScroll), Is.True);
        Assert.That(initialScroll.ExtentY, Is.EqualTo(40));
        initial.CommitScrollState();
        viewport.ScrollTo(10);
        Assert.That(initial.TryScroll(viewport, out _), Is.False,
            "Table geometry must use the existing full-layout fallback after a scroll.");

        BlockLayoutResult scrolled = Layout(root, 100, 30);

        Assert.That(Box(scrolled, column).BorderBox, Is.EqualTo(new LogicalBounds(0, 0, 100, 40)));
        Assert.That(scrolled.TryGetDisplayBounds(column, out LayoutBox display), Is.True);
        Assert.That(display.BorderBox, Is.EqualTo(new LogicalBounds(0, -10, 100, 40)));
        Assert.That(scrolled.TryGetClip(column, out LogicalBounds clip), Is.True);
        Assert.That(clip, Is.EqualTo(new LogicalBounds(0, 0, 100, 30)));
    }

    [Test]
    public void Two_row_span_distributes_height_deficit_proportionally_to_existing_row_minima()
    {
        var root = new UiRoot();
        UiElement table = Table(120);
        root.AddChild(table);

        UiElement spanningCell = Cell(90);
        spanningCell.TableRowSpan = 2;
        UiElement firstRowCompanion = Cell(10);
        UiElement firstRow = Role(LayoutDisplay.TableRow);
        firstRow.AddChild(spanningCell);
        firstRow.AddChild(firstRowCompanion);

        UiElement secondRowCell = Cell(20);
        UiElement secondRow = Role(LayoutDisplay.TableRow);
        secondRow.AddChild(secondRowCell);
        table.AddChild(firstRow);
        table.AddChild(secondRow);

        BlockLayoutResult result = Layout(root, 120, 120);

        Assert.That(Box(result, firstRow).BorderBox.Height, Is.EqualTo(30));
        Assert.That(Box(result, secondRow).BorderBox.Height, Is.EqualTo(60));
        Assert.That(Box(result, spanningCell).BorderBox.Height, Is.EqualTo(90));
        Assert.That(Box(result, firstRowCompanion).BorderBox.Height, Is.EqualTo(30));
        Assert.That(Box(result, secondRowCell).BorderBox.Height, Is.EqualTo(60));
        Assert.That(Box(result, secondRow).BorderBox.Y, Is.EqualTo(30));
    }

    [Test]
    public void TableMappingKeepsRequestedSpanAcrossHiddenAndCoveredRows()
    {
        var root = new UiRoot();
        UiElement table = Table(100);
        root.AddChild(table);
        UiElement span = Cell(12);
        span.TableColumnSpan = 2;
        span.TableRowSpan = 4;
        UiElement firstRow = Role(LayoutDisplay.TableRow);
        firstRow.AddChild(span);
        table.AddChild(firstRow);
        UiElement hiddenRow = Role(LayoutDisplay.TableRow);
        hiddenRow.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
        table.AddChild(hiddenRow);
        UiElement[] coveredRows = [Role(LayoutDisplay.TableRow), Role(LayoutDisplay.TableRow)];
        foreach (UiElement row in coveredRows) table.AddChild(row);

        BlockLayoutResult hidden = Layout(root, 100, 100);
        Assert.That(span.TableRowSpan, Is.EqualTo(4));
        Assert.That(hidden.TryGetBounds(hiddenRow, out _), Is.False);
        Assert.That(Box(hidden, coveredRows[0]).BorderBox.Height, Is.Zero);
        Assert.That(Box(hidden, coveredRows[1]).BorderBox.Height, Is.EqualTo(12));

        hiddenRow.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.TableRow);
        BlockLayoutResult shown = Layout(root, 100, 100);
        Assert.That(span.TableRowSpan, Is.EqualTo(4));
        Assert.That(shown.TryGetBounds(hiddenRow, out _), Is.True);
        Assert.That(Box(shown, hiddenRow).BorderBox.Height, Is.Zero);
        Assert.That(Box(shown, coveredRows[1]).BorderBox.Height, Is.EqualTo(12));
    }

    [Test]
    public void TableColumnCountIgnoresDisplayNoneButKeepsVisibilityHiddenCells()
    {
        var root = new UiRoot();
        UiElement table = Table(200);
        root.AddChild(table);
        UiElement first = Cell(0);
        UiElement omitted = Cell(0);
        omitted.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
        UiElement hidden = Cell(0);
        hidden.LocalStyle.Set(StyleProperties.Visibility, VisibilityMode.Hidden);
        UiElement firstRow = Role(LayoutDisplay.TableRow);
        firstRow.AddChild(first);
        firstRow.AddChild(omitted);
        firstRow.AddChild(hidden);
        table.AddChild(firstRow);
        UiElement nextSecond = Cell(0);
        UiElement nextRow = Role(LayoutDisplay.TableRow);
        nextRow.AddChild(Cell(0));
        nextRow.AddChild(nextSecond);
        table.AddChild(nextRow);

        BlockLayoutResult result = Layout(root, 200, 100);
        Assert.That(result.TryGetBounds(omitted, out _), Is.False);
        Assert.That(result.TryGetBounds(hidden, out _), Is.True);
        Assert.That(Box(result, hidden).BorderBox.X, Is.EqualTo(100));
        Assert.That(Box(result, nextSecond).BorderBox.X, Is.EqualTo(100));
    }

    [Test]
    public void TableSpanErrorsIdentifyTheOverlappingCellAndUncoveredRow()
    {
        var overlapRoot = new UiRoot();
        UiElement overlapTable = Table(300);
        overlapRoot.AddChild(overlapTable);
        UiElement occupied = Cell(0);
        occupied.TableRowSpan = 2;
        UiElement firstRow = Role(LayoutDisplay.TableRow);
        firstRow.AddChild(Cell(0));
        firstRow.AddChild(occupied);
        firstRow.AddChild(Cell(0));
        overlapTable.AddChild(firstRow);
        UiElement overlap = Cell(0);
        overlap.Id = "overlap-cell";
        overlap.TableColumnSpan = 2;
        UiElement overlapRow = Role(LayoutDisplay.TableRow);
        overlapRow.AddChild(overlap);
        overlapTable.AddChild(overlapRow);
        NotSupportedException overlapError = Assert.Catch<NotSupportedException>(() => Layout(overlapRoot, 300, 100))!;
        Assert.That(overlapError.Message, Does.Contain("overlap-cell"));
        Assert.That(overlapError.Message, Does.Contain("property 'children'"));

        var gapRoot = new UiRoot();
        UiElement gapTable = Table(300);
        gapRoot.AddChild(gapTable);
        UiElement fullRow = Role(LayoutDisplay.TableRow);
        fullRow.AddChild(Cell(0));
        fullRow.AddChild(Cell(0));
        fullRow.AddChild(Cell(0));
        gapTable.AddChild(fullRow);
        UiElement gapRow = Role(LayoutDisplay.TableRow);
        gapRow.Id = "gap-row";
        gapRow.AddChild(Cell(0));
        gapRow.AddChild(Cell(0));
        gapTable.AddChild(gapRow);
        NotSupportedException gapError = Assert.Catch<NotSupportedException>(() => Layout(gapRoot, 300, 100))!;
        Assert.That(gapError.Message, Does.Contain("gap-row"));
        Assert.That(gapError.Message, Does.Contain("property 'children'"));
    }

    [TestCase(TableLayoutMode.Fixed)]
    [TestCase(TableLayoutMode.Auto)]
    public void TableSpanIncludesItsInternalGapAndPlacesTheFollowingCell(TableLayoutMode mode)
    {
        var root = new UiRoot();
        UiElement table = Table(212);
        table.LocalStyle.Set(LayoutProperties.TableLayout, mode);
        table.LocalStyle.Set(LayoutProperties.BorderSpacing, new TableBorderSpacing(8, 0));
        root.AddChild(table);
        UiElement[] tracks = [Cell(0), Cell(0), Cell(0)];
        tracks[0].LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(70));
        tracks[1].LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(90));
        tracks[2].LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(20));
        UiElement sizingRow = Role(LayoutDisplay.TableRow);
        foreach (UiElement track in tracks) sizingRow.AddChild(track);
        table.AddChild(sizingRow);
        UiElement span = Cell(0);
        span.TableColumnSpan = 2;
        span.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(168));
        UiElement following = Cell(0);
        UiElement dataRow = Role(LayoutDisplay.TableRow);
        dataRow.AddChild(span);
        dataRow.AddChild(following);
        table.AddChild(dataRow);

        BlockLayoutResult result = Layout(root, 212, 100);
        Assert.That(Box(result, tracks[0]).BorderBox.Width, Is.EqualTo(70));
        Assert.That(Box(result, tracks[1]).BorderBox.Width, Is.EqualTo(90));
        Assert.That(Box(result, tracks[2]).BorderBox.Width, Is.EqualTo(20));
        Assert.That(Box(result, span).BorderBox.Width, Is.EqualTo(168));
        Assert.That(Box(result, following).BorderBox.X, Is.EqualTo(184));
    }

    [TestCase(TableLayoutMode.Fixed)]
    [TestCase(TableLayoutMode.Auto)]
    public void TableRejectsSpacingThatExceedsItsWidthAtTheTable(TableLayoutMode mode)
    {
        var root = new UiRoot();
        UiElement table = Table(29);
        table.LocalStyle.Set(LayoutProperties.TableLayout, mode);
        table.LocalStyle.Set(LayoutProperties.BorderSpacing, new TableBorderSpacing(10, 0));
        root.AddChild(table);
        UiElement row = Role(LayoutDisplay.TableRow);
        row.AddChild(Cell(0));
        row.AddChild(Cell(0));
        table.AddChild(row);

        NotSupportedException error = Assert.Catch<NotSupportedException>(() => Layout(root, 29, 100))!;
        Assert.That(error.Message, Does.Contain("border-spacing"));
    }

    [Test]
    public void TableGroupsApplyMiddleAndBottomOffsetsAndCountTheFollowingGapOnce()
    {
        var root = new UiRoot();
        UiElement table = Table(120);
        table.LocalStyle.Set(LayoutProperties.BorderSpacing, new TableBorderSpacing(0, 6));
        root.AddChild(table);
        UiElement body = Role(LayoutDisplay.TableRowGroup);
        UiElement firstRow = Role(LayoutDisplay.TableRow);
        UiElement middle = Cell(10);
        middle.LocalStyle.Set(LayoutProperties.VerticalAlign, TableVerticalAlign.Middle);
        UiElement bottom = Cell(10);
        bottom.LocalStyle.Set(LayoutProperties.VerticalAlign, TableVerticalAlign.Bottom);
        firstRow.AddChild(middle);
        firstRow.AddChild(bottom);
        firstRow.AddChild(Cell(30));
        body.AddChild(firstRow);
        table.AddChild(body);
        UiElement footer = Role(LayoutDisplay.TableFooterGroup);
        UiElement nextRow = Role(LayoutDisplay.TableRow);
        nextRow.AddChild(Cell(0));
        nextRow.AddChild(Cell(0));
        nextRow.AddChild(Cell(0));
        footer.AddChild(nextRow);
        table.AddChild(footer);

        BlockLayoutResult result = Layout(root, 120, 100);
        double rowY = Box(result, firstRow).BorderBox.Y;
        Assert.That(Box(result, middle).ContentBox.Y - rowY, Is.EqualTo(20));
        Assert.That(Box(result, bottom).ContentBox.Y - rowY, Is.EqualTo(30));
        Assert.That(Box(result, nextRow).BorderBox.Y, Is.EqualTo(rowY + 36));
    }

    private static UiElement Table(double width)
    {
        var table = Role(LayoutDisplay.Table);
        table.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width));
        table.LocalStyle.Set(LayoutProperties.TableLayout, TableLayoutMode.Fixed);
        table.LocalStyle.Set(LayoutProperties.BorderSpacing, new TableBorderSpacing(0, 0));
        return table;
    }

    private static UiElement Role(LayoutDisplay display)
    {
        var element = new UiElement();
        element.LocalStyle.Set(LayoutProperties.Display, display);
        if (display != LayoutDisplay.Table) element.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        return element;
    }

    private static UiElement Cell(double minimumHeight)
    {
        UiElement cell = Role(LayoutDisplay.TableCell);
        cell.LocalStyle.Set(LayoutProperties.VerticalAlign, TableVerticalAlign.Top);
        cell.LocalStyle.Set(LayoutProperties.PaddingTop, minimumHeight);
        return cell;
    }

    private static BlockLayoutResult Layout(UiRoot root, double width, double height)
    {
        new StyleResolver().Update(root);
        return BlockLayout.Calculate(root, new LogicalBounds(0, 0, width, height));
    }

    private static LayoutBox Box(BlockLayoutResult result, UiElement element)
    {
        Assert.That(result.TryGetBounds(element, out LayoutBox box), Is.True);
        return box;
    }
}
