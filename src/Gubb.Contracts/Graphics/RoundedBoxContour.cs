using Gubb.Controls;

namespace Gubb.Drawing;

internal readonly record struct BorderRadii
{
    internal BorderRadii(double radius)
        : this(radius, radius, radius, radius)
    {
    }

    internal BorderRadii(double topLeft, double topRight, double bottomRight, double bottomLeft)
    {
        Validate(topLeft, nameof(topLeft));
        Validate(topRight, nameof(topRight));
        Validate(bottomRight, nameof(bottomRight));
        Validate(bottomLeft, nameof(bottomLeft));

        TopLeft = topLeft;
        TopRight = topRight;
        BottomRight = bottomRight;
        BottomLeft = bottomLeft;
    }

    internal double TopLeft { get; }
    internal double TopRight { get; }
    internal double BottomRight { get; }
    internal double BottomLeft { get; }

    internal bool IsUniform => TopLeft == TopRight && TopLeft == BottomRight && TopLeft == BottomLeft;
    internal bool IsRounded => TopLeft > 0 || TopRight > 0 || BottomRight > 0 || BottomLeft > 0;

    private static void Validate(double radius, string name)
    {
        if (!double.IsFinite(radius) || radius < 0)
            throw new ArgumentOutOfRangeException(name, "Corner radii must be finite and non-negative.");
    }
}

internal readonly record struct RoundedCornerRadii
{
    internal RoundedCornerRadii(double horizontal, double vertical)
    {
        if (!double.IsFinite(horizontal) || horizontal < 0 || !double.IsFinite(vertical) || vertical < 0)
            throw new ArgumentOutOfRangeException(nameof(horizontal), "Corner radii must be finite and non-negative.");
        Horizontal = horizontal;
        Vertical = vertical;
    }

    internal double Horizontal { get; }
    internal double Vertical { get; }
}

// The resolved outline shared by capture, clipping, and drawing. Coordinates use the same
// logical space as Bounds; each corner keeps its independent elliptical radii.
internal readonly record struct RoundedBoxContour
{
    internal RoundedBoxContour(LogicalBounds bounds, RoundedCornerRadii topLeft,
        RoundedCornerRadii topRight, RoundedCornerRadii bottomRight, RoundedCornerRadii bottomLeft)
    {
        Bounds = bounds;
        TopLeft = topLeft;
        TopRight = topRight;
        BottomRight = bottomRight;
        BottomLeft = bottomLeft;
    }

    internal LogicalBounds Bounds { get; init; }
    internal RoundedCornerRadii TopLeft { get; init; }
    internal RoundedCornerRadii TopRight { get; init; }
    internal RoundedCornerRadii BottomRight { get; init; }
    internal RoundedCornerRadii BottomLeft { get; init; }
    internal bool IsEmpty => Bounds.Width <= 0 || Bounds.Height <= 0;
    internal bool IsRounded => TopLeft.Horizontal > 0 || TopLeft.Vertical > 0 ||
        TopRight.Horizontal > 0 || TopRight.Vertical > 0 || BottomRight.Horizontal > 0 ||
        BottomRight.Vertical > 0 || BottomLeft.Horizontal > 0 || BottomLeft.Vertical > 0;

    internal static RoundedBoxContour FromUniformRadius(LogicalBounds bounds, double radius)
    {
        if (!double.IsFinite(radius) || radius < 0) throw new ArgumentOutOfRangeException(nameof(radius));
        double normalised = Math.Min(radius, Math.Min(bounds.Width, bounds.Height) / 2);
        var corner = new RoundedCornerRadii(normalised, normalised);
        return new RoundedBoxContour(bounds, corner, corner, corner, corner);
    }

    internal static RoundedBoxContour FromRadii(LogicalBounds bounds, BorderRadii radii)
    {
        if (radii.IsUniform) return FromUniformRadius(bounds, radii.TopLeft);

        return new RoundedBoxContour(bounds,
            new RoundedCornerRadii(radii.TopLeft, radii.TopLeft),
            new RoundedCornerRadii(radii.TopRight, radii.TopRight),
            new RoundedCornerRadii(radii.BottomRight, radii.BottomRight),
            new RoundedCornerRadii(radii.BottomLeft, radii.BottomLeft)).NormaliseOverlaps();
    }

    internal RoundedBoxContour Translate(double x, double y)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y)) throw new ArgumentOutOfRangeException(nameof(x));
        return this with { Bounds = new LogicalBounds(Bounds.X + x, Bounds.Y + y, Bounds.Width, Bounds.Height) };
    }

    internal RoundedBoxContour Map(DisplayTransform transform)
    {
        double scaleX = Math.Abs(transform.ScaleX);
        double scaleY = Math.Abs(transform.ScaleY);
        RoundedCornerRadii topLeft = TopLeft;
        RoundedCornerRadii topRight = TopRight;
        RoundedCornerRadii bottomRight = BottomRight;
        RoundedCornerRadii bottomLeft = BottomLeft;
        RoundedCornerRadii MapCorner(bool left, bool top)
        {
            bool sourceLeft = transform.ScaleX < 0 ? !left : left;
            bool sourceTop = transform.ScaleY < 0 ? !top : top;
            RoundedCornerRadii source = sourceTop
                ? sourceLeft ? topLeft : topRight
                : sourceLeft ? bottomLeft : bottomRight;
            return new RoundedCornerRadii(source.Horizontal * scaleX, source.Vertical * scaleY);
        }

        return new RoundedBoxContour(transform.Map(Bounds),
            MapCorner(left: true, top: true), MapCorner(left: false, top: true),
            MapCorner(left: false, top: false), MapCorner(left: true, top: false));
    }

    internal RoundedBoxContour Inset(double left, double top, double right, double bottom)
    {
        left = ClampInset(left, Bounds.Width);
        right = ClampInset(right, Bounds.Width - left);
        top = ClampInset(top, Bounds.Height);
        bottom = ClampInset(bottom, Bounds.Height - top);
        var inset = new RoundedBoxContour(
            new LogicalBounds(Bounds.X + left, Bounds.Y + top,
                Bounds.Width - left - right, Bounds.Height - top - bottom),
            new(Math.Max(0, TopLeft.Horizontal - left), Math.Max(0, TopLeft.Vertical - top)),
            new(Math.Max(0, TopRight.Horizontal - right), Math.Max(0, TopRight.Vertical - top)),
            new(Math.Max(0, BottomRight.Horizontal - right), Math.Max(0, BottomRight.Vertical - bottom)),
            new(Math.Max(0, BottomLeft.Horizontal - left), Math.Max(0, BottomLeft.Vertical - bottom)));
        return inset.NormaliseOverlaps();
    }

    internal RoundedBoxContour NormaliseOverlaps()
    {
        if (Bounds.Width <= 0 || Bounds.Height <= 0) return this;
        double factor = 1;
        factor = Limit(Bounds.Width, TopLeft.Horizontal + TopRight.Horizontal, factor);
        factor = Limit(Bounds.Width, BottomLeft.Horizontal + BottomRight.Horizontal, factor);
        factor = Limit(Bounds.Height, TopLeft.Vertical + BottomLeft.Vertical, factor);
        factor = Limit(Bounds.Height, TopRight.Vertical + BottomRight.Vertical, factor);
        if (factor >= 1) return this;
        return this with
        {
            TopLeft = Scale(TopLeft, factor), TopRight = Scale(TopRight, factor),
            BottomRight = Scale(BottomRight, factor), BottomLeft = Scale(BottomLeft, factor)
        };

        static double Limit(double extent, double sum, double current) => sum > extent && sum > 0
            ? Math.Min(current, extent / sum) : current;
        static RoundedCornerRadii Scale(RoundedCornerRadii value, double scale) =>
            new(value.Horizontal * scale, value.Vertical * scale);
    }

    // Returns the horizontal cross-section at a logical y coordinate. The straight middle
    // naturally returns the same span, allowing callers to coalesce it into one rectangle.
    internal bool TryGetHorizontalSpan(double y, out double left, out double right)
    {
        left = right = 0;
        if (IsEmpty || !double.IsFinite(y) || y < Bounds.Y || y >= Bounds.Bottom) return false;
        RoundedCornerRadii start = y < Bounds.Y + TopLeft.Vertical ? TopLeft : BottomLeft;
        RoundedCornerRadii end = y < Bounds.Y + TopRight.Vertical ? TopRight : BottomRight;
        double leftInset = EllipseInset(start, y < Bounds.Y + TopLeft.Vertical
            ? y - Bounds.Y : Bounds.Bottom - y);
        double rightInset = EllipseInset(end, y < Bounds.Y + TopRight.Vertical
            ? y - Bounds.Y : Bounds.Bottom - y);
        left = Bounds.X + leftInset;
        right = Bounds.Right - rightInset;
        return right > left;

        static double EllipseInset(RoundedCornerRadii radii, double distanceFromEdge)
        {
            if (radii.Horizontal <= 0 || radii.Vertical <= 0 || distanceFromEdge >= radii.Vertical) return 0;
            double ratio = Math.Clamp((radii.Vertical - distanceFromEdge) / radii.Vertical, 0, 1);
            return radii.Horizontal * (1 - Math.Sqrt(Math.Max(0, 1 - ratio * ratio)));
        }
    }

    private static double ClampInset(double value, double extent)
    {
        if (!double.IsFinite(value) || value < 0) throw new ArgumentOutOfRangeException(nameof(value));
        return Math.Min(value, extent);
    }
}
