using Gubb.Layout;
using Gubb.Styling;

namespace Gubb.Controls;

internal static class CheckMarkerGeometry
{
    internal static bool IsPointerOverMarker(ControlCoordinator coordinator, Control control,
        double hostX, double hostY) =>
        coordinator.TryGetSourcePointerForOwner(control, hostX, hostY, out double sourceX, out double sourceY) &&
        Bounds(coordinator.GetContentBounds(control)).Contains(sourceX, sourceY);

    internal static LogicalBounds FirstCellContentSlot(LogicalBounds rowContentBounds, double firstCellWidth,
        ListViewCellInsets insets)
    {
        double cellWidth = Math.Min(Math.Max(0, rowContentBounds.Width), Math.Max(0, firstCellWidth));
        double left = Math.Min(cellWidth, insets.Left);
        double right = Math.Min(Math.Max(0, cellWidth - left), insets.Right);
        double top = Math.Min(rowContentBounds.Height, insets.Top);
        double bottom = Math.Min(Math.Max(0, rowContentBounds.Height - top), insets.Bottom);
        return new LogicalBounds(rowContentBounds.X + left, rowContentBounds.Y + top,
            Math.Max(0, cellWidth - left - right), Math.Max(0, rowContentBounds.Height - top - bottom));
    }

    internal static LogicalBounds Bounds(LogicalBounds contentBounds)
    {
        double side = Math.Min(20, Math.Max(0, Math.Min(contentBounds.Width, contentBounds.Height)));
        return new LogicalBounds(contentBounds.X, contentBounds.Y + (contentBounds.Height - side) / 2, side, side);
    }

    internal static double SlotWidth(double contentWidth) => Math.Min(24, Math.Max(0, contentWidth));
}
