using Gubb.Controls;
using Gubb.Drawing;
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
        root.AddChild(grid);
        grid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Grid);
        grid.LocalStyle.Set(LayoutProperties.GridTemplateColumns, new GridTrackList(GridTrack.Pixels(50), GridTrack.ZeroMinFraction(1), GridTrack.ZeroMinFraction(1)));
        grid.LocalStyle.Set(LayoutProperties.ColumnGap, 10d);
        var a = Block();
        var b = Block();
        var c = Block();
        grid.AddChild(a);
        grid.AddChild(b);
        grid.AddChild(c);

        var result = Layout(root, 200, 100);

        Assert.That(Box(result, a).BorderBox, Is.EqualTo(new LogicalBounds(0, 0, 50, 0)));
        Assert.That(Box(result, b).BorderBox.X, Is.EqualTo(60));
        Assert.That(Box(result, b).BorderBox.Width, Is.EqualTo(65).Within(0.0001));
        Assert.That(Box(result, c).BorderBox.X, Is.EqualTo(135));
        Assert.That(Box(result, c).BorderBox.Width, Is.EqualTo(65).Within(0.0001));
    }

    [Test]
    public void GridMaxContentUsesSingleColumnLabelsAndIgnoresSpanningHeadingAcrossFraction()
    {
        var root = new UiRoot();
        var grid = Block(200);
        grid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Grid);
        grid.LocalStyle.Set(LayoutProperties.GridTemplateColumns,
            new GridTrackList(GridTrack.MaxContent, GridTrack.ZeroMinFraction(1)));
        grid.LocalStyle.Set(LayoutProperties.ColumnGap, 10d);
        grid.LocalStyle.Set(StyleProperties.FontSize, 10d);
        root.AddChild(grid);

        var heading = new Label { Text = "A very long heading must not widen the label track" };
        heading.LocalStyle.Set(LayoutProperties.GridColumnEnd, GridPlacement.Span(2));
        heading.LocalStyle.Set(StyleProperties.FontSize, 10d);
        var label = new Label { Text = "Name" };
        label.LocalStyle.Set(LayoutProperties.GridColumnStart, GridPlacement.Line(1));
        label.LocalStyle.Set(StyleProperties.FontSize, 10d);
        var editor = new TextBox { Text = "Value" };
        editor.LocalStyle.Set(LayoutProperties.GridColumnStart, GridPlacement.Line(2));
        editor.LocalStyle.Set(StyleProperties.FontSize, 10d);
        var longest = new Label { Text = "Longest" };
        longest.LocalStyle.Set(LayoutProperties.GridColumnStart, GridPlacement.Line(1));
        longest.LocalStyle.Set(StyleProperties.FontSize, 10d);
        grid.AddChild(heading);
        grid.AddChild(label);
        grid.AddChild(editor);
        grid.AddChild(longest);

        TextContentMetrics Measure(string text, string? _, double size, bool __,
            FontWeight ___ = default, object? ____ = null, bool _____ = false, TextSpacing spacing = default)
        {
            string[] words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return new TextContentMetrics(words.Length == 0 ? 0 : words.Max(word => word.Length * size),
                text.Length * size, size);
        }

        BlockLayoutResult LayoutMeasured()
        {
            new StyleResolver().Update(root);
            return BlockLayout.Calculate(root, new LogicalBounds(0, 0, 200, 100), null, null, Measure);
        }

        var initial = LayoutMeasured();
        Assert.That(Box(initial, editor).BorderBox.X, Is.EqualTo(80).Within(0.001));
        Assert.That(Box(initial, heading).BorderBox.Width, Is.EqualTo(200).Within(0.001));

        longest.Text = "I";
        var shorterLabel = LayoutMeasured();
        Assert.That(Box(shorterLabel, editor).BorderBox.X, Is.EqualTo(50).Within(0.001));

        longest.Text = "Longest";
        longest.LocalStyle.Set(StyleProperties.FontSize, 16d);
        var largerFont = LayoutMeasured();
        Assert.That(Box(largerFont, editor).BorderBox.X, Is.EqualTo(122).Within(0.001));

        longest.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
        var hiddenLongest = LayoutMeasured();
        Assert.That(Box(hiddenLongest, editor).BorderBox.X, Is.EqualTo(50).Within(0.001));
    }

    [Test]
    public void GridMinContentMaxContentAndAutoTracksUseMinimaAndAvailableSpace()
    {
        var root = new UiRoot();
        var grid = Block(100);
        root.AddChild(grid);
        grid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Grid);
        grid.LocalStyle.Set(LayoutProperties.GridTemplateColumns,
            new GridTrackList(GridTrack.MinContent, GridTrack.MaxContent, GridTrack.Auto));
        grid.LocalStyle.Set(LayoutProperties.ColumnGap, 5d);
        grid.LocalStyle.Set(LayoutProperties.JustifyContent, FlexJustifyContent.FlexStart);
        grid.LocalStyle.Set(StyleProperties.FontSize, 10d);

        var minimum = new Label { Text = "a bbbb" };
        var maximum = new Label { Text = "a bbbb" };
        var automatic = new Label { Text = "a bbbb" };
        minimum.LocalStyle.Set(StyleProperties.FontSize, 10d);
        maximum.LocalStyle.Set(StyleProperties.FontSize, 10d);
        automatic.LocalStyle.Set(StyleProperties.FontSize, 10d);
        grid.AddChild(minimum);
        grid.AddChild(maximum);
        grid.AddChild(automatic);

        TextContentMetrics Measure(string text, string? _, double size, bool __,
            FontWeight ___ = default, object? ____ = null, bool _____ = false, TextSpacing spacing = default)
        {
            string[] words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return new TextContentMetrics(words.Length == 0 ? 0 : words.Max(word => word.Length * size),
                text.Length * size, size);
        }

        BlockLayoutResult LayoutMeasured(double width)
        {
            grid.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width));
            new StyleResolver().Update(root);
            return BlockLayout.Calculate(root, new LogicalBounds(0, 0, width, 100), null, null, Measure);
        }

        var narrow = LayoutMeasured(100);
        Assert.That(Box(narrow, minimum).BorderBox.Width, Is.EqualTo(40).Within(0.001));
        Assert.That(Box(narrow, maximum).BorderBox.X, Is.EqualTo(45).Within(0.001));
        Assert.That(Box(narrow, maximum).BorderBox.Width, Is.EqualTo(60).Within(0.001));
        Assert.That(Box(narrow, automatic).BorderBox.Width, Is.EqualTo(40).Within(0.001));

        var wide = LayoutMeasured(200);
        Assert.That(Box(wide, minimum).BorderBox.Width, Is.EqualTo(40).Within(0.001));
        Assert.That(Box(wide, maximum).BorderBox.Width, Is.EqualTo(60).Within(0.001));
        Assert.That(Box(wide, automatic).BorderBox.Width, Is.EqualTo(60).Within(0.001));
    }

    [Test]
    public void GridNormalStretchesAutoTracksWhileExplicitFlexStartKeepsTheirContentWidth()
    {
        var root = new UiRoot();
        var grid = Block(100);
        root.AddChild(grid);
        grid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Grid);
        grid.LocalStyle.Set(LayoutProperties.GridTemplateColumns, new GridTrackList(GridTrack.Auto));
        grid.LocalStyle.Set(StyleProperties.FontSize, 10d);
        var label = new Label { Text = "abc" };
        label.LocalStyle.Set(StyleProperties.FontSize, 10d);
        grid.AddChild(label);

        TextContentMetrics Measure(string text, string? _, double size, bool __,
            FontWeight ___ = default, object? ____ = null, bool _____ = false, TextSpacing spacing = default) =>
            new(text.Length * size, text.Length * size, size);

        BlockLayoutResult LayoutMeasured()
        {
            new StyleResolver().Update(root);
            return BlockLayout.Calculate(root, new LogicalBounds(0, 0, 100, 100), null, null, Measure);
        }

        Assert.That(Box(LayoutMeasured(), label).BorderBox.Width, Is.EqualTo(100).Within(0.001));

        grid.LocalStyle.Set(LayoutProperties.JustifyContent, FlexJustifyContent.FlexStart);
        Assert.That(Box(LayoutMeasured(), label).BorderBox.Width, Is.EqualTo(30).Within(0.001));
    }

    [TestCase(300, 150, 150)]
    [TestCase(600, 200, 400)]
    public void GridFractionalTracksKeepExplicitMinimumsBeforeDistributingSpace(
        double width, double expectedFirst, double expectedSecond)
    {
        var root = new UiRoot();
        var grid = Block(width);
        root.AddChild(grid);
        grid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Grid);
        grid.LocalStyle.Set(LayoutProperties.GridTemplateColumns,
            new GridTrackList(GridTrack.MinMaxFraction(150, 1), GridTrack.MinMaxFraction(0, 2)));
        var first = Block();
        var second = Block();
        grid.AddChild(first);
        grid.AddChild(second);

        var result = Layout(root, width, 100);

        Assert.That(Box(result, first).BorderBox.Width, Is.EqualTo(expectedFirst).Within(0.001));
        Assert.That(Box(result, second).BorderBox.X, Is.EqualTo(expectedFirst).Within(0.001));
        Assert.That(Box(result, second).BorderBox.Width, Is.EqualTo(expectedSecond).Within(0.001));
    }

    [Test]
    public void GridFractionalMinimumFloorsRemainWhenTheyExceedAvailableWidthAndShrinkAfterResize()
    {
        var root = new UiRoot();
        var grid = Block(250);
        root.AddChild(grid);
        grid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Grid);
        grid.LocalStyle.Set(LayoutProperties.GridTemplateColumns,
            new GridTrackList(GridTrack.MinMaxFraction(150, 1), GridTrack.MinMaxFraction(150, 1)));
        var first = Block();
        var second = Block();
        grid.AddChild(first);
        grid.AddChild(second);

        var overfull = Layout(root, 250, 100);
        Assert.That(Box(overfull, first).BorderBox.Width, Is.EqualTo(150).Within(0.001));
        Assert.That(Box(overfull, second).BorderBox.X, Is.EqualTo(150).Within(0.001));
        Assert.That(Box(overfull, second).BorderBox.Width, Is.EqualTo(150).Within(0.001));

        grid.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(400));
        var resized = Layout(root, 400, 100);
        Assert.That(Box(resized, first).BorderBox.Width, Is.EqualTo(200).Within(0.001));
        Assert.That(Box(resized, second).BorderBox.Width, Is.EqualTo(200).Within(0.001));
    }

    [Test]
    public void GridBareFractionUsesAutomaticMinimumButZeroMinimumAndExplicitZeroDoNot()
    {
        (double firstWidth, double secondX) LayoutWidths(bool zeroMinimum, bool explicitZeroMinimum)
        {
            var root = new UiRoot();
            var grid = Block(100);
            root.AddChild(grid);
            grid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Grid);
            grid.LocalStyle.Set(LayoutProperties.GridTemplateColumns,
                new GridTrackList(zeroMinimum ? GridTrack.ZeroMinFraction(1) : GridTrack.Fraction(1),
                    GridTrack.ZeroMinFraction(1)));
            grid.LocalStyle.Set(LayoutProperties.JustifyContent, FlexJustifyContent.FlexStart);
            var label = new Label { Text = "LongLabel" };
            label.LocalStyle.Set(StyleProperties.FontSize, 10d);
            label.LocalStyle.Set(LayoutProperties.GridColumnStart, GridPlacement.Line(1));
            if (explicitZeroMinimum) label.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
            var second = Block();
            second.LocalStyle.Set(LayoutProperties.GridColumnStart, GridPlacement.Line(2));
            grid.AddChild(label);
            grid.AddChild(second);
            TextContentMetrics Measure(string text, string? _, double size, bool __,
                FontWeight ___ = default, object? ____ = null, bool _____ = false, TextSpacing spacing = default) =>
                new(text.Length * size, text.Length * size, size);

            new StyleResolver().Update(root);
            var result = BlockLayout.Calculate(root, new LogicalBounds(0, 0, 100, 100), null, null, Measure);
            return (Box(result, label).BorderBox.Width, Box(result, second).BorderBox.X);
        }

        var automatic = LayoutWidths(zeroMinimum: false, explicitZeroMinimum: false);
        var zeroMinimum = LayoutWidths(zeroMinimum: true, explicitZeroMinimum: false);
        var explicitZero = LayoutWidths(zeroMinimum: false, explicitZeroMinimum: true);

        Assert.That(automatic.firstWidth, Is.EqualTo(90).Within(0.001));
        Assert.That(automatic.secondX, Is.EqualTo(90).Within(0.001));
        Assert.That(zeroMinimum.firstWidth, Is.EqualTo(50).Within(0.001));
        Assert.That(explicitZero.firstWidth, Is.EqualTo(50).Within(0.001));
    }

    [Test]
    public void Grid_spanning_calculated_minimum_matches_fixed_minimum_for_following_columns()
    {
        double SecondBlockX(LayoutLength minimum)
        {
            var root = new UiRoot();
            var grid = Block(120);
            root.AddChild(grid);
            grid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Grid);
            grid.LocalStyle.Set(LayoutProperties.GridTemplateColumns,
                new GridTrackList(GridTrack.Fraction(1), GridTrack.Fraction(1)));

            var heading = Block();
            heading.LocalStyle.Set(LayoutProperties.GridColumnStart, GridPlacement.Line(1));
            heading.LocalStyle.Set(LayoutProperties.GridColumnEnd, GridPlacement.Span(2));
            heading.LocalStyle.Set(LayoutProperties.MinWidth, minimum);
            heading.LocalStyle.Set(StyleProperties.FontSize, 10d);
            var first = Block();
            first.LocalStyle.Set(LayoutProperties.GridColumnStart, GridPlacement.Line(1));
            var second = Block();
            second.LocalStyle.Set(LayoutProperties.GridColumnStart, GridPlacement.Line(2));
            grid.AddChild(heading);
            grid.AddChild(first);
            grid.AddChild(second);

            BlockLayoutResult result = Layout(root, 120, 100);
            return Box(result, second).BorderBox.X;
        }

        double fixedMinimum = SecondBlockX(LayoutLength.Pixels(140));
        double calculatedMinimum = SecondBlockX(LayoutLength.Calc(pixels: 100, em: 4));

        Assert.That(fixedMinimum, Is.EqualTo(70).Within(0.001));
        Assert.That(calculatedMinimum, Is.EqualTo(fixedMinimum).Within(0.001));
    }

    [Test]
    public void GridAutoTrackHonoursExplicitZeroMinimumWhenAvailableWidthIsBelowPreferredSize()
    {
        var root = new UiRoot();
        var grid = Block(80);
        root.AddChild(grid);
        grid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Grid);
        grid.LocalStyle.Set(LayoutProperties.GridTemplateColumns, new GridTrackList(GridTrack.Auto));
        grid.LocalStyle.Set(LayoutProperties.JustifyContent, FlexJustifyContent.FlexStart);
        var label = new Label { Text = "LongLabel" };
        label.LocalStyle.Set(StyleProperties.FontSize, 10d);
        label.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
        grid.AddChild(label);

        TextContentMetrics Measure(string text, string? _, double size, bool __,
            FontWeight ___ = default, object? ____ = null, bool _____ = false, TextSpacing spacing = default) =>
            new(text.Length * size, text.Length * size, size);

        new StyleResolver().Update(root);
        var result = BlockLayout.Calculate(root, new LogicalBounds(0, 0, 80, 100), null, null, Measure);

        Assert.That(Box(result, label).BorderBox.Width, Is.EqualTo(80).Within(0.001));
    }

    [Test]
    public void GridEqualLengthContentSpansUseTheSameStartingWidthsRegardlessOfOrder()
    {
        var root = new UiRoot();
        var grid = Block(300);
        root.AddChild(grid);
        grid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Grid);
        grid.LocalStyle.Set(LayoutProperties.GridTemplateColumns,
            new GridTrackList(GridTrack.MaxContent, GridTrack.MaxContent, GridTrack.MaxContent));
        grid.LocalStyle.Set(LayoutProperties.JustifyContent, FlexJustifyContent.FlexStart);
        var shorter = new Label { Text = "1234567890" };
        shorter.LocalStyle.Set(StyleProperties.FontSize, 10d);
        shorter.LocalStyle.Set(LayoutProperties.GridColumnStart, GridPlacement.Line(1));
        shorter.LocalStyle.Set(LayoutProperties.GridColumnEnd, GridPlacement.Span(2));
        var longer = new Label { Text = "12345678901234567890" };
        longer.LocalStyle.Set(StyleProperties.FontSize, 10d);
        longer.LocalStyle.Set(LayoutProperties.GridColumnStart, GridPlacement.Line(2));
        longer.LocalStyle.Set(LayoutProperties.GridColumnEnd, GridPlacement.Span(2));
        grid.AddChild(shorter);
        grid.AddChild(longer);

        TextContentMetrics Measure(string text, string? _, double size, bool __,
            FontWeight ___ = default, object? ____ = null, bool _____ = false, TextSpacing spacing = default) =>
            new(text.Length * size, text.Length * size, size);
        BlockLayoutResult LayoutMeasured()
        {
            new StyleResolver().Update(root);
            return BlockLayout.Calculate(root, new LogicalBounds(0, 0, 300, 100), null, null, Measure);
        }

        var firstOrder = LayoutMeasured();
        double shorterSpanWidth = Box(firstOrder, shorter).BorderBox.Width;
        double longerSpanWidth = Box(firstOrder, longer).BorderBox.Width;

        shorter.LocalStyle.Set(LayoutProperties.Order, 1);
        longer.LocalStyle.Set(LayoutProperties.Order, 0);
        var reversed = LayoutMeasured();

        Assert.That(shorterSpanWidth, Is.EqualTo(150).Within(0.001));
        Assert.That(longerSpanWidth, Is.EqualTo(200).Within(0.001));
        Assert.That(Box(reversed, shorter).BorderBox.Width, Is.EqualTo(shorterSpanWidth).Within(0.001));
        Assert.That(Box(reversed, longer).BorderBox.Width, Is.EqualTo(longerSpanWidth).Within(0.001));
    }

    [Test]
    public void GridExplicitLineAndSpanPlaceItemAcrossRequestedTracks()
    {
        var root = new UiRoot();
        var grid = Block(180);
        root.AddChild(grid);
        grid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Grid);
        grid.LocalStyle.Set(LayoutProperties.GridTemplateColumns, new GridTrackList(GridTrack.Pixels(40), GridTrack.Pixels(60), GridTrack.Pixels(80)));
        var item = Block(height: 20);
        item.LocalStyle.Set(LayoutProperties.GridColumnStart, GridPlacement.Line(2));
        item.LocalStyle.Set(LayoutProperties.GridColumnEnd, GridPlacement.Span(2));
        grid.AddChild(item);
        Assert.That(Box(Layout(root, 180, 100), item).BorderBox, Is.EqualTo(new LogicalBounds(40, 0, 140, 20)));
    }

    [Test]
    public void GridAutoPlacementWrapsToNextRowWhenSpanNoLongerFits()
    {
        var root = new UiRoot();
        var grid = Block(100);
        root.AddChild(grid);
        grid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Grid);
        grid.LocalStyle.Set(LayoutProperties.GridTemplateColumns, new GridTrackList(GridTrack.Pixels(40), GridTrack.Pixels(60)));
        grid.LocalStyle.Set(LayoutProperties.RowGap, 5d);
        var first = Block(100, 10);
        var second = Block(height: 20);
        second.LocalStyle.Set(LayoutProperties.GridColumnEnd, GridPlacement.Span(2));
        grid.AddChild(first);
        grid.AddChild(second);
        var result = Layout(root, 100, 100);
        Assert.That(Box(result, first).BorderBox, Is.EqualTo(new LogicalBounds(0, 0, 100, 10)));
        Assert.That(Box(result, second).BorderBox, Is.EqualTo(new LogicalBounds(0, 15, 100, 20)));
    }

    [Test]
    public void GridUsesNaturalRowsInsideAutoHeightColumnAndReflowsOnTrackChanges()
    {
        var root = new UiRoot();
        var column = Block(100);
        column.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        column.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        column.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(80));
        root.AddChild(column);

        var grid = Block();
        grid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Grid);
        grid.LocalStyle.Set(LayoutProperties.GridTemplateColumns,
            new GridTrackList(GridTrack.Pixels(50), GridTrack.Pixels(50)));
        grid.LocalStyle.Set(LayoutProperties.RowGap, 5d);
        var first = Block(height: 20);
        var second = Block(height: 40);
        grid.AddChild(first);
        grid.AddChild(second);
        var following = Block(height: 10);
        column.AddChild(grid);
        column.AddChild(following);

        var twoColumns = Layout(root, 100, 200);
        Assert.That(Box(twoColumns, column).BorderBox.Height, Is.EqualTo(80));
        Assert.That(Box(twoColumns, grid).BorderBox.Height, Is.EqualTo(40));
        Assert.That(Box(twoColumns, first).BorderBox, Is.EqualTo(new LogicalBounds(0, 0, 50, 20)));
        Assert.That(Box(twoColumns, second).BorderBox, Is.EqualTo(new LogicalBounds(50, 0, 50, 40)));
        Assert.That(Box(twoColumns, following).BorderBox.Y, Is.EqualTo(40));

        first.LocalStyle.Set(LayoutProperties.GridColumnEnd, GridPlacement.Span(2));
        grid.LocalStyle.Set(LayoutProperties.GridTemplateColumns, new GridTrackList(GridTrack.Pixels(100)));
        LayoutValidationException spanError = Assert.Throws<LayoutValidationException>(() => Layout(root, 100, 200))!;
        Assert.That(spanError.Message, Does.Contain("property 'grid-column-end'"));
        Assert.That(spanError.Message, Does.Contain("Grid spans cannot exceed the explicit column count."));
        Assert.That(first.LocalStyle.Clear(LayoutProperties.GridColumnEnd), Is.True);

        var oneColumn = Layout(root, 100, 200);
        Assert.That(Box(oneColumn, grid).BorderBox.Height, Is.EqualTo(65));
        Assert.That(Box(oneColumn, second).BorderBox.Y, Is.EqualTo(25));
        Assert.That(Box(oneColumn, following).BorderBox.Y, Is.EqualTo(65));

        grid.LocalStyle.Set(LayoutProperties.GridTemplateColumns,
            new GridTrackList(GridTrack.Pixels(50), GridTrack.Pixels(50)));
        var reflowed = Layout(root, 100, 200);
        Assert.That(Box(reflowed, grid).BorderBox.Height, Is.EqualTo(40));
        Assert.That(Box(reflowed, following).BorderBox.Y, Is.EqualTo(40));

        grid.LocalStyle.Set(LayoutProperties.PaddingTop, 2d);
        grid.LocalStyle.Set(LayoutProperties.PaddingBottom, 3d);
        var padded = Layout(root, 100, 200);
        Assert.That(Box(padded, grid).BorderBox.Height, Is.EqualTo(45));
        Assert.That(Box(padded, first).BorderBox.Y, Is.EqualTo(2));
        Assert.That(Box(padded, following).BorderBox.Y, Is.EqualTo(45));

        column.LocalStyle.Set(LayoutProperties.AlignItems, FlexAlignItems.FlexStart);
        LayoutValidationException widthError = Assert.Throws<LayoutValidationException>(() => Layout(root, 100, 200))!;
        Assert.That(widthError.Message, Does.Contain("needs a stretch or definite numeric width"));
        Assert.That(widthError.Message, Does.Contain("property 'width'"));
        column.LocalStyle.Set(LayoutProperties.AlignItems, FlexAlignItems.Stretch);
        Assert.That(Box(Layout(root, 100, 200), following).BorderBox.Y, Is.EqualTo(45));

        first.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Percentage(50));
        LayoutValidationException percentageError = Assert.Throws<LayoutValidationException>(() => Layout(root, 100, 200))!;
        Assert.That(percentageError.Message, Does.Contain("percentage heights depend on the row being measured"));
        first.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
        Assert.That(Box(Layout(root, 100, 200), following).BorderBox.Y, Is.EqualTo(45));
    }

    [Test]
    public void GridTakesRemainingHeightInDefiniteFlexColumn()
    {
        var root = new UiRoot();
        var column = Block(100, 240);
        column.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        column.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        column.LocalStyle.Set(LayoutProperties.RowGap, 8d);
        root.AddChild(column);

        var grid = Block();
        grid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Grid);
        grid.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(0));
        grid.LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
        grid.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        grid.LocalStyle.Set(LayoutProperties.GridTemplateColumns,
            new GridTrackList(GridTrack.Pixels(50), GridTrack.Pixels(50)));
        var first = Block(height: 120);
        var second = Block(height: 120);
        var third = Block(height: 120);
        grid.AddChild(first);
        grid.AddChild(second);
        grid.AddChild(third);

        var footer = Block(height: 32);
        column.AddChild(grid);
        column.AddChild(footer);

        var result = Layout(root, 100, 240);

        Assert.That(Box(result, grid).BorderBox, Is.EqualTo(new LogicalBounds(0, 0, 100, 200)));
        Assert.That(Box(result, first).BorderBox, Is.EqualTo(new LogicalBounds(0, 0, 50, 120)));
        Assert.That(Box(result, second).BorderBox, Is.EqualTo(new LogicalBounds(50, 0, 50, 120)));
        Assert.That(Box(result, third).BorderBox, Is.EqualTo(new LogicalBounds(0, 120, 50, 120)));
        Assert.That(Box(result, third).BorderBox.Bottom, Is.GreaterThan(Box(result, grid).BorderBox.Bottom));
        Assert.That(Box(result, footer).BorderBox, Is.EqualTo(new LogicalBounds(0, 208, 100, 32)));

        column.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(239));
        var shorter = Layout(root, 100, 239);
        Assert.That(Box(shorter, grid).BorderBox.Height, Is.EqualTo(199));
        Assert.That(Box(shorter, footer).BorderBox.Y, Is.EqualTo(207));

        column.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(241));
        var taller = Layout(root, 100, 241);
        Assert.That(Box(taller, grid).BorderBox.Height, Is.EqualTo(201));
        Assert.That(Box(taller, footer).BorderBox.Y, Is.EqualTo(209));
        Assert.That(Box(taller, third).BorderBox.Bottom, Is.GreaterThan(Box(taller, grid).BorderBox.Bottom));
    }

    [Test]
    public void GridAutoRowsStretchInsideAllocatedFlexColumn()
    {
        var root = new UiRoot();
        var column = Block(100, 240);
        column.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        column.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        column.LocalStyle.Set(LayoutProperties.RowGap, 8d);
        root.AddChild(column);

        var grid = Block();
        grid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Grid);
        grid.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(0));
        grid.LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
        grid.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        grid.LocalStyle.Set(LayoutProperties.GridTemplateColumns,
            new GridTrackList(GridTrack.Pixels(50), GridTrack.Pixels(50)));
        var first = Block();
        var second = Block();
        var halfHeight = Block();
        halfHeight.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Percentage(50));
        first.AddChild(halfHeight);
        grid.AddChild(first);
        grid.AddChild(second);
        var footer = Block(height: 32);
        column.AddChild(grid);
        column.AddChild(footer);

        var result = Layout(root, 100, 240);

        Assert.That(Box(result, grid).BorderBox.Height, Is.EqualTo(200));
        Assert.That(Box(result, first).BorderBox.Height, Is.EqualTo(200));
        Assert.That(Box(result, halfHeight).BorderBox.Height, Is.EqualTo(100));
        Assert.That(Box(result, second).BorderBox.Height, Is.EqualTo(200));
        Assert.That(Box(result, footer).BorderBox.Y, Is.EqualTo(208));
    }

    [Test]
    public void GridAutoAndSpecifiedWidthFlexItemsKeepTheirOwnWrapWidthWhenStretched()
    {
        var root = new UiRoot();
        var grid = Block(100);
        grid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Grid);
        grid.LocalStyle.Set(LayoutProperties.GridTemplateColumns,
            new GridTrackList(GridTrack.Pixels(50), GridTrack.Pixels(50)));
        root.AddChild(grid);

        (UiElement Item, UiElement First, UiElement Second) CreateWrappedItem(double? width, int column)
        {
            var item = Block(width);
            item.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
            item.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
            item.LocalStyle.Set(LayoutProperties.Wrap, FlexWrap.Wrap);
            item.LocalStyle.Set(LayoutProperties.GridColumnStart, GridPlacement.Line(column));
            var first = Block(20, 10);
            var second = Block(20, 10);
            item.AddChild(first);
            item.AddChild(second);
            grid.AddChild(item);
            return (item, first, second);
        }

        var (automatic, autoFirst, autoSecond) = CreateWrappedItem(null, 1);
        var (narrow, narrowFirst, narrowSecond) = CreateWrappedItem(25, 2);
        var result = Layout(root, 100, 100);

        Assert.That(Box(result, automatic).BorderBox.Width, Is.EqualTo(50));
        Assert.That(Box(result, autoSecond).BorderBox.X, Is.EqualTo(20));
        Assert.That(Box(result, autoSecond).BorderBox.Y, Is.EqualTo(0));
        Assert.That(Box(result, narrow).BorderBox.Width, Is.EqualTo(25));
        Assert.That(Box(result, automatic).BorderBox.Height, Is.EqualTo(20));
        Assert.That(Box(result, narrow).BorderBox.Height, Is.EqualTo(20));
        Assert.That(Box(result, narrowSecond).BorderBox.X, Is.EqualTo(50));
        Assert.That(Box(result, narrowSecond).BorderBox.Y, Is.EqualTo(10));
        Assert.That(Box(result, autoFirst).BorderBox.Y, Is.EqualTo(0));
        Assert.That(Box(result, narrowFirst).BorderBox.Y, Is.EqualTo(0));
    }

    [Test]
    public void GridWithNumericWidthAndMinimumRemainsAValidNoWrapFlexRowItem()
    {
        var root = new UiRoot();
        var row = Block(100, 40);
        row.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        row.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        root.AddChild(row);

        var grid = Block(100);
        grid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Grid);
        grid.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
        grid.LocalStyle.Set(LayoutProperties.GridTemplateColumns, new GridTrackList(GridTrack.Pixels(100)));
        grid.AddChild(Block(height: 10));
        row.AddChild(grid);

        Assert.That(Box(Layout(root, 100, 40), grid).BorderBox, Is.EqualTo(new LogicalBounds(0, 0, 100, 40)));

        row.LocalStyle.Set(LayoutProperties.Wrap, FlexWrap.Wrap);
        LayoutValidationException wrappingError = Assert.Throws<LayoutValidationException>(() => Layout(root, 100, 40))!;
        Assert.That(wrappingError.Message, Does.Contain("A wrapping flex row cannot contain a Grid item"));
        Assert.That(wrappingError.Message, Does.Contain("property 'flex-wrap'"));
    }

    [Test]
    public void GridExplicitFirstColumnProgressesPastFlattenedInt32Range()
    {
        const int columns = 100_000, items = 21_477;
        var root = new UiRoot();
        var grid = Block(1);
        root.AddChild(grid);
        grid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Grid);
        grid.LocalStyle.Set(LayoutProperties.GridTemplateColumns, new GridTrackList(Enumerable.Repeat(GridTrack.Pixels(1), columns).ToArray()));
        UiElement? penultimate = null, last = null;
        for (int index = 0; index < items; index++)
        {
            var child = Block(height: 1);
            child.LocalStyle.Set(LayoutProperties.GridColumnStart, GridPlacement.Line(1));
            grid.AddChild(child);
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
        root.AddChild(grid);
        grid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Grid);
        grid.LocalStyle.Set(LayoutProperties.GridTemplateColumns, new GridTrackList(GridTrack.Pixels(1)));
        using var coordinator = new ControlCoordinator(root, static () => { });
        var viewport = new LogicalBounds(0, 0, 10, 10);
        coordinator.Update(viewport);
        Assert.That(root.TryGetLayoutBounds(grid, out var committed), Is.True);

        grid.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(2));
        grid.LocalStyle.Set(LayoutProperties.GridTemplateColumns,
            new GridTrackList(Enumerable.Repeat(GridTrack.Pixels(1), 100_001).ToArray()));

        var error = Assert.Throws<InvalidOperationException>(() => coordinator.Update(viewport));
        Assert.That(error!.Message, Does.Contain("layout resource limits"));
        Assert.That(root.TryGetLayoutBounds(grid, out var after), Is.True);
        Assert.That(after, Is.EqualTo(committed));

        grid.LocalStyle.Set(LayoutProperties.GridTemplateColumns, new GridTrackList(GridTrack.Pixels(1)));
        coordinator.Update(viewport);
        Assert.That(root.TryGetLayoutBounds(grid, out var recovered), Is.True);
        Assert.That(recovered.BorderBox.Width, Is.EqualTo(2));
    }

    [Test]
    public void FlexRepeatedFreezingWorkLimitPreservesPreviouslyPublishedGeometry()
    {
        const int groups = 10, childrenPerGroup = 2_400, totalChildren = groups * childrenPerGroup;
        const double initialWidth = 30, grownWidth = 3 * totalChildren;
        var caps = new double[groups];
        caps[0] = 1;
        double frozenCapSum = caps[0], previousMean = 3;
        for (int group = 1; group < groups - 1; group++)
        {
            double nextMean = (initialWidth - frozenCapSum) / (groups - group);
            caps[group] = (previousMean + nextMean) / 2;
            frozenCapSum += caps[group];
            previousMean = nextMean;
        }

        var root = new UiRoot();
        var row = new UiElement();
        row.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        row.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        row.LocalStyle.Set(LayoutProperties.Wrap, FlexWrap.NoWrap);
        row.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(initialWidth));
        row.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(1));
        root.AddChild(row);

        var firstByGroup = new UiElement[groups];
        var lastByGroup = new UiElement[groups];
        for (int group = 0; group < groups; group++)
        {
            UiElement item = FlexItem(group);
            row.AddChild(item);
            firstByGroup[group] = lastByGroup[group] = item;
        }

        using var coordinator = new ControlCoordinator(root, static () => { });
        LogicalBounds viewport = new(0, 0, initialWidth, 4);
        coordinator.Update(viewport);
        Assert.That(root.TryGetLayoutBounds(row, out LayoutBox committedRow), Is.True);
        Assert.That(root.TryGetLayoutBounds(firstByGroup[0], out LayoutBox firstGroup), Is.True);
        Assert.That(root.TryGetLayoutBounds(lastByGroup[^1], out LayoutBox lastGroup), Is.True);
        Assert.That(firstGroup.BorderBox.Width, Is.EqualTo(caps[0]).Within(0.000001));
        Assert.That(lastGroup.BorderBox.Width, Is.EqualTo(initialWidth - frozenCapSum).Within(0.000001));
        Assert.That(lastGroup.BorderBox.Width, Is.GreaterThan(3));
        UiElement originalPublishedLast = lastByGroup[^1];

        for (int group = 0; group < groups; group++)
        {
            for (int index = 1; index < childrenPerGroup; index++)
            {
                UiElement item = FlexItem(group);
                row.AddChild(item);
                lastByGroup[group] = item;
            }
        }
        UiElement appendedLast = lastByGroup[^1];
        Assert.That(row.InternalChildren.Count, Is.EqualTo(totalChildren));
        row.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(grownWidth));

        var error = Assert.Throws<InvalidOperationException>(() => coordinator.Update(new LogicalBounds(0, 0, grownWidth, 4)));
        Assert.That(error!.Message, Is.EqualTo("The UI tree exceeds the layout resource limits."));
        Assert.That(root.TryGetLayoutBounds(row, out LayoutBox retainedRow), Is.True);
        Assert.That(retainedRow, Is.EqualTo(committedRow));
        Assert.That(root.TryGetLayoutBounds(firstByGroup[0], out LayoutBox retainedFirst), Is.True);
        Assert.That(retainedFirst, Is.EqualTo(firstGroup));
        Assert.That(root.TryGetLayoutBounds(originalPublishedLast, out LayoutBox retainedLast), Is.True);
        Assert.That(retainedLast, Is.EqualTo(lastGroup));
        Assert.That(root.TryGetLayoutBounds(appendedLast, out _), Is.False,
            "A newly appended child is not part of the previous committed layout after candidate refusal.");

        UiElement FlexItem(int group)
        {
            var item = new UiElement();
            item.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            item.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(0));
            item.LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
            item.LocalStyle.Set(LayoutProperties.FlexShrink, 1d);
            item.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
            item.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(1));
            if (group < groups - 1)
                item.LocalStyle.Set(LayoutProperties.MaxWidth, LayoutLength.Pixels(caps[group]));
            return item;
        }
    }

    [Test]
    public void GridRejectsInlineDirectChildWithDocumentedShapeError()
    {
        var root = new UiRoot();
        var grid = Block(100);
        root.AddChild(grid);
        grid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Grid);
        grid.LocalStyle.Set(LayoutProperties.GridTemplateColumns, new GridTrackList(GridTrack.Pixels(100)));
        var inline = new UiElement();
        inline.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Inline);
        grid.AddChild(inline);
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
        root.AddChild(table);
        var first = Row(Cell(LayoutLength.Pixels(70), 10), Cell(LayoutLength.Auto, 10));
        var laterFirst = Cell(LayoutLength.Pixels(120), 10);
        var laterSecond = Cell(LayoutLength.Auto, 10);
        var later = Row(laterFirst, laterSecond);
        table.AddChild(first);
        table.AddChild(later);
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
        root.AddChild(table);
        var spanning = Cell(LayoutLength.Pixels(100), 10);
        spanning.TableColumnSpan = 2;
        var third = Cell(LayoutLength.Auto, 10);
        table.AddChild(Row(spanning, third));
        var result = Layout(root, 200, 100);
        Assert.That(Box(result, spanning).BorderBox, Is.EqualTo(new LogicalBounds(4, 2, 100, 10)));
        Assert.That(Box(result, third).BorderBox.X, Is.EqualTo(108).Within(0.0001));
    }

    [Test]
    public void FixedTableGroupedRowspanClampsAtGroupBoundary()
    {
        var root = new UiRoot();
        var table = Table(120);
        root.AddChild(table);
        var first = Cell(LayoutLength.Auto, 10);
        first.TableRowSpan = 5;
        var group = new UiElement();
        group.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.TableRowGroup);
        group.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        group.AddChild(Row(first, Cell(LayoutLength.Auto, 10)));
        var freeTrackCell = Cell(LayoutLength.Auto, 10);
        group.AddChild(Row(freeTrackCell));
        table.LocalStyle.Set(LayoutProperties.BorderSpacing, new TableBorderSpacing(2, 2));
        table.AddChild(group);
        var nextGroup = new UiElement();
        nextGroup.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.TableRowGroup);
        nextGroup.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        nextGroup.AddChild(Row(Cell(LayoutLength.Auto, 10), Cell(LayoutLength.Auto, 10)));
        table.AddChild(nextGroup);
        var result = Layout(root, 120, 100);
        Assert.That(Box(result, first).BorderBox.Height, Is.EqualTo(22));
        Assert.That(Box(result, freeTrackCell).BorderBox.X, Is.EqualTo(61));
    }

    [Test]
    public void FixedTableRejectsColumnHintsThatOvercommitContentWidth()
    {
        var root = new UiRoot();
        var table = Table(100);
        root.AddChild(table);
        table.AddChild(Row(Cell(LayoutLength.Pixels(60), 5), Cell(LayoutLength.Pixels(50), 5)));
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
        table.AddChild(row);
        root.AddChild(table);
        Assert.That(Box(Layout(root, 200, 100), flexibleCell).BorderBox.Width, Is.EqualTo(144));
        Assert.That(Box(Layout(root, 240, 100), flexibleCell).BorderBox.Width, Is.EqualTo(184));
    }

    [Test]
    public void RelativeOffsetChangesPublishedPositionWithoutChangingFlowSlot()
    {
        var root = new UiRoot();
        var parent = Block(100);
        root.AddChild(parent);
        var moved = Block(20, 10);
        moved.LocalStyle.Set(LayoutProperties.Position, PositionMode.Relative);
        moved.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(7));
        var following = Block(20, 5);
        parent.AddChild(moved);
        parent.AddChild(following);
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
        root.AddChild(parent);
        var flow = Block(10, 12);
        var absolute = Block(20, 8);
        absolute.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
        absolute.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(10));
        absolute.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(6));
        parent.AddChild(flow);
        parent.AddChild(absolute);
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
        root.AddChild(viewport);
        var content = Block();
        var tallContent = Block(80, 100);
        content.AddChild(tallContent);
        viewport.AddChild(content);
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

    [Test]
    public void GridAutoFillChangesColumnCountAtTheMinimumWidthThreshold()
    {
        var root = new UiRoot();
        var grid = Block(323);
        root.AddChild(grid);
        grid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Grid);
        grid.LocalStyle.Set(LayoutProperties.GridTemplateColumns, GridTrackList.AutoFill(100, 1));
        grid.LocalStyle.Set(LayoutProperties.ColumnGap, 12d);
        var cards = new[] { Block(height: 10), Block(height: 10), Block(height: 10) };
        foreach (var card in cards) grid.AddChild(card);

        var twoColumns = Layout(root, 500, 100);
        Assert.That(Box(twoColumns, cards[0]).BorderBox, Is.EqualTo(new LogicalBounds(0, 0, 155.5, 10)));
        Assert.That(Box(twoColumns, cards[1]).BorderBox, Is.EqualTo(new LogicalBounds(167.5, 0, 155.5, 10)));
        Assert.That(Box(twoColumns, cards[2]).BorderBox.Y, Is.EqualTo(10));

        grid.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(324));
        var threeColumns = Layout(root, 500, 100);
        Assert.That(Box(threeColumns, cards[0]).BorderBox.Width, Is.EqualTo(100));
        Assert.That(Box(threeColumns, cards[1]).BorderBox.X, Is.EqualTo(112));
        Assert.That(Box(threeColumns, cards[2]).BorderBox.X, Is.EqualTo(224));

        grid.RemoveChild(cards[2]);
        var retainedEmptyColumn = Layout(root, 500, 100);
        Assert.That(Box(retainedEmptyColumn, cards[0]).BorderBox.Width, Is.EqualTo(100));
        Assert.That(Box(retainedEmptyColumn, cards[1]).BorderBox.Width, Is.EqualTo(100));
    }

    [Test]
    public void GridAutoFitCollapsesEmptyColumnsAndKeepsOccupiedColumnsAtTheirTrackWidth()
    {
        var root = new UiRoot();
        var grid = Block(324);
        root.AddChild(grid);
        grid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Grid);
        grid.LocalStyle.Set(LayoutProperties.GridTemplateColumns, GridTrackList.AutoFit(100, 1));
        grid.LocalStyle.Set(LayoutProperties.ColumnGap, 12d);
        var cards = new[] { Block(height: 10), Block(height: 10) };
        foreach (var card in cards) grid.AddChild(card);

        var twoCards = Layout(root, 500, 100);
        Assert.That(Box(twoCards, cards[0]).BorderBox.Width, Is.EqualTo(156));
        Assert.That(Box(twoCards, cards[1]).BorderBox, Is.EqualTo(new LogicalBounds(168, 0, 156, 10)));

        var third = Block(height: 10);
        var fourth = Block(height: 10);
        grid.AddChild(third);
        grid.AddChild(fourth);
        var fourCards = Layout(root, 500, 100);
        Assert.That(Box(fourCards, cards[0]).BorderBox.Width, Is.EqualTo(100));
        Assert.That(Box(fourCards, cards[1]).BorderBox.X, Is.EqualTo(112));
        Assert.That(Box(fourCards, third).BorderBox.X, Is.EqualTo(224));
        Assert.That(Box(fourCards, fourth).BorderBox, Is.EqualTo(new LogicalBounds(0, 10, 100, 10)));

        var oneCardRoot = new UiRoot();
        var oneCardGrid = Block(324);
        oneCardGrid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Grid);
        oneCardGrid.LocalStyle.Set(LayoutProperties.GridTemplateColumns, GridTrackList.AutoFit(100, 1));
        oneCardGrid.LocalStyle.Set(LayoutProperties.ColumnGap, 12d);
        var oneCard = Block(height: 10);
        oneCardGrid.AddChild(oneCard);
        oneCardRoot.AddChild(oneCardGrid);
        Assert.That(Box(Layout(oneCardRoot, 500, 100), oneCard).BorderBox.Width, Is.EqualTo(324));

        var explicitRoot = new UiRoot();
        var explicitGrid = Block(324);
        explicitGrid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Grid);
        explicitGrid.LocalStyle.Set(LayoutProperties.GridTemplateColumns, GridTrackList.AutoFit(100, 1));
        explicitGrid.LocalStyle.Set(LayoutProperties.ColumnGap, 12d);
        var firstLine = Block(height: 10);
        var thirdLine = Block(height: 10);
        firstLine.LocalStyle.Set(LayoutProperties.GridColumnStart, GridPlacement.Line(1));
        firstLine.LocalStyle.Set(LayoutProperties.GridColumnEnd, GridPlacement.Span(2));
        thirdLine.LocalStyle.Set(LayoutProperties.GridColumnStart, GridPlacement.Line(3));
        explicitGrid.AddChild(firstLine);
        explicitGrid.AddChild(thirdLine);
        explicitRoot.AddChild(explicitGrid);
        var explicitLines = Layout(explicitRoot, 500, 100);
        Assert.That(Box(explicitLines, firstLine).BorderBox.Width, Is.EqualTo(212));
        Assert.That(Box(explicitLines, thirdLine).BorderBox, Is.EqualTo(new LogicalBounds(224, 0, 100, 10)));

        firstLine.LocalStyle.Set(LayoutProperties.GridColumnEnd, GridPlacement.Auto);
        var collapsedInterior = Layout(explicitRoot, 500, 100);
        Assert.That(Box(collapsedInterior, firstLine).BorderBox.Width, Is.EqualTo(156));
        Assert.That(Box(collapsedInterior, thirdLine).BorderBox, Is.EqualTo(new LogicalBounds(168, 0, 156, 10)));
    }

    [Test]
    public void GridAutoFillOverColumnLimitIsRefusedBeforeTrackAllocation()
    {
        var root = new UiRoot();
        var grid = Block(500);
        root.AddChild(grid);
        grid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Grid);
        grid.LocalStyle.Set(LayoutProperties.GridTemplateColumns, GridTrackList.AutoFill(0.001, 1));

        var error = Assert.Throws<InvalidOperationException>(() => Layout(root, 500, 100));

        Assert.That(error!.Message, Does.Contain("layout resource limits"));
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
        foreach (var cell in cells) row.AddChild(cell);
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
        root.AddChild(table);
        var cells = hints.Select(hint => Cell(hint, 10)).ToArray();
        table.AddChild(Row(cells));
        return (root, table, cells);
    }
}
