using Gubb.Hosting;

namespace Gubb.Shortcuts;

public static class Hotkeys
{
    public static IDisposable Register(UiWindow window, KeyChord chord, Action action)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(action);
        (int number, UiKeyModifiers modifiers) = KeyChordValidation.Validate(chord);
        return window.RegisterFunctionKey(number, modifiers, action);
    }

    public static IDisposable RegisterCharacter(UiWindow window, char character, Action action)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(action);
        if (character is < '!' or > '~') throw new ArgumentOutOfRangeException(nameof(character), "Only printable ASCII characters other than space are supported.");
        return window.RegisterCharacterShortcut(character, action);
    }
}
