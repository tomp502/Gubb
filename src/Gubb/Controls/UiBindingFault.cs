namespace Gubb.Controls;

/// <summary>Identifies the direction in which a binding operation failed.</summary>
public enum UiBindingFaultDirection
{
    /// <summary>The initial read or subscription failed while a binding was being connected.</summary>
    Setup,
    /// <summary>A source notification could not be read or written to the UI target.</summary>
    ModelToTarget,
    /// <summary>A target edit could not be validated or written to the model.</summary>
    TargetToModel
}

/// <summary>Describes one exception raised while a scalar or draft binding was active.</summary>
/// <param name="Error">The original exception from the binding operation.</param>
/// <param name="TargetId">The target's ID when the binding was created, if it had one.</param>
/// <param name="TargetType">The target's runtime type.</param>
/// <param name="MemberName">The model property name supplied when the binding was created.</param>
/// <param name="Direction">The setup, model-to-target or target-to-model operation that failed.</param>
public sealed record UiBindingFault(
    Exception Error,
    string? TargetId,
    Type TargetType,
    string MemberName,
    UiBindingFaultDirection Direction)
{
    /// <summary>The ID of the compiled partial scope that owns this binding, when one was supplied.</summary>
    public string? ScopeId { get; init; }
}

internal sealed class UiBindingFaultReporter
{
    private readonly Action<UiBindingFault> _callback;
    private readonly string? _targetId;
    private readonly Type _targetType;
    private readonly string _memberName;

    internal UiBindingFaultReporter(Gubb.Ui.UiElement target, string memberName, Action<UiBindingFault> callback)
    {
        _targetId = target.Id;
        _targetType = target.GetType();
        _memberName = memberName;
        _callback = callback ?? throw new ArgumentNullException(nameof(callback));
    }

    internal void Report(Exception error, UiBindingFaultDirection direction) =>
        _callback(new UiBindingFault(error, _targetId, _targetType, _memberName, direction));

    internal void Rethrow(Exception error, UiBindingFaultDirection direction,
        IReadOnlyList<Exception>? cleanupErrors = null)
    {
        Exception? callbackError = null;
        try
        {
            Report(error, direction);
        }
        catch (Exception failure)
        {
            callbackError = failure;
        }

        if (cleanupErrors is { Count: > 0 } || callbackError is not null)
        {
            var errors = new List<Exception>(1 + (cleanupErrors?.Count ?? 0) + (callbackError is null ? 0 : 1)) { error };
            if (cleanupErrors is not null) errors.AddRange(cleanupErrors);
            if (callbackError is not null) errors.Add(callbackError);
            throw new AggregateException("The binding operation and its cleanup or fault callback failed.", errors);
        }
        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }
}

internal sealed class UiBindingSetupFailure(Exception error, Exception cleanupError) : Exception(error.Message, error)
{
    internal Exception Error { get; } = error;
    internal Exception CleanupError { get; } = cleanupError;
}
