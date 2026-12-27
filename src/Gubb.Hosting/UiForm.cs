using System.Reflection;
using System.Runtime.ExceptionServices;
using Gubb.Controls;
using Gubb.Compilation;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Hosting;

/// <summary>A form-owned action and optional per-opening state queries for an authored menu command.</summary>
/// <param name="Invoke">The action run when the command is selected.</param>
/// <param name="IsEnabled">Optional query for whether the command is enabled at menu-open time.</param>
/// <param name="IsChecked">Optional query for whether the command is checked at menu-open time.</param>
public sealed record UiMenuCommand(Action<UiWindow> Invoke,
    Func<UiWindow, bool>? IsEnabled = null, Func<UiWindow, bool>? IsChecked = null)
{
    /// <summary>Gets the action invoked when the authored menu command is selected.</summary>
    public Action<UiWindow> Invoke { get; } = Invoke ?? throw new ArgumentNullException(nameof(Invoke));
}

/// <summary>A command's presentation and action captured for one authored menu opening.</summary>
/// <param name="Invoke">The action for this opening, or null when the command is absent.</param>
/// <param name="Caption">Optional caption replacing the authored command caption.</param>
/// <param name="IsPresent">Whether the authored command appears in this opening.</param>
/// <param name="IsEnabled">Whether the displayed command can be invoked.</param>
/// <param name="IsChecked">Whether the command displays as checked.</param>
public sealed record UiResolvedMenuCommand(Action<UiWindow>? Invoke, string? Caption = null,
    bool IsPresent = true, bool IsEnabled = true, bool IsChecked = false);

/// <summary>A single-use host for compiled or C#-created UI content and its window.</summary>
/// <remarks>A form prepares and owns its own root and registered resources, then retires them after its window detaches. A window opened with <see cref="UiContext.OpenWindow(UiContent, UiWindowOptions)"/> instead borrows the application's root.</remarks>
public abstract class UiForm
{
    private readonly string? _resourceName;
    private readonly Func<UiInstance>? _createContent;
    private readonly StyleSheet[]? _styleSheets;
    private readonly UiWindowOptions _options;
    private int _useStarted;
    private int _runThread;
    private bool _runFinished;
    private bool _contentRetired;
    private UiRoot? _root;
    private PreparedUi? _preparedUi;
    private OwnerModalFormSession? _ownerModalFormSession;
    private readonly List<IDisposable> _ownedResources = [];
    private readonly HashSet<IDisposable> _ownedResourceSet = new(ReferenceEqualityComparer.Instance);

    /// <summary>Initialises a single-use form backed by an embedded compiled UI resource.</summary>
    /// <param name="resourceName">Manifest resource name in the derived form's assembly.</param>
    /// <param name="options">Window title, dimensions, frame and optional owner.</param>
    protected UiForm(string resourceName, UiWindowOptions options)
    {
        _resourceName = string.IsNullOrWhiteSpace(resourceName)
            ? throw new ArgumentException("A compiled UI resource name is required.", nameof(resourceName))
            : resourceName;
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    /// <summary>Initialises a single-use form whose UI tree is created in C#.</summary>
    /// <param name="options">Window title, dimensions, frame and optional owner.</param>
    /// <param name="createContent">Creates and returns a live, detached UI instance on the form's owner thread.</param>
    /// <param name="styleSheets">Application style sheets, applied in the supplied cascade order.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentException">A style sheet is null.</exception>
    /// <remarks>The factory transfers ownership of its returned detached instance to the form. If construction fails before it returns, the factory remains responsible for any partial tree.</remarks>
    protected UiForm(UiWindowOptions options, Func<UiInstance> createContent, params StyleSheet[] styleSheets)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(createContent);
        ArgumentNullException.ThrowIfNull(styleSheets);
        if (styleSheets.Any(static styleSheet => styleSheet is null))
            throw new ArgumentException("Style sheets cannot contain null.", nameof(styleSheets));

        _options = options;
        _createContent = createContent;
        _styleSheets = styleSheets.ToArray();
    }

    /// <summary>Runs on the window owner thread after the form content and any authored menu are connected, before authored initial focus is applied.</summary>
    /// <param name="window">The opened window that owns this form's prepared content.</param>
    /// <remarks>An ordinary incomplete await captures the UI context and resumes on the owner thread when <see cref="UiContext.Run"/> is pumping. <c>ConfigureAwait(false)</c> opts out.</remarks>
    protected virtual void OnLoad(UiWindow window) { }

    /// <summary>Requests acceptance when this form is open as an owner-modal dialog.</summary>
    /// <returns>True when the close request was approved; false when it was vetoed.</returns>
    protected bool RequestAccept() => CurrentOwnerModalFormSession().RequestClose(UiFormDialogOutcome.Accepted);

    /// <summary>Requests cancellation when this form is open as an owner-modal dialog.</summary>
    /// <returns>True when the close request was approved; false when it was vetoed.</returns>
    protected bool RequestCancel() => CurrentOwnerModalFormSession().RequestClose(UiFormDialogOutcome.Cancelled);

    /// <summary>Supplies compiled component registrations used while this form's resource is loaded.</summary>
    /// <returns>The component registrations; the default is an empty list.</returns>
    protected virtual IReadOnlyList<CompiledComponentRegistration> GetCompiledComponents() =>
        Array.Empty<CompiledComponentRegistration>();

    /// <summary>Replaces selected compiled controls before the form resource is read.</summary>
    /// <param name="registry">The default compiled control registry for this form.</param>
    protected virtual void ConfigureCompiledControls(CompiledUiRegistry registry) { }

    /// <summary>Supplies handlers for authored menu command keys.</summary>
    /// <returns>A map keyed by authored command key; the default is empty.</returns>
    protected virtual IReadOnlyDictionary<string, UiMenuCommand> GetMenuCommands() =>
        new Dictionary<string, UiMenuCommand>(StringComparer.Ordinal);

    /// <summary>Gets an optional resolver called once when each authored root menu opens.</summary>
    /// <value>A callback that receives the window and root menu ID and returns a complete resolution for that opening.
    /// A <see langword="null"/> callback uses the handlers from <see cref="GetMenuCommands"/>.</value>
    /// <remarks>Each returned command is captured for that menu opening. A returned map must include every command key
    /// authored in that root menu. A command can be omitted from the display with <see cref="UiResolvedMenuCommand.IsPresent"/>.</remarks>
    protected Func<UiWindow, string, IReadOnlyDictionary<string, UiResolvedMenuCommand>?>? MenuOpeningResolver { get; init; }

    /// <summary>Supplies handlers for event attributes in the compiled resource.</summary>
    /// <returns>A map keyed by event-handler name; the default is empty.</returns>
    protected virtual IReadOnlyDictionary<string, EventHandler> GetEventHandlers() =>
        new Dictionary<string, EventHandler>(StringComparer.Ordinal);

    /// <summary>Finds a prepared control by its exact ID.</summary>
    /// <typeparam name="T">Required element type.</typeparam>
    /// <param name="id">The exact, case-sensitive authored ID.</param>
    /// <returns>The matching element.</returns>
    /// <exception cref="InvalidOperationException">The call is outside the form's owner-thread active lifetime, or the ID/type does not match.</exception>
    /// <example>
    /// <code>
    /// protected override void OnLoad(UiWindow window)
    /// {
    ///     Button save = GetControl&lt;Button&gt;("save");
    ///     save.Click += (_, _) =&gt; Save(GetControl&lt;TextBox&gt;("name").Text);
    /// }
    /// </code>
    /// </example>
    protected T GetControl<T>(string id) where T : UiElement
    {
        if (Environment.CurrentManagedThreadId != _runThread)
            throw new InvalidOperationException("Form controls are owner-thread-only.");
        if (_runFinished) throw new InvalidOperationException("Form execution has finished.");
        ArgumentNullException.ThrowIfNull(id);
        PreparedUi prepared = _preparedUi ?? throw new InvalidOperationException("The form UI has not been prepared.");
        return prepared.Instance.GetControl<T>(id);
    }

    /// <summary>Gets the form's prepared instance while it is active on the owner thread.</summary>
    protected UiInstance Instance
    {
        get
        {
            VerifyFormAccess();
            return (_preparedUi ?? throw new InvalidOperationException("The form UI has not been prepared.")).Instance;
        }
    }

    /// <summary>Registers a disposable resource for release when this form's prepared content retires.</summary>
    /// <typeparam name="T">The resource type.</typeparam>
    /// <param name="resource">The resource to retain; registering the same object twice does not duplicate disposal.</param>
    /// <returns>The supplied resource.</returns>
    protected T Own<T>(T resource) where T : IDisposable
    {
        ArgumentNullException.ThrowIfNull(resource);
        VerifyFormAccess();
        IDisposable owned = resource;
        if (_ownedResourceSet.Add(owned)) _ownedResources.Add(owned);
        return resource;
    }

    /// <summary>Registers owner-thread cleanup for this form's prepared content.</summary>
    /// <param name="cleanup">The cleanup action, invoked when the form's content retires.</param>
    /// <returns>A one-shot handle. Disposing it runs the cleanup immediately; if left active, the form runs it when its content retires.</returns>
    protected IDisposable Own(Action cleanup)
    {
        ArgumentNullException.ThrowIfNull(cleanup);
        VerifyFormAccess();
        var registration = new CleanupRegistration(cleanup, _runThread);
        _ownedResourceSet.Add(registration);
        _ownedResources.Add(registration);
        return registration;
    }

    private void VerifyFormAccess()
    {
        if (Environment.CurrentManagedThreadId != _runThread)
            throw new InvalidOperationException("Form resources are owner-thread-only.");
        if (_runFinished || _contentRetired)
            throw new InvalidOperationException("Form execution has finished.");
        if (_preparedUi is null)
            throw new InvalidOperationException("The form UI has not been prepared.");
    }

    internal void Run(Func<UiContext> createContext)
    {
        ArgumentNullException.ThrowIfNull(createContext);
        UiWindowOptions.ValidateMinimumContentSize(_options);
        BeginUse();

        UiContext? context = null;
        Exception? failure = null;
        try
        {
            PrepareContent();
            context = createContext() ?? throw new InvalidOperationException("The context factory returned null.");
            var open = context.OpenWindowForFormRaw(UiContent.Automatic(_root!), _options, this, OnWindowInitialised);
            failure = Combine(failure, open.Failure);
            if (open.Window is not null)
                failure = Combine(failure, context.RunForForm());
        }
        catch (Exception error)
        {
            failure = Combine(failure, ReferenceEquals(error, context?.CapturedFailure) ? null : error);
        }

        if (context is not null)
        {
            try { failure = Combine(failure, context.DisposeForForm()); }
            catch (Exception cleanupError) { failure = Combine(failure, cleanupError); }
            failure = Combine(failure, context.CapturedFailure);
        }

        if (context?.IsRetained != true && _root is { OwnerThreadId: null })
        {
            try { RetirePreparedContent(); }
            catch (Exception cleanupError) { failure = Combine(failure, cleanupError); }
        }
        _runFinished = true;

        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    internal UiWindow OpenSecondary(UiWindow initiator)
    {
        ArgumentNullException.ThrowIfNull(initiator);
        UiContext context = initiator.Context;
        context.ValidateFormOpen(initiator, _options);
        EnsureNotStarted();
        BeginUse();

        try
        {
            PrepareContent();
            return context.OpenWindowForForm(UiContent.Automatic(_root!), _options, this, OnWindowInitialised);
        }
        catch (Exception primary)
        {
            Exception? failure = primary;
            if (!context.IsRetained && _root is { OwnerThreadId: null })
            {
                try { RetirePreparedContent(); }
                catch (Exception cleanupError) { failure = Combine(failure, cleanupError); }
            }
            else if (_root is null) _runFinished = true;
            ExceptionDispatchInfo.Capture(failure!).Throw();
            throw;
        }
    }

    internal UiWindowOptions Options => _options;

    internal void ValidateOwnerModalOpen(UiWindow owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (_options.Owner is not null && !ReferenceEquals(_options.Owner, owner))
            throw new ArgumentException("The form's configured owner must be the window opening it as owner-modal.", nameof(owner));
        owner.Context.ValidateFormOpen(owner, _options with { Owner = owner });
        owner.ValidateOwnerModalFrame(_options.Frame);
        EnsureNotStarted();
    }

    internal UiWindow OpenOwnerModal(UiWindow owner, OwnerModalFormSession session, Action<UiWindow> onInitialised)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(onInitialised);
        ValidateOwnerModalOpen(owner);
        UiContext context = owner.Context;
        BeginUse();
        _ownerModalFormSession = session;
        try
        {
            PrepareContent();
            return context.OpenWindowForOwnerModalForm(UiContent.Automatic(_root!),
                _options with { Owner = owner }, this, session, onInitialised);
        }
        catch (Exception primary)
        {
            Exception? failure = primary;
            if (!context.IsRetained && _root is { OwnerThreadId: null })
            {
                try { RetirePreparedContent(); }
                catch (Exception cleanupError) { failure = Combine(failure, cleanupError); }
            }
            else if (_root is null) _runFinished = true;
            _ownerModalFormSession = null;
            ExceptionDispatchInfo.Capture(failure!).Throw();
            throw;
        }
    }

    internal void InitialiseOwnerModalWindow(UiWindow window) => OnWindowInitialised(window);

    internal void RetireAfterWindow() => RetirePreparedContent();

    private void OnWindowInitialised(UiWindow window)
    {
        RegisterAuthoredMenuBar(window);
        if (_preparedUi?.DefaultButton is { } defaultButton)
            Own(window.RegisterDefaultButton(defaultButton));
        if (_preparedUi?.CancelButton is { } cancelButton)
            Own(window.RegisterCancelButton(cancelButton));
        UiElement? initialFocusTarget = _preparedUi?.InitialFocusTarget;
        long initialAttachment = initialFocusTarget?.AttachmentVersion ?? 0;
        OnLoad(window);
        if (window.ClosedCleanlyDuringOpening) return;
        if (initialFocusTarget is { IsDisposed: false } &&
            initialFocusTarget.OwnerThreadId == Environment.CurrentManagedThreadId &&
            initialFocusTarget.AttachmentVersion == initialAttachment)
            window.ArmAuthoredAutofocus(initialFocusTarget, initialAttachment);
    }

    private void PrepareContent()
    {
        var root = new UiRoot();
        _root = root;
        StyleSheet[] styleSheets;

        if (_createContent is { } createContent)
            styleSheets = PrepareCodeContent(createContent);
        else
            styleSheets = PrepareCompiledContent(root);

        root.AddChild((_preparedUi ?? throw new InvalidOperationException("The form UI was not prepared.")).Instance);
        root.SetStyleSheets(styleSheets);
    }

    private StyleSheet[] PrepareCompiledContent(UiRoot root)
    {
        Assembly assembly = GetType().Assembly;
        string resourceName = _resourceName ?? throw new InvalidOperationException("A compiled UI resource name is required.");
        using Stream resource = assembly.GetManifestResourceStream(resourceName) ??
            throw new InvalidOperationException($"Embedded UI resource '{resourceName}' was not found in {assembly.GetName().Name}.");
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault();
        ConfigureCompiledControls(registry);
        registry.ValidateControlFactoryType("filebrowser", typeof(UiFileBrowser));
        IReadOnlyList<CompiledComponentRegistration> suppliedComponents = GetCompiledComponents() ??
            throw new InvalidOperationException($"Form '{GetType().Name}' returned a null compiled component registration list.");
        foreach (CompiledComponentRegistration registration in suppliedComponents)
        {
            if (registration is null)
                throw new InvalidOperationException($"Form '{GetType().Name}' returned a null compiled component registration.");
            try { registry.RegisterComponent(registration); }
            catch (ArgumentException error)
            {
                throw new InvalidOperationException($"Form '{GetType().Name}' has a duplicate compiled component key '{registration.Key}'.", error);
            }
        }
        StyleSheet[] componentStyleSheets = registry.Components.Values
            .SelectMany(registration => registration.DefaultStyleSheets)
            .ToArray();
        CompiledUiDescription description = CompiledUiCodec.ReadForHostedForm(resource, registry,
            GetType().Name, resourceName);
        LoadTemplateResources(assembly, description, registry, resourceName);
        StyleSheet[] templateStyleSheets = registry.Templates.Values.Concat(registry.TemplateResources.Values).Distinct()
            .Select(template => template.StyleSheet)
            .ToArray();
        IReadOnlyDictionary<string, EventHandler> suppliedEventHandlers = GetEventHandlers() ??
            throw new InvalidOperationException($"Form '{GetType().Name}' returned a null event handler map.");
        Dictionary<string, EventHandler> eventHandlerSnapshot = CompiledUiLoader.SnapshotEventHandlers(suppliedEventHandlers);
        _preparedUi = CompiledUiLoader.PrepareHostedForRoot(root, description, CreateHostedFileBrowser, registry,
            eventHandlerSnapshot, GetType().Name, resourceName);
        return componentStyleSheets.Concat(templateStyleSheets).Append(_preparedUi.StyleSheet).ToArray();
    }

    private StyleSheet[] PrepareCodeContent(Func<UiInstance> createContent)
    {
        UiInstance instance = createContent() ??
            throw new InvalidOperationException("A code-built form factory returned null.");
        instance.VerifyOwnerThread();
        if (instance.OwnerThreadId.HasValue || instance.Parent is not null)
            throw new InvalidOperationException("A code-built form factory must return a live, detached UI instance.");

        _preparedUi = new PreparedUi(instance, new StyleSheet([]), initialFocusTarget: null);
        return _styleSheets!;
    }

    private void LoadTemplateResources(Assembly assembly, CompiledUiDescription description,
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
            using Stream templateResource = assembly.GetManifestResourceStream(resourceName) ??
                throw new InvalidOperationException($"Compiled UI resource '{formResourceName}' references missing compiled template resource '{resourceName}' in {assembly.GetName().Name}.");
            CompiledUiDescription templateDescription;
            CompiledUiTemplate template;
            try
            {
                templateDescription = CompiledUiCodec.Read(templateResource, registry);
                template = CompiledUiLoader.LoadTemplate(templateDescription, registry);
            }
            catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException)
            {
                throw new InvalidDataException($"Compiled UI resource '{formResourceName}' references invalid compiled template resource '{resourceName}': {error.Message}", error);
            }
            registry.RegisterTemplateResource(resourceName, template);
        }
    }

    internal static UiElement CreateHostedFileBrowser(Func<UiElement>? selectedFactory)
    {
        UiElement? candidate = selectedFactory is null ? new UiFileBrowser() : selectedFactory();
        if (candidate is null)
            throw new InvalidOperationException("A compiled FileBrowser factory returned null.");
        if (candidate is UiFileBrowser) return candidate;

        var failure = new InvalidOperationException("A compiled FileBrowser factory must create a UiFileBrowser or subclass.");
        if (candidate.IsDisposed || candidate.OwnerThreadId.HasValue || candidate.Parent is not null) throw failure;
        try { candidate.Dispose(); }
        catch (Exception cleanupError)
        {
            throw new AggregateException("The compiled FileBrowser factory returned an incompatible element and cleanup failed.",
                failure, cleanupError);
        }
        throw failure;
    }

    private void RegisterAuthoredMenuBar(UiWindow window)
    {
        PreparedUi prepared = _preparedUi ?? throw new InvalidOperationException("The form UI has not been prepared.");
        IReadOnlyList<AuthoredMenuBinding> authoredMenus = prepared.AuthoredMenus;
        if (authoredMenus.Count != 0)
        {
            Func<UiWindow, string, IReadOnlyDictionary<string, UiResolvedMenuCommand>?>? resolver = MenuOpeningResolver;
            IReadOnlyDictionary<string, UiMenuCommand> supplied = GetMenuCommands() ??
                throw new InvalidOperationException($"Form '{GetType().Name}' returned a null menu command map.");
            var commands = new Dictionary<string, UiMenuCommand>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, UiMenuCommand> pair in supplied)
            {
                if (!AuthoredMenuModel.IsValidCommandKey(pair.Key) || pair.Value is null || !commands.TryAdd(pair.Key, pair.Value))
                    throw new InvalidOperationException($"Form '{GetType().Name}' has an invalid or duplicate menu command key '{pair.Key}'.");
            }

            var entries = new List<UiMenuBarEntry>(authoredMenus.Count);
            foreach (AuthoredMenuBinding menu in authoredMenus)
            {
                Button header = menu.Header;
                AuthoredMenuHeader definition = menu.Model.Headers.Single();
                if (!string.Equals(header.Id, definition.Id, StringComparison.Ordinal))
                    throw new InvalidOperationException($"Form '{GetType().Name}' menu metadata does not match header '{header.Id}'.");
                if (resolver is null)
                {
                    foreach (AuthoredMenuAction action in EnumerateActions(definition.Items))
                        if (!commands.ContainsKey(action.CommandKey))
                            throw new InvalidOperationException($"Form '{GetType().Name}' is missing menu command handler '{action.CommandKey}'.");
                    entries.Add(new UiMenuBarEntry(header, () => AuthoredMenuProjection.CreateItems(definition.Items,
                        action => MakeAction(action, window, commands))));
                }
                else
                {
                    entries.Add(new UiMenuBarEntry(header, () => CreateResolvedMenuItems(
                        definition, resolver(window, definition.Id), window, commands)));
                }
            }
            window.RegisterMenuBar(entries);
        }
    }

    private IReadOnlyList<UiMenuItem> CreateResolvedMenuItems(AuthoredMenuHeader definition,
        IReadOnlyDictionary<string, UiResolvedMenuCommand>? supplied, UiWindow window,
        IReadOnlyDictionary<string, UiMenuCommand> legacyCommands)
    {
        AuthoredMenuAction[] authoredActions = EnumerateActions(definition.Items).ToArray();
        var authoredKeys = new HashSet<string>(authoredActions.Select(action => action.CommandKey), StringComparer.Ordinal);
        if (supplied is null)
        {
            foreach (string key in authoredKeys)
                if (!legacyCommands.ContainsKey(key))
                    throw new InvalidOperationException($"Form '{GetType().Name}' is missing menu command handler '{key}'.");
            return AuthoredMenuProjection.CreateItems(definition.Items,
                action => MakeAction(action, window, legacyCommands));
        }

        var snapshot = new Dictionary<string, UiResolvedMenuCommand>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, UiResolvedMenuCommand> pair in supplied)
        {
            if (!AuthoredMenuModel.IsValidCommandKey(pair.Key) || pair.Value is null || !snapshot.TryAdd(pair.Key, pair.Value))
                throw new InvalidOperationException($"Form '{GetType().Name}' returned an invalid or duplicate resolved menu command key '{pair.Key}'.");
            if (!authoredKeys.Contains(pair.Key))
                throw new InvalidOperationException($"Form '{GetType().Name}' returned menu command '{pair.Key}' outside root '{definition.Id}'.");
            if (pair.Value.Caption is not null)
            {
                try { AuthoredMenuModel.ValidateLabel(pair.Value.Caption, "resolved command"); }
                catch (InvalidDataException error)
                {
                    throw new InvalidOperationException($"Form '{GetType().Name}' returned an invalid caption for menu command '{pair.Key}'.", error);
                }
            }
            if (pair.Value.IsPresent && pair.Value.Invoke is null)
                throw new InvalidOperationException($"Form '{GetType().Name}' returned a present menu command '{pair.Key}' without an action.");
        }

        foreach (string key in authoredKeys)
            if (!snapshot.ContainsKey(key))
                throw new InvalidOperationException($"Form '{GetType().Name}' did not resolve authored menu command '{key}' for root '{definition.Id}'.");

        return AuthoredMenuProjection.CreateResolvedItems(definition.Items, action =>
        {
            UiResolvedMenuCommand command = snapshot[action.CommandKey];
            if (!command.IsPresent) return null;
            return new UiMenuAction(command.Caption ?? action.Label, command.IsEnabled,
                () => command.Invoke!(window)) { IsChecked = command.IsChecked };
        });
    }

    private static IEnumerable<AuthoredMenuAction> EnumerateActions(IEnumerable<AuthoredMenuItem> items)
    {
        foreach (AuthoredMenuItem item in items)
            if (item is AuthoredMenuAction action) yield return action;
            else if (item is AuthoredMenuSubmenu submenu)
                foreach (AuthoredMenuAction nested in EnumerateActions(submenu.Items)) yield return nested;
    }

    private static UiMenuAction MakeAction(AuthoredMenuAction action, UiWindow window,
        IReadOnlyDictionary<string, UiMenuCommand> commands)
    {
        UiMenuCommand command = commands[action.CommandKey];
        return new UiMenuAction(action.Label, command.IsEnabled?.Invoke(window) ?? true,
            () => command.Invoke(window)) { IsChecked = command.IsChecked?.Invoke(window) ?? false };
    }

    private void BeginUse()
    {
        EnsureNotStarted();
        if (Interlocked.CompareExchange(ref _useStarted, 1, 0) != 0)
            throw new InvalidOperationException("A form can only be used once.");
        _runThread = Environment.CurrentManagedThreadId;
    }

    private OwnerModalFormSession CurrentOwnerModalFormSession() => _ownerModalFormSession ??
        throw new InvalidOperationException("This form is not open as an owner-modal dialog.");

    private void EnsureNotStarted()
    {
        if (Volatile.Read(ref _useStarted) != 0)
            throw new InvalidOperationException("A form can only be used once.");
    }

    private void RetirePreparedContent()
    {
        if (_contentRetired) return;
        UiRoot? root = _root;
        if (root?.OwnerThreadId is not null)
            throw new InvalidOperationException("Form content cannot be retired while its root is attached to a host.");

        _contentRetired = true;
        _runFinished = true;
        Exception? failure = null;
        while (_ownedResources.Count != 0)
        {
            int last = _ownedResources.Count - 1;
            IDisposable resource = _ownedResources[last];
            _ownedResources.RemoveAt(last);
            _ownedResourceSet.Remove(resource);
            try { resource.Dispose(); }
            catch (Exception error) { failure = Combine(failure, error); }
        }
        try { _preparedUi?.Dispose(); }
        catch (Exception error) { failure = Combine(failure, error); }
        try { root?.Dispose(); }
        catch (Exception error) { failure = Combine(failure, error); }
        _preparedUi = null;
        _root = null;
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static Exception? Combine(Exception? primary, Exception? cleanup) => primary is null
        ? cleanup
        : cleanup is null || ReferenceEquals(primary, cleanup) ? primary
        : new AggregateException("Form execution and context cleanup both failed.", primary, cleanup);

    private sealed class CleanupRegistration(Action cleanup, int ownerThreadId) : IDisposable
    {
        private Action? _cleanup = cleanup;

        public void Dispose()
        {
            if (Volatile.Read(ref _cleanup) is null) return;
            if (Environment.CurrentManagedThreadId != ownerThreadId)
                throw new InvalidOperationException("Form resources are owner-thread-only.");
            Interlocked.Exchange(ref _cleanup, null)?.Invoke();
        }
    }
}
