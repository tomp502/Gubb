using Gubb.Controls;
using Gubb.Ui;

namespace Gubb.Hosting;

public sealed partial class UiWindow
{
    private readonly Dictionary<(int Number, UiKeyModifiers Modifiers), FunctionKeyRegistration> _functionKeys = [];
    private Func<bool>? _pickerEnterHandler;
    private Func<bool, bool>? _pickerHistoryHandler;
    private Func<char, bool>? _pickerEditShortcutHandler;
    internal bool HasCharacterShortcuts => _functionKeys.Keys.Any(key => (key.Number is >= '!' and <= '~') && key.Modifiers == UiKeyModifiers.None);
    internal bool HasCharacterShortcut(char character) => character is >= '!' and <= '~' &&
        _functionKeys.TryGetValue((character, UiKeyModifiers.None), out FunctionKeyRegistration? registration) && registration.Action is not null;
    internal bool HasEnterShortcutReleaseDebt => _menuKeyDebt is not null || HasDropDownKeyReleaseDebt(DropDownKey.Enter);

    internal (Control? Control, long AttachmentVersion, long FocusRevision) CapturePickerInputFocus()
    {
        var focus = _coordinator?.CaptureKeyboardFocus() ?? default;
        return (focus.Control, focus.AttachmentVersion, focus.FocusRevision);
    }

    internal bool IsPickerActivationBlocked => _state != UiWindowState.Open || _context.IsRetained ||
        _interactionsStopped || IsOwnerModalInputBlocked || IsMenuInputBlocked || IsDropDownInputBlocked ||
        IsDatePickerInputBlocked || IsPromptInputBlocked;

    internal void InvalidatePickerActivation() => _coordinator?.PickerActivationInvalidated?.Invoke();

    internal bool IsPickerFocusCurrent(Control control, long attachmentVersion, long focusRevision,
        bool completingPrimaryPointerRelease = false)
    {
        if (IsPickerActivationBlocked || _coordinator is not { } coordinator) return false;
        var focus = coordinator.CaptureKeyboardFocus();
        if (!ReferenceEquals(focus.Control, control) ||
            focus.AttachmentVersion != attachmentVersion || focus.FocusRevision != focusRevision) return false;
        UiNativeInputFacts facts = _native?.ReadInputFacts() ?? default;
        return facts.HostAlive && facts.Active && facts.KeyboardFocused && !facts.NativeGestureActive &&
            (!facts.NativeInputBlocked || completingPrimaryPointerRelease);
    }

    internal void BindPickerInputObservers(Action<Control?, bool> pointerTarget, Action<double, double> pointerMove, Action focusLost)
    {
        ArgumentNullException.ThrowIfNull(pointerTarget);
        ArgumentNullException.ThrowIfNull(pointerMove);
        ArgumentNullException.ThrowIfNull(focusLost);
        if (_coordinator is not { } coordinator) throw new InvalidOperationException("The window is not open.");
        coordinator.PickerPointerTargetObserved = pointerTarget;
        coordinator.PickerPointerMoved = pointerMove;
        coordinator.PickerActivationInvalidated = focusLost;
    }

    internal void ClearPickerInputObservers()
    {
        if (_coordinator is not { } coordinator) return;
        coordinator.PickerPointerTargetObserved = null;
        coordinator.PickerPointerMoved = null;
        coordinator.PickerActivationInvalidated = null;
    }

    internal bool TreeActivationKeyPressed(bool repeat, UiKeyModifiers modifiers)
    {
        if (_ownerThread != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("Tree activation dispatch is owner-thread-only.");
        if (_state != UiWindowState.Open || _context.IsRetained || _interactionsStopped || IsOwnerModalInputBlocked ||
            (modifiers & (UiKeyModifiers.Alt | UiKeyModifiers.Super)) != 0 ||
            _menuSession?.IsModal == true || _menuBarSession?.IsModal == true || _menuBarMode ||
            _dropDownSession?.IsModal == true || IsDatePickerInputBlocked) return false;
        using var operation = EnterOperation();
        return _coordinator?.TreeActivationKeyPressed(repeat, modifiers == UiKeyModifiers.None) == true;
    }

    internal void BindPickerEnterHandler(Func<bool> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _pickerEnterHandler = handler;
    }

    internal void ClearPickerEnterHandler() => _pickerEnterHandler = null;

    internal void BindPickerEditShortcutHandler(Func<char, bool> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _pickerEditShortcutHandler = handler;
    }

    internal void ClearPickerEditShortcutHandler() => _pickerEditShortcutHandler = null;

    internal bool PickerEditShortcutPressed(char letter, UiKeyModifiers modifiers, bool repeat)
    {
        char key = char.ToUpperInvariant(letter);
        if (!(key == 'L' && modifiers == UiKeyModifiers.Control || key == 'D' && modifiers == UiKeyModifiers.Alt) ||
            _pickerEditShortcutHandler is not { } handler ||
            _ownerThread != Environment.CurrentManagedThreadId || IsPickerActivationBlocked || _coordinator is null)
            return false;
        UiNativeInputFacts facts = _native?.ReadInputFacts() ?? default;
        if (!facts.HostAlive || !facts.Active || !facts.KeyboardFocused || facts.NativeGestureActive || facts.NativeInputBlocked)
            return false;
        if (repeat) return true;
        using var operation = EnterOperation();
        return handler(key);
    }

    internal bool PickerEnterKeyPressed(bool repeat, UiKeyModifiers modifiers)
    {
        if (repeat || modifiers != UiKeyModifiers.None || _pickerEnterHandler is not { } handler ||
            _ownerThread != Environment.CurrentManagedThreadId || IsPickerActivationBlocked || _coordinator is null)
            return false;
        UiNativeInputFacts facts = _native?.ReadInputFacts() ?? default;
        if (!facts.HostAlive || !facts.Active || !facts.KeyboardFocused || facts.NativeGestureActive || facts.NativeInputBlocked)
            return false;
        using var operation = EnterOperation();
        return handler();
    }

    internal void BindPickerHistoryHandler(Func<bool, bool> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _pickerHistoryHandler = handler;
    }

    internal void ClearPickerHistoryHandler() => _pickerHistoryHandler = null;

    internal bool PickerHistoryKeyPressed(bool repeat, UiKeyModifiers modifiers, bool backward)
    {
        if (repeat || modifiers != UiKeyModifiers.Alt || _pickerHistoryHandler is not { } handler ||
            _ownerThread != Environment.CurrentManagedThreadId || IsPickerActivationBlocked || _coordinator is null)
            return false;
        UiNativeInputFacts facts = _native?.ReadInputFacts() ?? default;
        if (!facts.HostAlive || !facts.Active || !facts.KeyboardFocused || facts.NativeGestureActive || facts.NativeInputBlocked)
            return false;
        using var operation = EnterOperation();
        return handler(backward);
    }

    internal IDisposable RegisterFunctionKey(int number, UiKeyModifiers modifiers, Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        VerifyOpen();
        if (_interactionsStopped) throw new InvalidOperationException("Window interactions have stopped.");
        ValidateFunctionKey(number, modifiers);
        var key = (number, modifiers);
        if (_context.IsThemeSwapShortcut(number, modifiers))
            throw new InvalidOperationException("This shortcut is reserved by the UI context theme shortcut.");
        if (_functionKeys.ContainsKey(key)) throw new InvalidOperationException("This function-key chord is already registered.");
        var registration = new FunctionKeyRegistration(this, key, action);
        _functionKeys.Add(key, registration);
        return registration;
    }

    internal bool DispatchFunctionKey(int number, UiKeyModifiers modifiers, bool repeat)
    {
        if (_ownerThread != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("Shortcut dispatch is owner-thread-only.");
        if (_state != UiWindowState.Open || _context.IsRetained || _interactionsStopped || IsOwnerModalInputBlocked ||
            (modifiers & (UiKeyModifiers.Alt | UiKeyModifiers.Super)) != 0 ||
            (modifiers & ~(UiKeyModifiers.Shift | UiKeyModifiers.Control | UiKeyModifiers.Alt | UiKeyModifiers.Super)) != 0 ||
            !IsValidShortcutCode(number) || number is >= 13 and <= 15 && modifiers != UiKeyModifiers.None || number == 10 && modifiers == UiKeyModifiers.None ||
            number == 10 && modifiers == UiKeyModifiers.Shift || _menuSession?.IsModal == true ||
            _menuBarSession?.IsModal == true || _menuBarMode || _dropDownSession?.IsModal == true || IsDatePickerInputBlocked)
            return false;

        bool themeSwapShortcut = _context.IsThemeSwapShortcut(number, modifiers);
        _functionKeys.TryGetValue((number, modifiers), out FunctionKeyRegistration? registration);
        if (!themeSwapShortcut && registration?.Action is null) return false;

        UiNativeInputFacts facts = _native?.ReadInputFacts() ?? default;
        if (!facts.HostAlive || !facts.Active || !facts.KeyboardFocused || facts.NativeGestureActive || facts.NativeInputBlocked)
            return false;
        if (themeSwapShortcut)
        {
            if (repeat) return true;
            using var themeOperation = EnterOperation();
            Invoke(() => _context.CycleTheme(this));
            return true;
        }
        if (registration?.Action is not { } callback) return false;
        if (repeat) return number is >= 13 and <= 15 or >= '!' and <= '~';

        using var operation = EnterOperation();
        Invoke(callback);
        return true;
    }

    internal IDisposable RegisterCharacterShortcut(char character, Action action)
    {
        if (character is < '!' or > '~') throw new ArgumentOutOfRangeException(nameof(character));
        return RegisterFunctionKey(character, UiKeyModifiers.None, action);
    }

    internal bool DispatchCharacterShortcut(char character, UiKeyModifiers modifiers, bool repeat)
    {
        if (character is < '!' or > '~' ||
            (modifiers & ~(UiKeyModifiers.Shift | UiKeyModifiers.Control | UiKeyModifiers.Alt | UiKeyModifiers.Super)) != 0 ||
            (modifiers & (UiKeyModifiers.Control | UiKeyModifiers.Alt | UiKeyModifiers.Super)) != 0) return false;
        return DispatchFunctionKey(character, UiKeyModifiers.None, repeat);
    }

    internal bool DispatchControlLetterShortcut(char letter, UiKeyModifiers modifiers, bool repeat)
    {
        if (modifiers != UiKeyModifiers.Control && modifiers != (UiKeyModifiers.Control | UiKeyModifiers.Shift)) return false;
        char key = letter is >= 'a' and <= 'z' ? (char)(letter - ('a' - 'A')) : letter;
        return key is >= 'A' and <= 'Z' && DispatchFunctionKey(key, modifiers, repeat);
    }

    internal void StopFunctionKeys()
    {
        foreach (FunctionKeyRegistration registration in _functionKeys.Values) registration.ClearAction();
        _functionKeys.Clear();
    }

    private static void ValidateFunctionKey(int number, UiKeyModifiers modifiers)
    {
        if (!IsValidShortcutCode(number)) throw new ArgumentOutOfRangeException(nameof(number));
        if (number is >= 13 and <= 15 && modifiers != UiKeyModifiers.None)
            throw new ArgumentException("Named-key shortcuts do not accept modifiers.", nameof(modifiers));
        if ((modifiers & ~(UiKeyModifiers.Shift | UiKeyModifiers.Control)) != 0)
            throw new ArgumentOutOfRangeException(nameof(modifiers), "Only Shift and Control modifiers are supported.");
        if (number == 10 && modifiers is UiKeyModifiers.None or UiKeyModifiers.Shift)
            throw new ArgumentException("Plain F10 and Shift+F10 are reserved for native menu access.", nameof(number));
    }

    private static bool IsValidShortcutCode(int number) => number is >= 1 and <= 15 or >= '!' and <= '~';

    private void UnregisterFunctionKey(FunctionKeyRegistration registration)
    {
        if (_ownerThread != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("Shortcut registrations are owner-thread-only.");
        if (_functionKeys.TryGetValue(registration.Key, out FunctionKeyRegistration? current) && ReferenceEquals(current, registration))
            _functionKeys.Remove(registration.Key);
        registration.ClearAction();
    }

    internal bool HasFunctionKey(int number, UiKeyModifiers modifiers) =>
        _functionKeys.TryGetValue((number, modifiers), out FunctionKeyRegistration? registration) && registration.Action is not null;

    private sealed class FunctionKeyRegistration(UiWindow owner, (int Number, UiKeyModifiers Modifiers) key, Action action) : IDisposable
    {
        private UiWindow? _owner = owner;
        private Action? _action = action;
        internal (int Number, UiKeyModifiers Modifiers) Key { get; } = key;
        internal Action? Action => _action;
        internal void ClearAction() => _action = null;

        public void Dispose()
        {
            UiWindow? window = _owner;
            if (window is null) return;
            if (window._ownerThread != Environment.CurrentManagedThreadId)
                throw new InvalidOperationException("Shortcut registrations are owner-thread-only.");
            window.UnregisterFunctionKey(this);
            _owner = null;
        }
    }
}
