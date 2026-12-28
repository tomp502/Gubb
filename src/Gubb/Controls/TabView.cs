using System.Text.Json;
using Gubb.Contracts;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>Identifies the page and its index when a close request is raised.</summary>
/// <remarks>The page remains attached unless the application removes it from the <see cref="TabView"/>.</remarks>
/// <param name="page">The page whose close button was activated.</param><param name="pageIndex">Its index when the request was raised.</param>
public sealed class TabPageCloseRequestedEventArgs(UiElement page, int pageIndex) : EventArgs
{
    /// <summary>Gets the page whose close button was activated.</summary>
    public UiElement Page { get; } = page;
    /// <summary>Gets the page's index when the request was raised.</summary>
    public int PageIndex { get; } = pageIndex;
}

/// <summary>Identifies the selected pages before and after a <see cref="TabView"/> selection change.</summary>
/// <remarks>The references describe the completed change and do not track later selection changes.</remarks>
/// <param name="oldPage">The previously selected page, or <see langword="null"/>.</param><param name="newPage">The newly selected page, or <see langword="null"/>.</param>
public sealed class TabViewSelectionChangedEventArgs(UiElement? oldPage, UiElement? newPage) : EventArgs
{
    /// <summary>Gets the previously selected page.</summary>
    public UiElement? OldPage { get; } = oldPage;
    /// <summary>Gets the newly selected page.</summary>
    public UiElement? NewPage { get; } = newPage;
}

/// <summary>Hosts titled pages behind a scrollable tab strip.</summary>
/// <remarks>Each page is placed in a generated container. Switching pages hides inactive containers without detaching their pages; removing a page detaches it but does not dispose it. Use members on the owning UI thread. A page moved through a <see cref="TabViewDockLink"/> remains the same <see cref="UiElement"/> object.</remarks>
public partial class TabView : UiElement
{
    private const string CloseHoverHeaderClass = "tab-close-hover";
    internal override string TestingControlKind => "TabView";
    private sealed record HeaderRevealOffset(TabView Owner, UiElement Viewport, long OwnerAttachment,
        long ViewportAttachment, UiElement Page, Button Header, long HeaderAttachment, Button? CloseButton,
        long CloseButtonAttachment, int SelectedIndex, long SelectionRevision, long SelectionRequestIdentity,
        double DesiredOffset);

    internal enum HeaderRevealIntent { RevealOnly, RevealThenFocus }
    internal sealed record HeaderSelectionRepairReceipt(HeaderSelectionRequest Request,
        long InputRevision, int InputOwner, long InteractionGeneration, long FocusRevision,
        Control? FocusedControl, long FocusedAttachment, bool KeyboardFocused,
        bool TransitionInProgress, bool Complete);
    internal sealed class HeaderStripCapture
    {
        internal HeaderStripCapture(HeaderStripAdmission admission, bool forward, double viewportWidth,
            long interactionGeneration)
        {
            Admission = admission;
            Forward = forward;
            ViewportWidth = viewportWidth;
            InteractionGeneration = interactionGeneration;
            InputRevision = admission.InputRevision;
            ExpectedSelectionRequestIdentity = admission.SelectionRequestIdentity;
        }
        internal HeaderStripAdmission Admission { get; }
        internal TabView Owner => Admission.Owner;
        internal Button Button => Admission.Button;
        internal UiElement Viewport => Admission.Viewport;
        internal TypeAheadAncestorStamp[] Ancestry => Admission.Ancestry;
        internal long OwnerAttachment => Admission.OwnerAttachment;
        internal long ButtonAttachment => Admission.ButtonAttachment;
        internal long ViewportAttachment => Admission.ViewportAttachment;
        internal int SelectedIndex => Admission.SelectedIndex;
        internal long SelectionRevision => Admission.SelectionRevision;
        internal long SelectionRequestIdentity => Admission.SelectionRequestIdentity;
        internal Control? PriorFocus => Admission.PriorFocus;
        internal long PriorFocusAttachment => Admission.PriorFocusAttachment;
        internal long FocusRevision => Admission.FocusRevision;
        internal long InputRevision { get; set; }
        internal long InteractionGeneration { get; }
        internal long ExpectedSelectionRequestIdentity { get; set; }
        internal bool Forward { get; }
        internal double ViewportWidth { get; }
        internal ControlCoordinator.PhysicalPointerCaptureState PhysicalCapture { get; set; }
    }
    internal sealed record HeaderStripAdmission(TabView Owner, Button Button, UiElement Viewport,
        TypeAheadAncestorStamp[] Ancestry, long OwnerAttachment, long ButtonAttachment, long ViewportAttachment,
        int SelectedIndex, long SelectionRevision, long SelectionRequestIdentity, bool Forward, double ViewportWidth,
        ControlCoordinator.PointerOwnerGeometry Geometry, Control? PriorFocus, long PriorFocusAttachment,
        long FocusRevision, bool KeyboardFocused, long InputRevision, long InteractionGeneration);
    internal sealed record HeaderGesture(TabView Owner, Button Header, long OwnerAttachment,
        long HeaderAttachment, long StructureRevision, long CloseVisibilityGeneration, bool IsCloseButton,
        double? PressX, double? PressY);
    internal sealed record ReorderPress(TabView Owner, Button Header, int SourceIndex, double PressX, double PressY,
        long OwnerAttachment, long HeaderAttachment, long StructureRevision, long CloseVisibilityGeneration,
        long AllowReorderingGeneration, double ScrollOffset, long InteractionGeneration,
        ControlCoordinator.DisableRevisionStamp OwnerDisableStamp, ControlCoordinator.DisableRevisionStamp HeaderDisableStamp,
        TabViewDockLink? Link)
    {
        internal bool Dragged;
    }
    internal readonly record struct TransferDrop(TabView Target, long TargetAttachment, long TargetStructureRevision,
        long TargetSelectionRevision, long TargetAllowReorderingGeneration, TabViewDockLink Link);
    internal sealed record PageRemovalFocusReceipt(long Identity, bool TransitionInProgress, TabView Owner, UiRoot Root, long OwnerAttachment,
        long RootAttachment, long SelectionRevision, long StructureRevision, UiElement Page, long PageAttachment, Button Header,
        long HeaderAttachment, Button CloseButton, long CloseButtonAttachment, Control PriorFocus, long PriorFocusAttachment, long FocusRevision,
        long InputRevision, int InputOwner, long InteractionGeneration);
    internal sealed record HeaderSelectionRequest(long Identity, TabView Owner, Button Header, int Index,
        long SelectionRevision, long OwnerAttachment, long HeaderAttachment, ControlCoordinator Coordinator, UiRoot Root, long RootAttachment,
        TypeAheadAncestorStamp[] Ancestry,
        Control? PriorFocus, long PriorFocusAttachment, long KeyboardFocusRevision, bool KeyboardFocused,
        long InputRevision, int InputOwner, long InteractionGeneration, HeaderRevealIntent Intent, bool Ready);
    private TabHeaderRow? _headers;
    private UiElement? _headerStrip;
    private UiElement? _headerViewport;
    private UiElement? _headerSpacer;
    private UiElement? _transferCueAppearance;
    private Button? _previousHeader;
    private Button? _newTabButton;
    private Button? _nextHeader;
    private UiElement[]? _pages;
    private UiElement[]? _wrappers;
    private Button[]? _headersByPage;
    private Button[]? _closeButtonsByPage;
    private bool _showCloseButtons;
    private bool _showNewTabButton;
    private bool _allowReordering;
    private TabView? _linkedTransferPeer;
    private TabViewDockLink? _dockLink;
    private long _allowReorderingGeneration;
    private long _closeVisibilityGeneration;
    private Button? _rememberedFocusedHeader;
    private int _rememberedFocusedHeaderIndex = -1;
    private long _rememberedFocusedHeaderAttachment;
    private long _rememberedFocusedHeaderSelectionRevision;
    private HeaderSelectionRepairReceipt? _headerSelectionRepairReceipt;
    private long _nextPageRemovalFocusReceiptId;
    private HeaderStripCapture? _headerStripCapture;
    private HeaderGesture? _headerGesture;
    private ReorderPress? _reorderPress;
    private TabView? _transferTarget;
    private TabViewDockLink? _transferTargetLink;
    private ReorderPress? _transferTargetPress;
    private PageRemovalFocusReceipt? _pageRemovalFocusReceipt;
    private object? _pageRemovalFocusOperation;

    internal bool OwnsHeader(Button button) => !IsPageMutationInProgress && _headersByPage?.Contains(button) == true;
    internal override bool TryGetOwnedPartSelectorEnabled(UiElement part, out bool enabled)
    {
        if ((TryGetOwnedHeaderIndex(part, out TabView headerOwner, out _) && ReferenceEquals(headerOwner, this)) ||
            (part is Button closeButton && TryGetCloseButtonOwner(closeButton, out TabView closeOwner, out _) &&
                ReferenceEquals(closeOwner, this)))
        {
            enabled = IsEnabled;
            return true;
        }
        enabled = false;
        return false;
    }
    internal override bool OwnsInputPart(Control part) =>
        TryGetOwnedHeaderIndex(part, out TabView titleOwner, out _) && ReferenceEquals(titleOwner, this) ||
        part is Button closeButton && TryGetCloseButtonOwner(closeButton, out TabView closeOwner, out _) &&
            ReferenceEquals(closeOwner, this) ||
        part is Button stripButton && IsHeaderStripButton(stripButton);
    internal static bool TryGetHeaderGestureOwner(Button button, out TabView owner)
    {
        if (TryGetOwnedHeaderIndex(button, out owner, out _) || TryGetCloseButtonOwner(button, out owner, out _)) return true;
        owner = null!;
        return false;
    }
    internal override object? CaptureOwnedButtonInputPressAdmission(Button button, ControlCoordinator root,
        bool pointer, double? x, double? y, bool shift, bool control, bool alt, bool super) =>
        TryCaptureHeaderGesture(button, x, y, out HeaderGesture? gesture) ? gesture : null;
    internal override bool ShouldPreserveOwnedButtonPointerFocus(Button button, Control? currentFocus)
    {
        if (currentFocus is null) return false;
        if (!TryGetOwnedHeaderIndex(button, out TabView owner, out int index)) return false;
        if (!ReferenceEquals(owner, this)) return false;
        if (index != SelectedIndex) return false;

        return OwnsPage(currentFocus, index);
    }
    internal override bool IsOwnedButtonInputPressAdmissionCurrent(Button button, object admission,
        ControlCoordinator root, bool afterFocus) => admission is HeaderGesture gesture &&
        ReferenceEquals(gesture.Owner, this) && ReferenceEquals(gesture.Header, button) && IsCurrentHeaderGesture(gesture);
    internal override object? BeginOwnedButtonPress(Button button, long identity, OwnedButtonPressStart start)
    {
        if (start.Admission is not HeaderGesture gesture || start.Coordinator is not { } root ||
            !ReferenceEquals(gesture.Header, button) || !ReferenceEquals(gesture.Owner, this)) return null;
        bool current = IsCurrentHeaderGesture(gesture) && ReferenceEquals(_selectionCoordinator, root) &&
            root.IsTabViewInRoot(this) &&
            root.IsOwnedInputPressRetirementCurrent(button, identity, gesture.HeaderAttachment,
                start.Pointer ? ControlCoordinator.InputOwner.Mouse : ControlCoordinator.InputOwner.Space);
        if (current && CaptureHeaderGesture(gesture) && root.TryBindOwnedButtonInputPress(this, gesture, button, identity))
            return gesture;
        if (ReferenceEquals(_headerGesture, gesture))
        {
            RetireHeaderGesture(gesture);
        }
        return gesture;
    }
    internal override bool IsOwnedButtonPressCurrent(Button button, long identity, object receipt) =>
        receipt is HeaderGesture gesture && ReferenceEquals(gesture.Header, button) &&
        ReferenceEquals(_headerGesture, gesture) && IsCurrentHeaderGesture(gesture) &&
        _selectionCoordinator is { } root &&
        root.IsCurrentOwnedControlInput(this, gesture, button, gesture.HeaderAttachment) &&
        root.IsInRootForOwner(this);
    internal override void NotifyOwnedButtonPressStarted(Button button, long identity, object receipt)
    {
        if (receipt is not HeaderGesture gesture || !ReferenceEquals(_headerGesture, gesture) ||
            gesture.IsCloseButton || _selectionCoordinator is not { } root ||
            root.InputOwnerForOwner != (int)ControlCoordinator.InputOwner.Mouse ||
            !root.IsCurrentOwnedControlInput(this, gesture, button, gesture.HeaderAttachment) ||
            _reorderPress is not null || gesture.PressX is not double pressX || gesture.PressY is not double pressY ||
            !TryCreateReorderPress(root, button, pressX, pressY,
                out ReorderPress? press) || press is null) return;
        CaptureReorderPress(press);
    }
    internal override bool UpdateOwnedButtonPress(ControlCoordinator root, Button button, long identity,
        object receipt, double x, double y)
    {
        if (receipt is not HeaderGesture gesture || !ReferenceEquals(gesture.Owner, this) ||
            !ReferenceEquals(gesture.Header, button)) return false;
        if (!ReferenceEquals(_headerGesture, gesture) || !IsCurrentHeaderGesture(gesture)) return true;
        if (_reorderPress is not { } press || !ReferenceEquals(press.Header, button)) return false;
        root.EnsureCurrentForOwner();
        return root.IsCurrentOwnedControlInput(this, gesture, button, gesture.HeaderAttachment) &&
            HandleReorderPointerMoved(root, press, x, y);
    }
    internal override bool TryUpdateOwnedButtonInputPress(ControlCoordinator root, Button button, long identity,
        object receipt, bool pressed)
    {
        if (receipt is not HeaderGesture gesture || !ReferenceEquals(gesture.Owner, this) ||
            !ReferenceEquals(gesture.Header, button)) return false;
        if (!ReferenceEquals(_headerGesture, gesture)) return true;
        UpdateHeaderButtonPress(root, gesture, pressed);
        if (pressed && root.IsCurrentOwnedControlInput(this, gesture, button, gesture.HeaderAttachment))
            NotifyOwnedButtonPressStarted(button, identity, gesture);
        return true;
    }
    internal override bool TryCompleteOwnedButtonInputPress(ControlCoordinator root, Button button, long identity,
        object receipt, double? x, double? y)
    {
        if (receipt is not HeaderGesture gesture || !ReferenceEquals(gesture.Owner, this) ||
            !ReferenceEquals(gesture.Header, button)) return false;
        if (!ReferenceEquals(_headerGesture, gesture)) return true;
        if (!IsOwnedButtonPressCurrent(button, identity, gesture)) return true;
        if (root.InputOwnerForOwner == (int)ControlCoordinator.InputOwner.Mouse)
        {
            if (x is not double releaseX || y is not double releaseY) return true;
            if (!root.PrepareOwnedInputPressRelease(button, identity, releaseX, releaseY) ||
                !IsOwnedButtonPressCurrent(button, identity, gesture)) return true;
            if (_reorderPress is { } press && ReferenceEquals(press.Header, button))
                HandleReorderPointerReleased(root, press, releaseX, releaseY, root.ActiveInputDisableStampForOwner);
            else
                CompleteHeaderGestureRelease(root, gesture, activate: true, ControlCoordinator.InputOwner.Mouse,
                    releaseX, releaseY, root.ActiveInputDisableStampForOwner);
        }
        else if (root.InputOwnerForOwner == (int)ControlCoordinator.InputOwner.Space)
        {
            try { root.EnsureCurrentForOwner(); }
            catch (ObjectDisposedException) when (root.IsDisposedForOwner) { return true; }
            if (!IsOwnedButtonPressCurrent(button, identity, gesture)) return true;
            CompleteHeaderGestureRelease(root, gesture, activate: true, ControlCoordinator.InputOwner.Space,
                null, null, root.ActiveInputDisableStampForOwner);
        }
        return true;
    }
    internal override bool TryCancelOwnedButtonInputPress(ControlCoordinator root, Button button, long identity,
        object receipt, bool reconciliation)
    {
        if (receipt is not HeaderGesture gesture || !ReferenceEquals(gesture.Owner, this) ||
            !ReferenceEquals(gesture.Header, button)) return false;
        if (!ReferenceEquals(_headerGesture, gesture)) return false;
        return CancelHeaderGestureInput(root, gesture, reconciliation);
    }
    internal override void ClearOwnedButtonPress(Button button, long identity, object receipt)
    {
        if (receipt is not HeaderGesture gesture || !ReferenceEquals(gesture.Header, button) ||
            !ReferenceEquals(_headerGesture, gesture)) return;
        RetireHeaderGesture(gesture);
        if (_reorderPress is { } press && ReferenceEquals(press.Header, button))
        {
            RetireReorderPress(press);
            if (ReferenceEquals(_transferTargetPress, press))
                RetireTransferTarget(press, _transferTarget, _transferTargetLink);
        }
    }
    internal override bool HandleFocusedKey(ControlCoordinator root, Control focusedPart, EditorKey key, bool repeat,
        bool shift, bool control, bool alt, bool super, bool shortcut) =>
        focusedPart is Button button && TryGetHeaderGestureOwner(button, out TabView owner) && ReferenceEquals(owner, this) &&
        key is EditorKey.Left or EditorKey.Right &&
        HandleHeaderArrowKey(root, button, key == EditorKey.Right, repeat, shift, control, alt, super);

    internal TabView? GetTransferTargetForDrawing(Button button) =>
        _headerGesture is { } gesture && ReferenceEquals(gesture.Header, button) &&
        _reorderPress is { Dragged: true } press && ReferenceEquals(press.Header, button) &&
        ReferenceEquals(_transferTargetPress, press) ? _transferTarget : null;
    internal override bool TryGetOwnedPartInputEnabled(Control part, ControlCoordinator root, out bool enabled)
    {
        enabled = false;
        if (!OwnsInputPart(part)) return false;
        if (part is Button stripButton && IsHeaderStripButton(stripButton))
            enabled = stripButton.IsEnabled && stripButton.IsAttached &&
                stripButton.OwnerThreadId == root.OwnerThreadId &&
                !IsDisposed && OwnerThreadId == root.OwnerThreadId && !HasDetachingNodeInSubtree() && IsEnabled &&
                root.IsInRootForOwner(this) && root.ContainsCurrentElement(this) && OwnsHeaderStripButton(stripButton);
        else
            enabled = part.IsEnabled && IsEnabled && root.IsTabViewInRoot(this) &&
                !IsNodeInHiddenPage(root, this);
        return true;
    }
    internal long CloseVisibilityGeneration => _closeVisibilityGeneration;
    internal long AllowReorderingGeneration => _allowReorderingGeneration;
    internal bool TryGetClosePageIndex(Button button, out int index)
    {
        index = _closeButtonsByPage is null ? -1 : Array.FindIndex(_closeButtonsByPage, candidate => ReferenceEquals(candidate, button));
        return !_pageMutation && _showCloseButtons && index >= 0;
    }
    internal bool HasVisibleCloseButtonForPage(int pageIndex)
    {
        if (_pageMutation || _closeButtonsByPage is not { } closeButtons ||
            (uint)pageIndex >= (uint)closeButtons.Length) return false;
        Button button = closeButtons[pageIndex];
        return TryGetCloseButtonOwner(button, out TabView owner, out int closeIndex) &&
            ReferenceEquals(owner, this) && closeIndex == pageIndex &&
            button.TryGetEffectiveStyle(LayoutProperties.Display, out EffectiveStyle<LayoutDisplay> display) &&
            display.Value != LayoutDisplay.None &&
            (!button.TryGetEffectiveStyle(StyleProperties.Visibility, out EffectiveStyle<VisibilityMode> visibility) ||
             visibility.Value != VisibilityMode.Hidden);
    }
    internal static bool TryGetCloseButtonOwner(Button button, out TabView owner, out int index)
    {
        if (!button.IsDisposed && button.Parent is UiElement { IsDisposed: false } row &&
            row.Parent is UiElement { IsDisposed: false } viewport && viewport.Parent is UiElement { IsDisposed: false } strip &&
            strip.Parent is TabView { IsDisposed: false } tabs && ReferenceEquals(row, tabs._headers) &&
            tabs.TryGetHeaderViewport(viewport, out _) && tabs.TryGetClosePageIndex(button, out index) &&
            ReferenceEquals(button, tabs._closeButtonsByPage![index]))
        { owner = tabs; return true; }
        owner = null!; index = -1; return false;
    }
    internal override void CollectDisableDependencies(UiElement dependent,
        DisableRevisionDependencyContext context, Action<UiElement> add)
    {
        if (TryGetOwnedHeaderIndex(dependent, out TabView headerOwner, out _) && ReferenceEquals(headerOwner, this))
            add(this);
        else if (context == DisableRevisionDependencyContext.Direct && dependent is Button closeButton &&
            TryGetCloseButtonOwner(closeButton, out TabView closeOwner, out _) && ReferenceEquals(closeOwner, this))
            add(this);
    }
    internal static bool TryGetOwnedPageWrapper(UiElement element, out TabView owner)
    {
        if (!element.IsDisposed && element.Parent is TabView tabs && !tabs.IsDisposed &&
            tabs._loadingPhase == LoadingPhase.Ready && !tabs.IsPageMutationInProgress &&
            tabs._wrappers is { } wrappers && tabs._pages is { } pages && wrappers.Length == pages.Length)
        {
            int index = Array.FindIndex(wrappers, wrapper => ReferenceEquals(wrapper, element));
            if (index >= 0 && ReferenceEquals(element.Parent, tabs) && element.InternalChildren.Count == 1 &&
                ReferenceEquals(element.InternalChildren[0], pages[index]) && ReferenceEquals(pages[index].Parent, element) &&
                !pages[index].IsDisposed)
            { owner = tabs; return true; }
        }
        owner = null!;
        return false;
    }
    internal bool TryGetHeaderViewport(UiElement element, out UiElement viewport)
    {
        if (!IsPageMutationInProgress && !IsDisposed && _headerViewport is { IsDisposed: false } candidate && ReferenceEquals(element, candidate) &&
            _headerStrip is { IsDisposed: false } && _headers is { IsDisposed: false } &&
            ReferenceEquals(candidate.Parent, _headerStrip) && ReferenceEquals(_headerStrip?.Parent, this) &&
            ReferenceEquals(_headers?.Parent, candidate))
        { viewport = candidate; return true; }
        viewport = null!;
        return false;
    }
    internal bool TryGetOwnedHeaderLayoutParts(UiElement candidate, out UiElement strip, out UiElement viewport,
        out UiElement row, out Button previous, out Button newTab, out Button next)
    {
        strip = viewport = row = null!;
        previous = newTab = next = null!;
        if (IsPageMutationInProgress || IsDisposed || _headerStrip is not { IsDisposed: false } ownedStrip ||
            _headerViewport is not { IsDisposed: false } ownedViewport || _headers is not { IsDisposed: false } ownedRow ||
            _previousHeader is not { IsDisposed: false } ownedPrevious || _newTabButton is not { IsDisposed: false } ownedNewTab ||
            _nextHeader is not { IsDisposed: false } ownedNext ||
            !ReferenceEquals(candidate, ownedStrip) && !ReferenceEquals(candidate, ownedViewport) ||
            !ReferenceEquals(ownedStrip.Parent, this) || !ReferenceEquals(ownedViewport.Parent, ownedStrip) ||
            !ReferenceEquals(ownedRow.Parent, ownedViewport) || !ReferenceEquals(ownedPrevious.Parent, ownedStrip) ||
            !ReferenceEquals(ownedNewTab.Parent, ownedStrip) || _headerSpacer is not { IsDisposed: false } ownedSpacer ||
            !ReferenceEquals(ownedSpacer.Parent, ownedStrip) || !ReferenceEquals(ownedNext.Parent, ownedStrip) ||
            _transferCueAppearance is not { IsDisposed: false } ownedCue || !ReferenceEquals(ownedCue.Parent, ownedStrip) ||
            ownedStrip.InternalChildren.Count != 6 ||
            !ReferenceEquals(ownedStrip.InternalChildren[0], ownedPrevious) ||
            !ReferenceEquals(ownedStrip.InternalChildren[1], ownedViewport) ||
            !ReferenceEquals(ownedStrip.InternalChildren[2], ownedNewTab) ||
            !ReferenceEquals(ownedStrip.InternalChildren[3], ownedSpacer) ||
            !ReferenceEquals(ownedStrip.InternalChildren[4], ownedNext) ||
            !ReferenceEquals(ownedStrip.InternalChildren[5], ownedCue) ||
            !ownedViewport.InternalChildren.SequenceEqual([ownedRow], ReferenceEqualityComparer.Instance) ||
            _headersByPage is null || _closeButtonsByPage is null || _wrappers is null || _pages is null ||
            _headersByPage.Length != _wrappers.Length || _closeButtonsByPage.Length != _pages.Length || _wrappers.Length != _pages.Length ||
            !ownedRow.InternalChildren.SequenceEqual(ComposeHeaderChildren(_headersByPage, _closeButtonsByPage), ReferenceEqualityComparer.Instance) ||
            _headersByPage.Any(header => header.IsDisposed || !ReferenceEquals(header.Parent, ownedRow)) ||
            _closeButtonsByPage.Any(button => button.IsDisposed || !ReferenceEquals(button.Parent, ownedRow)) ||
            _wrappers.Where((wrapper, index) => wrapper.IsDisposed || !ReferenceEquals(wrapper.Parent, this) ||
                wrapper.InternalChildren.Count != 1 || !ReferenceEquals(wrapper.InternalChildren[0], _pages[index]) ||
                !ReferenceEquals(_pages[index].Parent, wrapper)).Any())
            return false;
        strip = ownedStrip; viewport = ownedViewport; row = ownedRow;
        previous = ownedPrevious; newTab = ownedNewTab; next = ownedNext;
        return true;
    }
    internal static bool TryGetOwnedHeaderLayoutParts(UiElement candidate, out TabView owner, out UiElement strip,
        out UiElement viewport, out UiElement row, out Button previous, out Button newTab, out Button next)
    {
        if (candidate.Parent is UiElement parent && parent.Parent is TabView nested &&
            nested.TryGetOwnedHeaderLayoutParts(candidate, out strip, out viewport, out row, out previous, out newTab, out next))
        { owner = nested; return true; }
        if (candidate.Parent is TabView direct &&
            direct.TryGetOwnedHeaderLayoutParts(candidate, out strip, out viewport, out row, out previous, out newTab, out next))
        { owner = direct; return true; }
        owner = null!; strip = viewport = row = null!; previous = newTab = next = null!;
        return false;
    }

    internal bool IsHeaderGroupEmpty => PageCount == 0;

    // A first reveal can fit before reconciliation adds the overflow arrows and narrows the viewport.
    private bool HasNewlyDisplayedOverflowArrow(BlockLayoutResult previous, BlockLayoutResult candidate)
    {
        return IsNewlyDisplayed(_previousHeader) || IsNewlyDisplayed(_nextHeader);

        bool IsNewlyDisplayed(Button? arrow) => arrow is not null && OwnsHeaderStripButton(arrow) &&
            candidate.TryGetDisplayBounds(arrow, out LayoutBox candidateBox) &&
            HasPositiveFiniteBounds(candidateBox.BorderBox) && !previous.TryGetDisplayBounds(arrow, out _);
    }

    private bool TryGetHeaderViewportShrinkReveal(BlockLayoutResult? previous, BlockLayoutResult candidate,
        Control? focusedControl, out HeaderRevealOffset? reveal)
    {
        reveal = null;
        if (previous is null || IsDisposed || PendingHeaderReveal is not null ||
            HeaderViewport is not { } viewport || viewport.HasScrollOffsetXCandidate ||
            !TryGetHeaderViewport(viewport, out _) || !TryGetSelectedHeaderParts(out UiElement? page,
                out Button? header, out Button? closeButton) || page is null || header is null ||
            !ReferenceEquals(CommittedSelectedPage, page) ||
            focusedControl is Button focusedHeader && (OwnsHeader(focusedHeader) || TryGetClosePageIndex(focusedHeader, out _)) ||
            !previous.TryGetScrollState(viewport, out var before) || before.ModeX != OverflowMode.Auto ||
            before.Width <= 0 ||
            ((before.ExtentX > before.Width + 0.001 || before.OffsetX != 0) &&
                !HasNewlyDisplayedOverflowArrow(previous, candidate)) ||
            !candidate.TryGetScrollState(viewport, out var after) || after.ModeX != OverflowMode.Auto ||
            after.Width <= 0 || after.Width >= before.Width || after.ExtentX <= after.Width + 0.001 ||
            !candidate.TryGetDisplayBounds(viewport, out LayoutBox viewportBox) ||
            !candidate.TryGetClip(viewport, out LogicalBounds viewportClip) ||
            !candidate.TryGetDisplayBounds(header, out LayoutBox titleBox)) return false;

        LogicalBounds view = IntersectTabBounds(viewportBox.ContentBox, viewportClip);
        if (!HasPositiveFiniteBounds(view) || !HasPositiveFiniteBounds(titleBox.BorderBox)) return false;

        LogicalBounds title = titleBox.BorderBox;
        LogicalBounds target = title;
        bool revealTitleLeadingEdge = title.Width > view.Width;
        if (closeButton is not null && candidate.TryGetDisplayBounds(closeButton, out LayoutBox closeBox) &&
            HasPositiveFiniteBounds(closeBox.BorderBox))
        {
            LogicalBounds close = closeBox.BorderBox;
            LogicalBounds pair = new(Math.Min(title.X, close.X), Math.Min(title.Y, close.Y),
                Math.Max(title.Right, close.Right) - Math.Min(title.X, close.X),
                Math.Max(title.Bottom, close.Bottom) - Math.Min(title.Y, close.Y));
            if (pair.Width <= view.Width)
            {
                target = pair;
                revealTitleLeadingEdge = false;
            }
        }
        double delta = revealTitleLeadingEdge ? title.X - view.X :
            target.X < view.X ? target.X - view.X : target.Right > view.Right ? target.Right - view.Right : 0;
        if (!double.IsFinite(delta) || delta == 0) return false;
        double desiredOffset = Math.Clamp(after.OffsetX + delta, 0, after.ExtentX - after.Width);
        if (desiredOffset == after.OffsetX) return false;
        reveal = new(this, viewport, AttachmentVersion, viewport.AttachmentVersion, page, header,
            header.AttachmentVersion, closeButton, closeButton?.AttachmentVersion ?? 0, SelectedIndex,
            SelectionRevision, SelectionRequestIdentity, desiredOffset);
        return true;
    }

    private bool IsCurrentHeaderViewportShrinkReveal(HeaderRevealOffset reveal) =>
        ReferenceEquals(reveal.Owner, this) && !IsDisposed && !IsPageMutationInProgress &&
        AttachmentVersion == reveal.OwnerAttachment && SelectedIndex == reveal.SelectedIndex &&
        SelectionRevision == reveal.SelectionRevision && SelectionRequestIdentity == reveal.SelectionRequestIdentity &&
        PendingHeaderReveal is null && ReferenceEquals(HeaderViewport, reveal.Viewport) &&
        !reveal.Viewport.IsDisposed && reveal.Viewport.AttachmentVersion == reveal.ViewportAttachment &&
        TryGetHeaderViewport(reveal.Viewport, out _) && ReferenceEquals(CommittedSelectedPage, reveal.Page) &&
        TryGetSelectedHeaderParts(out UiElement? page, out Button? header, out Button? closeButton) &&
        ReferenceEquals(page, reveal.Page) && ReferenceEquals(header, reveal.Header) &&
        !reveal.Header.IsDisposed && reveal.Header.AttachmentVersion == reveal.HeaderAttachment &&
        (reveal.CloseButton is null ? closeButton is null : ReferenceEquals(closeButton, reveal.CloseButton) &&
            !reveal.CloseButton.IsDisposed && reveal.CloseButton.AttachmentVersion == reveal.CloseButtonAttachment);

    internal override object? PrepareLayoutCandidateAdjustment(BlockLayoutResult? previous, BlockLayoutResult candidate,
        Control? focusedControl, UiElement? physicalOwner, object? physicalToken)
    {
        if (physicalOwner is TabView inputTab &&
            (physicalToken is HeaderStripCapture strip && ReferenceEquals(strip.Owner, inputTab) ||
             physicalToken is HeaderGesture gesture && ReferenceEquals(gesture.Owner, inputTab))) return null;

        if (HeaderViewport is not { } viewport ||
            !TryGetHeaderViewportShrinkReveal(previous, candidate, focusedControl,
                out HeaderRevealOffset? reveal) || reveal is null || !IsCurrentHeaderViewportShrinkReveal(reveal)) return null;
        viewport.SetPendingHorizontalScrollOffset(reveal.DesiredOffset, reveal);
        return reveal;
    }

    internal override void ClearLayoutCandidateAdjustment(object token)
    {
        if (token is HeaderRevealOffset reveal && ReferenceEquals(reveal.Owner, this))
            reveal.Viewport.ClearPendingHorizontalScrollOffset(reveal);
    }

    private static LogicalBounds IntersectTabBounds(LogicalBounds first, LogicalBounds second)
    {
        double left = Math.Max(first.X, second.X), top = Math.Max(first.Y, second.Y);
        double right = Math.Min(first.Right, second.Right), bottom = Math.Min(first.Bottom, second.Bottom);
        return new(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
    }

    private static bool HasPositiveFiniteBounds(LogicalBounds bounds) => double.IsFinite(bounds.X) && double.IsFinite(bounds.Y) &&
        double.IsFinite(bounds.Width) && double.IsFinite(bounds.Height) && bounds.Width > 0 && bounds.Height > 0;

    internal bool IsHeaderStripButton(Button button) =>
        ReferenceEquals(button, _previousHeader) || ReferenceEquals(button, _nextHeader);
    internal override UiElement? ResolvePublicHitOwner(Control hit)
    {
        if (hit is not Button button) return null;
        if ((TryGetOwnedHeaderIndex(button, out TabView headerOwner, out _) && ReferenceEquals(headerOwner, this)) ||
            (TryGetCloseButtonOwner(button, out TabView closeOwner, out _) && ReferenceEquals(closeOwner, this)) ||
            OwnsHeaderStripButton(button)) return this;
        return null;
    }
    internal bool OwnsHeaderStripButton(Button button) => !IsPageMutationInProgress && !IsDisposed && !button.IsDisposed && IsHeaderStripButton(button) &&
        _headerStrip is { IsDisposed: false } strip && _headerViewport is { IsDisposed: false } viewport &&
        _headers is { IsDisposed: false } headers && ReferenceEquals(button.Parent, strip) &&
        ReferenceEquals(strip.Parent, this) && ReferenceEquals(headers.Parent, viewport) && ReferenceEquals(viewport.Parent, strip);
    internal bool TryGetHeaderStripScrollWidth(Button button, BlockLayoutResult layout,
        out bool forward, out double width)
    {
        forward = ReferenceEquals(button, _nextHeader);
        width = 0;
        if (!forward && !ReferenceEquals(button, _previousHeader) || !OwnsHeaderStripButton(button) ||
            _headerViewport is not { } viewport || !TryGetHeaderViewport(viewport, out _) ||
            !layout.TryGetScrollState(viewport, out var scroll) || scroll.ModeX != OverflowMode.Auto ||
            !layout.TryGetDisplayBounds(viewport, out LayoutBox box) || !layout.TryGetClip(viewport, out LogicalBounds viewportClip) ||
            !layout.TryGetDisplayBounds(button, out LayoutBox buttonBox) || !layout.TryGetClip(button, out LogicalBounds buttonClip) ||
            !double.IsFinite(box.ContentBox.X) || !double.IsFinite(box.ContentBox.Y) ||
            !double.IsFinite(box.ContentBox.Width) || box.ContentBox.Width <= 0 ||
            !double.IsFinite(box.ContentBox.Height) || box.ContentBox.Height <= 0 ||
            !double.IsFinite(box.ContentBox.Right) || !double.IsFinite(box.ContentBox.Bottom) ||
            !double.IsFinite(viewportClip.X) || !double.IsFinite(viewportClip.Y) ||
            !double.IsFinite(viewportClip.Width) || viewportClip.Width <= 0 ||
            !double.IsFinite(viewportClip.Height) || viewportClip.Height <= 0 ||
            !double.IsFinite(viewportClip.Right) || !double.IsFinite(viewportClip.Bottom) ||
            !double.IsFinite(buttonBox.BorderBox.X) || !double.IsFinite(buttonBox.BorderBox.Y) ||
            !double.IsFinite(buttonBox.BorderBox.Width) || buttonBox.BorderBox.Width <= 0 ||
            !double.IsFinite(buttonBox.BorderBox.Height) || buttonBox.BorderBox.Height <= 0 ||
            !double.IsFinite(buttonBox.BorderBox.Right) || !double.IsFinite(buttonBox.BorderBox.Bottom) ||
            !double.IsFinite(buttonClip.X) || !double.IsFinite(buttonClip.Y) ||
            !double.IsFinite(buttonClip.Width) || buttonClip.Width <= 0 ||
            !double.IsFinite(buttonClip.Height) || buttonClip.Height <= 0 ||
            !double.IsFinite(buttonClip.Right) || !double.IsFinite(buttonClip.Bottom) ||
            !double.IsFinite(scroll.Width) || scroll.Width <= 0 || !double.IsFinite(scroll.ExtentX) || scroll.ExtentX < 0 ||
            !double.IsFinite(scroll.OffsetX) || !double.IsFinite(scroll.ExtentY) || !double.IsFinite(scroll.Height) ||
            !double.IsFinite(scroll.OffsetY)) return false;
        double maximum = Math.Max(0, scroll.ExtentX - scroll.Width);
        if (scroll.OffsetX < 0 || scroll.OffsetX > maximum ||
            IntersectTabBounds(box.ContentBox, viewportClip).Width <= 0 || IntersectTabBounds(box.ContentBox, viewportClip).Height <= 0 ||
            IntersectTabBounds(buttonBox.BorderBox, buttonClip).Width <= 0 || IntersectTabBounds(buttonBox.BorderBox, buttonClip).Height <= 0) return false;
        if (forward ? scroll.OffsetX >= maximum : scroll.OffsetX <= 0) return false;
        width = box.ContentBox.Width;
        return true;
    }
    internal static bool TryGetOwnedOverflowButton(Button button, out TabView owner)
    {
        if (!button.IsDisposed && button.Parent is UiElement strip && strip.Parent is TabView tabs && !tabs.IsDisposed && !tabs.IsPageMutationInProgress &&
            ReferenceEquals(tabs._headerStrip, strip) &&
            (ReferenceEquals(button, tabs._previousHeader) || ReferenceEquals(button, tabs._newTabButton) || ReferenceEquals(button, tabs._nextHeader)) &&
            !strip.IsDisposed && ReferenceEquals(strip.Parent, tabs))
        { owner = tabs; return true; }
        owner = null!; return false;
    }
    internal override bool AddFrameworkStyleContribution(UiElement element, StyleResolver.FrameworkStyleContribution contribution)
    {
        if (ReferenceEquals(element, this)) contribution.DiscoverLayoutProperties();
        bool contributed = false;
        if (ReferenceEquals(element, _headerStrip) || ReferenceEquals(element, _headerViewport))
        {
            contribution.DiscoverLayoutProperties();
            contribution.Add(FrameworkStyleDefaults.TabZeroMarginLeft);
            contribution.Add(FrameworkStyleDefaults.TabZeroMarginRight);
            contribution.Add(FrameworkStyleDefaults.TabZeroMarginTop);
            contribution.Add(FrameworkStyleDefaults.TabZeroMarginBottom);
            contribution.Add(FrameworkStyleDefaults.TabZeroPaddingLeft);
            contribution.Add(FrameworkStyleDefaults.TabZeroPaddingRight);
            contribution.Add(FrameworkStyleDefaults.TabZeroPaddingTop);
            contribution.Add(FrameworkStyleDefaults.TabZeroPaddingBottom);
            contribution.Add(FrameworkStyleDefaults.TabZeroBorderLeft);
            contribution.Add(FrameworkStyleDefaults.TabZeroBorderRight);
            contribution.Add(FrameworkStyleDefaults.TabZeroBorderTop);
            contribution.Add(FrameworkStyleDefaults.TabZeroBorderBottom);
            contributed = true;
        }
        if (element is Button button && TryGetCloseButtonOwner(button, out TabView artworkCloseOwner, out _) && ReferenceEquals(artworkCloseOwner, this))
        {
            contribution.Discover(StyleProperties.ButtonArtworkImage);
            contribution.Add(FrameworkStyleDefaults.TabCloseButtonArtwork);
            contribution.Add(FrameworkStyleDefaults.TabArtworkSlotWidth);
            contribution.Add(FrameworkStyleDefaults.TabArtworkSlotHeight);
            contributed = true;
        }
        else if (element is Button overflow && TryGetOwnedOverflowButton(overflow, out TabView artworkOverflowOwner) && ReferenceEquals(artworkOverflowOwner, this))
        {
            contribution.Discover(StyleProperties.ButtonArtworkImage);
            contribution.Add(overflow == _previousHeader ? FrameworkStyleDefaults.TabPreviousButtonArtwork :
                overflow == _nextHeader ? FrameworkStyleDefaults.TabNextButtonArtwork : FrameworkStyleDefaults.TabNewButtonArtwork);
            contribution.Add(FrameworkStyleDefaults.TabArtworkSlotWidth);
            contribution.Add(FrameworkStyleDefaults.TabArtworkSlotHeight);
            contribution.Add(FrameworkStyleDefaults.TabOverflowMarginLeft);
            contribution.Add(FrameworkStyleDefaults.TabOverflowMarginRight);
            contribution.Add(FrameworkStyleDefaults.TabOverflowMarginTop);
            contribution.Add(FrameworkStyleDefaults.TabOverflowMarginBottom);
            contributed = true;
        }
        if (TryGetOwnedPageWrapper(element, out TabView pageWrapperOwner) && ReferenceEquals(pageWrapperOwner, this))
        {
            contribution.DiscoverLayoutProperties();
            contribution.Discover(StyleProperties.BorderRadius);
            contribution.Add(FrameworkStyleDefaults.TabPageWrapperBorderTopWidth);
            contribution.Add(FrameworkStyleDefaults.TabPageWrapperBorderRightWidth);
            contribution.Add(FrameworkStyleDefaults.TabPageWrapperBorderBottomWidth);
            contribution.Add(FrameworkStyleDefaults.TabPageWrapperBorderLeftWidth);
            contribution.Add(FrameworkStyleDefaults.TabPageWrapperBorderTopStyle);
            contribution.Add(FrameworkStyleDefaults.TabPageWrapperBorderRightStyle);
            contribution.Add(FrameworkStyleDefaults.TabPageWrapperBorderBottomStyle);
            contribution.Add(FrameworkStyleDefaults.TabPageWrapperBorderLeftStyle);
            contribution.Add(FrameworkStyleDefaults.TabPageWrapperBorderTopColor);
            contribution.Add(FrameworkStyleDefaults.TabPageWrapperBorderRightColor);
            contribution.Add(FrameworkStyleDefaults.TabPageWrapperBorderBottomColor);
            contribution.Add(FrameworkStyleDefaults.TabPageWrapperBorderLeftColor);
            contribution.Add(FrameworkStyleDefaults.TabChromeBorderRadius);
            contributed = true;
        }
        if (TryGetFrameworkStateDefaults(element, out FrameworkStateDefaults defaults))
        {
            contribution.AddState(defaults);
            contributed = true;
        }

        if (ReferenceEquals(element, this))
        {
            contribution.Add(FrameworkStyleDefaults.TabViewRootDisplay);
            contribution.Add(FrameworkStyleDefaults.TabViewRootDirection);
            contributed = true;
        }

        if (_headerStrip is { IsDisposed: false } candidateStrip &&
            TryGetOwnedHeaderLayoutParts(candidateStrip, out UiElement ownedStrip, out UiElement viewport,
                out UiElement row, out _, out _, out _) &&
            (ReferenceEquals(element, ownedStrip) || ReferenceEquals(element, viewport) || ReferenceEquals(element, row) ||
                ReferenceEquals(element, _headerSpacer)))
        {
            contribution.DiscoverLayoutProperties();
            if (ReferenceEquals(element, ownedStrip))
            {
                contribution.Add(FrameworkStyleDefaults.TabHeaderStripDisplay);
                contribution.Add(FrameworkStyleDefaults.TabHeaderStripDirection);
                contribution.Add(FrameworkStyleDefaults.TabHeaderStripFlexShrink);
            }
            else if (ReferenceEquals(element, viewport))
            {
                contribution.Add(FrameworkStyleDefaults.TabHeaderViewportDisplay);
                contribution.Add(FrameworkStyleDefaults.TabHeaderViewportDirection);
                contribution.Add(FrameworkStyleDefaults.TabHeaderViewportMinWidth);
                contribution.Add(FrameworkStyleDefaults.TabHeaderViewportOverflowX);
                contribution.Add(FrameworkStyleDefaults.TabHeaderViewportOverflowY);
            }
            else if (ReferenceEquals(element, row))
            {
                contribution.Add(FrameworkStyleDefaults.TabHeaderRowDisplay);
                contribution.Add(FrameworkStyleDefaults.TabHeaderRowDirection);
                contribution.Add(FrameworkStyleDefaults.TabHeaderRowFlexShrink);
            }
            else
            {
                contribution.Add(FrameworkStyleDefaults.TabHeaderSpacerDisplay);
                contribution.Add(FrameworkStyleDefaults.TabHeaderSpacerFlexGrow);
                contribution.Add(FrameworkStyleDefaults.TabHeaderSpacerFlexBasis);
                contribution.Add(FrameworkStyleDefaults.TabHeaderSpacerMinWidth);
            }
            contributed = true;
        }

        if (element is Button overflowButton && TryGetOwnedOverflowButton(overflowButton, out TabView overflowOwner) &&
            ReferenceEquals(overflowOwner, this))
        {
            contribution.DiscoverLayoutProperties();
            contribution.Add(FrameworkStyleDefaults.TabOverflowButtonFlexShrink);
            contribution.Add(FrameworkStyleDefaults.TabOverflowButtonBoxSizing);
            contributed = true;
        }
        else if (element is Button &&
            (TryGetOwnedHeaderIndex(element, out TabView headerOwner, out _) && ReferenceEquals(headerOwner, this) ||
             element is Button closeButton && TryGetCloseButtonOwner(closeButton, out TabView closeOwner, out _) && ReferenceEquals(closeOwner, this)))
        {
            contribution.DiscoverLayoutProperties();
            contribution.Discover(StyleProperties.BorderRadius);
            contribution.Add(FrameworkStyleDefaults.TabHeaderItemFlexShrink);
            contribution.Add(FrameworkStyleDefaults.TabChromeBorderRadius);
            contributed = true;
        }

        return contributed;
    }

    internal bool TryGetFrameworkStateDefaults(UiElement element, out FrameworkStateDefaults defaults)
    {
        if (TryGetOwnedPageWrapper(element, out TabView wrapperOwner) && ReferenceEquals(wrapperOwner, this))
            defaults = new FrameworkStateDefaults(FrameworkStyleDefaults.TabPageWrapperFlexGrow,
                FrameworkStyleDefaults.TabPageWrapperFlexBasis, FrameworkStyleDefaults.TabPageWrapperMinHeight);
        else if (element is Button && TryGetOwnedHeaderIndex(element, out TabView tabs, out int index) && ReferenceEquals(tabs, this))
        {
            bool selected = tabs.SelectedIndex == index;
            bool enabled = tabs.IsEnabled && element.IsEnabled;
            defaults = new FrameworkStateDefaults(
                !enabled ? FrameworkStyleDefaults.TreeDisabledForeground : selected
                    ? FrameworkStyleDefaults.TabSelectedForeground : FrameworkStyleDefaults.TabHeaderForeground,
                !enabled ? FrameworkStyleDefaults.TreeDisabledBackground : selected
                    ? FrameworkStyleDefaults.TabSelectedBackground : FrameworkStyleDefaults.TabHeaderBackground);
        }
        else if (element is Button closeButton && TryGetCloseButtonOwner(closeButton, out TabView closeOwner, out _) && ReferenceEquals(closeOwner, this))
            defaults = new FrameworkStateDefaults(
                closeButton.IsPressed ? FrameworkStyleDefaults.ButtonPressedBackground : FrameworkStyleDefaults.ButtonNormalBackground,
                FrameworkStyleDefaults.TabCloseButtonWidth, FrameworkStyleDefaults.TabCloseButtonHeight);
        else if (element is Button overflowButton && TryGetOwnedOverflowButton(overflowButton, out TabView overflowOwner) && ReferenceEquals(overflowOwner, this))
            defaults = new FrameworkStateDefaults(FrameworkStyleDefaults.TabOverflowButtonWidth,
                FrameworkStyleDefaults.TabOverflowButtonBasis);
        else if (!element.IsDisposed && element.HasClass("gubb-tab-transfer-cue") &&
            element.Parent is UiElement cueStrip && cueStrip.Parent is TabView cueOwner && ReferenceEquals(cueOwner, this) &&
            !cueOwner.IsDisposed && ReferenceEquals(cueOwner._headerStrip, cueStrip) &&
            ReferenceEquals(cueOwner._transferCueAppearance, element))
            defaults = new FrameworkStateDefaults(FrameworkStyleDefaults.TabTransferCueBorderBottomWidth,
                FrameworkStyleDefaults.TabTransferCueBorderBottomStyle, FrameworkStyleDefaults.TabTransferCueBorderBottomColor);
        else
        {
            defaults = default;
            return false;
        }
        return true;
    }
    internal UiElement? HeaderViewport => _headerViewport;
    internal UiElement? HeaderStrip => _headerStrip;
    internal TabViewDockLink? DockLink => _dockLink;
    private int _selectedIndex;
    private UiElement? _committedSelectedPage;
    private long _selectionRevision;
    private long _structureRevision;
    private LoadingPhase _loadingPhase;
    private string[]? _stagedTitles;
    private double? _stagedSelectedIndex;
    private bool? _stagedShowCloseButtons;
    private bool? _stagedAllowReordering;
    private bool _titlesStaged;
    private bool _selectedIndexStaged;
    private HeaderSelectionRequest? _pendingHeaderReveal;
    private long _selectionRequestIdentity;
    private ControlCoordinator? _selectionCoordinator;
    private UiRoot? _selectionRoot;
    private long _selectionCoordinatorAttachment;
    private EventHandler<TabViewSelectionChangedEventArgs>? _selectionChanged;

    private enum LoadingPhase { Ready, Pending, Initialising }

    /// <summary>Creates a tab view from unattached pages and their titles.</summary>
    /// <param name="pages">The initial title/page pairs. Titles must be non-blank and each live page must be unattached and appear once.</param>
    /// <exception cref="ArgumentNullException"><paramref name="pages"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">A title is blank, or a page is null, repeated, disposed, a root, or already attached.</exception>
    public TabView(IEnumerable<(string Title, UiElement Page)> pages)
    {
        var items = ValidatePages(pages);
        _loadingPhase = LoadingPhase.Initialising;
        Build(items.Select(item => item.Title).ToArray(), items.Select(item => item.Page).ToArray(), items.Length == 0 ? -1 : 0,
            failedConstruction: true);
        _loadingPhase = LoadingPhase.Ready;
    }

    private TabView(bool pending) => _loadingPhase = pending ? LoadingPhase.Pending : LoadingPhase.Ready;

    /// <summary>Creates a tab view subclass for a compiled control factory.</summary>
    /// <param name="construction">The construction data passed by the compiled control factory.</param>
    /// <remarks>The loader stages page metadata and attaches the declared pages after construction. Use the public constructor for a tab view created directly by application code.</remarks>
    protected TabView(Gubb.Compilation.CompiledControlConstruction construction)
        : this(pending: true) { }

    internal static TabView CreateForCompiledLoading() => new(pending: true);

    internal void SetCompiledPageTitles(string json)
    {
        VerifyPending();
        if (_titlesStaged) throw new InvalidOperationException("TabView page titles were already staged.");
        _stagedTitles = ParseCompiledPageTitles(json);
        _titlesStaged = true;
    }

    internal void SetCompiledSelectedIndex(double value)
    {
        VerifyPending();
        if (_selectedIndexStaged) throw new InvalidOperationException("TabView selected index was already staged.");
        if (!double.IsFinite(value) || value < 0 || value > int.MaxValue || Math.Truncate(value) != value)
            throw new InvalidDataException("A TabView selected index must be a non-negative Int32.");
        _stagedSelectedIndex = value;
        _selectedIndexStaged = true;
    }

    internal void SetCompiledShowCloseButtons(bool value)
    {
        VerifyPending();
        if (_stagedShowCloseButtons.HasValue) throw new InvalidOperationException("TabView close button visibility was already staged.");
        _stagedShowCloseButtons = value;
    }

    internal void SetCompiledAllowReordering(bool value)
    {
        VerifyPending();
        if (_stagedAllowReordering.HasValue) throw new InvalidOperationException("TabView drag reordering was already staged.");
        _stagedAllowReordering = value;
    }

    internal bool IsPendingCompiledLoad => _loadingPhase == LoadingPhase.Pending;

    internal bool StagedMetadataMatches(string json, double? selectedIndex, bool? showCloseButtons, bool? allowReordering)
    {
        if (!IsPendingCompiledLoad || !_titlesStaged || _stagedTitles is null ||
            !_stagedTitles.SequenceEqual(ParseCompiledPageTitles(json), StringComparer.Ordinal)) return false;
        return _selectedIndexStaged == selectedIndex.HasValue && _stagedSelectedIndex == selectedIndex &&
            _stagedShowCloseButtons == showCloseButtons && _stagedAllowReordering == allowReordering;
    }

    internal void InitializeFromCompiled(IReadOnlyList<UiElement> pages)
    {
        VerifyPending();
        _loadingPhase = LoadingPhase.Initialising;
        var titles = _stagedTitles ?? throw new InvalidOperationException("TabView page titles were not staged.");
        if (pages.Count != titles.Length) throw new InvalidDataException("TabView page title and child counts differ.");
        var validated = ValidatePages(pages.Select((page, index) => (titles[index], page)));
        if (validated.Length == 0 && _selectedIndexStaged)
            throw new InvalidDataException("An empty TabView cannot have an authored selected index.");
        int selectedIndex = validated.Length == 0 ? -1 : checked((int)(_stagedSelectedIndex ?? 0));
        if (validated.Length != 0 && (uint)selectedIndex >= (uint)validated.Length)
            throw new InvalidDataException("The TabView selected index is outside its page range.");
        Build(titles, validated.Select(item => item.Page).ToArray(), selectedIndex, failedConstruction: false);
        _loadingPhase = LoadingPhase.Ready;
        if (_stagedShowCloseButtons is bool showCloseButtons) ShowCloseButtons = showCloseButtons;
        if (_stagedAllowReordering is bool allowReordering) AllowReordering = allowReordering;
    }

    /// <summary>Gets the number of pages.</summary>
    public int PageCount { get { EnsureReady(); VerifyOwnerThread(); return _pages!.Length; } }
    /// <summary>Gets the page at a zero-based index.</summary>
    /// <param name="index">The page index.</param>
    /// <exception cref="IndexOutOfRangeException"><paramref name="index"/> is outside the page range.</exception>
    public UiElement GetPage(int index) { EnsureReady(); VerifyOwnerThread(); return _pages![index]; }
    /// <summary>Updates the caption for an owned page without replacing its generated header.</summary>
    /// <param name="page">A page currently owned by this tab view.</param>
    /// <param name="title">The non-blank title to display.</param>
    /// <returns><see langword="true"/> if <paramref name="page"/> is owned by this view; otherwise <see langword="false"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="page"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="title"/> is blank.</exception>
    /// <exception cref="InvalidOperationException">A page mutation is already in progress.</exception>
    public bool TrySetPageTitle(UiElement page, string title)
    {
        EnsureReady(); VerifyOwnerThread();
        if (_pageMutation) throw new InvalidOperationException("A page mutation is already in progress.");
        ArgumentNullException.ThrowIfNull(page);
        if (string.IsNullOrWhiteSpace(title)) throw new ArgumentException("A tab title cannot be blank.", nameof(title));
        int index = Array.FindIndex(_pages!, candidate => ReferenceEquals(candidate, page));
        if (index < 0) return false;
        ValidateCurrentStructure();
        Button header = _headersByPage![index];
        if (string.Equals(header.Caption, title, StringComparison.Ordinal)) return true;
        header.Caption = title;
        return true;
    }
    /// <summary>Gets the local style of the row containing page headers.</summary>
    public LocalStyle HeaderRowStyle { get { EnsureReady(); VerifyOwnerThread(); return _headers!.LocalStyle; } }
    /// <summary>Gets the local style of a generated page header.</summary>
    /// <param name="index">The page index whose header style to read.</param>
    /// <exception cref="IndexOutOfRangeException"><paramref name="index"/> is outside the page range.</exception>
    public LocalStyle GetHeaderStyle(int index) { EnsureReady(); VerifyOwnerThread(); return _headersByPage![index].LocalStyle; }
    /// <summary>Gets the local style of a page's generated visibility container.</summary>
    /// <param name="index">The page index whose container style to read.</param>
    /// <exception cref="IndexOutOfRangeException"><paramref name="index"/> is outside the page range.</exception>
    public LocalStyle GetPageContainerStyle(int index) { EnsureReady(); VerifyOwnerThread(); return _wrappers![index].LocalStyle; }
    /// <summary>Gets or sets the selected page index, or <c>-1</c> when the view is empty.</summary>
    /// <remarks>Changing the index updates page visibility and schedules header reveal before raising <see cref="SelectionChanged"/>. Hidden pages remain attached.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is outside the page range; an empty view accepts only <c>-1</c>.</exception>
    public int SelectedIndex
    {
        get { EnsureReady(); VerifyOwnerThread(); return _selectedIndex; }
        set
        {
            ApplySelectedIndex(value, HeaderRevealIntent.RevealOnly);
        }
    }

    /// <summary>Gets or sets whether each page header has an app-owned close request button.</summary>
    public bool ShowCloseButtons
    {
        get { EnsureReady(); VerifyOwnerThread(); return _showCloseButtons; }
        set
        {
            EnsureReady(); VerifyOwnerThread();
            if (_pageMutation) throw new InvalidOperationException("Close buttons cannot change during a page mutation.");
            if (_showCloseButtons == value) return;
            ValidateCurrentStructure();
            _showCloseButtons = value;
            _closeVisibilityGeneration = checked(_closeVisibilityGeneration + 1);
            ApplyStructuralStyles();
        }
    }

    /// <summary>Gets or sets whether the tab strip shows an app-owned new-tab request button. Defaults to false.</summary>
    public bool ShowNewTabButton
    {
        get { EnsureReady(); VerifyOwnerThread(); return _showNewTabButton; }
        set
        {
            EnsureReady(); VerifyOwnerThread();
            if (_pageMutation) throw new InvalidOperationException("The new-tab button cannot change during a page mutation.");
            if (_showNewTabButton == value) return;
            ValidateCurrentStructure();
            _showNewTabButton = value;
            _newTabButton!.IsTabStop = value;
            _newTabButton.LocalStyle.Set(LayoutProperties.Display, value ? LayoutDisplay.Block : LayoutDisplay.None);
            NotifyChanged(UiChangeKind.State);
        }
    }

    /// <summary>Raised when the app-owned new-tab button is activated. The TabView does not add a page.</summary>
    public event EventHandler? NewTabRequested;

    /// <summary>Raises <see cref="NewTabRequested"/>.</summary>
    /// <param name="args">The event data.</param>
    /// <remarks>Override to add behaviour; call <c>base.OnNewTabRequested(args)</c> to deliver the public event.</remarks>
    protected virtual void OnNewTabRequested(EventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        NewTabRequested?.Invoke(this, args);
    }

    /// <summary>Gets or sets whether visible page titles can be reordered by dragging. Defaults to false.</summary>
    public bool AllowReordering
    {
        get { EnsureReady(); VerifyOwnerThread(); return _allowReordering; }
        set
        {
            EnsureReady(); VerifyOwnerThread();
            if (_allowReordering == value) return;
            _allowReordering = value;
            _allowReorderingGeneration = checked(_allowReorderingGeneration + 1);
            NotifyChanged(UiChangeKind.State);
        }
    }

    internal static TabViewDockLink CreateDockLink(TabView first, TabView second, ControlCoordinator coordinator, UiRoot root)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        ArgumentNullException.ThrowIfNull(coordinator);
        ArgumentNullException.ThrowIfNull(root);
        first.EnsureReady(); first.VerifyOwnerThread();
        second.EnsureReady(); second.VerifyOwnerThread();
        if (ReferenceEquals(first, second)) throw new ArgumentException("A TabView cannot be linked to itself.", nameof(second));
        if (first._dockLink is not null || second._dockLink is not null)
            throw new InvalidOperationException("A TabView can belong to only one live dock link.");
        if (first.IsDisposed || second.IsDisposed || first.IsDetaching || second.IsDetaching ||
            first.IsInDisposeDrain || second.IsInDisposeDrain || first.HasDetachingNodeInSubtree() || second.HasDetachingNodeInSubtree())
            throw new InvalidOperationException("A dock link requires TabViews that are not being retired.");
        if (!ReferenceEquals(first._selectionCoordinator, coordinator) || !ReferenceEquals(second._selectionCoordinator, coordinator) ||
            !ReferenceEquals(first._selectionRoot, root) || !ReferenceEquals(second._selectionRoot, root) ||
            first.OwnerThreadId != Environment.CurrentManagedThreadId || second.OwnerThreadId != Environment.CurrentManagedThreadId ||
            !UiNode.ShareAttachedInstanceScope(first, second))
            throw new InvalidOperationException("A dock link requires attached TabViews in the same ordinary window and instance scope.");
        if (!coordinator.AreTabViewDockEndpointsEligible(first, second))
            throw new InvalidOperationException("A dock link requires enabled TabViews outside disabled ancestor branches.");
        var link = new TabViewDockLink(first, second, coordinator, Environment.CurrentManagedThreadId);
        first._dockLink = second._dockLink = link;
        first._linkedTransferPeer = second;
        second._linkedTransferPeer = first;
        return link;
    }

    internal void RetireDockLinkForDetachment()
    {
        _dockLink?.RetireFromEndpoint(this);
    }

    internal bool IsLinkedPage(UiElement page, out int index)
    {
        index = _pages is null ? -1 : Array.FindIndex(_pages, candidate => ReferenceEquals(candidate, page));
        return index >= 0;
    }

    internal bool CanTransferPageTo(TabView destination, UiElement page, out int index)
    {
        index = -1;
        if (ReferenceEquals(this, destination) || _loadingPhase != LoadingPhase.Ready || destination._loadingPhase != LoadingPhase.Ready ||
            IsDisposed || IsDetaching || IsInDisposeDrain || HasDetachingNodeInSubtree() || HasBeforeDisposeCallbacksRunningInSubtree() ||
            destination.IsDisposed || destination.IsDetaching || destination.IsInDisposeDrain ||
            destination.HasDetachingNodeInSubtree() || destination.HasBeforeDisposeCallbacksRunningInSubtree() ||
            !IsLinkedPage(page, out index)) return false;
        UiElement wrapper = _wrappers![index];
        if (wrapper.IsDisposed || wrapper.IsDetaching || wrapper.IsInDisposeDrain || wrapper.HasBeforeDisposeCallbacksRunningInSubtree() ||
            page.IsDisposed || page.IsInDisposeDrain || page.HasBeforeDisposeCallbacksRunningInSubtree() ||
            !ReferenceEquals(wrapper.Parent, this) || wrapper.InternalChildren.Count != 1 ||
            !ReferenceEquals(wrapper.InternalChildren[0], page) || !ReferenceEquals(page.Parent, wrapper) ||
            !UiNode.ShareAttachedInstanceScope(this, destination)) return false;
        for (UiNode? current = destination; current is not null; current = current.Parent)
            if (ReferenceEquals(current, wrapper)) return false;
        return true;
    }

    internal void ClearDockLink(TabViewDockLink link)
    {
        if (!ReferenceEquals(_dockLink, link)) return;
        _dockLink = null;
        _linkedTransferPeer = null;
    }

    internal bool IsLinkedTransferPeer(TabView candidate) => !IsDisposed &&
        ReferenceEquals(_linkedTransferPeer, candidate) && !candidate.IsDisposed && ReferenceEquals(candidate._linkedTransferPeer, this);
    internal TabView? LinkedTransferPeer => _linkedTransferPeer;
    internal bool IsLinkedTransferPairAttached(TabView candidate) => IsLinkedTransferPeer(candidate) &&
        OwnerThreadId.HasValue && OwnerThreadId == candidate.OwnerThreadId && OwnerThreadId == Environment.CurrentManagedThreadId &&
        _selectionCoordinator is not null && ReferenceEquals(_selectionCoordinator, candidate._selectionCoordinator) &&
        _selectionRoot is not null && ReferenceEquals(_selectionRoot, candidate._selectionRoot);

    /// <summary>Raised when an app-owned close button is activated. The page remains attached unless the handler removes it.</summary>
    public event EventHandler<TabPageCloseRequestedEventArgs>? PageCloseRequested;

    /// <summary>Raises <see cref="PageCloseRequested"/>.</summary>
    /// <param name="args">The page and index captured for the close request.</param>
    /// <remarks>Override to add behaviour; call <c>base.OnPageCloseRequested(args)</c> to deliver the public event. The handler decides whether to remove the page.</remarks>
    protected virtual void OnPageCloseRequested(TabPageCloseRequestedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        PageCloseRequested?.Invoke(this, args);
    }

    /// <summary>Raised after the selected page changes and its visibility and reveal intent are committed.</summary>
    public event EventHandler<TabViewSelectionChangedEventArgs>? SelectionChanged
    {
        add { VerifyOwnerThread(); _selectionChanged += value; }
        remove { VerifyOwnerThread(); _selectionChanged -= value; }
    }

    /// <summary>Raises <see cref="SelectionChanged"/>.</summary>
    /// <param name="args">The pages before and after the selection change.</param>
    /// <remarks>Override to add behaviour; call <c>base.OnSelectionChanged(args)</c> to deliver the public event.</remarks>
    protected virtual void OnSelectionChanged(TabViewSelectionChangedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (!TryDeliverEvent(args)) _selectionChanged?.Invoke(this, args);
    }

    internal IReadOnlyList<Button> Headers { get { EnsureReady(); return _headersByPage!; } }
    internal UiElement HeaderRow { get { EnsureReady(); return _headers!; } }
    internal UiElement? SelectedPage { get { EnsureReady(); return _selectedIndex < 0 ? null : _pages![_selectedIndex]; } }
    internal UiElement? CommittedSelectedPage => _committedSelectedPage;
    internal bool TryGetSelectedHeaderParts(out UiElement? page, out Button? header, out Button? closeButton)
    {
        page = SelectedPage;
        header = closeButton = null;
        if (_pageMutation || page is null || _selectedIndex < 0 || _headersByPage is null || _closeButtonsByPage is null) return false;
        header = _headersByPage[_selectedIndex];
        closeButton = _showCloseButtons ? _closeButtonsByPage[_selectedIndex] : null;
        return !header.IsDisposed && (closeButton is null || !closeButton.IsDisposed);
    }

    internal override CapturedBoxDecoration AdjustChildBoxDecoration(UiElement child,
        CapturedBoxDecoration decoration, BlockLayoutResult? layoutSnapshot, LogicalBounds? borderBounds)
    {
        if (TryGetOwnedPageWrapper(child, out TabView owner) && ReferenceEquals(owner, this))
            return AdjustPageChrome(child, decoration, layoutSnapshot, borderBounds);
        return decoration;
    }

    private CapturedBoxDecoration AdjustHeaderChrome(Button header, int index, CapturedBoxDecoration decoration)
    {
        bool selected = _selectedIndex == index;
        bool hasVisibleCloseButton = HasVisibleCloseButtonForPage(index);
        CapturedBorderEdge right = decoration.Right;
        if (!selected && hasVisibleCloseButton && _closeButtonsByPage is not null &&
            IsUnstyledSharedJoin(header, _closeButtonsByPage[index]))
            right = new CapturedBorderEdge(0, null);
        bool rounded = decoration.HasRoundedCorners;
        GradientPainter.RoundedCorners roundedCorners = GradientPainter.RoundedCorners.All;
        if (rounded)
            roundedCorners = hasVisibleCloseButton
                ? GradientPainter.RoundedCorners.TopLeft
                : GradientPainter.RoundedCorners.TopLeft | GradientPainter.RoundedCorners.TopRight;
        return decoration with
        {
            Bottom = selected ? new CapturedBorderEdge(0, null) : decoration.Bottom,
            Right = selected && hasVisibleCloseButton ? new CapturedBorderEdge(0, null) : right,
            RoundedCorners = roundedCorners,
            AlignRoundedContourToPixels = true
        };
    }

    private CapturedBoxDecoration AdjustCloseButtonChrome(Button closeButton, int index, CapturedBoxDecoration decoration)
    {
        bool selected = _selectedIndex == index;
        CapturedBorderEdge left = decoration.Left;
        if (!selected && HasVisibleCloseButtonForPage(index) && _headersByPage is not null &&
            IsUnstyledSharedJoin(_headersByPage[index], closeButton))
            left = new CapturedBorderEdge(0, null);
        bool rounded = decoration.HasRoundedCorners;
        return decoration with
        {
            Left = selected ? new CapturedBorderEdge(0, null) : left,
            Bottom = selected ? new CapturedBorderEdge(0, null) : decoration.Bottom,
            RoundedCorners = rounded ? GradientPainter.RoundedCorners.TopRight : GradientPainter.RoundedCorners.All,
            AlignRoundedContourToPixels = true
        };
    }

    internal void UpdateCloseHoverHeader(Button closeButton, bool hovered)
    {
        if (!TryGetCloseButtonOwner(closeButton, out TabView owner, out int index) ||
            !ReferenceEquals(owner, this) || owner._headersByPage is not { } headers ||
            owner._closeButtonsByPage is not { } closes || (uint)index >= (uint)headers.Length ||
            (uint)index >= (uint)closes.Length || !ReferenceEquals(closes[index], closeButton))
            return;

        Button header = headers[index];
        bool keepTitleHovered = hovered && closeButton.IsEnabled && header.IsEnabled &&
            owner.HasVisibleCloseButtonForPage(index);
        header.SetInteractionClass(CloseHoverHeaderClass, keepTitleHovered);
    }

    private static bool IsUnstyledSharedJoin(Button header, Button closeButton)
    {
        if (!header.IsEnabled || !closeButton.IsEnabled) return false;
        if (HasAuthoredBorderEdge(header, right: true) || HasAuthoredBorderEdge(closeButton, right: false)) return false;
        RgbaColor headerForeground = DrawingStyleCapture.GetEffective(header, StyleProperties.Color);
        RgbaColor closeForeground = DrawingStyleCapture.GetEffective(closeButton, StyleProperties.Color);
        CapturedBorderEdge headerRight = DrawingStyleCapture.CaptureEdge(header, headerForeground,
            LayoutProperties.BorderRightWidth, LayoutProperties.BorderRightStyle, LayoutProperties.BorderRightColor);
        CapturedBorderEdge closeLeft = DrawingStyleCapture.CaptureEdge(closeButton, closeForeground,
            LayoutProperties.BorderLeftWidth, LayoutProperties.BorderLeftStyle, LayoutProperties.BorderLeftColor);
        return headerRight.Width > 0 && headerRight == closeLeft;
    }

    private static bool HasAuthoredBorderEdge(UiElement element, bool right) => right
        ? DrawingStyleCapture.IsAuthored(element, LayoutProperties.BorderRightWidth) ||
          DrawingStyleCapture.IsAuthored(element, LayoutProperties.BorderRightStyle) ||
          DrawingStyleCapture.IsAuthored(element, LayoutProperties.BorderRightColor)
        : DrawingStyleCapture.IsAuthored(element, LayoutProperties.BorderLeftWidth) ||
          DrawingStyleCapture.IsAuthored(element, LayoutProperties.BorderLeftStyle) ||
          DrawingStyleCapture.IsAuthored(element, LayoutProperties.BorderLeftColor);

    private CapturedBoxDecoration AdjustPageChrome(UiElement pageWrapper, CapturedBoxDecoration decoration,
        BlockLayoutResult? layoutSnapshot, LogicalBounds? borderBounds)
    {
        if (layoutSnapshot is null || borderBounds is not { } pageBounds ||
            !TryCaptureTabPageChrome(pageWrapper, pageBounds, layoutSnapshot,
                out GradientPainter.RoundedCorners occupiedCorners,
                out GradientPainter.RoundedCorners selectedCorners, out LogicalBounds? opening)) return decoration;
        bool frameworkTopLeftRadius = pageWrapper.TryGetEffectiveStyle(StyleProperties.BorderTopLeftRadius,
            out EffectiveStyle<double> topLeftRadius) && topLeftRadius.Source.Origin == StyleOrigin.Framework;
        bool frameworkTopRightRadius = pageWrapper.TryGetEffectiveStyle(StyleProperties.BorderTopRightRadius,
            out EffectiveStyle<double> topRightRadius) && topRightRadius.Source.Origin == StyleOrigin.Framework;
        GradientPainter.RoundedCorners topLeftMask = frameworkTopLeftRadius ? occupiedCorners : selectedCorners;
        GradientPainter.RoundedCorners topRightMask = frameworkTopRightRadius ? occupiedCorners : selectedCorners;
        GradientPainter.RoundedCorners mask =
            (topLeftMask & GradientPainter.RoundedCorners.TopLeft) |
            (topRightMask & GradientPainter.RoundedCorners.TopRight);
        return decoration with { RoundedCorners = decoration.RoundedCorners & ~mask, TopBorderOpening = opening };
    }

    private bool TryCaptureTabPageChrome(UiElement pageWrapper, LogicalBounds pageBounds, BlockLayoutResult layout,
        out GradientPainter.RoundedCorners occupiedCorners,
        out GradientPainter.RoundedCorners selectedCorners, out LogicalBounds? opening)
    {
        occupiedCorners = GradientPainter.RoundedCorners.None;
        selectedCorners = GradientPainter.RoundedCorners.None;
        opening = null;
        UiElement? viewport = _headerViewport;
        if (viewport is null || !TryGetHeaderViewport(viewport, out _) ||
            !layout.TryGetDisplayBounds(viewport, out LayoutBox viewportBox) ||
            !layout.TryGetClip(viewport, out LogicalBounds viewportClip) ||
            !layout.TryGetClip(pageWrapper, out LogicalBounds pageClip)) return false;

        Button? selectedHeader = null, selectedCloseButton = null;
        if (pageWrapper.InternalChildren.Count == 1 &&
            TryGetSelectedHeaderParts(out UiElement? selectedPage, out Button? header, out Button? closeButton) &&
            ReferenceEquals(pageWrapper.InternalChildren[0], selectedPage))
        {
            selectedHeader = header;
            selectedCloseButton = closeButton;
        }

        double pageTop = pageBounds.Y;
        double selectedLeft = double.PositiveInfinity, selectedRight = double.NegativeInfinity;
        foreach (UiElement part in HeaderRow.InternalChildren)
        {
            if (selectedHeader is null &&
                occupiedCorners == (GradientPainter.RoundedCorners.TopLeft | GradientPainter.RoundedCorners.TopRight))
                break;
            if (part is not Button button ||
                !TryGetOwnedHeaderIndex(button, out TabView headerOwner, out _) &&
                !TryGetCloseButtonOwner(button, out headerOwner, out _) ||
                !ReferenceEquals(headerOwner, this) ||
                !TryGetPartSpan(part, out double left, out double right)) continue;
            if (left <= pageBounds.X) occupiedCorners |= GradientPainter.RoundedCorners.TopLeft;
            if (right >= pageBounds.Right) occupiedCorners |= GradientPainter.RoundedCorners.TopRight;
            if (ReferenceEquals(part, selectedHeader) || ReferenceEquals(part, selectedCloseButton))
            {
                selectedLeft = Math.Min(selectedLeft, left);
                selectedRight = Math.Max(selectedRight, right);
            }
        }
        if (selectedRight > selectedLeft)
        {
            if (selectedLeft <= pageBounds.X) selectedCorners |= GradientPainter.RoundedCorners.TopLeft;
            if (selectedRight >= pageBounds.Right) selectedCorners |= GradientPainter.RoundedCorners.TopRight;
            opening = new LogicalBounds(selectedLeft - pageBounds.X, 0,
                selectedRight - selectedLeft, 0);
        }
        return true;

        bool TryGetPartSpan(UiElement part, out double partLeft, out double partRight)
        {
            partLeft = partRight = 0;
            if (!layout.TryGetDisplayBounds(part, out LayoutBox partBox) ||
                !layout.TryGetClip(part, out LogicalBounds partClip) || !ControlCoordinator.IsVisible(part) ||
                Math.Abs(partBox.BorderBox.Bottom - pageTop) > 1e-6 ||
                Math.Min(partClip.Bottom, viewportClip.Bottom) < pageTop ||
                Math.Max(Math.Max(partClip.Y, viewportClip.Y), pageClip.Y) > pageTop ||
                Math.Min(pageClip.Bottom, Math.Min(partClip.Bottom, viewportClip.Bottom)) < pageTop) return false;
            partLeft = Math.Max(Math.Max(partBox.BorderBox.X, partClip.X),
                Math.Max(Math.Max(viewportBox.BorderBox.X, viewportClip.X), Math.Max(pageBounds.X, pageClip.X)));
            partRight = Math.Min(Math.Min(partBox.BorderBox.Right, partClip.Right),
                Math.Min(Math.Min(viewportBox.BorderBox.Right, viewportClip.Right), Math.Min(pageBounds.Right, pageClip.Right)));
            return partRight > partLeft;
        }
    }
    internal Button? PreviousHeaderButton => _previousHeader;
    internal Button? NextHeaderButton => _nextHeader;
    internal bool TryGetHeaderArrowTarget(Button currentHeader, bool right, out int currentIndex, out int nextIndex, out Button? target)
    {
        currentIndex = nextIndex = -1;
        target = null;
        if (IsDisposed || currentHeader.IsDisposed || _loadingPhase != LoadingPhase.Ready || _pageMutation ||
            _headersByPage is not { Length: > 0 } headers) return false;
        currentIndex = Array.FindIndex(headers, header => ReferenceEquals(header, currentHeader));
        if (currentIndex < 0) return false;
        nextIndex = Math.Clamp(currentIndex + (right ? 1 : -1), 0, headers.Length - 1);
        target = headers[nextIndex];
        return true;
    }

    internal bool HandleHeaderArrowKey(ControlCoordinator root, Button header, bool right, bool isRepeat,
        bool shift, bool control, bool alt, bool super)
    {
        root.VerifyOwnerThreadForOwner();
        if (shift || control || alt || super || !root.IsKeyboardFocusedForOwner || !root.InputOwnerIsNone ||
            !ReferenceEquals(root.FocusedControlForOwner, header) || !root.IsCurrentFocusTargetForOwner(header) ||
            !TryGetHeaderIndex(header, out int current)) return false;
        long ownerAttachment = AttachmentVersion, headerAttachment = header.AttachmentVersion;
        long structureRevision = StructureRevision, selectionRevision = SelectionRevision;
        ControlCoordinator.FocusedKeyStamp stamp = root.CaptureFocusedKeyStampForOwner(header, captureDisable: false);
        root.EnsureCurrentForOwner();
        if (IsDisposed || AttachmentVersion != ownerAttachment || StructureRevision != structureRevision ||
            SelectionRevision != selectionRevision || header.IsDisposed || header.AttachmentVersion != headerAttachment ||
            !root.IsFocusedKeyStampCurrentForOwner(stamp, requireFocusTarget: true) ||
            !TryGetOwnedHeaderIndex(header, out TabView currentOwner, out int currentAfterEnsure) ||
            !ReferenceEquals(currentOwner, this) || currentAfterEnsure != current) return true;
        if (isRepeat) return true;
        if (!TryGetHeaderArrowTarget(header, right, out int ownerCurrent, out int next, out Button? target) ||
            ownerCurrent != current || target is null || next == current) return true;
        if (!TryGetOwnedHeaderIndex(target, out TabView targetOwner, out int targetIndex) ||
            !ReferenceEquals(targetOwner, this) || targetIndex != next ||
            !root.IsCurrentFocusTargetForOwner(target)) return true;
        long selectionRequestIdentity = SelectFromKeyboard(next);
        if (IsDisposed || AttachmentVersion != ownerAttachment || header.AttachmentVersion != headerAttachment ||
            !root.IsTabViewInRoot(this) || !IsHeaderSelectionRequestCurrent(selectionRequestIdentity) || SelectedIndex != next) return true;
        root.EnsureCurrentForOwner();
        return true;
    }

    internal bool TryCaptureHeaderGesture(Button header, double? pressX, double? pressY, out HeaderGesture? gesture)
    {
        gesture = null;
        if (IsDisposed || header.IsDisposed || _loadingPhase != LoadingPhase.Ready) return false;
        if (TryGetOwnedHeaderIndex(header, out TabView titleOwner, out _) && ReferenceEquals(titleOwner, this))
            gesture = new(this, header, AttachmentVersion, header.AttachmentVersion, _structureRevision, _closeVisibilityGeneration, false,
                pressX, pressY);
        else if (TryGetCloseButtonOwner(header, out TabView closeOwner, out _) && ReferenceEquals(closeOwner, this))
            gesture = new(this, header, AttachmentVersion, header.AttachmentVersion, _structureRevision, _closeVisibilityGeneration, true,
                pressX, pressY);
        return gesture is not null;
    }
    internal bool IsCurrentHeaderGesture(HeaderGesture? gesture) => gesture is null ||
        ReferenceEquals(gesture.Owner, this) && !IsDisposed && !gesture.Header.IsDisposed &&
        AttachmentVersion == gesture.OwnerAttachment && gesture.Header.AttachmentVersion == gesture.HeaderAttachment &&
        _structureRevision == gesture.StructureRevision &&
        (gesture.IsCloseButton
            ? _closeVisibilityGeneration == gesture.CloseVisibilityGeneration &&
                TryGetCloseButtonOwner(gesture.Header, out TabView closeOwner, out _) && ReferenceEquals(closeOwner, this)
            : TryGetOwnedHeaderIndex(gesture.Header, out TabView titleOwner, out _) && ReferenceEquals(titleOwner, this));
    internal void UpdateHeaderButtonPress(ControlCoordinator coordinator, HeaderGesture gesture, bool pressed)
    {
        bool Current() => ReferenceEquals(_headerGesture, gesture) && IsCurrentHeaderGesture(gesture) &&
            coordinator.IsCurrentOwnedControlInput(this, gesture, gesture.Header, gesture.HeaderAttachment);
        if (!Current())
        {
            if (coordinator.IsCurrentOwnedControlInput(this, gesture, gesture.Header, gesture.HeaderAttachment))
                coordinator.CancelInputForOwner(reconciliation: true);
            return;
        }
        if (pressed && _reorderPress is { Dragged: true } reorder && ReferenceEquals(reorder.Header, gesture.Header)) return;
        if (pressed) gesture.Header.Press();
        else gesture.Header.Release(activate: false);
        if (!Current() && coordinator.IsCurrentOwnedControlInput(this, gesture, gesture.Header, gesture.HeaderAttachment))
            coordinator.CancelInputForOwner(reconciliation: true);
    }

    internal void CompleteHeaderGestureRelease(ControlCoordinator coordinator, HeaderGesture? gesture, bool activate,
        ControlCoordinator.InputOwner releaseOwner, double? releaseX, double? releaseY,
        ControlCoordinator.DisableRevisionStamp? disableStamp)
    {
        if (gesture is null) return;
        void CancelOriginalIfCurrent()
        {
            if (coordinator.IsCurrentOwnedControlInput(this, gesture, gesture.Header, gesture.HeaderAttachment))
                coordinator.CancelInputForOwner(reconciliation: true);
        }
        if (!ReferenceEquals(gesture.Owner, this) || !IsCurrentHeaderGesture(gesture) ||
            !coordinator.IsCurrentOwnedControlInput(this, gesture, gesture.Header, gesture.HeaderAttachment))
        {
            CancelOriginalIfCurrent();
            return;
        }

        ReorderPress? press = _reorderPress is { } currentPress && ReferenceEquals(currentPress.Header, gesture.Header)
            ? currentPress : null;
        if (_reorderPress is not null && press is null ||
            _transferTargetPress is not null && !ReferenceEquals(_transferTargetPress, press))
        {
            CancelOriginalIfCurrent();
            return;
        }
        ReorderPress? cuePress = press is not null && ReferenceEquals(_transferTargetPress, press)
            ? _transferTargetPress : null;
        TabView? cueTarget = cuePress is null ? null : _transferTarget;
        TabViewDockLink? cueLink = cuePress is null ? null : _transferTargetLink;
        if (ReferenceEquals(_headerGesture, gesture) && !RetireHeaderGesture(gesture) ||
            press is not null && !RetireReorderPress(press) ||
            cuePress is not null && !RetireTransferTarget(cuePress, cueTarget, cueLink))
        {
            CancelOriginalIfCurrent();
            return;
        }
        // Focus loss rejects activation, but the exact retirement still permits inactive pressed-state cleanup.
        coordinator.TryRetireOwnedControlInput(this, gesture, gesture.Header, gesture.HeaderAttachment,
            out ControlCoordinator.OwnedPointerInputRetirement retirement);
        if (!ReferenceEquals(retirement.Before.Coordinator, coordinator))
        {
            CancelOriginalIfCurrent();
            return;
        }

        Button header = gesture.Header;
        bool CleanupCurrent() => !IsDisposed && AttachmentVersion == gesture.OwnerAttachment &&
            !header.IsDisposed && header.AttachmentVersion == gesture.HeaderAttachment &&
            _headerGesture is null && _reorderPress is null && _headerStripCapture is null &&
            _transferTargetPress is null && _transferTarget is null && _transferTargetLink is null &&
            coordinator.IsCurrentOwnedControlInputRetirementTarget(retirement) && coordinator.IsTabViewInRoot(this);
        if (!CleanupCurrent()) return;
        if (cuePress is not null)
        {
            NotifyChanged(UiChangeKind.Paint);
            if (!CleanupCurrent()) return;
        }
        if (!coordinator.SetActivePathGuarded(null, CleanupCurrent)) return;

        bool ActivationCurrent() => activate && CleanupCurrent() &&
            coordinator.IsCurrentOwnedControlInputRetirement(retirement) && IsCurrentHeaderGesture(gesture) &&
            disableStamp is { IsCurrent: true } &&
            coordinator.IsPointerOperationOwnerEligible(this, header) && header.IsCollectionPartActivatable &&
            (releaseOwner == ControlCoordinator.InputOwner.Mouse
                ? releaseX is double x && releaseY is double y && coordinator.IsPlacementHit(header, x, y)
                : releaseOwner == ControlCoordinator.InputOwner.Space && coordinator.IsKeyboardFocusedForOwner &&
                    ReferenceEquals(coordinator.FocusedControlForOwner, header) && coordinator.IsCurrentFocusTargetForOwner(header));
        header.Release(ActivationCurrent(), ActivationCurrent);
        if (!CleanupCurrent()) return;
    }

    internal bool IsCurrentHeaderStripAdmission(HeaderStripAdmission admission) =>
        ReferenceEquals(admission.Owner, this) && !IsDisposed && !admission.Button.IsDisposed &&
        !admission.Viewport.IsDisposed && AttachmentVersion == admission.OwnerAttachment &&
        admission.Button.AttachmentVersion == admission.ButtonAttachment &&
        admission.Viewport.AttachmentVersion == admission.ViewportAttachment &&
        _selectedIndex == admission.SelectedIndex && _selectionRevision == admission.SelectionRevision &&
        SelectionRequestIdentity == admission.SelectionRequestIdentity &&
        OwnsHeaderStripButton(admission.Button) && TryGetHeaderViewport(admission.Viewport, out _);
    internal bool IsHeaderStripButtonInputEligible(ControlCoordinator coordinator, Button button) =>
        !button.IsDisposed && button.IsAttached && button.IsEnabled && !IsDisposed &&
        OwnerThreadId == coordinator.OwnerThreadId && IsEnabled && OwnsHeaderStripButton(button) &&
        coordinator.IsPointerOperationOwnerEligible(this, button, checkDetachingSubtree: false);
    internal bool IsTabTraversalCandidate(int index) => index == SelectedIndex;
    internal void RememberFocusedHeader(Button? header, bool replace)
    {
        if (header is null)
        {
            _rememberedFocusedHeader = null;
            _rememberedFocusedHeaderIndex = -1;
            _rememberedFocusedHeaderAttachment = 0;
            _rememberedFocusedHeaderSelectionRevision = 0;
            return;
        }
        if (IsDisposed || header.IsDisposed || _headersByPage is not { } headers) return;
        int index = Array.FindIndex(headers, candidate => ReferenceEquals(candidate, header));
        if (index < 0) return;
        if (!replace && ReferenceEquals(_rememberedFocusedHeader, header) && _rememberedFocusedHeaderIndex == index &&
            _rememberedFocusedHeaderAttachment == header.AttachmentVersion) return;
        _rememberedFocusedHeader = header;
        _rememberedFocusedHeaderIndex = index;
        _rememberedFocusedHeaderAttachment = header.AttachmentVersion;
        _rememberedFocusedHeaderSelectionRevision = _selectionRevision;
    }
    internal override void NotifyFocusTargetChanged(Control? target, bool replace)
    {
        Button? header = target is Button button && TryGetOwnedHeaderIndex(button, out TabView owner, out _) &&
            ReferenceEquals(owner, this) ? button : null;
        RememberFocusedHeader(header, header is null || replace);
    }
    internal HeaderSelectionRequest? PendingHeaderReveal => _pendingHeaderReveal;
    internal override bool CancelPointerOperationForEscape(object token) =>
        token is HeaderGesture gesture && !gesture.IsCloseButton && ReferenceEquals(gesture.Owner, this) &&
        ReferenceEquals(_headerGesture, gesture) && IsCurrentHeaderGesture(gesture) &&
        _reorderPress is { } press && ReferenceEquals(press.Header, gesture.Header);
    internal override bool CancelPointerOperationForCompetingInput(object token) =>
        token is HeaderGesture gesture && ReferenceEquals(gesture.Owner, this) &&
        _reorderPress is { } press && ReferenceEquals(press.Header, gesture.Header);

    internal override bool OwnsPointerOperationButtonState(object token) =>
        token is HeaderGesture gesture && ReferenceEquals(gesture.Owner, this) &&
        _reorderPress is { Dragged: true } press && ReferenceEquals(press.Header, gesture.Header);

    internal override object? CaptureOwnedPointerOperationAdmission(Control target, double x, double y,
        LogicalBounds bounds, LogicalBounds drawingBounds, LogicalBounds clip, bool hasHostViewport,
        LogicalBounds hostViewport, ControlCoordinator root)
    {
        if (target is not Button button || !OwnsHeaderStripButton(button) || !root.HasNoInputOwner ||
            !root.IsPointerOperationOwnerEligible(this, button, checkDetachingSubtree: false) ||
            !root.TryCapturePointerOwnerGeometry(button, null, out ControlCoordinator.PointerOwnerGeometry geometry) ||
            geometry.Bounds != bounds || geometry.DrawingBounds != drawingBounds || geometry.Clip != clip ||
            HeaderViewport is not { } viewport || !root.TryGetPointerOperationLayout(this, button, null, out BlockLayoutResult layout) ||
            !TryGetHeaderStripScrollWidth(button, layout, out bool forward, out double width)) return null;
        Control? priorFocus = root.FocusedControlForOwner;
        TypeAheadAncestorStamp[] ancestry = root.CaptureInputFocusAncestry(button);
        long inputRevision = root.InputRevisionForOwner, focusRevision = root.KeyboardFocusRevisionForOwner;
        long interaction = root.InteractionGenerationForOwner;
        if (!root.IsCurrentTabViewHeaderAncestry(ancestry))
            return null;
        return new HeaderStripAdmission(this, button, viewport, ancestry, AttachmentVersion,
            button.AttachmentVersion, viewport.AttachmentVersion, SelectedIndex, SelectionRevision,
            SelectionRequestIdentity, forward, width, geometry, priorFocus, priorFocus?.AttachmentVersion ?? 0,
            focusRevision, root.IsKeyboardFocusedForOwner, inputRevision, interaction);
    }

    internal override Control? GetOwnedPointerOperationDisableTarget(Control target, object admission) =>
        admission is HeaderStripAdmission captured && ReferenceEquals(captured.Owner, this) &&
        ReferenceEquals(captured.Button, target) ? target : null;

    internal override bool IsOwnedPointerOperationAdmissionCurrent(Control target, object admission,
        ControlCoordinator root) => admission is HeaderStripAdmission captured && ReferenceEquals(target, captured.Button) &&
        IsCurrentHeaderStripAdmission(captured, root, target);

    private bool IsCurrentHeaderStripAdmission(HeaderStripAdmission admission, ControlCoordinator root, Control target)
    {
        if (!ReferenceEquals(admission.Owner, this) || !IsCurrentHeaderStripAdmission(admission) ||
            !ReferenceEquals(target, admission.Button) || !root.HasNoInputOwner ||
            !root.IsPointerOperationOwnerEligible(this, admission.Button, checkDetachingSubtree: false) ||
            !root.IsCurrentTabViewHeaderAncestry(admission.Ancestry) ||
            !ReferenceEquals(root.FocusedControlForOwner, admission.PriorFocus) ||
            admission.PriorFocus is { } priorFocus && (priorFocus.IsDisposed ||
                priorFocus.AttachmentVersion != admission.PriorFocusAttachment) ||
            root.KeyboardFocusRevisionForOwner != admission.FocusRevision ||
            root.IsKeyboardFocusedForOwner != admission.KeyboardFocused ||
            root.InputRevisionForOwner != admission.InputRevision ||
            root.InteractionGenerationForOwner != admission.InteractionGeneration) return false;
        return true;
    }

    private bool IsCurrentHeaderStripGeometryAdmission(HeaderStripAdmission admission, ControlCoordinator root)
    {
        if (!root.TryGetPointerOperationLayout(this, admission.Button, null, out BlockLayoutResult layout) ||
            !TryGetHeaderStripScrollWidth(admission.Button, layout, out bool forward, out double width) ||
            forward != admission.Forward || width != admission.ViewportWidth ||
            !root.TryCapturePointerOwnerGeometry(admission.Button, null,
                out ControlCoordinator.PointerOwnerGeometry geometry)) return false;
        return geometry == admission.Geometry;
    }

    internal override bool TryBeginOwnedPointerOperation(Control target, object admission, double x, double y,
        bool hasHostViewport, LogicalBounds hostViewport, ControlCoordinator root, out object? token)
    {
        token = null;
        if (admission is not HeaderStripAdmission captured || !ReferenceEquals(target, captured.Button) ||
            !IsCurrentHeaderStripAdmission(captured, root, target) ||
            !IsCurrentHeaderStripGeometryAdmission(captured, root) || _headerStripCapture is not null ||
            !double.IsFinite(x) || !double.IsFinite(y)) return true;
        var operation = new HeaderStripCapture(captured, captured.Forward, captured.ViewportWidth,
            unchecked(captured.InteractionGeneration + 1));
        _headerStripCapture = operation;
        token = operation;
        return true;
    }

    internal override bool CompleteOwnedPointerOperationBegin(object admission, object token, double x, double y,
        ControlCoordinator.PhysicalPointerCaptureState capture, ControlCoordinator root)
    {
        if (admission is not HeaderStripAdmission captured || token is not HeaderStripCapture operation ||
            !ReferenceEquals(operation.Admission, captured) || !ReferenceEquals(_headerStripCapture, operation) ||
            !root.IsCurrentPhysicalPointerCapture(this, operation, operation.Button, capture)) return false;
        operation.PhysicalCapture = capture;
        operation.InputRevision = capture.InputRevision;
        if (!IsCurrentHeaderStripCapture(operation, root)) return false;
        bool Current() => IsCurrentHeaderStripCapture(operation, root);
        if (!root.SetActivePathGuarded(operation.Button, Current)) return false;
        operation.Button.Press();
        return Current();
    }

    internal override void AbandonOwnedPointerOperationBegin(object admission, object token, ControlCoordinator root)
    {
        if (admission is HeaderStripAdmission captured && token is HeaderStripCapture operation &&
            ReferenceEquals(operation.Admission, captured) && ReferenceEquals(_headerStripCapture, operation))
            _headerStripCapture = null;
    }

    internal override bool OwnsPointerOperationToken(object token) =>
        token is HeaderStripCapture capture && ReferenceEquals(capture.Owner, this) &&
        ReferenceEquals(_headerStripCapture, capture);

    internal override bool OwnsPointerOperationLifecycleToken(object token) => OwnsPointerOperationToken(token) ||
        token is HeaderGesture gesture && ReferenceEquals(gesture.Owner, this);

    internal override bool IsOwnedPointerOperationCurrent(object token, ControlCoordinator root,
        bool requireCurrentGeometry = true) => token is HeaderStripCapture operation &&
        ReferenceEquals(_headerStripCapture, operation) && IsCurrentHeaderStripCapture(operation, root) &&
        (!requireCurrentGeometry || TryGetHeaderStripScrollWidth(root, operation.Button, null,
            out bool forward, out double width) && forward == operation.Forward && width == operation.ViewportWidth);

    internal override bool RefreshOwnedPointerOperation(object token, ControlCoordinator root) =>
        token is HeaderStripCapture operation && ReferenceEquals(_headerStripCapture, operation) &&
        IsCurrentHeaderStripCapture(operation, root, currentInputRevision: false) &&
        root.PublishOwnedPointerOperationActiveState(this, operation, operation.Button, operation.PhysicalCapture, active: true);

    internal override bool LeaveOwnedPointerOperation(object token, ControlCoordinator root)
    {
        if (token is not HeaderStripCapture operation ||
            !IsOwnedPointerOperationCurrent(operation, root, requireCurrentGeometry: false)) return false;
        root.SetPointer(double.NegativeInfinity, double.NegativeInfinity);
        bool Current() => IsOwnedPointerOperationCurrent(operation, root, requireCurrentGeometry: false);
        if (!root.SetHoverAtGuarded(double.NegativeInfinity, double.NegativeInfinity, Current)) return false;
        if (operation.Button.IsPressed) operation.Button.Release(activate: false);
        return Current();
    }

    internal override bool MoveOwnedPointerOperation(object token, double x, double y, ControlCoordinator root)
    {
        if (token is not HeaderStripCapture operation ||
            !IsOwnedPointerOperationCurrent(operation, root, requireCurrentGeometry: false)) return false;
        if (!root.TryAdvancePhysicalPointerCaptureInputRevision(this, operation, operation.Button,
            operation.PhysicalCapture, out ControlCoordinator.PhysicalPointerCaptureState nextCapture)) return false;
        operation.PhysicalCapture = nextCapture;
        operation.InputRevision = nextCapture.InputRevision;
        try { root.EnsureCurrentForOwner(); }
        catch (ObjectDisposedException) when (root.IsDisposedForOwner) { return false; }
        if (!IsOwnedPointerOperationCurrent(operation, root) ||
            !TryGetHeaderStripScrollWidth(root, operation.Button, null, out bool forward, out double width) ||
            forward != operation.Forward || width != operation.ViewportWidth) return false;
        root.SetPointer(x, y);
        bool Current() => IsOwnedPointerOperationCurrent(operation, root, requireCurrentGeometry: false);
        if (!root.SetHoverAtGuarded(x, y, Current)) return false;
        bool pressed = root.IsPlacementHit(operation.Button, x, y);
        if (pressed != operation.Button.IsPressed)
        {
            if (pressed) operation.Button.Press(); else operation.Button.Release(activate: false);
        }
        return Current();
    }

    internal override bool TryReserveOwnedPointerRelease(object token, double x, double y,
        ControlCoordinator root, out object? reservation)
    {
        reservation = null;
        if (token is not HeaderStripCapture operation || !ReferenceEquals(_headerStripCapture, operation)) return false;
        if (!IsOwnedPointerOperationCurrent(operation, root, requireCurrentGeometry: false) ||
            !root.IsOwnedPointerOperationReleaseCurrent(this, operation, operation.Button, operation.PhysicalCapture, x, y) ||
            !root.TryAdvancePhysicalPointerCaptureInputRevision(this, operation, operation.Button,
                operation.PhysicalCapture, out ControlCoordinator.PhysicalPointerCaptureState nextCapture))
            return false;
        operation.PhysicalCapture = nextCapture;
        operation.InputRevision = nextCapture.InputRevision;
        reservation = operation;
        return true;
    }

    internal override bool CompleteOwnedPointerRelease(object token, object reservation, double x, double y,
        ControlCoordinator root)
    {
        if (token is not HeaderStripCapture operation || !ReferenceEquals(reservation, operation) ||
            !ReferenceEquals(_headerStripCapture, operation)) return true;
        void CancelIfStillOwned()
        {
            if (ReferenceEquals(_headerStripCapture, operation)) CancelHeaderStripOperation(root, operation);
        }
        if (!IsOwnedPointerOperationCurrent(operation, root)) { CancelIfStillOwned(); return true; }
        bool activate = root.IsPlacementHit(operation.Button, x, y);
        if (activate) RetireHeaderSelectionRequest();
        operation.ExpectedSelectionRequestIdentity = SelectionRequestIdentity;
        operation.Button.Release(activate: false);
        if (!IsOwnedPointerOperationCurrent(operation, root, requireCurrentGeometry: false) ||
            SelectionRequestIdentity != operation.ExpectedSelectionRequestIdentity) { CancelIfStillOwned(); return true; }
        try { root.EnsureCurrentForOwner(); }
        catch (ObjectDisposedException) when (root.IsDisposedForOwner) { CancelIfStillOwned(); return true; }
        if (!IsOwnedPointerOperationCurrent(operation, root) ||
            SelectionRequestIdentity != operation.ExpectedSelectionRequestIdentity ||
            !TryGetHeaderStripScrollWidth(root, operation.Button, null, out bool forward, out double width) ||
            forward != operation.Forward || width != operation.ViewportWidth || !root.IsPlacementHit(operation.Button, x, y))
        { CancelIfStillOwned(); return true; }

        if (!RetireHeaderStripCapture(operation) ||
            !root.TryRetirePhysicalPointerCapture(this, operation, operation.Button, operation.PhysicalCapture,
                out ControlCoordinator.MenuInputState retiredState)) return true;
        bool RetiredCurrent() => root.IsRetiredPhysicalPointerGrantCurrent(operation.PhysicalCapture, retiredState) &&
            !IsDisposed && AttachmentVersion == operation.OwnerAttachment &&
            SelectionRequestIdentity == operation.ExpectedSelectionRequestIdentity &&
            operation.Button.AttachmentVersion == operation.ButtonAttachment &&
            operation.Viewport.AttachmentVersion == operation.ViewportAttachment;
        if (!root.PublishOwnedPointerOperationRetiredState(this, operation, operation.Button,
            operation.PhysicalCapture, retiredState) || !RetiredCurrent()) return true;
        if (!root.SetActivePathGuarded(null, RetiredCurrent)) return true;
        try { root.EnsureCurrentForOwner(); }
        catch (ObjectDisposedException) when (root.IsDisposedForOwner) { return true; }
        if (!activate || !RetiredCurrent() || !root.IsCurrentTabViewHeaderAncestry(operation.Ancestry) ||
            !IsHeaderStripButtonInputEligible(root, operation.Button) ||
            !TryGetHeaderStripScrollWidth(root, operation.Button, null, out forward, out width) ||
            forward != operation.Forward || width != operation.ViewportWidth) return true;
        ScrollHeaderStrip(operation.Button, operation.Forward, operation.ViewportWidth);
        return true;
    }

    internal override bool ReconcileOwnedPointerOperation(object token, BlockLayoutResult? candidate,
        bool afterLayout, bool validatePointerOwnerGeometry, ControlCoordinator root)
    {
        if (token is HeaderStripCapture strip && ReferenceEquals(strip.Owner, this))
        {
            if (!IsCurrentHeaderStripCapture(strip, root)) return false;
            if (afterLayout && !root.IsPointerOperationTargetVisibleInCandidate(strip.Button)) return false;
            return !validatePointerOwnerGeometry || TryGetHeaderStripScrollWidth(root, strip.Button, candidate,
                out bool forward, out double width) && forward == strip.Forward && width == strip.ViewportWidth;
        }
        if (token is not HeaderGesture gesture || !ReferenceEquals(gesture.Owner, this) ||
            !IsCurrentHeaderGesture(gesture) ||
            !root.IsCurrentOwnedControlInput(this, gesture, gesture.Header, gesture.HeaderAttachment)) return false;
        return _reorderPress is not { } reorder || ReferenceEquals(reorder.Header, gesture.Header) &&
            IsCurrentReorderPress(root, reorder, candidate, validatePointerOwnerGeometry);
    }

    internal override bool CancelOwnedPointerOperation(object token, ControlCoordinator root,
        bool reconciliation)
    {
        if (token is HeaderStripCapture strip && ReferenceEquals(strip.Owner, this))
            return CancelHeaderStripOperation(root, strip);
        if (token is HeaderGesture gesture && ReferenceEquals(gesture.Owner, this))
            return CancelHeaderGestureInput(root, gesture, reconciliation);
        return false;
    }
    internal PageRemovalFocusReceipt? ActivePageRemovalFocusReceipt => _pageRemovalFocusReceipt;
    internal bool CaptureHeaderSelectionRepairReceipt(HeaderSelectionRepairReceipt receipt)
    {
        if (IsDisposed || _headerSelectionRepairReceipt is not null || !ReferenceEquals(receipt.Request.Owner, this)) return false;
        _headerSelectionRepairReceipt = receipt;
        return true;
    }
    internal bool TryCreateHeaderSelectionRepairReceipt(HeaderSelectionRequest request, out HeaderSelectionRepairReceipt? receipt)
    {
        receipt = null;
        if (IsDisposed || !ReferenceEquals(request.Owner, this) ||
            !IsHeaderSelectionRequestCurrent(request.Identity) || request.SelectionRevision != SelectionRevision ||
            request.Index != SelectedIndex || request.PriorFocus is null || request.PriorFocus.IsDisposed ||
            request.PriorFocus.AttachmentVersion != request.PriorFocusAttachment)
            return false;
        receipt = new(request, request.InputRevision, request.InputOwner, request.InteractionGeneration,
            request.KeyboardFocusRevision, request.PriorFocus, request.PriorFocusAttachment,
            request.KeyboardFocused, TransitionInProgress: false, Complete: false);
        return true;
    }
    internal bool AdvanceHeaderSelectionRepairReceipt(HeaderSelectionRepairReceipt expected, HeaderSelectionRepairReceipt next)
    {
        if (!ReferenceEquals(_headerSelectionRepairReceipt, expected) || !ReferenceEquals(next.Request.Owner, this)) return false;
        _headerSelectionRepairReceipt = next;
        return true;
    }
    internal bool RetireHeaderSelectionRepairReceipt(HeaderSelectionRepairReceipt expected)
    {
        if (!ReferenceEquals(_headerSelectionRepairReceipt, expected)) return false;
        _headerSelectionRepairReceipt = null;
        return true;
    }
    internal bool IsCurrentHeaderSelectionRequest(HeaderSelectionRequest request)
    {
        if (!IsCurrentHeaderSelectionRequestStructure(request)) return false;
        if (_headerSelectionRepairReceipt is { TransitionInProgress: true } repairing &&
            IsSameHeaderSelectionRequest(repairing.Request, request)) return false;
        if (request.Coordinator.IsCurrentTabHeaderSelectionFocusBaseline(request)) return true;
        return _headerSelectionRepairReceipt is { Complete: true } receipt &&
            IsSameHeaderSelectionRequest(receipt.Request, request) && IsCurrentHeaderSelectionRepairReceipt(receipt);
    }
    internal bool IsCurrentHeaderSelectionRevealRequest(HeaderSelectionRequest request) =>
        request.Intent == HeaderRevealIntent.RevealOnly && IsCurrentHeaderSelectionRequest(request);
    internal HeaderSelectionRequest? CaptureHeaderSelectionRequest(Button header, int index, long revision,
        long identity, HeaderRevealIntent intent, UiRoot root, ControlCoordinator coordinator,
        TypeAheadAncestorStamp[] ancestry, Control? priorFocus, long focusRevision, bool keyboardFocused,
        long inputRevision, int inputOwner, long interactionGeneration)
    {
        if (IsDisposed || !ReferenceEquals(_selectionCoordinator, coordinator) || !ReferenceEquals(_selectionRoot, root) ||
            !IsHeaderSelectionRequestCurrent(identity) || SelectionRevision != revision || SelectedIndex != index ||
            (uint)index >= (uint)PageCount || !ReferenceEquals(_headersByPage![index], header) || header.IsDisposed ||
            !header.IsAttached || !TryGetOwnedHeaderIndex(header, out TabView owner, out int currentIndex) ||
            !ReferenceEquals(owner, this) || currentIndex != index) return null;
        return new(identity, this, header, index, revision, AttachmentVersion, header.AttachmentVersion,
            coordinator, root, root.AttachmentVersion, ancestry, priorFocus, priorFocus?.AttachmentVersion ?? 0,
            focusRevision, keyboardFocused, inputRevision, inputOwner, interactionGeneration, intent, Ready: false);
    }
    internal bool TryGetHeaderFocusAfterReveal(HeaderSelectionRequest request, out Button? header)
    {
        header = null;
        if (request.Intent != HeaderRevealIntent.RevealThenFocus || !request.KeyboardFocused ||
            !IsCurrentHeaderSelectionRequest(request)) return false;
        header = request.Header;
        return true;
    }
    internal bool IsCurrentHeaderSelectionRequestStructure(HeaderSelectionRequest request) =>
        ReferenceEquals(request.Owner, this) && !IsDisposed && !request.Header.IsDisposed && !request.Root.IsDisposed &&
        request.OwnerAttachment == AttachmentVersion && request.Header.IsAttached &&
        request.Header.AttachmentVersion == request.HeaderAttachment && IsHeaderSelectionRequestCurrent(request.Identity) &&
        SelectedIndex == request.Index && SelectionRevision == request.SelectionRevision &&
        TryGetOwnedHeaderIndex(request.Header, out TabView owner, out int currentIndex) &&
        ReferenceEquals(owner, this) && currentIndex == request.Index &&
        request.Coordinator.IsCurrentTabHeaderSelectionRequestRoot(request);
    internal static bool IsSameHeaderSelectionRequest(HeaderSelectionRequest original, HeaderSelectionRequest current) =>
        ReferenceEquals(original.Owner, current.Owner) && original.Identity == current.Identity &&
        ReferenceEquals(original.Header, current.Header) && original.Index == current.Index &&
        original.SelectionRevision == current.SelectionRevision && original.OwnerAttachment == current.OwnerAttachment &&
        original.HeaderAttachment == current.HeaderAttachment && ReferenceEquals(original.Coordinator, current.Coordinator) &&
        ReferenceEquals(original.Root, current.Root) && original.RootAttachment == current.RootAttachment &&
        ReferenceEquals(original.Ancestry, current.Ancestry) && ReferenceEquals(original.PriorFocus, current.PriorFocus) &&
        original.PriorFocusAttachment == current.PriorFocusAttachment && original.KeyboardFocusRevision == current.KeyboardFocusRevision &&
        original.KeyboardFocused == current.KeyboardFocused && original.InputRevision == current.InputRevision &&
        original.InputOwner == current.InputOwner && original.InteractionGeneration == current.InteractionGeneration &&
        original.Intent == current.Intent;
    internal bool IsCurrentHeaderSelectionRepairReceipt(HeaderSelectionRepairReceipt receipt) =>
        receipt.Complete && IsCurrentHeaderSelectionRequestStructure(receipt.Request) && !receipt.TransitionInProgress &&
        ReferenceEquals(_headerSelectionRepairReceipt, receipt) &&
        ReferenceEquals(receipt.Request.Coordinator.CurrentFocusedControl, receipt.FocusedControl) &&
        (receipt.FocusedControl is null || !receipt.FocusedControl.IsDisposed && receipt.FocusedControl.IsAttached &&
         receipt.FocusedControl.AttachmentVersion == receipt.FocusedAttachment) &&
        receipt.Request.Coordinator.IsCurrentFocusOwnerState(receipt.FocusedControl, receipt.FocusedAttachment,
            receipt.FocusRevision, receipt.KeyboardFocused, receipt.InputRevision, receipt.InputOwner,
            receipt.InteractionGeneration);
    internal bool IsCurrentHeaderSelectionRepairBaseline(HeaderSelectionRepairReceipt receipt) =>
        !receipt.Complete && !receipt.TransitionInProgress && IsCurrentHeaderSelectionRequestStructure(receipt.Request) &&
        ReferenceEquals(_headerSelectionRepairReceipt, receipt) && IsHeaderSelectionRequestCurrent(receipt.Request.Identity) &&
        ReferenceEquals(receipt.Request.PriorFocus, receipt.FocusedControl) &&
        ReferenceEquals(receipt.Request.Coordinator.CurrentFocusedControl, receipt.FocusedControl) &&
        receipt.FocusedAttachment == receipt.Request.PriorFocusAttachment &&
        receipt.Request.Coordinator.IsCurrentFocusOwnerBaseline(receipt.FocusRevision, receipt.KeyboardFocused,
            receipt.InputRevision, receipt.InputOwner, receipt.InteractionGeneration);
    internal bool IsCurrentHeaderSelectionRepairState(HeaderSelectionRepairReceipt receipt) =>
        IsCurrentHeaderSelectionRequestStructure(receipt.Request) &&
        ReferenceEquals(_headerSelectionRepairReceipt, receipt) &&
        ReferenceEquals(receipt.Request.Coordinator.CurrentFocusedControl, receipt.FocusedControl) &&
        (receipt.FocusedControl is null || !receipt.FocusedControl.IsDisposed && receipt.FocusedControl.IsAttached &&
         receipt.FocusedControl.AttachmentVersion == receipt.FocusedAttachment) &&
        receipt.Request.Coordinator.IsCurrentFocusOwnerState(receipt.FocusedControl, receipt.FocusedAttachment,
            receipt.FocusRevision, receipt.KeyboardFocused, receipt.InputRevision, receipt.InputOwner,
            receipt.InteractionGeneration);
    internal bool TryGetSelectedHeaderFocusTarget(out Button? header)
    {
        header = null;
        if (IsDisposed || (uint)SelectedIndex >= (uint)PageCount) return false;
        header = _headersByPage![SelectedIndex];
        return !header.IsDisposed && TryGetOwnedHeaderIndex(header, out TabView owner, out int index) &&
            ReferenceEquals(owner, this) && index == SelectedIndex;
    }

    internal bool TryGetHiddenPageFocusFallback(Control priorFocus,
        out HeaderSelectionRepairReceipt? selectionRepair, out Button? header)
    {
        selectionRepair = _headerSelectionRepairReceipt is { } receipt &&
            ReferenceEquals(receipt.Request.PriorFocus, priorFocus) ? receipt : null;
        header = null;
        if (selectionRepair is not null)
        {
            if (!IsCurrentHeaderSelectionRepairBaseline(selectionRepair)) return false;
            header = selectionRepair.Request.Header;
            return true;
        }
        return TryGetSelectedHeaderFocusTarget(out header);
    }

    internal void PrepareHeaderSelectionRepair(Control? focusedControl)
    {
        bool focusedWithinHiddenPage = focusedControl is not null && OwnsHiddenPageNode(focusedControl);
        if (_headerSelectionRepairReceipt is { } existing)
        {
            if (existing.TransitionInProgress) return;
            if (IsCurrentHeaderSelectionRepairBaseline(existing) || IsCurrentHeaderSelectionRepairReceipt(existing)) return;
            RetireHeaderSelectionRepairReceipt(existing);
        }
        if (!focusedWithinHiddenPage || focusedControl is null || focusedControl.IsDisposed ||
            _pendingHeaderReveal is not { } request || !ReferenceEquals(request.Owner, this) ||
            !ReferenceEquals(request.PriorFocus, focusedControl) || !IsCurrentHeaderSelectionRequest(request)) return;
        if (TryCreateHeaderSelectionRepairReceipt(request, out HeaderSelectionRepairReceipt? receipt) && receipt is not null)
            CaptureHeaderSelectionRepairReceipt(receipt);
    }

    internal bool ReconcileHiddenPageFocus(ControlCoordinator root, bool cancellationAlreadyCompleted = false)
    {
        Control? focusedBeforeCancellation = root.FocusedControlForOwner;
        if (focusedBeforeCancellation is null || !OwnsHiddenPageNode(focusedBeforeCancellation)) return true;

        long ownerAttachmentVersion = AttachmentVersion;
        long focusedAttachmentVersion = focusedBeforeCancellation.AttachmentVersion;
        bool cancelled = cancellationAlreadyCompleted ||
            CancelInputDuringHeaderSelectionRepair(() => root.CancelInputForOwner(reconciliation: true));
        if (!cancelled || root.IsDisposedForOwner) return false;
        if (IsDisposed || AttachmentVersion != ownerAttachmentVersion || !root.IsTabViewInRoot(this) ||
            focusedBeforeCancellation.IsDisposed || focusedBeforeCancellation.AttachmentVersion != focusedAttachmentVersion) return false;
        if (!ReferenceEquals(root.FocusedControlForOwner, focusedBeforeCancellation) ||
            !OwnsHiddenPageNode(focusedBeforeCancellation)) return false;

        if (!TryGetHiddenPageFocusFallback(focusedBeforeCancellation,
            out HeaderSelectionRepairReceipt? selectionRepair, out Button? selectedHeaderTarget)) return false;
        Button selectedHeader = selectedHeaderTarget!;
        long headerAttachmentVersion = selectedHeader.AttachmentVersion;
        if (!selectedHeader.IsDisposed && selectedHeader.AttachmentVersion == headerAttachmentVersion &&
            root.IsTabViewInRoot(this) && root.IsTabHeaderFocusTargetCurrent(selectedHeader))
        {
            if (selectionRepair is not null)
                CompleteHeaderSelectionFocusRepair(selectionRepair,
                    header => !root.IsDisposedForOwner && !header.IsDisposed && header.IsAttached &&
                        root.IsTabViewInRoot(this) && root.IsTabHeaderFocusTargetCurrent(header) &&
                        !TabView.IsNodeInHiddenPage(root, header),
                    (header, authority) => root.TrySetFocusedControlFromOwner(header, static () => true,
                        () => !IsDisposed && AttachmentVersion == ownerAttachmentVersion &&
                            !header.IsDisposed && header.AttachmentVersion == headerAttachmentVersion &&
                            root.IsTabViewInRoot(this) && root.IsTabHeaderFocusTargetCurrent(header) &&
                            !TabView.IsNodeInHiddenPage(root, header),
                        ControlCoordinator.NumericFocusDisposition.Preserve, targetAuthority: authority));
            else
                root.TrySetFocusedControlFromOwner(selectedHeader, static () => true,
                    () => !IsDisposed && AttachmentVersion == ownerAttachmentVersion &&
                        !selectedHeader.IsDisposed && selectedHeader.AttachmentVersion == headerAttachmentVersion &&
                        root.IsTabViewInRoot(this) && root.IsTabHeaderFocusTargetCurrent(selectedHeader) &&
                        !TabView.IsNodeInHiddenPage(root, selectedHeader),
                    ControlCoordinator.NumericFocusDisposition.Preserve);
            if (root.IsDisposedForOwner) return false;
            if (ReferenceEquals(root.FocusedControlForOwner, selectedHeader) &&
                (selectedHeader.IsDisposed || selectedHeader.AttachmentVersion != headerAttachmentVersion ||
                 !selectedHeader.IsAttached || !root.IsTabViewInRoot(this) ||
                 !TryGetOwnedHeaderIndex(selectedHeader, out TabView focusedOwner, out int focusedIndex) ||
                 !ReferenceEquals(focusedOwner, this) || focusedIndex != SelectedIndex))
                root.TrySetFocusedControlFromOwner(null, static () => true, static () => true,
                    ControlCoordinator.NumericFocusDisposition.Cancel);
            if (root.IsDisposedForOwner) return false;
        }
        return !IsDisposed && AttachmentVersion == ownerAttachmentVersion && root.IsTabViewInRoot(this);
    }

    private bool RetireHeaderStripCapture(HeaderStripCapture expected)
    {
        if (!ReferenceEquals(_headerStripCapture, expected)) return false;
        _headerStripCapture = null;
        return true;
    }
    private bool IsCurrentHeaderStripCapture(HeaderStripCapture capture, ControlCoordinator root,
        bool currentInputRevision = true) =>
        ReferenceEquals(capture.Owner, this) && ReferenceEquals(_headerStripCapture, capture) &&
        !IsDisposed && !capture.Button.IsDisposed && !capture.Viewport.IsDisposed &&
        OwnerThreadId == root.OwnerThreadId && capture.OwnerAttachment == AttachmentVersion &&
        capture.ButtonAttachment == capture.Button.AttachmentVersion &&
        capture.ViewportAttachment == capture.Viewport.AttachmentVersion && OwnsHeaderStripButton(capture.Button) &&
        TryGetHeaderViewport(capture.Viewport, out _) && SelectedIndex == capture.SelectedIndex &&
        SelectionRevision == capture.SelectionRevision && SelectionRequestIdentity == capture.ExpectedSelectionRequestIdentity &&
        ReferenceEquals(root.FocusedControlForOwner, capture.PriorFocus) &&
        (capture.PriorFocus is null || !capture.PriorFocus.IsDisposed &&
            capture.PriorFocus.AttachmentVersion == capture.PriorFocusAttachment) &&
        root.KeyboardFocusRevisionForOwner == capture.FocusRevision &&
        root.InteractionGenerationForOwner == capture.InteractionGeneration &&
        (!currentInputRevision || root.InputRevisionForOwner == capture.InputRevision) &&
        root.IsCurrentTabViewHeaderAncestry(capture.Ancestry) &&
        root.IsCurrentPhysicalPointerCapture(this, capture, capture.Button, capture.PhysicalCapture);

    private bool TryGetHeaderStripScrollWidth(ControlCoordinator root, Button button, BlockLayoutResult? candidate,
        out bool forward, out double width)
    {
        forward = false;
        width = 0;
        return root.TryGetPointerOperationLayout(this, button, candidate, out BlockLayoutResult layout) &&
            TryGetHeaderStripScrollWidth(button, layout, out forward, out width);
    }

    private bool CancelHeaderStripOperation(ControlCoordinator root, HeaderStripCapture capture)
    {
        if (!ReferenceEquals(_headerStripCapture, capture)) return false;
        if (!RetireHeaderStripCapture(capture)) return false;
        if (!root.TryRetirePhysicalPointerCapture(this, capture, capture.Button, capture.PhysicalCapture,
            out ControlCoordinator.MenuInputState retiredState, advanceInputRevision: true)) return true;
        bool Current() => !IsDisposed && AttachmentVersion == capture.OwnerAttachment &&
            !capture.Button.IsDisposed && capture.Button.AttachmentVersion == capture.ButtonAttachment &&
            !capture.Viewport.IsDisposed && capture.Viewport.AttachmentVersion == capture.ViewportAttachment &&
            root.IsRetiredPhysicalPointerGrantCurrent(capture.PhysicalCapture, retiredState);
        bool stateCurrent = root.PublishOwnedPointerOperationRetiredState(this, capture, capture.Button,
            capture.PhysicalCapture, retiredState);
        if (!stateCurrent || !Current() || !root.ReleaseRetiredContentPointerCapture(retiredState) || !Current()) return true;
        if (!root.SetActivePathGuarded(null, Current)) return true;
        capture.Button.Cancel();
        return Current();
    }
    private bool CancelHeaderGestureInput(ControlCoordinator root, HeaderGesture gesture, bool reconciliation)
    {
        if (_headerGesture is not null && !ReferenceEquals(_headerGesture, gesture) ||
            !root.IsCurrentOwnedControlInput(this, gesture, gesture.Header, gesture.HeaderAttachment)) return false;
        ReorderPress? press = _reorderPress is { } currentPress && ReferenceEquals(currentPress.Header, gesture.Header)
            ? currentPress : null;
        if (_reorderPress is not null && press is null) return false;
        ReorderPress? cuePress = press is not null && ReferenceEquals(_transferTargetPress, press)
            ? _transferTargetPress : null;
        TabView? cueTarget = cuePress is null ? null : _transferTarget;
        TabViewDockLink? cueLink = cuePress is null ? null : _transferTargetLink;
        if (ReferenceEquals(_headerGesture, gesture) && !RetireHeaderGesture(gesture)) return false;
        if (press is not null && !RetireReorderPress(press)) return false;
        bool retiredCue = cuePress is not null && RetireTransferTarget(cuePress, cueTarget, cueLink);
        if (cuePress is not null && !retiredCue) return false;
        if (!root.TryRetireOwnedControlInput(this, gesture, gesture.Header, gesture.HeaderAttachment,
            out var retirement)) return false;

        bool Current() => !IsDisposed && AttachmentVersion == gesture.OwnerAttachment &&
            !gesture.Header.IsDisposed && gesture.Header.AttachmentVersion == gesture.HeaderAttachment &&
            _headerGesture is null && _reorderPress is null && _headerStripCapture is null &&
            _transferTargetPress is null && _transferTarget is null && _transferTargetLink is null &&
            root.IsCurrentOwnedControlInputRetirement(retirement);
        if (retiredCue)
        {
            NotifyChanged(UiChangeKind.Paint);
            if (!Current()) return false;
        }
        if (press is not null && !root.ReleaseOwnedButtonAfterCancellation(retirement, gesture.Header)) return false;
        if (!Current() || !root.SetActivePathGuarded(null, Current)) return false;
        return root.CancelOwnedButtonAfterCancellation(retirement, gesture.Header, reconciliation);
    }
    internal bool CaptureHeaderGesture(HeaderGesture gesture)
    {
        if (IsDisposed || _headerGesture is not null || !ReferenceEquals(gesture.Owner, this)) return false;
        _headerGesture = gesture;
        return true;
    }
    internal bool RetireHeaderGesture(HeaderGesture expected)
    {
        if (!ReferenceEquals(_headerGesture, expected)) return false;
        _headerGesture = null;
        return true;
    }
    internal bool CaptureReorderPress(ReorderPress press)
    {
        if (IsDisposed || _reorderPress is not null || !ReferenceEquals(press.Owner, this)) return false;
        _reorderPress = press;
        return true;
    }
    internal bool UpdateReorderDragState(ReorderPress press, double x, double y, out bool dragStarted)
    {
        dragStarted = false;
        if (!ReferenceEquals(_reorderPress, press) || !double.IsFinite(x) || !double.IsFinite(y)) return false;
        if (!press.Dragged && Math.Max(Math.Abs(x - press.PressX), Math.Abs(y - press.PressY)) > 4)
        {
            press.Dragged = true;
            dragStarted = true;
        }
        return true;
    }

    internal override FocusReconciliationResult ReconcileFocus(FocusReconciliationStage stage,
        ControlCoordinator root, object operation, bool afterLayout)
    {
        if (operation is long removalIdentity)
        {
            PageRemovalFocusReceipt? pageRemoval = _pageRemovalFocusReceipt;
            if (pageRemoval?.Identity != removalIdentity)
                return FocusReconciliationResult.Superseded;
            if (stage == FocusReconciliationStage.ReconcileBeforeRetirement)
                return ReconcilePageRemovalFocus(afterLayout: false,
                    header => !root.IsDisposedForOwner && !header.IsDisposed && header.IsAttached &&
                        root.IsTabHeaderFocusTargetCurrent(header),
                    (target, authority) => root.TrySetFocusedControlFromOwner(target, static () => true,
                        static () => true, ControlCoordinator.NumericFocusDisposition.Cancel,
                        targetAuthority: authority)) && IsFocusReconciliationOperationCurrent(operation)
                    ? FocusReconciliationResult.PreserveExactFocus : FocusReconciliationResult.Superseded;
            if (stage == FocusReconciliationStage.PublishAfterPlacement)
            {
                bool current = ReconcilePageRemovalFocus(afterLayout: true,
                    header => !root.IsDisposedForOwner && !header.IsDisposed && header.IsAttached &&
                        root.IsTabHeaderFocusTargetCurrent(header),
                    (target, authority) => root.TrySetFocusedControlFromOwner(target, static () => true,
                        static () => true, ControlCoordinator.NumericFocusDisposition.Cancel,
                        targetAuthority: authority));
                return current ? FocusReconciliationResult.Continue : FocusReconciliationResult.Superseded;
            }
            return FocusReconciliationResult.Continue;
        }
        return FocusReconciliationResult.Continue;
    }

    internal override FocusReconciliationResult ReconcileOrdinaryFocusIntent(ControlCoordinator root, Control source,
        long sourceAttachment, ControlCoordinator.MenuInputState passAuthority, bool afterLayout,
        bool inputCancellationCompleted)
    {
        if (IsDisposed || source.IsDisposed || !ReferenceEquals(root.FocusedControlForOwner, source) ||
            root.FocusedAttachmentVersion != sourceAttachment || !root.IsFocusContinuationCurrent(passAuthority))
            return FocusReconciliationResult.Superseded;
        if (source.IsDisposed || !OwnsHiddenPageNode(source)) return FocusReconciliationResult.Continue;
        if (!ReconcileHiddenPageFocus(root, inputCancellationCompleted)) return FocusReconciliationResult.Superseded;
        if (root.IsDisposedForOwner) return FocusReconciliationResult.Superseded;
        if (ReferenceEquals(root.FocusedControlForOwner, source) && source.AttachmentVersion == sourceAttachment &&
            _headerSelectionRepairReceipt is { } repair && IsCurrentHeaderSelectionRepairBaseline(repair))
            return FocusReconciliationResult.PreserveExactFocus;
        return FocusReconciliationResult.Continue;
    }

    internal override FocusInputCancellationResult CancelInputForOrdinaryFocusIntent(ControlCoordinator root,
        Control source, long sourceAttachment, Action cancelInput)
    {
        if (IsDisposed || !ReferenceEquals(root.FocusedControlForOwner, source) ||
            root.FocusedAttachmentVersion != sourceAttachment || !OwnsHiddenPageNode(source))
            return FocusInputCancellationResult.NotApplicable;
        bool invoked = false;
        bool completed = CancelInputDuringHeaderSelectionRepair(() => { invoked = true; cancelInput(); });
        return invoked && completed && !root.IsDisposedForOwner &&
            ReferenceEquals(root.FocusedControlForOwner, source) && root.FocusedAttachmentVersion == sourceAttachment
            ? FocusInputCancellationResult.Completed : FocusInputCancellationResult.Superseded;
    }

    internal override FocusReconciliationResult PrepareOrdinaryFocusIntent(ControlCoordinator root, Control source,
        long sourceAttachment, ControlCoordinator.MenuInputState passAuthority)
    {
        if (IsDisposed || source.IsDisposed || source.AttachmentVersion != sourceAttachment ||
            !ReferenceEquals(root.FocusedControlForOwner, source) || root.FocusedAttachmentVersion != sourceAttachment ||
            !root.IsFocusContinuationCurrent(passAuthority)) return FocusReconciliationResult.Superseded;
        if (OwnsHiddenPageNode(source)) PrepareHeaderSelectionRepair(source);
        return root.IsFocusContinuationCurrent(passAuthority) && ReferenceEquals(root.FocusedControlForOwner, source)
            ? FocusReconciliationResult.Continue : FocusReconciliationResult.Superseded;
    }

    internal override bool OwnsFocusReconciliationSource(Control source) =>
        source is Button button && ReferenceEquals(button.CollectionOwner, this) ||
        base.OwnsFocusReconciliationSource(source) || OwnsHiddenPageNode(source);

    internal override bool IsFocusReconciliationOperationCurrent(object operation) => operation switch
    {
        long removalIdentity => _pageRemovalFocusReceipt is { } removal && removal.Identity == removalIdentity &&
            IsPageRemovalFocusBaseline(removal),
        _ => false
    };

    internal override void ClearFocusReconciliationOperation(object operation)
    {
        if (operation is long removalIdentity && _pageRemovalFocusReceipt is { } removal && removal.Identity == removalIdentity)
            RetirePageRemovalFocusReceipt(removal);
        if (ReferenceEquals(_pageRemovalFocusOperation, operation)) _pageRemovalFocusOperation = null;
    }

    internal override FocusInputCancellationResult CancelInputForFocusReconciliation(ControlCoordinator root,
        object operation, Action cancelInput)
    {
        if (operation is long removalIdentity)
        {
            if (_pageRemovalFocusReceipt is not { } removal || removal.Identity != removalIdentity)
                return FocusInputCancellationResult.NotApplicable;
            bool invoked = false;
            bool completed = CancelInputDuringPageRemoval(removal, () => { invoked = true; cancelInput(); });
            return invoked && completed && _pageRemovalFocusReceipt is { } current &&
                current.Identity == removalIdentity && IsPageRemovalFocusBaseline(current)
                ? FocusInputCancellationResult.Completed : FocusInputCancellationResult.Superseded;
        }
        return FocusInputCancellationResult.NotApplicable;
    }
    internal bool RetireReorderPress(ReorderPress expected)
    {
        if (!ReferenceEquals(_reorderPress, expected)) return false;
        _reorderPress = null;
        return true;
    }
    internal bool ProposeTransferTarget(ReorderPress press, TabView target)
    {
        if (!ReferenceEquals(_reorderPress, press) || !press.Dragged || !ReferenceEquals(_linkedTransferPeer, target) ||
            press.Link is not { } link || !ReferenceEquals(_dockLink, link) ||
            !ReferenceEquals(target._dockLink, link)) return false;
        _transferTarget = target;
        _transferTargetLink = link;
        _transferTargetPress = press;
        return true;
    }
    internal bool RetireTransferTarget(ReorderPress? expectedPress, TabView? expectedTarget, TabViewDockLink? expectedLink)
    {
        if (!ReferenceEquals(_transferTargetPress, expectedPress) || !ReferenceEquals(_transferTarget, expectedTarget) ||
            !ReferenceEquals(_transferTargetLink, expectedLink)) return false;
        _transferTarget = null;
        _transferTargetLink = null;
        _transferTargetPress = null;
        return true;
    }
    internal bool AdvancePageRemovalFocusReceipt(PageRemovalFocusReceipt expected, PageRemovalFocusReceipt next)
    {
        if (!ReferenceEquals(_pageRemovalFocusReceipt, expected) || !ReferenceEquals(next.Owner, this)) return false;
        _pageRemovalFocusReceipt = next;
        return true;
    }
    internal bool RetirePageRemovalFocusReceipt(PageRemovalFocusReceipt expected)
    {
        if (!ReferenceEquals(_pageRemovalFocusReceipt, expected)) return false;
        _pageRemovalFocusReceipt = null;
        if (_pageRemovalFocusOperation is long identity && identity == expected.Identity)
            _pageRemovalFocusOperation = null;
        return true;
    }
    internal bool IsCurrentPageRemovalFocusReceipt(PageRemovalFocusReceipt receipt, bool checkInput)
    {
        ControlCoordinator? coordinator = _selectionCoordinator;
        if (coordinator is null) return false;
        bool headerCurrent = receipt.Header.AttachmentVersion == unchecked(receipt.HeaderAttachment + 1) &&
            (receipt.Header.IsDisposed || receipt.Header.Parent is null);
        bool closeButtonCurrent = receipt.CloseButton.AttachmentVersion == unchecked(receipt.CloseButtonAttachment + 1) &&
            (receipt.CloseButton.IsDisposed || receipt.CloseButton.Parent is null);
        bool priorFocusCurrent = ReferenceEquals(coordinator.CurrentFocusedControl, receipt.PriorFocus) &&
            (ReferenceEquals(receipt.PriorFocus, receipt.Header) || ReferenceEquals(receipt.PriorFocus, receipt.CloseButton) ? receipt.PriorFocus.IsDisposed :
                !receipt.PriorFocus.IsDisposed && receipt.PriorFocus.OwnerThreadId is null &&
                receipt.PriorFocus.AttachmentVersion == unchecked(receipt.PriorFocusAttachment + 1));
        return ReferenceEquals(receipt.Owner, this) && _pageRemovalFocusReceipt?.Identity == receipt.Identity && !IsDisposed && !receipt.Root.IsDisposed &&
            ReferenceEquals(receipt.Root, _selectionRoot) &&
            AttachmentVersion == receipt.OwnerAttachment && receipt.Root.AttachmentVersion == receipt.RootAttachment &&
            coordinator.OwnerThreadId == OwnerThreadId && coordinator.IsTabViewInRoot(this) && !_pageMutation && SelectionRevision == receipt.SelectionRevision &&
            StructureRevision == receipt.StructureRevision && !receipt.Page.IsDisposed &&
            receipt.Page.AttachmentVersion == unchecked(receipt.PageAttachment + 1) && receipt.Page.Parent is null &&
            headerCurrent && closeButtonCurrent && coordinator.KeyboardFocusRevision == receipt.FocusRevision && priorFocusCurrent &&
            (!checkInput || coordinator.InputRevision == receipt.InputRevision &&
                coordinator.CurrentInputOwner == receipt.InputOwner && coordinator.InteractionGeneration == receipt.InteractionGeneration);
    }
    private bool IsCurrentPageRemovalFocusTransition(PageRemovalFocusReceipt receipt, int targetIndex,
        Button? selectedHeader, long selectedHeaderAttachment, Control? target, Func<Button, bool> isHeaderEligible)
    {
        ControlCoordinator? coordinator = _selectionCoordinator;
        if (coordinator is null || !ReferenceEquals(_pageRemovalFocusReceipt, receipt) || !receipt.TransitionInProgress ||
            IsDisposed || receipt.Root.IsDisposed || !ReferenceEquals(receipt.Root, _selectionRoot) ||
            coordinator.OwnerThreadId != OwnerThreadId || AttachmentVersion != receipt.OwnerAttachment ||
            receipt.Root.AttachmentVersion != receipt.RootAttachment || !coordinator.IsTabViewInRoot(this) ||
            SelectionRevision != receipt.SelectionRevision || StructureRevision != receipt.StructureRevision ||
            SelectedIndex != targetIndex || receipt.Page.IsDisposed ||
            receipt.Page.AttachmentVersion != unchecked(receipt.PageAttachment + 1) || receipt.Page.Parent is not null ||
            receipt.Header.AttachmentVersion != unchecked(receipt.HeaderAttachment + 1) ||
            (!receipt.Header.IsDisposed && receipt.Header.Parent is not null) ||
            receipt.CloseButton.AttachmentVersion != unchecked(receipt.CloseButtonAttachment + 1) ||
            (!receipt.CloseButton.IsDisposed && receipt.CloseButton.Parent is not null)) return false;
        if (selectedHeader is null) return target is null && targetIndex == -1 && PageCount == 0;
        bool selectedHeaderCurrent = (uint)targetIndex < (uint)PageCount &&
            ReferenceEquals(_headersByPage![targetIndex], selectedHeader) && !selectedHeader.IsDisposed &&
            selectedHeader.AttachmentVersion == selectedHeaderAttachment;
        return selectedHeaderCurrent && (target is null || ReferenceEquals(target, selectedHeader) && isHeaderEligible(selectedHeader));
    }
    internal bool ReconcilePageRemovalFocus(bool afterLayout, Func<Button, bool> isHeaderEligible,
        Func<Control?, Func<bool>, bool> setFocus)
    {
        ArgumentNullException.ThrowIfNull(isHeaderEligible);
        ArgumentNullException.ThrowIfNull(setFocus);
        PageRemovalFocusReceipt? receipt = _pageRemovalFocusReceipt;
        if (receipt is null) return false;
        if (receipt.TransitionInProgress)
            return !IsDisposed && !receipt.Root.IsDisposed && ReferenceEquals(receipt.Root, _selectionRoot);
        bool Baseline() => ReferenceEquals(_pageRemovalFocusReceipt, receipt) &&
            !receipt.Root.IsDisposed && ReferenceEquals(receipt.Root, _selectionRoot) && IsPageRemovalFocusBaseline(receipt);
        if (_pageMutation)
        {
            if (!Baseline()) { RetirePageRemovalFocusReceipt(receipt); return false; }
            return true;
        }
        bool Current() => ReferenceEquals(_pageRemovalFocusReceipt, receipt) &&
            !receipt.Root.IsDisposed && ReferenceEquals(receipt.Root, _selectionRoot) &&
            IsCurrentPageRemovalFocusReceipt(receipt, checkInput: true);
        if (!Current()) { RetirePageRemovalFocusReceipt(receipt); return false; }
        if (!afterLayout) return true;
        if (!TrySelectPageRemovalFocusTarget(receipt, out int targetIndex, out Button? selectedHeader,
            out long selectedHeaderAttachment))
        { RetirePageRemovalFocusReceipt(receipt); return false; }
        Control? target = selectedHeader is not null && isHeaderEligible(selectedHeader) ? selectedHeader : null;
        PageRemovalFocusReceipt transitioning = receipt with { TransitionInProgress = true };
        if (!AdvancePageRemovalFocusReceipt(receipt, transitioning)) return false;
        bool FocusAuthority() => IsCurrentPageRemovalFocusTransition(transitioning, targetIndex,
            selectedHeader, selectedHeaderAttachment, target, isHeaderEligible);
        try { setFocus(target, FocusAuthority); }
        finally
        {
            if (ReferenceEquals(_pageRemovalFocusReceipt, transitioning)) RetirePageRemovalFocusReceipt(transitioning);
        }
        return true;
    }
    internal bool CancelInputDuringPageRemoval(PageRemovalFocusReceipt receipt, Action cancelInput)
    {
        ArgumentNullException.ThrowIfNull(cancelInput);
        if (!ReferenceEquals(_pageRemovalFocusReceipt, receipt) || receipt.TransitionInProgress ||
            !IsPageRemovalFocusBaseline(receipt))
        {
            if (ReferenceEquals(_pageRemovalFocusReceipt, receipt)) RetirePageRemovalFocusReceipt(receipt);
            return false;
        }
        long expectedInput = unchecked(receipt.InputRevision + 1);
        long expectedInteraction = unchecked(receipt.InteractionGeneration +
            (receipt.InputOwner == (int)ControlCoordinator.InputOwner.None ? 0 : 1));
        PageRemovalFocusReceipt transitioning = receipt with { TransitionInProgress = true };
        if (!AdvancePageRemovalFocusReceipt(receipt, transitioning)) return false;
        try { cancelInput(); }
        finally
        {
            bool sameReceipt = ReferenceEquals(_pageRemovalFocusReceipt, transitioning);
            bool phaseAuthority = sameReceipt && (_pageMutation
                ? IsPageRemovalFocusBaseline(receipt, checkInput: false)
                : IsCurrentPageRemovalFocusReceipt(receipt with { TransitionInProgress = false }, checkInput: false));
            ControlCoordinator? coordinator = _selectionCoordinator;
            if (phaseAuthority && coordinator is not null && coordinator.InputRevision == expectedInput &&
                coordinator.HasNoInputOwner && coordinator.InteractionGeneration == expectedInteraction)
                AdvancePageRemovalFocusReceipt(transitioning, receipt with
                { TransitionInProgress = false, InputRevision = expectedInput, InputOwner = coordinator.CurrentInputOwner,
                    InteractionGeneration = expectedInteraction });
            else if (sameReceipt) RetirePageRemovalFocusReceipt(transitioning);
        }
        return true;
    }
    internal bool IsPageRemovalFocusBaseline(PageRemovalFocusReceipt receipt, bool checkInput = true)
    {
        ControlCoordinator? coordinator = _selectionCoordinator;
        if (coordinator is null) return false;
        bool baseline = ReferenceEquals(receipt.Owner, this) && _pageRemovalFocusReceipt?.Identity == receipt.Identity &&
            !IsDisposed && !receipt.Root.IsDisposed &&
            ReferenceEquals(receipt.Root, _selectionRoot) &&
            AttachmentVersion == receipt.OwnerAttachment && receipt.Root.AttachmentVersion == receipt.RootAttachment &&
            coordinator.OwnerThreadId == OwnerThreadId && coordinator.IsTabViewInRoot(this) && coordinator.KeyboardFocusRevision == receipt.FocusRevision &&
            ReferenceEquals(coordinator.CurrentFocusedControl, receipt.PriorFocus) &&
            (ReferenceEquals(receipt.PriorFocus, receipt.Header) || ReferenceEquals(receipt.PriorFocus, receipt.CloseButton) || !receipt.PriorFocus.IsDisposed) &&
            (!checkInput || coordinator.InputRevision == receipt.InputRevision &&
                coordinator.CurrentInputOwner == receipt.InputOwner && coordinator.InteractionGeneration == receipt.InteractionGeneration);
        return baseline && (_pageMutation || IsCurrentPageRemovalFocusReceipt(receipt, checkInput));
    }
    internal bool TrySelectPageRemovalFocusTarget(PageRemovalFocusReceipt receipt, out int index, out Button? header, out long headerAttachment)
    {
        index = SelectedIndex;
        header = null;
        headerAttachment = 0;
        if (!ReferenceEquals(receipt.Owner, this) || IsDisposed || receipt.SelectionRevision != SelectionRevision ||
            receipt.StructureRevision != StructureRevision) return false;
        if (index < 0) return PageCount == 0;
        if ((uint)index >= (uint)PageCount) return false;
        header = _headersByPage![index];
        headerAttachment = header.AttachmentVersion;
        return true;
    }
    internal bool TryCreateTransferDrop(TabView target, TabViewDockLink link, int sourceIndex, out TransferDrop drop)
    {
        drop = default;
        if (IsDisposed || target.IsDisposed || !ReferenceEquals(_dockLink, link) || !ReferenceEquals(target._dockLink, link) ||
            !ReferenceEquals(_linkedTransferPeer, target) || !IsLinkedTransferPairAttached(target) ||
            (uint)sourceIndex >= (uint)PageCount || !CanTransferPageTo(target, GetPage(sourceIndex), out _)) return false;
        drop = new(target, target.AttachmentVersion, target.StructureRevision, target.SelectionRevision,
            target.AllowReorderingGeneration, link);
        return true;
    }
    internal bool CompleteTransferDrop(TransferDrop drop, int sourceIndex)
    {
        TabView target = drop.Target;
        if (IsDisposed || target.IsDisposed || !ReferenceEquals(drop.Link, _dockLink) || !ReferenceEquals(drop.Link, target._dockLink) ||
            target.AttachmentVersion != drop.TargetAttachment || target.StructureRevision != drop.TargetStructureRevision ||
            target.SelectionRevision != drop.TargetSelectionRevision || target.AllowReorderingGeneration != drop.TargetAllowReorderingGeneration ||
            !ReferenceEquals(_linkedTransferPeer, target) || !IsLinkedTransferPairAttached(target) ||
            (uint)sourceIndex >= (uint)PageCount || !CanTransferPageTo(target, GetPage(sourceIndex), out _)) return false;
        TransferPageTo(target, sourceIndex);
        return true;
    }
    internal bool CompleteLocalReorder(ReorderPress press, int targetIndex, double x, LogicalBounds visibleHeader)
    {
        if (IsDisposed || press.Owner != this || !_allowReordering || _pageMutation ||
            AttachmentVersion != press.OwnerAttachment || _structureRevision != press.StructureRevision ||
            _closeVisibilityGeneration != press.CloseVisibilityGeneration || _allowReorderingGeneration != press.AllowReorderingGeneration ||
            !TryGetOwnedHeaderIndex(press.Header, out TabView owner, out int currentSource) || !ReferenceEquals(owner, this) ||
            press.Header.IsDisposed || press.Header.AttachmentVersion != press.HeaderAttachment ||
            currentSource != press.SourceIndex || (uint)targetIndex >= (uint)PageCount) return false;
        int final = ReorderDestination(currentSource, targetIndex, x, visibleHeader);
        if ((uint)final >= (uint)PageCount || final == currentSource) return false;
        ReorderPage(currentSource, final);
        return true;
    }
    internal bool TryBeginHeaderSelectionRepairTransition(HeaderSelectionRepairReceipt receipt, bool focusHeader,
        long inputRevision, long focusRevision, int inputOwner, long interactionGeneration,
        out HeaderSelectionRepairReceipt next)
    {
        next = receipt;
        if (!ReferenceEquals(_headerSelectionRepairReceipt, receipt) || receipt.TransitionInProgress) return false;
        next = receipt with
        {
            InputRevision = inputRevision,
            FocusRevision = focusRevision,
            FocusedControl = focusHeader ? receipt.Request.Header : receipt.FocusedControl,
            FocusedAttachment = focusHeader ? receipt.Request.HeaderAttachment : receipt.FocusedAttachment,
            InputOwner = inputOwner,
            InteractionGeneration = interactionGeneration,
            TransitionInProgress = true,
            Complete = false
        };
        return true;
    }
    internal bool TryFinishHeaderSelectionRepairTransition(HeaderSelectionRepairReceipt expected, bool complete,
        out HeaderSelectionRepairReceipt next)
    {
        next = expected;
        if (!ReferenceEquals(_headerSelectionRepairReceipt, expected) || !expected.TransitionInProgress) return false;
        next = expected with { TransitionInProgress = false, Complete = complete };
        return true;
    }
    internal bool CancelInputDuringHeaderSelectionRepair(Action cancelInput)
    {
        ArgumentNullException.ThrowIfNull(cancelInput);
        ControlCoordinator? coordinator = _selectionCoordinator;
        HeaderSelectionRepairReceipt? receipt = _headerSelectionRepairReceipt;
        if (receipt is { TransitionInProgress: true }) return false;
        if (receipt is null || !IsCurrentHeaderSelectionRepairBaseline(receipt))
        {
            if (receipt is not null && ReferenceEquals(_headerSelectionRepairReceipt, receipt))
                RetireHeaderSelectionRepairReceipt(receipt);
            cancelInput();
            return coordinator is not null && !coordinator.IsDisposedForOwner;
        }
        if (!TryBeginHeaderSelectionRepairTransition(receipt, focusHeader: false,
            unchecked(receipt.InputRevision + 1), receipt.FocusRevision, (int)ControlCoordinator.InputOwner.None,
            unchecked(receipt.InteractionGeneration +
                (receipt.InputOwner == (int)ControlCoordinator.InputOwner.None ? 0 : 1)), out HeaderSelectionRepairReceipt expected) ||
            !AdvanceHeaderSelectionRepairReceipt(receipt, expected)) return false;
        try
        {
            cancelInput();
            if (ReferenceEquals(_headerSelectionRepairReceipt, expected) && IsCurrentHeaderSelectionRepairState(expected))
            {
                if (!TryFinishHeaderSelectionRepairTransition(expected, complete: false, out HeaderSelectionRepairReceipt settled) ||
                    !AdvanceHeaderSelectionRepairReceipt(expected, settled)) return false;
                return IsCurrentHeaderSelectionRepairBaseline(settled);
            }
            return false;
        }
        finally
        {
            if (ReferenceEquals(_headerSelectionRepairReceipt, expected)) RetireHeaderSelectionRepairReceipt(expected);
        }
    }
    internal bool CompleteHeaderSelectionFocusRepair(HeaderSelectionRepairReceipt receipt,
        Func<Button, bool> isHeaderEligible, Func<Button, Func<bool>, bool> setFocus)
    {
        ArgumentNullException.ThrowIfNull(isHeaderEligible);
        ArgumentNullException.ThrowIfNull(setFocus);
        if (receipt.TransitionInProgress || !IsCurrentHeaderSelectionRepairBaseline(receipt)) return false;
        HeaderSelectionRequest request = receipt.Request;
        Button header = request.Header;
        if (!isHeaderEligible(header)) return false;
        if (!TryBeginHeaderSelectionRepairTransition(receipt, focusHeader: true,
            unchecked(receipt.InputRevision + 1), unchecked(receipt.FocusRevision + 1), (int)ControlCoordinator.InputOwner.None,
            receipt.InteractionGeneration, out HeaderSelectionRepairReceipt expected) ||
            !AdvanceHeaderSelectionRepairReceipt(receipt, expected)) return false;
        bool TargetAuthorityCurrent() => ReferenceEquals(_headerSelectionRepairReceipt, expected) &&
            expected.TransitionInProgress && IsCurrentHeaderSelectionRequestStructure(request) &&
            IsHeaderSelectionRequestCurrent(request.Identity);
        try
        {
            bool focused = setFocus(header, TargetAuthorityCurrent);
            if (!focused || !ReferenceEquals(_headerSelectionRepairReceipt, expected) ||
                !IsCurrentHeaderSelectionRepairState(expected) || !IsCurrentHeaderSelectionRequestStructure(request)) return false;
            if (!TryFinishHeaderSelectionRepairTransition(expected, complete: true, out HeaderSelectionRepairReceipt completed)) return false;
            ControlCoordinator? coordinator = _selectionCoordinator;
            if (!ReferenceEquals(_headerSelectionRepairReceipt, expected) || coordinator is null ||
                !ReferenceEquals(coordinator.CurrentFocusedControl, header) ||
                coordinator.InputRevision != completed.InputRevision || coordinator.KeyboardFocusRevision != completed.FocusRevision ||
                coordinator.InteractionGeneration != completed.InteractionGeneration ||
                !AdvanceHeaderSelectionRepairReceipt(expected, completed)) return false;
            return IsCurrentHeaderSelectionRepairReceipt(completed);
        }
        finally
        {
            if (ReferenceEquals(_headerSelectionRepairReceipt, expected)) RetireHeaderSelectionRepairReceipt(expected);
        }
    }
    internal bool TryCreateReorderPress(Button header, double x, double y, double scrollOffset,
        long interactionGeneration, ControlCoordinator.DisableRevisionStamp ownerDisableStamp,
        ControlCoordinator.DisableRevisionStamp headerDisableStamp, TabViewDockLink? transferLink, out ReorderPress? press)
    {
        press = null;
        if (IsDisposed || header.IsDisposed || _loadingPhase != LoadingPhase.Ready || _pageMutation ||
            !TryGetOwnedHeaderIndex(header, out TabView owner, out int index) || !ReferenceEquals(owner, this) ||
            !_allowReordering && transferLink is null) return false;
        press = new(this, header, index, x, y, AttachmentVersion, header.AttachmentVersion, _structureRevision,
            _closeVisibilityGeneration, _allowReorderingGeneration, scrollOffset, interactionGeneration,
            ownerDisableStamp, headerDisableStamp, transferLink);
        return true;
    }

    internal bool TryCreateReorderPress(ControlCoordinator coordinator, Button header, double x, double y,
        out ReorderPress? press)
    {
        press = null;
        if (!TryGetOwnedHeaderIndex(header, out TabView owner, out _) || !ReferenceEquals(owner, this)) return false;
        bool localReorderAllowed = _allowReordering;
        TabViewDockLink? transferLink = null;
        TabView? transferPeer = null;
        if (_dockLink is { } candidateLink && _linkedTransferPeer is { } candidatePeer &&
            ReferenceEquals(candidatePeer._dockLink, candidateLink) && IsLinkedTransferPairAttached(candidatePeer))
        {
            transferLink = candidateLink;
            transferPeer = candidatePeer;
        }
        bool transferCurrentlyPossible = transferPeer is not null &&
            coordinator.AreTabViewDockEndpointsEligible(this, transferPeer) &&
            coordinator.IsTabViewTransferEndpointEligible(this) && coordinator.IsTabViewTransferEndpointEligible(transferPeer);
        if ((!localReorderAllowed && !transferCurrentlyPossible) || !IsEnabled ||
            !TryGetVisibleHeaderBounds(coordinator, header, candidate: null, out LogicalBounds visible) ||
            !visible.Contains(x, y) || !coordinator.IsPointerTargetHit(header, x, y) ||
            _headerViewport is not { } viewport) return false;
        double scrollOffset = viewport.ScrollOffsetXForLayout;
        return TryCreateReorderPress(header, x, y, scrollOffset, coordinator.InteractionGeneration,
            ControlCoordinator.CaptureUiElementDisableRevisionStamp(this), coordinator.CaptureDisableRevisionStampForOwner(header),
            transferLink, out press);
    }

    internal bool IsCurrentReorderPress(ControlCoordinator coordinator, ReorderPress press,
        BlockLayoutResult? candidate = null, bool validatePointerOwnerGeometry = true)
    {
        bool localReorderStillEligible = _allowReordering;
        bool transferStillEligible = TryGetCurrentTransferPeer(press, out TabView peer) &&
            coordinator.AreTabViewDockEndpointsEligible(this, peer) &&
            coordinator.IsTabViewTransferEndpointEligible(this) && coordinator.IsTabViewTransferEndpointEligible(peer);
        return (localReorderStillEligible || transferStillEligible) && IsCurrentReorderPress(press) &&
            (!validatePointerOwnerGeometry || IsCurrentReorderGeometry(coordinator, press, candidate));
    }

    internal bool IsOriginalReorderCapture(ControlCoordinator coordinator, ReorderPress press)
    {
        HeaderGesture? gesture = _headerGesture;
        return ReferenceEquals(_reorderPress, press) && gesture is { IsCloseButton: false } &&
            ReferenceEquals(gesture.Owner, this) && ReferenceEquals(gesture.Header, press.Header) &&
            coordinator.InteractionGenerationForOwner == press.InteractionGeneration &&
            IsCurrentHeaderGesture(gesture) && coordinator.IsCurrentOwnedControlInput(this, gesture,
                press.Header, press.HeaderAttachment);
    }

    internal bool IsCurrentTransferTarget(ControlCoordinator coordinator, TabView target, ReorderPress press) =>
        ReferenceEquals(_transferTargetPress, press) && ReferenceEquals(_transferTarget, target) &&
        ReferenceEquals(_transferTargetLink, press.Link) && IsCurrentTransferTarget(target, press) &&
        IsCurrentReorderPress(coordinator, press) && coordinator.AreTabViewDockEndpointsEligible(this, target) &&
        coordinator.IsTabViewTransferEndpointEligible(this) && coordinator.IsTabViewTransferEndpointEligible(target);

    private bool TryGetCurrentTransferPeer(ReorderPress press, out TabView peer)
    {
        peer = null!;
        if (press.Link is not { } link || !ReferenceEquals(_dockLink, link) ||
            _linkedTransferPeer is not { IsDisposed: false } currentPeer ||
            !ReferenceEquals(currentPeer._dockLink, link) || !IsLinkedTransferPairAttached(currentPeer)) return false;
        peer = currentPeer;
        return true;
    }

    internal bool HandleReorderPointerMoved(ControlCoordinator coordinator, ReorderPress press, double x, double y)
    {
        if (!IsOriginalReorderCapture(coordinator, press)) { RetireStaleReorderPress(press); return true; }
        if (!IsCurrentReorderPress(coordinator, press)) { coordinator.CancelInput(reconciliation: true); return true; }
        if (!UpdateReorderDragState(press, x, y, out bool dragStarted)) { coordinator.CancelInput(reconciliation: true); return true; }
        if (dragStarted)
        {
            press.Header.Release(activate: false);
            if (!IsOriginalReorderCapture(coordinator, press)) { RetireStaleReorderPress(press); return true; }
        }
        if (press.Dragged && press.Link is not null)
        {
            if (TryGetTransferDropTarget(coordinator, press, x, y, out TransferDrop transferDrop))
                SetTransferTarget(press, transferDrop.Target);
            else SetTransferTarget(press, null);
        }
        return false;
    }

    internal bool HandleReorderPointerReleased(ControlCoordinator coordinator, ReorderPress press, double x, double y,
        ControlCoordinator.DisableRevisionStamp? releaseDisableStamp)
    {
        if (!IsOriginalReorderCapture(coordinator, press)) { RetireStaleReorderPress(press); return true; }
        if (!IsCurrentReorderPress(coordinator, press)) { coordinator.CancelInput(reconciliation: true); return true; }
        if (!UpdateReorderDragState(press, x, y, out bool dragStarted)) { coordinator.CancelInput(reconciliation: true); return true; }
        if (dragStarted)
        {
            press.Header.Release(activate: false);
            if (!IsOriginalReorderCapture(coordinator, press)) { RetireStaleReorderPress(press); return true; }
        }
        if (press.Dragged)
        {
            CompleteReorderPress(coordinator, press, x, y);
            return true;
        }
        CompleteHeaderGestureRelease(coordinator, gesture: _headerGesture, activate: true,
            releaseOwner: ControlCoordinator.InputOwner.Mouse, releaseX: x, releaseY: y,
            disableStamp: releaseDisableStamp);
        return true;
    }

    internal void RetireTransferTargetForLink(TabViewDockLink link)
    {
        if (ReferenceEquals(_transferTargetLink, link) &&
            RetireTransferTarget(_transferTargetPress, _transferTarget, link)) NotifyChanged(UiChangeKind.Paint);
    }

    internal bool TryGetTransferDropTarget(ControlCoordinator coordinator, ReorderPress press, double x, double y,
        out TransferDrop drop)
    {
        drop = default;
        if (!double.IsFinite(x) || !double.IsFinite(y) || !ReferenceEquals(press.Owner, this) ||
            press.Link is not { } link ||
            !TryGetCurrentTransferPeer(press, out TabView target) || !coordinator.AreTabViewDockEndpointsEligible(this, target) ||
            !coordinator.IsTabViewTransferEndpointEligible(this) || !coordinator.IsTabViewTransferEndpointEligible(target) ||
            target._headerViewport is not { IsDisposed: false } viewport ||
            target._headerStrip is not { IsDisposed: false } strip ||
            !target.TryGetOwnedHeaderLayoutParts(strip, out _, out _, out _, out _, out _, out _) ||
            !target.TryGetVisibleStripBounds(coordinator, candidate: null, out LogicalBounds visible) ||
            !visible.Contains(x, y) || !coordinator.TryGetPointerHit(x, y, out Control? hit) ||
            hit is not null && (!IsWithin(strip, hit) || !coordinator.IsTabViewTransferEndpointEligible(hit))) return false;
        return TryCreateTransferDrop(target, link, press.SourceIndex, out drop);
    }

    private bool TryGetVisibleStripBounds(ControlCoordinator coordinator, BlockLayoutResult? candidate,
        out LogicalBounds visible)
    {
        visible = default;
        if (_headerStrip is not { IsDisposed: false } strip || _headerViewport is not { IsDisposed: false } viewport ||
            !TryGetOwnedHeaderLayoutParts(strip, out _, out _, out _, out _, out _, out _) ||
            !coordinator.TryGetLayoutPlacementForOwner(strip, candidate, out LayoutBox stripBox, out LogicalBounds stripClip) ||
            !coordinator.TryGetLayoutPlacementForOwner(viewport, candidate, out LayoutBox viewportBox, out LogicalBounds viewportClip)) return false;
        visible = IntersectTabBounds(stripBox.BorderBox, stripClip);
        visible = IntersectTabBounds(visible, viewportBox.BorderBox);
        visible = IntersectTabBounds(visible, viewportClip);
        if (coordinator.HasHostViewportForOwner)
            visible = IntersectTabBounds(visible, coordinator.HostViewportForOwner);
        return HasPositiveFiniteBounds(visible);
    }

    internal bool IsCurrentTransferCue(ControlCoordinator coordinator, TabView target)
    {
        return _reorderPress is { Dragged: true, Link: { } link } press &&
            ReferenceEquals(_transferTargetPress, press) && ReferenceEquals(_transferTarget, target) &&
            ReferenceEquals(_transferTargetLink, link) && TryGetCurrentTransferPeer(press, out TabView peer) &&
            ReferenceEquals(target, peer) &&
            IsCurrentTransferTarget(coordinator, target, press);
    }

    internal CapturedControl? CaptureTransferCue(ControlCoordinator coordinator, BlockLayoutResult layout,
        bool hasHostViewport, LogicalBounds hostViewport, bool pointerInside, double pointerX, double pointerY)
    {
        VerifyOwnerThread();
        if (IsDisposed || _transferCueAppearance is not { IsDisposed: false } cueStyle ||
            _headerStrip is not { IsDisposed: false } strip || _headerViewport is not { IsDisposed: false } viewport ||
            !ReferenceEquals(cueStyle.Parent, strip) || !TryGetOwnedHeaderLayoutParts(strip, out _, out _, out _, out _, out _, out _) ||
            !coordinator.TryGetLayoutPlacementForOwner(strip, layout, out LayoutBox stripBox, out LogicalBounds stripClip) ||
            !coordinator.TryGetLayoutPlacementForOwner(viewport, layout, out LayoutBox viewportBox, out LogicalBounds viewportClip) ||
            !pointerInside || !double.IsFinite(pointerX) || !double.IsFinite(pointerY) ||
            _linkedTransferPeer is not { IsDisposed: false } source || !source.IsCurrentTransferCue(coordinator, this)) return null;

        LogicalBounds visible = IntersectTransferCueBounds(
            IntersectTransferCueBounds(IntersectTransferCueBounds(stripBox.BorderBox, viewportBox.BorderBox), stripClip), viewportClip);
        LogicalBounds clip = IntersectTransferCueBounds(stripClip, viewportClip);
        if (hasHostViewport)
        {
            visible = IntersectTransferCueBounds(visible, hostViewport);
            clip = IntersectTransferCueBounds(clip, hostViewport);
        }
        if (!HasPositiveFiniteBounds(visible) || !visible.Contains(pointerX, pointerY) ||
            !HasPositiveFiniteBounds(clip)) return null;

        LayoutLength width = cueStyle.TryGetEffectiveStyle(LayoutProperties.BorderBottomWidth, out EffectiveStyle<LayoutLength> effectiveWidth)
            ? effectiveWidth.Value : FrameworkStyleDefaults.TabTransferCueBorderBottomWidth.Value.Value;
        LayoutBorderStyle borderStyle = cueStyle.TryGetEffectiveStyle(LayoutProperties.BorderBottomStyle, out EffectiveStyle<LayoutBorderStyle> effectiveStyle)
            ? effectiveStyle.Value : FrameworkStyleDefaults.TabTransferCueBorderBottomStyle.Value.Value;
        RgbaColor foreground = cueStyle.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> effectiveForeground)
            ? effectiveForeground.Value : StyleProperties.Color.InitialValue;
        RgbaColor borderColour = cueStyle.TryGetEffectiveStyle(LayoutProperties.BorderBottomColor, out EffectiveStyle<RgbaColor?> effectiveColour)
            ? effectiveColour.Value ?? foreground : FrameworkStyleDefaults.TabTransferCueBorderBottomColor.Value.Value ?? foreground;
        if (borderStyle != LayoutBorderStyle.Solid || width.Kind != LayoutLengthKind.Pixels ||
            !double.IsFinite(width.Value) || width.Value <= 0) return null;

        double thickness = Math.Min(width.Value, viewportBox.BorderBox.Height);
        LogicalBounds cue = new(viewportBox.BorderBox.X, viewportBox.BorderBox.Bottom - thickness,
            viewportBox.BorderBox.Width, thickness);
        if (!HasPositiveFiniteBounds(cue) || !HasPositiveFiniteBounds(IntersectTransferCueBounds(cue, clip)) ||
            !source.IsCurrentTransferCue(coordinator, this)) return null;
        var decoration = new CapturedBoxDecoration(borderColour,
            new CapturedBorderEdge(0, null), new CapturedBorderEdge(0, null),
            new CapturedBorderEdge(0, null), new CapturedBorderEdge(0, null));
        return new CapturedControl(null, cue, default, decoration, false, clip);
    }

    private static LogicalBounds IntersectTransferCueBounds(LogicalBounds a, LogicalBounds b)
    {
        double left = Math.Max(a.X, b.X), top = Math.Max(a.Y, b.Y);
        double right = Math.Min(a.Right, b.Right), bottom = Math.Min(a.Bottom, b.Bottom);
        return new LogicalBounds(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
    }

    internal void RetireStaleReorderPress(ReorderPress press)
    {
        RetireReorderPress(press);
        SetTransferTarget(press, null);
    }

    private void SetTransferTarget(ReorderPress press, TabView? target)
    {
        if (target is not null)
        {
            if (ReferenceEquals(_transferTarget, target) && ReferenceEquals(_transferTargetPress, press)) return;
            if (!ProposeTransferTarget(press, target)) return;
        }
        else if (!RetireTransferTarget(press, _transferTarget, _transferTargetLink)) return;
        NotifyChanged(UiChangeKind.Paint);
    }

    private bool TryGetVisibleReorderHeader(ControlCoordinator coordinator, Button header, out int index,
        out LogicalBounds visible)
    {
        index = -1;
        visible = default;
        return _allowReordering && TryGetOwnedHeaderIndex(header, out TabView owner, out index) &&
            ReferenceEquals(owner, this) && TryGetVisibleHeaderBounds(coordinator, header, candidate: null, out visible);
    }

    private bool TryGetVisibleHeaderBounds(ControlCoordinator coordinator, Button header, BlockLayoutResult? candidate,
        out LogicalBounds visible)
    {
        visible = default;
        if (!coordinator.IsPointerOperationOwnerEligible(this, header) ||
            !TryGetOwnedHeaderIndex(header, out TabView owner, out _) || !ReferenceEquals(owner, this) ||
            _headerStrip is not { IsDisposed: false } strip || _headerViewport is not { IsDisposed: false } viewport ||
            !TryGetHeaderViewport(viewport, out _) ||
            !coordinator.TryGetLayoutPlacementForOwner(header, candidate, out LayoutBox headerBox, out LogicalBounds headerClip) ||
            !coordinator.TryGetLayoutPlacementForOwner(strip, candidate, out LayoutBox stripBox, out LogicalBounds stripClip) ||
            !coordinator.TryGetLayoutPlacementForOwner(viewport, candidate, out LayoutBox viewportBox, out LogicalBounds viewportClip)) return false;
        visible = IntersectTabBounds(headerBox.BorderBox, headerClip);
        visible = IntersectTabBounds(visible, stripBox.BorderBox);
        visible = IntersectTabBounds(visible, stripClip);
        visible = IntersectTabBounds(visible, viewportBox.BorderBox);
        visible = IntersectTabBounds(visible, viewportClip);
        if (coordinator.HasHostViewportForOwner)
            visible = IntersectTabBounds(visible, coordinator.HostViewportForOwner);
        return HasPositiveFiniteBounds(visible);
    }

    private bool IsCurrentReorderGeometry(ControlCoordinator coordinator, ReorderPress press, BlockLayoutResult? candidate)
    {
        if (!coordinator.IsPointerOperationOwnerEligible(this, press.Header) ||
            _headerViewport is not { } viewport || viewport.ScrollOffsetXForLayout != press.ScrollOffset ||
            candidate is not null && !coordinator.IsPointerOperationTargetVisibleInCandidate(press.Header)) return false;
        return TryGetVisibleHeaderBounds(coordinator, press.Header, candidate, out _);
    }

    private void CompleteReorderPress(ControlCoordinator coordinator, ReorderPress press, double x, double y)
    {
        bool transferPressCurrentAtEntry = IsOriginalReorderCapture(coordinator, press) && IsCurrentReorderPress(coordinator, press);
        TabView? transferTargetAtEntry = _transferTarget;
        TabViewDockLink? transferTargetLinkAtEntry = _transferTargetLink;
        ReorderPress? transferTargetPressAtEntry = _transferTargetPress;
        TransferDrop? transferEndpointAtEntry = null;
        if (transferPressCurrentAtEntry && press.Link is { } entryLink &&
            TryGetCurrentTransferPeer(press, out TabView entryPeer) &&
            coordinator.AreTabViewDockEndpointsEligible(this, entryPeer))
            transferEndpointAtEntry = new(entryPeer, entryPeer.AttachmentVersion, entryPeer.StructureRevision,
                entryPeer.SelectionRevision, entryPeer.AllowReorderingGeneration, entryLink);

        Button? dropHeader = null;
        int dropIndex = -1;
        ControlCoordinator.DisableRevisionStamp? dropHeaderDisableStamp = null;
        if (IsOriginalReorderCapture(coordinator, press) && IsCurrentReorderPress(coordinator, press) &&
            coordinator.TryGetPointerHit(x, y, out Control? hit) && hit is Button target &&
            TryGetVisibleReorderHeader(coordinator, target, out int targetIndex, out LogicalBounds targetVisible) &&
            coordinator.IsPointerOperationOwnerEligible(this, target) && targetVisible.Contains(x, y))
        {
            dropHeader = target;
            dropIndex = targetIndex;
            dropHeaderDisableStamp = coordinator.CaptureDisableRevisionStampForOwner(target);
        }

        HeaderGesture? gesture = _headerGesture;
        bool retiringCue = ReferenceEquals(transferTargetPressAtEntry, press);
        if (retiringCue && !RetireTransferTarget(transferTargetPressAtEntry, transferTargetAtEntry, transferTargetLinkAtEntry))
        { coordinator.CancelInput(reconciliation: true); return; }
        RetireReorderPress(press);
        if (gesture is not null) RetireHeaderGesture(gesture);
        ControlCoordinator.OwnedPointerInputRetirement retirement = default;
        // Retire exact root input before clearing the path; later actions still require focus continuity.
        if (gesture is not null) coordinator.TryRetireOwnedControlInput(this, gesture, press.Header,
            press.HeaderAttachment, out retirement);
        bool RetiredCleanupStillCurrent() => ReferenceEquals(retirement.Before.Coordinator, coordinator) && !IsDisposed &&
            AttachmentVersion == press.OwnerAttachment && coordinator.IsTabViewInRoot(this) &&
            coordinator.IsCurrentOwnedControlInputRetirementTarget(retirement);
        bool RetiredInputStillCurrent() => RetiredCleanupStillCurrent() &&
            coordinator.IsCurrentOwnedControlInputRetirement(retirement);
        if (!RetiredCleanupStillCurrent() || !coordinator.SetActivePathGuarded(null, RetiredCleanupStillCurrent)) return;
        if (retiringCue)
        {
            NotifyChanged(UiChangeKind.Paint);
            if (!RetiredCleanupStillCurrent()) return;
        }

        TransferDrop? transferDrop = null;
        if (transferPressCurrentAtEntry && RetiredInputStillCurrent() && _transferTarget is null &&
            _transferTargetLink is null && _transferTargetPress is null && press.Link is { } link &&
            TryGetCurrentTransferPeer(press, out TabView peer) && !IsDisposed && !peer.IsDisposed &&
            coordinator.AreTabViewDockEndpointsEligible(this, peer) &&
            coordinator.IsTabViewTransferEndpointEligible(this) && coordinator.IsTabViewTransferEndpointEligible(peer) &&
            press.OwnerDisableStamp.IsCurrent && AttachmentVersion == press.OwnerAttachment &&
            StructureRevision == press.StructureRevision && CloseVisibilityGeneration == press.CloseVisibilityGeneration &&
            AllowReorderingGeneration == press.AllowReorderingGeneration && HeaderViewport is { } sourceViewport &&
            sourceViewport.ScrollOffsetXForLayout == press.ScrollOffset && !press.Header.IsDisposed &&
            press.Header.AttachmentVersion == press.HeaderAttachment && coordinator.IsPointerOperationOwnerEligible(this, press.Header) &&
            press.HeaderDisableStamp.IsCurrent && TryGetOwnedHeaderIndex(press.Header, out TabView currentSourceOwner, out int currentSourceIndex) &&
            ReferenceEquals(currentSourceOwner, this) && currentSourceIndex == press.SourceIndex &&
            TryGetTransferDropTarget(coordinator, press, x, y, out TransferDrop validatedTransferDrop) &&
            transferEndpointAtEntry is { } expectedTransferEndpoint && validatedTransferDrop == expectedTransferEndpoint &&
            ReferenceEquals(validatedTransferDrop.Target, peer) && ReferenceEquals(validatedTransferDrop.Link, link))
            transferDrop = validatedTransferDrop;

        if (RetiredInputStillCurrent() && transferDrop is { } transfer)
        {
            CompleteTransferDrop(transfer, press.SourceIndex);
            return;
        }
        if (RetiredInputStillCurrent() && dropHeader is not null && !IsDisposed &&
            _allowReordering && IsEnabled && press.OwnerDisableStamp.IsCurrent && !press.Header.IsDisposed &&
            coordinator.IsPointerOperationOwnerEligible(this, press.Header) && press.HeaderDisableStamp.IsCurrent &&
            !dropHeader.IsDisposed && coordinator.IsPointerOperationOwnerEligible(this, dropHeader) &&
            dropHeaderDisableStamp is { IsCurrent: true } && AttachmentVersion == press.OwnerAttachment &&
            StructureRevision == press.StructureRevision && CloseVisibilityGeneration == press.CloseVisibilityGeneration &&
            AllowReorderingGeneration == press.AllowReorderingGeneration && HeaderViewport is { } viewport &&
            viewport.ScrollOffsetXForLayout == press.ScrollOffset &&
            TryGetOwnedHeaderIndex(press.Header, out TabView currentOwner, out int currentSource) &&
            ReferenceEquals(currentOwner, this) && currentSource == press.SourceIndex &&
            TryGetVisibleReorderHeader(coordinator, dropHeader, out int currentDropIndex, out LogicalBounds currentVisible) &&
            currentDropIndex == dropIndex && currentVisible.Contains(x, y) && coordinator.IsPointerTargetHit(dropHeader, x, y))
            CompleteLocalReorder(press, currentDropIndex, x, currentVisible);
    }

    private static bool IsWithin(UiNode ancestor, UiNode node)
    {
        for (UiNode? current = node; current is not null; current = current.Parent)
            if (ReferenceEquals(current, ancestor)) return true;
        return false;
    }

    internal bool IsCurrentReorderPress(ReorderPress press) => !IsDisposed && !press.Header.IsDisposed &&
        ReferenceEquals(press.Owner, this) && ReferenceEquals(_reorderPress, press) &&
        AttachmentVersion == press.OwnerAttachment && press.Header.AttachmentVersion == press.HeaderAttachment &&
        _structureRevision == press.StructureRevision && _closeVisibilityGeneration == press.CloseVisibilityGeneration &&
        _allowReorderingGeneration == press.AllowReorderingGeneration && IsEnabled && press.Header.IsEnabled &&
        press.OwnerDisableStamp.IsCurrent && press.HeaderDisableStamp.IsCurrent && TryGetOwnedHeaderIndex(press.Header, out TabView owner, out int index) &&
        ReferenceEquals(owner, this) && index == press.SourceIndex && _headerViewport is { } viewport &&
        viewport.ScrollOffsetXForLayout == press.ScrollOffset;

    internal bool IsCurrentTransferTarget(TabView target, ReorderPress press) =>
        ReferenceEquals(press.Owner, this) && TryGetCurrentTransferPeer(press, out TabView peer) &&
        ReferenceEquals(target, peer);

    internal int ReorderDestination(int sourceIndex, int targetIndex, double x, LogicalBounds visibleHeader)
    {
        int gap = x < visibleHeader.X + visibleHeader.Width / 2 ? targetIndex : targetIndex + 1;
        return gap > sourceIndex ? gap - 1 : gap;
    }

    internal void CapturePageRemovalFocus(UiRoot root, UiElement page, Button header, Button closeButton,
        Control? focusedControl, long focusRevision, long inputRevision, int inputOwner, long interactionGeneration)
    {
        if (_pageRemovalFocusReceipt is not null) return;
        long identity = checked(++_nextPageRemovalFocusReceiptId);
        if (IsDisposed || page.IsDisposed || header.IsDisposed || root.IsDisposed ||
            OwnerThreadId != Environment.CurrentManagedThreadId || focusedControl is null || focusedControl.IsDisposed) return;
        Control focus = focusedControl;
        bool withinPage = false;
        for (UiNode? current = focus; current is not null; current = current.Parent)
            if (ReferenceEquals(current, page)) { withinPage = true; break; }
        if (!withinPage && !ReferenceEquals(focus, header) && !ReferenceEquals(focus, closeButton)) return;
        _pageRemovalFocusReceipt = new(identity, false, this, root, AttachmentVersion, root.AttachmentVersion,
            checked(_selectionRevision + 1), checked(_structureRevision + 1), page, page.AttachmentVersion, header, header.AttachmentVersion,
            closeButton, closeButton.AttachmentVersion, focus, focus.AttachmentVersion, focusRevision, inputRevision, inputOwner, interactionGeneration);
    }
    private void CapturePageRemovalFocusBeforeMutation(UiElement page, Button header, Button closeButton)
    {
        if (_selectionCoordinator is not { } coordinator || _selectionRoot is not { } root ||
            coordinator.IsDisposedForOwner || IsDisposed || page.IsDisposed || header.IsDisposed || closeButton.IsDisposed)
            return;
        if (_pageRemovalFocusReceipt is { } previous)
        {
            if (_pageRemovalFocusOperation is { } previousOperation)
            {
                coordinator.EndPendingFocusRepair(this, previousOperation);
                ClearFocusReconciliationOperation(previousOperation);
            }
            else RetirePageRemovalFocusReceipt(previous);
        }
        ControlCoordinator.MenuInputState state = coordinator.CaptureMenuInputState();
        if (state.Focus is not { IsDisposed: false } focus) return;
        CapturePageRemovalFocus(root, page, header, closeButton, focus, state.FocusRevision,
            state.InputRevision, state.InputOwnerValue, state.InteractionGeneration);
        if (_pageRemovalFocusReceipt is { } receipt)
        {
            object operation = receipt.Identity;
            _pageRemovalFocusOperation = operation;
            coordinator.CapturePendingFocusRepair(this, operation, focus, state.FocusAttachment,
                supersedeCurrent: true);
        }
    }

    internal long SelectionRequestIdentity => _selectionRequestIdentity;
    internal bool IsHeaderSelectionRequestCurrent(long identity) => _selectionRequestIdentity == identity;
    internal bool TakeHeaderSelectionRequest(long identity)
    {
        if (_pendingHeaderReveal?.Identity != identity) return false;
        _pendingHeaderReveal = null;
        return true;
    }
    internal void RetireHeaderSelectionRequest()
    {
        _selectionRequestIdentity = checked(_selectionRequestIdentity + 1);
        _pendingHeaderReveal = null;
    }

    internal void RetireHeaderSelectionRepairForRequest(long identity)
    {
        if (_headerSelectionRepairReceipt is { } receipt && receipt.Request.Identity == identity)
            RetireHeaderSelectionRepairReceipt(receipt);
    }

    internal void RevealPendingHeaderSelection(ControlCoordinator root)
    {
        if (IsDisposed || !ReferenceEquals(_selectionCoordinator, root) ||
            !root.IsTabHeaderRevealProcessingReady || _pendingHeaderReveal is not { Ready: true } request) return;
        if (!IsHeaderSelectionRequestCurrent(request.Identity)) return;
        if (!IsCurrentHeaderSelectionRequest(request))
        {
            if (TakeHeaderSelectionRequest(request.Identity))
            {
                RetireHeaderSelectionRequest();
                RetireHeaderSelectionRepairForRequest(request.Identity);
            }
            return;
        }
        if (!root.TryGetCompletedTabHeaderRevealLayout(out BlockLayoutResult layout)) return;
        UiElement? headerViewport = HeaderViewport;
        if (headerViewport is null || !TryGetHeaderViewport(headerViewport, out _) ||
            !layout.TryGetDisplayBounds(request.Header, out LayoutBox targetBox) ||
            !layout.TryGetDisplayBounds(headerViewport, out LayoutBox viewportBox) ||
            !layout.TryGetScrollState(headerViewport, out var scrollState) || scrollState.ModeX != OverflowMode.Auto ||
            !double.IsFinite(targetBox.BorderBox.X) || !double.IsFinite(targetBox.BorderBox.Y) ||
            !double.IsFinite(targetBox.BorderBox.Width) || targetBox.BorderBox.Width <= 0 ||
            !double.IsFinite(targetBox.BorderBox.Height) || targetBox.BorderBox.Height <= 0 ||
            !double.IsFinite(viewportBox.ContentBox.Width) || viewportBox.ContentBox.Width <= 0 ||
            !double.IsFinite(scrollState.Width) || scrollState.Width <= 0 ||
            !layout.TryGetClip(headerViewport, out LogicalBounds viewportClip) ||
            !double.IsFinite(viewportClip.Width) || viewportClip.Width <= 0 ||
            !double.IsFinite(viewportClip.Height) || viewportClip.Height <= 0) return;
        if (!TakeHeaderSelectionRequest(request.Identity)) return;
        try
        {
            bool IsCurrentRequest() => IsCurrentHeaderSelectionRequest(request);
            if (!root.BringControlIntoView(request.Header, IsCurrentRequest)) return;
            if (!IsCurrentRequest() || !root.TryGetCompletedTabHeaderRevealLayout(out layout) ||
                !layout.TryGetDisplayBounds(request.Header, out targetBox) ||
                !double.IsFinite(targetBox.BorderBox.X) || !double.IsFinite(targetBox.BorderBox.Y) ||
                !double.IsFinite(targetBox.BorderBox.Width) || targetBox.BorderBox.Width <= 0 ||
                !double.IsFinite(targetBox.BorderBox.Height) || targetBox.BorderBox.Height <= 0 ||
                request.Intent == HeaderRevealIntent.RevealThenFocus &&
                    (!layout.TryGetClip(request.Header, out LogicalBounds headerClip) ||
                     !double.IsFinite(headerClip.Width) || headerClip.Width <= 0 ||
                     !double.IsFinite(headerClip.Height) || headerClip.Height <= 0)) return;
            if (!TryGetHeaderFocusAfterReveal(request, out Button? focusHeader) || focusHeader is null ||
                !IsCurrentRequest() || !root.IsTabHeaderFocusTargetCurrent(focusHeader)) return;
            root.FocusTabHeaderSelection(this, request, focusHeader);
        }
        finally { RetireHeaderSelectionRepairForRequest(request.Identity); }
    }

    internal override void BindInputCoordinator(ControlCoordinator coordinator)
    {
        if (ReferenceEquals(_selectionCoordinator, coordinator) && _selectionCoordinatorAttachment == AttachmentVersion) return;
        if (_selectionCoordinator is not null)
            throw new InvalidOperationException("The TabView is already bound to another control coordinator.");
        _selectionCoordinator = coordinator;
        _selectionRoot = coordinator.Root;
        _selectionCoordinatorAttachment = AttachmentVersion;
    }
    internal override void UnbindInputCoordinator(ControlCoordinator coordinator, long attachmentVersion)
    {
        if (!ReferenceEquals(_selectionCoordinator, coordinator) || _selectionCoordinatorAttachment != attachmentVersion) return;
        _selectionCoordinator = null;
        _selectionRoot = null;
        _selectionCoordinatorAttachment = 0;
        RetireHeaderSelectionRequest();
    }
    internal long SelectFromKeyboard(int index) => ApplySelectedIndex(index, HeaderRevealIntent.RevealThenFocus);
    internal void SetHeaderStripButtonEnabled(Button? button, bool enabled)
    {
        if (button is not null && OwnsHeaderStripButton(button) && !button.IsDisposed && button.IsEnabled != enabled)
            button.IsEnabled = enabled;
    }
    internal override bool ParticipatesInPendingInputProcessing => true;
    internal override void ReconcilePendingPartState(ControlCoordinator root) => ReconcileHeaderStripButtonStates(root);
    internal override void RevealPendingInputTarget(ControlCoordinator root) => RevealPendingHeaderSelection(root);

    internal void ReconcileHeaderStripButtonStates(ControlCoordinator coordinator)
    {
        if (!coordinator.IsHeaderStripStateProcessingReady || IsDisposed ||
            !coordinator.IsHeaderStripOwnerEligible(this) ||
            !coordinator.TryGetCompletedTabHeaderRevealLayout(out BlockLayoutResult layout) ||
            !TryGetHeaderOverflowFitWidth(layout, out double fitWidth) ||
            HeaderViewport is not { } viewport || !layout.TryGetScrollState(viewport, out var scroll) ||
            scroll.ModeX != OverflowMode.Auto || !double.IsFinite(scroll.ExtentX) || scroll.ExtentX < 0) return;

        Button? left = PreviousHeaderButton, right = NextHeaderButton;
        bool hasOverflow = scroll.ExtentX > fitWidth + 0.001;
        bool updateLeftVisibility = left is not null && NeedsOverflowButtonVisibilityUpdate(left, hasOverflow);
        bool updateRightVisibility = right is not null && NeedsOverflowButtonVisibilityUpdate(right, hasOverflow);
        bool previous = false, next = false;
        if (hasOverflow)
        {
            previous = left is not null && TryGetHeaderStripScrollWidth(left, layout, out bool leftForward, out _) && !leftForward;
            next = right is not null && TryGetHeaderStripScrollWidth(right, layout, out bool rightForward, out _) && rightForward;
        }
        bool updateLeft = left is not null && left.IsEnabled != previous;
        bool updateRight = right is not null && right.IsEnabled != next;
        if (!updateLeft && !updateRight && !updateLeftVisibility && !updateRightVisibility) return;

        long attachment = AttachmentVersion, selectionRevision = SelectionRevision;
        long requestIdentity = SelectionRequestIdentity, inputRevision = coordinator.HeaderStripInputRevision;
        long focusRevision = coordinator.HeaderStripFocusRevision, interaction = coordinator.HeaderStripInteractionGeneration;
        TypeAheadAncestorStamp[] ancestry = coordinator.CaptureInputFocusAncestry(this);
        bool Current() => !IsDisposed && AttachmentVersion == attachment && SelectedIndex >= -1 &&
            SelectionRevision == selectionRevision && SelectionRequestIdentity == requestIdentity &&
            coordinator.IsCurrentHeaderStripState(this, ancestry, attachment, inputRevision, focusRevision, interaction);

        if (updateLeftVisibility) SetOverflowButtonVisibility(left!, hasOverflow);
        if (updateRightVisibility) SetOverflowButtonVisibility(right!, hasOverflow);
        if ((updateLeftVisibility || updateRightVisibility) && Current())
        {
            // Reflow once after changing both arrows so their new placements are ready in this update.
            coordinator.EnsureCurrentForOwner();
            if (!Current() || !coordinator.IsHeaderStripStateProcessingReady ||
                HeaderViewport is not { } currentViewport ||
                !coordinator.TryGetCompletedTabHeaderRevealLayout(out layout) ||
                !layout.TryGetScrollState(currentViewport, out scroll)) return;
            hasOverflow = scroll.ExtentX > fitWidth + 0.001;
            previous = hasOverflow && left is not null &&
                TryGetHeaderStripScrollWidth(left, layout, out bool leftForward, out _) && !leftForward;
            next = hasOverflow && right is not null &&
                TryGetHeaderStripScrollWidth(right, layout, out bool rightForward, out _) && rightForward;
            updateLeft = left is not null && left.IsEnabled != previous;
            updateRight = right is not null && right.IsEnabled != next;
        }
        if (!Current() || !coordinator.IsHeaderStripStateProcessingReady) return;
        if (updateLeft) SetHeaderStripButtonEnabled(left, previous);
        if (!Current() || !coordinator.IsHeaderStripStateProcessingReady) return;
        if (updateRight) SetHeaderStripButtonEnabled(right, next);
    }

    private bool TryGetHeaderOverflowFitWidth(BlockLayoutResult layout, out double width)
    {
        width = 0;
        if (_headerStrip is not { IsDisposed: false } strip || _headerViewport is not { IsDisposed: false } viewport ||
            !TryGetOwnedHeaderLayoutParts(strip, out _, out UiElement ownedViewport, out _, out _, out _, out _) ||
            !ReferenceEquals(ownedViewport, viewport) || !layout.TryGetScrollState(viewport, out var scroll) ||
            scroll.ModeX != OverflowMode.Auto || !double.IsFinite(scroll.Width) || scroll.Width <= 0 ||
            !double.IsFinite(scroll.ExtentX) || scroll.ExtentX < 0) return false;

        double columnGap = strip.TryGetEffectiveStyle(LayoutProperties.ColumnGap, out EffectiveStyle<double> gapStyle)
            ? gapStyle.Value : LayoutProperties.ColumnGap.InitialValue;
        if (!double.IsFinite(columnGap) || columnGap < 0) return false;
        width = scroll.Width;
        if (_previousHeader is { IsDisposed: false } previous && layout.TryGetDisplayBounds(previous, out LayoutBox previousBox))
            width += previousBox.MarginBox.Width + columnGap;
        if (_nextHeader is { IsDisposed: false } next && layout.TryGetDisplayBounds(next, out LayoutBox nextBox))
            width += nextBox.MarginBox.Width + columnGap;
        return double.IsFinite(width) && width > 0;
    }

    private static void SetOverflowButtonVisibility(Button button, bool hasOverflow)
    {
        if (hasOverflow)
        {
            button.LocalStyle.Clear(LayoutProperties.Display);
            if (button.LocalStyle.TryGet(StyleProperties.Visibility, out VisibilityMode visibility) &&
                visibility == VisibilityMode.Hidden)
                button.LocalStyle.Clear(StyleProperties.Visibility);
        }
        else button.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
    }

    private static bool NeedsOverflowButtonVisibilityUpdate(Button button, bool hasOverflow)
    {
        bool displayNone = button.TryGetEffectiveStyle(LayoutProperties.Display, out EffectiveStyle<LayoutDisplay> display) &&
            display.Value == LayoutDisplay.None;
        bool visibilityHidden = button.TryGetEffectiveStyle(StyleProperties.Visibility, out EffectiveStyle<VisibilityMode> visibility) &&
            visibility.Value == VisibilityMode.Hidden;
        return hasOverflow ? displayNone || visibilityHidden : !displayNone;
    }
    internal bool ScrollHeaderStrip(Button button, bool forward, double viewportWidth)
    {
        if (IsDisposed || button.IsDisposed || _loadingPhase != LoadingPhase.Ready || !OwnsHeaderStripButton(button) ||
            !double.IsFinite(viewportWidth) || viewportWidth <= 0) return false;
        _headerViewport!.ScrollBy(forward ? viewportWidth : -viewportWidth, 0);
        return true;
    }
    internal long SelectionRevision { get { EnsureReady(); VerifyOwnerThread(); return _selectionRevision; } }
    internal long StructureRevision { get { EnsureReady(); VerifyOwnerThread(); return _structureRevision; } }
    internal bool IsPageMutationInProgress => _pageMutation;
    internal UiElement PageWrapper(int index) { EnsureReady(); return _wrappers![index]; }
    internal bool TryGetHeaderIndex(Control control, out int index)
    {
        EnsureReady();
        if (_pageMutation) { index = -1; return false; }
        for (int i = 0; i < _headersByPage!.Length; i++)
            if (ReferenceEquals(_headersByPage[i], control)) { index = i; return true; }
        index = -1;
        return false;
    }
    internal static bool TryGetOwnedHeaderIndex(UiElement element, out TabView owner, out int index)
    {
        if (element is Button { IsDisposed: false } header && header.Parent is UiElement { IsDisposed: false } headerRow &&
            headerRow.Parent is UiElement { IsDisposed: false } viewport && viewport.Parent is UiElement { IsDisposed: false } strip &&
            strip.Parent is TabView { IsDisposed: false } tabs && tabs._loadingPhase == LoadingPhase.Ready && ReferenceEquals(headerRow, tabs._headers) &&
            tabs.TryGetHeaderViewport(viewport, out _) && tabs.TryGetHeaderIndex(header, out index))
        {
            owner = tabs;
            return true;
        }
        owner = null!;
        index = -1;
        return false;
    }
    internal bool OwnsPage(UiNode node, int index)
    {
        EnsureReady();
        for (UiNode? current = node; current is not null; current = current.Parent)
            if (ReferenceEquals(current, _wrappers![index])) return true;
        return false;
    }

    internal bool OwnsHiddenPageNode(UiNode node)
    {
        UiNode? directChild = node;
        while (directChild is not null)
        {
            if (directChild.IsDisposed) return false;
            UiNode? parent = directChild.Parent;
            if (ReferenceEquals(parent, this)) return OwnsHiddenPageChild(directChild);
            directChild = parent;
        }
        return false;
    }

    private bool OwnsHiddenPageChild(UiNode directChild)
    {
        if (IsDisposed || _wrappers is null || (uint)SelectedIndex >= (uint)_wrappers.Length) return false;
        foreach (UiElement wrapper in _wrappers)
            if (ReferenceEquals(wrapper, directChild)) return !ReferenceEquals(wrapper, _wrappers[SelectedIndex]);
        return false;
    }

    internal static bool IsNodeInHiddenPage(ControlCoordinator coordinator, UiNode node)
    {
        if (coordinator.IsDisposedForOwner || node.IsDisposed || node.OwnerThreadId != coordinator.OwnerThreadId) return false;
        UiNode? previousChild = null;
        for (UiNode? current = node; current is not null; current = current.Parent)
        {
            if (current.IsDisposed) return false;
            if (current is TabView tabView && previousChild is not null && tabView.OwnsHiddenPageChild(previousChild) &&
                coordinator.IsTabViewInRoot(tabView)) return true;
            previousChild = current;
        }
        return false;
    }

    /// <summary>Inserts an unattached page and its generated header at an index.</summary>
    /// <param name="index">The zero-based insertion index, from zero through <see cref="PageCount"/>.</param>
    /// <param name="title">The non-blank header title.</param>
    /// <param name="page">The live unattached page to add.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is outside the insertion range.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="page"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The title is blank or the page is disposed, a root, or already attached.</exception>
    /// <exception cref="InvalidOperationException">A page mutation is already in progress.</exception>
    public void InsertPage(int index, string title, UiElement page)
    {
        EnsureReady(); VerifyOwnerThread();
        if (_pageMutation) throw new InvalidOperationException("A page mutation is already in progress.");
        if (string.IsNullOrWhiteSpace(title)) throw new ArgumentException("A tab title cannot be blank.", nameof(title));
        ArgumentNullException.ThrowIfNull(page);
        ValidateNewPage(page);
        if ((uint)index > (uint)_pages!.Length) throw new ArgumentOutOfRangeException(nameof(index));
        ValidateCurrentStructure();
        Button[] currentHeaders = _headersByPage!;
        Button[] currentCloseButtons = _closeButtonsByPage!;
        UiElement[] currentWrappers = _wrappers!;
        UiElement[] currentPages = _pages!;
        UiElement? oldSelectedPage = _committedSelectedPage;
        long committedSelectionRevision = -1;
        long committedStructureRevision = -1;
        long intendedAttachment = AttachmentVersion;
        List<Exception>? errors = null;
        bool failedBeforeAttach = false;
        MutatePageStructure(() =>
        {
            var header = CreateHeader(title);
            var closeButton = CreateCloseButton();
            closeButton.IsTabStop = _showCloseButtons;
            closeButton.LocalStyle.Set(LayoutProperties.Display, _showCloseButtons ? LayoutDisplay.Block : LayoutDisplay.None);
            var wrapper = CreatePageWrapper(false);
            wrapper.AddChild(page);
            Button[] headers = currentHeaders.Take(index).Append(header).Concat(currentHeaders.Skip(index)).ToArray();
            Button[] closeButtons = currentCloseButtons.Take(index).Append(closeButton).Concat(currentCloseButtons.Skip(index)).ToArray();
            UiElement[] wrappers = currentWrappers.Take(index).Append(wrapper).Concat(currentWrappers.Skip(index)).ToArray();
            UiElement[] pages = currentPages.Take(index).Append(page).Concat(currentPages.Skip(index)).ToArray();
            Button[] oldHeaders = currentHeaders; UiElement[] oldWrappers = currentWrappers; UiElement[] oldPages = currentPages;
            int oldSelected = _selectedIndex;
            bool wasEmpty = oldSelected < 0;
            int selected = wasEmpty ? 0 : oldSelected >= index ? oldSelected + 1 : oldSelected;
            PublishStructure(pages, wrappers, headers, closeButtons, selected);
            committedSelectionRevision = _selectionRevision;
            committedStructureRevision = _structureRevision;
            try { _headers!.InsertChild(index * 2, header); } catch (Exception error) { (errors ??= []).Add(error); }
            try { _headers!.InsertChild(index * 2 + 1, closeButton); } catch (Exception error) { (errors ??= []).Add(error); }
            try { InsertWrapper(index, wrapper); } catch (Exception error) { (errors ??= []).Add(error); }
            bool physicallyComplete = !IsDisposed && !header.IsDisposed && !closeButton.IsDisposed && !wrapper.IsDisposed && !page.IsDisposed &&
                ReferenceEquals(header.Parent, _headers) && ReferenceEquals(closeButton.Parent, _headers) && ReferenceEquals(wrapper.Parent, this) && ReferenceEquals(page.Parent, wrapper);
            if (!physicallyComplete)
            {
                failedBeforeAttach = true;
                (errors ??= []).Add(new InvalidOperationException("The page could not be attached to the TabView."));
                try { if (!wrapper.IsDisposed && !page.IsDisposed && ReferenceEquals(page.Parent, wrapper)) wrapper.RemoveChild(page); } catch (Exception error) { (errors ??= []).Add(error); }
                try { if (!IsDisposed && !wrapper.IsDisposed && ReferenceEquals(wrapper.Parent, this)) RemoveChild(wrapper); } catch (Exception error) { (errors ??= []).Add(error); }
                try { if (!IsDisposed && _headers is { IsDisposed: false } row && !header.IsDisposed && ReferenceEquals(header.Parent, row)) row.RemoveChild(header); } catch (Exception error) { (errors ??= []).Add(error); }
                try { if (!IsDisposed && _headers is { IsDisposed: false } row && !closeButton.IsDisposed && ReferenceEquals(closeButton.Parent, row)) row.RemoveChild(closeButton); } catch (Exception error) { (errors ??= []).Add(error); }
                try { if (IsDisposableGeneratedHeader(header)) header.Dispose(); } catch (Exception error) { (errors ??= []).Add(error); }
                try { if (IsDisposableGeneratedHeader(closeButton)) closeButton.Dispose(); } catch (Exception error) { (errors ??= []).Add(error); }
                try { if (!wrapper.IsDisposed && wrapper.Parent is null && wrapper.InternalChildren.Count == 0) wrapper.Dispose(); } catch (Exception error) { (errors ??= []).Add(error); }
                bool restored = !IsDisposed && (header.IsDisposed || !ReferenceEquals(header.Parent, _headers)) &&
                    (closeButton.IsDisposed || !ReferenceEquals(closeButton.Parent, _headers)) &&
                    (wrapper.IsDisposed || !ReferenceEquals(wrapper.Parent, this)) &&
                    (wrapper.IsDisposed || wrapper.InternalChildren.Count == 0) &&
                    _headers is { IsDisposed: false } ownedRow && ownedRow.InternalChildren.SequenceEqual(ComposeHeaderChildren(oldHeaders, currentCloseButtons), ReferenceEqualityComparer.Instance) &&
                    InternalChildren.Skip(1).SequenceEqual(oldWrappers, ReferenceEqualityComparer.Instance) &&
                    OldPageTopologyCurrent(oldPages, oldWrappers);
                if (restored)
                    PublishStructure(oldPages, oldWrappers, oldHeaders, currentCloseButtons, oldSelected);
                else RetireUncommittablePageMutation(committedSelectionRevision, committedStructureRevision, intendedAttachment);
                committedSelectionRevision = -1;
                return;
            }
            _pageMutation = false;
            HeaderSelectionRequest? revealRequest = null;
            if (IsCurrentPageMutation(committedSelectionRevision, committedStructureRevision, intendedAttachment))
                try { revealRequest = CaptureStructuralReveal(committedStructureRevision); }
                catch (Exception error) { (errors ??= []).Add(error); }
            if (IsCurrentPageMutation(committedSelectionRevision, committedStructureRevision, intendedAttachment))
                try { ApplyStructuralStyles(); } catch (Exception error) { (errors ??= []).Add(error); }
            if (IsCurrentPageMutation(committedSelectionRevision, committedStructureRevision, intendedAttachment))
                try { CompleteStructuralReveal(revealRequest, committedStructureRevision); }
                catch (Exception error) { (errors ??= []).Add(error); }
        });
        CommitPageMutation(oldSelectedPage, committedSelectionRevision, committedStructureRevision,
            intendedAttachment, ref errors);
        ThrowCollected(errors, failedBeforeAttach
            ? "Tab page insertion failed before the new page was attached."
            : "Tab page insertion completed with callback errors.");
    }

    internal void ReorderPage(int oldIndex, int newIndex)
    {
        EnsureReady(); VerifyOwnerThread();
        if (_pageMutation) throw new InvalidOperationException("A page mutation is already in progress.");
        if ((uint)oldIndex >= (uint)_pages!.Length) throw new ArgumentOutOfRangeException(nameof(oldIndex));
        if ((uint)newIndex >= (uint)_pages.Length) throw new ArgumentOutOfRangeException(nameof(newIndex));
        if (oldIndex == newIndex) return;
        ValidateCurrentStructure();

        UiElement[] pages = MoveItem(_pages, oldIndex, newIndex);
        UiElement[] wrappers = MoveItem(_wrappers!, oldIndex, newIndex);
        Button[] headers = MoveItem(_headersByPage!, oldIndex, newIndex);
        Button[] closeButtons = MoveItem(_closeButtonsByPage!, oldIndex, newIndex);
        UiNode[] pageChildren = new UiNode[_wrappers!.Length + 1];
        pageChildren[0] = _headerStrip!;
        for (int i = 0; i < _wrappers.Length; i++) pageChildren[i + 1] = _wrappers[i];
        UiNode[] reorderedPageChildren = MoveItem(pageChildren, oldIndex + 1, newIndex + 1);
        UiNode[] headerChildren = ComposeHeaderChildren(_headersByPage!, _closeButtonsByPage!).Cast<UiNode>().ToArray();
        UiNode[] reorderedHeaderChildren = MoveItems(headerChildren, oldIndex * 2, newIndex * 2, 2);
        UiElement? selectedPage = _selectedIndex < 0 ? null : _pages[_selectedIndex];
        int selected = selectedPage is null ? -1 : Array.FindIndex(pages, page => ReferenceEquals(page, selectedPage));

        long nextSelectionRevision = checked(_selectionRevision + 1);
        long nextStructureRevision = checked(_structureRevision + 1);
        long nextRequestIdentity = checked(_selectionRequestIdentity + 1);
        List<Exception>? errors = null;
        _pageMutation = true;
        try
        {
            try
            {
                UiNode.CommitChildPermutationBatch(this, reorderedPageChildren, _headers!, reorderedHeaderChildren, () =>
                {
                    _pages = pages;
                    _wrappers = wrappers;
                    _headersByPage = headers;
                    _closeButtonsByPage = closeButtons;
                    _selectedIndex = selected;
                    _selectionRevision = nextSelectionRevision;
                    _structureRevision = nextStructureRevision;
                    _selectionRequestIdentity = nextRequestIdentity;
                    _pendingHeaderReveal = null;
                });
            }
            catch (Exception error) { (errors ??= []).Add(error); }
        }
        finally { _pageMutation = false; }

        ThrowCollected(errors, "Tab page reorder completed with callback errors.");
    }

    internal void TransferPageTo(TabView destination, int sourceIndex)
    {
        EnsureReady(); VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(destination);
        destination.EnsureReady(); destination.VerifyOwnerThread();
        if (ReferenceEquals(this, destination)) throw new ArgumentException("A page transfer needs two different TabViews.", nameof(destination));
        if (_pageMutation || destination._pageMutation) throw new InvalidOperationException("A TabView page mutation is already in progress.");
        if ((uint)sourceIndex >= (uint)_pages!.Length) throw new ArgumentOutOfRangeException(nameof(sourceIndex));
        if (!OwnerThreadId.HasValue || OwnerThreadId != destination.OwnerThreadId || OwnerThreadId != Environment.CurrentManagedThreadId ||
            !ReferenceEquals(_selectionCoordinator, destination._selectionCoordinator) || _selectionCoordinator is null ||
            !ReferenceEquals(_selectionRoot, destination._selectionRoot) || _selectionRoot is null)
            throw new InvalidOperationException("A page transfer requires two TabViews in the same attached UI root and thread.");
        if (IsDisposed || destination.IsDisposed || IsDetaching || destination.IsDetaching || IsInDisposeDrain || destination.IsInDisposeDrain ||
            HasDetachingNodeInSubtree() || destination.HasDetachingNodeInSubtree() || HasBeforeDisposeCallbacksRunningInSubtree() || destination.HasBeforeDisposeCallbacksRunningInSubtree())
            throw new InvalidOperationException("A page transfer cannot run while either TabView is being retired.");
        if (_selectionCoordinator.HasActiveTabPageTransferGesture(this, destination))
            throw new InvalidOperationException("Finish the active gesture in either TabView before transferring a page.");

        ValidateCurrentStructure();
        destination.ValidateCurrentStructure();
        UiElement page = _pages[sourceIndex];
        UiElement wrapper = _wrappers![sourceIndex];
        Button header = _headersByPage![sourceIndex];
        Button closeButton = _closeButtonsByPage![sourceIndex];
        if (page.IsDisposed || wrapper.IsDisposed || header.IsDisposed || closeButton.IsDisposed ||
            page.IsInDisposeDrain || page.HasBeforeDisposeCallbacksRunningInSubtree() || wrapper.IsInDisposeDrain || header.IsInDisposeDrain || closeButton.IsInDisposeDrain ||
            !ReferenceEquals(page.Parent, wrapper) || !ReferenceEquals(wrapper.Parent, this) ||
            !ReferenceEquals(header.Parent, _headers) || !ReferenceEquals(closeButton.Parent, _headers))
            throw new InvalidOperationException("The page and its generated header pair must still belong to the source TabView.");

        UiElement? oldSourcePage = _committedSelectedPage;
        UiElement? oldDestinationPage = destination._committedSelectedPage;
        UiElement[] sourcePages = _pages.Where((_, index) => index != sourceIndex).ToArray();
        UiElement[] sourceWrappers = _wrappers.Where((_, index) => index != sourceIndex).ToArray();
        Button[] sourceHeaders = _headersByPage.Where((_, index) => index != sourceIndex).ToArray();
        Button[] sourceCloseButtons = _closeButtonsByPage.Where((_, index) => index != sourceIndex).ToArray();
        UiElement[] destinationPages = [.. destination._pages!, page];
        UiElement[] destinationWrappers = [.. destination._wrappers!, wrapper];
        Button[] destinationHeaders = [.. destination._headersByPage!, header];
        Button[] destinationCloseButtons = [.. destination._closeButtonsByPage!, closeButton];

        int sourceSelected = sourcePages.Length == 0 ? -1 : _selectedIndex > sourceIndex ? _selectedIndex - 1 :
            _selectedIndex == sourceIndex ? Math.Min(sourceIndex, sourcePages.Length - 1) : _selectedIndex;
        int destinationSelected = destinationPages.Length - 1;
        UiElement? nextSourcePage = sourceSelected < 0 ? null : sourcePages[sourceSelected];
        UiElement? nextDestinationPage = page;
        UiNode[] sourceTabChildren = InternalChildren.Where(node => !ReferenceEquals(node, wrapper)).ToArray();
        UiNode[] sourceHeaderChildren = _headers!.InternalChildren.Where(node => !ReferenceEquals(node, header) && !ReferenceEquals(node, closeButton)).ToArray();
        UiNode[] destinationTabChildren = [.. destination.InternalChildren, wrapper];
        UiNode[] destinationHeaderChildren = [.. destination._headers!.InternalChildren, header, closeButton];
        UiNode[] deferredStyleNodes = [.. sourceWrappers, .. destinationWrappers, .. sourceHeaders, .. destinationHeaders,
            .. sourceCloseButtons, .. destinationCloseButtons];
        long sourceSelectionRevision = checked(_selectionRevision + 1);
        long destinationSelectionRevision = checked(destination._selectionRevision + 1);
        long sourceStructureRevision = checked(_structureRevision + 1);
        long destinationStructureRevision = checked(destination._structureRevision + 1);
        long sourceAttachment = AttachmentVersion;
        long destinationAttachment = destination.AttachmentVersion;
        long sourceRequestIdentity = checked(_selectionRequestIdentity + 1);
        long destinationRequestIdentity = checked(destination._selectionRequestIdentity + 1);

        List<Exception>? errors = null;
        _pageMutation = true;
        destination._pageMutation = true;
        HeaderSelectionRequest? sourceReveal = null;
        HeaderSelectionRequest? destinationReveal = null;
        try
        {
            UiNode.CommitRetainedTreeTransferBatch(
                [
                    new UiNode.RetainedTransferChildOrder(this, sourceTabChildren),
                    new UiNode.RetainedTransferChildOrder(_headers!, sourceHeaderChildren),
                    new UiNode.RetainedTransferChildOrder(destination, destinationTabChildren),
                    new UiNode.RetainedTransferChildOrder(destination._headers!, destinationHeaderChildren)
                ],
                [
                    new UiNode.RetainedTransferNodeMove(wrapper, this, destination),
                    new UiNode.RetainedTransferNodeMove(header, _headers!, destination._headers!),
                    new UiNode.RetainedTransferNodeMove(closeButton, _headers!, destination._headers!)
                ], deferredStyleNodes, () =>
                {
                    _pages = sourcePages; _wrappers = sourceWrappers; _headersByPage = sourceHeaders; _closeButtonsByPage = sourceCloseButtons;
                    header.RemoveClass(CloseHoverHeaderClass);
                    _selectedIndex = sourceSelected; _committedSelectedPage = nextSourcePage;
                    _selectionRevision = sourceSelectionRevision; _structureRevision = sourceStructureRevision;
                    _selectionRequestIdentity = sourceRequestIdentity; _pendingHeaderReveal = null;
                    destination._pages = destinationPages; destination._wrappers = destinationWrappers;
                    destination._headersByPage = destinationHeaders; destination._closeButtonsByPage = destinationCloseButtons;
                    destination._selectedIndex = destinationSelected; destination._committedSelectedPage = nextDestinationPage;
                    destination._selectionRevision = destinationSelectionRevision; destination._structureRevision = destinationStructureRevision;
                    destination._selectionRequestIdentity = destinationRequestIdentity; destination._pendingHeaderReveal = null;

                    _pageMutation = false;
                    destination._pageMutation = false;
                    try { sourceReveal = CaptureStructuralReveal(sourceStructureRevision); }
                    catch (Exception error) { (errors ??= []).Add(error); }
                    try { destinationReveal = destination.CaptureStructuralReveal(destinationStructureRevision); }
                    catch (Exception error) { (errors ??= []).Add(error); }
                    try { ApplyStructuralStyles(); } catch (Exception error) { (errors ??= []).Add(error); }
                    try { destination.ApplyStructuralStyles(); } catch (Exception error) { (errors ??= []).Add(error); }
                    try { CompleteStructuralReveal(sourceReveal, sourceStructureRevision); }
                    catch (Exception error) { (errors ??= []).Add(error); }
                    try { destination.CompleteStructuralReveal(destinationReveal, destinationStructureRevision); }
                    catch (Exception error) { (errors ??= []).Add(error); }
                    _pageMutation = true;
                    destination._pageMutation = true;
                });
        }
        catch (Exception error) { (errors ??= []).Add(error); }
        finally { _pageMutation = false; destination._pageMutation = false; }

        if (!ReferenceEquals(oldSourcePage, nextSourcePage) && !IsDisposed && _selectionRevision == sourceSelectionRevision &&
            _structureRevision == sourceStructureRevision && AttachmentVersion == sourceAttachment)
            RaiseStampedSelectionChanged(oldSourcePage, nextSourcePage, sourceSelectionRevision, sourceStructureRevision,
                sourceAttachment, ref errors);
        if (!ReferenceEquals(oldDestinationPage, nextDestinationPage) && !destination.IsDisposed &&
            destination._selectionRevision == destinationSelectionRevision && destination._structureRevision == destinationStructureRevision &&
            destination.AttachmentVersion == destinationAttachment)
            destination.RaiseStampedSelectionChanged(oldDestinationPage, nextDestinationPage,
                destinationSelectionRevision, destinationStructureRevision, destinationAttachment, ref errors);

        ThrowCollected(errors, "Tab page transfer completed with callback errors.");
    }

    private void RaiseStampedSelectionChanged(UiElement? oldPage, UiElement? newPage, long selectionRevision,
        long structureRevision, long attachmentVersion, ref List<Exception>? errors)
    {
        EventHandler<TabViewSelectionChangedEventArgs>? handlers = _selectionChanged;
        if (ReferenceEquals(oldPage, newPage)) return;
        var args = new TabViewSelectionChangedEventArgs(oldPage, newPage);
        bool IsCurrent() => !IsDisposed && AttachmentVersion == attachmentVersion && _selectionRevision == selectionRevision &&
            _structureRevision == structureRevision && ReferenceEquals(_committedSelectedPage, newPage) &&
            ReferenceEquals(SelectedPage, newPage);
        if (!IsCurrent()) return;
        List<Exception>? callbackErrors = errors;
        try
        {
            void Deliver()
            {
                if (handlers is null) return;
                foreach (EventHandler<TabViewSelectionChangedEventArgs> handler in handlers.GetInvocationList())
                {
                    if (!IsCurrent()) break;
                    try { handler(this, args); } catch (Exception error) { (callbackErrors ??= []).Add(error); }
                }
            }

            try { DispatchEvent(args, OnSelectionChanged, Deliver); }
            catch (Exception error) { (callbackErrors ??= []).Add(error); }
        }
        finally { errors = callbackErrors; }
    }

    /// <summary>Removes a page from the tab view and detaches it without disposing it.</summary>
    /// <param name="page">The page to remove.</param>
    /// <returns><see langword="true"/> if the page belonged to this view; otherwise <see langword="false"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="page"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">A page mutation is already in progress.</exception>
    public bool RemovePage(UiElement page)
    {
        EnsureReady(); VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(page);
        if (_pageMutation) throw new InvalidOperationException("A page mutation is already in progress.");
        int index = Array.FindIndex(_pages!, candidate => ReferenceEquals(candidate, page));
        if (index < 0) return false;
        ValidateCurrentStructure();
        var pages = _pages!.Where((_, i) => i != index).ToArray();
        var wrappers = _wrappers!.Where((_, i) => i != index).ToArray();
        var headers = _headersByPage!.Where((_, i) => i != index).ToArray();
        var closeButtons = _closeButtonsByPage!.Where((_, i) => i != index).ToArray();
        int selected = pages.Length == 0 ? -1 : _selectedIndex > index ? _selectedIndex - 1 : _selectedIndex == index ? Math.Min(index, pages.Length - 1) : _selectedIndex;
        UiElement[] currentWrappers = _wrappers!;
        Button[] currentHeaders = _headersByPage!;
        var wrapper = currentWrappers[index]; var header = currentHeaders[index];
        var closeButton = _closeButtonsByPage![index];
        UiElement? oldSelectedPage = _committedSelectedPage;
        long committedSelectionRevision = -1;
        long committedStructureRevision = -1;
        long intendedAttachment = AttachmentVersion;
        List<Exception>? errors = null;
        MutatePageStructure(() =>
        {
            CapturePageRemovalFocusBeforeMutation(page, _headersByPage![index], closeButton);
            PublishStructure(pages, wrappers, headers, closeButtons, selected);
            header.RemoveClass(CloseHoverHeaderClass);
            committedSelectionRevision = _selectionRevision;
            committedStructureRevision = _structureRevision;
            try { if (!wrapper.IsDisposed) wrapper.RemoveChild(page); } catch (Exception error) { (errors ??= []).Add(error); }
            try { if (!header.IsDisposed && ReferenceEquals(header.Parent, _headers)) _headers!.RemoveChild(header); } catch (Exception error) { (errors ??= []).Add(error); }
            try { if (!closeButton.IsDisposed && ReferenceEquals(closeButton.Parent, _headers)) _headers!.RemoveChild(closeButton); } catch (Exception error) { (errors ??= []).Add(error); }
            try { if (!wrapper.IsDisposed && ReferenceEquals(wrapper.Parent, this)) RemoveChild(wrapper); } catch (Exception error) { (errors ??= []).Add(error); }
            if (IsDisposableGeneratedHeader(header))
                try { header.Dispose(); } catch (Exception error) { (errors ??= []).Add(error); }
            if (IsDisposableGeneratedHeader(closeButton))
                try { closeButton.Dispose(); } catch (Exception error) { (errors ??= []).Add(error); }
            if (!wrapper.IsDisposed && wrapper.Parent is null && wrapper.InternalChildren.Count == 0)
                try { wrapper.Dispose(); } catch (Exception error) { (errors ??= []).Add(error); }
            _pageMutation = false;
            HeaderSelectionRequest? revealRequest = null;
            if (IsCurrentPageMutation(committedSelectionRevision, committedStructureRevision, intendedAttachment))
                try { revealRequest = CaptureStructuralReveal(committedStructureRevision); }
                catch (Exception error) { (errors ??= []).Add(error); }
            if (IsCurrentPageMutation(committedSelectionRevision, committedStructureRevision, intendedAttachment))
                try { ApplyStructuralStyles(); } catch (Exception error) { (errors ??= []).Add(error); }
            if (IsCurrentPageMutation(committedSelectionRevision, committedStructureRevision, intendedAttachment))
                try { CompleteStructuralReveal(revealRequest, committedStructureRevision); }
                catch (Exception error) { (errors ??= []).Add(error); }
        });
        CommitPageMutation(oldSelectedPage, committedSelectionRevision, committedStructureRevision,
            intendedAttachment, ref errors);
        ThrowCollected(errors, "Tab page removal cleanup failed.");
        return true;
    }

    private bool _pageMutation;

    private void ValidateNewPage(UiElement page)
    {
        if (page.IsDisposed || page is UiRoot || page.Parent is not null || page.OwnerThreadId.HasValue)
            throw new ArgumentException("A page must be live and unattached.", nameof(page));
        for (UiNode? current = this; current is not null; current = current.Parent)
            if (ReferenceEquals(current, page)) throw new ArgumentException("A TabView cannot be inserted into itself or its ancestor page.", nameof(page));
    }

    private void ValidateCurrentStructure()
    {
        if (_headerStrip is null || !TryGetOwnedHeaderLayoutParts(_headerStrip, out _, out _, out _, out _, out _, out _) ||
            InternalChildren.Count != _wrappers!.Length + 1 || !ReferenceEquals(InternalChildren[0], _headerStrip) ||
            !_wrappers.SequenceEqual(InternalChildren.Skip(1), ReferenceEqualityComparer.Instance))
            throw new InvalidOperationException("The TabView's private page topology is inconsistent.");
    }

    private void MutatePageStructure(Action mutation)
    {
        _pageMutation = true;
        try { mutation(); }
        finally { _pageMutation = false; }
    }

    private bool IsCurrentPageMutation(long selectionRevision, long structureRevision, long attachmentVersion) =>
        !IsDisposed && _selectionRevision == selectionRevision && _structureRevision == structureRevision &&
        AttachmentVersion == attachmentVersion;

    private void CommitPageMutation(UiElement? oldPage, long selectionRevision, long structureRevision,
        long intendedAttachment, ref List<Exception>? errors)
    {
        if (selectionRevision < 0 || IsDisposed || _selectionRevision != selectionRevision ||
            _structureRevision != structureRevision) return;

        UiElement? selectedPage;
        if (_pages is null || _wrappers is null || _pages.Length != _wrappers.Length ||
            _selectedIndex < -1 || _selectedIndex >= _pages.Length)
        {
            RetireUncommittablePageMutation(selectionRevision, structureRevision, intendedAttachment);
            return;
        }
        if (_selectedIndex == -1)
        {
            if (_pages.Length != 0)
            {
                RetireUncommittablePageMutation(selectionRevision, structureRevision, intendedAttachment);
                return;
            }
            selectedPage = null;
        }
        else
        {
            selectedPage = _pages[_selectedIndex];
            UiElement wrapper = _wrappers[_selectedIndex];
            if (selectedPage.IsDisposed || wrapper.IsDisposed || !ReferenceEquals(wrapper.Parent, this) ||
                !ReferenceEquals(selectedPage.Parent, wrapper) || wrapper.InternalChildren.Count != 1 ||
                !ReferenceEquals(wrapper.InternalChildren[0], selectedPage))
            {
                RetireUncommittablePageMutation(selectionRevision, structureRevision, intendedAttachment);
                return;
            }
        }

        _committedSelectedPage = selectedPage;
        RaiseStampedSelectionChanged(oldPage, selectedPage, selectionRevision, structureRevision,
            intendedAttachment, ref errors);
    }

    private void RetireUncommittablePageMutation(long selectionRevision, long structureRevision, long intendedAttachment)
    {
        if (IsDisposed || AttachmentVersion != intendedAttachment || _selectionRevision != selectionRevision ||
            _structureRevision != structureRevision) return;
        _selectedIndex = -1;
        _committedSelectedPage = null;
        _selectionRevision = checked(_selectionRevision + 1);
        RetireHeaderSelectionRequest();
    }

    private void PublishStructure(UiElement[] pages, UiElement[] wrappers, Button[] headers, Button[] closeButtons, int selected)
    {
        long nextSelectionRevision = checked(_selectionRevision + 1);
        long nextStructureRevision = checked(_structureRevision + 1);
        _pages = pages; _wrappers = wrappers; _headersByPage = headers; _closeButtonsByPage = closeButtons; _selectedIndex = selected;
        _selectionRevision = nextSelectionRevision;
        _structureRevision = nextStructureRevision;
        RetireHeaderSelectionRequest();
    }

    private void ApplyStructuralStyles()
    {
        UiElement[] wrappers = _wrappers!;
        Button[] headers = _headersByPage!;
        Button[] closeButtons = _closeButtonsByPage!;
        int selected = _selectedIndex;
        long selectionRevision = _selectionRevision, structureRevision = _structureRevision;
        long closeVisibilityGeneration = _closeVisibilityGeneration;
        bool showCloseButtons = _showCloseButtons;
        bool Current() => !IsDisposed && ReferenceEquals(_wrappers, wrappers) && ReferenceEquals(_headersByPage, headers) &&
            ReferenceEquals(_closeButtonsByPage, closeButtons) && _selectedIndex == selected &&
            _selectionRevision == selectionRevision && _structureRevision == structureRevision &&
            _closeVisibilityGeneration == closeVisibilityGeneration && _showCloseButtons == showCloseButtons;
        for (int i = 0; i < _wrappers!.Length; i++)
        {
            wrappers[i].LocalStyle.Set(LayoutProperties.Display, i == selected ? LayoutDisplay.Block : LayoutDisplay.None);
            if (!Current()) return;
            if (i == selected) headers[i].AddClass("tab-selected"); else headers[i].RemoveClass("tab-selected");
            if (!Current()) return;
            closeButtons[i].IsTabStop = showCloseButtons;
            if (!Current()) return;
            if (!showCloseButtons) headers[i].SetInteractionClass(CloseHoverHeaderClass, enabled: false);
            if (!Current()) return;
            closeButtons[i].LocalStyle.Set(LayoutProperties.Display, showCloseButtons ? LayoutDisplay.Block : LayoutDisplay.None);
            if (!Current()) return;
        }
    }

    private HeaderSelectionRequest? CaptureStructuralReveal(long expectedStructureRevision)
    {
        if (IsDisposed || _structureRevision != expectedStructureRevision || _selectedIndex < 0 ||
            _selectionCoordinator is not { } coordinator || _selectionRoot is not { } root) return null;
        int selected = _selectedIndex;
        long revision = _selectionRevision;
        long identity = _selectionRequestIdentity = checked(_selectionRequestIdentity + 1);
        HeaderSelectionRequest? request = CaptureSelectionRequest(_headersByPage![selected], selected,
            revision, identity, HeaderRevealIntent.RevealOnly);
        if (!IsDisposed && _selectionRevision == revision && _structureRevision == expectedStructureRevision &&
            _selectedIndex == selected && _selectionRequestIdentity == identity)
            _pendingHeaderReveal = request;
        return request;
    }

    private HeaderSelectionRequest? CaptureSelectionRequest(Button header, int index, long revision, long identity,
        HeaderRevealIntent intent)
    {
        ControlCoordinator? coordinator = _selectionCoordinator;
        UiRoot? root = _selectionRoot;
        if (coordinator is null || root is null || IsDisposed || root.IsDisposed ||
            OwnerThreadId != Environment.CurrentManagedThreadId || root.OwnerThreadId != Environment.CurrentManagedThreadId ||
            root.HasDetachingNodeInSubtree() || !coordinator.IsTabViewInRoot(this) || header.IsDisposed ||
            !header.IsAttached || header.OwnerThreadId != Environment.CurrentManagedThreadId)
            return null;

        Control? priorFocus = coordinator.FocusedControlForOwner;
        TypeAheadAncestorStamp[] ancestry = coordinator.CaptureInputFocusAncestry(header);
        // Arrow navigation depends on the source sibling as well as the destination and their shared strip.
        if (intent == HeaderRevealIntent.RevealThenFocus && priorFocus is Button source)
            ancestry = [new(source, source.Parent, source.AttachmentVersion, source.DisableRevision, source.DragEligibilityRevision), .. ancestry];
        return CaptureHeaderSelectionRequest(header, index, revision, identity, intent, root, coordinator, ancestry,
            priorFocus, coordinator.KeyboardFocusRevisionForOwner, coordinator.IsKeyboardFocusedForOwner,
            coordinator.InputRevisionForOwner, coordinator.InputOwnerForOwner, coordinator.InteractionGenerationForOwner);
    }

    private void CompleteStructuralReveal(HeaderSelectionRequest? request, long expectedStructureRevision)
    {
        if (request is null || IsDisposed || _structureRevision != expectedStructureRevision ||
            _selectionRevision != request.SelectionRevision || _selectedIndex != request.Index ||
            _selectionRequestIdentity != request.Identity || _selectionCoordinator is not { } coordinator ||
            !IsCurrentHeaderSelectionRevealRequest(request))
        {
            if (request is not null && _selectionRequestIdentity == request.Identity) RetireHeaderSelectionRequest();
            return;
        }
        _pendingHeaderReveal = request with { Ready = true };
    }

    private void InsertWrapper(int pageIndex, UiElement wrapper)
    {
        int childIndex = 1;
        for (int i = 0; i < pageIndex; i++) childIndex++;
        InsertChild(childIndex, wrapper);
    }

    private static T[] MoveItem<T>(T[] items, int oldIndex, int newIndex)
        => MoveItems(items, oldIndex, newIndex, 1);

    private static T[] MoveItems<T>(T[] items, int oldIndex, int newIndex, int count)
    {
        var reordered = items.ToList();
        T[] moved = reordered.GetRange(oldIndex, count).ToArray();
        reordered.RemoveRange(oldIndex, count);
        reordered.InsertRange(newIndex, moved);
        return reordered.ToArray();
    }

    private bool OldPageTopologyCurrent(UiElement[] pages, UiElement[] wrappers)
    {
        if (pages.Length != wrappers.Length || IsDisposed) return false;
        for (int i = 0; i < pages.Length; i++)
        {
            UiElement page = pages[i], wrapper = wrappers[i];
            if (page.IsDisposed || wrapper.IsDisposed || !ReferenceEquals(wrapper.Parent, this) ||
                !ReferenceEquals(page.Parent, wrapper) || wrapper.InternalChildren.Count != 1 ||
                !ReferenceEquals(wrapper.InternalChildren[0], page)) return false;
        }
        return true;
    }

    private static bool IsDisposableGeneratedHeader(Button header) => !header.IsDisposed && header.Parent is null &&
        (header.InternalChildren.Count == 0 || header.InternalChildren.Count == 1 && header.InternalChildren[0] is UiText);

    private static void ThrowCollected(List<Exception>? errors, string message)
    {
        if (errors is { Count: 1 }) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();
        if (errors is { Count: > 1 }) throw new AggregateException(message, errors);
    }

    private void Build(string[] titles, UiElement[] pages, int selectedIndex, bool failedConstruction)
    {
        _pages = pages;
        _wrappers = new UiElement[pages.Length];
        _headersByPage = new Button[pages.Length];
        _closeButtonsByPage = new Button[pages.Length];
        _selectedIndex = selectedIndex;
        try
        {
            AddClass("gubb-tab-view");
            var strip = new UiElement();
            _headerStrip = strip;
            strip.AddClass("gubb-tab-header-strip");
            strip.AddClass("gubb-tab-zero-edges");
            var previous = new Button("‹") { IsTabStop = false, IsEnabled = false };
            var newTab = new Button("+") { IsTabStop = false };
            var next = new Button("›") { IsTabStop = false, IsEnabled = false };
            previous.UseButtonArtworkSlot = true;
            newTab.UseButtonArtworkSlot = true;
            next.UseButtonArtworkSlot = true;
            previous.AddClass(Button.ButtonArtworkRoleClassName);
            newTab.AddClass(Button.ButtonArtworkRoleClassName);
            next.AddClass(Button.ButtonArtworkRoleClassName);
            previous.AddClass("gubb-tab-overflow-previous");
            newTab.AddClass("gubb-tab-new-button");
            next.AddClass("gubb-tab-overflow-next");
            previous.SetFrameworkThemeFace(false);
            newTab.SetFrameworkThemeFace(false);
            next.SetFrameworkThemeFace(false);
            previous.AddClass("gubb-tab-overflow-button");
            newTab.AddClass("gubb-tab-overflow-button");
            newTab.SetSemanticNameOverride("New tab");
            next.AddClass("gubb-tab-overflow-button");
            var transferCueAppearance = new UiElement();
            _transferCueAppearance = transferCueAppearance;
            transferCueAppearance.AddClass("gubb-tab-transfer-cue");
            transferCueAppearance.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
            _previousHeader = previous;
            _newTabButton = newTab;
            _nextHeader = next;
            newTab.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
            newTab.OwnerClick += (_, _) => RequestNewTab(newTab);
            var spacer = new UiElement();
            _headerSpacer = spacer;
            spacer.AddClass("gubb-tab-header-spacer");
            var viewport = new UiElement();
            _headerViewport = viewport;
            viewport.AddClass("gubb-tab-header-viewport");
            viewport.AddClass("gubb-tab-zero-edges");
            try
            {
                AddChild(strip);
                strip.AddChild(previous);
                strip.AddChild(viewport);
                strip.AddChild(newTab);
                strip.AddChild(spacer);
                strip.AddChild(next);
                strip.AddChild(transferCueAppearance);
            }
            catch { if (strip.Parent is null && !strip.IsDisposed) strip.Dispose(); throw; }
            var headers = new TabHeaderRow(this);
            _headers = headers;
            try { viewport.AddChild(headers); }
            catch { if (headers.Parent is null && !headers.IsDisposed) headers.Dispose(); throw; }
            headers.AddClass("gubb-tab-header-row");
            for (int i = 0; i < pages.Length; i++)
            {
                var header = CreateHeader(titles[i]);
                var closeButton = CreateCloseButton();
                closeButton.IsTabStop = false;
                try
                {
                    headers.AddChild(header);
                    _headersByPage[i] = header;
                    if (i == selectedIndex) header.AddClass("tab-selected");
                    headers.AddChild(closeButton);
                    _closeButtonsByPage[i] = closeButton;
                }
                catch { if (header.Parent is null && !header.IsDisposed) header.Dispose(); throw; }

                var wrapper = CreatePageWrapper(i == selectedIndex);
                try
                {
                    AddChild(wrapper);
                    _wrappers[i] = wrapper;
                    wrapper.AddChild(pages[i]);
                }
                catch { if (wrapper.Parent is null && !wrapper.IsDisposed) wrapper.Dispose(); throw; }
            }
            _committedSelectedPage = selectedIndex < 0 ? null : pages[selectedIndex];
        }
        catch
        {
            // Public construction must leave caller-owned pages untouched on failure.
            foreach (var page in pages)
            {
                if (page.IsDisposed) continue;
                try
                {
                    if (page.Parent is UiElement parent && _wrappers?.Contains(parent) == true) parent.RemoveChild(page);
                }
                catch { }
            }
            if (_transferCueAppearance is { Parent: null, IsDisposed: false } cue)
                try { cue.Dispose(); } catch { }
            try
            {
                if (failedConstruction) DisposeFailedConstruction();
                else Dispose();
            }
            catch { }
            throw;
        }
    }

    private Button CreateHeader(string title)
    {
        var header = new Button(title);
        header.SetFrameworkThemeFace(false);
        header.AddClass("tab-header");
        header.OwnerClick += (_, _) =>
        {
            if (TryGetOwnedHeaderIndex(header, out TabView owner, out int currentIndex) && owner.IsEnabled && header.IsEnabled)
                owner.SelectedIndex = currentIndex;
        };
        return header;
    }

    private Button CreateCloseButton()
    {
        var button = new TabCloseButton();
        button.UseButtonArtworkSlot = true;
        button.AddClass(Button.ButtonArtworkRoleClassName);
        button.SetFrameworkThemeFace(false);
        button.AddClass("tab-close-button");
        button.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
        button.OwnerClick += (_, _) =>
        {
            if (TryGetCloseButtonOwner(button, out TabView owner, out _)) owner.RequestPageClose(button);
        };
        return button;
    }

    private sealed class TabCloseButton : Button
    {
        internal TabCloseButton() : base("×") { IsTabStop = false; }

        protected internal override void OnHoverChanged(bool hovered)
        {
            if (TryGetCloseButtonOwner(this, out TabView owner, out _))
                owner.UpdateCloseHoverHeader(this, hovered);
            base.OnHoverChanged(hovered);
        }

        internal override void OnEnabledChanged(bool previous, bool current)
        {
            if (TryGetCloseButtonOwner(this, out TabView owner, out _))
                owner.UpdateCloseHoverHeader(this, IsHovered);
            base.OnEnabledChanged(previous, current);
        }
    }

    private sealed class TabHeaderRow(TabView owner) : UiElement
    {
        internal override string TestingControlKind => nameof(UiElement);

        internal override CapturedBoxDecoration AdjustChildBoxDecoration(UiElement child,
            CapturedBoxDecoration decoration, BlockLayoutResult? layoutSnapshot, LogicalBounds? borderBounds)
        {
            if (owner.IsDisposed || owner._loadingPhase != LoadingPhase.Ready || owner._pageMutation ||
                !ReferenceEquals(owner._headers, this) ||
                !ReferenceEquals(child.Parent, this)) return decoration;

            if (child is Button header && owner.TryGetHeaderIndex(header, out int headerIndex))
            {
                return owner.AdjustHeaderChrome(header, headerIndex, decoration);
            }

            if (child is Button closeButton && owner.TryGetClosePageIndex(closeButton, out int closeIndex))
            {
                return owner.AdjustCloseButtonChrome(closeButton, closeIndex, decoration);
            }

            return decoration;
        }

        internal override CapturedFocusOutline? AdjustChildFocusOutline(UiElement child,
            BlockLayoutResult layoutSnapshot, CapturedFocusOutline? outline,
            out CapturedFocusOutline? additionalOutline)
        {
            additionalOutline = null;
            if (owner.IsDisposed || owner._loadingPhase != LoadingPhase.Ready || owner._pageMutation ||
                !ReferenceEquals(owner._headers, this)) return outline;
            if (!ReferenceEquals(child.Parent, this) || child is not Button button) return outline;
            if (!owner._showCloseButtons) return outline;

            bool isTitle = owner.TryGetHeaderIndex(button, out int index);
            if (!isTitle && !owner.TryGetClosePageIndex(button, out index)) return outline;
            if (owner._headersByPage is not { } headers || owner._closeButtonsByPage is not { } closes) return outline;
            if ((uint)index >= (uint)headers.Length || (uint)index >= (uint)closes.Length) return outline;

            Button title = headers[index];
            Button closeButton = closes[index];
            if (!ReferenceEquals(title.Parent, this) || !ReferenceEquals(closeButton.Parent, this)) return outline;
            if (!title.IsFocused || closeButton.IsFocused || !title.CanDrawFocusOutline) return outline;

            bool titleVisible = DrawingStyleCapture.GetEffective(title, StyleProperties.Visibility) == VisibilityMode.Visible;
            bool closeVisible = DrawingStyleCapture.GetEffective(closeButton, StyleProperties.Visibility) == VisibilityMode.Visible;
            if (!titleVisible || !closeVisible ||
                DrawingStyleCapture.GetEffective(closeButton, LayoutProperties.Display) == LayoutDisplay.None)
                return outline;

            if (!layoutSnapshot.TryGetDisplayBounds(title, out LayoutBox titleBox)) return outline;
            if (!layoutSnapshot.TryGetDisplayBounds(closeButton, out LayoutBox closeBox)) return outline;

            if (!title.TryGetEffectiveStyle(StyleProperties.Outline, out EffectiveStyle<OutlineStyle?> titleOutline))
                return outline;
            if (titleOutline.Source.Origin != StyleOrigin.Theme) return outline;
            if (title.CaptureInsetFocusOutline(titleBox.BorderBox) is not { Outline.Width: > 0 } joinedTitleOutline)
                return outline;
            if (!title.TryGetEffectiveStyle(StyleProperties.OutlineOffset, out EffectiveStyle<double> titleOffset))
                return outline;
            if (titleOffset.Source.Origin != StyleOrigin.Theme || titleOffset.Value >= 0) return outline;

            if (isTitle) return null;

            double left = Math.Min(titleBox.BorderBox.X, closeBox.BorderBox.X);
            double top = Math.Min(titleBox.BorderBox.Y, closeBox.BorderBox.Y);
            double right = Math.Max(titleBox.BorderBox.Right, closeBox.BorderBox.Right);
            double bottom = Math.Max(titleBox.BorderBox.Bottom, closeBox.BorderBox.Bottom);
            var joinedBounds = new LogicalBounds(left, top, right - left, bottom - top);
            additionalOutline = joinedTitleOutline with { Bounds = joinedBounds, Offset = titleOffset.Value, Radii = default };
            return outline;
        }
    }

    private void RequestNewTab(Button button)
    {
        if (IsDisposed || !_showNewTabButton || !IsEnabled || !OwnsNewTabButton(button) || !button.IsEnabled) return;
        OnNewTabRequested(EventArgs.Empty);
    }

    internal bool OwnsNewTabButton(Button button) => !IsDisposed && !button.IsDisposed && _showNewTabButton &&
        ReferenceEquals(button, _newTabButton) && _headerStrip is { IsDisposed: false } strip &&
        ReferenceEquals(button.Parent, strip) && ReferenceEquals(strip.Parent, this) &&
        _headerViewport is { IsDisposed: false } viewport && ReferenceEquals(viewport.Parent, strip);

    private void RequestPageClose(Button button)
    {
        if (!TryGetClosePageIndex(button, out int index) || (uint)index >= (uint)_pages!.Length) return;
        UiElement page = _pages[index];
        var args = new TabPageCloseRequestedEventArgs(page, index);
        OnPageCloseRequested(args);
    }

    private static Button[] ComposeHeaderChildren(Button[] headers, Button[] closeButtons)
    {
        var children = new Button[headers.Length * 2];
        for (int i = 0; i < headers.Length; i++) { children[i * 2] = headers[i]; children[i * 2 + 1] = closeButtons[i]; }
        return children;
    }

    private static UiElement CreatePageWrapper(bool selected)
    {
        var wrapper = new UiElement();
        wrapper.AddClass("gubb-tab-page-container");
        wrapper.LocalStyle.Set(LayoutProperties.Display, selected ? LayoutDisplay.Block : LayoutDisplay.None);
        return wrapper;
    }

    private long ApplySelectedIndex(int value, HeaderRevealIntent intent)
    {
        EnsureReady(); VerifyOwnerThread();
        if (_pageMutation) throw new InvalidOperationException("The selected page cannot change during a page mutation.");
        if (_pages!.Length == 0 && value == -1) return _selectionRequestIdentity;
        if ((uint)value >= (uint)_pages!.Length) throw new ArgumentOutOfRangeException(nameof(value));
        if (_selectedIndex == value)
        {
            if (intent != HeaderRevealIntent.RevealThenFocus) return _selectionRequestIdentity;
            long sameSelectionIdentity = _selectionRequestIdentity = checked(_selectionRequestIdentity + 1);
            HeaderSelectionRequest? sameSelectionRequest = CaptureSelectionRequest(_headersByPage![value], value,
                _selectionRevision, sameSelectionIdentity, intent);
            _pendingHeaderReveal = sameSelectionRequest is null ? null : sameSelectionRequest with { Ready = true };
            return sameSelectionIdentity;
        }
        UiElement? oldPage = _committedSelectedPage;
        UiElement newPage = _pages[value];
        _selectedIndex = value;
        long revision = ++_selectionRevision;
        long identity = _selectionRequestIdentity = checked(_selectionRequestIdentity + 1);
        _pendingHeaderReveal = CaptureSelectionRequest(_headersByPage![value], value, revision, identity, intent);
        HeaderSelectionRequest? request = _pendingHeaderReveal;
        try
        {
            for (int i = 0; i < _wrappers!.Length; i++)
            {
                _wrappers[i].LocalStyle.Set(LayoutProperties.Display, i == value ? LayoutDisplay.Block : LayoutDisplay.None);
                if (!IsSelectionCurrent(value, revision)) return identity;
            }
            for (int i = 0; i < _headersByPage!.Length; i++)
            {
                bool selected = i == value;
                bool hasClass = _headersByPage[i].Classes.Contains("tab-selected", StringComparer.Ordinal);
                if (hasClass != selected)
                {
                    if (selected) _headersByPage[i].AddClass("tab-selected");
                    else _headersByPage[i].RemoveClass("tab-selected");
                    if (!IsSelectionCurrent(value, revision)) return identity;
                }
            }
            if (IsSelectionCurrent(value, revision) && request is not null &&
                _pendingHeaderReveal is { } current && current.Identity == identity)
                _pendingHeaderReveal = current with { Ready = true };
        }
        catch
        {
            if (_selectionRequestIdentity == identity) RetireHeaderSelectionRequest();
            throw;
        }
        if (IsSelectionCurrent(value, revision) &&
            (_pendingHeaderReveal is null || _pendingHeaderReveal.Identity == identity && _pendingHeaderReveal.Ready))
            CommitSelectionAndRaise(oldPage, newPage);
        return identity;
    }

    private void CommitSelectionAndRaise(UiElement? oldPage, UiElement? newPage)
    {
        _committedSelectedPage = newPage;
        RaiseSelectionChanged(oldPage, newPage);
    }

    private void RaiseSelectionChanged(UiElement? oldPage, UiElement? newPage)
    {
        if (ReferenceEquals(oldPage, newPage) || IsDisposed) return;
        OnSelectionChanged(new TabViewSelectionChangedEventArgs(oldPage, newPage));
    }

    internal override void OnEnabledChanged(bool previous, bool current)
    {
        if (previous && !current) RetireHeaderSelectionRequest();
    }

    internal override void OnDetaching()
    {
        try { RetireDockLinkForDetachment(); }
        finally
        {
            if (_selectionCoordinator is { } coordinator)
                UnbindInputCoordinator(coordinator, _selectionCoordinatorAttachment);
            else if (_pendingHeaderReveal is not null)
                RetireHeaderSelectionRequest();
        }
        _headerSelectionRepairReceipt = null;
        _headerStripCapture = null;
        _headerGesture = null;
        _reorderPress = null;
        _transferTarget = null;
        _transferTargetLink = null;
        _pageRemovalFocusReceipt = null;
        _pageRemovalFocusOperation = null;
    }

    internal override void ReleaseOwnedResources()
    {
        if (_selectionCoordinator is { } coordinator)
            UnbindInputCoordinator(coordinator, _selectionCoordinatorAttachment);
        else if (_pendingHeaderReveal is not null)
            RetireHeaderSelectionRequest();
        _headerSelectionRepairReceipt = null;
        _headerStripCapture = null;
        _headerGesture = null;
        _reorderPress = null;
        _transferTarget = null;
        _transferTargetLink = null;
        _pageRemovalFocusReceipt = null;
        _pageRemovalFocusOperation = null;
        _selectionChanged = null;
        PageCloseRequested = null;
        NewTabRequested = null;
    }

    private static (string Title, UiElement Page)[] ValidatePages(IEnumerable<(string Title, UiElement Page)> pages)
    {
        ArgumentNullException.ThrowIfNull(pages);
        var items = pages.ToArray();
        if (items.Any(item => string.IsNullOrWhiteSpace(item.Title) || item.Page is null))
            throw new ArgumentException("Every tab needs a non-empty title and page.", nameof(pages));
        if (items.Select(item => item.Page).Distinct(ReferenceEqualityComparer.Instance).Count() != items.Length)
            throw new ArgumentException("A page can appear only once in a tab view.", nameof(pages));
        if (items.Any(item => item.Page is UiRoot || item.Page.IsDisposed || item.Page.Parent is not null || item.Page.OwnerThreadId is not null))
            throw new ArgumentException("Every page must be live and unattached.", nameof(pages));
        return items;
    }

    internal static string[] ParseCompiledPageTitles(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array) throw new InvalidDataException("TabView page titles must be a JSON array.");
            string[] titles = document.RootElement.EnumerateArray().Select(value =>
                value.ValueKind == JsonValueKind.String ? value.GetString()! : null!).ToArray();
            if (titles.Any(string.IsNullOrWhiteSpace)) throw new InvalidDataException("TabView page titles must be non-empty strings.");
            return titles;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            throw new InvalidDataException("TabView page titles are not valid JSON strings.", error);
        }
    }

    private void VerifyPending()
    {
        if (_loadingPhase != LoadingPhase.Pending) throw new InvalidOperationException("TabView compiled metadata can only be staged once before initialisation.");
    }
    private void EnsureReady()
    {
        if (_loadingPhase != LoadingPhase.Ready || _pages is null) throw new InvalidOperationException("The TabView is not initialised.");
    }
    private bool IsSelectionCurrent(int index, long revision) => !IsDisposed && _selectionRevision == revision &&
        _selectedIndex == index && (OwnerThreadId is null || OwnerThreadId == Environment.CurrentManagedThreadId);
}
