using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

internal readonly record struct ListViewCheckGeometry(LogicalBounds RowBorderBounds, LogicalBounds RowContentBounds, LogicalBounds Clip,
    LogicalBounds FirstCellSlot, LogicalBounds MarkerBounds, ListViewCellInsets CellInsets);

internal readonly record struct ListViewCheckViewport(UiElement Element, long Attachment, LogicalBounds BorderBounds,
    LogicalBounds ContentBounds, LogicalBounds Clip, OverflowMode ModeX, OverflowMode ModeY, double OffsetX, double OffsetY,
    double ExtentX, double ExtentY, double Width, double Height);

internal sealed record ListViewCheckAdmission(ListView View, ListViewItem Item, ListViewRow Row, long ModelRevision,
    ListViewColumnWidths Widths, bool CheckBoxes, bool IsChecked, ListViewCheckGeometry Geometry, bool ToggleIntent,
    long ViewAttachment, long ViewLifecycle, long ViewEligibility, long RowAttachment, long RowEligibility,
    long InputRevision, long FocusRevision, long InteractionGeneration, bool HasHostViewport, LogicalBounds HostViewport,
    bool UsesBlockLayout, LogicalBounds LayoutViewport,
    IReadOnlyList<ListViewCheckViewport> Viewports);

internal sealed record ListViewRowGestureAdmission(ListView View, ListViewItem Item, ListViewRow Row, long Revision,
    long Attachment, long Lifecycle, ListViewSelectionMode Mode, ListViewItem[] Selection, ListViewItem? Anchor);

internal sealed record ListViewRowInputCapture(ListView View, ListViewItem Item, ListViewRow Row, long Generation,
    object OperationIdentity,
    long ViewRevision, long ViewAttachment, long RowAttachment, long FocusRevision, long InteractionGeneration, long InputRevision,
    long ViewEligibilityGeneration, long RowEligibilityGeneration, long ViewLifecycleGeneration, bool IsSpace,
    ListViewCheckAdmission? CheckAdmission, ListViewRowGestureAdmission? GestureAdmission, bool Shift, bool Control);

internal readonly record struct ListViewRowInputRetirement(ListViewRowInputCapture Capture, bool ActionCandidate,
    ControlCoordinator.OwnedControlInputRetirement RootRetirement,
    ControlCoordinator.DisableRevisionStamp? DisableStamp);

internal sealed record ListViewInputPressAdmission(ListView View, ListViewRow Row, bool Pointer, double? X, double? Y,
    bool Shift, bool Control, bool Alt, bool Super, ListView.KeyboardState? ControlSpaceState,
    ListViewCheckAdmission? CheckAdmission, ListViewRowGestureAdmission GestureAdmission,
    ListViewFocusEligibilitySnapshot FocusEligibility, bool HasHostViewport, LogicalBounds HostViewport,
    bool UsesBlockLayout, LogicalBounds LayoutViewport);

internal readonly record struct TypeAheadAncestorStamp(UiElement Element, UiNode? Parent, long AttachmentVersion,
    long DisableRevision, long DragEligibilityRevision);

internal readonly record struct ListViewFocusEligibilitySnapshot(ListView View, ListViewRow Row, long ViewAttachment,
    long LifecycleGeneration, long ViewEligibilityGeneration, long RowAttachment, long RowEligibilityGeneration);

internal sealed record ListViewResizeAdmission(ListView View, ListViewRow Header, ListViewColumnWidths Widths,
    TypeAheadAncestorStamp[] Ancestry, ListViewResizeGeometry Geometry, long ViewRevision, long ViewAttachment, long ViewLifecycle,
    long ViewEligibility, long HeaderAttachment, long HeaderEligibility, long InputRevision, long InteractionGeneration,
    long FocusRevision, bool KeyboardFocused, Control? FocusedControl, long FocusedAttachment,
    bool HasHostViewport, LogicalBounds HostViewport);

internal sealed record ListViewHeaderClickCapture(ListViewResizeAdmission Admission, int Column, long ViewRevision,
    long InputRevision, long InteractionGeneration, long FocusRevision, bool HasHostViewport, LogicalBounds HostViewport,
    ControlCoordinator.PhysicalPointerCaptureState PhysicalCapture);

internal readonly record struct ListViewResizeGeometry(LogicalBounds HeaderBounds, LogicalBounds DrawingBounds, LogicalBounds Clip);

internal sealed record ListViewResizeCapture(ListView View, ListViewRow Header, int Column, double StartWindowX, long ViewRevision,
    ListViewColumnWidths StartWidths, double StartColumnWidth, ListViewColumnWidths ExpectedWidths, ListViewColumnResizeOperation Operation,
    TypeAheadAncestorStamp[] Ancestry, long ViewAttachment, long ViewLifecycle, long ViewEligibility,
    long HeaderAttachment, long HeaderEligibility, ListViewResizeGeometry Geometry, long FocusRevision, bool KeyboardFocused,
    Control? FocusedControl, long FocusedAttachment, long InteractionGeneration, long InputRevision,
    ControlCoordinator.PhysicalPointerCaptureState PhysicalCapture);

public partial class ListView
{
    internal readonly record struct TestingResizeGeometrySnapshot(LogicalBounds HeaderBounds,
        LogicalBounds DrawingBounds, LogicalBounds Clip, LogicalBounds HostViewport, bool HasHostViewport,
        ListViewColumnWidths Widths, long Revision, long AttachmentVersion, DisplayTransform Transform);

    internal sealed class ScrollBarCaptureReceipt(ListView owner, ScrollBar bar, long generation,
        long ownerAttachment, long ownerLifecycle, long ownerEligibility, long barAttachment,
        long viewportAttachment, long inputRevision, long focusRevision, long interactionGeneration) : IScrollBarViewportOperation
    {
        internal ListView Owner { get; } = owner;
        internal ScrollBar Bar { get; } = bar;
        internal long Generation { get; } = generation;
        internal long OwnerAttachment { get; } = ownerAttachment;
        internal long OwnerLifecycle { get; } = ownerLifecycle;
        internal long OwnerEligibility { get; } = ownerEligibility;
        internal long BarAttachment { get; } = barAttachment;
        internal long ViewportAttachment { get; } = viewportAttachment;
        internal long InputRevision { get; set; } = inputRevision;
        internal long FocusRevision { get; } = focusRevision;
        internal long InteractionGeneration { get; } = interactionGeneration;

        bool IScrollBarViewportOperation.IsCurrent(long inputRevision, long focusRevision, long interactionGeneration) =>
            Owner.IsCurrentScrollBarCapture(this, inputRevision, focusRevision, interactionGeneration);
        bool IScrollBarViewportOperation.TryAdvance(long previousInputRevision, long nextInputRevision,
            long focusRevision, long interactionGeneration) =>
            Owner.AdvanceScrollBarCapture(this, previousInputRevision, nextInputRevision, focusRevision, interactionGeneration);
        void IScrollBarViewportOperation.Retire() => Owner.RetireScrollBarCapture(this);
        bool IScrollBarViewportOperation.IsRetiredCleanupCurrent(bool rootRetired) =>
            Owner.IsRetiredScrollBarCaptureCleanupCurrent(this, rootRetired);
        bool IScrollBarViewportOperation.IsRetiredPublishCurrent(bool rootRetired, bool ownerEnabled, bool geometryCurrent) =>
            Owner.IsRetiredScrollBarCapturePublishCurrent(this, rootRetired, ownerEnabled, geometryCurrent);
    }

    private ControlCoordinator? _inputCoordinator;
    private long _inputCoordinatorAttachment;
    private long _applyingFocusIntentGeneration;
    private ListViewRowInputCapture? _rowInputCapture;
    private long _nextRowInputCaptureGeneration;
    private ListViewResizeCapture? _resizeCapture;
    private ListViewHeaderClickCapture? _headerClickCapture;
    private ScrollBarCaptureReceipt? _scrollBarCapture;
    private long _nextScrollBarCaptureGeneration;
    internal ControlCoordinator? InputCoordinatorForOwner => _inputCoordinator;

    internal ScrollBarCaptureReceipt? BeginScrollBarCapture(ScrollBar bar, long inputRevision,
        long focusRevision, long interactionGeneration)
    {
        VerifyOwnerThread();
        if (_scrollBarCapture is not null || !OwnsViewport(bar.Viewport) || IsDisposed) return null;
        var receipt = new ScrollBarCaptureReceipt(this, bar, ++_nextScrollBarCaptureGeneration,
            AttachmentVersion, _lifecycleGeneration, _eligibilityGeneration, bar.AttachmentVersion,
            bar.Viewport.AttachmentVersion, inputRevision, focusRevision, interactionGeneration);
        _scrollBarCapture = receipt;
        return receipt;
    }

    internal bool IsCurrentScrollBarCapture(ScrollBarCaptureReceipt receipt, long inputRevision,
        long focusRevision, long interactionGeneration) => ReferenceEquals(receipt.Owner, this) &&
        ReferenceEquals(_scrollBarCapture, receipt) && receipt.Generation != 0 && !IsDisposed &&
        AttachmentVersion == receipt.OwnerAttachment && _lifecycleGeneration == receipt.OwnerLifecycle &&
        _eligibilityGeneration == receipt.OwnerEligibility && receipt.Bar.AttachmentVersion == receipt.BarAttachment &&
        receipt.Bar.Viewport.AttachmentVersion == receipt.ViewportAttachment && OwnsViewport(receipt.Bar.Viewport) &&
        receipt.InputRevision == inputRevision && receipt.FocusRevision == focusRevision &&
        receipt.InteractionGeneration == interactionGeneration;

    internal bool AdvanceScrollBarCapture(ScrollBarCaptureReceipt receipt, long previousInputRevision, long nextInputRevision,
        long focusRevision, long interactionGeneration)
    {
        VerifyOwnerThread();
        if (!IsCurrentScrollBarCapture(receipt, previousInputRevision, focusRevision, interactionGeneration) ||
            nextInputRevision != unchecked(previousInputRevision + 1)) return false;
        receipt.InputRevision = nextInputRevision;
        return true;
    }

    internal void RetireScrollBarCapture(ScrollBarCaptureReceipt receipt)
    {
        if (!IsDisposed) VerifyOwnerThread();
        if (ReferenceEquals(_scrollBarCapture, receipt)) _scrollBarCapture = null;
    }

    internal bool IsRetiredScrollBarCaptureCleanupCurrent(ScrollBarCaptureReceipt receipt, bool rootRetired) => rootRetired &&
        ReferenceEquals(receipt.Owner, this) && _scrollBarCapture is null && !IsDisposed &&
        AttachmentVersion == receipt.OwnerAttachment &&
        _lifecycleGeneration == receipt.OwnerLifecycle && !receipt.Bar.IsDisposed &&
        receipt.Bar.AttachmentVersion == receipt.BarAttachment && !receipt.Bar.Viewport.IsDisposed &&
        receipt.Bar.Viewport.AttachmentVersion == receipt.ViewportAttachment;

    internal bool IsRetiredScrollBarCapturePublishCurrent(ScrollBarCaptureReceipt receipt, bool rootRetired,
        bool ownerEnabled, bool geometryCurrent) =>
        IsRetiredScrollBarCaptureCleanupCurrent(receipt, rootRetired) &&
        ownerEnabled && geometryCurrent && _eligibilityGeneration == receipt.OwnerEligibility && OwnsViewport(receipt.Bar.Viewport);

    internal override void BindInputCoordinator(ControlCoordinator root)
    {
        if (ReferenceEquals(_inputCoordinator, root) && _inputCoordinatorAttachment == AttachmentVersion) return;
        if (_inputCoordinator is not null)
            throw new InvalidOperationException("The ListView is already bound to another control coordinator.");
        _inputCoordinator = root;
        _inputCoordinatorAttachment = AttachmentVersion;
    }

    internal override void UnbindInputCoordinator(ControlCoordinator root, long attachmentVersion)
    {
        if (!ReferenceEquals(_inputCoordinator, root) || _inputCoordinatorAttachment != attachmentVersion) return;
        _inputCoordinator = null;
        _inputCoordinatorAttachment = 0;
        if (_focusIntentPending) CancelFocusIntent();
    }

    internal Control ResolveTabNavigationTarget(ListViewRow row) =>
        IsCurrentPrivateRow(row) && !ReferenceEquals(row, Header) ? TabCandidate : row;

    internal bool TryCaptureFocusEligibility(ListViewRow row, out ListViewFocusEligibilitySnapshot snapshot)
    {
        snapshot = default;
        if (!IsCurrentPrivateRow(row) || ReferenceEquals(row, Header)) return false;
        snapshot = new(this, row, AttachmentVersion, LifecycleGeneration, EligibilityGeneration,
            row.AttachmentVersion, row.EligibilityGeneration);
        return true;
    }

    internal bool IsFocusEligibilityCurrent(ControlCoordinator root, ListViewFocusEligibilitySnapshot snapshot) =>
        ReferenceEquals(snapshot.View, this) && !IsDisposed && !snapshot.Row.IsDisposed &&
        AttachmentVersion == snapshot.ViewAttachment && LifecycleGeneration == snapshot.LifecycleGeneration &&
        EligibilityGeneration == snapshot.ViewEligibilityGeneration && snapshot.Row.AttachmentVersion == snapshot.RowAttachment &&
        snapshot.Row.EligibilityGeneration == snapshot.RowEligibilityGeneration && IsCurrentPrivateRow(snapshot.Row) &&
        !ReferenceEquals(snapshot.Row, Header) && root.IsInputListViewOwnerEligible(this) &&
        root.IsInputFocusTargetEligible(this, snapshot.Row);

    internal bool IsRetiredFocusContinuationEligible(ControlCoordinator root, ListViewRowInputCapture capture,
        bool activeRowPress, long inputRevision, long focusRevision, long interactionGeneration, out long focusIntentGeneration)
    {
        focusIntentGeneration = 0;
        ListViewRow row = capture.Row;
        if (!activeRowPress || !ReferenceEquals(capture.View, this) || !Owns(capture.Item) || IsDisposed || row.IsDisposed ||
            !ReferenceEquals(row.Item, capture.Item) || capture.Generation == 0 || capture.InputRevision != inputRevision ||
            capture.FocusRevision != focusRevision || capture.InteractionGeneration != interactionGeneration ||
            capture.ViewAttachment != AttachmentVersion || capture.ViewLifecycleGeneration != LifecycleGeneration ||
            capture.ViewEligibilityGeneration != EligibilityGeneration || capture.RowEligibilityGeneration != row.EligibilityGeneration ||
            !IsEnabled || !root.IsInputListViewOwnerEligible(this) || !root.HasKeyboardFocus || !root.IsLogicalFocusOwner(this) ||
            _revision == capture.ViewRevision || ReferenceEquals(Row(capture.Item), row) ||
            !HasCurrentFocusIntent(out _, out long generation, out long attachment, out ListViewFocusGuard guard, out bool structural) ||
            !structural || generation != FocusIntentGeneration || attachment != AttachmentVersion ||
            guard.AttachmentVersion != AttachmentVersion || guard.LifecycleGeneration != LifecycleGeneration ||
            guard.ViewEligibilityGeneration != EligibilityGeneration || guard.KeyboardRevision != focusRevision ||
            guard.InputRevision != inputRevision || guard.InteractionGeneration != interactionGeneration ||
            !ReferenceEquals(guard.OriginRow, row) || guard.OriginRowAttachmentVersion != capture.RowAttachment ||
            guard.OriginRowEligibilityGeneration != row.EligibilityGeneration || !guard.RequiresViewFocus ||
            capture.RowAttachment != row.AttachmentVersion) return false;
        focusIntentGeneration = generation;
        return true;
    }

    internal bool TryCaptureCheckGeometry(ListViewRow row, LogicalBounds borderBounds, LogicalBounds contentBounds,
        LogicalBounds clip, out ListViewCheckGeometry geometry)
    {
        geometry = default;
        if (IsDisposed || !CheckBoxes || !IsCurrentPrivateRow(row) || _columnWidths.Widths.Count == 0) return false;
        ListViewCellInsets insets = row.CaptureCellInsets();
        LogicalBounds slot = CheckMarkerGeometry.FirstCellContentSlot(contentBounds, _columnWidths.Widths[0], insets);
        LogicalBounds marker = CheckMarkerGeometry.Bounds(slot);
        geometry = new(borderBounds, contentBounds, clip, slot, marker, insets);
        return double.IsFinite(marker.X) && double.IsFinite(marker.Y) && double.IsFinite(marker.Width) &&
            double.IsFinite(marker.Height) && marker.Width >= 0 && marker.Height >= 0;
    }

    private (IReadOnlyList<ListViewItem> EligibleItems, ListViewTypeAheadSnapshot Snapshot)? CaptureTypeAheadEligibility()
    {
        ControlCoordinator? root = _inputCoordinator;
        if (root is null) return null;
        ListViewItem[] items = Items.ToArray();
        List<ListViewItem> eligible = [];
        List<(UiElement Element, long Attachment, long Disable, long DragEligibility)> elements = [];
        void CaptureAncestry(UiNode? node)
        {
            while (node is not null)
            {
                if (node is UiElement element)
                    elements.Add((element, element.AttachmentVersion, element.DisableRevision, element.DragEligibilityRevision));
                if (node.IsDisposed || node.IsDetaching) break;
                node = node.Parent;
            }
        }
        CaptureAncestry(this);
        bool ownerEligible = root.IsTypeAheadOwnerEligible(this);
        foreach (ListViewItem item in items)
        {
            ListViewRow? row = Row(item);
            if (row is null) continue;
            CaptureAncestry(row);
            bool rowEligible = IsCurrentPrivateRow(row) && root.IsTypeAheadControlEligible(row);
            if (ownerEligible && rowEligible) eligible.Add(item);
        }
        return (eligible, new ListViewTypeAheadSnapshot(elements.ToArray(), items,
            items.Select(item => item.Cell(0)).ToArray()));
    }

    internal override bool ParticipatesInPendingInputProcessing => true;
    internal override void ApplyPendingInputFocus(ControlCoordinator root)
    {
        if (!_focusIntentPending) return;
        if (root.CanApplyPendingInputFocus) _ = ReconcileFocusIntent(root, afterLayout: false, immediate: true);
    }

    internal override FocusReconciliationResult ReconcileOrdinaryFocusIntent(ControlCoordinator root, Control source,
        long sourceAttachment, ControlCoordinator.MenuInputState passAuthority, bool afterLayout,
        bool inputCancellationCompleted)
    {
        if (!ReferenceEquals(root.FocusedControlForOwner, source) || root.FocusedAttachmentVersion != sourceAttachment ||
            !root.IsFocusContinuationCurrent(passAuthority)) return FocusReconciliationResult.Superseded;
        return ReconcileFocusIntent(root, afterLayout, immediate: false, source, sourceAttachment, passAuthority);
    }

    private FocusReconciliationResult ReconcileFocusIntent(ControlCoordinator root, bool afterLayout, bool immediate,
        Control? source = null, long sourceAttachment = 0, ControlCoordinator.MenuInputState passAuthority = default)
    {
        if (TryGetStagedFocusIntent(out ListViewItem? stagedItem, out long stagedGeneration,
            out long stagedAttachment, out ListViewFocusGuard stagedGuard, out bool stagedStructural))
        {
            if (IsCurrentStagedFocusIntent(root, stagedItem, stagedGuard, stagedStructural))
                return FocusReconciliationResult.PreserveExactFocus;
            ClearFocusIntent(stagedGeneration, stagedAttachment);
        }

        if (!HasCurrentFocusIntent(out ListViewItem? item, out long generation, out long attachment,
            out ListViewFocusGuard guard, out bool structural)) return FocusReconciliationResult.Continue;
        if (IsApplyingFocusIntent(generation)) return FocusReconciliationResult.PreserveExactFocus;
        if (IsDisposed || AttachmentVersion != attachment || !IsCurrentFocusSelectionAuthority(generation, attachment) ||
            !IsFocusIntentTargetValid(item))
        {
            ClearFocusIntent(generation, attachment);
            return FocusReconciliationResult.Continue;
        }

        ListViewRow? target = item is null ? EmptyRow : Row(item);
        if (target is null || target.IsDisposed || !IsCurrentFocusGuard(root, guard, target, structural))
        {
            ClearFocusIntent(generation, attachment);
            return FocusReconciliationResult.Continue;
        }

        bool selectionStamped = HasFocusSelectionAuthority(generation, attachment);
        if (!root.IsInputListViewOwnerEligible(this))
        {
            if (!immediate) ClearFocusIntent(generation, attachment);
            return FocusReconciliationResult.Continue;
        }
        if (immediate && (root.IsInputFocusModelDirty || selectionStamped && root.IsInputFocusLayoutSettling))
            return selectionStamped ? FocusReconciliationResult.PreserveExactFocus : FocusReconciliationResult.Continue;
        if (!root.IsInputFocusTargetEligible(this, target) || !root.HasInputFocusPlacement(target))
        {
            if (!afterLayout) return FocusReconciliationResult.PreserveExactFocus;
            ClearFocusIntent(generation, attachment);
            return FocusReconciliationResult.Continue;
        }

        if (!HasCurrentFocusIntent(out _, out long currentGeneration, out long currentAttachment,
            out ListViewFocusGuard currentGuard, out _) || currentGeneration != generation || currentAttachment != attachment ||
            currentGuard != guard || !IsCurrentFocusGuard(root, guard, target, structural) ||
            !IsCurrentFocusSelectionAuthority(generation, attachment) || AttachmentVersion != attachment || target.IsDisposed)
            return FocusReconciliationResult.Superseded;
        if (!immediate && (source is null || !ReferenceEquals(root.FocusedControlForOwner, source) ||
            root.FocusedAttachmentVersion != sourceAttachment || !root.IsFocusContinuationCurrent(passAuthority)))
            return FocusReconciliationResult.Superseded;

        long targetAttachment = target.AttachmentVersion;
        long modelRevision = selectionStamped ? root.InputModelRevision : 0;
        UiNode sourceNode = guard.OriginRow is { IsDisposed: false, IsAttached: true } originNode ? originNode : this;
        TypeAheadAncestorStamp[] sourceAncestry = selectionStamped ? root.CaptureInputFocusAncestry(sourceNode) : [];
        TypeAheadAncestorStamp[] targetAncestry = selectionStamped ? root.CaptureInputFocusAncestry(target) : [];
        bool TargetAuthorityCurrent() => HasCurrentFocusIntent(out _, out long activeGeneration,
            out long activeAttachment, out _, out _) && activeGeneration == generation && activeAttachment == attachment &&
            IsCurrentFocusSelectionAuthority(generation, attachment) && !IsDisposed && AttachmentVersion == attachment &&
            IsStagedFocusIntentTargetValid(item, target) && !target.IsDisposed && target.AttachmentVersion == targetAttachment &&
            target.EligibilityGeneration == guard.TargetRowEligibilityGeneration &&
            (!selectionStamped || root.InputModelRevision == modelRevision &&
                root.IsInputFocusAncestryCurrent(sourceAncestry) && root.IsInputFocusAncestryCurrent(targetAncestry)) &&
            root.IsInputListViewOwnerEligible(this) && root.IsInputFocusTargetEligible(this, target) &&
            root.HasInputFocusPlacement(target);

        long previousApplyingGeneration = _applyingFocusIntentGeneration;
        _applyingFocusIntentGeneration = generation;
        bool focused;
        try { focused = root.TryApplyInputOwnerFocus(target, TargetAuthorityCurrent); }
        finally
        {
            if (_applyingFocusIntentGeneration == generation)
                _applyingFocusIntentGeneration = previousApplyingGeneration;
        }

        if (HasCurrentFocusIntent(out _, out currentGeneration, out currentAttachment, out _, out _) &&
            currentGeneration == generation && currentAttachment == attachment && focused && TargetAuthorityCurrent() &&
            AttachmentVersion == attachment && !target.IsDisposed && target.AttachmentVersion == targetAttachment &&
            root.IsInputFocusTarget(target))
            ClearFocusIntent(generation, attachment);
        else if (!TargetAuthorityCurrent() && HasCurrentFocusIntent(out _, out currentGeneration, out currentAttachment, out _, out _) &&
            currentGeneration == generation && currentAttachment == attachment)
            ClearFocusIntent(generation, attachment);
        if (!immediate && !root.IsInputFocusTarget(target) &&
            (!ReferenceEquals(root.FocusedControlForOwner, source) || root.FocusedAttachmentVersion != sourceAttachment))
            return FocusReconciliationResult.Superseded;
        return FocusReconciliationResult.Continue;
    }

    private bool IsCurrentFocusGuard(ControlCoordinator root, ListViewFocusGuard guard, ListViewRow target, bool structural)
    {
        ListViewRow? origin = guard.OriginRow;
        return !IsDisposed && AttachmentVersion == guard.AttachmentVersion && LifecycleGeneration == guard.LifecycleGeneration &&
            root.KeyboardFocusRevision == guard.KeyboardRevision && root.InputRevision == guard.InputRevision &&
            root.InteractionGeneration == guard.InteractionGeneration && guard.RequiresViewFocus && root.HasKeyboardFocus &&
            root.IsLogicalFocusOwner(this) && EligibilityGeneration == guard.ViewEligibilityGeneration && origin is not null &&
            origin.EligibilityGeneration == guard.OriginRowEligibilityGeneration &&
            (structural || IsCurrentPrivateRow(origin) && ReferenceEquals(root.FocusedControl, origin)) &&
            ReferenceEquals(guard.TargetRow, target) && target.EligibilityGeneration == guard.TargetRowEligibilityGeneration;
    }

    private bool IsCurrentStagedFocusIntent(ControlCoordinator root, ListViewItem? item,
        ListViewFocusGuard guard, bool structural)
    {
        ListViewRow? origin = guard.OriginRow;
        ListViewRow? target = guard.TargetRow;
        return structural && !IsDisposed && AttachmentVersion == guard.AttachmentVersion &&
            LifecycleGeneration == guard.LifecycleGeneration && EligibilityGeneration == guard.ViewEligibilityGeneration &&
            root.KeyboardFocusRevision == guard.KeyboardRevision && root.InputRevision == guard.InputRevision &&
            root.InteractionGeneration == guard.InteractionGeneration && guard.RequiresViewFocus && root.HasKeyboardFocus &&
            root.IsLogicalFocusOwner(this) && root.IsInputListViewOwnerEligible(this) && origin is not null &&
            origin.EligibilityGeneration == guard.OriginRowEligibilityGeneration && target is not null &&
            !target.IsDisposed && target.IsEnabled && target.EligibilityGeneration == guard.TargetRowEligibilityGeneration &&
            IsStagedFocusIntentTargetValid(item, target);
    }

    private bool IsApplyingFocusIntent(long generation) => _applyingFocusIntentGeneration == generation;

    internal override void RevealPendingInputTarget(ControlCoordinator root)
    {
        if (!root.CanProcessInputReveal || !_revealRequested || _revealItem is not { } item || IsDisposed ||
            !root.IsInputListViewOwnerEligible(this)) return;
        long revision = _revision, attachment = AttachmentVersion, generation = _revealGeneration;
        if (!Owns(item)) { ClearRevealRequest(revision); return; }
        ListViewRow? target = Row(item);
        if (target is null || target.IsDisposed || !root.IsInputRevealTargetEligible(target) ||
            !root.HasCompletedInputPlacement(target)) return;
        long targetAttachment = target.AttachmentVersion;
        if (!TakeRevealRequest(generation, revision, attachment, item)) return;
        bool IsCurrentReveal() => !IsDisposed && AttachmentVersion == attachment && _revision == revision &&
            _revealGeneration == generation && Owns(item) && ReferenceEquals(Row(item), target) &&
            !target.IsDisposed && target.AttachmentVersion == targetAttachment && root.IsInputListViewOwnerEligible(this) &&
            root.IsInputRevealTargetEligible(target);
        root.BringControlIntoView(target, IsCurrentReveal);
    }

    internal bool TryRevealCheckTarget(ControlCoordinator root, ListViewCheckAdmission admission,
        long inputRevision, long focusRevision, long interactionGeneration,
        ControlCoordinator.DisableRevisionStamp? disableStamp, out ListViewCheckAdmission settledAdmission)
    {
        settledAdmission = admission;
        bool IsCurrent() => root.IsCurrentReleasedInputAction(inputRevision, focusRevision, interactionGeneration, disableStamp) &&
            !root.IsInputFocusLayoutSettling && IsCurrentCheckAdmission(root, admission, requireInputState: false);
        if (!IsCurrent()) return false;
        if (!admission.UsesBlockLayout)
            return TryGetVisibleCheckRow(root, admission.Row, out LogicalBounds manualVisible) &&
                manualVisible.Width > 0 && manualVisible.Height > 0;
        if (!root.HasCompletedInputPlacement(admission.Row)) return false;

        for (int index = 0; index < admission.Viewports.Count; index++)
        {
            if (!IsCurrent() || !root.CanProcessInputReveal || !TryGetCheckRevealDelta(admission, index, out double deltaY))
                return false;
            ListViewCheckViewport viewport = admission.Viewports[index];
            if (viewport.ModeY != OverflowMode.Auto || deltaY == 0) continue;
            double expectedOffsetY = ExpectedCheckScrollOffset(viewport, deltaY);
            double actualY = expectedOffsetY - viewport.OffsetY;
            if (actualY == 0) continue;
            if (!root.TryApplyInputScrollStep(this, admission.Row, viewport.Element, deltaY, expectedOffsetY,
                admission.HasHostViewport, admission.HostViewport, admission.UsesBlockLayout, admission.LayoutViewport,
                inputRevision, focusRevision, interactionGeneration, disableStamp, out actualY) ||
                !IsCurrentCheckAuthority(root, admission, requireInputState: false) ||
                !TryRefreshCheckAdmission(root, admission, out ListViewCheckAdmission refreshed) ||
                !CheckViewportsMatchAfterReveal(admission, refreshed, index, actualY) ||
                refreshed.Geometry != ExpectedCheckGeometryAfterReveal(admission, index, actualY)) return false;
            admission = refreshed;
            settledAdmission = refreshed;
        }

        if (!IsCurrent() || !TryRefreshCheckAdmission(root, admission, out settledAdmission) ||
            !TryGetVisibleCheckRow(root, admission.Row, out LogicalBounds visible) || visible.Width <= 0 || visible.Height <= 0)
            return false;
        return true;
    }

    private bool TryGetVisibleCheckRow(ControlCoordinator root, ListViewRow row, out LogicalBounds visible)
    {
        visible = default;
        if (!root.TryGetCompletedInputPlacement(row, out LogicalBounds borderBounds, out _, out LogicalBounds clip)) return false;
        visible = root.GetDisplayTransform(row).Map(IntersectBounds(borderBounds, clip));
        if (root.HasHostViewportForOwner) visible = IntersectBounds(visible, root.HostViewportForOwner);
        return true;
    }

    private ListViewResizeCapture? BeginResizeCapture(ListViewResizeAdmission admission, double startWindowX,
        ListViewColumnResizeOperation operation, ControlCoordinator.PhysicalPointerCaptureState physicalCapture,
        ControlCoordinator root)
    {
        VerifyOwnerThread();
        if (!ReferenceEquals(admission.View, this) || !IsCurrentResizeAdmission(admission) || _resizeCapture is not null ||
            (uint)operation.Column >= (uint)admission.Widths.Widths.Count || !IsColumnResizeCurrent(operation, admission.Widths))
        {
            EndColumnResize(operation);
            return null;
        }
        ListViewResizeGeometry geometry = GetActiveResizeGeometry(root, null, admission.Geometry);
        return _resizeCapture = new(this, admission.Header, operation.Column, startWindowX, admission.ViewRevision, admission.Widths,
            admission.Widths.Widths[operation.Column], admission.Widths, operation, admission.Ancestry, admission.ViewAttachment,
            admission.ViewLifecycle, admission.ViewEligibility, admission.HeaderAttachment, admission.HeaderEligibility,
            geometry, physicalCapture.FocusRevision, admission.KeyboardFocused, admission.FocusedControl,
            admission.FocusedAttachment, physicalCapture.InteractionGeneration, physicalCapture.InputRevision,
            physicalCapture);
    }

    internal override object? CaptureOwnedPointerOperationAdmission(Control target, double x, double y,
        LogicalBounds bounds, LogicalBounds drawingBounds, LogicalBounds clip, bool hasHostViewport,
        LogicalBounds hostViewport, ControlCoordinator root)
    {
        if (target is not ListViewRow header || !ReferenceEquals(header, Header) ||
            !root.TryCapturePointerOwnerGeometry(target, null, out ControlCoordinator.PointerOwnerGeometry current) ||
            current.Bounds != bounds || current.DrawingBounds != drawingBounds || current.Clip != clip) return null;
        return CaptureResizeAdmission(header, root.CaptureInputFocusAncestry(header),
            new(bounds, drawingBounds, clip), root.InputRevision, root.InteractionGeneration,
            root.KeyboardFocusRevision, root.HasKeyboardFocus, root.CurrentFocusedControl,
            hasHostViewport, hostViewport);
    }

    internal override bool IsOwnedPointerOperationAdmissionCurrent(Control target, object admission,
        ControlCoordinator root)
    {
        if (admission is not ListViewResizeAdmission capture || !ReferenceEquals(capture.View, this) ||
            !ReferenceEquals(capture.Header, target) || !ReferenceEquals(target, Header) ||
            _headerClickCapture is not null || _resizeCapture is not null ||
            !IsCurrentResizeAdmission(root, capture) ||
            !root.TryCapturePointerOwnerGeometry(target, null, out ControlCoordinator.PointerOwnerGeometry geometry)) return false;
        return geometry.Bounds == capture.Geometry.HeaderBounds && geometry.DrawingBounds == capture.Geometry.DrawingBounds &&
            geometry.Clip == capture.Geometry.Clip;
    }

    internal override bool TryBeginOwnedPointerOperation(Control target, object admission, double x, double y,
        bool hasHostViewport, LogicalBounds hostViewport, ControlCoordinator root, out object? token)
    {
        token = null;
        if (admission is not ListViewResizeAdmission capture || !ReferenceEquals(capture.View, this) ||
            !ReferenceEquals(capture.Header, target) || !IsCurrentResizeAdmission(root, capture)) return true;
        if (!root.TryGetSourcePointerForOwner(capture.Header, x, y, out double sourceX, out _)) return true;
        if (TryGetResizeBoundary(root, capture.Geometry, capture.Widths, x, y,
            hasHostViewport, hostViewport, out int resizeColumn))
        {
            token = BeginColumnResize(capture.Widths, resizeColumn);
            return true;
        }
        if (TryGetColumnAt(root, capture.Geometry, capture.Widths, sourceX, x, y,
            hasHostViewport, hostViewport, out _))
            token = capture;
        return true;
    }

    internal override bool CompleteOwnedPointerOperationBegin(object admission, object token, double x, double y,
        ControlCoordinator.PhysicalPointerCaptureState physicalCapture, ControlCoordinator root)
    {
        if (admission is not ListViewResizeAdmission capture || !ReferenceEquals(capture.View, this) ||
            !root.IsCurrentPhysicalPointerCapture(this, token, capture.Header, physicalCapture)) return false;
        if (token is ListViewColumnResizeOperation operation)
        {
            if (!root.TryGetSourcePointerForOwner(capture.Header, x, y, out _, out _)) return false;
            if (!IsCurrentResizeAdmission(capture) || _resizeCapture is not null || _headerClickCapture is not null ||
                BeginResizeCapture(capture, x, operation, physicalCapture, root) is null) return false;
            return IsOwnedPointerOperationCurrent(token, root, requireCurrentGeometry: false);
        }
        if (!ReferenceEquals(token, capture) || _resizeCapture is not null || _headerClickCapture is not null ||
            !root.TryGetSourcePointerForOwner(capture.Header, x, y, out double clickSourceX, out _) ||
            !TryGetColumnAt(root, capture.Geometry, capture.Widths, clickSourceX, x, y,
                capture.HasHostViewport, capture.HostViewport, out int column) ||
            !IsCurrentResizeAdmission(capture)) return false;
        _headerClickCapture = new(capture, column, capture.ViewRevision, physicalCapture.InputRevision,
            physicalCapture.InteractionGeneration, physicalCapture.FocusRevision, capture.HasHostViewport, capture.HostViewport,
            physicalCapture);
        return IsOwnedPointerOperationCurrent(token, root, requireCurrentGeometry: false);
    }

    internal override void AbandonOwnedPointerOperationBegin(object admission, object token, ControlCoordinator root)
    {
        if (token is ListViewColumnResizeOperation operation) EndColumnResize(operation);
    }

    private bool AdvanceResizeCapture(ListViewResizeCapture current,
        ControlCoordinator.PhysicalPointerCaptureState physicalCapture, out ListViewResizeCapture next)
    {
        VerifyOwnerThread();
        next = current;
        if (!ReferenceEquals(_resizeCapture, current) || physicalCapture.TargetAttachment != current.HeaderAttachment ||
            physicalCapture.PressSequence != current.PhysicalCapture.PressSequence) return false;
        next = current with { InputRevision = physicalCapture.InputRevision, PhysicalCapture = physicalCapture };
        _resizeCapture = next;
        return true;
    }

    private bool AdvanceHeaderClickCapture(ListViewHeaderClickCapture current,
        ControlCoordinator.PhysicalPointerCaptureState physicalCapture, out ListViewHeaderClickCapture next)
    {
        VerifyOwnerThread();
        next = current;
        if (!ReferenceEquals(_headerClickCapture, current) || physicalCapture.TargetAttachment != current.Admission.HeaderAttachment ||
            physicalCapture.PressSequence != current.PhysicalCapture.PressSequence) return false;
        next = current with { InputRevision = physicalCapture.InputRevision, PhysicalCapture = physicalCapture };
        _headerClickCapture = next;
        return true;
    }

    internal bool UpdateResizeCapture(ListViewResizeCapture current, ListViewColumnWidths expectedWidths, out ListViewResizeCapture next)
    {
        VerifyOwnerThread();
        next = current;
        if (!ReferenceEquals(_resizeCapture, current)) return false;
        next = current with { ExpectedWidths = expectedWidths };
        _resizeCapture = next;
        return true;
    }

    private bool IsCurrentHeaderPointerRoot(ControlCoordinator root, object token,
        ListViewRow header, ControlCoordinator.PhysicalPointerCaptureState capture) =>
        root.IsCurrentPhysicalPointerCapture(this, token, header, capture);

    private bool TryAdvanceHeaderPointerRevision(ControlCoordinator root, object token,
        ListViewHeaderClickCapture current, out ListViewHeaderClickCapture next)
    {
        next = current;
        if (!ReferenceEquals(_headerClickCapture, current) ||
            !root.TryAdvancePhysicalPointerCaptureInputRevision(this, token, current.Admission.Header,
                current.PhysicalCapture, out ControlCoordinator.PhysicalPointerCaptureState physicalCapture)) return false;
        return AdvanceHeaderClickCapture(current, physicalCapture, out next);
    }

    private bool TryAdvanceHeaderPointerRevision(ControlCoordinator root, object token,
        ListViewResizeCapture current, out ListViewResizeCapture next)
    {
        next = current;
        if (!ReferenceEquals(_resizeCapture, current) ||
            !root.TryAdvancePhysicalPointerCaptureInputRevision(this, token, current.Header,
                current.PhysicalCapture, out ControlCoordinator.PhysicalPointerCaptureState physicalCapture)) return false;
        return AdvanceResizeCapture(current, physicalCapture, out next);
    }

    internal bool RetireHeaderClickCapture(ControlCoordinator root, ListViewHeaderClickCapture capture)
    {
        if (!IsDisposed) VerifyOwnerThread();
        if (!ReferenceEquals(_headerClickCapture, capture)) return false;
        _headerClickCapture = null;
        ControlCoordinator.MenuInputState retired = root.CancelPhysicalPointerCapture(this, capture.Admission, capture.Admission.Header,
            capture.PhysicalCapture.TargetAttachment, capture.PhysicalCapture.PressSequence);
        return root.IsRetiredPhysicalPointerCaptureCurrent(this, capture.Admission, capture.Admission.Header,
            capture.PhysicalCapture, retired);
    }

    private bool RetireResizeCapture(ControlCoordinator root, ListViewResizeCapture capture)
    {
        if (!ReferenceEquals(_resizeCapture, capture)) return false;
        bool notify = RetireResizeCapture(capture);
        ControlCoordinator.MenuInputState retired = root.CancelPhysicalPointerCapture(this, capture.Operation, capture.Header,
            capture.PhysicalCapture.TargetAttachment, capture.PhysicalCapture.PressSequence);
        bool current = root.IsRetiredPhysicalPointerCaptureCurrent(this, capture.Operation, capture.Header,
            capture.PhysicalCapture, retired);
        if (notify && !IsDisposed && current) NotifyColumnWidthChanged();
        return current;
    }

    internal bool ClearRetiredResizeCapture(ControlCoordinator root, ListViewResizeCapture capture)
    {
        if (!IsDisposed) VerifyOwnerThread();
        if (capture.Operation.IsActive || !ReferenceEquals(_resizeCapture, capture)) return false;
        _resizeCapture = null;
        ControlCoordinator.MenuInputState retired = root.CancelPhysicalPointerCapture(this, capture.Operation, capture.Header,
            capture.PhysicalCapture.TargetAttachment, capture.PhysicalCapture.PressSequence);
        return root.IsRetiredPhysicalPointerCaptureCurrent(this, capture.Operation, capture.Header,
            capture.PhysicalCapture, retired);
    }

    internal override bool IsOwnedPointerOperationCurrent(object token, ControlCoordinator root,
        bool requireCurrentGeometry = true)
    {
        if (token is ListViewResizeAdmission admission)
            return _headerClickCapture is { } headerClick && ReferenceEquals(headerClick.Admission, admission) &&
                IsCurrentHeaderClickCapture(root, headerClick, requireCurrentGeometry);
        if (token is ListViewColumnResizeOperation operation && _resizeCapture is { } resize &&
            ReferenceEquals(resize.Operation, operation))
            return IsCurrentResizeCapture(root, resize, requireCurrentGeometry);
        return false;
    }

    internal override bool OwnsPointerOperationToken(object token) =>
        token is ListViewResizeAdmission or ListViewColumnResizeOperation;

    internal override bool MoveOwnedPointerOperation(object token, double x, double y, ControlCoordinator root)
    {
        if (token is ListViewResizeAdmission admission && _headerClickCapture is { } click &&
            ReferenceEquals(click.Admission, admission))
        {
            MoveHeaderClickCapture(root, click, x, y);
            return true;
        }
        if (token is ListViewColumnResizeOperation operation && _resizeCapture is { } resize &&
            ReferenceEquals(resize.Operation, operation))
        {
            MoveResizeCapture(root, resize, x, y);
            return true;
        }
        return false;
    }

    internal override bool TryReserveOwnedPointerRelease(object token, double x, double y,
        ControlCoordinator root, out object? reservation)
    {
        reservation = null;
        if (token is ListViewResizeAdmission admission && _headerClickCapture is { } click &&
            ReferenceEquals(click.Admission, admission))
        {
            if (!IsCurrentHeaderClickCapture(root, click, requireCurrentGeometry: false))
            { RetireHeaderClickCapture(root, click); return true; }
            if (TryAdvanceHeaderPointerRevision(root, token, click, out ListViewHeaderClickCapture next))
                reservation = next;
            return true;
        }
        if (token is ListViewColumnResizeOperation operation && _resizeCapture is { } resize &&
            ReferenceEquals(resize.Operation, operation))
        {
            if (!IsCurrentResizeCapture(root, resize, requireCurrentGeometry: false))
            { RetireResizeCapture(root, resize); return true; }
            if (TryAdvanceHeaderPointerRevision(root, token, resize, out ListViewResizeCapture next))
                reservation = next;
            return true;
        }
        return false;
    }

    internal override bool CompleteOwnedPointerRelease(object token, object reservation, double x, double y,
        ControlCoordinator root)
    {
        if (reservation is ListViewHeaderClickCapture click && ReferenceEquals(click.Admission, token))
        {
            CompleteHeaderClickRelease(root, token, click, x, y);
            return true;
        }
        if (reservation is ListViewResizeCapture resize && ReferenceEquals(resize.Operation, token))
        {
            CompleteResizeRelease(root, resize, x, y);
            return true;
        }
        return true;
    }

    internal override bool CancelOwnedPointerOperation(object token, ControlCoordinator root,
        bool reconciliation)
    {
        if (token is ListViewResizeAdmission admission && _headerClickCapture is { } click &&
            ReferenceEquals(click.Admission, admission))
        { RetireHeaderClickCapture(root, click); return true; }
        if (token is ListViewResizeAdmission orphanClick)
        { root.CancelPhysicalPointerCapture(this, token, orphanClick.Header); return true; }
        if (token is ListViewColumnResizeOperation operation && _resizeCapture is { } resize &&
            ReferenceEquals(resize.Operation, operation))
        { RetireResizeCapture(root, resize); return true; }
        if (token is ListViewColumnResizeOperation pending && ReferenceEquals(_activeColumnResizeOperation, pending))
        {
            EndColumnResize(pending);
            root.CancelPhysicalPointerCapture(this, token, Header);
            return true;
        }
        if (token is ListViewColumnResizeOperation orphanResize)
        { root.CancelPhysicalPointerCapture(this, token, Header); return true; }
        return false;
    }

    internal override bool ReconcileOwnedPointerOperation(object token, BlockLayoutResult? candidate,
        bool afterLayout, bool validatePointerOwnerGeometry, ControlCoordinator root)
    {
        if (token is ListViewResizeAdmission admission && _headerClickCapture is { } click &&
            ReferenceEquals(click.Admission, admission))
        {
            if (!IsCurrentHeaderClickCapture(root, click, requireCurrentGeometry: false) ||
                afterLayout && !root.IsPointerOperationTargetVisibleInCandidate(click.Admission.Header)) return false;
            return !validatePointerOwnerGeometry ||
                root.TryCapturePointerOwnerGeometry(click.Admission.Header, candidate,
                    out ControlCoordinator.PointerOwnerGeometry geometry) &&
                GeometryMatches(click.Admission.Geometry, geometry);
        }
        if (token is ListViewColumnResizeOperation operation && _resizeCapture is { } resize &&
            ReferenceEquals(resize.Operation, operation))
        {
            if (!IsCurrentResizeCapture(root, resize, requireCurrentGeometry: false) ||
                afterLayout && !root.IsPointerOperationTargetVisibleInCandidate(resize.Header)) return false;
            if (!validatePointerOwnerGeometry) return true;
            return root.TryCapturePointerOwnerGeometry(resize.Header, candidate,
                    out ControlCoordinator.PointerOwnerGeometry geometry) &&
                geometry.Bounds.Width > 0 && geometry.Bounds.Height > 0 &&
                IsCompatibleResizeGeometry(root, resize.Geometry,
                    GetActiveResizeGeometry(root, candidate,
                        new(geometry.Bounds, geometry.DrawingBounds, geometry.Clip)));
        }
        return false;
    }

    internal override bool RefreshOwnedPointerOperation(object token, ControlCoordinator root)
    {
        if (token is ListViewResizeAdmission admission && _headerClickCapture is { } click &&
            ReferenceEquals(click.Admission, admission)) return true;
        if (token is ListViewColumnResizeOperation operation && _resizeCapture is { } resize &&
            ReferenceEquals(resize.Operation, operation))
        {
            if (!operation.IsActive) ClearRetiredResizeCapture(root, resize);
            return true;
        }
        root.CancelInputForOwner(reconciliation: true);
        return true;
    }

    internal bool TryGetTestingResizeSnapshot(ControlCoordinator root,
        out TestingResizeGeometrySnapshot snapshot, out bool hasCompletedPlacement)
    {
        snapshot = default;
        hasCompletedPlacement = false;
        if (!root.IsTestingObservationOwnerEligible(this)) return false;
        if (!root.TryCapturePointerOwnerGeometry(_header, null, out ControlCoordinator.PointerOwnerGeometry captured))
            return true;
        var geometry = new ListViewResizeGeometry(captured.Bounds, captured.DrawingBounds, captured.Clip);
        bool hasHostViewport = root.HasInputHostViewport;
        snapshot = new(geometry.HeaderBounds, geometry.DrawingBounds, geometry.Clip,
            hasHostViewport ? root.InputHostViewport : default, hasHostViewport, ColumnWidths, _revision,
            AttachmentVersion, root.GetDisplayTransform(_header));
        hasCompletedPlacement = true;
        return true;
    }

    private bool IsCurrentTestingResizeSnapshot(ControlCoordinator root,
        TestingResizeGeometrySnapshot snapshot, out ListViewResizeGeometry geometry)
    {
        geometry = default;
        if (!root.IsTestingObservationOwnerEligible(this) || _revision != snapshot.Revision ||
            AttachmentVersion != snapshot.AttachmentVersion || !ReferenceEquals(ColumnWidths, snapshot.Widths) ||
            !root.IsInputViewportCurrent(snapshot.HasHostViewport, snapshot.HostViewport) ||
            root.GetDisplayTransform(_header) != snapshot.Transform ||
            !root.TryCapturePointerOwnerGeometry(_header, null, out ControlCoordinator.PointerOwnerGeometry current) ||
            current.Bounds != snapshot.HeaderBounds || current.DrawingBounds != snapshot.DrawingBounds ||
            current.Clip != snapshot.Clip) return false;
        geometry = new(current.Bounds, current.DrawingBounds, current.Clip);
        return true;
    }

    internal bool IsTestingResizeHeaderHit(ControlCoordinator root,
        TestingResizeGeometrySnapshot snapshot, double x, double y) =>
        IsCurrentTestingResizeSnapshot(root, snapshot, out _) &&
        root.IsTestingCompletedTargetHit(_header, snapshot.HeaderBounds, snapshot.Clip, x, y);

    internal bool IsTestingResizeDivider(ControlCoordinator root, int column, double x, double y,
        TestingResizeGeometrySnapshot snapshot) =>
        IsCurrentTestingResizeSnapshot(root, snapshot, out ListViewResizeGeometry geometry) &&
        TryGetResizeBoundary(root, geometry, snapshot.Widths, x, y,
            snapshot.HasHostViewport, snapshot.HostViewport, out int admittedColumn) && admittedColumn == column;

    internal bool TryGetTestingResizeCapture(ControlCoordinator root, long? expectedOperationIdentity,
        out long operationIdentity, out double pointerX, out double startX, out int capturedColumn,
        out ListViewColumnWidths startWidths, out ListViewColumnWidths currentWidths)
    {
        root.VerifyOwnerThreadForOwner();
        operationIdentity = 0;
        pointerX = startX = 0;
        capturedColumn = -1;
        startWidths = currentWidths = null!;
        if (_resizeCapture is not { } capture || !IsCurrentResizeCapture(root, capture)) return false;

        long capturedOperation = capture.Operation.Identity;
        double capturedPointerX = root.PointerXForOwner;
        DisplayTransform transform = root.GetDisplayTransform(capture.Header);
        if (capturedOperation <= 0 || expectedOperationIdentity is { } expected && capturedOperation != expected ||
            !double.IsFinite(capturedPointerX) || !transform.IsInvertible) return false;
        operationIdentity = capturedOperation;
        pointerX = capturedPointerX;
        startX = capture.StartWindowX;
        capturedColumn = capture.Column;
        startWidths = capture.StartWidths;
        currentWidths = ColumnWidths;
        return true;
    }

    internal bool TryGetTestingResizeRelease(ControlCoordinator root, long attachment, out long operationIdentity)
    {
        root.VerifyOwnerThreadForOwner();
        operationIdentity = 0;
        if (!root.IsTestingObservationOwnerReleased(this) || IsDisposed || AttachmentVersion != attachment ||
            HasActiveColumnResizeOperation || _nextColumnResizeIdentity <= 0)
            return false;

        operationIdentity = _nextColumnResizeIdentity;
        return true;
    }

    private bool GeometryMatches(ListViewResizeGeometry expected,
        ControlCoordinator.PointerOwnerGeometry actual) => expected.HeaderBounds == actual.Bounds &&
        expected.DrawingBounds == actual.DrawingBounds && expected.Clip == actual.Clip;

    private void MoveHeaderClickCapture(ControlCoordinator root, ListViewHeaderClickCapture current,
        double x, double y)
    {
        if (!IsCurrentHeaderClickCapture(root, current, requireCurrentGeometry: false) ||
            !TryAdvanceHeaderPointerRevision(root, current.Admission, current, out ListViewHeaderClickCapture reserved))
        { RetireHeaderClickCapture(root, current); return; }
        root.EnsureCurrentForInput();
        if (!IsCurrentHeaderClickCapture(root, reserved, requireCurrentGeometry: false))
        { RetireHeaderClickCapture(root, reserved); return; }
        root.SetPointer(x, y);
        if (!root.SetHoverAtGuarded(x, y, () => IsCurrentHeaderClickCapture(root, reserved,
                requireCurrentGeometry: false)))
        { RetireHeaderClickCapture(root, reserved); return; }
        root.EnsureCurrentForInput();
        if (IsCurrentHeaderClickCapture(root, reserved) &&
            root.TryCapturePointerOwnerGeometry(reserved.Admission.Header, null,
                out ControlCoordinator.PointerOwnerGeometry geometry) && GeometryMatches(reserved.Admission.Geometry, geometry))
            root.SetPointerWithinHostViewport(x, y);
        else RetireHeaderClickCapture(root, reserved);
    }

    private void MoveResizeCapture(ControlCoordinator root, ListViewResizeCapture current, double x, double y)
    {
        if (!IsCurrentResizeCapture(root, current, requireCurrentGeometry: false) ||
            !TryAdvanceHeaderPointerRevision(root, current.Operation, current, out ListViewResizeCapture reserved))
        { RetireResizeCapture(root, current); return; }
        root.EnsureCurrentForInput();
        if (!IsCurrentResizeCapture(root, reserved))
        { RetireResizeCapture(root, reserved); return; }
        ApplyResizePointerMove(root, reserved, x, y);
    }

    private void CompleteHeaderClickRelease(ControlCoordinator root, object token,
        ListViewHeaderClickCapture capture, double x, double y)
    {
        if (!IsCurrentHeaderClickCapture(root, capture, requireCurrentGeometry: false))
        { RetireHeaderClickCapture(root, capture); return; }
        root.SetPointer(x, y);
        if (!root.SetHoverAtGuarded(x, y, () => IsCurrentHeaderClickCapture(root, capture,
                requireCurrentGeometry: false)))
        { RetireHeaderClickCapture(root, capture); return; }
        root.EnsureCurrentForInput();
        if (!IsCurrentHeaderClickCapture(root, capture) ||
            !root.TryCapturePointerOwnerGeometry(capture.Admission.Header, null,
                out ControlCoordinator.PointerOwnerGeometry geometry) ||
            !GeometryMatches(capture.Admission.Geometry, geometry) ||
            !root.IsPointerTargetHit(capture.Admission.Header, x, y) ||
            !root.TryGetSourcePointerForOwner(capture.Admission.Header, x, y, out double sourceX, out _) ||
            !TryGetColumnAt(root, new(geometry.Bounds, geometry.DrawingBounds, geometry.Clip),
                capture.Admission.Widths, sourceX, x, y, capture.HasHostViewport, capture.HostViewport,
                out int releaseColumn) || releaseColumn != capture.Column)
        { RetireHeaderClickCapture(root, capture); return; }

        _headerClickCapture = null;
        ControlCoordinator.MenuInputState retired = root.ReleasePhysicalPointerCapture(this, token, capture.Admission.Header,
            capture.PhysicalCapture.PressSequence);
        bool currentRelease = root.IsCurrentReleasedPhysicalPointer(this, capture.Admission.Header,
            capture.PhysicalCapture.TargetAttachment, capture.PhysicalCapture.PressSequence,
            capture.PhysicalCapture.DisableStamp, capture.PhysicalCapture.OwnerDisableStamp, retired);
        if (currentRelease) RaiseColumnClicked(capture.Column);
    }

    private void CompleteResizeRelease(ControlCoordinator root, ListViewResizeCapture capture, double x, double y)
    {
        if (!IsCurrentResizeCapture(root, capture, requireCurrentGeometry: false))
        { RetireResizeCapture(root, capture); return; }
        if (!TryGetResizeLogicalDelta(root, capture, x, y, out double logicalDelta))
        { RetireResizeCapture(root, capture); return; }
        bool widthChanged = EndResizeCapture(capture, logicalDelta);
        ControlCoordinator.MenuInputState retired = root.ReleasePhysicalPointerCapture(this, capture.Operation, capture.Header,
            capture.PhysicalCapture.PressSequence);
        bool currentRelease = root.IsCurrentReleasedPhysicalPointer(this, capture.Header, capture.PhysicalCapture.TargetAttachment,
            capture.PhysicalCapture.PressSequence, capture.PhysicalCapture.DisableStamp,
            capture.PhysicalCapture.OwnerDisableStamp, retired);
        if (widthChanged && !IsDisposed && currentRelease)
            NotifyColumnWidthChanged();
    }

    internal bool TryGetResizeBoundary(ControlCoordinator root, ListViewResizeGeometry geometry,
        ListViewColumnWidths widths, double x, double y,
        bool hasHostViewport, LogicalBounds hostViewport, out int column)
    {
        column = -1;
        if (!TryGetHeaderGeometry(root, geometry, hasHostViewport, hostViewport,
            out LogicalBounds sourceDrawing, out DisplayTransform transform, out LogicalBounds visible) ||
            !double.IsFinite(widths.Total) ||
            x < visible.X || x > visible.Right || y < visible.Y || y > visible.Bottom) return false;
        double edge = sourceDrawing.X;
        double nearestDistance = double.PositiveInfinity;
        for (int i = 0; i < widths.Widths.Count; i++)
        {
            edge += widths.Widths[i];
            if (!double.IsFinite(edge)) return false;
            double displayEdge = transform.Map(edge, 0).X;
            if (!double.IsFinite(displayEdge) || displayEdge < visible.X || displayEdge > visible.Right) continue;
            double distance = Math.Abs(x - displayEdge);
            if (distance <= 4 && distance < nearestDistance) { column = i; nearestDistance = distance; }
        }
        return column >= 0;
    }

    internal bool TryGetColumnAt(ControlCoordinator root, ListViewResizeGeometry geometry,
        ListViewColumnWidths widths, double sourceX, double x, double y,
        bool hasHostViewport, LogicalBounds hostViewport, out int column)
    {
        column = -1;
        if (!TryGetHeaderGeometry(root, geometry, hasHostViewport, hostViewport,
            out LogicalBounds sourceDrawing, out _, out LogicalBounds visible) ||
            x < visible.X || x >= visible.Right || y < visible.Y || y >= visible.Bottom ||
            !double.IsFinite(sourceX)) return false;
        double edge = sourceDrawing.X;
        for (int i = 0; i < widths.Widths.Count; i++)
        {
            double next = edge + widths.Widths[i];
            if (!double.IsFinite(next)) return false;
            if (sourceX >= edge && sourceX < next) { column = i; return true; }
            edge = next;
        }
        return false;
    }

    internal ListViewResizeAdmission CaptureResizeAdmission(ListViewRow header, TypeAheadAncestorStamp[] ancestry,
        ListViewResizeGeometry geometry, long inputRevision, long interactionGeneration, long focusRevision,
        bool keyboardFocused, Control? focusedControl, bool hasHostViewport, LogicalBounds hostViewport)
    {
        VerifyOwnerThread();
        return new(this, header, _columnWidths, ancestry, geometry, _revision, AttachmentVersion, _lifecycleGeneration,
            _eligibilityGeneration, header.AttachmentVersion, header.EligibilityGeneration, inputRevision,
            interactionGeneration, focusRevision, keyboardFocused, focusedControl, focusedControl?.AttachmentVersion ?? 0,
            hasHostViewport, hostViewport);
    }

    internal bool IsCurrentResizeAdmission(ListViewResizeAdmission admission)
    {
        if (IsDisposed) return false;
        VerifyOwnerThread();
        return ReferenceEquals(admission.View, this) && !admission.Header.IsDisposed &&
            admission.Header.OwnerThreadId == OwnerThreadId && admission.Header.IsAttached && !HasDetachingNodeInSubtree() &&
            !admission.Header.HasDetachingNodeInSubtree() && AttachmentVersion == admission.ViewAttachment &&
            _revision == admission.ViewRevision && _lifecycleGeneration == admission.ViewLifecycle &&
            _eligibilityGeneration == admission.ViewEligibility && admission.Header.AttachmentVersion == admission.HeaderAttachment &&
            admission.Header.EligibilityGeneration == admission.HeaderEligibility &&
            ReferenceEquals(_columnWidths, admission.Widths) && IsCurrentPrivateRow(admission.Header);
    }

    internal bool IsCurrentResizeAdmission(ControlCoordinator root, ListViewResizeAdmission admission) =>
        ReferenceEquals(admission.View, this) && IsCurrentResizeAdmission(admission) &&
        root.IsCurrentInputIdentity(admission.InputRevision, admission.FocusRevision, admission.InteractionGeneration,
            admission.KeyboardFocused, admission.FocusedControl, admission.FocusedAttachment, admission.Ancestry) &&
        root.IsInputListViewOwnerEligible(this) && root.IsInputFocusTargetEligible(this, admission.Header);

    internal bool IsCurrentHeaderClickCapture(ControlCoordinator root, ListViewHeaderClickCapture capture,
        bool requireCurrentGeometry = true) =>
        ReferenceEquals(capture.Admission.View, this) && ReferenceEquals(_headerClickCapture, capture) &&
        IsCurrentResizeAdmission(capture.Admission) && capture.ViewRevision == _revision && capture.Admission.Header.IsEnabled &&
        root.IsCurrentPhysicalPointerCapture(this, capture.Admission, capture.Admission.Header, capture.PhysicalCapture) &&
        root.IsCurrentInputIdentity(capture.InputRevision, capture.FocusRevision, capture.InteractionGeneration,
            capture.Admission.KeyboardFocused, capture.Admission.FocusedControl, capture.Admission.FocusedAttachment,
            capture.Admission.Ancestry) && root.IsInputViewportCurrent(capture.HasHostViewport, capture.HostViewport) &&
        root.IsInputListViewOwnerEligible(this) && root.IsInputFocusTargetEligible(this, capture.Admission.Header) &&
        (!requireCurrentGeometry || root.TryCapturePointerOwnerGeometry(capture.Admission.Header, null,
            out ControlCoordinator.PointerOwnerGeometry current) && GeometryMatches(capture.Admission.Geometry, current));

    internal bool IsCurrentResizeCapture(ListViewResizeCapture capture) =>
        ReferenceEquals(capture.View, this) && capture.Operation.Identity != 0 && !IsDisposed && !capture.Header.IsDisposed &&
        OwnerThreadId == capture.Header.OwnerThreadId && _revision == capture.ViewRevision && capture.Header.IsAttached &&
        !HasDetachingNodeInSubtree() && !capture.Header.HasDetachingNodeInSubtree() &&
        IsColumnResizeCurrent(capture.Operation, capture.ExpectedWidths) && AttachmentVersion == capture.ViewAttachment &&
        _lifecycleGeneration == capture.ViewLifecycle && _eligibilityGeneration == capture.ViewEligibility &&
        capture.Header.AttachmentVersion == capture.HeaderAttachment && capture.Header.EligibilityGeneration == capture.HeaderEligibility &&
        IsCurrentPrivateRow(capture.Header);

    internal bool IsCurrentResizeCapture(ControlCoordinator root, ListViewResizeCapture capture,
        bool requireCurrentGeometry = true) =>
        ReferenceEquals(capture.View, this) && IsCurrentResizeCapture(capture) &&
        root.IsCurrentPhysicalPointerCapture(this, capture.Operation, capture.Header, capture.PhysicalCapture) &&
        root.IsCurrentInputIdentity(capture.InputRevision, capture.FocusRevision, capture.InteractionGeneration,
            capture.KeyboardFocused, capture.FocusedControl, capture.FocusedAttachment, capture.Ancestry) &&
        root.IsInputListViewOwnerEligible(this) && root.IsInputFocusTargetEligible(this, capture.Header) &&
        root.HasInputFocusPlacement(capture.Header) &&
        (!requireCurrentGeometry || root.TryCapturePointerOwnerGeometry(capture.Header, null,
            out ControlCoordinator.PointerOwnerGeometry current) &&
            IsCompatibleResizeGeometry(root, capture.Geometry,
                GetActiveResizeGeometry(root, null,
                    new(current.Bounds, current.DrawingBounds, current.Clip))));

    private ListViewResizeGeometry GetActiveResizeGeometry(ControlCoordinator root, BlockLayoutResult? candidate,
        ListViewResizeGeometry headerGeometry)
    {
        if (!root.TryGetLayoutPlacementForOwner(_viewport, candidate,
            out LayoutBox viewportBox, out LogicalBounds viewportClip)) return headerGeometry;

        // The header grows during a drag, so compare its stable viewport instead of its changing width.
        LogicalBounds visibleViewport = viewportBox.ContentBox.Intersect(viewportClip);
        var activeClip = new LogicalBounds(visibleViewport.X, headerGeometry.Clip.Y,
            visibleViewport.Width, headerGeometry.Clip.Height);
        return headerGeometry with { Clip = activeClip };
    }

    private bool TryGetHeaderGeometry(ControlCoordinator root, ListViewResizeGeometry geometry,
        bool hasHostViewport, LogicalBounds hostViewport, out LogicalBounds sourceDrawing,
        out DisplayTransform transform, out LogicalBounds visible)
    {
        sourceDrawing = geometry.DrawingBounds;
        visible = default;
        transform = DisplayTransform.Identity;
        if (_header.IsDisposed || !IsCurrentPrivateRow(_header)) return false;
        transform = root.GetDisplayTransform(_header);
        return transform.IsInvertible && TryGetVisibleHeaderBounds(geometry, hasHostViewport, hostViewport, out visible);
    }

    private static bool TryGetVisibleHeaderBounds(ListViewResizeGeometry geometry,
        bool hasHostViewport, LogicalBounds hostViewport, out LogicalBounds visible)
    {
        visible = geometry.HeaderBounds.Intersect(geometry.Clip);
        if (hasHostViewport) visible = visible.Intersect(hostViewport);
        return double.IsFinite(visible.X) && double.IsFinite(visible.Y) &&
            double.IsFinite(visible.Width) && double.IsFinite(visible.Height) &&
            visible.Width > 0 && visible.Height > 0;
    }

    internal bool TryPublishResizeWidth(ListViewResizeCapture capture, double logicalDelta, out ListViewColumnWidths published)
    {
        published = capture.ExpectedWidths;
        if (!ReferenceEquals(_resizeCapture, capture) || !double.IsFinite(logicalDelta)) return false;
        double proposal = capture.StartColumnWidth + logicalDelta;
        return double.IsFinite(proposal) &&
            TryPublishColumnWidth(capture.Column, proposal, capture.ExpectedWidths, out published);
    }

    private static bool TryGetResizeLogicalDelta(ControlCoordinator root, ListViewResizeCapture capture,
        double windowX, double windowY, out double logicalDelta)
    {
        logicalDelta = 0;
        DisplayTransform transform = root.GetDisplayTransform(capture.Header);
        if (!transform.IsInvertible || !double.IsFinite(transform.TranslateX) || !double.IsFinite(transform.TranslateY) ||
            !double.IsFinite(windowX) || !double.IsFinite(windowY)) return false;
        logicalDelta = (windowX - capture.StartWindowX) / transform.ScaleX;
        return double.IsFinite(logicalDelta);
    }

    internal bool ApplyResizePointerMove(ControlCoordinator root, ListViewResizeCapture capture, double x, double y)
    {
        VerifyOwnerThread();
        if (!IsCurrentResizeCapture(root, capture)) return false;
        if (!double.IsFinite(x)) return true;
        if (!TryGetResizeLogicalDelta(root, capture, x, y, out double logicalDelta)) return false;
        if (TryPublishResizeWidth(capture, logicalDelta, out ListViewColumnWidths published))
        {
            if (!UpdateResizeCapture(capture, published, out _)) return false;
            root.SetPointerWithinHostViewport(x, y);
            NotifyColumnWidthChanged();
        }
        else root.SetPointerWithinHostViewport(x, y);
        return true;
    }

    internal bool IsCompatibleResizeGeometry(ControlCoordinator root,
        ListViewResizeGeometry initial, ListViewResizeGeometry current)
    {
        DisplayTransform transform = root.GetDisplayTransform(_header);
        if (!transform.IsInvertible) return false;
        double initialHorizontalOrigin = transform.ScaleX < 0 ? initial.HeaderBounds.Right : initial.HeaderBounds.X;
        double currentHorizontalOrigin = transform.ScaleX < 0 ? current.HeaderBounds.Right : current.HeaderBounds.X;
        return initialHorizontalOrigin == currentHorizontalOrigin && initial.HeaderBounds.Y == current.HeaderBounds.Y &&
            initial.DrawingBounds.X == current.DrawingBounds.X && initial.DrawingBounds.Y == current.DrawingBounds.Y &&
            initial.Clip == current.Clip;
    }

    internal bool RetireResizeCapture(ListViewResizeCapture capture)
    {
        if (!IsDisposed) VerifyOwnerThread();
        if (!ReferenceEquals(_resizeCapture, capture) && !ReferenceEquals(_activeColumnResizeOperation, capture.Operation)) return false;
        bool changed = !ReferenceEquals(_columnWidths, capture.StartWidths);
        bool restored = ReferenceEquals(_activeColumnResizeOperation, capture.Operation) && RestoreColumnResize(capture.Operation);
        if (ReferenceEquals(_resizeCapture, capture)) _resizeCapture = null;
        return changed && restored;
    }

    internal bool EndResizeCapture(ListViewResizeCapture capture, double logicalDelta)
    {
        VerifyOwnerThread();
        if (!ReferenceEquals(_resizeCapture, capture)) return false;
        bool changed = TryPublishResizeWidth(capture, logicalDelta, out _);
        EndColumnResize(capture.Operation);
        _resizeCapture = null;
        return changed;
    }

    internal bool IsCheckMarkerHit(ListViewCheckGeometry geometry, double x, double y) =>
        geometry.MarkerBounds.Width > 0 && geometry.MarkerBounds.Height > 0 && geometry.MarkerBounds.Contains(x, y) &&
        geometry.FirstCellSlot.Contains(x, y) && geometry.Clip.Contains(x, y);

    internal bool IsCheckMarkerHit(ListViewCheckAdmission admission, double x, double y)
    {
        if (!ReferenceEquals(admission.View, this) || !admission.ToggleIntent || !IsCurrentCheckAdmission(admission))
            return false;
        return IsCheckMarkerHit(admission.Geometry, x, y);
    }

    internal object? CaptureRowInputPressAdmission(ControlCoordinator root, ListViewRow row, bool pointer,
        double? x, double? y, bool shift, bool control, bool alt, bool super)
    {
        if (ReferenceEquals(row, Header) || row.Item is not { } item || !TryCaptureFocusEligibility(row, out ListViewFocusEligibilitySnapshot focus))
            return null;
        ListViewRowGestureAdmission gesture = CaptureRowGesture(row, item);
        ListView.KeyboardState? controlSpace = !pointer && control && !alt && !super ? CaptureKeyboardState(row) : null;
        bool extendedControlSpace = controlSpace is { } state && SupportsControlSpace(state);
        ListViewCheckAdmission? check = null;
        if (!extendedControlSpace && CheckBoxes && (pointer && x is double px && y is double py || !pointer) &&
            TryCaptureCheckAdmission(root, row, item, pointer, x ?? 0, y ?? 0, out ListViewCheckAdmission capturedCheck))
            check = capturedCheck;
        return new ListViewInputPressAdmission(this, row, pointer, x, y, shift && !alt && !super,
            control && !alt && !super, alt, super, controlSpace, check, gesture, focus,
            root.HasHostViewportForOwner, root.HostViewportForOwner, root.UsesBlockLayoutForOwner,
            root.InputLayoutViewportForOwner);
    }

    internal bool IsCurrentRowInputPressAdmission(object? admission, ControlCoordinator root, bool afterFocus)
    {
        if (admission is not ListViewInputPressAdmission captured || !ReferenceEquals(captured.View, this) ||
            !ReferenceEquals(captured.Row.Owner, this) || !IsFocusEligibilityCurrent(root, captured.FocusEligibility) ||
            !IsCurrentRowGesture(captured.GestureAdmission)) return false;
        return captured.Pointer
            ? root.IsCurrentInputControlRoute(this, captured.Row, captured.HasHostViewport, captured.HostViewport,
                captured.UsesBlockLayout, captured.LayoutViewport)
            : root.IsCurrentKeyboardTargetForOwner(captured.Row, captured.Row.AttachmentVersion);
    }

    internal bool TryHandleRowInputPressWithoutCapture(object? admission, ControlCoordinator root)
    {
        if (admission is not ListViewInputPressAdmission captured || captured.Pointer ||
            captured.ControlSpaceState is not { } state || !IsCurrentRowInputPressAdmission(captured, root, afterFocus: true)) return false;
        return HandleControlSpace(state, captured.Row, captured.Control, captured.Alt, captured.Super,
            root.IsCurrentKeyboardTargetForOwner(captured.Row, captured.Row.AttachmentVersion), captured.GestureAdmission);
    }

    internal void BeginOwnedRowInputPress(ControlCoordinator root, ListViewRow row, long identity,
        ControlCoordinator.InputOwner owner, InputPressRootStamp rootStamp, object? admission)
    {
        if (admission is not ListViewInputPressAdmission captured || !ReferenceEquals(captured.Row, row) ||
            !IsCurrentRowInputPressAdmission(captured, root, afterFocus: true)) return;
        ListViewCheckAdmission? check;
        if (captured.CheckAdmission is { } candidate)
        {
            check = IsCurrentCheckAdmission(root, candidate, requireInputState: false) ? candidate : null;
        }
        else if (owner == ControlCoordinator.InputOwner.Space && CheckBoxes && !captured.Pointer &&
            captured.ControlSpaceState is null &&
            TryCaptureCheckAdmission(root, row, captured.GestureAdmission.Item, pointer: false, 0, 0,
                out ListViewCheckAdmission currentCheck))
        {
            check = currentCheck;
        }
        else
        {
            check = null;
        }
        BeginRowInputCapture(row, check, captured.GestureAdmission, captured.Shift, captured.Control,
            owner == ControlCoordinator.InputOwner.Space, rootStamp.FocusRevision, identity, rootStamp.InputRevision);
    }

    internal bool IsOwnedRowInputPressCurrent(ControlCoordinator root, ListViewRow row, long identity,
        InputPressRootStamp expected, InputPressRootStamp current)
    {
        if (_rowInputCapture is not { } capture || capture.InteractionGeneration != identity ||
            !ReferenceEquals(capture.Row, row) || capture.InputRevision != current.InputRevision ||
            capture.FocusRevision != current.FocusRevision || expected.FocusRevision != current.FocusRevision ||
            current.InputRevision != root.InputRevisionForOwner || current.FocusRevision != root.KeyboardFocusRevisionForOwner)
            return false;
        ControlCoordinator.InputOwner owner = (ControlCoordinator.InputOwner)root.InputOwnerForOwner;
        return IsActiveRowInputCurrent(root, row, owner, capture.OperationIdentity);
    }

    internal bool TryAdvanceOwnedRowInputPressRootStamp(ControlCoordinator root, ListViewRow row, long identity,
        InputPressRootStamp previous, InputPressRootStamp current)
    {
        if (_rowInputCapture is not { } capture || capture.InteractionGeneration != identity ||
            !ReferenceEquals(capture.Row, row) || capture.InputRevision != previous.InputRevision ||
            previous.FocusRevision != current.FocusRevision || current.InputRevision != root.InputRevisionForOwner ||
            current.FocusRevision != root.KeyboardFocusRevisionForOwner) return false;
        ControlCoordinator.InputOwner owner = (ControlCoordinator.InputOwner)root.InputOwnerForOwner;
        return TryAdvanceActiveRowInputRevision(root, row, owner, capture.OperationIdentity,
            previous.InputRevision, current.InputRevision);
    }

    internal void UpdateOwnedRowInputPress(ControlCoordinator root, ListViewRow row, long identity, bool pressed)
    {
        if (_rowInputCapture is not { } capture || capture.InteractionGeneration != identity ||
            !ReferenceEquals(capture.Row, row)) return;
        ControlCoordinator.InputOwner owner = (ControlCoordinator.InputOwner)root.InputOwnerForOwner;
        if (!IsActiveRowInputCurrent(root, row, owner, capture.OperationIdentity))
        { CancelActiveRowInputIfOwned(root, row, owner, capture.OperationIdentity, capture.RowAttachment); return; }
        root.RunInputStateMutation(() => { if (!row.IsDisposed) row.SetPressed(pressed); });
        if (!IsActiveRowInputCurrent(root, row, owner, capture.OperationIdentity))
            CancelActiveRowInputIfOwned(root, row, owner, capture.OperationIdentity, capture.RowAttachment);
    }

    internal bool CompleteOwnedRowInputPress(ControlCoordinator root, ListViewRow row, long identity,
        double? x, double? y)
    {
        if (_rowInputCapture is not { } capture || capture.InteractionGeneration != identity ||
            !ReferenceEquals(capture.Row, row)) return true;
        ControlCoordinator.InputOwner owner = capture.IsSpace ? ControlCoordinator.InputOwner.Space : ControlCoordinator.InputOwner.Mouse;
        if (!IsActiveRowInputCurrent(root, row, owner, capture.OperationIdentity))
        { CancelActiveRowInputIfOwned(root, row, owner, capture.OperationIdentity, capture.RowAttachment); return true; }
        if (owner == ControlCoordinator.InputOwner.Mouse)
        {
            if (x is not double pointerX || y is not double pointerY ||
                !root.PrepareOwnedInputPressRelease(row, identity, pointerX, pointerY)) return true;
            if (!root.TryGetSourcePointerForOwner(row, pointerX, pointerY,
                out double sourceX, out double sourceY))
            {
                root.CancelInput(reconciliation: true);
                return true;
            }
            if (_rowInputCapture is { } current && ReferenceEquals(current.OperationIdentity, capture.OperationIdentity))
                ReleasePointerRowInput(root, capture.OperationIdentity, pointerX, pointerY,
                    sourceX, sourceY, root.ActiveInputDisableStampForOwner);
            return true;
        }
        if (root.EnsureCurrentForInput() && IsActiveRowInputCurrent(root, row, owner, capture.OperationIdentity))
            ReleaseSpaceRowInput(root, capture.OperationIdentity, root.ActiveInputDisableStampForOwner);
        return true;
    }

    internal bool CancelOwnedRowInputPress(ControlCoordinator root, ListViewRow row, long identity, bool reconciliation)
    {
        ListViewRowInputCapture? capture = _rowInputCapture;
        if (capture is not null && (capture.InteractionGeneration != identity || !ReferenceEquals(capture.Row, row))) return true;
        if (capture is not null && !ReferenceEquals(_rowInputCapture, capture)) return true;
        long inputRevision = root.InputRevisionForOwner, focusRevision = root.KeyboardFocusRevisionForOwner;
        long interactionGeneration = root.InteractionGenerationForOwner;
        ControlCoordinator.InputOwner owner = capture is { } activeCapture
            ? activeCapture.IsSpace ? ControlCoordinator.InputOwner.Space : ControlCoordinator.InputOwner.Mouse
            : (ControlCoordinator.InputOwner)root.InputOwnerForOwner;
        long focusIntentGeneration = 0;
        bool advanceFocus = capture is not null && IsRetiredFocusContinuationEligible(root, capture, activeRowPress: true,
            inputRevision, focusRevision, interactionGeneration, out focusIntentGeneration);
        if (!root.TryRetireOwnedInputPress(row, identity, capture?.RowAttachment ?? root.ActiveAttachmentVersionForOwner,
            owner, interactionGeneration, advanceInputRevision: true,
            out ControlCoordinator.OwnedControlInputRetirement retirement)) return true;
        if (capture is not null && !ClearRowInputCapture(capture)) return true;
        if (capture is not null && advanceFocus && retirement.InputRevision == unchecked(inputRevision + 1) &&
            retirement.FocusRevision == focusRevision && retirement.InteractionGeneration == unchecked(interactionGeneration + 1))
            TryAdvanceRetiredFocusGuard(capture.Row, focusIntentGeneration, focusRevision, inputRevision,
                interactionGeneration, retirement.InputRevision, retirement.InteractionGeneration);
        bool CleanupCurrent() => root.IsRetiredOwnedControlInputCurrent(retirement) &&
            (capture is null || IsRetiredRowInputCleanupCurrent(capture));
        if (capture is not null) ClearCancelledRowPress(root, capture.Row, reconciliation, CleanupCurrent);
        if (CleanupCurrent()) root.SetActivePathGuarded(null, CleanupCurrent);
        return true;
    }

    internal bool IsActiveRowInputCurrent(ControlCoordinator root, ListViewRow row, ControlCoordinator.InputOwner owner,
        object? expectedIdentity = null)
    {
        ListViewRowInputCapture? capture = _rowInputCapture;
        return expectedIdentity is not null && capture is not null && ReferenceEquals(capture.View, this) && ReferenceEquals(capture.Row, row) &&
            ReferenceEquals(capture.OperationIdentity, expectedIdentity) &&
            capture.IsSpace == (owner == ControlCoordinator.InputOwner.Space) &&
            root.IsOwnedControlInputCurrent(row, owner, capture.RowAttachment, capture.InputRevision,
                capture.FocusRevision, capture.InteractionGeneration) && IsCurrentRowInputCapture(root, capture);
    }

    internal void CancelActiveRowInputIfOwned(ControlCoordinator root, ListViewRow row,
        ControlCoordinator.InputOwner owner, object? expectedIdentity, long expectedAttachment)
    {
        if (expectedIdentity is null) return;
        ListViewRowInputCapture? current = _rowInputCapture;
        if (current is null || !ReferenceEquals(current.OperationIdentity, expectedIdentity) ||
            !ReferenceEquals(current.Row, row) || current.IsSpace != (owner == ControlCoordinator.InputOwner.Space) ||
            current.RowAttachment != expectedAttachment) return;
        if (root.IsOwnedInputPressRetirementCurrent(row, current.InteractionGeneration, expectedAttachment, owner))
            root.CancelInputForOwner(reconciliation: true);
    }

    internal bool ClearCancelledRowPress(ControlCoordinator root, ListViewRow row, bool reconciliation,
        Func<bool> continuationCurrent)
    {
        if (!continuationCurrent()) return false;
        if (!ReferenceEquals(row.Owner, this) || row.IsDisposed || !row.IsAttached) return continuationCurrent();
        if (reconciliation) root.RunInputStateMutation(() => { if (!row.IsDisposed) row.SetPressed(false); });
        else row.SetPressed(false);
        return continuationCurrent();
    }

    internal bool ReleasePointerRowInput(ControlCoordinator root, object expectedIdentity,
        double hostX, double hostY, double sourceX, double sourceY,
        ControlCoordinator.DisableRevisionStamp? disableStamp)
    {
        if (_rowInputCapture is not { IsSpace: false } capture || !ReferenceEquals(capture.OperationIdentity, expectedIdentity)) return false;
        ListViewRowInputRetirement? retired = RetireRowInput(root, capture, ControlCoordinator.InputOwner.Mouse, disableStamp,
            pointerX: hostX, pointerY: hostY,
            requireFocusedRow: false);
        if (retired is not { } release) return true;
        ListViewRowInputCapture receipt = release.Capture;
        if (!receipt.Row.IsDisposed && receipt.Row.AttachmentVersion == receipt.RowAttachment)
            receipt.Row.SetPressed(false);

        bool CleanupCurrent() => IsRetiredRowInputCleanupCurrent(release);
        if (CleanupCurrent()) root.SetActivePathGuarded(null, CleanupCurrent);
        bool ActionCurrent() => release.ActionCandidate && release.DisableStamp is { IsCurrent: true } &&
            IsRetiredRowInputActionCurrent(release) && Owns(receipt.Item);
        if (!ActionCurrent()) return true;
        try { if (!root.EnsureCurrentForInput()) return true; }
        catch (ObjectDisposedException) when (root.IsDisposedForOwner) { return true; }
        if (!ActionCurrent() || root.IsInputLayoutDirtyForOwner || !root.IsPointerTargetHit(receipt.Row, hostX, hostY)) return true;

        ListViewCheckAdmission? checkAdmission = receipt.CheckAdmission is { } admittedCheck && IsCheckMarkerHit(admittedCheck, sourceX, sourceY)
            ? admittedCheck : null;
        if (checkAdmission is not null)
        {
            if (!TryRevealCheckTarget(root, checkAdmission, release.RootRetirement.InputRevision, release.RootRetirement.FocusRevision,
                release.RootRetirement.InteractionGeneration, release.DisableStamp, out ListViewCheckAdmission settledAdmission)) return true;
            checkAdmission = settledAdmission;
        }
        CompleteRowInputSelection(root, receipt, checkAdmission, release.RootRetirement.InputRevision,
            release.RootRetirement.FocusRevision, release.RootRetirement.InteractionGeneration, release.DisableStamp);
        return true;
    }

    internal bool ReleaseSpaceRowInput(ControlCoordinator root, object expectedIdentity,
        ControlCoordinator.DisableRevisionStamp? disableStamp)
    {
        if (_rowInputCapture is not { IsSpace: true } capture || !ReferenceEquals(capture.OperationIdentity, expectedIdentity)) return false;
        ListViewRowInputRetirement? retired = RetireRowInput(root, capture, ControlCoordinator.InputOwner.Space, disableStamp, pointerX: null, pointerY: null,
            requireFocusedRow: true);
        if (retired is not { } release) return true;
        ListViewRowInputCapture receipt = release.Capture;
        if (!receipt.Row.IsDisposed && receipt.Row.AttachmentVersion == receipt.RowAttachment)
            receipt.Row.SetPressed(false);
        bool CleanupCurrent() => IsRetiredRowInputCleanupCurrent(release);
        if (CleanupCurrent()) root.SetActivePathGuarded(null, CleanupCurrent);
        bool ActionCurrent() => release.ActionCandidate && release.DisableStamp is { IsCurrent: true } &&
            IsRetiredRowInputActionCurrent(release) && root.HasKeyboardFocus &&
            ReferenceEquals(root.FocusedControlForOwner, receipt.Row) &&
            root.IsCurrentKeyboardTargetForOwner(receipt.Row, receipt.RowAttachment);
        if (!ActionCurrent()) return true;
        try { if (!root.EnsureCurrentForInput()) return true; }
        catch (ObjectDisposedException) when (root.IsDisposedForOwner) { return true; }
        if (!ActionCurrent() || root.IsInputLayoutDirtyForOwner || !root.HasKeyboardFocus ||
            !ReferenceEquals(root.FocusedControlForOwner, receipt.Row) ||
            !root.IsCurrentKeyboardTargetForOwner(receipt.Row, receipt.RowAttachment)) return true;
        ListViewCheckAdmission? checkAdmission = receipt.CheckAdmission is { ToggleIntent: true } admittedCheck ? admittedCheck : null;
        if (checkAdmission is not null)
        {
            if (!TryRevealCheckTarget(root, checkAdmission, release.RootRetirement.InputRevision,
                release.RootRetirement.FocusRevision, release.RootRetirement.InteractionGeneration,
                release.DisableStamp, out ListViewCheckAdmission settledAdmission)) return true;
            checkAdmission = settledAdmission;
        }
        CompleteRowInputSelection(root, receipt, checkAdmission, release.RootRetirement.InputRevision,
            release.RootRetirement.FocusRevision, release.RootRetirement.InteractionGeneration, release.DisableStamp);
        return true;
    }

    private ListViewRowInputRetirement? RetireRowInput(ControlCoordinator root, ListViewRowInputCapture receipt,
        ControlCoordinator.InputOwner owner,
        ControlCoordinator.DisableRevisionStamp? disableStamp, double? pointerX, double? pointerY, bool requireFocusedRow)
    {
        if (!ReferenceEquals(_rowInputCapture, receipt) ||
            !IsActiveRowInputCurrent(root, receipt.Row, owner, receipt.OperationIdentity)) return null;
        bool actionCandidate = disableStamp is { IsCurrent: true } && (owner switch
        {
            ControlCoordinator.InputOwner.Mouse when pointerX is double x && pointerY is double y => root.IsPointerTargetHit(receipt.Row, x, y),
            ControlCoordinator.InputOwner.Space when requireFocusedRow => root.HasKeyboardFocus &&
                ReferenceEquals(root.FocusedControlForOwner, receipt.Row) &&
                root.IsCurrentKeyboardTargetForOwner(receipt.Row, receipt.RowAttachment),
            _ => false
        });
        if (!ClearRowInputCapture(receipt) || !root.TryRetireOwnedInputPress(receipt.Row, receipt.InteractionGeneration,
            receipt.RowAttachment, owner, receipt.InteractionGeneration, advanceInputRevision: false,
            out ControlCoordinator.OwnedControlInputRetirement rootRetirement)) return null;
        return new(receipt, actionCandidate, rootRetirement, disableStamp);
    }

    private bool IsRetiredRowInputActionCurrent(ListViewRowInputRetirement retirement) =>
        IsRetiredRowInputCleanupCurrent(retirement) && IsRetiredRowInputActionCurrent(retirement.Capture);

    private bool IsRetiredRowInputCleanupCurrent(ListViewRowInputRetirement retirement) =>
        retirement.RootRetirement.Target.OwnerThreadId == OwnerThreadId &&
        retirement.Capture.ViewAttachment == AttachmentVersion &&
        retirement.Capture.ViewLifecycleGeneration == _lifecycleGeneration &&
        retirement.Capture.RowAttachment == retirement.Capture.Row.AttachmentVersion &&
        IsRetiredRowInputCleanupCurrent(retirement.Capture) &&
        _inputCoordinator is { } root && root.IsRetiredOwnedControlInputCurrent(retirement.RootRetirement);

    internal ListViewRowInputCapture? BeginRowInputCapture(ListViewRow row, ListViewCheckAdmission? checkAdmission,
        ListViewRowGestureAdmission? gesture, bool shift, bool control, bool isSpace, long focusRevision,
        long interactionGeneration, long inputRevision)
    {
        VerifyOwnerThread();
        _rowInputCapture = null;
        if (!TryGetRow(row, out _, out ListViewItem? item, out bool header) || item is null || header) return null;
        return _rowInputCapture = new(this, item, row, ++_nextRowInputCaptureGeneration, new object(), _revision, AttachmentVersion,
            row.AttachmentVersion, focusRevision, interactionGeneration, inputRevision, _eligibilityGeneration,
            row.EligibilityGeneration, _lifecycleGeneration, isSpace, checkAdmission, gesture, shift, control);
    }

    internal bool ClearRowInputCapture(ListViewRowInputCapture current)
    {
        if (!IsDisposed) VerifyOwnerThread();
        if (!ReferenceEquals(_rowInputCapture, current)) return false;
        _rowInputCapture = null;
        return true;
    }

    internal bool AdvanceRowInputCaptureInputRevision(ListViewRowInputCapture current, long previousRevision,
        long nextRevision, out ListViewRowInputCapture next)
    {
        VerifyOwnerThread();
        next = current;
        if (!IsSameRowInputCapture(current) || current.InputRevision != previousRevision) return false;
        next = current with { InputRevision = nextRevision };
        _rowInputCapture = next;
        return true;
    }

    internal bool TryAdvanceActiveRowInputRevision(ControlCoordinator root, ListViewRow row,
        ControlCoordinator.InputOwner owner, object expectedIdentity, long previousRevision, long nextRevision)
    {
        ListViewRowInputCapture? current = _rowInputCapture;
        if (current is null || !ReferenceEquals(current.OperationIdentity, expectedIdentity) || !ReferenceEquals(current.Row, row) ||
            current.IsSpace != (owner == ControlCoordinator.InputOwner.Space) ||
            current.InputRevision != previousRevision ||
            !root.IsOwnedControlInputCurrent(row, owner, current.RowAttachment, nextRevision,
                current.FocusRevision, current.InteractionGeneration)) return false;
        return AdvanceRowInputCaptureInputRevision(current, previousRevision, nextRevision, out _);
    }

    internal bool IsSameRowInputCapture(ListViewRowInputCapture capture)
    {
        if (IsDisposed || _rowInputCapture is not { } current) return false;
        VerifyOwnerThread();
        return ReferenceEquals(current.View, capture.View) && ReferenceEquals(current.Item, capture.Item) &&
            ReferenceEquals(current.Row, capture.Row) && current.Generation == capture.Generation &&
            ReferenceEquals(current.OperationIdentity, capture.OperationIdentity) &&
            current.ViewRevision == capture.ViewRevision && current.ViewAttachment == capture.ViewAttachment &&
            current.RowAttachment == capture.RowAttachment && current.FocusRevision == capture.FocusRevision &&
            current.InteractionGeneration == capture.InteractionGeneration && current.InputRevision == capture.InputRevision &&
            current.ViewEligibilityGeneration == capture.ViewEligibilityGeneration &&
            current.RowEligibilityGeneration == capture.RowEligibilityGeneration &&
            current.ViewLifecycleGeneration == capture.ViewLifecycleGeneration && current.IsSpace == capture.IsSpace &&
            ReferenceEquals(current.CheckAdmission, capture.CheckAdmission) &&
            ReferenceEquals(current.GestureAdmission, capture.GestureAdmission) &&
            current.Shift == capture.Shift && current.Control == capture.Control;
    }

    internal bool IsRetiredRowInputActionCurrent(ListViewRowInputCapture capture) =>
        !IsDisposed && ReferenceEquals(capture.View, this) && !capture.Row.IsDisposed &&
        capture.ViewAttachment == AttachmentVersion && capture.ViewLifecycleGeneration == _lifecycleGeneration &&
        capture.ViewRevision == _revision && capture.ViewEligibilityGeneration == _eligibilityGeneration &&
        capture.RowAttachment == capture.Row.AttachmentVersion &&
        capture.RowEligibilityGeneration == capture.Row.EligibilityGeneration;

    internal bool IsRetiredRowInputCleanupCurrent(ListViewRowInputCapture capture) =>
        !IsDisposed && ReferenceEquals(capture.View, this) && !capture.Row.IsDisposed &&
        capture.ViewAttachment == AttachmentVersion && capture.ViewLifecycleGeneration == _lifecycleGeneration &&
        capture.RowAttachment == capture.Row.AttachmentVersion;

    internal bool IsCurrentRowInputCapture(ListViewRowInputCapture capture)
    {
        if (IsDisposed) return false;
        VerifyOwnerThread();
        return ReferenceEquals(_rowInputCapture, capture) && ReferenceEquals(capture.View, this) &&
        !capture.Row.IsDisposed && capture.Row.Owner == this && ReferenceEquals(capture.Row.Item, capture.Item) &&
        capture.Generation != 0 && capture.ViewRevision == _revision && capture.ViewAttachment == AttachmentVersion &&
        capture.ViewLifecycleGeneration == _lifecycleGeneration && capture.ViewEligibilityGeneration == _eligibilityGeneration &&
        capture.RowAttachment == capture.Row.AttachmentVersion && capture.RowEligibilityGeneration == capture.Row.EligibilityGeneration &&
        Owns(capture.Item) && (capture.CheckAdmission is not { ToggleIntent: true } check || IsCurrentCheckAdmission(check)) &&
        (capture.GestureAdmission is null || IsCurrentRowGesture(capture.GestureAdmission));
    }

    internal bool IsCurrentRowInputCapture(ControlCoordinator root, ListViewRowInputCapture capture)
    {
        if (!IsCurrentRowInputCapture(capture)) return false;
        if (capture.CheckAdmission is { ToggleIntent: true } check)
            return root.IsCurrentInputControlRoute(this, capture.Row, check.HasHostViewport, check.HostViewport,
                check.UsesBlockLayout, check.LayoutViewport);
        return root.IsInputFocusTargetEligible(this, capture.Row);
    }

    internal ListViewRowGestureAdmission CaptureRowGesture(ListViewRow row, ListViewItem item)
    {
        VerifyOwnerThread();
        return new(this, item, row, _revision, AttachmentVersion, _lifecycleGeneration, _selectionMode,
            _selectedItems.ToArray(), _selectionAnchor);
    }

    internal void CompleteRowInputSelection(ControlCoordinator root, ListViewRowInputCapture capture,
        ListViewCheckAdmission? checkAdmission, long inputRevision, long focusRevision, long interactionGeneration,
        ControlCoordinator.DisableRevisionStamp? disableStamp)
    {
        VerifyOwnerThread();
        if (!ReferenceEquals(capture.View, this) || IsDisposed || capture.Row.IsDisposed || !Owns(capture.Item) ||
            !IsRetiredRowInputActionCurrent(capture)) return;
        if (checkAdmission is null)
        {
            CompleteRowInputSelection(capture.Item, capture.Shift, capture.Control, null, null, null);
            return;
        }

        if (!ReferenceEquals(checkAdmission.View, this) || !ReferenceEquals(checkAdmission.Item, capture.Item) ||
            !ReferenceEquals(checkAdmission.Row, capture.Row) || !checkAdmission.ToggleIntent) return;
        long expectedTreeChangeRevision = root.InputTreeChangeRevision;
        bool selectionReceiptValid = true;
        long expectedViewRevision = _revision + (_selectedItems.Length == 1 && ReferenceEquals(_selectedItems[0], capture.Item) &&
            ReferenceEquals(_selectionAnchor, capture.Item) ? 0 : 1);
        bool InputRouteCurrent() => root.IsCurrentReleasedInputAction(inputRevision, focusRevision, interactionGeneration, disableStamp) &&
            root.IsCurrentInputControlRoute(this, capture.Row, checkAdmission.HasHostViewport, checkAdmission.HostViewport,
                checkAdmission.UsesBlockLayout, checkAdmission.LayoutViewport);
        bool SelectionReceiptCurrent(long revision) => InputRouteCurrent() &&
            IsCurrentCheckSelectionReceipt(checkAdmission, capture.GestureAdmission, revision);
        void SelectionCheckpoint(int ownNotifications, long revision)
        {
            expectedTreeChangeRevision = unchecked(expectedTreeChangeRevision + ownNotifications);
            if (selectionReceiptValid && (root.InputTreeChangeRevision != expectedTreeChangeRevision ||
                !SelectionReceiptCurrent(revision))) selectionReceiptValid = false;
        }
        bool CanToggleCheck(long revision)
        {
            if (!root.EnsureCurrentForInput()) return false;
            return selectionReceiptValid && root.InputTreeChangeRevision == expectedTreeChangeRevision &&
                InputRouteCurrent() && !root.IsInputFocusLayoutSettling &&
                IsCurrentCheckSelectionReceipt(checkAdmission, capture.GestureAdmission, revision) &&
                TryCaptureCurrentCheckLayout(root, capture.Row, out ListViewCheckGeometry geometry,
                    out IReadOnlyList<ListViewCheckViewport> viewports) && geometry == checkAdmission.Geometry &&
                CheckViewportsEqual(checkAdmission.Viewports, viewports);
        }

        CompleteRowInputSelection(capture.Item, capture.Shift, capture.Control, checkAdmission,
            SelectionCheckpoint, CanToggleCheck);
    }

    internal void CompleteRowInputSelection(ListViewItem item, bool shift, bool control, ListViewCheckAdmission? checkAdmission,
        Action<int, long>? selectionReceipt, Func<long, bool>? canToggleCheck)
    {
        VerifyOwnerThread();
        bool alreadySingleton = _selectedItems.Length == 1 && ReferenceEquals(_selectedItems[0], item) &&
            ReferenceEquals(_selectionAnchor, item);
        long expectedViewRevision = _revision + (alreadySingleton ? 0 : 1);
        Action<int>? checkpoint = checkAdmission is null || selectionReceipt is null ? null :
            ownNotifications => selectionReceipt(ownNotifications, expectedViewRevision);
        SelectFromInput(item, checkAdmission is null && shift, checkAdmission is null && control, checkpoint);
        if (checkAdmission is null || selectionReceipt is null || canToggleCheck is null) return;
        selectionReceipt(0, expectedViewRevision);
        if (canToggleCheck(expectedViewRevision) && item.RawIsChecked == checkAdmission.IsChecked)
            item.IsChecked = !checkAdmission.IsChecked;
    }

    internal bool IsCurrentRowGesture(ListViewRowGestureAdmission admission)
    {
        if (IsDisposed) return false;
        VerifyOwnerThread();
        return ReferenceEquals(admission.View, this) && !admission.Row.IsDisposed &&
            AttachmentVersion == admission.Attachment && _lifecycleGeneration == admission.Lifecycle && _revision == admission.Revision &&
            _selectionMode == admission.Mode && ReferenceEquals(_selectionAnchor, admission.Anchor) &&
            _selectedItems.SequenceEqual(admission.Selection, ReferenceEqualityComparer.Instance) && Owns(admission.Item) &&
            ReferenceEquals(admission.Row.Owner, this) && ReferenceEquals(admission.Row.Item, admission.Item);
    }

    internal bool TryCaptureCheckAdmission(ListViewRow row, ListViewItem item, ListViewCheckGeometry geometry,
        IReadOnlyList<ListViewCheckViewport> viewports, bool pointer, double x, double y, long inputRevision, long focusRevision,
        long interactionGeneration, bool hasHostViewport, LogicalBounds hostViewport, bool usesBlockLayout, LogicalBounds layoutViewport,
        out ListViewCheckAdmission admission)
    {
        VerifyOwnerThread();
        admission = null!;
        if (!CheckBoxes || !Owns(item) || !ReferenceEquals(row.Owner, this) || !ReferenceEquals(row.Item, item))
            return false;
        bool toggleIntent = !pointer || IsCheckMarkerHit(geometry, x, y);
        admission = new(this, item, row, _revision, _columnWidths, CheckBoxes, item.RawIsChecked, geometry, toggleIntent,
            AttachmentVersion, _lifecycleGeneration, _eligibilityGeneration, row.AttachmentVersion, row.EligibilityGeneration,
            inputRevision, focusRevision, interactionGeneration, hasHostViewport, hostViewport, usesBlockLayout, layoutViewport,
            viewports);
        return true;
    }

    internal bool TryCaptureCheckAdmission(ControlCoordinator root, ListViewRow row, ListViewItem item,
        bool pointer, double x, double y, out ListViewCheckAdmission admission)
    {
        admission = null!;
        if (!root.TryGetCompletedInputPlacement(row, out LogicalBounds borderBounds, out LogicalBounds contentBounds,
            out LogicalBounds clip) || !TryCaptureCheckGeometry(row, borderBounds, contentBounds, clip,
            out ListViewCheckGeometry geometry) || !TryCaptureCheckViewports(root, row,
            out IReadOnlyList<ListViewCheckViewport> viewports)) return false;
        return TryCaptureCheckAdmission(row, item, geometry, viewports, pointer, x, y,
            root.InputRevisionForOwner, root.KeyboardFocusRevisionForOwner, root.InteractionGenerationForOwner,
            root.HasHostViewportForOwner, root.HostViewportForOwner, root.UsesBlockLayout,
            root.InputLayoutViewportForOwner, out admission);
    }

    private bool TryCaptureCheckViewports(ControlCoordinator root, ListViewRow row,
        out IReadOnlyList<ListViewCheckViewport> viewports)
    {
        viewports = Array.Empty<ListViewCheckViewport>();
        if (!root.UsesBlockLayout) return true;
        if (!root.CanProcessInputReveal) return false;
        var result = new List<ListViewCheckViewport>();
        for (UiElement? current = row.Parent as UiElement; current is not null; current = current.Parent as UiElement)
        {
            if (!root.TryGetCompletedInputScrollState(current, out bool isScrollViewport, out LayoutBox box,
                out LogicalBounds clip, out var state)) return false;
            if (!isScrollViewport) continue;
            result.Add(new(current, current.AttachmentVersion, box.BorderBox, box.ContentBox, clip,
                state.ModeX, state.ModeY, state.OffsetX, state.OffsetY, state.ExtentX, state.ExtentY,
                state.Width, state.Height));
        }
        viewports = Array.AsReadOnly(result.ToArray());
        return true;
    }

    private bool TryCaptureCurrentCheckLayout(ControlCoordinator root, ListViewRow row,
        out ListViewCheckGeometry geometry, out IReadOnlyList<ListViewCheckViewport> viewports)
    {
        geometry = default;
        viewports = Array.Empty<ListViewCheckViewport>();
        return root.TryGetCompletedInputPlacement(row, out LogicalBounds borderBounds, out LogicalBounds contentBounds,
                out LogicalBounds clip) &&
            TryCaptureCheckGeometry(row, borderBounds, contentBounds, clip, out geometry) &&
            TryCaptureCheckViewports(root, row, out viewports);
    }

    private bool TryRefreshCheckAdmission(ControlCoordinator root, ListViewCheckAdmission admission,
        out ListViewCheckAdmission refreshed)
    {
        refreshed = admission;
        if (!TryCaptureCurrentCheckLayout(root, admission.Row, out ListViewCheckGeometry geometry,
            out IReadOnlyList<ListViewCheckViewport> viewports)) return false;
        refreshed = admission with { Geometry = geometry, Viewports = viewports };
        return true;
    }

    internal bool IsCurrentCheckAdmission(ListViewCheckAdmission admission)
    {
        if (IsDisposed) return false;
        VerifyOwnerThread();
        return ReferenceEquals(admission.View, this) && !admission.Row.IsDisposed &&
            AttachmentVersion == admission.ViewAttachment && _lifecycleGeneration == admission.ViewLifecycle &&
            _eligibilityGeneration == admission.ViewEligibility && admission.Row.AttachmentVersion == admission.RowAttachment &&
            admission.Row.EligibilityGeneration == admission.RowEligibility && ReferenceEquals(admission.Row.Owner, this) &&
            ReferenceEquals(admission.Row.Item, admission.Item) && Owns(admission.Item) && _revision == admission.ModelRevision &&
            ReferenceEquals(_columnWidths, admission.Widths) && CheckBoxes == admission.CheckBoxes && CheckBoxes &&
            admission.Item.RawIsChecked == admission.IsChecked;
    }

    internal bool IsCurrentCheckAdmission(ControlCoordinator root, ListViewCheckAdmission admission,
        bool requireInputState) => ReferenceEquals(admission.View, this) && IsCurrentCheckAdmission(admission) &&
        root.IsCurrentInputControlRoute(this, admission.Row, admission.HasHostViewport, admission.HostViewport,
            admission.UsesBlockLayout, admission.LayoutViewport) &&
        TryCaptureCurrentCheckLayout(root, admission.Row, out ListViewCheckGeometry geometry,
            out IReadOnlyList<ListViewCheckViewport> viewports) && geometry == admission.Geometry &&
        CheckViewportsEqual(admission.Viewports, viewports) && (!requireInputState ||
            root.IsCurrentInputState(admission.InputRevision, admission.FocusRevision, admission.InteractionGeneration));

    internal bool IsCurrentCheckAuthority(ControlCoordinator root, ListViewCheckAdmission admission,
        bool requireInputState) => ReferenceEquals(admission.View, this) && IsCurrentCheckAdmission(admission) &&
        root.IsCurrentInputControlRoute(this, admission.Row, admission.HasHostViewport, admission.HostViewport,
            admission.UsesBlockLayout, admission.LayoutViewport) && (!requireInputState ||
            root.IsCurrentInputState(admission.InputRevision, admission.FocusRevision, admission.InteractionGeneration));

    private static bool CheckViewportsEqual(IReadOnlyList<ListViewCheckViewport> expected,
        IReadOnlyList<ListViewCheckViewport> current)
    {
        if (current.Count != expected.Count) return false;
        for (int i = 0; i < current.Count; i++)
            if (current[i] != expected[i]) return false;
        return true;
    }

    internal bool IsCurrentCheckSelectionReceipt(ListViewCheckAdmission admission, ListViewRowGestureAdmission? gesture,
        long expectedViewRevision) =>
        ReferenceEquals(admission.View, this) && !IsDisposed && !admission.Row.IsDisposed && _revision == expectedViewRevision &&
        AttachmentVersion == admission.ViewAttachment && _lifecycleGeneration == admission.ViewLifecycle &&
        _eligibilityGeneration == admission.ViewEligibility && admission.Row.AttachmentVersion == admission.RowAttachment &&
        admission.Row.EligibilityGeneration == admission.RowEligibility && Owns(admission.Item) &&
        _selectedItems.Length == 1 && ReferenceEquals(_selectedItems[0], admission.Item) &&
        ReferenceEquals(_selectionAnchor, admission.Item) && (gesture is null || _selectionMode == gesture.Mode) &&
        CheckBoxes == admission.CheckBoxes && CheckBoxes && admission.Item.RawIsChecked == admission.IsChecked &&
        ReferenceEquals(_columnWidths, admission.Widths);

    internal bool CheckViewportsMatchAfterReveal(ListViewCheckAdmission beforeAdmission,
        ListViewCheckAdmission afterAdmission, int scrolledIndex, double deltaY)
    {
        IReadOnlyList<ListViewCheckViewport> before = beforeAdmission.Viewports;
        IReadOnlyList<ListViewCheckViewport> after = afterAdmission.Viewports;
        if (before.Count != after.Count) return false;
        for (int i = 0; i < before.Count; i++)
        {
            ListViewCheckViewport old = before[i], current = after[i];
            double expectedOffsetY = i == scrolledIndex ? old.OffsetY + deltaY : old.OffsetY;
            LogicalBounds expectedBorder = PredictedDescendantBounds(beforeAdmission, old.BorderBounds, i, scrolledIndex, deltaY);
            LogicalBounds expectedContent = PredictedDescendantBounds(beforeAdmission, old.ContentBounds, i, scrolledIndex, deltaY);
            LogicalBounds expectedClip = ExpectedViewportClip(beforeAdmission, i, scrolledIndex, deltaY);
            if (!ReferenceEquals(old.Element, current.Element) || old.Attachment != current.Attachment ||
                old.ModeX != current.ModeX || old.ModeY != current.ModeY || old.OffsetX != current.OffsetX ||
                current.OffsetY != expectedOffsetY || old.ExtentX != current.ExtentX || old.ExtentY != current.ExtentY ||
                old.Width != current.Width || old.Height != current.Height || current.BorderBounds != expectedBorder ||
                current.ContentBounds != expectedContent || current.Clip != expectedClip) return false;
        }
        return true;
    }

    internal ListViewCheckGeometry ExpectedCheckGeometryAfterReveal(ListViewCheckAdmission admission, int scrolledIndex, double deltaY)
    {
        LogicalBounds rowBorder = TranslateBounds(admission.Geometry.RowBorderBounds, -deltaY);
        LogicalBounds rowContent = TranslateBounds(admission.Geometry.RowContentBounds, -deltaY);
        LogicalBounds clip = admission.LayoutViewport;
        if (admission.HasHostViewport) clip = IntersectBounds(clip, admission.HostViewport);
        for (int i = 0; i < admission.Viewports.Count; i++)
            clip = IntersectBounds(clip, PredictedDescendantBounds(admission, admission.Viewports[i].ContentBounds, i, scrolledIndex, deltaY));
        clip = IntersectBounds(clip, rowBorder);
        return new(rowBorder, rowContent, clip, TranslateBounds(admission.Geometry.FirstCellSlot, -deltaY),
            TranslateBounds(admission.Geometry.MarkerBounds, -deltaY), admission.Geometry.CellInsets);
    }

    internal bool TryGetCheckRevealDelta(ListViewCheckAdmission admission, int viewportIndex, out double deltaY)
    {
        deltaY = 0;
        if (!ReferenceEquals(admission.View, this) || (uint)viewportIndex >= (uint)admission.Viewports.Count) return false;
        LogicalBounds reveal = admission.Geometry.RowBorderBounds;
        for (int inner = 0; inner < viewportIndex; inner++)
        {
            ListViewCheckViewport innerState = admission.Viewports[inner];
            double innerDelta = VerticalDelta(reveal, innerState.ContentBounds);
            if (innerState.ModeY == OverflowMode.Auto && innerDelta != 0) return false;
            reveal = IntersectBounds(reveal, innerState.ContentBounds);
        }
        ListViewCheckViewport viewport = admission.Viewports[viewportIndex];
        if (viewport.ModeY != OverflowMode.Auto) return true;
        deltaY = VerticalDelta(reveal, viewport.ContentBounds);
        return double.IsFinite(deltaY);
    }

    internal static double ExpectedCheckScrollOffset(ListViewCheckViewport viewport, double deltaY) =>
        Math.Clamp(viewport.OffsetY + deltaY, 0, Math.Max(0, viewport.ExtentY - viewport.Height));

    private static LogicalBounds ExpectedViewportClip(ListViewCheckAdmission admission, int viewportIndex,
        int scrolledIndex, double deltaY)
    {
        LogicalBounds clip = admission.LayoutViewport;
        if (admission.HasHostViewport) clip = IntersectBounds(clip, admission.HostViewport);
        for (int i = viewportIndex + 1; i < admission.Viewports.Count; i++)
            clip = IntersectBounds(clip, PredictedDescendantBounds(admission, admission.Viewports[i].ContentBounds, i, scrolledIndex, deltaY));
        return IntersectBounds(clip, PredictedDescendantBounds(admission,
            admission.Viewports[viewportIndex].BorderBounds, viewportIndex, scrolledIndex, deltaY));
    }

    private static LogicalBounds PredictedDescendantBounds(ListViewCheckAdmission admission, LogicalBounds bounds,
        int elementIndex, int scrolledIndex, double deltaY) =>
        TranslateBounds(bounds, elementIndex < scrolledIndex ? -deltaY : 0);

    private static LogicalBounds TranslateBounds(LogicalBounds bounds, double deltaY) =>
        new(bounds.X, bounds.Y + deltaY, bounds.Width, bounds.Height);

    private static double VerticalDelta(LogicalBounds reveal, LogicalBounds viewport) =>
        reveal.Height > viewport.Height ? reveal.Y - viewport.Y : reveal.Y < viewport.Y ? reveal.Y - viewport.Y :
        reveal.Bottom > viewport.Bottom ? reveal.Bottom - viewport.Bottom : 0;

    private static LogicalBounds IntersectBounds(LogicalBounds first, LogicalBounds second)
    {
        double left = Math.Max(first.X, second.X), top = Math.Max(first.Y, second.Y);
        double right = Math.Min(first.Right, second.Right), bottom = Math.Min(first.Bottom, second.Bottom);
        return right <= left || bottom <= top ? new(left, top, 0, 0) : new(left, top, right - left, bottom - top);
    }
}
