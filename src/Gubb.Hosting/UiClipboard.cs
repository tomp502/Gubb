using Gubb.Controls;

namespace Gubb.Hosting;

/// <summary>Identifies a TextEditor clipboard command available to application menus.</summary>
public enum TextClipboardCommand
{
    /// <summary>Copies the current selection to the system clipboard.</summary>
    Copy,
    /// <summary>Copies and removes the current selection.</summary>
    Cut,
    /// <summary>Replaces the current selection with system clipboard text.</summary>
    Paste
}

/// <summary>Reads and writes plain text through the native clipboard owned by a UI window.</summary>
public sealed class UiClipboard
{
    private readonly UiWindow _window;

    internal UiClipboard(UiWindow window) => _window = window;

    /// <summary>Submits plain text to the system clipboard.</summary>
    /// <remarks>A successful result means the text was submitted locally; it does not mean another application has read it.</remarks>
    public ClipboardWriteResult WriteText(string text) => _window.WriteClipboardText(text);

    /// <summary>Reads plain text from the system clipboard asynchronously.</summary>
    /// <remarks>
    /// Call on the window's owner thread. Each window shares one pending read between this method
    /// and editor Paste. When the window accepts another read, it completes the previous pending
    /// read with <see cref="ClipboardStatus.Cancelled"/>. Closing the window also cancels its pending read.
    /// Capture <see cref="UiWindow.Posts"/> on the owner thread and use it to update the UI if
    /// the continuation runs elsewhere.
    /// </remarks>
    public ValueTask<ClipboardReadResult> ReadTextAsync(CancellationToken cancellationToken = default) =>
        _window.ReadClipboardTextAsync(cancellationToken);

    /// <summary>Reports whether a menu clipboard command can act on the supplied editor.</summary>
    /// <remarks>
    /// Call on the window's owner thread. During a registered menu item's synchronous provider,
    /// availability is checked against that opening's recorded return-focus target; otherwise the
    /// editor must have keyboard focus. This reads retained editor and control state only. It does
    /// not run layout or inspect the system clipboard.
    /// </remarks>
    public bool CanExecute(TextEditor editor, TextClipboardCommand command)
    {
        ArgumentNullException.ThrowIfNull(editor);
        return _window.CanExecuteTextClipboardCommand(editor, command);
    }

    /// <summary>Attempts a menu clipboard command on the supplied, currently focused editor.</summary>
    /// <remarks>
    /// Call on the window's owner thread. The command is admitted to the same guarded editor path
    /// used by keyboard Cut, Copy and Paste. A true result means the command was admitted; an
    /// asynchronous Paste may still be discarded if its target or edit state changes.
    /// </remarks>
    public bool TryExecute(TextEditor editor, TextClipboardCommand command)
    {
        ArgumentNullException.ThrowIfNull(editor);
        return _window.TryExecuteTextClipboardCommand(editor, command);
    }
}
