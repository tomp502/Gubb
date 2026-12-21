using Gubb.Layout;
using Gubb.Styling;

namespace Gubb.Ui;

/// <summary>Describes one completed scroll viewport layout.</summary>
public readonly record struct ScrollViewportState
{
    /// <summary>Creates a completed viewport state.</summary>
    /// <param name="offsetX">The committed horizontal offset in logical pixels.</param>
    /// <param name="offsetY">The committed vertical offset in logical pixels.</param>
    /// <param name="viewportWidth">The visible width in logical pixels.</param>
    /// <param name="viewportHeight">The visible height in logical pixels.</param>
    /// <param name="maximumScrollOffsetX">The greatest horizontal offset in logical pixels.</param>
    /// <param name="maximumScrollOffsetY">The greatest vertical offset in logical pixels.</param>
    public ScrollViewportState(double offsetX, double offsetY, double viewportWidth, double viewportHeight,
        double maximumScrollOffsetX, double maximumScrollOffsetY) =>
        (OffsetX, OffsetY, ViewportWidth, ViewportHeight, MaximumScrollOffsetX, MaximumScrollOffsetY) =
        (offsetX, offsetY, viewportWidth, viewportHeight, maximumScrollOffsetX, maximumScrollOffsetY);

    /// <summary>Gets the committed horizontal offset in logical pixels.</summary>
    public double OffsetX { get; }
    /// <summary>Gets the committed vertical offset in logical pixels.</summary>
    public double OffsetY { get; }
    /// <summary>Gets the visible width in logical pixels.</summary>
    public double ViewportWidth { get; }
    /// <summary>Gets the visible height in logical pixels.</summary>
    public double ViewportHeight { get; }
    /// <summary>Gets the greatest horizontal offset in logical pixels.</summary>
    public double MaximumScrollOffsetX { get; }
    /// <summary>Gets the greatest vertical offset in logical pixels.</summary>
    public double MaximumScrollOffsetY { get; }
}

/// <summary>Provides the viewport state before and after a completed scroll layout.</summary>
/// <param name="previous">The state before layout was committed.</param>
/// <param name="current">The state after layout was committed.</param>
public sealed class ScrollViewportChangedEventArgs(ScrollViewportState previous, ScrollViewportState current) : EventArgs
{
    /// <summary>Gets the state before layout was committed.</summary>
    public ScrollViewportState Previous { get; } = previous;
    /// <summary>Gets the state after layout was committed.</summary>
    public ScrollViewportState Current { get; } = current;
}

/// <summary>Scrolling for retained UI content, with offsets clamped to the completed content ranges.</summary>
public class ScrollViewport : UiElement
{
    private EventHandler<ScrollViewportChangedEventArgs>? _scrollChanged;

    internal override string TestingControlKind => "ScrollViewport";
    internal override FrameworkStateDefaults GetFrameworkStateDefaults()
    {
        FrameworkStateDefaults defaults = base.GetFrameworkStateDefaults();
        var overflowY = new StyleDeclaration<OverflowMode>(LayoutProperties.OverflowY, StyleValue<OverflowMode>.From(OverflowMode.Auto));
        return defaults.First is null
            ? new FrameworkStateDefaults(overflowY)
            : new FrameworkStateDefaults(defaults.First, overflowY, defaults.Second);
    }

    /// <summary>Creates a vertical viewport with automatic overflow scrolling.</summary>
    public ScrollViewport() { }
    /// <summary>Gets the current vertical scroll offset in logical pixels.</summary>
    public double Offset => ScrollOffsetY;
    /// <summary>Gets the visible width from the most recently completed layout, in logical pixels.</summary>
    public double ViewportWidth { get { VerifyOwnerThread(); return CommittedScrollViewportWidth; } }
    /// <summary>Gets the visible height from the most recently completed layout, in logical pixels.</summary>
    public double ViewportHeight { get { VerifyOwnerThread(); return CommittedScrollViewportHeight; } }
    /// <summary>Gets the greatest horizontal scroll offset from the most recently completed layout, in logical pixels.</summary>
    public double MaximumScrollOffsetX { get { VerifyOwnerThread(); return Math.Max(0, CommittedScrollExtentX - CommittedScrollViewportWidth); } }
    /// <summary>Gets the greatest vertical scroll offset from the most recently completed layout, in logical pixels.</summary>
    public double MaximumScrollOffsetY { get { VerifyOwnerThread(); return Math.Max(0, CommittedScrollExtent - CommittedScrollViewportHeight); } }
    /// <summary>Occurs after a successful layout changes this viewport's committed state.</summary>
    /// <remarks>The event runs on the owning UI thread after layout publication and cleanup. The current state is committed; requests made by a handler are applied by a later layout. Equal states and failed layouts do not raise this event.</remarks>
    public event EventHandler<ScrollViewportChangedEventArgs>? ScrollChanged
    {
        add { VerifyOwnerThread(); _scrollChanged += value; }
        remove { VerifyOwnerThread(); _scrollChanged -= value; }
    }
    /// <summary>Moves the viewport by a distance in logical pixels, clamped to its content range.</summary>
    /// <param name="distance">The signed vertical distance to scroll.</param>
    public new void ScrollBy(double distance) => base.ScrollBy(distance);
    /// <summary>Sets the vertical scroll offset in logical pixels, clamped to its content range.</summary>
    /// <param name="offset">The requested vertical offset.</param>
    public new void ScrollTo(double offset) => base.ScrollTo(offset);
    internal double Extent => CommittedScrollExtent;
    internal bool HasScrollChangedHandlers => _scrollChanged is not null;
    internal ScrollViewportState CaptureCommittedState() => new(
        ScrollOffsetX, ScrollOffsetY, ViewportWidth, ViewportHeight, MaximumScrollOffsetX, MaximumScrollOffsetY);
    internal void RaiseScrollChanged(ScrollViewportChangedEventArgs args)
    {
        VerifyOwnerThread();
        if (IsDisposed || OwnerThreadId is null) return;
        _scrollChanged?.Invoke(this, args);
    }

    internal override void ReleaseOwnedResources() => _scrollChanged = null;
}
