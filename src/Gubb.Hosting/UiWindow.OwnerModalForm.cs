using Gubb.Controls;
using Gubb.Ui;

namespace Gubb.Hosting;

public sealed partial class UiWindow
{
    private OwnerModalFormSession? _ownerModalFormSession;
    internal bool IsFrameworkOwnerModalChild => IsOwnerModalChild && _ownerModalFormSession is null;

    /// <summary>Opens a single-use form as a non-blocking owner-modal dialog.</summary>
    /// <param name="form">The single-use form to open.</param>
    /// <param name="completed">Called once on the owner thread after successful form retirement and release of the modal reservation.</param>
    /// <returns>A handle that can request acceptance or cancellation and read the published outcome.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="form"/> or <paramref name="completed"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The call is not on the owner thread, the window cannot open a child now, or another modal or native operation is active.</exception>
    public UiFormDialog OpenModalForm(UiForm form, Action<UiFormDialogOutcome> completed)
    {
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(completed);
        VerifyOpen();
        if (IsOwnerModalAdmissionBlocked)
            throw new InvalidOperationException("An owner-modal or native operation is already active for this window.");
        form.ValidateOwnerModalOpen(this);

        using var operation = EnterOperation();
        VerifyOpen();
        if (IsOwnerModalAdmissionBlocked)
            throw new InvalidOperationException("An owner-modal or native operation is already active for this window.");
        if (_context.IsRetained || _geometry is null || _coordinator is null || _interactionsStopped)
            throw new InvalidOperationException("This window cannot open an owner-modal form now.");

        var session = new OwnerModalFormSession(this, completed);
        var reservation = new OwnerModalReservation(OwnerModalTestingRole.UiForm, null, session);
        _ownerModalReservation = reservation;
        OwnerModalInputRevision = unchecked(OwnerModalInputRevision + 1);
        bool started = false;
        bool Current() => ReferenceEquals(_ownerModalReservation, reservation) &&
            _state == UiWindowState.Open && !_context.IsRetained && !_context.FormOpeningCancelled;
        try
        {
            ClearPendingOwnerModalFocus();
            CancelMiddleClickGesture();
            if (!Current()) throw new InvalidOperationException("The owner changed while opening the modal form.");
            ControlCoordinator coordinator = _coordinator!;
            var focus = coordinator.CaptureKeyboardFocus();
            if (!Current()) throw new InvalidOperationException("The owner changed while opening the modal form.");
            _ownerModalRestoreFocus = focus.Control;
            _ownerModalRestoreAttachment = focus.AttachmentVersion;
            if (!CancelCompetingInput(coordinator, Current))
                throw new InvalidOperationException("The owner changed while opening the modal form.");

            UiWindow child = form.OpenOwnerModal(this, session, opened =>
            {
                if (!Current()) throw new InvalidOperationException("The owner changed while opening the modal form.");
                reservation.Child = opened;
                session.AttachChild(opened);
                form.InitialiseOwnerModalWindow(opened);
            });
            if (session.WasRetired)
            {
                started = true;
                return session.Handle;
            }
            if (!Current() || child.State != UiWindowState.Open)
            {
                if (child.State == UiWindowState.Open) child.RequestClose();
                throw new InvalidOperationException("The owner-modal form did not remain open.");
            }
            reservation.Started = true;
            started = true;
            return session.Handle;
        }
        finally
        {
            if (ReferenceEquals(_ownerModalReservation, reservation) && (!started || _context.IsRetained))
                ClearOwnerModalReservation(reservation, restoreFocus: false);
        }
    }

    private bool CancelCompetingInput(ControlCoordinator coordinator, Func<bool> current)
    {
        coordinator.InvalidatePendingEditorClipboardRead();
        if (!current()) return false;
        RetireToolTipForInput();
        if (!current()) return false;
        CancelMenuInput(restoreFocus: false);
        if (!current()) return false;
        coordinator.CancelInput(cancelDrag: false);
        if (!current()) return false;
        _dragDrop.Cancel(DragCompletionReason.CompetingInput);
        return current();
    }

    internal void InvokeOwnerModalFormCompletion(Action completed) => Invoke(completed);
    internal bool IsContextOpening => _context.IsOpening;
    internal bool CanPublishOwnerModalFormOutcome => !_context.IsRetained && _context.CapturedFailure is null;

    internal bool RequestOwnerModalFormClose(OwnerModalFormSession session, UiFormDialogOutcome outcome)
    {
        VerifyOpen();
        using var operation = EnterOperation();
        if (!ReferenceEquals(_ownerModalFormSession, session)) return false;
        return _context.RequestCloseGroup(this, session, outcome);
    }

    internal bool ApproveOwnerModalFormClose(OwnerModalFormSession session, UiFormDialogOutcome outcome) =>
        ReferenceEquals(_ownerModalFormSession, session) && session.ApproveCloseAttempt(outcome);

    internal void SetOwnerModalFormSession(OwnerModalFormSession session) => _ownerModalFormSession = session;
}
