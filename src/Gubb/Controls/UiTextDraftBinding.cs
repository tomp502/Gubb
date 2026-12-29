using System.ComponentModel;
using System.Runtime.ExceptionServices;

namespace Gubb.Controls;

/// <summary>Supplies display formatting and text validation for an opt-in draft text binding.</summary>
/// <remarks>The formatter runs when a model value is displayed. The parser/validator runs when validating or committing user input; an accepted result supplies the string written to the model.</remarks>
public sealed class UiTextDraftPolicy
{
    /// <summary>Uses the model string as displayed and accepts entered strings unchanged.</summary>
    public static UiTextDraftPolicy Identity { get; } = new();

    private readonly Func<string, string> _format;
    private readonly Func<string, UiTextDraftResult> _parseAndValidate;

    /// <summary>Creates a policy. Omitted delegates use identity formatting and accept all strings.</summary>
    /// <param name="format">Maps a model value to display text; it must return a non-null string.</param>
    /// <param name="parseAndValidate">Maps draft text to an accepted model string or a validation message.</param>
    public UiTextDraftPolicy(Func<string, string>? format = null,
        Func<string, UiTextDraftResult>? parseAndValidate = null)
    {
        _format = format ?? (static value => value);
        _parseAndValidate = parseAndValidate ?? (static value => UiTextDraftResult.Accept(value));
    }

    internal string Format(string value) => _format(value) ??
        throw new InvalidOperationException("A draft text formatter returned null.");

    internal UiTextDraftResult ParseAndValidate(string value) => _parseAndValidate(value);
}

/// <summary>The result of parsing and validating one draft string.</summary>
public readonly struct UiTextDraftResult
{
    private UiTextDraftResult(bool isAccepted, string? value, string? validationError)
    { IsAccepted = isAccepted; Value = value; ValidationError = validationError; }

    /// <summary>Gets whether parsing and validation accepted the draft.</summary>
    public bool IsAccepted { get; }
    /// <summary>Gets the accepted model string, or null for a rejected draft.</summary>
    public string? Value { get; }
    /// <summary>Gets the validation message, or null for an accepted draft.</summary>
    public string? ValidationError { get; }

    /// <summary>Accepts a draft and returns the string to pass to the model setter.</summary>
    /// <param name="value">The accepted model string.</param>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is null.</exception>
    public static UiTextDraftResult Accept(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new(true, value, null);
    }

    /// <summary>Rejects a draft while retaining it in the editor.</summary>
    /// <param name="validationError">A non-empty message explaining the rejection.</param>
    /// <exception cref="ArgumentException"><paramref name="validationError"/> is null or empty.</exception>
    public static UiTextDraftResult Reject(string validationError)
    {
        ArgumentException.ThrowIfNullOrEmpty(validationError);
        return new(false, null, validationError);
    }
}

/// <summary>Owns one staged TextBox binding. Disposing it never commits the draft.</summary>
/// <remarks>All operations are confined to the creating thread. A raw model change sets <see cref="HasConflict"/> while preserving a dirty draft. The conflict clears if the model returns to its last accepted raw value.</remarks>
public sealed class UiTextDraftBinding : IDisposable
{
    private readonly int _threadId = Environment.CurrentManagedThreadId;
    private readonly string _propertyName;
    private Func<string>? _getValue;
    private Action<string>? _setValue;
    private INotifyPropertyChanged? _source;
    private TextBox? _target;
    private UiTextDraftPolicy? _policy;
    private Func<bool>? _ownerCurrent;
    private UiBindingFaultReporter? _faultReporter;
    private PropertyChangedEventHandler? _sourceChanged;
    private EventHandler? _textChanged;
    private IDisposable? _targetDisposalRegistration;
    private EventHandler? _stateChanged;
    private string _draft = string.Empty, _acceptedDisplay = string.Empty, _acceptedRawValue = string.Empty;
    private string? _validationError;
    private long _draftRevision, _modelRevision, _lastTextRevision;
    private bool _isDirty, _hasConflict;
    private bool _active = true, _reserved, _sourceSubscriptionAttempted, _sourceSubscriptionInProgress;
    private bool _deferredSourceUnsubscribe, _writingModel, _initializingTargetSubscription;
    private bool _faultReportingEnabled;
    private readonly bool _applyValidEdits;

    internal UiTextDraftBinding(TextBox target, INotifyPropertyChanged source, string propertyName,
        Func<string> getValue, Action<string> setValue, UiTextDraftPolicy policy, Func<bool>? ownerCurrent = null,
        UiBindingFaultReporter? faultReporter = null, bool applyValidEdits = false)
    {
        _target = target;
        _source = source;
        _propertyName = propertyName;
        _getValue = getValue;
        _setValue = setValue;
        _policy = policy;
        _ownerCurrent = ownerCurrent;
        _faultReporter = faultReporter;
        _applyValidEdits = applyValidEdits;
    }

    /// <summary>Gets the current editor text, including uncommitted input.</summary>
    public string Draft { get { VerifyThread(); return _draft; } }
    /// <summary>Gets whether the draft differs from the latest displayed model value.</summary>
    public bool IsDirty { get { VerifyThread(); return _isDirty; } }
    /// <summary>Gets whether the model changed while this draft was dirty.</summary>
    public bool HasConflict { get { VerifyThread(); return _hasConflict; } private set => _hasConflict = value; }
    /// <summary>Gets the latest validation rejection, if any.</summary>
    public string? ValidationError { get { VerifyThread(); return _validationError; } }

    /// <summary>Raised when draft, conflict, or validation state changes.</summary>
    public event EventHandler? StateChanged
    {
        add { VerifyThread(); _stateChanged += value; }
        remove { VerifyThread(); _stateChanged -= value; }
    }

    internal void Connect()
    {
        TextBox target = _target!;
        INotifyPropertyChanged source = _source!;

        BindingReservations.Reserve(target, nameof(TextBox.Text), this);
        _reserved = true;
        _targetDisposalRegistration = target.RegisterBeforeDisposeCallback(Disconnect);
        _initializingTargetSubscription = true;
        _textChanged = OnTextChanged;
        if (_applyValidEdits)
            target.DraftCommandHandler = HandlePriorityCommand;
        target.TextChanged += _textChanged;
        _lastTextRevision = target.TextRevision;
        _initializingTargetSubscription = false;

        _sourceChanged = OnSourceChanged;
        PropertyChangedEventHandler handler = _sourceChanged;
        bool diagnosticsEnabled = _faultReporter is not null;
        Exception? addError = null, deferredRemovalError = null;
        _sourceSubscriptionAttempted = true;
        _sourceSubscriptionInProgress = true;
        try { source.PropertyChanged += handler; }
        catch (Exception error) { addError = error; }
        finally
        {
            _sourceSubscriptionInProgress = false;
            if (_deferredSourceUnsubscribe)
            {
                _deferredSourceUnsubscribe = false;
                _sourceSubscriptionAttempted = false;
                try { source.PropertyChanged -= handler; }
                catch (Exception error) { deferredRemovalError = error; }
            }
        }
        if (addError is not null && deferredRemovalError is not null)
        {
            if (diagnosticsEnabled) throw new UiBindingSetupFailure(addError, deferredRemovalError);
            throw new AggregateException("Draft binding subscription and cleanup both failed.", addError, deferredRemovalError);
        }
        if (deferredRemovalError is not null) ExceptionDispatchInfo.Capture(deferredRemovalError).Throw();
        if (addError is not null) ExceptionDispatchInfo.Capture(addError).Throw();
        EnsureActive(target, source);
        RefreshModel(source, target);
        _faultReportingEnabled = true;
    }

    /// <summary>Validates the current draft without changing the model or clearing the draft.</summary>
    /// <returns>True when the policy accepts the current text; false when it rejects the text or the draft changed during validation.</returns>
    /// <exception cref="InvalidOperationException">Called from a thread other than the creating thread.</exception>
    /// <exception cref="ObjectDisposedException">The binding has been disposed.</exception>
    public bool Validate()
    {
        VerifyUsable();
        try { return ValidateCore(); }
        catch (Exception error)
        {
            if (_faultReportingEnabled) _faultReporter?.Rethrow(error, UiBindingFaultDirection.TargetToModel);
            throw;
        }
    }

    private bool ValidateCore()
    {
        long draftRevision = _draftRevision, modelRevision = _modelRevision;
        string draft = _draft;
        UiTextDraftResult result = ValidateResult(_policy!.ParseAndValidate(draft));
        if (!IsCurrent(draftRevision, modelRevision)) return false;
        SetValidationError(result.IsAccepted ? null : result.ValidationError);
        if (!IsCurrent(draftRevision, modelRevision)) return false;
        return result.IsAccepted;
    }

    /// <summary>Validates and commits the current draft once; returns false for rejection, conflict or a nested change.</summary>
    /// <returns>True when the current draft is accepted and committed, or when there is no dirty draft; otherwise false.</returns>
    /// <exception cref="InvalidOperationException">Called from a thread other than the creating thread.</exception>
    /// <exception cref="ObjectDisposedException">The binding has been disposed.</exception>
    public bool TryCommit()
    {
        VerifyUsable();
        try { return TryCommitCore(); }
        catch (Exception error)
        {
            if (_faultReportingEnabled) _faultReporter?.Rethrow(error, UiBindingFaultDirection.TargetToModel);
            throw;
        }
    }

    private bool TryCommitCore(bool whileTyping = false)
    {
        if (HasConflict) return false;
        if (!_isDirty) return true;
        long draftRevision = _draftRevision, modelRevision = _modelRevision;
        string draft = _draft;
        UiTextDraftResult result = ValidateResult(_policy!.ParseAndValidate(draft));
        if (!IsCurrent(draftRevision, modelRevision)) return false;
        if (!whileTyping)
            SetValidationError(result.IsAccepted ? null : result.ValidationError);
        if (!IsCurrent(draftRevision, modelRevision) || !result.IsAccepted || HasConflict)
            return false;

        if (_applyValidEdits && result.Value == _acceptedRawValue)
        {
            _isDirty = false;
            PublishState();
            return true;
        }

        INotifyPropertyChanged source = _source!;
        TextBox target = _target!;
        _writingModel = true;
        try { _setValue!(result.Value!); }
        finally { _writingModel = false; }
        if (!IsCurrent(draftRevision, modelRevision)) return false;

        string accepted = ReadFormattedModel(source, target, draftRevision, modelRevision, out string rawValue);
        if (!IsCurrent(draftRevision, modelRevision)) return false;
        // Keep the spelling, caret and undo history unless the setter chose a different number.
        if (_applyValidEdits && rawValue == result.Value)
            accepted = draft;
        _acceptedDisplay = accepted;
        _acceptedRawValue = rawValue;
        _draft = accepted;
        _draftRevision++;
        _isDirty = false;
        HasConflict = false;
        _validationError = null;
        long committedDraftRevision = _draftRevision;
        if (!WriteTargetIfCurrent(target, accepted, committedDraftRevision, modelRevision) &&
            IsCurrent(committedDraftRevision, modelRevision)) PublishState();
        return true;
    }

    /// <summary>Discards the draft and reloads the latest model value.</summary>
    /// <exception cref="InvalidOperationException">Called from a thread other than the creating thread.</exception>
    /// <exception cref="ObjectDisposedException">The binding has been disposed.</exception>
    public void Cancel()
    {
        VerifyUsable();
        try { CancelCore(); }
        catch (Exception error)
        {
            if (_faultReportingEnabled) _faultReporter?.Rethrow(error, UiBindingFaultDirection.ModelToTarget);
            throw;
        }
    }

    private void CancelCore()
    {
        INotifyPropertyChanged source = _source!;
        TextBox target = _target!;
        long modelRevision = _modelRevision;
        long draftRevision = _draftRevision;
        string accepted = ReadFormattedModel(source, target, draftRevision, modelRevision, out string rawValue);
        if (!_active || draftRevision != _draftRevision || modelRevision != _modelRevision || !ReferenceEquals(_source, source) ||
            !ReferenceEquals(_target, target) || target.IsDisposed) return;
        bool stateChanged = _isDirty || HasConflict || _validationError is not null ||
            !StringComparer.Ordinal.Equals(_draft, accepted);
        _acceptedDisplay = accepted;
        _acceptedRawValue = rawValue;
        _draft = accepted;
        _draftRevision++;
        _isDirty = false;
        HasConflict = false;
        _validationError = null;
        long cancelledDraftRevision = _draftRevision;
        bool wroteTarget = WriteTargetIfCurrent(target, accepted, cancelledDraftRevision, modelRevision);
        if (!wroteTarget && stateChanged && IsCurrent(cancelledDraftRevision, modelRevision)) PublishState();
    }

    /// <summary>Disconnects the binding without committing the current draft.</summary>
    /// <exception cref="InvalidOperationException">Called from a thread other than the creating thread.</exception>
    public void Dispose()
    {
        VerifyThread();
        Disconnect();
    }

    private void OnTextChanged(object? sender, EventArgs args)
    {
        if (!_active || _initializingTargetSubscription || _target is not { } target || !ReferenceEquals(sender, target)) return;
        VerifyThread();
        long revision = target.TextRevision;
        if (revision == _lastTextRevision) return;
        _lastTextRevision = revision;
        // A model write sets the accepted display before assigning Text. Even a value outside
        // the input range must remain clean until the user edits it.
        bool modelWrite = _applyValidEdits && !_isDirty && _draft == target.Text;
        _draft = target.Text;
        _draftRevision++;
        _validationError = null;
        if (!_applyValidEdits || modelWrite)
        {
            _isDirty = !StringComparer.Ordinal.Equals(_draft, _acceptedDisplay);
            PublishState();
            return;
        }

        _isDirty = true;
        long edit = _draftRevision;
        try
        {
            if (!TryCommitCore(whileTyping: true) && _active && _draftRevision == edit && OwnerCurrent)
                PublishState();
        }
        catch (Exception error)
        {
            if (_faultReportingEnabled)
                _faultReporter?.Rethrow(error, UiBindingFaultDirection.TargetToModel);
            throw;
        }
    }

    private void OnSourceChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (!_active || _source is null || _writingModel || _sourceSubscriptionInProgress || !OwnerCurrent) return;
        VerifyThread();
        string? changedName = args.PropertyName;
        if (!string.IsNullOrEmpty(changedName) && !StringComparer.Ordinal.Equals(changedName, _propertyName)) return;
        try { OnSourceChangedCore(args); }
        catch (Exception error)
        {
            if (_faultReportingEnabled) _faultReporter?.Rethrow(error, UiBindingFaultDirection.ModelToTarget);
            throw;
        }
    }

    private void OnSourceChangedCore(PropertyChangedEventArgs args)
    {
        INotifyPropertyChanged source = _source!;
        TextBox target = _target!;
        long modelRevision = _modelRevision, draftRevision = _draftRevision;
        string rawValue = ReadRawModelValue(source, target, draftRevision, modelRevision);
        if (!IsCurrent(draftRevision, modelRevision)) return;
        bool valueChanged = !StringComparer.Ordinal.Equals(rawValue, _acceptedRawValue);
        if (!valueChanged)
        {
            if (!HasConflict) return;
            _modelRevision++;
            HasConflict = false;
            PublishState();
            return;
        }
        modelRevision = ++_modelRevision;
        if (_isDirty || HasConflict)
        {
            if (HasConflict) return;
            HasConflict = true;
            PublishState();
            return;
        }

        string accepted = FormatModelValue(rawValue, source, target, draftRevision, modelRevision);
        if (!IsCurrent(draftRevision, modelRevision)) return;
        _acceptedRawValue = rawValue;
        _acceptedDisplay = accepted;
        _draft = accepted;
        _draftRevision++;
        _isDirty = false;
        _validationError = null;
        long currentDraftRevision = _draftRevision;
        if (!WriteTargetIfCurrent(target, accepted, currentDraftRevision, modelRevision) &&
            IsCurrent(currentDraftRevision, modelRevision)) PublishState();
    }

    private void RefreshModel(INotifyPropertyChanged source, TextBox target)
    {
        if (!OwnerCurrent) return;
        long modelRevision = _modelRevision, draftRevision = _draftRevision;
        string accepted = ReadFormattedModel(source, target, draftRevision, modelRevision, out string rawValue);
        if (!IsCurrent(draftRevision, modelRevision) || !ReferenceEquals(_source, source) ||
            !ReferenceEquals(_target, target)) return;
        _acceptedRawValue = rawValue;
        _acceptedDisplay = accepted;
        bool changed = !StringComparer.Ordinal.Equals(_draft, accepted) || HasConflict || _validationError is not null;
        if (!StringComparer.Ordinal.Equals(_draft, accepted)) _draftRevision++;
        _draft = accepted;
        _isDirty = false;
        HasConflict = false;
        _validationError = null;
        long currentDraftRevision = _draftRevision;
        bool wroteTarget = WriteTargetIfCurrent(target, accepted, currentDraftRevision, modelRevision);
        if (!wroteTarget && changed && IsCurrent(currentDraftRevision, modelRevision)) PublishState();
    }

    private string ReadFormattedModel(INotifyPropertyChanged source, TextBox target, long draftRevision,
        long modelRevision, out string rawValue)
    {
        rawValue = ReadRawModelValue(source, target, draftRevision, modelRevision);
        if (!IsCurrent(draftRevision, modelRevision) || !ReferenceEquals(_source, source) ||
            !ReferenceEquals(_target, target)) return _acceptedDisplay;
        return FormatModelValue(rawValue, source, target, draftRevision, modelRevision);
    }

    private string ReadRawModelValue(INotifyPropertyChanged source, TextBox target, long draftRevision, long modelRevision)
    {
        string modelValue = _getValue!() ?? throw new InvalidOperationException("A draft binding getter returned null.");
        if (!IsCurrent(draftRevision, modelRevision) || !ReferenceEquals(_source, source) ||
            !ReferenceEquals(_target, target)) return _acceptedRawValue;
        return modelValue;
    }

    private string FormatModelValue(string modelValue, INotifyPropertyChanged source, TextBox target,
        long draftRevision, long modelRevision)
    {
        string formatted = _policy!.Format(modelValue);
        if (!IsCurrent(draftRevision, modelRevision) || !ReferenceEquals(_source, source) ||
            !ReferenceEquals(_target, target)) return _acceptedDisplay;
        TextBox.ValidateSingleLineText(formatted);
        return formatted;
    }

    private bool HandlePriorityCommand(EditorKey key)
    {
        if (!_isDirty && !HasConflict)
            return false;
        if (key == EditorKey.Escape)
            Cancel();
        else
            TryCommit();
        return true;
    }

    private void SetValidationError(string? value)
    {
        if (StringComparer.Ordinal.Equals(_validationError, value)) return;
        _validationError = value;
        PublishState();
    }

    private void PublishState() => _stateChanged?.Invoke(this, EventArgs.Empty);

    private static UiTextDraftResult ValidateResult(UiTextDraftResult result)
    {
        if (!result.IsAccepted && string.IsNullOrEmpty(result.ValidationError))
            throw new InvalidOperationException("A rejected draft must include a validation message.");
        return result;
    }

    private bool WriteTargetIfCurrent(TextBox target, string value, long draftRevision, long modelRevision)
    {
        if (!IsCurrent(draftRevision, modelRevision) || !ReferenceEquals(_target, target) || target.Text == value) return false;
        target.Text = value;
        return true;
    }

    private bool IsCurrent(long draftRevision, long modelRevision) => _active && OwnerCurrent &&
        draftRevision == _draftRevision && modelRevision == _modelRevision &&
        _target is { IsDisposed: false } && _source is not null;

    private bool OwnerCurrent => _ownerCurrent?.Invoke() ?? true;

    private void EnsureActive(TextBox target, INotifyPropertyChanged source)
    {
        if (!_active || !ReferenceEquals(_target, target) || !ReferenceEquals(_source, source) || target.IsDisposed || !OwnerCurrent)
            throw new ObjectDisposedException(nameof(UiTextDraftBinding));
    }

    private void VerifyUsable()
    {
        VerifyThread();
        if (!_active || _target is null || _source is null) throw new ObjectDisposedException(nameof(UiTextDraftBinding));
    }

    private void VerifyThread()
    {
        if (Environment.CurrentManagedThreadId != _threadId)
            throw new InvalidOperationException("A draft text binding can only be accessed from its creating UI thread.");
    }

    private void Disconnect()
    {
        if (!_active) return;
        _active = false;
        INotifyPropertyChanged? source = _source;
        TextBox? target = _target;
        PropertyChangedEventHandler? sourceChanged = _sourceChanged;
        EventHandler? textChanged = _textChanged;
        IDisposable? disposalRegistration = _targetDisposalRegistration;
        bool unsubscribeSource = _sourceSubscriptionAttempted;
        bool deferSourceUnsubscribe = unsubscribeSource && _sourceSubscriptionInProgress;
        if (deferSourceUnsubscribe) _deferredSourceUnsubscribe = true;
        bool releaseReservation = _reserved;
        _source = null; _target = null; _getValue = null; _setValue = null; _policy = null;
        _sourceChanged = null; _textChanged = null; _targetDisposalRegistration = null; _ownerCurrent = null; _faultReporter = null;
        _stateChanged = null; _reserved = false; _sourceSubscriptionAttempted = false;

        List<Exception>? errors = null;
        Attempt(() => disposalRegistration?.Dispose());
        if (target is not null && textChanged is not null) Attempt(() => target.TextChanged -= textChanged);
        if (_applyValidEdits && target is not null && target.DraftCommandHandler == HandlePriorityCommand)
            target.DraftCommandHandler = null;
        if (source is INotifyPropertyChanged notifications && sourceChanged is not null && unsubscribeSource && !deferSourceUnsubscribe)
            Attempt(() => notifications.PropertyChanged -= sourceChanged);
        if (target is not null && releaseReservation)
            Attempt(() => BindingReservations.Release(target, nameof(TextBox.Text), this));
        if (errors is { Count: 1 }) ExceptionDispatchInfo.Capture(errors[0]).Throw();
        if (errors is { Count: > 1 }) throw new AggregateException("Draft binding retirement failed.", errors);

        void Attempt(Action action) { try { action(); } catch (Exception error) { (errors ??= []).Add(error); } }
    }
}
