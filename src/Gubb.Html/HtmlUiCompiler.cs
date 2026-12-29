using System.Globalization;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;
using Gubb.Controls;
using Gubb.Compilation;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;

namespace Gubb.Html;

/// <summary>Reports an HTML, CSS or Gubb XAML source error with its source location.</summary>
/// <param name="file">The source label or path supplied to the compiler.</param>
/// <param name="line">The one-based line containing the error.</param>
/// <param name="column">The one-based column containing the error.</param>
/// <param name="message">The diagnostic text.</param>
public sealed class HtmlCompilationException(string file, int line, int column, string message)
    : FormatException($"{file}({line},{column}): {message}")
{
    /// <summary>Gets the source label or path associated with the diagnostic.</summary>
    public string File { get; } = file;

    /// <summary>Gets the one-based source line containing the diagnostic.</summary>
    public int Line { get; } = line;

    /// <summary>Gets the one-based source column containing the diagnostic.</summary>
    public int Column { get; } = column;
}

/// <summary>Describes a CSS declaration that the recovery compiler skipped.</summary>
/// <param name="File">The source label or path containing the declaration.</param>
/// <param name="Line">The one-based line containing the declaration.</param>
/// <param name="Column">The one-based column containing the declaration.</param>
/// <param name="Message">The reason the declaration was rejected.</param>
public sealed record HtmlCompilationWarning(string File, int Line, int Column, string Message);

internal sealed record HtmlPartialNodeMetadata(int NodeIndex, string SourcePath, int SourceOffset,
    string CallerPath, int IncludeOffset, string IncludeSite, int PlacementRootIndex);

/// <summary>Contains a compiled UI description and warnings from CSS declaration recovery.</summary>
/// <remarks>The warning collection is copied when the result is created; the description is the compiler's retained output.</remarks>
public sealed class HtmlCompilationResult
{
    internal HtmlCompilationResult(CompiledUiDescription description, IReadOnlyList<HtmlCompilationWarning> warnings)
    {
        Description = description;
        Warnings = Array.AsReadOnly(warnings.ToArray());
    }

    /// <summary>Gets the compiled UI description produced after recoverable CSS declarations were skipped.</summary>
    public CompiledUiDescription Description { get; }

    /// <summary>Gets the warnings for skipped declarations, in source order.</summary>
    public IReadOnlyList<HtmlCompilationWarning> Warnings { get; }
}

/// <summary>Compiles the supported Gubb HTML and CSS subset into a retained UI description.</summary>
/// <remarks>
/// This is a source compiler, not a browser: unsupported markup, attributes, selectors and CSS values produce
/// source-located errors. Input is limited to 256,000 UTF-16 code units, 512 elements and 32 nested elements.
/// </remarks>
public static class HtmlUiCompiler
{
    internal static bool IsNamedElementName(string name) => HtmlElementName.IsNamedElementName(name);

    internal const int MaximumSourceCharacters = 256_000;
    internal const int MaximumNodes = 512;
    internal const int MaximumNestingDepth = 32;

    internal sealed record CssCatalogueEntry(string Identity, string Text);

    internal static int GetRangeInputDefaultValue(int minimum, int maximum)
    {
        long span = (long)maximum - minimum;
        return (int)((long)minimum + span / 2 + span % 2);
    }

    /// <summary>Compiles HTML and its supported inline or embedded CSS without skipping invalid declarations.</summary>
    /// <param name="source">The complete source text to compile.</param>
    /// <param name="file">The source label used in diagnostics and source locations; defaults to <c>&lt;input&gt;</c>.</param>
    /// <param name="includeSourceMap">Whether to retain source locations in the result.</param>
    /// <returns>The compiled UI description. Its source map is absent when <paramref name="includeSourceMap"/> is false.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is null.</exception>
    /// <exception cref="HtmlCompilationException">The source exceeds the compiler limit or contains unsupported or invalid markup or CSS.</exception>
    public static CompiledUiDescription Compile(string source, string file = "<input>", bool includeSourceMap = true)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Length > MaximumSourceCharacters) throw new HtmlCompilationException(file, 1, 1, "Source exceeds 256,000 characters.");
        return new Parser(source, file, includeSourceMap).Parse();
    }

    /// <summary>Compiles HTML and CSS while skipping declarations that the CSS compiler rejects.</summary>
    /// <param name="source">The complete source text to compile.</param>
    /// <param name="file">The source label used in diagnostics and source locations; defaults to <c>&lt;input&gt;</c>.</param>
    /// <param name="includeSourceMap">Whether to retain source locations in the compiled description.</param>
    /// <returns>The compiled description and a snapshot of warnings for skipped CSS declarations.</returns>
    /// <remarks>Recovery applies to CSS declarations only. Invalid HTML, selector or stylesheet structure, and other compilation errors still throw.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is null.</exception>
    /// <exception cref="HtmlCompilationException">The source exceeds the compiler limit or contains a non-recoverable error.</exception>
    public static HtmlCompilationResult CompileWithCssDeclarationRecovery(string source, string file = "<input>", bool includeSourceMap = true)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Length > MaximumSourceCharacters) throw new HtmlCompilationException(file, 1, 1, "Source exceeds 256,000 characters.");
        var warnings = new List<HtmlCompilationWarning>();
        var description = new Parser(source, file, includeSourceMap, warningCollector: warnings).Parse();
        return new HtmlCompilationResult(description, warnings);
    }

    internal static CompiledUiDescription CompileWithCssCatalogue(string source, string documentIdentity,
        IEnumerable<CssCatalogueEntry> entries, bool includeSourceMap, Action<HtmlBindingPlan>? bindings = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(entries);
        if (documentIdentity is null || !CssCompiler.ValidIdentity(documentIdentity)) throw new ArgumentException("Invalid logical document identity.", nameof(documentIdentity));
        if (source.Length > MaximumSourceCharacters) throw new HtmlCompilationException(documentIdentity, 1, 1, "Source exceeds 256,000 characters.");
        var snapshot = SnapshotCatalogue(source, documentIdentity, entries);
        return new Parser(source, documentIdentity, includeSourceMap, documentIdentity, snapshot, bindings: bindings).Parse();
    }

    internal sealed record WrapperSource(int Body, IReadOnlyList<string> Classes, IReadOnlyList<int> CallerInlineIndexes);

    internal sealed record DraftProject(GubbComponentDeclarations? Components, IReadOnlyList<string> Outputs, WrapperCatalogue? Wrappers,
        Func<string, string, (string ResourceName, CompiledUiDescription Description)> ResolveAsset,
        Func<string, string, HtmlBindingPlan.Card> ResolveCard)
    {
        internal Dictionary<int, string> PlacementTags { get; } = [];
        internal Dictionary<int, WrapperSource> WrapperBodies { get; } = [];
        internal HashSet<int> WrapperInteriors { get; } = [];
    }

    internal static (CompiledUiDescription Description, IReadOnlyList<RelativeCssInput> Inputs,
        IReadOnlyList<RelativeHtmlPartialInput> HtmlPartials, IReadOnlyList<HtmlPartialNodeMetadata> PartialNodes) CompileWithRelativeCss(
        string source, string htmlPath, bool includeSourceMap, Action? relativeCssReferenceObserved = null,
        IReadOnlyDictionary<string, RelativeCssDraft>? resolvedCssDrafts = null, bool requireResolvedCssDrafts = false,
        Action<IReadOnlyList<RelativeCssInput>>? relativeCssInputsReadOnFailure = null, string? projectRoot = null,
        Action<HtmlBindingPlan>? bindings = null, Action<IReadOnlyList<RelativeImageInput>>? imageInputsRead = null,
        DraftProject? project = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(htmlPath);
        var cssSource = new RelativeCssSource(htmlPath, source, resolvedCssDrafts, requireResolvedCssDrafts, projectRoot);
        return CompileRelativeCss(source, cssSource, includeSourceMap, relativeCssReferenceObserved,
            relativeCssInputsReadOnFailure, allowHtmlPartials: projectRoot is not null, capturePartialNodeMetadata: projectRoot is not null,
            bindings: bindings, imageInputsRead: imageInputsRead, project: project);
    }

    internal static (CompiledUiDescription Description, IReadOnlyList<RelativeCssInput> Inputs, IReadOnlyList<RelativeHtmlPartialInput> HtmlPartials) CompileRelativeHtmlFile(
        string htmlPath, string label, bool includeSourceMap, string? projectRoot, Action<HtmlBindingPlan>? bindings = null,
        Action<IReadOnlyList<RelativeImageInput>>? imageInputsRead = null,
        GubbComponentDeclarations? componentDeclarations = null,
        IReadOnlyList<string>? projectOutputs = null,
        Func<string, string, (string ResourceName, CompiledUiDescription Description)>? resolveAsset = null,
        WrapperCatalogue? wrappers = null, bool wrapperDefinition = false,
        Func<string, string, HtmlBindingPlan.Card>? resolveCard = null,
        Func<string, string, string>? resolveForm = null)
    {
        if (!File.Exists(htmlPath)) throw new FileNotFoundException("Input file was not found.", htmlPath);
        var reader = new CssCatalogueFileReader(totalLimitMessage: RelativeCssSource.InputByteLimitMessage);
        string source = reader.Read(htmlPath, label);
        var cssSource = new RelativeCssSource(htmlPath, source, null, false, projectRoot, reader, captureProvenance: false)
        {
            WrapperDefinition = wrapperDefinition
        };
        var description = new Parser(source, cssSource.HtmlPath, includeSourceMap, relativeCssSource: cssSource, bindings: bindings,
            allowHtmlPartials: true, componentDeclarations: componentDeclarations, projectOutputs: projectOutputs,
            resolveAsset: resolveAsset, resolveCard: resolveCard, resolveForm: resolveForm)
            .Parse(wrappers, wrapperDefinition);
        imageInputsRead?.Invoke(cssSource.Images);
        return (description, cssSource.Inputs, cssSource.HtmlPartials);
    }

    private static (CompiledUiDescription Description, IReadOnlyList<RelativeCssInput> Inputs,
        IReadOnlyList<RelativeHtmlPartialInput> HtmlPartials, IReadOnlyList<HtmlPartialNodeMetadata> PartialNodes) CompileRelativeCss(
        string source, RelativeCssSource cssSource, bool includeSourceMap, Action? relativeCssReferenceObserved = null,
        Action<IReadOnlyList<RelativeCssInput>>? relativeCssInputsReadOnFailure = null, bool allowHtmlPartials = false,
        bool capturePartialNodeMetadata = false, Action<HtmlBindingPlan>? bindings = null,
        Action<IReadOnlyList<RelativeImageInput>>? imageInputsRead = null, DraftProject? project = null)
    {
        try
        {
            var parser = new Parser(source, cssSource.HtmlPath, includeSourceMap, relativeCssSource: cssSource,
                relativeCssReferenceObserved: relativeCssReferenceObserved, allowHtmlPartials: allowHtmlPartials,
                capturePartialNodeMetadata: capturePartialNodeMetadata, bindings: bindings,
                componentDeclarations: project?.Components, projectOutputs: project?.Outputs,
                resolveAsset: project?.ResolveAsset, resolveCard: project?.ResolveCard);
            CompiledUiDescription description = parser.Parse(project?.Wrappers, draft: project);
            imageInputsRead?.Invoke(cssSource.Images);
            return (description, cssSource.Inputs, cssSource.HtmlPartials, parser.HtmlPartialNodes);
        }
        catch
        {
            relativeCssInputsReadOnFailure?.Invoke(cssSource.Inputs);
            throw;
        }
    }

    internal static CompiledUiDescription CompileWithBindings(string source, string file, bool includeSourceMap,
        Action<HtmlBindingPlan>? bindings,
        Func<string, string, (string ResourceName, CompiledUiDescription Description)>? resolveAsset = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Length > MaximumSourceCharacters) throw new HtmlCompilationException(file, 1, 1, "Source exceeds 256,000 characters.");
        return new Parser(source, file, includeSourceMap, bindings: bindings, resolveAsset: resolveAsset).Parse();
    }

    internal static HtmlCompilationResult CompileWithCssCatalogueAndDeclarationRecovery(string source, string documentIdentity,
        IEnumerable<CssCatalogueEntry> entries, bool includeSourceMap)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(entries);
        if (documentIdentity is null || !CssCompiler.ValidIdentity(documentIdentity)) throw new ArgumentException("Invalid logical document identity.", nameof(documentIdentity));
        if (source.Length > MaximumSourceCharacters) throw new HtmlCompilationException(documentIdentity, 1, 1, "Source exceeds 256,000 characters.");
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
            if (entry is null || entry.Identity is null || entry.Text is null || !CssCompiler.ValidIdentity(entry.Identity) || entry.Identity == documentIdentity)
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
    internal sealed record BindingAttribute(string Name, Attribute Source, string? Direction, string? ClassToken = null);
    internal sealed record TextPart(string Value, int Offset, int Length);
    internal sealed record SourceOrigin(string Text, string File, string? Identity);
    internal sealed record HtmlPartialPlacement(string CallerPath, int IncludeOffset, string IncludeSite);

    internal sealed class Element(string name, int offset)
    {
        public string Name = name;
        public string? PlacementTag;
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
        public WrapperPlacement? Wrapper;
        public Element? Legend;
        public SourceOrigin? Origin;
        public string? IncludeSite;
        public HtmlPartialPlacement? PartialPlacement;
        public bool IsHtmlPartialPlacementRoot;
        public StockControlTag? StockTag;
        public Dictionary<string, BindingAttribute>? Bindings;
        public HtmlBindingPlan.Card? RepeatedCard;
        public List<HtmlBindingPlan.CardChoice>? CardChoices;

        public BindingAttribute? Binding(string slot) => Bindings?.GetValueOrDefault(slot);
    }

    internal enum EndBoundaryKind { ExplicitEndTag, OmittedEndTag, VoidElement }

    internal static string MarkupName(string stem) => HtmlElementName.MarkupName(stem);

    internal static bool MatchesName(GubbComponentDeclaration component, string name) =>
        component.MarkupNames.Any(markup => markup.Compiler == "html" && markup.Name == name);

    internal sealed record WrapperPlacement(FormWrapper Definition, IReadOnlyDictionary<string, string> Parameters);

    private sealed class Parser
    {
        private sealed record DropDownOptionSource(string RawText, string? Value, bool Selected);

        readonly string source, file;
        readonly string? documentIdentity;
        readonly RelativeCssSource? relativeCssSource;
        readonly bool allowHtmlPartials;
        readonly Action<HtmlBindingPlan>? bindings;
        readonly Action? relativeCssReferenceObserved;
        const int MaxNodes = MaximumNodes, MaxDepth = MaximumNestingDepth;
        readonly List<CompiledNodeDefinition> nodes = [];
        readonly List<(int Offset, string Source, string File, string? IncludeSite)> nodeSourceOffsets = [];
        readonly List<(int NodeIndex, int Offset, string Path, HtmlPartialPlacement Placement, bool IsRoot)>? partialNodeSources;
        readonly List<CompiledSourceLocation>? locations;
        readonly Dictionary<string, int[]> sourceLineStarts = new(ReferenceEqualityComparer.Instance);
        readonly CssCompiler css;
        readonly HashSet<Element> authoredMenuElements = new(ReferenceEqualityComparer.Instance);
        readonly Dictionary<Element, string> templateTextFields = new(ReferenceEqualityComparer.Instance);
        readonly Dictionary<Element, (string ResourceName, CompiledUiDescription Description)> templateAssets = new(ReferenceEqualityComparer.Instance);
        readonly Dictionary<Element, (DataGridCompiledModel Model, Attribute?[] ColumnBindings)> boundDataGridModels = new(ReferenceEqualityComparer.Instance);
        bool isTemplate;
        readonly HashSet<Element> authoredMenuBars = new(ReferenceEqualityComparer.Instance);
        readonly HashSet<Element> authoredMenuTopItems = new(ReferenceEqualityComparer.Instance);
        readonly Dictionary<Element, AuthoredMenuModel> authoredMenuHeaders = new(ReferenceEqualityComparer.Instance);
        readonly List<(Element Element, Attribute Attribute, string Target)> fragmentLinks = [];

        private sealed record TreeViewNode(string key, string text, bool expanded, TreeViewNode[] children);
        private sealed record TreeViewModel(TreeViewNode[] nodes, string? selected);
        private sealed record ListBoxModel(string[] items, int? selectedIndex);
        string activeSource;
        string activeFile;
        string? activeIdentity;
        int autofocusCount;
        int defaultButtonCount;
        int cancelButtonCount;
        int fileBrowserCount;
        (string File, string Source, int Offset, string? IncludeSite)? duplicateFileBrowserLocation;
        string? activeIncludeSite;
        Dictionary<string, Element>? htmlPartialTemplates;
        internal IReadOnlyList<HtmlPartialNodeMetadata> HtmlPartialNodes { get; private set; } = Array.Empty<HtmlPartialNodeMetadata>();
        internal GubbComponentDeclarations? ComponentDeclarations { get; }
        readonly IReadOnlyList<string>? projectOutputs;
        readonly Func<string, string, (string ResourceName, CompiledUiDescription Description)>? resolveAsset;
        readonly Func<string, string, HtmlBindingPlan.Card>? resolveCard;
        readonly Func<string, string, string>? resolveForm;

        public Parser(string source, string file, bool includeMap, string? documentIdentity = null,
            Dictionary<string, string>? catalogue = null, List<HtmlCompilationWarning>? warningCollector = null,
            RelativeCssSource? relativeCssSource = null, Action? relativeCssReferenceObserved = null,
            bool allowHtmlPartials = false, bool capturePartialNodeMetadata = false,
            Action<HtmlBindingPlan>? bindings = null, GubbComponentDeclarations? componentDeclarations = null,
            IReadOnlyList<string>? projectOutputs = null,
            Func<string, string, (string ResourceName, CompiledUiDescription Description)>? resolveAsset = null,
            Func<string, string, HtmlBindingPlan.Card>? resolveCard = null,
            Func<string, string, string>? resolveForm = null)
        {
            this.source = source; this.file = file; this.documentIdentity = documentIdentity; locations = includeMap ? [] : null;
            this.relativeCssSource = relativeCssSource;
            ComponentDeclarations = componentDeclarations;
            this.projectOutputs = projectOutputs;
            this.resolveAsset = resolveAsset;
            this.resolveCard = resolveCard;
            this.resolveForm = resolveForm;
            int[] sourceStarts = SourceLineMap.BuildLineStarts(source);
            sourceLineStarts.Add(source, sourceStarts);
            css = new CssCompiler(source, documentIdentity ?? file, documentIdentity, catalogue,
                warningCollector, relativeCssSource, locations, sourceStarts);
            this.allowHtmlPartials = allowHtmlPartials;
            this.bindings = bindings;
            if (capturePartialNodeMetadata) partialNodeSources = [];
            this.relativeCssReferenceObserved = relativeCssReferenceObserved;
            activeSource = source; activeFile = documentIdentity ?? file; activeIdentity = documentIdentity;
        }

        List<FormWrapper>? usedWrappers;
        DraftProject? draftProject;

        public CompiledUiDescription Parse(WrapperCatalogue? wrappers = null, bool wrapperDefinition = false, DraftProject? draft = null)
        {
            draftProject = draft;
            var document = new OwnedHtmlFragmentParser(
                source,
                (offset, message) => throw Error(offset, $"HTML parse error: {message}"),
                (offset, message) => Fail(offset, message), wrapperDefinition: wrapperDefinition).Parse();
            if (wrapperDefinition && document.Root is { } visual)
                document = document with { Root = PrepareWrapper(visual) };
            if (document.Root is not null && FindFirstHtmlPartial(document.Root) is Element firstHtmlPartial)
            {
                if (!allowHtmlPartials)
                    Fail(GetAttribute(firstHtmlPartial, "gubb-include").Offset,
                        "HTML partials require relative project-root compilation.");
                ExpandHtmlPartials(document.Root);
            }
            if (document.Root is not null) ResolveNamedElements(document.Root, wrappers);
            int observedReferences = relativeCssSource is not null &&
                document.Styles.Any(style => style is CssCompiler.LinkedStyleSource) ? 1 : 0;
            if (observedReferences != 0) relativeCssReferenceObserved?.Invoke();
            int topLevelReferenceCount = observedReferences;
            try { css.ParseStyleSources(document.Styles, css.WrapperDefaults(usedWrappers)); }
            finally
            {
                int totalReferences = topLevelReferenceCount + css.RelativeCssReferenceCount;
                while (observedReferences < totalReferences)
                {
                    observedReferences++;
                    relativeCssReferenceObserved?.Invoke();
                }
            }
            if (document.Root is null) throw Error(0, "The root element must be div.");
            ReadBindings(document.Root);
            isTemplate = PrepareTemplate(document.Root);
            HtmlBindingPlan? bindingPlan = isTemplate ? null : CreateBindingPlan(document.Root);
            ValidateTableStructure(document.Root);
            PrepareAuthoredMenu(document.Root);
            ValidateFormResetAndAssociations(document.Root);
            var rootIds = new HashSet<string>(StringComparer.Ordinal);
            var rootIndex = MakeNode(document.Root, 0, rootIds);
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
            foreach ((Element element, Attribute attribute, string target) in fragmentLinks)
                if (!rootIds.Contains(target))
                    FailAtAttribute(element, attribute, $"Anchor target '#{target}' does not identify an element in this form.");
            if (duplicateFileBrowserLocation is { } duplicateFileBrowser)
            {
                string message = "An authored form can contain at most one FileBrowser.";
                if (duplicateFileBrowser.IncludeSite is { } includeSite) message += $" ({includeSite})";
                throw SourceError(duplicateFileBrowser.File, duplicateFileBrowser.Source, duplicateFileBrowser.Offset, message);
            }
            css.ValidateRetainedDeclarations(nodes.SelectMany(node => node.InlineStyle));
            var compiled = new CompiledUiDescription(nodes, css.Rules, 0, locations is null ? null : new CompiledSourceMap(locations));
            if (bindingPlan is not null) bindings?.Invoke(bindingPlan);
            return compiled;
        }

        Element PrepareWrapper(Element visual)
        {
            foreach (Element element in DescendantsAndSelf(visual))
            {
                if (element != visual && element.Name == "details")
                    Fail(element.Offset, "A wrapper can use details only as its visual root.");
                if (HtmlUiCompiler.IsNamedElementName(element.Name))
                    Fail(element.Offset, "A wrapper definition cannot contain another named component or wrapper.");
                if (element.StockTag is not null || ControlKind(element) is not ("expander" or "element" or "label"))
                    Fail(element.Offset, "Wrapper definitions accept only anonymous presentation elements.");

                foreach (var (name, attribute) in element.Attributes)
                {
                    if (name is "class" or "style" or "gubb-content" or "gubb-param")
                        continue;
                    if (name == "open" && element.Name == "details")
                        continue;
                    Fail(attribute.TokenOffset, $"A wrapper definition cannot declare '{name}'. Put application fields and behaviour in the calling form.");
                }

                string? id = element == visual ? FormWrapper.VisualId : null;
                if (element.Attributes.Remove("gubb-content", out Attribute? body))
                {
                    if (element == visual || element.Name != "div" || body.Value.Length != 0 ||
                        element.Attributes.ContainsKey("gubb-param"))
                        Fail(body.TokenOffset, "Use gubb-content on one nested, empty div.");
                    if (ElementChildren(element, "The wrapper body").Any())
                        Fail(body.TokenOffset, "The gubb-content body must be empty.");

                    element.Content.Clear();
                    id = FormWrapper.BodyId;
                }

                if (element.Attributes.Remove("gubb-param", out Attribute? parameter))
                {
                    if (element.Name == "details" || element.Content.Any(part => part is Element))
                        Fail(parameter.TokenOffset, "gubb-param requires plain literal text or the leading summary.");
                    id = ParameterId(parameter);
                }
                if (element.Summary is { } summary && summary.Attributes.Remove("gubb-param", out Attribute? caption))
                    id = ParameterId(caption);
                if (id is not null)
                    element.Attributes.Add("id", SyntheticAttribute(id, element.Offset));
            }
            return new Element("div", visual.Offset) { Content = [visual] };

            string ParameterId(Attribute attribute)
            {
                if (!CompiledComponentParameters.IsValidName(attribute.Value))
                    Fail(attribute.Offset, "gubb-param requires a lowercase parameter name.");
                return FormWrapper.ParameterId(attribute.Value);
            }
        }

        void ResolveWrapper(Element element, FormWrapper wrapper)
        {
            var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (name, attribute) in element.Attributes)
            {
                if (name is "id" or "class" or "style" || IsClassFlag(name))
                    continue;

                string parameter = name.StartsWith("gubb-param-", StringComparison.Ordinal) ? name["gubb-param-".Length..] : name;
                if (!wrapper.Accepts(parameter))
                    FailAtAttribute(element, attribute, $"Wrapper <{element.Name}> has no parameter '{parameter}'.");
                if (!parameters.TryAdd(parameter, attribute.Value))
                    FailAtAttribute(element, attribute, $"Wrapper parameter '{parameter}' is repeated.");
                element.Attributes.Remove(name);
            }

            element.Name = "div";
            element.Wrapper = new(wrapper, parameters);
            (usedWrappers ??= []).Add(wrapper);
        }

        void ResolveNamedElements(Element root, WrapperCatalogue? wrappers)
        {
            foreach (string output in projectOutputs ?? [])
            {
                string alias = MarkupName(Path.GetFileNameWithoutExtension(output));
                if (alias.StartsWith("gubb-", StringComparison.Ordinal))
                    Fail(root.Offset, $"Project output '{output}' would publish reserved HTML name '{alias}'. Rename it to use a prefix such as 'example-'.");
            }

            foreach (Element element in DescendantsAndAuxiliary(root))
            {
                string name = element.Name;
                if (element.StockTag is StockControlTag stockTag)
                {
                    if (element.EndBoundary != EndBoundaryKind.ExplicitEndTag)
                        FailAt(element, element.Offset, $"Named element <{name}> requires an explicit closing tag.");
                    if (stockTag.Kind == "listbox")
                    {
                        bool hasTemplate = element.Attributes.ContainsKey("item-template");
                        bool hasText = element.Attributes.ContainsKey("item-text");
                        if (hasTemplate != hasText)
                            FailAtAttribute(element, element.Attributes[hasTemplate ? "item-template" : "item-text"],
                                "item-template and item-text must be declared together.");
                    }
                    element.Name = stockTag.HostTag;
                    continue;
                }
                if (name is "gubb-column" or "gubb-item-template") continue;
                if (!HtmlUiCompiler.IsNamedElementName(name)) continue;

                if (element.EndBoundary != EndBoundaryKind.ExplicitEndTag)
                    FailAt(element, element.Offset, $"Named element <{name}> requires an explicit closing tag.");
                element.PlacementTag = name;
                if (wrappers?.FindHtml(name) is { } wrapper)
                {
                    ResolveWrapper(element, wrapper);
                    continue;
                }

                string[] localCandidates = (projectOutputs ?? []).Where(output =>
                    StringComparer.Ordinal.Equals(MarkupName(Path.GetFileNameWithoutExtension(output)), name))
                    .Distinct(StringComparer.Ordinal).ToArray();
                GubbComponentDeclaration[] libraryCandidates = (ComponentDeclarations?.Components ?? [])
                    .Where(component => MatchesName(component, name))
                    .ToArray();

                if (localCandidates.Length > 1 || libraryCandidates.Length > 1 ||
                    localCandidates.Length != 0 && libraryCandidates.Length != 0)
                {
                    string candidates = string.Join(", ", localCandidates.Select(value => $"file '{value}'")
                        .Concat(libraryCandidates.Select(value => $"component '{value.Key}'")));
                    FailAt(element, element.Offset, $"Named element <{name}> is ambiguous; candidates are {candidates}.");
                }

                if (HasAttribute(element, "gubb-src") || HasAttribute(element, "gubb-component"))
                    FailAt(element, element.Offset, $"Named element <{name}> cannot be combined with gubb-src or gubb-component.");

                if (localCandidates.Length == 1)
                {
                    element.Name = "div";
                    element.Attributes["gubb-src"] = SyntheticAttribute(localCandidates[0], element.Offset);
                    continue;
                }

                if (libraryCandidates.Length == 1)
                {
                    element.Name = "div";
                    element.Attributes["gubb-component"] = SyntheticAttribute(libraryCandidates[0].Key, element.Offset);
                    continue;
                }

                string[] fallbackCandidates = (projectOutputs ?? []).Select(value => $"file '{value}' ({MarkupName(Path.GetFileNameWithoutExtension(value))})")
                    .Concat((ComponentDeclarations?.Components ?? []).Select(value => $"component '{value.Key}'"))
                    .Take(5).ToArray();
                string fallbacks = string.Join(", ", fallbackCandidates);
                FailAt(element, element.Offset, fallbacks.Length == 0
                    ? $"Unknown named element <{name}>; no project output or declared component candidates are available."
                    : $"Unknown named element <{name}>; candidate file/key fallbacks include {fallbacks}.");
            }
        }

        static IEnumerable<Element> DescendantsAndSelf(Element element)
        {
            yield return element;
            foreach (object child in element.Content)
                if (child is Element nested)
                    foreach (Element descendant in DescendantsAndSelf(nested)) yield return descendant;
        }

        static Attribute SyntheticAttribute(string value, int offset) =>
            new(value, value, offset, offset, 0, offset, 0, '\0', false, false, null);

        bool PrepareTemplate(Element root)
        {
            Element[] elements = DescendantsAndAuxiliary(root).ToArray();
            bool hasMarker = TryGetAttribute(root, "gubb-template", out Attribute? rootMarker);
            foreach (Element element in elements)
            {
                if (ReferenceEquals(element, root)) continue;
                if (TryGetAttribute(element, "gubb-template", out Attribute? nestedMarker))
                    FailAtAttribute(element, nestedMarker, "gubb-template is only valid on the outer div.");
            }
            if (!hasMarker) return false;
            if (root.Name != "div")
                FailAtAttribute(root, rootMarker!, "gubb-template is supported only on the outer div.");
            if (!string.Equals(rootMarker!.Value, "true", StringComparison.Ordinal))
                FailAtAttribute(root, rootMarker, "gubb-template must be exactly \"true\".");

            var componentExportNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (Element element in elements)
            {
                if (HasAttribute(element, "gubb-instance") || element.PartialPlacement is not null || element.IsHtmlPartialPlacementRoot)
                    Fail(element.Offset, "A compiled template cannot cross a nested UiInstance or HTML partial scope.");
                if (element.Attributes.TryGetValue("gubb-model", out Attribute? templateModel))
                    FailAtAttribute(element, templateModel, "Compiled templates support only one-way bind-text fields.");
                if (element.Bindings is { } bindings)
                {
                    foreach (var (slot, binding) in bindings)
                    {
                        if (slot != "text")
                            FailAtAttribute(element, binding.Source, "Compiled templates support only one-way bind-text fields.");
                    }
                }

                foreach (string exportAttribute in new[]
                    { "gubb-property-value", "gubb-property-placeholder", "gubb-action-click" })
                {
                    if (!element.Attributes.TryGetValue(exportAttribute, out Attribute? export)) continue;
                    bool isTextBoxExport = exportAttribute is "gubb-property-value" or "gubb-property-placeholder";
                    bool validTarget = isTextBoxExport
                        ? element.Name == "input" && (InputType(element).Equals("text", StringComparison.OrdinalIgnoreCase) ||
                            InputType(element).Equals("password", StringComparison.OrdinalIgnoreCase))
                        : element.Name == "button" && element.StockTag is null;
                    if (!validTarget)
                        FailAtAttribute(element, export, $"{exportAttribute} is supported only on a {(isTextBoxExport ? "text input" : "Button")}.");
                    if (!HtmlBindingPlan.IsIdentifier(export.Value))
                        FailAtAttribute(element, export, $"{exportAttribute} must name one exported member.");
                    if (HtmlBindingPlan.TemplateExportNameConflict(export.Value, html: true) is string exportConflict)
                        FailAtAttribute(element, export, exportConflict);
                    if (!componentExportNames.Add(export.Value))
                        FailAtAttribute(element, export, $"Compiled component export '{export.Value}' is declared more than once.");
                    if (!element.Attributes.TryGetValue("id", out Attribute? exportId) || string.IsNullOrWhiteSpace(exportId.Value))
                        FailAtAttribute(element, export, "An exported component member requires a non-blank private id.");
                    if (exportAttribute == "gubb-action-click" && element.Attributes.ContainsKey("on-click"))
                        FailAtAttribute(element, export, "An exported Click action cannot also declare an HTML Click handler.");
                }
                if (element.Binding("text") is not { } field) continue;

                Attribute fieldAttribute = field.Source;
                if (element == root)
                    FailAtAttribute(element, fieldAttribute, "Template fields must be declared on descendant Labels.");
                if (element.Name != "label")
                    FailAtAttribute(element, fieldAttribute, "A compiled template text field requires a plain Label target.");
                if (!element.Attributes.TryGetValue("id", out Attribute? idAttribute) || string.IsNullOrWhiteSpace(idAttribute.Value))
                    FailAtAttribute(element, fieldAttribute, "A compiled template Label requires a non-blank id.");
                if (!HtmlBindingPlan.IsIdentifier(fieldAttribute.Value))
                    FailAtAttribute(element, fieldAttribute, "A template field name must be one identifier.");
                if (field.Direction == "two-way")
                    FailAtAttribute(element, fieldAttribute, "Template text fields support only .one-way.");
                if (element.Content.Count != 0)
                    FailAtAttribute(element, fieldAttribute, "A template field Label must be empty and cannot contain literal or child content.");
                if (!templateTextFields.TryAdd(element, fieldAttribute.Value))
                    FailAtAttribute(element, fieldAttribute, "A Label can declare only one template field.");
            }
            return true;
        }

        HtmlBindingPlan? CreateBindingPlan(Element root)
        {
            (Element Element, Attribute Attribute)? firstBinding = null;
            void Inspect(Element element, bool inBoundary)
            {
                if (element.IsHtmlPartialPlacementRoot)
                {
                    if (inBoundary && TryGetAttribute(element, "gubb-bind-model", out Attribute? scopedSelector))
                        FailAtAttribute(element, scopedSelector, "An opted-in HTML partial must be a direct child scope of the named form.");
                    return;
                }
                if (TryGetAttribute(element, "gubb-bind-model", out Attribute? selectorOutsideInclude))
                    FailAtAttribute(element, selectorOutsideInclude, "gubb-bind-model is only valid on an HTML partial include.");
                bool boundary = inBoundary || HasAttribute(element, "gubb-instance") || element.IsHtmlPartialPlacementRoot || element.PartialPlacement is not null;
                if (element.Bindings is { } bindings)
                {
                    Attribute first = bindings.Values.First().Source;
                    firstBinding ??= (element, first);
                    if (element == root)
                        FailAtAttribute(element, first, "Binding declarations are only valid on descendants of the named form root.");
                    if (boundary)
                        FailAtAttribute(element, first, "HTML bindings cannot cross a UiInstance or HTML partial boundary.");
                }
                if (element != root && TryGetAttribute(element, "gubb-model", out Attribute? nestedModel))
                    FailAt(element, nestedModel.Offset, "gubb-model is only valid on the named form root.");
                foreach (Element child in element.Content.OfType<Element>()) Inspect(child, boundary);
                if (element.Summary is not null) Inspect(element.Summary, boundary);
                if (element.Legend is not null) Inspect(element.Legend, boundary);
            }
            Inspect(root, false);
            foreach (Element componentHost in DescendantsAndAuxiliary(root))
            {
                if (!TryGetAttribute(componentHost, "gubb-src", out Attribute? componentSource)) continue;
                if (!templateAssets.TryGetValue(componentHost, out var componentAsset))
                    componentAsset = templateAssets[componentHost] = ResolveTemplateAsset(componentHost, componentSource);
                if (!HtmlBindingPlan.TryValidateTemplateExportNames(componentAsset.Description, out string? exportError, html: true))
                    FailAtAttribute(componentHost, componentSource, $"Compiled component '{componentSource.Value}': {exportError}");
                var providedSlots = componentHost.Bindings?.Keys.ToHashSet(StringComparer.Ordinal) ?? [];
                string[] missingActions = HtmlBindingPlan.MissingTemplateActionSlots(componentAsset.Description, providedSlots)
                    .Select(slot => "bind-" + slot).ToArray();
                if (missingActions.Length != 0)
                    FailAtAttribute(componentHost, componentSource, $"Compiled component actions require {string.Join(", ", missingActions)}.");
            }
            if (firstBinding is null)
                foreach (Element placement in DescendantsAndAuxiliary(root).Where(element => element.IsHtmlPartialPlacementRoot))
                    if (TryGetAttribute(placement, "gubb-bind-model", out Attribute? selector))
                    { firstBinding = (placement, selector); break; }
            if (!TryGetAttribute(root, "gubb-model", out Attribute? modelAttribute))
            {
                if (firstBinding is { } first) FailAtAttribute(first.Element, first.Attribute, "HTML binding declarations require gubb-model on the form root.");
                return null;
            }
            if (string.IsNullOrWhiteSpace(GetNullable(root, "id")))
                FailAt(root, modelAttribute.Offset, "gubb-model is only valid on a named form root.");
            string modelType = modelAttribute.Value;
            if (!HtmlBindingPlan.IsQualifiedType(modelType)) FailAt(root, modelAttribute.Offset, "gubb-model must be a qualified C# model type.");
            List<HtmlBindingPlan.Declaration> ParseTargets(IEnumerable<Element> targets)
            {
                var parsed = new List<HtmlBindingPlan.Declaration>();

                FormOptionProjection ParseOptionProjection(Element element, Attribute binding)
                {
                    Attribute? text = element.Attributes.GetValueOrDefault("gubb-option-text");
                    Attribute? value = element.Attributes.GetValueOrDefault("gubb-option-value");
                    Attribute? selector = element.Attributes.GetValueOrDefault("gubb-option-selector");
                    if (selector is not null && (text is not null || value is not null))
                        FailAt(element, selector.Offset, "gubb-option-selector cannot be combined with gubb-option-text or gubb-option-value.");
                    if (selector is not null)
                    {
                        if (!HtmlBindingPlan.IsIdentifier(selector.Value))
                            FailAt(element, selector.Offset, "gubb-option-selector must name one C# property.");
                        return new(null, null, selector.Value);
                    }
                    if (text is null)
                        FailAt(element, binding.Offset, "A bound DropDownList requires gubb-option-selector or gubb-option-text.");
                    if (!HtmlBindingPlan.IsIdentifier(text!.Value))
                        FailAt(element, text.Offset, "gubb-option-text must name one C# property.");
                    if (value is not null && !HtmlBindingPlan.IsIdentifier(value.Value))
                        FailAt(element, value.Offset, "gubb-option-value must name one C# property.");
                    return new(text.Value, value?.Value, null);
                }

                FormDataGridProjection ParseDataGridProjection(Element element, Attribute columns)
                {
                    if (!HtmlBindingPlan.IsIdentifier(columns.Value))
                        FailAt(element, columns.Offset, "bind-columns must name one C# property.");
                    Attribute? rowKey = element.Attributes.GetValueOrDefault("row-key");
                    if (rowKey is not null && !HtmlBindingPlan.IsIdentifier(rowKey.Value))
                        FailAt(element, rowKey.Offset, "row-key must name one C# property.");
                    var overrides = boundDataGridModels[element].ColumnBindings;
                    return new(columns.Value, rowKey?.Value, overrides.Select(binding => binding?.Value).ToArray())
                    {
                        ColumnsSource = Location(columns),
                        ColumnSources = overrides.Select(binding => binding is null ? null : Location(binding)).ToArray()
                    };

                    FormSourceLocation Location(Attribute attribute)
                    {
                        var (line, column) = SourcePosition(attribute.Owner?.Text ?? element.Origin?.Text ?? source, attribute.Offset);
                        return new(attribute.Owner?.File ?? SourceFile(element), line, column);
                    }
                }

                foreach (Element element in targets)
                {
                    BindingAttribute? items = element.Binding("items");
                    BindingAttribute? columns = element.Binding("columns");
                    bool isDataGrid = element.StockTag?.Kind == "datagrid";
                    if (columns is not null && !isDataGrid)
                        FailAtAttribute(element, columns.Source, "bind-columns is supported only on a DataGrid.");
                    if (columns is not null && items is null)
                        FailAtAttribute(element, columns.Source, "bind-columns requires bind-items.");
                    if (isDataGrid && items is not null && columns is null)
                        FailAtAttribute(element, items.Source, "A bound DataGrid requires bind-columns.");

                    if (element.Name == "select")
                    {
                        foreach (string name in new[] { "gubb-option-text", "gubb-option-value", "gubb-option-selector" })
                            if (items is null && element.Attributes.TryGetValue(name, out Attribute? optionAttribute))
                                FailAt(element, optionAttribute.Offset, $"{name} requires bind-items.");
                        if (items is not null && element.Content.Any(part =>
                                part is Element || part is not TextPart text || !IsHtmlWhitespaceOnly(text.Value)))
                            FailAtAttribute(element, items.Source,
                                "A DropDownList with bound items cannot contain authored option elements or text.");
                    }

                    if (element.Bindings is not { } bindings) continue;
                    if (!element.Attributes.TryGetValue("id", out Attribute? idAttribute) || string.IsNullOrWhiteSpace(idAttribute.Value))
                        FailAtAttribute(element, bindings.Values.First().Source, "A bound target requires a non-blank id.");

                    GubbComponentDeclaration? componentDeclaration = null;
                    if (bindings.Any(pair => pair.Value.ClassToken is null && pair.Key is not ("enabled" or "visible")) &&
                        TryGetAttribute(element, "gubb-component", out Attribute? componentKey))
                    {
                        if (ComponentDeclarations is null)
                            FailAtAttribute(element, bindings.Values.First().Source, "Library component property bindings require component declarations.");
                        try { componentDeclaration = ComponentDeclarations!.Resolve(componentKey.Value, "html"); }
                        catch (Exception error) when (error is KeyNotFoundException or InvalidOperationException)
                        {
                            FailAt(element, componentKey.Offset, error.Message);
                        }
                    }
                    string controlKind = BindingControlKind(element);
                    var usedComponentProperties = new HashSet<string>(StringComparer.Ordinal);
                    bool hasDropDownSelection = false;
                    bool hasGridSelection = false;
                    foreach (var (slot, binding) in bindings)
                    {
                        if (slot == "columns") continue;
                        var (name, attribute, direction, classToken) = binding;
                        if (element.Name == "select" && slot is ("selected-item" or "selected-value"))
                        {
                            if (hasDropDownSelection)
                                FailAt(element, attribute.Offset, "A DropDownList can bind either selected item or selected value, not both.");
                            hasDropDownSelection = true;
                        }
                        if (isDataGrid && slot is ("selected-item" or "selected-row-key"))
                        {
                            if (hasGridSelection)
                                FailAt(element, attribute.Offset, "A DataGrid can bind either selected item or selected row key, not both.");
                            hasGridSelection = true;
                        }
                        string mode = direction ?? HtmlBindingPlan.DefaultModeForSlot(slot);
                        if (!HtmlBindingPlan.IsBindingOperand(controlKind, slot, attribute.Value))
                            FailAt(element, attribute.Offset, "A binding value must be a single C# property identifier.");

                        if (classToken is not null)
                        {
                            var (classLine, classColumn) = SourcePosition(element, attribute.Offset);
                            parsed.Add(new(idAttribute!.Value, "class", attribute.Value, "one-way", SourceFile(element),
                                classLine, classColumn, ClassToken: classToken));
                            continue;
                        }

                        if (slot == "items" && element.Name == "div" && controlKind == "element")
                        {
                            if (mode != "one-way")
                                FailAtAttribute(element, attribute, "A panel supports only one-way bind-items.");
                            if (element.CardChoices is null)
                            {
                                if (!element.Attributes.TryGetValue("gubb-item-template", out Attribute? reference))
                                    FailAtAttribute(element, attribute, "A repeated panel needs gubb-item-template.");
                                if (element.Content.Any(part => part is not TextPart text || !IsHtmlWhitespaceOnly(text.Value)))
                                    FailAtAttribute(element, reference!, "A repeated panel must be empty. Put headings outside it.");
                                element.RepeatedCard = ResolveCard(element, reference!);
                                element.Content.Clear();
                            }
                            var (repeatLine, repeatColumn) = SourcePosition(element, attribute.Offset);
                            parsed.Add(new(idAttribute!.Value, "repeat", attribute.Value, mode, SourceFile(element),
                                repeatLine, repeatColumn, RepeatedCard: element.RepeatedCard, Choices: element.CardChoices));
                            continue;
                        }

                        bool inherited = ComponentBindingSpelling.IsHtmlHostSlot(slot);
                        if (!inherited && element.Attributes.TryGetValue("gubb-src", out Attribute? componentReference))
                        {
                            CompiledUiDescription definition = templateAssets[element].Description;
                            bool hasExports = definition.Nodes.Any(node => node.Properties.Any(property =>
                                property.Key is "component-property-value" or "component-property-placeholder" or "component-action-click"));
                            if (hasExports)
                            {
                                if (!HtmlBindingPlan.TryResolveTemplateExport(definition, slot,
                                    out HtmlBindingPlan.TemplateExport? export, out string? exportError))
                                    FailAtAttribute(element, attribute, $"Compiled component '{componentReference.Value}' could not bind '{name}'. {exportError}");
                                if (!HtmlBindingPlan.TryResolveTemplateBindingMode(export!, direction, out mode, out string? modeError))
                                    FailAtAttribute(element, attribute, $"Invalid direction on '{name}'. {modeError}");

                                var (exportLine, exportColumn) = SourcePosition(element, attribute.Offset);
                                parsed.Add(new(idAttribute!.Value, export!.TargetKind, attribute.Value, mode,
                                    SourceFile(element), exportLine, exportColumn, Export: export));
                                continue;
                            }
                        }

                        if (!inherited && componentDeclaration is not null)
                        {
                            if (!HtmlBindingPlan.TryResolveComponentBinding(componentDeclaration, slot, direction,
                                out GubbBindableProperty? bindable, out string componentMode, out string? modeError, out _))
                                FailAtAttribute(element, attribute, $"Cannot bind '{name}'. {modeError}");
                            if (!usedComponentProperties.Add(bindable!.Name))
                                FailAtAttribute(element, attribute, $"Component property '{bindable.Name}' is bound more than once through different aliases.");

                            var (componentLine, componentColumn) = SourcePosition(element, attribute.Offset);
                            parsed.Add(new(idAttribute!.Value, "component-property", attribute.Value, componentMode,
                                SourceFile(element), componentLine, componentColumn, ComponentPropertyName: bindable.Name,
                                ComponentTypeName: componentDeclaration.TypeName, ComponentDescriptorName: bindable.PropertyDescriptorName));
                            continue;
                        }

                        if (!HtmlBindingPlan.TryResolveTargetKind(slot, controlKind, mode, out string kind))
                        {
                            string defaultMode = HtmlBindingPlan.DefaultModeForSlot(slot);
                            string target = element.StockTag?.Name ?? element.Name;
                            if (HtmlBindingPlan.TryResolveTargetKind(slot, controlKind, defaultMode, out _))
                                FailAtAttribute(element, attribute, $"'{name}' on <{target}> supports only .{defaultMode}.");
                            FailAtAttribute(element, attribute, $"The binding declaration is unsupported for this element or property. Check '{name}' on <{target}>.");
                        }
                        if (kind == "button-command" && element.Attributes.ContainsKey("on-click"))
                            FailAtAttribute(element, attribute, "A Button cannot declare both a Click handler and a bound command.");
                        if (kind == "label" && element.Content.Any(part => part is not TextPart))
                            FailAt(element, attribute.Offset, "Bound Label and heading text must be authored as literal text only.");
                        if (kind == "listbox-selection" && items is null)
                            FailAt(element, attribute.Offset, "A selected-item binding requires bind-items on the same ListBox.");
                        if (kind is ("dropdown-selection-item" or "dropdown-selection-value") && items is null)
                            FailAt(element, attribute.Offset, "A DropDownList selection binding requires bind-items on the same control.");
                        if (kind is ("datagrid-selection-item" or "datagrid-selection-row-key") && items is null)
                            FailAt(element, attribute.Offset, "A DataGrid selection binding requires bind-items on the same control.");
                        var (line, column) = SourcePosition(element, attribute.Offset);
                        HtmlBindingPlan.TemplateProjection? projection = kind is "listbox-items" or "template-item"
                            ? CreateTemplateProjection(element, kind == "listbox-items" ? "item-template" : "gubb-src",
                                kind == "listbox-items" ? "item-text" : null)
                            : null;
                        FormOptionProjection? optionProjection = kind == "dropdown-items"
                            ? ParseOptionProjection(element, attribute)
                            : null;
                        FormDataGridProjection? gridProjection = kind == "datagrid-items"
                            ? ParseDataGridProjection(element, columns!.Source)
                            : null;
                        HtmlBindingPlan.IntegerBounds? integer = null;
                        if (kind == "textbox" && IsIntegerInput(element))
                        {
                            try
                            {
                                integer = HtmlBindingPlan.IntegerBounds.Parse(GetNullable(element, "min"), GetNullable(element, "max"));
                            }
                            catch (InvalidDataException error)
                            {
                                FailAtAttribute(element, attribute, error.Message);
                            }
                            kind = "integer";
                        }
                        parsed.Add(new(idAttribute!.Value, kind, attribute.Value, mode, SourceFile(element), line, column,
                            projection, Options: optionProjection, Grid: gridProjection, Integer: integer));
                    }
                }
                return parsed;
            }
            var declarations = ParseTargets(DescendantsAndAuxiliary(root).Skip(1).Where(element => element.PartialPlacement is null));
            var partials = new List<HtmlBindingPlan.Partial>();
            foreach (Element placement in DescendantsAndAuxiliary(root).Where(element => element.IsHtmlPartialPlacementRoot &&
                HasAttribute(element, "gubb-bind-model")))
            {
                Attribute selector = GetAttribute(placement, "gubb-bind-model");
                if (!HtmlBindingPlan.IsIdentifier(selector.Value)) FailAtAttribute(placement, selector, "gubb-bind-model must name one parent model property.");
                if (!TryGetAttribute(placement, "gubb-model", out Attribute? childModel))
                    FailAtAttribute(placement, selector, "An opted-in partial must declare gubb-model on its root.");
                if (!HtmlBindingPlan.IsQualifiedType(childModel!.Value)) FailAt(placement, childModel.Offset, "The partial root gubb-model must be a qualified C# model type.");
                Element[] localTargets = DescendantsAndAuxiliary(placement).Skip(1).ToArray();
                foreach (Element element in localTargets)
                {
                    if (TryGetAttribute(element, "gubb-instance", out Attribute? nestedScope))
                        FailAt(element, nestedScope.Offset, "An opted-in HTML partial cannot contain a nested UiInstance scope.");
                    if (TryGetAttribute(element, "gubb-model", out Attribute? nestedModel))
                        FailAt(element, nestedModel.Offset, "gubb-model is only valid on the opted-in partial root.");
                    if (TryGetAttribute(element, "gubb-bind-model", out Attribute? nestedSelector))
                        FailAtAttribute(element, nestedSelector, "gubb-bind-model is only valid on an HTML partial include.");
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

        static bool IsClassFlag(string name) =>
            name.StartsWith("bind-class.", StringComparison.Ordinal) && name is not ("bind-class.one-way" or "bind-class.two-way");

        string BindingControlKind(Element element) =>
            element.Attributes.ContainsKey("gubb-src") ? "template" : ControlKind(element);

        void ReadBindings(Element root)
        {
            foreach (Element element in DescendantsAndAuxiliary(root))
            {
                foreach ((string name, Attribute attribute) in element.Attributes)
                {
                    if (!name.StartsWith("bind-", StringComparison.Ordinal)) continue;
                    if (IsClassFlag(name))
                    {
                        // HTML folds attribute names. Class selectors use the spelling in the declaring file.
                        int prefix = "bind-class.".Length;
                        string text = attribute.Owner?.Text ?? element.Origin?.Text ?? source;
                        string token = text.Substring(attribute.TokenOffset + prefix, name.Length - prefix);
                        string? problem = HtmlBindingPlan.ClassBindingError(token, GetNullable(element, "class"),
                            element.Wrapper?.Definition, GetNullable(element, "id") ?? element.PlacementTag);
                        if (problem is not null)
                            FailAtAttribute(element, attribute with { Offset = attribute.TokenOffset }, problem);
                        element.Bindings ??= new(StringComparer.Ordinal);
                        element.Bindings.Add(name, new BindingAttribute(name, attribute, null, token));
                        continue;
                    }
                    if (!HtmlBindingPlan.TryParseBindingAttribute(name, out string slot, out string? direction, out string? error))
                        FailAt(element, attribute.TokenOffset, $"Invalid binding attribute '{name}'. {error}");
                    if (slot == "columns" && direction is not null)
                        FailAt(element, attribute.TokenOffset, $"'{name}' describes setup. Use bind-columns without a direction.");

                    element.Bindings ??= new(StringComparer.Ordinal);
                    if (!element.Bindings.TryAdd(slot, new BindingAttribute(name, attribute, direction)))
                        FailAt(element, attribute.TokenOffset, $"'{name}' and '{element.Bindings[slot].Name}' both bind '{slot}'. Use one declaration.");
                }

                if (element.Name == "div" && element.Binding("items") is not null && BindingControlKind(element) == "element" &&
                    element.Content.OfType<Element>().Any(child => child.Name == "gubb-item-template"))
                    ReadCardChoices(element);
                else if (element.Name == "gubb-item-template")
                    FailAt(element, element.Offset, "A gubb-item-template must be a direct child of a panel with bind-items.");
                else if (element.StockTag?.Kind == "datagrid" && element.Binding("items") is not null)
                    ReadBoundDataGridColumns(element);
                else if (element.Name == "gubb-column")
                    FailAt(element, element.Offset, "gubb-column must be a direct child of a DataGrid with bind-items and bind-columns.");
            }
        }

        void ReadCardChoices(Element panel)
        {
            if (panel.Attributes.TryGetValue("gubb-item-template", out Attribute? fixedCard))
                FailAtAttribute(panel, fixedCard, "Use either one gubb-item-template attribute or child declarations.");

            var choices = new List<HtmlBindingPlan.CardChoice>();
            var models = new HashSet<string>(StringComparer.Ordinal);
            foreach (var child in ElementChildren(panel, "A repeated panel"))
            {
                if (child.Name != "gubb-item-template")
                    FailAt(child, child.Offset, "A repeated panel accepts only gubb-item-template declarations.");
                if (child.Attributes.Count != 1 || !child.Attributes.ContainsKey("src"))
                    FailAt(child, child.Offset, "A gubb-item-template needs just a src attribute.");
                if (ElementChildren(child, "A gubb-item-template").Any())
                    FailAt(child, child.Offset, "A gubb-item-template cannot have a body.");

                Attribute src = child.Attributes["src"];
                var card = ResolveCard(child, src);
                if (!models.Add(card.ModelName))
                    FailAtAttribute(child, src, $"A card for model '{card.ModelType}' is already declared.");
                var (line, column) = SourcePosition(child, src.Offset);
                choices.Add(new(card, new(SourceFile(child), line, column)));
            }

            panel.CardChoices = choices;
            panel.Content.Clear();
        }

        HtmlBindingPlan.Card ResolveCard(Element element, Attribute reference)
        {
            try { return HtmlBindingPlan.Card.Resolve(SourceFile(element), reference.Value, resolveCard); }
            catch (Exception error) when (error is not HtmlCompilationException)
            {
                FailAtAttribute(element, reference, $"Cannot resolve card '{reference.Value}': {error.Message}");
                throw;
            }
        }

        void ReadBoundDataGridColumns(Element grid)
        {
            if (grid.Attributes.TryGetValue("model", out Attribute? model))
                FailAtAttribute(grid, model, "A bound DataGrid uses gubb-column children and cannot have a model attribute.");

            var columns = new List<DataGridColumn>();
            var bindings = new List<Attribute?>();
            double totalWidth = 0;
            foreach (Element child in ElementChildren(grid, "A bound DataGrid"))
            {
                if (child.Name != "gubb-column")
                    FailAt(child, child.Offset, "A bound DataGrid accepts only direct gubb-column children.");

                foreach ((string name, Attribute attribute) in child.Attributes)
                    if (name is not ("header" or "width" or "binding" or "editor"))
                        FailAtAttribute(child, attribute, $"Unsupported gubb-column attribute '{name}'.");

                if (!child.Attributes.TryGetValue("header", out Attribute? header))
                    FailAt(child, child.Offset, "A gubb-column requires header.");
                if (!child.Attributes.TryGetValue("width", out Attribute? widthAttribute))
                    FailAt(child, child.Offset, "A gubb-column requires width.");
                if (!double.TryParse(widthAttribute.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double width))
                    FailAtAttribute(child, widthAttribute, "A gubb-column width must be a finite positive number.");

                Attribute? binding = child.Attributes.GetValueOrDefault("binding");
                if (binding is not null && !HtmlBindingPlan.IsIdentifier(binding.Value))
                    FailAtAttribute(child, binding, "A gubb-column binding must name one C# property.");

                DataGridColumn column = ReadColumnEditor(child, header.Value, width);
                try
                {
                    DataGridCompiledModel.ValidateColumn(column, ref totalWidth);
                }
                catch (InvalidDataException error)
                {
                    FailAt(child, child.Offset, error.Message);
                }

                columns.Add(column);
                bindings.Add(binding);
            }

            if (columns.Count == 0)
                FailAt(grid, grid.Offset, "A bound DataGrid requires at least one gubb-column child.");

            boundDataGridModels.Add(grid, (new DataGridCompiledModel(columns.ToArray(), []), bindings.ToArray()));
            grid.Content.Clear();
        }

        DataGridColumn ReadColumnEditor(Element column, string header, double width)
        {
            string editor = GetNullable(column, "editor") ?? "text";
            if (editor is "text" or "checkbox")
            {
                if (ElementChildren(column, "A gubb-column").FirstOrDefault() is { } child)
                    FailAt(child, child.Offset, $"A {editor} gubb-column cannot contain children.");
                return editor == "text" ? new DataGridColumn(header, width) : DataGridColumn.CheckBox(header, width);
            }

            if (editor != "fixed-choice")
                FailAtAttribute(column, column.Attributes["editor"], "A gubb-column editor must be text, checkbox or fixed-choice.");

            var choices = new List<string>();
            foreach (Element option in ElementChildren(column, "A fixed-choice gubb-column"))
            {
                if (option.Name != "option")
                    FailAt(option, option.Offset, "A fixed-choice gubb-column accepts direct option elements only.");
                if (option.Attributes.Count != 0)
                    FailAtAttribute(option, option.Attributes.Values.First(), "A fixed-choice option cannot have attributes.");
                if (option.Content.OfType<Element>().FirstOrDefault() is { } child)
                    FailAt(child, child.Offset, "A fixed-choice option accepts text only.");

                choices.Add(string.Concat(option.Content.OfType<TextPart>().Select(text => text.Value)));
            }

            try
            {
                return DataGridColumn.FixedChoice(header, width, choices);
            }
            catch (ArgumentException error)
            {
                throw SourceError(SourceFile(column), column.Origin?.Text ?? source, column.Offset, error.Message);
            }
        }

        IEnumerable<Element> ElementChildren(Element parent, string context)
        {
            foreach (object part in parent.Content)
            {
                if (part is Element child)
                    yield return child;
                else if (part is TextPart text && !IsHtmlWhitespaceOnly(text.Value))
                    FailAt(parent, text.Offset, $"{context} accepts only elements and formatting whitespace.");
            }
        }

        (string ResourceName, CompiledUiDescription Description) ResolveTemplateAsset(Element element, Attribute reference)
        {
            if (resolveAsset is null)
                FailAtAttribute(element, reference, "Compiled .gubb template references require a relative form compiler asset resolver.");
            try
            {
                return resolveAsset!(SourceFile(element), reference.Value);
            }
            catch (Exception error) when (error is not HtmlCompilationException)
            {
                FailAtAttribute(element, reference, $"Could not resolve compiled template '{reference.Value}': {error.Message}");
                throw;
            }
        }

        HtmlBindingPlan.TemplateProjection CreateTemplateProjection(Element element, string referenceAttribute, string? primaryAttribute)
        {
            if (!element.Attributes.TryGetValue(referenceAttribute, out Attribute? reference))
                FailAt(element, element.Offset, $"A binding requires {referenceAttribute} to identify a compiled template.");
            if (!templateAssets.TryGetValue(element, out var asset))
                asset = templateAssets[element] = ResolveTemplateAsset(element, reference!);
            string[] fields = asset.Description.Nodes.SelectMany(node => node.Properties)
                .Where(property => property.Key == "text-field" && property.Value.Kind == CompiledValueKind.String)
                .Select(property => (string)property.Value.Value!).Distinct(StringComparer.Ordinal).ToArray();
            if (fields.Length == 0)
                FailAtAttribute(element, reference!, "The compiled template declares no text fields.");
            string primary = primaryAttribute is null ? fields[0] : element.Attributes[primaryAttribute].Value;
            if (!fields.Contains(primary, StringComparer.Ordinal))
                FailAtAttribute(element, element.Attributes[primaryAttribute ?? referenceAttribute],
                    $"Template field '{primary}' is not declared by '{reference!.Value}'.");
            var mappings = new List<HtmlBindingPlan.TemplateFieldBinding>();
            foreach (string field in fields)
            {
                string property = field;
                string mapName = "gubb-map-" + field.ToLowerInvariant();
                if (element.Attributes.TryGetValue(mapName, out Attribute? mapping))
                {
                    if (!HtmlBindingPlan.IsIdentifier(mapping.Value))
                        FailAtAttribute(element, mapping, "A template field mapping must name one C# property.");
                    property = mapping.Value;
                }
                mappings.Add(new(field, property));
            }
            foreach (var mapping in element.Attributes.Where(pair => pair.Key.StartsWith("gubb-map-", StringComparison.Ordinal)))
            {
                string field = mapping.Key["gubb-map-".Length..];
                string[] matchingFields = fields.Where(name => name.Equals(field, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (matchingFields.Length == 0)
                    FailAt(element, mapping.Value.Offset, $"Template field mapping '{mapping.Key}' does not match a declared field.");
                if (matchingFields.Length != 1)
                    FailAt(element, mapping.Value.Offset, $"Template field mapping '{mapping.Key}' is ambiguous.");
            }
            return new HtmlBindingPlan.TemplateProjection(primary, mappings);
        }

        string SourceFile(Element element) => element.Origin?.File ?? file;

        [DoesNotReturn]
        void FailAtAttribute(Element element, Attribute attribute, string message)
        {
            string text = attribute.Owner?.Text ?? element.Origin?.Text ?? source;
            (int line, int column) = SourcePosition(text, attribute.Offset);
            throw new HtmlCompilationException(attribute.Owner?.File ?? SourceFile(element), line, column, message);
        }

        [DoesNotReturn]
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
                starts = SourceLineMap.BuildLineStarts(text);
                sourceLineStarts.Add(text, starts);
            }
            return SourceLineMap.Position(text, offset, starts);
        }

        bool ContainsHtmlPartial(Element element) => HasAttribute(element, "gubb-include") ||
            element.Content.OfType<Element>().Any(ContainsHtmlPartial) ||
            element.Summary is not null && ContainsHtmlPartial(element.Summary) ||
            element.Legend is not null && ContainsHtmlPartial(element.Legend);

        static IEnumerable<Element> Descendants(Element parent)
        {
            yield return parent;
            foreach (Element child in parent.Content.OfType<Element>())
                foreach (Element descendant in Descendants(child)) yield return descendant;
        }

        Element? FindFirstHtmlPartial(Element element)
        {
            if (HasAttribute(element, "gubb-include")) return element;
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
                .Where(element => HasAttribute(element, "gubb-instance"))
                .Select(element => GetNullable(element, "id"))
                .OfType<string>(), StringComparer.Ordinal);
            int expandedElements = CountElements(root);
            if (HasAttribute(root, "gubb-include"))
                Fail(GetAttribute(root, "gubb-include").Offset, "An HTML partial reference cannot replace the form root.");
            ExpandChildren(root, 0);

            void ExpandChildren(Element parent, int parentDepth)
            {
                for (int i = 0; i < parent.Content.Count; i++)
                {
                    if (parent.Content[i] is not Element child) continue;
                    int childDepth = parentDepth + 1;
                    if (HasAttribute(child, "gubb-include")) parent.Content[i] = ExpandReference(child, childDepth);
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
                    reference.Attributes.Keys.Any(name => name is not ("id" or "gubb-include" or "gubb-bind-model")))
                    Fail(reference.Offset, "An HTML partial reference must be a nested div with only id, gubb-include and optional gubb-bind-model attributes.");
                string id = reference.Attributes["id"].Value;
                if (string.IsNullOrWhiteSpace(id) || !seenIds.Add(id))
                    Fail(reference.Attributes["id"].Offset, "Each HTML partial placement requires a unique non-blank id.");
                if (HasAttribute(reference, "gubb-bind-model") && id == GetNullable(root, "id"))
                    Fail(reference.Attributes["id"].TokenOffset, $"Bound HTML partial placement id '{id}' duplicates the form root id.");
                string requested = GetAttribute(reference, "gubb-include").Value;
                if (GetAttribute(reference, "gubb-include").HasEntities || requested.Length == 0 || requested.Contains('\\') || requested.StartsWith('/') ||
                    requested.Contains(':') || requested.Contains('?') || requested.Contains('#') ||
                    requested.Split('/').Any(segment => segment.Length == 0) || !requested.EndsWith(".html", StringComparison.Ordinal))
                    Fail(GetAttribute(reference, "gubb-include").Offset, "gubb-include must be a literal relative .html path using forward slashes.");
                if (reference.Content.Any(part => part is not TextPart text || !IsHtmlWhitespaceOnly(text.Value)))
                    Fail(reference.Offset, "An HTML partial reference accepts ASCII formatting whitespace only.");

                RelativeHtmlPartialInput input;
                try { input = relativeCssSource!.ReadHtmlPartialReference(file, requested); }
                catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException)
                { Fail(GetAttribute(reference, "gubb-include").Offset, error.Message); throw; }
                (int includeLine, int includeColumn) = SourcePosition(source, reference.Offset);
                string site = $"included from {file}({includeLine},{includeColumn})";
                if (htmlPartialTemplates is null || !htmlPartialTemplates.TryGetValue(input.Identity, out Element? template))
                {
                    var parsed = new OwnedHtmlFragmentParser(input.Text,
                        (offset, message) => throw SourceError(input.Path, input.Text, offset, $"HTML parse error: {message} ({site})."),
                        (offset, message) => throw SourceError(input.Path, input.Text, offset, $"{message} ({site})."),
                        allowEnvelope: false).Parse();
                    if (parsed.Styles.Count != 0)
                        Fail(GetAttribute(reference, "gubb-include").Offset, $"HTML partial '{requested}' cannot contain style blocks or linked stylesheets.");
                    template = parsed.Root!;
                    template.Origin = new(input.Text, input.Path, input.Identity);
                    if (template.Name != "div" || template.Attributes.Keys.Any(name => name is not ("class" or "style" or "gubb-model")))
                        Fail(GetAttribute(reference, "gubb-include").Offset, $"HTML partial '{requested}' must have one generic id-less div root with only class, style and optional gubb-model attributes.");
                    if (DescendantsAndAuxiliary(template).Any(element => HasAttribute(element, "gubb-include")))
                        Fail(GetAttribute(reference, "gubb-include").Offset, $"HTML partial '{requested}' cannot contain nested partial references.");
                    if (DescendantsAndAuxiliary(template).Any(element => element.Name == "input" &&
                        element.Attributes.TryGetValue("type", out Attribute? type) && type.Value.Equals("radio", StringComparison.OrdinalIgnoreCase)))
                        Fail(GetAttribute(reference, "gubb-include").Offset, $"HTML partial '{requested}' cannot contain radio inputs.");
                    if (DescendantsAndAuxiliary(template).FirstOrDefault(element => element.Name == "gubb-menu-bar") is Element partialMenuBar)
                    {
                        throw SourceError(input.Path, input.Text, partialMenuBar.Offset,
                            $"An authored menu bar must be the single direct-child gubb-menu-bar of the form root ({site}).");
                    }
                    (htmlPartialTemplates ??= new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal))
                        .Add(input.Identity, template);
                }
                if (!usedInstanceIds.Add(id))
                    Fail(reference.Attributes["id"].Offset, $"HTML partial placement id '{id}' duplicates an authored instance id.");
                foreach (Element boundary in DescendantsAndAuxiliary(template).Where(element => HasAttribute(element, "gubb-instance")))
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
                var placement = new HtmlPartialPlacement(file, GetAttribute(reference, "gubb-include").Offset, site);
                Element expanded = CloneElement(template, site, template.Origin, placement, placementRoot: placement is not null);
                Attribute callerId = reference.Attributes["id"];
                expanded.Attributes["id"] = callerId with { Offset = expanded.Offset, TokenOffset = expanded.Offset, RawValueOffset = expanded.Offset };
                if (TryGetAttribute(reference, "gubb-bind-model", out Attribute? bindModel))
                    expanded.Attributes["gubb-bind-model"] = bindModel with { Owner = new(source, file, null) };
                expanded.Attributes["gubb-instance"] = new("true", "true", expanded.Offset, expanded.Offset, 0,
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
                StockTag = source.StockTag,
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
            Element[] marked = Descendants(root).Where(element => element.StockTag?.Name == "gubb-menu-bar").ToArray();
            if (marked.Length == 0) return;
            if (marked.Length != 1 || marked[0].Name != "ul" || !root.Content.OfType<Element>().Any(child => ReferenceEquals(child, marked[0])))
                Fail(marked[0].Offset, "An authored menu bar must be the single direct-child gubb-menu-bar of the form root.");
            Element bar = marked[0];
            EnsureAttributes(bar, "id", "class", "style", "role", "aria-label", "aria-labelledby");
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
                if (children.Length != 2 || children[0].Name != "button" || children[1].Name != "ul" ||
                    children.Any(child => child.StockTag is not null))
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
                if (GetNullable(header, "on-click") is not null) Fail(header.Attributes["on-click"].Offset, "A menu header cannot declare on-click.");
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
                    if (rowChildren.Length is 1 or 2 && rowChildren[0].Name == "button" && rowChildren[0].StockTag is null)
                    {
                        Element button = rowChildren[0];
                        CheckRole(button, "menuitem");
                        if (TryGetAttribute(button, "gubb-command", out var commandAttribute))
                        {
                            EnsureAttributes(button, "type", "role", "gubb-command");
                            CheckAttributeValue(button, "type", "button");
                            if (rowChildren.Length != 1) Fail(row.Offset, "A command row cannot also contain a submenu list.");
                            if (button.Attributes.Keys.Any(key => key is "aria-haspopup" or "aria-expanded"))
                                Fail(button.Offset, "A command button cannot be a submenu trigger.");
                            string command = commandAttribute.Value;
                            if (!AuthoredMenuModel.IsValidCommandKey(command)) Fail(commandAttribute.Offset, "gubb-command must be 1–64 ASCII letters, digits, dots, underscores or hyphens.");
                            parsed.Add(new AuthoredMenuAction(MenuButtonLabel(button), command));
                        }
                        else
                        {
                            EnsureAttributes(button, "type", "role", "aria-haspopup", "aria-expanded");
                            CheckAttributeValue(button, "type", "button");
                            if (rowChildren.Length == 1) Fail(button.Offset, "A menu leaf button requires gubb-command.");
                            if (rowChildren.Length != 2 || rowChildren[1].Name != "ul" || rowChildren[1].StockTag is not null)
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

        string ControlKind(Element element)
        {
            if (element.StockTag is { } stock) return stock.Kind;

            if (element.Name == "div" && element.Attributes.ContainsKey("gubb-component")) return "component";
            if (element.Name == "input") return HtmlControlSettings.InputKind(InputType(element));
            return HtmlControlSettings.HtmlTags.TryGetValue(element.Name, out string? kind)
                ? kind : throw Error(element.Offset, $"Unsupported element <{element.Name}>.");
        }

        void ValidateFormResetAndAssociations(Element root)
        {
            var forms = new HashSet<string>(StringComparer.Ordinal);
            foreach (Element element in DescendantsAndSelf(root))
            {
                if (element.Name != "form") continue;

                string? id = GetNullable(element, "id");
                if (string.IsNullOrWhiteSpace(id))
                    FailAt(element, element.Offset, "An authored form requires a non-blank id.");
                forms.Add(id!);
            }

            foreach (Element element in DescendantsAndSelf(root))
            {
                if (element.Name == "button" && element.Attributes.TryGetValue("type", out Attribute? type) &&
                    string.Equals(type.Value, "reset", StringComparison.OrdinalIgnoreCase) &&
                    !element.Attributes.ContainsKey("on-click"))
                    FailAt(element, type.Offset, "A reset button requires an explicit on-click handler.");

                if (element.Name != "input" || !element.Attributes.TryGetValue("form", out Attribute? target)) continue;
                if (!string.Equals(InputType(element), "range", StringComparison.OrdinalIgnoreCase))
                    FailAt(element, target.Offset, "The form attribute is supported only on range inputs.");
                if (string.IsNullOrWhiteSpace(target.Value) || !forms.Contains(target.Value))
                    FailAt(element, target.Offset, $"Range input form target '{target.Value}' must name an authored form in this UI.");
            }
        }

        int MakeNodeCore(Element e, int depth, HashSet<string>? inheritedIds = null, bool tabViewPage = false)
        {
            if (depth >= MaxDepth) Fail(e.Offset, "Nesting exceeds 32 elements.");
            if (nodes.Count >= MaxNodes) Fail(e.Offset, "The document exceeds 512 elements.");
            string tag = e.Name;
            if (tag == "button" && e.Attributes.TryGetValue("type", out var buttonTypeAttribute) &&
                !string.Equals(buttonTypeAttribute.Value, "button", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(buttonTypeAttribute.Value, "reset", StringComparison.OrdinalIgnoreCase))
                Fail(buttonTypeAttribute.Offset, "Only <button type=\"button\"> and reset buttons with an explicit on-click handler are supported; submit buttons are not supported.");
            string kind = ControlKind(e);
            bool rangeInput = kind == "slider";
            bool buttonInput = tag == "input" && kind == "button";
            bool checkboxInput = kind == "checkbox";
            bool radioInput = kind == "radiobutton";
            bool integerInput = IsIntegerInput(e);
            if (integerInput)
            {
                if (e.Binding("value") is null)
                    FailAtAttribute(e, e.Attributes["type"], "An integer input requires bind-value on a named TextBox.");
                if (e.Attributes.TryGetValue("step", out Attribute? step) && step.Value != "1")
                    FailAtAttribute(e, step, "An integer input accepts only step=1.");
            }
            bool passwordInput = kind == "textbox" && InputType(e).Equals("password", StringComparison.OrdinalIgnoreCase);
            string? radioGroupKey = null;
            if (radioInput)
            {
                if (!TryGetAttribute(e, "name", out var groupAttribute))
                    Fail(e.Attributes["type"].Offset, "A radio input requires name.");
                if (string.IsNullOrWhiteSpace(groupAttribute!.Value))
                    Fail(groupAttribute.Offset, "name must be non-blank.");
                radioGroupKey = groupAttribute.Value;
                if (string.IsNullOrWhiteSpace(GetNullable(e, "id")))
                    Fail(e.Attributes.GetValueOrDefault("id")?.Offset ?? e.Attributes["type"].Offset, "A radio input requires a non-blank id.");
            }
            bool isTreeView = kind == "treeview";
            bool isListBox = kind == "listbox";
            bool isListView = kind == "listview";
            bool isDomainUpDown = kind == "domainupdown";
            bool isBarChart = kind == "barchart";
            bool isPropertyGrid = kind == "propertygrid";
            bool isDataGrid = kind == "datagrid";
            bool isRichTextView = kind == "richtextview";
            bool isStatusBar = kind == "statusbar";
            bool isNumericUpDown = kind == "numericupdown";
            bool isRating = kind == "rating";
            bool isRangeSlider = kind == "rangeslider";
            if (isRangeSlider && (depth == 0 || tabViewPage || HasAttribute(e, "gubb-instance")))
                Fail(e.Offset, "A RangeSlider must be nested outside a UiInstance or direct TabView page.");
            bool isFileBrowser = kind == "filebrowser";
            bool isComponent = TryGetAttribute(e, "gubb-component", out Attribute? componentAttribute);
            Dictionary<string, string>? componentParameters = null;
            GubbComponentDeclaration? declaredComponent = null;
            string componentKeyValue = componentAttribute?.Value ?? "";
            if (isComponent)
            {
                if (e.StockTag is not null || tag != "div" || depth == 0 || tabViewPage || HasAttribute(e, "gubb-instance"))
                    Fail(componentAttribute!.Offset, "gubb-component is supported only on a nested div outside a UiInstance or direct TabView page.");
                if (ComponentDeclarations is not null)
                {
                    try
                    {
                        declaredComponent = ComponentDeclarations.Resolve(componentKeyValue, "html");
                        componentKeyValue = declaredComponent.Key;
                    }
                    catch (InvalidOperationException error) { Fail(componentAttribute!.Offset, error.Message); }
                    catch (KeyNotFoundException error)
                    {
                        if (!CompiledComponentRegistration.IsValidKey(componentKeyValue))
                            Fail(componentAttribute!.Offset, error.Message);
                    }
                }
                if (declaredComponent is null && !CompiledComponentRegistration.IsValidKey(componentKeyValue))
                    Fail(componentAttribute!.Offset, "gubb-component must be a valid namespaced lowercase component key or a declared component short name.");
                if (string.IsNullOrWhiteSpace(GetNullable(e, "id")))
                    Fail(e.Attributes.GetValueOrDefault("id")?.Offset ?? componentAttribute!.Offset, "A compiled component requires a non-blank id.");
                foreach (var (name, attribute) in e.Attributes)
                {
                    if (name is "id" or "class" or "style" or "autofocus" or "gubb-component") continue;
                    if (name.StartsWith("bind-", StringComparison.Ordinal)) continue;

                    string parameterName = name;
                    if (name.StartsWith("gubb-param-", StringComparison.Ordinal))
                        parameterName = name["gubb-param-".Length..];
                    else if (name.StartsWith("gubb-", StringComparison.Ordinal) ||
                        name.StartsWith("on-", StringComparison.Ordinal) ||
                        name.StartsWith("data-", StringComparison.Ordinal) ||
                        name.StartsWith("aria-", StringComparison.Ordinal) ||
                        name is "role" or "for" or "onclick" or "tabindex" or "disabled")
                        FailAt(e, attribute.TokenOffset, $"Reserved component attribute '{name}'. Use 'gubb-param-{name}' for a literal parameter.");

                    if (!CompiledComponentParameters.IsValidName(parameterName))
                        FailAt(e, attribute.TokenOffset, $"Invalid component parameter '{parameterName}'. Use a lowercase hyphenated name.");
                    componentParameters ??= new Dictionary<string, string>(StringComparer.Ordinal);
                    if (!componentParameters.TryAdd(parameterName, attribute.Value))
                        Fail(attribute.Offset, $"Component parameter '{parameterName}' is repeated.");
                }
                if (componentParameters?.Count > CompiledComponentParameters.MaximumCount)
                    Fail(componentAttribute!.Offset, $"A component reference supports at most {CompiledComponentParameters.MaximumCount} parameters.");
            }
            else if (e.Attributes.Keys.Any(name => name.StartsWith("gubb-param-", StringComparison.OrdinalIgnoreCase)))
                Fail(e.Attributes.First(pair => pair.Key.StartsWith("gubb-param-", StringComparison.OrdinalIgnoreCase)).Value.Offset,
                    "gubb-param-* attributes are supported only on compiled component references.");
            if (isFileBrowser)
            {
                if (depth == 0) Fail(e.Offset, "A FileBrowser must be nested, not the root element.");
                if (tabViewPage) Fail(e.Offset, "A FileBrowser cannot be a direct TabView page.");
                if (TryGetAttribute(e, "gubb-instance", out var instanceAttribute))
                    Fail(instanceAttribute.Offset, "A FileBrowser cannot also declare gubb-instance.");
                if (string.IsNullOrWhiteSpace(GetNullable(e, "id")))
                    Fail(e.Attributes.GetValueOrDefault("id")?.Offset ?? e.Offset, "A FileBrowser requires a non-blank id.");
            }
            bool isFieldsetGroupBox = tag == "fieldset";
            bool isGroupBox = kind == "groupbox";
            bool isDetails = tag == "details";
            bool isExpander = kind == "expander";
            bool isToolBar = kind == "toolbar";
            bool? toolBarOverflowEnabled = isToolBar ? ParseBooleanAttribute(e, "overflow") : null;
            bool isAnchorLink = tag == "a";
            bool isLinkLabel = kind == "linklabel";
            bool isSplitButton = kind == "splitbutton";
            bool isComboBox = kind == "combobox";
            bool isColourField = kind == "colourfield";
            bool isTimePicker = kind == "timepicker";
            bool isColourPicker = kind == "colourpicker";
            bool isDatePicker = kind == "datepicker";
            Attribute? pickerModeAttribute = isDatePicker || isTimePicker ? e.Attributes.GetValueOrDefault("picker-mode") : null;
            if (pickerModeAttribute is not null && pickerModeAttribute.Value != "masked")
                Fail(pickerModeAttribute.Offset, "picker-mode is supported only on DatePicker or TimePicker elements and must be exactly \"masked\".");
            bool isCalendar = kind == "calendar";
            bool isScrollViewport = kind == "scrollviewport";
            bool isScrollBar = kind == "scrollbar";
            bool isImage = tag == "img";
            string? imagePayload = null;
            string? imageAlternativeText = null;
            if (isImage)
            {
                var sourceAttribute = e.Attributes.GetValueOrDefault("src");
                if (depth == 0 || string.IsNullOrWhiteSpace(GetNullable(e, "id")))
                    Fail(e.Attributes.GetValueOrDefault("id")?.Offset ?? e.Offset, "An authored Image must be nested and requires a non-blank id.");
                if (tabViewPage || HasAttribute(e, "gubb-instance"))
                    Fail(e.Offset, "An Image cannot be a direct TabView page or an instance boundary.");
                BindingAttribute? decoded = e.Binding("source");
                BindingAttribute? path = e.Binding("source-path");
                if (decoded is not null && path is not null)
                    FailAtAttribute(e, path.Source, "Choose bind-source or bind-source-path for one Image.");
                if (sourceAttribute is not null)
                {
                    if (decoded is not null || path is not null)
                        FailAtAttribute(e, sourceAttribute, "Choose a fixed src or an Image binding.");
                    imagePayload = ParsePngSource(e, sourceAttribute, "Image");
                }
                else if (decoded is null && path is null)
                    Fail(e.Offset, "An Image requires src, bind-source or bind-source-path.");

                imageAlternativeText = GetNullable(e, "alt");
            }
            Attribute? anchorHref = null;
            string? anchorHandler = null;
            if (isAnchorLink)
            {
                if (!e.Attributes.TryGetValue("href", out anchorHref) || anchorHref.Value.Length == 0)
                    Fail(e.Offset, "An anchor requires a non-empty href.");
                anchorHandler = ResolveAnchorHref(e, anchorHref!);
            }
            string? authoredModel = null;
            if (isPropertyGrid || isDataGrid || isRichTextView || isStatusBar)
            {
                string kindName = isPropertyGrid ? "PropertyGrid" : isDataGrid ? "DataGrid" : isRichTextView ? "RichTextView" : "StatusBar";
                if (depth == 0 || tabViewPage || HasAttribute(e, "gubb-instance")) Fail(e.Offset, $"A {kindName} must be nested and cannot be a direct TabView page or instance boundary.");
                if (string.IsNullOrWhiteSpace(GetNullable(e, "id"))) Fail(e.Attributes.GetValueOrDefault("id")?.Offset ?? e.Offset, $"A {kindName} requires a non-blank id.");
                bool isBoundDataGrid = isDataGrid && e.Binding("items") is not null;
                Attribute? modelAttribute = e.Attributes.GetValueOrDefault("model");
                if (modelAttribute is null && !isBoundDataGrid) Fail(e.Offset, $"A {kindName} requires model JSON.");
                try
                {
                    authoredModel = isBoundDataGrid
                        ? boundDataGridModels[e].Model.ToCanonicalJson()
                        : isPropertyGrid ? PropertyGridCompiledModel.Parse(modelAttribute!.Value).ToCanonicalJson()
                        : isDataGrid ? DataGridCompiledModel.Parse(modelAttribute!.Value).ToCanonicalJson()
                        : isRichTextView ? RichTextViewCompiledModel.Parse(modelAttribute!.Value).ToCanonicalJson()
                        : StatusBarCompiledModel.Parse(modelAttribute!.Value).ToCanonicalJson();
                }
                catch (InvalidDataException error) { Fail(modelAttribute?.Offset ?? e.Offset, error.Message); }
                if (System.Text.Encoding.UTF8.GetByteCount(authoredModel!) > 1024 * 1024) Fail(modelAttribute?.Offset ?? e.Offset, $"{kindName} model exceeds the compiled String byte limit.");
            }
            if (isDomainUpDown || isBarChart)
            {
                string kindName = isDomainUpDown ? "DomainUpDown" : "BarChart";
                if (depth == 0 || tabViewPage || HasAttribute(e, "gubb-instance")) Fail(e.Offset, $"A {kindName} must be nested and cannot be a direct TabView page or instance boundary.");
                if (string.IsNullOrWhiteSpace(GetNullable(e, "id"))) Fail(e.Attributes.GetValueOrDefault("id")?.Offset ?? e.Offset, $"A {kindName} requires a non-blank id.");
                if (!TryGetAttribute(e, "model", out var modelAttribute)) Fail(e.Offset, $"A {kindName} requires model JSON.");
                try { authoredModel = isDomainUpDown ? DomainUpDownCompiledModel.Parse(modelAttribute!.Value).ToCanonicalJson() : BarChartCompiledModel.Parse(modelAttribute!.Value).ToCanonicalJson(); }
                catch (InvalidDataException error) { Fail(modelAttribute!.Offset, error.Message); }
                if (System.Text.Encoding.UTF8.GetByteCount(authoredModel!) > 1024 * 1024)
                    Fail(modelAttribute!.Offset, $"{kindName} model exceeds the compiled String byte limit.");
            }
            bool isScrollPanel = kind == "scrollpanel";
            string? selectedTime = null;
            string? timePrecision = null;
            RgbColor? selectedColour = null;
            DateOnly? selectedDate = null;
            string? calendarModel = null;
            if (isDatePicker)
            {
                if (depth == 0) Fail(e.Offset, "A DatePicker must be nested, not the root element.");
                if (tabViewPage) Fail(e.Offset, "A DatePicker cannot be a direct TabView page.");
                if (TryGetAttribute(e, "gubb-instance", out var pickerInstance)) Fail(pickerInstance.Offset, "A DatePicker cannot be an instance boundary.");
                if (!TryGetAttribute(e, "selected-date", out var selectedDateAttribute)) Fail(e.Offset, "A DatePicker requires selected-date.");
                if (!CompiledUiCodec.TryParseCanonicalDate(selectedDateAttribute!.Value, out DateOnly parsedDate))
                    Fail(selectedDateAttribute!.Offset, "selected-date must use exact yyyy-MM-dd form and name a valid date.");
                selectedDate = parsedDate;
                if (string.IsNullOrWhiteSpace(GetNullable(e, "id")))
                    Fail(e.Attributes.GetValueOrDefault("id")?.Offset ?? e.Offset, "A DatePicker requires a non-blank id.");
            }
            if (isCalendar)
            {
                if (depth == 0 || tabViewPage || HasAttribute(e, "gubb-instance"))
                    Fail(e.Offset, "A Calendar must be nested and cannot be a direct TabView page or instance boundary.");
                if (string.IsNullOrWhiteSpace(GetNullable(e, "id")))
                    Fail(e.Attributes.GetValueOrDefault("id")?.Offset ?? e.Offset, "A Calendar requires a non-blank id.");
                if (!TryGetAttribute(e, "model", out var modelAttribute))
                    Fail(e.Offset, "A Calendar requires model JSON.");
                try { calendarModel = CalendarCompiledModel.Parse(modelAttribute!.Value).ToCanonicalJson(); }
                catch (InvalidDataException error) { Fail(modelAttribute!.Offset, error.Message); }
                if (System.Text.Encoding.UTF8.GetByteCount(calendarModel!) > 1024 * 1024)
                    Fail(modelAttribute!.Offset, "Calendar model exceeds the compiled String byte limit.");
            }
            if (isTimePicker || isColourPicker)
            {
                if (depth == 0) Fail(e.Offset, "A TimePicker or ColourPicker must be nested, not the root element.");
                if (tabViewPage) Fail(e.Offset, "A TimePicker or ColourPicker cannot be a direct TabView page.");
                if (TryGetAttribute(e, "gubb-instance", out var pickerInstance))
                    Fail(pickerInstance.Offset, "A TimePicker or ColourPicker cannot be an instance boundary.");
                if (isTimePicker)
                {
                    if (!TryGetAttribute(e, "selected-time", out var selectedTimeAttribute))
                        Fail(e.Offset, "A TimePicker requires selected-time.");
                    if (!CompiledUiCodec.TryParseCanonicalTime(selectedTimeAttribute!.Value, out TimeOnly parsedTime))
                        Fail(selectedTimeAttribute!.Offset, "selected-time must use exact 24-hour HH:mm:ss form.");
                    selectedTime = selectedTimeAttribute!.Value;
                    if (TryGetAttribute(e, "time-precision", out Attribute? precisionAttribute))
                    {
                        if (precisionAttribute.Value is not ("minutes" or "seconds"))
                            Fail(precisionAttribute.Offset, "time-precision must be exactly \"minutes\" or \"seconds\".");
                        timePrecision = precisionAttribute.Value;
                        if (timePrecision == "minutes" && parsedTime.Second != 0)
                            Fail(selectedTimeAttribute!.Offset, "A TimePicker with minutes precision requires zero seconds in selected-time.");
                    }
                }
                else
                {
                    if (!TryGetAttribute(e, "selected-colour", out var selectedColourAttribute))
                        Fail(e.Offset, "A ColourPicker requires selected-colour.");
                    if (!RgbHexParser.TryParse(selectedColourAttribute!.Value, out RgbColor colour))
                        Fail(selectedColourAttribute!.Offset, "selected-colour must be exactly #RRGGBB.");
                    selectedColour = colour;
                }
                string? pickerId = GetNullable(e, "id");
                if (string.IsNullOrWhiteSpace(pickerId))
                    Fail(e.Attributes.GetValueOrDefault("id")?.Offset ?? e.Offset, "A TimePicker or ColourPicker requires a non-blank id.");
            }
            double? scrollPanelHeight = null;
            bool scrollPanelHorizontalScrollBar = false;
            string? scrollBarTarget = null;
            string? scrollBarOrientation = null;
            if (isScrollViewport || isScrollBar)
            {
                string kindName = isScrollViewport ? "ScrollViewport" : "ScrollBar";
                if (depth == 0 || tabViewPage || HasAttribute(e, "gubb-instance")) Fail(e.Offset, $"A {kindName} must be nested and cannot be a direct TabView page or instance boundary.");
                if (string.IsNullOrWhiteSpace(GetNullable(e, "id"))) Fail(e.Attributes.GetValueOrDefault("id")?.Offset ?? e.Offset, $"A {kindName} requires a non-blank id.");
                if (e.Attributes.Keys.Any(name => name.StartsWith("on-", StringComparison.Ordinal))) Fail(e.Offset, $"A {kindName} does not support events.");
                if (isScrollBar)
                {
                    if (!TryGetAttribute(e, "viewport", out var targetAttribute) || string.IsNullOrWhiteSpace(targetAttribute.Value)) Fail(e.Offset, "A ScrollBar requires a non-blank viewport id.");
                    if (targetAttribute!.Value.Any(char.IsWhiteSpace) || targetAttribute.Value.StartsWith('#')) Fail(targetAttribute.Offset, "viewport must be a bare viewport id, not a selector.");
                    if (!TryGetAttribute(e, "orientation", out var orientationAttribute) || orientationAttribute!.Value is not ("vertical" or "horizontal")) Fail(orientationAttribute?.Offset ?? e.Offset, "A ScrollBar requires orientation exactly \"vertical\" or \"horizontal\".");
                    scrollBarTarget = targetAttribute.Value; scrollBarOrientation = orientationAttribute!.Value;
                }
            }
            bool isToggleButton = kind == "togglebutton";
            bool? toggleButtonIsChecked = null;
            if (isToggleButton && depth == 0)
                Fail(e.Offset, "A ToggleButton must be nested, not the root element.");
            if (isToggleButton && tabViewPage)
                Fail(e.Offset, "A ToggleButton cannot be a direct TabView page.");
            if (isToggleButton && HasAttribute(e, "gubb-instance"))
                Fail(GetAttribute(e, "gubb-instance").Offset, "A ToggleButton cannot be an instance boundary.");
            if (isToggleButton && TryGetAttribute(e, "is-checked", out var toggleCheckedAttribute))
            {
                toggleButtonIsChecked = toggleCheckedAttribute.Value switch
                {
                    "true" => true,
                    "false" => false,
                    _ => null
                };
                if (toggleButtonIsChecked is null)
                    Fail(toggleCheckedAttribute.Offset, "is-checked must be exactly \"true\" or \"false\".");
            }
            if (isScrollPanel)
            {
                if (depth == 0) Fail(e.Offset, "A ScrollPanel must be nested, not the root element.");
                if (tabViewPage || HasAttribute(e, "gubb-instance")) Fail(e.Offset, "A ScrollPanel cannot be a direct TabView page or an instance boundary.");
                if (string.IsNullOrWhiteSpace(GetNullable(e, "id"))) Fail(e.Attributes.GetValueOrDefault("id")?.Offset ?? e.Offset, "A ScrollPanel requires a non-blank id.");
                if (TryGetAttribute(e, "viewport-height", out var heightAttribute))
                {
                    if (!double.TryParse(heightAttribute.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double height) || !double.IsFinite(height) || height <= 0)
                        Fail(heightAttribute.Offset, "A ScrollPanel viewport-height must be a finite positive Number.");
                    scrollPanelHeight = height;
                }
                scrollPanelHorizontalScrollBar = ParseBooleanAttribute(e, "horizontal-scroll-bar") == true;
            }
            if (isListView && depth == 0)
                Fail(e.Offset, "A ListView must be nested, not the root element.");
            if (isListView && (tabViewPage || HasAttribute(e, "gubb-instance")))
                Fail(e.Offset, "A ListView cannot be a direct TabView page or an instance boundary.");
            if (isListView && string.IsNullOrWhiteSpace(GetNullable(e, "id")))
                Fail(e.Attributes.GetValueOrDefault("id")?.Offset ?? e.Offset, "A ListView requires a non-blank id.");
            if (isToolBar && depth == 0)
                Fail(e.Offset, "A ToolBar must be nested, not the root element.");
            if (isToolBar && (tabViewPage || HasAttribute(e, "gubb-instance")))
                Fail(e.Offset, "A ToolBar cannot be a direct TabView page or an instance boundary.");
            if (isToolBar && string.IsNullOrWhiteSpace(GetNullable(e, "id")))
                Fail(e.Attributes.GetValueOrDefault("id")?.Offset ?? e.Offset, "A ToolBar requires a non-blank id.");
            if (isLinkLabel && depth == 0)
                Fail(e.Offset, "A LinkLabel must be nested, not the root element.");
            if (isLinkLabel && tabViewPage)
                Fail(e.Offset, "A LinkLabel cannot be a direct TabView page.");
            if (isLinkLabel && HasAttribute(e, "gubb-instance"))
                Fail(GetAttribute(e, "gubb-instance").Offset, "A LinkLabel cannot be an instance boundary.");
            if (isLinkLabel && !isAnchorLink && string.IsNullOrWhiteSpace(GetNullable(e, "id")))
                Fail(e.Attributes.GetValueOrDefault("id")?.Offset ?? e.Offset, "A LinkLabel requires a non-blank id.");
            if (isColourField && depth == 0)
                Fail(e.Offset, "A ColourField must be nested, not the root element.");
            if (isColourField && (tabViewPage || HasAttribute(e, "gubb-instance")))
                Fail(e.Offset, "A ColourField cannot be a direct TabView page or an instance boundary.");
            if (isColourField && string.IsNullOrWhiteSpace(GetNullable(e, "id")))
                Fail(e.Attributes.GetValueOrDefault("id")?.Offset ?? e.Offset, "A ColourField requires a non-blank id.");
            if (isComboBox && depth == 0) Fail(e.Offset, "A ComboBox must be nested, not the root element.");
            if (isComboBox && (tabViewPage || HasAttribute(e, "gubb-instance")))
                Fail(e.Offset, "A ComboBox cannot be a direct TabView page or an instance boundary.");
            if (isComboBox && string.IsNullOrWhiteSpace(GetNullable(e, "id")))
                Fail(e.Attributes.GetValueOrDefault("id")?.Offset ?? e.Offset, "A ComboBox requires a non-blank id.");
            if (isGroupBox && depth == 0)
                Fail(e.Offset, "A GroupBox must be nested, not the root element.");
            if (isGroupBox && (tabViewPage || HasAttribute(e, "gubb-instance")))
                Fail(e.Offset, "A GroupBox cannot be a direct TabView page or an instance boundary.");
            if (isGroupBox && string.IsNullOrWhiteSpace(GetNullable(e, "id")))
                Fail(e.Attributes.GetValueOrDefault("id")?.Offset ?? e.Offset, "A GroupBox requires a non-blank id.");
            if (isGroupBox && TryGetAttribute(e, "caption", out var groupBoxCaptionAttribute) &&
                !GroupBox.IsValidCompiledCaption(groupBoxCaptionAttribute.Value))
                Fail(groupBoxCaptionAttribute.Offset, "GroupBox caption must contain well-formed text without disallowed controls or mixed whitespace graphemes.");
            string? fieldsetCaption = null;
            if (isFieldsetGroupBox && e.Legend is { } legend)
            {
                if (legend.Content.Any(part => part is not TextPart))
                    Fail(legend.Offset, "A GroupBox legend can contain plain text only.");
                fieldsetCaption = string.Concat(legend.Content.OfType<TextPart>().Select(part => part.Value));
                if (!GroupBox.IsValidCompiledCaption(fieldsetCaption))
                    Fail(legend.Offset, "GroupBox legend must contain well-formed text without disallowed controls or mixed whitespace graphemes.");
            }
            if (isExpander && depth == 0)
                Fail(e.Offset, "An Expander must be nested.");
            if (isExpander && (tabViewPage || HasAttribute(e, "gubb-instance")))
                Fail(e.Offset, "An Expander cannot be a direct TabView page or an instance boundary.");
            if (isExpander && string.IsNullOrWhiteSpace(GetNullable(e, "id")))
                Fail(e.Attributes.GetValueOrDefault("id")?.Offset ?? e.Offset, "An Expander requires a non-blank id.");
            string? expanderCaption = null;
            bool? expanderIsExpanded = null;
            if (isDetails)
            {
                Element summary = e.Summary ?? throw Error(e.Offset, "A <details> requires one leading <summary>.");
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
                if (TryGetAttribute(e, "caption", out var expanderCaptionAttribute))
                {
                    expanderCaption = expanderCaptionAttribute.Value;
                    if (!GroupBox.IsValidCompiledCaption(expanderCaption))
                        Fail(expanderCaptionAttribute.Offset, "Expander caption must contain well-formed text without disallowed controls or mixed whitespace graphemes.");
                }
                expanderIsExpanded = ParseBooleanAttribute(e, "is-expanded");
            }
            bool isSplitContainer = kind == "splitcontainer";
            if (isSplitContainer && depth == 0)
                Fail(e.Offset, "A SplitContainer must be a nested div, not the root div.");
            if (isSplitContainer && tabViewPage)
                Fail(e.Offset, "A SplitContainer cannot be a direct TabView page.");
            if (isSplitContainer && HasAttribute(e, "gubb-instance"))
                Fail(GetAttribute(e, "gubb-instance").Offset, "A SplitContainer cannot also declare gubb-instance.");
            if (isSplitContainer && string.IsNullOrWhiteSpace(GetNullable(e, "id")))
                Fail(e.Attributes.GetValueOrDefault("id")?.Offset ?? e.Offset, "A SplitContainer requires a non-blank id.");
            if (isSplitButton && depth == 0)
                Fail(e.Offset, "A SplitButton must be nested, not the root element.");
            if (isSplitButton && (tabViewPage || HasAttribute(e, "gubb-instance")))
                Fail(e.Offset, "A SplitButton cannot be a direct TabView page or an instance boundary.");
            if (isNumericUpDown && depth == 0)
                Fail(e.Offset, "A NumericUpDown must be nested, not the root element.");
            if (isNumericUpDown && (tabViewPage || HasAttribute(e, "gubb-instance")))
                Fail(e.Offset, "A NumericUpDown cannot be a direct TabView page or an instance boundary.");
            if (isNumericUpDown && string.IsNullOrWhiteSpace(GetNullable(e, "id")))
                Fail(e.Attributes.GetValueOrDefault("id")?.Offset ?? e.Offset, "A NumericUpDown requires a non-blank id.");
            if (isRating && depth == 0)
                Fail(e.Offset, "A Rating must be nested, not the root element.");
            if (isRating && (tabViewPage || HasAttribute(e, "gubb-instance")))
                Fail(e.Offset, "A Rating cannot be a direct TabView page or an instance boundary.");
            if (isTreeView && depth == 0)
                Fail(e.Offset, "A TreeView must be nested, not the root element.");
            if (isTreeView && tabViewPage)
                Fail(e.Offset, "A TreeView cannot be a direct TabView page.");
            if (isTreeView && HasAttribute(e, "gubb-instance"))
                Fail(GetAttribute(e, "gubb-instance").Offset, "A TreeView cannot also declare gubb-instance.");
            if (isListBox && depth == 0)
                Fail(e.Offset, "A ListBox must be nested, not the root element.");
            if (isListBox && tabViewPage)
                Fail(e.Offset, "A ListBox cannot be a direct TabView page.");
            if (isListBox && HasAttribute(e, "gubb-instance"))
                Fail(GetAttribute(e, "gubb-instance").Offset, "A ListBox cannot also declare gubb-instance.");
            bool hasItemTemplate = isListBox && HasAttribute(e, "item-template");
            if (isListBox && string.IsNullOrWhiteSpace(GetNullable(e, "id")))
                Fail(e.Attributes.GetValueOrDefault("id")?.Offset ?? e.Offset, "A ListBox requires a non-blank id.");
            if (hasItemTemplate && GetAttribute(e, "item-template").Value.EndsWith(".gubb", StringComparison.OrdinalIgnoreCase))
            {
                if (!templateAssets.ContainsKey(e))
                    templateAssets[e] = ResolveTemplateAsset(e, GetAttribute(e, "item-template"));
            }
            if (tag == "div" && TryGetAttribute(e, "gubb-src", out Attribute? templateSource))
            {
                if (!templateAssets.ContainsKey(e))
                    templateAssets[e] = ResolveTemplateAsset(e, templateSource);
            }
            bool isTabView = kind == "tabview";
            if (isTabView && depth == 0)
                Fail(e.Offset, "A TabView must be nested, not the root element.");
            if (isTabView && HasAttribute(e, "gubb-instance"))
                Fail(GetAttribute(e, "gubb-instance").Offset, "A TabView cannot also declare gubb-instance.");
            if (isTabView && (string.IsNullOrWhiteSpace(GetNullable(e, "id"))))
                Fail(e.Attributes.GetValueOrDefault("id")?.Offset ?? e.Offset, "A TabView requires a non-blank id.");
            bool authoredAutofocus = e.Attributes.TryGetValue("autofocus", out var autofocusAttribute);
            if (authoredAutofocus)
            {
                if (autofocusAttribute!.Value.Length != 0 && !EqualsAsciiIgnoreCase(autofocusAttribute.Value, "autofocus"))
                    Fail(autofocusAttribute.Offset, "autofocus must be bare, empty, or exactly \"autofocus\".");
                if (kind is not ("textbox" or "textarea" or "button" or "splitbutton" or "checkbox" or "radiobutton" or "slider" or "rating" or "rangeslider" or "select" or "component"))
                    Fail(autofocusAttribute.Offset, $"autofocus is unsupported for control kind '{kind}'.");
                if (++autofocusCount > 1) Fail(autofocusAttribute.Offset, "A form can have only one autofocus control.");
            }
            bool? authoredDefaultButton = ParseBooleanAttribute(e, "gubb-default");
            bool? authoredCancelButton = ParseBooleanAttribute(e, "gubb-cancel");
            if (authoredDefaultButton == true || authoredCancelButton == true)
            {
                if (kind != "button")
                    Fail(e.Offset, "gubb-default and gubb-cancel are supported only on ordinary Button controls.");
                if (isTemplate)
                    Fail(e.Offset, "Form button roles cannot be declared in a reusable compiled template.");
                if (authoredDefaultButton == true && ++defaultButtonCount > 1)
                    Fail(GetAttribute(e, "gubb-default").Offset, "A form can have only one default button.");
                if (authoredCancelButton == true && ++cancelButtonCount > 1)
                    Fail(GetAttribute(e, "gubb-cancel").Offset, "A form can have only one Cancel button.");
            }

            // Menu elements have already been checked against their particular role.
            if (!authoredMenuElements.Contains(e))
            {
                foreach (var (name, attribute) in e.Attributes)
                {
                    if (name is "id" or "class" or "style" or "autofocus") continue;
                    if (name.StartsWith("bind-", StringComparison.Ordinal)) continue;
                    if (name == "gubb-model" && (depth == 0 || e.IsHtmlPartialPlacementRoot)) continue;
                    if (name == "gubb-bind-model" && e.IsHtmlPartialPlacementRoot) continue;
                    if (name == "gubb-item-template" && e.RepeatedCard is not null) continue;
                    if (name == "gubb-tab-title" && tabViewPage) continue;
                    if (isTemplate && depth == 0 && name == "gubb-template") continue;
                    if (isTemplate && name is "gubb-property-value" or "gubb-property-placeholder" or "gubb-action-click")
                        continue;
                    if (name.StartsWith("gubb-map-", StringComparison.Ordinal) &&
                        (isListBox || e.Attributes.ContainsKey("gubb-src"))) continue;

                    if (isComponent)
                    {
                        if (name == "gubb-component" || name.StartsWith("gubb-param-", StringComparison.Ordinal) ||
                            componentParameters?.ContainsKey(name) == true) continue;
                    }
                    else if (e.StockTag is not null
                        ? HtmlControlSettings.Stock(kind).Contains(name)
                        : HtmlControlSettings.Html(tag, integerInput ? "integer" : kind).Contains(name)) continue;

                    FailAt(e, attribute.TokenOffset, $"Unsupported attribute '{name}' on <{e.StockTag?.Name ?? tag}>.");
                }
            }

            if (authoredMenuElements.Contains(e) && e.Name == "ul" && !authoredMenuBars.Contains(e) &&
                (e.Attributes.ContainsKey("id") || e.Attributes.ContainsKey("class") || e.Attributes.ContainsKey("style")))
                Fail(e.Offset, "Authored menu popups do not accept IDs, classes or CSS.");
            if (tabViewPage)
            {
                if (!TryGetAttribute(e, "gubb-tab-title", out var titleAttribute))
                    Fail(e.Offset, "A direct TabView page div requires a non-blank gubb-tab-title.");
                if (string.IsNullOrWhiteSpace(titleAttribute!.Value))
                    Fail(titleAttribute.Offset, "A direct TabView page div requires a non-blank gubb-tab-title.");
            }
            string[] tabViewTitles = [];
            int selectedTabViewIndex = 0;
            if (isTabView)
            {
                if (TryGetAttribute(e, "selected-index", out var selectedAttribute))
                {
                    string value = selectedAttribute.Value;
                    if (value.Length == 0 || value.Any(character => character is < '0' or > '9') ||
                        !int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out selectedTabViewIndex))
                        Fail(selectedAttribute.Offset, "selected-index must be a non-negative decimal Int32 value.");
                }
                var directText = e.Content.OfType<TextPart>().Where(text => !IsHtmlWhitespaceOnly(text.Value)).ToArray();
                if (directText.Length != 0) Fail(directText[0].Offset, "A TabView accepts only direct page div elements and ASCII formatting whitespace.");
                var pages = e.Content.OfType<Element>().ToArray();
                foreach (var page in pages)
                {
                    if (page.Name != "div") Fail(page.Offset, "A TabView accepts only direct page div elements.");
                    if (page.StockTag is not null)
                        Fail(page.Offset, "A TabView page must be an ordinary div; place nested TabViews inside its body.");
                    if (!TryGetAttribute(page, "gubb-tab-title", out var title))
                        Fail(page.Offset, "A direct TabView page div requires a non-blank gubb-tab-title.");
                    if (string.IsNullOrWhiteSpace(title!.Value))
                        Fail(title.Offset, "A direct TabView page div requires a non-blank gubb-tab-title.");
                }
                if (HasAttribute(e, "selected-index") && selectedTabViewIndex >= pages.Length)
                    Fail(e.Attributes.GetValueOrDefault("selected-index")?.Offset ?? e.Offset, "selected-index must identify an existing TabView page.");
                tabViewTitles = pages.Select(page => GetAttribute(page, "gubb-tab-title").Value).ToArray();
            }
            decimal numericValue = 0m, numericMinimum = 0m, numericMaximum = 100m, numericIncrement = 1m;
            bool? numericIsEnabled = null, numericIsTabStop = null;
            bool? treeViewIsEnabled = null, treeViewIsTabStop = null;
            bool? progressIsEnabled = null, labelIsEnabled = null;
            if (tag == "progress") progressIsEnabled = ParseBooleanAttribute(e, "gubb-is-enabled");
            if (tag == "label") labelIsEnabled = ParseBooleanAttribute(e, "gubb-is-enabled");
            bool? ratingIsEnabled = isRating ? ParseBooleanAttribute(e, "is-enabled") : null;
            bool? ratingIsTabStop = isRating ? ParseBooleanAttribute(e, "is-tab-stop") : null;
            if (isNumericUpDown)
            {
                numericValue = ParseNumericAttribute(e, "value", 0m);
                numericMinimum = ParseNumericAttribute(e, "minimum", 0m);
                numericMaximum = ParseNumericAttribute(e, "maximum", 100m);
                numericIncrement = ParseNumericAttribute(e, "increment", 1m);
                numericIsEnabled = ParseBooleanAttribute(e, "is-enabled");
                numericIsTabStop = ParseBooleanAttribute(e, "is-tab-stop");
                if (numericMinimum > numericMaximum || numericValue < numericMinimum || numericValue > numericMaximum || numericIncrement <= 0)
                    Fail(e.Offset, "NumericUpDown bounds must be ordered, value must be in range, and increment must be positive.");
            }
            string? splitOrientation = null;
            string? splitCollapsedPane = null;
            double? splitPreferredFirstSize = null, splitFirstMinimum = null, splitSecondMinimum = null, splitDividerThickness = null;
            if (isSplitContainer)
            {
                if (TryGetAttribute(e, "orientation", out var orientationAttribute))
                {
                    splitOrientation = orientationAttribute.Value;
                    if (splitOrientation is not ("left-right" or "top-bottom"))
                        Fail(orientationAttribute.Offset, "orientation must be exactly \"left-right\" or \"top-bottom\".");
                }
                splitPreferredFirstSize = ParseSplitNumber(e, "preferred-first-size", positive: false);
                splitFirstMinimum = ParseSplitNumber(e, "first-pane-minimum", positive: false);
                splitSecondMinimum = ParseSplitNumber(e, "second-pane-minimum", positive: false);
                splitDividerThickness = ParseSplitNumber(e, "divider-thickness", positive: true);
                if (TryGetAttribute(e, "collapsed-pane", out var collapsedPaneAttribute))
                {
                    splitCollapsedPane = collapsedPaneAttribute.Value;
                    if (splitCollapsedPane is not ("none" or "first" or "second"))
                        Fail(collapsedPaneAttribute.Offset, "collapsed-pane must be exactly \"none\", \"first\", or \"second\".");
                }
                var directText = e.Content.OfType<TextPart>().Where(text => !IsHtmlWhitespaceOnly(text.Value)).ToArray();
                if (directText.Length != 0) Fail(directText[0].Offset, "A SplitContainer accepts only two direct div panes and ASCII formatting whitespace.");
                var panes = e.Content.OfType<Element>().ToArray();
                if (panes.Length != 2 || panes.Any(pane => pane.Name != "div" || pane.StockTag is not null))
                    Fail(e.Offset, "A SplitContainer requires exactly two direct ordinary div panes.");
            }
            if (isTreeView)
            {
                treeViewIsEnabled = ParseBooleanAttribute(e, "is-enabled");
                treeViewIsTabStop = ParseBooleanAttribute(e, "is-tab-stop");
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
                if (TryGetAttribute(e, "gubb-highlight", out var highlightAttribute) && highlightAttribute.Value is not ("csharp" or "html" or "css"))
                    Fail(highlightAttribute.Offset, "gubb-highlight must be exactly \"csharp\", \"html\", or \"css\".");
                if (TryGetAttribute(e, "gubb-highlight-palette", out var highlightPaletteAttribute))
                {
                    if (!HasAttribute(e, "gubb-highlight"))
                        Fail(highlightPaletteAttribute.Offset, "gubb-highlight-palette requires gubb-highlight.");
                    if (highlightPaletteAttribute.Value is not ("theme" or "light" or "dark"))
                        Fail(highlightPaletteAttribute.Offset, "gubb-highlight-palette must be exactly \"theme\", \"light\", or \"dark\".");
                }
            }
            if (kind == "textbox" && !passwordInput && !integerInput && !InputType(e).Equals("text", StringComparison.OrdinalIgnoreCase))
                Fail(e.Attributes["type"].Offset, "Only input type=text, type=password, type=number, type=range, type=button, type=checkbox, or type=radio is supported.");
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
            bool checkBoxThreeState = checkboxInput && ParseBooleanAttribute(e, "gubb-three-state") == true;
            bool checkBoxIndeterminate = checkboxInput && ParseBooleanAttribute(e, "gubb-indeterminate") == true;
            bool checkBoxSwitch = false;
            if (checkboxInput && TryGetAttribute(e, "gubb-appearance", out Attribute? checkBoxAppearanceAttribute))
            {
                if (checkBoxAppearanceAttribute.Value != "switch")
                    Fail(checkBoxAppearanceAttribute.Offset, "gubb-appearance must be exactly \"switch\" when used on a checkbox.");
                checkBoxSwitch = true;
            }
            if (checkBoxIndeterminate && !checkBoxThreeState)
                Fail(GetAttribute(e, "gubb-indeterminate").Offset, "gubb-indeterminate=true requires gubb-three-state=true.");
            if (checkBoxIndeterminate && isChecked)
                Fail(GetAttribute(e, "gubb-indeterminate").Offset, "An indeterminate checkbox cannot also use checked.");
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
            int ratingValue = 0, ratingMaximum = 5;
            bool hasRatingValue = false, hasRatingMaximum = false;
            if (isRating)
            {
                if (TryGetAttribute(e, "maximum", out var ratingMaximumAttribute))
                {
                    if (!int.TryParse(ratingMaximumAttribute.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out ratingMaximum) || ratingMaximum <= 0)
                        Fail(ratingMaximumAttribute.Offset, "Rating maximum must be a positive integral Int32 value.");
                    hasRatingMaximum = true;
                }
                if (TryGetAttribute(e, "value", out var ratingValueAttribute))
                {
                    if (!int.TryParse(ratingValueAttribute.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out ratingValue))
                        Fail(ratingValueAttribute.Offset, "Rating value must be an integral Int32 value.");
                    hasRatingValue = true;
                }
            }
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
            int rangeSliderMinimum = 0, rangeSliderMaximum = 100, rangeSliderLower = 0, rangeSliderUpper = 100;
            if (isRangeSlider)
            {
                int ReadRangeValue(string name, int fallback)
                {
                    if (!e.Attributes.TryGetValue(name, out var attribute)) return fallback;
                    if (!int.TryParse(attribute.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
                        Fail(attribute.Offset, $"{name} must be an integral Int32 value.");
                    return value;
                }
                rangeSliderMinimum = ReadRangeValue("minimum", 0);
                rangeSliderMaximum = ReadRangeValue("maximum", 100);
                rangeSliderLower = ReadRangeValue("lower-value", rangeSliderMinimum);
                rangeSliderUpper = ReadRangeValue("upper-value", rangeSliderMaximum);
                if (rangeSliderMinimum > rangeSliderMaximum)
                    Fail(e.Attributes.GetValueOrDefault("maximum")?.Offset ?? e.Offset,
                        "RangeSlider minimum must not exceed maximum.");
                if (rangeSliderLower > rangeSliderUpper)
                    Fail(e.Attributes.GetValueOrDefault("upper-value")?.Offset ?? e.Offset,
                        "RangeSlider lower value must not exceed upper value.");
                rangeSliderLower = Math.Clamp(rangeSliderLower, rangeSliderMinimum, rangeSliderMaximum);
                rangeSliderUpper = Math.Clamp(rangeSliderUpper, rangeSliderMinimum, rangeSliderMaximum);
            }
            int progressValue = 0;
            bool progressIndeterminate = false;
            if (tag == "progress")
            {
                if (e.Attributes.TryGetValue("value", out var valueAttribute))
                {
                    if (!int.TryParse(valueAttribute.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out progressValue))
                        throw Error(valueAttribute.Offset, "progress value must be an integral Int32 value.");
                }
                else progressIndeterminate = true;
                if (!e.Attributes.TryGetValue("max", out var maxAttribute)) throw Error(e.Offset, "progress requires max=\"100\".");
                if (maxAttribute.Value != "100") throw Error(maxAttribute.Offset, "progress requires max=\"100\".");
                if (e.Content.Any(contentPart => contentPart is TextPart or Element)) Fail(e.Offset, "progress cannot contain fallback content.");
            }
            DropDownOptionSource[]? dropDownOptions = null;
            string[]? comboBoxItems = null;
            string comboBoxText = "";
            bool comboBoxSuggestionsEnabled = false;
            if (isComboBox)
            {
                comboBoxItems = ParseComboBoxItems(e);
                comboBoxText = e.Attributes.GetValueOrDefault("text")?.Value ?? "";
                comboBoxSuggestionsEnabled = ParseBooleanAttribute(e, "suggestions") ?? false;
                if (!IsValidTextBoxText(comboBoxText)) Fail(e.Attributes.GetValueOrDefault("text")?.Offset ?? e.Offset, "text must be well-formed single-line text without control characters or Unicode line separators.");
            }
            if (tag == "select")
            {
                if (e.Attributes.ContainsKey("multiple")) Fail(e.Attributes["multiple"].Offset, "DropDownList does not support multiple selection.");
                if (e.Attributes.ContainsKey("size")) Fail(e.Attributes["size"].Offset, "DropDownList does not support listbox size.");
                if (e.Binding("items") is not null)
                    dropDownOptions = [];
                else
                    dropDownOptions = ParseDropDownOptions(e);
            }
            bool instanceBoundary = false;
            if (TryGetAttribute(e, "gubb-instance", out var boundaryAttribute))
            {
                if (tag != "div") Fail(boundaryAttribute.Offset, "gubb-instance is supported only on nested div elements.");
                if (boundaryAttribute.Value != "true") Fail(boundaryAttribute.Offset, "gubb-instance must be exactly \"true\".");
                if (depth == 0) Fail(boundaryAttribute.Offset, "The root div already establishes the UI instance scope.");
                instanceBoundary = true;
            }
            var scopeIds = instanceBoundary || inheritedIds is null ? new HashSet<string>(StringComparer.Ordinal) : inheritedIds;
            string? id = GetNullable(e, "id");
            bool anonymousLabel = kind == "label" && id is null;
            if (kind != "element" && !anonymousLabel && !isAnchorLink && string.IsNullOrWhiteSpace(id))
                Fail(e.Offset, $"<{tag}> requires an id.");
            if (id is not null && !scopeIds.Add(id)) Fail(e.Attributes["id"].Offset, $"Duplicate id '{id}' within this UI instance.");
            Element? buttonIconElement = null;
            string? buttonIconKey = null, buttonIconPayload = null, buttonIconCaption = null;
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
                    (buttonIconKey, buttonIconPayload) = ParseIconImage(buttonIconElement, "Button");
                    buttonIconCaption = ParseIconCaption(e, buttonIconElement, "Button");
                }
            }
            Element? labelIconElement = null;
            string? labelIconKey = null, labelIconPayload = null, labelIconCaption = null;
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
                    (labelIconKey, labelIconPayload) = ParseIconImage(labelIconElement, "Label");
                    labelIconCaption = ParseIconCaption(e, labelIconElement, "Label");
                    try { PlainLabelAdmission.ValidateText(labelIconCaption, "text"); }
                    catch (ArgumentException error) { FailAt(e, e.Offset, error.Message); }
                }
            }
            string? linkLabelText = null;
            string? linkIconKey = null, linkIconPayload = null;
            if (isLinkLabel)
            {
                if (isAnchorLink && e.Content.OfType<Element>().FirstOrDefault() is { Name: "img" } icon)
                {
                    (linkIconKey, linkIconPayload) = ParseIconImage(icon, "LinkLabel");
                    linkLabelText = ParseIconCaption(e, icon, "LinkLabel");
                }
                else
                {
                    if (e.Content.Any(part => part is not TextPart))
                        Fail(e.Offset, "A LinkLabel can contain decoded text only, except for an optional leading image on an anchor.");
                    linkLabelText = string.Concat(e.Content.Cast<TextPart>().Select(part => part.Value));
                }

                if (!LinkLabel.IsValidText(linkLabelText))
                    Fail(e.Offset, "LinkLabel text must be a single line without control characters and contain well-formed UTF-16.");
            }
            var classes = (GetNullable(e, "class") ?? "").Split([' ', '\t', '\r', '\n', '\f'], StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal).ToList();
            if (tag == "progress" && !classes.Contains("gubb-progress", StringComparer.Ordinal)) classes.Add("gubb-progress");
            if (rangeInput && !classes.Contains("gubb-slider", StringComparer.Ordinal)) classes.Add("gubb-slider");
            if (isRating && !classes.Contains("gubb-rating", StringComparer.Ordinal)) classes.Add("gubb-rating");
            if (isSplitButton && !classes.Contains("gubb-split-button", StringComparer.Ordinal)) classes.Add("gubb-split-button");
            if (isRangeSlider && !classes.Contains("gubb-slider", StringComparer.Ordinal)) classes.Add("gubb-slider");
            if (isRangeSlider && !classes.Contains("gubb-range-slider", StringComparer.Ordinal)) classes.Add("gubb-range-slider");
            if (isScrollBar && !classes.Contains("gubb-scrollbar", StringComparer.Ordinal)) classes.Add("gubb-scrollbar");
            if (classes.Any(token => token.Any(char.IsWhiteSpace))) Fail(e.Attributes["class"].Offset, "Class tokens cannot contain whitespace other than ASCII HTML separators.");
            int index = nodes.Count;
            nodes.Add(null!); // Reserve preorder index before recursively compiling children.
            nodeSourceOffsets.Add((e.Offset, activeSource, activeFile, activeIncludeSite));
            if (partialNodeSources is not null && e.PartialPlacement is { } placement)
                partialNodeSources.Add((index, e.Offset, activeFile, placement, e.IsHtmlPartialPlacementRoot));
            var properties = new List<CompiledPropertyValue>();
            if (e.RepeatedCard is { } card)
                properties.Add(new("card-resource", CompiledValue.From(card.ResourceName)));
            else if (e.CardChoices is not null)
                properties.Add(new("card-selector", CompiledValue.From(true)));
            var content = new List<CompiledContent>();
            var events = new List<CompiledEventBinding>();
            if (isComponent) properties.Add(new("component-key", CompiledValue.From(componentKeyValue)));
            if (componentParameters is { Count: > 0 })
            {
                try
                {
                    string values = CompiledComponentParameters.Serialize(componentParameters);
                    properties.Add(new("component-parameters", CompiledValue.From(values)));
                }
                catch (Exception error) when (error is ArgumentException or InvalidDataException)
                {
                    FailAtAttribute(e, componentAttribute!, error.Message);
                }
            }
            if (authoredAutofocus) properties.Add(new("autofocus", CompiledValue.From("autofocus")));
            if (authoredDefaultButton == true) properties.Add(new("default-button", CompiledValue.From(true)));
            if (authoredCancelButton == true) properties.Add(new("cancel-button", CompiledValue.From(true)));
            List<int>? eventOffsets = locations is null ? null : [];
            if (imagePayload is not null) properties.Add(new("png-base64", CompiledValue.From(imagePayload)));
            if (imageAlternativeText is not null) properties.Add(new("alt", CompiledValue.From(imageAlternativeText)));
            if (buttonIconKey is not null) properties.Add(new(buttonIconKey, CompiledValue.From(buttonIconPayload!)));
            if (labelIconKey is not null) properties.Add(new(labelIconKey, CompiledValue.From(labelIconPayload!)));
            if (isScrollPanel)
            {
                if (scrollPanelHeight is double viewportHeight)
                    properties.Add(new("viewport-height", CompiledValue.From(viewportHeight)));
                if (scrollPanelHorizontalScrollBar)
                    properties.Add(new("horizontal-scroll-bar", CompiledValue.From(true)));
            }
            if (isScrollBar)
            {
                properties.Add(new("viewport-id", CompiledValue.From(scrollBarTarget!)));
                properties.Add(new("orientation", CompiledValue.From(scrollBarOrientation!)));
            }
            if (isToolBar && toolBarOverflowEnabled is bool overflowEnabled)
                properties.Add(new("overflow-enabled", CompiledValue.From(overflowEnabled)));
            if (isFieldsetGroupBox && e.Legend is not null)
                properties.Add(new("caption", CompiledValue.From(fieldsetCaption!)));
            else if (isGroupBox && TryGetAttribute(e, "caption", out var captionAttribute))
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
                if (splitCollapsedPane is not null) properties.Add(new("collapsed-pane", CompiledValue.From(splitCollapsedPane)));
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
            if (checkBoxSwitch && checkBoxIndeterminate) properties.Add(new("check-mode", CompiledValue.From("switch-three-state-indeterminate")));
            else if (checkBoxSwitch && checkBoxThreeState) properties.Add(new("check-mode", CompiledValue.From("switch-three-state")));
            else if (checkBoxSwitch) properties.Add(new("check-mode", CompiledValue.From("switch")));
            else if (checkBoxIndeterminate) properties.Add(new("check-mode", CompiledValue.From("three-state-indeterminate")));
            else if (checkBoxThreeState) properties.Add(new("check-mode", CompiledValue.From("three-state")));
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
                if (HasAttribute(e, "selected-index"))
                    properties.Add(new("selected-index", CompiledValue.From((double)selectedTabViewIndex)));
                if (ParseBooleanAttribute(e, "show-close-buttons") is bool showCloseButtons)
                    properties.Add(new("show-close-buttons", CompiledValue.From(showCloseButtons)));
                if (ParseBooleanAttribute(e, "allow-reordering") is bool allowReordering)
                    properties.Add(new("allow-reordering", CompiledValue.From(allowReordering)));
            }
            if (dropDownOptions is not null)
                properties.Add(new("options", CompiledValue.From(JsonSerializer.Serialize(dropDownOptions.Select(option => new { text = option.RawText, value = option.Value, selected = option.Selected })))));
            if (comboBoxItems is not null)
            {
                string model = comboBoxSuggestionsEnabled
                    ? JsonSerializer.Serialize(new { items = comboBoxItems, text = comboBoxText, suggestionsEnabled = true })
                    : JsonSerializer.Serialize(new { items = comboBoxItems, text = comboBoxText });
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
                string model = FormControlModels.WriteListBoxModel(listBoxModel.items, listBoxModel.selectedIndex);
                if (System.Text.Encoding.UTF8.GetByteCount(model) > 1024 * 1024)
                    Fail(e.Offset, "ListBox model exceeds the compiled String byte limit.");
                properties.Add(new("model", CompiledValue.From(model)));
                if (TryGetAttribute(e, "item-template", out Attribute? templateKey))
                {
                    string key = templateAssets.TryGetValue(e, out var asset) ? asset.ResourceName : templateKey.Value;
                    properties.Add(new(templateAssets.ContainsKey(e) ? "item-template-resource" : "item-template", CompiledValue.From(key)));
                    properties.Add(new("item-text", CompiledValue.From(GetAttribute(e, "item-text").Value)));
                    if (ParseBooleanAttribute(e, "check-boxes") is bool checkBoxes)
                        properties.Add(new("check-boxes", CompiledValue.From(checkBoxes)));
                }
                if (ParseBooleanAttribute(e, "is-enabled") is bool listBoxIsEnabled)
                    properties.Add(new("is-enabled", CompiledValue.From(listBoxIsEnabled)));
                if (ParseBooleanAttribute(e, "is-tab-stop") is bool listBoxIsTabStop)
                    properties.Add(new("is-tab-stop", CompiledValue.From(listBoxIsTabStop)));
            }
            if (listViewModel is not null)
            {
                string model = listViewModel.ToCanonicalJson();
                if (System.Text.Encoding.UTF8.GetByteCount(model) > 1024 * 1024)
                    Fail(GetAttribute(e, "model").Offset, "ListView model exceeds the compiled String byte limit.");
                properties.Add(new("model", CompiledValue.From(model)));
                if (ParseBooleanAttribute(e, "is-enabled") is bool enabled)
                    properties.Add(new("is-enabled", CompiledValue.From(enabled)));
                if (ParseBooleanAttribute(e, "is-tab-stop") is bool tabStop)
                    properties.Add(new("is-tab-stop", CompiledValue.From(tabStop)));
            }
            if (progressIsEnabled is bool progressEnabled) properties.Add(new("is-enabled", CompiledValue.From(progressEnabled)));
            if (labelIsEnabled is bool authoredLabelEnabled) properties.Add(new("is-enabled", CompiledValue.From(authoredLabelEnabled)));
            if (templateTextFields.TryGetValue(e, out string? templateField))
                properties.Add(new("text-field", CompiledValue.From(templateField)));
            if (TryGetAttribute(e, "gubb-property-value", out Attribute? valueExport))
                properties.Add(new("component-property-value", CompiledValue.From(valueExport.Value)));
            if (TryGetAttribute(e, "gubb-property-placeholder", out Attribute? placeholderExport))
                properties.Add(new("component-property-placeholder", CompiledValue.From(placeholderExport.Value)));
            if (TryGetAttribute(e, "gubb-action-click", out Attribute? clickExport))
                properties.Add(new("component-action-click", CompiledValue.From(clickExport.Value)));
            if (HasAttribute(e, "gubb-src") && templateAssets.TryGetValue(e, out var detailAsset))
            {
                bool hasTextFields = detailAsset.Description.Nodes.Any(node => node.Properties.Any(property => property.Key == "text-field"));
                bool hasExports = detailAsset.Description.Nodes.Any(node => node.Properties.Any(property =>
                    property.Key is "component-property-value" or "component-property-placeholder" or "component-action-click"));
                if (hasExports)
                {
                    if (hasTextFields || e.Binding("item") is not null)
                        FailAtAttribute(e, GetAttribute(e, "gubb-src"), "A compiled item template cannot also export component properties or actions.");
                    properties.Add(new("component-resource", CompiledValue.From(detailAsset.ResourceName)));
                }
                else if (hasTextFields)
                    properties.Add(new("item-template-resource", CompiledValue.From(detailAsset.ResourceName)));
                else properties.Add(new("component-resource", CompiledValue.From(detailAsset.ResourceName)));
            }
            if (isLinkLabel)
            {
                properties.Add(new("text", CompiledValue.From(linkLabelText!)));
                if (linkIconKey is not null)
                    properties.Add(new(linkIconKey, CompiledValue.From(linkIconPayload!)));
            }
            if (isColourField && TryGetAttribute(e, "text", out var colourFieldTextAttribute))
            {
                if (!IsValidTextBoxText(colourFieldTextAttribute.Value))
                    Fail(colourFieldTextAttribute.Offset, "text must be well-formed single-line text without control characters or Unicode line separators.");
                properties.Add(new("text", CompiledValue.From(colourFieldTextAttribute.Value)));
            }
            if (timePrecision is not null) properties.Add(new("time-precision", CompiledValue.From(timePrecision)));
            if (selectedTime is not null) properties.Add(new("selected-time", CompiledValue.From(selectedTime)));
            if (pickerModeAttribute is not null) properties.Add(new("picker-mode", CompiledValue.From(pickerModeAttribute.Value)));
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
                if (TryGetAttribute(e, "gubb-highlight", out var highlightAttribute))
                {
                    properties.Add(new("highlight-language", CompiledValue.From(highlightAttribute.Value)));
                    if (TryGetAttribute(e, "gubb-highlight-palette", out var paletteAttribute))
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
            if (tag == "progress")
            {
                properties.Add(new("value", CompiledValue.From((double)progressValue)));
                if (progressIndeterminate) properties.Add(new("indeterminate", CompiledValue.From(true)));
            }
            if (rangeInput)
            {
                if (hasRangeMinimum) properties.Add(new("minimum", CompiledValue.From((double)rangeMinimum)));
                if (hasRangeMaximum) properties.Add(new("maximum", CompiledValue.From((double)rangeMaximum)));
                properties.Add(new("value", CompiledValue.From((double)rangeValue)));
            }
            if (isRating)
            {
                if (hasRatingMaximum) properties.Add(new("maximum", CompiledValue.From((double)ratingMaximum)));
                if (hasRatingValue) properties.Add(new("value", CompiledValue.From((double)ratingValue)));
                if (ratingIsEnabled is bool enabled) properties.Add(new("is-enabled", CompiledValue.From(enabled)));
                if (ratingIsTabStop is bool tabStop) properties.Add(new("is-tab-stop", CompiledValue.From(tabStop)));
            }
            if (isRangeSlider)
            {
                properties.Add(new("minimum", CompiledValue.From((double)rangeSliderMinimum)));
                properties.Add(new("maximum", CompiledValue.From((double)rangeSliderMaximum)));
                properties.Add(new("lower-value", CompiledValue.From((double)rangeSliderLower)));
                properties.Add(new("upper-value", CompiledValue.From((double)rangeSliderUpper)));
                if (ParseBooleanAttribute(e, "is-enabled") is bool enabled)
                    properties.Add(new("is-enabled", CompiledValue.From(enabled)));
                if (ParseBooleanAttribute(e, "is-tab-stop") is bool tabStop)
                    properties.Add(new("is-tab-stop", CompiledValue.From(tabStop)));
            }
            if (kind == "textbox")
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
            if (kind is "button" or "splitbutton" or "linklabel")
            {
                var clickAttribute = e.Attributes.GetValueOrDefault("on-click");
                if (isAnchorLink)
                {
                    events.Add(new("Click", anchorHandler!));
                    eventOffsets?.Add(anchorHref!.Offset);
                }
                else if (kind == "linklabel" || buttonInput)
                {
                    bool commandOwnsClick = buttonInput && clickAttribute is null &&
                        e.Binding("command") is not null;
                    if (!commandOwnsClick)
                    {
                        string handler = Required(e, "on-click");
                        events.Add(new("Click", handler));
                        eventOffsets?.Add(clickAttribute!.Offset);
                    }
                }
                else if (clickAttribute is not null)
                {
                    events.Add(new("Click", Required(e, "on-click")));
                    eventOffsets?.Add(clickAttribute.Offset);
                }
            }
            if ((kind is "textbox" or "textarea") && e.Attributes.TryGetValue("on-text-changed", out var textChangedAttribute))
            {
                if (string.IsNullOrWhiteSpace(textChangedAttribute.Value))
                    Fail(textChangedAttribute.Offset, "on-text-changed requires a non-blank handler key.");
                events.Add(new("TextChanged", textChangedAttribute.Value));
                eventOffsets?.Add(textChangedAttribute.Offset);
            }
            if (tag == "select" && e.Attributes.TryGetValue("on-selection-changed", out var selectionChangedAttribute))
            {
                if (string.IsNullOrWhiteSpace(selectionChangedAttribute.Value))
                    Fail(selectionChangedAttribute.Offset, "on-selection-changed requires a non-blank handler key.");
                events.Add(new("SelectionChanged", selectionChangedAttribute.Value));
                eventOffsets?.Add(selectionChangedAttribute.Offset);
            }
            if (isNumericUpDown && e.Attributes.TryGetValue("on-value-changed", out var numericValueChangedAttribute))
            {
                if (string.IsNullOrWhiteSpace(numericValueChangedAttribute.Value))
                    Fail(numericValueChangedAttribute.Offset, "on-value-changed requires a non-blank handler key.");
                events.Add(new("ValueChanged", numericValueChangedAttribute.Value));
                eventOffsets?.Add(numericValueChangedAttribute.Offset);
            }
            if (isRangeSlider && e.Attributes.TryGetValue("on-selection-changed", out var rangeSelectionChangedAttribute))
            {
                if (string.IsNullOrWhiteSpace(rangeSelectionChangedAttribute.Value))
                    Fail(rangeSelectionChangedAttribute.Offset, "on-selection-changed requires a non-blank handler key.");
                events.Add(new("SelectionChanged", rangeSelectionChangedAttribute.Value));
                eventOffsets?.Add(rangeSelectionChangedAttribute.Offset);
            }
            if (isComboBox && e.Attributes.TryGetValue("on-value-changed", out var comboBoxValueChangedAttribute))
            {
                if (string.IsNullOrWhiteSpace(comboBoxValueChangedAttribute.Value))
                    Fail(comboBoxValueChangedAttribute.Offset, "on-value-changed requires a non-blank handler key.");
                if (!CompiledUiCodec.IsRepresentableSymbolicHandlerKey(comboBoxValueChangedAttribute.Value))
                    Fail(comboBoxValueChangedAttribute.Offset, "on-value-changed requires a representable handler key.");
                events.Add(new("ValueChanged", comboBoxValueChangedAttribute.Value));
                eventOffsets?.Add(comboBoxValueChangedAttribute.Offset);
            }
            List<int>? inlineOffsets = null;
            List<CompiledStyleValue> inline = e.Attributes.TryGetValue("style", out var styleAttribute)
                ? css.ParseInlineDeclarations(styleAttribute.Value, styleAttribute.Offset, styleAttribute.RawValue.Length,
                    styleAttribute.StyleSourceOffsets, styleAttribute.Owner?.Text ?? activeSource,
                    styleAttribute.Owner?.File ?? activeFile, styleAttribute.Owner?.Identity ?? activeIdentity,
                    activeIncludeSite, out inlineOffsets)
                : [];
            if (e.PlacementTag is { } authoredName)
                draftProject?.PlacementTags.Add(index, authoredName);
            if (e.Wrapper is { } wrapperPlacement)
            {
                if (tabViewPage)
                    Fail(e.Offset, "A wrapper cannot be a direct TabView page.");

                FormWrapper wrapper = wrapperPlacement.Definition;
                var callerInlineIndexes = new List<int>();
                try
                {
                    wrapper.Place(index, depth, id, classes, inline, wrapperPlacement.Parameters, nodes, locations,
                        ReserveWrapperNode, childDepth => ElementChildren(e, "A wrapper placement")
                            .Select(child => CompiledContent.Child(MakeNode(child, childDepth, scopeIds))).ToArray(),
                        (before, after) =>
                        {
                            callerInlineIndexes.Add(after);
                            AddSourceLocation(CompiledSourceRecordKind.InlineDeclaration, index, after, inlineOffsets![before]);
                        },
                        body => draftProject?.WrapperBodies.Add(index,
                            new WrapperSource(body, wrapper.VisualClasses, callerInlineIndexes)));
                }
                catch (InvalidDataException error)
                {
                    Fail(e.Offset, error.Message);
                }

                if (locations is not null)
                    AddSourceLocation(CompiledSourceRecordKind.Node, index, 0, e.Offset);
                return index;

                int ReserveWrapperNode()
                {
                    int next = nodes.Count;
                    draftProject?.WrapperInteriors.Add(next);
                    nodes.Add(null!);
                    nodeSourceOffsets.Add((e.Offset, activeSource, activeFile, activeIncludeSite));
                    return next;
                }
            }

            if (isComponent)
            {
                foreach (Element child in ElementChildren(e, "A registered component"))
                    content.Add(CompiledContent.Child(MakeNode(child, depth + 1, scopeIds)));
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
            else if (isScrollBar || isPropertyGrid || isDataGrid || isRichTextView || isStatusBar || isDomainUpDown || isBarChart || isRating)
            {
                if (e.Content.Any(part => part is not TextPart text || !IsHtmlWhitespaceOnly(text.Value)))
                    Fail(e.Offset, isRating
                        ? "A Rating accepts only ASCII formatting whitespace and cannot contain comments or child elements."
                        : "A compiled leaf accepts only ASCII formatting whitespace and cannot contain comments or child elements.");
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
                    else if (part is Element child)
                        Fail(child.Offset, "A FileBrowser cannot contain authored child elements.");
                }
            }
            else if (isRangeSlider)
            {
                foreach (object part in e.Content)
                {
                    if (part is TextPart text && IsHtmlWhitespaceOnly(text.Value)) continue;
                    Fail(part is Element child ? child.Offset : e.Offset, "A RangeSlider cannot contain content.");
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
            else if (kind is "label" or "button" or "splitbutton")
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
            nodes[index] = new(kind, id, e.StockTag?.Name ?? tag, classes, properties, inline, content, events, instanceBoundary);
            if (isFileBrowser && ++fileBrowserCount == 2)
            {
                duplicateFileBrowserLocation = e.PartialPlacement is { } browserPlacement
                    ? (browserPlacement.CallerPath, source, browserPlacement.IncludeOffset, browserPlacement.IncludeSite)
                    : (activeFile, activeSource, e.Offset, activeIncludeSite);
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
            string? selected = treeView.Attributes.GetValueOrDefault("selected-node")?.Value;
            if (selected is not null && (!ValidTreeKey(selected) || !keys.Contains(selected)))
                Fail(GetAttribute(treeView, "selected-node").Offset, "selected-node must name an existing TreeView node key.");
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
                    if (entry.Name != "div" || entry.StockTag is not null)
                    {
                        Fail(entry.Offset, "A TreeView accepts only model div elements and ASCII formatting whitespace.");
                        continue;
                    }
                    if (level > 16) Fail(entry.Offset, "A TreeView model cannot exceed 16 levels.");
                    entryCount++;
                    if (entryCount > 256) Fail(entry.Offset, "A TreeView model cannot exceed 256 entries.");
                    foreach (var (attributeName, attribute) in entry.Attributes)
                        if (attributeName is not ("gubb-tree-node" or "gubb-text" or "gubb-expanded"))
                            Fail(attribute.Offset, $"Unsupported attribute '{attributeName}' on a TreeView model div.");
                    if (!TryGetAttribute(entry, "gubb-tree-node", out var keyAttribute))
                        Fail(entry.Offset, "A TreeView model div requires gubb-tree-node.");
                    var keySource = keyAttribute!;
                    string key = keySource.Value;
                    if (!ValidTreeKey(key)) Fail(keySource.Offset, "TreeView node keys must be non-blank, well-formed single-line text.");
                    if (!keys.Add(key)) Fail(keySource.Offset, $"Duplicate TreeView node key '{key}'.");
                    if (!TryGetAttribute(entry, "gubb-text", out var textAttribute))
                        Fail(entry.Offset, "A TreeView model div requires gubb-text.");
                    var captionSource = textAttribute!;
                    string caption = captionSource.Value;
                    if (!IsValidTextBoxText(caption)) Fail(captionSource.Offset, "TreeView node text must be well-formed single-line text without control characters or Unicode line separators.");
                    bool expanded = false;
                    if (TryGetAttribute(entry, "gubb-expanded", out var expandedAttribute))
                    {
                        var expandedSource = expandedAttribute!;
                        if (expandedSource.Value == "true") expanded = true;
                        else if (expandedSource.Value != "false") Fail(expandedSource.Offset, "gubb-expanded must be exactly \"true\" or \"false\".");
                    }
                    TreeViewNode[] children = ParseEntries(entry, level + 1);
                    entries.Add(new(key, caption, expanded, children));
                }
                return entries.ToArray();
            }
        }

        ListBoxModel ParseListBoxModel(Element listBox)
        {
            bool hasTemplate = HasAttribute(listBox, "item-template");
            if (hasTemplate)
            {
                Attribute key = GetAttribute(listBox, "item-template");
                Attribute field = GetAttribute(listBox, "item-text");
                if (!key.Value.EndsWith(".gubb", StringComparison.OrdinalIgnoreCase) && !CompiledComponentRegistration.IsValidKey(key.Value))
                    FailAtAttribute(listBox, key, "item-template must be a valid namespaced lowercase key or a relative .gubb filename.");
                if (!HtmlBindingPlan.IsIdentifier(field.Value))
                    FailAtAttribute(listBox, field, "item-text must be one field identifier.");
                if (TryGetAttribute(listBox, "selected-index", out Attribute? selected))
                    FailAtAttribute(listBox, selected, "A data-driven ListBox cannot declare an initial selected index.");
                if (listBox.Content.OfType<Element>().FirstOrDefault() is Element item)
                    Fail(item.Offset, "A data-driven ListBox cannot contain li seed items.");
                foreach (TextPart text in listBox.Content.OfType<TextPart>())
                    if (!IsHtmlWhitespaceOnly(text.Value))
                        Fail(text.Offset, "A data-driven ListBox accepts only ASCII formatting whitespace.");
                return new(Array.Empty<string>(), null);
            }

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
            if (TryGetAttribute(listBox, "selected-index", out var selectedAttribute))
            {
                string value = selectedAttribute.Value;
                int parsed = -1;
                if (value.Length == 0 || value.Any(character => character is < '0' or > '9') ||
                    !int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out parsed))
                    Fail(selectedAttribute.Offset, "selected-index must be a non-negative decimal Int32 value.");
                if (parsed >= items.Count)
                    Fail(selectedAttribute.Offset, "selected-index must identify an existing ListBox item.");
                selectedIndex = parsed;
            }
            return new(items.ToArray(), selectedIndex);
        }

        ListViewCompiledModel ParseListViewModel(Element listView)
        {
            if (!TryGetAttribute(listView, "model", out var modelAttribute))
                Fail(listView.Offset, "A ListView requires model JSON.");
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

        string Get(Element e, string key, string fallback) => e.Attributes.TryGetValue(key, out var item) ? item.Value : fallback;
        bool IsIntegerInput(Element element) =>
            element.Name == "input" && InputType(element).Equals("number", StringComparison.OrdinalIgnoreCase);

        string InputType(Element e) => Get(e, "type", "text");
        static bool TryGetAttribute(Element element, string name, [NotNullWhen(true)] out Attribute? attribute)
            => element.Attributes.TryGetValue(name, out attribute);

        bool HasAttribute(Element element, string name) => TryGetAttribute(element, name, out _);

        Attribute GetAttribute(Element element, string name) => TryGetAttribute(element, name, out Attribute? attribute)
            ? attribute!
            : throw new InvalidOperationException("Required parsed attribute is missing: " + name);

        string? GetNullable(Element element, string name) =>
            TryGetAttribute(element, name, out Attribute? attribute) ? attribute!.Value : null;
        string? GetRawNullable(Element e, string key) => e.Attributes.TryGetValue(key, out var item) ? item.RawValue : null;
        string Required(Element e, string key)
        {
            if (!e.Attributes.TryGetValue(key, out var item) || string.IsNullOrWhiteSpace(item.Value))
                throw Error(e.Offset, $"<{e.Name}> requires {key}='handler-key'.");
            return item.Value;
        }
        string ResolveAnchorHref(Element element, Attribute href)
        {
            string value = href.Value;
            if (value.StartsWith("#", StringComparison.Ordinal))
            {
                string target = value[1..];
                if (target.Length == 0 || target.Any(char.IsWhiteSpace) || target.Contains('#'))
                    FailAtAttribute(element, href, "A same-page href must name one non-blank element id.");
                fragmentLinks.Add((element, href, target));
                return value;
            }

            if (Uri.TryCreate(value, UriKind.Absolute, out Uri? external) &&
                external.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
                external.Host.Length != 0 && external.UserInfo.Length == 0)
                return value;

            int fragmentIndex = value.IndexOf('#');
            string page = fragmentIndex < 0 ? value : value[..fragmentIndex];
            string? fragment = fragmentIndex < 0 ? null : value[(fragmentIndex + 1)..];
            bool isSiblingForm = page.EndsWith(".html", StringComparison.OrdinalIgnoreCase) &&
                !page.Contains('/') && !page.Contains('\\') && !page.Contains(':') && !page.Contains('?');
            if (!isSiblingForm || fragment is not null &&
                (fragment.Length == 0 || fragment.Any(char.IsWhiteSpace) || fragment.Contains('#')))
                FailAtAttribute(element, href, "href must be a same-page #id, a declared sibling .html form with an optional #id, or an absolute HTTPS URL.");
            if (resolveForm is null)
                FailAtAttribute(element, href, "Relative form links require project compilation with a declared GubbStarterForm target.");
            try
            {
                string resourceName = resolveForm!(SourceFile(element), page);
                if (resourceName.Contains('#'))
                    FailAtAttribute(element, href, "Sibling form resource names cannot contain '#' because it marks the optional href fragment.");
                return "form:" + resourceName + (fragment is null ? string.Empty : "#" + fragment);
            }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException)
            {
                FailAtAttribute(element, href, error.Message);
                throw;
            }
        }

        (string Key, string Payload) ParseIconImage(Element icon, string displayName)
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
                Fail(icon.Offset, $"A {displayName} icon image requires a bounded PNG or SVG data URI or relative image path in src.");
            Attribute imageSource = source!;
            const string pngPrefix = "data:image/png;base64,";
            const string svgPrefix = "data:image/svg+xml;base64,";
            if (imageSource.Value.StartsWith(pngPrefix, StringComparison.Ordinal))
                return ("icon-png", ParsePngSource(icon, imageSource, $"{displayName} icon"));
            if (imageSource.Value.StartsWith(svgPrefix, StringComparison.Ordinal))
            {
                string payload = imageSource.Value[svgPrefix.Length..];
                ValidateSvgPayload(payload, imageSource.Offset + svgPrefix.Length, $"{displayName} icon");
                return ("icon-svg", payload);
            }
            string requested = imageSource.Value;
            bool isPng = requested.EndsWith(".png", StringComparison.OrdinalIgnoreCase);
            bool isSvg = requested.EndsWith(".svg", StringComparison.OrdinalIgnoreCase);
            if (imageSource.HasEntities || requested.Length == 0 || requested[0] == '/' || requested.Contains('\\') ||
                requested.Contains(':') || requested.Contains('?') || requested.Contains('#') ||
                requested.Split('/').Any(segment => segment.Length == 0) || !(isPng || isSvg))
                Fail(imageSource.Offset, $"{displayName} icon src must be a bounded PNG or SVG data URI or a relative .png or .svg path using forward slashes.");
            if (relativeCssSource is null || !relativeCssSource.ProjectRootMode)
                Fail(imageSource.Offset, $"{displayName} icon relative image paths require file-backed compilation with an explicit project root.");
            try
            {
                RelativeImageInput image = relativeCssSource!.ReadImageReference(SourceFile(icon), requested);
                return (image.Format == RelativeImageFormat.Svg ? "icon-svg" : "icon-png", image.Payload);
            }
            catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException)
            { FailAtAttribute(icon, imageSource, $"{displayName} icon image source is invalid: {error.Message}"); throw; }
        }

        void ValidateSvgPayload(string payload, int offset, string displayName)
        {
            if (!CanonicalSvgPayload.IsValid(payload))
                Fail(offset, $"A {displayName} SVG data URI must contain canonical padded base64 SVG data within the supported size.");
            try { _ = Gubb.Assets.SvgImage.LoadSvg(Convert.FromBase64String(payload)); }
            catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException)
            { Fail(offset, $"The {displayName} SVG is not supported: {error.Message}"); }
        }

        string ParsePngSource(Element element, Attribute source, string displayName)
        {
            const string prefix = "data:image/png;base64,";
            if (source.Value.StartsWith(prefix, StringComparison.Ordinal))
            {
                string payload = source.Value[prefix.Length..];
                if (!CanonicalPngPayload.IsValid(payload))
                    Fail(source.Offset + prefix.Length, displayName == "Image"
                        ? "Image src must contain a non-empty canonical padded base64 PNG within the supported size."
                        : $"A {displayName} src must contain canonical padded base64 PNG data within the supported size.");
                try { _ = CanonicalPngPayload.DecodeImage(payload); }
                catch (Exception error) when (error is InvalidDataException or ArgumentException or OverflowException or IOException or InvalidOperationException)
                { Fail(source.Offset, $"{(displayName == "Image" ? displayName : $"A {displayName}")} src is not a supported PNG: {error.Message}"); }
                return payload;
            }

            string requested = source.Value;
            if (source.HasEntities || requested.Length == 0 || requested[0] == '/' ||
                requested.Contains('\\') || requested.Contains(':') || requested.Contains('?') || requested.Contains('#') ||
                requested.Split('/').Any(segment => segment.Length == 0) || !requested.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                Fail(source.Offset, $"{displayName} src must be a bounded PNG data URI or a relative .png path using forward slashes.");
            if (relativeCssSource is null || !relativeCssSource.ProjectRootMode)
                Fail(source.Offset, $"{displayName} relative PNG paths require file-backed compilation with an explicit project root.");
            try { return relativeCssSource!.ReadImageReference(SourceFile(element), requested).Payload; }
            catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException)
            { FailAtAttribute(element, source, $"{displayName} PNG source is invalid: {error.Message}"); throw; }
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
        static bool EqualsAsciiIgnoreCase(string value, string keyword)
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
        void Fail(int offset, string message) => throw Error(offset, message);
        HtmlCompilationException Error(int offset, string message)
        {
            int mapped = Math.Clamp(offset, 0, activeSource.Length);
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
