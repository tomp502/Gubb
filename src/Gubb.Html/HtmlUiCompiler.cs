using System.Globalization;
using System.Text.Json;
using Gubb.Controls;
using Gubb.Compilation;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;

namespace Gubb.Html;

public sealed class HtmlCompilationException(string file, int line, int column, string message)
    : FormatException($"{file}({line},{column}): {message}")
{
    public string File { get; } = file;
    public int Line { get; } = line;
    public int Column { get; } = column;
}

public sealed record HtmlCompilationWarning(string File, int Line, int Column, string Message);

internal sealed record HtmlPartialNodeMetadata(int NodeIndex, string SourcePath, int SourceOffset,
    string CallerPath, int IncludeOffset, string IncludeSite, int PlacementRootIndex);

public sealed class HtmlCompilationResult
{
    internal HtmlCompilationResult(CompiledUiDescription description, IReadOnlyList<HtmlCompilationWarning> warnings)
    {
        Description = description;
        Warnings = Array.AsReadOnly(warnings.ToArray());
    }

    public CompiledUiDescription Description { get; }
    public IReadOnlyList<HtmlCompilationWarning> Warnings { get; }
}

/// <summary>Compiles a bounded HTML fragment and CSS subset to the existing compiled UI model.</summary>
public static class HtmlUiCompiler
{
    internal sealed record CssCatalogueEntry(string Identity, string Text);

    internal static int GetRangeInputDefaultValue(int minimum, int maximum)
    {
        long span = (long)maximum - minimum;
        return (int)((long)minimum + span / 2 + span % 2);
    }

    public static CompiledUiDescription Compile(string source, string file = "<input>", bool includeSourceMap = true)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Length > 256_000) throw new HtmlCompilationException(file, 1, 1, "Source exceeds 256,000 characters.");
        return new Parser(source, file, includeSourceMap).Parse();
    }

    public static HtmlCompilationResult CompileWithCssDeclarationRecovery(string source, string file = "<input>", bool includeSourceMap = true)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Length > 256_000) throw new HtmlCompilationException(file, 1, 1, "Source exceeds 256,000 characters.");
        var warnings = new List<HtmlCompilationWarning>();
        var description = new Parser(source, file, includeSourceMap, warningCollector: warnings).Parse();
        return new HtmlCompilationResult(description, warnings);
    }

    internal static CompiledUiDescription CompileWithCssCatalogue(string source, string documentIdentity,
        IEnumerable<CssCatalogueEntry> entries, bool includeSourceMap, Action<HtmlBindingPlan>? bindings = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(entries);
        if (documentIdentity is null || !Parser.ValidIdentity(documentIdentity)) throw new ArgumentException("Invalid logical document identity.", nameof(documentIdentity));
        if (source.Length > 256_000) throw new HtmlCompilationException(documentIdentity, 1, 1, "Source exceeds 256,000 characters.");
        var snapshot = SnapshotCatalogue(source, documentIdentity, entries);
        return new Parser(source, documentIdentity, includeSourceMap, documentIdentity, snapshot, bindings: bindings).Parse();
    }

    internal static (CompiledUiDescription Description, IReadOnlyList<RelativeCssInput> Inputs,
        IReadOnlyList<RelativeHtmlPartialInput> HtmlPartials, IReadOnlyList<HtmlPartialNodeMetadata> PartialNodes) CompileWithRelativeCss(
        string source, string htmlPath, bool includeSourceMap, Action? relativeCssReferenceObserved = null,
        IReadOnlyDictionary<string, RelativeCssDraft>? resolvedCssDrafts = null, bool requireResolvedCssDrafts = false,
        Action<IReadOnlyList<RelativeCssInput>>? relativeCssInputsReadOnFailure = null, string? projectRoot = null,
        Action<HtmlBindingPlan>? bindings = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(htmlPath);
        var cssSource = new RelativeCssSource(htmlPath, source, resolvedCssDrafts, requireResolvedCssDrafts, projectRoot);
        return CompileRelativeCss(source, cssSource, includeSourceMap, relativeCssReferenceObserved,
            relativeCssInputsReadOnFailure, allowHtmlPartials: projectRoot is not null, capturePartialNodeMetadata: projectRoot is not null, bindings: bindings);
    }

    internal static (CompiledUiDescription Description, IReadOnlyList<RelativeCssInput> Inputs, IReadOnlyList<RelativeHtmlPartialInput> HtmlPartials) CompileRelativeHtmlFile(
        string htmlPath, string label, bool includeSourceMap, string? projectRoot, Action<HtmlBindingPlan>? bindings = null)
    {
        if (!File.Exists(htmlPath)) throw new FileNotFoundException("Input file was not found.", htmlPath);
        var reader = new CssCatalogueFileReader(totalLimitMessage: RelativeCssSource.InputByteLimitMessage);
        string source = reader.Read(htmlPath, label);
        var cssSource = new RelativeCssSource(htmlPath, source, null, false, projectRoot, reader, captureProvenance: false);
        var description = new Parser(source, cssSource.HtmlPath, includeSourceMap, relativeCssSource: cssSource, bindings: bindings,
            allowHtmlPartials: true).Parse();
        return (description, cssSource.Inputs, cssSource.HtmlPartials);
    }

    private static (CompiledUiDescription Description, IReadOnlyList<RelativeCssInput> Inputs,
        IReadOnlyList<RelativeHtmlPartialInput> HtmlPartials, IReadOnlyList<HtmlPartialNodeMetadata> PartialNodes) CompileRelativeCss(
        string source, RelativeCssSource cssSource, bool includeSourceMap, Action? relativeCssReferenceObserved = null,
        Action<IReadOnlyList<RelativeCssInput>>? relativeCssInputsReadOnFailure = null, bool allowHtmlPartials = false,
        bool capturePartialNodeMetadata = false, Action<HtmlBindingPlan>? bindings = null)
    {
        try
        {
            var parser = new Parser(source, cssSource.HtmlPath, includeSourceMap, relativeCssSource: cssSource,
                relativeCssReferenceObserved: relativeCssReferenceObserved, allowHtmlPartials: allowHtmlPartials,
                capturePartialNodeMetadata: capturePartialNodeMetadata, bindings: bindings);
            CompiledUiDescription description = parser.Parse();
            return (description, cssSource.Inputs, cssSource.HtmlPartials, parser.HtmlPartialNodes);
        }
        catch
        {
            relativeCssInputsReadOnFailure?.Invoke(cssSource.Inputs);
            throw;
        }
    }

    internal static CompiledUiDescription CompileWithBindings(string source, string file, bool includeSourceMap,
        Action<HtmlBindingPlan>? bindings)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Length > 256_000) throw new HtmlCompilationException(file, 1, 1, "Source exceeds 256,000 characters.");
        return new Parser(source, file, includeSourceMap, bindings: bindings).Parse();
    }

    internal static HtmlCompilationResult CompileWithCssCatalogueAndDeclarationRecovery(string source, string documentIdentity,
        IEnumerable<CssCatalogueEntry> entries, bool includeSourceMap)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(entries);
        if (documentIdentity is null || !Parser.ValidIdentity(documentIdentity)) throw new ArgumentException("Invalid logical document identity.", nameof(documentIdentity));
        if (source.Length > 256_000) throw new HtmlCompilationException(documentIdentity, 1, 1, "Source exceeds 256,000 characters.");
        var snapshot = SnapshotCatalogue(source, documentIdentity, entries);
        var warnings = new List<HtmlCompilationWarning>();
        var description = new Parser(source, documentIdentity, includeSourceMap, documentIdentity, snapshot, warnings).Parse();
        return new HtmlCompilationResult(description, warnings);
    }

    private static Dictionary<string, string> SnapshotCatalogue(string source, string documentIdentity, IEnumerable<CssCatalogueEntry> entries)
    {
        var snapshot = new Dictionary<string, string>(StringComparer.Ordinal);
        long total = source.Length;
        foreach (var entry in entries)
        {
            if (entry is null || entry.Identity is null || entry.Text is null || !Parser.ValidIdentity(entry.Identity) || entry.Identity == documentIdentity)
                throw new ArgumentException("Invalid CSS catalogue entry.", nameof(entries));
            if (entry.Text.Length > 256_000) throw new HtmlCompilationException(entry.Identity, 1, 1, "CSS source exceeds 256,000 characters.");
            total = checked(total + entry.Text.Length);
            if (total > 1_024_000) throw new HtmlCompilationException(entry.Identity, 1, 1, "HTML and declared CSS sources exceed 1,024,000 characters.");
            if (!snapshot.TryAdd(entry.Identity, entry.Text)) throw new HtmlCompilationException(entry.Identity, 1, 1, "Duplicate CSS catalogue identity.");
            if (snapshot.Count > 32) throw new HtmlCompilationException(entry.Identity, 1, 1, "CSS catalogue exceeds 32 entries.");
        }
        return snapshot;
    }

    internal sealed record Attribute(string Value, string RawValue, int Offset, int TokenOffset, int TokenLength,
        int RawValueOffset, int RawValueLength, char QuoteCharacter, bool HasEntities, bool WasQuoted, int[]? StyleSourceOffsets,
        SourceOrigin? Owner = null);
    internal sealed record TextPart(string Value, int Offset, int Length);
    internal abstract record StyleSource;
    internal sealed record InlineStyleSource(int ContentOffset, string Text) : StyleSource;
    internal sealed record LinkedStyleSource(string Identity, int HrefOffset) : StyleSource;
    internal sealed record SourceOrigin(string Text, string File, string? Identity);
    internal sealed record HtmlPartialPlacement(string CallerPath, int IncludeOffset, string IncludeSite);

    internal sealed class Element(string name, int offset)
    {
        public string Name = name;
        public int Offset = offset;
        public int EndOffset;
        public int StartTagEndOffset;
        public int? EndTagOffset;
        public int? EndTagLength;
        public EndBoundaryKind EndBoundary;
        public int EndBoundaryOffset;
        public Dictionary<string, Attribute> Attributes = new(StringComparer.Ordinal);
        public List<object> Content = [];
        public Element? Summary;
        public Element? Legend;
        public SourceOrigin? Origin;
        public string? IncludeSite;
        public HtmlPartialPlacement? PartialPlacement;
        public bool IsHtmlPartialPlacementRoot;
    }

    internal enum EndBoundaryKind { ExplicitEndTag, OmittedEndTag, VoidElement }

    private sealed class Parser
    {
        private sealed record DropDownOptionSource(string RawText, string? Value, bool Selected);
        private sealed class CssDeclarationRejectionException(string message) : Exception(message);

        readonly string source, file;
        readonly List<HtmlCompilationWarning>? warningCollector;
        readonly string? documentIdentity;
        readonly Dictionary<string, string>? catalogue;
        readonly RelativeCssSource? relativeCssSource;
        readonly bool allowHtmlPartials;
        readonly Action<HtmlBindingPlan>? bindings;
        readonly Action? relativeCssReferenceObserved;
        const int MaxNodes = 512, MaxDepth = 32, MaxRules = 256, MaxSourceRules = 256;
        readonly List<CompiledNodeDefinition> nodes = [];
        readonly List<(int Offset, string Source, string File, string? IncludeSite)> nodeSourceOffsets = [];
        readonly List<(int NodeIndex, int Offset, string Path, HtmlPartialPlacement Placement, bool IsRoot)>? partialNodeSources;
        readonly List<CompiledStyleRule> rules = [];
        readonly List<CompiledSourceLocation>? locations;
        readonly Dictionary<string, (RgbaColor From, RgbaColor To)> keyframes = new(StringComparer.Ordinal);
        readonly Dictionary<CompiledStyleValue, AnimationUse> animationUses = new(ReferenceEqualityComparer.Instance);
        readonly Dictionary<string, int[]> sourceLineStarts = new(ReferenceEqualityComparer.Instance);
        readonly HashSet<Element> authoredMenuElements = new(ReferenceEqualityComparer.Instance);
        readonly HashSet<Element> authoredMenuBars = new(ReferenceEqualityComparer.Instance);
        readonly HashSet<Element> authoredMenuTopItems = new(ReferenceEqualityComparer.Instance);
        readonly Dictionary<Element, AuthoredMenuModel> authoredMenuHeaders = new(ReferenceEqualityComparer.Instance);

        private sealed record TreeViewNode(string key, string text, bool expanded, TreeViewNode[] children);
        private sealed record TreeViewModel(TreeViewNode[] nodes, string? selected);
        private sealed record ListBoxModel(string[] items, int? selectedIndex);
        private sealed record AnimationUse(AnimationRequest? Request, string File, int Line, int Column);
        private sealed record AnimationRequest(string Name, double DurationSeconds, TransitionEasing Easing);

        string activeSource;
        string activeFile;
        string? activeIdentity;
        readonly HashSet<string> activeImports = new(StringComparer.Ordinal);
        readonly List<string> importChain = [];
        int importOccurrences, linkedStyleOccurrences, importedDepth, expandedCssUnits;
        int sourceRuleCount;
        int mediaCount;
        int autofocusCount;
        int fileBrowserCount;
        (string File, string Source, int Offset, string? IncludeSite)? duplicateFileBrowserLocation;
        int? activeInlineAttributeOffset;
        int[]? activeInlineSourceOffsets;
        int activeInlineRawLength;
        string? activeIncludeSite;
        Dictionary<string, Element>? htmlPartialTemplates;
        internal IReadOnlyList<HtmlPartialNodeMetadata> HtmlPartialNodes { get; private set; } = Array.Empty<HtmlPartialNodeMetadata>();

        public Parser(string source, string file, bool includeMap, string? documentIdentity = null, Dictionary<string, string>? catalogue = null, List<HtmlCompilationWarning>? warningCollector = null, RelativeCssSource? relativeCssSource = null, Action? relativeCssReferenceObserved = null, bool allowHtmlPartials = false, bool capturePartialNodeMetadata = false, Action<HtmlBindingPlan>? bindings = null)
        {
            this.source = source; this.file = file; locations = includeMap ? [] : null;
            this.documentIdentity = documentIdentity; this.catalogue = catalogue;
            this.relativeCssSource = relativeCssSource;
            this.allowHtmlPartials = allowHtmlPartials;
            this.bindings = bindings;
            if (capturePartialNodeMetadata) partialNodeSources = [];
            this.relativeCssReferenceObserved = relativeCssReferenceObserved;
            this.warningCollector = warningCollector;
            activeSource = source; activeFile = documentIdentity ?? file; activeIdentity = documentIdentity;
        }

        internal static bool ValidIdentity(string value)
        {
            if (value.Length is < 1 or > 256 || value[0] == '/' || value[^1] == '/') return false;
            foreach (var segment in value.Split('/'))
            {
                if (segment.Length == 0 || segment is "." or "..") return false;
                foreach (char c in segment) if (!(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '.' or '-')) return false;
            }
            return true;
        }

        public CompiledUiDescription Parse()
        {
            var document = new OwnedHtmlFragmentParser(
                source,
                (offset, message) => throw Error(offset, $"HTML parse error: {message}"),
                (offset, message) => Fail(offset, message)).Parse();
            if (document.Root is not null && source.Contains("data-gubb-include", StringComparison.OrdinalIgnoreCase) &&
                FindFirstHtmlPartial(document.Root) is Element firstHtmlPartial)
            {
                if (!allowHtmlPartials)
                    Fail(firstHtmlPartial.Attributes["data-gubb-include"].Offset,
                        "HTML partials require relative project-root compilation.");
                ExpandHtmlPartials(document.Root);
            }
            if (relativeCssSource is not null && document.Styles.Any(style => style is LinkedStyleSource))
                relativeCssReferenceObserved?.Invoke();
            long topLevelCssUnits = 0;
            foreach (InlineStyleSource style in document.Styles.OfType<InlineStyleSource>()) topLevelCssUnits += style.Text.Length;
            if (topLevelCssUnits > 2_048_000)
            {
                long accumulatedCssUnits = 0;
                foreach (InlineStyleSource style in document.Styles.OfType<InlineStyleSource>())
                {
                    accumulatedCssUnits += style.Text.Length;
                    if (accumulatedCssUnits > 2_048_000) Fail(style.ContentOffset, "Expanded CSS exceeds 2,048,000 characters.");
                }
            }
            expandedCssUnits = (int)topLevelCssUnits;
            foreach (StyleSource style in document.Styles)
            {
                if (style is LinkedStyleSource linkedStyle) ParseLinkedStyle(linkedStyle);
                else ParseStyle((InlineStyleSource)style);
            }
            ResolveRuleAnimations();
            if (document.Root is null) throw Error(0, "The root element must be div.");
            HtmlBindingPlan? bindingPlan = CreateBindingPlan(document.Root);
            ValidateTableStructure(document.Root);
            PrepareAuthoredMenu(document.Root);
            var rootIndex = MakeNode(document.Root, 0);
            if (rootIndex != 0) throw new InvalidOperationException("Root must be the first compiled node.");
            if (partialNodeSources is { Count: > 0 })
            {
                var placementRoots = partialNodeSources.Where(item => item.IsRoot)
                    .ToDictionary(item => item.Placement, item => item.NodeIndex);
                HtmlPartialNodes = Array.AsReadOnly(partialNodeSources.Select(item => new HtmlPartialNodeMetadata(
                    item.NodeIndex, item.Path, item.Offset, item.Placement.CallerPath, item.Placement.IncludeOffset,
                    item.Placement.IncludeSite, placementRoots[item.Placement])).ToArray());
            }
            ValidateScrollBarTargets(rootIndex);
            if (duplicateFileBrowserLocation is { } duplicateFileBrowser)
            {
                string message = "An authored form can contain at most one FileBrowser.";
                if (duplicateFileBrowser.IncludeSite is { } includeSite) message += $" ({includeSite})";
                throw SourceError(duplicateFileBrowser.File, duplicateFileBrowser.Source, duplicateFileBrowser.Offset, message);
            }
            var retainedDeclarations = nodes.SelectMany(node => node.InlineStyle)
                .Concat(rules.SelectMany(rule => rule.Declarations))
                .Where(declaration => declaration.DeclarationKind != CompiledStyleDeclarationKind.Typed).ToArray();
            if (retainedDeclarations.Length > 4_096) Fail(0, "The document exceeds 4,096 retained custom or deferred CSS declarations.");
            if (retainedDeclarations.Where(declaration => declaration.DeclarationKind == CompiledStyleDeclarationKind.CustomProperty)
                .Select(declaration => declaration.Key).Distinct(StringComparer.Ordinal).Take(257).Count() > 256)
                Fail(0, "The document exceeds 256 distinct custom property names.");
            var compiled = new CompiledUiDescription(nodes, rules, 0, locations is null ? null : new CompiledSourceMap(locations));
            if (bindingPlan is not null) bindings?.Invoke(bindingPlan);
            return compiled;
        }

        HtmlBindingPlan? CreateBindingPlan(Element root)
        {
            if (!CouldContainBindingDeclarations(source) && !source.Contains("data-gubb-include", StringComparison.OrdinalIgnoreCase))
                return null;
            (Element Element, Attribute Attribute)? firstBinding = null;
            void Inspect(Element element, bool inBoundary)
            {
                if (element.IsHtmlPartialPlacementRoot)
                {
                    if (inBoundary && element.Attributes.TryGetValue("data-gubb-bind-model", out Attribute? scopedSelector))
                        FailAtAttribute(element, scopedSelector, "An opted-in HTML partial must be a direct child scope of the named form.");
                    return;
                }
                if (element.Attributes.TryGetValue("data-gubb-bind-model", out Attribute? selectorOutsideInclude))
                    FailAtAttribute(element, selectorOutsideInclude, "data-gubb-bind-model is only valid on an HTML partial include.");
                bool boundary = inBoundary || element.Attributes.ContainsKey("data-gubb-instance") || element.IsHtmlPartialPlacementRoot || element.PartialPlacement is not null;
                foreach (var pair in element.Attributes.Where(pair => pair.Key is "data-gubb-bind-text" or "data-gubb-bind-value" or "data-gubb-bind-checked" or "data-gubb-bind-mode"))
                {
                    firstBinding ??= (element, pair.Value);
                    if (element == root) FailAt(element, pair.Value.Offset, "Binding declarations are only valid on descendants of the named form root.");
                    if (boundary) FailAt(element, pair.Value.Offset, "HTML bindings cannot cross a UiInstance or HTML partial boundary.");
                }
                if (element != root && element.Attributes.TryGetValue("data-gubb-model", out Attribute? nestedModel))
                    FailAt(element, nestedModel.Offset, "data-gubb-model is only valid on the named form root.");
                foreach (Element child in element.Content.OfType<Element>()) Inspect(child, boundary);
                if (element.Summary is not null) Inspect(element.Summary, boundary);
                if (element.Legend is not null) Inspect(element.Legend, boundary);
            }
            Inspect(root, false);
            if (firstBinding is null)
                foreach (Element placement in DescendantsAndAuxiliary(root).Where(element => element.IsHtmlPartialPlacementRoot))
                    if (placement.Attributes.TryGetValue("data-gubb-bind-model", out Attribute? selector))
                    { firstBinding = (placement, selector); break; }
            if (!root.Attributes.TryGetValue("data-gubb-model", out Attribute? modelAttribute))
            {
                if (firstBinding is { } first) FailAtAttribute(first.Element, first.Attribute, "HTML binding declarations require data-gubb-model on the form root.");
                return null;
            }
            if (string.IsNullOrWhiteSpace(GetNullable(root, "id")))
                FailAt(root, modelAttribute.Offset, "data-gubb-model is only valid on a named form root.");
            string modelType = modelAttribute.Value;
            if (!ValidQualifiedType(modelType)) FailAt(root, modelAttribute.Offset, "data-gubb-model must be a qualified C# model type.");
            List<HtmlBindingPlan.Declaration> ParseTargets(IEnumerable<Element> targets)
            {
                var parsed = new List<HtmlBindingPlan.Declaration>();
                foreach (Element element in targets)
                {
                    var bindingAttributes = element.Attributes.Where(pair => pair.Key is "data-gubb-bind-text" or "data-gubb-bind-value" or "data-gubb-bind-checked").ToArray();
                    if (bindingAttributes.Length == 0)
                    {
                        if (element.Attributes.TryGetValue("data-gubb-bind-mode", out Attribute? orphan)) FailAt(element, orphan.Offset, "data-gubb-bind-mode requires a binding declaration.");
                        continue;
                    }
                    if (element.Attributes.ContainsKey("data-gubb-bind-mode") && bindingAttributes.Length != 1)
                        FailAt(element, element.Attributes["data-gubb-bind-mode"].Offset, "A binding mode applies to exactly one binding declaration.");
                    if (bindingAttributes.Length > 1) FailAt(element, bindingAttributes[1].Value.Offset, "A target can declare only one binding.");
                    var (name, attribute) = bindingAttributes[0];
                    if (!element.Attributes.TryGetValue("id", out Attribute? idAttribute) || string.IsNullOrWhiteSpace(idAttribute.Value))
                        FailAt(element, attribute.Offset, "A bound target requires a non-blank id.");
                    string mode = element.Attributes.TryGetValue("data-gubb-bind-mode", out Attribute? modeAttribute) ? modeAttribute.Value : "one-way";
                    if (mode is not ("one-way" or "two-way")) FailAt(element, modeAttribute!.Offset, "data-gubb-bind-mode must be exactly \"one-way\" or \"two-way\".");
                    if (!ValidIdentifier(attribute.Value)) FailAt(element, attribute.Offset, "A binding value must be a single C# property identifier.");
                    string kind = element.Name switch
                    {
                        "label" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" when name == "data-gubb-bind-text" => "label",
                        "input" when Get(element, "type", "").Equals("text", StringComparison.OrdinalIgnoreCase) && name == "data-gubb-bind-value" => "textbox",
                        "input" when Get(element, "type", "").Equals("password", StringComparison.OrdinalIgnoreCase) && name == "data-gubb-bind-value" => "textbox",
                        "input" when Get(element, "type", "").Equals("checkbox", StringComparison.OrdinalIgnoreCase) && name == "data-gubb-bind-checked" => "checkbox",
                        "input" when Get(element, "type", "").Equals("range", StringComparison.OrdinalIgnoreCase) && name == "data-gubb-bind-value" => "slider",
                        "textarea" when name == "data-gubb-bind-value" => "textarea",
                        "div" when element.Attributes.TryGetValue("data-gubb-datepicker", out Attribute? marker) && marker.Value == "true" && name == "data-gubb-bind-value" => "datepicker",
                        _ => ""
                    };
                    if (kind.Length == 0) FailAt(element, attribute.Offset, "The binding declaration is unsupported for this element or binding kind.");
                    if (kind == "label" && mode != "one-way") FailAt(element, modeAttribute?.Offset ?? attribute.Offset, "Label and heading text bindings are one-way.");
                    if (kind == "label" && element.Content.Any(part => part is not TextPart)) FailAt(element, attribute.Offset, "Bound Label and heading text must be authored as literal text only.");
                    var (line, column) = SourcePosition(element, attribute.Offset);
                    parsed.Add(new(idAttribute!.Value, kind, attribute.Value, mode, SourceFile(element), line, column));
                }
                return parsed;
            }
            var declarations = ParseTargets(DescendantsAndAuxiliary(root).Skip(1).Where(element => element.PartialPlacement is null));
            var partials = new List<HtmlBindingPlan.Partial>();
            foreach (Element placement in DescendantsAndAuxiliary(root).Where(element => element.IsHtmlPartialPlacementRoot &&
                element.Attributes.ContainsKey("data-gubb-bind-model")))
            {
                Attribute selector = placement.Attributes["data-gubb-bind-model"];
                if (!ValidIdentifier(selector.Value)) FailAtAttribute(placement, selector, "data-gubb-bind-model must name one parent model property.");
                if (!placement.Attributes.TryGetValue("data-gubb-model", out Attribute? childModel))
                    FailAtAttribute(placement, selector, "An opted-in partial must declare data-gubb-model on its root.");
                if (!ValidQualifiedType(childModel!.Value)) FailAt(placement, childModel.Offset, "The partial root data-gubb-model must be a qualified C# model type.");
                Element[] localTargets = DescendantsAndAuxiliary(placement).Skip(1).ToArray();
                foreach (Element element in localTargets)
                {
                    if (element.Attributes.TryGetValue("data-gubb-instance", out Attribute? nestedScope))
                        FailAt(element, nestedScope.Offset, "An opted-in HTML partial cannot contain a nested UiInstance scope.");
                    if (element.Attributes.TryGetValue("data-gubb-model", out Attribute? nestedModel))
                        FailAt(element, nestedModel.Offset, "data-gubb-model is only valid on the opted-in partial root.");
                    if (element.Attributes.TryGetValue("data-gubb-bind-model", out Attribute? nestedSelector))
                        FailAtAttribute(element, nestedSelector, "data-gubb-bind-model is only valid on an HTML partial include.");
                }
                List<HtmlBindingPlan.Declaration> localDeclarations = ParseTargets(localTargets);
                var (partialModelLine, partialModelColumn) = SourcePosition(placement, childModel.Offset);
                var (selectorLine, selectorColumn) = SourcePosition(selector);
                partials.Add(new(GetNullable(placement, "id")!, selector.Value, childModel.Value, SourceFile(placement), partialModelLine, partialModelColumn,
                    selector.Owner?.File ?? file, selectorLine, selectorColumn, localDeclarations));
            }
            var (modelLine, modelColumn) = SourcePosition(root, modelAttribute.Offset);
            return new HtmlBindingPlan(GetNullable(root, "id")!, modelType, SourceFile(root), modelLine, modelColumn, declarations, partials);
        }

        static bool CouldContainBindingDeclarations(string text)
        {
            int offset = 0;
            while ((offset = text.IndexOf("data-gubb-", offset, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                ReadOnlySpan<char> candidate = text.AsSpan(offset);
                if (HasAttributeName(candidate, "data-gubb-model") || HasAttributeName(candidate, "data-gubb-bind-text") ||
                    HasAttributeName(candidate, "data-gubb-bind-value") || HasAttributeName(candidate, "data-gubb-bind-checked") ||
                    HasAttributeName(candidate, "data-gubb-bind-mode")) return true;
                offset += "data-gubb-".Length;
            }
            return false;
        }

        static bool HasAttributeName(ReadOnlySpan<char> candidate, string name)
        {
            if (!candidate.StartsWith(name, StringComparison.OrdinalIgnoreCase)) return false;
            if (candidate.Length == name.Length) return true;
            char next = candidate[name.Length];
            return next is '=' or ' ' or '\t' or '\r' or '\n' or '\f' or '/' or '>';
        }

        static bool ValidIdentifier(string value) => value.Length > 0 && IdentifierStart(value[0]) && value.Skip(1).All(IdentifierPart);
        static bool IdentifierStart(char c) => c == '_' || char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.UppercaseLetter or System.Globalization.UnicodeCategory.LowercaseLetter or System.Globalization.UnicodeCategory.TitlecaseLetter or System.Globalization.UnicodeCategory.ModifierLetter or System.Globalization.UnicodeCategory.OtherLetter or System.Globalization.UnicodeCategory.LetterNumber;
        static bool IdentifierPart(char c) => IdentifierStart(c) || char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.NonSpacingMark or System.Globalization.UnicodeCategory.SpacingCombiningMark or System.Globalization.UnicodeCategory.DecimalDigitNumber or System.Globalization.UnicodeCategory.ConnectorPunctuation or System.Globalization.UnicodeCategory.Format;
        static bool ValidQualifiedType(string value)
        {
            string candidate = value.StartsWith("global::", StringComparison.Ordinal) ? value[8..] : value;
            string[] parts = candidate.Split('.');
            return parts.Length > 0 && parts.All(ValidIdentifier);
        }
        string SourceFile(Element element) => element.Origin?.File ?? file;
        void FailAtAttribute(Element element, Attribute attribute, string message)
        {
            string text = attribute.Owner?.Text ?? element.Origin?.Text ?? source;
            (int line, int column) = SourcePosition(text, attribute.Offset);
            throw new HtmlCompilationException(attribute.Owner?.File ?? SourceFile(element), line, column, message);
        }
        void FailAt(Element element, int offset, string message)
        {
            string text = element.Origin?.Text ?? source;
            (int line, int column) = SourcePosition(text, offset);
            throw new HtmlCompilationException(SourceFile(element), line, column, message);
        }
        (int Line, int Column) SourcePosition(Element element, int offset)
        {
            string text = element.Origin?.Text ?? source;
            return SourcePosition(text, offset);
        }
        (int Line, int Column) SourcePosition(Attribute attribute) =>
            SourcePosition(attribute.Owner?.Text ?? source, attribute.Offset);
        (int Line, int Column) SourcePosition(string text, int offset)
        {
            if (!sourceLineStarts.TryGetValue(text, out int[]? starts))
            {
                var values = new List<int> { 0 };
                for (int i = 0; i < text.Length; i++) if (text[i] == '\n') values.Add(i + 1);
                starts = values.ToArray();
                sourceLineStarts.Add(text, starts);
            }
            int safe = Math.Clamp(offset, 0, text.Length), found = Array.BinarySearch(starts, safe);
            int lineIndex = found >= 0 ? found : ~found - 1;
            return (lineIndex + 1, safe - starts[lineIndex] + 1);
        }

        static bool ContainsHtmlPartial(Element element) => element.Attributes.ContainsKey("data-gubb-include") ||
            element.Content.OfType<Element>().Any(ContainsHtmlPartial) ||
            element.Summary is not null && ContainsHtmlPartial(element.Summary) ||
            element.Legend is not null && ContainsHtmlPartial(element.Legend);

        static IEnumerable<Element> Descendants(Element parent)
        {
            yield return parent;
            foreach (Element child in parent.Content.OfType<Element>())
                foreach (Element descendant in Descendants(child)) yield return descendant;
        }

        static Element? FindFirstHtmlPartial(Element element)
        {
            if (element.Attributes.ContainsKey("data-gubb-include")) return element;
            foreach (Element child in element.Content.OfType<Element>())
                if (FindFirstHtmlPartial(child) is Element found) return found;
            if (element.Summary is not null && FindFirstHtmlPartial(element.Summary) is Element summary) return summary;
            if (element.Legend is not null && FindFirstHtmlPartial(element.Legend) is Element legend) return legend;
            return null;
        }

        void ExpandHtmlPartials(Element root)
        {
            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            var usedInstanceIds = new HashSet<string>(DescendantsAndAuxiliary(root)
                .Where(element => element.Attributes.ContainsKey("data-gubb-instance"))
                .Select(element => GetNullable(element, "id"))
                .OfType<string>(), StringComparer.Ordinal);
            int expandedElements = CountElements(root);
            if (root.Attributes.ContainsKey("data-gubb-include"))
                Fail(root.Attributes["data-gubb-include"].Offset, "An HTML partial reference cannot replace the form root.");
            ExpandChildren(root, 0);

            void ExpandChildren(Element parent, int parentDepth)
            {
                for (int i = 0; i < parent.Content.Count; i++)
                {
                    if (parent.Content[i] is not Element child) continue;
                    int childDepth = parentDepth + 1;
                    if (child.Attributes.ContainsKey("data-gubb-include")) parent.Content[i] = ExpandReference(child, childDepth);
                    else ExpandChildren(child, childDepth);
                }
                if (parent.Summary is Element summary)
                {
                    if (ContainsHtmlPartial(summary))
                        Fail(FindFirstHtmlPartial(summary)!.Offset, "HTML partial references cannot appear inside a <summary> element.");
                }
                if (parent.Legend is Element legend)
                {
                    if (ContainsHtmlPartial(legend))
                        Fail(FindFirstHtmlPartial(legend)!.Offset, "HTML partial references cannot appear inside a <legend> element.");
                }
            }

            Element ExpandReference(Element reference, int depth)
            {
                if (ReferenceEquals(reference, root) || reference.Name != "div" || !reference.Attributes.ContainsKey("id") ||
                    reference.Attributes.Keys.Any(name => name is not ("id" or "data-gubb-include" or "data-gubb-bind-model")))
                    Fail(reference.Offset, "An HTML partial reference must be a nested div with only id, data-gubb-include and optional data-gubb-bind-model attributes.");
                string id = reference.Attributes["id"].Value;
                if (string.IsNullOrWhiteSpace(id) || !seenIds.Add(id))
                    Fail(reference.Attributes["id"].Offset, "Each HTML partial placement requires a unique non-blank id.");
                string requested = reference.Attributes["data-gubb-include"].Value;
                if (reference.Attributes["data-gubb-include"].HasEntities || requested.Length == 0 || requested.Contains('\\') || requested.StartsWith('/') ||
                    requested.Contains(':') || requested.Contains('?') || requested.Contains('#') ||
                    requested.Split('/').Any(segment => segment.Length == 0) || !requested.EndsWith(".html", StringComparison.Ordinal))
                    Fail(reference.Attributes["data-gubb-include"].Offset, "data-gubb-include must be a literal relative .html path using forward slashes.");
                if (reference.Content.Any(part => part is not TextPart text || !IsHtmlWhitespaceOnly(text.Value)))
                    Fail(reference.Offset, "An HTML partial reference accepts ASCII formatting whitespace only.");

                RelativeHtmlPartialInput input;
                try { input = relativeCssSource!.ReadHtmlPartialReference(file, requested); }
                catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException)
                { Fail(reference.Attributes["data-gubb-include"].Offset, error.Message); throw; }
                if (htmlPartialTemplates is null || !htmlPartialTemplates.TryGetValue(input.Identity, out Element? template))
                {
                    OwnedHtmlFragmentParser.Result parsed;
                    try
                    {
                        parsed = new OwnedHtmlFragmentParser(input.Text,
                            (offset, message) => throw SourceError(input.Path, input.Text, offset, $"HTML parse error: {message}"),
                            (offset, message) => throw SourceError(input.Path, input.Text, offset, message),
                            allowEnvelope: false).Parse();
                    }
                    catch (HtmlCompilationException error)
                    { Fail(reference.Attributes["data-gubb-include"].Offset, $"HTML partial '{requested}' at {error.File}({error.Line},{error.Column}): {error.Message}"); throw; }
                    if (parsed.Styles.Count != 0)
                        Fail(reference.Attributes["data-gubb-include"].Offset, $"HTML partial '{requested}' cannot contain style blocks or linked stylesheets.");
                    template = parsed.Root!;
                    template.Origin = new(input.Text, input.Path, input.Identity);
                    if (template.Name != "div" || template.Attributes.Keys.Any(name => name is not ("class" or "style" or "data-gubb-model")))
                        Fail(reference.Attributes["data-gubb-include"].Offset, $"HTML partial '{requested}' must have one generic id-less div root with only class, style and optional data-gubb-model attributes.");
                    if (DescendantsAndAuxiliary(template).Any(element => element.Attributes.ContainsKey("data-gubb-include")))
                        Fail(reference.Attributes["data-gubb-include"].Offset, $"HTML partial '{requested}' cannot contain nested partial references.");
                    if (DescendantsAndAuxiliary(template).Any(element => element.Name == "input" &&
                        element.Attributes.TryGetValue("type", out Attribute? type) && type.Value.Equals("radio", StringComparison.OrdinalIgnoreCase)))
                        Fail(reference.Attributes["data-gubb-include"].Offset, $"HTML partial '{requested}' cannot contain radio inputs.");
                    if (DescendantsAndAuxiliary(template).FirstOrDefault(element => element.Attributes.ContainsKey("data-gubb-menubar")) is Element partialMenuBar)
                    {
                        (int placementLine, int placementColumn) = SourcePosition(source, reference.Offset);
                        throw SourceError(input.Path, input.Text, partialMenuBar.Attributes["data-gubb-menubar"].Offset,
                            $"An authored menu bar must be the single direct-child ul of the form root (included from {file}({placementLine},{placementColumn})).");
                    }
                    (htmlPartialTemplates ??= new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal))
                        .Add(input.Identity, template);
                }
                (int includeLine, int includeColumn) = SourcePosition(source, reference.Offset);
                string site = $"included from {file}({includeLine},{includeColumn})";
                if (!usedInstanceIds.Add(id))
                    Fail(reference.Attributes["id"].Offset, $"HTML partial placement id '{id}' duplicates an authored instance id.");
                foreach (Element boundary in DescendantsAndAuxiliary(template).Where(element => element.Attributes.ContainsKey("data-gubb-instance")))
                {
                    string? boundaryId = GetNullable(boundary, "id");
                    if (boundaryId is null) continue;
                    if (!usedInstanceIds.Add(boundaryId))
                    {
                        throw SourceError(input.Path, input.Text, boundary.Offset,
                            $"Duplicate named instance id '{boundaryId}' in HTML partial '{requested}' (included from {file}({includeLine},{includeColumn})).");
                    }
                }
                int templateElements = CountElements(template), templateDepth = MaximumDepth(template);
                if ((long)expandedElements + templateElements - 1 > MaxNodes)
                    Fail(reference.Offset, "Expanded HTML partial placements exceed 512 elements.");
                if (depth + templateDepth >= MaxDepth)
                    Fail(reference.Offset, "Expanded HTML partial placement nesting exceeds 32 elements.");
                expandedElements += templateElements - 1;
                var placement = new HtmlPartialPlacement(file, reference.Attributes["data-gubb-include"].Offset, site);
                Element expanded = CloneElement(template, site, template.Origin, placement, placementRoot: placement is not null);
                Attribute callerId = reference.Attributes["id"];
                expanded.Attributes["id"] = callerId with { Offset = expanded.Offset, TokenOffset = expanded.Offset, RawValueOffset = expanded.Offset };
                if (reference.Attributes.TryGetValue("data-gubb-bind-model", out Attribute? bindModel))
                    expanded.Attributes["data-gubb-bind-model"] = bindModel with { Owner = new(source, file, null) };
                expanded.Attributes["data-gubb-instance"] = new("true", "true", expanded.Offset, expanded.Offset, 0,
                    expanded.Offset, 0, '\0', false, false, null);
                return expanded;
            }
        }

        static IEnumerable<Element> DescendantsAndAuxiliary(Element parent)
        {
            yield return parent;
            foreach (Element child in parent.Content.OfType<Element>())
                foreach (Element descendant in DescendantsAndAuxiliary(child)) yield return descendant;
            if (parent.Summary is Element summary)
                foreach (Element descendant in DescendantsAndAuxiliary(summary)) yield return descendant;
            if (parent.Legend is Element legend)
                foreach (Element descendant in DescendantsAndAuxiliary(legend)) yield return descendant;
        }

        static int CountElements(Element element) => 1 + element.Content.OfType<Element>().Sum(CountElements) +
            (element.Summary is null ? 0 : CountElements(element.Summary)) + (element.Legend is null ? 0 : CountElements(element.Legend));

        static int MaximumDepth(Element element) => Math.Max(0, Math.Max(
            element.Content.OfType<Element>().Select(child => 1 + MaximumDepth(child)).DefaultIfEmpty(0).Max(),
            Math.Max(element.Summary is null ? 0 : 1 + MaximumDepth(element.Summary), element.Legend is null ? 0 : 1 + MaximumDepth(element.Legend))));

        HtmlCompilationException SourceError(string sourceFile, string text, int offset, string message)
        {
            (int line, int column) = SourcePosition(text, offset);
            return new(sourceFile, line, column, message);
        }

        static Element CloneElement(Element source, string includeSite, SourceOrigin? inheritedOrigin,
            HtmlPartialPlacement? placement = null, bool placementRoot = false)
        {
            var clone = new Element(source.Name, source.Offset)
            {
                EndOffset = source.EndOffset, StartTagEndOffset = source.StartTagEndOffset,
                EndTagOffset = source.EndTagOffset, EndTagLength = source.EndTagLength,
                EndBoundary = source.EndBoundary, EndBoundaryOffset = source.EndBoundaryOffset,
                Origin = source.Origin ?? inheritedOrigin, IncludeSite = includeSite,
                PartialPlacement = placement ?? source.PartialPlacement,
                IsHtmlPartialPlacementRoot = placementRoot || source.IsHtmlPartialPlacementRoot
            };
            foreach (var pair in source.Attributes) clone.Attributes.Add(pair.Key, pair.Value);
            foreach (object part in source.Content)
                clone.Content.Add(part is Element child ? CloneElement(child, includeSite, clone.Origin, clone.PartialPlacement) : part);
            if (source.Summary is not null) clone.Summary = CloneElement(source.Summary, includeSite, clone.Origin, clone.PartialPlacement);
            if (source.Legend is not null) clone.Legend = CloneElement(source.Legend, includeSite, clone.Origin, clone.PartialPlacement);
            return clone;
        }

        void PrepareAuthoredMenu(Element root)
        {
            Element[] marked = Descendants(root).Where(element => element.Attributes.ContainsKey("data-gubb-menubar")).ToArray();
            if (marked.Length == 0) return;
            if (marked.Length != 1 || marked[0].Name != "ul" || !root.Content.OfType<Element>().Any(child => ReferenceEquals(child, marked[0])))
                Fail(marked[0].Attributes["data-gubb-menubar"].Offset, "An authored menu bar must be the single direct-child ul of the form root.");
            Element bar = marked[0];
            var marker = bar.Attributes["data-gubb-menubar"];
            if (marker.Value != "true") Fail(marker.Offset, "data-gubb-menubar must be exactly \"true\".");
            EnsureAttributes(bar, "id", "class", "style", "data-gubb-menubar", "role", "aria-label", "aria-labelledby");
            CheckRole(bar, "menubar");
            string? barLabel = GetNullable(bar, "aria-label");
            string? barLabelledBy = GetNullable(bar, "aria-labelledby");
            if (barLabel is not null && string.IsNullOrWhiteSpace(barLabel)) Fail(bar.Attributes["aria-label"].Offset, "aria-label must be non-blank.");
            Element[] topItems = MenuElements(bar, "li");
            ValidateListContent(bar);
            if (topItems.Length == 0) Fail(bar.Offset, "An authored menu bar requires at least one top-level menu.");
            authoredMenuBars.Add(bar);
            authoredMenuElements.Add(bar);
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (Element topItem in topItems)
            {
                authoredMenuTopItems.Add(topItem);
                authoredMenuElements.Add(topItem);
                EnsureAttributes(topItem, "id", "class", "style", "role");
                CheckRole(topItem, "none");
                Element[] children = MenuElements(topItem);
                if (children.Length != 2 || children[0].Name != "button" || children[1].Name != "ul")
                    Fail(topItem.Offset, "A menu header li must contain one header button followed by one popup ul.");
                Element header = children[0], popup = children[1];
                EnsureAttributes(header, "id", "class", "style", "disabled", "tabindex", "type", "role", "aria-haspopup", "aria-expanded");
                CheckAttributeValue(header, "type", "button");
                EnsureAttributes(popup, "role", "aria-labelledby", "aria-label", "hidden");
                string id = GetNullable(header, "id") ?? string.Empty;
                if (string.IsNullOrWhiteSpace(id) || !ids.Add(id)) Fail(header.Offset, "Each menu header button requires a unique non-blank id.");
                CheckRole(header, "menuitem");
                CheckAttributeValue(header, "aria-haspopup", "menu");
                CheckAttributeValue(header, "aria-expanded", "false");
                if (GetNullable(header, "onclick") is not null) Fail(header.Attributes["onclick"].Offset, "A menu header cannot declare onclick.");
                string? label = MenuButtonLabel(header);
                CheckRole(popup, "menu");
                if (GetNullable(popup, "aria-labelledby") is string labelledBy && labelledBy != id)
                    Fail(popup.Attributes["aria-labelledby"].Offset, "A menu popup aria-labelledby must match its header button id.");
                if (GetNullable(popup, "aria-label") is string popupLabel && string.IsNullOrWhiteSpace(popupLabel))
                    Fail(popup.Attributes["aria-label"].Offset, "A popup aria-label must be non-blank.");
                authoredMenuElements.Add(header);
                authoredMenuElements.Add(popup);
                AddMenuElements(popup);
                ValidateListContent(popup);
                var items = ParseMenuItems(popup, id, allowSubmenu: true);
                authoredMenuHeaders.Add(header, new AuthoredMenuModel(
                    [new AuthoredMenuHeader(id, label, items, GetNullable(popup, "aria-label"), popup.Attributes.ContainsKey("hidden"))],
                    barLabel, barLabelledBy));
            }
            if (barLabelledBy is not null && !ids.Contains(barLabelledBy))
                Fail(bar.Attributes["aria-labelledby"].Offset, "aria-labelledby must match a header button id.");

            IReadOnlyList<AuthoredMenuItem> ParseMenuItems(Element list, string headerId, bool allowSubmenu)
            {
                var parsed = new List<AuthoredMenuItem>();
                foreach (Element row in MenuElements(list, "li"))
                {
                    string? role = GetNullable(row, "role");
                    if (role == "separator")
                    {
                        EnsureAttributes(row, "role");
                        if (MenuElements(row).Length != 0 || row.Content.OfType<TextPart>().Any(text => !IsHtmlWhitespaceOnly(text.Value)))
                            Fail(row.Offset, "A menu separator li must be empty.");
                        authoredMenuElements.Add(row);
                        parsed.Add(new AuthoredMenuSeparator());
                        continue;
                    }
                    CheckRole(row, "none");
                    EnsureAttributes(row, "role");
                    if (row.Content.OfType<TextPart>().Any(text => !IsHtmlWhitespaceOnly(text.Value)))
                        Fail(row.Offset, "A menu row accepts only ASCII formatting whitespace outside its button.");
                    Element[] rowChildren = MenuElements(row);
                    if (rowChildren.Length is 1 or 2 && rowChildren[0].Name == "button")
                    {
                        Element button = rowChildren[0];
                        CheckRole(button, "menuitem");
                        if (button.Attributes.TryGetValue("data-gubb-command", out var commandAttribute))
                        {
                            EnsureAttributes(button, "type", "role", "data-gubb-command");
                            CheckAttributeValue(button, "type", "button");
                            if (rowChildren.Length != 1) Fail(row.Offset, "A command row cannot also contain a submenu list.");
                            if (button.Attributes.Keys.Any(key => key is "aria-haspopup" or "aria-expanded"))
                                Fail(button.Offset, "A command button cannot be a submenu trigger.");
                            string command = commandAttribute.Value;
                            if (!AuthoredMenuModel.IsValidCommandKey(command)) Fail(commandAttribute.Offset, "data-gubb-command must be 1–64 ASCII letters, digits, dots, underscores or hyphens.");
                            parsed.Add(new AuthoredMenuAction(MenuButtonLabel(button), command));
                        }
                        else
                        {
                            EnsureAttributes(button, "type", "role", "aria-haspopup", "aria-expanded");
                            CheckAttributeValue(button, "type", "button");
                            if (rowChildren.Length == 1) Fail(button.Offset, "A menu leaf button requires data-gubb-command.");
                            if (rowChildren.Length != 2 || rowChildren[1].Name != "ul")
                                Fail(row.Offset, "A submenu row requires one trigger button followed by one nested ul.");
                            if (!allowSubmenu) Fail(button.Offset, "Authored menus support only one submenu level.");
                            CheckAttributeValue(button, "aria-haspopup", "menu");
                            CheckAttributeValue(button, "aria-expanded", "false");
                            Element[] nested = MenuElements(row, "ul");
                            if (nested.Length != 1 || rowChildren.Length != 2 || rowChildren[1] != nested[0])
                                Fail(row.Offset, "A submenu row requires one trigger button followed by one nested ul.");
                            Element submenuList = nested[0];
                            EnsureAttributes(submenuList, "role", "aria-label", "hidden");
                            CheckRole(submenuList, "menu");
                            ValidateListContent(submenuList);
                            if (GetNullable(submenuList, "aria-label") is string submenuLabel && string.IsNullOrWhiteSpace(submenuLabel))
                                Fail(submenuList.Attributes["aria-label"].Offset, "A submenu aria-label must be non-blank.");
                            authoredMenuElements.Add(row); authoredMenuElements.Add(button); authoredMenuElements.Add(submenuList);
                            AddMenuElements(submenuList);
                            parsed.Add(new AuthoredMenuSubmenu(MenuButtonLabel(button), ParseMenuItems(submenuList, headerId, allowSubmenu: false),
                                GetNullable(submenuList, "aria-label"), submenuList.Attributes.ContainsKey("hidden")));
                        }
                        authoredMenuElements.Add(button); authoredMenuElements.Add(row);
                    }
                    else Fail(row.Offset, "A menu row must contain one command button, separator or one-level submenu.");
                }
                if (parsed.Count == 0 || !parsed.Any(item => item is AuthoredMenuAction or AuthoredMenuSubmenu))
                    Fail(list.Offset, "A menu list requires at least one command action.");
                return parsed;
            }

            string MenuButtonLabel(Element button)
            {
                if (MenuElements(button).Length != 0 || button.Content.Any(part => part is not TextPart))
                    Fail(button.Offset, "Menu buttons accept text only.");
                string text = Normalize(string.Concat(button.Content.Cast<TextPart>().Select(part => part.Value)));
                if (string.IsNullOrWhiteSpace(text) || text.Any(character => char.IsControl(character) || character is '\u2028' or '\u2029'))
                    Fail(button.Offset, "A menu button requires non-blank single-line text.");
                return text;
            }

            void CheckRole(Element element, string expected)
            {
                if (GetNullable(element, "role") is string role && role != expected)
                    Fail(element.Attributes["role"].Offset, $"Menu role must be '{expected}'.");
            }

            void CheckAttributeValue(Element element, string name, string expected)
            {
                if (GetNullable(element, name) is string value && value != expected)
                    Fail(element.Attributes[name].Offset, $"Menu attribute {name} must be '{expected}'.");
            }

            void EnsureAttributes(Element element, params string[] allowed)
            {
                foreach (var (name, attribute) in element.Attributes)
                    if (!allowed.Contains(name, StringComparer.Ordinal))
                        Fail(attribute.Offset, $"Unsupported menu attribute '{name}' on <{element.Name}>.");
            }

            Element[] MenuElements(Element parent, string? name = null) => parent.Content.OfType<Element>()
                .Where(child => name is null || child.Name == name).ToArray();

            void ValidateListContent(Element list)
            {
                if (list.Content.OfType<TextPart>().Any(text => !IsHtmlWhitespaceOnly(text.Value)))
                    Fail(list.Offset, "An authored menu list accepts only li elements and ASCII formatting whitespace.");
                if (MenuElements(list).Any(child => child.Name != "li"))
                    Fail(list.Offset, "An authored menu list accepts only li elements.");
            }

            void AddMenuElements(Element parent)
            {
                foreach (Element child in MenuElements(parent)) authoredMenuElements.Add(child);
            }

        }

        void ValidateScrollBarTargets(int rootIndex)
        {
            var scopes = new int[nodes.Count];
            void Assign(int index, int scope)
            {
                scopes[index] = scope;
                foreach (CompiledContent.Node child in nodes[index].Content.OfType<CompiledContent.Node>())
                    Assign(child.Index, nodes[child.Index].IsInstanceBoundary ? child.Index : scope);
            }
            Assign(rootIndex, rootIndex);
            for (int index = 0; index < nodes.Count; index++)
            {
                CompiledNodeDefinition bar = nodes[index];
                if (bar.Kind != "scrollbar") continue;
                string targetId = (string)bar.Properties.Single(property => property.Key == "viewport-id").Value.Value!;
                bool found = nodes.Where((candidate, candidateIndex) => scopes[candidateIndex] == scopes[index] && candidate.Kind == "scrollviewport" &&
                    string.Equals(candidate.Id, targetId, StringComparison.Ordinal)).Any();
                if (found) continue;
                (int offset, string sourceText, string sourceFile, string? includeSite) = nodeSourceOffsets[index];
                string oldSource = activeSource, oldFile = activeFile;
                string? oldIncludeSite = activeIncludeSite;
                activeSource = sourceText; activeFile = sourceFile;
                activeIncludeSite = includeSite;
                try { Fail(offset, $"ScrollBar target '{targetId}' must name a ScrollViewport in the same instance scope."); }
                finally { activeSource = oldSource; activeFile = oldFile; activeIncludeSite = oldIncludeSite; }
            }
        }

        int MakeNode(Element e, int depth, HashSet<string>? inheritedIds = null, bool tabViewPage = false)
        {
            string oldSource = activeSource, oldFile = activeFile;
            string? oldIdentity = activeIdentity, oldIncludeSite = activeIncludeSite;
            activeSource = e.Origin?.Text ?? source;
            activeFile = e.Origin?.File ?? (documentIdentity ?? file);
            activeIdentity = e.Origin?.Identity ?? documentIdentity;
            activeIncludeSite = e.IncludeSite;
            try { return MakeNodeCore(e, depth, inheritedIds, tabViewPage); }
            finally
            {
                activeSource = oldSource; activeFile = oldFile; activeIdentity = oldIdentity; activeIncludeSite = oldIncludeSite;
            }
        }

        int MakeNodeCore(Element e, int depth, HashSet<string>? inheritedIds = null, bool tabViewPage = false)
        {
            if (depth >= MaxDepth) Fail(e.Offset, "Nesting exceeds 32 elements.");
            if (nodes.Count >= MaxNodes) Fail(e.Offset, "The document exceeds 512 elements.");
            string tag = e.Name;
            if (tag == "input" && !e.Attributes.ContainsKey("type")) Fail(e.Offset, "input requires type=\"text\", type=\"password\", type=\"range\", type=\"button\", type=\"checkbox\", or type=\"radio\".");
            if (tag == "button" && e.Attributes.TryGetValue("type", out var buttonTypeAttribute) &&
                !string.Equals(buttonTypeAttribute.Value, "button", StringComparison.OrdinalIgnoreCase))
                Fail(buttonTypeAttribute.Offset, "Only <button type=\"button\"> is supported; submit and reset buttons are not supported.");
            bool rangeInput = tag == "input" && Get(e, "type", "").Equals("range", StringComparison.OrdinalIgnoreCase);
            bool buttonInput = tag == "input" && Get(e, "type", "").Equals("button", StringComparison.OrdinalIgnoreCase);
            bool checkboxInput = tag == "input" && Get(e, "type", "").Equals("checkbox", StringComparison.OrdinalIgnoreCase);
            bool radioInput = tag == "input" && Get(e, "type", "").Equals("radio", StringComparison.OrdinalIgnoreCase);
            bool passwordInput = tag == "input" && Get(e, "type", "").Equals("password", StringComparison.OrdinalIgnoreCase);
            string? radioGroupKey = null;
            if (radioInput)
            {
                if (!e.Attributes.TryGetValue("data-gubb-group", out var groupAttribute))
                    Fail(e.Attributes["type"].Offset, "A radio input requires data-gubb-group.");
                if (string.IsNullOrWhiteSpace(groupAttribute!.Value))
                    Fail(groupAttribute.Offset, "data-gubb-group must be non-blank.");
                radioGroupKey = groupAttribute.Value;
                if (string.IsNullOrWhiteSpace(GetNullable(e, "id")))
                    Fail(e.Attributes.GetValueOrDefault("id")?.Offset ?? e.Attributes["type"].Offset, "A radio input requires a non-blank id.");
            }
            bool isTreeView = e.Attributes.TryGetValue("data-gubb-treeview", out var treeViewAttribute);
            bool isListBox = e.Attributes.TryGetValue("data-gubb-listbox", out var listBoxAttribute);
            bool isListView = e.Attributes.TryGetValue("data-gubb-listview", out var listViewAttribute);
            bool isDomainUpDown = e.Attributes.TryGetValue("data-gubb-domainupdown", out var domainUpDownAttribute);
            bool isBarChart = e.Attributes.TryGetValue("data-gubb-barchart", out var barChartAttribute);
            bool isPropertyGrid = e.Attributes.TryGetValue("data-gubb-propertygrid", out var propertyGridAttribute);
            bool isDataGrid = e.Attributes.TryGetValue("data-gubb-datagrid", out var dataGridAttribute);
            bool isRichTextView = e.Attributes.TryGetValue("data-gubb-richtextview", out var richTextViewAttribute);
            bool isStatusBar = e.Attributes.TryGetValue("data-gubb-statusbar", out var statusBarAttribute);
            bool isNumericUpDown = e.Attributes.TryGetValue("data-gubb-numericupdown", out var numericUpDownAttribute);
            bool hasGroupBoxMarker = e.Attributes.TryGetValue("data-gubb-groupbox", out var groupBoxAttribute);
            bool isFileBrowser = e.Attributes.TryGetValue("data-gubb-filebrowser", out var fileBrowserAttribute);
            bool isComponent = e.Attributes.TryGetValue("data-gubb-component", out var componentAttribute);
            if (isComponent)
            {
                if (tag != "div" || depth == 0 || tabViewPage || e.Attributes.ContainsKey("data-gubb-instance"))
                    Fail(componentAttribute!.Offset, "data-gubb-component is supported only on a nested div outside a UiInstance or direct TabView page.");
                if (!CompiledComponentRegistration.IsValidKey(componentAttribute!.Value))
                    Fail(componentAttribute.Offset, "data-gubb-component must be a valid namespaced lowercase component key.");
                if (string.IsNullOrWhiteSpace(GetNullable(e, "id")))
                    Fail(e.Attributes.GetValueOrDefault("id")?.Offset ?? componentAttribute.Offset, "A compiled component requires a non-blank id.");
                if (e.Attributes.Keys.Any(name => name.StartsWith("data-gubb-", StringComparison.OrdinalIgnoreCase) &&
                    name is not ("data-gubb-component" or "data-gubb-bind-text" or "data-gubb-bind-value" or "data-gubb-bind-checked" or "data-gubb-bind-mode")))
                    Fail(componentAttribute.Offset, "A compiled component cannot also declare another compiled control marker.");
                foreach (object part in e.Content)
                    if (part is not TextPart text || !IsHtmlWhitespaceOnly(text.Value))
                        Fail(part is TextPart textPart ? textPart.Offset : part is Element child ? child.Offset : e.Offset,
                            "A compiled component reference accepts formatting whitespace only and cannot contain authored children or comments.");
            }
            if (isFileBrowser)
            {
                if (tag != "div" || fileBrowserAttribute!.Value != "true")
                    Fail(fileBrowserAttribute!.Offset, "data-gubb-filebrowser is supported only on div elements and must be exactly \"true\".");
                if (depth == 0) Fail(fileBrowserAttribute!.Offset, "A FileBrowser must be nested, not the root element.");
                if (tabViewPage) Fail(fileBrowserAttribute!.Offset, "A FileBrowser cannot be a direct TabView page.");
                if (e.Attributes.TryGetValue("data-gubb-instance", out var instanceAttribute))
                    Fail(instanceAttribute.Offset, "A FileBrowser cannot also declare data-gubb-instance.");
                if (string.IsNullOrWhiteSpace(GetNullable(e, "id")))
                    Fail(e.Attributes.GetValueOrDefault("id")?.Offset ?? fileBrowserAttribute!.Offset, "A FileBrowser requires a non-blank id.");
                foreach (var (name, attribute) in e.Attributes)
                    if (name is not ("id" or "class" or "style" or "data-gubb-filebrowser"))
                        Fail(attribute.Offset, $"Unsupported attribute '{name}' on FileBrowser.");
            }
            bool isFieldsetGroupBox = tag == "fieldset";
            bool isGroupBox = isFieldsetGroupBox || hasGroupBoxMarker;
            bool isDetails = tag == "details";
            var expanderAttribute = e.Attributes.GetValueOrDefault("data-gubb-expander");
            bool isExpander = isDetails || expanderAttribute is not null;
            bool isToolBar = e.Attributes.TryGetValue("data-gubb-toolbar", out var toolBarAttribute);
            bool isLinkLabel = e.Attributes.TryGetValue("data-gubb-linklabel", out var linkLabelAttribute);
            bool isComboBox = e.Attributes.TryGetValue("data-gubb-combobox", out var comboBoxAttribute);
            bool isColourField = e.Attributes.TryGetValue("data-gubb-colourfield", out var colourFieldAttribute);
            bool isTimePicker = e.Attributes.TryGetValue("data-gubb-timepicker", out var timePickerAttribute);
            bool isColourPicker = e.Attributes.TryGetValue("data-gubb-colourpicker", out var colourPickerAttribute);
            bool isDatePicker = e.Attributes.TryGetValue("data-gubb-datepicker", out var datePickerAttribute);
            bool isCalendar = e.Attributes.TryGetValue("data-gubb-calendar", out var calendarAttribute);
            bool isScrollViewport = e.Attributes.TryGetValue("data-gubb-scrollviewport", out var scrollViewportAttribute);
            bool isScrollBar = e.Attributes.TryGetValue("data-gubb-scrollbar", out var scrollBarAttribute);
            bool isImage = tag == "img";
            string? imagePayload = null;
            if (isImage)
            {
                var sourceAttribute = e.Attributes.GetValueOrDefault("src");
                if (depth == 0 || string.IsNullOrWhiteSpace(GetNullable(e, "id")))
                    Fail(e.Attributes.GetValueOrDefault("id")?.Offset ?? e.Offset, "An authored Image must be nested and requires a non-blank id.");
                if (tabViewPage || e.Attributes.ContainsKey("data-gubb-instance"))
                    Fail(e.Offset, "An Image cannot be a direct TabView page or an instance boundary.");
                if (sourceAttribute is null) Fail(e.Offset, "An Image requires src with a canonical data:image/png;base64 URI.");
                const string prefix = "data:image/png;base64,";
                if (!sourceAttribute!.Value.StartsWith(prefix, StringComparison.Ordinal))
                    Fail(sourceAttribute.Offset, "Image src must use the exact data:image/png;base64, prefix.");
                imagePayload = sourceAttribute.Value[prefix.Length..];
                if (!CanonicalPngPayload.IsValid(imagePayload))
                    Fail(sourceAttribute.Offset + prefix.Length, "Image src must contain a non-empty canonical padded base64 PNG within the supported size.");
                try { _ = CanonicalPngPayload.DecodeImage(imagePayload); }
                catch (Exception error) when (error is InvalidDataException or ArgumentException or OverflowException or IOException or InvalidOperationException)
                { Fail(sourceAttribute.Offset, $"Image src is not a supported PNG: {error.Message}"); }
            }
            string? authoredModel = null;
            if (isPropertyGrid || isDataGrid || isRichTextView || isStatusBar)
            {
                var marker = isPropertyGrid ? propertyGridAttribute! : isDataGrid ? dataGridAttribute! : isRichTextView ? richTextViewAttribute! : statusBarAttribute!;
                string kindName = isPropertyGrid ? "PropertyGrid" : isDataGrid ? "DataGrid" : isRichTextView ? "RichTextView" : "StatusBar";
                string markerName = isPropertyGrid ? "data-gubb-propertygrid" : isDataGrid ? "data-gubb-datagrid" : isRichTextView ? "data-gubb-richtextview" : "data-gubb-statusbar";
                string modelName = markerName + "-model";
                if ((isPropertyGrid ? 1 : 0) + (isDataGrid ? 1 : 0) + (isRichTextView ? 1 : 0) + (isStatusBar ? 1 : 0) != 1)
                    Fail(marker.Offset, "An element cannot declare multiple data-view control markers.");
                string expectedTag = isStatusBar ? "footer" : "div";
                if (tag != expectedTag || marker.Value != "true") Fail(marker.Offset, $"{markerName} is supported only on {expectedTag} elements and must be exactly \"true\".");
                if (depth == 0 || tabViewPage || e.Attributes.ContainsKey("data-gubb-instance")) Fail(marker.Offset, $"A {kindName} must be nested and cannot be a direct TabView page or instance boundary.");
                if (string.IsNullOrWhiteSpace(GetNullable(e, "id"))) Fail(e.Attributes.GetValueOrDefault("id")?.Offset ?? e.Offset, $"A {kindName} requires a non-blank id.");
                string[] otherMarkers = ["data-gubb-colourfield", "data-gubb-scrollpanel", "data-gubb-listview", "data-gubb-linklabel", "data-gubb-combobox", "data-gubb-toolbar", "data-gubb-treeview", "data-gubb-listbox", "data-gubb-numericupdown", "data-gubb-groupbox", "data-gubb-expander", "data-gubb-tabview", "data-gubb-splitcontainer", "data-gubb-togglebutton", "data-gubb-timepicker", "data-gubb-colourpicker", "data-gubb-datepicker", "data-gubb-calendar", "data-gubb-domainupdown", "data-gubb-barchart"];
                if (otherMarkers.Any(e.Attributes.ContainsKey)) Fail(marker.Offset, $"A {kindName} cannot also declare another compiled control marker.");
                if (!e.Attributes.TryGetValue(modelName, out var modelAttribute)) Fail(marker.Offset, $"A {kindName} requires {modelName} JSON.");
                try
                {
                    authoredModel = isPropertyGrid ? PropertyGridCompiledModel.Parse(modelAttribute!.Value).ToCanonicalJson()
                        : isDataGrid ? DataGridCompiledModel.Parse(modelAttribute!.Value).ToCanonicalJson()
                        : isRichTextView ? RichTextViewCompiledModel.Parse(modelAttribute!.Value).ToCanonicalJson()
                        : StatusBarCompiledModel.Parse(modelAttribute!.Value).ToCanonicalJson();
                }
                catch (InvalidDataException error) { Fail(modelAttribute!.Offset, error.Message); }
                if (System.Text.Encoding.UTF8.GetByteCount(authoredModel!) > 1024 * 1024) Fail(modelAttribute!.Offset, $"{kindName} model exceeds the compiled String byte limit.");
            }
            if (isDomainUpDown || isBarChart)
            {
                var marker = isDomainUpDown ? domainUpDownAttribute! : barChartAttribute!;
                string kindName = isDomainUpDown ? "DomainUpDown" : "BarChart";
                string modelName = isDomainUpDown ? "data-gubb-domainupdown-model" : "data-gubb-barchart-model";
                if (isDomainUpDown && isBarChart) Fail(marker.Offset, "An element cannot declare both DomainUpDown and BarChart markers.");
                if (tag != "div" || marker.Value != "true") Fail(marker.Offset, $"{(isDomainUpDown ? "data-gubb-domainupdown" : "data-gubb-barchart")} is supported only on div elements and must be exactly \"true\".");
                if (depth == 0 || tabViewPage || e.Attributes.ContainsKey("data-gubb-instance")) Fail(marker.Offset, $"A {kindName} must be nested and cannot be a direct TabView page or instance boundary.");
                if (string.IsNullOrWhiteSpace(GetNullable(e, "id"))) Fail(e.Attributes.GetValueOrDefault("id")?.Offset ?? e.Offset, $"A {kindName} requires a non-blank id.");
                string[] otherMarkers = ["data-gubb-colourfield", "data-gubb-scrollpanel", "data-gubb-listview", "data-gubb-linklabel", "data-gubb-combobox", "data-gubb-toolbar", "data-gubb-treeview", "data-gubb-listbox", "data-gubb-numericupdown", "data-gubb-groupbox", "data-gubb-expander", "data-gubb-tabview", "data-gubb-splitcontainer", "data-gubb-togglebutton", "data-gubb-timepicker", "data-gubb-colourpicker"];
                if (otherMarkers.Any(e.Attributes.ContainsKey)) Fail(marker.Offset, $"A {kindName} cannot also declare another compiled control marker.");
                if (!e.Attributes.TryGetValue(modelName, out var modelAttribute)) Fail(marker.Offset, $"A {kindName} requires {modelName} JSON.");
                try { authoredModel = isDomainUpDown ? DomainUpDownCompiledModel.Parse(modelAttribute!.Value).ToCanonicalJson() : BarChartCompiledModel.Parse(modelAttribute!.Value).ToCanonicalJson(); }
                catch (InvalidDataException error) { Fail(modelAttribute!.Offset, error.Message); }
                if (System.Text.Encoding.UTF8.GetByteCount(authoredModel!) > 1024 * 1024)
                    Fail(modelAttribute!.Offset, $"{kindName} model exceeds the compiled String byte limit.");
            }
            bool isScrollPanel = e.Attributes.TryGetValue("data-gubb-scrollpanel", out var scrollPanelAttribute);
            string? selectedTime = null;
            RgbColor? selectedColour = null;
            DateOnly? selectedDate = null;
            string? calendarModel = null;
            if (isDatePicker)
            {
                var marker = datePickerAttribute!;
                if (tag != "div" || marker.Value != "true") Fail(marker.Offset, "data-gubb-datepicker is supported only on div elements and must be exactly \"true\".");
                if (depth == 0) Fail(marker.Offset, "A DatePicker must be nested, not the root div.");
                if (tabViewPage) Fail(marker.Offset, "A DatePicker cannot be a direct TabView page.");
                if (e.Attributes.TryGetValue("data-gubb-instance", out var pickerInstance)) Fail(pickerInstance.Offset, "A DatePicker cannot be an instance boundary.");
                string[] competingMarkers = ["data-gubb-colourfield", "data-gubb-scrollpanel", "data-gubb-listview", "data-gubb-linklabel",
                    "data-gubb-combobox", "data-gubb-toolbar", "data-gubb-treeview", "data-gubb-listbox", "data-gubb-numericupdown",
                    "data-gubb-groupbox", "data-gubb-expander", "data-gubb-tabview", "data-gubb-splitcontainer", "data-gubb-togglebutton",
                    "data-gubb-timepicker", "data-gubb-colourpicker"];
                if (competingMarkers.Any(e.Attributes.ContainsKey)) Fail(marker.Offset, "A DatePicker cannot also declare another compiled control marker.");
                if (!e.Attributes.TryGetValue("data-gubb-selected-date", out var selectedDateAttribute)) Fail(marker.Offset, "A DatePicker requires data-gubb-selected-date.");
                if (!CompiledUiCodec.TryParseCanonicalDate(selectedDateAttribute!.Value, out DateOnly parsedDate))
                    Fail(selectedDateAttribute!.Offset, "data-gubb-selected-date must use exact yyyy-MM-dd form and name a valid date.");
                selectedDate = parsedDate;
                if (string.IsNullOrWhiteSpace(GetNullable(e, "id")))
                    Fail(e.Attributes.GetValueOrDefault("id")?.Offset ?? e.Offset, "A DatePicker requires a non-blank id.");
            }
            if (isCalendar)
            {
                var marker = calendarAttribute!;
                if (tag != "div" || marker.Value != "true") Fail(marker.Offset, "data-gubb-calendar is supported only on div elements and must be exactly \"true\".");
                if (depth == 0 || tabViewPage || e.Attributes.ContainsKey("data-gubb-instance"))
                    Fail(marker.Offset, "A Calendar must be nested and cannot be a direct TabView page or instance boundary.");
                if (string.IsNullOrWhiteSpace(GetNullable(e, "id")))
                    Fail(e.Attributes.GetValueOrDefault("id")?.Offset ?? e.Offset, "A Calendar requires a non-blank id.");
                string[] competingMarkers = ["data-gubb-colourfield", "data-gubb-scrollpanel", "data-gubb-listview", "data-gubb-linklabel",
                    "data-gubb-combobox", "data-gubb-toolbar", "data-gubb-treeview", "data-gubb-listbox", "data-gubb-numericupdown",
                    "data-gubb-groupbox", "data-gubb-expander", "data-gubb-tabview", "data-gubb-splitcontainer", "data-gubb-togglebutton",
                    "data-gubb-timepicker", "data-gubb-colourpicker", "data-gubb-datepicker", "data-gubb-domainupdown", "data-gubb-barchart",
                    "data-gubb-propertygrid", "data-gubb-datagrid", "data-gubb-richtextview", "data-gubb-statusbar"];
                string? competing = competingMarkers.FirstOrDefault(e.Attributes.ContainsKey);
                if (competing is not null) Fail(e.Attributes[competing].Offset, "A Calendar cannot also declare another compiled control marker.");
                if (!e.Attributes.TryGetValue("data-gubb-calendar-model", out var modelAttribute))
                    Fail(marker.Offset, "A Calendar requires data-gubb-calendar-model JSON.");
                try { calendarModel = CalendarCompiledModel.Parse(modelAttribute!.Value).ToCanonicalJson(); }
                catch (InvalidDataException error) { Fail(modelAttribute!.Offset, error.Message); }
                if (System.Text.Encoding.UTF8.GetByteCount(calendarModel!) > 1024 * 1024)
                    Fail(modelAttribute!.Offset, "Calendar model exceeds the compiled String byte limit.");
            }
            if (isTimePicker || isColourPicker)
            {
                var marker = isTimePicker ? timePickerAttribute! : colourPickerAttribute!;
                if (isTimePicker && isColourPicker)
                    Fail(marker.Offset, "An element cannot declare both TimePicker and ColourPicker markers.");
                if (tag != "div" || marker.Value != "true")
                    Fail(marker.Offset, $"{(isTimePicker ? "data-gubb-timepicker" : "data-gubb-colourpicker")} is supported only on div elements and must be exactly \"true\".");
                if (depth == 0) Fail(marker.Offset, "A TimePicker or ColourPicker must be nested, not the root div.");
                if (tabViewPage) Fail(marker.Offset, "A TimePicker or ColourPicker cannot be a direct TabView page.");
                if (e.Attributes.TryGetValue("data-gubb-instance", out var pickerInstance))
                    Fail(pickerInstance.Offset, "A TimePicker or ColourPicker cannot be an instance boundary.");
                string[] competingMarkers = ["data-gubb-colourfield", "data-gubb-scrollpanel", "data-gubb-listview", "data-gubb-linklabel",
                    "data-gubb-combobox", "data-gubb-toolbar", "data-gubb-treeview", "data-gubb-listbox", "data-gubb-numericupdown",
                    "data-gubb-groupbox", "data-gubb-expander", "data-gubb-tabview", "data-gubb-splitcontainer", "data-gubb-togglebutton"];
                string? competing = competingMarkers.FirstOrDefault(e.Attributes.ContainsKey);
                if (competing is not null)
                    Fail(marker.Offset, "A TimePicker or ColourPicker cannot also declare another compiled control marker.");
                if (isTimePicker)
                {
                    if (!e.Attributes.TryGetValue("data-gubb-selected-time", out var selectedTimeAttribute))
                        Fail(marker.Offset, "A TimePicker requires data-gubb-selected-time.");
                    if (!CompiledUiCodec.TryParseCanonicalTime(selectedTimeAttribute!.Value, out _))
                        Fail(selectedTimeAttribute!.Offset, "data-gubb-selected-time must use exact 24-hour HH:mm:ss form.");
                    selectedTime = selectedTimeAttribute!.Value;
                }
                else
                {
                    if (!e.Attributes.TryGetValue("data-gubb-selected-colour", out var selectedColourAttribute))
                        Fail(marker.Offset, "A ColourPicker requires data-gubb-selected-colour.");
                    if (!CompiledUiCodec.TryParseHexColour(selectedColourAttribute!.Value, out RgbColor colour))
                        Fail(selectedColourAttribute!.Offset, "data-gubb-selected-colour must be exactly #RRGGBB.");
                    selectedColour = colour;
                }
                string? pickerId = GetNullable(e, "id");
                if (string.IsNullOrWhiteSpace(pickerId))
                    Fail(e.Attributes.GetValueOrDefault("id")?.Offset ?? e.Offset, "A TimePicker or ColourPicker requires a non-blank id.");
            }
            double? scrollPanelHeight = null;
            string? scrollBarTarget = null;
            string? scrollBarOrientation = null;
            if (isScrollViewport || isScrollBar)
            {
                var marker = isScrollViewport ? scrollViewportAttribute! : scrollBarAttribute!;
                string kindName = isScrollViewport ? "ScrollViewport" : "ScrollBar";
                if (isScrollViewport && isScrollBar) Fail(marker.Offset, "An element cannot declare both ScrollViewport and ScrollBar markers.");
                if (tag != "div" || marker.Value != "true") Fail(marker.Offset, "ScrollViewport and ScrollBar markers are supported only on div elements and must be exactly \"true\".");
                if (depth == 0 || tabViewPage || e.Attributes.ContainsKey("data-gubb-instance")) Fail(marker.Offset, $"A {kindName} must be nested and cannot be a direct TabView page or instance boundary.");
                if (string.IsNullOrWhiteSpace(GetNullable(e, "id"))) Fail(e.Attributes.GetValueOrDefault("id")?.Offset ?? e.Offset, $"A {kindName} requires a non-blank id.");
                if (e.Attributes.Keys.Any(name => name.StartsWith("data-gubb-on-", StringComparison.Ordinal))) Fail(marker.Offset, $"A {kindName} does not support events.");
                if (isScrollBar)
                {
                    if (!e.Attributes.TryGetValue("data-gubb-viewport", out var targetAttribute) || string.IsNullOrWhiteSpace(targetAttribute.Value)) Fail(marker.Offset, "A ScrollBar requires a non-blank data-gubb-viewport id.");
                    if (targetAttribute!.Value.Any(char.IsWhiteSpace) || targetAttribute.Value.StartsWith('#')) Fail(targetAttribute.Offset, "data-gubb-viewport must be a bare viewport id, not a selector.");
                    if (!e.Attributes.TryGetValue("data-gubb-orientation", out var orientationAttribute) || orientationAttribute!.Value is not ("vertical" or "horizontal")) Fail(orientationAttribute?.Offset ?? marker.Offset, "A ScrollBar requires data-gubb-orientation exactly \"vertical\" or \"horizontal\".");
                    scrollBarTarget = targetAttribute.Value; scrollBarOrientation = orientationAttribute!.Value;
                }
            }
            bool isToggleButton = e.Attributes.TryGetValue("data-gubb-togglebutton", out var toggleButtonAttribute);
            bool? toggleButtonIsChecked = null;
            if (isToggleButton && (tag != "button" || toggleButtonAttribute!.Value != "true"))
                Fail(toggleButtonAttribute!.Offset, "data-gubb-togglebutton is supported only on button elements and must be exactly \"true\".");
            if (isToggleButton && depth == 0)
                Fail(toggleButtonAttribute!.Offset, "A ToggleButton must be nested, not the root element.");
            if (isToggleButton && tabViewPage)
                Fail(toggleButtonAttribute!.Offset, "A ToggleButton cannot be a direct TabView page.");
            if (isToggleButton && e.Attributes.ContainsKey("data-gubb-instance"))
                Fail(e.Attributes["data-gubb-instance"].Offset, "A ToggleButton cannot be an instance boundary.");
            if (isToggleButton && (isColourField || isTreeView || isListBox || isListView || isNumericUpDown || isGroupBox || isExpander || isToolBar || isLinkLabel || isComboBox || isScrollPanel ||
                e.Attributes.ContainsKey("data-gubb-splitcontainer") || e.Attributes.ContainsKey("data-gubb-tabview")))
                Fail(toggleButtonAttribute!.Offset, "A ToggleButton cannot also declare another compiled control marker.");
            if (isToggleButton && e.Attributes.TryGetValue("data-gubb-is-checked", out var toggleCheckedAttribute))
            {
                toggleButtonIsChecked = toggleCheckedAttribute.Value switch
                {
                    "true" => true,
                    "false" => false,
                    _ => null
                };
                if (toggleButtonIsChecked is null)
                    Fail(toggleCheckedAttribute.Offset, "data-gubb-is-checked must be exactly \"true\" or \"false\".");
            }
            if (isScrollPanel)
            {
                if (tag != "div" || scrollPanelAttribute!.Value != "true") Fail(scrollPanelAttribute!.Offset, "data-gubb-scrollpanel is supported only on div elements and must be exactly \"true\".");
                if (depth == 0) Fail(scrollPanelAttribute!.Offset, "A ScrollPanel must be a nested div, not the root.");
                if (tabViewPage || e.Attributes.ContainsKey("data-gubb-instance")) Fail(scrollPanelAttribute!.Offset, "A ScrollPanel cannot be a direct TabView page or an instance boundary.");
                if (string.IsNullOrWhiteSpace(GetNullable(e, "id"))) Fail(e.Attributes.GetValueOrDefault("id")?.Offset ?? e.Offset, "A ScrollPanel requires a non-blank id.");
                if (!e.Attributes.TryGetValue("data-gubb-viewport-height", out var heightAttribute))
                    Fail(e.Offset, "A ScrollPanel requires data-gubb-viewport-height.");
                if (!double.TryParse(heightAttribute!.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double height) || !double.IsFinite(height) || height <= 0)
                    Fail(heightAttribute!.Offset, "A ScrollPanel requires a finite positive data-gubb-viewport-height Number.");
                scrollPanelHeight = height;
            }
            if (isScrollPanel && (isColourField || isListView || isLinkLabel || isComboBox || isToolBar || isTreeView || isListBox || isNumericUpDown || isGroupBox || isExpander ||
                e.Attributes.ContainsKey("data-gubb-tabview") || e.Attributes.ContainsKey("data-gubb-splitcontainer") || e.Attributes.ContainsKey("data-gubb-togglebutton")))
                Fail(scrollPanelAttribute!.Offset, "A ScrollPanel cannot also declare another compiled control marker.");
            if (isListView && (tag != "div" || listViewAttribute!.Value != "true"))
                Fail(listViewAttribute!.Offset, "data-gubb-listview is supported only on div elements and must be exactly \"true\".");
            if (isListView && depth == 0)
                Fail(listViewAttribute!.Offset, "A ListView must be a nested div, not the root.");
            if (isListView && (tabViewPage || e.Attributes.ContainsKey("data-gubb-instance")))
                Fail(listViewAttribute!.Offset, "A ListView cannot be a direct TabView page or an instance boundary.");
            if (isListView && string.IsNullOrWhiteSpace(GetNullable(e, "id")))
                Fail(e.Attributes.GetValueOrDefault("id")?.Offset ?? e.Offset, "A ListView requires a non-blank id.");
            if (isToolBar && (tag != "div" || toolBarAttribute!.Value != "true"))
                Fail(toolBarAttribute!.Offset, "data-gubb-toolbar is supported only on div elements and must be exactly \"true\".");
            if (isToolBar && depth == 0)
                Fail(toolBarAttribute!.Offset, "A ToolBar must be a nested div, not the root div.");
            if (isToolBar && (tabViewPage || e.Attributes.ContainsKey("data-gubb-instance")))
                Fail(toolBarAttribute!.Offset, "A ToolBar cannot be a direct TabView page or an instance boundary.");
            if (isToolBar && (isComboBox || isListView || isLinkLabel || isTreeView || isListBox || isNumericUpDown || isGroupBox ||
                e.Attributes.ContainsKey("data-gubb-tabview") || e.Attributes.ContainsKey("data-gubb-splitcontainer")))
                Fail(toolBarAttribute!.Offset, "A ToolBar cannot also declare another compiled control marker.");
            if (isToolBar && string.IsNullOrWhiteSpace(GetNullable(e, "id")))
                Fail(e.Attributes.GetValueOrDefault("id")?.Offset ?? e.Offset, "A ToolBar requires a non-blank id.");
            if (isLinkLabel && (tag != "span" || linkLabelAttribute!.Value != "true"))
                Fail(linkLabelAttribute!.Offset, "data-gubb-linklabel is supported only on span elements and must be exactly \"true\".");
            if (isLinkLabel && depth == 0)
                Fail(linkLabelAttribute!.Offset, "A LinkLabel must be a nested span, not the root.");
            if (isLinkLabel && tabViewPage)
                Fail(linkLabelAttribute!.Offset, "A LinkLabel cannot be a direct TabView page.");
            if (isLinkLabel && e.Attributes.ContainsKey("data-gubb-instance"))
                Fail(e.Attributes["data-gubb-instance"].Offset, "A LinkLabel cannot be an instance boundary.");
            if (isLinkLabel && (isListBox || isComboBox || e.Attributes.ContainsKey("data-gubb-treeview") || e.Attributes.ContainsKey("data-gubb-numericupdown") ||
                e.Attributes.ContainsKey("data-gubb-groupbox") || e.Attributes.ContainsKey("data-gubb-tabview") ||
                e.Attributes.ContainsKey("data-gubb-splitcontainer")))
                Fail(linkLabelAttribute!.Offset, "A LinkLabel cannot also declare another compiled control marker.");
            if (isLinkLabel && string.IsNullOrWhiteSpace(GetNullable(e, "id")))
                Fail(e.Attributes.GetValueOrDefault("id")?.Offset ?? e.Offset, "A LinkLabel requires a non-blank id.");
            if (isColourField && (tag != "div" || colourFieldAttribute!.Value != "true"))
                Fail(colourFieldAttribute!.Offset, "data-gubb-colourfield is supported only on div elements and must be exactly \"true\".");
            if (isColourField && depth == 0)
                Fail(colourFieldAttribute!.Offset, "A ColourField must be a nested div, not the root div.");
            if (isColourField && (tabViewPage || e.Attributes.ContainsKey("data-gubb-instance")))
                Fail(colourFieldAttribute!.Offset, "A ColourField cannot be a direct TabView page or an instance boundary.");
            if (isColourField && (isToggleButton || isExpander || isListView || isLinkLabel || isComboBox || isToolBar || isTreeView || isListBox ||
                isNumericUpDown || isGroupBox || e.Attributes.ContainsKey("data-gubb-splitcontainer") || e.Attributes.ContainsKey("data-gubb-tabview")))
                Fail(colourFieldAttribute!.Offset, "A ColourField cannot also declare another compiled control marker.");
            if (isColourField && string.IsNullOrWhiteSpace(GetNullable(e, "id")))
                Fail(e.Attributes.GetValueOrDefault("id")?.Offset ?? e.Offset, "A ColourField requires a non-blank id.");
            if (isComboBox && (tag != "div" || comboBoxAttribute!.Value != "true"))
                Fail(comboBoxAttribute!.Offset, "data-gubb-combobox is supported only on div elements and must be exactly \"true\".");
            if (isComboBox && depth == 0) Fail(comboBoxAttribute!.Offset, "A ComboBox must be a nested div, not the root div.");
            if (isComboBox && (tabViewPage || e.Attributes.ContainsKey("data-gubb-instance")))
                Fail(comboBoxAttribute!.Offset, "A ComboBox cannot be a direct TabView page or an instance boundary.");
            if (isComboBox && (isListBox || isLinkLabel || isListView || isToolBar || e.Attributes.ContainsKey("data-gubb-splitcontainer") || e.Attributes.ContainsKey("data-gubb-treeview") ||
                e.Attributes.ContainsKey("data-gubb-numericupdown") || e.Attributes.ContainsKey("data-gubb-tabview") || e.Attributes.ContainsKey("data-gubb-groupbox")))
                Fail(comboBoxAttribute!.Offset, "A ComboBox cannot also declare another compiled control marker.");
            if (isComboBox && string.IsNullOrWhiteSpace(GetNullable(e, "id")))
                Fail(e.Attributes.GetValueOrDefault("id")?.Offset ?? e.Offset, "A ComboBox requires a non-blank id.");
            if (isGroupBox && !isFieldsetGroupBox && (tag != "div" || groupBoxAttribute!.Value != "true"))
                Fail(groupBoxAttribute!.Offset, "data-gubb-groupbox is supported only on div elements and must be exactly \"true\".");
            if (isGroupBox && depth == 0)
                Fail(groupBoxAttribute?.Offset ?? e.Offset, "A GroupBox must be nested, not the root element.");
            if (isGroupBox && (tabViewPage || e.Attributes.ContainsKey("data-gubb-instance")))
                Fail(groupBoxAttribute?.Offset ?? e.Offset, "A GroupBox cannot be a direct TabView page or an instance boundary.");
            if (isGroupBox && (isTreeView || isNumericUpDown || e.Attributes.ContainsKey("data-gubb-tabview") || e.Attributes.ContainsKey("data-gubb-splitcontainer")))
                Fail(groupBoxAttribute?.Offset ?? e.Offset, "A GroupBox cannot also declare another compiled control marker.");
            if (isGroupBox && string.IsNullOrWhiteSpace(GetNullable(e, "id")))
                Fail(e.Attributes.GetValueOrDefault("id")?.Offset ?? e.Offset, "A GroupBox requires a non-blank id.");
            if (isGroupBox && e.Attributes.TryGetValue("data-gubb-caption", out var groupBoxCaptionAttribute) &&
                !GroupBox.IsValidCompiledCaption(groupBoxCaptionAttribute.Value))
                Fail(groupBoxCaptionAttribute.Offset, "GroupBox caption must contain well-formed text without disallowed controls or mixed whitespace graphemes.");
            string? fieldsetCaption = null;
            if (isFieldsetGroupBox && e.Legend is { } legend)
            {
                if (legend.Attributes.TryGetValue("data-gubb-filebrowser", out var fileBrowserMarker))
                    Fail(fileBrowserMarker.Offset, "data-gubb-filebrowser is supported only on a div element.");
                if (legend.Content.Any(part => part is not TextPart))
                    Fail(legend.Offset, "A GroupBox legend can contain plain text only.");
                fieldsetCaption = string.Concat(legend.Content.OfType<TextPart>().Select(part => part.Value));
                if (!GroupBox.IsValidCompiledCaption(fieldsetCaption))
                    Fail(legend.Offset, "GroupBox legend must contain well-formed text without disallowed controls or mixed whitespace graphemes.");
            }
            if (expanderAttribute is not null && (tag != "div" || expanderAttribute.Value != "true"))
                Fail(expanderAttribute.Offset, "data-gubb-expander is supported only on div elements and must be exactly \"true\".");
            if (isExpander && depth == 0)
                Fail(expanderAttribute?.Offset ?? e.Offset, "An Expander must be nested.");
            if (isExpander && (tabViewPage || e.Attributes.ContainsKey("data-gubb-instance")))
                Fail(expanderAttribute?.Offset ?? e.Offset, "An Expander cannot be a direct TabView page or an instance boundary.");
            if (isExpander && (isColourField || isListView || isLinkLabel || isComboBox || isToolBar || isTreeView || isListBox || isNumericUpDown || isGroupBox || e.Attributes.ContainsKey("data-gubb-splitcontainer") ||
                e.Attributes.ContainsKey("data-gubb-tabview")))
                Fail(expanderAttribute?.Offset ?? e.Offset, "An Expander cannot also declare another compiled control marker.");
            if (isExpander && string.IsNullOrWhiteSpace(GetNullable(e, "id")))
                Fail(e.Attributes.GetValueOrDefault("id")?.Offset ?? e.Offset, "An Expander requires a non-blank id.");
            string? expanderCaption = null;
            bool? expanderIsExpanded = null;
            if (isDetails)
            {
                Element summary = e.Summary ?? throw Error(e.Offset, "A <details> requires one leading <summary>.");
                if (summary.Attributes.TryGetValue("data-gubb-filebrowser", out var fileBrowserMarker))
                    Fail(fileBrowserMarker.Offset, "data-gubb-filebrowser is supported only on a div element.");
                if (summary.Content.OfType<Element>().Any() &&
                    DescendantsAndAuxiliary(summary).FirstOrDefault(element => element.Attributes.ContainsKey("data-gubb-filebrowser")) is Element markedSummaryElement)
                    Fail(markedSummaryElement.Attributes["data-gubb-filebrowser"].Offset, "A FileBrowser cannot be nested in details summary metadata.");
                expanderCaption = string.Concat(summary.Content.OfType<TextPart>().Select(text => text.Value));
                if (!GroupBox.IsValidCompiledCaption(expanderCaption))
                    Fail(summary.Offset, "Summary text must be well-formed without disallowed controls or mixed whitespace graphemes.");
                var openAttribute = e.Attributes.GetValueOrDefault("open");
                if (openAttribute is not null && openAttribute.Value.Length != 0 && !EqualsAsciiIgnoreCase(openAttribute.Value, "open"))
                    Fail(openAttribute.Offset, "open must be bare, empty, or exactly \"open\".");
                expanderIsExpanded = openAttribute is not null;
            }
            else if (isExpander)
            {
                if (e.Attributes.TryGetValue("data-gubb-caption", out var expanderCaptionAttribute))
                {
                    expanderCaption = expanderCaptionAttribute.Value;
                    if (!GroupBox.IsValidCompiledCaption(expanderCaption))
                        Fail(expanderCaptionAttribute.Offset, "Expander caption must contain well-formed text without disallowed controls or mixed whitespace graphemes.");
                }
                expanderIsExpanded = ParseBooleanAttribute(e, "data-gubb-is-expanded");
            }
            bool isSplitContainer = e.Attributes.TryGetValue("data-gubb-splitcontainer", out var splitContainerAttribute);
            if (isListView && (isLinkLabel || isComboBox || isToolBar || isTreeView || isListBox || isNumericUpDown || isGroupBox || isSplitContainer ||
                e.Attributes.ContainsKey("data-gubb-tabview")))
                Fail(listViewAttribute!.Offset, "A ListView cannot also declare another compiled control marker.");
            if (isSplitContainer && (tag != "div" || splitContainerAttribute!.Value != "true"))
                Fail(splitContainerAttribute!.Offset, "data-gubb-splitcontainer is supported only on div elements and must be exactly \"true\".");
            if (isSplitContainer && depth == 0)
                Fail(splitContainerAttribute!.Offset, "A SplitContainer must be a nested div, not the root div.");
            if (isSplitContainer && tabViewPage)
                Fail(splitContainerAttribute!.Offset, "A SplitContainer cannot be a direct TabView page.");
            if (isSplitContainer && (isTreeView || isListBox || isNumericUpDown || e.Attributes.ContainsKey("data-gubb-groupbox") || e.Attributes.ContainsKey("data-gubb-tabview")))
                Fail(splitContainerAttribute!.Offset, "A SplitContainer cannot also declare another compiled control marker.");
            if (isSplitContainer && e.Attributes.ContainsKey("data-gubb-instance"))
                Fail(e.Attributes["data-gubb-instance"].Offset, "A SplitContainer cannot also declare data-gubb-instance.");
            if (isSplitContainer && string.IsNullOrWhiteSpace(GetNullable(e, "id")))
                Fail(e.Attributes.GetValueOrDefault("id")?.Offset ?? e.Offset, "A SplitContainer requires a non-blank id.");
            if (isNumericUpDown && (tag != "div" || numericUpDownAttribute!.Value != "true"))
                Fail(numericUpDownAttribute!.Offset, "data-gubb-numericupdown is supported only on div elements and must be exactly \"true\".");
            if (isNumericUpDown && depth == 0)
                Fail(numericUpDownAttribute!.Offset, "A NumericUpDown must be a nested div, not the root div.");
            if (isNumericUpDown && (tabViewPage || e.Attributes.ContainsKey("data-gubb-instance")))
                Fail(numericUpDownAttribute!.Offset, "A NumericUpDown cannot be a direct TabView page or an instance boundary.");
            if (isNumericUpDown && string.IsNullOrWhiteSpace(GetNullable(e, "id")))
                Fail(e.Attributes.GetValueOrDefault("id")?.Offset ?? e.Offset, "A NumericUpDown requires a non-blank id.");
            if (isTreeView && (tag != "div" || treeViewAttribute!.Value != "true"))
                Fail(treeViewAttribute!.Offset, "data-gubb-treeview is supported only on div elements and must be exactly \"true\".");
            if (isTreeView && depth == 0)
                Fail(treeViewAttribute!.Offset, "A TreeView must be a nested div, not the root div.");
            if (isTreeView && tabViewPage)
                Fail(treeViewAttribute!.Offset, "A TreeView cannot be a direct TabView page.");
            if (isTreeView && e.Attributes.ContainsKey("data-gubb-instance"))
                Fail(e.Attributes["data-gubb-instance"].Offset, "A TreeView cannot also declare data-gubb-instance.");
            if (isListBox && (tag != "ul" || listBoxAttribute!.Value != "true"))
                Fail(listBoxAttribute!.Offset, "data-gubb-listbox is supported only on ul elements and must be exactly \"true\".");
            if (isListBox && depth == 0)
                Fail(listBoxAttribute!.Offset, "A ListBox must be a nested ul, not the root element.");
            if (isListBox && tabViewPage)
                Fail(listBoxAttribute!.Offset, "A ListBox cannot be a direct TabView page.");
            if (isListBox && e.Attributes.ContainsKey("data-gubb-instance"))
                Fail(e.Attributes["data-gubb-instance"].Offset, "A ListBox cannot also declare data-gubb-instance.");
            if (isListBox && (isLinkLabel || isComboBox || isTreeView || isSplitContainer || isNumericUpDown || e.Attributes.ContainsKey("data-gubb-tabview") || e.Attributes.ContainsKey("data-gubb-groupbox")))
                Fail(listBoxAttribute!.Offset, "A ListBox cannot also declare another compiled control marker.");
            if (isListBox && string.IsNullOrWhiteSpace(GetNullable(e, "id")))
                Fail(e.Attributes.GetValueOrDefault("id")?.Offset ?? e.Offset, "A ListBox requires a non-blank id.");
            bool isTabView = e.Attributes.TryGetValue("data-gubb-tabview", out var tabViewAttribute);
            if (isTabView && (tag != "div" || tabViewAttribute!.Value != "true"))
                Fail(tabViewAttribute!.Offset, "data-gubb-tabview is supported only on div elements and must be exactly \"true\".");
            if (isTabView && depth == 0)
                Fail(tabViewAttribute!.Offset, "A TabView must be a nested div, not the root div.");
            if (isTabView && e.Attributes.ContainsKey("data-gubb-instance"))
                Fail(e.Attributes["data-gubb-instance"].Offset, "A TabView cannot also declare data-gubb-instance.");
            if (isTabView && (string.IsNullOrWhiteSpace(GetNullable(e, "id"))))
                Fail(e.Attributes.GetValueOrDefault("id")?.Offset ?? e.Offset, "A TabView requires a non-blank id.");
            string kind = isComponent ? "component" : isFileBrowser ? "filebrowser" : isPropertyGrid ? "propertygrid" : isDataGrid ? "datagrid" : isRichTextView ? "richtextview" : isStatusBar ? "statusbar" : isColourField ? "colourfield" : isScrollPanel ? "scrollpanel" : isDomainUpDown ? "domainupdown" : isBarChart ? "barchart" : isListView ? "listview" : isLinkLabel ? "linklabel" : isComboBox ? "combobox" : isToolBar ? "toolbar" : isSplitContainer ? "splitcontainer" : isTreeView ? "treeview" : isListBox ? "listbox" : isNumericUpDown ? "numericupdown" : isTabView ? "tabview" : isExpander ? "expander" : isGroupBox ? "groupbox" : tag switch { "img" => "image", "div" or "section" or "article" or "main" or "header" or "footer" or "nav" or "aside" or "blockquote" or "ul" or "ol" or "li" or "p" or "pre" or "code" or "span" or "br" or "hr" or "kbd" or "samp" or "dl" or "dt" or "dd" or "figure" or "figcaption" or "table" or "colgroup" or "col" or "thead" or "tbody" or "tfoot" or "tr" or "td" or "th" => "element", "label" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" => "label", "input" => rangeInput ? "slider" : buttonInput ? "button" : checkboxInput ? "checkbox" : radioInput ? "radiobutton" : "textbox", "textarea" => "textarea", "button" => "button", "progress" => "progress", "select" => "select", _ => throw Error(e.Offset, $"Unsupported element <{tag}>.") };
            var allowed = isComponent ? new[] { "id", "class", "style", "data-gubb-component" } : isFileBrowser ? new[] { "id", "class", "style", "data-gubb-filebrowser" } : (isPropertyGrid || isDataGrid || isRichTextView || isStatusBar) ? new[] { "id", "class", "style", isPropertyGrid ? "data-gubb-propertygrid" : isDataGrid ? "data-gubb-datagrid" : isRichTextView ? "data-gubb-richtextview" : "data-gubb-statusbar", (isPropertyGrid ? "data-gubb-propertygrid" : isDataGrid ? "data-gubb-datagrid" : isRichTextView ? "data-gubb-richtextview" : "data-gubb-statusbar") + "-model" } : isDomainUpDown ? new[] { "id", "class", "style", "data-gubb-domainupdown", "data-gubb-domainupdown-model" } : isBarChart ? new[] { "id", "class", "style", "data-gubb-barchart", "data-gubb-barchart-model" } : isColourField ? new[] { "id", "class", "style", "data-gubb-colourfield", "data-gubb-text" } : isScrollPanel ? new[] { "id", "class", "style", "data-gubb-scrollpanel", "data-gubb-viewport-height" } : isListView ? new[] { "id", "class", "style", "data-gubb-listview", "data-gubb-listview-model", "data-gubb-is-enabled", "data-gubb-is-tab-stop" } : isLinkLabel ? new[] { "id", "class", "style", "data-gubb-linklabel", "onclick", "data-gubb-on-click" } : isComboBox ? new[] { "id", "class", "style", "data-gubb-combobox", "data-gubb-text", "data-gubb-on-value-changed" } : isToolBar ? new[] { "id", "class", "style", "data-gubb-toolbar" } : tag switch { "input" when rangeInput => new[] { "id", "class", "type", "value", "min", "max", "step", "style", "disabled", "tabindex" }, "input" when buttonInput => new[] { "id", "class", "type", "value", "onclick", "data-gubb-on-click", "style", "disabled", "tabindex" }, "input" when checkboxInput => new[] { "id", "class", "type", "checked", "style", "disabled", "tabindex" }, "input" when radioInput => new[] { "id", "class", "type", "data-gubb-group", "checked", "style", "disabled", "tabindex" }, "input" => new[] { "id", "class", "type", "value", "placeholder", "maxlength", "size", "data-gubb-on-text-changed", "style", "disabled", "readonly", "tabindex" }, "textarea" => new[] { "id", "class", "wrap", "placeholder", "maxlength", "style", "disabled", "readonly", "tabindex" }, "button" => new[] { "id", "class", "type", "onclick", "data-gubb-on-click", "style", "disabled", "tabindex" }, "progress" => new[] { "id", "class", "value", "max", "style", "data-gubb-is-enabled" }, "select" => new[] { "id", "class", "style", "disabled", "tabindex", "data-gubb-on-selection-changed" }, "div" when isSplitContainer => new[] { "id", "class", "style", "data-gubb-splitcontainer", "data-gubb-orientation", "data-gubb-preferred-first-size", "data-gubb-first-pane-minimum", "data-gubb-second-pane-minimum", "data-gubb-divider-thickness" }, "ul" when isListBox => new[] { "id", "class", "style", "data-gubb-listbox", "data-gubb-selected-index", "data-gubb-is-enabled", "data-gubb-is-tab-stop" }, "div" when isTreeView => new[] { "id", "class", "style", "data-gubb-treeview", "data-gubb-selected-node", "data-gubb-is-enabled", "data-gubb-is-tab-stop" }, "div" when isNumericUpDown => new[] { "id", "class", "style", "data-gubb-numericupdown", "data-gubb-value", "data-gubb-minimum", "data-gubb-maximum", "data-gubb-increment", "data-gubb-is-enabled", "data-gubb-is-tab-stop", "data-gubb-on-value-changed" }, "div" when isTabView => new[] { "id", "class", "style", "data-gubb-tabview", "data-gubb-selected-index", "data-gubb-show-close-buttons", "data-gubb-allow-reordering" }, "div" when isExpander => new[] { "id", "class", "style", "data-gubb-expander", "data-gubb-caption", "data-gubb-is-expanded" }, "fieldset" when isFieldsetGroupBox => new[] { "id", "class", "style" }, "div" when isGroupBox => new[] { "id", "class", "style", "data-gubb-groupbox", "data-gubb-caption" }, "div" when tabViewPage => new[] { "id", "class", "style", "data-gubb-instance", "data-gubb-tab-title" }, "div" => new[] { "id", "class", "style", "data-gubb-instance" }, "label" => new[] { "id", "class", "style", "for", "data-gubb-is-enabled" }, "td" or "th" => new[] { "id", "class", "style", "colspan", "rowspan" }, "colgroup" or "col" => new[] { "id", "class", "style", "span" }, _ => new[] { "id", "class", "style" } };
            if (tag == "textarea") allowed = allowed.Concat(["data-gubb-on-text-changed", "data-gubb-highlight", "data-gubb-highlight-palette"]).ToArray();
            if (isScrollViewport) { kind = "scrollviewport"; allowed = ["id", "class", "style", "data-gubb-scrollviewport"]; }
            if (isScrollBar) { kind = "scrollbar"; allowed = ["id", "class", "style", "data-gubb-scrollbar", "data-gubb-viewport", "data-gubb-orientation"]; }
            if (isToggleButton) kind = "togglebutton";
            if (isToggleButton) allowed = ["id", "class", "style", "data-gubb-togglebutton", "data-gubb-is-checked", "disabled", "tabindex"];
            if (isTimePicker)
            {
                kind = "timepicker";
                allowed = ["id", "class", "style", "data-gubb-timepicker", "data-gubb-selected-time"];
            }
            if (isColourPicker)
            {
                kind = "colourpicker";
                allowed = ["id", "class", "style", "data-gubb-colourpicker", "data-gubb-selected-colour"];
            }
            if (isDatePicker)
            {
                kind = "datepicker";
                allowed = ["id", "class", "style", "data-gubb-datepicker", "data-gubb-selected-date"];
            }
            if (isCalendar)
            {
                kind = "calendar";
                allowed = ["id", "class", "style", "data-gubb-calendar", "data-gubb-calendar-model"];
            }
            if (isImage) allowed = ["id", "class", "style", "src"];
            if (isDetails) allowed = ["id", "class", "style", "open"];
            bool authoredAutofocus = e.Attributes.TryGetValue("autofocus", out var autofocusAttribute);
            if (authoredAutofocus)
            {
                if (autofocusAttribute!.Value.Length != 0 && !EqualsAsciiIgnoreCase(autofocusAttribute.Value, "autofocus"))
                    Fail(autofocusAttribute.Offset, "autofocus must be bare, empty, or exactly \"autofocus\".");
                if (kind is not ("textbox" or "textarea" or "button" or "checkbox" or "radiobutton" or "slider" or "select"))
                    Fail(autofocusAttribute.Offset, $"autofocus is unsupported for control kind '{kind}'.");
                allowed = allowed.Append("autofocus").ToArray();
                if (++autofocusCount > 1) Fail(autofocusAttribute.Offset, "A form can have only one autofocus control.");
            }
            if (authoredMenuElements.Contains(e))
            {
                if (authoredMenuBars.Contains(e)) allowed = allowed.Concat(["data-gubb-menubar", "role", "aria-label", "aria-labelledby"]).ToArray();
                else if (authoredMenuHeaders.ContainsKey(e)) allowed = allowed.Concat(["type", "role", "aria-haspopup", "aria-expanded"]).ToArray();
                else if (e.Name == "button") allowed = allowed.Concat(["type", "role", "aria-haspopup", "aria-expanded", "data-gubb-command"]).ToArray();
                else if (e.Name == "ul") allowed = allowed.Concat(["role", "aria-label", "aria-labelledby", "hidden"]).ToArray();
                else if (e.Name == "li") allowed = allowed.Concat(["role"]).ToArray();
            }
            if (depth == 0) allowed = allowed.Append("data-gubb-model").ToArray();
            if (e.IsHtmlPartialPlacementRoot) allowed = allowed.Concat(["data-gubb-model", "data-gubb-bind-model"]).ToArray();
            allowed = allowed.Concat(["data-gubb-bind-text", "data-gubb-bind-value", "data-gubb-bind-checked", "data-gubb-bind-mode"]).ToArray();
            foreach (var (name, value) in e.Attributes)
            {
                if (!allowed.Contains(name, StringComparer.OrdinalIgnoreCase)) Fail(value.Offset, $"Unsupported attribute '{name}' on <{tag}>.");
            }
            if (authoredMenuElements.Contains(e) && e.Name == "ul" && !authoredMenuBars.Contains(e) &&
                (e.Attributes.ContainsKey("id") || e.Attributes.ContainsKey("class") || e.Attributes.ContainsKey("style")))
                Fail(e.Offset, "Authored menu popups do not accept IDs, classes or CSS.");
            if (tabViewPage)
            {
                if (!e.Attributes.TryGetValue("data-gubb-tab-title", out var titleAttribute))
                    Fail(e.Offset, "A direct TabView page div requires a non-blank data-gubb-tab-title.");
                if (string.IsNullOrWhiteSpace(titleAttribute!.Value))
                    Fail(titleAttribute.Offset, "A direct TabView page div requires a non-blank data-gubb-tab-title.");
            }
            string[] tabViewTitles = [];
            int selectedTabViewIndex = 0;
            if (isTabView)
            {
                if (e.Attributes.TryGetValue("data-gubb-selected-index", out var selectedAttribute))
                {
                    string value = selectedAttribute.Value;
                    if (value.Length == 0 || value.Any(character => character is < '0' or > '9') ||
                        !int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out selectedTabViewIndex))
                        Fail(selectedAttribute.Offset, "data-gubb-selected-index must be a non-negative decimal Int32 value.");
                }
                var directText = e.Content.OfType<TextPart>().Where(text => !IsHtmlWhitespaceOnly(text.Value)).ToArray();
                if (directText.Length != 0) Fail(directText[0].Offset, "A TabView accepts only direct page div elements and ASCII formatting whitespace.");
                var pages = e.Content.OfType<Element>().ToArray();
                foreach (var page in pages)
                {
                    if (page.Name != "div") Fail(page.Offset, "A TabView accepts only direct page div elements.");
                    if (page.Attributes.TryGetValue("data-gubb-tabview", out var nestedTabViewAttribute))
                        Fail(nestedTabViewAttribute.Offset, "A TabView page must be an ordinary div; place nested TabViews inside its body.");
                    if (!page.Attributes.TryGetValue("data-gubb-tab-title", out var title))
                        Fail(page.Offset, "A direct TabView page div requires a non-blank data-gubb-tab-title.");
                    if (string.IsNullOrWhiteSpace(title!.Value))
                        Fail(title.Offset, "A direct TabView page div requires a non-blank data-gubb-tab-title.");
                }
                if (e.Attributes.ContainsKey("data-gubb-selected-index") && selectedTabViewIndex >= pages.Length)
                    Fail(e.Attributes.GetValueOrDefault("data-gubb-selected-index")?.Offset ?? e.Offset, "data-gubb-selected-index must identify an existing TabView page.");
                tabViewTitles = pages.Select(page => page.Attributes["data-gubb-tab-title"].Value).ToArray();
            }
            decimal numericValue = 0m, numericMinimum = 0m, numericMaximum = 100m, numericIncrement = 1m;
            bool? numericIsEnabled = null, numericIsTabStop = null;
            bool? treeViewIsEnabled = null, treeViewIsTabStop = null;
            bool? progressIsEnabled = null, labelIsEnabled = null;
            if (tag == "progress") progressIsEnabled = ParseBooleanAttribute(e, "data-gubb-is-enabled");
            if (tag == "label") labelIsEnabled = ParseBooleanAttribute(e, "data-gubb-is-enabled");
            if (isNumericUpDown)
            {
                numericValue = ParseNumericAttribute(e, "data-gubb-value", 0m);
                numericMinimum = ParseNumericAttribute(e, "data-gubb-minimum", 0m);
                numericMaximum = ParseNumericAttribute(e, "data-gubb-maximum", 100m);
                numericIncrement = ParseNumericAttribute(e, "data-gubb-increment", 1m);
                numericIsEnabled = ParseBooleanAttribute(e, "data-gubb-is-enabled");
                numericIsTabStop = ParseBooleanAttribute(e, "data-gubb-is-tab-stop");
                if (numericMinimum > numericMaximum || numericValue < numericMinimum || numericValue > numericMaximum || numericIncrement <= 0)
                    Fail(e.Offset, "NumericUpDown bounds must be ordered, value must be in range, and increment must be positive.");
            }
            string? splitOrientation = null;
            double? splitPreferredFirstSize = null, splitFirstMinimum = null, splitSecondMinimum = null, splitDividerThickness = null;
            if (isSplitContainer)
            {
                if (e.Attributes.TryGetValue("data-gubb-orientation", out var orientationAttribute))
                {
                    splitOrientation = orientationAttribute.Value;
                    if (splitOrientation is not ("left-right" or "top-bottom"))
                        Fail(orientationAttribute.Offset, "data-gubb-orientation must be exactly \"left-right\" or \"top-bottom\".");
                }
                splitPreferredFirstSize = ParseSplitNumber(e, "data-gubb-preferred-first-size", positive: false);
                splitFirstMinimum = ParseSplitNumber(e, "data-gubb-first-pane-minimum", positive: false);
                splitSecondMinimum = ParseSplitNumber(e, "data-gubb-second-pane-minimum", positive: false);
                splitDividerThickness = ParseSplitNumber(e, "data-gubb-divider-thickness", positive: true);
                var directText = e.Content.OfType<TextPart>().Where(text => !IsHtmlWhitespaceOnly(text.Value)).ToArray();
                if (directText.Length != 0) Fail(directText[0].Offset, "A SplitContainer accepts only two direct div panes and ASCII formatting whitespace.");
                var panes = e.Content.OfType<Element>().ToArray();
                if (panes.Length != 2 || panes.Any(pane => pane.Name != "div"))
                    Fail(e.Offset, "A SplitContainer requires exactly two direct ordinary div panes.");
            }
            if (isTreeView)
            {
                treeViewIsEnabled = ParseBooleanAttribute(e, "data-gubb-is-enabled");
                treeViewIsTabStop = ParseBooleanAttribute(e, "data-gubb-is-tab-stop");
            }
            bool textareaSoftWrap = false;
            if (tag == "textarea")
            {
                if (e.Attributes.TryGetValue("wrap", out var wrapAttribute))
                {
                    if (EqualsAsciiIgnoreCase(wrapAttribute.Value, "soft")) textareaSoftWrap = true;
                    else if (!EqualsAsciiIgnoreCase(wrapAttribute.Value, "off"))
                        Fail(wrapAttribute.Offset, "textarea wrap must be \"soft\" or \"off\".");
                }
                if (e.Attributes.TryGetValue("data-gubb-highlight", out var highlightAttribute) && highlightAttribute.Value is not ("csharp" or "html" or "css"))
                    Fail(highlightAttribute.Offset, "data-gubb-highlight must be exactly \"csharp\", \"html\", or \"css\".");
                if (e.Attributes.TryGetValue("data-gubb-highlight-palette", out var highlightPaletteAttribute))
                {
                    if (!e.Attributes.ContainsKey("data-gubb-highlight"))
                        Fail(highlightPaletteAttribute.Offset, "data-gubb-highlight-palette requires data-gubb-highlight.");
                    if (highlightPaletteAttribute.Value is not ("theme" or "light" or "dark"))
                        Fail(highlightPaletteAttribute.Offset, "data-gubb-highlight-palette must be exactly \"theme\", \"light\", or \"dark\".");
                }
            }
            if (tag == "input" && !rangeInput && !buttonInput && !checkboxInput && !radioInput && !passwordInput && !Get(e, "type", "").Equals("text", StringComparison.OrdinalIgnoreCase)) Fail(e.Attributes["type"].Offset, "Only input type=text, type=password, type=range, type=button, type=checkbox, or type=radio is supported.");
            bool isDisabled = e.Attributes.TryGetValue("disabled", out var disabledAttribute);
            if (isDisabled && disabledAttribute!.Value.Length != 0 && !EqualsAsciiIgnoreCase(disabledAttribute.Value, "disabled"))
                Fail(disabledAttribute.Offset, "disabled must be bare, empty, or exactly \"disabled\".");
            bool isChecked = false;
            if ((checkboxInput || radioInput) && e.Attributes.TryGetValue("checked", out var checkedAttribute))
            {
                isChecked = true;
                if (checkedAttribute.Value.Length != 0 && !EqualsAsciiIgnoreCase(checkedAttribute.Value, "checked"))
                    Fail(checkedAttribute.Offset, "checked must be bare, empty, or exactly \"checked\".");
            }
            bool isReadOnly = e.Attributes.TryGetValue("readonly", out var readOnlyAttribute);
            if (isReadOnly && readOnlyAttribute!.Value.Length != 0 && !EqualsAsciiIgnoreCase(readOnlyAttribute.Value, "readonly"))
                Fail(readOnlyAttribute.Offset, "readonly must be bare, empty, or exactly \"readonly\".");
            bool? isTabStop = null;
            if (e.Attributes.TryGetValue("tabindex", out var tabIndexAttribute))
            {
                if (tabIndexAttribute.Value == "0") isTabStop = true;
                else if (tabIndexAttribute.Value == "-1") isTabStop = false;
                else Fail(tabIndexAttribute.Offset, "tabindex must be exactly \"0\" or \"-1\".");
            }
            int? maxLength = null;
            if (e.Attributes.TryGetValue("maxlength", out var maxLengthAttribute))
            {
                string rawMaxLength = maxLengthAttribute.Value;
                if (rawMaxLength.Length == 0 || rawMaxLength.Any(character => character is < '0' or > '9'))
                    Fail(maxLengthAttribute.Offset, "maxlength must be a non-negative decimal Int32 value.");
                if (!int.TryParse(rawMaxLength, NumberStyles.None, CultureInfo.InvariantCulture, out int parsedMaxLength))
                    Fail(maxLengthAttribute.Offset, "maxlength must be a non-negative decimal Int32 value.");
                maxLength = parsedMaxLength;
            }
            int? sizeInCharacters = null;
            if (e.Attributes.TryGetValue("size", out var sizeAttribute))
            {
                string rawSize = sizeAttribute.Value;
                if (rawSize.Length == 0 || rawSize.Any(character => character is < '0' or > '9'))
                    Fail(sizeAttribute.Offset, "size must be a positive decimal Int32 value.");
                if (!int.TryParse(rawSize, NumberStyles.None, CultureInfo.InvariantCulture, out int parsedSize) || parsedSize == 0)
                    Fail(sizeAttribute.Offset, "size must be a positive decimal Int32 value.");
                sizeInCharacters = parsedSize;
            }
            int? tableColumnSpan = null;
            if (e.Attributes.TryGetValue("colspan", out var columnSpanAttribute))
                tableColumnSpan = ParseTableSpan(columnSpanAttribute, "colspan", 1000);
            if ((tag is "col" or "colgroup") && e.Attributes.TryGetValue("span", out var repeatSpanAttribute))
                tableColumnSpan = ParseTableSpan(repeatSpanAttribute, "span", 1000);
            int? tableRowSpan = null;
            if ((tag is "td" or "th") && e.Attributes.TryGetValue("rowspan", out var rowSpanAttribute))
                tableRowSpan = ParseTableSpan(rowSpanAttribute, "rowspan", 65534);
            int rangeValue = 50;
            int rangeMinimum = 0, rangeMaximum = 100;
            bool hasRangeMinimum = false, hasRangeMaximum = false;
            if (rangeInput)
            {
                if (e.Attributes.TryGetValue("min", out var minimumAttribute))
                {
                    if (!int.TryParse(minimumAttribute.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out rangeMinimum))
                        Fail(minimumAttribute.Offset, "Range input min must be an integral Int32 value.");
                    hasRangeMinimum = true;
                }
                if (e.Attributes.TryGetValue("max", out var maximumAttribute))
                {
                    if (!int.TryParse(maximumAttribute.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out rangeMaximum))
                        Fail(maximumAttribute.Offset, "Range input max must be an integral Int32 value.");
                    hasRangeMaximum = true;
                }
                if (rangeMinimum > rangeMaximum)
                    Fail(maximumAttribute?.Offset ?? minimumAttribute?.Offset ?? e.Offset, "Range input min must not exceed max.");
                if (e.Attributes.TryGetValue("step", out var stepAttribute) && stepAttribute.Value != "1")
                    Fail(stepAttribute.Offset, "Range input step must be omitted or exactly \"1\".");
                if (e.Attributes.TryGetValue("value", out var valueAttribute))
                {
                    if (!int.TryParse(valueAttribute.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out rangeValue))
                        Fail(valueAttribute.Offset, "Range input value must be an integral Int32 value.");
                }
                else
                {
                    rangeValue = GetRangeInputDefaultValue(rangeMinimum, rangeMaximum);
                }
            }
            int progressValue = 0;
            if (tag == "progress")
            {
                if (!e.Attributes.TryGetValue("value", out var valueAttribute)) throw Error(e.Offset, "progress requires an explicit integral Int32 value.");
                if (!int.TryParse(valueAttribute.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out progressValue)) throw Error(valueAttribute.Offset, "progress value must be an integral Int32 value.");
                if (!e.Attributes.TryGetValue("max", out var maxAttribute)) throw Error(e.Offset, "progress requires max=\"100\".");
                if (maxAttribute.Value != "100") throw Error(maxAttribute.Offset, "progress requires max=\"100\".");
                if (e.Content.Any(contentPart => contentPart is TextPart or Element)) Fail(e.Offset, "progress cannot contain fallback content.");
            }
            DropDownOptionSource[]? dropDownOptions = null;
            string[]? comboBoxItems = null;
            string comboBoxText = "";
            if (isComboBox)
            {
                comboBoxItems = ParseComboBoxItems(e);
                comboBoxText = e.Attributes.GetValueOrDefault("data-gubb-text")?.Value ?? "";
                if (!IsValidTextBoxText(comboBoxText)) Fail(e.Attributes.GetValueOrDefault("data-gubb-text")?.Offset ?? e.Offset, "data-gubb-text must be well-formed single-line text without control characters or Unicode line separators.");
            }
            if (tag == "select")
            {
                if (e.Attributes.ContainsKey("multiple")) Fail(e.Attributes["multiple"].Offset, "DropDownList does not support multiple selection.");
                if (e.Attributes.ContainsKey("size")) Fail(e.Attributes["size"].Offset, "DropDownList does not support listbox size.");
                dropDownOptions = ParseDropDownOptions(e);
            }
            bool instanceBoundary = false;
            if (e.Attributes.TryGetValue("data-gubb-instance", out var boundaryAttribute))
            {
                if (tag != "div") Fail(boundaryAttribute.Offset, "data-gubb-instance is supported only on nested div elements.");
                if (boundaryAttribute.Value != "true") Fail(boundaryAttribute.Offset, "data-gubb-instance must be exactly \"true\".");
                if (depth == 0) Fail(boundaryAttribute.Offset, "The root div already establishes the UI instance scope.");
                instanceBoundary = true;
            }
            var scopeIds = instanceBoundary || inheritedIds is null ? new HashSet<string>(StringComparer.Ordinal) : inheritedIds;
            string? id = GetNullable(e, "id");
            if (kind != "element" && string.IsNullOrWhiteSpace(id)) Fail(e.Offset, $"<{tag}> requires an id.");
            if (id is not null && !scopeIds.Add(id)) Fail(e.Attributes["id"].Offset, $"Duplicate id '{id}' within this UI instance.");
            Element? buttonIconElement = null;
            string? buttonIconPng = null, buttonIconCaption = null;
            if (kind == "button" && tag == "button" && !authoredMenuElements.Contains(e))
            {
                foreach (object part in e.Content)
                    if (part is Element child && child.Name == "img")
                    {
                        if (buttonIconElement is not null)
                            Fail(child.Offset, "A Button accepts at most one leading icon image.");
                        buttonIconElement = child;
                    }
                if (buttonIconElement is not null)
                {
                    if (!e.Attributes.TryGetValue("type", out var explicitButtonType) || !EqualsAsciiIgnoreCase(explicitButtonType.Value, "button"))
                        Fail(buttonIconElement.Offset, "A Button icon requires an ordinary <button type=\"button\">.");
                    buttonIconPng = ParseIconPng(buttonIconElement, "Button");
                    buttonIconCaption = ParseIconCaption(e, buttonIconElement, "Button");
                }
            }
            Element? labelIconElement = null;
            string? labelIconPng = null, labelIconCaption = null;
            if (kind == "label" && tag == "label")
            {
                foreach (object part in e.Content)
                    if (part is Element child && child.Name == "img")
                    {
                        if (labelIconElement is not null) Fail(child.Offset, "A Label accepts at most one leading icon image.");
                        labelIconElement = child;
                    }
                if (labelIconElement is not null)
                {
                    labelIconPng = ParseIconPng(labelIconElement, "Label");
                    labelIconCaption = ParseIconCaption(e, labelIconElement, "Label");
                    try { PlainLabelAdmission.ValidateText(labelIconCaption, "text"); }
                    catch (ArgumentException error) { FailAt(e, e.Offset, error.Message); }
                }
            }
            string? linkLabelText = null;
            if (isLinkLabel)
            {
                if (e.Content.Any(part => part is not TextPart))
                    Fail(e.Offset, "A LinkLabel span can contain decoded text only, without child elements or comments.");
                linkLabelText = string.Concat(e.Content.Cast<TextPart>().Select(part => part.Value));
                if (!LinkLabel.IsValidText(linkLabelText))
                    Fail(e.Offset, "LinkLabel text must be a single line without control characters and contain well-formed UTF-16.");
            }
            var classes = (GetNullable(e, "class") ?? "").Split([' ', '\t', '\r', '\n', '\f'], StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal).ToList();
            if (tag == "progress" && !classes.Contains("gubb-progress", StringComparer.Ordinal)) classes.Add("gubb-progress");
            if (rangeInput && !classes.Contains("gubb-slider", StringComparer.Ordinal)) classes.Add("gubb-slider");
            if (isScrollBar && !classes.Contains("gubb-scrollbar", StringComparer.Ordinal)) classes.Add("gubb-scrollbar");
            if (classes.Any(token => token.Any(char.IsWhiteSpace))) Fail(e.Attributes["class"].Offset, "Class tokens cannot contain whitespace other than ASCII HTML separators.");
            int index = nodes.Count;
            nodes.Add(null!); // Reserve preorder index before recursively compiling children.
            nodeSourceOffsets.Add((e.Offset, activeSource, activeFile, activeIncludeSite));
            if (partialNodeSources is not null && e.PartialPlacement is { } placement)
                partialNodeSources.Add((index, e.Offset, activeFile, placement, e.IsHtmlPartialPlacementRoot));
            var properties = new List<CompiledPropertyValue>(); var content = new List<CompiledContent>(); var events = new List<CompiledEventBinding>();
            if (isComponent) properties.Add(new("component-key", CompiledValue.From(componentAttribute!.Value)));
            if (authoredAutofocus) properties.Add(new("autofocus", CompiledValue.From("autofocus")));
            List<int>? eventOffsets = locations is null ? null : [];
            if (imagePayload is not null) properties.Add(new("png-base64", CompiledValue.From(imagePayload)));
            if (buttonIconPng is not null) properties.Add(new("icon-png", CompiledValue.From(buttonIconPng)));
            if (labelIconPng is not null) properties.Add(new("icon-png", CompiledValue.From(labelIconPng)));
            if (isScrollPanel) properties.Add(new("viewport-height", CompiledValue.From(scrollPanelHeight!.Value)));
            if (isScrollBar)
            {
                properties.Add(new("viewport-id", CompiledValue.From(scrollBarTarget!)));
                properties.Add(new("orientation", CompiledValue.From(scrollBarOrientation!)));
            }
            if (isFieldsetGroupBox && e.Legend is not null)
                properties.Add(new("caption", CompiledValue.From(fieldsetCaption!)));
            else if (isGroupBox && e.Attributes.TryGetValue("data-gubb-caption", out var captionAttribute))
                properties.Add(new("caption", CompiledValue.From(captionAttribute.Value)));
            if (expanderCaption is not null)
                properties.Add(new("caption", CompiledValue.From(expanderCaption)));
            if (expanderIsExpanded is bool expanded)
                properties.Add(new("is-expanded", CompiledValue.From(expanded)));
            if (isNumericUpDown)
            {
                properties.Add(new("value", CompiledValue.FromDecimal(numericValue)));
                properties.Add(new("minimum", CompiledValue.FromDecimal(numericMinimum)));
                properties.Add(new("maximum", CompiledValue.FromDecimal(numericMaximum)));
                properties.Add(new("increment", CompiledValue.FromDecimal(numericIncrement)));
                if (numericIsEnabled is bool enabled) properties.Add(new("is-enabled", CompiledValue.From(enabled)));
                if (numericIsTabStop is bool tabStop) properties.Add(new("is-tab-stop", CompiledValue.From(tabStop)));
            }
            if (isSplitContainer)
            {
                if (splitOrientation is not null) properties.Add(new("orientation", CompiledValue.From(splitOrientation)));
                if (splitPreferredFirstSize is double preferred) properties.Add(new("preferred-first-size", CompiledValue.From(preferred)));
                if (splitFirstMinimum is double firstMinimum) properties.Add(new("first-pane-minimum", CompiledValue.From(firstMinimum)));
                if (splitSecondMinimum is double secondMinimum) properties.Add(new("second-pane-minimum", CompiledValue.From(secondMinimum)));
                if (splitDividerThickness is double dividerThickness) properties.Add(new("divider-thickness", CompiledValue.From(dividerThickness)));
            }
            TreeViewModel? treeViewModel = isTreeView ? ParseTreeViewModel(e) : null;
            ListBoxModel? listBoxModel = isListBox ? ParseListBoxModel(e) : null;
            ListViewCompiledModel? listViewModel = isListView ? ParseListViewModel(e) : null;
            if (isDisabled) properties.Add(new("is-enabled", CompiledValue.From(false)));
            if (authoredMenuBars.Contains(e)) properties.Add(new("authored-menu-layout", CompiledValue.From("bar")));
            else if (authoredMenuTopItems.Contains(e)) properties.Add(new("authored-menu-layout", CompiledValue.From("item")));
            if (authoredMenuHeaders.TryGetValue(e, out AuthoredMenuModel? authoredMenu))
                properties.Add(new("authored-menu", CompiledValue.From(authoredMenu.ToCanonicalJson())));
            if (radioInput) properties.Add(new("group-key", CompiledValue.From(radioGroupKey!)));
            if (isChecked) properties.Add(new("is-checked", CompiledValue.From(true)));
            if (passwordInput) properties.Add(new("is-password", CompiledValue.From(true)));
            if (isReadOnly) properties.Add(new("is-read-only", CompiledValue.From(true)));
            if (isTabStop is bool authoredTabStop) properties.Add(new("is-tab-stop", CompiledValue.From(authoredTabStop)));
            if (maxLength is int authoredMaxLength) properties.Add(new("max-length", CompiledValue.From((double)authoredMaxLength)));
            if (sizeInCharacters is int authoredSize) properties.Add(new("size-in-characters", CompiledValue.From((double)authoredSize)));
            if (tableColumnSpan is int authoredColumnSpan) properties.Add(new("table-column-span", CompiledValue.From((double)authoredColumnSpan)));
            if (tableRowSpan is int authoredRowSpan) properties.Add(new("table-row-span", CompiledValue.From((double)authoredRowSpan)));
            if (isTabView)
            {
                properties.Add(new("page-titles", CompiledValue.From(JsonSerializer.Serialize(tabViewTitles))));
                if (e.Attributes.ContainsKey("data-gubb-selected-index"))
                    properties.Add(new("selected-index", CompiledValue.From((double)selectedTabViewIndex)));
                if (ParseBooleanAttribute(e, "data-gubb-show-close-buttons") is bool showCloseButtons)
                    properties.Add(new("show-close-buttons", CompiledValue.From(showCloseButtons)));
                if (ParseBooleanAttribute(e, "data-gubb-allow-reordering") is bool allowReordering)
                    properties.Add(new("allow-reordering", CompiledValue.From(allowReordering)));
            }
            if (dropDownOptions is not null)
                properties.Add(new("options", CompiledValue.From(JsonSerializer.Serialize(dropDownOptions.Select(option => new { text = option.RawText, value = option.Value, selected = option.Selected })))));
            if (comboBoxItems is not null)
            {
                string model = JsonSerializer.Serialize(new { items = comboBoxItems, text = comboBoxText });
                if (System.Text.Encoding.UTF8.GetByteCount(model) > 1024 * 1024)
                    Fail(e.Offset, "ComboBox model exceeds the compiled String byte limit.");
                properties.Add(new("model", CompiledValue.From(model)));
            }
            if (treeViewModel is not null)
            {
                string model = JsonSerializer.Serialize(treeViewModel);
                if (System.Text.Encoding.UTF8.GetByteCount(model) > 1024 * 1024)
                    Fail(e.Offset, "TreeView model exceeds the compiled String byte limit.");
                properties.Add(new("model", CompiledValue.From(model)));
                if (treeViewIsEnabled is bool enabled) properties.Add(new("is-enabled", CompiledValue.From(enabled)));
                if (treeViewIsTabStop is bool tabStop) properties.Add(new("is-tab-stop", CompiledValue.From(tabStop)));
            }
            if (listBoxModel is not null)
            {
                string model = JsonSerializer.Serialize(new
                {
                    items = listBoxModel.items,
                    selectedIndex = listBoxModel.selectedIndex
                });
                if (System.Text.Encoding.UTF8.GetByteCount(model) > 1024 * 1024)
                    Fail(e.Offset, "ListBox model exceeds the compiled String byte limit.");
                properties.Add(new("model", CompiledValue.From(model)));
                if (ParseBooleanAttribute(e, "data-gubb-is-enabled") is bool listBoxIsEnabled)
                    properties.Add(new("is-enabled", CompiledValue.From(listBoxIsEnabled)));
                if (ParseBooleanAttribute(e, "data-gubb-is-tab-stop") is bool listBoxIsTabStop)
                    properties.Add(new("is-tab-stop", CompiledValue.From(listBoxIsTabStop)));
            }
            if (listViewModel is not null)
            {
                string model = listViewModel.ToCanonicalJson();
                if (System.Text.Encoding.UTF8.GetByteCount(model) > 1024 * 1024)
                    Fail(e.Attributes["data-gubb-listview-model"].Offset, "ListView model exceeds the compiled String byte limit.");
                properties.Add(new("model", CompiledValue.From(model)));
                if (ParseBooleanAttribute(e, "data-gubb-is-enabled") is bool enabled)
                    properties.Add(new("is-enabled", CompiledValue.From(enabled)));
                if (ParseBooleanAttribute(e, "data-gubb-is-tab-stop") is bool tabStop)
                    properties.Add(new("is-tab-stop", CompiledValue.From(tabStop)));
            }
            if (progressIsEnabled is bool progressEnabled) properties.Add(new("is-enabled", CompiledValue.From(progressEnabled)));
            if (labelIsEnabled is bool authoredLabelEnabled) properties.Add(new("is-enabled", CompiledValue.From(authoredLabelEnabled)));
            if (isLinkLabel) properties.Add(new("text", CompiledValue.From(linkLabelText!)));
            if (isColourField && e.Attributes.TryGetValue("data-gubb-text", out var colourFieldTextAttribute))
            {
                if (!IsValidTextBoxText(colourFieldTextAttribute.Value))
                    Fail(colourFieldTextAttribute.Offset, "data-gubb-text must be well-formed single-line text without control characters or Unicode line separators.");
                properties.Add(new("text", CompiledValue.From(colourFieldTextAttribute.Value)));
            }
            if (selectedTime is not null) properties.Add(new("selected-time", CompiledValue.From(selectedTime)));
            if (selectedColour is RgbColor colourPickerValue)
                properties.Add(new("selected-colour", CompiledValue.From(colourPickerValue)));
            if (selectedDate is DateOnly datePickerValue)
                properties.Add(new("selected-date", CompiledValue.From(datePickerValue.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))));
            if (calendarModel is not null) properties.Add(new("model", CompiledValue.From(calendarModel)));
            if (isPropertyGrid || isDataGrid || isRichTextView || isStatusBar || isDomainUpDown || isBarChart)
                properties.Add(new("model", CompiledValue.From(authoredModel!)));

            if (isToggleButton && toggleButtonIsChecked is bool checkedState) properties.Add(new("is-checked", CompiledValue.From(checkedState)));
            if (tag == "label" && e.Attributes.TryGetValue("for", out var labelForAttribute))
                properties.Add(new("label-for", CompiledValue.From(labelForAttribute.Value)));
            if (tag == "textarea")
            {
                properties.Add(new("text", CompiledValue.From(string.Concat(e.Content.OfType<TextPart>().Select(text => text.Value)))));
                if (textareaSoftWrap) properties.Add(new("word-wrap", CompiledValue.From(true)));
                if (e.Attributes.TryGetValue("data-gubb-highlight", out var highlightAttribute))
                {
                    properties.Add(new("highlight-language", CompiledValue.From(highlightAttribute.Value)));
                    if (e.Attributes.TryGetValue("data-gubb-highlight-palette", out var paletteAttribute))
                        properties.Add(new("highlight-palette", CompiledValue.From(paletteAttribute.Value)));
                }
            }
            if (e.Attributes.TryGetValue("placeholder", out var placeholderAttribute))
            {
                if (kind == "textbox" && !IsValidTextBoxText(placeholderAttribute.Value))
                    Fail(placeholderAttribute.Offset, "TextBox placeholder must contain well-formed UTF-16 without control characters or Unicode line separators.");
                if (kind != "textbox" && !IsWellFormedUtf16(placeholderAttribute.Value))
                    Fail(placeholderAttribute.Offset, "Placeholder must contain well-formed UTF-16.");
                properties.Add(new("placeholder", CompiledValue.From(placeholderAttribute.Value)));
            }
            if (tag == "progress") properties.Add(new("value", CompiledValue.From((double)progressValue)));
            if (rangeInput)
            {
                if (hasRangeMinimum) properties.Add(new("minimum", CompiledValue.From((double)rangeMinimum)));
                if (hasRangeMaximum) properties.Add(new("maximum", CompiledValue.From((double)rangeMaximum)));
                properties.Add(new("value", CompiledValue.From((double)rangeValue)));
            }
            if (tag == "input" && !rangeInput && !buttonInput && !checkboxInput && !radioInput)
            {
                string input = Get(e, "value", "");
                if (!IsValidTextBoxText(input)) Fail(e.Attributes.GetValueOrDefault("value")?.Offset ?? e.Offset, "TextBox value must contain well-formed UTF-16 without control characters or Unicode line separators.");
                properties.Add(new("text", CompiledValue.From(input)));
            }
            string? buttonInputCaption = null;
            if (buttonInput)
            {
                buttonInputCaption = Get(e, "value", "");
                if (buttonInputCaption.Any(ch => char.IsControl(ch) || ch is '\u2028' or '\u2029'))
                    Fail(e.Attributes.GetValueOrDefault("value")?.Offset ?? e.Offset, "Button input value cannot contain control characters, U+2028, or U+2029.");
            }
            if (kind is "button" or "linklabel")
            {
                bool hasLegacyClick = e.Attributes.TryGetValue("onclick", out var legacyClickAttribute);
                bool hasGubbClick = e.Attributes.TryGetValue("data-gubb-on-click", out var gubbClickAttribute);
                if (hasLegacyClick && hasGubbClick)
                    Fail(gubbClickAttribute!.Offset, "Declare either onclick or data-gubb-on-click, not both.");
                var clickAttribute = hasGubbClick ? gubbClickAttribute : legacyClickAttribute;
                string clickAttributeName = hasGubbClick ? "data-gubb-on-click" : "onclick";
                if (kind == "linklabel" || buttonInput)
                {
                    string handler = clickAttribute is null ? Required(e, "onclick") : Required(e, clickAttributeName);
                    events.Add(new("Click", handler));
                    eventOffsets?.Add(clickAttribute!.Offset);
                }
                else if (clickAttribute is not null)
                {
                    events.Add(new("Click", Required(e, clickAttributeName)));
                    eventOffsets?.Add(clickAttribute.Offset);
                }
            }
            if ((kind is "textbox" or "textarea") && e.Attributes.TryGetValue("data-gubb-on-text-changed", out var textChangedAttribute))
            {
                if (string.IsNullOrWhiteSpace(textChangedAttribute.Value))
                    Fail(textChangedAttribute.Offset, "data-gubb-on-text-changed requires a non-blank handler key.");
                events.Add(new("TextChanged", textChangedAttribute.Value));
                eventOffsets?.Add(textChangedAttribute.Offset);
            }
            if (tag == "select" && e.Attributes.TryGetValue("data-gubb-on-selection-changed", out var selectionChangedAttribute))
            {
                if (string.IsNullOrWhiteSpace(selectionChangedAttribute.Value))
                    Fail(selectionChangedAttribute.Offset, "data-gubb-on-selection-changed requires a non-blank handler key.");
                events.Add(new("SelectionChanged", selectionChangedAttribute.Value));
                eventOffsets?.Add(selectionChangedAttribute.Offset);
            }
            if (isNumericUpDown && e.Attributes.TryGetValue("data-gubb-on-value-changed", out var numericValueChangedAttribute))
            {
                if (string.IsNullOrWhiteSpace(numericValueChangedAttribute.Value))
                    Fail(numericValueChangedAttribute.Offset, "data-gubb-on-value-changed requires a non-blank handler key.");
                events.Add(new("ValueChanged", numericValueChangedAttribute.Value));
                eventOffsets?.Add(numericValueChangedAttribute.Offset);
            }
            if (isComboBox && e.Attributes.TryGetValue("data-gubb-on-value-changed", out var comboBoxValueChangedAttribute))
            {
                if (string.IsNullOrWhiteSpace(comboBoxValueChangedAttribute.Value))
                    Fail(comboBoxValueChangedAttribute.Offset, "data-gubb-on-value-changed requires a non-blank handler key.");
                if (!CompiledUiCodec.IsRepresentableSymbolicHandlerKey(comboBoxValueChangedAttribute.Value))
                    Fail(comboBoxValueChangedAttribute.Offset, "data-gubb-on-value-changed requires a representable handler key.");
                events.Add(new("ValueChanged", comboBoxValueChangedAttribute.Value));
                eventOffsets?.Add(comboBoxValueChangedAttribute.Offset);
            }
            List<int>? inlineOffsets = null;
            List<CompiledStyleValue> inline = e.Attributes.TryGetValue("style", out var styleAttribute)
                ? ParseInlineDeclarations(styleAttribute, out inlineOffsets)
                : [];
            if (isComponent)
            {
            }
            else if (isImage)
            {
                // PNG bytes are compiled metadata; the void img contributes no authored content.
            }
            else if (isColourField || isTimePicker || isColourPicker || isDatePicker || isCalendar)
            {
                if (e.Content.Any(part => part is not TextPart text || !IsHtmlWhitespaceOnly(text.Value)))
                    Fail(e.Offset, "A ColourField, TimePicker, ColourPicker, DatePicker or Calendar accepts only ASCII formatting whitespace and cannot contain comments or child elements.");
            }
            else if (isScrollBar || isPropertyGrid || isDataGrid || isRichTextView || isStatusBar || isDomainUpDown || isBarChart)
            {
                if (e.Content.Any(part => part is not TextPart text || !IsHtmlWhitespaceOnly(text.Value)))
                    Fail(e.Offset, "A compiled leaf accepts only ASCII formatting whitespace and cannot contain comments or child elements.");
            }
            else if (isListView)
            {
                if (e.Content.Any(part => part is not TextPart text || !IsHtmlWhitespaceOnly(text.Value)))
                    Fail(e.Offset, "A ListView accepts ASCII formatting whitespace only and cannot contain comments or child elements.");
            }
            else if (isTreeView)
            {
                // Model divs are metadata, not compiled UI children or source-map records.
            }
            else if (isFileBrowser)
            {
                foreach (object part in e.Content)
                {
                    if (part is TextPart text)
                    {
                        if (!IsHtmlWhitespaceOnly(text.Value))
                            Fail(text.Offset, "A FileBrowser accepts ASCII formatting whitespace only and cannot contain authored text.");
                    }
                    else if (part is OwnedHtmlFragmentParser.CommentBoundary comment)
                        Fail(comment.Offset, "A FileBrowser cannot contain comments.");
                    else if (part is Element child)
                        Fail(child.Offset, "A FileBrowser cannot contain authored child elements.");
                }
            }
            else if (isListBox)
            {
                // List items are metadata, not compiled UI children or source-map records.
            }
            else if (isGroupBox || isExpander || isScrollPanel || isScrollViewport)
            {
                foreach (var part in e.Content)
                {
                    if (part is TextPart text)
                    {
                        if (!IsHtmlWhitespaceOnly(text.Value))
                            Fail(text.Offset, isScrollPanel
                                ? "A ScrollPanel accepts only child elements and ASCII formatting whitespace."
                                : isExpander
                                ? "An Expander accepts only child elements and ASCII formatting whitespace."
                                : "A GroupBox accepts only child elements and ASCII formatting whitespace.");
                    }
                    else if (part is Element child)
                        content.Add(CompiledContent.Child(MakeNode(child, depth + 1, scopeIds)));
                }
                if (isScrollViewport && content.Count != 1) Fail(e.Offset, "A ScrollViewport requires exactly one authored element child.");
            }
            else if (authoredMenuTopItems.Contains(e))
            {
                foreach (var part in e.Content)
                {
                    if (part is TextPart text)
                    {
                        if (!IsHtmlWhitespaceOnly(text.Value)) Fail(text.Offset, "A menu header li accepts only its header button, popup list and ASCII formatting whitespace.");
                    }
                    else if (part is Element child && child.Name == "button")
                        content.Add(CompiledContent.Child(MakeNode(child, depth + 1, scopeIds)));
                    else if (part is Element popup && popup.Name == "ul") { }
                    else Fail(part is Element element ? element.Offset : e.Offset, "A menu header li contains unsupported markup.");
                }
            }
            else if (isToolBar)
            {
                int buttonCount = 0;
                foreach (var part in e.Content)
                {
                    if (part is TextPart text)
                    {
                        if (!IsHtmlWhitespaceOnly(text.Value))
                            Fail(text.Offset, "A ToolBar accepts only direct button elements and ASCII formatting whitespace.");
                    }
                    else if (part is Element child && child.Name == "button")
                    {
                        if (++buttonCount > 256)
                            Fail(child.Offset, "A ToolBar cannot contain more than 256 direct buttons.");
                        int childIndex = MakeNode(child, depth + 1, scopeIds);
                        if (nodes[childIndex].Kind != "button")
                            Fail(child.Offset, "A ToolBar accepts only ordinary direct Button elements and ASCII formatting whitespace.");
                        content.Add(CompiledContent.Child(childIndex));
                    }
                    else
                        Fail(part is Element element ? element.Offset : e.Offset, "A ToolBar accepts only direct literal button elements and ASCII formatting whitespace.");
                }
            }
            else if (isSplitContainer)
            {
                foreach (var child in e.Content.OfType<Element>())
                {
                    int childIndex = MakeNode(child, depth + 1, scopeIds);
                    if (nodes[childIndex].Kind != "element")
                        Fail(child.Offset, "A SplitContainer pane must be an ordinary div element.");
                    content.Add(CompiledContent.Child(childIndex));
                }
            }
            else if (isNumericUpDown)
            {
                if (e.Content.Any(part => part is Element || part is TextPart text && !IsHtmlWhitespaceOnly(text.Value)))
                    Fail(e.Offset, "A NumericUpDown accepts formatting whitespace only and cannot contain child elements.");
            }
            else if (buttonInput)
            {
                if (e.Content.Any(x => x is TextPart or Element)) Fail(e.Offset, "An input button cannot contain content.");
                content.Add(CompiledContent.TextRun(buttonInputCaption!));
            }
            else if (radioInput)
            {
                if (e.Content.Any(part => part is not TextPart text || !IsHtmlWhitespaceOnly(text.Value)))
                    Fail(e.Offset, "A radio input accepts ASCII formatting whitespace only and cannot contain comments or child elements.");
            }
            else if (checkboxInput && e.Content.Any(x => x is TextPart or Element))
            {
                Fail(e.Offset, "A checkbox input cannot contain content.");
            }
            else if (tag == "textarea")
            {
                if (e.Content.Any(part => part is Element)) Fail(e.Offset, "textarea can contain text only.");
            }
            else if (kind == "togglebutton")
            {
                if (e.Content.Any(part => part is not TextPart))
                    Fail(e.Offset, "A ToggleButton accepts decoded text only, without child elements or comments.");
                string caption = Normalize(string.Concat(e.Content.Cast<TextPart>().Select(part => part.Value)));
                content.Add(CompiledContent.TextRun(caption));
            }
            else if (kind == "linklabel")
            {
                // The exact decoded text was validated above and is stored as a property.
            }
            else if (buttonIconElement is not null)
            {
                content.Add(CompiledContent.TextRun(buttonIconCaption!));
            }
            else if (labelIconElement is not null)
            {
                content.Add(CompiledContent.TextRun(labelIconCaption!));
            }
            else if (kind == "label" || kind == "button")
            {
                var text = string.Concat(e.Content.OfType<TextPart>().Select(x => x.Value));
                if (e.Content.Any(x => x is Element)) Fail(e.Offset, $"<{tag}> cannot contain elements.");
                if (kind == "label") ValidateWhitespaceGraphemeBoundary(text, e.Offset);
                string normalizedText = Normalize(text);
                if (kind == "label")
                {
                    ValidateWhitespaceGraphemeBoundary(normalizedText, e.Offset);
                    try { PlainLabelAdmission.ValidateText(normalizedText, "text"); }
                    catch (ArgumentException error) { FailAt(e, e.Offset, error.Message); }
                }
                content.Add(CompiledContent.TextRun(normalizedText));
            }
            else if (tag == "select" || isComboBox)
            {
                // Option records are source metadata, not compiled UI children.
            }
            else
            {
                var childElements = e.Content.OfType<Element>().ToArray();
                if (tag is "ul" or "ol" && (e.Content.OfType<TextPart>().Any(text => !IsHtmlWhitespaceOnly(text.Value)) ||
                    childElements.Any(child => child.Name != "li")))
                    Fail(e.Offset, $"<{tag}> accepts only li elements and ASCII formatting whitespace.");
                if (tag == "dl") ValidateDescriptionList(e);
                if (tag == "figure") ValidateFigure(e);
                bool paragraph = tag is "p" or "span" or "pre" or "code" or "kbd" or "samp" or "dt" || e.Content.OfType<TextPart>().Any(text => !IsHtmlWhitespaceOnly(text.Value)) ||
                    childElements.Any(child => IsTechnicalPhrasingTag(child.Name));
                if (paragraph)
                {
                    bool mixedFlow = tag is not ("p" or "span" or "pre" or "code" or "kbd" or "samp" or "dt") && childElements.Any(candidate => !IsTechnicalPhrasingTag(candidate.Name));
                    foreach (var part in e.Content)
                    {
                        if (part is TextPart text) content.Add(CompiledContent.TextRun(text.Value));
                        else if (part is Element child)
                        {
                            if (!mixedFlow && !IsTechnicalPhrasingTag(child.Name))
                                Fail(child.Offset, "Text paragraphs contain only ordered text, nested spans, code, kbd, samp, and br elements.");
                            content.Add(CompiledContent.Child(MakeNode(child, depth + 1, scopeIds, tabViewPage: isTabView)));
                        }
                    }
                }
                else foreach (var part in e.Content)
                    if (part is Element child) content.Add(CompiledContent.Child(MakeNode(child, depth + 1, scopeIds, tabViewPage: isTabView)));
                    else if (part is TextPart text && !isTabView) content.Add(CompiledContent.TextRun(text.Value));
            }
            nodes[index] = new(kind, id, tag, classes, properties, inline, content, events, instanceBoundary);
            if (isFileBrowser && ++fileBrowserCount == 2)
            {
                duplicateFileBrowserLocation = e.PartialPlacement is { } browserPlacement
                    ? (browserPlacement.CallerPath, source, browserPlacement.IncludeOffset, browserPlacement.IncludeSite)
                    : (activeFile, activeSource, fileBrowserAttribute!.Offset, activeIncludeSite);
            }
            if (locations is not null)
            {
                AddSourceLocation(CompiledSourceRecordKind.Node, index, 0, e.Offset);
                for (int i = 0; i < inline.Count; i++) AddSourceLocation(CompiledSourceRecordKind.InlineDeclaration, index, i, inlineOffsets![i]);
                for (int i = 0; i < events.Count; i++) AddSourceLocation(CompiledSourceRecordKind.EventBinding, index, i, eventOffsets![i]);
            }
            return index;
        }

        TreeViewModel ParseTreeViewModel(Element treeView)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            int entryCount = 0;
            TreeViewNode[] roots = ParseEntries(treeView, 1);
            string? selected = treeView.Attributes.GetValueOrDefault("data-gubb-selected-node")?.Value;
            if (selected is not null && (!ValidTreeKey(selected) || !keys.Contains(selected)))
                Fail(treeView.Attributes["data-gubb-selected-node"].Offset, "data-gubb-selected-node must name an existing TreeView node key.");
            return new(roots, selected);

            TreeViewNode[] ParseEntries(Element parent, int level)
            {
                var entries = new List<TreeViewNode>();
                foreach (var part in parent.Content)
                {
                    if (part is TextPart text)
                    {
                        if (!IsHtmlWhitespaceOnly(text.Value))
                            Fail(text.Offset, "A TreeView accepts only model div elements and ASCII formatting whitespace.");
                        continue;
                    }
                    if (part is not Element entry)
                    {
                        Fail(parent.Offset, "A TreeView accepts only model div elements and ASCII formatting whitespace.");
                        continue;
                    }
                    if (entry.Name != "div")
                    {
                        Fail(entry.Offset, "A TreeView accepts only model div elements and ASCII formatting whitespace.");
                        continue;
                    }
                    if (level > 16) Fail(entry.Offset, "A TreeView model cannot exceed 16 levels.");
                    entryCount++;
                    if (entryCount > 256) Fail(entry.Offset, "A TreeView model cannot exceed 256 entries.");
                    foreach (var (attributeName, attribute) in entry.Attributes)
                        if (attributeName is not ("data-gubb-tree-node" or "data-gubb-text" or "data-gubb-expanded"))
                            Fail(attribute.Offset, $"Unsupported attribute '{attributeName}' on a TreeView model div.");
                    if (!entry.Attributes.TryGetValue("data-gubb-tree-node", out var keyAttribute))
                        Fail(entry.Offset, "A TreeView model div requires data-gubb-tree-node.");
                    var keySource = keyAttribute!;
                    string key = keySource.Value;
                    if (!ValidTreeKey(key)) Fail(keySource.Offset, "TreeView node keys must be non-blank, well-formed single-line text.");
                    if (!keys.Add(key)) Fail(keySource.Offset, $"Duplicate TreeView node key '{key}'.");
                    if (!entry.Attributes.TryGetValue("data-gubb-text", out var textAttribute))
                        Fail(entry.Offset, "A TreeView model div requires data-gubb-text.");
                    var captionSource = textAttribute!;
                    string caption = captionSource.Value;
                    if (!IsValidTextBoxText(caption)) Fail(captionSource.Offset, "TreeView node text must be well-formed single-line text without control characters or Unicode line separators.");
                    bool expanded = false;
                    if (entry.Attributes.TryGetValue("data-gubb-expanded", out var expandedAttribute))
                    {
                        var expandedSource = expandedAttribute!;
                        if (expandedSource.Value == "true") expanded = true;
                        else if (expandedSource.Value != "false") Fail(expandedSource.Offset, "data-gubb-expanded must be exactly \"true\" or \"false\".");
                    }
                    TreeViewNode[] children = ParseEntries(entry, level + 1);
                    entries.Add(new(key, caption, expanded, children));
                }
                return entries.ToArray();
            }
        }

        ListBoxModel ParseListBoxModel(Element listBox)
        {
            var items = new List<string>();
            foreach (var part in listBox.Content)
            {
                if (part is TextPart text)
                {
                    if (!IsHtmlWhitespaceOnly(text.Value))
                        Fail(text.Offset, "A ListBox accepts only direct li items and ASCII formatting whitespace.");
                    continue;
                }
                if (part is not Element item)
                {
                    Fail(listBox.Offset, "A ListBox accepts only direct li items and ASCII formatting whitespace.");
                    continue;
                }
                if (item.Name != "li")
                    Fail(item.Offset, "A ListBox accepts only direct li items and ASCII formatting whitespace.");
                if (item.Attributes.Count != 0)
                    Fail(item.Offset, "A ListBox item cannot have attributes.");
                if (item.Content.Any(child => child is not TextPart))
                    Fail(item.Offset, "A ListBox item can contain text only.");
                string caption = string.Concat(item.Content.OfType<TextPart>().Select(text => text.Value));
                if (!ListBoxCompiledModel.IsValidText(caption))
                    Fail(item.Offset, "ListBox item text must be well-formed single-line text without control characters, Unicode line separators, or noncharacters.");
                if (items.Count >= 256)
                    Fail(item.Offset, "A ListBox cannot contain more than 256 initial items.");
                items.Add(caption);
            }
            int? selectedIndex = null;
            if (listBox.Attributes.TryGetValue("data-gubb-selected-index", out var selectedAttribute))
            {
                string value = selectedAttribute.Value;
                int parsed = -1;
                if (value.Length == 0 || value.Any(character => character is < '0' or > '9') ||
                    !int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out parsed))
                    Fail(selectedAttribute.Offset, "data-gubb-selected-index must be a non-negative decimal Int32 value.");
                if (parsed >= items.Count)
                    Fail(selectedAttribute.Offset, "data-gubb-selected-index must identify an existing ListBox item.");
                selectedIndex = parsed;
            }
            return new(items.ToArray(), selectedIndex);
        }

        ListViewCompiledModel ParseListViewModel(Element listView)
        {
            if (!listView.Attributes.TryGetValue("data-gubb-listview-model", out var modelAttribute))
                Fail(listView.Offset, "A ListView requires data-gubb-listview-model JSON.");
            try { return ListViewCompiledModel.Parse(modelAttribute!.Value); }
            catch (InvalidDataException error) { Fail(modelAttribute!.Offset, error.Message); throw; }
        }

        decimal ParseNumericAttribute(Element element, string name, decimal fallback)
        {
            if (!element.Attributes.TryGetValue(name, out var attribute)) return fallback;
            if (!NumericText.TryParse(attribute.Value, CultureInfo.InvariantCulture, out decimal value, out _))
                Fail(attribute.Offset, $"{name} must be a representable decimal value without whitespace, grouping, or exponent notation.");
            return value;
        }

        double? ParseSplitNumber(Element element, string name, bool positive)
        {
            if (!element.Attributes.TryGetValue(name, out var attribute)) return null;
            if (!double.TryParse(attribute.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ||
                !double.IsFinite(value) || (positive ? value <= 0 : value < 0))
                Fail(attribute.Offset, positive
                    ? $"{name} must be a finite number greater than zero."
                    : $"{name} must be a finite non-negative number.");
            return value;
        }

        bool? ParseBooleanAttribute(Element element, string name)
        {
            if (!element.Attributes.TryGetValue(name, out var attribute)) return null;
            if (attribute.Value == "true") return true;
            if (attribute.Value == "false") return false;
            Fail(attribute.Offset, $"{name} must be exactly \"true\" or \"false\".");
            return null;
        }

        static bool ValidTreeKey(string value) => !string.IsNullOrWhiteSpace(value) && IsValidTextBoxText(value);

        void ValidateTableStructure(Element root)
        {
            Visit(root, null);

            void Visit(Element element, Element? parent)
            {
                string oldSource = activeSource, oldFile = activeFile;
                string? oldIdentity = activeIdentity, oldIncludeSite = activeIncludeSite;
                activeSource = element.Origin?.Text ?? source;
                activeFile = element.Origin?.File ?? (documentIdentity ?? file);
                activeIdentity = element.Origin?.Identity ?? documentIdentity;
                activeIncludeSite = element.IncludeSite;
                try { VisitCore(element, parent); }
                finally
                {
                    activeSource = oldSource; activeFile = oldFile; activeIdentity = oldIdentity; activeIncludeSite = oldIncludeSite;
                }
            }

            void VisitCore(Element element, Element? parent)
            {
                string tag = element.Name;
                if ((tag is "thead" or "tbody" or "tfoot") && parent?.Name != "table")
                    Fail(element.Offset, $"<{tag}> must be a direct child of table.");
                if (tag == "colgroup" && parent?.Name != "table")
                    Fail(element.Offset, "<colgroup> must be a direct child of table.");
                if (tag == "col" && parent?.Name != "colgroup")
                    Fail(element.Offset, "<col> must be a direct child of colgroup.");
                if (tag == "tr" && parent?.Name is not ("table" or "thead" or "tbody" or "tfoot"))
                    Fail(element.Offset, "<tr> must be a direct child of table or a table row group.");
                if ((tag is "td" or "th") && parent?.Name != "tr")
                    Fail(element.Offset, $"<{tag}> must be a direct child of tr.");
                var children = element.Content.OfType<Element>().ToArray();
                if (tag == "colgroup" && element.Attributes.TryGetValue("span", out var groupSpan))
                {
                    _ = ParseTableSpan(groupSpan, "span", 1000);
                    if (children.Any(child => child.Name == "col"))
                        Fail(groupSpan.Offset, "colgroup span cannot be used when the group contains col elements.");
                }

                bool tableRole = tag is "table" or "colgroup" or "thead" or "tbody" or "tfoot" or "tr" or "col";
                if (tableRole && element.Content.OfType<TextPart>().Any(text => !IsHtmlWhitespaceOnly(text.Value)))
                    Fail(element.Offset, $"<{tag}> accepts only ASCII formatting whitespace between table structure elements.");
                if (tag == "table")
                {
                    bool hasGroups = children.Any(child => child.Name is "thead" or "tbody" or "tfoot");
                    bool rowGroupsStarted = false;
                    foreach (var child in children)
                    {
                        if (child.Name == "colgroup")
                        {
                            if (rowGroupsStarted) Fail(child.Offset, "colgroup elements must precede table rows and row groups.");
                            continue;
                        }
                        rowGroupsStarted = true;
                        if (hasGroups
                            ? child.Name is not ("thead" or "tbody" or "tfoot")
                            : child.Name != "tr")
                            Fail(child.Offset, "table accepts column groups followed by rows or row groups, but not a mixture.");
                    }
                    if (children.Any(child => child.Name is not ("colgroup" or "thead" or "tbody" or "tfoot" or "tr")))
                        Fail(element.Offset, "table accepts rows or row groups, but not a mixture.");
                    int phase = 0, headerCount = 0, footerCount = 0;
                    foreach (var child in children)
                    {
                        if (child.Name == "colgroup") continue;
                        if (child.Name == "thead")
                        {
                            if (++headerCount > 1 || phase != 0) Fail(child.Offset, "table accepts one optional thead before body and footer groups.");
                            phase = 1;
                        }
                        else if (child.Name == "tbody")
                        {
                            if (phase > 1) Fail(child.Offset, "tbody groups must precede the optional tfoot.");
                            phase = 1;
                        }
                        else if (child.Name == "tfoot")
                        {
                            if (++footerCount > 1) Fail(child.Offset, "table accepts at most one tfoot.");
                            phase = 2;
                        }
                    }
                }
                else if (tag is "thead" or "tbody" or "tfoot")
                {
                    if (children.Any(child => child.Name != "tr")) Fail(element.Offset, $"<{tag}> accepts only tr elements and ASCII formatting whitespace.");
                }
                else if (tag == "colgroup" && children.Any(child => child.Name != "col"))
                    Fail(element.Offset, "colgroup accepts only col elements and ASCII formatting whitespace.");
                else if (tag == "col" && children.Length != 0)
                    Fail(element.Offset, "col is a void element and cannot have children.");
                else if (tag == "tr" && children.Any(child => child.Name is not ("td" or "th")))
                    Fail(element.Offset, "tr accepts only td and th elements with ASCII formatting whitespace.");

                foreach (var child in children) Visit(child, element);
            }
        }
        int ParseTableSpan(Attribute attribute, string name, int maximum)
        {
            string rawSpan = attribute.Value;
            if (rawSpan.Length == 0 || rawSpan.Any(character => character is < '0' or > '9'))
                Fail(attribute.Offset, $"{name} must be a decimal integer between 1 and {maximum}.");
            if (!int.TryParse(rawSpan, NumberStyles.None, CultureInfo.InvariantCulture, out int parsedSpan) || parsedSpan < 1 || parsedSpan > maximum)
                Fail(attribute.Offset, $"{name} must be a decimal integer between 1 and {maximum}.");
            return parsedSpan;
        }

        static bool IsWellFormedUtf16(string value)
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

        static bool IsValidTextBoxText(string value) => IsWellFormedUtf16(value) &&
            !value.Any(character => char.IsControl(character) || character is '\u2028' or '\u2029');

        string[] ParseComboBoxItems(Element combo)
        {
            var items = new List<string>();
            foreach (var part in combo.Content)
            {
                if (part is TextPart text)
                {
                    if (!IsHtmlWhitespaceOnly(text.Value)) Fail(text.Offset, "ComboBox accepts only direct option elements and ASCII formatting whitespace.");
                    continue;
                }
                if (part is not Element) Fail(combo.Offset, "ComboBox accepts only direct text-only option elements and ASCII formatting whitespace.");
                var option = (Element)part;
                if (option.Name != "option") Fail(option.Offset, "ComboBox accepts only direct option elements.");
                if (option.Attributes.Count != 0) Fail(option.Offset, "ComboBox option elements cannot have attributes.");
                if (option.Content.Any(child => child is not TextPart)) Fail(option.Offset, "ComboBox options accept plain text only, without nested elements or comments.");
                string raw = string.Concat(option.Content.OfType<TextPart>().Select(item => item.Value));
                if (!IsValidTextBoxText(CollapseHtmlWhitespace(raw)))
                    Fail(option.Offset, "ComboBox option captions must be well-formed single-line text without control characters or Unicode line separators.");
                if (items.Count == 256) Fail(option.Offset, "A ComboBox cannot contain more than 256 options.");
                items.Add(raw);
            }
            return items.ToArray();
        }

        DropDownOptionSource[] ParseDropDownOptions(Element select)
        {
            var result = new List<DropDownOptionSource>();
            int selectedCount = 0;
            foreach (var part in select.Content)
            {
                if (part is TextPart text)
                {
                    if (!IsHtmlWhitespaceOnly(text.Value)) Fail(text.Offset, "select accepts only option elements and ASCII formatting whitespace.");
                    continue;
                }
                if (part is not Element)
                    Fail(select.Offset, "select accepts only direct option elements and ASCII formatting whitespace.");
                var option = (Element)part;
                if (option.Name != "option") Fail(option.Offset, "select accepts only direct option elements and ASCII formatting whitespace.");
                foreach (var (name, attribute) in option.Attributes)
                    if (name is not ("value" or "selected"))
                        Fail(attribute.Offset, $"Unsupported attribute '{name}' on <option>.");
                if (option.Content.Any(child => child is Element))
                    Fail(option.Offset, "option accepts plain text only.");
                bool selected = option.Attributes.TryGetValue("selected", out var marker);
                if (selected && marker!.Value.Length != 0 && !EqualsAsciiIgnoreCase(marker.Value, "selected"))
                    Fail(marker.Offset, "selected must be bare, empty, or exactly \"selected\".");
                if (selected && ++selectedCount > 1) Fail(marker!.Offset, "select accepts at most one selected option.");
                string rawText = string.Concat(option.Content.OfType<TextPart>().Select(item => item.Value));
                string caption = CollapseHtmlWhitespace(rawText);
                if (!IsValidTextBoxText(caption)) Fail(option.Offset, "option caption must be well-formed single-line text without control characters or Unicode line separators.");
                string? value = option.Attributes.TryGetValue("value", out var valueAttribute) ? valueAttribute.Value : null;
                if (value is not null && !IsWellFormedUtf16(value)) Fail(valueAttribute!.Offset, "option value must contain well-formed UTF-16.");
                result.Add(new(rawText, value, selected));
            }
            if (result.Count == 0) return [];
            // Authored selection is preserved as a marker; runtime initial selection uses the first item when none is marked.
            return result.ToArray();
        }

        static string CollapseHtmlWhitespace(string value)
        {
            var builder = new System.Text.StringBuilder(value.Length);
            bool pendingSpace = false;
            foreach (char character in value)
            {
                if (character is ' ' or '\t' or '\n' or '\r' or '\f') { pendingSpace = builder.Length > 0; continue; }
                if (pendingSpace) builder.Append(' ');
                builder.Append(character); pendingSpace = false;
            }
            return builder.ToString();
        }

        void ValidateDescriptionList(Element element)
        {
            if (element.Content.OfType<TextPart>().Any(text => !IsHtmlWhitespaceOnly(text.Value)))
                Fail(element.Offset, "dl accepts only dt and dd elements with ASCII formatting whitespace.");
            bool hasTerm = false, hasDescription = false;
            foreach (var child in element.Content.OfType<Element>())
            {
                if (child.Name == "dt")
                {
                    if (hasDescription) { hasTerm = false; hasDescription = false; }
                    hasTerm = true;
                }
                else if (child.Name == "dd")
                {
                    if (!hasTerm) Fail(child.Offset, "Each dl group requires one or more dt elements before its dd elements.");
                    hasDescription = true;
                }
                else Fail(child.Offset, "dl accepts only direct dt and dd elements.");
            }
            if (hasTerm && !hasDescription) Fail(element.Offset, "The final dl group requires at least one dd element.");
        }

        void ValidateFigure(Element element)
        {
            var significant = element.Content.Where(part => part is Element || part is TextPart text && !IsHtmlWhitespaceOnly(text.Value)).ToArray();
            int[] captions = significant.Select((part, index) => (part, index))
                .Where(item => item.part is Element child && child.Name == "figcaption")
                .Select(item => item.index).ToArray();
            if (captions.Length > 1) Fail(((Element)significant[captions[1]]).Offset, "figure accepts at most one figcaption.");
            int caption = captions.Length == 0 ? -1 : captions[0];
            if (caption >= 0 && caption != 0 && caption != significant.Length - 1)
                Fail(((Element)significant[caption]).Offset, "figcaption must be the first or last significant child of figure.");
        }

        static bool IsTechnicalPhrasingTag(string name) => name is "span" or "code" or "kbd" or "samp" or "br";

        int CssCommentEnd(string text, int start, int end, int baseOffset)
        {
            int close = text.IndexOf("*/", start + 2, StringComparison.Ordinal);
            if (close < 0 || close + 2 > end) Fail(baseOffset + start, "Unclosed CSS comment.");
            return close + 2;
        }

        List<CompiledStyleValue> ParseInlineDeclarations(Attribute attribute, out List<int>? offsets)
        {
            int? previousAttributeOffset = activeInlineAttributeOffset;
            int[]? previousSourceOffsets = activeInlineSourceOffsets;
            int previousRawLength = activeInlineRawLength;
            activeInlineAttributeOffset = attribute.Offset;
            activeInlineSourceOffsets = attribute.StyleSourceOffsets;
            activeInlineRawLength = attribute.RawValue.Length;
            try
            {
                var result = ParseDeclarations(attribute.Value, 0, out offsets, resolveInlineDuplicates: true);
                if (offsets is not null)
                    for (int i = 0; i < offsets.Count; i++) offsets[i] = MapActiveOffset(offsets[i]);
                if (animationUses.Count == 0) return result;
                CompiledStyleValue[]? resolved = ResolveAnimationDeclarations(result);
                return resolved is null ? result : resolved.ToList();
            }
            finally
            {
                activeInlineAttributeOffset = previousAttributeOffset;
                activeInlineSourceOffsets = previousSourceOffsets;
                activeInlineRawLength = previousRawLength;
            }
        }

        static int ReadCssEscapedCodePoint(string text, int index, out int consumed)
        {
            int start = index;
            static bool IsHex(char c) => c is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F';
            static int Hex(char c) => c is >= '0' and <= '9' ? c - '0' : c is >= 'a' and <= 'f' ? c - 'a' + 10 : c - 'A' + 10;
            if (IsHex(text[index]))
            {
                int codePoint = 0, digits = 0;
                while (index < text.Length && digits < 6 && IsHex(text[index]))
                {
                    codePoint = codePoint * 16 + Hex(text[index++]); digits++;
                }
                if (index < text.Length && text[index] is ' ' or '\t' or '\n' or '\r' or '\f')
                {
                    char terminator = text[index++];
                    if (terminator == '\r' && index < text.Length && text[index] == '\n') index++;
                }
                consumed = index - start;
                return codePoint == 0 || codePoint is >= 0xD800 and <= 0xDFFF || codePoint > 0x10FFFF ? 0xFFFD : codePoint;
            }
            char first = text[index];
            if (char.IsHighSurrogate(first) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
            {
                consumed = 2;
                return char.ConvertToUtf32(first, text[index + 1]);
            }
            consumed = 1;
            return char.IsSurrogate(first) || first == '\0' ? 0xFFFD : first;
        }

        private static bool TryReadCssValueIdentifier(string text, int start, out int end, out string decoded)
        {
            end = start;
            decoded = string.Empty;
            if ((uint)start >= (uint)text.Length) return false;

            static bool IsNameStart(int codePoint) => codePoint is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or '_' or >= 0x80;
            static bool IsName(int codePoint) => IsNameStart(codePoint) || codePoint is '-' or >= '0' and <= '9';
            static bool IsValidEscape(string source, int index) => index + 1 < source.Length && source[index + 1] is not ('\r' or '\n' or '\f');
            static int ReadRawCodePoint(string source, int index, out int length)
            {
                char first = source[index];
                if (char.IsHighSurrogate(first) && index + 1 < source.Length && char.IsLowSurrogate(source[index + 1]))
                {
                    length = 2;
                    return char.ConvertToUtf32(first, source[index + 1]);
                }
                length = 1;
                return char.IsSurrogate(first) || first == '\0' ? 0xFFFD : first;
            }

            bool startsWithEscape = text[start] == '\\' && IsValidEscape(text, start);
            int firstCodePoint = startsWithEscape ? 0 : ReadRawCodePoint(text, start, out _);
            bool startsIdentifier = startsWithEscape || IsNameStart(firstCodePoint);
            if (firstCodePoint == '-')
            {
                int next = start + 1;
                if (next < text.Length)
                {
                    if (text[next] == '\\') startsIdentifier = IsValidEscape(text, next);
                    else
                    {
                        int nextCodePoint = ReadRawCodePoint(text, next, out _);
                        startsIdentifier = nextCodePoint == '-' || IsNameStart(nextCodePoint);
                    }
                }
                else startsIdentifier = false;
            }
            if (!startsIdentifier) return false;

            var result = new System.Text.StringBuilder();
            int i = start;
            while (i < text.Length)
            {
                if (text[i] == '\\')
                {
                    if (!IsValidEscape(text, i)) break;
                    int codePoint = ReadCssEscapedCodePoint(text, i + 1, out int consumed);
                    result.Append(char.ConvertFromUtf32(codePoint));
                    i += consumed + 1;
                }
                else
                {
                    int codePoint = ReadRawCodePoint(text, i, out int consumed);
                    if (!IsName(codePoint)) break;
                    result.Append(char.ConvertFromUtf32(codePoint));
                    i += consumed;
                }
            }
            end = i;
            decoded = result.ToString();
            return i > start;
        }

        private static string NormalizeEscapedKeyword(string value, params string[] keywords)
        {
            if (!value.Contains('\\') || !TryReadCssValueIdentifier(value, 0, out int end, out string decoded) || end != value.Length)
                return value;
            foreach (string keyword in keywords)
                if (EqualsAsciiIgnoreCase(decoded, keyword)) return keyword;
            return value;
        }

        private static bool EqualsAsciiIgnoreCase(string value, string keyword)
        {
            if (value.Length != keyword.Length) return false;
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c is >= 'A' and <= 'Z') c = (char)(c + ('a' - 'A'));
                if (c != keyword[i]) return false;
            }
            return true;
        }

        private static string NormalizeDirectValueKeyword(string key, string value)
        {
            string[]? keywords = key switch
            {
                "text-align" => ["left", "center", "right"],
                "overflow-wrap" => ["normal", "anywhere"],
                "white-space" => ["normal", "nowrap", "pre", "pre-wrap"],
                "appearance" => ["auto", "none"],
                "display" => ["inline", "block", "flex", "list-item", "none", "grid", "table", "table-header-group", "table-row-group", "table-footer-group", "table-row", "table-cell", "table-column-group", "table-column"],
                "table-layout" => ["auto", "fixed"],
                "border-collapse" => ["separate", "collapse"],
                "vertical-align" => ["baseline", "top", "middle", "bottom"],
                "visibility" => ["visible", "hidden"],
                "list-style-type" => ["disc", "decimal", "none"],
                "overflow-y" => ["visible", "auto", "clip"],
                "overflow-x" => ["visible", "auto", "clip"],
                "box-sizing" => ["content-box", "border-box"],
                "position" => ["static", "relative", "absolute"],
                "top" or "right" or "bottom" or "left" => ["auto"],
                "justify-items" => ["normal", "stretch", "start", "end", "center"],
                "justify-self" => ["auto", "normal", "stretch", "start", "end", "center"],
                "align-items" => ["stretch", "center", "flex-start", "flex-end"],
                "align-self" => ["auto", "stretch", "center", "flex-start", "flex-end"],
                "flex-direction" => ["row", "column", "row-reverse", "column-reverse"],
                "flex-wrap" => ["nowrap", "wrap"],
                "justify-content" => ["flex-start", "flex-end", "center", "space-between", "space-around", "space-evenly"],
                "align-content" => ["stretch", "flex-start", "flex-end", "center", "space-between", "space-around", "space-evenly"],
                "border-left-style" or "border-right-style" or "border-top-style" or "border-bottom-style" => ["none", "solid"],
                _ => null
            };
            return keywords is null ? value : NormalizeEscapedKeyword(value, keywords);
        }

        static bool TryDecodeEscapedWideKeyword(string value, out StyleKeyword keyword)
        {
            if (!value.Contains('\\')) { keyword = StyleKeyword.Value; return false; }
            return CssSelectedValueParser.TryGetStyleKeyword(
                CssSelectedValueParser.ClassifyCssWideKeyword(value), out keyword);
        }

        // One bounded lexical walk supplies original-source spans to CSS consumers.
        // A requested boundary is returned before consuming it, so callers need not
        // validate text beyond the boundary they actually use.
        int ScanCss(string text, int start, int end, string delimiters, int baseOffset, Action<int, int, bool, bool>? visit = null)
        {
            Span<char> stack = stackalloc char[128]; int depth = 0;
            int i = start;
            while (i < end)
            {
                int spanStart = i; char c = text[i]; bool top = depth == 0, comment = false;
                if (c == '/' && i + 1 < end && text[i + 1] == '*')
                {
                    i = CssCommentEnd(text, i, end, baseOffset); comment = true;
                }
                else if (c is '\'' or '"')
                {
                    char quote = c; i++;
                    while (i < end && text[i] != quote)
                    {
                        if (text[i] is '\r' or '\n' or '\f') Fail(baseOffset + i, "Unescaped newline in CSS string.");
                        if (text[i] == '\\')
                        {
                            int escapeOffset = i;
                            int escapedAt = i + 1;
                            if (escapedAt >= end) Fail(baseOffset + escapeOffset, "Trailing CSS escape.");
                            if (text[escapedAt] is '\r' or '\n' or '\f')
                            {
                                if (text[escapedAt] == '\r' && escapedAt + 1 < end && text[escapedAt + 1] == '\n') escapedAt++;
                                i = escapedAt + 1;
                                continue;
                            }
                            _ = ReadCssEscapedCodePoint(text, escapedAt, out int consumed);
                            i = escapedAt + consumed;
                            continue;
                        }
                        i++;
                    }
                    if (i >= end) Fail(baseOffset + end, "Unclosed CSS string.");
                    i++;
                }
                else if (c == '\\')
                {
                    if (i + 1 >= end) Fail(baseOffset + i, "Trailing CSS escape.");
                    if (text[i + 1] is '\r' or '\n' or '\f') Fail(baseOffset + i, "Invalid CSS escape.");
                    _ = ReadCssEscapedCodePoint(text, i + 1, out int consumed);
                    i += consumed + 1;
                }
                else if (c == '!') i++;
                else if (c is '(' or '[' or '{' or ')' or ']' or '}')
                {
                    if (top && delimiters.Contains(c)) return i;
                    if (c is '(' or '[' or '{')
                    {
                        if (depth == stack.Length) Fail(baseOffset + i, "CSS nesting exceeds 128 levels.");
                        stack[depth++] = c switch { '(' => ')', '[' => ']', _ => '}' };
                    }
                    else if (depth == 0) Fail(baseOffset + i, "Unexpected CSS closing delimiter.");
                    else { if (stack[depth - 1] != c) Fail(baseOffset + i, "Mismatched CSS closing delimiter."); depth--; }
                    i++;
                }
                else
                {
                    if (top && delimiters.Contains(c)) return i;
                    i++;
                    while (i < end && text[i] is not ('/' or '\\' or '\'' or '"' or '(' or '[' or '{' or ')' or ']' or '}' or '!') && !delimiters.Contains(text[i])) i++;
                }
                visit?.Invoke(spanStart, i - spanStart, top, comment);
            }
            if (depth != 0) Fail(baseOffset + end, "Unclosed CSS delimiter.");
            return -1;
        }

        List<string> SplitCssValueComponents(string value, int declarationOffset)
        {
            const string whitespace = " \t\r\n\f";
            var components = new List<string>();
            int cursor = 0;
            while (cursor < value.Length)
            {
                while (cursor < value.Length && whitespace.Contains(value[cursor])) cursor++;
                if (cursor == value.Length) break;
                int boundary = FindCssBoundary(value, cursor, whitespace, declarationOffset);
                int componentEnd = boundary < 0 ? value.Length : boundary;
                components.Add(value[cursor..componentEnd]);
                cursor = componentEnd;
            }
            return components;
        }

        int FindCssBoundary(string text, int start, string delimiters, int baseOffset) => ScanCss(text, start, text.Length, delimiters, baseOffset);

        private sealed record CssCommentGap(int Start, int End, int CleanedBoundary);
        private enum CssRawAtomKind { Whitespace, String, Identifier, FunctionOpening, Number, Dimension, Percentage, Hash, AtKeyword, Punctuation, Cdo, Cdc, CommentOpening }
        private readonly record struct CssRawAtomExtent(int OwnerId, int Start, int End, CssRawAtomKind Kind);
        private readonly record struct CssEscapeExtent(int OwnerId, int Start, int End, bool IsHex, int TerminatorStart, int TerminatorEnd);
        private sealed record CssTextView(string Text, string UnrepairedText, int[] OriginalOffsets, int[] OutputOwners,
            IReadOnlyList<CssCommentGap> Comments, IReadOnlyList<CssRawAtomExtent> RawAtoms,
            int? FirstLegacyFatalCommentOffset, bool HasNonCssWhitespace);

        CssTextView CreateCssTextView(string text, int offset, bool declarationValue = false)
        {
            var comments = new List<CssCommentGap>();
            bool[] removed = new bool[text.Length];
            ScanCss(text, 0, text.Length, "", offset, (start, length, _, comment) =>
            {
                if (!comment) return;
                for (int i = start; i < start + length; i++) removed[i] = true;
                if (comments.Count > 0 && comments[^1].End == start)
                    comments[^1] = comments[^1] with { End = start + length };
                else comments.Add(new(start, start + length, 0));
            });

            List<CssEscapeExtent> escapes = [];
            List<CssRawAtomExtent> rawAtoms = TokenizeCssAtoms(text, comments, escapes);
            int[] rawOwners = Enumerable.Repeat(-1, text.Length).ToArray();
            foreach (CssRawAtomExtent atom in rawAtoms)
                for (int i = atom.Start; i < atom.End; i++) rawOwners[i] = atom.OwnerId;

            var syntheticBefore = new Dictionary<int, CssEscapeExtent>();
            var replaceTerminator = new Dictionary<int, CssEscapeExtent>();
            var escapesAtEnd = escapes.GroupBy(escape => escape.End).ToDictionary(group => group.Key, group => group.First());
            foreach (CssCommentGap gap in comments)
            {
                if (!escapesAtEnd.TryGetValue(gap.Start, out CssEscapeExtent escape) || !escape.IsHex) continue;
                int after = gap.End;
                if (after < text.Length && CssSelectedValueParser.IsCssWhitespace(text[after]) && escape.TerminatorStart < 0)
                    syntheticBefore[after] = escape;
                else if (escape.TerminatorStart >= 0 && escape.TerminatorEnd == gap.Start &&
                    escape.TerminatorEnd == escape.TerminatorStart + 1 && text[escape.TerminatorStart] == '\r' &&
                    after < text.Length && text[after] == '\n')
                    replaceTerminator[escape.TerminatorStart] = escape;
            }

            var output = new System.Text.StringBuilder(text.Length);
            var origins = new List<int>(text.Length + 1);
            var outputOwners = new List<int>(text.Length + 1);
            var syntheticCountByOwner = new int[rawAtoms.Count];
            bool nonCssWhitespace = false;
            for (int i = 0; i < text.Length; i++)
            {
                if (removed[i]) continue;
                if (char.IsWhiteSpace(text[i]) && !CssSelectedValueParser.IsCssWhitespace(text[i])) nonCssWhitespace = true;
                if (replaceTerminator.TryGetValue(i, out CssEscapeExtent replaced))
                {
                    output.Append(' '); origins.Add(replaced.Start); outputOwners.Add(replaced.OwnerId);
                    continue;
                }
                if (syntheticBefore.TryGetValue(i, out CssEscapeExtent synthetic))
                {
                    output.Append(' '); origins.Add(synthetic.Start); outputOwners.Add(synthetic.OwnerId);
                    syntheticCountByOwner[synthetic.OwnerId]++;
                }
                output.Append(text[i]); origins.Add(i); outputOwners.Add(rawOwners[i]);
            }
            origins.Add(text.Length);

            for (int gapIndex = 0; gapIndex < comments.Count; gapIndex++)
            {
                CssCommentGap gap = comments[gapIndex];
                int boundary = 0;
                while (boundary < output.Length && origins[boundary] < gap.End) boundary++;
                comments[gapIndex] = gap with { CleanedBoundary = boundary };
            }

            string cleanedWithoutRepair = new(text.Where((_, index) => !removed[index]).ToArray());
            int? firstLegacyFatal = comments
                .Where(gap => !CommentBoundary(gap.Start == 0 ? '\0' : text[gap.Start - 1]) &&
                    !CommentBoundary(gap.End == text.Length ? '\0' : text[gap.End]))
                .Select(gap => (int?)gap.Start).FirstOrDefault();
            List<CssRawAtomExtent> cleanedAtoms = TokenizeCssAtoms(output.ToString(), [], []);
            string? mismatch = ValidateAtomCorrespondence(rawAtoms, cleanedAtoms, outputOwners, syntheticCountByOwner, out int failureOffset);
            if (mismatch is not null)
            {
                int reportOffset = FindBoundaryGap(rawAtoms, comments, cleanedAtoms, outputOwners, failureOffset) ?? failureOffset;
                if (declarationValue && firstLegacyFatal is null) throw new CssDeclarationRejectionException(mismatch);
                Fail(offset + (declarationValue ? firstLegacyFatal!.Value : reportOffset), mismatch);
            }
            return new(output.ToString(), cleanedWithoutRepair, origins.ToArray(), outputOwners.ToArray(), comments, rawAtoms, firstLegacyFatal, nonCssWhitespace);
        }

        static List<CssRawAtomExtent> TokenizeCssAtoms(string text, IReadOnlyList<CssCommentGap> comments, List<CssEscapeExtent> escapes)
        {
            var result = new List<CssRawAtomExtent>();
            int start = 0;
            int nextOwner = 0;
            foreach (CssCommentGap gap in comments)
            {
                ScanRange(start, gap.Start);
                start = gap.End;
            }
            ScanRange(start, text.Length);
            return result;

            void ScanRange(int start, int end)
            {
                int i = start;
                while (i < end)
                {
                    int atomStart = i;
                    char c = text[i];
                    CssRawAtomKind kind;
                    if (CssSelectedValueParser.IsCssWhitespace(c))
                    {
                        while (i < end && CssSelectedValueParser.IsCssWhitespace(text[i])) i++;
                        kind = CssRawAtomKind.Whitespace;
                    }
                    else if (i + 4 <= end && StartsAt(text, i, "<!--")) { i += 4; kind = CssRawAtomKind.Cdo; }
                    else if (i + 3 <= end && StartsAt(text, i, "-->")) { i += 3; kind = CssRawAtomKind.Cdc; }
                    else if (i + 2 <= end && StartsAt(text, i, "/*")) { i += 2; kind = CssRawAtomKind.CommentOpening; }
                    else if (c is '\'' or '"')
                    {
                        int close = i + 1;
                        while (close < end && text[close] != c)
                        {
                            if (text[close] == '\\')
                            {
                                int escapedAt = close + 1;
                                if (escapedAt >= end) { close = end; break; }
                                if (text[escapedAt] is '\r' or '\n' or '\f')
                                {
                                    if (text[escapedAt] == '\r' && escapedAt + 1 < end && text[escapedAt + 1] == '\n') escapedAt++;
                                    close = escapedAt + 1;
                                    continue;
                                }
                                _ = ReadCssEscapedCodePoint(text, escapedAt, out int consumed);
                                close = escapedAt + consumed;
                            }
                            else close++;
                        }
                        i = Math.Min(end, close + 1);
                        kind = CssRawAtomKind.String;
                    }
                    else if (c == '#')
                    {
                        i++;
                        if (i < end) i = ConsumeCssNameSequence(text, i, end);
                        kind = i == atomStart + 1 ? CssRawAtomKind.Punctuation : CssRawAtomKind.Hash;
                    }
                    else if (c == '@' && i + 1 < end && TryReadCssValueIdentifier(text, i + 1, out int atNameEnd, out _) && atNameEnd <= end)
                    {
                        i = atNameEnd; kind = CssRawAtomKind.AtKeyword;
                    }
                    else if (TryReadCssNumberPrefix(text, i, out int numberEnd, out _) && numberEnd <= end)
                    {
                        i = numberEnd; kind = CssRawAtomKind.Number;
                        if (i < end && text[i] == '%') { i++; kind = CssRawAtomKind.Percentage; }
                        else if (i < end && TryReadCssValueIdentifier(text, i, out int unitEnd, out _) && unitEnd <= end)
                        { i = unitEnd; kind = CssRawAtomKind.Dimension; }
                    }
                    else if (TryReadCssValueIdentifier(text, i, out int identifierEnd, out _) && identifierEnd <= end)
                    {
                        i = identifierEnd; kind = CssRawAtomKind.Identifier;
                        if (i < end && text[i] == '(') { i++; kind = CssRawAtomKind.FunctionOpening; }
                    }
                    else
                    {
                        i++; kind = CssRawAtomKind.Punctuation;
                    }
                    int ownerId = nextOwner++;
                    result.Add(new(ownerId, atomStart, i, kind));
                    if (kind is CssRawAtomKind.Identifier or CssRawAtomKind.FunctionOpening or CssRawAtomKind.Dimension or CssRawAtomKind.Hash or CssRawAtomKind.AtKeyword)
                        RecordEscapes(atomStart, i, ownerId);
                }
            }

            void RecordEscapes(int atomStart, int atomEnd, int ownerId)
            {
                int i = atomStart;
                while (i < atomEnd)
                {
                    if (text[i] != '\\') { i++; continue; }
                    int start = i, next = i + 1;
                    bool hex = next < atomEnd && Uri.IsHexDigit(text[next]);
                    int terminatorStart = -1, terminatorEnd = -1;
                    _ = ReadCssEscapedCodePoint(text, next, out int consumed);
                    if (hex)
                    {
                        int digitsEnd = next;
                        while (digitsEnd < atomEnd && digitsEnd - next < 6 && Uri.IsHexDigit(text[digitsEnd])) digitsEnd++;
                        if (digitsEnd < atomEnd && CssSelectedValueParser.IsCssWhitespace(text[digitsEnd]))
                        {
                            terminatorStart = digitsEnd;
                            terminatorEnd = digitsEnd + 1;
                            if (text[digitsEnd] == '\r' && terminatorEnd < atomEnd && text[terminatorEnd] == '\n') terminatorEnd++;
                        }
                    }
                    i = Math.Min(atomEnd, next + consumed);
                    escapes.Add(new(ownerId, start, i, hex, terminatorStart, terminatorEnd));
                }
            }
        }

        static string? ValidateAtomCorrespondence(IReadOnlyList<CssRawAtomExtent> rawAtoms, IReadOnlyList<CssRawAtomExtent> cleanedAtoms,
            IReadOnlyList<int> outputOwners, IReadOnlyList<int> syntheticCounts, out int failureOffset)
        {
            failureOffset = 0;
            var rawByOwner = rawAtoms.ToDictionary(atom => atom.OwnerId);
            var outputCharCounts = new int[rawAtoms.Count];
            foreach (int owner in outputOwners) if ((uint)owner < (uint)outputCharCounts.Length) outputCharCounts[owner]++;
            var cleanAtomCounts = new int[rawAtoms.Count];
            var orderedOwners = new List<int>();
            foreach (CssRawAtomExtent clean in cleanedAtoms)
            {
                var owners = new HashSet<int>();
                for (int i = clean.Start; i < clean.End; i++)
                {
                    int owner = outputOwners[i];
                    if (owner >= 0) owners.Add(owner);
                }
                if (clean.Kind == CssRawAtomKind.CommentOpening)
                {
                    failureOffset = clean.Start;
                    return "CSS comment openings cannot be assembled across removed comment gaps.";
                }
                if (clean.Kind == CssRawAtomKind.Whitespace)
                {
                    foreach (int owner in owners)
                    {
                        if (!rawByOwner.TryGetValue(owner, out CssRawAtomExtent raw) || raw.Kind != CssRawAtomKind.Whitespace)
                        { failureOffset = clean.Start; return "Comment removal would consume non-whitespace CSS token text."; }
                    }
                    continue;
                }
                if (owners.Count != 1)
                { failureOffset = clean.Start; return "Comment removal would join separate CSS tokens."; }
                int soleOwner = owners.Single();
                if (!rawByOwner.TryGetValue(soleOwner, out CssRawAtomExtent source) || source.Kind == CssRawAtomKind.Whitespace || source.Kind != clean.Kind)
                { failureOffset = clean.Start; return "Comment removal would change a CSS token boundary."; }
                cleanAtomCounts[soleOwner]++;
                orderedOwners.Add(soleOwner);
            }
            foreach (CssRawAtomExtent raw in rawAtoms)
            {
                int expected = raw.End - raw.Start + syntheticCounts[raw.OwnerId];
                if (outputCharCounts[raw.OwnerId] != expected)
                { failureOffset = raw.Start; return "Comment removal would lose or duplicate CSS token text."; }
                if (raw.Kind != CssRawAtomKind.Whitespace && cleanAtomCounts[raw.OwnerId] != 1)
                { failureOffset = raw.Start; return "Comment removal would split or lose a CSS token."; }
            }
            if (!orderedOwners.SequenceEqual(rawAtoms.Where(atom => atom.Kind != CssRawAtomKind.Whitespace).Select(atom => atom.OwnerId)))
            { failureOffset = 0; return "Comment removal would reorder CSS tokens."; }
            return null;
        }

        static int? FindBoundaryGap(IReadOnlyList<CssRawAtomExtent> rawAtoms, IReadOnlyList<CssCommentGap> comments,
            IReadOnlyList<CssRawAtomExtent> cleanedAtoms, IReadOnlyList<int> outputOwners, int cleanedOffset)
        {
            CssRawAtomExtent? affected = cleanedAtoms.FirstOrDefault(atom => atom.Start <= cleanedOffset && cleanedOffset < atom.End) is CssRawAtomExtent found && found.End > found.Start ? found : null;
            if (affected is not CssRawAtomExtent atom) return comments.FirstOrDefault()?.Start;
            int[] owners = outputOwners.Skip(atom.Start).Take(atom.End - atom.Start).Where(owner => owner >= 0).Distinct().Order().ToArray();
            for (int i = 1; i < owners.Length; i++)
            {
                CssRawAtomExtent left = rawAtoms[owners[i - 1]], right = rawAtoms[owners[i]];
                CssCommentGap? gap = comments.FirstOrDefault(candidate => candidate.Start >= left.End && candidate.End <= right.Start);
                if (gap is not null) return gap.Start;
            }
            return comments.FirstOrDefault()?.Start;
        }

        static int ConsumeCssNameSequence(string text, int start, int end)
        {
            int i = start;
            while (i < end)
            {
                if (text[i] == '\\')
                {
                    if (i + 1 >= end || text[i + 1] is '\r' or '\n' or '\f') break;
                    _ = ReadCssEscapedCodePoint(text, i + 1, out int consumed);
                    i += consumed + 1;
                    continue;
                }
                char c = text[i];
                if (!(char.IsAsciiLetterOrDigit(c) || c is '_' or '-' || c >= '\u0080')) break;
                i++;
            }
            return i;
        }

        static bool StartsAt(string text, int index, string value) =>
            index + value.Length <= text.Length && text.AsSpan(index, value.Length).SequenceEqual(value);

        string CleanCss(string text, int offset)
            => CleanCss(text, offset, out _);

        string CleanCss(string text, int offset, out int topLevelBang)
            => CleanCss(text, offset, out topLevelBang, out _);

        string CleanCss(string text, int offset, out int topLevelBang, out int rawTopLevelBang, int initialCapacity = -1, int appendStart = 0, int appendEnd = -1, bool declarationValue = false, CssTextView? existingView = null)
        {
            if (appendEnd < 0) appendEnd = text.Length;
            CssTextView view = existingView ?? CreateCssTextView(text, offset, declarationValue);
            var result = new System.Text.StringBuilder(initialCapacity < 0 ? text.Length : initialCapacity);
            int[] cleanIndex = new int[view.Text.Length];
            Array.Fill(cleanIndex, -1);
            int bang = -1;
            int rawBang = -1;
            for (int i = 0; i < view.Text.Length; i++)
            {
                int source = view.OriginalOffsets[i];
                bool insertedTerminator = i > 0 && source == view.OriginalOffsets[i - 1] && view.Text[i] == ' ';
                if (source >= appendStart && source < appendEnd || insertedTerminator && source >= appendStart && source < appendEnd)
                { cleanIndex[i] = result.Length; result.Append(view.Text[i]); }
            }
            ScanCss(view.Text, 0, view.Text.Length, "", offset, (spanStart, spanLength, top, comment) =>
            {
                if (!comment && top && spanLength == 1 && view.Text[spanStart] == '!')
                {
                    int source = view.OriginalOffsets[spanStart];
                    if (cleanIndex[spanStart] >= 0) { bang = cleanIndex[spanStart]; rawBang = source; }
                }
            });
            topLevelBang = bang;
            rawTopLevelBang = rawBang;
            return result.ToString();
        }
        int SkipLeadingCssTrivia(string text, int start, int end, int offset)
        {
            int i = start;
            while (i < end)
            {
                if (char.IsWhiteSpace(text[i])) { i++; continue; }
                if (text[i] == '/' && i + 1 < end && text[i + 1] == '*')
                {
                    i = CssCommentEnd(text, i, end, offset); continue;
                }
                break;
            }
            return i;
        }
        int SkipImportTrivia(string text, int start, int end, int offset)
        {
            int i = start;
            while (i < end)
            {
                if (text[i] is ' ' or '\t' or '\r' or '\n' or '\f') { i++; continue; }
                if (text[i] == '/' && i + 1 < end && text[i + 1] == '*') { i = CssCommentEnd(text, i, end, offset); continue; }
                break;
            }
            return i;
        }
        static bool CommentBoundary(char c) => c == '\0' || char.IsWhiteSpace(c) || c is ':' or ';' or '{' or '}' or ',' or '>' or '!';

        void ParseStyle(InlineStyleSource style) => ParseStyleRange(style.Text, 0, style.Text.Length, style.ContentOffset, null, false);

        void ParseLinkedStyle(LinkedStyleSource style)
        {
            if (relativeCssSource is not null)
            {
                if (++linkedStyleOccurrences > 64) Fail(style.HrefOffset, "Linked stylesheets exceed 64 occurrences.");
                string requested = relativeCssSource.ProjectRootMode
                    ? ResolveProjectRootImport(style.Identity, style.HrefOffset, "CSS link")
                    : ResolveImport(null, style.Identity, style.HrefOffset, "CSS link");
                ParseRelativeStyleSheet(requested, style.HrefOffset, "CSS link");
                return;
            }
            if (documentIdentity is null || catalogue is null)
                Fail(style.HrefOffset, "Linked stylesheets require an explicit CSS catalogue.");
            if (++linkedStyleOccurrences > 64) Fail(style.HrefOffset, "Linked stylesheets exceed 64 occurrences.");
            string resolved = ResolveImport(documentIdentity!, style.Identity, style.HrefOffset, "CSS link");
            if (!catalogue!.ContainsKey(resolved)) Fail(style.HrefOffset, $"CSS link '{resolved}' is not in the supplied catalogue.");
            ParseCataloguedStyleSheet(resolved, style.HrefOffset);
        }

        void ParseStyleRange(string text, int start, int end, int baseOffset, IReadOnlyList<ViewportRange>? ranges, bool insideMedia)
        {
            int q = start;
            bool sawRule = false;
            while (q < end)
            {
                while (q < end)
                {
                    int trivia = SkipImportTrivia(text, q, end, baseOffset);
                    if (trivia < end && text[trivia] == ';') trivia++;
                    if (trivia == q) break;
                    q = trivia;
                }
                if (q >= end) break;
                if (text[q] == '@')
                {
                    if (IsKeyframesAtRule(text, q, end, out int keyframesNameEnd))
                    {
                        if (insideMedia) Fail(baseOffset + q, "CSS keyframes are supported only at the top level.");
                        q = ParseKeyframesRule(text, q, keyframesNameEnd, end, baseOffset);
                        sawRule = true;
                        continue;
                    }
                    if (IsMediaAtRule(text, q, end, out int mediaNameEnd))
                    {
                        if (insideMedia) Fail(baseOffset + q, "Nested CSS media groups are unsupported.");
                        int mediaEnd = ParseMediaGroup(text, q, mediaNameEnd, end, baseOffset);
                        sawRule = true;
                        q = mediaEnd;
                        continue;
                    }
                    if (insideMedia) Fail(baseOffset + q, "At-rules inside CSS media groups are unsupported.");
                    if (sawRule || (relativeCssSource is null && (documentIdentity is null || catalogue is null)))
                        Fail(baseOffset + q, "CSS imports must precede rules and require an explicit catalogue.");
                    int importEnd = ParseImport(text, q, baseOffset, activeIdentity);
                    q = importEnd;
                    continue;
                }
                int brace = insideMedia ? ScanCss(text, q, end, "{}", baseOffset) : FindCssBoundary(text, q, "{}", baseOffset);
                if (brace < 0 || text[brace] != '{') Fail(baseOffset + q, "Expected '{' after selector.");
                // Preserve the flat parser's raw selector validation before body framing.
                string rawSelector = text[q..brace];
                ValidateCssComments(rawSelector, baseOffset + q);
                int bodyEnd = insideMedia ? ScanCss(text, brace + 1, end, "}", baseOffset) : FindCssBoundary(text, brace + 1, "}", baseOffset); if (bodyEnd < 0) Fail(baseOffset + brace, "Unclosed CSS rule.");
                ParseQualifiedRule(text, q, brace, bodyEnd, baseOffset, 0, null, false, ranges);
                q = bodyEnd + 1;
                sawRule = true;
            }
        }

        static bool IsKeyframesAtRule(string text, int at, int end, out int nameEnd)
        {
            nameEnd = at + 1;
            return TryReadCssValueIdentifier(text, at + 1, out nameEnd, out string name) &&
                name.Equals("keyframes", StringComparison.OrdinalIgnoreCase) && nameEnd <= end;
        }

        int ParseKeyframesRule(string text, int at, int atRuleNameEnd, int end, int baseOffset)
        {
            if (++sourceRuleCount > MaxSourceRules) Fail(baseOffset + at, "The document exceeds 256 CSS source rules.");
            int nameStart = SkipLeadingCssTrivia(text, atRuleNameEnd, end, baseOffset);
            if (!TryReadCssValueIdentifier(text, nameStart, out int keyframesNameEnd, out string name))
            { Fail(baseOffset + nameStart, "@keyframes requires one supported name."); return end; }
            if (keyframesNameEnd > end || !IsSupportedKeyframesName(name))
            { Fail(baseOffset + nameStart, "@keyframes requires one supported name."); return end; }
            int brace = ScanCss(text, keyframesNameEnd, end, "{}", baseOffset);
            if (brace < 0 || text[brace] != '{' || SkipLeadingCssTrivia(text, keyframesNameEnd, brace, baseOffset) != brace)
                Fail(baseOffset + keyframesNameEnd, "@keyframes requires one name followed by a block.");
            int bodyEnd = ScanCss(text, brace + 1, end, "}", baseOffset);
            if (bodyEnd < 0 || text[bodyEnd] != '}') Fail(baseOffset + brace, "Unclosed @keyframes block.");

            RgbaColor? from = null, to = null;
            bool percentageStops = false, namedStops = false;
            int cursor = brace + 1;
            while (cursor < bodyEnd)
            {
                int stopStart = SkipLeadingCssTrivia(text, cursor, bodyEnd, baseOffset);
                while (stopStart < bodyEnd && text[stopStart] == ';') stopStart = SkipLeadingCssTrivia(text, stopStart + 1, bodyEnd, baseOffset);
                if (stopStart >= bodyEnd) break;
                int stopBrace = ScanCss(text, stopStart, bodyEnd, "{}", baseOffset);
                if (stopBrace < 0 || text[stopBrace] != '{') Fail(baseOffset + stopStart, "Expected a keyframe endpoint block.");
                int stopEnd = ScanCss(text, stopBrace + 1, bodyEnd, "}", baseOffset);
                if (stopEnd < 0 || stopEnd > bodyEnd) Fail(baseOffset + stopBrace, "Unclosed keyframe endpoint block.");
                string stop = CleanCss(text[stopStart..stopBrace], baseOffset + stopStart).Trim();
                string normalizedStop = stop.ToLowerInvariant();
                bool isFrom = false, named = false;
                if (normalizedStop == "from" || normalizedStop == "to")
                {
                    named = true; isFrom = normalizedStop == "from";
                }
                else if (stop == "0%" || stop == "100%")
                {
                    named = false; isFrom = stop == "0%";
                }
                else Fail(baseOffset + stopStart, "Keyframes support only from/to or 0%/100% endpoints.");
                if (named && percentageStops || !named && namedStops)
                    Fail(baseOffset + stopStart, "Keyframe endpoints must use either from/to or 0%/100%.");
                namedStops |= named; percentageStops |= !named;
                var declarations = ParseDeclarations(text[(stopBrace + 1)..stopEnd], baseOffset + stopBrace + 1,
                    out _, allowImportant: false);
                if (declarations.Count != 1) Fail(baseOffset + stopBrace + 1,
                    "Each keyframe endpoint must declare exactly one supported background-color value.");
                CompiledStyleValue colourDeclaration = declarations[0];
                if (colourDeclaration is not { Key: "background-color", Keyword: StyleKeyword.Value,
                    Value: { Kind: CompiledValueKind.NullableRgbaColor, Value: RgbaColor } })
                    Fail(baseOffset + stopBrace + 1, "Each keyframe endpoint must declare exactly one supported background-color value.");
                RgbaColor colour = (RgbaColor)colourDeclaration.Value.Value!;
                if (isFrom)
                {
                    if (from is not null) Fail(baseOffset + stopStart, "The starting keyframe endpoint is duplicated.");
                    from = colour;
                }
                else
                {
                    if (to is not null) Fail(baseOffset + stopStart, "The ending keyframe endpoint is duplicated.");
                    to = colour;
                }
                cursor = stopEnd + 1;
            }
            if (from is not RgbaColor fromColour || to is not RgbaColor toColour)
            { Fail(baseOffset + at, "@keyframes requires both supported endpoints."); return bodyEnd + 1; }
            keyframes[name] = (fromColour, toColour);
            return bodyEnd + 1;
        }

        void ResolveRuleAnimations()
        {
            if (animationUses.Count == 0) return;
            for (int i = 0; i < rules.Count; i++)
            {
                CompiledStyleRule rule = rules[i];
                if (!rule.Declarations.Any(declaration => animationUses.ContainsKey(declaration))) continue;
                CompiledStyleValue[] declarations = ResolveAnimationDeclarations(rule.Declarations)!;
                rules[i] = rule.ViewportRanges is { } ranges
                    ? CompiledStyleRule.ForViewport(rule.Selector, declarations, ranges, rule.DiagnosticSelectorText)
                    : new CompiledStyleRule(rule.Selector, declarations, rule.DiagnosticSelectorText, rule.MinWidth);
            }
        }

        CompiledStyleValue[]? ResolveAnimationDeclarations(IReadOnlyList<CompiledStyleValue> declarations)
        {
            if (!declarations.Any(declaration => animationUses.ContainsKey(declaration))) return null;
            var resolved = new CompiledStyleValue[declarations.Count];
            for (int i = 0; i < declarations.Count; i++)
            {
                CompiledStyleValue declaration = declarations[i];
                if (declaration.Key != "animation" || !animationUses.TryGetValue(declaration, out AnimationUse? use))
                { resolved[i] = declaration; continue; }
                CompiledValue value = default;
                if (declaration.Keyword == StyleKeyword.Value && use.Request is { } request)
                {
                    if (!keyframes.TryGetValue(request.Name, out var endpoints))
                        throw new HtmlCompilationException(use.File, use.Line, use.Column, $"Animation keyframes '{request.Name}' are not defined.");
                    value = CompiledValue.From(new BackgroundColorKeyframeAnimation(request.Name, request.DurationSeconds,
                        request.Easing, endpoints.From, endpoints.To).ToCanonicalString());
                }
                else if (declaration.Keyword == StyleKeyword.Value)
                    value = CompiledValue.From(string.Empty); // animation:none
                resolved[i] = new CompiledStyleValue(StyleProperties.BackgroundAnimation.Name, declaration.Keyword, value,
                    declaration.Important);
            }
            return resolved;
        }

        static bool IsSupportedKeyframesName(string name) => name.Length is >= 1 and <= 128 &&
            !name.Equals("none", StringComparison.OrdinalIgnoreCase) &&
            name.All(character => !char.IsWhiteSpace(character) && !char.IsControl(character) && character != '|');

        static AnimationRequest? ParseAnimationRequest(string value)
        {
            CssAuthoredToken[] tokens = CssAuthoredTokens.Create(value, maximumTokens: 8, maximumCharacters: 256).Tokens
                .Where(token => token.Kind != CssAuthoredTokenKind.Whitespace).ToArray();
            if (tokens.Length == 1 && tokens[0].Kind == CssAuthoredTokenKind.Identifier &&
                string.Equals(tokens[0].Decoded ?? tokens[0].Text, "none", StringComparison.OrdinalIgnoreCase))
                return null;
            if (tokens.Length != 3 || tokens[0].Kind != CssAuthoredTokenKind.Identifier || tokens[1].Kind != CssAuthoredTokenKind.Dimension ||
                tokens[2].Kind != CssAuthoredTokenKind.Identifier)
                throw new FormatException("animation supports one keyframes name, one positive duration, and one linear, ease or ease-out timing function.");
            string name = tokens[0].Decoded ?? tokens[0].Text;
            if (!IsSupportedKeyframesName(name))
                throw new FormatException("animation requires a supported case-sensitive keyframes name.");
            if (!CssAuthoredTokens.TryReadDimension(tokens[1], out string number, out string unit) ||
                !double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out double duration) ||
                !double.IsFinite(duration) || duration <= 0 ||
                !(unit.Equals("s", StringComparison.OrdinalIgnoreCase) || unit.Equals("ms", StringComparison.OrdinalIgnoreCase)))
                throw new FormatException("animation duration must be finite, positive, and use s or ms.");
            if (unit.Equals("ms", StringComparison.OrdinalIgnoreCase)) duration /= 1000d;
            if (!double.IsFinite(duration) || duration <= 0) throw new FormatException("animation duration must be finite and positive.");
            string timing = tokens[2].Decoded ?? tokens[2].Text;
            TransitionEasing easing = timing.ToLowerInvariant() switch
            {
                "linear" => TransitionEasing.Linear, "ease" => TransitionEasing.Ease, "ease-out" => TransitionEasing.EaseOut,
                _ => throw new FormatException("animation timing supports only linear, ease or ease-out.")
            };
            return new AnimationRequest(name, duration, easing);
        }

        static bool IsMediaAtRule(string text, int at, int end, out int nameEnd)
        {
            nameEnd = at + 1;
            return TryReadCssValueIdentifier(text, at + 1, out nameEnd, out string name) &&
                name.Equals("media", StringComparison.OrdinalIgnoreCase) && nameEnd <= end;
        }

        int ParseMediaGroup(string text, int at, int nameEnd, int end, int baseOffset)
        {
            if (++mediaCount > 256) Fail(baseOffset + at, "The document exceeds 256 CSS media groups.");
            int queryStart = SkipImportTrivia(text, nameEnd, end, baseOffset);
            if (queryStart >= end || text[queryStart] != '(') Fail(baseOffset + at, "Only width and height pixel range conditions are supported in @media.");
            int headerEnd = ScanCss(text, queryStart, end, "{}", baseOffset);
            if (headerEnd < 0 || text[headerEnd] != '{') Fail(baseOffset + queryStart, "Expected '{' after the CSS media condition.");
            string query = text[queryStart..headerEnd];
            var alternatives = new List<ViewportRange>();
            int queryCursor = 0;
            int totalTerms = 0;
            while (queryCursor < query.Length)
            {
                queryCursor = SkipImportTrivia(query, queryCursor, query.Length, baseOffset + queryStart);
                ViewportRange combined = default;
                bool hasTerm = false;
                while (queryCursor < query.Length)
                {
                    if (query[queryCursor] != '(') Fail(baseOffset + queryStart + queryCursor, "Each media range condition must be parenthesised.");
                    int termStart = ++queryCursor;
                    int termEnd = ScanCss(query, termStart, query.Length, ")", baseOffset + queryStart);
                    if (termEnd < 0) Fail(baseOffset + queryStart + termStart - 1, "Unclosed CSS media condition.");
                    var term = ParseMediaTerm(query, termStart, termEnd, baseOffset + queryStart);
                    combined = hasTerm ? Intersect(combined, term) : term;
                    hasTerm = true;
                    if (++totalTerms > 32) Fail(baseOffset + queryStart + termStart, "A media query exceeds 32 range terms.");
                    queryCursor = SkipImportTrivia(query, termEnd + 1, query.Length, baseOffset + queryStart);
                    if (queryCursor == query.Length || query[queryCursor] == ',') break;
                    if (!TryReadCssValueIdentifier(query, queryCursor, out int andEnd, out string conjunction) || !conjunction.Equals("and", StringComparison.OrdinalIgnoreCase))
                        Fail(baseOffset + queryStart + queryCursor, "Only 'and' may join range conditions.");
                    queryCursor = SkipImportTrivia(query, andEnd, query.Length, baseOffset + queryStart);
                    if (queryCursor >= query.Length || query[queryCursor] != '(')
                        Fail(baseOffset + queryStart + andEnd, "The 'and' keyword must be followed by a parenthesised range condition.");
                }
                if (!hasTerm) Fail(baseOffset + queryStart + queryCursor, "A media query requires a range condition.");
                alternatives.Add(combined);
                if (alternatives.Count > 16) Fail(baseOffset + queryStart + queryCursor, "A media query exceeds 16 alternatives.");
                if (queryCursor < query.Length && query[queryCursor] == ',')
                {
                    queryCursor++;
                    if (SkipImportTrivia(query, queryCursor, query.Length, baseOffset + queryStart) == query.Length)
                        Fail(baseOffset + queryStart + queryCursor - 1, "A media query cannot end with an empty alternative.");
                }
            }
            if (alternatives.Count == 0) Fail(baseOffset + queryStart, "A media query requires a range condition.");
            int bodyEnd = ScanCss(text, headerEnd + 1, end, "}", baseOffset);
            if (bodyEnd < 0) Fail(baseOffset + headerEnd, "Unclosed CSS media group.");
            ParseStyleRange(text, headerEnd + 1, bodyEnd, baseOffset, Array.AsReadOnly(alternatives.ToArray()), true);
            return bodyEnd + 1;

            ViewportRange ParseMediaTerm(string source, int termStart, int termEnd, int sourceOffset)
            {
                int cursor = SkipImportTrivia(source, termStart, termEnd, sourceOffset);
                if (!TryReadCssValueIdentifier(source, cursor, out int featureEnd, out string feature))
                    Fail(sourceOffset + cursor, "Expected a media range feature.");
                feature = feature.ToLowerInvariant();
                if (feature is not ("min-width" or "max-width" or "min-height" or "max-height"))
                    Fail(sourceOffset + cursor, "Only min-width, max-width, min-height and max-height are supported.");
                cursor = SkipImportTrivia(source, featureEnd, termEnd, sourceOffset);
                if (cursor >= termEnd || source[cursor++] != ':') Fail(sourceOffset + cursor, "Expected ':' after the media feature.");
                cursor = SkipImportTrivia(source, cursor, termEnd, sourceOffset);
                double value = 0;
                if (!TryReadCssNumberPrefix(source, cursor, out int numberEnd, out bool nonZeroMantissa) ||
                    !CssSelectedValueParser.TryParseCssNumber(source[cursor..numberEnd], out value) || value < 0)
                    Fail(sourceOffset + cursor, "A media range must use a finite non-negative pixel value.");
                bool hasUnit = TryReadCssValueIdentifier(source, numberEnd, out int unitEnd, out string unit) && unit.Equals("px", StringComparison.OrdinalIgnoreCase);
                if (!hasUnit && nonZeroMantissa) Fail(sourceOffset + numberEnd, "A media range must use px unless its value is unitless zero.");
                cursor = SkipImportTrivia(source, hasUnit ? unitEnd : numberEnd, termEnd, sourceOffset);
                if (cursor != termEnd) Fail(sourceOffset + cursor, "Unexpected content in media range condition.");
                return feature switch
                {
                    "min-width" => new(value, null, null, null), "max-width" => new(null, value, null, null),
                    "min-height" => new(null, null, value, null), _ => new(null, null, null, value)
                };
            }

            static ViewportRange Intersect(ViewportRange a, ViewportRange b) => new(
                Max(a.MinWidth, b.MinWidth), Min(a.MaxWidth, b.MaxWidth), Max(a.MinHeight, b.MinHeight), Min(a.MaxHeight, b.MaxHeight));
            static double? Max(double? a, double? b) => a is null ? b : b is null ? a : Math.Max(a.Value, b.Value);
            static double? Min(double? a, double? b) => a is null ? b : b is null ? a : Math.Min(a.Value, b.Value);
        }

        void ParseQualifiedRule(string text, int selectorStart, int brace, int bodyEnd, int baseOffset, int depth, Selector? parent, bool nested, IReadOnlyList<ViewportRange>? ranges)
        {
            int ruleOffset = baseOffset + selectorStart;
            if (nested && depth > 8) Fail(ruleOffset, "CSS nesting exceeds 8 qualified-rule levels.");
            if (!nested && rules.Count >= MaxRules) Fail(ruleOffset, "The document exceeds 256 style rules.");
            if (++sourceRuleCount > MaxSourceRules) Fail(ruleOffset, "The document exceeds 256 CSS source rules.");
            string rawSelector = text[selectorStart..brace];
            string authored = CleanSelector(rawSelector, ruleOffset);
            Selector parsed;
            string selectorText;
            if (!nested)
            {
                selectorText = authored;
                if (rules.Count >= MaxRules) Fail(ruleOffset, "The document exceeds 256 style rules.");
                parsed = ParseSelector(selectorText, ruleOffset);
            }
            else
            {
                selectorText = LowerNestedSelector(authored, parent!.SourceText, ruleOffset);
                if (rules.Count >= MaxRules) Fail(ruleOffset, "The document exceeds 256 style rules.");
                CheckSelectorBudget(selectorText, ruleOffset);
                parsed = ParseSelector(selectorText, ruleOffset);
            }

            // The enclosing scan has already validated the complete body, including
            // cumulative lexical nesting depth. Keep ranges into the original source.
            var children = new List<(int Start, int Brace, int End)>();
            int cursor = brace + 1;
            while (cursor < bodyEnd)
            {
                int item = SkipLeadingCssTrivia(text, cursor, bodyEnd, baseOffset);
                while (item < bodyEnd && text[item] == ';') item = SkipLeadingCssTrivia(text, item + 1, bodyEnd, baseOffset);
                if (item >= bodyEnd) break;
                if (text[item] == '@') Fail(baseOffset + item, "Nested CSS at-rules are unsupported.");
                if (text[item] != '&')
                {
                    int semi = FindCssBoundary(text, item, ";}", baseOffset);
                    if (semi < 0 || semi >= bodyEnd) break;
                    cursor = semi + 1;
                    continue;
                }
                int childBrace = FindCssBoundary(text, item, "{}", baseOffset);
                if (childBrace < 0 || text[childBrace] != '{') Fail(baseOffset + item, "Expected '{' after nested selector.");
                int childEnd = FindCssBoundary(text, childBrace + 1, "}", baseOffset);
                if (childEnd < 0 || childEnd > bodyEnd) Fail(baseOffset + childBrace, "Unclosed nested CSS rule.");
                if (children.Count >= MaxSourceRules - sourceRuleCount)
                    Fail(baseOffset + item, "The document exceeds 256 CSS source rules.");
                children.Add((item, childBrace, childEnd));
                cursor = childEnd + 1;
            }

            if (children.Count == 0)
            {
                var decl = ParseDeclarations(text[(brace + 1)..bodyEnd], baseOffset + brace + 1, out var offsets);
                AddCompiledRule(parsed, selectorText, decl, ruleOffset, offsets, ranges);
                return;
            }

            int runStart = brace + 1;
            foreach (var child in children)
            {
                EmitRun(runStart, child.Start);
                ParseQualifiedRule(text, child.Start, child.Brace, child.End, baseOffset, depth + 1,
                    parsed, true, ranges);
                runStart = child.End + 1;
            }
            EmitRun(runStart, bodyEnd);

            void EmitRun(int start, int end)
            {
                int first = SkipLeadingCssTrivia(text, start, end, baseOffset);
                while (first < end && text[first] == ';') first = SkipLeadingCssTrivia(text, first + 1, end, baseOffset);
                if (first >= end) return;
                // Ignore only empty terminators and trivia. ParseDeclarations retains
                // its existing balanced-value framing and semantic recovery policy.
                if (rules.Count >= MaxRules) Fail(ruleOffset, "The document exceeds 256 style rules.");
                var decl = ParseDeclarations(text[start..end], baseOffset + start, out var offsets);
                AddCompiledRule(parsed, selectorText, decl, ruleOffset, offsets, ranges);
            }

            void AddCompiledRule(Selector effective, string effectiveText, List<CompiledStyleValue> decl, int ownerOffset, List<int>? offsets, IReadOnlyList<ViewportRange>? guard)
            {
                CompiledStyleRule compiled = guard is null
                    ? new CompiledStyleRule(effective, decl, effectiveText)
                    : guard.Count == 1 && guard[0] is { MinWidth: double minWidth, MaxWidth: null, MinHeight: null, MaxHeight: null }
                        ? new CompiledStyleRule(effective, decl, effectiveText, minWidth)
                        : CompiledStyleRule.ForViewport(effective, decl, guard, effectiveText);
                int ri = rules.Count; rules.Add(compiled);
                if (locations is null) return;
                AddSourceLocation(CompiledSourceRecordKind.Rule, ri, 0, ownerOffset);
                for (int i = 0; i < decl.Count; i++) AddSourceLocation(CompiledSourceRecordKind.RuleDeclaration, ri, i, offsets![i]);
            }
        }

        void CheckSelectorBudget(string selector, int offset)
        {
            if (selector.Length > 1024 || selector.Count(c => c == ',') >= 16 || selector.Count(c => c is '>' or '+' or '~' or '\t' or '\r' or '\n' or ' ') > 64)
                Fail(offset, "Selector exceeds the prototype length or complexity limit.");
        }

        void ValidateCssComments(string text, int offset)
        {
            _ = CreateCssTextView(text, offset);
        }

        string CleanSelector(string text, int offset)
        {
            CssTextView view = CreateCssTextView(text, offset);
            string cleaned = view.Text;
            string unrepaired = view.UnrepairedText;
            long cleanedLength = 0, firstContent = -1, lastContentEnd = -1;
            long commas = 0, complexity = 0, complexityAtLastContent = 0, leadingComplexity = 0;
            foreach (char c in unrepaired)
            {
                if (c == ',') commas++;
                if (c is '>' or '+' or '~' or '\t' or '\r' or '\n' or ' ')
                {
                    complexity++;
                    if (firstContent < 0) leadingComplexity++;
                }
                if (!CssSelectedValueParser.IsCssWhitespace(c))
                {
                    if (firstContent < 0) firstContent = cleanedLength;
                    lastContentEnd = cleanedLength + 1;
                    complexityAtLastContent = complexity;
                }
                cleanedLength++;
            }
            long resultLength = firstContent < 0 ? 0 : lastContentEnd - firstContent;
            if (resultLength > 1024 || commas >= 16 || complexityAtLastContent - leadingComplexity > 64)
                Fail(offset, "Selector exceeds the prototype length or complexity limit.");
            if (firstContent < 0) return string.Empty;
            int first = 0, last = cleaned.Length;
            while (first < last && CssSelectedValueParser.IsCssWhitespace(cleaned[first])) first++;
            while (last > first && CssSelectedValueParser.IsCssWhitespace(cleaned[last - 1])) last--;
            string selector = cleaned[first..last];
            CheckSelectorBudget(selector, offset);
            return selector;
        }

        Selector ParseSelector(string selector, int offset)
        {
            try { return Selector.Parse(selector); }
            catch (Exception ex) { throw Error(offset, $"Unsupported selector: {ex.Message}"); }
        }

        string LowerNestedSelector(string child, string parent, int offset)
        {
            var branches = new List<string>(); int start = 0;
            while (start <= child.Length)
            {
                int comma = FindCssBoundary(child, start, ",", offset);
                int end = comma < 0 ? child.Length : comma;
                string branch = CssSelectedValueParser.TrimCssWhitespace(child[start..end]);
                if (branch.Length == 0 || branch[0] != '&') Fail(offset, "Every nested selector branch must begin with '&'.");
                int nestingTokens = 0;
                ScanCss(branch, 0, branch.Length, "", offset + start, (a, length, _, comment) =>
                {
                    // ScanCss groups ordinary characters into spans. Count literal
                    // ampersands in those spans, but ignore quoted and escaped spans.
                    if (!comment && branch[a] is not ('\\' or '\'' or '"'))
                        for (int i = a; i < a + length; i++) if (branch[i] == '&') nestingTokens++;
                });
                if (nestingTokens != 1) Fail(offset, "A nested selector branch must contain exactly one nesting token.");
                string suffix = branch[1..];
                if (suffix.Length > 0 && (char.IsLetterOrDigit(suffix[0]) || suffix[0] == '_' || suffix[0] == '-' || suffix[0] >= '\u0080'))
                    Fail(offset, "A nesting token must be followed by a compound suffix or combinator.");
                branches.Add(suffix);
                if (comma < 0) break;
                start = comma + 1;
            }
            long generatedLength = (long)branches.Count * (parent.Length + 5L) + branches.Sum(s => (long)s.Length) + branches.Count - 1;
            long generatedCommas = (long)branches.Count * parent.Count(c => c == ',') + branches.Sum(s => (long)s.Count(c => c == ',')) + branches.Count - 1;
            long generatedComplexity = (long)branches.Count * parent.Count(c => c is '>' or '+' or '~' or '\t' or '\r' or '\n' or ' ') +
                branches.Sum(s => (long)s.Count(c => c is '>' or '+' or '~' or '\t' or '\r' or '\n' or ' '));
            if (generatedLength > 1024 || generatedCommas >= 16 || generatedComplexity > 64)
                Fail(offset, "Selector exceeds the prototype length or complexity limit.");
            var output = new System.Text.StringBuilder((int)generatedLength);
            for (int i = 0; i < branches.Count; i++)
            {
                if (i > 0) output.Append(',');
                output.Append(":is(").Append(parent).Append(')').Append(branches[i]);
            }
            return output.ToString();
        }

        int ParseImport(string text, int at, int baseOffset, string? containingIdentity)
        {
            int i = at + 1;
            var name = new System.Text.StringBuilder();
            while (i < text.Length)
            {
                char c = text[i];
                if (c == '\\')
                {
                    int escapeOffset = i++;
                    if (i >= text.Length || text[i] is '\r' or '\n' or '\f') Fail(baseOffset + escapeOffset, "Unsupported CSS at-rule.");
                    int codePoint = ReadCssEscapedCodePoint(text, i, out int consumed);
                    name.Append(char.ConvertFromUtf32(codePoint));
                    i += consumed;
                }
                else if (char.IsAsciiLetterOrDigit(c) || c is '_' or '-' || c >= '\u0080')
                {
                    name.Append(c);
                    i++;
                }
                else break;
            }
            const string importName = "import";
            if (name.Length != importName.Length) Fail(baseOffset + at, "Unsupported CSS at-rule.");
            for (int nameIndex = 0; nameIndex < importName.Length; nameIndex++)
            {
                char c = name[nameIndex];
                if (c is >= 'A' and <= 'Z') c = (char)(c + ('a' - 'A'));
                if (c != importName[nameIndex]) Fail(baseOffset + at, "Unsupported CSS at-rule.");
            }
            i = SkipImportTrivia(text, i, text.Length, baseOffset);
            if (i >= text.Length || text[i] is not ('\'' or '"'))
                Fail(baseOffset + at, relativeCssSource is null
                    ? "@import requires one quoted catalogue identity."
                    : "@import requires one quoted local stylesheet path.");
            string requested = ReadImportString(text, ref i, baseOffset);
            i = SkipImportTrivia(text, i, text.Length, baseOffset);
            if (i >= text.Length || text[i] != ';') Fail(baseOffset + at, "@import must end with a semicolon.");
            if (relativeCssSource is not null) relativeCssReferenceObserved?.Invoke();
            importOccurrences++;
            if (importOccurrences > 64) Fail(baseOffset + at, "CSS imports exceed 64 occurrences.");
            if (relativeCssSource is not null)
            {
                string resolved = relativeCssSource.ProjectRootMode
                    ? ResolveProjectRootImport(requested, baseOffset + at, "CSS import")
                    : ResolveImport(containingIdentity, requested, baseOffset + at);
                ParseRelativeStyleSheet(resolved, baseOffset + at, "CSS import");
            }
            else
            {
                string resolved = ResolveImport(containingIdentity!, requested, baseOffset + at);
                ParseCataloguedStyleSheet(resolved, baseOffset + at);
            }
            return i + 1;
        }

        void ParseRelativeStyleSheet(string requested, int referenceOffset, string referenceKind)
        {
            RelativeCssInput input;
            try { input = relativeCssSource!.ProjectRootMode ? relativeCssSource.ReadReference(activeFile, requested) : relativeCssSource.Read(requested); }
            catch (Exception error) when (error is ArgumentException or InvalidDataException or IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException or OverflowException)
            {
                Fail(referenceOffset, $"Unable to read {referenceKind.ToLowerInvariant()} '{requested}': {error.Message}");
                return;
            }

            ExpandStyleSheet(new CssStyleSheetInput(input.Identity, input.Path, input.Text), referenceOffset);
        }

        void ParseCataloguedStyleSheet(string resolved, int referenceOffset)
        {
            if (!catalogue!.TryGetValue(resolved, out string? imported)) Fail(referenceOffset, $"CSS import '{resolved}' is not in the supplied catalogue.");
            ExpandStyleSheet(new CssStyleSheetInput(resolved, resolved, imported!), referenceOffset);
        }

        void ExpandStyleSheet(CssStyleSheetInput sheet, int referenceOffset)
        {
            if (!activeImports.Add(sheet.Identity))
                Fail(referenceOffset, $"CSS import cycle: {string.Join(" -> ", importChain.Append(sheet.Identity))}.");
            importChain.Add(sheet.Identity);
            importedDepth++;
            var oldSource = activeSource; var oldFile = activeFile; var oldIdentity = activeIdentity;
            try
            {
                if (importedDepth > 8) Fail(referenceOffset, "CSS import nesting exceeds 8 sheets.");
                expandedCssUnits = checked(expandedCssUnits + sheet.Text.Length);
                if (expandedCssUnits > 2_048_000) Fail(referenceOffset, "Expanded CSS exceeds 2,048,000 characters.");
                activeSource = sheet.Text; activeFile = sheet.DiagnosticPath; activeIdentity = sheet.Identity;
                ParseStyle(new InlineStyleSource(0, sheet.Text));
            }
            finally
            {
                activeSource = oldSource; activeFile = oldFile; activeIdentity = oldIdentity;
                importedDepth--; activeImports.Remove(sheet.Identity); importChain.RemoveAt(importChain.Count - 1);
            }
        }

        sealed record CssStyleSheetInput(string Identity, string DiagnosticPath, string Text);

        string ReadImportString(string text, ref int i, int baseOffset)
        {
            char quote = text[i++]; var result = new System.Text.StringBuilder();
            while (i < text.Length && text[i] != quote)
            {
                if (text[i] is '\r' or '\n' or '\f') Fail(baseOffset + i, "Unescaped newline in CSS import string.");
                if (text[i] != '\\') { result.Append(text[i++]); continue; }
                int escape = i++; if (i >= text.Length) Fail(baseOffset + escape, "Trailing CSS escape.");
                if (text[i] is '\r' or '\n' or '\f')
                {
                    if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                    i++; continue;
                }
                int cp = ReadCssEscapedCodePoint(text, i, out int consumed);
                result.Append(char.ConvertFromUtf32(cp)); i += consumed;
            }
            if (i >= text.Length) Fail(baseOffset + i, "Unclosed CSS import string.");
            i++; return result.ToString();
        }

        string ResolveImport(string? containing, string requested, int offset, string referenceKind = "CSS import")
        {
            ValidateImportToken(requested, offset, referenceKind);
            var parts = containing is null ? new List<string>() : containing.Split('/').SkipLast(1).ToList();
            foreach (var segment in requested.Split('/'))
            {
                if (segment == ".") continue;
                if (segment == "..")
                {
                    if (parts.Count == 0)
                        Fail(offset, relativeCssSource is null
                            ? $"{referenceKind} escapes the catalogue root."
                            : $"{referenceKind} escapes the form directory.");
                    parts.RemoveAt(parts.Count - 1);
                }
                else parts.Add(segment);
            }
            string result = string.Join('/', parts);
            if (result.Length > 256 || !ValidIdentity(result)) Fail(offset, $"{referenceKind} resolves to an invalid catalogue identity.");
            return result;
        }

        string ResolveProjectRootImport(string requested, int offset, string referenceKind)
        {
            ValidateImportToken(requested, offset, referenceKind);
            if (requested.Length > 256) Fail(offset, $"{referenceKind} resolves to an invalid catalogue identity.");
            if (OperatingSystem.IsWindows() && requested.Split('/').Any(segment => segment is not ("." or "..") && segment.EndsWith(".", StringComparison.Ordinal)))
                Fail(offset, $"{referenceKind} identity contains a path segment ending in a dot, which Windows does not preserve.");
            return requested;
        }

        void ValidateImportToken(string requested, int offset, string referenceKind)
        {
            if (requested.Length == 0 || requested.Contains(':') || requested.Contains('\\') || requested.Contains('?') || requested.Contains('#') || requested.StartsWith('/') || requested.StartsWith("//", StringComparison.Ordinal))
                Fail(offset, $"Forbidden {referenceKind} identity.");
            foreach (string segment in requested.Split('/'))
                if (segment.Length == 0 || segment.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-')))
                    Fail(offset, $"{referenceKind} identity contains unsupported characters.");
        }

        List<CompiledStyleValue> ParseDeclarations(string text, int offset, out List<int>? declarationOffsets,
            bool resolveInlineDuplicates = false, bool allowImportant = true)
        {
            var result = new List<CompiledStyleValue>();
            List<int>? offsets = locations is null ? null : [];
            int start = 0;
            while (start < text.Length)
            {
                int end = FindCssBoundary(text, start, ";", offset); if (end < 0) end = text.Length;
                string raw = text[start..end];
                int first = SkipLeadingCssTrivia(raw, 0, raw.Length, offset + start);
                int trailing = raw.Length;
                bool hasNonCssTrailingWhitespace = false;
                while (trailing > first && char.IsWhiteSpace(raw[trailing - 1]))
                {
                    hasNonCssTrailingWhitespace |= raw[trailing - 1] is not (' ' or '\t' or '\r' or '\n' or '\f');
                    trailing--;
                }
                string part = first == raw.Length ? string.Empty : raw[first..].TrimEnd();
                if (part.Length == 0) { start = end + 1; continue; }
                int declarationOffset = offset + start + first;
                int colon = FindCssBoundary(part, 0, ":", declarationOffset); if (colon < 1) Fail(declarationOffset, "Expected CSS property: value.");
                string rawKey = part[..colon];
                _ = CleanCss(rawKey, declarationOffset); // Validate the existing comment boundaries without joining identifiers.
                string key = ParseDeclarationName(rawKey, declarationOffset);
                bool customProperty = key.StartsWith("--", StringComparison.Ordinal);
                string rawAuthoredValue = raw[first..][(colon + 1)..];
                int rawValueOffset = declarationOffset + colon + 1;
                string cleanedAuthoredValue = CleanCss(rawAuthoredValue, rawValueOffset);
                bool authoredCandidate = customProperty || (key != "transition" && (IsVariableCapableLonghand(key) || IsVariableCapableShorthand(key) || key == "background") &&
                    (cleanedAuthoredValue.Contains("var", StringComparison.OrdinalIgnoreCase) || cleanedAuthoredValue.Contains('\\')));
                string valuePart = authoredCandidate ? raw[first..] : part;
                string rawValue;
                int importantBang, rawImportantBang;
                CssTextView rawValueView;
                try { rawValueView = CreateCssTextView(valuePart[(colon + 1)..], rawValueOffset, declarationValue: true); }
                catch (CssDeclarationRejectionException ex)
                {
                    if (warningCollector is null) throw Error(declarationOffset, ex.Message);
                    int mapped = Math.Clamp(MapActiveOffset(declarationOffset), 0, activeSource.Length);
                    (int line, int column) = SourcePosition(activeSource, mapped);
                    warningCollector.Add(new(activeFile, line, column, $"Skipped unsupported or invalid CSS declaration: {ex.Message}"));
                    start = end + 1;
                    continue;
                }
                rawValue = CleanCss(valuePart[(colon + 1)..], rawValueOffset, out importantBang, out rawImportantBang, existingView: rawValueView);
                var stagedValues = new List<CompiledStyleValue>();
                try
                {
                    if (key == "gap" && (rawValueView.HasNonCssWhitespace || hasNonCssTrailingWhitespace))
                        throw new CssDeclarationRejectionException("'gap' expects one or two non-negative pixel lengths separated by CSS whitespace.");
                    if ((IsEdgeShorthand(key) || IsBorderShorthand(key) || IsFlexShorthand(key) || IsFlexFlowShorthand(key) || IsGridColumnShorthand(key)) &&
                        (rawValueView.HasNonCssWhitespace ||
                         (IsBorderShorthand(key) || IsFlexShorthand(key) || IsFlexFlowShorthand(key) || IsGridColumnShorthand(key)) && hasNonCssTrailingWhitespace))
                        throw new CssDeclarationRejectionException( key is "padding" or "margin"
                            ? $"Expected one to four non-negative pixel values for '{key}'."
                            : IsBorderShorthand(key)
                                ? $"Expected supported values separated by CSS whitespace for '{key}'."
                                : IsFlexShorthand(key)
                                    ? "Expected supported values separated by CSS whitespace for 'flex'."
                                    : IsFlexFlowShorthand(key)
                                        ? "Expected supported values separated by CSS whitespace for 'flex-flow'."
                                        : IsGridColumnShorthand(key)
                                            ? "Expected grid-column placements separated by at most one slash and CSS whitespace."
                                : $"Expected one to four supported values for '{key}'.");
                    int leadingTrim;
                    string value;
                    if (authoredCandidate)
                    {
                        leadingTrim = 0;
                        while (leadingTrim < rawValue.Length && CssSelectedValueParser.IsCssWhitespace(rawValue[leadingTrim])) leadingTrim++;
                        value = CssAuthoredTokens.TrimWhitespace(rawValue);
                    }
                    else
                    {
                        leadingTrim = rawValue.Length - rawValue.TrimStart().Length;
                        value = rawValue.Trim();
                    }
                    if (importantBang >= 0) importantBang -= leadingTrim;
                    bool important = StripImportant(ref value, importantBang, valuePart[(colon + 1)..], rawImportantBang, rawValueOffset);
                    if (important && !allowImportant)
                        Fail(declarationOffset, "The !important priority is unsupported in keyframes.");
                    StyleKeyword keyword = StyleKeyword.Value;
                    if (!value.Contains('\\'))
                        CssSelectedValueParser.TryGetStyleKeyword(CssSelectedValueParser.ClassifyCssWideIdentifier(value), out keyword);
                    else if (!rawValueView.HasNonCssWhitespace && !hasNonCssTrailingWhitespace)
                        CssSelectedValueParser.TryGetStyleKeyword(CssSelectedValueParser.ClassifyCssWideKeyword(value), out keyword);
                    string lower = value.ToLowerInvariant();
                    bool hasVariableReference = false;
                    CssAuthoredTokens? authoredTokens = null;
                    bool mayContainVariable = value.Contains("var", StringComparison.OrdinalIgnoreCase) || value.Contains('\\');
                    if (customProperty || key != "transition" && mayContainVariable && (key == "background" || IsVariableCapableLonghand(key) || IsVariableCapableShorthand(key)))
                    {
                        if (IsVariableCapableShorthand(key))
                        {
                            try
                            {
                                int framingLimit = Math.Max(1, value.Length);
                                var probe = CssAuthoredTokens.Create(value, maximumTokens: framingLimit, maximumCharacters: framingLimit);
                                hasVariableReference = probe.Tokens.Any(CssAuthoredTokens.IsVarFunction);
                                if (hasVariableReference) authoredTokens = CssAuthoredTokens.Create(value);
                            }
                            catch (FormatException ex) { throw Error(declarationOffset, ex.Message); }
                            if (hasVariableReference)
                            {
                                try { CssAuthoredTokens.ValidateVarFunctions(authoredTokens!); }
                                catch (FormatException ex) { throw new CssDeclarationRejectionException(ex.Message); }
                            }
                        }
                        else
                        {
                            try { authoredTokens = CssAuthoredTokens.Create(value); }
                            catch (FormatException ex) { throw Error(declarationOffset, ex.Message); }
                            try { CssAuthoredTokens.ValidateVarFunctions(authoredTokens); }
                            catch (FormatException ex) { throw new CssDeclarationRejectionException(ex.Message); }
                            hasVariableReference = authoredTokens.Tokens.Any(CssAuthoredTokens.IsVarFunction);
                        }
                    }
                    if (customProperty && keyword == StyleKeyword.Value && authoredTokens is not null)
                    {
                        var customKeyword = CssSelectedValueParser.ClassifyCssWideKeyword(value);
                        if (CssSelectedValueParser.TryGetStyleKeyword(customKeyword, out StyleKeyword customStyleKeyword))
                        {
                            keyword = customStyleKeyword;
                        }
                        else if (customKeyword is CssSelectedValueParser.CssWideKeywordKind.UnsupportedRevert or CssSelectedValueParser.CssWideKeywordKind.UnsupportedRevertLayer)
                            throw new CssDeclarationRejectionException("The custom property value uses unsupported 'revert' or 'revert-layer'.");
                    }
                    if (keyword == StyleKeyword.Value && key != "font-family" && value.Contains('\\'))
                    {
                        bool hasNonCssWhitespace = rawValueView.HasNonCssWhitespace;
                        if (!hasNonCssWhitespace && !hasNonCssTrailingWhitespace &&
                            TryDecodeEscapedWideKeyword(value, out StyleKeyword escapedKeyword))
                            keyword = escapedKeyword;
                    }
                    bool escapedWideCandidate = value.Contains('\\') && TryDecodeEscapedWideKeyword(value, out _);
                    if (value.Contains('\\') && key is not ("font-family" or "box-shadow") && !escapedWideCandidate &&
                        (rawValueView.HasNonCssWhitespace || hasNonCssTrailingWhitespace))
                        throw new CssDeclarationRejectionException("Non-CSS whitespace is unsupported in escaped CSS values.");
                    if (key == "font-family" && !hasVariableReference)
                    {
                        if (value.Length > 512) Fail(declarationOffset, "Font family lists are limited to 512 characters.");
                        if (value.Split(',').Length > 16) Fail(declarationOffset, "Font family lists are limited to 16 families.");
                        try
                        {
                            (value, StyleKeyword decodedKeyword) = CssSelectedValueParser.NormalizeFontFamily(value, false);
                            if (decodedKeyword != StyleKeyword.Value) keyword = decodedKeyword;
                        }
                        catch (CssSelectedValueParser.CssFontFamilyLimitException ex) { Fail(declarationOffset, ex.Message); }
                        catch (Exception ex) when ((ex is FormatException or ArgumentException) && ex is not HtmlCompilationException) { throw new CssDeclarationRejectionException(ex.Message); }
                        if (keyword == StyleKeyword.Value && value.Split(',').Length > 16) Fail(declarationOffset, "Font family lists are limited to 16 families.");
                    }
                    if (keyword == StyleKeyword.Value && !customProperty && !hasVariableReference)
                    {
                        value = NormalizeDirectValueKeyword(key, value);
                        lower = value.ToLowerInvariant();
                    }
                    if (key == "animation")
                    {
                        AnimationRequest? request = null;
                        if (keyword == StyleKeyword.Value)
                        {
                            try { request = ParseAnimationRequest(value); }
                            catch (FormatException error) { throw Error(declarationOffset, error.Message); }
                        }
                        var animation = new CompiledStyleValue(key, keyword,
                            keyword == StyleKeyword.Value ? CompiledValue.From(request is null ? string.Empty : request.Name) : default, important);
                        stagedValues.Add(animation);
                        int mappedOffset = Math.Clamp(MapActiveOffset(declarationOffset), 0, activeSource.Length);
                        (int line, int column) = SourcePosition(activeSource, mappedOffset);
                        animationUses.Add(animation, new AnimationUse(request, activeFile, line, column));
                    }
                    else if (customProperty)
                    {
                        stagedValues.Add(new(key, keyword, keyword == StyleKeyword.Value ? CompiledValue.From(value) : default,
                            important, CompiledStyleDeclarationKind.CustomProperty));
                    }
                    else if (keyword == StyleKeyword.Value && hasVariableReference && IsVariableCapableLonghand(key))
                    {
                        stagedValues.Add(new(key, keyword, CompiledValue.From(value), important,
                            CompiledStyleDeclarationKind.DeferredLonghand));
                    }
                    else if (keyword == StyleKeyword.Value && hasVariableReference && IsVariableCapableShorthand(key))
                    {
                        stagedValues.Add(new(key, keyword, CompiledValue.From(value), important,
                            CompiledStyleDeclarationKind.DeferredShorthand));
                    }
                    else if (key == "gap" || key == "background" || IsBorderShorthand(key) || IsEdgeShorthand(key) || IsFlexShorthand(key) || IsFlexFlowShorthand(key) || IsGridColumnShorthand(key) || key == "overflow")
                    {
                        IReadOnlyList<(string Key, string Value, StyleKeyword Keyword)> expansions;
                        try { expansions = CssSelectedValueParser.ExpandShorthand(key, value, keyword, retainScalarGap: true); }
                        catch (CssSelectedValueParser.CssMathLimitException) { throw; }
                        catch (Exception ex) when (ex is FormatException or ArgumentException)
                        { throw new CssDeclarationRejectionException(ex.Message); }
                        foreach (var (expandedKey, expandedValue, expandedKeyword) in expansions)
                        {
                            CompiledValue expandedTyped = default;
                            if (expandedKeyword == StyleKeyword.Value)
                            {
                                try
                                {
                                    string expandedTypedValue = expandedKey == "background-color"
                                        ? NormalizeLonghandColour(expandedValue, hasNonCssTrailingWhitespace, rawValueView.HasNonCssWhitespace)
                                        : expandedValue;
                                    expandedTyped = ConvertTypedLonghand(expandedKey, expandedTypedValue);
                                }
                                catch (Exception ex) when ((ex is FormatException or ArgumentException) && ex is not HtmlCompilationException) { throw new CssDeclarationRejectionException(ex.Message); }
                            }
                            stagedValues.Add(new(expandedKey, expandedKeyword, expandedTyped, important));
                        }
                    }
                    else
                    {
                        CompiledValue typed = default;
                        if (keyword == StyleKeyword.Value)
                        {
                            try
                            {
                                string typedValue = IsLonghandColour(key)
                                    ? NormalizeLonghandColour(value, hasNonCssTrailingWhitespace, rawValueView.HasNonCssWhitespace)
                                    : value;
                                typed = ConvertTypedLonghand(key, typedValue);
                            }
                            catch (Exception ex) when ((ex is FormatException or ArgumentException) && ex is not HtmlCompilationException) { throw new CssDeclarationRejectionException(ex.Message); }
                        }
                        else if (!IsSupportedStyleKey(key)) throw new CssDeclarationRejectionException($"Unsupported CSS property '{key}'.");
                        stagedValues.Add(new(key, keyword, typed, important));
                    }

                    result.AddRange(stagedValues);
                    if (offsets is not null)
                        for (int i = 0; i < stagedValues.Count; i++) offsets.Add(declarationOffset);
                }
                catch (CssSelectedValueParser.CssMathLimitException ex)
                {
                    throw Error(declarationOffset, ex.Message);
                }
                catch (CssDeclarationRejectionException ex)
                {
                    if (rawValueView.FirstLegacyFatalCommentOffset is int legacyGap)
                        Fail(rawValueOffset + legacyGap, ex.Message);
                    if (warningCollector is null) throw Error(declarationOffset, ex.Message);
                    int mapped = Math.Clamp(MapActiveOffset(declarationOffset), 0, activeSource.Length);
                    (int line, int column) = SourcePosition(activeSource, mapped);
                    warningCollector.Add(new(activeFile, line, column, $"Skipped unsupported or invalid CSS declaration: {ex.Message}"));
                }
                start = end + 1;
            }
            if (resolveInlineDuplicates)
            {
                var winners = new Dictionary<string, int>(StringComparer.Ordinal);
                for (int i = 0; i < result.Count; i++)
                    if (!winners.TryGetValue(result[i].Key, out int previous) || result[i].Important || !result[previous].Important)
                        winners[result[i].Key] = i;
                var ordered = winners.Values.OrderBy(i => i).ToArray();
                if (offsets is not null) offsets = ordered.Select(i => offsets[i]).ToList();
                result = ordered.Select(i => result[i]).ToList();
            }
            declarationOffsets = offsets;
            return result;

            CompiledValue ConvertTypedLonghand(string key, string value) => CssSelectedValueParser.Parse(key, value);

            static bool IsLonghandColour(string key) => key is "color" or "background-color" or
                "-gubb-slider-track-color" or "-gubb-slider-focus-outline-color" or
                "-gubb-slider-track-top-edge-color" or "-gubb-slider-track-bottom-edge-color" or
                "-gubb-choice-face-color" or "-gubb-choice-edge-color" or "-gubb-choice-far-edge-color" or "-gubb-choice-mark-color" or "-gubb-menu-check-color" or "-gubb-text-editor-frame-color" or
                "-gubb-text-editor-focus-frame-color" or "-gubb-text-editor-selection-background-color" or
                "border-left-color" or "border-right-color" or "border-top-color" or "border-bottom-color";

            string NormalizeLonghandColour(string value, bool hasNonCssTrailingWhitespace, bool hasNonCssWhitespaceOutsideComments)
            {
                if (!value.Contains('\\')) return value;
                if (!TryReadCssValueIdentifier(value, 0, out int end, out string name) || end != value.Length) return value;
                if (!CssSelectedValueParser.TryNamedColour(name, out _)) return value;
                if (hasNonCssTrailingWhitespace || hasNonCssWhitespaceOutsideComments)
                    throw new FormatException("Escaped colour values may use only CSS whitespace separators.");
                return name;
            }

            string ParseDeclarationName(string rawName, int declarationOffset)
            {
                int i = SkipLeadingCssTrivia(rawName, 0, rawName.Length, declarationOffset);
                if (i >= rawName.Length || !WouldStartIdentifier(rawName, i))
                    Fail(declarationOffset, "Expected one CSS identifier as the property name.");

                var decoded = new System.Text.StringBuilder(rawName.Length);
                while (i < rawName.Length)
                {
                    if (rawName[i] == '\\')
                    {
                        if (i + 1 >= rawName.Length || IsCssNewline(rawName[i + 1]))
                            Fail(declarationOffset, "Invalid CSS escape in property name.");
                        int scalar = ReadCssEscapedCodePoint(rawName, i + 1, out int consumed);
                        decoded.Append(char.ConvertFromUtf32(scalar));
                        i += consumed + 1;
                        continue;
                    }

                    int next = ReadCodePoint(rawName, i, out int length);
                    if (!IsIdentifierCodePoint(next)) break;
                    decoded.Append(char.ConvertFromUtf32(next));
                    i += length;
                }

                int trailing = SkipLeadingCssTrivia(rawName, i, rawName.Length, declarationOffset);
                if (trailing != rawName.Length)
                    Fail(declarationOffset, "Expected one CSS identifier followed only by whitespace or comments.");
                string name = decoded.ToString();
                if (name.StartsWith("--", StringComparison.Ordinal) && !CssAuthoredTokens.IsCustomPropertyName(name))
                    Fail(declarationOffset, "A custom property name must contain at least one valid identifier character after '--'.");
                if (!name.StartsWith("--", StringComparison.Ordinal))
                    for (int index = 0; index < decoded.Length; index++)
                        if (decoded[index] is >= 'A' and <= 'Z') decoded[index] = (char)(decoded[index] + ('a' - 'A'));
                return decoded.ToString();
            }

            static bool WouldStartIdentifier(string text, int index)
            {
                int first = ReadCodePoint(text, index, out int firstLength);
                if (first == '-')
                {
                    int nextIndex = index + firstLength;
                    if (nextIndex >= text.Length) return false;
                    if (text[nextIndex] == '\\') return nextIndex + 1 < text.Length && !IsCssNewline(text[nextIndex + 1]);
                    int next = ReadCodePoint(text, nextIndex, out _);
                    return IsIdentifierStartCodePoint(next) || next == '-';
                }
                if (first == '\\') return index + 1 < text.Length && !IsCssNewline(text[index + 1]);
                return IsIdentifierStartCodePoint(first);
            }

            static bool IsIdentifierCodePoint(int codePoint) => IsIdentifierStartCodePoint(codePoint) || codePoint == '-' || codePoint is >= '0' and <= '9';
            static bool IsIdentifierStartCodePoint(int codePoint) => codePoint is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or '_' or >= 0x80;
            static bool IsCssNewline(char c) => c is '\n' or '\r' or '\f';

            static int ReadCodePoint(string text, int index, out int length)
            {
                char first = text[index];
                if (char.IsHighSurrogate(first) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
                {
                    length = 2;
                    return char.ConvertToUtf32(first, text[index + 1]);
                }
                length = 1;
                return char.IsSurrogate(first) || first == '\0' ? 0xFFFD : first;
            }

            static bool IsVariableCapableLonghand(string key) => key is not ("background-image" or "-gubb-compiled-range-face" or
                "-gubb-slider-track-top-edge-color" or "-gubb-slider-track-bottom-edge-color" or "-gubb-range-thumb-image" or
                "-gubb-text-editor-scrollbar-face" or "-gubb-text-editor-scrollbar-thumb-image" or "-gubb-scrollbar-thumb-width" or
                "-gubb-scrollbar-thumb-radius" or "-gubb-scrollbar-thumb-color" or "-gubb-scrollbar-track-color" or
                "-gubb-caption-close-artwork" or "-gubb-caption-frame-artwork" or "-gubb-tree-view-branch-line-color" or
                "-gubb-tree-view-branch-line-width" or "-gubb-tree-view-branch-halo-color" or "-gubb-caption-layout") && IsSupportedStyleKey(key);

            static bool IsVariableCapableShorthand(string key) => key is "background" or "padding" or "margin" or "border-width" or
                "border-style" or "border-color" or "border" or "border-top" or "border-right" or "border-bottom" or
                "border-left" or "flex" or "flex-flow" or "gap" or "grid-column" or "overflow";

            static bool IsBorderShorthand(string key) => key is "border" or "border-top" or "border-right" or "border-bottom" or "border-left";
            static bool IsFlexShorthand(string key) => key == "flex";
            static bool IsFlexFlowShorthand(string key) => key == "flex-flow";
            static bool IsGridColumnShorthand(string key) => key == "grid-column";
            static bool IsEdgeShorthand(string key) => key is "padding" or "margin" or "border-width" or "border-style" or "border-color";

            static bool IsSupportedStyleKey(string key) => key is
                "-gubb-slider-track-top-edge-color" or "-gubb-slider-track-bottom-edge-color" or "-gubb-compiled-range-face" or "-gubb-range-thumb-image" or "-gubb-text-editor-scrollbar-face" or "-gubb-text-editor-scrollbar-thumb-image" or "-gubb-scrollbar-thumb-width" or "-gubb-scrollbar-thumb-radius" or "-gubb-scrollbar-thumb-color" or "-gubb-scrollbar-track-color" or
                "color" or "-gubb-slider-track-color" or "-gubb-slider-focus-outline-color" or "-gubb-choice-face-color" or "-gubb-choice-edge-color" or "-gubb-choice-far-edge-color" or "-gubb-choice-mark-color" or "-gubb-menu-check-color" or "-gubb-text-editor-frame-color" or "-gubb-text-editor-focus-frame-color" or "-gubb-text-editor-selection-background-color" or "-gubb-caption-close-artwork" or "-gubb-caption-frame-artwork" or "-gubb-tree-view-branch-line-color" or "-gubb-tree-view-branch-line-width" or "-gubb-tree-view-branch-halo-color" or "-gubb-caption-layout" or "background-color" or "background-image" or "border-radius" or "transition" or "box-shadow" or "outline" or "outline-offset" or "font-size" or "font-weight" or "font-family" or "text-align" or "white-space" or "overflow-wrap" or "appearance" or "display" or "visibility" or "grid-template-columns" or "grid-column-start" or "grid-column-end" or "justify-items" or "justify-self" or "list-style-type" or "overflow-y" or "overflow-x" or "box-sizing" or "position" or "z-index" or "order" or "table-layout" or "border-collapse" or "border-spacing" or "vertical-align" or "top" or "right" or "bottom" or "left" or "width" or "height" or
                "min-width" or "min-height" or "max-width" or "max-height" or "flex-basis" or "row-gap" or "column-gap" or
                "padding-left" or "padding-right" or "padding-top" or "padding-bottom" or
                "margin-left" or "margin-right" or "margin-top" or "margin-bottom" or
                "flex-grow" or "flex-shrink" or "align-items" or "align-self" or "flex-direction" or "flex-wrap" or "justify-content" or "align-content" or
                "border-left-width" or "border-right-width" or "border-top-width" or "border-bottom-width" or
                "border-left-style" or "border-right-style" or "border-top-style" or "border-bottom-style" or
                "border-left-color" or "border-right-color" or "border-top-color" or "border-bottom-color";
        }

        bool StripImportant(ref string value, int bang, string rawValue, int rawBang, int rawOffset)
        {
            if (bang < 0 || rawBang < 0) return false;
            int index = SkipLeadingCssTrivia(rawValue, rawBang + 1, rawValue.Length, rawOffset);
            if (index >= rawValue.Length || !StartsIdentifier(rawValue, index)) return false;
            var identifier = new System.Text.StringBuilder();
            while (index < rawValue.Length)
            {
                int codePoint;
                if (rawValue[index] == '\\')
                {
                    if (index + 1 >= rawValue.Length || rawValue[index + 1] is '\n' or '\r' or '\f') return false;
                    codePoint = ReadCssEscapedCodePoint(rawValue, index + 1, out int consumed);
                    index += consumed + 1;
                }
                else
                {
                    char current = rawValue[index];
                    if (!IsIdentifierCharacter(current)) break;
                    if (char.IsHighSurrogate(current) && index + 1 < rawValue.Length && char.IsLowSurrogate(rawValue[index + 1]))
                    {
                        codePoint = char.ConvertToUtf32(current, rawValue[index + 1]); index += 2;
                    }
                    else { codePoint = current; index++; }
                }
                identifier.Append(char.ConvertFromUtf32(codePoint));
            }
            index = SkipLeadingCssTrivia(rawValue, index, rawValue.Length, rawOffset);
            string decoded = identifier.ToString();
            if (index != rawValue.Length || decoded.Length != "important".Length ||
                decoded.Any(c => c is not (>= 'A' and <= 'Z') and not (>= 'a' and <= 'z')) ||
                !decoded.Equals("important", StringComparison.OrdinalIgnoreCase)) return false;
            value = value[..bang].TrimEnd(); return true;

            static bool StartsIdentifier(string text, int start)
            {
                char first = text[start];
                if (first == '\\') return start + 1 < text.Length && text[start + 1] is not ('\n' or '\r' or '\f');
                if (first == '-')
                {
                    int next = start + 1;
                    if (next >= text.Length) return false;
                    if (text[next] == '\\') return next + 1 < text.Length && text[next + 1] is not ('\n' or '\r' or '\f');
                    return text[next] == '-' || char.IsLetter(text[next]) || text[next] == '_';
                }
                return char.IsLetter(first) || first == '_';
            }

            static bool IsIdentifierCharacter(char c) => char.IsLetterOrDigit(c) || c is '_' or '-';
        }

        private static string NormalizeEscapedDimensionUnit(string value, bool allowRelativeUnits)
        {
            if (!TryReadCssNumberPrefix(value, 0, out int numberEnd, out _) || numberEnd >= value.Length || value[numberEnd] == '%') return value;
            if (!TryReadCssValueIdentifier(value, numberEnd, out int unitEnd, out string decoded) || unitEnd != value.Length)
                return value;
            if (!value.AsSpan(numberEnd, unitEnd - numberEnd).Contains('\\') || decoded.Any(c => c > 0x7F)) return value;

            string unit = decoded.ToLowerInvariant();
            bool absolute = unit is "px" or "cm" or "mm" or "q" or "in" or "pt" or "pc";
            if (unit != "px" && !absolute && !(allowRelativeUnits && unit is "em" or "rem")) return value;
            return value[..numberEnd] + unit;
        }

        private static bool TryReadCssNumberPrefix(string text, int start, out int end, out bool nonZeroMantissa)
        {
            int i = start;
            if (i < text.Length && text[i] is '+' or '-') i++;
            int integerStart = i;
            nonZeroMantissa = false;
            while (i < text.Length && char.IsAsciiDigit(text[i])) { nonZeroMantissa |= text[i] != '0'; i++; }
            bool hasDigits = i > integerStart;
            if (i < text.Length && text[i] == '.' && i + 1 < text.Length && char.IsAsciiDigit(text[i + 1]))
            {
                i++;
                while (i < text.Length && char.IsAsciiDigit(text[i])) { nonZeroMantissa |= text[i] != '0'; i++; }
                hasDigits = true;
            }
            if (!hasDigits) { end = 0; nonZeroMantissa = false; return false; }
            if (i < text.Length && text[i] is 'e' or 'E')
            {
                int exponentEnd = i + 1;
                if (exponentEnd < text.Length && text[exponentEnd] is '+' or '-') exponentEnd++;
                int exponentDigits = exponentEnd;
                while (exponentEnd < text.Length && char.IsAsciiDigit(text[exponentEnd])) exponentEnd++;
                if (exponentEnd > exponentDigits) i = exponentEnd;
            }
            end = i;
            return true;
        }

        private static double AbsoluteLengthScale(string unit) => unit.ToLowerInvariant() switch
        {
            "px" => 1d,
            "cm" => 96d / 2.54d,
            "mm" => 96d / 25.4d,
            "q" => 96d / 101.6d,
            "in" => 96d,
            "pt" => 96d / 72d,
            "pc" => 16d,
            _ => 0d
        };

        private static (string Numeric, double Scale) AbsoluteLength(string text)
        {
            if (text.EndsWith("cm", StringComparison.OrdinalIgnoreCase)) return (text[..^2], AbsoluteLengthScale("cm"));
            if (text.EndsWith("mm", StringComparison.OrdinalIgnoreCase)) return (text[..^2], AbsoluteLengthScale("mm"));
            if (text.EndsWith("q", StringComparison.OrdinalIgnoreCase)) return (text[..^1], AbsoluteLengthScale("q"));
            if (text.EndsWith("in", StringComparison.OrdinalIgnoreCase)) return (text[..^2], AbsoluteLengthScale("in"));
            if (text.EndsWith("pt", StringComparison.OrdinalIgnoreCase)) return (text[..^2], AbsoluteLengthScale("pt"));
            if (text.EndsWith("pc", StringComparison.OrdinalIgnoreCase)) return (text[..^2], AbsoluteLengthScale("pc"));
            return (text, 1d);
        }

        static double Number(string value, string unit, bool positive = false)
        {
            if (unit == "px" && CssSelectedValueParser.StartsWithMathFunction(value))
            {
                CssSelectedValueParser.CssMathValue expression = CssSelectedValueParser.ParseMathExpression(value);
                if (expression.Kind != CssSelectedValueParser.CssMathKind.Pixels || (positive ? expression.Value <= 0d : expression.Value < 0d))
                    throw new FormatException($"Expected a non-negative {unit} number{(positive ? " greater than zero" : "") }.");
                return expression.Value;
            }
            if (unit == "px") value = NormalizeEscapedDimensionUnit(value, allowRelativeUnits: false);
            bool hasUnit = value.EndsWith(unit, StringComparison.OrdinalIgnoreCase);
            string numeric = hasUnit ? value[..^unit.Length] : unit == "px" ? value : "";
            double scale = 1;
            bool hasAbsoluteUnit = false;
            if (unit == "px" && !hasUnit)
            {
                (numeric, scale) = AbsoluteLength(value);
                hasAbsoluteUnit = numeric.Length != value.Length;
            }
            bool unitlessZero = !hasUnit && !hasAbsoluteUnit && unit == "px" &&
                TryReadCssNumberPrefix(numeric, 0, out int numericEnd, out bool nonZeroMantissa) &&
                numericEnd == numeric.Length && !nonZeroMantissa;
            if (numeric.Length == 0 || !string.Equals(numeric, numeric.Trim(), StringComparison.Ordinal) ||
                !CssSelectedValueParser.TryParseCssNumber(numeric, out var number) ||
                (!hasUnit && !hasAbsoluteUnit && !unitlessZero) || (positive ? number <= 0 : number < 0))
                throw new FormatException($"Expected a non-negative {unit} number{(positive ? " greater than zero" : "") }.");
            double converted = scale == 1 ? number : number * scale;
            if (!double.IsFinite(converted))
                throw new FormatException($"The {unit} conversion is outside the supported numeric range.");
            return converted;

        }
        static double FlexFactor(string value)
        {
            if (!CssSelectedValueParser.TryParseCssNumber(value, out double factor) || factor < 0)
                throw new FormatException("Expected a finite non-negative CSS number.");
            return factor;
        }
        string Get(Element e, string key, string fallback) => e.Attributes.TryGetValue(key, out var item) ? item.Value : fallback;
        string? GetNullable(Element e, string key) => e.Attributes.TryGetValue(key, out var item) ? item.Value : null;
        string? GetRawNullable(Element e, string key) => e.Attributes.TryGetValue(key, out var item) ? item.RawValue : null;
        string Required(Element e, string key)
        {
            if (!e.Attributes.TryGetValue(key, out var item) || string.IsNullOrWhiteSpace(item.Value))
                throw Error(e.Offset, $"<{e.Name}> requires {key}='handler-key'.");
            return item.Value;
        }
        string ParseIconPng(Element icon, string displayName)
        {
            foreach (var (name, attribute) in icon.Attributes)
                if (name is not ("src" or "alt" or "width" or "height"))
                    Fail(attribute.Offset, $"Unsupported attribute '{name}' on a {displayName} icon image.");
            if (!icon.Attributes.TryGetValue("alt", out var alt) || alt.Value.Length != 0)
                Fail(icon.Attributes.GetValueOrDefault("alt")?.Offset ?? icon.Offset, $"A {displayName} icon image requires alt=\"\".");
            if (icon.Attributes.TryGetValue("width", out var width) != icon.Attributes.TryGetValue("height", out var height) ||
                width is not null && (width.Value != "16" || height!.Value != "16"))
                Fail(width?.Offset ?? height?.Offset ?? icon.Offset, $"A {displayName} icon image must omit both dimensions or set width and height to 16.");
            if (!icon.Attributes.TryGetValue("src", out var source))
                Fail(icon.Offset, $"A {displayName} icon image requires a bounded PNG data URI in src.");
            const string prefix = "data:image/png;base64,";
            if (!source!.Value.StartsWith(prefix, StringComparison.Ordinal))
                Fail(source.Offset, $"A {displayName} icon src must use the exact data:image/png;base64, prefix.");
            string payload = source.Value[prefix.Length..];
            if (!CanonicalPngPayload.IsValid(payload))
                Fail(source.Offset + prefix.Length, $"A {displayName} icon src must contain canonical padded base64 PNG data within the supported size.");
            try { _ = CanonicalPngPayload.DecodeImage(payload); }
            catch (Exception error) when (error is InvalidDataException or ArgumentException or OverflowException or IOException or InvalidOperationException)
            { Fail(source.Offset, $"{displayName} icon src is not a supported PNG: {error.Message}"); }
            return payload;
        }

        string ParseIconCaption(Element owner, Element icon, string displayName)
        {
            bool seenIcon = false;
            var caption = new System.Text.StringBuilder();
            int captionOffset = icon.EndOffset;
            foreach (object part in owner.Content)
            {
                if (ReferenceEquals(part, icon)) { seenIcon = true; continue; }
                if (part is TextPart text)
                {
                    if (!seenIcon && !IsHtmlWhitespaceOnly(text.Value))
                        Fail(text.Offset, $"A {displayName} icon must be the first non-whitespace child.");
                    if (seenIcon)
                    {
                        if (caption.Length == 0) captionOffset = text.Offset;
                        caption.Append(text.Value);
                    }
                }
                else if (part is OwnedHtmlFragmentParser.CommentBoundary comment)
                    Fail(comment.Offset, $"{displayName} icon markup cannot contain comments.");
                else if (part is Element child)
                    Fail(child.Offset, $"A {displayName} accepts one leading img icon followed by plain caption text only.");
            }
            string normalized = Normalize(caption.ToString());
            if (!IsValidTextBoxText(normalized) || string.IsNullOrWhiteSpace(normalized))
                Fail(captionOffset, $"A {displayName} icon requires a non-blank plain-text caption.");
            return normalized;
        }

        static string Normalize(string text)
        {
            var result = new System.Text.StringBuilder(text.Length);
            bool pendingSpace = false;
            foreach (char ch in text)
            {
                if (ch is ' ' or '\t' or '\r' or '\n' or '\f') { pendingSpace = result.Length > 0; continue; }
                if (pendingSpace) result.Append(' ');
                result.Append(ch); pendingSpace = false;
            }
            return result.ToString();
        }
        void ValidateWhitespaceGraphemeBoundary(string text, int offset)
        {
            int position = 0;
            while (position < text.Length)
            {
                int length = StringInfo.GetNextTextElementLength(text, position);
                bool hasSeparator = false;
                bool hasOther = false;
                for (int i = position; i < position + length; i++)
                {
                    if (IsHtmlSpace(text[i])) hasSeparator = true;
                    else hasOther = true;
                }
                if (hasSeparator && hasOther)
                    Fail(offset, "Label text cannot mix an ASCII separator with other characters in one grapheme.");
                position += length;
            }
        }
        static bool IsHtmlSpace(char ch) => ch is ' ' or '\t' or '\r' or '\n' or '\f';
        static bool IsHtmlWhitespaceOnly(string text) => text.All(ch => ch is ' ' or '\t' or '\r' or '\n' or '\f');
        void Fail(int offset, string message) => throw Error(offset, message);
        int MapActiveOffset(int offset)
        {
            if (activeInlineAttributeOffset is not int attributeOffset) return offset;
            int rawOffset = activeInlineSourceOffsets is null
                ? Math.Clamp(offset, 0, activeInlineRawLength)
                : activeInlineSourceOffsets[Math.Clamp(offset, 0, activeInlineSourceOffsets.Length - 1)];
            return attributeOffset + rawOffset;
        }
        HtmlCompilationException Error(int offset, string message)
        {
            int mapped = Math.Clamp(MapActiveOffset(offset), 0, activeSource.Length);
            if (activeIncludeSite is not null) message += $" ({activeIncludeSite}).";
            (int line, int column) = SourcePosition(activeSource, mapped);
            return new(activeFile, line, column, message);
        }
        void AddSourceLocation(CompiledSourceRecordKind kind, int ownerIndex, int itemIndex, int offset)
        {
            (int line, int column) = SourcePosition(activeSource, offset);
            locations!.Add(new(kind, ownerIndex, itemIndex, activeFile, line, column));
        }
    }
}
