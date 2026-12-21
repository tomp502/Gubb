using System.ComponentModel;
using Gubb.Compilation;
using Gubb.Ui;

namespace Gubb.Controls;

public static partial class UiBinding
{
    /// <summary>Binds a view model's nullable selected item to the current selection in a compiled ListBox binding.</summary>
    /// <remarks>The current selected row is preserved when it already represents the requested model reference. Otherwise the first matching occurrence is selected. A non-null model item that is absent from the current collection throws instead of being queued. Removing the selected row clears the model property even when another row represents the same model. Disposing either binding disconnects selection synchronisation.</remarks>
    /// <param name="items">The live compiled ListBox binding that owns the rows and maps each row to its model.</param>
    /// <param name="source">The notifying view model.</param>
    /// <param name="propertyName">The selected-item property name used for notifications.</param>
    /// <param name="getValue">Reads the selected model reference.</param>
    /// <param name="setValue">Writes the selected model reference or null.</param>
    /// <returns>A token that synchronises model and ListBox selection until disposed.</returns>
    /// <exception cref="ArgumentNullException">A required argument is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="propertyName"/> is null or empty.</exception>
    /// <exception cref="InvalidOperationException">The selected non-null model item is absent from the current ListBox binding, or the binding is used from the wrong thread.</exception>
    public static IDisposable BindSelectedItem<TSource, TItem>(ListBoxBinding<TItem> items,
        TSource source, string propertyName, Func<TSource, TItem?> getValue, Action<TSource, TItem?> setValue)
        where TSource : class, INotifyPropertyChanged
        where TItem : class
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrEmpty(propertyName);
        ArgumentNullException.ThrowIfNull(getValue);
        ArgumentNullException.ThrowIfNull(setValue);
        items.VerifyUsable();
        ListBox target = items.Target;
        target.VerifyOwnerThread();
        var property = new UiBindingProperty<ListBox, TItem?>("SelectedItem",
            list => list.SelectedItem is { } selected && items.TryGetValue(selected, out TItem? value) ? value : null,
            (list, value) =>
            {
                if (list.SelectedItem is { } selected && items.TryGetValue(selected, out TItem? current) &&
                    ReferenceEquals(current, value)) return;
                ListItem? row = value is null ? null : items.FindItem(value);
                if (value is not null && row is null)
                    throw new InvalidOperationException("The selected model item is not present in the current ListBox binding.");
                list.SelectedItem = row;
            },
            list => list.Revision,
            (list, changed) => SubscribeSelection(list, changed));
        var binding = new DescriptorBinding<TSource, TItem?, ListBox>(target, property, source, propertyName,
            getValue, setValue, valuesEqual: static (left, right) => ReferenceEquals(left, right));
        IDisposable connected = Start(binding, binding.Connect);
        return new ListBoxSelectionBindingAttachment<TItem>(items, connected).ConnectToItems();
    }

    /// <summary>Binds one nullable model property to a single instance of a compiled UI template in a host element.</summary>
    /// <remarks>The existing instance is updated in place while the model reference stays the same. A different model replaces it and moves its item subscription; null removes the instance. Disposing the token removes the current instance and subscriptions. A notifying model item is observed when it implements <see cref="INotifyPropertyChanged"/>.</remarks>
    /// <param name="target">The element that hosts the current template instance.</param>
    /// <param name="template">The reusable compiled template.</param>
    /// <param name="source">The notifying view model that supplies the current item.</param>
    /// <param name="propertyName">The item property name used for notifications.</param>
    /// <param name="getValue">Reads the current item or null.</param>
    /// <param name="projectValues">Projects the item into the template's named fields.</param>
    /// <returns>A token that updates and owns the current template instance until disposed.</returns>
    /// <exception cref="ArgumentNullException">A required argument is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="propertyName"/> is null or empty, or projected fields do not match the template.</exception>
    public static IDisposable BindTemplate<TSource, TItem>(UiElement target,
        CompiledUiTemplate template, TSource source, string propertyName,
        Func<TSource, TItem?> getValue, Func<TItem, IReadOnlyDictionary<string, string>> projectValues)
        where TSource : class, INotifyPropertyChanged
        where TItem : class
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrEmpty(propertyName);
        ArgumentNullException.ThrowIfNull(getValue);
        ArgumentNullException.ThrowIfNull(projectValues);
        target.VerifyOwnerThread();
        var binding = new CurrentTemplateBinding<TSource, TItem>(target, template, source, propertyName, getValue, projectValues);
        return Start(binding, binding.Connect);
    }

    /// <summary>Binds a nullable item property to the compiled template resource authored on the host element.</summary>
    /// <remarks>The host's template is resolved once while its compiled form is loaded. This overload uses that template and the same update and cleanup behaviour as the explicit-template overload.</remarks>
    /// <param name="target">The element with an authored <c>item-template-resource</c> property.</param>
    /// <param name="source">The notifying view model.</param>
    /// <param name="propertyName">The item property name used for notifications.</param>
    /// <param name="getValue">Reads the current item or null.</param>
    /// <param name="projectValues">Projects the item into the template's named fields.</param>
    /// <returns>A token that updates and owns the current template instance until disposed.</returns>
    /// <exception cref="ArgumentNullException">A required argument is null.</exception>
    /// <exception cref="InvalidOperationException">The host has no resolved compiled template resource.</exception>
    public static IDisposable BindTemplate<TSource, TItem>(UiElement target, TSource source, string propertyName,
        Func<TSource, TItem?> getValue, Func<TItem, IReadOnlyDictionary<string, string>> projectValues)
        where TSource : class, INotifyPropertyChanged
        where TItem : class
    {
        ArgumentNullException.ThrowIfNull(target);
        target.VerifyOwnerThread();
        CompiledUiTemplate template = CompiledUiLoader.GetAuthoredTemplate(target);
        return BindTemplate(target, template, source, propertyName, getValue, projectValues);
    }

    private static IDisposable SubscribeSelection(ListBox target, Action changed)
    {
        EventHandler<ListBoxSelectionChangedEventArgs> handler = (_, _) => changed();
        target.SelectionChanged += handler;
        return new EventSubscription(() => target.SelectionChanged -= handler);
    }

    private sealed class EventSubscription(Action dispose) : IDisposable
    {
        private Action? _dispose = dispose;
        public void Dispose()
        {
            Action? dispose = _dispose;
            _dispose = null;
            dispose?.Invoke();
        }
    }

    private sealed class ListBoxSelectionBindingAttachment<TItem> : IDisposable where TItem : class
    {
        private readonly int _threadId = Environment.CurrentManagedThreadId;
        private ListBoxBinding<TItem>? _items;
        private IDisposable? _binding;

        internal ListBoxSelectionBindingAttachment(ListBoxBinding<TItem> items, IDisposable binding)
        {
            _items = items;
            _binding = binding;
        }

        internal ListBoxSelectionBindingAttachment<TItem> ConnectToItems()
        {
            _items!.Disconnected += Disconnect;
            return this;
        }

        internal void Disconnect() => Dispose();

        public void Dispose()
        {
            if (Environment.CurrentManagedThreadId != _threadId)
                throw new InvalidOperationException("The selection binding must be disposed on its creating thread.");
            ListBoxBinding<TItem>? currentItems = _items;
            _items = null;
            if (currentItems is not null) currentItems.Disconnected -= Disconnect;
            IDisposable? binding = _binding;
            _binding = null;
            binding?.Dispose();
        }
    }

    private sealed class CurrentTemplateBinding<TSource, TItem> : IDisposable
        where TSource : class, INotifyPropertyChanged
        where TItem : class
    {
        private readonly int _threadId = Environment.CurrentManagedThreadId;
        private UiElement? _target;
        private CompiledUiTemplate? _template;
        private TSource? _source;
        private string? _propertyName;
        private Func<TSource, TItem?>? _getValue;
        private Func<TItem, IReadOnlyDictionary<string, string>>? _projectValues;
        private TItem? _currentModel;
        private UiInstance? _currentInstance;
        private PropertyChangedEventHandler? _sourceChanged;
        private PropertyChangedEventHandler? _modelChanged;
        private IDisposable? _targetDisposal;
        private bool _active = true;
        private bool _refreshing;
        private bool _pendingRefresh;

        internal CurrentTemplateBinding(UiElement target, CompiledUiTemplate template, TSource source,
            string propertyName, Func<TSource, TItem?> getValue,
            Func<TItem, IReadOnlyDictionary<string, string>> projectValues)
        {
            _target = target;
            _template = template;
            _source = source;
            _propertyName = propertyName;
            _getValue = getValue;
            _projectValues = projectValues;
        }

        internal void Connect()
        {
            UiElement target = _target!;
            BindingReservations.Reserve(target, "CompiledTemplate", this);
            _targetDisposal = target.RegisterBeforeDisposeCallback(Disconnect);
            _sourceChanged = OnSourceChanged;
            _source!.PropertyChanged += _sourceChanged;
            Refresh();
        }

        private void OnSourceChanged(object? sender, PropertyChangedEventArgs args)
        {
            VerifyThread();
            if (!_active || args.PropertyName is not (null or "") &&
                !StringComparer.Ordinal.Equals(args.PropertyName, _propertyName)) return;
            Refresh();
        }

        private void OnModelChanged(object? sender, PropertyChangedEventArgs args)
        {
            VerifyThread();
            if (!_active) return;
            Refresh();
        }

        private void Refresh()
        {
            VerifyThread();
            if (!_active) return;
            if (_refreshing)
            {
                _pendingRefresh = true;
                return;
            }

            _refreshing = true;
            try
            {
                for (int pass = 0; pass < 32; pass++)
                {
                    _pendingRefresh = false;
                    RefreshCurrentValue();
                    if (!_pendingRefresh) return;
                }
                throw new InvalidOperationException("The template binding did not settle within 32 refresh passes.");
            }
            finally { _refreshing = false; }
        }

        private void RefreshCurrentValue()
        {
            if (!_active || _target is not { IsDisposed: false } target) return;
            TItem? next = _getValue!(_source!);
            if (ReferenceEquals(next, _currentModel) && _currentInstance is { IsDisposed: false } existingInstance)
            {
                _template!.ApplyValues(existingInstance, _projectValues!(next!));
                return;
            }

            DisconnectModel();
            RemoveCurrentInstance(target);
            if (next is null) return;

            _currentModel = next;
            _modelChanged = OnModelChanged;
            UiInstance? instance = null;
            try
            {
                if (next is INotifyPropertyChanged notifying)
                {
                    notifying.PropertyChanged += _modelChanged;
                }

                instance = _template!.Create(_projectValues!(next));
                if (!_active || _pendingRefresh || target.IsDisposed)
                {
                    instance.Dispose();
                    instance = null;
                    return;
                }
                target.AddChild(instance);
                _currentInstance = instance;
                instance = null;
            }
            catch (Exception operationError)
            {
                List<Exception>? cleanupErrors = null;
                if (instance is not null)
                {
                    try { instance.Dispose(); }
                    catch (Exception cleanupError) { (cleanupErrors ??= []).Add(cleanupError); }
                }
                try { DisconnectModel(); }
                catch (Exception cleanupError) { (cleanupErrors ??= []).Add(cleanupError); }
                if (cleanupErrors is not null)
                    throw new AggregateException("Template replacement and cleanup both failed.", [operationError, .. cleanupErrors]);
                throw;
            }
        }

        private void DisconnectModel()
        {
            TItem? model = _currentModel;
            PropertyChangedEventHandler? handler = _modelChanged;
            _modelChanged = null;
            _currentModel = null;
            if (model is INotifyPropertyChanged notifying && handler is not null)
                notifying.PropertyChanged -= handler;
        }

        private void RemoveCurrentInstance(UiElement target)
        {
            UiInstance? instance = _currentInstance;
            _currentInstance = null;
            if (instance is null) return;
            List<Exception>? errors = null;
            if (ReferenceEquals(instance.Parent, target))
            {
                try { target.RemoveChild(instance); }
                catch (Exception error) { (errors ??= []).Add(error); }
            }
            try { instance.Dispose(); }
            catch (Exception error) { (errors ??= []).Add(error); }
            if (errors is not null)
                throw new AggregateException("The current template instance could not be fully removed.", errors);
        }

        private void VerifyThread()
        {
            if (Environment.CurrentManagedThreadId != _threadId)
                throw new InvalidOperationException("The template binding must be used on its creating thread.");
        }

        public void Dispose()
        {
            VerifyThread();
            Disconnect();
        }

        private void Disconnect()
        {
            if (!_active) return;
            _active = false;
            List<Exception>? errors = null;
            if (_source is { } source && _sourceChanged is { } changed)
            {
                try { source.PropertyChanged -= changed; }
                catch (Exception error) { (errors ??= []).Add(error); }
            }
            _sourceChanged = null;
            try { DisconnectModel(); }
            catch (Exception error) { (errors ??= []).Add(error); }
            if (_target is { } target)
            {
                try { RemoveCurrentInstance(target); }
                catch (Exception error) { (errors ??= []).Add(error); }
                try { BindingReservations.Release(target, "CompiledTemplate", this); }
                catch (Exception error) { (errors ??= []).Add(error); }
            }
            try { _targetDisposal?.Dispose(); }
            catch (Exception error) { (errors ??= []).Add(error); }
            _targetDisposal = null;
            _target = null;
            _template = null;
            _source = null;
            _propertyName = null;
            _getValue = null;
            _projectValues = null;
            if (errors is not null)
                throw new AggregateException("Template binding cleanup failed.", errors);
        }
    }
}
