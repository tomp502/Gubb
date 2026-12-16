using Gubb.Controls;

namespace Gubb.Hosting;

/// <summary>A labelled action available in a window prompt.</summary>
/// <param name="Id">The unique identifier returned when this action is chosen.</param>
/// <param name="Label">The text shown on the action control.</param>
public sealed record UiPromptAction(string Id, string Label);

/// <summary>Immutable input used to start a window prompt.</summary>
public sealed class UiPromptOptions
{
    private readonly UiPromptAction[] _actions;
    private readonly IReadOnlyList<UiPromptAction> _actionView;

    /// <summary>Creates prompt content and its close-without-selection action.</summary>
    /// <param name="message">The text shown above the prompt actions.</param>
    /// <param name="actions">At least one action, copied in display order; IDs and labels must be non-empty and IDs unique.</param>
    /// <param name="safeActionId">ID returned when the prompt closes without a selected action.</param>
    /// <param name="blockOwnerInput">Whether the prompt prevents input to its owner while open.</param>
    public UiPromptOptions(string message, IReadOnlyList<UiPromptAction> actions, string safeActionId,
        bool blockOwnerInput = true)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(actions);
        if (actions.Count == 0) throw new ArgumentException("A prompt must have at least one action.", nameof(actions));
        _actions = actions.ToArray();
        _actionView = Array.AsReadOnly(_actions);
        if (_actions.Any(action => action is null || string.IsNullOrWhiteSpace(action.Id) || string.IsNullOrWhiteSpace(action.Label)))
            throw new ArgumentException("Prompt actions need non-empty IDs and labels.", nameof(actions));
        if (_actions.Select(action => action.Id).Distinct(StringComparer.Ordinal).Count() != _actions.Length)
            throw new ArgumentException("Prompt action IDs must be unique.", nameof(actions));
        if (!_actions.Any(action => string.Equals(action.Id, safeActionId, StringComparison.Ordinal)))
            throw new ArgumentException("The safe action ID must identify a prompt action.", nameof(safeActionId));
        Message = message;
        SafeActionId = safeActionId;
        BlockOwnerInput = blockOwnerInput;
    }

    /// <summary>Gets the prompt text.</summary>
    public string Message { get; }
    /// <summary>Gets the immutable ordered actions copied at construction.</summary>
    public IReadOnlyList<UiPromptAction> Actions => _actionView;
    /// <summary>Gets the action ID returned when the prompt closes without a selection.</summary>
    public string SafeActionId { get; }
    /// <summary>Gets whether the prompt blocks input to its owner while it is open.</summary>
    public bool BlockOwnerInput { get; }
}

/// <summary>The result of attempting to show a window prompt.</summary>
public enum UiPromptStartResult
{
    /// <summary>The prompt opened and will report a selected or safe action later.</summary>
    Started,
    /// <summary>An interaction already occupies the window's prompt slot.</summary>
    Busy,
    /// <summary>The window cannot currently start a prompt.</summary>
    Unavailable
}
