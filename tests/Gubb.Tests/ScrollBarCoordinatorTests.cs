using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Themes;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class ScrollBarCoordinatorTests
{
    private static readonly LogicalBounds ViewportBounds = new(0, 0, 160, 100);
    private static readonly TextContentMeasurer MeasureText =
        (text, _, _, _, _, _, _, _) => new TextContentMetrics(text.Length * 7, 7, 14);

    private sealed class Harness : IDisposable
    {
        internal UiRoot Root { get; } = new();
        internal ScrollPanel Panel { get; } = new(100);
        internal ControlCoordinator Coordinator { get; }

        internal Harness()
        {
            Panel.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(ViewportBounds.Width));
            var content = new UiElement();
            content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            content.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(350));
            Panel.Content.AddChild(content);
            Root.AddChild(Panel);
            Coordinator = new(Root, () => { });
            Coordinator.Update(ViewportBounds);
        }

        internal LogicalBounds Track
        {
            get
            {
                Assert.That(Coordinator.TryGetDisplayPlacement(Panel.VerticalScrollBar, out LogicalBounds bounds, out _), Is.True);
                return bounds;
            }
        }

        internal void Click(double x, double y)
        {
            Assert.That(Coordinator.PointerPressed(x, y), Is.True);
            Coordinator.PointerReleased(x, y);
        }

        public void Dispose()
        {
            Coordinator.Dispose();
            Root.Dispose();
        }
    }

    private sealed class DisablingScrollOwner : UiElement
    {
        internal DisablingScrollOwner() => DisablesChildrenWhenDisabled = true;
    }

    [Test]
    public void TrackPageClickMovesByViewportAndClampsAtContentEnd()
    {
        using var fixture = new Harness();
        LogicalBounds track = fixture.Track;
        Assert.That(fixture.Panel.Viewport.CommittedScrollExtent - fixture.Panel.Viewport.CommittedScrollViewportHeight, Is.EqualTo(250));

        fixture.Click(track.X + track.Width / 2, track.Bottom - 1);
        Assert.That(fixture.Panel.Viewport.ScrollOffsetY, Is.EqualTo(100));
        fixture.Click(track.X + track.Width / 2, track.Bottom - 1);
        Assert.That(fixture.Panel.Viewport.ScrollOffsetY, Is.EqualTo(200));
        fixture.Click(track.X + track.Width / 2, track.Bottom - 1);

        Assert.That(fixture.Panel.Viewport.ScrollOffsetY, Is.EqualTo(250));
    }

    [Test]
    public void FocusedInnerScrollBarConsumesPageDownAtEndAndHomeEndStayWithItsViewport()
    {
        using var root = new UiRoot();
        var outer = new ScrollPanel(100);
        outer.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(160));
        var inner = new ScrollPanel(60);
        inner.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        var innerContent = new UiElement { Tag = "div" };
        innerContent.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        innerContent.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(240));
        inner.Content.AddChild(innerContent);
        var otherControl = new Button("Elsewhere");
        otherControl.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        otherControl.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        otherControl.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        var outerContent = new UiElement { Tag = "div" };
        outerContent.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        outerContent.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(300));
        outer.Content.AddChild(inner);
        outer.Content.AddChild(otherControl);
        outer.Content.AddChild(outerContent);
        root.AddChild(outer);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        coordinator.Update(ViewportBounds);

        ScrollBar innerBar = inner.VerticalScrollBar;
        Assert.That(innerBar.HasScrollableRange, Is.True);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(innerBar), Is.True,
            "A real nested ScrollBar with overflow can receive ordinary keyboard focus.");
        inner.Viewport.ScrollTo(double.MaxValue);
        coordinator.Update(ViewportBounds);
        double innerEnd = innerBar.Offset;
        double outerBefore = outer.Viewport.ScrollOffsetY;
        Assert.That(innerEnd, Is.GreaterThan(0));

        Assert.That(coordinator.KeyboardNavigationKeyPressed(EditorKey.PageDown, isRepeat: false,
            shift: false, control: false, alt: false, super: false), Is.True);
        coordinator.Update(ViewportBounds);
        Assert.That(innerBar.Offset, Is.EqualTo(innerEnd));
        Assert.That(outer.Viewport.ScrollOffsetY, Is.EqualTo(outerBefore),
            "PageDown at the focused inner bar's limit must not move the enclosing panel.");

        Assert.That(coordinator.RouteFocusedRangeKey(RangeControlKey.Home, isRepeat: false,
            shift: false, control: false, alt: false, super: false), Is.True);
        coordinator.Update(ViewportBounds);
        Assert.That(innerBar.Offset, Is.Zero);
        Assert.That(outer.Viewport.ScrollOffsetY, Is.EqualTo(outerBefore));
        Assert.That(coordinator.RouteFocusedRangeKey(RangeControlKey.End, isRepeat: false,
            shift: false, control: false, alt: false, super: false), Is.True);
        coordinator.Update(ViewportBounds);
        Assert.That(innerBar.Offset, Is.EqualTo(innerEnd));
        Assert.That(outer.Viewport.ScrollOffsetY, Is.EqualTo(outerBefore));

        inner.Viewport.ScrollTo(25);
        coordinator.Update(ViewportBounds);
        Assert.That(coordinator.SetKeyboardTarget(otherControl), Is.True);
        double innerBeforeUnfocusedKey = innerBar.Offset;
        _ = coordinator.KeyboardNavigationKeyPressed(EditorKey.PageDown, isRepeat: false,
            shift: false, control: false, alt: false, super: false);
        Assert.That(innerBar.Offset, Is.EqualTo(innerBeforeUnfocusedKey),
            "A ScrollBar that no longer owns focus must not apply its keyboard action.");
    }

    [Test]
    public void StandaloneBarKeepsTabFocusOnlyWhileItsLinkedViewportIsUsable()
    {
        using var root = new UiRoot();
        var before = new Button("Before");
        before.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        before.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(80));
        before.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        var wrapper = new UiElement();
        wrapper.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        wrapper.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        var linkedViewport = new ScrollViewport();
        linkedViewport.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        linkedViewport.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(60));
        var content = new UiElement();
        content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var document = new UiElement();
        document.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        document.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(240));
        content.AddChild(document);
        linkedViewport.AddChild(content);
        var bar = new ScrollBar(linkedViewport);
        bar.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        bar.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(12));
        bar.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(60));
        var after = new Button("After");
        after.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        after.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(80));
        after.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        wrapper.AddChild(linkedViewport);
        root.AddChild(before);
        root.AddChild(wrapper);
        root.AddChild(bar);
        root.AddChild(after);

        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        var hostBounds = new LogicalBounds(0, 0, 160, 400);
        coordinator.Update(hostBounds);
        coordinator.SetKeyboardFocus(true);

        Assert.That(coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, false, false, false, false, false), Is.True);
        Assert.That(coordinator.FocusedControl, Is.SameAs(before));
        Assert.That(coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, false, false, false, false, false), Is.True);
        Assert.That(coordinator.FocusedControl, Is.SameAs(bar));

        linkedViewport.ScrollTo(double.MaxValue);
        coordinator.Update(hostBounds);
        double retainedOffset = bar.Offset;
        Assert.That(retainedOffset, Is.GreaterThan(0));

        wrapper.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
        coordinator.Update(hostBounds);
        Assert.That(bar.Offset, Is.EqualTo(retainedOffset), "Hiding the linked viewport must retain its committed offset.");
        Assert.That(coordinator.FocusedControl, Is.Null,
            "The visible external bar must lose focus when its linked viewport is absent.");
        Assert.That(coordinator.SetKeyboardTarget(bar), Is.False,
            "Explicit focus must reject a bar whose linked viewport is hidden.");

        wrapper.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        coordinator.Update(hostBounds);
        Assert.That(bar.Offset, Is.EqualTo(retainedOffset));
        Assert.That(coordinator.SetKeyboardTarget(bar), Is.True);
        Assert.That(coordinator.RouteFocusedRangeKey(RangeControlKey.Home, false, false, false, false, false), Is.True);
        coordinator.Update(hostBounds);
        Assert.That(bar.Offset, Is.Zero, "The revealed bar must operate its linked viewport again.");

        linkedViewport.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(240));
        coordinator.Update(hostBounds);
        Assert.That(bar.HasScrollableRange, Is.False);
        Assert.That(coordinator.FocusedControl, Is.Null,
            "A resize that removes overflow must retire scrollbar focus.");
        Assert.That(coordinator.SetKeyboardTarget(bar), Is.False,
            "Explicit focus must reject the bar when the linked content fits.");
    }

    [Test]
    public void FullLengthThumbStillScrollsByDetentAndLogicalWheelDistance()
    {
        using var root = new UiRoot();
        var panel = new ScrollPanel(20);
        panel.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        var content = new UiElement();
        content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        content.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(200));
        panel.Content.AddChild(content);
        var bar = new ScrollBar(panel.Viewport);
        bar.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        bar.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(12));
        bar.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
        root.AddChild(panel);
        root.AddChild(bar);

        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        var viewport = new LogicalBounds(0, 0, 120, 100);
        coordinator.Update(viewport);
        Assert.That(coordinator.TryGetDisplayPlacement(bar, out LogicalBounds track, out _), Is.True);
        Assert.That(bar.Extent - bar.ViewportLength, Is.EqualTo(180));
        LogicalBounds thumb = ScrollBar.ThumbBounds(track, bar.Extent, bar.ViewportLength, bar.Offset,
            ScrollBarOrientation.Vertical);
        Assert.That(thumb.Height, Is.EqualTo(track.Height),
            "The 24-pixel minimum thumb fills this short track while content still overflows.");

        double wheelX = track.X + track.Width / 2;
        double wheelY = track.Y + track.Height / 2;
        coordinator.PointerWheel(wheelX, wheelY, 0, -1);
        coordinator.Update(viewport);
        Assert.That(bar.Offset, Is.EqualTo(48), "One negative wheel detent must advance the viewport once.");

        coordinator.PointerWheel(wheelX, wheelY, 0, 1);
        coordinator.Update(viewport);
        Assert.That(bar.Offset, Is.Zero, "One positive wheel detent must return to the start.");

        coordinator.PointerWheelDistance(wheelX, wheelY, 0, 17);
        coordinator.Update(viewport);
        Assert.That(bar.Offset, Is.EqualTo(17), "Positive logical wheel distance must move forward once.");
        coordinator.PointerWheelDistance(wheelX, wheelY, 0, -17);
        coordinator.Update(viewport);
        Assert.That(bar.Offset, Is.Zero, "Negative logical wheel distance must move back once.");

        Assert.That(coordinator.TryGetDisplayPlacement(panel.Viewport, out LogicalBounds contentBounds, out _), Is.True);
        coordinator.PointerWheelDistance(contentBounds.X + 8, contentBounds.Y + 8, 0, 10);
        coordinator.Update(viewport);
        Assert.That(panel.Viewport.ScrollOffsetY, Is.EqualTo(10),
            "A short-track viewport also scrolls from its ordinary content area.");
    }

    [Test]
    public void WheelAtInnerBarEndFallsThroughToScrollableOuterViewportOnce()
    {
        using var root = new UiRoot();
        var outer = new ScrollPanel(80);
        outer.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        var inner = new ScrollPanel(30);
        inner.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(80));
        var innerDocument = new UiElement();
        innerDocument.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        innerDocument.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(120));
        inner.Content.AddChild(innerDocument);
        var outerDocument = outer.Content;
        outerDocument.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        outerDocument.AddChild(inner);
        var followingContent = new UiElement();
        followingContent.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        followingContent.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(100));
        outerDocument.AddChild(followingContent);
        root.AddChild(outer);

        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        var viewport = new LogicalBounds(0, 0, 120, 100);
        coordinator.Update(viewport);
        inner.Viewport.ScrollTo(double.MaxValue);
        coordinator.Update(viewport);
        double innerEnd = inner.VerticalScrollBar.Offset;
        Assert.That(innerEnd, Is.GreaterThan(0));
        Assert.That(outer.VerticalScrollBar.Extent - outer.VerticalScrollBar.ViewportLength, Is.GreaterThan(0));
        Assert.That(outer.Viewport.ScrollOffsetY, Is.Zero);
        Assert.That(coordinator.TryGetDisplayPlacement(inner.VerticalScrollBar, out LogicalBounds innerTrack, out _), Is.True);

        coordinator.PointerWheelDistance(innerTrack.X + innerTrack.Width / 2,
            innerTrack.Y + innerTrack.Height / 2, 0, 20);
        coordinator.Update(viewport);

        Assert.That(inner.VerticalScrollBar.Offset, Is.EqualTo(innerEnd),
            "The exhausted inner bar must not move its own viewport past the end.");
        Assert.That(outer.Viewport.ScrollOffsetY, Is.EqualTo(20),
            "One wheel event over the exhausted bar is offered to the eligible outer viewport once.");
    }

    [Test]
    public void DisabledOwnerCannotWheelAnExternalBarButEnabledBarUsesItsViewport()
    {
        using var root = new UiRoot();
        var panel = new ScrollPanel(60);
        panel.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        var content = new UiElement();
        content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        content.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(240));
        panel.Content.AddChild(content);
        var disabledOwner = new DisablingScrollOwner();
        disabledOwner.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var bar = new ScrollBar(panel.Viewport);
        bar.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        bar.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(12));
        bar.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(60));
        disabledOwner.AddChild(bar);
        root.AddChild(panel);
        root.AddChild(disabledOwner);

        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        var viewport = new LogicalBounds(0, 0, 160, 160);
        coordinator.Update(viewport);
        Assert.That(coordinator.TryGetDisplayPlacement(bar, out LogicalBounds track, out _), Is.True);
        disabledOwner.IsEnabled = false;

        coordinator.PointerWheelDistance(track.X + track.Width / 2, track.Y + track.Height / 2, 0, 30);
        coordinator.Update(viewport);
        Assert.That(panel.Viewport.ScrollOffsetY, Is.Zero,
            "A disabled ancestor of the external bar must prevent the bar from moving its linked viewport.");

        disabledOwner.IsEnabled = true;
        coordinator.PointerWheelDistance(track.X + track.Width / 2, track.Y + track.Height / 2, 0, 30);
        coordinator.Update(viewport);
        Assert.That(panel.Viewport.ScrollOffsetY, Is.EqualTo(30),
            "The same linked viewport must scroll when the bar's owning branch is enabled.");
    }

    [Test]
    public void FileBrowserEntriesBandScrollbarKeepsWheelOwnershipBesideItsListBox()
    {
        using var root = new UiRoot();
        var host = new UiElement();
        host.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        host.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        host.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(240));
        host.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(80));

        var entries = new ListBox();
        entries.ViewportStyle.Set(LayoutProperties.Height, LayoutLength.Percentage(100));
        for (int index = 0; index < 12; index++) entries.AddItem(new ListItem($"File {index:D2}"));

        var band = new FileBrowserEntriesBand(entries);
        host.AddChild(band);
        root.AddChild(host);

        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        coordinator.Update(new LogicalBounds(0, 0, 360, 200));

        Assert.That(entries.OwnsViewport(band.ScrollBar.Viewport), Is.True);
        Assert.That(band.ScrollBar.HasScrollableRange, Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(band.ScrollBar, out LogicalBounds barBounds, out _), Is.True);
        Assert.That(barBounds.Width, Is.GreaterThan(0));
        Assert.That(barBounds.Height, Is.GreaterThan(0));

        int barWheelEvents = 0;
        int entriesWheelEvents = 0;
        band.ScrollBar.PointerWheel += (_, _) => barWheelEvents++;
        entries.PointerWheel += (_, _) => entriesWheelEvents++;

        double hitX = barBounds.X + barBounds.Width / 2;
        double hitY = barBounds.Y + barBounds.Height / 2;
        coordinator.PointerWheelDistance(hitX, hitY, 0, 12);
        coordinator.Update(new LogicalBounds(0, 0, 360, 200));

        Assert.That(barWheelEvents, Is.EqualTo(1), "The displayed sibling scrollbar receives the wheel hit once.");
        Assert.That(entriesWheelEvents, Is.Zero, "The adjacent ListBox does not claim the scrollbar's wheel hit.");
        Assert.That(band.ScrollBar.Viewport.ScrollOffsetY, Is.EqualTo(12),
            "The scrollbar applies the logical wheel distance to its linked ListBox viewport.");
    }

    [Test]
    public void ThumbDragRemainsCapturedOutsideTrackAndCommitsClampedOffsetOnRelease()
    {
        using var fixture = new Harness();
        fixture.Panel.Viewport.ScrollTo(80);
        fixture.Coordinator.Update(ViewportBounds);
        LogicalBounds track = fixture.Track;
        LogicalBounds thumb = ScrollBar.ThumbBounds(track, 350, 100, fixture.Panel.Viewport.ScrollOffsetY,
            ScrollBarOrientation.Vertical);
        double pressX = thumb.X + thumb.Width / 2;
        double pressY = thumb.Y + thumb.Height / 2;

        Assert.That(fixture.Coordinator.PointerPressed(pressX, pressY), Is.True);
        Assert.That(fixture.Coordinator.HasMouseInteraction, Is.True);
        fixture.Coordinator.PointerMoved(track.X - 20, track.Bottom - 1);
        fixture.Coordinator.PointerReleased(track.X - 20, track.Bottom - 1);

        Assert.That(fixture.Panel.Viewport.ScrollOffsetY, Is.EqualTo(250));
        Assert.That(fixture.Coordinator.HasMouseInteraction, Is.False);
    }

    [Test]
    public void TranslatedScrollPanelDisplayedThumbPressDoesNotPageDown()
    {
        using var root = new UiRoot();
        var panel = new ScrollPanel(100);
        panel.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(160));
        panel.LocalStyle.Set(LayoutProperties.MarginTop, 400d);
        panel.LocalStyle.Set(StyleProperties.Transform, new TransformList(
            TransformOperation.Translate(TransformLength.Pixels(0), TransformLength.Pixels(-300))));
        var content = new UiElement();
        content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        content.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(350));
        panel.Content.AddChild(content);
        root.AddChild(panel);

        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        coordinator.Update(new LogicalBounds(0, 0, 160, 300));

        ScrollBar bar = panel.VerticalScrollBar;
        Assert.That(coordinator.TryGetDisplayPlacement(bar, out LogicalBounds track, out _), Is.True);
        LogicalBounds displayedThumb = ScrollBar.ThumbBounds(track, bar.Extent, bar.ViewportLength, bar.Offset,
            ScrollBarOrientation.Vertical);
        Assert.That(displayedThumb.Y, Is.EqualTo(100),
            "The source track at y=400 is translated into the window at y=100.");

        double pressX = displayedThumb.X + displayedThumb.Width / 2;
        double pressY = displayedThumb.Y + displayedThumb.Height / 2;
        Assert.That(coordinator.PointerPressed(pressX, pressY), Is.True);
        Assert.That(panel.Viewport.ScrollOffsetY, Is.Zero,
            "Pressing the displayed thumb must capture a drag instead of paging the source track.");
        coordinator.PointerMoved(pressX, pressY + 20);
        coordinator.PointerReleased(pressX, pressY + 20);

        Assert.That(panel.Viewport.ScrollOffsetY, Is.GreaterThan(0),
            "Moving the captured thumb 20 host pixels must update its scroll offset after inverse mapping.");
    }

    [Test]
    public void HorizontalThumbDragCommitsFinalOffsetAndRetiresCaptureOutsideTrack()
    {
        using var root = new UiRoot();
        var panel = new ScrollPanel(80, horizontalScrollBar: true);
        panel.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(200));
        var content = new UiElement { Tag = "div" };
        content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        content.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(420));
        content.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(60));
        panel.Content.AddChild(content);
        root.AddChild(panel);

        using var coordinator = new ControlCoordinator(root, static () => { });
        var viewport = new LogicalBounds(0, 0, 200, 140);
        coordinator.Update(viewport);
        ScrollBar bar = panel.HorizontalScrollBar!;
        Assert.That(bar.HasScrollableRange, Is.True);
        panel.Viewport.ScrollTo(60, 0);
        coordinator.Update(viewport);
        Assert.That(coordinator.TryGetDisplayPlacement(bar, out LogicalBounds track, out _), Is.True);

        LogicalBounds thumb = ScrollBar.ThumbBounds(track, bar.Extent, bar.ViewportLength, bar.Offset,
            ScrollBarOrientation.Horizontal);
        double pressX = thumb.X + thumb.Width / 2;
        double pressY = thumb.Y + thumb.Height / 2;
        Assert.That(coordinator.PointerPressed(pressX, pressY), Is.True);
        Assert.That(coordinator.HasMouseInteraction, Is.True);

        double releaseX = track.Right + 20;
        coordinator.PointerMoved(releaseX, pressY);
        coordinator.PointerReleased(releaseX, pressY);

        Assert.That(bar.Offset, Is.EqualTo(bar.Extent - bar.ViewportLength).Within(0.001));
        Assert.That(coordinator.HasMouseInteraction, Is.False);
    }

    [Test]
    public void NarrowListViewHorizontalThumbCanReachEndAndDisableRetiresCaptureOnce()
    {
        using var root = new UiRoot();
        var view = new ListView([new ListViewColumn("Name", 70), new ListViewColumn("Value", 100)]);
        view.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(92));
        view.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(72));
        var item = new ListViewItem(["Alpha", "one"]);
        view.AddItem(item);
        root.AddChild(view);
        root.SetStyleSheets([new StyleSheet([new StyleRule(".listview-viewport",
            new StyleDeclaration<LayoutLength>(LayoutProperties.Height,
                StyleValue<LayoutLength>.From(LayoutLength.Pixels(58))))])]);
        int nativeReleases = 0;
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText,
            releaseContentPointerCapture: () => nativeReleases++);
        coordinator.Update(ViewportBounds);

        ScrollBar bar = view.HorizontalScrollBar;
        Assert.That(coordinator.TryGetDisplayPlacement(bar, out LogicalBounds track, out _), Is.True);
        Assert.That(bar.Extent, Is.EqualTo(170));
        Assert.That(bar.ViewportLength, Is.EqualTo(92));
        Assert.That(bar.HasScrollableRange, Is.True);
        ListViewRow header = view.Header;
        ListViewRow row = view.Row(item) ?? throw new InvalidOperationException("The populated ListView row was not created.");

        LogicalBounds thumb = ScrollBar.ThumbBounds(track, bar.Extent, bar.ViewportLength, bar.Offset,
            ScrollBarOrientation.Horizontal);
        Assert.That(coordinator.PointerPressed(thumb.X + thumb.Width / 2, thumb.Y + thumb.Height / 2), Is.True);
        coordinator.PointerMoved(track.Right + 100, track.Y + track.Height / 2);
        coordinator.PointerReleased(track.Right + 100, track.Y + track.Height / 2);

        Assert.That(bar.Offset, Is.EqualTo(78));
        Assert.That(nativeReleases, Is.EqualTo(1));
        Assert.That(coordinator.HasInputOwner, Is.False);
        Assert.That(coordinator.HasMouseInteraction, Is.False);
        Assert.That(view.Items, Has.Count.EqualTo(1));
        Assert.That(view.Items[0], Is.SameAs(item));
        Assert.That(view.Header, Is.SameAs(header));
        Assert.That(view.Row(item), Is.SameAs(row));

        bar.Viewport.ScrollTo(0, 0);
        coordinator.Update(ViewportBounds);
        Assert.That(bar.Offset, Is.Zero, "The two-axis reset publishes the horizontal offset before a new gesture.");
        Assert.That(coordinator.HasInputOwner, Is.False);
        Assert.That(coordinator.TryGetDisplayPlacement(bar, out track, out _), Is.True);
        thumb = ScrollBar.ThumbBounds(track, bar.Extent, bar.ViewportLength, bar.Offset,
            ScrollBarOrientation.Horizontal);
        Assert.That(coordinator.PointerPressed(thumb.X + thumb.Width / 2, thumb.Y + thumb.Height / 2), Is.True);
        Assert.That(coordinator.HasInputOwner, Is.True);
        Assert.That(coordinator.HasMouseInteraction, Is.True);
        bar.IsEnabled = false;
        coordinator.PointerMoved(track.Right + 100, track.Y + track.Height / 2);
        coordinator.PointerReleased(track.Right + 100, track.Y + track.Height / 2);

        Assert.That(bar.Offset, Is.Zero);
        Assert.That(nativeReleases, Is.EqualTo(2));
        Assert.That(coordinator.HasInputOwner, Is.False);
        Assert.That(coordinator.HasMouseInteraction, Is.False);
        Assert.That(view.Header, Is.SameAs(header));
        Assert.That(view.Row(item), Is.SameAs(row));
    }

    [Test]
    public void ScrollPanelReleaseCallbackSeesRetiredGestureBeforeStartingSuccessor()
    {
        var root = new UiRoot();
        var panel = new ScrollPanel(100);
        var content = new UiElement();
        content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        content.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(350));
        panel.Content.AddChild(content);
        root.AddChild(panel);

        ControlCoordinator coordinator = null!;
        int nativeReleases = 0;
        bool inReleaseCallback = false;
        bool callbackObservedRetirement = false;
        bool successorStarted = false;
        bool callbackQueuedOffset100 = false;
        LogicalBounds viewport = new(0, 0, ViewportBounds.Width, ViewportBounds.Height);
        coordinator = new ControlCoordinator(root, static () => { }, releaseContentPointerCapture: () =>
        {
            nativeReleases++;
            if (inReleaseCallback || nativeReleases != 1) return;
            inReleaseCallback = true;
            try
            {
                callbackObservedRetirement = !coordinator.HasInputOwner && !coordinator.HasMouseInteraction;
                Assert.That(callbackObservedRetirement, Is.True);
                Assert.That(panel.Viewport.ScrollOffsetY, Is.EqualTo(250),
                    "the captured thumb publishes its live offset before the release callback");
                Assert.That(coordinator.TryGetDisplayPlacement(panel.VerticalScrollBar, out LogicalBounds currentTrack, out _), Is.True);
                ScrollBar bar = panel.VerticalScrollBar;
                Assert.That(bar.Offset, Is.EqualTo(250));
                LogicalBounds currentThumb = ScrollBar.ThumbBounds(currentTrack, bar.Extent, bar.ViewportLength,
                    bar.Offset, ScrollBarOrientation.Vertical);
                successorStarted = coordinator.PointerPressed(currentThumb.X + currentThumb.Width / 2,
                    currentThumb.Y + currentThumb.Height / 2);
                Assert.That(successorStarted, Is.True);
                Assert.That(coordinator.HasInputOwner, Is.True);
                Assert.That(coordinator.HasMouseInteraction, Is.True);

                panel.Viewport.ScrollTo(0, 100);
                callbackQueuedOffset100 = true;
            }
            finally { inReleaseCallback = false; }
        });

        try
        {
            coordinator.Update(viewport);
            ScrollBar bar = panel.VerticalScrollBar;
            Assert.That(coordinator.TryGetDisplayPlacement(bar, out LogicalBounds track, out _), Is.True);
            Assert.That(bar.Extent, Is.EqualTo(350));
            Assert.That(bar.ViewportLength, Is.EqualTo(100));
            Assert.That(bar.Offset, Is.Zero);
            LogicalBounds thumb = ScrollBar.ThumbBounds(track, bar.Extent, bar.ViewportLength, bar.Offset,
                ScrollBarOrientation.Vertical);

            Assert.That(coordinator.PointerPressed(thumb.X + thumb.Width / 2, thumb.Y + thumb.Height / 2), Is.True);
            coordinator.PointerMoved(track.X + track.Width / 2, track.Bottom - 1);
            coordinator.PointerReleased(track.X + track.Width / 2, track.Bottom - 1);

            Assert.That(callbackObservedRetirement, Is.True);
            Assert.That(successorStarted, Is.True);
            Assert.That(callbackQueuedOffset100, Is.True);
            Assert.That(panel.Viewport.ScrollOffsetY, Is.EqualTo(250),
                "the callback's scroll request remains a candidate until the next ordinary layout");
            Assert.That(coordinator.HasInputOwner, Is.True);
            Assert.That(coordinator.HasMouseInteraction, Is.True);
            Assert.That(nativeReleases, Is.EqualTo(1));

            coordinator.Update(viewport);
            Assert.That(panel.Viewport.ScrollOffsetY, Is.EqualTo(100),
                "the next ordinary layout publishes the callback's requested offset");
            Assert.That(coordinator.TryGetDisplayPlacement(bar, out track, out _), Is.True);
            coordinator.PointerMoved(track.X + track.Width / 2, track.Bottom - 1);
            coordinator.PointerReleased(track.X + track.Width / 2, track.Bottom - 1);

            Assert.That(panel.Viewport.ScrollOffsetY, Is.EqualTo(250));
            Assert.That(coordinator.HasInputOwner, Is.False);
            Assert.That(coordinator.HasMouseInteraction, Is.False);
            Assert.That(nativeReleases, Is.EqualTo(2));
        }
        finally
        {
            coordinator.Dispose();
            root.Dispose();
        }
    }

    [Test]
    public void DisablingBarDuringThumbCaptureCancelsPendingPointerMovement()
    {
        using var fixture = new Harness();
        fixture.Panel.Viewport.ScrollTo(80);
        fixture.Coordinator.Update(ViewportBounds);
        LogicalBounds track = fixture.Track;
        LogicalBounds thumb = ScrollBar.ThumbBounds(track, 350, 100, 80, ScrollBarOrientation.Vertical);

        Assert.That(fixture.Coordinator.PointerPressed(thumb.X + thumb.Width / 2, thumb.Y + thumb.Height / 2), Is.True);
        fixture.Panel.VerticalScrollBar.IsEnabled = false;
        fixture.Coordinator.PointerMoved(track.X + track.Width / 2, track.Bottom - 1);
        fixture.Coordinator.PointerReleased(track.X + track.Width / 2, track.Bottom - 1);

        Assert.That(fixture.Panel.Viewport.ScrollOffsetY, Is.EqualTo(80));
        Assert.That(fixture.Coordinator.HasMouseInteraction, Is.False);
    }

    [Test]
    public void GubbQuietRailTracksHoverDisableAndAuthorOverride()
    {
        using var fixture = new Harness();
        fixture.Root.SetThemeStyleSheets([SuppliedThemes.GubbLight]);
        fixture.Coordinator.Update(ViewportBounds);
        ScrollBar bar = fixture.Panel.VerticalScrollBar;
        Assert.That(bar.TryGetEffectiveStyle(StyleProperties.ScrollBarThumbWidth, out EffectiveStyle<double?> idleWidth), Is.True);
        Assert.That(idleWidth.Value, Is.EqualTo(6));
        Assert.That(idleWidth.Source.Origin, Is.EqualTo(StyleOrigin.Framework));

        LogicalBounds track = fixture.Track;
        fixture.Coordinator.PointerMoved(track.X + track.Width / 2, track.Y + 4);
        fixture.Coordinator.Update(ViewportBounds);
        Assert.That(bar.TryGetEffectiveStyle(StyleProperties.ScrollBarThumbWidth, out EffectiveStyle<double?> hoverWidth), Is.True);
        Assert.That(hoverWidth.Value, Is.EqualTo(10));
        Assert.That(hoverWidth.Source.Origin, Is.EqualTo(StyleOrigin.Framework));
        Assert.That(bar.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> hoverColour), Is.True);
        Assert.That(hoverColour.Value, Is.EqualTo(new RgbaColor(80, 107, 141, 255)));

        LogicalBounds thumb = ScrollBar.ThumbBounds(track, 350, 100, fixture.Panel.Viewport.ScrollOffsetY,
            ScrollBarOrientation.Vertical);
        Assert.That(fixture.Coordinator.PointerPressed(thumb.X + thumb.Width / 2, thumb.Y + thumb.Height / 2), Is.True);
        fixture.Coordinator.Update(ViewportBounds);
        Assert.That(bar.TryGetEffectiveStyle(StyleProperties.ScrollBarThumbWidth, out EffectiveStyle<double?> activeWidth), Is.True);
        Assert.That(activeWidth.Value, Is.EqualTo(10));
        Assert.That(activeWidth.Source.Origin, Is.EqualTo(StyleOrigin.Framework));
        Assert.That(bar.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> activeColour), Is.True);
        Assert.That(activeColour.Value, Is.EqualTo(new RgbaColor(56, 87, 121, 255)));
        fixture.Coordinator.PointerReleased(thumb.X + thumb.Width / 2, thumb.Y + thumb.Height / 2);

        bar.IsEnabled = false;
        fixture.Coordinator.Update(ViewportBounds);
        Assert.That(bar.TryGetEffectiveStyle(StyleProperties.ScrollBarThumbWidth, out EffectiveStyle<double?> disabledWidth), Is.True);
        Assert.That(disabledWidth.Value, Is.EqualTo(6));
        Assert.That(disabledWidth.Source.Origin, Is.EqualTo(StyleOrigin.Framework));
        Assert.That(bar.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> disabledColour), Is.True);
        Assert.That(disabledColour.Value, Is.EqualTo(new RgbaColor(183, 190, 200, 255)));

        fixture.Root.SetStyleSheets([new StyleSheet([new StyleRule(".gubb-scrollbar",
            new StyleDeclaration<double?>(StyleProperties.ScrollBarThumbWidth, StyleValue<double?>.From(4)))])]);
        fixture.Coordinator.Update(ViewportBounds);
        Assert.That(bar.TryGetEffectiveStyle(StyleProperties.ScrollBarThumbWidth, out EffectiveStyle<double?> authoredWidth), Is.True);
        Assert.That(authoredWidth.Value, Is.EqualTo(4));
        Assert.That(authoredWidth.Source.Origin, Is.EqualTo(StyleOrigin.Author));
    }

    [Test]
    public void BoundTreeViewScrollBarUsesItsViewportAndRefusesInputWithoutOverflow()
    {
        var root = new UiRoot();
        var tree = new TreeView();
        foreach (TreeNode node in Enumerable.Range(0, 32).Select(index => new TreeNode($"Tree row {index}")))
            tree.AddNode(node);
        var bar = new ScrollBar(tree.ScrollViewport);
        bar.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        bar.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(12));
        bar.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(240));
        root.AddChild(tree);
        root.AddChild(bar);
        using var coordinator = new ControlCoordinator(root, () => { }, measureText: MeasureText);
        var bounds = new LogicalBounds(0, 0, 220, 500);
        coordinator.Update(bounds);

        Assert.That(bar.Viewport, Is.SameAs(tree.ScrollViewport));
        Assert.That(root.TryGetLayoutBounds(tree.ScrollViewport, out LayoutBox treeViewport), Is.True);
        Assert.That(bar.Extent, Is.GreaterThan(treeViewport.ContentBox.Height));
        Assert.That(bar.HasScrollableRange, Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(bar, out LogicalBounds track, out _), Is.True);
        Assert.That(coordinator.HasInputOwner, Is.False);
        Assert.That(coordinator.HasMouseInteraction, Is.False);
        using (ControlFrame populated = coordinator.Capture())
        {
            Assert.That(populated.Controls.Any(control => ReferenceEquals(control.Origin, bar) &&
                control.Drawing is ScrollBarDrawing), Is.True);
            Assert.That(populated.DrawOrder.Any(control => ReferenceEquals(control.Origin, bar) &&
                control.Drawing is ScrollBarDrawing), Is.True);
        }

        LogicalBounds thumb = ScrollBar.ThumbBounds(track, bar.Extent, bar.ViewportLength, bar.Offset,
            ScrollBarOrientation.Vertical);
        Assert.That(coordinator.PointerPressed(thumb.X + thumb.Width / 2, thumb.Y + thumb.Height / 2), Is.True);
        coordinator.PointerMoved(track.X + track.Width / 2, track.Bottom - 1);
        coordinator.PointerReleased(track.X + track.Width / 2, track.Bottom - 1);
        Assert.That(bar.Offset, Is.GreaterThan(0));
        Assert.That(coordinator.HasInputOwner, Is.False);

        tree.ClearNodes();
        coordinator.Update(bounds);
        Assert.That(bar.HasScrollableRange, Is.False);
        Assert.That(bar.Offset, Is.Zero);
        using (ControlFrame empty = coordinator.Capture())
        {
            Assert.That(empty.Controls.Any(control => ReferenceEquals(control.Origin, bar)), Is.False);
            Assert.That(empty.DrawOrder.Any(control => ReferenceEquals(control.Origin, bar)), Is.False);
        }
        double settledOffset = bar.Offset;
        coordinator.PointerPressed(track.X + track.Width / 2, track.Bottom - 1);
        Assert.That(coordinator.HasInputOwner, Is.False);
        Assert.That(coordinator.HasMouseInteraction, Is.False);
        coordinator.PointerMoved(track.X + track.Width / 2, track.Y + track.Height / 2);
        coordinator.PointerReleased(track.X + track.Width / 2, track.Bottom - 1);
        Assert.That(bar.Offset, Is.EqualTo(settledOffset));
        Assert.That(coordinator.HasInputOwner, Is.False);
        Assert.That(coordinator.HasMouseInteraction, Is.False);
    }

    [Test]
    public void AuthoredEmAndRemGuttersReserveTheirOuterExtentsAcrossResizeAndStyleReset()
    {
        AssertStyledScrollPanelGutters(borderBox: false);
    }

    [Test]
    public void AuthoredBorderBoxGuttersReserveTheirDeclaredOuterExtentsAndResetToDefaults()
    {
        AssertStyledScrollPanelGutters(borderBox: true);
    }

    [Test]
    public void PercentageVerticalGutterAndHorizontalMarginReservePanelAndSiblingSpace()
    {
        using var root = new UiRoot();
        var panel = new ScrollPanel(100, horizontalScrollBar: true);
        panel.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(200));
        var content = panel.Content;
        content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var document = new UiElement();
        document.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        document.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(400));
        document.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(300));
        content.AddChild(document);
        panel.VerticalScrollBar.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(10));
        ScrollBar horizontalBar = panel.HorizontalScrollBar!;
        horizontalBar.LocalStyle.Set(LayoutProperties.MarginTop, 4);
        var sibling = new UiElement();
        sibling.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        sibling.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
        root.AddChild(panel);
        root.AddChild(sibling);

        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        var viewport = new LogicalBounds(0, 0, 200, 240);
        coordinator.Update(viewport);

        Assert.That(root.TryGetLayoutBounds(panel.VerticalScrollBar, out LayoutBox verticalBar), Is.True);
        Assert.That(root.TryGetLayoutBounds(horizontalBar, out LayoutBox horizontal), Is.True);
        Assert.That(root.TryGetLayoutBounds(panel.Viewport, out LayoutBox scrollViewport), Is.True);
        Assert.That(root.TryGetLayoutBounds(sibling, out LayoutBox next), Is.True);
        Assert.That(verticalBar.BorderBox.Width, Is.EqualTo(20).Within(0.001));
        Assert.That(horizontal.BorderBox.Height, Is.EqualTo(14).Within(0.001));
        Assert.That(horizontal.BorderBox.Y, Is.EqualTo(104).Within(0.001));
        Assert.That(next.BorderBox.Y, Is.EqualTo(118).Within(0.001),
            "The next sibling follows the 100-pixel viewport, 14-pixel bar and 4-pixel top margin.");
        Assert.That(panel.VerticalScrollBar.Extent, Is.EqualTo(300));
        Assert.That(horizontalBar.Extent, Is.EqualTo(400));
        Assert.That(horizontalBar.Extent - horizontalBar.ViewportLength, Is.EqualTo(220).Within(0.001));
        Assert.That(panel.VerticalScrollBar.Extent - panel.VerticalScrollBar.ViewportLength,
            Is.EqualTo(200).Within(0.001));
        Assert.That(scrollViewport.BorderBox.Width, Is.EqualTo(180).Within(0.001));

        panel.Viewport.ScrollTo(double.MaxValue, double.MaxValue);
        coordinator.Update(viewport);
        Assert.That(panel.Viewport.ScrollOffsetX,
            Is.EqualTo(horizontalBar.Extent - horizontalBar.ViewportLength).Within(0.001));
        Assert.That(panel.Viewport.ScrollOffsetY,
            Is.EqualTo(panel.VerticalScrollBar.Extent - panel.VerticalScrollBar.ViewportLength).Within(0.001));

        panel.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(240));
        panel.ViewportHeight = 120;
        coordinator.Update(new LogicalBounds(0, 0, 240, 240));
        Assert.That(horizontalBar.Extent - horizontalBar.ViewportLength, Is.EqualTo(184).Within(0.001));
        Assert.That(panel.VerticalScrollBar.Extent - panel.VerticalScrollBar.ViewportLength,
            Is.EqualTo(180).Within(0.001));
        Assert.That(panel.Viewport.ScrollOffsetX,
            Is.EqualTo(horizontalBar.Extent - horizontalBar.ViewportLength).Within(0.001));
        Assert.That(panel.Viewport.ScrollOffsetY,
            Is.EqualTo(panel.VerticalScrollBar.Extent - panel.VerticalScrollBar.ViewportLength).Within(0.001));
        Assert.That(coordinator.TryGetDisplayPlacement(document,
            out LogicalBounds displayedDocument, out LogicalBounds documentClip), Is.True);
        Assert.That(displayedDocument.Bottom, Is.EqualTo(documentClip.Bottom).Within(0.001),
            "At the clamped vertical end, the bottom of the document meets the visible scroll clip.");
        Assert.That(coordinator.TryGetDisplayPlacement(panel.VerticalScrollBar, out LogicalBounds resizedVerticalTrack, out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(horizontalBar, out LogicalBounds resizedHorizontalTrack, out _), Is.True);
        Assert.That(coordinator.TryGetActualElementHitPlacement(resizedVerticalTrack.X + resizedVerticalTrack.Width / 2,
            resizedVerticalTrack.Y + resizedVerticalTrack.Height / 2, out UiElement? verticalHit,
            out _, out _, out _, completedLayoutOnly: true), Is.True);
        Assert.That(verticalHit, Is.SameAs(panel.VerticalScrollBar));
        Assert.That(coordinator.TryGetActualElementHitPlacement(resizedHorizontalTrack.X + resizedHorizontalTrack.Width / 2,
            resizedHorizontalTrack.Y + resizedHorizontalTrack.Height / 2, out UiElement? horizontalHit,
            out _, out _, out _, completedLayoutOnly: true), Is.True);
        Assert.That(horizontalHit, Is.SameAs(horizontalBar));

        using var verticalOnlyRoot = new UiRoot();
        var verticalOnlyPanel = new ScrollPanel(100, horizontalScrollBar: false);
        verticalOnlyPanel.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(200));
        verticalOnlyPanel.VerticalScrollBar.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(10));
        var shortDocument = new UiElement { Tag = "div" };
        shortDocument.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        shortDocument.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(140));
        shortDocument.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(60));
        verticalOnlyPanel.Content.AddChild(shortDocument);
        verticalOnlyRoot.AddChild(verticalOnlyPanel);

        using var verticalOnlyCoordinator = new ControlCoordinator(verticalOnlyRoot,
            static () => { }, measureText: MeasureText);
        verticalOnlyCoordinator.Update(new LogicalBounds(0, 0, 200, 160));

        Assert.That(verticalOnlyPanel.HorizontalScrollBar, Is.Null);
        Assert.That(verticalOnlyRoot.TryGetLayoutBounds(verticalOnlyPanel.VerticalScrollBar,
            out LayoutBox shortBar), Is.True);
        Assert.That(verticalOnlyRoot.TryGetLayoutBounds(verticalOnlyPanel.Viewport,
            out LayoutBox shortViewport), Is.True);
        Assert.That(shortBar.BorderBox.Width, Is.EqualTo(20).Within(0.001));
        Assert.That(shortViewport.BorderBox.Width, Is.EqualTo(180).Within(0.001));
        Assert.That(verticalOnlyPanel.VerticalScrollBar.HasScrollableRange, Is.False,
            "A short document leaves the percentage gutter in place even when there is no scroll range.");

        verticalOnlyPanel.Viewport.ScrollTo(double.MaxValue, double.MaxValue);
        verticalOnlyCoordinator.Update(new LogicalBounds(0, 0, 200, 160));
        Assert.That(verticalOnlyPanel.Viewport.ScrollOffsetY, Is.Zero);
    }

    [Test]
    public void AllocatedTwoAxisScrollPanelReservesItsStyledGutterAndClipsAtItsAssignedHeight()
    {
        using var root = new UiRoot();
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
        panel.VerticalScrollBar.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(20));
        ScrollBar horizontalBar = panel.HorizontalScrollBar!;
        horizontalBar.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(18));
        horizontalBar.LocalStyle.Set(LayoutProperties.MarginTop, 4);

        var content = new UiElement { Tag = "div" };
        content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        content.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(400));
        content.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(300));
        panel.Content.AddChild(content);

        var sibling = new UiElement { Tag = "div" };
        sibling.LocalStyle.Set(LayoutProperties.FlexGrow, 0d);
        sibling.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        sibling.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(20));
        sibling.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
        parent.AddChild(panel);
        parent.AddChild(sibling);
        root.AddChild(parent);

        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        var bounds = new LogicalBounds(0, 0, 200, 300);
        coordinator.Update(bounds);

        Assert.That(root.TryGetLayoutBounds(panel, out LayoutBox panelBox), Is.True);
        Assert.That(root.TryGetLayoutBounds(panel.Viewport, out LayoutBox viewportBox), Is.True);
        Assert.That(root.TryGetLayoutBounds(panel.VerticalScrollBar, out LayoutBox verticalBox), Is.True);
        Assert.That(root.TryGetLayoutBounds(horizontalBar, out LayoutBox horizontalBox), Is.True);
        Assert.That(root.TryGetLayoutBounds(sibling, out LayoutBox siblingBox), Is.True);
        Assert.That(panelBox.BorderBox.Height, Is.EqualTo(130).Within(0.001));
        Assert.That(viewportBox.BorderBox.Height, Is.EqualTo(108).Within(0.001));
        Assert.That(verticalBox.BorderBox.Height, Is.EqualTo(108).Within(0.001));
        Assert.That(horizontalBox.BorderBox.Height, Is.EqualTo(18).Within(0.001));
        Assert.That(horizontalBox.BorderBox.Bottom, Is.EqualTo(panelBox.BorderBox.Bottom).Within(0.001));
        Assert.That(siblingBox.BorderBox.Y, Is.GreaterThanOrEqualTo(panelBox.BorderBox.Bottom));
        Assert.That(panel.VerticalScrollBar.Extent, Is.EqualTo(300));
        Assert.That(panel.VerticalScrollBar.ViewportLength, Is.EqualTo(108).Within(0.001));
        Assert.That(horizontalBar.Extent, Is.EqualTo(400));
        Assert.That(horizontalBar.ViewportLength, Is.EqualTo(180).Within(0.001));

        panel.Viewport.ScrollTo(double.MaxValue, double.MaxValue);
        coordinator.Update(bounds);
        Assert.That(panel.Viewport.ScrollOffsetX, Is.EqualTo(220).Within(0.001));
        Assert.That(panel.Viewport.ScrollOffsetY, Is.EqualTo(192).Within(0.001));

        parent.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(30));
        coordinator.Update(bounds);
        Assert.That(root.TryGetLayoutBounds(panel, out LayoutBox shortPanel), Is.True);
        Assert.That(shortPanel.BorderBox.Height, Is.EqualTo(10).Within(0.001));
        Assert.That(root.TryGetLayoutBounds(panel.Viewport, out LayoutBox shortViewport), Is.True);
        Assert.That(shortViewport.BorderBox.Height, Is.Zero);
        Assert.That(panel.VerticalScrollBar.ViewportLength, Is.Zero);
        Assert.That(panel.Viewport.ScrollOffsetX, Is.EqualTo(220).Within(0.001));
        Assert.That(panel.Viewport.ScrollOffsetY, Is.EqualTo(192).Within(0.001));
        Assert.That(coordinator.TryGetDisplayPlacement(horizontalBar,
            out LogicalBounds shortHorizontalDisplay, out LogicalBounds shortHorizontalClip), Is.True);
        Assert.That(shortHorizontalClip.Bottom, Is.LessThanOrEqualTo(shortPanel.BorderBox.Bottom));
        Assert.That(coordinator.TryGetActualElementHitPlacement(shortHorizontalDisplay.X + 1,
            shortPanel.BorderBox.Bottom + 2, out UiElement? overlapHit, out _, out _, out _,
            completedLayoutOnly: true), Is.True);
        Assert.That(overlapHit, Is.SameAs(sibling));

        panel.Viewport.ScrollTo(double.MaxValue, double.MaxValue);
        coordinator.Update(bounds);
        Assert.That(panel.Viewport.ScrollOffsetY, Is.EqualTo(300).Within(0.001));

        parent.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(150));
        coordinator.Update(bounds);
        Assert.That(root.TryGetLayoutBounds(panel.Viewport, out LayoutBox restoredViewport), Is.True);
        Assert.That(restoredViewport.BorderBox.Height, Is.EqualTo(108).Within(0.001));
        Assert.That(panel.Viewport.ScrollOffsetX, Is.EqualTo(220).Within(0.001));
        Assert.That(panel.Viewport.ScrollOffsetY, Is.EqualTo(192).Within(0.001));
    }

    [Test]
    public void AllocatedScrollPanelTracksSiblingHeightAndKeepsAnExplicitCurrentViewportFixed()
    {
        using var root = new UiRoot();
        var parent = new UiElement { Tag = "div" };
        parent.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        parent.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        parent.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(200));
        parent.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(240));

        var panel = new ScrollPanel();
        panel.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(200));
        panel.LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
        panel.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(0));
        panel.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        var document = new UiElement();
        document.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        document.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(400));
        panel.Content.AddChild(document);

        var sibling = new UiElement { Tag = "div" };
        sibling.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        sibling.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        sibling.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(100));
        parent.AddChild(panel);
        parent.AddChild(sibling);
        root.AddChild(parent);

        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        var hostBounds = new LogicalBounds(0, 0, 200, 240);
        coordinator.Update(hostBounds);

        Assert.That(root.TryGetLayoutBounds(panel, out LayoutBox initialPanel), Is.True);
        Assert.That(root.TryGetLayoutBounds(panel.Viewport, out LayoutBox initialViewport), Is.True);
        Assert.That(root.TryGetLayoutBounds(panel.VerticalScrollBar, out LayoutBox initialBar), Is.True);
        Assert.That(initialPanel.BorderBox.Height, Is.EqualTo(140).Within(0.001));
        Assert.That(initialViewport.BorderBox.Height, Is.EqualTo(initialPanel.ContentBox.Height).Within(0.001));
        Assert.That(initialBar.BorderBox.Height, Is.EqualTo(initialViewport.BorderBox.Height).Within(0.001));
        Assert.That(panel.VerticalScrollBar.ViewportLength, Is.EqualTo(initialViewport.BorderBox.Height).Within(0.001));

        panel.Viewport.ScrollTo(double.MaxValue);
        coordinator.Update(hostBounds);
        Assert.That(panel.Viewport.ScrollOffsetY, Is.EqualTo(260).Within(0.001));

        sibling.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(80));
        coordinator.Update(hostBounds);
        Assert.That(root.TryGetLayoutBounds(panel, out LayoutBox resizedPanel), Is.True);
        Assert.That(root.TryGetLayoutBounds(panel.Viewport, out LayoutBox resizedViewport), Is.True);
        Assert.That(root.TryGetLayoutBounds(panel.VerticalScrollBar, out LayoutBox resizedBar), Is.True);
        Assert.That(resizedPanel.BorderBox.Height, Is.EqualTo(160).Within(0.001));
        Assert.That(resizedViewport.BorderBox.Height, Is.EqualTo(resizedPanel.ContentBox.Height).Within(0.001));
        Assert.That(resizedBar.BorderBox.Height, Is.EqualTo(resizedViewport.BorderBox.Height).Within(0.001));
        Assert.That(panel.VerticalScrollBar.ViewportLength, Is.EqualTo(resizedViewport.BorderBox.Height).Within(0.001));
        Assert.That(panel.Viewport.MaximumScrollOffsetY, Is.EqualTo(240).Within(0.001));
        Assert.That(panel.Viewport.ScrollOffsetY, Is.EqualTo(panel.Viewport.MaximumScrollOffsetY).Within(0.001),
            "The growing viewport clamps the previous bottom offset to its new range.");
        Assert.That(coordinator.TryGetDisplayPlacement(document, out LogicalBounds documentBounds,
            out LogicalBounds documentClip), Is.True);
        Assert.That(documentBounds.Bottom, Is.EqualTo(documentClip.Bottom).Within(0.001));

        panel.ViewportHeight = panel.Viewport.ViewportHeight;
        sibling.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(60));
        coordinator.Update(hostBounds);
        Assert.That(root.TryGetLayoutBounds(panel, out LayoutBox fixedPanel), Is.True);
        Assert.That(root.TryGetLayoutBounds(panel.Viewport, out LayoutBox fixedViewport), Is.True);
        Assert.That(root.TryGetLayoutBounds(panel.VerticalScrollBar, out LayoutBox fixedBar), Is.True);
        Assert.That(fixedPanel.BorderBox.Height, Is.EqualTo(180).Within(0.001));
        Assert.That(fixedViewport.BorderBox.Height, Is.EqualTo(160).Within(0.001));
        Assert.That(fixedBar.BorderBox.Height, Is.EqualTo(fixedViewport.BorderBox.Height).Within(0.001));
        Assert.That(panel.VerticalScrollBar.ViewportLength, Is.EqualTo(fixedViewport.BorderBox.Height).Within(0.001));
    }

    private static void AssertStyledScrollPanelGutters(bool borderBox)
    {
        const double initialWidth = 200;
        const double initialViewportHeight = 100;
        using var root = new UiRoot();
        root.AddClass("scroll-panel-font-root");
        var panel = new ScrollPanel(initialViewportHeight, horizontalScrollBar: true);
        panel.AddClass("scroll-panel-gutter-sample");
        panel.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(initialWidth));
        var content = new UiElement { Tag = "div" };
        content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        content.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(400));
        content.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(350));
        panel.Content.AddChild(content);
        var sibling = new UiElement { Tag = "div" };
        sibling.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        sibling.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
        root.AddChild(panel);
        root.AddChild(sibling);

        StyleSheet authored = new(
        [
            new StyleRule(".scroll-panel-font-root",
                new StyleDeclaration<double>(StyleProperties.FontSize, StyleValue<double>.From(20))),
            new StyleRule(".scroll-panel-gutter-sample > .gubb-scrollbar",
                new StyleDeclaration<LayoutLength>(LayoutProperties.Width,
                    StyleValue<LayoutLength>.From(borderBox ? LayoutLength.Pixels(24) : LayoutLength.Rem(1))),
                new StyleDeclaration<LayoutLength>(LayoutProperties.BorderLeftWidth, StyleValue<LayoutLength>.From(LayoutLength.Pixels(1))),
                new StyleDeclaration<LayoutLength>(LayoutProperties.BorderRightWidth, StyleValue<LayoutLength>.From(LayoutLength.Pixels(1))),
                new StyleDeclaration<LayoutBorderStyle>(LayoutProperties.BorderLeftStyle, StyleValue<LayoutBorderStyle>.From(LayoutBorderStyle.Solid)),
                new StyleDeclaration<LayoutBorderStyle>(LayoutProperties.BorderRightStyle, StyleValue<LayoutBorderStyle>.From(LayoutBorderStyle.Solid)),
                new StyleDeclaration<double>(LayoutProperties.PaddingLeft, StyleValue<double>.From(2)),
                new StyleDeclaration<double>(LayoutProperties.PaddingRight, StyleValue<double>.From(2)),
                new StyleDeclaration<LayoutBoxSizing>(LayoutProperties.BoxSizing, StyleValue<LayoutBoxSizing>.From(
                    borderBox ? LayoutBoxSizing.BorderBox : LayoutBoxSizing.ContentBox))),
            new StyleRule(".scroll-panel-gutter-sample > div > .gubb-scrollbar",
                new StyleDeclaration<double>(StyleProperties.FontSize, StyleValue<double>.From(16)),
                new StyleDeclaration<LayoutLength>(LayoutProperties.Height,
                    StyleValue<LayoutLength>.From(borderBox ? LayoutLength.Pixels(32) : LayoutLength.Em(2))),
                new StyleDeclaration<LayoutLength>(LayoutProperties.BorderTopWidth, StyleValue<LayoutLength>.From(LayoutLength.Pixels(1))),
                new StyleDeclaration<LayoutLength>(LayoutProperties.BorderBottomWidth, StyleValue<LayoutLength>.From(LayoutLength.Pixels(1))),
                new StyleDeclaration<LayoutBorderStyle>(LayoutProperties.BorderTopStyle, StyleValue<LayoutBorderStyle>.From(LayoutBorderStyle.Solid)),
                new StyleDeclaration<LayoutBorderStyle>(LayoutProperties.BorderBottomStyle, StyleValue<LayoutBorderStyle>.From(LayoutBorderStyle.Solid)),
                new StyleDeclaration<double>(LayoutProperties.PaddingTop, StyleValue<double>.From(2)),
                new StyleDeclaration<double>(LayoutProperties.PaddingBottom, StyleValue<double>.From(2)),
                new StyleDeclaration<LayoutBoxSizing>(LayoutProperties.BoxSizing, StyleValue<LayoutBoxSizing>.From(
                    borderBox ? LayoutBoxSizing.BorderBox : LayoutBoxSizing.ContentBox)))
        ]);
        root.SetStyleSheets([authored]);

        using var coordinator = new ControlCoordinator(root, () => { }, measureText: MeasureText);
        var bounds = new LogicalBounds(0, 0, initialWidth, 500);
        coordinator.Update(bounds);

        void AssertLayout(double expectedWidth, double expectedViewportWidth, double expectedViewportHeight,
            double expectedPanelHeight, double expectedSiblingY, double expectedHorizontalGutter,
            double expectedVerticalGutter)
        {
            Assert.That(root.TryGetLayoutBounds(panel, out LayoutBox panelBox), Is.True);
            Assert.That(root.TryGetLayoutBounds(panel.Viewport, out LayoutBox viewportBox), Is.True);
            Assert.That(root.TryGetLayoutBounds(panel.HorizontalScrollBar!, out LayoutBox horizontalBarBox), Is.True);
            Assert.That(root.TryGetLayoutBounds(panel.VerticalScrollBar, out LayoutBox verticalBarBox), Is.True);
            Assert.That(root.TryGetLayoutBounds(sibling, out LayoutBox siblingBox), Is.True);
            Assert.That(panelBox.BorderBox.Width, Is.EqualTo(expectedWidth).Within(0.001));
            Assert.That(panelBox.BorderBox.Height, Is.EqualTo(expectedPanelHeight).Within(0.001));
            Assert.That(viewportBox.BorderBox.Width, Is.EqualTo(expectedViewportWidth).Within(0.001));
            Assert.That(viewportBox.BorderBox.Height, Is.EqualTo(expectedViewportHeight).Within(0.001));
            Assert.That(siblingBox.BorderBox.Y, Is.EqualTo(expectedSiblingY).Within(0.001));
            Assert.That(horizontalBarBox.BorderBox.Height, Is.EqualTo(expectedHorizontalGutter).Within(0.001));
            Assert.That(verticalBarBox.BorderBox.Width, Is.EqualTo(expectedVerticalGutter).Within(0.001));
            Assert.That(panel.HorizontalScrollBar!.HasScrollableRange, Is.True);
            Assert.That(panel.VerticalScrollBar.HasScrollableRange, Is.True);
        }

        double firstHorizontal = borderBox ? 32 : 38;
        double firstVertical = borderBox ? 24 : 26;
        double firstViewport = initialWidth - firstVertical;
        AssertLayout(initialWidth, firstViewport, initialViewportHeight,
            initialViewportHeight + firstHorizontal, initialViewportHeight + firstHorizontal,
            firstHorizontal, firstVertical);

        panel.Viewport.ScrollTo(double.MaxValue, double.MaxValue);
        coordinator.Update(bounds);
        Assert.That(panel.Viewport.ScrollOffsetX,
            Is.EqualTo(panel.HorizontalScrollBar!.Extent - panel.HorizontalScrollBar.ViewportLength).Within(0.001));
        Assert.That(panel.Viewport.ScrollOffsetY,
            Is.EqualTo(panel.VerticalScrollBar.Extent - panel.VerticalScrollBar.ViewportLength).Within(0.001));

        panel.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(240));
        panel.ViewportHeight = 120;
        coordinator.Update(new LogicalBounds(0, 0, 240, 500));
        if (borderBox)
        {
            AssertLayout(240, 216, 120, 152, 152, 32, 24);
        }
        else
        {
            AssertLayout(240, 214, 120, 158, 158, 38, 26);
        }

        root.SetStyleSheets([]);
        coordinator.Update(new LogicalBounds(0, 0, 240, 500));
        double defaultGutter = 14;
        AssertLayout(240, 226, 120, 134, 134, defaultGutter, defaultGutter);
        Assert.That(panel.HorizontalScrollBar!.HasScrollableRange, Is.True);
        Assert.That(panel.VerticalScrollBar.HasScrollableRange, Is.True);
    }
}
