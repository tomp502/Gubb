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

    /// <summary>Captures one partial belonging directly to this instance, without crossing into another view.</summary>
    public static GeneratedBindingCapture CapturePartial(UiInstance owner, string id, string missingMessage,
        out UiInstance partial)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentException.ThrowIfNullOrEmpty(id);
        partial = FindPartial(owner, id) ?? throw new InvalidOperationException(missingMessage);
        return new GeneratedBindingCapture(owner, partial, id);
    }

    private static UiInstance? FindPartial(UiInstance owner, string id)
    {
        UiInstance? match = null;
        return Search(owner) ? match : null;

        bool Search(UiNode node)
        {
            foreach (UiNode child in node.InternalChildren)
            {
                if (child is UiInstance instance)
                {
                    if (instance.IsOwnedView || instance.Id != id) continue;
                    if (match is not null) return false;
                    match = instance;
                }
                else if (!Search(child))
                    return false;
            }
            return true;
        }
    }

    private static bool IsCapturedMember<T>(UiInstance scope, T target, string id) where T : UiElement
    {
        if (target is UiInstance && !ReferenceEquals(scope, target))
            return ReferenceEquals(FindPartial(scope, id), target);
        return ReferenceEquals(scope.Find<T>(id), target);
    }
}
