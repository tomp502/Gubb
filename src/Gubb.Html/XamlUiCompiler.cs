using System.Globalization;
using System.Diagnostics.CodeAnalysis;
using System.Xml;
using System.Xml.Linq;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Html;
using Gubb.Styling;

namespace Gubb.Xaml;

/// <summary>Compiles the supported Gubb XAML subset into the retained UI description used by the runtime.</summary>
/// <remarks>
/// The subset uses a <c>urn:gubb</c> <c>View</c> root, visual <c>Panel</c>, <c>Label</c> and <c>Button</c> elements,
/// a small set of style properties and implicit styles. It does not implement general WPF XAML, markup extensions or bindings.
/// </remarks>
public static class XamlUiCompiler
{
    private static readonly XNamespace GubbNamespace = "urn:gubb";
    private static readonly XNamespace XamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";

    /// <summary>Compiles a Gubb XAML document without loading controls or creating a window.</summary>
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
        bool includeSourceMap, string? projectRoot)
    {
        if (!File.Exists(xamlPath)) throw new FileNotFoundException("Input file was not found.", xamlPath);
        var reader = new CssCatalogueFileReader(totalLimitMessage: RelativeCssSource.InputByteLimitMessage);
        string source = reader.Read(xamlPath, label);
        var cssSource = new RelativeCssSource(xamlPath, source, null, false, projectRoot, reader, captureProvenance: false);
        var description = new Parser(source, cssSource.HtmlPath, includeSourceMap, cssSource).Parse();
        return (description, cssSource.Inputs, cssSource.Images);
    }

    private sealed class Parser
    {
        private const string XamlNamespaceUri = "http://schemas.microsoft.com/winfx/2006/xaml";
        private static readonly Dictionary<string, string> StyleAliases = new(StringComparer.Ordinal)
        {
            ["Width"] = "width", ["Height"] = "height", ["FontSize"] = "font-size",
            ["Background"] = "background-color", ["Foreground"] = "color"
        };

        private readonly string source, file;
        private readonly bool includeSourceMap;
        private readonly RelativeCssSource? relativeCssSource;
        private readonly List<CompiledNodeDefinition> nodes = [];
        private readonly List<CompiledSourceLocation> locations = [];
        private readonly HashSet<string> ids = new(StringComparer.Ordinal);
        private readonly CssCompiler css;
        private readonly int[] lineStarts;

        internal Parser(string source, string file, bool includeSourceMap, RelativeCssSource? relativeCssSource)
        {
            this.source = source;
            this.file = file;
            this.includeSourceMap = includeSourceMap;
            this.relativeCssSource = relativeCssSource;
            lineStarts = BuildLineStarts(source);
            css = new CssCompiler(source, file, null, null, null, relativeCssSource, locations, lineStarts);
        }

        public CompiledUiDescription Parse()
        {
            XDocument document = ReadDocument();
            XElement root = document.Root ?? throw Error(0, "The root element must be View.");
            CheckXmlDepth(root, 0);
            if (root.Name != GubbNamespace + "View") Fail(root, "The root element must be View in namespace urn:gubb.");
            ValidateDocumentNodes(document, root);

            XAttribute? cssAttribute = null;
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
                else
                {
                    sawVisual = true;
                    ValidateVisualElement(element, isRoot: false);
                }
            }

            foreach (XAttribute attribute in root.Attributes())
            {
                if (IsNamespaceDeclaration(attribute)) continue;
                if (attribute.Name == "Css")
                {
                    if (cssAttribute is not null) Fail(attribute, "View accepts at most one Css file.");
                    cssAttribute = attribute;
                    continue;
                }
                if (attribute.Name == XamlNamespace + "Name" || attribute.Name == "Class" || StyleAliases.ContainsKey(attribute.Name.LocalName) && attribute.Name.NamespaceName.Length == 0)
                    continue;
                Fail(attribute, "Unsupported View attribute.");
            }

            if (cssAttribute is not null)
            {
                if (relativeCssSource is null)
                    Fail(cssAttribute, "Css requires relative XAML file compilation; Compile does not read files.");
                if (string.IsNullOrWhiteSpace(cssAttribute.Value)) Fail(cssAttribute, "Css must name one relative stylesheet file.");
                css.ParseStyleSources([new CssCompiler.LinkedStyleSource(cssAttribute.Value, Offset(cssAttribute))]);
            }

            foreach (ImplicitStyle style in implicitStyles)
            {
                var declarations = new List<CompiledStyleValue>();
                var declarationOffsets = new List<int>();
                foreach (Setter setter in style.Setters)
                {
                    string property = StyleAliases[setter.Property.Value];
                    string value = CssValue(setter.Property.Value, setter.Value.Value, setter.Value);
                    declarations.AddRange(ParseAlias(property, value, setter.Value, out List<int>? offsets));
                    declarationOffsets.AddRange(offsets ?? []);
                }
                string selectorText = style.TargetType.Value == "Label" ? "label" : "button";
                css.AppendImplicitRule(Selector.Parse(selectorText), selectorText, declarations,
                    Offset(style.TargetType), declarationOffsets, source, file);
            }

            int rootIndex = MakeNode(root, 0, isRoot: true);
            if (rootIndex != 0) throw new InvalidOperationException("Root must be the first compiled node.");
            css.ValidateRetainedDeclarations(nodes.SelectMany(node => node.InlineStyle));
            var description = new CompiledUiDescription(nodes, css.Rules, 0,
                includeSourceMap ? new CompiledSourceMap(locations) : null);
            CompiledUiCodec.Write(Stream.Null, description);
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
                    if (attribute.Value is XamlNamespaceUri or "urn:gubb") continue;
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

        private void ValidateVisualElement(XElement element, bool isRoot)
        {
            if (element.Name.Namespace != GubbNamespace) Fail(element, "Visual elements must use namespace urn:gubb.");
            string type = element.Name.LocalName;
            if (isRoot ? type != "View" : type is not ("Panel" or "Label" or "Button"))
                Fail(element, isRoot ? "The root element must be View." : "Only Panel, Label and Button visual elements are supported.");
            if (type is "Label" or "Button")
            {
                foreach (XNode child in element.Nodes())
                    if (child is not XText text || !IsFormattingWhitespace(text.Value))
                        Fail(child, $"{type} is a leaf; use its Text attribute for the caption.");
                return;
            }
            foreach (XNode child in element.Nodes())
            {
                if (child is XText text)
                {
                    if (!IsFormattingWhitespace(text.Value)) Fail(text, $"{type} accepts only formatting whitespace and visual elements.");
                }
                else if (child is XElement visual) ValidateVisualElement(visual, isRoot: false);
                else Fail(child, $"{type} accepts only visual elements and formatting whitespace.");
            }
        }

        private int MakeNode(XElement element, int depth, bool isRoot = false)
        {
            if (depth >= HtmlUiCompiler.MaximumNestingDepth) Fail(element, "Nesting exceeds 32 elements.");
            if (nodes.Count >= HtmlUiCompiler.MaximumNodes) Fail(element, "The document exceeds 512 elements.");
            string type = element.Name.LocalName;
            string kind = type switch { "View" or "Panel" => "element", "Label" => "label", "Button" => "button", _ => throw new InvalidOperationException("Unvalidated XAML element.") };
            string? id = null;
            var classes = new List<string>();
            var events = new List<CompiledEventBinding>();
            var eventOffsets = new List<int>();
            var inline = new List<CompiledStyleValue>();
            var inlineOffsets = new List<int>();
            string text = "";
            foreach (XAttribute attribute in element.Attributes())
            {
                if (IsNamespaceDeclaration(attribute)) continue;
                if (attribute.Name == XamlNamespace + "Name")
                {
                    if (string.IsNullOrWhiteSpace(attribute.Value)) Fail(attribute, "x:Name must be non-blank.");
                    if (!ids.Add(attribute.Value)) Fail(attribute, $"Duplicate x:Name '{attribute.Value}'.");
                    id = attribute.Value;
                }
                else if (attribute.Name == "Class")
                {
                    classes = attribute.Value.Split([' ', '\t', '\r', '\n', '\f'], StringSplitOptions.RemoveEmptyEntries)
                        .Distinct(StringComparer.Ordinal).ToList();
                }
                else if (attribute.Name == "Text" && kind is "label" or "button") text = attribute.Value;
                else if (attribute.Name == "Click" && kind == "button")
                {
                    if (string.IsNullOrWhiteSpace(attribute.Value)) Fail(attribute, "Button Click must name a non-blank handler.");
                    events.Add(new CompiledEventBinding("Click", attribute.Value));
                    eventOffsets.Add(Offset(attribute));
                }
                else if (StyleAliases.ContainsKey(attribute.Name.LocalName) && attribute.Name.NamespaceName.Length == 0)
                {
                    string value = CssValue(attribute.Name.LocalName, attribute.Value, attribute);
                    inline.AddRange(ParseAlias(StyleAliases[attribute.Name.LocalName], value, attribute, out List<int>? offsets));
                    inlineOffsets.AddRange(offsets ?? []);
                }
                else if (attribute.Name == "Css" && isRoot) { }
                else Fail(attribute, $"Attribute '{attribute.Name}' is not supported on {type}.");
            }
            if (kind == "label")
            {
                try { PlainLabelAdmission.ValidateText(text, "Text"); }
                catch (ArgumentException error) { Fail(element, error.Message); }
            }
            var content = kind is "label" or "button" ? new List<CompiledContent> { CompiledContent.TextRun(text) } : new List<CompiledContent>();
            int index = nodes.Count;
            nodes.Add(null!);
            if (includeSourceMap) locations.Add(Location(CompiledSourceRecordKind.Node, index, 0, Offset(element)));
            foreach (XElement child in element.Elements())
            {
                if (isRoot && child.Name == GubbNamespace + "View.Resources") continue;
                content.Add(CompiledContent.Child(MakeNode(child, depth + 1)));
            }
            nodes[index] = new CompiledNodeDefinition(kind, id, type is "View" or "Panel" ? "div" : type.ToLowerInvariant(),
                classes, inlineStyle: inline, content: content, events: events);
            if (includeSourceMap)
            {
                for (int i = 0; i < inlineOffsets.Count; i++) locations.Add(Location(CompiledSourceRecordKind.InlineDeclaration, index, i, inlineOffsets[i]));
                for (int i = 0; i < eventOffsets.Count; i++) locations.Add(Location(CompiledSourceRecordKind.EventBinding, index, i, eventOffsets[i]));
            }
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

        private XAttribute RequiredAttribute(XElement element, string name) =>
            element.Attribute(name) ?? throw Error(Offset(element), $"{element.Name.LocalName} requires {name}.");

        private void ValidatePropertyElementAttributes(XElement element, bool allowedXName, string[]? allowed = null)
        {
            foreach (XAttribute attribute in element.Attributes())
            {
                if (IsNamespaceDeclaration(attribute)) continue;
                if (allowedXName && attribute.Name == XamlNamespace + "Name") continue;
                if (attribute.Name.NamespaceName.Length == 0 && allowed?.Contains(attribute.Name.LocalName, StringComparer.Ordinal) == true) continue;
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

        private (int Line, int Column) Position(int offset)
        {
            return SourceLineMap.Position(source, offset, lineStarts);
        }

        private static int[] BuildLineStarts(string text)
            => SourceLineMap.BuildLineStarts(text);

        private static bool IsNamespaceDeclaration(XAttribute attribute) => attribute.IsNamespaceDeclaration;
        private static bool IsFormattingWhitespace(string value) => value.All(character => character is ' ' or '\t' or '\r' or '\n' or '\f');
        private static bool IsMarkupExtension(string value) => value.AsSpan().TrimStart().StartsWith("{", StringComparison.Ordinal);

        private sealed record Setter(XAttribute Property, XAttribute Value);
        private sealed record ImplicitStyle(XAttribute TargetType, IReadOnlyList<Setter> Setters);
    }
}
