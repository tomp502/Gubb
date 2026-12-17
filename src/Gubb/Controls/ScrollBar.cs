using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Themes;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>Specifies which scroll offset a <see cref="ScrollBar"/> controls.</summary>
public enum ScrollBarOrientation
{
    /// <summary>Controls the viewport's vertical offset.</summary>
    Vertical,

    /// <summary>Controls the viewport's horizontal offset.</summary>
    Horizontal
}

/// <summary>A themed scrollbar for one scroll viewport.</summary>
public class ScrollBar : Control
{
    internal override string TestingControlKind => "ScrollBar";
    internal override bool HandlesDocumentPageNavigation => true;
    private sealed record PointerAdmission(ControlCoordinator.PointerOwnerGeometry OwnerGeometry,
        long InputRevision, long FocusRevision, long InteractionGeneration, long AttachmentVersion,
        ControlCoordinator.DisableRevisionStamp DisableStamp);
    private sealed class PointerOperation(PointerAdmission admission)
    {
        internal PointerAdmission Admission { get; } = admission;
        internal ControlCoordinator.PhysicalPointerCaptureState Capture { get; set; }
        internal PointerGeometry Geometry { get; set; }
        internal long Identity { get; set; }
        internal InputPressRootStamp RootStamp { get; set; }
        internal PointerGesture? Gesture { get; set; }
    }
    private PointerOperation? _pointerOperation;

    internal override UiElement? ResolvePublicHitOwner(Control hit) => ReferenceEquals(hit, this) ? this : null;

    internal override object? CaptureOwnedPointerOperationAdmission(Control target, double x, double y,
        LogicalBounds bounds, LogicalBounds drawingBounds, LogicalBounds clip, bool hasHostViewport,
        LogicalBounds hostViewport, ControlCoordinator root)
    {
        if (!ReferenceEquals(target, this) || !double.IsFinite(x) || !double.IsFinite(y) ||
            !root.TryCapturePointerOwnerGeometry(this, null, out ControlCoordinator.PointerOwnerGeometry geometry) ||
            geometry.Bounds != bounds || geometry.DrawingBounds != drawingBounds || geometry.Clip != clip) return null;
        return new PointerAdmission(geometry, root.InputRevision, root.KeyboardFocusRevision,
            root.InteractionGeneration, AttachmentVersion, root.CaptureDisableRevisionStampForOwner(this));
    }

    internal override bool IsOwnedPointerOperationAdmissionCurrent(Control target, object admission,
        ControlCoordinator root) => admission is PointerAdmission captured && ReferenceEquals(target, this) &&
        IsCurrentAdmission(captured, root);

    internal override bool TryBeginOwnedPointerOperation(Control target, object admission, double x, double y,
        bool hasHostViewport, LogicalBounds hostViewport, ControlCoordinator root, out object? token)
    {
        token = null;
        if (admission is not PointerAdmission captured || !ReferenceEquals(target, this) ||
            !IsCurrentAdmission(captured, root) || !TryGetInteractivePointerGeometry(root, out PointerGeometry geometry)) return true;
        var operation = new PointerOperation(captured) { Geometry = geometry };
        _pointerOperation = operation;
        token = operation;
        return true;
    }

    internal override bool CompleteOwnedPointerOperationBegin(object admission, object token, double x, double y,
        ControlCoordinator.PhysicalPointerCaptureState physicalCapture, ControlCoordinator root)
    {
        if (admission is not PointerAdmission captured || token is not PointerOperation operation ||
            !ReferenceEquals(_pointerOperation, operation) || !ReferenceEquals(operation.Admission, captured) ||
            !root.IsCurrentPhysicalPointerCapture(this, token, this, physicalCapture)) return false;
        operation.Capture = physicalCapture;
        operation.Identity = physicalCapture.InteractionGeneration;
        operation.RootStamp = new(physicalCapture.InputRevision, physicalCapture.FocusRevision);
        bool CaptureCurrent() => root.IsCurrentPhysicalPointerCapture(this, operation, this, operation.Capture) &&
            operation.Capture.DisableStamp is { IsCurrent: true } && operation.Capture.OwnerDisableStamp.IsCurrent &&
            root.TryGetScrollBarGeometry(this, out PointerGeometry current) && current == operation.Geometry;
        if (!root.SetActivePathGuarded(this, CaptureCurrent) || !CaptureCurrent()) return false;
        bool began = BeginPointerGestureAfterActivePath(operation.Identity, operation.RootStamp, x, y,
            operation.Geometry, CaptureCurrent);
        operation.Gesture = _pointerGesture;
        if (!began || !ReferenceEquals(operation.Gesture, _pointerGesture) ||
            !IsCurrentOperation(operation, root, requireCurrentGeometry: true)) return false;
        if (ConsumePointerGestureRefresh(operation.Identity)) root.NotifyInputOwnerChanged();
        return IsCurrentOperation(operation, root, requireCurrentGeometry: true);
    }

    internal override void AbandonOwnedPointerOperationBegin(object admission, object token,
        ControlCoordinator root)
    {
        if (token is PointerOperation operation && ReferenceEquals(_pointerOperation, operation))
        {
            if (operation.Gesture is { } gesture) ClearRetiredPointerGesture(RetirePointerGesture(gesture.Identity, discardPendingOffset: true));
            _pointerOperation = null;
        }
    }

    internal override bool OwnsPointerOperationToken(object token) =>
        token is PointerOperation operation && ReferenceEquals(_pointerOperation, operation);

    internal override bool OwnsPointerOperationLifecycleToken(object token) => OwnsPointerOperationToken(token);

    internal override bool SuppressFocusTraversalAndPointerWheel(object token) => OwnsPointerOperationToken(token);

    internal override bool CancelPointerOperationDuringPreparation(object token) => OwnsPointerOperationToken(token);

    internal override bool IsOwnedPointerOperationCurrent(object token, ControlCoordinator root,
        bool requireCurrentGeometry = true) => token is PointerOperation operation &&
        ReferenceEquals(_pointerOperation, operation) && IsCurrentOperation(operation, root, requireCurrentGeometry);

    internal override bool MoveOwnedPointerOperation(object token, double x, double y, ControlCoordinator root)
    {
        if (token is not PointerOperation operation || !ReferenceEquals(_pointerOperation, operation)) return false;
        root.EnsureCurrentForOwner();
        if (!IsCurrentOperation(operation, root, requireCurrentGeometry: true) ||
            !root.TryAdvancePhysicalPointerCaptureInputRevision(this, token, this, operation.Capture,
                out ControlCoordinator.PhysicalPointerCaptureState nextCapture)) return false;
        operation.Capture = nextCapture;
        InputPressRootStamp previous = operation.RootStamp;
        InputPressRootStamp next = new(nextCapture.InputRevision, nextCapture.FocusRevision);
        if (!TryAdvancePointerGestureRevisions(operation.Identity, previous, next) ||
            !ReferenceEquals(_pointerGesture, operation.Gesture) ||
            !root.TryGetScrollBarGeometry(this, out PointerGeometry geometry) || geometry != operation.Geometry) return false;
        operation.RootStamp = next;
        bool Current() => IsCurrentOperation(operation, root, requireCurrentGeometry: true);
        root.SetPointer(x, y);
        if (!root.SetHoverAtGuarded(x, y, Current) || !Current() ||
            !root.EnsureCurrentForInput() || !Current()) return false;
        if (!UpdateCapturedPointerGesture(operation.Identity, next, x, y, operation.Geometry, Current)) return false;
        if (ConsumePointerGestureRefresh(operation.Identity)) root.NotifyInputOwnerChanged();
        return Current();
    }

    internal override bool TryReserveOwnedPointerRelease(object token, double x, double y,
        ControlCoordinator root, out object? reservation)
    {
        reservation = null;
        if (token is not PointerOperation operation || !ReferenceEquals(_pointerOperation, operation)) return false;
        if (!IsCurrentOperation(operation, root, requireCurrentGeometry: true) ||
            !root.TryGetScrollBarGeometry(this, out PointerGeometry geometry) || geometry != operation.Geometry)
        {
            CancelOwnedPointerOperation(token, root, reconciliation: true);
            return true;
        }
        reservation = operation;
        return true;
    }

    internal override bool CompleteOwnedPointerRelease(object token, object reservation, double x, double y,
        ControlCoordinator root)
    {
        if (token is not PointerOperation operation || !ReferenceEquals(reservation, operation) ||
            !ReferenceEquals(_pointerOperation, operation) || operation.Gesture is not { } gesture ||
            !IsCurrentOperation(operation, root, requireCurrentGeometry: true)) return true;
        if (!root.TryAdvancePhysicalPointerCaptureInputRevision(this, token, this, operation.Capture,
            out ControlCoordinator.PhysicalPointerCaptureState nextCapture)) return true;
        operation.Capture = nextCapture;
        InputPressRootStamp previous = operation.RootStamp;
        InputPressRootStamp next = new(nextCapture.InputRevision, nextCapture.FocusRevision);
        if (!TryAdvancePointerGestureRevisions(operation.Identity, previous, next))
        {
            CancelOwnedPointerOperation(token, root, reconciliation: true);
            return true;
        }
        operation.RootStamp = next;
        bool Current() => IsCurrentOperation(operation, root, requireCurrentGeometry: true);
        root.SetPointer(x, y);
        if (!root.SetHoverAtGuarded(x, y, Current) || !Current() ||
            !root.EnsureCurrentForInput() || !Current())
        {
            CancelOwnedPointerOperation(token, root, reconciliation: true);
            return true;
        }
        if (!PrepareCapturedPointerGestureRelease(operation.Identity, next, x, y, operation.Geometry) ||
            !ReferenceEquals(_pendingPointerRelease, gesture))
        {
            CancelOwnedPointerOperation(token, root, reconciliation: true);
            return true;
        }
        CompletePointerOperationRelease(operation, gesture, root);
        return true;
    }

    internal override bool CancelOwnedPointerOperation(object token, ControlCoordinator root,
        bool reconciliation)
    {
        if (token is not PointerOperation operation || !ReferenceEquals(_pointerOperation, operation)) return false;
        RetirePointerOperation(operation, root, discardPendingOffset: true);
        return true;
    }

    internal override bool ReconcileOwnedPointerOperation(object token, BlockLayoutResult? candidate,
        bool afterLayout, bool validatePointerOwnerGeometry, ControlCoordinator root)
    {
        if (token is not PointerOperation operation || !ReferenceEquals(_pointerOperation, operation) ||
            !IsCurrentOperation(operation, root, requireCurrentGeometry: false) ||
            afterLayout && !root.IsPointerOperationTargetVisibleInCandidate(this)) return false;
        if (!validatePointerOwnerGeometry) return true;
        return root.TryGetScrollBarGeometry(this, candidate, out PointerGeometry geometry) && geometry == operation.Geometry;
    }

    internal override bool RefreshOwnedPointerOperation(object token, ControlCoordinator root)
    {
        if (token is not PointerOperation operation || !ReferenceEquals(_pointerOperation, operation)) return false;
        return root.SetActivePathGuarded(this, () => IsCurrentOperation(operation, root, requireCurrentGeometry: false));
    }

    private bool IsCurrentAdmission(PointerAdmission admission, ControlCoordinator root) =>
        !root.HasInputOwner && root.InputRevision == admission.InputRevision &&
        root.KeyboardFocusRevision == admission.FocusRevision && root.InteractionGeneration == admission.InteractionGeneration &&
        !IsDisposed && IsAttached && AttachmentVersion == admission.AttachmentVersion && admission.DisableStamp.IsCurrent &&
        root.TryCapturePointerOwnerGeometry(this, null, out ControlCoordinator.PointerOwnerGeometry current) &&
        current == admission.OwnerGeometry;

    private bool IsCurrentOperation(PointerOperation operation, ControlCoordinator root, bool requireCurrentGeometry)
    {
        PointerGesture? gesture = operation.Gesture;
        if (!ReferenceEquals(_pointerOperation, operation) || gesture is null || !ReferenceEquals(_pointerGesture, gesture) ||
            IsDisposed || !IsAttached || AttachmentVersion != operation.Capture.TargetAttachment || !IsEnabled ||
            operation.Capture.DisableStamp is not { IsCurrent: true } || !operation.Capture.OwnerDisableStamp.IsCurrent ||
            !root.IsCurrentPhysicalPointerCapture(this, operation, this, operation.Capture) ||
            gesture.Identity != operation.Identity || gesture.RootStamp != operation.RootStamp ||
            !IsPointerGestureCurrent(operation.Identity, operation.RootStamp)) return false;
        return !requireCurrentGeometry || root.TryGetScrollBarGeometry(this, out PointerGeometry current) && current == operation.Geometry;
    }

    private void RetirePointerOperation(PointerOperation operation, ControlCoordinator root, bool discardPendingOffset)
    {
        PointerGesture? retired = operation.Gesture is { } gesture
            ? RetirePointerGesture(gesture.Identity, discardPendingOffset)
            : null;
        if (ReferenceEquals(_pointerOperation, operation)) _pointerOperation = null;
        try
        {
            if (!root.TryRetirePhysicalPointerCapture(this, operation, this, operation.Capture,
                out ControlCoordinator.MenuInputState retiredState)) return;
            bool CleanupCurrent() => root.IsRetiredPhysicalPointerGrantCurrent(operation.Capture,
                retiredState) && (retired is null ||
                    IsRetiredPointerGestureCleanupCurrent(retired, rootRetired: true));
            if (CleanupCurrent()) root.SetActivePathGuarded(null, CleanupCurrent);
            if (CleanupCurrent()) root.ReleaseRetiredContentPointerCapture(retiredState);
        }
        finally { ClearRetiredPointerGesture(retired); }
    }

    private void CompletePointerOperationRelease(PointerOperation operation, PointerGesture retired,
        ControlCoordinator root)
    {
        bool retiredCapture = false;
        ControlCoordinator.MenuInputState retiredState = default;
        _pointerOperation = null;
        try
        {
            if (ReferenceEquals(_pendingPointerRelease, retired) && ReferenceEquals(operation.Gesture, retired))
                retired.OwnerOperation?.Retire();
            if (!root.TryRetirePhysicalPointerCapture(this, operation, this, operation.Capture, out retiredState)) return;
            retiredCapture = true;
            bool CleanupCurrent() => retiredCapture && root.IsRetiredPhysicalPointerGrantCurrent(operation.Capture,
                retiredState) && IsRetiredPointerGestureCleanupCurrent(retired, rootRetired: true);
            if (!CleanupCurrent() || !root.SetActivePathGuarded(null, CleanupCurrent) || !CleanupCurrent()) return;
            if (!root.ReleaseRetiredContentPointerCapture(retiredState) || !CleanupCurrent()) return;
            root.EnsureCurrentForOwner();
            bool PublishCurrent() => CleanupCurrent() && !IsDisposed && !_viewport.IsDisposed &&
                AttachmentVersion == operation.Geometry.BarAttachmentVersion &&
                _viewport.AttachmentVersion == operation.Geometry.ViewportAttachmentVersion &&
                IsRetiredPointerGesturePublishCurrent(retired,
                rootRetired: true, ownerEnabled: IsEnabled && _viewport.IsScrollInputEnabled(root),
                geometryCurrent: root.TryGetScrollBarGeometry(this, out PointerGeometry current) && current == operation.Geometry);
            if (retired.HasReleaseOffset && PublishCurrent())
            {
                bool changed = CompleteRetiredPointerGesture(retired, PublishCurrent);
                if (changed && PublishCurrent()) root.NotifyInputOwnerChanged();
            }
        }
        finally { ClearRetiredPointerGesture(retired); }
    }
    internal override UiElement? ResolveInputFocusTarget() => this;
    internal override bool IsTabTraversalCandidate => CanReceiveKeyboardFocus;
    internal override bool? EnabledSelectorState => IsEnabledForSelector;
    internal override FrameworkStateDefaults GetFrameworkStateDefaults() =>
        new(_orientation == ScrollBarOrientation.Vertical
            ? FrameworkStyleDefaults.ScrollBarDefaultTrackWidth
            : FrameworkStyleDefaults.ScrollBarDefaultTrackHeight,
            FrameworkStyleDefaults.ScrollBarMinimumThumbLength);
    internal override bool AddFrameworkStyleContribution(UiElement element, StyleResolver.FrameworkStyleContribution contribution)
    {
        if (ReferenceEquals(element, this))
        {
            contribution.Discover(_orientation == ScrollBarOrientation.Vertical
                ? LayoutProperties.Width : LayoutProperties.Height);
            contribution.Discover(StyleProperties.ScrollBarMinimumThumbLength);
        }
        return false;
    }
    internal const double ThumbWidth = 8;
    internal const double WheelStep = 48;
    internal readonly record struct PointerGeometry(LogicalBounds Track, LogicalBounds TrackClip,
        LogicalBounds ViewportBounds, LogicalBounds ViewportClip, double Extent, double ViewportLength,
        double MinimumThumbLength, ScrollBarOrientation Orientation, long BarAttachmentVersion, long ViewportAttachmentVersion)
    {
        internal double TrackLength => Orientation == ScrollBarOrientation.Vertical ? Track.Height : Track.Width;
    }
    internal sealed class PointerGesture(long identity, long attachmentVersion, InputPressRootStamp rootStamp,
        double grabOffset, bool dragging, PointerGeometry geometry, IScrollBarViewportOperation? ownerOperation)
    {
        internal long Identity { get; } = identity;
        internal long AttachmentVersion { get; } = attachmentVersion;
        internal InputPressRootStamp RootStamp { get; set; } = rootStamp;
        internal double GrabOffset { get; } = grabOffset;
        internal bool Dragging { get; } = dragging;
        internal PointerGeometry Geometry { get; } = geometry;
        internal IScrollBarViewportOperation? OwnerOperation { get; } = ownerOperation;
        internal bool NeedsRefresh { get; set; }
        internal double? ReleaseOffset { get; set; }
        internal bool HasReleaseOffset => ReleaseOffset.HasValue;
    }
    private readonly ScrollViewport _viewport;

    internal override void CollectDisableDependencies(UiElement dependent,
        DisableRevisionDependencyContext context, Action<UiElement> add)
    {
        if (!ReferenceEquals(this, dependent)) return;
        if (context != DisableRevisionDependencyContext.Direct)
        {
            base.CollectDisableDependencies(dependent, context, add);
            return;
        }
        add(this);
        ScrollViewport viewport = Viewport;
        add(viewport);
        for (UiNode? node = viewport.Parent; node is not null; node = node.Parent)
            if (node is UiElement owner && owner.TryCollectScrollBarDisableDependencies(this, add)) break;
    }
    private readonly ScrollBarOrientation _orientation;
    private PointerGesture? _pointerGesture;
    private PointerGesture? _pendingPointerRelease;

    /// <summary>Creates a vertical scrollbar for a viewport.</summary>
    /// <param name="viewport">The viewport whose vertical scroll offset this bar changes.</param>
    /// <exception cref="ArgumentNullException"><paramref name="viewport"/> is <see langword="null"/>.</exception>
    public ScrollBar(ScrollViewport viewport) : this(viewport, ScrollBarOrientation.Vertical) { }

    /// <summary>Initialises a derived scrollbar from viewport and orientation data in a compiled control construction.</summary>
    /// <param name="construction">The construction supplied by the compiled-control factory.</param>
    protected ScrollBar(Gubb.Compilation.CompiledControlConstruction construction)
        : this(construction.GetData<Gubb.Compilation.CompiledControlConstructionData.ScrollBar>().Viewport,
            construction.GetData<Gubb.Compilation.CompiledControlConstructionData.ScrollBar>().Orientation) { }

    /// <summary>Creates a scrollbar for one axis of a viewport.</summary>
    /// <param name="viewport">The viewport whose scroll offset this bar changes.</param>
    /// <param name="orientation">The axis controlled by the bar.</param>
    /// <exception cref="ArgumentNullException"><paramref name="viewport"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="orientation"/> is not a defined value.</exception>
    public ScrollBar(ScrollViewport viewport, ScrollBarOrientation orientation)
    {
        _viewport = viewport ?? throw new ArgumentNullException(nameof(viewport));
        if (!Enum.IsDefined(orientation)) throw new ArgumentOutOfRangeException(nameof(orientation));
        _orientation = orientation;
        AddClass("gubb-scrollbar");
    }

    internal ScrollViewport Viewport { get { VerifyOwnerThread(); ValidateViewport(); return _viewport; } }
    internal ScrollBarOrientation Orientation => _orientation;
    internal double Extent => _orientation == ScrollBarOrientation.Vertical ? _viewport.CommittedScrollExtent : _viewport.CommittedScrollExtentX;
    internal double ViewportLength => _orientation == ScrollBarOrientation.Vertical ? _viewport.CommittedScrollViewportHeight : _viewport.CommittedScrollViewportWidth;
    internal bool HasScrollableRange => HasPositiveScrollRange(Extent, ViewportLength);
    internal override bool IsCaptureEligible(BlockLayoutResult? completedLayout)
    {
        VerifyOwnerThread();
        if (completedLayout is null) return HasScrollableRange;
        if (!completedLayout.TryGetScrollState(Viewport, out var state)) return false;
        return Orientation == ScrollBarOrientation.Vertical
            ? state.ModeY == OverflowMode.Auto && HasPositiveScrollRange(state.ExtentY, state.Height)
            : state.ModeX == OverflowMode.Auto && HasPositiveScrollRange(state.ExtentX, state.Width);
    }
    internal bool CanReceiveKeyboardFocus
    {
        get
        {
            if (!HasScrollableRange) return false;
            for (UiElement? current = Parent; current is not null; current = current.Parent)
                if (!current.AllowsDescendantScrollBarKeyboardFocus) return false;
            return true;
        }
    }
    internal double Offset => _orientation == ScrollBarOrientation.Vertical ? _viewport.ScrollOffsetY : _viewport.ScrollOffsetX;
    internal void SetScrollOffset(double value) { if (_orientation == ScrollBarOrientation.Vertical) _viewport.ScrollTo(value); else _viewport.ScrollTo(value, _viewport.ScrollOffsetForLayout); }
    internal void MoveScrollOffset(double value) { if (_orientation == ScrollBarOrientation.Vertical) _viewport.ScrollBy(value); else _viewport.ScrollBy(value, 0); }

    internal bool HasInteractiveTrack(LogicalBounds track)
    {
        LogicalBounds thumb = ThumbBounds(track, Extent, ViewportLength, Offset, Orientation, CaptureMinimumThumbLength());
        double length = Orientation == ScrollBarOrientation.Vertical ? thumb.Height : thumb.Width;
        double trackLength = Orientation == ScrollBarOrientation.Vertical ? track.Height : track.Width;
        return HasPositiveScrollRange(Extent, ViewportLength) && trackLength - length > 0;
    }

    internal bool HasInteractiveTrack(PointerGeometry geometry)
    {
        LogicalBounds thumb = ThumbBounds(geometry.Track, geometry.Extent, geometry.ViewportLength, Offset,
            geometry.Orientation, geometry.MinimumThumbLength);
        double length = geometry.Orientation == ScrollBarOrientation.Vertical ? thumb.Height : thumb.Width;
        return HasPositiveScrollRange(geometry.Extent, geometry.ViewportLength) && geometry.TrackLength - length > 0;
    }

    internal bool TryCreatePointerGeometry(LogicalBounds track, LogicalBounds trackClip,
        LogicalBounds viewportBounds, LogicalBounds viewportClip, double extentX, double extentY,
        double viewportWidth, double viewportHeight, OverflowMode modeX, OverflowMode modeY,
        out PointerGeometry geometry)
    {
        geometry = default;
        bool vertical = Orientation == ScrollBarOrientation.Vertical;
        if (IsDisposed || !IsAttached || Viewport.IsDisposed || !Viewport.IsEnabled ||
            (vertical ? modeY != OverflowMode.Auto : modeX != OverflowMode.Auto)) return false;
        double extent = vertical ? extentY : extentX;
        double viewportLength = vertical ? viewportHeight : viewportWidth;
        if (!double.IsFinite(track.X) || !double.IsFinite(track.Y) || !double.IsFinite(track.Width) ||
            !double.IsFinite(track.Height) || track.Width <= 0 || track.Height <= 0 ||
            !double.IsFinite(extent) || !double.IsFinite(viewportLength) || extent < 0 || viewportLength <= 0 ||
            Math.Min(track.Right, trackClip.Right) <= Math.Max(track.X, trackClip.X) ||
            Math.Min(track.Bottom, trackClip.Bottom) <= Math.Max(track.Y, trackClip.Y) ||
            Math.Min(viewportBounds.Right, viewportClip.Right) <= Math.Max(viewportBounds.X, viewportClip.X) ||
            Math.Min(viewportBounds.Bottom, viewportClip.Bottom) <= Math.Max(viewportBounds.Y, viewportClip.Y)) return false;
        geometry = new(track, trackClip, viewportBounds, viewportClip, extent, viewportLength, CaptureMinimumThumbLength(), Orientation,
            AttachmentVersion, Viewport.AttachmentVersion);
        return true;
    }

    internal PointerGeometry? CurrentPointerGeometry => _pointerGesture?.Geometry ?? _pendingPointerRelease?.Geometry;

    internal override bool IsPointerGestureCurrent(long identity, InputPressRootStamp rootStamp)
    {
        VerifyOwnerThread();
        return _pointerGesture is { } gesture && gesture.Identity == identity && gesture.RootStamp == rootStamp &&
            IsCurrentPointerGesture(gesture) && (gesture.OwnerOperation is null ||
                gesture.OwnerOperation.IsCurrent(rootStamp.InputRevision, rootStamp.FocusRevision, identity));
    }

    internal override bool BeginPointerGesture(long identity, InputPressRootStamp rootStamp, double x, double y,
        LogicalBounds track, Func<bool> continuationCurrent, PointerClickInfo? clickInfo = null, bool extendSelection = false,
        LogicalBounds? clip = null)
    {
        var geometry = new PointerGeometry(track, clip ?? track, default, default, Extent, ViewportLength,
            CaptureMinimumThumbLength(), Orientation, AttachmentVersion, Viewport.AttachmentVersion);
        return BeginCapturedPointerGesture(identity, rootStamp, x, y, geometry, null, continuationCurrent);
    }

    internal bool BeginPointerGestureAfterActivePath(long identity, InputPressRootStamp rootStamp, double x, double y,
        PointerGeometry geometry, Func<bool> continuationCurrent)
    {
        VerifyOwnerThread();
        if (!continuationCurrent()) return false;
        UiElement? viewportOwner = null;
        for (UiNode? node = Viewport; node is not null; node = node.Parent)
            if (node is UiElement candidate && candidate.OwnsScrollBarViewport(Viewport))
            { viewportOwner = candidate; break; }

        IScrollBarViewportOperation? operation = viewportOwner?.BeginScrollBarViewportOperation(this,
            rootStamp.InputRevision, rootStamp.FocusRevision, identity);
        if (viewportOwner is not null && (operation is null ||
            !operation.IsCurrent(rootStamp.InputRevision, rootStamp.FocusRevision, identity)))
        {
            operation?.Retire();
            return false;
        }

        bool Current() => continuationCurrent() &&
            (operation is null || operation.IsCurrent(rootStamp.InputRevision, rootStamp.FocusRevision, identity));
        if (!BeginCapturedPointerGesture(identity, rootStamp, x, y, geometry, operation, Current))
        {
            operation?.Retire();
            return false;
        }
        return IsPointerGestureCurrent(identity, rootStamp) && Current();
    }

    internal bool BeginCapturedPointerGesture(long identity, InputPressRootStamp rootStamp, double x, double y,
        PointerGeometry geometry, IScrollBarViewportOperation? ownerOperation, Func<bool> continuationCurrent)
    {
        VerifyOwnerThread();
        if (_pointerGesture is not null || IsDisposed || !IsAttached || !double.IsFinite(x) || !double.IsFinite(y) ||
            geometry.BarAttachmentVersion != AttachmentVersion || geometry.ViewportAttachmentVersion != Viewport.AttachmentVersion ||
            !continuationCurrent() || !HasInteractiveTrack(geometry)) return false;
        _pendingPointerRelease = null;
        double pointer = PointerCoordinate(x, y);
        LogicalBounds thumb = ThumbBounds(geometry.Track, geometry.Extent, geometry.ViewportLength, Offset,
            Orientation, geometry.MinimumThumbLength);
        double thumbStart = Orientation == ScrollBarOrientation.Vertical ? thumb.Y : thumb.X;
        double thumbEnd = Orientation == ScrollBarOrientation.Vertical ? thumb.Bottom : thumb.Right;
        bool dragging = pointer >= thumbStart && pointer <= thumbEnd;
        var gesture = new PointerGesture(identity, AttachmentVersion, rootStamp, dragging ? pointer - thumbStart : 0, dragging,
            geometry, ownerOperation);
        _pointerGesture = gesture;
        if (!dragging)
        {
            double delta = pointer < thumbStart ? -geometry.ViewportLength : geometry.ViewportLength;
            MoveScrollOffset(delta);
            gesture.NeedsRefresh = true;
        }
        return IsCurrentPointerGesture(gesture) && continuationCurrent();
    }

    internal override bool TryAdvancePointerGestureRevisions(long identity, InputPressRootStamp previousRootStamp,
        InputPressRootStamp currentRootStamp)
    {
        VerifyOwnerThread();
        PointerGesture? gesture = _pointerGesture;
        if (!IsCurrentPointerGesture(gesture) || gesture!.Identity != identity || gesture.RootStamp != previousRootStamp ||
            currentRootStamp.FocusRevision != previousRootStamp.FocusRevision ||
            currentRootStamp.InputRevision != unchecked(previousRootStamp.InputRevision + 1)) return false;
        if (gesture.OwnerOperation is { } operation && !operation.TryAdvance(previousRootStamp.InputRevision,
            currentRootStamp.InputRevision, currentRootStamp.FocusRevision, identity)) return false;
        gesture.RootStamp = currentRootStamp;
        return true;
    }

    internal override bool UpdatePointerGesture(long identity, InputPressRootStamp currentRootStamp,
        double x, double y, LogicalBounds track, Func<bool> continuationCurrent)
    {
        VerifyOwnerThread();
        PointerGesture? gesture = _pointerGesture;
        if (!double.IsFinite(x) || !double.IsFinite(y) || gesture is null || gesture.Identity != identity ||
            gesture.RootStamp != currentRootStamp || !IsPointerGestureCurrent(identity, currentRootStamp) || !continuationCurrent()) return false;
        if (!gesture.Dragging) return true;
        return ApplyPointerOffset(gesture, OffsetFromPointer(track, PointerCoordinate(x, y), gesture.GrabOffset,
                gesture.Geometry.MinimumThumbLength),
            continuationCurrent);
    }

    internal bool UpdateCapturedPointerGesture(long identity, InputPressRootStamp currentRootStamp, double x, double y,
        PointerGeometry currentGeometry, Func<bool> continuationCurrent)
    {
        VerifyOwnerThread();
        PointerGesture? gesture = _pointerGesture;
        if (gesture is null || gesture.Identity != identity || gesture.RootStamp != currentRootStamp ||
            gesture.Geometry != currentGeometry || !IsPointerGestureCurrent(identity, currentRootStamp) || !continuationCurrent()) return false;
        if (!gesture.Dragging) return true;
        return ApplyPointerOffset(gesture, OffsetFromPointer(gesture.Geometry.Track, PointerCoordinate(x, y), gesture.GrabOffset,
                gesture.Geometry.MinimumThumbLength),
            continuationCurrent);
    }

    internal override bool PreparePointerGestureRelease(long identity, InputPressRootStamp currentRootStamp,
        double x, double y, LogicalBounds track)
    {
        VerifyOwnerThread();
        PointerGesture? gesture = _pointerGesture;
        if (!double.IsFinite(x) || !double.IsFinite(y) || gesture is null || gesture.Identity != identity ||
            gesture.RootStamp != currentRootStamp || !IsPointerGestureCurrent(identity, currentRootStamp)) return false;
        if (!gesture.Dragging)
        {
            _pointerGesture = null;
            gesture.ReleaseOffset = null;
            _pendingPointerRelease = gesture;
            return true;
        }
        double offset = OffsetFromPointer(track, PointerCoordinate(x, y), gesture.GrabOffset, gesture.Geometry.MinimumThumbLength);
        if (!double.IsFinite(offset)) return false;
        gesture.ReleaseOffset = offset;
        _pendingPointerRelease = gesture;
        _pointerGesture = null;
        return true;
    }

    internal bool PrepareCapturedPointerGestureRelease(long identity, InputPressRootStamp currentRootStamp,
        double x, double y, PointerGeometry currentGeometry)
    {
        VerifyOwnerThread();
        PointerGesture? gesture = _pointerGesture;
        if (!double.IsFinite(x) || !double.IsFinite(y) || gesture is null || gesture.Identity != identity ||
            gesture.RootStamp != currentRootStamp || gesture.Geometry != currentGeometry ||
            !IsPointerGestureCurrent(identity, currentRootStamp)) return false;
        if (!gesture.Dragging)
        {
            _pointerGesture = null;
            gesture.ReleaseOffset = null;
            _pendingPointerRelease = gesture;
            return true;
        }
        double offset = OffsetFromPointer(gesture.Geometry.Track, PointerCoordinate(x, y), gesture.GrabOffset,
            gesture.Geometry.MinimumThumbLength);
        if (!double.IsFinite(offset)) return false;
        gesture.ReleaseOffset = offset;
        _pendingPointerRelease = gesture;
        _pointerGesture = null;
        return true;
    }

    internal PointerGesture? RetirePointerGesture(long identity, bool discardPendingOffset = false)
    {
        VerifyOwnerThread();
        if (_pendingPointerRelease is { } release && release.Identity == identity)
        {
            if (discardPendingOffset) release.ReleaseOffset = null;
            release.OwnerOperation?.Retire();
            return release;
        }
        if (_pointerGesture is not { } gesture || gesture.Identity != identity) return null;
        _pointerGesture = null;
        gesture.ReleaseOffset = null;
        _pendingPointerRelease = gesture;
        gesture.OwnerOperation?.Retire();
        return gesture;
    }

    internal bool IsRetiredPointerGestureCleanupCurrent(PointerGesture retired, bool rootRetired) =>
        retired.OwnerOperation is { } operation
            ? operation.IsRetiredCleanupCurrent(rootRetired)
            : rootRetired;

    internal bool IsRetiredPointerGesturePublishCurrent(PointerGesture retired, bool rootRetired,
        bool ownerEnabled, bool geometryCurrent) =>
        retired.OwnerOperation is { } operation
            ? operation.IsRetiredPublishCurrent(rootRetired, ownerEnabled, geometryCurrent)
            : rootRetired && ownerEnabled && geometryCurrent;

    internal bool CompleteRetiredPointerGesture(PointerGesture retired, Func<bool> continuationCurrent)
    {
        VerifyOwnerThread();
        if (!ReferenceEquals(_pendingPointerRelease, retired)) return false;
        if (IsDisposed || !IsAttached || AttachmentVersion != retired.AttachmentVersion || !continuationCurrent())
        {
            if (ReferenceEquals(_pendingPointerRelease, retired)) _pendingPointerRelease = null;
            return false;
        }
        if (!ReferenceEquals(_pendingPointerRelease, retired)) return false;
        double before = Offset;
        if (retired.ReleaseOffset is not double offset || before == offset)
        {
            _pendingPointerRelease = null;
            return false;
        }
        _pendingPointerRelease = null;
        SetScrollOffset(offset);
        return true;
    }

    internal void ClearRetiredPointerGesture(PointerGesture? retired)
    {
        if (IsDisposed) return;
        VerifyOwnerThread();
        if (retired is not null && ReferenceEquals(_pendingPointerRelease, retired)) _pendingPointerRelease = null;
    }

    internal override void CancelPointerGesture(long identity)
    {
        VerifyOwnerThread();
        if (_pointerGesture is { } gesture && gesture.Identity == identity)
        { gesture.OwnerOperation?.Retire(); _pointerGesture = null; }
        if (_pendingPointerRelease is { } release && release.Identity == identity)
        { release.OwnerOperation?.Retire(); _pendingPointerRelease = null; }
    }

    internal bool ConsumePointerGestureRefresh(long identity)
    {
        VerifyOwnerThread();
        PointerGesture? gesture = _pointerGesture;
        if (gesture is null || gesture.Identity != identity || !gesture.NeedsRefresh) return false;
        gesture.NeedsRefresh = false;
        return true;
    }

    internal bool KeyPressed(RangeControlKey key)
    {
        VerifyOwnerThread();
        switch (key)
        {
            case RangeControlKey.Up when Orientation == ScrollBarOrientation.Vertical: MoveScrollOffset(-WheelStep); break;
            case RangeControlKey.Down when Orientation == ScrollBarOrientation.Vertical: MoveScrollOffset(WheelStep); break;
            case RangeControlKey.Left when Orientation == ScrollBarOrientation.Horizontal: MoveScrollOffset(-WheelStep); break;
            case RangeControlKey.Right when Orientation == ScrollBarOrientation.Horizontal: MoveScrollOffset(WheelStep); break;
            case RangeControlKey.PageUp: MoveScrollOffset(-ViewportLength); break;
            case RangeControlKey.PageDown: MoveScrollOffset(ViewportLength); break;
            case RangeControlKey.Home: SetScrollOffset(0); break;
            case RangeControlKey.End: SetScrollOffset(double.MaxValue); break;
            default: return false;
        }
        return true;
    }

    internal override bool HandleFocusedRangeKey(ControlCoordinator root, RangeControlKey key, bool isRepeat,
        bool shift, bool control, bool alt, bool super) => HandleRangeKey(root, key, shift, control, alt, super,
            consumeFocusedNoOp: true);

    internal override bool HandleDocumentPageNavigation(ControlCoordinator root, EditorKey key,
        bool shift, bool control, bool alt, bool super)
    {
        if (key is not (EditorKey.PageUp or EditorKey.PageDown) || shift || control || alt || super) return false;
        return HandleRangeKey(root, key == EditorKey.PageDown ? RangeControlKey.PageDown : RangeControlKey.PageUp,
            shift, control, alt, super, consumeFocusedNoOp: true);
    }

    private bool HandleRangeKey(ControlCoordinator root, RangeControlKey key, bool shift, bool control,
        bool alt, bool super, bool consumeFocusedNoOp)
    {
        VerifyOwnerThread();
        if (!root.HasKeyboardFocus || !ReferenceEquals(root.CurrentFocusedControl, this) || !CanReceiveKeyboardFocus ||
            !root.IsCurrentKeyboardTargetForOwner(this, AttachmentVersion)) return false;
        long attachment = AttachmentVersion;
        long inputRevision = root.InputRevision, focusRevision = root.KeyboardFocusRevision,
            interactionGeneration = root.InteractionGeneration;
        ControlCoordinator.DisableRevisionStamp disableStamp = root.CaptureDisableRevisionStampForOwner(this);
        root.EnsureCurrentForOwner();
        if (!root.IsCurrentFocusedRangeOperation(this, attachment, inputRevision, focusRevision,
            interactionGeneration, disableStamp)) return consumeFocusedNoOp;
        if (shift || control || alt || super || !Viewport.IsScrollInputEnabled(root) || !KeyPressed(key))
            return consumeFocusedNoOp;
        if (root.IsCurrentFocusedRangeOperation(this, attachment, inputRevision, focusRevision,
            interactionGeneration, disableStamp)) root.NotifyInputOwnerChanged();
        return true;
    }

    internal double WheelOffset(double horizontal, double vertical) =>
        -(Orientation == ScrollBarOrientation.Vertical ? vertical : horizontal) * WheelStep;

    internal double WheelDistanceOffset(double horizontalDistance, double verticalDistance) =>
        Orientation == ScrollBarOrientation.Vertical ? verticalDistance : horizontalDistance;

    internal override bool HandlePointerWheel(ControlCoordinator root, double x, double y, double horizontal,
        double vertical, bool shift)
    {
        return ApplyWheel(root, WheelOffset(horizontal, vertical));
    }

    internal override bool HandlePointerWheelDistance(ControlCoordinator root, double x, double y,
        double horizontalDistance, double verticalDistance, bool shift)
    {
        return ApplyWheel(root, WheelDistanceOffset(horizontalDistance, verticalDistance));
    }

    private bool ApplyWheel(ControlCoordinator root, double distance)
    {
        if (IsDisposed || !double.IsFinite(distance) || distance == 0) return false;
        ScrollViewport viewport = Viewport;
        if (!TryGetInteractivePointerGeometry(root, out _)) return false;
        double horizontal = Orientation == ScrollBarOrientation.Horizontal ? distance : 0;
        double vertical = Orientation == ScrollBarOrientation.Vertical ? distance : 0;
        if (!viewport.CanScroll(horizontal, vertical)) return false;
        MoveScrollOffset(distance);
        root.NotifyInputOwnerChanged();
        return true;
    }

    private bool TryGetInteractivePointerGeometry(ControlCoordinator root, out PointerGeometry geometry)
    {
        geometry = default;
        return IsEnabled && root.TryGetScrollBarGeometry(this, out geometry) && HasInteractiveTrack(geometry);
    }

    private bool IsCurrentPointerGesture(PointerGesture? gesture) => gesture is not null &&
        ReferenceEquals(_pointerGesture, gesture) && !IsDisposed && IsAttached && AttachmentVersion == gesture.AttachmentVersion;

    private bool ApplyPointerOffset(PointerGesture gesture, double offset, Func<bool> continuationCurrent)
    {
        if (!double.IsFinite(offset) || !IsCurrentPointerGesture(gesture) || !continuationCurrent()) return false;
        if (offset == Offset) return true;
        SetScrollOffset(offset);
        gesture.NeedsRefresh = true;
        return IsCurrentPointerGesture(gesture) && continuationCurrent();
    }

    private double PointerCoordinate(double x, double y) => Orientation == ScrollBarOrientation.Vertical ? y : x;

    private double OffsetFromPointer(LogicalBounds track, double pointer, double grabOffset, double minimumThumbLength)
    {
        double range = Math.Max(0, Extent - ViewportLength);
        LogicalBounds thumb = ThumbBounds(track, Extent, ViewportLength, 0, Orientation, minimumThumbLength);
        double trackStart = Orientation == ScrollBarOrientation.Vertical ? track.Y : track.X;
        double trackLength = Orientation == ScrollBarOrientation.Vertical ? track.Height : track.Width;
        double thumbLength = Orientation == ScrollBarOrientation.Vertical ? thumb.Height : thumb.Width;
        double travel = trackLength - thumbLength;
        if (!double.IsFinite(pointer) || !double.IsFinite(grabOffset) || range <= 0 || travel <= 0) return double.NaN;
        double start = Math.Clamp(pointer - grabOffset, trackStart, trackStart + trackLength - thumbLength);
        return Math.Clamp((start - trackStart) / travel * range, 0, range);
    }

    internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default)
    {
        VerifyOwnerThread(); ValidateViewport();
        RgbaColor? track = TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> background) ? background.Value : null;
        RgbColor thumb = TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbColor> colour) ? colour.Value : FrameworkStyleDefaults.Foreground;
        var paint = new ScrollBarPaintStyle(
            TryGetEffectiveStyle(StyleProperties.ScrollBarThumbWidth, out EffectiveStyle<double?> width) ? width.Value : null,
            TryGetEffectiveStyle(StyleProperties.ScrollBarThumbRadius, out EffectiveStyle<double?> radius) ? radius.Value : null,
            TryGetEffectiveStyle(StyleProperties.ScrollBarThumbColor, out EffectiveStyle<RgbColor?> thumbColour) ? thumbColour.Value : null,
            TryGetEffectiveStyle(StyleProperties.ScrollBarTrackColor, out EffectiveStyle<RgbaColor?> trackColour) ? trackColour.Value : null);
        return new ScrollBarDrawing(context.SeparateBlockDecoration ? null : track, thumb, Extent, ViewportLength, Offset,
            _orientation, DrawingStyleCapture.CaptureCompiledRangeFace(this), paint, CaptureMinimumThumbLength());
    }

    private void ValidateViewport()
    {
        if (_viewport.IsDisposed) throw new ObjectDisposedException(nameof(ScrollViewport));
        if (OwnerThreadId is not int ownerThreadId) return;
        if (_viewport.OwnerThreadId != ownerThreadId) throw new InvalidOperationException("A scrollbar and its viewport must belong to the same attached UI tree.");
        UiElement TreeRoot(UiElement element) { while (element.Parent is { } parent) element = parent; return element; }
        if (!ReferenceEquals(TreeRoot(this), TreeRoot(_viewport))) throw new InvalidOperationException("A scrollbar and its viewport must belong to the same attached UI tree.");
    }

    internal override void ReleaseOwnedResources()
    {
        PointerGesture? active = _pointerGesture;
        PointerGesture? pending = _pendingPointerRelease;
        _pointerOperation = null;
        _pointerGesture = null;
        _pendingPointerRelease = null;

        IScrollBarViewportOperation? activeOperation = active?.OwnerOperation;
        IScrollBarViewportOperation? pendingOperation = pending?.OwnerOperation;
        List<Exception>? errors = null;
        if (activeOperation is not null)
        {
            try { activeOperation.Retire(); }
            catch (Exception error) { (errors ??= []).Add(error); }
        }
        if (pendingOperation is not null && !ReferenceEquals(pendingOperation, activeOperation))
        {
            try { pendingOperation.Retire(); }
            catch (Exception error) { (errors ??= []).Add(error); }
        }
        if (errors is { Count: 1 }) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();
        if (errors is { Count: > 1 }) throw new AggregateException("One or more errors occurred while disposing scrollbar gestures.", errors);
    }

    private double CaptureMinimumThumbLength() => TryGetEffectiveStyle(StyleProperties.ScrollBarMinimumThumbLength,
        out EffectiveStyle<double> value) ? value.Value : FrameworkStyleDefaults.ScrollBarMinimumThumbLength.Value.Value;

    internal static LogicalBounds ThumbBounds(LogicalBounds track, double extent, double viewportLength, double offset,
        ScrollBarOrientation orientation, double? minimumThumbLength = null)
    {
        double trackLength = orientation == ScrollBarOrientation.Vertical ? track.Height : track.Width;
        double minimumLength = minimumThumbLength ?? FrameworkStyleDefaults.ScrollBarMinimumThumbLength.Value.Value;
        if (!double.IsFinite(track.Width) || !double.IsFinite(track.Height) || track.Width <= 0 || track.Height <= 0 ||
            !double.IsFinite(extent) || !double.IsFinite(viewportLength) || !double.IsFinite(offset) ||
            !double.IsFinite(minimumLength) || minimumLength < 0 || extent < 0 || viewportLength <= 0) return default;
        double range = Math.Max(0, extent - viewportLength);
        double thumbLength = range == 0 ? trackLength : Math.Min(trackLength, Math.Max(minimumLength, trackLength * viewportLength / extent));
        double travel = trackLength - thumbLength;
        double start = (orientation == ScrollBarOrientation.Vertical ? track.Y : track.X) +
            (range > 0 && travel > 0 ? travel * Math.Clamp(offset / range, 0, 1) : 0);
        if (orientation == ScrollBarOrientation.Vertical)
            return new LogicalBounds(track.X + (track.Width - Math.Min(ThumbWidth, track.Width)) / 2, start, Math.Min(ThumbWidth, track.Width), thumbLength);
        return new LogicalBounds(start, track.Y + (track.Height - Math.Min(ThumbWidth, track.Height)) / 2, thumbLength, Math.Min(ThumbWidth, track.Height));
    }

    internal static bool HasPositiveScrollRange(double extent, double viewportLength) =>
        double.IsFinite(extent) && double.IsFinite(viewportLength) && viewportLength > 0 && extent > viewportLength;
}

internal sealed record ScrollBarDrawing(RgbaColor? TrackColour, RgbColor ThumbColour, double Extent,
    double ViewportLength, double Offset, ScrollBarOrientation Orientation,
    CapturedBoxDecoration? CompiledFace = null, ScrollBarPaintStyle? PaintStyle = null,
    double? MinimumThumbLength = null) : ControlDrawing
{
    internal override void Draw(IControlDrawingContext context, double width, double height)
    {
        if (width <= 0 || height <= 0 || !ScrollBar.HasPositiveScrollRange(Extent, ViewportLength)) return;
        var track = new LogicalBounds(0, 0, width, height);
        if (PaintStyle?.TrackColour is { } authoredTrackColour) context.FillRectangle(track, authoredTrackColour);
        else if (TrackColour is { } trackColour) context.FillRectangle(track, trackColour);
        LogicalBounds thumb = ScrollBar.ThumbBounds(track, Extent, ViewportLength, Offset, Orientation,
            MinimumThumbLength ?? FrameworkStyleDefaults.ScrollBarMinimumThumbLength.Value.Value);
        if (thumb.Width > 0 && thumb.Height > 0)
            DrawThumb(context, track, thumb, Orientation, PaintStyle, ThumbColour, CompiledFace);
    }

    internal static LogicalBounds PaintBounds(LogicalBounds track, LogicalBounds thumb,
        ScrollBarOrientation orientation, double? requestedWidth)
    {
        if (requestedWidth is not double width) return thumb;
        if (orientation == ScrollBarOrientation.Vertical)
        {
            width = Math.Min(width, track.Width);
            return new LogicalBounds(track.X + (track.Width - width) / 2, thumb.Y, width, thumb.Height);
        }
        width = Math.Min(width, track.Height);
        return new LogicalBounds(thumb.X, track.Y + (track.Height - width) / 2, thumb.Width, width);
    }

    internal static void DrawThumb(IControlDrawingContext context, LogicalBounds track, LogicalBounds thumb,
        ScrollBarOrientation orientation, ScrollBarPaintStyle? paintStyle, RgbColor fallbackColour,
        CapturedBoxDecoration? compiledFace)
    {
        thumb = PaintBounds(track, thumb, orientation, paintStyle?.ThumbWidth);
        if (thumb.Width <= 0 || thumb.Height <= 0) return;
        RgbColor colour = paintStyle?.ThumbColour ?? fallbackColour;
        double? radius = paintStyle?.ThumbRadius;
        if (compiledFace is { } face)
        {
            if (paintStyle?.ThumbColour is { } authoredColour)
                face = face with { Background = new RgbaColor(authoredColour.R, authoredColour.G, authoredColour.B, byte.MaxValue) };
            else if (radius is > 0)
            {
                if (face.BackgroundImage is null && face.Background is null)
                    face = face with { Background = new RgbaColor(colour.R, colour.G, colour.B, byte.MaxValue) };
            }
            else if (face.BackgroundImage is null) context.FillRectangle(thumb, colour);
            if (radius is double explicitRadius) face = face with { Radius = ClampRadius(explicitRadius, thumb) };
            ControlFrame.DrawDecoration(context, thumb, face);
        }
        else if (radius is double roundedRadius && roundedRadius > 0)
            context.DrawRoundedBox(thumb, ClampRadius(roundedRadius, thumb),
                new RgbaColor(colour.R, colour.G, colour.B, byte.MaxValue), 0, null, null);
        else context.FillRectangle(thumb, colour);
    }

    private static double ClampRadius(double radius, LogicalBounds thumb) =>
        Math.Min(radius, Math.Min(thumb.Width, thumb.Height) / 2);
}

internal sealed record ScrollBarPaintStyle(double? ThumbWidth = null, double? ThumbRadius = null,
    RgbColor? ThumbColour = null, RgbaColor? TrackColour = null);
