using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>Adds explicitly selected values and local rectangular regions to one control inspection.</summary>
/// <remarks>Use this object only during <see cref="Control.DescribeInspection"/>. One request accepts up to 256 values and 256 regions. Names are case-sensitive and limited to 128 UTF-16 code units. A value and a region can share a name.</remarks>
public sealed class ControlInspection
{
    private readonly HashSet<string> _names = new(StringComparer.Ordinal);
    private readonly List<ControlInspectionValue> _values = [];
    private readonly HashSet<string> _regionNames = new(StringComparer.Ordinal);
    private readonly List<ControlInspectionRegion> _regions = [];
    private UiElement? _target;

    internal ControlInspection(UiElement target, LogicalBounds? contentBounds)
    {
        _target = target;
        ContentBounds = contentBounds;
    }

    /// <summary>Gets the current content rectangle in control-local logical coordinates.</summary>
    /// <remarks>The bounds start at (0, 0) and use the full content width and height before clipping. The value is <see langword="null"/> when no committed content placement is available.</remarks>
    public LogicalBounds? ContentBounds { get; }

    /// <summary>Declares a named area that UiPilot can target with <c>ClickRegionAsync</c>.</summary>
    /// <remarks>UiPilot reports the full local rectangle in logical pixels and its visible intersection with the content, ancestor clips and viewport. Input still requires a hit on this control at the chosen point.</remarks>
    /// <param name="name">The non-empty, case-sensitive key, up to 128 UTF-16 code units.</param>
    /// <param name="bounds">The full rectangle relative to <see cref="ContentBounds"/>, even when only part of the control is visible.</param>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The key is empty, too long or contains a null character.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The rectangle contains non-finite coordinates or negative extents.</exception>
    /// <exception cref="InvalidOperationException">The request has ended, the key is already in use or the region limit has been reached.</exception>
    public void AddRegion(string name, LogicalBounds bounds)
    {
        if (_target is null)
            throw new InvalidOperationException("This control inspection is no longer active.");
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (name.Length > ControlInspectionLimits.MaximumNameLength || name.IndexOf('\0') >= 0)
            throw new ArgumentException($"An inspection region key must be at most {ControlInspectionLimits.MaximumNameLength} characters and contain no null character.", nameof(name));
        if (!double.IsFinite(bounds.X) || !double.IsFinite(bounds.Y) || !double.IsFinite(bounds.Width) ||
            !double.IsFinite(bounds.Height) || bounds.Width < 0 || bounds.Height < 0 ||
            !double.IsFinite(bounds.Right) || !double.IsFinite(bounds.Bottom))
            throw new ArgumentOutOfRangeException(nameof(bounds), "Inspection region bounds must be finite and have non-negative extents.");
        if (_regionNames.Contains(name))
            throw new ControlInspectionDeclarationException($"The control declared duplicate inspection region '{name}'.",
                duplicateRegionName: true);
        if (_regions.Count >= ControlInspectionLimits.MaximumRegions)
            throw new ControlInspectionDeclarationException(
                $"A control cannot declare more than {ControlInspectionLimits.MaximumRegions} inspection regions.");

        _regionNames.Add(name);
        _regions.Add(new ControlInspectionRegion(name, bounds));
    }

    /// <summary>Adds an integer value under a stable, case-sensitive inspection name.</summary>
    /// <param name="name">The non-empty name, up to 128 UTF-16 code units, shown to inspection clients.</param>
    /// <param name="value">The current integer value.</param>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The name is empty, too long or contains a null character.</exception>
    /// <exception cref="InvalidOperationException">The request has ended, the value name is already in use or the value limit has been reached.</exception>
    public void Add(string name, int value) => AddValue(name, "integer", value, null, "ok");

    /// <summary>Adds a Boolean value under a stable, case-sensitive inspection name.</summary>
    /// <param name="name">The non-empty name, up to 128 UTF-16 code units, shown to inspection clients.</param>
    /// <param name="value">The current Boolean value.</param>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The name is empty, too long or contains a null character.</exception>
    /// <exception cref="InvalidOperationException">The request has ended, the value name is already in use or the value limit has been reached.</exception>
    public void Add(string name, bool value) => AddValue(name, "boolean", null, value, "ok");

    /// <summary>Reads an integer through its existing binding descriptor for this selected control.</summary>
    /// <typeparam name="TTarget">The element type accepted by the descriptor.</typeparam>
    /// <param name="property">The descriptor to read once. A control of another type reports the value as unavailable.</param>
    /// <param name="name">The inspection name. If omitted, the descriptor supplies its <see cref="UiBindingProperty{TTarget, TValue}.TargetPropertyName"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="property"/> is null.</exception>
    /// <exception cref="ArgumentException">The effective name is empty, too long or contains a null character.</exception>
    /// <exception cref="InvalidOperationException">The request has ended, the value name is already in use or the value limit has been reached.</exception>
    public void Add<TTarget>(UiBindingProperty<TTarget, int> property, string? name = null)
        where TTarget : UiElement
    {
        ArgumentNullException.ThrowIfNull(property);
        string effectiveName = name ?? property.TargetPropertyName;
        ReserveName(effectiveName);
        if (_target is TTarget target)
            _values.Add(new ControlInspectionValue(effectiveName, "integer", "ok", property.Read(target), null));
        else
            _values.Add(new ControlInspectionValue(effectiveName, "integer", "unavailable", null, null));
    }

    /// <summary>Reads a Boolean through its existing binding descriptor for this selected control.</summary>
    /// <typeparam name="TTarget">The element type accepted by the descriptor.</typeparam>
    /// <param name="property">The descriptor to read once. A control of another type reports the value as unavailable.</param>
    /// <param name="name">The inspection name. If omitted, the descriptor supplies its <see cref="UiBindingProperty{TTarget, TValue}.TargetPropertyName"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="property"/> is null.</exception>
    /// <exception cref="ArgumentException">The effective name is empty, too long or contains a null character.</exception>
    /// <exception cref="InvalidOperationException">The request has ended, the value name is already in use or the value limit has been reached.</exception>
    public void Add<TTarget>(UiBindingProperty<TTarget, bool> property, string? name = null)
        where TTarget : UiElement
    {
        ArgumentNullException.ThrowIfNull(property);
        string effectiveName = name ?? property.TargetPropertyName;
        ReserveName(effectiveName);
        if (_target is TTarget target)
            _values.Add(new ControlInspectionValue(effectiveName, "boolean", "ok", null, property.Read(target)));
        else
            _values.Add(new ControlInspectionValue(effectiveName, "boolean", "unavailable", null, null));
    }

    private void AddValue(string name, string kind, int? integerValue, bool? booleanValue, string status)
    {
        ReserveName(name);
        _values.Add(new ControlInspectionValue(name, kind, status, integerValue, booleanValue));
    }

    private void ReserveName(string name)
    {
        if (_target is null)
            throw new InvalidOperationException("This control inspection is no longer active.");
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (name.Length > ControlInspectionLimits.MaximumNameLength || name.IndexOf('\0') >= 0)
            throw new ArgumentException($"An inspection name must be at most {ControlInspectionLimits.MaximumNameLength} characters and contain no null character.", nameof(name));
        if (_names.Count >= ControlInspectionLimits.MaximumValues)
            throw new ControlInspectionDeclarationException($"A control cannot declare more than {ControlInspectionLimits.MaximumValues} inspection values.");
        if (!_names.Add(name))
            throw new ControlInspectionDeclarationException($"The control declared duplicate inspection name '{name}'.");
    }

    internal ControlInspectionSnapshot Complete() => new(
        Array.AsReadOnly(_values.ToArray()), Array.AsReadOnly(_regions.ToArray()));

    internal void Close()
    {
        _target = null;
        _values.Clear();
        _names.Clear();
        _regions.Clear();
        _regionNames.Clear();
    }
}

internal sealed record ControlInspectionValue(string Name, string Kind, string Status,
    int? IntegerValue, bool? BooleanValue);

internal sealed record ControlInspectionRegion(string Name, LogicalBounds Bounds);

internal sealed record ControlInspectionSnapshot(IReadOnlyList<ControlInspectionValue> Values,
    IReadOnlyList<ControlInspectionRegion> Regions);

internal sealed class ControlInspectionDeclarationException(string message, bool duplicateRegionName = false)
    : InvalidOperationException(message)
{
    internal bool DuplicateRegionName { get; } = duplicateRegionName;
}
