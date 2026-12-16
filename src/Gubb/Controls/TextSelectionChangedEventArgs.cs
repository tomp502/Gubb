namespace Gubb.Controls;

/// <summary>Immutable anchor and active-caret values before and after a selection change.</summary>
/// <remarks>Offsets are UTF-16 code units. The anchor preserves selection direction; <c>Caret</c> is the active end.</remarks>
/// <param name="oldAnchor">The anchor before the change.</param>
/// <param name="oldCaret">The active caret before the change.</param>
/// <param name="newAnchor">The anchor after the change.</param>
/// <param name="newCaret">The active caret after the change.</param>
public sealed class TextSelectionChangedEventArgs(int oldAnchor, int oldCaret, int newAnchor, int newCaret) : EventArgs
{
    /// <summary>Gets the selection anchor before the change.</summary>
    public int OldAnchor { get; } = oldAnchor;

    /// <summary>Gets the active caret before the change.</summary>
    public int OldCaret { get; } = oldCaret;

    /// <summary>Gets the selection anchor after the change.</summary>
    public int NewAnchor { get; } = newAnchor;

    /// <summary>Gets the active caret after the change.</summary>
    public int NewCaret { get; } = newCaret;
}
