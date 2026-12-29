using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Html;

namespace Gubb.Compilation;

/// <summary>A one-based source location in a form or reported input.</summary>
public sealed record FormSourceLocation(string File, int Line, int Column);

internal sealed record FormCardChoice(string ResourceName, FormSourceLocation Source);

/// <summary>Column and row-key members used by an external DataGrid binding.</summary>
public sealed record FormDataGridProjection(string ColumnsMember, string? RowKeyMember, string?[] ColumnBindings)
{
    /// <summary>Location of the member supplying the column list. Defaults to the items declaration.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FormSourceLocation? ColumnsSource { get; init; }

    /// <summary>Locations of individual overrides in column order. Omit when the compiler has no source map.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FormSourceLocation?[]? ColumnSources { get; init; }
}

/// <summary>Text, value or selector member used to project a DropDownList items binding.</summary>
public sealed record FormOptionProjection(string? TextMember, string? ValueMember, string? SelectorMember);

/// <summary>A binding from a compiled control slot to a model member.</summary>
public sealed record FormBinding(string TargetId, string Slot, string PropertyName, string Mode, FormSourceLocation Source)
{
    /// <summary>Column and row-key members used by a DataGrid items binding.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FormDataGridProjection? Grid { get; init; }
    /// <summary>Text, value or selector member used by a DropDownList items binding.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FormOptionProjection? Options { get; init; }
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal HtmlBindingPlan.IntegerBounds? Integer { get; init; }

    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal FormCardChoice[]? Choices { get; init; }
}

/// <summary>Bindings for a named model instance placed inside the root form.</summary>
public sealed record FormBindingPlacement(string InstanceId, string ModelMember, FormSourceLocation SelectorSource,
    string ModelType, FormSourceLocation ModelSource, IReadOnlyList<FormBinding> Declarations);

/// <summary>Root model and bindings reported by an external form compiler.</summary>
public sealed record FormBindings(string ModelType, FormSourceLocation Source, IReadOnlyList<FormBinding> Declarations)
{
    /// <summary>Bindings for named component instances within the root form.</summary>
    public IReadOnlyList<FormBindingPlacement> Placements { get; init; } = [];
    /// <summary>Generates the same attachment helper used by built-in form compilers.</summary>
    /// <exception cref="HtmlCompilationException">A binding declaration is invalid at its recorded source location.</exception>
    public string GenerateCSharp(CompiledUiDescription description, string bindingClass)
        => GenerateCSharpCore(description, bindingClass, null);

    /// <summary>Generates an attachment helper with source locations resolved under the form authoring root.</summary>
    /// <exception cref="HtmlCompilationException">A binding declaration is invalid at its recorded source location.</exception>
    public string GenerateCSharp(CompiledUiDescription description, string bindingClass, string sourceRoot)
        => GenerateCSharpCore(description, bindingClass, sourceRoot ?? throw new ArgumentNullException(nameof(sourceRoot)));

    private string GenerateCSharpCore(CompiledUiDescription description, string bindingClass, string? sourceRoot)
    {
        ArgumentNullException.ThrowIfNull(description);
        ArgumentNullException.ThrowIfNull(bindingClass);
        HtmlBindingPlan plan = new FormBuildResult([], this).ValidateAndCreateBindingPlan(description, sourceRoot)
            ?? throw new InvalidDataException("Binding data did not produce a binding plan.");
        return plan.GenerateCSharp(bindingClass);
    }
}

/// <summary>Compiler output metadata returned alongside the compiled form.</summary>
public sealed record FormBuildResult(IReadOnlyList<string> Inputs, FormBindings? Bindings = null)
{
    private const int MaximumBytes = 1_048_576;
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, MaxDepth = 16 };

    /// <summary>Writes this result as bounded camelCase JSON after validating reportable declarations against the compiled form.</summary>
    /// <exception cref="HtmlCompilationException">A binding declaration is invalid at its recorded source location.</exception>
    public void Write(Stream output, CompiledUiDescription description)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(description);
        _ = ValidateAndCreateBindingPlan(this, description, allowUnresolvedStandaloneResourceBindings: true);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(this, JsonOptions);
        if (bytes.Length > MaximumBytes) throw new InvalidDataException("Form build result exceeds the 1 MiB limit.");
        output.Write(bytes);
    }

    /// <summary>Writes this result after validating component property bindings against declarations supplied by the build.</summary>
    public void Write(Stream output, CompiledUiDescription description, GubbComponentDeclarations componentDeclarations)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(description);
        ArgumentNullException.ThrowIfNull(componentDeclarations);
        _ = ValidateAndCreateBindingPlan(this, description, componentDeclarations: componentDeclarations,
            allowUnresolvedStandaloneResourceBindings: true);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(this, JsonOptions);
        if (bytes.Length > MaximumBytes) throw new InvalidDataException("Form build result exceeds the 1 MiB limit.");
        output.Write(bytes);
    }

    /// <summary>Reads a bounded camelCase JSON result from the current stream position.</summary>
    public static FormBuildResult Read(Stream input)
    {
        ArgumentNullException.ThrowIfNull(input);
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[8192];
        int count;
        while ((count = input.Read(chunk, 0, chunk.Length)) != 0)
        {
            if (buffer.Length + count > MaximumBytes) throw new InvalidDataException("Form build result exceeds the 1 MiB limit.");
            buffer.Write(chunk, 0, count);
        }
        try
        {
            using JsonDocument document = JsonDocument.Parse(buffer.ToArray(), new JsonDocumentOptions { MaxDepth = 16 });
            ValidateShape(document.RootElement);
            return JsonSerializer.Deserialize<FormBuildResult>(buffer.ToArray(), JsonOptions)
                ?? throw new InvalidDataException("Form build result is empty.");
        }
        catch (JsonException error) { throw new InvalidDataException("Form build result is malformed.", error); }
    }

    /// <summary>Validates the compiled description and any reported input or binding metadata.</summary>
    /// <param name="description">The compiled form to validate against.</param>
    /// <exception cref="ArgumentNullException"><paramref name="description"/> is null.</exception>
    /// <exception cref="HtmlCompilationException">A binding declaration is invalid at its recorded source location.</exception>
    /// <exception cref="InvalidDataException">The compiled description or reported metadata is malformed.</exception>
    public void Validate(CompiledUiDescription description)
        => _ = ValidateAndCreateBindingPlan(this, description);

    /// <summary>Validates reported component property bindings against declarations supplied by the build.</summary>
    public void Validate(CompiledUiDescription description, GubbComponentDeclarations componentDeclarations)
    {
        ArgumentNullException.ThrowIfNull(componentDeclarations);
        _ = ValidateAndCreateBindingPlan(this, description, componentDeclarations: componentDeclarations);
    }

    internal HtmlBindingPlan? ValidateAndCreateBindingPlan(CompiledUiDescription description, string? sourceRoot = null,
        GubbComponentDeclarations? componentDeclarations = null,
        Func<string, CompiledUiDescription?>? resolveComponentResource = null)
        => ValidateAndCreateBindingPlan(this, description, sourceRoot, componentDeclarations, resolveComponentResource);

    private static HtmlBindingPlan? ValidateAndCreateBindingPlan(FormBuildResult result, CompiledUiDescription description,
        string? sourceRoot = null, GubbComponentDeclarations? componentDeclarations = null,
        Func<string, CompiledUiDescription?>? resolveComponentResource = null,
        bool allowUnresolvedStandaloneResourceBindings = false)
    {
        ArgumentNullException.ThrowIfNull(description);
        CompiledUiCodec.Write(Stream.Null, description);
        if (result is null) throw new InvalidDataException("Form build result is required.");
        if (result.Inputs is null) throw new InvalidDataException("Form build result inputs are required.");
        foreach (string path in result.Inputs)
            if (!IsRelativeFile(path)) throw new InvalidDataException("Reported form inputs must be non-empty relative paths under the project root.");
        if (result.Bindings is null)
        {
            if (resolveComponentResource is not null)
                ValidateRequiredTemplateActions(description, resolveComponentResource);
            return null;
        }

        return CreateBindingPlan(description, result.Bindings, sourceRoot, componentDeclarations,
            resolveComponentResource, allowUnresolvedStandaloneResourceBindings);
    }

    internal static HtmlBindingPlan CreateBindingPlan(CompiledUiDescription description, FormBindings bindings,
        string? sourceRoot = null, GubbComponentDeclarations? componentDeclarations = null,
        Func<string, CompiledUiDescription?>? resolveComponentResource = null,
        bool allowUnresolvedStandaloneResourceBindings = false,
        Func<string, HtmlBindingPlan.Card>? resolveCard = null, bool compiledCard = false)
    {
        ValidateLocation(bindings.Source);
        HtmlCompilationException Error(FormSourceLocation source, string message) =>
            new(ResolveSourceFile(source.File, sourceRoot), source.Line, source.Column, message);
        if (string.IsNullOrWhiteSpace(bindings.ModelType) || !HtmlBindingPlan.IsQualifiedType(bindings.ModelType))
            throw Error(bindings.Source, "A qualified C# model type is required.");
        if (description.RootNodeIndex < 0 || description.RootNodeIndex >= description.Nodes.Count)
            throw Error(bindings.Source, "The compiled form has no valid root node.");
        CompiledNodeDefinition root = description.Nodes[description.RootNodeIndex];
        if (string.IsNullOrWhiteSpace(root.Id)) throw Error(bindings.Source, "A form with bindings must have a named root.");
        var suppliedComponentSlots = new Dictionary<int, HashSet<string>>();
        var componentHostSources = new Dictionary<int, FormSourceLocation>();

        void RecordComponentHostSources(IEnumerable<(int Index, CompiledNodeDefinition Node)> scopeNodes,
            FormSourceLocation source)
        {
            foreach ((int index, CompiledNodeDefinition node) in scopeNodes)
                if (node.Properties.Any(property => property.Key == "component-resource"))
                    componentHostSources[index] = source;
        }

        var nodes = new List<(int Index, CompiledNodeDefinition Node)>();
        var reachableInstances = new List<(int Index, CompiledNodeDefinition Node)>();
        var pending = new Stack<int>();
        pending.Push(description.RootNodeIndex);
        while (pending.TryPop(out int index))
        {
            CompiledNodeDefinition node = description.Nodes[index];
            if (nodes.Count != 0 && node.IsInstanceBoundary)
            {
                reachableInstances.Add((index, node));
                continue;
            }
            nodes.Add((index, node));
            foreach (CompiledContent content in node.Content)
                if (content is CompiledContent.Node child && child.Index >= 0 && child.Index < description.Nodes.Count) pending.Push(child.Index);
        }
        RecordComponentHostSources(nodes, bindings.Source);
        var partials = new List<HtmlBindingPlan.Partial>();
        var placementIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (FormBindingPlacement placement in bindings.Placements ?? throw new InvalidDataException("Binding placements are required."))
        {
            if (placement is null) throw new InvalidDataException("Binding placements cannot be null.");
            ValidateLocation(placement.SelectorSource);
            ValidateLocation(placement.ModelSource);
            if (string.IsNullOrEmpty(placement.InstanceId) || !HtmlBindingPlan.IsIdentifier(placement.InstanceId) || !placementIds.Add(placement.InstanceId))
                throw Error(placement.SelectorSource, "A binding placement must name one unique component instance.");
            if (string.IsNullOrEmpty(placement.ModelMember) || !HtmlBindingPlan.IsIdentifier(placement.ModelMember)) throw Error(placement.SelectorSource, "A binding placement must name one parent model property.");
            if (string.IsNullOrEmpty(placement.ModelType) || !HtmlBindingPlan.IsQualifiedType(placement.ModelType)) throw Error(placement.ModelSource, "A qualified C# model type is required.");
            (int Index, CompiledNodeDefinition Node)[] reachableMatches = reachableInstances.Where(item => item.Node.Id == placement.InstanceId).ToArray();
            int globalMatches = description.Nodes.Count(node =>
                node.Id == placement.InstanceId && (node == description.Nodes[description.RootNodeIndex] || node.IsInstanceBoundary));
            if (reachableMatches.Length != 1 || globalMatches != 1)
                throw Error(placement.SelectorSource, $"Binding placement instance '{placement.InstanceId}' is absent or ambiguous.");
            var scopedNodes = new List<(int Index, CompiledNodeDefinition Node)>();
            var scopedPending = new Stack<int>();
            int instanceIndex = reachableMatches[0].Index;
            scopedPending.Push(instanceIndex);
            while (scopedPending.TryPop(out int scopedIndex))
            {
                CompiledNodeDefinition scopedNode = description.Nodes[scopedIndex];
                if (scopedIndex != instanceIndex && scopedNode.IsInstanceBoundary) continue;
                scopedNodes.Add((scopedIndex, scopedNode));
                foreach (CompiledContent content in scopedNode.Content)
                    if (content is CompiledContent.Node child && child.Index >= 0 && child.Index < description.Nodes.Count) scopedPending.Push(child.Index);
            }
            RecordComponentHostSources(scopedNodes, placement.SelectorSource);
            List<HtmlBindingPlan.Declaration> placementDeclarations = CheckDeclarations(placement.Declarations, scopedNodes, Error,
                sourceRoot, "placement instance '" + placement.InstanceId + "'", componentDeclarations, resolveComponentResource,
                allowUnresolvedStandaloneResourceBindings, suppliedComponentSlots, resolveCard, compiledCard);
            partials.Add(new HtmlBindingPlan.Partial(placement.InstanceId, placement.ModelMember, placement.ModelType,
                ResolveSourceFile(placement.ModelSource.File, sourceRoot), placement.ModelSource.Line, placement.ModelSource.Column,
                ResolveSourceFile(placement.SelectorSource.File, sourceRoot), placement.SelectorSource.Line, placement.SelectorSource.Column,
                placementDeclarations));
        }
        var rootDeclarations = CheckDeclarations(bindings.Declarations, nodes, Error, sourceRoot, "form root scope", componentDeclarations,
            resolveComponentResource, allowUnresolvedStandaloneResourceBindings, suppliedComponentSlots, resolveCard, compiledCard);
        if (resolveComponentResource is not null)
            ValidateRequiredTemplateActions(description, resolveComponentResource, suppliedComponentSlots,
                (hostIndex, message) => Error(componentHostSources.TryGetValue(hostIndex, out FormSourceLocation? source)
                    ? source
                    : bindings.Source, message));
        return new HtmlBindingPlan(root.Id, bindings.ModelType, ResolveSourceFile(bindings.Source.File, sourceRoot), bindings.Source.Line,
            bindings.Source.Column, rootDeclarations, partials);
    }

    private static List<HtmlBindingPlan.Declaration> CheckDeclarations(IReadOnlyList<FormBinding> sourceDeclarations,
        IReadOnlyList<(int Index, CompiledNodeDefinition Node)> nodes,
        Func<FormSourceLocation, string, HtmlCompilationException> error,
        string? sourceRoot, string scope, GubbComponentDeclarations? componentDeclarations,
        Func<string, CompiledUiDescription?>? resolveComponentResource,
        bool allowUnresolvedStandaloneResourceBindings, Dictionary<int, HashSet<string>> suppliedComponentSlots,
        Func<string, HtmlBindingPlan.Card>? resolveCard, bool compiledCard)
    {
        var declarations = new List<HtmlBindingPlan.Declaration>();
        var used = new HashSet<string>(StringComparer.Ordinal);
        var itemsBindings = new Dictionary<string, FormBinding>();
        var selectionBindings = new Dictionary<string, FormBinding>();
        var usedComponentProperties = new HashSet<string>(StringComparer.Ordinal);

        void RecordSuppliedSlot(int nodeIndex, string slot)
        {
            if (!suppliedComponentSlots.TryGetValue(nodeIndex, out HashSet<string>? slots))
                suppliedComponentSlots.Add(nodeIndex, slots = new HashSet<string>(StringComparer.Ordinal));

            slots.Add(slot);
        }

        FormSourceLocation? ResolveLocation(FormSourceLocation? location)
        {
            if (location is null) return null;
            ValidateLocation(location);
            return location with { File = ResolveSourceFile(location.File, sourceRoot) };
        }

        foreach (FormBinding declaration in sourceDeclarations ?? throw new InvalidDataException("Binding declarations are required."))
        {
            if (declaration is null) throw new InvalidDataException("Binding declarations cannot be null.");
            ValidateLocation(declaration.Source);
            if (string.IsNullOrWhiteSpace(declaration.TargetId)) throw error(declaration.Source, "A binding target id is required.");
            if (string.IsNullOrWhiteSpace(declaration.Slot))
                throw error(declaration.Source, "A binding requires a slot.");
            bool hostVisibility = compiledCard && declaration.Slot == CardBuildData.HostVisibilitySlot;
            string slot = hostVisibility ? "visible" : HtmlBindingPlan.CanonicalBindingSlot(declaration.Slot);
            if (declaration.Mode is not ("one-way" or "two-way" or "default")) throw error(declaration.Source, "Binding mode must be 'one-way', 'two-way' or 'default'.");
            var matches = nodes.Where(item => string.Equals(item.Node.Id, declaration.TargetId, StringComparison.Ordinal)).ToArray();
            if (matches.Length != 1) throw error(declaration.Source, $"Binding target '{declaration.TargetId}' is absent or ambiguous in the {scope}.");
            (int nodeIndex, CompiledNodeDefinition target) = matches[0];
            if (string.IsNullOrEmpty(declaration.PropertyName) || !HtmlBindingPlan.IsBindingOperand(target.Kind, slot, declaration.PropertyName))
                throw error(declaration.Source, "A binding must name one C# property.");
            if (declaration.Grid is not null && declaration.Options is not null)
                throw error(declaration.Source, "A binding cannot contain both DataGrid and DropDownList projection metadata.");
            if (declaration.Options is not null && (target.Kind != "select" || slot != "items"))
                throw error(declaration.Source, "DropDownList projection metadata is only valid on a DropDownList items binding.");
            if (declaration.Grid is not null && (target.Kind != "datagrid" || slot != "items"))
                throw error(declaration.Source, "DataGrid projection metadata is only valid on a DataGrid items binding.");
            string occupiedSlot = target.Kind == "image" && slot == "source-path" ? "source" : slot;
            if (!used.Add(declaration.TargetId + "\0" + occupiedSlot))
                throw error(declaration.Source, "A binding target slot is declared more than once.");

            if (slot == "items" && target.Kind is "select" or "datagrid")
                itemsBindings.Add(declaration.TargetId, declaration);
            bool isSelection = (target.Kind, slot) is ("select", "selected-item" or "selected-value")
                or ("datagrid", "selected-item" or "selected-row-key");
            if (isSelection && !selectionBindings.TryAdd(declaration.TargetId, declaration))
                throw error(declaration.Source, "A control may bind only one selection slot.");

            if (target.Kind == "select" && slot == "items")
            {
                FormOptionProjection options = declaration.Options
                    ?? throw error(declaration.Source, "A DropDownList items binding requires option projection metadata.");
                bool byMembers = options.TextMember is not null && options.SelectorMember is null;
                bool bySelector = options is { SelectorMember: not null, TextMember: null, ValueMember: null };
                if (!byMembers && !bySelector)
                    throw error(declaration.Source, "A DropDownList projection requires text with optional value, or only a selector.");
                if (options.TextMember is { } text && !HtmlBindingPlan.IsIdentifier(text) ||
                    options.ValueMember is { } value && !HtmlBindingPlan.IsIdentifier(value) ||
                    options.SelectorMember is { } selector && !HtmlBindingPlan.IsIdentifier(selector))
                    throw error(declaration.Source, "DropDownList projection members must be valid C# members.");

                CompiledPropertyValue? initial = target.Properties.SingleOrDefault(property => property.Key == "options");
                if (initial?.Value.Value is not string json)
                    throw error(declaration.Source, "A DropDownList items binding requires compiled options.");
                using JsonDocument document = JsonDocument.Parse(json);
                if (document.RootElement.ValueKind != JsonValueKind.Array || document.RootElement.GetArrayLength() != 0)
                    throw error(declaration.Source, "A DropDownList with bound items requires an empty initial options array.");
            }
            FormDataGridProjection? projection = declaration.Grid;
            if (target.Kind == "datagrid" && slot == "items")
            {
                FormDataGridProjection grid = projection
                    ?? throw error(declaration.Source, "A DataGrid items binding requires column and row-key metadata.");
                if (grid.ColumnsMember is null || !HtmlBindingPlan.IsIdentifier(grid.ColumnsMember) ||
                    grid.RowKeyMember is not null && !HtmlBindingPlan.IsIdentifier(grid.RowKeyMember) ||
                    grid.ColumnBindings is null || grid.ColumnBindings.Any(member => member is not null && !HtmlBindingPlan.IsIdentifier(member)))
                    throw error(declaration.Source, "A DataGrid projection must name valid C# members.");
                CompiledPropertyValue? modelProperty = target.Properties.SingleOrDefault(property => property.Key == "model");
                if (modelProperty?.Value.Value is not string modelJson)
                    throw error(declaration.Source, "A DataGrid items binding requires compiled column definitions.");
                DataGridCompiledModel model = DataGridCompiledModel.Parse(modelJson);
                if (model.Rows.Length != 0 || model.Columns.Length != grid.ColumnBindings.Length)
                    throw error(declaration.Source, "DataGrid projection column count must match the compiled empty grid.");
                if (grid.ColumnSources is { } sources && sources.Length != grid.ColumnBindings.Length)
                    throw error(declaration.Source, "DataGrid source locations must match the number of columns.");
                projection = grid with
                {
                    ColumnsSource = ResolveLocation(grid.ColumnsSource),
                    ColumnSources = grid.ColumnSources?.Select(ResolveLocation).ToArray()
                };
            }
            if (declaration.Choices is { } choices)
            {
                if (resolveCard is null || choices.Length == 0 || slot != "items" || declaration.Mode != "one-way" ||
                    declaration.Integer is not null || !target.Properties.Any(item => item.Key == "card-selector"))
                    throw error(declaration.Source, "Card choices require a repeated panel with one-way items.");

                var cards = new List<HtmlBindingPlan.CardChoice>();
                var models = new HashSet<string>(StringComparer.Ordinal);
                foreach (var choice in choices)
                {
                    if (choice is null || string.IsNullOrWhiteSpace(choice.ResourceName))
                        throw error(declaration.Source, "A card choice needs a resource name.");
                    ValidateLocation(choice.Source);
                    var card = resolveCard(choice.ResourceName);
                    if (!models.Add(card.ModelName))
                        throw error(choice.Source, $"A card for model '{card.ModelType}' is already declared.");
                    cards.Add(new(card, choice.Source with { File = ResolveSourceFile(choice.Source.File, sourceRoot) }));
                }

                declarations.Add(new(declaration.TargetId, "repeat", declaration.PropertyName, "one-way",
                    ResolveSourceFile(declaration.Source.File, sourceRoot), declaration.Source.Line, declaration.Source.Column,
                    Choices: cards));
                continue;
            }
            if (slot == "items" && target.Kind == "element" &&
                target.Properties.FirstOrDefault(item => item.Key == "card-resource")?.Value.Value is string resource)
            {
                if (resolveCard is null || declaration.Mode != "one-way" || declaration.Integer is not null)
                    throw error(declaration.Source, "A repeat needs one-way items and a compiled card on the panel.");
                declarations.Add(new(declaration.TargetId, "repeat", declaration.PropertyName, "one-way",
                    ResolveSourceFile(declaration.Source.File, sourceRoot), declaration.Source.Line, declaration.Source.Column,
                    RepeatedCard: resolveCard(resource)));
                continue;
            }
            if (declaration.Integer is { } range)
            {
                if (slot != "value" || target.Kind != "textbox" || range.Minimum > range.Maximum ||
                    target.Properties.Any(property => property.Key is "max-length" or "is-password" ||
                        property.Key == "text" && property.Value.Value is not ""))
                    throw error(declaration.Source, "Invalid integer binding or bounds for this TextBox.");
            }
            if (slot.StartsWith("class.", StringComparison.Ordinal))
            {
                string token = slot["class.".Length..];
                if (declaration.Mode != "one-way")
                    throw error(declaration.Source, "A class binding must be one-way.");
                if (HtmlBindingPlan.ClassBindingError(token, string.Join(" ", target.Classes)) is { } problem)
                    throw error(declaration.Source, problem);
                declarations.Add(new(declaration.TargetId, "class", declaration.PropertyName, "one-way",
                    ResolveSourceFile(declaration.Source.File, sourceRoot), declaration.Source.Line, declaration.Source.Column,
                    ClassToken: token));
                continue;
            }
            string resolvedMode = declaration.Mode;
            CompiledPropertyValue? resourceProperty = target.Properties.SingleOrDefault(property => property.Key == "component-resource");
            bool hostProperty = hostVisibility || slot == "enabled";
            if (!hostProperty && resourceProperty?.Value.Value is string resourceName)
            {
                if (resolveComponentResource is null && (slot != "visible" || declaration.Mode != "one-way"))
                {
                    if (!allowUnresolvedStandaloneResourceBindings)
                        throw error(declaration.Source, "Binding a standalone compiled component requires the build-time component resource resolver.");
                    if (!HtmlBindingPlan.IsTemplateBindingSlot(slot))
                        throw error(declaration.Source, "A standalone component binding slot must be a lowercase kebab-case name.");
                    continue;
                }
                if (resolveComponentResource is not null)
                {
                    CompiledUiDescription component = resolveComponentResource(resourceName)
                        ?? throw error(declaration.Source, $"Compiled component resource '{resourceName}' is unavailable.");
                    if (HtmlBindingPlan.TryResolveTemplateExport(component, slot,
                        out HtmlBindingPlan.TemplateExport? export, out string? exportError))
                    {
                        if (!HtmlBindingPlan.TryResolveTemplateBindingMode(export!, declaration.Mode, out string mode, out string? modeError))
                            throw error(declaration.Source, modeError!);
                        declarations.Add(new HtmlBindingPlan.Declaration(declaration.TargetId, export!.TargetKind, declaration.PropertyName,
                            mode, ResolveSourceFile(declaration.Source.File, sourceRoot), declaration.Source.Line, declaration.Source.Column,
                            Export: export));
                        RecordSuppliedSlot(nodeIndex, slot);
                        continue;
                    }
                    if (slot != "visible")
                        throw error(declaration.Source, $"Compiled component resource '{resourceName}': {exportError}");

                    // Without an export named Visible the binding controls the host itself.
                    if (resolvedMode == "default")
                        resolvedMode = "one-way";
                }
            }
            if (resolvedMode == "default")
                throw error(declaration.Source, "Mode 'default' is only valid for a binding to a compiled component resource.");
            string kind = target.Kind;
            if (!hostProperty && kind == "component")
            {
                if (componentDeclarations is null)
                    throw error(declaration.Source, "Library component property bindings require component declarations.");
                CompiledPropertyValue? keyProperty = target.Properties.SingleOrDefault(property => property.Key == "component-key");
                if (keyProperty?.Value.Value is not string key)
                    throw error(declaration.Source, $"Component target '{declaration.TargetId}' has no valid component key.");
                GubbComponentDeclaration? component = componentDeclarations.Components.SingleOrDefault(candidate =>
                    StringComparer.Ordinal.Equals(candidate.Key, key));
                if (component is null)
                    throw error(declaration.Source, $"No component declaration matches the compiled key '{key}'.");
                if (HtmlBindingPlan.TryResolveComponentBinding(component, slot, declaration.Mode,
                    out GubbBindableProperty? bindable, out string componentMode, out string? modeError))
                {
                    if (!usedComponentProperties.Add(declaration.TargetId + "\0" + bindable!.Name))
                        throw error(declaration.Source, $"Component property '{bindable.Name}' is bound more than once through different aliases.");
                    declarations.Add(new HtmlBindingPlan.Declaration(declaration.TargetId, "component-property", declaration.PropertyName,
                        componentMode, ResolveSourceFile(declaration.Source.File, sourceRoot), declaration.Source.Line, declaration.Source.Column,
                        ComponentPropertyName: bindable!.Name, ComponentTypeName: component.TypeName,
                        ComponentDescriptorName: bindable.PropertyDescriptorName));
                    continue;
                }
                if (slot != "visible") throw error(declaration.Source, modeError!);
            }
            bool bindsElementVisibility = slot == "visible" && (kind == "component" || resourceProperty is not null);
            bool bindsElementProperty = kind == "component" && slot == "enabled";
            string bindingKind = bindsElementProperty || bindsElementVisibility ? "element" : kind;
            if (!HtmlBindingPlan.TryResolveTargetKind(slot, bindingKind, resolvedMode, out string targetKind))
                throw error(declaration.Source, $"Binding slot '{slot}' is not supported for control kind '{kind}' and mode '{declaration.Mode}'.");
            if (targetKind is "listbox-items" or "listbox-selection" or "template-item")
                throw error(declaration.Source, "Compiled template bindings require template field metadata from the built-in HTML compiler.");
            if (targetKind is "image-source" or "image-path" &&
                target.Properties.Any(static property => property.Key == "png-base64"))
                throw error(declaration.Source, "An Image with a fixed source cannot also bind its source.");
            if (declaration.Integer is not null)
                targetKind = "integer";
            if (targetKind == "button-command" && target.Events.Any(static binding => binding.EventKey == "Click"))
                throw error(declaration.Source, "A Button cannot declare both a Click handler and a bound command.");
            if (targetKind == "label" && target.Content.Any(content => content is CompiledContent.Node))
                throw error(declaration.Source, "A bound label cannot contain child-node content.");
            declarations.Add(new HtmlBindingPlan.Declaration(declaration.TargetId, targetKind, declaration.PropertyName,
                resolvedMode, ResolveSourceFile(declaration.Source.File, sourceRoot), declaration.Source.Line,
                declaration.Source.Column, Options: declaration.Options, Grid: projection, Integer: declaration.Integer));
        }
        foreach (var selectionEntry in selectionBindings)
        {
            string targetId = selectionEntry.Key;
            FormBinding selection = selectionEntry.Value;
            if (!itemsBindings.TryGetValue(targetId, out FormBinding? items))
                throw error(selection.Source, $"Control '{targetId}' selection bindings require one items binding in the same scope.");
            if (selection.Slot == "selected-row-key" && items.Grid?.RowKeyMember is null)
                throw error(selection.Source, $"DataGrid '{targetId}' selected-row-key requires a row-key member on its items binding.");
        }
        foreach (var (_, node) in nodes)
        {
            if (node.Properties.Any(property => property.Key is "card-resource" or "card-selector") &&
                !used.Contains(node.Id + "\0items"))
                throw new InvalidDataException($"Panel '{node.Id}' has a compiled card without an items binding.");
        }
        return declarations;
    }

    private static void ValidateRequiredTemplateActions(CompiledUiDescription description,
        Func<string, CompiledUiDescription?> resolveComponentResource,
        IReadOnlyDictionary<int, HashSet<string>>? suppliedComponentSlots = null,
        Func<int, string, Exception>? createError = null)
    {
        Exception Error(int hostIndex, string message) => createError?.Invoke(hostIndex, message) ?? new InvalidDataException(message);

        var noSuppliedSlots = new HashSet<string>(StringComparer.Ordinal);
        for (int hostIndex = 0; hostIndex < description.Nodes.Count; hostIndex++)
        {
            CompiledNodeDefinition host = description.Nodes[hostIndex];
            if (host.Properties.SingleOrDefault(property => property.Key == "component-resource")?.Value.Value is not string resourceName)
                continue;
            CompiledUiDescription component = resolveComponentResource(resourceName)
                ?? throw Error(hostIndex, $"Compiled component resource '{resourceName}' is unavailable.");
            if (!HtmlBindingPlan.TryValidateTemplateExportNames(component, out string? exportError))
                throw Error(hostIndex, $"Compiled component resource '{resourceName}': {exportError}");
            IReadOnlySet<string> providedSlots = suppliedComponentSlots is not null &&
                suppliedComponentSlots.TryGetValue(hostIndex, out HashSet<string>? slots)
                    ? slots
                    : noSuppliedSlots;
            foreach (string actionSlot in HtmlBindingPlan.MissingTemplateActionSlots(component,
                providedSlots))
            {
                string message = $"Compiled component action requires binding slot '{actionSlot}' on target '{host.Id}'.";
                throw Error(hostIndex, message);
            }
        }
    }

    private static string ResolveSourceFile(string file, string? sourceRoot) => sourceRoot is null
        ? file
        : Path.GetFullPath(Path.Combine(sourceRoot, file.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar)));

    private static void ValidateLocation(FormSourceLocation location)
    {
        if (location is null || !IsRelativeFile(location.File) || location.Line < 1 || location.Column < 1)
            throw new InvalidDataException("Source locations require a relative file and positive one-based line and column.");
    }

    private static bool IsRelativeFile(string? file)
    {
        if (string.IsNullOrWhiteSpace(file)) return false;
        string normalised = file.Replace('\\', '/');
        if (Path.IsPathRooted(normalised) || normalised.StartsWith('/') ||
            normalised.Split('/')[0].Contains(':', StringComparison.Ordinal)) return false;
        return !normalised.Split('/').Any(part => part is "" or "." or "..");
    }

    private static void ValidateShape(JsonElement root)
    {
        CheckObject(root, ["inputs"], ["bindings"]);
        if (!root.TryGetProperty("inputs", out JsonElement inputs) || inputs.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Form build result inputs are required.");
        foreach (JsonElement input in inputs.EnumerateArray())
            if (input.ValueKind != JsonValueKind.String) throw new InvalidDataException("Form build result inputs must be strings.");
        if (root.TryGetProperty("bindings", out JsonElement bindings) && bindings.ValueKind != JsonValueKind.Null)
        {
            CheckObject(bindings, ["modelType", "source", "declarations"], ["placements"]);
            CheckString(bindings, "modelType");
            CheckLocation(bindings.GetProperty("source"));
            JsonElement declarations = bindings.GetProperty("declarations");
            if (declarations.ValueKind != JsonValueKind.Array) throw new InvalidDataException("Binding declarations must be an array.");
            CheckDeclarationsShape(declarations);
            if (bindings.TryGetProperty("placements", out JsonElement placements)) CheckPlacements(placements);
        }
    }

    private static void CheckDeclarationsShape(JsonElement declarations)
    {
        if (declarations.ValueKind != JsonValueKind.Array) throw new InvalidDataException("Binding declarations must be an array.");
        foreach (JsonElement declaration in declarations.EnumerateArray())
        {
            CheckObject(declaration, ["targetId", "slot", "propertyName", "mode", "source"], ["grid", "options"]);
            foreach (string name in new[] { "targetId", "slot", "propertyName", "mode" }) CheckString(declaration, name);
            CheckLocation(declaration.GetProperty("source"));
            if (declaration.TryGetProperty("grid", out JsonElement grid))
                CheckGridProjection(grid);
            if (declaration.TryGetProperty("options", out JsonElement options))
                CheckOptionProjection(options);
        }
    }

    private static void CheckOptionProjection(JsonElement options)
    {
        CheckObject(options, [], ["textMember", "valueMember", "selectorMember"]);
        foreach (string name in new[] { "textMember", "valueMember", "selectorMember" })
            if (options.TryGetProperty(name, out JsonElement member) && member.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
                throw new InvalidDataException("DropDownList projection members must be strings or null.");
    }

    private static void CheckGridProjection(JsonElement grid)
    {
        CheckObject(grid, ["columnsMember", "columnBindings"], ["rowKeyMember", "columnsSource", "columnSources"]);
        CheckString(grid, "columnsMember");
        if (grid.TryGetProperty("columnsSource", out JsonElement source) && source.ValueKind != JsonValueKind.Null)
            CheckLocation(source);
        if (grid.TryGetProperty("columnSources", out JsonElement locations) && locations.ValueKind != JsonValueKind.Null)
        {
            if (locations.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("DataGrid column locations must be an array.");
            foreach (JsonElement location in locations.EnumerateArray())
                if (location.ValueKind != JsonValueKind.Null)
                    CheckLocation(location);
        }
        if (grid.TryGetProperty("rowKeyMember", out JsonElement rowKey) && rowKey.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
            throw new InvalidDataException("DataGrid row-key member must be a string or null.");
        JsonElement bindings = grid.GetProperty("columnBindings");
        if (bindings.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("DataGrid column bindings must be an array.");
        foreach (JsonElement binding in bindings.EnumerateArray())
            if (binding.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
                throw new InvalidDataException("DataGrid column bindings must contain strings or null entries.");
    }

    private static void CheckPlacements(JsonElement placements)
    {
        if (placements.ValueKind != JsonValueKind.Array) throw new InvalidDataException("Binding placements must be an array.");
        foreach (JsonElement placement in placements.EnumerateArray())
        {
            CheckObject(placement, ["instanceId", "modelMember", "selectorSource", "modelType", "modelSource", "declarations"], []);
            foreach (string name in new[] { "instanceId", "modelMember", "modelType" }) CheckString(placement, name);
            CheckLocation(placement.GetProperty("selectorSource"));
            CheckLocation(placement.GetProperty("modelSource"));
            CheckDeclarationsShape(placement.GetProperty("declarations"));
        }
    }

    private static void CheckLocation(JsonElement value)
    {
        CheckObject(value, ["file", "line", "column"], []);
        CheckString(value, "file");
        if (!value.GetProperty("line").TryGetInt32(out int line) || line < 1 ||
            !value.GetProperty("column").TryGetInt32(out int column) || column < 1)
            throw new InvalidDataException("Source locations require positive one-based line and column.");
    }

    private static void CheckString(JsonElement value, string name)
    {
        if (!value.TryGetProperty(name, out JsonElement property) || property.ValueKind != JsonValueKind.String)
            throw new InvalidDataException($"Form build result field '{name}' must be a string.");
    }

    private static void CheckObject(JsonElement value, string[] required, string[] optional)
    {
        if (value.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Form build result objects are required.");
        var allowed = new HashSet<string>(required.Concat(optional), StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonProperty property in value.EnumerateObject())
            if (!allowed.Contains(property.Name) || !seen.Add(property.Name)) throw new InvalidDataException($"Unknown or duplicate form build result field '{property.Name}'.");
        if (required.Any(name => !seen.Contains(name))) throw new InvalidDataException("Form build result is missing required fields.");
    }
}
