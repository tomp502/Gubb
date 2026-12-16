using Gubb.Controls;
using Gubb.Ui;

namespace Gubb.Hosting;

public sealed partial class UiWindow
{
    private OwnerModalFormSession? _ownerModalFormSession;
    /// <summary>Opens a compiled form as a non-blocking owner-modal dialog.</summary>
    /// <param name="form">The single-use form to open.</param>
    /// <param name="completed">Called once after successful retirement and reservation release.</param>
    public UiFormDialog OpenModalForm(UiForm form, Action<UiFormDialogOutcome> completed)
    {
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(completed);
        VerifyOpen();
        if (_ownerModalReservation is not null)
            throw new InvalidOperationException("An owner-modal child is already open for this window.");
        form.ValidateOwnerModalOpen(this);

        using var operation = EnterOperation();
        VerifyOpen();
        if (_ownerModalReservation is not null)
            throw new InvalidOperationException("An owner-modal child is already open for this window.");
        if (_context.IsRetained || _geometry is null || _coordinator is null || _interactionsStopped)
            throw new InvalidOperationException("This window cannot open an owner-modal form now.");

        var session = new OwnerModalFormSession(this, completed);
        var reservation = new OwnerModalReservation(null, null, session);
        _ownerModalReservation = reservation;
        OwnerModalInputRevision = unchecked(OwnerModalInputRevision + 1);
        bool started = false;
        bool Current() => ReferenceEquals(_ownerModalReservation, reservation) &&
            _state == UiWindowState.Open && !_context.IsRetained && !_context.FormOpeningCancelled;
        try
        {
            _ownerModalRestoreFocus = null;
            _ownerModalRestoreAttachment = 0;
            _ownerModalRestorePending = false;
            _ownerModalRestorePreserveCurrentFocus = false;
            CancelMiddleClickGesture();
            if (!Current()) throw new InvalidOperationException("The owner changed while opening the modal form.");
            ControlCoordinator coordinator = _coordinator!;
            var focus = coordinator.CaptureKeyboardFocus();
            if (!Current()) throw new InvalidOperationException("The owner changed while opening the modal form.");
            _ownerModalRestoreFocus = focus.Control;
            _ownerModalRestoreAttachment = focus.AttachmentVersion;
            _ownerModalRestorePending = false;
            _ownerModalRestorePreserveCurrentFocus = false;
            coordinator.InvalidatePendingEditorClipboardRead();
            RetireToolTipForInput();
            if (!Current()) throw new InvalidOperationException("The owner changed while opening the modal form.");
            CancelMenuInput(restoreFocus: false);
            if (!Current()) throw new InvalidOperationException("The owner changed while opening the modal form.");
            coordinator.CancelInput(cancelDrag: false);
            if (!Current()) throw new InvalidOperationException("The owner changed while opening the modal form.");
            _dragDrop.Cancel(DragCompletionReason.CompetingInput);
            if (!Current()) throw new InvalidOperationException("The owner changed while opening the modal form.");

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
            reservation.Child = child;
            _ownerModalRestoreFocus = focus.Control;
            _ownerModalRestoreAttachment = focus.AttachmentVersion;
            _ownerModalRestorePending = false;
            _ownerModalRestorePreserveCurrentFocus = false;
            reservation.Started = true;
            started = true;
            return session.Handle;
        }
        catch
        {
            if (ReferenceEquals(_ownerModalReservation, reservation))
                ClearOwnerModalReservation(reservation, restoreFocus: false);
            throw;
        }
        finally
        {
            if (ReferenceEquals(_ownerModalReservation, reservation) && (!started || _context.IsRetained))
                ClearOwnerModalReservation(reservation, restoreFocus: false);
        }
    }

    internal void InvokeOwnerModalFormCompletion(Action completed) => Invoke(completed);
    internal bool IsContextOpening => _context.IsOpening;
    internal bool CanPublishOwnerModalFormOutcome => !_context.IsRetained && _context.CapturedFailure is null;

    internal bool RequestOwnerModalFormClose(OwnerModalFormSession session, object attempt,
        UiFormDialogOutcome outcome)
    {
        VerifyOpen();
        using var operation = EnterOperation();
        if (!ReferenceEquals(_ownerModalFormSession, session) || !session.IsCurrentCloseAttempt(attempt)) return false;
        return _context.RequestCloseGroup(this, session, attempt, outcome);
    }

    internal bool ApproveOwnerModalFormClose(OwnerModalFormSession session, object attempt,
        UiFormDialogOutcome outcome) =>
        ReferenceEquals(_ownerModalFormSession, session) && session.ApproveCloseAttempt(attempt, outcome);

    internal void SetOwnerModalFormSession(OwnerModalFormSession session) => _ownerModalFormSession = session;
}
