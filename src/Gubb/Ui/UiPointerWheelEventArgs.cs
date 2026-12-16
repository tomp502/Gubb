namespace Gubb.Ui;

/// <summary>Units used by a pointer wheel event.</summary>
public enum PointerWheelDeltaUnit
{
    /// <summary>Counts wheel detents; each detent follows the platform's reported wheel step.</summary>
    Detents,
    /// <summary>Counts logical pixels of wheel movement.</summary>
    LogicalPixels
}

/// <summary>Wheel input offered to the public element under the pointer.</summary>
public sealed class UiPointerWheelEventArgs : EventArgs
{
    /// <summary>Creates a pointer-wheel event with coordinates, deltas and modifier state.</summary>
    /// <param name="x">The horizontal position relative to the element's content box.</param>
    /// <param name="y">The vertical position relative to the element's content box.</param>
    /// <param name="horizontalDelta">The horizontal delta; positive values move right.</param>
    /// <param name="verticalDelta">The vertical delta; positive values move down.</param>
    /// <param name="unit">The unit used by both deltas.</param>
    /// <param name="shift">Whether Shift was held.</param>
    /// <param name="control">Whether Control was held.</param>
    /// <param name="alt">Whether Alt was held.</param>
    /// <param name="super">Whether Super was held.</param>
    public UiPointerWheelEventArgs(double x, double y, double horizontalDelta, double verticalDelta,
        PointerWheelDeltaUnit unit, bool shift, bool control, bool alt, bool super)
    {
        X = x;
        Y = y;
        HorizontalDelta = horizontalDelta;
        VerticalDelta = verticalDelta;
        Unit = unit;
        Shift = shift;
        Control = control;
        Alt = alt;
        Super = super;
    }

    /// <summary>Horizontal position relative to the element's content box.</summary>
    public double X { get; }
    /// <summary>Vertical position relative to the element's content box.</summary>
    public double Y { get; }
    /// <summary>Positive values move the pointer wheel to the right.</summary>
    public double HorizontalDelta { get; }
    /// <summary>Positive values move the pointer wheel down.</summary>
    public double VerticalDelta { get; }
    /// <summary>Gets the unit used by the horizontal and vertical deltas.</summary>
    public PointerWheelDeltaUnit Unit { get; }
    /// <summary>Gets whether Shift was held when the event was created.</summary>
    public bool Shift { get; }
    /// <summary>Gets whether Control was held when the event was created.</summary>
    public bool Control { get; }
    /// <summary>Gets whether Alt was held when the event was created.</summary>
    public bool Alt { get; }
    /// <summary>Gets whether Super was held when the event was created.</summary>
    public bool Super { get; }

    /// <summary>Stops the framework's default editor and ancestor scrolling.</summary>
    public bool Handled { get; set; }
}
