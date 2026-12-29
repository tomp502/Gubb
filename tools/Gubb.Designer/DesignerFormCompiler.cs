using System.Runtime.CompilerServices;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Designer;
using Gubb.Designer.CanvasProtocol;
using Gubb.Html;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

// Project outputs, packaged cards and wrappers go through the build's resolver.
// Only the selected form and its CSS drafts come from the editor.
internal sealed partial class StarterFormProjectCompiler
{
    internal static StarterFormProjectCompiler ForPreview(DesignerProject project, string projectRoot)
    {
        string directory = project.IntermediateDirectory;
        var forms = project.Forms.Select(form => new StarterFormRequest(form.FullPath,
            Path.GetFullPath(form.OutputFile, directory), form.ResourceName,
            string.IsNullOrWhiteSpace(form.BindingClass) ? null : form.BindingClass, null, null, null, false, null, null, null)).ToArray();
        var resources = new Dictionary<string, string>(OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var item in project.Resources)
        {
            string path = FilePathIdentity.ResolvePhysicalPath(item.FullPath);
            string name = item.LogicalName ?? string.Empty;
            if (!resources.TryAdd(path, name) && resources[path] != name)
                throw new InvalidDataException($"Embedded file '{item.FullPath}' has more than one logical resource name.");
        }

        GubbComponentDeclarations? declarations = null;
        string catalogue = project.ComponentCatalogue;
        if (File.Exists(catalogue))
        {
            using Stream stream = File.OpenRead(catalogue);
            declarations = GubbComponentDeclarations.Read(stream);
        }
        return new StarterFormProjectCompiler(projectRoot, directory, project.RootNamespace,
            forms, resources, declarations, project.Wrappers);
    }

    internal HtmlUiCompiler.DraftProject DraftInputs()
    {
        var assets = new Dictionary<string, string>(_pathComparer);
        return new(_componentDeclarations, _requestsByOutput.Keys.ToArray(), _wrappers,
            (file, reference) => ResolveAsset(file, reference, assets),
            (file, reference) => ResolveCard(file, reference, assets));
    }

    internal CompiledUiRegistry PreviewRegistry(CompiledUiDescription form, DesignerProject project)
    {
        var registry = CompiledUiRegistry.CreateDefault();
        if (_componentDeclarations is not null)
            RegisterDeclaredComponents(form.Nodes
                .Concat(_compiled.Values.SelectMany(item => item.Description.Nodes))
                .Concat(_imports.Values.SelectMany(item => item.Asset.Description.Nodes)), registry, _componentDeclarations, project);
        foreach (var compiled in _compiled.Values)
            Register(compiled.Request.ResourceName, compiled.Description, compiled.BindingPlan);
        foreach (var (_, asset) in _imports.Values)
            Register(asset.ResourceName, asset.Description, asset.Plan);
        return registry;

        void Register(string resourceName, CompiledUiDescription description, HtmlBindingPlan? bindingPlan)
        {
            if (bindingPlan is not null)
                registry.CardResources.Add(resourceName, description);
            else
                registry.RegisterTemplateResource(resourceName, CompiledUiLoader.LoadTemplate(description, registry));
        }
    }

    // Literal parameters belong to the real factory. Accept only the keys present in the
    // source for this preview, without claiming to know the factory's defaults.
    private static void RegisterDeclaredComponents(IEnumerable<CompiledNodeDefinition> nodes, CompiledUiRegistry registry,
        GubbComponentDeclarations declarations, DesignerProject project)
    {
        var parameters = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var node in nodes.Where(node => node.Kind == "component"))
        {
            string key = (string)node.Properties.Single(property => property.Key == "component-key").Value.Value!;
            if (!declarations.Components.Any(component => component.Key == key)) continue;
            if (!parameters.TryGetValue(key, out var names))
            {
                names = new(StringComparer.Ordinal);
                parameters.Add(key, names);
            }
            foreach (var property in node.Properties.Where(property => property.Key == "component-parameters"))
            {
                if (!CompiledComponentParameters.TryDeserialize((string)property.Value.Value!, out var values))
                    throw new InvalidDataException($"Invalid parameters for '{key}'.");
                foreach (string name in values.Keys)
                    names[name] = string.Empty;
            }
        }
        foreach (var (key, names) in parameters)
        {
            GubbComponentDeclaration declaration = declarations.Components.Single(component => component.Key == key);
            CompiledUiDescription? preview = TryLoadComponentPreview(declaration, project);
            registry.RegisterComponent(new CompiledComponentRegistration(key, names, null,
                (_, hasContent) => CreateDeclaredControl(key, preview, hasContent)));
        }
    }

    private static UiElement CreateDeclaredControl(string key, CompiledUiDescription? preview, bool hasContent)
    {
        try
        {
            using PreparedUi? prepared = preview is null
                ? null
                : CompiledUiLoader.Prepare(preview, Program.InertHandlers(preview));
            return new DeclaredControl(key, prepared, hasContent);
        }
        catch (Exception error) when (IsUnsupportedPreviewError(error))
        {
            return new DeclaredControl(key, null, hasContent);
        }
    }

    private static CompiledUiDescription? TryLoadComponentPreview(GubbComponentDeclaration declaration, DesignerProject project)
    {
        if (string.IsNullOrWhiteSpace(project.TargetDirectory) || string.IsNullOrWhiteSpace(declaration.AssemblyName) ||
            !string.Equals(Path.GetFileName(declaration.AssemblyName), declaration.AssemblyName, StringComparison.Ordinal) ||
            declaration.AssemblyName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return null;

        string assemblyPath = Path.Combine(project.TargetDirectory, declaration.AssemblyName + ".dll");
        if (!File.Exists(assemblyPath)) return null;

        try
        {
            byte[]? bytes = ReadComponentResource(assemblyPath, declaration.AssemblyName, declaration.TypeName,
                out bool explicitPreview);
            if (bytes is null) return null;

            using var input = new MemoryStream(bytes, writable: false);
            CompiledUiDescription description = CompiledUiCodec.Read(input);
            if (description.Nodes.Any(node => node.Properties.Any(property => property.Key is "text-field" or "component-resource")))
                return null;
            if (!explicitPreview && IsBareStyleCarrier(description)) return null;
            return description;
        }
        catch (Exception error) when (IsUnsupportedPreviewError(error)) { return null; }
    }

    private static byte[]? ReadComponentResource(string assemblyPath, string assemblyName, string typeName,
        out bool explicitPreview)
    {
        explicitPreview = false;
        using var stream = File.OpenRead(assemblyPath);
        using var pe = new PEReader(stream);
        if (!pe.HasMetadata || !pe.GetMetadataReader().IsAssembly ||
            pe.PEHeaders.CorHeader is not { } header || header.ResourcesDirectory.Size == 0)
            return null;

        MetadataReader metadata = pe.GetMetadataReader();
        string actualAssemblyName = metadata.GetString(metadata.GetAssemblyDefinition().Name);
        if (!string.Equals(actualAssemblyName, assemblyName, StringComparison.OrdinalIgnoreCase)) return null;
        var resources = new List<(string Name, ManifestResource Resource)>();
        foreach (ManifestResourceHandle handle in metadata.ManifestResources)
        {
            ManifestResource resource = metadata.GetManifestResource(handle);
            if (resource.Implementation.IsNil)
                resources.Add((metadata.GetString(resource.Name), resource));
        }

        string simpleTypeName = typeName[(typeName.LastIndexOf('.') + 1)..];
        string? selected = SelectResourceName(resources, typeName + ".preview.gubb", simpleTypeName + ".preview.gubb",
            out bool ambiguousPreview);
        if (ambiguousPreview) return null;
        explicitPreview = selected is not null;
        selected ??= SelectResourceName(resources, typeName + ".gubb", simpleTypeName + ".gubb", out _);
        if (selected is null) return null;

        ManifestResource manifest = resources.Single(item => string.Equals(item.Name, selected, StringComparison.Ordinal)).Resource;
        uint resourceDirectorySize = checked((uint)header.ResourcesDirectory.Size);
        if (manifest.Offset > resourceDirectorySize || resourceDirectorySize - manifest.Offset < sizeof(uint)) return null;
        PEMemoryBlock block = pe.GetSectionData(header.ResourcesDirectory.RelativeVirtualAddress);
        BlobReader reader = block.GetReader();
        if (manifest.Offset > int.MaxValue) return null;
        reader.Offset = (int)manifest.Offset;
        uint byteCount = reader.ReadUInt32();
        if (byteCount > CompiledUiCodec.MaximumFileBytes || byteCount > resourceDirectorySize - manifest.Offset - sizeof(uint) ||
            byteCount > reader.RemainingBytes) return null;
        return reader.ReadBytes((int)byteCount);
    }

    private static bool IsBareStyleCarrier(CompiledUiDescription description)
    {
        if (description.Nodes.Count != 1) return false;
        CompiledNodeDefinition root = description.Nodes[description.RootNodeIndex];
        return root.Kind == "element" && root.Content.Count == 0;
    }

    private static string? SelectResourceName(IReadOnlyList<(string Name, ManifestResource Resource)> resources,
        string qualifiedName, string simpleName, out bool ambiguous)
    {
        ambiguous = false;
        if (resources.Any(item => string.Equals(item.Name, qualifiedName, StringComparison.Ordinal))) return qualifiedName;

        string[] simpleMatches = resources.Select(item => item.Name).Where(name =>
            string.Equals(name, simpleName, StringComparison.Ordinal) ||
            name.EndsWith("/" + simpleName, StringComparison.Ordinal)).ToArray();
        ambiguous = simpleMatches.Length > 1;
        return simpleMatches.Length == 1 ? simpleMatches[0] : null;
    }

    private static bool IsUnsupportedPreviewError(Exception error) => error is InvalidDataException or BadImageFormatException or
        IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException or OverflowException;

    private sealed class DeclaredControl : UiElement, ICompiledContentHost
    {
        internal DeclaredControl(string key, PreparedUi? prepared, bool hasContent)
        {
            InstallFrameworkStyleDefaults([FrameworkStyleDefaults.BlockDisplay], discoverLayoutProperties: true);

            if (prepared is null)
            {
                AddChild(new Label { Text = $"Preview · {key}" });
            }
            else
            {
                SetComponentStyleSheets([prepared.StyleSheet]);
                AddChild(prepared.Instance);
            }

            if (hasContent)
            {
                _content = new UiElement();
                _content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
                AddChild(_content);
            }
            _ = prepared?.TakeInstance();
        }

        private readonly UiElement? _content;

        public UiElement Content => _content ?? throw new InvalidOperationException("This placement has no caller content.");
    }
}

internal static class DesignerFormCompiler
{
    // Edits and undo hold compiled descriptions. Keep their authoring data with that
    // exact draft, including while a candidate is checked against the last good preview.
    private sealed record Preview(CompiledUiRegistry Registry, Dictionary<int, string> Tags,
        Dictionary<int, HtmlUiCompiler.WrapperSource> Bodies, HashSet<int> Interiors);

    private static readonly ConditionalWeakTable<CompiledUiDescription, Preview> Previews = new();

    internal static CompiledUiRegistry Registry(CompiledUiDescription form) =>
        Previews.TryGetValue(form, out var preview) ? preview.Registry : CompiledUiRegistry.CreateDefault();

    internal static bool IsInterior(CompiledUiDescription form, int index) =>
        Previews.TryGetValue(form, out var preview) && preview.Interiors.Contains(index);

    internal static string? SourceTag(CompiledUiDescription form, int index) =>
        Previews.TryGetValue(form, out var preview) && preview.Tags.TryGetValue(index, out string? name)
            ? name : form.Nodes[index].Tag;

    internal static int ContentIndex(CompiledUiDescription form, int index) =>
        Previews.TryGetValue(form, out var preview) && preview.Bodies.TryGetValue(index, out var wrapper)
            ? wrapper.Body : index;

    internal static IReadOnlyList<string> WrapperClasses(CompiledUiDescription form, int index) =>
        Previews.TryGetValue(form, out var preview) && preview.Bodies.TryGetValue(index, out var wrapper)
            ? wrapper.Classes : [];

    internal static IReadOnlyList<int>? CallerInlineIndexes(CompiledUiDescription form, int index) =>
        Previews.TryGetValue(form, out var preview) && preview.Bodies.TryGetValue(index, out var wrapper)
            ? wrapper.CallerInlineIndexes : null;

    internal static int PlacementIndex(CompiledUiDescription form, int index)
    {
        if (Previews.TryGetValue(form, out var preview) && preview.Interiors.Contains(index))
        {
            foreach (var (placement, wrapper) in preview.Bodies)
                if (wrapper.Body == index) return placement;
        }
        return index;
    }

    internal static (CompiledUiDescription Description, IReadOnlyList<RelativeCssInput> Inputs,
        IReadOnlyList<RelativeHtmlPartialInput> HtmlPartials, IReadOnlyList<HtmlPartialNodeMetadata> PartialNodes,
        HtmlBindingPlan? BindingPlan) Compile(string source, string path, string? projectRoot, DesignerProject? project,
        IReadOnlyDictionary<string, RelativeCssDraft>? cssDrafts, bool freezeCss = false,
        Action? relativeCssReferenceObserved = null, Action<IReadOnlyList<RelativeCssInput>>? onFailure = null)
    {
        project?.RequireForm(path);
        var resolver = project is null ? null : StarterFormProjectCompiler.ForPreview(project, projectRoot!);
        var inputs = resolver?.DraftInputs();
        HtmlBindingPlan? bindingPlan = null;
        var result = HtmlUiCompiler.CompileWithRelativeCss(source, path, includeSourceMap: true,
            relativeCssReferenceObserved, cssDrafts, freezeCss, onFailure, projectRoot,
            bindings: plan => bindingPlan = plan, project: inputs);
        if (inputs is not null)
        {
            var registry = resolver!.PreviewRegistry(result.Description, project!);
            Previews.Add(result.Description, new Preview(registry, inputs.PlacementTags, inputs.WrapperBodies, inputs.WrapperInteriors));
        }
        return (result.Description, result.Inputs, result.HtmlPartials, result.PartialNodes, bindingPlan);
    }
}
