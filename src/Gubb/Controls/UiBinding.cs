using System.ComponentModel;
using System.Collections.Specialized;
using System.Runtime.ExceptionServices;
using Gubb.Compilation;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>Creates explicit bindings between controls and notifying C# models.</summary>
/// <remarks>Connection performs its initial model read and subscribes on the target's owner thread. A returned token removes the subscriptions when disposed. If setup fails, the binding attempts cleanup before throwing or invoking <c>onFault</c>. Later scalar or draft transfer failures do not disconnect an established binding automatically. The callback receives the original exception; it is rethrown when reporting and cleanup succeed, or aggregated with any cleanup or callback exception. For a fixed model, choose the ordinary <c>BindText</c>, <c>BindOneWay</c>, <c>BindTwoWay</c> or control-specific helper and pass its returned token to <c>UiForm.Own</c> for form cleanup. Retain an attachment when its source can change. Generated form helpers call the <c>*Owned</c> overloads to stop an old source from updating a replaced target; application code managing only form cleanup does not need to call those overloads.</remarks>
public static partial class UiBinding
{
    /// <summary>Binds a ListBox to the registered template declaration compiled into its host form.</summary>
    public static ListBoxBinding<TItem> BindTemplateItems<TItem>(ListBox target, IReadOnlyList<TItem> source,
        Func<TItem, IReadOnlyDictionary<string, string>> projectValues)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(projectValues);
        target.VerifyOwnerThread();
        if (target.AuthoredTemplateBinding is not { } declaration)
            throw new InvalidOperationException($"ListBox '{target.Id}' has no authored item template declaration.");
        return BindTemplateItems(target, source, declaration.Template, declaration.PrimaryField, projectValues);
    }

    /// <summary>Binds one compiled template row to each collection occurrence and resolves published ListItems to their models.</summary>
    /// <remarks>The source must implement <see cref="INotifyCollectionChanged"/>. Observable models are reprojected on any property change. Add and Replace create rows, Move preserves rows, and Remove retires rows and model subscriptions. Disposing the result removes subscriptions but leaves the displayed rows.</remarks>
    public static ListBoxBinding<TItem> BindTemplateItems<TItem>(ListBox target, IReadOnlyList<TItem> source,
        CompiledUiTemplate template, string primaryField,
        Func<TItem, IReadOnlyDictionary<string, string>> projectValues)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(template);
        ArgumentException.ThrowIfNullOrEmpty(primaryField);
        ArgumentNullException.ThrowIfNull(projectValues);
        target.VerifyOwnerThread();
        if (source is not INotifyCollectionChanged notifications)
            throw new ArgumentException("The source must implement INotifyCollectionChanged.", nameof(source));
        target.ValidateTemplateBinding(template, primaryField);
        var binding = new ListBoxCollectionBinding<TItem>(target, source, notifications, template, primaryField, projectValues);
        Start(binding, binding.Connect);
        var result = new ListBoxBinding<TItem>(target, binding);
        binding.Disconnected = result.OnUnderlyingDisconnect;
        return result;
    }

    /// <summary>Projects collection structure into ListBox rows. Item property changes are not observed.</summary>
    /// <remarks>The source must also implement <see cref="INotifyCollectionChanged"/>. Add and Replace create new rows, Move reuses the existing rows, and Remove drops the removed rows. Disposing the token removes the subscription and binding reservation but leaves the rows currently displayed in the ListBox.</remarks>
    /// <param name="target">The ListBox whose rows are replaced.</param>
    /// <param name="source">The ordered collection to observe.</param>
    /// <param name="createItem">Creates a row for one item occurrence.</param>
    /// <returns>A token that removes the collection subscription and binding reservation. The current rows remain displayed after disposal.</returns>
    /// <exception cref="ArgumentNullException">A required argument is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="source"/> does not implement <see cref="INotifyCollectionChanged"/>.</exception>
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

    /// <summary>Projects notifying item text into one row per collection occurrence.</summary>
    /// <remarks>Add and Replace create new rows, Move reuses existing rows, and Remove drops the removed rows. Matching item property changes update each occurrence of that item. Disposing the token removes subscriptions and the binding reservation but leaves the current rows displayed.</remarks>
    public static IDisposable BindItemText<TItem>(ListBox target, IReadOnlyList<TItem> source,
        string propertyName, Func<TItem, string> getText)
        where TItem : class, INotifyPropertyChanged
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrEmpty(propertyName);
        ArgumentNullException.ThrowIfNull(getText);
        target.VerifyOwnerThread();
        if (source is not INotifyCollectionChanged notifications)
            throw new ArgumentException("The source must implement INotifyCollectionChanged.", nameof(source));
        var binding = new ListBoxCollectionBinding<TItem>(target, source, notifications,
            item => new ListItem(getText(item) ?? throw new InvalidOperationException("The item text getter returned null.")),
            propertyName, getText);
        return Start(binding, binding.Connect);
    }

    /// <summary>Binds <see cref="TextBox.Text"/> to a notifying string property in both directions.</summary>
    /// <remarks>Connection reads the model value before returning. Later model notifications update the TextBox; user edits call the setter. Dispose the returned token to detach both directions.</remarks>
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

    /// <summary>Creates a text binding whose source can be explicitly replaced and reports binding faults.</summary>
    public static UiBindingAttachment<TSource> BindTextAttachment<TSource>(TextBox target, TSource source,
        string propertyName, Func<TSource, string> getValue, Action<TSource, string> setValue,
        Action<UiBindingFault> onFault)
        where TSource : class, INotifyPropertyChanged =>
        new(source, (model, current) => BindTextOwned(target, model, propertyName, getValue, setValue, current,
            onFault ?? throw new ArgumentNullException(nameof(onFault))));

    /// <summary>Creates a text binding whose source can be explicitly replaced.</summary>
    public static UiBindingAttachment<TSource> BindTextAttachment<TSource>(TextBox target, TSource source,
        string propertyName, Func<TSource, string> getValue, Action<TSource, string> setValue)
        where TSource : class, INotifyPropertyChanged =>
        new(source, (model, current) => BindTextOwned(target, model, propertyName, getValue, setValue, current, null));

    /// <summary>Connects a text binding under the current owner supplied by generated or attachment code.</summary>
    /// <remarks>Use <c>BindText</c> for one fixed model. Use <c>BindTextAttachment</c> when the source can change. This helper's owner check prevents an old generated or attachment binding from updating the target after replacement; it does not register form cleanup.</remarks>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static IDisposable BindTextOwned<TSource>(TextBox target, TSource source, string propertyName,
        Func<TSource, string> getValue, Action<TSource, string> setValue, Func<bool> ownerCurrent)
        where TSource : class, INotifyPropertyChanged
    {
        return BindTextOwned(target, source, propertyName, getValue, setValue, ownerCurrent, null);
    }

    /// <summary>Connects a text binding under the current owner and reports operational faults.</summary>
    /// <remarks>Generated form code and replacement attachments use this overload to report the original error with target and model-member details. Use <c>BindTextAttachment</c> to manage source replacement in application code.</remarks>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static IDisposable BindTextOwned<TSource>(TextBox target, TSource source, string propertyName,
        Func<TSource, string> getValue, Action<TSource, string> setValue, Func<bool> ownerCurrent,
        Action<UiBindingFault>? onFault)
        where TSource : class, INotifyPropertyChanged
    {
        ArgumentNullException.ThrowIfNull(target); ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrEmpty(propertyName); ArgumentNullException.ThrowIfNull(getValue);
        ArgumentNullException.ThrowIfNull(setValue); ArgumentNullException.ThrowIfNull(ownerCurrent); target.VerifyOwnerThread();
        var reporter = onFault is null ? null : new UiBindingFaultReporter(target, propertyName, onFault);
        var binding = new TextBinding<TSource>(target, source, propertyName, getValue, setValue, ownerCurrent, reporter);
        return Start(binding, binding.Connect, reporter);
    }

    /// <summary>Creates an opt-in staged text binding. User edits remain local until the returned token commits them.</summary>
    /// <remarks>The model is updated only by <see cref="UiTextDraftBinding.TryCommit"/>. A dirty draft refuses source replacement until committed or cancelled.</remarks>
    public static UiTextDraftBinding BindDraftText<TSource>(TextBox target, TSource source, string propertyName,
        Func<TSource, string> getValue, Action<TSource, string> setValue, UiTextDraftPolicy? policy = null)
        where TSource : class, INotifyPropertyChanged
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrEmpty(propertyName);
        ArgumentNullException.ThrowIfNull(getValue);
        ArgumentNullException.ThrowIfNull(setValue);
        target.VerifyOwnerThread();
        var binding = new UiTextDraftBinding(target, source, propertyName,
            () => getValue(source), value => setValue(source, value), policy ?? UiTextDraftPolicy.Identity);
        return (UiTextDraftBinding)Start(binding, binding.Connect);
    }

    /// <summary>Creates a staged text binding whose source can be explicitly replaced.</summary>
    public static UiBindingAttachment<TSource> BindDraftTextAttachment<TSource>(TextBox target, TSource source,
        string propertyName, Func<TSource, string> getValue, Action<TSource, string> setValue, UiTextDraftPolicy? policy = null)
        where TSource : class, INotifyPropertyChanged =>
        new(source, (model, current) => BindDraftTextOwned(target, model, propertyName, getValue, setValue, policy, current, null),
            static binding => binding is UiTextDraftBinding draft && draft.IsDirty);

    /// <summary>Creates a replaceable staged text binding with fault reporting.</summary>
    public static UiBindingAttachment<TSource> BindDraftTextAttachment<TSource>(TextBox target, TSource source,
        string propertyName, Func<TSource, string> getValue, Action<TSource, string> setValue,
        UiTextDraftPolicy? policy, Action<UiBindingFault> onFault)
        where TSource : class, INotifyPropertyChanged =>
        new(source, (model, current) => BindDraftTextOwned(target, model, propertyName, getValue, setValue, policy, current,
                onFault ?? throw new ArgumentNullException(nameof(onFault))),
            static binding => binding is UiTextDraftBinding draft && draft.IsDirty);

    /// <summary>Connects a staged text binding under the current owner supplied by generated or attachment code.</summary>
    /// <remarks>Use <c>BindDraftText</c> for one fixed model. Use <c>BindDraftTextAttachment</c> when the source can change. This owner check prevents an old generated or attachment binding from applying to a replacement target.</remarks>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static UiTextDraftBinding BindDraftTextOwned<TSource>(TextBox target, TSource source, string propertyName,
        Func<TSource, string> getValue, Action<TSource, string> setValue, UiTextDraftPolicy? policy, Func<bool> ownerCurrent)
        where TSource : class, INotifyPropertyChanged
    {
        return BindDraftTextOwned(target, source, propertyName, getValue, setValue, policy, ownerCurrent, null);
    }

    /// <summary>Connects a staged text binding under the current owner and reports operational faults.</summary>
    /// <remarks>Generated form code and replacement attachments use this overload to report draft commit or model-to-control errors. Use <c>BindDraftTextAttachment</c> to manage source replacement in application code.</remarks>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static UiTextDraftBinding BindDraftTextOwned<TSource>(TextBox target, TSource source, string propertyName,
        Func<TSource, string> getValue, Action<TSource, string> setValue, UiTextDraftPolicy? policy,
        Func<bool> ownerCurrent, Action<UiBindingFault>? onFault)
        where TSource : class, INotifyPropertyChanged
    {
        ArgumentNullException.ThrowIfNull(target); ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrEmpty(propertyName); ArgumentNullException.ThrowIfNull(getValue);
        ArgumentNullException.ThrowIfNull(setValue); ArgumentNullException.ThrowIfNull(ownerCurrent); target.VerifyOwnerThread();
        var reporter = onFault is null ? null : new UiBindingFaultReporter(target, propertyName, onFault);
        var binding = new UiTextDraftBinding(target, source, propertyName,
            () => getValue(source), value => setValue(source, value), policy ?? UiTextDraftPolicy.Identity, ownerCurrent, reporter);
        return (UiTextDraftBinding)Start(binding, binding.Connect, reporter);
    }

    /// <summary>Binds <see cref="CheckBox.IsChecked"/> to a notifying Boolean property.</summary>
    public static IDisposable BindChecked<TSource>(CheckBox target, TSource source, string propertyName,
        Func<TSource, bool> getValue, Action<TSource, bool> setValue)
        where TSource : class, INotifyPropertyChanged
    {
        return BindTwoWay(target, UiBindingProperties.CheckBoxChecked, source, propertyName, getValue, setValue);
    }

    /// <summary>Creates a checked-state binding whose source can be explicitly replaced.</summary>
    public static UiBindingAttachment<TSource> BindCheckedAttachment<TSource>(CheckBox target, TSource source,
        string propertyName, Func<TSource, bool> getValue, Action<TSource, bool> setValue,
        Action<UiBindingFault> onFault)
        where TSource : class, INotifyPropertyChanged =>
        new(source, (model, current) => BindCheckedOwned(target, model, propertyName, getValue, setValue, current,
            onFault ?? throw new ArgumentNullException(nameof(onFault))));

    /// <summary>Creates a replaceable checked-state binding with fault reporting.</summary>
    public static UiBindingAttachment<TSource> BindCheckedAttachment<TSource>(CheckBox target, TSource source,
        string propertyName, Func<TSource, bool> getValue, Action<TSource, bool> setValue)
        where TSource : class, INotifyPropertyChanged =>
        new(source, (model, current) => BindCheckedOwned(target, model, propertyName, getValue, setValue, current, null));

    /// <summary>Connects a checked-state binding under the current owner supplied by generated or attachment code.</summary>
    /// <remarks>Use <c>BindChecked</c> for one fixed model. Use <c>BindCheckedAttachment</c> when the source can change. This owner check prevents an old generated or attachment binding from updating the control after replacement.</remarks>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static IDisposable BindCheckedOwned<TSource>(CheckBox target, TSource source, string propertyName,
        Func<TSource, bool> getValue, Action<TSource, bool> setValue, Func<bool> ownerCurrent)
        where TSource : class, INotifyPropertyChanged
    {
        return BindCheckedOwned(target, source, propertyName, getValue, setValue, ownerCurrent, null);
    }

    /// <summary>Connects a checked-state binding under the current owner and reports operational faults.</summary>
    /// <remarks>Generated form code and replacement attachments use this overload to report the original checked-state error. Use <c>BindCheckedAttachment</c> to manage source replacement in application code.</remarks>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static IDisposable BindCheckedOwned<TSource>(CheckBox target, TSource source, string propertyName,
        Func<TSource, bool> getValue, Action<TSource, bool> setValue, Func<bool> ownerCurrent,
        Action<UiBindingFault>? onFault)
        where TSource : class, INotifyPropertyChanged
    {
        return BindTwoWayOwned(target, UiBindingProperties.CheckBoxChecked, source, propertyName, getValue,
            setValue, ownerCurrent, onFault);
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

    /// <summary>Connects a typed two-way binding under the current owner and reports operational faults.</summary>
    /// <remarks>Generated form code and typed attachments use this overload to report faults with the target and model member. For a fixed source use <c>BindTwoWay</c>; for a replaceable source use <c>BindTwoWayAttachment</c>.</remarks>
    public static UiBindingAttachment<TSource> BindTwoWayAttachment<TTarget, TValue, TSource>(TTarget target,
        UiBindingProperty<TTarget, TValue> targetProperty, TSource source, string propertyName,
        Func<TSource, TValue> getValue, Action<TSource, TValue> setValue, Action<UiBindingFault> onFault)
        where TTarget : Gubb.Ui.UiElement where TSource : class, INotifyPropertyChanged =>
        new(source, (model, current) => BindTwoWayOwned(target, targetProperty, model, propertyName, getValue, setValue, current,
            onFault ?? throw new ArgumentNullException(nameof(onFault))));

    /// <summary>Creates a replaceable typed two-way binding without fault reporting.</summary>
    public static UiBindingAttachment<TSource> BindTwoWayAttachment<TTarget, TValue, TSource>(TTarget target,
        UiBindingProperty<TTarget, TValue> targetProperty, TSource source, string propertyName,
        Func<TSource, TValue> getValue, Action<TSource, TValue> setValue)
        where TTarget : Gubb.Ui.UiElement where TSource : class, INotifyPropertyChanged =>
        new(source, (model, current) => BindTwoWayOwned(target, targetProperty, model, propertyName, getValue, setValue, current, null));

    /// <summary>Connects a typed two-way binding under the current owner supplied by generated or attachment code.</summary>
    /// <remarks>For one fixed source use <c>BindTwoWay</c>. For a source that can change use <c>BindTwoWayAttachment</c>. This owner check prevents an old binding from updating the target or model after replacement.</remarks>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static IDisposable BindTwoWayOwned<TTarget, TValue, TSource>(TTarget target,
        UiBindingProperty<TTarget, TValue> targetProperty, TSource source, string propertyName,
        Func<TSource, TValue> getValue, Action<TSource, TValue> setValue, Func<bool> ownerCurrent)
        where TTarget : Gubb.Ui.UiElement where TSource : class, INotifyPropertyChanged
    {
        return BindTwoWayOwned(target, targetProperty, source, propertyName, getValue, setValue, ownerCurrent, null);
    }

    /// <summary>Creates an attachment-managed typed two-way binding with an optional operational fault callback.</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static IDisposable BindTwoWayOwned<TTarget, TValue, TSource>(TTarget target,
        UiBindingProperty<TTarget, TValue> targetProperty, TSource source, string propertyName,
        Func<TSource, TValue> getValue, Action<TSource, TValue> setValue, Func<bool> ownerCurrent,
        Action<UiBindingFault>? onFault)
        where TTarget : Gubb.Ui.UiElement where TSource : class, INotifyPropertyChanged
    {
        ArgumentNullException.ThrowIfNull(target); ArgumentNullException.ThrowIfNull(targetProperty);
        ArgumentNullException.ThrowIfNull(source); ArgumentException.ThrowIfNullOrEmpty(propertyName);
        ArgumentNullException.ThrowIfNull(getValue); ArgumentNullException.ThrowIfNull(setValue);
        ArgumentNullException.ThrowIfNull(ownerCurrent); target.VerifyOwnerThread();
        var reporter = onFault is null ? null : new UiBindingFaultReporter(target, propertyName, onFault);
        var binding = new DescriptorBinding<TSource, TValue, TTarget>(target, targetProperty, source, propertyName, getValue, setValue, ownerCurrent, reporter);
        return Start(binding, binding.Connect, reporter);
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
        var binding = new OneWayElementBinding<TTarget, TValue, TSource>(target, source, propertyName, getValue, setValue);
        return Start(binding, binding.Connect);
    }

    /// <summary>Connects a typed one-way binding under the current owner supplied by generated or attachment code.</summary>
    /// <remarks>For one fixed source use <c>BindOneWay</c>. For a source that can change use <c>BindOneWayAttachment</c>. This owner check prevents an old binding from updating the target after replacement.</remarks>
    public static UiBindingAttachment<TSource> BindOneWayAttachment<TTarget, TValue, TSource>(TTarget target,
        TSource source, string propertyName, Func<TSource, TValue> getValue, Action<TTarget, TValue> setValue,
        Action<UiBindingFault> onFault)
        where TTarget : Gubb.Ui.UiElement where TSource : class, INotifyPropertyChanged =>
        new(source, (model, current) => BindOneWayOwned(target, model, propertyName, getValue, setValue, current,
            onFault ?? throw new ArgumentNullException(nameof(onFault))));

    /// <summary>Creates a replaceable typed one-way binding without fault reporting.</summary>
    public static UiBindingAttachment<TSource> BindOneWayAttachment<TTarget, TValue, TSource>(TTarget target,
        TSource source, string propertyName, Func<TSource, TValue> getValue, Action<TTarget, TValue> setValue)
        where TTarget : Gubb.Ui.UiElement where TSource : class, INotifyPropertyChanged =>
        new(source, (model, current) => BindOneWayOwned(target, model, propertyName, getValue, setValue, current, null));

    /// <summary>Creates a typed one-way binding guarded by its owning attachment generation.</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static IDisposable BindOneWayOwned<TTarget, TValue, TSource>(TTarget target, TSource source,
        string propertyName, Func<TSource, TValue> getValue, Action<TTarget, TValue> setValue, Func<bool> ownerCurrent)
        where TTarget : Gubb.Ui.UiElement where TSource : class, INotifyPropertyChanged
    {
        return BindOneWayOwned(target, source, propertyName, getValue, setValue, ownerCurrent, null);
    }

    /// <summary>Connects a typed one-way binding under the current owner and reports operational faults.</summary>
    /// <remarks>Generated form code and typed attachments use this overload to report faults with the target and model member. For a fixed source use <c>BindOneWay</c>; for a replaceable source use <c>BindOneWayAttachment</c>.</remarks>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static IDisposable BindOneWayOwned<TTarget, TValue, TSource>(TTarget target, TSource source,
        string propertyName, Func<TSource, TValue> getValue, Action<TTarget, TValue> setValue,
        Func<bool> ownerCurrent, Action<UiBindingFault>? onFault)
        where TTarget : Gubb.Ui.UiElement where TSource : class, INotifyPropertyChanged
    {
        ArgumentNullException.ThrowIfNull(target); ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrEmpty(propertyName); ArgumentNullException.ThrowIfNull(getValue);
        ArgumentNullException.ThrowIfNull(setValue); ArgumentNullException.ThrowIfNull(ownerCurrent); target.VerifyOwnerThread();
        var reporter = onFault is null ? null : new UiBindingFaultReporter(target, propertyName, onFault);
        var binding = new OneWayElementBinding<TTarget, TValue, TSource>(target, source, propertyName, getValue, setValue, ownerCurrent, reporter);
        return Start(binding, binding.Connect, reporter);
    }

    /// <summary>Binds an element's visibility while leaving its CSS display value untouched.</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static IDisposable BindVisibleOwned<TSource>(UiElement target, TSource source, string propertyName,
        Func<TSource, bool> getValue, Func<bool> ownerCurrent, Action<UiBindingFault>? onFault)
        where TSource : class, INotifyPropertyChanged
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(ownerCurrent);
        var visibilityOwner = new object();
        IDisposable binding;
        try
        {
            binding = BindOneWayOwned(target, source, propertyName, getValue,
                (element, visible) => element.SetBindingVisibility(visibilityOwner, visible), ownerCurrent, onFault);
        }
        catch (Exception error)
        {
            try
            {
                if (!target.IsDisposed)
                    target.ReleaseBindingVisibility(visibilityOwner);
            }
            catch (Exception cleanupError)
            {
                throw new AggregateException("Visibility binding setup and cleanup both failed.", error, cleanupError);
            }
            ExceptionDispatchInfo.Capture(error).Throw();
            throw;
        }

        return new OwnedVisibilityBinding(target, visibilityOwner, binding);
    }

    private sealed class OwnedVisibilityBinding(UiElement target, object visibilityOwner, IDisposable binding) : IDisposable
    {
        private readonly int _threadId = Environment.CurrentManagedThreadId;
        private UiElement? _target = target;
        private IDisposable? _binding = binding;

        public void Dispose()
        {
            if (Environment.CurrentManagedThreadId != _threadId)
                throw new InvalidOperationException("A visibility binding can only be disposed on its creating thread.");
            IDisposable? currentBinding = _binding;
            if (currentBinding is null) return;
            _binding = null;
            UiElement? currentTarget = _target;
            _target = null;

            List<Exception>? errors = null;
            try
            {
                currentBinding.Dispose();
            }
            catch (Exception error)
            {
                (errors ??= []).Add(error);
            }
            if (currentTarget is not null && !currentTarget.IsDisposed)
            {
                try
                {
                    currentTarget.ReleaseBindingVisibility(visibilityOwner);
                }
                catch (Exception error)
                {
                    (errors ??= []).Add(error);
                }
            }

            if (errors is { Count: 1 }) ExceptionDispatchInfo.Capture(errors[0]).Throw();
            if (errors is { Count: > 1 }) throw new AggregateException("Visibility binding retirement failed.", errors);
        }
    }
    private static IDisposable Start(IDisposable binding, Action connect, UiBindingFaultReporter? reporter = null)
    {
        try
        {
            connect();
            return binding;
        }
        catch (Exception setupError)
        {
            Exception original = setupError;
            List<Exception> cleanupErrors = [];
            if (setupError is UiBindingSetupFailure combinedFailure)
            {
                original = combinedFailure.Error;
                cleanupErrors.Add(combinedFailure.CleanupError);
            }
            Exception? cleanupError = null;
            try { binding.Dispose(); }
            catch (Exception error) { cleanupError = error; }
            if (cleanupError is not null) cleanupErrors.Add(cleanupError);
            if (reporter is not null) reporter.Rethrow(original, UiBindingFaultDirection.Setup, cleanupErrors);
            if (cleanupError is not null) throw new AggregateException("Binding setup and cleanup both failed.", setupError, cleanupError);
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
        private UiBindingFaultReporter? _faultReporter;
        private Func<bool>? _ownerCurrent;
        private Func<TSource, TValue>? _getValue;
        private Action<TSource, TValue>? _setValue;
        private TSource? _source;
        private TTarget? _target;
        private PropertyChangedEventHandler? _sourceChanged;
        private IDisposable? _targetDisposalRegistration;
        private Direction _pendingDirection;
        private long? _lastTargetRevision;
        private long _targetWriteRevision;
        private bool _active = true;
        private bool _initializingTargetSubscription, _reserved;
        private bool _targetSubscriptionAttempted;
        private bool _sourceSubscriptionAttempted;
        private bool _sourceSubscriptionInProgress;
        private bool _deferredSourceUnsubscribe;
        private bool _transferring;
        private bool _writingModel;
        private bool _suppressModelWriteNotification;
        private bool _faultReportingEnabled;

        protected TwoWayBinding(TTarget target, TSource source, string propertyName,
            Func<TSource, TValue> getValue, Action<TSource, TValue> setValue, Func<bool>? ownerCurrent = null,
            UiBindingFaultReporter? faultReporter = null)
        {
            _target = target;
            _source = source;
            _propertyName = propertyName;
            _getValue = getValue;
            _setValue = setValue;
            _ownerCurrent = ownerCurrent;
            _faultReporter = faultReporter;
        }

        private bool OwnerCurrent => _ownerCurrent?.Invoke() ?? true;

        internal void Connect()
        {
            TTarget target = _target!;
            ReserveTarget(target, this);
            _reserved = true;
            _targetDisposalRegistration = target.RegisterBeforeDisposeCallback(Disconnect);
            if (!_active || !ReferenceEquals(_target, target) || !OwnerCurrent)
            {
                Disconnect();
                throw new ObjectDisposedException(target.GetType().Name);
            }

            _initializingTargetSubscription = true;
            _targetSubscriptionAttempted = true;
            SubscribeTarget(target);
            if (!_active)
            {
                UnsubscribeTarget(target);
                throw new ObjectDisposedException(target.GetType().Name);
            }
            if (!OwnerCurrent)
            {
                Disconnect();
                throw new ObjectDisposedException(target.GetType().Name);
            }
            _lastTargetRevision = TargetRevision(target);
            if (!_active || !ReferenceEquals(_target, target) || !OwnerCurrent)
            {
                Disconnect();
                throw new ObjectDisposedException(target.GetType().Name);
            }
            _initializingTargetSubscription = false;
            _sourceChanged = OnSourceChanged;
            _sourceSubscriptionAttempted = true;
            TSource source = _source!;
            bool diagnosticsEnabled = _faultReporter is not null;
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
            {
                if (diagnosticsEnabled) throw new UiBindingSetupFailure(addError, deferredRemovalError);
                throw new AggregateException("Binding subscription and cleanup both failed.", addError, deferredRemovalError);
            }
            if (deferredRemovalError is not null) ExceptionDispatchInfo.Capture(deferredRemovalError).Throw();
            if (addError is not null) ExceptionDispatchInfo.Capture(addError).Throw();
            if (!_active || !OwnerCurrent) { Disconnect(); throw new ObjectDisposedException(target.GetType().Name); }

            Drain(Direction.ModelToTarget);
            if (!_active) throw new ObjectDisposedException(target.GetType().Name);
            _faultReportingEnabled = true;
        }

        protected abstract void ReserveTarget(TTarget target, object binding);
        protected abstract void ReleaseTarget(TTarget target, object binding);
        protected abstract void SubscribeTarget(TTarget target);
        protected abstract void UnsubscribeTarget(TTarget target);
        protected abstract TValue ReadTarget(TTarget target);
        protected abstract void WriteTarget(TTarget target, TValue value);
        protected abstract long? TargetRevision(TTarget target);
        protected abstract bool ValuesEqual(TValue left, TValue right);

        protected void OnTargetChanged(object? sender)
        {
            if (!_active || _initializingTargetSubscription) return;
            VerifyThread();
            if (_target is not { } target || !ReferenceEquals(sender, target)) return;
            long? revision;
            try { revision = TargetRevision(target); }
            catch (Exception error)
            {
                if (_faultReportingEnabled && !_transferring) _faultReporter?.Rethrow(error, UiBindingFaultDirection.TargetToModel);
                throw;
            }
            if (!_active || !ReferenceEquals(_target, target)) return;
            if (revision is { } currentRevision)
            {
                if (currentRevision == _lastTargetRevision) return;
                _lastTargetRevision = currentRevision;
                if (_suppressModelWriteNotification && currentRevision == _targetWriteRevision) return;
            }
            else if (_suppressModelWriteNotification)
            {
                _suppressModelWriteNotification = false;
                return;
            }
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
            Direction failingDirection = direction;
            Exception? failure = null;
            try
            {
                for (int pass = 0; pass < 32; pass++)
                {
                    failingDirection = direction;
                    _pendingDirection = Direction.None;
                    if (!_active) return;
                    if (direction == Direction.ModelToTarget) TransferModelToTarget();
                    else TransferTargetToModel();
                    if (!_active || _pendingDirection == Direction.None) return;
                    direction = _pendingDirection;
                }
                throw new InvalidOperationException("The two-way binding did not settle within 32 reconciliation passes.");
            }
            catch (Exception error) { failure = error; }
            finally
            {
                _transferring = false;
                _pendingDirection = Direction.None;
            }
            if (failure is not null)
            {
                if (_faultReportingEnabled) _faultReporter?.Rethrow(failure,
                    failingDirection == Direction.ModelToTarget ? UiBindingFaultDirection.ModelToTarget : UiBindingFaultDirection.TargetToModel);
                ExceptionDispatchInfo.Capture(failure).Throw();
            }
        }

        private void TransferModelToTarget()
        {
            TSource source = _source!;
            TTarget target = _target!;
            if (!IsCurrent(source, target)) return;
            TValue modelValue = _getValue!(source);
            if (!IsCurrent(source, target) || _pendingDirection != Direction.None) return;
            ApplyModelValue(target, modelValue);
        }

        private void TransferTargetToModel()
        {
            TSource source = _source!;
            TTarget target = _target!;
            if (!IsCurrent(source, target)) return;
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

            long? targetRevision = TargetRevision(target);
            if (!IsCurrent(source, target) || _pendingDirection != Direction.None) return;
            if (targetRevision is { } revision)
                _targetWriteRevision = unchecked(revision + 1);
            _suppressModelWriteNotification = true;
            try { WriteTarget(target, value); }
            finally { _suppressModelWriteNotification = false; }
            if (!IsCurrent(source, target)) return;
        }

        private bool IsCurrent(TSource source, TTarget target) => _active && OwnerCurrent &&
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
            _ownerCurrent = null;
            _faultReporter = null;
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
        private Action? _unsubscribe;
        private readonly Func<TValue, TValue, bool>? _valuesEqual;

        internal DescriptorBinding(TTarget target, UiBindingProperty<TTarget, TValue> property, TSource source,
            string propertyName, Func<TSource, TValue> getValue, Action<TSource, TValue> setValue, Func<bool>? ownerCurrent = null,
            UiBindingFaultReporter? faultReporter = null, Func<TValue, TValue, bool>? valuesEqual = null)
            : base(target, source, propertyName, getValue, setValue, ownerCurrent, faultReporter)
        {
            _property = property;
            _valuesEqual = valuesEqual;
        }

        protected override void ReserveTarget(TTarget target, object binding) => BindingReservations.Reserve(target, _property.TargetPropertyName, binding);
        protected override void ReleaseTarget(TTarget target, object binding) => BindingReservations.Release(target, _property.TargetPropertyName, binding);
        protected override void SubscribeTarget(TTarget target) => _unsubscribe = _property.Subscribe(target, () => OnTargetChanged(target)) ??
                throw new InvalidOperationException("A binding property subscription must return a removal action.");
        protected override void UnsubscribeTarget(TTarget target)
        {
            Action? unsubscribe = _unsubscribe;
            _unsubscribe = null;
            unsubscribe?.Invoke();
        }
        protected override TValue ReadTarget(TTarget target) => _property.Read(target);
        protected override void WriteTarget(TTarget target, TValue value) => _property.Write(target, value);
        protected override long? TargetRevision(TTarget target) => _property.Revision(target);
        protected override bool ValuesEqual(TValue left, TValue right) =>
            _valuesEqual?.Invoke(left, right) ?? EqualityComparer<TValue>.Default.Equals(left, right);
    }
    private sealed class TextBinding<TSource> : TwoWayBinding<TSource, string, TextBox>
        where TSource : class, INotifyPropertyChanged
    {
        private EventHandler? _textChanged;

        internal TextBinding(TextBox target, TSource source, string propertyName,
            Func<TSource, string> getValue, Action<TSource, string> setValue, Func<bool>? ownerCurrent = null,
            UiBindingFaultReporter? faultReporter = null)
            : base(target, source, propertyName, getValue, setValue, ownerCurrent, faultReporter) { }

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
        protected override long? TargetRevision(TextBox target) => target.TextRevision;
        protected override bool ValuesEqual(string left, string right) => StringComparer.Ordinal.Equals(left, right);
    }

    internal sealed class ListBoxCollectionBinding<TItem> : IDisposable
    {
        private sealed class Entry(TItem value, ListItem item)
        {
            internal TItem Value { get; } = value;
            internal ListItem Item { get; } = item;
            internal IReadOnlyList<CompiledTemplateValueTarget>? PendingValues;
            internal PropertyChangedEventHandler? Changed;
            internal bool Active = true, SubscriptionAttempted, SubscriptionInProgress, DeferredUnsubscribe;
        }
        private readonly int _threadId = Environment.CurrentManagedThreadId;
        private IReadOnlyList<TItem>? _source;
        private INotifyCollectionChanged? _notifications;
        private Func<TItem, ListItem>? _createItem;
        private readonly string? _itemTextProperty;
        private Func<TItem, string>? _getText;
        private CompiledUiTemplate? _template;
        private string? _primaryField;
        private IReadOnlyList<string>? _primaryLabelIds;
        private Func<TItem, IReadOnlyDictionary<string, string>>? _projectValues;
        private ListBox? _target;
        private NotifyCollectionChangedEventHandler? _changed;
        private IDisposable? _targetDisposal;
        private List<Entry> _entries = [];
        private bool _active = true, _reserved, _transferring, _pending, _pendingText;
        private bool _subscriptionAttempted, _subscriptionInProgress, _deferredUnsubscribe;
        internal Action? Disconnected;

        internal ListBoxCollectionBinding(ListBox target, IReadOnlyList<TItem> source,
            INotifyCollectionChanged notifications, Func<TItem, ListItem> createItem,
            string? itemTextProperty = null, Func<TItem, string>? getText = null)
        {
            _target = target; _source = source; _notifications = notifications; _createItem = createItem;
            _itemTextProperty = itemTextProperty; _getText = getText;
        }

        internal ListBoxCollectionBinding(ListBox target, IReadOnlyList<TItem> source,
            INotifyCollectionChanged notifications, CompiledUiTemplate template, string primaryField,
            Func<TItem, IReadOnlyDictionary<string, string>> projectValues)
        {
            _target = target;
            _source = source;
            _notifications = notifications;
            _template = template;
            _primaryField = primaryField;
            _primaryLabelIds = template.GetFieldTargetIds(primaryField);
            _projectValues = projectValues;
        }

        internal void Connect()
        {
            ListBox target = _target!;
            INotifyCollectionChanged notifications = _notifications!;
            target.ReserveCollectionBinding(this); _reserved = true;
            _targetDisposal = target.RegisterBeforeDisposeCallback(Disconnect);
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
                    if (!_pending && !_pendingText) return;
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
                    if (!_active) return;
                    if (_pendingText) RefreshCurrentTexts();
                    if (!_pending && !_pendingText) return;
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
            bool membershipUnchanged = false;
            switch (args.Action)
            {
                case NotifyCollectionChangedAction.Add when args.NewItems is not null && PayloadMatches(args.NewItems) && ValidInsert(args.NewStartingIndex, args.NewItems.Count, next.Count, count):
                    next.InsertRange(args.NewStartingIndex, CreateEntries(args.NewItems)); break;
                case NotifyCollectionChangedAction.Remove when args.OldItems is not null && ValidRange(args.OldStartingIndex, args.OldItems.Count, next.Count) && count == next.Count - args.OldItems.Count:
                    next.RemoveRange(args.OldStartingIndex, args.OldItems.Count); break;
                case NotifyCollectionChangedAction.Replace when args.NewItems is not null && PayloadMatches(args.NewItems) && args.OldItems is not null && args.NewStartingIndex == args.OldStartingIndex && ValidRange(args.OldStartingIndex, args.OldItems.Count, next.Count) && count == next.Count - args.OldItems.Count + args.NewItems.Count:
                    next.RemoveRange(args.OldStartingIndex, args.OldItems.Count); next.InsertRange(args.NewStartingIndex, CreateEntries(args.NewItems)); break;
                case NotifyCollectionChangedAction.Move when args.OldItems is not null && args.NewItems is not null && PayloadMatches(args.NewItems) && args.OldItems.Count == args.NewItems.Count && ValidRange(args.OldStartingIndex, args.OldItems.Count, next.Count) && ValidInsert(args.NewStartingIndex, args.NewItems.Count, next.Count - args.OldItems.Count, count):
                    List<Entry> moved = next.GetRange(args.OldStartingIndex, args.OldItems.Count); next.RemoveRange(args.OldStartingIndex, args.OldItems.Count); next.InsertRange(args.NewStartingIndex, moved);
                    membershipUnchanged = true;
                    break;
                default: return false;
            }
            if (count != next.Count || !SnapshotMatches(next)) return false;
            if (!IsCurrent(target)) return false;
            return TryPublishCandidate(next, membershipUnchanged);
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
                if (!_active || _createItem is null && _template is null) break;
                TItem item;
                if (value is null)
                {
                    if (default(TItem) is not null) throw new InvalidOperationException("The collection notification contains an item of the wrong type.");
                    item = default!;
                }
                else if (value is TItem typed) item = typed;
                else throw new InvalidOperationException("The collection notification contains an item of the wrong type.");
                if (_itemTextProperty is not null && item is null)
                    throw new InvalidOperationException("The item-text binding does not accept null items.");
                created.Add(CreateEntry(item));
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
                if (!IsCurrent(target) || _createItem is null && _template is null) return;
                if (_itemTextProperty is not null && value is null)
                    throw new InvalidOperationException("The item-text binding does not accept null items.");
                if (queues.TryGetValue(new ItemIdentity(value), out Queue<Entry>? queue) && queue.Count != 0) next.Add(queue.Dequeue());
                else
                {
                    next.Add(CreateEntry(value));
                }
            }
            if (!IsCurrent(target)) return;
            if (!SnapshotMatches(next)) { _pending = true; return; }
            TryPublishCandidate(next, membershipUnchanged: false);
        }

        private Entry CreateEntry(TItem value)
        {
            if (_template is { } template && _primaryField is { } primaryField && _projectValues is { } projectValues)
            {
                IReadOnlyDictionary<string, string> projected = projectValues(value) ??
                    throw new InvalidOperationException("The template value projector returned null.");
                IReadOnlyList<CompiledTemplateValueTarget> validated = template.ValidateValues(projected);
                string text = GetPrimaryText(validated, primaryField);
                var entry = new Entry(value, new ListItem(text)) { PendingValues = validated };
                return entry;
            }

            Func<TItem, ListItem> createItem = _createItem ?? throw new InvalidOperationException("The collection row factory is unavailable.");
            ListItem? item = createItem(value);
            if (item is null) throw new InvalidOperationException("The collection item factory returned null.");
            return new Entry(value, item);
        }

        private static string GetPrimaryText(IReadOnlyList<CompiledTemplateValueTarget> values, string primaryField) =>
            values.First(value => StringComparer.Ordinal.Equals(value.FieldName, primaryField)).Text;

        private bool TryPublishCandidate(List<Entry> next, bool membershipUnchanged)
        {
            Entry[] staged = membershipUnchanged
                ? Array.Empty<Entry>()
                : next.Where(entry => !_entries.Contains(entry)).ToArray();
            if (!PrepareNewEntries(staged)) return false;

            ListBox? target = _target;
            if (target is null || !IsCurrent(target) || _pending || !SnapshotMatches(next))
            {
                ThrowCleanupErrors(RetireEntries(staged), "Staged item subscription cleanup failed.");
                _pending = true;
                return false;
            }

            target = _target;
            if (target is null || !IsCurrent(target)) return true;

            Entry[] removed = membershipUnchanged
                ? Array.Empty<Entry>()
                : _entries.Where(entry => !next.Contains(entry)).ToArray();
            _entries = next;
            List<Exception>? errors = RetireEntries(removed);
            if (errors is { Count: 1 }) ExceptionDispatchInfo.Capture(errors[0]).Throw();
            if (errors is { Count: > 1 }) throw new AggregateException("Item subscription retirement failed.", errors);
            if (!IsCurrent(target)) return true;
            if (_pending || !SnapshotMatches(next)) { _pending = true; return true; }
            if (_pendingText) RefreshCurrentTexts();
            if (!IsCurrent(target)) return true;
            if (_pending || _pendingText || !SnapshotMatches(next)) { _pending = true; return true; }
            bool published;
            if (_template is { } template && _primaryField is not null && _primaryLabelIds is { } primaryLabelIds)
            {
                published = target.ApplyBoundItems(this, next.Select(entry => entry.Item).ToArray(), index =>
                {
                    IReadOnlyList<CompiledTemplateValueTarget> values = next[index].PendingValues ??
                        throw new InvalidOperationException("A new template row has no staged field values.");
                    return template.CreateValidated(values);
                }, primaryLabelIds);
            }
            else published = target.ApplyBoundItems(this, next.Select(entry => entry.Item).ToArray());
            if (!published)
            {
                _pending = true;
                return true;
            }
            foreach (Entry entry in next) entry.PendingValues = null;
            if (!IsCurrent(target)) return true;
            if (_pendingText) RefreshCurrentTexts();
            return true;
        }

        private bool PrepareNewEntries(Entry[] staged)
        {
            if (_itemTextProperty is null && _template is null) return true;
            try
            {
                foreach (Entry entry in staged)
                {
                    if (_target is not { } target || !IsCurrent(target)) break;
                    SubscribeItem(entry);
                    if (!_active) break;
                    if (_pending) break;
                }
            }
            catch (Exception error)
            {
                List<Exception>? cleanup = RetireEntries(staged);
                if (cleanup is { Count: > 0 }) throw new AggregateException("Item subscription and cleanup both failed.", [error, .. cleanup]);
                ExceptionDispatchInfo.Capture(error).Throw();
            }
            if (_pending || !_active || _target is not { } currentTarget || !IsCurrent(currentTarget))
            {
                ThrowCleanupErrors(RetireEntries(staged), "Staged item subscription cleanup failed.");
                return false;
            }
            return true;
        }

        private void SubscribeItem(Entry entry)
        {
            if (entry.Value is not INotifyPropertyChanged item || _itemTextProperty is null && _template is null) return;
            PropertyChangedEventHandler changed = (sender, args) => OnItemChanged(entry, sender, args);
            entry.Changed = changed;
            entry.SubscriptionAttempted = true;
            entry.SubscriptionInProgress = true;
            Exception? addError = null, removeError = null;
            try { item.PropertyChanged += changed; }
            catch (Exception error) { addError = error; }
            finally
            {
                entry.SubscriptionInProgress = false;
                if (entry.DeferredUnsubscribe)
                {
                    entry.DeferredUnsubscribe = false;
                    entry.SubscriptionAttempted = false;
                    try { item.PropertyChanged -= changed; }
                    catch (Exception error) { removeError = error; }
                }
            }
            if (addError is not null && removeError is not null)
                throw new AggregateException("Item subscription and deferred cleanup both failed.", addError, removeError);
            if (removeError is not null) ExceptionDispatchInfo.Capture(removeError).Throw();
            if (addError is not null) ExceptionDispatchInfo.Capture(addError).Throw();
        }

        private void OnItemChanged(Entry entry, object? sender, PropertyChangedEventArgs args)
        {
            if (!_active || !entry.Active || !ReferenceEquals(sender, entry.Value)) return;
            VerifyThread();
            string? changedName = args.PropertyName;
            if (_template is null && !string.IsNullOrEmpty(changedName) && !StringComparer.Ordinal.Equals(changedName, _itemTextProperty)) return;
            if (entry.SubscriptionInProgress || !IsEntryCurrent(entry))
            {
                if (_transferring) _pendingText = true;
                return;
            }
            if (_transferring) { _pendingText = true; return; }
            _transferring = true;
            try
            {
                _pendingText = false;
                RefreshText(entry);
                for (int pass = 0; pass < 32 && _active && (_pending || _pendingText); pass++)
                {
                    bool reconcile = _pending;
                    _pending = false;
                    if (reconcile) ReconcileSnapshot();
                    if (_pendingText) RefreshCurrentTexts();
                }
                if (_active && (_pending || _pendingText))
                    throw new InvalidOperationException("The collection binding did not settle within 32 item-text reconciliation passes.");
            }
            catch (Exception error)
            {
                if (_active)
                {
                    try { Disconnect(); }
                    catch (Exception cleanupError) { throw new AggregateException("Item text update and cleanup both failed.", error, cleanupError); }
                }
                ExceptionDispatchInfo.Capture(error).Throw();
            }
            finally { _transferring = false; _pending = false; _pendingText = false; }
        }

        private bool IsEntryCurrent(Entry entry) => _active && entry.Active && _entries.Contains(entry) &&
            _target is { IsDisposed: false } target && target.IsCollectionBindingCurrent(this);

        internal bool TryGetValue(ListItem item, out TItem value)
        {
            ArgumentNullException.ThrowIfNull(item);
            VerifyThread();
            value = default!;
            ListBox? target = _target;
            if (!_active || target is null || !target.IsCollectionBindingCurrent(this)) return false;
            foreach (Entry entry in _entries)
            {
                if (!ReferenceEquals(entry.Item, item) || !entry.Active || !target.IsBoundItemCurrent(this, item)) continue;
                value = entry.Value;
                return true;
            }
            return false;
        }

        internal ListItem? FindItem(TItem value)
        {
            if (!_active || _target is not { } target) return null;
            foreach (Entry entry in _entries)
                if (ItemIdentity.Same(entry.Value, value) && target.IsBoundItemCurrent(this, entry.Item))
                    return entry.Item;
            return null;
        }

        private void RefreshText(Entry entry)
        {
            if (!IsEntryCurrent(entry)) return;
            TItem value = entry.Value;
            if (_template is { } template && _primaryField is { } primaryField && _projectValues is { } projectValues)
            {
                IReadOnlyDictionary<string, string> projected = projectValues(value) ??
                    throw new InvalidOperationException("The template value projector returned null.");
                IReadOnlyList<CompiledTemplateValueTarget> values = template.ValidateValues(projected);
                string text = GetPrimaryText(values, primaryField);
                if (!IsEntryCurrent(entry)) return;
                if (_pending) { _pendingText = true; return; }
                ListBox? target = _target;
                if (target is null || !IsCurrent(target)) return;
                if (!target.TryGetBoundTemplateContent(this, entry.Item, out UiInstance? content) || content is null)
                {
                    entry.PendingValues = values;
                    entry.Item.Text = text;
                    return;
                }

                Label[] labels = CompiledUiTemplate.ResolveTargets(content, values);
                bool IsCurrentTemplateRow() => IsEntryCurrent(entry) && !_pending &&
                    target.TryGetBoundTemplateContent(this, entry.Item, out UiInstance? currentContent) &&
                    ReferenceEquals(content, currentContent);
                if (!IsCurrentTemplateRow())
                {
                    if (_active && _pending) _pendingText = true;
                    return;
                }
                entry.Item.Text = text;
                bool complete = CompiledUiTemplate.ApplyValidatedValues(content, values, labels, primaryField, IsCurrentTemplateRow);
                if (!complete && _active && _pending) _pendingText = true;
                entry.PendingValues = null;
                return;
            }
            if (_getText is null) return;
            string itemText = _getText(value) ?? throw new InvalidOperationException("The item text getter returned null.");
            if (!IsEntryCurrent(entry) || _pending) return;
            entry.Item.Text = itemText;
        }

        private void RefreshCurrentTexts()
        {
            if (_pending) return;
            _pendingText = false;
            foreach (Entry entry in _entries.ToArray())
            {
                if (!_active) return;
                RefreshText(entry);
                if (_pending) { _pendingText = true; return; }
            }
        }

        private List<Exception>? RetireEntries(IReadOnlyList<Entry> entries)
        {
            foreach (Entry entry in entries)
            {
                entry.Active = false;
                entry.PendingValues = null;
            }
            List<Exception>? errors = null;
            foreach (Entry entry in entries)
            {
                if (entry.Value is not INotifyPropertyChanged item || entry.Changed is not { } handler || !entry.SubscriptionAttempted) continue;
                if (entry.SubscriptionInProgress) { entry.DeferredUnsubscribe = true; continue; }
                entry.SubscriptionAttempted = false;
                try { item.PropertyChanged -= handler; }
                catch (Exception error) { (errors ??= []).Add(error); }
                entry.Changed = null;
            }
            return errors;
        }

        private static void ThrowCleanupErrors(List<Exception>? errors, string message)
        {
            if (errors is { Count: 1 }) ExceptionDispatchInfo.Capture(errors[0]).Throw();
            if (errors is { Count: > 1 }) throw new AggregateException(message, errors);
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

        internal void DisposeAndClearItems()
        {
            VerifyThread();
            Disconnect(clearItems: true);
        }

        private void Disconnect() => Disconnect(clearItems: false);

        private void Disconnect(bool clearItems)
        {
            if (!_active) return;
            _active = false;
            Action? disconnected = Disconnected;
            Disconnected = null;
            List<Exception>? errors = null;
            try { disconnected?.Invoke(); }
            catch (Exception error) { (errors ??= []).Add(error); }
            ListBox? target = _target;
            INotifyCollectionChanged? notifications = _notifications;
            NotifyCollectionChangedEventHandler? changed = _changed;
            IDisposable? disposal = _targetDisposal;
            bool release = _reserved;
            bool deferUnsubscribe = _subscriptionAttempted && _subscriptionInProgress;
            if (deferUnsubscribe) _deferredUnsubscribe = true;
            bool unsubscribe = _subscriptionAttempted && !deferUnsubscribe;
            _target = null; _notifications = null; _changed = null; _targetDisposal = null; _createItem = null; _getText = null;
            _template = null; _primaryField = null; _primaryLabelIds = null; _projectValues = null;
            _reserved = false; _subscriptionAttempted = false; _source = null;
            Entry[] entries = [.. _entries]; _entries = [];
            try { disposal?.Dispose(); } catch (Exception error) { (errors ??= []).Add(error); }
            if (unsubscribe && notifications is not null && changed is not null)
                try { notifications.CollectionChanged -= changed; } catch (Exception error) { (errors ??= []).Add(error); }
            if (RetireEntries(entries) is { } itemErrors) errors = errors is null ? itemErrors : [.. errors, .. itemErrors];
            if (target is not null && release)
            {
                bool clearOwnedItems = clearItems && target.IsCollectionBindingCurrent(this);
                try
                {
                    target.ReleaseCollectionBinding(this);
                    if (clearOwnedItems && !target.IsDisposed) target.ClearItems();
                }
                catch (Exception error) { (errors ??= []).Add(error); }
            }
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

/// <summary>Owns a compiled ListBox template binding and resolves currently published rows to their source items.</summary>
public sealed class ListBoxBinding<TItem> : IDisposable
{
    private readonly int _threadId = Environment.CurrentManagedThreadId;
    private readonly ListBox _target;
    private UiBinding.ListBoxCollectionBinding<TItem>? _binding;
    internal event Action? Disconnected;

    internal ListBoxBinding(ListBox target, UiBinding.ListBoxCollectionBinding<TItem> binding)
    {
        _target = target;
        _binding = binding;
    }

    internal ListBox Target => _target;
    internal ListItem? FindItem(TItem value) => _binding?.FindItem(value);

    internal void VerifyUsable()
    {
        VerifyThread();
        ObjectDisposedException.ThrowIf(_target.IsDisposed, this);
        ObjectDisposedException.ThrowIf(_binding is null, this);
    }

    internal void OnUnderlyingDisconnect()
    {
        _binding = null;
        Action? disconnected = Disconnected;
        Disconnected = null;
        disconnected?.Invoke();
    }

    /// <summary>Gets the source item represented by a ListItem that is still published by this binding.</summary>
    /// <param name="item">The ListItem whose source model is requested.</param>
    /// <param name="value">The source model when the ListItem belongs to the current published snapshot.</param>
    /// <returns><see langword="true"/> if the ListItem is currently published by this binding.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="item"/> is null.</exception>
    public bool TryGetValue(ListItem item, out TItem value)
    {
        ArgumentNullException.ThrowIfNull(item);
        UiBinding.ListBoxCollectionBinding<TItem>? binding = _binding;
        if (binding is null)
        {
            value = default!;
            return false;
        }
        return binding.TryGetValue(item, out value);
    }

    /// <summary>Removes source and item subscriptions while leaving the displayed rows in the ListBox.</summary>
    public void Dispose()
    {
        VerifyThread();
        UiBinding.ListBoxCollectionBinding<TItem>? binding = _binding;
        binding?.Dispose();
    }

    /// <summary>Disconnects the binding and clears its rows if it still owns the ListBox collection.</summary>
    public void DisposeAndClearItems()
    {
        VerifyThread();
        if (_target.IsDisposed) return;
        _binding?.DisposeAndClearItems();
    }

    private void VerifyThread()
    {
        if (Environment.CurrentManagedThreadId != _threadId)
            throw new InvalidOperationException("The ListBox binding must be used on its creating thread.");
    }
}

/// <summary>Owns one typed binding and supports explicit source replacement.</summary>
/// <remarks>All operations run on the creating thread. A refused replacement leaves the current draft binding in place; after an accepted replacement starts, the old binding is retired first, and a failed new setup is left disconnected rather than restoring the old source.</remarks>
public sealed class UiBindingAttachment<TSource> : IDisposable where TSource : class
{
    private readonly int _threadId = Environment.CurrentManagedThreadId;
    private Func<TSource, Func<bool>, IDisposable>? _connect;
    private readonly Func<IDisposable, bool>? _refuseReplacement;
    private TSource? _source;
    private IDisposable? _current;
    private long _generation;
    private bool _disposed, _replacing;

    internal UiBindingAttachment(TSource source, Func<TSource, Func<bool>, IDisposable> connect,
        Func<IDisposable, bool>? refuseReplacement = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        _connect = connect ?? throw new ArgumentNullException(nameof(connect));
        _refuseReplacement = refuseReplacement;
        _source = source;
        long generation = _generation;
        _current = _connect(source, () => IsCurrent(generation));
    }

    /// <summary>Gets the current draft token when this attachment owns a staged text binding.</summary>
    public UiTextDraftBinding? Draft
    {
        get
        {
            VerifyUsable();
            return _current as UiTextDraftBinding;
        }
    }

    /// <summary>Replaces the bound source, refusing a dirty staged draft before retiring the current binding.</summary>
    /// <param name="source">The source to bind after the current binding is retired.</param>
    /// <returns>False when a dirty draft refuses replacement or a replacement is already in progress; true when the supplied source is current.</returns>
    /// <remarks>Once replacement begins, the old binding is disposed first. If the new binding's setup fails, the exception propagates and the old source is not restored.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is null.</exception>
    /// <exception cref="InvalidOperationException">Called from a thread other than the creating thread.</exception>
    /// <exception cref="ObjectDisposedException">The attachment has been disposed.</exception>
    public bool TryReplaceSource(TSource source)
    {
        VerifyUsable();
        ArgumentNullException.ThrowIfNull(source);
        if (_replacing) return false;
        if (_current is not null && ReferenceEquals(_source, source)) return true;
        if (_current is { } current && _refuseReplacement?.Invoke(current) == true) return false;

        long generation = unchecked(++_generation);
        _replacing = true;
        IDisposable? old = _current;
        _current = null;
        _source = source;
        try
        {
            old?.Dispose();
            EnsureCurrent(generation);
            IDisposable next = (_connect ?? throw new ObjectDisposedException(nameof(UiBindingAttachment<TSource>)))(source, () => IsCurrent(generation));
            if (!IsCurrent(generation))
            {
                try { next.Dispose(); }
                catch (Exception cleanupError)
                {
                    throw new AggregateException("Binding replacement was cancelled and cleanup failed.",
                        new ObjectDisposedException(nameof(UiBindingAttachment<TSource>)), cleanupError);
                }
                EnsureCurrent(generation);
            }
            _current = next;
            return true;
        }
        finally
        {
            if (_generation == generation) _replacing = false;
        }
    }

    /// <summary>Disposes the current binding and prevents later source replacement.</summary>
    /// <exception cref="InvalidOperationException">Called from a thread other than the creating thread.</exception>
    public void Dispose()
    {
        VerifyThread();
        if (_disposed) return;
        _disposed = true;
        unchecked { _generation++; }
        _source = null;
        _connect = null;
        IDisposable? current = _current;
        _current = null;
        current?.Dispose();
    }

    private bool IsCurrent(long generation) => !_disposed && generation == _generation;

    private void EnsureCurrent(long generation)
    {
        if (!IsCurrent(generation)) throw new ObjectDisposedException(nameof(UiBindingAttachment<TSource>));
    }

    private void VerifyUsable()
    {
        VerifyThread();
        if (_disposed) throw new ObjectDisposedException(nameof(UiBindingAttachment<TSource>));
    }

    private void VerifyThread()
    {
        if (Environment.CurrentManagedThreadId != _threadId)
            throw new InvalidOperationException("A binding attachment can only be accessed from its creating UI thread.");
    }
}
