namespace Gubb.Hosting;

/// <summary>The semantic kind shown with a message box.</summary>
public enum UiMessageBoxKind { Information, Warning, Error, Question }

/// <summary>A standard message-box action set.</summary>
public enum UiMessageBoxButtonSet { Ok, OkCancel, YesNo, YesNoCancel }

/// <summary>Immutable input for an owned message box.</summary>
public sealed class UiMessageBoxOptions
{
    private readonly UiPromptAction[] _actions;
    private readonly IReadOnlyList<UiPromptAction> _actionView;

    public UiMessageBoxOptions(string title, string message, UiMessageBoxKind kind,
        IReadOnlyList<UiPromptAction> actions, string defaultActionId, string safeActionId)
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

        _actionView = Array.AsReadOnly(_actions);
        Title = title;
        Message = message;
        Kind = kind;
        DefaultActionId = defaultActionId;
        SafeActionId = safeActionId;
    }

    public string Title { get; }
    public string Message { get; }
    public UiMessageBoxKind Kind { get; }
    public IReadOnlyList<UiPromptAction> Actions => _actionView;
    public string DefaultActionId { get; }
    public string SafeActionId { get; }

    /// <summary>Creates a standard action set with its documented IDs and defaults.</summary>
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
