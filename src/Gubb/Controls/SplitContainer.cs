using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>Specifies which axis separates a split container's panes.</summary>
public enum SplitOrientation
{
    /// <summary>Places the first pane to the left of the divider and the second pane to its right.</summary>
    LeftRight,

    /// <summary>Places the first pane above the divider and the second pane below it.</summary>
    TopBottom
}

/// <summary>Specifies which SplitContainer pane is hidden.</summary>
public enum SplitPaneCollapse
{
    /// <summary>Shows both panes.</summary>
    None,

    /// <summary>Hides the first pane.</summary>
    First,

    /// <summary>Hides the second pane.</summary>
    Second
}

/// <summary>Provides the preferred first-pane size before and after a change.</summary>
/// <param name="oldValue">The previous preferred size, in logical pixels.</param>
/// <param name="newValue">The new preferred size, in logical pixels.</param>
public sealed class SplitContainerPreferenceChangedEventArgs(double oldValue, double newValue) : EventArgs
{
    /// <summary>Gets the preferred first-pane size before the change, in logical pixels.</summary>
    public double OldValue { get; } = oldValue;

    /// <summary>Gets the preferred first-pane size after the change, in logical pixels.</summary>
    public double NewValue { get; } = newValue;
}

/// <summary>Two content panes separated by a keyboard and pointer adjustable divider.</summary>
public class SplitContainer : UiElement
{
    internal override string TestingControlKind => "SplitContainer";
    internal override UiElement? ResolvePublicHitOwner(Control hit) =>
        ReferenceEquals(hit, Divider) && ReferenceEquals(hit.Parent, this) ? this : null;
    internal override bool TryGetOwnedPartInputEnabled(Control part, ControlCoordinator root, out bool enabled)
    {
        enabled = false;
        if (!ReferenceEquals(part, Divider) || !ReferenceEquals(part.Parent, this)) return false;
        enabled = CanResize && root.IsInRootForOwner(this) && root.ContainsCurrentElement(this);
        return true;
    }
    internal readonly record struct PointerGeometry(LogicalBounds Container, LogicalBounds Divider,
        LogicalBounds DisplayedDivider, LogicalBounds DrawingBounds, LogicalBounds Clip,
        double UsedFirstSize, double MaximumFirstSize, long ContainerAttachment,
        long DividerAttachment, long ConfigurationRevision, SplitOrientation Orientation);
    internal readonly record struct TestingLayoutGeometry(LayoutBox Owner, LayoutBox FirstHost, LayoutBox SecondHost,
        LayoutBox Divider, LogicalBounds OwnerClip, LogicalBounds DividerClip);
    internal readonly record struct TestingObservation(LogicalBounds ContainerBounds, LogicalBounds ContainerClip,
        LogicalBounds DividerBounds, LogicalBounds DividerClip, double FirstSize, double SecondSize,
        PointerGeometry? PointerGeometry, bool SupportsUnitPointerDelta, bool CaptureActive, long? OperationIdentity,
        double? PointerX, double? PointerY);

    internal sealed record PointerOperationReceipt(SplitContainer Owner, long Identity,
        long ContainerAttachment, long DividerAttachment);

    private sealed record PointerOperationAdmission(PointerGeometry Geometry,
        long InputRevision, long FocusRevision,
        long InteractionGeneration, long ContainerAttachment, long DividerAttachment,
        ControlCoordinator.DisableRevisionStamp DisableStamp);

    internal bool TryGetPointerGeometry(BlockLayoutResult layout, long dividerAttachment, out PointerGeometry geometry)
    {
        geometry = default;
        if (!TryGetOwnerAndFirstHost(layout, out LayoutBox ownerBox, out LayoutBox firstBox) ||
            !layout.TryGetDisplayBounds(Divider, out LayoutBox dividerBox) ||
            !layout.TryGetProjectedBounds(Divider, out LayoutBox projectedDivider) ||
            !layout.TryGetProjectedClip(Divider, out LogicalBounds projectedDividerClip)) return false;
        LogicalBounds visibleDivider = projectedDivider.BorderBox.Intersect(projectedDividerClip);
        if (visibleDivider.Width <= 0 || visibleDivider.Height <= 0) return false;
        return TryGetPointerGeometry(ownerBox.ContentBox, firstBox.ContentBox, dividerBox.BorderBox,
            projectedDivider.BorderBox, dividerBox.ContentBox, projectedDividerClip, dividerAttachment, out geometry);
    }

    internal bool TryGetTestingLayoutGeometry(BlockLayoutResult layout, out TestingLayoutGeometry geometry)
    {
        geometry = default;
        if (!layout.TryGetProjectedBounds(this, out LayoutBox ownerBox) ||
            !layout.TryGetDisplayBounds(FirstHost, out LayoutBox firstBox) ||
            !layout.TryGetDisplayBounds(SecondHost, out LayoutBox secondBox) ||
            !layout.TryGetProjectedBounds(Divider, out LayoutBox dividerBox) ||
            !layout.TryGetProjectedClip(this, out LogicalBounds ownerClip) ||
            !layout.TryGetProjectedClip(Divider, out LogicalBounds dividerClip)) return false;
        geometry = new(ownerBox, firstBox, secondBox, dividerBox, ownerClip, dividerClip);
        return true;
    }

    private bool TryGetOwnerAndFirstHost(BlockLayoutResult layout, out LayoutBox ownerBox, out LayoutBox firstBox)
    {
        ownerBox = firstBox = default;
        return layout.TryGetDisplayBounds(this, out ownerBox) &&
            layout.TryGetDisplayBounds(FirstHost, out firstBox);
    }

    private bool TryGetPointerGeometry(LogicalBounds container, LogicalBounds firstPane, LogicalBounds divider,
        LogicalBounds displayedDivider, LogicalBounds drawingBounds, LogicalBounds clip,
        long dividerAttachment, out PointerGeometry geometry)
    {
        double available = _orientation == SplitOrientation.LeftRight ? container.Width : container.Height;
        double used = _orientation == SplitOrientation.LeftRight ? firstPane.Width : firstPane.Height;
        double thickness = _orientation == SplitOrientation.LeftRight ? divider.Width : divider.Height;
        double maximum = available - thickness - _secondPaneMinimum;
        double minimum = _firstPaneMinimum;
        if (!double.IsFinite(available) || !double.IsFinite(used) || !double.IsFinite(maximum) || maximum < minimum ||
            !double.IsFinite(clip.X) || !double.IsFinite(clip.Y) ||
            !double.IsFinite(clip.Width) || !double.IsFinite(clip.Height) || clip.Width <= 0 || clip.Height <= 0)
        { geometry = default; return false; }
        geometry = new PointerGeometry(container, divider, displayedDivider, drawingBounds, clip, used, maximum,
            AttachmentVersion, dividerAttachment, _configurationRevision, _orientation);
        return divider.Width > 0 && divider.Height > 0;
    }

    private sealed class PointerOperation(PointerOperationReceipt receipt, PointerGeometry geometry, double grabOffset)
    {
        internal long Identity { get; } = receipt.Identity;
        internal PointerOperationReceipt Receipt { get; } = receipt;
        internal long ContainerAttachment { get; } = geometry.ContainerAttachment;
        internal long DividerAttachment { get; } = geometry.DividerAttachment;
        internal SplitOrientation Orientation { get; } = geometry.Orientation;
        internal LogicalBounds Container { get; } = geometry.Container;
        internal long ExpectedConfigurationRevision { get; set; } = geometry.ConfigurationRevision;
        internal double GrabOffset { get; } = grabOffset;
        internal PointerGeometry CurrentGeometry { get; set; } = geometry;
        internal ControlCoordinator.PhysicalPointerCaptureState Capture { get; set; }
    }

    private sealed record PendingPointerRelease(long Identity, PointerOperation Operation, double PreferredFirstSize);
    private PointerOperation? _pointerOperation;
    private PendingPointerRelease? _pendingPointerRelease;
    private long _nextPointerOperationIdentity;
    private long _lastReleasedPointerOperationIdentity;

    private SplitOrientation _orientation;
    private SplitPaneCollapse _collapsedPane;
    private double _preferredFirstSize = 240;
    private double _firstPaneMinimum = 80;
    private double _secondPaneMinimum = 80;
    private double? _dividerThicknessOverride;
    private bool _isSplitterTabStop = true;
    private bool _isResizingEnabled = true;
    private long _configurationRevision;
    private readonly UiElement _firstPane;
    private readonly UiElement _secondPane;
    private EventHandler<SplitContainerPreferenceChangedEventArgs>? _preferredFirstSizeChanged;

    internal long LastReleasedPointerOperationIdentity => _lastReleasedPointerOperationIdentity;

    internal override object? CaptureOwnedPointerOperationAdmission(Control target, double x, double y,
        LogicalBounds bounds, LogicalBounds drawingBounds, LogicalBounds clip, bool hasHostViewport,
        LogicalBounds hostViewport, ControlCoordinator root)
    {
        if (!ReferenceEquals(target, Divider) || !double.IsFinite(x) || !double.IsFinite(y)) return null;
        if (IsDisposed || Divider.IsDisposed || !CanResize || !root.HasNoInputOwner || root.HasInputOwner ||
            !root.IsPointerOperationOwnerEligible(this, Divider)) return null;

        long containerAttachment = AttachmentVersion;
        long dividerAttachment = Divider.AttachmentVersion;
        UiNode? parent = Parent;
        long parentLinkRevision = ParentLinkRevision;
        long configurationRevision = _configurationRevision;
        ControlCoordinator.MenuInputState originalInput = root.CaptureMenuInputState();
        ControlCoordinator.DisableRevisionStamp disableStamp = root.CaptureDisableRevisionStampForOwner(Divider);

        bool OriginalFactsCurrent() => !IsDisposed && AttachmentVersion == containerAttachment &&
            ReferenceEquals(Parent, parent) && ParentLinkRevision == parentLinkRevision &&
            !Divider.IsDisposed && ReferenceEquals(Divider.Parent, this) && Divider.AttachmentVersion == dividerAttachment &&
            _configurationRevision == configurationRevision && CanResize && disableStamp.IsCurrent &&
            root.IsMenuInputStateCurrent(originalInput) && root.HasNoInputOwner && !root.HasInputOwner &&
            root.IsCurrentUiElementForOwner(this, containerAttachment) &&
            root.IsCurrentUiElementForOwner(Divider, dividerAttachment) &&
            root.IsPointerOperationOwnerEligible(this, Divider);

        root.EnsureCurrentForOwner();
        if (!OriginalFactsCurrent() ||
            !root.TryGetPointerOperationLayout(this, Divider, null, out BlockLayoutResult layout) ||
            !TryGetPointerGeometry(layout, dividerAttachment, out PointerGeometry geometry) ||
            geometry.DisplayedDivider != bounds || geometry.DrawingBounds != drawingBounds || geometry.Clip != clip ||
            !OriginalFactsCurrent())
            return null;

        return new PointerOperationAdmission(geometry, originalInput.InputRevision, originalInput.FocusRevision,
            originalInput.InteractionGeneration, containerAttachment, dividerAttachment,
            disableStamp);
    }

    internal override bool IsOwnedPointerOperationAdmissionCurrent(Control target, object admission,
        ControlCoordinator root) => admission is PointerOperationAdmission captured &&
        ReferenceEquals(target, Divider) && IsCurrentAdmission(captured, root);

    internal override bool IsOwnedPointerOperationAdmissionCurrentAfterFocus(Control target, object admission,
        ControlCoordinator root) => admission is PointerOperationAdmission captured &&
        ReferenceEquals(target, Divider) && IsAdmissionCurrentAfterFocus(captured, root);

    internal override bool TryGetOwnedPointerOperationFocusTarget(Control target, object admission,
        ControlCoordinator root, out Control? focusTarget)
    {
        focusTarget = null;
        if (admission is not PointerOperationAdmission captured || !ReferenceEquals(target, Divider) ||
            !IsCurrentAdmission(captured, root)) return false;
        focusTarget = Divider;
        return true;
    }

    internal override bool TryBeginOwnedPointerOperation(Control target, object admission, double x, double y,
        bool hasHostViewport, LogicalBounds hostViewport, ControlCoordinator root, out object? token)
    {
        token = null;
        if (!root.TryGetSourcePointerForOwner(this, x, y, out double sourceX, out double sourceY)) return false;
        if (admission is not PointerOperationAdmission captured || !ReferenceEquals(target, Divider)) return true;
        var receipt = CreatePointerOperationReceipt();
        if (!BeginPointerOperation(receipt, sourceX, sourceY, captured.Geometry)) return true;
        token = receipt;
        return true;
    }

    internal override bool CompleteOwnedPointerOperationBegin(object admission, object token, double x, double y,
        ControlCoordinator.PhysicalPointerCaptureState physicalCapture, ControlCoordinator root)
    {
        if (admission is not PointerOperationAdmission captured || token is not PointerOperationReceipt receipt ||
            !ReferenceEquals(receipt.Owner, this) || _pointerOperation is not { } operation ||
            !ReferenceEquals(operation.Receipt, receipt) || !root.IsCurrentPhysicalPointerCapture(this, receipt,
                Divider, physicalCapture) || !root.IsInputFocusTarget(Divider) ||
            !IsAdmissionIdentityCurrent(captured, root)) return false;
        operation.Capture = physicalCapture;
        bool CaptureCurrent() => IsCurrentCapture(receipt, operation, root, requireCurrentGeometry: false);
        if (!root.SetActivePathGuarded(Divider, CaptureCurrent) ||
            !IsAdmissionOwnerFactsCurrent(captured, root) || !root.IsInputFocusTarget(Divider)) return false;
        root.EnsureCurrentForOwner();
        if (!CaptureCurrent() || !root.IsInputFocusTarget(Divider) ||
            !IsAdmissionIdentityCurrent(captured, root) ||
            !root.TryGetPointerOperationLayout(this, Divider, null, out BlockLayoutResult layout) ||
            !TryGetPointerGeometry(layout, Divider.AttachmentVersion, out PointerGeometry geometry) ||
            !IsCurrentPointerOperation(receipt.Identity, geometry)) return false;
        return true;
    }

    internal override void AbandonOwnedPointerOperationBegin(object admission, object token, ControlCoordinator root)
    {
        if (token is PointerOperationReceipt receipt && ReferenceEquals(receipt.Owner, this))
            CancelPointerOperation(receipt.Identity);
    }

    internal override bool OwnsPointerOperationToken(object token) =>
        token is PointerOperationReceipt receipt && ReferenceEquals(receipt.Owner, this) &&
        (_pointerOperation is { } operation && ReferenceEquals(operation.Receipt, receipt) ||
         _pendingPointerRelease is { } pending && pending.Identity == receipt.Identity);

    internal override bool OwnsPointerOperationLifecycleToken(object token) =>
        token is PointerOperationReceipt receipt && ReferenceEquals(receipt.Owner, this) && receipt.Identity > 0;

    internal override bool CancelPointerOperationOnFocusDeparture(object token, Control? nextFocus) =>
        token is PointerOperationReceipt receipt &&
        (_pointerOperation is { } operation && ReferenceEquals(operation.Receipt, receipt) ||
         _pendingPointerRelease is { } pending && pending.Identity == receipt.Identity) &&
        !ReferenceEquals(nextFocus, Divider);

    internal override bool CancelPointerOperationForEscape(object token) => OwnsPointerOperationToken(token);

    internal override bool IsOwnedPointerOperationCurrent(object token, ControlCoordinator root,
        bool requireCurrentGeometry = true) => token is PointerOperationReceipt receipt &&
        _pointerOperation is { } operation && ReferenceEquals(operation.Receipt, receipt) &&
        IsCurrentCapture(receipt, operation, root, requireCurrentGeometry);

    internal override bool MoveOwnedPointerOperation(object token, double x, double y, ControlCoordinator root)
    {
        if (token is not PointerOperationReceipt receipt || _pointerOperation is not { } operation ||
            !ReferenceEquals(operation.Receipt, receipt)) return false;
        if (!root.TryGetSourcePointerForOwner(this, x, y, out double sourceX, out double sourceY)) return false;
        root.EnsureCurrentForOwner();
        if (!IsCurrentCapture(receipt, operation, root, requireCurrentGeometry: false) ||
            !root.TryGetPointerOperationLayout(this, Divider, null, out BlockLayoutResult layout) ||
            !TryGetPointerGeometry(layout, Divider.AttachmentVersion, out PointerGeometry geometry) ||
            !IsCurrentPointerOperation(receipt.Identity, geometry) ||
            !root.TryAdvancePhysicalPointerCaptureInputRevision(this, receipt, Divider, operation.Capture,
                out ControlCoordinator.PhysicalPointerCaptureState nextCapture)) return false;
        operation.Capture = nextCapture;
        root.SetPointer(x, y);
        bool Current() => IsCurrentCapture(receipt, operation, root, requireCurrentGeometry: false);
        if (!Current() || !UpdatePointerOperation(receipt.Identity, sourceX, sourceY, geometry, Current) || !Current()) return false;
        root.EnsureCurrentForOwner();
        if (!Current() || !root.TryGetPointerOperationLayout(this, Divider, null, out BlockLayoutResult settled) ||
            !TryGetPointerGeometry(settled, Divider.AttachmentVersion, out PointerGeometry settledGeometry) ||
            !IsCurrentPointerOperation(receipt.Identity, settledGeometry)) return false;
        return root.SetHoverAtGuarded(x, y, Current);
    }

    internal override bool TryReserveOwnedPointerRelease(object token, double x, double y,
        ControlCoordinator root, out object? reservation)
    {
        reservation = null;
        if (token is not PointerOperationReceipt receipt || _pointerOperation is not { } operation ||
            !ReferenceEquals(operation.Receipt, receipt)) return false;
        if (!root.TryGetSourcePointerForOwner(this, x, y, out double sourceX, out double sourceY)) return false;
        root.EnsureCurrentForOwner();
        if (!IsCurrentCapture(receipt, operation, root, requireCurrentGeometry: false) ||
            !root.TryGetPointerOperationLayout(this, Divider, null, out BlockLayoutResult layout) ||
            !TryGetPointerGeometry(layout, Divider.AttachmentVersion, out PointerGeometry geometry) ||
            !PreparePointerRelease(receipt.Identity, sourceX, sourceY, geometry)) return false;
        _lastReleasedPointerOperationIdentity = receipt.Identity;
        reservation = _pendingPointerRelease;
        return reservation is not null;
    }

    internal override bool CompleteOwnedPointerRelease(object token, object reservation, double x, double y,
        ControlCoordinator root)
    {
        if (token is not PointerOperationReceipt receipt || reservation is not PendingPointerRelease pending ||
            pending.Identity != receipt.Identity || !ReferenceEquals(pending, _pendingPointerRelease)) return true;
        try
        {
            bool releaseCaptureCurrent = root.IsCurrentPhysicalPointerCapture(this, receipt, Divider,
                pending.Operation.Capture);
            if (!root.TryRetirePhysicalPointerCapture(this, receipt, Divider, pending.Operation.Capture,
                out ControlCoordinator.MenuInputState retiredState)) return true;
            bool CleanupCurrent() => root.IsRetiredPhysicalPointerGrantCurrent(pending.Operation.Capture, retiredState);
            if (!CleanupCurrent() || !root.SetActivePathGuarded(null, CleanupCurrent) ||
                !root.ReleaseRetiredContentPointerCapture(retiredState) || !CleanupCurrent()) return true;
            root.EnsureCurrentForOwner();
            if (!releaseCaptureCurrent || !CleanupCurrent() || IsDisposed ||
                !root.TryGetPointerOperationLayout(this, Divider, null, out BlockLayoutResult layout) ||
                !TryGetPointerGeometry(layout, Divider.AttachmentVersion, out PointerGeometry geometry) ||
                !IsCurrentPendingPointerRelease(receipt.Identity, geometry)) return true;
            CompletePointerRelease(receipt.Identity, geometry, () => CleanupCurrent() &&
                !IsDisposed && ReferenceEquals(_pendingPointerRelease, pending) &&
                root.TryGetPointerOperationLayout(this, Divider, null, out BlockLayoutResult latestLayout) &&
                TryGetPointerGeometry(latestLayout, Divider.AttachmentVersion, out PointerGeometry latest) &&
                IsCurrentPendingPointerRelease(receipt.Identity, latest));
            return true;
        }
        finally
        {
            if (!IsDisposed) CancelPointerOperation(receipt.Identity);
        }
    }

    internal override bool CancelOwnedPointerOperation(object token, ControlCoordinator root, bool reconciliation)
    {
        if (token is not PointerOperationReceipt receipt || !ReferenceEquals(receipt.Owner, this)) return false;
        if (_pointerOperation is { } operation && ReferenceEquals(operation.Receipt, receipt))
        {
            _pointerOperation = null;
            return RetirePointerOperationCapture(receipt, operation.Capture, root);
        }
        if (_pendingPointerRelease is { } pending && pending.Identity == receipt.Identity)
        {
            _pendingPointerRelease = null;
            return RetirePointerOperationCapture(receipt, pending.Operation.Capture, root);
        }
        root.CancelPhysicalPointerCapture(this, receipt, Divider, receipt.DividerAttachment,
            root.PrimaryPointerPressSequenceForOwner);
        return !root.HasInputOwner;
    }

    internal override bool ReconcileOwnedPointerOperation(object token, BlockLayoutResult? candidate,
        bool afterLayout, bool validatePointerOwnerGeometry, ControlCoordinator root)
    {
        if (token is not PointerOperationReceipt receipt) return false;
        if (_pendingPointerRelease is { } pending && pending.Identity == receipt.Identity)
        {
            if (!root.IsCurrentPhysicalPointerCapture(this, receipt, Divider, pending.Operation.Capture)) return false;
            if (!validatePointerOwnerGeometry) return true;
            return candidate is null || IsOwnedPointerOperationCandidateCurrent(receipt, candidate, root);
        }
        if (_pointerOperation is not { } operation || !ReferenceEquals(operation.Receipt, receipt) ||
            !IsCurrentCapture(receipt, operation, root, requireCurrentGeometry: false)) return false;
        if (!validatePointerOwnerGeometry) return true;
        if (!root.TryGetPointerOperationLayout(this, Divider, candidate, out BlockLayoutResult layout) ||
            !TryGetPointerGeometry(layout, Divider.AttachmentVersion, out PointerGeometry geometry)) return false;
        return IsCurrentPointerOperation(receipt.Identity, geometry);
    }

    internal override bool IsOwnedPointerOperationCandidateCurrent(object token, BlockLayoutResult candidate,
        ControlCoordinator root)
    {
        if (token is not PointerOperationReceipt receipt ||
            !root.TryGetPointerOperationLayout(this, Divider, candidate, out BlockLayoutResult admitted) ||
            !TryGetPointerGeometry(admitted, Divider.AttachmentVersion, out PointerGeometry geometry)) return false;
        if (_pointerOperation is { } operation && ReferenceEquals(operation.Receipt, receipt))
            return IsCurrentCapture(receipt, operation, root, requireCurrentGeometry: false) &&
                IsCurrentPointerOperation(receipt.Identity, geometry);
        if (_pendingPointerRelease is { } pending && pending.Identity == receipt.Identity)
            return root.IsCurrentPhysicalPointerCapture(this, receipt, Divider, pending.Operation.Capture) &&
                IsCurrentPendingPointerRelease(receipt.Identity, geometry);
        return false;
    }

    internal override bool SuppressFocusTraversalAndPointerWheel(object token) => OwnsPointerOperationToken(token);

    private bool IsCurrentAdmission(PointerOperationAdmission admission, ControlCoordinator root) =>
        root.HasNoInputOwner &&
        root.InputRevision == admission.InputRevision && root.KeyboardFocusRevision == admission.FocusRevision &&
        root.InteractionGeneration == admission.InteractionGeneration &&
        IsAdmissionOwnerFactsCurrent(admission, root);

    private bool IsAdmissionOwnerFactsCurrent(PointerOperationAdmission admission, ControlCoordinator root) =>
        admission.DisableStamp.IsCurrent && !IsDisposed &&
        AttachmentVersion == admission.ContainerAttachment && root.IsInRootForOwner(this) &&
        !Divider.IsDisposed && Divider.AttachmentVersion == admission.DividerAttachment &&
        root.IsInRootForOwner(Divider) && CanResize &&
        _configurationRevision == admission.Geometry.ConfigurationRevision;

    private bool IsAdmissionCurrentAfterFocus(PointerOperationAdmission admission, ControlCoordinator root) =>
        root.HasNoInputOwner && root.IsInputFocusTarget(Divider) && IsAdmissionIdentityCurrent(admission, root);

    private bool IsAdmissionIdentityCurrent(PointerOperationAdmission admission, ControlCoordinator root) =>
        IsAdmissionOwnerFactsCurrent(admission, root) &&
        root.TryGetPointerOperationLayout(this, Divider, null, out BlockLayoutResult layout) &&
        TryGetPointerGeometry(layout, Divider.AttachmentVersion, out PointerGeometry currentGeometry) &&
        currentGeometry == admission.Geometry;
    private bool IsCurrentCapture(PointerOperationReceipt receipt, PointerOperation operation,
        ControlCoordinator root, bool requireCurrentGeometry)
    {
        if (!ReferenceEquals(receipt.Owner, this) || !ReferenceEquals(operation.Receipt, receipt) ||
            !ReferenceEquals(_pointerOperation, operation) || !root.IsCurrentPhysicalPointerCapture(
                this, receipt, Divider, operation.Capture) ||
            !IsCurrentPointerGeometry(operation.CurrentGeometry, operation.ExpectedConfigurationRevision)) return false;
        if (!requireCurrentGeometry) return true;
        return root.TryGetPointerOperationLayout(this, Divider, null, out BlockLayoutResult layout) &&
            TryGetPointerGeometry(layout, Divider.AttachmentVersion, out PointerGeometry geometry) &&
            IsCurrentPointerOperation(receipt.Identity, geometry);
    }

    private bool RetirePointerOperationCapture(PointerOperationReceipt receipt,
        ControlCoordinator.PhysicalPointerCaptureState capture, ControlCoordinator root)
    {
        try
        {
            if (!root.TryRetirePhysicalPointerCapture(this, receipt, Divider, capture,
                out ControlCoordinator.MenuInputState retiredState, advanceInputRevision: true)) return false;
            bool CleanupCurrent() => root.IsRetiredPhysicalPointerGrantCurrent(capture, retiredState);
            if (!CleanupCurrent() || !root.SetActivePathGuarded(null, CleanupCurrent)) return false;
            return root.ReleaseRetiredContentPointerCapture(retiredState) && CleanupCurrent();
        }
        finally { if (!IsDisposed) CancelPointerOperation(receipt.Identity); }
    }

    internal bool TryGetTestingObservation(BlockLayoutResult layout, LogicalBounds? viewport,
        object? physicalOwner, object? physicalToken, ControlCoordinator.InputOwner inputOwner,
        double pointerX, double pointerY, ControlCoordinator root, out TestingObservation observation)
    {
        observation = default;
        if (IsDisposed || !TryGetTestingLayoutGeometry(layout, out TestingLayoutGeometry parts)) return false;
        LogicalBounds container = parts.Owner.ContentBox;
        LogicalBounds containerClip = container.Intersect(parts.OwnerClip);
        if (viewport is { } hostViewport) containerClip = containerClip.Intersect(hostViewport);
        LogicalBounds divider = parts.Divider.BorderBox;
        LogicalBounds dividerClip = divider.Intersect(parts.DividerClip);
        if (viewport is { } dividerViewport) dividerClip = dividerClip.Intersect(dividerViewport);
        bool horizontal = _orientation == SplitOrientation.LeftRight;
        double firstSize = horizontal ? parts.FirstHost.ContentBox.Width : parts.FirstHost.ContentBox.Height;
        double secondSize = horizontal ? parts.SecondHost.ContentBox.Width : parts.SecondHost.ContentBox.Height;
        PointerGeometry? pointerGeometry = TryGetPointerGeometry(layout, Divider.AttachmentVersion,
            out PointerGeometry admittedPointerGeometry) ? admittedPointerGeometry : null;
        bool active = false;
        long? identity = null;
        double? observedX = null, observedY = null;
        if (ReferenceEquals(physicalOwner, this) && inputOwner == ControlCoordinator.InputOwner.Mouse)
        {
            if (physicalToken is not PointerOperationReceipt receipt || _pointerOperation is not { } operation ||
                !ReferenceEquals(operation.Receipt, receipt) || !IsCurrentCapture(receipt, operation, root,
                    requireCurrentGeometry: false) || pointerGeometry is not { } activeGeometry ||
                !IsCurrentPointerOperation(receipt.Identity, activeGeometry))
                pointerGeometry = null;
            else
            {
                active = true;
                identity = receipt.Identity;
                observedX = pointerX;
                observedY = pointerY;
            }
        }
        if (!double.IsFinite(firstSize) || !double.IsFinite(secondSize) || firstSize < 0 || secondSize < 0 ||
            dividerClip.Width <= 0 || dividerClip.Height <= 0) return false;
        DisplayTransform transform = layout.GetDisplayTransform(this);
        bool supportsUnitPointerDelta = transform.IsInvertible &&
            (_orientation == SplitOrientation.LeftRight ? transform.ScaleX == 1 : transform.ScaleY == 1);
        observation = new(container, containerClip, divider, dividerClip, firstSize, secondSize, pointerGeometry,
            supportsUnitPointerDelta, active, identity, observedX, observedY);
        return true;
    }

    internal bool HandleFocusedKey(ControlCoordinator root, Control focusedPart, EditorKey key,
        bool shift, bool control, bool alt)
    {
        if (!ReferenceEquals(focusedPart, Divider) || !Divider.AcceptsKeyboardResize(key, shift, control, alt) ||
            !root.HasKeyboardFocus || root.HasInputOwner || !root.IsInputFocusTarget(Divider) || !CanResize) return false;

        long ownerAttachment = AttachmentVersion;
        long dividerAttachment = Divider.AttachmentVersion;
        long configurationRevision = _configurationRevision;
        UiElement? parent = Parent;
        long parentLinkRevision = ParentLinkRevision;
        ControlCoordinator.FocusedKeyStamp rootStamp = root.CaptureFocusedKeyStampForOwner(Divider, captureDisable: true);

        bool IsCurrent() => !IsDisposed && AttachmentVersion == ownerAttachment &&
            ReferenceEquals(Parent, parent) && ParentLinkRevision == parentLinkRevision &&
            !Divider.IsDisposed && ReferenceEquals(Divider.Parent, this) && Divider.AttachmentVersion == dividerAttachment &&
            _configurationRevision == configurationRevision && CanResize &&
            root.IsFocusedKeyStampCurrentForOwner(rootStamp) && !root.HasInputOwner &&
            root.IsInRootForOwner(this) && root.IsCurrentUiElementForOwner(this, ownerAttachment) &&
            root.IsCurrentUiElementForOwner(Divider, dividerAttachment) && root.IsInputFocusTarget(Divider);

        root.EnsureCurrentForOwner();
        if (!IsCurrent() || !root.TryGetPointerOperationLayout(this, Divider, null, out BlockLayoutResult layout) ||
            !TryGetPointerGeometry(layout, dividerAttachment, out PointerGeometry geometry) || !IsCurrent()) return true;
        return KeyPressed(key, geometry);
    }

    internal PointerOperationReceipt CreatePointerOperationReceipt()
    {
        VerifyOwnerThread();
        _nextPointerOperationIdentity = unchecked(_nextPointerOperationIdentity + 1);
        if (_nextPointerOperationIdentity <= 0) _nextPointerOperationIdentity = 1;
        return new(this, _nextPointerOperationIdentity, AttachmentVersion, Divider.AttachmentVersion);
    }

    internal bool BeginPointerOperation(PointerOperationReceipt receipt, double x, double y, PointerGeometry geometry)
    {
        VerifyOwnerThread();
        if (!ReferenceEquals(receipt.Owner, this) || receipt.Identity <= 0 || _pointerOperation is not null ||
            !IsCurrentPointerGeometry(geometry, geometry.ConfigurationRevision) ||
            receipt.ContainerAttachment != geometry.ContainerAttachment || receipt.DividerAttachment != geometry.DividerAttachment ||
            !double.IsFinite(x) || !double.IsFinite(y)) return false;
        bool horizontal = _orientation == SplitOrientation.LeftRight;
        double grabOffset = horizontal ? x - geometry.Divider.X : y - geometry.Divider.Y;
        _pointerOperation = new(receipt, geometry, grabOffset);
        return true;
    }

    internal bool IsCurrentPointerOperation(long identity, PointerGeometry geometry)
    {
        VerifyOwnerThread();
        if (_pointerOperation is not { } operation || operation.Identity != identity ||
            !IsCurrentPointerGeometry(geometry, operation.ExpectedConfigurationRevision) ||
            operation.ContainerAttachment != geometry.ContainerAttachment ||
            operation.DividerAttachment != geometry.DividerAttachment ||
            operation.Orientation != geometry.Orientation || operation.Container != geometry.Container) return false;
        operation.CurrentGeometry = geometry;
        return true;
    }

    internal bool UpdatePointerOperation(long identity, double x, double y,
        PointerGeometry geometry, Func<bool> continuationCurrent)
    {
        VerifyOwnerThread();
        PointerOperation? operation = _pointerOperation;
        if (operation is null || operation.Identity != identity || !IsCurrentPointerOperation(identity, geometry) ||
            !continuationCurrent()) return false;
        if (!TryGetPreferredAtPointer(operation, geometry, x, y, out double preferred)) return false;
        return ApplyPreferredFromInput(preferred, geometry, operation);
    }

    internal bool UpdatePointerOperation(long identity, double x, double y, Func<bool> continuationCurrent)
    {
        PointerOperation? operation = _pointerOperation;
        return operation is not null && UpdatePointerOperation(identity, x, y, operation.CurrentGeometry, continuationCurrent);
    }

    internal bool PreparePointerRelease(long identity, double x, double y, PointerGeometry geometry)
    {
        VerifyOwnerThread();
        PointerOperation? operation = _pointerOperation;
        if (operation is null || operation.Identity != identity || !IsCurrentPointerOperation(identity, geometry) ||
            !TryGetPreferredAtPointer(operation, geometry, x, y, out double preferred)) return false;
        _pendingPointerRelease = new(identity, operation, preferred);
        _pointerOperation = null;
        return true;
    }

    internal bool CompletePointerRelease(long identity, PointerGeometry geometry, Func<bool> continuationCurrent)
    {
        VerifyOwnerThread();
        PendingPointerRelease? pending = _pendingPointerRelease;
        if (pending is null || pending.Identity != identity) return false;
        bool current = IsCurrentPointerGeometry(geometry, pending.Operation.ExpectedConfigurationRevision) &&
            pending.Operation.ContainerAttachment == geometry.ContainerAttachment &&
            pending.Operation.DividerAttachment == geometry.DividerAttachment &&
            pending.Operation.Orientation == geometry.Orientation && pending.Operation.Container == geometry.Container &&
            continuationCurrent();
        if (!current || !ReferenceEquals(_pendingPointerRelease, pending))
        {
            if (ReferenceEquals(_pendingPointerRelease, pending)) _pendingPointerRelease = null;
            return false;
        }
        _pendingPointerRelease = null;
        bool changesSize = Math.Abs(pending.PreferredFirstSize - geometry.UsedFirstSize) > 1e-9 &&
            pending.PreferredFirstSize != _preferredFirstSize;
        return ApplyPreferredFromInput(pending.PreferredFirstSize, geometry, null) && changesSize;
    }

    internal bool IsCurrentPendingPointerRelease(long identity, PointerGeometry geometry)
    {
        VerifyOwnerThread();
        PendingPointerRelease? pending = _pendingPointerRelease;
        if (pending is null || pending.Identity != identity ||
            !IsCurrentPointerGeometry(geometry, pending.Operation.ExpectedConfigurationRevision) ||
            pending.Operation.ContainerAttachment != geometry.ContainerAttachment ||
            pending.Operation.DividerAttachment != geometry.DividerAttachment ||
            pending.Operation.Orientation != geometry.Orientation || pending.Operation.Container != geometry.Container) return false;
        pending.Operation.CurrentGeometry = geometry;
        return true;
    }

    internal void CancelPointerOperation(long identity)
    {
        VerifyOwnerThread();
        if (_pointerOperation?.Identity == identity) _pointerOperation = null;
        if (_pendingPointerRelease?.Identity == identity) _pendingPointerRelease = null;
    }

    internal bool KeyPressed(EditorKey key, PointerGeometry geometry)
    {
        VerifyOwnerThread();
        if (!IsCurrentPointerGeometry(geometry, geometry.ConfigurationRevision)) return false;
        bool horizontal = _orientation == SplitOrientation.LeftRight;
        double preferred;
        if (key is EditorKey.Home or EditorKey.End)
            preferred = key == EditorKey.Home ? _firstPaneMinimum : geometry.MaximumFirstSize;
        else
        {
            if (horizontal && key is not (EditorKey.Left or EditorKey.Right) ||
                !horizontal && key is not (EditorKey.Up or EditorKey.Down)) return false;
            double delta = key is EditorKey.Left or EditorKey.Up ? -1 : 1;
            preferred = Math.Clamp(geometry.UsedFirstSize + delta, _firstPaneMinimum, geometry.MaximumFirstSize);
        }
        _ = ApplyPreferredFromInput(preferred, geometry, null);
        return true;
    }

    private bool ApplyPreferredFromInput(double value, PointerGeometry geometry, PointerOperation? operation)
    {
        if (!double.IsFinite(value) || geometry.MaximumFirstSize < _firstPaneMinimum) return false;
        value = Math.Clamp(value, _firstPaneMinimum, geometry.MaximumFirstSize);
        if (Math.Abs(value - geometry.UsedFirstSize) <= 1e-9 || value == _preferredFirstSize) return true;
        long expectedRevision = unchecked(_configurationRevision + 1);
        if (!IsCurrentPointerGeometry(geometry, _configurationRevision) ||
            operation is not null && !ReferenceEquals(_pointerOperation, operation)) return false;
        if (operation is not null)
        {
            operation.ExpectedConfigurationRevision = expectedRevision;
            operation.CurrentGeometry = geometry with { ConfigurationRevision = expectedRevision };
        }
        bool accepted = SetPreferredFromInput(value, expectedRevision);
        if (operation is null) return accepted;
        if (!ReferenceEquals(_pointerOperation, operation)) return false;
        if (!accepted || _configurationRevision != expectedRevision)
        {
            _pointerOperation = null;
            return false;
        }
        return true;
    }

    private bool IsCurrentPointerGeometry(PointerGeometry geometry, long expectedRevision) =>
        CanResize && geometry.ConfigurationRevision == expectedRevision &&
        AttachmentVersion == geometry.ContainerAttachment &&
        Divider.AttachmentVersion == geometry.DividerAttachment && _configurationRevision == expectedRevision &&
        _orientation == geometry.Orientation && double.IsFinite(geometry.UsedFirstSize) &&
        double.IsFinite(geometry.MaximumFirstSize) && geometry.MaximumFirstSize >= _firstPaneMinimum &&
        double.IsFinite(geometry.Container.X) && double.IsFinite(geometry.Container.Y) &&
        double.IsFinite(geometry.Container.Width) && double.IsFinite(geometry.Container.Height);

    private bool TryGetPreferredAtPointer(PointerOperation operation, PointerGeometry geometry,
        double x, double y, out double preferred)
    {
        bool horizontal = operation.Orientation == SplitOrientation.LeftRight;
        double coordinate = horizontal ? x : y;
        double origin = horizontal ? geometry.Container.X : geometry.Container.Y;
        double desired = coordinate - operation.GrabOffset - origin;
        return TryClampPreferred(desired, geometry.MaximumFirstSize, out preferred);
    }

    internal bool TryGetPreferredForPointerDelta(PointerGeometry geometry, double delta, out double preferred)
    {
        double desired = geometry.UsedFirstSize + delta;
        return TryClampPreferred(desired, geometry.MaximumFirstSize, out preferred);
    }

    private bool TryClampPreferred(double desired, double maximum, out double preferred)
    {
        if (!double.IsFinite(desired) || maximum < _firstPaneMinimum)
        {
            preferred = 0;
            return false;
        }

        preferred = Math.Clamp(desired, _firstPaneMinimum, maximum);
        return true;
    }

    /// <summary>Creates a horizontal split with two content panes and an adjustable divider.</summary>
    public SplitContainer()
    {
        _firstPane = new UiElement();
        _secondPane = new UiElement();
        _firstPane.InstallFrameworkStyleDefaults(
            [FrameworkStyleDefaults.BlockDisplay,
                new StyleDeclaration<LayoutLength>(LayoutProperties.Height,
                    StyleValue<LayoutLength>.From(LayoutLength.Percentage(100)))], discoverLayoutProperties: true);
        _secondPane.InstallFrameworkStyleDefaults(
            [FrameworkStyleDefaults.BlockDisplay,
                new StyleDeclaration<LayoutLength>(LayoutProperties.Height,
                    StyleValue<LayoutLength>.From(LayoutLength.Percentage(100)))], discoverLayoutProperties: true);
        Divider = new SplitterControl(this);
        AddChild(FirstHost);
        AddChild(Divider);
        AddChild(SecondHost);
        FirstHost.AddChild(_firstPane);
        SecondHost.AddChild(_secondPane);
        RegisterBeforeDisposeCallback(() => _preferredFirstSizeChanged = null);
        ApplyStructure();
    }

    private UiElement FirstHost { get; } = new();
    private UiElement SecondHost { get; } = new();
    internal SplitterControl Divider { get; }
    // Existing fixtures use this to assert authored/local flex-basis provenance.
    internal UiElement FirstHostForCoordinator => FirstHost;
    /// <summary>Gets the stable content root for the first pane.</summary>
    /// <remarks>The first pane is left of the divider in <see cref="SplitOrientation.LeftRight"/> mode and above it in <see cref="SplitOrientation.TopBottom"/> mode.</remarks>
    public UiElement FirstPane { get { VerifyOwnerThread(); return _firstPane; } }

    /// <summary>Gets the stable content root for the second pane.</summary>
    /// <remarks>The second pane is right of the divider in <see cref="SplitOrientation.LeftRight"/> mode and below it in <see cref="SplitOrientation.TopBottom"/> mode.</remarks>
    public UiElement SecondPane { get { VerifyOwnerThread(); return _secondPane; } }

    /// <summary>Gets or sets whether the panes are arranged left-to-right or top-to-bottom.</summary>
    /// <remarks>The initial orientation is <see cref="SplitOrientation.LeftRight"/>.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a defined <see cref="SplitOrientation"/>.</exception>
    public SplitOrientation Orientation
    {
        get { VerifyOwnerThread(); return _orientation; }
        set
        {
            VerifyOwnerThread();
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            if (_orientation == value) return;
            _orientation = value;
            ChangeConfiguration(ApplyStructure, UiChangeKind.Layout | UiChangeKind.Style);
        }
    }

    /// <summary>Gets or sets which pane is hidden while retaining its content and current preference.</summary>
    /// <remarks>The other pane fills the split. Restoring <see cref="SplitPaneCollapse.None"/> uses the current orientation, preferred size, pane minimums and divider thickness.</remarks>
    public SplitPaneCollapse CollapsedPane
    {
        get { VerifyOwnerThread(); return _collapsedPane; }
        set
        {
            VerifyOwnerThread();
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            if (_collapsedPane == value) return;
            _collapsedPane = value;
            ChangeConfiguration(ApplyStructure, UiChangeKind.Layout | UiChangeKind.Style);
        }
    }

    /// <summary>Gets or sets the preferred size of the first pane along the split axis, in logical pixels.</summary>
    /// <remarks>The initial preference is 240 logical pixels. Layout clamps it to available space and pane minimums. A changed value raises <see cref="PreferredFirstSizeChanged"/>.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative or not finite.</exception>
    public double PreferredFirstSize
    {
        get { VerifyOwnerThread(); return _preferredFirstSize; }
        set
        {
            VerifyOwnerThread(); ValidateNonNegative(value, nameof(value));
            if (_preferredFirstSize == value) return;
            double old = _preferredFirstSize;
            _preferredFirstSize = value;
            long revision = unchecked(_configurationRevision + 1);
            _configurationRevision = revision;
            ApplyPreference();
            NotifyChanged(UiChangeKind.Layout | UiChangeKind.Style);
            if (!IsDisposed) RaisePreferredFirstSizeChanged(old, value);
        }
    }

    /// <summary>Gets or sets the first pane's minimum size along the split axis, in logical pixels.</summary>
    /// <remarks>The default is 80 logical pixels.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative or not finite.</exception>
    public double FirstPaneMinimum
    {
        get { VerifyOwnerThread(); return _firstPaneMinimum; }
        set { VerifyOwnerThread(); ValidateNonNegative(value, nameof(value)); if (_firstPaneMinimum == value) return; _firstPaneMinimum = value; ChangeConfiguration(ApplyStructure, UiChangeKind.Layout | UiChangeKind.Style); }
    }
    /// <summary>Gets or sets the second pane's minimum size along the split axis, in logical pixels.</summary>
    /// <remarks>The default is 80 logical pixels.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative or not finite.</exception>
    public double SecondPaneMinimum
    {
        get { VerifyOwnerThread(); return _secondPaneMinimum; }
        set { VerifyOwnerThread(); ValidateNonNegative(value, nameof(value)); if (_secondPaneMinimum == value) return; _secondPaneMinimum = value; ChangeConfiguration(ApplyStructure, UiChangeKind.Layout | UiChangeKind.Style); }
    }
    /// <summary>Gets or sets the divider thickness in logical pixels.</summary>
    /// <remarks>Before an explicit value is set, the getter uses the divider's positive pixel-valued effective flex-basis; otherwise it uses the framework default.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is not finite or is not positive.</exception>
    public double DividerThickness
    {
        get
        {
            VerifyOwnerThread();
            if (_dividerThicknessOverride is double explicitThickness) return explicitThickness;
            if (Divider.TryGetEffectiveStyle(LayoutProperties.FlexBasis, out EffectiveStyle<LayoutLength> basis) &&
                basis.Value.Kind == LayoutLengthKind.Pixels && basis.Value.Value > 0)
                return basis.Value.Value;
            return FrameworkStyleDefaults.SplitterDividerThicknessValue;
        }
        set
        {
            VerifyOwnerThread();
            if (!double.IsFinite(value) || value <= 0) throw new ArgumentOutOfRangeException(nameof(value));
            if (_dividerThicknessOverride == value) return;
            _dividerThicknessOverride = value;
            ChangeConfiguration(ApplyStructure, UiChangeKind.Layout | UiChangeKind.Style);
        }
    }
    /// <summary>Gets or sets whether keyboard navigation can focus the divider.</summary>
    /// <remarks>The initial value is <see langword="true"/>.</remarks>
    public bool IsSplitterTabStop
    {
        get { VerifyOwnerThread(); return _isSplitterTabStop; }
        set { VerifyOwnerThread(); if (_isSplitterTabStop == value) return; _isSplitterTabStop = value; NotifyChanged(UiChangeKind.State); }
    }
    /// <summary>Gets or sets whether pointer and keyboard input can resize the panes.</summary>
    /// <remarks>The initial value is <see langword="true"/>.</remarks>
    public bool IsResizingEnabled
    {
        get { VerifyOwnerThread(); return _isResizingEnabled; }
        set { VerifyOwnerThread(); if (_isResizingEnabled == value) return; _isResizingEnabled = value; NotifyChanged(UiChangeKind.State); }
    }

    /// <summary>Raised after the preferred first-pane size changes through the property or divider input.</summary>
    /// <remarks>The event arguments contain the previous and new preference in logical pixels. No event is raised for an unchanged value.</remarks>
    public event EventHandler<SplitContainerPreferenceChangedEventArgs>? PreferredFirstSizeChanged
    {
        add { VerifyOwnerThread(); _preferredFirstSizeChanged += value; }
        remove { VerifyOwnerThread(); _preferredFirstSizeChanged -= value; }
    }

    /// <summary>Raises <see cref="PreferredFirstSizeChanged"/> for a completed preference change.</summary>
    /// <param name="args">The previous and new preferred sizes.</param>
    /// <remarks>Override this method to observe the change in a derived container. Call the base implementation to deliver the event to registered handlers.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="args"/> is <see langword="null"/>.</exception>
    protected virtual void OnPreferredFirstSizeChanged(SplitContainerPreferenceChangedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        _preferredFirstSizeChanged?.Invoke(this, args);
    }

    private void RaisePreferredFirstSizeChanged(double oldValue, double newValue)
    {
        OnPreferredFirstSizeChanged(new SplitContainerPreferenceChangedEventArgs(oldValue, newValue));
    }

    internal long ConfigurationRevision { get { VerifyOwnerThread(); return _configurationRevision; } }
    internal bool CanResize => !IsDisposed && OwnerThreadId.HasValue && _isResizingEnabled && IsEnabled &&
        _collapsedPane == SplitPaneCollapse.None;
    internal bool IsTabStopForDivider => _isSplitterTabStop && _collapsedPane == SplitPaneCollapse.None;
    internal bool SetPreferredFromInput(double value, long expectedRevision)
    {
        VerifyOwnerThread();
        ValidateNonNegative(value, nameof(value));
        if (unchecked(_configurationRevision + 1) != expectedRevision || _preferredFirstSize == value) return false;
        double old = _preferredFirstSize;
        FirstHost.BeginRecordingLocalStyleChanges();
        UiElement.LocalStyleMutationBatch firstBatch;
        UiElement.LocalStyleMutationBatch secondBatch;
        try
        {
            SecondHost.BeginRecordingLocalStyleChanges();
            _preferredFirstSize = value;
            _configurationRevision = expectedRevision;
            ApplyPreference();
            firstBatch = FirstHost.EndRecordingLocalStyleChanges();
            secondBatch = SecondHost.EndRecordingLocalStyleChanges();
        }
        catch
        {
            FirstHost.CancelRecordingLocalStyleChanges();
            SecondHost.CancelRecordingLocalStyleChanges();
            throw;
        }
        if (IsPreferredPaneGeometryPair(firstBatch, secondBatch, value))
        {
            var notification = new UiElement.LocalGeometryStyleNotification(this,
                Array.AsReadOnly(new[] { firstBatch, secondBatch }), isComplete: false);
            NotifyChangedWithLocalGeometryDetails(UiChangeKind.Layout | UiChangeKind.Style, notification);
            notification.MarkComplete();
        }
        else NotifyChanged(UiChangeKind.Layout | UiChangeKind.Style);
        if (!IsDisposed) RaisePreferredFirstSizeChanged(old, value);
        return true;
    }

    private bool IsPreferredPaneGeometryPair(UiElement.LocalStyleMutationBatch firstBatch,
        UiElement.LocalStyleMutationBatch secondBatch, double preferredFirstSize)
    {
        if (!ReferenceEquals(firstBatch.Element, FirstHost) || !ReferenceEquals(secondBatch.Element, SecondHost)) return false;
        bool horizontal = _orientation == SplitOrientation.LeftRight;
        StyleProperty<LayoutLength> sizingMinimum = horizontal ? LayoutProperties.MinWidth : LayoutProperties.MinHeight;
        StyleProperty<LayoutLength> crossMinimum = horizontal ? LayoutProperties.MinHeight : LayoutProperties.MinWidth;
        bool firstBasisReplaced = false;
        if (!HasOnlyExpectedMutations(firstBatch, first: true, ref firstBasisReplaced) ||
            !HasOnlyExpectedMutations(secondBatch, first: false, ref firstBasisReplaced) || !firstBasisReplaced)
            return false;

        return FirstHost.LocalStyle.TryGet(LayoutProperties.FlexBasis, out LayoutLength firstBasis) &&
            firstBasis == LayoutLength.Pixels(preferredFirstSize) &&
            SecondHost.LocalStyle.TryGet(LayoutProperties.FlexBasis, out LayoutLength secondBasis) &&
            secondBasis == LayoutLength.Pixels(0) &&
            FirstHost.LocalStyle.TryGet(sizingMinimum, out LayoutLength firstMinimum) &&
            firstMinimum == LayoutLength.Pixels(_firstPaneMinimum) &&
            SecondHost.LocalStyle.TryGet(sizingMinimum, out LayoutLength secondMinimum) &&
            secondMinimum == LayoutLength.Pixels(_secondPaneMinimum) &&
            FirstHost.LocalStyle.TryGet(crossMinimum, out LayoutLength firstCrossMinimum) &&
            firstCrossMinimum == LayoutLength.Pixels(0) &&
            SecondHost.LocalStyle.TryGet(crossMinimum, out LayoutLength secondCrossMinimum) &&
            secondCrossMinimum == LayoutLength.Pixels(0);

        bool HasOnlyExpectedMutations(UiElement.LocalStyleMutationBatch batch, bool first, ref bool firstBasis)
        {
            foreach (LocalStyleMutation mutation in batch.Mutations)
            {
                object? expected;
                if (ReferenceEquals(mutation.Property, LayoutProperties.FlexBasis))
                {
                    expected = LayoutLength.Pixels(first ? preferredFirstSize : 0);
                    if (first) firstBasis = true;
                }
                else if (ReferenceEquals(mutation.Property, sizingMinimum))
                    expected = LayoutLength.Pixels(first ? _firstPaneMinimum : _secondPaneMinimum);
                else if (ReferenceEquals(mutation.Property, crossMinimum))
                    expected = LayoutLength.Pixels(0);
                else return false;
                if (!Equals(expected, mutation.NewValue)) return false;
            }
            return true;
        }
    }

    internal bool IsCurrent(long attachmentVersion, long revision) => !IsDisposed && OwnerThreadId.HasValue &&
        AttachmentVersion == attachmentVersion && _configurationRevision == revision;

    internal override void ReleaseOwnedResources()
    {
        _pointerOperation = null;
        _pendingPointerRelease = null;
        _preferredFirstSizeChanged = null;
    }

    private void ChangeConfiguration(Action update, UiChangeKind kind)
    {
        _configurationRevision++;
        update();
        NotifyChanged(kind);
    }

    private void ApplyStructure()
    {
        bool horizontal = _orientation == SplitOrientation.LeftRight;
        bool firstVisible = _collapsedPane != SplitPaneCollapse.First;
        bool secondVisible = _collapsedPane != SplitPaneCollapse.Second;
        Set(FirstHost.LocalStyle, LayoutProperties.Display, firstVisible ? LayoutDisplay.Block : LayoutDisplay.None);
        Set(SecondHost.LocalStyle, LayoutProperties.Display, secondVisible ? LayoutDisplay.Block : LayoutDisplay.None);
        if (_collapsedPane == SplitPaneCollapse.None)
            Divider.LocalStyle.Clear(LayoutProperties.Display);
        else
            Set(Divider.LocalStyle, LayoutProperties.Display, LayoutDisplay.None);
        Set(LocalStyle, LayoutProperties.Display, LayoutDisplay.Flex);
        Set(LocalStyle, LayoutProperties.Wrap, FlexWrap.NoWrap);
        Set(LocalStyle, LayoutProperties.Direction, horizontal ? FlexDirection.Row : FlexDirection.Column);
        Set(LocalStyle, LayoutProperties.Gap, 0);
        SetEdgesZero(FirstHost.LocalStyle); SetEdgesZero(SecondHost.LocalStyle);
        SetEdgesZero(Divider.LocalStyle);
        if (_dividerThicknessOverride is double thickness)
        {
            SetBasis(Divider.LocalStyle, thickness);
            SetMinimum(Divider.LocalStyle, horizontal, thickness);
        }
        SetFlex(Divider.LocalStyle, 0, 0);
        ApplyPreference();
    }

    private void ApplyPreference()
    {
        bool horizontal = _orientation == SplitOrientation.LeftRight;
        if (_collapsedPane == SplitPaneCollapse.First)
        {
            ApplyPanePreference(FirstHost.LocalStyle, horizontal, 0, 0, 0);
            ApplyPanePreference(SecondHost.LocalStyle, horizontal, 0, 1, 0);
            return;
        }
        if (_collapsedPane == SplitPaneCollapse.Second)
        {
            ApplyPanePreference(FirstHost.LocalStyle, horizontal, 0, 1, 0);
            ApplyPanePreference(SecondHost.LocalStyle, horizontal, 0, 0, 0);
            return;
        }
        ApplyPanePreference(FirstHost.LocalStyle, horizontal, _preferredFirstSize, 0, _firstPaneMinimum);
        ApplyPanePreference(SecondHost.LocalStyle, horizontal, 0, 1, _secondPaneMinimum);
    }

    private static void ApplyPanePreference(LocalStyle style, bool horizontal, double basis, double grow, double minimum)
    {
        SetPreference(style, LayoutProperties.FlexBasis, LayoutLength.Pixels(basis));
        SetPreference(style, LayoutProperties.FlexGrow, grow);
        SetPreference(style, LayoutProperties.FlexShrink, 1d);
        SetPreference(style, horizontal ? LayoutProperties.MinWidth : LayoutProperties.MinHeight, LayoutLength.Pixels(minimum));
        SetPreference(style, horizontal ? LayoutProperties.MinHeight : LayoutProperties.MinWidth, LayoutLength.Pixels(0));
    }

    private static void SetPreference<T>(LocalStyle style, StyleProperty<T> property, T value) where T : IEquatable<T>
    {
        if (!style.TryGet(property, out T current) || !current.Equals(value))
            style.SetWithoutNotification(property, value);
    }

    private static void SetBasis(LocalStyle style, double value) => style.SetWithoutNotification(LayoutProperties.FlexBasis, LayoutLength.Pixels(value));
    private static void Set<T>(LocalStyle style, StyleProperty<T> property, T value) => style.SetWithoutNotification(property, value);
    private static void SetFlex(LocalStyle style, double grow, double shrink)
    { style.SetWithoutNotification(LayoutProperties.FlexGrow, grow); style.SetWithoutNotification(LayoutProperties.FlexShrink, shrink); }
    private static void SetMinimum(LocalStyle style, bool horizontal, double value)
    {
        if (horizontal) style.SetWithoutNotification(LayoutProperties.MinWidth, LayoutLength.Pixels(value));
        else style.SetWithoutNotification(LayoutProperties.MinHeight, LayoutLength.Pixels(value));
        if (horizontal) style.SetWithoutNotification(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        else style.SetWithoutNotification(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
    }
    private static void SetEdgesZero(LocalStyle style)
    {
        style.SetWithoutNotification(LayoutProperties.MarginLeft, 0); style.SetWithoutNotification(LayoutProperties.MarginRight, 0);
        style.SetWithoutNotification(LayoutProperties.MarginTop, 0); style.SetWithoutNotification(LayoutProperties.MarginBottom, 0);
        style.SetWithoutNotification(LayoutProperties.PaddingLeft, 0); style.SetWithoutNotification(LayoutProperties.PaddingRight, 0);
        style.SetWithoutNotification(LayoutProperties.PaddingTop, 0); style.SetWithoutNotification(LayoutProperties.PaddingBottom, 0);
        style.SetWithoutNotification(LayoutProperties.BorderLeftWidth, LayoutLength.Pixels(0)); style.SetWithoutNotification(LayoutProperties.BorderRightWidth, LayoutLength.Pixels(0));
        style.SetWithoutNotification(LayoutProperties.BorderTopWidth, LayoutLength.Pixels(0)); style.SetWithoutNotification(LayoutProperties.BorderBottomWidth, LayoutLength.Pixels(0));
    }
    private static void ValidateNonNegative(double value, string name)
    { if (!double.IsFinite(value) || value < 0) throw new ArgumentOutOfRangeException(name); }
}
