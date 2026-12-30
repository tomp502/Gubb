namespace Gubb.Controls;

/// <summary>An immutable snapshot of connected points in logical coordinate space.</summary>
/// <remarks>Adjacent repeated points are discarded. Other points, including reversals, retain their order.</remarks>
public sealed class Polyline
{
    private readonly LogicalPoint[] _points;
    private readonly int _count;

    /// <summary>Copies a sequence of points into an immutable polyline.</summary>
    /// <param name="points">Points in logical coordinates. The source can be changed after this constructor returns.</param>
    /// <exception cref="ArgumentOutOfRangeException">A point coordinate is not finite.</exception>
    public Polyline(ReadOnlySpan<LogicalPoint> points)
    {
        if (points.IsEmpty)
        {
            _points = Array.Empty<LogicalPoint>();
            return;
        }

        var snapshot = new LogicalPoint[points.Length];
        int count = 0;
        foreach (LogicalPoint point in points)
        {
            if (!double.IsFinite(point.X) || !double.IsFinite(point.Y))
                throw new ArgumentOutOfRangeException(nameof(points), "Polyline coordinates must be finite.");

            if (count > 0 && snapshot[count - 1] == point) continue;
            snapshot[count++] = point;
        }

        _points = snapshot;
        _count = count;
    }

    internal ReadOnlySpan<LogicalPoint> Points => _points.AsSpan(0, _count);
}
