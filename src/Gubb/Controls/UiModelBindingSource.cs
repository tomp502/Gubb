namespace Gubb.Controls;

/// <summary>Names and reads one typed property on a binding model.</summary>
public class UiSourceProperty<TSource, TValue>
{
    internal Func<TSource, TValue> Getter { get; }

    /// <summary>Creates a source property definition for generated or handwritten binding code.</summary>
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
public sealed class UiWritableSourceProperty<TSource, TValue> : UiSourceProperty<TSource, TValue>
{
    internal Action<TSource, TValue> Setter { get; }

    /// <summary>Creates a writable source property definition for generated or handwritten binding code.</summary>
    public UiWritableSourceProperty(string name, Func<TSource, TValue> getValue,
        Action<TSource, TValue> setValue)
        : base(name, getValue)
    {
        ArgumentNullException.ThrowIfNull(setValue);
        Setter = setValue;
    }
}

/// <summary>Opts a partial static class into generated typed definitions for one model type.</summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class GubbBindingsForAttribute : Attribute
{
    /// <summary>Selects the model whose accessible instance properties are defined by this companion.</summary>
    /// <param name="modelType">The model type used by the generated source definitions.</param>
    public GubbBindingsForAttribute(Type modelType)
    {
        ArgumentNullException.ThrowIfNull(modelType);
    }
}
