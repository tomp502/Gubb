using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Styling;

namespace Gubb.Layout;

/// <summary>Resolves a percentage path once for its layout box and current display transform.</summary>
internal sealed class ShapeClip(ClipShape shape, LogicalBounds box)
{
    private ShapeContour? _contour;
    private DisplayTransform _transform;

    internal ShapeContour Project(DisplayTransform transform)
    {
        // A transform transition can move the box without another layout pass.
        if (_contour is not null && _transform == transform) return _contour;

        (double X, double Y) Point(double x, double y) =>
            transform.Map(box.X + x * box.Width, box.Y + y * box.Height);

        var points = new List<(double X, double Y)>();
        foreach (ClipSegment segment in shape.Segments)
        {
            var end = Point(segment.X, segment.Y);
            if (segment.X1 is double x1)
            {
                var first = Point(x1, segment.Y1!.Value);
                var second = Point(segment.X2!.Value, segment.Y2!.Value);
                AddCurve(points, first, second, end);
            }
            points.Add(end);
        }

        _contour = new ShapeContour(points.ToArray());
        _transform = transform;
        return _contour;
    }

    private static void AddCurve(List<(double X, double Y)> points, (double X, double Y) first,
        (double X, double Y) second, (double X, double Y) end)
    {
        var start = points[^1];
        // Linear interpolation error is bounded by max |B''| / (8 n²). Aim for 1/8 logical
        // pixel per axis, limiting the number of pieces even for very large transforms.
        static double Curvature(double a, double b, double c, double d) =>
            6 * Math.Max(Math.Abs(a - 2 * b + c), Math.Abs(b - 2 * c + d));

        double x = Curvature(start.X, first.X, second.X, end.X);
        double y = Curvature(start.Y, first.Y, second.Y, end.Y);
        int pieces = (int)Math.Min(64, Math.Ceiling(Math.Sqrt(Math.Max(x, y))));
        for (int i = 1; i < pieces; i++)
        {
            double t = (double)i / pieces;
            double u = 1 - t;
            double Evaluate(double a, double b, double c, double d) =>
                u * u * u * a + 3 * u * u * t * b + 3 * u * t * t * c + t * t * t * d;

            points.Add((Evaluate(start.X, first.X, second.X, end.X),
                Evaluate(start.Y, first.Y, second.Y, end.Y)));
        }
    }
}
