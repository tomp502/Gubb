namespace Gubb.Controls;

/// <summary>Names and reads one typed property on a binding model.</summary>
/// <typeparam name="TSource">The model type that owns the property.</typeparam>
/// <typeparam name="TValue">The property value type.</typeparam>
public class UiSourceProperty<TSource, TValue>
{
    internal Func<TSource, TValue> Getter { get; }

    /// <summary>Creates a source property definition for generated or handwritten binding code.</summary>
    /// <param name="name">The model property name used to match change notifications.</param>
    /// <param name="getValue">Reads the current value from a model instance.</param>
    /// <exception cref="ArgumentException"><paramref name="name"/> is null or empty.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="getValue"/> is null.</exception>
    public UiSourceProperty(string name, Func<TSource, TValue> getValue)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(getValue);
        Name = name;
        Getter = getValue;
    }

    /// <summary>The model property name used for change notifications.</summary>
    public string Name { get; }
}

/// <summary>Names, reads and writes one typed property on a binding model.</summary>
/// <typeparam name="TSource">The model type that owns the property.</typeparam>
/// <typeparam name="TValue">The property value type.</typeparam>
public sealed class UiWritableSourceProperty<TSource, TValue> : UiSourceProperty<TSource, TValue>
{
    internal Action<TSource, TValue> Setter { get; }

    /// <summary>Creates a writable source property definition for generated or handwritten binding code.</summary>
    /// <param name="name">The model property name used to match change notifications.</param>
    /// <param name="getValue">Reads the current value from a model instance.</param>
    /// <param name="setValue">Writes a new value to a model instance.</param>
    /// <exception cref="ArgumentException"><paramref name="name"/> is null or empty.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="getValue"/> or <paramref name="setValue"/> is null.</exception>
    public UiWritableSourceProperty(string name, Func<TSource, TValue> getValue,
        Action<TSource, TValue> setValue)
        : base(name, getValue)
    {
        ArgumentNullException.ThrowIfNull(setValue);
        Setter = setValue;
    }
}

/// <summary>Opts a partial static class into generated typed definitions for one model type.</summary>
/// <remarks>Declare the attribute on the class where generated definitions should be added. The model must be a class with accessible instance properties.</remarks>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class GubbBindingsForAttribute : Attribute
{
    /// <summary>Selects the model whose accessible instance properties are defined by this companion.</summary>
    /// <param name="modelType">The model type used by the generated source definitions.</param>
    /// <exception cref="ArgumentNullException"><paramref name="modelType"/> is null.</exception>
    public GubbBindingsForAttribute(Type modelType)
    {
        ArgumentNullException.ThrowIfNull(modelType);
    }
}
