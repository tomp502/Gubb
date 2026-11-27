using System.ComponentModel;
using System.Runtime.ExceptionServices;
using Gubb.Controls;

namespace Gubb.Playground;

// Playground-only copy of the live label transfer behaviour. The owning sample disconnects it before disposing its label.
internal sealed class SampleLabelBinding<TSource> : IDisposable where TSource : class, INotifyPropertyChanged
{
    private readonly int _threadId = Environment.CurrentManagedThreadId;
    private readonly string _propertyName;
    private Func<TSource, string>? _getValue;
    private Action<Label, string>? _setValue;
    private Label? _target;
    private TSource? _source;
    private PropertyChangedEventHandler? _handler;
    private long _generation;
    private long _refreshAttempt;
    private bool _active = true;

    internal SampleLabelBinding(Label target, TSource source, string propertyName,
        Func<TSource, string> getValue, Action<Label, string> setValue)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrEmpty(propertyName);
        ArgumentNullException.ThrowIfNull(getValue);
        ArgumentNullException.ThrowIfNull(setValue);
        _target = target;
        _propertyName = propertyName;
        _getValue = getValue;
        _setValue = setValue;
        try { ReplaceSource(source); }
        catch (Exception error)
        {
            try { Dispose(); }
            catch (Exception cleanupError) { throw new AggregateException("Binding setup and cleanup both failed.", error, cleanupError); }
            ExceptionDispatchInfo.Capture(error).Throw();
            throw;
        }
    }

    internal void ReplaceSource(TSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        VerifyThread();
        if (!_active) throw new ObjectDisposedException(nameof(SampleLabelBinding<TSource>));
        var oldSource = _source;
        var oldHandler = _handler;
        _generation++;
        _source = null;
        _handler = null;
        Exception? detachError = null;
        if (oldSource is not null && oldHandler is not null)
        {
            try { oldSource.PropertyChanged -= oldHandler; }
            catch (Exception error) { detachError = error; }
        }
        if (detachError is not null)
        {
            try { Disconnect(); }
            catch (Exception cleanupError) { throw new AggregateException("Binding source replacement and cleanup both failed.", detachError, cleanupError); }
            ExceptionDispatchInfo.Capture(detachError).Throw();
        }
        long generation = _generation;
        PropertyChangedEventHandler handler = (_, args) => OnPropertyChanged(source, generation, args.PropertyName);
        _source = source;
        _handler = handler;
        try { source.PropertyChanged += handler; Refresh(source, generation); }
        catch (Exception error)
        {
            try { Disconnect(); }
            catch (Exception cleanupError) { throw new AggregateException("Binding update and cleanup both failed.", error, cleanupError); }
            ExceptionDispatchInfo.Capture(error).Throw();
            throw;
        }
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
        var getter = _getValue ?? throw new ObjectDisposedException(nameof(SampleLabelBinding<TSource>));
        long attempt = ++_refreshAttempt;
        string value;
        try { value = getter(source); }
        catch (Exception error)
        {
            try { Disconnect(); }
            catch (Exception cleanupError) { throw new AggregateException("Binding getter and cleanup both failed.", error, cleanupError); }
            ExceptionDispatchInfo.Capture(error).Throw();
            throw;
        }
        if (!_active || generation != _generation || attempt != _refreshAttempt ||
            !ReferenceEquals(_source, source) || _target is not { IsDisposed: false } target) return;
        VerifyThread();
        var setter = _setValue ?? throw new ObjectDisposedException(nameof(SampleLabelBinding<TSource>));
        try { setter(target, value); }
        catch (Exception error)
        {
            try { Disconnect(); }
            catch (Exception cleanupError) { throw new AggregateException("Binding setter and cleanup both failed.", error, cleanupError); }
            ExceptionDispatchInfo.Capture(error).Throw();
        }
    }

    private void Disconnect()
    {
        if (!_active) return;
        _active = false;
        _generation++;
        var source = _source;
        var handler = _handler;
        _source = null;
        _handler = null;
        _target = null;
        _getValue = null;
        _setValue = null;
        Exception? error = null;
        try
        {
            if (source is not null && handler is not null) source.PropertyChanged -= handler;
        }
        catch (Exception failure) { error = failure; }
        if (error is not null) ExceptionDispatchInfo.Capture(error).Throw();
    }

    private void VerifyThread()
    {
        if (Environment.CurrentManagedThreadId != _threadId)
            throw new InvalidOperationException("The label binding can only be accessed from its creating UI thread.");
    }
}
