using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Gubb.Controls;
using Gubb.Ui;

namespace Gubb.Compilation;

public static partial class CompiledUiLoader
{
    /// <summary>Loads an embedded compiled UI resource and prepares a fresh, unattached tree.</summary>
    /// <param name="resourceName">The exact, case-sensitive manifest resource name, such as <c>Forms/Customers.gubb</c>.</param>
    /// <param name="handlers">Application callbacks keyed by the handler names in compiled event bindings.</param>
    /// <param name="registry">The registrations used to resolve compiled controls, properties and styles; defaults to Gubb's built-in registry.</param>
    /// <param name="assembly">The assembly containing the resource. Defaults to the managed entry assembly.</param>
    /// <returns>The prepared tree, reusable style sheet and owned instance container. Dispose it when the tree is no longer used.</returns>
    /// <exception cref="ArgumentException"><paramref name="resourceName"/> is null, empty or whitespace.</exception>
    /// <exception cref="InvalidOperationException">The resource or its assembly is unavailable, a factory returns a stale or incompatible element, or radio buttons require an owner root. For radio groups use <c>PrepareForRoot</c>.</exception>
    /// <exception cref="InvalidDataException">The compiled resource or one of its referenced resources is invalid, or a required handler is missing.</exception>
    public static PreparedUi Prepare(string resourceName,
        IReadOnlyDictionary<string, EventHandler>? handlers = null, CompiledUiRegistry? registry = null,
        Assembly? assembly = null)
        => PrepareEmbedded(null, resourceName, handlers, registry, assembly);

    /// <summary>Loads an embedded compiled UI resource and prepares it for radio-button groups owned by <paramref name="owner"/>.</summary>
    /// <param name="owner">A live, unattached root used to own compiled radio-button groups. The prepared tree remains unattached.</param>
    /// <param name="resourceName">The exact, case-sensitive manifest resource name, such as <c>Forms/Customers.gubb</c>.</param>
    /// <param name="handlers">Application callbacks keyed by the handler names in compiled event bindings.</param>
    /// <param name="registry">The registrations used to resolve compiled controls, properties and styles; defaults to Gubb's built-in registry.</param>
    /// <param name="assembly">The assembly containing the resource. Defaults to the managed entry assembly.</param>
    /// <returns>The prepared tree and its reusable style sheet. Dispose it when the tree is no longer used. This method does not attach the tree to <paramref name="owner"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="owner"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="resourceName"/> is null, empty or whitespace.</exception>
    /// <exception cref="ObjectDisposedException"><paramref name="owner"/> has been disposed.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="owner"/> is attached, the resource or its assembly is unavailable, a factory returns a stale or incompatible element, or a radio group uses a non-built-in factory.</exception>
    /// <exception cref="InvalidDataException">The compiled resource or one of its referenced resources is invalid, or a required handler is missing.</exception>
    public static PreparedUi PrepareForRoot(UiRoot owner, string resourceName,
        IReadOnlyDictionary<string, EventHandler>? handlers = null, CompiledUiRegistry? registry = null,
        Assembly? assembly = null)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ValidateRootOwner(owner);
        return PrepareEmbedded(owner, resourceName, handlers, registry, assembly);
    }

    private static PreparedUi PrepareEmbedded(UiRoot? owner, string resourceName,
        IReadOnlyDictionary<string, EventHandler>? handlers, CompiledUiRegistry? registry, Assembly? assembly)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceName);
        assembly ??= Assembly.GetEntryAssembly() ??
            throw new InvalidOperationException(
                "No managed entry assembly is available. Supply the assembly containing the compiled UI resource, for example assembly: typeof(MyForm).Assembly.");

        bool knownDefaultRegistry = registry is null;
        registry = registry?.ForEmbeddedView() ?? CompiledUiRegistry.CreateDefault();
        CompiledUiDescription description = ReadView(assembly, resourceName, registry);
        return PrepareCore(owner, description, handlers, registry, hostedFileBrowserFactory: null,
            knownDefaultRegistry: knownDefaultRegistry);
    }

    /// <summary>Creates an embedded view using the resource and typed binding supplied by its generated helper.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static IUiEditBinding CreateIn<TModel>(UiElement parent, Assembly assembly, string resourceName,
        TModel model, Func<UiInstance, TModel, IUiEditBinding> bind,
        IReadOnlyDictionary<string, EventHandler>? handlers = null, CompiledUiRegistry? registry = null)
    {
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(assembly);
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceName);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(bind);
        parent.VerifyOwnerThread();

        registry = registry?.ForEmbeddedView() ?? CompiledUiRegistry.CreateDefault();
        CompiledUiDescription description = ReadView(assembly, resourceName, registry);
        var definition = new ViewDefinition(description, registry, handlers, resourceName);
        BoundView view = definition.Prepare(model, bind);
        view.AddTo(parent);
        return view;
    }

    internal static CompiledUiDescription ReadView(Assembly assembly, string resourceName, CompiledUiRegistry registry)
    {
        CompiledUiDescription description;
        try
        {
            using Stream resource = assembly.GetManifestResourceStream(resourceName) ??
                throw new InvalidOperationException($"Embedded UI resource '{resourceName}' was not found in {assembly.GetName().Name}.");
            description = CompiledUiCodec.Read(resource, registry);
        }
        catch (InvalidDataException error)
        {
            throw new InvalidDataException($"Invalid compiled view '{resourceName}': {error.Message}", error);
        }

        LoadViewResources(assembly, description, registry, resourceName);
        return description;
    }

    internal static void LoadViewResources(Assembly assembly, CompiledUiDescription description,
        CompiledUiRegistry registry, string formResourceName)
    {
        var ancestors = new HashSet<string>(StringComparer.Ordinal) { formResourceName };
        Resolve(description, formResourceName);

        void Resolve(CompiledUiDescription view, string name)
        {
            LoadTemplateResources(assembly, view, registry, name);
            foreach (var property in view.Nodes.SelectMany(node => node.Properties).Where(item => item.Key == "card-resource"))
            {
                string child = (string)property.Value.Value!;
                if (registry.CardResources.ContainsKey(child)) continue;
                if (!ancestors.Add(child))
                    throw new InvalidDataException($"Cyclic card reference from '{name}' to '{child}'.");

                using Stream stream = assembly.GetManifestResourceStream(child) ??
                    throw new InvalidDataException($"View '{name}' references missing card '{child}' in {assembly.GetName().Name}.");
                var card = CompiledUiCodec.Read(stream, registry);
                Resolve(card, child);
                registry.CardResources.Add(child, card);
                ancestors.Remove(child);
            }
        }
    }

    private static void LoadTemplateResources(Assembly assembly, CompiledUiDescription description,
        CompiledUiRegistry registry, string formResourceName)
    {
        string[] resourceNames = description.Nodes
            .SelectMany(node => node.Properties)
            .Where(property => property.Key is "item-template-resource" or "component-resource")
            .Select(property => (string)property.Value.Value!)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        foreach (string resourceName in resourceNames)
        {
            if (registry.TemplateResources.ContainsKey(resourceName)) continue;
            using Stream templateResource = assembly.GetManifestResourceStream(resourceName) ??
                throw new InvalidOperationException($"Compiled UI resource '{formResourceName}' references missing compiled template resource '{resourceName}' in {assembly.GetName().Name}.");
            CompiledUiTemplate template;
            try
            {
                CompiledUiDescription templateDescription = CompiledUiCodec.Read(templateResource, registry);
                template = LoadTemplate(templateDescription, registry);
            }
            catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException)
            {
                throw new InvalidDataException($"Compiled UI resource '{formResourceName}' references invalid compiled template resource '{resourceName}': {error.Message}", error);
            }
            registry.RegisterTemplateResource(resourceName, template);
        }
    }

    internal sealed class ViewDefinition
    {
        private readonly CompiledUiDescription _description;
        private readonly CompiledUiRegistry _registry;
        private readonly Dictionary<string, EventHandler> _handlers;
        private readonly string _name;
        private Gubb.Styling.StyleSheet? _styleSheet;

        internal ViewDefinition(CompiledUiDescription description, CompiledUiRegistry registry,
            IReadOnlyDictionary<string, EventHandler>? handlers, string name)
        {
            _description = description;
            _registry = registry;
            _handlers = SnapshotEventHandlers(handlers);
            _name = name;
        }

        internal BoundView Prepare<TModel>(TModel model, Func<UiInstance, TModel, IDisposable> bind)
        {
            PreparedUi prepared;
            try
            {
                prepared = PrepareCore(null, _description, handlers: null, _registry, hostedFileBrowserFactory: null,
                    handlerSnapshot: _handlers, preparedStyleSheet: _styleSheet);
                _styleSheet ??= prepared.StyleSheet;
            }
            catch (Exception error) when (error is InvalidDataException or InvalidOperationException)
            {
                throw new InvalidOperationException($"Cannot prepare view '{_name}': {error.Message}", error);
            }

            var view = new BoundView(prepared.TakeInstance());
            try
            {
                if (prepared.AuthoredMenus.Count != 0 || prepared.InitialFocusTarget is not null ||
                    prepared.DefaultButton is not null || prepared.CancelButton is not null)
                    throw new InvalidOperationException(
                        $"View '{_name}' declares a menu, autofocus or a default or Cancel button. Put window behaviour on the owning form.");

                if (prepared.StyleSheet.Rules.Count != 0)
                    view.Instance.SetComponentStyleSheetsCore([prepared.StyleSheet]);
                view.Connect(bind(view.Instance, model));
                return view;
            }
            catch (Exception error)
            {
                view.RollBack(error);
                throw;
            }
        }
    }
}

internal sealed class BoundView : IUiEditBinding, IGeneratedEditReadiness
{
    private readonly int _thread = Environment.CurrentManagedThreadId;
    private UiElement? _parent;
    private UiInstance? _instance;
    private IDisposable? _binding;
    private IDisposable? _retiring;

    internal BoundView(UiInstance instance)
    {
        _instance = instance;
        instance.IsOwnedView = true;
    }

    internal UiInstance Instance => _instance ?? throw new ObjectDisposedException(nameof(BoundView));

    internal bool BelongsTo(UiElement parent) => ReferenceEquals(_instance?.Parent, parent);

    internal void Connect(IDisposable binding)
    {
        _binding = binding ?? throw new InvalidOperationException("A view binding must return a lifetime.");
        if (Instance.IsDisposed || Instance.OwnerThreadId.HasValue || Instance.Parent is not null)
            throw new InvalidOperationException("The view changed ownership during binding.");
        _retiring = Instance.RegisterBeforeDisposeCallback(() => Release(disposeTree: false));
    }

    internal void AddTo(UiElement parent, int? index = null)
    {
        UiInstance instance = Instance;
        _parent = parent;
        try
        {
            if (index is int position)
                parent.InsertChild(position, instance);
            else
                parent.AddChild(instance);
            if (instance.IsDisposed || !ReferenceEquals(instance.Parent, parent))
                throw new InvalidOperationException("The view changed ownership during insertion.");
        }
        catch (Exception error)
        {
            RollBack(error);
            throw;
        }
    }

    private IUiEditBinding? Edits
    {
        get
        {
            VerifyThread();
            ObjectDisposedException.ThrowIf(_instance is null, this);
            return _binding as IUiEditBinding;
        }
    }

    public bool HasPendingEdits => Edits?.HasPendingEdits ?? false;

    public bool IsReady => _instance is not null && (_binding is not IGeneratedEditReadiness readiness || readiness.IsReady);

    public bool TryCommitEdits([NotNullWhen(false)] out UiEditError? error)
    {
        if (Edits is { } edits)
            return edits.TryCommitEdits(out error);
        error = null;
        return true;
    }

    internal void RollBack(Exception error)
    {
        try { Dispose(); }
        catch (Exception cleanupError)
        {
            throw new AggregateException("View creation and cleanup both failed.", error, cleanupError);
        }
    }

    private void VerifyThread()
    {
        if (_thread != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("Access the bound view on its creating UI thread.");
    }

    public void Dispose() => Release(disposeTree: true);

    private void Release(bool disposeTree)
    {
        if (_instance is not { } instance) return;
        VerifyThread();

        UiElement? parent = _parent;
        IDisposable? binding = _binding;
        _instance = null;
        _parent = null;
        _binding = null;
        _retiring?.Dispose();
        _retiring = null;

        Exception? bindingError = null;
        try { binding?.Dispose(); }
        catch (Exception error) { bindingError = error; }

        // Both insertion notifications and disconnection can move the view to another owner.
        if (disposeTree && !instance.IsDisposed &&
            (instance.Parent is null ? !instance.OwnerThreadId.HasValue : ReferenceEquals(instance.Parent, parent)))
        {
            try { instance.Dispose(); }
            catch (Exception error) when (bindingError is not null)
            {
                throw new AggregateException("The view binding and its controls both failed to retire.", bindingError, error);
            }
        }
        if (bindingError is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(bindingError);
    }
}
