using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.TextLayout;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class PositionedPaintAndHitOrderCoverageTests
{
    [Test]
    public void ScrolledAnchorKeepsNestedAbsoluteChildTranslationAndClip()
    {
        var root = new UiRoot();
        var viewport = Block(100, 40);
        viewport.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        viewport.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        var content = Block(100, null);
        content.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        var spacer = Block(100, 50);
        var anchor = Block(100, 20);
        anchor.LocalStyle.Set(LayoutProperties.Position, PositionMode.Relative);
        var absolute = Block(20, 10);
        absolute.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
        absolute.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(7));
        absolute.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(25));

        anchor.AddChild(absolute);
        content.AddChild(spacer);
        content.AddChild(anchor);
        viewport.AddChild(content);
        root.AddChild(viewport);

        BlockLayoutResult initial = Layout(root, 100, 40);
        Assert.That(initial.TryGetScrollState(viewport, out var initialScroll), Is.True);
        Assert.That(initialScroll.ExtentY, Is.EqualTo(85));
        initial.CommitScrollState();
        viewport.ScrollTo(0, 40);

        BlockLayoutResult scrolled = Layout(root, 100, 40);

        Assert.That(scrolled.TryGetDisplayBounds(absolute, out LayoutBox displayed), Is.True);
        Assert.That(displayed.BorderBox, Is.EqualTo(new LogicalBounds(7, 35, 20, 10)));
        Assert.That(scrolled.TryGetClip(absolute, out LogicalBounds clip), Is.True);
        Assert.That(clip, Is.EqualTo(new LogicalBounds(7, 35, 20, 5)));
    }

    [Test]
    public void PositionedZIndexSortsDrawOrderAndUsesSourceOrderForEqualLevels()
    {
        var root = new UiRoot(); root.SetThemeStyleSheets([]);
        Button laterHigh = PositionedButton("later-high", 3);
        Button low = PositionedButton("low", 1);
        Button firstHigh = PositionedButton("first-high", 3);
        root.AddChild(laterHigh); root.AddChild(low); root.AddChild(firstHigh);
        using var coordinator = Coordinator(root, 100, 60);

        using ControlFrame frame = coordinator.Capture();
        string[] captions = frame.DrawOrder.Select(entry => entry.Drawing).OfType<ButtonDrawing>()
            .Select(drawing => drawing.Caption).ToArray();
        Assert.That(captions, Is.EqualTo(new[] { "low", "later-high", "first-high" }));
        Assert.That(frame.Controls.Where(entry => entry.Drawing is ButtonDrawing).Select(entry => entry.Bounds).Distinct(),
            Is.EqualTo(new[] { new LogicalBounds(10, 10, 60, 30) }));
    }

    [Test]
    public void PointerActivationUsesTopmostPositionedControlFromPaintOrder()
    {
        var root = new UiRoot(); root.SetThemeStyleSheets([]);
        Button lower = PositionedButton("lower", 1);
        Button upper = PositionedButton("upper", 2);
        root.AddChild(upper); root.AddChild(lower);
        using var coordinator = Coordinator(root, 100, 60);
        int lowerClicks = 0, upperClicks = 0;
        lower.Click += (_, _) => lowerClicks++;
        upper.Click += (_, _) => upperClicks++;
        coordinator.SetKeyboardFocus(true);

        coordinator.PointerPressed(20, 20);
        coordinator.PointerReleased(20, 20);

        Assert.That(lowerClicks, Is.Zero);
        Assert.That(upperClicks, Is.EqualTo(1));
    }

    [Test]
    public void PositionedDescendantOfAutoGroupInterleavesWithSiblingAndWinsHitTest()
    {
        var root = new UiRoot(); root.SetThemeStyleSheets([]);
        var autoGroup = new UiElement();
        autoGroup.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        autoGroup.LocalStyle.Set(LayoutProperties.Position, PositionMode.Relative);
        autoGroup.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(80));
        autoGroup.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(50));
        var nested = PositionedButton("nested-high", 100);
        nested.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(10));
        nested.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(10));
        autoGroup.AddChild(nested);
        Button sibling = PositionedButton("sibling-low", 2);
        root.AddChild(autoGroup);
        root.AddChild(sibling);
        using var coordinator = Coordinator(root, 100, 60);
        int nestedClicks = 0, siblingClicks = 0;
        nested.Click += (_, _) => nestedClicks++;
        sibling.Click += (_, _) => siblingClicks++;
        coordinator.SetKeyboardFocus(true);

        using ControlFrame frame = coordinator.Capture();
        string[] captions = frame.DrawOrder.Select(entry => entry.Drawing).OfType<ButtonDrawing>()
            .Select(drawing => drawing.Caption).ToArray();
        coordinator.PointerPressed(20, 20);
        coordinator.PointerReleased(20, 20);

        Assert.That(captions, Is.EqualTo(new[] { "sibling-low", "nested-high" }));
        Assert.That(nestedClicks, Is.EqualTo(1));
        Assert.That(siblingClicks, Is.Zero);
    }

    [Test]
    public void StaticFlexChildOverflowPaintsBehindFollowingSiblingAndDoesNotReceivePointer()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var row = new UiElement();
        row.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        row.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        row.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(80));
        row.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(30));
        var group = new UiElement();
        group.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        group.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(20));
        group.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(30));
        group.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        var overflowingButton = new Button("overflow");
        overflowingButton.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(50));
        overflowingButton.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(30));
        overflowingButton.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        group.AddChild(overflowingButton);
        var sibling = new Button("sibling");
        sibling.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(30));
        sibling.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(30));
        sibling.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        sibling.LocalStyle.Set(StyleProperties.BackgroundColor, new RgbaColor(210, 220, 230, 255));
        row.AddChild(group);
        row.AddChild(sibling);
        root.AddChild(row);

        using var coordinator = Coordinator(root, 80, 40);
        using ControlFrame frame = coordinator.Capture();
        LogicalBounds overflowBounds = new(0, 0, 50, 30);
        LogicalBounds siblingBounds = new(20, 0, 30, 30);
        Assert.That(frame.Controls.Single(entry => ReferenceEquals(entry.Origin, overflowingButton)).Bounds,
            Is.EqualTo(overflowBounds));
        Assert.That(frame.Controls.Single(entry => ReferenceEquals(entry.Origin, sibling)).Bounds,
            Is.EqualTo(siblingBounds));
        int overflowContentIndex = frame.DrawOrder.Select((entry, index) => (entry, index))
            .Single(item => ReferenceEquals(item.entry.Origin, overflowingButton) && item.entry.Drawing is ButtonDrawing).index;
        int siblingBackgroundIndex = frame.DrawOrder.Select((entry, index) => (entry, index))
            .Single(item => item.entry.Bounds == siblingBounds && item.entry.Decoration?.Background is not null).index;
        Assert.That(overflowContentIndex, Is.LessThan(siblingBackgroundIndex));

        int overflowClicks = 0;
        int siblingClicks = 0;
        overflowingButton.Click += (_, _) => overflowClicks++;
        sibling.Click += (_, _) => siblingClicks++;
        coordinator.SetKeyboardFocus(true);
        coordinator.PointerPressed(25, 10);
        coordinator.PointerReleased(25, 10);
        Assert.That(overflowClicks, Is.Zero);
        Assert.That(siblingClicks, Is.EqualTo(1));
    }

    [Test]
    public void Negative_positioned_child_keeps_parent_draw_order_at_its_decoration()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var parent = Block(100, 60);
        parent.LocalStyle.Set(LayoutProperties.Position, PositionMode.Relative);
        parent.LocalStyle.Set(LayoutProperties.ZIndex, 0);
        Button child = PositionedButton("negative child", -1);
        child.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(10));
        child.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(10));
        child.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(40));
        child.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        parent.AddChild(child);
        root.AddChild(parent);

        using var coordinator = Coordinator(root, 120, 80);
        BlockLayoutResult layout = coordinator.GetCompletedBlockLayout()!;
        int parentDecoration = layout.PaintOrder.Select((entry, index) => (entry, index))
            .Single(item => ReferenceEquals(item.entry.Owner, parent) && item.entry.DecorationOnly).index;
        int childDecoration = layout.PaintOrder.Select((entry, index) => (entry, index))
            .Single(item => ReferenceEquals(item.entry.Owner, child) && item.entry.DecorationOnly).index;
        int parentContent = layout.PaintOrder.Select((entry, index) => (entry, index))
            .Single(item => ReferenceEquals(item.entry.Owner, parent) && item.entry.ContentOnly).index;
        UiElement[] drawOrder = layout.DrawOrder.ToArray();

        Assert.That(parentDecoration, Is.LessThan(childDecoration));
        Assert.That(childDecoration, Is.LessThan(parentContent));
        Assert.That(Array.FindIndex(drawOrder, element => ReferenceEquals(element, parent)),
            Is.LessThan(Array.FindIndex(drawOrder, element => ReferenceEquals(element, child))));
        Assert.That(layout.TryGetClip(parent, out LogicalBounds parentClip), Is.True);
        Assert.That(layout.TryGetClip(child, out LogicalBounds childClip), Is.True);
        Assert.That(parentClip, Is.EqualTo(new LogicalBounds(0, 0, 100, 60)));
        Assert.That(parentClip.Contains(childClip.X, childClip.Y), Is.True);
        Assert.That(childClip, Is.EqualTo(new LogicalBounds(10, 10, 40, 24)));
    }

    private static Button PositionedButton(string caption, int zIndex)
    {
        var button = new Button(caption);
        button.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        button.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
        button.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(10));
        button.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(10));
        button.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(60));
        button.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(30));
        button.LocalStyle.Set(LayoutProperties.ZIndex, zIndex);
        return button;
    }

    private static UiElement Block(double width, double? height)
    {
        var element = new UiElement();
        element.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        element.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width));
        if (height.HasValue) element.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height.Value));
        return element;
    }

    private static BlockLayoutResult Layout(UiRoot root, double width, double height)
    {
        new StyleResolver().Update(root);
        return BlockLayout.Calculate(root, new LogicalBounds(0, 0, width, height));
    }

    private static ControlCoordinator Coordinator(UiRoot root, double width, double height)
    {
        TextContentMeasurer measure = (text, family, size, wrap, weight, identity, _) => new TextContentMetrics(text.Length * 6, 6, 12);
        var coordinator = new ControlCoordinator(root, () => { }, measureText: measure);
        coordinator.Update(new LogicalBounds(0, 0, width, height));
        return coordinator;
    }
}

[TestFixture]
public sealed class ScrollSnapshotGeometryCoverageTests
{
    [Test]
    public void ScrolledSnapshotKeepsLogicalBoundsAndPublishesTranslatedDisplayBoundsAndClip()
    {
        var root = new UiRoot(); root.SetThemeStyleSheets([]);
        var viewport = Block(100, 40);
        viewport.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        viewport.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        var content = Block(100, 0);
        content.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        var first = Block(100, 30);
        var second = Block(100, 30);
        content.AddChild(first); content.AddChild(second); viewport.AddChild(content); root.AddChild(viewport);
        var resolver = new StyleResolver(); resolver.Update(root);
        BlockLayoutResult initial = BlockLayout.Calculate(root, new LogicalBounds(0, 0, 100, 40));
        Assert.That(initial.TryGetScrollState(viewport, out var initialScroll), Is.True);
        Assert.That(initialScroll.ExtentY, Is.EqualTo(60));
        initial.CommitScrollState();
        viewport.ScrollTo(0, 20);

        BlockLayoutResult scrolled = BlockLayout.Calculate(root, new LogicalBounds(0, 0, 100, 40));

        Assert.That(scrolled.TryGetBounds(second, out var logical), Is.True);
        Assert.That(logical.BorderBox, Is.EqualTo(new LogicalBounds(0, 30, 100, 30)));
        Assert.That(scrolled.TryGetDisplayBounds(second, out var display), Is.True);
        Assert.That(display.BorderBox, Is.EqualTo(new LogicalBounds(0, 10, 100, 30)));
        Assert.That(scrolled.TryGetClip(second, out var clip), Is.True);
        Assert.That(clip, Is.EqualTo(new LogicalBounds(0, 10, 100, 30)));
    }

    private static UiElement Block(double width, double height)
    {
        var element = new UiElement();
        element.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        element.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width));
        if (height > 0) element.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height));
        return element;
    }
}

[TestFixture]
public sealed class TreeViewBranchGuideCaptureCoverageTests
{
    [Test]
    public void ExpandedTreeCapturesClippedBranchCoreAndHaloRectangles()
    {
        var root = new UiRoot(); root.SetThemeStyleSheets([]);
        var tree = new TreeView();
        tree.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(180));
        tree.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(80));
        tree.LocalStyle.Set(StyleProperties.TreeViewBranchLineColor, new RgbColor(30, 40, 50));
        tree.LocalStyle.Set(StyleProperties.TreeViewBranchHaloColor, new RgbColor(220, 230, 240));
        tree.LocalStyle.Set(StyleProperties.TreeViewBranchLineWidth, 1d);
        var parent = new TreeNode("parent") { IsExpanded = true };
        parent.AddNode(new TreeNode("first"));
        parent.AddNode(new TreeNode("second"));
        tree.AddNode(parent); root.AddChild(tree);
        InlineTextPreparer prepareInline = (runs, family, size, width, alignment, whiteSpace, weight) =>
            new PreparedInlineTextLayout(new PreparedTextLayout(size, width, 0, Array.Empty<PreparedTextLine>()),
                new Dictionary<int, IReadOnlyList<LogicalBounds>>());
        TextContentMeasurer measure = (text, family, size, wrap, weight, identity, _) => new TextContentMetrics(text.Length * 7, 7, 14);
        using var coordinator = new ControlCoordinator(root, () => { }, prepareInline: prepareInline, measureText: measure);
        coordinator.Update(new LogicalBounds(0, 0, 180, 80));

        using ControlFrame frame = coordinator.Capture();
        TreeViewBranchGuidesDrawing guides = frame.DrawOrder.Select(entry => entry.Drawing)
            .OfType<TreeViewBranchGuidesDrawing>().Single();
        Assert.That(guides.CoreColour, Is.EqualTo(new RgbColor(30, 40, 50)));
        Assert.That(guides.HaloColour, Is.EqualTo(new RgbColor(220, 230, 240)));
        Assert.That(guides.Cores.Count, Is.GreaterThanOrEqualTo(3));
        Assert.That(guides.Halos.Count, Is.EqualTo(guides.Cores.Count));
        Assert.That(guides.Cores.All(bounds => bounds.Width > 0 && bounds.Height > 0), Is.True);
    }

    [Test]
    public void ExpandedTreeDrawsBranchGuidesByDefaultAndNullSuppressesThem()
    {
        var root = new UiRoot(); root.SetThemeStyleSheets([]);
        var tree = new TreeView();
        tree.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(180));
        tree.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(80));
        var parent = new TreeNode("parent") { IsExpanded = true };
        parent.AddNode(new TreeNode("child")); tree.AddNode(parent); root.AddChild(tree);
        InlineTextPreparer prepareInline = (runs, family, size, width, alignment, whiteSpace, weight) =>
            new PreparedInlineTextLayout(new PreparedTextLayout(size, width, 0, Array.Empty<PreparedTextLine>()),
                new Dictionary<int, IReadOnlyList<LogicalBounds>>());
        TextContentMeasurer measure = (text, family, size, wrap, weight, identity, _) => new TextContentMetrics(text.Length * 7, 7, 14);
        using var coordinator = new ControlCoordinator(root, () => { }, prepareInline: prepareInline, measureText: measure);
        coordinator.Update(new LogicalBounds(0, 0, 180, 80));

        using (ControlFrame frame = coordinator.Capture())
        {
            TreeViewBranchGuidesDrawing guides = frame.DrawOrder.Select(entry => entry.Drawing)
                .OfType<TreeViewBranchGuidesDrawing>().Single();
            Assert.That(guides.CoreColour, Is.EqualTo(new RgbColor(0x80, 0x88, 0x8c)));
        }

        tree.LocalStyle.Set(StyleProperties.TreeViewBranchLineColor, (RgbColor?)null);
        coordinator.Update(new LogicalBounds(0, 0, 180, 80));
        using ControlFrame suppressedFrame = coordinator.Capture();
        Assert.That(suppressedFrame.DrawOrder.Select(entry => entry.Drawing).OfType<TreeViewBranchGuidesDrawing>(), Is.Empty);
    }
}
