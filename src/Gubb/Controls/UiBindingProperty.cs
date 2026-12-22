using System.Runtime.CompilerServices;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>Describes one typed, synchronously observable UI element property for explicit bindings.</summary>
/// <typeparam name="TTarget">The UI element type that owns the property.</typeparam>
/// <typeparam name="TValue">The property's value type.</typeparam>
/// <remarks>
/// The subscription must run synchronously for each effective change. A revision-aware property also supplies a revision that increases exactly once for every effective change, before the callback runs; this lets a binding distinguish nested edits while reconciling model and target values. Read, write, revision and subscribe delegates are called on the target's owner thread.
/// </remarks>
public sealed class UiBindingProperty<TTarget, TValue> where TTarget : UiElement
{
    private readonly Func<TTarget, TValue> _read;
    private readonly Action<TTarget, TValue> _write;
    private readonly Func<TTarget, long>? _getRevision;
    private readonly Func<TTarget, Action, Action> _subscribe;

    /// <summary>Creates a typed definition for one stable ordinal target property name.</summary>
    /// <remarks>The subscription must be synchronous and transactional. Return an action that removes its listener; the binding invokes it even if the target is disposed re-entrantly during subscription.</remarks>
    /// <param name="targetPropertyName">The stable, case-sensitive property name reserved on the target.</param>
    /// <param name="read">Reads the current value from the target.</param>
    /// <param name="write">Writes a value to the target.</param>
    /// <param name="getRevision">Gets the property's monotonically incremented effective-change revision.</param>
    /// <param name="subscribe">Subscribes to effective changes and returns the action that removes the listener.</param>
    /// <exception cref="ArgumentException"><paramref name="targetPropertyName"/> is null or empty.</exception>
    /// <exception cref="ArgumentNullException">A delegate is null.</exception>
    public UiBindingProperty(string targetPropertyName, Func<TTarget, TValue> read,
        Action<TTarget, TValue> write, Func<TTarget, long> getRevision,
        Func<TTarget, Action, Action> subscribe)
        : this(targetPropertyName, read, write, subscribe)
    {
        ArgumentNullException.ThrowIfNull(getRevision);
        _getRevision = getRevision;
    }

    /// <summary>Creates a typed definition for a property with a synchronous change event.</summary>
    /// <remarks>The event must fire once for each effective change. The subscription must be synchronous and transactional. Return an action that removes its listener. The binding invokes it even if the target is disposed during subscription.</remarks>
    /// <param name="targetPropertyName">The stable, case-sensitive property name reserved on the target.</param>
    /// <param name="read">Reads the current value from the target.</param>
    /// <param name="write">Writes a value to the target.</param>
    /// <param name="subscribe">Subscribes to effective changes and returns the action that removes the listener.</param>
    /// <exception cref="ArgumentException"><paramref name="targetPropertyName"/> is null or empty.</exception>
    /// <exception cref="ArgumentNullException">A delegate is null.</exception>
    public UiBindingProperty(string targetPropertyName, Func<TTarget, TValue> read,
        Action<TTarget, TValue> write, Func<TTarget, Action, Action> subscribe)
    {
        ArgumentException.ThrowIfNullOrEmpty(targetPropertyName);
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(write);
        ArgumentNullException.ThrowIfNull(subscribe);
        TargetPropertyName = targetPropertyName;
        _read = read;
        _write = write;
        _subscribe = subscribe;
    }

    /// <summary>Gets the stable ordinal name used to reserve this target property.</summary>
    public string TargetPropertyName { get; }
    internal TValue Read(TTarget target) => _read(target);
    internal void Write(TTarget target, TValue value) => _write(target, value);
    internal long? Revision(TTarget target) => _getRevision?.Invoke(target);
    internal Action Subscribe(TTarget target, Action changed) => _subscribe(target, changed);
}

internal static class BindingReservations
{
    private static readonly ConditionalWeakTable<UiElement, Dictionary<string, object>> Targets = new();

    internal static void Reserve(UiElement target, string propertyName, object binding)
    {
        Dictionary<string, object> byProperty = Targets.GetValue(target, static _ => new(StringComparer.Ordinal));
        if (!byProperty.TryAdd(propertyName, binding))
            throw new InvalidOperationException($"A {target.GetType().Name} can have only one active {propertyName} binding.");
    }

    internal static void Release(UiElement target, string propertyName, object binding)
    {
        if (Targets.TryGetValue(target, out Dictionary<string, object>? byProperty) &&
            byProperty.TryGetValue(propertyName, out object? current) && ReferenceEquals(current, binding))
            byProperty.Remove(propertyName);
    }
}
