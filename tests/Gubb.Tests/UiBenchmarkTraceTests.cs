using System.Collections.Concurrent;
using System.Diagnostics.Tracing;
using System.Reflection;
using Gubb.Controls;
using Gubb.Diagnostics;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
[NonParallelizable]
public sealed class UiBenchmarkTraceTests
{
    [Test]
    public void Manual_layout_reuses_membership_and_refreshes_text_and_visibility_after_arrange()
    {
        using var listener = new BenchmarkTraceListener();
        var root = new UiRoot();
        root.SetStyleSheets([new StyleSheet([
            new StyleRule(".hidden", new StyleDeclaration<VisibilityMode>(StyleProperties.Visibility,
                StyleValue<VisibilityMode>.From(VisibilityMode.Hidden)))])]);
        var label = new Label { Text = "first" };
        var lower = new Button("lower");
        var upper = new Button("upper");
        root.AddChild(label);
        root.AddChild(lower);
        root.AddChild(upper);
        bool hideUpperOnArrange = false;
        int arrangeCalls = 0;
        IReadOnlyList<ControlPlacement> Arrange(LogicalBounds arrangedViewport)
        {
            arrangeCalls++;
            if (hideUpperOnArrange)
            {
                hideUpperOnArrange = false;
                upper.AddClass("hidden");
            }
            return
            [
                new(label, new LogicalBounds(0, 0, arrangedViewport.Width - 20, 20)),
                new(lower, new LogicalBounds(20, 40, 60, 24)),
                new(upper, new LogicalBounds(20, 40, 60, 24))
            ];
        }

        using var coordinator = new ControlCoordinator(root, Arrange, static () => { });
        const int traceIdentity = 4401;
        coordinator.SetBenchmarkTraceIdentity(traceIdentity);
        var viewport = new LogicalBounds(0, 0, 120, 80);
        coordinator.Update(viewport, Arrange);
        UiElement[] elements = CoordinatorArray<UiElement>(coordinator, "_elements");
        Control[] controls = CoordinatorArray<Control>(coordinator, "_controls");

        long visibilityBeforeResize = coordinator.VisibilityCandidateRefreshCount;
        int arrangeCallsBeforeResize = arrangeCalls;
        viewport = new LogicalBounds(0, 0, 140, 80);
        coordinator.Update(viewport, Arrange);

        Assert.That(arrangeCalls, Is.EqualTo(arrangeCallsBeforeResize + 1));
        Assert.That(coordinator.VisibilityCandidateRefreshCount, Is.EqualTo(visibilityBeforeResize + 1));
        Assert.That(coordinator.TryGetDisplayPlacement(label, out LogicalBounds resizedLabel, out _), Is.True);
        Assert.That(resizedLabel.Width, Is.EqualTo(120));
        Assert.That(CoordinatorArray<UiElement>(coordinator, "_elements"), Is.SameAs(elements));
        Assert.That(CoordinatorArray<Control>(coordinator, "_controls"), Is.SameAs(controls));

        long visibilityBeforeText = coordinator.VisibilityCandidateRefreshCount;
        int stylePassesBeforeText = StylePassCount(listener, traceIdentity);
        int arrangeCallsBeforeText = arrangeCalls;
        label.Text = "updated";
        coordinator.Update(viewport, Arrange);

        Assert.That(arrangeCalls, Is.EqualTo(arrangeCallsBeforeText + 1));
        Assert.That(coordinator.VisibilityCandidateRefreshCount, Is.EqualTo(visibilityBeforeText + 1));
        Assert.That(StylePassCount(listener, traceIdentity), Is.EqualTo(stylePassesBeforeText + 1));
        Assert.That(CoordinatorArray<UiElement>(coordinator, "_elements"), Is.SameAs(elements));
        Assert.That(CoordinatorArray<Control>(coordinator, "_controls"), Is.SameAs(controls));
        using (ControlFrame frame = coordinator.Capture())
        {
            LabelDrawing drawing = (LabelDrawing)frame.DrawOrder.Single(item => ReferenceEquals(item.Origin, label)).Drawing!;
            Assert.That(drawing.Text, Is.EqualTo("updated"));
        }

        int lowerClicks = 0, upperClicks = 0;
        lower.Click += (_, _) => lowerClicks++;
        upper.Click += (_, _) => upperClicks++;
        coordinator.PointerMoved(30, 52);
        Assert.That(upper.IsHovered, Is.True);
        hideUpperOnArrange = true;
        label.Text = "update to arrange";
        int stylePassesBeforeCallback = StylePassCount(listener, traceIdentity);
        coordinator.Update(viewport, Arrange);

        Assert.That(upper.IsHovered, Is.False);
        Assert.That(lower.IsHovered, Is.True,
            "Visibility from the successful arrangement is used before hover resolves the same pointer.");
        Assert.That(StylePassCount(listener, traceIdentity), Is.GreaterThan(stylePassesBeforeCallback + 1),
            "A class changed by the arrangement callback needs a second style resolution.");
        Assert.That(CoordinatorArray<UiElement>(coordinator, "_elements"), Is.SameAs(elements));
        Assert.That(CoordinatorArray<Control>(coordinator, "_controls"), Is.SameAs(controls));

        Assert.That(coordinator.PointerPressed(30, 52), Is.True);
        coordinator.PointerReleased(30, 52);
        Assert.That(lowerClicks, Is.EqualTo(1));
        Assert.That(upperClicks, Is.Zero);
    }

    [Test]
    public void Block_layout_resize_skips_style_pass_until_viewport_condition_changes()
    {
        using var listener = new BenchmarkTraceListener();
        var root = new UiRoot();
        root.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var target = new UiElement();
        target.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        target.AddClass("target");
        root.AddChild(target);
        root.SetStyleSheets([new StyleSheet([
            new StyleRule(".target",
                new StyleDeclaration<LayoutLength>(LayoutProperties.Width,
                    StyleValue<LayoutLength>.From(LayoutLength.Percentage(50))),
                new StyleDeclaration<LayoutLength>(LayoutProperties.Height,
                    StyleValue<LayoutLength>.From(LayoutLength.Percentage(50)))),
            StyleRule.ForViewport(".target", [new ViewportRange(minWidth: 130)],
                new StyleDeclaration<LayoutLength>(LayoutProperties.Width,
                    StyleValue<LayoutLength>.From(LayoutLength.Percentage(25))))
        ])]);
        root.SetThemeStyleSheets([new StyleSheet([
            StyleRule.ForViewport(".target", [new ViewportRange(minHeight: 121)],
                new StyleDeclaration<double>(StyleProperties.Opacity, StyleValue<double>.From(0.5)))
        ])]);

        using var coordinator = new ControlCoordinator(root, static () => { });
        const int traceIdentity = 4402;
        coordinator.SetBenchmarkTraceIdentity(traceIdentity);

        coordinator.Update(new LogicalBounds(0, 0, 120, 100));
        int stylePassesAfterInitialLayout = BlockStylePassCount(listener, traceIdentity);
        Assert.That(stylePassesAfterInitialLayout, Is.GreaterThan(0),
            "The initial block layout resolves its styles.");
        AssertLayout(root, target, expectedWidth: 60, expectedHeight: 50);

        coordinator.Update(new LogicalBounds(0, 0, 125, 100));
        Assert.That(BlockStylePassCount(listener, traceIdentity), Is.EqualTo(stylePassesAfterInitialLayout),
            "A resize inside the same viewport-condition range does not change the resolved styles.");
        AssertLayout(root, target, expectedWidth: 62.5, expectedHeight: 50);

        coordinator.Update(new LogicalBounds(0, 0, 130, 100));
        Assert.That(BlockStylePassCount(listener, traceIdentity), Is.EqualTo(stylePassesAfterInitialLayout + 1),
            "Viewport minimums are inclusive, so crossing 130 changes the matching rule.");
        AssertLayout(root, target, expectedWidth: 32.5, expectedHeight: 50);

        coordinator.Update(new LogicalBounds(0, 0, 130, 120));
        Assert.That(BlockStylePassCount(listener, traceIdentity), Is.EqualTo(stylePassesAfterInitialLayout + 1),
            "A height resize below the theme minimum does not change either viewport condition.");
        AssertLayout(root, target, expectedWidth: 32.5, expectedHeight: 60);
        Assert.That(target.TryGetEffectiveStyle(StyleProperties.Opacity, out EffectiveStyle<double> opacityBeforeHeightRule), Is.True);
        Assert.That(opacityBeforeHeightRule.Value, Is.EqualTo(1));

        coordinator.Update(new LogicalBounds(0, 0, 129, 120));
        Assert.That(BlockStylePassCount(listener, traceIdentity), Is.EqualTo(stylePassesAfterInitialLayout + 2));
        AssertLayout(root, target, expectedWidth: 64.5, expectedHeight: 60);

        coordinator.Update(new LogicalBounds(0, 0, 129, 121));
        Assert.That(BlockStylePassCount(listener, traceIdentity), Is.EqualTo(stylePassesAfterInitialLayout + 3));
        AssertLayout(root, target, expectedWidth: 64.5, expectedHeight: 60.5);
        Assert.That(target.TryGetEffectiveStyle(StyleProperties.Opacity, out EffectiveStyle<double> themedOpacity), Is.True);
        Assert.That(themedOpacity.Value, Is.EqualTo(0.5), "The theme rule applies at its minimum height.");
    }

    [Test]
    public void Geometry_hover_reversion_keeps_layout_and_hover_paired_before_followup_click()
    {
        using var listener = new BenchmarkTraceListener();
        var root = new UiRoot();
        var spacer = new Button("spacer");
        spacer.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        spacer.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(80));
        spacer.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        var target = new Button("target") { Id = "hover-revert-target" };
        target.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        target.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(80));
        root.AddChild(spacer);
        root.AddChild(target);
        root.SetStyleSheets([new StyleSheet([
            new StyleRule("#hover-revert-target", new StyleDeclaration<LayoutLength>(LayoutProperties.Height,
                StyleValue<LayoutLength>.From(LayoutLength.Pixels(40)))),
            new StyleRule("#hover-revert-target:hover", new StyleDeclaration<LayoutLength>(LayoutProperties.Height,
                StyleValue<LayoutLength>.From(LayoutLength.Pixels(10))))
        ])]);

        using var coordinator = new ControlCoordinator(root, static () => { });
        const int traceIdentity = 4402;
        coordinator.SetBenchmarkTraceIdentity(traceIdentity);
        var viewport = new LogicalBounds(0, 0, 120, 100);
        coordinator.Update(viewport);
        Assert.That(root.TryGetLayoutBounds(target, out LayoutBox initialTarget), Is.True);
        Assert.That(initialTarget.BorderBox.Y, Is.EqualTo(40));
        Assert.That(initialTarget.BorderBox.Height, Is.EqualTo(40));

        coordinator.PointerMoved(10, 20);
        coordinator.Update(viewport);
        Assert.That(spacer.IsHovered, Is.True);
        Assert.That(target.IsHovered, Is.False);

        spacer.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
        coordinator.Update(viewport);

        Assert.That(root.TryGetLayoutBounds(target, out LayoutBox revertedTarget), Is.True);
        Assert.That(revertedTarget.BorderBox.Y, Is.Zero);
        Assert.That(revertedTarget.BorderBox.Height, Is.EqualTo(40));
        Assert.That(target.IsHovered, Is.False);

        int clicks = 0;
        target.Click += (_, _) => clicks++;
        Assert.That(coordinator.PointerPressed(10, 5), Is.True);
        coordinator.PointerReleased(10, 5);
        coordinator.Update(viewport);

        Assert.That(clicks, Is.EqualTo(1));
        Assert.That(listener.PhaseEvents.Count(item => item.Window == traceIdentity && item.Phase == "layout.style.revert"),
            Is.EqualTo(1));
        Assert.That(target.IsHovered, Is.True);
        Assert.That(root.TryGetLayoutBounds(target, out LayoutBox clickedTarget), Is.True);
        Assert.That(clickedTarget.BorderBox.Height, Is.EqualTo(10));
    }

    [Test]
    public void StylePassTotalsReportBoundedStagesAndRestoreNestedAmbientIdentity()
    {
        using var listener = new BenchmarkTraceListener();

        Assert.That(UiBenchmarkTrace.BeginStylePassTiming(), Is.Null,
            "Style timing must be absent without an enabled ambient window scope.");

        using (UiBenchmarkTrace.Begin(1101, "outer"))
        {
            using (UiBenchmarkTrace.StylePassTiming outer = UiBenchmarkTrace.BeginStylePassTiming()!)
            {
                outer.SetStage(UiBenchmarkTrace.StylePassStage.Matching);
                outer.SetStage(UiBenchmarkTrace.StylePassStage.ResolvePublish);
                outer.SetStage(UiBenchmarkTrace.StylePassStage.SnapshotProof);
                outer.Complete();
            }

            using (UiBenchmarkTrace.Begin(2202, "inner"))
            using (UiBenchmarkTrace.StylePassTiming inner = UiBenchmarkTrace.BeginStylePassTiming()!)
            {
                inner.SetStage(UiBenchmarkTrace.StylePassStage.Matching);
                inner.SetStage(UiBenchmarkTrace.StylePassStage.ResolvePublish);
            }

            using (UiBenchmarkTrace.StylePassTiming restored = UiBenchmarkTrace.BeginStylePassTiming()!)
            {
                restored.SetStage(UiBenchmarkTrace.StylePassStage.SnapshotProof);
                restored.Complete();
            }
        }

        BenchmarkStyleEvent[] styleEvents = listener.StyleEvents.ToArray();
        Assert.That(styleEvents, Has.Length.EqualTo(3));
        AssertStyleEvent(styleEvents[0], window: 1101, depth: 1, completed: 1);
        AssertStyleEvent(styleEvents[1], window: 2202, depth: 2, completed: 0);
        AssertStyleEvent(styleEvents[2], window: 1101, depth: 1, completed: 1);

        BenchmarkPhaseEvent[] phases = listener.PhaseEvents.ToArray();
        Assert.That(phases.Select(item => (item.Window, item.Phase, item.Depth)), Is.EqualTo(new[]
        {
            (2202, "inner", 2),
            (1101, "outer", 1)
        }));
    }

    private static void AssertStyleEvent(BenchmarkStyleEvent item, int window, int depth, int completed)
    {
        Assert.Multiple(() =>
        {
            Assert.That(item.Window, Is.EqualTo(window));
            Assert.That(item.Depth, Is.EqualTo(depth));
            Assert.That(item.Completed, Is.EqualTo(completed));
            Assert.That(item.TotalTicks, Is.GreaterThanOrEqualTo(0));
            Assert.That(item.DiscoveryTicks, Is.GreaterThanOrEqualTo(0));
            Assert.That(item.MatchingTicks, Is.GreaterThanOrEqualTo(0));
            Assert.That(item.ResolvePublishTicks, Is.GreaterThanOrEqualTo(0));
            Assert.That(item.SnapshotProofTicks, Is.GreaterThanOrEqualTo(0));
            Assert.That(item.DiscoveryTicks + item.MatchingTicks + item.ResolvePublishTicks + item.SnapshotProofTicks,
                Is.EqualTo(item.TotalTicks));
        });
    }

    private static T[] CoordinatorArray<T>(ControlCoordinator coordinator, string fieldName)
    {
        FieldInfo? field = typeof(ControlCoordinator).GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.That(field, Is.Not.Null);
        return (T[])field!.GetValue(coordinator)!;
    }

    private static int StylePassCount(BenchmarkTraceListener listener, int identity) => listener.PhaseEvents.Count(item =>
        item.Window == identity && item.Phase == "style.resolve");

    private static int BlockStylePassCount(BenchmarkTraceListener listener, int identity) => listener.PhaseEvents.Count(item =>
        item.Window == identity && item.Phase == "layout.style.initial");

    private static void AssertLayout(UiRoot root, UiElement element, double expectedWidth, double expectedHeight)
    {
        Assert.That(root.TryGetLayoutBounds(element, out LayoutBox bounds), Is.True);
        Assert.That(bounds.BorderBox.Width, Is.EqualTo(expectedWidth));
        Assert.That(bounds.BorderBox.Height, Is.EqualTo(expectedHeight));
    }

    private readonly record struct BenchmarkStyleEvent(int Window, long TotalTicks, long DiscoveryTicks,
        long MatchingTicks, long ResolvePublishTicks, long SnapshotProofTicks, int Completed, int Depth);

    private readonly record struct BenchmarkPhaseEvent(int Window, string Phase, int Depth);

    private sealed class BenchmarkTraceListener : EventListener
    {
        private const string TraceSourceName = "Gubb-BenchmarkWorkTrace";

        internal ConcurrentQueue<BenchmarkStyleEvent> StyleEvents { get; } = new();
        internal ConcurrentQueue<BenchmarkPhaseEvent> PhaseEvents { get; } = new();

        protected override void OnEventSourceCreated(EventSource eventSource)
        {
            if (eventSource.Name == TraceSourceName)
                EnableEvents(eventSource, EventLevel.Verbose, EventKeywords.All);
        }

        protected override void OnEventWritten(EventWrittenEventArgs eventData)
        {
            if (eventData.EventSource.Name != TraceSourceName || eventData.Payload is not { } payload)
                return;

            if (eventData.EventId == 2)
            {
                StyleEvents.Enqueue(new BenchmarkStyleEvent(
                    Number(payload, 0), Number64(payload, 2), Number64(payload, 3), Number64(payload, 4),
                    Number64(payload, 5), Number64(payload, 6), Number(payload, 7), Number(payload, 8)));
            }
            else if (eventData.EventId == 1)
            {
                PhaseEvents.Enqueue(new BenchmarkPhaseEvent(Number(payload, 0),
                    Convert.ToString(payload[1], System.Globalization.CultureInfo.InvariantCulture)!, Number(payload, 4)));
            }
        }

        private static int Number(IReadOnlyList<object?> payload, int index) =>
            Convert.ToInt32(payload[index], System.Globalization.CultureInfo.InvariantCulture);

        private static long Number64(IReadOnlyList<object?> payload, int index) =>
            Convert.ToInt64(payload[index], System.Globalization.CultureInfo.InvariantCulture);
    }
}
