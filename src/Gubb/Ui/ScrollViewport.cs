namespace Gubb.Ui;

/// <summary>Single-column vertical scrolling for retained UI content, with offsets clamped to the available content range.</summary>
public sealed class ScrollViewport : UiElement
{
    public ScrollViewport() { }
    public double Offset => ScrollOffsetY;
    public new void ScrollBy(double distance) => base.ScrollBy(distance);
    public new void ScrollTo(double offset) => base.ScrollTo(offset);
    internal double Extent => CommittedScrollExtent;
    internal double ViewportHeight => CommittedScrollViewportHeight;
}
