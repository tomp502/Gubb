using Gubb.Hosting;

namespace Gubb.Shortcuts;

/// <summary>A logical key accepted by a <see cref="KeyChord"/> registration.</summary>
/// <remarks>Letter keys require Control; Plus, Minus and Digit0 require Control without Shift. F10 without Control is reserved for menu access.</remarks>
public enum Hotkey
{
    /// <summary>Function key F1.</summary>
    F1 = 1,
    /// <summary>Function key F2.</summary>
    F2,
    /// <summary>Function key F3.</summary>
    F3,
    /// <summary>Function key F4.</summary>
    F4,
    /// <summary>Function key F5.</summary>
    F5,
    /// <summary>Function key F6.</summary>
    F6,
    /// <summary>Function key F7.</summary>
    F7,
    /// <summary>Function key F8.</summary>
    F8,
    /// <summary>Function key F9.</summary>
    F9,
    /// <summary>Function key F10.</summary>
    F10,
    /// <summary>Function key F11.</summary>
    F11,
    /// <summary>Function key F12.</summary>
    F12,
    /// <summary>Enter.</summary>
    Enter = 13,
    /// <summary>Escape.</summary>
    Escape = 14,
    /// <summary>Backspace.</summary>
    Backspace = 15,
    /// <summary>The A key.</summary>
    A = 'A',
    /// <summary>The B key.</summary>
    B = 'B',
    /// <summary>The C key.</summary>
    C = 'C',
    /// <summary>The D key.</summary>
    D = 'D',
    /// <summary>The E key.</summary>
    E = 'E',
    /// <summary>The F key.</summary>
    F = 'F',
    /// <summary>The G key.</summary>
    G = 'G',
    /// <summary>The H key.</summary>
    H = 'H',
    /// <summary>The I key.</summary>
    I = 'I',
    /// <summary>The J key.</summary>
    J = 'J',
    /// <summary>The K key.</summary>
    K = 'K',
    /// <summary>The L key.</summary>
    L = 'L',
    /// <summary>The M key.</summary>
    M = 'M',
    /// <summary>The N key.</summary>
    N = 'N',
    /// <summary>The O key.</summary>
    O = 'O',
    /// <summary>The P key.</summary>
    P = 'P',
    /// <summary>The Q key.</summary>
    Q = 'Q',
    /// <summary>The R key.</summary>
    R = 'R',
    /// <summary>The S key.</summary>
    S = 'S',
    /// <summary>The T key.</summary>
    T = 'T',
    /// <summary>The U key.</summary>
    U = 'U',
    /// <summary>The V key.</summary>
    V = 'V',
    /// <summary>The W key.</summary>
    W = 'W',
    /// <summary>The X key.</summary>
    X = 'X',
    /// <summary>The Y key.</summary>
    Y = 'Y',
    /// <summary>The Z key.</summary>
    Z = 'Z',
    /// <summary>The plus key, registered only with Control and without Shift.</summary>
    Plus = '+',
    /// <summary>The minus key, registered only with Control and without Shift.</summary>
    Minus = '-',
    /// <summary>The zero key, registered only with Control and without Shift.</summary>
    Digit0 = '0'
}

/// <summary>Supported modifiers for a <see cref="KeyChord"/>.</summary>
[Flags]
public enum KeyModifiers
{
    /// <summary>No modifier.</summary>
    None = 0,
    /// <summary>The Shift modifier.</summary>
    Shift = 1,
    /// <summary>The Control modifier.</summary>
    Control = 2
}

/// <summary>A key and the supported modifiers that identify a registered shortcut.</summary>
/// <param name="Key">The logical key.</param>
/// <param name="Modifiers">The modifiers; defaults to <see cref="KeyModifiers.None"/>.</param>
public readonly record struct KeyChord(Hotkey Key, KeyModifiers Modifiers = KeyModifiers.None);

internal static class KeyChordValidation
{
    internal static (int Number, UiKeyModifiers Modifiers) Validate(KeyChord chord)
    {
        if (!Enum.IsDefined(chord.Key)) throw new ArgumentOutOfRangeException(nameof(chord), "The shortcut key must be F1 through F12, Enter, Escape, Backspace, a Latin letter, plus, minus or zero.");
        if ((chord.Modifiers & ~(KeyModifiers.Shift | KeyModifiers.Control)) != 0)
            throw new ArgumentOutOfRangeException(nameof(chord), "Only Shift and Control modifiers are supported.");
        if ((int)chord.Key is >= 'A' and <= 'Z' && (chord.Modifiers & KeyModifiers.Control) == 0)
            throw new ArgumentException("Letter shortcuts require Control and may include Shift.", nameof(chord));
        if ((chord.Key is Hotkey.Plus or Hotkey.Minus or Hotkey.Digit0) && chord.Modifiers != KeyModifiers.Control)
            throw new ArgumentException("Plus, minus and zero shortcuts require Control without Shift.", nameof(chord));
        if (chord.Key is Hotkey.Enter or Hotkey.Escape or Hotkey.Backspace && chord.Modifiers != KeyModifiers.None)
            throw new ArgumentException("Named-key shortcuts do not accept modifiers.", nameof(chord));
        if (chord.Key == Hotkey.F10 && chord.Modifiers is KeyModifiers.None or KeyModifiers.Shift)
            throw new ArgumentException("Plain F10 and Shift+F10 are reserved for native menu access.", nameof(chord));

        UiKeyModifiers modifiers = (chord.Modifiers.HasFlag(KeyModifiers.Shift) ? UiKeyModifiers.Shift : UiKeyModifiers.None) |
            (chord.Modifiers.HasFlag(KeyModifiers.Control) ? UiKeyModifiers.Control : UiKeyModifiers.None);
        return ((int)chord.Key, modifiers);
    }
}
