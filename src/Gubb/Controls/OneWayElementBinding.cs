using System.ComponentModel;
using System.Runtime.ExceptionServices;
using Gubb.Ui;

namespace Gubb.Controls;

internal sealed class OneWayElementBinding<TTarget, TValue, TSource> : IDisposable
    where TTarget : UiElement where TSource : class, INotifyPropertyChanged
{
    private readonly int _threadId = Environment.CurrentManagedThreadId;
    private readonly string _propertyName;
    private Func<TSource, TValue>? _getValue;
    private Action<TTarget, TValue>? _setValue;
    private TTarget? _target;
    private IDisposable? _targetDisposalRegistration;
    private TSource? _source;
    private PropertyChangedEventHandler? _handler;
    private Func<bool>? _ownerCurrent;
    private UiBindingFaultReporter? _faultReporter;
    private long _generation, _refreshAttempt;
    private bool _active = true, _sourceSubscriptionAttempted, _sourceSubscriptionInProgress, _deferredSourceUnsubscribe;
    private bool _faultReportingEnabled;

    internal OneWayElementBinding(TTarget target, TSource source, string propertyName,
        Func<TSource, TValue> getValue, Action<TTarget, TValue> setValue, Func<bool>? ownerCurrent = null,
        UiBindingFaultReporter? faultReporter = null)
    {
        ArgumentNullException.ThrowIfNull(target); ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrEmpty(propertyName); ArgumentNullException.ThrowIfNull(getValue); ArgumentNullException.ThrowIfNull(setValue);
        _target = target; _source = source; _propertyName = propertyName; _getValue = getValue; _setValue = setValue;
        _ownerCurrent = ownerCurrent;
        _faultReporter = faultReporter;
        try
        {
            _targetDisposalRegistration = target.RegisterBeforeDisposeCallback(Disconnect);
            ReplaceSource(source);
            _faultReportingEnabled = true;
        }
        catch (Exception error)
        {
            Exception original = error;
            List<Exception> cleanupErrors = [];
            if (faultReporter is not null && error is UiBindingSetupFailure setupFailure)
            {
                original = setupFailure.Error;
                cleanupErrors.Add(setupFailure.CleanupError);
            }
            try { Dispose(); } catch (Exception cleanupError) { cleanupErrors.Add(cleanupError); }
            if (faultReporter is not null) faultReporter.Rethrow(original, UiBindingFaultDirection.Setup, [.. cleanupErrors]);
            if (cleanupErrors.Count == 1) error = new AggregateException("Binding setup and cleanup both failed.", error, cleanupErrors[0]);
            else if (cleanupErrors.Count > 1) error = new AggregateException("Binding setup and cleanup both failed.", new[] { original }.Concat(cleanupErrors));
            ExceptionDispatchInfo.Capture(error).Throw(); throw;
        }
    }

    internal void ReplaceSource(TSource source)
    {
        ArgumentNullException.ThrowIfNull(source); VerifyThread();
        bool diagnosticsEnabled = _faultReporter is not null;
        if (!_active || !OwnerCurrent) throw new ObjectDisposedException(nameof(OneWayElementBinding<TTarget, TValue, TSource>));
        TSource? oldSource = _source; PropertyChangedEventHandler? oldHandler = _handler;
        _generation++; _source = null; _handler = null;
        if (oldSource is not null && oldHandler is not null)
        {
            try { oldSource.PropertyChanged -= oldHandler; }
            catch (Exception error) { Disconnect(); ExceptionDispatchInfo.Capture(error).Throw(); }
        }

        long generation = _generation;
        PropertyChangedEventHandler handler = (_, args) => OnPropertyChanged(source, generation, args.PropertyName);
        _source = source; _handler = handler;
        Exception? addError = null, deferredRemovalError = null;
        _sourceSubscriptionAttempted = true; _sourceSubscriptionInProgress = true;
        try { source.PropertyChanged += handler; } catch (Exception error) { addError = error; }
        finally
        {
            _sourceSubscriptionInProgress = false;
            if (_deferredSourceUnsubscribe)
            {
                _deferredSourceUnsubscribe = false; _sourceSubscriptionAttempted = false;
                try { source.PropertyChanged -= handler; } catch (Exception error) { deferredRemovalError = error; }
            }
        }
        if (addError is not null && deferredRemovalError is not null)
        {
            if (diagnosticsEnabled) throw new UiBindingSetupFailure(addError, deferredRemovalError);
            throw new AggregateException("Binding subscription and cleanup both failed.", addError, deferredRemovalError);
        }
        if (deferredRemovalError is not null) ExceptionDispatchInfo.Capture(deferredRemovalError).Throw();
        if (addError is not null)
        {
            try { Disconnect(); }
            catch (Exception cleanupError)
            {
                if (diagnosticsEnabled) throw new UiBindingSetupFailure(addError, cleanupError);
                throw new AggregateException("Binding setup and cleanup both failed.", addError, cleanupError);
            }
            ExceptionDispatchInfo.Capture(addError).Throw();
        }
        Refresh(source, generation);
    }

    public void Dispose() { VerifyThread(); Disconnect(); }

    private void OnPropertyChanged(TSource source, long generation, string? propertyName)
    {
        VerifyThread();
        if (!_active || !OwnerCurrent || generation != _generation || !ReferenceEquals(_source, source)) return;
        if (!string.IsNullOrEmpty(propertyName) && !StringComparer.Ordinal.Equals(propertyName, _propertyName)) return;
        try { Refresh(source, generation); }
        catch (Exception error)
        {
            if (_faultReportingEnabled) _faultReporter?.Rethrow(error, UiBindingFaultDirection.ModelToTarget);
            throw;
        }
    }

    private void Refresh(TSource source, long generation)
    {
        if (!_active || !OwnerCurrent || generation != _generation || !ReferenceEquals(_source, source)) return;
        long attempt = ++_refreshAttempt;
        TValue value = _getValue!(source);
        if (!_active || !OwnerCurrent || generation != _generation || attempt != _refreshAttempt ||
            !ReferenceEquals(_source, source) || _target is not { IsDisposed: false } target) return;
        VerifyThread();
        _setValue!(target, value);
    }

    private void Disconnect()
    {
        if (!_active) return;
        _active = false; _generation++;
        TSource? source = _source; PropertyChangedEventHandler? handler = _handler;
        IDisposable? registration = _targetDisposalRegistration;
        bool unsubscribeSource = _sourceSubscriptionAttempted;
        bool deferUnsubscribe = unsubscribeSource && _sourceSubscriptionInProgress;
        if (deferUnsubscribe) _deferredSourceUnsubscribe = true;
        _target = null; _source = null; _handler = null; _getValue = null; _setValue = null; _targetDisposalRegistration = null; _ownerCurrent = null; _faultReporter = null;
        _sourceSubscriptionAttempted = false;
        List<Exception>? errors = null;
        Attempt(() => registration?.Dispose());
        if (source is not null && handler is not null && unsubscribeSource && !deferUnsubscribe)
            Attempt(() => source.PropertyChanged -= handler);
        if (errors is { Count: 1 }) ExceptionDispatchInfo.Capture(errors[0]).Throw();
        if (errors is { Count: > 1 }) throw new AggregateException("Binding retirement failed.", errors);
        void Attempt(Action action) { try { action(); } catch (Exception error) { (errors ??= []).Add(error); } }
    }

    private void VerifyThread()
    {
        if (Environment.CurrentManagedThreadId != _threadId)
            throw new InvalidOperationException("A one-way binding can only be accessed from its creating UI thread.");
    }

    private bool OwnerCurrent => _ownerCurrent?.Invoke() ?? true;
}
