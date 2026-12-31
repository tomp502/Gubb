using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Ui;

namespace Gubb.Hosting;

public sealed partial class UiWindow
{
    private void SetPopupInputCueModality(bool show)
    {
        _coordinator?.SetShowFocusCues(show);
        _popupSession?.Controls?.SetShowFocusCues(show);
    }

    private AnchoredPopupSession? ActivePublicPopup =>
        _popupSession is AnchoredPopupSession { IsModal: true } session ? session : null;

    private IPopupSession? _popupSession;
    private readonly Dictionary<IPopupSession, long> _retiredPopupCaptureGeneration = new(ReferenceEqualityComparer.Instance);

    // The typed views serve the existing list accessibility and popup test observations.
    private DropDownListSession? _dropDownSession => _popupSession as DropDownListSession;
    private DatePickerSession? _datePickerSession => _popupSession as DatePickerSession;

    internal bool IsPopupInputBlocked => _popupSession?.IsModal == true ||
        _popupSession?.HasConsumedReleases == true || _retiredPopupCaptureGeneration.Keys.Any(session => session.HasConsumedReleases);

    private void BindPublicPopupHost(IPopupSession session)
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
    /// <returns><see langword="true"/> if Gubb accepts the request. This does not guarantee that the popup opens.</returns>
    /// <remarks>Gubb focuses the anchor for a keyboard request and waits for a pointer click to finish for a mouse request.
    /// If there is no room to place the popup, Gubb can skip the content factory even after accepting the request.
    /// The popup is modal to its window. Dismissing it returns focus to the anchor if the anchor is still eligible.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="anchor"/> or <paramref name="createContent"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A size is not positive and finite.</exception>
    /// <exception cref="InvalidOperationException">The call is not on the window owner thread or the window is not open.</exception>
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
            _popupActivationInProgress || _ownerThread != Environment.CurrentManagedThreadId ||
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
            _renderSession is null || !coordinator.TryGetPopupOwnerPlacement(anchor,
                out LogicalBounds bounds, out LogicalBounds clip, completedLayoutOnly: true)) return false;

        ControlCoordinator.MenuInputState focus = coordinator.CaptureMenuInputState();
        if (!ReferenceEquals(focus.Focus, anchor) || focus.FocusAttachment != anchor.AttachmentVersion) return false;
        var request = new PopupOpenRequest(anchor, coordinator,
            pointerClick ? PopupInvocation.Pointer : PopupInvocation.Keyboard,
            bounds, clip, focus.FocusRevision, width, height, createContent);
        bool admitted = coordinator.QueuePublicPopupOpenRequest(request);
        if (admitted && !pointerClick) CompletePopupActivation();
        return admitted;
    }

    private PopupOperationContext CreatePopupOperationContext(IPopupSession session)
    {
        ControlCoordinator coordinator = _coordinator!;
        UiGeometrySnapshot geometry = _geometry!;
        return new(coordinator, geometry.Public.ContentBounds, _interactionGeometryRevision,
            () => ReadWindowHostFacts(coordinator),
            () => { if (_state == UiWindowState.Open && ReferenceEquals(_coordinator, coordinator) && _geometry is { } current) UpdateCoordinator(current.Public.ContentBounds); },
            () => EndOwnedMenuNativeOwnership(session), () => _native?.Invalidate(),
            () => RetirePopupBeforeSelectionCommit(session));
    }

    private bool RoutePopupRoute(IPopupSession session, PopupRouteResult route, PopupKey key,
        long captureGeneration, bool restoreFocusOnNativeContinuation = true)
    {
        RetireInactivePopupSession(session, captureGeneration);
        if (!ReferenceEquals(_popupSession, session))
            return route.Route is not (PopupRoute.ContinueContent or PopupRoute.CancelContinueNative);
        switch (route.Route)
        {
            case PopupRoute.Cancel:
                RetirePopupSession(session, restoreFocus: key == PopupKey.Escape, captureGeneration);
                return true;
            case PopupRoute.CancelContinueTab:
                RetirePopupSession(session, restoreFocus: true, captureGeneration);
                return false;
            case PopupRoute.CancelContinueNative:
                RetirePopupSession(session, restoreFocus: restoreFocusOnNativeContinuation, captureGeneration);
                return false;
            case PopupRoute.Commit:
                if (key == PopupKey.Enter) _popupKeyReleaseDebt.Add(PopupKey.Enter);
                CommitPendingPopupSession(session, captureGeneration);
                return true;
            case PopupRoute.ContinueContent: return false;
            default: return true;
        }
    }

    private bool CommitPendingPopupSession(IPopupSession session, long captureGeneration) =>
        CommitPopupSession(session, captureGeneration,
            () => session.CommitPending(CreatePopupOperationContext(session)));

    private void CompletePopupCommit(IPopupSession session, long captureGeneration)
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

    private void RetirePopupSession(IPopupSession session, bool restoreFocus, long captureGeneration)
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

    private void RetireInactivePopupSession(IPopupSession session, long captureGeneration)
    {
        RetireReleasedPopupSession(session, captureGeneration);
    }

    private bool RetireReleasedPopupSession(IPopupSession session, long captureGeneration)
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

    private void CompletePopupTerminally(IPopupSession session, long captureGeneration)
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

    private void RetainPopupReleaseDebt(IPopupSession session, long generation)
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

    private bool RouteRetiredPopupPointer(IPopupSession session, PopupPointerEvent input, MenuPointerButton button)
    {
        if (input != PopupPointerEvent.Release || !_retiredPopupCaptureGeneration.ContainsKey(session) ||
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
        IPopupSession? active = _popupSession;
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
        foreach (IPopupSession retired in _retiredPopupCaptureGeneration.Keys.ToArray())
        {
            retired.CancelConsumedReleases();
            ReleaseOwnedPopupPointerCapture(retired);
            _retiredPopupCaptureGeneration.Remove(retired);
            retired.Dispose();
        }
        if (_popupSession is null || ReferenceEquals(_popupSession, active)) _popupKeyReleaseDebt.Clear();
    }

    private void DisposePopupInteractions(ref Exception? failure)
    {
        IPopupSession? active = _popupSession;
        _popupSession = null;
        if (active is not null)
        {
            try { ReleaseOwnedPopupPointerCapture(active); }
            catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
            try { active.Dispose(); }
            catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
        }
        foreach (IPopupSession retired in _retiredPopupCaptureGeneration.Keys.ToArray())
        {
            _retiredPopupCaptureGeneration.Remove(retired);
            try { ReleaseOwnedPopupPointerCapture(retired); }
            catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
            try { retired.Dispose(); }
            catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
        }
    }
    private readonly HashSet<PopupKey> _popupKeyReleaseDebt = [];
    private bool _popupActivationInProgress;

    internal bool IsModalInputBlocked => _interactionsStopped || _popupActivationInProgress ||
        IsPopupInputBlocked;

    internal bool CanContinueSuggestionsEditorInput
    {
        get
        {
            IPopupSession? session = _popupSession;
            return _state == UiWindowState.Open && !_interactionsStopped && !_popupActivationInProgress &&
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

    internal void CompletePendingPopupRequest(ControlCoordinator coordinator,
        UiElement? focusedAtInputStart, long focusRevision)
    {
        if (!ReferenceEquals(_coordinator, coordinator) || focusedAtInputStart is not Control focused ||
            !coordinator.CompletePendingPopupRequest(focused, focusRevision)) return;
        if (_popupSession is { } popup && popup.CanContinueContentInput(CreatePopupOperationContext(popup)))
            RetirePopupSession(popup, restoreFocus: false, _nativePointerCaptureGeneration);
        CompletePopupActivation();
    }

    internal bool IsAccessibilityInputBlocked(UiElement? permittedPopupOwner = null) =>
        _state != UiWindowState.Open || _interactionsStopped || _popupActivationInProgress ||
        IsOwnerModalInputBlocked || IsPromptInputBlocked || _retiredPopupCaptureGeneration.Keys.Any(session => session.HasConsumedReleases) ||
        _menuSession?.IsModal == true || _menuBarSession?.IsModal == true ||
        _popupSession?.IsModal == true && !ReferenceEquals(_popupSession.Owner, permittedPopupOwner);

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
                !coordinator.RequestPopupOpen(owner)) return false;
            CompletePopupActivation();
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
        return CommitPopupSession(session, _nativePointerCaptureGeneration,
            () => session.Commit(CreatePopupOperationContext(session), displayedRowIndex, expectedSessionVersion));
    }

    internal void CompletePopupActivation(bool pointerReleaseCompleted = false)
    {
        if (_ownerThread != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("Drop-down activation is owner-thread-only.");
        using var operation = EnterOperation();
        ControlCoordinator? coordinator = _coordinator;
        PopupOpenRequest? request = coordinator?.TakePopupOpenRequest(includePointer: pointerReleaseCompleted);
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
                _retiredPopupCaptureGeneration.Keys.Any(retired => retired.HasConsumedReleases) || _popupActivationInProgress)
                return;

            coordinator.ReserveMenuOperation();
            _popupActivationInProgress = true;
            activationReserved = true;
            IPopupSession session = request.CreateSession(
                renderSession.PrepareText, renderSession.MeasureText, () => _native?.Invalidate(),
                (root, changed, styleViewport) => CreateHostedCoordinator(root, changed, renderSession,
                    arrange: null, styleViewport, includeWindowCallbacks: false));
            _popupSession = session;
            BindPublicPopupHost(session);
            adopted = true;
            PopupOpenResult result;
            try
            {
                result = session.TryOpen(CreatePopupOperationContext(session));
            }
            catch
            {
                AbandonPopupActivation(session);
                throw;
            }
            if (result == PopupOpenResult.Opened && ReferenceEquals(_popupSession, session) &&
                ReferenceEquals(_coordinator, coordinator) && session.Controls is { } popupCoordinator)
                popupCoordinator.SetShowFocusCues(coordinator.ShowFocusCues);
            if (result != PopupOpenResult.Opened) AbandonPopupActivation(session);
        }
        finally
        {
            if (activationReserved) _popupActivationInProgress = false;
            if (!adopted)
            {
                try { request.Cancel(); }
                finally { request.Dispose(); }
            }
        }
    }

    private void AbandonPopupActivation(IPopupSession session)
    {
        if (ReferenceEquals(_popupSession, session)) _popupSession = null;
        session.Dispose();
    }

    private void RetirePopupBeforeSelectionCommit(IPopupSession session)
    {
        if (!ReferenceEquals(_popupSession, session)) return;
        _popupSession = null;
        EndOwnedMenuNativeOwnership(session);
        if (session.HasConsumedReleases)
            _retiredPopupCaptureGeneration[session] = _nativePointerCaptureGeneration;
    }

    internal bool RoutePopupKey(PopupKey key, bool repeat, UiKeyModifiers modifiers,
        bool offerFocusedNavigation = false, PopupCoordinatorKeyRoute? ordinaryRoute = null)
    {
        if ((key is PopupKey.Space or PopupKey.Enter) && _popupKeyReleaseDebt.Contains(key)) return true;
        IPopupSession? session = _popupSession;
        if (session?.IsModal == true)
        {
            if (_state != UiWindowState.Open || _interactionsStopped || _coordinator is null || _geometry is null) return true;
            SetPopupInputCueModality(show: true);
            if (!ReferenceEquals(_popupSession, session)) return true;
            long captureGeneration = _nativePointerCaptureGeneration;
            PopupRouteResult route = session.RouteKey(CreatePopupOperationContext(session), key, repeat,
                (modifiers & UiKeyModifiers.Shift) != 0, (modifiers & UiKeyModifiers.Control) != 0,
                (modifiers & UiKeyModifiers.Alt) != 0, (modifiers & UiKeyModifiers.Super) != 0,
                ordinaryRoute);
            return RoutePopupRoute(session, route, key, captureGeneration, restoreFocusOnNativeContinuation: false);
        }

        if (_state != UiWindowState.Open || _interactionsStopped || _context.IsRetained ||
            _menuSession?.IsModal == true || _menuBarSession?.IsModal == true || HasPendingMenuBarOpen ||
            IsPopupInputBlocked ||
            _popupActivationInProgress || _coordinator is null)
            return false;
        bool handled = _coordinator.RouteClosedPopupKey(key, repeat,
            (modifiers & UiKeyModifiers.Shift) != 0, (modifiers & UiKeyModifiers.Control) != 0,
            (modifiers & UiKeyModifiers.Alt) != 0, (modifiers & UiKeyModifiers.Super) != 0,
            out bool activationRequested, offerFocusedNavigation);
        if (!handled) return false;
        if (activationRequested)
        {
            if (!repeat && key is (PopupKey.Space or PopupKey.Enter)) _popupKeyReleaseDebt.Add(key);
            CompletePopupActivation();
        }
        return true;
    }

    internal bool IsTextRepeatCoordinatorCurrent(ControlCoordinator coordinator) =>
        ReferenceEquals(_coordinator, coordinator) ||
        ReferenceEquals(ActivePublicPopup?.Controls, coordinator);

    internal bool IsPublicPopupCoordinator(ControlCoordinator coordinator) =>
        ReferenceEquals(ActivePublicPopup?.Controls, coordinator);

    internal ControlCoordinator? PublicPopupCoordinatorForInput => ActivePublicPopup?.Controls;

    internal bool RepeatPopupTextInput(ControlCoordinator coordinator, Control target, long attachment,
        long focusRevision, long interactionGeneration, string? text, EditorKey? key, bool shift,
        Func<bool> nativeEligibility, ControlCoordinator.DisableRevisionStamp? disableStamp)
    {
        if (ActivePublicPopup is not { } session ||
            !ReferenceEquals(session.Controls, coordinator)) return false;
        long captureGeneration = _nativePointerCaptureGeneration;
        bool accepted = false;
        PopupRouteResult route = session.RepeatTextInput(CreatePopupOperationContext(session), target,
            attachment, focusRevision, interactionGeneration, text, key, shift, nativeEligibility,
            disableStamp, out accepted);
        RoutePopupRoute(session, route, PopupKey.Other, captureGeneration, restoreFocusOnNativeContinuation: false);
        return accepted;
    }

    internal bool RoutePopupText(string text, bool repeat, UiKeyModifiers modifiers,
        PopupCoordinatorTextRoute? ordinaryRoute = null)
    {
        IPopupSession? session = _popupSession;
        if (session?.IsModal != true) return false;
        if (text == " " && ActivePublicPopup is null) return false;
        PopupOperationContext? operation = _state == UiWindowState.Open && !_interactionsStopped &&
            _coordinator is not null && _geometry is not null ? CreatePopupOperationContext(session) : null;
        long captureGeneration = _nativePointerCaptureGeneration;
        PopupRouteResult route = session.RouteText(operation, text, repeat,
            (modifiers & UiKeyModifiers.Control) != 0,
            (modifiers & UiKeyModifiers.Alt) != 0, (modifiers & UiKeyModifiers.Super) != 0,
            ordinaryRoute);
        return operation is null ? route.Route != PopupRoute.ContinueContent :
            RoutePopupRoute(session, route, PopupKey.Other, captureGeneration, restoreFocusOnNativeContinuation: false);
    }

    internal bool ConsumePopupKeyRelease(PopupKey key)
    {
        if (_popupKeyReleaseDebt.Remove(key)) return true;
        IPopupSession? session = _popupSession;
        if (session?.IsModal != true) return false;
        long captureGeneration = _nativePointerCaptureGeneration;
        PopupRouteResult route = session.RouteKeyRelease(CreatePopupOperationContext(session), key);
        return RoutePopupRoute(session, route, key, captureGeneration);
    }

    internal bool HasPopupKeyReleaseDebt(PopupKey key) => _popupKeyReleaseDebt.Contains(key);

    internal bool ShouldSuppressPopupCharacter(char value) =>
        value == ' ' && _popupKeyReleaseDebt.Contains(PopupKey.Space) ||
        (value is '\r' or '\n') && _popupKeyReleaseDebt.Contains(PopupKey.Enter);

    internal bool RoutePopupPointer(PopupPointerEvent input, MenuPointerButton button, double x, double y,
        object? capturedOwner = null, bool shift = false, bool control = false, bool alt = false,
        bool super = false, PointerClickInfo? clickInfo = null)
    {
        IPopupSession? capturedSession = capturedOwner as IPopupSession;
        if (capturedOwner is not null && capturedSession is null)
            return false;
        if (capturedOwner is null && input == PopupPointerEvent.Release)
        {
            foreach (IPopupSession retired in _retiredPopupCaptureGeneration.Keys.ToArray())
                if (RouteRetiredPopupPointer(retired, input, button)) return true;
        }
        if (_popupSession?.IsModal == true)
            _coordinator?.InvalidateTextWordClickCandidate();
        IPopupSession? session = _popupSession;
        if (capturedSession is not null && !ReferenceEquals(session, capturedSession))
            return RouteRetiredPopupPointer(capturedSession, input, button);
        long captureGeneration = _nativePointerCaptureGeneration;
        if (input == PopupPointerEvent.Release && session?.ConsumeMatchingRelease(button) == true)
        {
            if (!session.HasConsumedReleases && !session.HasTrackedPointerPress)
                RetireReleasedPopupSession(session, captureGeneration);
            return true;
        }
        if (session?.IsModal != true) return capturedOwner is not null;
        if (_state != UiWindowState.Open || _interactionsStopped) return true;
        if (input == PopupPointerEvent.Press)
        {
            SetPopupInputCueModality(show: false);
            if (!ReferenceEquals(_popupSession, session)) return true;
        }
        bool canContinueNativeInput = input == PopupPointerEvent.Press && _nativePointerCaptureOwner is null &&
            !session.HasConsumedReleases && !session.HasTrackedPointerPress;
        PopupRouteResult route = session.RoutePointer(CreatePopupOperationContext(session), input, button, x, y,
            canContinueNativeInput, shift, control, alt, super, clickInfo);
        RetireInactivePopupSession(session, captureGeneration);
        if (!ReferenceEquals(_popupSession, session))
            return route.Route is not (PopupRoute.ContinueContent or PopupRoute.CancelContinueNative);
        if (input == PopupPointerEvent.Press && route.Route == PopupRoute.Consumed && button.Kind == MenuPointerButtonKind.Left)
            TryAcquirePopupPointerCapture(session, captureGeneration,
                () => ReferenceEquals(_popupSession, session) && session.IsModal);
        if (input == PopupPointerEvent.Release && route.Route != PopupRoute.Commit && session.IsModal &&
            !session.HasConsumedReleases && !session.HasTrackedPointerPress)
            ReleaseOwnedMenuPointerCapture(session, captureGeneration);
        if (route.Route is PopupRoute.Cancel or PopupRoute.CancelContinueNative or PopupRoute.CancelContinueTab)
            RetirePopupSession(session, restoreFocus: true, captureGeneration);
        if (input == PopupPointerEvent.Press && session.HasConsumedRelease(button) && ReferenceEquals(_popupSession, session) &&
            _nativePointerCaptureOwner is null)
            TryAcquirePopupPointerCapture(session, captureGeneration,
                () => ReferenceEquals(_popupSession, session) && session.HasConsumedRelease(button));
        if (route.Route == PopupRoute.Commit) CommitPendingPopupSession(session, captureGeneration);
        return route.Route is not (PopupRoute.ContinueContent or PopupRoute.CancelContinueNative);
    }

    internal bool RouteCapturedPointerRelease(MenuPointerButton button, double x, double y,
        bool shift = false, bool control = false, bool alt = false, bool super = false)
    {
        object? captureOwner = _nativePointerCaptureOwner;
        if (captureOwner is ContextMenuSession)
        {
            if (!HasOwnedMenuPointerRelease(button)) return false;
            RouteMenuPointer(UiMenuPointerEvent.Release, button, x, y);
            return true;
        }
        if (captureOwner is not IPopupSession) return false;
        return RoutePopupPointer(PopupPointerEvent.Release, button, x, y, captureOwner,
            shift, control, alt, super);
    }

    internal bool RouteOrdinaryPointerDown(double x, double y, MenuPointerButton button,
        bool shift = false, bool control = false, bool alt = false, bool super = false,
        PointerClickInfo? clickInfo = null)
    {
        if (RoutePromptPointerDown(x, y, primary: true, button: button.Kind)) return true;
        if (RouteMenuPointer(UiMenuPointerEvent.Press, button, x, y)) return true;
        return RoutePopupPointer(PopupPointerEvent.Press, button, x, y,
            shift: shift, control: control, alt: alt, super: super, clickInfo: clickInfo);
    }

    internal bool RouteOrdinaryPointerMove(double x, double y, out bool promptHandled, out bool menuHandled)
    {
        promptHandled = RoutePromptPointerMove(x, y);
        if (promptHandled) { menuHandled = false; return true; }
        menuHandled = RouteMenuPointer(UiMenuPointerEvent.Move, default, x, y);
        return menuHandled || RoutePopupPointer(PopupPointerEvent.Move, default, x, y);
    }

    internal bool RouteOrdinaryPointerUp(double x, double y, MenuPointerButton button,
        bool shift = false, bool control = false, bool alt = false, bool super = false)
    {
        if (RoutePromptPointerUp(x, y, button.Kind)) return true;
        if (RouteMenuPointer(UiMenuPointerEvent.Release, button, x, y)) return true;
        return RoutePopupPointer(PopupPointerEvent.Release, button, x, y,
            shift: shift, control: control, alt: alt, super: super);
    }

    internal bool RoutePopupWheel(double x, double y, double dx, double dy, bool shift,
        bool control = false, bool alt = false, bool super = false, PopupWheelDelta? nativeDelta = null)
    {
        IPopupSession? session = _popupSession;
        if (session?.IsModal != true) return false;
        if (_state != UiWindowState.Open || _interactionsStopped) return true;
        long captureGeneration = _nativePointerCaptureGeneration;
        PopupRouteResult route = session.RouteWheel(CreatePopupOperationContext(session), x, y, dx, dy,
            shift, control, alt, super, nativeDelta);
        return RoutePopupRoute(session, route, PopupKey.Other, captureGeneration, restoreFocusOnNativeContinuation: false);
    }

    internal ControlFrame? CapturePopupOverlay(IPopupSession session)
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
        PopupOpenRequest? pending = _coordinator?.TakePopupOpenRequest(includePointer: true);
        if (pending is not null)
        {
            try { pending.Cancel(); }
            finally { pending.Dispose(); }
        }
        CancelPopupInput(restoreFocus);
    }

    private bool CommitPopupSession(IPopupSession session, long captureGeneration, Func<bool> commit)
    {
        if (!ReferenceEquals(_popupSession, session) || _nativePointerCaptureGeneration != captureGeneration ||
            _state != UiWindowState.Open || _coordinator is null || _geometry is null) return false;
        try { return commit(); }
        finally { CompletePopupCommit(session, captureGeneration); }
    }

}
