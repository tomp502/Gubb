using Gubb.Assets;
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
    public void Root_shape_clipping_is_rejected_by_layout_diagnostics()
    {
        var root = new UiRoot();
        root.LocalStyle.Set(StyleProperties.ClipPath, ClipShape.ParseCss(
            "shape(from 0% 0%, line to 100% 0%, line to 100% 100%, close)"));

        LayoutValidationException error = Assert.Throws<LayoutValidationException>(() => Layout(root, 100))!;

        Assert.That(error.Message, Does.Contain("property 'clip-path'"));
        Assert.That(error.Message, Does.Contain("The UI root does not support shape clipping."));
    }

    [Test]
    public void Calculated_width_uses_the_current_parent_width_without_relayouting_the_viewport()
    {
        var root = new UiRoot();
        UiElement parent = Block(600, 100);
        UiElement calculated = Block();
        calculated.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Calc(pixels: -48, percentage: 100));
        calculated.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
        calculated.LocalStyle.Set(LayoutProperties.PaddingLeft, 10d);
        calculated.LocalStyle.Set(LayoutProperties.PaddingRight, 10d);
        parent.AddChild(calculated);
        root.AddChild(parent);

        BlockLayoutResult first = Layout(root, 2200, 200);
        Assert.That(Box(first, calculated).BorderBox.Width, Is.EqualTo(552));

        parent.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(1000));
        BlockLayoutResult second = Layout(root, 2200, 200);
        Assert.That(Box(second, calculated).BorderBox.Width, Is.EqualTo(952));

        parent.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(2000));
        BlockLayoutResult third = Layout(root, 2200, 200);
        Assert.That(Box(third, calculated).BorderBox.Width, Is.EqualTo(1952));
    }

    [Test]
    public void Calculated_clamp_uses_its_parent_width_below_inside_and_above_the_limits()
    {
        var root = new UiRoot();
        UiElement parent = Block(600, 100);
        UiElement sidebar = Block();
        sidebar.LocalStyle.Set(LayoutProperties.Width,
            LayoutLength.Clamp(LayoutLength.Pixels(240), LayoutLength.Percentage(30), LayoutLength.Pixels(480)));
        parent.AddChild(sidebar);
        root.AddChild(parent);

        Assert.That(Box(Layout(root, 2200, 200), sidebar).BorderBox.Width, Is.EqualTo(240));
        parent.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(1000));
        Assert.That(Box(Layout(root, 2200, 200), sidebar).BorderBox.Width, Is.EqualTo(300));
        parent.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(2000));
        Assert.That(Box(Layout(root, 2200, 200), sidebar).BorderBox.Width, Is.EqualTo(480));
    }

    [Test]
    public void Percentage_calculations_need_a_width_for_intrinsic_rows_but_use_allocated_rows()
    {
        var allocatedRoot = new UiRoot();
        UiElement allocatedRow = Flex(100, 40);
        allocatedRow.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        UiElement allocatedChild = Block(height: 20);
        allocatedChild.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Calc(pixels: 20, percentage: 50));
        allocatedRow.AddChild(allocatedChild);
        allocatedRoot.AddChild(allocatedRow);

        BlockLayoutResult allocated = Layout(allocatedRoot, 100);
        Assert.That(Box(allocated, allocatedChild).BorderBox.Width, Is.EqualTo(70));

        var intrinsicRoot = new UiRoot();
        UiElement outerColumn = Flex(240);
        outerColumn.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        outerColumn.LocalStyle.Set(LayoutProperties.AlignItems, FlexAlignItems.FlexStart);
        UiElement fitContentColumn = Flex(240);
        fitContentColumn.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        fitContentColumn.LocalStyle.Set(LayoutProperties.AlignSelf, FlexAlignSelf.FlexStart);
        fitContentColumn.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        UiElement intrinsicRow = Flex(240);
        intrinsicRow.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        intrinsicRow.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        UiElement unresolvedChild = Block(height: 20);
        unresolvedChild.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Calc(pixels: 20, percentage: 50));
        intrinsicRow.AddChild(unresolvedChild);
        fitContentColumn.AddChild(intrinsicRow);
        outerColumn.AddChild(fitContentColumn);
        intrinsicRoot.AddChild(outerColumn);

        Assert.Throws<LayoutValidationException>(() => Layout(intrinsicRoot, 240));
    }

    [Test]
    public void Aspect_ratio_sizes_the_auto_dimension_before_following_content()
    {
        var root = new UiRoot();
        UiElement parent = Block(500);
        UiElement derivedWidth = Block(height: 180);
        derivedWidth.LocalStyle.Set(LayoutProperties.AspectRatio, 16d / 9d);
        var media = new Image { Fit = ImageFit.Cover };
        media.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(320));
        media.LocalStyle.Set(LayoutProperties.AspectRatio, 16d / 9d);
        UiElement following = Block(100, 20);
        parent.AddChild(derivedWidth);
        parent.AddChild(media);
        parent.AddChild(following);
        root.AddChild(parent);

        BlockLayoutResult first = Layout(root, 500);
        Assert.That(Box(first, derivedWidth).BorderBox.Width, Is.EqualTo(320));
        Assert.That(Box(first, derivedWidth).BorderBox.Height, Is.EqualTo(180));
        Assert.That(Box(first, media).BorderBox.Height, Is.EqualTo(180));
        Assert.That(Box(first, following).BorderBox.Y, Is.EqualTo(360));
        Assert.That(media.Fit, Is.EqualTo(ImageFit.Cover));

        media.Source = RasterImage.FromDecoded(new DecodedRasterImage(2, 1,
            [255, 0, 0, 255, 0, 0, 255, 255]));
        BlockLayoutResult withSource = Layout(root, 500);
        Assert.That(Box(withSource, media).BorderBox.Height, Is.EqualTo(180));
        Assert.That(Box(withSource, following).BorderBox.Y, Is.EqualTo(360));
        Assert.That(media.Fit, Is.EqualTo(ImageFit.Cover));

        media.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(160));
        BlockLayoutResult resized = Layout(root, 500);
        Assert.That(Box(resized, media).BorderBox.Height, Is.EqualTo(90));
        Assert.That(Box(resized, following).BorderBox.Y, Is.EqualTo(270));
    }

    [Test]
    public void Aspect_ratio_preserves_explicit_height_and_applies_border_box_ratio_before_constraints()
    {
        var root = new UiRoot();
        UiElement parent = Block(500);
        UiElement explicitlySized = Block(320, 100);
        explicitlySized.LocalStyle.Set(LayoutProperties.AspectRatio, 16d / 9d);
        UiElement bordered = Block(320);
        bordered.LocalStyle.Set(LayoutProperties.AspectRatio, 16d / 9d);
        bordered.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
        bordered.LocalStyle.Set(LayoutProperties.PaddingTop, 10d);
        bordered.LocalStyle.Set(LayoutProperties.PaddingBottom, 10d);
        UiElement constrainedHeight = Block(height: 180);
        constrainedHeight.LocalStyle.Set(LayoutProperties.AspectRatio, 16d / 9d);
        constrainedHeight.LocalStyle.Set(LayoutProperties.MaxHeight, LayoutLength.Pixels(90));
        parent.AddChild(explicitlySized);
        parent.AddChild(bordered);
        parent.AddChild(constrainedHeight);
        root.AddChild(parent);

        BlockLayoutResult result = Layout(root, 500);

        Assert.That(Box(result, explicitlySized).BorderBox.Height, Is.EqualTo(100));
        Assert.That(Box(result, bordered).BorderBox.Height, Is.EqualTo(180));
        Assert.That(Box(result, bordered).ContentBox.Height, Is.EqualTo(160));
        Assert.That(Box(result, constrainedHeight).BorderBox, Is.EqualTo(new LogicalBounds(0, 280, 160, 90)));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Max_content_block_counts_independent_aspect_width_before_following_content(bool mixedFlow)
    {
        InlineTextPreparer prepareInline = static (_, _, fontSize, width, _, _, _, _) =>
            new PreparedInlineTextLayout(
                new PreparedTextLayout(fontSize, width, fontSize,
                    [new PreparedTextLine(fontSize * 0.8, Array.Empty<PreparedGlyph>(), fontSize)]),
                new Dictionary<int, IReadOnlyList<LogicalBounds>>());
        var root = new UiRoot();
        UiElement wrapper = Block();
        wrapper.LocalStyle.Set(LayoutProperties.Width, LayoutLength.MaxContent);
        if (mixedFlow) wrapper.AddChild(new UiText("caption"));

        UiElement preview = Block(height: 60);
        preview.LocalStyle.Set(LayoutProperties.AspectRatio, 2d);
        wrapper.AddChild(preview);
        var following = new Button("next");
        following.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(40));
        following.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
        wrapper.AddChild(following);
        root.AddChild(wrapper);
        int clicks = 0;
        following.Click += (_, _) => clicks++;
        int expectedClicks = 0;

        AssertLayout(60, 120);

        preview.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(80));
        AssertLayout(80, 160);

        void AssertLayout(double height, double expectedWidth)
        {
            new StyleResolver().Update(root);
            BlockLayoutResult result = BlockLayout.Calculate(root,
                new LogicalBounds(0, 0, 500, 200), null, prepareInline, MeasureWords);
            Assert.That(Box(result, wrapper).BorderBox.Width, Is.EqualTo(expectedWidth));
            Assert.That(Box(result, preview).BorderBox.Width, Is.EqualTo(expectedWidth));
            Assert.That(Box(result, preview).BorderBox.Height, Is.EqualTo(height));
            Assert.That(Box(result, following).BorderBox.Y, Is.GreaterThanOrEqualTo(height));

            using var coordinator = new ControlCoordinator(root, static () => { },
                prepareInline: prepareInline, measureText: MeasureWords);
            coordinator.Update(new LogicalBounds(0, 0, 500, 200));
            Assert.That(root.TryGetLayoutBounds(following, out LayoutBox followingBox), Is.True);
            double hitX = followingBox.BorderBox.X + 5;
            double hitY = followingBox.BorderBox.Y + 5;
            Assert.That(coordinator.PointerPressed(hitX, hitY), Is.True);
            coordinator.PointerReleased(hitX, hitY);
            expectedClicks++;
            Assert.That(clicks, Is.EqualTo(expectedClicks));
        }
    }

    [Test]
    public void Inline_style_validation_does_not_allocate_per_ordinary_block_child()
    {
        const int smallTreeChildren = 16;
        const int largeTreeChildren = 64;
        const int validationPasses = 8;

        long MeasureValidationAllocations(int childCount)
        {
            using var root = new UiRoot();
            for (int index = 0; index < childCount; index++)
                root.AddChild(Block());

            new StyleResolver().Update(root);
            for (int index = 0; index < 4; index++)
                BlockLayout.ValidateInlineStyles(root);

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int index = 0; index < validationPasses; index++)
                BlockLayout.ValidateInlineStyles(root);

            return GC.GetAllocatedBytesForCurrentThread() - before;
        }

        long smallTreeBytes = MeasureValidationAllocations(smallTreeChildren);
        long largeTreeBytes = MeasureValidationAllocations(largeTreeChildren);
        TestContext.Out.WriteLine($"{validationPasses} passes allocated {smallTreeBytes} bytes for {smallTreeChildren} blocks " +
            $"and {largeTreeBytes} bytes for {largeTreeChildren} blocks.");

        // Allow one reference per extra child per pass, well below the cost of a flow record.
        long toleratedGrowthBytes = (largeTreeChildren - smallTreeChildren) * validationPasses * IntPtr.Size;
        Assert.That(largeTreeBytes, Is.LessThanOrEqualTo(smallTreeBytes + toleratedGrowthBytes),
            "Final inline-style validation should not allocate a temporary flow group for each ordinary block.");
    }

    [Test]
    public void Max_content_column_places_auto_width_ratio_child_and_preserves_edges()
    {
        var root = new UiRoot();
        UiElement column = Flex(500, 200);
        column.LocalStyle.Set(LayoutProperties.Width, LayoutLength.MaxContent);
        column.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        column.LocalStyle.Set(LayoutProperties.Wrap, FlexWrap.NoWrap);
        column.LocalStyle.Set(LayoutProperties.AlignItems, FlexAlignItems.FlexStart);
        var preview = new Button(string.Empty);
        preview.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        preview.LocalStyle.Set(LayoutProperties.PaddingLeft, 0d);
        preview.LocalStyle.Set(LayoutProperties.PaddingRight, 0d);
        preview.LocalStyle.Set(LayoutProperties.PaddingTop, 0d);
        preview.LocalStyle.Set(LayoutProperties.PaddingBottom, 0d);
        preview.LocalStyle.Set(LayoutProperties.BorderLeftStyle, LayoutBorderStyle.None);
        preview.LocalStyle.Set(LayoutProperties.BorderRightStyle, LayoutBorderStyle.None);
        preview.LocalStyle.Set(LayoutProperties.BorderTopStyle, LayoutBorderStyle.None);
        preview.LocalStyle.Set(LayoutProperties.BorderBottomStyle, LayoutBorderStyle.None);
        preview.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(60));
        preview.LocalStyle.Set(LayoutProperties.AspectRatio, 2d);
        var following = Block(40, 20);
        column.AddChild(preview);
        column.AddChild(following);
        root.AddChild(column);
        int clicks = 0;
        preview.Click += (_, _) => clicks++;

        BlockLayoutResult result = Layout(root, 500, MeasureWords);

        Assert.That(Box(result, column).BorderBox.Width, Is.EqualTo(120));
        Assert.That(Box(result, preview).BorderBox.Width, Is.EqualTo(120));
        Assert.That(Box(result, preview).BorderBox.Height, Is.EqualTo(60));
        Assert.That(Box(result, following).BorderBox.Y, Is.EqualTo(60));

        using (var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureWords))
        {
            coordinator.Update(new LogicalBounds(0, 0, 500, 200));
            Assert.That(coordinator.PointerPressed(60, 30), Is.True);
            coordinator.PointerReleased(60, 30);
            Assert.That(clicks, Is.EqualTo(1));
        }

        preview.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
        preview.LocalStyle.Set(LayoutProperties.PaddingLeft, 5d);
        preview.LocalStyle.Set(LayoutProperties.PaddingRight, 5d);
        preview.LocalStyle.Set(LayoutProperties.PaddingTop, 5d);
        preview.LocalStyle.Set(LayoutProperties.PaddingBottom, 5d);
        preview.LocalStyle.Set(LayoutProperties.BorderLeftStyle, LayoutBorderStyle.Solid);
        preview.LocalStyle.Set(LayoutProperties.BorderRightStyle, LayoutBorderStyle.Solid);
        preview.LocalStyle.Set(LayoutProperties.BorderTopStyle, LayoutBorderStyle.Solid);
        preview.LocalStyle.Set(LayoutProperties.BorderBottomStyle, LayoutBorderStyle.Solid);
        preview.LocalStyle.Set(LayoutProperties.BorderLeftWidth, LayoutLength.Pixels(2));
        preview.LocalStyle.Set(LayoutProperties.BorderRightWidth, LayoutLength.Pixels(2));
        preview.LocalStyle.Set(LayoutProperties.BorderTopWidth, LayoutLength.Pixels(2));
        preview.LocalStyle.Set(LayoutProperties.BorderBottomWidth, LayoutLength.Pixels(2));
        preview.LocalStyle.Set(LayoutProperties.MaxWidth, LayoutLength.Pixels(100));
        preview.LocalStyle.SetSpacing(LayoutProperties.MarginLeft, LayoutLength.Pixels(5));
        preview.LocalStyle.SetSpacing(LayoutProperties.MarginRight, LayoutLength.Pixels(7));

        BlockLayoutResult constrained = Layout(root, 500, MeasureWords);

        Assert.That(Box(constrained, column).BorderBox.Width, Is.EqualTo(112));
        Assert.That(Box(constrained, preview).ContentBox.Width, Is.EqualTo(86));
        Assert.That(Box(constrained, preview).BorderBox.Width, Is.EqualTo(100));
        Assert.That(Box(constrained, preview).BorderBox.Height, Is.EqualTo(60));
        Assert.That(Box(constrained, preview).MarginBox.Width, Is.EqualTo(112));

        column.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(80));
        preview.LocalStyle.Set(LayoutProperties.MaxWidth, LayoutLength.None);

        BlockLayoutResult allocated = Layout(root, 500, MeasureWords);

        Assert.That(Box(allocated, column).BorderBox.Width, Is.EqualTo(80));
        Assert.That(Box(allocated, preview).BorderBox.Width, Is.EqualTo(120));
        Assert.That(Box(allocated, preview).BorderBox.Height, Is.EqualTo(60));
        Assert.That(Box(allocated, preview).MarginBox.Width, Is.EqualTo(132));
    }

    [Test]
    public void Max_content_paths_share_constrained_border_box_contribution_and_count_margins_once()
    {
        InlineTextPreparer prepareInline = static (_, _, fontSize, width, _, _, _, _) =>
            new PreparedInlineTextLayout(
                new PreparedTextLayout(fontSize, width, fontSize,
                    [new PreparedTextLine(fontSize * 0.8, Array.Empty<PreparedGlyph>(), fontSize)]),
                new Dictionary<int, IReadOnlyList<LogicalBounds>>());
        var root = new UiRoot();
        var ordinary = CreateParent(column: false, mixed: false);
        var mixed = CreateParent(column: false, mixed: true);
        var column = CreateParent(column: true, mixed: false);
        root.AddChild(ordinary.Parent);
        root.AddChild(mixed.Parent);
        root.AddChild(column.Parent);

        new StyleResolver().Update(root);
        BlockLayoutResult result = BlockLayout.Calculate(root,
            new LogicalBounds(0, 0, 500, 200), null, prepareInline, MeasureWords);

        foreach ((UiElement parent, UiElement child) in new[] { ordinary, mixed, column })
        {
            Assert.That(Box(result, child).ContentBox.Width, Is.EqualTo(100));
            Assert.That(Box(result, child).BorderBox.Width, Is.EqualTo(120));
            Assert.That(Box(result, child).MarginBox.Width, Is.EqualTo(132));
            Assert.That(Box(result, parent).BorderBox.Width, Is.EqualTo(132));
        }

        static (UiElement Parent, UiElement Child) CreateParent(bool column, bool mixed)
        {
            UiElement parent = column ? Flex(0) : Block();
            parent.LocalStyle.Set(LayoutProperties.Width, LayoutLength.MaxContent);
            parent.LocalStyle.Set(StyleProperties.FontSize, 16d);
            if (column)
            {
                parent.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
                parent.LocalStyle.Set(LayoutProperties.AlignItems, FlexAlignItems.FlexStart);
            }
            if (mixed) parent.AddChild(new UiText("caption"));

            UiElement child = Block();
            child.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Calc(pixels: 84, em: 1));
            child.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
            child.LocalStyle.Set(LayoutProperties.PaddingLeft, 10d);
            child.LocalStyle.Set(LayoutProperties.PaddingRight, 10d);
            child.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(120));
            child.LocalStyle.Set(LayoutProperties.MaxWidth, LayoutLength.Pixels(100));
            child.LocalStyle.SetSpacing(LayoutProperties.MarginLeft, LayoutLength.Pixels(5));
            child.LocalStyle.SetSpacing(LayoutProperties.MarginRight, LayoutLength.Pixels(7));
            parent.AddChild(child);
            return (parent, child);
        }
    }

    [Test]
    public void Max_content_column_excludes_hidden_and_absolute_children_and_reflows_em_widths()
    {
        var root = new UiRoot();
        UiElement column = Flex(0);
        column.LocalStyle.Set(LayoutProperties.Width, LayoutLength.MaxContent);
        column.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        column.LocalStyle.Set(StyleProperties.FontSize, 20d);
        UiElement sized = Block(height: 30);
        sized.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Em(3));
        sized.LocalStyle.SetSpacing(LayoutProperties.MarginLeft, LayoutLength.Pixels(5));
        sized.LocalStyle.SetSpacing(LayoutProperties.MarginRight, LayoutLength.Pixels(7));
        UiElement stretched = Block(height: 10);
        UiElement hidden = Block(width: 300, height: 5);
        hidden.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
        UiElement positioned = Block(width: 400, height: 5);
        positioned.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
        positioned.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(0));
        positioned.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(0));
        column.AddChild(sized);
        column.AddChild(stretched);
        column.AddChild(hidden);
        column.AddChild(positioned);
        var following = Block(width: 20, height: 5);
        root.AddChild(column);
        root.AddChild(following);

        AssertLayout(expectedWidth: 72);

        column.LocalStyle.Set(StyleProperties.FontSize, 24d);
        AssertLayout(expectedWidth: 84);

        void AssertLayout(double expectedWidth)
        {
            BlockLayoutResult result = Layout(root, 500);
            Assert.That(Box(result, column).BorderBox.Width, Is.EqualTo(expectedWidth));
            Assert.That(Box(result, sized).BorderBox.Width, Is.EqualTo(expectedWidth - 12));
            Assert.That(Box(result, sized).MarginBox.Width, Is.EqualTo(expectedWidth));
            Assert.That(Box(result, stretched).BorderBox.Width, Is.EqualTo(expectedWidth));
            Assert.That(Box(result, following).BorderBox.Y, Is.EqualTo(40));
            Assert.That(result.TryGetBounds(hidden, out _), Is.False);
            Assert.That(Box(result, positioned).BorderBox.Width, Is.EqualTo(400));
        }
    }

    [Test]
    public void Intrinsic_width_accepts_independent_calculated_flex_dimensions_and_rejects_percentages()
    {
        var root = new UiRoot();
        UiElement wrapper = Block();
        wrapper.LocalStyle.Set(LayoutProperties.Width, LayoutLength.MaxContent);
        wrapper.LocalStyle.Set(StyleProperties.FontSize, 16d);
        UiElement row = Flex(0, 20);
        row.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Calc(pixels: 84, em: 1));
        row.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Calc(pixels: 74, em: 1));
        row.LocalStyle.Set(LayoutProperties.MaxWidth, LayoutLength.Calc(pixels: 104, em: 1));
        row.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        row.AddChild(Block(30, 20));
        row.AddChild(Block(50, 20));
        wrapper.AddChild(row);
        root.AddChild(wrapper);

        BlockLayoutResult first = Layout(root, 500);
        Assert.That(Box(first, wrapper).BorderBox.Width, Is.EqualTo(100));
        Assert.That(Box(first, row).BorderBox.Width, Is.EqualTo(100));

        wrapper.LocalStyle.Set(StyleProperties.FontSize, 20d);
        BlockLayoutResult resized = Layout(root, 500);
        Assert.That(Box(resized, wrapper).BorderBox.Width, Is.EqualTo(104));
        Assert.That(Box(resized, row).BorderBox.Width, Is.EqualTo(104));

        row.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Calc(pixels: 84, em: 1, percentage: 10));
        Assert.Throws<LayoutValidationException>(() => Layout(root, 500));

        row.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Calc(pixels: 84, em: 1));
        row.LocalStyle.Set(LayoutProperties.MaxWidth, LayoutLength.Calc(pixels: 104, em: 1, percentage: 10));
        Assert.Throws<LayoutValidationException>(() => Layout(root, 500));
    }

    [Test]
    public void Flex_auto_basis_uses_child_height_and_aspect_ratio()
    {
        static (UiElement Parent, UiElement Child, UiElement Caption) CreateRow(
            LayoutLength? width, LayoutLength? basis)
        {
            UiElement parent = Flex(500);
            parent.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
            UiElement child = Block(height: 60);
            if (width.HasValue)
                child.LocalStyle.Set(LayoutProperties.Width, width.Value);
            child.LocalStyle.Set(LayoutProperties.AspectRatio, 2d);
            child.LocalStyle.Set(LayoutProperties.FlexGrow, 0d);
            child.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
            if (basis.HasValue)
                child.LocalStyle.Set(LayoutProperties.FlexBasis, basis.Value);
            UiElement caption = Block(40, 20);
            parent.AddChild(child);
            parent.AddChild(caption);
            return (parent, child, caption);
        }

        var root = new UiRoot();
        var ratio = CreateRow(null, null);
        var explicitWidth = CreateRow(LayoutLength.Pixels(120), null);
        var explicitBasis = CreateRow(null, LayoutLength.Pixels(80));
        root.AddChild(ratio.Parent);
        root.AddChild(explicitWidth.Parent);
        root.AddChild(explicitBasis.Parent);

        BlockLayoutResult result = Layout(root, 500);

        Assert.That(Box(result, ratio.Child).BorderBox.Width, Is.EqualTo(120));
        Assert.That(Box(result, ratio.Child).BorderBox.Height, Is.EqualTo(60));
        Assert.That(Box(result, ratio.Caption).BorderBox.X, Is.EqualTo(120));
        Assert.That(Box(result, explicitWidth.Child).BorderBox.Width, Is.EqualTo(120));
        Assert.That(Box(result, explicitWidth.Caption).BorderBox.X, Is.EqualTo(120));
        Assert.That(Box(result, explicitBasis.Child).BorderBox.Width, Is.EqualTo(80));
        Assert.That(Box(result, explicitBasis.Child).BorderBox.Height, Is.EqualTo(60));
        Assert.That(Box(result, explicitBasis.Caption).BorderBox.X, Is.EqualTo(80));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void MaxContentParentsMeasureCalculatedBorderBoxWidthsLikeLiteralWidths(bool flexColumn)
    {
        static (UiElement Parent, UiElement Child) CreateParent(LayoutLength childWidth, bool flexColumn)
        {
            UiElement parent = flexColumn ? Flex(0) : Block();
            parent.LocalStyle.Set(LayoutProperties.Width, LayoutLength.MaxContent);
            parent.LocalStyle.Set(StyleProperties.FontSize, 16d);
            if (flexColumn)
            {
                parent.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
                parent.LocalStyle.Set(LayoutProperties.AlignItems, FlexAlignItems.FlexStart);
            }
            UiElement child = Block();
            child.LocalStyle.Set(LayoutProperties.Width, childWidth);
            child.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
            child.LocalStyle.Set(LayoutProperties.PaddingLeft, 10d);
            child.LocalStyle.Set(LayoutProperties.PaddingRight, 10d);
            parent.AddChild(child);
            return (parent, child);
        }

        var root = new UiRoot();
        var literal = CreateParent(LayoutLength.Pixels(100), flexColumn);
        var calculated = CreateParent(LayoutLength.Calc(pixels: 84, em: 1), flexColumn);
        root.AddChild(literal.Parent);
        root.AddChild(calculated.Parent);

        BlockLayoutResult result = Layout(root, 500);
        Assert.That(Box(result, literal.Parent).BorderBox.Width, Is.EqualTo(100));
        Assert.That(Box(result, calculated.Parent).BorderBox.Width, Is.EqualTo(100));
        Assert.That(Box(result, literal.Child).BorderBox.Width, Is.EqualTo(100));
        Assert.That(Box(result, calculated.Child).BorderBox.Width, Is.EqualTo(100));
        Assert.That(Box(result, literal.Child).ContentBox.Width, Is.EqualTo(80));
        Assert.That(Box(result, calculated.Child).ContentBox.Width, Is.EqualTo(80));
    }

    [Test]
    public void Aspect_ratio_contributes_to_natural_height_before_flex_allocation()
    {
        var root = new UiRoot();
        UiElement column = Flex(320);
        column.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        UiElement preview = Block(320);
        preview.LocalStyle.Set(LayoutProperties.AspectRatio, 16d / 9d);
        column.AddChild(preview);
        root.AddChild(column);

        BlockLayoutResult result = Layout(root, 320);

        Assert.That(Box(result, preview).BorderBox.Height, Is.EqualTo(180));
        Assert.That(Box(result, column).BorderBox.Height, Is.EqualTo(180));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Margin_boxes_report_nonnegative_extents_without_changing_neighbour_flow(bool horizontal)
    {
        var root = new UiRoot();
        UiElement parent = Flex(100, 100);
        parent.LocalStyle.Set(LayoutProperties.Direction,
            horizontal ? FlexDirection.Row : FlexDirection.Column);
        parent.LocalStyle.Set(LayoutProperties.Gap, 2d);
        UiElement crossed = Block(1, 1);
        crossed.LocalStyle.SetSpacing(horizontal ? LayoutProperties.MarginLeft : LayoutProperties.MarginTop,
            LayoutLength.Spacing(LayoutLengthKind.Pixels, -2));
        var following = new Button("next");
        following.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(20));
        following.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(10));
        following.LocalStyle.SetSpacing(LayoutProperties.PaddingLeft, LayoutLength.Pixels(0));
        following.LocalStyle.SetSpacing(LayoutProperties.PaddingRight, LayoutLength.Pixels(0));
        following.LocalStyle.SetSpacing(LayoutProperties.PaddingTop, LayoutLength.Pixels(0));
        following.LocalStyle.SetSpacing(LayoutProperties.PaddingBottom, LayoutLength.Pixels(0));
        parent.AddChild(crossed);
        parent.AddChild(following);
        root.AddChild(parent);

        BlockLayoutResult result = Layout(root, 100, MeasureWords);
        LayoutBox crossedBox = Box(result, crossed);
        LayoutBox followingBox = Box(result, following);

        Assert.That(crossedBox.MarginBox.Width, Is.EqualTo(horizontal ? 0 : 1));
        Assert.That(crossedBox.MarginBox.Height, Is.EqualTo(horizontal ? 1 : 0));
        Assert.That(crossedBox.MarginBox.X, Is.EqualTo(crossedBox.BorderBox.X + (horizontal ? 2 : 0)));
        Assert.That(crossedBox.MarginBox.Y, Is.EqualTo(crossedBox.BorderBox.Y + (horizontal ? 0 : 2)));
        Assert.That(crossedBox.BorderBox.Width, Is.EqualTo(1));
        Assert.That(crossedBox.BorderBox.Height, Is.EqualTo(1));
        Assert.That(horizontal ? followingBox.BorderBox.X : followingBox.BorderBox.Y,
            Is.EqualTo(horizontal ? crossedBox.BorderBox.X + 3 : crossedBox.BorderBox.Y + 3));
        Assert.That(followingBox.BorderBox.Width, Is.EqualTo(20));
        Assert.That(followingBox.BorderBox.Height, Is.EqualTo(10));
        int clicks = 0;
        following.Click += (_, _) => clicks++;
        using var coordinator = new ControlCoordinator(root, () => { }, measureText: MeasureWords);
        coordinator.Update(new LogicalBounds(0, 0, 100, 100));
        double hitX = followingBox.BorderBox.X + 5;
        double hitY = followingBox.BorderBox.Y + 5;
        Assert.That(coordinator.PointerPressed(hitX, hitY), Is.True);
        coordinator.PointerReleased(hitX, hitY);
        Assert.That(clicks, Is.EqualTo(1));
    }

    [Test]
    public void Block_auto_margins_center_after_max_width_clamping()
    {
        var root = new UiRoot();
        UiElement form = Block();
        form.LocalStyle.Set(LayoutProperties.MaxWidth, LayoutLength.Pixels(320));
        form.LocalStyle.SetSpacing(LayoutProperties.MarginLeft, LayoutLength.Auto);
        form.LocalStyle.SetSpacing(LayoutProperties.MarginRight, LayoutLength.Auto);
        root.AddChild(form);

        BlockLayoutResult result = Layout(root, 500, 200);

        Assert.That(Box(result, form).BorderBox.Width, Is.EqualTo(320));
        Assert.That(Box(result, form).BorderBox.X, Is.EqualTo(90));
    }

    [Test]
    public void Block_auto_margins_recenter_after_vertical_overflow_width_changes()
    {
        var root = new UiRoot();
        UiElement viewport = Block(height: 60);
        viewport.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        UiElement form = Block();
        form.LocalStyle.Set(LayoutProperties.MaxWidth, LayoutLength.Pixels(320));
        form.LocalStyle.SetSpacing(LayoutProperties.MarginLeft, LayoutLength.Auto);
        form.LocalStyle.SetSpacing(LayoutProperties.MarginRight, LayoutLength.Auto);
        form.AddChild(Block(height: 240));
        UiElement content = Block();
        content.AddChild(form);
        viewport.AddChild(content);
        root.AddChild(viewport);

        void AssertLayout(double viewportWidth, double expectedX, double expectedFormWidth)
        {
            BlockLayoutResult result = Layout(root, viewportWidth, 60);
            Assert.That(Box(result, form).BorderBox, Is.EqualTo(new LogicalBounds(expectedX, 0, expectedFormWidth, 240)));
            Assert.That(result.TryGetScrollState(viewport, out var scroll), Is.True);
            Assert.That(scroll.ExtentY, Is.EqualTo(240));
            Assert.That(scroll.Height, Is.EqualTo(60));
        }

        AssertLayout(500, 90, 320);
        AssertLayout(280, 0, 280);
        AssertLayout(500, 90, 320);
    }

    [Test]
    public void Flex_auto_margins_take_positive_free_space_per_wrapped_line()
    {
        var root = new UiRoot();
        UiElement row = Flex(300, 100);
        row.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        row.LocalStyle.Set(LayoutProperties.Wrap, FlexWrap.Wrap);
        row.LocalStyle.Set(LayoutProperties.AlignContent, FlexAlignContent.FlexStart);
        row.LocalStyle.Set(LayoutProperties.ColumnGap, 10d);
        UiElement help = FlexItem(60, 20);
        help.LocalStyle.SetSpacing(LayoutProperties.MarginLeft, LayoutLength.Auto);
        UiElement save = FlexItem(80, 20);
        save.LocalStyle.SetSpacing(LayoutProperties.MarginRight, LayoutLength.Auto);
        UiElement overflow = FlexItem(250, 20);
        overflow.LocalStyle.SetSpacing(LayoutProperties.MarginLeft, LayoutLength.Auto);
        row.AddChild(help);
        row.AddChild(save);
        row.AddChild(overflow);
        root.AddChild(row);

        BlockLayoutResult result = Layout(root, 300, 100);

        Assert.That(Box(result, help).BorderBox, Is.EqualTo(new LogicalBounds(75, 0, 60, 20)));
        Assert.That(Box(result, save).BorderBox, Is.EqualTo(new LogicalBounds(145, 0, 80, 20)));
        Assert.That(Box(result, overflow).BorderBox, Is.EqualTo(new LogicalBounds(50, 20, 250, 20)));
    }

    [Test]
    public void Flex_auto_margins_use_physical_sides_in_reverse_and_override_cross_alignment()
    {
        var root = new UiRoot();
        UiElement row = Flex(300, 100);
        row.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.RowReverse);
        row.LocalStyle.Set(LayoutProperties.AlignItems, FlexAlignItems.FlexEnd);
        row.LocalStyle.Set(LayoutProperties.ColumnGap, 10d);
        UiElement first = FlexItem(60, 20);
        first.LocalStyle.SetSpacing(LayoutProperties.MarginLeft, LayoutLength.Auto);
        first.LocalStyle.SetSpacing(LayoutProperties.MarginTop, LayoutLength.Auto);
        first.LocalStyle.SetSpacing(LayoutProperties.MarginBottom, LayoutLength.Auto);
        UiElement second = FlexItem(80, 20);
        second.LocalStyle.SetSpacing(LayoutProperties.MarginRight, LayoutLength.Auto);
        row.AddChild(first);
        row.AddChild(second);
        root.AddChild(row);

        BlockLayoutResult result = Layout(root, 300, 100);

        Assert.That(Box(result, first).BorderBox, Is.EqualTo(new LogicalBounds(240, 40, 60, 20)));
        Assert.That(Box(result, second).BorderBox, Is.EqualTo(new LogicalBounds(0, 80, 80, 20)));
    }

    [Test]
    public void Flex_cross_auto_margins_override_stretch_on_both_axes()
    {
        var rowRoot = new UiRoot();
        UiElement row = Flex(100, 100);
        row.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        row.LocalStyle.Set(LayoutProperties.AlignItems, FlexAlignItems.Stretch);
        UiElement rowItem = Block(width: 40);
        rowItem.LocalStyle.SetSpacing(LayoutProperties.MarginTop, LayoutLength.Auto);
        rowItem.LocalStyle.SetSpacing(LayoutProperties.MarginBottom, LayoutLength.Auto);
        rowItem.AddChild(Block(height: 20));
        row.AddChild(rowItem);
        rowRoot.AddChild(row);

        BlockLayoutResult rowResult = Layout(rowRoot, 100, 100);

        Assert.That(Box(rowResult, rowItem).BorderBox, Is.EqualTo(new LogicalBounds(0, 40, 40, 20)));

        var columnRoot = new UiRoot();
        UiElement column = Flex(100, 100);
        column.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        column.LocalStyle.Set(LayoutProperties.AlignItems, FlexAlignItems.Stretch);
        UiElement columnItem = Block(height: 20);
        columnItem.LocalStyle.SetSpacing(LayoutProperties.MarginLeft, LayoutLength.Auto);
        columnItem.LocalStyle.SetSpacing(LayoutProperties.MarginRight, LayoutLength.Auto);
        columnItem.AddChild(Block(width: 40, height: 10));
        column.AddChild(columnItem);
        columnRoot.AddChild(column);

        BlockLayoutResult columnResult = Layout(columnRoot, 100, 100);

        Assert.That(Box(columnResult, columnItem).BorderBox, Is.EqualTo(new LogicalBounds(30, 0, 40, 20)));
    }

    [Test]
    public void Flex_cross_auto_margins_share_spare_space_in_wrapped_lines_and_stay_zero_on_overflow()
    {
        var rowRoot = new UiRoot();
        var row = Flex(100, 100);
        row.LocalStyle.Set(LayoutProperties.Wrap, FlexWrap.Wrap);
        row.LocalStyle.Set(LayoutProperties.AlignContent, FlexAlignContent.FlexStart);
        var tallRowItem = FlexItem(50, 50);
        var shortRowItem = FlexItem(50, 20);
        shortRowItem.LocalStyle.SetSpacing(LayoutProperties.MarginTop, LayoutLength.Auto);
        shortRowItem.LocalStyle.SetSpacing(LayoutProperties.MarginBottom, LayoutLength.Auto);
        row.AddChild(tallRowItem);
        row.AddChild(shortRowItem);
        rowRoot.AddChild(row);

        BlockLayoutResult wrappedRow = Layout(rowRoot, 100, 100);

        Assert.That(Box(wrappedRow, shortRowItem).BorderBox,
            Is.EqualTo(new LogicalBounds(50, 15, 50, 20)));
        Assert.That(Box(wrappedRow, shortRowItem).MarginBox,
            Is.EqualTo(new LogicalBounds(50, 0, 50, 50)));

        var columnRoot = new UiRoot();
        var column = Flex(100, 100);
        column.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        column.LocalStyle.Set(LayoutProperties.Wrap, FlexWrap.Wrap);
        column.LocalStyle.Set(LayoutProperties.AlignContent, FlexAlignContent.FlexStart);
        var wideColumnItem = FlexItem(80, 50);
        var narrowColumnItem = FlexItem(40, 50);
        narrowColumnItem.LocalStyle.SetSpacing(LayoutProperties.MarginLeft, LayoutLength.Auto);
        narrowColumnItem.LocalStyle.SetSpacing(LayoutProperties.MarginRight, LayoutLength.Auto);
        column.AddChild(wideColumnItem);
        column.AddChild(narrowColumnItem);
        columnRoot.AddChild(column);

        BlockLayoutResult wrappedColumn = Layout(columnRoot, 100, 100);

        Assert.That(Box(wrappedColumn, narrowColumnItem).BorderBox,
            Is.EqualTo(new LogicalBounds(20, 50, 40, 50)));
        Assert.That(Box(wrappedColumn, narrowColumnItem).MarginBox,
            Is.EqualTo(new LogicalBounds(0, 50, 80, 50)));

        var overflowRoot = new UiRoot();
        var overflowRow = Flex(100, 40);
        var oversized = FlexItem(20, 60);
        oversized.LocalStyle.SetSpacing(LayoutProperties.MarginTop, LayoutLength.Auto);
        oversized.LocalStyle.SetSpacing(LayoutProperties.MarginBottom, LayoutLength.Auto);
        overflowRow.AddChild(oversized);
        overflowRoot.AddChild(overflowRow);

        BlockLayoutResult overflow = Layout(overflowRoot, 100, 40);

        Assert.That(Box(overflow, oversized).BorderBox,
            Is.EqualTo(new LogicalBounds(0, 0, 20, 60)));
        Assert.That(Box(overflow, oversized).MarginBox,
            Is.EqualTo(new LogicalBounds(0, 0, 20, 60)));
    }

    [Test]
    public void Flex_auto_margins_do_not_become_negative_when_items_overflow()
    {
        var root = new UiRoot();
        UiElement row = Flex(300, 40);
        row.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        UiElement oversized = FlexItem(320, 20);
        oversized.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        oversized.LocalStyle.SetSpacing(LayoutProperties.MarginLeft, LayoutLength.Auto);
        oversized.LocalStyle.SetSpacing(LayoutProperties.MarginRight, LayoutLength.Auto);
        row.AddChild(oversized);
        root.AddChild(row);

        BlockLayoutResult result = Layout(root, 300, 40);

        Assert.That(Box(result, oversized).BorderBox.X, Is.Zero);
        Assert.That(Box(result, oversized).BorderBox.Width, Is.EqualTo(320));
    }

    [Test]
    public void Unstyled_controls_use_block_flow_measurement_and_keep_explicit_inline_reset()
    {
        var root = new UiRoot();
        UiElement parent = Block();
        var label = new Label { Text = "alpha beta gamma delta" };
        var custom = new MeasuredControl();
        UiElement following = Block(height: 10);
        PreparedTextLayout PrepareText(string text, string? family, double fontSize, double availableWidth,
            FontWeight weight = default, TextSpacing spacing = default)
        {
            int lineCount = Math.Max(1, (int)Math.Ceiling(text.Length * 10d / availableWidth));
            PreparedTextLine[] lines = Enumerable.Range(0, lineCount)
                .Select(index => new PreparedTextLine(8 + index * 10, Array.Empty<PreparedGlyph>(), 10))
                .ToArray();
            return new PreparedTextLayout(fontSize, availableWidth, lineCount * 10, lines);
        }

        parent.AddChild(label);
        parent.AddChild(custom);
        parent.AddChild(following);
        root.AddChild(parent);

        BlockLayoutResult wide = Layout(root, 200, MeasureWords, PrepareText);

        AssertDisplayBlock(label);
        AssertDisplayBlock(custom);
        Assert.That(Box(wide, label).BorderBox.Width, Is.EqualTo(200));
        Assert.That(Box(wide, custom).BorderBox.Width, Is.EqualTo(200));
        Assert.That(Box(wide, following).BorderBox.Y,
            Is.EqualTo(Box(wide, label).BorderBox.Height + Box(wide, custom).BorderBox.Height));
        double wideLabelHeight = Box(wide, label).BorderBox.Height;

        custom.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(72));
        BlockLayoutResult compact = Layout(root, 200, MeasureWords, PrepareText);
        Assert.That(Box(compact, custom).BorderBox.Width, Is.EqualTo(72));
        Assert.That(custom.MeasuredHeightWidths, Does.Contain(72));
        Assert.That(Box(compact, following).BorderBox.Y,
            Is.EqualTo(Box(compact, label).BorderBox.Height + Box(compact, custom).BorderBox.Height));

        Assert.That(custom.LocalStyle.Clear(LayoutProperties.Width), Is.True);
        BlockLayoutResult narrow = Layout(root, 100, MeasureWords, PrepareText);
        Assert.That(Box(narrow, label).BorderBox.Width, Is.EqualTo(100));
        Assert.That(Box(narrow, label).BorderBox.Height, Is.GreaterThan(wideLabelHeight));
        Assert.That(Box(narrow, custom).BorderBox.Width, Is.EqualTo(100));
        Assert.That(custom.MeasuredHeightWidths, Does.Contain(100));
        Assert.That(Box(narrow, following).BorderBox.Y,
            Is.EqualTo(Box(narrow, label).BorderBox.Height + Box(narrow, custom).BorderBox.Height));

        label.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
        BlockLayoutResult hidden = Layout(root, 100, MeasureWords, PrepareText);
        Assert.That(hidden.TryGetBounds(label, out _), Is.False);
        Assert.That(Box(hidden, custom).BorderBox.Y, Is.Zero);
        Assert.That(Box(hidden, following).BorderBox.Y, Is.EqualTo(Box(hidden, custom).BorderBox.Height));

        Assert.That(label.LocalStyle.Clear(LayoutProperties.Display), Is.True);
        BlockLayoutResult revealed = Layout(root, 100, MeasureWords, PrepareText);
        Assert.That(Box(revealed, custom).BorderBox.Y, Is.EqualTo(Box(revealed, label).BorderBox.Height));

        var inlineRoot = new UiRoot();
        UiElement inlineParent = Block(100);
        var inlineLabel = new Label { Id = "inline-label", Text = "Inline reset" };
        inlineParent.AddChild(inlineLabel);
        inlineRoot.AddChild(inlineParent);
        inlineRoot.SetStyleSheets([new StyleSheet([
            new StyleRule("#inline-label", new StyleDeclaration<LayoutDisplay>(LayoutProperties.Display,
                StyleValue<LayoutDisplay>.Initial))
        ])]);
        new StyleResolver().Update(inlineRoot);

        Assert.That(inlineLabel.TryGetEffectiveStyle(LayoutProperties.Display, out EffectiveStyle<LayoutDisplay> inlineDisplay), Is.True);
        Assert.That(inlineDisplay.Value, Is.EqualTo(LayoutDisplay.Inline));
        Assert.That(inlineDisplay.Source.Origin, Is.EqualTo(StyleOrigin.Author));
        Assert.Throws<LayoutValidationException>(() => BlockLayout.Calculate(inlineRoot,
            new LogicalBounds(0, 0, 100, 100), null, null, MeasureWords));
    }

    [Test]
    public void Measured_empty_derived_block_advances_following_content_and_parent_height()
    {
        var root = new UiRoot();
        UiElement parent = Block(width: 100);
        var measured = new MeasuredEmptyBlock();
        measured.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var following = Block(height: 10);
        parent.AddChild(measured);
        parent.AddChild(following);
        root.AddChild(parent);

        BlockLayoutResult result = Layout(root, 100, 80);

        Assert.That(Box(result, measured).BorderBox.Height, Is.EqualTo(24));
        Assert.That(Box(result, following).BorderBox.Y, Is.EqualTo(24));
        Assert.That(Box(result, parent).BorderBox.Height, Is.EqualTo(34));
    }

    [Test]
    public void Measured_empty_derived_block_advances_mixed_inline_flow()
    {
        var root = new UiRoot();
        UiElement parent = Block(width: 100);
        parent.AddChild(new UiText("before"));
        var measured = new MeasuredEmptyBlock();
        measured.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        parent.AddChild(measured);
        UiElement following = Block(height: 10);
        parent.AddChild(following);
        root.AddChild(parent);

        PreparedInlineTextLayout PrepareInline(IReadOnlyList<InlineTextRun> runs, string? family, double fontSize,
            double width, TextAlignment alignment, WhiteSpaceMode whiteSpace, FontWeight weight = default, TextSpacing spacing = default) =>
            new(new PreparedTextLayout(fontSize, width, 10,
                [new PreparedTextLine(8, Array.Empty<PreparedGlyph>(), 10)]),
                new Dictionary<int, IReadOnlyList<LogicalBounds>>());

        new StyleResolver().Update(root);
        BlockLayoutResult result = BlockLayout.Calculate(root, new LogicalBounds(0, 0, 100, 100),
            null, PrepareInline, MeasureWords);

        Assert.That(Box(result, measured).BorderBox.Y, Is.EqualTo(10));
        Assert.That(Box(result, measured).BorderBox.Height, Is.EqualTo(24));
        Assert.That(Box(result, following).BorderBox.Y, Is.EqualTo(34));
        Assert.That(Box(result, parent).BorderBox.Height, Is.EqualTo(44));
    }

    [Test]
    public void AutomaticTableUsesPrecedingTrackWhenTheFinalTrackReachesItsMinimum()
    {
        var root = new UiRoot();
        UiElement table = AutoTable(62.1);
        UiElement[] cells = [Cell("a"), Cell("b"), Cell("c")];
        table.AddChild(Row(cells));
        root.AddChild(table);

        TextContentMetrics Measure(string text, string? family, double size, bool wrap,
            FontWeight weight = default, object? requestIdentity = null, bool includeBaseline = false,
            TextSpacing spacing = default) => text switch
            {
                "a" => new(10, 90, 1),
                "b" => new(10, 20, 1),
                "c" => new(7.2, Math.BitIncrement(7.2), 1),
                _ => throw new AssertionException($"Unexpected measured text '{text}'.")
            };

        BlockLayoutResult result = Layout(root, 62.1, Measure);
        LogicalBounds first = Box(result, cells[0]).BorderBox;
        LogicalBounds second = Box(result, cells[1]).BorderBox;
        LogicalBounds third = Box(result, cells[2]).BorderBox;

        Assert.That(first.Width, Is.GreaterThanOrEqualTo(10));
        Assert.That(second.Width, Is.GreaterThanOrEqualTo(10));
        Assert.That(third.Width, Is.GreaterThanOrEqualTo(7.2));
        Assert.That(second.X, Is.EqualTo(first.Right));
        Assert.That(third.X, Is.EqualTo(second.Right));
        Assert.That(third.Right, Is.EqualTo(62.1));
    }

    [Test]
    public void AutomaticTableDistributesSubnormalSurplusAndKeepsZeroPreferredTracksZero()
    {
        const double unit = double.Epsilon;

        double[] preferredTracks = MeasureTracks(5 * unit,
            text => text switch { "a" or "b" => unit, _ => 0 });
        Assert.That(preferredTracks, Is.EqualTo(new[] { 3 * unit, 2 * unit, 0 }));

        double[] zeroPreferredTracks = MeasureTracks(5 * unit, static _ => 0);
        Assert.That(zeroPreferredTracks.All(double.IsFinite), Is.True);
        Assert.That(zeroPreferredTracks.All(width => width >= 0), Is.True);
        Assert.That(zeroPreferredTracks.Sum(), Is.EqualTo(5 * unit));
        Assert.That(zeroPreferredTracks.Max() - zeroPreferredTracks.Min(), Is.LessThanOrEqualTo(unit));

        double[] MeasureTracks(double availableWidth, Func<string, double> preferredWidth)
        {
            var root = new UiRoot();
            UiElement table = AutoTable(availableWidth);
            root.AddChild(table);
            UiElement[] cells = [Cell("a"), Cell("b"), Cell("c")];
            foreach (UiElement cell in cells)
            {
                cell.LocalStyle.Set(LayoutProperties.PaddingLeft, 0d);
                cell.LocalStyle.Set(LayoutProperties.PaddingRight, 0d);
                cell.LocalStyle.Set(LayoutProperties.PaddingTop, 0d);
                cell.LocalStyle.Set(LayoutProperties.PaddingBottom, 0d);
            }
            table.AddChild(Row(cells));

            TextContentMetrics Measure(string text, string? family, double size, bool wrap,
                FontWeight weight = default, object? requestIdentity = null, bool includeBaseline = false,
                TextSpacing spacing = default) => new(0, preferredWidth(text), 1);

            BlockLayoutResult result = Layout(root, availableWidth, Measure);
            return cells.Select(cell => Box(result, cell).BorderBox.Width).ToArray();
        }
    }

    [Test]
    public void AutomaticTableUsesIntrinsicFloorsFromEveryRowAndInterpolatesHeadroom()
    {
        var root = new UiRoot();
        var table = AutoTable(100);
        root.AddChild(table);
        var first = Row(Cell("aaa x"), Cell("bb"));
        var second = Row(Cell("a"), Cell("cccc yy"));
        table.AddChild(first);
        table.AddChild(second);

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
        root.AddChild(table);
        var row = Row(Cell("aa"), Cell("bbbb"));
        table.AddChild(row);

        var result = Layout(root, 180, MeasureWords);

        Assert.That(Box(result, CellAt(row, 0)).BorderBox.Width, Is.EqualTo(60).Within(0.0001));
        Assert.That(Box(result, CellAt(row, 1)).BorderBox.Width, Is.EqualTo(120).Within(0.0001));
    }

    [Test]
    public void AutomaticTableReconcilesFractionalTrackTotalAcrossViewportResize()
    {
        var root = new UiRoot();
        var table = AutoTable(100);
        table.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
        root.AddChild(table);
        var row = Row(Cell("a"), Cell("bb"));
        table.AddChild(row);

        BlockLayoutResult initial = Layout(root, 100.2, MeasureWords);
        BlockLayoutResult widened = Layout(root, 140.2, MeasureWords);
        BlockLayoutResult restored = Layout(root, 100.2, MeasureWords);

        LayoutBox initialTable = Box(initial, table);
        LayoutBox widenedTable = Box(widened, table);
        LayoutBox restoredTable = Box(restored, table);
        LayoutBox firstCell = Box(restored, CellAt(row, 0));
        LayoutBox secondCell = Box(restored, CellAt(row, 1));
        double representableEdgeTolerance = Math.BitIncrement(100.2) - 100.2;

        Assert.That(initialTable.BorderBox.Width, Is.EqualTo(100.2));
        Assert.That(widenedTable.BorderBox.Width, Is.EqualTo(140.2));
        Assert.That(Box(widened, CellAt(row, 0)).BorderBox.Width, Is.GreaterThan(Box(initial, CellAt(row, 0)).BorderBox.Width));
        Assert.That(firstCell.BorderBox.Width, Is.EqualTo(33.4).Within(0.0001));
        Assert.That(secondCell.BorderBox.Width, Is.EqualTo(66.8).Within(0.0001));
        Assert.That(secondCell.BorderBox.X, Is.EqualTo(firstCell.BorderBox.Right));
        Assert.That(secondCell.BorderBox.Right, Is.EqualTo(100.2).Within(representableEdgeTolerance));
        Assert.That(secondCell.BorderBox.Right, Is.LessThanOrEqualTo(100.2));
        Assert.That(restoredTable, Is.EqualTo(initialTable));
        Assert.That(firstCell.BorderBox, Is.EqualTo(Box(initial, CellAt(row, 0)).BorderBox));
        Assert.That(secondCell.BorderBox, Is.EqualTo(Box(initial, CellAt(row, 1)).BorderBox));
    }

    [Test]
    public void AutomaticTableDistributesAColspanMinimumAcrossCoveredTracks()
    {
        var root = new UiRoot();
        var table = AutoTable(130);
        root.AddChild(table);
        var baseline = Row(Cell("a"), Cell("a"), Cell("a"));
        var span = Cell("", 100);
        span.TableColumnSpan = 2;
        table.AddChild(baseline);
        table.AddChild(Row(span, Cell("a")));

        var result = Layout(root, 130, MeasureWords);

        Assert.That(Box(result, CellAt(baseline, 0)).BorderBox.Width, Is.EqualTo(59.090909).Within(0.0001));
        Assert.That(Box(result, CellAt(baseline, 1)).BorderBox.Width, Is.EqualTo(59.090909).Within(0.0001));
        Assert.That(Box(result, CellAt(baseline, 2)).BorderBox.Width, Is.EqualTo(11.818182).Within(0.0001));
        Assert.That(Box(result, span).BorderBox.Width, Is.EqualTo(118.181818).Within(0.0001));
    }

    [Test]
    public void AutomaticTableMapRowsBudgetRefusalPreservesGeometryAndSkipsMeasurement()
    {
        const int coveredRows = 1_000;
        const int columnCount = 1_000;
        var root = new UiRoot();
        int measureCalls = 0;

        TextContentMetrics Measure(string text, string? family, double size, bool wrap,
            FontWeight weight, object? requestIdentity, bool includeBaseline, TextSpacing spacing = default)
        {
            measureCalls++;
            return new(0, 10, 10);
        }

        UiElement table = AutoTable(100);
        UiElement row = Row(Cell("baseline"));
        UiElement spanningCell = CellAt(row, 0);
        spanningCell.TableColumnSpan = columnCount;
        table.AddChild(row);
        root.AddChild(table);

        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: Measure);
        var viewport = new LogicalBounds(0, 0, 100, 100);
        coordinator.Update(viewport);
        Assert.That(measureCalls, Is.GreaterThan(0));
        Assert.That(root.TryGetLayoutBounds(table, out LayoutBox previousTable), Is.True);
        Assert.That(root.TryGetLayoutBounds(spanningCell, out LayoutBox previousCell), Is.True);
        ((Label)spanningCell.Children[0]).Text = "candidate must not reach the measurer";
        measureCalls = 0;

        var coveredRowsToRemove = new UiElement[coveredRows];
        spanningCell.TableRowSpan = coveredRows + 1;
        for (int index = 0; index < coveredRowsToRemove.Length; index++)
        {
            UiElement coveredRow = Row();
            coveredRowsToRemove[index] = coveredRow;
            table.AddChild(coveredRow);
        }

        var error = Assert.Throws<InvalidOperationException>(() => coordinator.Update(viewport));

        Assert.That(error!.Message, Is.EqualTo("The UI tree exceeds the layout resource limits."));
        Assert.That(measureCalls, Is.Zero);
        Assert.That(root.TryGetLayoutBounds(table, out LayoutBox retainedTable), Is.True);
        Assert.That(retainedTable, Is.EqualTo(previousTable));
        Assert.That(root.TryGetLayoutBounds(spanningCell, out LayoutBox retainedCell), Is.True);
        Assert.That(retainedCell, Is.EqualTo(previousCell));
        Assert.That(root.TryGetLayoutBounds(coveredRowsToRemove[0], out _), Is.False);

        foreach (UiElement coveredRow in coveredRowsToRemove) table.RemoveChild(coveredRow);
        spanningCell.TableRowSpan = 1;
        coordinator.Update(viewport);
        Assert.That(root.TryGetLayoutBounds(table, out LayoutBox recoveredTable), Is.True);
        Assert.That(recoveredTable, Is.EqualTo(previousTable));
    }

    [Test]
    public void AutomaticTableRejectsAvailableWidthBelowIntrinsicMinimum()
    {
        var root = new UiRoot();
        var table = AutoTable(100);
        root.AddChild(table);
        var row = Row(Cell("long"), Cell("words"));
        UiElement firstCell = CellAt(row, 0);
        UiElement secondCell = CellAt(row, 1);
        table.AddChild(row);

        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureWords);
        var viewport = new LogicalBounds(0, 0, 200, 100);
        coordinator.Update(viewport);
        Assert.That(root.TryGetLayoutBounds(table, out LayoutBox previousTable), Is.True);
        Assert.That(root.TryGetLayoutBounds(firstCell, out LayoutBox previousFirstCell), Is.True);
        Assert.That(root.TryGetLayoutBounds(secondCell, out LayoutBox previousSecondCell), Is.True);

        table.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(30));
        var error = Assert.Catch<NotSupportedException>(() => coordinator.Update(viewport));
        Assert.That(error!.Message, Does.Contain("minimum width requirements exceed"));
        Assert.That(root.TryGetLayoutBounds(table, out LayoutBox retainedTable), Is.True);
        Assert.That(retainedTable, Is.EqualTo(previousTable));
        Assert.That(root.TryGetLayoutBounds(firstCell, out LayoutBox retainedFirstCell), Is.True);
        Assert.That(retainedFirstCell, Is.EqualTo(previousFirstCell));
        Assert.That(root.TryGetLayoutBounds(secondCell, out LayoutBox retainedSecondCell), Is.True);
        Assert.That(retainedSecondCell, Is.EqualTo(previousSecondCell));

        table.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(140));
        coordinator.Update(viewport);
        Assert.That(root.TryGetLayoutBounds(table, out LayoutBox recoveredTable), Is.True);
        Assert.That(recoveredTable.BorderBox.Width, Is.EqualTo(140));
        Assert.That(recoveredTable, Is.Not.EqualTo(previousTable));
        Assert.That(root.TryGetLayoutBounds(firstCell, out LayoutBox recoveredFirstCell), Is.True);
        Assert.That(recoveredFirstCell.BorderBox.Width, Is.GreaterThan(previousFirstCell.BorderBox.Width));
        Assert.That(root.TryGetLayoutBounds(secondCell, out LayoutBox recoveredSecondCell), Is.True);
        Assert.That(recoveredSecondCell.BorderBox.Width, Is.GreaterThan(previousSecondCell.BorderBox.Width));
    }

    [Test]
    public void AutomaticTableTrackAllocationRecomputesWhenViewportWidthChanges()
    {
        var root = new UiRoot();
        var table = AutoTable(100);
        table.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
        root.AddChild(table);
        var row = Row(Cell("aa x"), Cell("bbbb yy"));
        table.AddChild(row);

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
        root.AddChild(flex);
        var a = FlexItem(60, 10);
        var b = FlexItem(50, 20);
        var c = FlexItem(40, 12);
        flex.AddChild(a); flex.AddChild(b); flex.AddChild(c);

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
        root.AddChild(flex);
        var first = FlexItem(120, 8);
        first.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        var second = FlexItem(30, 9);
        flex.AddChild(first); flex.AddChild(second);

        var result = Layout(root, 100);

        Assert.That(Box(result, first).BorderBox, Is.EqualTo(new LogicalBounds(0, 0, 120, 8)));
        Assert.That(Box(result, second).BorderBox, Is.EqualTo(new LogicalBounds(0, 11, 30, 9)));
    }

    [Test]
    public void FlexShrinkFreezesItemAtMinimumAndRedistributesRemainingPressure()
    {
        var root = new UiRoot();
        var flex = Flex(100);
        root.AddChild(flex);
        var first = FlexItem(80, 10);
        first.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(60));
        var second = FlexItem(80, 10);
        flex.AddChild(first); flex.AddChild(second);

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
        root.AddChild(flex);
        var child = FlexItem(140, 10);
        child.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        flex.AddChild(child);

        var result = Layout(root, 100);

        Assert.That(Box(result, child).BorderBox, Is.EqualTo(new LogicalBounds(0, 0, 140, 10)));
    }

    [Test]
    public void RowReverseChangesPlacementButNotTreeOrder()
    {
        var root = new UiRoot();
        var flex = Flex(100);
        flex.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.RowReverse);
        root.AddChild(flex);
        var first = FlexItem(20, 10);
        var second = FlexItem(30, 10);
        flex.AddChild(first); flex.AddChild(second);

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
        root.AddChild(flex);
        var first = FlexItem(30, 20);
        first.LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
        var second = FlexItem(30, 20);
        second.LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
        flex.AddChild(first); flex.AddChild(second);

        var result = Layout(root, 80, 100);

        Assert.That(Box(result, first).BorderBox.Height, Is.EqualTo(45));
        Assert.That(Box(result, second).BorderBox.Y, Is.EqualTo(55));
        Assert.That(Box(result, second).BorderBox.Height, Is.EqualTo(45));
    }

    [Test]
    public void NaturalStaticColumnInColumnUsesNaturalAndEmChildSizesAcrossWidthAndFontChanges()
    {
        var root = new UiRoot();
        var parent = Block();
        parent.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        parent.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        parent.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
        parent.LocalStyle.Set(StyleProperties.FontSize, 10d);
        var fields = Block();
        fields.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        fields.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        fields.LocalStyle.Set(LayoutProperties.FlexGrow, 0d);
        fields.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        fields.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Auto);
        root.AddChild(parent);
        parent.AddChild(fields);
        var first = Block();
        first.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Em(1.5));
        first.LocalStyle.Set(LayoutProperties.FlexGrow, 0d);
        first.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        var second = Block();
        second.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Em(2.4));
        second.LocalStyle.Set(LayoutProperties.FlexGrow, 0d);
        second.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        fields.AddChild(first);
        fields.AddChild(second);

        var wide = Layout(root, 120);
        Assert.That(Box(wide, parent).BorderBox.Width, Is.EqualTo(120));
        Assert.That(Box(wide, fields).BorderBox.Height, Is.EqualTo(39).Within(0.0001));
        Assert.That(Box(wide, first).BorderBox.Height, Is.EqualTo(15).Within(0.0001));
        Assert.That(Box(wide, second).BorderBox.Y - Box(wide, fields).BorderBox.Y, Is.EqualTo(15).Within(0.0001));

        var narrow = Layout(root, 60);
        Assert.That(Box(narrow, fields).BorderBox.Width, Is.EqualTo(60));
        Assert.That(Box(narrow, fields).BorderBox.Height, Is.EqualTo(39).Within(0.0001));

        parent.LocalStyle.Set(StyleProperties.FontSize, 16d);
        var largerFont = Layout(root, 60);
        Assert.That(Box(largerFont, fields).BorderBox.Height, Is.EqualTo(62.4).Within(0.0001));
        Assert.That(Box(largerFont, first).BorderBox.Height, Is.EqualTo(24).Within(0.0001));
        Assert.That(Box(largerFont, second).BorderBox.Y - Box(largerFont, fields).BorderBox.Y, Is.EqualTo(24).Within(0.0001));
    }

    [TestCase(FlexDirection.Column, 0, 46, 92)]
    [TestCase(FlexDirection.ColumnReverse, 92, 46, 0)]
    public void AutoHeightColumnAcceptsFixedHeightDefaultShrinkItems(FlexDirection direction,
        double firstTop, double secondTop, double thirdTop)
    {
        var root = new UiRoot();
        var column = Flex(190);
        column.LocalStyle.Set(LayoutProperties.Direction, direction);
        column.LocalStyle.Set(LayoutProperties.RowGap, 6d);
        root.AddChild(column);
        var first = Block(height: 34);
        var second = Block(height: 34);
        var third = Block(height: 34);
        foreach (var child in new[] { first, second, third })
            child.LocalStyle.Set(LayoutProperties.MarginBottom, 6d);
        column.AddChild(first);
        column.AddChild(second);
        column.AddChild(third);

        var result = Layout(root, 190);

        Assert.That(Box(result, column).BorderBox.Height, Is.EqualTo(132));
        Assert.That(Box(result, first).BorderBox.Y, Is.EqualTo(firstTop));
        Assert.That(Box(result, second).BorderBox.Y, Is.EqualTo(secondTop));
        Assert.That(Box(result, third).BorderBox.Y, Is.EqualTo(thirdTop));
    }

    [Test]
    public void AutoHeightColumnUsesPixelEmAndRemItemHeightsIncludingBoxEdges()
    {
        var root = new UiRoot();
        root.LocalStyle.Set(StyleProperties.FontSize, 10d);
        var column = Flex(100);
        column.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        column.LocalStyle.Set(LayoutProperties.RowGap, 5d);
        root.AddChild(column);
        var pixels = Block();
        pixels.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
        pixels.LocalStyle.Set(LayoutProperties.PaddingTop, 2d);
        pixels.LocalStyle.Set(LayoutProperties.PaddingBottom, 2d);
        pixels.LocalStyle.Set(LayoutProperties.BorderTopWidth, LayoutLength.Pixels(1));
        pixels.LocalStyle.Set(LayoutProperties.BorderBottomWidth, LayoutLength.Pixels(1));
        pixels.LocalStyle.Set(LayoutProperties.BorderTopStyle, LayoutBorderStyle.Solid);
        pixels.LocalStyle.Set(LayoutProperties.BorderBottomStyle, LayoutBorderStyle.Solid);
        pixels.LocalStyle.Set(LayoutProperties.MarginTop, 1d);
        pixels.LocalStyle.Set(LayoutProperties.MarginBottom, 3d);
        var em = Block();
        em.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Em(2));
        var rem = Block();
        rem.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Rem(3));
        column.AddChild(pixels);
        column.AddChild(em);
        column.AddChild(rem);

        var result = Layout(root, 100);

        Assert.That(Box(result, pixels).BorderBox.Height, Is.EqualTo(26));
        Assert.That(Box(result, em).BorderBox.Height, Is.EqualTo(20));
        Assert.That(Box(result, rem).BorderBox.Height, Is.EqualTo(30));
        Assert.That(Box(result, em).BorderBox.Y, Is.EqualTo(35));
        Assert.That(Box(result, rem).BorderBox.Y, Is.EqualTo(60));
        Assert.That(Box(result, column).BorderBox.Height, Is.EqualTo(90));
    }

    [Test]
    public void AutoHeightColumnShrinksFixedHeightItemsUnderMaximumAndRestoresNaturalSizes()
    {
        var root = new UiRoot();
        var column = Flex(100);
        column.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        column.LocalStyle.Set(LayoutProperties.MaxHeight, LayoutLength.Pixels(50));
        root.AddChild(column);
        var first = Block(height: 60);
        var second = Block(height: 40);
        first.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        second.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        column.AddChild(first);
        column.AddChild(second);

        var constrained = Layout(root, 100);
        Assert.That(Box(constrained, column).BorderBox.Height, Is.EqualTo(50));
        Assert.That(Box(constrained, first).BorderBox.Height, Is.EqualTo(30));
        Assert.That(Box(constrained, second).BorderBox.Height, Is.EqualTo(20));

        first.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(35));
        var minimum = Layout(root, 100);
        Assert.That(Box(minimum, first).BorderBox.Height, Is.EqualTo(35));
        Assert.That(Box(minimum, second).BorderBox.Height, Is.EqualTo(15));

        column.LocalStyle.Clear(LayoutProperties.MaxHeight);
        var natural = Layout(root, 100);
        Assert.That(Box(natural, column).BorderBox.Height, Is.EqualTo(100));
        Assert.That(Box(natural, first).BorderBox.Height, Is.EqualTo(60));
        Assert.That(Box(natural, second).BorderBox.Height, Is.EqualTo(40));
    }

    [Test]
    public void AutoHeightColumnDistributesMinHeightGrowthOnlyToGrowingItems()
    {
        var root = new UiRoot();
        var column = Flex(100);
        column.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        column.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(100));
        root.AddChild(column);
        var growing = Block(height: 20);
        growing.LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
        var fixedSize = Block(height: 20);
        column.AddChild(growing);
        column.AddChild(fixedSize);

        var withGrowth = Layout(root, 100);
        Assert.That(Box(withGrowth, column).BorderBox.Height, Is.EqualTo(100));
        Assert.That(Box(withGrowth, growing).BorderBox.Height, Is.EqualTo(80));
        Assert.That(Box(withGrowth, fixedSize).BorderBox.Height, Is.EqualTo(20));

        growing.LocalStyle.Set(LayoutProperties.FlexGrow, 0d);
        var withoutGrowth = Layout(root, 100);
        Assert.That(Box(withoutGrowth, column).BorderBox.Height, Is.EqualTo(100));
        Assert.That(Box(withoutGrowth, growing).BorderBox.Height, Is.EqualTo(20));
        Assert.That(Box(withoutGrowth, fixedSize).BorderBox.Height, Is.EqualTo(20));
    }

    [Test]
    public void AutoHeightColumnTreatsIndefinitePercentageHeightAndBasisAsContent()
    {
        var root = new UiRoot();
        var column = Flex(100);
        column.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        root.AddChild(column);
        var child = Block();
        child.AddChild(Block(height: 34));
        column.AddChild(child);

        child.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Percentage(50));
        var percentageHeight = Layout(root, 100);
        Assert.That(Box(percentageHeight, child).BorderBox.Height, Is.EqualTo(34));

        child.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Percentage(50));
        var percentageBasis = Layout(root, 100);
        Assert.That(Box(percentageBasis, child).BorderBox.Height, Is.EqualTo(34));

        child.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(0));
        child.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        var zeroBasis = Layout(root, 100);
        Assert.That(Box(zeroBasis, child).BorderBox.Height, Is.Zero);

        child.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(34));
        child.LocalStyle.Clear(LayoutProperties.FlexBasis);
        child.LocalStyle.Clear(LayoutProperties.MinHeight);
        var recovered = Layout(root, 100);
        Assert.That(Box(recovered, column).BorderBox.Height, Is.EqualTo(34));
        Assert.That(Box(recovered, child).BorderBox.Height, Is.EqualTo(34));

        child.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Percentage(50));
        LayoutValidationException minimumError = Assert.Throws<LayoutValidationException>(() => Layout(root, 100))!;
        Assert.That(minimumError.Message, Does.Contain("property 'min-height'"));
        child.LocalStyle.Clear(LayoutProperties.MinHeight);

        child.LocalStyle.Set(LayoutProperties.MaxHeight, LayoutLength.Percentage(50));
        LayoutValidationException maximumError = Assert.Throws<LayoutValidationException>(() => Layout(root, 100))!;
        Assert.That(maximumError.Message, Does.Contain("property 'max-height'"));
    }

    [Test]
    public void FixedColumnSizingKeepsMinimumAndMaximumWhenItsHeightChanges()
    {
        var root = new UiRoot();
        var column = Flex(100, 100);
        column.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        var capped = Block(height: 60);
        capped.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        capped.LocalStyle.Set(LayoutProperties.MaxHeight, LayoutLength.Pixels(40));
        var flexible = Block(height: 60);
        flexible.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        column.AddChild(capped);
        column.AddChild(flexible);
        root.AddChild(column);

        BlockLayoutResult first = Layout(root, 100, 100);

        Assert.That(Box(first, capped).BorderBox, Is.EqualTo(new LogicalBounds(0, 0, 100, 40)));
        Assert.That(Box(first, flexible).BorderBox, Is.EqualTo(new LogicalBounds(0, 40, 100, 60)));

        column.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(80));
        BlockLayoutResult resized = Layout(root, 100, 100);

        Assert.That(Box(resized, capped).BorderBox, Is.EqualTo(new LogicalBounds(0, 0, 100, 40)));
        Assert.That(Box(resized, flexible).BorderBox, Is.EqualTo(new LogicalBounds(0, 40, 100, 40)));
    }

    [Test]
    public void BaselineFlexRowsAlignPaddedTextAndTextlessControlsPerWrappedLine()
    {
        static double BaselineAt(LayoutBox box, double lineBaseline) => box.ContentBox.Y + lineBaseline;

        var root = new UiRoot();
        var row = Flex(300);
        row.LocalStyle.Set(LayoutProperties.AlignItems, FlexAlignItems.Baseline);
        root.AddChild(row);

        var smallLabel = new Label { Text = "small" };
        smallLabel.LocalStyle.Set(StyleProperties.FontSize, 10d);
        smallLabel.LocalStyle.Set(LayoutProperties.PaddingTop, 3d);
        smallLabel.LocalStyle.Set(LayoutProperties.PaddingBottom, 2d);
        var largeButton = new Button("large");
        largeButton.LocalStyle.Set(StyleProperties.FontSize, 20d);
        largeButton.LocalStyle.Set(LayoutProperties.PaddingTop, 2d);
        var textBox = new TextBox();
        textBox.LocalStyle.Set(StyleProperties.FontSize, 14d);
        textBox.LocalStyle.Set(LayoutProperties.PaddingTop, 4d);
        textBox.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(30));
        var emptyButton = new Button("");
        emptyButton.LocalStyle.Set(LayoutProperties.MarginTop, 2d);
        emptyButton.LocalStyle.Set(LayoutProperties.PaddingTop, 3d);
        row.AddChild(smallLabel);
        row.AddChild(largeButton);
        row.AddChild(textBox);
        row.AddChild(emptyButton);

        BlockLayoutResult result = Layout(root, 300, MeasureWithBaselines);
        LayoutBox smallBox = Box(result, smallLabel), largeBox = Box(result, largeButton), textBoxBounds = Box(result, textBox);
        double smallBaseline = BaselineAt(smallBox, 7);
        double largeBaseline = BaselineAt(largeBox, (largeBox.ContentBox.Height - 20) / 2 + 16);
        double textBaseline = BaselineAt(textBoxBounds, (textBoxBounds.ContentBox.Height - 14) / 2 + 11.2);
        Assert.That(smallBaseline, Is.EqualTo(largeBaseline).Within(0.001));
        Assert.That(textBaseline, Is.EqualTo(largeBaseline).Within(0.001));
        Assert.That(Box(result, emptyButton).BorderBox.Bottom, Is.EqualTo(largeBaseline).Within(0.001));

        emptyButton.LocalStyle.SetSpacing(LayoutProperties.MarginTop, LayoutLength.Auto);
        BlockLayoutResult autoMarginResult = Layout(root, 300, MeasureWithBaselines);
        Assert.That(Box(autoMarginResult, emptyButton).BorderBox.Bottom,
            Is.EqualTo(Box(autoMarginResult, row).ContentBox.Height).Within(0.001));

        var centredRoot = new UiRoot();
        var centred = Flex(200);
        centred.LocalStyle.Set(LayoutProperties.AlignItems, FlexAlignItems.Center);
        var shortCentred = new Label { Text = "short" };
        shortCentred.LocalStyle.Set(StyleProperties.FontSize, 10d);
        var tallCentred = new Label { Text = "tall" };
        tallCentred.LocalStyle.Set(StyleProperties.FontSize, 20d);
        centred.AddChild(shortCentred);
        centred.AddChild(tallCentred);
        centredRoot.AddChild(centred);
        BlockLayoutResult centredResult = Layout(centredRoot, 200, MeasureWithBaselines);
        Assert.That(Box(centredResult, shortCentred).BorderBox.Y,
            Is.EqualTo(Box(centredResult, tallCentred).BorderBox.Y + 5).Within(0.001));

        var wrappedRoot = new UiRoot();
        var wrapped = Flex(110);
        wrapped.LocalStyle.Set(LayoutProperties.Wrap, FlexWrap.Wrap);
        wrapped.LocalStyle.Set(LayoutProperties.AlignItems, FlexAlignItems.Baseline);
        wrappedRoot.AddChild(wrapped);
        var labels = new[] { new Label { Text = "one" }, new Label { Text = "two" },
            new Label { Text = "three" }, new Label { Text = "four" } };
        double[] sizes = [10, 20, 12, 18];
        for (int index = 0; index < labels.Length; index++)
        {
            labels[index].LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(50));
            labels[index].LocalStyle.Set(StyleProperties.FontSize, sizes[index]);
            wrapped.AddChild(labels[index]);
        }

        BlockLayoutResult wrappedResult = Layout(wrappedRoot, 110, MeasureWithBaselines);
        double firstLineBaseline = Box(wrappedResult, labels[0]).ContentBox.Y + sizes[0] * 0.7;
        Assert.That(Box(wrappedResult, labels[1]).ContentBox.Y + sizes[1] * 0.7,
            Is.EqualTo(firstLineBaseline).Within(0.001));
        double secondLineBaseline = Box(wrappedResult, labels[2]).ContentBox.Y + sizes[2] * 0.7;
        Assert.That(Box(wrappedResult, labels[3]).ContentBox.Y + sizes[3] * 0.7,
            Is.EqualTo(secondLineBaseline).Within(0.001));
        Assert.That(secondLineBaseline, Is.GreaterThan(firstLineBaseline));

        wrapped.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(99));
        BlockLayoutResult resizedWrapped = Layout(wrappedRoot, 110, MeasureWithBaselines);
        Assert.That(Box(resizedWrapped, labels[0]).BorderBox.Width, Is.EqualTo(50));
        Assert.That(Box(resizedWrapped, labels[1]).BorderBox.Y,
            Is.GreaterThan(Box(resizedWrapped, labels[0]).BorderBox.Y));
        Assert.That(Box(resizedWrapped, labels[2]).BorderBox.Y,
            Is.GreaterThan(Box(resizedWrapped, labels[1]).BorderBox.Y));

        wrapped.LocalStyle.Clear(LayoutProperties.Width);

        LayoutBox firstSmallBefore = Box(wrappedResult, labels[0]);
        LayoutBox firstLargeBefore = Box(wrappedResult, labels[1]);
        sizes[2] = 20;
        labels[2].LocalStyle.Set(StyleProperties.FontSize, sizes[2]);

        BlockLayoutResult tallerSecondLine = Layout(wrappedRoot, 110, MeasureWithBaselines);
        Assert.That(Box(tallerSecondLine, labels[0]).BorderBox, Is.EqualTo(firstSmallBefore.BorderBox));
        Assert.That(Box(tallerSecondLine, labels[1]).BorderBox, Is.EqualTo(firstLargeBefore.BorderBox));

        double tallerSecondLineBaseline = Box(tallerSecondLine, labels[2]).ContentBox.Y + sizes[2] * 0.7;
        Assert.That(tallerSecondLineBaseline, Is.GreaterThan(secondLineBaseline));
        Assert.That(Box(tallerSecondLine, labels[3]).ContentBox.Y + sizes[3] * 0.7,
            Is.EqualTo(tallerSecondLineBaseline).Within(0.001));

        double firstLineBottom = Math.Max(firstSmallBefore.BorderBox.Bottom, firstLargeBefore.BorderBox.Bottom);
        double secondLineTop = Math.Min(Box(tallerSecondLine, labels[2]).BorderBox.Y,
            Box(tallerSecondLine, labels[3]).BorderBox.Y);
        Assert.That(secondLineTop, Is.GreaterThanOrEqualTo(firstLineBottom));

        LogicalBounds lineContent = Box(tallerSecondLine, wrapped).ContentBox;
        foreach (Label label in new[] { labels[2], labels[3] })
        {
            LogicalBounds content = Box(tallerSecondLine, label).ContentBox;
            Assert.That(content.Y, Is.GreaterThanOrEqualTo(lineContent.Y));
            Assert.That(content.Bottom, Is.LessThanOrEqualTo(lineContent.Bottom));
        }
    }

    [Test]
    public void Derived_label_returning_its_base_measurement_keeps_stock_baseline_without_measuring_twice()
    {
        var root = new UiRoot();
        var row = Flex(240);
        row.LocalStyle.Set(LayoutProperties.AlignItems, FlexAlignItems.Baseline);
        root.AddChild(row);

        var stock = new Label { Text = "first" };
        var derived = new BaseReturningLabel { Text = "other" };
        var taller = new Label { Text = "taller" };
        foreach (Label label in new[] { stock, derived })
        {
            label.LocalStyle.Set(StyleProperties.FontSize, 14d);
            label.LocalStyle.Set(LayoutProperties.PaddingTop, 5d);
            label.LocalStyle.Set(LayoutProperties.PaddingBottom, 7d);
            row.AddChild(label);
        }
        taller.LocalStyle.Set(StyleProperties.FontSize, 22d);
        taller.LocalStyle.Set(LayoutProperties.PaddingTop, 2d);
        row.AddChild(taller);

        var stockOnlyRow = Flex(240);
        stockOnlyRow.LocalStyle.Set(LayoutProperties.AlignItems, FlexAlignItems.Baseline);
        root.AddChild(stockOnlyRow);
        var stockOnlyFirst = new Label { Text = "delta" };
        var stockOnlySecond = new Label { Text = "gamma" };
        foreach (Label label in new[] { stockOnlyFirst, stockOnlySecond })
        {
            label.LocalStyle.Set(StyleProperties.FontSize, 14d);
            label.LocalStyle.Set(LayoutProperties.PaddingTop, 5d);
            label.LocalStyle.Set(LayoutProperties.PaddingBottom, 7d);
            stockOnlyRow.AddChild(label);
        }
        var stockOnlyTaller = new Label { Text = "larger" };
        stockOnlyTaller.LocalStyle.Set(StyleProperties.FontSize, 22d);
        stockOnlyTaller.LocalStyle.Set(LayoutProperties.PaddingTop, 2d);
        stockOnlyRow.AddChild(stockOnlyTaller);

        var measureCalls = new Dictionary<(string Text, bool IncludeBaseline), int>();
        TextContentMetrics Measure(string text, string? family, double size, bool wrap,
            FontWeight weight = default, object? requestIdentity = null, bool includeBaseline = false,
            TextSpacing spacing = default)
        {
            var key = (text, includeBaseline);
            measureCalls[key] = measureCalls.GetValueOrDefault(key) + 1;
            return MeasureWithBaselines(text, family, size, wrap, weight, requestIdentity, includeBaseline, spacing);
        }

        BlockLayoutResult result = Layout(root, 240, Measure);
        LayoutBox stockBox = Box(result, stock);
        LayoutBox derivedBox = Box(result, derived);
        LayoutBox rowBox = Box(result, row);
        LayoutBox stockOnlyRowBox = Box(result, stockOnlyRow);
        double stockBaseline = stockBox.ContentBox.Y + 14 * 0.7;
        double derivedBaseline = derivedBox.ContentBox.Y + 14 * 0.7;

        Assert.That(derivedBox.BorderBox.Y, Is.EqualTo(stockBox.BorderBox.Y).Within(0.001));
        Assert.That(derivedBox.BorderBox.Width, Is.EqualTo(stockBox.BorderBox.Width));
        Assert.That(derivedBox.BorderBox.Height, Is.EqualTo(stockBox.BorderBox.Height));
        Assert.That(derivedBaseline, Is.EqualTo(stockBaseline).Within(0.001));
        Assert.That(stockBaseline, Is.LessThan(stockBox.BorderBox.Bottom));
        Assert.That(rowBox.ContentBox.Height, Is.EqualTo(stockOnlyRowBox.ContentBox.Height).Within(0.001));
        Assert.That(derivedBox.BorderBox.Y - rowBox.BorderBox.Y,
            Is.EqualTo(Box(result, stockOnlySecond).BorderBox.Y - stockOnlyRowBox.BorderBox.Y).Within(0.001));
        Assert.That(measureCalls[("other", true)], Is.EqualTo(measureCalls[("first", true)]),
            "Returning BaseMeasurement must not prepare stock text a second time.");
        Assert.That(measureCalls[("other", false)], Is.EqualTo(measureCalls[("first", false)]),
            "Intrinsic width requests must remain equivalent to stock measurement.");
        Assert.That(measureCalls[("other", true)], Is.EqualTo(1));
        Assert.That(measureCalls[("other", false)], Is.EqualTo(1));
    }

    [Test]
    public void Custom_label_measurements_keep_changed_dimensions_and_do_not_prepare_an_unused_base()
    {
        var root = new UiRoot();
        var row = Flex(240);
        row.LocalStyle.Set(LayoutProperties.AlignItems, FlexAlignItems.Baseline);
        root.AddChild(row);

        var stock = new Label { Text = "stock" };
        var changed = new ChangedBaseLabel { Text = "change" };
        foreach (Label label in new[] { stock, changed })
        {
            label.LocalStyle.Set(StyleProperties.FontSize, 14d);
            label.LocalStyle.Set(LayoutProperties.PaddingTop, 5d);
            label.LocalStyle.Set(LayoutProperties.PaddingBottom, 7d);
            row.AddChild(label);
        }

        var independent = new IndependentMeasurementLabel { Text = "unused" };
        row.AddChild(independent);

        var measureCalls = new Dictionary<(string Text, bool IncludeBaseline), int>();
        TextContentMetrics Measure(string text, string? family, double size, bool wrap,
            FontWeight weight = default, object? requestIdentity = null, bool includeBaseline = false,
            TextSpacing spacing = default)
        {
            var key = (text, includeBaseline);
            measureCalls[key] = measureCalls.GetValueOrDefault(key) + 1;
            return MeasureWithBaselines(text, family, size, wrap, weight, requestIdentity, includeBaseline, spacing);
        }

        BlockLayoutResult result = Layout(root, 240, Measure);

        Assert.That(Box(result, changed).BorderBox.Height,
            Is.EqualTo(Box(result, stock).BorderBox.Height + 4).Within(0.001));
        Assert.That(Box(result, independent).BorderBox.Height, Is.EqualTo(30));
        Assert.That(measureCalls[("change", true)], Is.EqualTo(1));
        Assert.That(measureCalls.ContainsKey(("unused", true)), Is.False,
            "A custom measurement that does not request BaseMeasurement must not prepare stock text.");
    }

    [Test]
    public void AutoWidthNoWrapToolbarsFitTheirContentsInsideAColumn()
    {
        var root = new UiRoot();
        var column = Flex(240);
        column.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        column.LocalStyle.Set(LayoutProperties.AlignItems, FlexAlignItems.FlexStart);
        root.AddChild(column);

        UiElement Toolbar(string captionText, string actionText)
        {
            var toolbar = Flex(240, 40);
            toolbar.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
            toolbar.LocalStyle.Set(LayoutProperties.AlignSelf, FlexAlignSelf.Center);
            toolbar.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
            toolbar.LocalStyle.Set(LayoutProperties.Wrap, FlexWrap.NoWrap);
            toolbar.LocalStyle.Set(LayoutProperties.ColumnGap, 4d);
            toolbar.AddChild(new Label { Text = captionText });
            toolbar.AddChild(new Button { Caption = actionText });
            return toolbar;
        }

        var shortToolbar = Toolbar("Run", "Open");
        var longToolbar = Toolbar("Choose a longer section", "Save");
        column.AddChild(shortToolbar);
        column.AddChild(longToolbar);

        var result = Layout(root, 240, MeasureWords);

        Assert.That(Box(result, shortToolbar).BorderBox.Width, Is.LessThan(Box(result, longToolbar).BorderBox.Width));
        Assert.That(Box(result, shortToolbar).BorderBox.X,
            Is.EqualTo((240 - Box(result, shortToolbar).BorderBox.Width) / 2).Within(0.001));
        Assert.That(Box(result, longToolbar).BorderBox.X,
            Is.EqualTo((240 - Box(result, longToolbar).BorderBox.Width) / 2).Within(0.001));
        Assert.That(Box(result, column).BorderBox.Height, Is.EqualTo(80));
    }

    [Test]
    public void AutoWidthNoWrapColumnFitsItsWidestChild()
    {
        var root = new UiRoot();
        var parent = Flex(240);
        parent.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        parent.LocalStyle.Set(LayoutProperties.AlignItems, FlexAlignItems.FlexStart);
        root.AddChild(parent);

        var fields = Flex(240, 80);
        fields.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        fields.LocalStyle.Set(LayoutProperties.AlignSelf, FlexAlignSelf.Center);
        fields.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        fields.LocalStyle.Set(LayoutProperties.Wrap, FlexWrap.NoWrap);
        fields.AddChild(new Label { Text = "Run" });
        var action = new Button { Caption = "Longer action" };
        fields.AddChild(action);
        parent.AddChild(fields);
        var following = Block(height: 10);
        parent.AddChild(following);

        var result = Layout(root, 240, MeasureWords);

        Assert.That(Box(result, fields).BorderBox.Width, Is.EqualTo(Box(result, action).MarginBox.Width).Within(0.001));
        Assert.That(Box(result, fields).BorderBox.X,
            Is.EqualTo((240 - Box(result, fields).BorderBox.Width) / 2).Within(0.001));
        Assert.That(Box(result, fields).BorderBox.Height, Is.EqualTo(80));
        Assert.That(Box(result, following).BorderBox.Y, Is.EqualTo(80));

        parent.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        var narrow = Layout(root, 100, MeasureWords);
        double narrowFieldsWidth = Box(narrow, action).MarginBox.Width;
        Assert.That(Box(narrow, fields).BorderBox.Width, Is.EqualTo(narrowFieldsWidth).Within(0.001));
        Assert.That(narrowFieldsWidth, Is.GreaterThan(100));
        Assert.That(Box(narrow, fields).BorderBox.X,
            Is.EqualTo((100 - narrowFieldsWidth) / 2).Within(0.001));
        Assert.That(Box(narrow, following).BorderBox.Y, Is.EqualTo(80));

        parent.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(240));
        var expanded = Layout(root, 240, MeasureWords);
        Assert.That(Box(expanded, fields).BorderBox.Width, Is.EqualTo(narrowFieldsWidth).Within(0.001));
        Assert.That(Box(expanded, fields).BorderBox.X,
            Is.EqualTo((240 - narrowFieldsWidth) / 2).Within(0.001));
        Assert.That(Box(expanded, following).BorderBox.Y, Is.EqualTo(80));

        parent.LocalStyle.Set(LayoutProperties.AlignItems, FlexAlignItems.Stretch);
        fields.LocalStyle.Set(LayoutProperties.AlignSelf, FlexAlignSelf.Stretch);
        fields.LocalStyle.SetSpacing(LayoutProperties.MarginLeft, LayoutLength.Auto);
        var rightAligned = Layout(root, 240, MeasureWords);
        Assert.That(Box(rightAligned, fields).BorderBox.Width, Is.EqualTo(narrowFieldsWidth).Within(0.001));
        Assert.That(Box(rightAligned, fields).BorderBox.X, Is.EqualTo(240 - narrowFieldsWidth).Within(0.001));
    }

    [Test]
    public void NaturalStaticColumnTreatsDescendantPercentageHeightAsAuto()
    {
        var root = new UiRoot();
        var parent = Flex(100);
        parent.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        root.AddChild(parent);
        var fields = Block();
        fields.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        fields.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        fields.LocalStyle.Set(LayoutProperties.FlexGrow, 0d);
        fields.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        fields.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Auto);
        parent.AddChild(fields);
        var field = Block(height: 20);
        field.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        fields.AddChild(field);
        var percentage = Block();
        percentage.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Percentage(50));
        fields.AddChild(percentage);
        var calculatedPercentage = Block();
        calculatedPercentage.LocalStyle.Set(LayoutProperties.Height,
            LayoutLength.Calc(pixels: -48, percentage: 50));
        fields.AddChild(calculatedPercentage);
        var calculatedBasis = Block();
        calculatedBasis.LocalStyle.Set(LayoutProperties.FlexBasis,
            LayoutLength.Calc(pixels: -10, percentage: 50));
        fields.AddChild(calculatedBasis);

        var unresolved = Layout(root, 100);
        Assert.That(Box(unresolved, fields).BorderBox.Height, Is.EqualTo(20));
        Assert.That(Box(unresolved, percentage).BorderBox.Height, Is.Zero);
        Assert.That(Box(unresolved, calculatedPercentage).BorderBox.Height, Is.Zero);
        Assert.That(Box(unresolved, calculatedBasis).BorderBox.Height, Is.Zero);

        calculatedBasis.LocalStyle.Set(LayoutProperties.MinHeight,
            LayoutLength.Calc(pixels: -10, percentage: 50));
        Assert.Throws<LayoutValidationException>(() => Layout(root, 100));
        calculatedBasis.LocalStyle.Clear(LayoutProperties.MinHeight);

        percentage.LocalStyle.Clear(LayoutProperties.Height);
        var recovered = Layout(root, 100);
        Assert.That(Box(recovered, fields).BorderBox.Height, Is.EqualTo(20));
        Assert.That(Box(recovered, field).BorderBox.Height, Is.EqualTo(20));
    }

    [Test]
    public void NaturalStaticColumnCountsDirectlyAllocatedFixedRowsAndReturnsSpaceWhenHidden()
    {
        var root = new UiRoot();
        var parent = Flex(120, 180);
        parent.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        parent.LocalStyle.Set(LayoutProperties.RowGap, 0d);
        root.AddChild(parent);

        var bar = Flex(120);
        bar.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        bar.LocalStyle.Set(LayoutProperties.RowGap, 2d);
        bar.LocalStyle.Set(LayoutProperties.PaddingTop, 2d);
        bar.LocalStyle.Set(LayoutProperties.PaddingBottom, 2d);
        bar.LocalStyle.Set(LayoutProperties.FlexGrow, 0d);
        bar.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        var first = FixedRow(useHeight: false);
        var second = FixedRow(useHeight: true);
        var third = FixedRow(useHeight: false);
        third.Id = "replace-row";
        third.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
        bar.AddChild(first);
        bar.AddChild(second);
        bar.AddChild(third);
        var sibling = Block();
        sibling.LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
        sibling.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(0));
        sibling.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        parent.AddChild(bar);
        parent.AddChild(sibling);

        var hidden = Layout(root, 120, 180);
        Assert.That(Box(hidden, bar).BorderBox.Height, Is.EqualTo(70));
        Assert.That(Box(hidden, first).BorderBox.Height, Is.EqualTo(32));
        Assert.That(Box(hidden, second).BorderBox.Height, Is.EqualTo(32));
        Assert.That(Box(hidden, (UiElement)first.Children[0]).BorderBox.Height, Is.EqualTo(16));
        Assert.That(hidden.TryGetBounds(third, out _), Is.False);
        Assert.That(Box(hidden, sibling).BorderBox.Y, Is.EqualTo(70));
        Assert.That(Box(hidden, sibling).BorderBox.Height, Is.EqualTo(110));

        third.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        var visible = Layout(root, 120, 180);
        Assert.That(Box(visible, bar).BorderBox.Height, Is.EqualTo(104));
        Assert.That(Box(visible, first).BorderBox.Y, Is.EqualTo(2));
        Assert.That(Box(visible, second).BorderBox.Y, Is.EqualTo(36));
        Assert.That(Box(visible, third).BorderBox.Y, Is.EqualTo(70));
        Assert.That(Box(visible, first).BorderBox.Height, Is.EqualTo(32));
        Assert.That(Box(visible, second).BorderBox.Height, Is.EqualTo(32));
        Assert.That(Box(visible, third).BorderBox.Height, Is.EqualTo(32));
        Assert.That(Box(visible, sibling).BorderBox.Y, Is.EqualTo(104));
        Assert.That(Box(visible, sibling).BorderBox.Height, Is.EqualTo(76));

        third.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
        var hiddenAgain = Layout(root, 120, 180);
        Assert.That(Box(hiddenAgain, bar).BorderBox.Height, Is.EqualTo(70));
        Assert.That(hiddenAgain.TryGetBounds(third, out _), Is.False);
        Assert.That(Box(hiddenAgain, sibling).BorderBox.Y, Is.EqualTo(70));
        Assert.That(Box(hiddenAgain, sibling).BorderBox.Height, Is.EqualTo(110));

        bar.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
        var noBar = Layout(root, 120, 180);
        Assert.That(noBar.TryGetBounds(bar, out _), Is.False);
        Assert.That(Box(noBar, sibling).BorderBox.Y, Is.EqualTo(0));
        Assert.That(Box(noBar, sibling).BorderBox.Height, Is.EqualTo(180));

        bar.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        first.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Percentage(50));
        var percentageRowChild = Layout(root, 120, 180);
        Assert.That(Box(percentageRowChild, first).BorderBox.Height, Is.EqualTo(32));
        Assert.That(Box(percentageRowChild, (UiElement)first.Children[0]).BorderBox.Height, Is.EqualTo(16));
        Assert.That(Box(percentageRowChild, bar).BorderBox.Height, Is.EqualTo(70));
    }

    [Test]
    public void AutoHeightColumnUsesWrappedRowNaturalHeightAcrossWidthChanges()
    {
        var root = new UiRoot();
        var column = Flex(124);
        column.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        column.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(80));
        root.AddChild(column);

        var header = Flex(124);
        header.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        header.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        header.LocalStyle.Set(LayoutProperties.Wrap, FlexWrap.Wrap);
        header.LocalStyle.Set(LayoutProperties.ColumnGap, 4d);
        header.LocalStyle.Set(LayoutProperties.RowGap, 6d);
        var first = Block(width: 60, height: 20);
        var second = Block(width: 60, height: 30);
        column.AddChild(header);
        header.AddChild(first);
        header.AddChild(second);
        var following = Block(height: 10);
        column.AddChild(following);

        var wide = Layout(root, 124, 200);
        Assert.That(Box(wide, column).BorderBox.Height, Is.EqualTo(80));
        Assert.That(Box(wide, header).BorderBox.Height, Is.EqualTo(30));
        Assert.That(Box(wide, second).BorderBox.Y, Is.EqualTo(0));
        Assert.That(Box(wide, following).BorderBox.Y, Is.EqualTo(30));

        header.LocalStyle.Set(LayoutProperties.AlignSelf, FlexAlignSelf.FlexStart);
        LayoutValidationException widthError = Assert.Throws<LayoutValidationException>(() => Layout(root, 124, 200))!;
        Assert.That(widthError.Message, Does.Contain("stretch or definite numeric width"));
        Assert.That(widthError.Message, Does.Contain("property 'width'"));
        header.LocalStyle.Set(LayoutProperties.AlignSelf, FlexAlignSelf.Stretch);

        header.LocalStyle.Set(LayoutProperties.MaxHeight, LayoutLength.Pixels(20));
        var capped = Layout(root, 124, 200);
        Assert.That(Box(capped, header).BorderBox.Height, Is.EqualTo(20));
        Assert.That(Box(capped, following).BorderBox.Y, Is.EqualTo(20));
        header.LocalStyle.Set(LayoutProperties.MaxHeight, LayoutLength.None);

        column.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(123));
        var narrow = Layout(root, 124, 200);
        Assert.That(Box(narrow, header).BorderBox.Height, Is.EqualTo(56));
        Assert.That(Box(narrow, first).BorderBox.Y, Is.EqualTo(0));
        Assert.That(Box(narrow, second).BorderBox.Y, Is.EqualTo(26));
        Assert.That(Box(narrow, following).BorderBox.Y, Is.EqualTo(56));

        column.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(124));
        var wideAgain = Layout(root, 124, 200);
        Assert.That(Box(wideAgain, header).BorderBox.Height, Is.EqualTo(30));
        Assert.That(Box(wideAgain, following).BorderBox.Y, Is.EqualTo(30));

        second.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
        var oneChild = Layout(root, 124, 200);
        Assert.That(Box(oneChild, header).BorderBox.Height, Is.EqualTo(20));
        Assert.That(oneChild.TryGetBounds(second, out _), Is.False);
        Assert.That(Box(oneChild, following).BorderBox.Y, Is.EqualTo(20));

        first.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
        var empty = Layout(root, 124, 200);
        Assert.That(Box(empty, header).BorderBox.Height, Is.Zero);
        Assert.That(Box(empty, column).BorderBox.Height, Is.EqualTo(80));
        Assert.That(Box(empty, following).BorderBox.Y, Is.Zero);

        first.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        header.LocalStyle.Set(LayoutProperties.PaddingTop, 2d);
        header.LocalStyle.Set(LayoutProperties.PaddingBottom, 3d);
        var padded = Layout(root, 124, 200);
        Assert.That(Box(padded, header).BorderBox.Height, Is.EqualTo(25));
        Assert.That(Box(padded, first).BorderBox.Y, Is.EqualTo(2));
        Assert.That(Box(padded, following).BorderBox.Y, Is.EqualTo(25));
    }

    [Test]
    public void NestedNaturalColumnUsesWrappedRowsNaturalHeight()
    {
        var root = new UiRoot();
        var outer = Block(180);
        outer.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        outer.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        root.AddChild(outer);

        var column = Block();
        column.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        column.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        column.LocalStyle.Set(LayoutProperties.FlexShrink, 0);
        outer.AddChild(column);

        var tags = Block();
        tags.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        tags.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        tags.LocalStyle.Set(LayoutProperties.Wrap, FlexWrap.Wrap);
        tags.LocalStyle.Set(LayoutProperties.ColumnGap, 4d);
        tags.LocalStyle.Set(LayoutProperties.RowGap, 3d);
        tags.AddChild(Block(100, 20));
        tags.AddChild(Block(100, 20));
        column.AddChild(tags);

        var narrow = Layout(root, 180, 200);
        Assert.That(Box(narrow, tags).BorderBox, Is.EqualTo(new LogicalBounds(0, 0, 180, 43)));
        Assert.That(Box(narrow, column).BorderBox.Height, Is.EqualTo(43));

        outer.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(220));
        var wide = Layout(root, 220, 200);
        Assert.That(Box(wide, tags).BorderBox, Is.EqualTo(new LogicalBounds(0, 0, 220, 20)));
        Assert.That(Box(wide, column).BorderBox.Height, Is.EqualTo(20));

        tags.LocalStyle.Set(LayoutProperties.AlignSelf, FlexAlignSelf.FlexStart);
        LayoutValidationException widthError = Assert.Throws<LayoutValidationException>(() => Layout(root, 220, 200))!;
        Assert.That(widthError.Message, Does.Contain("stretch or definite numeric width"));
        Assert.That(widthError.Message, Does.Contain("property 'width'"));
    }

    [Test]
    public void NaturalFooterReflowsAtTheWrapBoundaryAndReturnsItsHeightToTheEditor()
    {
        var root = new UiRoot();
        var column = Flex(204, 120);
        column.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        root.AddChild(column);

        var editor = Block();
        editor.LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
        editor.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(0));
        editor.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        column.AddChild(editor);

        var footer = Block();
        footer.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        footer.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        column.AddChild(footer);

        var tags = Block();
        tags.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        tags.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        tags.LocalStyle.Set(LayoutProperties.Wrap, FlexWrap.Wrap);
        tags.LocalStyle.Set(LayoutProperties.ColumnGap, 4d);
        tags.LocalStyle.Set(LayoutProperties.RowGap, 3d);
        var first = Block(100, 20);
        var second = Block(100, 20);
        tags.AddChild(first);
        tags.AddChild(second);
        footer.AddChild(tags);

        var wide = Layout(root, 204, 120);
        Assert.That(Box(wide, editor).BorderBox, Is.EqualTo(new LogicalBounds(0, 0, 204, 100)));
        Assert.That(Box(wide, footer).BorderBox, Is.EqualTo(new LogicalBounds(0, 100, 204, 20)));
        Assert.That(Box(wide, tags).BorderBox, Is.EqualTo(new LogicalBounds(0, 100, 204, 20)));
        Assert.That(Box(wide, first).BorderBox, Is.EqualTo(new LogicalBounds(0, 100, 100, 20)));
        Assert.That(Box(wide, second).BorderBox, Is.EqualTo(new LogicalBounds(104, 100, 100, 20)));

        column.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(203));
        var narrow = Layout(root, 203, 120);
        Assert.That(Box(narrow, editor).BorderBox, Is.EqualTo(new LogicalBounds(0, 0, 203, 77)));
        Assert.That(Box(narrow, footer).BorderBox, Is.EqualTo(new LogicalBounds(0, 77, 203, 43)));
        Assert.That(Box(narrow, tags).BorderBox, Is.EqualTo(new LogicalBounds(0, 77, 203, 43)));
        Assert.That(Box(narrow, first).BorderBox, Is.EqualTo(new LogicalBounds(0, 77, 100, 20)));
        Assert.That(Box(narrow, second).BorderBox, Is.EqualTo(new LogicalBounds(0, 100, 100, 20)));

        column.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(204));
        var expanded = Layout(root, 204, 120);
        Assert.That(Box(expanded, editor).BorderBox, Is.EqualTo(new LogicalBounds(0, 0, 204, 100)));
        Assert.That(Box(expanded, footer).BorderBox, Is.EqualTo(new LogicalBounds(0, 100, 204, 20)));
        Assert.That(Box(expanded, tags).BorderBox, Is.EqualTo(new LogicalBounds(0, 100, 204, 20)));
        Assert.That(Box(expanded, second).BorderBox, Is.EqualTo(new LogicalBounds(104, 100, 100, 20)));
    }

    private static UiElement FixedRow(bool useHeight)
    {
        var row = Flex(120);
        row.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        if (useHeight)
            row.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        else
            row.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(32));
        row.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        row.LocalStyle.Set(LayoutProperties.FlexGrow, 0d);
        row.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        UiElement content = Block();
        content.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Percentage(50));
        row.AddChild(content);
        return row;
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
        root.AddChild(flex);
        var first = FlexItem(20, 60);
        var second = FlexItem(30, 50);
        var third = FlexItem(30, 40);
        flex.AddChild(first); flex.AddChild(second); flex.AddChild(third);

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
        root.AddChild(viewport);
        var content = Block(100);
        content.AddChild(Block(height: 80));
        viewport.AddChild(content);

        var result = Layout(root, 50, 40);

        Assert.That(result.TryGetClip(viewport, out var clip), Is.True);
        Assert.That(clip, Is.EqualTo(Box(result, viewport).ContentBox));
        Assert.That(result.TryGetScrollState(viewport, out var state), Is.True);
        Assert.That(state.ExtentX - state.Width, Is.EqualTo(50));
        Assert.That(state.ExtentY - state.Height, Is.EqualTo(40));
    }

    [Test]
    public void FileBrowserEntriesBandReservesItsOwnedScrollbarWithinTheCompiledAndAuthoredBandBox()
    {
        var root = new UiRoot();
        var host = Flex(240, 80);
        host.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        var entries = new ListBox();
        entries.ViewportStyle.Set(LayoutProperties.Height, LayoutLength.Percentage(100));
        for (int index = 0; index < 12; index++) entries.AddItem(new ListItem($"File {index:D2}"));
        var band = new FileBrowserEntriesBand(entries);
        host.AddChild(band);
        root.AddChild(host);
        ScrollViewport viewport = (ScrollViewport)entries.Children.Single();
        Assert.That(entries.OwnsViewport(viewport), Is.True);
        Assert.That(band.ScrollBar.Viewport, Is.SameAs(viewport));

        BlockLayoutResult Calculate()
        {
            new StyleResolver().Update(root);
            return BlockLayout.Calculate(root, new LogicalBounds(0, 0, 360, 200), null, null, MeasureWords);
        }

        void AssertBandGeometry(BlockLayoutResult layout, double minHeight, StyleOrigin expectedMinOrigin,
            double scrollWidth, StyleOrigin expectedWidthOrigin, double expectedContentWidth)
        {
            Assert.That(band.TryGetEffectiveStyle(LayoutProperties.MinHeight, out EffectiveStyle<LayoutLength> min), Is.True);
            Assert.That(min.Value, Is.EqualTo(LayoutLength.Pixels(minHeight)));
            Assert.That(min.Source.Origin, Is.EqualTo(expectedMinOrigin));
            Assert.That(band.ScrollBar.TryGetEffectiveStyle(LayoutProperties.Width, out EffectiveStyle<LayoutLength> width), Is.True);
            Assert.That(width.Value, Is.EqualTo(LayoutLength.Pixels(scrollWidth)));
            Assert.That(width.Source.Origin, Is.EqualTo(expectedWidthOrigin));

            Assert.That(layout.TryGetBounds(band, out LayoutBox bandBox), Is.True);
            Assert.That(layout.TryGetBounds(entries, out LayoutBox entriesBox), Is.True);
            Assert.That(layout.TryGetBounds(band.ScrollBar, out LayoutBox scrollBox), Is.True);
            Assert.That(layout.TryGetBounds(viewport, out LayoutBox viewportBox), Is.True);
            Assert.That(bandBox.BorderBox.Width, Is.EqualTo(240).Within(0.001));
            Assert.That(bandBox.BorderBox.Height, Is.EqualTo(minHeight).Within(0.001));
            Assert.That(bandBox.ContentBox.Width, Is.EqualTo(expectedContentWidth).Within(0.001));
            Assert.That(scrollBox.BorderBox.Width, Is.EqualTo(scrollWidth).Within(0.001));
            Assert.That(scrollBox.ContentBox.Width, Is.EqualTo(scrollWidth).Within(0.001));
            Assert.That(entriesBox.BorderBox.X, Is.EqualTo(bandBox.ContentBox.X).Within(0.001));
            Assert.That(entriesBox.BorderBox.Right, Is.EqualTo(scrollBox.BorderBox.X).Within(0.001));
            Assert.That(scrollBox.BorderBox.Right, Is.EqualTo(bandBox.ContentBox.Right).Within(0.001));
            Assert.That(entriesBox.BorderBox.Width + scrollBox.BorderBox.Width,
                Is.EqualTo(bandBox.ContentBox.Width).Within(0.001));
            Assert.That(viewportBox.BorderBox.Width, Is.EqualTo(entriesBox.ContentBox.Width).Within(0.001));
            Assert.That(viewportBox.BorderBox.Height, Is.EqualTo(entriesBox.ContentBox.Height).Within(0.001));

            Assert.That(layout.TryGetScrollState(viewport, out var state), Is.True);
            Assert.That(state.ModeY, Is.EqualTo(OverflowMode.Auto));
            Assert.That(state.ExtentY, Is.GreaterThan(state.Height), "The actual ListBox viewport must retain vertical overflow.");
            Assert.That(state.OffsetY, Is.InRange(0, state.ExtentY - state.Height));
        }

        AssertBandGeometry(Calculate(), 96, StyleOrigin.Framework, 14, StyleOrigin.Framework, 240);

        root.SetStyleSheets([new StyleSheet([
            new StyleRule(".file-browser-entries-band",
                new StyleDeclaration<LayoutLength>(LayoutProperties.MinHeight,
                    StyleValue<LayoutLength>.From(LayoutLength.Pixels(120))),
                new StyleDeclaration<double>(LayoutProperties.PaddingLeft, StyleValue<double>.From(6)),
                new StyleDeclaration<LayoutLength>(LayoutProperties.BorderLeftWidth,
                    StyleValue<LayoutLength>.From(LayoutLength.Pixels(2))),
                new StyleDeclaration<LayoutBorderStyle>(LayoutProperties.BorderLeftStyle,
                    StyleValue<LayoutBorderStyle>.From(LayoutBorderStyle.Solid))),
            new StyleRule(".file-browser-entries-scrollbar",
                new StyleDeclaration<LayoutLength>(LayoutProperties.Width,
                    StyleValue<LayoutLength>.From(LayoutLength.Pixels(24))))
        ])]);
        AssertBandGeometry(Calculate(), 120, StyleOrigin.Author, 24, StyleOrigin.Author, 232);

        root.SetStyleSheets([]);
        AssertBandGeometry(Calculate(), 96, StyleOrigin.Framework, 14, StyleOrigin.Framework, 240);
    }

    [Test]
    public void ListBoxViewportCanFollowAnExplicitPercentageHeightInsideFlex()
    {
        var root = new UiRoot();
        var host = Flex(240);
        host.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Percentage(100));

        var list = new ListBox();
        list.Id = "contacts";
        list.LocalStyle.Set(LayoutProperties.FlexGrow, 1);
        list.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(0));
        list.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Auto);
        list.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
        list.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        foreach (int index in Enumerable.Range(0, 12)) list.AddItem(new ListItem($"Contact {index:D2}"));
        host.AddChild(list);
        root.AddChild(host);

        ScrollViewport viewport = (ScrollViewport)list.Children.Single();

        new StyleResolver().Update(root);
        BlockLayoutResult defaultLayout = BlockLayout.Calculate(root,
            new LogicalBounds(0, 0, 360, 360), null, null, MeasureWords);
        Assert.That(defaultLayout.TryGetBounds(viewport, out LayoutBox defaultViewportBox), Is.True);
        Assert.That(defaultViewportBox.ContentBox.Height, Is.EqualTo(240).Within(0.001));
        Assert.That(defaultLayout.TryGetScrollState(viewport, out var defaultScrollState), Is.True);
        Assert.That(defaultScrollState.Height, Is.EqualTo(240).Within(0.001));

        root.SetStyleSheets([new StyleSheet([
            new StyleRule("#contacts .listbox-viewport",
                new StyleDeclaration<LayoutLength>(LayoutProperties.Height,
                    StyleValue<LayoutLength>.From(LayoutLength.Percentage(100))))
        ])]);

        void AssertViewportFollowsFlexHeight(double height)
        {
            new StyleResolver().Update(root);
            BlockLayoutResult layout = BlockLayout.Calculate(root,
                new LogicalBounds(0, 0, 360, height), null, null, MeasureWords);

            Assert.That(layout.TryGetBounds(list, out LayoutBox listBox), Is.True);
            Assert.That(layout.TryGetBounds(viewport, out LayoutBox viewportBox), Is.True);
            Assert.That(viewportBox.ContentBox.Height, Is.EqualTo(listBox.ContentBox.Height).Within(0.001));
            Assert.That(layout.TryGetScrollState(viewport, out var scrollState), Is.True);
            Assert.That(scrollState.Height, Is.EqualTo(listBox.ContentBox.Height).Within(0.001));
            Assert.That(scrollState.ExtentY, Is.GreaterThan(scrollState.Height));
        }

        AssertViewportFollowsFlexHeight(200);
        AssertViewportFollowsFlexHeight(260);
    }

    [Test]
    public void TreeViewViewportDefaultsAndLocalSizingUseCommittedPaddedGeometry()
    {
        var root = new UiRoot();
        var tree = new TreeView();
        tree.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(220));
        foreach (TreeNode node in Enumerable.Range(0, 32).Select(index => new TreeNode($"Tree row {index}")))
            tree.AddNode(node);
        root.AddChild(tree);
        using var coordinator = new ControlCoordinator(root, () => { }, measureText: MeasureWords);
        var viewportBounds = new LogicalBounds(0, 0, 220, 500);
        ScrollViewport viewport = tree.ScrollViewport;

        void AssertViewportStyle(LayoutLength height, double borderHeight, StyleOrigin expectedHeightOrigin,
            double padding, StyleOrigin expectedPaddingOrigin, double expectedContentWidth, double expectedContentHeight)
        {
            Assert.That(viewport.TryGetEffectiveStyle(LayoutProperties.Height, out EffectiveStyle<LayoutLength> actualHeight), Is.True);
            Assert.That(actualHeight.Value, Is.EqualTo(height));
            Assert.That(actualHeight.Source.Origin, Is.EqualTo(expectedHeightOrigin));
            foreach (StyleProperty<double> paddingProperty in new[]
                { LayoutProperties.PaddingTop, LayoutProperties.PaddingRight, LayoutProperties.PaddingBottom, LayoutProperties.PaddingLeft })
            {
                Assert.That(viewport.TryGetEffectiveStyle(paddingProperty, out EffectiveStyle<double> actualPadding), Is.True);
                Assert.That(actualPadding.Value, Is.EqualTo(padding));
                Assert.That(actualPadding.Source.Origin, Is.EqualTo(expectedPaddingOrigin));
            }

            Assert.That(root.TryGetLayoutBounds(viewport, out LayoutBox viewportBox), Is.True);
            Assert.That(viewportBox.BorderBox.Width, Is.EqualTo(220).Within(0.001));
            Assert.That(viewportBox.BorderBox.Height, Is.EqualTo(borderHeight).Within(0.001));
            Assert.That(viewportBox.ContentBox.Width, Is.EqualTo(expectedContentWidth).Within(0.001));
            Assert.That(viewportBox.ContentBox.Height, Is.EqualTo(expectedContentHeight).Within(0.001));
            Assert.That(viewportBox.ContentBox.X, Is.EqualTo(viewportBox.BorderBox.X + padding).Within(0.001));
            Assert.That(viewportBox.ContentBox.Y, Is.EqualTo(viewportBox.BorderBox.Y + padding).Within(0.001));
            Assert.That(viewport.Extent, Is.GreaterThan(viewport.ViewportHeight));
            Assert.That(viewport.Offset, Is.InRange(0, viewport.Extent - viewport.ViewportHeight));
        }

        coordinator.Update(viewportBounds);
        AssertViewportStyle(LayoutLength.Pixels(240), 240, StyleOrigin.Framework, 0, StyleOrigin.Framework, 220, 240);

        tree.ViewportStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(120));
        tree.ViewportStyle.Set(LayoutProperties.PaddingTop, 7d);
        tree.ViewportStyle.Set(LayoutProperties.PaddingRight, 7d);
        tree.ViewportStyle.Set(LayoutProperties.PaddingBottom, 7d);
        tree.ViewportStyle.Set(LayoutProperties.PaddingLeft, 7d);
        coordinator.Update(viewportBounds);
        AssertViewportStyle(LayoutLength.Pixels(120), 134, StyleOrigin.Local, 7, StyleOrigin.Local, 206, 120);

        tree.ViewportStyle.Clear(LayoutProperties.Height);
        tree.ViewportStyle.Clear(LayoutProperties.PaddingTop);
        tree.ViewportStyle.Clear(LayoutProperties.PaddingRight);
        tree.ViewportStyle.Clear(LayoutProperties.PaddingBottom);
        tree.ViewportStyle.Clear(LayoutProperties.PaddingLeft);
        coordinator.Update(viewportBounds);
        AssertViewportStyle(LayoutLength.Pixels(240), 240, StyleOrigin.Framework, 0, StyleOrigin.Framework, 220, 240);
    }

    [Test]
    public void PositionedFlowChildDoesNotConsumeFollowingBlockSlot()
    {
        var root = new UiRoot();
        var parent = Block(100);
        parent.LocalStyle.Set(LayoutProperties.Position, PositionMode.Relative);
        root.AddChild(parent);
        var flow = Block(100, 12);
        var absolute = Block(20, 8);
        absolute.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
        absolute.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(10));
        absolute.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(3));
        var next = Block(100, 5);
        parent.AddChild(flow); parent.AddChild(absolute); parent.AddChild(next);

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

    private static BlockLayoutResult Layout(UiRoot root, double width, TextContentMeasurer measure,
        PlainTextPreparer prepareText)
    {
        new StyleResolver().Update(root);
        return BlockLayout.Calculate(root, new LogicalBounds(0, 0, width, 200), prepareText, null, measure);
    }

    private static BlockLayoutResult Layout(UiRoot root, double width, double height)
    {
        new StyleResolver().Update(root);
        return BlockLayout.Calculate(root, new LogicalBounds(0, 0, width, height));
    }

    private static TextContentMetrics MeasureWords(string text, string? family, double size, bool wrap,
        FontWeight weight = default, object? requestIdentity = null, bool includeBaseline = false, TextSpacing spacing = default)
    {
        string[] words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        double min = words.Length == 0 ? 0 : words.Max(word => word.Length * 10d);
        double max = text.Length * 10d;
        return new TextContentMetrics(min, max, 10);
    }

    private static TextContentMetrics MeasureWithBaselines(string text, string? family, double size, bool wrap,
        FontWeight weight = default, object? requestIdentity = null, bool includeBaseline = false, TextSpacing spacing = default)
    {
        double width = text.Length * size / 2;
        TextBaselineMetrics? baseline = includeBaseline
            ? new TextBaselineMetrics(size * 0.7, size * 0.8, size)
            : null;
        return new TextContentMetrics(width, width, size, baseline);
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
        foreach (var cell in cells) row.AddChild(cell);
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
            cell.AddChild(label);
        }
        return cell;
    }

    private static LayoutBox Box(BlockLayoutResult result, UiElement element)
    {
        Assert.That(result.TryGetBounds(element, out var box), Is.True);
        return box;
    }

    private static UiElement CellAt(UiElement row, int index) => (UiElement)row.Children[index];

    private static void AssertDisplayBlock(UiElement element)
    {
        Assert.That(element.TryGetEffectiveStyle(LayoutProperties.Display, out EffectiveStyle<LayoutDisplay> display), Is.True);
        Assert.That(display.Value, Is.EqualTo(LayoutDisplay.Block));
        Assert.That(display.Source.Origin, Is.EqualTo(StyleOrigin.Framework));
    }

    private sealed class MeasuredEmptyBlock : UiElement
    {
        protected override CustomContentMeasurement MeasureIntrinsicContent(CustomControlMeasureInput input) =>
            new(0, 0, 24);
    }

    private sealed class MeasuredControl : CustomControl
    {
        internal List<double> MeasuredHeightWidths { get; } = [];

        protected override CustomContentMeasurement MeasureIntrinsicContent(CustomControlMeasureInput input)
        {
            if (input.Request is CustomContentMeasurementRequest.Height or CustomContentMeasurementRequest.Both)
                MeasuredHeightWidths.Add(input.AvailableWidth);

            return new(24, 120, input.AvailableWidth < 140 ? 30 : 18);
        }

        protected override void BuildContentDrawing(CustomControlPaintInput input, CustomDrawingBuilder drawing)
        {
        }
    }

    private sealed class BaseReturningLabel : Label
    {
        protected override CustomContentMeasurement MeasureIntrinsicContent(CustomControlMeasureInput input) =>
            input.BaseMeasurement;
    }

    private sealed class ChangedBaseLabel : Label
    {
        protected override CustomContentMeasurement MeasureIntrinsicContent(CustomControlMeasureInput input)
        {
            CustomContentMeasurement stock = input.BaseMeasurement;
            return stock with { Height = stock.Height + 4 };
        }
    }

    private sealed class IndependentMeasurementLabel : Label
    {
        protected override CustomContentMeasurement MeasureIntrinsicContent(CustomControlMeasureInput input) =>
            new(30, 30, 30);
    }
}
