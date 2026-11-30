using System.Collections.ObjectModel;
using Gubb.Hosting;
using Gubb.Drawing;

namespace Gubb.Styling;

public enum ControlAppearance { Auto, None }
public enum VisibilityMode { Visible, Hidden }
public enum BorderRadiusTransitionKind { Default = 0, None = 1, Linear = 2, Ease = 3, EaseOut = 4 }
internal enum TransitionEasing { Linear, Ease, EaseOut }
public enum ThemeAppearance { Unspecified, Light, Dark }

/// <summary>Transition metadata for the currently supported border-radius and background-colour properties.</summary>
public readonly record struct BorderRadiusTransition
{
    public BorderRadiusTransitionKind Kind { get; }
    public double DurationSeconds { get; }
    private bool IsBackgroundColor { get; }
    internal TransitionEasing Easing => Kind switch
    {
        BorderRadiusTransitionKind.Ease => TransitionEasing.Ease,
        BorderRadiusTransitionKind.EaseOut => TransitionEasing.EaseOut,
        _ => TransitionEasing.Linear
    };
    internal bool IsTimed => Kind is BorderRadiusTransitionKind.Linear or BorderRadiusTransitionKind.Ease or BorderRadiusTransitionKind.EaseOut;
    internal bool TransitionsBackgroundColor => IsBackgroundColor;
    private BorderRadiusTransition(BorderRadiusTransitionKind kind, double durationSeconds, bool backgroundColor = false) =>
        (Kind, DurationSeconds, IsBackgroundColor) = (kind, durationSeconds, backgroundColor);
    public static BorderRadiusTransition Default { get; } = new(BorderRadiusTransitionKind.Default, 0);
    public static BorderRadiusTransition None { get; } = new(BorderRadiusTransitionKind.None, 0);
    public static BorderRadiusTransition Linear(double durationSeconds)
        => Create(durationSeconds, TransitionEasing.Linear, false);
    internal static BorderRadiusTransition Ease(double durationSeconds, bool backgroundColor = false)
        => Create(durationSeconds, TransitionEasing.Ease, backgroundColor);
    internal static BorderRadiusTransition EaseOut(double durationSeconds, bool backgroundColor = false)
        => Create(durationSeconds, TransitionEasing.EaseOut, backgroundColor);
    private static BorderRadiusTransition Create(double durationSeconds, TransitionEasing easing, bool backgroundColor)
    {
        if (!double.IsFinite(durationSeconds) || durationSeconds < 0) throw new ArgumentOutOfRangeException(nameof(durationSeconds));
        BorderRadiusTransitionKind kind = easing switch
        {
            TransitionEasing.Ease => BorderRadiusTransitionKind.Ease,
            TransitionEasing.EaseOut => BorderRadiusTransitionKind.EaseOut,
            _ => BorderRadiusTransitionKind.Linear
        };
        return new(kind, durationSeconds, backgroundColor);
    }
    internal static BorderRadiusTransition BackgroundColorLinear(double durationSeconds)
    {
        if (!double.IsFinite(durationSeconds) || durationSeconds < 0) throw new ArgumentOutOfRangeException(nameof(durationSeconds));
        return new(BorderRadiusTransitionKind.Linear, durationSeconds, backgroundColor: true);
    }
    internal static BorderRadiusTransition ParseCss(string value) => CssSelectedValueParser.ParseBorderRadiusTransition(value);
    internal string ToCssString() => Kind switch
    {
        BorderRadiusTransitionKind.None => "none",
        BorderRadiusTransitionKind.Linear or BorderRadiusTransitionKind.Ease or BorderRadiusTransitionKind.EaseOut =>
            $"{(IsBackgroundColor ? "background-color" : "border-radius")} {DurationSeconds.ToString("R", System.Globalization.CultureInfo.InvariantCulture)}s {Kind switch { BorderRadiusTransitionKind.Ease => "ease", BorderRadiusTransitionKind.EaseOut => "ease-out", _ => "linear" }}",
        _ => "initial"
    };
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

internal readonly record struct OutlineStyle(double Width, RgbColor Colour)
{
    public override string ToString() =>
        $"{Width.ToString("R", System.Globalization.CultureInfo.InvariantCulture)}px solid #{Colour.R:x2}{Colour.G:x2}{Colour.B:x2}";
}

public enum StyleEffect { None, Paint, Layout }
public enum StyleKeyword { Value, Initial, Inherit, Unset }

public readonly record struct StyleValue<T>(StyleKeyword Keyword, T Value)
{
    public static StyleValue<T> From(T value) => new(StyleKeyword.Value, value);
    public static StyleValue<T> Initial => new(StyleKeyword.Initial, default!);
    public static StyleValue<T> Inherit => new(StyleKeyword.Inherit, default!);
    public static StyleValue<T> Unset => new(StyleKeyword.Unset, default!);
}

public interface IStyleProperty
{
    object? InitialBoxed { get; }
    bool Inherited { get; }
    StyleEffect Effect { get; }
    bool IsValidBoxed(object? value);
    IEffectiveStyle MakeEffective(object? value, StyleSource source);
}

public interface IEffectiveStyle { object? ValueUntyped { get; } StyleSource Source { get; } }

public sealed class StyleProperty<T> : IStyleProperty
{
    public string Name { get; }
    private readonly Lazy<T>? _initialValue;
    private readonly T _fixedInitialValue;
    public T InitialValue => _initialValue is null ? _fixedInitialValue : _initialValue.Value;
    public bool Inherited { get; }
    public StyleEffect Effect { get; }
    public Func<T, bool> IsValid { get; }
    object? IStyleProperty.InitialBoxed => InitialValue;
    bool IStyleProperty.Inherited => Inherited;
    StyleEffect IStyleProperty.Effect => Effect;
    bool IStyleProperty.IsValidBoxed(object? value) => value is null
        ? default(T) is null && IsValid(default!)
        : value is T typed && IsValid(typed);
    IEffectiveStyle IStyleProperty.MakeEffective(object? value, StyleSource source) => new EffectiveStyle<T>((T)value!, source);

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

public static class StyleProperties
{
    public static StyleProperty<RgbColor> Color { get; } = new("color", new RgbColor(0, 0, 0), true, StyleEffect.Paint);
    public static StyleProperty<RgbColor> SliderTrackColor { get; } = StyleProperty<RgbColor>.WithInitialValueFactory("-gubb-slider-track-color", () => FrameworkStyleDefaults.SliderTrackColorValue, false, StyleEffect.Paint);
    public static StyleProperty<RgbColor> SliderFocusOutlineColor { get; } = StyleProperty<RgbColor>.WithInitialValueFactory("-gubb-slider-focus-outline-color", () => FrameworkStyleDefaults.SliderFocusOutlineColorValue, false, StyleEffect.Paint);
    internal static StyleProperty<bool> CompiledRangeFace { get; } = new("-gubb-compiled-range-face", false, false, StyleEffect.Paint);
    internal static StyleProperty<CssVerticalGradient?> RangeThumbImage { get; } = new("-gubb-range-thumb-image", null, false, StyleEffect.Paint);
    internal static StyleProperty<RgbColor> SliderTrackTopEdgeColor { get; } = new("-gubb-slider-track-top-edge-color", RgbColor.White, false, StyleEffect.Paint);
    internal static StyleProperty<RgbColor> SliderTrackBottomEdgeColor { get; } = new("-gubb-slider-track-bottom-edge-color", RgbColor.White, false, StyleEffect.Paint);
    internal static StyleProperty<RgbColor?> ChoiceFaceColor { get; } = new("-gubb-choice-face-color", null, false, StyleEffect.Paint);
    internal static StyleProperty<RgbColor?> ChoiceEdgeColor { get; } = new("-gubb-choice-edge-color", null, false, StyleEffect.Paint);
    internal static StyleProperty<RgbColor?> ChoiceFarEdgeColor { get; } = new("-gubb-choice-far-edge-color", null, false, StyleEffect.Paint);
    internal static StyleProperty<RgbColor?> ChoiceMarkColor { get; } = new("-gubb-choice-mark-color", null, false, StyleEffect.Paint);
    internal static StyleProperty<RgbColor?> MenuCheckColor { get; } = new("-gubb-menu-check-color", null, false, StyleEffect.Paint);
    internal static StyleProperty<bool> TextEditorScrollBarFace { get; } = new("-gubb-text-editor-scrollbar-face", false, false, StyleEffect.Paint);
    internal static StyleProperty<CssVerticalGradient?> TextEditorScrollBarThumbImage { get; } = new("-gubb-text-editor-scrollbar-thumb-image", null, false, StyleEffect.Paint);
    internal static StyleProperty<double?> ScrollBarThumbWidth { get; } = new("-gubb-scrollbar-thumb-width", null, false, StyleEffect.Paint,
        value => value is null || double.IsFinite(value.Value) && value.Value >= 0);
    internal static StyleProperty<double?> ScrollBarThumbRadius { get; } = new("-gubb-scrollbar-thumb-radius", null, false, StyleEffect.Paint,
        value => value is null || double.IsFinite(value.Value) && value.Value >= 0);
    internal static StyleProperty<RgbColor?> ScrollBarThumbColor { get; } = new("-gubb-scrollbar-thumb-color", null, false, StyleEffect.Paint);
    internal static StyleProperty<RgbaColor?> ScrollBarTrackColor { get; } = new("-gubb-scrollbar-track-color", null, false, StyleEffect.Paint);
    public static StyleProperty<RgbColor> TextEditorFrameColor { get; } = StyleProperty<RgbColor>.WithInitialValueFactory("-gubb-text-editor-frame-color", () => FrameworkStyleDefaults.TextEditorFrameColorValue, false, StyleEffect.Paint);
    public static StyleProperty<RgbColor> TextEditorFocusFrameColor { get; } = StyleProperty<RgbColor>.WithInitialValueFactory("-gubb-text-editor-focus-frame-color", () => FrameworkStyleDefaults.TextEditorFocusFrameColorValue, false, StyleEffect.Paint);
    internal static StyleProperty<RgbColor?> TextEditorFarEdgeColor { get; } = new("-gubb-text-editor-far-edge-color", null, false, StyleEffect.Paint);
    internal static StyleProperty<RgbColor?> FileChooserRowFarEdgeColor { get; } = new("-gubb-file-chooser-row-far-edge-color", null, false, StyleEffect.Paint);
    public static StyleProperty<RgbColor> TextEditorSelectionBackgroundColor { get; } = StyleProperty<RgbColor>.WithInitialValueFactory("-gubb-text-editor-selection-background-color", () => FrameworkStyleDefaults.TextEditorSelectionBackgroundColorValue, false, StyleEffect.Paint);
    public static StyleProperty<RgbColor?> TreeViewBranchLineColor { get; } = new("-gubb-tree-view-branch-line-color", null, false, StyleEffect.Paint);
    public static StyleProperty<double> TreeViewBranchLineWidth { get; } = new("-gubb-tree-view-branch-line-width", 1d, false, StyleEffect.Paint,
        value => double.IsFinite(value) && value >= 0);
    public static StyleProperty<RgbColor?> TreeViewBranchHaloColor { get; } = new("-gubb-tree-view-branch-halo-color", null, false, StyleEffect.Paint);
    public static StyleProperty<RgbaColor?> BackgroundColor { get; } = new("background-color", null, false, StyleEffect.Paint);
    public static StyleProperty<CssVerticalGradient?> BackgroundImage { get; } = new("background-image", null, false, StyleEffect.Paint);
    internal static StyleProperty<bool> CompiledButtonFace { get; } = new("-gubb-button-face", false, false, StyleEffect.Paint);
    internal static StyleProperty<string?> CaptionCloseArtwork { get; } = new("-gubb-caption-close-artwork", null, false, StyleEffect.Paint,
        value => value is null or "none" or "xp-blue");
    internal static StyleProperty<string?> CaptionFrameArtwork { get; } = new("-gubb-caption-frame-artwork", null, false, StyleEffect.Paint,
        value => value is null or "none" or "xp-blue");
    internal static StyleProperty<CaptionLayout> CaptionLayout { get; } = new("-gubb-caption-layout", global::Gubb.Hosting.CaptionLayout.Ordinary, false, StyleEffect.Paint, Enum.IsDefined);
    public static StyleProperty<double> BorderRadius { get; } = new("border-radius", 0d, false, StyleEffect.Paint,
        value => double.IsFinite(value) && value >= 0);
    public static StyleProperty<BorderRadiusTransition> Transition { get; } = new("transition", BorderRadiusTransition.Default, false, StyleEffect.None,
        value => value.Kind is BorderRadiusTransitionKind.Default or BorderRadiusTransitionKind.None ||
            value.IsTimed && double.IsFinite(value.DurationSeconds) && value.DurationSeconds >= 0);
    internal static StyleProperty<BackgroundColorKeyframeAnimation?> BackgroundAnimation { get; } =
        new("-gubb-background-animation", null, false, StyleEffect.Paint);
    public static StyleProperty<InsetBoxShadow?> BoxShadow { get; } = new("box-shadow", null, false, StyleEffect.Paint);
    internal static StyleProperty<OutlineStyle?> Outline { get; } = new("outline", null, false, StyleEffect.Paint,
        value => value is null || double.IsFinite(value.Value.Width) && value.Value.Width >= 0);
    internal static StyleProperty<double> OutlineOffset { get; } = new("outline-offset", 0d, false, StyleEffect.Paint,
        double.IsFinite);
    public static StyleProperty<string?> FontFamily { get; } = new("font-family", null, true, StyleEffect.Layout,
        FontFamilyList.IsValid);
    public static StyleProperty<TextAlignment> TextAlign { get; } = new("text-align", TextAlignment.Left, true, StyleEffect.Layout, Enum.IsDefined);
    public static StyleProperty<OverflowWrapMode> OverflowWrap { get; } = new("overflow-wrap", OverflowWrapMode.Normal, true, StyleEffect.Layout, Enum.IsDefined);
    public static StyleProperty<WhiteSpaceMode> WhiteSpace { get; } = new("white-space", WhiteSpaceMode.Normal, true, StyleEffect.Layout, Enum.IsDefined);
    public static StyleProperty<VisibilityMode> Visibility { get; } = new("visibility", VisibilityMode.Visible, true, StyleEffect.Layout, Enum.IsDefined);
    public static StyleProperty<ControlAppearance> Appearance { get; } = new("appearance", ControlAppearance.Auto, false, StyleEffect.Layout, Enum.IsDefined);
    public static StyleProperty<double> FontSize { get; } = new("font-size", 16d, true, StyleEffect.Layout,
        value => double.IsFinite(value) && value > 0);
    public static StyleProperty<FontWeight> FontWeight { get; } = new("font-weight", global::Gubb.Styling.FontWeight.Normal, true, StyleEffect.Layout, Enum.IsDefined);
}

public enum StyleOrigin { Initial, Framework, Author, Inline, Local, Inherited, Theme, Transition }
public readonly record struct StyleSource(StyleOrigin Origin, string? Selector = null, int RuleOrder = -1, int DeclarationOrder = -1, Gubb.Ui.UiElement? InheritedFrom = null);
public readonly record struct EffectiveStyle<T>(T Value, StyleSource Source) : IEffectiveStyle
{
    object? IEffectiveStyle.ValueUntyped => Value;
}

public interface IStyleDeclaration
{
    IStyleProperty PropertyUntyped { get; }
    object? ValueUntyped { get; }
    StyleKeyword Keyword { get; }
    bool Important { get; }
}

internal interface IRawStyleDeclaration
{
    object? RawValueUntyped { get; }
}

public enum AuthoredCssDeclarationKind { CustomProperty, DeferredLonghand, DeferredShorthand }
public sealed record StyleResolutionDiagnostic(Gubb.Ui.UiElement Element, string PropertyName, string DeclarationIdentity,
    string Reason, string? File, int? Line, int? Column);

internal readonly record struct AuthoredCssShorthandTarget(string Key, IStyleProperty Property,
    Func<Gubb.Compilation.CompiledValue, object?> Decode);

/// <summary>Read-only authored CSS retained for inspection while its value is resolved at runtime.</summary>
public sealed class AuthoredCssDeclaration
{
    public string Key { get; }
    public string Value { get; }
    public bool Important { get; }
    public AuthoredCssDeclarationKind Kind { get; }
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

public sealed class StyleDeclaration<T> : IStyleDeclaration, IRawStyleDeclaration
{
    public StyleProperty<T> Property { get; }
    private readonly StyleValue<T> _rawValue;
    public StyleValue<T> Value => IsBackgroundTransition(_rawValue.Value)
        ? new StyleValue<T>(_rawValue.Keyword, (T)(object)BorderRadiusTransition.None)
        : _rawValue;
    public bool Important { get; }
    IStyleProperty IStyleDeclaration.PropertyUntyped => Property;
    object? IStyleDeclaration.ValueUntyped => Value.Value;
    StyleKeyword IStyleDeclaration.Keyword => Value.Keyword;
    object? IRawStyleDeclaration.RawValueUntyped => _rawValue.Value;

    public StyleDeclaration(StyleProperty<T> property, StyleValue<T> value, bool important = false)
    {
        Property = property ?? throw new ArgumentNullException(nameof(property));
        if (!Enum.IsDefined(value.Keyword)) throw new ArgumentOutOfRangeException(nameof(value), "Unknown style keyword.");
        if (value.Keyword == StyleKeyword.Value && !property.IsValid(value.Value))
            throw new ArgumentOutOfRangeException(nameof(value), $"Invalid value for {property.Name}.");
        _rawValue = value;
        Important = important;
    }

    private static bool IsBackgroundTransition(T value) => typeof(T) == typeof(BorderRadiusTransition) &&
        value is BorderRadiusTransition transition && transition.TransitionsBackgroundColor;
}

public sealed class StyleRule
{
    private readonly ReadOnlyCollection<object> _declarations;
    public string SelectorText { get; }
    public Selector Selector { get; }
    public IReadOnlyList<object> Declarations => _declarations;
    public double? MinWidth { get; }
    public IReadOnlyList<ViewportRange>? ViewportRanges { get; }

    public StyleRule(string selector, params object[] declarations) : this(selector, null, declarations) { }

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

    public static StyleRule ForViewport(string selector, IReadOnlyList<ViewportRange> ranges, params object[] declarations)
    {
        ArgumentNullException.ThrowIfNull(selector);
        return new StyleRule(selector, Selector.Parse(selector), declarations, ranges);
    }

    internal static StyleRule ForViewport(string selectorText, Selector selector, IEnumerable<object> declarations, IReadOnlyList<ViewportRange> ranges) =>
        new(selectorText, selector, declarations, ranges);

    private static ReadOnlyCollection<object> CreateDeclarations(object[] declarations)
    {
        if (declarations is null || declarations.Any(x => x is not IStyleDeclaration and not AuthoredCssDeclaration))
            throw new ArgumentException("Rules accept supported typed or compiled authored style declarations.", nameof(declarations));
        return Array.AsReadOnly(declarations.ToArray());
    }
}

/// <summary>An inclusive viewport width and height range; null bounds are unbounded.</summary>
public readonly record struct ViewportRange
{
    public double? MinWidth { get; }
    public double? MaxWidth { get; }
    public double? MinHeight { get; }
    public double? MaxHeight { get; }

    public ViewportRange(double? minWidth = null, double? maxWidth = null, double? minHeight = null, double? maxHeight = null)
    {
        ValidateBound(minWidth, nameof(minWidth)); ValidateBound(maxWidth, nameof(maxWidth));
        ValidateBound(minHeight, nameof(minHeight)); ValidateBound(maxHeight, nameof(maxHeight));
        if (minWidth is null && maxWidth is null && minHeight is null && maxHeight is null)
            throw new ArgumentException("A viewport range must contain at least one bound.");
        MinWidth = minWidth; MaxWidth = maxWidth; MinHeight = minHeight; MaxHeight = maxHeight;
    }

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
public sealed class StyleSheet
{
    private readonly ReadOnlyCollection<StyleRule> _rules;
    public IReadOnlyList<StyleRule> Rules => _rules;
    public ThemeAppearance ThemeAppearance { get; }
    public StyleSheet(IEnumerable<StyleRule> rules)
        : this(rules, Gubb.Styling.ThemeAppearance.Unspecified)
    {
    }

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

public sealed class InlineStyle
{
    private readonly List<object> _declarations = [];
    private readonly Dictionary<AuthoredCssDeclaration, HashSet<IStyleProperty>> _suppressedShorthandTargets = new(ReferenceEqualityComparer.Instance);
    private Action? _changed;
    private Action? _verify;
    public IReadOnlyList<object> Declarations { get { _verify?.Invoke(); return Array.AsReadOnly(_declarations.ToArray()); } }
    public IReadOnlyList<AuthoredCssDeclaration> AuthoredCssDeclarations
    {
        get { _verify?.Invoke(); return Array.AsReadOnly(_declarations.OfType<AuthoredCssDeclaration>().ToArray()); }
    }
    internal IEnumerable<IStyleDeclaration> TypedDeclarations
    {
        get
        {
            _verify?.Invoke();
            foreach (var declaration in _declarations)
                if (declaration is IStyleDeclaration typed) yield return typed;
        }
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

    internal void AddTypedFromCompiled(IStyleDeclaration declaration)
    {
        _verify?.Invoke();
        ArgumentNullException.ThrowIfNull(declaration);
        _declarations.Add(declaration);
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

    public void Set<T>(StyleProperty<T> property, StyleValue<T> value, bool important = false)
    {
        _verify?.Invoke();
        var declaration = new StyleDeclaration<T>(property, value, important);
        SuppressShorthandTarget(property);
        _declarations.RemoveAll(x => x is IStyleDeclaration old && ReferenceEquals(old.PropertyUntyped, property) ||
            x is AuthoredCssDeclaration authored && authored.Kind == AuthoredCssDeclarationKind.DeferredLonghand &&
            (authored.TargetProperty is { } target ? ReferenceEquals(target, property) : authored.Key == property.Name));
        _declarations.Add(declaration);
        _changed?.Invoke();
    }

    public bool Clear<T>(StyleProperty<T> property)
    {
        _verify?.Invoke();
        ArgumentNullException.ThrowIfNull(property);
        var removed = _declarations.RemoveAll(x => x is IStyleDeclaration declaration && ReferenceEquals(declaration.PropertyUntyped, property) ||
            x is AuthoredCssDeclaration authored && authored.Kind == AuthoredCssDeclarationKind.DeferredLonghand &&
            (authored.TargetProperty is { } target ? ReferenceEquals(target, property) : authored.Key == property.Name)) > 0;
        bool suppressed = _declarations.OfType<AuthoredCssDeclaration>().Any(authored =>
            authored.Kind == AuthoredCssDeclarationKind.DeferredShorthand &&
            authored.ShorthandTargets?.Any(target => ReferenceEquals(target.Property, property)) == true &&
            IsAuthoredTargetActive(authored, property));
        SuppressShorthandTarget(property);
        removed |= suppressed;
        if (removed) _changed?.Invoke();
        return removed;
    }
}

public sealed class LocalStyle
{
    private readonly Dictionary<IStyleProperty, (object? Value, long Order)> _values = new(ReferenceEqualityComparer.Instance);
    private long _declarationOrder;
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
    internal IEnumerable<(IStyleProperty Key, object? Value, long Order)> Entries
    {
        get
        {
            _verify?.Invoke();
            foreach (var pair in _values) yield return (pair.Key, pair.Value.Value, pair.Value.Order);
        }
    }
    public bool TryGet<T>(StyleProperty<T> property, out T value)
    {
        _verify?.Invoke();
        if (_values.TryGetValue(property, out var entry)) { value = (T)entry.Value!; return true; }
        value = default!; return false;
    }
    internal bool TryGetUntyped(IStyleProperty property, out object? value)
    {
        _verify?.Invoke();
        if (_values.TryGetValue(property, out var entry)) { value = entry.Value; return true; }
        value = null; return false;
    }
    internal bool TryGetEntry(IStyleProperty property, out object? value, out long order)
    {
        _verify?.Invoke();
        if (_values.TryGetValue(property, out var entry)) { value = entry.Value; order = entry.Order; return true; }
        value = null; order = 0; return false;
    }
    public void Set<T>(StyleProperty<T> property, T value)
    {
        _verify?.Invoke();
        ArgumentNullException.ThrowIfNull(property);
        if (!((IStyleProperty)property).IsValidBoxed(value)) throw new ArgumentOutOfRangeException(nameof(value), $"Invalid value for {property.Name}.");
        SetValue(property, value, notify: true);
    }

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
    {
        long beforeRevision = _revision;
        _revision = unchecked(beforeRevision + 1);
        bool hadOldValue = _values.TryGetValue(property, out var oldEntry);
        _values[property] = (value, ++_declarationOrder);
        _valueChanged?.Invoke(property, hadOldValue, oldEntry.Value, true, value);
        _mutationChanged?.Invoke(new(property, hadOldValue, oldEntry.Value, true, value, beforeRevision, _revision), notify);
        if (notify) _changed?.Invoke();
    }
    internal void SetWithoutNotification<T>(StyleProperty<T> property, T value)
    {
        _verify?.Invoke();
        ArgumentNullException.ThrowIfNull(property);
        if (!((IStyleProperty)property).IsValidBoxed(value)) throw new ArgumentOutOfRangeException(nameof(value), $"Invalid value for {property.Name}.");
        long beforeRevision = _revision;
        _revision = unchecked(beforeRevision + 1);
        bool hadOldValue = _values.TryGetValue(property, out var oldEntry);
        _values[property] = (value, ++_declarationOrder);
        _valueChanged?.Invoke(property, hadOldValue, oldEntry.Value, true, value);
        _mutationChanged?.Invoke(new(property, hadOldValue, oldEntry.Value, true, value, beforeRevision, _revision), false);
    }
    public bool Clear<T>(StyleProperty<T> property)
    {
        _verify?.Invoke();
        ArgumentNullException.ThrowIfNull(property);
        bool removed = _values.Remove(property, out var oldEntry);
        if (removed)
        {
            long beforeRevision = _revision;
            _revision = unchecked(beforeRevision + 1);
            _valueChanged?.Invoke(property, true, oldEntry.Value, false, null);
            _mutationChanged?.Invoke(new(property, true, oldEntry.Value, false, null, beforeRevision, _revision), true);
            _changed?.Invoke();
        }
        return removed;
    }
}

internal readonly record struct LocalStyleMutation(IStyleProperty Property, bool HadOldValue, object? OldValue,
    bool HasNewValue, object? NewValue, long BeforeRevision, long AfterRevision);
