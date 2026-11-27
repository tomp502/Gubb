using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class ScrollBarCoordinatorTests
{
    private static readonly LogicalBounds ViewportBounds = new(0, 0, 160, 100);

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
}
