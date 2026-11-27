using Gubb.Controls;
using Gubb.Layout;
using Gubb.Testing.Protocol;
using Gubb.Ui;

namespace Gubb.Hosting;

public sealed partial class UiWindow
{
    private TestingObservation ObserveTestingTreeViewAction(TestingWindow window, TestingElement element,
        UiElement found, TestingRequest request, ControlCoordinator coordinator, LogicalBounds viewport,
        UiNativeInputFacts facts, bool surfaceVisible, bool inputBlocked, TestingWaylandObservation? wayland)
    {
        if (window.Host != "Win32")
            return TreeActionResult("unsupported", "Exact TreeView row input is currently supported only by the Win32 test driver.");
        if (found is not TreeView tree)
            return TreeActionResult("unsupported", "The requested runtime ID is not a TreeView.");

        TestingTreeViewActionTarget target = request.TreeViewActionTarget!;
        TreeNode? node = ResolveUniqueLeaf(tree, target.Path, out string? pathFailure);
        Button? caption = node is null ? null : tree.Caption(node);
        if (pathFailure is not null || node is null || caption is null)
            return TreeActionResult(pathFailure == "ambiguous" ? "ambiguous" : "stale",
                pathFailure ?? "The exact TreeView leaf row no longer resolves.");

        long treeIdentity = TestingIdentity(tree);
        long captionIdentity = TestingIdentity(caption);
        bool initial = target.TreeIdentity == 0 && target.TreeAttachment == 0 && target.Revision == 0 &&
            target.CaptionIdentity == 0 && target.CaptionAttachment == 0 &&
            target.ExpectedGeometry is null && target.X is null && target.Y is null;
        if (!initial && (target.TreeIdentity != treeIdentity || target.TreeAttachment != tree.AttachmentVersion ||
            target.Revision != tree.Revision || target.CaptionIdentity != captionIdentity ||
            target.CaptionAttachment != caption.AttachmentVersion))
            return TreeActionResult("stale", "The TreeView or exact file row was replaced, detached or revised.");

        TestingTreeViewActionGeometry? geometry = GetTreeViewActionGeometry(coordinator, caption, viewport,
            target.X, target.Y, inputBlocked);
        string? refusal = null;
        if (!ControlEnabledState.IsEnabled(tree) || tree.IsDisposed || tree.IsDetaching || caption.IsDisposed || caption.IsDetaching ||
            !caption.IsAttached || !tree.Owns(node) ||
            !tree.IsCurrentFocusCaption(caption, node) || !IsVisibleForTesting(tree) || !IsVisibleForTesting(caption))
            refusal = "The exact TreeView row is detached or hidden.";
        else if (!CanAdmitTestingTreeViewAction(tree, coordinator, facts, surfaceVisible, inputBlocked))
            refusal = "The Win32 input route is blocked or another control owns input.";
        else if (geometry is null)
            refusal = "The exact TreeView file row has no completed visible hit geometry.";
        else if (!initial && (target.ExpectedGeometry is null || !SameTreeViewActionGeometry(target.ExpectedGeometry, geometry) ||
            target.X != geometry.HitX || target.Y != geometry.HitY))
            refusal = "The exact TreeView row geometry or hit point changed.";

        var state = new TestingTreeViewActionState(treeIdentity, tree.AttachmentVersion, tree.Revision,
            Array.AsReadOnly(target.Path.ToArray()), captionIdentity, caption.AttachmentVersion,
            geometry, refusal is null, refusal);
        return new TestingObservation("ok", window, element)
        {
            TreeViewAction = state,
            TreeViewActionProtocol = TestingProtocol.TreeViewActionProtocolName,
            Wayland = wayland
        };

        TestingObservation TreeActionResult(string status, string detail) => new(status, window, element, detail)
        {
            TreeViewActionProtocol = TestingProtocol.TreeViewActionProtocolName,
            Wayland = wayland
        };
    }

    private TestingTreeViewActionGeometry? GetTreeViewActionGeometry(ControlCoordinator coordinator, Button caption,
        LogicalBounds viewport, double? requestedX, double? requestedY, bool inputBlocked)
    {
        if (!coordinator.TryGetDisplayPlacement(caption, out LogicalBounds bounds, out LogicalBounds clip,
            completedLayoutOnly: true)) return null;
        LogicalBounds visible = bounds.Intersect(clip).Intersect(viewport);
        if (visible.Width <= 0 || visible.Height <= 0 || visible != bounds) return null;

        (double X, double Y)? hit = null;
        bool TryHit(double x, double y)
        {
            if (!visible.Contains(x, y) || !coordinator.TryGetActualHitPlacement(x, y,
                out Control? actual, out _, out _, out _, completedLayoutOnly: true) ||
                !ReferenceEquals(actual, caption)) return false;
            hit = (x, y);
            return true;
        }

        if (!inputBlocked)
        {
            if (requestedX is double x && requestedY is double y) _ = TryHit(x, y);
            else
            {
                foreach (double fy in TestingHitFractions)
                foreach (double fx in TestingHitFractions)
                    if (TryHit(visible.X + visible.Width * fx, visible.Y + visible.Height * fy)) goto FoundHit;
            }
        }
        FoundHit:
        if (hit is not { } point) return null;
        return new TestingTreeViewActionGeometry(bounds.X, bounds.Y, bounds.Width, bounds.Height,
            visible.X, visible.Y, visible.Width, visible.Height, point.X, point.Y, _interactionGeometryRevision);
    }

    private bool CanAdmitTestingTreeViewAction(TreeView tree, ControlCoordinator coordinator,
        UiNativeInputFacts facts, bool surfaceVisible, bool inputBlocked) =>
        tree.IsEnabled && !tree.IsDisposed && !tree.IsDetaching && _state == UiWindowState.Open &&
        surfaceVisible && !inputBlocked && !_checkingClose && !_interactionsStopped && _nativeClosing is null &&
        facts.HostAlive && facts.Active && !facts.NativeGestureActive && !facts.NativeInputBlocked &&
        !coordinator.HasInputOwner;

    private static bool SameTreeViewActionGeometry(TestingTreeViewActionGeometry first,
        TestingTreeViewActionGeometry? second) => second is not null &&
        first.Left == second.Left && first.Top == second.Top && first.Width == second.Width && first.Height == second.Height &&
        first.ClipLeft == second.ClipLeft && first.ClipTop == second.ClipTop &&
        first.ClipWidth == second.ClipWidth && first.ClipHeight == second.ClipHeight &&
        first.HitX == second.HitX && first.HitY == second.HitY && first.LayoutRevision == second.LayoutRevision;

    private static TreeNode? ResolveUniqueLeaf(TreeView tree, IReadOnlyList<string> path, out string? failure)
    {
        failure = null;
        IReadOnlyList<TreeNode> siblings = tree.Nodes;
        TreeNode? found = null;
        foreach (string segment in path)
        {
            TreeNode[] matches = siblings.Where(node => string.Equals(node.Text, segment, StringComparison.Ordinal)).Take(2).ToArray();
            if (matches.Length > 1) { failure = "ambiguous"; return null; }
            if (matches.Length == 0) { failure = "missing"; return null; }
            found = matches[0];
            siblings = found.Nodes;
        }
        if (found is null || found.Nodes.Count != 0)
        { failure = "The requested path must resolve to a leaf row."; return null; }
        return found;
    }
}
