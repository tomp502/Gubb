using Gubb.Hosting;

namespace Gubb.Shortcuts;

public enum Hotkey
{
    F1 = 1, F2, F3, F4, F5, F6, F7, F8, F9, F10, F11, F12,
    Enter = 13, Escape = 14, Backspace = 15,
    A = 'A', B = 'B', C = 'C', D = 'D', E = 'E', F = 'F', G = 'G', H = 'H', I = 'I', J = 'J',
    K = 'K', L = 'L', M = 'M', N = 'N', O = 'O', P = 'P', Q = 'Q', R = 'R', S = 'S', T = 'T',
    U = 'U', V = 'V', W = 'W', X = 'X', Y = 'Y', Z = 'Z'
}

[Flags]
public enum KeyModifiers
{
    None = 0,
    Shift = 1,
    Control = 2
}

public readonly record struct KeyChord(Hotkey Key, KeyModifiers Modifiers = KeyModifiers.None);

internal static class KeyChordValidation
{
    internal static (int Number, UiKeyModifiers Modifiers) Validate(KeyChord chord)
    {
        if (!Enum.IsDefined(chord.Key)) throw new ArgumentOutOfRangeException(nameof(chord), "The shortcut key must be F1 through F12, Enter, Escape, Backspace or a Latin letter.");
        if ((chord.Modifiers & ~(KeyModifiers.Shift | KeyModifiers.Control)) != 0)
            throw new ArgumentOutOfRangeException(nameof(chord), "Only Shift and Control modifiers are supported.");
        if ((int)chord.Key is >= 'A' and <= 'Z' && (chord.Modifiers & KeyModifiers.Control) == 0)
            throw new ArgumentException("Letter shortcuts require Control and may include Shift.", nameof(chord));
        if (chord.Key is Hotkey.Enter or Hotkey.Escape or Hotkey.Backspace && chord.Modifiers != KeyModifiers.None)
            throw new ArgumentException("Named-key shortcuts do not accept modifiers.", nameof(chord));
        if (chord.Key == Hotkey.F10 && chord.Modifiers is KeyModifiers.None or KeyModifiers.Shift)
            throw new ArgumentException("Plain F10 and Shift+F10 are reserved for native menu access.", nameof(chord));

        UiKeyModifiers modifiers = (chord.Modifiers.HasFlag(KeyModifiers.Shift) ? UiKeyModifiers.Shift : UiKeyModifiers.None) |
            (chord.Modifiers.HasFlag(KeyModifiers.Control) ? UiKeyModifiers.Control : UiKeyModifiers.None);
        return ((int)chord.Key, modifiers);
    }
}
