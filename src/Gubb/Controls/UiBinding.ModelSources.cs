using System.ComponentModel;

namespace Gubb.Controls;

public static partial class UiBinding
{
    /// <summary>Binds a TextBox to one typed writable model property.</summary>
    public static IDisposable BindText<TSource>(TextBox target, TSource source,
        UiWritableSourceProperty<TSource, string> property)
        where TSource : class, INotifyPropertyChanged
    {
        ArgumentNullException.ThrowIfNull(property);
        return BindText(target, source, property.Name, property.Getter, property.Setter);
    }

    /// <summary>Creates a replaceable TextBox binding to one typed writable model property.</summary>
    public static UiBindingAttachment<TSource> BindTextAttachment<TSource>(TextBox target, TSource source,
        UiWritableSourceProperty<TSource, string> property)
        where TSource : class, INotifyPropertyChanged
    {
        ArgumentNullException.ThrowIfNull(property);
        return BindTextAttachment(target, source, property.Name, property.Getter, property.Setter);
    }

    /// <summary>Creates a replaceable TextBox binding to one typed model property and reports binding faults.</summary>
    public static UiBindingAttachment<TSource> BindTextAttachment<TSource>(TextBox target, TSource source,
        UiWritableSourceProperty<TSource, string> property, Action<UiBindingFault> onFault)
        where TSource : class, INotifyPropertyChanged
    {
        ArgumentNullException.ThrowIfNull(property);
        return BindTextAttachment(target, source, property.Name, property.Getter, property.Setter, onFault);
    }

    /// <summary>Binds a CheckBox to one typed writable model property.</summary>
    public static IDisposable BindChecked<TSource>(CheckBox target, TSource source,
        UiWritableSourceProperty<TSource, bool> property)
        where TSource : class, INotifyPropertyChanged
    {
        ArgumentNullException.ThrowIfNull(property);
        return BindChecked(target, source, property.Name, property.Getter, property.Setter);
    }

    /// <summary>Binds one typed writable model property to a UI property.</summary>
    public static IDisposable BindTwoWay<TTarget, TValue, TSource>(TTarget target,
        UiBindingProperty<TTarget, TValue> targetProperty, TSource source,
        UiWritableSourceProperty<TSource, TValue> sourceProperty)
        where TTarget : Gubb.Ui.UiElement where TSource : class, INotifyPropertyChanged
    {
        ArgumentNullException.ThrowIfNull(sourceProperty);
        return BindTwoWay(target, targetProperty, source, sourceProperty.Name,
            sourceProperty.Getter, sourceProperty.Setter);
    }

    /// <summary>Binds a typed readable model property to a UI element using the supplied target setter.</summary>
    public static IDisposable BindOneWay<TTarget, TValue, TSource>(TTarget target, TSource source,
        UiSourceProperty<TSource, TValue> sourceProperty, Action<TTarget, TValue> setValue)
        where TTarget : Gubb.Ui.UiElement where TSource : class, INotifyPropertyChanged
    {
        ArgumentNullException.ThrowIfNull(sourceProperty);
        return BindOneWay(target, source, sourceProperty.Name, sourceProperty.Getter, setValue);
    }
}
