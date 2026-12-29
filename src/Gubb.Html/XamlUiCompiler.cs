using System.Globalization;
using System.Diagnostics.CodeAnalysis;
using System.Xml;
using System.Xml.Linq;
using System.Text.Json;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Html;
using Gubb.Styling;

namespace Gubb.Xaml;

/// <summary>Compiles the supported Gubb XAML subset into the retained UI description used by the runtime.</summary>
/// <remarks>
/// <para>Use a <c>View</c> root in the <c>urn:gubb</c> namespace. Gubb uses its own control attributes and implicit styles. WPF markup extensions are unsupported.</para>
/// <para>In a form with a model, <c>BindVisible="ShowShipping"</c> reads a Boolean property one way. A false value hides the element without replacing its CSS display value. A true value leaves visibility to the current styles.</para>
/// </remarks>
public static class XamlUiCompiler
{
    private static readonly XNamespace GubbNamespace = "urn:gubb";
    private static readonly XNamespace XamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";

    /// <summary>Compiles a self-contained XAML string into a UI description.</summary>
    /// <remarks>This method reads no relative files and returns no generated C# bindings. Use the form build for linked CSS, includes and generated model bindings.</remarks>
    /// <param name="source">The complete XAML source text to compile.</param>
    /// <param name="file">The source label used in diagnostics and source locations; defaults to <c>&lt;input&gt;</c>.</param>
    /// <param name="includeSourceMap">Whether to retain source locations in the result.</param>
    /// <returns>The compiled UI description. Its source map is absent when <paramref name="includeSourceMap"/> is false.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is null.</exception>
    /// <exception cref="HtmlCompilationException">The source exceeds the compiler limit or contains malformed or unsupported XAML.</exception>
    /// <exception cref="System.Xml.XmlException">The source is not well-formed XML.</exception>
    public static CompiledUiDescription Compile(string source, string file = "<input>", bool includeSourceMap = true)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Length > HtmlUiCompiler.MaximumSourceCharacters)
            throw new HtmlCompilationException(file, 1, 1, "Source exceeds 256,000 characters.");
        return new Parser(source, file, includeSourceMap, relativeCssSource: null).Parse();
    }

    internal static (CompiledUiDescription Description, IReadOnlyList<RelativeCssInput> Inputs,
        IReadOnlyList<RelativeImageInput> Images) CompileRelativeXamlFile(string xamlPath, string label,
        bool includeSourceMap, string? projectRoot, Action<IReadOnlyList<RelativeFragmentInput>>? fragmentsRead = null,
        Action<HtmlBindingPlan>? bindings = null, GubbComponentDeclarations? componentDeclarations = null,
        Func<string, string, (string ResourceName, CompiledUiDescription Description)>? resolveAsset = null,
        WrapperCatalogue? wrappers = null, bool wrapperDefinition = false,
        Func<string, string, HtmlBindingPlan.Card>? resolveCard = null)
    {
        if (!File.Exists(xamlPath)) throw new FileNotFoundException("Input file was not found.", xamlPath);
        var reader = new CssCatalogueFileReader(totalLimitMessage: RelativeCssSource.InputByteLimitMessage);
        string source = reader.Read(xamlPath, label);
        var cssSource = new RelativeCssSource(xamlPath, source, null, false, projectRoot, reader, captureProvenance: false)
        {
            WrapperDefinition = wrapperDefinition
        };
        var description = new Parser(source, cssSource.HtmlPath, includeSourceMap, cssSource, componentDeclarations, resolveAsset, wrappers, resolveCard).Parse(bindings);
        fragmentsRead?.Invoke(cssSource.XamlFragments);
        return (description, cssSource.Inputs, cssSource.Images);
    }

    internal static bool IsReservedName(string name) =>
        Parser.IsVisualName(name) || name is "View.Resources" or "View.Stylesheet" or "Style" or "Setter" or "Include" or "Parameter";

    internal static bool MatchesName(GubbComponentDeclaration component, string name, string shortName)
    {
        if (component.MarkupNames.Any(markup => markup.Compiler == "xaml" && markup.Name == name))
            return true;
        if ((component.ShortNameOverrides ?? []).Contains("xaml", StringComparer.Ordinal))
            return false;

        string keySuffix = component.Key[(component.Key.LastIndexOf('.') + 1)..];
        return keySuffix == shortName;
    }

    private sealed class Parser
    {
        private const string XamlNamespaceUri = "http://schemas.microsoft.com/winfx/2006/xaml";
        private static readonly Dictionary<string, string> StyleAliases = new(StringComparer.Ordinal)
        {
            ["Width"] = "width", ["Height"] = "height", ["FontSize"] = "font-size",
            ["Background"] = "background-color", ["Foreground"] = "color"
        };

        private string source, file;
        private readonly RelativeCssSource? relativeCssSource;
        internal GubbComponentDeclarations? ComponentDeclarations { get; }
        private readonly Func<string, string, (string ResourceName, CompiledUiDescription Description)>? resolveAsset;
        private readonly Func<string, string, HtmlBindingPlan.Card>? resolveCard;
        private readonly WrapperCatalogue? wrappers;
        private List<FormWrapper>? usedWrappers;
        private readonly List<CompiledNodeDefinition> nodes = [];
        private readonly List<CompiledSourceLocation>? locations;
        private readonly HashSet<string> checkedRadioGroups = new(StringComparer.Ordinal);
        private int autofocusCount;
        private bool hasFileBrowser;
        private readonly List<(Dictionary<string, string> Scope, string Target, bool IsLabel,
            string File, int Line, int Column)> references = [];
        private readonly CssCompiler css;
        private int[] lineStarts;
        private readonly Dictionary<string, (RelativeFragmentInput Input, XDocument Document)> xamlFragments =
            new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        private readonly Dictionary<XElement, (string ResourceName, CompiledUiDescription Description)> componentAssets = [];
        private readonly Dictionary<XElement, GubbComponentDeclaration?> declaredComponents = [];
        private readonly Dictionary<XElement, bool> panelParagraphContent = [];
        private readonly Dictionary<XElement, (DataGridCompiledModel Model, XAttribute?[] ColumnBindings)> boundDataGridModels = [];

        internal Parser(string source, string file, bool includeSourceMap, RelativeCssSource? relativeCssSource,
            GubbComponentDeclarations? componentDeclarations = null,
            Func<string, string, (string ResourceName, CompiledUiDescription Description)>? resolveAsset = null,
            WrapperCatalogue? wrappers = null, Func<string, string, HtmlBindingPlan.Card>? resolveCard = null)
        {
            this.source = source;
            this.file = file;
            locations = includeSourceMap ? [] : null;
            this.relativeCssSource = relativeCssSource;
            ComponentDeclarations = componentDeclarations;
            this.resolveAsset = resolveAsset;
            this.resolveCard = resolveCard;
            this.wrappers = wrappers;
            lineStarts = BuildLineStarts(source);
            css = new CssCompiler(source, file, null, null, null, relativeCssSource, locations, lineStarts);
        }

        private sealed class Scope
        {
            internal Dictionary<string, string> Names { get; } = new(StringComparer.Ordinal);
            internal List<HtmlBindingPlan.Declaration>? Bindings { get; set; }
        }

        private readonly Scope formScope = new();
        private readonly List<HtmlBindingPlan.Partial> partials = [];

        public CompiledUiDescription Parse(Action<HtmlBindingPlan>? bindings = null)
        {
            XDocument document = ReadDocument();
            XElement root = document.Root ?? throw Error(0, "The root element must be View.");
            CheckXmlDepth(root, 0);
            if (root.Name != GubbNamespace + "View") Fail(root, "The root element must be View in namespace urn:gubb.");
            ValidateDocumentNodes(document, root);
            if (relativeCssSource?.WrapperDefinition == true)
                PrepareWrapper(root);

            XAttribute? model = root.Attribute("Model");
            if (model is not null)
            {
                RequireNamedElement(root, "View with a Model");
                ValidateModelType(model);
                formScope.Bindings = [];
            }
            XAttribute? cssAttribute = null;
            XElement? embeddedStylesheet = null;
            List<ImplicitStyle> implicitStyles = [];
            bool sawVisual = false, sawResources = false;
            foreach (XNode child in root.Nodes())
            {
                if (child is XText text)
                {
                    if (!IsFormattingWhitespace(text.Value)) Fail(text, "View accepts only formatting whitespace and visual elements.");
                    continue;
                }
                if (child is not XElement element) throw Error(Offset(child), "Only View.Resources and visual elements are supported under View.");
                if (element.Name == GubbNamespace + "View.Resources")
                {
                    if (sawVisual) Fail(element, "View.Resources must appear before visual elements.");
                    if (sawResources) Fail(element, "View may contain at most one View.Resources element.");
                    sawResources = true;
                    implicitStyles = ParseResources(element);
                }
                else if (element.Name == GubbNamespace + "View.Stylesheet")
                {
                    if (sawVisual) Fail(element, "View.Stylesheet must appear before visual elements.");
                    if (embeddedStylesheet is not null) Fail(element, "View may contain at most one View.Stylesheet element.");
                    ValidatePropertyElementAttributes(element, allowedXName: false);
                    if (element.Elements().Any()) Fail(element, "View.Stylesheet accepts CSS text only.");
                    if (element.Nodes().Any(node => node is not XText)) Fail(element, "View.Stylesheet accepts CSS text only.");
                    embeddedStylesheet = element;
                }
                else
                {
                    sawVisual = true;
                    ValidateVisualElement(element, parentTag: "div", isDirectViewChild: true);
                }
            }

            if (root.Elements().Count(element => element.Name == GubbNamespace + "MenuBar") > 1)
                Fail(root.Elements().Where(element => element.Name == GubbNamespace + "MenuBar").Skip(1).First(), "View accepts only one MenuBar.");
            foreach (XAttribute attribute in root.Attributes())
            {
                if (IsNamespaceDeclaration(attribute)) continue;
                if (attribute == model) continue;
                if (attribute.Name == "Css")
                {
                    if (cssAttribute is not null) Fail(attribute, "View accepts at most one Css file.");
                    cssAttribute = attribute;
                    continue;
                }
                if (attribute.Name == XamlNamespace + "Name" || attribute.Name == "Class" || attribute.Name == "Style" || StyleAliases.ContainsKey(attribute.Name.LocalName) && attribute.Name.NamespaceName.Length == 0)
                    continue;
                Fail(attribute, "Unsupported View attribute.");
            }
            var styleSources = new List<CssCompiler.StyleSource>();
            if (cssAttribute is not null)
            {
                if (relativeCssSource is null)
                    Fail(cssAttribute, "Css requires relative XAML file compilation; Compile does not read files.");
                if (string.IsNullOrWhiteSpace(cssAttribute.Value)) Fail(cssAttribute, "Css must name one relative stylesheet file.");
                styleSources.Add(new CssCompiler.LinkedStyleSource(cssAttribute.Value, Offset(cssAttribute)));
            }
            if (embeddedStylesheet is not null)
            {
                string text = string.Concat(embeddedStylesheet.Nodes().OfType<XText>().Select(node => node.Value));
                int textOffset = embeddedStylesheet.Nodes().OfType<XText>().FirstOrDefault() is { } textNode
                    ? XamlTextOffset(textNode) : Offset(embeddedStylesheet);
                styleSources.Add(new CssCompiler.InlineStyleSource(textOffset, text));
            }
            css.ParseStyleSources(styleSources, css.WrapperDefaults(usedWrappers));

            foreach (ImplicitStyle style in implicitStyles)
            {
                var declarations = new List<CompiledStyleValue>();
                List<int>? declarationOffsets = null;
                foreach (Setter setter in style.Setters)
                {
                    string property = StyleAliases[setter.Property.Value];
                    string value = CssValue(setter.Property.Value, setter.Value.Value, setter.Value);
                    declarations.AddRange(ParseAlias(property, value, setter.Value, out List<int>? offsets));
                    if (offsets is not null) (declarationOffsets ??= []).AddRange(offsets);
                }
                string selectorText = style.TargetType.Value == "Label" ? "label" : "button";
                css.AppendImplicitRule(Selector.Parse(selectorText), selectorText, declarations,
                    Offset(style.TargetType), declarationOffsets ?? [], source, file);
            }

            int rootIndex = MakeNode(root, 0, formScope, isRoot: true);
            if (rootIndex != 0) throw new InvalidOperationException("Root must be the first compiled node.");
            foreach (var reference in references)
            {
                reference.Scope.TryGetValue(reference.Target, out string? kind);
                // A registered component's factory determines the actual control type at load time.
                bool supported = reference.IsLabel
                    ? kind is "checkbox" or "radiobutton" or "textbox" or "textarea" or "slider" or "button"
                        or "select" or "numericupdown" or "combobox" or "component"
                    : kind == "scrollviewport";
                if (!supported)
                    throw new HtmlCompilationException(reference.File, reference.Line, reference.Column, reference.IsLabel
                        ? $"Label For must name a supported target in this instance. Check '{reference.Target}'."
                        : $"ScrollBar ViewportId must name a ScrollViewport in this instance. Check '{reference.Target}'.");
            }
            css.ValidateRetainedDeclarations(nodes.SelectMany(node => node.InlineStyle));
            var description = new CompiledUiDescription(nodes, css.Rules, 0,
                locations is null ? null : new CompiledSourceMap(locations));
            try
            {
                CompiledUiCodec.Write(Stream.Null, description);
            }
            catch (InvalidDataException error)
            {
                Fail(root, error.Message);
            }

            if (model is not null)
            {
                // Generated helpers locate placements with FindAll<UiInstance> across the entire form.
                foreach (var partial in partials)
                    if (nodes.Count(node => node.IsInstanceBoundary && node.Id == partial.RootId) != 1)
                        throw new HtmlCompilationException(partial.SelectorFile, partial.SelectorLine, partial.SelectorColumn,
                            $"Bound Include '{partial.RootId}' must have a unique instance name across the form.");
                var (line, column) = Position(Offset(model));
                bindings?.Invoke(new HtmlBindingPlan(nodes[0].Id!, model.Value, file, line, column, formScope.Bindings!, partials));
            }
            return description;
        }

        private XDocument ReadDocument()
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                CheckCharacters = true,
                IgnoreComments = false,
                IgnoreProcessingInstructions = false,
                IgnoreWhitespace = false,
                MaxCharactersInDocument = HtmlUiCompiler.MaximumSourceCharacters,
                MaxCharactersFromEntities = 1024,
                ConformanceLevel = ConformanceLevel.Document
            };
            using var input = new StringReader(source);
            using XmlReader reader = XmlReader.Create(input, settings, file);
            return XDocument.Load(reader, LoadOptions.PreserveWhitespace | LoadOptions.SetLineInfo);
        }

        private void ValidateDocumentNodes(XDocument document, XElement root)
        {
            foreach (XNode node in document.Nodes())
            {
                if (ReferenceEquals(node, root)) continue;
                if (node is XText text && IsFormattingWhitespace(text.Value)) continue;
                Fail(node, "The document must contain one View root and no other content.");
            }
            foreach (XElement element in root.DescendantsAndSelf())
            {
                foreach (XAttribute attribute in element.Attributes())
                {
                    if (!IsNamespaceDeclaration(attribute)) continue;
                    if (attribute.Value is XamlNamespaceUri or "urn:gubb" ||
                        ComponentDeclarations is not null && IsComponentNamespace(attribute.Value)) continue;
                    Fail(attribute, "Only the urn:gubb default namespace and standard x namespace are supported.");
                }
                foreach (XAttribute attribute in element.Attributes())
                    if (!IsNamespaceDeclaration(attribute) && IsMarkupExtension(attribute.Value))
                        Fail(attribute, "Markup extensions and bindings are unsupported in XAML attribute values.");
                foreach (XNode child in element.Nodes())
                    if (child is not XElement && child is not XText)
                        Fail(child, "Comments and processing instructions are unsupported.");
            }
        }

        private void PrepareWrapper(XElement view)
        {
            ValidatePropertyElementAttributes(view, allowedXName: false, allowed: ["Css"]);
            XElement[] roots = view.Elements().ToArray();
            if (roots.Length != 1 || roots[0].Name.LocalName is not ("Panel" or "Expander"))
                Fail(view, "A wrapper View requires one anonymous Panel or Expander.");

            XElement visual = roots[0];
            foreach (XElement element in visual.DescendantsAndSelf())
            {
                string type = element.Name.LocalName;
                if (element.Name.Namespace != GubbNamespace ||
                    type is not ("Panel" or "Label") && element != visual)
                    Fail(element, "A wrapper accepts only presentation panels and labels inside its visual root.");
                string[] allowed = type switch
                {
                    "Expander" => ["Caption", "CaptionFrom", "IsExpanded", "Class", "Style"],
                    "Label" => ["Text", "TextFrom", "Class", "Style"],
                    _ => ["GubbContent", "Class", "Style"]
                };
                ValidatePropertyElementAttributes(element, allowedXName: false, allowed, allowStyleAliases: true);

                string? id = element == visual ? FormWrapper.VisualId : null;
                if (element.Attribute("GubbContent") is { } body)
                {
                    if (element == visual || body.Value != "true" ||
                        element.Nodes().Any(node => node is not XText text || !IsFormattingWhitespace(text.Value)))
                        Fail(body, "Use GubbContent=\"true\" on an empty nested Panel.");
                    element.RemoveNodes();
                    id = FormWrapper.BodyId;
                    body.Remove();
                }

                string target = type == "Expander" ? "Caption" : "Text";
                if (element.Attribute(target + "From") is { } parameter)
                {
                    if (!CompiledComponentParameters.IsValidName(parameter.Value))
                        Fail(parameter, "Use a lowercase wrapper parameter name.");
                    if (element.Attribute(target) is null)
                        Fail(parameter, $"{parameter.Name} requires literal {target}.");
                    id = FormWrapper.ParameterId(parameter.Value);
                    parameter.Remove();
                }
                if (id is not null)
                    element.SetAttributeValue(XamlNamespace + "Name", id);
            }
        }

        private void NormalizeNamedComponent(XElement element)
        {
            if (element.Name.Namespace == GubbNamespace && IsReservedName(element.Name.LocalName))
                return;

            if (element.Name.Namespace == GubbNamespace && wrappers?.FindXaml(element.Name.LocalName) is { } wrapper)
            {
                element.AddAnnotation(wrapper);
                element.Name = GubbNamespace + "Component";
                (usedWrappers ??= []).Add(wrapper);
                return;
            }

            if (ComponentDeclarations is null)
            {
                if (element.Name.Namespace == GubbNamespace) return;
                Fail(element, "Named XAML component elements require component declarations.");
            }

            string shortName = ComponentBindingSpelling.ToBindingName(element.Name.LocalName);
            string? prefix = element.Name.NamespaceName.StartsWith("urn:gubb:", StringComparison.Ordinal)
                ? element.Name.NamespaceName["urn:gubb:".Length..]
                : null;
            if (element.Name.Namespace != GubbNamespace && prefix is null)
                Fail(element, "Visual elements must use namespace urn:gubb or a declared urn:gubb:<component-prefix> namespace.");
            if (prefix is not null && !IsComponentKeyPrefix(prefix))
                Fail(element, $"Component namespace '{element.Name.NamespaceName}' must end in one lowercase key prefix.");
            GubbComponentDeclaration[] matches = ComponentDeclarations!.Components.Where(component =>
                (prefix is null || component.Key.StartsWith(prefix + ".", StringComparison.Ordinal)) &&
                MatchesName(component, element.Name.LocalName, shortName)).ToArray();
            if (matches.Length == 0)
                Fail(element, prefix is null
                    ? $"No declared XAML component matches element '{element.Name.LocalName}'."
                    : $"No declared XAML component in key prefix '{prefix}' matches element '{element.Name.LocalName}'.");
            if (matches.Length > 1)
            {
                string keys = string.Join(", ", matches.Select(component => component.Key).Order(StringComparer.Ordinal));
                Fail(element, $"XAML component name '{element.Name.LocalName}' is ambiguous. Use a component namespace prefix. Candidates: {keys}.");
            }
            if (element.Attribute("Key") is XAttribute explicitKey)
                Fail(explicitKey, "A named component element already identifies its key and cannot also declare Key.");

            declaredComponents.Add(element, matches[0]);
            element.Name = GubbNamespace + "Component";
            element.SetAttributeValue("Key", matches[0].Key);
        }

        private static bool IsComponentNamespace(string value) => value.StartsWith("urn:gubb:", StringComparison.Ordinal);

        private static bool IsComponentKeyPrefix(string value) => value.Length != 0 && value[0] is >= 'a' and <= 'z' &&
            value.All(character => character is >= 'a' and <= 'z' or >= '0' and <= '9' or '-');

        private List<ImplicitStyle> ParseResources(XElement resources)
        {
            ValidatePropertyElementAttributes(resources, allowedXName: false);
            var styles = new List<ImplicitStyle>();
            var targets = new HashSet<string>(StringComparer.Ordinal);
            foreach (XNode node in resources.Nodes())
            {
                if (node is XText text)
                {
                    if (!IsFormattingWhitespace(text.Value)) Fail(text, "View.Resources accepts only formatting whitespace and implicit Style elements.");
                    continue;
                }
                if (node is not XElement style || style.Name != GubbNamespace + "Style")
                    throw Error(Offset(node), "View.Resources supports only implicit Style elements.");
                ValidatePropertyElementAttributes(style, allowedXName: false, allowed: ["TargetType"]);
                XAttribute target = RequiredAttribute(style, "TargetType");
                if (target.Value is not ("Label" or "Button")) Fail(target, "Style TargetType must be Label or Button.");
                if (!targets.Add(target.Value)) Fail(target, $"View.Resources already declares an implicit {target.Value} style.");
                var setters = new List<Setter>();
                var properties = new HashSet<string>(StringComparer.Ordinal);
                foreach (XNode child in style.Nodes())
                {
                    if (child is XText whitespace)
                    {
                        if (!IsFormattingWhitespace(whitespace.Value)) Fail(whitespace, "Style accepts only formatting whitespace and Setter elements.");
                        continue;
                    }
                    if (child is not XElement setter || setter.Name != GubbNamespace + "Setter")
                        throw Error(Offset(child), "Style supports only Setter elements.");
                    ValidatePropertyElementAttributes(setter, allowedXName: false, allowed: ["Property", "Value"]);
                    XAttribute property = RequiredAttribute(setter, "Property");
                    XAttribute value = RequiredAttribute(setter, "Value");
                    if (!StyleAliases.ContainsKey(property.Value)) Fail(property, "Setter Property must be Width, Height, FontSize, Background or Foreground.");
                    if (!properties.Add(property.Value)) Fail(property, $"Style repeats Setter Property '{property.Value}'.");
                    foreach (XNode setterContent in setter.Nodes())
                        if (setterContent is not XText setterWhitespace || !IsFormattingWhitespace(setterWhitespace.Value))
                            Fail(setterContent, "Setter must be empty apart from formatting whitespace.");
                    setters.Add(new Setter(property, value));
                }
                styles.Add(new ImplicitStyle(target, setters));
            }
            return styles;
        }

        internal static bool IsVisualName(string name) => VisualKinds.ContainsKey(name);

        private static readonly Dictionary<string, (string Kind, string Tag)> VisualKinds = new(StringComparer.Ordinal)
        {
            ["View"] = ("element", "div"), ["Panel"] = ("element", "div"),
            ["Label"] = ("label", "label"), ["Button"] = ("button", "button"),
            ["Image"] = ("image", "img"),
            ["TextBox"] = ("textbox", "input"), ["TextEditor"] = ("textarea", "textarea"),
            ["CheckBox"] = ("checkbox", "input"), ["RadioButton"] = ("radiobutton", "input"),
            ["ToggleButton"] = ("togglebutton", "button"), ["LinkLabel"] = ("linklabel", "span"),
            ["SplitButton"] = ("splitbutton", "button"), ["ProgressBar"] = ("progress", "progress"),
            ["Slider"] = ("slider", "input"), ["RangeSlider"] = ("rangeslider", "div"),
            ["Rating"] = ("rating", "div"), ["NumericUpDown"] = ("numericupdown", "div"),
            ["DomainUpDown"] = ("domainupdown", "div"), ["DropDownList"] = ("select", "select"),
            ["ComboBox"] = ("combobox", "div"), ["Calendar"] = ("calendar", "div"),
            ["DatePicker"] = ("datepicker", "div"), ["TimePicker"] = ("timepicker", "div"),
            ["ColourField"] = ("colourfield", "div"), ["ColourPicker"] = ("colourpicker", "div"),
            ["GroupBox"] = ("groupbox", "div"), ["Expander"] = ("expander", "div"),
            ["SplitContainer"] = ("splitcontainer", "div"), ["TabView"] = ("tabview", "div"),
            ["ToolBar"] = ("toolbar", "div"), ["MenuBar"] = ("element", "ul"),
            ["ScrollPanel"] = ("scrollpanel", "div"), ["ScrollViewport"] = ("scrollviewport", "div"),
            ["ScrollBar"] = ("scrollbar", "div"), ["FileBrowser"] = ("filebrowser", "div"),
            ["PropertyGrid"] = ("propertygrid", "div"), ["DataGrid"] = ("datagrid", "div"),
            ["RichTextView"] = ("richtextview", "div"), ["StatusBar"] = ("statusbar", "footer"),
            ["BarChart"] = ("barchart", "div"), ["ListView"] = ("listview", "div"),
            ["ListBox"] = ("listbox", "ul"), ["TreeView"] = ("treeview", "div"),
            ["Component"] = ("component", "div")
        };

        private void ValidateVisualElement(XElement element, string parentTag, bool isDirectViewChild = false)
        {
            NormalizeNamedComponent(element);
            if (element.Name.Namespace != GubbNamespace) Fail(element, "Visual elements must use namespace urn:gubb.");
            string type = element.Name.LocalName;
            bool isInclude = type == "Include";
            if (type == "View" || !isInclude && !VisualKinds.ContainsKey(type))
                Fail(element, "The visual element is not supported.");
            string tag = isInclude ? "div" : type == "Panel" ? element.Attribute("Tag")?.Value ?? "div" : VisualKinds[type].Tag;
            if (type == "Panel" && !IsSupportedContentTag(tag))
                Fail((XObject?)element.Attribute("Tag") ?? element, "Panel Tag must name a supported generic content element.");
            if (type == "Panel" && element.Attribute("Instance") is { } instance)
            {
                if (instance.Value is not ("true" or "false")) Fail(instance, "Panel Instance must be true or false.");
                if (instance.Value == "true")
                {
                    if (tag != "div") Fail(instance, "Instance is supported only on a nested Panel with the default div Tag.");
                    RequireNamedElement(element, "Instance Panel");
                }
            }
            ValidateContentParent(element, tag, parentTag);
            if (isInclude)
            {
                ValidateInclude(element);
                return;
            }
            if (type == "MenuBar")
            {
                ValidateMenuBarMarkup(element, isDirectViewChild);
                return;
            }
            if (type == "Component")
            {
                ValidateComponent(element);
                return;
            }
            if (type is "ScrollBar" or "FileBrowser")
            {
                ValidatePropertyElementAttributes(element, allowedXName: true,
                    allowed: type == "ScrollBar" ? ["ViewportId", "Orientation", "Class", "Style"] : ["Class", "Style"], allowStyleAliases: true);
                RequireNamedElement(element, type);
                if (type == "ScrollBar")
                {
                    XAttribute target = RequiredAttribute(element, "ViewportId");
                    if (string.IsNullOrWhiteSpace(target.Value) || target.Value.Any(char.IsWhiteSpace) || target.Value.StartsWith('#'))
                        Fail(target, "ScrollBar ViewportId must be a bare non-blank ScrollViewport x:Name.");
                    XAttribute orientation = RequiredAttribute(element, "Orientation");
                    if (orientation.Value is not ("vertical" or "horizontal")) Fail(orientation, "ScrollBar Orientation must be vertical or horizontal.");
                }
                foreach (XNode child in element.Nodes())
                    if (child is XText text && IsFormattingWhitespace(text.Value)) continue;
                    else Fail(child, $"{type} is a leaf and does not accept content.");
                return;
            }
            if (type == "ScrollViewport")
            {
                ValidatePropertyElementAttributes(element, allowedXName: true, allowed: ["Class", "Style"], allowStyleAliases: true);
                RequireNamedElement(element, type);
                XElement[] children = element.Elements().ToArray();
                if (children.Length != 1) Fail(element, "ScrollViewport requires exactly one visual child.");
                foreach (XNode child in element.Nodes())
                    if (child is XText text && IsFormattingWhitespace(text.Value)) continue;
                    else if (child is not XElement) Fail(child, "ScrollViewport accepts one visual child and formatting whitespace.");
                ValidateVisualElement(children[0], parentTag: "div");
                return;
            }
            if (type == "ScrollPanel")
            {
                RequireNamedElement(element, type);
                XAttribute? height = element.Attribute("ViewportHeight");
                if (height is not null &&
                    (!double.TryParse(height.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsedHeight) ||
                     !double.IsFinite(parsedHeight) || parsedHeight <= 0))
                    Fail(height, "ScrollPanel ViewportHeight must be a finite positive Number.");
                ValidatePropertyElementAttributes(element, allowedXName: true, allowed: ["ViewportHeight", "Class", "Style"], allowStyleAliases: true);
            }
            if (IsJsonModelControl(type))
            {
                ValidateModelControl(element);
                return;
            }
            if (type is "ListBox" or "TreeView")
            {
                ValidateSimpleModelControl(element);
                return;
            }
            if (type == "TabView")
            {
                ValidateTabViewMarkup(element);
                return;
            }
            if (type is "Label" or "Button" or "Image" or "TextBox" or "TextEditor" or "CheckBox" or "RadioButton" or "ToggleButton" or
                "LinkLabel" or "SplitButton" or "ProgressBar" or "Slider" or "RangeSlider" or "Rating" or "NumericUpDown" or
                "Calendar" or "DatePicker" or "TimePicker" or "ColourField" or "ColourPicker")
            {
                foreach (XNode child in element.Nodes())
                {
                    if ((type is "Label" or "Button") && child is XElement icon && icon.Name == GubbNamespace + "Icon") continue;
                    if (child is XText text && type == "TextEditor") continue;
                    if (child is not XText whitespace || !IsFormattingWhitespace(whitespace.Value))
                        Fail(child, $"{type} is a leaf and does not accept child elements.");
                }
                return;
            }
            if (type is "DropDownList" or "ComboBox" or "DomainUpDown")
            {
                foreach (XNode child in element.Nodes())
                    if (child is not XText text || !IsFormattingWhitespace(text.Value))
                        if (child is not XElement option || option.Name != GubbNamespace + "Item")
                            Fail(child, $"{type} accepts only Item children and formatting whitespace.");
                return;
            }
            if (type == "SplitContainer")
            {
                XElement[] panes = element.Elements().ToArray();
                if (panes.Length != 2 || panes.Any(pane => pane.Name != GubbNamespace + "Panel"))
                    Fail(element, "SplitContainer requires exactly two direct Panel pane roots.");
                foreach (XElement pane in panes)
                    if (pane.Attribute("Tag") is { } paneTag && paneTag.Value != "div")
                        Fail(paneTag, "SplitContainer panes must use the default div Tag.");
            }
            if (type == "ToolBar" && element.Elements().Any(child => child.Name != GubbNamespace + "Button"))
                Fail(element, "ToolBar accepts only direct Button children.");
            if (type == "Panel" && IsVoidContentTag(tag))
            {
                if (element.Nodes().Any()) Fail(element, $"Panel Tag '{tag}' cannot contain content.");
                return;
            }
            if (type == "Panel" && tag is "ul" or "ol")
            {
                foreach (XNode child in element.Nodes())
                {
                    if (child is XText whitespace && IsFormattingWhitespace(whitespace.Value)) continue;
                    if (child is not XElement item || item.Name != GubbNamespace + "Panel" || item.Attribute("Tag")?.Value != "li")
                        Fail(child, $"Panel Tag '{tag}' accepts only direct Panel Tag='li' children and formatting whitespace.");
                }
            }
            if (type == "Panel") ValidateContentChildren(element, tag);
            foreach (XNode child in element.Nodes())
            {
                if (child is XText text)
                {
                    if (type != "Panel" && !IsFormattingWhitespace(text.Value)) Fail(text, $"{type} accepts only formatting whitespace and visual elements.");
                }
                else if (child is XElement visual) ValidateVisualElement(visual, parentTag: tag);
                else Fail(child, $"{type} accepts only visual elements and formatting whitespace.");
            }
        }

        private void ValidateTabViewMarkup(XElement element)
        {
            foreach (XNode child in element.Nodes())
            {
                if (child is XText whitespace && IsFormattingWhitespace(whitespace.Value)) continue;
                if (child is not XElement page)
                {
                    Fail(child, "TabView accepts only direct Page elements and formatting whitespace.");
                    return;
                }
                if (page.Name != GubbNamespace + "Page") Fail(page, "TabView accepts only direct Page elements and formatting whitespace.");
                ValidatePropertyElementAttributes(page, allowedXName: true, allowed: ["Title", "Class", "Style"]);
                XAttribute title = RequiredAttribute(page, "Title");
                if (string.IsNullOrWhiteSpace(title.Value) || !Utf16Text.IsWellFormed(title.Value))
                    Fail(title, "A TabView Page requires a non-blank well-formed Title.");
                XElement[] roots = page.Elements().ToArray();
                if (roots.Length != 1)
                {
                    Fail(page, "A TabView Page requires exactly one visual root element.");
                    continue;
                }
                foreach (XNode pageContent in page.Nodes())
                    if (pageContent is XText text && IsFormattingWhitespace(text.Value)) continue;
                    else if (pageContent is not XElement) Fail(pageContent, "A TabView Page accepts only one visual root and formatting whitespace.");
                ValidateVisualElement(roots[0], parentTag: "div");
            }
        }

        private void ValidateMenuBarMarkup(XElement element, bool isDirectViewChild)
        {
            if (!isDirectViewChild) Fail(element, "MenuBar must be a direct child of View.");
            ValidatePropertyElementAttributes(element, allowedXName: true, allowed: ["Label", "LabelledBy", "Class", "Style"]);
            string? label = element.Attribute("Label")?.Value;
            string? labelledBy = element.Attribute("LabelledBy")?.Value;
            var headerIds = new HashSet<string>(StringComparer.Ordinal);
            XElement[] headers = element.Elements().ToArray();
            foreach (XNode child in element.Nodes())
                if (child is XText text && IsFormattingWhitespace(text.Value)) continue;
                else if (child is not XElement header || header.Name != GubbNamespace + "Header")
                    Fail(child, "MenuBar accepts only direct Header elements and formatting whitespace.");
            if (headers.Length == 0 || headers.Length > 256) Fail(element, "MenuBar requires 1–256 Header elements.");
            foreach (XElement header in headers)
            {
                ValidatePropertyElementAttributes(header, allowedXName: true, allowed: ["Text", "PopupLabel", "PopupHidden", "Class", "Style"]);
                string id = header.Attribute(XamlNamespace + "Name")?.Value ?? "";
                if (string.IsNullOrWhiteSpace(id) || !headerIds.Add(id))
                    Fail((XObject?)header.Attribute(XamlNamespace + "Name") ?? header, "Each MenuBar Header requires a unique non-blank x:Name.");
                ValidateMenuItems(header, allowSubmenu: true);
                if (header.Attribute("PopupHidden") is { } popupHidden && popupHidden.Value is not ("true" or "false"))
                    Fail(popupHidden, "PopupHidden must be true or false.");
            }
            if (label is not null && string.IsNullOrWhiteSpace(label)) Fail(element.Attribute("Label")!, "MenuBar Label must be non-blank.");
            if (labelledBy is not null && !headerIds.Contains(labelledBy)) Fail(element.Attribute("LabelledBy")!, "MenuBar LabelledBy must match a Header x:Name.");

            void ValidateMenuItems(XElement owner, bool allowSubmenu)
            {
                foreach (XNode child in owner.Nodes())
                {
                    if (child is XText whitespace && IsFormattingWhitespace(whitespace.Value)) continue;
                    if (child is not XElement item)
                    {
                        Fail(child, "Menu items must be Command, Separator or Submenu elements.");
                        continue;
                    }
                    if (item.Name == GubbNamespace + "Command")
                    {
                        ValidatePropertyElementAttributes(item, allowedXName: false, allowed: ["Text", "CommandKey"]);
                        _ = RequiredAttribute(item, "Text");
                        XAttribute key = RequiredAttribute(item, "CommandKey");
                        if (!AuthoredMenuModel.IsValidCommandKey(key.Value)) Fail(key, "CommandKey must be 1–64 ASCII letters, digits, dots, underscores or hyphens.");
                        if (item.Nodes().Any()) Fail(item, "Command does not accept content.");
                    }
                    else if (item.Name == GubbNamespace + "Separator")
                    {
                        ValidatePropertyElementAttributes(item, allowedXName: false);
                        if (item.Nodes().Any()) Fail(item, "Separator does not accept content.");
                    }
                    else if (item.Name == GubbNamespace + "Submenu")
                    {
                        if (!allowSubmenu) Fail(item, "Authored menus support one submenu level.");
                        ValidatePropertyElementAttributes(item, allowedXName: false, allowed: ["Text", "Label", "Hidden"]);
                        _ = RequiredAttribute(item, "Text");
                        if (item.Attribute("Hidden") is { } hidden && hidden.Value is not ("true" or "false")) Fail(hidden, "Hidden must be true or false.");
                        ValidateMenuItems(item, allowSubmenu: false);
                    }
                    else Fail(item, "Menu items must be Command, Separator or Submenu elements.");
                }
            }
        }

        private void RequireNamedElement(XElement element, string type)
        {
            XAttribute name = RequiredAttribute(element, XamlNamespace + "Name");
            if (string.IsNullOrWhiteSpace(name.Value)) Fail(name, $"{type} requires a non-blank x:Name.");
        }

        private void ValidateComponent(XElement element)
        {
            FormWrapper? wrapper = element.Annotation<FormWrapper>();
            string[] allowed = wrapper is null ? ["Key", "Source", "Class", "Style"] : ["Class", "Style"];
            ValidatePropertyElementAttributes(element, allowedXName: true, allowed, allowStyleAliases: true);
            if (wrapper is null || wrapper.VisualKind == "expander")
                RequireNamedElement(element, "Component");

            XAttribute? key = element.Attribute("Key");
            XAttribute? source = element.Attribute("Source");
            if (wrapper is null && (key is null) == (source is null))
                Fail(element, "Component must declare exactly one of Key or Source.");
            if (source is not null)
            {
                if (!IsRelativeGubbPath(source.Value))
                    Fail(source, "Component Source must be a relative .gubb path using forward slashes.");
                if (resolveAsset is null)
                    Fail(source, "Component Source requires relative file-backed compilation with a project asset resolver.");
                if (element.Nodes().Any(node => node is not XText whitespace || !IsFormattingWhitespace(whitespace.Value)))
                    Fail(element, "A compiled Component Source does not accept child content or Parameter elements.");
                try { componentAssets[element] = resolveAsset!(file, source.Value); }
                catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException)
                {
                    Fail(source, $"Could not resolve compiled component '{source.Value}': {error.Message}");
                }
                if (!HtmlBindingPlan.TryValidateTemplateExportNames(componentAssets[element].Description, out string? exportError))
                    Fail(source, $"Compiled component '{source.Value}': {exportError}");
                var providedBindings = element.Attributes().Select(ReadBinding).OfType<VisualBinding>()
                    .Where(binding => binding.ClassToken is null)
                    .Select(binding => ComponentBindingSpelling.ToBindingName(binding.Member))
                    .ToHashSet(StringComparer.Ordinal);
                string[] missingActions = HtmlBindingPlan.MissingTemplateActionSlots(componentAssets[element].Description, providedBindings).ToArray();
                if (missingActions.Length != 0)
                {
                    string[] bindingNames = missingActions.Select(slot => "Bind" + string.Concat(
                        slot.Split('-').Select(part => char.ToUpperInvariant(part[0]) + part[1..]))).ToArray();
                    Fail(source, $"Compiled component action exports must be bound on the host: {string.Join(", ", bindingNames)}.");
                }
                return;
            }
            if (key is not null)
            {
                if (ComponentDeclarations is null && !CompiledComponentRegistration.IsValidKey(key.Value))
                    Fail(key, "Component Key must be a valid namespaced lowercase key or a declared short name.");
                GetDeclaredComponent(element, key);
            }

            foreach (XNode child in element.Nodes())
            {
                if (child is XText whitespace && IsFormattingWhitespace(whitespace.Value))
                    continue;
                if (child is not XElement visual)
                    Fail(child, "A component accepts only Parameter, visual elements and formatting whitespace.");
                else if (visual.Name != GubbNamespace + "Parameter")
                    ValidateVisualElement(visual, parentTag: "div");
            }
        }

        private static bool IsRelativeGubbPath(string value) => value.Length > 5 && value[0] != '/' && !value.Contains('\\') &&
            !Path.IsPathRooted(value) && value.EndsWith(".gubb", StringComparison.OrdinalIgnoreCase) &&
            value.Split('/').All(part => part.Length != 0 && part is not ("." or ".."));

        private sealed record VisualBinding(XAttribute Source, string Member, string? Direction, string? ClassToken = null);

        private VisualBinding? ReadBinding(XAttribute attribute)
        {
            if (attribute.Annotation<VisualBinding>() is { } parsed)
                return parsed;

            string name = attribute.Name.LocalName;
            if (attribute.Name.NamespaceName.Length != 0 || !name.StartsWith("Bind", StringComparison.Ordinal))
                return null;
            if (attribute.Parent is not { } element || element.Name.Namespace != GubbNamespace ||
                !VisualKinds.ContainsKey(element.Name.LocalName))
                return null;
            if (relativeCssSource?.WrapperDefinition == true)
                return null;
            if (name.StartsWith("BindClass.", StringComparison.Ordinal) && name is not ("BindClass.OneWay" or "BindClass.TwoWay"))
            {
                string token = name["BindClass.".Length..];
                FormWrapper? wrapper = element.Annotation<FormWrapper>();
                string? problem = HtmlBindingPlan.ClassBindingError(token, element.Attribute("Class")?.Value,
                    wrapper, element.Attribute(XamlNamespace + "Name")?.Value ?? element.Name.LocalName);
                if (problem is not null)
                    Fail(attribute, problem);
                var flag = new VisualBinding(attribute, "Class", null, token);
                attribute.AddAnnotation(flag);
                return flag;
            }
            if (element.Annotation<FormWrapper>() is not null)
                return null;
            if (element.Name.LocalName == "DataGrid" && name == "BindColumns")
                return null;

            int dot = name.IndexOf('.');
            string member = dot < 0 ? name["Bind".Length..] : name["Bind".Length..dot];
            string? direction = null;
            if (dot >= 0)
            {
                direction = name[dot..] switch
                {
                    ".OneWay" => "one-way",
                    ".TwoWay" => "two-way",
                    _ => throw Error(Offset(attribute), $"Invalid binding direction in '{name}'. Use .OneWay or .TwoWay.")
                };
            }
            if (!HtmlBindingPlan.IsIdentifier(member))
                Fail(attribute, $"'{name}' must name one binding target.");
            if (element.Name.LocalName != "Component" && BindingSlot(member) is null)
                Fail(attribute, $"Attribute '{name}' is not supported on {element.Name.LocalName}.");

            var binding = new VisualBinding(attribute, member, direction);
            attribute.AddAnnotation(binding);
            return binding;
        }

        private XAttribute? FindBinding(XElement element, string member) =>
            element.Attributes().FirstOrDefault(attribute => ReadBinding(attribute)?.Member == member);

        private static string? BindingSlot(string member) => member switch
        {
            "Text" => "text",
            "Value" => "value",
            "Checked" => "checked",
            "Caption" => "caption",
            "IsEnabled" => "enabled",
            "Command" => "command",
            "CommandParameter" => "command-parameter",
            "Visible" => "visible",
            "Source" => "source",
            "SourcePath" => "source-path",
            "Items" => "items",
            "SelectedItem" => "selected-item",
            "SelectedValue" => "selected-value",
            "SelectedRowKey" => "selected-row-key",
            _ => null
        };

        private GubbComponentDeclaration? ResolveDeclaredComponent(XAttribute key)
        {
            if (ComponentDeclarations is null) return null;
            try { return ComponentDeclarations.Resolve(key.Value, "xaml"); }
            catch (InvalidOperationException error) { Fail(key, error.Message); }
            catch (KeyNotFoundException error)
            {
                if (!CompiledComponentRegistration.IsValidKey(key.Value)) Fail(key, error.Message);
            }
            return null;
        }

        private GubbComponentDeclaration? GetDeclaredComponent(XElement element, XAttribute key)
        {
            if (declaredComponents.TryGetValue(element, out GubbComponentDeclaration? component))
                return component;

            component = ResolveDeclaredComponent(key);
            declaredComponents.Add(element, component);

            return component;
        }

        private Dictionary<string, string> ReadComponentParameters(XElement element, FormWrapper? wrapper)
        {
            var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (XElement parameter in element.Elements(GubbNamespace + "Parameter"))
            {
                ValidatePropertyElementAttributes(parameter, allowedXName: false, allowed: ["Name", "Value"]);
                XAttribute name = RequiredAttribute(parameter, "Name");
                XAttribute value = RequiredAttribute(parameter, "Value");
                if (!CompiledComponentParameters.IsValidName(name.Value)) Fail(name, "Parameter Name is invalid.");
                if (wrapper is not null && !wrapper.Accepts(name.Value))
                    Fail(name, $"Wrapper has no parameter '{name.Value}'.");
                if (!parameters.TryAdd(name.Value, value.Value)) Fail(name, $"Parameter '{name.Value}' is repeated.");
                if (parameters.Count > CompiledComponentParameters.MaximumCount) Fail(name, $"A Component supports at most {CompiledComponentParameters.MaximumCount} parameters.");
                if (parameter.Nodes().Any(node => node is not XText text || !IsFormattingWhitespace(text.Value)))
                    Fail(parameter, "Parameter does not accept content.");
            }
            return parameters;
        }

        private void ValidateInclude(XElement include)
        {
            ValidatePropertyElementAttributes(include, allowedXName: true, allowed: ["Source", "BindModel"]);
            RequireNamedElement(include, "Include");
            XAttribute sourceAttribute = RequiredAttribute(include, "Source");
            if (!IsRelativeXamlPath(sourceAttribute.Value))
                Fail(sourceAttribute, "Include Source must be a relative .xaml path using forward slashes.");
            foreach (XNode child in include.Nodes())
                if (child is not XText whitespace || !IsFormattingWhitespace(whitespace.Value))
                    Fail(child, "Include accepts formatting whitespace only.");
            if (relativeCssSource is null || !relativeCssSource.ProjectRootMode)
                Fail(sourceAttribute, "Include requires relative file-backed compilation with an explicit project root.");

            GetXamlFragment(sourceAttribute);
        }

        private (RelativeFragmentInput Input, XDocument Document) GetXamlFragment(XAttribute sourceAttribute)
        {
            RelativeFragmentInput input;
            try { input = relativeCssSource!.ReadXamlFragmentReference(file, sourceAttribute.Value); }
            catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException)
            {
                Fail(sourceAttribute, error.Message);
                throw;
            }
            if (xamlFragments.TryGetValue(input.Identity, out var cached)) return cached;
            XDocument document;
            try { document = WithSource(input.Text, input.Path, ReadDocument); }
            catch (XmlException error)
            {
                throw new HtmlCompilationException(input.Path, Math.Max(1, error.LineNumber), Math.Max(1, error.LinePosition),
                    $"XAML fragment parse error: {error.Message}");
            }
            XElement root = document.Root ?? throw new HtmlCompilationException(input.Path, 1, 1, "An XAML fragment requires one Panel root.");
            WithSource(input.Text, input.Path, () =>
            {
                CheckXmlDepth(root, 0);
                ValidateDocumentNodes(document, root);
                XElement? nestedInclude = root.DescendantsAndSelf().FirstOrDefault(element => element.Name == GubbNamespace + "Include");
                if (nestedInclude is not null) Fail(nestedInclude, "XAML fragments cannot contain nested Include elements.");
                if (root.DescendantsAndSelf().Any(element => element.Name == GubbNamespace + "RadioButton"))
                    Fail(root, "XAML fragments cannot contain RadioButton elements because their groups are form-wide.");
                if (root.Name != GubbNamespace + "Panel") Fail(root, "An XAML fragment requires one anonymous Panel root.");
                if (root.Attribute(XamlNamespace + "Name") is not null || root.Attribute("Instance") is not null || root.Attribute("Tag") is not null)
                    Fail(root, "An XAML fragment root Panel cannot declare x:Name, Instance or Tag.");
                ValidatePropertyElementAttributes(root, allowedXName: false, allowed: ["Class", "Style", "Model"]);
                if (root.Attribute("Model") is { } model) ValidateModelType(model);
                ValidateVisualElement(root, parentTag: "div");
            });
            xamlFragments.Add(input.Identity, (input, document));
            return (input, document);
        }

        private T WithSource<T>(string text, string path, Func<T> action)
        {
            string previousSource = source, previousFile = file;
            int[] previousLineStarts = lineStarts;
            source = text;
            file = path;
            lineStarts = BuildLineStarts(text);
            try { return action(); }
            finally { source = previousSource; file = previousFile; lineStarts = previousLineStarts; }
        }

        private void WithSource(string text, string path, Action action) => WithSource(text, path, () => { action(); return true; });

        private static bool IsRelativeXamlPath(string value) => value.Length > 0 && value[0] != '/' && !value.Contains('\\') &&
            !value.Contains(':') && !value.Contains('?') && !value.Contains('#') && value.Split('/').All(segment => segment.Length > 0) &&
            value.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase);

        private static bool IsJsonModelControl(string type) =>
            type is "PropertyGrid" or "DataGrid" or "RichTextView" or "StatusBar" or "BarChart" or "ListView";

        private void ValidateSimpleModelControl(XElement element)
        {
            string type = element.Name.LocalName;
            string[] allowed = type == "ListBox"
                ? ["SelectedIndex", "IsEnabled", "IsTabStop", "Class", "Style"]
                : ["SelectedKey", "IsEnabled", "IsTabStop", "Class", "Style"];
            ValidatePropertyElementAttributes(element, allowedXName: true, allowed, allowStyleAliases: true);
            RequireNamedElement(element, type);
            if (type == "ListBox")
            {
                foreach (XNode child in element.Nodes())
                {
                    if (child is XText whitespace && IsFormattingWhitespace(whitespace.Value)) continue;
                    if (child is not XElement item)
                    {
                        Fail(child, "ListBox accepts only direct Item elements and formatting whitespace.");
                        continue;
                    }
                    if (item.Name != GubbNamespace + "Item") Fail(item, "ListBox accepts only direct Item elements and formatting whitespace.");
                    ValidatePropertyElementAttributes(item, allowedXName: false);
                    if (item.Nodes().Any(node => node is not XText)) Fail(item, "ListBox Item accepts text only.");
                    string text = string.Concat(item.Nodes().OfType<XText>().Select(node => node.Value));
                    if (!ListBoxCompiledModel.IsValidText(text)) Fail(item, "ListBox item text is invalid single-line text.");
                }
            }
            else
            {
                if (element.Attribute("SelectedKey") is { } selectedKey && string.IsNullOrWhiteSpace(selectedKey.Value))
                    Fail(selectedKey, "SelectedKey must be non-blank when supplied.");
                foreach (XNode child in element.Nodes())
                {
                    if (child is XText whitespace && IsFormattingWhitespace(whitespace.Value)) continue;
                    if (child is not XElement node)
                    {
                        Fail(child, "TreeView accepts only direct Node elements and formatting whitespace.");
                        continue;
                    }
                    if (node.Name != GubbNamespace + "Node") Fail(node, "TreeView accepts only direct Node elements and formatting whitespace.");
                    ValidateTreeNode(node);
                }
            }
        }

        private void ValidateTreeNode(XElement node)
        {
            ValidatePropertyElementAttributes(node, allowedXName: false, allowed: ["Key", "Text", "IsExpanded"]);
            if (node.Attribute("Key") is null || node.Attribute("Text") is null)
                Fail(node, "TreeView Node requires Key and Text attributes.");
            if (node.Attribute("IsExpanded") is { } expanded && expanded.Value is not ("true" or "false"))
                Fail(expanded, "TreeView Node IsExpanded must be true or false.");
            foreach (XNode child in node.Nodes())
            {
                if (child is XText whitespace && IsFormattingWhitespace(whitespace.Value)) continue;
                if (child is not XElement nested)
                {
                    Fail(child, "TreeView Node accepts nested Node elements and formatting whitespace.");
                    continue;
                }
                if (nested.Name != GubbNamespace + "Node") Fail(nested, "TreeView Node accepts nested Node elements and formatting whitespace.");
                ValidateTreeNode(nested);
            }
        }

        private void ValidateModelControl(XElement element)
        {
            string type = element.Name.LocalName;
            bool supportsState = type == "ListView";
            string[] allowed = type == "DataGrid"
                ? ["Class", "Style", "BindColumns", "RowKey"]
                : supportsState ? ["Class", "Style", "IsEnabled", "IsTabStop"] : ["Class", "Style"];
            ValidatePropertyElementAttributes(element, allowedXName: true, allowed, allowStyleAliases: true);
            RequireNamedElement(element, type);

            if (type == "DataGrid")
            {
                XAttribute? columns = element.Attribute("BindColumns");
                if (FindBinding(element, "Items") is { } items)
                {
                    if (columns is null)
                        Fail(items, "A bound DataGrid requires BindColumns.");
                    if (!HtmlBindingPlan.IsIdentifier(columns.Value))
                        Fail(columns, "BindColumns must name one C# property.");
                    if (element.Attribute("RowKey") is { } rowKey && !HtmlBindingPlan.IsIdentifier(rowKey.Value))
                        Fail(rowKey, "RowKey must name one C# property.");

                    ValidateBoundDataGridColumns(element);
                    return;
                }
                if (columns is not null)
                    Fail(columns, "BindColumns requires BindItems.");
            }

            XElement[] models = element.Elements(GubbNamespace + "Model").ToArray();
            if (models.Length != 1) Fail(element, $"{type} requires exactly one Model child.");
            foreach (XNode child in element.Nodes())
            {
                if (child is XText text && IsFormattingWhitespace(text.Value)) continue;
                if (child is not XElement model || model != models[0])
                    Fail(child, $"{type} accepts only a Model child and formatting whitespace.");
            }
            ValidatePropertyElementAttributes(models[0], allowedXName: false);
            if (models[0].Nodes().Any(node => node is not XText)) Fail(models[0], "Model accepts text or CDATA only.");
        }

        private void ValidateBoundDataGridColumns(XElement element)
        {
            if (element.Element(GubbNamespace + "Model") is { } model)
                Fail(model, "A bound DataGrid uses Column children and cannot have a Model child.");

            var columns = new List<DataGridColumn>();
            var bindings = new List<XAttribute?>();
            double totalWidth = 0;
            foreach (XNode child in element.Nodes())
            {
                if (child is XText whitespace && IsFormattingWhitespace(whitespace.Value)) continue;
                if (child is not XElement column || column.Name != GubbNamespace + "Column")
                    throw Error(Offset(child), "A bound DataGrid accepts only direct Column children and formatting whitespace.");

                ValidatePropertyElementAttributes(column, allowedXName: false, allowed: ["Header", "Width", "Binding", "Editor"]);

                XAttribute? header = column.Attribute("Header");
                XAttribute? widthAttribute = column.Attribute("Width");
                if (header is null) Fail(column, "A bound DataGrid Column requires Header.");
                if (widthAttribute is null) Fail(column, "A bound DataGrid Column requires Width.");
                if (!double.TryParse(widthAttribute.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double width) ||
                    !double.IsFinite(width) || width <= 0)
                    Fail(widthAttribute, "A bound DataGrid Column Width must be a finite positive number.");

                XAttribute? binding = column.Attribute("Binding");
                if (binding is not null && !HtmlBindingPlan.IsIdentifier(binding.Value))
                    Fail(binding, "A bound DataGrid Column Binding must name one C# property.");

                DataGridColumn definition = ReadBoundDataGridColumnEditor(column, header.Value, width);
                try { DataGridCompiledModel.ValidateColumn(definition, ref totalWidth); }
                catch (InvalidDataException error) { Fail(column, error.Message); }
                columns.Add(definition);
                bindings.Add(binding);
            }

            if (columns.Count == 0) Fail(element, "A bound DataGrid requires at least one Column child.");
            boundDataGridModels.Add(element, (new DataGridCompiledModel(columns.ToArray(), []), bindings.ToArray()));
        }

        private DataGridColumn ReadBoundDataGridColumnEditor(XElement column, string header, double width)
        {
            string editor = column.Attribute("Editor")?.Value ?? "text";
            if (editor is "text" or "checkbox")
            {
                if (column.Elements().Any()) Fail(column.Elements().First(), $"A {editor} DataGrid Column cannot contain children.");
                if (column.Nodes().OfType<XText>().Any(text => !IsFormattingWhitespace(text.Value)))
                    Fail(column, $"A {editor} DataGrid Column cannot contain text.");
                return editor == "text" ? new DataGridColumn(header, width) : DataGridColumn.CheckBox(header, width);
            }

            if (editor != "fixed-choice")
                Fail(column.Attribute("Editor")!, "A DataGrid Column Editor must be text, checkbox or fixed-choice.");

            var choices = new List<string>();
            foreach (XNode child in column.Nodes())
            {
                if (child is XText whitespace && IsFormattingWhitespace(whitespace.Value)) continue;
                if (child is not XElement choice || choice.Name != GubbNamespace + "Choice")
                    throw Error(Offset(child), "A fixed-choice DataGrid Column accepts direct Choice children and formatting whitespace only.");
                ValidatePropertyElementAttributes(choice, allowedXName: false);
                if (choice.Elements().Any()) Fail(choice.Elements().First(), "A DataGrid Choice accepts text only.");
                choices.Add(string.Concat(choice.Nodes().OfType<XText>().Select(text => text.Value)));
            }

            try
            {
                return DataGridColumn.FixedChoice(header, width, choices);
            }
            catch (ArgumentException error)
            {
                throw Error(Offset(column), error.Message);
            }
        }

        private string ParseModel(XElement element)
        {
            if (boundDataGridModels.TryGetValue(element, out var grid))
                return grid.Model.ToCanonicalJson();
            XElement model = element.Elements(GubbNamespace + "Model").Single();
            string json = string.Concat(model.Nodes().OfType<XText>().Select(text => text.Value));
            try
            {
                return element.Name.LocalName switch
                {
                    "PropertyGrid" => PropertyGridCompiledModel.Parse(json).ToCanonicalJson(),
                    "DataGrid" => DataGridCompiledModel.Parse(json).ToCanonicalJson(),
                    "RichTextView" => RichTextViewCompiledModel.Parse(json).ToCanonicalJson(),
                    "StatusBar" => StatusBarCompiledModel.Parse(json).ToCanonicalJson(),
                    "BarChart" => BarChartCompiledModel.Parse(json).ToCanonicalJson(),
                    "ListView" => ListViewCompiledModel.Parse(json).ToCanonicalJson(),
                    _ => throw new InvalidOperationException("Unrecognised model-backed XAML control.")
                };
            }
            catch (InvalidDataException error)
            {
                Fail(model, error.Message);
                throw;
            }
        }

        private string ParseSimpleModel(XElement element)
        {
            string type = element.Name.LocalName;
            try
            {
                if (type == "ListBox")
                {
                    string[] items = element.Elements(GubbNamespace + "Item")
                        .Select(item => string.Concat(item.Nodes().OfType<XText>().Select(text => text.Value))).ToArray();
                    int? selected = null;
                    if (element.Attribute("SelectedIndex") is { } selectedIndex)
                    {
                        if (!int.TryParse(selectedIndex.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int index) ||
                            index < 0 || index >= items.Length)
                            Fail(selectedIndex, "SelectedIndex must identify an existing Item using a non-negative decimal Int32 value.");
                        selected = index;
                    }

                    string json = FormControlModels.WriteListBoxModel(items, selected);
                    _ = ListBoxCompiledModel.Parse(json);
                    return json;
                }

                object[] nodes = BuildNodes(element.Elements(GubbNamespace + "Node"));
                string model = JsonSerializer.Serialize(new { nodes, selected = element.Attribute("SelectedKey")?.Value });
                _ = TreeViewCompiledModel.Parse(model);
                return model;
            }
            catch (InvalidDataException error)
            {
                Fail(element, error.Message);
                throw;
            }

            object[] BuildNodes(IEnumerable<XElement> sourceNodes) => sourceNodes.Select(node => (object)new
            {
                key = node.Attribute("Key")!.Value,
                text = node.Attribute("Text")!.Value,
                expanded = node.Attribute("IsExpanded")?.Value == "true",
                children = BuildNodes(node.Elements(GubbNamespace + "Node"))
            }).ToArray();
        }

        private int MakeNode(XElement element, int depth, Scope parentScope, bool isRoot = false,
            string? placementId = null)
        {
            if (!isRoot && element.Name == GubbNamespace + "Include")
                return MakeIncludedPanel(element, depth, parentScope);
            if (depth >= HtmlUiCompiler.MaximumNestingDepth) Fail(element, "Nesting exceeds 32 elements.");
            if (nodes.Count >= HtmlUiCompiler.MaximumNodes) Fail(element, "The document exceeds 512 elements.");
            string type = element.Name.LocalName;
            (string kind, string defaultTag) = VisualKinds.TryGetValue(type, out var visualKind)
                ? visualKind : throw new InvalidOperationException("Unvalidated XAML element.");
            FormWrapper? wrapper = element.Annotation<FormWrapper>();
            if (wrapper is not null)
                kind = wrapper.VisualKind;
            bool compiledComponentSource = type == "Component" && componentAssets.ContainsKey(element);
            if (compiledComponentSource) kind = "element";
            bool explicitInstance = type == "Panel" && element.Attribute("Instance")?.Value == "true";
            if (explicitInstance && parentScope != formScope && parentScope.Bindings is not null)
                Fail(element.Attribute("Instance")!, "A model fragment cannot contain a nested instance.");
            bool isInstanceBoundary = placementId is not null || explicitInstance;
            Scope scope = explicitInstance ? new Scope() : parentScope;
            if (placementId is not null) scope.Names.Add(placementId, kind);
            if (kind == "filebrowser")
            {
                if (hasFileBrowser) Fail(element, "A form can contain only one FileBrowser.");
                hasFileBrowser = true;
            }
            string tag = type == "Panel" ? element.Attribute("Tag")?.Value ?? defaultTag : defaultTag;
            string? id = placementId;
            var classes = new List<string>();
            var aliases = new List<XAttribute>();
            XAttribute? styleAttribute = null;
            var events = new List<CompiledEventBinding>();
            List<int>? eventOffsets = locations is null ? null : [];
            var inline = new List<CompiledStyleValue>();
            List<int>? inlineOffsets = null;
            string text = "";
            var properties = new List<CompiledPropertyValue>();
            bool hasText = false;
            bool hasWrapping = false;
            bool checkBoxThreeState = false, checkBoxIndeterminate = false, checkBoxSwitch = false;
            XAttribute? checkBoxIsChecked = null, checkedRadio = null;
            var bindings = new List<VisualBinding>();
            XAttribute? valueType = kind == "textbox" ? element.Attribute("ValueType") : null;
            if (valueType is not null)
            {
                if (valueType.Value != "Int32")
                    Fail(valueType, "TextBox ValueType must be Int32.");
                if (FindBinding(element, "Value") is null)
                    Fail(valueType, "An integer TextBox requires BindValue.");
            }
            bool? numericEnabled = null, numericTabStop = null;
            DateOnly? selectedDate = null, displayMonth = null;
            foreach (XAttribute attribute in element.Attributes())
            {
                if (IsNamespaceDeclaration(attribute)) continue;
                if (attribute.Name == XamlNamespace + "Name")
                {
                    if (string.IsNullOrWhiteSpace(attribute.Value)) Fail(attribute, "x:Name must be non-blank.");
                    if (!scope.Names.TryAdd(attribute.Value, kind)) Fail(attribute, $"Duplicate x:Name '{attribute.Value}' within this instance.");
                    id = attribute.Value;
                }
                else if (attribute.Name == "Model" && (isRoot || placementId is not null)) continue;
                else if (ReadBinding(attribute) is { } binding)
                {
                    if (bindings.Any(previous => previous.Member == binding.Member && previous.ClassToken == binding.ClassToken))
                        Fail(attribute, $"Binding target '{binding.Member}' is declared more than once.");
                    bindings.Add(binding);
                }
                else if (valueType is not null && attribute.Name.NamespaceName.Length == 0 &&
                    attribute.Name.LocalName is "ValueType" or "Minimum" or "Maximum")
                    continue;
                else if (valueType is not null && attribute.Name.NamespaceName.Length == 0 &&
                    attribute.Name.LocalName is "Text" or "Value" or "MaxLength" or "IsPassword")
                    Fail(attribute, $"{attribute.Name} is not supported on an integer TextBox.");
                else if (attribute.Name == "Class")
                {
                    classes = attribute.Value.Split([' ', '\t', '\r', '\n', '\f'], StringSplitOptions.RemoveEmptyEntries)
                        .Distinct(StringComparer.Ordinal).ToList();
                }
                else if (type == "Panel" && (attribute.Name == "Tag" || attribute.Name == "Instance")) continue;
                else if (attribute.Name == "ColumnSpan" && tag is "td" or "th")
                    AddTableSpan("table-column-span", attribute, 1000);
                else if (attribute.Name == "RowSpan" && tag is "td" or "th")
                    AddTableSpan("table-row-span", attribute, 65534);
                else if (attribute.Name == "Span" && tag is "col" or "colgroup")
                {
                    if (tag == "colgroup" && element.HasElements)
                        Fail(attribute, "A colgroup with child columns cannot declare Span.");
                    AddTableSpan("table-column-span", attribute, 1000);
                }
                else if (attribute.Name == "Key" && kind == "component")
                    AddString("component-key", GetDeclaredComponent(element, attribute)?.Key ?? attribute.Value, attribute);
                else if (attribute.Name == "Source" && compiledComponentSource && componentAssets.TryGetValue(element, out var componentAsset))
                    AddString("component-resource", componentAsset.ResourceName, attribute);
                else if (type == "MenuBar" && attribute.Name.NamespaceName.Length == 0 && attribute.Name.LocalName is "Label" or "LabelledBy")
                {
                }
                else if (attribute.Name == "ItemTemplate" && type == "Panel")
                {
                    // Resolve after reading BindItems. Attribute order does not matter.
                }
                else if (attribute.Name == "ViewportHeight" && kind == "scrollpanel")
                    AddFiniteNumber(attribute, "viewport-height", positive: true);
                else if (attribute.Name == "ViewportId" && kind == "scrollbar")
                {
                        AddString("viewport-id", attribute.Value, attribute);
                    var (line, column) = Position(Offset(attribute));
                    references.Add((scope.Names, attribute.Value, false, file, line, column));
                }
                else if (attribute.Name == "Orientation" && kind == "scrollbar")
                    AddString("orientation", attribute.Value, attribute, ["vertical", "horizontal"]);
                else if (attribute.Name == "SelectedIndex" && kind == "listbox") { }
                else if (attribute.Name == "SelectedKey" && kind == "treeview") { }
                else if (attribute.Name == "Source" && kind == "image")
                {
                    (string key, string payload) = ParseImageSource(attribute, "Image", allowSvg: false);
                    AddProperty(key, CompiledValue.From(payload), attribute);
                }
                else if (attribute.Name == "Style")
                    styleAttribute = attribute;
                else if (attribute.Name == "Text" && kind is "label" or "button" or "splitbutton" or "linklabel" or "togglebutton")
                {
                    text = attribute.Value;
                    hasText = true;
                }
                else if (attribute.Name == "Caption" && kind is "groupbox" or "expander")
                {
                    if (!GroupBox.IsValidCompiledCaption(attribute.Value))
                        Fail(attribute, $"{type} Caption must be valid single-line text.");
                    AddString("caption", attribute.Value, attribute);
                }
                else if (attribute.Name == "IsExpanded" && kind == "expander")
                    AddBoolean("is-expanded", attribute);
                else if (attribute.Name == "Orientation" && kind == "splitcontainer")
                {
                    string value = attribute.Value switch
                    {
                        "horizontal" => "left-right",
                        "vertical" => "top-bottom",
                        _ => ""
                    };
                    if (value.Length == 0) Fail(attribute, "SplitContainer Orientation must be horizontal or vertical.");
                    AddString("orientation", value, attribute);
                }
                else if (kind == "splitcontainer" && (attribute.Name == "PreferredFirstSize" || attribute.Name == "FirstPaneMinimum" ||
                    attribute.Name == "SecondPaneMinimum" || attribute.Name == "DividerThickness"))
                    AddFiniteNumber(attribute, attribute.Name.LocalName switch
                    {
                        "PreferredFirstSize" => "preferred-first-size",
                        "FirstPaneMinimum" => "first-pane-minimum",
                        "SecondPaneMinimum" => "second-pane-minimum",
                        _ => "divider-thickness"
                    }, positive: attribute.Name == "DividerThickness");
                else if (attribute.Name == "SelectedIndex" && kind == "tabview")
                {
                    if (attribute.Value.Length == 0 || attribute.Value.Any(character => character is < '0' or > '9'))
                        Fail(attribute, "SelectedIndex must be a non-negative decimal Int32 value.");
                    if (!int.TryParse(attribute.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int selectedIndex))
                        Fail(attribute, "SelectedIndex must be a non-negative decimal Int32 value.");
                    AddProperty("selected-index", CompiledValue.From((double)selectedIndex), attribute);
                }
                else if (attribute.Name == "ShowCloseButtons" && kind == "tabview")
                    AddBoolean("show-close-buttons", attribute);
                else if (attribute.Name == "AllowReordering" && kind == "tabview")
                    AddBoolean("allow-reordering", attribute);
                else if (attribute.Name == "Text" && kind is "textbox" or "textarea")
                {
                    if (hasText) Fail(attribute, $"{type} accepts only one text source.");
                    text = attribute.Value;
                    hasText = true;
                    AddString("text", text, attribute);
                }
                else if (attribute.Name == "Value" && kind == "textbox")
                {
                    if (hasText) Fail(attribute, "TextBox accepts only one text source.");
                    text = attribute.Value;
                    hasText = true;
                    AddString("text", text, attribute);
                }
                else if (attribute.Name == "Click" && kind is "button" or "splitbutton" or "linklabel")
                    AddEvent(attribute, "Click");
                else if (attribute.Name == "TextChanged" && kind is "textbox" or "textarea")
                    AddEvent(attribute, "TextChanged");
                else if (attribute.Name == "SelectionChanged" && kind is "select" or "rangeslider")
                    AddEvent(attribute, "SelectionChanged");
                else if (attribute.Name == "ValueChanged" && kind is "numericupdown" or "combobox")
                    AddEvent(attribute, "ValueChanged");
                else if (attribute.Name == "For" && kind == "label")
                {
                        AddString("label-for", attribute.Value, attribute);
                    var (line, column) = Position(Offset(attribute));
                    references.Add((scope.Names, attribute.Value, true, file, line, column));
                }
                else if (attribute.Name == "Group" && kind == "radiobutton")
                    AddString("group-key", attribute.Value, attribute);
                else if (attribute.Name == "IsChecked" && kind is "checkbox" or "radiobutton" or "togglebutton")
                {
                    bool isChecked = ReadBoolean(attribute);
                    if (kind == "checkbox") checkBoxIsChecked = attribute;
                    if (kind == "radiobutton" && isChecked) checkedRadio = attribute;
                    AddProperty("is-checked", CompiledValue.From(isChecked), attribute);
                }
                else if (attribute.Name == "IsEnabled" && kind is "label" or "button" or "splitbutton" or "togglebutton" or "checkbox" or "radiobutton" or "textbox" or "textarea" or "progress" or "slider" or "rangeslider" or "rating" or "numericupdown" or "select" or "treeview" or "listbox" or "listview")
                {
                    bool value = ReadBoolean(attribute);
                    if (kind == "numericupdown") numericEnabled = value;
                    else AddProperty("is-enabled", CompiledValue.From(value), attribute);
                }
                else if (attribute.Name == "IsTabStop" && kind is "button" or "splitbutton" or "togglebutton" or "checkbox" or "radiobutton" or "textbox" or "textarea" or "slider" or "rangeslider" or "rating" or "select" or "numericupdown" or "treeview" or "listbox" or "listview")
                {
                    bool value = ReadBoolean(attribute);
                    if (kind == "numericupdown") numericTabStop = value;
                    else AddProperty("is-tab-stop", CompiledValue.From(value), attribute);
                }
                else if (attribute.Name == "IsReadOnly" && kind is "textbox" or "textarea")
                    AddBoolean("is-read-only", attribute);
                else if (attribute.Name == "IsPassword" && kind == "textbox")
                    AddBoolean("is-password", attribute);
                else if (attribute.Name == "Autofocus" && kind is "textbox" or "textarea" or "button" or "checkbox" or "radiobutton" or "slider" or "rangeslider" or "select" or "splitbutton" or "rating")
                {
                    if (attribute.Value is not ("" or "autofocus")) Fail(attribute, "Autofocus must be empty or exactly \"autofocus\".");
                    if (++autofocusCount > 1) Fail(attribute, "A form can have only one autofocus control.");
                    AddString("autofocus", "autofocus", attribute);
                }
                else if (attribute.Name == "Placeholder" && kind is "textbox" or "textarea")
                {
                    if (kind == "textbox" && !IsValidTextBoxText(attribute.Value))
                        Fail(attribute, "TextBox Placeholder must be well-formed single-line text without control characters or Unicode line separators.");
                    AddString("placeholder", attribute.Value, attribute);
                }
                else if (attribute.Name == "MaxLength" && kind is "textbox" or "textarea")
                    AddInteger("max-length", attribute, minimum: 0);
                else if (attribute.Name == "Size" && kind == "textbox")
                    AddInteger("size-in-characters", attribute, minimum: 1);
                else if (kind == "textarea" && (attribute.Name == "WordWrap" || attribute.Name == "Wrap"))
                {
                    if (hasWrapping) Fail(attribute, "TextEditor cannot set both WordWrap and Wrap.");
                    hasWrapping = true;
                    if (attribute.Name == "WordWrap")
                        AddBoolean("word-wrap", attribute);
                    else if (attribute.Value == "soft")
                        AddProperty("word-wrap", CompiledValue.From(true), attribute);
                    else if (attribute.Value != "off")
                        Fail(attribute, "TextEditor Wrap must be exactly \"soft\" or \"off\".");
                }
                else if (attribute.Name == "Highlight" && kind == "textarea")
                    AddString("highlight-language", attribute.Value, attribute, ["csharp", "html", "css"]);
                else if (attribute.Name == "HighlightPalette" && kind == "textarea")
                    AddString("highlight-palette", attribute.Value, attribute, ["theme", "light", "dark"]);
                else if (attribute.Name == "ThreeState" && kind == "checkbox")
                    checkBoxThreeState = ReadBoolean(attribute);
                else if (attribute.Name == "Indeterminate" && kind == "checkbox")
                    checkBoxIndeterminate = ReadBoolean(attribute);
                else if (attribute.Name == "Appearance" && kind == "checkbox")
                {
                    if (attribute.Value != "switch") Fail(attribute, "CheckBox Appearance must be exactly \"switch\".");
                    checkBoxSwitch = true;
                }
                else if (attribute.Name == "Minimum" && kind is "slider" or "rangeslider" or "numericupdown")
                    AddControlNumber(attribute, "minimum", kind == "numericupdown");
                else if (attribute.Name == "Maximum" && kind is "slider" or "rangeslider" or "rating" or "numericupdown")
                    AddControlNumber(attribute, "maximum", kind == "numericupdown");
                else if (attribute.Name == "LowerValue" && kind == "rangeslider")
                    AddControlNumber(attribute, "lower-value", false);
                else if (attribute.Name == "UpperValue" && kind == "rangeslider")
                    AddControlNumber(attribute, "upper-value", false);
                else if (attribute.Name == "Increment" && kind == "numericupdown")
                    AddControlNumber(attribute, "increment", true);
                else if (attribute.Name == "Value" && kind is "progress" or "slider" or "rating" or "numericupdown")
                {
                    AddControlNumber(attribute, "value", kind == "numericupdown");
                }
                else if (attribute.Name == "Maximum" && kind == "progress")
                {
                    if (attribute.Value != "100") Fail(attribute, "ProgressBar Maximum must be 100.");
                }
                else if (attribute.Name == "Text" && kind is "combobox" or "colourfield")
                {
                    if (!IsValidTextBoxText(attribute.Value)) Fail(attribute, $"{type} Text must be well-formed single-line text without control characters or Unicode line separators.");
                    AddString("text", attribute.Value, attribute);
                }
                else if (attribute.Name == "SuggestionsEnabled" && kind == "combobox")
                    AddBoolean("suggestions", attribute);
                else if (attribute.Name == "SelectedIndex" && kind == "domainupdown")
                    AddInteger("selected-index", attribute, minimum: -1);
                else if (attribute.Name == "SelectedDate" && kind == "calendar")
                    selectedDate = ReadDate(attribute);
                else if (attribute.Name == "SelectedDate" && kind == "datepicker")
                {
                    DateOnly date = ReadDate(attribute);
                    AddProperty("selected-date", CompiledValue.From(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), attribute);
                }
                else if (attribute.Name == "PickerMode" && kind is "datepicker" or "timepicker")
                    AddString("picker-mode", attribute.Value, attribute, ["masked"]);
                else if (attribute.Name == "SelectedTime" && kind == "timepicker")
                    AddCanonicalTime(attribute);
                else if (attribute.Name == "SelectedColour" && kind == "colourpicker")
                    AddColour(attribute);
                else if (kind == "select" &&
                    (attribute.Name == "OptionText" || attribute.Name == "OptionValue" || attribute.Name == "OptionSelector")) { }
                else if (attribute.Name == "ModelDisplayMonth" && kind == "calendar")
                {
                    displayMonth = ReadDate(attribute);
                    if (displayMonth.Value.Day != 1) Fail(attribute, "ModelDisplayMonth must name the first day of a month.");
                }
                else if (StyleAliases.ContainsKey(attribute.Name.LocalName) && attribute.Name.NamespaceName.Length == 0)
                    aliases.Add(attribute);
                else if (attribute.Name == "Css" && isRoot) { }
                else if (kind == "datagrid" && (attribute.Name == "BindColumns" || attribute.Name == "RowKey")) { }
                else if (attribute.Name == "BindColumns" || attribute.Name == "RowKey")
                    Fail(attribute, $"{attribute.Name.LocalName} is supported only on DataGrid.");
                else Fail(attribute, $"Attribute '{attribute.Name}' is not supported on {type}.");
            }
            var aliasDeclarations = new List<CompiledStyleValue>();
            List<int>? aliasDeclarationOffsets = null;
            foreach (string alias in StyleAliases.Keys)
                foreach (XAttribute attribute in aliases.Where(attribute => attribute.Name.LocalName == alias))
                {
                    string value = CssValue(alias, attribute.Value, attribute);
                    aliasDeclarations.AddRange(ParseAlias(StyleAliases[alias], value, attribute, out List<int>? offsets));
                    if (offsets is not null) (aliasDeclarationOffsets ??= []).AddRange(offsets);
                }
            List<CompiledStyleValue> styleDeclarations = [];
            List<int>? styleDeclarationOffsets = null;
            if (styleAttribute is not null)
            {
                styleDeclarations = css.ParseInlineDeclarations(styleAttribute.Value, Offset(styleAttribute), styleAttribute.Value.Length,
                    AttributeValueSourceOffsets(styleAttribute), source, file, null, null, out styleDeclarationOffsets);
            }
            var styleKeys = styleDeclarations.Select(declaration => declaration.Key).ToHashSet(StringComparer.Ordinal);
            for (int i = 0; i < aliasDeclarations.Count; i++)
            {
                if (styleKeys.Contains(aliasDeclarations[i].Key)) continue;
                inline.Add(aliasDeclarations[i]);
                if (aliasDeclarationOffsets is not null) (inlineOffsets ??= []).Add(aliasDeclarationOffsets[i]);
            }
            inline.AddRange(styleDeclarations);
            if (styleDeclarationOffsets is not null) (inlineOffsets ??= []).AddRange(styleDeclarationOffsets);
            if (kind == "image")
            {
                int sources = bindings.Count(binding => binding.Member is "Source" or "SourcePath");
                if (element.Attribute("Source") is not null)
                    sources++;
                if (sources != 1)
                    Fail(element, "An Image requires exactly one of Source, BindSource or BindSourcePath.");
            }
            if (kind is "label" or "button") AddIconProperty(element, kind, text, properties);
            if (kind == "radiobutton")
            {
                string? groupKey = properties.FirstOrDefault(property => property.Key == "group-key")?.Value.Value as string;
                if (string.IsNullOrWhiteSpace(groupKey))
                    Fail(element, "RadioButton requires a non-blank Group.");
                if (checkedRadio is not null)
                {
                    if (!checkedRadioGroups.Add(groupKey!))
                        Fail(checkedRadio, $"RadioButton group '{groupKey}' already has an initially checked member.");
                }
            }
            if (kind is not ("element" or "label" or "button") && string.IsNullOrWhiteSpace(id))
                Fail(element, $"{type} requires x:Name.");
            if (kind == "checkbox" && (checkBoxThreeState || checkBoxIndeterminate || checkBoxSwitch))
            {
                if (checkBoxIndeterminate && !checkBoxThreeState)
                    Fail(element, "Indeterminate requires ThreeState=true.");
                string checkMode = checkBoxSwitch
                    ? checkBoxIndeterminate ? "switch-three-state-indeterminate" : checkBoxThreeState ? "switch-three-state" : "switch"
                    : checkBoxIndeterminate ? "three-state-indeterminate" : "three-state";
                properties.Add(new("check-mode", CompiledValue.From(checkMode)));
            }
            if (kind == "checkbox" && checkBoxIndeterminate && checkBoxIsChecked is not null)
                Fail(checkBoxIsChecked, "An indeterminate CheckBox cannot also set IsChecked.");
            if (kind == "numericupdown")
            {
                decimal value = DecimalValue("value", 0m);
                decimal minimum = DecimalValue("minimum", 0m);
                decimal maximum = DecimalValue("maximum", 100m);
                decimal increment = DecimalValue("increment", 1m);
                if (minimum > maximum || value < minimum || value > maximum || increment <= 0)
                {
                    XAttribute? invalidValue = minimum > maximum
                        ? element.Attribute("Maximum") ?? element.Attribute("Minimum")
                        : value < minimum || value > maximum
                            ? element.Attribute("Value")
                            : element.Attribute("Increment");
                    Fail((XObject?)invalidValue ?? element, "NumericUpDown bounds must be ordered, value must be in range, and increment must be positive.");
                }
                if (!properties.Any(property => property.Key == "value")) properties.Add(new("value", CompiledValue.FromDecimal(value)));
                if (!properties.Any(property => property.Key == "minimum")) properties.Add(new("minimum", CompiledValue.FromDecimal(minimum)));
                if (!properties.Any(property => property.Key == "maximum")) properties.Add(new("maximum", CompiledValue.FromDecimal(maximum)));
                if (!properties.Any(property => property.Key == "increment")) properties.Add(new("increment", CompiledValue.FromDecimal(increment)));
                if (numericEnabled is bool enabled) properties.Add(new("is-enabled", CompiledValue.From(enabled)));
                if (numericTabStop is bool tabStop) properties.Add(new("is-tab-stop", CompiledValue.From(tabStop)));
            }
            if (kind is "slider" or "rangeslider") ValidateRangeProperties(element, kind, properties);
            if (kind == "rating")
            {
                int maximum = (int)(double)(properties.FirstOrDefault(property => property.Key == "maximum")?.Value.Value ?? 5d);
                if (maximum <= 0)
                    Fail((XObject?)element.Attribute("Maximum") ?? element, "Rating Maximum must be a positive integral Int32 value.");
            }
            if (kind == "select")
            {
                XAttribute? itemsBinding = bindings.FirstOrDefault(binding => binding.Member == "Items")?.Source;
                XAttribute? selectedItemBinding = bindings.FirstOrDefault(binding => binding.Member == "SelectedItem")?.Source;
                XAttribute? selectedValueBinding = bindings.FirstOrDefault(binding => binding.Member == "SelectedValue")?.Source;
                if (selectedItemBinding is not null && selectedValueBinding is not null)
                    Fail(selectedValueBinding, "A DropDownList can bind either selected item or selected value, not both.");
                XAttribute? selectionBinding = selectedItemBinding ?? selectedValueBinding;
                if (selectionBinding is not null && itemsBinding is null)
                    Fail(selectionBinding, "A DropDownList selection binding requires BindItems on the same control.");
                foreach (string optionName in new[] { "OptionText", "OptionValue", "OptionSelector" })
                    if (itemsBinding is null && element.Attribute(optionName) is { } optionAttribute)
                        Fail(optionAttribute, $"{optionName} requires BindItems.");
            }
            if (kind == "datagrid")
            {
                XAttribute? itemsBinding = bindings.FirstOrDefault(binding => binding.Member == "Items")?.Source;
                XAttribute? selectedItemBinding = bindings.FirstOrDefault(binding => binding.Member == "SelectedItem")?.Source;
                XAttribute? selectedKeyBinding = bindings.FirstOrDefault(binding => binding.Member == "SelectedRowKey")?.Source;
                if (selectedItemBinding is not null && selectedKeyBinding is not null)
                    Fail(selectedKeyBinding, "A DataGrid can bind either selected item or selected row key, not both.");
                XAttribute? selectionBinding = selectedItemBinding ?? selectedKeyBinding;
                if (selectionBinding is not null && itemsBinding is null)
                    Fail(selectionBinding, "A DataGrid selection binding requires BindItems on the same control.");
                if (selectedKeyBinding is not null && element.Attribute("RowKey") is null)
                    Fail(selectedKeyBinding, "BindSelectedRowKey requires RowKey.");
            }
            AddItemModel(element, kind, properties);
            if (kind == "progress" && !classes.Contains("gubb-progress", StringComparer.Ordinal)) classes.Add("gubb-progress");
            if (kind == "slider" && !classes.Contains("gubb-slider", StringComparer.Ordinal)) classes.Add("gubb-slider");
            if (kind == "rating" && !classes.Contains("gubb-rating", StringComparer.Ordinal)) classes.Add("gubb-rating");
            if (kind == "rangeslider")
            {
                if (!classes.Contains("gubb-slider", StringComparer.Ordinal)) classes.Add("gubb-slider");
                if (!classes.Contains("gubb-range-slider", StringComparer.Ordinal)) classes.Add("gubb-range-slider");
            }
            if (kind == "splitbutton" && !classes.Contains("gubb-split-button", StringComparer.Ordinal)) classes.Add("gubb-split-button");
            if (kind == "calendar")
            {
                if (displayMonth is null && selectedDate is { } selection)
                    displayMonth = new DateOnly(selection.Year, selection.Month, 1);
                if (displayMonth is null) Fail(element, "Calendar requires SelectedDate or ModelDisplayMonth.");
                var calendar = new CalendarCompiledModel(displayMonth!.Value, selectedDate);
                properties.Add(new("model", CompiledValue.From(calendar.ToCanonicalJson())));
            }
            if (kind == "datepicker" && !properties.Any(property => property.Key == "selected-date"))
                Fail(element, "DatePicker requires SelectedDate.");
            if (kind == "timepicker" && !properties.Any(property => property.Key == "selected-time"))
                Fail(element, "TimePicker requires SelectedTime.");
            if (kind == "colourpicker" && !properties.Any(property => property.Key == "selected-colour"))
                Fail(element, "ColourPicker requires SelectedColour.");
            if (kind == "label")
            {
                try { PlainLabelAdmission.ValidateText(text, "Text"); }
                catch (ArgumentException error) { Fail(element, error.Message); }
            }
            if (kind == "textarea")
            {
                string body = string.Concat(element.Nodes().OfType<XText>().Select(node => node.Value));
                if (hasText && body.Length != 0) Fail(element, "TextEditor cannot set both Text and body text.");
                if (!hasText) AddProperty("text", CompiledValue.From(body), element);
                if (properties.Any(property => property.Key == "highlight-palette") && !properties.Any(property => property.Key == "highlight-language"))
                    Fail(element, "HighlightPalette requires Highlight.");
            }
            if (kind == "textbox" && !properties.Any(property => property.Key == "text"))
                properties.Add(new("text", CompiledValue.From("")));
            var content = kind is "label" or "button" or "togglebutton" or "splitbutton"
                ? new List<CompiledContent> { CompiledContent.TextRun(text) }
                : new List<CompiledContent>();
            if (kind == "linklabel")
            {
                if (!LinkLabel.IsValidText(text))
                    Fail(element, "LinkLabel text must be a single line without control characters and contain well-formed UTF-16.");
                properties.Add(new("text", CompiledValue.From(text)));
                if (events.Count != 1) Fail(element, "LinkLabel requires one non-blank Click handler.");
            }
            if (kind == "tabview")
            {
                string[] titles = element.Elements(GubbNamespace + "Page")
                    .Select(page => page.Attribute("Title")!.Value).ToArray();
                if (properties.FirstOrDefault(property => property.Key == "selected-index") is { } selected &&
                    (titles.Length == 0 || (int)(double)selected.Value.Value! >= titles.Length))
                    Fail(element.Attribute("SelectedIndex")!, "SelectedIndex must identify an existing TabView Page.");
                properties.Insert(0, new("page-titles", CompiledValue.From(JsonSerializer.Serialize(titles))));
            }
            if (type == "MenuBar") properties.Add(new("authored-menu-layout", CompiledValue.From("bar")));
            if (type == "ScrollBar" && !classes.Contains("gubb-scrollbar", StringComparer.Ordinal)) classes.Add("gubb-scrollbar");
            Dictionary<string, string>? parameters = null;
            if (type == "Component" && !compiledComponentSource)
            {
                parameters = ReadComponentParameters(element, wrapper);
                if (wrapper is null && parameters.Count != 0)
                {
                    try
                    {
                        string json = CompiledComponentParameters.Serialize(parameters);
                        properties.Add(new("component-parameters", CompiledValue.From(json)));
                    }
                    catch (Exception error) when (error is ArgumentException or InvalidDataException)
                    {
                        Fail(element, error.Message);
                    }
                }
            }
            if (IsJsonModelControl(type))
                properties.Add(new("model", CompiledValue.From(ParseModel(element))));
            if (type is "ListBox" or "TreeView")
                properties.Add(new("model", CompiledValue.From(ParseSimpleModel(element))));
            if (kind == "textbox" && properties.FirstOrDefault(property => property.Key == "text") is { } textboxText &&
                !IsValidTextBoxText((string)textboxText.Value.Value!))
                Fail(element, "TextBox value must contain well-formed UTF-16 without control characters or Unicode line separators.");
            if (type == "Panel" && element.Attribute("ItemTemplate") is { } reference)
            {
                var items = bindings.SingleOrDefault(item => item.Member == "Items");
                if (items is null || items.Direction == "two-way")
                    Fail(reference, "ItemTemplate requires a one-way BindItems on this Panel.");
                if (tag != "div" || element.Nodes().Any(node => node is not XComment &&
                    (node is not XText textNode || !IsFormattingWhitespace(textNode.Value))))
                    Fail(reference, "A repeated Panel must be empty and use the default div tag.");

                HtmlBindingPlan.Card card;
                try { card = HtmlBindingPlan.Card.Resolve(file, reference.Value, resolveCard); }
                catch (Exception error) when (error is not HtmlCompilationException)
                {
                    Fail(reference, $"Cannot resolve card '{reference.Value}': {error.Message}");
                    throw;
                }
                properties.Add(new("card-resource", CompiledValue.From(card.ResourceName)));
                AddBinding(scope, element, kind, id, items!, card);
                bindings.Remove(items!);
            }
            foreach (VisualBinding binding in bindings)
                AddBinding(scope, element, kind, id, binding);

            int index = nodes.Count;
            nodes.Add(null!);
            locations?.Add(Location(CompiledSourceRecordKind.Node, index, 0, Offset(element)));
            if (wrapper is not null)
            {
                try
                {
                    wrapper.Place(index, depth, id, classes, inline, parameters!, nodes, locations,
                        ReserveNode, MakeCallerChildren, (before, after) =>
                            locations!.Add(Location(CompiledSourceRecordKind.InlineDeclaration, index, after, inlineOffsets![before])));
                }
                catch (InvalidDataException error)
                {
                    Fail(element, error.Message);
                }
                return index;
            }

            int ReserveNode()
            {
                int next = nodes.Count;
                nodes.Add(null!);
                return next;
            }

            IReadOnlyList<CompiledContent> MakeCallerChildren(int childDepth)
            {
                var children = new List<CompiledContent>();
                foreach (XElement child in element.Elements())
                {
                    if (child.Name != GubbNamespace + "Parameter")
                        children.Add(CompiledContent.Child(MakeNode(child, childDepth, scope)));
                }
                return children;
            }

            bool paragraphContent = type == "Panel" && !IsVoidContentTag(tag) && panelParagraphContent[element];
            if (kind == "component")
                content.AddRange(MakeCallerChildren(depth + 1));
            else if (kind == "tabview")
            {
                foreach (XElement page in element.Elements(GubbNamespace + "Page"))
                    content.Add(CompiledContent.Child(MakeTabPage(page, depth + 1, scope)));
            }
            else if (type == "MenuBar")
            {
                string? barLabel = element.Attribute("Label")?.Value;
                string? labelledBy = element.Attribute("LabelledBy")?.Value;
                foreach (XElement header in element.Elements(GubbNamespace + "Header"))
                    content.Add(CompiledContent.Child(MakeMenuHeader(header, barLabel, labelledBy, depth + 1, scope)));
            }
            else foreach (XNode child in kind is "element" or "groupbox" or "expander" or "splitcontainer" or "toolbar" or "scrollpanel" or "scrollviewport" ? element.Nodes() : [])
            {
                if (child is XText textNode)
                {
                    if (isRoot || IsTableStructureTag(tag) && IsFormattingWhitespace(textNode.Value)) continue;
                    if (paragraphContent || !IsFormattingWhitespace(textNode.Value)) content.Add(CompiledContent.TextRun(textNode.Value));
                    continue;
                }
                if (child is not XElement visual) continue;
                if (isRoot && (visual.Name == GubbNamespace + "View.Resources" || visual.Name == GubbNamespace + "View.Stylesheet")) continue;
                content.Add(CompiledContent.Child(MakeNode(visual, depth + 1, scope)));
            }
            nodes[index] = new CompiledNodeDefinition(kind, id, tag,
                classes, properties: properties, inlineStyle: inline, content: content, events: events,
                isInstanceBoundary: isInstanceBoundary);
            AddSourceLocations(CompiledSourceRecordKind.InlineDeclaration, index, inlineOffsets);
            AddSourceLocations(CompiledSourceRecordKind.EventBinding, index, eventOffsets);
            return index;

            void AddProperty(string key, CompiledValue value, XObject sourceObject)
            {
                if (properties.Any(property => property.Key == key)) Fail(sourceObject, $"{type} repeats {key}.");
                properties.Add(new CompiledPropertyValue(key, value));
            }

            void AddString(string key, string value, XAttribute attribute, string[]? allowed = null)
            {
                if (!Utf16Text.IsWellFormed(value)) Fail(attribute, $"{attribute.Name.LocalName} must contain well-formed UTF-16.");
                if (allowed is not null && !allowed.Contains(value, StringComparer.Ordinal))
                    Fail(attribute, $"{attribute.Name.LocalName} has an unsupported value.");
                AddProperty(key, CompiledValue.From(value), attribute);
            }

            bool ReadBoolean(XAttribute attribute)
            {
                if (attribute.Value == "true") return true;
                if (attribute.Value == "false") return false;
                Fail(attribute, $"{attribute.Name.LocalName} must be exactly \"true\" or \"false\".");
                return false;
            }

            void AddBoolean(string key, XAttribute attribute) => AddProperty(key, CompiledValue.From(ReadBoolean(attribute)), attribute);

            void AddInteger(string key, XAttribute attribute, int minimum)
            {
                if (!int.TryParse(attribute.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) || value < minimum)
                    Fail(attribute, $"{attribute.Name.LocalName} must be an integral Int32 value no less than {minimum}.");
                AddProperty(key, CompiledValue.From((double)value), attribute);
            }

            void AddTableSpan(string key, XAttribute attribute, int maximum)
            {
                if (!int.TryParse(attribute.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int span) ||
                    span < 1 || span > maximum)
                    Fail(attribute, $"{attribute.Name.LocalName} must be a decimal integer between 1 and {maximum}.");

                AddProperty(key, CompiledValue.From((double)span), attribute);
            }

            void AddFiniteNumber(XAttribute attribute, string key, bool positive)
            {
                if (!double.TryParse(attribute.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ||
                    !double.IsFinite(value) || value < 0 || positive && value <= 0)
                    Fail(attribute, positive
                        ? $"{attribute.Name.LocalName} must be a finite number greater than zero."
                        : $"{attribute.Name.LocalName} must be a finite non-negative number.");
                AddProperty(key, CompiledValue.From(value), attribute);
            }

            void AddEvent(XAttribute attribute, string key)
            {
                string name = key == "Click" ? $"{type} Click" : key;
                if (string.IsNullOrWhiteSpace(attribute.Value))
                    Fail(attribute, $"{name} must name a non-blank handler.");
                if (!CompiledUiCodec.IsRepresentableSymbolicHandlerKey(attribute.Value))
                    Fail(attribute, key == "ValueChanged"
                        ? "ValueChanged requires a representable handler key."
                        : $"{name} is not a representable handler key.");
                events.Add(new CompiledEventBinding(key, attribute.Value));
                eventOffsets?.Add(Offset(attribute));
            }

            void AddControlNumber(XAttribute attribute, string key, bool isDecimal)
            {
                if (isDecimal)
                {
                    if (!NumericText.TryParseInvariant(attribute.Value, out decimal parsed, out _))
                        Fail(attribute, $"{attribute.Name.LocalName} must be a representable decimal value without whitespace, grouping, or exponent notation.");
                    AddProperty(key, CompiledValue.FromDecimal(parsed), attribute);
                    return;
                }
                if (!int.TryParse(attribute.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int integer))
                    Fail(attribute, $"{attribute.Name.LocalName} must be an integral Int32 value.");
                AddProperty(key, CompiledValue.From((double)integer), attribute);
            }

            decimal DecimalValue(string key, decimal fallback) =>
                properties.FirstOrDefault(property => property.Key == key) is { } property
                    ? (decimal)property.Value.Value! : fallback;

            void ValidateRangeProperties(XElement sourceElement, string controlKind, List<CompiledPropertyValue> values)
            {
                int ReadInt(string key, int fallback) => values.FirstOrDefault(property => property.Key == key) is { } property
                    ? (int)(double)property.Value.Value! : fallback;
                int minimum = ReadInt("minimum", 0);
                int maximum = ReadInt("maximum", 100);
                if (minimum > maximum)
                    Fail((XObject?)sourceElement.Attribute("Maximum") ?? (XObject?)sourceElement.Attribute("Minimum") ?? sourceElement,
                        $"{type} minimum must not exceed maximum.");
                if (controlKind == "slider")
                {
                    int value = ReadInt("value", HtmlUiCompiler.GetRangeInputDefaultValue(minimum, maximum));
                    values.RemoveAll(property => property.Key == "value");
                    values.Add(new("value", CompiledValue.From((double)value)));
                    return;
                }
                int lower = ReadInt("lower-value", minimum);
                int upper = ReadInt("upper-value", maximum);
                if (lower > upper)
                    Fail((XObject?)sourceElement.Attribute("UpperValue") ?? (XObject?)sourceElement.Attribute("LowerValue") ?? sourceElement,
                        "RangeSlider lower value must not exceed upper value.");
                values.RemoveAll(property => property.Key is "minimum" or "maximum" or "lower-value" or "upper-value");
                values.Add(new("minimum", CompiledValue.From((double)minimum)));
                values.Add(new("maximum", CompiledValue.From((double)maximum)));
                values.Add(new("lower-value", CompiledValue.From((double)Math.Clamp(lower, minimum, maximum))));
                values.Add(new("upper-value", CompiledValue.From((double)Math.Clamp(upper, minimum, maximum))));
            }

            DateOnly ReadDate(XAttribute attribute)
            {
                if (!DateOnly.TryParseExact(attribute.Value, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out DateOnly date))
                    Fail(attribute, $"{attribute.Name.LocalName} must use exact yyyy-MM-dd form and name a valid date.");
                return date;
            }

            void AddCanonicalTime(XAttribute attribute)
            {
                if (!CompiledUiCodec.TryParseCanonicalTime(attribute.Value, out _))
                    Fail(attribute, "SelectedTime must use exact 24-hour HH:mm:ss form.");
                AddString("selected-time", attribute.Value, attribute);
            }

            void AddColour(XAttribute attribute)
            {
                if (!RgbHexParser.TryParse(attribute.Value, out RgbColor colour))
                    Fail(attribute, "SelectedColour must be exactly #RRGGBB.");
                AddProperty("selected-colour", CompiledValue.From(colour), attribute);
            }

            void AddItemModel(XElement owner, string controlKind, List<CompiledPropertyValue> values)
            {
                if (controlKind is not ("select" or "combobox" or "domainupdown")) return;
                if (controlKind == "select" && FindBinding(owner, "Items") is { } itemsBinding)
                {
                    if (owner.Elements().Any() || owner.Nodes().OfType<XText>().Any(text => !IsFormattingWhitespace(text.Value)))
                        Fail(itemsBinding, "A DropDownList with bound items cannot contain authored Item elements or text.");
                    values.Add(new("options", CompiledValue.From("[]")));
                    return;
                }
                var captions = new List<string>();
                var options = new List<object>();
                int selectedIndex = -1;
                foreach (XElement item in owner.Elements())
                {
                    if (controlKind == "combobox" && captions.Count == 256)
                        Fail(item, "ComboBox cannot contain more than 256 options.");
                    foreach (XAttribute itemAttribute in item.Attributes())
                    {
                        if (IsNamespaceDeclaration(itemAttribute)) continue;
                        bool allowed = controlKind == "select"
                            ? itemAttribute.Name == "Value" || itemAttribute.Name == "Selected"
                            : controlKind == "domainupdown" && itemAttribute.Name == "Selected";
                        if (!allowed) Fail(itemAttribute, controlKind == "select"
                            ? "DropDownList Item supports only Value and Selected attributes."
                            : $"{type} Item does not support attributes.");
                    }
                    if (item.Elements().Any()) Fail(item, "Item accepts text only.");
                    string raw = string.Concat(item.Nodes().OfType<XText>().Select(textNode => textNode.Value));
                    string caption = raw;
                    string validationText = controlKind is "select" or "combobox" ? CollapseWhitespace(raw) : raw;
                    if (!IsValidTextBoxText(validationText)) Fail(item, "Item text must be well-formed single-line text without control characters or Unicode line separators.");
                    bool selected = item.Attribute("Selected") is { } selectedAttribute && ReadBoolean(selectedAttribute);
                    if (selected)
                    {
                        if (selectedIndex >= 0) Fail(item.Attribute("Selected")!, "Only one Item may be selected.");
                        selectedIndex = captions.Count;
                    }
                    if (controlKind == "select")
                    {
                        string? value = item.Attribute("Value")?.Value;
                        if (value is not null && !Utf16Text.IsWellFormed(value)) Fail(item.Attribute("Value")!, "Item Value must contain well-formed UTF-16.");
                        options.Add(new { text = raw, value, selected });
                    }
                    else captions.Add(caption);
                }
                if (controlKind == "select")
                    values.Add(new("options", CompiledValue.From(JsonSerializer.Serialize(options))));
                else if (controlKind == "combobox")
                {
                    string textValue = values.FirstOrDefault(property => property.Key == "text") is { } textProperty
                        ? (string)textProperty.Value.Value! : "";
                    bool suggestions = values.FirstOrDefault(property => property.Key == "suggestions") is { } suggestionProperty && (bool)suggestionProperty.Value.Value!;
                    string json = suggestions
                        ? JsonSerializer.Serialize(new { items = captions, text = textValue, suggestionsEnabled = true })
                        : JsonSerializer.Serialize(new { items = captions, text = textValue });
                    values.RemoveAll(property => property.Key is "text" or "suggestions");
                    values.Add(new("model", CompiledValue.From(json)));
                }
                else
                {
                    if (values.FirstOrDefault(property => property.Key == "selected-index") is { } authored)
                    {
                        if (selectedIndex >= 0)
                            Fail(owner.Attribute("SelectedIndex")!, "Use either SelectedIndex or an Item marked Selected, not both.");
                        selectedIndex = (int)(double)authored.Value.Value!;
                    }
                    if (selectedIndex < -1 || selectedIndex >= captions.Count)
                        Fail((XObject?)owner.Attribute("SelectedIndex") ?? owner, "SelectedIndex must identify an existing Item or be -1.");
                    values.RemoveAll(property => property.Key == "selected-index");
                    string modelJson = JsonSerializer.Serialize(new { items = captions, selectedIndex });
                    values.Add(new("model", CompiledValue.From(modelJson)));
                }
                foreach (CompiledPropertyValue property in values.Where(property => property.Key is "options" or "model"))
                    if (property.Value.Value is string authoredModel && System.Text.Encoding.UTF8.GetByteCount(authoredModel) > 1024 * 1024)
                        Fail(owner, $"{type} model exceeds the compiled String byte limit.");
            }

            string CollapseWhitespace(string value)
            {
                var builder = new System.Text.StringBuilder(value.Length);
                bool pendingSpace = false;
                foreach (char character in value)
                {
                    if (character is ' ' or '\t' or '\r' or '\n' or '\f')
                    {
                        pendingSpace = builder.Length > 0;
                        continue;
                    }
                    if (pendingSpace) builder.Append(' ');
                    builder.Append(character);
                    pendingSpace = false;
                }
                return builder.ToString();
            }
        }

        private void ValidateModelType(XAttribute model)
        {
            if (!HtmlBindingPlan.IsQualifiedType(model.Value))
                Fail(model, "Model must be a qualified C# type.");
        }

        private void AddBinding(Scope scope, XElement element, string kind, string? id, VisualBinding declaration,
            HtmlBindingPlan.Card? card = null)
        {
            XAttribute binding = declaration.Source;
            string propertyName = declaration.Member;
            string? direction = declaration.Direction;
            if (scope.Bindings is null) Fail(binding, "Bindings require Model on the enclosing View or fragment root and cannot cross an instance boundary.");
            if (id is null) Fail(binding, "A bound control requires x:Name.");
            if (!HtmlBindingPlan.IsBindingOperand(kind, BindingSlot(propertyName), binding.Value))
                Fail(binding, "A binding must name one C# property.");
            if (card is not null)
            {
                var (repeatLine, repeatColumn) = Position(Offset(binding));
                scope.Bindings.Add(new(id, "repeat", binding.Value, "one-way", file,
                    repeatLine, repeatColumn, RepeatedCard: card));
                return;
            }
            if (declaration.ClassToken is { } token)
            {
                var (classLine, classColumn) = Position(Offset(binding));
                scope.Bindings.Add(new(id, "class", binding.Value, "one-way", file, classLine, classColumn, ClassToken: token));
                return;
            }

            bool isCompiledComponentSource = componentAssets.TryGetValue(element, out var componentAsset);
            if (isCompiledComponentSource && propertyName != "IsEnabled")
            {
                string exportSlot = ComponentBindingSpelling.ToBindingName(propertyName);
                bool hasExport = HtmlBindingPlan.TryResolveTemplateExport(componentAsset.Description, exportSlot,
                    out HtmlBindingPlan.TemplateExport? export, out string? exportError, out bool exportDeclared);
                bool missingVisibleExport = propertyName == "Visible" && !exportDeclared;
                if (!hasExport && !missingVisibleExport)
                    Fail(binding, $"Compiled component does not declare binding '{exportSlot}': {exportError}");
                if (hasExport)
                {
                    if (!HtmlBindingPlan.TryResolveTemplateBindingMode(export!, direction,
                        out string exportMode, out string? exportModeError))
                        Fail(binding, exportModeError!);
                    if (scope.Bindings!.Any(existing => existing.TargetId == id &&
                        StringComparer.Ordinal.Equals(existing.Export?.Name, export!.Name)))
                        Fail(binding, $"Compiled component export '{export!.Name}' is bound more than once through different aliases.");
                    var (exportLine, exportColumn) = Position(Offset(binding));
                    scope.Bindings.Add(new(id, export!.TargetKind, binding.Value, exportMode, file,
                        exportLine, exportColumn, Export: export));
                    return;
                }
            }
            if (kind == "component" && propertyName != "IsEnabled")
            {
                XAttribute key = RequiredAttribute(element, "Key");
                GubbComponentDeclaration? component = GetDeclaredComponent(element, key);
                if (component is null && propertyName != "Visible")
                    Fail(binding, "Library component property bindings require a matching Gubb component declaration.");
                GubbBindableProperty? bindable = null;
                string componentMode = "one-way";
                string? modeError = null;
                bool propertyDeclared = false;
                bool hasBinding = component is not null && HtmlBindingPlan.TryResolveComponentBinding(component, propertyName, direction,
                    out bindable, out componentMode, out modeError, out propertyDeclared);
                bool missingVisibleProperty = propertyName == "Visible" && (component is null || !propertyDeclared);
                if (!hasBinding && !missingVisibleProperty)
                    Fail(binding, modeError!);
                if (hasBinding)
                {
                    if (scope.Bindings!.Any(existing => existing.TargetId == id &&
                        StringComparer.Ordinal.Equals(existing.ComponentPropertyName, bindable!.Name)))
                        Fail(binding, $"Component property '{bindable!.Name}' is bound more than once through different aliases.");
                    var (componentLine, componentColumn) = Position(Offset(binding));
                    scope.Bindings.Add(new(id, "component-property", binding.Value, componentMode, file,
                        componentLine, componentColumn, ComponentPropertyName: bindable!.Name,
                        ComponentTypeName: component!.TypeName, ComponentDescriptorName: bindable!.PropertyDescriptorName));
                    return;
                }
            }
            string slot = BindingSlot(propertyName)!;
            string bindingMode = direction ?? HtmlBindingPlan.DefaultModeForSlot(slot);
            if (slot == "command" && element.Attribute("Click") is { } click)
                Fail(click, "A Button cannot declare both a Click handler and a bound command.");
            string bindingKind = kind == "component" && slot == "enabled" ? "element" : kind;
            if (slot == "enabled" && scope.Bindings!.Any(existing => existing.TargetId == id && existing.TargetKind == "enabled"))
                Fail(binding, "The inherited IsEnabled property is bound more than once through different aliases.");
            if (!HtmlBindingPlan.TryResolveTargetKind(slot, bindingKind, bindingMode, out string targetKind))
                Fail(binding,
                    $"{element.Name.LocalName} does not support {binding.Name} in {bindingMode} mode.");
            if (slot == "text" && element.HasElements) Fail(binding, "Bound Label text must be literal text only.");
            FormOptionProjection? optionProjection = targetKind == "dropdown-items"
                ? ParseOptionProjection(element, binding)
                : null;
            FormDataGridProjection? gridProjection = targetKind == "datagrid-items"
                ? ParseDataGridProjection(element)
                : null;
            var (line, column) = Position(Offset(binding));
            HtmlBindingPlan.IntegerBounds? integer = null;
            if (targetKind == "textbox" && element.Attribute("ValueType") is not null)
            {
                try
                {
                    integer = HtmlBindingPlan.IntegerBounds.Parse(element.Attribute("Minimum")?.Value, element.Attribute("Maximum")?.Value);
                }
                catch (InvalidDataException error)
                {
                    Fail(binding, error.Message);
                }
                targetKind = "integer";
            }
            scope.Bindings.Add(new(id, targetKind, binding.Value, bindingMode, file, line, column,
                Options: optionProjection, Grid: gridProjection, Integer: integer));
        }

        private FormDataGridProjection ParseDataGridProjection(XElement element)
        {
            XAttribute columns = element.Attribute("BindColumns")!;
            var overrides = boundDataGridModels[element].ColumnBindings;
            return new(columns.Value, element.Attribute("RowKey")?.Value, overrides.Select(binding => binding?.Value).ToArray())
            {
                ColumnsSource = Location(columns),
                ColumnSources = overrides.Select(binding => binding is null ? null : Location(binding)).ToArray()
            };

            FormSourceLocation Location(XAttribute attribute)
            {
                var (line, column) = Position(Offset(attribute));
                return new(file, line, column);
            }
        }

        private FormOptionProjection ParseOptionProjection(XElement element, XAttribute binding)
        {
            XAttribute? text = element.Attribute("OptionText");
            XAttribute? value = element.Attribute("OptionValue");
            XAttribute? selector = element.Attribute("OptionSelector");
            if (selector is not null && (text is not null || value is not null))
                Fail(selector, "OptionSelector cannot be combined with OptionText or OptionValue.");
            if (selector is not null)
            {
                if (!HtmlBindingPlan.IsIdentifier(selector.Value)) Fail(selector, "OptionSelector must name one C# property.");
                return new(null, null, selector.Value);
            }
            if (text is null) Fail(binding, "A bound DropDownList requires OptionSelector or OptionText.");
            if (!HtmlBindingPlan.IsIdentifier(text!.Value)) Fail(text, "OptionText must name one C# property.");
            if (value is not null && !HtmlBindingPlan.IsIdentifier(value.Value)) Fail(value, "OptionValue must name one C# property.");
            return new(text.Value, value?.Value, null);
        }

        private int MakeIncludedPanel(XElement include, int depth, Scope parentScope)
        {
            XAttribute idAttribute = include.Attribute(XamlNamespace + "Name")!;
            string id = idAttribute.Value;
            if (!parentScope.Names.TryAdd(id, "element")) Fail(idAttribute, $"Duplicate Include x:Name '{id}' within this instance.");
            var fragment = GetXamlFragment(include.Attribute("Source")!);
            XElement panel = fragment.Document.Root!;
            XAttribute? model = panel.Attribute("Model");
            XAttribute? selector = include.Attribute("BindModel");
            if (selector is not null)
            {
                if (parentScope != formScope || formScope.Bindings is null)
                    Fail(selector, "BindModel requires a named View with a Model and no intervening instance.");
                if (!HtmlBindingPlan.IsIdentifier(selector.Value)) Fail(selector, "BindModel must name one parent model property.");
                if (model is null) Fail(selector, "BindModel requires Model on the fragment root.");
            }

            var scope = new Scope { Bindings = model is null ? null : [] };
            int index = WithSource(fragment.Input.Text, fragment.Input.Path, () => MakeNode(panel, depth, scope, placementId: id));
            if (selector is not null && model is not null)
            {
                var (line, column) = Position(Offset(selector));
                IXmlLineInfo location = model;
                partials.Add(new(id, selector.Value, model.Value, fragment.Input.Path, location.LineNumber, location.LinePosition,
                    file, line, column, scope.Bindings!));
            }
            return index;
        }

        private int MakeMenuHeader(XElement header, string? barLabel, string? barLabelledBy, int depth, Scope scope)
        {
            if (depth >= HtmlUiCompiler.MaximumNestingDepth) Fail(header, "Nesting exceeds 32 elements.");
            string id = header.Attribute(XamlNamespace + "Name")!.Value;
            if (!scope.Names.TryAdd(id, "button")) Fail(header.Attribute(XamlNamespace + "Name")!, $"Duplicate x:Name '{id}' within this instance.");
            AuthoredMenuModel model = ParseMenuHeader(header, barLabel, barLabelledBy);
            int wrapperIndex = nodes.Count;
            if (nodes.Count + 2 > HtmlUiCompiler.MaximumNodes) Fail(header, "The document exceeds 512 elements.");
            nodes.Add(null!);
            locations?.Add(Location(CompiledSourceRecordKind.Node, wrapperIndex, 0, Offset(header)));
            var buttonProperties = new List<CompiledPropertyValue>
            {
                new("authored-menu", CompiledValue.From(model.ToCanonicalJson()))
            };
            string[] classes = (header.Attribute("Class")?.Value ?? "").Split([' ', '\t', '\r', '\n', '\f'], StringSplitOptions.RemoveEmptyEntries)
                .Distinct(StringComparer.Ordinal).ToArray();
            List<CompiledStyleValue> inlineStyle = [];
            List<int>? styleOffsets = null;
            if (header.Attribute("Style") is { } style)
                inlineStyle = css.ParseInlineDeclarations(style.Value, Offset(style), style.Value.Length,
                    AttributeValueSourceOffsets(style), source, file, null, null, out styleOffsets);
            int buttonIndex = nodes.Count;
            nodes.Add(new CompiledNodeDefinition("button", id, "button", classes: classes, properties: buttonProperties,
                inlineStyle: inlineStyle,
                content: [CompiledContent.TextRun(header.Attribute("Text")!.Value)]));
            locations?.Add(Location(CompiledSourceRecordKind.Node, buttonIndex, 0, Offset(header)));
            AddSourceLocations(CompiledSourceRecordKind.InlineDeclaration, buttonIndex, styleOffsets);
            nodes[wrapperIndex] = new CompiledNodeDefinition("element", tag: "li",
                properties: [new CompiledPropertyValue("authored-menu-layout", CompiledValue.From("item"))],
                content: [CompiledContent.Child(buttonIndex)]);
            return wrapperIndex;
        }

        private AuthoredMenuModel ParseMenuHeader(XElement header, string? barLabel, string? barLabelledBy)
        {
            string id = header.Attribute(XamlNamespace + "Name")!.Value;
            string label = header.Attribute("Text")?.Value ?? "";
            var items = ParseItems(header, allowSubmenu: true);
            string? popupLabel = header.Attribute("PopupLabel")?.Value;
            bool popupHidden = header.Attribute("PopupHidden")?.Value != "false";
            try { return new AuthoredMenuModel([new AuthoredMenuHeader(id, label, items, popupLabel, popupHidden)], barLabel, barLabelledBy); }
            catch (InvalidDataException error) { Fail((XObject?)header.Attribute("Text") ?? header, error.Message); throw; }

            IReadOnlyList<AuthoredMenuItem> ParseItems(XElement owner, bool allowSubmenu)
            {
                var result = new List<AuthoredMenuItem>();
                foreach (XElement item in owner.Elements())
                {
                    switch (item.Name.LocalName)
                    {
                        case "Command":
                            result.Add(new AuthoredMenuAction(item.Attribute("Text")!.Value, item.Attribute("CommandKey")!.Value));
                            break;
                        case "Separator":
                            result.Add(new AuthoredMenuSeparator());
                            break;
                        case "Submenu":
                            result.Add(new AuthoredMenuSubmenu(item.Attribute("Text")!.Value, ParseItems(item, false),
                                item.Attribute("Label")?.Value, item.Attribute("Hidden")?.Value != "false"));
                            break;
                    }
                }
                return result;
            }
        }

        private int MakeTabPage(XElement page, int depth, Scope scope)
        {
            if (depth >= HtmlUiCompiler.MaximumNestingDepth) Fail(page, "Nesting exceeds 32 elements.");
            if (nodes.Count >= HtmlUiCompiler.MaximumNodes) Fail(page, "The document exceeds 512 elements.");
            string? id = null;
            if (page.Attribute(XamlNamespace + "Name") is { } name)
            {
                if (string.IsNullOrWhiteSpace(name.Value)) Fail(name, "x:Name must be non-blank.");
                if (!scope.Names.TryAdd(name.Value, "element")) Fail(name, $"Duplicate x:Name '{name.Value}' within this instance.");
                id = name.Value;
            }
            List<string> classes = page.Attribute("Class")?.Value
                .Split([' ', '\t', '\r', '\n', '\f'], StringSplitOptions.RemoveEmptyEntries)
                .Distinct(StringComparer.Ordinal).ToList() ?? [];
            List<CompiledStyleValue> inline = [];
            List<int>? inlineOffsets = null;
            if (page.Attribute("Style") is { } style)
                inline = css.ParseInlineDeclarations(style.Value, Offset(style), style.Value.Length,
                    AttributeValueSourceOffsets(style), source, file, null, null, out inlineOffsets);
            int index = nodes.Count;
            nodes.Add(null!);
            locations?.Add(Location(CompiledSourceRecordKind.Node, index, 0, Offset(page)));
            int childIndex = MakeNode(page.Elements().Single(), depth + 1, scope);
            nodes[index] = new CompiledNodeDefinition("element", id, "div", classes,
                inlineStyle: inline, content: [CompiledContent.Child(childIndex)]);
            AddSourceLocations(CompiledSourceRecordKind.InlineDeclaration, index, inlineOffsets);
            return index;
        }

        private List<CompiledStyleValue> ParseAlias(string property, string value, XAttribute sourceAttribute, out List<int>? offsets)
        {
            string declaration = property + ":" + value;
            int[] mappedOffsets = new int[declaration.Length + 1];
            return css.ParseInlineDeclarations(declaration, Offset(sourceAttribute), sourceAttribute.Value.Length,
                mappedOffsets, source, file, null, null, out offsets);
        }

        private string CssValue(string property, string value, XAttribute sourceAttribute)
        {
            if (property is "Width" or "Height" or "FontSize")
            {
                if (!double.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double number) ||
                    !double.IsFinite(number) || number < 0 || property == "FontSize" && number <= 0)
                    throw Error(Offset(sourceAttribute), property == "FontSize"
                        ? "FontSize must be a finite positive invariant decimal number of DIPs."
                        : $"{property} must be a finite non-negative invariant decimal number of DIPs.");
                return number.ToString("R", CultureInfo.InvariantCulture) + "px";
            }
            if (property is "Background" or "Foreground")
            {
                if (value.Length != 7 || value[0] != '#' || value.Skip(1).Any(character => !IsAsciiHex(character)))
                    throw Error(Offset(sourceAttribute), $"{property} must use exactly #RRGGBB.");
                return value;
            }
            throw new InvalidOperationException("Unknown XAML style alias.");
        }

        private void AddIconProperty(XElement owner, string kind, string caption, List<CompiledPropertyValue> properties)
        {
            XElement[] icons = owner.Elements(GubbNamespace + "Icon").ToArray();
            if (icons.Length == 0) return;
            XElement icon = icons[0];
            if (icons.Length > 1) Fail(icons[1], $"A {kind} accepts one leading Icon.");
            ValidatePropertyElementAttributes(icon, allowedXName: false, allowed: ["Source", "Alt", "Width", "Height"]);
            if (icon.Attribute("Alt") is { } alt && alt.Value.Length != 0) Fail(alt, "Icon Alt must be empty.");
            XAttribute? width = icon.Attribute("Width");
            XAttribute? height = icon.Attribute("Height");
            if ((width is null) != (height is null) || width is not null && (width.Value != "16" || height!.Value != "16"))
                Fail((XObject?)width ?? (XObject?)height ?? icon, "Icon must omit both dimensions or set Width and Height to 16.");
            foreach (XNode child in icon.Nodes())
                if (child is not XText whitespace || !IsFormattingWhitespace(whitespace.Value))
                    Fail(child, "Icon must be empty apart from formatting whitespace.");
            if (string.IsNullOrWhiteSpace(caption) || !IsValidTextBoxText(caption))
                Fail((XObject?)owner.Attribute("Text") ?? owner, $"A {kind} Icon requires non-blank text caption content.");
            XAttribute sourceAttribute = RequiredAttribute(icon, "Source");
            (string key, string payload) = ParseImageSource(sourceAttribute, $"{kind} icon", allowSvg: true);
            properties.Add(new CompiledPropertyValue(key, CompiledValue.From(payload)));
        }

        private (string Key, string Payload) ParseImageSource(XAttribute sourceAttribute, string displayName, bool allowSvg)
        {
            const string pngPrefix = "data:image/png;base64,";
            const string svgPrefix = "data:image/svg+xml;base64,";
            string requested = sourceAttribute.Value;
            if (requested.StartsWith(pngPrefix, StringComparison.Ordinal))
            {
                string payload = requested[pngPrefix.Length..];
                if (!CanonicalPngPayload.IsValid(payload)) Fail(sourceAttribute, $"{displayName} Source must contain canonical padded base64 PNG data within the supported size.");
                try { _ = CanonicalPngPayload.DecodeImage(payload); }
                catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException)
                { Fail(sourceAttribute, $"{displayName} PNG is not supported: {error.Message}"); }
                return (displayName == "Image" ? "png-base64" : "icon-png", payload);
            }
            if (requested.StartsWith(svgPrefix, StringComparison.Ordinal))
            {
                if (!allowSvg) Fail(sourceAttribute, "Image Source supports PNG only.");
                string payload = requested[svgPrefix.Length..];
                ValidateSvgPayload(payload, Offset(sourceAttribute) + svgPrefix.Length, displayName);
                return ("icon-svg", payload);
            }
            bool png = requested.EndsWith(".png", StringComparison.OrdinalIgnoreCase);
            bool svg = requested.EndsWith(".svg", StringComparison.OrdinalIgnoreCase);
            if (requested.Length == 0 || requested[0] == '/' || requested.Contains('\\') || requested.Contains(':') ||
                requested.Contains('?') || requested.Contains('#') || requested.Split('/').Any(segment => segment.Length == 0) ||
                !(png || allowSvg && svg))
                Fail(sourceAttribute, $"{displayName} Source must be a relative .png path{(allowSvg ? " or .svg path" : "")} using forward slashes, or a supported image data URI.");
            if (relativeCssSource is null || !relativeCssSource.ProjectRootMode)
                Fail(sourceAttribute, $"{displayName} relative image paths require file-backed compilation with an explicit project root.");
            try
            {
                RelativeImageInput image = relativeCssSource!.ReadImageReference(file, requested);
                if (image.Format == RelativeImageFormat.Svg && !allowSvg) Fail(sourceAttribute, "Image Source supports PNG only.");
                return (displayName == "Image" ? "png-base64" : image.Format == RelativeImageFormat.Svg ? "icon-svg" : "icon-png", image.Payload);
            }
            catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException)
            { Fail(sourceAttribute, $"{displayName} image source is invalid: {error.Message}"); throw; }
        }

        private void ValidateSvgPayload(string payload, int offset, string displayName)
        {
            if (!CanonicalSvgPayload.IsValid(payload))
                throw Error(offset, $"{displayName} SVG data must be canonical padded base64 within the supported size.");
            try { _ = Gubb.Assets.SvgImage.LoadSvg(Convert.FromBase64String(payload)); }
            catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException)
            { throw Error(offset, $"{displayName} SVG is not supported: {error.Message}"); }
        }

        private XAttribute RequiredAttribute(XElement element, string name) =>
            element.Attribute(name) ?? throw Error(Offset(element), $"{element.Name.LocalName} requires {name}.");

        private XAttribute RequiredAttribute(XElement element, XName name) =>
            element.Attribute(name) ?? throw Error(Offset(element), $"{element.Name.LocalName} requires {name.LocalName}.");

        private void ValidatePropertyElementAttributes(XElement element, bool allowedXName, string[]? allowed = null, bool allowStyleAliases = false)
        {
            foreach (XAttribute attribute in element.Attributes())
            {
                if (IsNamespaceDeclaration(attribute)) continue;
                if (allowedXName && attribute.Name == XamlNamespace + "Name") continue;
                if (attribute.Name.NamespaceName.Length == 0 && allowed?.Contains(attribute.Name.LocalName, StringComparer.Ordinal) == true) continue;
                if (allowStyleAliases && attribute.Name.NamespaceName.Length == 0 && StyleAliases.ContainsKey(attribute.Name.LocalName)) continue;
                if (ReadBinding(attribute) is not null) continue;
                Fail(attribute, $"Attribute '{attribute.Name}' is not supported on {element.Name.LocalName}.");
            }
        }

        private void CheckXmlDepth(XElement element, int depth)
        {
            if (depth >= HtmlUiCompiler.MaximumNestingDepth) Fail(element, "Nesting exceeds 32 elements.");
            foreach (XElement child in element.Elements()) CheckXmlDepth(child, depth + 1);
        }

        [DoesNotReturn]
        private void Fail(XObject item, string message) => throw Error(Offset(item), message);

        private static bool IsAsciiHex(char value) => value is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F';

        private HtmlCompilationException Error(int offset, string message)
        {
            (int line, int column) = Position(offset);
            return new HtmlCompilationException(file, line, column, message);
        }

        private void AddSourceLocations(CompiledSourceRecordKind kind, int owner, List<int>? offsets)
        {
            if (locations is null || offsets is null) return;
            for (int i = 0; i < offsets.Count; i++)
                locations.Add(Location(kind, owner, i, offsets[i]));
        }

        private CompiledSourceLocation Location(CompiledSourceRecordKind kind, int owner, int item, int offset)
        {
            (int line, int column) = Position(offset);
            return new CompiledSourceLocation(kind, owner, item, file, line, column);
        }

        private int Offset(XObject item)
        {
            if (item is not IXmlLineInfo info || !info.HasLineInfo()) return 0;
            int line = Math.Clamp(info.LineNumber, 1, lineStarts.Length);
            return Math.Clamp(lineStarts[line - 1] + Math.Max(0, info.LinePosition - 1), 0, source.Length);
        }

        private int XamlTextOffset(XText text)
        {
            int offset = Offset(text);
            return source.AsSpan(offset).StartsWith("<![CDATA[", StringComparison.Ordinal) ? offset + 9 : offset;
        }

        private int[] AttributeValueSourceOffsets(XAttribute attribute)
        {
            int attributeOffset = Offset(attribute);
            int position = attributeOffset;
            while (position < source.Length && source[position] != '=') position++;
            if (position == source.Length) return [];
            position++;
            while (position < source.Length && char.IsWhiteSpace(source[position])) position++;
            if (position == source.Length || source[position] is not ('\'' or '"')) return [];
            char quote = source[position++];
            var offsets = new List<int>(attribute.Value.Length + 1);
            while (position < source.Length && source[position] != quote)
            {
                int rawStart = position;
                string decoded;
                if (source[position] == '&')
                {
                    int semicolon = source.IndexOf(';', position + 1);
                    if (semicolon < 0) return [];
                    string entity = source[(position + 1)..semicolon];
                    decoded = entity switch
                    {
                        "amp" => "&", "apos" => "'", "quot" => "\"", "lt" => "<", "gt" => ">",
                        _ => DecodeXmlCharacterReference(entity)
                    };
                    if (decoded.Length == 0) return [];
                    position = semicolon + 1;
                }
                else
                {
                    char character = source[position++];
                    if (character == '\r')
                    {
                        if (position < source.Length && source[position] == '\n') position++;
                        decoded = " ";
                    }
                    else decoded = character is '\n' or '\t' ? " " : character.ToString();
                }
                foreach (char _ in decoded) offsets.Add(rawStart - attributeOffset);
            }
            if (position >= source.Length || offsets.Count != attribute.Value.Length) return [];
            offsets.Add(position - attributeOffset);
            return offsets.ToArray();
        }

        private static string DecodeXmlCharacterReference(string entity)
        {
            bool hexadecimal = entity.StartsWith("#x", StringComparison.OrdinalIgnoreCase);
            if (!hexadecimal && !entity.StartsWith('#')) return "";
            ReadOnlySpan<char> digits = hexadecimal ? entity.AsSpan(2) : entity.AsSpan(1);
            NumberStyles style = hexadecimal ? NumberStyles.HexNumber : NumberStyles.None;
            if (!int.TryParse(digits, style, CultureInfo.InvariantCulture, out int codePoint) ||
                codePoint is < 0 or > 0x10ffff or >= 0xd800 and <= 0xdfff)
                return "";
            return char.ConvertFromUtf32(codePoint);
        }

        private (int Line, int Column) Position(int offset)
        {
            return SourceLineMap.Position(source, offset, lineStarts);
        }

        private static int[] BuildLineStarts(string text)
            => SourceLineMap.BuildLineStarts(text);

        private static bool IsNamespaceDeclaration(XAttribute attribute) => attribute.IsNamespaceDeclaration;
        private static bool IsSupportedContentTag(string tag) => tag is
            "div" or "section" or "article" or "main" or "header" or "footer" or "nav" or "aside" or "blockquote" or
            "ul" or "ol" or "li" or "p" or "pre" or "code" or "span" or "br" or "hr" or "kbd" or "samp" or
            "dl" or "dt" or "dd" or "figure" or "figcaption" or "table" or "colgroup" or "col" or "thead" or
            "tbody" or "tfoot" or "tr" or "td" or "th";
        private static bool IsVoidContentTag(string tag) => tag is "br" or "hr" or "col";
        private static bool IsTextContainerTag(string tag) => tag is
            "p" or "span" or "pre" or "code" or "kbd" or "samp" or "dt" or "dd" or "li";
        private static bool IsInlineContentTag(string tag) => tag is "span" or "code" or "kbd" or "samp" or "br";
        private static bool IsTableStructureTag(string tag) => tag is
            "table" or "colgroup" or "thead" or "tbody" or "tfoot" or "tr" or "col";

        private void ValidateContentParent(XElement element, string tag, string parentTag)
        {
            if (tag is "thead" or "tbody" or "tfoot" or "colgroup" && parentTag != "table")
                Fail(element, $"Panel Tag '{tag}' must be a direct child of table.");
            if (tag == "col" && parentTag != "colgroup") Fail(element, "Panel Tag 'col' must be a direct child of colgroup.");
            if (tag == "tr" && parentTag is not ("table" or "thead" or "tbody" or "tfoot"))
                Fail(element, "Panel Tag 'tr' must be a direct child of table or a table row group.");
            if (tag is "td" or "th" && parentTag != "tr")
                Fail(element, $"Panel Tag '{tag}' must be a direct child of tr.");
        }

        private void ValidateContentChildren(XElement element, string tag)
        {
            var children = element.Elements().ToArray();
            bool hasInlineChild = children.Any(child => IsInlineContentTag(child.Attribute("Tag")?.Value ?? "div"));
            bool paragraphContent = IsTextContainerTag(tag) || hasInlineChild ||
                element.Nodes().OfType<XText>().Any(text => !IsFormattingWhitespace(text.Value));
            panelParagraphContent.Add(element, paragraphContent);
            bool mixedFlow = !IsTextContainerTag(tag) && children.Any(child => !IsInlineContentTag(child.Attribute("Tag")?.Value ?? "div"));
            if (paragraphContent && !mixedFlow)
            {
                foreach (XElement child in children)
                {
                    string childTag = child.Attribute("Tag")?.Value ?? "div";
                    if (child.Name != GubbNamespace + "Panel" || !IsInlineContentTag(childTag))
                        Fail(child, $"Panel Tag '{tag}' accepts only inline content elements.");
                }
            }
            if (tag == "table")
            {
                if (element.Nodes().OfType<XText>().Any(text => !IsFormattingWhitespace(text.Value)))
                    Fail(element, "Panel Tag 'table' accepts only formatting whitespace between table elements.");
                var childTags = children.Select(child => child.Attribute("Tag")?.Value ?? "div").ToArray();
                if (childTags.Any(childTag => childTag is not ("colgroup" or "thead" or "tbody" or "tfoot" or "tr")))
                    Fail(element, "Panel Tag 'table' accepts only columns, rows and row groups.");
                if (childTags.Any(childTag => childTag == "tr") && childTags.Any(childTag => childTag is "thead" or "tbody" or "tfoot"))
                    Fail(element, "Panel Tag 'table' cannot mix direct rows and row groups.");
            }
            if (tag is "colgroup" or "thead" or "tbody" or "tfoot" or "tr")
            {
                string[] allowed = tag switch
                {
                    "colgroup" => ["col"],
                    "tr" => ["td", "th"],
                    _ => ["tr"]
                };
                if (element.Nodes().OfType<XText>().Any(text => !IsFormattingWhitespace(text.Value)))
                    Fail(element, $"Panel Tag '{tag}' accepts only formatting whitespace between table elements.");
                foreach (XElement child in children)
                    if (child.Name != GubbNamespace + "Panel" || child.Attribute("Tag")?.Value is not { } childTag || !allowed.Contains(childTag, StringComparer.Ordinal))
                        Fail(child, $"Panel Tag '{tag}' accepts only {string.Join(" and ", allowed)} children.");
            }
        }
        private static bool IsFormattingWhitespace(string value) => value.All(character => character is ' ' or '\t' or '\r' or '\n' or '\f');
        private static bool IsValidTextBoxText(string value) => Utf16Text.IsWellFormed(value) &&
            !value.Any(character => char.IsControl(character) || character is '\u2028' or '\u2029');
        private static bool IsMarkupExtension(string value) => value.AsSpan().TrimStart().StartsWith("{", StringComparison.Ordinal);

        private sealed record Setter(XAttribute Property, XAttribute Value);
        private sealed record ImplicitStyle(XAttribute TargetType, IReadOnlyList<Setter> Setters);
    }
}
