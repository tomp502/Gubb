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
    public void DisplayTransformComposesParentAfterChildAndInvertsMirroredBounds()
    {
        DisplayTransform child = new(-2, 3, 5, 7);
        DisplayTransform parent = new(4, -1, -2, 10);
        DisplayTransform combined = parent.Compose(child);
        LogicalBounds source = new(1, 2, 3, 4);
        LogicalBounds displayed = combined.Map(source);

        Assert.That(DisplayTransform.Identity.IsIdentity, Is.True);
        Assert.That(combined.IsInvertible, Is.True);
        Assert.That(combined.Map(2, 4), Is.EqualTo((2d, -9d)));
        Assert.That(displayed, Is.EqualTo(new LogicalBounds(-14, -15, 24, 12)));
        Assert.That(combined.InverseMap(displayed), Is.EqualTo(source));
        Assert.That(new DisplayTransform(0, 1, 0, 0).IsInvertible, Is.False);
    }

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
    public void AConcaveClipKeepsBothSidesAndLeavesTheCentreOpen()
    {
        var contour = new ShapeContour([(0, 0), (10, 0), (10, 10), (7, 10), (7, 3), (3, 3), (3, 10), (0, 10)]);
        ReadOnlyMemory<byte> row = contour.GetCoverageMask(1, 5, 8, 1);
        Assert.That(row.ToArray(), Is.EqualTo(new byte[] { 255, 255, 0, 0, 0, 0, 255, 255 }));
        Assert.That(contour.Contains(5, 5), Is.False);
        Assert.That(contour.Contains(5, 2), Is.True);
    }

    [Test]
    public void ShapeCoverageMaskAntialiasesDiagonalAndFractionalEdgesAndCachesArea()
    {
        var diagonal = new ShapeContour([(0, 0), (4, 0), (0, 4)]);
        ReadOnlyMemory<byte> coverage = diagonal.GetCoverageMask(0, 0, 4, 4);

        Assert.That(coverage.Length, Is.EqualTo(16));
        Assert.That(coverage.Span[0], Is.EqualTo(255));
        Assert.That(coverage.Span[3], Is.EqualTo(128));
        Assert.That(coverage.Span[15], Is.Zero);
        Assert.That(diagonal.GetCoverageMask(0, 0, 4, 4).Equals(coverage), Is.True);
        ShapeContour mapped = diagonal.Map(1.25, 1.25, 0.25, 0.5);
        ReadOnlyMemory<byte> scaled = mapped.GetCoverageMask(0, 0, 6, 6);
        Assert.That(scaled.Span[0], Is.EqualTo(96));
        Assert.That(diagonal.Map(1.25, 1.25, 0.25, 0.5).GetCoverageMask(0, 0, 6, 6), Is.EqualTo(scaled));

        var fractional = new ShapeContour([(0.25, 0), (1.25, 0), (1.25, 1), (0.25, 1)]);
        ReadOnlyMemory<byte> clipped = fractional.GetCoverageMask(1, 0, 1, 1);
        Assert.That(clipped.Span[0], Is.EqualTo(64));
    }

    [Test]
    public void ShapeCannotSampleAnEmptyBackdropInsteadOfTheContentBehindIt()
    {
        using var root = new UiRoot();
        UiElement panel = Block(80, 50);
        panel.LocalStyle.Set(StyleProperties.ClipPath, ClipShape.ParseCss(
            "shape(from 0 0, line to 100% 0, line to 0 100%, close)"));
        panel.LocalStyle.Set(StyleProperties.BackdropFilterBlur, 4);
        root.AddChild(panel);

        var error = Assert.Throws<LayoutValidationException>(() => Layout(root, 100, 60));
        Assert.That(error!.Message, Does.Contain("shape clip and backdrop blur"));
    }

    [Test]
    public void ACurvedParentClipsItsTranslatedButtonAndLetsClicksThroughTheCutout()
    {
        using var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        Button behind = PositionedButton("behind", 0);
        UiElement panel = Block(80, 50);
        panel.LocalStyle.Set(LayoutProperties.Position, PositionMode.Relative);
        panel.LocalStyle.Set(LayoutProperties.ZIndex, 1);
        panel.LocalStyle.Set(StyleProperties.Transform,
            new TransformList(TransformOperation.Translate(TransformLength.Pixels(10), TransformLength.Pixels(0))));
        panel.LocalStyle.Set(StyleProperties.ClipPath, ClipShape.ParseCss(
            "shape(from 0 0, line to 50% 0, curve to 50% 100% with 75% 0 / 75% 100%, line to 0 100%, close)"));
        Button front = PositionedButton("front", 0);
        panel.AddChild(front);
        root.AddChild(behind);
        root.AddChild(panel);
        using var coordinator = Coordinator(root, 100, 60);
        coordinator.SetKeyboardFocus(true);
        var clicks = new List<string>();
        behind.Click += (_, _) => clicks.Add("behind");
        front.Click += (_, _) => clicks.Add("front");

        // At the midpoint the cubic reaches x = 55, then the panel translates by 10.
        coordinator.PointerPressed(63, 25);
        coordinator.PointerReleased(63, 25);
        coordinator.PointerPressed(67, 25);
        coordinator.PointerReleased(67, 25);
        Assert.That(clicks, Is.EqualTo(new[] { "front", "behind" }));

        using ControlFrame frame = coordinator.Capture();
        ShapeContour contour = frame.DrawOrder.SelectMany(entry => entry.OpacityGroups ?? [])
            .First(group => group.Owner == panel).Shape!;
        ReadOnlySpan<byte> row = contour.GetCoverageMask(0, 25, 100, 1).Span;
        Assert.That(row[63], Is.EqualTo(255));
        Assert.That(row[67], Is.Zero);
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

    [TestCase(false)]
    [TestCase(true)]
    public void WheelAndPreviewFollowLiveTransformsOnAnOpacityGroupOrItsRoot(bool transformRoot)
    {
        using var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        root.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        UiElement panel = Block(30, 30);
        panel.LocalStyle.Set(StyleProperties.Opacity, 0.5);
        root.AddChild(panel);
        using var coordinator = Coordinator(root, 100, 60);
        UiElement owner = transformRoot ? root : panel;
        int received = 0;
        panel.PointerWheel += (_, _) => received++;

        coordinator.PointerWheelDistance(50, 10, 0, -6);
        Assert.That(received, Is.Zero);

        owner.LocalStyle.Set(StyleProperties.Transform, TransformList.ParseCss("translate(40px, 0px)"));
        coordinator.PointerWheelDistance(50, 10, 0, -6);
        Assert.That(received, Is.EqualTo(1));
        var viewport = new LogicalBounds(0, 0, 100, 60);
        Assert.That(coordinator.TryHitTestPreviewElement(50, 10, viewport, out UiElement? hit), Is.True);
        Assert.That(hit, Is.SameAs(panel));

        owner.LocalStyle.Clear(StyleProperties.Transform);
        coordinator.PointerWheelDistance(50, 10, 0, -6);
        Assert.That(received, Is.EqualTo(1));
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
    public void Innermost_interleaved_groups_keep_first_group_order_and_decoration_first()
    {
        var root = new UiRoot();
        UiElement firstGroup = new();
        UiElement secondGroup = new();
        var bounds = new LogicalBounds(0, 0, 10, 10);
        LayoutPaintEntry[] entries =
        [
            new(firstGroup, firstGroup, null, bounds, bounds, ContentOnly: true, AtomicGroups: [firstGroup]),
            new(secondGroup, secondGroup, null, bounds, bounds, DecorationOnly: true, AtomicGroups: [secondGroup]),
            new(firstGroup, firstGroup, null, bounds, bounds, DecorationOnly: true, AtomicGroups: [firstGroup]),
            new(secondGroup, secondGroup, null, bounds, bounds, ContentOnly: true, AtomicGroups: [secondGroup])
        ];

        IReadOnlyList<LayoutPaintEntry> ordered = LayoutPaintOrder.ApplyStackingOrder(root, entries,
            new Dictionary<UiElement, int>(ReferenceEqualityComparer.Instance));

        Assert.That(ordered.Select(entry => (entry.Owner, entry.DecorationOnly)), Is.EqualTo(new[]
        {
            (firstGroup, true), (firstGroup, false),
            (secondGroup, true), (secondGroup, false)
        }));
    }

    [Test]
    public void StaticOpacityGroupContainsPositionedChildAndRefreshesAtOneWithoutRelayout()
    {
        var root = new UiRoot(); root.SetThemeStyleSheets([]);
        var opacityGroup = Block(80, 50);
        opacityGroup.LocalStyle.Set(StyleProperties.Opacity, 0.5);
        Button nestedHigh = PositionedButton("nested-high", 100);
        opacityGroup.AddChild(nestedHigh);
        Button external = PositionedButton("external", 2);
        root.AddChild(opacityGroup);
        root.AddChild(external);
        using var coordinator = Coordinator(root, 100, 60);
        BlockLayoutResult layout = coordinator.GetCompletedBlockLayout()!;
        int nestedClicks = 0, externalClicks = 0;
        nestedHigh.Click += (_, _) => nestedClicks++;
        external.Click += (_, _) => externalClicks++;
        coordinator.SetKeyboardFocus(true);

        using ControlFrame translucent = coordinator.Capture();
        string[] translucentCaptions = translucent.DrawOrder.Select(entry => entry.Drawing).OfType<ButtonDrawing>()
            .Select(drawing => drawing.Caption).ToArray();
        Assert.That(translucentCaptions, Is.EqualTo(new[] { "nested-high", "external" }));
        coordinator.PointerPressed(20, 20);
        coordinator.PointerReleased(20, 20);

        opacityGroup.LocalStyle.Set(StyleProperties.Opacity, 1);
        IReadOnlyList<LayoutPaintEntry> refreshed = layout.GetCurrentPaintOrder(root);
        Assert.That(refreshed.Where(entry => entry.Owner is Button && entry.ContentOnly)
            .Select(entry => ((Button)entry.Owner).Caption), Is.EqualTo(new[] { "external", "nested-high" }));
        using (ControlFrame opaque = coordinator.Capture())
        {
            string[] captions = opaque.DrawOrder.Select(entry => entry.Drawing).OfType<ButtonDrawing>()
                .Select(drawing => drawing.Caption).ToArray();
            Assert.That(captions, Is.EqualTo(new[] { "external", "nested-high" }));
        }
        coordinator.PointerPressed(20, 20);
        coordinator.PointerReleased(20, 20);

        Assert.That(externalClicks, Is.EqualTo(1));
        Assert.That(nestedClicks, Is.EqualTo(1));
        Assert.That(translucent.DrawOrder.Select(entry => entry.Drawing).OfType<ButtonDrawing>()
            .Select(drawing => drawing.Caption), Is.EqualTo(new[] { "nested-high", "external" }));
    }

    [Test]
    public void BlockCaptureSharesOpacityGroupsWithinNestedBoundaries()
    {
        using var root = new UiRoot();
        root.SetThemeStyleSheets([]);

        UiElement outer = Block(90, 55);
        outer.LocalStyle.Set(StyleProperties.Opacity, 0.8);
        UiElement inner = Block(70, 40);
        inner.LocalStyle.Set(StyleProperties.Opacity, 0.6);
        Button first = PositionedButton("first", 0);
        Button second = PositionedButton("second", 0);
        Button outerSibling = PositionedButton("outer-sibling", 0);
        inner.AddChild(first);
        inner.AddChild(second);
        outer.AddChild(inner);
        outer.AddChild(outerSibling);
        root.AddChild(outer);
        using var coordinator = Coordinator(root, 100, 60);

        using ControlFrame frame = coordinator.Capture();
        IReadOnlyList<CapturedOpacityGroup> GroupsFor(string caption) => frame.DrawOrder
            .Where(entry => entry.Drawing is ButtonDrawing drawing && drawing.Caption == caption)
            .Select(entry => entry.OpacityGroups!)
            .Single();

        IReadOnlyList<CapturedOpacityGroup> firstGroups = GroupsFor("first");
        IReadOnlyList<CapturedOpacityGroup> secondGroups = GroupsFor("second");
        IReadOnlyList<CapturedOpacityGroup> outerSiblingGroups = GroupsFor("outer-sibling");

        Assert.That(firstGroups, Is.SameAs(secondGroups));
        Assert.That(firstGroups.Select(group => group.Owner), Is.EqualTo(new UiElement[] { outer, inner }));
        Assert.That(outerSiblingGroups.Select(group => group.Owner), Is.EqualTo(new UiElement[] { outer }));
    }

    [Test]
    public void RootOpacityGroupsManualPlacementReplay()
    {
        var root = new UiRoot();
        root.LocalStyle.Set(StyleProperties.Opacity, 0.5);
        var button = new Button("manual");
        root.AddChild(button);
        using var coordinator = new ControlCoordinator(
            [new ControlPlacement(button, new LogicalBounds(4, 3, 30, 20))], null, static () => { }, root);

        using ControlFrame frame = coordinator.Capture();
        var context = new ControlDrawingReplayTests.RecordingContext();
        frame.Draw(context, new LogicalBounds(0, 0, 40, 30));

        Assert.That(context.OpacityGroups, Has.Count.EqualTo(1));
        Assert.That(context.OpacityGroups[0].Opacity, Is.EqualTo(0.5));
        Assert.That(context.OpacityGroups[0].Bounds, Is.EqualTo(new LogicalBounds(4, 3, 30, 20)));
    }

    [Test]
    public void HoverOpacityCreatesAndRemovesReplayGroupWithoutTransition()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        root.SetStyleSheets([new StyleSheet([new StyleRule("button:hover",
            new StyleDeclaration<double>(StyleProperties.Opacity, StyleValue<double>.From(0.5)))])]);
        root.AddChild(PositionedButton("hover", 0));
        using var coordinator = Coordinator(root, 100, 60);

        using (ControlFrame initial = coordinator.Capture())
        {
            var context = new ControlDrawingReplayTests.RecordingContext();
            initial.Draw(context, new LogicalBounds(0, 0, 100, 60));
            Assert.That(context.OpacityGroups, Is.Empty);
        }

        coordinator.PointerMoved(20, 20);
        using (ControlFrame hovered = coordinator.Capture())
        {
            var context = new ControlDrawingReplayTests.RecordingContext();
            hovered.Draw(context, new LogicalBounds(0, 0, 100, 60));
            Assert.That(context.OpacityGroups, Has.Count.EqualTo(1));
            Assert.That(context.OpacityGroups[0].Opacity, Is.EqualTo(0.5));
        }

        coordinator.PointerMoved(95, 55);
        using ControlFrame left = coordinator.Capture();
        var leftContext = new ControlDrawingReplayTests.RecordingContext();
        left.Draw(leftContext, new LogicalBounds(0, 0, 100, 60));
        Assert.That(leftContext.OpacityGroups, Is.Empty);
    }

    [Test]
    public void TransformedControlOpacityCreatesAndRemovesReplayGroupWithoutRelayout()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        Button button = PositionedButton("transformed", 0);
        button.LocalStyle.Set(StyleProperties.Transform,
            new TransformList(TransformOperation.Scale(1, 1)));
        root.AddChild(button);
        using var coordinator = Coordinator(root, 100, 60);

        button.LocalStyle.Set(StyleProperties.Opacity, 0.5);
        using (ControlFrame translucent = coordinator.Capture())
        {
            var context = new ControlDrawingReplayTests.RecordingContext();
            translucent.Draw(context, new LogicalBounds(0, 0, 100, 60));
            Assert.That(context.OpacityGroups, Has.Count.EqualTo(1));
        }

        button.LocalStyle.Set(StyleProperties.Opacity, 1);
        using ControlFrame opaque = coordinator.Capture();
        var opaqueContext = new ControlDrawingReplayTests.RecordingContext();
        opaque.Draw(opaqueContext, new LogicalBounds(0, 0, 100, 60));
        Assert.That(opaqueContext.OpacityGroups, Is.Empty);
    }

    [Test]
    public void ProjectedBoundsAndClipUseTransformedAncestorGeometry()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        UiElement parent = Block(80, 50);
        parent.LocalStyle.Set(StyleProperties.Transform,
            new TransformList(TransformOperation.Translate(TransformLength.Pixels(5), TransformLength.Pixels(0)),
                TransformOperation.Scale(2, 1)));
        UiElement child = Block(20, 10);
        parent.AddChild(child);
        root.AddChild(parent);

        BlockLayoutResult layout = Layout(root, 100, 60);

        Assert.That(layout.TryGetBounds(child, out LayoutBox logical), Is.True);
        Assert.That(layout.TryGetProjectedBounds(child, out LayoutBox projected), Is.True);
        Assert.That(projected.BorderBox, Is.EqualTo(new LogicalBounds(-35, 0, 40, 10)));
        Assert.That(logical.BorderBox, Is.Not.EqualTo(projected.BorderBox));
        Assert.That(layout.TryGetProjectedClip(child, out LogicalBounds clip), Is.True);
        Assert.That(clip, Is.EqualTo(new LogicalBounds(0, 0, 5, 10)));
    }

    [Test]
    public void ProjectingUntransformedPaintEntryWithMultipleClipsKeepsEntryWithoutAllocating()
    {
        var root = new UiRoot();
        UiElement outerViewport = Block(90, 50);
        outerViewport.LocalStyle.Set(LayoutProperties.OverflowX, OverflowMode.Clip);
        outerViewport.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Clip);
        UiElement innerViewport = Block(70, 35);
        innerViewport.LocalStyle.Set(LayoutProperties.OverflowX, OverflowMode.Clip);
        innerViewport.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Clip);
        UiElement content = Block(60, 25);
        outerViewport.AddChild(innerViewport);
        innerViewport.AddChild(content);
        root.AddChild(outerViewport);

        BlockLayoutResult layout = Layout(root, 100, 60);
        LayoutPaintEntry entry = layout.PaintOrder.Single(paintEntry =>
            ReferenceEquals(paintEntry.Owner, content) && paintEntry.ContentOnly);

        Assert.That(entry.ClipOwners, Has.Count.GreaterThanOrEqualTo(2));
        for (int index = 0; index < 256; index++)
            layout.ProjectEntry(entry);

        bool unchanged = true;
        long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int index = 0; index < 1024; index++)
            unchanged &= ReferenceEquals(layout.ProjectEntry(entry), entry);
        long allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

        Assert.That(unchanged, Is.True);
        Assert.That(allocatedBytes, Is.Zero);
    }

    [Test]
    public void CaptureKeepsProjectedAncestorClipWhenNestedTransformsCancel()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        UiElement parent = Block(30, 24);
        parent.LocalStyle.Set(LayoutProperties.OverflowX, OverflowMode.Clip);
        parent.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Clip);
        parent.LocalStyle.Set(StyleProperties.Transform,
            new TransformList(TransformOperation.TranslateX(TransformLength.Pixels(10))));
        Button button = PositionedButton("cancelled", 0);
        button.LocalStyle.Set(StyleProperties.Transform,
            new TransformList(TransformOperation.TranslateX(TransformLength.Pixels(-10))));
        parent.AddChild(button);
        root.AddChild(parent);
        using var coordinator = Coordinator(root, 100, 60);

        using ControlFrame frame = coordinator.Capture();

        CapturedControl captured = frame.Controls.Single(entry => ReferenceEquals(entry.Origin, button));
        Assert.That(captured.Transform, Is.Null, "The child's composed transform is identity.");
        Assert.That(captured.Bounds.X, Is.EqualTo(10));
        Assert.That(captured.Clip, Is.EqualTo(new LogicalBounds(10, 10, 30, 14)),
            "The ancestor's translated overflow clip still limits the direct identity draw.");
    }

    [Test]
    public void TransformAddedAfterLayoutCreatesStaticStackingContext()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        UiElement group = Block(80, 50);
        Button nestedHigh = PositionedButton("nested-high", 100);
        Button external = PositionedButton("external", 2);
        group.AddChild(nestedHigh);
        root.AddChild(group);
        root.AddChild(external);
        using var coordinator = Coordinator(root, 100, 60);

        using (ControlFrame initial = coordinator.Capture())
        {
            string[] captions = initial.DrawOrder.Select(entry => entry.Drawing).OfType<ButtonDrawing>()
                .Select(drawing => drawing.Caption).ToArray();
            Assert.That(captions, Is.EqualTo(new[] { "external", "nested-high" }));
        }

        group.LocalStyle.Set(StyleProperties.Transform,
            new TransformList(TransformOperation.Scale(1, 1)));
        using ControlFrame transformed = coordinator.Capture();
        string[] transformedCaptions = transformed.DrawOrder.Select(entry => entry.Drawing).OfType<ButtonDrawing>()
            .Select(drawing => drawing.Caption).ToArray();
        Assert.That(transformedCaptions, Is.EqualTo(new[] { "nested-high", "external" }));
    }

    [Test]
    public void TransformedStaticAncestorContainsAbsoluteChildren()
    {
        var root = new UiRoot();
        UiElement spacer = Block(100, 20);
        UiElement transformed = Block(80, 40);
        transformed.LocalStyle.Set(StyleProperties.Transform,
            new TransformList(TransformOperation.Scale(1, 1)));
        UiElement absolute = Block(10, 10);
        absolute.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
        absolute.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(7));
        absolute.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(6));
        transformed.AddChild(absolute);
        root.AddChild(spacer);
        root.AddChild(transformed);

        BlockLayoutResult layout = Layout(root, 100, 80);

        Assert.That(layout.TryGetBounds(absolute, out LayoutBox bounds), Is.True);
        Assert.That(bounds.BorderBox, Is.EqualTo(new LogicalBounds(7, 26, 10, 10)));
    }

    [Test]
    public void TransformClassChangesRebuildAbsoluteContainingBlock()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        root.SetStyleSheets([new StyleSheet([new StyleRule(".transformed",
            new StyleDeclaration<TransformList>(StyleProperties.Transform,
                StyleValue<TransformList>.From(new TransformList(TransformOperation.Scale(1, 1)))))])]);
        UiElement spacer = Block(100, 20);
        UiElement containingBlock = Block(80, 40);
        var absolute = new Button("absolute");
        absolute.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
        absolute.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(7));
        absolute.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(6));
        absolute.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(10));
        absolute.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(10));
        containingBlock.AddChild(absolute);
        root.AddChild(spacer);
        root.AddChild(containingBlock);
        using var coordinator = Coordinator(root, 100, 80);
        LogicalBounds host = new(0, 0, 100, 80);

        Assert.That(coordinator.GetCompletedBlockLayout()!.TryGetBounds(absolute, out LayoutBox initial), Is.True);
        Assert.That(initial.BorderBox.Y, Is.EqualTo(6));

        containingBlock.AddClass("transformed");
        coordinator.Update(host);
        Assert.That(coordinator.GetCompletedBlockLayout()!.TryGetBounds(absolute, out LayoutBox transformed), Is.True);
        Assert.That(transformed.BorderBox.Y, Is.EqualTo(26));

        containingBlock.RemoveClass("transformed");
        coordinator.Update(host);
        Assert.That(coordinator.GetCompletedBlockLayout()!.TryGetBounds(absolute, out LayoutBox restored), Is.True);
        Assert.That(restored.BorderBox.Y, Is.EqualTo(6));
    }

    [Test]
    public void TransformTransitionKeepsLayoutDuringSamplesAndRefreshesAtCompletion()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        root.SetStyleSheets([new StyleSheet([
            new StyleRule("div", new StyleDeclaration<TransitionList>(StyleProperties.Transition,
                StyleValue<TransitionList>.From(new TransitionList(
                    new TransitionEntry(TransitionProperty.Transform, 1, TransitionEasing.Linear))))),
            new StyleRule(".transformed", new StyleDeclaration<TransformList>(StyleProperties.Transform,
                StyleValue<TransformList>.From(new TransformList(TransformOperation.Scale(1, 1)))))
        ])]);
        UiElement spacer = Block(100, 20);
        UiElement containingBlock = Block(80, 40);
        containingBlock.Tag = "div";
        var absolute = new Button("absolute");
        absolute.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
        absolute.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(7));
        absolute.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(6));
        absolute.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(10));
        absolute.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(10));
        containingBlock.AddChild(absolute);
        root.AddChild(spacer);
        root.AddChild(containingBlock);
        using var coordinator = Coordinator(root, 100, 80);
        LogicalBounds host = new(0, 0, 100, 80);

        containingBlock.AddClass("transformed");
        coordinator.Update(host);
        BlockLayoutResult entered = coordinator.GetCompletedBlockLayout()!;
        Assert.That(entered.TryGetBounds(absolute, out LayoutBox transformed), Is.True);
        Assert.That(transformed.BorderBox.Y, Is.EqualTo(26));
        Assert.That(containingBlock.HasActiveTransformTransition, Is.True);

        coordinator.AdvanceTransitions(System.Diagnostics.Stopwatch.GetTimestamp() +
            System.Diagnostics.Stopwatch.Frequency / 2);
        coordinator.Update(host);
        Assert.That(coordinator.GetCompletedBlockLayout(), Is.SameAs(entered));

        containingBlock.RemoveClass("transformed");
        coordinator.Update(host);
        BlockLayoutResult exiting = coordinator.GetCompletedBlockLayout()!;
        Assert.That(exiting.TryGetBounds(absolute, out LayoutBox restored), Is.True);
        Assert.That(restored.BorderBox.Y, Is.EqualTo(26));
        Assert.That(containingBlock.HasActiveTransformTransition, Is.True);

        coordinator.AdvanceTransitions(System.Diagnostics.Stopwatch.GetTimestamp() +
            System.Diagnostics.Stopwatch.Frequency * 2);
        coordinator.Update(host);
        BlockLayoutResult settled = coordinator.GetCompletedBlockLayout()!;
        Assert.That(settled, Is.Not.SameAs(exiting));
        Assert.That(settled.TryGetBounds(absolute, out LayoutBox final), Is.True);
        Assert.That(final.BorderBox.Y, Is.EqualTo(6));
        Assert.That(containingBlock.HasActiveTransformTransition, Is.False);
    }

    [Test]
    public void TransformToNoneTransitionRefreshesScrollRangeAtCompletion()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        root.SetStyleSheets([new StyleSheet([
            new StyleRule("div", new StyleDeclaration<TransitionList>(StyleProperties.Transition,
                StyleValue<TransitionList>.From(new TransitionList(
                    new TransitionEntry(TransitionProperty.Transform, 1, TransitionEasing.Linear))))),
            new StyleRule(".translated", new StyleDeclaration<TransformList>(StyleProperties.Transform,
                StyleValue<TransformList>.From(new TransformList(
                    TransformOperation.TranslateX(TransformLength.Pixels(100))))))
        ])]);
        UiElement viewport = Block(100, 40);
        viewport.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        viewport.LocalStyle.Set(LayoutProperties.OverflowX, OverflowMode.Auto);
        viewport.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        UiElement content = Block(100, null);
        content.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        UiElement spacer = Block(100, 20);
        UiElement containingBlock = Block(100, 40);
        containingBlock.Tag = "div";
        content.AddChild(spacer);
        content.AddChild(containingBlock);
        viewport.AddChild(content);
        root.AddChild(viewport);
        using var coordinator = Coordinator(root, 100, 40);
        LogicalBounds host = new(0, 0, 100, 40);

        containingBlock.AddClass("translated");
        coordinator.Update(host);
        BlockLayoutResult entering = coordinator.GetCompletedBlockLayout()!;
        Assert.That(entering.TryGetScrollState(viewport, out var enteringScroll), Is.True);
        Assert.That(enteringScroll.ExtentX, Is.EqualTo(200));
        Assert.That(containingBlock.HasActiveTransformTransition, Is.True);

        coordinator.AdvanceTransitions(System.Diagnostics.Stopwatch.GetTimestamp() +
            System.Diagnostics.Stopwatch.Frequency / 2);
        coordinator.Update(host);

        containingBlock.RemoveClass("translated");
        coordinator.Update(host);
        BlockLayoutResult exiting = coordinator.GetCompletedBlockLayout()!;
        Assert.That(exiting.TryGetScrollState(viewport, out var exitingScroll), Is.True);
        Assert.That(exitingScroll.ExtentX, Is.GreaterThan(100));
        Assert.That(containingBlock.HasActiveTransformTransition, Is.True);

        coordinator.AdvanceTransitions(System.Diagnostics.Stopwatch.GetTimestamp() +
            System.Diagnostics.Stopwatch.Frequency * 2);
        coordinator.Update(host);
        BlockLayoutResult settled = coordinator.GetCompletedBlockLayout()!;
        Assert.That(settled, Is.Not.SameAs(exiting));
        Assert.That(settled.TryGetScrollState(viewport, out var settledScroll), Is.True);
        Assert.That(settledScroll.ExtentX, Is.EqualTo(100));
        Assert.That(containingBlock.HasActiveTransformTransition, Is.False);
    }

    [Test]
    public void TransformedContentExpandsScrollExtentsWithoutChangingLayoutBounds()
    {
        var root = new UiRoot();
        UiElement viewport = Block(100, 40);
        viewport.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        viewport.LocalStyle.Set(LayoutProperties.OverflowX, OverflowMode.Auto);
        viewport.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        UiElement content = Block(100, null);
        UiElement child = Block(20, 10);
        child.LocalStyle.Set(StyleProperties.Transform,
            new TransformList(TransformOperation.Translate(TransformLength.Pixels(100), TransformLength.Pixels(60))));
        content.AddChild(child);
        viewport.AddChild(content);
        root.AddChild(viewport);

        BlockLayoutResult layout = Layout(root, 100, 40);

        Assert.That(layout.TryGetScrollState(viewport, out var scroll), Is.True);
        Assert.That(scroll.ExtentX, Is.EqualTo(120));
        Assert.That(scroll.ExtentY, Is.EqualTo(70));
        Assert.That(layout.TryGetBounds(child, out LayoutBox logical), Is.True);
        Assert.That(logical.BorderBox.X, Is.EqualTo(0));
        Assert.That(logical.BorderBox.Y, Is.EqualTo(0));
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
            .Single(item => item.entry.Bounds == siblingBounds &&
                item.entry.Decoration?.Background == new RgbaColor(210, 220, 230, 255)).index;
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
        TextContentMeasurer measure = (text, family, size, wrap, weight, identity, _, _) => new TextContentMetrics(text.Length * 6, 6, 12);
        var coordinator = new ControlCoordinator(root, () => { }, measureText: measure);
        coordinator.Update(new LogicalBounds(0, 0, width, height));
        return coordinator;
    }
}

[TestFixture]
public sealed class ScrollSnapshotGeometryCoverageTests
{
    private static readonly TextContentMeasurer MeasureButtonText =
        (text, family, size, wrap, weight, identity, _, _) => new TextContentMetrics(text.Length * 6, 6, 12);

    [Test]
    public void ScrollCandidateMatchesFullLayoutAndKeepsTheSourceSnapshotUsable()
    {
        var root = new UiRoot();
        UiElement header = Block(100, 20);
        header.LocalStyle.Set(LayoutProperties.OverflowX, OverflowMode.Clip);
        header.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Clip);
        var viewport = Block(100, 40);
        viewport.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        viewport.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        UiElement content = Block(100, 0);
        content.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        UiElement first = Block(100, 30);
        UiElement second = Block(100, 30);
        UiElement third = Block(100, 30);
        third.LocalStyle.Set(StyleProperties.ClipPath, ClipShape.ParseCss(
            "shape(from 0 0, line to 50% 0, curve to 50% 100% with 75% 0 / 75% 100%, line to 0 100%, close)"));
        var button = new Button("Prepared label");
        button.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        button.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
        button.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(0));
        button.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(0));
        button.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        button.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(30));
        content.AddChild(first);
        content.AddChild(second);
        content.AddChild(third);
        viewport.AddChild(content);
        root.AddChild(header);
        root.AddChild(viewport);
        root.AddChild(button);
        BlockLayoutResult original = FullLayout(root, 100, 60);
        Assert.That(original.TryGetDisplayBounds(third, out LayoutBox originalThird), Is.True);
        PreparedTextLayout originalText = new(12, 80, 16, Array.Empty<PreparedTextLine>());
        original.ApplyPreparedText([(button, originalText)]);
        original.CommitScrollState();
        viewport.ScrollTo(0, 50);

        Assert.That(original.TryScroll(viewport, out BlockLayoutResult scrolled), Is.True);
        Assert.That(scrolled.TryGetPreparedText(button, out PreparedTextLayout copiedText), Is.True);
        Assert.That(copiedText, Is.SameAs(originalText));
        PreparedTextLayout updatedText = new(12, 90, 16, Array.Empty<PreparedTextLine>());
        scrolled.ApplyPreparedText([(button, updatedText)]);
        Assert.That(original.TryGetPreparedText(button, out PreparedTextLayout retainedText), Is.True);
        Assert.That(retainedText, Is.SameAs(originalText));
        BlockLayoutResult full = FullLayout(root, 100, 60);

        Assert.That(scrolled.TryGetClip(header, out LogicalBounds headerClip), Is.True);
        Assert.That(full.TryGetClip(header, out LogicalBounds fullHeaderClip), Is.True);
        Assert.That(headerClip, Is.EqualTo(fullHeaderClip));
        Assert.That(scrolled.TryGetDisplayBounds(third, out LayoutBox scrolledThird), Is.True);
        Assert.That(full.TryGetDisplayBounds(third, out LayoutBox fullThird), Is.True);
        Assert.That(scrolledThird, Is.EqualTo(fullThird));

        // A retained scroll must move the mask and its hit area together.
        var scrolledMask = scrolled.GetShapeContour(third)!.GetCoverageMask(0, 20, 100, 40);
        var fullMask = full.GetShapeContour(third)!.GetCoverageMask(0, 20, 100, 40);
        Assert.That(scrolledMask.ToArray(), Is.EqualTo(fullMask.ToArray()));
        Assert.That(scrolled.IsInsideShapeClips(third, 65, 45), Is.True);
        Assert.That(scrolled.IsInsideShapeClips(third, 72, 45), Is.False);

        Assert.That(scrolled.TryGetClip(third, out LogicalBounds thirdClip), Is.True);
        Assert.That(full.TryGetClip(third, out LogicalBounds fullThirdClip), Is.True);
        Assert.That(thirdClip, Is.EqualTo(fullThirdClip));
        Assert.That(scrolled.TryGetScrollState(viewport, out var scrolledState), Is.True);
        Assert.That(scrolledState.OffsetY, Is.EqualTo(50));
        Assert.That(thirdClip.Height, Is.GreaterThan(0));
        Assert.That(scrolled.TryGetClip(first, out LogicalBounds firstClip), Is.True);
        Assert.That(full.TryGetClip(first, out LogicalBounds fullFirstClip), Is.True);
        Assert.That(firstClip, Is.EqualTo(fullFirstClip));
        Assert.That(scrolled.TryGetDisplayBounds(header, out LayoutBox scrolledHeader), Is.True);
        Assert.That(full.TryGetDisplayBounds(header, out LayoutBox fullHeader), Is.True);
        Assert.That(scrolledHeader, Is.EqualTo(fullHeader));
        Assert.That(scrolled.PaintOrder.Select(EntryGeometry), Is.EqualTo(full.PaintOrder.Select(EntryGeometry)));

        Assert.That(original.TryGetDisplayBounds(third, out LayoutBox retainedThird), Is.True);
        Assert.That(retainedThird, Is.EqualTo(originalThird));
        Assert.That(original.TryGetClip(third, out LogicalBounds originalThirdClip), Is.True);
        Assert.That(originalThirdClip.Height, Is.Zero);
        Assert.That(original.TryGetClip(first, out LogicalBounds originalFirstClip), Is.True);
        Assert.That(originalFirstClip, Is.Not.EqualTo(firstClip));

        viewport.ScrollTo(0, 0);
        Assert.That(scrolled.TryScroll(viewport, out BlockLayoutResult returned), Is.True);
        BlockLayoutResult returnedFull = FullLayout(root, 100, 60);
        Assert.That(returned.TryGetDisplayBounds(third, out LayoutBox returnedThird), Is.True);
        Assert.That(returnedFull.TryGetDisplayBounds(third, out LayoutBox returnedFullThird), Is.True);
        Assert.That(returnedThird, Is.EqualTo(returnedFullThird));

        // Removing an earlier paint owner shifts the remaining entries in this snapshot only.
        Assert.That(returned.TryGetProjectedAncestorClip(third, out LogicalBounds beforeRemoval), Is.True);
        Assert.That(original.TryGetProjectedAncestorClip(content, out LogicalBounds contentClip), Is.True);
        root.RemoveChild(header);
        header.Dispose();
        returned.GetCurrentPaintOrder(root);
        Assert.That(returned.TryGetProjectedAncestorClip(third, out LogicalBounds afterRemoval), Is.True);
        Assert.That(afterRemoval, Is.EqualTo(beforeRemoval));
        Assert.That(original.TryGetProjectedAncestorClip(content, out LogicalBounds retainedClip), Is.True);
        Assert.That(retainedClip, Is.EqualTo(contentClip));
    }

    [Test]
    public void ScrollCandidateRebuildsNestedHorizontalAndVerticalClipOwners()
    {
        var root = new UiRoot();
        var outer = Block(100, 40);
        outer.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        outer.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        UiElement outerContent = Block(100, 0);
        outerContent.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        var inner = Block(100, 40);
        inner.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        inner.LocalStyle.Set(LayoutProperties.OverflowX, OverflowMode.Auto);
        inner.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        UiElement wide = Block(160, 0);
        wide.AddChild(Block(160, 50));
        inner.AddChild(wide);
        UiElement spacer = Block(100, 30);
        outerContent.AddChild(inner);
        outerContent.AddChild(spacer);
        outer.AddChild(outerContent);
        root.AddChild(outer);

        BlockLayoutResult original = FullLayout(root, 100, 40);
        Assert.That(original.TryGetBounds(outer, out LayoutBox outerBox), Is.True);
        Assert.That(original.TryGetBounds(inner, out LayoutBox innerBox), Is.True);
        Assert.That(innerBox.ContentBox, Is.EqualTo(outerBox.ContentBox),
            "The inner and outer owners intentionally have coincident scroll apertures.");
        original.CommitScrollState();
        inner.ScrollTo(30.5, 0);
        Assert.That(original.TryScroll(outer, out _), Is.False,
            "The unchanged outer offset cannot reuse the result while the inner viewport has a pending move.");
        Assert.That(original.TryScroll(inner, out BlockLayoutResult horizontal), Is.True);
        inner.LocalStyle.Set(StyleProperties.Opacity, 0.5);
        new StyleResolver().Update(root);
        horizontal.GetCurrentPaintOrder(root);
        outer.ScrollTo(0, 10);

        Assert.That(horizontal.TryScroll(outer, out BlockLayoutResult nested), Is.True);
        BlockLayoutResult full = FullLayout(root, 100, 40);

        Assert.That(nested.TryGetDisplayBounds(wide, out LayoutBox nestedWide), Is.True);
        Assert.That(full.TryGetDisplayBounds(wide, out LayoutBox fullWide), Is.True);
        Assert.That(nestedWide, Is.EqualTo(fullWide));
        Assert.That((nestedWide.BorderBox.X, nestedWide.BorderBox.Y), Is.EqualTo((-30.5d, -10d)));
        Assert.That(nestedWide.BorderBox.Height, Is.EqualTo(50));
        Assert.That(nested.TryGetClip(wide, out LogicalBounds nestedClip), Is.True);
        Assert.That(full.TryGetClip(wide, out LogicalBounds fullClip), Is.True);
        Assert.That(nestedClip, Is.EqualTo(fullClip));
        Assert.That(nestedClip.Height, Is.GreaterThan(0));
        Assert.That(nested.TryGetDisplayBounds(spacer, out LayoutBox nestedSpacer), Is.True);
        Assert.That(full.TryGetDisplayBounds(spacer, out LayoutBox fullSpacer), Is.True);
        Assert.That(nestedSpacer, Is.EqualTo(fullSpacer));
        Assert.That(nested.PaintOrder.Select(EntryGeometry), Is.EqualTo(full.PaintOrder.Select(EntryGeometry)));
    }

    [Test]
    public void FractionalNestedScrollRoundTripsKeepLogicalGeometryAndMatchFreshOutput()
    {
        var root = new UiRoot();
        var outer = Block(100, 40);
        outer.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        outer.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        UiElement outerContent = Block(100, 0);
        outerContent.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        var inner = Block(100, 40);
        inner.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        inner.LocalStyle.Set(LayoutProperties.OverflowX, OverflowMode.Auto);
        inner.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        inner.LocalStyle.Set(StyleProperties.Transform,
            new TransformList(TransformOperation.TranslateY(TransformLength.Pixels(-0.25))));
        UiElement innerContent = Block(160, 0);
        var button = new Button("fractional target");
        button.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        button.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
        button.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(160));
        button.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(70));
        button.LocalStyle.Set(LayoutProperties.MarginTop, 0);
        button.LocalStyle.Set(LayoutProperties.MarginRight, 0);
        button.LocalStyle.Set(LayoutProperties.MarginBottom, 0);
        button.LocalStyle.Set(LayoutProperties.MarginLeft, 0);
        button.LocalStyle.Set(StyleProperties.Transform,
            new TransformList(TransformOperation.TranslateX(TransformLength.Pixels(0.5))));
        var trailing = new Button("newly exposed target");
        trailing.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        trailing.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
        trailing.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        trailing.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(30));
        innerContent.AddChild(button);
        inner.AddChild(innerContent);
        outerContent.AddChild(inner);
        outerContent.AddChild(trailing);
        outer.AddChild(outerContent);
        root.AddChild(outer);

        BlockLayoutResult original = FullLayout(root, 100, 40);
        Assert.That(original.TryGetBounds(outer, out LayoutBox outerBounds), Is.True);
        Assert.That(outerBounds.ContentBox, Is.EqualTo(outerBounds.PaddingBox),
            "The zero-padding scroll owner has coincident content and padding edges.");
        Assert.That(original.TryGetBounds(inner, out LayoutBox innerBounds), Is.True);
        Assert.That(innerBounds.ContentBox, Is.EqualTo(innerBounds.PaddingBox));
        var originalPaintOrder = original.PaintOrder.Select(EntryGeometry).ToArray();
        var originalPlacements = original.Placements.Select(placement =>
            (placement.Control, placement.Bounds, placement.Clip)).ToArray();
        original.CommitScrollState();

        BlockLayoutResult current = original;
        void Scroll(UiElement viewport, double x, double y)
        {
            viewport.ScrollTo(x, y);
            Assert.That(current.TryScroll(viewport, out BlockLayoutResult candidate), Is.True,
                $"The supported fractional move on {viewport.GetType().Name} should reuse the existing layout.");

            BlockLayoutResult fresh = FullLayout(root, 100, 40);
            AssertScrollGeometryMatches(candidate, fresh, outer, outerContent, inner, innerContent, button, trailing);
            current = candidate;
        }

        Scroll(inner, 7.3, 5.7);
        Scroll(outer, 0, 2.3);
        Assert.That(current.TryGetProjectedAncestorClip(button, out LogicalBounds projectedAncestorClip), Is.True);
        Assert.That(projectedAncestorClip.X, Is.EqualTo(0).Within(0.000001));
        Assert.That(projectedAncestorClip.Right, Is.EqualTo(100).Within(0.000001));
        Assert.That(projectedAncestorClip.Y, Is.EqualTo(0).Within(0.000001));
        Assert.That(projectedAncestorClip.Bottom, Is.EqualTo(40 - 2.3 - 0.25).Within(0.000001),
            "The outer scroll and the inner transform move the aperture once each.");
        Assert.That(current.TryGetProjectedBounds(button, out LayoutBox projectedButton), Is.True);
        Assert.That(projectedButton.BorderBox.X, Is.EqualTo(-6.8).Within(0.000001));
        Scroll(inner, 2.6, 1.9);
        Scroll(inner, 7.3, 5.7);
        Scroll(outer, 0, 20);
        Assert.That(current.TryGetClip(trailing, out LogicalBounds newlyExposedClip), Is.True);
        Assert.That(newlyExposedClip.Height, Is.GreaterThan(0),
            "The control below the inner pane becomes visible when its clipped owner moves.");
        Scroll(outer, 0, 0);
        Scroll(inner, 0, 0);

        Assert.That(original.TryGetDisplayBounds(button, out LayoutBox retainedButton), Is.True);
        Assert.That(retainedButton.BorderBox, Is.EqualTo(new LogicalBounds(0, 0, 160, 70)),
            "Creating and returning through scroll candidates must not move the source snapshot.");
        Assert.That(original.TryGetBounds(button, out LayoutBox retainedLogicalButton), Is.True);
        Assert.That(retainedLogicalButton.BorderBox, Is.EqualTo(new LogicalBounds(0, 0, 160, 70)));
        Assert.That(original.PaintOrder.Select(EntryGeometry), Is.EqualTo(originalPaintOrder));
        Assert.That(original.Placements.Select(placement =>
            (placement.Control, placement.Bounds, placement.Clip)), Is.EqualTo(originalPlacements));
    }

    [Test]
    public void AllocatedScrollPanelScrollMatchesFreshGeometryWithTemplateCheckboxSpace()
    {
        var root = new UiRoot();
        var parent = new UiElement { Tag = "div" };
        parent.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        parent.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        parent.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(200));
        parent.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(150));

        var panel = new ScrollPanel(horizontalScrollBar: true);
        panel.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(200));
        panel.LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
        panel.LocalStyle.Set(LayoutProperties.FlexShrink, 1d);
        panel.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(0));
        panel.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        var list = new ListBox { CheckBoxes = true };
        list.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(400));
        list.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(300));
        list.SetItemTemplate(item =>
        {
            var content = new UiInstance();
            var label = new Label { Text = item.Text };
            label.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            content.AddChild(label);
            return content;
        });
        var first = new ListItem("first template row");
        var second = new ListItem("second template row");
        list.AddItem(first);
        list.AddItem(second);
        panel.Content.AddChild(list);
        parent.AddChild(panel);
        root.AddChild(parent);

        BlockLayoutResult original = FullLayout(root, 200, 300, MeasureScrollTemplateText);
        Assert.That(original.TryGetBounds(panel.Viewport, out LayoutBox viewportBounds), Is.True);
        Assert.That(viewportBounds.BorderBox.Height, Is.GreaterThan(0));
        Assert.That(original.TryGetScrollState(panel.Viewport, out var panelScroll), Is.True);
        Assert.That(panelScroll.ExtentX, Is.GreaterThan(panelScroll.Width));
        Assert.That(panelScroll.ExtentY, Is.GreaterThan(panelScroll.Height));
        Assert.That(original.TryGetBounds(list.Row(second)!, out LayoutBox rowBounds), Is.True);
        Label secondLabel = (Label)list.Row(second)!.InternalChildren.Single().InternalChildren.Single();
        Assert.That(original.TryGetBounds(secondLabel, out LayoutBox labelBounds), Is.True);
        Assert.That(labelBounds.ContentBox.X, Is.GreaterThanOrEqualTo(rowBounds.ContentBox.X + 24),
            "The template checkbox reserves the leading marker slot before its content.");
        original.CommitScrollState();

        panel.Viewport.ScrollTo(12.3, 18.7);
        Assert.That(original.TryScroll(panel.Viewport, out BlockLayoutResult reused), Is.True,
            "An allocated two-axis ScrollPanel viewport should reuse the established layout.");
        BlockLayoutResult full = FullLayout(root, 200, 300, MeasureScrollTemplateText);
        AssertScrollGeometryMatches(reused, full, panel, panel.Viewport, panel.Content, list, list.Row(first)!,
            list.Row(second)!, secondLabel);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Unsupported_scroll_geometry_refuses_reuse_and_matches_fresh_layout(bool listMarker)
    {
        var root = new UiRoot();
        UiElement viewport = Block(100, 20);
        viewport.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        viewport.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        UiElement content = Block(100, 0);
        content.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);

        if (listMarker)
        {
            UiElement list = new() { Tag = "ul" };
            list.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            list.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
            UiElement item = new() { Tag = "li" };
            item.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.ListItem);
            item.LocalStyle.Set(LayoutProperties.ListStyleType, ListStyleType.Decimal);
            item.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
            list.AddChild(item);
            content.AddChild(list);
        }
        else
        {
            content.AddChild(new UiText("mixed inline content"));
            content.AddChild(Block(100, 20));
        }

        UiElement target = Block(100, 20);
        content.AddChild(target);
        viewport.AddChild(content);
        root.AddChild(viewport);
        new StyleResolver().Update(root);
        var bounds = new LogicalBounds(0, 0, 100, 20);
        PlainTextPreparer prepareText = static (text, _, fontSize, width, _, _) =>
            new PreparedTextLayout(fontSize, width, fontSize,
                [new PreparedTextLine(fontSize * 0.8, Array.Empty<PreparedGlyph>(), fontSize)]);
        InlineTextPreparer prepareInline = static (_, _, fontSize, width, _, _, _, _) =>
            new PreparedInlineTextLayout(
                new PreparedTextLayout(fontSize, width, fontSize,
                    [new PreparedTextLine(fontSize * 0.8, Array.Empty<PreparedGlyph>(), fontSize)]),
                new Dictionary<int, IReadOnlyList<LogicalBounds>>());
        BlockLayoutResult initial = BlockLayout.Calculate(root, bounds, prepareText, prepareInline, MeasureButtonText);
        Assert.That(initial.TryGetScrollState(viewport, out var initialScroll), Is.True);
        Assert.That(initialScroll.ExtentY, Is.GreaterThan(initialScroll.Height));
        Assert.That(initial.TryGetBounds(target, out LayoutBox targetBox), Is.True);
        Assert.That(targetBox.BorderBox.Y, Is.GreaterThan(bounds.Bottom));
        Assert.That(initial.PaintOrder.Any(entry => listMarker
            ? entry.Marker is not null
            : ReferenceEquals(entry.Owner, content) && entry.Inline is not null), Is.True,
            "The selected fixture must contain the marker or mixed-inline paint entry that prevents reuse.");
        initial.CommitScrollState();

        double offset = Math.Min(targetBox.BorderBox.Y, initialScroll.ExtentY - initialScroll.Height);
        viewport.ScrollTo(0, offset);

        Assert.That(initial.TryScroll(viewport, out _), Is.False,
            "This content needs the full layout path to update its visible geometry.");
        BlockLayoutResult fresh = BlockLayout.Calculate(root, bounds, prepareText, prepareInline, MeasureButtonText);

        Assert.That(fresh.TryGetDisplayBounds(target, out LayoutBox displayed), Is.True);
        Assert.That(displayed.BorderBox.Y, Is.EqualTo(targetBox.BorderBox.Y - offset));
        Assert.That(fresh.TryGetClip(target, out LogicalBounds clip), Is.True);
        Assert.That(clip, Is.EqualTo(bounds));
    }

    [Test]
    public void SameOwnerToolbarClipReuseMatchesFreshLayoutAndPreservesItsSource()
    {
        var (root, toolbar, button) = CreateSameOwnerClipFixture();
        BlockLayoutResult original = FullLayout(root, 120, 32, MeasureButtonText);
        Assert.That(original.TryGetScrollState(toolbar, out var initialScroll), Is.True);
        Assert.That(initialScroll.ExtentY, Is.GreaterThan(initialScroll.Height));
        original.CommitScrollState();

        toolbar.ScrollTo(0, 10);
        Assert.That(original.TryScroll(toolbar, out BlockLayoutResult reused), Is.True);
        BlockLayoutResult full = FullLayout(root, 120, 32, MeasureButtonText);

        Assert.That(reused.TryGetDisplayBounds(button, out LayoutBox reusedBounds), Is.True);
        Assert.That(full.TryGetDisplayBounds(button, out LayoutBox fullBounds), Is.True);
        Assert.That(reused.TryGetBounds(button, out LayoutBox reusedLogicalBounds), Is.True);
        Assert.That(full.TryGetBounds(button, out LayoutBox fullLogicalBounds), Is.True);
        Assert.That(reused.TryGetClip(button, out LogicalBounds reusedClip), Is.True);
        Assert.That(full.TryGetClip(button, out LogicalBounds fullClip), Is.True);

        toolbar.ScrollTo(0, 0);
        Assert.That(reused.TryScroll(toolbar, out BlockLayoutResult returned), Is.True);
        BlockLayoutResult returnedFull = FullLayout(root, 120, 32, MeasureButtonText);
        Assert.Multiple(() =>
        {
            Assert.That(reusedBounds.BorderBox, Is.EqualTo(fullBounds.BorderBox),
                $"Reused bounds {reusedBounds.BorderBox}; fresh bounds {fullBounds.BorderBox}.");
            Assert.That(reusedLogicalBounds, Is.EqualTo(fullLogicalBounds));
            Assert.That(reusedLogicalBounds.BorderBox, Is.EqualTo(new LogicalBounds(0, 0, 60, 48)));
            Assert.That(original.TryGetDisplayBounds(button, out LayoutBox originalBounds), Is.True);
            Assert.That(originalBounds.BorderBox, Is.EqualTo(new LogicalBounds(0, 0, 60, 48)),
                "The source layout snapshot must remain unchanged when a scroll candidate is created.");
            Assert.That(fullBounds.BorderBox, Is.EqualTo(new LogicalBounds(0, -10, 60, 48)));
            Assert.That(reusedClip, Is.EqualTo(fullClip), $"Reused clip {reusedClip}; fresh clip {fullClip}.");
            Assert.That(fullClip, Is.EqualTo(new LogicalBounds(0, 0, 60, 32)));
            Assert.That(returned.TryGetDisplayBounds(button, out LayoutBox returnedBounds), Is.True);
            Assert.That(returnedFull.TryGetDisplayBounds(button, out LayoutBox returnedFullBounds), Is.True);
            Assert.That(returnedBounds, Is.EqualTo(returnedFullBounds));
            Assert.That(returnedBounds.BorderBox, Is.EqualTo(new LogicalBounds(0, 0, 60, 48)));
        });
    }

    [TestCase(121, 1)]
    [TestCase(120, 0)]
    public void CoordinatorScrollReuseKeepsVisibleHitAndClick(double initialViewportWidth, long expectedFullCalculationDelta)
    {
        var (root, toolbar, button) = CreateSameOwnerClipFixture();
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureButtonText);
        coordinator.Update(new LogicalBounds(0, 0, initialViewportWidth, 32));
        coordinator.SetKeyboardFocus(true);
        int clicks = 0;
        button.Click += (_, _) => clicks++;
        long calculationsBeforeScroll = coordinator.FullBlockCalculationCount;

        toolbar.ScrollTo(0, 10);
        coordinator.Update(new LogicalBounds(0, 0, 120, 32));
        long calculationsAfterScroll = coordinator.FullBlockCalculationCount;
        Assert.That(calculationsAfterScroll - calculationsBeforeScroll, Is.EqualTo(expectedFullCalculationDelta));
        Assert.That(toolbar.ScrollOffsetY, Is.EqualTo(10));

        bool hitAfterReuse = coordinator.TryHitTestPreviewElement(20, 30,
            new LogicalBounds(0, 0, 120, 32), out UiElement? target);
        coordinator.PointerPressed(20, 30);
        coordinator.PointerReleased(20, 30);
        Assert.That(hitAfterReuse, Is.True, $"Hit was {target?.GetType().Name ?? "none"}; clicks {clicks}.");
        Assert.That(target, Is.SameAs(button));
        Assert.That(clicks, Is.EqualTo(1), $"Hit was {target?.GetType().Name ?? "none"}; clicks {clicks}.");

        toolbar.ScrollTo(0, 0);
        coordinator.Update(new LogicalBounds(0, 0, 120, 32));
        coordinator.PointerPressed(20, 30);
        coordinator.PointerReleased(20, 30);
        Assert.That(clicks, Is.EqualTo(2),
            $"The next click after returning to origin should work; hit was {target?.GetType().Name ?? "none"}; clicks {clicks}.");
    }

    [Test]
    public void CoordinatorScrollReuseAccumulatesDistinctNestedOwnersAndKeepsClippedHitTesting()
    {
        var (root, toolbar, button) = CreateSameOwnerClipFixture();
        Assert.That(root.RemoveChild(toolbar), Is.True);

        UiElement outer = Block(120, 32);
        outer.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        outer.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        UiElement content = Block(120, 0);
        content.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        content.AddChild(toolbar);

        var nextButton = new Button("Next");
        nextButton.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        nextButton.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        nextButton.LocalStyle.Set(StyleProperties.Transform, TransformList.ParseCss("translate(0px, 1px)"));
        content.AddChild(nextButton);
        outer.AddChild(content);
        root.AddChild(outer);

        LogicalBounds viewport = new(0, 0, 120, 32);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureButtonText);
        coordinator.Update(viewport);
        coordinator.SetKeyboardFocus(true);
        int clicks = 0;
        button.Click += (_, _) => clicks++;
        int nextClicks = 0;
        nextButton.Click += (_, _) => nextClicks++;

        Assert.That(coordinator.TryHitTestPreviewElement(20, 29, viewport, out UiElement? initial), Is.True);
        Assert.That(initial, Is.SameAs(button));
        long fullCalculations = coordinator.FullBlockCalculationCount;

        toolbar.ScrollTo(0, 10);
        coordinator.Update(viewport);
        outer.ScrollTo(0, 4.5);
        coordinator.Update(viewport);

        Assert.That(coordinator.FullBlockCalculationCount, Is.EqualTo(fullCalculations),
            "Both settled scroll updates should reuse the existing layout before input is routed.");
        Assert.That(toolbar.ScrollOffsetY, Is.EqualTo(10));
        Assert.That(outer.ScrollOffsetY, Is.EqualTo(4.5));
        Assert.That(coordinator.TryGetDisplayPlacement(button, out LogicalBounds buttonBounds,
            out LogicalBounds buttonClip), Is.True);
        Assert.That(buttonBounds.Y, Is.EqualTo(-14.5));
        Assert.That(buttonClip.Bottom, Is.EqualTo(27.5));

        Assert.That(coordinator.TryHitTestPreviewElement(20, 29, viewport, out UiElement? outsideTarget), Is.True);
        Assert.That(outsideTarget, Is.SameAs(nextButton));

        // The ToolBar ends at 27.5 and the translated button starts at 28.5.
        Assert.That(coordinator.TryHitTestPreviewElement(20, 28, viewport, out UiElement? gap), Is.True);
        Assert.That(gap, Is.Not.SameAs(button));
        Assert.That(gap, Is.Not.SameAs(nextButton));

        Assert.That(coordinator.TryHitTestPreviewElement(20, 26, viewport, out UiElement? insideTarget), Is.True);
        Assert.That(insideTarget, Is.SameAs(button));

        coordinator.PointerPressed(20, 29);
        coordinator.PointerReleased(20, 29);
        Assert.That(nextClicks, Is.EqualTo(1));
        Assert.That(clicks, Is.Zero, "The point outside the ToolBar clip must not activate its button.");

        coordinator.PointerPressed(20, 26);
        coordinator.PointerReleased(20, 26);
        Assert.That(clicks, Is.EqualTo(1));

        outer.ScrollTo(0, 0);
        coordinator.Update(viewport);
        coordinator.PointerPressed(20, 29);
        coordinator.PointerReleased(20, 29);
        Assert.That(clicks, Is.EqualTo(2));
        Assert.That(nextClicks, Is.EqualTo(1));
    }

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

    [Test]
    public void Hidden_root_returns_empty_output_without_changing_an_earlier_layout_result()
    {
        var root = new UiRoot();
        UiElement content = Block(100, 40);
        root.AddChild(content);
        var resolver = new StyleResolver();
        resolver.Update(root);

        BlockLayoutResult earlier = BlockLayout.Calculate(root, new LogicalBounds(0, 0, 100, 40));
        Assert.That(earlier.TryGetBounds(content, out LayoutBox earlierBox), Is.True);

        root.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
        resolver.Update(root);
        BlockLayoutResult hidden = BlockLayout.Calculate(root, new LogicalBounds(0, 0, 100, 40));

        Assert.That(hidden.TryGetBounds(content, out _), Is.False);
        Assert.That(hidden.Placements, Is.Empty);
        Assert.That(hidden.PaintOrder, Is.Empty);
        Assert.That(hidden.DrawOrder, Is.Empty);
        Assert.That(earlier.TryGetBounds(content, out LayoutBox retainedBox), Is.True);
        Assert.That(retainedBox, Is.EqualTo(earlierBox));
    }

    private static UiElement Block(double width, double height)
    {
        var element = new UiElement();
        element.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        element.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width));
        if (height > 0) element.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height));
        return element;
    }

    internal static (UiRoot Root, ToolBar Toolbar, Button Button) CreateSameOwnerClipFixture()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);

        var toolbar = new ToolBar { IsOverflowEnabled = true };
        toolbar.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        toolbar.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        toolbar.LocalStyle.Set(LayoutProperties.Wrap, FlexWrap.NoWrap);
        toolbar.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
        toolbar.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        toolbar.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        toolbar.LocalStyle.Set(LayoutProperties.OverflowX, OverflowMode.Auto);
        toolbar.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        toolbar.LocalStyle.Set(LayoutProperties.PaddingLeft, 0);
        toolbar.LocalStyle.Set(LayoutProperties.PaddingRight, 0);
        toolbar.LocalStyle.Set(LayoutProperties.PaddingTop, 0);
        toolbar.LocalStyle.Set(LayoutProperties.PaddingBottom, 0);
        toolbar.LocalStyle.Set(LayoutProperties.BorderLeftStyle, LayoutBorderStyle.None);
        toolbar.LocalStyle.Set(LayoutProperties.BorderRightStyle, LayoutBorderStyle.None);
        toolbar.LocalStyle.Set(LayoutProperties.BorderTopStyle, LayoutBorderStyle.None);
        toolbar.LocalStyle.Set(LayoutProperties.BorderBottomStyle, LayoutBorderStyle.None);
        toolbar.LocalStyle.Set(StyleProperties.BorderRadius, 0);

        var button = new Button("target");
        button.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        button.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
        button.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(60));
        button.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(48));
        button.LocalStyle.Set(LayoutProperties.AlignSelf, FlexAlignSelf.FlexStart);
        button.LocalStyle.Set(LayoutProperties.MarginLeft, 0);
        button.LocalStyle.Set(LayoutProperties.MarginRight, 0);
        button.LocalStyle.Set(LayoutProperties.MarginTop, 0);
        button.LocalStyle.Set(LayoutProperties.MarginBottom, 0);
        toolbar.AddChild(button);
        root.AddChild(toolbar);
        return (root, toolbar, button);
    }

    private static BlockLayoutResult FullLayout(UiRoot root, double width, double height,
        TextContentMeasurer? measureText = null)
    {
        new StyleResolver().Update(root);
        LogicalBounds viewport = new(0, 0, width, height);
        return BlockLayout.Calculate(root, viewport, null, null, measureText);
    }

    private static TextContentMetrics MeasureScrollTemplateText(string text, string? family, double size, bool wrap,
        FontWeight weight, object? identity, bool includeBaseline, TextSpacing spacing) =>
        new(text.Length * 7, text.Length * 7, 14);

    private static (UiElement Owner, UiElement? Element, LogicalBounds Bounds, LogicalBounds Clip,
        bool DecorationOnly, bool ContentOnly) EntryGeometry(LayoutPaintEntry entry) =>
        (entry.Owner, entry.Element, entry.Bounds, entry.Clip, entry.DecorationOnly, entry.ContentOnly);

    private static void AssertScrollGeometryMatches(BlockLayoutResult candidate, BlockLayoutResult fresh,
        params UiElement[] elements)
    {
        foreach (UiElement element in elements)
        {
            Assert.That(candidate.TryGetBounds(element, out LayoutBox logical), Is.True);
            Assert.That(fresh.TryGetBounds(element, out LayoutBox freshLogical), Is.True);
            Assert.That(logical, Is.EqualTo(freshLogical), $"Logical bounds differ for {element.GetType().Name}.");
            Assert.That(candidate.TryGetDisplayBounds(element, out LayoutBox displayed), Is.True);
            Assert.That(fresh.TryGetDisplayBounds(element, out LayoutBox freshDisplayed), Is.True);
            Assert.That(displayed, Is.EqualTo(freshDisplayed), $"Displayed bounds differ for {element.GetType().Name}.");
            Assert.That(candidate.TryGetClip(element, out LogicalBounds clip), Is.True);
            Assert.That(fresh.TryGetClip(element, out LogicalBounds freshClip), Is.True);
            Assert.That(clip, Is.EqualTo(freshClip), $"Clip differs for {element.GetType().Name}.");
        }

        Assert.That(candidate.PaintOrder.Select(EntryGeometry), Is.EqualTo(fresh.PaintOrder.Select(EntryGeometry)));
        Assert.That(candidate.Placements.Select(placement =>
            (placement.Control, placement.Bounds, placement.Clip)), Is.EqualTo(fresh.Placements.Select(placement =>
                (placement.Control, placement.Bounds, placement.Clip))));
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
        InlineTextPreparer prepareInline = (runs, family, size, width, alignment, whiteSpace, weight, _) =>
            new PreparedInlineTextLayout(new PreparedTextLayout(size, width, 0, Array.Empty<PreparedTextLine>()),
                new Dictionary<int, IReadOnlyList<LogicalBounds>>());
        TextContentMeasurer measure = (text, family, size, wrap, weight, identity, _, _) => new TextContentMetrics(text.Length * 7, 7, 14);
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
        InlineTextPreparer prepareInline = (runs, family, size, width, alignment, whiteSpace, weight, _) =>
            new PreparedInlineTextLayout(new PreparedTextLayout(size, width, 0, Array.Empty<PreparedTextLine>()),
                new Dictionary<int, IReadOnlyList<LogicalBounds>>());
        TextContentMeasurer measure = (text, family, size, wrap, weight, identity, _, _) => new TextContentMetrics(text.Length * 7, 7, 14);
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
