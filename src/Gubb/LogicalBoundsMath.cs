using Gubb.Controls;

namespace Gubb;

internal static class LogicalBoundsMath
{
    internal static LogicalBounds ExpandFinite(LogicalBounds bounds, double x, double y)
    {
        static double Edge(double value, double amount, bool subtract)
        {
            double result = subtract ? value - amount : value + amount;
            if (double.IsFinite(result)) return result;
            return subtract ? -double.MaxValue : double.MaxValue;
        }

        static double LimitMargin(double start, double end, double amount)
        {
            if (!double.IsFinite(amount) || amount <= 0) return 0;
            double extent = end - start;
            if (!double.IsFinite(extent)) return 0;
            return Math.Min(amount, Math.Max(0, (double.MaxValue - extent) / 2));
        }

        double horizontalMargin = LimitMargin(bounds.X, bounds.Right, x);
        double verticalMargin = LimitMargin(bounds.Y, bounds.Bottom, y);
        double left = Edge(bounds.X, horizontalMargin, subtract: true);
        double top = Edge(bounds.Y, verticalMargin, subtract: true);
        double right = Edge(bounds.Right, horizontalMargin, subtract: false);
        double bottom = Edge(bounds.Bottom, verticalMargin, subtract: false);
        return new(left, top, right - left, bottom - top);
    }
}
