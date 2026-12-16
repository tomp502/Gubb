using System.ComponentModel;

namespace Gubb.Ui;

/// <summary>Identifies the exact live target in a generated HTML binding scope.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class GeneratedBindingCapture
{
    private readonly UiInstance _scope;
    private readonly UiElement _target;
    private readonly string _id;
    private GeneratedBindingCapture(UiInstance scope, UiElement target, string id)
    {
        _scope = scope;
        _target = target;
        _id = id;
    }

    /// <summary>Captures the exact live target currently present in its binding scope.</summary>
    public static GeneratedBindingCapture Capture<T>(UiInstance scope, T target, string id)
        where T : UiElement
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrEmpty(id);
        if (scope.IsDisposed || target.IsDisposed || !IsCapturedMember(scope, target, id))
            throw new InvalidOperationException($"Binding target '{id}' is missing or outside its captured scope.");

        return new GeneratedBindingCapture(scope, target, id);
    }

    /// <summary>Checks that the exact captured target is still live and present in its scope.</summary>
    public bool IsCurrent<T>(UiInstance scope, T target) where T : UiElement
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(target);
        return ReferenceEquals(scope, _scope) && ReferenceEquals(target, _target) &&
            !scope.IsDisposed && !target.IsDisposed && IsCapturedMember(scope, target, _id);
    }

    private static bool IsCapturedMember<T>(UiInstance scope, T target, string id) where T : UiElement
    {
        if (target is UiInstance)
        {
            IReadOnlyList<T> matches = scope.FindAll<T>(id);
            return matches.Count == 1 && ReferenceEquals(matches[0], target);
        }
        return ReferenceEquals(scope.Find<T>(id), target);
    }
}
