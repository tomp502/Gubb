namespace Gubb.Hosting;

using Gubb.Styling;

/// <summary>The semantic kind shown with a message box.</summary>
public enum UiMessageBoxKind
{
    /// <summary>Informational content.</summary>
    Information,
    /// <summary>Warning presentation.</summary>
    Warning,
    /// <summary>An error or failed operation.</summary>
    Error,
    /// <summary>A question that asks the user to choose an action.</summary>
    Question
}

/// <summary>A standard message-box action set.</summary>
public enum UiMessageBoxButtonSet
{
    /// <summary>One <c>OK</c> action.</summary>
    Ok,
    /// <summary><c>OK</c> and <c>Cancel</c> actions.</summary>
    OkCancel,
    /// <summary><c>Yes</c> and <c>No</c> actions.</summary>
    YesNo,
    /// <summary><c>Yes</c>, <c>No</c> and <c>Cancel</c> actions.</summary>
    YesNoCancel
}

/// <summary>Immutable input for an owned message box.</summary>
public sealed class UiMessageBoxOptions
{
    private readonly UiPromptAction[] _actions;
    private readonly IReadOnlyList<UiPromptAction> _actionView;
    private readonly StyleSheet[] _authorStyleSheets;
    private readonly IReadOnlyList<StyleSheet> _authorStyleSheetView;

    /// <summary>Creates message content and its action policy for an owned message window.</summary>
    /// <param name="title">The non-empty window title; null characters are rejected.</param>
    /// <param name="message">The message text. An empty string is allowed.</param>
    /// <param name="kind">The semantic message kind used by the generated content.</param>
    /// <param name="actions">At least one action with a unique non-empty ID and label.</param>
    /// <param name="defaultActionId">ID of the action invoked by the default action key.</param>
    /// <param name="safeActionId">ID used when the window is closed without choosing an action.</param>
    /// <param name="authorStyleSheets">Optional author sheets applied to the generated Gubb message window.</param>
    public UiMessageBoxOptions(string title, string message, UiMessageBoxKind kind,
        IReadOnlyList<UiPromptAction> actions, string defaultActionId, string safeActionId,
        IReadOnlyList<StyleSheet>? authorStyleSheets = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        if (title.Contains('\0')) throw new ArgumentException("The title cannot contain a null character.", nameof(title));
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(actions);
        if (!Enum.IsDefined(kind)) throw new ArgumentOutOfRangeException(nameof(kind));
        if (actions.Count == 0) throw new ArgumentException("A message box must have at least one action.", nameof(actions));

        _actions = actions.ToArray();
        if (_actions.Any(action => action is null || string.IsNullOrWhiteSpace(action.Id) || string.IsNullOrWhiteSpace(action.Label)))
            throw new ArgumentException("Message box actions need non-empty IDs and labels.", nameof(actions));
        if (_actions.Select(action => action.Id).Distinct(StringComparer.Ordinal).Count() != _actions.Length)
            throw new ArgumentException("Message box action IDs must be unique.", nameof(actions));
        if (!_actions.Any(action => string.Equals(action.Id, defaultActionId, StringComparison.Ordinal)))
            throw new ArgumentException("The default action ID must identify a message box action.", nameof(defaultActionId));
        if (!_actions.Any(action => string.Equals(action.Id, safeActionId, StringComparison.Ordinal)))
            throw new ArgumentException("The safe action ID must identify a message box action.", nameof(safeActionId));

        _authorStyleSheets = authorStyleSheets?.ToArray() ?? [];
        if (_authorStyleSheets.Any(sheet => sheet is null))
            throw new ArgumentException("Author style sheets cannot contain null entries.", nameof(authorStyleSheets));

        _actionView = Array.AsReadOnly(_actions);
        _authorStyleSheetView = Array.AsReadOnly(_authorStyleSheets);
        Title = title;
        Message = message;
        Kind = kind;
        DefaultActionId = defaultActionId;
        SafeActionId = safeActionId;
    }

    /// <summary>Gets the title of the generated message window.</summary>
    public string Title { get; }
    /// <summary>Gets the message text shown in the generated window.</summary>
    public string Message { get; }
    /// <summary>Gets the semantic kind applied to the message.</summary>
    public UiMessageBoxKind Kind { get; }
    /// <summary>Gets the immutable ordered action list copied at construction.</summary>
    public IReadOnlyList<UiPromptAction> Actions => _actionView;
    /// <summary>Gets the action ID used by the default action key.</summary>
    public string DefaultActionId { get; }
    /// <summary>Gets the action ID used when the window closes without an action.</summary>
    public string SafeActionId { get; }

    /// <summary>Gets the immutable author style sheet snapshot for the generated message window.</summary>
    /// <remarks>The generated parts use <c>.gubb-message-dialog-shell</c>, <c>.gubb-message-dialog-message</c>,
    /// <c>.gubb-message-dialog-actions</c>, and <c>.gubb-message-dialog-action</c> classes.</remarks>
    public IReadOnlyList<StyleSheet> AuthorStyleSheets => _authorStyleSheetView;

    /// <summary>Creates a standard action set with its documented IDs and defaults.</summary>
    /// <remarks><c>OK</c> uses ID <c>ok</c> for both default and safe actions. <c>OK/Cancel</c> uses <c>cancel</c> for both; <c>Yes/No</c> uses <c>no</c>; <c>Yes/No/Cancel</c> uses <c>cancel</c>.</remarks>
    /// <param name="title">The non-empty window title.</param>
    /// <param name="message">The message text.</param>
    /// <param name="kind">The semantic message kind.</param>
    /// <param name="buttonSet">The standard action labels and default/safe action.</param>
    /// <returns>Options containing the selected actions.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="buttonSet"/> is not a defined value.</exception>
    public static UiMessageBoxOptions ForButtons(string title, string message, UiMessageBoxKind kind,
        UiMessageBoxButtonSet buttonSet)
    {
        (UiPromptAction[] actions, string defaultAction, string safeAction) = buttonSet switch
        {
            UiMessageBoxButtonSet.Ok => (new UiPromptAction[] { new("ok", "OK") }, "ok", "ok"),
            UiMessageBoxButtonSet.OkCancel => (new UiPromptAction[] { new("ok", "OK"), new("cancel", "Cancel") }, "cancel", "cancel"),
            UiMessageBoxButtonSet.YesNo => (new UiPromptAction[] { new("yes", "Yes"), new("no", "No") }, "no", "no"),
            UiMessageBoxButtonSet.YesNoCancel => (new UiPromptAction[] { new("yes", "Yes"), new("no", "No"), new("cancel", "Cancel") }, "cancel", "cancel"),
            _ => throw new ArgumentOutOfRangeException(nameof(buttonSet))
        };
        return new UiMessageBoxOptions(title, message, kind, actions, defaultAction, safeAction);
    }
}
