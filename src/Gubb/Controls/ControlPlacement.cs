namespace Gubb.Controls;

/// <summary>Associates a control with its logical layout bounds.</summary>
/// <remarks>The bounds describe a control's placement; they are not a native window rectangle or a snapshot of the control's state.</remarks>
public readonly record struct ControlPlacement
{
    /// <summary>Creates a placement whose bounds are also its visible clip bounds.</summary>
    /// <param name="control">The placed control.</param>
    /// <param name="bounds">The control's logical bounds.</param>
    /// <exception cref="ArgumentNullException"><paramref name="control"/> is <see langword="null"/>.</exception>
    public ControlPlacement(Control control, LogicalBounds bounds)
        : this(control, bounds, bounds) { }

    internal ControlPlacement(Control control, LogicalBounds bounds, LogicalBounds clip)
    {
        ArgumentNullException.ThrowIfNull(control);
        Control = control;
        Bounds = bounds;
        Clip = clip;
    }

    /// <summary>Gets the placed control.</summary>
    public Control Control { get; }

    /// <summary>Gets the control's logical layout bounds.</summary>
    public LogicalBounds Bounds { get; }
    internal LogicalBounds Clip { get; }
}
