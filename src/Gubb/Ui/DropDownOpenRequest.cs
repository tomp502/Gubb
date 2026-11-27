using Gubb.Controls;

namespace Gubb.Ui;

internal enum DropDownInvocation { Pointer, Keyboard }

internal sealed class DropDownOpenRequest : IDisposable
{
    private readonly (UiElement Element, long AttachmentVersion, double ScrollX, double ScrollY)[] _ancestors;
    private readonly long _ownerDisableRevision;
    private readonly long _focusTargetDisableRevision;
    private readonly IDisposable _controlRegistration;
    private long _expectedFocusRevision;
    private bool _focusSuspensionAttempted;
    private Action? _cancelled;
    private bool _disposed;

    internal DropDownOpenRequest(DropDownList owner, ControlCoordinator coordinator, DropDownInvocation invocation,
        LogicalBounds anchorBounds, LogicalBounds anchorClip, long focusRevision)
        : this(owner, owner, coordinator, invocation, anchorBounds, anchorClip, focusRevision, owner.SelectionRevision) { }

    internal DropDownOpenRequest(ComboBox owner, ControlCoordinator coordinator, DropDownInvocation invocation,
        LogicalBounds anchorBounds, LogicalBounds anchorClip, long focusRevision)
        : this(owner, owner.Editor, coordinator, invocation, anchorBounds, anchorClip, focusRevision, owner.ValueRevision) { }

    internal DropDownOpenRequest(DatePicker owner, ControlCoordinator coordinator, DropDownInvocation invocation,
        LogicalBounds anchorBounds, LogicalBounds anchorClip, long focusRevision)
        : this(owner, owner.Part, coordinator, invocation, anchorBounds, anchorClip, focusRevision, owner.ValueRevision) { }

    private DropDownOpenRequest(UiElement owner, Control focusTarget, ControlCoordinator coordinator,
        DropDownInvocation invocation, LogicalBounds anchorBounds, LogicalBounds anchorClip, long focusRevision, long valueRevision)
    {
        Owner = owner;
        FocusTarget = focusTarget;
        Coordinator = coordinator;
        Invocation = invocation;
        AttachmentVersion = owner.AttachmentVersion;
        FocusAttachmentVersion = focusTarget.AttachmentVersion;
        _ownerDisableRevision = owner.DisableRevision;
        _focusTargetDisableRevision = focusTarget.DisableRevision;
        SelectionRevision = valueRevision;
        _expectedFocusRevision = focusRevision;
        AnchorBounds = anchorBounds;
        AnchorClip = anchorClip;
        var ancestors = new List<(UiElement, long, double, double)>();
        for (UiNode? node = owner.Parent; node is UiElement element; node = node.Parent)
            ancestors.Add((element, element.AttachmentVersion, element.ScrollOffsetX, element.ScrollOffsetY));
        _ancestors = ancestors.ToArray();
        _controlRegistration = owner switch
        {
            DropDownList list => list.RegisterInteractionCancellation(Cancel),
            ComboBox combo => combo.RegisterPickerCancellation(Cancel),
            DatePicker picker => picker.RegisterPickerCancellation(Cancel),
            _ => throw new ArgumentException("A dropdown request requires a DropDownList, ComboBox, or DatePicker owner.", nameof(owner))
        };
    }

    internal UiElement Owner { get; }
    internal Control FocusTarget { get; }
    internal ControlCoordinator Coordinator { get; }
    internal DropDownInvocation Invocation { get; }
    internal long AttachmentVersion { get; }
    internal long FocusAttachmentVersion { get; }
    internal long SelectionRevision { get; }
    internal long FocusRevision => _expectedFocusRevision;
    internal LogicalBounds AnchorBounds { get; }
    internal LogicalBounds AnchorClip { get; }
    internal bool IsCancelled { get; private set; }
    internal Action? Cancelled { get => _cancelled; set { if (!IsCancelled && !_disposed) _cancelled = value; } }

    internal void Cancel()
    {
        if (IsCancelled || _disposed) return;
        IsCancelled = true;
        Action? callback = _cancelled;
        _cancelled = null;
        callback?.Invoke();
    }

    internal bool TrySuspendMainKeyboardFocus()
    {
        if (_focusSuspensionAttempted) { Cancel(); return false; }
        _focusSuspensionAttempted = true;
        if (!IsAnchorCurrent() || _expectedFocusRevision != Coordinator.KeyboardFocusRevision) { Cancel(); return false; }
        bool current = Coordinator.TrySuspendDropDownKeyboardFocus(this, _expectedFocusRevision,
            out long suspendedFocusRevision, out bool suspensionApplied);
        if (!current)
        {
            if (suspensionApplied) _expectedFocusRevision = suspendedFocusRevision;
            Cancel();
            return false;
        }
        _expectedFocusRevision = suspendedFocusRevision;
        return IsAnchorCurrent() && _expectedFocusRevision == Coordinator.KeyboardFocusRevision;
    }

    internal bool IsAnchorCurrent() => IsCurrent() && Coordinator.IsDropDownAnchorCurrent(this, _ancestors);
    internal bool IsDisableRevisionCurrent => Owner.DisableRevision == _ownerDisableRevision &&
        FocusTarget.DisableRevision == _focusTargetDisableRevision;

    private bool IsCurrent() => !_disposed && !IsCancelled && !Owner.IsDisposed && Owner.OwnerThreadId.HasValue &&
        Owner.AttachmentVersion == AttachmentVersion && FocusTarget.AttachmentVersion == FocusAttachmentVersion &&
        Owner.DisableRevision == _ownerDisableRevision && FocusTarget.DisableRevision == _focusTargetDisableRevision &&
        Coordinator.IsCurrentDropDownOwner(this);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cancelled = null;
        _controlRegistration.Dispose();
    }
}
