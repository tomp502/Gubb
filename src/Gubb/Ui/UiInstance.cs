namespace Gubb.Ui;

/// <summary>A named lookup scope that can be nested without isolating style resolution.</summary>
public sealed class UiInstance : UiElement
{
    /// <summary>Creates a named lookup scope that keeps style resolution connected to its parent tree.</summary>
    public UiInstance() { }

    /// <summary>Finds the first element of the requested type with this ID in the instance's own scope.</summary>
    /// <typeparam name="T">The element type to return.</typeparam>
    /// <param name="id">The ID to find.</param>
    /// <returns>The first matching element, or <see langword="null"/> when no match exists.</returns>
    public T? Find<T>(string id) where T : UiElement
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(id);
        return UiNode.EnumerateScopeElements(this).FirstOrDefault(element => element.Id == id && element is T) as T;
    }

    /// <summary>Finds matching elements across nested instance scopes, including duplicate IDs.</summary>
    public IReadOnlyList<T> FindAll<T>(string id) where T : UiElement
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(id);
        return Array.AsReadOnly(UiNode.EnumerateAllElements(this)
            .Where(element => element.Id == id && element is T)
            .Cast<T>()
            .ToArray());
    }
}
