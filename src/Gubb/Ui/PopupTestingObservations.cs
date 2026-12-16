using Gubb.Layout;
using Gubb.Controls;

namespace Gubb.Ui;

internal enum PopupTestingFailure
{
    None,
    SessionChanged,
    PaneChanged,
    UnsupportedPaneLevel,
    RowChanged,
    RouteChanged,
    PlacementMissing,
    GeometryChanged,
    HitUnavailable,
    PopupClosed,
    OwnerChanged,
    PopupGenerationChanged,
    RowHitChanged
}

internal enum PopupTestingObservedPane { None, Expected, Other }

internal enum PopupTestingMenuRowKind { Action, Submenu, Separator }

internal sealed record PopupMenuTestingRow(int Index, int Level, string? Label, PopupTestingMenuRowKind Kind, bool Enabled,
    bool Checked, bool Selected, bool HasSubmenuChildren, LogicalBounds Bounds, LogicalBounds Clip, LogicalBounds PaneBounds,
    LogicalBounds? ChildBounds, long PaneGeneration, int PaneOpenerIndex, object Receipt);

internal sealed record PopupMenuTestingSnapshot(long SessionVersion, long OperationSerial,
    long RegistrationId, long Attachment, bool HasOpenSubmenu, long ChildGeneration, int? ChildOpenerIndex,
    LogicalBounds? ChildBounds, IReadOnlyList<PopupMenuTestingRow> Rows);

internal sealed record PopupMenuTestingTarget(long SessionVersion, long OperationSerial,
    long RegistrationId, long Attachment, int Level, int Index,
    long PaneGeneration, int PaneOpenerIndex, long ChildGeneration, int? ChildOpenerIndex,
    bool HasOpenSubmenu);

internal sealed record PopupMenuTestingActionFacts(bool Current, bool HitOwned, bool ChildOccluded,
    bool HostCurrent, PopupTestingObservedPane ObservedPane);

internal sealed record PopupComboTestingRow(int Index, string Label, long Attachment,
    bool HasPlacement, LogicalBounds Bounds, LogicalBounds Clip, LogicalBounds Visible,
    LogicalBounds PopupBounds, object? Receipt);

internal sealed record PopupComboTestingSnapshot(long OwnerIdentity, long OwnerAttachment,
    long PopupGeneration, int TentativeIndex, IReadOnlyList<PopupComboTestingRow> Rows);

internal sealed record PopupComboTestingTarget(long OwnerIdentity, long OwnerAttachment,
    long PopupGeneration, int Index, long RowAttachment);

internal sealed record PopupComboTestingHitFacts(bool Current, bool HitOwned);
