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

    internal UiDragDrop(UiRoot root, int ownerThreadId, Action releaseCapture, Action<Exception> reportFailure, Action invalidateVisual)
    { _root = root; _ownerThreadId = ownerThreadId; _releaseCapture = releaseCapture; _reportFailure = reportFailure; _invalidateVisual = invalidateVisual; }

    /// <summary>Registers a dedicated drag handle and its payload factory.</summary>
    public IDisposable RegisterSource(UiElement handle, Func<object?> createPayload,
        Action<DragCompletion>? completed = null)
        => RegisterSourceCore(handle, createPayload, completed, null);

    /// <summary>Registers a source with an optional detached control used as its drag representation.</summary>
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
        if (_registrations.Any(item => item.Live && item.Element == handle && item.Source))
            throw new InvalidOperationException("The element already has a drag source registration.");
        return Add(new Registration(this, handle, true, createPayload, completed, null, null, null, representation, clicked));
    }

    /// <summary>Registers an element that can accept a dragged payload.</summary>
    public IDisposable RegisterTarget(UiElement element, Func<DragContext, bool> canDrop,
        Func<DragContext, bool> tryDrop, Action<DragFeedback>? feedback = null)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(canDrop);
        ArgumentNullException.ThrowIfNull(tryDrop);
        VerifyUsable();
        DrainPending();
        ValidateElement(element);
        if (_registrations.Any(item => item.Live && item.Element == element && !item.Source))
            throw new InvalidOperationException("The element already has a drop target registration.");
        return Add(new Registration(this, element, false, null, null, canDrop, tryDrop, feedback, null, null));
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
    internal bool HasInputOperation => _session is not null || _terminatingSession is not null;
    internal long SessionId => _session?.Id ?? _terminatingSession?.Id ?? 0;
    internal bool HasOperationForEligibility => _session is not null || _terminatingSession is { Committing: false };

    internal void Bind(Gubb.Controls.ControlCoordinator coordinator, TextContentMeasurer? measureText)
    { _coordinator = coordinator; _measureText = measureText; }

    internal bool PointerPressed(double x, double y)
    {
        if (_callbackDepth != 0)
        {
            RequestCompetingTermination();
            return true;
        }
        if (_closed || _dispatchingTerminal || _session is not null || _coordinator is null) return false;
        if (!_coordinator.TryResolveDragElement(x, y, out UiElement? hit, out _, out _)) return false;
        Registration? source = FindNearest(hit!, source: true, x, y);
        if (source is null || !_coordinator.IsDragRegistrationEligible(source.Element, out _)) return false;
        _session = new Session(++_nextSessionId, source, x, y, _root, CaptureValidity(source.Element));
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
                session.Started = true;
                try { session.Payload = InvokeCallback(session, session.Source.PayloadFactory!); }
                catch (Exception error) { Terminate(session, DragCompletionKind.Faulted, DragCompletionReason.CallbackFault, error); return; }
                if (!ContinueAfterCallback(session)) return;
                if (session.Payload is null) { Terminate(session, DragCompletionKind.Cancelled, DragCompletionReason.PayloadDeclined); return; }
                try
                {
                    _visual = session.Source.Representation is { } representation
                        ? CaptureRepresentation(representation, _measureText)
                        : new DragVisualSnapshot(new RectangleDrawing(new RgbColor(68, 112, 174)), null, 12, 12, 24, 24);
                    NotifyVisualChanged();
                }
                catch (Exception error) { Terminate(session, DragCompletionKind.Faulted, DragCompletionReason.CallbackFault, error); return; }
            }
            else if (_visual is not null) NotifyVisualChanged();
            ReconcileTarget(session, x, y, over: true);
        }
        catch (Exception error) { Terminate(session, DragCompletionKind.Faulted, DragCompletionReason.CallbackFault, error); }
    }

    private static DragVisualSnapshot CaptureRepresentation(ControlPlacement placement, TextContentMeasurer? measureText)
    {
        ValidateRepresentation(placement);
        Control control = placement.Control;
        CapturedBoxDecoration? decoration = DrawingStyleCapture.CaptureBoxDecoration(control);
        ControlDrawing drawing = control.CaptureDrawing(new ControlDrawingCaptureContext(MeasureText: measureText));
        if (drawing is ButtonDrawing button && decoration is not null)
        {
            if (decoration.Background is null && button.BackgroundColor is { } background)
                decoration = decoration with { Background = background };
            drawing = button with { BackgroundColor = null };
        }
        return new DragVisualSnapshot(drawing, decoration,
            placement.Bounds.X, placement.Bounds.Y, placement.Bounds.Width, placement.Bounds.Height);
    }

    internal CapturedControl? CaptureVisual(LogicalBounds viewport)
    {
        if (_visual is not { } visual || _session is not { Started: true } session ||
            !double.IsFinite(session.X) || !double.IsFinite(session.Y)) return null;
        double x = session.X + visual.OffsetX, y = session.Y + visual.OffsetY;
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(x + visual.Width) ||
            !double.IsFinite(y + visual.Height)) return null;
        return new CapturedControl(visual.Drawing, new LogicalBounds(x, y, visual.Width, visual.Height),
            new LogicalBounds(0, 0, visual.Width, visual.Height), visual.Decoration, false, viewport);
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
            session.TargetAccepted = false;
            ReconcileTarget(session, x, y, over: true);
            if (ReferenceEquals(_session, session)) CompleteRelease(session, x, y);
        }
        catch (Exception error) { Terminate(session, DragCompletionKind.Faulted, DragCompletionReason.CallbackFault, error); }
    }

    private void CompleteRelease(Session session, double x, double y)
    {
        if (!ReferenceEquals(_session, session) || session.Terminal) return;
        session.Terminal = true;
        _session = null;
        _terminatingSession = session;
        _dispatchingTerminal = true;
        ClearVisual();
        DragCompletionKind kind = DragCompletionKind.Rejected;
        DragCompletionReason reason = DragCompletionReason.NoTarget;
        Exception? fault = null;
        List<Exception>? failures = fault is null ? null : [fault];
        Registration? target = session.FeedbackTarget;
        session.Target = null;
        session.FeedbackTarget = null;
        try
        {
            try { _releaseCapture(); }
            catch (Exception error) { failures = [error]; kind = DragCompletionKind.Faulted; reason = DragCompletionReason.CallbackFault; fault = error; }

            if (kind != DragCompletionKind.Faulted && session.PendingTermination is { } captureCancellation)
            {
                kind = captureCancellation.Kind; reason = captureCancellation.Reason;
                fault = session.PendingFault;
                if (fault is not null && session.PendingFaultReport) (failures ??= []).Add(fault);
                if (target is not null && target.Live && _coordinator?.IsDragRegistrationEligible(target.Element, out _) == true)
                {
                    try { InvokeCallback(session, () => target.Feedback?.Invoke(new DragFeedback(DragFeedbackKind.Leave, false))); }
                    catch (Exception error)
                    {
                        (failures ??= []).Add(error); kind = DragCompletionKind.Faulted;
                        reason = DragCompletionReason.CallbackFault; fault ??= error;
                    }
                }
            }
            else if (target is not null && target.Live && _coordinator?.IsDragRegistrationEligible(target.Element, out _) == true)
            {
                try { InvokeCallback(session, () => target.Feedback?.Invoke(new DragFeedback(DragFeedbackKind.Leave, false))); }
                catch (Exception error)
                {
                    (failures ??= []).Add(error); kind = DragCompletionKind.Faulted;
                    reason = DragCompletionReason.CallbackFault; fault ??= error;
                }
                if (kind != DragCompletionKind.Faulted && session.PendingTermination is { } leaveCancellation)
                { AdoptPendingTermination(session, ref kind, ref reason, ref fault, ref failures); }
                else if (kind != DragCompletionKind.Faulted && !session.TargetAccepted)
                { kind = DragCompletionKind.Rejected; reason = DragCompletionReason.Rejected; }
                else if (kind != DragCompletionKind.Faulted)
                {
                    bool identityCurrent = IsCommitIdentityCurrent(session, target);
                    if (AdoptPendingTermination(session, ref kind, ref reason, ref fault, ref failures)) { }
                    else if (!identityCurrent)
                    { kind = DragCompletionKind.Cancelled; reason = DragCompletionReason.Invalidated; }
                    else
                    {
                        DragContext refreshed = default;
                        bool refreshedCurrent = _coordinator is not null && TryContext(session, target, x, y, out refreshed) &&
                            ReferenceEquals(CurrentTarget(x, y), target.Element);
                        if (AdoptPendingTermination(session, ref kind, ref reason, ref fault, ref failures)) { }
                        else if (!refreshedCurrent)
                        { kind = DragCompletionKind.Rejected; reason = DragCompletionReason.Rejected; }
                        else if (!IsCommitIdentityStampCurrent(session, target))
                        { kind = DragCompletionKind.Cancelled; reason = DragCompletionReason.Invalidated; }
                        else
                        {
                            bool accepted = false;
                            try { accepted = InvokeCallback(session, () => target.CanDrop!(refreshed)); }
                            catch (Exception error)
                            {
                                (failures ??= []).Add(error); kind = DragCompletionKind.Faulted;
                                reason = DragCompletionReason.CallbackFault; fault = error;
                            }
                            if (kind != DragCompletionKind.Faulted)
                            {
                                if (AdoptPendingTermination(session, ref kind, ref reason, ref fault, ref failures)) { }
                                else
                                {
                                    bool acceptedIdentity = IsCommitIdentityCurrent(session, target);
                                    if (AdoptPendingTermination(session, ref kind, ref reason, ref fault, ref failures)) { }
                                    else if (!acceptedIdentity)
                                    { kind = DragCompletionKind.Cancelled; reason = DragCompletionReason.Invalidated; }
                                    else if (!accepted)
                                    { kind = DragCompletionKind.Rejected; reason = DragCompletionReason.Rejected; }
                                    else
                                    {
                                        bool sameTarget = ReferenceEquals(CurrentTarget(x, y), target.Element);
                                        if (AdoptPendingTermination(session, ref kind, ref reason, ref fault, ref failures)) { }
                                        else if (!sameTarget)
                                        { kind = DragCompletionKind.Rejected; reason = DragCompletionReason.Rejected; }
                                        else
                                        {
                                            bool finalGeometry = TryContext(session, target, x, y, out DragContext finalContext) &&
                                                ReferenceEquals(CurrentTarget(x, y), target.Element);
                                            if (AdoptPendingTermination(session, ref kind, ref reason, ref fault, ref failures)) { }
                                            else if (!finalGeometry)
                                            { kind = DragCompletionKind.Rejected; reason = DragCompletionReason.Rejected; }
                                            else if (!IsCommitIdentityStampCurrent(session, target))
                                            { kind = DragCompletionKind.Cancelled; reason = DragCompletionReason.Invalidated; }
                                            else
                                            {
                                                session.Committing = true;
                                                bool committed = false;
                                                try { committed = InvokeCallback(session, () => target.TryDrop!(finalContext)); }
                                                catch (Exception error)
                                                {
                                                    (failures ??= []).Add(error); kind = DragCompletionKind.Faulted;
                                                    reason = DragCompletionReason.CallbackFault; fault = error;
                                                }
                                                if (kind != DragCompletionKind.Faulted)
                                                {
                                                    kind = committed ? DragCompletionKind.Dropped : DragCompletionKind.Rejected;
                                                    reason = committed ? DragCompletionReason.None : DragCompletionReason.Rejected;
                                                }
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
            else if (kind != DragCompletionKind.Faulted && target is not null) { kind = DragCompletionKind.Cancelled; reason = DragCompletionReason.Invalidated; }
            else if (kind != DragCompletionKind.Faulted)
            {
                kind = DragCompletionKind.Rejected;
                reason = DragCompletionReason.NoTarget;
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

    private bool IsCommitIdentityCurrent(Session session, Registration target)
    {
        // Refresh first: eligibility checks may run application layout callbacks which can
        // invalidate registrations or request cancellation. The final identity check is pure.
        if (_coordinator is null || !_coordinator.IsDragRegistrationEligible(session.Source.Element, out _) ||
            !_coordinator.IsDragRegistrationEligible(target.Element, out _)) return false;
        return session.PendingTermination is null && !_closed && ReferenceEquals(session.Root, _root) && _root.AttachmentVersion == session.RootVersion &&
            session.Source.Live && session.Source.Element.AttachmentVersion == session.SourceVersion && IsValidityCurrent(session.SourceStamps) &&
            target.Live && target.Element.AttachmentVersion == session.TargetVersion && IsValidityCurrent(session.TargetStamps);
    }

    private bool IsCommitIdentityStampCurrent(Session session, Registration target) =>
        session.PendingTermination is null && !_closed && ReferenceEquals(session.Root, _root) && _root.AttachmentVersion == session.RootVersion &&
        session.Source.Live && session.Source.Element.AttachmentVersion == session.SourceVersion && IsValidityCurrent(session.SourceStamps) &&
        target.Live && target.Element.AttachmentVersion == session.TargetVersion && IsValidityCurrent(session.TargetStamps);

    private bool IsSessionIdentityCurrent(Session session, Registration? target = null) =>
        ReferenceEquals(_session, session) && session.PendingTermination is null && !_closed &&
        ReferenceEquals(session.Root, _root) && _root.AttachmentVersion == session.RootVersion &&
        session.Source.Live && session.Source.Element.AttachmentVersion == session.SourceVersion && IsValidityCurrent(session.SourceStamps) &&
        (target is null || target.Live && target.Element.AttachmentVersion == session.TargetVersion && IsValidityCurrent(session.TargetStamps));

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
        if (!_treeChangedPending || _dispatchingTerminal || _callbackDepth != 0 || _draining) return;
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
            if (!ValidateSession(session)) RequestTermination(session, DragCompletionKind.Cancelled, DragCompletionReason.Invalidated);
            else if (reconcileGeometry && session.Started) ReconcileTarget(session, session.X, session.Y, over: false);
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

    private bool IsWithinRoot(UiElement element)
    {
        for (UiNode? current = element; current is not null; current = current.Parent)
            if (ReferenceEquals(current, _root)) return true;
        return false;
    }

    private bool ValidateSession(Session session) => IsCurrent(session) && _coordinator is not null &&
        _coordinator.IsDragRegistrationEligible(session.Source.Element, out _) &&
        (session.Target is null || session.Target.Live && IsValidityCurrent(session.TargetStamps) &&
            _coordinator.IsDragRegistrationEligible(session.Target.Element, out _));

    private bool IsCurrent(Session session) => ReferenceEquals(_session, session) && !_closed &&
        ReferenceEquals(session.Root, _root) && _root.AttachmentVersion == session.RootVersion && session.Source.Live &&
        session.Source.Element.AttachmentVersion == session.SourceVersion && IsValidityCurrent(session.SourceStamps);

    private bool IsClickCurrent(Session session) => !_closed && session.Source.Live && session.Source.Clicked is not null &&
        ReferenceEquals(session.Root, _root) && _root.AttachmentVersion == session.RootVersion &&
        session.Source.Element.AttachmentVersion == session.SourceVersion && IsValidityCurrent(session.SourceStamps) &&
        Math.Max(Math.Abs(session.X - session.StartX), Math.Abs(session.Y - session.StartY)) < PointerThreshold &&
        _coordinator is not null && _coordinator.IsDragRegistrationEligible(session.Source.Element, out _) &&
        _coordinator.TryResolveDragElement(session.X, session.Y, out UiElement? hit, out _, out _) &&
        ReferenceEquals(hit, session.Source.Element);

    private void ReconcileTarget(Session session, double x, double y, bool over)
    {
        if (!IsCurrent(session) || _coordinator is null) return;
        Registration? next = null;
        if (double.IsFinite(x) && _coordinator.TryResolveDragElement(x, y, out UiElement? hit, out _, out _))
            next = FindNearest(hit!, source: false, x, y);
        if (ReferenceEquals(session.Target, next))
        {
            if (!over || !ReferenceEquals(session.FeedbackTarget, next)) return;
            if (next is null || !TryContext(session, next, x, y, out DragContext sameContext)) return;
            bool accepted;
            if (!IsSessionIdentityCurrent(session, next)) { RequestTermination(session, DragCompletionKind.Cancelled, DragCompletionReason.Invalidated); return; }
            try { accepted = InvokeCallback(session, () => next.CanDrop!(sameContext)); }
            catch (Exception error) { Terminate(session, DragCompletionKind.Faulted, DragCompletionReason.CallbackFault, error); return; }
            session.TargetAccepted = accepted;
            if (!ContinueAfterCallback(session) || !ReferenceEquals(CurrentTarget(x, y), next.Element) || !IsSessionIdentityCurrent(session, next)) return;
            try { InvokeCallback(session, () => next.Feedback?.Invoke(new DragFeedback(DragFeedbackKind.Over, accepted))); }
            catch (Exception error) { Terminate(session, DragCompletionKind.Faulted, DragCompletionReason.CallbackFault, error); }
            ContinueAfterCallback(session);
            return;
        }
        Registration? previous = session.FeedbackTarget;
        session.FeedbackTarget = null;
        session.Target = null;
        if (previous is not null && previous.Live)
        {
            try { InvokeCallback(session, () => previous.Feedback?.Invoke(new DragFeedback(DragFeedbackKind.Leave, false))); }
            catch (Exception error) { Terminate(session, DragCompletionKind.Faulted, DragCompletionReason.CallbackFault, error); return; }
            if (!ContinueAfterCallback(session)) return;
        }
        if (next is null || !next.Live || !_coordinator.IsDragRegistrationEligible(next.Element, out _) ||
            !ReferenceEquals(CurrentTarget(x, y), next.Element)) return;
        session.Target = next;
        session.TargetVersion = next.Element.AttachmentVersion;
        session.TargetStamps = CaptureValidity(next.Element);
        if (!TryContext(session, next, x, y, out DragContext context)) { session.Target = null; return; }
        if (!ReferenceEquals(CurrentTarget(x, y), next.Element) || !IsSessionIdentityCurrent(session, next))
        { session.Target = null; return; }
        bool canDrop;
        try { canDrop = InvokeCallback(session, () => next.CanDrop!(context)); }
        catch (Exception error) { Terminate(session, DragCompletionKind.Faulted, DragCompletionReason.CallbackFault, error); return; }
        session.TargetAccepted = canDrop;
        if (!ContinueAfterCallback(session) || !ReferenceEquals(session.Target, next) ||
            !ReferenceEquals(CurrentTarget(x, y), next.Element) || !IsSessionIdentityCurrent(session, next))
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
        if (_coordinator is null || !target.Live || !_coordinator.TryGetDragElementGeometry(target.Element, x, y, out LogicalBounds bounds)) return false;
        context = new DragContext(session.Payload, session.Source.Element, target.Element, x, y, x - bounds.X, y - bounds.Y);
        return true;
    }

    private UiElement? CurrentTarget(double x, double y)
    {
        if (_coordinator is null || !_coordinator.TryResolveDragElement(x, y, out UiElement? hit, out _, out _)) return null;
        return FindNearest(hit!, source: false, x, y)?.Element;
    }

    private Registration? FindNearest(UiElement element, bool source, double x, double y)
    {
        for (UiElement? current = element; current is not null; current = current.Parent)
        {
            for (int i = _registrations.Count - 1; i >= 0; i--)
            {
                Registration registration = _registrations[i];
                if (!registration.Live || registration.Source != source || !ReferenceEquals(registration.Element, current)) continue;
                if (_coordinator!.IsDragRegistrationEligible(current, out _) &&
                    _coordinator.TryGetDragElementGeometry(current, x, y, out _)) return registration;
                break;
            }
        }
        return null;
    }

    private ElementStamp[] CaptureValidity(UiElement element)
    {
        var stamps = new List<ElementStamp>();
        for (UiElement? current = element; current is not null; current = current.Parent)
        {
            stamps.Add(new ElementStamp(current, current.AttachmentVersion, current.DisableRevision, current.DragEligibilityRevision));
            if (ReferenceEquals(current, _root)) break;
        }
        return stamps.ToArray();
    }

    private static bool IsValidityCurrent(ElementStamp[] stamps) => stamps.Length != 0 &&
        stamps.All(stamp => !stamp.Element.IsDisposed && !stamp.Element.IsDetaching &&
            stamp.Element.AttachmentVersion == stamp.AttachmentVersion && stamp.Element.DisableRevision == stamp.DisableRevision &&
            stamp.Element.DragEligibilityRevision == stamp.DragEligibilityRevision);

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
        if (_treeChangedPending) DrainPending(reconcileGeometry: false);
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
            if (target is not null && target.Live && _coordinator?.IsDragRegistrationEligible(target.Element, out _) == true)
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
        if (_session is { } session && (ReferenceEquals(session.Source, registration) || ReferenceEquals(session.Target, registration)))
            RequestTermination(session, DragCompletionKind.Cancelled, DragCompletionReason.Invalidated);
        if (_terminatingSession is { Committing: false } terminating &&
            (ReferenceEquals(terminating.Source, registration) || ReferenceEquals(terminating.Target, registration)))
            terminating.PendingTermination ??= (DragCompletionKind.Cancelled, DragCompletionReason.Invalidated);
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

    private sealed class Session(long id, Registration source, double x, double y, UiRoot root, ElementStamp[] sourceStamps)
    {
        internal readonly long Id = id;
        internal readonly Registration Source = source;
        internal readonly UiRoot Root = root;
        internal readonly long RootVersion = root.AttachmentVersion;
        internal readonly long SourceVersion = source.Element.AttachmentVersion;
        internal readonly ElementStamp[] SourceStamps = sourceStamps;
        internal readonly double StartX = x, StartY = y;
        internal double X, Y;
        internal bool Started, Terminal;
        internal bool ClickEligible;
        internal bool Committing;
        internal bool TargetAccepted;
        internal Exception? PendingFault;
        internal bool PendingFaultReport = true;
        internal object? Payload;
        internal Registration? Target;
        internal Registration? FeedbackTarget;
        internal long TargetVersion;
        internal ElementStamp[] TargetStamps = [];
        internal (DragCompletionKind Kind, DragCompletionReason Reason)? PendingTermination;
    }

    private readonly record struct ElementStamp(UiElement Element, long AttachmentVersion, long DisableRevision, long DragEligibilityRevision);

    private sealed class Registration(UiDragDrop owner, UiElement element, bool source,
        Func<object?>? payloadFactory, Action<DragCompletion>? completed, Func<DragContext, bool>? canDrop,
        Func<DragContext, bool>? tryDrop, Action<DragFeedback>? feedback, ControlPlacement? representation,
        Action? clicked) : IDisposable
    {
        internal readonly UiElement Element = element;
        internal readonly long AttachmentVersion = element.AttachmentVersion;
        internal readonly bool Source = source;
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
    double OffsetX, double OffsetY, double Width, double Height);

/// <summary>Data supplied to a drop target.</summary>
public readonly record struct DragContext(object? Payload, UiElement Source, UiElement Target,
    double WindowX, double WindowY, double TargetX, double TargetY);

/// <summary>Target feedback state.</summary>
public readonly record struct DragFeedback(DragFeedbackKind Kind, bool Accepted);

/// <summary>Drag target feedback phases.</summary>
public enum DragFeedbackKind { Enter, Over, Leave }

/// <summary>One terminal result for an armed drag.</summary>
public readonly record struct DragCompletion(DragCompletionKind Kind, DragCompletionReason Reason, Exception? Fault = null);

public enum DragCompletionKind { Dropped, Rejected, Cancelled, Faulted }

public enum DragCompletionReason { None, BelowThreshold, PayloadDeclined, NoTarget, Rejected, Invalidated, Cancelled, Escape, Deactivated, CaptureLost, CompetingInput, WindowClosed, CallbackFault }
