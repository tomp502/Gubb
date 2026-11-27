using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Ui;

namespace Gubb.Hosting;

public sealed partial class UiWindow
{
    private DatePickerSession? _datePickerSession;
    private readonly HashSet<DatePickerSession> _retiredDatePickerSessions = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<DatePickerSession, long> _datePickerRetiredCaptureGeneration = new(ReferenceEqualityComparer.Instance);

    private bool IsDatePickerInputBlocked => _datePickerSession?.IsModal == true ||
        _datePickerSession?.HasConsumedReleases == true || _retiredDatePickerSessions.Any(session => session.HasConsumedReleases);

    private void CompleteDatePickerActivation(DropDownOpenRequest request, ControlCoordinator coordinator)
    {
        if (request.Owner is not DatePicker) { request.Cancel(); request.Dispose(); return; }
        if (_state != UiWindowState.Open || _interactionsStopped || _context.IsRetained || _geometry is null ||
            _renderSession is null || !ReferenceEquals(coordinator, _coordinator) ||
            _menuSession?.IsModal == true || _menuSession?.HasConsumedReleases == true ||
            _menuBarSession?.IsModal == true || _menuBarSession?.HasConsumedReleases == true ||
            _pendingMenuBarOpen is not null || _menuKeyDebt is not null ||
            _dropDownSession?.IsModal == true || _dropDownSession?.HasConsumedReleases == true ||
            IsDatePickerInputBlocked || _dropDownActivationInProgress)
        {
            request.Cancel();
            request.Dispose();
            return;
        }

        coordinator.ReserveMenuOperation();
        DatePickerSession session = new(request, _renderSession.PrepareText, _renderSession.MeasureText,
            () => _native?.Invalidate());
        _datePickerSession = session;
        request.Cancelled = () =>
        {
            session.RequestCancelled();
            EnterDatePickerTerminal(session);
            if (!_dropDownActivationInProgress) RetireInactiveDatePickerSession(session);
        };
        _dropDownActivationInProgress = true;
        try
        {
            DropDownOpenResult result = session.TryOpen(CreateDatePickerOperationContext(session));
            if (result != DropDownOpenResult.Opened)
            {
                EnterDatePickerTerminal(session);
                request.Cancel();
                session.Dispose();
                request.Dispose();
                session.TakeRetiredRequest()?.Dispose();
                _retiredDatePickerSessions.Remove(session);
                _datePickerRetiredCaptureGeneration.Remove(session);
            }
        }
        catch
        {
            EnterDatePickerTerminal(session);
            request.Cancel();
            session.Dispose();
            request.Dispose();
            session.TakeRetiredRequest()?.Dispose();
            _retiredDatePickerSessions.Remove(session);
            _datePickerRetiredCaptureGeneration.Remove(session);
            throw;
        }
        finally { _dropDownActivationInProgress = false; }
    }

    private void EnterDatePickerTerminal(DatePickerSession session)
    {
        if (ReferenceEquals(_datePickerSession, session)) _datePickerSession = null;
        _retiredDatePickerSessions.Add(session);
        if (!_datePickerRetiredCaptureGeneration.ContainsKey(session))
        {
            long generation = _nativePointerCaptureGeneration;
            bool ownedCapture = ReferenceEquals(_nativePointerCaptureOwner, session);
            long expectedGeneration = unchecked(generation + (ownedCapture ? 1 : 0));
            ReleaseOwnedPopupPointerCapture(session);
            _datePickerRetiredCaptureGeneration.Add(session,
                _nativePointerCaptureGeneration == expectedGeneration ? expectedGeneration : long.MinValue);
            return;
        }
        // Clearing the active identity first prevents release callbacks from retiring a replacement session.
        ReleaseOwnedPopupPointerCapture(session);
    }

    private void RetainDatePickerReleaseDebt(DatePickerSession session)
    {
        if (!session.HasConsumedReleases) return;
        _retiredDatePickerSessions.Add(session);
        UiNativeInputFacts facts = _native?.ReadInputFacts() ?? default;
        if (_state == UiWindowState.Open && !_interactionsStopped && _nativePointerCaptureOwner is null &&
            _dragDrop?.HasInputOperation != true && facts.HostAlive && !facts.NativeGestureActive && !facts.NativeInputBlocked &&
            _datePickerRetiredCaptureGeneration.TryGetValue(session, out long generation) &&
            generation != long.MinValue && _nativePointerCaptureGeneration == generation)
            TryAcquirePopupPointerCapture(session, generation,
                () => _retiredDatePickerSessions.Contains(session) && session.HasConsumedReleases);
    }

    private DropDownOperationContext CreateDatePickerOperationContext(DatePickerSession session)
    {
        return CreateDropDownOperationContextCore(session, () => EnterDatePickerTerminal(session));
    }

    private bool RouteDatePickerRoute(DatePickerSession session, DatePickerRouteResult route, DropDownKey key)
    {
        RetireInactiveDatePickerSession(session);
        if (!ReferenceEquals(_datePickerSession, session))
            return route.Route is not (DatePickerRoute.ContinueContent or DatePickerRoute.CancelContinueNative);
        switch (route.Route)
        {
            case DatePickerRoute.Cancel:
                DismissDatePickerSession(session, restoreFocus: key == DropDownKey.Escape);
                return true;
            case DatePickerRoute.CancelContinueTab:
                DismissDatePickerSession(session, restoreFocus: true);
                return false;
            case DatePickerRoute.CancelContinueNative:
                DismissDatePickerSession(session, restoreFocus: true);
                return false;
            case DatePickerRoute.Commit:
                if (key == DropDownKey.Enter) _dropDownKeyReleaseDebt.Add(DropDownKey.Enter);
                CommitDatePickerSession(session, route.Date, route.SessionVersion);
                return true;
            case DatePickerRoute.ContinueContent: return false;
            default: return true;
        }
    }

    private void DismissDatePickerSession(DatePickerSession session, bool restoreFocus)
    {
        if (!ReferenceEquals(_datePickerSession, session)) return;
        try { session.Dismiss(CreateDatePickerOperationContext(session), restoreFocus); }
        finally { CompleteDatePickerSessionTerminally(session); }
    }

    private void CommitDatePickerSession(DatePickerSession session, DateOnly date, long version)
    {
        if (!ReferenceEquals(_datePickerSession, session) || _state != UiWindowState.Open || _coordinator is null || _geometry is null)
            return;
        try { session.Commit(CreateDatePickerOperationContext(session), date, version); }
        finally { CompleteDatePickerSessionTerminally(session); }
    }

    private void CompleteDatePickerSessionTerminally(DatePickerSession session)
    {
        EnterDatePickerTerminal(session);
        DropDownOpenRequest? request = session.TakeRetiredRequest();
        request?.Dispose();
        if (session.HasConsumedReleases) RetainDatePickerReleaseDebt(session);
        else
        {
            RemoveDatePickerRetirementIndex(session);
            session.Dispose();
        }
        _native?.Invalidate();
    }

    private void RetireInactiveDatePickerSession(DatePickerSession session)
    {
        if (session.IsModal || session.HasTrackedPointerPress) return;
        if (session.HasConsumedReleases)
        {
            if (ReferenceEquals(_datePickerSession, session)) _datePickerSession = null;
            RetainDatePickerReleaseDebt(session);
            return;
        }
        if (ReferenceEquals(_datePickerSession, session)) _datePickerSession = null;
        DisposeDatePickerSessionWithoutReleaseDebt(session);
    }

    private void DisposeDatePickerSessionWithoutReleaseDebt(DatePickerSession session)
    {
        RemoveDatePickerRetirementIndex(session);
        session.TakeRetiredRequest()?.Dispose();
        session.Dispose();
    }

    private void RemoveDatePickerRetirementIndex(DatePickerSession session)
    {
        _retiredDatePickerSessions.Remove(session);
        _datePickerRetiredCaptureGeneration.Remove(session);
    }

    private void RetireDatePickerReleaseDebt(DatePickerSession session)
    {
        if (session.HasConsumedReleases) return;
        DisposeDatePickerSessionWithoutReleaseDebt(session);
    }

    internal ControlFrame? CaptureDatePickerOverlay(DatePickerSession session)
    {
        try { return session.Capture(); }
        finally { RetireInactiveDatePickerSession(session); }
    }

    private void CancelDatePickerInput(bool restoreFocus)
    {
        DatePickerSession? session = _datePickerSession;
        if (session is not null && session.IsModal && (_state is UiWindowState.Open or UiWindowState.Closing) && _coordinator is not null && _geometry is not null)
            DismissDatePickerSession(session, restoreFocus: restoreFocus && _state == UiWindowState.Open);
        foreach (DatePickerSession retired in _retiredDatePickerSessions.ToArray())
        {
            retired.CancelConsumedReleases();
            ReleaseOwnedPopupPointerCapture(retired);
            RetireDatePickerReleaseDebt(retired);
        }
        if (session is not null)
        {
            session.CancelConsumedReleases();
            EnterDatePickerTerminal(session);
            RetireInactiveDatePickerSession(session);
        }
    }

    private bool RouteDatePickerPointer(DropDownPointerEvent input, MenuPointerButton button, double x, double y)
    {
        foreach (DatePickerSession retired in _retiredDatePickerSessions.ToArray())
        {
            long retiredCaptureGeneration = _nativePointerCaptureGeneration;
            if (input != DropDownPointerEvent.Release || !retired.ConsumeMatchingRelease(button)) continue;
            if (!retired.HasConsumedReleases && !retired.HasTrackedPointerPress)
            {
                ReleaseOwnedMenuPointerCapture(retired, retiredCaptureGeneration);
                RetireDatePickerReleaseDebt(retired);
            }
            return true;
        }
        DatePickerSession? session = _datePickerSession;
        long captureGeneration = _nativePointerCaptureGeneration;
        if (input == DropDownPointerEvent.Release && session?.ConsumeMatchingRelease(button) == true)
        {
            if (!session.HasConsumedReleases && !session.HasTrackedPointerPress)
            {
                ReleaseOwnedMenuPointerCapture(session, captureGeneration);
                RetireInactiveDatePickerSession(session);
            }
            return true;
        }
        if (session?.IsModal != true) return false;
        if (_state != UiWindowState.Open || _interactionsStopped) return true;
        captureGeneration = _nativePointerCaptureGeneration;
        DatePickerRouteResult route = session.RoutePointer(CreateDatePickerOperationContext(session), input, button, x, y);
        bool handled = RouteDatePickerRoute(session, route, DropDownKey.Other);
        if (ReferenceEquals(_datePickerSession, session) && input == DropDownPointerEvent.Press &&
            route.Route == DatePickerRoute.Consumed && button.Kind == MenuPointerButtonKind.Left)
            TryAcquirePopupPointerCapture(session, captureGeneration,
                () => ReferenceEquals(_datePickerSession, session) && session.IsModal);
        if (ReferenceEquals(_datePickerSession, session) && input == DropDownPointerEvent.Release &&
            !session.HasConsumedReleases && !session.HasTrackedPointerPress)
            ReleaseOwnedMenuPointerCapture(session, captureGeneration);
        return handled;
    }

    private bool RouteDatePickerWheel(double x, double y, double dx, double dy, bool shift)
    {
        DatePickerSession? session = _datePickerSession;
        if (session?.IsModal != true) return false;
        if (_state != UiWindowState.Open || _interactionsStopped) return true;
        DatePickerRouteResult route = session.RouteWheel(CreateDatePickerOperationContext(session), x, y, dx, dy, shift);
        return RouteDatePickerRoute(session, route, DropDownKey.Other);
    }

    private void DisposeDatePickerInteractions(ref Exception? failure)
    {
        DatePickerSession? active = _datePickerSession;
        _datePickerSession = null;
        if (active is not null)
        {
            try { ReleaseOwnedPopupPointerCapture(active); } catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
            DropDownOpenRequest? request = active.Request;
            if (_context.IsRetained && request is not null) request.Cancelled = null;
            else try { request?.Cancel(); } catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
            try { active.Dispose(); } catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
            try { request?.Dispose(); } catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
            try { active.TakeRetiredRequest()?.Dispose(); } catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
        }
        foreach (DatePickerSession retired in _retiredDatePickerSessions.ToArray())
        {
            _retiredDatePickerSessions.Remove(retired);
            _datePickerRetiredCaptureGeneration.Remove(retired);
            try { ReleaseOwnedPopupPointerCapture(retired); } catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
            try { retired.Dispose(); } catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
            try { retired.TakeRetiredRequest()?.Dispose(); } catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
        }
    }
}
