using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;

namespace Gubb.Controls;

public partial class TreeView
{
    internal override ControlDrawing? CaptureCompletedLayoutDrawing(BlockLayoutResult layout, LogicalBounds contentBounds,
        out LogicalBounds clip)
    {
        clip = default;
        if (!layout.TryGetClip(_viewport, out clip))
            return null;
        LogicalBounds viewportClip = clip;
        if (
            (TryGetEffectiveStyle(StyleProperties.TreeViewBranchLineColor, out EffectiveStyle<RgbColor?> colourStyle)
                ? colourStyle.Value : StyleProperties.TreeViewBranchLineColor.InitialValue) is not { } colour)
            return null;

        RgbColor? halo = TryGetEffectiveStyle(StyleProperties.TreeViewBranchHaloColor, out EffectiveStyle<RgbColor?> haloStyle)
            ? haloStyle.Value : StyleProperties.TreeViewBranchHaloColor.InitialValue;
        double lineWidth = TryGetEffectiveStyle(StyleProperties.TreeViewBranchLineWidth, out EffectiveStyle<double> widthStyle)
            ? widthStyle.Value : StyleProperties.TreeViewBranchLineWidth.InitialValue;
        double haloExtraWidth = TryGetEffectiveStyle(StyleProperties.TreeViewBranchHaloExtraWidth, out EffectiveStyle<double> haloWidthStyle)
            ? haloWidthStyle.Value : StyleProperties.TreeViewBranchHaloExtraWidth.InitialValue;
        if (lineWidth <= 0) return null;
        var cores = new List<LogicalBounds>();
        var halos = new List<LogicalBounds>();

        foreach (TreeNode parent in _nodes)
            Add(parent);

        return cores.Count == 0 ? null : new TreeViewBranchGuidesDrawing(cores.ToArray(), halos.ToArray(), colour, halo);

        void Add(TreeNode parent)
        {
            if (!parent.RawExpanded || parent.MutableNodes.Count == 0 || !_visuals.TryGetValue(parent, out NodeVisuals? parentVisual) ||
                !layout.TryGetDisplayBounds(parentVisual.Group, out LayoutBox groupBox) ||
                !groupBox.BorderBox.Intersects(viewportClip)) return;

            int firstIndex = -1;
            LogicalBounds first = default;
            for (int index = 0; index < parent.MutableNodes.Count; index++)
            {
                if (!TryGetRow(index, out first)) continue;
                firstIndex = index;
                break;
            }
            if (firstIndex < 0) return;

            int lastIndex = firstIndex;
            LogicalBounds last = first;
            for (int index = parent.MutableNodes.Count - 1; index > firstIndex; index--)
            {
                if (!TryGetRow(index, out LogicalBounds candidate)) continue;
                last = candidate;
                lastIndex = index;
                break;
            }

            double gutterLeft = groupBox.BorderBox.X;
            double gutterRight = first.X;
            double gutterWidth = gutterRight - gutterLeft;
            if (gutterWidth <= 0) return;
            double trunkX = (gutterLeft + gutterRight) / 2;
            double startY = groupBox.BorderBox.Y;
            double endY = last.Y + last.Height / 2;
            if (endY <= startY) return;

            AddVertical(trunkX, startY, endY, gutterLeft, gutterRight, lineWidth);
            AddHorizontal(trunkX, first.X, first.Y + first.Height / 2, gutterLeft, gutterRight, lineWidth);
            for (int index = firstIndex + 1; index < lastIndex; index++)
            {
                if (!TryGetRow(index, out LogicalBounds row)) continue;
                AddHorizontal(trunkX, row.X, row.Y + row.Height / 2, gutterLeft, gutterRight, lineWidth);
            }
            if (lastIndex != firstIndex)
                AddHorizontal(trunkX, last.X, last.Y + last.Height / 2, gutterLeft, gutterRight, lineWidth);
            foreach (TreeNode child in parent.MutableNodes)
                Add(child);

            bool TryGetRow(int index, out LogicalBounds bounds)
            {
                TreeNode child = parent.MutableNodes[index];
                if (_visuals.TryGetValue(child, out NodeVisuals? childVisual) &&
                    layout.TryGetDisplayBounds(childVisual.Buttons, out LayoutBox headerBox))
                {
                    bounds = headerBox.BorderBox;
                    return true;
                }
                bounds = default;
                return false;
            }
        }

        void AddVertical(double x, double top, double bottom, double left, double right, double width)
        {
            double coreWidth = Math.Min(width, right - left);
            double haloWidth = Math.Min(width + haloExtraWidth, right - left);
            AddRectangle(new LogicalBounds(x - coreWidth / 2 - contentBounds.X, top - contentBounds.Y,
                coreWidth, bottom - top), cores);
            if (halo is not null)
                AddRectangle(new LogicalBounds(x - haloWidth / 2 - contentBounds.X, top - contentBounds.Y,
                    haloWidth, bottom - top), halos);
        }

        void AddHorizontal(double from, double to, double y, double left, double right, double width)
        {
            double x = Math.Clamp(Math.Min(from, to), left, right);
            double end = Math.Clamp(Math.Max(from, to), left, right);
            if (end <= x) return;
            double coreHeight = Math.Min(width, right - left);
            double haloHeight = Math.Min(width + haloExtraWidth, right - left);
            AddRectangle(new LogicalBounds(x - contentBounds.X, y - coreHeight / 2 - contentBounds.Y,
                end - x, coreHeight), cores);
            if (halo is not null)
                AddRectangle(new LogicalBounds(x - contentBounds.X, y - haloHeight / 2 - contentBounds.Y,
                    end - x, haloHeight), halos);
        }

        void AddRectangle(LogicalBounds localBounds, List<LogicalBounds> destination)
        {
            var worldBounds = new LogicalBounds(localBounds.X + contentBounds.X, localBounds.Y + contentBounds.Y,
                localBounds.Width, localBounds.Height);
            if (worldBounds.Intersects(viewportClip)) destination.Add(localBounds);
        }
    }
}
