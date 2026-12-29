using Gubb.Controls;

namespace Gubb.Drawing;

/// <summary>A closed polygon shared by pointer tests and the drawing group's pixel coverage.</summary>
internal sealed class ShapeContour((double X, double Y)[] vertices)
{
    private CoverageCache? _lastCoverage;
    private MapCache? _lastMap;

    internal ShapeContour Map(double scaleX, double scaleY, double translateX, double translateY)
    {
        var transform = new DisplayTransform(scaleX, scaleY, translateX, translateY);
        if (transform.IsIdentity) return this;

        MapCache? cached = Volatile.Read(ref _lastMap);
        if (cached is not null && cached.Transform == transform)
            return cached.Contour;

        var mapped = new (double, double)[vertices.Length];
        for (int i = 0; i < vertices.Length; i++)
            mapped[i] = transform.Map(vertices[i].X, vertices[i].Y);
        var contour = new ShapeContour(mapped);
        Volatile.Write(ref _lastMap, new MapCache(transform, contour));
        return contour;
    }

    internal bool Contains(double x, double y)
    {
        int winding = 0;
        for (int i = 0; i < vertices.Length; i++)
        {
            if (TryCrossing(i, y, out var crossing) && crossing.X <= x)
                winding += crossing.Direction;
        }
        return winding != 0;
    }

    internal ReadOnlyMemory<byte> GetCoverageMask(int x, int y, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(width);
        ArgumentOutOfRangeException.ThrowIfNegative(height);
        if (width == 0 || height == 0) return ReadOnlyMemory<byte>.Empty;

        CoverageCache? cached = Volatile.Read(ref _lastCoverage);
        if (cached is not null && cached.X == x && cached.Y == y &&
            cached.Width == width && cached.Height == height)
            return cached.Coverage;

        var coverage = new byte[checked(width * height)];
        const int subRows = 8;
        const int fullCoverage = subRows * 256;
        var coverageDeltas = new int[width + 1];
        var crossings = new List<(double X, int Direction)>();
        for (int row = 0; row < height; row++)
        {
            Array.Clear(coverageDeltas);
            for (int sample = 0; sample < subRows; sample++)
            {
                double scanY = (double)y + row + (sample + 0.5) / subRows;
                crossings.Clear();
                for (int edge = 0; edge < vertices.Length; edge++)
                {
                    if (TryCrossing(edge, scanY, out var crossing))
                        crossings.Add(crossing);
                }

                crossings.Sort(static (left, right) => left.X.CompareTo(right.X));

                int winding = 0;
                double left = 0;
                foreach (var crossing in crossings)
                {
                    if (winding == 0) left = crossing.X;
                    winding += crossing.Direction;
                    if (winding != 0) continue;
                    AddEdge(coverageDeltas, left - x, 1);
                    AddEdge(coverageDeltas, crossing.X - x, -1);
                }
            }

            int rowOffset = row * width;
            int runningCoverage = 0;
            for (int column = 0; column < width; column++)
            {
                runningCoverage += coverageDeltas[column];
                coverage[rowOffset + column] = (byte)((runningCoverage * 255 + fullCoverage / 2) / fullCoverage);
            }
        }

        Volatile.Write(ref _lastCoverage, new CoverageCache(x, y, width, height, coverage));
        return coverage;
    }

    // A span adds coverage at its left edge and subtracts it at its right.
    // Split each change between two columns so the row sum includes partial pixels.
    private static void AddEdge(int[] deltas, double x, int direction)
    {
        if (x >= deltas.Length - 1) return;

        x = Math.Max(x, 0);
        int column = (int)x;
        int fraction = (int)Math.Round((x - column) * 256);
        deltas[column] += direction * (256 - fraction);
        deltas[column + 1] += direction * fraction;
    }

    private sealed record CoverageCache(int X, int Y, int Width, int Height, byte[] Coverage);
    private sealed record MapCache(DisplayTransform Transform, ShapeContour Contour);

    // Use half-open edges so a shared vertex contributes once, even along a horizontal edge.
    private bool TryCrossing(int index, double y, out (double X, int Direction) crossing)
    {
        var start = vertices[index == 0 ? vertices.Length - 1 : index - 1];
        var end = vertices[index];
        crossing = default;
        if ((start.Y > y) == (end.Y > y)) return false;

        double fraction = (y - start.Y) / (end.Y - start.Y);
        crossing = (start.X + fraction * (end.X - start.X), end.Y > start.Y ? 1 : -1);
        return true;
    }
}
