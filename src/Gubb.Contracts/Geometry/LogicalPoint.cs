namespace Gubb.Controls;

/// <summary>A position in Gubb's logical, scale-independent coordinate space.</summary>
/// <param name="X">The horizontal coordinate in logical units.</param>
/// <param name="Y">The vertical coordinate in logical units.</param>
public readonly record struct LogicalPoint(double X, double Y);
