using Gubb.Layout;
using Gubb.Styling;

namespace Gubb.Ui;

/// <summary>Single-column vertical scrolling for retained UI content, with offsets clamped to the available content range.</summary>
public class ScrollViewport : UiElement
{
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
    /// <summary>Moves the viewport by a distance in logical pixels, clamped to its content range.</summary>
    /// <param name="distance">The signed vertical distance to scroll.</param>
    public new void ScrollBy(double distance) => base.ScrollBy(distance);
    /// <summary>Sets the vertical scroll offset in logical pixels, clamped to its content range.</summary>
    /// <param name="offset">The requested vertical offset.</param>
    public new void ScrollTo(double offset) => base.ScrollTo(offset);
    internal double Extent => CommittedScrollExtent;
    internal double ViewportHeight => CommittedScrollViewportHeight;
}
