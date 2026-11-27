using Gubb.Layout;

namespace Gubb.Controls;

internal static class CheckMarkerGeometry
{
    internal static LogicalBounds FirstCellContentSlot(LogicalBounds rowContentBounds, double firstCellWidth)
    {
        double cellWidth = Math.Min(Math.Max(0, rowContentBounds.Width), Math.Max(0, firstCellWidth));
        double left = Math.Min(cellWidth, 4);
        double right = Math.Min(Math.Max(0, cellWidth - left), 4);
        return new LogicalBounds(rowContentBounds.X + left, rowContentBounds.Y + 4,
            Math.Max(0, cellWidth - left - right), Math.Max(0, rowContentBounds.Height - 8));
    }

    internal static LogicalBounds Bounds(LogicalBounds contentBounds)
    {
        double side = Math.Min(20, Math.Max(0, Math.Min(contentBounds.Width, contentBounds.Height)));
        return new LogicalBounds(contentBounds.X, contentBounds.Y, side, side);
    }

    internal static double SlotWidth(double contentWidth) => Math.Min(24, Math.Max(0, contentWidth));
}
