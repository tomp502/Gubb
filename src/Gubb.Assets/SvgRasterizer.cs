using Gubb.Styling;

namespace Gubb.Assets;

/// <summary>Rasterises the supported SVG path commands into bounded RGBA pixels.</summary>
internal static class SvgRasterizer
{
    private const int VerticalSamples = 8;
    private const long MaximumGeometryPoints = 786_432;
    private const long MaximumScanWork = 32_000_000;
    private const int MaximumFullyOverlappingLayers = 64;
    private const long FixedPixelWork = 3;
    private const long PixelWorkPerFullLayer = VerticalSamples + 2L;
    private const long MaximumPixelWork = (long)SvgImage.MaximumDimension * SvgImage.MaximumDimension *
        (FixedPixelWork + PixelWorkPerFullLayer * MaximumFullyOverlappingLayers);
    private const double CurveTolerance = 0.18;
    private const int MaximumCurveDepth = 18;
    private const double MiterLimit = 4;

    internal static DecodedRasterImage Render(SvgViewport viewport, SvgPath[] paths, int width, int height,
        RgbaColor foreground, bool tint)
    {
        Transform transform = CreateTransform(viewport, width, height);
        int pixelCount = checked(width * height);
        var budget = new RasterBudget();
        budget.ReservePixelWork(2L * pixelCount);
        float[] output = new float[checked(pixelCount * 4)];
        var coverage = new Coverage(width, height);
        float[]? layer = null;
        List<int>? layerTouched = null;

        foreach (SvgPath path in paths)
        {
            if (path.Opacity == 0) continue;

            SvgPaint fill = path.Fill.GetValueOrDefault();
            SvgPaint stroke = path.Stroke.GetValueOrDefault();
            bool hasFill = fill.A > 0;
            bool hasStroke = stroke.A > 0 && path.StrokeWidth > 0;
            List<Contour> contours = Flatten(path.Commands, transform, budget);
            if (!hasFill && !hasStroke) continue;

            float[] destination = output;
            List<int>? touched = null;
            if (path.Opacity != 1 || (hasFill && hasStroke))
            {
                destination = layer ??= new float[output.Length];
                touched = layerTouched ??= [];
            }

            if (hasFill)
            {
                var fillEdges = new List<Edge>();
                foreach (Contour contour in contours)
                    AddContourEdges(contour.Points, close: true, fillEdges);
                PaintShape(fillEdges, ResolvePaint(fill, foreground, tint), width, height, coverage,
                    destination, touched, budget);
            }

            if (hasStroke)
            {
                double strokeWidth = path.StrokeWidth * transform.Scale;
                if (!double.IsFinite(strokeWidth))
                    throw new InvalidDataException("The SVG stroke width is outside the supported numeric range.");
                if (strokeWidth > 0)
                {
                    List<List<Point>> outlines = BuildStrokeOutlines(contours, strokeWidth, path.Cap, path.Join, budget);
                    var strokeEdges = new List<Edge>();
                    foreach (List<Point> outline in outlines)
                        AddPolygonEdges(outline, strokeEdges);
                    PaintShape(strokeEdges, ResolvePaint(stroke, foreground, tint), width, height, coverage,
                        destination, touched, budget);
                }
            }

            if (touched is not null)
                CompositeLayer(output, destination, touched, path.Opacity, budget);
        }

        byte[] pixels = new byte[checked(pixelCount * 4)];
        for (int pixel = 0, offset = 0; pixel < pixelCount; pixel++, offset += 4)
        {
            double alpha = output[offset + 3];
            if (tint)
            {
                pixels[offset] = foreground.R;
                pixels[offset + 1] = foreground.G;
                pixels[offset + 2] = foreground.B;
                pixels[offset + 3] = ToByte(alpha * foreground.A);
                continue;
            }

            if (alpha == 0)
            {
                pixels[offset] = 0;
                pixels[offset + 1] = 0;
                pixels[offset + 2] = 0;
                pixels[offset + 3] = 0;
                continue;
            }

            pixels[offset] = ToByte(output[offset] * 255 / alpha);
            pixels[offset + 1] = ToByte(output[offset + 1] * 255 / alpha);
            pixels[offset + 2] = ToByte(output[offset + 2] * 255 / alpha);
            pixels[offset + 3] = ToByte(alpha * 255);
        }

        budget.ReservePixelWork(pixelCount);
        return new DecodedRasterImage(width, height, pixels);
    }

    private static Transform CreateTransform(SvgViewport viewport, int width, int height)
    {
        double viewportScale = Math.Min(width / viewport.ViewportWidth, height / viewport.ViewportHeight);
        double viewportWidth = viewport.ViewportWidth * viewportScale;
        double viewportHeight = viewport.ViewportHeight * viewportScale;
        double viewportLeft = (width - viewportWidth) / 2;
        double viewportTop = (height - viewportHeight) / 2;

        double viewScale = Math.Min(viewport.ViewportWidth / viewport.Width,
            viewport.ViewportHeight / viewport.Height);
        double scale = viewportScale * viewScale;
        double viewWidth = viewport.Width * viewScale;
        double viewHeight = viewport.Height * viewScale;
        double left = viewportLeft + (viewport.ViewportWidth - viewWidth) * viewportScale / 2 - viewport.X * scale;
        double top = viewportTop + (viewport.ViewportHeight - viewHeight) * viewportScale / 2 - viewport.Y * scale;

        if (!double.IsFinite(scale) || scale <= 0 || !double.IsFinite(left) || !double.IsFinite(top))
            throw new InvalidDataException("The SVG viewport transform is outside the supported numeric range.");
        return new Transform(scale, left, top);
    }

    private static List<Contour> Flatten(SvgPathCommand[] commands, Transform transform, RasterBudget budget)
    {
        var result = new List<Contour>();
        Contour? contour = null;
        Point current = default;
        Point start = default;

        foreach (SvgPathCommand command in commands)
        {
            Point end = transform.Apply(command.End);
            switch (command.Verb)
            {
                case SvgPathVerb.Move:
                    FinishContour(result, contour);
                    contour = new Contour();
                    AddDistinct(contour.Points, end, budget);
                    current = start = end;
                    break;
                case SvgPathVerb.Line:
                    EnsureContour(ref contour, current, budget);
                    contour!.HasDrawingCommand = true;
                    AddDistinct(contour!.Points, end, budget);
                    MarkJoin(contour, end);
                    current = end;
                    break;
                case SvgPathVerb.Quadratic:
                    EnsureContour(ref contour, current, budget);
                    contour!.HasDrawingCommand = true;
                    Point control = transform.Apply(command.Control1);
                    FlattenQuadratic(current, control, end, contour.Points, 0, budget);
                    MarkJoin(contour, end);
                    current = end;
                    break;
                case SvgPathVerb.Cubic:
                    EnsureContour(ref contour, current, budget);
                    contour!.HasDrawingCommand = true;
                    Point first = transform.Apply(command.Control1);
                    Point second = transform.Apply(command.Control2);
                    FlattenCubic(current, first, second, end, contour.Points, 0, budget);
                    MarkJoin(contour, end);
                    current = end;
                    break;
                case SvgPathVerb.Close:
                    if (contour is not null)
                    {
                        contour.Closed = contour.Points.Count > 1;
                        contour.HasDrawingCommand |= contour.Closed;
                        AddDistinct(contour.Points, start, budget);
                        if (contour.Closed && !contour.JoinIndices.Contains(0)) contour.JoinIndices.Add(0);
                        current = start;
                        FinishContour(result, contour);
                        contour = null;
                    }
                    break;
                default:
                    throw new InvalidDataException("The SVG contains an unsupported path command.");
            }
        }

        FinishContour(result, contour);
        return result;
    }

    private static void EnsureContour(ref Contour? contour, Point current, RasterBudget budget)
    {
        if (contour is not null) return;
        contour = new Contour();
        AddDistinct(contour.Points, current, budget);
    }

    private static void MarkJoin(Contour contour, Point endpoint)
    {
        int index = contour.Points.Count - 1;
        if (contour.Points[index] != endpoint) return;
        if (contour.JoinIndices.Count > 0 && contour.JoinIndices[^1] == index) return;
        contour.JoinIndices.Add(index);
    }

    private static void FinishContour(List<Contour> completed, Contour? contour)
    {
        if (contour is not null && contour.Points.Count > 0)
            completed.Add(contour);
    }

    private static void FlattenQuadratic(Point start, Point control, Point end, List<Point> output, int depth,
        RasterBudget budget)
    {
        double chordLength = Distance(start, end);
        double flatness = chordLength == 0 ? Distance(start, control) : DistanceFromLine(control, start, end);
        double projection = chordLength == 0 ? 0 : Dot(control - start, end - start) / (chordLength * chordLength);
        double reversalDistance = chordLength == 0 ? 0 : Math.Max(0, Math.Max(-projection, projection - 1)) * chordLength;
        if (flatness <= CurveTolerance && reversalDistance <= CurveTolerance)
        {
            AddDistinct(output, end, budget);
            return;
        }
        if (depth >= MaximumCurveDepth)
            throw new InvalidDataException("An SVG curve exceeds the supported subdivision limit.");

        Point first = Midpoint(start, control);
        Point second = Midpoint(control, end);
        Point middle = Midpoint(first, second);
        FlattenQuadratic(start, first, middle, output, depth + 1, budget);
        FlattenQuadratic(middle, second, end, output, depth + 1, budget);
    }

    private static void FlattenCubic(Point start, Point first, Point second, Point end,
        List<Point> output, int depth, RasterBudget budget)
    {
        double chordLength = Distance(start, end);
        double firstFlatness = chordLength == 0 ? Distance(start, first) : DistanceFromLine(first, start, end);
        double secondFlatness = chordLength == 0 ? Distance(start, second) : DistanceFromLine(second, start, end);
        double firstProjection = chordLength == 0 ? 0 : Dot(first - start, end - start) / (chordLength * chordLength);
        double secondProjection = chordLength == 0 ? 0 : Dot(second - start, end - start) / (chordLength * chordLength);
        double reversalDistance = chordLength == 0 ? 0 : Math.Max(0, Math.Max(Math.Max(-firstProjection,
            firstProjection - 1), Math.Max(firstProjection - secondProjection, secondProjection - 1))) * chordLength;
        if (Math.Max(firstFlatness, secondFlatness) <= CurveTolerance && reversalDistance <= CurveTolerance)
        {
            AddDistinct(output, end, budget);
            return;
        }
        if (depth >= MaximumCurveDepth)
            throw new InvalidDataException("An SVG curve exceeds the supported subdivision limit.");

        Point a = Midpoint(start, first);
        Point b = Midpoint(first, second);
        Point c = Midpoint(second, end);
        Point d = Midpoint(a, b);
        Point e = Midpoint(b, c);
        Point middle = Midpoint(d, e);
        FlattenCubic(start, a, d, middle, output, depth + 1, budget);
        FlattenCubic(middle, e, c, end, output, depth + 1, budget);
    }

    private static List<List<Point>> BuildStrokeOutlines(List<Contour> contours, double width,
        SvgLineCap cap, SvgLineJoin join, RasterBudget budget)
    {
        double half = width / 2;
        var outlines = new List<List<Point>>();
        foreach (Contour contour in contours)
        {
            if (!contour.HasDrawingCommand) continue;
            List<Point> points = contour.Points;
            bool closed = contour.Closed;
            int pointCount = points.Count;
            if (closed && pointCount > 1 && points[0] == points[^1]) pointCount--;
            if (pointCount == 0) continue;
            if (pointCount == 1)
            {
                if (!closed) AddZeroLengthCap(outlines, points[0], half, cap, budget);
                continue;
            }

            int segmentCount = closed ? pointCount : pointCount - 1;
            var directions = new Point[segmentCount];
            var normals = new Point[segmentCount];
            var commandJoins = new bool[pointCount];
            foreach (int index in contour.JoinIndices)
                if ((uint)index < commandJoins.Length) commandJoins[index] = true;
            for (int index = 0; index < segmentCount; index++)
            {
                Point start = points[index];
                Point end = points[(index + 1) % pointCount];
                Point delta = end - start;
                double length = Length(delta);
                if (length == 0) continue;
                Point direction = delta / length;
                Point normal = new(-direction.Y * half, direction.X * half);
                directions[index] = direction;
                normals[index] = normal;

                if (!closed && cap == SvgLineCap.Square)
                {
                    if (index == 0) start -= direction * half;
                    if (index == segmentCount - 1) end += direction * half;
                }
                AddPolygon(outlines, [start + normal, end + normal, end - normal, start - normal], budget);
            }

            if (closed)
            {
                for (int index = 0; index < pointCount; index++)
                {
                    AddJoin(outlines, points[index], directions[(index - 1 + segmentCount) % segmentCount],
                        directions[index % segmentCount], normals[(index - 1 + segmentCount) % segmentCount],
                        normals[index % segmentCount], half,
                        commandJoins[index] ? join : SvgLineJoin.Round, budget);
                }
            }
            else
            {
                for (int index = 1; index < pointCount - 1; index++)
                {
                    int previous = index - 1;
                    int next = index;
                    AddJoin(outlines, points[index], directions[previous], directions[next],
                        normals[previous], normals[next], half,
                        commandJoins[index] ? join : SvgLineJoin.Round, budget);
                }
                if (cap == SvgLineCap.Round)
                {
                    AddCircle(outlines, points[0], half, budget);
                    AddCircle(outlines, points[pointCount - 1], half, budget);
                }
            }
        }
        return outlines;
    }

    private static void AddJoin(List<List<Point>> outlines, Point vertex, Point incoming, Point outgoing,
        Point incomingNormal, Point outgoingNormal, double half, SvgLineJoin join, RasterBudget budget)
    {
        if (Length(incoming) == 0 || Length(outgoing) == 0) return;
        double cross = Cross(incoming, outgoing);
        if (Math.Abs(cross) < 1e-10)
        {
            if (join == SvgLineJoin.Round && Dot(incoming, outgoing) < 0)
                AddCircle(outlines, vertex, half, budget);
            return;
        }

        Point outerIncoming = vertex + (cross > 0 ? incomingNormal * -1 : incomingNormal);
        Point outerOutgoing = vertex + (cross > 0 ? outgoingNormal * -1 : outgoingNormal);
        if (join == SvgLineJoin.Round)
        {
            AddRoundJoin(outlines, vertex, outerIncoming, outerOutgoing, cross < 0, half, budget);
            return;
        }

        if (join == SvgLineJoin.Miter && TryLineIntersection(outerIncoming, incoming, outerOutgoing, outgoing,
                out Point miter) && Distance(vertex, miter) <= MiterLimit * half)
        {
            AddPolygon(outlines, [vertex, outerIncoming, miter, outerOutgoing], budget);
            return;
        }

        AddPolygon(outlines, [vertex, outerIncoming, outerOutgoing], budget);
    }

    private static void AddRoundJoin(List<List<Point>> outlines, Point centre, Point first, Point last,
        bool clockwise, double radius, RasterBudget budget)
    {
        double start = Math.Atan2(first.Y - centre.Y, first.X - centre.X);
        double finish = Math.Atan2(last.Y - centre.Y, last.X - centre.X);
        double sweep = finish - start;
        if (clockwise)
        {
            while (sweep < 0) sweep += Math.Tau;
            if (sweep > Math.PI) sweep -= Math.Tau;
        }
        else
        {
            while (sweep > 0) sweep -= Math.Tau;
            if (sweep < -Math.PI) sweep += Math.Tau;
        }
        int steps = ArcSteps(radius, Math.Abs(sweep));
        budget.ReserveGeometryPoints(steps + 2L);
        var polygon = new List<Point>(steps + 2) { centre, first };
        for (int step = 1; step < steps; step++)
        {
            double angle = start + sweep * step / steps;
            polygon.Add(new Point(centre.X + Math.Cos(angle) * radius, centre.Y + Math.Sin(angle) * radius));
        }
        polygon.Add(last);
        StorePolygon(outlines, polygon);
    }

    private static void AddZeroLengthCap(List<List<Point>> outlines, Point centre, double half, SvgLineCap cap,
        RasterBudget budget)
    {
        if (cap == SvgLineCap.Round) AddCircle(outlines, centre, half, budget);
        if (cap == SvgLineCap.Square)
            AddPolygon(outlines,
            [new Point(centre.X - half, centre.Y - half), new Point(centre.X + half, centre.Y - half),
                new Point(centre.X + half, centre.Y + half), new Point(centre.X - half, centre.Y + half)], budget);
    }

    private static void AddCircle(List<List<Point>> outlines, Point centre, double radius, RasterBudget budget)
    {
        int steps = ArcSteps(radius, Math.Tau);
        budget.ReserveGeometryPoints(steps);
        var polygon = new List<Point>(steps);
        for (int index = 0; index < steps; index++)
        {
            double angle = Math.Tau * index / steps;
            polygon.Add(new Point(centre.X + Math.Cos(angle) * radius, centre.Y + Math.Sin(angle) * radius));
        }
        StorePolygon(outlines, polygon);
    }

    private static int ArcSteps(double radius, double sweep)
    {
        double maximumAngle = radius <= 0.2 ? Math.PI / 4 : 2 * Math.Acos(Math.Clamp(1 - 0.2 / radius, -1, 1));
        if (!double.IsFinite(maximumAngle) || maximumAngle <= 0) maximumAngle = Math.PI / 32;
        double requestedSteps = Math.Ceiling(Math.Abs(sweep) / maximumAngle);
        if (!double.IsFinite(requestedSteps) || requestedSteps > MaximumGeometryPoints)
            throw new InvalidDataException("The SVG stroke exceeds the supported curve approximation limit.");
        return Math.Max(1, (int)requestedSteps);
    }

    private static bool TryLineIntersection(Point first, Point firstDirection, Point second,
        Point secondDirection, out Point intersection)
    {
        double denominator = Cross(firstDirection, secondDirection);
        if (Math.Abs(denominator) < 1e-12)
        {
            intersection = default;
            return false;
        }
        double amount = Cross(second - first, secondDirection) / denominator;
        intersection = first + firstDirection * amount;
        return IsFinite(intersection);
    }

    private static void AddPolygon(List<List<Point>> polygons, List<Point> points, RasterBudget budget)
    {
        if (!NormalizePolygon(points)) return;
        budget.ReserveGeometryPoints(points.Count);
        polygons.Add(points);
    }

    private static void StorePolygon(List<List<Point>> polygons, List<Point> points)
    {
        if (!NormalizePolygon(points)) return;
        polygons.Add(points);
    }

    private static bool NormalizePolygon(List<Point> points)
    {
        if (points.Count < 3) return false;
        double area = SignedArea(points);
        if (!double.IsFinite(area))
            throw new InvalidDataException("The SVG stroke is outside the supported numeric range.");
        if (area == 0) return false;
        if (area < 0) points.Reverse();
        return true;
    }

    private static void AddContourEdges(List<Point> points, bool close, List<Edge> edges)
    {
        if (points.Count < 2) return;
        for (int index = 0; index < points.Count - 1; index++)
            AddEdge(points[index], points[index + 1], edges);
        if (close && points[^1] != points[0]) AddEdge(points[^1], points[0], edges);
    }

    private static void AddPolygonEdges(List<Point> points, List<Edge> edges)
    {
        if (points.Count < 3) return;
        AddContourEdges(points, close: true, edges);
    }

    private static void AddEdge(Point first, Point second, List<Edge> edges)
    {
        if (!IsFinite(first) || !IsFinite(second))
            throw new InvalidDataException("The SVG path is outside the supported numeric range.");
        if (first.Y == second.Y) return;
        edges.Add(new Edge(first, second));
    }

    private static void PaintShape(List<Edge> edges, RgbaPaint paint, int width, int height,
        Coverage coverage, float[] destination, List<int>? layerTouched, RasterBudget budget)
    {
        if (edges.Count == 0 || paint.A == 0) return;
        int sampleCount = checked(height * VerticalSamples);
        var scanEdges = new List<ScanEdge>(Math.Min(edges.Count, 256));
        long scanWork = 0;
        foreach (Edge edge in edges)
        {
            int firstSample = FirstActiveSample(Math.Min(edge.First.Y, edge.Second.Y), sampleCount);
            int endSample = FirstActiveSample(Math.Max(edge.First.Y, edge.Second.Y), sampleCount);
            if (endSample <= firstSample) continue;
            scanWork += endSample - firstSample;
            scanEdges.Add(new ScanEdge(edge, firstSample, endSample));
        }
        if (scanEdges.Count == 0) return;
        budget.ReserveScanWork(scanWork + 2L * scanEdges.Count + SortWork(scanEdges.Count));
        scanEdges.Sort(static (left, right) => left.FirstSample.CompareTo(right.FirstSample));
        var crossings = new List<Crossing>(Math.Min(edges.Count, 256));
        var active = new List<ScanEdge>(Math.Min(scanEdges.Count, 256));
        int nextEdge = 0;
        int sampleIndex = scanEdges[0].FirstSample;
        while (sampleIndex < sampleCount)
        {
            int activeIndex = 0;
            while (activeIndex < active.Count)
            {
                if (active[activeIndex].EndSample <= sampleIndex)
                {
                    int lastIndex = active.Count - 1;
                    active[activeIndex] = active[lastIndex];
                    active.RemoveAt(lastIndex);
                    continue;
                }
                activeIndex++;
            }

            if (active.Count == 0)
            {
                if (nextEdge == scanEdges.Count) break;
                sampleIndex = scanEdges[nextEdge].FirstSample;
            }
            while (nextEdge < scanEdges.Count && scanEdges[nextEdge].FirstSample == sampleIndex)
                active.Add(scanEdges[nextEdge++]);

            double scanY = (sampleIndex + 0.5) / VerticalSamples;
            int y = sampleIndex / VerticalSamples;
            crossings.Clear();
            foreach (ScanEdge scanEdge in active)
            {
                Edge edge = scanEdge.Edge;
                double x = edge.First.X + (scanY - edge.First.Y) *
                    (edge.Second.X - edge.First.X) / (edge.Second.Y - edge.First.Y);
                if (!double.IsFinite(x))
                    throw new InvalidDataException("The SVG path is outside the supported numeric range.");
                int delta = edge.Second.Y > edge.First.Y ? 1 : -1;
                crossings.Add(new Crossing(x, delta));
            }

            if (crossings.Count == 0)
            {
                sampleIndex++;
                continue;
            }
            budget.ReserveScanWork(SortWork(crossings.Count));
            crossings.Sort(static (left, right) => left.X.CompareTo(right.X));
            AddWindingSpans(crossings, y, width, coverage, budget);
            sampleIndex++;
        }

        long successfulBlends = 0;
        foreach (int pixel in coverage.Touched)
        {
            double shapeCoverage = coverage.Values[pixel];
            if (shapeCoverage <= 0) continue;
            int offset = pixel * 4;
            bool wasTransparent = destination[offset + 3] == 0;
            if (!BlendPaint(destination, offset, paint, shapeCoverage)) continue;

            if (layerTouched is null)
            {
                successfulBlends++;
                continue;
            }

            if (wasTransparent) layerTouched.Add(pixel);
        }
        coverage.ClearTouched();

        if (layerTouched is null)
            budget.ReservePixelWork(2L * successfulBlends);
    }

    private static void AddWindingSpans(List<Crossing> crossings, int y, int width,
        Coverage coverage, RasterBudget budget)
    {
        int winding = 0;
        double spanStart = 0;
        int index = 0;
        while (index < crossings.Count)
        {
            double x = crossings[index].X;
            bool wasInside = winding != 0;
            int nextWinding = winding;
            do
            {
                nextWinding += crossings[index].Delta;
                index++;
            } while (index < crossings.Count && crossings[index].X == x);

            if (!wasInside && nextWinding != 0) spanStart = x;
            if (wasInside && nextWinding == 0)
                AddClippedSpan(spanStart, x, y, width, coverage, budget);
            winding = nextWinding;
        }
    }

    private static void AddClippedSpan(double first, double last, int y, int width,
        Coverage coverage, RasterBudget budget)
    {
        if (last <= first || last <= 0 || first >= width) return;
        double start = Math.Max(0, first);
        double end = Math.Min(width, last);
        int firstPixel = Math.Max(0, (int)Math.Floor(start));
        int lastPixel = Math.Min(width - 1, (int)Math.Ceiling(end) - 1);
        budget.ReservePixelWork(lastPixel - firstPixel + 1);
        double weight = 1.0 / VerticalSamples;
        for (int x = firstPixel; x <= lastPixel; x++)
        {
            double overlap = Math.Min(end, x + 1) - Math.Max(start, x);
            if (overlap <= 0) continue;
            coverage.Add(y * width + x, overlap * weight);
        }
    }

    private static int FirstActiveSample(double y, int sampleCount)
    {
        double firstSample = y * VerticalSamples - 0.5;
        if (firstSample <= 0) return 0;
        if (firstSample >= sampleCount) return sampleCount;
        return (int)Math.Ceiling(firstSample);
    }

    private static long SortWork(int count)
    {
        if (count < 2) return count;
        int levels = 0;
        int remaining = count - 1;
        while (remaining > 0)
        {
            levels++;
            remaining >>= 1;
        }
        return (long)count * levels;
    }

    private static RgbaPaint ResolvePaint(SvgPaint paint, RgbaColor foreground, bool tint) =>
        paint.CurrentColor
            ? new RgbaPaint(foreground.R, foreground.G, foreground.B,
                tint ? byte.MaxValue : (byte)((paint.A * foreground.A + 127) / 255))
            : new RgbaPaint(paint.R, paint.G, paint.B, paint.A);

    private static bool BlendPaint(float[] destination, int offset, RgbaPaint source, double coverage)
    {
        float sourceAlpha = source.A / 255f * (float)coverage;
        if (sourceAlpha <= 0) return false;
        float remaining = 1 - sourceAlpha;
        destination[offset] = source.R / 255f * sourceAlpha + destination[offset] * remaining;
        destination[offset + 1] = source.G / 255f * sourceAlpha + destination[offset + 1] * remaining;
        destination[offset + 2] = source.B / 255f * sourceAlpha + destination[offset + 2] * remaining;
        destination[offset + 3] = sourceAlpha + destination[offset + 3] * remaining;
        return true;
    }

    private static void CompositeLayer(float[] output, float[] layer, List<int> touched, double opacity,
        RasterBudget budget)
    {
        budget.ReservePixelWork(2L * touched.Count);
        float layerOpacity = (float)opacity;
        if (layerOpacity <= 0)
        {
            ClearLayer(layer, touched);
            return;
        }
        foreach (int pixel in touched)
        {
            int offset = pixel * 4;
            float alpha = layer[offset + 3] * layerOpacity;
            if (alpha <= 0) continue;
            float remaining = 1 - alpha;
            output[offset] = layer[offset] * layerOpacity + output[offset] * remaining;
            output[offset + 1] = layer[offset + 1] * layerOpacity + output[offset + 1] * remaining;
            output[offset + 2] = layer[offset + 2] * layerOpacity + output[offset + 2] * remaining;
            output[offset + 3] = alpha + output[offset + 3] * remaining;
        }
        ClearLayer(layer, touched);
    }

    private static void ClearLayer(float[] layer, List<int> touched)
    {
        foreach (int pixel in touched)
            Array.Clear(layer, pixel * 4, 4);
        touched.Clear();
    }

    private static void AddDistinct(List<Point> points, Point point, RasterBudget budget)
    {
        if (!IsFinite(point))
            throw new InvalidDataException("The SVG path is outside the supported numeric range.");
        if (points.Count > 0 && points[^1] == point) return;
        budget.ReserveGeometryPoints(1);
        points.Add(point);
    }

    private static double SignedArea(List<Point> points)
    {
        double area = 0;
        for (int index = 0; index < points.Count; index++)
        {
            Point first = points[index];
            Point second = points[(index + 1) % points.Count];
            area += first.X * second.Y - second.X * first.Y;
        }
        return area / 2;
    }

    private static double DistanceFromLine(Point point, Point start, Point end)
    {
        Point delta = end - start;
        double length = Length(delta);
        return length == 0 ? Distance(point, start) : Math.Abs(Cross(point - start, delta)) / length;
    }

    private static Point Midpoint(Point first, Point second) => new((first.X + second.X) / 2, (first.Y + second.Y) / 2);
    private static double Distance(Point first, Point second) => Length(second - first);
    private static double Length(Point point) => Math.Sqrt(Dot(point, point));
    private static double Dot(Point first, Point second) => first.X * second.X + first.Y * second.Y;
    private static double Cross(Point first, Point second) => first.X * second.Y - first.Y * second.X;
    private static bool IsFinite(Point point) => double.IsFinite(point.X) && double.IsFinite(point.Y);
    private static byte ToByte(double value) => (byte)Math.Clamp((int)Math.Round(value), 0, 255);

    private readonly record struct Transform(double Scale, double Left, double Top)
    {
        internal Point Apply(SvgPoint point) => new(point.X * Scale + Left, point.Y * Scale + Top);
    }

    private readonly record struct Point(double X, double Y)
    {
        public static Point operator +(Point left, Point right) => new(left.X + right.X, left.Y + right.Y);
        public static Point operator -(Point left, Point right) => new(left.X - right.X, left.Y - right.Y);
        public static Point operator *(Point point, double amount) => new(point.X * amount, point.Y * amount);
        public static Point operator /(Point point, double amount) => new(point.X / amount, point.Y / amount);
    }

    private sealed class Contour
    {
        internal List<Point> Points { get; } = [];
        internal List<int> JoinIndices { get; } = [];
        internal bool Closed { get; set; }
        internal bool HasDrawingCommand { get; set; }
    }

    private sealed class Coverage
    {
        private readonly bool[] _isTouched;
        internal double[] Values { get; }
        internal List<int> Touched { get; } = [];

        internal Coverage(int width, int height)
        {
            Values = new double[checked(width * height)];
            _isTouched = new bool[Values.Length];
        }

        internal void Add(int pixel, double amount)
        {
            if (!_isTouched[pixel])
            {
                _isTouched[pixel] = true;
                Touched.Add(pixel);
            }
            Values[pixel] = Math.Min(1, Values[pixel] + amount);
        }

        internal void ClearTouched()
        {
            foreach (int pixel in Touched)
            {
                Values[pixel] = 0;
                _isTouched[pixel] = false;
            }
            Touched.Clear();
        }
    }

    private sealed class RasterBudget
    {
        private long _geometryPoints;
        private long _scanWork;
        private long _pixelWork;

        internal void ReserveGeometryPoints(long count)
        {
            _geometryPoints += count;
            if (_geometryPoints > MaximumGeometryPoints)
                throw new InvalidDataException("The SVG exceeds the supported raster geometry limit.");
        }

        internal void ReserveScanWork(long count)
        {
            _scanWork += count;
            if (_scanWork > MaximumScanWork)
                throw new InvalidDataException("The SVG exceeds the supported scan-conversion work limit.");
        }

        internal void ReservePixelWork(long count)
        {
            _pixelWork += count;
            if (_pixelWork > MaximumPixelWork)
                throw new InvalidDataException("The SVG exceeds the supported pixel-coverage work limit.");
        }
    }

    private readonly record struct Edge(Point First, Point Second);
    private readonly record struct ScanEdge(Edge Edge, int FirstSample, int EndSample);
    private readonly record struct Crossing(double X, int Delta);
    private readonly record struct RgbaPaint(byte R, byte G, byte B, byte A);
}
