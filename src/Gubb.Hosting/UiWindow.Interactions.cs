using Gubb.Controls;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Hosting;

/// <summary>Base data for an item displayed by a Gubb context or menu-bar menu.</summary>
/// <param name="Label">The caption displayed for the item.</param>
/// <param name="Enabled">Whether the item can be selected.</param>
public abstract record UiMenuItem(string Label, bool Enabled);
/// <summary>An invokable menu item, optionally shown with a checked mark.</summary>
/// <param name="Label">The item caption.</param>
/// <param name="Enabled">Whether the item can be selected.</param>
/// <param name="Invoke">The action called after the item is selected.</param>
public sealed record UiMenuAction(string Label, bool Enabled, Action Invoke) : UiMenuItem(Label, Enabled)
{
    /// <summary>Gets or sets whether the item is displayed as checked.</summary>
    public bool IsChecked { get; init; }

    /// <summary>Gets or sets whether the item reserves a checkbox when it is unchecked.</summary>
    /// <remarks>A checked item always displays its checkbox, even when this property is false. The menu does not toggle the value automatically.</remarks>
    public bool IsCheckable { get; init; }
}
/// <summary>A non-interactive separator between menu items.</summary>
public sealed record UiMenuSeparator() : UiMenuItem(string.Empty, false);
/// <summary>A menu item whose child items open as a submenu.</summary>
/// <param name="Label">The submenu caption.</param>
/// <param name="Enabled">Whether the submenu can be opened.</param>
/// <param name="Items">The submenu's ordered actions and separators.</param>
public sealed record UiSubmenu(string Label, bool Enabled, IReadOnlyList<UiMenuItem> Items) : UiMenuItem(Label, Enabled);
/// <summary>Associates a menu-bar header button with the items produced for its menu.</summary>
/// <param name="Header">A live ordinary button in the window content tree.</param>
/// <param name="Items">A provider called when this header's menu opens.</param>
public sealed record UiMenuBarEntry(Button Header, Func<IReadOnlyList<UiMenuItem>> Items);

/// <summary>Owns a standard menu registration anchored to a control inside a composite.</summary>
public sealed class UiAnchoredMenuRegistration : IDisposable
{
    private UiWindow? _window;
    private UiWindow.ContentMenuRegistration? _registration;

    internal UiAnchoredMenuRegistration(UiWindow window, UiWindow.ContentMenuRegistration registration) =>
        (_window, _registration) = (window, registration);

    /// <summary>Requests the registered menu while its primary control owns keyboard focus.</summary>
    /// <returns><see langword="true"/> when the standard Gubb menu opened, otherwise <see langword="false"/> when the
    /// registration is no longer current or the menu cannot open.</returns>
    /// <exception cref="InvalidOperationException">The call is not on the owning window thread.</exception>
    public bool TryOpenFromKeyboard()
    {
        UiWindow? window = _window;
        UiWindow.ContentMenuRegistration? registration = _registration;
        return window is not null && registration is not null &&
            window.TryOpenAnchoredMenuFromKeyboard(registration);
    }

    internal void Invalidate()
    {
        _window = null;
        _registration = null;
    }

    /// <summary>Removes this registration and its input-focus relationship.</summary>
    public void Dispose() => _registration?.Dispose();
}

public sealed partial class UiWindow
{
    private readonly Dictionary<UiElement, ContentMenuRegistration> _contentMenuRegistrations = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<ToolBar, ToolBarOverflowRegistration> _toolBarOverflowRegistrations = new(ReferenceEqualityComparer.Instance);
    private (ContentMenuRegistration Registration, double X, double Y)? _pendingPointerMenuOpen;
    private long _contentMenuRegistrationId;
    private ContentMenuOpening? _activeContentMenuOpening;
    private ContextMenuSession? _menuSession;
    private ContextMenuSession? _menuBarSession => _menuBarRegistrationToken?.Session;
    private ContextMenuSession? _menuBarOpenSession => _menuBarRegistrationToken?.OpenSession;
    private bool HasPendingMenuBarOpen => _menuBarRegistrationToken?.HasPendingOpen == true;
    private bool _menuBarRegistrationAlive;
    private long _menuBarRegistrationId;
    private MenuRegistration? _menuBarRegistrationToken;
    private ClipboardAvailabilityScope? _clipboardAvailabilityScope;
    private FormActionRegistration? _defaultButtonRegistration;
    private FormActionRegistration? _cancelButtonRegistration;
    private bool _formEnterReleaseDebt;
    private bool _formEnterCharacterDebt;
    private bool _formEscapeReleaseDebt;

    private sealed record ClipboardAvailabilityScope(ControlCoordinator Coordinator, ContextMenuSession Session,
        Control? ReturnFocus, long AttachmentVersion, long OperationSerial, long RegistrationId,
        bool MenuBar, long OpenGeneration, ContentMenuOpening? ContentOpening = null);

    private sealed class ToolBarOverflowRegistration(ToolBar toolbar, Button more)
    {
        internal ToolBar Toolbar { get; } = toolbar;
        internal Button More { get; } = more;
        internal ContentMenuRegistration? Registration { get; set; }
        internal EventHandler? Click { get; set; }
        internal Action<Button, long, bool>? ClickDispatched { get; set; }
        internal OverflowMenuItem[]? OpenItems { get; set; }
    }

    private readonly record struct OverflowMenuItem(Button Button, string Caption, bool Enabled);

    internal sealed record ContentMenuOpening(ContentMenuRegistration Registration, UiElement Target,
        ContentMenuRegistration.PathStamp[] Path, UiElement Source,
        (Control? Control, long AttachmentVersion) OriginalFocus,
        long FocusRevision, long InputRevision, long InteractionGeneration, bool Keyboard,
        double PointerX, double PointerY, long Generation, ContextMenuSession Session)
    {
        internal bool IsCurrentIdentity(UiWindow window) =>
            window._state == UiWindowState.Open && !window._interactionsStopped &&
            ReferenceEquals(window._activeContentMenuOpening, this) && ReferenceEquals(window._menuSession, Session) &&
            ReferenceEquals(Session.Target, Target) && Session.TargetRegistrationId == Registration.RegistrationId &&
            Registration.IsCurrent(window) && !Target.IsDisposed && window.BelongsToContent(Target) &&
            Registration.IsCurrentSource(Source, Keyboard) &&
            ContentMenuRegistration.IsCurrentPath(Path) && ReferenceEquals(Path[^1].Node, Target) && !Source.IsDisposed;

        internal bool IsCurrent(UiWindow window)
        {
            ControlCoordinator? coordinator = window._coordinator;
            if (coordinator is null || !IsCurrentIdentity(window)) return false;
            var focus = coordinator.CaptureKeyboardFocus();
            if (!ReferenceEquals(focus.Control, OriginalFocus.Control) ||
                focus.AttachmentVersion != OriginalFocus.AttachmentVersion ||
                focus.FocusRevision != FocusRevision || focus.InputRevision != InputRevision ||
                coordinator.InteractionGeneration != InteractionGeneration) return false;
            if (Keyboard) return ReferenceEquals(Source, focus.Control) && IsCurrentIdentity(window);
            if (!coordinator.TryGetActualElementHitPlacement(PointerX, PointerY,
                    out UiElement? hit, out _, out _, out _) || !ReferenceEquals(hit, Source) ||
                !IsCurrentIdentity(window)) return false;
            var focusAfterHit = coordinator.CaptureKeyboardFocus();
            return ReferenceEquals(focusAfterHit.Control, OriginalFocus.Control) &&
                focusAfterHit.AttachmentVersion == OriginalFocus.AttachmentVersion &&
                focusAfterHit.FocusRevision == FocusRevision && focusAfterHit.InputRevision == InputRevision &&
                coordinator.InteractionGeneration == InteractionGeneration;
        }

        internal IReadOnlyList<UiMenuItem>? GetActions(UiWindow window) =>
            IsCurrent(window) ? Registration.Actions() : null;

        internal bool Retire(UiWindow window)
        {
            if (!ReferenceEquals(window._activeContentMenuOpening, this)) return false;
            window._activeContentMenuOpening = null;
            return true;
        }
    }

    private long _contentMenuOpeningGeneration;

    private sealed record MenuBarActivationSnapshot(long DispatchId, long OperationSerial, Button Header, long RegistrationId, long Attachment,
        Control? Focus, long FocusAttachment, long FocusRevision, long InputRevision, long InteractionGeneration, long GeometryRevision,
        (Control? Control, long AttachmentVersion)? OriginalReturnFocus = null);
    private long _interactionGeometryRevision;
    private bool _interactionsStopped;
    private bool IsMenuBarModeActive => _menuBarRegistrationToken?.IsModeActive == true;

    /// <summary>Registers context-menu actions for a control in this window.</summary>
    /// <param name="target">A live control in the window's content tree.</param>
    /// <param name="actions">A provider called when the context menu opens.</param>
    /// <returns>A registration token; disposing it removes this menu.</returns>
    public IDisposable RegisterContextMenu(Control target, Func<IReadOnlyList<UiMenuAction>> actions)
    {
        ArgumentNullException.ThrowIfNull(actions);
        return RegisterContextMenu((UiElement)target, () => actions() is { } items ? items.Cast<UiMenuItem>().ToArray() : null!);
    }

    /// <summary>Registers context-menu actions for an element, including a composite container.</summary>
    /// <param name="target">A live element in the window's content tree.</param>
    /// <param name="actions">A provider called when the context menu opens.</param>
    /// <returns>A registration token; disposing it removes this menu.</returns>
    public IDisposable RegisterContextMenu(UiElement target, Func<IReadOnlyList<UiMenuAction>> actions)
    {
        ArgumentNullException.ThrowIfNull(actions);
        return RegisterContextMenu(target, () => actions() is { } items ? items.Cast<UiMenuItem>().ToArray() : null!);
    }

    /// <summary>Registers the button invoked by an otherwise unhandled plain Enter key.</summary>
    /// <param name="button">A live button in this window's content tree.</param>
    /// <returns>A token that removes the registration when disposed.</returns>
    public IDisposable RegisterDefaultButton(Button button) => RegisterFormAction(button, cancel: false);

    /// <summary>Registers the button invoked by an otherwise unhandled plain Escape key.</summary>
    /// <param name="button">A live button in this window's content tree.</param>
    /// <returns>A token that removes the registration when disposed.</returns>
    public IDisposable RegisterCancelButton(Button button) => RegisterFormAction(button, cancel: true);

    private IDisposable RegisterFormAction(Button button, bool cancel)
    {
        ArgumentNullException.ThrowIfNull(button);
        VerifyOpen();
        if (button.IsDisposed || button.OwnerThreadId != _ownerThread ||
            !BelongsToContent(button))
            throw new ArgumentException("The form-action button must be a live control in this window's content tree.", nameof(button));
        if (cancel ? _cancelButtonRegistration is not null : _defaultButtonRegistration is not null)
            throw new InvalidOperationException(cancel
                ? "This window already has a cancel button."
                : "This window already has a default button.");
        var registration = new FormActionRegistration(this, button, cancel);
        if (cancel) _cancelButtonRegistration = registration;
        else _defaultButtonRegistration = registration;
        RefreshFormDefaultCue();
        return registration;
    }

    private bool IsCurrentFormAction(FormActionRegistration registration) =>
        _state == UiWindowState.Open && !_interactionsStopped && !registration.Button.IsDisposed &&
        registration.Button.OwnerThreadId == _ownerThread && BelongsToContent(registration.Button) &&
        ReferenceEquals(registration.IsCancel ? _cancelButtonRegistration : _defaultButtonRegistration, registration);

    private bool IsEligibleFormAction(FormActionRegistration? registration, ControlCoordinator coordinator)
    {
        if (registration is null || !IsCurrentFormAction(registration)) return false;
        if (!coordinator.HasHostViewportForOwner) return false;

        Button button = registration.Button;
        return coordinator.TryDescribe(button, out ButtonDescription description) && description.IsEnabled &&
            coordinator.TryGetDisplayPlacement(button, out _, out _);
    }

    private void RefreshFormDefaultCue()
    {
        FormActionRegistration? registration = _defaultButtonRegistration;
        if (registration is null) return;
        Button button = registration.Button;
        ControlCoordinator? coordinator = _coordinator;
        bool showCue = coordinator is not null && IsEligibleFormAction(registration, coordinator);
        if (showCue)
        {
            Control? focused = coordinator!.CaptureKeyboardFocus().Control;
            showCue = !ReferenceEquals(focused, button) &&
                (focused is not Button focusedButton || !focusedButton.IsOrdinaryFormActionCandidate);
        }
        if (!button.IsDisposed) button.SetFrameworkDefaultActionCue(showCue);
    }

    private bool InvokeFormAction(FormActionRegistration? registration, bool characterFollows)
    {
        if (_coordinator is not { } coordinator || registration is null) return false;
        Button button = registration!.Button;
        long attachment = button.AttachmentVersion;
        if (!IsEligibleFormAction(registration, coordinator) || button.AttachmentVersion != attachment ||
            !TryInvoke(button, () => button.AttachmentVersion == attachment && IsCurrentFormAction(registration))) return false;
        RecordFormActionKeyDebt(registration.IsCancel, characterFollows);
        RefreshFormDefaultCue();
        return true;
    }

    private void RecordFormActionKeyDebt(bool cancel, bool characterFollows)
    {
        if (IsOwnerModalInputBlocked) return;

        if (cancel) _formEscapeReleaseDebt = true;
        else
        {
            _formEnterReleaseDebt = true;
            _formEnterCharacterDebt |= characterFollows;
        }
    }

    private bool InvokeFocusedOrdinaryButton(Button button, bool characterFollows)
    {
        if (_coordinator is not { } coordinator) return false;
        long attachment = button.AttachmentVersion;
        ControlCoordinator.MenuInputState originalInput = coordinator.CaptureMenuInputState();
        bool OriginalInputCurrent() => coordinator.IsMenuInputStateCurrent(originalInput) &&
            button.AttachmentVersion == attachment && !button.IsDisposed &&
            ReferenceEquals(originalInput.Focus, button) && originalInput.FocusAttachment == attachment;
        if (!originalInput.KeyboardFocused || !ReferenceEquals(originalInput.Focus, button) ||
            originalInput.FocusAttachment != attachment || !button.IsOrdinaryFormActionCandidate ||
            !coordinator.TryDescribe(button, out ButtonDescription description) || !description.IsEnabled ||
            !coordinator.TryGetDisplayPlacement(button, out _, out _) || !OriginalInputCurrent()) return false;
        if (!TryInvoke(button, () => _state == UiWindowState.Open && !button.IsDisposed &&
            OriginalInputCurrent() && button.IsAttached && ReferenceEquals(coordinator, _coordinator) &&
            button.IsOrdinaryFormActionCandidate && OriginalInputCurrent())) return false;
        RecordFormActionKeyDebt(cancel: false, characterFollows);
        RefreshFormDefaultCue();
        return true;
    }

    internal bool TryHandleDefaultButtonEnter(bool repeat, bool characterFollows)
    {
        if (_formEnterReleaseDebt) return true;
        if (repeat || _state != UiWindowState.Open || _interactionsStopped || _coordinator is not { } coordinator) return false;
        Control? focused = coordinator.CaptureKeyboardFocus().Control;
        if (coordinator.HasTextFocus) return false;
        if (focused is Button focusedButton && focusedButton.IsOrdinaryFormActionCandidate)
            return InvokeFocusedOrdinaryButton(focusedButton, characterFollows);
        return InvokeFormAction(_defaultButtonRegistration, characterFollows);
    }

    internal void ClearFormActionKeyDebts() =>
        _formEnterReleaseDebt = _formEnterCharacterDebt = _formEscapeReleaseDebt = false;

    internal bool TryHandleDefaultButtonAfterTextEnter(bool eligible) => eligible &&
        InvokeFormAction(_defaultButtonRegistration, characterFollows: false);

    internal bool TryHandleCancelButtonEscape(bool repeat)
    {
        if (_formEscapeReleaseDebt) return true;
        return repeat || _cancelButtonRegistration is null ? false : InvokeFormAction(_cancelButtonRegistration, characterFollows: false);
    }

    internal bool ConsumeFormActionKeyRelease(MenuKeyInput key)
    {
        bool debt = key switch
        {
            MenuKeyInput.Enter => _formEnterReleaseDebt,
            MenuKeyInput.Escape => _formEscapeReleaseDebt,
            _ => false
        };
        if (key == MenuKeyInput.Enter) _formEnterReleaseDebt = _formEnterCharacterDebt = false;
        else if (key == MenuKeyInput.Escape) _formEscapeReleaseDebt = false;
        return debt;
    }

    internal bool ConsumeFormActionCharacter(char value)
    {
        if (!_formEnterCharacterDebt || value is not ('\r' or '\n')) return false;
        _formEnterCharacterDebt = false;
        return true;
    }

    /// <summary>Registers menu items for a control in this window's content.</summary>
    /// <param name="target">A live control in the window's content tree.</param>
    /// <param name="actions">A provider called for each opening; returned items are captured for that opening.</param>
    /// <returns>A token that removes the registration when disposed.</returns>
    public IDisposable RegisterContextMenu(Control target, Func<IReadOnlyList<UiMenuItem>> actions)
        => RegisterContextMenu((UiElement)target, actions);

    /// <summary>Registers menu items for an element, including a composite container.</summary>
    /// <param name="target">A live element in the window's content tree.</param>
    /// <param name="actions">A provider called for each opening; returned items are captured for that opening.</param>
    /// <returns>A token that removes the registration when disposed.</returns>
    public IDisposable RegisterContextMenu(UiElement target, Func<IReadOnlyList<UiMenuItem>> actions)
        => RegisterContextMenuCore(target, actions, null);

    private void SynchroniseToolBarOverflowRegistrations(UiNode changedBranch)
    {
        if (_state != UiWindowState.Open || _coordinator is null) return;

        List<ToolBarOverflowRegistration>? obsolete = null;
        foreach (ToolBarOverflowRegistration registration in _toolBarOverflowRegistrations.Values)
        {
            if (IsCurrentToolBarOverflowRegistration(registration)) continue;
            (obsolete ??= []).Add(registration);
        }

        if (obsolete is not null)
            foreach (ToolBarOverflowRegistration registration in obsolete)
                RetireToolBarOverflowRegistration(registration);

        if (changedBranch is not UiElement changedElement) return;
        foreach (ToolBar toolbar in UiNode.EnumerateAllElements(changedElement).OfType<ToolBar>())
        {
            if (!toolbar.IsOverflowEnabled || toolbar.OverflowButton is not { IsAttached: true }) continue;
            if (_toolBarOverflowRegistrations.ContainsKey(toolbar)) continue;
            RegisterToolBarOverflow(toolbar);
        }
    }

    private bool IsCurrentToolBarOverflowRegistration(ToolBarOverflowRegistration registration)
    {
        ToolBar toolbar = registration.Toolbar;
        if (toolbar.OwnerThreadId is null) return false;
        if (!toolbar.IsOverflowEnabled) return false;
        if (!ReferenceEquals(toolbar.OverflowButton, registration.More)) return false;
        if (!registration.More.IsAttached) return false;

        for (UiNode? current = toolbar; current is not null; current = current.Parent)
            if (ReferenceEquals(current, Content.Root)) return true;

        return false;
    }

    private void RegisterToolBarOverflow(ToolBar toolbar)
    {
        if (toolbar.OverflowButton is not { } more || !more.IsAttached || _coordinator is null) return;
        if (more.ClickDispatched is not null)
            throw new InvalidOperationException("The ToolBar More button already has a click-dispatch owner.");

        var overflow = new ToolBarOverflowRegistration(toolbar, more);
        EventHandler click = (_, _) =>
        {
            if (_coordinator is not { IsCompletingPointerClick: false } || overflow.Registration is not { } registration) return;
            TryOpenAnchoredMenuFromKeyboard(registration);
        };
        Action<Button, long, bool> clickDispatched = (button, dispatchIdentity, completed) =>
        {
            if (!completed || !ReferenceEquals(button, more) || _coordinator is not { IsCompletingPointerClick: true } coordinator ||
                overflow.Registration is not { } registration || !registration.IsCurrent(this) ||
                coordinator.ObservedPointer is not { } pointer ||
                !coordinator.TryGetActualElementHitPlacement(pointer.X, pointer.Y, out UiElement? hit, out _, out _, out _) ||
                !ReferenceEquals(hit, more)) return;

            _pendingPointerMenuOpen = (registration, pointer.X, pointer.Y);
        };
        overflow.Click = click;
        overflow.ClickDispatched = clickDispatched;
        more.Click += click;
        more.ClickDispatched = clickDispatched;
        try
        {
            overflow.Registration = RegisterContextMenuCore(more, () => SnapshotToolBarOverflowItems(overflow),
                () => ForgetToolBarOverflowRegistration(overflow), explicitOpenOnly: true, primary: more, trigger: more);
            _toolBarOverflowRegistrations.Add(toolbar, overflow);
        }
        catch
        {
            more.Click -= click;
            if (ReferenceEquals(more.ClickDispatched, clickDispatched)) more.ClickDispatched = null;
            throw;
        }
    }

    private IReadOnlyList<UiMenuItem> SnapshotToolBarOverflowItems(ToolBarOverflowRegistration registration)
    {
        ControlCoordinator? coordinator = _coordinator;
        if (coordinator is null || registration.Registration is not { } menuRegistration ||
            !menuRegistration.IsCurrent(this)) return [];
        OverflowMenuItem[] items = CurrentToolBarOverflowItems(registration, coordinator);
        registration.OpenItems = items;
        return items.Select(item => (UiMenuItem)new UiMenuAction(item.Caption, item.Enabled,
            () => InvokeToolBarOverflowItem(registration, item))).ToArray();
    }

    private static OverflowMenuItem[] CurrentToolBarOverflowItems(ToolBarOverflowRegistration registration,
        ControlCoordinator coordinator) => registration.Toolbar.GetOverflowButtons(coordinator.HasPlacementForOwner)
        .Select(button => new OverflowMenuItem(
            button,
            string.IsNullOrWhiteSpace(button.Caption) ? button.SemanticName : button.Caption,
            coordinator.IsEnabledForOwner(button)))
        .ToArray();

    private void InvokeToolBarOverflowItem(ToolBarOverflowRegistration registration, OverflowMenuItem expected)
    {
        ControlCoordinator? coordinator = _coordinator;
        ContentMenuRegistration? menuRegistration = registration.Registration;
        Button button = expected.Button;

        if (_state != UiWindowState.Open || coordinator is null || menuRegistration is null ||
            !menuRegistration.IsCurrent(this) || button.IsDisposed ||
            !ReferenceEquals(button.Parent, registration.Toolbar))
            return;

        OverflowMenuItem? current = CurrentToolBarOverflowItems(registration, coordinator)
            .Where(item => ReferenceEquals(item.Button, button))
            .Select(item => (OverflowMenuItem?)item)
            .SingleOrDefault();

        if (current is not { } item || item != expected ||
            button.StoredDisplay == LayoutDisplay.None ||
            button.StoredVisibility != VisibilityMode.Visible ||
            !coordinator.IsEnabledForOwner(button))
            return;

        button.DispatchClick();
    }

    private void RetireObsoleteToolBarOverflowMenu()
    {
        ContentMenuOpening? opening = _activeContentMenuOpening;
        if (opening is null || _menuSession?.IsModal != true) return;
        ToolBarOverflowRegistration? registration = _toolBarOverflowRegistrations.Values
            .FirstOrDefault(candidate => ReferenceEquals(candidate.Registration, opening.Registration));
        if (registration?.OpenItems is not { } oldItems || _coordinator is not { } coordinator) return;

        OverflowMenuItem[] currentItems = CurrentToolBarOverflowItems(registration, coordinator);
        if (oldItems.SequenceEqual(currentItems)) return;
        DismissMenu(restoreFocus: true);
    }

    private void RetireToolBarOverflowRegistration(ToolBarOverflowRegistration registration)
    {
        registration.Registration?.Dispose();
        ForgetToolBarOverflowRegistration(registration);
    }

    private void ForgetToolBarOverflowRegistration(ToolBarOverflowRegistration registration)
    {
        if (_toolBarOverflowRegistrations.TryGetValue(registration.Toolbar, out ToolBarOverflowRegistration? current) &&
            ReferenceEquals(current, registration)) _toolBarOverflowRegistrations.Remove(registration.Toolbar);
        if (ReferenceEquals(registration.More.ClickDispatched, registration.ClickDispatched))
            registration.More.ClickDispatched = null;
        if (registration.Click is { } click && !registration.More.IsDisposed) registration.More.Click -= click;
        registration.Registration = null;
        registration.OpenItems = null;
    }

    /// <summary>Registers the menu supplied by a split button.</summary>
    /// <param name="button">A live split button in this window's content tree.</param>
    /// <param name="items">A provider called for each arrow or keyboard menu opening.</param>
    /// <returns>A token that removes the menu and makes the arrow unavailable.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="button"/> or <paramref name="items"/> is null.</exception>
    /// <exception cref="ArgumentException">The button is disposed or is not attached to this window.</exception>
    /// <exception cref="InvalidOperationException">The call is not on the window owner thread, or the split button already has a menu or another focus target registered.</exception>
    public IDisposable RegisterSplitButton(SplitButton button, Func<IReadOnlyList<UiMenuItem>> items)
    {
        ArgumentNullException.ThrowIfNull(button);
        ArgumentNullException.ThrowIfNull(items);
        UiAnchoredMenuRegistration? anchored = null;
        EventHandler onRequested = (_, _) => anchored?.TryOpenFromKeyboard();
        anchored = RegisterAnchoredMenuCore(button, button.PrimaryButton, button.ArrowButton, items,
            () => { if (!button.IsDisposed) button.MenuRequested -= onRequested; });
        try
        {
            button.MenuRequested += onRequested;
            return anchored;
        }
        catch
        {
            anchored.Dispose();
            throw;
        }
    }

    /// <summary>Registers a standard Gubb menu opened by a trigger inside a composite control.</summary>
    /// <param name="owner">The live composite that owns the menu registration.</param>
    /// <param name="primary">The button that receives focus and remains the keyboard source.</param>
    /// <param name="trigger">The distinct button used to open and anchor the menu.</param>
    /// <param name="items">A provider called for each opening.</param>
    /// <returns>A registration that can request keyboard opening and removes the trigger's handlers and focus relationship when disposed.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentException">The owner and buttons are not distinct live elements in this window, or either button is not a descendant of the owner.</exception>
    /// <exception cref="InvalidOperationException">The call is not on the window owner thread, the trigger already has a click owner, or its focus target is already registered.</exception>
    public UiAnchoredMenuRegistration RegisterAnchoredMenu(UiElement owner, Button primary, Button trigger,
        Func<IReadOnlyList<UiMenuItem>> items)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(primary);
        ArgumentNullException.ThrowIfNull(trigger);
        ArgumentNullException.ThrowIfNull(items);
        return RegisterAnchoredMenuCore(owner, primary, trigger, items, null);
    }

    private UiAnchoredMenuRegistration RegisterAnchoredMenuCore(UiElement owner, Button primary, Button trigger,
        Func<IReadOnlyList<UiMenuItem>> items, Action? additionalCleanup)
    {
        VerifyOpen();
        bool distinctParts = !ReferenceEquals(primary, trigger) &&
            !ReferenceEquals(owner, primary) && !ReferenceEquals(owner, trigger);
        bool liveOnOwnerThread = !owner.IsDisposed && !primary.IsDisposed && !trigger.IsDisposed &&
            owner.OwnerThreadId == _ownerThread && primary.OwnerThreadId == _ownerThread &&
            trigger.OwnerThreadId == _ownerThread;
        bool inWindowContent = BelongsToContent(owner) && BelongsToContent(primary) && BelongsToContent(trigger);
        bool ownedByComposite = IsDescendantOf(primary, owner) && IsDescendantOf(trigger, owner);
        if (!distinctParts || !liveOnOwnerThread || !inWindowContent || !ownedByComposite)
            throw new ArgumentException("The menu owner, primary and trigger must be distinct live elements in this window's content tree, with both buttons below the owner.");
        if (trigger.ClickDispatching is not null || trigger.ClickDispatched is not null)
            throw new InvalidOperationException("The menu trigger already has a click-dispatch owner.");
        if (!trigger.TryRegisterInputFocusTarget(owner, primary))
            throw new InvalidOperationException("The menu trigger already has a different focus target.");

        ContentMenuRegistration? registration = null;
        UiAnchoredMenuRegistration? publicRegistration = null;
        Action<Button, long, bool> onClickDispatched = (button, dispatchIdentity, completed) =>
        {
            if (!completed || !ReferenceEquals(button, trigger) || registration is null) return;
            ControlCoordinator? coordinator = _coordinator;
            if (!registration.IsCurrent(this) || coordinator is null || !coordinator.IsCompletingPointerClick) return;
            if (coordinator.ObservedPointer is not { } pointer) return;
            if (!coordinator.TryGetActualElementHitPlacement(pointer.X, pointer.Y,
                    out UiElement? hit, out _, out _, out _)) return;
            if (!ReferenceEquals(hit, trigger)) return;

            _pendingPointerMenuOpen = (registration, pointer.X, pointer.Y);
        };

        try
        {
            registration = RegisterContextMenuCore(owner, items,
                () =>
                {
                    if (!trigger.IsDisposed)
                    {
                        if (trigger.ClickDispatched == onClickDispatched) trigger.ClickDispatched = null;
                        trigger.ClearRegisteredInputFocusTarget(owner, primary);
                    }
                    additionalCleanup?.Invoke();
                    publicRegistration?.Invalidate();
                }, explicitOpenOnly: true, primary: primary, trigger: trigger);
            publicRegistration = new(this, registration);
            trigger.ClickDispatched = onClickDispatched;
            return publicRegistration;
        }
        catch
        {
            if (registration is not null) registration.Dispose();
            else trigger.ClearRegisteredInputFocusTarget(owner, primary);
            throw;
        }
    }

    internal bool TryOpenAnchoredMenuFromKeyboard(ContentMenuRegistration registration)
    {
        VerifyInteractionThread();
        if (!registration.IsCurrent(this) || registration.Primary is not { } primary ||
            registration.Trigger is not { } trigger) return false;
        using var operation = EnterOperation();
        return TryOpenContextMenu(keyboard: true, 0, 0, trigger, rememberRightRelease: false,
            selectedRegistration: registration, selectedSource: primary);
    }

    private ContentMenuRegistration RegisterContextMenuCore(UiElement target,
        Func<IReadOnlyList<UiMenuItem>> actions, Action? onInvalidated, bool explicitOpenOnly = false,
        Button? primary = null, Button? trigger = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(actions);
        VerifyOpen();
        if (target.IsDisposed || target.OwnerThreadId != _ownerThread || !BelongsToContent(target))
            throw new ArgumentException("The context-menu target must be a live UI element in this window's content tree.", nameof(target));
        if (_contentMenuRegistrations.ContainsKey(target))
            throw new InvalidOperationException("This UI element already has a context menu.");
        long registrationId = checked(++_contentMenuRegistrationId);
        var registration = new ContentMenuRegistration(this, target, actions, registrationId, onInvalidated,
            explicitOpenOnly, primary, trigger);
        _contentMenuRegistrations.Add(target, registration);
        return registration;
    }

    private static bool IsDescendantOf(UiElement child, UiElement ancestor)
    {
        for (UiNode? current = child.Parent; current is not null; current = current.Parent)
            if (ReferenceEquals(current, ancestor)) return true;
        return false;
    }

    /// <summary>Registers an ordinary application button as this window's menu-bar header.</summary>
    /// <param name="header">A live eligible button in this window's content tree.</param>
    /// <param name="actions">A provider called when the header opens its menu.</param>
    /// <returns>A token that removes the menu-bar registration when disposed.</returns>
    public IDisposable RegisterMenuBar(Button header, Func<IReadOnlyList<UiMenuItem>> actions)
    {
        ArgumentNullException.ThrowIfNull(header);
        ArgumentNullException.ThrowIfNull(actions);
        return RegisterMenuBar([new UiMenuBarEntry(header, actions)]);
    }

    /// <summary>Registers an ordered set of menu-bar headers and their item providers.</summary>
    /// <param name="entries">A non-empty list of distinct live header buttons.</param>
    /// <returns>A token that removes the menu-bar registration when disposed.</returns>
    public IDisposable RegisterMenuBar(IReadOnlyList<UiMenuBarEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        VerifyOpen();
        UiMenuBarEntry[] snapshot = entries.ToArray();
        if (snapshot.Length == 0) throw new ArgumentException("A menu bar must contain at least one header.", nameof(entries));
        var seenHeaders = new HashSet<Button>(ReferenceEqualityComparer.Instance);
        foreach (UiMenuBarEntry? entry in snapshot)
        {
            if (entry is null || entry.Header is null || entry.Items is null)
                throw new ArgumentException("Menu-bar entries require a header and item provider.", nameof(entries));
            Button candidate = entry.Header;
            if (!seenHeaders.Add(candidate)) throw new ArgumentException("Menu-bar headers must be unique by reference.", nameof(entries));
            if (candidate.IsDisposed || candidate.OwnerThreadId != _ownerThread || !BelongsToContent(candidate) ||
                candidate.ClickDispatching is not null || candidate.ClickDispatched is not null ||
                _coordinator?.IsMenuBarHeaderCandidate(candidate) != true)
                throw new ArgumentException("Every menu-bar header must be a live ordinary Button in this window's content tree.", nameof(entries));
        }
        if (_menuBarRegistrationAlive) throw new InvalidOperationException("This window already has a menu-bar header.");
        _menuBarRegistrationAlive = true;
        long registrationId = ++_menuBarRegistrationId;
        if (_coordinator?.SetMenuBarHeaders(snapshot.Select(entry => entry.Header).ToArray(), registrationId) != true)
        {
            _menuBarRegistrationAlive = false;
            throw new ArgumentException("The menu-bar headers could not be registered with this window's coordinator.", nameof(entries));
        }
        var registration = new MenuRegistration(this, registrationId);
        registration.SetMenuBarEntries(snapshot);
        _menuBarRegistrationToken = registration;
        foreach (UiMenuBarEntry entry in snapshot)
        {
            entry.Header.ClickDispatching = registration.OnClickDispatching;
            entry.Header.ClickDispatched = registration.OnClickDispatched;
        }
        return registration;
    }

    /// <summary>Registers menu actions for one menu-bar header.</summary>
    /// <param name="header">A live eligible button in this window's content tree.</param>
    /// <param name="actions">A provider called when the header opens its menu.</param>
    /// <returns>A token that removes the menu-bar registration when disposed.</returns>
    public IDisposable RegisterMenuBar(Button header, Func<IReadOnlyList<UiMenuAction>> actions)
    {
        ArgumentNullException.ThrowIfNull(actions);
        return RegisterMenuBar(header, () => actions() is { } items ? items.Cast<UiMenuItem>().ToArray() : null!);
    }

    private static MenuAction[] SnapshotMenuItems(IReadOnlyList<UiMenuItem>? items)
    {
        if (items is null) return [];
        UiMenuItem[] snapshot = items.ToArray();
        var result = new MenuAction[snapshot.Length];
        for (int i = 0; i < snapshot.Length; i++)
        {
            UiMenuItem? item = snapshot[i];
            switch (item)
            {
                case UiMenuAction { Invoke: not null } action:
                    result[i] = new MenuAction(action.Label, action.Enabled, action.Invoke,
                        IsChecked: action.IsChecked, IsCheckable: action.IsCheckable);
                    break;
                case UiMenuSeparator:
                    result[i] = new MenuAction("", false, null, IsSeparator: true);
                    break;
                case UiSubmenu { Items: not null } submenu:
                    UiMenuItem[] children = submenu.Items.ToArray();
                    if (children.Length == 0 || !children.Any(child => child is UiMenuAction) ||
                        children.Any(child => child is not UiMenuAction { Invoke: not null } and not UiMenuSeparator)) return [];
                    result[i] = new MenuAction(submenu.Label, submenu.Enabled, null,
                        children.Select(child => child switch
                        {
                            UiMenuAction action => new MenuAction(action.Label, action.Enabled, action.Invoke,
                                IsChecked: action.IsChecked, IsCheckable: action.IsCheckable),
                            UiMenuSeparator => new MenuAction("", false, null, IsSeparator: true),
                            _ => throw new InvalidOperationException()
                        }).ToArray());
                    break;
                default:
                    return [];
            }
        }
        return result;
    }

    private MenuAction[] SnapshotMenuItemsForClipboardProvider(
        Func<IReadOnlyList<UiMenuItem>?>? provider, ControlCoordinator? coordinator,
        ContextMenuSession session, (Control? Control, long AttachmentVersion) returnFocus,
        bool menuBar, long registrationId, long openGeneration, ContentMenuOpening? contentOpening = null)
    {
        if (coordinator is null) return SnapshotMenuItems(provider?.Invoke());
        ClipboardAvailabilityScope? prior = _clipboardAvailabilityScope;
        _clipboardAvailabilityScope = new(coordinator, session, returnFocus.Control, returnFocus.AttachmentVersion,
            coordinator.MenuOperationSerial, registrationId, menuBar, openGeneration, contentOpening);
        IReadOnlyList<UiMenuItem>? items;
        try { items = provider?.Invoke(); }
        finally { _clipboardAvailabilityScope = prior; }
        return SnapshotMenuItems(items);
    }

    private bool IsCurrentClipboardAvailabilityScope(ClipboardAvailabilityScope scope)
    {
        if (_state != UiWindowState.Open || _interactionsStopped || !ReferenceEquals(_coordinator, scope.Coordinator) ||
            scope.Coordinator.MenuOperationSerial != scope.OperationSerial) return false;
        return scope.MenuBar
            ? _menuBarRegistrationAlive && _menuBarRegistrationId == scope.RegistrationId &&
                _menuBarRegistrationToken?.OpenGeneration == scope.OpenGeneration && ReferenceEquals(_menuBarSession, scope.Session) &&
                ReferenceEquals(_menuBarRegistrationToken?.CurrentMenuBarHeader, scope.Session.Target)
            : scope.ContentOpening is { } opening && ReferenceEquals(opening.Session, scope.Session) &&
                opening.IsCurrent(this);
    }

    private bool BelongsToContent(UiElement target)
    {
        for (UiNode? current = target; current is not null; current = current.Parent)
            if (ReferenceEquals(current, Content.Root)) return true;
        return false;
    }

    /// <summary>Gets the current semantic role, name, enabled state and invocation eligibility for a button in this window.</summary>
    /// <param name="button">The button to inspect.</param>
    /// <param name="description">The current description when the button can be described; otherwise the default value. Its name is semantic and can differ from the visible caption.</param>
    /// <returns><see langword="true"/> when the button is a current placed member of this window's content.</returns>
    /// <remarks>The description does not include checked state or visual caption. <see cref="ButtonDescription.CanInvoke"/> can be false while another input owner or a menu, prompt or owner-modal interaction blocks invocation.</remarks>
    public bool TryDescribe(Button button, out ButtonDescription description)
    {
        ArgumentNullException.ThrowIfNull(button);
        Verify();
        using var operation = EnterOperation();
        description = default;
        ControlCoordinator? coordinator = _coordinator;
        bool described = _state == UiWindowState.Open && coordinator is not null && coordinator.TryDescribe(button, out description);
        if (described && (IsMenuInputBlocked || IsOwnerModalInputBlocked)) description = description with { CanInvoke = false };
        if (described && IsPromptInputBlocked && !IsCurrentBlockingPromptAction(button))
            description = description with { CanInvoke = false };
        return described && _state == UiWindowState.Open && ReferenceEquals(coordinator, _coordinator);
    }

    /// <summary>Invokes a current enabled button through this window's normal input path.</summary>
    /// <param name="button">The button to invoke.</param>
    /// <returns><see langword="true"/> when the invocation was accepted.</returns>
    public bool TryInvoke(Button button)
        => TryInvoke(button, null);

    private bool TryInvoke(Button button, Func<bool>? lastAdmission)
    {
        ArgumentNullException.ThrowIfNull(button);
        Verify();
        using var operation = EnterOperation();
        if (_state != UiWindowState.Open || IsMenuInputBlocked || IsOwnerModalInputBlocked || _menuKeyDebt is not null || _coordinator is null) return false;
        ControlCoordinator coordinator = _coordinator;
        PromptRequest? promptAtAdmission = _prompt;
        long promptIdentity = _promptIdentity;
        bool blockingPromptAtAdmission = IsPromptInputBlocked;
        bool PromptAdmissionCurrent()
        {
            if (_state != UiWindowState.Open || _context.IsRetained || !ReferenceEquals(coordinator, _coordinator)) return false;
            bool promptCurrent = !blockingPromptAtAdmission
                ? !IsPromptInputBlocked
                : ReferenceEquals(_prompt, promptAtAdmission) && promptIdentity == _promptIdentity &&
                    IsCurrentBlockingPromptAction(button);
            return promptCurrent && lastAdmission?.Invoke() != false;
        }
        if (blockingPromptAtAdmission && !IsCurrentBlockingPromptAction(button)) return false;
        if (_menuBarRegistrationAlive && _menuBarRegistrationToken?.FindMenuBarEntry(button) is not null)
            return _menuBarRegistrationToken!.TryInvokeHeader(button, PromptAdmissionCurrent);
        return coordinator.TryInvoke(button, lastAdmission: PromptAdmissionCurrent);
    }

    internal bool TryInvokeAccessible(CustomControl custom)
    {
        ArgumentNullException.ThrowIfNull(custom);
        Verify();
        using var operation = EnterOperation();
        if (_state != UiWindowState.Open || IsMenuInputBlocked || IsOwnerModalInputBlocked || IsPromptInputBlocked ||
            _menuKeyDebt is not null || _context.IsRetained || _coordinator is not { } coordinator) return false;
        long interactionGeneration = coordinator.InteractionGeneration;
        bool AdmissionCurrent() => _state == UiWindowState.Open && !_context.IsRetained &&
            ReferenceEquals(coordinator, _coordinator) && !IsMenuInputBlocked && !IsOwnerModalInputBlocked && !IsPromptInputBlocked;
        return coordinator.TryInvoke(custom, interactionGeneration, AdmissionCurrent);
    }

    /// <summary>Sets the style sheets used to draw this window's Gubb frame.</summary>
    /// <param name="styleSheets">The ordered frame style sheets, validated before replacing the current set.</param>
    public void SetFrameThemeStyleSheets(IEnumerable<StyleSheet> styleSheets)
    {
        ArgumentNullException.ThrowIfNull(styleSheets);
        VerifyOpen();
        using var operation = EnterOperation();
        long startingWriteGeneration = _frameThemeWriteGeneration;
        StyleSheet[] snapshot = styleSheets.Select(sheet => sheet ?? throw new ArgumentException("Theme sheets cannot contain null.", nameof(styleSheets))).ToArray();
        if (_frameThemeWriteGeneration != startingWriteGeneration) return;
        if (_state != UiWindowState.Open) throw new ObjectDisposedException(nameof(UiWindow));
        FrameCaptionLayoutResolver? resolver = _captionLayoutResolver;
        bool createdResolver = resolver is null;
        resolver ??= new FrameCaptionLayoutResolver();
        CaptionLayout resolved;
        try { resolved = resolver.Resolve(snapshot); }
        catch
        {
            if (createdResolver) resolver.Dispose();
            throw;
        }
        if (_frameThemeWriteGeneration != startingWriteGeneration) return;
        _frameThemeWriteGeneration++;
        _captionLayoutResolver = resolver;
        _frameThemeSheets = snapshot;
        if (resolved != _captionLayout)
        {
            _captionLayout = resolved;
            _captionLayoutGeneration++;
            _native?.CaptionLayoutChanged(_captionLayoutGeneration);
        }
        _frameThemeSampler ??= new FrameThemeSampler();
        _native?.Invalidate();
    }

    private StyleSheet[]? _frameThemeSheets;
    private long _frameThemeWriteGeneration;
    private FrameThemeSampler? _frameThemeSampler;

    internal bool IsMenuInputBlocked => _interactionsStopped || _popupActivationInProgress ||
        _menuSession?.IsModal == true || _menuBarSession?.IsModal == true || IsPopupInputBlocked;

    internal bool IsPointerWheelInputCurrent(ControlCoordinator coordinator)
    {
        if (_state != UiWindowState.Open || _context.IsRetained || _geometry is null ||
            !ReferenceEquals(_coordinator, coordinator) || _interactionsStopped || IsOwnerModalInputBlocked ||
            IsPromptInputBlocked || IsMenuInputBlocked) return false;
        UiNativeInputFacts facts = _native?.ReadInputFacts() ?? default;
        return facts.HostAlive && !facts.NativeGestureActive;
    }

    private ContextMenuSession? ActiveMenuSession => _menuBarSession?.IsModal == true || _menuBarSession?.HasConsumedReleases == true
        ? _menuBarSession
        : _menuSession?.IsModal == true || _menuSession?.HasConsumedReleases == true ? _menuSession : null;

    internal bool HasTrackedOverlayPointerPressOrRelease
    {
        get
        {
            if (ActiveMenuSession is { } menu && (menu.HasTrackedPointerPress || menu.HasConsumedReleases)) return true;
            if (_popupSession is { } popup && (popup.HasTrackedPointerPress || popup.HasConsumedReleases)) return true;
            return _retiredPopupCaptureGeneration.Keys.Any(session => session.HasConsumedReleases);
        }
    }

    internal bool TryOpenContextMenu(bool keyboard, double x, double y, Control? placementAnchor = null,
        bool rememberRightRelease = true, ContentMenuRegistration? selectedRegistration = null, UiElement? selectedSource = null)
    {
        CancelMiddleClickGesture();
        InvalidatePendingInputActivations();
        RetireToolTipForInput();
        if (_state != UiWindowState.Open || _interactionsStopped || _popupActivationInProgress || _menuKeyDebt is not null ||
            (!keyboard && (IsDiagnosticsFooterPoint(x, y) || IsStatusBarBandPoint(x, y))) ||
            IsPopupInputBlocked ||
            _menuSession?.HasConsumedReleases == true || HasPendingMenuBarOpen || _menuBarSession?.IsModal == true ||
            _menuBarSession?.HasConsumedReleases == true || _coordinator is null || _geometry is null ||
            _renderSession is not { } renderSession) return false;

        ControlCoordinator coordinator = _coordinator;
        var originalFocus = coordinator.CaptureKeyboardFocus();
        long originalInteractionGeneration = coordinator.InteractionGeneration;
        UiElement? source;
        if (keyboard)
        {
            source = selectedSource ?? originalFocus.Control;
            if (!ReferenceEquals(source, originalFocus.Control)) return false;
            if (source is null) return false;
        }
        else
        {
            if (!double.IsFinite(x) || !double.IsFinite(y) ||
                !coordinator.TryGetActualElementHitPlacement(x, y, out source, out _, out _, out _) || source is null) return false;
            var focusAfterHit = coordinator.CaptureKeyboardFocus();
            if (!ReferenceEquals(focusAfterHit.Control, originalFocus.Control) ||
                focusAfterHit.AttachmentVersion != originalFocus.AttachmentVersion ||
                focusAfterHit.FocusRevision != originalFocus.FocusRevision ||
                focusAfterHit.InputRevision != originalFocus.InputRevision ||
                coordinator.InteractionGeneration != originalInteractionGeneration) return false;
            originalFocus = focusAfterHit;
            if (selectedSource is not null && !ReferenceEquals(source, selectedSource)) return false;
        }
        ContentMenuRegistration? registration = selectedRegistration;
        ContentMenuRegistration.PathStamp[] path;
        if (registration is null)
        {
            if (!ContentMenuRegistration.TrySelect(this, source, out registration, out path) || registration is null) return false;
        }
        else if (!registration.IsCurrent(this) || !registration.TryCapturePath(source, out path)) return false;
        UiElement target = registration.Target;
        if (!ContentMenuRegistration.IsCurrentPath(path) || !BelongsToContent(target) ||
            !registration.IsCurrentSource(source, keyboard)) return false;

        long registrationId = registration.RegistrationId;
        if (_menuSession is { } priorSession)
        {
            if (ReferenceEquals(_activeContentMenuOpening?.Session, priorSession)) _activeContentMenuOpening!.Retire(this);
            priorSession.Dispose();
            _menuSession = null;
        }
        ContextMenuSession? session = null;
        ContentMenuOpening? opening = null;
        session = new ContextMenuSession(target,
            focus => SnapshotMenuItemsForClipboardProvider(
                opening is null ? null : () => opening.GetActions(this),
                _coordinator, session!, focus, false, registrationId, opening?.Generation ?? 0, opening),
            () => Content.Root.ThemeStyleSheets, () => Content.Root.StyleSheets, () => _native?.Invalidate(),
            renderSession.PrepareText, renderSession.MeasureText, targetRegistrationId: registrationId);
        _menuSession = session;
        long generation = checked(++_contentMenuOpeningGeneration);
        opening = new(registration, target, path, source,
            (originalFocus.Control, originalFocus.AttachmentVersion), originalFocus.FocusRevision,
            originalFocus.InputRevision, originalInteractionGeneration, keyboard, x, y, generation, session);
        _activeContentMenuOpening = opening;
        long captureGeneration = _nativePointerCaptureGeneration;
        long operationSerial = coordinator.ReserveMenuOperation();
        MenuOperationContext context = CreateMenuOperationContext(keyboard ? MenuInvocation.Keyboard : MenuInvocation.Pointer, x, y, session) with
        {
            OperationSerial = operationSerial,
            ValidateOpeningActivation = () => opening.IsCurrent(this),
            ValidateOpeningFocus = (focus, attachment) => opening.IsCurrent(this) &&
                ReferenceEquals(focus, opening.OriginalFocus.Control) && attachment == opening.OriginalFocus.AttachmentVersion,
            RetireInvalidMenuTarget = target is Button menuButton ? receipt => RetireMenuForHeaderReconciliation(
                session, menuButton, registrationId, menuBar: false, openingGeneration: generation, receipt: receipt) : null,
            PlacementAnchor = placementAnchor
        };
        bool opened = session.TryOpen(context) == MenuOpenResult.Opened;
        if (!opened) opening.Retire(this);
        if (opened && !keyboard)
        {
            if (rememberRightRelease) session.RememberConsumedRelease(new MenuPointerButton(MenuPointerButtonKind.Right));
            TryAcquirePopupPointerCapture(session, captureGeneration,
                () => ReferenceEquals(ActiveMenuSession, session));
        }
        return opened;
    }

    private enum MenuKeyDebtSource { HeaderEnter, MenuActionEnter }
    private sealed record MenuKeyDebt(long OperationSerial, long RegistrationId, MenuKeyDebtSource Source,
        bool ReleasePending, bool CharacterPending, ContextMenuSession? Session);
    private MenuKeyDebt? _menuKeyDebt;
    private MenuKeyDebt? _menuActionInvocationDebt;
    private object? _nativePointerCaptureOwner;
    private long _nativePointerCaptureGeneration;

    internal bool HandleMenuBarAccess(bool repeat) => _menuBarRegistrationToken?.HandleAccess(repeat) ?? false;

    internal bool HandleMenuBarModeKey(MenuKeyInput key, bool repeat, UiKeyModifiers modifiers)
    {
        if (_menuKeyDebt is not null && key is (MenuKeyInput.Enter or MenuKeyInput.Down or MenuKeyInput.Space)) return true;
        return _menuBarRegistrationToken?.HandleModeKey(key, repeat, modifiers) ?? false;
    }

    private void ObserveMenuBarState()
    {
        _menuBarRegistrationToken?.ObserveState();
    }

    internal bool ConsumeMenuBarEnterRelease(bool characterFollows)
    {
        if (_menuKeyDebt is not { ReleasePending: true } debt) return false;
        RetireCompletedMenuKeyDebt(debt with { ReleasePending = false, CharacterPending = characterFollows && debt.CharacterPending });
        return true;
    }

    internal bool ShouldSuppressMenuBarCharacter(char value)
    {
        if (_menuKeyDebt is not { CharacterPending: true } debt || value is not ('\r' or '\n')) return false;
        RetireCompletedMenuKeyDebt(debt with { CharacterPending = false });
        return true;
    }

    private void RetireCompletedMenuKeyDebt(MenuKeyDebt debt) =>
        _menuKeyDebt = debt.ReleasePending || debt.CharacterPending ? debt : null;

    private void RetireMenuKeyDebt(long operationSerial)
    {
        if (_menuKeyDebt?.OperationSerial == operationSerial) _menuKeyDebt = null;
    }

    private ControlCoordinator.MenuHeaderReconcileRetirement RetireMenuForHeaderReconciliation(
        ContextMenuSession session, Button header, long registrationId, bool menuBar, long? openingGeneration,
        ControlCoordinator.MenuSuspension receipt)
    {
        ControlCoordinator? coordinator = _coordinator;
        bool registrationCurrent = menuBar
            ? _menuBarRegistrationAlive && _menuBarRegistrationId == registrationId &&
                ReferenceEquals(_menuBarRegistrationToken?.CurrentMenuBarHeader, header) && ReferenceEquals(_menuBarSession, session) &&
                openingGeneration == _menuBarRegistrationToken?.OpenGeneration
            : _contentMenuRegistrations.TryGetValue(header, out ContentMenuRegistration? contentRegistration) &&
                contentRegistration is not null && contentRegistration.RegistrationId == registrationId && ReferenceEquals(_menuSession, session) &&
                _activeContentMenuOpening is { } contentOpening && ReferenceEquals(contentOpening.Registration, contentRegistration) &&
                contentOpening.Generation == openingGeneration && ReferenceEquals(contentOpening.Target, header);
        long sessionVersion = session.SessionVersion;
        if (_state != UiWindowState.Open || _interactionsStopped || coordinator is null || _geometry is null ||
            !registrationCurrent || !ReferenceEquals(session.Target, header) || !ReferenceEquals(receipt.Coordinator, coordinator) ||
            !receipt.WasSuspended || receipt.OperationSerial != coordinator.MenuOperationSerial ||
            !coordinator.IsMenuInputStateCurrent(receipt.LastOwnedState))
            return new(ControlCoordinator.MenuInputCompletion.Superseded, false);

        object? priorCaptureOwner = _nativePointerCaptureOwner;
        long priorCaptureGeneration = _nativePointerCaptureGeneration;
        long retiredGeneration = _menuBarRegistrationToken?.OpenGeneration ?? 0;
        if (menuBar)
        {
            if (_menuBarRegistrationToken is { } registration)
                retiredGeneration = registration.RetireForHeaderReconciliation(session);
        }
        else
        {
            _menuSession = null;
            if (ReferenceEquals(_activeContentMenuOpening?.Session, session)) _activeContentMenuOpening!.Retire(this);
            if (_menuKeyDebt is { Source: MenuKeyDebtSource.MenuActionEnter } contextDebt &&
                ReferenceEquals(contextDebt.Session, session)) _menuKeyDebt = null;
        }

        bool StillSameRegistration() => menuBar
            ? _menuBarRegistrationAlive && _menuBarRegistrationId == registrationId && ReferenceEquals(_menuBarRegistrationToken?.CurrentMenuBarHeader, header)
            : _contentMenuRegistrations.TryGetValue(header, out ContentMenuRegistration? currentContentRegistration) &&
                currentContentRegistration is not null && currentContentRegistration.RegistrationId == registrationId;
        bool NoReplacement() => menuBar
            ? _menuBarSession is null && !HasPendingMenuBarOpen && _menuBarRegistrationToken?.OpenGeneration == retiredGeneration
            : _menuSession is null && _activeContentMenuOpening is null;
        object? expectedCaptureOwner = ReferenceEquals(priorCaptureOwner, session) ? null : priorCaptureOwner;
        long expectedCaptureGeneration = ReferenceEquals(priorCaptureOwner, session)
            ? unchecked(priorCaptureGeneration + 1) : priorCaptureGeneration;
        bool RetiredOwnershipCurrent() => _state == UiWindowState.Open && !_interactionsStopped &&
            ReferenceEquals(_coordinator, coordinator) && StillSameRegistration() && NoReplacement() &&
            session.SessionVersion == unchecked(sessionVersion + 1) &&
            ReferenceEquals(_nativePointerCaptureOwner, expectedCaptureOwner) &&
            _nativePointerCaptureGeneration == expectedCaptureGeneration &&
            coordinator.IsMenuInputStateCurrent(receipt.LastOwnedState);
        var context = CreateMenuOperationContext(MenuInvocation.Pointer, 0, 0, session);
        ControlCoordinator.MenuInputCompletion retired = session.RetireForHeaderReconciliation(receipt, context, RetiredOwnershipCurrent);
        bool captureStillOwned = ReferenceEquals(_nativePointerCaptureOwner, expectedCaptureOwner) &&
            _nativePointerCaptureGeneration == expectedCaptureGeneration;
        if (retired != ControlCoordinator.MenuInputCompletion.Completed || !captureStillOwned ||
            session.SessionVersion != unchecked(sessionVersion + 1) || _state != UiWindowState.Open || _interactionsStopped ||
            !ReferenceEquals(_coordinator, coordinator) || !StillSameRegistration() || !NoReplacement() ||
            !coordinator.IsMenuInputStateCurrent(receipt.LastOwnedState))
            return new(ControlCoordinator.MenuInputCompletion.Superseded, false);

        OverlayHostFacts facts = ReadWindowHostFacts();
        if (!facts.HostAlive || !facts.AcceptingInput || !facts.MainCoordinatorCurrent || !ReferenceEquals(_coordinator, coordinator))
            return new(ControlCoordinator.MenuInputCompletion.Superseded, false);
        return new(ControlCoordinator.MenuInputCompletion.Completed, facts.KeyboardFocused);
    }

    internal void CompleteMenuBarInput()
    {
        _menuBarRegistrationToken?.CompletePendingOpen();
        var pendingPointerOpen = _pendingPointerMenuOpen;
        _pendingPointerMenuOpen = null;
        if (pendingPointerOpen is { } pending && pending.Registration.Trigger is { } trigger &&
            pending.Registration.IsCurrent(this))
            TryOpenContextMenu(keyboard: false, pending.X, pending.Y, trigger,
                rememberRightRelease: false, selectedRegistration: pending.Registration, selectedSource: trigger);
        if (_menuBarRegistrationToken?.HasPointerHandoff == true && _coordinator is { } coordinator)
        {
            ControlCoordinator.MenuInputState input = coordinator.CaptureMenuInputState();
            if (input.InputOwnerValue == 0 && input.ActiveControl is null) _menuBarRegistrationToken.ClearPointerHandoff();
        }
    }

    internal bool RouteMenuKey(MenuKeyInput key, bool repeat, UiKeyModifiers modifiers = UiKeyModifiers.None)
    {
        ContextMenuSession? session = ActiveMenuSession;
        if (session?.IsModal != true) return false;
        if (_interactionsStopped || _state != UiWindowState.Open) return true;
        bool menuBarSession = ReferenceEquals(session, _menuBarSession);
        long sessionVersion = session.SessionVersion;
        long operationSerial = session.OperationSerial;
        ContentMenuOpening? contentOpening = menuBarSession ? null : _activeContentMenuOpening;
        long registrationId = menuBarSession ? _menuBarRegistrationId : contentOpening?.Registration.RegistrationId ?? 0;
        MenuRegistration? menuBarOwner = menuBarSession ? _menuBarRegistrationToken : null;
        bool registrationCurrent = menuBarSession
            ? _menuBarRegistrationAlive && ReferenceEquals(_menuBarSession, session) && ReferenceEquals(_menuBarRegistrationToken?.CurrentMenuBarHeader, session.Target)
            : contentOpening is not null && ReferenceEquals(contentOpening.Session, session) &&
                contentOpening.IsCurrentIdentity(this);
        if (key == MenuKeyInput.Enter && !repeat && _menuKeyDebt is null && session.IsEnabledSubmenuSelected &&
            registrationCurrent && session.TargetRegistrationId == registrationId &&
            ReferenceEquals(ActiveMenuSession, session) && session.SessionVersion == sessionVersion &&
            session.OperationSerial == operationSerial)
        {
            _menuKeyDebt = new(operationSerial, menuBarSession ? registrationId : 0,
                MenuKeyDebtSource.MenuActionEnter, true, true, session);
        }
        MenuRouteResult route = session.RouteKey(key, repeat, ReadWindowHostFacts());
        if (!ReferenceEquals(ActiveMenuSession, session) ||
            menuBarSession && (!ReferenceEquals(menuBarOwner, _menuBarRegistrationToken) ||
                !_menuBarRegistrationAlive || _menuBarRegistrationId != registrationId)) return true;
        if (menuBarSession && !repeat && modifiers == UiKeyModifiers.None &&
            route.Route is (MenuRoute.PreviousHeader or MenuRoute.NextHeader))
        {
            menuBarOwner?.SwitchHeader(session, route.Route == MenuRoute.NextHeader);
        }
        else if (route.Route == MenuRoute.Dismissed)
        {
            if (menuBarSession && menuBarOwner?.IsModeActive == true)
            {
                menuBarOwner?.RetireMenuBarMode();
            }
            DismissMenu(restoreFocus: true);
        }
        else if (route.Route == MenuRoute.DismissedContinueNative && key == MenuKeyInput.Tab && menuBarSession)
        {
            menuBarOwner?.DismissForTab(session, (modifiers & UiKeyModifiers.Shift) != 0);
            return true;
        }
        else if (route.Route == MenuRoute.DismissedContinueNative && key == MenuKeyInput.Tab)
        {
            bool dismissed = DismissMenu(restoreFocus: true);
            if (dismissed && ReferenceEquals(session.LastDismissedState.Focus, session.Target) &&
                _state == UiWindowState.Open && ActiveMenuSession?.IsModal != true && _coordinator is { } coordinator &&
                coordinator.IsMenuInputStateCurrent(session.LastDismissedState) && session.Target is Button tabTarget)
            {
                bool toolbarMore = tabTarget.Parent is ToolBar toolbar && toolbar.IsOverflowButton(tabTarget);
                if (toolbarMore || coordinator.IsMenuBarHeaderEligible(tabTarget))
                    coordinator.FocusNextFromMenu(session.LastDismissedState, (modifiers & UiKeyModifiers.Shift) != 0,
                        session.LastDismissedState.OperationSerial, out _);
            }
            return true;
        }
        else if (route.Route == MenuRoute.Invoke)
        {
            MenuKeyDebt? actionEnterDebt = null;
            if (key == MenuKeyInput.Enter && _menuKeyDebt is null)
            {
                actionEnterDebt = new(session.OperationSerial, ReferenceEquals(session, _menuBarSession) ? _menuBarRegistrationId : 0,
                    MenuKeyDebtSource.MenuActionEnter, true, true, session);
                _menuKeyDebt = actionEnterDebt;
            }
            if (ReferenceEquals(session, _menuBarSession) && (menuBarOwner?.IsModeActive == true))
            {
                menuBarOwner?.RetireMenuBarMode();
            }
            bool invoked = InvokeMenuAction(session, route.Action!, route.SessionVersion);
            if (!invoked && actionEnterDebt is not null && ReferenceEquals(_menuKeyDebt, actionEnterDebt))
                RetireMenuKeyDebt(actionEnterDebt.OperationSerial);
        }
        return route.Route != MenuRoute.ContinueContent;
    }

    internal bool RouteMenuPointer(UiMenuPointerEvent input, MenuPointerButton button, double x, double y)
    {
        if (input == UiMenuPointerEvent.Press) _menuBarRegistrationToken?.ClearPointerHandoff();
        ContextMenuSession? session = ActiveMenuSession;
        MenuRegistration? menuBarOwner = ReferenceEquals(session, _menuBarSession) ? _menuBarRegistrationToken : null;
        if (session?.IsModal == true) _coordinator?.InvalidateTextWordClickCandidate();
        if (input == UiMenuPointerEvent.Release && session?.ConsumeMatchingRelease(button) == true)
        {
            if (!session.HasConsumedReleases && !session.HasTrackedPointerPress) ReleaseOwnedPopupPointerCapture(session);
            return true;
        }
        if (session?.IsModal != true) return false;
        if (_interactionsStopped || _state != UiWindowState.Open) return true;
        if (input == UiMenuPointerEvent.Press && button.Kind == MenuPointerButtonKind.Left &&
            menuBarOwner is not null && menuBarOwner.TryHandoffPointer(session!, x, y, out bool handoffResult))
            return handoffResult;
        long captureGeneration = _nativePointerCaptureGeneration;
        if (input == UiMenuPointerEvent.Move)
        {
            if (menuBarOwner is not null && menuBarOwner.TrySwitchHeaderOnPointerMove(session!, x, y)) return true;
            session.PointerMoved(x, y);
            return true;
        }
        if (input == UiMenuPointerEvent.Leave) { session.PointerMoved(double.NegativeInfinity, double.NegativeInfinity); return true; }
        MenuOperationContext context = CreateMenuOperationContext(MenuInvocation.Pointer, x, y, session);
        MenuRouteResult route = input == UiMenuPointerEvent.Press
            ? session.RoutePointerPress(context, button, x, y)
            : session.RoutePointerRelease(context, button, x, y);
        if (input == UiMenuPointerEvent.Press && route.Route == MenuRoute.Consumed && button.Kind == MenuPointerButtonKind.Left)
            TryAcquirePopupPointerCapture(session, captureGeneration,
                () => ReferenceEquals(ActiveMenuSession, session));
        if (input == UiMenuPointerEvent.Release && route.Route != MenuRoute.Invoke &&
            !session.HasConsumedReleases && !session.HasTrackedPointerPress)
            ReleaseOwnedMenuPointerCapture(session, captureGeneration);
        if (route.Route is MenuRoute.Dismissed or MenuRoute.DismissedContinueNative)
            DismissMenu(restoreFocus: true);
        else if (route.Route == MenuRoute.Invoke)
        {
            if (ReferenceEquals(session, _menuBarSession))
            { _menuBarRegistrationToken?.RetireMenuBarMode(); }
            InvokeMenuAction(session, route.Action!, route.SessionVersion);
        }
        if (input == UiMenuPointerEvent.Press && session.HasConsumedReleases)
            TryAcquirePopupPointerCapture(session, captureGeneration,
                () => ReferenceEquals(ActiveMenuSession, session));
        return route.Route is not (MenuRoute.ContinueContent or MenuRoute.DismissedContinueNative);
    }

    internal bool HasOwnedMenuPointerRelease(MenuPointerButton button)
    {
        ContextMenuSession? session = ActiveMenuSession;
        return session is not null && ReferenceEquals(_nativePointerCaptureOwner, session) &&
            (session.HasConsumedRelease(button) || button.Kind == MenuPointerButtonKind.Left && session.HasTrackedPointerPress);
    }

    internal bool RouteMenuWheel(double x, double y, double dx, double dy, bool shift)
    {
        ContextMenuSession? session = ActiveMenuSession;
        if (session?.IsModal != true) return false;
        if (_interactionsStopped || _state != UiWindowState.Open) return true;
        MenuOperationContext context = CreateMenuOperationContext(MenuInvocation.Pointer, x, y, session);
        // A modal menu owns the wheel for this native dispatch even if layout or scrolling retires it.
        session.RouteWheel(context, x, y, dx, dy, shift);
        return true;
    }

    internal void CancelMenuInput(bool restoreFocus)
    {
        RetireToolTipForInput();
        _menuBarRegistrationToken?.CancelInput();
        ContextMenuSession? session = ActiveMenuSession;
        if (_menuBarRegistrationToken is null && _menuKeyDebt is { Source: MenuKeyDebtSource.HeaderEnter } retiredHeaderDebt &&
            retiredHeaderDebt.RegistrationId == _menuBarRegistrationId) _menuKeyDebt = null;
        if (_menuKeyDebt is { Source: MenuKeyDebtSource.MenuActionEnter }) _menuKeyDebt = null;
        if (session is not null)
        {
            if (session.IsModal) DismissMenu(restoreFocus);
            if (!restoreFocus)
            {
                // A prior outside-content press can leave only release debt after the
                // overlay was dismissed. Native cancellation means that release will
                // never arrive, so retire the debt and capture for this session too.
                session.CancelConsumedReleases();
                ReleaseOwnedPopupPointerCapture(session);
            }
        }
        CancelDropDownInput(restoreFocus);
    }

    private bool DismissMenu(bool restoreFocus)
    {
        ContextMenuSession? session = ActiveMenuSession;
        if (session is null) return false;
        if (_coordinator is null || _geometry is null)
        {
            if (ReferenceEquals(session, _menuBarSession))
            {
                if (_menuBarRegistrationToken is { } registration)
                {
                    registration.Session = null;
                    registration.RetireMenuBarMode();
                }
            }
            else
            {
                _menuSession = null;
                if (ReferenceEquals(_activeContentMenuOpening?.Session, session)) _activeContentMenuOpening!.Retire(this);
            }
            session.Dispose();
            return true;
        }
        if (ReferenceEquals(session, _menuBarSession) && (_menuBarRegistrationToken?.IsModeActive == true))
        {
            _menuBarRegistrationToken?.RetireMenuBarMode();
        }
        bool completed = session.Dismiss(CreateMenuOperationContext(MenuInvocation.Pointer, 0, 0, session), restoreFocus);
        if (!session.IsOpen && ReferenceEquals(_activeContentMenuOpening?.Session, session)) _activeContentMenuOpening!.Retire(this);
        if (ActiveMenuSession is null || ReferenceEquals(ActiveMenuSession, session))
        {
            if (!restoreFocus) session.CancelConsumedReleases();
            if (!session.HasConsumedReleases) ReleaseOwnedPopupPointerCapture(session);
            _native?.Invalidate();
        }
        return completed;
    }

    private bool InvokeMenuAction(ContextMenuSession session, Action action, long version)
    {
        ContentMenuOpening? contentOpening = ReferenceEquals(session, _menuSession) ? _activeContentMenuOpening : null;
        bool contentCurrent = !ReferenceEquals(session, _menuSession) ||
            contentOpening is not null && ReferenceEquals(contentOpening.Session, session) &&
                contentOpening.IsCurrentIdentity(this);
        if (_state != UiWindowState.Open || !contentCurrent || !ReferenceEquals(ActiveMenuSession, session)) return false;
        MenuKeyDebt? actionDebt = _menuKeyDebt is { Source: MenuKeyDebtSource.MenuActionEnter } debt &&
            ReferenceEquals(debt.Session, session) && debt.OperationSerial == session.OperationSerial ? debt : null;
        return session.Dismiss(CreateMenuOperationContext(MenuInvocation.Pointer, 0, 0, session), restoreSavedControl: true,
            finalAction: () =>
            {
                MenuKeyDebt? prior = _menuActionInvocationDebt;
                if (contentOpening is not null && !contentOpening.IsCurrentIdentity(this)) return;
                _menuActionInvocationDebt = actionDebt;
                try { action(); }
                finally { _menuActionInvocationDebt = prior; }
            }, expectedSessionVersion: version);
    }

    private OverlayHostFacts ReadWindowHostFacts(ControlCoordinator? expectedCoordinator = null)
    {
        UiNativeInputFacts facts = _native?.ReadInputFacts() ?? default;
        return new(facts.HostAlive && _state == UiWindowState.Open && !_interactionsStopped && !_context.IsRetained,
            _state == UiWindowState.Open && facts.Active && !_interactionsStopped && !_context.IsRetained,
            facts.KeyboardFocused, facts.NativeGestureActive, facts.NativeInputBlocked,
            _coordinator is not null && (expectedCoordinator is null || ReferenceEquals(_coordinator, expectedCoordinator)),
            _interactionGeometryRevision);
    }

    private void ReleaseOwnedPopupPointerCapture(object owner)
    {
        if (ReferenceEquals(_nativePointerCaptureOwner, owner))
        {
            _nativePointerCaptureOwner = null;
            _nativePointerCaptureGeneration++;
            _native?.SetMenuPointerCapture(false);
        }
    }

    private bool TryAcquirePopupPointerCapture(object owner, long expectedGeneration, Func<bool> isCurrent)
    {
        if (_state != UiWindowState.Open || _interactionsStopped || _context.IsRetained || _native is null ||
            _nativePointerCaptureGeneration != expectedGeneration ||
            _nativePointerCaptureOwner is not null && !ReferenceEquals(_nativePointerCaptureOwner, owner) || !isCurrent()) return false;
        _dragDrop.Cancel(DragCompletionReason.CompetingInput);
        if (_state != UiWindowState.Open || _interactionsStopped || _context.IsRetained || _native is null ||
            _nativePointerCaptureGeneration != expectedGeneration ||
            _nativePointerCaptureOwner is not null && !ReferenceEquals(_nativePointerCaptureOwner, owner) || !isCurrent()) return false;

        _nativePointerCaptureOwner = owner;
        long acquisitionGeneration = ++_nativePointerCaptureGeneration;
        try
        {
            _native?.SetMenuPointerCapture(true);
            return ReferenceEquals(_nativePointerCaptureOwner, owner) &&
                _nativePointerCaptureGeneration == acquisitionGeneration;
        }
        catch (Exception error)
        {
            if (ReferenceEquals(_nativePointerCaptureOwner, owner) &&
                _nativePointerCaptureGeneration == acquisitionGeneration)
            {
                _nativePointerCaptureOwner = null;
                _nativePointerCaptureGeneration++;
                try { _native.SetMenuPointerCapture(false); }
                catch (Exception cleanupError) { throw new AggregateException(error, cleanupError); }
            }
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
            throw;
        }
    }

    private void ReleaseOwnedMenuPointerCapture(object owner, long expectedGeneration)
    {
        if (ReferenceEquals(_nativePointerCaptureOwner, owner) && _nativePointerCaptureGeneration == expectedGeneration)
            ReleaseOwnedPopupPointerCapture(owner);
    }

    private void EndOwnedMenuNativeOwnership(object? owner)
    {
        if (owner is null || !ReferenceEquals(_nativePointerCaptureOwner, owner)) return;
        _nativePointerCaptureOwner = null;
        _nativePointerCaptureGeneration++;
        _native?.EndMenuNativeOwnership();
    }

    private MenuOperationContext CreateMenuOperationContext(MenuInvocation invocation, double x, double y, object? captureOwner = null)
    {
        ControlCoordinator coordinator = _coordinator!;
        UiGeometrySnapshot geometry = _geometry!;
        long captureGeneration = _nativePointerCaptureGeneration;
        return new(coordinator, geometry.Public.ContentBounds, true, _interactionGeometryRevision, invocation, x, y,
            () => ReadWindowHostFacts(coordinator),
            () => { if (_state == UiWindowState.Open && ReferenceEquals(_coordinator, coordinator)) UpdateCoordinator(geometry.Public.ContentBounds); },
            () =>
            {
                if (captureOwner is not null && ReferenceEquals(_nativePointerCaptureOwner, captureOwner) &&
                    _nativePointerCaptureGeneration == captureGeneration)
                {
                    _nativePointerCaptureOwner = null;
                    _nativePointerCaptureGeneration++;
                    _native?.EndMenuNativeOwnership();
                }
            }, () =>
            {
                if (captureOwner is not null && ReferenceEquals(_nativePointerCaptureOwner, captureOwner) &&
                    _nativePointerCaptureGeneration == captureGeneration)
                {
                    _nativePointerCaptureOwner = null;
                    _nativePointerCaptureGeneration++;
                    _native?.SetMenuPointerCapture(false);
                }
            }, () => _native?.Invalidate(),
            OperationSerial: coordinator.MenuOperationSerial);
    }

    private sealed partial class MenuRegistration(UiWindow owner, long registrationId) : IDisposable
    {
        private UiWindow? _owner = owner;
        private IReadOnlyList<UiMenuBarEntry> _menuBarEntries = [];
        private UiMenuBarEntry? _currentMenuBarEntry;
        private ContextMenuSession? _session;
        private ContextMenuSession? _openSession;
        private MenuBarActivationSnapshot? _pendingOpen;
        private MenuBarActivationSnapshot? _dispatchSnapshot;
        private long _dispatchSequence;
        private long _openGeneration;
        private (Button Header, long Attachment, long RegistrationId,
            (Control? Control, long AttachmentVersion) Focus)? _pointerHandoff;
        private (Control? Control, long AttachmentVersion)? _openingAvailabilityFocus;
        private MenuBarModeState _modeState;

        internal readonly record struct MenuBarModeState(bool Active,
            (Control? Control, long AttachmentVersion) ReturnFocus, long FocusRevision,
            long InputRevision, long InteractionGeneration, long OperationSerial);
        internal enum MenuBarKeyAction { NotHandled, Open, Invoke, MovePrevious, MoveNext, Exit, FocusNext, Consume, Pass }

        internal bool IsModeActive => _modeState.Active;
        internal bool HasPendingOpen => _pendingOpen is not null;
        internal bool HasPointerHandoff => _pointerHandoff is not null;
        internal ContextMenuSession? Session { get => _session; set => _session = value; }
        internal ContextMenuSession? OpenSession { get => _openSession; set => _openSession = value; }
        internal long OpenGeneration => _openGeneration;

        internal void RetireMenuBarMode() => _modeState = default;

        internal bool IsMenuBarModeCurrent(ControlCoordinator.MenuInputState state,
            ControlCoordinator coordinator) => _modeState.Active &&
            IsMenuBarModeStateCurrent(_modeState, state, coordinator);

        internal bool IsMenuBarModeFocusCurrent(ControlCoordinator.MenuInputState state) => _modeState.Active &&
            state.FocusRevision == _modeState.FocusRevision && state.InputRevision == _modeState.InputRevision &&
            state.InteractionGeneration == _modeState.InteractionGeneration;

        internal static bool IsMenuBarModeStateCurrent(MenuBarModeState mode,
            ControlCoordinator.MenuInputState state, ControlCoordinator coordinator) =>
            state.FocusRevision == mode.FocusRevision && state.InputRevision == mode.InputRevision &&
            state.InteractionGeneration == mode.InteractionGeneration && state.OperationSerial == mode.OperationSerial &&
            coordinator.IsMenuInputStateCurrent(state);

        private bool IsCurrentOwner(UiWindow window, ControlCoordinator? coordinator = null) =>
            ReferenceEquals(_owner, window) && ReferenceEquals(window._menuBarRegistrationToken, this) &&
            window._menuBarRegistrationAlive && window._menuBarRegistrationId == registrationId &&
            window._state == UiWindowState.Open && (coordinator is null || ReferenceEquals(window._coordinator, coordinator));

        private bool IsCurrentHeader(UiWindow window, Button header, long attachment, ControlCoordinator coordinator) =>
            IsCurrentOwner(window, coordinator) && FindMenuBarEntry(header) is not null && !header.IsDisposed &&
            header.AttachmentVersion == attachment && coordinator.IsMenuBarHeaderEligible(header);

        internal long OnClickDispatching(Button button)
        {
            long dispatchId = unchecked(++_dispatchSequence);
            if (_dispatchSnapshot is { } prior && prior.DispatchId != dispatchId) _dispatchSnapshot = null;
            UiWindow? window = _owner;
            if (window?._coordinator is not { } coordinator || FindMenuBarEntry(button) is null ||
                !IsCurrentOwner(window, coordinator) || window._state != UiWindowState.Open || window._interactionsStopped ||
                window._menuSession?.IsModal == true || Session?.IsModal == true ||
                window.IsPopupInputBlocked) return dispatchId;
            if (window._menuKeyDebt is { } debt && debt.OperationSerial != coordinator.MenuOperationSerial) return dispatchId;
            ControlCoordinator.MenuInputState focus = coordinator.CaptureMenuInputState();
            bool ownedSpaceActivation = coordinator.IsCompletingMenuBarSpaceActivation(button, registrationId,
                focus.OperationSerial);
            if (_modeState.Active && !ownedSpaceActivation && !IsMenuBarModeFocusCurrent(focus)) RetireMenuBarMode();
            if (!ReferenceEquals(focus.Focus, button) || focus.FocusAttachment != button.AttachmentVersion ||
                !coordinator.IsMenuInputStateCurrent(focus)) return dispatchId;
            (Control? Control, long AttachmentVersion)? originalReturnFocus =
                coordinator.TryTakeMenuBarPointerReturnFocusReceipt(button, registrationId, out var pointerFocus)
                    ? pointerFocus : null;
            SelectMenuBarHeader(button);
            _dispatchSnapshot = new(dispatchId, focus.OperationSerial, button, registrationId, button.AttachmentVersion,
                focus.Focus, focus.FocusAttachment, focus.FocusRevision, focus.InputRevision,
                focus.InteractionGeneration, window._interactionGeometryRevision, originalReturnFocus);
            return dispatchId;
        }

        internal void OnClickDispatched(Button button, long dispatchId, bool dispatchCompleted)
        {
            UiWindow? window = _owner;
            MenuBarActivationSnapshot? snapshot = _dispatchSnapshot;
            if (snapshot is null || snapshot.DispatchId != dispatchId || window is null) return;
            _dispatchSnapshot = null;
            if (!dispatchCompleted || window._coordinator is not { } coordinator ||
                !IsCurrentOwner(window, coordinator) || !ReferenceEquals(button, snapshot.Header) ||
                snapshot.RegistrationId != registrationId || FindMenuBarEntry(button) is null ||
                button.IsDisposed || button.AttachmentVersion != snapshot.Attachment || !window.BelongsToContent(button)) return;
            ControlCoordinator.MenuInputState focus = coordinator.CaptureMenuInputState();
            if (!ReferenceEquals(focus.Focus, snapshot.Focus) || focus.FocusAttachment != snapshot.FocusAttachment ||
                focus.FocusRevision != snapshot.FocusRevision || focus.InputRevision != snapshot.InputRevision ||
                focus.InteractionGeneration != snapshot.InteractionGeneration ||
                coordinator.MenuOperationSerial != snapshot.OperationSerial ||
                window._interactionGeometryRevision != snapshot.GeometryRevision) return;
            SelectMenuBarHeader(button);
            if (_pointerHandoff is { } handoff && ReferenceEquals(handoff.Header, button) &&
                handoff.Attachment == button.AttachmentVersion && handoff.RegistrationId == snapshot.RegistrationId)
            {
                snapshot = snapshot with { OriginalReturnFocus = handoff.Focus };
                _pointerHandoff = null;
            }
            QueueOpen(button, snapshot);
        }

        internal void QueueOpen(Button header, MenuBarActivationSnapshot? snapshot = null)
        {
            UiWindow? window = _owner;
            if (window is null || !IsCurrentOwner(window)) return;
            window.RetireToolTipForInput();
            if (snapshot is null)
            {
                if (!TryReserveActivation(header, out long operationSerial,
                    out ControlCoordinator.MenuInputState focus)) return;
                snapshot = new(0, operationSerial, header, registrationId, header.AttachmentVersion,
                    focus.Focus, focus.FocusAttachment, focus.FocusRevision, focus.InputRevision,
                    focus.InteractionGeneration, window._interactionGeometryRevision);
            }
            RecordQueuedOpen(snapshot);
            _pendingOpen = snapshot;
            _openGeneration++;
        }

        internal void CompletePendingOpen()
        {
            UiWindow? window = _owner;
            MenuBarActivationSnapshot? snapshot = _pendingOpen;
            Button? header = snapshot?.Header;
            long attachment = snapshot?.Attachment ?? 0;
            long generation = _openGeneration;
            IUiRenderSession? renderSession = window?._renderSession;
            _pendingOpen = null;
            ControlCoordinator.MenuInputState activationState = window?._coordinator?.CaptureMenuInputState() ?? default;
            if (window is null || header is null || generation != _openGeneration || window._state != UiWindowState.Open ||
                !window._menuBarRegistrationAlive || renderSession is null ||
                !ReferenceEquals(header, CurrentMenuBarHeader) || header.IsDisposed || header.AttachmentVersion != attachment ||
                !window.BelongsToContent(header) || window._coordinator is not { } coordinator || window._geometry is null ||
                snapshot is null || snapshot.RegistrationId != registrationId || snapshot.Attachment != attachment ||
                coordinator.MenuOperationSerial != snapshot.OperationSerial || snapshot.GeometryRevision != window._interactionGeometryRevision ||
                !ReferenceEquals(activationState.Focus, snapshot.Focus) || activationState.FocusAttachment != snapshot.FocusAttachment ||
                activationState.FocusRevision != snapshot.FocusRevision || activationState.InputRevision != snapshot.InputRevision ||
                coordinator.InteractionGeneration != snapshot.InteractionGeneration || !coordinator.IsMenuBarHeaderEligible(header) ||
                window._menuSession?.IsModal == true || Session?.IsModal == true ||
                window._menuSession?.HasConsumedReleases == true || Session?.HasConsumedReleases == true ||
                window.IsPopupInputBlocked) return;
            if (window._menuKeyDebt is { } outstandingDebt && outstandingDebt.OperationSerial != snapshot.OperationSerial) return;
            if (Session is { IsModal: false } retiredSession && !ReferenceEquals(retiredSession.Target, header))
            {
                ClearPopupOpen(retiredSession);
                Session = null;
                retiredSession.Dispose();
            }
            (Control? Control, long AttachmentVersion) menuReturnFocus = ReturnFocusForOpen(snapshot);
            Session ??= new ContextMenuSession(header,
                focus => window.SnapshotMenuItemsForClipboardProvider(
                    window._menuBarRegistrationAlive && ReferenceEquals(header, CurrentMenuBarHeader) ? CurrentMenuBarActions : null,
                    window._coordinator, Session!, _openingAvailabilityFocus ?? focus,
                    true, registrationId, _openGeneration),
                () => window.Content.Root.ThemeStyleSheets, () => window.Content.Root.StyleSheets,
                () => window._native?.Invalidate(), renderSession.PrepareText, renderSession.MeasureText,
                menuBarHeader: true, targetRegistrationId: registrationId);
            ContextMenuSession session = Session!;
            long operationSerial = snapshot.OperationSerial;
            bool ActivationIsCurrent()
            {
                if (window._state != UiWindowState.Open || !window._menuBarRegistrationAlive || window._menuBarRegistrationId != registrationId ||
                    !ReferenceEquals(CurrentMenuBarHeader, header) || !ReferenceEquals(Session, session) || header.IsDisposed ||
                    header.AttachmentVersion != snapshot.Attachment || window._interactionGeometryRevision != snapshot.GeometryRevision ||
                    window._coordinator is not { } currentCoordinator || window._geometry is null) return false;
                ControlCoordinator.MenuInputState focus = currentCoordinator.CaptureMenuInputState();
                return ReferenceEquals(focus.Focus, snapshot.Focus) && focus.FocusAttachment == snapshot.FocusAttachment &&
                    focus.FocusRevision == snapshot.FocusRevision && focus.InputRevision == snapshot.InputRevision &&
                    currentCoordinator.InteractionGeneration == snapshot.InteractionGeneration &&
                    currentCoordinator.MenuOperationSerial == operationSerial && currentCoordinator.IsMenuBarHeaderEligible(header);
            }
            bool SuspensionIsCurrent(ControlCoordinator.MenuSuspension receipt)
            {
                if (window._state != UiWindowState.Open || !window._menuBarRegistrationAlive || window._menuBarRegistrationId != registrationId ||
                    !ReferenceEquals(CurrentMenuBarHeader, header) || !ReferenceEquals(Session, session) || header.IsDisposed ||
                    header.AttachmentVersion != snapshot.Attachment || window._interactionGeometryRevision != snapshot.GeometryRevision ||
                    window._coordinator is not { } currentCoordinator || window._geometry is null ||
                    !ReferenceEquals(receipt.Coordinator, currentCoordinator) || !ReferenceEquals(receipt.LastOwnedState.Coordinator, currentCoordinator) ||
                    receipt.OperationSerial != operationSerial || !currentCoordinator.IsMenuInputStateCurrent(receipt.LastOwnedState) ||
                    !currentCoordinator.IsMenuBarHeaderEligible(header)) return false;
                OverlayHostFacts facts = window.ReadWindowHostFacts();
                return facts.HostAlive && facts.AcceptingInput && !facts.NativeGestureActive && !facts.NativeInputBlocked &&
                    facts.GeometryRevision == snapshot.GeometryRevision && session.IsTargetPlacementCurrent(currentCoordinator);
            }
            MenuOperationContext context = window.CreateMenuOperationContext(MenuInvocation.Keyboard, 0, 0, session) with
            {
                ValidateOpeningActivation = ActivationIsCurrent,
                ResolvePlacementBounds = bounds => ActivationIsCurrent()
                    ? ResolvePopupPlacement(coordinator, bounds) : null,
                OperationSerial = operationSerial,
                ValidateOpeningSuspension = SuspensionIsCurrent,
                RetireInvalidMenuTarget = receipt => window.RetireMenuForHeaderReconciliation(
                    session, header, registrationId, menuBar: true, openingGeneration: generation, receipt: receipt)
            };
            var priorAvailabilityFocus = _openingAvailabilityFocus;
            _openingAvailabilityFocus = menuReturnFocus;
            bool opened;
            try { opened = session.TryOpen(context) == MenuOpenResult.Opened; }
            finally { _openingAvailabilityFocus = priorAvailabilityFocus; }
            if (opened)
            {
                ClearPopupOpen(_openSession);
                _openSession = session;
                coordinator.SetMenuBarHeaderPopupOpen(header, registrationId, true);
                session.SetSavedFocus(menuReturnFocus.Control, menuReturnFocus.AttachmentVersion);
            }
        }

        internal void CancelPendingOpen()
        {
            if (_pendingOpen is not null) RetirePendingOpen();
        }

        internal long RetirePendingOpen()
        {
            _pendingOpen = null;
            _dispatchSnapshot = null;
            return ++_openGeneration;
        }

        internal void ClearDispatchSnapshot() => _dispatchSnapshot = null;
        internal void ClearPointerHandoff() => _pointerHandoff = null;
        internal long RetireForHeaderReconciliation(ContextMenuSession session)
        {
            if (ReferenceEquals(Session, session)) Session = null;
            long generation = RetirePendingOpen();
            RetireMenuBarMode();
            if (_owner?._menuKeyDebt is { } debt && debt.RegistrationId == registrationId &&
                ReferenceEquals(debt.Session, session)) _owner._menuKeyDebt = null;
            return generation;
        }

        internal void CancelInput()
        {
            UiWindow? window = _owner;
            bool hadPendingOpen = HasPendingOpen;
            bool retireMode = _modeState.Active;
            ClearPointerHandoff();
            CancelPendingOpen();
            if (retireMode) RetireMenuBarMode();
            ClearDispatchSnapshot();
            if (window?._menuKeyDebt is { Source: MenuKeyDebtSource.HeaderEnter } headerDebt &&
                (hadPendingOpen || retireMode || headerDebt.RegistrationId == registrationId))
                window._menuKeyDebt = null;
            else if (window?._menuKeyDebt is { Source: MenuKeyDebtSource.MenuActionEnter } barActionDebt &&
                barActionDebt.RegistrationId == registrationId)
                window._menuKeyDebt = null;
        }
        internal void SetPointerHandoff(Button header, long attachment,
            (Control? Control, long AttachmentVersion) focus) =>
            _pointerHandoff = (header, attachment, registrationId, focus);

        internal void ClearPopupOpen(ContextMenuSession? expectedSession)
        {
            UiWindow? window = _owner;
            if (window is null || expectedSession is null || !ReferenceEquals(_openSession, expectedSession)) return;
            if (expectedSession.Target is Button header)
                window._coordinator?.SetMenuBarHeaderPopupOpen(header, registrationId, false);
            _openSession = null;
        }

        internal bool TryReserveActivation(Button header, out long operationSerial,
            out ControlCoordinator.MenuInputState state)
        {
            operationSerial = 0;
            state = default;
            UiWindow? window = _owner;
            if (window?._coordinator is not { } coordinator || !IsCurrentOwner(window, coordinator) ||
                FindMenuBarEntry(header) is null) return false;
            long attachment = header.AttachmentVersion;
            ControlCoordinator.MenuInputState before = coordinator.CaptureMenuInputState();
            if (before.InputOwnerValue != 0 || before.ActiveControl is not null ||
                _modeState.Active && !ReferenceEquals(before.Focus, header)) return false;
            MenuBarModeState modeBeforeReservation = _modeState;
            bool eligible = coordinator.IsMenuBarHeaderEligible(header);
            if (!eligible || _modeState != modeBeforeReservation || !IsCurrentHeader(window, header, attachment, coordinator) ||
                !coordinator.IsMenuInputStateCurrent(before)) return false;
            long reserved = coordinator.ReserveMenuOperation();
            ControlCoordinator.MenuInputState reservedState = coordinator.CaptureMenuInputState();
            if (_modeState != modeBeforeReservation || !IsCurrentHeader(window, header, attachment, coordinator) ||
                reservedState != (before with { OperationSerial = reserved })) return false;
            if (_modeState.Active) _modeState = _modeState with { OperationSerial = reserved };
            operationSerial = reserved;
            state = reservedState;
            return true;
        }

        private bool BeginMode(Button header, long attachment,
            (Control? Control, long AttachmentVersion) returnFocus,
            ControlCoordinator.MenuInputState focused, ControlCoordinator coordinator, long operationSerial)
        {
            UiWindow? window = _owner;
            if (window is null || !IsCurrentHeader(window, header, attachment, coordinator) ||
                !ReferenceEquals(focused.Focus, header) || focused.FocusAttachment != attachment ||
                focused.OperationSerial != operationSerial || !coordinator.IsMenuInputStateCurrent(focused)) return false;
            var focus = coordinator.CaptureKeyboardFocus();
            if (!ReferenceEquals(focus.Control, header) || focus.AttachmentVersion != attachment ||
                !IsCurrentHeader(window, header, attachment, coordinator) || !coordinator.IsMenuInputStateCurrent(focused)) return false;
            if (!SelectMenuBarHeader(header)) return false;
            _modeState = new(true, returnFocus, focus.FocusRevision, focus.InputRevision,
                coordinator.InteractionGeneration, operationSerial);
            window._native?.Invalidate();
            return IsCurrentOwner(window, coordinator) && _modeState.Active &&
                IsMenuBarModeCurrent(coordinator.CaptureMenuInputState(), coordinator);
        }

        internal (Control? Control, long AttachmentVersion) ReturnFocusForOpen(MenuBarActivationSnapshot snapshot) =>
            _modeState.Active ? _modeState.ReturnFocus :
                snapshot.OriginalReturnFocus ?? (snapshot.Focus, snapshot.FocusAttachment);

        internal void RecordQueuedOpen(MenuBarActivationSnapshot snapshot)
        {
            if (!_modeState.Active) return;
            UiWindow? window = _owner;
            if (window?._coordinator is not { } coordinator || !IsCurrentOwner(window, coordinator) ||
                snapshot.RegistrationId != registrationId || !ReferenceEquals(snapshot.Header, CurrentMenuBarHeader) ||
                snapshot.GeometryRevision != window._interactionGeometryRevision ||
                !IsCurrentHeader(window, snapshot.Header, snapshot.Attachment, coordinator)) return;
            ControlCoordinator.MenuInputState current = coordinator.CaptureMenuInputState();
            if (!ReferenceEquals(current.Focus, snapshot.Focus) || current.FocusAttachment != snapshot.FocusAttachment ||
                current.FocusRevision != snapshot.FocusRevision || current.InputRevision != snapshot.InputRevision ||
                current.InteractionGeneration != snapshot.InteractionGeneration ||
                current.OperationSerial != snapshot.OperationSerial || coordinator.MenuOperationSerial != snapshot.OperationSerial ||
                !coordinator.IsMenuInputStateCurrent(current)) return;
            _modeState = _modeState with { OperationSerial = snapshot.OperationSerial };
        }

        internal bool HandleAccess(bool repeat)
        {
            UiWindow? window = _owner;
            if (window is null || repeat || window._menuKeyDebt is not null ||
                _menuBarEntries.Count == 0 || window._state != UiWindowState.Open || window._interactionsStopped ||
                window._menuSession?.IsModal == true || window._menuSession?.HasConsumedReleases == true ||
                window.IsPopupInputBlocked || HasPendingOpen ||
                window._coordinator is not { } coordinator || !IsCurrentOwner(window, coordinator)) return false;
            UiNativeInputFacts facts = window._native?.ReadInputFacts() ?? default;
            if (!facts.HostAlive || !facts.Active || !facts.KeyboardFocused || facts.NativeGestureActive || facts.NativeInputBlocked)
                return false;

            if (window._menuBarSession is { IsModal: true } session)
            {
                if (!_modeState.Active) return false;
                MenuBarModeState mode = _modeState;
                Button? header = CurrentMenuBarHeader;
                ControlCoordinator.MenuInputState beforeDismiss = coordinator.CaptureMenuInputState();
                bool modeCurrent = header is not null && IsMenuBarModeCurrent(beforeDismiss, coordinator) &&
                    ReferenceEquals(beforeDismiss.Focus, header);
                bool dismissed = window.DismissMenu(restoreFocus: true);
                if (dismissed && modeCurrent && _modeState == default && IsCurrentOwner(window, coordinator) && ReferenceEquals(window._menuBarSession, session) &&
                    coordinator.IsMenuInputStateCurrent(session.LastDismissedState) &&
                    ReferenceEquals(session.LastDismissedState.Focus, header) && window.ActiveMenuSession?.IsModal != true)
                {
                    coordinator.TryRestoreMenuFocus(session.LastDismissedState, mode.ReturnFocus.Control,
                        mode.ReturnFocus.AttachmentVersion, session.LastDismissedState.OperationSerial, out _);
                }
                return true;
            }

            if (_modeState.Active)
            {
                ExitMode(restoreTarget: true);
                return true;
            }

            Button? first = FirstEligibleMenuBarHeader(coordinator.IsMenuBarHeaderEligible);
            if (first is null) return IsCurrentOwner(window, coordinator);
            long attachment = first.AttachmentVersion;
            if (!TryReserveActivation(first, out long operationSerial, out ControlCoordinator.MenuInputState expected)) return true;
            ControlCoordinator.MenuInputCompletion result = coordinator.TryFocusMenuBarHeader(first, registrationId,
                expected, operationSerial, out ControlCoordinator.MenuInputState focused);
            if (result != ControlCoordinator.MenuInputCompletion.Completed || !IsCurrentHeader(window, first, attachment, coordinator) ||
                !coordinator.IsMenuInputStateCurrent(focused)) return true;
            BeginMode(first, attachment, (expected.Focus, expected.FocusAttachment), focused, coordinator, operationSerial);
            return true;
        }

        internal bool HandleModeKey(MenuKeyInput key, bool repeat, UiKeyModifiers modifiers)
        {
            UiWindow? window = _owner;
            if (window is null) return false;
            if (window._menuSession?.IsModal == true || window._popupSession?.IsModal == true)
                return false;
            if (window._menuBarSession?.IsModal == true) return false;
            UiNativeInputFacts nativeFacts = window._native?.ReadInputFacts() ?? default;
            if (window._state != UiWindowState.Open || window._interactionsStopped || !nativeFacts.HostAlive || !nativeFacts.Active ||
                !nativeFacts.KeyboardFocused || nativeFacts.NativeGestureActive || nativeFacts.NativeInputBlocked ||
                window._coordinator is not { } coordinator || !IsCurrentOwner(window, coordinator)) return false;
            ControlCoordinator.MenuInputState currentFocus = coordinator.CaptureMenuInputState();
            bool focusedHeader = currentFocus.Focus is Button currentHeader && FindMenuBarEntry(currentHeader) is not null &&
                !currentHeader.IsDisposed && currentFocus.FocusAttachment == currentHeader.AttachmentVersion;
            if (focusedHeader) SelectMenuBarHeader((Button)currentFocus.Focus!);
            bool modeCurrent = focusedHeader && IsMenuBarModeCurrent(currentFocus, coordinator);
            bool ownedSpaceRepeat = _modeState.Active && key == MenuKeyInput.Space && repeat && modifiers == UiKeyModifiers.None &&
                focusedHeader && coordinator.IsOwnedMenuBarSpaceCapture(CurrentMenuBarHeader!, registrationId,
                    _modeState.OperationSerial, _modeState.FocusRevision, _modeState.InputRevision, _modeState.InteractionGeneration);
            MenuBarModeState modeBeforeKey = _modeState;
            MenuBarKeyAction decision = DecideMenuBarKey(key, repeat, modifiers, focusedHeader, modeCurrent, ownedSpaceRepeat);
            switch (decision)
            {
                case MenuBarKeyAction.Open:
                    if (CurrentMenuBarHeader is { IsDisposed: false } openHeader)
                    {
                    QueueOpen(openHeader);
                    CompletePendingOpen();
                    }
                    return true;
                case MenuBarKeyAction.Invoke:
                    if (CurrentMenuBarHeader is { IsDisposed: false } invokeHeader) InvokeHeaderFromEnter(invokeHeader);
                    return true;
                case MenuBarKeyAction.MovePrevious:
                case MenuBarKeyAction.MoveNext:
                    MoveFocus(decision == MenuBarKeyAction.MoveNext);
                    return true;
                case MenuBarKeyAction.Exit:
                    ExitMode(restoreTarget: true);
                    return true;
                case MenuBarKeyAction.FocusNext:
                    ControlCoordinator.MenuInputState tabState = coordinator.CaptureMenuInputState();
                    if (IsMenuBarModeStateCurrent(modeBeforeKey, tabState, coordinator))
                        coordinator.FocusNextFromMenu(tabState, (modifiers & UiKeyModifiers.Shift) != 0,
                            tabState.OperationSerial, out _);
                    return true;
                case MenuBarKeyAction.Consume:
                    return true;
                case MenuBarKeyAction.NotHandled:
                case MenuBarKeyAction.Pass:
                default:
                    return false;
            }
        }

        private void ExitMode(bool restoreTarget)
        {
            UiWindow? window = _owner;
            if (window is null || !_modeState.Active) return;
            MenuBarModeState mode = _modeState;
            bool continuationCurrent = false;
            ControlCoordinator.MenuInputState currentState = default;
            if (window._state == UiWindowState.Open && window._coordinator is { } coordinator &&
                CurrentMenuBarHeader is { IsDisposed: false } currentHeader)
            {
                currentState = coordinator.CaptureMenuInputState();
                continuationCurrent = ReferenceEquals(currentState.Focus, currentHeader) &&
                    IsMenuBarModeStateCurrent(mode, currentState, coordinator);
            }
            RetireMenuBarMode();
            window._native?.Invalidate();
            if (restoreTarget && continuationCurrent && IsCurrentOwner(window, window._coordinator) &&
                window._coordinator is { } restoreCoordinator && restoreCoordinator.IsMenuInputStateCurrent(currentState))
                restoreCoordinator.TryRestoreMenuFocus(currentState, mode.ReturnFocus.Control,
                    mode.ReturnFocus.AttachmentVersion, mode.OperationSerial, out _);
        }

        private void MoveFocus(bool next)
        {
            UiWindow? window = _owner;
            if (window?._coordinator is not { } coordinator ||
                CurrentMenuBarHeader is not { } current || !IsCurrentOwner(window, coordinator)) return;
            MenuBarModeState beforeMode = _modeState;
            ControlCoordinator.MenuInputState before = coordinator.CaptureMenuInputState();
            if (!ReferenceEquals(before.Focus, current) || before.FocusAttachment != current.AttachmentVersion ||
                beforeMode.Active && !IsMenuBarModeStateCurrent(beforeMode, before, coordinator)) return;
            Button? destination = NextEligibleMenuBarHeader(current, next, coordinator.IsMenuBarHeaderEligible);
            if (destination is null || ReferenceEquals(destination, current) || !IsCurrentOwner(window, coordinator) ||
                _modeState != beforeMode || !ReferenceEquals(CurrentMenuBarHeader, current) ||
                !coordinator.IsMenuInputStateCurrent(before)) return;
            long attachment = destination.AttachmentVersion;
            long operation = coordinator.ReserveMenuOperation();
            ControlCoordinator.MenuInputState expected = coordinator.CaptureMenuInputState();
            if (!IsCurrentHeader(window, destination, attachment, coordinator) ||
                expected != (before with { OperationSerial = operation })) return;
            if (coordinator.TryFocusMenuBarHeader(destination, registrationId, expected, operation, out var focused) !=
                ControlCoordinator.MenuInputCompletion.Completed || !IsCurrentHeader(window, destination, attachment, coordinator) ||
                !coordinator.IsMenuInputStateCurrent(focused) || _modeState != beforeMode ||
                !ReferenceEquals(CurrentMenuBarHeader, current)) return;
            var state = coordinator.CaptureKeyboardFocus();
            if (!IsCurrentHeader(window, destination, attachment, coordinator) ||
                !ReferenceEquals(state.Control, destination) || state.AttachmentVersion != attachment ||
                !coordinator.IsMenuInputStateCurrent(focused)) return;
            _currentMenuBarEntry = FindMenuBarEntry(destination)!;
            if (beforeMode.Active)
                _modeState = beforeMode with { FocusRevision = state.FocusRevision, InputRevision = state.InputRevision,
                    InteractionGeneration = coordinator.InteractionGeneration, OperationSerial = operation };
            window._native?.Invalidate();
        }

        internal void ObserveState()
        {
            UiWindow? window = _owner;
            if (window is null || !IsCurrentOwner(window, window._coordinator)) return;
            if (OpenSession is { } openSession &&
                (!ReferenceEquals(openSession, Session) || !openSession.IsOpen))
                ClearPopupOpen(openSession);
            if (window._menuBarRegistrationAlive && window._coordinator is { } currentCoordinator)
                foreach (UiMenuBarEntry entry in _menuBarEntries)
                    if (!entry.Header.IsMenuBarHeaderRole) currentCoordinator.IsMenuBarHeaderEligible(entry.Header);
            if (!IsCurrentOwner(window, window._coordinator) || CurrentMenuBarHeader is not { IsDisposed: false } header ||
                window._coordinator is not { } coordinator || !coordinator.IsMenuBarHeaderEligible(header))
            {
                if (IsCurrentOwner(window, window._coordinator)) CancelPendingOpen();
                RetireMenuBarMode();
                return;
            }
            if (_modeState.Active && window._menuBarSession?.IsModal != true &&
                !ReferenceEquals(coordinator.CaptureMenuInputState().Focus, header)) RetireMenuBarMode();
        }

        internal void InvokeHeaderFromEnter(Button header)
        {
            UiWindow? window = _owner;
            if (window?._coordinator is not { } coordinator || window._menuKeyDebt is not null ||
                !TryReserveActivation(header, out long operationSerial, out _) || !IsCurrentOwner(window, coordinator)) return;
            window._menuKeyDebt = new(operationSerial, registrationId, MenuKeyDebtSource.HeaderEnter, true, true, null);
            if (!coordinator.TryInvoke(header)) window.RetireMenuKeyDebt(operationSerial);
            else CompletePendingOpen();
        }

        internal bool TryInvokeHeader(Button header, Func<bool> lastAdmission)
        {
            UiWindow? window = _owner;
            if (window?._coordinator is not { } coordinator || !IsCurrentOwner(window, coordinator) ||
                !TryReserveActivation(header, out long operationSerial, out ControlCoordinator.MenuInputState expected)) return false;
            long attachment = header.AttachmentVersion;
            SelectMenuBarHeader(header);
            if (coordinator.TryFocusMenuBarHeader(header, registrationId, expected, operationSerial,
                    out ControlCoordinator.MenuInputState focused) != ControlCoordinator.MenuInputCompletion.Completed ||
                !IsCurrentHeader(window, header, attachment, coordinator) || !coordinator.IsMenuInputStateCurrent(focused)) return false;
            bool invoked = coordinator.TryInvoke(header, lastAdmission: lastAdmission);
            CompletePendingOpen();
            return invoked;
        }

        internal bool SwitchHeader(ContextMenuSession session, bool next)
        {
            UiWindow? window = _owner;
            if (window?._coordinator is not { } coordinator || !IsCurrentOwner(window, coordinator) ||
                !ReferenceEquals(window._menuBarSession, session) || !session.IsModal ||
                session.Target is not Button source || !ReferenceEquals(CurrentMenuBarHeader, source)) return false;
            long sessionVersion = session.SessionVersion;
            Button? destination = NextEligibleMenuBarHeader(source, next, coordinator.IsMenuBarHeaderEligible, requireCurrent: true);
            return destination is not null && _menuBarEntries.Count >= 2 && !ReferenceEquals(destination, source) &&
                ReferenceEquals(window._menuBarSession, session) && session.IsModal &&
                session.SessionVersion == sessionVersion && ReferenceEquals(CurrentMenuBarHeader, source) &&
                SwitchHeaderTo(session, destination, sessionVersion);
        }

        private bool SwitchHeaderTo(ContextMenuSession session, Button destination, long sessionVersion)
        {
            UiWindow? window = _owner;
            if (window?._coordinator is not { } coordinator || !IsCurrentOwner(window, coordinator) ||
                !ReferenceEquals(window._menuBarSession, session) || !session.IsModal ||
                session.SessionVersion != sessionVersion || session.Target is not Button source ||
                !ReferenceEquals(CurrentMenuBarHeader, source)) return false;
            long sourceAttachment = source.AttachmentVersion;
            if (session.TargetAttachment != sourceAttachment) return false;
            if (ReferenceEquals(destination, source) || FindMenuBarEntry(destination) is null) return false;
            long destinationAttachment = destination.AttachmentVersion;
            var savedFocus = session.SavedFocus;
            if (!window.DismissMenu(restoreFocus: false)) return false;
            ControlCoordinator.MenuInputState dismissedState = session.LastDismissedState;
            bool OwnsDismissal() => IsCurrentOwner(window, coordinator) &&
                ReferenceEquals(window._menuBarSession, session) && session.SessionVersion == sessionVersion &&
                !session.IsModal && session.LastDismissedState == dismissedState &&
                ReferenceEquals(CurrentMenuBarHeader, source) && !source.IsDisposed &&
                source.AttachmentVersion == sourceAttachment && coordinator.IsMenuInputStateCurrent(dismissedState);
            if (!OwnsDismissal() ||
                session.Target.IsDisposed || source.AttachmentVersion != sourceAttachment ||
                !IsCurrentHeader(window, destination, destinationAttachment, coordinator) || !OwnsDismissal()) return false;
            if (window._menuBarRegistrationToken is { } registration) registration.Session = null;
            session.Dispose();
            bool OwnsEmptySlot() => IsCurrentOwner(window, coordinator) && window._menuBarSession is null &&
                session.SessionVersion == sessionVersion && !session.IsModal &&
                session.LastDismissedState == dismissedState;
            if (!OwnsEmptySlot() || !coordinator.IsMenuInputStateCurrent(dismissedState)) return false;
            RetireMenuBarMode();
            bool destinationCurrent = IsCurrentHeader(window, destination, destinationAttachment, coordinator);
            if (!destinationCurrent || !OwnsEmptySlot() || !coordinator.IsMenuInputStateCurrent(dismissedState)) return false;
            SelectMenuBarHeader(destination);
            ControlCoordinator.MenuInputState before = coordinator.CaptureMenuInputState();
            long operation = coordinator.ReserveMenuOperation();
            ControlCoordinator.MenuInputState expected = coordinator.CaptureMenuInputState();
            if (expected != (before with { OperationSerial = operation }) || !OwnsEmptySlot() ||
                !IsCurrentHeader(window, destination, destinationAttachment, coordinator) || !OwnsEmptySlot()) return false;
            ControlCoordinator.MenuInputCompletion focusResult = coordinator.TryFocusMenuBarHeader(destination,
                registrationId, expected, operation, out var focused);
            bool focusedHeaderCurrent = IsCurrentHeader(window, destination, destinationAttachment, coordinator);
            if (focusResult != ControlCoordinator.MenuInputCompletion.Completed || !focusedHeaderCurrent ||
                !OwnsEmptySlot() || !coordinator.IsMenuInputStateCurrent(focused)) return false;
            var entered = coordinator.CaptureKeyboardFocus();
            if (!ReferenceEquals(entered.Control, destination) || entered.AttachmentVersion != destinationAttachment ||
                !coordinator.IsMenuInputStateCurrent(focused) ||
                !IsCurrentHeader(window, destination, destinationAttachment, coordinator) || !OwnsEmptySlot() ||
                !coordinator.IsMenuInputStateCurrent(focused)) return false;
            _modeState = new(true, savedFocus, entered.FocusRevision, entered.InputRevision,
                coordinator.InteractionGeneration, operation);
            var snapshot = new MenuBarActivationSnapshot(0, operation, destination, registrationId, destinationAttachment,
                focused.Focus, focused.FocusAttachment, focused.FocusRevision, focused.InputRevision,
                focused.InteractionGeneration, window._interactionGeometryRevision, savedFocus);
            if (!OwnsEmptySlot() || !IsCurrentHeader(window, destination, destinationAttachment, coordinator) ||
                !OwnsEmptySlot() || !coordinator.IsMenuInputStateCurrent(focused)) return false;
            QueueOpen(destination, snapshot);
            CompletePendingOpen();
            return true;
        }

        private bool TryGetPointerHeaderDestination(ContextMenuSession session, double x, double y,
            out Button? destination, out long contentRevision)
        {
            destination = null;
            contentRevision = 0;
            UiWindow? window = _owner;
            if (window?._coordinator is not { } coordinator || !IsCurrentOwner(window, coordinator) ||
                !ReferenceEquals(window._menuBarSession, session) || !session.IsModal || session.Contains(x, y) ||
                !coordinator.TryGetActualHitPlacement(x, y, out Control? hit, out _, out _, out contentRevision) ||
                hit is not Button header || ReferenceEquals(header, session.Target) || FindMenuBarEntry(header) is null ||
                !coordinator.IsMenuBarHeaderEligible(header) || !coordinator.IsCurrentActualHit(header, x, y, contentRevision))
                return false;
            destination = header;
            return true;
        }

        internal bool TrySwitchHeaderOnPointerMove(ContextMenuSession session, double x, double y)
        {
            UiWindow? window = _owner;
            if (window?._coordinator is not { } coordinator || !IsCurrentOwner(window, coordinator) ||
                !ReferenceEquals(window._menuBarSession, session) || !session.IsOpen ||
                session.HasTrackedPointerPress || session.HasConsumedReleases ||
                ReferenceEquals(window._nativePointerCaptureOwner, session) ||
                session.Target is not Button source || !ReferenceEquals(CurrentMenuBarHeader, source)) return false;
            long sessionVersion = session.SessionVersion;
            long sourceAttachment = source.AttachmentVersion;
            if (session.TargetAttachment != sourceAttachment) return false;
            if (!TryGetPointerHeaderDestination(session, x, y, out Button? destination, out long contentRevision))
            {
                // Hit resolution can complete layout and invoke application callbacks.
                return !IsCurrentOwner(window, coordinator) || !ReferenceEquals(window._menuBarSession, session) ||
                    !session.IsModal || session.SessionVersion != sessionVersion ||
                    !ReferenceEquals(CurrentMenuBarHeader, source) || source.IsDisposed ||
                    source.AttachmentVersion != sourceAttachment || session.TargetAttachment != sourceAttachment;
            }
            if (!IsCurrentOwner(window, coordinator) || !ReferenceEquals(window._menuBarSession, session) ||
                !session.IsModal || session.SessionVersion != sessionVersion || !ReferenceEquals(session.Target, source) ||
                !ReferenceEquals(CurrentMenuBarHeader, source) || source.IsDisposed ||
                source.AttachmentVersion != sourceAttachment || session.TargetAttachment != sourceAttachment)
                return true;
            long destinationAttachment = destination!.AttachmentVersion;
            bool destinationCurrent = IsCurrentHeader(window, destination, destinationAttachment, coordinator);
            bool hitCurrent = coordinator.IsCurrentActualHit(destination, x, y, contentRevision);
            if (!IsCurrentOwner(window, coordinator) || !ReferenceEquals(window._menuBarSession, session) ||
                !session.IsModal || session.SessionVersion != sessionVersion || !ReferenceEquals(session.Target, source) ||
                !ReferenceEquals(CurrentMenuBarHeader, source) || source.IsDisposed ||
                source.AttachmentVersion != sourceAttachment || session.TargetAttachment != sourceAttachment) return true;
            if (!destinationCurrent || !hitCurrent) return false;
            _ = SwitchHeaderTo(session, destination, sessionVersion);
            return true;
        }

        internal bool TryHandoffPointer(ContextMenuSession session, double x, double y, out bool outerResult)
        {
            outerResult = true;
            UiWindow? window = _owner;
            if (window?._coordinator is not { } coordinator || !TryGetPointerHeaderDestination(session, x, y,
                out Button? destination, out _) || destination is null) return false;
            if (session.Target is not Button source) return false;
            long sourceAttachment = source.AttachmentVersion;
            if (session.TargetAttachment != sourceAttachment) return false;
            long destinationAttachment = destination.AttachmentVersion;
            var savedFocus = session.SavedFocus;
            if (!window.DismissMenu(restoreFocus: false) || !coordinator.IsMenuInputStateCurrent(session.LastDismissedState) ||
                !IsCurrentOwner(window, coordinator) || !ReferenceEquals(window._menuBarSession, session) ||
                source.IsDisposed || source.AttachmentVersion != sourceAttachment ||
                !IsCurrentHeader(window, destination, destinationAttachment, coordinator)) return true;
            if (window._menuBarRegistrationToken is { } registration) registration.Session = null;
            session.Dispose();
            if (!IsCurrentOwner(window, coordinator) || window._menuBarSession is not null ||
                !coordinator.IsMenuInputStateCurrent(session.LastDismissedState) ||
                !IsCurrentHeader(window, destination, destinationAttachment, coordinator)) return true;
            RetireMenuBarMode();
            SetPointerHandoff(destination, destinationAttachment, savedFocus);
            outerResult = false;
            return true;
        }

        internal void DismissForTab(ContextMenuSession session, bool reverse)
        {
            UiWindow? window = _owner;
            if (window is null || !ReferenceEquals(window._menuBarSession, session) || !session.IsModal ||
                !IsCurrentOwner(window, window._coordinator) || session.Target is not Button header ||
                !ReferenceEquals(CurrentMenuBarHeader, header)) return;
            long attachment = header.AttachmentVersion;
            ControlCoordinator? coordinator = window._coordinator;
            session.SetSavedFocus(header, attachment);
            RetireMenuBarMode();
            bool dismissed = window.DismissMenu(restoreFocus: true);
            if (!dismissed || !IsCurrentOwner(window, coordinator) || !ReferenceEquals(window._menuBarSession, session) ||
                _modeState != default ||
                !ReferenceEquals(session.Target, header) || header.IsDisposed || header.AttachmentVersion != attachment ||
                !ReferenceEquals(session.LastDismissedState.Focus, header) ||
                session.LastDismissedState.FocusAttachment != attachment || window._state != UiWindowState.Open ||
                window.ActiveMenuSession?.IsModal == true || coordinator is null ||
                !coordinator.IsMenuInputStateCurrent(session.LastDismissedState) ||
                !IsCurrentHeader(window, header, attachment, coordinator) ||
                !coordinator.IsMenuInputStateCurrent(session.LastDismissedState)) return;
            coordinator.FocusNextFromMenu(session.LastDismissedState, reverse,
                session.LastDismissedState.OperationSerial, out _);
        }

        internal MenuBarKeyAction DecideMenuBarKey(MenuKeyInput key, bool repeat, UiKeyModifiers modifiers,
            bool focusedHeader, bool modeCurrent, bool ownedSpaceRepeat)
        {
            bool active = _modeState.Active;
            if (active && !modeCurrent && !ownedSpaceRepeat)
            {
                RetireMenuBarMode();
                return MenuBarKeyAction.NotHandled;
            }
            if (active && !focusedHeader)
            {
                RetireMenuBarMode();
                return MenuBarKeyAction.NotHandled;
            }
            if (!active && focusedHeader && key == MenuKeyInput.Down && !repeat && modifiers == UiKeyModifiers.None)
                return MenuBarKeyAction.Open;
            if (!active && focusedHeader && key == MenuKeyInput.Enter && !repeat && modifiers == UiKeyModifiers.None)
                return MenuBarKeyAction.Invoke;
            if (!active && focusedHeader && key is (MenuKeyInput.Left or MenuKeyInput.Right) && !repeat && modifiers == UiKeyModifiers.None)
                return key == MenuKeyInput.Right ? MenuBarKeyAction.MoveNext : MenuBarKeyAction.MovePrevious;
            if (!active) return MenuBarKeyAction.NotHandled;
            if (key == MenuKeyInput.Space && modifiers == UiKeyModifiers.None) return MenuBarKeyAction.Pass;
            if (repeat || modifiers != UiKeyModifiers.None && !(key == MenuKeyInput.Tab && modifiers == UiKeyModifiers.Shift))
                return MenuBarKeyAction.Consume;
            switch (key)
            {
                case MenuKeyInput.Escape: return MenuBarKeyAction.Exit;
                case MenuKeyInput.Down: return MenuBarKeyAction.Open;
                case MenuKeyInput.Enter: return MenuBarKeyAction.Invoke;
                case MenuKeyInput.Tab:
                    RetireMenuBarMode();
                    return MenuBarKeyAction.FocusNext;
                case MenuKeyInput.Left: return MenuBarKeyAction.MovePrevious;
                case MenuKeyInput.Right: return MenuBarKeyAction.MoveNext;
                case MenuKeyInput.Up:
                case MenuKeyInput.Other: return MenuBarKeyAction.Consume;
                case MenuKeyInput.Space: return MenuBarKeyAction.Pass;
                default: return MenuBarKeyAction.NotHandled;
            }
        }

        internal IReadOnlyList<UiMenuBarEntry> MenuBarEntries => _menuBarEntries;
        internal Button? CurrentMenuBarHeader => _currentMenuBarEntry?.Header;
        internal Func<IReadOnlyList<UiMenuItem>?>? CurrentMenuBarActions => _currentMenuBarEntry?.Items;

        internal void SetMenuBarEntries(UiMenuBarEntry[] entries)
        {
            _menuBarEntries = Array.AsReadOnly(entries);
            if (_menuBarEntries.Count != 0) SelectMenuBarHeader(_menuBarEntries[0].Header);
        }

        internal UiMenuBarEntry? FindMenuBarEntry(Button header) =>
            _menuBarEntries.FirstOrDefault(entry => ReferenceEquals(entry.Header, header));

        internal LogicalBounds? ResolvePopupPlacement(ControlCoordinator coordinator, LogicalBounds client)
        {
            UiWindow? window = _owner;
            if (window is null || !IsCurrentOwner(window, coordinator)) return null;
            double headerBottom = client.Y;
            bool foundVisibleHeader = false;
            foreach (UiMenuBarEntry entry in _menuBarEntries)
            {
                if (!coordinator.TryGetDisplayPlacement(entry.Header, out LogicalBounds bounds, out LogicalBounds clip,
                    completedLayoutOnly: true, requireEnabled: false)) continue;
                LogicalBounds visible = bounds.Intersect(clip).Intersect(client);
                if (visible.Width <= 0 || visible.Height <= 0) continue;
                foundVisibleHeader = true;
                headerBottom = Math.Max(headerBottom, visible.Bottom);
            }
            return foundVisibleHeader
                ? new LogicalBounds(client.X, headerBottom, client.Width, Math.Max(0, client.Bottom - headerBottom))
                : null;
        }

        internal bool SelectMenuBarHeader(Button header)
        {
            UiMenuBarEntry? entry = FindMenuBarEntry(header);
            if (entry is null) return false;
            _currentMenuBarEntry = entry;
            return true;
        }

        internal void ClearMenuBarEntries()
        {
            RetireMenuBarMode();
            _menuBarEntries = [];
            _currentMenuBarEntry = null;
        }

        internal Button? FirstEligibleMenuBarHeader(Func<Button, bool> isEligible) =>
            _menuBarEntries.Select(entry => entry.Header).FirstOrDefault(isEligible);

        internal Button? NextEligibleMenuBarHeader(Button current, bool next, Func<Button, bool> isEligible,
            bool requireCurrent = false)
        {
            Button[] eligible = _menuBarEntries.Select(entry => entry.Header).Where(isEligible).ToArray();
            if (eligible.Length == 0) return null;
            int index = Array.FindIndex(eligible, header => ReferenceEquals(header, current));
            if (requireCurrent && index < 0) return null;
            int destination = index < 0 ? 0 : (index + (next ? 1 : eligible.Length - 1)) % eligible.Length;
            return eligible[destination];
        }

        public void Dispose()
        {
            UiWindow? window = _owner;
            if (window is null) return;
            window.VerifyInteractionThread();
            long currentId = window._menuBarRegistrationId;
            if (currentId != registrationId)
            { Interlocked.Exchange(ref _owner, null); return; }
            using var operation = window.EnterOperation();
            Interlocked.Exchange(ref _owner, null);
            ContextMenuSession? session = window._menuBarSession;
            ControlCoordinator? retirementCoordinator = window._coordinator;
            ControlCoordinator.MenuSuspension? retirementReceipt = session?.Suspension;
            var retirementFocus = session?.SavedFocus ?? default;
            object? retirementCaptureOwner = window._nativePointerCaptureOwner;
            long retirementCaptureGeneration = window._nativePointerCaptureGeneration;
            bool transferredSuspension = retirementReceipt is { WasSuspended: true } receipt &&
                retirementCoordinator?.TakeMenuSuspensionForRetirement(receipt) == true;
                MenuBarModeState mode = _modeState;
                bool restoreModeTarget = mode.Active && session?.IsModal != true;
                var savedModeTarget = mode.ReturnFocus;
                ControlCoordinator? modeCoordinator = window._coordinator;
                ControlCoordinator.MenuInputState modeCheckpoint = modeCoordinator?.CaptureMenuInputState() ?? default;
                restoreModeTarget &= modeCoordinator is not null && CurrentMenuBarHeader is { } modeHeader &&
                    ReferenceEquals(modeCheckpoint.Focus, modeHeader) &&
                    modeCheckpoint.FocusRevision == mode.FocusRevision &&
                    modeCheckpoint.InputRevision == mode.InputRevision &&
                    modeCheckpoint.InteractionGeneration == mode.InteractionGeneration &&
                    modeCheckpoint.OperationSerial == mode.OperationSerial &&
                    modeCoordinator.IsMenuInputStateCurrent(modeCheckpoint);
                long modeOperationSerial = mode.OperationSerial;
                RetireMenuBarMode();
                foreach (UiMenuBarEntry entry in _menuBarEntries)
                {
                    if (entry.Header.ClickDispatching == OnClickDispatching) entry.Header.ClickDispatching = null;
                    if (entry.Header.ClickDispatched == OnClickDispatched) entry.Header.ClickDispatched = null;
                }
                Button? header = CurrentMenuBarHeader;
                if (session?.Target is Button popupHeader)
                    window._coordinator?.SetMenuBarHeaderPopupOpen(popupHeader, registrationId, false);
                Session = null;
                _openSession = null;
                window._menuBarRegistrationAlive = false;
                ClearMenuBarEntries();
                window._menuBarRegistrationToken = null;
                ClearPointerHandoff();
                RetirePendingOpen();
                if (window._menuKeyDebt is { Source: MenuKeyDebtSource.HeaderEnter } headerDebt &&
                    headerDebt.RegistrationId == registrationId) window._menuKeyDebt = null;
                if (window._menuKeyDebt is { Source: MenuKeyDebtSource.MenuActionEnter } barActionDebt &&
                    barActionDebt.RegistrationId == registrationId)
                    window._menuKeyDebt = null;
                if (header is not null) modeCoordinator?.ClearMenuBarHeader(header, registrationId);
                if (restoreModeTarget && modeCoordinator is not null)
                    modeCoordinator.TryRestoreMenuFocus(modeCheckpoint, savedModeTarget.Control, savedModeTarget.AttachmentVersion,
                        modeOperationSerial, out _);
            Exception? failure = null;
            if (transferredSuspension && retirementReceipt is { } ownedReceipt && session is not null)
            {
                try
                {
                    ControlCoordinator? coordinator = window._coordinator;
                    bool RegistrationRetired() => !window._menuBarRegistrationAlive &&
                        window._menuBarRegistrationId == registrationId && window._menuBarRegistrationToken?.CurrentMenuBarHeader is null;
                    bool captureUnchanged = ReferenceEquals(window._nativePointerCaptureOwner, retirementCaptureOwner) &&
                        window._nativePointerCaptureGeneration == retirementCaptureGeneration;
                    if (RegistrationRetired() && captureUnchanged && coordinator is not null && ReferenceEquals(coordinator, retirementCoordinator) &&
                        window._state == UiWindowState.Open && window._geometry is not null)
                    {
                        object? expectedCleanupOwner = ReferenceEquals(retirementCaptureOwner, session) ? null : retirementCaptureOwner;
                        long expectedCleanupGeneration = ReferenceEquals(retirementCaptureOwner, session)
                            ? unchecked(retirementCaptureGeneration + 1) : retirementCaptureGeneration;
                        bool RetirementStillOwned() => window._state == UiWindowState.Open && !window._interactionsStopped &&
                            ReferenceEquals(window._coordinator, coordinator) && RegistrationRetired() &&
                            ReferenceEquals(window._nativePointerCaptureOwner, expectedCleanupOwner) &&
                            window._nativePointerCaptureGeneration == expectedCleanupGeneration &&
                            coordinator.IsMenuInputStateCurrent(ownedReceipt.LastOwnedState);
                        ControlCoordinator.MenuInputCompletion retired = session.RetireForHeaderReconciliation(ownedReceipt,
                            window.CreateMenuOperationContext(MenuInvocation.Pointer, 0, 0, session), RetirementStillOwned);
                        bool captureStillOwned = ReferenceEquals(retirementCaptureOwner, session)
                            ? window._nativePointerCaptureOwner is null && window._nativePointerCaptureGeneration == unchecked(retirementCaptureGeneration + 1)
                            : ReferenceEquals(window._nativePointerCaptureOwner, retirementCaptureOwner) &&
                                window._nativePointerCaptureGeneration == retirementCaptureGeneration;
                        if (retired == ControlCoordinator.MenuInputCompletion.Completed && captureStillOwned &&
                            RetirementStillOwned())
                        {
                            OverlayHostFacts facts = window.ReadWindowHostFacts();
                            if (facts.HostAlive && facts.MainCoordinatorCurrent && ReferenceEquals(window._coordinator, coordinator) &&
                                RetirementStillOwned())
                                coordinator.TryResumeMenuInput(ownedReceipt, facts.KeyboardFocused,
                                    retirementFocus.Control, retirementFocus.AttachmentVersion, out _);
                        }
                    }
                }
                catch (Exception error) { failure = error; }
            }
            else if (session?.IsModal == true && window._state == UiWindowState.Open && window._coordinator is not null && window._geometry is not null)
            {
                try { session.Dismiss(window.CreateMenuOperationContext(MenuInvocation.Pointer, 0, 0, session), restoreSavedControl: true); }
                catch (Exception error) { failure = error; }
            }
            window.DisposeRetiredMenuSession(session, ref failure);
        }
    }

    private void VerifyInteractionThread()
    {
        if (_ownerThread != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("Window interactions are owner-thread-only.");
    }

    private void DisposeContentMenuRegistration(ContentMenuRegistration registration)
    {
        VerifyInteractionThread();
        if (!_contentMenuRegistrations.TryGetValue(registration.Target, out ContentMenuRegistration? current) ||
            !ReferenceEquals(current, registration))
        {
            registration.Invalidate();
            return;
        }

        using var operation = EnterOperation();
        ContentMenuOpening? opening = registration.Retire(this);
        if (opening is null || !ReferenceEquals(opening.Registration, registration) ||
            !ReferenceEquals(_menuSession, opening.Session)) return;

        ContextMenuSession session = opening.Session;
        ControlCoordinator? retirementCoordinator = _coordinator;
        ControlCoordinator.MenuSuspension? retirementReceipt = session.Suspension;
        var retirementFocus = session.SavedFocus;
        object? retirementCaptureOwner = _nativePointerCaptureOwner;
        long retirementCaptureGeneration = _nativePointerCaptureGeneration;
        bool transferredSuspension = retirementReceipt is { WasSuspended: true } receipt &&
            retirementCoordinator?.TakeMenuSuspensionForRetirement(receipt) == true;
        if (_menuKeyDebt is { Source: MenuKeyDebtSource.MenuActionEnter } menuDebt &&
            ReferenceEquals(menuDebt.Session, session)) _menuKeyDebt = null;
        _menuSession = null;
        opening.Retire(this);

        Exception? failure = null;
        if (transferredSuspension && retirementReceipt is { } ownedReceipt)
        {
            try
            {
                ControlCoordinator? coordinator = _coordinator;
                bool RegistrationRetired() => !_contentMenuRegistrations.TryGetValue(registration.Target,
                    out ContentMenuRegistration? candidate) || !ReferenceEquals(candidate, registration);
                bool captureUnchanged = ReferenceEquals(_nativePointerCaptureOwner, retirementCaptureOwner) &&
                    _nativePointerCaptureGeneration == retirementCaptureGeneration;
                if (RegistrationRetired() && captureUnchanged && coordinator is not null &&
                    ReferenceEquals(coordinator, retirementCoordinator) && _state == UiWindowState.Open && _geometry is not null)
                {
                    object? expectedCleanupOwner = ReferenceEquals(retirementCaptureOwner, session) ? null : retirementCaptureOwner;
                    long expectedCleanupGeneration = ReferenceEquals(retirementCaptureOwner, session)
                        ? unchecked(retirementCaptureGeneration + 1) : retirementCaptureGeneration;
                    bool RetirementStillOwned() => _state == UiWindowState.Open && !_interactionsStopped &&
                        ReferenceEquals(_coordinator, coordinator) && RegistrationRetired() &&
                        _menuSession is null && _activeContentMenuOpening is null &&
                        ReferenceEquals(_nativePointerCaptureOwner, expectedCleanupOwner) &&
                        _nativePointerCaptureGeneration == expectedCleanupGeneration &&
                        coordinator.IsMenuInputStateCurrent(ownedReceipt.LastOwnedState);
                    ControlCoordinator.MenuInputCompletion retired = session.RetireForHeaderReconciliation(ownedReceipt,
                        CreateMenuOperationContext(MenuInvocation.Pointer, 0, 0, session), RetirementStillOwned);
                    bool captureStillOwned = ReferenceEquals(retirementCaptureOwner, session)
                        ? _nativePointerCaptureOwner is null && _nativePointerCaptureGeneration == unchecked(retirementCaptureGeneration + 1)
                        : ReferenceEquals(_nativePointerCaptureOwner, retirementCaptureOwner) &&
                            _nativePointerCaptureGeneration == retirementCaptureGeneration;
                    if (retired == ControlCoordinator.MenuInputCompletion.Completed && captureStillOwned && RetirementStillOwned())
                    {
                        OverlayHostFacts facts = ReadWindowHostFacts();
                        if (facts.HostAlive && facts.MainCoordinatorCurrent && ReferenceEquals(_coordinator, coordinator) &&
                            RetirementStillOwned())
                            coordinator.TryResumeMenuInput(ownedReceipt, facts.KeyboardFocused,
                                retirementFocus.Control, retirementFocus.AttachmentVersion, out _);
                    }
                }
            }
            catch (Exception error) { failure = error; }
        }
        else if (session.IsModal && _state == UiWindowState.Open && _coordinator is not null && _geometry is not null)
        {
            try { session.Dismiss(CreateMenuOperationContext(MenuInvocation.Pointer, 0, 0, session), restoreSavedControl: true); }
            catch (Exception error) { failure = error; }
        }
        DisposeRetiredMenuSession(session, ref failure);
    }

    private void DisposeRetiredMenuSession(ContextMenuSession? session, ref Exception? failure)
    {
        session?.CancelConsumedReleases();
        try { session?.Dispose(); }
        catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
        try { if (session is not null) ReleaseOwnedPopupPointerCapture(session); }
        catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
        try { _native?.Invalidate(); }
        catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private void InvalidateMenuRegistration()
    {
        FormActionRegistration? defaultAction = _defaultButtonRegistration;
        FormActionRegistration? cancelAction = _cancelButtonRegistration;
        _defaultButtonRegistration = null;
        _cancelButtonRegistration = null;
        if (defaultAction is not null && !defaultAction.Button.IsDisposed)
            defaultAction.Button.SetFrameworkDefaultActionCue(false);
        defaultAction?.Invalidate();
        cancelAction?.Invalidate();
        ClearFormActionKeyDebts();
        foreach (ToolBarOverflowRegistration registration in _toolBarOverflowRegistrations.Values.ToArray())
            ForgetToolBarOverflowRegistration(registration);
        foreach (ContentMenuRegistration registration in _contentMenuRegistrations.Values)
            registration.Invalidate();
        _contentMenuRegistrations.Clear();
        _pendingPointerMenuOpen = null;
        _activeContentMenuOpening = null;
        MenuRegistration? menuBarRegistration = _menuBarRegistrationToken;
        if (menuBarRegistration?.OpenSession?.Target is Button popupHeader)
            _coordinator?.SetMenuBarHeaderPopupOpen(popupHeader, _menuBarRegistrationId, false);
        menuBarRegistration?.Invalidate();
        menuBarRegistration?.RetireMenuBarMode();
        _menuBarRegistrationAlive = false;
        if (menuBarRegistration is { } activeRegistration)
        {
            if (activeRegistration.CurrentMenuBarHeader is { } registeredHeader)
                _coordinator?.ClearMenuBarHeader(registeredHeader, _menuBarRegistrationId);
            foreach (UiMenuBarEntry entry in activeRegistration.MenuBarEntries)
            {
                if (entry.Header.ClickDispatching == activeRegistration.OnClickDispatching) entry.Header.ClickDispatching = null;
                if (entry.Header.ClickDispatched == activeRegistration.OnClickDispatched) entry.Header.ClickDispatched = null;
            }
            activeRegistration.ClearMenuBarEntries();
        }
        _menuKeyDebt = null;
    }

    private sealed partial class MenuRegistration
    {
        internal void Invalidate()
        {
            RetirePendingOpen();
            ClearPointerHandoff();
            ClearDispatchSnapshot();
            Interlocked.Exchange(ref _owner, null);
        }
    }

    internal sealed class ContentMenuRegistration(UiWindow owner, UiElement target,
        Func<IReadOnlyList<UiMenuItem>?> actions, long registrationId, Action? onInvalidated = null,
        bool explicitOpenOnly = false, Button? primary = null, Button? trigger = null) : IDisposable
    {
        internal readonly record struct PathStamp(UiNode Node, UiElement? Parent,
            long AttachmentVersion, long ParentLinkRevision);

        private UiWindow? _owner = owner;
        private Action? _onInvalidated = onInvalidated;
        internal UiElement Target { get; } = target;
        internal Func<IReadOnlyList<UiMenuItem>?> Actions { get; } = actions;
        internal long RegistrationId { get; } = registrationId;
        internal bool ExplicitOpenOnly { get; } = explicitOpenOnly;
        internal Button? Primary { get; } = primary;
        internal Button? Trigger { get; } = trigger;
        internal bool IsOwnedBy(UiWindow window) => ReferenceEquals(_owner, window);
        internal bool IsCurrent(UiWindow window) => IsOwnedBy(window) && !Target.IsDisposed && IsCurrentParts() &&
            window._contentMenuRegistrations.TryGetValue(Target, out ContentMenuRegistration? current) &&
            ReferenceEquals(current, this);

        internal bool IsCurrentSource(UiElement source, bool keyboard) => Primary is null ||
            ReferenceEquals(source, keyboard ? Primary : Trigger);

        private bool IsCurrentParts()
        {
            if (Primary is null || Trigger is null) return true;
            if (ReferenceEquals(Target, Primary) && ReferenceEquals(Primary, Trigger))
                return !Target.IsDisposed && Target.Parent is not null && Target.IsInputEligible;
            return !Primary.IsDisposed && !Trigger.IsDisposed && Primary.IsAttached && Trigger.IsAttached &&
                Target.IsInputEligible && Primary.IsInputEligible && Trigger.IsInputEligible &&
                IsDescendantOf(Primary, Target) && IsDescendantOf(Trigger, Target) &&
                ReferenceEquals(Trigger.ResolveInputFocusTarget(), Primary);
        }

        internal static bool TrySelect(UiWindow window, UiElement source,
            out ContentMenuRegistration? registration, out PathStamp[] path)
        {
            registration = null;
            var captured = new List<PathStamp>();
            for (UiNode? node = source; node is not null; node = node.Parent)
            {
                captured.Add(new(node, node.Parent, node.AttachmentVersion, node.ParentLinkRevision));
                if (node is not UiElement element || !window._contentMenuRegistrations.TryGetValue(element, out registration))
                    continue;
                if (registration.ExplicitOpenOnly)
                {
                    registration = null;
                    continue;
                }
                if (!registration.IsCurrent(window))
                {
                    registration = null;
                    path = [];
                    return false;
                }
                path = captured.ToArray();
                return true;
            }
            registration = null;
            path = [];
            return false;
        }

        internal bool TryCapturePath(UiElement source, out PathStamp[] path)
        {
            var captured = new List<PathStamp>();
            for (UiNode? node = source; node is not null; node = node.Parent)
            {
                captured.Add(new(node, node.Parent, node.AttachmentVersion, node.ParentLinkRevision));
                if (!ReferenceEquals(node, Target)) continue;
                path = captured.ToArray();
                return true;
            }
            path = [];
            return false;
        }

        internal ContentMenuOpening? Retire(UiWindow window)
        {
            if (!IsOwnedBy(window) || !window._contentMenuRegistrations.TryGetValue(Target,
                    out ContentMenuRegistration? current) || !ReferenceEquals(current, this))
            {
                Invalidate();
                return null;
            }
            if (window._pendingPointerMenuOpen is { } pending && ReferenceEquals(pending.Registration, this))
                window._pendingPointerMenuOpen = null;
            ContentMenuOpening? opening = ReferenceEquals(window._activeContentMenuOpening?.Registration, this)
                ? window._activeContentMenuOpening : null;
            window._contentMenuRegistrations.Remove(Target);
            Invalidate();
            return opening;
        }

        internal static bool IsCurrentPath(IReadOnlyList<PathStamp> path)
        {
            foreach (PathStamp stamp in path)
                if (stamp.Node.IsDisposed || stamp.Node.AttachmentVersion != stamp.AttachmentVersion ||
                    stamp.Node.ParentLinkRevision != stamp.ParentLinkRevision || !ReferenceEquals(stamp.Node.Parent, stamp.Parent))
                    return false;
            return path.Count > 0 && path[^1].Node is UiElement;
        }

        internal void Invalidate()
        {
            Interlocked.Exchange(ref _owner, null);
            Interlocked.Exchange(ref _onInvalidated, null)?.Invoke();
        }

        public void Dispose()
        {
            UiWindow? window = _owner;
            if (window is null) return;
            window.DisposeContentMenuRegistration(this);
        }
    }

    private sealed class FormActionRegistration(UiWindow owner, Button button, bool isCancel) : IDisposable
    {
        private UiWindow? _owner = owner;
        internal Button Button { get; } = button;
        internal bool IsCancel { get; } = isCancel;

        internal void Invalidate() => Interlocked.Exchange(ref _owner, null);

        public void Dispose()
        {
            UiWindow? window = _owner;
            if (window is null) return;
            window.VerifyInteractionThread();
            if (IsCancel)
            {
                if (ReferenceEquals(window._cancelButtonRegistration, this)) window._cancelButtonRegistration = null;
            }
            else if (ReferenceEquals(window._defaultButtonRegistration, this))
            {
                window._defaultButtonRegistration = null;
                if (!Button.IsDisposed) Button.SetFrameworkDefaultActionCue(false);
            }
            _owner = null;
        }
    }
}
