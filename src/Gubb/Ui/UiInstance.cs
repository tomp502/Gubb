namespace Gubb.Ui;

/// <summary>A named lookup scope that can be nested without isolating style resolution.</summary>
public sealed class UiInstance : UiElement
{
    /// <summary>Creates a named lookup scope that keeps style resolution connected to its parent tree.</summary>
    public UiInstance() { }

    // A separately bound view can reuse an ID from the form that hosts it.
    internal bool IsOwnedView { get; set; }

    /// <summary>Finds the first element of the requested type by its case-sensitive ID in this instance's own scope.</summary>
    /// <remarks>The search includes this instance and skips nested instances and their contents. Use <see cref="FindAll{T}(string)"/> to search across scopes.</remarks>
    /// <typeparam name="T">The element type to return.</typeparam>
    /// <param name="id">The ID to find.</param>
    /// <returns>The first matching element, or <see langword="null"/> when no match exists.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="id"/> is <see langword="null"/>.</exception>
    public T? Find<T>(string id) where T : UiElement
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(id);
        return UiNode.EnumerateScopeElements(this).FirstOrDefault(element => element.Id == id && element is T) as T;
    }

    /// <summary>Finds a required element of the requested type by its case-sensitive ID in this instance's own scope.</summary>
    /// <remarks>For an element in a nested instance, find that instance first and call <see cref="GetControl{T}(string)"/> on it. IDs in a nested scope are not returned by this instance's lookup.</remarks>
    /// <typeparam name="T">The element type to return.</typeparam>
    /// <param name="id">The ID to find.</param>
    /// <returns>The matching element.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="id"/> is null.</exception>
    /// <exception cref="InvalidOperationException">No element with this ID has the requested type.</exception>
    /// <example>
    /// <code>
    /// using System.Linq;
    ///
    /// UiInstance form = new();
    /// var save = new Button { Id = "save" };
    /// var name = new TextBox { Id = "name" };
    /// form.AddChild(save);
    /// form.AddChild(name);
    /// TextBox requiredName = form.GetControl&lt;TextBox&gt;("name");
    ///
    /// var shipping = new UiInstance { Id = "shipping" };
    /// shipping.AddChild(new TextBox { Id = "postcode" });
    /// form.AddChild(shipping);
    /// UiInstance shippingForm = form.FindAll&lt;UiInstance&gt;("shipping").Single();
    /// TextBox postcode = shippingForm.GetControl&lt;TextBox&gt;("postcode");
    /// </code>
    /// </example>
    public T GetControl<T>(string id) where T : UiElement =>
        Find<T>(id) ?? throw new InvalidOperationException($"No control with id '{id}' has type {typeof(T).Name}.");

    /// <summary>Finds matching elements across nested instance scopes, including duplicate IDs.</summary>
    /// <typeparam name="T">The element type to return.</typeparam>
    /// <param name="id">The case-sensitive ID to find.</param>
    /// <returns>A read-only snapshot in tree order, including this instance if it matches. The list is empty if there are no matches.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="id"/> is <see langword="null"/>.</exception>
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
