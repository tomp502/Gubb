namespace Gubb.Hosting;

/// <summary>The normal result of an owner-modal form.</summary>
public enum UiFormDialogOutcome
{
    /// <summary>The form accepted and closed normally.</summary>
    Accepted,
    /// <summary>The form was cancelled or closed without an accepted result.</summary>
    Cancelled
}

/// <summary>Controls one non-blocking owner-modal form and retains its normal outcome.</summary>
public sealed class UiFormDialog
{
    private readonly OwnerModalFormSession _session;

    internal UiFormDialog(OwnerModalFormSession session) => _session = session;

    /// <summary>Gets the normal result, or null if no successful completion has been published.</summary>
    public UiFormDialogOutcome? Outcome => _session.Outcome;

    /// <summary>Requests acceptance. A close veto leaves the form open and returns false.</summary>
    public bool Accept() => _session.RequestClose(UiFormDialogOutcome.Accepted);

    /// <summary>Requests cancellation. A close veto leaves the form open and returns false.</summary>
    public bool Cancel() => _session.RequestClose(UiFormDialogOutcome.Cancelled);
}

internal sealed class OwnerModalFormSession
{
    private readonly UiWindow _owner;
    private readonly int _ownerThread = Environment.CurrentManagedThreadId;
    private Action<UiFormDialogOutcome>? _completed;
    private object? _pendingAttempt;
    private object? _approvedAttempt;
    private UiFormDialogOutcome? _approvedOutcome;
    private UiFormDialogOutcome? _outcome;
    private bool _retired;
    private bool _retirementSucceeded;
    private bool _ownerClosing;
    private bool _completionPublished;

    internal OwnerModalFormSession(UiWindow owner, Action<UiFormDialogOutcome> completed)
    {
        _owner = owner;
        _completed = completed;
        Handle = new UiFormDialog(this);
    }

    internal UiFormDialog Handle { get; }
    internal UiWindow? Child { get; private set; }
    internal UiFormDialogOutcome? Outcome
    {
        get { VerifyOwnerThread(); return _outcome; }
    }
    internal bool WasRetired => _retired;
    internal bool RetiredSuccessfully => _retired && _retirementSucceeded;

    internal void AttachChild(UiWindow child)
    {
        VerifyOwnerThread();
        Child = child;
    }

    internal bool RequestClose(UiFormDialogOutcome outcome)
    {
        VerifyOwnerThread();
        if (_retired || _completionPublished || Child is not { State: UiWindowState.Open } child || _pendingAttempt is not null)
            return false;

        object attempt = new();
        _pendingAttempt = attempt;
        try { return child.RequestOwnerModalFormClose(this, attempt, outcome); }
        finally
        {
            if (ReferenceEquals(_pendingAttempt, attempt)) _pendingAttempt = null;
            if (ReferenceEquals(_approvedAttempt, attempt) && child.State == UiWindowState.Open)
            {
                _approvedAttempt = null;
                _approvedOutcome = null;
            }
        }
    }

    internal bool ApproveCloseAttempt(object attempt, UiFormDialogOutcome outcome)
    {
        VerifyOwnerThread();
        if (_retired || !ReferenceEquals(_pendingAttempt, attempt)) return false;
        _approvedAttempt = attempt;
        _approvedOutcome = outcome;
        return true;
    }

    internal bool IsCurrentCloseAttempt(object attempt) =>
        Environment.CurrentManagedThreadId == _ownerThread &&
        !_retired && ReferenceEquals(_pendingAttempt, attempt);

    internal void Retired(bool ownerClosing, bool successful)
    {
        VerifyOwnerThread();
        if (_retired) return;
        _retired = true;
        _ownerClosing = ownerClosing;
        _retirementSucceeded = successful;
        if (!_owner.IsContextOpening) PublishIfSuccessful();
    }

    internal void OpeningCompleted(bool openingSucceeded)
    {
        VerifyOwnerThread();
        if (!openingSucceeded)
        {
            _completed = null;
            return;
        }
        PublishIfSuccessful();
    }

    private void PublishIfSuccessful()
    {
        if (!_retired || !_retirementSucceeded || _owner.IsContextOpening || !_owner.CanPublishOwnerModalFormOutcome ||
            _completionPublished) return;
        _completionPublished = true;
        _outcome = !_ownerClosing && _approvedOutcome is { } approved ? approved : UiFormDialogOutcome.Cancelled;
        Action<UiFormDialogOutcome>? completed = _completed;
        _completed = null;
        if (completed is not null) _owner.InvokeOwnerModalFormCompletion(() => completed(_outcome.Value));
    }

    private void VerifyOwnerThread()
    {
        if (Environment.CurrentManagedThreadId != _ownerThread)
            throw new InvalidOperationException("Owner-modal form operations are restricted to the owner thread.");
    }
}
