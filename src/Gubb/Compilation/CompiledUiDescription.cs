using System.Globalization;
using System.Collections.ObjectModel;
using System.Text;
using System.Text.Json;
using Gubb.Assets;
using Calendar = Gubb.Controls.Calendar;
using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Compilation;

/// <summary>The storage type used for a compiled property or style value.</summary>
public enum CompiledValueKind : byte
{
    /// <summary>A UTF-8 string.</summary>
    String = 1,
    /// <summary>A Boolean value.</summary>
    Boolean = 2,
    /// <summary>A double-precision number.</summary>
    Number = 3,
    /// <summary>An opaque RGB colour.</summary>
    RgbColor = 4,
    /// <summary>An optional opaque RGB colour.</summary>
    NullableRgbColor = 5,
    /// <summary>A logical layout length, including its unit.</summary>
    LayoutLength = 6,
    /// <summary>An optional RGBA colour.</summary>
    NullableRgbaColor = 7,
    /// <summary>A decimal value.</summary>
    Decimal = 8
}

/// <summary>A value in the compiler's small, explicit property type system.</summary>
/// <param name="Kind">The encoded value type.</param>
/// <param name="Value">The boxed value matching <paramref name="Kind"/>.</param>
public readonly record struct CompiledValue(CompiledValueKind Kind, object? Value)
{
    /// <summary>Wraps a non-null string as a compiled string value.</summary>
    /// <param name="value">The string to encode.</param>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    public static CompiledValue From(string value) => new(CompiledValueKind.String, value ?? throw new ArgumentNullException(nameof(value)));
    /// <summary>Wraps a Boolean as a compiled Boolean value.</summary>
    public static CompiledValue From(bool value) => new(CompiledValueKind.Boolean, value);
    /// <summary>Wraps a double as a compiled numeric value.</summary>
    /// <remarks>Property- or style-specific validation runs when the value is applied.</remarks>
    public static CompiledValue From(double value) => new(CompiledValueKind.Number, value);
    /// <summary>Wraps a decimal as a compiled decimal value.</summary>
    public static CompiledValue FromDecimal(decimal value) => new(CompiledValueKind.Decimal, value);
    /// <summary>Wraps an opaque RGB colour.</summary>
    public static CompiledValue From(RgbColor value) => new(CompiledValueKind.RgbColor, value);
    /// <summary>Wraps an optional opaque RGB colour.</summary>
    /// <remarks>A null colour is encoded as a value, distinct from omitting the property.</remarks>
    public static CompiledValue From(RgbColor? value) => new(CompiledValueKind.NullableRgbColor, value);
    /// <summary>Wraps an optional RGBA colour.</summary>
    public static CompiledValue From(RgbaColor? value) => new(CompiledValueKind.NullableRgbaColor, value);
    /// <summary>Wraps a logical layout length.</summary>
    public static CompiledValue From(LayoutLength value) => new(CompiledValueKind.LayoutLength, value);
}

/// <summary>A kind-specific initial value, encoded using CompiledValue's fixed types.</summary>
/// <param name="Key">The registered property key.</param>
/// <param name="Value">The property's typed value.</param>
public sealed record CompiledPropertyValue(string Key, CompiledValue Value)
{
    /// <summary>Gets the non-blank property key used by the element-kind registry.</summary>
    public string Key { get; } = string.IsNullOrWhiteSpace(Key) ? throw new ArgumentException("A property key is required.", nameof(Key)) : Key;
}

/// <summary>How the loader resolves a compiled style declaration.</summary>
public enum CompiledStyleDeclarationKind : byte
{
    /// <summary>A typed property registered for an element kind.</summary>
    Typed = 1,
    /// <summary>An authored custom property retained for cascade resolution.</summary>
    CustomProperty = 2,
    /// <summary>A longhand property resolved when loading the description.</summary>
    DeferredLonghand = 3,
    /// <summary>A shorthand expanded when loading the description.</summary>
    DeferredShorthand = 4,
    /// <summary>A LayoutLength value for an existing gap, padding or margin property.</summary>
    TypedSpacing = 5
}

/// <summary>A CSS-like style declaration. The property key is resolved by the explicit registry.</summary>
/// <param name="Key">The registered property or custom-property name.</param>
/// <param name="Keyword">The CSS-wide keyword, or the ordinary-value marker.</param>
/// <param name="Value">The typed value; ignored when the keyword supplies the value.</param>
/// <param name="Important">Whether the declaration is important in the cascade.</param>
/// <param name="DeclarationKind">How the loader resolves the key and value.</param>
public sealed record CompiledStyleValue(string Key, StyleKeyword Keyword, CompiledValue Value, bool Important = false,
    CompiledStyleDeclarationKind DeclarationKind = CompiledStyleDeclarationKind.Typed)
{
    /// <summary>Gets the non-blank property or custom-property key.</summary>
    public string Key { get; } = string.IsNullOrWhiteSpace(Key) ? throw new ArgumentException("A style property key is required.", nameof(Key)) : Key;
}

/// <summary>A child reference or literal text run in a compiled node's ordered content.</summary>
public abstract record CompiledContent
{
    private CompiledContent() { }
    /// <summary>References another node by its index in <see cref="CompiledUiDescription.Nodes"/>.</summary>
    /// <param name="Index">The child node index.</param>
    public sealed record Node(int Index) : CompiledContent;
    /// <summary>Stores literal text within the parent's content sequence.</summary>
    /// <param name="Value">The non-null text to retain.</param>
    public sealed record Text(string Value) : CompiledContent
    {
        /// <summary>Gets the literal text to emit between child nodes.</summary>
        public string Value { get; } = Value ?? throw new ArgumentNullException(nameof(Value));
    }
    /// <summary>Creates a child-node content entry.</summary>
    /// <param name="nodeIndex">The child's index in the description's node list.</param>
    public static CompiledContent Child(int nodeIndex) => new Node(nodeIndex);
    /// <summary>Creates a literal text content entry.</summary>
    /// <param name="text">The text to retain.</param>
    public static CompiledContent TextRun(string text) => new Text(text);
}

/// <summary>Maps an event registered for an element kind to a named application handler.</summary>
/// <param name="EventKey">The registered event key.</param>
/// <param name="HandlerKey">The handler key supplied to the loader.</param>
public sealed record CompiledEventBinding(string EventKey, string HandlerKey)
{
    /// <summary>Gets the registered event key.</summary>
    public string EventKey { get; } = string.IsNullOrWhiteSpace(EventKey) ? throw new ArgumentException("An event key is required.", nameof(EventKey)) : EventKey;
    /// <summary>Gets the application handler key supplied to the loader.</summary>
    public string HandlerKey { get; } = string.IsNullOrWhiteSpace(HandlerKey) ? throw new ArgumentException("A handler key is required.", nameof(HandlerKey)) : HandlerKey;
}

/// <summary>Kind identity and framework constructor data supplied to an existing-kind factory.</summary>
/// <remarks>
/// Applications can inspect <see cref="Kind"/> and <see cref="Id"/>. The token is also passed to protected
/// compiled constructors on supplied controls that need parsed constructor facts. Those facts remain framework-owned.
/// </remarks>
public sealed class CompiledControlConstruction
{
    private readonly object? _data;

    /// <summary>Gets the compiled kind being created.</summary>
    public string Kind { get; }
    /// <summary>Gets the authored id, if the node has one.</summary>
    public string? Id { get; }

    internal CompiledControlConstruction(string kind, string? id, object? data = null) =>
        (Kind, Id, _data) = (kind, id, data);

    internal T GetData<T>() where T : class => _data as T ??
        throw new InvalidOperationException($"Compiled kind '{Kind}' does not provide {typeof(T).Name} construction data.");
}

internal static class CompiledControlConstructionData
{
    internal sealed record RadioButton(RadioButtonGroup Group, string Key);
    internal sealed record ComboBox(string[] Items, string Text, bool SuggestionsEnabled);
    internal sealed record ScrollPanel(double? ViewportHeight, bool HorizontalScrollBar);
    internal sealed record DatePicker(DateOnly SelectedDate, bool Masked);
    internal sealed record TimePicker(TimeOnly SelectedTime, bool Masked, TimePickerPrecision Precision);
    internal sealed record ScrollBar(ScrollViewport Viewport, ScrollBarOrientation Orientation);
}

/// <summary>Describes a component factory, parameter defaults and optional component style sheets.</summary>
public sealed class CompiledComponentRegistration
{
    /// <summary>Gets the component key used by compiled component references.</summary>
    public string Key { get; }
    /// <summary>Gets the factory that creates a fresh component tree.</summary>
    public Func<UiElement> Factory { get; }
    /// <summary>Gets shared style sheets attached to each component produced by this registration.</summary>
    public IReadOnlyList<StyleSheet> DefaultStyleSheets { get; }
    internal IReadOnlyDictionary<string, string> ParameterDefaults { get; }
    private Func<IReadOnlyDictionary<string, string>, bool, UiElement>? ParameterizedFactory { get; }

    /// <summary>Registers a component factory without string parameters.</summary>
    /// <param name="key">A dotted lowercase key such as <c>example.search-field</c>.</param>
    /// <param name="factory">Creates a new component root for each instance.</param>
    /// <param name="defaultStyleSheets">Shared style sheets attached to each factory result; defaults to none.</param>
    /// <exception cref="ArgumentException">The key is invalid or a style sheet is null.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="factory"/> is null.</exception>
    public CompiledComponentRegistration(string key, Func<UiElement> factory, IReadOnlyList<StyleSheet>? defaultStyleSheets = null)
    {
        if (!IsValidKey(key)) throw new ArgumentException("A component key must be a namespaced lowercase key such as 'example.search-field'.", nameof(key));
        Key = key;
        Factory = factory ?? throw new ArgumentNullException(nameof(factory));
        ParameterDefaults = CompiledComponentParameters.Empty;
        DefaultStyleSheets = Array.AsReadOnly(defaultStyleSheets?.ToArray() ?? []);
        if (DefaultStyleSheets.Any(sheet => sheet is null)) throw new ArgumentException("Component default style sheets cannot contain null.", nameof(defaultStyleSheets));
    }

    /// <summary>Registers a component factory that receives copied string parameters.</summary>
    /// <param name="key">A dotted lowercase component key.</param>
    /// <param name="parameterDefaults">The defaults for declared component parameters.</param>
    /// <param name="factory">Creates a fresh component root from the resolved parameter map.</param>
    /// <param name="defaultStyleSheets">Shared style sheets attached to each factory result; defaults to none.</param>
    /// <exception cref="ArgumentException">The key, parameter map or style sheets are invalid.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="parameterDefaults"/> or <paramref name="factory"/> is null.</exception>
    public CompiledComponentRegistration(string key, IReadOnlyDictionary<string, string> parameterDefaults,
        Func<IReadOnlyDictionary<string, string>, UiElement> factory, IReadOnlyList<StyleSheet>? defaultStyleSheets = null)
        : this(key, parameterDefaults, defaultStyleSheets, (parameters, _) => factory(parameters))
    {
        ArgumentNullException.ThrowIfNull(factory);
    }

    // A passive preview needs its content destination in place before the loader captures the tree.
    internal CompiledComponentRegistration(string key, IReadOnlyDictionary<string, string> parameterDefaults,
        IReadOnlyList<StyleSheet>? defaultStyleSheets, Func<IReadOnlyDictionary<string, string>, bool, UiElement> factory)
    {
        if (!IsValidKey(key)) throw new ArgumentException("A component key must be a namespaced lowercase key such as 'example.search-field'.", nameof(key));
        ArgumentNullException.ThrowIfNull(parameterDefaults);
        ArgumentNullException.ThrowIfNull(factory);
        Key = key;
        ParameterDefaults = CompiledComponentParameters.CopyAndValidate(parameterDefaults);
        ParameterizedFactory = factory;
        Factory = () => factory(ParameterDefaults, false);
        DefaultStyleSheets = Array.AsReadOnly(defaultStyleSheets?.ToArray() ?? []);
        if (DefaultStyleSheets.Any(sheet => sheet is null)) throw new ArgumentException("Component default style sheets cannot contain null.", nameof(defaultStyleSheets));
    }

    internal UiElement Create(IReadOnlyDictionary<string, string> overrides, bool hasCallerContent)
    {
        if (ParameterizedFactory is not { } factory) return Factory();

        IReadOnlyDictionary<string, string> parameters = CompiledComponentParameters.Merge(ParameterDefaults, overrides);
        return factory(parameters, hasCallerContent);
    }

    /// <summary>Checks whether a component key has two or more dot-separated lowercase segments.</summary>
    /// <param name="key">A key of at most 128 characters; each segment starts with a lowercase letter and may continue with lowercase letters, digits or hyphens.</param>
    /// <returns><see langword="true"/> when the complete key matches that form.</returns>
    public static bool IsValidKey(string? key)
    {
        if (string.IsNullOrEmpty(key) || key.Length > 128) return false;
        bool segmentStart = true;
        foreach (char character in key)
        {
            if (character == '.')
            {
                if (segmentStart) return false;
                segmentStart = true;
                continue;
            }
            if (segmentStart)
            {
                if (character is < 'a' or > 'z') return false;
                segmentStart = false;
            }
            else if (character is not (>= 'a' and <= 'z' or >= '0' and <= '9' or '-')) return false;
        }
        return !segmentStart && key.Contains('.');
    }
}

internal static class CompiledComponentParameters
{
    internal const int MaximumCount = 32;
    private const int MaximumStringBytes = 1024 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    internal static IReadOnlyDictionary<string, string> Empty { get; } =
        new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(StringComparer.Ordinal));

    internal static bool IsValidName(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 128 || name[0] is < 'a' or > 'z' || name[^1] == '-') return false;
        foreach (char character in name)
            if (character is not (>= 'a' and <= 'z' or >= '0' and <= '9' or '-')) return false;
        return true;
    }

    internal static IReadOnlyDictionary<string, string> CopyAndValidate(IReadOnlyDictionary<string, string> source)
    {
        if (source.Count > MaximumCount) throw new ArgumentException($"A component supports at most {MaximumCount} parameters.", nameof(source));
        var copy = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string name, string value) in source)
        {
            if (copy.Count == MaximumCount) throw new ArgumentException($"A component supports at most {MaximumCount} parameters.", nameof(source));
            if (!IsValidName(name)) throw new ArgumentException($"'{name}' is not a valid component parameter name.", nameof(source));
            if (value is null) throw new ArgumentException($"Component parameter '{name}' cannot be null.", nameof(source));
            try
            {
                if (StrictUtf8.GetByteCount(value) > MaximumStringBytes)
                    throw new ArgumentException($"Component parameter '{name}' exceeds the compiled string limit.", nameof(source));
            }
            catch (EncoderFallbackException error)
            {
                throw new ArgumentException($"Component parameter '{name}' must contain well-formed UTF-16.", nameof(source), error);
            }
            if (!copy.TryAdd(name, value)) throw new ArgumentException($"Component parameter '{name}' is repeated.", nameof(source));
        }
        return new ReadOnlyDictionary<string, string>(copy);
    }

    internal static IReadOnlyDictionary<string, string> Merge(IReadOnlyDictionary<string, string> defaults,
        IReadOnlyDictionary<string, string> overrides)
    {
        if (overrides.Count == 0) return defaults;

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string name, string value) in defaults) values.Add(name, value);
        foreach ((string name, string value) in overrides) values[name] = value;
        return new ReadOnlyDictionary<string, string>(values);
    }

    internal static string Serialize(IReadOnlyDictionary<string, string> values)
    {
        IReadOnlyDictionary<string, string> checkedValues = CopyAndValidate(values);
        string json = JsonSerializer.Serialize(checkedValues);
        try
        {
            if (StrictUtf8.GetByteCount(json) > MaximumStringBytes)
                throw new InvalidDataException("The compiled component parameter map exceeds the compiled string limit.");
        }
        catch (EncoderFallbackException error)
        {
            throw new InvalidDataException("The compiled component parameter map contains malformed UTF-16.", error);
        }
        return json;
    }

    internal static bool TryDeserialize(string? json, out IReadOnlyDictionary<string, string> values)
    {
        values = Empty;
        if (json is null) return false;
        try
        {
            if (StrictUtf8.GetByteCount(json) > MaximumStringBytes) return false;
            using JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 2 });
            if (document.RootElement.ValueKind != JsonValueKind.Object) return false;
            var parsed = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (JsonProperty property in document.RootElement.EnumerateObject())
            {
                if (parsed.Count == MaximumCount || !IsValidName(property.Name) || property.Value.ValueKind != JsonValueKind.String) return false;
                string value;
                try { value = property.Value.GetString()!; }
                catch (InvalidOperationException) { return false; }
                try { if (StrictUtf8.GetByteCount(value) > MaximumStringBytes) return false; }
                catch (EncoderFallbackException) { return false; }
                if (!parsed.TryAdd(property.Name, value)) return false;
            }
            values = new ReadOnlyDictionary<string, string>(parsed);
            return true;
        }
        catch (Exception error) when (error is JsonException or EncoderFallbackException or InvalidOperationException)
        {
            return false;
        }
    }

}

/// <summary>Stores one copied element description for a compiled UI tree.</summary>
public sealed class CompiledNodeDefinition
{
    /// <summary>Gets the registered element kind to construct.</summary>
    public string Kind { get; }
    /// <summary>Gets the optional authored identifier.</summary>
    public string? Id { get; }
    /// <summary>Gets the optional source tag name.</summary>
    public string? Tag { get; }
    /// <summary>Gets the copied CSS class names.</summary>
    public IReadOnlyList<string> Classes { get; }
    /// <summary>Gets the copied initial property values.</summary>
    public IReadOnlyList<CompiledPropertyValue> Properties { get; }
    /// <summary>Gets the copied inline style declarations in source order.</summary>
    public IReadOnlyList<CompiledStyleValue> InlineStyle { get; }
    /// <summary>Gets child references and literal text runs in source order.</summary>
    public IReadOnlyList<CompiledContent> Content { get; }
    /// <summary>Gets the copied event-to-handler bindings.</summary>
    public IReadOnlyList<CompiledEventBinding> Events { get; }
    /// <summary>Gets whether this node is the root of a component instance.</summary>
    public bool IsInstanceBoundary { get; }

    /// <summary>Creates one semantic node definition and copies its supplied lists.</summary>
    /// <param name="kind">The non-blank key registered for the element factory.</param>
    /// <param name="id">The optional authored identifier.</param>
    /// <param name="tag">The optional source tag name.</param>
    /// <param name="classes">CSS classes in authored order.</param>
    /// <param name="properties">Typed initial properties.</param>
    /// <param name="inlineStyle">Typed or deferred inline style declarations.</param>
    /// <param name="content">Child references and text in authored order.</param>
    /// <param name="events">Registered event and application-handler keys.</param>
    /// <param name="isInstanceBoundary">Whether this node begins a component instance.</param>
    /// <exception cref="ArgumentException"><paramref name="kind"/> is null, empty or whitespace.</exception>
    public CompiledNodeDefinition(string kind, string? id = null, string? tag = null,
        IReadOnlyList<string>? classes = null, IReadOnlyList<CompiledPropertyValue>? properties = null,
        IReadOnlyList<CompiledStyleValue>? inlineStyle = null, IReadOnlyList<CompiledContent>? content = null,
        IReadOnlyList<CompiledEventBinding>? events = null, bool isInstanceBoundary = false)
    {
        Kind = string.IsNullOrWhiteSpace(kind) ? throw new ArgumentException("A node kind is required.", nameof(kind)) : kind;
        Id = id; Tag = tag; IsInstanceBoundary = isInstanceBoundary;
        Classes = Copy(classes); Properties = Copy(properties); InlineStyle = Copy(inlineStyle);
        Content = Copy(content); Events = Copy(events);
    }

    private static IReadOnlyList<T> Copy<T>(IReadOnlyList<T>? source) => Array.AsReadOnly(source?.ToArray() ?? []);
}

/// <summary>Stores a parsed selector and its declarations, optionally limited to viewport ranges.</summary>
public sealed class CompiledStyleRule
{
    /// <summary>Gets the parsed selector used for matching.</summary>
    public Selector Selector { get; }
    /// <summary>Gets the authored selector text retained for diagnostics, when provided.</summary>
    public string? DiagnosticSelectorText { get; }
    /// <summary>Gets the style declarations in cascade order.</summary>
    public IReadOnlyList<CompiledStyleValue> Declarations { get; }
    /// <summary>Gets the optional minimum viewport width in logical units.</summary>
    public double? MinWidth { get; }
    /// <summary>Gets the optional viewport ranges that gate this rule.</summary>
    public IReadOnlyList<ViewportRange>? ViewportRanges { get; }
    /// <summary>Gets the optional nearest-container width condition in logical pixels.</summary>
    public ContainerWidthCondition? ContainerWidth { get; }
    /// <summary>Creates a rule with an optional minimum logical viewport width.</summary>
    /// <param name="selector">The parsed selector.</param>
    /// <param name="declarations">The ordered declarations, copied on construction.</param>
    /// <param name="diagnosticSelectorText">The original selector text for diagnostics.</param>
    /// <param name="minWidth">An optional finite, non-negative minimum viewport width.</param>
    /// <exception cref="ArgumentNullException"><paramref name="selector"/> or <paramref name="declarations"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="minWidth"/> is negative or non-finite.</exception>
    public CompiledStyleRule(Selector selector, IReadOnlyList<CompiledStyleValue> declarations, string? diagnosticSelectorText = null, double? minWidth = null)
    {
        Selector = selector ?? throw new ArgumentNullException(nameof(selector));
        Declarations = Array.AsReadOnly((declarations ?? throw new ArgumentNullException(nameof(declarations))).ToArray());
        DiagnosticSelectorText = diagnosticSelectorText;
        if (minWidth is double width && (!double.IsFinite(width) || width < 0)) throw new ArgumentOutOfRangeException(nameof(minWidth), "A minimum width must be finite and non-negative.");
        MinWidth = minWidth;
    }

    private CompiledStyleRule(Selector selector, IReadOnlyList<CompiledStyleValue> declarations, string? diagnosticSelectorText, IReadOnlyList<ViewportRange> ranges)
    {
        Selector = selector ?? throw new ArgumentNullException(nameof(selector));
        Declarations = Array.AsReadOnly((declarations ?? throw new ArgumentNullException(nameof(declarations))).ToArray());
        DiagnosticSelectorText = diagnosticSelectorText;
        ViewportRanges = ViewportRange.CopyAlternatives(ranges);
    }

    private CompiledStyleRule(Selector selector, IReadOnlyList<CompiledStyleValue> declarations,
        string? diagnosticSelectorText, ContainerWidthCondition containerWidth)
    {
        Selector = selector ?? throw new ArgumentNullException(nameof(selector));
        Declarations = Array.AsReadOnly((declarations ?? throw new ArgumentNullException(nameof(declarations))).ToArray());
        DiagnosticSelectorText = diagnosticSelectorText;
        ContainerWidth = containerWidth;
    }

    /// <summary>Creates a style rule that applies only when the viewport matches one of its ranges.</summary>
    /// <param name="selector">The parsed selector.</param>
    /// <param name="declarations">The declarations to apply.</param>
    /// <param name="ranges">The viewport alternatives, copied and validated.</param>
    /// <param name="diagnosticSelectorText">The source selector text retained for diagnostics.</param>
    public static CompiledStyleRule ForViewport(Selector selector, IReadOnlyList<CompiledStyleValue> declarations,
        IReadOnlyList<ViewportRange> ranges, string? diagnosticSelectorText = null) =>
        new(selector, declarations, diagnosticSelectorText, ranges);

    /// <summary>Creates a style rule gated by its nearest eligible container's content width.</summary>
    /// <param name="selector">The parsed selector used to match elements.</param>
    /// <param name="declarations">The style declarations applied while the condition matches.</param>
    /// <param name="condition">The inclusive minimum and/or maximum content width in logical pixels.</param>
    /// <param name="diagnosticSelectorText">The original selector text retained for diagnostics.</param>
    /// <returns>A rule evaluated against the nearest eligible container.</returns>
    /// <exception cref="ArgumentException"><paramref name="condition"/> has neither a minimum nor a maximum width.</exception>
    public static CompiledStyleRule ForContainerWidth(Selector selector, IReadOnlyList<CompiledStyleValue> declarations,
        ContainerWidthCondition condition, string? diagnosticSelectorText = null)
    {
        if (condition.MinWidth is null && condition.MaxWidth is null)
            throw new ArgumentException("A container width condition needs a minimum or maximum width.", nameof(condition));

        return new(selector, declarations, diagnosticSelectorText, condition);
    }
}

/// <summary>The source construct identified by a compiled source-map location.</summary>
public enum CompiledSourceRecordKind : byte
{
    /// <summary>An element node.</summary>
    Node = 1,
    /// <summary>A style rule.</summary>
    Rule = 2,
    /// <summary>An inline style declaration.</summary>
    InlineDeclaration = 3,
    /// <summary>A declaration within a style rule.</summary>
    RuleDeclaration = 4,
    /// <summary>An event binding.</summary>
    EventBinding = 5
}
/// <summary>Maps a compiled node, rule or declaration to its source location.</summary>
/// <param name="Kind">The source construct.</param>
/// <param name="OwnerIndex">The node or rule index that owns the record.</param>
/// <param name="ItemIndex">The item index within that owner.</param>
/// <param name="File">The source file name.</param>
/// <param name="Line">The one-based source line.</param>
/// <param name="Column">The one-based source column.</param>
public sealed record CompiledSourceLocation(CompiledSourceRecordKind Kind, int OwnerIndex, int ItemIndex, string File, int Line, int Column);
/// <summary>Source locations for records retained by a compiled UI description.</summary>
public sealed class CompiledSourceMap
{
    /// <summary>Gets the copied source locations.</summary>
    public IReadOnlyList<CompiledSourceLocation> Locations { get; }
    /// <summary>Copies the source locations into this map.</summary>
    /// <param name="locations">The source locations.</param>
    /// <exception cref="ArgumentNullException"><paramref name="locations"/> is null.</exception>
    public CompiledSourceMap(IReadOnlyList<CompiledSourceLocation> locations) =>
        Locations = Array.AsReadOnly((locations ?? throw new ArgumentNullException(nameof(locations))).ToArray());
}

/// <summary>Semantic authoring input for the compact compiled UI format, not a snapshot of live controls.</summary>
/// <remarks>The node and rule lists are copied on construction; the objects within those lists remain the supplied values.</remarks>
public sealed class CompiledUiDescription
{
    /// <summary>Gets the copied node definitions. <see cref="RootNodeIndex"/> identifies the root.</summary>
    public IReadOnlyList<CompiledNodeDefinition> Nodes { get; }
    /// <summary>Gets the copied style rules in authored order.</summary>
    public IReadOnlyList<CompiledStyleRule> Rules { get; }
    /// <summary>Gets the node-list index of the root element.</summary>
    public int RootNodeIndex { get; }
    /// <summary>Gets optional source locations retained for diagnostics.</summary>
    public CompiledSourceMap? SourceMap { get; }
    /// <summary>Creates a compiled description from node definitions and optional style/source metadata.</summary>
    /// <param name="nodes">The node definitions, including the root.</param>
    /// <param name="rules">Style rules, or none.</param>
    /// <param name="rootNodeIndex">The root node index; validity is checked when the description is loaded or encoded.</param>
    /// <param name="sourceMap">Optional source locations retained for diagnostics.</param>
    /// <exception cref="ArgumentNullException"><paramref name="nodes"/> is null.</exception>
    public CompiledUiDescription(IReadOnlyList<CompiledNodeDefinition> nodes, IReadOnlyList<CompiledStyleRule>? rules = null,
        int rootNodeIndex = 0, CompiledSourceMap? sourceMap = null)
    {
        Nodes = Array.AsReadOnly((nodes ?? throw new ArgumentNullException(nameof(nodes))).ToArray());
        Rules = Array.AsReadOnly(rules?.ToArray() ?? []);
        RootNodeIndex = rootNodeIndex; SourceMap = sourceMap;
    }
}

/// <summary>Explicit property, element-kind, and event registrations used by the binary reader and loader.</summary>
public sealed class CompiledUiRegistry
{
    internal sealed record KindDefinition(Func<UiElement> Factory, Func<UiElement, bool> Matches,
        bool IsBuiltInComboBox = false, bool BuiltInListView = false, bool BuiltInScrollPanel = false,
        bool BuiltInDatePicker = false, bool BuiltInTimePicker = false, bool BuiltInBarChart = false, bool BuiltInCalendar = false,
        bool BuiltInPropertyGrid = false, bool BuiltInDataGrid = false, bool BuiltInStatusBar = false,
        bool BuiltInRadioButton = false, bool BuiltInScrollBar = false, bool BuiltInSlider = false, bool BuiltInRating = false, bool BuiltInRangeSlider = false,
        bool BuiltInTextEditor = false, bool BuiltInButton = false, bool BuiltInComponent = false,
        Type? ElementType = null, Func<CompiledControlConstruction, UiElement>? DerivedFactory = null, Type? DerivedType = null)
    {
        internal UiElement Create(CompiledControlConstruction construction) =>
            DerivedFactory is { } derived ? derived(construction) : Factory();
    }
    internal enum CompiledFormButtonRole { Default, Cancel }
    internal sealed record PropertyDefinition(CompiledValueKind Kind, Action<UiElement, CompiledValue> Set,
        Func<CompiledValue, bool> IsValid, bool IsAutofocusMarker = false, CompiledFormButtonRole? FormButtonRole = null);
    internal sealed record EventDefinition(Action<UiElement, EventHandler> Subscribe);
    internal sealed class StyleDefinition
    {
        internal CompiledValueKind Kind { get; }
        internal IStyleProperty Property { get; }
        internal Type ValueType { get; }
        internal Func<CompiledValue, object?> DecodeValue { get; }
        internal Action<InlineStyle, CompiledStyleValue> SetInline { get; }
        internal Func<StyleKeyword, CompiledValue, bool, object> MakeDeclaration { get; }
        internal StyleDefinition(CompiledValueKind kind, IStyleProperty property, Type valueType, Func<CompiledValue, object?> decodeValue,
            Action<InlineStyle, CompiledStyleValue> setInline, Func<StyleKeyword, CompiledValue, bool, object> makeDeclaration) =>
            (Kind, Property, ValueType, DecodeValue, SetInline, MakeDeclaration) = (kind, property, valueType, decodeValue, setInline, makeDeclaration);
    }

    internal static (CompiledValueKind Kind, Type ValueType)? GetDeferredLonghandValueType(string key) => key switch
    {
        "-gubb-slider-track-color" or "-gubb-slider-focus-outline-color" or
        "-gubb-checkbox-focus-fallback-color" or "-gubb-radiobutton-focus-fallback-color" or
        "-gubb-toggle-checked-dark-mark-ink" or "-gubb-toggle-checked-light-mark-ink" or
        "-gubb-text-editor-frame-color" or "-gubb-text-editor-focus-frame-color" or
        "-gubb-text-editor-selection-background-color" or "-gubb-splitter-grip-ink" or
        "-gubb-bar-chart-axis-ink" => (CompiledValueKind.RgbColor, typeof(RgbColor)),
        "-gubb-text-box-frame-color" or "-gubb-text-box-focus-frame-color" => (CompiledValueKind.RgbColor, typeof(RgbColor)),
        "-gubb-control-focus-mark-color" or "-gubb-progress-fill-color" or
        "-gubb-text-editor-far-edge-color" or "-gubb-text-editor-caret-color" or
        "-gubb-text-editor-placeholder-color" or "-gubb-text-editor-selection-color" or
        "-gubb-bar-chart-label-ink" or "-gubb-bar-chart-series-ink" => (CompiledValueKind.NullableRgbColor, typeof(RgbColor?)),
        "-gubb-text-editor-highlight-comment-color" or "-gubb-text-editor-highlight-string-color" or
        "-gubb-text-editor-highlight-keyword-color" or "-gubb-text-editor-highlight-number-color" or
        "-gubb-text-editor-highlight-tag-color" or "-gubb-text-editor-highlight-entity-color" or
        "-gubb-text-editor-highlight-property-color" or "-gubb-text-editor-highlight-length-color" or
        "-gubb-text-editor-highlight-punctuation-color" or "-gubb-text-editor-highlight-attribute-color" or
        "-gubb-text-editor-highlight-value-color" =>
            (CompiledValueKind.NullableRgbColor, typeof(TextEditorHighlightRoleColour)),
        "-gubb-file-chooser-row-far-edge-color" => (CompiledValueKind.NullableRgbColor, typeof(RgbColor?)),
        "-gubb-tree-view-branch-line-color" or "-gubb-tree-view-branch-halo-color" => (CompiledValueKind.NullableRgbColor, typeof(RgbColor?)),
        "-gubb-choice-face-color" or "-gubb-choice-edge-color" or "-gubb-choice-far-edge-color" or
        "-gubb-choice-mark-color" or "-gubb-menu-check-color" => (CompiledValueKind.NullableRgbColor, typeof(RgbColor?)),
        "color" => (CompiledValueKind.NullableRgbaColor, typeof(RgbaColor)),
        "background-color" => (CompiledValueKind.NullableRgbaColor, typeof(RgbaColor?)),
        "border-left-color" or "border-right-color" or "border-top-color" or "border-bottom-color" =>
            (CompiledValueKind.NullableRgbaColor, typeof(RgbaColor?)),
        "gap" or "row-gap" or "column-gap" or "padding-left" or "padding-right" or "padding-top" or "padding-bottom" or
        "margin-left" or "margin-right" or "margin-top" or "margin-bottom" or
        "flex-grow" or "flex-shrink" or "border-radius" or "border-top-left-radius" or "border-top-right-radius" or
        "border-bottom-right-radius" or "border-bottom-left-radius" or "font-size" or "outline-offset" or
        "-gubb-toggle-checked-mark-height" or "-gubb-link-label-idle-underline-thickness" or
        "-gubb-link-label-pressed-underline-thickness" or "-gubb-icon-slot-width" or "-gubb-icon-slot-height" or
        "-gubb-toggle-pressed-mark-factor" or "-gubb-rating-star-size" or "-gubb-rating-star-gap" or "opacity" =>
            (CompiledValueKind.Number, typeof(double)),
        "-gubb-choice-marker-size" or "-gubb-choice-marker-inset" or "-gubb-choice-marker-edge" or
        "-gubb-checkbox-mark-extent" or "-gubb-checkbox-marker-radius" or "-gubb-checkbox-focus-edge" or
        "-gubb-radiobutton-mark-extent" or "-gubb-radiobutton-focus-inset" or "-gubb-radiobutton-focus-edge" or
        "-gubb-toggle-pressed-strip-thickness" or "-gubb-toggle-focus-inset" or "-gubb-toggle-focus-edge" or
        "-gubb-link-focus-inset" or "-gubb-link-focus-edge" or "-gubb-dropdown-arrow-width" or
        "-gubb-dropdown-text-leading-inset" or "-gubb-dropdown-text-trailing-reserve" or
        "-gubb-slider-thumb-size" or "-gubb-slider-track-thickness" or "-gubb-slider-focus-edge" =>
            (CompiledValueKind.Number, typeof(double)),
        "-gubb-text-editor-frame-width-px" or "-gubb-text-editor-caret-width-px" or
        "-gubb-text-box-frame-width-px" or "-gubb-text-box-text-inset-px" => (CompiledValueKind.Number, typeof(double)),
        "-gubb-tree-view-branch-line-width" or "-gubb-tree-view-branch-halo-extra-width" or
        "-gubb-listview-cell-inset-left" or "-gubb-listview-cell-inset-right" or
        "-gubb-listview-cell-inset-top" or "-gubb-listview-cell-inset-bottom" or
        "-gubb-listbox-row-icon-leading" or "-gubb-listbox-row-icon-size" or "-gubb-listbox-row-text-offset" or
        "-gubb-scrollbar-min-thumb-length-px" or "-gubb-text-editor-scrollbar-gutter-width-px" or
        "-gubb-text-editor-scrollbar-separator-width-px" or "-gubb-splitter-grip-mark-length" or
        "-gubb-splitter-grip-mark-thickness" or "-gubb-splitter-grip-mark-gap" or
        "-gubb-bar-chart-axis-thickness-px" or "-gubb-bar-chart-value-band-px" or
        "-gubb-bar-chart-label-band-px" or "-gubb-bar-chart-band-gap-px" or "-gubb-bar-chart-bar-inset-px" =>
            (CompiledValueKind.Number, typeof(double)),
        "-gubb-splitter-grip-visible" => (CompiledValueKind.Boolean, typeof(bool)),
        "font-weight" => (CompiledValueKind.String, typeof(FontWeight)),
        "transform" => (CompiledValueKind.String, typeof(TransformList)),
        "filter" or "backdrop-filter" => (CompiledValueKind.String, typeof(double?)),
        "line-height" => (CompiledValueKind.String, typeof(LineHeight)),
        "letter-spacing" => (CompiledValueKind.String, typeof(double?)),
        "font-family" => (CompiledValueKind.String, typeof(string)),
        "text-align" => (CompiledValueKind.String, typeof(TextAlignment)),
        "overflow-wrap" => (CompiledValueKind.String, typeof(OverflowWrapMode)),
        "object-fit" => (CompiledValueKind.String, typeof(ImageFit)),
        "white-space" => (CompiledValueKind.String, typeof(WhiteSpaceMode)),
        "text-overflow" => (CompiledValueKind.String, typeof(TextOverflowMode)),
        "visibility" => (CompiledValueKind.String, typeof(VisibilityMode)),
        "aspect-ratio" => (CompiledValueKind.String, typeof(double?)),
        "appearance" => (CompiledValueKind.String, typeof(ControlAppearance)),
        "box-shadow" => (CompiledValueKind.String, typeof(BoxShadow?)),
        "outline" => (CompiledValueKind.String, typeof(OutlineStyle?)),
        "position" => (CompiledValueKind.String, typeof(PositionMode)),
        "order" => (CompiledValueKind.String, typeof(int)),
        "z-index" => (CompiledValueKind.String, typeof(int?)),
        "top" or "right" or "bottom" or "left" => (CompiledValueKind.String, typeof(LayoutInset)),
        "display" => (CompiledValueKind.String, typeof(LayoutDisplay)),
        "container-type" => (CompiledValueKind.String, typeof(LayoutContainerType)),
        "table-layout" => (CompiledValueKind.String, typeof(TableLayoutMode)),
        "border-collapse" => (CompiledValueKind.String, typeof(TableBorderCollapse)),
        "border-spacing" => (CompiledValueKind.String, typeof(TableBorderSpacing)),
        "vertical-align" => (CompiledValueKind.String, typeof(TableVerticalAlign)),
        "grid-template-columns" => (CompiledValueKind.String, typeof(GridTrackList)),
        "grid-column-start" or "grid-column-end" => (CompiledValueKind.String, typeof(GridPlacement)),
        "justify-items" => (CompiledValueKind.String, typeof(GridJustifyItems)),
        "justify-self" => (CompiledValueKind.String, typeof(GridJustifySelf)),
        "list-style-type" => (CompiledValueKind.String, typeof(ListStyleType)),
        "overflow-y" or "overflow-x" => (CompiledValueKind.String, typeof(OverflowMode)),
        "box-sizing" => (CompiledValueKind.String, typeof(LayoutBoxSizing)),
        "align-items" => (CompiledValueKind.String, typeof(FlexAlignItems)),
        "align-self" => (CompiledValueKind.String, typeof(FlexAlignSelf)),
        "flex-direction" => (CompiledValueKind.String, typeof(FlexDirection)),
        "flex-wrap" => (CompiledValueKind.String, typeof(FlexWrap)),
        "justify-content" => (CompiledValueKind.String, typeof(FlexJustifyContent)),
        "align-content" => (CompiledValueKind.String, typeof(FlexAlignContent)),
        "border-left-style" or "border-right-style" or "border-top-style" or "border-bottom-style" =>
            (CompiledValueKind.String, typeof(LayoutBorderStyle)),
        "width" or "height" or "min-width" or "min-height" or "max-width" or "max-height" or "flex-basis" or
        "-gubb-data-grid-row-height" or "-gubb-data-grid-header-height" or "-gubb-data-grid-scrollbar-thickness" or
        "-gubb-data-grid-baseline-rows-viewport-height" or "-gubb-data-grid-validation-band-height" or
        "border-left-width" or "border-right-width" or "border-top-width" or "border-bottom-width" =>
            (CompiledValueKind.LayoutLength, typeof(LayoutLength)),
        _ => null
    };

    internal Dictionary<string, KindDefinition> Kinds { get; } = new(StringComparer.Ordinal);
    internal Dictionary<(string Kind, string Key), PropertyDefinition> Properties { get; } = new();
    internal Dictionary<(string Kind, string Key), EventDefinition> Events { get; } = new();
    internal Dictionary<string, StyleDefinition> Styles { get; } = new(StringComparer.Ordinal);
    internal Dictionary<string, CompiledComponentRegistration> Components { get; } = new(StringComparer.Ordinal);
    internal bool SupportsAuthoredMenus { get; private set; }

    internal object MakeDeclaration(CompiledStyleValue declaration,
        CompiledSourceLocation? sourceLocation = null, string identity = "")
    {
        if (declaration.DeclarationKind == CompiledStyleDeclarationKind.Typed)
            return Styles.TryGetValue(declaration.Key, out var definition)
                ? definition.MakeDeclaration(declaration.Keyword, declaration.Value, declaration.Important)
                : throw new InvalidDataException($"Unknown style property '{declaration.Key}'.");

        if (declaration.DeclarationKind == CompiledStyleDeclarationKind.TypedSpacing)
        {
            if (declaration.Keyword != StyleKeyword.Value || declaration.Value.Kind != CompiledValueKind.LayoutLength ||
                !Styles.TryGetValue(declaration.Key, out StyleDefinition? spacing) ||
                spacing.Property is not StyleProperty<double> property || !LayoutProperties.IsSpacingProperty(property) ||
                declaration.Value.Value is not LayoutLength length || !LayoutProperties.IsValidSpacingValue(property, length))
                throw new InvalidDataException($"Invalid compiled spacing value for '{declaration.Key}'.");
            return new SpacingDeclaration(property, length, declaration.Important);
        }

        var authoredKind = declaration.DeclarationKind switch
        {
            CompiledStyleDeclarationKind.CustomProperty => AuthoredCssDeclarationKind.CustomProperty,
            CompiledStyleDeclarationKind.DeferredLonghand => AuthoredCssDeclarationKind.DeferredLonghand,
            CompiledStyleDeclarationKind.DeferredShorthand => AuthoredCssDeclarationKind.DeferredShorthand,
            _ => throw new InvalidDataException("Unknown compiled style declaration kind.")
        };
        string text = declaration.Keyword == StyleKeyword.Value
            ? declaration.Value.Value as string ?? throw new InvalidDataException("An authored CSS value must be a string.")
            : string.Empty;
        StyleDefinition? target = null;
        if (declaration.DeclarationKind == CompiledStyleDeclarationKind.DeferredLonghand && !Styles.TryGetValue(declaration.Key, out target))
            throw new InvalidDataException($"Deferred CSS property '{declaration.Key}' is not registered.");
        IReadOnlyList<AuthoredCssShorthandTarget>? shorthandTargets = null;
        if (declaration.DeclarationKind == CompiledStyleDeclarationKind.DeferredShorthand)
        {
            shorthandTargets = Array.AsReadOnly(CssSelectedValueParser.ShorthandTargets(declaration.Key).Select(key =>
            {
                if (!Styles.TryGetValue(key, out var style)) throw new InvalidDataException($"Deferred CSS shorthand target '{key}' is not registered.");
                return new AuthoredCssShorthandTarget(key, style.Property, style.DecodeValue);
            }).ToArray());
        }
        return new AuthoredCssDeclaration(declaration.Key, text, declaration.Important, authoredKind,
            declaration.Keyword, sourceLocation, identity, target?.Property, target?.DecodeValue, shorthandTargets);
    }

    /// <summary>Registers a compiled element kind and its factory.</summary>
    /// <typeparam name="TElement">The element type returned by the factory.</typeparam>
    /// <param name="key">The kind name used by compiled nodes.</param>
    /// <param name="factory">Creates a fresh element for each compiled node.</param>
    /// <returns>This registry, for chaining registrations.</returns>
    /// <exception cref="ArgumentException"><paramref name="key"/> is blank or already registered.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="factory"/> is null.</exception>
    public CompiledUiRegistry RegisterKind<TElement>(string key, Func<TElement> factory) where TElement : UiElement
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key); ArgumentNullException.ThrowIfNull(factory);
        if (!Kinds.TryAdd(key, new KindDefinition(() => factory(), static element => element is TElement, ElementType: typeof(TElement)))) throw new ArgumentException($"Kind '{key}' is already registered.", nameof(key));
        return this;
    }

    /// <summary>Replaces the factory for an existing compiled control kind for future loads through this registry.</summary>
    /// <param name="existingKind">The registered compiled kind to replace, such as <c>button</c>.</param>
    /// <param name="factory">Creates a fresh compatible control for each authored node of that kind.</param>
    /// <remarks>
    /// This immediately replaces that kind's factory while retaining its property, event, style, and built-in loading rules.
    /// Calling this method again for the same kind replaces the earlier factory; only the last registration is used.
    /// The factory runs during construction of each matching authored node, and every matching node uses it.
    /// The loader checks each returned instance against the
    /// original kind and its normal ownership and construction requirements.
    /// Returning a fresh detached control also transfers its current child tree to the loader. If loading rejects the
    /// control, Gubb disposes that returned tree; allocations from a factory that throws before returning remain the
    /// factory's responsibility.
    /// </remarks>
    /// <returns>This registry.</returns>
    public CompiledUiRegistry UseControlFactory<TElement>(string existingKind,
        Func<CompiledControlConstruction, TElement> factory) where TElement : UiElement
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(existingKind);
        ArgumentNullException.ThrowIfNull(factory);
        if (!Kinds.TryGetValue(existingKind, out KindDefinition? kind) || kind.BuiltInComponent)
            throw new ArgumentException($"Compiled control kind '{existingKind}' is not registered for control replacement.", nameof(existingKind));
        if (kind.ElementType is not { } elementType || !elementType.IsAssignableFrom(typeof(TElement)))
            throw new ArgumentException($"Factory type '{typeof(TElement).Name}' must derive from the registered '{existingKind}' control type.", nameof(factory));

        Kinds[existingKind] = kind with
        {
            DerivedFactory = construction => factory(construction),
            DerivedType = typeof(TElement)
        };
        return this;
    }

    internal void ValidateControlFactoryType(string kindKey, Type requiredBaseType)
    {
        ArgumentNullException.ThrowIfNull(requiredBaseType);
        if (!Kinds.TryGetValue(kindKey, out KindDefinition? kind))
            throw new ArgumentException($"Compiled control kind '{kindKey}' is not registered.", nameof(kindKey));
        if (kind.DerivedType is { } replacementType && !requiredBaseType.IsAssignableFrom(replacementType))
            throw new InvalidOperationException($"Factory for compiled kind '{kindKey}' must create '{requiredBaseType.Name}' or a subclass.");
    }

    private CompiledUiRegistry RegisterBuiltInComboBox()
    {
        if (!Kinds.TryAdd("combobox", new KindDefinition(static () => new ComboBox(Array.Empty<string>()), static element => element is ComboBox, IsBuiltInComboBox: true, ElementType: typeof(ComboBox))))
            throw new ArgumentException("Kind 'combobox' is already registered.");
        return this;
    }

    private CompiledUiRegistry RegisterBuiltInListViewKind()
    {
        if (!Kinds.TryAdd("listview", new KindDefinition(static () => throw new InvalidOperationException("The built-in ListView is constructed from its compiled model."),
            static element => element is ListView, BuiltInListView: true, ElementType: typeof(ListView))))
            throw new InvalidOperationException("The built-in ListView kind is already registered.");
        return this;
    }

    private CompiledUiRegistry RegisterBuiltInBarChartKind()
    {
        if (!Kinds.TryAdd("barchart", new KindDefinition(static () => throw new InvalidOperationException("The built-in BarChart is constructed from its compiled model."),
            static element => element is BarChart, BuiltInBarChart: true, ElementType: typeof(BarChart))))
            throw new InvalidOperationException("The built-in BarChart kind is already registered.");
        return this;
    }

    private CompiledUiRegistry RegisterBuiltInPropertyGridKind()
    {
        if (!Kinds.TryAdd("propertygrid", new KindDefinition(static () => throw new InvalidOperationException("PropertyGrid is constructed from its compiled model."), static e => e is PropertyGrid, BuiltInPropertyGrid: true, ElementType: typeof(PropertyGrid))))
            throw new InvalidOperationException("The built-in PropertyGrid kind is already registered.");
        return this;
    }

    private CompiledUiRegistry RegisterBuiltInDataGridKind()
    {
        if (!Kinds.TryAdd("datagrid", new KindDefinition(static () => throw new InvalidOperationException("DataGrid is constructed from its compiled model."), static e => e is DataGrid, BuiltInDataGrid: true, ElementType: typeof(DataGrid))))
            throw new InvalidOperationException("The built-in DataGrid kind is already registered.");
        return this;
    }

    private CompiledUiRegistry RegisterBuiltInStatusBarKind()
    {
        if (!Kinds.TryAdd("statusbar", new KindDefinition(static () => throw new InvalidOperationException("StatusBar is constructed from its compiled model."), static e => e is StatusBar, BuiltInStatusBar: true, ElementType: typeof(StatusBar))))
            throw new InvalidOperationException("The built-in StatusBar kind is already registered.");
        return this;
    }

    private CompiledUiRegistry RegisterBuiltInScrollPanelKind()
    {
        if (!Kinds.TryAdd("scrollpanel", new KindDefinition(static () => throw new InvalidOperationException("The built-in ScrollPanel is constructed from its compiled viewport height."),
            static element => element is ScrollPanel, BuiltInScrollPanel: true, ElementType: typeof(ScrollPanel))))
            throw new InvalidOperationException("Kind 'scrollpanel' is already registered.");
        return this;
    }

    private void RegisterBuiltInAuthoredScrollKinds()
    {
        Kinds.Add("scrollviewport", new KindDefinition(static () => new ScrollViewport(), static element => element is ScrollViewport, ElementType: typeof(ScrollViewport)));
        Kinds.Add("scrollbar", new KindDefinition(static () => throw new InvalidOperationException("The built-in ScrollBar is constructed from its compiled viewport reference."),
            static element => element is ScrollBar, BuiltInScrollBar: true, ElementType: typeof(ScrollBar)));
        RegisterProperty("scrollbar", "viewport-id", CompiledValueKind.String,
            static (element, value) => { if (element is not ScrollBar bar || bar.Viewport.Id != (string)value.Value!) throw new InvalidDataException("The ScrollBar target does not match its compiled viewport id."); },
            static value => value.Kind == CompiledValueKind.String && value.Value is string id && !string.IsNullOrWhiteSpace(id));
        RegisterProperty("scrollbar", "orientation", CompiledValueKind.String,
            static (element, value) => { if (element is not ScrollBar bar || bar.Orientation != ((string)value.Value! == "vertical" ? ScrollBarOrientation.Vertical : ScrollBarOrientation.Horizontal)) throw new InvalidDataException("The ScrollBar orientation does not match its compiled value."); },
            static value => value.Kind == CompiledValueKind.String && value.Value is "vertical" or "horizontal");
    }

    private CompiledUiRegistry RegisterBuiltInDatePickerKind()
    {
        if (!Kinds.TryAdd("datepicker", new KindDefinition(static () => throw new InvalidOperationException("The built-in DatePicker is constructed from its compiled selected date."),
            static element => element is DatePicker, BuiltInDatePicker: true, ElementType: typeof(DatePicker))))
            throw new InvalidOperationException("Kind 'datepicker' is already registered.");
        return this;
    }

    private CompiledUiRegistry RegisterBuiltInTimePickerKind()
    {
        if (!Kinds.TryAdd("timepicker", new KindDefinition(static () => new TimePicker(TimeOnly.MinValue),
            static element => element is TimePicker, BuiltInTimePicker: true, ElementType: typeof(TimePicker))))
            throw new InvalidOperationException("Kind 'timepicker' is already registered.");
        return this;
    }

    private CompiledUiRegistry RegisterBuiltInCalendarKind()
    {
        if (!Kinds.TryAdd("calendar", new KindDefinition(static () => throw new InvalidOperationException("The built-in Calendar is constructed from its compiled model."),
            static element => element is Calendar, BuiltInCalendar: true, ElementType: typeof(Calendar))))
            throw new InvalidOperationException("The built-in Calendar kind is already registered.");
        return this;
    }

    private CompiledUiRegistry RegisterBuiltInRadioButtonKind()
    {
        if (!Kinds.TryAdd("radiobutton", new KindDefinition(static () => throw new InvalidOperationException("RadioButton is constructed from its compiled group."),
            static element => element is RadioButton, BuiltInRadioButton: true, ElementType: typeof(RadioButton))))
            throw new InvalidOperationException("The built-in RadioButton kind is already registered.");
        return this;
    }

    private CompiledUiRegistry RegisterBuiltInSliderKind()
    {
        if (!Kinds.TryAdd("slider", new KindDefinition(static () => new Slider(), static e => e is Slider, BuiltInSlider: true, ElementType: typeof(Slider))))
            throw new ArgumentException("Kind 'slider' is already registered.");
        return this;
    }

    private CompiledUiRegistry RegisterBuiltInRangeSliderKind()
    {
        if (!Kinds.TryAdd("rangeslider", new KindDefinition(static () => new RangeSlider(), static e => e is RangeSlider,
            BuiltInRangeSlider: true, ElementType: typeof(RangeSlider))))
            throw new ArgumentException("Kind 'rangeslider' is already registered.");
        return this;
    }

    private CompiledUiRegistry RegisterBuiltInRatingKind()
    {
        if (!Kinds.TryAdd("rating", new KindDefinition(static () => new Rating(), static element => element is Rating,
            BuiltInRating: true, ElementType: typeof(Rating))))
            throw new ArgumentException("Kind 'rating' is already registered.");
        return this;
    }

    private CompiledUiRegistry RegisterBuiltInButtonKind()
    {
        if (!Kinds.TryAdd("button", new KindDefinition(static () => new Button(string.Empty),
            static element => element is Button, BuiltInButton: true, ElementType: typeof(Button))))
            throw new InvalidOperationException("The built-in Button kind is already registered.");
        return this;
    }

    private CompiledUiRegistry RegisterBuiltInTextEditorKind()
    {
        if (!Kinds.TryAdd("textarea", new KindDefinition(static () => new TextEditor(), static e => e is TextEditor, BuiltInTextEditor: true, ElementType: typeof(TextEditor))))
            throw new ArgumentException("Kind 'textarea' is already registered.");
        return this;
    }

    private CompiledUiRegistry RegisterBuiltInComponentKind()
    {
        if (!Kinds.TryAdd("component", new KindDefinition(static () => throw new InvalidOperationException("Compiled components require an explicit form registration."),
            static element => element is not null, BuiltInComponent: true, ElementType: typeof(UiElement))))
            throw new InvalidOperationException("The built-in component kind is already registered.");
        RegisterProperty("component", "component-key", CompiledValueKind.String, static (_, _) => { },
            static value => value.Kind == CompiledValueKind.String && value.Value is string);
        RegisterProperty("component", "component-parameters", CompiledValueKind.String, static (_, _) => { },
            static value => value.Kind == CompiledValueKind.String && value.Value is string);
        return this;
    }

    /// <summary>Registers a component definition for compiled component references.</summary>
    /// <param name="registration">The component key, factory, parameters and local style sheets.</param>
    /// <returns>This registry, for chaining registrations.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="registration"/> is null.</exception>
    /// <exception cref="ArgumentException">The component key is already registered.</exception>
    public CompiledUiRegistry RegisterComponent(CompiledComponentRegistration registration)
    {
        ArgumentNullException.ThrowIfNull(registration);
        if (!Kinds.TryGetValue("component", out KindDefinition? kind) || !kind.BuiltInComponent)
            throw new InvalidOperationException("The built-in component kind is not registered.");
        if (!Components.TryAdd(registration.Key, registration))
            throw new ArgumentException($"Component key '{registration.Key}' is already registered.", nameof(registration));
        return this;
    }

    private readonly Dictionary<string, CompiledUiTemplate> _templates = new(StringComparer.Ordinal);
    private Dictionary<string, CompiledUiTemplate> _templateResources = new(StringComparer.Ordinal);

    internal Dictionary<string, CompiledUiDescription> CardResources { get; private set; } = new(StringComparer.Ordinal);

    // Embedded names belong to one assembly. Share the caller's factories and declarations,
    // but keep newly resolved resources out of the registry used by other views.
    internal CompiledUiRegistry ForEmbeddedView()
    {
        var view = (CompiledUiRegistry)MemberwiseClone();
        view._templateResources = new(StringComparer.Ordinal);
        view.CardResources = new(StringComparer.Ordinal);
        return view;
    }

    internal IReadOnlyDictionary<string, CompiledUiTemplate> Templates => _templates;
    internal IReadOnlyDictionary<string, CompiledUiTemplate> TemplateResources => _templateResources;

    internal void RegisterTemplateResource(string logicalName, CompiledUiTemplate template)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(logicalName);
        ArgumentNullException.ThrowIfNull(template);
        if (!_templateResources.TryAdd(logicalName, template))
            throw new InvalidOperationException($"Compiled template resource '{logicalName}' was resolved more than once.");
    }

    /// <summary>Registers a compiled UI template for authored ListBox rows.</summary>
    /// <param name="key">A namespaced lowercase template key.</param>
    /// <param name="template">The compiled template definition.</param>
    /// <returns>This registry, for chaining registrations.</returns>
    /// <exception cref="ArgumentException">The key is invalid or already registered.</exception>
    public CompiledUiRegistry RegisterTemplate(string key, CompiledUiTemplate template)
    {
        if (!CompiledComponentRegistration.IsValidKey(key))
            throw new ArgumentException("A template key must be a valid namespaced lowercase key.", nameof(key));
        ArgumentNullException.ThrowIfNull(template);
        if (!_templates.TryAdd(key, template))
            throw new ArgumentException($"Template key '{key}' is already registered.", nameof(key));
        return this;
    }

    /// <summary>Registers a compiled property setter and optional value validator for an element kind.</summary>
    /// <param name="kind">The previously registered element kind.</param>
    /// <param name="key">The property key stored in compiled nodes.</param>
    /// <param name="valueKind">The required compiled value type.</param>
    /// <param name="set">Applies a validated value to the element.</param>
    /// <param name="isValid">Rejects values before <paramref name="set"/> runs; defaults to accepting values of the required type.</param>
    /// <returns>This registry, for chaining registrations.</returns>
    /// <exception cref="ArgumentException">The kind or key is blank, the kind is unknown, or the property is already registered.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="set"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="valueKind"/> is not defined.</exception>
    public CompiledUiRegistry RegisterProperty(string kind, string key, CompiledValueKind valueKind,
        Action<UiElement, CompiledValue> set, Func<CompiledValue, bool>? isValid = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind); ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(set);
        if (!Kinds.ContainsKey(kind)) throw new ArgumentException($"Kind '{kind}' is not registered.", nameof(kind));
        if (!Enum.IsDefined(valueKind)) throw new ArgumentOutOfRangeException(nameof(valueKind));
        if (!Properties.TryAdd((kind, key), new PropertyDefinition(valueKind, set, isValid ?? (_ => true)))) throw new ArgumentException($"Property '{key}' is already registered for kind '{kind}'.", nameof(key));
        return this;
    }

    internal CompiledUiRegistry RegisterAutofocusMarker(string kind)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        if (!Kinds.ContainsKey(kind)) throw new ArgumentException($"Kind '{kind}' is not registered.", nameof(kind));
        if (!Properties.TryAdd((kind, "autofocus"), new PropertyDefinition(CompiledValueKind.String, static (_, _) => { },
            static value => value.Kind == CompiledValueKind.String && value.Value is string marker &&
                string.Equals(marker, "autofocus", StringComparison.Ordinal), IsAutofocusMarker: true)))
            throw new ArgumentException($"Property 'autofocus' is already registered for kind '{kind}'.", nameof(kind));
        return this;
    }

    internal CompiledUiRegistry RegisterFormButtonMarker(string key, CompiledFormButtonRole role)
    {
        const string kind = "button";
        if (!Kinds.ContainsKey(kind)) throw new InvalidOperationException("The built-in Button kind is not registered.");
        if (!Properties.TryAdd((kind, key), new PropertyDefinition(CompiledValueKind.Boolean, static (_, _) => { },
            static value => value.Kind == CompiledValueKind.Boolean && value.Value is true,
            FormButtonRole: role)))
            throw new ArgumentException($"Property '{key}' is already registered for kind '{kind}'.", nameof(key));
        return this;
    }

    /// <summary>Registers an event binding that subscribes an application handler to an element.</summary>
    /// <param name="kind">The previously registered element kind.</param>
    /// <param name="key">The event key stored in compiled nodes.</param>
    /// <param name="subscribe">Attaches the supplied handler to the element.</param>
    /// <returns>This registry, for chaining registrations.</returns>
    /// <exception cref="ArgumentException">The kind or key is blank, the kind is unknown, or the event is already registered.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="subscribe"/> is null.</exception>
    public CompiledUiRegistry RegisterEvent(string kind, string key, Action<UiElement, EventHandler> subscribe)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind); ArgumentException.ThrowIfNullOrWhiteSpace(key); ArgumentNullException.ThrowIfNull(subscribe);
        if (!Kinds.ContainsKey(kind)) throw new ArgumentException($"Kind '{kind}' is not registered.", nameof(kind));
        if (!Events.TryAdd((kind, key), new EventDefinition(subscribe))) throw new ArgumentException($"Event '{key}' is already registered for kind '{kind}'.", nameof(key));
        return this;
    }

    /// <summary>Registers a typed style property for values in compiled style declarations.</summary>
    /// <typeparam name="T">The value type used by the style property.</typeparam>
    /// <param name="key">The style key retained in compiled declarations.</param>
    /// <param name="property">The typed style property to update.</param>
    /// <param name="valueKind">The required compiled value type.</param>
    /// <param name="decode">Converts a compiled value into the style property's value.</param>
    /// <returns>This registry, for chaining registrations.</returns>
    /// <exception cref="ArgumentException"><paramref name="key"/> is blank or already registered.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="property"/> or <paramref name="decode"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="valueKind"/> is not defined.</exception>
    public CompiledUiRegistry RegisterStyleProperty<T>(string key, StyleProperty<T> property, CompiledValueKind valueKind,
        Func<CompiledValue, T> decode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key); ArgumentNullException.ThrowIfNull(property);
        ArgumentNullException.ThrowIfNull(decode);
        if (!Enum.IsDefined(valueKind)) throw new ArgumentOutOfRangeException(nameof(valueKind));
        object? Decode(CompiledValue value)
        {
            if (value.Kind == CompiledValueKind.LayoutLength && property is StyleProperty<double> spacing &&
                LayoutProperties.IsSpacingProperty(spacing) && value.Value is LayoutLength length &&
                LayoutProperties.IsValidSpacingValue(spacing, length)) return length;
            if (value.Kind != valueKind) throw new InvalidDataException($"Style property '{key}' requires {valueKind} values.");
            return decode(value);
        }
        object Make(StyleKeyword keyword, CompiledValue value, bool important)
        {
            var decoded = keyword == StyleKeyword.Value ? Decode(value) : default(T);
            return new StyleDeclaration<T>(property, keyword == StyleKeyword.Value ? StyleValue<T>.From((T)decoded!) : new StyleValue<T>(keyword, default!), important);
        }
        void SetInline(InlineStyle inline, CompiledStyleValue declaration)
        {
            var typed = (StyleDeclaration<T>)Make(declaration.Keyword, declaration.Value, declaration.Important);
            inline.Set(property, typed.Value, typed.Important);
        }
        if (!Styles.TryAdd(key, new StyleDefinition(valueKind, property, typeof(T), Decode, SetInline, Make)))
            throw new ArgumentException($"Style property '{key}' is already registered.", nameof(key));
        return this;
    }

    private static bool IsValidTabViewTitles(string json)
    {
        try { _ = TabView.ParseCompiledPageTitles(json); return true; }
        catch (InvalidDataException) { return false; }
    }

    private static IconImage DecodeCompiledIconImage(string payload)
    {
        if (payload.StartsWith("svg:", StringComparison.Ordinal))
            return CanonicalSvgPayload.DecodeImage(payload[4..]);
        return CanonicalPngPayload.DecodeImage(payload);
    }

    private static IconImage? DecodeCompiledIconImageOrNone(string payload) =>
        payload == "none" ? null : DecodeCompiledIconImage(payload);

    private static CssArtworkImage? DecodeCompiledCssArtwork(string payload, string role)
    {
        if (payload == "none") return null;
        bool tintWithCurrentColor = payload.StartsWith("mask:", StringComparison.Ordinal);
        if (tintWithCurrentColor) payload = payload[5..];
        try { return new CssArtworkImage(DecodeCompiledIconImage(payload), tintWithCurrentColor); }
        catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException)
        { throw new InvalidDataException($"The compiled {role} artwork image is invalid.", error); }
    }

    /// <summary>Creates a registry containing Gubb's built-in element kinds, properties, events and style properties.</summary>
    /// <returns>A new registry that applications may extend before loading compiled descriptions.</returns>
    public static CompiledUiRegistry CreateDefault()
    {
        static TextEditorHighlightRoleColour DecodeHighlightRoleColour(CompiledValue value) =>
            value.Value is RgbColor colour
                ? TextEditorHighlightRoleColour.Fixed(colour)
                : TextEditorHighlightRoleColour.CurrentColor;

        var registry = new CompiledUiRegistry();
        registry.RegisterKind("element", static () => new UiElement());
        registry.RegisterBuiltInComponentKind();
        registry.RegisterProperty("element", "authored-menu-layout", CompiledValueKind.String,
            static (element, value) => ((UiElement)element).AuthoredMenuLayoutRole = (string)value.Value!,
            static value => value.Kind == CompiledValueKind.String && value.Value is string role && role is "bar" or "item");
        registry.RegisterProperty("element", "card-resource", CompiledValueKind.String,
            static (_, _) => { },
            static value => value.Value is string name && !string.IsNullOrWhiteSpace(name));
        registry.RegisterProperty("element", "card-selector", CompiledValueKind.Boolean,
            static (_, _) => { }, static value => value.Value is true);
        registry.RegisterProperty("element", "item-template-resource", CompiledValueKind.String,
            static (_, _) => { },
            static value => value.Kind == CompiledValueKind.String && value.Value is string resourceName && !string.IsNullOrWhiteSpace(resourceName));
        registry.RegisterProperty("element", "component-resource", CompiledValueKind.String,
            static (_, _) => { },
            static value => value.Kind == CompiledValueKind.String && value.Value is string resourceName && !string.IsNullOrWhiteSpace(resourceName));
        registry.RegisterKind("groupbox", static () => new GroupBox());
        registry.RegisterProperty("groupbox", "caption", CompiledValueKind.String,
            static (element, value) => ((GroupBox)element).Caption = (string)value.Value!,
            static value => value.Kind == CompiledValueKind.String && value.Value is string caption && GroupBox.IsValidCompiledCaption(caption));
        registry.RegisterKind("expander", static () => new Expander(string.Empty));
        registry.RegisterProperty("expander", "caption", CompiledValueKind.String,
            static (element, value) => ((Expander)element).Caption = (string)value.Value!,
            static value => value.Kind == CompiledValueKind.String && value.Value is string caption && GroupBox.IsValidCompiledCaption(caption));
        registry.RegisterProperty("expander", "is-expanded", CompiledValueKind.Boolean,
            static (element, value) => ((Expander)element).IsExpanded = (bool)value.Value!,
            static value => value.Kind == CompiledValueKind.Boolean && value.Value is bool);
        registry.RegisterKind("label", static () => new Label());
        registry.RegisterBuiltInButtonKind();
        registry.RegisterProperty("button", "component-action-click", CompiledValueKind.String,
            static (_, _) => { },
            static value => value.Kind == CompiledValueKind.String && value.Value is string name && CompiledUiCodec.IsValidTemplateFieldName(name));
        registry.RegisterFormButtonMarker("default-button", CompiledFormButtonRole.Default);
        registry.RegisterFormButtonMarker("cancel-button", CompiledFormButtonRole.Cancel);
        registry.RegisterKind("togglebutton", static () => new ToggleButton(string.Empty));
        registry.RegisterKind("toolbar", static () => new ToolBar());
        registry.RegisterProperty("toolbar", "overflow-enabled", CompiledValueKind.Boolean,
            static (element, value) => ((ToolBar)element).IsOverflowEnabled = (bool)value.Value!,
            static value => value.Kind == CompiledValueKind.Boolean && value.Value is bool);
        registry.RegisterKind("linklabel", static () => new LinkLabel());
        registry.RegisterProperty("linklabel", "text", CompiledValueKind.String,
            static (element, value) => ((LinkLabel)element).Text = (string)value.Value!,
            static value => value.Kind == CompiledValueKind.String && value.Value is string text && LinkLabel.IsValidText(text));
        registry.RegisterKind("colourfield", static () => new ColourField());
        registry.RegisterProperty("colourfield", "text", CompiledValueKind.String,
            static (element, value) => ((ColourField)element).Editor.Text = (string)value.Value!,
            static value => value.Kind == CompiledValueKind.String && value.Value is string text && IsValidTextBoxText(text));
        registry.RegisterKind("image", static () => new Image());
        registry.RegisterProperty("image", "png-base64", CompiledValueKind.String,
            static (element, value) => ((Image)element).Source = CanonicalPngPayload.DecodeImage((string)value.Value!),
            static value => value.Kind == CompiledValueKind.String && value.Value is string payload && CanonicalPngPayload.IsValid(payload));
        registry.RegisterKind<UiElement>("filebrowser", static () => throw new InvalidOperationException("The authored FileBrowser requires an ordinary hosted UiForm."));
        registry.RegisterBuiltInTimePickerKind();
        registry.RegisterProperty("timepicker", "selected-time", CompiledValueKind.String,
            static (_, _) => { },
            static value => value.Kind == CompiledValueKind.String && value.Value is string text && CompiledUiCodec.TryParseCanonicalTime(text, out _));
        registry.RegisterProperty("timepicker", "picker-mode", CompiledValueKind.String,
            static (_, _) => { },
            static value => value.Kind == CompiledValueKind.String && value.Value is "masked");
        registry.RegisterProperty("timepicker", "time-precision", CompiledValueKind.String,
            static (_, _) => { },
            static value => value.Kind == CompiledValueKind.String && value.Value is "minutes" or "seconds");
        registry.RegisterKind("colourpicker", static () => new ColourPicker(new RgbColor(0, 0, 0)));
        registry.RegisterProperty("colourpicker", "selected-colour", CompiledValueKind.RgbColor,
            static (element, value) => ((ColourPicker)element).SelectedColour = (RgbColor)value.Value!,
            static value => value.Kind == CompiledValueKind.RgbColor && value.Value is RgbColor);
        registry.RegisterBuiltInDatePickerKind();
        registry.RegisterProperty("datepicker", "selected-date", CompiledValueKind.String,
            static (element, value) => ((DatePicker)element).SelectedDate = DateOnly.ParseExact((string)value.Value!, "yyyy-MM-dd", CultureInfo.InvariantCulture),
            static value => value.Kind == CompiledValueKind.String && value.Value is string date && CompiledUiCodec.TryParseCanonicalDate(date, out _));
        registry.RegisterProperty("datepicker", "picker-mode", CompiledValueKind.String,
            static (_, _) => { },
            static value => value.Kind == CompiledValueKind.String && value.Value is "masked");
        registry.RegisterBuiltInCalendarKind();
        registry.RegisterProperty("calendar", "model", CompiledValueKind.String,
            static (element, value) =>
            {
                CalendarCompiledModel model = CalendarCompiledModel.Parse((string)value.Value!);
                Calendar calendar = (Calendar)element;
                calendar.SelectedDate = model.SelectedDate;
                calendar.DisplayMonth = model.DisplayMonth;
            },
            static value => value.Kind == CompiledValueKind.String && value.Value is string json && CalendarCompiledModel.IsValidJson(json));
        registry.RegisterKind("checkbox", static () => new CheckBox());
        registry.RegisterBuiltInRadioButtonKind();
        registry.RegisterProperty("radiobutton", "group-key", CompiledValueKind.String,
            static (element, value) => ((RadioButton)element).VerifyCompiledGroupKey((string)value.Value!),
            static value => value.Kind == CompiledValueKind.String && value.Value is string key && !string.IsNullOrWhiteSpace(key));
        registry.RegisterProperty("radiobutton", "is-checked", CompiledValueKind.Boolean,
            static (element, value) => ((RadioButton)element).StageCompiledInitialChecked((bool)value.Value!),
            static value => value.Kind == CompiledValueKind.Boolean && value.Value is bool);
        registry.RegisterProperty("radiobutton", "is-enabled", CompiledValueKind.Boolean,
            static (element, value) => element.IsEnabled = (bool)value.Value!,
            static value => value.Kind == CompiledValueKind.Boolean && value.Value is bool);
        registry.RegisterProperty("radiobutton", "is-tab-stop", CompiledValueKind.Boolean,
            static (element, value) => ((RadioButton)element).IsTabStop = (bool)value.Value!,
            static value => value.Kind == CompiledValueKind.Boolean && value.Value is bool);
        registry.RegisterKind("textbox", static () => new TextBox());
        registry.RegisterBuiltInTextEditorKind();
        if (registry.Kinds["textarea"].BuiltInTextEditor)
            registry.RegisterProperty("textarea", "word-wrap", CompiledValueKind.Boolean,
                static (element, value) => ((TextEditor)element).WordWrap = (bool)value.Value!,
                static value => value.Kind == CompiledValueKind.Boolean && value.Value is bool);
        registry.RegisterKind("progress", static () => new ProgressBar());
        registry.RegisterBuiltInSliderKind();
        registry.RegisterBuiltInRatingKind();
        registry.RegisterProperty("rating", "maximum", CompiledValueKind.Number,
            static (element, value) => ((Rating)element).Maximum = (int)(double)value.Value!,
            static value => value.Value is double maximum && double.IsFinite(maximum) && maximum > 0 && maximum <= int.MaxValue && Math.Truncate(maximum) == maximum);
        registry.RegisterProperty("rating", "value", CompiledValueKind.Number,
            static (element, value) => ((Rating)element).Value = (int)(double)value.Value!,
            static value => value.Value is double rating && double.IsFinite(rating) && rating >= int.MinValue && rating <= int.MaxValue && Math.Truncate(rating) == rating);
        registry.RegisterProperty("rating", "is-enabled", CompiledValueKind.Boolean,
            static (element, value) => element.IsEnabled = (bool)value.Value!,
            static value => value.Kind == CompiledValueKind.Boolean && value.Value is bool);
        registry.RegisterProperty("rating", "is-tab-stop", CompiledValueKind.Boolean,
            static (element, value) => ((Rating)element).IsTabStop = (bool)value.Value!,
            static value => value.Kind == CompiledValueKind.Boolean && value.Value is bool);
        registry.RegisterBuiltInRangeSliderKind();
        registry.RegisterKind("numericupdown", static () => NumericUpDown.CreatePendingCompiled(CultureInfo.CurrentCulture));
        registry.RegisterKind("splitcontainer", static () => new SplitContainer());
        registry.RegisterProperty("splitcontainer", "orientation", CompiledValueKind.String,
            static (element, value) => ((SplitContainer)element).Orientation = (string)value.Value! switch
            {
                "left-right" => SplitOrientation.LeftRight,
                "top-bottom" => SplitOrientation.TopBottom,
                _ => throw new InvalidDataException("A compiled SplitContainer orientation is invalid.")
            },
            static value => value.Kind == CompiledValueKind.String && value.Value is string orientation && orientation is "left-right" or "top-bottom");
        registry.RegisterProperty("splitcontainer", "collapsed-pane", CompiledValueKind.String,
            static (element, value) => ((SplitContainer)element).CollapsedPane = (string)value.Value! switch
            {
                "none" => SplitPaneCollapse.None,
                "first" => SplitPaneCollapse.First,
                "second" => SplitPaneCollapse.Second,
                _ => throw new InvalidDataException("A compiled SplitContainer collapsed pane is invalid.")
            },
            static value => value.Kind == CompiledValueKind.String && value.Value is string pane && pane is "none" or "first" or "second");
        foreach (string propertyName in new[] { "preferred-first-size", "first-pane-minimum", "second-pane-minimum", "divider-thickness" })
            registry.RegisterProperty("splitcontainer", propertyName, CompiledValueKind.Number,
                (element, value) =>
                {
                    var split = (SplitContainer)element;
                    double number = (double)value.Value!;
                    switch (propertyName)
                    {
                        case "preferred-first-size": split.PreferredFirstSize = number; break;
                        case "first-pane-minimum": split.FirstPaneMinimum = number; break;
                        case "second-pane-minimum": split.SecondPaneMinimum = number; break;
                        case "divider-thickness": split.DividerThickness = number; break;
                    }
                },
                propertyName == "divider-thickness"
                    ? static value => value.Kind == CompiledValueKind.Number && value.Value is double number && double.IsFinite(number) && number > 0
                    : static value => value.Kind == CompiledValueKind.Number && value.Value is double number && double.IsFinite(number) && number >= 0);
        foreach (string propertyName in new[] { "value", "minimum", "maximum", "increment" })
            registry.RegisterProperty("numericupdown", propertyName, CompiledValueKind.Decimal,
                (element, value) => ((NumericUpDown)element).StageCompiledValue(propertyName, (decimal)value.Value!),
                static value => value.Kind == CompiledValueKind.Decimal && value.Value is decimal);
        foreach (string propertyName in new[] { "is-enabled", "is-tab-stop" })
            registry.RegisterProperty("numericupdown", propertyName, CompiledValueKind.Boolean,
                (element, value) => ((NumericUpDown)element).StageCompiledState(propertyName, (bool)value.Value!),
                static value => value.Kind == CompiledValueKind.Boolean && value.Value is bool);
        registry.RegisterEvent("numericupdown", "ValueChanged", static (element, handler) =>
        {
            EventHandler<NumericValueChangedEventArgs> typedHandler = (sender, args) => handler(sender, args);
            ((NumericUpDown)element).ValueChanged += typedHandler;
        });
        registry.RegisterKind("tabview", TabView.CreateForCompiledLoading);
        registry.RegisterKind("select", DropDownList.CreateForCompiledLoading);
        registry.RegisterKind("splitbutton", static () => new SplitButton());
        registry.RegisterProperty("splitbutton", "is-enabled", CompiledValueKind.Boolean,
            static (element, value) => element.IsEnabled = (bool)value.Value!,
            static value => value.Kind == CompiledValueKind.Boolean && value.Value is bool);
        registry.RegisterProperty("splitbutton", "is-tab-stop", CompiledValueKind.Boolean,
            static (element, value) => ((SplitButton)element).IsTabStop = (bool)value.Value!,
            static value => value.Kind == CompiledValueKind.Boolean && value.Value is bool);
        registry.RegisterEvent("splitbutton", "Click", static (element, handler) => ((SplitButton)element).Click += handler);
        registry.RegisterProperty("select", "options", CompiledValueKind.String,
            static (e, v) => ((DropDownList)e).SetCompiledOptions((string)v.Value!),
            static v => v.Kind == CompiledValueKind.String && v.Value is string json && DropDownList.IsValidCompiledOptions(json));
        registry.RegisterEvent("select", "SelectionChanged",
            static (element, handler) => ((DropDownList)element).SelectionChanged += (sender, args) => handler(sender, args));
        foreach (string kind in new[] { "textbox", "textarea", "button", "splitbutton", "checkbox", "radiobutton", "slider", "rating", "rangeslider", "select", "component" })
            registry.RegisterAutofocusMarker(kind);
        registry.RegisterBuiltInComboBox();
        registry.RegisterProperty("combobox", "model", CompiledValueKind.String,
            static (element, value) => ((ComboBox)element).VerifyCompiledSourceModel((string)value.Value!),
            static value => value.Kind == CompiledValueKind.String && value.Value is string json && ComboBox.IsValidCompiledSourceModel(json));
        registry.RegisterEvent("combobox", "ValueChanged", static (element, handler) =>
        {
            EventHandler<ComboBoxValueChangedEventArgs> typedHandler = (sender, args) => handler(sender, args);
            ((ComboBox)element).ValueChanged += typedHandler;
        });
        registry.RegisterKind("treeview", TreeView.CreateForCompiledLoading);
        registry.RegisterProperty("treeview", "model", CompiledValueKind.String,
            static (e, v) => ((TreeView)e).SetCompiledModel((string)v.Value!),
            static v => v.Kind == CompiledValueKind.String && v.Value is string json && TreeView.IsValidCompiledModel(json));
        foreach (string propertyName in new[] { "is-enabled", "is-tab-stop" })
            registry.RegisterProperty("treeview", propertyName, CompiledValueKind.Boolean,
                (element, value) => ((TreeView)element).StageCompiledState(propertyName, (bool)value.Value!),
                static value => value.Kind == CompiledValueKind.Boolean && value.Value is bool);
        registry.RegisterKind("listbox", static () => new ListBox());
        registry.RegisterProperty("listbox", "model", CompiledValueKind.String,
            static (element, value) => ((ListBox)element).SetCompiledModel((string)value.Value!),
            static value => value.Kind == CompiledValueKind.String && value.Value is string json && ListBoxCompiledModel.IsValidCompiledModel(json));
        registry.RegisterProperty("listbox", "item-template", CompiledValueKind.String, static (_, _) => { },
            static value => value.Kind == CompiledValueKind.String && value.Value is string key && CompiledComponentRegistration.IsValidKey(key));
        registry.RegisterProperty("listbox", "item-text", CompiledValueKind.String, static (_, _) => { },
            static value => value.Kind == CompiledValueKind.String && value.Value is string field && CompiledUiCodec.IsValidTemplateFieldName(field));
        registry.RegisterProperty("listbox", "item-template-resource", CompiledValueKind.String, static (_, _) => { },
            static value => value.Kind == CompiledValueKind.String && value.Value is string resourceName && !string.IsNullOrWhiteSpace(resourceName));
        registry.RegisterProperty("listbox", "check-boxes", CompiledValueKind.Boolean,
            static (element, value) => ((ListBox)element).CheckBoxes = (bool)value.Value!,
            static value => value.Kind == CompiledValueKind.Boolean && value.Value is bool);
        registry.RegisterProperty("listbox", "is-enabled", CompiledValueKind.Boolean,
            static (element, value) => ((ListBox)element).IsEnabled = (bool)value.Value!,
            static value => value.Kind == CompiledValueKind.Boolean && value.Value is bool);
        registry.RegisterProperty("listbox", "is-tab-stop", CompiledValueKind.Boolean,
            static (element, value) => ((ListBox)element).IsTabStop = (bool)value.Value!,
            static value => value.Kind == CompiledValueKind.Boolean && value.Value is bool);
        registry.RegisterKind("domainupdown", static () => new DomainUpDown(Array.Empty<string>()));
        registry.RegisterProperty("domainupdown", "model", CompiledValueKind.String,
            static (element, value) =>
            {
                DomainUpDownCompiledModel model = DomainUpDownCompiledModel.Parse((string)value.Value!);
                ((DomainUpDown)element).SetItems(model.Items, model.SelectedIndex);
            });
        registry.RegisterBuiltInBarChartKind();
        registry.RegisterProperty("barchart", "model", CompiledValueKind.String,
            static (_, _) => { });
        registry.RegisterBuiltInListViewKind();
        registry.RegisterProperty("listview", "model", CompiledValueKind.String,
            static (_, _) => { },
            static value => value.Kind == CompiledValueKind.String && value.Value is string json && ListViewCompiledModel.IsValid(json));
        registry.RegisterProperty("listview", "is-enabled", CompiledValueKind.Boolean,
            static (element, value) => ((ListView)element).IsEnabled = (bool)value.Value!,
            static value => value.Kind == CompiledValueKind.Boolean && value.Value is bool);
        registry.RegisterProperty("listview", "is-tab-stop", CompiledValueKind.Boolean,
            static (element, value) => ((ListView)element).IsTabStop = (bool)value.Value!,
            static value => value.Kind == CompiledValueKind.Boolean && value.Value is bool);
        registry.RegisterBuiltInPropertyGridKind();
        registry.RegisterProperty("propertygrid", "model", CompiledValueKind.String,
            static (_, _) => { });
        registry.RegisterBuiltInDataGridKind();
        registry.RegisterProperty("datagrid", "model", CompiledValueKind.String,
            static (_, _) => { });
        registry.RegisterBuiltInStatusBarKind();
        registry.RegisterProperty("statusbar", "model", CompiledValueKind.String,
            static (_, _) => { });
        registry.RegisterKind("richtextview", static () => new RichTextView(Array.Empty<RichTextRun>()));
        registry.RegisterProperty("richtextview", "model", CompiledValueKind.String,
            static (element, value) => ((RichTextView)element).SetRuns(RichTextViewCompiledModel.Parse((string)value.Value!).Runs));
        registry.RegisterBuiltInScrollPanelKind();
        registry.RegisterProperty("scrollpanel", "viewport-height", CompiledValueKind.Number,
            static (element, value) => ((ScrollPanel)element).VerifyCompiledViewportHeight((double)value.Value!),
            static value => value.Kind == CompiledValueKind.Number && value.Value is double height && double.IsFinite(height) && height > 0);
        registry.RegisterProperty("scrollpanel", "horizontal-scroll-bar", CompiledValueKind.Boolean,
            static (_, _) => { }, static value => value.Kind == CompiledValueKind.Boolean && value.Value is bool);
        registry.RegisterBuiltInAuthoredScrollKinds();
        registry.RegisterProperty("tabview", "page-titles", CompiledValueKind.String,
            static (e, v) => ((TabView)e).SetCompiledPageTitles((string)v.Value!),
            static v => v.Kind == CompiledValueKind.String && v.Value is string json && IsValidTabViewTitles(json));
        registry.RegisterProperty("tabview", "selected-index", CompiledValueKind.Number,
            static (e, v) => ((TabView)e).SetCompiledSelectedIndex((double)v.Value!),
            static v => v.Kind == CompiledValueKind.Number && v.Value is double number && double.IsFinite(number) && number >= 0 && number <= int.MaxValue && Math.Truncate(number) == number);
        registry.RegisterProperty("tabview", "show-close-buttons", CompiledValueKind.Boolean,
            static (e, v) => ((TabView)e).SetCompiledShowCloseButtons((bool)v.Value!),
            static v => v.Kind == CompiledValueKind.Boolean && v.Value is bool);
        registry.RegisterProperty("tabview", "allow-reordering", CompiledValueKind.Boolean,
            static (e, v) => ((TabView)e).SetCompiledAllowReordering((bool)v.Value!),
            static v => v.Kind == CompiledValueKind.Boolean && v.Value is bool);
        registry.RegisterProperty("label", "is-enabled", CompiledValueKind.Boolean,
            static (e, v) => ((Label)e).IsEnabled = (bool)v.Value!,
            static v => v.Kind == CompiledValueKind.Boolean && v.Value is bool);
        registry.RegisterProperty("label", "text-field", CompiledValueKind.String,
            static (_, _) => { },
            static value => value.Kind == CompiledValueKind.String && value.Value is string name && CompiledUiCodec.IsValidTemplateFieldName(name));
        registry.RegisterProperty("togglebutton", "is-checked", CompiledValueKind.Boolean,
            static (element, value) => ((ToggleButton)element).IsChecked = (bool)value.Value!,
            static value => value.Kind == CompiledValueKind.Boolean && value.Value is bool);
        registry.RegisterProperty("togglebutton", "is-enabled", CompiledValueKind.Boolean,
            static (element, value) => element.IsEnabled = (bool)value.Value!,
            static value => value.Kind == CompiledValueKind.Boolean && value.Value is bool);
        registry.RegisterProperty("togglebutton", "is-tab-stop", CompiledValueKind.Boolean,
            static (element, value) => ((ToggleButton)element).IsTabStop = (bool)value.Value!,
            static value => value.Kind == CompiledValueKind.Boolean && value.Value is bool);
        registry.RegisterProperty("button", "is-enabled", CompiledValueKind.Boolean,
            static (e, v) => e.IsEnabled = (bool)v.Value!,
            static v => v.Kind == CompiledValueKind.Boolean && v.Value is bool);
        registry.RegisterProperty("button", "authored-menu", CompiledValueKind.String,
            static (element, value) =>
            {
                Button button = (Button)element;
                button.AuthoredMenuJson = (string)value.Value!;
                button.SetMenuBarHeaderStyleState(role: true, open: false);
            },
            static value => value.Kind == CompiledValueKind.String && value.Value is string json && AuthoredMenuModel.IsBoundedJsonString(json));
        registry.RegisterProperty("checkbox", "is-enabled", CompiledValueKind.Boolean,
            static (e, v) => e.IsEnabled = (bool)v.Value!,
            static v => v.Kind == CompiledValueKind.Boolean && v.Value is bool);
        registry.RegisterProperty("checkbox", "is-checked", CompiledValueKind.Boolean,
            static (e, v) => ((CheckBox)e).IsChecked = (bool)v.Value!,
            static v => v.Kind == CompiledValueKind.Boolean && v.Value is bool);
        registry.RegisterProperty("checkbox", "check-mode", CompiledValueKind.String,
            static (e, v) =>
            {
                CheckBox checkBox = (CheckBox)e;
                switch ((string)v.Value!)
                {
                    case "three-state": checkBox.ThreeState = true; break;
                    case "three-state-indeterminate":
                        checkBox.ThreeState = true;
                        checkBox.CheckState = CheckBoxCheckState.Indeterminate;
                        break;
                    case "switch-three-state":
                        checkBox.Appearance = CheckBoxAppearance.Switch;
                        checkBox.ThreeState = true;
                        break;
                    case "switch-three-state-indeterminate":
                        checkBox.Appearance = CheckBoxAppearance.Switch;
                        checkBox.ThreeState = true;
                        checkBox.CheckState = CheckBoxCheckState.Indeterminate;
                        break;
                    case "switch": checkBox.Appearance = CheckBoxAppearance.Switch; break;
                }
            },
            static v => v.Kind == CompiledValueKind.String && (v.Value is "three-state" or "three-state-indeterminate" or "switch" or "switch-three-state" or "switch-three-state-indeterminate"));
        registry.RegisterProperty("textbox", "is-enabled", CompiledValueKind.Boolean,
            static (e, v) => e.IsEnabled = (bool)v.Value!,
            static v => v.Kind == CompiledValueKind.Boolean && v.Value is bool);
        registry.RegisterProperty("textbox", "is-password", CompiledValueKind.Boolean,
            static (e, v) => ((TextBox)e).IsPassword = (bool)v.Value!,
            static v => v.Kind == CompiledValueKind.Boolean && v.Value is bool);
        registry.RegisterProperty("textarea", "is-enabled", CompiledValueKind.Boolean,
            static (e, v) => e.IsEnabled = (bool)v.Value!,
            static v => v.Kind == CompiledValueKind.Boolean && v.Value is bool);
        registry.RegisterProperty("textbox", "is-read-only", CompiledValueKind.Boolean,
            static (e, v) => ((TextBox)e).IsReadOnly = (bool)v.Value!,
            static v => v.Kind == CompiledValueKind.Boolean && v.Value is bool);
        registry.RegisterProperty("textarea", "is-read-only", CompiledValueKind.Boolean,
            static (e, v) => ((TextEditor)e).IsReadOnly = (bool)v.Value!,
            static v => v.Kind == CompiledValueKind.Boolean && v.Value is bool);
        registry.RegisterProperty("slider", "is-enabled", CompiledValueKind.Boolean,
            static (e, v) => e.IsEnabled = (bool)v.Value!,
            static v => v.Kind == CompiledValueKind.Boolean && v.Value is bool);
        registry.RegisterProperty("rangeslider", "is-enabled", CompiledValueKind.Boolean,
            static (e, v) => e.IsEnabled = (bool)v.Value!,
            static v => v.Kind == CompiledValueKind.Boolean && v.Value is bool);
        registry.RegisterProperty("select", "is-enabled", CompiledValueKind.Boolean,
            static (e, v) => e.IsEnabled = (bool)v.Value!,
            static v => v.Kind == CompiledValueKind.Boolean && v.Value is bool);
        registry.RegisterProperty("button", "is-tab-stop", CompiledValueKind.Boolean,
            static (e, v) => ((Button)e).IsTabStop = (bool)v.Value!,
            static v => v.Kind == CompiledValueKind.Boolean && v.Value is bool);
        registry.RegisterProperty("button", "icon-png", CompiledValueKind.String,
            static (element, value) => ((Button)element).Icon = CanonicalPngPayload.DecodeImage((string)value.Value!),
            static value => value.Kind == CompiledValueKind.String && value.Value is string);
        registry.RegisterProperty("label", "icon-png", CompiledValueKind.String,
            static (element, value) => ((Label)element).Icon = CanonicalPngPayload.DecodeImage((string)value.Value!),
            static value => value.Kind == CompiledValueKind.String && value.Value is string);
        registry.RegisterProperty("button", "icon-svg", CompiledValueKind.String,
            static (element, value) => ((Button)element).Icon = CanonicalSvgPayload.DecodeImage((string)value.Value!),
            static value => value.Kind == CompiledValueKind.String && value.Value is string);
        registry.RegisterProperty("label", "icon-svg", CompiledValueKind.String,
            static (element, value) => ((Label)element).Icon = CanonicalSvgPayload.DecodeImage((string)value.Value!),
            static value => value.Kind == CompiledValueKind.String && value.Value is string);
        registry.RegisterProperty("checkbox", "is-tab-stop", CompiledValueKind.Boolean,
            static (e, v) => ((CheckBox)e).IsTabStop = (bool)v.Value!,
            static v => v.Kind == CompiledValueKind.Boolean && v.Value is bool);
        registry.RegisterProperty("textbox", "is-tab-stop", CompiledValueKind.Boolean,
            static (e, v) => ((TextBox)e).IsTabStop = (bool)v.Value!,
            static v => v.Kind == CompiledValueKind.Boolean && v.Value is bool);
        registry.RegisterProperty("textarea", "is-tab-stop", CompiledValueKind.Boolean,
            static (e, v) => ((TextEditor)e).IsTabStop = (bool)v.Value!,
            static v => v.Kind == CompiledValueKind.Boolean && v.Value is bool);
        registry.RegisterProperty("slider", "is-tab-stop", CompiledValueKind.Boolean,
            static (e, v) => ((Slider)e).IsTabStop = (bool)v.Value!,
            static v => v.Kind == CompiledValueKind.Boolean && v.Value is bool);
        registry.RegisterProperty("rangeslider", "is-tab-stop", CompiledValueKind.Boolean,
            static (e, v) => ((RangeSlider)e).IsTabStop = (bool)v.Value!,
            static v => v.Kind == CompiledValueKind.Boolean && v.Value is bool);
        registry.RegisterProperty("select", "is-tab-stop", CompiledValueKind.Boolean,
            static (e, v) => ((DropDownList)e).IsTabStop = (bool)v.Value!,
            static v => v.Kind == CompiledValueKind.Boolean && v.Value is bool);
        registry.RegisterProperty("element", "table-column-span", CompiledValueKind.Number,
            static (e, v) => e.TableColumnSpan = (int)(double)v.Value!,
            static v => v.Kind == CompiledValueKind.Number && v.Value is double number && double.IsFinite(number) &&
                number >= 1 && number <= 1000 && Math.Truncate(number) == number);
        registry.RegisterProperty("element", "table-row-span", CompiledValueKind.Number,
            static (e, v) => e.TableRowSpan = (int)(double)v.Value!,
            static v => v.Kind == CompiledValueKind.Number && v.Value is double number && double.IsFinite(number) &&
                number >= 1 && number <= 65534 && Math.Truncate(number) == number);
        registry.RegisterProperty("label", "font-family", CompiledValueKind.String,
            static (e, v) => ((Label)e).FontFamily = string.IsNullOrEmpty((string)v.Value!) ? null : (string)v.Value!);
        registry.RegisterProperty("label", "label-for", CompiledValueKind.String,
            static (e, v) => ((Label)e).StageTargetId((string)v.Value!),
            static v => v.Kind == CompiledValueKind.String && v.Value is string);
        registry.RegisterProperty("textbox", "text", CompiledValueKind.String,
            static (e, v) => ((TextBox)e).Text = (string)v.Value!,
            static v => v.Value is string text && IsValidTextBoxText(text));
        registry.RegisterProperty("textbox", "component-property-value", CompiledValueKind.String,
            static (_, _) => { },
            static value => value.Kind == CompiledValueKind.String && value.Value is string name && CompiledUiCodec.IsValidTemplateFieldName(name));
        registry.RegisterProperty("textbox", "component-property-placeholder", CompiledValueKind.String,
            static (_, _) => { },
            static value => value.Kind == CompiledValueKind.String && value.Value is string name && CompiledUiCodec.IsValidTemplateFieldName(name));
        registry.RegisterProperty("textarea", "text", CompiledValueKind.String,
            static (e, v) => ((TextEditor)e).Text = (string)v.Value!,
            static v => v.Value is string);
        registry.RegisterProperty("textarea", "highlight-language", CompiledValueKind.String,
            static (_, _) => { },
            static v => v.Kind == CompiledValueKind.String && v.Value is string language && language is "csharp" or "html" or "css");
        registry.RegisterProperty("textarea", "highlight-palette", CompiledValueKind.String,
            static (_, _) => { },
            static v => v.Kind == CompiledValueKind.String && v.Value is string palette && palette is "theme" or "light" or "dark");
        registry.RegisterProperty("textbox", "placeholder", CompiledValueKind.String,
            static (e, v) => ((TextBox)e).Placeholder = (string)v.Value!,
            static v => v.Value is string text && IsValidTextBoxText(text));
        registry.RegisterProperty("textarea", "placeholder", CompiledValueKind.String,
            static (e, v) => ((TextEditor)e).Placeholder = (string)v.Value!,
            static v => v.Value is string text && Gubb.Utf16Text.IsWellFormed(text));
        registry.RegisterProperty("textbox", "max-length", CompiledValueKind.Number,
            static (e, v) => ((TextBox)e).MaxLength = (int)(double)v.Value!,
            static v => v.Value is double number && double.IsFinite(number) && number >= 0 && number <= int.MaxValue && Math.Truncate(number) == number);
        registry.RegisterProperty("textbox", "size-in-characters", CompiledValueKind.Number,
            static (e, v) => ((TextBox)e).SizeInCharacters = (int)(double)v.Value!,
            static v => v.Value is double number && double.IsFinite(number) && number >= 1 && number <= int.MaxValue && Math.Truncate(number) == number);
        registry.RegisterProperty("textarea", "max-length", CompiledValueKind.Number,
            static (e, v) => ((TextEditor)e).MaxLength = (int)(double)v.Value!,
            static v => v.Value is double number && double.IsFinite(number) && number >= 0 && number <= int.MaxValue && Math.Truncate(number) == number);
        registry.RegisterProperty("progress", "value", CompiledValueKind.Number,
            static (e, v) => ((ProgressBar)e).Value = (int)(double)v.Value!,
            static v => v.Value is double number && double.IsFinite(number) && number >= int.MinValue && number <= int.MaxValue && Math.Truncate(number) == number);
        registry.RegisterProperty("progress", "indeterminate", CompiledValueKind.Boolean,
            static (e, v) => ((ProgressBar)e).Mode = (bool)v.Value! ? ProgressBarMode.Indeterminate : ProgressBarMode.Determinate,
            static v => v.Kind == CompiledValueKind.Boolean && v.Value is bool);
        registry.RegisterProperty("progress", "is-enabled", CompiledValueKind.Boolean,
            static (e, v) => e.IsEnabled = (bool)v.Value!,
            static v => v.Kind == CompiledValueKind.Boolean && v.Value is bool);
        registry.RegisterProperty("slider", "value", CompiledValueKind.Number,
            static (e, v) => ((Slider)e).Value = (int)(double)v.Value!,
            static v => v.Value is double number && double.IsFinite(number) && number >= int.MinValue && number <= int.MaxValue && Math.Truncate(number) == number);
        foreach (string propertyName in new[] { "minimum", "maximum", "lower-value", "upper-value" })
            registry.RegisterProperty("rangeslider", propertyName, CompiledValueKind.Number,
                static (_, _) => { },
                static v => v.Value is double number && double.IsFinite(number) && number >= int.MinValue && number <= int.MaxValue && Math.Truncate(number) == number);
        foreach (string propertyName in new[] { "minimum", "maximum" })
            registry.RegisterProperty("slider", propertyName, CompiledValueKind.Number,
                static (_, _) => { },
                static v => v.Value is double number && double.IsFinite(number) && number >= int.MinValue && number <= int.MaxValue && Math.Truncate(number) == number);
        registry.RegisterEvent("button", "Click", static (e, handler) => ((Button)e).Click += handler);
        registry.RegisterEvent("linklabel", "Click", static (e, handler) => ((LinkLabel)e).Click += handler);
        registry.RegisterEvent("textbox", "TextChanged", static (e, handler) => ((TextBox)e).TextChanged += handler);
        registry.RegisterEvent("textarea", "TextChanged", static (e, handler) => ((TextEditor)e).TextChanged += handler);
        registry.RegisterEvent("rangeslider", "SelectionChanged",
            static (element, handler) => ((RangeSlider)element).SelectionChanged += (sender, args) => handler(sender, args));
        registry.RegisterStyleProperty("color", StyleProperties.Color, CompiledValueKind.NullableRgbaColor,
            static v => v.Value is RgbaColor colour ? colour : throw new InvalidDataException("The CSS color value is missing."));
        registry.RegisterStyleProperty("opacity", StyleProperties.Opacity, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty("transform", StyleProperties.Transform, CompiledValueKind.String,
            static v =>
            {
                string text = (string)v.Value!;
                try
                {
                    TransformList parsed = TransformList.ParseCss(text);
                    if (!string.Equals(text, parsed.ToCssString(), StringComparison.Ordinal))
                        throw new InvalidDataException("The compiled transform list is not canonical.");
                    return parsed;
                }
                catch (Exception error) when (error is FormatException or ArgumentException or OverflowException)
                {
                    throw new InvalidDataException("The compiled transform value is invalid.", error);
                }
            });
        registry.RegisterStyleProperty("filter", StyleProperties.FilterBlur, CompiledValueKind.String,
            static v => ParseCompiledBlur((string)v.Value!));
        registry.RegisterStyleProperty("backdrop-filter", StyleProperties.BackdropFilterBlur, CompiledValueKind.String,
            static v => ParseCompiledBlur((string)v.Value!));
        registry.RegisterStyleProperty(StyleProperties.SliderTrackColor.Name, StyleProperties.SliderTrackColor, CompiledValueKind.RgbColor,
            static v => (RgbColor)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.SliderFocusOutlineColor.Name, StyleProperties.SliderFocusOutlineColor, CompiledValueKind.RgbColor,
            static v => (RgbColor)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.SplitterGripInk.Name, StyleProperties.SplitterGripInk, CompiledValueKind.RgbColor,
            static v => (RgbColor)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.SplitterGripVisible.Name, StyleProperties.SplitterGripVisible, CompiledValueKind.Boolean,
            static v => (bool)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.SplitterGripMarkLength.Name, StyleProperties.SplitterGripMarkLength, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.SplitterGripMarkThickness.Name, StyleProperties.SplitterGripMarkThickness, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.SplitterGripMarkGap.Name, StyleProperties.SplitterGripMarkGap, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.BarChartAxisInk.Name, StyleProperties.BarChartAxisInk, CompiledValueKind.RgbColor,
            static v => (RgbColor)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.BarChartLabelInk.Name, StyleProperties.BarChartLabelInk, CompiledValueKind.NullableRgbColor,
            static v => (RgbColor?)v.Value);
        registry.RegisterStyleProperty(StyleProperties.BarChartSeriesInk.Name, StyleProperties.BarChartSeriesInk, CompiledValueKind.NullableRgbColor,
            static v => (RgbColor?)v.Value);
        registry.RegisterStyleProperty(StyleProperties.BarChartAxisThickness.Name, StyleProperties.BarChartAxisThickness, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.BarChartValueBand.Name, StyleProperties.BarChartValueBand, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.BarChartLabelBand.Name, StyleProperties.BarChartLabelBand, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.BarChartBandGap.Name, StyleProperties.BarChartBandGap, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.BarChartBarInset.Name, StyleProperties.BarChartBarInset, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.ChoiceFaceColor.Name, StyleProperties.ChoiceFaceColor, CompiledValueKind.NullableRgbColor,
            static v => (RgbColor?)v.Value);
        registry.RegisterStyleProperty(StyleProperties.ChoiceEdgeColor.Name, StyleProperties.ChoiceEdgeColor, CompiledValueKind.NullableRgbColor,
            static v => (RgbColor?)v.Value);
        registry.RegisterStyleProperty(StyleProperties.ChoiceFarEdgeColor.Name, StyleProperties.ChoiceFarEdgeColor, CompiledValueKind.NullableRgbColor,
            static v => (RgbColor?)v.Value);
        registry.RegisterStyleProperty(StyleProperties.ChoiceMarkColor.Name, StyleProperties.ChoiceMarkColor, CompiledValueKind.NullableRgbColor,
            static v => (RgbColor?)v.Value);
        registry.RegisterStyleProperty(StyleProperties.ChoiceMarkImage.Name, StyleProperties.ChoiceMarkImage, CompiledValueKind.String,
            static v => DecodeCompiledIconImageOrNone((string)v.Value!));
        registry.RegisterStyleProperty(StyleProperties.ListBoxFileImage.Name, StyleProperties.ListBoxFileImage, CompiledValueKind.String,
            static v => DecodeCompiledIconImageOrNone((string)v.Value!));
        registry.RegisterStyleProperty(StyleProperties.ListBoxFolderImage.Name, StyleProperties.ListBoxFolderImage, CompiledValueKind.String,
            static v => DecodeCompiledIconImageOrNone((string)v.Value!));
        registry.RegisterStyleProperty(StyleProperties.ListBoxRowIconLeading.Name, StyleProperties.ListBoxRowIconLeading, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.ListBoxRowIconSize.Name, StyleProperties.ListBoxRowIconSize, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.ListBoxRowTextOffset.Name, StyleProperties.ListBoxRowTextOffset, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.ControlFocusMarkColor.Name, StyleProperties.ControlFocusMarkColor, CompiledValueKind.NullableRgbColor,
            static v => (RgbColor?)v.Value);
        registry.RegisterStyleProperty(StyleProperties.CheckBoxFocusFallbackColor.Name, StyleProperties.CheckBoxFocusFallbackColor, CompiledValueKind.RgbColor, static v => (RgbColor)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.RadioButtonFocusFallbackColor.Name, StyleProperties.RadioButtonFocusFallbackColor, CompiledValueKind.RgbColor, static v => (RgbColor)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.ChoiceMarkerSize.Name, StyleProperties.ChoiceMarkerSize, CompiledValueKind.Number, static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.ChoiceMarkerInset.Name, StyleProperties.ChoiceMarkerInset, CompiledValueKind.Number, static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.ChoiceMarkerEdge.Name, StyleProperties.ChoiceMarkerEdge, CompiledValueKind.Number, static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.CheckBoxMarkExtent.Name, StyleProperties.CheckBoxMarkExtent, CompiledValueKind.Number, static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.CheckBoxMarkerRadius.Name, StyleProperties.CheckBoxMarkerRadius, CompiledValueKind.Number, static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.CheckBoxFocusEdge.Name, StyleProperties.CheckBoxFocusEdge, CompiledValueKind.Number, static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.RadioButtonMarkExtent.Name, StyleProperties.RadioButtonMarkExtent, CompiledValueKind.Number, static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.RadioButtonFocusInset.Name, StyleProperties.RadioButtonFocusInset, CompiledValueKind.Number, static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.RadioButtonFocusEdge.Name, StyleProperties.RadioButtonFocusEdge, CompiledValueKind.Number, static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.TogglePressedStripThickness.Name, StyleProperties.TogglePressedStripThickness, CompiledValueKind.Number, static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.ToggleFocusInset.Name, StyleProperties.ToggleFocusInset, CompiledValueKind.Number, static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.ToggleFocusEdge.Name, StyleProperties.ToggleFocusEdge, CompiledValueKind.Number, static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.LinkFocusInset.Name, StyleProperties.LinkFocusInset, CompiledValueKind.Number, static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.LinkFocusEdge.Name, StyleProperties.LinkFocusEdge, CompiledValueKind.Number, static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.DropDownArrowWidth.Name, StyleProperties.DropDownArrowWidth, CompiledValueKind.Number, static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.DropDownTextLeadingInset.Name, StyleProperties.DropDownTextLeadingInset, CompiledValueKind.Number, static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.DropDownTextTrailingReserve.Name, StyleProperties.DropDownTextTrailingReserve, CompiledValueKind.Number, static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.SliderThumbSize.Name, StyleProperties.SliderThumbSize, CompiledValueKind.Number, static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.SliderTrackThickness.Name, StyleProperties.SliderTrackThickness, CompiledValueKind.Number, static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.SliderFocusEdge.Name, StyleProperties.SliderFocusEdge, CompiledValueKind.Number, static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.ToggleCheckedDarkMarkInk.Name, StyleProperties.ToggleCheckedDarkMarkInk, CompiledValueKind.RgbColor,
            static v => (RgbColor)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.ToggleCheckedLightMarkInk.Name, StyleProperties.ToggleCheckedLightMarkInk, CompiledValueKind.RgbColor,
            static v => (RgbColor)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.ToggleCheckedMarkHeight.Name, StyleProperties.ToggleCheckedMarkHeight, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.TogglePressedMarkFactor.Name, StyleProperties.TogglePressedMarkFactor, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.LinkLabelIdleUnderlineThickness.Name, StyleProperties.LinkLabelIdleUnderlineThickness, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.LinkLabelPressedUnderlineThickness.Name, StyleProperties.LinkLabelPressedUnderlineThickness, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.IconSlotWidth.Name, StyleProperties.IconSlotWidth, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.IconSlotHeight.Name, StyleProperties.IconSlotHeight, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.ProgressFillColor.Name, StyleProperties.ProgressFillColor, CompiledValueKind.NullableRgbColor,
            static v => (RgbColor?)v.Value);
        registry.RegisterStyleProperty(StyleProperties.ProgressFillImage.Name, StyleProperties.ProgressFillImage,
            CompiledValueKind.String, static v =>
            {
                try { return CssSelectedValueParser.ParseBackgroundImageCanonical((string)v.Value!); }
                catch (FormatException error) { throw new InvalidDataException("The compiled progress fill image is invalid.", error); }
            });
        registry.RegisterStyleProperty(StyleProperties.MenuCheckColor.Name, StyleProperties.MenuCheckColor, CompiledValueKind.NullableRgbColor,
            static v => (RgbColor?)v.Value);
        registry.RegisterStyleProperty(StyleProperties.CompiledRangeFace.Name, StyleProperties.CompiledRangeFace,
            CompiledValueKind.Boolean, static v => (bool)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.RangeThumbImage.Name, StyleProperties.RangeThumbImage,
            CompiledValueKind.String, static v =>
            {
                try { return CssSelectedValueParser.ParseBackgroundImageCanonical((string)v.Value!); }
                catch (FormatException error) { throw new InvalidDataException("The compiled range thumb image is invalid.", error); }
            });
        registry.RegisterStyleProperty(StyleProperties.SliderTrackTopEdgeColor.Name, StyleProperties.SliderTrackTopEdgeColor,
            CompiledValueKind.RgbColor, static v => (RgbColor)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.SliderTrackBottomEdgeColor.Name, StyleProperties.SliderTrackBottomEdgeColor,
            CompiledValueKind.RgbColor, static v => (RgbColor)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.TextEditorScrollBarFace.Name, StyleProperties.TextEditorScrollBarFace,
            CompiledValueKind.Boolean, static v => (bool)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.TextEditorScrollBarThumbImage.Name, StyleProperties.TextEditorScrollBarThumbImage,
            CompiledValueKind.String, static v =>
            {
                try { return CssSelectedValueParser.ParseBackgroundImageCanonical((string)v.Value!); }
                catch (FormatException error) { throw new InvalidDataException("The compiled editor scrollbar thumb image is invalid.", error); }
            });
        registry.RegisterStyleProperty(StyleProperties.ScrollBarThumbWidth.Name, StyleProperties.ScrollBarThumbWidth,
            CompiledValueKind.Number, static v => (double?) (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.ScrollBarMinimumThumbLength.Name, StyleProperties.ScrollBarMinimumThumbLength,
            CompiledValueKind.Number, static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.DataGridRowHeight.Name, StyleProperties.DataGridRowHeight,
            CompiledValueKind.LayoutLength, static v => (LayoutLength)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.DataGridHeaderHeight.Name, StyleProperties.DataGridHeaderHeight,
            CompiledValueKind.LayoutLength, static v => (LayoutLength)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.DataGridScrollBarThickness.Name, StyleProperties.DataGridScrollBarThickness,
            CompiledValueKind.LayoutLength, static v => (LayoutLength)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.DataGridBaselineRowsViewportHeight.Name, StyleProperties.DataGridBaselineRowsViewportHeight,
            CompiledValueKind.LayoutLength, static v => (LayoutLength)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.DataGridValidationBandHeight.Name, StyleProperties.DataGridValidationBandHeight,
            CompiledValueKind.LayoutLength, static v => (LayoutLength)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.TextEditorScrollBarGutterWidth.Name, StyleProperties.TextEditorScrollBarGutterWidth,
            CompiledValueKind.Number, static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.TextEditorScrollBarSeparatorWidth.Name, StyleProperties.TextEditorScrollBarSeparatorWidth,
            CompiledValueKind.Number, static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.ScrollBarThumbRadius.Name, StyleProperties.ScrollBarThumbRadius,
            CompiledValueKind.Number, static v => (double?) (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.ScrollBarThumbColor.Name, StyleProperties.ScrollBarThumbColor,
            CompiledValueKind.NullableRgbColor, static v => (RgbColor?)v.Value);
        registry.RegisterStyleProperty(StyleProperties.ScrollBarTrackColor.Name, StyleProperties.ScrollBarTrackColor,
            CompiledValueKind.NullableRgbaColor, static v => (RgbaColor?)v.Value);
        registry.RegisterStyleProperty(StyleProperties.TextEditorFrameColor.Name, StyleProperties.TextEditorFrameColor, CompiledValueKind.RgbColor,
            static v => (RgbColor)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.TextEditorFocusFrameColor.Name, StyleProperties.TextEditorFocusFrameColor, CompiledValueKind.RgbColor,
            static v => (RgbColor)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.TextEditorFrameWidth.Name, StyleProperties.TextEditorFrameWidth, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.TextEditorCaretColor.Name, StyleProperties.TextEditorCaretColor, CompiledValueKind.NullableRgbColor,
            static v => (RgbColor?)v.Value);
        registry.RegisterStyleProperty(StyleProperties.TextEditorCaretWidth.Name, StyleProperties.TextEditorCaretWidth, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.TextEditorPlaceholderColor.Name, StyleProperties.TextEditorPlaceholderColor, CompiledValueKind.NullableRgbColor,
            static v => (RgbColor?)v.Value);
        registry.RegisterStyleProperty(StyleProperties.TextBoxPlaceholderItalic.Name, StyleProperties.TextBoxPlaceholderItalic, CompiledValueKind.Boolean,
            static v => (bool)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.TextEditorSelectionColor.Name, StyleProperties.TextEditorSelectionColor, CompiledValueKind.NullableRgbColor,
            static v => (RgbColor?)v.Value);
        registry.RegisterStyleProperty(StyleProperties.TextEditorHighlightCommentColor.Name, StyleProperties.TextEditorHighlightCommentColor, CompiledValueKind.NullableRgbColor, DecodeHighlightRoleColour);
        registry.RegisterStyleProperty(StyleProperties.TextEditorHighlightStringColor.Name, StyleProperties.TextEditorHighlightStringColor, CompiledValueKind.NullableRgbColor, DecodeHighlightRoleColour);
        registry.RegisterStyleProperty(StyleProperties.TextEditorHighlightKeywordColor.Name, StyleProperties.TextEditorHighlightKeywordColor, CompiledValueKind.NullableRgbColor, DecodeHighlightRoleColour);
        registry.RegisterStyleProperty(StyleProperties.TextEditorHighlightNumberColor.Name, StyleProperties.TextEditorHighlightNumberColor, CompiledValueKind.NullableRgbColor, DecodeHighlightRoleColour);
        registry.RegisterStyleProperty(StyleProperties.TextEditorHighlightTagColor.Name, StyleProperties.TextEditorHighlightTagColor, CompiledValueKind.NullableRgbColor, DecodeHighlightRoleColour);
        registry.RegisterStyleProperty(StyleProperties.TextEditorHighlightEntityColor.Name, StyleProperties.TextEditorHighlightEntityColor, CompiledValueKind.NullableRgbColor, DecodeHighlightRoleColour);
        registry.RegisterStyleProperty(StyleProperties.TextEditorHighlightPropertyColor.Name, StyleProperties.TextEditorHighlightPropertyColor, CompiledValueKind.NullableRgbColor, DecodeHighlightRoleColour);
        registry.RegisterStyleProperty(StyleProperties.TextEditorHighlightLengthColor.Name, StyleProperties.TextEditorHighlightLengthColor, CompiledValueKind.NullableRgbColor, DecodeHighlightRoleColour);
        registry.RegisterStyleProperty(StyleProperties.TextEditorHighlightPunctuationColor.Name, StyleProperties.TextEditorHighlightPunctuationColor, CompiledValueKind.NullableRgbColor, DecodeHighlightRoleColour);
        registry.RegisterStyleProperty(StyleProperties.TextEditorHighlightAttributeColor.Name, StyleProperties.TextEditorHighlightAttributeColor, CompiledValueKind.NullableRgbColor, DecodeHighlightRoleColour);
        registry.RegisterStyleProperty(StyleProperties.TextEditorHighlightValueColor.Name, StyleProperties.TextEditorHighlightValueColor, CompiledValueKind.NullableRgbColor, DecodeHighlightRoleColour);
        registry.RegisterStyleProperty(StyleProperties.TextBoxFrameColor.Name, StyleProperties.TextBoxFrameColor, CompiledValueKind.RgbColor,
            static v => (RgbColor)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.TextBoxFocusFrameColor.Name, StyleProperties.TextBoxFocusFrameColor, CompiledValueKind.RgbColor,
            static v => (RgbColor)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.TextBoxFrameWidth.Name, StyleProperties.TextBoxFrameWidth, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.TextBoxTextInset.Name, StyleProperties.TextBoxTextInset, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.TextEditorFarEdgeColor.Name, StyleProperties.TextEditorFarEdgeColor, CompiledValueKind.NullableRgbColor,
            static v => (RgbColor?)v.Value);
        registry.RegisterStyleProperty(StyleProperties.FileChooserRowFarEdgeColor.Name, StyleProperties.FileChooserRowFarEdgeColor, CompiledValueKind.NullableRgbColor,
            static v => (RgbColor?)v.Value);
        registry.RegisterStyleProperty(StyleProperties.TextEditorSelectionBackgroundColor.Name, StyleProperties.TextEditorSelectionBackgroundColor, CompiledValueKind.RgbColor,
            static v => (RgbColor)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.TreeViewBranchLineColor.Name, StyleProperties.TreeViewBranchLineColor, CompiledValueKind.NullableRgbColor,
            static v => (RgbColor?)v.Value);
        registry.RegisterStyleProperty(StyleProperties.TreeViewBranchLineWidth.Name, StyleProperties.TreeViewBranchLineWidth, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.TreeViewBranchHaloColor.Name, StyleProperties.TreeViewBranchHaloColor, CompiledValueKind.NullableRgbColor,
            static v => (RgbColor?)v.Value);
        registry.RegisterStyleProperty(StyleProperties.TreeViewBranchHaloExtraWidth.Name, StyleProperties.TreeViewBranchHaloExtraWidth, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.ListViewCellInsetLeft.Name, StyleProperties.ListViewCellInsetLeft, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.ListViewCellInsetRight.Name, StyleProperties.ListViewCellInsetRight, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.ListViewCellInsetTop.Name, StyleProperties.ListViewCellInsetTop, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.ListViewCellInsetBottom.Name, StyleProperties.ListViewCellInsetBottom, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty("background-color", StyleProperties.BackgroundColor, CompiledValueKind.NullableRgbaColor,
            static v => (RgbaColor?)v.Value);
        registry.RegisterStyleProperty("background-image", StyleProperties.BackgroundImage, CompiledValueKind.String,
            static v =>
            {
                try { return CssSelectedValueParser.ParseBackgroundImageCanonical((string)v.Value!); }
                catch (FormatException error) { throw new InvalidDataException("The compiled background-image value is invalid.", error); }
            });
        registry.RegisterStyleProperty(StyleProperties.CompiledButtonFace.Name, StyleProperties.CompiledButtonFace,
            CompiledValueKind.Boolean, static v => (bool)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.CaptionCloseArtwork.Name, StyleProperties.CaptionCloseArtwork, CompiledValueKind.String,
            static v => (string)v.Value! switch
            {
                "none" or "xp-blue" => (string)v.Value!,
                _ => throw new InvalidDataException("The compiled caption close artwork is unsupported.")
            });
        registry.RegisterStyleProperty(StyleProperties.CaptionFrameArtwork.Name, StyleProperties.CaptionFrameArtwork, CompiledValueKind.String,
            static v => (string)v.Value! switch
            {
                "none" or "xp-blue" => (string)v.Value!,
                _ => throw new InvalidDataException("The compiled caption frame artwork is unsupported.")
            });
        registry.RegisterStyleProperty(StyleProperties.CaptionArtworkImage.Name, StyleProperties.CaptionArtworkImage, CompiledValueKind.String,
            static v => DecodeCompiledCssArtwork((string)v.Value!, "caption"));
        registry.RegisterStyleProperty(StyleProperties.ButtonArtworkImage.Name, StyleProperties.ButtonArtworkImage, CompiledValueKind.String,
            static v => DecodeCompiledCssArtwork((string)v.Value!, "button"));
        registry.RegisterStyleProperty(StyleProperties.RatingFilledImage.Name, StyleProperties.RatingFilledImage, CompiledValueKind.String,
            static v => DecodeCompiledCssArtwork((string)v.Value!, "rating filled-star"));
        registry.RegisterStyleProperty(StyleProperties.RatingEmptyImage.Name, StyleProperties.RatingEmptyImage, CompiledValueKind.String,
            static v => DecodeCompiledCssArtwork((string)v.Value!, "rating empty-star"));
        registry.RegisterStyleProperty(StyleProperties.RatingStarSize.Name, StyleProperties.RatingStarSize, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.RatingStarGap.Name, StyleProperties.RatingStarGap, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.PreviewSelectionColor.Name, StyleProperties.PreviewSelectionColor,
            CompiledValueKind.RgbColor, static v => (RgbColor)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.PreviewSelectionThickness.Name, StyleProperties.PreviewSelectionThickness,
            CompiledValueKind.Number, static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.PreviewInsertionColor.Name, StyleProperties.PreviewInsertionColor,
            CompiledValueKind.RgbColor, static v => (RgbColor)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.PreviewInsertionThickness.Name, StyleProperties.PreviewInsertionThickness,
            CompiledValueKind.Number, static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.PreviewInsertionArmLength.Name, StyleProperties.PreviewInsertionArmLength,
            CompiledValueKind.Number, static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.PreviewInsertionBracketHeight.Name, StyleProperties.PreviewInsertionBracketHeight,
            CompiledValueKind.Number, static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.PreviewDesignerContrastColor.Name, StyleProperties.PreviewDesignerContrastColor,
            CompiledValueKind.RgbColor, static v => (RgbColor)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.PreviewDesignerOutlineThickness.Name, StyleProperties.PreviewDesignerOutlineThickness,
            CompiledValueKind.Number, static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.PreviewDesignerInset.Name, StyleProperties.PreviewDesignerInset,
            CompiledValueKind.Number, static v => (double)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.PreviewDesignerLineInset.Name, StyleProperties.PreviewDesignerLineInset,
            CompiledValueKind.Number, static v => (double)v.Value!);
        registry.RegisterStyleProperty("border-radius", StyleProperties.BorderRadius, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty("border-top-left-radius", StyleProperties.BorderTopLeftRadius, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty("border-top-right-radius", StyleProperties.BorderTopRightRadius, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty("border-bottom-right-radius", StyleProperties.BorderBottomRightRadius, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty("border-bottom-left-radius", StyleProperties.BorderBottomLeftRadius, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty("transition", StyleProperties.Transition, CompiledValueKind.String,
            static v =>
            {
                string text = (string)v.Value!;
                try
                {
                    TransitionList parsed = TransitionList.ParseCss(text);
                    if (!string.Equals(text, parsed.ToCssString(), StringComparison.Ordinal))
                        throw new InvalidDataException("The compiled transition list is not canonical.");
                    return parsed;
                }
                catch (Exception error) when (error is FormatException or ArgumentException or OverflowException)
                { throw new InvalidDataException("The compiled transition value is invalid.", error); }
            });
        registry.RegisterStyleProperty(StyleProperties.BackgroundAnimation.Name, StyleProperties.BackgroundAnimation, CompiledValueKind.String,
            static v => string.IsNullOrEmpty((string)v.Value!) ? (BackgroundColorKeyframeAnimation?)null :
                BackgroundColorKeyframeAnimation.ParseCanonical((string)v.Value!));
        registry.RegisterStyleProperty("box-shadow", StyleProperties.BoxShadow, CompiledValueKind.String,
            static v => BoxShadow.Parse((string)v.Value!));
        registry.RegisterStyleProperty("outline", StyleProperties.Outline, CompiledValueKind.String,
            static v =>
            {
                try { return CssSelectedValueParser.ParseOutline((string)v.Value!); }
                catch (FormatException error)
                { throw new InvalidDataException("The compiled outline value is invalid.", error); }
            });
        registry.RegisterStyleProperty("outline-offset", StyleProperties.OutlineOffset, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty("font-family", StyleProperties.FontFamily, CompiledValueKind.String,
            static v => (string)v.Value!);
        registry.RegisterStyleProperty("text-align", StyleProperties.TextAlign, CompiledValueKind.String,
            static v => (string)v.Value! switch
            {
                "left" => TextAlignment.Left, "center" => TextAlignment.Center, "right" => TextAlignment.Right,
                _ => throw new InvalidDataException("The text-align value is unsupported.")
            });
        registry.RegisterStyleProperty("overflow-wrap", StyleProperties.OverflowWrap, CompiledValueKind.String,
            static v => (string)v.Value! switch
            {
                "normal" => OverflowWrapMode.Normal, "anywhere" => OverflowWrapMode.Anywhere,
                _ => throw new InvalidDataException("The overflow-wrap value is unsupported.")
            });
        registry.RegisterStyleProperty("object-fit", StyleProperties.ObjectFit, CompiledValueKind.String,
            static v => (string)v.Value! switch
            {
                "contain" => ImageFit.Contain, "cover" => ImageFit.Cover, "fill" => ImageFit.Fill,
                _ => throw new InvalidDataException("The object-fit value is unsupported.")
            });
        registry.RegisterStyleProperty("white-space", StyleProperties.WhiteSpace, CompiledValueKind.String,
            static v => (string)v.Value! switch
            {
                "normal" => WhiteSpaceMode.Normal, "nowrap" => WhiteSpaceMode.NoWrap,
                "pre" => WhiteSpaceMode.Pre, "pre-wrap" => WhiteSpaceMode.PreWrap,
                _ => throw new InvalidDataException("The white-space value is unsupported.")
            });
        registry.RegisterStyleProperty("text-overflow", StyleProperties.TextOverflow, CompiledValueKind.String,
            static v => (string)v.Value! switch
            {
                "clip" => TextOverflowMode.Clip, "ellipsis" => TextOverflowMode.Ellipsis,
                _ => throw new InvalidDataException("The text-overflow value is unsupported.")
            });
        registry.RegisterStyleProperty("visibility", StyleProperties.Visibility, CompiledValueKind.String,
            static v => (string)v.Value! switch
            {
                "visible" => VisibilityMode.Visible, "hidden" => VisibilityMode.Hidden,
                _ => throw new InvalidDataException("The visibility value is unsupported.")
            });
        registry.RegisterStyleProperty("-gubb-caption-layout", StyleProperties.CaptionLayout, CompiledValueKind.String,
            static v => (string)v.Value! switch
            {
                "ordinary" => CaptionLayout.Ordinary, "grouped" => CaptionLayout.Grouped,
                _ => throw new InvalidDataException("The caption layout value is unsupported.")
            });
        registry.RegisterStyleProperty("appearance", StyleProperties.Appearance, CompiledValueKind.String,
            static v => (string)v.Value! switch
            {
                "auto" => ControlAppearance.Auto, "none" => ControlAppearance.None,
                _ => throw new InvalidDataException("The appearance value is unsupported.")
            });
        registry.RegisterStyleProperty("font-size", StyleProperties.FontSize, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty("font-weight", StyleProperties.FontWeight, CompiledValueKind.String,
            static v =>
            {
                try
                {
                    return CssSelectedValueParser.ParseFontWeight((string)v.Value!);
                }
                catch (FormatException ex)
                {
                    throw new InvalidDataException("The font-weight value is unsupported.", ex);
                }
            });
        registry.RegisterStyleProperty("line-height", StyleProperties.LineHeight, CompiledValueKind.String,
            static v => ParseLineHeight((string)v.Value!));
        registry.RegisterStyleProperty("letter-spacing", StyleProperties.LetterSpacing, CompiledValueKind.String,
            static v => ParseLetterSpacing((string)v.Value!));
        registry.RegisterStyleProperty("display", LayoutProperties.Display, CompiledValueKind.String,
            static v => (string)v.Value! switch
            {
                "inline" => LayoutDisplay.Inline,
                "block" => LayoutDisplay.Block,
                "flex" => LayoutDisplay.Flex,
                "list-item" => LayoutDisplay.ListItem,
                "none" => LayoutDisplay.None,
                "grid" => LayoutDisplay.Grid,
                "table" => LayoutDisplay.Table,
                "table-header-group" => LayoutDisplay.TableHeaderGroup,
                "table-row-group" => LayoutDisplay.TableRowGroup,
                "table-footer-group" => LayoutDisplay.TableFooterGroup,
                "table-row" => LayoutDisplay.TableRow,
                "table-cell" => LayoutDisplay.TableCell,
                "table-column-group" => LayoutDisplay.TableColumnGroup,
                "table-column" => LayoutDisplay.TableColumn,
                _ => throw new InvalidDataException("The display value is unsupported.")
            });
        registry.RegisterStyleProperty("container-type", LayoutProperties.ContainerType, CompiledValueKind.String,
            static value => (string)value.Value! switch
            {
                "normal" => LayoutContainerType.Normal,
                "inline-size" => LayoutContainerType.InlineSize,
                _ => throw new InvalidDataException("The container-type value is unsupported.")
            });
        registry.RegisterStyleProperty("table-layout", LayoutProperties.TableLayout, CompiledValueKind.String,
            static v => (string)v.Value! switch { "auto" => TableLayoutMode.Auto, "fixed" => TableLayoutMode.Fixed, _ => throw new InvalidDataException("The table-layout value is unsupported.") });
        registry.RegisterStyleProperty("border-collapse", LayoutProperties.BorderCollapse, CompiledValueKind.String,
            static v => (string)v.Value! switch { "separate" => TableBorderCollapse.Separate, "collapse" => TableBorderCollapse.Collapse, _ => throw new InvalidDataException("The border-collapse value is unsupported.") });
        registry.RegisterStyleProperty("border-spacing", LayoutProperties.BorderSpacing, CompiledValueKind.String,
            static v => CssSelectedValueParser.ParseTableBorderSpacingValue((string)v.Value!));
        registry.RegisterStyleProperty("vertical-align", LayoutProperties.VerticalAlign, CompiledValueKind.String,
            static v => (string)v.Value! switch { "baseline" => TableVerticalAlign.Baseline, "top" => TableVerticalAlign.Top, "middle" => TableVerticalAlign.Middle, "bottom" => TableVerticalAlign.Bottom, _ => throw new InvalidDataException("The vertical-align value is unsupported.") });
        registry.RegisterStyleProperty("grid-template-columns", LayoutProperties.GridTemplateColumns, CompiledValueKind.String,
            static v => CssSelectedValueParser.ParseGridTrackListValue((string)v.Value!));
        registry.RegisterStyleProperty("grid-column-start", LayoutProperties.GridColumnStart, CompiledValueKind.String,
            static v => ParseGridPlacement((string)v.Value!, allowSpan: false));
        registry.RegisterStyleProperty("grid-column-end", LayoutProperties.GridColumnEnd, CompiledValueKind.String,
            static v => ParseGridPlacement((string)v.Value!, allowSpan: true));
        registry.RegisterStyleProperty("justify-items", LayoutProperties.JustifyItems, CompiledValueKind.String,
            static v => (string)v.Value! switch
            {
                "normal" => GridJustifyItems.Normal, "stretch" => GridJustifyItems.Stretch,
                "start" => GridJustifyItems.Start, "end" => GridJustifyItems.End, "center" => GridJustifyItems.Center,
                _ => throw new InvalidDataException("The justify-items value is unsupported.")
            });
        registry.RegisterStyleProperty("justify-self", LayoutProperties.JustifySelf, CompiledValueKind.String,
            static v => (string)v.Value! switch
            {
                "auto" => GridJustifySelf.Auto, "normal" => GridJustifySelf.Normal, "stretch" => GridJustifySelf.Stretch,
                "start" => GridJustifySelf.Start, "end" => GridJustifySelf.End, "center" => GridJustifySelf.Center,
                _ => throw new InvalidDataException("The justify-self value is unsupported.")
            });
        registry.RegisterStyleProperty("list-style-type", LayoutProperties.ListStyleType, CompiledValueKind.String,
            static v => (string)v.Value! switch
            {
                "disc" => ListStyleType.Disc,
                "decimal" => ListStyleType.Decimal,
                "none" => ListStyleType.None,
                _ => throw new InvalidDataException("The list-style-type value is unsupported.")
            });
        registry.RegisterStyleProperty("overflow-y", LayoutProperties.OverflowY, CompiledValueKind.String,
            static v => (string)v.Value! switch
            {
                "visible" => OverflowMode.Visible,
                "auto" => OverflowMode.Auto,
                "clip" => OverflowMode.Clip,
                "hidden" => OverflowMode.Hidden,
                _ => throw new InvalidDataException("The overflow-y value is unsupported.")
            });
        registry.RegisterStyleProperty("overflow-x", LayoutProperties.OverflowX, CompiledValueKind.String,
            static value => (string)value.Value! switch
            {
                "visible" => OverflowMode.Visible, "auto" => OverflowMode.Auto, "clip" => OverflowMode.Clip, "hidden" => OverflowMode.Hidden,
                _ => throw new InvalidDataException("The overflow-x value is unsupported.")
            });
        registry.RegisterStyleProperty("box-sizing", LayoutProperties.BoxSizing, CompiledValueKind.String,
            static v => (string)v.Value! switch
            {
                "content-box" => LayoutBoxSizing.ContentBox,
                "border-box" => LayoutBoxSizing.BorderBox,
                _ => throw new InvalidDataException("The box-sizing value must be 'content-box' or 'border-box'.")
            });
        registry.RegisterStyleProperty("position", LayoutProperties.Position, CompiledValueKind.String,
            static v => (string)v.Value! switch
            {
                "static" => PositionMode.Static, "relative" => PositionMode.Relative, "absolute" => PositionMode.Absolute,
                _ => throw new InvalidDataException("The position value is unsupported.")
            });
        registry.RegisterStyleProperty("order", LayoutProperties.Order, CompiledValueKind.String,
            static v => int.Parse((string)v.Value!, System.Globalization.CultureInfo.InvariantCulture));
        registry.RegisterStyleProperty("z-index", LayoutProperties.ZIndex, CompiledValueKind.String,
            static v => ParseZIndexValue((string)v.Value!));
        registry.RegisterStyleProperty("top", LayoutProperties.Top, CompiledValueKind.String, static v => ParseInsetValue((string)v.Value!));
        registry.RegisterStyleProperty("right", LayoutProperties.Right, CompiledValueKind.String, static v => ParseInsetValue((string)v.Value!));
        registry.RegisterStyleProperty("bottom", LayoutProperties.Bottom, CompiledValueKind.String, static v => ParseInsetValue((string)v.Value!));
        registry.RegisterStyleProperty("left", LayoutProperties.Left, CompiledValueKind.String, static v => ParseInsetValue((string)v.Value!));
        registry.RegisterStyleProperty("width", LayoutProperties.Width, CompiledValueKind.LayoutLength,
            static v => (LayoutLength)v.Value!);
        registry.RegisterStyleProperty("height", LayoutProperties.Height, CompiledValueKind.LayoutLength,
            static v => (LayoutLength)v.Value!);
        registry.RegisterStyleProperty("gap", LayoutProperties.Gap, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty("row-gap", LayoutProperties.RowGap, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty("column-gap", LayoutProperties.ColumnGap, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty("align-items", LayoutProperties.AlignItems, CompiledValueKind.String,
            static v => (string)v.Value! switch
            {
                "stretch" => FlexAlignItems.Stretch,
                "center" => FlexAlignItems.Center,
                "flex-start" => FlexAlignItems.FlexStart,
                "flex-end" => FlexAlignItems.FlexEnd,
                "baseline" => FlexAlignItems.Baseline,
                _ => throw new InvalidDataException("The align-items value is unsupported.")
            });
        registry.RegisterStyleProperty("flex-grow", LayoutProperties.FlexGrow, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty("flex-shrink", LayoutProperties.FlexShrink, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty("flex-basis", LayoutProperties.FlexBasis, CompiledValueKind.LayoutLength,
            static v => (LayoutLength)v.Value!);
        registry.RegisterStyleProperty("min-width", LayoutProperties.MinWidth, CompiledValueKind.LayoutLength,
            static v => (LayoutLength)v.Value!);
        registry.RegisterStyleProperty("min-height", LayoutProperties.MinHeight, CompiledValueKind.LayoutLength,
            static v => (LayoutLength)v.Value!);
        registry.RegisterStyleProperty("max-width", LayoutProperties.MaxWidth, CompiledValueKind.LayoutLength,
            static v => (LayoutLength)v.Value!);
        registry.RegisterStyleProperty("max-height", LayoutProperties.MaxHeight, CompiledValueKind.LayoutLength,
            static v => (LayoutLength)v.Value!);
        registry.RegisterStyleProperty("aspect-ratio", LayoutProperties.AspectRatio, CompiledValueKind.String,
            static v => ParseAspectRatio((string)v.Value!));
        registry.RegisterStyleProperty("flex-direction", LayoutProperties.Direction, CompiledValueKind.String,
            static v => (string)v.Value! switch
            {
                "row" => FlexDirection.Row,
                "column" => FlexDirection.Column,
                "row-reverse" => FlexDirection.RowReverse,
                "column-reverse" => FlexDirection.ColumnReverse,
                _ => throw new InvalidDataException("The flex-direction value is unsupported.")
            });
        registry.RegisterStyleProperty("flex-wrap", LayoutProperties.Wrap, CompiledValueKind.String,
            static v => (string)v.Value! switch
            {
                "nowrap" => FlexWrap.NoWrap,
                "wrap" => FlexWrap.Wrap,
                _ => throw new InvalidDataException("The flex-wrap value is unsupported.")
            });
        registry.RegisterStyleProperty("justify-content", LayoutProperties.JustifyContent, CompiledValueKind.String,
            static v => (string)v.Value! switch
            {
                "normal" => FlexJustifyContent.Normal,
                "flex-start" => FlexJustifyContent.FlexStart,
                "flex-end" => FlexJustifyContent.FlexEnd,
                "center" => FlexJustifyContent.Center,
                "space-between" => FlexJustifyContent.SpaceBetween,
                "space-around" => FlexJustifyContent.SpaceAround,
                "space-evenly" => FlexJustifyContent.SpaceEvenly,
                _ => throw new InvalidDataException("The justify-content value is unsupported.")
            });
        registry.RegisterStyleProperty("align-content", LayoutProperties.AlignContent, CompiledValueKind.String,
            static v => (string)v.Value! switch
            {
                "stretch" => FlexAlignContent.Stretch,
                "flex-start" => FlexAlignContent.FlexStart,
                "flex-end" => FlexAlignContent.FlexEnd,
                "center" => FlexAlignContent.Center,
                "space-between" => FlexAlignContent.SpaceBetween,
                "space-around" => FlexAlignContent.SpaceAround,
                "space-evenly" => FlexAlignContent.SpaceEvenly,
                _ => throw new InvalidDataException("The align-content value is unsupported.")
            });
        registry.RegisterStyleProperty("align-self", LayoutProperties.AlignSelf, CompiledValueKind.String,
            static v => (string)v.Value! switch
            {
                "auto" => FlexAlignSelf.Auto,
                "stretch" => FlexAlignSelf.Stretch,
                "center" => FlexAlignSelf.Center,
                "flex-start" => FlexAlignSelf.FlexStart,
                "flex-end" => FlexAlignSelf.FlexEnd,
                "baseline" => FlexAlignSelf.Baseline,
                _ => throw new InvalidDataException("The align-self value is unsupported.")
            });
        registry.RegisterStyleProperty("padding-left", LayoutProperties.PaddingLeft, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty("padding-right", LayoutProperties.PaddingRight, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty("padding-top", LayoutProperties.PaddingTop, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty("padding-bottom", LayoutProperties.PaddingBottom, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty("margin-left", LayoutProperties.MarginLeft, CompiledValueKind.Number, static v => (double)v.Value!);
        registry.RegisterStyleProperty("margin-right", LayoutProperties.MarginRight, CompiledValueKind.Number, static v => (double)v.Value!);
        registry.RegisterStyleProperty("margin-top", LayoutProperties.MarginTop, CompiledValueKind.Number, static v => (double)v.Value!);
        registry.RegisterStyleProperty("margin-bottom", LayoutProperties.MarginBottom, CompiledValueKind.Number, static v => (double)v.Value!);
        registry.RegisterStyleProperty("border-left-width", LayoutProperties.BorderLeftWidth, CompiledValueKind.LayoutLength, static v => (LayoutLength)v.Value!);
        registry.RegisterStyleProperty("border-right-width", LayoutProperties.BorderRightWidth, CompiledValueKind.LayoutLength, static v => (LayoutLength)v.Value!);
        registry.RegisterStyleProperty("border-top-width", LayoutProperties.BorderTopWidth, CompiledValueKind.LayoutLength, static v => (LayoutLength)v.Value!);
        registry.RegisterStyleProperty("border-bottom-width", LayoutProperties.BorderBottomWidth, CompiledValueKind.LayoutLength, static v => (LayoutLength)v.Value!);
        registry.RegisterStyleProperty("border-left-style", LayoutProperties.BorderLeftStyle, CompiledValueKind.String, static v => (string)v.Value! switch { "none" => LayoutBorderStyle.None, "solid" => LayoutBorderStyle.Solid, _ => throw new InvalidDataException("The border style value is unsupported.") });
        registry.RegisterStyleProperty("border-right-style", LayoutProperties.BorderRightStyle, CompiledValueKind.String, static v => (string)v.Value! switch { "none" => LayoutBorderStyle.None, "solid" => LayoutBorderStyle.Solid, _ => throw new InvalidDataException("The border style value is unsupported.") });
        registry.RegisterStyleProperty("border-top-style", LayoutProperties.BorderTopStyle, CompiledValueKind.String, static v => (string)v.Value! switch { "none" => LayoutBorderStyle.None, "solid" => LayoutBorderStyle.Solid, _ => throw new InvalidDataException("The border style value is unsupported.") });
        registry.RegisterStyleProperty("border-bottom-style", LayoutProperties.BorderBottomStyle, CompiledValueKind.String, static v => (string)v.Value! switch { "none" => LayoutBorderStyle.None, "solid" => LayoutBorderStyle.Solid, _ => throw new InvalidDataException("The border style value is unsupported.") });
        registry.RegisterStyleProperty("border-left-color", LayoutProperties.BorderLeftColor, CompiledValueKind.NullableRgbaColor, static v => (RgbaColor?)v.Value);
        registry.RegisterStyleProperty("border-right-color", LayoutProperties.BorderRightColor, CompiledValueKind.NullableRgbaColor, static v => (RgbaColor?)v.Value);
        registry.RegisterStyleProperty("border-top-color", LayoutProperties.BorderTopColor, CompiledValueKind.NullableRgbaColor, static v => (RgbaColor?)v.Value);
        registry.RegisterStyleProperty("border-bottom-color", LayoutProperties.BorderBottomColor, CompiledValueKind.NullableRgbaColor, static v => (RgbaColor?)v.Value);
        registry.SupportsAuthoredMenus = true;
        return registry;
    }

    private static LayoutInset ParseInsetValue(string value)
    {
        try { return CssSelectedValueParser.ParseInsetValue(value); }
        catch (FormatException error) { throw new InvalidDataException("The inset value is unsupported.", error); }
    }

    private static double? ParseAspectRatio(string value)
    {
        try
        {
            string parsed = (string)CssSelectedValueParser.Parse("aspect-ratio", value).Value!;
            return parsed == "auto" ? null : double.Parse(parsed, System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (FormatException error) { throw new InvalidDataException("The aspect ratio is unsupported.", error); }
    }

    private static LineHeight ParseLineHeight(string value)
    {
        try
        {
            LineHeight parsed = CssSelectedValueParser.ParseLineHeightValue(value);
            if (!parsed.ToCssString().Equals(value, StringComparison.Ordinal))
                throw new FormatException("The compiled line-height value is not canonical.");
            return parsed;
        }
        catch (FormatException error)
        {
            throw new InvalidDataException("The line-height value is unsupported.", error);
        }
    }

    private static double? ParseLetterSpacing(string value)
    {
        try
        {
            double? parsed = CssSelectedValueParser.ParseLetterSpacingValue(value);
            if (!CssSelectedValueParser.FormatLetterSpacing(parsed).Equals(value, StringComparison.Ordinal))
                throw new FormatException("The compiled letter-spacing value is not canonical.");
            return parsed;
        }
        catch (FormatException error)
        {
            throw new InvalidDataException("The letter-spacing value is unsupported.", error);
        }
    }

    private static double? ParseCompiledBlur(string value)
    {
        try
        {
            double? parsed = CssSelectedValueParser.ParseBlur(value);
            if (!CssSelectedValueParser.FormatBlur(parsed).Equals(value, StringComparison.Ordinal))
                throw new FormatException("The compiled blur value is not canonical.");
            return parsed;
        }
        catch (Exception error) when (error is FormatException or ArgumentException or OverflowException)
        {
            throw new InvalidDataException("The compiled blur value is invalid.", error);
        }
    }

    private static int? ParseZIndexValue(string value)
    {
        string canonical;
        try { canonical = CssSelectedValueParser.ParseZIndex(value); }
        catch (FormatException error) { throw new InvalidDataException("The z-index value is unsupported.", error); }
        return canonical == "auto" ? null : int.Parse(canonical, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static GridPlacement ParseGridPlacement(string value, bool allowSpan)
    {
        string normalized = CssSelectedValueParser.ParseGridPlacement(value, allowSpan);
        if (normalized == "auto") return GridPlacement.Auto;
        if (allowSpan) return GridPlacement.Span(int.Parse(normalized[5..], System.Globalization.CultureInfo.InvariantCulture));
        return GridPlacement.Line(int.Parse(normalized, System.Globalization.CultureInfo.InvariantCulture));
    }

    internal static bool IsValidTextBoxText(string value) => Gubb.Utf16Text.IsWellFormed(value) &&
        !value.Any(character => char.IsControl(character) || character is '\u2028' or '\u2029');
}
