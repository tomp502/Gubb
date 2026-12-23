namespace Gubb.Compilation;

/// <summary>Declares the key by which compiled forms can refer to a reusable Gubb control.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class GubbComponentAttribute(string key) : Attribute
{
    /// <summary>Gets the component's unique qualified key.</summary>
    public string Key { get; } = !CompiledComponentRegistration.IsValidKey(key)
        ? throw new ArgumentException("A component key must be a namespaced lowercase key such as 'example.search-field'.", nameof(key))
        : key;
}

/// <summary>Declares a compiler-specific authored name for a Gubb component.</summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class GubbMarkupNameAttribute(string compiler, string name) : Attribute
{
    /// <summary>Gets the compiler name, such as <c>html</c> or <c>xaml</c>.</summary>
    public string Compiler { get; } = string.IsNullOrWhiteSpace(compiler)
        ? throw new ArgumentException("A compiler name cannot be blank.", nameof(compiler))
        : compiler;

    /// <summary>Gets the name used in that compiler's markup.</summary>
    public string Name { get; } = string.IsNullOrWhiteSpace(name)
        ? throw new ArgumentException("A markup name cannot be blank.", nameof(name))
        : name;
}

/// <summary>Marks a public component property as available to compiled one-way or two-way bindings.</summary>
/// <remarks>Set <see cref="TwoWay"/> to request a generated typed descriptor in the component author’s project.</remarks>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class GubbBindableAttribute : Attribute
{
    /// <summary>Declares a one-way bindable property.</summary>
    public GubbBindableAttribute() { }

    /// <summary>Declares a two-way bindable property backed by a public static binding descriptor.</summary>
    /// <param name="propertyDescriptorName">The name of the public static <see cref="Gubb.Controls.UiBindingProperty{TTarget, TValue}"/> member.</param>
    public GubbBindableAttribute(string propertyDescriptorName)
    {
        PropertyDescriptorName = string.IsNullOrWhiteSpace(propertyDescriptorName)
            ? throw new ArgumentException("A property descriptor name cannot be blank.", nameof(propertyDescriptorName))
            : propertyDescriptorName;
    }

    /// <summary>Gets or sets whether the declaring control project generates the ordinary two-way descriptor.</summary>
    public bool TwoWay { get; set; }

    /// <summary>Gets the explicitly named two-way descriptor, or <see langword="null"/> for one-way or generated binding.</summary>
    public string? PropertyDescriptorName { get; }
}
