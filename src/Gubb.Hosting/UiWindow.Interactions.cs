using Gubb.Controls;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Hosting;

public abstract record UiMenuItem(string Label, bool Enabled);
public sealed record UiMenuAction(string Label, bool Enabled, Action Invoke) : UiMenuItem(Label, Enabled)
{
    public bool IsChecked { get; init; }
}
public sealed record UiMenuSeparator() : UiMenuItem(string.Empty, false);
public sealed record UiSubmenu(string Label, bool Enabled, IReadOnlyList<UiMenuItem> Items) : UiMenuItem(Label, Enabled);
public sealed record UiMenuBarEntry(Button Header, Func<IReadOnlyList<UiMenuItem>> Items);

public sealed partial class UiWindow
{
    private Control? _menuTarget;
    private Func<IReadOnlyList<UiMenuItem>?>? _menuActions;
    private ContextMenuSession? _menuSession;
    private bool _menuRegistrationAlive;
    private long _menuRegistrationId;
    private MenuRegistration? _menuRegistrationToken;
    private Button? _menuBarHeader;
    private Func<IReadOnlyList<UiMenuItem>?>? _menuBarActions;
    private IReadOnlyList<UiMenuBarEntry> _menuBarEntries = [];
    private ContextMenuSession? _menuBarSession;
    private ContextMenuSession? _menuBarOpenSession;
    private Button? _menuBarOpenHeader;
    private bool _menuBarRegistrationAlive;
    private long _menuBarRegistrationId;
    private MenuRegistration? _menuBarRegistrationToken;
    private MenuBarActivationSnapshot? _menuBarDispatchSnapshot;
    private long _menuBarDispatchSequence;
    private ClipboardAvailabilityScope? _clipboardAvailabilityScope;
    private (Control? Control, long AttachmentVersion)? _menuBarOpeningAvailabilityFocus;

    private sealed record ClipboardAvailabilityScope(ControlCoordinator Coordinator, ContextMenuSession Session,
        Control? ReturnFocus, long AttachmentVersion, long OperationSerial, long RegistrationId,
        bool MenuBar, long OpenGeneration);

    private sealed record MenuBarActivationSnapshot(long DispatchId, long OperationSerial, Button Header, long RegistrationId, long Attachment,
        Control? Focus, long FocusAttachment, long FocusRevision, long InputRevision, long InteractionGeneration, long GeometryRevision,
        (Control? Control, long AttachmentVersion)? OriginalReturnFocus = null);
    private (Button Header, long Attachment, long RegistrationId, (Control? Control, long AttachmentVersion) Focus)? _menuBarPointerHandoff;
    private long _interactionGeometryRevision;
    private bool _interactionsStopped;

    public IDisposable RegisterContextMenu(Control target, Func<IReadOnlyList<UiMenuAction>> actions)
    {
        ArgumentNullException.ThrowIfNull(actions);
        return RegisterContextMenu(target, () => actions() is { } items ? items.Cast<UiMenuItem>().ToArray() : null!);
    }

    public IDisposable RegisterContextMenu(Control target, Func<IReadOnlyList<UiMenuItem>> actions)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(actions);
        VerifyOpen();
        if (target.IsDisposed || target.OwnerThreadId != _ownerThread || !BelongsToContent(target))
            throw new ArgumentException("The context-menu target must be a live control in this window's content tree.", nameof(target));
        if (_menuRegistrationAlive) throw new InvalidOperationException("This window already has a content context menu.");
        _menuRegistrationAlive = true;
        long registrationId = ++_menuRegistrationId;
        _menuTarget = target;
        _menuActions = actions;
        return _menuRegistrationToken = new MenuRegistration(this, registrationId);
    }

    /// <summary>Registers an ordinary application button as this window's menu-bar header.</summary>
    public IDisposable RegisterMenuBar(Button header, Func<IReadOnlyList<UiMenuItem>> actions)
    {
        ArgumentNullException.ThrowIfNull(header);
        ArgumentNullException.ThrowIfNull(actions);
        return RegisterMenuBar([new UiMenuBarEntry(header, actions)]);
    }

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
        _menuBarEntries = Array.AsReadOnly(snapshot);
        _menuBarHeader = snapshot[0].Header;
        _menuBarActions = snapshot[0].Items;
        foreach (UiMenuBarEntry entry in snapshot)
        {
            entry.Header.ClickDispatching = OnMenuBarClickDispatching;
            entry.Header.ClickDispatched = OnMenuBarClickDispatched;
        }
        return _menuBarRegistrationToken = new MenuRegistration(this, registrationId, menuBar: true);
    }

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
                    result[i] = new MenuAction(action.Label, action.Enabled, action.Invoke, IsChecked: action.IsChecked);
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
                            UiMenuAction action => new MenuAction(action.Label, action.Enabled, action.Invoke, IsChecked: action.IsChecked),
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
        bool menuBar, long registrationId, long openGeneration)
    {
        if (coordinator is null) return SnapshotMenuItems(provider?.Invoke());
        ClipboardAvailabilityScope? prior = _clipboardAvailabilityScope;
        _clipboardAvailabilityScope = new(coordinator, session, returnFocus.Control, returnFocus.AttachmentVersion,
            coordinator.MenuOperationSerial, registrationId, menuBar, openGeneration);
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
                _menuBarOpenGeneration == scope.OpenGeneration && ReferenceEquals(_menuBarSession, scope.Session) &&
                ReferenceEquals(_menuBarHeader, scope.Session.Target)
            : _menuRegistrationAlive && _menuRegistrationId == scope.RegistrationId &&
                ReferenceEquals(_menuSession, scope.Session) && ReferenceEquals(_menuTarget, scope.Session.Target);
    }

    private long OnMenuBarClickDispatching(Button button)
    {
        long dispatchId = unchecked(++_menuBarDispatchSequence);
        if (_menuBarDispatchSnapshot is { } prior && prior.DispatchId != dispatchId) _menuBarDispatchSnapshot = null;
        UiMenuBarEntry? entry = FindMenuBarEntry(button);
        if (!_menuBarRegistrationAlive || entry is null || _coordinator is null ||
            _state != UiWindowState.Open || _interactionsStopped || _menuSession?.IsModal == true ||
            _menuBarSession?.IsModal == true || _dropDownSession?.IsModal == true || IsDatePickerInputBlocked) return dispatchId;
        if (_menuKeyDebt is { } debt && debt.OperationSerial != _coordinator.MenuOperationSerial) return dispatchId;
        var focus = _coordinator.CaptureMenuInputState();
        bool ownedSpaceActivation = _coordinator.IsCompletingMenuBarSpaceActivation(button, _menuBarRegistrationId,
            focus.OperationSerial);
        if (_menuBarMode && !ownedSpaceActivation && (focus.FocusRevision != _menuBarModeFocusRevision ||
            focus.InputRevision != _menuBarModeInputRevision || focus.InteractionGeneration != _menuBarModeInteractionGeneration))
        {
            _menuBarMode = false;
            _menuBarReturnFocus = default;
            _menuBarModeOperationSerial = 0;
        }
        if (!ReferenceEquals(focus.Focus, button) || focus.FocusAttachment != button.AttachmentVersion ||
            !_coordinator.IsMenuInputStateCurrent(focus)) return dispatchId;
        (Control? Control, long AttachmentVersion)? originalReturnFocus =
            _coordinator.TryTakeMenuBarPointerReturnFocusReceipt(button, _menuBarRegistrationId, out var pointerFocus)
                ? pointerFocus : null;
        _menuBarHeader = button;
        _menuBarActions = entry.Items;
        _menuBarDispatchSnapshot = new(dispatchId, focus.OperationSerial, button, _menuBarRegistrationId, button.AttachmentVersion, focus.Focus,
            focus.FocusAttachment, focus.FocusRevision, focus.InputRevision, focus.InteractionGeneration, _interactionGeometryRevision,
            originalReturnFocus);
        return dispatchId;
    }

    private void OnMenuBarClickDispatched(Button button, long dispatchId, bool dispatchCompleted)
    {
        MenuBarActivationSnapshot? snapshot = _menuBarDispatchSnapshot;
        if (snapshot is null || snapshot.DispatchId != dispatchId) return;
        _menuBarDispatchSnapshot = null;
        if (!dispatchCompleted) return;
        if (!ReferenceEquals(button, snapshot.Header) ||
            !_menuBarRegistrationAlive || _menuBarRegistrationId != snapshot.RegistrationId ||
            FindMenuBarEntry(button) is null || _state != UiWindowState.Open || _coordinator is null ||
            button.IsDisposed || button.AttachmentVersion != snapshot.Attachment || !BelongsToContent(button)) return;
        var focus = _coordinator.CaptureMenuInputState();
        if (!ReferenceEquals(focus.Focus, snapshot.Focus) || focus.FocusAttachment != snapshot.FocusAttachment ||
            focus.FocusRevision != snapshot.FocusRevision || focus.InputRevision != snapshot.InputRevision ||
            focus.InteractionGeneration != snapshot.InteractionGeneration ||
            _coordinator.MenuOperationSerial != snapshot.OperationSerial ||
            _interactionGeometryRevision != snapshot.GeometryRevision) return;
        _menuBarHeader = button;
        _menuBarActions = FindMenuBarEntry(button)!.Items;
        if (_menuBarPointerHandoff is { } handoff && ReferenceEquals(handoff.Header, button) &&
            handoff.Attachment == button.AttachmentVersion && handoff.RegistrationId == snapshot.RegistrationId)
        {
            snapshot = snapshot with { OriginalReturnFocus = handoff.Focus };
            _menuBarPointerHandoff = null;
        }
        QueueMenuBarOpen(button, MenuInvocation.Keyboard, snapshot);
    }

    private UiMenuBarEntry? FindMenuBarEntry(Button header)
    {
        foreach (UiMenuBarEntry entry in _menuBarEntries)
            if (ReferenceEquals(entry.Header, header)) return entry;
        return null;
    }

    private bool BelongsToContent(Control target)
    {
        for (UiNode? current = target; current is not null; current = current.Parent)
            if (ReferenceEquals(current, Content.Root)) return true;
        return false;
    }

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

    public bool TryInvoke(Button button)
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
            if (!blockingPromptAtAdmission) return !IsPromptInputBlocked;
            return ReferenceEquals(_prompt, promptAtAdmission) && promptIdentity == _promptIdentity &&
                IsCurrentBlockingPromptAction(button);
        }
        if (blockingPromptAtAdmission && !IsCurrentBlockingPromptAction(button)) return false;
        if (_menuBarRegistrationAlive && FindMenuBarEntry(button) is { } menuEntry)
        {
            if (!TryReserveMenuBarActivation(button, _menuBarRegistrationId, out long operationSerial,
                out ControlCoordinator.MenuInputState expected)) return false;
            _menuBarHeader = button;
            _menuBarActions = menuEntry.Items;
            if (_menuBarMode) _menuBarModeOperationSerial = operationSerial;
            if (coordinator.TryFocusMenuBarHeader(button, _menuBarRegistrationId, expected, operationSerial,
                out ControlCoordinator.MenuInputState focusedState) != ControlCoordinator.MenuInputCompletion.Completed ||
                !coordinator.IsMenuInputStateCurrent(focusedState)) return false;
            bool invoked = coordinator.TryInvoke(button, lastAdmission: PromptAdmissionCurrent);
            CompleteMenuBarOpen();
            return invoked;
        }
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

    internal bool IsMenuInputBlocked => _interactionsStopped || _dropDownActivationInProgress ||
        _menuSession?.IsModal == true || _menuBarSession?.IsModal == true || _dropDownSession?.IsModal == true || IsDatePickerInputBlocked;

    private ContextMenuSession? ActiveMenuSession => _menuBarSession?.IsModal == true || _menuBarSession?.HasConsumedReleases == true
        ? _menuBarSession
        : _menuSession?.IsModal == true || _menuSession?.HasConsumedReleases == true ? _menuSession : null;

    internal bool TryOpenContextMenu(bool keyboard, double x, double y)
    {
        CancelMiddleClickGesture();
        InvalidatePickerActivation();
        RetireToolTipForInput();
        if (_state != UiWindowState.Open || _interactionsStopped || _dropDownActivationInProgress || _menuKeyDebt is not null ||
            (!keyboard && (IsDiagnosticsFooterPoint(x, y) || IsStatusBarBandPoint(x, y))) ||
            _dropDownSession?.IsModal == true || _dropDownSession?.HasConsumedReleases == true || IsDatePickerInputBlocked ||
            _menuSession?.HasConsumedReleases == true || _pendingMenuBarOpen is not null || _menuBarSession?.IsModal == true ||
            _menuBarSession?.HasConsumedReleases == true || !_menuRegistrationAlive ||
            _menuTarget is not { IsDisposed: false } target || _menuActions is null || _coordinator is null || _geometry is null ||
            _renderSession is not { } renderSession) return false;
        var session = _menuSession ??= new ContextMenuSession(target,
            focus => SnapshotMenuItemsForClipboardProvider(
                _menuRegistrationAlive ? _menuActions : null, _coordinator, _menuSession!, focus,
                false, _menuRegistrationId, 0),
            () => Content.Root.ThemeStyleSheets, () => _native?.Invalidate(), renderSession.PrepareText, renderSession.MeasureText,
            targetRegistrationId: _menuRegistrationId);
        long registrationId = _menuRegistrationId;
        long captureGeneration = _nativePointerCaptureGeneration;
        long operationSerial = _coordinator.ReserveMenuOperation();
        MenuOperationContext context = CreateMenuOperationContext(keyboard ? MenuInvocation.Keyboard : MenuInvocation.Pointer, x, y, session) with
        {
            OperationSerial = operationSerial,
            RetireInvalidMenuTarget = target is Button menuButton ? receipt => RetireMenuForHeaderReconciliation(
                session, menuButton, registrationId, menuBar: false, openingGeneration: null, receipt: receipt) : null
        };
        bool opened = session.TryOpen(context) == MenuOpenResult.Opened;
        if (opened && !keyboard)
        {
            session.RememberConsumedRelease(new MenuPointerButton(MenuPointerButtonKind.Right));
            TryAcquirePopupPointerCapture(session, captureGeneration,
                () => ReferenceEquals(ActiveMenuSession, session));
        }
        return opened;
    }

    private long _menuBarOpenGeneration;
    private Button? _pendingMenuBarOpen;
    private long _pendingMenuBarAttachment;
    private MenuInvocation _pendingMenuBarInvocation;
    private MenuBarActivationSnapshot? _pendingMenuBarSnapshot;
    private enum MenuKeyDebtSource { HeaderEnter, MenuActionEnter }
    private sealed record MenuKeyDebt(long OperationSerial, long RegistrationId, MenuKeyDebtSource Source,
        bool ReleasePending, bool CharacterPending, ContextMenuSession? Session);
    private MenuKeyDebt? _menuKeyDebt;
    private MenuKeyDebt? _menuActionInvocationDebt;
    private bool _menuBarMode;
    private (Control? Control, long AttachmentVersion) _menuBarReturnFocus;
    private long _menuBarModeFocusRevision;
    private long _menuBarModeInputRevision;
    private long _menuBarModeInteractionGeneration;
    private long _menuBarModeOperationSerial;
    private object? _nativePointerCaptureOwner;
    private long _nativePointerCaptureGeneration;

    private bool TryReserveMenuBarActivation(Button header, long registrationId, out long operationSerial,
        out ControlCoordinator.MenuInputState state)
    {
        operationSerial = 0;
        state = default;
        if (_coordinator is not { } coordinator || !_menuBarRegistrationAlive ||
            registrationId != _menuBarRegistrationId || FindMenuBarEntry(header) is null) return false;
        ControlCoordinator.MenuInputState before = coordinator.CaptureMenuInputState();
        if (before.InputOwnerValue != 0 || before.ActiveControl is not null ||
            _menuBarMode && !ReferenceEquals(before.Focus, header)) return false;
        bool eligible = coordinator.IsMenuBarHeaderEligible(header);
        if (!eligible || !coordinator.IsMenuInputStateCurrent(before)) return false;
        operationSerial = coordinator.ReserveMenuOperation();
        state = coordinator.CaptureMenuInputState();
        if (state != (before with { OperationSerial = operationSerial }))
        {
            operationSerial = 0;
            state = default;
            return false;
        }
        return true;
    }

    internal bool HandleMenuBarAccess(bool repeat)
    {
        if (repeat || _menuKeyDebt is not null || !_menuBarRegistrationAlive || _menuBarEntries.Count == 0 ||
            _state != UiWindowState.Open || _interactionsStopped || _menuSession?.IsModal == true ||
            _menuSession?.HasConsumedReleases == true || _dropDownSession?.IsModal == true ||
            _dropDownSession?.HasConsumedReleases == true || IsDatePickerInputBlocked || _pendingMenuBarOpen is not null || _coordinator is null) return false;
        UiNativeInputFacts facts = _native?.ReadInputFacts() ?? default;
        if (!facts.HostAlive || !facts.Active || !facts.KeyboardFocused || facts.NativeGestureActive || facts.NativeInputBlocked) return false;
        if (_menuBarSession?.IsModal == true)
        {
            if (!_menuBarMode) return false;
            DismissMenu(restoreFocus: true);
            ExitMenuBarMode(restoreTarget: true);
            return true;
        }
        if (_menuBarMode) { ExitMenuBarMode(restoreTarget: true); return true; }
        Button? firstEligible = FirstEligibleMenuBarHeader();
        if (firstEligible is null) return true;
        Button header = firstEligible;
        if (!TryReserveMenuBarActivation(header, _menuBarRegistrationId, out long operationSerial,
            out ControlCoordinator.MenuInputState expected)) return true;
        ControlCoordinator.MenuInputCompletion focusResult = _coordinator.TryFocusMenuBarHeader(
            header, _menuBarRegistrationId, expected, operationSerial, out ControlCoordinator.MenuInputState focusedState);
        if (focusResult != ControlCoordinator.MenuInputCompletion.Completed || !_coordinator.IsMenuInputStateCurrent(focusedState) ||
            _state != UiWindowState.Open ||
            !_menuBarRegistrationAlive || FindMenuBarEntry(header) is null || header.IsDisposed) return true;
        _menuBarHeader = header;
        _menuBarActions = FindMenuBarEntry(header)!.Items;
        _menuBarReturnFocus = (expected.Focus, expected.FocusAttachment);
        var enteredFocus = _coordinator.CaptureKeyboardFocus();
        _menuBarModeFocusRevision = enteredFocus.FocusRevision;
        _menuBarModeInputRevision = enteredFocus.InputRevision;
        _menuBarModeInteractionGeneration = _coordinator.InteractionGeneration;
        _menuBarModeOperationSerial = operationSerial;
        _menuBarMode = true;
        _native?.Invalidate();
        return true;
    }

    internal bool HandleMenuBarModeKey(MenuKeyInput key, bool repeat, UiKeyModifiers modifiers)
    {
        if (_menuKeyDebt is not null && key is (MenuKeyInput.Enter or MenuKeyInput.Down or MenuKeyInput.Space)) return true;
        if (_menuSession?.IsModal == true || _dropDownSession?.IsModal == true || IsDatePickerInputBlocked) return false;
        if (_menuBarSession?.IsModal == true) return false;
        UiNativeInputFacts nativeFacts = _native?.ReadInputFacts() ?? default;
        if (_state != UiWindowState.Open || _interactionsStopped || !nativeFacts.HostAlive || !nativeFacts.Active ||
            !nativeFacts.KeyboardFocused || nativeFacts.NativeGestureActive || nativeFacts.NativeInputBlocked) return false;
        ControlCoordinator.MenuInputState currentFocus = _coordinator?.CaptureMenuInputState() ?? default;
        bool focusedHeader = currentFocus.Focus is Button currentHeader && FindMenuBarEntry(currentHeader) is not null && !currentHeader.IsDisposed &&
            ReferenceEquals(currentFocus.Focus, currentHeader) && currentFocus.FocusAttachment == currentHeader.AttachmentVersion;
        if (focusedHeader) { _menuBarHeader = (Button)currentFocus.Focus!; _menuBarActions = FindMenuBarEntry(_menuBarHeader)!.Items; }
        bool modeCurrent = focusedHeader && _coordinator is { } modeCoordinator &&
            currentFocus.FocusRevision == _menuBarModeFocusRevision && currentFocus.InputRevision == _menuBarModeInputRevision &&
            currentFocus.InteractionGeneration == _menuBarModeInteractionGeneration &&
            currentFocus.OperationSerial == _menuBarModeOperationSerial && modeCoordinator.IsMenuInputStateCurrent(currentFocus);
        bool ownedSpaceRepeat = _menuBarMode && key == MenuKeyInput.Space && repeat && modifiers == UiKeyModifiers.None &&
            focusedHeader && _coordinator is { } spaceCoordinator &&
            spaceCoordinator.IsOwnedMenuBarSpaceCapture(_menuBarHeader!, _menuBarRegistrationId,
                _menuBarModeOperationSerial, _menuBarModeFocusRevision, _menuBarModeInputRevision,
                _menuBarModeInteractionGeneration);
        if (_menuBarMode && !modeCurrent && !ownedSpaceRepeat)
        {
            _menuBarMode = false;
            _menuBarReturnFocus = default;
            _menuBarModeOperationSerial = 0;
            return false;
        }
        if (_menuBarMode && !focusedHeader)
        {
            _menuBarMode = false;
            _menuBarReturnFocus = default;
            _menuBarModeOperationSerial = 0;
            return false;
        }
        if (!_menuBarMode && focusedHeader && key == MenuKeyInput.Down && !repeat && modifiers == UiKeyModifiers.None)
        {
            QueueMenuBarOpen(_menuBarHeader!, MenuInvocation.Keyboard);
            CompleteMenuBarOpen();
            return true;
        }
        if (!_menuBarMode && focusedHeader && key == MenuKeyInput.Enter && !repeat && modifiers == UiKeyModifiers.None)
        {
            InvokeMenuBarHeaderFromEnter(_menuBarHeader!);
            return true;
        }
        if (!_menuBarMode && focusedHeader && key is (MenuKeyInput.Left or MenuKeyInput.Right) && !repeat && modifiers == UiKeyModifiers.None)
        {
            MoveMenuBarFocus(key == MenuKeyInput.Right);
            return true;
        }
        if (!_menuBarMode) return false;
        if (key == MenuKeyInput.Space && modifiers == UiKeyModifiers.None) return false;
        if (repeat || modifiers != UiKeyModifiers.None && !(key == MenuKeyInput.Tab && modifiers == UiKeyModifiers.Shift)) return true;
        switch (key)
        {
            case MenuKeyInput.Escape:
                ExitMenuBarMode(restoreTarget: true);
                return true;
            case MenuKeyInput.Down:
                if (_menuBarHeader is { IsDisposed: false } downHeader) QueueMenuBarOpen(downHeader, MenuInvocation.Keyboard);
                CompleteMenuBarOpen();
                return true;
            case MenuKeyInput.Enter:
                if (_menuBarHeader is { IsDisposed: false } enterHeader) InvokeMenuBarHeaderFromEnter(enterHeader);
                return true;
            case MenuKeyInput.Tab:
                Button? tabHeader = _menuBarHeader;
                ControlCoordinator? coordinator = _coordinator;
                ControlCoordinator.MenuInputState tabState = coordinator?.CaptureMenuInputState() ?? default;
                bool tabCurrent = tabHeader is { IsDisposed: false } && coordinator is not null &&
                    ReferenceEquals(tabState.Focus, tabHeader) && tabState.FocusRevision == _menuBarModeFocusRevision &&
                    tabState.InputRevision == _menuBarModeInputRevision &&
                    tabState.InteractionGeneration == _menuBarModeInteractionGeneration &&
                    tabState.OperationSerial == _menuBarModeOperationSerial && coordinator.IsMenuInputStateCurrent(tabState);
                _menuBarMode = false;
                _menuBarReturnFocus = default;
                _menuBarModeOperationSerial = 0;
                if (tabCurrent) coordinator!.FocusNextFromMenu(tabState,
                    (modifiers & UiKeyModifiers.Shift) != 0, tabState.OperationSerial, out _);
                return true;
            case MenuKeyInput.Left:
            case MenuKeyInput.Right:
                if (!repeat && modifiers == UiKeyModifiers.None) MoveMenuBarFocus(key == MenuKeyInput.Right);
                return true;
            case MenuKeyInput.Up:
            case MenuKeyInput.Other:
                return true;
            case MenuKeyInput.Space:
                return false;
            default:
                return false;
        }
    }

    private void ExitMenuBarMode(bool restoreTarget)
    {
        var saved = _menuBarReturnFocus;
        bool continuationCurrent = false;
        ControlCoordinator.MenuInputState currentState = default;
        if (_state == UiWindowState.Open && _coordinator is { } current && _menuBarHeader is { IsDisposed: false } currentHeader)
        {
            currentState = current.CaptureMenuInputState();
            continuationCurrent = ReferenceEquals(currentState.Focus, currentHeader) &&
                currentState.FocusRevision == _menuBarModeFocusRevision && currentState.InputRevision == _menuBarModeInputRevision &&
                currentState.InteractionGeneration == _menuBarModeInteractionGeneration &&
                currentState.OperationSerial == _menuBarModeOperationSerial && current.IsMenuInputStateCurrent(currentState);
        }
        long operationSerial = _menuBarModeOperationSerial;
        _menuBarMode = false;
        _menuBarReturnFocus = default;
        _menuBarModeOperationSerial = 0;
        _native?.Invalidate();
        if (restoreTarget && continuationCurrent && _coordinator is { } coordinator)
            coordinator.TryRestoreMenuFocus(currentState, saved.Control, saved.AttachmentVersion, operationSerial, out _);
    }

    private Button? FirstEligibleMenuBarHeader() => _coordinator is { } coordinator
        ? _menuBarEntries.Select(entry => entry.Header).FirstOrDefault(coordinator.IsMenuBarHeaderEligible)
        : null;

    private void MoveMenuBarFocus(bool next)
    {
        if (_coordinator is not { } coordinator || _menuBarHeader is not { } current) return;
        Button[] eligible = _menuBarEntries.Select(entry => entry.Header).Where(coordinator.IsMenuBarHeaderEligible).ToArray();
        if (eligible.Length == 0) return;
        int index = Array.FindIndex(eligible, header => ReferenceEquals(header, current));
        int destination = index < 0 ? 0 : (index + (next ? 1 : eligible.Length - 1)) % eligible.Length;
        Button header = eligible[destination];
        if (ReferenceEquals(header, current)) return;
        ControlCoordinator.MenuInputState before = coordinator.CaptureMenuInputState();
        long operation = coordinator.ReserveMenuOperation();
        ControlCoordinator.MenuInputState expected = coordinator.CaptureMenuInputState();
        if (expected != (before with { OperationSerial = operation })) return;
        if (coordinator.TryFocusMenuBarHeader(header, _menuBarRegistrationId, expected, operation, out var focused) !=
            ControlCoordinator.MenuInputCompletion.Completed || !coordinator.IsMenuInputStateCurrent(focused)) return;
        _menuBarHeader = header;
        _menuBarActions = FindMenuBarEntry(header)!.Items;
        var state = coordinator.CaptureKeyboardFocus();
        _menuBarModeFocusRevision = state.FocusRevision;
        _menuBarModeInputRevision = state.InputRevision;
        _menuBarModeInteractionGeneration = coordinator.InteractionGeneration;
        _menuBarModeOperationSerial = operation;
        _native?.Invalidate();
    }

    private void ObserveMenuBarState()
    {
        if (_menuBarOpenSession is { } openSession &&
            (!ReferenceEquals(openSession, _menuBarSession) || !openSession.IsOpen))
            ClearMenuBarPopupOpen(openSession);
        if (_menuBarRegistrationAlive && _coordinator is { } currentCoordinator)
            foreach (UiMenuBarEntry entry in _menuBarEntries)
                if (!entry.Header.IsMenuBarHeaderRole)
                    currentCoordinator.IsMenuBarHeaderEligible(entry.Header);
        if (!_menuBarRegistrationAlive || _menuBarHeader is not { IsDisposed: false } header || _coordinator is not { } coordinator ||
            !coordinator.IsMenuBarHeaderEligible(header))
        {
            if (_pendingMenuBarOpen is not null) { _pendingMenuBarOpen = null; _pendingMenuBarSnapshot = null; _menuBarOpenGeneration++; }
            _menuBarMode = false;
            _menuBarReturnFocus = default;
            _menuBarModeOperationSerial = 0;
            return;
        }
        if (_menuBarMode && _menuBarSession?.IsModal != true &&
            !ReferenceEquals(coordinator.CaptureMenuInputState().Focus, header))
        {
            _menuBarMode = false;
            _menuBarReturnFocus = default;
            _menuBarModeOperationSerial = 0;
        }
        else if (!_menuBarMode) _menuBarModeOperationSerial = 0;
    }

    private void ClearMenuBarPopupOpen(ContextMenuSession? expectedSession)
    {
        if (expectedSession is null || !ReferenceEquals(_menuBarOpenSession, expectedSession)) return;
        if (_menuBarOpenHeader is { } header)
            _coordinator?.SetMenuBarHeaderPopupOpen(header, _menuBarRegistrationId, false);
        _menuBarOpenSession = null;
        _menuBarOpenHeader = null;
    }

    internal bool ConsumeMenuBarEnterRelease(bool characterFollows)
    {
        if (_menuKeyDebt is not { ReleasePending: true } debt) return false;
        RetireCompletedMenuKeyDebt(debt with { ReleasePending = false, CharacterPending = characterFollows && debt.CharacterPending });
        return true;
    }

    private void InvokeMenuBarHeaderFromEnter(Button header)
    {
        if (_coordinator is not { } coordinator || _menuKeyDebt is not null ||
            !TryReserveMenuBarActivation(header, _menuBarRegistrationId, out long operationSerial, out _)) return;
        if (_menuBarMode) _menuBarModeOperationSerial = operationSerial;
        _menuKeyDebt = new(operationSerial, _menuBarRegistrationId, MenuKeyDebtSource.HeaderEnter,
            true, true, null);
        if (!coordinator.TryInvoke(header)) RetireMenuKeyDebt(operationSerial);
        else CompleteMenuBarOpen();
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

    private void QueueMenuBarOpen(Button header, MenuInvocation invocation, MenuBarActivationSnapshot? snapshot = null)
    {
        RetireToolTipForInput();
        if (snapshot is null)
        {
            if (!TryReserveMenuBarActivation(header, _menuBarRegistrationId, out long operationSerial,
                out ControlCoordinator.MenuInputState focus)) return;
            snapshot = new(0, operationSerial, header, _menuBarRegistrationId, header.AttachmentVersion, focus.Focus,
                focus.FocusAttachment, focus.FocusRevision, focus.InputRevision, focus.InteractionGeneration,
                _interactionGeometryRevision);
        }
        _pendingMenuBarOpen = header;
        _pendingMenuBarAttachment = header.AttachmentVersion;
        _pendingMenuBarInvocation = invocation;
        _pendingMenuBarSnapshot = snapshot;
        _menuBarOpenGeneration++;
        if (_menuBarMode && snapshot is not null) _menuBarModeOperationSerial = snapshot.OperationSerial;
    }

    private void CompleteMenuBarOpen()
    {
        Button? header = _pendingMenuBarOpen;
        long attachment = _pendingMenuBarAttachment;
        long generation = _menuBarOpenGeneration;
        MenuBarActivationSnapshot? snapshot = _pendingMenuBarSnapshot;
        IUiRenderSession? renderSession = _renderSession;
        _pendingMenuBarOpen = null;
        _pendingMenuBarSnapshot = null;
        ControlCoordinator.MenuInputState activationState = _coordinator?.CaptureMenuInputState() ?? default;
        if (header is null || generation != _menuBarOpenGeneration || _state != UiWindowState.Open ||
            !_menuBarRegistrationAlive || renderSession is null || !ReferenceEquals(renderSession, _renderSession) ||
            !ReferenceEquals(header, _menuBarHeader) || header.IsDisposed ||
            header.AttachmentVersion != attachment || !BelongsToContent(header) || _coordinator is null || _geometry is null ||
            snapshot is null || snapshot.RegistrationId != _menuBarRegistrationId || snapshot.Attachment != attachment ||
            _coordinator.MenuOperationSerial != snapshot.OperationSerial ||
            snapshot.GeometryRevision != _interactionGeometryRevision ||
            !ReferenceEquals(activationState.Focus, snapshot.Focus) ||
            activationState.FocusAttachment != snapshot.FocusAttachment ||
            activationState.FocusRevision != snapshot.FocusRevision ||
            activationState.InputRevision != snapshot.InputRevision ||
            _coordinator.InteractionGeneration != snapshot.InteractionGeneration ||
            !_coordinator.IsMenuBarHeaderEligible(header) ||
            _menuSession?.IsModal == true || _menuBarSession?.IsModal == true || _dropDownSession?.IsModal == true ||
            _menuSession?.HasConsumedReleases == true || _menuBarSession?.HasConsumedReleases == true ||
            _dropDownSession?.HasConsumedReleases == true || IsDatePickerInputBlocked) return;
        if (_menuKeyDebt is { } outstandingDebt && outstandingDebt.OperationSerial != snapshot.OperationSerial) return;
        if (_menuBarSession is { IsModal: false } retiredSession && !ReferenceEquals(retiredSession.Target, header))
        {
            ClearMenuBarPopupOpen(retiredSession);
            _menuBarSession = null;
            retiredSession.Dispose();
        }
        (Control? Control, long AttachmentVersion) menuReturnFocus = _menuBarMode
            ? _menuBarReturnFocus
            : snapshot.OriginalReturnFocus ?? (snapshot.Focus, snapshot.FocusAttachment);
        _menuBarSession ??= new ContextMenuSession(header,
            focus => SnapshotMenuItemsForClipboardProvider(
                _menuBarRegistrationAlive && ReferenceEquals(header, _menuBarHeader) ? _menuBarActions : null,
                _coordinator, _menuBarSession!, _menuBarOpeningAvailabilityFocus ?? focus,
                true, _menuBarRegistrationId, _menuBarOpenGeneration),
            () => Content.Root.ThemeStyleSheets, () => _native?.Invalidate(), renderSession.PrepareText, renderSession.MeasureText, menuBarHeader: true,
            targetRegistrationId: _menuBarRegistrationId);
        ContextMenuSession session = _menuBarSession!;
        long operationSerial = snapshot.OperationSerial;
        bool ActivationIsCurrent()
        {
            if (_state != UiWindowState.Open || !_menuBarRegistrationAlive || _menuBarRegistrationId != snapshot.RegistrationId ||
                !ReferenceEquals(_menuBarHeader, header) || !ReferenceEquals(_menuBarSession, session) ||
                header.IsDisposed || header.AttachmentVersion != snapshot.Attachment ||
                _interactionGeometryRevision != snapshot.GeometryRevision || _coordinator is null || _geometry is null) return false;
            var focus = _coordinator.CaptureMenuInputState();
            return ReferenceEquals(focus.Focus, snapshot.Focus) && focus.FocusAttachment == snapshot.FocusAttachment &&
                focus.FocusRevision == snapshot.FocusRevision && focus.InputRevision == snapshot.InputRevision &&
                _coordinator.InteractionGeneration == snapshot.InteractionGeneration &&
                _coordinator.MenuOperationSerial == operationSerial && _coordinator.IsMenuBarHeaderEligible(header);
        }
        bool SuspensionIsCurrent(ControlCoordinator.MenuSuspension receipt)
        {
            if (_state != UiWindowState.Open || !_menuBarRegistrationAlive || _menuBarRegistrationId != snapshot.RegistrationId ||
                !ReferenceEquals(_menuBarHeader, header) || !ReferenceEquals(_menuBarSession, session) || header.IsDisposed ||
                header.AttachmentVersion != snapshot.Attachment || _interactionGeometryRevision != snapshot.GeometryRevision ||
                _coordinator is null || _geometry is null || !ReferenceEquals(receipt.Coordinator, _coordinator) ||
                !ReferenceEquals(receipt.LastOwnedState.Coordinator, _coordinator) ||
                receipt.OperationSerial != operationSerial ||
                !_coordinator.IsMenuInputStateCurrent(receipt.LastOwnedState) || !_coordinator.IsMenuBarHeaderEligible(header)) return false;
            MenuHostFacts facts = ReadMenuFacts();
            return facts.HostAlive && facts.AcceptingInput && !facts.NativeGestureActive && !facts.NativeInputBlocked &&
                facts.GeometryRevision == snapshot.GeometryRevision && session.IsTargetPlacementCurrent(_coordinator);
        }
        MenuOperationContext context = CreateMenuOperationContext(_pendingMenuBarInvocation, 0, 0, session) with
        {
            ValidateOpeningActivation = ActivationIsCurrent,
            OperationSerial = operationSerial,
            ValidateOpeningSuspension = SuspensionIsCurrent,
            RetireInvalidMenuTarget = receipt => RetireMenuForHeaderReconciliation(
                session, header, snapshot.RegistrationId, menuBar: true, openingGeneration: generation, receipt: receipt)
        };
        var priorAvailabilityFocus = _menuBarOpeningAvailabilityFocus;
        _menuBarOpeningAvailabilityFocus = menuReturnFocus;
        bool opened;
        try { opened = session.TryOpen(context) == MenuOpenResult.Opened; }
        finally { _menuBarOpeningAvailabilityFocus = priorAvailabilityFocus; }
        if (opened)
        {
            ClearMenuBarPopupOpen(_menuBarOpenSession);
            _menuBarOpenSession = session;
            _menuBarOpenHeader = header;
            _coordinator.SetMenuBarHeaderPopupOpen(header, snapshot.RegistrationId, true);
        }
        if (opened) session.SetSavedFocus(menuReturnFocus.Control, menuReturnFocus.AttachmentVersion);
    }

    private ControlCoordinator.MenuHeaderReconcileRetirement RetireMenuForHeaderReconciliation(
        ContextMenuSession session, Button header, long registrationId, bool menuBar, long? openingGeneration,
        ControlCoordinator.MenuSuspension receipt)
    {
        ControlCoordinator? coordinator = _coordinator;
        bool registrationCurrent = menuBar
            ? _menuBarRegistrationAlive && _menuBarRegistrationId == registrationId &&
                ReferenceEquals(_menuBarHeader, header) && ReferenceEquals(_menuBarSession, session) &&
                openingGeneration == _menuBarOpenGeneration
            : _menuRegistrationAlive && _menuRegistrationId == registrationId &&
                ReferenceEquals(_menuTarget, header) && ReferenceEquals(_menuSession, session);
        long sessionVersion = session.SessionVersion;
        if (_state != UiWindowState.Open || _interactionsStopped || coordinator is null || _geometry is null ||
            !registrationCurrent || !ReferenceEquals(session.Target, header) || !ReferenceEquals(receipt.Coordinator, coordinator) ||
            !receipt.WasSuspended || receipt.OperationSerial != coordinator.MenuOperationSerial ||
            !coordinator.IsMenuInputStateCurrent(receipt.LastOwnedState))
            return new(ControlCoordinator.MenuInputCompletion.Superseded, false);

        object? priorCaptureOwner = _nativePointerCaptureOwner;
        long priorCaptureGeneration = _nativePointerCaptureGeneration;
        long retiredGeneration = _menuBarOpenGeneration;
        if (menuBar)
        {
            _menuBarSession = null;
            _pendingMenuBarOpen = null;
            _pendingMenuBarSnapshot = null;
            _menuBarDispatchSnapshot = null;
            _menuBarMode = false;
            _menuBarReturnFocus = default;
            _menuBarModeOperationSerial = 0;
            retiredGeneration = ++_menuBarOpenGeneration;
            if (_menuKeyDebt is { } barDebt && barDebt.RegistrationId == registrationId &&
                ReferenceEquals(barDebt.Session, session)) _menuKeyDebt = null;
        }
        else
        {
            _menuSession = null;
            if (_menuKeyDebt is { Source: MenuKeyDebtSource.MenuActionEnter } contextDebt &&
                ReferenceEquals(contextDebt.Session, session)) _menuKeyDebt = null;
        }

        bool StillSameRegistration() => menuBar
            ? _menuBarRegistrationAlive && _menuBarRegistrationId == registrationId && ReferenceEquals(_menuBarHeader, header)
            : _menuRegistrationAlive && _menuRegistrationId == registrationId && ReferenceEquals(_menuTarget, header);
        bool NoReplacement() => menuBar
            ? _menuBarSession is null && _pendingMenuBarOpen is null && _menuBarOpenGeneration == retiredGeneration
            : _menuSession is null;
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

        MenuHostFacts facts = ReadMenuFacts();
        if (!facts.HostAlive || !facts.AcceptingInput || !facts.MainCoordinatorCurrent || !ReferenceEquals(_coordinator, coordinator))
            return new(ControlCoordinator.MenuInputCompletion.Superseded, false);
        return new(ControlCoordinator.MenuInputCompletion.Completed, facts.KeyboardFocused);
    }

    internal void CompleteMenuBarInput()
    {
        CompleteMenuBarOpen();
        if (_menuBarPointerHandoff is not null && _coordinator is { } coordinator)
        {
            ControlCoordinator.MenuInputState input = coordinator.CaptureMenuInputState();
            if (input.InputOwnerValue == 0 && input.ActiveControl is null) _menuBarPointerHandoff = null;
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
        long registrationId = menuBarSession ? _menuBarRegistrationId : _menuRegistrationId;
        bool registrationCurrent = menuBarSession
            ? _menuBarRegistrationAlive && ReferenceEquals(_menuBarSession, session) && ReferenceEquals(_menuBarHeader, session.Target)
            : _menuRegistrationAlive && ReferenceEquals(_menuSession, session) && ReferenceEquals(_menuTarget, session.Target);
        if (key == MenuKeyInput.Enter && !repeat && _menuKeyDebt is null && session.IsEnabledSubmenuSelected &&
            registrationCurrent && session.TargetRegistrationId == registrationId &&
            ReferenceEquals(ActiveMenuSession, session) && session.SessionVersion == sessionVersion &&
            session.OperationSerial == operationSerial)
        {
            _menuKeyDebt = new(operationSerial, menuBarSession ? registrationId : 0,
                MenuKeyDebtSource.MenuActionEnter, true, true, session);
        }
        MenuRouteResult route = session.RouteKey(key, repeat, ReadMenuFacts());
        if (menuBarSession && !repeat && modifiers == UiKeyModifiers.None &&
            route.Route is (MenuRoute.PreviousHeader or MenuRoute.NextHeader))
        {
            SwitchMenuBarHeader(session, route.Route == MenuRoute.NextHeader);
        }
        else if (route.Route == MenuRoute.Dismissed)
        {
            bool menuBar = ReferenceEquals(session, _menuBarSession);
            if (menuBar && _menuBarMode)
            {
                _menuBarMode = false;
                _menuBarReturnFocus = default;
                _menuBarModeOperationSerial = 0;
            }
            DismissMenu(restoreFocus: true);
        }
        else if (route.Route == MenuRoute.DismissedContinueNative && key == MenuKeyInput.Tab)
        {
            if (ReferenceEquals(session, _menuBarSession))
                session.SetSavedFocus(session.Target, session.Target.AttachmentVersion);
            if (ReferenceEquals(session, _menuBarSession))
            { _menuBarMode = false; _menuBarReturnFocus = default; _menuBarModeOperationSerial = 0; }
            bool dismissed = DismissMenu(restoreFocus: true);
            if (dismissed && ReferenceEquals(session.LastDismissedState.Focus, session.Target) &&
                _state == UiWindowState.Open && ActiveMenuSession?.IsModal != true && _coordinator is { } coordinator &&
                coordinator.IsMenuInputStateCurrent(session.LastDismissedState) &&
                session.Target is Button tabTarget && coordinator.IsMenuBarHeaderEligible(tabTarget))
                coordinator.FocusNextFromMenu(session.LastDismissedState, (modifiers & UiKeyModifiers.Shift) != 0,
                    session.LastDismissedState.OperationSerial, out _);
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
            if (ReferenceEquals(session, _menuBarSession) && _menuBarMode)
            {
                _menuBarMode = false;
                _menuBarReturnFocus = default;
                _menuBarModeOperationSerial = 0;
            }
            bool invoked = InvokeMenuAction(session, route.Action!, route.SessionVersion);
            if (!invoked && actionEnterDebt is not null && ReferenceEquals(_menuKeyDebt, actionEnterDebt))
                RetireMenuKeyDebt(actionEnterDebt.OperationSerial);
        }
        return route.Route != MenuRoute.ContinueContent;
    }

    private void SwitchMenuBarHeader(ContextMenuSession session, bool next)
    {
        if (_coordinator is not { } coordinator || !_menuBarRegistrationAlive ||
            !ReferenceEquals(_menuBarSession, session) || !session.IsModal) return;
        Button[] eligible = _menuBarEntries.Select(entry => entry.Header).Where(coordinator.IsMenuBarHeaderEligible).ToArray();
        if (eligible.Length < 2) return;
        int index = Array.FindIndex(eligible, header => ReferenceEquals(header, session.Target));
        if (index < 0) return;
        Button destination = eligible[(index + (next ? 1 : eligible.Length - 1)) % eligible.Length];
        if (ReferenceEquals(destination, session.Target)) return;
        var savedFocus = session.SavedFocus;
        long registrationId = _menuBarRegistrationId;
        if (!DismissMenu(restoreFocus: false) || !coordinator.IsMenuInputStateCurrent(session.LastDismissedState) ||
            !_menuBarRegistrationAlive || _menuBarRegistrationId != registrationId || !ReferenceEquals(_menuBarSession, session)) return;
        _menuBarSession = null;
        session.Dispose();
        _menuBarHeader = destination;
        _menuBarActions = FindMenuBarEntry(destination)!.Items;
        _menuBarMode = false;
        ControlCoordinator.MenuInputState before = coordinator.CaptureMenuInputState();
        long operation = coordinator.ReserveMenuOperation();
        ControlCoordinator.MenuInputState expected = coordinator.CaptureMenuInputState();
        if (expected != (before with { OperationSerial = operation })) return;
        if (coordinator.TryFocusMenuBarHeader(destination, registrationId, expected, operation, out var focused) !=
            ControlCoordinator.MenuInputCompletion.Completed || !coordinator.IsMenuInputStateCurrent(focused)) return;
        _menuBarReturnFocus = savedFocus;
        var entered = coordinator.CaptureKeyboardFocus();
        _menuBarModeFocusRevision = entered.FocusRevision;
        _menuBarModeInputRevision = entered.InputRevision;
        _menuBarModeInteractionGeneration = coordinator.InteractionGeneration;
        _menuBarModeOperationSerial = operation;
        _menuBarMode = true;
        QueueMenuBarOpen(destination, MenuInvocation.Keyboard);
        CompleteMenuBarOpen();
    }

    internal bool RouteMenuPointer(UiMenuPointerEvent input, MenuPointerButton button, double x, double y)
    {
        if (input == UiMenuPointerEvent.Press) _menuBarPointerHandoff = null;
        ContextMenuSession? session = ActiveMenuSession;
        if (session?.IsModal == true) _coordinator?.InvalidateTextWordClickCandidate();
        if (input == UiMenuPointerEvent.Release && session?.ConsumeMatchingRelease(button) == true)
        {
            if (!session.HasConsumedReleases && !session.HasTrackedPointerPress) ReleaseOwnedPopupPointerCapture(session);
            return true;
        }
        if (session?.IsModal != true) return false;
        if (_interactionsStopped || _state != UiWindowState.Open) return true;
        if (input == UiMenuPointerEvent.Press && button.Kind == MenuPointerButtonKind.Left &&
            ReferenceEquals(session, _menuBarSession) && _coordinator is { } coordinator &&
            !session.Contains(x, y) && coordinator.TryGetActualHitPlacement(x, y, out Control? hit, out _, out _, out long contentRevision) &&
            hit is Button destination && !ReferenceEquals(destination, session.Target) && FindMenuBarEntry(destination) is not null &&
            coordinator.IsMenuBarHeaderEligible(destination) && coordinator.IsCurrentActualHit(destination, x, y, contentRevision))
        {
            var savedFocus = session.SavedFocus;
            long registrationId = _menuBarRegistrationId;
            if (DismissMenu(restoreFocus: false) && coordinator.IsMenuInputStateCurrent(session.LastDismissedState) &&
                _menuBarRegistrationAlive && _menuBarRegistrationId == registrationId && ReferenceEquals(_menuBarSession, session))
            {
                _menuBarSession = null;
                session.Dispose();
                _menuBarMode = false;
                _menuBarReturnFocus = default;
                _menuBarPointerHandoff = (destination, destination.AttachmentVersion, registrationId, savedFocus);
                return false;
            }
            return true;
        }
        long captureGeneration = _nativePointerCaptureGeneration;
        if (input == UiMenuPointerEvent.Move) { session.PointerMoved(x, y); return true; }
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
            { _menuBarMode = false; _menuBarReturnFocus = default; _menuBarModeOperationSerial = 0; }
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
        _menuBarPointerHandoff = null;
        Button? pendingHeader = _pendingMenuBarOpen;
        if (pendingHeader is not null)
        {
            _pendingMenuBarOpen = null;
            _pendingMenuBarSnapshot = null;
            _menuBarOpenGeneration++;
        }
        bool retireMode = _menuBarMode;
        if (retireMode)
        {
            _menuBarMode = false;
            _menuBarReturnFocus = default;
            _menuBarModeOperationSerial = 0;
        }
        ContextMenuSession? session = ActiveMenuSession;
        _menuBarDispatchSnapshot = null;
        if (_menuKeyDebt is { Source: MenuKeyDebtSource.HeaderEnter } headerDebt &&
            (_pendingMenuBarOpen is not null || retireMode || headerDebt.RegistrationId == _menuBarRegistrationId))
            _menuKeyDebt = null;
        else if (_menuKeyDebt is { Source: MenuKeyDebtSource.MenuActionEnter }) _menuKeyDebt = null;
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
            { _menuBarSession = null; _menuBarMode = false; _menuBarReturnFocus = default; _menuBarModeOperationSerial = 0; }
            else _menuSession = null;
            session.Dispose();
            return true;
        }
        if (ReferenceEquals(session, _menuBarSession) && _menuBarMode)
        {
            _menuBarMode = false;
            _menuBarReturnFocus = default;
            _menuBarModeOperationSerial = 0;
        }
        bool completed = session.Dismiss(CreateMenuOperationContext(MenuInvocation.Pointer, 0, 0, session), restoreFocus);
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
        if (_state != UiWindowState.Open || !ReferenceEquals(ActiveMenuSession, session)) return false;
        MenuKeyDebt? actionDebt = _menuKeyDebt is { Source: MenuKeyDebtSource.MenuActionEnter } debt &&
            ReferenceEquals(debt.Session, session) && debt.OperationSerial == session.OperationSerial ? debt : null;
        return session.Dismiss(CreateMenuOperationContext(MenuInvocation.Pointer, 0, 0, session), restoreSavedControl: true,
            finalAction: () =>
            {
                MenuKeyDebt? prior = _menuActionInvocationDebt;
                _menuActionInvocationDebt = actionDebt;
                try { action(); }
                finally { _menuActionInvocationDebt = prior; }
            }, expectedSessionVersion: version);
    }

    private MenuHostFacts ReadMenuFacts()
    {
        UiNativeInputFacts facts = _native?.ReadInputFacts() ?? default;
        return new(facts.HostAlive && _state == UiWindowState.Open && !_interactionsStopped && !_context.IsRetained,
            _state == UiWindowState.Open && facts.Active && !_interactionsStopped && !_context.IsRetained,
            facts.KeyboardFocused, facts.NativeGestureActive, facts.NativeInputBlocked,
            _coordinator is not null, _interactionGeometryRevision);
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
            () => { MenuHostFacts facts = ReadMenuFacts(); return facts with { MainCoordinatorCurrent = ReferenceEquals(_coordinator, coordinator) && facts.MainCoordinatorCurrent }; },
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

    private sealed partial class MenuRegistration(UiWindow owner, long registrationId, bool menuBar = false) : IDisposable
    {
        private UiWindow? _owner = owner;
        public void Dispose()
        {
            UiWindow? window = _owner;
            if (window is null) return;
            window.VerifyInteractionThread();
            long currentId = menuBar ? window._menuBarRegistrationId : window._menuRegistrationId;
            if (currentId != registrationId)
            { Interlocked.Exchange(ref _owner, null); return; }
            using var operation = window.EnterOperation();
            Interlocked.Exchange(ref _owner, null);
            ContextMenuSession? session = menuBar ? window._menuBarSession : window._menuSession;
            ControlCoordinator? retirementCoordinator = window._coordinator;
            ControlCoordinator.MenuSuspension? retirementReceipt = session?.Suspension;
            var retirementFocus = session?.SavedFocus ?? default;
            object? retirementCaptureOwner = window._nativePointerCaptureOwner;
            long retirementCaptureGeneration = window._nativePointerCaptureGeneration;
            bool transferredSuspension = retirementReceipt is { WasSuspended: true } receipt &&
                retirementCoordinator?.TakeMenuSuspensionForRetirement(receipt) == true;
            if (menuBar)
            {
                bool restoreModeTarget = window._menuBarMode && session?.IsModal != true;
                var savedModeTarget = window._menuBarReturnFocus;
                ControlCoordinator? modeCoordinator = window._coordinator;
                ControlCoordinator.MenuInputState modeCheckpoint = modeCoordinator?.CaptureMenuInputState() ?? default;
                restoreModeTarget &= modeCoordinator is not null && window._menuBarHeader is { } modeHeader &&
                    ReferenceEquals(modeCheckpoint.Focus, modeHeader) &&
                    modeCheckpoint.FocusRevision == window._menuBarModeFocusRevision &&
                    modeCheckpoint.InputRevision == window._menuBarModeInputRevision &&
                    modeCheckpoint.InteractionGeneration == window._menuBarModeInteractionGeneration &&
                    modeCheckpoint.OperationSerial == window._menuBarModeOperationSerial &&
                    modeCoordinator.IsMenuInputStateCurrent(modeCheckpoint);
                long modeOperationSerial = window._menuBarModeOperationSerial;
                window._menuBarMode = false;
                window._menuBarReturnFocus = default;
                foreach (UiMenuBarEntry entry in window._menuBarEntries)
                {
                    if (entry.Header.ClickDispatching == window.OnMenuBarClickDispatching) entry.Header.ClickDispatching = null;
                    if (entry.Header.ClickDispatched == window.OnMenuBarClickDispatched) entry.Header.ClickDispatched = null;
                }
                Button? header = window._menuBarHeader;
                window.ClearMenuBarPopupOpen(session);
                window._menuBarSession = null;
                window._menuBarRegistrationToken = null;
                window._menuBarRegistrationAlive = false;
                window._menuBarHeader = null;
                window._menuBarActions = null;
                window._menuBarEntries = [];
                window._menuBarPointerHandoff = null;
                window._pendingMenuBarOpen = null;
                window._pendingMenuBarSnapshot = null;
                window._menuBarDispatchSnapshot = null;
                window._menuBarOpenGeneration++;
                if (window._menuKeyDebt is { Source: MenuKeyDebtSource.HeaderEnter } headerDebt &&
                    headerDebt.RegistrationId == registrationId) window._menuKeyDebt = null;
                if (window._menuKeyDebt is { Source: MenuKeyDebtSource.MenuActionEnter } barActionDebt &&
                    barActionDebt.RegistrationId == registrationId)
                    window._menuKeyDebt = null;
                window._menuBarModeOperationSerial = 0;
                if (header is not null) modeCoordinator?.ClearMenuBarHeader(header, registrationId);
                if (restoreModeTarget && modeCoordinator is not null)
                    modeCoordinator.TryRestoreMenuFocus(modeCheckpoint, savedModeTarget.Control, savedModeTarget.AttachmentVersion,
                        modeOperationSerial, out _);
            }
            else
            {
                if (window._menuKeyDebt is { Source: MenuKeyDebtSource.MenuActionEnter } menuDebt &&
                    ReferenceEquals(menuDebt.Session, session)) window._menuKeyDebt = null;
                window._menuSession = null;
                window._menuRegistrationToken = null;
                window._menuRegistrationAlive = false;
                window._menuTarget = null;
                window._menuActions = null;
            }
            Exception? failure = null;
            if (transferredSuspension && retirementReceipt is { } ownedReceipt && session is not null)
            {
                try
                {
                    ControlCoordinator? coordinator = window._coordinator;
                    bool RegistrationRetired() => menuBar
                        ? !window._menuBarRegistrationAlive && window._menuBarRegistrationId == registrationId && window._menuBarHeader is null
                        : !window._menuRegistrationAlive && window._menuRegistrationId == registrationId && window._menuTarget is null;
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
                            MenuHostFacts facts = window.ReadMenuFacts();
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
            session?.CancelConsumedReleases();
            try { session?.Dispose(); } catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
            try { if (session is not null) window.ReleaseOwnedPopupPointerCapture(session); }
            catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
            try { window._native?.Invalidate(); } catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
            if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    private void VerifyInteractionThread()
    {
        if (_ownerThread != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("Window interactions are owner-thread-only.");
    }

    private void InvalidateMenuRegistration()
    {
        _menuRegistrationToken?.Invalidate();
        _menuRegistrationToken = null;
        _menuRegistrationAlive = false;
        _menuTarget = null;
        _menuActions = null;
        _menuBarRegistrationToken?.Invalidate();
        _menuBarRegistrationToken = null;
        _menuBarRegistrationAlive = false;
        ClearMenuBarPopupOpen(_menuBarOpenSession);
        if (_menuBarHeader is { } registeredHeader)
            _coordinator?.ClearMenuBarHeader(registeredHeader, _menuBarRegistrationId);
        foreach (UiMenuBarEntry entry in _menuBarEntries)
        {
            if (entry.Header.ClickDispatching == OnMenuBarClickDispatching) entry.Header.ClickDispatching = null;
            if (entry.Header.ClickDispatched == OnMenuBarClickDispatched) entry.Header.ClickDispatched = null;
        }
        _menuBarHeader = null;
        _menuBarActions = null;
        _menuBarEntries = [];
        _menuBarPointerHandoff = null;
        _pendingMenuBarOpen = null;
        _pendingMenuBarSnapshot = null;
        _menuBarDispatchSnapshot = null;
        _menuBarOpenGeneration++;
        _menuBarMode = false;
        _menuBarModeOperationSerial = 0;
        _menuKeyDebt = null;
    }

    private sealed partial class MenuRegistration
    {
        internal void Invalidate() => Interlocked.Exchange(ref _owner, null);
    }
}
