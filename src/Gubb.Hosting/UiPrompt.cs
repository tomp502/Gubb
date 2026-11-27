using Gubb.Controls;

namespace Gubb.Hosting;

/// <summary>A labelled action available in a window prompt.</summary>
public sealed record UiPromptAction(string Id, string Label);

/// <summary>Immutable input used to start a window prompt.</summary>
public sealed class UiPromptOptions
{
    private readonly UiPromptAction[] _actions;
    private readonly IReadOnlyList<UiPromptAction> _actionView;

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

    public string Message { get; }
    public IReadOnlyList<UiPromptAction> Actions => _actionView;
    public string SafeActionId { get; }
    public bool BlockOwnerInput { get; }
}

/// <summary>The result of attempting to show a window prompt.</summary>
public enum UiPromptStartResult { Started, Busy, Unavailable }
