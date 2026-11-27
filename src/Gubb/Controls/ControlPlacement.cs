namespace Gubb.Controls;

public readonly record struct ControlPlacement
{
    public ControlPlacement(Control control, LogicalBounds bounds)
        : this(control, bounds, bounds) { }

    internal ControlPlacement(Control control, LogicalBounds bounds, LogicalBounds clip)
    {
        ArgumentNullException.ThrowIfNull(control);
        Control = control;
        Bounds = bounds;
        Clip = clip;
    }

    public Control Control { get; }
    public LogicalBounds Bounds { get; }
    internal LogicalBounds Clip { get; }
}
