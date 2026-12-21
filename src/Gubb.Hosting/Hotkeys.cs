using Gubb.Hosting;

namespace Gubb.Shortcuts;

/// <summary>Registers application shortcuts on a Gubb window.</summary>
/// <remarks>These shortcuts belong to the supplied <see cref="UiWindow"/>; they are not operating-system-wide hotkeys.</remarks>
public static class Hotkeys
{
    /// <summary>Registers a named-key or Control-letter shortcut for one window.</summary>
    /// <param name="window">The open window that owns the shortcut.</param>
    /// <param name="chord">The key and supported modifiers.</param>
    /// <param name="action">The callback invoked when the chord is dispatched to this active window.</param>
    /// <returns>A registration token; dispose it on the owning window thread to remove the shortcut.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="window"/> or <paramref name="action"/> is null.</exception>
    /// <exception cref="ArgumentException">A letter has no Control modifier, or a named key uses modifiers it does not accept.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The key or modifier combination is unsupported.</exception>
    /// <exception cref="InvalidOperationException">The call is not on the owning window thread, the window is not open, interactions have stopped, the chord is already registered, or it is reserved for theme switching.</exception>
    /// <remarks>Registration and token disposal are owner-thread-only. Letters require Control and may also use Shift. Control+Plus, Control+Minus and Control+Digit0 require Control without Shift. Enter, Escape and Backspace take no modifiers; plain F10 and Shift+F10 are reserved for native menu access.</remarks>
    public static IDisposable Register(UiWindow window, KeyChord chord, Action action)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(action);
        (int number, UiKeyModifiers modifiers) = KeyChordValidation.Validate(chord);
        return window.RegisterFunctionKey(number, modifiers, action);
    }

    /// <summary>Registers a printable ASCII character shortcut for one window.</summary>
    /// <param name="window">The open window that owns the shortcut.</param>
    /// <param name="character">A printable ASCII character other than space.</param>
    /// <param name="action">The callback invoked when the character is dispatched to this active window.</param>
    /// <returns>A registration token; dispose it on the owning window thread to remove the shortcut.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="window"/> or <paramref name="action"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="character"/> is outside <c>!</c> through <c>~</c>.</exception>
    /// <exception cref="InvalidOperationException">The call is not on the owning window thread, the window is not open, interactions have stopped, the character is already registered, or its key is reserved.</exception>
    /// <remarks>Registration and token disposal are owner-thread-only. The callback is scoped to the supplied Gubb window, not registered with the operating system. Use <see cref="Register(UiWindow, KeyChord, Action)"/> for modifier chords and named keys.</remarks>
    public static IDisposable RegisterCharacter(UiWindow window, char character, Action action)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(action);
        if (character is < '!' or > '~') throw new ArgumentOutOfRangeException(nameof(character), "Only printable ASCII characters other than space are supported.");
        return window.RegisterFunctionKey(character, UiKeyModifiers.None, action);
    }
}
