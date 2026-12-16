using Gubb.UiPilot.Protocol;
using Gubb.Layout;
using Gubb.Controls;
using Gubb.Ui;

namespace Gubb.Hosting;

internal enum PopupTestingActionValidation { Refused, AwaitingPointer, Admitted }

internal static class PopupTestingAdapter
{
    private static ReadOnlySpan<double> MenuHitFractions => [0.5, 0.25, 0.75];

    internal static (double X, double Y)? ReadMenuPointer(ContextMenuSession session) =>
        session.ReadTestingObservedPointer();

    internal static TestingMenuSnapshot? CreateMenuSnapshot(ContextMenuSession session, string? headerId,
        bool includePaneIdentity)
    {
        if (!session.TryGetTestingSnapshot(out PopupMenuTestingSnapshot? state) || state is null) return null;
        var positioned = new List<(double Top, double Left, TestingMenuRow Row)>();
        int totalLabelLength = 0;
        foreach (PopupMenuTestingRow source in state.Rows)
        {
            if (source.Label is null || positioned.Count >= 256 || source.Label.Length > 512 ||
                totalLabelLength > 2500 - source.Label.Length) return null;
            totalLabelLength += source.Label.Length;
            LogicalBounds visible = source.Bounds.Intersect(source.Clip).Intersect(source.PaneBounds);
            var row = new TestingMenuRow(source.Index, source.Level, source.Label, MenuKind(source.Kind),
                source.Enabled, source.Checked, source.Selected);
            if (includePaneIdentity)
                row = row with { PaneGeneration = source.PaneGeneration, PaneOpenerIndex = source.PaneOpenerIndex };
            positioned.Add((visible.Y, visible.X, row));
        }
        positioned.Sort(static (left, right) =>
        {
            int level = left.Row.Level.CompareTo(right.Row.Level);
            if (level != 0) return level;
            int top = left.Top.CompareTo(right.Top);
            if (top != 0) return top;
            int x = left.Left.CompareTo(right.Left);
            return x != 0 ? x : left.Row.Index.CompareTo(right.Row.Index);
        });
        TestingMenuSnapshot snapshot = new(headerId, state.SessionVersion, state.OperationSerial,
            state.HasOpenSubmenu, Array.AsReadOnly(positioned.Select(item => item.Row).ToArray()));
        return includePaneIdentity ? snapshot with
        {
            ChildGeneration = state.ChildGeneration,
            ChildOpenerIndex = state.ChildOpenerIndex
        } : snapshot;
    }

    internal static bool TryGetMenuActionPlacement(ContextMenuSession session, TestingMenuActionTarget target,
        out TestingMenuRowPlacement? placement, out string? detail)
        => TryGetMenuActionPlacement(session, target, out _, out placement, out detail);

    private static bool TryGetMenuActionPlacement(ContextMenuSession session, TestingMenuActionTarget target,
        out PopupMenuTestingRow? row, out TestingMenuRowPlacement? placement, out string? detail)
    {
        row = null;
        placement = null;
        detail = null;
        if (!TryGetMenuRow(session, target, out row, out detail) || row is null) return false;

        LogicalBounds bounds = row.Bounds;
        LogicalBounds clip = row.Clip;
        LogicalBounds visible = bounds.Intersect(clip).Intersect(row.PaneBounds);
        bool hasGeometry = double.IsFinite(bounds.X) && double.IsFinite(bounds.Y) && double.IsFinite(bounds.Width) &&
            double.IsFinite(bounds.Height) && bounds.Width > 0 && bounds.Height > 0 &&
            double.IsFinite(clip.X) && double.IsFinite(clip.Y) && double.IsFinite(clip.Width) && double.IsFinite(clip.Height);
        bool isVisible = hasGeometry && visible.Width > 0 && visible.Height > 0;
        (double X, double Y)? hitPoint = null;
        if (row.Enabled && row.Kind != PopupTestingMenuRowKind.Separator && isVisible)
        {
            foreach (double fy in MenuHitFractions)
            {
                foreach (double fx in MenuHitFractions)
                {
                    double x = visible.X + visible.Width * fx;
                    double y = visible.Y + visible.Height * fy;
                    if (row.Level == 0 && row.ChildBounds?.Contains(x, y) == true) continue;
                    if (session.OwnsTestingMenuHit(row.Receipt, x, y)) { hitPoint = (x, y); break; }
                }
                if (hitPoint is not null) break;
            }
        }
        placement = new(hasGeometry, isVisible, isVisible && bounds == visible,
            bounds.X, bounds.Y, bounds.Width, bounds.Height, clip.X, clip.Y, clip.Width, clip.Height,
            hitPoint?.X, hitPoint?.Y);
        if (hitPoint is null)
        {
            detail = "The row has no hit point owned by its active popup coordinator.";
            return false;
        }
        return true;
    }

    internal static PopupTestingActionValidation ValidateMenuAction(ContextMenuSession session,
        TestingMenuActionTarget target, TestingMenuRowPlacement expectedPlacement, double x, double y,
        out string? detail)
    {
        detail = null;
        if (!TryGetMenuActionPlacement(session, target, out PopupMenuTestingRow? row,
                out TestingMenuRowPlacement? current, out detail) || row is null ||
            current != expectedPlacement || !current!.FullyVisible || !double.IsFinite(x) || !double.IsFinite(y))
        {
            detail ??= "The row geometry changed, is clipped or has no hittable point.";
            return PopupTestingActionValidation.Refused;
        }
        PopupMenuTestingActionFacts facts = session.ObserveTestingMenuAction(row.Receipt, x, y);
        if (!facts.Current)
        {
            detail = "The registered menu route is no longer stable.";
            return PopupTestingActionValidation.Refused;
        }
        if (facts.ChildOccluded)
        {
            detail = "The child pane occludes the selected root row at the requested point.";
            return PopupTestingActionValidation.Refused;
        }
        if (!facts.HitOwned)
        {
            detail = "Another row or overlay owns the actual menu hit point.";
            return PopupTestingActionValidation.Refused;
        }
        if (!facts.HostCurrent)
        {
            detail = "The registered menu route is no longer stable.";
            return PopupTestingActionValidation.Refused;
        }
        if (facts.ObservedPane == PopupTestingObservedPane.Other)
        {
            detail = "The requested point is currently owned by a different popup pane.";
            return PopupTestingActionValidation.Refused;
        }
        if (facts.ObservedPane != PopupTestingObservedPane.Expected)
        {
            detail = "The expected popup coordinator has not yet observed the pointer at the requested row.";
            return PopupTestingActionValidation.AwaitingPointer;
        }
        return PopupTestingActionValidation.Admitted;
    }

    internal static bool TryGetComboBoxRow(DropDownListSession session, string exactLabel,
        out TestingComboBoxPopupRow? result)
    {
        result = null;
        if (!session.TryGetTestingSnapshot(out PopupComboTestingSnapshot? state) || state is null) return false;
        PopupComboTestingRow[] matches = state.Rows.Where(row =>
            string.Equals(row.Label, exactLabel, StringComparison.Ordinal)).Take(2).ToArray();
        if (matches.Length != 1) return false;
        PopupComboTestingRow row = matches[0];
        if (!row.HasPlacement || row.Visible.Width <= 0 || row.Visible.Height <= 0 || row.Visible != row.Bounds) return false;
        double x = row.Visible.X + row.Visible.Width / 2;
        double y = row.Visible.Y + row.Visible.Height / 2;
        if (!session.OwnsTestingComboBoxHit(row.Receipt, x, y)) return false;
        result = ProjectComboBoxRow(row, x, y);
        return true;
    }

    internal static bool ValidateComboBoxRow(DropDownListSession session, TestingComboBoxPopupActionTarget target,
        double x, double y, out TestingComboBoxPopupRow? current, out string? refusal)
    {
        current = null;
        if (!session.TryGetTestingComboBoxRow(ToDomain(target),
                out PopupComboTestingRow? row, out PopupTestingFailure failure) || row is null)
        { refusal = ComboFailure(failure); return false; }
        if (!MatchesComboTarget(row, target) || row.Visible != row.Bounds ||
            !double.IsFinite(row.Visible.Width) || !double.IsFinite(row.Visible.Height) ||
            row.Visible.Width <= 0 || row.Visible.Height <= 0)
        { refusal = "popup-row-geometry-mismatch"; return false; }
        PopupComboTestingHitFacts hit = session.ObserveTestingComboBoxHit(row.Receipt, x, y);
        if (!hit.Current)
        { refusal = "popup-row-geometry-mismatch"; return false; }
        if (!hit.HitOwned)
        { refusal = "popup-row-hit-mismatch"; return false; }
        current = ProjectComboBoxRow(row, x, y);
        refusal = null;
        return true;
    }

    private static TestingComboBoxPopupRow ProjectComboBoxRow(PopupComboTestingRow row, double x, double y) =>
        new(row.Index, row.Label, row.Attachment, row.Bounds.X, row.Bounds.Y, row.Bounds.Width, row.Bounds.Height,
            row.Visible.X, row.Visible.Y, row.Visible.Width, row.Visible.Height, row.Clip.X, row.Clip.Y,
            row.Clip.Width, row.Clip.Height, x, y);

    private static PopupMenuTestingTarget ToDomain(TestingMenuActionTarget target) =>
        new(target.SessionVersion, target.OperationSerial, target.RegistrationId, target.Attachment,
            target.Level, target.Index, target.PaneGeneration, target.PaneOpenerIndex,
            target.ChildGeneration, target.ChildOpenerIndex, target.HasOpenSubmenu);

    private static PopupComboTestingTarget ToDomain(TestingComboBoxPopupActionTarget target) =>
        new(target.OwnerIdentity, target.OwnerAttachment, target.PopupGeneration, target.Index, target.RowAttachment);

    private static bool TryGetMenuRow(ContextMenuSession session, TestingMenuActionTarget target,
        out PopupMenuTestingRow? row, out string? detail)
    {
        detail = null;
        if (!session.TryGetTestingMenuRow(ToDomain(target), out row, out PopupTestingFailure failure) || row is null)
        { detail = MenuFailure(failure); return false; }
        if (!MatchesMenuTarget(row, target))
        {
            detail = "The requested row is missing, disabled, a separator or no longer matches its exact label and kind.";
            return false;
        }
        return true;
    }

    private static bool MatchesMenuTarget(PopupMenuTestingRow row, TestingMenuActionTarget target) =>
        row.Enabled && row.Kind != PopupTestingMenuRowKind.Separator && row.Label is not null &&
        string.Equals(row.Label, target.Label, StringComparison.Ordinal) &&
        string.Equals(MenuKind(row.Kind), target.Kind, StringComparison.Ordinal) &&
        (row.Kind != PopupTestingMenuRowKind.Submenu || target.Level == 0 && row.HasSubmenuChildren);

    private static bool MatchesComboTarget(PopupComboTestingRow row, TestingComboBoxPopupActionTarget target) =>
        string.Equals(row.Label, target.Label, StringComparison.Ordinal) &&
        row.Bounds.X == target.Left && row.Bounds.Y == target.Top && row.Bounds.Width == target.Width &&
        row.Bounds.Height == target.Height && row.Visible.X == target.ClipLeft && row.Visible.Y == target.ClipTop &&
        row.Visible.Width == target.ClipWidth && row.Visible.Height == target.ClipHeight &&
        row.Clip.X == target.AncestorClipLeft && row.Clip.Y == target.AncestorClipTop &&
        row.Clip.Width == target.AncestorClipWidth && row.Clip.Height == target.AncestorClipHeight;

    private static string MenuKind(PopupTestingMenuRowKind kind) => kind switch
    {
        PopupTestingMenuRowKind.Separator => "separator",
        PopupTestingMenuRowKind.Submenu => "submenu",
        _ => "action"
    };

    private static string MenuFailure(PopupTestingFailure failure) => failure switch
    {
        PopupTestingFailure.UnsupportedPaneLevel => "The requested menu pane level is unsupported.",
        PopupTestingFailure.PaneChanged => "The ordered menu pane path changed.",
        PopupTestingFailure.RowChanged => "The requested row is missing, disabled, a separator or no longer matches its exact label and kind.",
        PopupTestingFailure.PlacementMissing => "The requested row has no committed display placement.",
        PopupTestingFailure.RouteChanged => "The registered menu route is no longer stable.",
        _ => "The registered menu or operation changed."
    };

    private static string ComboFailure(PopupTestingFailure failure) => failure switch
    {
        PopupTestingFailure.OwnerChanged => "owner-identity-mismatch",
        PopupTestingFailure.PopupGenerationChanged => "popup-generation-mismatch",
        PopupTestingFailure.GeometryChanged => "popup-row-geometry-mismatch",
        PopupTestingFailure.RowHitChanged => "popup-row-hit-mismatch",
        _ => "popup-closed-or-transitioning"
    };
}
