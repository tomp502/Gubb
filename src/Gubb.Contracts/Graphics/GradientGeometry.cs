using Gubb.Controls;
using Gubb.Styling;

namespace Gubb.Drawing;

internal readonly struct GradientGeometry
{
    internal bool IsRadial { get; }
    internal double CentreX { get; }
    internal double CentreY { get; }
    internal double DirectionX { get; }
    internal double DirectionY { get; }
    internal double ProjectionExtent { get; }
    internal double RadiusX { get; }
    internal double RadiusY { get; }

    internal GradientGeometry(CssGradient gradient, LogicalBounds bounds)
    {
        IsRadial = gradient.Kind is CssGradientKind.Circle or CssGradientKind.Ellipse;
        CentreX = bounds.X + bounds.Width * (IsRadial ? gradient.CentreX : .5);
        CentreY = bounds.Y + bounds.Height * (IsRadial ? gradient.CentreY : .5);

        if (IsRadial)
        {
            double farthestX = Math.Max(Math.Abs(CentreX - bounds.X), Math.Abs(bounds.Right - CentreX));
            double farthestY = Math.Max(Math.Abs(CentreY - bounds.Y), Math.Abs(bounds.Bottom - CentreY));
            if (gradient.Kind == CssGradientKind.Circle)
            {
                RadiusX = RadiusY = Math.Sqrt(farthestX * farthestX + farthestY * farthestY);
            }
            else
            {
                RadiusX = Math.Sqrt(2) * farthestX;
                RadiusY = Math.Sqrt(2) * farthestY;
            }

            return;
        }

        (DirectionX, DirectionY) = gradient.Kind switch
        {
            CssGradientKind.Linear => Direction(gradient.AngleDegrees),
            CssGradientKind.ToTopLeft => (-bounds.Height, -bounds.Width),
            CssGradientKind.ToTopRight => (bounds.Height, -bounds.Width),
            CssGradientKind.ToBottomRight => (bounds.Height, bounds.Width),
            CssGradientKind.ToBottomLeft => (-bounds.Height, bounds.Width),
            _ => (0, 0)
        };
        ProjectionExtent = bounds.Width * Math.Abs(DirectionX) + bounds.Height * Math.Abs(DirectionY);
    }

    internal double Position(double x, double y)
    {
        return PositionFromYContribution(x, YContribution(y));
    }

    internal double YContribution(double y)
    {
        if (IsRadial)
        {
            double dy = (y - CentreY) / RadiusY;
            return dy * dy;
        }

        return (y - CentreY) * DirectionY;
    }

    internal double PositionFromYContribution(double x, double yContribution)
    {
        if (IsRadial)
        {
            if (RadiusX <= 0 || RadiusY <= 0) return 0;
            double dx = (x - CentreX) / RadiusX;
            return Math.Sqrt(dx * dx + yContribution);
        }

        if (ProjectionExtent <= 0 || !double.IsFinite(ProjectionExtent)) return 0;
        double projection = (x - CentreX) * DirectionX + yContribution;
        return .5 + projection / ProjectionExtent;
    }

    private static (double X, double Y) Direction(double angleDegrees)
    {
        if (angleDegrees == 90) return (1, 0);
        if (angleDegrees == 270) return (-1, 0);

        double angle = angleDegrees * Math.PI / 180;
        return (Math.Sin(angle), -Math.Cos(angle));
    }
}
