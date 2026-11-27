using System.ComponentModel;

namespace Gubb.Ui;

/// <summary>Opaque target and tree-path snapshot used by generated HTML binding setup.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class GeneratedBindingCapture
{
    private readonly UiInstance _scope;
    private readonly UiElement _target;
    private readonly string _id;
    private readonly Entry[] _path;

    private GeneratedBindingCapture(UiInstance scope, UiElement target, string id, Entry[] path)
    {
        _scope = scope;
        _target = target;
        _id = id;
        _path = path;
    }

    /// <summary>Captures a target and its path within its prepared binding scope.</summary>
    public static GeneratedBindingCapture Capture<T>(UiInstance scope, T target, string id)
        where T : UiElement
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrEmpty(id);
        if (scope.IsDisposed || target.IsDisposed || !IsCapturedMember(scope, target, id))
            throw new InvalidOperationException($"Binding target '{id}' is missing or outside its captured scope.");

        var path = new List<Entry>();
        for (UiNode? current = target; current is not null; current = current.Parent)
        {
            path.Add(new Entry(current, current.Parent, current.AttachmentVersion, current.ParentLinkRevision));
            if (ReferenceEquals(current, scope)) break;
        }
        if (path.Count == 0 || !ReferenceEquals(path[^1].Node, scope))
            throw new InvalidOperationException($"Binding target '{id}' is outside its captured scope.");
        return new GeneratedBindingCapture(scope, target, id, path.ToArray());
    }

    /// <summary>Checks that the exact target remains in its captured scope and tree path.</summary>
    public bool IsCurrent<T>(UiInstance scope, T target) where T : UiElement
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(target);
        if (!ReferenceEquals(scope, _scope) || !ReferenceEquals(target, _target) ||
            scope.IsDisposed || target.IsDisposed || !IsCapturedMember(scope, target, _id)) return false;

        UiNode? current = target;
        foreach (Entry entry in _path)
        {
            if (!ReferenceEquals(current, entry.Node) || current is null || current.IsDisposed ||
                current.AttachmentVersion != entry.AttachmentVersion || current.ParentLinkRevision != entry.ParentLinkRevision ||
                !ReferenceEquals(current.Parent, entry.Parent)) return false;
            current = current.Parent;
        }
        return ReferenceEquals(_path[^1].Node, scope);
    }

    private readonly record struct Entry(UiNode Node, UiNode? Parent, long AttachmentVersion, long ParentLinkRevision);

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
