using System.Globalization;
using Calendar = Gubb.Controls.Calendar;
using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Compilation;

public enum CompiledValueKind : byte { String = 1, Boolean = 2, Number = 3, RgbColor = 4, NullableRgbColor = 5, LayoutLength = 6, NullableRgbaColor = 7, Decimal = 8 }

/// <summary>A value in the compiler's small, explicit property type system.</summary>
public readonly record struct CompiledValue(CompiledValueKind Kind, object? Value)
{
    public static CompiledValue From(string value) => new(CompiledValueKind.String, value ?? throw new ArgumentNullException(nameof(value)));
    public static CompiledValue From(bool value) => new(CompiledValueKind.Boolean, value);
    public static CompiledValue From(double value) => new(CompiledValueKind.Number, value);
    public static CompiledValue FromDecimal(decimal value) => new(CompiledValueKind.Decimal, value);
    public static CompiledValue From(RgbColor value) => new(CompiledValueKind.RgbColor, value);
    public static CompiledValue From(RgbColor? value) => new(CompiledValueKind.NullableRgbColor, value);
    public static CompiledValue From(RgbaColor? value) => new(CompiledValueKind.NullableRgbaColor, value);
    public static CompiledValue From(LayoutLength value) => new(CompiledValueKind.LayoutLength, value);
}

/// <summary>A kind-specific initial value, encoded using CompiledValue's fixed types.</summary>
public sealed record CompiledPropertyValue(string Key, CompiledValue Value)
{
    public string Key { get; } = string.IsNullOrWhiteSpace(Key) ? throw new ArgumentException("A property key is required.", nameof(Key)) : Key;
}

/// <summary>A CSS-like style declaration. The property key is resolved by the explicit registry.</summary>
public enum CompiledStyleDeclarationKind : byte { Typed = 1, CustomProperty = 2, DeferredLonghand = 3, DeferredShorthand = 4 }

public sealed record CompiledStyleValue(string Key, StyleKeyword Keyword, CompiledValue Value, bool Important = false,
    CompiledStyleDeclarationKind DeclarationKind = CompiledStyleDeclarationKind.Typed)
{
    public string Key { get; } = string.IsNullOrWhiteSpace(Key) ? throw new ArgumentException("A style property key is required.", nameof(Key)) : Key;
}

public abstract record CompiledContent
{
    private CompiledContent() { }
    public sealed record Node(int Index) : CompiledContent;
    public sealed record Text(string Value) : CompiledContent
    {
        public string Value { get; } = Value ?? throw new ArgumentNullException(nameof(Value));
    }
    public static CompiledContent Child(int nodeIndex) => new Node(nodeIndex);
    public static CompiledContent TextRun(string text) => new Text(text);
}

public sealed record CompiledEventBinding(string EventKey, string HandlerKey)
{
    public string EventKey { get; } = string.IsNullOrWhiteSpace(EventKey) ? throw new ArgumentException("An event key is required.", nameof(EventKey)) : EventKey;
    public string HandlerKey { get; } = string.IsNullOrWhiteSpace(HandlerKey) ? throw new ArgumentException("A handler key is required.", nameof(HandlerKey)) : HandlerKey;
}

public sealed class CompiledComponentRegistration
{
    public string Key { get; }
    public Func<UiElement> Factory { get; }
    public IReadOnlyList<StyleSheet> DefaultStyleSheets { get; }

    public CompiledComponentRegistration(string key, Func<UiElement> factory, IReadOnlyList<StyleSheet>? defaultStyleSheets = null)
    {
        if (!IsValidKey(key)) throw new ArgumentException("A component key must be a namespaced lowercase key such as 'example.search-field'.", nameof(key));
        Key = key;
        Factory = factory ?? throw new ArgumentNullException(nameof(factory));
        DefaultStyleSheets = Array.AsReadOnly(defaultStyleSheets?.ToArray() ?? []);
        if (DefaultStyleSheets.Any(sheet => sheet is null)) throw new ArgumentException("Component default style sheets cannot contain null.", nameof(defaultStyleSheets));
    }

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

public sealed class CompiledNodeDefinition
{
    public string Kind { get; }
    public string? Id { get; }
    public string? Tag { get; }
    public IReadOnlyList<string> Classes { get; }
    public IReadOnlyList<CompiledPropertyValue> Properties { get; }
    public IReadOnlyList<CompiledStyleValue> InlineStyle { get; }
    public IReadOnlyList<CompiledContent> Content { get; }
    public IReadOnlyList<CompiledEventBinding> Events { get; }
    public bool IsInstanceBoundary { get; }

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

public sealed class CompiledStyleRule
{
    public Selector Selector { get; }
    public string? DiagnosticSelectorText { get; }
    public IReadOnlyList<CompiledStyleValue> Declarations { get; }
    public double? MinWidth { get; }
    public IReadOnlyList<ViewportRange>? ViewportRanges { get; }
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

    public static CompiledStyleRule ForViewport(Selector selector, IReadOnlyList<CompiledStyleValue> declarations,
        IReadOnlyList<ViewportRange> ranges, string? diagnosticSelectorText = null) =>
        new(selector, declarations, diagnosticSelectorText, ranges);
}

public enum CompiledSourceRecordKind : byte { Node = 1, Rule = 2, InlineDeclaration = 3, RuleDeclaration = 4, EventBinding = 5 }
public sealed record CompiledSourceLocation(CompiledSourceRecordKind Kind, int OwnerIndex, int ItemIndex, string File, int Line, int Column);
public sealed class CompiledSourceMap
{
    public IReadOnlyList<CompiledSourceLocation> Locations { get; }
    public CompiledSourceMap(IReadOnlyList<CompiledSourceLocation> locations) =>
        Locations = Array.AsReadOnly((locations ?? throw new ArgumentNullException(nameof(locations))).ToArray());
}

/// <summary>Semantic authoring input for the compact compiled UI format, not a snapshot of live controls.</summary>
public sealed class CompiledUiDescription
{
    public IReadOnlyList<CompiledNodeDefinition> Nodes { get; }
    public IReadOnlyList<CompiledStyleRule> Rules { get; }
    public int RootNodeIndex { get; }
    public CompiledSourceMap? SourceMap { get; }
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
        bool BuiltInDatePicker = false, bool BuiltInBarChart = false, bool BuiltInCalendar = false,
        bool BuiltInPropertyGrid = false, bool BuiltInDataGrid = false, bool BuiltInStatusBar = false,
        bool BuiltInRadioButton = false, bool BuiltInScrollBar = false, bool BuiltInSlider = false,
        bool BuiltInTextEditor = false, bool BuiltInComponent = false);
    internal sealed record PropertyDefinition(CompiledValueKind Kind, Action<UiElement, CompiledValue> Set,
        Func<CompiledValue, bool> IsValid, bool IsAutofocusMarker = false);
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

    public CompiledUiRegistry RegisterKind<TElement>(string key, Func<TElement> factory) where TElement : UiElement
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key); ArgumentNullException.ThrowIfNull(factory);
        if (!Kinds.TryAdd(key, new KindDefinition(() => factory(), static element => element is TElement))) throw new ArgumentException($"Kind '{key}' is already registered.", nameof(key));
        return this;
    }

    private CompiledUiRegistry RegisterBuiltInComboBox()
    {
        if (!Kinds.TryAdd("combobox", new KindDefinition(static () => new ComboBox(Array.Empty<string>()), static element => element is ComboBox, IsBuiltInComboBox: true)))
            throw new ArgumentException("Kind 'combobox' is already registered.");
        return this;
    }

    private CompiledUiRegistry RegisterBuiltInListViewKind()
    {
        if (!Kinds.TryAdd("listview", new KindDefinition(static () => throw new InvalidOperationException("The built-in ListView is constructed from its compiled model."),
            static element => element is ListView, BuiltInListView: true)))
            throw new InvalidOperationException("The built-in ListView kind is already registered.");
        return this;
    }

    private CompiledUiRegistry RegisterBuiltInBarChartKind()
    {
        if (!Kinds.TryAdd("barchart", new KindDefinition(static () => throw new InvalidOperationException("The built-in BarChart is constructed from its compiled model."),
            static element => element is BarChart, BuiltInBarChart: true)))
            throw new InvalidOperationException("The built-in BarChart kind is already registered.");
        return this;
    }

    private CompiledUiRegistry RegisterBuiltInPropertyGridKind()
    {
        if (!Kinds.TryAdd("propertygrid", new KindDefinition(static () => throw new InvalidOperationException("PropertyGrid is constructed from its compiled model."), static e => e is PropertyGrid, BuiltInPropertyGrid: true)))
            throw new InvalidOperationException("The built-in PropertyGrid kind is already registered.");
        return this;
    }

    private CompiledUiRegistry RegisterBuiltInDataGridKind()
    {
        if (!Kinds.TryAdd("datagrid", new KindDefinition(static () => throw new InvalidOperationException("DataGrid is constructed from its compiled model."), static e => e is DataGrid, BuiltInDataGrid: true)))
            throw new InvalidOperationException("The built-in DataGrid kind is already registered.");
        return this;
    }

    private CompiledUiRegistry RegisterBuiltInStatusBarKind()
    {
        if (!Kinds.TryAdd("statusbar", new KindDefinition(static () => throw new InvalidOperationException("StatusBar is constructed from its compiled model."), static e => e is StatusBar, BuiltInStatusBar: true)))
            throw new InvalidOperationException("The built-in StatusBar kind is already registered.");
        return this;
    }

    private CompiledUiRegistry RegisterBuiltInScrollPanelKind()
    {
        if (!Kinds.TryAdd("scrollpanel", new KindDefinition(static () => throw new InvalidOperationException("The built-in ScrollPanel is constructed from its compiled viewport height."),
            static element => element is ScrollPanel, BuiltInScrollPanel: true)))
            throw new InvalidOperationException("Kind 'scrollpanel' is already registered.");
        return this;
    }

    private void RegisterBuiltInAuthoredScrollKinds()
    {
        Kinds.Add("scrollviewport", new KindDefinition(static () => new ScrollViewport(), static element => element is ScrollViewport));
        Kinds.Add("scrollbar", new KindDefinition(static () => throw new InvalidOperationException("The built-in ScrollBar is constructed from its compiled viewport reference."),
            static element => element is ScrollBar, BuiltInScrollBar: true));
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
            static element => element is DatePicker, BuiltInDatePicker: true)))
            throw new InvalidOperationException("Kind 'datepicker' is already registered.");
        return this;
    }

    private CompiledUiRegistry RegisterBuiltInCalendarKind()
    {
        if (!Kinds.TryAdd("calendar", new KindDefinition(static () => throw new InvalidOperationException("The built-in Calendar is constructed from its compiled model."),
            static element => element is Calendar, BuiltInCalendar: true)))
            throw new InvalidOperationException("The built-in Calendar kind is already registered.");
        return this;
    }

    private CompiledUiRegistry RegisterBuiltInRadioButtonKind()
    {
        if (!Kinds.TryAdd("radiobutton", new KindDefinition(static () => throw new InvalidOperationException("RadioButton is constructed from its compiled group."),
            static element => element is RadioButton, BuiltInRadioButton: true)))
            throw new InvalidOperationException("The built-in RadioButton kind is already registered.");
        return this;
    }

    private CompiledUiRegistry RegisterBuiltInSliderKind()
    {
        if (!Kinds.TryAdd("slider", new KindDefinition(static () => new Slider(), static e => e is Slider, BuiltInSlider: true)))
            throw new ArgumentException("Kind 'slider' is already registered.");
        return this;
    }

    private CompiledUiRegistry RegisterBuiltInTextEditorKind()
    {
        if (!Kinds.TryAdd("textarea", new KindDefinition(static () => new TextEditor(), static e => e is TextEditor, BuiltInTextEditor: true)))
            throw new ArgumentException("Kind 'textarea' is already registered.");
        return this;
    }

    private CompiledUiRegistry RegisterBuiltInComponentKind()
    {
        if (!Kinds.TryAdd("component", new KindDefinition(static () => throw new InvalidOperationException("Compiled components require an explicit form registration."),
            static element => element is not null, BuiltInComponent: true)))
            throw new InvalidOperationException("The built-in component kind is already registered.");
        RegisterProperty("component", "component-key", CompiledValueKind.String, static (_, _) => { },
            static value => value.Kind == CompiledValueKind.String && value.Value is string key && CompiledComponentRegistration.IsValidKey(key));
        return this;
    }

    public CompiledUiRegistry RegisterComponent(CompiledComponentRegistration registration)
    {
        ArgumentNullException.ThrowIfNull(registration);
        if (!Kinds.TryGetValue("component", out KindDefinition? kind) || !kind.BuiltInComponent)
            throw new InvalidOperationException("The built-in component kind is not registered.");
        if (!Components.TryAdd(registration.Key, registration))
            throw new ArgumentException($"Component key '{registration.Key}' is already registered.", nameof(registration));
        return this;
    }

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

    public CompiledUiRegistry RegisterEvent(string kind, string key, Action<UiElement, EventHandler> subscribe)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind); ArgumentException.ThrowIfNullOrWhiteSpace(key); ArgumentNullException.ThrowIfNull(subscribe);
        if (!Kinds.ContainsKey(kind)) throw new ArgumentException($"Kind '{kind}' is not registered.", nameof(kind));
        if (!Events.TryAdd((kind, key), new EventDefinition(subscribe))) throw new ArgumentException($"Event '{key}' is already registered for kind '{kind}'.", nameof(key));
        return this;
    }

    public CompiledUiRegistry RegisterStyleProperty<T>(string key, StyleProperty<T> property, CompiledValueKind valueKind,
        Func<CompiledValue, T> decode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key); ArgumentNullException.ThrowIfNull(property);
        ArgumentNullException.ThrowIfNull(decode);
        if (!Enum.IsDefined(valueKind)) throw new ArgumentOutOfRangeException(nameof(valueKind));
        object? Decode(CompiledValue value)
        {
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

    public static CompiledUiRegistry CreateDefault()
    {
        var registry = new CompiledUiRegistry();
        registry.RegisterKind("element", static () => new UiElement());
        registry.RegisterBuiltInComponentKind();
        registry.RegisterProperty("element", "authored-menu-layout", CompiledValueKind.String,
            static (element, value) => ((UiElement)element).AuthoredMenuLayoutRole = (string)value.Value!,
            static value => value.Kind == CompiledValueKind.String && value.Value is string role && role is "bar" or "item");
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
        registry.RegisterKind("button", static () => new Button(string.Empty));
        registry.RegisterKind("togglebutton", static () => new ToggleButton(string.Empty));
        registry.RegisterKind("toolbar", static () => new ToolBar());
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
        registry.RegisterKind("timepicker", static () => new TimePicker(TimeOnly.MinValue));
        registry.RegisterProperty("timepicker", "selected-time", CompiledValueKind.String,
            static (element, value) => ((TimePicker)element).SelectedTime = TimeOnly.ParseExact((string)value.Value!, "HH:mm:ss", CultureInfo.InvariantCulture),
            static value => value.Kind == CompiledValueKind.String && value.Value is string text && CompiledUiCodec.TryParseCanonicalTime(text, out _));
        registry.RegisterKind("colourpicker", static () => new ColourPicker(new RgbColor(0, 0, 0)));
        registry.RegisterProperty("colourpicker", "selected-colour", CompiledValueKind.RgbColor,
            static (element, value) => ((ColourPicker)element).SelectedColour = (RgbColor)value.Value!,
            static value => value.Kind == CompiledValueKind.RgbColor && value.Value is RgbColor);
        registry.RegisterBuiltInDatePickerKind();
        registry.RegisterProperty("datepicker", "selected-date", CompiledValueKind.String,
            static (element, value) => ((DatePicker)element).SelectedDate = DateOnly.ParseExact((string)value.Value!, "yyyy-MM-dd", CultureInfo.InvariantCulture),
            static value => value.Kind == CompiledValueKind.String && value.Value is string date && CompiledUiCodec.TryParseCanonicalDate(date, out _));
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
        registry.RegisterProperty("select", "options", CompiledValueKind.String,
            static (e, v) => ((DropDownList)e).SetCompiledOptions((string)v.Value!),
            static v => v.Kind == CompiledValueKind.String && v.Value is string json && DropDownList.IsValidCompiledOptions(json));
        registry.RegisterEvent("select", "SelectionChanged",
            static (element, handler) => ((DropDownList)element).SelectionChanged += (sender, args) => handler(sender, args));
        foreach (string kind in new[] { "textbox", "textarea", "button", "checkbox", "radiobutton", "slider", "select" })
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
            },
            static value => value.Kind == CompiledValueKind.String && value.Value is string json && DomainUpDownCompiledModel.IsValid(json));
        registry.RegisterBuiltInBarChartKind();
        registry.RegisterProperty("barchart", "model", CompiledValueKind.String,
            static (element, value) =>
            {
                BarChartCompiledModel model = BarChartCompiledModel.Parse((string)value.Value!);
                BarChart chart = (BarChart)element;
                if (chart.Maximum != model.Maximum || !chart.Bars.SequenceEqual(model.Bars.Select(bar => new BarChartBar(bar.Label, bar.Value))))
                    throw new InvalidDataException("The BarChart factory must supply the complete compiled tuple.");
            },
            static value => value.Kind == CompiledValueKind.String && value.Value is string json && BarChartCompiledModel.IsValid(json));
        registry.RegisterBuiltInListViewKind();
        registry.RegisterProperty("listview", "model", CompiledValueKind.String,
            static (element, value) => ((ListView)element).VerifyCompiledModel((string)value.Value!),
            static value => value.Kind == CompiledValueKind.String && value.Value is string json && ListViewCompiledModel.IsValid(json));
        registry.RegisterProperty("listview", "is-enabled", CompiledValueKind.Boolean,
            static (element, value) => ((ListView)element).IsEnabled = (bool)value.Value!,
            static value => value.Kind == CompiledValueKind.Boolean && value.Value is bool);
        registry.RegisterProperty("listview", "is-tab-stop", CompiledValueKind.Boolean,
            static (element, value) => ((ListView)element).IsTabStop = (bool)value.Value!,
            static value => value.Kind == CompiledValueKind.Boolean && value.Value is bool);
        registry.RegisterBuiltInPropertyGridKind();
        registry.RegisterProperty("propertygrid", "model", CompiledValueKind.String,
            static (element, value) => PropertyGridCompiledModel.Parse((string)value.Value!).Verify((PropertyGrid)element),
            static value => value.Kind == CompiledValueKind.String && value.Value is string json && PropertyGridCompiledModel.IsValid(json));
        registry.RegisterBuiltInDataGridKind();
        registry.RegisterProperty("datagrid", "model", CompiledValueKind.String,
            static (element, value) => DataGridCompiledModel.Parse((string)value.Value!).Verify((DataGrid)element),
            static value => value.Kind == CompiledValueKind.String && value.Value is string json && DataGridCompiledModel.IsValid(json));
        registry.RegisterBuiltInStatusBarKind();
        registry.RegisterProperty("statusbar", "model", CompiledValueKind.String,
            static (element, value) => StatusBarCompiledModel.Parse((string)value.Value!).Verify((StatusBar)element),
            static value => value.Kind == CompiledValueKind.String && value.Value is string json && StatusBarCompiledModel.IsValid(json));
        registry.RegisterKind("richtextview", static () => new RichTextView(Array.Empty<RichTextRun>()));
        registry.RegisterProperty("richtextview", "model", CompiledValueKind.String,
            static (element, value) => ((RichTextView)element).SetRuns(RichTextViewCompiledModel.Parse((string)value.Value!).Runs),
            static value => value.Kind == CompiledValueKind.String && value.Value is string json && RichTextViewCompiledModel.IsValid(json));
        registry.RegisterBuiltInScrollPanelKind();
        registry.RegisterProperty("scrollpanel", "viewport-height", CompiledValueKind.Number,
            static (element, value) => ((ScrollPanel)element).VerifyCompiledViewportHeight((double)value.Value!),
            static value => value.Kind == CompiledValueKind.Number && value.Value is double height && double.IsFinite(height) && height > 0);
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
        registry.RegisterProperty("select", "is-enabled", CompiledValueKind.Boolean,
            static (e, v) => e.IsEnabled = (bool)v.Value!,
            static v => v.Kind == CompiledValueKind.Boolean && v.Value is bool);
        registry.RegisterProperty("button", "is-tab-stop", CompiledValueKind.Boolean,
            static (e, v) => ((Button)e).IsTabStop = (bool)v.Value!,
            static v => v.Kind == CompiledValueKind.Boolean && v.Value is bool);
        registry.RegisterProperty("button", "icon-png", CompiledValueKind.String,
            static (element, value) => ((Button)element).Icon = CanonicalPngPayload.DecodeImage((string)value.Value!),
            static value => value.Kind == CompiledValueKind.String && value.Value is string payload && CanonicalPngPayload.IsValid(payload));
        registry.RegisterProperty("label", "icon-png", CompiledValueKind.String,
            static (element, value) => ((Label)element).Icon = CanonicalPngPayload.DecodeImage((string)value.Value!),
            static value => value.Kind == CompiledValueKind.String && value.Value is string payload && CanonicalPngPayload.IsValid(payload));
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
            static v => v.Value is string text && IsWellFormedUtf16(text));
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
        registry.RegisterProperty("progress", "is-enabled", CompiledValueKind.Boolean,
            static (e, v) => e.IsEnabled = (bool)v.Value!,
            static v => v.Kind == CompiledValueKind.Boolean && v.Value is bool);
        registry.RegisterProperty("slider", "value", CompiledValueKind.Number,
            static (e, v) => ((Slider)e).Value = (int)(double)v.Value!,
            static v => v.Value is double number && double.IsFinite(number) && number >= int.MinValue && number <= int.MaxValue && Math.Truncate(number) == number);
        foreach (string propertyName in new[] { "minimum", "maximum" })
            registry.RegisterProperty("slider", propertyName, CompiledValueKind.Number,
                static (_, _) => { },
                static v => v.Value is double number && double.IsFinite(number) && number >= int.MinValue && number <= int.MaxValue && Math.Truncate(number) == number);
        registry.RegisterEvent("button", "Click", static (e, handler) => ((Button)e).Click += handler);
        registry.RegisterEvent("linklabel", "Click", static (e, handler) => ((LinkLabel)e).Click += handler);
        registry.RegisterEvent("textbox", "TextChanged", static (e, handler) => ((TextBox)e).TextChanged += handler);
        registry.RegisterEvent("textarea", "TextChanged", static (e, handler) => ((TextEditor)e).TextChanged += handler);
        registry.RegisterStyleProperty("color", StyleProperties.Color, CompiledValueKind.RgbColor,
            static v => (RgbColor)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.SliderTrackColor.Name, StyleProperties.SliderTrackColor, CompiledValueKind.RgbColor,
            static v => (RgbColor)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.SliderFocusOutlineColor.Name, StyleProperties.SliderFocusOutlineColor, CompiledValueKind.RgbColor,
            static v => (RgbColor)v.Value!);
        registry.RegisterStyleProperty(StyleProperties.ChoiceFaceColor.Name, StyleProperties.ChoiceFaceColor, CompiledValueKind.NullableRgbColor,
            static v => (RgbColor?)v.Value);
        registry.RegisterStyleProperty(StyleProperties.ChoiceEdgeColor.Name, StyleProperties.ChoiceEdgeColor, CompiledValueKind.NullableRgbColor,
            static v => (RgbColor?)v.Value);
        registry.RegisterStyleProperty(StyleProperties.ChoiceFarEdgeColor.Name, StyleProperties.ChoiceFarEdgeColor, CompiledValueKind.NullableRgbColor,
            static v => (RgbColor?)v.Value);
        registry.RegisterStyleProperty(StyleProperties.ChoiceMarkColor.Name, StyleProperties.ChoiceMarkColor, CompiledValueKind.NullableRgbColor,
            static v => (RgbColor?)v.Value);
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
        registry.RegisterStyleProperty("border-radius", StyleProperties.BorderRadius, CompiledValueKind.Number,
            static v => (double)v.Value!);
        registry.RegisterStyleProperty("transition", StyleProperties.Transition, CompiledValueKind.String,
            static v =>
            {
                string text = (string)v.Value!;
                try
                {
                    BorderRadiusTransition parsed = BorderRadiusTransition.ParseCss(text);
                    // Preserve legacy radius payload acceptance; the newly added colour form is canonical.
                    if (parsed.TransitionsBackgroundColor && !string.Equals(text, parsed.ToCssString(), StringComparison.Ordinal))
                        throw new InvalidDataException("The compiled background-colour transition value is not canonical.");
                    return parsed;
                }
                catch (Exception error) when (error is FormatException or ArgumentException or OverflowException)
                { throw new InvalidDataException("The compiled transition value is invalid.", error); }
            });
        registry.RegisterStyleProperty(StyleProperties.BackgroundAnimation.Name, StyleProperties.BackgroundAnimation, CompiledValueKind.String,
            static v => string.IsNullOrEmpty((string)v.Value!) ? (BackgroundColorKeyframeAnimation?)null :
                BackgroundColorKeyframeAnimation.ParseCanonical((string)v.Value!));
        registry.RegisterStyleProperty("box-shadow", StyleProperties.BoxShadow, CompiledValueKind.String,
            static v => InsetBoxShadow.Parse((string)v.Value!));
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
        registry.RegisterStyleProperty("white-space", StyleProperties.WhiteSpace, CompiledValueKind.String,
            static v => (string)v.Value! switch
            {
                "normal" => WhiteSpaceMode.Normal, "nowrap" => WhiteSpaceMode.NoWrap,
                "pre" => WhiteSpaceMode.Pre, "pre-wrap" => WhiteSpaceMode.PreWrap,
                _ => throw new InvalidDataException("The white-space value is unsupported.")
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
            static v => (string)v.Value! switch
            {
                "normal" => FontWeight.Normal,
                "bold" => FontWeight.Bold,
                _ => throw new InvalidDataException("The font-weight value is unsupported.")
            });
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
        registry.RegisterStyleProperty("table-layout", LayoutProperties.TableLayout, CompiledValueKind.String,
            static v => (string)v.Value! switch { "auto" => TableLayoutMode.Auto, "fixed" => TableLayoutMode.Fixed, _ => throw new InvalidDataException("The table-layout value is unsupported.") });
        registry.RegisterStyleProperty("border-collapse", LayoutProperties.BorderCollapse, CompiledValueKind.String,
            static v => (string)v.Value! switch { "separate" => TableBorderCollapse.Separate, "collapse" => TableBorderCollapse.Collapse, _ => throw new InvalidDataException("The border-collapse value is unsupported.") });
        registry.RegisterStyleProperty("border-spacing", LayoutProperties.BorderSpacing, CompiledValueKind.String,
            static v => CssSelectedValueParser.ParseTableBorderSpacingValue((string)v.Value!));
        registry.RegisterStyleProperty("vertical-align", LayoutProperties.VerticalAlign, CompiledValueKind.String,
            static v => (string)v.Value! switch { "baseline" => TableVerticalAlign.Baseline, "top" => TableVerticalAlign.Top, "middle" => TableVerticalAlign.Middle, "bottom" => TableVerticalAlign.Bottom, _ => throw new InvalidDataException("The vertical-align value is unsupported.") });
        registry.RegisterStyleProperty("grid-template-columns", LayoutProperties.GridTemplateColumns, CompiledValueKind.String,
            static v => new GridTrackList(ParseGridTrackList((string)v.Value!)));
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
                _ => throw new InvalidDataException("The overflow-y value is unsupported.")
            });
        registry.RegisterStyleProperty("overflow-x", LayoutProperties.OverflowX, CompiledValueKind.String,
            static value => (string)value.Value! switch
            {
                "visible" => OverflowMode.Visible, "auto" => OverflowMode.Auto, "clip" => OverflowMode.Clip,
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
        registry.RegisterStyleProperty("border-left-color", LayoutProperties.BorderLeftColor, CompiledValueKind.NullableRgbColor, static v => (RgbColor?)v.Value);
        registry.RegisterStyleProperty("border-right-color", LayoutProperties.BorderRightColor, CompiledValueKind.NullableRgbColor, static v => (RgbColor?)v.Value);
        registry.RegisterStyleProperty("border-top-color", LayoutProperties.BorderTopColor, CompiledValueKind.NullableRgbColor, static v => (RgbColor?)v.Value);
        registry.RegisterStyleProperty("border-bottom-color", LayoutProperties.BorderBottomColor, CompiledValueKind.NullableRgbColor, static v => (RgbColor?)v.Value);
        registry.SupportsAuthoredMenus = true;
        return registry;
    }

    private static LayoutInset ParseInsetValue(string value)
    {
        try { return CssSelectedValueParser.ParseInsetValue(value); }
        catch (FormatException error) { throw new InvalidDataException("The inset value is unsupported.", error); }
    }

    private static int? ParseZIndexValue(string value)
    {
        string canonical;
        try { canonical = CssSelectedValueParser.ParseZIndex(value); }
        catch (FormatException error) { throw new InvalidDataException("The z-index value is unsupported.", error); }
        return canonical == "auto" ? null : int.Parse(canonical, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static GridTrack[] ParseGridTrackList(string value)
    {
        string normalized = CssSelectedValueParser.ParseGridTrackList(value);
        if (normalized == "none") return Array.Empty<GridTrack>();
        return normalized.Split(' ').Select(track => track.StartsWith("minmax(0,", StringComparison.Ordinal)
            ? GridTrack.ZeroMinFraction(CssSelectedValueParser.Number(track[9..^3] + "fr", "fr"))
            : GridTrack.Pixels(CssSelectedValueParser.Number(track, "px"))).ToArray();
    }

    private static GridPlacement ParseGridPlacement(string value, bool allowSpan)
    {
        string normalized = CssSelectedValueParser.ParseGridPlacement(value, allowSpan);
        if (normalized == "auto") return GridPlacement.Auto;
        if (allowSpan) return GridPlacement.Span(int.Parse(normalized[5..], System.Globalization.CultureInfo.InvariantCulture));
        return GridPlacement.Line(int.Parse(normalized, System.Globalization.CultureInfo.InvariantCulture));
    }

    private static bool IsWellFormedUtf16(string value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            if (char.IsHighSurrogate(value[i]))
            {
                if (i + 1 >= value.Length || !char.IsLowSurrogate(value[++i])) return false;
            }
            else if (char.IsLowSurrogate(value[i])) return false;
        }
        return true;
    }

    internal static bool IsValidTextBoxText(string value) => IsWellFormedUtf16(value) &&
        !value.Any(character => char.IsControl(character) || character is '\u2028' or '\u2029');
}
