namespace Gubb.Ui;

/// <summary>A named lookup scope that can be nested without isolating style resolution.</summary>
public sealed class UiInstance : UiElement
{
    public UiInstance() { }

    public T? Find<T>(string id) where T : UiElement
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(id);
        return UiNode.EnumerateScope(this).FirstOrDefault(element => element.Id == id && element is T) as T;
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
