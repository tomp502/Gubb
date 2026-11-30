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
        (text, _, _, _, _, _) => new TextContentMetrics(text.Length * 7, 7, 14);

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
            Panel.Content.Add(content);
            Root.Add(Panel);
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
        Assert.That(bar.TryGetEffective(StyleProperties.ScrollBarThumbWidth, out EffectiveStyle<double?> idleWidth), Is.True);
        Assert.That(idleWidth.Value, Is.EqualTo(6));
        Assert.That(idleWidth.Source.Origin, Is.EqualTo(StyleOrigin.Theme));

        LogicalBounds track = fixture.Track;
        fixture.Coordinator.PointerMoved(track.X + track.Width / 2, track.Y + 4);
        fixture.Coordinator.Update(ViewportBounds);
        Assert.That(bar.TryGetEffective(StyleProperties.ScrollBarThumbWidth, out EffectiveStyle<double?> hoverWidth), Is.True);
        Assert.That(hoverWidth.Value, Is.EqualTo(10));
        Assert.That(hoverWidth.Source.Origin, Is.EqualTo(StyleOrigin.Theme));
        Assert.That(bar.TryGetEffective(StyleProperties.Color, out EffectiveStyle<RgbColor> hoverColour), Is.True);
        Assert.That(hoverColour.Value, Is.EqualTo(new RgbColor(80, 107, 141)));

        LogicalBounds thumb = ScrollBar.ThumbBounds(track, 350, 100, fixture.Panel.Viewport.ScrollOffsetY,
            ScrollBarOrientation.Vertical);
        Assert.That(fixture.Coordinator.PointerPressed(thumb.X + thumb.Width / 2, thumb.Y + thumb.Height / 2), Is.True);
        fixture.Coordinator.Update(ViewportBounds);
        Assert.That(bar.TryGetEffective(StyleProperties.ScrollBarThumbWidth, out EffectiveStyle<double?> activeWidth), Is.True);
        Assert.That(activeWidth.Value, Is.EqualTo(10));
        Assert.That(bar.TryGetEffective(StyleProperties.Color, out EffectiveStyle<RgbColor> activeColour), Is.True);
        Assert.That(activeColour.Value, Is.EqualTo(new RgbColor(56, 87, 121)));
        fixture.Coordinator.PointerReleased(thumb.X + thumb.Width / 2, thumb.Y + thumb.Height / 2);

        bar.IsEnabled = false;
        fixture.Coordinator.Update(ViewportBounds);
        Assert.That(bar.TryGetEffective(StyleProperties.ScrollBarThumbWidth, out EffectiveStyle<double?> disabledWidth), Is.True);
        Assert.That(disabledWidth.Value, Is.EqualTo(6));
        Assert.That(bar.TryGetEffective(StyleProperties.Color, out EffectiveStyle<RgbColor> disabledColour), Is.True);
        Assert.That(disabledColour.Value, Is.EqualTo(new RgbColor(183, 190, 200)));

        fixture.Root.SetStyleSheets([new StyleSheet([new StyleRule(".gubb-scrollbar",
            new StyleDeclaration<double?>(StyleProperties.ScrollBarThumbWidth, StyleValue<double?>.From(4)))])]);
        fixture.Coordinator.Update(ViewportBounds);
        Assert.That(bar.TryGetEffective(StyleProperties.ScrollBarThumbWidth, out EffectiveStyle<double?> authoredWidth), Is.True);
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
        root.Add(tree);
        root.Add(bar);
        using var coordinator = new ControlCoordinator(root, () => { }, measureText: MeasureText);
        var bounds = new LogicalBounds(0, 0, 220, 500);
        coordinator.Update(bounds);

        Assert.That(bar.Viewport, Is.SameAs(tree.ScrollViewport));
        Assert.That(root.TryGetLayout(tree.ScrollViewport, out LayoutBox treeViewport), Is.True);
        Assert.That(bar.Extent, Is.GreaterThan(treeViewport.ContentBox.Height));
        Assert.That(bar.HasScrollableRange, Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(bar, out LogicalBounds track, out _), Is.True);
        Assert.That(coordinator.HasInputOwner, Is.False);
        Assert.That(coordinator.HasMouseInteraction, Is.False);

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
}
