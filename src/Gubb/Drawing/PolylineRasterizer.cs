using System.Buffers;
using Gubb.Assets;
using Gubb.Controls;
using Gubb.Styling;

namespace Gubb.Drawing;

/// <summary>Rasterises a round-joined polyline into clipped RGBA tiles.</summary>
internal static class PolylineRasterizer
{
    private const int MinimumSubrowsPerPixel = 8;
    private const int MaximumSubrowsPerPixel = 512;
    private const double SubrowsPerStrokeWidth = 4;
    // Scratch uses bounded physical-pixel tiles; emitted images are cropped to touched pixels.
    private const int TileWidth = 256;
    private const int BandHeight = 64;
    private const int TilePixelCount = TileWidth * BandHeight;
    private const int MaximumDashedSegmentsPerDraw = 1_000_000;

    internal static void Draw(Polyline line, double originX, double originY, double scale, double width,
        RgbaColor colour, LogicalBounds pixelClip, Action<DecodedRasterImage, int, int> draw,
        DrawingTransform? transform = null, double dashLength = 0, double gapLength = 0)
    {
        PixelRectangle clip = PixelRectangle.FromBounds(pixelClip);
        if (clip.Width == 0 || clip.Height == 0 || colour.A == 0 || line.Points.Length < 2)
            return;

        double physicalWidth = width * scale;
        double radius = physicalWidth / 2;
        if (!double.IsFinite(radius) || radius <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), "The scaled stroke radius must remain finite and positive.");
        // Keep several samples across subpixel strokes so their horizontal and vertical coverage survives.
        StrokeShape strokeShape = StrokeShape.Create(transform, radius);
        double minimumStrokeWidth = physicalWidth * strokeShape.MinimumScale;
        int subrowsPerPixel = (int)Math.Clamp(Math.Ceiling(SubrowsPerStrokeWidth / minimumStrokeWidth),
            MinimumSubrowsPerPixel, MaximumSubrowsPerPixel);

        bool dashed = dashLength > 0 && gapLength > 0;
        List<StrokeJoin>? joins = null;
        List<StrokeSegment> segments;
        if (dashed)
        {
            joins = [];
            segments = CreateDashedSegments(line.Points, originX, originY, scale, radius, subrowsPerPixel, clip,
                transform, strokeShape, dashLength, gapLength, joins);
        }
        else
        {
            segments = CreateSegments(line.Points, originX, originY, scale, radius, subrowsPerPixel, clip,
                transform, strokeShape);
        }

        if (segments.Count == 0 && joins is not { Count: > 0 })
            return;

        segments.Sort(static (left, right) => left.FirstSubrow.CompareTo(right.FirstSubrow));
        joins?.Sort(static (left, right) => left.FirstSubrow.CompareTo(right.FirstSubrow));

        var active = new List<StrokeSegment>();
        List<StrokeJoin>? activeJoins = joins is null ? null : [];
        var intervals = new List<Interval>();
        var tiles = new Dictionary<long, TileCoverage>();
        int segmentIndex = 0;
        int joinIndex = 0;
        long subrow = segments.Count == 0 ? joins![0].FirstSubrow : joins is null || joins.Count == 0
            ? segments[0].FirstSubrow : Math.Min(segments[0].FirstSubrow, joins[0].FirstSubrow);
        long bandStartY = GetBandStart(clip.Top, subrow, subrowsPerPixel);

        try
        {
            while (segmentIndex < segments.Count || joinIndex < (joins?.Count ?? 0) ||
                active.Count > 0 || activeJoins is { Count: > 0 })
            {
                long currentBandStart = GetBandStart(clip.Top, subrow, subrowsPerPixel);
                if (currentBandStart != bandStartY)
                {
                    EmitTiles(tiles, bandStartY, clip, colour, draw);
                    bandStartY = currentBandStart;
                }

                while (segmentIndex < segments.Count && segments[segmentIndex].FirstSubrow <= subrow)
                    active.Add(segments[segmentIndex++]);
                if (joins is not null && activeJoins is not null)
                    while (joinIndex < joins.Count && joins[joinIndex].FirstSubrow <= subrow)
                        activeJoins.Add(joins[joinIndex++]);

                for (int index = active.Count - 1; index >= 0; index--)
                {
                    if (active[index].EndSubrow <= subrow)
                    {
                        active[index] = active[^1];
                        active.RemoveAt(active.Count - 1);
                    }
                }
                if (activeJoins is not null)
                {
                    for (int index = activeJoins.Count - 1; index >= 0; index--)
                    {
                        if (activeJoins[index].EndSubrow <= subrow)
                        {
                            activeJoins[index] = activeJoins[^1];
                            activeJoins.RemoveAt(activeJoins.Count - 1);
                        }
                    }
                }

                if (active.Count == 0 && activeJoins is not { Count: > 0 })
                {
                    if (segmentIndex >= segments.Count && joinIndex >= (joins?.Count ?? 0)) break;
                    long nextSegment = segmentIndex < segments.Count ? segments[segmentIndex].FirstSubrow : long.MaxValue;
                    long nextJoin = joins is not null && joinIndex < joins.Count
                        ? joins[joinIndex].FirstSubrow
                        : long.MaxValue;
                    subrow = Math.Min(nextSegment, nextJoin);
                    continue;
                }

                double y = clip.Top + (subrow + 0.5) / subrowsPerPixel;
                intervals.Clear();
                foreach (StrokeSegment segment in active)
                    AddCapsuleInterval(segment, y, strokeShape, intervals);
                if (activeJoins is not null)
                    foreach (StrokeJoin join in activeJoins)
                        AddJoinInterval(join, y, strokeShape, intervals);

                if (intervals.Count > 0)
                {
                    intervals.Sort(static (left, right) =>
                    {
                        int byLeft = left.Left.CompareTo(right.Left);
                        return byLeft != 0 ? byLeft : left.Right.CompareTo(right.Right);
                    });
                    // Merge before blending so a bend never darkens itself.
                    AccumulateMergedIntervals(intervals, subrow, subrowsPerPixel, bandStartY, clip, tiles);
                }

                subrow++;
            }

            EmitTiles(tiles, bandStartY, clip, colour, draw);
        }
        finally
        {
            ReturnTileBuffers(tiles);
        }
    }

    internal static void Fill(IReadOnlyList<Polyline> contours, double originX, double originY, double scale,
        RgbaColor colour, LogicalBounds pixelClip, Action<DecodedRasterImage, int, int> draw,
        DrawingTransform? transform = null)
    {
        PixelRectangle clip = PixelRectangle.FromBounds(pixelClip);
        if (clip.Width == 0 || clip.Height == 0 || colour.A == 0 || contours.Count == 0)
            return;

        List<FillEdge> edges = CreateFillEdges(contours, originX, originY, scale, clip, transform);
        if (edges.Count == 0)
            return;

        edges.Sort(static (left, right) => left.FirstSubrow.CompareTo(right.FirstSubrow));
        var active = new List<FillEdge>();
        var crossings = new List<Crossing>();
        var intervals = new List<Interval>();
        var tiles = new Dictionary<long, TileCoverage>();
        int edgeIndex = 0;
        long subrow = edges[0].FirstSubrow;
        long bandStartY = GetBandStart(clip.Top, subrow, MinimumSubrowsPerPixel);

        try
        {
            while (edgeIndex < edges.Count || active.Count > 0)
            {
                long currentBandStart = GetBandStart(clip.Top, subrow, MinimumSubrowsPerPixel);
                if (currentBandStart != bandStartY)
                {
                    EmitTiles(tiles, bandStartY, clip, colour, draw);
                    bandStartY = currentBandStart;
                }

                while (edgeIndex < edges.Count && edges[edgeIndex].FirstSubrow <= subrow)
                    active.Add(edges[edgeIndex++]);

                for (int index = active.Count - 1; index >= 0; index--)
                {
                    if (active[index].EndSubrow <= subrow)
                    {
                        active[index] = active[^1];
                        active.RemoveAt(active.Count - 1);
                    }
                }

                if (active.Count == 0)
                {
                    if (edgeIndex >= edges.Count)
                        break;
                    subrow = edges[edgeIndex].FirstSubrow;
                    continue;
                }

                double y = clip.Top + (subrow + 0.5) / MinimumSubrowsPerPixel;
                crossings.Clear();
                foreach (FillEdge edge in active)
                    AddCrossing(edge, y, crossings);

                intervals.Clear();
                AddWindingIntervals(crossings, intervals);
                if (intervals.Count > 0)
                    AccumulateMergedIntervals(intervals, subrow, MinimumSubrowsPerPixel, bandStartY, clip, tiles);

                subrow++;
            }

            EmitTiles(tiles, bandStartY, clip, colour, draw);
        }
        finally
        {
            ReturnTileBuffers(tiles);
        }
    }

    private static List<StrokeSegment> CreateSegments(ReadOnlySpan<LogicalPoint> points, double originX,
        double originY, double scale, double radius, int subrowsPerPixel, PixelRectangle clip,
        DrawingTransform? transform, StrokeShape strokeShape)
    {
        var result = new List<StrokeSegment>(points.Length - 1);
        LogicalPoint previousLocal = points[0];
        LogicalPoint previous = Transform(previousLocal, originX, originY, scale, transform);

        for (int index = 1; index < points.Length; index++)
        {
            LogicalPoint currentLocal = points[index];
            LogicalPoint current = Transform(currentLocal, originX, originY, scale, transform);
            AddSegment(result, previousLocal, currentLocal, previous, current, radius, subrowsPerPixel,
                clip, strokeShape, true, true);
            previousLocal = currentLocal;
            previous = current;
        }

        return result;
    }

    private static List<StrokeSegment> CreateDashedSegments(ReadOnlySpan<LogicalPoint> points, double originX,
        double originY, double scale, double radius, int subrowsPerPixel, PixelRectangle clip,
        DrawingTransform? transform, StrokeShape strokeShape, double dashLength, double gapLength,
        List<StrokeJoin> joins)
    {
        var result = new List<StrokeSegment>();
        double patternLength = dashLength + gapLength;
        if (!double.IsFinite(patternLength))
            throw new ArgumentOutOfRangeException(nameof(dashLength), "The dash pattern length must remain finite.");

        double expansionX = Math.Sqrt(strokeShape.EllipseXX);
        double expansionY = Math.Sqrt(strokeShape.EllipseYY);
        double clipLeft = clip.Left - expansionX;
        double clipTop = clip.Top - expansionY;
        double clipRight = clip.Right + expansionX;
        double clipBottom = clip.Bottom + expansionY;
        if (!double.IsFinite(clipLeft) || !double.IsFinite(clipTop) ||
            !double.IsFinite(clipRight) || !double.IsFinite(clipBottom))
            throw new ArgumentOutOfRangeException(nameof(clip), "Expanded dash clipping bounds must remain finite.");
        int generatedPieces = 0;
        double distanceBeforeSegment = 0;

        for (int index = 1; index < points.Length; index++)
        {
            LogicalPoint localStart = points[index - 1];
            LogicalPoint localEnd = points[index];
            double localLength = double.Hypot(localEnd.X - localStart.X, localEnd.Y - localStart.Y);
            if (!double.IsFinite(localLength))
                throw new ArgumentOutOfRangeException(nameof(points), "Polyline segment arithmetic must remain finite.");
            if (localLength == 0)
                continue;

            LogicalPoint physicalStart = Transform(localStart, originX, originY, scale, transform);
            LogicalPoint physicalEnd = Transform(localEnd, originX, originY, scale, transform);
            if (TryClipLine(physicalStart, physicalEnd, clipLeft, clipTop, clipRight, clipBottom,
                    out double visibleStart, out double visibleEnd))
            {
                double position = localLength * visibleStart;
                double visibleLimit = localLength * visibleEnd;
                double phase = AddModulo(distanceBeforeSegment % patternLength, position % patternLength, patternLength);
                bool dashIsPainted = phase < dashLength;
                double remainingPatternLength = dashIsPainted ? dashLength - phase : patternLength - phase;
                double fullIntervalLength = dashIsPainted ? dashLength : gapLength;
                // A clipped approach can leave a sub-ULP remainder already exhausted at this distance.
                if (remainingPatternLength < fullIntervalLength && position + remainingPatternLength <= position)
                {
                    dashIsPainted = !dashIsPainted;
                    remainingPatternLength = dashIsPainted ? dashLength : gapLength;
                }

                while (position < visibleLimit)
                {
                    double distanceToVisibleEnd = visibleLimit - position;
                    bool patternBoundaryReached = remainingPatternLength <= distanceToVisibleEnd;
                    double distanceToAdvance = Math.Min(remainingPatternLength, distanceToVisibleEnd);
                    double nextPosition = position + distanceToAdvance;
                    if (nextPosition <= position)
                        throw new InvalidOperationException("The dash pattern cannot advance at this distance.");

                    if (dashIsPainted)
                    {
                        if (generatedPieces++ >= MaximumDashedSegmentsPerDraw)
                            throw new InvalidOperationException("The dash pattern creates too many visible stroke pieces to rasterise safely.");

                        double startT = position / localLength;
                        double endT = nextPosition / localLength;
                        LogicalPoint dashStart = Interpolate(localStart, localEnd, startT);
                        LogicalPoint dashEnd = Interpolate(localStart, localEnd, endT);
                        JoinSector? startJoin = index > 1 && visibleStart == 0 && position == 0 && phase > 0
                            ? CreateJoinSector(points[index - 2], localStart, localEnd,
                                originX, originY, scale, transform)
                            : null;
                        if (startJoin is { } join)
                        {
                            if (generatedPieces++ >= MaximumDashedSegmentsPerDraw)
                                throw new InvalidOperationException("The dash pattern creates too many visible stroke pieces to rasterise safely.");
                            AddJoin(joins, join, subrowsPerPixel, clip, strokeShape);
                        }
                        AddSegment(result, dashStart, dashEnd,
                            Transform(dashStart, originX, originY, scale, transform),
                            Transform(dashEnd, originX, originY, scale, transform), radius, subrowsPerPixel,
                            clip, strokeShape, false, false);
                    }

                    position = nextPosition;
                    if (patternBoundaryReached)
                    {
                        dashIsPainted = !dashIsPainted;
                        remainingPatternLength = dashIsPainted ? dashLength : gapLength;
                    }
                    else
                    {
                        remainingPatternLength -= distanceToAdvance;
                    }
                }
            }

            distanceBeforeSegment += localLength;
            if (!double.IsFinite(distanceBeforeSegment))
                throw new ArgumentOutOfRangeException(nameof(points), "Polyline length must remain finite.");
        }

        return result;
    }

    private static JoinSector? CreateJoinSector(LogicalPoint previous, LogicalPoint vertex, LogicalPoint next,
        double originX, double originY, double scale, DrawingTransform? transform)
    {
        double incomingX = vertex.X - previous.X;
        double incomingY = vertex.Y - previous.Y;
        double outgoingX = next.X - vertex.X;
        double outgoingY = next.Y - vertex.Y;
        double incomingLength = double.Hypot(incomingX, incomingY);
        double outgoingLength = double.Hypot(outgoingX, outgoingY);
        if (incomingLength == 0 || outgoingLength == 0)
            return null;

        double incomingUnitX = incomingX / incomingLength;
        double incomingUnitY = incomingY / incomingLength;
        double outgoingUnitX = outgoingX / outgoingLength;
        double outgoingUnitY = outgoingY / outgoingLength;
        double cross = incomingUnitX * outgoingUnitY - incomingUnitY * outgoingUnitX;
        double dot = incomingUnitX * outgoingUnitX + incomingUnitY * outgoingUnitY;
        if (cross == 0 && dot > 0)
            return null;
        DrawingTransform inverse = DrawingTransform.Identity;
        if (transform is { } mapping && !mapping.TryInverse(out inverse))
            throw new ArgumentOutOfRangeException(nameof(transform), "The join mapping must be invertible.");

        double incomingHalfPlaneX = incomingUnitX * inverse.M11 + incomingUnitY * inverse.M12;
        double incomingHalfPlaneY = incomingUnitX * inverse.M21 + incomingUnitY * inverse.M22;
        double outgoingHalfPlaneX = -(outgoingUnitX * inverse.M11 + outgoingUnitY * inverse.M12);
        double outgoingHalfPlaneY = -(outgoingUnitX * inverse.M21 + outgoingUnitY * inverse.M22);
        if (!double.IsFinite(incomingHalfPlaneX) || !double.IsFinite(incomingHalfPlaneY) ||
            !double.IsFinite(outgoingHalfPlaneX) || !double.IsFinite(outgoingHalfPlaneY))
            throw new ArgumentOutOfRangeException(nameof(transform), "The join sector must remain finite.");

        return new JoinSector(Transform(vertex, originX, originY, scale, transform),
            incomingHalfPlaneX, incomingHalfPlaneY, outgoingHalfPlaneX, outgoingHalfPlaneY);
    }

    private static double AddModulo(double left, double right, double modulus) =>
        left >= modulus - right ? left - (modulus - right) : left + right;

    private static LogicalPoint Interpolate(LogicalPoint start, LogicalPoint end, double amount) =>
        new(start.X + (end.X - start.X) * amount, start.Y + (end.Y - start.Y) * amount);

    private static bool TryClipLine(LogicalPoint start, LogicalPoint end, double left, double top,
        double right, double bottom, out double first, out double last)
    {
        first = 0;
        last = 1;
        double dx = end.X - start.X;
        double dy = end.Y - start.Y;
        if (!double.IsFinite(dx) || !double.IsFinite(dy))
            throw new ArgumentOutOfRangeException(nameof(end), "Clipped stroke arithmetic must remain finite.");
        return Clip(-dx, start.X - left, ref first, ref last) &&
            Clip(dx, right - start.X, ref first, ref last) &&
            Clip(-dy, start.Y - top, ref first, ref last) &&
            Clip(dy, bottom - start.Y, ref first, ref last);
    }

    private static bool Clip(double p, double q, ref double first, ref double last)
    {
        if (p == 0)
            return q >= 0;

        double amount = q / p;
        if (p < 0)
        {
            if (amount > last)
                return false;
            first = Math.Max(first, amount);
        }
        else
        {
            if (amount < first)
                return false;
            last = Math.Min(last, amount);
        }

        return first <= last;
    }

    private static LogicalPoint Transform(LogicalPoint point, double originX, double originY, double scale,
        DrawingTransform? transform)
    {
        LogicalPoint transformed = transform?.Map(point) ?? point;
        double x = (transformed.X + originX) * scale;
        double y = (transformed.Y + originY) * scale;
        if (!double.IsFinite(x) || !double.IsFinite(y))
            throw new ArgumentOutOfRangeException(nameof(point), "Polyline coordinates must remain finite after translation and scaling.");
        return new LogicalPoint(x, y);
    }

    private static void AddSegment(List<StrokeSegment> segments, LogicalPoint startLocal, LogicalPoint endLocal,
        LogicalPoint start, LogicalPoint end, double radius, int subrowsPerPixel, PixelRectangle clip,
        StrokeShape strokeShape, bool roundStartCap, bool roundEndCap)
    {
        double dx = endLocal.X - startLocal.X;
        double dy = endLocal.Y - startLocal.Y;
        double length = double.Hypot(dx, dy);
        if (!double.IsFinite(length))
            throw new ArgumentOutOfRangeException(nameof(end), "Polyline segment arithmetic must remain finite.");

        double localNormalX = length > 0 ? -dy / length * radius : 0;
        double localNormalY = length > 0 ? dx / length * radius : 0;
        double normalX = strokeShape.MapVectorX(localNormalX, localNormalY);
        double normalY = strokeShape.MapVectorY(localNormalX, localNormalY);
        double xRadius = Math.Sqrt(strokeShape.EllipseXX);
        double yRadius = Math.Sqrt(strokeShape.EllipseYY);
        double left = Math.Min(start.X, end.X) - xRadius;
        double top = Math.Min(start.Y, end.Y) - yRadius;
        double right = Math.Max(start.X, end.X) + xRadius;
        double bottom = Math.Max(start.Y, end.Y) + yRadius;
        if (!double.IsFinite(left) || !double.IsFinite(top) || !double.IsFinite(right) || !double.IsFinite(bottom))
            throw new ArgumentOutOfRangeException(nameof(radius), "Stroke bounds must remain finite.");
        if (right <= clip.Left || left >= clip.Right || bottom <= clip.Top || top >= clip.Bottom)
            return;

        long firstSubrow = Math.Max(0,
            (long)Math.Ceiling((Math.Max(top, clip.Top) - clip.Top) * subrowsPerPixel - 0.5));
        long endSubrow = Math.Min(clip.Height * subrowsPerPixel,
            (long)Math.Ceiling((Math.Min(bottom, clip.Bottom) - clip.Top) * subrowsPerPixel - 0.5));
        if (firstSubrow < endSubrow)
            segments.Add(new StrokeSegment(start, end, normalX, normalY, roundStartCap, roundEndCap,
                firstSubrow, endSubrow,
                Math.Max(left, clip.Left), Math.Min(right, clip.Right)));
    }

    private static void AddJoin(List<StrokeJoin> joins, JoinSector join,
        int subrowsPerPixel, PixelRectangle clip, StrokeShape strokeShape)
    {
        double xRadius = Math.Sqrt(strokeShape.EllipseXX);
        double yRadius = Math.Sqrt(strokeShape.EllipseYY);
        double left = join.Centre.X - xRadius;
        double top = join.Centre.Y - yRadius;
        double right = join.Centre.X + xRadius;
        double bottom = join.Centre.Y + yRadius;
        if (!double.IsFinite(left) || !double.IsFinite(top) ||
            !double.IsFinite(right) || !double.IsFinite(bottom))
            throw new ArgumentOutOfRangeException(nameof(join), "Join bounds must remain finite.");
        if (right <= clip.Left || left >= clip.Right || bottom <= clip.Top || top >= clip.Bottom)
            return;

        long firstSubrow = Math.Max(0,
            (long)Math.Ceiling((Math.Max(top, clip.Top) - clip.Top) * subrowsPerPixel - 0.5));
        long endSubrow = Math.Min(clip.Height * subrowsPerPixel,
            (long)Math.Ceiling((Math.Min(bottom, clip.Bottom) - clip.Top) * subrowsPerPixel - 0.5));
        if (firstSubrow < endSubrow)
            joins.Add(new StrokeJoin(join, firstSubrow, endSubrow,
                Math.Max(left, clip.Left), Math.Min(right, clip.Right)));
    }

    private static void AddCapsuleInterval(StrokeSegment segment, double y, StrokeShape strokeShape,
        List<Interval> intervals)
    {
        LogicalPoint aPlus = new(segment.Start.X + segment.NormalX, segment.Start.Y + segment.NormalY);
        LogicalPoint bPlus = new(segment.End.X + segment.NormalX, segment.End.Y + segment.NormalY);
        LogicalPoint bMinus = new(segment.End.X - segment.NormalX, segment.End.Y - segment.NormalY);
        LogicalPoint aMinus = new(segment.Start.X - segment.NormalX, segment.Start.Y - segment.NormalY);

        double left = double.PositiveInfinity;
        double right = double.NegativeInfinity;
        AddEdgeIntersection(aPlus, bPlus, y, ref left, ref right);
        AddEdgeIntersection(bPlus, bMinus, y, ref left, ref right);
        AddEdgeIntersection(bMinus, aMinus, y, ref left, ref right);
        AddEdgeIntersection(aMinus, aPlus, y, ref left, ref right);
        if (segment.RoundStartCap)
            AddCircleExtents(segment.Start, null, strokeShape, y, ref left, ref right);
        if (segment.RoundEndCap)
            AddCircleExtents(segment.End, null, strokeShape, y, ref left, ref right);

        left = Math.Max(left, segment.ClipLeft);
        right = Math.Min(right, segment.ClipRight);
        if (left < right)
            intervals.Add(new Interval(left, right));
    }

    private static void AddJoinInterval(StrokeJoin join, double y, StrokeShape strokeShape,
        List<Interval> intervals)
    {
        double left = double.PositiveInfinity;
        double right = double.NegativeInfinity;
        if (!AddCircleExtents(join.Sector.Centre, join.Sector, strokeShape, y, ref left, ref right))
            return;
        left = Math.Max(left, join.ClipLeft);
        right = Math.Min(right, join.ClipRight);
        if (left < right)
            intervals.Add(new Interval(left, right));
    }

    private static void AddEdgeIntersection(LogicalPoint a, LogicalPoint b, double y,
        ref double left, ref double right)
    {
        if (a.Y == b.Y || y < Math.Min(a.Y, b.Y) || y >= Math.Max(a.Y, b.Y))
            return;

        double edgeHeight = b.Y - a.Y;
        double edgeWidth = b.X - a.X;
        if (!double.IsFinite(edgeHeight) || !double.IsFinite(edgeWidth))
            throw new ArgumentOutOfRangeException(nameof(y), "Stroke edge arithmetic must remain finite.");

        double fraction = (y - a.Y) / edgeHeight;
        double x = a.X + edgeWidth * fraction;
        if (!double.IsFinite(x))
            throw new ArgumentOutOfRangeException(nameof(y), "Stroke edge arithmetic must remain finite.");
        left = Math.Min(left, x);
        right = Math.Max(right, x);
    }

    private static bool AddCircleExtents(LogicalPoint centre, JoinSector? join, StrokeShape strokeShape, double y,
        ref double left, ref double right)
    {
        double dy = y - centre.Y;
        if (strokeShape.EllipseYY == 0 || dy * dy > strokeShape.EllipseYY)
            return false;

        double centreOffset = strokeShape.EllipseXY / strokeShape.EllipseYY * dy;
        double conditionalVariance = Math.Max(0, strokeShape.EllipseDeterminant / strokeShape.EllipseYY);
        double halfWidth = Math.Sqrt(conditionalVariance * Math.Max(0, 1 - dy * dy / strokeShape.EllipseYY));
        left = Math.Min(left, centre.X + centreOffset - halfWidth);
        right = Math.Max(right, centre.X + centreOffset + halfWidth);
        if (join is not { } sector) return true;

        return ClipToJoinHalfPlane(centre.X, sector.IncomingX, sector.IncomingY, dy, ref left, ref right) &&
            ClipToJoinHalfPlane(centre.X, sector.OutgoingX, sector.OutgoingY, dy, ref left, ref right);
    }

    private static bool ClipToJoinHalfPlane(double centreX, double xFactor, double yFactor, double deltaY,
        ref double left, ref double right)
    {
        double yContribution = yFactor * deltaY;
        if (!double.IsFinite(yContribution))
            throw new ArgumentOutOfRangeException(nameof(deltaY), "Join clipping must remain finite.");
        if (xFactor == 0)
            return yContribution >= 0;

        double boundary = centreX - yContribution / xFactor;
        if (!double.IsFinite(boundary))
            throw new ArgumentOutOfRangeException(nameof(xFactor), "Join clipping must remain finite.");
        if (xFactor > 0) left = Math.Max(left, boundary);
        else right = Math.Min(right, boundary);
        return left < right;
    }

    private static void AccumulateMergedIntervals(List<Interval> intervals, long subrow, int subrowsPerPixel, long bandStartY,
        PixelRectangle clip, Dictionary<long, TileCoverage> tiles)
    {
        double left = intervals[0].Left;
        double right = intervals[0].Right;
        for (int index = 1; index <= intervals.Count; index++)
        {
            if (index < intervals.Count && intervals[index].Left <= right)
            {
                right = Math.Max(right, intervals[index].Right);
                continue;
            }

            AccumulateInterval(left, right, subrow, subrowsPerPixel, bandStartY, clip, tiles);
            if (index < intervals.Count)
            {
                left = intervals[index].Left;
                right = intervals[index].Right;
            }
        }
    }

    private static void AccumulateInterval(double left, double right, long subrow, int subrowsPerPixel, long bandStartY,
        PixelRectangle clip, Dictionary<long, TileCoverage> tiles)
    {
        if (left >= right)
            return;

        long firstPixel = Math.Max(clip.Left, (long)Math.Floor(left));
        long endPixel = Math.Min(clip.Right, (long)Math.Ceiling(right));
        long pixelY = clip.Top + subrow / subrowsPerPixel;
        int localY = checked((int)(pixelY - bandStartY));
        long pixelX = firstPixel;
        while (pixelX < endPixel)
        {
            long tileIndex = (pixelX - clip.Left) / TileWidth;
            long tileLeft = clip.Left + tileIndex * TileWidth;
            long runEnd = Math.Min(endPixel, tileLeft + TileWidth);
            if (!tiles.TryGetValue(tileIndex, out TileCoverage? tile))
            {
                double[] coverage = ArrayPool<double>.Shared.Rent(TilePixelCount);
                Array.Clear(coverage, 0, TilePixelCount);
                tile = new TileCoverage(coverage);
                tiles.Add(tileIndex, tile);
            }

            for (; pixelX < runEnd; pixelX++)
            {
                double overlap = Math.Min(right, pixelX + 1) - Math.Max(left, pixelX);
                if (overlap > 0)
                {
                    int localX = (int)(pixelX - tileLeft);
                    tile.Add(localX, localY, overlap / subrowsPerPixel);
                }
            }
        }
    }

    private static void EmitTiles(Dictionary<long, TileCoverage> tiles, long bandStartY, PixelRectangle clip,
        RgbaColor colour, Action<DecodedRasterImage, int, int> draw)
    {
        if (tiles.Count == 0)
            return;

        byte[] rgbaScratch = ArrayPool<byte>.Shared.Rent(TilePixelCount * 4);
        try
        {
            foreach ((long tileIndex, TileCoverage tile) in tiles)
            {
                long tileLeft = clip.Left + tileIndex * TileWidth;
                int width = tile.MaxX - tile.MinX + 1;
                int height = tile.MaxY - tile.MinY + 1;
                int byteCount = checked(width * height * 4);
                Array.Clear(rgbaScratch, 0, byteCount);
                for (int y = tile.MinY; y <= tile.MaxY; y++)
                {
                    for (int x = tile.MinX; x <= tile.MaxX; x++)
                    {
                        double amount = Math.Clamp(tile.Pixels[y * TileWidth + x], 0, 1);
                        byte alpha = (byte)Math.Round(amount * colour.A, MidpointRounding.AwayFromZero);
                        if (alpha == 0)
                            continue;

                        int offset = ((y - tile.MinY) * width + x - tile.MinX) * 4;
                        rgbaScratch[offset] = colour.R;
                        rgbaScratch[offset + 1] = colour.G;
                        rgbaScratch[offset + 2] = colour.B;
                        rgbaScratch[offset + 3] = alpha;
                    }
                }

                var image = new DecodedRasterImage(width, height, rgbaScratch.AsSpan(0, byteCount));
                draw(image, checked((int)(tileLeft + tile.MinX)), checked((int)(bandStartY + tile.MinY)));
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rgbaScratch);
            ReturnTileBuffers(tiles);
        }
    }

    private static void ReturnTileBuffers(Dictionary<long, TileCoverage> tiles)
    {
        foreach (TileCoverage tile in tiles.Values)
            ArrayPool<double>.Shared.Return(tile.Pixels);
        tiles.Clear();
    }

    private static List<FillEdge> CreateFillEdges(IReadOnlyList<Polyline> contours, double originX,
        double originY, double scale, PixelRectangle clip, DrawingTransform? transform)
    {
        var edges = new List<FillEdge>();
        foreach (Polyline contour in contours)
        {
            ReadOnlySpan<LogicalPoint> points = contour.Points;
            if (points.Length < 3)
                continue;

            LogicalPoint start = Transform(points[^1], originX, originY, scale, transform);
            foreach (LogicalPoint point in points)
            {
                LogicalPoint end = Transform(point, originX, originY, scale, transform);
                AddFillEdge(edges, start, end, clip);
                start = end;
            }
        }

        return edges;
    }

    private static void AddFillEdge(List<FillEdge> edges, LogicalPoint start, LogicalPoint end,
        PixelRectangle clip)
    {
        if (start == end)
            return;

        double top = Math.Min(start.Y, end.Y);
        double bottom = Math.Max(start.Y, end.Y);
        if (bottom <= clip.Top || top >= clip.Bottom)
            return;

        long firstSubrow = Math.Max(0,
            (long)Math.Ceiling((Math.Max(top, clip.Top) - clip.Top) * MinimumSubrowsPerPixel - 0.5));
        long endSubrow = Math.Min(clip.Height * MinimumSubrowsPerPixel,
            (long)Math.Ceiling((Math.Min(bottom, clip.Bottom) - clip.Top) * MinimumSubrowsPerPixel - 0.5));
        if (firstSubrow < endSubrow)
            edges.Add(new FillEdge(start, end, end.Y > start.Y ? 1 : -1, firstSubrow, endSubrow));
    }

    private static void AddCrossing(FillEdge edge, double y, List<Crossing> crossings)
    {
        if (y < Math.Min(edge.Start.Y, edge.End.Y) || y >= Math.Max(edge.Start.Y, edge.End.Y))
            return;

        double amount = (y - edge.Start.Y) / (edge.End.Y - edge.Start.Y);
        double x = edge.Start.X + (edge.End.X - edge.Start.X) * amount;
        if (!double.IsFinite(x))
            throw new ArgumentOutOfRangeException(nameof(y), "Fill edge arithmetic must remain finite.");
        crossings.Add(new Crossing(x, edge.Winding));
    }

    private static void AddWindingIntervals(List<Crossing> crossings, List<Interval> intervals)
    {
        if (crossings.Count < 2)
            return;

        crossings.Sort(static (left, right) => left.X.CompareTo(right.X));
        double previousX = crossings[0].X;
        int winding = 0;
        int index = 0;
        while (index < crossings.Count)
        {
            double x = crossings[index].X;
            if (winding != 0 && x > previousX)
                intervals.Add(new Interval(previousX, x));

            int windingChange = 0;
            while (index < crossings.Count && crossings[index].X == x)
                windingChange += crossings[index++].Winding;

            winding += windingChange;
            previousX = x;
        }
    }

    private static long GetBandStart(long clipTop, long subrow, int subrowsPerPixel) =>
        clipTop + (subrow / subrowsPerPixel / BandHeight) * BandHeight;

    private readonly record struct Interval(double Left, double Right);
    private readonly record struct JoinSector(LogicalPoint Centre, double IncomingX, double IncomingY,
        double OutgoingX, double OutgoingY);
    private readonly record struct FillEdge(LogicalPoint Start, LogicalPoint End, int Winding,
        long FirstSubrow, long EndSubrow);
    private readonly record struct Crossing(double X, int Winding);

    private readonly record struct StrokeShape(double M11, double M12, double M21, double M22,
        double EllipseXX, double EllipseXY, double EllipseYY, double EllipseDeterminant,
        double MinimumScale)
    {
        internal double MapVectorX(double x, double y) => x * M11 + y * M21;
        internal double MapVectorY(double x, double y) => x * M12 + y * M22;

        internal static StrokeShape Create(DrawingTransform? transform, double radius)
        {
            double m11 = transform?.M11 ?? 1;
            double m12 = transform?.M12 ?? 0;
            double m21 = transform?.M21 ?? 0;
            double m22 = transform?.M22 ?? 1;
            double radiusSquared = radius * radius;
            double xx = (m11 * m11 + m21 * m21) * radiusSquared;
            double xy = (m11 * m12 + m21 * m22) * radiusSquared;
            double yy = (m12 * m12 + m22 * m22) * radiusSquared;
            double matrixDeterminant = m11 * m22 - m12 * m21;
            double scaledDeterminant = radiusSquared * matrixDeterminant;
            double determinant = scaledDeterminant * scaledDeterminant;
            if (!double.IsFinite(xx) || !double.IsFinite(xy) || !double.IsFinite(yy) ||
                !double.IsFinite(determinant))
                throw new ArgumentOutOfRangeException(nameof(transform), "Transformed stroke bounds must remain finite.");

            double trace = m11 * m11 + m12 * m12 + m21 * m21 + m22 * m22;
            double determinantSquared = matrixDeterminant * matrixDeterminant;
            double discriminant = Math.Sqrt(Math.Max(0, trace * trace - 4 * determinantSquared));
            double maximumEigenvalue = (trace + discriminant) / 2;
            double minimumScale = maximumEigenvalue > 0
                ? Math.Abs(matrixDeterminant) / Math.Sqrt(maximumEigenvalue)
                : 0;
            return new StrokeShape(m11, m12, m21, m22, xx, xy, yy, determinant, minimumScale);
        }
    }

    private readonly record struct StrokeSegment(LogicalPoint Start, LogicalPoint End, double NormalX,
        double NormalY, bool RoundStartCap, bool RoundEndCap, long FirstSubrow, long EndSubrow,
        double ClipLeft, double ClipRight);
    private readonly record struct StrokeJoin(JoinSector Sector, long FirstSubrow, long EndSubrow,
        double ClipLeft, double ClipRight);

    private sealed class TileCoverage(double[] pixels)
    {
        internal double[] Pixels { get; } = pixels;
        internal int MinX { get; private set; } = TileWidth;
        internal int MinY { get; private set; } = BandHeight;
        internal int MaxX { get; private set; } = -1;
        internal int MaxY { get; private set; } = -1;

        internal void Add(int x, int y, double coverage)
        {
            Pixels[y * TileWidth + x] += coverage;
            MinX = Math.Min(MinX, x);
            MinY = Math.Min(MinY, y);
            MaxX = Math.Max(MaxX, x);
            MaxY = Math.Max(MaxY, y);
        }
    }

    private readonly record struct PixelRectangle(long Left, long Top, long Right, long Bottom)
    {
        internal long Width => Right - Left;
        internal long Height => Bottom - Top;

        internal static PixelRectangle FromBounds(LogicalBounds bounds)
        {
            bool hasIntegralEdges = bounds.X == Math.Truncate(bounds.X) && bounds.Y == Math.Truncate(bounds.Y) &&
                bounds.Right == Math.Truncate(bounds.Right) && bounds.Bottom == Math.Truncate(bounds.Bottom);
            bool edgesFitInt32 = bounds.X >= int.MinValue && bounds.Y >= int.MinValue &&
                bounds.Right <= int.MaxValue && bounds.Bottom <= int.MaxValue;
            if (!hasIntegralEdges || !edgesFitInt32)
                throw new ArgumentOutOfRangeException(nameof(bounds),
                    "Physical clip edges must be integral pixel coordinates within the Int32 range.");

            return new PixelRectangle((long)bounds.X, (long)bounds.Y, (long)bounds.Right, (long)bounds.Bottom);
        }
    }
}
