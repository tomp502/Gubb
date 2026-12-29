using System.Collections.ObjectModel;
using Gubb.Assets;
using Gubb.Hosting;
using Gubb.Drawing;
using Gubb.Layout;

namespace Gubb.Styling;

/// <summary>Controls whether supported theme-drawn control artwork is used.</summary>
public enum ControlAppearance
{
    /// <summary>Use the control's framework or theme appearance.</summary>
    Auto,
    /// <summary>Omit the supported themed face so authored drawing can supply it.</summary>
    None
}
/// <summary>Whether an element participates in layout but is painted.</summary>
public enum VisibilityMode
{
    /// <summary>Lay out and paint the element.</summary>
    Visible,
    /// <summary>Keep the element's layout space but do not paint it.</summary>
    Hidden
}
/// <summary>How text that exceeds its available inline space is painted.</summary>
public enum TextOverflowMode
{
    /// <summary>Clip text at the available edge.</summary>
    Clip,
    /// <summary>Replace the clipped end with an ellipsis where supported.</summary>
    Ellipsis
}

/// <summary>Controls how a raster image is sized inside its content box.</summary>
public enum ImageFit
{
    /// <summary>Show the whole image at a uniform scale.</summary>
    Contain,
    /// <summary>Fill the content box at a uniform scale, cropping the centred excess.</summary>
    Cover,
    /// <summary>Stretch the image independently to the content width and height.</summary>
    Fill
}
/// <summary>A CSS property supported by the current transition sampler.</summary>
public enum TransitionProperty
{
    /// <summary>Transition the border-radius value.</summary>
    BorderRadius,
    /// <summary>Transition the background-colour value.</summary>
    BackgroundColor,
    /// <summary>Transition the border-colour value.</summary>
    BorderColor,
    /// <summary>Transition the box-shadow value.</summary>
    BoxShadow,
    /// <summary>Transition the opacity value.</summary>
    Opacity,
    /// <summary>Transition the transform value.</summary>
    Transform
}
/// <summary>A timing curve supported by CSS transitions.</summary>
public enum TransitionEasing
{
    /// <summary>Interpolate at a constant rate.</summary>
    Linear,
    /// <summary>Use the framework's ease timing curve.</summary>
    Ease,
    /// <summary>Use the framework's ease-out timing curve.</summary>
    EaseOut
}

internal static class TransitionCssNames
{
    private static readonly (string Name, TransitionProperty Property)[] Properties =
    [
        ("border-radius", TransitionProperty.BorderRadius),
        ("background-color", TransitionProperty.BackgroundColor),
        ("border-color", TransitionProperty.BorderColor),
        ("box-shadow", TransitionProperty.BoxShadow),
        ("opacity", TransitionProperty.Opacity),
        ("transform", TransitionProperty.Transform)
    ];

    private static readonly (string Name, TransitionEasing Easing)[] Easings =
    [
        ("linear", TransitionEasing.Linear),
        ("ease", TransitionEasing.Ease),
        ("ease-out", TransitionEasing.EaseOut)
    ];

    internal static bool TryParseProperty(string name, out TransitionProperty property)
    {
        foreach ((string candidateName, TransitionProperty candidateProperty) in Properties)
        {
            if (!name.Equals(candidateName, StringComparison.OrdinalIgnoreCase)) continue;
            property = candidateProperty;
            return true;
        }

        property = default;
        return false;
    }

    internal static string PropertyName(TransitionProperty property)
    {
        foreach ((string name, TransitionProperty candidateProperty) in Properties)
            if (candidateProperty == property) return name;
        throw new ArgumentOutOfRangeException(nameof(property));
    }

    internal static bool TryParseEasing(string name, out TransitionEasing easing)
    {
        foreach ((string candidateName, TransitionEasing candidateEasing) in Easings)
        {
            if (!name.Equals(candidateName, StringComparison.OrdinalIgnoreCase)) continue;
            easing = candidateEasing;
            return true;
        }

        easing = default;
        return false;
    }

    internal static string EasingName(TransitionEasing easing)
    {
        foreach ((string name, TransitionEasing candidateEasing) in Easings)
            if (candidateEasing == easing) return name;
        throw new ArgumentOutOfRangeException(nameof(easing));
    }
}
/// <summary>Timing metadata for one CSS transition property.</summary>
public readonly record struct TransitionEntry
{
    /// <summary>Gets the transitioned CSS property.</summary>
    public TransitionProperty Property { get; }
    /// <summary>Gets the non-negative transition duration in seconds.</summary>
    public double DurationSeconds { get; }
    /// <summary>Gets the transition timing curve.</summary>
    public TransitionEasing Easing { get; }

    /// <summary>Creates one transition entry.</summary>
    /// <param name="property">The CSS property to transition.</param>
    /// <param name="durationSeconds">A finite, non-negative duration in seconds.</param>
    /// <param name="easing">The timing curve.</param>
    /// <exception cref="ArgumentOutOfRangeException">A duration or enum value is invalid.</exception>
    public TransitionEntry(TransitionProperty property, double durationSeconds, TransitionEasing easing)
    {
        if (!double.IsFinite(durationSeconds) || durationSeconds < 0) throw new ArgumentOutOfRangeException(nameof(durationSeconds));
        if (!Enum.IsDefined(property)) throw new ArgumentOutOfRangeException(nameof(property));
        if (!Enum.IsDefined(easing)) throw new ArgumentOutOfRangeException(nameof(easing));
        Property = property;
        DurationSeconds = durationSeconds;
        Easing = easing;
    }
}
/// <summary>Appearance hint carried by a style sheet for theme selection.</summary>
public enum ThemeAppearance
{
    /// <summary>The sheet does not specify an appearance.</summary>
    Unspecified,
    /// <summary>The sheet describes a light appearance.</summary>
    Light,
    /// <summary>The sheet describes a dark appearance.</summary>
    Dark
}

/// <summary>An immutable list of supported CSS transitions.</summary>
public sealed class TransitionList : IReadOnlyList<TransitionEntry>, IEquatable<TransitionList>
{
    private readonly TransitionEntry[] _entries;
    /// <summary>Gets the initial declaration, which has no entries.</summary>
    public static TransitionList Default { get; } = new TransitionList([]);
    /// <summary>Gets a declaration that disables transitions.</summary>
    public static TransitionList None => Default;
    /// <summary>Copies the supplied transition entries into an immutable CSS transition list.</summary>
    public TransitionList(params TransitionEntry[] entries) => _entries = (TransitionEntry[])(entries ?? throw new ArgumentNullException(nameof(entries))).Clone();
    /// <summary>Gets the number of entries.</summary>
    public int Count => _entries.Length;
    /// <summary>Gets an entry by its position in the authored list.</summary>
    public TransitionEntry this[int index] => _entries[index];
    /// <summary>Enumerates the entries in authored order.</summary>
    public IEnumerator<TransitionEntry> GetEnumerator() => ((IEnumerable<TransitionEntry>)_entries).GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => _entries.GetEnumerator();
    internal TransitionEntry? For(TransitionProperty property)
    {
        for (int index = _entries.Length - 1; index >= 0; index--)
            if (_entries[index].Property == property) return _entries[index];
        return null;
    }
    internal static TransitionList ParseCss(string value) => CssSelectedValueParser.ParseTransitionList(value);
    internal string ToCssString() => _entries.Length == 0 ? "none" : string.Join(", ", _entries.Select(entry =>
        $"{TransitionCssNames.PropertyName(entry.Property)} {entry.DurationSeconds.ToString("R", System.Globalization.CultureInfo.InvariantCulture)}s {TransitionCssNames.EasingName(entry.Easing)}"));
    /// <summary>Compares transition entries in order.</summary>
    public bool Equals(TransitionList? other) => other is not null && _entries.SequenceEqual(other._entries);
    /// <summary>Compares this list with another object.</summary>
    public override bool Equals(object? obj) => obj is TransitionList other && Equals(other);
    /// <summary>Combines the entries into a hash code.</summary>
    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (TransitionEntry entry in _entries) hash.Add(entry);
        return hash.ToHashCode();
    }
}

internal sealed record BackgroundColorKeyframeAnimation(string Name, double DurationSeconds,
    TransitionEasing Easing, RgbaColor From, RgbaColor To)
{
    internal string ToCanonicalString() => string.Join("|", [Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(Name)),
        DurationSeconds.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
        Easing switch { TransitionEasing.Ease => "ease", TransitionEasing.EaseOut => "ease-out", _ => "linear" },
        Colour(From), Colour(To)]);

    internal static BackgroundColorKeyframeAnimation ParseCanonical(string value)
    {
        string[] parts = value.Split('|');
        if (parts.Length != 5 || parts[0].Length is < 4 or > 684 ||
            !double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double duration) ||
            !double.IsFinite(duration) || duration <= 0)
            throw new FormatException("The compiled background animation is invalid.");
        string name;
        try { name = new System.Text.UTF8Encoding(false, true).GetString(Convert.FromBase64String(parts[0])); }
        catch (Exception error) when (error is FormatException or System.Text.DecoderFallbackException)
        { throw new FormatException("The compiled background animation name is invalid.", error); }
        if (name.Length is < 1 or > 128 || name.Equals("none", StringComparison.OrdinalIgnoreCase) ||
            name.Any(character => char.IsWhiteSpace(character) || char.IsControl(character) || character == '|'))
            throw new FormatException("The compiled background animation name is invalid.");
        TransitionEasing easing = parts[2] switch
        {
            "linear" => TransitionEasing.Linear, "ease" => TransitionEasing.Ease, "ease-out" => TransitionEasing.EaseOut,
            _ => throw new FormatException("The compiled background animation easing is invalid.")
        };
        RgbaColor from = ParseColour(parts[3]), to = ParseColour(parts[4]);
        var result = new BackgroundColorKeyframeAnimation(name, duration, easing, from, to);
        if (!string.Equals(value, result.ToCanonicalString(), StringComparison.Ordinal))
            throw new FormatException("The compiled background animation is not canonical.");
        return result;

        static RgbaColor ParseColour(string text) => text.Length == 8 &&
            byte.TryParse(text.AsSpan(0, 2), System.Globalization.NumberStyles.AllowHexSpecifier, System.Globalization.CultureInfo.InvariantCulture, out byte red) &&
            byte.TryParse(text.AsSpan(2, 2), System.Globalization.NumberStyles.AllowHexSpecifier, System.Globalization.CultureInfo.InvariantCulture, out byte green) &&
            byte.TryParse(text.AsSpan(4, 2), System.Globalization.NumberStyles.AllowHexSpecifier, System.Globalization.CultureInfo.InvariantCulture, out byte blue) &&
            byte.TryParse(text.AsSpan(6, 2), System.Globalization.NumberStyles.AllowHexSpecifier, System.Globalization.CultureInfo.InvariantCulture, out byte alpha)
                ? new RgbaColor(red, green, blue, alpha)
                : throw new FormatException("The compiled background animation colour is invalid.");
    }

    private static string Colour(RgbaColor colour) =>
        $"{colour.R:x2}{colour.G:x2}{colour.B:x2}{colour.A:x2}";
}

internal readonly record struct OutlineStyle(double Width, RgbaColor? Colour)
{
    public override string ToString() =>
        $"{Width.ToString("R", System.Globalization.CultureInfo.InvariantCulture)}px solid {(Colour is { } colour ? $"#{colour.R:x2}{colour.G:x2}{colour.B:x2}{colour.A:x2}" : "currentColor")}";
}

/// <summary>What a change to a style property requires the framework to refresh.</summary>
public enum StyleEffect
{
    /// <summary>No layout or paint invalidation.</summary>
    None,
    /// <summary>Refresh the affected drawing.</summary>
    Paint,
    /// <summary>Recalculate layout and redraw.</summary>
    Layout
}
/// <summary>How a style declaration obtains its value.</summary>
public enum StyleKeyword
{
    /// <summary>Use the value carried by the declaration.</summary>
    Value,
    /// <summary>Use the property's initial value.</summary>
    Initial,
    /// <summary>Use the parent's effective value, whether or not inheritance is the default.</summary>
    Inherit,
    /// <summary>Use inheritance for inherited properties, otherwise the initial value.</summary>
    Unset
}

/// <summary>A typed value or CSS-wide keyword used by a style declaration.</summary>
/// <typeparam name="T">The value type registered for the style property.</typeparam>
/// <param name="Keyword">Whether the declaration carries a value or uses a CSS-wide keyword.</param>
/// <param name="Value">The value used when <paramref name="Keyword"/> is <see cref="StyleKeyword.Value"/>.</param>
public readonly record struct StyleValue<T>(StyleKeyword Keyword, T Value)
{
    /// <summary>Creates a declaration with an explicit property value.</summary>
    /// <param name="value">The value to apply.</param>
    public static StyleValue<T> From(T value) => new(StyleKeyword.Value, value);
    /// <summary>Creates a declaration that resets the property to its registered initial value.</summary>
    public static StyleValue<T> Initial => new(StyleKeyword.Initial, default!);
    /// <summary>Creates a declaration that takes the parent element's effective value.</summary>
    public static StyleValue<T> Inherit => new(StyleKeyword.Inherit, default!);
    /// <summary>Creates a declaration that uses the property's normal inheritance rule.</summary>
    public static StyleValue<T> Unset => new(StyleKeyword.Unset, default!);
}

/// <summary>Untyped metadata and validation operations for a registered style property.</summary>
public interface IStyleProperty
{
    /// <summary>Gets the property's boxed initial value.</summary>
    object? InitialBoxed { get; }
    /// <summary>Gets whether the property normally inherits from its parent.</summary>
    bool Inherited { get; }
    /// <summary>Gets the invalidation effect of applying the property.</summary>
    StyleEffect Effect { get; }
    /// <summary>Checks a boxed value against this property's validation rule.</summary>
    bool IsValidBoxed(object? value);
    /// <summary>Creates an effective style value with its source metadata.</summary>
    IEffectiveStyle MakeEffective(object? value, StyleSource source);
}

/// <summary>A resolved property value paired with the declaration source that supplied it.</summary>
public interface IEffectiveStyle
{
    /// <summary>Gets the resolved value without its generic type.</summary>
    object? ValueUntyped { get; }
    /// <summary>Gets the cascade source of the value.</summary>
    StyleSource Source { get; }
}

/// <summary>Registers a typed style key, initial value, inheritance rule and validation rule.</summary>
/// <typeparam name="T">The property's value type.</typeparam>
public sealed class StyleProperty<T> : IStyleProperty
{
    /// <summary>Gets the CSS or framework style key.</summary>
    public string Name { get; }
    private readonly Lazy<T>? _initialValue;
    private readonly T _fixedInitialValue;
    /// <summary>Gets the initial value, creating it once when it is supplied by a factory.</summary>
    public T InitialValue => _initialValue is null ? _fixedInitialValue : _initialValue.Value;
    /// <summary>Gets whether an unspecified value inherits from its parent.</summary>
    public bool Inherited { get; }
    /// <summary>Gets the layout or paint invalidation caused by a changed value.</summary>
    public StyleEffect Effect { get; }
    /// <summary>Gets the predicate used to validate values before they enter the style cascade.</summary>
    public Func<T, bool> IsValid { get; }
    object? IStyleProperty.InitialBoxed => InitialValue;
    bool IStyleProperty.Inherited => Inherited;
    StyleEffect IStyleProperty.Effect => Effect;
    bool IStyleProperty.IsValidBoxed(object? value) => value is null
        ? default(T) is null && IsValid(default!)
        : value is T typed && IsValid(typed);
    IEffectiveStyle IStyleProperty.MakeEffective(object? value, StyleSource source) => new EffectiveStyle<T>((T)value!, source);

    /// <summary>Creates a property with a fixed initial value.</summary>
    /// <param name="name">The non-blank property key.</param>
    /// <param name="initialValue">The value used for <see cref="StyleKeyword.Initial"/>.</param>
    /// <param name="inherited">Whether unspecified values inherit by default.</param>
    /// <param name="effect">The refresh required after applying a value.</param>
    /// <param name="isValid">An optional value predicate; omitted values are accepted.</param>
    /// <exception cref="ArgumentException"><paramref name="name"/> is null, empty or whitespace.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The initial value fails the validation predicate.</exception>
    public StyleProperty(string name, T initialValue, bool inherited, StyleEffect effect, Func<T, bool>? isValid = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
        _fixedInitialValue = initialValue;
        Inherited = inherited;
        Effect = effect;
        IsValid = isValid ?? (_ => true);
        if (!IsValid(initialValue)) throw new ArgumentOutOfRangeException(nameof(initialValue), $"Invalid initial value for {name}.");
    }

    private StyleProperty(string name, Func<T> initialValueFactory, bool inherited, StyleEffect effect, Func<T, bool>? isValid)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(initialValueFactory);
        Name = name;
        _fixedInitialValue = default!;
        _initialValue = new Lazy<T>(initialValueFactory, LazyThreadSafetyMode.ExecutionAndPublication);
        Inherited = inherited;
        Effect = effect;
        IsValid = isValid ?? (_ => true);
    }

    internal static StyleProperty<T> WithInitialValueFactory(string name, Func<T> initialValueFactory, bool inherited, StyleEffect effect, Func<T, bool>? isValid = null) =>
        new(name, initialValueFactory, inherited, effect, isValid);
}

/// <summary>Standard CSS properties shared by controls and layout.</summary>
public static class StyleProperties
{
    /// <summary>Sets the inherited foreground colour used by text, marks and other control details; the registered initial value is opaque black.</summary>
    public static StyleProperty<RgbaColor> Color { get; } = new("color", new RgbaColor(0, 0, 0, byte.MaxValue), true, StyleEffect.Paint);
    /// <summary>Sets the element's paint opacity; values range from zero to one and do not inherit.</summary>
    public static StyleProperty<double> Opacity { get; } = new("opacity", 1d, false, StyleEffect.Paint,
        value => double.IsFinite(value) && value is >= 0 and <= 1);
    /// <summary>Sets the element's ordered, axis-aligned transform; transforms do not inherit.</summary>
    public static StyleProperty<TransformList> Transform { get; } = new("transform", TransformList.None, false, StyleEffect.Layout,
        value => value is not null);

    internal static StyleProperty<ClipShape> ClipPath { get; } = new("clip-path", ClipShape.None, false, StyleEffect.Layout,
        value => value is not null);

    /// <summary>Sets the element's Gaussian blur standard deviation in logical pixels; null disables the filter and does not inherit.</summary>
    public static StyleProperty<double?> FilterBlur { get; } = new("filter", null, false, StyleEffect.Layout,
        value => value is null || double.IsFinite(value.Value) && value.Value >= 0);
    /// <summary>Sets the in-window backdrop's Gaussian blur standard deviation in logical pixels; null disables it and does not inherit.</summary>
    public static StyleProperty<double?> BackdropFilterBlur { get; } = new("backdrop-filter", null, false, StyleEffect.Layout,
        value => value is null || double.IsFinite(value.Value) && value.Value >= 0);
    /// <summary>Sets the framework-selected slider track colour override.</summary>
    public static StyleProperty<RgbColor> SliderTrackColor { get; } = StyleProperty<RgbColor>.WithInitialValueFactory("-gubb-slider-track-color", () => FrameworkStyleDefaults.SliderTrackColorValue, false, StyleEffect.Paint);
    /// <summary>Sets the framework-selected colour for slider focus outlines and related focus marks.</summary>
    public static StyleProperty<RgbColor> SliderFocusOutlineColor { get; } = StyleProperty<RgbColor>.WithInitialValueFactory("-gubb-slider-focus-outline-color", () => FrameworkStyleDefaults.SliderFocusOutlineColorValue, false, StyleEffect.Paint);
    internal static StyleProperty<RgbColor> SplitterGripInk { get; } = new("-gubb-splitter-grip-ink", new RgbColor(0, 0, 0), false, StyleEffect.Paint);
    internal static StyleProperty<bool> SplitterGripVisible { get; } = new("-gubb-splitter-grip-visible", true, false, StyleEffect.Paint);
    internal static StyleProperty<double> SplitterGripMarkLength { get; } = new("-gubb-splitter-grip-mark-length", 1d, false, StyleEffect.Paint,
        value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<double> SplitterGripMarkThickness { get; } = new("-gubb-splitter-grip-mark-thickness", 2d, false, StyleEffect.Paint,
        value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<double> SplitterGripMarkGap { get; } = new("-gubb-splitter-grip-mark-gap", 1d, false, StyleEffect.Paint,
        value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<RgbColor> BarChartAxisInk { get; } = new("-gubb-bar-chart-axis-ink", new RgbColor(112, 112, 112), false, StyleEffect.Paint);
    internal static StyleProperty<RgbColor?> BarChartLabelInk { get; } = new("-gubb-bar-chart-label-ink", null, false, StyleEffect.Paint);
    internal static StyleProperty<RgbColor?> BarChartSeriesInk { get; } = new("-gubb-bar-chart-series-ink", null, false, StyleEffect.Paint);
    internal static StyleProperty<double> BarChartAxisThickness { get; } = new("-gubb-bar-chart-axis-thickness-px", 1d, false, StyleEffect.Paint,
        value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<double> BarChartValueBand { get; } = new("-gubb-bar-chart-value-band-px", 18d, false, StyleEffect.Paint,
        value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<double> BarChartLabelBand { get; } = new("-gubb-bar-chart-label-band-px", 20d, false, StyleEffect.Paint,
        value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<double> BarChartBandGap { get; } = new("-gubb-bar-chart-band-gap-px", 4d, false, StyleEffect.Paint,
        value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<double> BarChartBarInset { get; } = new("-gubb-bar-chart-bar-inset-px", 3d, false, StyleEffect.Paint,
        value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<bool> CompiledRangeFace { get; } = new("-gubb-compiled-range-face", false, false, StyleEffect.Paint);
    internal static StyleProperty<CssGradient?> RangeThumbImage { get; } = new("-gubb-range-thumb-image", null, false, StyleEffect.Paint);
    internal static StyleProperty<CssGradient?> ProgressFillImage { get; } = new("-gubb-progress-fill-image", null, false, StyleEffect.Paint);
    internal static StyleProperty<BoxShadowList?> ProgressFillShadow { get; } = new("-gubb-progress-fill-shadow", null, false, StyleEffect.Paint);
    internal static StyleProperty<BoxShadowList?> ProgressOverlayShadow { get; } = new("-gubb-progress-overlay-shadow", null, false, StyleEffect.Paint);
    internal static StyleProperty<RgbColor> SliderTrackTopEdgeColor { get; } = new("-gubb-slider-track-top-edge-color", RgbColor.White, false, StyleEffect.Paint);
    internal static StyleProperty<RgbColor> SliderTrackBottomEdgeColor { get; } = new("-gubb-slider-track-bottom-edge-color", RgbColor.White, false, StyleEffect.Paint);
    internal static StyleProperty<RgbColor?> ChoiceFaceColor { get; } = new("-gubb-choice-face-color", null, false, StyleEffect.Paint);
    internal static StyleProperty<RgbColor?> ChoiceEdgeColor { get; } = new("-gubb-choice-edge-color", null, false, StyleEffect.Paint);
    internal static StyleProperty<RgbColor?> ChoiceFarEdgeColor { get; } = new("-gubb-choice-far-edge-color", null, false, StyleEffect.Paint);
    internal static StyleProperty<RgbColor?> ChoiceMarkColor { get; } = new("-gubb-choice-mark-color", null, false, StyleEffect.Paint);
    internal static StyleProperty<IconImage?> ChoiceMarkImage { get; } = new("-gubb-choice-mark-image", null, false, StyleEffect.Paint);
    internal static StyleProperty<IconImage?> ListBoxFileImage { get; } = new("-gubb-listbox-file-image", null, false, StyleEffect.Paint);
    internal static StyleProperty<IconImage?> ListBoxFolderImage { get; } = new("-gubb-listbox-folder-image", null, false, StyleEffect.Paint);
    internal static StyleProperty<double> ListBoxRowIconLeading { get; } = new("-gubb-listbox-row-icon-leading", 0d, false, StyleEffect.Layout,
        value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<double> ListBoxRowIconSize { get; } = new("-gubb-listbox-row-icon-size", 0d, false, StyleEffect.Layout,
        value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<double> ListBoxRowTextOffset { get; } = new("-gubb-listbox-row-text-offset", 0d, false, StyleEffect.Layout,
        value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<RgbColor?> ControlFocusMarkColor { get; } = new("-gubb-control-focus-mark-color", null, false, StyleEffect.Paint);
    internal static StyleProperty<double> ChoiceMarkerSize { get; } = new("-gubb-choice-marker-size", 20d, false, StyleEffect.Layout, value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<double> ChoiceMarkerInset { get; } = new("-gubb-choice-marker-inset", 2d, false, StyleEffect.Paint, value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<double> ChoiceMarkerEdge { get; } = new("-gubb-choice-marker-edge", 1d, false, StyleEffect.Paint, value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<double> CheckBoxMarkExtent { get; } = new("-gubb-checkbox-mark-extent", 12d, false, StyleEffect.Paint, value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<double> CheckBoxMarkerRadius { get; } = new("-gubb-checkbox-marker-radius", 0d, false, StyleEffect.Paint, value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<double> CheckBoxFocusEdge { get; } = new("-gubb-checkbox-focus-edge", 1d, false, StyleEffect.Paint, value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<RgbColor> CheckBoxFocusFallbackColor { get; } = new("-gubb-checkbox-focus-fallback-color", new RgbColor(208, 208, 208), false, StyleEffect.Paint);
    internal static StyleProperty<double> RadioButtonMarkExtent { get; } = new("-gubb-radiobutton-mark-extent", 10d, false, StyleEffect.Paint, value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<double> RadioButtonFocusInset { get; } = new("-gubb-radiobutton-focus-inset", 0.5d, false, StyleEffect.Paint, value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<double> RadioButtonFocusEdge { get; } = new("-gubb-radiobutton-focus-edge", 1d, false, StyleEffect.Paint, value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<RgbColor> RadioButtonFocusFallbackColor { get; } = new("-gubb-radiobutton-focus-fallback-color", new RgbColor(80, 160, 220), false, StyleEffect.Paint);
    internal static StyleProperty<double> TogglePressedStripThickness { get; } = new("-gubb-toggle-pressed-strip-thickness", 0d, false, StyleEffect.Paint, value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<double> ToggleFocusInset { get; } = new("-gubb-toggle-focus-inset", 0d, false, StyleEffect.Paint, value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<double> ToggleFocusEdge { get; } = new("-gubb-toggle-focus-edge", 0d, false, StyleEffect.Paint, value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<double> LinkFocusInset { get; } = new("-gubb-link-focus-inset", 1d, false, StyleEffect.Paint, value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<double> LinkFocusEdge { get; } = new("-gubb-link-focus-edge", 1d, false, StyleEffect.Paint, value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<double> DropDownArrowWidth { get; } = new("-gubb-dropdown-arrow-width", 28d, false, StyleEffect.Layout, value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<double> DropDownTextLeadingInset { get; } = new("-gubb-dropdown-text-leading-inset", 6d, false, StyleEffect.Layout, value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<double> DropDownTextTrailingReserve { get; } = new("-gubb-dropdown-text-trailing-reserve", 2d, false, StyleEffect.Layout, value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<double> SliderThumbSize { get; } = new("-gubb-slider-thumb-size", 16d, false, StyleEffect.Layout, value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<double> SliderTrackThickness { get; } = new("-gubb-slider-track-thickness", 4d, false, StyleEffect.Layout, value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<double> SliderFocusEdge { get; } = new("-gubb-slider-focus-edge", 1d, false, StyleEffect.Paint, value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<RgbColor> ToggleCheckedDarkMarkInk { get; } = new("-gubb-toggle-checked-dark-mark-ink", new RgbColor(28, 28, 28), false, StyleEffect.Paint);
    internal static StyleProperty<RgbColor> ToggleCheckedLightMarkInk { get; } = new("-gubb-toggle-checked-light-mark-ink", new RgbColor(238, 238, 238), false, StyleEffect.Paint);
    internal static StyleProperty<double> ToggleCheckedMarkHeight { get; } = new("-gubb-toggle-checked-mark-height", 0d, false, StyleEffect.Paint,
        value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<double> TogglePressedMarkFactor { get; } = new("-gubb-toggle-pressed-mark-factor", 0.2, false, StyleEffect.Paint,
        value => double.IsFinite(value) && value is >= 0 and <= 1);
    internal static StyleProperty<double> LinkLabelIdleUnderlineThickness { get; } = new("-gubb-link-label-idle-underline-thickness", 1d, false, StyleEffect.Paint,
        value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<double> LinkLabelPressedUnderlineThickness { get; } = new("-gubb-link-label-pressed-underline-thickness", 2d, false, StyleEffect.Paint,
        value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<double> IconSlotWidth { get; } = new("-gubb-icon-slot-width", 20d, false, StyleEffect.Layout,
        value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<double> IconSlotHeight { get; } = new("-gubb-icon-slot-height", 16d, false, StyleEffect.Layout,
        value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<LayoutLength> DataGridRowHeight { get; } = StyleProperty<LayoutLength>.WithInitialValueFactory(
        "-gubb-data-grid-row-height", () => FrameworkStyleDefaults.DataGridRowHeight.Value.Value, false, StyleEffect.Layout, IsPositivePixelLength);
    internal static StyleProperty<LayoutLength> DataGridHeaderHeight { get; } = StyleProperty<LayoutLength>.WithInitialValueFactory(
        "-gubb-data-grid-header-height", () => FrameworkStyleDefaults.DataGridHeaderHeight.Value.Value, false, StyleEffect.Layout, IsPositivePixelLength);
    internal static StyleProperty<LayoutLength> DataGridScrollBarThickness { get; } = StyleProperty<LayoutLength>.WithInitialValueFactory(
        "-gubb-data-grid-scrollbar-thickness", () => FrameworkStyleDefaults.DataGridScrollBarThickness.Value.Value, false, StyleEffect.Layout, IsPositivePixelLength);
    internal static StyleProperty<LayoutLength> DataGridBaselineRowsViewportHeight { get; } = StyleProperty<LayoutLength>.WithInitialValueFactory(
        "-gubb-data-grid-baseline-rows-viewport-height", () => FrameworkStyleDefaults.DataGridBaselineRowsViewportHeight.Value.Value, false, StyleEffect.Layout, IsPositivePixelLength);
    internal static StyleProperty<LayoutLength> DataGridValidationBandHeight { get; } = StyleProperty<LayoutLength>.WithInitialValueFactory(
        "-gubb-data-grid-validation-band-height", () => FrameworkStyleDefaults.DataGridValidationBandHeight.Value.Value, false, StyleEffect.Layout, IsPositivePixelLength);
    internal static StyleProperty<RgbColor?> ProgressFillColor { get; } = new("-gubb-progress-fill-color", null, false, StyleEffect.Paint);
    internal static StyleProperty<RgbColor?> MenuCheckColor { get; } = new("-gubb-menu-check-color", null, false, StyleEffect.Paint);
    internal static StyleProperty<bool> TextEditorScrollBarFace { get; } = new("-gubb-text-editor-scrollbar-face", false, false, StyleEffect.Paint);
    internal static StyleProperty<CssGradient?> TextEditorScrollBarThumbImage { get; } = new("-gubb-text-editor-scrollbar-thumb-image", null, false, StyleEffect.Paint);
    internal static StyleProperty<double?> ScrollBarThumbWidth { get; } = new("-gubb-scrollbar-thumb-width", null, false, StyleEffect.Paint,
        value => value is null || double.IsFinite(value.Value) && value.Value >= 0);
    internal static StyleProperty<double> ScrollBarMinimumThumbLength { get; } = new("-gubb-scrollbar-min-thumb-length-px", 0d, false, StyleEffect.Layout,
        value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<double> TextEditorScrollBarGutterWidth { get; } = new("-gubb-text-editor-scrollbar-gutter-width-px", 0d, false, StyleEffect.Layout,
        value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<double> TextEditorScrollBarSeparatorWidth { get; } = new("-gubb-text-editor-scrollbar-separator-width-px", 0d, false, StyleEffect.Paint,
        value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<double?> ScrollBarThumbRadius { get; } = new("-gubb-scrollbar-thumb-radius", null, false, StyleEffect.Paint,
        value => value is null || double.IsFinite(value.Value) && value.Value >= 0);
    internal static StyleProperty<RgbColor?> ScrollBarThumbColor { get; } = new("-gubb-scrollbar-thumb-color", null, false, StyleEffect.Paint);
    internal static StyleProperty<RgbaColor?> ScrollBarTrackColor { get; } = new("-gubb-scrollbar-track-color", null, false, StyleEffect.Paint);
    /// <summary>Sets the text editor's normal frame colour; its initial colour comes from framework style defaults.</summary>
    public static StyleProperty<RgbColor> TextEditorFrameColor { get; } = StyleProperty<RgbColor>.WithInitialValueFactory("-gubb-text-editor-frame-color", () => FrameworkStyleDefaults.TextEditorFrameColorValue, false, StyleEffect.Paint);
    /// <summary>Sets the text editor's frame colour while focused; its initial colour comes from framework style defaults.</summary>
    public static StyleProperty<RgbColor> TextEditorFocusFrameColor { get; } = StyleProperty<RgbColor>.WithInitialValueFactory("-gubb-text-editor-focus-frame-color", () => FrameworkStyleDefaults.TextEditorFocusFrameColorValue, false, StyleEffect.Paint);
    /// <summary>Sets the text editor frame width in logical pixels; the framework supplies the initial width.</summary>
    public static StyleProperty<double> TextEditorFrameWidth { get; } = StyleProperty<double>.WithInitialValueFactory("-gubb-text-editor-frame-width-px", () => FrameworkStyleDefaults.TextEditorFrameWidthValue, false, StyleEffect.Layout, value => double.IsFinite(value) && value >= 0);
    /// <summary>Sets an optional caret colour; null leaves the framework's caret-colour fallback in effect.</summary>
    public static StyleProperty<RgbColor?> TextEditorCaretColor { get; } = StyleProperty<RgbColor?>.WithInitialValueFactory("-gubb-text-editor-caret-color", () => FrameworkStyleDefaults.TextEditorCaretColorValue, false, StyleEffect.Paint);
    /// <summary>Sets the caret width in logical pixels; the framework supplies the initial width.</summary>
    public static StyleProperty<double> TextEditorCaretWidth { get; } = StyleProperty<double>.WithInitialValueFactory("-gubb-text-editor-caret-width-px", () => FrameworkStyleDefaults.TextEditorCaretWidthValue, false, StyleEffect.Layout, value => double.IsFinite(value) && value >= 0);
    /// <summary>Sets an optional placeholder-text colour; null leaves colour selection to the framework drawing path.</summary>
    public static StyleProperty<RgbColor?> TextEditorPlaceholderColor { get; } = StyleProperty<RgbColor?>.WithInitialValueFactory("-gubb-text-editor-placeholder-color", () => FrameworkStyleDefaults.TextEditorPlaceholderColorValue, false, StyleEffect.Paint);
    internal static StyleProperty<bool> TextBoxPlaceholderItalic { get; } = new("-gubb-text-box-placeholder-italic", false, false, StyleEffect.Paint);
    /// <summary>Sets an optional selection foreground colour; null uses the normal foreground colour.</summary>
    public static StyleProperty<RgbColor?> TextEditorSelectionColor { get; } = StyleProperty<RgbColor?>.WithInitialValueFactory("-gubb-text-editor-selection-color", () => FrameworkStyleDefaults.TextEditorSelectionColorValue, false, StyleEffect.Paint);
    internal static StyleProperty<TextEditorHighlightRoleColour> TextEditorHighlightCommentColor { get; } = new("-gubb-text-editor-highlight-comment-color", TextEditorHighlightRoleColour.PaletteDefault, true, StyleEffect.Paint);
    internal static StyleProperty<TextEditorHighlightRoleColour> TextEditorHighlightStringColor { get; } = new("-gubb-text-editor-highlight-string-color", TextEditorHighlightRoleColour.PaletteDefault, true, StyleEffect.Paint);
    internal static StyleProperty<TextEditorHighlightRoleColour> TextEditorHighlightKeywordColor { get; } = new("-gubb-text-editor-highlight-keyword-color", TextEditorHighlightRoleColour.PaletteDefault, true, StyleEffect.Paint);
    internal static StyleProperty<TextEditorHighlightRoleColour> TextEditorHighlightNumberColor { get; } = new("-gubb-text-editor-highlight-number-color", TextEditorHighlightRoleColour.PaletteDefault, true, StyleEffect.Paint);
    internal static StyleProperty<TextEditorHighlightRoleColour> TextEditorHighlightTagColor { get; } = new("-gubb-text-editor-highlight-tag-color", TextEditorHighlightRoleColour.PaletteDefault, true, StyleEffect.Paint);
    internal static StyleProperty<TextEditorHighlightRoleColour> TextEditorHighlightEntityColor { get; } = new("-gubb-text-editor-highlight-entity-color", TextEditorHighlightRoleColour.PaletteDefault, true, StyleEffect.Paint);
    internal static StyleProperty<TextEditorHighlightRoleColour> TextEditorHighlightPropertyColor { get; } = new("-gubb-text-editor-highlight-property-color", TextEditorHighlightRoleColour.PaletteDefault, true, StyleEffect.Paint);
    internal static StyleProperty<TextEditorHighlightRoleColour> TextEditorHighlightLengthColor { get; } = new("-gubb-text-editor-highlight-length-color", TextEditorHighlightRoleColour.PaletteDefault, true, StyleEffect.Paint);
    internal static StyleProperty<TextEditorHighlightRoleColour> TextEditorHighlightPunctuationColor { get; } = new("-gubb-text-editor-highlight-punctuation-color", TextEditorHighlightRoleColour.PaletteDefault, true, StyleEffect.Paint);
    internal static StyleProperty<TextEditorHighlightRoleColour> TextEditorHighlightAttributeColor { get; } = new("-gubb-text-editor-highlight-attribute-color", TextEditorHighlightRoleColour.PaletteDefault, true, StyleEffect.Paint);
    internal static StyleProperty<TextEditorHighlightRoleColour> TextEditorHighlightValueColor { get; } = new("-gubb-text-editor-highlight-value-color", TextEditorHighlightRoleColour.PaletteDefault, true, StyleEffect.Paint);
    internal static StyleProperty<RgbColor> TextBoxFrameColor { get; } = StyleProperty<RgbColor>.WithInitialValueFactory("-gubb-text-box-frame-color", () => FrameworkStyleDefaults.TextBoxFrameColorValue, false, StyleEffect.Paint);
    internal static StyleProperty<RgbColor> TextBoxFocusFrameColor { get; } = StyleProperty<RgbColor>.WithInitialValueFactory("-gubb-text-box-focus-frame-color", () => FrameworkStyleDefaults.TextBoxFocusFrameColorValue, false, StyleEffect.Paint);
    internal static StyleProperty<double> TextBoxFrameWidth { get; } = StyleProperty<double>.WithInitialValueFactory("-gubb-text-box-frame-width-px", () => FrameworkStyleDefaults.TextBoxFrameWidthValue, false, StyleEffect.Layout, value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<double> TextBoxTextInset { get; } = StyleProperty<double>.WithInitialValueFactory("-gubb-text-box-text-inset-px", () => FrameworkStyleDefaults.TextBoxTextInsetValue, false, StyleEffect.Layout, value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<RgbColor?> TextEditorFarEdgeColor { get; } = new("-gubb-text-editor-far-edge-color", null, false, StyleEffect.Paint);
    internal static StyleProperty<RgbColor?> FileChooserRowFarEdgeColor { get; } = new("-gubb-file-chooser-row-far-edge-color", null, false, StyleEffect.Paint);
    /// <summary>Sets the text editor selection background colour; the initial colour comes from framework style defaults.</summary>
    public static StyleProperty<RgbColor> TextEditorSelectionBackgroundColor { get; } = StyleProperty<RgbColor>.WithInitialValueFactory("-gubb-text-editor-selection-background-color", () => FrameworkStyleDefaults.TextEditorSelectionBackgroundColorValue, false, StyleEffect.Paint);
    /// <summary>Sets the TreeView branch-line colour; null suppresses the branch guides.</summary>
    public static StyleProperty<RgbColor?> TreeViewBranchLineColor { get; } = new("-gubb-tree-view-branch-line-color", null, false, StyleEffect.Paint);
    /// <summary>Sets the TreeView branch-line width in logical pixels; defaults to 1.</summary>
    public static StyleProperty<double> TreeViewBranchLineWidth { get; } = new("-gubb-tree-view-branch-line-width", 1d, false, StyleEffect.Paint,
        value => double.IsFinite(value) && value >= 0);
    /// <summary>Overrides the TreeView branch halo colour; null leaves the normal theme drawing choice in effect.</summary>
    public static StyleProperty<RgbColor?> TreeViewBranchHaloColor { get; } = new("-gubb-tree-view-branch-halo-color", null, false, StyleEffect.Paint);
    internal static StyleProperty<double> TreeViewBranchHaloExtraWidth { get; } = new("-gubb-tree-view-branch-halo-extra-width", 0d, false, StyleEffect.Paint,
        value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<double> ListViewCellInsetLeft { get; } = new("-gubb-listview-cell-inset-left", 0d, false, StyleEffect.Layout, value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<double> ListViewCellInsetRight { get; } = new("-gubb-listview-cell-inset-right", 0d, false, StyleEffect.Layout, value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<double> ListViewCellInsetTop { get; } = new("-gubb-listview-cell-inset-top", 0d, false, StyleEffect.Layout, value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<double> ListViewCellInsetBottom { get; } = new("-gubb-listview-cell-inset-bottom", 0d, false, StyleEffect.Layout, value => double.IsFinite(value) && value >= 0);
    /// <summary>Sets an optional translucent or opaque background fill; null paints no authored background colour.</summary>
    public static StyleProperty<RgbaColor?> BackgroundColor { get; } = new("background-color", null, false, StyleEffect.Paint);
    /// <summary>Sets an optional supported CSS gradient; null paints no authored background image.</summary>
    public static StyleProperty<CssGradient?> BackgroundImage { get; } = new("background-image", null, false, StyleEffect.Paint);
    internal static StyleProperty<bool> CompiledButtonFace { get; } = new("-gubb-button-face", false, false, StyleEffect.Paint);
    internal static StyleProperty<string?> CaptionCloseArtwork { get; } = new("-gubb-caption-close-artwork", null, false, StyleEffect.Paint,
        value => value is null or "none" or "xp-blue");
    internal static StyleProperty<string?> CaptionFrameArtwork { get; } = new("-gubb-caption-frame-artwork", null, false, StyleEffect.Paint,
        value => value is null or "none" or "xp-blue");
    internal static StyleProperty<CssArtworkImage?> CaptionArtworkImage { get; } = new("-gubb-caption-artwork-image", null, false, StyleEffect.Paint);
    internal static StyleProperty<CssArtworkImage?> ButtonArtworkImage { get; } = new("-gubb-button-artwork-image", null, false, StyleEffect.Paint);
    internal static StyleProperty<CssArtworkImage?> RatingFilledImage { get; } = new("-gubb-rating-filled-image", null, false, StyleEffect.Paint);
    internal static StyleProperty<CssArtworkImage?> RatingEmptyImage { get; } = new("-gubb-rating-empty-image", null, false, StyleEffect.Paint);
    internal static StyleProperty<double> RatingStarSize { get; } = new("-gubb-rating-star-size", 24d, false, StyleEffect.Layout,
        value => double.IsFinite(value) && value > 0);
    internal static StyleProperty<double> RatingStarGap { get; } = new("-gubb-rating-star-gap", 4d, false, StyleEffect.Layout,
        value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<RgbColor> PreviewSelectionColor { get; } = StyleProperty<RgbColor>.WithInitialValueFactory(
        "-gubb-preview-selection-color", () => FrameworkStyleDefaults.PreviewSelectionColorValue, false, StyleEffect.Paint);
    internal static StyleProperty<double> PreviewSelectionThickness { get; } = StyleProperty<double>.WithInitialValueFactory(
        "-gubb-preview-selection-thickness", () => FrameworkStyleDefaults.PreviewSelectionThicknessValue, false, StyleEffect.Paint,
        value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<RgbColor> PreviewInsertionColor { get; } = StyleProperty<RgbColor>.WithInitialValueFactory(
        "-gubb-preview-insertion-color", () => FrameworkStyleDefaults.PreviewInsertionColorValue, false, StyleEffect.Paint);
    internal static StyleProperty<double> PreviewInsertionThickness { get; } = StyleProperty<double>.WithInitialValueFactory(
        "-gubb-preview-insertion-thickness", () => FrameworkStyleDefaults.PreviewInsertionThicknessValue, false, StyleEffect.Paint,
        value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<double> PreviewInsertionArmLength { get; } = StyleProperty<double>.WithInitialValueFactory(
        "-gubb-preview-insertion-arm-length", () => FrameworkStyleDefaults.PreviewInsertionArmLengthValue, false, StyleEffect.Paint,
        value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<double> PreviewInsertionBracketHeight { get; } = StyleProperty<double>.WithInitialValueFactory(
        "-gubb-preview-insertion-bracket-height", () => FrameworkStyleDefaults.PreviewInsertionBracketHeightValue, false, StyleEffect.Paint,
        value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<RgbColor> PreviewDesignerContrastColor { get; } = StyleProperty<RgbColor>.WithInitialValueFactory(
        "-gubb-preview-designer-contrast-color", () => FrameworkStyleDefaults.PreviewDesignerContrastColorValue, false, StyleEffect.Paint);
    internal static StyleProperty<double> PreviewDesignerOutlineThickness { get; } = StyleProperty<double>.WithInitialValueFactory(
        "-gubb-preview-designer-outline-thickness", () => FrameworkStyleDefaults.PreviewDesignerOutlineThicknessValue, false, StyleEffect.Paint,
        value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<double> PreviewDesignerInset { get; } = StyleProperty<double>.WithInitialValueFactory(
        "-gubb-preview-designer-inset", () => FrameworkStyleDefaults.PreviewDesignerInsetValue, false, StyleEffect.Paint,
        value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<double> PreviewDesignerLineInset { get; } = StyleProperty<double>.WithInitialValueFactory(
        "-gubb-preview-designer-line-inset", () => FrameworkStyleDefaults.PreviewDesignerLineInsetValue, false, StyleEffect.Paint,
        value => double.IsFinite(value) && value >= 0);
    internal static StyleProperty<CaptionLayout> CaptionLayout { get; } = new("-gubb-caption-layout", global::Gubb.Hosting.CaptionLayout.Ordinary, false, StyleEffect.Paint, Enum.IsDefined);
    /// <summary>Sets a non-negative rounded-corner radius in logical pixels; defaults to square corners.</summary>
    public static StyleProperty<double> BorderRadius { get; } = new("border-radius", 0d, false, StyleEffect.Paint,
        value => double.IsFinite(value) && value >= 0);
    /// <summary>Sets the top-left corner radius in logical pixels.</summary>
    public static StyleProperty<double> BorderTopLeftRadius { get; } = new("border-top-left-radius", 0d, false, StyleEffect.Paint,
        value => double.IsFinite(value) && value >= 0);
    /// <summary>Sets the top-right corner radius in logical pixels.</summary>
    public static StyleProperty<double> BorderTopRightRadius { get; } = new("border-top-right-radius", 0d, false, StyleEffect.Paint,
        value => double.IsFinite(value) && value >= 0);
    /// <summary>Sets the bottom-right corner radius in logical pixels.</summary>
    public static StyleProperty<double> BorderBottomRightRadius { get; } = new("border-bottom-right-radius", 0d, false, StyleEffect.Paint,
        value => double.IsFinite(value) && value >= 0);
    /// <summary>Sets the bottom-left corner radius in logical pixels.</summary>
    public static StyleProperty<double> BorderBottomLeftRadius { get; } = new("border-bottom-left-radius", 0d, false, StyleEffect.Paint,
        value => double.IsFinite(value) && value >= 0);
    internal static IReadOnlyList<StyleProperty<double>> BorderRadiusCorners { get; } = Array.AsReadOnly(new[]
    {
        BorderTopLeftRadius, BorderTopRightRadius, BorderBottomRightRadius, BorderBottomLeftRadius
    });
    internal static int GetBorderRadiusCornerIndex(IStyleProperty property)
    {
        if (ReferenceEquals(property, BorderTopLeftRadius)) return 0;
        if (ReferenceEquals(property, BorderTopRightRadius)) return 1;
        if (ReferenceEquals(property, BorderBottomRightRadius)) return 2;
        if (ReferenceEquals(property, BorderBottomLeftRadius)) return 3;
        return -1;
    }
    /// <summary>Sets the supported transition entries; the last entry for a property supplies its timing.</summary>
    public static StyleProperty<TransitionList> Transition { get; } = new("transition", TransitionList.Default, false, StyleEffect.None,
        value => value is not null && value.All(entry => double.IsFinite(entry.DurationSeconds) && entry.DurationSeconds >= 0 &&
            Enum.IsDefined(entry.Property) && Enum.IsDefined(entry.Easing)));
    internal static StyleProperty<BackgroundColorKeyframeAnimation?> BackgroundAnimation { get; } =
        new("-gubb-background-animation", null, false, StyleEffect.Paint);
    /// <summary>Sets an ordered list of outer or inset box shadows, or null to draw no shadow.</summary>
    public static StyleProperty<BoxShadowList?> BoxShadow { get; } = new("box-shadow", null, false, StyleEffect.Paint);
    internal static StyleProperty<OutlineStyle?> Outline { get; } = new("outline", null, false, StyleEffect.Paint,
        value => value is null || double.IsFinite(value.Value.Width) && value.Value.Width >= 0);
    internal static StyleProperty<double> OutlineOffset { get; } = new("outline-offset", 0d, false, StyleEffect.Paint,
        double.IsFinite);
    /// <summary>Sets an inherited font-family preference list; null leaves family selection to the renderer.</summary>
    public static StyleProperty<string?> FontFamily { get; } = new("font-family", null, true, StyleEffect.Layout,
        FontFamilyList.IsValid);
    /// <summary>Sets inherited horizontal text alignment; defaults to left alignment.</summary>
    public static StyleProperty<TextAlignment> TextAlign { get; } = new("text-align", TextAlignment.Left, true, StyleEffect.Layout, Enum.IsDefined);
    /// <summary>Sets whether long words gain additional wrap opportunities; defaults to normal word wrapping.</summary>
    public static StyleProperty<OverflowWrapMode> OverflowWrap { get; } = new("overflow-wrap", OverflowWrapMode.Normal, true, StyleEffect.Layout, Enum.IsDefined);
    /// <summary>Sets inherited whitespace collapsing and wrapping behaviour; defaults to normal text flow.</summary>
    public static StyleProperty<WhiteSpaceMode> WhiteSpace { get; } = new("white-space", WhiteSpaceMode.Normal, true, StyleEffect.Layout, Enum.IsDefined);
    /// <summary>Sets clipping or end ellipsis for overflowing text; defaults to clipping.</summary>
    public static StyleProperty<TextOverflowMode> TextOverflow { get; } = new("text-overflow", TextOverflowMode.Clip, false, StyleEffect.Layout, Enum.IsDefined);
    /// <summary>Sets how an image fits its content box; the CSS initial value stretches to fill.</summary>
    public static StyleProperty<ImageFit> ObjectFit { get; } = new("object-fit", ImageFit.Fill, false, StyleEffect.Paint, Enum.IsDefined);
    /// <summary>Controls whether an element is painted; hidden elements keep their layout space.</summary>
    public static StyleProperty<VisibilityMode> Visibility { get; } = new("visibility", VisibilityMode.Visible, true, StyleEffect.Layout, Enum.IsDefined);
    /// <summary>Controls use of framework or theme appearance for controls that support authored faces.</summary>
    public static StyleProperty<ControlAppearance> Appearance { get; } = new("appearance", ControlAppearance.Auto, false, StyleEffect.Layout, Enum.IsDefined);
    /// <summary>Sets inherited text size in logical pixels; defaults to 16 and must be finite and positive.</summary>
    public static StyleProperty<double> FontSize { get; } = new("font-size", 16d, true, StyleEffect.Layout,
        value => double.IsFinite(value) && value > 0);
    /// <summary>Sets inherited font weight; defaults to normal.</summary>
    public static StyleProperty<FontWeight> FontWeight { get; } = new("font-weight", global::Gubb.Styling.FontWeight.Normal, true, StyleEffect.Layout);
    /// <summary>Sets inherited text line height; defaults to normal font metrics.</summary>
    public static StyleProperty<LineHeight> LineHeight { get; } = new("line-height", global::Gubb.Styling.LineHeight.Normal, true, StyleEffect.Layout);
    /// <summary>Sets inherited letter spacing in logical pixels; null uses normal spacing.</summary>
    public static StyleProperty<double?> LetterSpacing { get; } = new("letter-spacing", null, true, StyleEffect.Layout,
        value => value is null || double.IsFinite(value.Value));

    private static bool IsPositivePixelLength(LayoutLength value) =>
        value.Kind == LayoutLengthKind.Pixels && double.IsFinite(value.Value) && value.Value > 0;
}

/// <summary>The source category that supplied an effective style value.</summary>
public enum StyleOrigin
{
    /// <summary>The registered property's initial value.</summary>
    Initial,
    /// <summary>A framework-provided control or root default.</summary>
    Framework,
    /// <summary>A matching author style rule.</summary>
    Author,
    /// <summary>An inline declaration on the element.</summary>
    Inline,
    /// <summary>An imperative local value set on the element.</summary>
    Local,
    /// <summary>A value inherited from an ancestor.</summary>
    Inherited,
    /// <summary>A declaration supplied by an applied theme sheet.</summary>
    Theme,
    /// <summary>A value currently produced by a supported transition.</summary>
    Transition
}
/// <summary>Identifies the declaration that supplied an effective style value.</summary>
/// <param name="Origin">The kind of source.</param>
/// <param name="Selector">The selector text for a rule-based source, when available.</param>
/// <param name="RuleOrder">The zero-based order across sheets for this origin, including inactive rules; inline declarations use <c>int.MaxValue</c>, and initial or local sources normally use -1.</param>
/// <param name="DeclarationOrder">The declaration's order in its rule, or -1 when not rule-based.</param>
/// <param name="InheritedFrom">The ancestor whose effective value was inherited, when applicable.</param>
public readonly record struct StyleSource(StyleOrigin Origin, string? Selector = null, int RuleOrder = -1, int DeclarationOrder = -1, Gubb.Ui.UiElement? InheritedFrom = null);
/// <summary>A resolved typed property value and its cascade source.</summary>
/// <typeparam name="T">The registered style value type.</typeparam>
/// <param name="Value">The effective value.</param>
/// <param name="Source">The declaration source that won resolution.</param>
public readonly record struct EffectiveStyle<T>(T Value, StyleSource Source) : IEffectiveStyle
{
    internal bool AuthoredColourReset { get; init; }
    object? IEffectiveStyle.ValueUntyped => Value;
}

/// <summary>Untyped access to a typed declaration stored in a rule or inline style.</summary>
public interface IStyleDeclaration
{
    /// <summary>Gets the registered property associated with the declaration.</summary>
    IStyleProperty PropertyUntyped { get; }
    /// <summary>Gets the declared value without its generic type.</summary>
    object? ValueUntyped { get; }
    /// <summary>Gets whether the declaration uses a CSS-wide keyword.</summary>
    StyleKeyword Keyword { get; }
    /// <summary>Gets whether the declaration is marked important.</summary>
    bool Important { get; }
}

/// <summary>How a compiled authored CSS declaration is resolved.</summary>
public enum AuthoredCssDeclarationKind
{
    /// <summary>A custom property retained for substitution during style resolution.</summary>
    CustomProperty,
    /// <summary>A supported property value decoded when the style sheet is loaded.</summary>
    DeferredLonghand,
    /// <summary>A supported shorthand expanded into its registered longhands.</summary>
    DeferredShorthand
}
/// <summary>Identifies a style declaration that the resolver could not apply.</summary>
/// <param name="Element">The element whose declaration failed.</param>
/// <param name="PropertyName">The authored property name.</param>
/// <param name="DeclarationIdentity">The identity of the declaration in its source.</param>
/// <param name="Reason">Why the declaration was not applied.</param>
/// <param name="File">The authored source file, when available.</param>
/// <param name="Line">The one-based source line, when available.</param>
/// <param name="Column">The one-based source column, when available.</param>
public sealed record StyleResolutionDiagnostic(Gubb.Ui.UiElement Element, string PropertyName, string DeclarationIdentity,
    string Reason, string? File, int? Line, int? Column);

internal readonly record struct AuthoredCssShorthandTarget(string Key, IStyleProperty Property,
    Func<Gubb.Compilation.CompiledValue, object?> Decode);

/// <summary>Read-only authored CSS retained for inspection while its value is resolved at runtime.</summary>
/// <remarks>Values are the authored text; custom properties and deferred declarations keep their original spelling and keyword for diagnostics.</remarks>
public sealed class AuthoredCssDeclaration
{
    /// <summary>Gets the authored property or custom-property name.</summary>
    public string Key { get; }
    /// <summary>Gets the authored value text; CSS-wide keywords are represented separately.</summary>
    public string Value { get; }
    /// <summary>Gets whether the declaration was marked important.</summary>
    public bool Important { get; }
    /// <summary>Gets whether this is a custom property, deferred longhand or deferred shorthand.</summary>
    public AuthoredCssDeclarationKind Kind { get; }
    /// <summary>Gets the CSS-wide keyword, or <see cref="StyleKeyword.Value"/> for ordinary text.</summary>
    public StyleKeyword Keyword { get; }
    internal Gubb.Compilation.CompiledSourceLocation? SourceLocation { get; }
    internal string Identity { get; }
    internal CssAuthoredTokens? Tokens { get; }
    internal IStyleProperty? TargetProperty { get; }
    internal IReadOnlyList<AuthoredCssShorthandTarget>? ShorthandTargets { get; }
    private Func<Gubb.Compilation.CompiledValue, object?>? DecodeDeferredValue { get; }

    internal AuthoredCssDeclaration(string key, string value, bool important, AuthoredCssDeclarationKind kind,
        StyleKeyword keyword = StyleKeyword.Value, Gubb.Compilation.CompiledSourceLocation? sourceLocation = null,
        string identity = "", IStyleProperty? targetProperty = null,
        Func<Gubb.Compilation.CompiledValue, object?>? decodeDeferredValue = null,
        IReadOnlyList<AuthoredCssShorthandTarget>? shorthandTargets = null)
    {
        Key = key; Value = value; Important = important; Kind = kind; Keyword = keyword;
        SourceLocation = sourceLocation; Identity = identity;
        Tokens = keyword == StyleKeyword.Value ? CssAuthoredTokens.Create(value) : null;
        TargetProperty = targetProperty; DecodeDeferredValue = decodeDeferredValue;
        ShorthandTargets = shorthandTargets is null ? null : Array.AsReadOnly(shorthandTargets.ToArray());
    }

    internal object? DecodeDeferred(Gubb.Compilation.CompiledValue value)
    {
        var decoder = DecodeDeferredValue;
        if (decoder is null) throw new InvalidDataException($"Deferred CSS property '{Key}' is not registered.");
        return decoder(value);
    }

}

/// <summary>A typed style property, value and cascade importance flag.</summary>
/// <typeparam name="T">The value type registered by the property.</typeparam>
public sealed class StyleDeclaration<T> : IStyleDeclaration
{
    /// <summary>Gets the property receiving this declaration.</summary>
    public StyleProperty<T> Property { get; }
    /// <summary>Gets the explicit value or CSS-wide keyword.</summary>
    public StyleValue<T> Value { get; }
    /// <summary>Gets whether this declaration is important in the cascade.</summary>
    public bool Important { get; }
    IStyleProperty IStyleDeclaration.PropertyUntyped => Property;
    object? IStyleDeclaration.ValueUntyped => Value.Value;
    StyleKeyword IStyleDeclaration.Keyword => Value.Keyword;

    /// <summary>Creates a typed declaration and validates ordinary values immediately.</summary>
    /// <param name="property">The registered property.</param>
    /// <param name="value">The value or CSS-wide keyword.</param>
    /// <param name="important">Whether this declaration has important cascade priority.</param>
    /// <exception cref="ArgumentNullException"><paramref name="property"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The keyword is unknown or an ordinary value fails property validation.</exception>
    public StyleDeclaration(StyleProperty<T> property, StyleValue<T> value, bool important = false)
    {
        Property = property ?? throw new ArgumentNullException(nameof(property));
        if (!Enum.IsDefined(value.Keyword)) throw new ArgumentOutOfRangeException(nameof(value), "Unknown style keyword.");
        if (value.Keyword == StyleKeyword.Value && !property.IsValid(value.Value))
            throw new ArgumentOutOfRangeException(nameof(value), $"Invalid value for {property.Name}.");
        Value = value;
        Important = important;
    }
}

/// <summary>A length declaration for an existing numeric spacing property.</summary>
public sealed class SpacingDeclaration : IStyleDeclaration
{
    /// <summary>Gets the existing spacing property whose winning value this declaration supplies.</summary>
    public StyleProperty<double> Property { get; }
    /// <summary>Gets the spacing in logical pixels, em or rem, a calculation without percentages, or an automatic margin.</summary>
    public LayoutLength Value { get; }
    /// <summary>Gets whether this declaration has important cascade priority.</summary>
    public bool Important { get; }
    IStyleProperty IStyleDeclaration.PropertyUntyped => Property;
    object? IStyleDeclaration.ValueUntyped => Value;
    StyleKeyword IStyleDeclaration.Keyword => StyleKeyword.Value;

    /// <summary>Creates a spacing length declaration without replacing the registered numeric property.</summary>
    /// <param name="property">One of the registered gap, padding or margin properties.</param>
    /// <param name="value">The length or an automatic margin.</param>
    /// <param name="important">Whether the declaration has important cascade priority.</param>
    /// <exception cref="ArgumentNullException"><paramref name="property"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The property does not support the supplied length.</exception>
    public SpacingDeclaration(StyleProperty<double> property, LayoutLength value, bool important = false)
    {
        Property = property ?? throw new ArgumentNullException(nameof(property));
        if (!LayoutProperties.IsValidSpacingValue(property, value))
            throw new ArgumentOutOfRangeException(nameof(value), $"Invalid spacing value for {property.Name}.");
        Value = value;
        Important = important;
    }

    /// <summary>Creates spacing from signed pixels, em or rem; negative values are valid for margins only.</summary>
    /// <param name="property">One of the registered gap, padding or margin properties.</param>
    /// <param name="unit">Pixels, em or rem.</param>
    /// <param name="value">The finite length. It may be negative for a margin.</param>
    /// <param name="important">Whether the declaration has important cascade priority.</param>
    /// <exception cref="ArgumentOutOfRangeException">The unit or value is invalid for the property.</exception>
    public SpacingDeclaration(StyleProperty<double> property, LayoutLengthKind unit, double value, bool important = false)
        : this(property, LayoutLength.Spacing(unit, value), important)
    {
    }
}

/// <summary>An immutable selector, optional viewport or container-width condition and ordered style declarations.</summary>
public sealed class StyleRule
{
    private readonly ReadOnlyCollection<object> _declarations;
    /// <summary>Gets the selector text supplied to the rule.</summary>
    public string SelectorText { get; }
    /// <summary>Gets the parsed selector used for matching.</summary>
    public Selector Selector { get; }
    /// <summary>Gets a copied ordered list of typed or compiled authored declarations.</summary>
    public IReadOnlyList<object> Declarations => _declarations;
    /// <summary>Gets the optional inclusive minimum viewport width for the width-only overload.</summary>
    public double? MinWidth { get; }
    /// <summary>Gets optional inclusive viewport ranges; a rule matches if any range matches.</summary>
    public IReadOnlyList<ViewportRange>? ViewportRanges { get; }
    /// <summary>Gets the optional nearest-container width condition in logical pixels.</summary>
    public ContainerWidthCondition? ContainerWidth { get; }

    /// <summary>Creates a rule without a viewport condition.</summary>
    /// <param name="selector">A supported CSS selector.</param>
    /// <param name="declarations">Typed declarations in cascade order.</param>
    /// <exception cref="ArgumentNullException"><paramref name="selector"/> is null.</exception>
    /// <exception cref="FormatException">The selector is outside the supported selector grammar.</exception>
    /// <exception cref="ArgumentException">A declaration is null or is not a supported declaration type.</exception>
    public StyleRule(string selector, params object[] declarations) : this(selector, null, declarations) { }

    /// <summary>Creates a rule with an optional minimum viewport width.</summary>
    /// <param name="selector">A supported CSS selector.</param>
    /// <param name="minWidth">An inclusive minimum viewport width in logical pixels, or null for no width condition.</param>
    /// <param name="declarations">Typed declarations in cascade order.</param>
    /// <exception cref="ArgumentNullException"><paramref name="selector"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="minWidth"/> is negative or non-finite.</exception>
    /// <exception cref="FormatException">The selector is outside the supported selector grammar.</exception>
    /// <exception cref="ArgumentException">A declaration is null or is not a supported declaration type.</exception>
    public StyleRule(string selector, double? minWidth, params object[] declarations)
    {
        SelectorText = selector ?? throw new ArgumentNullException(nameof(selector));
        Selector = Selector.Parse(selector);
        _declarations = CreateDeclarations(declarations);
        if (minWidth is double width && (!double.IsFinite(width) || width < 0)) throw new ArgumentOutOfRangeException(nameof(minWidth), "A minimum width must be finite and non-negative.");
        MinWidth = minWidth;
    }

    internal StyleRule(string selectorText, Selector selector, IEnumerable<object> declarations, double? minWidth = null)
    {
        SelectorText = selectorText ?? throw new ArgumentNullException(nameof(selectorText));
        Selector = selector ?? throw new ArgumentNullException(nameof(selector));
        _declarations = CreateDeclarations(declarations?.ToArray() ?? throw new ArgumentNullException(nameof(declarations)));
        if (minWidth is double width && (!double.IsFinite(width) || width < 0)) throw new ArgumentOutOfRangeException(nameof(minWidth), "A minimum width must be finite and non-negative.");
        MinWidth = minWidth;
    }

    private StyleRule(string selectorText, Selector selector, IEnumerable<object> declarations, IReadOnlyList<ViewportRange> ranges)
    {
        SelectorText = selectorText ?? throw new ArgumentNullException(nameof(selectorText));
        Selector = selector ?? throw new ArgumentNullException(nameof(selector));
        _declarations = CreateDeclarations(declarations?.ToArray() ?? throw new ArgumentNullException(nameof(declarations)));
        ViewportRanges = ViewportRange.CopyAlternatives(ranges);
    }

    private StyleRule(string selectorText, Selector selector, IEnumerable<object> declarations, ContainerWidthCondition containerWidth)
    {
        SelectorText = selectorText ?? throw new ArgumentNullException(nameof(selectorText));
        Selector = selector ?? throw new ArgumentNullException(nameof(selector));
        _declarations = CreateDeclarations(declarations?.ToArray() ?? throw new ArgumentNullException(nameof(declarations)));
        ContainerWidth = containerWidth;
    }

    /// <summary>Creates a rule that matches when at least one supplied viewport range matches.</summary>
    /// <param name="selector">A supported CSS selector.</param>
    /// <param name="ranges">One to sixteen inclusive ranges; at least one dimension must be bounded in each range.</param>
    /// <param name="declarations">Typed declarations in cascade order.</param>
    /// <exception cref="ArgumentNullException"><paramref name="selector"/> is null.</exception>
    /// <exception cref="ArgumentException">The ranges are empty, exceed the limit, or contain an unbounded range; a declaration is unsupported.</exception>
    /// <exception cref="FormatException">The selector is outside the supported selector grammar.</exception>
    public static StyleRule ForViewport(string selector, IReadOnlyList<ViewportRange> ranges, params object[] declarations)
    {
        ArgumentNullException.ThrowIfNull(selector);
        return new StyleRule(selector, Selector.Parse(selector), declarations, ranges);
    }

    internal static StyleRule ForViewport(string selectorText, Selector selector, IEnumerable<object> declarations, IReadOnlyList<ViewportRange> ranges) =>
        new(selectorText, selector, declarations, ranges);

    internal static StyleRule ForContainerWidth(string selectorText, Selector selector, IEnumerable<object> declarations,
        ContainerWidthCondition condition) => new(selectorText, selector, declarations, condition);

    private static ReadOnlyCollection<object> CreateDeclarations(object[] declarations)
    {
        if (declarations is null || declarations.Any(x => x is not IStyleDeclaration and not AuthoredCssDeclaration))
            throw new ArgumentException("Rules accept supported typed or compiled authored style declarations.", nameof(declarations));
        return Array.AsReadOnly(declarations.ToArray());
    }
}

/// <summary>Tests the content width of the nearest ancestor with <see cref="LayoutContainerType.InlineSize"/>.</summary>
/// <remarks>A width outside the inclusive range fails the condition, even if a more distant ancestor would match.</remarks>
public readonly record struct ContainerWidthCondition
{
    /// <summary>Gets the inclusive minimum width, or null when unbounded below.</summary>
    public double? MinWidth { get; }
    /// <summary>Gets the inclusive maximum width, or null when unbounded above.</summary>
    public double? MaxWidth { get; }

    /// <summary>Creates a bounded or one-sided container width condition.</summary>
    /// <param name="minWidth">The inclusive lower bound in logical pixels, or <see langword="null"/> for no lower bound.</param>
    /// <param name="maxWidth">The inclusive upper bound in logical pixels, or <see langword="null"/> for no upper bound.</param>
    /// <exception cref="ArgumentException">Both bounds are absent or the minimum exceeds the maximum.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A bound is negative or non-finite.</exception>
    public ContainerWidthCondition(double? minWidth = null, double? maxWidth = null)
    {
        if (minWidth is null && maxWidth is null) throw new ArgumentException("A container width condition needs a bound.");
        if (minWidth is double min && (!double.IsFinite(min) || min < 0)) throw new ArgumentOutOfRangeException(nameof(minWidth));
        if (maxWidth is double max && (!double.IsFinite(max) || max < 0)) throw new ArgumentOutOfRangeException(nameof(maxWidth));
        if (minWidth > maxWidth) throw new ArgumentException("A container minimum cannot exceed its maximum.");
        MinWidth = minWidth;
        MaxWidth = maxWidth;
    }

    internal bool Matches(double width) =>
        (MinWidth is not double minimum || width >= minimum) &&
        (MaxWidth is not double maximum || width <= maximum);
}

/// <summary>Selects whether an element provides a width for descendant container queries.</summary>
public enum LayoutContainerType : byte
{
    /// <summary>The element is not a query container.</summary>
    Normal,
    /// <summary>Descendant queries use the element's content width. Layout must be able to determine that width independently of the queried descendants.</summary>
    InlineSize
}

/// <summary>An inclusive viewport width and height range; null bounds are unbounded.</summary>
public readonly record struct ViewportRange
{
    /// <summary>Gets the inclusive minimum viewport width in logical pixels, or null when unbounded.</summary>
    public double? MinWidth { get; }
    /// <summary>Gets the inclusive maximum viewport width in logical pixels, or null when unbounded.</summary>
    public double? MaxWidth { get; }
    /// <summary>Gets the inclusive minimum viewport height in logical pixels, or null when unbounded.</summary>
    public double? MinHeight { get; }
    /// <summary>Gets the inclusive maximum viewport height in logical pixels, or null when unbounded.</summary>
    public double? MaxHeight { get; }

    /// <summary>Creates a range with at least one finite, non-negative bound.</summary>
    /// <param name="minWidth">Inclusive minimum width in logical pixels, or null for no lower bound.</param>
    /// <param name="maxWidth">Inclusive maximum width in logical pixels, or null for no upper bound.</param>
    /// <param name="minHeight">Inclusive minimum height in logical pixels, or null for no lower bound.</param>
    /// <param name="maxHeight">Inclusive maximum height in logical pixels, or null for no upper bound.</param>
    /// <exception cref="ArgumentException">All four bounds are null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A supplied bound is negative or non-finite.</exception>
    public ViewportRange(double? minWidth = null, double? maxWidth = null, double? minHeight = null, double? maxHeight = null)
    {
        ValidateBound(minWidth, nameof(minWidth)); ValidateBound(maxWidth, nameof(maxWidth));
        ValidateBound(minHeight, nameof(minHeight)); ValidateBound(maxHeight, nameof(maxHeight));
        if (minWidth is null && maxWidth is null && minHeight is null && maxHeight is null)
            throw new ArgumentException("A viewport range must contain at least one bound.");
        MinWidth = minWidth; MaxWidth = maxWidth; MinHeight = minHeight; MaxHeight = maxHeight;
    }

    /// <summary>Checks whether supplied viewport dimensions satisfy every bounded side.</summary>
    /// <param name="width">Viewport width in logical pixels, or null when unavailable.</param>
    /// <param name="height">Viewport height in logical pixels, or null when unavailable.</param>
    /// <returns>True when all dimensions with bounds are present and within their inclusive ranges.</returns>
    public bool Matches(double? width, double? height) =>
        (MinWidth is not double minWidth || width is double actualWidth && actualWidth >= minWidth) &&
        (MaxWidth is not double maxWidth || width is double boundedWidth && boundedWidth <= maxWidth) &&
        (MinHeight is not double minHeight || height is double actualHeight && actualHeight >= minHeight) &&
        (MaxHeight is not double maxHeight || height is double boundedHeight && boundedHeight <= maxHeight);

    internal static IReadOnlyList<ViewportRange> CopyAlternatives(IReadOnlyList<ViewportRange> ranges)
    {
        ArgumentNullException.ThrowIfNull(ranges);
        if (ranges.Count is < 1 or > 16) throw new ArgumentException("A viewport condition must contain 1 to 16 alternatives.", nameof(ranges));
        var copy = ranges.ToArray();
        foreach (var range in copy)
            if (range.MinWidth is null && range.MaxWidth is null && range.MinHeight is null && range.MaxHeight is null)
                throw new ArgumentException("A viewport range must contain at least one bound.", nameof(ranges));
        return Array.AsReadOnly(copy);
    }

    private static void ValidateBound(double? value, string name)
    {
        if (value is double number && (!double.IsFinite(number) || number < 0))
            throw new ArgumentOutOfRangeException(name, "Viewport bounds must be finite and non-negative.");
    }
}

/// <summary>An immutable ordered set of reusable style rules.</summary>
/// <remarks>The supplied order is retained for cascade tie-breaking. A theme appearance label is metadata; applying this sheet does not select a theme automatically.</remarks>
public sealed class StyleSheet
{
    private readonly ReadOnlyCollection<StyleRule> _rules;
    /// <summary>Gets the copied rules in declaration order.</summary>
    public IReadOnlyList<StyleRule> Rules => _rules;
    /// <summary>Gets the appearance label carried by the sheet.</summary>
    public ThemeAppearance ThemeAppearance { get; }
    /// <summary>Creates a sheet whose appearance is unspecified.</summary>
    /// <param name="rules">Rules in cascade order.</param>
    /// <exception cref="ArgumentNullException"><paramref name="rules"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="rules"/> contains a null entry.</exception>
    public StyleSheet(IEnumerable<StyleRule> rules)
        : this(rules, Gubb.Styling.ThemeAppearance.Unspecified)
    {
    }

    /// <summary>Creates a sheet with an optional light or dark appearance label.</summary>
    /// <param name="rules">Rules in cascade order.</param>
    /// <param name="themeAppearance">The sheet's appearance metadata.</param>
    /// <exception cref="ArgumentNullException"><paramref name="rules"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="rules"/> contains a null entry.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="themeAppearance"/> is not a defined value.</exception>
    public StyleSheet(IEnumerable<StyleRule> rules, ThemeAppearance themeAppearance)
    {
        if ((uint)themeAppearance > (uint)Gubb.Styling.ThemeAppearance.Dark)
            throw new ArgumentOutOfRangeException(nameof(themeAppearance));
        var copy = (rules ?? throw new ArgumentNullException(nameof(rules))).ToArray();
        if (copy.Any(x => x is null)) throw new ArgumentException("Style sheets cannot contain null rules.", nameof(rules));
        _rules = Array.AsReadOnly(copy);
        ThemeAppearance = themeAppearance;
    }
}

/// <summary>Mutable inline declarations for one element.</summary>
/// <remarks>Reading declaration lists returns snapshots. Setting a typed property replaces its existing inline declaration; clearing it removes the inline override so other cascade sources can apply again.</remarks>
public sealed class InlineStyle
{
    private readonly List<object> _declarations = [];
    private readonly Dictionary<AuthoredCssDeclaration, HashSet<IStyleProperty>> _suppressedShorthandTargets = new(ReferenceEqualityComparer.Instance);
    private Action? _changed;
    private Action? _verify;
    /// <summary>Gets a snapshot of typed and retained authored declarations.</summary>
    public IReadOnlyList<object> Declarations { get { _verify?.Invoke(); return Array.AsReadOnly(_declarations.ToArray()); } }
    /// <summary>Gets a snapshot of authored CSS declarations retained for inspection.</summary>
    public IReadOnlyList<AuthoredCssDeclaration> AuthoredCssDeclarations
    {
        get { _verify?.Invoke(); return Array.AsReadOnly(_declarations.OfType<AuthoredCssDeclaration>().ToArray()); }
    }

    /// <summary>Sets or replaces a numeric CSS custom property on this element.</summary>
    /// <param name="name">A valid CSS custom-property name beginning with <c>--</c>.</param>
    /// <param name="value">A finite, unitless number available to supported <c>var()</c> consumers.</param>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is not a valid CSS custom-property name.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is not finite.</exception>
    public void SetCustomProperty(string name, double value)
    {
        _verify?.Invoke();
        ArgumentNullException.ThrowIfNull(name);
        if (!CssAuthoredTokens.IsCustomPropertyName(name))
            throw new ArgumentException("A custom property name must be a valid CSS identifier beginning with '--'.", nameof(name));
        if (!double.IsFinite(value))
            throw new ArgumentOutOfRangeException(nameof(value), "A custom property value must be finite.");

        string authoredValue = value.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        AddAuthored(new AuthoredCssDeclaration(name, authoredValue, important: false,
            AuthoredCssDeclarationKind.CustomProperty));
        _changed?.Invoke();
    }

    internal IReadOnlyList<object> InternalDeclarations
    {
        get { _verify?.Invoke(); return _declarations; }
    }
    internal void SetOwner(Action? changed, Action? verify) { _changed = changed; _verify = verify; }

    internal void AddAuthored(AuthoredCssDeclaration declaration)
    {
        _verify?.Invoke();
        ArgumentNullException.ThrowIfNull(declaration);
        _declarations.RemoveAll(x => x is AuthoredCssDeclaration old && old.Key == declaration.Key && old.Kind == declaration.Kind);
        _declarations.Add(declaration);
    }

    internal void AddAuthoredFromCompiled(AuthoredCssDeclaration declaration)
    {
        _verify?.Invoke();
        ArgumentNullException.ThrowIfNull(declaration);
        _declarations.Add(declaration);
    }

    internal void AddTypedFromCompiled(IStyleDeclaration declaration, List<object>? expectedInline = null)
    {
        _verify?.Invoke();
        ArgumentNullException.ThrowIfNull(declaration);
        if (ReferenceEquals(declaration.PropertyUntyped, StyleProperties.BorderRadius) && declaration is StyleDeclaration<double> radius)
        {
            foreach (StyleProperty<double> corner in StyleProperties.BorderRadiusCorners)
            {
                var cornerDeclaration = new StyleDeclaration<double>(corner, radius.Value, radius.Important);
                Add(cornerDeclaration);
            }
        }
        else Add(declaration);

        void Add(IStyleDeclaration inserted)
        {
            _declarations.Add(inserted);
            expectedInline?.Add(inserted);
        }
    }

    private void SuppressShorthandTarget(IStyleProperty property)
    {
        foreach (var declaration in _declarations.OfType<AuthoredCssDeclaration>())
            if (declaration.Kind == AuthoredCssDeclarationKind.DeferredShorthand && declaration.ShorthandTargets?.Any(target => ReferenceEquals(target.Property, property)) == true)
            {
                if (!_suppressedShorthandTargets.TryGetValue(declaration, out var targets))
                    _suppressedShorthandTargets.Add(declaration, targets = new(ReferenceEqualityComparer.Instance));
                targets.Add(property);
            }
    }

    internal bool IsAuthoredTargetActive(AuthoredCssDeclaration declaration, IStyleProperty property) =>
        !_suppressedShorthandTargets.TryGetValue(declaration, out var targets) || !targets.Contains(property);

    /// <summary>Sets or replaces this property's inline declaration.</summary>
    /// <param name="property">The registered property.</param>
    /// <param name="value">A typed value or CSS-wide keyword.</param>
    /// <param name="important">Whether the declaration has important cascade priority.</param>
    /// <exception cref="ArgumentNullException"><paramref name="property"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The value is invalid for <paramref name="property"/>.</exception>
    public void Set<T>(StyleProperty<T> property, StyleValue<T> value, bool important = false)
    {
        _verify?.Invoke();
        var declaration = new StyleDeclaration<T>(property, value, important);
        if (ReferenceEquals(property, StyleProperties.BorderRadius))
        {
            StyleValue<double> radiusValue = (StyleValue<double>)(object)declaration.Value;
            StyleDeclaration<double>[] cornerDeclarations = StyleProperties.BorderRadiusCorners
                .Select(corner => new StyleDeclaration<double>(corner, radiusValue, important)).ToArray();
            foreach (StyleProperty<double> corner in StyleProperties.BorderRadiusCorners)
            {
                SuppressShorthandTarget(corner);
                RemoveDeclarationsFor(corner);
            }
            RemoveDeclarationsFor(StyleProperties.BorderRadius);
            _declarations.AddRange(cornerDeclarations);
            _changed?.Invoke();
            return;
        }
        SuppressShorthandTarget(property);
        RemoveDeclarationsFor(property);
        _declarations.Add(declaration);
        _changed?.Invoke();
    }

    private int RemoveDeclarationsFor<T>(StyleProperty<T> property) =>
        _declarations.RemoveAll(x => x is IStyleDeclaration old && ReferenceEquals(old.PropertyUntyped, property) ||
            x is AuthoredCssDeclaration authored && authored.Kind == AuthoredCssDeclarationKind.DeferredLonghand &&
            (authored.TargetProperty is { } target ? ReferenceEquals(target, property) : authored.Key == property.Name));

    /// <summary>Sets or replaces a gap, padding or margin declaration using pixels, em, rem or margin-only auto.</summary>
    /// <param name="property">One of the registered gap, padding or margin properties.</param>
    /// <param name="value">The spacing length. Negative values are valid for margins only.</param>
    /// <param name="important">Whether the declaration has important cascade priority.</param>
    /// <exception cref="ArgumentOutOfRangeException">The length is invalid for the property.</exception>
    public void SetSpacing(StyleProperty<double> property, LayoutLength value, bool important = false)
    {
        _verify?.Invoke();
        var declaration = new SpacingDeclaration(property, value, important);
        SuppressShorthandTarget(property);
        RemoveDeclarationsFor(property);
        _declarations.Add(declaration);
        _changed?.Invoke();
    }

    /// <summary>Sets spacing from signed pixels, em or rem; negative values are valid for margins only.</summary>
    /// <param name="property">One of the registered gap, padding or margin properties.</param>
    /// <param name="unit">Pixels, em or rem.</param>
    /// <param name="value">The finite length. It may be negative for a margin.</param>
    /// <param name="important">Whether the declaration has important cascade priority.</param>
    /// <exception cref="ArgumentOutOfRangeException">The unit or value is invalid for the property.</exception>
    public void SetSpacing(StyleProperty<double> property, LayoutLengthKind unit, double value, bool important = false) =>
        SetSpacing(property, LayoutLength.Spacing(unit, value), important);

    /// <summary>Removes this property's inline override, including an authored shorthand target when applicable.</summary>
    /// <param name="property">The registered property to clear.</param>
    /// <returns>True when an override or active shorthand contribution was removed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="property"/> is null.</exception>
    public bool Clear<T>(StyleProperty<T> property)
    {
        _verify?.Invoke();
        ArgumentNullException.ThrowIfNull(property);
        bool isRadiusShorthand = ReferenceEquals(property, StyleProperties.BorderRadius);
        int removedCount = RemoveDeclarationsAndSuppression(property);
        if (isRadiusShorthand)
            foreach (StyleProperty<double> corner in StyleProperties.BorderRadiusCorners)
                removedCount += RemoveDeclarationsAndSuppression(corner);
        var removed = removedCount > 0;
        if (removed) _changed?.Invoke();
        return removed;
    }

    private int RemoveDeclarationsAndSuppression<T>(StyleProperty<T> property)
    {
        int removed = RemoveDeclarationsFor(property);
        bool suppressed = _declarations.OfType<AuthoredCssDeclaration>().Any(authored =>
            authored.Kind == AuthoredCssDeclarationKind.DeferredShorthand &&
            authored.ShorthandTargets?.Any(target => ReferenceEquals(target.Property, property)) == true &&
            IsAuthoredTargetActive(authored, property));
        SuppressShorthandTarget(property);
        return removed + (suppressed ? 1 : 0);
    }
}

/// <summary>Stores imperative local values for one element.</summary>
/// <remarks>A local value outranks style-sheet and inline declarations. Clearing it allows the remaining cascade to resolve the property again.</remarks>
public sealed class LocalStyle
{
    private readonly Dictionary<IStyleProperty, (object? Value, long Order)> _values = new(ReferenceEqualityComparer.Instance);
    private long _revision;
    private Action? _changed;
    private Action? _verify;
    private Action<IStyleProperty, bool, object?, bool, object?>? _valueChanged;
    private Action<LocalStyleMutation, bool>? _mutationChanged;
    private bool _allowsLegacyLabelFontFamily;
    internal void SetOwner(Action? changed, Action? verify,
        Action<IStyleProperty, bool, object?, bool, object?>? valueChanged = null, bool allowsLegacyLabelFontFamily = false,
        Action<LocalStyleMutation, bool>? mutationChanged = null)
    { _changed = changed; _verify = verify; _valueChanged = valueChanged; _allowsLegacyLabelFontFamily = allowsLegacyLabelFontFamily; _mutationChanged = mutationChanged; }
    internal long Revision { get { _verify?.Invoke(); return _revision; } }
    internal int ValueCount
    {
        get
        {
            _verify?.Invoke();
            return _values.Count;
        }
    }
    internal IEnumerable<(IStyleProperty Key, object? Value, long Order)> Entries
    {
        get
        {
            _verify?.Invoke();
            foreach (var pair in _values) yield return (pair.Key, pair.Value.Value, pair.Value.Order);
        }
    }
    /// <summary>Gets a value stored locally without resolving inherited or authored styles.</summary>
    /// <param name="property">The registered property.</param>
    /// <param name="value">Receives the local value, or the default value when none is stored.</param>
    /// <returns>True when this element has a local value for the property.</returns>
    public bool TryGet<T>(StyleProperty<T> property, out T value)
    {
        _verify?.Invoke();
        if (ReferenceEquals(property, StyleProperties.BorderRadius) && TryGetUniformBorderRadius(out double uniformRadius, out _))
        { value = (T)(object)uniformRadius; return true; }
        if (_values.TryGetValue(property, out var entry))
        {
            if (property is StyleProperty<double> && entry.Value is LayoutLength)
            {
                value = default!;
                return false;
            }
            value = (T)entry.Value!;
            return true;
        }
        value = default!; return false;
    }
    /// <summary>Gets a locally stored length for a gap, padding or margin property.</summary>
    public bool TryGetSpacing(StyleProperty<double> property, out LayoutLength value)
    {
        _verify?.Invoke();
        if (LayoutProperties.IsSpacingProperty(property) && _values.TryGetValue(property, out var entry) && entry.Value is LayoutLength length)
        { value = length; return true; }
        value = default;
        return false;
    }
    internal bool TryGetUntyped(IStyleProperty property, out object? value)
    {
        _verify?.Invoke();
        if (ReferenceEquals(property, StyleProperties.BorderRadius) && TryGetUniformBorderRadius(out double uniformRadius, out _))
        { value = uniformRadius; return true; }
        if (_values.TryGetValue(property, out var entry)) { value = entry.Value; return true; }
        value = null; return false;
    }
    internal bool TryGetEntry(IStyleProperty property, out object? value, out long order)
    {
        _verify?.Invoke();
        if (ReferenceEquals(property, StyleProperties.BorderRadius) && TryGetUniformBorderRadius(out double uniformRadius, out long uniformOrder))
        { value = uniformRadius; order = uniformOrder; return true; }
        if (_values.TryGetValue(property, out var entry)) { value = entry.Value; order = entry.Order; return true; }
        value = null; order = 0; return false;
    }
    /// <summary>Stores an imperative local value for this property.</summary>
    /// <param name="property">The registered property.</param>
    /// <param name="value">The value to store.</param>
    /// <exception cref="ArgumentNullException"><paramref name="property"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The value fails the property's validation predicate.</exception>
    public void Set<T>(StyleProperty<T> property, T value)
    {
        _verify?.Invoke();
        ArgumentNullException.ThrowIfNull(property);
        if (!((IStyleProperty)property).IsValidBoxed(value)) throw new ArgumentOutOfRangeException(nameof(value), $"Invalid value for {property.Name}.");
        if (ReferenceEquals(property, StyleProperties.BorderRadius))
        {
            SetBorderRadiusCorners((double)(object)value!, notify: true);
            return;
        }
        SetValue(property, value, notify: true);
    }

    /// <summary>Stores a local spacing length under its existing gap, padding or margin property.</summary>
    /// <param name="property">One of the registered gap, padding or margin properties.</param>
    /// <param name="value">The spacing length. Negative values are valid for margins only.</param>
    /// <exception cref="ArgumentNullException"><paramref name="property"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The length is invalid for the property.</exception>
    public void SetSpacing(StyleProperty<double> property, LayoutLength value)
    {
        _verify?.Invoke();
        ArgumentNullException.ThrowIfNull(property);
        if (!LayoutProperties.IsValidSpacingValue(property, value))
            throw new ArgumentOutOfRangeException(nameof(value), $"Invalid spacing value for {property.Name}.");
        SetUntypedValue(property, value, notify: true);
    }

    /// <summary>Stores spacing from signed pixels, em or rem; negative values are valid for margins only.</summary>
    /// <param name="property">One of the registered gap, padding or margin properties.</param>
    /// <param name="unit">Pixels, em or rem.</param>
    /// <param name="value">The finite length. It may be negative for a margin.</param>
    /// <exception cref="ArgumentOutOfRangeException">The unit or value is invalid for the property.</exception>
    public void SetSpacing(StyleProperty<double> property, LayoutLengthKind unit, double value) =>
        SetSpacing(property, LayoutLength.Spacing(unit, value));

    internal void SetLegacyLabelFontFamily(StyleProperty<string?> property, string value)
    {
        _verify?.Invoke();
        ArgumentNullException.ThrowIfNull(property);
        ArgumentNullException.ThrowIfNull(value);
        if (!_allowsLegacyLabelFontFamily || !ReferenceEquals(property, StyleProperties.FontFamily))
            throw new ArgumentException("The legacy Label font-family operation only accepts the shared font-family property.", nameof(property));
        SetValue(property, value, notify: true);
    }

    private void SetValue<T>(StyleProperty<T> property, T value, bool notify)
        => SetUntypedValue(property, value, notify);

    private void SetUntypedValue(IStyleProperty property, object? value, bool notify)
    {
        long beforeRevision = _revision;
        long afterRevision = unchecked(beforeRevision + 1);
        _revision = afterRevision;
        bool hadOldValue = _values.TryGetValue(property, out var oldEntry);
        _values[property] = (value, afterRevision);
        _valueChanged?.Invoke(property, hadOldValue, oldEntry.Value, true, value);
        _mutationChanged?.Invoke(new(property, hadOldValue, oldEntry.Value, true, value, beforeRevision, afterRevision), notify);
        if (notify) _changed?.Invoke();
    }
    internal void SetWithoutNotification<T>(StyleProperty<T> property, T value)
    {
        _verify?.Invoke();
        ArgumentNullException.ThrowIfNull(property);
        if (!((IStyleProperty)property).IsValidBoxed(value)) throw new ArgumentOutOfRangeException(nameof(value), $"Invalid value for {property.Name}.");
        if (ReferenceEquals(property, StyleProperties.BorderRadius))
        {
            SetBorderRadiusCorners((double)(object)value!, notify: false);
            return;
        }
        SetValue(property, value, notify: false);
    }

    private void SetBorderRadiusCorners(double radius, bool notify)
    {
        foreach (StyleProperty<double> corner in StyleProperties.BorderRadiusCorners)
            SetValue(corner, radius, notify: false);
        if (notify) _changed?.Invoke();
    }

    private bool TryGetUniformBorderRadius(out double radius, out long order)
    {
        radius = 0;
        order = 0;
        bool hasFirst = false;
        foreach (StyleProperty<double> corner in StyleProperties.BorderRadiusCorners)
        {
            if (!_values.TryGetValue(corner, out var entry)) return false;
            double cornerRadius = (double)entry.Value!;
            if (!hasFirst)
            {
                radius = cornerRadius;
                hasFirst = true;
            }
            else if (cornerRadius != radius)
                return false;
            order = Math.Max(order, entry.Order);
        }
        return hasFirst;
    }
    /// <summary>Removes a local value so style resolution can use the remaining cascade.</summary>
    /// <param name="property">The registered property to clear.</param>
    /// <returns>True when a local value was removed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="property"/> is null.</exception>
    public bool Clear<T>(StyleProperty<T> property)
    {
        _verify?.Invoke();
        ArgumentNullException.ThrowIfNull(property);
        if (ReferenceEquals(property, StyleProperties.BorderRadius))
        {
            bool anyRemoved = false;
            foreach (StyleProperty<double> corner in StyleProperties.BorderRadiusCorners)
                anyRemoved |= ClearValue(corner, notify: false);
            if (anyRemoved) _changed?.Invoke();
            return anyRemoved;
        }
        bool removed = ClearValue(property, notify: true);
        return removed;
    }

    private bool ClearValue(IStyleProperty property, bool notify)
    {
        bool removed = _values.Remove(property, out var oldEntry);
        if (removed)
        {
            long beforeRevision = _revision;
            long afterRevision = unchecked(beforeRevision + 1);
            _revision = afterRevision;
            _valueChanged?.Invoke(property, true, oldEntry.Value, false, null);
            _mutationChanged?.Invoke(new(property, true, oldEntry.Value, false, null, beforeRevision, afterRevision), notify);
            if (notify) _changed?.Invoke();
        }
        return removed;
    }
}

internal readonly record struct LocalStyleMutation(IStyleProperty Property, bool HadOldValue, object? OldValue,
    bool HasNewValue, object? NewValue, long BeforeRevision, long AfterRevision);
