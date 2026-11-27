using System.Reflection;
using System.Runtime.ExceptionServices;
using Gubb.Controls;
using Gubb.Compilation;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Hosting;

/// <summary>A form-owned action and optional per-opening state queries for an authored menu command.</summary>
public sealed record UiMenuCommand(Action<UiWindow> Invoke,
    Func<UiWindow, bool>? IsEnabled = null, Func<UiWindow, bool>? IsChecked = null)
{
    public Action<UiWindow> Invoke { get; } = Invoke ?? throw new ArgumentNullException(nameof(Invoke));
}

/// <summary>A single-use host for one compiled UI resource and its window.</summary>
public abstract class UiForm
{
    private readonly string _resourceName;
    private readonly UiWindowOptions _options;
    private int _useStarted;
    private int _runThread;
    private bool _runFinished;
    private bool _contentRetired;
    private UiRoot? _root;
    private PreparedUi? _preparedUi;
    private readonly List<IDisposable> _ownedResources = [];
    private readonly HashSet<IDisposable> _ownedResourceSet = new(ReferenceEqualityComparer.Instance);

    protected UiForm(string resourceName, UiWindowOptions options)
    {
        _resourceName = string.IsNullOrWhiteSpace(resourceName)
            ? throw new ArgumentException("A compiled UI resource name is required.", nameof(resourceName))
            : resourceName;
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    protected virtual void OnLoad(UiWindow window) { }

    protected virtual IReadOnlyList<CompiledComponentRegistration> GetCompiledComponents() =>
        Array.Empty<CompiledComponentRegistration>();

    protected virtual IReadOnlyDictionary<string, UiMenuCommand> GetMenuCommands() =>
        new Dictionary<string, UiMenuCommand>(StringComparer.Ordinal);

    protected virtual IReadOnlyDictionary<string, EventHandler> GetEventHandlers() =>
        new Dictionary<string, EventHandler>(StringComparer.Ordinal);

    protected T GetControl<T>(string id) where T : UiElement
    {
        if (Environment.CurrentManagedThreadId != _runThread)
            throw new InvalidOperationException("Form controls are owner-thread-only.");
        if (_runFinished) throw new InvalidOperationException("Form execution has finished.");
        ArgumentNullException.ThrowIfNull(id);
        PreparedUi prepared = _preparedUi ?? throw new InvalidOperationException("The form UI has not been prepared.");
        return prepared.Instance.Find<T>(id) ??
            throw new InvalidOperationException($"No control with id '{id}' has type {typeof(T).Name}.");
    }

    protected UiInstance Instance
    {
        get
        {
            VerifyFormAccess();
            return (_preparedUi ?? throw new InvalidOperationException("The form UI has not been prepared.")).Instance;
        }
    }

    protected T Own<T>(T resource) where T : IDisposable
    {
        ArgumentNullException.ThrowIfNull(resource);
        VerifyFormAccess();
        IDisposable owned = resource;
        if (_ownedResourceSet.Add(owned)) _ownedResources.Add(owned);
        return resource;
    }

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

    internal void RetireAfterWindow() => RetirePreparedContent();

    private void OnWindowInitialised(UiWindow window)
    {
        RegisterAuthoredMenuBar(window);
        Control? initialFocusTarget = _preparedUi?.InitialFocusTarget;
        long initialAttachment = initialFocusTarget?.AttachmentVersion ?? 0;
        OnLoad(window);
        if (initialFocusTarget is { IsDisposed: false, IsAttached: true } &&
            initialFocusTarget.AttachmentVersion == initialAttachment)
            window.ArmAuthoredAutofocus(initialFocusTarget, initialAttachment);
    }

    private void PrepareContent()
    {
        Assembly assembly = GetType().Assembly;
        using Stream resource = assembly.GetManifestResourceStream(_resourceName) ??
            throw new InvalidOperationException($"Embedded UI resource '{_resourceName}' was not found in {assembly.GetName().Name}.");
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault();
        IReadOnlyList<CompiledComponentRegistration> suppliedComponents = GetCompiledComponents() ??
            throw new InvalidOperationException($"Form '{GetType().Name}' returned a null compiled component registration list.");
        CompiledComponentRegistration[] componentRegistrations = suppliedComponents.Count == 0
            ? Array.Empty<CompiledComponentRegistration>()
            : suppliedComponents.ToArray();
        List<StyleSheet>? componentStyleSheets = null;
        foreach (CompiledComponentRegistration registration in componentRegistrations)
        {
            if (registration is null)
                throw new InvalidOperationException($"Form '{GetType().Name}' returned a null compiled component registration.");
            try { registry.RegisterComponent(registration); }
            catch (ArgumentException error)
            {
                throw new InvalidOperationException($"Form '{GetType().Name}' has a duplicate compiled component key '{registration.Key}'.", error);
            }
            (componentStyleSheets ??= []).AddRange(registration.DefaultStyleSheets);
        }
        CompiledUiDescription description = CompiledUiCodec.Read(resource, registry);
        IReadOnlyDictionary<string, EventHandler> suppliedEventHandlers = GetEventHandlers() ??
            throw new InvalidOperationException($"Form '{GetType().Name}' returned a null event handler map.");
        Dictionary<string, EventHandler> eventHandlerSnapshot = CompiledUiLoader.SnapshotHostedEventHandlers(suppliedEventHandlers);
        var root = new UiRoot();
        _root = root;
        try
        {
            _preparedUi = CompiledUiLoader.PrepareHostedForRoot(root, description, static () => new UiFileBrowser(), registry,
                eventHandlerSnapshot);
        }
        catch (InvalidDataException error) when (error.Message.Contains("component key", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"Form '{GetType().Name}' could not prepare resource '{_resourceName}': {error.Message}", error);
        }
        root.Add(_preparedUi.Instance);
        root.SetStyleSheets(componentStyleSheets is null
            ? [_preparedUi.StyleSheet]
            : componentStyleSheets.Append(_preparedUi.StyleSheet).ToArray());
    }

    private void RegisterAuthoredMenuBar(UiWindow window)
    {
        PreparedUi prepared = _preparedUi ?? throw new InvalidOperationException("The form UI has not been prepared.");
        IReadOnlyList<AuthoredMenuBinding> authoredMenus = prepared.AuthoredMenus;
        if (authoredMenus.Count != 0)
        {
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
                foreach (AuthoredMenuAction action in EnumerateActions(definition.Items))
                    if (!commands.ContainsKey(action.CommandKey))
                        throw new InvalidOperationException($"Form '{GetType().Name}' is missing menu command handler '{action.CommandKey}'.");
                entries.Add(new UiMenuBarEntry(header, () => AuthoredMenuProjection.CreateItems(definition.Items,
                    action => MakeAction(action, window, commands))));
            }
            window.RegisterMenuBar(entries);
        }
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
