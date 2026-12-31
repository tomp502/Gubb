using Gubb.Controls;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class LayoutTailCoverageTests
{
    [Test]
    public void Flex_allocated_auto_pane_keeps_positive_height_and_reports_vertical_range()
    {
        var root = new UiRoot();
        UiElement column = Block(100, 240);
        column.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        column.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        column.LocalStyle.Set(LayoutProperties.RowGap, 8d);
        UiElement pane = ScrollPane(null);
        pane.LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
        var content = Block();
        var log = Block(height: 240);
        content.AddChild(log);
        pane.AddChild(content);
        UiElement footer = Block(height: 32);
        footer.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        column.AddChild(pane);
        column.AddChild(footer);
        root.AddChild(column);

        using var coordinator = new ControlCoordinator(root, static () => { });
        coordinator.Update(new LogicalBounds(0, 0, 100, 240));

        Assert.That(Layout(root, pane).BorderBox, Is.EqualTo(new LogicalBounds(0, 0, 100, 200)));
        Assert.That(Layout(root, footer).BorderBox, Is.EqualTo(new LogicalBounds(0, 208, 100, 32)));
        Assert.That(pane.ScrollOffsetY, Is.Zero);
        Assert.That(root.TryGetLayoutBounds(content, out LayoutBox contentBox), Is.True);
        Assert.That(contentBox.BorderBox.Height, Is.EqualTo(240));
        pane.ScrollBy(0, 100);
        coordinator.Update(new LogicalBounds(0, 0, 100, 240));
        Assert.That(pane.ScrollOffsetY, Is.EqualTo(40));
    }

    [Test]
    public void Flex_allocated_auto_panes_use_grow_ratios_and_caps()
    {
        var root = new UiRoot();
        UiElement column = Block(100, 300);
        column.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        column.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        UiElement first = ScrollPane(null);
        first.LocalStyle.Set(LayoutProperties.FlexGrow, 2d);
        UiElement second = ScrollPane(null);
        second.LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
        second.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Percentage(0));
        UiElement firstContent = Block();
        firstContent.AddChild(Block(height: 500));
        UiElement secondContent = Block();
        secondContent.AddChild(Block(height: 500));
        first.AddChild(firstContent);
        second.AddChild(secondContent);
        column.AddChild(first);
        column.AddChild(second);
        root.AddChild(column);

        using var coordinator = new ControlCoordinator(root, static () => { });
        coordinator.Update(new LogicalBounds(0, 0, 100, 300));

        Assert.That(Layout(root, first).BorderBox.Height, Is.EqualTo(200));
        Assert.That(Layout(root, second).BorderBox.Height, Is.EqualTo(100));

        first.LocalStyle.Set(LayoutProperties.MaxHeight, LayoutLength.Pixels(160));
        coordinator.Update(new LogicalBounds(0, 0, 100, 300));

        Assert.That(Layout(root, first).BorderBox.Height, Is.EqualTo(160));
        Assert.That(Layout(root, second).BorderBox.Height, Is.EqualTo(140));

        first.LocalStyle.Clear(LayoutProperties.MaxHeight);
        first.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(220));
        coordinator.Update(new LogicalBounds(0, 0, 100, 300));

        Assert.That(Layout(root, first).BorderBox.Height, Is.EqualTo(220));
        Assert.That(Layout(root, second).BorderBox.Height, Is.EqualTo(80));

        first.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        first.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(30));
        coordinator.Update(new LogicalBounds(0, 0, 100, 300));

        Assert.That(Layout(root, first).BorderBox.Height, Is.EqualTo(210));
        Assert.That(Layout(root, second).BorderBox.Height, Is.EqualTo(90));
    }

    [Test]
    public void Flex_allocated_auto_pane_accounts_for_padding_once()
    {
        var root = new UiRoot();
        UiElement column = Block(100, 300);
        column.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        column.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        UiElement pane = ScrollPane(null);
        pane.LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
        pane.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Auto);
        pane.LocalStyle.Set(LayoutProperties.MaxWidth, LayoutLength.Pixels(80));
        pane.LocalStyle.Set(LayoutProperties.PaddingTop, 10d);
        pane.LocalStyle.Set(LayoutProperties.PaddingBottom, 10d);
        UiElement content = Block();
        content.AddChild(Block(height: 500));
        pane.AddChild(content);
        column.AddChild(pane);
        root.AddChild(column);

        using var coordinator = new ControlCoordinator(root, static () => { });
        coordinator.Update(new LogicalBounds(0, 0, 100, 300));

        Assert.That(Layout(root, pane).BorderBox.Height, Is.EqualTo(300));
        Assert.That(Layout(root, pane).BorderBox.Width, Is.EqualTo(80));
        Assert.That(BlockLayout.Calculate(root, new LogicalBounds(0, 0, 100, 300))
            .TryGetScrollState(pane, out var state), Is.True);
        Assert.That(state.Height, Is.EqualTo(280));
        Assert.That(state.ExtentY, Is.EqualTo(500));
    }

    [Test]
    public void Auto_height_overflow_still_requires_a_definite_flex_column_allocation()
    {
        var root = new UiRoot();
        UiElement parent = Block(100, 240);
        UiElement pane = ScrollPane(null);
        UiElement content = Block();
        content.AddChild(Block(height: 500));
        pane.AddChild(content);
        parent.AddChild(pane);
        root.AddChild(parent);

        using var coordinator = new ControlCoordinator(root, static () => { });
        LayoutValidationException error = Assert.Throws<LayoutValidationException>(() =>
            coordinator.Update(new LogicalBounds(0, 0, 100, 240)))!;

        Assert.That(error.Message, Does.Contain("requires a final allocation from a definite nowrap flex column"));
    }

    [Test]
    public void Flex_allocated_auto_pane_accepts_one_natural_grid_child()
    {
        var root = new UiRoot();
        UiElement column = Block(100, 240);
        column.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        column.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        UiElement pane = ScrollPane(null);
        pane.LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
        var grid = Block();
        grid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Grid);
        grid.LocalStyle.Set(LayoutProperties.GridTemplateColumns, new GridTrackList(GridTrack.Pixels(100)));
        grid.AddChild(Block(height: 300));
        pane.AddChild(grid);
        column.AddChild(pane);
        root.AddChild(column);

        using var coordinator = new ControlCoordinator(root, static () => { });
        coordinator.Update(new LogicalBounds(0, 0, 100, 240));

        Assert.That(Layout(root, pane).BorderBox.Height, Is.EqualTo(240));
        Assert.That(Layout(root, grid).BorderBox.Height, Is.EqualTo(300));
        Assert.That(BlockLayout.Calculate(root, new LogicalBounds(0, 0, 100, 240))
            .TryGetScrollState(pane, out var state), Is.True);
        Assert.That(state.ExtentY - state.Height, Is.EqualTo(60));

        grid.LocalStyle.Set(LayoutProperties.GridTemplateColumns, new GridTrackList(GridTrack.Pixels(101)));
        LayoutValidationException widthError = Assert.Throws<LayoutValidationException>(() =>
            coordinator.Update(new LogicalBounds(0, 0, 100, 240)))!;
        Assert.That(widthError.Message, Does.Contain("Vertical overflow content must fit the viewport width"));
    }

    [Test]
    public void Allocated_ratio_panes_reveal_focus_and_hit_only_the_visible_target()
    {
        var root = new UiRoot();
        UiElement column = Block(120, 348);
        column.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        column.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        column.LocalStyle.Set(LayoutProperties.RowGap, 8d);

        UiElement first = ScrollPane(null);
        first.LocalStyle.Set(LayoutProperties.FlexGrow, 2d);
        var firstContent = Block();
        Button source = FixedButton("Start", 28);
        Button target = FixedButton("Finish", 28);
        target.IsTabStop = true;
        firstContent.AddChild(source);
        firstContent.AddChild(Block(height: 260));
        firstContent.AddChild(target);
        first.AddChild(firstContent);

        UiElement second = ScrollPane(null);
        second.LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
        UiElement secondContent = Block();
        secondContent.AddChild(Block(height: 140));
        second.AddChild(secondContent);

        UiElement footer = Block(height: 32);
        footer.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        column.AddChild(first);
        column.AddChild(second);
        column.AddChild(footer);
        root.AddChild(column);

        using var coordinator = new ControlCoordinator(root, static () => { });
        var viewport = new LogicalBounds(0, 0, 120, 348);
        coordinator.Update(viewport);

        Assert.That(Layout(root, first).BorderBox.Height, Is.EqualTo(200));
        Assert.That(Layout(root, second).BorderBox.Height, Is.EqualTo(100));
        Assert.That(root.TryGetDisplayBounds(target, out LayoutBox clippedTarget), Is.True);
        Assert.That(clippedTarget.BorderBox.Y, Is.GreaterThan(Layout(root, first).ContentBox.Bottom));

        AssertHitIsInBranch(coordinator, 60, clippedTarget.BorderBox.Y + 4, second);
        Assert.That(second.ScrollOffsetY, Is.Zero);

        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(source), Is.True);
        Assert.That(coordinator.FocusNext(backwards: false), Is.True);
        Assert.That(first.ScrollOffsetY, Is.EqualTo(116));
        Assert.That(second.ScrollOffsetY, Is.Zero);

        Assert.That(coordinator.TryGetDisplayPlacement(target, out LogicalBounds targetBounds,
            out LogicalBounds targetClip), Is.True);
        double targetX = targetBounds.X + targetBounds.Width / 2;
        double targetY = targetBounds.Y + targetBounds.Height / 2;
        Assert.That(targetClip.Contains(targetX, targetY), Is.True);
        AssertHitIs(target, coordinator, targetX, targetY);

        column.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(522));
        coordinator.Update(new LogicalBounds(0, 0, 120, 522));

        Assert.That(Layout(root, first).BorderBox.Height, Is.EqualTo(316));
        Assert.That(Layout(root, second).BorderBox.Height, Is.EqualTo(158));
        Assert.That(first.ScrollOffsetY, Is.Zero);
        Assert.That(second.ScrollOffsetY, Is.Zero);
        Assert.That(coordinator.TryGetDisplayPlacement(target, out LogicalBounds restoredTarget, out _), Is.True);
        Assert.That(restoredTarget.Y, Is.EqualTo(clippedTarget.BorderBox.Y));
        AssertHitIs(target, coordinator, restoredTarget.X + restoredTarget.Width / 2,
            restoredTarget.Y + restoredTarget.Height / 2);
    }

    [Test]
    public void Allocated_auto_pane_rejects_auto_basis_and_accepts_definite_percentage_basis()
    {
        var root = new UiRoot();
        UiElement column = Block(100, 240);
        column.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        column.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        UiElement pane = ScrollPane(null);
        pane.LocalStyle.Clear(LayoutProperties.FlexBasis);
        pane.LocalStyle.Set(LayoutProperties.FlexGrow, 0d);
        UiElement content = Block();
        content.AddChild(Block(height: 200));
        pane.AddChild(content);
        column.AddChild(pane);
        root.AddChild(column);

        using var coordinator = new ControlCoordinator(root, static () => { });
        LayoutValidationException basisError = Assert.Throws<LayoutValidationException>(() =>
            coordinator.Update(new LogicalBounds(0, 0, 100, 240)))!;
        Assert.That(basisError.Message, Does.Contain("requires a definite flex-basis or height"));

        pane.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Percentage(50));
        coordinator.Update(new LogicalBounds(0, 0, 100, 240));
        Assert.That(Layout(root, pane).BorderBox.Height, Is.EqualTo(120));
        Assert.That(Layout(root, content).BorderBox.Height, Is.EqualTo(200));
    }

    [Test]
    public void Flex_allocated_pane_clamps_to_zero_while_fixed_footer_still_fits()
    {
        var root = new UiRoot();
        UiElement column = Block(100, 40);
        column.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        column.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        column.LocalStyle.Set(LayoutProperties.RowGap, 8d);
        UiElement pane = ScrollPane(null);
        pane.LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
        UiElement content = Block();
        content.AddChild(Block(height: 100));
        pane.AddChild(content);
        UiElement footer = Block(height: 32);
        footer.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        column.AddChild(pane);
        column.AddChild(footer);
        root.AddChild(column);
        using var coordinator = new ControlCoordinator(root, static () => { });
        coordinator.Update(new LogicalBounds(0, 0, 100, 40));

        Assert.That(Layout(root, pane).BorderBox.Height, Is.Zero);
        Assert.That(Layout(root, footer).BorderBox, Is.EqualTo(new LogicalBounds(0, 8, 100, 32)));
        Assert.That(BlockLayout.Calculate(root, new LogicalBounds(0, 0, 100, 40)).TryGetScrollState(pane, out var state), Is.True);
        Assert.That((state.ExtentY, state.Height, state.OffsetY), Is.EqualTo((100d, 0d, 0d)));
        Assert.That(state.ExtentY - state.Height, Is.EqualTo(100));

        pane.ScrollTo(100);
        coordinator.Update(new LogicalBounds(0, 0, 100, 40));
        Assert.That(pane.ScrollOffsetY, Is.EqualTo(100));
        Assert.That(BlockLayout.Calculate(root, new LogicalBounds(0, 0, 100, 40)).TryGetScrollState(pane, out state), Is.True);
        Assert.That((state.ExtentY - state.Height, state.OffsetY), Is.EqualTo((100d, 100d)));

        column.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(80));
        coordinator.Update(new LogicalBounds(0, 0, 100, 80));
        Assert.That(Layout(root, pane).BorderBox.Height, Is.EqualTo(40));
        Assert.That(Layout(root, footer).BorderBox, Is.EqualTo(new LogicalBounds(0, 48, 100, 32)));
        Assert.That(pane.ScrollOffsetY, Is.EqualTo(60));
        Assert.That(BlockLayout.Calculate(root, new LogicalBounds(0, 0, 100, 80)).TryGetScrollState(pane, out var recoveredState), Is.True);
        Assert.That((recoveredState.ExtentY - recoveredState.Height, recoveredState.OffsetY),
            Is.EqualTo((60d, 60d)));
    }

    [Test]
    public void Increased_flex_viewport_clamps_previous_pane_offset_to_new_range()
    {
        var (root, column, pane, footer) = AllocatedPane();
        using var coordinator = new ControlCoordinator(root, static () => { });
        coordinator.Update(new LogicalBounds(0, 0, 100, 240));
        pane.ScrollBy(0, 40);
        column.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(260));
        coordinator.Update(new LogicalBounds(0, 0, 100, 260));
        Assert.That(Layout(root, pane).BorderBox.Height, Is.EqualTo(220));
        Assert.That(pane.ScrollOffsetY, Is.EqualTo(20));
        Assert.That(Layout(root, footer).BorderBox.Y, Is.EqualTo(228));
    }

    [Test]
    public void Nested_wheel_moves_deepest_viewport_without_chaining_remainder_in_same_event()
    {
        var root = new UiRoot();
        UiElement outer = Block(height: 100);
        outer.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        UiElement inner = Block(height: 40);
        inner.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        UiElement innerContent = Block();
        innerContent.AddChild(Block(height: 120));
        inner.AddChild(innerContent);
        UiElement outerContent = Block();
        outerContent.AddChild(inner);
        outerContent.AddChild(Block(height: 120));
        outer.AddChild(outerContent);
        root.AddChild(outer);
        using var coordinator = new ControlCoordinator(root, static () => { });
        var viewport = new LogicalBounds(0, 0, 100, 100);
        coordinator.Update(viewport);

        coordinator.PointerWheelDistance(10, 10, 0, 30);
        coordinator.Update(viewport);
        Assert.That(inner.ScrollOffsetY, Is.EqualTo(30));
        Assert.That(outer.ScrollOffsetY, Is.Zero);

        coordinator.PointerWheelDistance(10, 10, 0, 100);
        coordinator.Update(viewport);
        Assert.That(inner.ScrollOffsetY, Is.EqualTo(80));
        Assert.That(outer.ScrollOffsetY, Is.Zero);

        coordinator.PointerWheelDistance(10, 10, 0, 30);
        coordinator.Update(viewport);
        Assert.That(inner.ScrollOffsetY, Is.EqualTo(80));
        Assert.That(outer.ScrollOffsetY, Is.EqualTo(30));
    }

    [Test]
    public void Wheel_at_scrollable_top_sibling_does_not_scroll_covered_lower_sibling()
    {
        var root = new UiRoot();
        UiElement lowerWrapper = PositionedScrollWrapper(1);
        UiElement topWrapper = PositionedScrollWrapper(2);
        UiElement lowerPane = (UiElement)lowerWrapper.Children.Single();
        UiElement topPane = (UiElement)topWrapper.Children.Single();
        root.AddChild(lowerWrapper);
        root.AddChild(topWrapper);
        using var coordinator = new ControlCoordinator(root, static () => { });
        var viewport = new LogicalBounds(0, 0, 100, 60);
        coordinator.Update(viewport);

        AssertHitIsInBranch(coordinator, 10, 10, topPane);
        AssertScrollRange(root, topPane, 120);
        AssertScrollRange(root, lowerPane, 120);

        coordinator.PointerWheelDistance(10, 10, 0, 30);
        coordinator.Update(viewport);
        Assert.That(topPane.ScrollOffsetY, Is.EqualTo(30));
        Assert.That(lowerPane.ScrollOffsetY, Is.Zero);

        topPane.ScrollTo(0, 120);
        coordinator.Update(viewport);
        Assert.That(topPane.ScrollOffsetY, Is.EqualTo(120));
        AssertHitIsInBranch(coordinator, 10, 10, topPane);

        coordinator.PointerWheelDistance(10, 10, 0, 30);
        coordinator.Update(viewport);
        Assert.That(topPane.ScrollOffsetY, Is.EqualTo(120));
        Assert.That(lowerPane.ScrollOffsetY, Is.Zero,
            "A wheel over the covered sibling must not escape to a sibling when the top pane reaches its limit.");

        topWrapper.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
        coordinator.Update(viewport);
        AssertHitIsInBranch(coordinator, 10, 10, lowerPane);

        coordinator.PointerWheelDistance(10, 10, 0, 30);
        coordinator.Update(viewport);
        Assert.That(lowerPane.ScrollOffsetY, Is.EqualTo(30),
            "The lower pane must scroll when it is actually the hit branch.");
    }

    [Test]
    public void Hidden_auto_pane_keeps_its_committed_offset_until_it_returns_and_clamps_to_the_new_range()
    {
        var root = new UiRoot();
        UiElement page = Block(width: 120, height: 120);
        UiElement pane = Block(height: 60);
        pane.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        UiElement content = Block();
        content.AddChild(Block(height: 240));
        pane.AddChild(content);
        page.AddChild(pane);
        root.AddChild(page);
        using var coordinator = new ControlCoordinator(root, static () => { });
        coordinator.Update(new LogicalBounds(0, 0, 120, 120));

        Assert.That(root.TryGetLayoutBounds(pane, out LayoutBox originalPane), Is.True);
        Assert.That(BlockLayout.Calculate(root, new LogicalBounds(0, 0, 120, 120)).TryGetScrollState(pane, out var originalScroll), Is.True);
        Assert.That(originalScroll.ExtentY - originalScroll.Height, Is.EqualTo(180));
        pane.ScrollBy(0, 180);
        coordinator.Update(new LogicalBounds(0, 0, 120, 120));
        Assert.That(pane.ScrollOffsetY, Is.EqualTo(180));

        page.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
        pane.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(180));
        coordinator.Update(new LogicalBounds(0, 0, 120, 180));

        Assert.That(pane.TryGetEffectiveStyle(LayoutProperties.Height, out EffectiveStyle<LayoutLength> hiddenHeight), Is.True);
        Assert.That(hiddenHeight.Value, Is.EqualTo(LayoutLength.Pixels(180)));
        Assert.That(root.TryGetLayoutBounds(pane, out _), Is.False, "The hidden resize must not publish new geometry.");
        Assert.That(pane.ScrollOffsetY, Is.EqualTo(180), "A hidden style read and resize must retain the last committed offset.");

        page.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        coordinator.Update(new LogicalBounds(0, 0, 120, 180));

        Assert.That(root.TryGetLayoutBounds(pane, out LayoutBox returnedPane), Is.True);
        Assert.That(BlockLayout.Calculate(root, new LogicalBounds(0, 0, 120, 180)).TryGetScrollState(pane, out var returnedScroll), Is.True);
        Assert.That(returnedScroll.ExtentY - returnedScroll.Height, Is.EqualTo(60));
        Assert.That(pane.ScrollOffsetY, Is.EqualTo(60), "The returning pane clamps its retained offset to the current range.");
    }

    [Test]
    public void Shift_wheel_routes_vertical_wheel_to_horizontal_range()
    {
        var root = new UiRoot();
        UiElement viewport = Block(height: 60);
        viewport.LocalStyle.Set(LayoutProperties.OverflowX, OverflowMode.Auto);
        viewport.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        UiElement content = Block(180);
        content.AddChild(Block(180, 100));
        viewport.AddChild(content);
        root.AddChild(viewport);
        using var coordinator = new ControlCoordinator(root, static () => { });
        var bounds = new LogicalBounds(0, 0, 100, 60);
        coordinator.Update(bounds);

        coordinator.PointerWheelDistance(10, 10, 0, 25, shift: true);
        coordinator.Update(bounds);
        Assert.That(viewport.ScrollOffsetX, Is.EqualTo(25));
        Assert.That(viewport.ScrollOffsetY, Is.Zero);
        Assert.That(BlockLayout.Calculate(root, bounds).TryGetScrollState(viewport, out var state), Is.True);
        Assert.That((state.ExtentX - state.Width, state.ExtentY - state.Height), Is.EqualTo((80d, 40d)));
    }

    [Test]
    public void Rejected_layout_keeps_last_complete_root_geometry_then_recovers()
    {
        var root = new UiRoot();
        UiElement child = Block(height: 10);
        root.AddChild(child);
        using var coordinator = new ControlCoordinator(root, static () => { });
        var viewport = new LogicalBounds(0, 0, 100, 100);
        coordinator.Update(viewport);
        Assert.That(root.TryGetLayoutBounds(child, out LayoutBox prior), Is.True);

        UiElement invalidPane = Block(height: 40);
        invalidPane.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        invalidPane.AddChild(Block());
        invalidPane.AddChild(Block());
        root.AddChild(invalidPane);
        LayoutValidationException error = Assert.Throws<LayoutValidationException>(() => coordinator.Update(viewport))!;
        Assert.That(error.Message, Does.Contain("one ordinary block content element"));
        Assert.That(root.TryGetLayoutBounds(child, out LayoutBox retained), Is.True);
        Assert.That(retained.BorderBox, Is.EqualTo(prior.BorderBox));

        invalidPane.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Visible);
        coordinator.Update(viewport);
        Assert.That(root.TryGetLayoutBounds(invalidPane, out LayoutBox recovered), Is.True);
        Assert.That(recovered.BorderBox.Height, Is.EqualTo(40));
        Assert.That(root.TryGetLayoutBounds(child, out LayoutBox stillPresent), Is.True);
        Assert.That(stillPresent.BorderBox, Is.EqualTo(prior.BorderBox));
    }

    [Test]
    public void Unsupported_overflow_layouts_report_the_failing_element_and_authored_property()
    {
        var structuralRoot = new UiRoot();
        UiElement structuralPane = Block(height: 40);
        structuralPane.Id = "results";
        structuralPane.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        structuralPane.AddChild(Block());
        structuralPane.AddChild(Block());
        structuralRoot.AddChild(structuralPane);
        using var structuralCoordinator = new ControlCoordinator(structuralRoot, static () => { });
        LayoutValidationException structuralError = Assert.Throws<LayoutValidationException>(
            () => structuralCoordinator.Update(new LogicalBounds(0, 0, 100, 100)))!;
        Assert.That(structuralError.Message, Does.Contain("one ordinary block content element"));
        Assert.That(LayoutDiagnostics.TryGetFailureDetails(structuralError, out LayoutFailureDetails? structuralDetails), Is.True);
        Assert.That(structuralDetails!.TreePath, Is.EqualTo(new[] { 0 }));
        Assert.That(structuralDetails.StyleSource, Is.Null,
            "A child-structure error identifies the pane without attributing it to a CSS declaration.");

        var paneRoot = new UiRoot();
        paneRoot.SetStyleSheets([new StyleSheet([new StyleRule("#results",
            new StyleDeclaration<double>(StyleProperties.BorderRadius, StyleValue<double>.From(4)))])]);
        UiElement invalidPane = Block(height: 40);
        invalidPane.Id = "results";
        invalidPane.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        invalidPane.AddChild(Block());
        paneRoot.AddChild(invalidPane);
        using var paneCoordinator = new ControlCoordinator(paneRoot, static () => { });
        LayoutValidationException paneError = Assert.Throws<LayoutValidationException>(
            () => paneCoordinator.Update(new LogicalBounds(0, 0, 100, 100)))!;
        Assert.That(LayoutDiagnostics.TryGetFailureDetails(paneError, out LayoutFailureDetails? paneDetails), Is.True);
        Assert.That(paneDetails!.TreePath, Is.EqualTo(new[] { 0 }));
        Assert.That(paneDetails.StyleSource, Is.EqualTo(new StyleSource(StyleOrigin.Author, "#results", 0, 0)));

        var contentRoot = new UiRoot();
        contentRoot.SetStyleSheets([new StyleSheet([new StyleRule("#results-content",
            new StyleDeclaration<LayoutLength>(LayoutProperties.Height,
                StyleValue<LayoutLength>.From(LayoutLength.Pixels(20))))])]);
        UiElement validPane = Block(height: 40);
        validPane.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        UiElement invalidContent = Block();
        invalidContent.Id = "results-content";
        validPane.AddChild(invalidContent);
        contentRoot.AddChild(validPane);
        using var contentCoordinator = new ControlCoordinator(contentRoot, static () => { });
        LayoutValidationException contentError = Assert.Throws<LayoutValidationException>(
            () => contentCoordinator.Update(new LogicalBounds(0, 0, 100, 100)))!;
        Assert.That(contentError.Message, Does.Contain("Overflow content must"));
        Assert.That(LayoutDiagnostics.TryGetFailureDetails(contentError, out LayoutFailureDetails? contentDetails), Is.True);
        Assert.That(contentDetails!.TreePath, Is.EqualTo(new[] { 0, 0 }));
        Assert.That(contentDetails.StyleSource,
            Is.EqualTo(new StyleSource(StyleOrigin.Author, "#results-content", 0, 0)));
    }

    [TestCase("wrap")]
    [TestCase("padding")]
    public void Auto_height_scroll_row_rejects_wrapping_or_padding(string restriction)
    {
        var root = new UiRoot();
        UiElement pane = Block();
        pane.Id = "scroll-row";
        pane.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        pane.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        pane.LocalStyle.Set(LayoutProperties.OverflowX, OverflowMode.Auto);
        pane.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        if (restriction == "wrap")
            pane.LocalStyle.Set(LayoutProperties.Wrap, FlexWrap.Wrap);
        else
            pane.LocalStyle.Set(LayoutProperties.PaddingLeft, 4d);
        pane.AddChild(Block());
        pane.AddChild(Block());
        root.AddChild(pane);
        using var coordinator = new ControlCoordinator(root, static () => { });

        LayoutValidationException error = Assert.Throws<LayoutValidationException>(
            () => coordinator.Update(new LogicalBounds(0, 0, 100, 60)))!;
        Assert.That(error.Message, Does.Contain("one ordinary block content element"));
        Assert.That(error.Message, Does.Contain("Element UiElement#scroll-row, property 'children'."));
    }

    [Test]
    public void Fixed_height_scroll_row_rejects_non_whitespace_text_sibling()
    {
        var root = new UiRoot();
        UiElement pane = Block(height: 40);
        pane.Id = "scroll-row";
        pane.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        pane.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        pane.LocalStyle.Set(LayoutProperties.OverflowX, OverflowMode.Auto);
        pane.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        pane.AddChild(Block());
        pane.AddChild(new UiText("visible"));
        root.AddChild(pane);
        using var coordinator = new ControlCoordinator(root, static () => { });

        LayoutValidationException error = Assert.Throws<LayoutValidationException>(
            () => coordinator.Update(new LogicalBounds(0, 0, 100, 60)))!;
        Assert.That(error.Message, Does.Contain("A scrolling flex row cannot contain non-whitespace UiText siblings."));
        Assert.That(error.Message, Does.Contain("Element UiElement#scroll-row, property 'children'."));
    }

    [Test]
    public void Auto_height_scroll_row_rejects_invalid_nested_content()
    {
        var root = new UiRoot();
        UiElement pane = Block();
        pane.Id = "scroll-row";
        pane.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        pane.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        pane.LocalStyle.Set(LayoutProperties.OverflowX, OverflowMode.Auto);
        pane.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        UiElement content = Block();
        content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        content.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        content.AddChild(Block());
        pane.AddChild(content);
        root.AddChild(pane);
        using var coordinator = new ControlCoordinator(root, static () => { });

        LayoutValidationException error = Assert.Throws<LayoutValidationException>(
            () => coordinator.Update(new LogicalBounds(0, 0, 100, 60)))!;
        Assert.That(error.Message, Does.Contain("Auto-height overflow is supported only for a vertical pane allocated by a definite nowrap flex column."));
        Assert.That(error.Message, Does.Contain("Element UiElement#scroll-row, property 'overflow-x'."));
    }

    private static (UiRoot Root, UiElement Column, UiElement Pane, UiElement Footer) AllocatedPane()
    {
        var root = new UiRoot();
        UiElement column = Block(100, 240);
        column.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        column.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        column.LocalStyle.Set(LayoutProperties.RowGap, 8d);
        UiElement pane = ScrollPane(null);
        pane.LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
        UiElement content = Block();
        content.AddChild(Block(height: 240));
        pane.AddChild(content);
        UiElement footer = Block(height: 32);
        footer.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        column.AddChild(pane);
        column.AddChild(footer);
        root.AddChild(column);
        return (root, column, pane, footer);
    }

    private static UiElement ScrollPane(double? height)
    {
        UiElement pane = Block(height: height);
        pane.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        pane.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(0));
        pane.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        return pane;
    }

    private static Button FixedButton(string text, double height)
    {
        var button = new Button(text);
        button.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        button.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        button.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height));
        return button;
    }

    private static void AssertHitIs(Button expected, ControlCoordinator coordinator, double x, double y)
    {
        Assert.That(coordinator.TryGetActualElementHitPlacement(x, y, out UiElement? hit,
            out _, out _, out _, completedLayoutOnly: true), Is.True);
        Assert.That(hit, Is.SameAs(expected));
    }

    private static UiElement PositionedScrollWrapper(int zIndex)
    {
        UiElement wrapper = Block(100, 60);
        wrapper.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
        wrapper.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(0));
        wrapper.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(0));
        wrapper.LocalStyle.Set(LayoutProperties.ZIndex, zIndex);

        UiElement pane = Block(height: 60);
        pane.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        UiElement content = Block();
        content.AddChild(Block(height: 180));
        pane.AddChild(content);
        wrapper.AddChild(pane);
        return wrapper;
    }

    private static void AssertHitIsInBranch(ControlCoordinator coordinator, double x, double y, UiElement branch)
    {
        Assert.That(coordinator.TryGetActualElementHitPlacement(x, y, out UiElement? hit,
            out _, out _, out _, completedLayoutOnly: true), Is.True);
        Assert.That(hit, Is.Not.Null);
        Assert.That(IsDescendantOrSelf(hit!, branch), Is.True,
            "The completed-layout hit must resolve to the expected sibling branch.");
    }

    [Test]
    public void Layout_failure_names_the_actual_element_parent_owner_and_local_source()
    {
        var root = new UiRoot();
        UiElement owner = Block();
        owner.Id = "editor";
        UiElement row = Block(100, 40);
        row.AddClass("record-tags-list");
        row.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        row.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        var grid = Block(100);
        grid.Id = "fields";
        grid.AddClass("entry-list");
        grid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Grid);
        grid.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.MinContent);
        grid.LocalStyle.Set(LayoutProperties.GridTemplateColumns, new GridTrackList(GridTrack.Pixels(100)));
        grid.AddChild(Block(height: 10));
        row.AddChild(grid);
        UiElement anonymousWrapper = Block();
        anonymousWrapper.Tag = "div";
        anonymousWrapper.AddChild(row);
        owner.AddChild(anonymousWrapper);
        root.AddChild(owner);

        using var coordinator = new ControlCoordinator(root, static () => { });
        LayoutValidationException error = Assert.Throws<LayoutValidationException>(() =>
            coordinator.Update(new LogicalBounds(0, 0, 100, 40)))!;

        Assert.That(error.Message, Does.Contain("fields"));
        Assert.That(error.Message, Does.Contain(".entry-list"));
        Assert.That(error.Message, Does.Contain("min-width"));
        Assert.That(error.Message, Does.Contain("Immediate parent: UiElement.record-tags-list (display Flex)"));
        Assert.That(error.Message, Does.Contain("Nearest named enclosing element: UiElement#editor"));
        Assert.That(error.Message, Does.Contain("Style source: local style"));
        Assert.That(LayoutDiagnostics.TryGetFailureDetails(error, out LayoutFailureDetails? details), Is.True);
        Assert.That(details!.TreePath, Is.EqualTo(new[] { 0, 0, 0, 0 }));
        Assert.That(details.StyleSource?.Origin, Is.EqualTo(StyleOrigin.Local));

        var inlineRoot = new UiRoot();
        UiElement namedOwner = Block();
        namedOwner.Id = "form";
        UiElement block = Block();
        var label = new Label();
        label.Id = "name";
        label.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Inline);
        block.AddChild(label);
        namedOwner.AddChild(block);
        inlineRoot.AddChild(namedOwner);
        LayoutValidationException inlineError = Assert.Throws<LayoutValidationException>(() =>
        {
            using var inlineCoordinator = new ControlCoordinator(inlineRoot, static () => { });
            inlineCoordinator.Update(new LogicalBounds(0, 0, 100, 40));
        })!;
        Assert.That(inlineError.Message, Does.Contain("control is forced to inline display"));
        Assert.That(inlineError.Message, Does.Contain("#form"));
        Assert.That(inlineError.Message, Does.Contain("local style"));

        var nestedRoot = new UiRoot();
        UiElement outer = Block(180);
        outer.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        outer.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        UiElement naturalColumn = Block();
        naturalColumn.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        naturalColumn.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        naturalColumn.LocalStyle.Set(LayoutProperties.FlexShrink, 0);
        var naturalGrid = Block();
        naturalGrid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Grid);
        naturalGrid.LocalStyle.Set(LayoutProperties.AlignSelf, FlexAlignSelf.FlexStart);
        naturalGrid.LocalStyle.Set(LayoutProperties.GridTemplateColumns, new GridTrackList(GridTrack.Pixels(100)));
        naturalColumn.AddChild(naturalGrid);
        outer.AddChild(naturalColumn);
        nestedRoot.AddChild(outer);
        LayoutValidationException nestedGridError = Assert.Throws<LayoutValidationException>(() =>
        {
            using var nestedCoordinator = new ControlCoordinator(nestedRoot, static () => { });
            nestedCoordinator.Update(new LogicalBounds(0, 0, 180, 100));
        })!;
        Assert.That(nestedGridError.Message, Does.Contain("stretch or definite numeric width"));
        Assert.That(nestedGridError.Message, Does.Contain("property 'width'"));

        var paragraphRoot = new UiRoot();
        UiElement paragraph = Block();
        paragraph.Tag = "p";
        paragraph.AddChild(new UiText("Details"));
        paragraph.AddChild(new Label());
        paragraphRoot.AddChild(paragraph);
        LayoutValidationException paragraphError = Assert.Throws<LayoutValidationException>(() =>
        {
            using var paragraphCoordinator = new ControlCoordinator(paragraphRoot, static () => { });
            paragraphCoordinator.Update(new LogicalBounds(0, 0, 100, 40));
        })!;
        Assert.That(paragraphError.Message, Does.Contain("cannot be inside an inline paragraph"));
        Assert.That(paragraphError.Message, Does.Contain("UiElement<p>"));
    }

    private static bool IsDescendantOrSelf(UiElement element, UiElement ancestor)
    {
        for (UiElement? current = element; current is not null; current = current.Parent)
            if (ReferenceEquals(current, ancestor)) return true;
        return false;
    }

    private static void AssertScrollRange(UiRoot root, UiElement pane, double expectedMaximum)
    {
        Assert.That(BlockLayout.Calculate(root, new LogicalBounds(0, 0, 100, 60))
            .TryGetScrollState(pane, out var state), Is.True);
        Assert.That(state.ExtentY - state.Height, Is.EqualTo(expectedMaximum));
    }

    private static UiElement Block(double? width = null, double? height = null)
    {
        var element = new UiElement();
        element.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        if (width.HasValue) element.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width.Value));
        if (height.HasValue) element.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height.Value));
        return element;
    }

    private static LayoutBox Layout(UiRoot root, UiElement element)
    {
        Assert.That(root.TryGetLayoutBounds(element, out LayoutBox box), Is.True);
        return box;
    }
}
