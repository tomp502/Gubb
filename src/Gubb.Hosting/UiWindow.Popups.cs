using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Ui;

namespace Gubb.Hosting;

public sealed partial class UiWindow
{
    private IDropDownPopupSession? _popupSession;
    private readonly Dictionary<IDropDownPopupSession, long> _retiredPopupCaptureGeneration = new(ReferenceEqualityComparer.Instance);

    // The typed views serve the existing list accessibility and popup test observations.
    private DropDownListSession? _dropDownSession => _popupSession as DropDownListSession;
    private DatePickerSession? _datePickerSession => _popupSession as DatePickerSession;

    internal bool IsPopupInputBlocked => _popupSession?.IsModal == true ||
        _popupSession?.HasConsumedReleases == true || _retiredPopupCaptureGeneration.Keys.Any(session => session.HasConsumedReleases);

    private void BindPublicPopupHost(IDropDownPopupSession session)
    {
        if (session is not AnchoredPopupSession anchored) return;
        anchored.BindHost(
            isCurrent: expected => ReferenceEquals(_popupSession, expected),
            dismiss: expected =>
            {
                if (ReferenceEquals(_popupSession, expected))
                    RetirePopupSession(expected, restoreFocus: true, _nativePointerCaptureGeneration);
            },
            commit: expected =>
            {
                if (ReferenceEquals(_popupSession, expected))
                    CommitPendingPopupSession(expected, _nativePointerCaptureGeneration);
            });
    }

    /// <summary>Requests an in-window popup anchored to a focusable control.</summary>
    /// <param name="anchor">The attached, visible control that opens the popup and regains focus when it closes.</param>
    /// <param name="width">The popup's logical width.</param>
    /// <param name="height">The popup's logical height.</param>
    /// <param name="createContent">Creates a detached content subtree and receives the handle used to dismiss or commit it.</param>
    /// <returns><see langword="true"/> when Gubb admits the request; a pointer request can still be cancelled before it opens.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="anchor"/> or <paramref name="createContent"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A size is not positive and finite.</exception>
    public bool TryOpenPopup(Control anchor, double width, double height, Func<AnchoredPopup, UiElement> createContent)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        ArgumentNullException.ThrowIfNull(createContent);
        if (!double.IsFinite(width) || width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (!double.IsFinite(height) || height <= 0) throw new ArgumentOutOfRangeException(nameof(height));
        Verify();
        if (_state != UiWindowState.Open || _context.IsRetained || _geometry is null || _renderSession is null ||
            _coordinator is not { } coordinator || IsPopupInputBlocked || _menuSession?.IsModal == true ||
            _menuBarSession?.IsModal == true || HasPendingMenuBarOpen || _menuKeyDebt is not null ||
            _dropDownActivationInProgress || _ownerThread != Environment.CurrentManagedThreadId ||
            anchor.IsDisposed || anchor.OwnerThreadId != _ownerThread || !anchor.IsEnabled) return false;

        using var operation = EnterOperation();
        bool pointerClick = coordinator.IsCompletingPointerClick;
        if (!pointerClick)
        {
            if (!TryFocus(anchor)) return false;
            if (!ReferenceEquals(coordinator, _coordinator)) return false;
        }
        if (!coordinator.HasCompletedObservationLayout &&
            (!coordinator.EnsureCurrentForInput() || !coordinator.HasCompletedObservationLayout)) return false;
        if (_state != UiWindowState.Open || !ReferenceEquals(coordinator, _coordinator) || _geometry is null ||
            _renderSession is null || !coordinator.TryGetDropDownOwnerPlacement(anchor,
                out LogicalBounds bounds, out LogicalBounds clip, completedLayoutOnly: true)) return false;

        ControlCoordinator.MenuInputState focus = coordinator.CaptureMenuInputState();
        if (!ReferenceEquals(focus.Focus, anchor) || focus.FocusAttachment != anchor.AttachmentVersion) return false;
        var request = new DropDownOpenRequest(anchor, coordinator,
            pointerClick ? DropDownInvocation.Pointer : DropDownInvocation.Keyboard,
            bounds, clip, focus.FocusRevision, width, height, createContent);
        bool admitted = coordinator.QueuePublicPopupOpenRequest(request);
        if (admitted && !pointerClick) CompleteDropDownActivation();
        return admitted;
    }

    private DropDownOperationContext CreatePopupOperationContext(IDropDownPopupSession session)
    {
        ControlCoordinator coordinator = _coordinator!;
        UiGeometrySnapshot geometry = _geometry!;
        return new(coordinator, geometry.Public.ContentBounds, true, _interactionGeometryRevision,
            () => { DropDownHostFacts facts = ReadPopupHostFacts(); return facts with { MainCoordinatorCurrent = ReferenceEquals(_coordinator, coordinator) && facts.MainCoordinatorCurrent }; },
            () => { if (_state == UiWindowState.Open && ReferenceEquals(_coordinator, coordinator) && _geometry is { } current) UpdateCoordinator(current.Public.ContentBounds); },
            () => EndOwnedMenuNativeOwnership(session), () => _native?.Invalidate(),
            () => RetirePopupBeforeSelectionCommit(session));
    }

    private bool RoutePopupRoute(IDropDownPopupSession session, DropDownRouteResult route, DropDownKey key,
        long captureGeneration, bool restoreFocusOnNativeContinuation = true)
    {
        RetireInactivePopupSession(session, captureGeneration);
        if (!ReferenceEquals(_popupSession, session))
            return route.Route is not (DropDownRoute.ContinueContent or DropDownRoute.CancelContinueNative);
        switch (route.Route)
        {
            case DropDownRoute.Cancel:
                RetirePopupSession(session, restoreFocus: key == DropDownKey.Escape, captureGeneration);
                return true;
            case DropDownRoute.CancelContinueTab:
                RetirePopupSession(session, restoreFocus: true, captureGeneration);
                return false;
            case DropDownRoute.CancelContinueNative:
                RetirePopupSession(session, restoreFocus: restoreFocusOnNativeContinuation, captureGeneration);
                return false;
            case DropDownRoute.Commit:
                if (key == DropDownKey.Enter) _dropDownKeyReleaseDebt.Add(DropDownKey.Enter);
                CommitPendingPopupSession(session, captureGeneration);
                return true;
            case DropDownRoute.ContinueContent: return false;
            default: return true;
        }
    }

    private bool CommitPendingPopupSession(IDropDownPopupSession session, long captureGeneration)
    {
        if (!ReferenceEquals(_popupSession, session) || _nativePointerCaptureGeneration != captureGeneration ||
            _state != UiWindowState.Open || _coordinator is null || _geometry is null) return false;
        bool committed = false;
        try { committed = session.CommitPending(CreatePopupOperationContext(session)); }
        finally { CompletePopupCommit(session, captureGeneration); }
        return committed;
    }

    private void CompletePopupCommit(IDropDownPopupSession session, long captureGeneration)
    {
        if (!ReferenceEquals(_popupSession, session))
        {
            CompletePopupTerminally(session, captureGeneration);
            _native?.Invalidate();
            return;
        }
        if (!RetireReleasedPopupSession(session, captureGeneration) &&
            !session.IsModal && !session.HasConsumedReleases && !session.HasTrackedPointerPress &&
            !(ReferenceEquals(_nativePointerCaptureOwner, session) && _nativePointerCaptureGeneration != captureGeneration))
            session.Dispose();
        _native?.Invalidate();
    }

    private void RetirePopupSession(IDropDownPopupSession session, bool restoreFocus, long captureGeneration)
    {
        if (!ReferenceEquals(_popupSession, session)) return;
        try
        {
            if ((_state is UiWindowState.Open or UiWindowState.Closing) && _coordinator is not null && _geometry is not null)
                session.Dismiss(CreatePopupOperationContext(session), restoreFocus && _state == UiWindowState.Open);
        }
        finally
        {
            CompletePopupTerminally(session, captureGeneration);
            _native?.Invalidate();
        }
    }

    private void RetireInactivePopupSession(IDropDownPopupSession session, long captureGeneration)
    {
        RetireReleasedPopupSession(session, captureGeneration);
    }

    private bool RetireReleasedPopupSession(IDropDownPopupSession session, long captureGeneration)
    {
        if (!ReferenceEquals(_popupSession, session) || session.IsModal || session.HasConsumedReleases || session.HasTrackedPointerPress)
            return false;
        if (ReferenceEquals(_nativePointerCaptureOwner, session))
        {
            if (_nativePointerCaptureGeneration != captureGeneration) return false;
            ReleaseOwnedMenuPointerCapture(session, captureGeneration);
            if (ReferenceEquals(_nativePointerCaptureOwner, session)) return false;
        }
        if (!ReferenceEquals(_popupSession, session) || session.IsModal || session.HasConsumedReleases || session.HasTrackedPointerPress)
            return false;
        _popupSession = null;
        session.Dispose();
        return true;
    }

    private void CompletePopupTerminally(IDropDownPopupSession session, long captureGeneration)
    {
        if (ReferenceEquals(_popupSession, session)) _popupSession = null;
        bool ownedCapture = ReferenceEquals(_nativePointerCaptureOwner, session);
        long expectedGeneration = unchecked(captureGeneration + (ownedCapture ? 1 : 0));
        if (!ownedCapture || _nativePointerCaptureGeneration == captureGeneration)
            ReleaseOwnedPopupPointerCapture(session);
        if (_nativePointerCaptureGeneration != expectedGeneration) expectedGeneration = long.MinValue;
        if (session.HasConsumedReleases)
        {
            if (_retiredPopupCaptureGeneration.TryGetValue(session, out long retiredGeneration))
                expectedGeneration = _nativePointerCaptureGeneration == retiredGeneration ? retiredGeneration : long.MinValue;
            _retiredPopupCaptureGeneration[session] = expectedGeneration;
            RetainPopupReleaseDebt(session, expectedGeneration);
        }
        else
        {
            _retiredPopupCaptureGeneration.Remove(session);
            session.Dispose();
        }
    }

    private void RetainPopupReleaseDebt(IDropDownPopupSession session, long generation)
    {
        UiNativeInputFacts facts = _native?.ReadInputFacts() ?? default;
        if (_state == UiWindowState.Open && !_interactionsStopped && _nativePointerCaptureOwner is null &&
            _dragDrop?.HasInputOperation != true && facts.HostAlive && !facts.NativeGestureActive && !facts.NativeInputBlocked &&
            generation != long.MinValue && _nativePointerCaptureGeneration == generation)
        {
            if (TryAcquirePopupPointerCapture(session, generation,
                () => _retiredPopupCaptureGeneration.ContainsKey(session) && session.HasConsumedReleases))
                _retiredPopupCaptureGeneration[session] = _nativePointerCaptureGeneration;
        }
    }

    private bool RouteRetiredPopupPointer(IDropDownPopupSession session, DropDownPointerEvent input, MenuPointerButton button)
    {
        if (input != DropDownPointerEvent.Release || !_retiredPopupCaptureGeneration.ContainsKey(session) ||
            !session.ConsumeMatchingRelease(button)) return false;
        if (!session.HasConsumedReleases && !session.HasTrackedPointerPress)
        {
            if (_retiredPopupCaptureGeneration.TryGetValue(session, out long captureGeneration))
                ReleaseOwnedMenuPointerCapture(session, captureGeneration);
            _retiredPopupCaptureGeneration.Remove(session);
            session.Dispose();
        }
        return true;
    }

    private void CancelPopupInput(bool restoreFocus)
    {
        long captureGeneration = _nativePointerCaptureGeneration;
        IDropDownPopupSession? active = _popupSession;
        if (active is not null)
        {
            if (active.IsModal && (_state is UiWindowState.Open or UiWindowState.Closing) && _coordinator is not null && _geometry is not null)
                RetirePopupSession(active, restoreFocus && _state == UiWindowState.Open, captureGeneration);
            active.CancelConsumedReleases();
            if (ReferenceEquals(_popupSession, active) && !active.IsModal && !active.HasTrackedPointerPress)
                RetireReleasedPopupSession(active, captureGeneration);
            else if (!active.IsModal && !active.HasTrackedPointerPress)
                CompletePopupTerminally(active, captureGeneration);
        }
        foreach (IDropDownPopupSession retired in _retiredPopupCaptureGeneration.Keys.ToArray())
        {
            retired.CancelConsumedReleases();
            ReleaseOwnedPopupPointerCapture(retired);
            _retiredPopupCaptureGeneration.Remove(retired);
            retired.Dispose();
        }
        if (_popupSession is null || ReferenceEquals(_popupSession, active)) _dropDownKeyReleaseDebt.Clear();
    }

    private void DisposePopupInteractions(ref Exception? failure)
    {
        IDropDownPopupSession? active = _popupSession;
        _popupSession = null;
        if (active is not null)
        {
            try { ReleaseOwnedPopupPointerCapture(active); }
            catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
            try { active.Dispose(); }
            catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
        }
        foreach (IDropDownPopupSession retired in _retiredPopupCaptureGeneration.Keys.ToArray())
        {
            _retiredPopupCaptureGeneration.Remove(retired);
            try { ReleaseOwnedPopupPointerCapture(retired); }
            catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
            try { retired.Dispose(); }
            catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
        }
    }
    private readonly HashSet<DropDownKey> _dropDownKeyReleaseDebt = [];
    private bool _dropDownActivationInProgress;

    internal bool IsDropDownInputBlocked => _interactionsStopped || _dropDownActivationInProgress ||
        IsPopupInputBlocked;

    internal bool CanContinueSuggestionsEditorInput
    {
        get
        {
            IDropDownPopupSession? session = _popupSession;
            return _state == UiWindowState.Open && !_interactionsStopped && !_dropDownActivationInProgress &&
                !IsOwnerModalInputBlocked && !IsPromptInputBlocked &&
                _menuSession?.IsModal != true && _menuBarSession?.IsModal != true && !HasPendingMenuBarOpen &&
                _retiredPopupCaptureGeneration.Keys.All(retired => !retired.HasConsumedReleases) &&
                _nativePointerCaptureOwner is null && session is not null && !session.HasConsumedReleases &&
                !session.HasTrackedPointerPress && _coordinator is not null && _geometry is not null &&
                session.CanContinueContentInput(CreatePopupOperationContext(session));
        }
    }

    internal bool CanRouteOrdinaryKeyInput => !IsMenuInputBlocked &&
        !IsPromptInputBlocked || CanContinueSuggestionsEditorInput;

    internal void CompletePendingDropDownRequest(ControlCoordinator coordinator,
        Control? focusedAtInputStart, long focusRevision)
    {
        if (!ReferenceEquals(_coordinator, coordinator) ||
            !coordinator.CompletePendingDropDownRequest(focusedAtInputStart, focusRevision)) return;
        if (_popupSession is { } popup && popup.CanContinueContentInput(CreatePopupOperationContext(popup)))
            RetirePopupSession(popup, restoreFocus: false, _nativePointerCaptureGeneration);
        CompleteDropDownActivation();
    }

    internal bool IsAccessibilityInputBlocked(UiElement? permittedDropDownOwner = null) =>
        _state != UiWindowState.Open || _interactionsStopped || _dropDownActivationInProgress ||
        IsOwnerModalInputBlocked || IsPromptInputBlocked || _retiredPopupCaptureGeneration.Keys.Any(session => session.HasConsumedReleases) ||
        _menuSession?.IsModal == true || _menuBarSession?.IsModal == true ||
        _popupSession?.IsModal == true && !ReferenceEquals(_popupSession.Owner, permittedDropDownOwner);

    internal bool IsAccessibilityDropDownExpanded(UiElement owner) =>
        _dropDownSession is { IsOpen: true } session && ReferenceEquals(session.Owner, owner);

    internal bool TryGetAccessibilityDropDownChoice(UiElement owner, int index, out string caption,
        out LogicalBounds bounds, out LogicalBounds visible, out long rowAttachment, out long popupGeneration,
        out long sessionVersion)
    {
        caption = string.Empty; bounds = visible = default; rowAttachment = popupGeneration = sessionVersion = 0;
        DropDownListSession? session = _dropDownSession;
        if (IsAccessibilityInputBlocked(owner) || session is null || !ReferenceEquals(session.Owner, owner) ||
            !session.TryGetAccessibilityChoice(index, out caption, out bounds, out visible, out _, out rowAttachment, out sessionVersion)) return false;
        popupGeneration = session.TestingPopupGeneration;
        return true;
    }

    internal bool TrySetAccessibilityDropDownExpanded(UiElement owner, bool expanded)
    {
        if (_state != UiWindowState.Open || IsOwnerModalInputBlocked || IsPromptInputBlocked ||
            owner.OwnerThreadId != _ownerThread || owner.IsDisposed || owner.HasDetachingNodeInSubtree()) return false;
        DropDownListSession? session = _dropDownSession;
        if (expanded)
        {
            if (session is { IsOpen: true }) return ReferenceEquals(session.Owner, owner);
            if (IsAccessibilityInputBlocked() || _context.IsRetained || _geometry is null || _renderSession is null ||
                _menuSession?.HasConsumedReleases == true || _menuBarSession?.HasConsumedReleases == true ||
                HasPendingMenuBarOpen || _menuKeyDebt is not null) return false;
            if (!TryFocus(owner)) return false;
            if (_dropDownSession is { IsOpen: true } opened) return ReferenceEquals(opened.Owner, owner);
            ControlCoordinator? coordinator = _coordinator;
            if (IsAccessibilityInputBlocked() || _context.IsRetained || _geometry is null ||
                _renderSession is null || coordinator is null ||
                _menuSession?.HasConsumedReleases == true || _menuBarSession?.HasConsumedReleases == true ||
                HasPendingMenuBarOpen || _menuKeyDebt is not null || _popupSession is not null ||
                !coordinator.RequestDropDownOpen(owner)) return false;
            CompleteDropDownActivation();
            return _dropDownSession is { IsOpen: true } completed && ReferenceEquals(completed.Owner, owner);
        }
        if (session is null || !ReferenceEquals(session.Owner, owner)) return session is null;
        long captureGeneration = _nativePointerCaptureGeneration;
        RetirePopupSession(session, restoreFocus: true, captureGeneration);
        return !ReferenceEquals(_dropDownSession, session);
    }

    internal bool TrySelectAccessibilityDropDownChoice(UiElement owner, int index, long expectedRowAttachment,
        long expectedPopupGeneration, long expectedSessionVersion)
    {
        DropDownListSession? session = _dropDownSession;
        if (IsAccessibilityInputBlocked(owner) || session is null ||
            !session.TryGetAccessibilityCommit(owner, index, expectedRowAttachment, expectedPopupGeneration,
                expectedSessionVersion, out int displayedRowIndex)) return false;
        return CommitDropDownSession(session, displayedRowIndex, expectedSessionVersion, _nativePointerCaptureGeneration);
    }

    internal void CompleteDropDownActivation(bool pointerReleaseCompleted = false)
    {
        if (_ownerThread != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("Drop-down activation is owner-thread-only.");
        using var operation = EnterOperation();
        ControlCoordinator? coordinator = _coordinator;
        DropDownOpenRequest? request = coordinator?.TakeDropDownOpenRequest(includePointer: pointerReleaseCompleted);
        if (request is null) return;
        bool adopted = false;
        bool activationReserved = false;
        try
        {
            RetireToolTipForInput();
            if (_popupSession is { } previous)
                RetireInactivePopupSession(previous, _nativePointerCaptureGeneration);
            if (_state != UiWindowState.Open || _interactionsStopped || _context.IsRetained || _geometry is null ||
                _renderSession is not { } renderSession || coordinator is null || !ReferenceEquals(coordinator, _coordinator) ||
                _menuSession?.IsModal == true || _menuSession?.HasConsumedReleases == true ||
                _menuBarSession?.IsModal == true || _menuBarSession?.HasConsumedReleases == true ||
                HasPendingMenuBarOpen || _menuKeyDebt is not null || _popupSession is not null ||
                _retiredPopupCaptureGeneration.Keys.Any(retired => retired.HasConsumedReleases) || _dropDownActivationInProgress)
                return;

            coordinator.ReserveMenuOperation();
            _dropDownActivationInProgress = true;
            activationReserved = true;
            IDropDownPopupSession session = request.CreateSession(
                renderSession.PrepareText, renderSession.MeasureText, () => _native?.Invalidate());
            _popupSession = session;
            BindPublicPopupHost(session);
            adopted = true;
            DropDownOpenResult result;
            try
            {
                result = session.TryOpen(CreatePopupOperationContext(session));
            }
            catch
            {
                AbandonPopupActivation(session);
                throw;
            }
            if (result != DropDownOpenResult.Opened) AbandonPopupActivation(session);
        }
        finally
        {
            if (activationReserved) _dropDownActivationInProgress = false;
            if (!adopted)
            {
                try { request.Cancel(); }
                finally { request.Dispose(); }
            }
        }
    }

    private void AbandonPopupActivation(IDropDownPopupSession session)
    {
        if (ReferenceEquals(_popupSession, session)) _popupSession = null;
        session.Dispose();
    }

    private void RetirePopupBeforeSelectionCommit(IDropDownPopupSession session)
    {
        if (!ReferenceEquals(_popupSession, session)) return;
        _popupSession = null;
        EndOwnedMenuNativeOwnership(session);
        if (session.HasConsumedReleases)
            _retiredPopupCaptureGeneration[session] = _nativePointerCaptureGeneration;
    }

    internal bool RouteDropDownKey(DropDownKey key, bool repeat, UiKeyModifiers modifiers)
    {
        if ((key is DropDownKey.Space or DropDownKey.Enter) && _dropDownKeyReleaseDebt.Contains(key)) return true;
        IDropDownPopupSession? session = _popupSession;
        if (session?.IsModal == true)
        {
            if (_state != UiWindowState.Open || _interactionsStopped || _coordinator is null || _geometry is null) return true;
            long captureGeneration = _nativePointerCaptureGeneration;
            DropDownRouteResult route = session.RouteKey(CreatePopupOperationContext(session), key, repeat,
                (modifiers & UiKeyModifiers.Shift) != 0, (modifiers & UiKeyModifiers.Control) != 0,
                (modifiers & UiKeyModifiers.Alt) != 0, (modifiers & UiKeyModifiers.Super) != 0);
            return RoutePopupRoute(session, route, key, captureGeneration, restoreFocusOnNativeContinuation: false);
        }

        if (_state != UiWindowState.Open || _interactionsStopped || _context.IsRetained ||
            _menuSession?.IsModal == true || _menuBarSession?.IsModal == true || HasPendingMenuBarOpen ||
            IsPopupInputBlocked ||
            _dropDownActivationInProgress || _coordinator is null)
            return false;
        bool handled = _coordinator.RouteClosedDropDownKey(key, repeat,
            (modifiers & UiKeyModifiers.Shift) != 0, (modifiers & UiKeyModifiers.Control) != 0,
            (modifiers & UiKeyModifiers.Alt) != 0, (modifiers & UiKeyModifiers.Super) != 0,
            out bool activationRequested);
        if (!handled) return false;
        if (activationRequested)
        {
            if (!repeat && key is (DropDownKey.Space or DropDownKey.Enter)) _dropDownKeyReleaseDebt.Add(key);
            CompleteDropDownActivation();
        }
        return true;
    }

    internal bool RouteDropDownEditorKey(EditorKey key, bool repeat, UiKeyModifiers modifiers)
    {
        if (_popupSession is not AnchoredPopupSession session || !session.IsModal) return false;
        if (_state != UiWindowState.Open || _interactionsStopped || _coordinator is null || _geometry is null) return true;
        long captureGeneration = _nativePointerCaptureGeneration;
        DropDownRouteResult route = session.RouteEditorKey(CreatePopupOperationContext(session), key, repeat,
            (modifiers & UiKeyModifiers.Shift) != 0, (modifiers & UiKeyModifiers.Control) != 0,
            (modifiers & UiKeyModifiers.Alt) != 0, (modifiers & UiKeyModifiers.Super) != 0,
            (coordinator, command, current) => HandleEditorClipboardKey(coordinator, command, stillAdmissible: current));
        return RoutePopupRoute(session, route, DropDownKey.Other, captureGeneration, restoreFocusOnNativeContinuation: false);
    }

    internal bool IsTextRepeatCoordinatorCurrent(ControlCoordinator coordinator) =>
        ReferenceEquals(_coordinator, coordinator) ||
        _popupSession is AnchoredPopupSession { IsModal: true } session && ReferenceEquals(session.Controls, coordinator);

    internal bool IsPublicPopupCoordinator(ControlCoordinator coordinator) =>
        _popupSession is AnchoredPopupSession { IsModal: true } session && ReferenceEquals(session.Controls, coordinator);

    internal ControlCoordinator? PublicPopupCoordinatorForInput =>
        _popupSession is AnchoredPopupSession { IsModal: true } session ? session.Controls : null;

    internal bool RepeatPopupTextInput(ControlCoordinator coordinator, Control target, long attachment,
        long focusRevision, long interactionGeneration, string? text, EditorKey? key, bool shift,
        Func<bool> nativeEligibility, ControlCoordinator.DisableRevisionStamp? disableStamp)
    {
        if (_popupSession is not AnchoredPopupSession session || !session.IsModal ||
            !ReferenceEquals(session.Controls, coordinator)) return false;
        long captureGeneration = _nativePointerCaptureGeneration;
        bool accepted = false;
        DropDownRouteResult route = session.RepeatTextInput(CreatePopupOperationContext(session), target,
            attachment, focusRevision, interactionGeneration, text, key, shift, nativeEligibility,
            disableStamp, out accepted);
        RoutePopupRoute(session, route, DropDownKey.Other, captureGeneration, restoreFocusOnNativeContinuation: false);
        return accepted;
    }

    internal bool RouteDropDownText(string text, bool repeat, UiKeyModifiers modifiers)
    {
        IDropDownPopupSession? session = _popupSession;
        if (session?.IsModal != true) return false;
        if (text == " " && session is not AnchoredPopupSession) return false;
        DropDownOperationContext? operation = _state == UiWindowState.Open && !_interactionsStopped &&
            _coordinator is not null && _geometry is not null ? CreatePopupOperationContext(session) : null;
        long captureGeneration = _nativePointerCaptureGeneration;
        DropDownRouteResult route = session.RouteText(operation, text, repeat,
            (modifiers & UiKeyModifiers.Control) != 0,
            (modifiers & UiKeyModifiers.Alt) != 0, (modifiers & UiKeyModifiers.Super) != 0);
        return operation is null ? route.Route != DropDownRoute.ContinueContent :
            RoutePopupRoute(session, route, DropDownKey.Other, captureGeneration, restoreFocusOnNativeContinuation: false);
    }

    internal bool ConsumeDropDownKeyRelease(DropDownKey key)
    {
        if (_dropDownKeyReleaseDebt.Remove(key)) return true;
        IDropDownPopupSession? session = _popupSession;
        if (session?.IsModal != true) return false;
        long captureGeneration = _nativePointerCaptureGeneration;
        DropDownRouteResult route = session.RouteKeyRelease(CreatePopupOperationContext(session), key);
        return RoutePopupRoute(session, route, key, captureGeneration);
    }

    internal bool HasDropDownKeyReleaseDebt(DropDownKey key) => _dropDownKeyReleaseDebt.Contains(key);

    internal bool ShouldSuppressDropDownCharacter(char value) =>
        value == ' ' && _dropDownKeyReleaseDebt.Contains(DropDownKey.Space) ||
        (value is '\r' or '\n') && _dropDownKeyReleaseDebt.Contains(DropDownKey.Enter);

    internal bool RoutePopupPointer(DropDownPointerEvent input, MenuPointerButton button, double x, double y,
        object? capturedOwner = null)
    {
        IDropDownPopupSession? capturedSession = capturedOwner as IDropDownPopupSession;
        if (capturedOwner is not null && capturedSession is null)
            return false;
        if (capturedOwner is null && input == DropDownPointerEvent.Release)
        {
            foreach (IDropDownPopupSession retired in _retiredPopupCaptureGeneration.Keys.ToArray())
                if (RouteRetiredPopupPointer(retired, input, button)) return true;
        }
        if (_popupSession?.IsModal == true)
            _coordinator?.InvalidateTextWordClickCandidate();
        IDropDownPopupSession? session = _popupSession;
        if (capturedSession is not null && !ReferenceEquals(session, capturedSession))
            return RouteRetiredPopupPointer(capturedSession, input, button);
        long captureGeneration = _nativePointerCaptureGeneration;
        if (input == DropDownPointerEvent.Release && session?.ConsumeMatchingRelease(button) == true)
        {
            if (!session.HasConsumedReleases && !session.HasTrackedPointerPress)
                RetireReleasedPopupSession(session, captureGeneration);
            return true;
        }
        if (session?.IsModal != true) return capturedOwner is not null;
        if (_state != UiWindowState.Open || _interactionsStopped) return true;
        bool canContinueNativeInput = input == DropDownPointerEvent.Press && _nativePointerCaptureOwner is null &&
            !session.HasConsumedReleases && !session.HasTrackedPointerPress;
        DropDownRouteResult route = session.RoutePointer(CreatePopupOperationContext(session), input, button, x, y,
            canContinueNativeInput);
        RetireInactivePopupSession(session, captureGeneration);
        if (!ReferenceEquals(_popupSession, session))
            return route.Route is not (DropDownRoute.ContinueContent or DropDownRoute.CancelContinueNative);
        if (input == DropDownPointerEvent.Press && route.Route == DropDownRoute.Consumed && button.Kind == MenuPointerButtonKind.Left)
            TryAcquirePopupPointerCapture(session, captureGeneration,
                () => ReferenceEquals(_popupSession, session) && session.IsModal);
        if (input == DropDownPointerEvent.Release && route.Route != DropDownRoute.Commit && session.IsModal &&
            !session.HasConsumedReleases && !session.HasTrackedPointerPress)
            ReleaseOwnedMenuPointerCapture(session, captureGeneration);
        if (route.Route is DropDownRoute.Cancel or DropDownRoute.CancelContinueNative or DropDownRoute.CancelContinueTab)
            RetirePopupSession(session, restoreFocus: true, captureGeneration);
        if (input == DropDownPointerEvent.Press && session.HasConsumedRelease(button) && ReferenceEquals(_popupSession, session) &&
            _nativePointerCaptureOwner is null)
            TryAcquirePopupPointerCapture(session, captureGeneration,
                () => ReferenceEquals(_popupSession, session) && session.HasConsumedRelease(button));
        if (route.Route == DropDownRoute.Commit) CommitPendingPopupSession(session, captureGeneration);
        return route.Route is not (DropDownRoute.ContinueContent or DropDownRoute.CancelContinueNative);
    }

    internal bool RouteCapturedPointerRelease(MenuPointerButton button, double x, double y)
    {
        object? captureOwner = _nativePointerCaptureOwner;
        if (captureOwner is ContextMenuSession)
        {
            if (!HasOwnedMenuPointerRelease(button)) return false;
            RouteMenuPointer(UiMenuPointerEvent.Release, button, x, y);
            return true;
        }
        if (captureOwner is not IDropDownPopupSession) return false;
        return RoutePopupPointer(DropDownPointerEvent.Release, button, x, y, captureOwner);
    }

    internal bool RouteOrdinaryPointerDown(double x, double y, MenuPointerButton button)
    {
        if (RoutePromptPointerDown(x, y, primary: true, button: button.Kind)) return true;
        if (RouteMenuPointer(UiMenuPointerEvent.Press, button, x, y)) return true;
        return RoutePopupPointer(DropDownPointerEvent.Press, button, x, y);
    }

    internal bool RouteOrdinaryPointerMove(double x, double y, out bool promptHandled, out bool menuHandled)
    {
        promptHandled = RoutePromptPointerMove(x, y);
        if (promptHandled) { menuHandled = false; return true; }
        menuHandled = RouteMenuPointer(UiMenuPointerEvent.Move, default, x, y);
        return menuHandled || RoutePopupPointer(DropDownPointerEvent.Move, default, x, y);
    }

    internal bool RouteOrdinaryPointerUp(double x, double y, MenuPointerButton button)
    {
        if (RoutePromptPointerUp(x, y, button.Kind)) return true;
        if (RouteMenuPointer(UiMenuPointerEvent.Release, button, x, y)) return true;
        return RoutePopupPointer(DropDownPointerEvent.Release, button, x, y);
    }

    internal bool RouteDropDownWheel(double x, double y, double dx, double dy, bool shift)
    {
        IDropDownPopupSession? session = _popupSession;
        if (session?.IsModal != true) return false;
        if (_state != UiWindowState.Open || _interactionsStopped) return true;
        long captureGeneration = _nativePointerCaptureGeneration;
        DropDownRouteResult route = session.RouteWheel(CreatePopupOperationContext(session), x, y, dx, dy, shift);
        return RoutePopupRoute(session, route, DropDownKey.Other, captureGeneration, restoreFocusOnNativeContinuation: false);
    }

    internal ControlFrame? CapturePopupOverlay(IDropDownPopupSession session)
    {
        long captureGeneration = _nativePointerCaptureGeneration;
        long geometryRevision = _interactionGeometryRevision;
        ControlFrame? frame = null;
        try
        {
            try
            {
                frame = session.Capture(() => ReferenceEquals(_popupSession, session));
            }
            finally { RetireInactivePopupSession(session, captureGeneration); }
            if (frame is null) return null;
            if (!ReferenceEquals(_popupSession, session) || !session.IsOpen ||
                session.GeometryRevision != geometryRevision ||
                _interactionGeometryRevision != geometryRevision) return null;
            ControlFrame? result = frame;
            frame = null;
            return result;
        }
        finally { frame?.Dispose(); }
    }

    internal void CancelDropDownInput(bool restoreFocus)
    {
        if (_ownerThread != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("Drop-down cancellation is owner-thread-only.");
        DropDownOpenRequest? pending = _coordinator?.TakeDropDownOpenRequest(includePointer: true);
        if (pending is not null)
        {
            try { pending.Cancel(); }
            finally { pending.Dispose(); }
        }
        CancelPopupInput(restoreFocus);
    }

    private bool CommitDropDownSession(DropDownListSession session, int index, long version, long captureGeneration)
        => CommitDropDownSession(session, () => session.Commit(CreatePopupOperationContext(session), index, version), captureGeneration);

    private bool CommitDropDownSession(DropDownListSession session, Func<bool> commit, long captureGeneration)
    {
        if (!ReferenceEquals(_popupSession, session) || _nativePointerCaptureGeneration != captureGeneration ||
            _state != UiWindowState.Open || _coordinator is null || _geometry is null)
            return false;
        bool committed = false;
        try { committed = commit(); }
        finally { CompletePopupCommit(session, captureGeneration); }
        return committed;
    }

    private DropDownHostFacts ReadPopupHostFacts()
    {
        UiNativeInputFacts facts = _native?.ReadInputFacts() ?? default;
        return new(facts.HostAlive && _state == UiWindowState.Open && !_interactionsStopped && !_context.IsRetained,
            _state == UiWindowState.Open && facts.Active && !_interactionsStopped && !_context.IsRetained,
            facts.KeyboardFocused, facts.NativeGestureActive, facts.NativeInputBlocked,
            _coordinator is not null, _interactionGeometryRevision);
    }

}
