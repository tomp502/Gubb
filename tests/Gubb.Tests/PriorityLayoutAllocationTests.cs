using Gubb.Controls;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class PriorityLayoutAllocationTests
{
    private static UiElement Block(double? width = null, double? height = null)
    {
        var element = new UiElement();
        element.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        if (width.HasValue) element.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width.Value));
        if (height.HasValue) element.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height.Value));
        return element;
    }

    private static BlockLayoutResult Layout(UiRoot root, double width, double height)
    {
        new StyleResolver().Update(root);
        return BlockLayout.Calculate(root, new LogicalBounds(0, 0, width, height));
    }

    [Test]
    public void GridFractionalTracksDivideRemainingWidthAfterFixedTracksAndGap()
    {
        var root = new UiRoot();
        var grid = Block(200);
        root.Add(grid);
        grid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Grid);
        grid.LocalStyle.Set(LayoutProperties.GridTemplateColumns, new GridTrackList(GridTrack.Pixels(50), GridTrack.ZeroMinFraction(1), GridTrack.ZeroMinFraction(1)));
        grid.LocalStyle.Set(LayoutProperties.ColumnGap, 10d);
        var a = Block();
        var b = Block();
        var c = Block();
        grid.Add(a);
        grid.Add(b);
        grid.Add(c);

        var result = Layout(root, 200, 100);

        Assert.That(Box(result, a).BorderBox, Is.EqualTo(new LogicalBounds(0, 0, 50, 0)));
        Assert.That(Box(result, b).BorderBox.X, Is.EqualTo(60));
        Assert.That(Box(result, b).BorderBox.Width, Is.EqualTo(65).Within(0.0001));
        Assert.That(Box(result, c).BorderBox.X, Is.EqualTo(135));
        Assert.That(Box(result, c).BorderBox.Width, Is.EqualTo(65).Within(0.0001));
    }

    [Test]
    public void GridExplicitLineAndSpanPlaceItemAcrossRequestedTracks()
    {
        var root = new UiRoot();
        var grid = Block(180);
        root.Add(grid);
        grid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Grid);
        grid.LocalStyle.Set(LayoutProperties.GridTemplateColumns, new GridTrackList(GridTrack.Pixels(40), GridTrack.Pixels(60), GridTrack.Pixels(80)));
        var item = Block(height: 20);
        item.LocalStyle.Set(LayoutProperties.GridColumnStart, GridPlacement.Line(2));
        item.LocalStyle.Set(LayoutProperties.GridColumnEnd, GridPlacement.Span(2));
        grid.Add(item);
        Assert.That(Box(Layout(root, 180, 100), item).BorderBox, Is.EqualTo(new LogicalBounds(40, 0, 140, 20)));
    }

    [Test]
    public void GridAutoPlacementWrapsToNextRowWhenSpanNoLongerFits()
    {
        var root = new UiRoot();
        var grid = Block(100);
        root.Add(grid);
        grid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Grid);
        grid.LocalStyle.Set(LayoutProperties.GridTemplateColumns, new GridTrackList(GridTrack.Pixels(40), GridTrack.Pixels(60)));
        grid.LocalStyle.Set(LayoutProperties.RowGap, 5d);
        var first = Block(100, 10);
        var second = Block(height: 20);
        second.LocalStyle.Set(LayoutProperties.GridColumnEnd, GridPlacement.Span(2));
        grid.Add(first);
        grid.Add(second);
        var result = Layout(root, 100, 100);
        Assert.That(Box(result, first).BorderBox, Is.EqualTo(new LogicalBounds(0, 0, 100, 10)));
        Assert.That(Box(result, second).BorderBox, Is.EqualTo(new LogicalBounds(0, 15, 100, 20)));
    }

    [Test]
    public void GridExplicitFirstColumnProgressesPastFlattenedInt32Range()
    {
        const int columns = 100_000, items = 21_477;
        var root = new UiRoot();
        var grid = Block(1);
        root.Add(grid);
        grid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Grid);
        grid.LocalStyle.Set(LayoutProperties.GridTemplateColumns, new GridTrackList(Enumerable.Repeat(GridTrack.Pixels(1), columns).ToArray()));
        UiElement? penultimate = null, last = null;
        for (int index = 0; index < items; index++)
        {
            var child = Block(height: 1);
            child.LocalStyle.Set(LayoutProperties.GridColumnStart, GridPlacement.Line(1));
            grid.Add(child);
            penultimate = last;
            last = child;
        }

        var result = Layout(root, 1, items);

        Assert.That(Box(result, penultimate!).BorderBox, Is.EqualTo(new LogicalBounds(0, items - 2, 1, 1)));
        Assert.That(Box(result, last!).BorderBox, Is.EqualTo(new LogicalBounds(0, items - 1, 1, 1)));
    }

    [Test]
    public void GridOverColumnLimitRefusalPreservesPreviouslyPublishedGeometry()
    {
        var root = new UiRoot();
        var grid = Block(1);
        root.Add(grid);
        grid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Grid);
        grid.LocalStyle.Set(LayoutProperties.GridTemplateColumns, new GridTrackList(GridTrack.Pixels(1)));
        using var coordinator = new ControlCoordinator(root, static () => { });
        var viewport = new LogicalBounds(0, 0, 10, 10);
        coordinator.Update(viewport);
        Assert.That(root.TryGetLayout(grid, out var committed), Is.True);

        grid.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(2));
        grid.LocalStyle.Set(LayoutProperties.GridTemplateColumns,
            new GridTrackList(Enumerable.Repeat(GridTrack.Pixels(1), 100_001).ToArray()));

        var error = Assert.Throws<InvalidOperationException>(() => coordinator.Update(viewport));
        Assert.That(error!.Message, Does.Contain("layout resource limits"));
        Assert.That(root.TryGetLayout(grid, out var after), Is.True);
        Assert.That(after, Is.EqualTo(committed));

        grid.LocalStyle.Set(LayoutProperties.GridTemplateColumns, new GridTrackList(GridTrack.Pixels(1)));
        coordinator.Update(viewport);
        Assert.That(root.TryGetLayout(grid, out var recovered), Is.True);
        Assert.That(recovered.BorderBox.Width, Is.EqualTo(2));
    }

    [Test]
    public void GridRejectsInlineDirectChildWithDocumentedShapeError()
    {
        var root = new UiRoot();
        var grid = Block(100);
        root.Add(grid);
        grid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Grid);
        grid.LocalStyle.Set(LayoutProperties.GridTemplateColumns, new GridTrackList(GridTrack.Pixels(100)));
        var inline = new UiElement();
        inline.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Inline);
        grid.Add(inline);
        var error = Assert.Catch<NotSupportedException>(() => Layout(root, 100, 100));
        Assert.That(error!.Message, Does.Contain("Grid items must be ordinary blocks"));
    }

    [Test]
    public void FixedTableUsesColumnHintsAndSeparateOuterSpacing()
    {
        var (root, table, cells) = FixedTable(200, new TableBorderSpacing(5, 3), [LayoutLength.Pixels(60), LayoutLength.Auto]);
        var result = Layout(root, 200, 100);
        Assert.That(Box(result, cells[0]).BorderBox, Is.EqualTo(new LogicalBounds(5, 3, 60, 10)));
        Assert.That(Box(result, cells[1]).BorderBox, Is.EqualTo(new LogicalBounds(70, 3, 125, 10)));
        Assert.That(Box(result, table).BorderBox.Width, Is.EqualTo(200));
    }

    [Test]
    public void FixedTableFirstRowCellHintSetsTrackAndLaterHintDoesNotReplaceIt()
    {
        var root = new UiRoot();
        var table = Table(200);
        root.Add(table);
        var first = Row(Cell(LayoutLength.Pixels(70), 10), Cell(LayoutLength.Auto, 10));
        var laterFirst = Cell(LayoutLength.Pixels(120), 10);
        var laterSecond = Cell(LayoutLength.Auto, 10);
        var later = Row(laterFirst, laterSecond);
        table.Add(first);
        table.Add(later);
        var result = Layout(root, 200, 100);
        Assert.That(Box(result, laterFirst).BorderBox.X, Is.Zero);
        Assert.That(Box(result, laterFirst).BorderBox.Width, Is.EqualTo(70));
    }

    [Test]
    public void FixedTableColspanIncludesInternalSpacingAndFollowingCellStartsAfterSpan()
    {
        var root = new UiRoot();
        var table = Table(200);
        table.LocalStyle.Set(LayoutProperties.BorderSpacing, new TableBorderSpacing(4, 2));
        root.Add(table);
        var spanning = Cell(LayoutLength.Pixels(100), 10);
        spanning.TableColumnSpan = 2;
        var third = Cell(LayoutLength.Auto, 10);
        table.Add(Row(spanning, third));
        var result = Layout(root, 200, 100);
        Assert.That(Box(result, spanning).BorderBox, Is.EqualTo(new LogicalBounds(4, 2, 100, 10)));
        Assert.That(Box(result, third).BorderBox.X, Is.EqualTo(108).Within(0.0001));
    }

    [Test]
    public void FixedTableGroupedRowspanClampsAtGroupBoundary()
    {
        var root = new UiRoot();
        var table = Table(120);
        root.Add(table);
        var first = Cell(LayoutLength.Auto, 10);
        first.TableRowSpan = 5;
        var group = new UiElement();
        group.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.TableRowGroup);
        group.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        group.Add(Row(first, Cell(LayoutLength.Auto, 10)));
        var freeTrackCell = Cell(LayoutLength.Auto, 10);
        group.Add(Row(freeTrackCell));
        table.LocalStyle.Set(LayoutProperties.BorderSpacing, new TableBorderSpacing(2, 2));
        table.Add(group);
        var nextGroup = new UiElement();
        nextGroup.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.TableRowGroup);
        nextGroup.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        nextGroup.Add(Row(Cell(LayoutLength.Auto, 10), Cell(LayoutLength.Auto, 10)));
        table.Add(nextGroup);
        var result = Layout(root, 120, 100);
        Assert.That(Box(result, first).BorderBox.Height, Is.EqualTo(22));
        Assert.That(Box(result, freeTrackCell).BorderBox.X, Is.EqualTo(61));
    }

    [Test]
    public void FixedTableRejectsColumnHintsThatOvercommitContentWidth()
    {
        var root = new UiRoot();
        var table = Table(100);
        root.Add(table);
        table.Add(Row(Cell(LayoutLength.Pixels(60), 5), Cell(LayoutLength.Pixels(50), 5)));
        var error = Assert.Catch<NotSupportedException>(() => Layout(root, 100, 100));
        Assert.That(error!.Message, Does.Contain("width hints exceed"));
    }

    [Test]
    public void TableTracksRecomputeOnViewportResize()
    {
        var root = new UiRoot();
        var table = Table(200);
        table.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
        table.LocalStyle.Set(LayoutProperties.BorderSpacing, new TableBorderSpacing(2, 2));
        var fixedCell = Cell(LayoutLength.Pixels(50), 10);
        var flexibleCell = Cell(LayoutLength.Auto, 10);
        var row = Row(fixedCell, flexibleCell);
        table.Add(row);
        root.Add(table);
        Assert.That(Box(Layout(root, 200, 100), flexibleCell).BorderBox.Width, Is.EqualTo(144));
        Assert.That(Box(Layout(root, 240, 100), flexibleCell).BorderBox.Width, Is.EqualTo(184));
    }

    [Test]
    public void RelativeOffsetChangesPublishedPositionWithoutChangingFlowSlot()
    {
        var root = new UiRoot();
        var parent = Block(100);
        root.Add(parent);
        var moved = Block(20, 10);
        moved.LocalStyle.Set(LayoutProperties.Position, PositionMode.Relative);
        moved.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(7));
        var following = Block(20, 5);
        parent.Add(moved);
        parent.Add(following);
        var result = Layout(root, 100, 100);
        Assert.That(Box(result, moved).BorderBox, Is.EqualTo(new LogicalBounds(7, 0, 20, 10)));
        Assert.That(Box(result, following).BorderBox.Y, Is.EqualTo(10));
    }

    [Test]
    public void AbsoluteChildUsesNearestPositionedAncestorPaddingBoxAndDoesNotAffectHeight()
    {
        var root = new UiRoot();
        var parent = Block(100);
        parent.LocalStyle.Set(LayoutProperties.Position, PositionMode.Relative);
        parent.LocalStyle.Set(LayoutProperties.PaddingLeft, 5d);
        parent.LocalStyle.Set(LayoutProperties.PaddingTop, 4d);
        root.Add(parent);
        var flow = Block(10, 12);
        var absolute = Block(20, 8);
        absolute.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
        absolute.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(10));
        absolute.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(6));
        parent.Add(flow);
        parent.Add(absolute);
        var result = Layout(root, 100, 100);
        Assert.That(Box(result, absolute).BorderBox, Is.EqualTo(new LogicalBounds(10, 6, 20, 8)));
        Assert.That(Box(result, parent).BorderBox.Height, Is.EqualTo(16));
    }

    [Test]
    public void FixedHeightOverflowViewportClampsCommittedOffsetWhenContentShrinks()
    {
        var root = new UiRoot();
        var viewport = Block();
        viewport.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        viewport.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        root.Add(viewport);
        var content = Block();
        var tallContent = Block(80, 100);
        content.Add(tallContent);
        viewport.Add(content);
        var initial = Layout(root, 80, 40);
        Assert.That(initial.TryGetScrollState(viewport, out var first), Is.True);
        Assert.That(first.ExtentY - first.Height, Is.EqualTo(60));
        initial.CommitScrollState();
        viewport.ScrollTo(0, 60);
        Assert.That(viewport.ScrollOffsetForLayout, Is.EqualTo(60));
        tallContent.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(30));
        var resized = Layout(root, 80, 40);
        Assert.That(resized.TryGetScrollState(viewport, out var state), Is.True);
        Assert.That(state.ExtentY, Is.EqualTo(30));
        Assert.That(state.OffsetY, Is.Zero);
        resized.CommitScrollState();
        Assert.That(viewport.ScrollOffsetY, Is.Zero);
    }

    private static LayoutBox Box(BlockLayoutResult result, UiElement element)
    {
        Assert.That(result.TryGetBounds(element, out var box), Is.True);
        return box;
    }

    private static UiElement Table(double width)
    {
        var table = new UiElement();
        table.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Table);
        table.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width));
        table.LocalStyle.Set(LayoutProperties.TableLayout, TableLayoutMode.Fixed);
        table.LocalStyle.Set(LayoutProperties.VerticalAlign, TableVerticalAlign.Top);
        return table;
    }

    private static UiElement Row(params UiElement[] cells)
    {
        var row = new UiElement();
        row.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.TableRow);
        row.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        foreach (var cell in cells) row.Add(cell);
        return row;
    }

    private static UiElement Cell(LayoutLength width, double height)
    {
        var cell = new UiElement();
        cell.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.TableCell);
        cell.LocalStyle.Set(LayoutProperties.VerticalAlign, TableVerticalAlign.Top);
        cell.LocalStyle.Set(LayoutProperties.Width, width);
        cell.LocalStyle.Set(LayoutProperties.PaddingTop, height);
        return cell;
    }

    private static (UiRoot Root, UiElement Table, UiElement[] Cells) FixedTable(double width, TableBorderSpacing spacing, LayoutLength[] hints)
    {
        var root = new UiRoot();
        var table = Table(width);
        table.LocalStyle.Set(LayoutProperties.BorderSpacing, spacing);
        root.Add(table);
        var cells = hints.Select(hint => Cell(hint, 10)).ToArray();
        table.Add(Row(cells));
        return (root, table, cells);
    }
}
