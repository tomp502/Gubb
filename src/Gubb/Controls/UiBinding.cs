using System.ComponentModel;
using System.Collections.Specialized;
using System.Runtime.ExceptionServices;

namespace Gubb.Controls;

/// <summary>Creates explicit two-way bindings between ordinary controls and notifying C# models.</summary>
public static class UiBinding
{
    /// <summary>Projects collection structure into ListBox rows. Item property changes are not observed.</summary>
    public static IDisposable BindItems<TItem>(ListBox target, IReadOnlyList<TItem> source,
        Func<TItem, ListItem> createItem)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(createItem);
        target.VerifyOwnerThread();
        if (source is not INotifyCollectionChanged notifications)
            throw new ArgumentException("The source must implement INotifyCollectionChanged.", nameof(source));
        var binding = new ListBoxCollectionBinding<TItem>(target, source, notifications, createItem);
        return Start(binding, binding.Connect);
    }

    /// <summary>Binds <see cref="TextBox.Text"/> to a notifying string property.</summary>
    public static IDisposable BindText<TSource>(TextBox target, TSource source, string propertyName,
        Func<TSource, string> getValue, Action<TSource, string> setValue)
        where TSource : class, INotifyPropertyChanged
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrEmpty(propertyName);
        ArgumentNullException.ThrowIfNull(getValue);
        ArgumentNullException.ThrowIfNull(setValue);
        target.VerifyOwnerThread();
        var binding = new TextBinding<TSource>(target, source, propertyName, getValue, setValue);
        return Start(binding, binding.Connect);
    }

    /// <summary>Binds <see cref="CheckBox.IsChecked"/> to a notifying Boolean property.</summary>
    public static IDisposable BindChecked<TSource>(CheckBox target, TSource source, string propertyName,
        Func<TSource, bool> getValue, Action<TSource, bool> setValue)
        where TSource : class, INotifyPropertyChanged
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrEmpty(propertyName);
        ArgumentNullException.ThrowIfNull(getValue);
        ArgumentNullException.ThrowIfNull(setValue);
        target.VerifyOwnerThread();
        var binding = new CheckBoxBinding<TSource>(target, source, propertyName, getValue, setValue);
        return Start(binding, binding.Connect);
    }

    /// <summary>Binds one typed UI element property to a notifying model property in both directions.</summary>
    public static IDisposable BindTwoWay<TTarget, TValue, TSource>(TTarget target,
        UiBindingProperty<TTarget, TValue> targetProperty, TSource source, string propertyName,
        Func<TSource, TValue> getValue, Action<TSource, TValue> setValue)
        where TTarget : Gubb.Ui.UiElement where TSource : class, INotifyPropertyChanged
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(targetProperty);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrEmpty(propertyName);
        ArgumentNullException.ThrowIfNull(getValue);
        ArgumentNullException.ThrowIfNull(setValue);
        target.VerifyOwnerThread();
        var binding = new DescriptorBinding<TSource, TValue, TTarget>(target, targetProperty, source, propertyName, getValue, setValue);
        return Start(binding, binding.Connect);
    }
    /// <summary>Binds a notifying model property to a typed UI element property.</summary>
    public static IDisposable BindOneWay<TTarget, TValue, TSource>(TTarget target, TSource source,
        string propertyName, Func<TSource, TValue> getValue, Action<TTarget, TValue> setValue)
        where TTarget : Gubb.Ui.UiElement where TSource : class, INotifyPropertyChanged
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrEmpty(propertyName);
        ArgumentNullException.ThrowIfNull(getValue);
        ArgumentNullException.ThrowIfNull(setValue);
        target.VerifyOwnerThread();
        return new OneWayElementBinding<TTarget, TValue, TSource>(target, source, propertyName, getValue, setValue);
    }
    private static IDisposable Start(IDisposable binding, Action connect)
    {
        try
        {
            connect();
            return binding;
        }
        catch (Exception setupError)
        {
            try { binding.Dispose(); }
            catch (Exception cleanupError)
            {
                throw new AggregateException("Binding setup and cleanup both failed.", setupError, cleanupError);
            }
            ExceptionDispatchInfo.Capture(setupError).Throw();
            throw;
        }
    }

    private enum Direction { None, ModelToTarget, TargetToModel }

    private abstract class TwoWayBinding<TSource, TValue, TTarget> : IDisposable
        where TSource : class, INotifyPropertyChanged
        where TTarget : Gubb.Ui.UiElement
    {
        private readonly int _threadId = Environment.CurrentManagedThreadId;
        private readonly string _propertyName;
        private Func<TSource, TValue>? _getValue;
        private Action<TSource, TValue>? _setValue;
        private TSource? _source;
        private TTarget? _target;
        private PropertyChangedEventHandler? _sourceChanged;
        private IDisposable? _targetDisposalRegistration;
        private Direction _pendingDirection;
        private long _lastTargetRevision;
        private long _targetWriteRevision;
        private bool _active = true;
        private bool _initializingTargetSubscription, _reserved;
        private bool _targetSubscriptionAttempted;
        private bool _sourceSubscriptionAttempted;
        private bool _sourceSubscriptionInProgress;
        private bool _deferredSourceUnsubscribe;
        private bool _transferring;
        private bool _writingModel;
        private bool _writingTarget;

        protected TwoWayBinding(TTarget target, TSource source, string propertyName,
            Func<TSource, TValue> getValue, Action<TSource, TValue> setValue)
        {
            _target = target;
            _source = source;
            _propertyName = propertyName;
            _getValue = getValue;
            _setValue = setValue;
        }

        internal void Connect()
        {
            TTarget target = _target!;
            ReserveTarget(target, this);
            _reserved = true;
            _targetDisposalRegistration = target.RegisterBeforeDispose(Disconnect);
            _lastTargetRevision = TargetRevision(target);
            if (!_active || !ReferenceEquals(_target, target)) throw new ObjectDisposedException(target.GetType().Name);

            _initializingTargetSubscription = true;
            _targetSubscriptionAttempted = true;
            SubscribeTarget(target);
            if (!_active)
            {
                UnsubscribeTarget(target);
                throw new ObjectDisposedException(target.GetType().Name);
            }
            _lastTargetRevision = TargetRevision(target);
            if (!_active || !ReferenceEquals(_target, target))
            {
                UnsubscribeTarget(target);
                throw new ObjectDisposedException(target.GetType().Name);
            }
            _initializingTargetSubscription = false;
            _sourceChanged = OnSourceChanged;
            _sourceSubscriptionAttempted = true;
            TSource source = _source!;
            PropertyChangedEventHandler sourceChanged = _sourceChanged;
            Exception? addError = null;
            Exception? deferredRemovalError = null;
            _sourceSubscriptionInProgress = true;
            try { source.PropertyChanged += sourceChanged; }
            catch (Exception error) { addError = error; }
            finally
            {
                _sourceSubscriptionInProgress = false;
                if (_deferredSourceUnsubscribe)
                {
                    _deferredSourceUnsubscribe = false;
                    _sourceSubscriptionAttempted = false;
                    try { source.PropertyChanged -= sourceChanged; }
                    catch (Exception error) { deferredRemovalError = error; }
                }
            }
            if (addError is not null && deferredRemovalError is not null)
                throw new AggregateException("Binding subscription and cleanup both failed.", addError, deferredRemovalError);
            if (deferredRemovalError is not null) ExceptionDispatchInfo.Capture(deferredRemovalError).Throw();
            if (addError is not null) ExceptionDispatchInfo.Capture(addError).Throw();
            if (!_active) throw new ObjectDisposedException(target.GetType().Name);

            Drain(Direction.ModelToTarget);
            if (!_active) throw new ObjectDisposedException(target.GetType().Name);
        }

        protected abstract void ReserveTarget(TTarget target, object binding);
        protected abstract void ReleaseTarget(TTarget target, object binding);
        protected abstract void SubscribeTarget(TTarget target);
        protected abstract void UnsubscribeTarget(TTarget target);
        protected abstract TValue ReadTarget(TTarget target);
        protected abstract void WriteTarget(TTarget target, TValue value);
        protected abstract long TargetRevision(TTarget target);
        protected abstract bool ValuesEqual(TValue left, TValue right);

        protected void OnTargetChanged(object? sender)
        {
            if (!_active || _initializingTargetSubscription) return;
            VerifyThread();
            if (_target is not { } target || !ReferenceEquals(sender, target)) return;
            long revision;
            try { revision = TargetRevision(target); }
            catch (Exception error)
            {
                if (_active)
                {
                    try { Disconnect(); }
                    catch (Exception cleanupError)
                    {
                        throw new AggregateException("Binding update and cleanup both failed.", error, cleanupError);
                    }
                }
                ExceptionDispatchInfo.Capture(error).Throw();
                throw;
            }
            if (!_active || !ReferenceEquals(_target, target) || revision == _lastTargetRevision) return;
            _lastTargetRevision = revision;
            if (_writingTarget && revision == _targetWriteRevision) return;
            Request(Direction.TargetToModel);
        }

        public void Dispose()
        {
            VerifyThread();
            Disconnect();
        }

        private void OnSourceChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (!_active) return;
            VerifyThread();
            if (!_active || _source is null) return;
            string? changedName = args.PropertyName;
            if (!string.IsNullOrEmpty(changedName) && !StringComparer.Ordinal.Equals(changedName, _propertyName)) return;
            if (_writingModel) return;
            Request(Direction.ModelToTarget);
        }

        private void Request(Direction direction)
        {
            if (!_active) return;
            if (_sourceSubscriptionInProgress) return;
            if (_transferring)
            {
                _pendingDirection = direction;
                return;
            }
            Drain(direction);
        }

        private void Drain(Direction direction)
        {
            if (!_active) return;
            if (_transferring)
            {
                _pendingDirection = direction;
                return;
            }

            _transferring = true;
            try
            {
                for (int pass = 0; pass < 32; pass++)
                {
                    _pendingDirection = Direction.None;
                    if (!_active) return;
                    if (direction == Direction.ModelToTarget) TransferModelToTarget();
                    else TransferTargetToModel();
                    if (!_active || _pendingDirection == Direction.None) return;
                    direction = _pendingDirection;
                }
                throw new InvalidOperationException("The two-way binding did not settle within 32 reconciliation passes.");
            }
            catch (Exception error)
            {
                if (_active)
                {
                    try { Disconnect(); }
                    catch (Exception cleanupError)
                    {
                        throw new AggregateException("Binding update and cleanup both failed.", error, cleanupError);
                    }
                }
                ExceptionDispatchInfo.Capture(error).Throw();
                throw;
            }
            finally
            {
                _transferring = false;
                _pendingDirection = Direction.None;
            }
        }

        private void TransferModelToTarget()
        {
            TSource source = _source!;
            TTarget target = _target!;
            TValue modelValue = _getValue!(source);
            if (!IsCurrent(source, target) || _pendingDirection != Direction.None) return;
            ApplyModelValue(target, modelValue);
        }

        private void TransferTargetToModel()
        {
            TSource source = _source!;
            TTarget target = _target!;
            TValue previousModelValue = _getValue!(source);
            if (!IsCurrent(source, target) || _pendingDirection != Direction.None) return;

            TValue targetValue = ReadTarget(target);
            if (!IsCurrent(source, target) || _pendingDirection != Direction.None) return;
            bool valuesMatch = ValuesEqual(previousModelValue, targetValue);
            if (!IsCurrent(source, target) || _pendingDirection != Direction.None || valuesMatch) return;

            _writingModel = true;
            try { _setValue!(source, targetValue); }
            finally { _writingModel = false; }
            if (!IsCurrent(source, target)) return;

            TValue storedModelValue = _getValue!(source);
            if (!IsCurrent(source, target) || _pendingDirection != Direction.None) return;
            ApplyModelValue(target, storedModelValue);
        }

        private void ApplyModelValue(TTarget target, TValue value)
        {
            TSource source = _source!;
            TValue currentValue = ReadTarget(target);
            if (!IsCurrent(source, target) || _pendingDirection != Direction.None) return;
            bool valuesMatch = ValuesEqual(currentValue, value);
            if (!IsCurrent(source, target) || _pendingDirection != Direction.None || valuesMatch) return;

            long targetRevision = TargetRevision(target);
            if (!IsCurrent(source, target) || _pendingDirection != Direction.None) return;
            _targetWriteRevision = unchecked(targetRevision + 1);
            _writingTarget = true;
            try { WriteTarget(target, value); }
            finally { _writingTarget = false; }
            if (!IsCurrent(source, target)) return;
        }

        private bool IsCurrent(TSource source, TTarget target) => _active &&
            ReferenceEquals(_source, source) && ReferenceEquals(_target, target) && !target.IsDisposed;

        private void VerifyThread()
        {
            if (Environment.CurrentManagedThreadId != _threadId)
                throw new InvalidOperationException("A two-way binding can only be accessed from its creating UI thread.");
        }

        private void Disconnect()
        {
            if (!_active) return;
            _active = false;
            _pendingDirection = Direction.None;

            TTarget? target = _target;
            TSource? source = _source;
            PropertyChangedEventHandler? sourceChanged = _sourceChanged;
            IDisposable? disposalRegistration = _targetDisposalRegistration;
            bool releaseReservation = _reserved;
            bool unsubscribeTarget = _targetSubscriptionAttempted;
            bool unsubscribeSource = _sourceSubscriptionAttempted;
            bool deferSourceUnsubscribe = unsubscribeSource && _sourceSubscriptionInProgress;
            if (deferSourceUnsubscribe) _deferredSourceUnsubscribe = true;
            _target = null;
            _source = null;
            _getValue = null;
            _setValue = null;
            _sourceChanged = null;
            _targetDisposalRegistration = null;
            _reserved = false;
            _targetSubscriptionAttempted = false;
            _sourceSubscriptionAttempted = false;

            List<Exception>? errors = null;
            Attempt(() => disposalRegistration?.Dispose());
            if (target is not null && unsubscribeTarget) Attempt(() => UnsubscribeTarget(target));
            if (source is not null && sourceChanged is not null && unsubscribeSource && !deferSourceUnsubscribe)
                Attempt(() => source.PropertyChanged -= sourceChanged);
            if (target is not null && releaseReservation) Attempt(() => ReleaseTarget(target, this));

            if (errors is { Count: 1 }) ExceptionDispatchInfo.Capture(errors[0]).Throw();
            if (errors is { Count: > 1 }) throw new AggregateException("Binding retirement failed.", errors);

            void Attempt(Action action)
            {
                try { action(); }
                catch (Exception error) { (errors ??= []).Add(error); }
            }
        }
    }

    private sealed class DescriptorBinding<TSource, TValue, TTarget> : TwoWayBinding<TSource, TValue, TTarget>
        where TSource : class, INotifyPropertyChanged where TTarget : Gubb.Ui.UiElement
    {
        private readonly UiBindingProperty<TTarget, TValue> _property;
        private IDisposable? _subscription;

        internal DescriptorBinding(TTarget target, UiBindingProperty<TTarget, TValue> property, TSource source,
            string propertyName, Func<TSource, TValue> getValue, Action<TSource, TValue> setValue)
            : base(target, source, propertyName, getValue, setValue) => _property = property;

        protected override void ReserveTarget(TTarget target, object binding) => BindingReservations.Reserve(target, _property.TargetPropertyName, binding);
        protected override void ReleaseTarget(TTarget target, object binding) => BindingReservations.Release(target, _property.TargetPropertyName, binding);
        protected override void SubscribeTarget(TTarget target) => _subscription = _property.Subscribe(target, () => OnTargetChanged(target)) ??
                throw new InvalidOperationException("A binding property subscription must return a disposal token.");
        protected override void UnsubscribeTarget(TTarget target)
        {
            IDisposable? subscription = _subscription;
            _subscription = null;
            subscription?.Dispose();
        }
        protected override TValue ReadTarget(TTarget target) => _property.Read(target);
        protected override void WriteTarget(TTarget target, TValue value) => _property.Write(target, value);
        protected override long TargetRevision(TTarget target) => _property.Revision(target);
        protected override bool ValuesEqual(TValue left, TValue right) => EqualityComparer<TValue>.Default.Equals(left, right);
    }
    private sealed class TextBinding<TSource> : TwoWayBinding<TSource, string, TextBox>
        where TSource : class, INotifyPropertyChanged
    {
        private EventHandler? _textChanged;

        internal TextBinding(TextBox target, TSource source, string propertyName,
            Func<TSource, string> getValue, Action<TSource, string> setValue)
            : base(target, source, propertyName, getValue, setValue) { }

        protected override void ReserveTarget(TextBox target, object binding) => BindingReservations.Reserve(target, nameof(TextBox.Text), binding);
        protected override void ReleaseTarget(TextBox target, object binding) => BindingReservations.Release(target, nameof(TextBox.Text), binding);
        protected override void SubscribeTarget(TextBox target)
        {
            _textChanged = (sender, _) => OnTargetChanged(sender);
            target.TextChanged += _textChanged;
        }
        protected override void UnsubscribeTarget(TextBox target)
        {
            EventHandler? handler = _textChanged;
            _textChanged = null;
            if (handler is not null) target.TextChanged -= handler;
        }
        protected override string ReadTarget(TextBox target) => target.Text;
        protected override void WriteTarget(TextBox target, string value) => target.Text = value;
        protected override long TargetRevision(TextBox target) => target.TextRevision;
        protected override bool ValuesEqual(string left, string right) => StringComparer.Ordinal.Equals(left, right);
    }

    private sealed class CheckBoxBinding<TSource> : TwoWayBinding<TSource, bool, CheckBox>
        where TSource : class, INotifyPropertyChanged
    {
        private EventHandler<CheckBoxCheckedChangedEventArgs>? _checkedChanged;

        internal CheckBoxBinding(CheckBox target, TSource source, string propertyName,
            Func<TSource, bool> getValue, Action<TSource, bool> setValue)
            : base(target, source, propertyName, getValue, setValue) { }

        protected override void ReserveTarget(CheckBox target, object binding) => BindingReservations.Reserve(target, nameof(CheckBox.IsChecked), binding);
        protected override void ReleaseTarget(CheckBox target, object binding) => BindingReservations.Release(target, nameof(CheckBox.IsChecked), binding);
        protected override void SubscribeTarget(CheckBox target)
        {
            _checkedChanged = (sender, _) => OnTargetChanged(sender);
            target.CheckedChanged += _checkedChanged;
        }
        protected override void UnsubscribeTarget(CheckBox target)
        {
            EventHandler<CheckBoxCheckedChangedEventArgs>? handler = _checkedChanged;
            _checkedChanged = null;
            if (handler is not null) target.CheckedChanged -= handler;
        }
        protected override bool ReadTarget(CheckBox target) => target.IsChecked;
        protected override void WriteTarget(CheckBox target, bool value) => target.IsChecked = value;
        protected override long TargetRevision(CheckBox target) => target.CheckedRevision;
        protected override bool ValuesEqual(bool left, bool right) => left == right;
    }

    private sealed class ListBoxCollectionBinding<TItem> : IDisposable
    {
        private sealed record Entry(TItem Value, ListItem Item);
        private readonly int _threadId = Environment.CurrentManagedThreadId;
        private IReadOnlyList<TItem>? _source;
        private INotifyCollectionChanged? _notifications;
        private Func<TItem, ListItem>? _createItem;
        private ListBox? _target;
        private NotifyCollectionChangedEventHandler? _changed;
        private IDisposable? _targetDisposal;
        private List<Entry> _entries = [];
        private bool _active = true, _reserved, _transferring, _pending;
        private bool _subscriptionAttempted, _subscriptionInProgress, _deferredUnsubscribe;

        internal ListBoxCollectionBinding(ListBox target, IReadOnlyList<TItem> source,
            INotifyCollectionChanged notifications, Func<TItem, ListItem> createItem)
        { _target = target; _source = source; _notifications = notifications; _createItem = createItem; }

        internal void Connect()
        {
            ListBox target = _target!;
            INotifyCollectionChanged notifications = _notifications!;
            target.ReserveCollectionBinding(this); _reserved = true;
            _targetDisposal = target.RegisterBeforeDispose(Disconnect);
            _changed = OnCollectionChanged;
            NotifyCollectionChangedEventHandler changed = _changed;
            Exception? addError = null;
            Exception? deferredRemovalError = null;
            _subscriptionAttempted = true;
            _subscriptionInProgress = true;
            try { notifications.CollectionChanged += changed; }
            catch (Exception error) { addError = error; }
            finally
            {
                _subscriptionInProgress = false;
                if (_deferredUnsubscribe)
                {
                    _deferredUnsubscribe = false;
                    _subscriptionAttempted = false;
                    try { notifications.CollectionChanged -= changed; }
                    catch (Exception error) { deferredRemovalError = error; }
                }
            }
            if (addError is not null && deferredRemovalError is not null)
                throw new AggregateException("Collection subscription and cleanup both failed.", addError, deferredRemovalError);
            if (deferredRemovalError is not null) ExceptionDispatchInfo.Capture(deferredRemovalError).Throw();
            if (addError is not null) ExceptionDispatchInfo.Capture(addError).Throw();
            if (!_active) throw new ObjectDisposedException(target.GetType().Name);
            _transferring = true;
            try
            {
                for (int pass = 0; pass < 32; pass++)
                {
                    _pending = false;
                    ReconcileSnapshot();
                    if (!_active) throw new ObjectDisposedException(target.GetType().Name);
                    if (!_pending) return;
                }
                throw new InvalidOperationException("The collection binding did not settle within 32 initial reconciliation passes.");
            }
            finally { _transferring = false; _pending = false; }
        }

        private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs args)
        {
            if (!_active) return;
            VerifyThread();
            if (_subscriptionInProgress) { _pending = true; return; }
            if (!ReferenceEquals(sender, _notifications)) return;
            if (_transferring) { _pending = true; return; }
            _transferring = true;
            try
            {
                NotifyCollectionChangedEventArgs? next = args;
                for (int pass = 0; pass < 32; pass++)
                {
                    _pending = false;
                    if (next is null || !TryApplyNotification(next)) ReconcileSnapshot();
                    if (!_active || !_pending) return;
                    next = null;
                }
                throw new InvalidOperationException("The collection binding did not settle within 32 reconciliation passes.");
            }
            catch (Exception error)
            {
                if (_active)
                {
                    try { Disconnect(); }
                    catch (Exception cleanupError) { throw new AggregateException("Collection update and cleanup both failed.", error, cleanupError); }
                }
                ExceptionDispatchInfo.Capture(error).Throw();
                throw;
            }
            finally { _transferring = false; _pending = false; }
        }

        private bool TryApplyNotification(NotifyCollectionChangedEventArgs args)
        {
            IReadOnlyList<TItem>? source = _source;
            ListBox? target = _target;
            if (source is null || target is null || !target.IsCollectionBindingCurrent(this)) return false;
            int count = source.Count;
            if (!IsCurrent(target)) return false;
            List<Entry> next = [.. _entries];
            switch (args.Action)
            {
                case NotifyCollectionChangedAction.Add when args.NewItems is not null && PayloadMatches(args.NewItems) && ValidInsert(args.NewStartingIndex, args.NewItems.Count, next.Count, count):
                    next.InsertRange(args.NewStartingIndex, CreateEntries(args.NewItems)); break;
                case NotifyCollectionChangedAction.Remove when args.OldItems is not null && ValidRange(args.OldStartingIndex, args.OldItems.Count, next.Count) && count == next.Count - args.OldItems.Count:
                    next.RemoveRange(args.OldStartingIndex, args.OldItems.Count); break;
                case NotifyCollectionChangedAction.Replace when args.NewItems is not null && PayloadMatches(args.NewItems) && args.OldItems is not null && args.NewStartingIndex == args.OldStartingIndex && ValidRange(args.OldStartingIndex, args.OldItems.Count, next.Count) && count == next.Count - args.OldItems.Count + args.NewItems.Count:
                    next.RemoveRange(args.OldStartingIndex, args.OldItems.Count); next.InsertRange(args.NewStartingIndex, CreateEntries(args.NewItems)); break;
                case NotifyCollectionChangedAction.Move when args.OldItems is not null && args.NewItems is not null && PayloadMatches(args.NewItems) && args.OldItems.Count == args.NewItems.Count && ValidRange(args.OldStartingIndex, args.OldItems.Count, next.Count) && ValidInsert(args.NewStartingIndex, args.NewItems.Count, next.Count - args.OldItems.Count, count):
                    List<Entry> moved = next.GetRange(args.OldStartingIndex, args.OldItems.Count); next.RemoveRange(args.OldStartingIndex, args.OldItems.Count); next.InsertRange(args.NewStartingIndex, moved); break;
                default: return false;
            }
            if (count != next.Count || !SnapshotMatches(next)) return false;
            if (!IsCurrent(target)) return false;
            Apply(next);
            return true;
        }

        private bool PayloadMatches(System.Collections.IList values)
        {
            foreach (object? value in values)
                if (value is null ? default(TItem) is not null : value is not TItem) return false;
            return true;
        }

        private List<Entry> CreateEntries(System.Collections.IList values)
        {
            List<Entry> created = new(values.Count);
            foreach (object? value in values)
            {
                if (!_active || _createItem is null) break;
                TItem item;
                if (value is null)
                {
                    if (default(TItem) is not null) throw new InvalidOperationException("The collection notification contains an item of the wrong type.");
                    item = default!;
                }
                else if (value is TItem typed) item = typed;
                else throw new InvalidOperationException("The collection notification contains an item of the wrong type.");
                Func<TItem, ListItem> createItem = _createItem;
                ListItem? listItem = createItem(item);
                if (!_active) break;
                if (listItem is null) throw new InvalidOperationException("The collection item factory returned null.");
                created.Add(new(item, listItem));
            }
            return created;
        }

        private void ReconcileSnapshot()
        {
            IReadOnlyList<TItem>? source = _source;
            ListBox? target = _target;
            if (source is null || target is null || !IsCurrent(target)) return;
            List<TItem> values = new(source.Count);
            for (int i = 0; i < source.Count; i++)
            {
                if (!IsCurrent(target)) return;
                values.Add(source[i]);
            }
            var queues = new Dictionary<ItemIdentity, Queue<Entry>>();
            foreach (Entry entry in _entries)
            {
                ItemIdentity key = new(entry.Value);
                if (!queues.TryGetValue(key, out Queue<Entry>? queue)) queues.Add(key, queue = new());
                queue.Enqueue(entry);
            }
            List<Entry> next = new(values.Count);
            foreach (TItem value in values)
            {
                if (!IsCurrent(target) || _createItem is null) return;
                if (queues.TryGetValue(new ItemIdentity(value), out Queue<Entry>? queue) && queue.Count != 0) next.Add(queue.Dequeue());
                else
                {
                    Func<TItem, ListItem> createItem = _createItem;
                    ListItem? item = createItem(value);
                    if (!IsCurrent(target)) return;
                    if (item is null) throw new InvalidOperationException("The collection item factory returned null.");
                    next.Add(new(value, item));
                }
            }
            if (!IsCurrent(target)) return;
            if (!SnapshotMatches(next)) { _pending = true; return; }
            Apply(next);
        }

        private void Apply(List<Entry> next)
        {
            ListBox? target = _target;
            if (target is null || !IsCurrent(target)) return;
            target.ApplyBoundItems(this, next.Select(entry => entry.Item).ToArray());
            if (!IsCurrent(target)) return;
            _entries = next;
        }

        private bool IsCurrent(ListBox target) => _active && ReferenceEquals(_target, target) && target.IsCollectionBindingCurrent(this);

        private bool SnapshotMatches(IReadOnlyList<Entry> entries)
        {
            IReadOnlyList<TItem>? source = _source;
            if (source is null || source.Count != entries.Count) return false;
            for (int i = 0; i < entries.Count; i++)
                if (!ItemIdentity.Same(entries[i].Value, source[i])) return false;
            return true;
        }

        private static bool ValidRange(int index, int length, int count) => index >= 0 && length >= 0 && index <= count - length;
        private static bool ValidInsert(int index, int length, int currentCount, int finalCount) => index >= 0 && length >= 0 && index <= currentCount && currentCount + length == finalCount;

        public void Dispose() { VerifyThread(); Disconnect(); }

        private void Disconnect()
        {
            if (!_active) return;
            _active = false;
            ListBox? target = _target;
            INotifyCollectionChanged? notifications = _notifications;
            NotifyCollectionChangedEventHandler? changed = _changed;
            IDisposable? disposal = _targetDisposal;
            bool release = _reserved;
            bool deferUnsubscribe = _subscriptionAttempted && _subscriptionInProgress;
            if (deferUnsubscribe) _deferredUnsubscribe = true;
            bool unsubscribe = _subscriptionAttempted && !deferUnsubscribe;
            _target = null; _notifications = null; _changed = null; _targetDisposal = null; _createItem = null;
            _reserved = false; _subscriptionAttempted = false; _source = null; _entries.Clear();
            List<Exception>? errors = null;
            try { disposal?.Dispose(); } catch (Exception error) { (errors ??= []).Add(error); }
            if (unsubscribe && notifications is not null && changed is not null)
                try { notifications.CollectionChanged -= changed; } catch (Exception error) { (errors ??= []).Add(error); }
            if (target is not null && release)
                try { target.ReleaseCollectionBinding(this); } catch (Exception error) { (errors ??= []).Add(error); }
            if (errors is { Count: 1 }) ExceptionDispatchInfo.Capture(errors[0]).Throw();
            if (errors is { Count: > 1 }) throw new AggregateException("Collection binding retirement failed.", errors);
        }

        private void VerifyThread()
        {
            if (Environment.CurrentManagedThreadId != _threadId)
                throw new InvalidOperationException("A collection binding can only be accessed from its creating UI thread.");
        }

        private readonly struct ItemIdentity(TItem value) : IEquatable<ItemIdentity>
        {
            private readonly TItem _value = value;
            public bool Equals(ItemIdentity other) => Same(_value, other._value);
            public override bool Equals(object? obj) => obj is ItemIdentity other && Equals(other);
            public override int GetHashCode() => _value is null ? 0 : typeof(TItem).IsValueType ? EqualityComparer<TItem>.Default.GetHashCode(_value) : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(_value);
            internal static bool Same(TItem left, TItem right) => left is null || right is null
                ? left is null && right is null
                : typeof(TItem).IsValueType ? EqualityComparer<TItem>.Default.Equals(left, right) : ReferenceEquals(left, right);
        }
    }
}
