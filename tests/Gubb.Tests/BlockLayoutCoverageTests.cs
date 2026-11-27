using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class BlockLayoutCoverageTests
{
    [Test]
    public void AutomaticTableUsesIntrinsicFloorsFromEveryRowAndInterpolatesHeadroom()
    {
        var root = new UiRoot();
        var table = AutoTable(100);
        root.Add(table);
        var first = Row(Cell("aaa x"), Cell("bb"));
        var second = Row(Cell("a"), Cell("cccc yy"));
        table.Add(first);
        table.Add(second);

        var result = Layout(root, 100, MeasureWords);

        Assert.That(Box(result, CellAt(first, 0)).BorderBox.Width, Is.EqualTo(42).Within(0.0001));
        Assert.That(Box(result, CellAt(first, 1)).BorderBox.Width, Is.EqualTo(58).Within(0.0001));
        Assert.That(Box(result, CellAt(second, 0)).BorderBox.Width, Is.EqualTo(42).Within(0.0001));
        Assert.That(Box(result, CellAt(second, 1)).BorderBox.X, Is.EqualTo(42).Within(0.0001));
    }

    [Test]
    public void AutomaticTableGrowsAbovePreferredWidthsInProportionToPreferredTracks()
    {
        var root = new UiRoot();
        var table = AutoTable(180);
        root.Add(table);
        var row = Row(Cell("aa"), Cell("bbbb"));
        table.Add(row);

        var result = Layout(root, 180, MeasureWords);

        Assert.That(Box(result, CellAt(row, 0)).BorderBox.Width, Is.EqualTo(60).Within(0.0001));
        Assert.That(Box(result, CellAt(row, 1)).BorderBox.Width, Is.EqualTo(120).Within(0.0001));
    }

    [Test]
    public void AutomaticTableDistributesAColspanMinimumAcrossCoveredTracks()
    {
        var root = new UiRoot();
        var table = AutoTable(130);
        root.Add(table);
        var baseline = Row(Cell("a"), Cell("a"), Cell("a"));
        var span = Cell("", 100);
        span.TableColumnSpan = 2;
        table.Add(baseline);
        table.Add(Row(span, Cell("a")));

        var result = Layout(root, 130, MeasureWords);

        Assert.That(Box(result, CellAt(baseline, 0)).BorderBox.Width, Is.EqualTo(59.090909).Within(0.0001));
        Assert.That(Box(result, CellAt(baseline, 1)).BorderBox.Width, Is.EqualTo(59.090909).Within(0.0001));
        Assert.That(Box(result, CellAt(baseline, 2)).BorderBox.Width, Is.EqualTo(11.818182).Within(0.0001));
        Assert.That(Box(result, span).BorderBox.Width, Is.EqualTo(118.181818).Within(0.0001));
    }

    [Test]
    public void AutomaticTableRejectsAvailableWidthBelowIntrinsicMinimum()
    {
        var root = new UiRoot();
        var table = AutoTable(30);
        root.Add(table);
        table.Add(Row(Cell("long"), Cell("words")));

        var error = Assert.Catch<NotSupportedException>(() => Layout(root, 30, MeasureWords));
        Assert.That(error!.Message, Does.Contain("minimum width requirements exceed"));
    }

    [Test]
    public void AutomaticTableTrackAllocationRecomputesWhenViewportWidthChanges()
    {
        var root = new UiRoot();
        var table = AutoTable(100);
        table.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
        root.Add(table);
        var row = Row(Cell("aa x"), Cell("bbbb yy"));
        table.Add(row);

        var narrow = Layout(root, 100, MeasureWords);
        var wide = Layout(root, 140, MeasureWords);

        Assert.That(Box(narrow, CellAt(row, 0)).BorderBox.Width, Is.EqualTo(36).Within(0.0001));
        Assert.That(Box(wide, CellAt(row, 0)).BorderBox.Width, Is.EqualTo(50.909091).Within(0.0001));
        Assert.That(Box(wide, CellAt(row, 1)).BorderBox.Width, Is.EqualTo(89.090909).Within(0.0001));
    }

    [Test]
    public void WrappedFlexRowPlacesWholeItemsOnLinesAndAppliesBothGaps()
    {
        var root = new UiRoot();
        var flex = Flex(100);
        flex.LocalStyle.Set(LayoutProperties.Wrap, FlexWrap.Wrap);
        flex.LocalStyle.Set(LayoutProperties.ColumnGap, 10d);
        flex.LocalStyle.Set(LayoutProperties.RowGap, 5d);
        root.Add(flex);
        var a = FlexItem(60, 10);
        var b = FlexItem(50, 20);
        var c = FlexItem(40, 12);
        flex.Add(a); flex.Add(b); flex.Add(c);

        var result = Layout(root, 100);

        Assert.That(Box(result, a).BorderBox, Is.EqualTo(new LogicalBounds(0, 0, 60, 10)));
        Assert.That(Box(result, b).BorderBox, Is.EqualTo(new LogicalBounds(0, 15, 50, 20)));
        Assert.That(Box(result, c).BorderBox, Is.EqualTo(new LogicalBounds(60, 15, 40, 12)));
        Assert.That(Box(result, flex).BorderBox.Height, Is.EqualTo(35));
    }

    [Test]
    public void WrappedFlexOversizedItemOccupiesItsOwnLineAndMayOverflowCrossAxis()
    {
        var root = new UiRoot();
        var flex = Flex(100);
        flex.LocalStyle.Set(LayoutProperties.Wrap, FlexWrap.Wrap);
        flex.LocalStyle.Set(LayoutProperties.RowGap, 3d);
        root.Add(flex);
        var first = FlexItem(120, 8);
        first.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        var second = FlexItem(30, 9);
        flex.Add(first); flex.Add(second);

        var result = Layout(root, 100);

        Assert.That(Box(result, first).BorderBox, Is.EqualTo(new LogicalBounds(0, 0, 120, 8)));
        Assert.That(Box(result, second).BorderBox, Is.EqualTo(new LogicalBounds(0, 11, 30, 9)));
    }

    [Test]
    public void FlexShrinkFreezesItemAtMinimumAndRedistributesRemainingPressure()
    {
        var root = new UiRoot();
        var flex = Flex(100);
        root.Add(flex);
        var first = FlexItem(80, 10);
        first.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(60));
        var second = FlexItem(80, 10);
        flex.Add(first); flex.Add(second);

        var result = Layout(root, 100);

        Assert.That(Box(result, first).BorderBox.Width, Is.EqualTo(60));
        Assert.That(Box(result, second).BorderBox.X, Is.EqualTo(60));
        Assert.That(Box(result, second).BorderBox.Width, Is.EqualTo(40));
    }

    [Test]
    public void FlexShrinkZeroPreservesBasisAndAllowsOverflow()
    {
        var root = new UiRoot();
        var flex = Flex(100);
        root.Add(flex);
        var child = FlexItem(140, 10);
        child.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        flex.Add(child);

        var result = Layout(root, 100);

        Assert.That(Box(result, child).BorderBox, Is.EqualTo(new LogicalBounds(0, 0, 140, 10)));
    }

    [Test]
    public void RowReverseChangesPlacementButNotTreeOrder()
    {
        var root = new UiRoot();
        var flex = Flex(100);
        flex.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.RowReverse);
        root.Add(flex);
        var first = FlexItem(20, 10);
        var second = FlexItem(30, 10);
        flex.Add(first); flex.Add(second);

        var result = Layout(root, 100);

        Assert.That(Box(result, first).BorderBox.X, Is.EqualTo(80));
        Assert.That(Box(result, second).BorderBox.X, Is.EqualTo(50));
        Assert.That(flex.Children[0], Is.SameAs(first));
        Assert.That(flex.Children[1], Is.SameAs(second));
    }

    [Test]
    public void ColumnFlexDistributesAvailableHeightAndRespectsRowGap()
    {
        var root = new UiRoot();
        var flex = Flex(80, 100);
        flex.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        flex.LocalStyle.Set(LayoutProperties.RowGap, 10d);
        root.Add(flex);
        var first = FlexItem(30, 20);
        first.LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
        var second = FlexItem(30, 20);
        second.LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
        flex.Add(first); flex.Add(second);

        var result = Layout(root, 80, 100);

        Assert.That(Box(result, first).BorderBox.Height, Is.EqualTo(45));
        Assert.That(Box(result, second).BorderBox.Y, Is.EqualTo(55));
        Assert.That(Box(result, second).BorderBox.Height, Is.EqualTo(45));
    }

    [Test]
    public void WrappedColumnStartsANewColumnWhenMainAxisSpaceRunsOut()
    {
        var root = new UiRoot();
        var flex = Flex(100, 100);
        flex.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        flex.LocalStyle.Set(LayoutProperties.Wrap, FlexWrap.Wrap);
        flex.LocalStyle.Set(LayoutProperties.RowGap, 5d);
        flex.LocalStyle.Set(LayoutProperties.ColumnGap, 4d);
        root.Add(flex);
        var first = FlexItem(20, 60);
        var second = FlexItem(30, 50);
        var third = FlexItem(30, 40);
        flex.Add(first); flex.Add(second); flex.Add(third);

        var result = Layout(root, 100, 100);

        Assert.That(Box(result, first).BorderBox, Is.EqualTo(new LogicalBounds(0, 0, 20, 60)));
        Assert.That(Box(result, second).BorderBox, Is.EqualTo(new LogicalBounds(47, 0, 30, 50)));
        Assert.That(Box(result, third).BorderBox, Is.EqualTo(new LogicalBounds(47, 55, 30, 40)));
    }

    [Test]
    public void NestedOverflowClipsChildAndReportsTwoAxisScrollRanges()
    {
        var root = new UiRoot();
        var viewport = Block(height: 40);
        viewport.LocalStyle.Set(LayoutProperties.OverflowX, OverflowMode.Auto);
        viewport.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        root.Add(viewport);
        var content = Block(100);
        content.Add(Block(height: 80));
        viewport.Add(content);

        var result = Layout(root, 50, 40);

        Assert.That(result.TryGetClip(viewport, out var clip), Is.True);
        Assert.That(clip, Is.EqualTo(Box(result, viewport).ContentBox));
        Assert.That(result.TryGetScrollState(viewport, out var state), Is.True);
        Assert.That(state.ExtentX - state.Width, Is.EqualTo(50));
        Assert.That(state.ExtentY - state.Height, Is.EqualTo(40));
    }

    [Test]
    public void PositionedFlowChildDoesNotConsumeFollowingBlockSlot()
    {
        var root = new UiRoot();
        var parent = Block(100);
        parent.LocalStyle.Set(LayoutProperties.Position, PositionMode.Relative);
        root.Add(parent);
        var flow = Block(100, 12);
        var absolute = Block(20, 8);
        absolute.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
        absolute.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(10));
        absolute.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(3));
        var next = Block(100, 5);
        parent.Add(flow); parent.Add(absolute); parent.Add(next);

        var result = Layout(root, 100);

        Assert.That(Box(result, absolute).BorderBox, Is.EqualTo(new LogicalBounds(10, 3, 20, 8)));
        Assert.That(Box(result, next).BorderBox.Y, Is.EqualTo(12));
        Assert.That(Box(result, parent).BorderBox.Height, Is.EqualTo(17));
    }

    private static BlockLayoutResult Layout(UiRoot root, double width, TextContentMeasurer? measure = null)
    {
        new StyleResolver().Update(root);
        return BlockLayout.Calculate(root, new LogicalBounds(0, 0, width, 200), null, null, measure);
    }

    private static BlockLayoutResult Layout(UiRoot root, double width, double height)
    {
        new StyleResolver().Update(root);
        return BlockLayout.Calculate(root, new LogicalBounds(0, 0, width, height));
    }

    private static TextContentMetrics MeasureWords(string text, string? family, double size, bool wrap,
        FontWeight weight = FontWeight.Normal, object? requestIdentity = null)
    {
        string[] words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        double min = words.Length == 0 ? 0 : words.Max(word => word.Length * 10d);
        double max = text.Length * 10d;
        return new TextContentMetrics(min, max, 10);
    }

    private static UiElement Block(double? width = null, double? height = null)
    {
        var element = new UiElement();
        element.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        if (width.HasValue) element.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width.Value));
        if (height.HasValue) element.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height.Value));
        return element;
    }

    private static UiElement Flex(double width, double? height = null)
    {
        var element = Block(width, height);
        element.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        return element;
    }

    private static UiElement FlexItem(double width, double height)
    {
        var element = Block(width, height);
        return element;
    }

    private static UiElement AutoTable(double width)
    {
        var table = new UiElement();
        table.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Table);
        table.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width));
        table.LocalStyle.Set(LayoutProperties.TableLayout, TableLayoutMode.Auto);
        table.LocalStyle.Set(LayoutProperties.VerticalAlign, TableVerticalAlign.Top);
        table.LocalStyle.Set(LayoutProperties.BorderSpacing, new TableBorderSpacing(0, 0));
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

    private static UiElement Cell(string text, double? width = null)
    {
        var cell = new UiElement();
        cell.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.TableCell);
        cell.LocalStyle.Set(LayoutProperties.VerticalAlign, TableVerticalAlign.Top);
        if (width.HasValue) cell.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width.Value));
        if (text.Length != 0)
        {
            var label = new Label { Text = text };
            label.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            cell.Add(label);
        }
        return cell;
    }

    private static LayoutBox Box(BlockLayoutResult result, UiElement element)
    {
        Assert.That(result.TryGetBounds(element, out var box), Is.True);
        return box;
    }

    private static UiElement CellAt(UiElement row, int index) => (UiElement)row.Children[index];
}
