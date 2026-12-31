using System.Diagnostics;
using Gubb.Layout;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Styling;

namespace Gubb.Ui;

/// <summary>Provides same-window drag and drop for elements in a window's outer content root.</summary>
public sealed class UiDragDrop
{
    internal const double PointerThreshold = 4;
    private readonly int _ownerThreadId;
    private readonly UiRoot _root;
    private readonly Action _releaseCapture;
    private readonly Action<Exception> _reportFailure;
    private readonly List<Registration> _registrations = [];
    private Gubb.Controls.ControlCoordinator? _coordinator;
    private Session? _session;
    private Session? _terminatingSession;
    private bool _closed;
    private bool _dispatchingTerminal;
    private long _nextSessionId;
    private bool _treeChangedPending;
    private int _callbackDepth;
    private bool _draining;
    private readonly Action _invalidateVisual;
    private DragVisualSnapshot? _visual;
    private TextContentMeasurer? _measureText;
    private TextBoxGeometryPreparer? _prepareTextBox;

    internal UiDragDrop(UiRoot root, int ownerThreadId, Action releaseCapture, Action<Exception> reportFailure, Action invalidateVisual)
    { _root = root; _ownerThreadId = ownerThreadId; _releaseCapture = releaseCapture; _reportFailure = reportFailure; _invalidateVisual = invalidateVisual; }

    /// <summary>Registers a live element in the outer root as a drag source.</summary>
    /// <remarks>
    /// Registration and token disposal are restricted to the window's owning UI thread. The payload factory runs
    /// only after pointer movement crosses the drag threshold. The completion callback receives a terminal result
    /// for the session, including cancellation when the pointer is released below that threshold.
    /// </remarks>
    /// <param name="handle">The attached source element.</param>
    /// <param name="createPayload">Creates the payload when a drag starts; returning null declines the drag.</param>
    /// <param name="completed">Receives the session's final dropped, rejected, cancelled or faulted result.</param>
    /// <exception cref="ArgumentNullException"><paramref name="handle"/> or <paramref name="createPayload"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The element is not in the live outer root, the call is on the wrong thread, or it already has a source registration.</exception>
    public IDisposable RegisterSource(UiElement handle, Func<object?> createPayload,
        Action<DragCompletion>? completed = null)
        => RegisterSourceCore(handle, createPayload, completed, null);

    /// <summary>Registers a drag source with an optional detached control used as its drag representation.</summary>
    /// <remarks>The representation must be a detached, live Button or Image with positive logical bounds. The registration is owned by the window's UI thread.</remarks>
    /// <param name="handle">The attached source element.</param>
    /// <param name="createPayload">Creates the payload after movement crosses the drag threshold.</param>
    /// <param name="completed">Receives the session's terminal result, including a below-threshold cancellation.</param>
    /// <param name="representation">The detached Button or Image and its bounds, or null to use the default representation.</param>
    /// <exception cref="ArgumentException">The representation control is attached or has non-positive bounds.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="handle"/> or <paramref name="createPayload"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The element is not in the live outer root, the call is on the wrong thread, or it already has a source registration.</exception>
    /// <exception cref="NotSupportedException">The representation is not a Button or Image.</exception>
    /// <exception cref="ObjectDisposedException">The representation control has been disposed.</exception>
    public IDisposable RegisterSource(UiElement handle, Func<object?> createPayload,
        Action<DragCompletion>? completed, ControlPlacement? representation)
        => RegisterSourceCore(handle, createPayload, completed, representation);

    /// <summary>Allows a registered drag source to dispatch a same-element click below the drag threshold.</summary>
    /// <remarks>The click callback replaces the completion callback for that click, so it may retire and rebuild registrations.</remarks>
    internal IDisposable RegisterSourceWithClick(UiElement handle, Func<object?> createPayload, Action clicked,
        Action<DragCompletion>? completed = null, ControlPlacement? representation = null)
    {
        ArgumentNullException.ThrowIfNull(clicked);
        return RegisterSourceCore(handle, createPayload, completed, representation, clicked);
    }

    private IDisposable RegisterSourceCore(UiElement handle, Func<object?> createPayload,
        Action<DragCompletion>? completed, ControlPlacement? representation, Action? clicked = null)
    {
        ArgumentNullException.ThrowIfNull(handle);
        ArgumentNullException.ThrowIfNull(createPayload);
        VerifyUsable();
        DrainPending();
        ValidateElement(handle);
        if (representation is { } placement) ValidateRepresentation(placement);
        if (_registrations.Any(item => item.Live && item.Element == handle && item.Kind == RegistrationKind.Source))
            throw new InvalidOperationException("The element already has a drag source registration.");
        return Add(new Registration(this, handle, RegistrationKind.Source, createPayload, completed, null, null, null, representation, clicked));
    }

    /// <summary>Registers a live element in the outer root as a drop target.</summary>
    /// <remarks>
    /// Registration and token disposal are restricted to the window's owning UI thread. <paramref name="canDrop"/>
    /// is called as the pointer moves over the target and checked again on release. <paramref name="tryDrop"/>
    /// runs only after that final check accepts the payload and the same target remains current.
    /// </remarks>
    /// <param name="element">The attached drop-target element.</param>
    /// <param name="canDrop">Checks whether the current payload may be dropped.</param>
    /// <param name="tryDrop">Commits an accepted drop; return false if the operation declines at commit time.</param>
    /// <param name="feedback">Receives enter, over and leave feedback for this target.</param>
    /// <exception cref="ArgumentNullException"><paramref name="element"/>, <paramref name="canDrop"/> or <paramref name="tryDrop"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The element is not in the live outer root, the call is on the wrong thread, or it already has a target registration.</exception>
    public IDisposable RegisterTarget(UiElement element, Func<DragContext, bool> canDrop,
        Func<DragContext, bool> tryDrop, Action<DragFeedback>? feedback = null)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(canDrop);
        ArgumentNullException.ThrowIfNull(tryDrop);
        VerifyUsable();
        DrainPending();
        ValidateElement(element);
        if (_registrations.Any(item => item.Live && item.Element == element && item.Kind == RegistrationKind.Target))
            throw new InvalidOperationException("The element already has a drop target registration.");
        return Add(new Registration(this, element, RegistrationKind.Target, null, null, canDrop, tryDrop, feedback, null, null));
    }

    /// <summary>Allows a started in-window drag to scroll a panel when held at its visible vertical edge.</summary>
    /// <remarks>
    /// After a 150 ms dwell, the nearest registered panel scrolls vertically at 60 to 360 logical pixels per second.
    /// It uses the existing paint clock and does not change horizontal offsets.
    /// </remarks>
    /// <param name="panel">A live scroll panel in the window's outer content root.</param>
    /// <exception cref="ArgumentNullException"><paramref name="panel"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The panel is outside the live root, the call is on the wrong thread, or the panel already has an edge-scroll registration.</exception>
    public IDisposable RegisterEdgeScroll(ScrollPanel panel)
    {
        ArgumentNullException.ThrowIfNull(panel);
        VerifyUsable();
        DrainPending();
        ValidateElement(panel);
        if (_registrations.Any(item => item.Live && item.Element == panel && item.Kind == RegistrationKind.EdgeScroll))
            throw new InvalidOperationException("The panel already has an edge-scroll registration.");
        var registration = new Registration(this, panel, RegistrationKind.EdgeScroll,
            null, null, null, null, null, null, null);
        Add(registration);
        if (_session is { Started: true } session) UpdateEdgeScroll(session, Stopwatch.GetTimestamp(), out _);
        return registration;
    }

    private static void ValidateRepresentation(ControlPlacement placement)
    {
        Control control = placement.Control ?? throw new ArgumentException("A drag representation requires a control.", nameof(placement));
        control.VerifyOwnerThread();
        if (control.IsDisposed || control.IsAttached || control.Parent is not null)
            throw new ArgumentException("A drag representation must be a live detached control.", nameof(placement));
        if (placement.Bounds.Width <= 0 || placement.Bounds.Height <= 0)
            throw new ArgumentException("A drag representation requires positive dimensions.", nameof(placement));
        if (control is not Button && control is not Gubb.Controls.Image)
            throw new NotSupportedException("Explicit drag representations currently support detached Button and Image controls.");
        control.ValidateLayoutContent();
        if (control is Gubb.Controls.Image { Source: null })
            throw new ArgumentException("An Image drag representation requires a non-null source.", nameof(placement));
    }

    private IDisposable Add(Registration registration)
    {
        _registrations.Add(registration);
        return registration;
    }

    private void ValidateElement(UiElement element)
    {
        element.VerifyOwnerThread();
        if (_coordinator is null || !_coordinator.IsDragElementInRoot(element))
            throw new InvalidOperationException("Drag and drop registrations require a live element in the window's outer root.");
        if (!_coordinator.UsesBlockLayout && element is not Gubb.Controls.Control)
            throw new ArgumentException("Manual arrangement supports drag and drop only for placed Control instances.", nameof(element));
    }

    private void VerifyUsable()
    {
        if (Environment.CurrentManagedThreadId != _ownerThreadId)
            throw new InvalidOperationException("Drag and drop must be used on its owning UI thread.");
        if (_closed) throw new ObjectDisposedException(nameof(UiDragDrop));
    }

    internal bool HasInteraction => _session is not null;
    internal bool HasEdgeScrollDemand => _session is { Started: true } session &&
        session.EdgeDirection != 0 && session.EdgeScrollRegistration is { Live: true };
    internal bool HasInputOperation => _session is not null || _terminatingSession is not null;
    internal bool IsDispatchingTerminal => _dispatchingTerminal;
    internal long SessionId => _session?.Id ?? _terminatingSession?.Id ?? 0;

    internal void Bind(Gubb.Controls.ControlCoordinator coordinator, TextContentMeasurer? measureText,
        TextBoxGeometryPreparer? prepareTextBox)
    { _coordinator = coordinator; _measureText = measureText; _prepareTextBox = prepareTextBox; }

    internal bool PointerPressed(double x, double y)
    {
        if (_callbackDepth != 0)
        {
            RequestCompetingTermination();
            return true;
        }
        if (_closed || _dispatchingTerminal || _session is not null || _coordinator is null) return false;
        if (!_coordinator.TryResolveDragElement(x, y, out UiElement? hit, out _, out _)) return false;
        Registration? source = FindNearest(hit!, source: true, x, y, out _);
        if (source is null || !_coordinator.IsDragRegistrationEligible(source.Element, out _) || !IsRegistrationCurrent(source)) return false;
        _session = new Session(++_nextSessionId, source, x, y, _root);
        return true;
    }

    internal void PointerMovedForSession(long id, double x, double y)
    {
        if (_session is { } session && session.Id == id) PointerMoved(x, y);
        else if (_terminatingSession is { Committing: false } terminating && terminating.Id == id) RequestCompetingTermination();
    }

    internal void PointerReleasedForSession(long id, double x, double y)
    {
        if (_session is { } session && session.Id == id) PointerReleased(x, y);
        else if (_terminatingSession is { Committing: false } terminating && terminating.Id == id) RequestCompetingTermination();
    }

    internal void PointerMoved(double x, double y)
    {
        if (_callbackDepth != 0)
        {
            RequestCompetingTermination();
            return;
        }
        Session? session = _session;
        if (session is null || _coordinator is null) return;
        try
        {
            session.X = x; session.Y = y;
            if (!ValidateSession(session)) { Terminate(session, DragCompletionKind.Cancelled, DragCompletionReason.Invalidated); return; }
            if (!session.Started)
            {
                if (Math.Max(Math.Abs(x - session.StartX), Math.Abs(y - session.StartY)) < PointerThreshold) return;
                DragVisualSnapshot visual;
                try
                {
                    visual = session.Source.Representation is { } representation
                        ? CaptureRepresentation(representation, _measureText, _prepareTextBox)
                        : new DragVisualSnapshot(new RectangleDrawing(new RgbaColor(68, 112, 174, byte.MaxValue)), null, 12, 12, 24, 24);
                }
                catch (Exception error) { Terminate(session, DragCompletionKind.Faulted, DragCompletionReason.CallbackFault, error); return; }
                if (!ValidateSession(session)) { Terminate(session, DragCompletionKind.Cancelled, DragCompletionReason.Invalidated); return; }
                session.Started = true;
                try { session.Payload = InvokeCallback(session, session.Source.PayloadFactory!); }
                catch (Exception error) { Terminate(session, DragCompletionKind.Faulted, DragCompletionReason.CallbackFault, error); return; }
                if (!ContinueAfterCallback(session)) return;
                if (session.Payload is null) { Terminate(session, DragCompletionKind.Cancelled, DragCompletionReason.PayloadDeclined); return; }
                _visual = visual;
                NotifyVisualChanged();
            }
            else if (_visual is not null) NotifyVisualChanged();
            ReconcileTarget(session, x, y, over: true);
            if (ReferenceEquals(_session, session)) UpdateEdgeScroll(session, Stopwatch.GetTimestamp(), out _);
        }
        catch (Exception error) { Terminate(session, DragCompletionKind.Faulted, DragCompletionReason.CallbackFault, error); }
    }

    private static DragVisualSnapshot CaptureRepresentation(ControlPlacement placement, TextContentMeasurer? measureText,
        TextBoxGeometryPreparer? prepareTextBox)
    {
        ValidateRepresentation(placement);
        Control control = placement.Control;
        (ControlDrawing drawing, CapturedBoxDecoration? decoration, RoundedBoxContour? roundedClip) =
            control.CaptureDragRepresentation(placement.Bounds, measureText, prepareTextBox);
        return new DragVisualSnapshot(drawing, decoration,
            placement.Bounds.X, placement.Bounds.Y, placement.Bounds.Width, placement.Bounds.Height,
            roundedClip is { } contour ? new CapturedRoundedClip(contour) : null);
    }

    internal CapturedControl? CaptureVisual(LogicalBounds viewport)
    {
        if (_visual is not { } visual || _session is not { Started: true } session ||
            !double.IsFinite(session.X) || !double.IsFinite(session.Y)) return null;
        double x = session.X + visual.OffsetX, y = session.Y + visual.OffsetY;
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(x + visual.Width) ||
            !double.IsFinite(y + visual.Height)) return null;
        return new CapturedControl(visual.Drawing, new LogicalBounds(x, y, visual.Width, visual.Height),
            new LogicalBounds(0, 0, visual.Width, visual.Height), visual.Decoration, false, viewport,
            RoundedClipReference: visual.RoundedClipReference);
    }

    private void ClearVisual()
    {
        if (_visual is null) return;
        _visual = null;
        NotifyVisualChanged();
    }

    private void NotifyVisualChanged()
    {
        try { _invalidateVisual(); }
        catch (Exception error)
        {
            try { _reportFailure(error); } catch { }
        }
    }

    internal void PointerReleased(double x, double y)
    {
        if (_callbackDepth != 0)
        {
            RequestCompetingTermination();
            return;
        }
        Session? session = _session;
        if (session is null) return;
        try
        {
            session.X = x; session.Y = y;
            if (!session.Started)
            {
                bool belowThreshold = Math.Max(Math.Abs(x - session.StartX), Math.Abs(y - session.StartY)) < PointerThreshold;
                session.ClickEligible = belowThreshold && session.Source.Clicked is not null && ValidateSession(session) &&
                    _coordinator!.TryResolveDragElement(x, y, out UiElement? released, out _, out _) &&
                    ReferenceEquals(released, session.Source.Element) && session.Source.Live &&
                    _coordinator.IsDragRegistrationEligible(session.Source.Element, out _);
                Terminate(session, DragCompletionKind.Cancelled, DragCompletionReason.BelowThreshold);
                return;
            }
            if (!ValidateSession(session)) { Terminate(session, DragCompletionKind.Cancelled, DragCompletionReason.Invalidated); return; }
            CompleteRelease(session, x, y);
        }
        catch (Exception error) { Terminate(session, DragCompletionKind.Faulted, DragCompletionReason.CallbackFault, error); }
    }

    private void CompleteRelease(Session session, double x, double y)
    {
        if (!ReferenceEquals(_session, session) || session.Terminal) return;
        session.Terminal = true;
        ClearEdgeScroll(session);
        _session = null;
        _terminatingSession = session;
        _dispatchingTerminal = true;
        ClearVisual();
        DragCompletionKind kind = DragCompletionKind.Rejected;
        DragCompletionReason reason = DragCompletionReason.NoTarget;
        Exception? fault = null;
        List<Exception>? failures = null;
        Registration? previousFeedback = session.FeedbackTarget;
        session.Target = null;
        session.FeedbackTarget = null;
        try
        {
            try { _releaseCapture(); }
            catch (Exception error)
            {
                (failures ??= []).Add(error);
                kind = DragCompletionKind.Faulted;
                reason = DragCompletionReason.CallbackFault;
                fault = error;
            }

            if (previousFeedback is not null && IsRegistrationCurrent(previousFeedback) &&
                _coordinator?.IsDragRegistrationEligible(previousFeedback.Element, out _) == true &&
                IsRegistrationCurrent(previousFeedback))
            {
                try { InvokeCallback(session, () => previousFeedback.Feedback?.Invoke(new DragFeedback(DragFeedbackKind.Leave, false))); }
                catch (Exception error)
                {
                    (failures ??= []).Add(error); kind = DragCompletionKind.Faulted;
                    reason = DragCompletionReason.CallbackFault; fault ??= error;
                }
            }

            if (kind != DragCompletionKind.Faulted &&
                AdoptPendingTermination(session, ref kind, ref reason, ref fault, ref failures)) { }
            else if (kind != DragCompletionKind.Faulted && !IsSessionRootCurrent(session))
            {
                kind = DragCompletionKind.Cancelled;
                reason = DragCompletionReason.Invalidated;
            }
            else if (kind != DragCompletionKind.Faulted)
            {
                Registration? target = CurrentTarget(x, y, out LogicalBounds targetBounds);
                if (AdoptPendingTermination(session, ref kind, ref reason, ref fault, ref failures)) { }
                else if (!IsSessionRootCurrent(session))
                {
                    kind = DragCompletionKind.Cancelled;
                    reason = DragCompletionReason.Invalidated;
                }
                else if (target is null)
                {
                    kind = DragCompletionKind.Rejected;
                    reason = DragCompletionReason.NoTarget;
                }
                else if (!IsRegistrationCurrent(target))
                {
                    kind = DragCompletionKind.Rejected;
                    reason = DragCompletionReason.Rejected;
                }
                else
                {
                    DragContext context = new(session.Payload, session.Source.Element, target.Element,
                        x, y, x - targetBounds.X, y - targetBounds.Y);
                    bool accepted = false;
                    try { accepted = InvokeCallback(session, () => target.CanDrop!(context)); }
                    catch (Exception error)
                    {
                        (failures ??= []).Add(error);
                        kind = DragCompletionKind.Faulted;
                        reason = DragCompletionReason.CallbackFault;
                        fault = error;
                    }

                    if (kind != DragCompletionKind.Faulted &&
                        AdoptPendingTermination(session, ref kind, ref reason, ref fault, ref failures)) { }
                    else if (kind != DragCompletionKind.Faulted && !accepted)
                    {
                        kind = DragCompletionKind.Rejected;
                        reason = DragCompletionReason.Rejected;
                    }
                    else if (kind != DragCompletionKind.Faulted)
                    {
                        Registration? current = CurrentTarget(x, y, out LogicalBounds finalBounds);
                        if (AdoptPendingTermination(session, ref kind, ref reason, ref fault, ref failures)) { }
                        else if (!IsSessionRootCurrent(session))
                        {
                            kind = DragCompletionKind.Cancelled;
                            reason = DragCompletionReason.Invalidated;
                        }
                        else if (!ReferenceEquals(current, target) || !IsRegistrationCurrent(target))
                        {
                            kind = DragCompletionKind.Rejected;
                            reason = DragCompletionReason.Rejected;
                        }
                        else
                        {
                            DragContext finalContext = new(session.Payload, session.Source.Element, target.Element,
                                x, y, x - finalBounds.X, y - finalBounds.Y);
                            session.Committing = true;
                            try
                            {
                                bool committed = InvokeCallback(session, () => target.TryDrop!(finalContext));
                                kind = committed ? DragCompletionKind.Dropped : DragCompletionKind.Rejected;
                                reason = committed ? DragCompletionReason.None : DragCompletionReason.Rejected;
                            }
                            catch (Exception error)
                            {
                                (failures ??= []).Add(error);
                                kind = DragCompletionKind.Faulted;
                                reason = DragCompletionReason.CallbackFault;
                                fault = error;
                            }
                        }
                    }
                }
            }
        }
        catch (Exception error)
        {
            (failures ??= []).Add(error);
            kind = DragCompletionKind.Faulted;
            reason = DragCompletionReason.CallbackFault;
            fault ??= error;
        }
        finally
        {
            session.Committing = true;
            try { InvokeCallback(session, () => session.Source.Completed?.Invoke(new DragCompletion(kind, reason, fault))); }
            catch (Exception error) { (failures ??= []).Add(error); }
            session.Payload = null;
            _terminatingSession = null;
            _dispatchingTerminal = false;
        }
        ReportFailures(failures);
    }

    private bool IsSessionIdentityCurrent(Session session, Registration? target = null) =>
        ReferenceEquals(_session, session) && session.PendingTermination is null && IsSessionRootCurrent(session) &&
        (session.Started || IsRegistrationCurrent(session.Source)) &&
        (target is null || IsRegistrationCurrent(target));

    private bool IsSessionRootCurrent(Session session) => !_closed &&
        ReferenceEquals(session.Root, _root) && _root.AttachmentVersion == session.RootVersion;

    private bool IsRegistrationCurrent(Registration registration) => registration.Live &&
        !registration.Element.IsDisposed && !registration.Element.IsDetaching &&
        registration.Element.AttachmentVersion == registration.AttachmentVersion && IsWithinRoot(registration.Element);

    private static bool AdoptPendingTermination(Session session, ref DragCompletionKind kind,
        ref DragCompletionReason reason, ref Exception? fault, ref List<Exception>? failures)
    {
        if (session.PendingTermination is not { } pending) return false;
        kind = pending.Kind;
        reason = pending.Reason;
        fault = session.PendingFault;
        Exception? pendingFault = fault;
        if (pendingFault is not null && session.PendingFaultReport && !(failures?.Any(error => ReferenceEquals(error, pendingFault)) ?? false))
            (failures ??= []).Add(pendingFault);
        return true;
    }

    internal void PointerLeft()
    {
        if (_callbackDepth != 0)
        {
            RequestCompetingTermination();
            return;
        }
        Session? session = _session;
        if (session?.Started == true)
        {
            session.X = double.NaN; session.Y = double.NaN;
            ClearEdgeScroll(session);
            try { ReconcileTarget(session, double.NaN, double.NaN, over: false); }
            catch (Exception error) { Terminate(session, DragCompletionKind.Faulted, DragCompletionReason.CallbackFault, error); }
        }
    }

    internal void Cancel(DragCompletionReason reason = DragCompletionReason.Cancelled)
    {
        if (_session is { } session) Terminate(session, DragCompletionKind.Cancelled, reason);
        else if (_terminatingSession is { Committing: false } terminating)
            terminating.PendingTermination ??= (DragCompletionKind.Cancelled, reason);
    }

    internal void FailInputOperation(long id, Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        if (_session is { } session && session.Id == id)
            Terminate(session, DragCompletionKind.Faulted, DragCompletionReason.CallbackFault, error, reportFault: false);
        else if (_terminatingSession is { Committing: false } terminating && terminating.Id == id)
        {
            terminating.PendingTermination = (DragCompletionKind.Faulted, DragCompletionReason.CallbackFault);
            terminating.PendingFault = error;
            terminating.PendingFaultReport = false;
        }
    }

    internal void ObserveTreeChanged()
    {
        _treeChangedPending = true;
    }

    internal void DrainPending(bool reconcileGeometry = true)
    {
        bool edgeScrollFeedbackPending = _session?.EdgeScrollFeedbackPending == true;
        bool needsDrain = _treeChangedPending || edgeScrollFeedbackPending;
        if (!needsDrain || _dispatchingTerminal || _callbackDepth != 0 || _draining) return;
        _draining = true;
        try
        {
            _treeChangedPending = false;
            foreach (Registration registration in _registrations.ToArray())
                if (registration.Live && (registration.Element.IsDisposed || registration.Element.IsDetaching ||
                    registration.Element.OwnerThreadId != _ownerThreadId || registration.Element.AttachmentVersion != registration.AttachmentVersion ||
                    !IsWithinRoot(registration.Element)))
                    Retire(registration);

            if (_session is { } session)
            {
                if (!ValidateSession(session))
                    RequestTermination(session, DragCompletionKind.Cancelled, DragCompletionReason.Invalidated);
                else if (reconcileGeometry && session.Started)
                {
                    bool over = session.EdgeScrollFeedbackPending;
                    session.EdgeScrollFeedbackPending = false;
                    ReconcileTarget(session, session.X, session.Y, over);
                    if (ReferenceEquals(_session, session)) UpdateEdgeScroll(session, Stopwatch.GetTimestamp(), out _);
                }
            }
        }
        catch (Exception error)
        {
            if (_session is { } session) Terminate(session, DragCompletionKind.Faulted, DragCompletionReason.CallbackFault, error);
            else if (_terminatingSession is { Committing: false } terminating)
            {
                terminating.PendingTermination = (DragCompletionKind.Faulted, DragCompletionReason.CallbackFault);
                terminating.PendingFault = error;
                terminating.PendingFaultReport = true;
            }
        }
        finally { _draining = false; }
    }

    internal bool AdvanceEdgeScroll(long now)
    {
        Session? session = _session;
        if (session is null || !session.Started || !UpdateEdgeScroll(session, now, out EdgeScrollGeometry geometry)) return false;
        if (now - session.EdgeEnteredAt < Stopwatch.Frequency * 150 / 1000) return false;
        if (session.EdgeLastStepAt == 0)
        {
            session.EdgeLastStepAt = now;
            return false;
        }

        double elapsedSeconds = Math.Min(0.05, (now - session.EdgeLastStepAt) / (double)Stopwatch.Frequency);
        if (elapsedSeconds <= 0) return false;
        session.EdgeLastStepAt = now;
        double speed = 60 + 300 * geometry.EdgeDepth;
        double requestedDistance = geometry.Direction * speed * elapsedSeconds;
        if (requestedDistance == 0) return false;

        double priorOffset = geometry.Viewport.ScrollOffsetForLayout;
        session.EdgeScrollFeedbackPending = true;
        geometry.Viewport.ScrollBy(requestedDistance);
        bool moved = geometry.Viewport.ScrollOffsetForLayout != priorOffset;
        if (!ReferenceEquals(_session, session)) return moved;
        if (session.EdgeScrollRegistration is not { } registration || !IsRegistrationCurrent(registration))
        {
            ClearEdgeScroll(session);
            if (!moved) session.EdgeScrollFeedbackPending = false;
            return moved;
        }
        if (!moved)
        {
            ClearEdgeScroll(session);
            session.EdgeScrollFeedbackPending = false;
        }
        return moved;
    }

    private bool UpdateEdgeScroll(Session session, long now, out EdgeScrollGeometry geometry)
    {
        geometry = default;
        if (!ReferenceEquals(_session, session) || !session.Started)
        {
            ClearEdgeScroll(session);
            return false;
        }

        if (_coordinator is not { } coordinator || !double.IsFinite(session.X) || !double.IsFinite(session.Y))
        {
            ClearEdgeScroll(session);
            return false;
        }

        if (!coordinator.TryResolveDragElement(session.X, session.Y, out UiElement? hit, out _, out _))
        {
            ClearEdgeScroll(session);
            return false;
        }

        if (!ReferenceEquals(_session, session) || !coordinator.HasCompletedDragLayout)
        {
            ClearEdgeScroll(session);
            return false;
        }

        for (UiElement? current = hit; current is not null; current = current.Parent)
        {
            Registration? registration = _registrations.LastOrDefault(item => item.Live && item.IsEdgeScroll &&
                ReferenceEquals(item.Element, current));
            if (registration is null) continue;
            if (registration.Element is not ScrollPanel panel || !IsRegistrationCurrent(registration))
            {
                ClearEdgeScroll(session);
                return false;
            }

            if (coordinator.SettledBlockLayout is not { } layout ||
                !coordinator.TryGetCompletedInputScrollState(layout, panel.Viewport, out bool isViewport, out _,
                out _, out var state))
            {
                ClearEdgeScroll(session);
                return false;
            }
            if (!isViewport || state.ModeY != OverflowMode.Auto)
            {
                ClearEdgeScroll(session);
                return false;
            }
            if (!IsWithinAncestry(hit, panel.Viewport) || !panel.Viewport.IsScrollInputEnabled(coordinator))
            {
                ClearEdgeScroll(session);
                return false;
            }
            if (!coordinator.TryGetLayoutPlacementForOwner(panel.Viewport, null, out LayoutBox box,
                    out LogicalBounds clip))
            {
                ClearEdgeScroll(session);
                return false;
            }

            LogicalBounds visible = box.ContentBox.Intersect(clip).Intersect(coordinator.InputHostViewport);
            if (visible.Width <= 0 || visible.Height <= 0 || !visible.Contains(session.X, session.Y))
            {
                ClearEdgeScroll(session);
                return false;
            }

            double band = Math.Min(24, visible.Height / 4);
            if (band <= 0)
            {
                ClearEdgeScroll(session);
                return false;
            }
            double fromTop = session.Y - visible.Y;
            double fromBottom = visible.Bottom - session.Y;
            bool inTopBand = fromTop < band && fromTop <= fromBottom;
            bool inBottomBand = fromBottom < band;
            int visualDirection = inTopBand ? -1 : inBottomBand ? 1 : 0;
            if (visualDirection == 0)
            {
                ClearEdgeScroll(session);
                return false;
            }

            double viewportScaleY = coordinator.GetDisplayTransform(panel.Viewport).ScaleY;
            int direction = viewportScaleY < 0 ? -visualDirection : visualDirection;

            double maximumOffset = Math.Max(0, state.ExtentY - state.Height);
            bool canMove = direction < 0 ? state.OffsetY > 0 : state.OffsetY < maximumOffset;
            if (!canMove)
            {
                ClearEdgeScroll(session);
                return false;
            }

            if (!ReferenceEquals(session.EdgeScrollRegistration, registration) || session.EdgeDirection != direction)
            {
                session.EdgeScrollRegistration = registration;
                session.EdgeDirection = direction;
                session.EdgeEnteredAt = now;
                session.EdgeLastStepAt = 0;
            }
            double edgeDistance = inTopBand ? fromTop : fromBottom;
            geometry = new EdgeScrollGeometry(panel.Viewport, direction, Math.Clamp(1 - edgeDistance / band, 0, 1));
            return true;
        }

        ClearEdgeScroll(session);
        return false;
    }

    private static void ClearEdgeScroll(Session session)
    {
        session.EdgeScrollRegistration = null;
        session.EdgeDirection = 0;
        session.EdgeEnteredAt = 0;
        session.EdgeLastStepAt = 0;
    }

    private static bool IsWithinAncestry(UiElement? element, UiElement ancestor)
    {
        for (UiNode? current = element; current is not null; current = current.Parent)
            if (ReferenceEquals(current, ancestor)) return true;
        return false;
    }

    private readonly record struct EdgeScrollGeometry(ScrollViewport Viewport, int Direction, double EdgeDepth);

    private bool IsWithinRoot(UiElement element)
    {
        for (UiNode? current = element; current is not null; current = current.Parent)
            if (ReferenceEquals(current, _root)) return true;
        return false;
    }

    private bool ValidateSession(Session session) => IsCurrent(session) && _coordinator is not null &&
        (session.Started || _coordinator.IsDragRegistrationEligible(session.Source.Element, out _) && IsRegistrationCurrent(session.Source));

    private bool IsCurrent(Session session) => ReferenceEquals(_session, session) && IsSessionRootCurrent(session) &&
        (session.Started || IsRegistrationCurrent(session.Source));

    private bool IsClickCurrent(Session session) => !_closed && session.Source.Live && session.Source.Clicked is not null &&
        ReferenceEquals(session.Root, _root) && _root.AttachmentVersion == session.RootVersion &&
        IsRegistrationCurrent(session.Source) &&
        Math.Max(Math.Abs(session.X - session.StartX), Math.Abs(session.Y - session.StartY)) < PointerThreshold &&
        _coordinator is not null && _coordinator.IsDragRegistrationEligible(session.Source.Element, out _) && IsRegistrationCurrent(session.Source) &&
        _coordinator.TryResolveDragElement(session.X, session.Y, out UiElement? hit, out _, out _) &&
        ReferenceEquals(hit, session.Source.Element) && IsRegistrationCurrent(session.Source);

    private void ReconcileTarget(Session session, double x, double y, bool over)
    {
        if (!IsCurrent(session) || _coordinator is null) return;
        Registration? next = null;
        if (double.IsFinite(x) && _coordinator.TryResolveDragElement(x, y, out UiElement? hit, out _, out _))
            next = FindNearest(hit!, source: false, x, y, out _);
        if (ReferenceEquals(session.Target, next))
        {
            if (!over || !ReferenceEquals(session.FeedbackTarget, next)) return;
            if (next is null || !TryContext(session, next, x, y, out DragContext sameContext)) return;
            if (!ReferenceEquals(CurrentTarget(x, y, out _), next)) return;
            bool accepted;
            if (!IsSessionIdentityCurrent(session, next)) { RequestTermination(session, DragCompletionKind.Cancelled, DragCompletionReason.Invalidated); return; }
            try { accepted = InvokeCallback(session, () => next.CanDrop!(sameContext)); }
            catch (Exception error) { Terminate(session, DragCompletionKind.Faulted, DragCompletionReason.CallbackFault, error); return; }
            if (!ContinueAfterCallback(session) || !ReferenceEquals(CurrentTarget(x, y, out _), next) || !IsSessionIdentityCurrent(session, next)) return;
            try { InvokeCallback(session, () => next.Feedback?.Invoke(new DragFeedback(DragFeedbackKind.Over, accepted))); }
            catch (Exception error) { Terminate(session, DragCompletionKind.Faulted, DragCompletionReason.CallbackFault, error); }
            ContinueAfterCallback(session);
            return;
        }
        Registration? previous = session.FeedbackTarget;
        session.FeedbackTarget = null;
        session.Target = null;
        if (previous is not null && IsRegistrationCurrent(previous) &&
            _coordinator.IsDragRegistrationEligible(previous.Element, out _) && IsRegistrationCurrent(previous))
        {
            try { InvokeCallback(session, () => previous.Feedback?.Invoke(new DragFeedback(DragFeedbackKind.Leave, false))); }
            catch (Exception error) { Terminate(session, DragCompletionKind.Faulted, DragCompletionReason.CallbackFault, error); return; }
            if (!ContinueAfterCallback(session)) return;
        }
        if (next is null || !next.Live || !_coordinator.IsDragRegistrationEligible(next.Element, out _) ||
            !ReferenceEquals(CurrentTarget(x, y, out _), next)) return;
        session.Target = next;
        if (!TryContext(session, next, x, y, out DragContext context)) { session.Target = null; return; }
        if (!ReferenceEquals(CurrentTarget(x, y, out _), next) || !IsSessionIdentityCurrent(session, next))
        { session.Target = null; return; }
        bool canDrop;
        try { canDrop = InvokeCallback(session, () => next.CanDrop!(context)); }
        catch (Exception error) { Terminate(session, DragCompletionKind.Faulted, DragCompletionReason.CallbackFault, error); return; }
        if (!ContinueAfterCallback(session) || !ReferenceEquals(session.Target, next) ||
            !ReferenceEquals(CurrentTarget(x, y, out _), next) || !IsSessionIdentityCurrent(session, next))
        {
            if (ReferenceEquals(session.Target, next)) session.Target = null;
            return;
        }
        session.FeedbackTarget = next;
        try { InvokeCallback(session, () => next.Feedback?.Invoke(new DragFeedback(DragFeedbackKind.Enter, canDrop))); }
        catch (Exception error) { Terminate(session, DragCompletionKind.Faulted, DragCompletionReason.CallbackFault, error); }
        ContinueAfterCallback(session);
    }

    private bool TryContext(Session session, Registration target, double x, double y, out DragContext context)
    {
        context = default;
        if (_coordinator is null || !IsRegistrationCurrent(target) ||
            !_coordinator.TryGetDragElementGeometry(target.Element, x, y, out LogicalBounds bounds) ||
            !IsRegistrationCurrent(target)) return false;
        context = new DragContext(session.Payload, session.Source.Element, target.Element, x, y, x - bounds.X, y - bounds.Y);
        return true;
    }

    private Registration? CurrentTarget(double x, double y, out LogicalBounds bounds)
    {
        bounds = default;
        if (_coordinator is null || !_coordinator.TryResolveDragElement(x, y, out UiElement? hit, out _, out _)) return null;
        return FindNearest(hit!, source: false, x, y, out bounds);
    }

    private Registration? FindNearest(UiElement element, bool source, double x, double y, out LogicalBounds bounds)
    {
        bounds = default;
        for (UiElement? current = element; current is not null; current = current.Parent)
        {
            for (int i = _registrations.Count - 1; i >= 0; i--)
            {
                Registration registration = _registrations[i];
                if ((source ? !registration.IsSource : !registration.IsTarget) || !ReferenceEquals(registration.Element, current) ||
                    !IsRegistrationCurrent(registration)) continue;
                if (_coordinator!.IsDragRegistrationEligible(current, out _) && IsRegistrationCurrent(registration) &&
                    _coordinator.TryGetDragElementGeometry(current, x, y, out bounds) && IsRegistrationCurrent(registration)) return registration;
                break;
            }
        }
        bounds = default;
        return null;
    }

    private T InvokeCallback<T>(Session session, Func<T> callback)
    {
        _callbackDepth++;
        try { return callback(); }
        finally { _callbackDepth--; }
    }

    private void InvokeCallback(Session session, Action callback)
    {
        _callbackDepth++;
        try { callback(); }
        finally { _callbackDepth--; }
    }

    private bool ContinueAfterCallback(Session session)
    {
        if (session.PendingTermination is { } pending)
        {
            Terminate(session, pending.Kind, pending.Reason, session.PendingFault, session.PendingFaultReport);
            return false;
        }
        if (_treeChangedPending && !_dispatchingTerminal) DrainPending(reconcileGeometry: false);
        if (!ValidateSession(session))
        {
            RequestTermination(session, DragCompletionKind.Cancelled, DragCompletionReason.Invalidated);
            return false;
        }
        return true;
    }

    private void RequestTermination(Session session, DragCompletionKind kind, DragCompletionReason reason)
    {
        if (_callbackDepth != 0)
        {
            session.PendingTermination ??= (kind, reason);
            return;
        }
        Terminate(session, kind, reason);
    }

    private void RequestCompetingTermination()
    {
        if (_session is { } active)
            RequestTermination(active, DragCompletionKind.Cancelled, DragCompletionReason.CompetingInput);
        else if (_terminatingSession is { Committing: false } terminating)
            terminating.PendingTermination ??= (DragCompletionKind.Cancelled, DragCompletionReason.CompetingInput);
    }

    private void Terminate(Session session, DragCompletionKind kind, DragCompletionReason reason, Exception? fault = null, bool reportFault = true)
    {
        if (_callbackDepth != 0)
        {
            if (fault is not null)
            {
                session.PendingTermination = (DragCompletionKind.Faulted, DragCompletionReason.CallbackFault);
                session.PendingFault = fault;
                session.PendingFaultReport = reportFault;
            }
            else session.PendingTermination ??= (kind, reason);
            return;
        }
        if (!ReferenceEquals(_session, session) || session.Terminal) return;
        session.Terminal = true;
        ClearEdgeScroll(session);
        _session = null;
        _terminatingSession = session;
        session.Committing = true;
        _dispatchingTerminal = true;
        ClearVisual();
        bool clickDispatched = false;
        List<Exception>? failures = fault is null || !reportFault ? null : [fault];
        try
        {
            try { _releaseCapture(); }
            catch (Exception error)
            {
                (failures ??= []).Add(error); kind = DragCompletionKind.Faulted;
                reason = DragCompletionReason.CallbackFault; fault = error;
            }
            if (kind != DragCompletionKind.Faulted && reason == DragCompletionReason.BelowThreshold &&
                session.ClickEligible && session.PendingTermination is null && IsClickCurrent(session))
            {
                session.ClickEligible = false;
                clickDispatched = true;
                try { InvokeCallback(session, session.Source.Clicked!); }
                catch (Exception error) { (failures ??= []).Add(error); }
            }
            Registration? target = session.FeedbackTarget;
            session.Target = null;
            session.FeedbackTarget = null;
            if (target is not null && target.Live && _coordinator?.IsDragRegistrationEligible(target.Element, out _) == true &&
                IsRegistrationCurrent(target))
            {
                try { InvokeCallback(session, () => target.Feedback?.Invoke(new DragFeedback(DragFeedbackKind.Leave, false))); }
                catch (Exception error) { (failures ??= []).Add(error); kind = DragCompletionKind.Faulted; reason = DragCompletionReason.CallbackFault; fault ??= error; }
            }
        }
        catch (Exception error)
        {
            (failures ??= []).Add(error); kind = DragCompletionKind.Faulted;
            reason = DragCompletionReason.CallbackFault; fault ??= error;
        }
        finally
        {
            if (!clickDispatched)
            {
                try { InvokeCallback(session, () => session.Source.Completed?.Invoke(new DragCompletion(kind, reason, fault))); }
                catch (Exception error) { (failures ??= []).Add(error); }
            }
            session.Payload = null; _terminatingSession = null; _dispatchingTerminal = false;
        }
        ReportFailures(failures);
    }

    private void Retire(Registration registration)
    {
        if (!registration.Live) return;
        registration.Live = false;
        _registrations.Remove(registration);
        if (_session is { } session)
        {
            if (ReferenceEquals(session.Source, registration) && !session.Started)
                RequestTermination(session, DragCompletionKind.Cancelled, DragCompletionReason.Invalidated);
            if (ReferenceEquals(session.Target, registration) || ReferenceEquals(session.FeedbackTarget, registration))
            {
                session.Target = null;
                session.FeedbackTarget = null;
            }
            if (ReferenceEquals(session.EdgeScrollRegistration, registration)) ClearEdgeScroll(session);
        }
        if (_terminatingSession is { } terminating)
        {
            if (ReferenceEquals(terminating.Target, registration) || ReferenceEquals(terminating.FeedbackTarget, registration))
            {
                terminating.Target = null;
                terminating.FeedbackTarget = null;
            }
        }
    }

    internal void Close()
    {
        if (_closed) return;
        try { Cancel(DragCompletionReason.WindowClosed); }
        finally
        {
            _closed = true;
            foreach (Registration registration in _registrations.ToArray()) registration.Live = false;
            _registrations.Clear();
            _coordinator = null;
        }
    }

    private void VerifyRegistrationThread()
    {
        if (Environment.CurrentManagedThreadId != _ownerThreadId)
            throw new InvalidOperationException("Drag and drop registrations must be disposed on their owning UI thread.");
    }

    private void ReportFailures(List<Exception>? failures)
    {
        if (failures is not { Count: > 0 }) return;
        Exception error = failures.Count == 1 ? failures[0] : new AggregateException("Drag and drop callbacks or cleanup failed.", failures);
        _reportFailure(error);
    }

    private sealed class Session(long id, Registration source, double x, double y, UiRoot root)
    {
        internal readonly long Id = id;
        internal readonly Registration Source = source;
        internal readonly UiRoot Root = root;
        internal readonly long RootVersion = root.AttachmentVersion;
        internal readonly double StartX = x, StartY = y;
        internal double X, Y;
        internal bool Started, Terminal;
        internal bool ClickEligible;
        internal bool Committing;
        internal Exception? PendingFault;
        internal bool PendingFaultReport = true;
        internal object? Payload;
        internal Registration? Target;
        internal Registration? FeedbackTarget;
        internal Registration? EdgeScrollRegistration;
        internal int EdgeDirection;
        internal long EdgeEnteredAt;
        internal long EdgeLastStepAt;
        internal bool EdgeScrollFeedbackPending;
        internal (DragCompletionKind Kind, DragCompletionReason Reason)? PendingTermination;
    }

    internal enum RegistrationKind { Source, Target, EdgeScroll }

    private sealed class Registration(UiDragDrop owner, UiElement element, RegistrationKind kind,
        Func<object?>? payloadFactory, Action<DragCompletion>? completed, Func<DragContext, bool>? canDrop,
        Func<DragContext, bool>? tryDrop, Action<DragFeedback>? feedback, ControlPlacement? representation,
        Action? clicked) : IDisposable
    {
        internal readonly UiElement Element = element;
        internal readonly long AttachmentVersion = element.AttachmentVersion;
        internal RegistrationKind Kind { get; } = kind;
        internal bool IsSource => Kind == RegistrationKind.Source;
        internal bool IsTarget => Kind == RegistrationKind.Target;
        internal bool IsEdgeScroll => Kind == RegistrationKind.EdgeScroll;
        internal readonly Func<object?>? PayloadFactory = payloadFactory;
        internal readonly Action<DragCompletion>? Completed = completed;
        internal readonly Func<DragContext, bool>? CanDrop = canDrop;
        internal readonly Func<DragContext, bool>? TryDrop = tryDrop;
        internal readonly Action<DragFeedback>? Feedback = feedback;
        internal readonly ControlPlacement? Representation = representation;
        internal readonly Action? Clicked = clicked;
        internal bool Live = true;
        public void Dispose() { owner.VerifyRegistrationThread(); owner.Retire(this); }
    }
}

internal sealed record DragVisualSnapshot(ControlDrawing Drawing, CapturedBoxDecoration? Decoration,
    double OffsetX, double OffsetY, double Width, double Height, CapturedRoundedClip? RoundedClipReference = null);

/// <summary>Data supplied to a drop target.</summary>
/// <param name="Payload">The source-produced payload.</param>
/// <param name="Source">The registered source element.</param>
/// <param name="Target">The selected registered target.</param>
/// <param name="WindowX">The pointer's horizontal coordinate in the window.</param>
/// <param name="WindowY">The pointer's vertical coordinate in the window.</param>
/// <param name="TargetX">The pointer's horizontal coordinate relative to the target.</param>
/// <param name="TargetY">The pointer's vertical coordinate relative to the target.</param>
public readonly record struct DragContext(object? Payload, UiElement Source, UiElement Target,
    double WindowX, double WindowY, double TargetX, double TargetY);

/// <summary>Target feedback state.</summary>
/// <param name="Kind">Whether the pointer entered, remains over, or left the target.</param>
/// <param name="Accepted">Whether the current target accepts the payload.</param>
public readonly record struct DragFeedback(DragFeedbackKind Kind, bool Accepted);

/// <summary>Drag target feedback phases.</summary>
public enum DragFeedbackKind
{
    /// <summary>The pointer entered the target.</summary>
    Enter,
    /// <summary>The pointer moved within the target.</summary>
    Over,
    /// <summary>The pointer left the target.</summary>
    Leave
}

/// <summary>One terminal result for an armed drag.</summary>
/// <param name="Kind">Whether the payload was dropped, rejected, cancelled or faulted.</param>
/// <param name="Reason">The terminal path taken by the drag.</param>
/// <param name="Fault">The callback exception for a faulted drag, when available.</param>
public readonly record struct DragCompletion(DragCompletionKind Kind, DragCompletionReason Reason, Exception? Fault = null);

/// <summary>The outcome of a drag session after it has ended.</summary>
public enum DragCompletionKind
{
    /// <summary>The target accepted and completed the drop.</summary>
    Dropped,
    /// <summary>No target accepted the payload.</summary>
    Rejected,
    /// <summary>The session ended before a drop.</summary>
    Cancelled,
    /// <summary>A source, target or notification callback failed.</summary>
    Faulted
}

/// <summary>The event or condition that ended a drag session.</summary>
public enum DragCompletionReason
{
    /// <summary>No additional reason was recorded.</summary>
    None,
    /// <summary>The pointer movement did not cross the drag threshold.</summary>
    BelowThreshold,
    /// <summary>The source payload factory returned no payload.</summary>
    PayloadDeclined,
    /// <summary>No registered target was under the pointer.</summary>
    NoTarget,
    /// <summary>The selected target declined the payload.</summary>
    Rejected,
    /// <summary>A source or target registration was invalidated.</summary>
    Invalidated,
    /// <summary>The session was explicitly cancelled.</summary>
    Cancelled,
    /// <summary>Escape cancelled the session.</summary>
    Escape,
    /// <summary>The window was deactivated.</summary>
    Deactivated,
    /// <summary>Pointer capture was lost.</summary>
    CaptureLost,
    /// <summary>Another input operation took ownership.</summary>
    CompetingInput,
    /// <summary>The window closed.</summary>
    WindowClosed,
    /// <summary>A drag callback threw an exception.</summary>
    CallbackFault
}
