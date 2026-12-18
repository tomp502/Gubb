using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Ui;

namespace Gubb.Hosting;

public sealed partial class UiWindow
{
    private DropDownListSession? _dropDownSession;
    private readonly HashSet<DropDownKey> _dropDownKeyReleaseDebt = [];
    private bool _dropDownActivationInProgress;

    internal bool IsDropDownInputBlocked => _interactionsStopped || _dropDownActivationInProgress ||
        _dropDownSession?.IsModal == true || IsDatePickerInputBlocked;

    internal bool CanContinueSuggestionsEditorInput => _state == UiWindowState.Open && !_interactionsStopped &&
        !_dropDownActivationInProgress && !IsOwnerModalInputBlocked && !IsPromptInputBlocked &&
        _menuSession?.IsModal != true && _menuBarSession?.IsModal != true && !HasPendingMenuBarOpen &&
        !IsDatePickerInputBlocked && _dropDownSession is { IsSuggestions: true } session &&
        _coordinator is not null && _geometry is not null &&
        session.CanContinueSuggestionsEditorInput(CreateDropDownOperationContext(session));

    internal bool CanRouteOrdinaryKeyInput => !IsMenuInputBlocked &&
        !IsPromptInputBlocked || CanContinueSuggestionsEditorInput;

    internal void CompletePendingDropDownRequest(ControlCoordinator coordinator,
        Control? focusedAtInputStart, long focusRevision)
    {
        if (!ReferenceEquals(_coordinator, coordinator) ||
            !coordinator.CompletePendingDropDownRequest(focusedAtInputStart, focusRevision)) return;
        if (_dropDownSession is { IsSuggestions: true } suggestions)
            RetireDropDownSession(suggestions, restoreFocus: false, _nativePointerCaptureGeneration);
        CompleteDropDownActivation();
    }

    internal bool IsAccessibilityInputBlocked(UiElement? permittedDropDownOwner = null) =>
        _state != UiWindowState.Open || _interactionsStopped || _dropDownActivationInProgress ||
        IsOwnerModalInputBlocked || IsPromptInputBlocked || IsDatePickerInputBlocked ||
        _menuSession?.IsModal == true || _menuBarSession?.IsModal == true ||
        _dropDownSession?.IsModal == true && !ReferenceEquals(_dropDownSession.Owner, permittedDropDownOwner);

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
                HasPendingMenuBarOpen || _menuKeyDebt is not null ||
                !coordinator.RequestDropDownOpen(owner)) return false;
            CompleteDropDownActivation();
            return _dropDownSession is { IsOpen: true } completed && ReferenceEquals(completed.Owner, owner);
        }
        if (session is null || !ReferenceEquals(session.Owner, owner)) return session is null;
        long captureGeneration = _nativePointerCaptureGeneration;
        RetireDropDownSession(session, restoreFocus: true, captureGeneration);
        return !ReferenceEquals(_dropDownSession, session);
    }

    internal bool TrySelectAccessibilityDropDownChoice(UiElement owner, int index, long expectedRowAttachment,
        long expectedPopupGeneration, long expectedSessionVersion)
    {
        DropDownListSession? session = _dropDownSession;
        if (IsAccessibilityInputBlocked(owner) || session is null ||
            !ReferenceEquals(session.Owner, owner) || session.TestingPopupGeneration != expectedPopupGeneration ||
            session.AccessibilityVersion != expectedSessionVersion ||
            !session.TryGetAccessibilityChoice(index, out _, out _, out _, out int displayedRowIndex, out long rowAttachment, out _) ||
            rowAttachment != expectedRowAttachment || !owner.IsEnabled || owner.IsDisposed || owner.HasDetachingNodeInSubtree()) return false;
        int count = owner.DropDownChoiceCount;
        if ((uint)index >= (uint)count) return false;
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
            if (_state != UiWindowState.Open || _interactionsStopped || _context.IsRetained || _geometry is null ||
                _renderSession is not { } renderSession || coordinator is null || !ReferenceEquals(coordinator, _coordinator) ||
                _menuSession?.IsModal == true || _menuSession?.HasConsumedReleases == true ||
                _menuBarSession?.IsModal == true || _menuBarSession?.HasConsumedReleases == true ||
                HasPendingMenuBarOpen || _menuKeyDebt is not null || _dropDownSession?.IsModal == true ||
                _dropDownSession?.HasConsumedReleases == true || IsDatePickerInputBlocked || _dropDownActivationInProgress)
                return;

            coordinator.ReserveMenuOperation();
            _dropDownActivationInProgress = true;
            activationReserved = true;
            if (request.Owner is DatePicker)
                CompleteDatePickerActivation(request, renderSession, out adopted);
            else
                CompleteDropDownListActivation(request, renderSession, out adopted);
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

    private void CompleteDropDownListActivation(DropDownOpenRequest request, IUiRenderSession renderSession,
        out bool requestAdopted)
    {
        requestAdopted = false;
        DropDownListSession session = new(request, renderSession.PrepareText, renderSession.MeasureText,
            () => _native?.Invalidate());
        requestAdopted = true;
        _dropDownSession = session;
        DropDownOpenResult result;
        try { result = session.TryOpen(CreateDropDownOperationContext(session)); }
        catch
        {
            AbandonDropDownListActivation(session);
            throw;
        }
        if (result != DropDownOpenResult.Opened)
        {
            AbandonDropDownListActivation(session);
        }
    }

    private void AbandonDropDownListActivation(DropDownListSession session)
    {
        if (ReferenceEquals(_dropDownSession, session)) _dropDownSession = null;
        session.Dispose();
    }

    internal bool RouteDropDownKey(DropDownKey key, bool repeat, UiKeyModifiers modifiers)
    {
        if ((key is DropDownKey.Space or DropDownKey.Enter) && _dropDownKeyReleaseDebt.Contains(key)) return true;
        DatePickerSession? dateSession = _datePickerSession;
        if (dateSession?.IsModal == true)
        {
            if (_state != UiWindowState.Open || _interactionsStopped) return true;
            DatePickerRouteResult dateRoute = dateSession.RouteKey(CreateDatePickerOperationContext(dateSession), key, repeat,
                (modifiers & UiKeyModifiers.Shift) != 0, (modifiers & UiKeyModifiers.Control) != 0,
                (modifiers & UiKeyModifiers.Alt) != 0, (modifiers & UiKeyModifiers.Super) != 0);
            return RouteDatePickerRoute(dateSession, dateRoute, key);
        }
        DropDownListSession? session = _dropDownSession;
        if (session?.IsModal == true)
        {
            if (_state != UiWindowState.Open || _interactionsStopped || _coordinator is null || _geometry is null) return true;
            long captureGeneration = _nativePointerCaptureGeneration;
            DropDownRouteResult route = session.RouteKey(CreateDropDownOperationContext(session), key, repeat,
                (modifiers & UiKeyModifiers.Shift) != 0, (modifiers & UiKeyModifiers.Control) != 0,
                (modifiers & UiKeyModifiers.Alt) != 0, (modifiers & UiKeyModifiers.Super) != 0);
            RetireInactiveDropDownSession(session, captureGeneration);
            switch (route.Route)
            {
                case DropDownRoute.Cancel:
                    RetireDropDownSession(session, restoreFocus: key == DropDownKey.Escape, captureGeneration: captureGeneration);
                    return true;
                case DropDownRoute.CancelContinueTab:
                    RetireDropDownSession(session, restoreFocus: true, captureGeneration: captureGeneration);
                    return false;
                case DropDownRoute.CancelContinueNative:
                    RetireDropDownSession(session, restoreFocus: false, captureGeneration: captureGeneration);
                    return false;
                case DropDownRoute.Commit:
                    if (key == DropDownKey.Enter) _dropDownKeyReleaseDebt.Add(DropDownKey.Enter);
                    CommitPendingDropDownSession(session, captureGeneration);
                    return true;
                case DropDownRoute.ContinueContent: return false;
                default: return true;
            }
        }

        if (_state != UiWindowState.Open || _interactionsStopped || _context.IsRetained ||
            _menuSession?.IsModal == true || _menuBarSession?.IsModal == true || HasPendingMenuBarOpen ||
            IsDatePickerInputBlocked ||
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

    internal bool RouteDropDownText(string text, bool repeat, UiKeyModifiers modifiers)
    {
        if (_datePickerSession?.IsModal == true) return true;
        DropDownListSession? session = _dropDownSession;
        if (session?.IsModal != true) return false;
        DropDownOperationContext? operation = _state == UiWindowState.Open && !_interactionsStopped &&
            _coordinator is not null && _geometry is not null ? CreateDropDownOperationContext(session) : null;
        long captureGeneration = _nativePointerCaptureGeneration;
        DropDownRouteResult route = session.RouteText(operation, text, repeat,
            (modifiers & UiKeyModifiers.Control) != 0,
            (modifiers & UiKeyModifiers.Alt) != 0, (modifiers & UiKeyModifiers.Super) != 0);
        if (operation is not null) RetireInactiveDropDownSession(session, captureGeneration);
        return route.Route != DropDownRoute.ContinueContent;
    }

    internal bool ConsumeDropDownKeyRelease(DropDownKey key)
    {
        if (_dropDownKeyReleaseDebt.Remove(key)) return true;
        if (key != DropDownKey.Space || _datePickerSession?.IsModal != true) return false;
        DatePickerSession session = _datePickerSession;
        DatePickerRouteResult route = session.RouteSpaceRelease(CreateDatePickerOperationContext(session));
        return RouteDatePickerRoute(session, route, key);
    }

    internal bool HasDropDownKeyReleaseDebt(DropDownKey key) => _dropDownKeyReleaseDebt.Contains(key);

    internal bool ShouldSuppressDropDownCharacter(char value) =>
        value == ' ' && _dropDownKeyReleaseDebt.Contains(DropDownKey.Space) ||
        (value is '\r' or '\n') && _dropDownKeyReleaseDebt.Contains(DropDownKey.Enter);

    internal bool RoutePopupPointer(DropDownPointerEvent input, MenuPointerButton button, double x, double y,
        object? capturedOwner = null)
    {
        if (capturedOwner is DatePickerSession capturedDatePicker)
        {
            if (ReferenceEquals(_datePickerSession, capturedDatePicker) && capturedDatePicker.IsModal)
                _coordinator?.InvalidateTextWordClickCandidate();
            return RouteDatePickerPointer(input, button, x, y, capturedDatePicker);
        }
        if (capturedOwner is not null && capturedOwner is not DropDownListSession)
            return false;
        if (_dropDownSession?.IsModal == true || _datePickerSession?.IsModal == true)
            _coordinator?.InvalidateTextWordClickCandidate();
        if (capturedOwner is null && RouteDatePickerPointer(input, button, x, y)) return true;
        DropDownListSession? session = _dropDownSession;
        if (capturedOwner is not null && !ReferenceEquals(session, capturedOwner)) return false;
        long captureGeneration = _nativePointerCaptureGeneration;
        if (input == DropDownPointerEvent.Release && session?.ConsumeMatchingRelease(button) == true)
        {
            if (!session.HasConsumedReleases && !session.HasTrackedPointerPress)
                RetireReleasedDropDownSession(session, captureGeneration);
            return true;
        }
        if (session?.IsModal != true) return capturedOwner is not null;
        if (_state != UiWindowState.Open || _interactionsStopped) return true;
        bool canContinueNativeInput = input == DropDownPointerEvent.Press && _nativePointerCaptureOwner is null &&
            !session.HasConsumedReleases && !session.HasTrackedPointerPress;
        DropDownRouteResult route = session.RoutePointer(CreateDropDownOperationContext(session), input, button, x, y,
            canContinueNativeInput);
        RetireInactiveDropDownSession(session, captureGeneration);
        if (!ReferenceEquals(_dropDownSession, session))
            return route.Route is not (DropDownRoute.ContinueContent or DropDownRoute.CancelContinueNative);
        if (input == DropDownPointerEvent.Press && route.Route == DropDownRoute.Consumed && button.Kind == MenuPointerButtonKind.Left)
            TryAcquirePopupPointerCapture(session, captureGeneration,
                () => ReferenceEquals(_dropDownSession, session) && session.IsModal);
        if (input == DropDownPointerEvent.Release && route.Route != DropDownRoute.Commit && session.IsModal &&
            !session.HasConsumedReleases && !session.HasTrackedPointerPress)
            ReleaseOwnedMenuPointerCapture(session, captureGeneration);
        if (route.Route is DropDownRoute.Cancel or DropDownRoute.CancelContinueNative or DropDownRoute.CancelContinueTab)
            RetireDropDownSession(session, restoreFocus: true, captureGeneration);
        if (input == DropDownPointerEvent.Press && session.HasConsumedRelease(button) && ReferenceEquals(_dropDownSession, session) &&
            _nativePointerCaptureOwner is null)
            TryAcquirePopupPointerCapture(session, captureGeneration,
                () => ReferenceEquals(_dropDownSession, session) && session.HasConsumedRelease(button));
        if (route.Route == DropDownRoute.Commit) CommitPendingDropDownSession(session, captureGeneration);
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
        if (captureOwner is not (DropDownListSession or DatePickerSession)) return false;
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
        if (RouteDatePickerWheel(x, y, dx, dy, shift)) return true;
        DropDownListSession? session = _dropDownSession;
        if (session?.IsModal != true) return false;
        if (_state != UiWindowState.Open || _interactionsStopped) return true;
        long captureGeneration = _nativePointerCaptureGeneration;
        DropDownRouteResult route = session.RouteWheel(CreateDropDownOperationContext(session), x, y, dx, dy, shift);
        RetireInactiveDropDownSession(session, captureGeneration);
        return route.Route != DropDownRoute.ContinueContent;
    }

    internal ControlFrame? CaptureDropDownOverlay(DropDownListSession session)
    {
        long captureGeneration = _nativePointerCaptureGeneration;
        long geometryRevision = _interactionGeometryRevision;
        long popupGeneration = session.TestingPopupGeneration;
        ControlFrame? frame = null;
        try
        {
            try
            {
                frame = session.Capture(() => ReferenceEquals(_dropDownSession, session) &&
                    session.TestingPopupGeneration == popupGeneration);
            }
            finally { RetireInactiveDropDownSession(session, captureGeneration); }
            if (frame is null) return null;
            if (!ReferenceEquals(_dropDownSession, session) || !session.IsOpen ||
                session.TestingPopupGeneration != popupGeneration || session.GeometryRevision != geometryRevision ||
                _interactionGeometryRevision != geometryRevision) return null;
            ControlFrame? result = frame;
            frame = null;
            return result;
        }
        finally { frame?.Dispose(); }
    }

    internal void RetireInactiveDropDownSession(DropDownListSession session, long captureGeneration)
    {
        if (ReferenceEquals(_dropDownSession, session) && !session.IsModal && !session.HasConsumedReleases && !session.HasTrackedPointerPress)
            RetireReleasedDropDownSession(session, captureGeneration);
    }

    internal void CancelDropDownInput(bool restoreFocus)
    {
        if (_ownerThread != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("Drop-down cancellation is owner-thread-only.");
        long captureGeneration = _nativePointerCaptureGeneration;
        DropDownListSession? session = _dropDownSession;
        DropDownOpenRequest? pending = _coordinator?.TakeDropDownOpenRequest(includePointer: true);
        if (pending is not null)
        {
            try { pending.Cancel(); }
            finally { pending.Dispose(); }
        }
        CancelDatePickerInput(restoreFocus);
        bool retired = false;
        if (session is not null && ReferenceEquals(_dropDownSession, session))
        {
            if (session.IsModal && (_state is UiWindowState.Open or UiWindowState.Closing) && _coordinator is not null && _geometry is not null)
                RetireDropDownSession(session, restoreFocus: restoreFocus && _state == UiWindowState.Open,
                    captureGeneration: captureGeneration);
            session.CancelConsumedReleases();
        }
        if (_dropDownSession is null || ReferenceEquals(_dropDownSession, session)) _dropDownKeyReleaseDebt.Clear();
        if (session is not null && ReferenceEquals(_dropDownSession, session) &&
            !session.IsModal && !session.HasConsumedReleases && !session.HasTrackedPointerPress)
            retired = RetireReleasedDropDownSession(session, captureGeneration);
        if (!retired && session is not null && ReferenceEquals(_dropDownSession, session) &&
            !session.IsModal && !session.HasConsumedReleases && !session.HasTrackedPointerPress)
            ReleaseOwnedMenuPointerCapture(session, captureGeneration);
    }

    private bool CommitDropDownSession(DropDownListSession session, int index, long version, long captureGeneration)
        => CommitDropDownSession(session, () => session.Commit(CreateDropDownOperationContext(session), index, version), captureGeneration);

    private bool CommitPendingDropDownSession(DropDownListSession session, long captureGeneration)
        => CommitDropDownSession(session, () => session.CommitPending(CreateDropDownOperationContext(session)), captureGeneration);

    private bool CommitDropDownSession(DropDownListSession session, Func<bool> commit, long captureGeneration)
    {
        if (!ReferenceEquals(_dropDownSession, session) || _nativePointerCaptureGeneration != captureGeneration ||
            _state != UiWindowState.Open || _coordinator is null || _geometry is null)
            return false;
        bool committed = false;
        try { committed = commit(); }
        finally
        {
            bool retired = ReferenceEquals(_dropDownSession, session) && !session.IsModal &&
                !session.HasConsumedReleases && !session.HasTrackedPointerPress &&
                RetireReleasedDropDownSession(session, captureGeneration);
            bool stillLiveSession = ReferenceEquals(_dropDownSession, session) &&
                (session.IsModal || session.HasConsumedReleases || session.HasTrackedPointerPress ||
                    ReferenceEquals(_nativePointerCaptureOwner, session) && _nativePointerCaptureGeneration != captureGeneration);
            if (!retired && !stillLiveSession)
            {
                session.Dispose();
            }
            _native?.Invalidate();
        }
        return committed;
    }

    private void RetireDropDownSession(DropDownListSession session, bool restoreFocus, long captureGeneration)
    {
        if (!ReferenceEquals(_dropDownSession, session)) return;
        try
        {
            if ((_state is UiWindowState.Open or UiWindowState.Closing) && _coordinator is not null && _geometry is not null)
                session.Dismiss(CreateDropDownOperationContext(session), restoreFocus: restoreFocus && _state == UiWindowState.Open);
        }
        finally
        {
            if (!session.HasConsumedReleases && !session.HasTrackedPointerPress)
                RetireReleasedDropDownSession(session, captureGeneration);
            _native?.Invalidate();
        }
    }

    private bool RetireReleasedDropDownSession(DropDownListSession session, long captureGeneration)
    {
        if (!ReferenceEquals(_dropDownSession, session) || session.IsModal || session.HasConsumedReleases || session.HasTrackedPointerPress)
            return false;
        if (ReferenceEquals(_nativePointerCaptureOwner, session))
        {
            if (_nativePointerCaptureGeneration != captureGeneration) return false;
            ReleaseOwnedMenuPointerCapture(session, captureGeneration);
            if (ReferenceEquals(_nativePointerCaptureOwner, session)) return false;
        }
        if (!ReferenceEquals(_dropDownSession, session) || session.IsModal || session.HasConsumedReleases || session.HasTrackedPointerPress)
            return false;
        _dropDownSession = null;
        if (ReferenceEquals(_dropDownSession, session)) return false;
        session.Dispose();
        return true;
    }

    private DropDownHostFacts ReadDropDownFacts()
    {
        UiNativeInputFacts facts = _native?.ReadInputFacts() ?? default;
        return new(facts.HostAlive && _state == UiWindowState.Open && !_interactionsStopped && !_context.IsRetained,
            _state == UiWindowState.Open && facts.Active && !_interactionsStopped && !_context.IsRetained,
            facts.KeyboardFocused, facts.NativeGestureActive, facts.NativeInputBlocked,
            _coordinator is not null, _interactionGeometryRevision);
    }

    private DropDownOperationContext CreateDropDownOperationContext(DropDownListSession? beforeCommit = null)
    {
        DropDownListSession? nativeOwner = beforeCommit ?? _dropDownSession;
        return CreateDropDownOperationContextCore(nativeOwner, () =>
        {
            if (beforeCommit is not null && ReferenceEquals(_dropDownSession, beforeCommit) &&
                !beforeCommit.HasConsumedReleases && !beforeCommit.HasTrackedPointerPress)
                _dropDownSession = null;
        });
    }

    private DropDownOperationContext CreateDropDownOperationContextCore(object? nativeOwner, Action beforeSelectionCommit)
    {
        ControlCoordinator coordinator = _coordinator!;
        UiGeometrySnapshot geometry = _geometry!;
        return new(coordinator, geometry.Public.ContentBounds, true, _interactionGeometryRevision,
            () => { DropDownHostFacts facts = ReadDropDownFacts(); return facts with { MainCoordinatorCurrent = ReferenceEquals(_coordinator, coordinator) && facts.MainCoordinatorCurrent }; },
            () => { if (_state == UiWindowState.Open && ReferenceEquals(_coordinator, coordinator) && _geometry is { } current) UpdateCoordinator(current.Public.ContentBounds); },
            () => EndOwnedMenuNativeOwnership(nativeOwner), () => _native?.Invalidate(),
            beforeSelectionCommit);
    }
}
