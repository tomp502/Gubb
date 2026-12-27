using Gubb.Controls;
using Gubb.Drawing;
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
        toolbar.AddChild(first);
        toolbar.AddChild(second);
        UiElement trailing = Block(width: 40);
        outer.AddChild(toolbar);
        outer.AddChild(trailing);
        root.AddChild(outer);

        BlockLayoutResult layout = Calculate(root, 240);
        AssertBounds(layout, toolbar, new LogicalBounds(0, 0, 129, 40));
        AssertBounds(layout, first, new LogicalBounds(0, 0, 50, 24));
        AssertBounds(layout, second, new LogicalBounds(59, 0, 70, 24));
        AssertBounds(layout, trailing, new LogicalBounds(129, 0, 40, 40));
    }

    [Test]
    public void Wrapping_parent_uses_measured_group_widths_and_keeps_overwide_group_together()
    {
        var root = new UiRoot();
        var column = Block(width: 500);
        column.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        column.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        root.AddChild(column);

        UiElement list = FlexRow(gap: 8);
        list.LocalStyle.Set(LayoutProperties.RowGap, 6d);
        UiElement firstGroup = CaptionActionGroup("A");
        UiElement secondGroup = CaptionActionGroup("A longer label");
        UiElement overwideGroup = CaptionActionGroup("This caption is wider than the complete first row");
        column.AddChild(list);
        list.AddChild(firstGroup);
        list.AddChild(secondGroup);
        list.AddChild(overwideGroup);
        UiElement following = Block(height: 10);
        column.AddChild(following);

        BlockLayoutResult measured = Calculate(root, 500);
        double firstWidth = Bounds(measured, firstGroup).Width;
        double secondWidth = Bounds(measured, secondGroup).Width;
        double exactPairWidth = firstWidth + 8 + secondWidth;
        double firstLineHeight = Math.Max(Bounds(measured, firstGroup).Height, Bounds(measured, secondGroup).Height);
        Assert.That(firstWidth, Is.Not.EqualTo(secondWidth));
        AssertGroupUsesMeasuredChildWidths(measured, firstGroup);
        AssertGroupUsesMeasuredChildWidths(measured, secondGroup);
        Assert.That(Bounds(measured, overwideGroup).Width, Is.GreaterThan(exactPairWidth));

        list.LocalStyle.Set(LayoutProperties.Wrap, FlexWrap.Wrap);
        column.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(exactPairWidth));
        BlockLayoutResult exact = Calculate(root, 500);
        Assert.That(Bounds(exact, firstGroup).Y, Is.Zero);
        Assert.That(Bounds(exact, secondGroup).Y, Is.Zero);
        Assert.That(Bounds(exact, overwideGroup).Y, Is.EqualTo(firstLineHeight + 6));
        Assert.That(Bounds(exact, overwideGroup).Width, Is.GreaterThan(exactPairWidth));
        Assert.That(Bounds(exact, following).Y, Is.EqualTo(Bounds(exact, overwideGroup).Bottom));
        AssertGroupCaptionsStayWithActions(exact, firstGroup);
        AssertGroupCaptionsStayWithActions(exact, secondGroup);
        AssertGroupCaptionsStayWithActions(exact, overwideGroup);

        list.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.RowReverse);
        BlockLayoutResult reversed = Calculate(root, 500);
        Assert.That(Bounds(reversed, firstGroup).X, Is.EqualTo(secondWidth + 8));
        Assert.That(Bounds(reversed, secondGroup).X, Is.Zero);
        Assert.That(list.Children[0], Is.SameAs(firstGroup));
        Assert.That(list.Children[1], Is.SameAs(secondGroup));
        list.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);

        column.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(exactPairWidth - 1));
        BlockLayoutResult narrower = Calculate(root, 500);
        Assert.That(Bounds(narrower, firstGroup).Y, Is.Zero);
        Assert.That(Bounds(narrower, secondGroup).Y, Is.GreaterThan(Bounds(narrower, firstGroup).Y));
        Assert.That(Bounds(narrower, overwideGroup).Y, Is.GreaterThan(Bounds(narrower, secondGroup).Y));
        Assert.That(Bounds(narrower, following).Y, Is.EqualTo(Bounds(narrower, overwideGroup).Bottom));

        column.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(exactPairWidth));
        BlockLayoutResult wideAgain = Calculate(root, 500);
        Assert.That(Bounds(wideAgain, firstGroup).Y, Is.Zero);
        Assert.That(Bounds(wideAgain, secondGroup).Y, Is.Zero);
        Assert.That(Bounds(wideAgain, following).Y, Is.EqualTo(Bounds(wideAgain, overwideGroup).Bottom));

        overwideGroup.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
        BlockLayoutResult afterRemoval = Calculate(root, 500);
        Assert.That(Bounds(afterRemoval, firstGroup).Y, Is.Zero);
        Assert.That(Bounds(afterRemoval, secondGroup).Y, Is.Zero);
        Assert.That(Bounds(afterRemoval, following).Y, Is.EqualTo(firstLineHeight));
    }

    [Test]
    public void Rounded_fixed_leaf_row_keeps_its_automatic_minimum()
    {
        static (BlockLayoutResult Layout, UiElement Toolbar, Button Primary, Button Arrow, UiElement Following) Build(double radius)
        {
            var root = new UiRoot();
            UiElement outer = FlexRow(width: 240);
            UiElement toolbar = FlexRow(gap: 1);
            toolbar.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(164));
            toolbar.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
            toolbar.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(36));
            toolbar.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
            toolbar.LocalStyle.Set(StyleProperties.BorderRadius, radius);
            toolbar.LocalStyle.Set(LayoutProperties.BorderLeftWidth, LayoutLength.Pixels(1));
            toolbar.LocalStyle.Set(LayoutProperties.BorderRightWidth, LayoutLength.Pixels(1));
            toolbar.LocalStyle.Set(LayoutProperties.BorderTopWidth, LayoutLength.Pixels(1));
            toolbar.LocalStyle.Set(LayoutProperties.BorderBottomWidth, LayoutLength.Pixels(1));
            toolbar.LocalStyle.Set(LayoutProperties.BorderLeftStyle, LayoutBorderStyle.Solid);
            toolbar.LocalStyle.Set(LayoutProperties.BorderRightStyle, LayoutBorderStyle.Solid);
            toolbar.LocalStyle.Set(LayoutProperties.BorderTopStyle, LayoutBorderStyle.Solid);
            toolbar.LocalStyle.Set(LayoutProperties.BorderBottomStyle, LayoutBorderStyle.Solid);
            Button primary = Leaf("Save", 1);
            primary.LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
            primary.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
            Button arrow = Leaf("⋯", 38);
            arrow.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
            UiElement following = Block(width: 40);
            toolbar.AddChild(primary);
            toolbar.AddChild(arrow);
            outer.AddChild(toolbar);
            outer.AddChild(following);
            root.AddChild(outer);

            return (Calculate(root, 240), toolbar, primary, arrow, following);
        }

        var square = Build(0);
        AssertBounds(square.Layout, square.Toolbar, new LogicalBounds(0, 0, 164, 36));
        AssertBounds(square.Layout, square.Primary, new LogicalBounds(1, 1, 123, 24));
        AssertBounds(square.Layout, square.Arrow, new LogicalBounds(125, 1, 38, 24));
        AssertBounds(square.Layout, square.Following, new LogicalBounds(164, 0, 40, 40));

        var rounded = Build(4);
        AssertBounds(rounded.Layout, rounded.Toolbar, new LogicalBounds(0, 0, 164, 36));
        AssertBounds(rounded.Layout, rounded.Primary, new LogicalBounds(1, 1, 123, 24));
        AssertBounds(rounded.Layout, rounded.Arrow, new LogicalBounds(125, 1, 38, 24));
        AssertBounds(rounded.Layout, rounded.Following, new LogicalBounds(164, 0, 40, 40));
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
        toolbar.AddChild(capped);
        toolbar.AddChild(fixedLeaf);
        outer.AddChild(toolbar);
        root.AddChild(outer);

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
        toolbar.LocalStyle.Set(StyleProperties.BorderRadius, 4d);
        Button first = Leaf("Build", 80, shrink: 1);
        Button second = Leaf("Ship", 60, shrink: 1);
        UiElement trailing = Block(width: 60);
        trailing.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        toolbar.AddChild(first);
        toolbar.AddChild(second);
        outer.AddChild(toolbar);
        outer.AddChild(trailing);
        root.AddChild(outer);

        BlockLayoutResult automaticMinimumLayout = Calculate(root, 140);
        AssertBounds(automaticMinimumLayout, toolbar, new LogicalBounds(0, 0, 144, 40));
        AssertBounds(automaticMinimumLayout, first, new LogicalBounds(0, 0, 80, 24));
        AssertBounds(automaticMinimumLayout, second, new LogicalBounds(84, 0, 60, 24));
        AssertBounds(automaticMinimumLayout, trailing, new LogicalBounds(144, 0, 60, 40));

        toolbar.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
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
    public void Fixed_leaf_intrinsic_row_admits_a_non_control_child()
    {
        var root = new UiRoot();
        UiElement outer = FlexRow(width: 200);
        UiElement toolbar = FlexRow();
        Button button = Leaf("Run", 50);
        UiElement block = Block(width: 20);
        toolbar.AddChild(button);
        toolbar.AddChild(block);
        outer.AddChild(toolbar);
        root.AddChild(outer);

        BlockLayoutResult layout = Calculate(root, 200);
        AssertBounds(layout, toolbar, new LogicalBounds(0, 0, 70, 40));
        AssertBounds(layout, button, new LogicalBounds(0, 0, 50, 24));
        AssertBounds(layout, block, new LogicalBounds(50, 0, 20, 40));
        Assert.That(Bounds(layout, button).Right, Is.EqualTo(Bounds(layout, block).X));
    }

    [Test]
    public void Nonempty_auto_width_growing_leaf_contributes_its_intrinsic_caption_width()
    {
        var root = new UiRoot();
        UiElement outer = FlexRow(width: 200);
        UiElement toolbar = FlexRow();
        var button = new Button("Run");
        button.LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
        button.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(0));
        button.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
        button.LocalStyle.Set(StyleProperties.FontSize, 20d);
        button.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        SetZeroEdges(button);
        toolbar.AddChild(button);
        outer.AddChild(toolbar);
        root.AddChild(outer);

        BlockLayoutResult layout = Calculate(root, 200);

        // The fixture measurer returns three characters × 20px × 0.5 = 30px.
        AssertBounds(layout, toolbar, new LogicalBounds(0, 0, 30, 40));
        AssertBounds(layout, button, new LogicalBounds(0, 0, 30, 24));
    }

    [Test]
    public void Nonshrinking_growing_leaf_contributes_its_definite_basis_to_its_toolbar()
    {
        var root = new UiRoot();
        UiElement outer = FlexRow(width: 200);
        UiElement toolbar = FlexRow();
        Button button = GrowingBasisLeaf("Run", basis: 100);
        UiElement trailing = Block(width: 50);
        toolbar.AddChild(button);
        outer.AddChild(toolbar);
        outer.AddChild(trailing);
        root.AddChild(outer);

        BlockLayoutResult layout = Calculate(root, 200);

        // The fixture measurer returns three characters × 20px × 0.5 = 30px.
        AssertBounds(layout, toolbar, new LogicalBounds(0, 0, 100, 40));
        AssertBounds(layout, button, new LogicalBounds(0, 0, 100, 24));
        AssertBounds(layout, trailing, new LogicalBounds(100, 0, 50, 40));
    }

    [Test]
    public void Nonshrinking_growing_leaf_caps_its_definite_basis_before_toolbar_contribution()
    {
        var root = new UiRoot();
        UiElement outer = FlexRow(width: 200);
        UiElement toolbar = FlexRow();
        Button button = GrowingBasisLeaf("Run", basis: 100, maximum: 80);
        UiElement trailing = Block(width: 50);
        toolbar.AddChild(button);
        outer.AddChild(toolbar);
        outer.AddChild(trailing);
        root.AddChild(outer);

        BlockLayoutResult layout = Calculate(root, 200);

        AssertBounds(layout, toolbar, new LogicalBounds(0, 0, 80, 40));
        AssertBounds(layout, button, new LogicalBounds(0, 0, 80, 24));
        AssertBounds(layout, trailing, new LogicalBounds(80, 0, 50, 40));
    }

    [Test]
    public void Auto_width_toolbar_includes_aspect_ratio_child_before_following_sibling()
    {
        var root = new UiRoot();
        UiElement outer = FlexRow(width: 200);
        UiElement toolbar = FlexRow();
        UiElement ratioChild = Block(height: 30);
        ratioChild.LocalStyle.Set(LayoutProperties.AspectRatio, 2d);
        ratioChild.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Auto);
        ratioChild.LocalStyle.Set(LayoutProperties.FlexGrow, 0d);
        ratioChild.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        var caption = new Label { Text = "Text" };
        caption.LocalStyle.Set(StyleProperties.FontSize, 20d);
        UiElement following = Block(width: 40);
        toolbar.AddChild(ratioChild);
        toolbar.AddChild(caption);
        outer.AddChild(toolbar);
        outer.AddChild(following);
        root.AddChild(outer);

        BlockLayoutResult layout = Calculate(root, 200);

        AssertBounds(layout, ratioChild, new LogicalBounds(0, 0, 60, 30));
        Assert.That(Bounds(layout, toolbar).Width, Is.EqualTo(100));
        Assert.That(Bounds(layout, caption).X, Is.EqualTo(60));
        Assert.That(Bounds(layout, following).X, Is.EqualTo(100));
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

    private static Button GrowingBasisLeaf(string caption, double basis, double? maximum = null)
    {
        var button = new Button(caption);
        button.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(basis));
        button.LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
        button.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        button.LocalStyle.Set(StyleProperties.FontSize, 20d);
        button.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        if (maximum.HasValue) button.LocalStyle.Set(LayoutProperties.MaxWidth, LayoutLength.Pixels(maximum.Value));
        SetZeroEdges(button);
        return button;
    }

    private static UiElement CaptionActionGroup(string caption)
    {
        UiElement group = FlexRow(gap: 4);
        group.AddChild(new Label { Text = caption });
        group.AddChild(new Button("Remove"));
        return group;
    }

    private static void AssertGroupCaptionsStayWithActions(BlockLayoutResult layout, UiElement group)
    {
        UiElement caption = (UiElement)group.Children[0];
        UiElement action = (UiElement)group.Children[1];
        LogicalBounds groupBounds = Bounds(layout, group);
        LogicalBounds captionBounds = Bounds(layout, caption);
        LogicalBounds actionBounds = Bounds(layout, action);
        Assert.That(captionBounds.Right, Is.LessThanOrEqualTo(actionBounds.X));
        Assert.That(captionBounds.X, Is.GreaterThanOrEqualTo(groupBounds.X));
        Assert.That(actionBounds.Right, Is.LessThanOrEqualTo(groupBounds.Right));
    }

    private static void AssertGroupUsesMeasuredChildWidths(BlockLayoutResult layout, UiElement group)
    {
        UiElement caption = (UiElement)group.Children[0];
        UiElement action = (UiElement)group.Children[1];
        Assert.That(Bounds(layout, group).Width,
            Is.EqualTo(Bounds(layout, caption).Width + 4 + Bounds(layout, action).Width));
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
        FontWeight weight = default, object? fontFamilyRequestIdentity = null, bool includeBaseline = false, TextSpacing spacing = default)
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
