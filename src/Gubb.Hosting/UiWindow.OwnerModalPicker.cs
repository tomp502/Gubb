using Gubb.Controls;
using Gubb.Ui;
using System.Runtime.ExceptionServices;

namespace Gubb.Hosting;

internal enum OwnerModalChildRetirement { Normal, OwnerClosing, ContextRetained }

internal enum OwnerModalTestingRole { FilePicker, MessageDialog, MessageBox }

public sealed partial class UiWindow
{
    private OwnerModalReservation? _ownerModalReservation;
    private Control? _ownerModalRestoreFocus;
    private long _ownerModalRestoreAttachment;
    private bool _ownerModalRestorePending;
    private bool _ownerModalRestorePreserveCurrentFocus;
    private (OwnerModalTestingRole Role, long Revision, nint Handle)? _verifiedOwnerModalTestingRetirement;
    internal long OwnerModalInputRevision { get; private set; }

    private sealed class OwnerModalReservation(OwnerModalTestingRole? testingRole,
        Action<UiWindow, OwnerModalChildRetirement>? onRetired, OwnerModalFormSession? formSession = null)
    {
        internal OwnerModalTestingRole? TestingRole { get; } = testingRole;
        internal Action<UiWindow, OwnerModalChildRetirement>? OnRetired { get; } = onRetired;
        internal OwnerModalFormSession? FormSession { get; } = formSession;
        internal UiWindow? Child { get; set; }
        internal bool Started { get; set; }
    }
    internal bool IsOwnerModalInputBlocked => _ownerModalReservation is not null;
    internal bool IsNativePickerAdmissionBlocked => _ownerModalReservation is not null || _prompt is not null ||
        _filePickerRequest is not null || _nativeClosing is not null || _interactionsStopped;
    internal bool IsOwnerModalChild => Owner?._ownerModalReservation is { } reservation && ReferenceEquals(reservation.Child, this);

    internal void ValidateOwnerModalFrame(UiFrameMode requestedFrame)
    {
        VerifyOpen();
        UiNativeTargetKind kind = _native?.Target.Kind ?? throw new InvalidOperationException("The window is not open.");
        UiFrameMode effectiveFrame = _rendering.Factory.ResolveFrame(kind, requestedFrame);
        _rendering.Factory.ValidateOrdinaryFrame(kind, effectiveFrame);
    }

    internal bool TryGetOwnerModalTestingChild(out UiWindow child, out OwnerModalTestingRole role, out long revision)
    {
        VerifyOwnerThread();
        if (_state == UiWindowState.Open && !_context.IsRetained &&
            _ownerModalReservation is { Started: true, Child: { } current } reservation &&
            ReferenceEquals(current.Owner, this))
        {
            child = current;
            if (reservation.TestingRole is not { } testingRole)
            {
                child = null!;
                role = default;
                revision = OwnerModalInputRevision;
                return false;
            }
            role = testingRole;
            revision = OwnerModalInputRevision;
            return true;
        }
        child = null!;
        role = default;
        revision = OwnerModalInputRevision;
        return false;
    }

    internal bool TryGetVerifiedOwnerModalTestingRetirement(out OwnerModalTestingRole role,
        out long revision, out nint handle)
    {
        if (_verifiedOwnerModalTestingRetirement is { } retirement)
        {
            role = retirement.Role;
            revision = retirement.Revision;
            handle = retirement.Handle;
            return true;
        }
        role = default;
        revision = 0;
        handle = 0;
        return false;
    }

    internal bool HasOwnerModalTestingReservation
    {
        get { VerifyOwnerThread(); return _ownerModalReservation is not null; }
    }

    internal TResult RunOwnedNativeModal<TResult>(Func<TResult> show, Action cancel,
        Func<bool> isEnabled, Action<bool> setEnabled)
    {
        ArgumentNullException.ThrowIfNull(show);
        ArgumentNullException.ThrowIfNull(cancel);
        ArgumentNullException.ThrowIfNull(isEnabled);
        ArgumentNullException.ThrowIfNull(setEnabled);
        VerifyOpen();
        if (_context.IsRetained || _context.FormOpeningCancelled || _geometry is null ||
            _coordinator is null || _interactionsStopped || IsNativePickerAdmissionBlocked)
            throw new InvalidOperationException("A native modal operation cannot start while the owner is unavailable or another input operation is active.");

        ControlCoordinator coordinator = _coordinator;
        var reservation = new OwnerModalReservation(null, null);
        Action? nativeClosing = null;
        bool showActive = false;
        bool initiallyEnabled = false;
        Exception? cancelFailure = null;
        Exception? failure = null;
        TResult result = default!;

        bool Current() => ReferenceEquals(_ownerModalReservation, reservation) &&
            ReferenceEquals(_coordinator, coordinator) && _state == UiWindowState.Open &&
            !_context.IsRetained && !_context.FormOpeningCancelled && !_interactionsStopped &&
            ReferenceEquals(_nativeClosing, nativeClosing);

        nativeClosing = () =>
        {
            if (!showActive) return;
            showActive = false;
            try { cancel(); }
            catch (Exception error) { cancelFailure = Combine(cancelFailure, error); }
        };

        Operation operation = EnterNativeOperation();

        try
        {
            _ownerModalReservation = reservation;
            OwnerModalInputRevision = unchecked(OwnerModalInputRevision + 1);
            _ownerModalRestoreFocus = null;
            _ownerModalRestoreAttachment = 0;
            _ownerModalRestorePending = false;
            _ownerModalRestorePreserveCurrentFocus = false;

            RegisterNativeClosing(nativeClosing);

            var focus = coordinator.CaptureKeyboardFocus();
            if (!Current()) throw new InvalidOperationException("The owner changed while preparing the native modal operation.");
            _ownerModalRestoreFocus = focus.Control;
            _ownerModalRestoreAttachment = focus.AttachmentVersion;

            CancelMiddleClickGesture();
            if (!Current()) throw new InvalidOperationException("The owner changed while preparing the native modal operation.");
            coordinator.InvalidatePendingEditorClipboardRead();
            RetireToolTipForInput();
            if (!Current()) throw new InvalidOperationException("The owner changed while preparing the native modal operation.");
            CancelMenuInput(restoreFocus: false);
            if (!Current()) throw new InvalidOperationException("The owner changed while preparing the native modal operation.");
            coordinator.CancelInput(cancelDrag: false);
            if (!Current()) throw new InvalidOperationException("The owner changed while preparing the native modal operation.");
            _dragDrop.Cancel(DragCompletionReason.CompetingInput);
            if (!Current()) throw new InvalidOperationException("The owner changed while preparing the native modal operation.");

            initiallyEnabled = isEnabled();
            if (initiallyEnabled)
            {
                setEnabled(false);
                if (!Current() || isEnabled())
                    throw new InvalidOperationException("The native owner could not be disabled for the modal operation.");
            }

            showActive = true;
            result = show();
            showActive = false;
            if (cancelFailure is not null) failure = cancelFailure;
        }
        catch (Exception error)
        {
            showActive = false;
            failure = Combine(failure, error);
            if (cancelFailure is not null) failure = Combine(failure, cancelFailure);
        }
        finally
        {
            showActive = false;
            try { UnregisterNativeClosing(nativeClosing!); }
            catch (Exception error) { failure = Combine(failure, error); }

            if (ReferenceEquals(_ownerModalReservation, reservation) &&
                _state == UiWindowState.Open && initiallyEnabled)
            {
                try
                {
                    if (!isEnabled())
                    {
                        setEnabled(true);
                        if (_state == UiWindowState.Open && ReferenceEquals(_ownerModalReservation, reservation) && !isEnabled())
                            throw new InvalidOperationException("The native owner could not be re-enabled after the modal operation.");
                    }
                }
                catch (Exception error) { failure = Combine(failure, error); }
            }

            if (ReferenceEquals(_ownerModalReservation, reservation))
            {
                try { ClearOwnerModalReservation(reservation, restoreFocus: true, preserveCurrentFocus: true); }
                catch (Exception error) { failure = Combine(failure, error); }
            }

            try { operation.Dispose(); }
            catch (Exception error) { failure = Combine(failure, error); }
        }

        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
        return result;
    }

    // The callback runs after normal unlink, or once the host can no longer retire the child.
    internal UiWindow? TryOpenOwnerModalChild(UiContent content, UiWindowOptions options,
        OwnerModalTestingRole testingRole, Action<UiWindow, OwnerModalChildRetirement>? onRetired = null,
        Action<UiWindow>? onInitialised = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(options);
        VerifyOpen();
        CancelMiddleClickGesture();
        if (options.Owner is not null && !ReferenceEquals(options.Owner, this))
            throw new ArgumentException("The owner-modal child must be owned by this window.", nameof(options));
        if (_ownerModalReservation is not null) return null;
        ValidateOwnerModalFrame(options.Frame);
        using var operation = EnterOperation();
        VerifyOpen();
        if (_context.IsRetained || _geometry is null || _coordinator is null || _interactionsStopped) return null;
        var reservation = new OwnerModalReservation(testingRole, onRetired);
        _ownerModalReservation = reservation;
        OwnerModalInputRevision = unchecked(OwnerModalInputRevision + 1);
        bool started = false;
        bool Current() => ReferenceEquals(_ownerModalReservation, reservation) &&
            _state == UiWindowState.Open && !_context.IsRetained && !_context.FormOpeningCancelled;
        try
        {
            ControlCoordinator coordinator = _coordinator!;
            var focus = coordinator.CaptureKeyboardFocus();
            if (!Current()) return null;
            _ownerModalRestoreFocus = null;
            _ownerModalRestoreAttachment = 0;
            _ownerModalRestorePending = false;
            _ownerModalRestorePreserveCurrentFocus = false;
            coordinator.InvalidatePendingEditorClipboardRead();
            RetireToolTipForInput();
            if (!Current()) return null;
            CancelMenuInput(restoreFocus: false);
            if (!Current()) return null;
            coordinator.CancelInput(cancelDrag: false);
            if (!Current()) return null;
            _dragDrop.Cancel(DragCompletionReason.CompetingInput);
            if (!Current()) return null;
            UiWindow child = _context.OpenWindowForOwnerModal(content, options with { Owner = this }, opened =>
            {
                if (Current())
                {
                    reservation.Child = opened;
                    onInitialised?.Invoke(opened);
                }
            });
            if (!Current() || child.State != UiWindowState.Open)
            {
                if (child.State == UiWindowState.Open) child.RequestClose();
                return null;
            }
            reservation.Child = child;
            _ownerModalRestoreFocus = focus.Control;
            _ownerModalRestoreAttachment = focus.AttachmentVersion;
            _ownerModalRestorePending = false;
            _ownerModalRestorePreserveCurrentFocus = false;
            reservation.Started = true;
            started = true;
            return child;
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

    internal void OnOwnedWindowRetired(UiWindow child, bool retirementSucceeded)
    {
        if (_ownerModalReservation is { } reservation && ReferenceEquals(reservation.Child, child))
        {
            bool normal = _state == UiWindowState.Open && !_context.IsRetained && !_context.FormOpeningCancelled;
            ClearOwnerModalReservation(reservation, restoreFocus: normal,
                retirement: normal ? OwnerModalChildRetirement.Normal : OwnerModalChildRetirement.OwnerClosing,
                retirementSucceeded: retirementSucceeded);
        }
    }

    private void ClearOwnerModalReservation(OwnerModalReservation reservation, bool restoreFocus,
        OwnerModalChildRetirement? retirement = null, bool retirementSucceeded = false,
        bool preserveCurrentFocus = false)
    {
        if (!ReferenceEquals(_ownerModalReservation, reservation)) return;
        _ownerModalReservation = null;
        Control? prior = _ownerModalRestoreFocus;
        long attachment = _ownerModalRestoreAttachment;
        _ownerModalRestoreFocus = null;
        _ownerModalRestoreAttachment = 0;
        _ownerModalRestorePending = false;
        _ownerModalRestorePreserveCurrentFocus = false;
        if (restoreFocus && _state == UiWindowState.Open && !_context.IsRetained &&
            _coordinator is { } coordinator && IsFocusRequestHostEligible(coordinator))
        {
            long revision = OwnerModalInputRevision;
            bool focused = Invoke(() => coordinator.SetKeyboardFocus(true));
            if (focused && revision == OwnerModalInputRevision && _ownerModalReservation is null &&
                _state == UiWindowState.Open && !_context.IsRetained && ReferenceEquals(_coordinator, coordinator) &&
                IsFocusRequestHostEligible(coordinator))
            {
                bool keepCurrentFocus = preserveCurrentFocus && HasDifferentEligibleFocus(coordinator, prior, attachment);
                if (revision == OwnerModalInputRevision && _ownerModalReservation is null &&
                    _state == UiWindowState.Open && !_context.IsRetained && ReferenceEquals(_coordinator, coordinator) &&
                    IsFocusRequestHostEligible(coordinator) && !keepCurrentFocus && prior is not null && !prior.IsDisposed &&
                    prior.IsAttached && prior.AttachmentVersion == attachment)
                    Invoke(() => coordinator.TryRestoreKeyboardFocus(prior, attachment, () => revision == OwnerModalInputRevision &&
                        _ownerModalReservation is null && IsFocusRequestHostEligible(coordinator)));
            }
        }
        else if (restoreFocus && _state == UiWindowState.Open && !_context.IsRetained)
        {
            _ownerModalRestoreFocus = prior;
            _ownerModalRestoreAttachment = attachment;
            _ownerModalRestorePending = true;
            _ownerModalRestorePreserveCurrentFocus = preserveCurrentFocus;
        }
        if (retirement is { } reason && reservation.Started && reservation.OnRetired is { } callback)
        {
            if (_context.IsRetained) callback(reservation.Child!, OwnerModalChildRetirement.ContextRetained);
            else Invoke(() => callback(reservation.Child!, reason));
        }
        if (retirement is { } formReason && reservation.Child is not null && reservation.FormSession is { } formSession)
            formSession.Retired(formReason != OwnerModalChildRetirement.Normal, retirementSucceeded);
    }

    internal void OwnerModalContextRetained()
    {
        if (_ownerModalReservation is { Started: true } reservation)
            ClearOwnerModalReservation(reservation, restoreFocus: false,
                retirement: OwnerModalChildRetirement.ContextRetained);
    }

    internal void RestoreOwnerModalFocusIfEligible()
    {
        if (!_ownerModalRestorePending || _ownerModalReservation is not null || _state != UiWindowState.Open ||
            _context.IsRetained || _coordinator is not { } coordinator || !IsFocusRequestHostEligible(coordinator)) return;
        Control? prior = _ownerModalRestoreFocus;
        long attachment = _ownerModalRestoreAttachment;
        long revision = OwnerModalInputRevision;
        bool preserveCurrentFocus = _ownerModalRestorePreserveCurrentFocus;
        if (!Invoke(() => coordinator.SetKeyboardFocus(true))) return;
        if (revision != OwnerModalInputRevision || _ownerModalReservation is not null || _state != UiWindowState.Open ||
            _context.IsRetained || !ReferenceEquals(_coordinator, coordinator) || !IsFocusRequestHostEligible(coordinator)) return;
        bool keepCurrentFocus = preserveCurrentFocus && HasDifferentEligibleFocus(coordinator, prior, attachment);
        if (revision != OwnerModalInputRevision || _ownerModalReservation is not null || _state != UiWindowState.Open ||
            _context.IsRetained || !ReferenceEquals(_coordinator, coordinator) || !IsFocusRequestHostEligible(coordinator)) return;
        _ownerModalRestoreFocus = null;
        _ownerModalRestoreAttachment = 0;
        _ownerModalRestorePending = false;
        _ownerModalRestorePreserveCurrentFocus = false;
        if (!keepCurrentFocus && prior is not null && !prior.IsDisposed && prior.IsAttached && prior.AttachmentVersion == attachment)
            Invoke(() => coordinator.TryRestoreKeyboardFocus(prior, attachment, () => revision == OwnerModalInputRevision &&
                _ownerModalReservation is null && IsFocusRequestHostEligible(coordinator)));
    }

    private static bool HasDifferentEligibleFocus(ControlCoordinator coordinator, Control? prior, long attachment)
    {
        var current = coordinator.CaptureKeyboardFocus();
        return current.Control is { } control &&
            (!ReferenceEquals(control, prior) || current.AttachmentVersion != attachment) &&
            !control.IsDisposed && control.IsAttached && control.AttachmentVersion == current.AttachmentVersion;
    }

    private void ClearPendingOwnerModalFocus()
    {
        _ownerModalRestoreFocus = null;
        _ownerModalRestoreAttachment = 0;
        _ownerModalRestorePending = false;
        _ownerModalRestorePreserveCurrentFocus = false;
    }

    internal bool CloseOwnerModalChildOnEscape(bool repeat, UiKeyModifiers modifiers)
    {
        if (!IsOwnerModalChild || repeat || modifiers != UiKeyModifiers.None || _state != UiWindowState.Open) return false;
        RequestClose();
        return true;
    }

}
