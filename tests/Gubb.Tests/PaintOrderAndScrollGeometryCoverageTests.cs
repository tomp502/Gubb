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
        int nestedClicks = 0, externalClicks = 0;
        nestedHigh.Click += (_, _) => nestedClicks++;
        external.Click += (_, _) => externalClicks++;
        coordinator.SetKeyboardFocus(true);

        using (ControlFrame translucent = coordinator.Capture())
        {
            string[] captions = translucent.DrawOrder.Select(entry => entry.Drawing).OfType<ButtonDrawing>()
                .Select(drawing => drawing.Caption).ToArray();
            Assert.That(captions, Is.EqualTo(new[] { "nested-high", "external" }));
        }
        coordinator.PointerPressed(20, 20);
        coordinator.PointerReleased(20, 20);

        opacityGroup.LocalStyle.Set(StyleProperties.Opacity, 1);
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
        TextContentMeasurer measure = (text, family, size, wrap, weight, identity, _, _) => new TextContentMetrics(text.Length * 6, 6, 12);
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
