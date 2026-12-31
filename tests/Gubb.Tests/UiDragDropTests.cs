using Gubb.Controls;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.TextLayout;
using Gubb.Ui;
using NUnit.Framework;
using System.Diagnostics;

namespace Gubb.Tests;

[TestFixture]
public sealed class UiDragDropTests
{
    private static readonly LogicalBounds Viewport = new(0, 0, 300, 100);
    private static readonly LogicalBounds SourceBounds = new(0, 0, 40, 40);
    private static readonly LogicalBounds FirstTargetBounds = new(60, 0, 40, 40);
    private static readonly LogicalBounds SecondTargetBounds = new(120, 0, 40, 40);

    private sealed class Fixture : IDisposable
    {
        internal UiRoot Root { get; } = new();
        internal Button Source { get; } = new("source");
        internal Button FirstTarget { get; } = new("first");
        internal Button SecondTarget { get; } = new("second");
        internal ControlCoordinator Coordinator { get; }
        internal UiDragDrop DragDrop { get; }
        internal List<DragCompletion> Completions { get; } = [];
        internal List<Exception> Failures { get; } = [];
        internal int CaptureReleases { get; private set; }

        internal Fixture(Func<object?>? payloadFactory = null)
        {
            Root.AddChild(Source);
            Root.AddChild(FirstTarget);
            Root.AddChild(SecondTarget);
            Coordinator = new ControlCoordinator(
                [new(Source, SourceBounds), new(FirstTarget, FirstTargetBounds), new(SecondTarget, SecondTargetBounds)],
                null, static () => { }, Root);
            Coordinator.Update(Viewport);
            DragDrop = new UiDragDrop(Root, Environment.CurrentManagedThreadId,
                () => CaptureReleases++, Failures.Add, static () => { });
            Coordinator.BindDragDrop(DragDrop);
            Assert.That(DragDrop.RegisterSource(Source, payloadFactory ?? (static () => "payload"), Completions.Add), Is.Not.Null);
        }

        internal void BeginAndStart(double targetX = 65, double targetY = 10)
        {
            Assert.That(DragDrop.PointerPressed(10, 10), Is.True);
            DragDrop.PointerMoved(targetX, targetY);
            Assert.That(DragDrop.HasInteraction, Is.True);
        }

        public void Dispose()
        {
            DragDrop.Close();
            Coordinator.Dispose();
        }
    }

    [Test]
    public void DragCrossingThresholdEntersAndAcceptsTargetOnce()
    {
        using var fixture = new Fixture();
        var feedback = new List<DragFeedback>();
        var deliveries = new List<DragContext>();
        fixture.DragDrop.RegisterTarget(fixture.FirstTarget, _ => true,
            context => { deliveries.Add(context); return true; }, feedback.Add);

        Assert.That(fixture.Coordinator.PointerPressed(10, 10), Is.True);
        fixture.Coordinator.PointerMoved(65, 10);
        Assert.That(fixture.DragDrop.HasInteraction, Is.True);
        fixture.Coordinator.PointerMoved(66, 10);
        Assert.That(feedback.Select(item => item.Kind).ToArray(), Is.EqualTo([DragFeedbackKind.Enter, DragFeedbackKind.Over]));
        fixture.Coordinator.PointerReleased(66, 10);

        Assert.That(deliveries, Has.Count.EqualTo(1));
        Assert.That(deliveries[0].Payload, Is.EqualTo("payload"));
        Assert.That(deliveries[0].Source, Is.SameAs(fixture.Source));
        Assert.That(deliveries[0].Target, Is.SameAs(fixture.FirstTarget));
        Assert.That(deliveries[0].TargetX, Is.EqualTo(6));
        Assert.That(deliveries[0].TargetY, Is.EqualTo(10));
        Assert.That(fixture.Completions, Is.EqualTo([new DragCompletion(DragCompletionKind.Dropped, DragCompletionReason.None)]));
        Assert.That(fixture.CaptureReleases, Is.EqualTo(1));
        Assert.That(feedback[^1].Kind, Is.EqualTo(DragFeedbackKind.Leave));
        Assert.That(fixture.DragDrop.HasInputOperation, Is.False);
    }

    [Test]
    public void DragTargetChangeLeavesOldAndEntersNewThenRejectsDelivery()
    {
        using var fixture = new Fixture();
        var phases = new List<string>();
        int deliveries = 0;
        fixture.DragDrop.RegisterTarget(fixture.FirstTarget, _ => true, _ => { deliveries++; return true; }, item => phases.Add($"first:{item.Kind}"));
        fixture.DragDrop.RegisterTarget(fixture.SecondTarget, _ => false, _ => { deliveries++; return true; }, item => phases.Add($"second:{item.Kind}"));

        fixture.BeginAndStart(65, 10);
        fixture.DragDrop.PointerMoved(66, 10);
        fixture.DragDrop.PointerMoved(125, 10);
        fixture.DragDrop.PointerMoved(126, 10);
        fixture.DragDrop.PointerReleased(125, 10);

        Assert.That(phases, Is.EqualTo(["first:Enter", "first:Over", "first:Leave", "second:Enter", "second:Over", "second:Leave"]));
        Assert.That(deliveries, Is.EqualTo(0));
        Assert.That(fixture.Completions.Single().Kind, Is.EqualTo(DragCompletionKind.Rejected));
        Assert.That(fixture.Completions.Single().Reason, Is.EqualTo(DragCompletionReason.Rejected));
    }

    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    public void Edge_scroll_waits_then_moves_stationary_drag_without_changing_horizontal_offset(
        bool translatePanel, bool mirrorPanelVertically)
    {
        var root = new UiRoot();
        var source = new UiElement { Tag = "div" };
        var panel = new ScrollPanel(60, horizontalScrollBar: true);
        if (translatePanel)
            panel.LocalStyle.Set(StyleProperties.Transform, new TransformList(
                TransformOperation.Translate(TransformLength.Pixels(24), TransformLength.Pixels(12))));
        if (mirrorPanelVertically)
            panel.LocalStyle.Set(StyleProperties.Transform, TransformList.ParseCss("scaleY(-1)"));
        source.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(80));
        source.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(28));
        panel.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        root.AddChild(source);
        root.AddChild(panel);
        for (int index = 0; index < 6; index++)
        {
            var row = new UiElement { Tag = "div" };
            row.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(220));
            row.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(36));
            panel.Content.AddChild(row);
        }

        using var coordinator = new ControlCoordinator(root, static () => { });
        coordinator.Update(new LogicalBounds(0, 0, 300, 180));
        Assert.That(coordinator.GetDisplayTransform(panel.Viewport).ScaleY,
            Is.EqualTo(mirrorPanelVertically ? -1 : 1));
        Assert.That(coordinator.TryGetCompletedInputPlacement(source, out LogicalBounds sourceBounds,
            out _, out _), Is.True);
        BlockLayoutResult layout = coordinator.SettledBlockLayout!;
        Assert.That(coordinator.TryGetCompletedInputScrollState(layout, panel.Viewport, out bool isViewport,
            out _, out _, out var scrollState), Is.True);
        Assert.That(isViewport, Is.True);
        Assert.That(scrollState.ExtentY, Is.GreaterThan(scrollState.Height));
        Assert.That(scrollState.ExtentX, Is.GreaterThan(scrollState.Width));

        panel.Viewport.ScrollBy(20, 0);
        coordinator.Update(new LogicalBounds(0, 0, 300, 180));
        Assert.That(coordinator.TryGetLayoutPlacementForOwner(panel.Viewport, null,
            out LayoutBox viewportBox, out LogicalBounds viewportClip), Is.True);
        LogicalBounds visibleViewport = viewportBox.ContentBox.Intersect(viewportClip)
            .Intersect(coordinator.InputHostViewport);
        double startingHorizontalOffset = panel.Viewport.ScrollOffsetX;
        double pointerX = visibleViewport.X + visibleViewport.Width / 2;
        double pointerY = mirrorPanelVertically
            ? visibleViewport.Y + 2
            : visibleViewport.Bottom - 2;
        var dragDrop = new UiDragDrop(root, Environment.CurrentManagedThreadId,
            static () => { }, static _ => { }, static () => { });
        coordinator.BindDragDrop(dragDrop);
        var feedback = new List<DragFeedbackKind>();
        using IDisposable sourceRegistration = dragDrop.RegisterSource(source, static () => new object());
        using IDisposable edgeRegistration = dragDrop.RegisterEdgeScroll(panel);
        using IDisposable targetRegistration = dragDrop.RegisterTarget(panel, static _ => true, static _ => true,
            item => feedback.Add(item.Kind));

        double sourceX = sourceBounds.X + sourceBounds.Width / 2;
        double sourceY = sourceBounds.Y + sourceBounds.Height / 2;
        Assert.That(dragDrop.PointerPressed(sourceX, sourceY), Is.True);
        Assert.That(coordinator.TryResolveDragElement(
            pointerX, pointerY, out UiElement? edgeHit, out _, out _), Is.True);
        UiNode? hitAncestor = edgeHit;
        while (hitAncestor is not null && !ReferenceEquals(hitAncestor, panel.Viewport))
            hitAncestor = hitAncestor.Parent;
        Assert.That(hitAncestor, Is.SameAs(panel.Viewport), "The actual edge hit must belong to this viewport.");
        dragDrop.PointerMoved(pointerX, pointerY);
        Assert.That(dragDrop.HasEdgeScrollDemand, Is.True);
        panel.Viewport.IsEnabled = false;
        Assert.That(dragDrop.AdvanceEdgeScroll(Stopwatch.GetTimestamp() + Stopwatch.Frequency), Is.False);
        Assert.That(dragDrop.HasEdgeScrollDemand, Is.False,
            "A disabled viewport does not keep requesting edge-scroll frames.");
        Assert.That(panel.Viewport.Offset, Is.Zero, "A disabled viewport does not scroll under the stationary pointer.");
        panel.Viewport.IsEnabled = true;
        coordinator.Update(new LogicalBounds(0, 0, 300, 180));
        dragDrop.PointerMoved(pointerX, pointerY);
        Assert.That(dragDrop.HasEdgeScrollDemand, Is.True,
            "Re-enabling the viewport restores edge-scroll demand for the same pointer position.");
        int initialOverCount = feedback.Count(item => item == DragFeedbackKind.Over);
        long dwellStart = Stopwatch.GetTimestamp();

        Assert.That(dragDrop.AdvanceEdgeScroll(dwellStart + Stopwatch.Frequency * 100 / 1000), Is.False);
        Assert.That(dragDrop.HasEdgeScrollDemand, Is.True, "The pointer remains in the registered panel edge band before dwell completes.");
        Assert.That(panel.Viewport.Offset, Is.Zero, "The panel does not scroll before the 150 ms dwell.");
        Assert.That(dragDrop.AdvanceEdgeScroll(dwellStart + Stopwatch.Frequency * 160 / 1000), Is.False);
        Assert.That(dragDrop.HasEdgeScrollDemand, Is.True, "Completing the dwell keeps frame demand for the first movement step.");
        Assert.That(dragDrop.AdvanceEdgeScroll(dwellStart + Stopwatch.Frequency * 220 / 1000), Is.True);
        coordinator.Update(new LogicalBounds(0, 0, 300, 180));
        double firstVerticalOffset = panel.Viewport.Offset;
        Assert.That(firstVerticalOffset, Is.EqualTo(16),
            "At 2px into the edge band, positive and mirrored viewports scroll the same 16px after the 50ms-capped step.");
        Assert.That(panel.Viewport.ScrollOffsetX, Is.EqualTo(startingHorizontalOffset),
            "Edge scrolling changes only the vertical offset.");

        Assert.That(dragDrop.AdvanceEdgeScroll(dwellStart + Stopwatch.Frequency * 270 / 1000), Is.True);
        coordinator.Update(new LogicalBounds(0, 0, 300, 180));
        Assert.That(panel.Viewport.Offset, Is.GreaterThan(firstVerticalOffset),
            "The same stationary pointer continues scrolling on later paint ticks.");
        Assert.That(feedback.Count(item => item == DragFeedbackKind.Over) - initialOverCount, Is.EqualTo(2),
            "Each completed scroll layout publishes one Over for the panel still under the pointer.");
        Assert.That(panel.Viewport.ScrollOffsetX, Is.EqualTo(startingHorizontalOffset));
        double oppositeEdgeY = mirrorPanelVertically
            ? visibleViewport.Bottom - 2
            : visibleViewport.Y + 2;
        dragDrop.PointerMoved(pointerX, oppositeEdgeY);
        Assert.That(dragDrop.HasEdgeScrollDemand, Is.True,
            "The interior offset can scroll back from the opposite displayed edge.");
        double beforeReverseOffset = panel.Viewport.Offset;
        long reverseDwellStart = Stopwatch.GetTimestamp();
        Assert.That(dragDrop.AdvanceEdgeScroll(reverseDwellStart + Stopwatch.Frequency * 100 / 1000), Is.False);
        Assert.That(dragDrop.AdvanceEdgeScroll(reverseDwellStart + Stopwatch.Frequency * 160 / 1000), Is.False);
        Assert.That(dragDrop.AdvanceEdgeScroll(reverseDwellStart + Stopwatch.Frequency * 220 / 1000), Is.True);
        coordinator.Update(new LogicalBounds(0, 0, 300, 180));
        Assert.That(panel.Viewport.Offset, Is.LessThan(beforeReverseOffset),
            "The opposite displayed edge moves back towards the zero logical offset.");
        Assert.That(panel.Viewport.ScrollOffsetX, Is.EqualTo(startingHorizontalOffset));
        dragDrop.Cancel();
        Assert.That(dragDrop.HasEdgeScrollDemand, Is.False);
        dragDrop.Close();
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Drag_at_the_inner_panel_limit_does_not_scroll_its_outer_panel(bool mirrorOuterVertically)
    {
        var root = new UiRoot();
        var source = new Button("source");
        source.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        source.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
        source.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(10));
        source.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(10));
        source.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(40));
        source.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));

        var outer = new ScrollPanel(60);
        outer.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        outer.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
        outer.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(80));
        outer.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(10));
        outer.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(160));
        outer.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(60));
        if (mirrorOuterVertically)
            outer.LocalStyle.Set(StyleProperties.Transform, TransformList.ParseCss("scaleY(-1)"));

        var inner = new ScrollPanel(60);
        inner.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(140));
        inner.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(60));
        for (int index = 0; index < 6; index++)
        {
            var row = new UiElement { Tag = "div" };
            row.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
            row.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
            inner.Content.AddChild(row);
        }
        outer.Content.AddChild(inner);
        for (int index = 0; index < 4; index++)
        {
            var row = new UiElement { Tag = "div" };
            row.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(140));
            row.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
            outer.Content.AddChild(row);
        }
        root.AddChild(source);
        root.AddChild(outer);

        using var coordinator = new ControlCoordinator(root, static () => { });
        coordinator.Update(new LogicalBounds(0, 0, 300, 180));
        BlockLayoutResult layout = coordinator.SettledBlockLayout!;
        Assert.That(coordinator.TryGetCompletedInputScrollState(layout, inner.Viewport, out _, out _, out _,
            out var initialInnerState), Is.True);
        Assert.That(initialInnerState.ExtentY, Is.GreaterThan(initialInnerState.Height));
        inner.Viewport.ScrollTo(initialInnerState.ExtentY - initialInnerState.Height);
        coordinator.Update(new LogicalBounds(0, 0, 300, 180));

        layout = coordinator.SettledBlockLayout!;
        Assert.That(coordinator.TryGetCompletedInputScrollState(layout, inner.Viewport, out _, out _, out _,
            out var innerState), Is.True);
        Assert.That(coordinator.TryGetCompletedInputScrollState(layout, outer.Viewport, out _, out _, out _,
            out var outerState), Is.True);
        Assert.That(coordinator.TryGetLayoutPlacementForOwner(inner.Viewport, null, out LayoutBox innerBox,
            out LogicalBounds innerClip), Is.True);
        Assert.That(coordinator.TryGetLayoutPlacementForOwner(outer.Viewport, null, out LayoutBox outerBox,
            out LogicalBounds outerClip), Is.True);
        LogicalBounds visibleInner = innerBox.ContentBox.Intersect(innerClip).Intersect(coordinator.InputHostViewport);
        LogicalBounds visibleOuter = outerBox.ContentBox.Intersect(outerClip).Intersect(coordinator.InputHostViewport);
        Assert.That(innerState.OffsetY, Is.EqualTo(innerState.ExtentY - innerState.Height));
        Assert.That(outerState.ExtentY, Is.GreaterThan(outerState.Height));
        Assert.That(outerState.OffsetY, Is.Zero);

        var dragDrop = new UiDragDrop(root, Environment.CurrentManagedThreadId,
            static () => { }, static _ => { }, static () => { });
        coordinator.BindDragDrop(dragDrop);
        using IDisposable sourceRegistration = dragDrop.RegisterSource(source, static () => "payload");
        using IDisposable outerEdge = dragDrop.RegisterEdgeScroll(outer);
        using IDisposable innerEdge = dragDrop.RegisterEdgeScroll(inner);
        double pointerX = visibleInner.X + visibleInner.Width / 2;
        double pointerY = mirrorOuterVertically
            ? visibleInner.Y + 2
            : visibleInner.Bottom - 2;
        Assert.That(visibleOuter.Contains(pointerX, pointerY), Is.True,
            "The pointer is also at the outer viewport edge, where it could otherwise scroll.");
        Assert.That(dragDrop.PointerPressed(30, 30), Is.True);
        dragDrop.PointerMoved(pointerX, pointerY);

        Assert.That(dragDrop.HasInteraction, Is.True);
        Assert.That(dragDrop.HasEdgeScrollDemand, Is.False,
            "The nearest registered inner panel is at its limit, so edge scrolling stops instead of falling back to its parent.");
        Assert.That(inner.Viewport.Offset, Is.EqualTo(innerState.OffsetY));
        Assert.That(outer.Viewport.Offset, Is.EqualTo(outerState.OffsetY));
        Assert.That(dragDrop.AdvanceEdgeScroll(Stopwatch.GetTimestamp() + Stopwatch.Frequency), Is.False);
        Assert.That(outer.Viewport.Offset, Is.EqualTo(outerState.OffsetY));
        dragDrop.Cancel();
        dragDrop.Close();
    }

    [Test]
    public void Disabling_edge_scroll_during_a_drag_stops_motion_but_keeps_drop_delivery()
    {
        var root = new UiRoot();
        var source = new Button("source");
        source.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        source.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
        source.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(10));
        source.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(10));
        source.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(40));
        source.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));

        var panel = new ScrollPanel(80);
        panel.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        panel.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
        panel.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(90));
        panel.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(10));
        panel.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(160));
        panel.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(80));
        for (int index = 0; index < 6; index++)
        {
            var row = new UiElement { Tag = "div" };
            row.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(140));
            row.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
            panel.Content.AddChild(row);
        }
        root.AddChild(source);
        root.AddChild(panel);

        using var coordinator = new ControlCoordinator(root, static () => { });
        coordinator.Update(new LogicalBounds(0, 0, 300, 180));
        BlockLayoutResult layout = coordinator.SettledBlockLayout!;
        Assert.That(coordinator.TryGetCompletedInputScrollState(layout, panel.Viewport, out _, out LayoutBox viewportBox,
            out _, out var scrollState), Is.True);
        Assert.That(scrollState.ExtentY, Is.GreaterThan(scrollState.Height));

        var completions = new List<DragCompletion>();
        int deliveries = 0;
        int payloadCreations = 0;
        int captureReleases = 0;
        var dragDrop = new UiDragDrop(root, Environment.CurrentManagedThreadId,
            () => captureReleases++, static _ => { }, static () => { });
        coordinator.BindDragDrop(dragDrop);
        using IDisposable sourceRegistration = dragDrop.RegisterSource(source, () =>
        {
            payloadCreations++;
            return "payload";
        }, completions.Add);
        using IDisposable targetRegistration = dragDrop.RegisterTarget(panel, static _ => true, _ =>
        {
            deliveries++;
            return true;
        });
        IDisposable edgeRegistration = dragDrop.RegisterEdgeScroll(panel);
        double pointerX = viewportBox.ContentBox.X + viewportBox.ContentBox.Width / 2;
        double pointerY = viewportBox.ContentBox.Bottom - 2;

        Assert.That(dragDrop.PointerPressed(30, 30), Is.True);
        dragDrop.PointerMoved(pointerX, pointerY);
        Assert.That(dragDrop.HasEdgeScrollDemand, Is.True);
        Assert.That(payloadCreations, Is.EqualTo(1), "The edge-scroll registration is retired during an active payload drag.");
        edgeRegistration.Dispose();
        Assert.That(dragDrop.HasEdgeScrollDemand, Is.False);
        Assert.That(dragDrop.AdvanceEdgeScroll(Stopwatch.GetTimestamp() + Stopwatch.Frequency), Is.False);
        Assert.That(panel.Viewport.Offset, Is.EqualTo(scrollState.OffsetY));

        dragDrop.PointerReleased(pointerX, pointerY);

        Assert.That(deliveries, Is.EqualTo(1));
        Assert.That(completions, Is.EqualTo([
            new DragCompletion(DragCompletionKind.Dropped, DragCompletionReason.None)]));
        Assert.That(captureReleases, Is.EqualTo(1));
        Assert.That(dragDrop.HasInputOperation, Is.False);
        Assert.That(dragDrop.HasEdgeScrollDemand, Is.False);
        Assert.That(dragDrop.CaptureVisual(new LogicalBounds(0, 0, 300, 180)), Is.Null);
        dragDrop.Close();
    }

    [Test]
    public void Block_layout_drag_delivers_to_topmost_overlapping_control()
    {
        static Button Positioned(string caption, double left, int zIndex)
        {
            var button = new Button(caption);
            button.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            button.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
            button.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(left));
            button.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(10));
            button.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(40));
            button.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(30));
            button.LocalStyle.Set(LayoutProperties.ZIndex, zIndex);
            return button;
        }

        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        Button source = Positioned("source", 10, 0);
        Button lower = Positioned("lower", 100, 1);
        Button upper = Positioned("upper", 100, 2);
        root.AddChild(source);
        root.AddChild(upper);
        root.AddChild(lower);

        TextContentMeasurer measure = (text, family, size, wrap, weight, identity, _, _) =>
            new TextContentMetrics(text.Length * 6, 6, 12);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: measure);
        coordinator.Update(Viewport);
        var dragDrop = new UiDragDrop(root, Environment.CurrentManagedThreadId,
            static () => { }, static _ => { }, static () => { });
        coordinator.BindDragDrop(dragDrop);
        var completions = new List<DragCompletion>();
        UiElement? deliveredTarget = null;
        dragDrop.RegisterSource(source, static () => "payload", completions.Add);
        dragDrop.RegisterTarget(lower, static _ => true, context => { deliveredTarget = context.Target; return true; });
        dragDrop.RegisterTarget(upper, static _ => true, context => { deliveredTarget = context.Target; return true; });

        try
        {
            Assert.That(coordinator.PointerPressed(20, 20), Is.True);
            coordinator.PointerMoved(110, 20);
            coordinator.PointerReleased(110, 20);
        }
        finally
        {
            dragDrop.Close();
        }

        Assert.That(deliveredTarget, Is.SameAs(upper));
        Assert.That(completions, Is.EqualTo([new DragCompletion(DragCompletionKind.Dropped, DragCompletionReason.None)]));
    }

    [TestCase(DragCompletionReason.CaptureLost)]
    [TestCase(DragCompletionReason.Cancelled)]
    public void CancellationReleasesCaptureLeavesTargetAndCompletesOnce(DragCompletionReason reason)
    {
        using var fixture = new Fixture();
        var feedback = new List<DragFeedback>();
        fixture.DragDrop.RegisterTarget(fixture.FirstTarget, _ => true, _ => true, feedback.Add);
        fixture.BeginAndStart();

        fixture.DragDrop.Cancel(reason);

        Assert.That(fixture.Completions, Is.EqualTo([new DragCompletion(DragCompletionKind.Cancelled, reason)]));
        Assert.That(feedback[^1].Kind, Is.EqualTo(DragFeedbackKind.Leave));
        Assert.That(fixture.CaptureReleases, Is.EqualTo(1));
        Assert.That(fixture.DragDrop.HasInputOperation, Is.False);
        fixture.DragDrop.Cancel(reason);
        Assert.That(fixture.Completions, Has.Count.EqualTo(1));
    }

    [Test]
    public void NullPayloadDeclinesAfterThresholdAndAllowsAnotherGesture()
    {
        using var fixture = new Fixture(static () => null);
        Assert.That(fixture.DragDrop.PointerPressed(10, 10), Is.True);
        fixture.DragDrop.PointerMoved(65, 10);

        Assert.That(fixture.Completions, Is.EqualTo([new DragCompletion(DragCompletionKind.Cancelled, DragCompletionReason.PayloadDeclined)]));
        Assert.That(fixture.CaptureReleases, Is.EqualTo(1));
        Assert.That(fixture.DragDrop.HasInputOperation, Is.False);
        Assert.That(fixture.DragDrop.PointerPressed(10, 10), Is.True);
        fixture.DragDrop.PointerMoved(65, 10);
        Assert.That(fixture.Completions, Has.Count.EqualTo(2));
    }

    [Test]
    public void PayloadCallbackFailureFaultsAndReportsOnce()
    {
        var failure = new InvalidOperationException("payload failed");
        using var fixture = new Fixture(() => throw failure);
        Assert.That(fixture.DragDrop.PointerPressed(10, 10), Is.True);
        fixture.DragDrop.PointerMoved(65, 10);

        Assert.That(fixture.Completions, Has.Count.EqualTo(1));
        Assert.That(fixture.Completions[0].Kind, Is.EqualTo(DragCompletionKind.Faulted));
        Assert.That(fixture.Completions[0].Reason, Is.EqualTo(DragCompletionReason.CallbackFault));
        Assert.That(fixture.Completions[0].Fault, Is.SameAs(failure));
        Assert.That(fixture.Failures, Is.EqualTo([failure]));
        Assert.That(fixture.CaptureReleases, Is.EqualTo(1));
    }

    [Test]
    public void FinalCanDropRejectionDoesNotCommit()
    {
        using var fixture = new Fixture();
        int commits = 0;
        bool checkedAfterCaptureRelease = false;
        fixture.DragDrop.RegisterTarget(fixture.FirstTarget, _ =>
        {
            if (fixture.CaptureReleases != 0) checkedAfterCaptureRelease = true;
            return fixture.CaptureReleases == 0;
        },
            _ => { commits++; return true; });
        fixture.BeginAndStart();
        fixture.Coordinator.PointerReleased(66, 10);

        Assert.That(checkedAfterCaptureRelease, Is.True);
        Assert.That(commits, Is.Zero);
        Assert.That(fixture.Completions.Single(), Is.EqualTo(new DragCompletion(DragCompletionKind.Rejected, DragCompletionReason.Rejected)));
        Assert.That(fixture.CaptureReleases, Is.EqualTo(1));
    }

    [Test]
    public void Release_in_empty_content_completes_as_exact_no_target_rejection()
    {
        using var fixture = new Fixture();
        Assert.That(fixture.DragDrop.PointerPressed(10, 10), Is.True);
        fixture.DragDrop.PointerMoved(210, 80);
        Assert.That(fixture.DragDrop.HasInteraction, Is.True);

        fixture.DragDrop.PointerReleased(210, 80);

        Assert.That(fixture.Completions, Is.EqualTo(new[]
        {
            new DragCompletion(DragCompletionKind.Rejected, DragCompletionReason.NoTarget)
        }));
        Assert.That(fixture.CaptureReleases, Is.EqualTo(1));
        Assert.That(fixture.DragDrop.HasInputOperation, Is.False);
        Assert.That(fixture.DragDrop.CaptureVisual(Viewport), Is.Null);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Pointer_leave_suspends_drag_visual_and_finite_reentry_restarts_target_until_one_terminal_result(bool cancel)
    {
        using var fixture = new Fixture();
        var feedback = new List<DragFeedback>();
        var deliveries = new List<DragContext>();
        fixture.DragDrop.RegisterTarget(fixture.FirstTarget, _ => true,
            context => { deliveries.Add(context); return true; }, feedback.Add);

        Assert.That(fixture.Coordinator.PointerPressed(10, 10), Is.True);
        fixture.Coordinator.PointerMoved(65, 10);
        fixture.Coordinator.PointerMoved(66, 10);
        Assert.That(fixture.DragDrop.HasInteraction, Is.True);
        Assert.That(feedback.Select(item => item.Kind), Is.EqualTo([DragFeedbackKind.Enter, DragFeedbackKind.Over]));
        var initialVisual = fixture.DragDrop.CaptureVisual(Viewport)!.Value;

        fixture.Coordinator.PointerLeft();

        Assert.That(fixture.DragDrop.HasInputOperation, Is.True);
        Assert.That(fixture.DragDrop.CaptureVisual(Viewport), Is.Null);
        Assert.That(feedback.Select(item => item.Kind), Is.EqualTo(
            [DragFeedbackKind.Enter, DragFeedbackKind.Over, DragFeedbackKind.Leave]));
        Assert.That(fixture.Completions, Is.Empty);
        Assert.That(fixture.CaptureReleases, Is.Zero);

        fixture.Coordinator.PointerMoved(70, 10);
        var reenteredVisual = fixture.DragDrop.CaptureVisual(Viewport)!.Value;
        Assert.That(reenteredVisual.Bounds.X, Is.EqualTo(initialVisual.Bounds.X + 4));
        Assert.That(reenteredVisual.Bounds.Y, Is.EqualTo(initialVisual.Bounds.Y));
        Assert.That(reenteredVisual.Bounds.Width, Is.EqualTo(initialVisual.Bounds.Width));
        Assert.That(reenteredVisual.Bounds.Height, Is.EqualTo(initialVisual.Bounds.Height));
        Assert.That(feedback.Select(item => item.Kind), Is.EqualTo([
            DragFeedbackKind.Enter, DragFeedbackKind.Over, DragFeedbackKind.Leave,
            DragFeedbackKind.Enter]));
        Assert.That(fixture.DragDrop.HasInputOperation, Is.True);
        Assert.That(fixture.CaptureReleases, Is.Zero);
        Assert.That(fixture.Completions, Is.Empty);

        if (cancel)
            fixture.DragDrop.Cancel(DragCompletionReason.Cancelled);
        else
            fixture.Coordinator.PointerReleased(70, 10);

        Assert.That(fixture.Completions, Is.EqualTo([cancel
            ? new DragCompletion(DragCompletionKind.Cancelled, DragCompletionReason.Cancelled)
            : new DragCompletion(DragCompletionKind.Dropped, DragCompletionReason.None)]));
        Assert.That(deliveries, Has.Count.EqualTo(cancel ? 0 : 1));
        Assert.That(fixture.CaptureReleases, Is.EqualTo(1));
        Assert.That(fixture.DragDrop.HasInputOperation, Is.False);
        Assert.That(fixture.DragDrop.CaptureVisual(Viewport), Is.Null);
        Assert.That(feedback[^1].Kind, Is.EqualTo(DragFeedbackKind.Leave));

        fixture.Coordinator.PointerReleased(70, 10);
        Assert.That(fixture.Completions, Has.Count.EqualTo(1));
        Assert.That(deliveries, Has.Count.EqualTo(cancel ? 0 : 1));
        Assert.That(fixture.CaptureReleases, Is.EqualTo(1));
        Assert.That(fixture.DragDrop.CaptureVisual(Viewport), Is.Null);
    }

    [Test]
    public void CompetingCancellationRequestedByTargetCallbackWaitsUntilCallbackReturns()
    {
        using var fixture = new Fixture();
        var callbackOrder = new List<string>();
        fixture.DragDrop.RegisterTarget(fixture.FirstTarget, _ =>
        {
            callbackOrder.Add("can-drop-start");
            fixture.DragDrop.Cancel(DragCompletionReason.CompetingInput);
            callbackOrder.Add("can-drop-end");
            return true;
        }, _ => true, _ => callbackOrder.Add("feedback"));
        fixture.DragDrop.RegisterSource(fixture.SecondTarget, static () => "second", fixture.Completions.Add);

        Assert.That(fixture.DragDrop.PointerPressed(130, 10), Is.True);
        fixture.DragDrop.PointerMoved(65, 10);

        Assert.That(callbackOrder, Is.EqualTo(["can-drop-start", "can-drop-end"]));
        Assert.That(fixture.Completions.Single(), Is.EqualTo(new DragCompletion(DragCompletionKind.Cancelled, DragCompletionReason.CompetingInput)));
        Assert.That(fixture.CaptureReleases, Is.EqualTo(1));
        Assert.That(fixture.DragDrop.HasInputOperation, Is.False);
    }

    [Test]
    public void RemovingPickedUpSourceKeepsPayloadAndAllowsDropOnLiveTarget()
    {
        using var fixture = new Fixture();
        var feedback = new List<DragFeedback>();
        var deliveries = new List<DragContext>();
        fixture.DragDrop.RegisterTarget(fixture.FirstTarget, _ => true,
            context => { deliveries.Add(context); return true; }, feedback.Add);
        fixture.BeginAndStart();

        fixture.Root.RemoveChild(fixture.Source);
        fixture.DragDrop.PointerMoved(66, 10);

        Assert.That(fixture.Completions, Is.Empty);
        Assert.That(fixture.CaptureReleases, Is.Zero);
        Assert.That(fixture.DragDrop.CaptureVisual(Viewport), Is.Not.Null);

        fixture.DragDrop.PointerReleased(66, 10);

        Assert.That(deliveries, Has.Count.EqualTo(1));
        Assert.That(deliveries[0].Payload, Is.EqualTo("payload"));
        Assert.That(deliveries[0].Source, Is.SameAs(fixture.Source));
        Assert.That(fixture.Completions.Single(), Is.EqualTo(new DragCompletion(DragCompletionKind.Dropped, DragCompletionReason.None)));
        Assert.That(feedback.Select(item => item.Kind).ToArray(), Is.EqualTo([DragFeedbackKind.Enter, DragFeedbackKind.Over, DragFeedbackKind.Leave]));
        Assert.That(fixture.CaptureReleases, Is.EqualTo(1));
        Assert.That(fixture.DragDrop.HasInputOperation, Is.False);
    }

    [Test]
    public void RetiringActiveTargetAllowsCurrentReplacementWithoutCallingRetiredFeedback()
    {
        using var fixture = new Fixture();
        var retiredFeedback = new List<DragFeedback>();
        var replacementFeedback = new List<DragFeedback>();
        int retiredDrops = 0;
        int replacementDrops = 0;
        IDisposable target = fixture.DragDrop.RegisterTarget(fixture.FirstTarget, _ => true,
            _ => { retiredDrops++; return true; }, retiredFeedback.Add);
        fixture.BeginAndStart();

        target.Dispose();
        fixture.DragDrop.RegisterTarget(fixture.SecondTarget, _ => true,
            _ => { replacementDrops++; return true; }, replacementFeedback.Add);
        fixture.DragDrop.PointerMoved(125, 10);
        Assert.That(fixture.Completions, Is.Empty);
        Assert.That(fixture.CaptureReleases, Is.Zero);
        fixture.DragDrop.PointerReleased(125, 10);

        Assert.That(retiredDrops, Is.Zero);
        Assert.That(retiredFeedback.Select(item => item.Kind).ToArray(), Is.EqualTo([DragFeedbackKind.Enter]));
        Assert.That(replacementDrops, Is.EqualTo(1));
        Assert.That(replacementFeedback.Select(item => item.Kind).ToArray(), Is.EqualTo([DragFeedbackKind.Enter, DragFeedbackKind.Leave]));
        Assert.That(fixture.Completions.Single(), Is.EqualTo(new DragCompletion(DragCompletionKind.Dropped, DragCompletionReason.None)));
        Assert.That(fixture.CaptureReleases, Is.EqualTo(1));
        Assert.That(fixture.DragDrop.HasInputOperation, Is.False);
    }
}
