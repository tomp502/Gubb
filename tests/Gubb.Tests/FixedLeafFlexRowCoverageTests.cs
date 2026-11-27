using Gubb.Controls;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class FixedLeafFlexRowCoverageTests
{
    [Test]
    public void Fixed_leaf_toolbar_row_contributes_preferred_width_and_column_gaps()
    {
        var root = new UiRoot();
        UiElement outer = FlexRow(width: 240);
        UiElement toolbar = FlexRow(gap: 9);
        Button first = Leaf("Build", 50);
        Button second = Leaf("Ship", 70);
        toolbar.Add(first);
        toolbar.Add(second);
        UiElement trailing = Block(width: 40);
        outer.Add(toolbar);
        outer.Add(trailing);
        root.Add(outer);

        BlockLayoutResult layout = Calculate(root, 240);
        AssertBounds(layout, toolbar, new LogicalBounds(0, 0, 129, 40));
        AssertBounds(layout, first, new LogicalBounds(0, 0, 50, 24));
        AssertBounds(layout, second, new LogicalBounds(59, 0, 70, 24));
        AssertBounds(layout, trailing, new LogicalBounds(129, 0, 40, 40));
    }

    [Test]
    public void Fixed_leaf_toolbar_row_applies_leaf_maximum_before_preferred_width_sum()
    {
        var root = new UiRoot();
        UiElement outer = FlexRow(width: 240);
        UiElement toolbar = FlexRow(gap: 5);
        Button capped = Leaf("Wide", 80);
        capped.LocalStyle.Set(LayoutProperties.MaxWidth, LayoutLength.Pixels(55));
        Button fixedLeaf = Leaf("Fixed", 30);
        toolbar.Add(capped);
        toolbar.Add(fixedLeaf);
        outer.Add(toolbar);
        root.Add(outer);

        BlockLayoutResult layout = Calculate(root, 240);
        AssertBounds(layout, toolbar, new LogicalBounds(0, 0, 90, 40));
        AssertBounds(layout, capped, new LogicalBounds(0, 0, 55, 24));
        AssertBounds(layout, fixedLeaf, new LogicalBounds(60, 0, 30, 24));
    }

    [Test]
    public void Explicit_zero_row_minimum_allows_fixed_preference_leaves_to_shrink_on_resize()
    {
        var root = new UiRoot();
        UiElement outer = FlexRow(width: 140);
        UiElement toolbar = FlexRow(gap: 4);
        toolbar.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
        Button first = Leaf("Build", 80, shrink: 1);
        Button second = Leaf("Ship", 60, shrink: 1);
        UiElement trailing = Block(width: 60);
        trailing.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        toolbar.Add(first);
        toolbar.Add(second);
        outer.Add(toolbar);
        outer.Add(trailing);
        root.Add(outer);

        BlockLayoutResult layout = Calculate(root, 140);
        LogicalBounds toolbarBounds = Bounds(layout, toolbar);
        LogicalBounds firstBounds = Bounds(layout, first);
        LogicalBounds secondBounds = Bounds(layout, second);
        Assert.That(toolbarBounds.Width, Is.EqualTo(80));
        Assert.That(firstBounds.Width, Is.LessThan(80));
        Assert.That(secondBounds.Width, Is.LessThan(60));
        Assert.That(firstBounds.X, Is.EqualTo(toolbarBounds.X));
        Assert.That(secondBounds.X, Is.EqualTo(firstBounds.Right + 4));
        Assert.That(secondBounds.Right, Is.EqualTo(toolbarBounds.Right));
        AssertBounds(layout, trailing, new LogicalBounds(80, 0, 60, 40));
    }

    [Test]
    public void Fixed_leaf_intrinsic_row_rejects_a_non_control_child()
    {
        var root = new UiRoot();
        UiElement outer = FlexRow(width: 200);
        UiElement toolbar = FlexRow();
        toolbar.Add(Leaf("Run", 50));
        toolbar.Add(Block(width: 20));
        outer.Add(toolbar);
        root.Add(outer);

        FlexRowLayoutException error = Assert.Throws<FlexRowLayoutException>(() => Calculate(root, 200))!;
        Assert.That(error.Message, Does.Contain("A nested flex item requires a definite basis/main size and an explicit numeric main minimum."));
    }

    private static UiElement FlexRow(double width, double gap = 0)
    {
        UiElement row = Block(width: width, height: 40);
        row.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        row.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        row.LocalStyle.Set(LayoutProperties.Wrap, FlexWrap.NoWrap);
        if (gap != 0) row.LocalStyle.Set(LayoutProperties.ColumnGap, gap);
        return row;
    }

    private static UiElement FlexRow(double gap = 0)
    {
        UiElement row = Block();
        row.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        row.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        row.LocalStyle.Set(LayoutProperties.Wrap, FlexWrap.NoWrap);
        if (gap != 0) row.LocalStyle.Set(LayoutProperties.ColumnGap, gap);
        return row;
    }

    private static Button Leaf(string caption, double width, double shrink = 0)
    {
        var button = new Button(caption);
        button.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width));
        button.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Auto);
        button.LocalStyle.Set(LayoutProperties.FlexGrow, 0d);
        button.LocalStyle.Set(LayoutProperties.FlexShrink, shrink);
        button.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        SetZeroEdges(button);
        return button;
    }

    private static UiElement Block(double? width = null, double? height = null)
    {
        var element = new UiElement();
        element.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        if (width.HasValue) element.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width.Value));
        if (height.HasValue) element.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height.Value));
        SetZeroEdges(element);
        return element;
    }

    private static void SetZeroEdges(UiElement element)
    {
        element.LocalStyle.Set(LayoutProperties.PaddingLeft, 0d);
        element.LocalStyle.Set(LayoutProperties.PaddingRight, 0d);
        element.LocalStyle.Set(LayoutProperties.PaddingTop, 0d);
        element.LocalStyle.Set(LayoutProperties.PaddingBottom, 0d);
        element.LocalStyle.Set(LayoutProperties.MarginLeft, 0d);
        element.LocalStyle.Set(LayoutProperties.MarginRight, 0d);
        element.LocalStyle.Set(LayoutProperties.MarginTop, 0d);
        element.LocalStyle.Set(LayoutProperties.MarginBottom, 0d);
        element.LocalStyle.Set(LayoutProperties.BorderLeftWidth, LayoutLength.Pixels(0));
        element.LocalStyle.Set(LayoutProperties.BorderRightWidth, LayoutLength.Pixels(0));
        element.LocalStyle.Set(LayoutProperties.BorderTopWidth, LayoutLength.Pixels(0));
        element.LocalStyle.Set(LayoutProperties.BorderBottomWidth, LayoutLength.Pixels(0));
    }

    private static BlockLayoutResult Calculate(UiRoot root, double width)
    {
        Assert.That(new StyleResolver().Update(root), Is.True);
        return BlockLayout.Calculate(root, new LogicalBounds(0, 0, width, 80), prepareText: null, prepareInline: null,
            measureText: MeasureText);
    }

    private static TextContentMetrics MeasureText(string text, string? fontFamily, double fontSize, bool wrap,
        FontWeight weight = FontWeight.Normal, object? fontFamilyRequestIdentity = null)
    {
        double width = text.Length * fontSize * 0.5;
        return new TextContentMetrics(width, width, fontSize * 1.2);
    }

    private static void AssertBounds(BlockLayoutResult result, UiElement element, LogicalBounds expected)
    {
        Assert.That(result.TryGetBounds(element, out LayoutBox box), Is.True);
        Assert.That(box.BorderBox, Is.EqualTo(expected));
    }

    private static LogicalBounds Bounds(BlockLayoutResult result, UiElement element)
    {
        Assert.That(result.TryGetBounds(element, out LayoutBox box), Is.True);
        return box.BorderBox;
    }
}
