using System.Text;
using System.Text.Json;
using Gubb.Compilation;
using Gubb.Html;

namespace Gubb.Compilation;

/// <summary>A one-based source location in a form or reported input.</summary>
public sealed record FormSourceLocation(string File, int Line, int Column);

/// <summary>A binding from a compiled control slot to a model member.</summary>
public sealed record FormBinding(string TargetId, string Slot, string PropertyName, string Mode, FormSourceLocation Source);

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
        bool allowUnresolvedStandaloneResourceBindings = false)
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
            if (!HtmlBindingPlan.IsIdentifier(placement.InstanceId) || !placementIds.Add(placement.InstanceId))
                throw Error(placement.SelectorSource, "A binding placement must name one unique component instance.");
            if (!HtmlBindingPlan.IsIdentifier(placement.ModelMember)) throw Error(placement.SelectorSource, "A binding placement must name one parent model property.");
            if (!HtmlBindingPlan.IsQualifiedType(placement.ModelType)) throw Error(placement.ModelSource, "A qualified C# model type is required.");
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
                allowUnresolvedStandaloneResourceBindings, suppliedComponentSlots);
            partials.Add(new HtmlBindingPlan.Partial(placement.InstanceId, placement.ModelMember, placement.ModelType,
                ResolveSourceFile(placement.ModelSource.File, sourceRoot), placement.ModelSource.Line, placement.ModelSource.Column,
                ResolveSourceFile(placement.SelectorSource.File, sourceRoot), placement.SelectorSource.Line, placement.SelectorSource.Column,
                placementDeclarations));
        }
        var rootDeclarations = CheckDeclarations(bindings.Declarations, nodes, Error, sourceRoot, "form root scope", componentDeclarations,
            resolveComponentResource, allowUnresolvedStandaloneResourceBindings, suppliedComponentSlots);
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
        bool allowUnresolvedStandaloneResourceBindings, Dictionary<int, HashSet<string>> suppliedComponentSlots)
    {
        var declarations = new List<HtmlBindingPlan.Declaration>();
        var used = new HashSet<string>(StringComparer.Ordinal);
        var usedComponentProperties = new HashSet<string>(StringComparer.Ordinal);

        void RecordSuppliedSlot(int nodeIndex, string slot)
        {
            if (!suppliedComponentSlots.TryGetValue(nodeIndex, out HashSet<string>? slots))
                suppliedComponentSlots.Add(nodeIndex, slots = new HashSet<string>(StringComparer.Ordinal));

            slots.Add(slot);
        }

        foreach (FormBinding declaration in sourceDeclarations ?? throw new InvalidDataException("Binding declarations are required."))
        {
            if (declaration is null) throw new InvalidDataException("Binding declarations cannot be null.");
            ValidateLocation(declaration.Source);
            if (string.IsNullOrWhiteSpace(declaration.TargetId)) throw error(declaration.Source, "A binding target id is required.");
            if (!HtmlBindingPlan.IsIdentifier(declaration.PropertyName)) throw error(declaration.Source, "A binding must name one C# property.");
            string slot = HtmlBindingPlan.CanonicalBindingSlot(declaration.Slot);
            if (declaration.Mode is not ("one-way" or "two-way" or "default")) throw error(declaration.Source, "Binding mode must be 'one-way', 'two-way' or 'default'.");
            if (!used.Add(declaration.TargetId + "\0" + slot)) throw error(declaration.Source, "A binding target slot is declared more than once.");
            var matches = nodes.Where(item => string.Equals(item.Node.Id, declaration.TargetId, StringComparison.Ordinal)).ToArray();
            if (matches.Length != 1) throw error(declaration.Source, $"Binding target '{declaration.TargetId}' is absent or ambiguous in the {scope}.");
            (int nodeIndex, CompiledNodeDefinition target) = matches[0];
            CompiledPropertyValue? resourceProperty = target.Properties.SingleOrDefault(property => property.Key == "component-resource");
            if (resourceProperty?.Value.Value is string resourceName && slot != "enabled")
            {
                if (resolveComponentResource is null && slot != "visible")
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
                }
            }
            if (declaration.Mode == "default")
                throw error(declaration.Source, "Mode 'default' is only valid for a binding to a compiled component resource.");
            string kind = target.Kind;
            if (kind == "component" && slot != "enabled")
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
            if (!HtmlBindingPlan.TryResolveTargetKind(slot, bindingKind, declaration.Mode, out string targetKind))
                throw error(declaration.Source, $"Binding slot '{slot}' is not supported for control kind '{kind}' and mode '{declaration.Mode}'.");
            if (targetKind is "dropdown-items" or "dropdown-selection-item" or "dropdown-selection-value")
                throw error(declaration.Source, "DropDownList bindings require option projection metadata from the built-in HTML or XAML compiler.");
            if (targetKind is "datagrid-items" or "datagrid-selection-item" or "datagrid-selection-row-key")
                throw error(declaration.Source, "DataGrid bindings require column and row-key metadata from the built-in HTML or XAML compiler.");
            if (targetKind is "listbox-items" or "listbox-selection" or "template-item")
                throw error(declaration.Source, "Compiled template bindings require template field metadata from the built-in HTML compiler.");
            if (targetKind == "button-command" && target.Events.Any(static binding => binding.EventKey == "Click"))
                throw error(declaration.Source, "A Button cannot declare both a Click handler and a bound command.");
            if (targetKind == "label" && target.Content.Any(content => content is CompiledContent.Node))
                throw error(declaration.Source, "A bound label cannot contain child-node content.");
            declarations.Add(new HtmlBindingPlan.Declaration(declaration.TargetId, targetKind, declaration.PropertyName,
                declaration.Mode, ResolveSourceFile(declaration.Source.File, sourceRoot), declaration.Source.Line, declaration.Source.Column));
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
            CheckObject(declaration, ["targetId", "slot", "propertyName", "mode", "source"], []);
            foreach (string name in new[] { "targetId", "slot", "propertyName", "mode" }) CheckString(declaration, name);
            CheckLocation(declaration.GetProperty("source"));
        }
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
