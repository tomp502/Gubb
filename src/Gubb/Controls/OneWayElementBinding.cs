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
    private long _generation, _refreshAttempt;
    private bool _active = true, _sourceSubscriptionAttempted, _sourceSubscriptionInProgress, _deferredSourceUnsubscribe;

    internal OneWayElementBinding(TTarget target, TSource source, string propertyName,
        Func<TSource, TValue> getValue, Action<TTarget, TValue> setValue)
    {
        ArgumentNullException.ThrowIfNull(target); ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrEmpty(propertyName); ArgumentNullException.ThrowIfNull(getValue); ArgumentNullException.ThrowIfNull(setValue);
        _target = target; _source = source; _propertyName = propertyName; _getValue = getValue; _setValue = setValue;
        try
        {
            _targetDisposalRegistration = target.RegisterBeforeDispose(Disconnect);
            ReplaceSource(source);
        }
        catch (Exception error)
        {
            try { Dispose(); } catch (Exception cleanupError) { throw new AggregateException("Binding setup and cleanup both failed.", error, cleanupError); }
            ExceptionDispatchInfo.Capture(error).Throw(); throw;
        }
    }

    internal void ReplaceSource(TSource source)
    {
        ArgumentNullException.ThrowIfNull(source); VerifyThread();
        if (!_active) throw new ObjectDisposedException(nameof(OneWayElementBinding<TTarget, TValue, TSource>));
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
            throw new AggregateException("Binding subscription and cleanup both failed.", addError, deferredRemovalError);
        if (deferredRemovalError is not null) ExceptionDispatchInfo.Capture(deferredRemovalError).Throw();
        if (addError is not null)
        {
            try { Disconnect(); } catch (Exception cleanupError) { throw new AggregateException("Binding setup and cleanup both failed.", addError, cleanupError); }
            ExceptionDispatchInfo.Capture(addError).Throw();
        }
        Refresh(source, generation);
    }

    public void Dispose() { VerifyThread(); Disconnect(); }

    private void OnPropertyChanged(TSource source, long generation, string? propertyName)
    {
        VerifyThread();
        if (!_active || generation != _generation || !ReferenceEquals(_source, source)) return;
        if (!string.IsNullOrEmpty(propertyName) && !StringComparer.Ordinal.Equals(propertyName, _propertyName)) return;
        Refresh(source, generation);
    }

    private void Refresh(TSource source, long generation)
    {
        if (!_active || generation != _generation || !ReferenceEquals(_source, source)) return;
        long attempt = ++_refreshAttempt;
        TValue value;
        try { value = _getValue!(source); }
        catch (Exception error)
        {
            try { Disconnect(); } catch (Exception cleanupError) { throw new AggregateException("Binding getter and cleanup both failed.", error, cleanupError); }
            ExceptionDispatchInfo.Capture(error).Throw(); throw;
        }
        if (!_active || generation != _generation || attempt != _refreshAttempt ||
            !ReferenceEquals(_source, source) || _target is not { IsDisposed: false } target) return;
        VerifyThread();
        try { _setValue!(target, value); }
        catch (Exception error)
        {
            try { Disconnect(); } catch (Exception cleanupError) { throw new AggregateException("Binding setter and cleanup both failed.", error, cleanupError); }
            ExceptionDispatchInfo.Capture(error).Throw();
        }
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
        _target = null; _source = null; _handler = null; _getValue = null; _setValue = null; _targetDisposalRegistration = null;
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
}
