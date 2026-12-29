using Gubb.Controls;
using Gubb.Contracts.Hosting;
using Gubb.Styling;

namespace Gubb.Drawing;

internal static class RoundedBoxPainter
{
    internal static void DrawDecoration(IControlDrawingContext context, LogicalBounds bounds,
        CapturedBoxDecoration decoration, double? pixelScale = null)
    {
        RoundedBoxContour outer = CreateOuterContour(bounds, decoration.Radii, decoration.RoundedCorners);
        RoundedBoxContour padding = Inset(outer, decoration.Left, decoration.Top, decoration.Right, decoration.Bottom);

        if (decoration.Background is { } background)
            FillContour(context, outer, background, pixelScale);
        if (decoration.BackgroundImage is { } gradient)
            GradientPainter.Draw(context, gradient, padding);

        double scale = pixelScale.GetValueOrDefault();
        bool antialias = outer.IsRounded && scale > 0 && double.IsFinite(scale);
        DrawBorderRing(context, outer, padding, decoration.Left, decoration.Top, decoration.Right, decoration.Bottom,
            drawCurves: !antialias, topBorderOpening: decoration.TopBorderOpening);
        if (antialias)
            DrawAntialiasedFrameCurves(context, outer, padding, decoration.Left, decoration.Top,
                decoration.Right, decoration.Bottom, scale);

        if (BoxShadowPainter.TryGetSingleHardInset(decoration.Shadow, out BoxShadow shadow))
        {
            RoundedBoxContour shadowInner = padding.Inset(shadow.Spread, shadow.Spread, shadow.Spread, shadow.Spread);
            var edge = new CapturedBorderEdge(shadow.Spread, shadow.Colour);
            DrawBorderRing(context, padding, shadowInner, edge, edge, edge, edge);
        }
    }

    internal static RoundedBoxContour CreateOuterContour(LogicalBounds bounds, double radius,
        GradientPainter.RoundedCorners roundedCorners) =>
        CreateOuterContour(bounds, new BorderRadii(radius), roundedCorners);

    internal static RoundedBoxContour CreateOuterContour(LogicalBounds bounds, BorderRadii radii,
        GradientPainter.RoundedCorners roundedCorners)
    {
        RoundedBoxContour outer = RoundedBoxContour.FromRadii(bounds, radii);
        if (roundedCorners == GradientPainter.RoundedCorners.All) return outer;

        return outer with
        {
            TopLeft = roundedCorners.HasFlag(GradientPainter.RoundedCorners.TopLeft) ? outer.TopLeft : default,
            TopRight = roundedCorners.HasFlag(GradientPainter.RoundedCorners.TopRight) ? outer.TopRight : default,
            BottomRight = roundedCorners.HasFlag(GradientPainter.RoundedCorners.BottomRight) ? outer.BottomRight : default,
            BottomLeft = roundedCorners.HasFlag(GradientPainter.RoundedCorners.BottomLeft) ? outer.BottomLeft : default
        };
    }

    internal static void DrawFrameBorder(IControlDrawingContext context, LogicalBounds bounds,
        CapturedBoxDecoration decoration, double scale)
    {
        RoundedBoxContour outer = CreateOuterContour(bounds, decoration.Radii, decoration.RoundedCorners);
        bool antialias = outer.IsRounded && scale > 0 && double.IsFinite(scale);
        if (antialias && TryDrawUniformRoundedFrameBorder(context, outer, decoration))
            return;

        RoundedBoxContour inner = Inset(outer, decoration.Left, decoration.Top, decoration.Right, decoration.Bottom);
        DrawBorderRing(context, outer, inner, decoration.Left, decoration.Top, decoration.Right, decoration.Bottom,
            drawCurves: !antialias);
        if (antialias)
            DrawAntialiasedFrameCurves(context, outer, inner, decoration.Left, decoration.Top,
                decoration.Right, decoration.Bottom, scale);
    }

    private static bool TryDrawUniformRoundedFrameBorder(IControlDrawingContext context, RoundedBoxContour outer,
        CapturedBoxDecoration decoration)
    {
        if (!context.SupportsAntialiasedRoundedBoxes)
            return false;

        if (!decoration.Radii.IsUniform || decoration.RoundedCorners != GradientPainter.RoundedCorners.All)
            return false;

        CapturedBorderEdge edge = decoration.Left;
        if (edge.Width <= 0 || edge.Colour is not { A: byte.MaxValue } colour)
            return false;

        if (decoration.Top != edge || decoration.Right != edge || decoration.Bottom != edge)
            return false;

        var rgb = new RgbColor(colour.R, colour.G, colour.B);
        context.DrawRoundedBox(outer.Bounds, outer.TopLeft.Horizontal, null, edge.Width, rgb, rgb);
        return true;
    }

    internal static void DrawEditorFrame(IControlDrawingContext context, RoundedBoxContour contour,
        double width, RgbaColor left, RgbaColor top, RgbaColor right, RgbaColor bottom)
    {
        CapturedBorderEdge leftEdge = new(width, left), topEdge = new(width, top),
            rightEdge = new(width, right), bottomEdge = new(width, bottom);
        DrawBorderRing(context, contour, contour.Inset(left: width, top: width, right: width, bottom: width),
            leftEdge, topEdge, rightEdge, bottomEdge);
    }

    internal static void DrawOutline(IControlDrawingContext context, RoundedBoxContour outer,
        RoundedBoxContour inner, LogicalBounds visibleBounds, RgbaColor colour, double? pixelScale)
    {
        if (colour.A == 0 || outer.IsEmpty || visibleBounds.Width <= 0 || visibleBounds.Height <= 0) return;
        visibleBounds = visibleBounds.Intersect(outer.Bounds);
        if (visibleBounds.Width <= 0 || visibleBounds.Height <= 0) return;

        LogicalBounds outerBounds = outer.Bounds;
        double leftWidth = inner.IsEmpty ? outerBounds.Width : Math.Max(0, inner.Bounds.X - outerBounds.X);
        double topWidth = inner.IsEmpty ? outerBounds.Height : Math.Max(0, inner.Bounds.Y - outerBounds.Y);
        double rightWidth = inner.IsEmpty ? outerBounds.Width : Math.Max(0, outerBounds.Right - inner.Bounds.Right);
        double bottomWidth = inner.IsEmpty ? outerBounds.Height : Math.Max(0, outerBounds.Bottom - inner.Bounds.Bottom);
        var left = new CapturedBorderEdge(leftWidth, colour);
        var top = new CapturedBorderEdge(topWidth, colour);
        var right = new CapturedBorderEdge(rightWidth, colour);
        var bottom = new CapturedBorderEdge(bottomWidth, colour);
        if ((outer.IsRounded || inner.IsRounded) && pixelScale is > 0 and var scale && double.IsFinite(scale))
        {
            DrawBorderRing(context, outer, inner, left, top, right, bottom,
                drawCurves: false, clipBounds: visibleBounds);
            DrawAntialiasedFrameCurves(context, outer, inner, left, top, right, bottom, scale, visibleBounds);
        }
        else DrawBorderRing(context, outer, inner, left, top, right, bottom, clipBounds: visibleBounds);
    }

    private static RoundedBoxContour Inset(RoundedBoxContour contour, CapturedBorderEdge left,
        CapturedBorderEdge top, CapturedBorderEdge right, CapturedBorderEdge bottom) =>
        contour.Inset(left.Width, top.Width, right.Width, bottom.Width);

    internal static void DrawBackground(IControlDrawingContext context, LogicalBounds bounds,
        BorderRadii radii, RgbaColor colour)
    {
        if (radii.IsUniform)
        {
            double radius = Math.Min(radii.TopLeft, Math.Min(bounds.Width, bounds.Height) / 2);
            context.DrawRoundedBox(bounds, radius, colour, 0, null, null);
            return;
        }

        RoundedBoxContour contour = RoundedBoxContour.FromRadii(bounds, radii);
        FillContour(context, contour, colour, context.PixelScale);
    }

    internal static void FillContour(IControlDrawingContext context, RoundedBoxContour contour, RgbaColor colour,
        double? pixelScale)
    {
        if (contour.IsEmpty) return;
        double topEnd = Math.Min(contour.Bounds.Bottom,
            contour.Bounds.Y + Math.Max(contour.TopLeft.Vertical, contour.TopRight.Vertical));
        double bottomStart = Math.Max(topEnd,
            contour.Bounds.Bottom - Math.Max(contour.BottomLeft.Vertical, contour.BottomRight.Vertical));
        DrawRows(context, contour, contour.Bounds.Y, topEnd, colour, pixelScale);
        if (bottomStart > topEnd && contour.TryGetHorizontalSpan((topEnd + bottomStart) / 2, out double left, out double right))
            context.FillRectangle(new LogicalBounds(left, topEnd, right - left, bottomStart - topEnd), colour);
        DrawRows(context, contour, bottomStart, contour.Bounds.Bottom, colour, pixelScale);
    }

    private static void DrawRows(IControlDrawingContext context, RoundedBoxContour contour,
        double start, double end, RgbaColor colour, double? pixelScale)
    {
        double scale = pixelScale.GetValueOrDefault();
        if (scale > 0 && double.IsFinite(scale))
        {
            int firstRow = FramePixelEdge.Round(start, scale), lastRow = FramePixelEdge.Round(end, scale);
            Span<double> leftEdges = stackalloc double[4];
            Span<double> rightEdges = stackalloc double[4];
            for (int row = firstRow; row < lastRow; row++)
            {
                for (int sample = 0; sample < 4; sample++)
                {
                    double y = (row + (sample + .5) / 4) / scale;
                    if (!contour.TryGetHorizontalSpan(y, out double left, out double right))
                    {
                        leftEdges[sample] = double.PositiveInfinity;
                        rightEdges[sample] = double.NegativeInfinity;
                        continue;
                    }
                    leftEdges[sample] = left * scale;
                    rightEdges[sample] = right * scale;
                }
                FillHorizontalSpan(context, row / scale, 1 / scale, scale, colour, leftEdges, rightEdges);
            }
            return;
        }
        for (double y = start; y < end;)
        {
            double height = Math.Min(1, end - y);
            if (contour.TryGetHorizontalSpan(y + height / 2, out double left, out double right))
                context.FillRectangle(new LogicalBounds(left, y, right - left, height), colour);
            y += height;
        }
    }

    internal static void FillHorizontalSpan(IControlDrawingContext context, double top, double height,
        double scale, RgbaColor colour, ReadOnlySpan<double> leftEdges,
        ReadOnlySpan<double> rightEdges, LogicalBounds? clip = null, double pixelOriginX = 0,
        bool requireEverySample = false)
    {
        if (!TryGetHorizontalSpanExtents(leftEdges, rightEdges,
                out int edgeStart, out int edgeEnd, out int fullStart, out int fullEnd,
                requireEverySample)) return;
        if (fullEnd > fullStart)
            FillClipped(context, new LogicalBounds(pixelOriginX + fullStart / scale, top,
                (fullEnd - fullStart) / scale, height), colour, clip);
        FillHorizontalBoundary(context, edgeStart, fullStart, top, height, scale, colour,
            leftEdges, rightEdges, clip, pixelOriginX);
        FillHorizontalBoundary(context, fullEnd, edgeEnd, top, height, scale, colour,
            leftEdges, rightEdges, clip, pixelOriginX);
    }

    internal static bool TryGetHorizontalSpanExtents(ReadOnlySpan<double> leftEdges,
        ReadOnlySpan<double> rightEdges, out int edgeStart, out int edgeEnd,
        out int fullStart, out int fullEnd, bool requireEverySample = false)
    {
        double minimumLeft = double.PositiveInfinity;
        double maximumRight = double.NegativeInfinity;
        double interiorLeft = double.NegativeInfinity;
        double interiorRight = double.PositiveInfinity;
        bool hasInvalidSample = false;
        for (int sample = 0; sample < leftEdges.Length; sample++)
        {
            if (!double.IsFinite(leftEdges[sample]) || !double.IsFinite(rightEdges[sample]) ||
                rightEdges[sample] <= leftEdges[sample])
            {
                hasInvalidSample = true;
                continue;
            }

            minimumLeft = Math.Min(minimumLeft, leftEdges[sample]);
            maximumRight = Math.Max(maximumRight, rightEdges[sample]);
            interiorLeft = Math.Max(interiorLeft, leftEdges[sample]);
            interiorRight = Math.Min(interiorRight, rightEdges[sample]);
        }

        if (minimumLeft == double.PositiveInfinity)
        {
            edgeStart = edgeEnd = fullStart = fullEnd = 0;
            return false;
        }

        edgeStart = (int)Math.Floor(minimumLeft);
        edgeEnd = (int)Math.Ceiling(maximumRight);
        if (requireEverySample && hasInvalidSample)
        {
            fullStart = fullEnd = edgeStart;
            return true;
        }

        fullStart = Math.Clamp((int)Math.Ceiling(interiorLeft), edgeStart, edgeEnd);
        fullEnd = Math.Clamp((int)Math.Floor(interiorRight), fullStart, edgeEnd);
        return true;
    }

    private static void FillHorizontalBoundary(IControlDrawingContext context, int first, int last,
        double top, double height, double scale, RgbaColor colour, ReadOnlySpan<double> leftEdges,
        ReadOnlySpan<double> rightEdges, LogicalBounds? clip, double pixelOriginX)
    {
        for (int pixel = first; pixel < last; pixel++)
        {
            double coverage = HorizontalCoverage(pixel, leftEdges, rightEdges);
            byte alpha = (byte)Math.Round(colour.A * coverage);
            if (alpha > 0)
                FillClipped(context, new LogicalBounds(pixelOriginX + pixel / scale, top, 1 / scale, height),
                    new RgbaColor(colour.R, colour.G, colour.B, alpha), clip);
        }
    }

    private static void FillClipped(IControlDrawingContext context, LogicalBounds bounds,
        RgbaColor colour, LogicalBounds? clip)
    {
        if (clip is { } area) bounds = bounds.Intersect(area);
        if (bounds.Width > 0 && bounds.Height > 0)
            context.FillRectangle(bounds, colour);
    }

    internal static double HorizontalCoverage(int pixel, ReadOnlySpan<double> leftEdges,
        ReadOnlySpan<double> rightEdges)
    {
        if (leftEdges.IsEmpty) return 0;
        double coveredWidth = 0;
        for (int sample = 0; sample < leftEdges.Length; sample++)
            coveredWidth += Math.Max(0, Math.Min(pixel + 1, rightEdges[sample]) -
                Math.Max(pixel, leftEdges[sample]));
        return Math.Clamp(coveredWidth / leftEdges.Length, 0, 1);
    }

    private static void DrawBorderRing(IControlDrawingContext context, RoundedBoxContour outer,
        RoundedBoxContour inner, CapturedBorderEdge leftEdge, CapturedBorderEdge topEdge,
        CapturedBorderEdge rightEdge, CapturedBorderEdge bottomEdge, bool drawCurves = true,
        LogicalBounds? topBorderOpening = null, LogicalBounds? clipBounds = null)
    {
        if (outer.IsEmpty) return;
        LogicalBounds visibleBounds = clipBounds?.Intersect(outer.Bounds) ?? outer.Bounds;
        if (visibleBounds.Width <= 0 || visibleBounds.Height <= 0) return;
        double leftWidth = Math.Max(0, inner.Bounds.X - outer.Bounds.X);
        double topWidth = Math.Max(0, inner.Bounds.Y - outer.Bounds.Y);
        double rightWidth = Math.Max(0, outer.Bounds.Right - inner.Bounds.Right);
        double bottomWidth = Math.Max(0, outer.Bounds.Bottom - inner.Bounds.Bottom);
        if (leftWidth == 0) leftEdge = leftEdge with { Width = 0, Colour = null };
        if (topWidth == 0) topEdge = topEdge with { Width = 0, Colour = null };
        if (rightWidth == 0) rightEdge = rightEdge with { Width = 0, Colour = null };
        if (bottomWidth == 0) bottomEdge = bottomEdge with { Width = 0, Colour = null };

        double outerTopEnd = outer.Bounds.Y + Math.Max(outer.TopLeft.Vertical, outer.TopRight.Vertical);
        double innerTopEnd = inner.Bounds.Y + Math.Max(inner.TopLeft.Vertical, inner.TopRight.Vertical);
        double outerBottomStart = outer.Bounds.Bottom - Math.Max(outer.BottomLeft.Vertical, outer.BottomRight.Vertical);
        double innerBottomStart = inner.Bounds.Bottom - Math.Max(inner.BottomLeft.Vertical, inner.BottomRight.Vertical);
        double middleTop = Math.Clamp(Math.Max(Math.Max(outerTopEnd, innerTopEnd), inner.Bounds.Y),
            outer.Bounds.Y, outer.Bounds.Bottom);
        double middleBottom = Math.Clamp(Math.Min(Math.Min(outerBottomStart, innerBottomStart), inner.Bounds.Bottom),
            middleTop, outer.Bounds.Bottom);

        if (drawCurves) DrawRows(outer.Bounds.Y, middleTop);
        DrawMiddle();
        if (drawCurves) DrawRows(middleBottom, outer.Bounds.Bottom);

        void DrawRows(double start, double end)
        {
            start = Math.Max(start, visibleBounds.Y);
            end = Math.Min(end, visibleBounds.Bottom);
            for (double y = start; y < end;)
            {
                double height = Math.Min(1, end - y);
                double centreY = y + height / 2;
                if (outer.TryGetHorizontalSpan(centreY, out double outerLeft, out double outerRight))
                {
                    bool hasInner = inner.TryGetHorizontalSpan(centreY, out double innerLeft, out double innerRight);
                    double topRatio = topWidth > 0 ? (centreY - outer.Bounds.Y) / topWidth : double.PositiveInfinity;
                    double bottomRatio = bottomWidth > 0 ? (outer.Bounds.Bottom - centreY) / bottomWidth : double.PositiveInfinity;
                    bool fromTop = topRatio <= bottomRatio;
                    double k = Math.Min(topRatio, bottomRatio);
                    double leftCut = outer.Bounds.X + leftWidth * k;
                    double rightCut = outer.Bounds.Right - rightWidth * k;
                    double rowTop = y, rowBottom = y + height;
                    if (leftCut <= rightCut)
                    {
                        PaintRingRange(outerLeft, outerRight, hasInner, innerLeft, innerRight,
                            double.NegativeInfinity, leftCut, leftEdge.Colour, rowTop, rowBottom);
                        if (fromTop && topBorderOpening is { } opening)
                        {
                            double openingLeft = outer.Bounds.X + opening.X;
                            double openingRight = outer.Bounds.X + opening.Right;
                            PaintRingRange(outerLeft, outerRight, hasInner, innerLeft, innerRight,
                                leftCut, Math.Min(rightCut, openingLeft), topEdge.Colour, rowTop, rowBottom);
                            PaintRingRange(outerLeft, outerRight, hasInner, innerLeft, innerRight,
                                Math.Max(leftCut, openingRight), rightCut, topEdge.Colour, rowTop, rowBottom);
                        }
                        else
                        {
                            PaintRingRange(outerLeft, outerRight, hasInner, innerLeft, innerRight,
                                leftCut, rightCut, fromTop ? topEdge.Colour : bottomEdge.Colour, rowTop, rowBottom);
                        }
                        PaintRingRange(outerLeft, outerRight, hasInner, innerLeft, innerRight,
                            rightCut, double.PositiveInfinity, rightEdge.Colour, rowTop, rowBottom);
                    }
                    else
                    {
                        double split = SideSplit(outer.Bounds.X, outer.Bounds.Width, leftWidth, rightWidth);
                        PaintRingRange(outerLeft, outerRight, hasInner, innerLeft, innerRight,
                            double.NegativeInfinity, split, leftEdge.Colour, rowTop, rowBottom);
                        PaintRingRange(outerLeft, outerRight, hasInner, innerLeft, innerRight,
                            split, double.PositiveInfinity, rightEdge.Colour, rowTop, rowBottom);
                    }
                }
                y += height;
            }
        }

        void DrawMiddle()
        {
            double visibleTop = Math.Max(middleTop, visibleBounds.Y);
            double visibleBottom = Math.Min(middleBottom, visibleBounds.Bottom);
            if (visibleBottom <= visibleTop) return;
            double centreY = (visibleTop + visibleBottom) / 2;
            if (!outer.TryGetHorizontalSpan(centreY, out double outerLeft, out double outerRight)) return;
            if (inner.TryGetHorizontalSpan(centreY, out double innerLeft, out double innerRight))
            {
                Fill(outerLeft, innerLeft, visibleTop, visibleBottom, leftEdge.Colour);
                Fill(innerRight, outerRight, visibleTop, visibleBottom, rightEdge.Colour);
            }
            else
            {
                double split = SideSplit(outer.Bounds.X, outer.Bounds.Width, leftWidth, rightWidth);
                Fill(outerLeft, split, visibleTop, visibleBottom, leftEdge.Colour);
                Fill(split, outerRight, visibleTop, visibleBottom, rightEdge.Colour);
            }
        }

        void PaintRingRange(double outerLeft, double outerRight, bool hasInner,
            double innerLeft, double innerRight, double start, double end,
            RgbaColor? colour, double rowTop, double rowBottom)
        {
            if (!hasInner)
            {
                Fill(Math.Max(outerLeft, start), Math.Min(outerRight, end), rowTop, rowBottom, colour);
                return;
            }
            Fill(Math.Max(outerLeft, start), Math.Min(innerLeft, end), rowTop, rowBottom, colour);
            Fill(Math.Max(innerRight, start), Math.Min(outerRight, end), rowTop, rowBottom, colour);
        }

        void Fill(double left, double right, double top, double bottom, RgbaColor? colour)
        {
            left = Math.Max(left, visibleBounds.X);
            right = Math.Min(right, visibleBounds.Right);
            top = Math.Max(top, visibleBounds.Y);
            bottom = Math.Min(bottom, visibleBounds.Bottom);
            if (colour is { } value && right > left && bottom > top)
                context.FillRectangle(new LogicalBounds(left, top, right - left, bottom - top), value);
        }
    }

    private static void DrawAntialiasedFrameCurves(IControlDrawingContext context, RoundedBoxContour outer,
        RoundedBoxContour inner, CapturedBorderEdge leftEdge, CapturedBorderEdge topEdge,
        CapturedBorderEdge rightEdge, CapturedBorderEdge bottomEdge, double scale,
        LogicalBounds? clipBounds = null)
    {
        LogicalBounds visibleBounds = clipBounds?.Intersect(outer.Bounds) ?? outer.Bounds;
        if (visibleBounds.Width <= 0 || visibleBounds.Height <= 0) return;
        double leftWidth = Math.Max(0, inner.Bounds.X - outer.Bounds.X);
        double topWidth = Math.Max(0, inner.Bounds.Y - outer.Bounds.Y);
        double rightWidth = Math.Max(0, outer.Bounds.Right - inner.Bounds.Right);
        double bottomWidth = Math.Max(0, outer.Bounds.Bottom - inner.Bounds.Bottom);
        if (leftWidth == 0) leftEdge = leftEdge with { Width = 0, Colour = null };
        if (topWidth == 0) topEdge = topEdge with { Width = 0, Colour = null };
        if (rightWidth == 0) rightEdge = rightEdge with { Width = 0, Colour = null };
        if (bottomWidth == 0) bottomEdge = bottomEdge with { Width = 0, Colour = null };
        double outerTopEnd = outer.Bounds.Y + Math.Max(outer.TopLeft.Vertical, outer.TopRight.Vertical);
        double innerTopEnd = inner.Bounds.Y + Math.Max(inner.TopLeft.Vertical, inner.TopRight.Vertical);
        double outerBottomStart = outer.Bounds.Bottom - Math.Max(outer.BottomLeft.Vertical, outer.BottomRight.Vertical);
        double innerBottomStart = inner.Bounds.Bottom - Math.Max(inner.BottomLeft.Vertical, inner.BottomRight.Vertical);
        double topEnd = Math.Clamp(Math.Max(Math.Max(outerTopEnd, innerTopEnd), inner.Bounds.Y),
            outer.Bounds.Y, outer.Bounds.Bottom);
        double bottomStart = Math.Clamp(Math.Min(Math.Min(outerBottomStart, innerBottomStart), inner.Bounds.Bottom),
            topEnd, outer.Bounds.Bottom);

        DrawRows(outer.Bounds.Y, topEnd);
        DrawRows(bottomStart, outer.Bounds.Bottom);

        void DrawRows(double start, double end)
        {
            start = Math.Max(start, visibleBounds.Y);
            end = Math.Min(end, visibleBounds.Bottom);
            if (end <= start) return;
            int firstRow = FramePixelEdge.Round(start, scale);
            int lastRow = FramePixelEdge.Round(end, scale);
            int firstPixel = FramePixelEdge.Round(Math.Max(outer.Bounds.X, visibleBounds.X), scale);
            int lastPixel = FramePixelEdge.Round(Math.Min(outer.Bounds.Right, visibleBounds.Right), scale);
            Span<int> intervalStarts = stackalloc int[8];
            Span<int> intervalEnds = stackalloc int[8];
            for (int row = firstRow; row < lastRow; row++)
            {
                int intervalCount = 0;
                for (int sample = 0; sample < 4; sample++)
                {
                    double sampleY = (row + (sample + 0.5) / 4) / scale;
                    if (!outer.TryGetHorizontalSpan(sampleY, out double outerLeft, out double outerRight)) continue;
                    bool hasInner = inner.TryGetHorizontalSpan(sampleY, out double innerLeft, out double innerRight);
                    if (!hasInner)
                        AddPixelInterval(intervalStarts, intervalEnds, ref intervalCount,
                            outerLeft, outerRight, scale, firstPixel, lastPixel);
                    else
                    {
                        AddPixelInterval(intervalStarts, intervalEnds, ref intervalCount,
                            outerLeft, Math.Min(innerLeft, outerRight), scale, firstPixel, lastPixel);
                        AddPixelInterval(intervalStarts, intervalEnds, ref intervalCount,
                            Math.Max(innerRight, outerLeft), outerRight, scale, firstPixel, lastPixel);
                    }
                }

                intervalCount = MergePixelIntervals(intervalStarts, intervalEnds, intervalCount);
                for (int interval = 0; interval < intervalCount; interval++)
                {
                    int runStart = -1;
                    RgbaColor runColour = default;
                    for (int pixel = intervalStarts[interval]; pixel < intervalEnds[interval]; pixel++)
                    {
                        double coverage = 0, red = 0, green = 0, blue = 0;
                        for (int sample = 0; sample < 4; sample++)
                        {
                            double sampleY = (row + (sample + 0.5) / 4) / scale;
                            AccumulateSample(outer, inner, sampleY, pixel, scale,
                                leftWidth, topWidth, rightWidth, bottomWidth,
                                leftEdge.Colour, topEdge.Colour, rightEdge.Colour, bottomEdge.Colour,
                                ref coverage, ref red, ref green, ref blue);
                        }

                        coverage /= 4;
                        if (coverage >= 0.999999)
                        {
                            var colour = new RgbaColor(ToByte(red / (coverage * 4)),
                                ToByte(green / (coverage * 4)), ToByte(blue / (coverage * 4)), byte.MaxValue);
                            if (runStart < 0)
                            {
                                runStart = pixel;
                                runColour = colour;
                            }
                            else if (runColour != colour)
                            {
                                FillSolidRun(runStart, pixel, row, runColour);
                                runStart = pixel;
                                runColour = colour;
                            }
                        }
                        else
                        {
                            if (runStart >= 0)
                            {
                                FillSolidRun(runStart, pixel, row, runColour);
                                runStart = -1;
                            }
                            if (coverage > 0)
                            {
                                var colour = new RgbaColor(ToByte(red / (coverage * 4)),
                                    ToByte(green / (coverage * 4)), ToByte(blue / (coverage * 4)),
                                    ToByte(coverage * 255));
                                context.FillRectangle(new LogicalBounds(pixel / scale, row / scale,
                                    1 / scale, 1 / scale), colour);
                            }
                        }
                    }
                    if (runStart >= 0) FillSolidRun(runStart, intervalEnds[interval], row, runColour);
                }
            }
        }

        void FillSolidRun(int from, int to, int row, RgbaColor colour)
        {
            if (to <= from) return;
            context.FillRectangle(new LogicalBounds(from / scale, row / scale,
                (to - from) / scale, 1 / scale), colour);
        }
    }

    private static void AddPixelInterval(Span<int> starts, Span<int> ends, ref int count,
        double left, double right, double scale, int minPixel, int maxPixel)
    {
        if (right <= left) return;
        double startPosition = left * scale;
        double endPosition = right * scale;
        if (double.IsNaN(startPosition) || double.IsNaN(endPosition)) return;
        int start = checked((int)Math.Floor(Math.Clamp(startPosition, minPixel, maxPixel)));
        int end = checked((int)Math.Ceiling(Math.Clamp(endPosition, minPixel, maxPixel)));
        if (end <= start) return;
        starts[count] = start;
        ends[count] = end;
        count++;
    }

    private static int MergePixelIntervals(Span<int> starts, Span<int> ends, int count)
    {
        for (int i = 1; i < count; i++)
        {
            int start = starts[i], end = ends[i], j = i;
            while (j > 0 && starts[j - 1] > start)
            {
                starts[j] = starts[j - 1];
                ends[j] = ends[j - 1];
                j--;
            }
            starts[j] = start;
            ends[j] = end;
        }

        if (count == 0) return 0;
        int merged = 0;
        for (int i = 1; i < count; i++)
        {
            if (starts[i] <= ends[merged]) ends[merged] = Math.Max(ends[merged], ends[i]);
            else
            {
                merged++;
                starts[merged] = starts[i];
                ends[merged] = ends[i];
            }
        }
        return merged + 1;
    }

    private static void AccumulateSample(RoundedBoxContour outer, RoundedBoxContour inner,
        double y, int pixel, double scale, double leftWidth, double topWidth,
        double rightWidth, double bottomWidth, RgbaColor? leftColour, RgbaColor? topColour,
        RgbaColor? rightColour, RgbaColor? bottomColour,
        ref double coverage, ref double red, ref double green, ref double blue)
    {
        if (!outer.TryGetHorizontalSpan(y, out double outerLeft, out double outerRight)) return;
        bool hasInner = inner.TryGetHorizontalSpan(y, out double innerLeft, out double innerRight);
        double topRatio = topWidth > 0 ? (y - outer.Bounds.Y) / topWidth : double.PositiveInfinity;
        double bottomRatio = bottomWidth > 0 ? (outer.Bounds.Bottom - y) / bottomWidth : double.PositiveInfinity;
        bool fromTop = topRatio <= bottomRatio;
        double k = Math.Min(topRatio, bottomRatio);
        double leftCut = outer.Bounds.X + leftWidth * k;
        double rightCut = outer.Bounds.Right - rightWidth * k;
        if (leftCut <= rightCut)
        {
            AccumulateRingRange(outerLeft, outerRight, hasInner, innerLeft, innerRight,
                double.NegativeInfinity, leftCut, leftColour, pixel, scale, ref coverage, ref red, ref green, ref blue);
            AccumulateRingRange(outerLeft, outerRight, hasInner, innerLeft, innerRight,
                leftCut, rightCut, fromTop ? topColour : bottomColour, pixel, scale, ref coverage, ref red, ref green, ref blue);
            AccumulateRingRange(outerLeft, outerRight, hasInner, innerLeft, innerRight,
                rightCut, double.PositiveInfinity, rightColour, pixel, scale, ref coverage, ref red, ref green, ref blue);
        }
        else
        {
            double split = SideSplit(outer.Bounds.X, outer.Bounds.Width, leftWidth, rightWidth);
            AccumulateRingRange(outerLeft, outerRight, hasInner, innerLeft, innerRight,
                double.NegativeInfinity, split, leftColour, pixel, scale, ref coverage, ref red, ref green, ref blue);
            AccumulateRingRange(outerLeft, outerRight, hasInner, innerLeft, innerRight,
                split, double.PositiveInfinity, rightColour, pixel, scale, ref coverage, ref red, ref green, ref blue);
        }
    }

    private static void AccumulateRingRange(double outerLeft, double outerRight, bool hasInner,
        double innerLeft, double innerRight, double start, double end, RgbaColor? colour,
        int pixel, double scale, ref double coverage, ref double red, ref double green, ref double blue)
    {
        if (colour is not { } value) return;
        double left = Math.Max(outerLeft, start);
        double right = Math.Min(outerRight, end);
        if (hasInner)
        {
            AccumulateSpan(left, Math.Min(innerLeft, right), value, pixel, scale,
                ref coverage, ref red, ref green, ref blue);
            AccumulateSpan(Math.Max(innerRight, left), right, value, pixel, scale,
                ref coverage, ref red, ref green, ref blue);
        }
        else AccumulateSpan(left, right, value, pixel, scale,
            ref coverage, ref red, ref green, ref blue);
    }

    private static void AccumulateSpan(double from, double to, RgbaColor colour, int pixel, double scale,
        ref double coverage, ref double red, ref double green, ref double blue)
    {
        if (to <= from) return;
        double overlap = Math.Max(0, Math.Min(pixel + 1, to * scale) - Math.Max(pixel, from * scale));
        if (overlap <= 0) return;
        double alphaCoverage = overlap * colour.A / 255d;
        coverage += alphaCoverage;
        red += colour.R * alphaCoverage;
        green += colour.G * alphaCoverage;
        blue += colour.B * alphaCoverage;
    }

    private static byte ToByte(double value) => (byte)Math.Clamp((int)Math.Round(value), 0, byte.MaxValue);

    private static double SideSplit(double x, double width, double left, double right) =>
        left + right > 0 ? x + width * left / (left + right) : x + width / 2;
}
