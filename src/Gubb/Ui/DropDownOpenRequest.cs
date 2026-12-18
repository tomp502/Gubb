using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;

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
    private bool _isPublicPopup;
    private Func<AnchoredPopup, UiElement>? _popupContentFactory;
    private double _popupWidth, _popupHeight;

    internal DropDownOpenRequest(DatePicker owner, ControlCoordinator coordinator, DropDownInvocation invocation,
        LogicalBounds anchorBounds, LogicalBounds anchorClip, long focusRevision)
        : this(owner, owner.Part, coordinator, invocation, anchorBounds, anchorClip, focusRevision) { }

    internal DropDownOpenRequest(UiElement owner, Control focusTarget, ControlCoordinator coordinator,
        DropDownInvocation invocation, LogicalBounds anchorBounds, LogicalBounds anchorClip, long focusRevision,
        int[]? sourceIndices = null, long editorInputRevision = 0, long itemsRevision = 0, string? editorText = null)
    {
        Owner = owner;
        FocusTarget = focusTarget;
        Coordinator = coordinator;
        Invocation = invocation;
        SourceIndices = sourceIndices is null ? null : (int[])sourceIndices.Clone();
        EditorInputRevision = editorInputRevision;
        ItemsRevision = itemsRevision;
        EditorText = editorText;
        AttachmentVersion = owner.AttachmentVersion;
        FocusAttachmentVersion = focusTarget.AttachmentVersion;
        _ownerDisableRevision = owner.DisableRevision;
        _focusTargetDisableRevision = focusTarget.DisableRevision;
        SelectionRevision = owner.DropDownOpenRevision;
        _expectedFocusRevision = focusRevision;
        AnchorBounds = anchorBounds;
        AnchorClip = anchorClip;
        var ancestors = new List<(UiElement, long, double, double)>();
        for (UiNode? node = owner.Parent; node is UiElement element; node = node.Parent)
            ancestors.Add((element, element.AttachmentVersion, element.ScrollOffsetX, element.ScrollOffsetY));
        _ancestors = ancestors.ToArray();
        _controlRegistration = owner.RegisterDropDownOpenCancellation(Cancel);
    }

    internal DropDownOpenRequest(Control anchor, ControlCoordinator coordinator, DropDownInvocation invocation,
        LogicalBounds anchorBounds, LogicalBounds anchorClip, long focusRevision, double width, double height,
        Func<AnchoredPopup, UiElement> createContent)
        : this(anchor, anchor, coordinator, invocation, anchorBounds, anchorClip, focusRevision)
    {
        _popupWidth = width;
        _popupHeight = height;
        _isPublicPopup = true;
        _popupContentFactory = createContent;
    }

    internal UiElement Owner { get; }
    internal Control FocusTarget { get; }
    internal ControlCoordinator Coordinator { get; }
    internal DropDownInvocation Invocation { get; }
    internal bool IsSuggestions => SourceIndices is not null;
    internal bool IsPublicPopup => _isPublicPopup;
    internal double PopupWidth => _popupWidth;
    internal double PopupHeight => _popupHeight;
    internal int[]? SourceIndices { get; }
    internal long EditorInputRevision { get; }
    internal long ItemsRevision { get; }
    internal string? EditorText { get; }
    internal long AttachmentVersion { get; }
    internal long FocusAttachmentVersion { get; }
    internal long SelectionRevision { get; }
    internal long FocusRevision => _expectedFocusRevision;
    internal LogicalBounds AnchorBounds { get; }
    internal LogicalBounds AnchorClip { get; }
    internal bool IsCancelled { get; private set; }
    internal Action? Cancelled { get => _cancelled; set { if (!IsCancelled && !_disposed) _cancelled = value; } }
    internal bool IsLifetimeCurrent => !_disposed && !IsCancelled && !Owner.IsDisposed && Owner.OwnerThreadId.HasValue &&
        Owner.AttachmentVersion == AttachmentVersion && FocusTarget.AttachmentVersion == FocusAttachmentVersion &&
        Owner.DisableRevision == _ownerDisableRevision && FocusTarget.DisableRevision == _focusTargetDisableRevision;

    internal bool AncestorsMatchCurrentTree()
    {
        UiNode? current = Owner.Parent;
        for (int i = 0; i < _ancestors.Length; i++)
        {
            if (current is not UiElement element || !ReferenceEquals(element, _ancestors[i].Element) ||
                element.AttachmentVersion != _ancestors[i].AttachmentVersion ||
                element.ScrollOffsetX != _ancestors[i].ScrollX || element.ScrollOffsetY != _ancestors[i].ScrollY) return false;
            current = element.Parent;
        }
        return current is not UiElement;
    }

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
        if (!Coordinator.IsDropDownRequestCurrentCompleted(this, out _, out _) ||
            _expectedFocusRevision != Coordinator.KeyboardFocusRevision) { Cancel(); return false; }
        bool current = Coordinator.TrySuspendDropDownKeyboardFocus(this, _expectedFocusRevision,
            out long suspendedFocusRevision, out bool suspensionApplied);
        if (!current)
        {
            if (suspensionApplied) _expectedFocusRevision = suspendedFocusRevision;
            Cancel();
            return false;
        }
        _expectedFocusRevision = suspendedFocusRevision;
        if (!Coordinator.HasCompletedObservationLayout &&
            (!Coordinator.EnsureCurrentForInput() || !Coordinator.HasCompletedObservationLayout))
        {
            Cancel();
            return false;
        }
        if (Coordinator.IsDropDownRequestCurrentCompleted(this, out _, out _) &&
            _expectedFocusRevision == Coordinator.KeyboardFocusRevision) return true;
        Cancel();
        return false;
    }

    internal bool IsAnchorCurrent() => IsCurrent() && Coordinator.IsDropDownAnchorCurrent(this);
    internal bool IsDisableRevisionCurrent => Owner.DisableRevision == _ownerDisableRevision &&
        FocusTarget.DisableRevision == _focusTargetDisableRevision;

    internal IDropDownPopupSession CreateSession(PlainTextPreparer? prepareText,
        TextContentMeasurer? measureText, Action changed)
    {
        if (!IsPublicPopup) return Owner.CreateDropDownPopupSession(this, prepareText, measureText, changed);
        Func<AnchoredPopup, UiElement> createContent = _popupContentFactory ??
            throw new ObjectDisposedException(nameof(DropDownOpenRequest));
        _popupContentFactory = null;
        return new AnchoredPopupSession(this, createContent, prepareText, measureText, changed);
    }

    private bool IsCurrent() => IsLifetimeCurrent && Coordinator.IsCurrentDropDownOwner(this);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cancelled = null;
        _popupContentFactory = null;
        _controlRegistration.Dispose();
    }
}
