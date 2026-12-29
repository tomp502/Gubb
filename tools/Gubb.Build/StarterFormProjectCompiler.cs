using Gubb.Compilation;
using Gubb.Html;

internal sealed record StarterFormRequest(string DeclaredInput, string OutputPath, string ResourceName,
    string? BindingClass, string? BindingPath, string? Compiler, string? StyleSheet,
    bool ReportsBuildResult, string? ComponentDeclarationsPath, string? ControlsClass, string? ControlsPath);

internal sealed record StarterFormCompiled(StarterFormRequest Request, string InputPath, string Language,
    HtmlBindingPlan? BindingPlan, string? ControlsSource, CompiledUiDescription Description, byte[] Encoded,
    IReadOnlyList<(string Path, string Kind)> Inputs, bool ReadsRelativeInputs);

internal sealed record StarterLooseAsset(string Path, string ResourceName, bool IsEmbedded);

internal sealed record ImportedCard(string Path, string ResourceName, string BindingClass, HtmlBindingPlan Plan,
    IReadOnlyList<(string Path, string Kind)> Inputs);

internal sealed record StarterWrapper(FormWrapper Definition, IReadOnlyList<(string Path, string Kind)> Inputs,
    string? OutputPath = null, byte[]? Encoded = null);

internal sealed partial class StarterFormProjectCompiler
{
    internal IReadOnlyList<StarterWrapper> Wrappers { get; }
    private readonly WrapperCatalogue? _wrappers;
    private readonly string _projectRoot;
    internal delegate (CompiledUiDescription Description, string InputPath, string ToolPath, RelativeCssSource Inputs,
        FormBuildResult? BuildResult, HtmlBindingPlan? BindingPlan, IReadOnlyList<string> ReportedInputs)
        CompileExternal(string declaredInput, string? projectRoot, string tool, string? styleSheet, bool includeSourceMap,
            bool reportsBuildResult, string? componentDeclarationsPath, GubbComponentDeclarations? componentDeclarations,
            Func<string, string, (string ResourceName, CompiledUiDescription Description)> resolveAsset);
    private readonly CompileExternal? _compileExternal;
    private readonly string _intermediateRoot;
    private readonly string _rootNamespace;
    private readonly IReadOnlyList<StarterFormRequest> _requests;
    private readonly IReadOnlyDictionary<string, string> _embeddedResources;
    private readonly GubbComponentDeclarations? _componentDeclarations;
    private readonly StringComparer _pathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private readonly Dictionary<string, StarterFormRequest> _requestsByOutput;
    private readonly Dictionary<string, StarterFormCompiled> _compiled = new(StringComparer.Ordinal);
    private readonly HashSet<string> _compiling = new(StringComparer.Ordinal);
    private readonly List<string> _compileStack = [];
    private readonly Dictionary<string, string> _namedResources = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (StarterLooseAsset File, Asset Asset)> _imports = new(StringComparer.Ordinal);
    private readonly List<ImportedCard> _importedCards = [];
    internal IReadOnlyList<ImportedCard> ImportedCards => _importedCards;

    internal StarterFormProjectCompiler(string projectRoot, string intermediateRoot, string rootNamespace,
        IReadOnlyList<StarterFormRequest> requests, IReadOnlyDictionary<string, string> embeddedResources,
        GubbComponentDeclarations? componentDeclarations, IReadOnlyList<string>? wrapperInputs,
        CompileExternal? compileExternal = null)
    {
        _projectRoot = projectRoot;
        _compileExternal = compileExternal;
        _intermediateRoot = intermediateRoot;
        _rootNamespace = rootNamespace;
        _requests = requests;
        _embeddedResources = embeddedResources;
        _componentDeclarations = componentDeclarations;
        _requestsByOutput = new Dictionary<string, StarterFormRequest>(_pathComparer);
        foreach (StarterFormRequest request in requests)
        {
            string logicalOutput = GetLogicalOutputName(request.OutputPath);
            if (!_requestsByOutput.TryAdd(logicalOutput, request))
            {
                StarterFormRequest first = _requestsByOutput[logicalOutput];
                throw new InvalidOperationException($"GubbStarterForm OutputFile alias '{logicalOutput}' is declared by both '{first.DeclaredInput}' and '{request.DeclaredInput}'.");
            }
        }

        foreach (var (path, name) in embeddedResources)
        {
            if (!name.EndsWith(".gubb", StringComparison.OrdinalIgnoreCase)) continue;
            if (!_namedResources.TryAdd(name, path) || requests.Any(form => form.ResourceName == name))
                throw new InvalidDataException($"More than one declared input supplies the compiled resource '{name}'.");
        }

        Wrappers = (wrapperInputs ?? []).Select(CompileWrapper).ToArray();
        if (Wrappers.Count > 0)
            _wrappers = new WrapperCatalogue(Wrappers.Select(item => item.Definition), _componentDeclarations,
                _requestsByOutput.Keys.ToArray());
    }

    private StarterWrapper CompileWrapper(string declaredInput)
    {
        string path = Path.GetFullPath(declaredInput, _projectRoot);
        string extension = Path.GetExtension(path);
        if (!extension.Equals(".gubb", StringComparison.OrdinalIgnoreCase))
            path = RelativeCssSource.ValidateProjectRootAndHtml(_projectRoot, path);

        var inputs = new List<(string Path, string Kind)> { (path, "GubbWrapper") };
        if (extension.Equals(".gubb", StringComparison.OrdinalIgnoreCase))
        {
            using FileStream source = File.OpenRead(path);
            CompiledUiDescription compiled;
            try { compiled = CompiledUiCodec.Read(source); }
            catch (InvalidDataException error)
            {
                throw new InvalidDataException($"Cannot read GubbWrapper '{path}': {error.Message}", error);
            }
            return new StarterWrapper(new FormWrapper(path, compiled), inputs);
        }

        CompiledUiDescription description;
        IReadOnlyList<RelativeCssInput> css;
        if (extension.Equals(".html", StringComparison.OrdinalIgnoreCase))
        {
            (description, css, _) = HtmlUiCompiler.CompileRelativeHtmlFile(path, path, includeSourceMap: true,
                projectRoot: _projectRoot, wrapperDefinition: true);
        }
        else if (extension.Equals(".xaml", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                (description, css, _) = Gubb.Xaml.XamlUiCompiler.CompileRelativeXamlFile(path, path, includeSourceMap: true,
                    projectRoot: _projectRoot, wrapperDefinition: true);
            }
            catch (System.Xml.XmlException error)
            {
                throw new HtmlCompilationException(path, Math.Max(1, error.LineNumber), Math.Max(1, error.LinePosition), error.Message);
            }
        }
        else
        {
            throw new InvalidDataException($"Unsupported GubbWrapper '{path}'. Supply an HTML or XAML definition or a compiled .gubb.");
        }

        inputs.AddRange(css.Select(input => (input.Path, "linked or imported wrapper stylesheet")));
        // A packaged definition keeps the library's source names without publishing its build directory.
        if (description.SourceMap is { } map)
        {
            CompiledSourceLocation[] relative = map.Locations.Select(location =>
                location with { File = Path.GetRelativePath(_projectRoot, location.File).Replace('\\', '/') }).ToArray();
            description = new CompiledUiDescription(description.Nodes, description.Rules, description.RootNodeIndex,
                new CompiledSourceMap(relative));
        }

        var definition = new FormWrapper(path, description);
        using var encoded = new MemoryStream();
        CompiledUiCodec.Write(encoded, description);
        string output = Path.Combine(_intermediateRoot, Path.GetFileNameWithoutExtension(path) + ".gubb");
        return new StarterWrapper(definition, inputs, output, encoded.ToArray());
    }

    internal IReadOnlyList<StarterFormCompiled> CompileAll()
    {
        var forms = _requests.Select(Compile).ToArray();
        // A C# selector can use a packaged helper even without a referring markup panel.
        foreach (var (name, path) in _namedResources)
            Import(path, name, embedded: true);
        return forms;
    }

    internal IReadOnlyList<StarterLooseAsset> LooseAssets => _imports.Values.Select(item => item.File).ToArray();

    private StarterFormCompiled Compile(StarterFormRequest request)
    {
        string key = OperatingSystem.IsWindows()
            ? request.OutputPath.ToUpperInvariant() : request.OutputPath;
        if (_compiled.TryGetValue(key, out StarterFormCompiled? existing)) return existing;
        if (!_compiling.Add(key))
        {
            string cycle = string.Join(" -> ", _compileStack.Append(GetLogicalOutputName(request.OutputPath)));
            throw new InvalidOperationException($"Gubb asset references form a cycle: {cycle}.");
        }

        _compileStack.Add(GetLogicalOutputName(request.OutputPath));
        try
        {
            StarterFormCompiled compiled = CompileSource(request);
            _compiled.Add(key, compiled);
            return compiled;
        }
        finally
        {
            _compileStack.RemoveAt(_compileStack.Count - 1);
            _compiling.Remove(key);
        }
    }

    private StarterFormCompiled CompileSource(StarterFormRequest request)
    {
        string extension = Path.GetExtension(request.DeclaredInput);
        string inputPath;
        string language;
        string? toolPath = null;
        HtmlBindingPlan? bindingPlan = null;
        CompiledUiDescription description;
        IReadOnlyList<RelativeCssInput> cssInputs;
        IReadOnlyList<RelativeImageInput> imageInputs = [];
        IReadOnlyList<RelativeHtmlPartialInput> htmlPartials = [];
        IReadOnlyList<RelativeFragmentInput> xamlFragments = [];
        IReadOnlyList<string> externalInputs = [];
        var assetInputs = new Dictionary<string, string>(_pathComparer);
        language = extension.Equals(".xaml", StringComparison.OrdinalIgnoreCase) ? "XAML" : "HTML";

        if (request.Compiler is not null)
        {
            if (_compileExternal is null)
                throw new InvalidOperationException("External form compilers are unavailable in Designer preview.");
            language = "external form";
            (description, inputPath, toolPath, var sources, _, var externalPlan, var reportedInputs) =
                _compileExternal(request.DeclaredInput, _projectRoot, request.Compiler,
                    request.StyleSheet, includeSourceMap: false, request.ReportsBuildResult,
                    request.ComponentDeclarationsPath, _componentDeclarations,
                    resolveAsset: (containingFile, reference) => ResolveAsset(containingFile, reference, assetInputs));
            cssInputs = sources.Inputs;
            imageInputs = sources.Images;
            externalInputs = reportedInputs;
            bindingPlan = externalPlan;
        }
        else if (extension.Equals(".html", StringComparison.OrdinalIgnoreCase))
        {
            string rawInputPath = Path.IsPathRooted(request.DeclaredInput)
                ? request.DeclaredInput : Path.Combine(_projectRoot, request.DeclaredInput);
            inputPath = RelativeCssSource.ValidateProjectRootAndHtml(_projectRoot, rawInputPath);
            (description, cssInputs, htmlPartials) = HtmlUiCompiler.CompileRelativeHtmlFile(inputPath,
                $"HTML source '{request.DeclaredInput}'", includeSourceMap: false, projectRoot: _projectRoot,
                bindings: plan => bindingPlan = plan, imageInputsRead: inputs => imageInputs = inputs,
                componentDeclarations: _componentDeclarations, projectOutputs: _requestsByOutput.Keys.ToArray(),
                wrappers: _wrappers,
                resolveCard: (file, reference) => ResolveCard(file, reference, assetInputs),
                resolveAsset: (containingFile, reference) => ResolveAsset(containingFile, reference, assetInputs),
                resolveForm: ResolveDeclaredForm);
        }
        else if (extension.Equals(".xaml", StringComparison.OrdinalIgnoreCase))
        {
            string rawInputPath = Path.IsPathRooted(request.DeclaredInput)
                ? request.DeclaredInput : Path.Combine(_projectRoot, request.DeclaredInput);
            inputPath = RelativeCssSource.ValidateProjectRootAndHtml(_projectRoot, rawInputPath);
            try
            {
                (description, cssInputs, imageInputs) = Gubb.Xaml.XamlUiCompiler.CompileRelativeXamlFile(inputPath,
                    $"XAML source '{request.DeclaredInput}'", includeSourceMap: false, projectRoot: _projectRoot,
                    fragmentsRead: inputs => xamlFragments = inputs, bindings: plan => bindingPlan = plan,
                    componentDeclarations: _componentDeclarations, wrappers: _wrappers,
                    resolveCard: (file, reference) => ResolveCard(file, reference, assetInputs),
                    resolveAsset: (containingFile, reference) => ResolveAsset(containingFile, reference, assetInputs));
            }
            catch (System.Xml.XmlException error)
            {
                throw new HtmlCompilationException(inputPath, Math.Max(1, error.LineNumber), Math.Max(1, error.LinePosition), error.Message);
            }
        }
        else
        {
            string candidateInputPath = Path.GetFullPath(Path.IsPathRooted(request.DeclaredInput)
                ? request.DeclaredInput : Path.Combine(_projectRoot, request.DeclaredInput));
            throw new InvalidOperationException($"Unsupported GubbStarterForm input '{candidateInputPath}'. Register a GubbFormCompiler for this extension or use .html or .xaml.");
        }

        if (bindingPlan is not null && request.BindingClass is null)
            throw new InvalidOperationException($"Form '{request.DeclaredInput}' declares an {language} binding model but has no BindingClass. Add BindingClass=\"MyApp.FormView\" to its GubbForm item, or its GubbStarterForm item when using the source build targets.");
        if (bindingPlan is null && request.BindingClass is not null)
            throw new InvalidOperationException($"Form '{request.DeclaredInput}' has a BindingClass but no {language} binding model; remove BindingClass from its GubbForm or GubbStarterForm item.");
        if (bindingPlan is not null) bindingPlan.ValidateBindingClass(request.BindingClass!, request.ResourceName);
        string? controlsSource = request.ControlsClass is null
            ? null
            : ControlsClassEmitter.Generate(description, request.ControlsClass, request.DeclaredInput, _componentDeclarations);

        byte[] encoded = CardBuildData.Encode(description, bindingPlan, request.BindingClass);
        var inputs = new List<(string Path, string Kind)> { (inputPath, $"{language} source") };
        if (toolPath is not null) inputs.Add((toolPath, "form compiler"));
        if (request.ComponentDeclarationsPath is not null)
            inputs.Add((Path.GetFullPath(request.ComponentDeclarationsPath), "component declaration catalogue"));
        inputs.AddRange(cssInputs.Select(input => (input.Path, "linked or imported stylesheet")));
        inputs.AddRange(htmlPartials.Select(input => (input.Path, "HTML partial")));
        inputs.AddRange(xamlFragments.Select(input => (input.Path, input.Role)));
        inputs.AddRange(imageInputs.Select(input => (input.Path, "image asset")));
        inputs.AddRange(externalInputs.Select(path => (path, "external form compiler input")));
        inputs.AddRange(assetInputs.Select(input => (input.Key, input.Value)));
        return new StarterFormCompiled(request, inputPath, language, bindingPlan, controlsSource, description,
            encoded, inputs, inputs.Count > 1);
    }

    private HtmlBindingPlan.Card ResolveCard(string containingFile, string reference,
        Dictionary<string, string> assetInputs)
    {
        return RequireCard(ResolveInput(containingFile, reference, assetInputs), reference);
    }

    private static HtmlBindingPlan.Card RequireCard(Asset asset, string reference)
    {
        if (asset.Description.Nodes.SelectMany(node => node.Properties)
            .Any(property => property.Key is "autofocus" or "default-button" or "cancel-button" or "authored-menu"))
            throw new InvalidDataException($"Card '{reference}' declares window behaviour. Put menus, autofocus and default or Cancel buttons on the owning form.");
        if (asset.Plan is null || asset.BindingClass is null)
            throw new InvalidDataException($"Card '{reference}' needs a model and BindingClass.");
        return asset.Plan.ToCard(asset.ResourceName, asset.BindingClass);
    }

    private string ResolveDeclaredForm(string containingFile, string relativeReference)
    {
        if (Path.GetFileName(relativeReference) != relativeReference)
            throw new InvalidOperationException("A relative form link must name a sibling HTML file.");

        string candidatePath = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(containingFile)!, relativeReference));
        StarterFormRequest[] matches = _requests.Where(request =>
        {
            string declaredPath = Path.GetFullPath(request.DeclaredInput, _projectRoot);
            return _pathComparer.Equals(declaredPath, candidatePath);
        }).ToArray();
        if (matches.Length == 0)
            throw new InvalidOperationException($"Relative form link '{relativeReference}' does not name a declared GubbStarterForm input.");
        if (matches.Length > 1)
            throw new InvalidOperationException($"Relative form link '{relativeReference}' matches more than one declared GubbStarterForm input.");
        return matches[0].ResourceName;
    }

    private (string ResourceName, CompiledUiDescription Description) ResolveAsset(string containingFile,
        string relativeReference, Dictionary<string, string> assetInputs)
    {
        var asset = ResolveInput(containingFile, relativeReference, assetInputs);
        return (asset.ResourceName, asset.Description);
    }

    private sealed record Asset(string ResourceName, CompiledUiDescription Description,
        HtmlBindingPlan? Plan, string? BindingClass);

    private Asset ResolveInput(string containingFile, string relativeReference, Dictionary<string, string> assetInputs,
        bool compiledReference = false)
    {
        string logicalName = NormalizeLogicalName(Path.GetRelativePath(_intermediateRoot,
            Path.GetFullPath(Path.Combine(_intermediateRoot, relativeReference))));
        _requestsByOutput.TryGetValue(logicalName, out StarterFormRequest? projectOutput);
        if (compiledReference)
            projectOutput ??= _requests.SingleOrDefault(request => request.ResourceName == relativeReference);

        _namedResources.TryGetValue(logicalName, out string? declared);
        string? loose = null;
        // Packages outside the project may refer only to declared resources and form outputs.
        string relativeOwner = Path.GetRelativePath(_projectRoot, containingFile);
        bool outside = Path.IsPathRooted(relativeOwner) || relativeOwner.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
        if (!outside)
        {
            // Compiled names for loose files are already relative to the producer's project.
            // Avoid applying the card directory twice when the consumer preserves that layout.
            string localReference = relativeReference;
            string? folder = Path.GetDirectoryName(relativeOwner);
            if (compiledReference && !string.IsNullOrEmpty(folder))
            {
                string prefix = NormalizeLogicalName(folder) + "/";
                if (relativeReference.StartsWith(prefix, StringComparison.Ordinal))
                    localReference = relativeReference[prefix.Length..];
            }
            try { loose = FormCompilerInputs.ResolveInputPath(_projectRoot, containingFile, localReference); }
            catch (FileNotFoundException) { }
        }

        if (projectOutput is not null)
        {
            if (loose is not null || declared is not null)
                throw new InvalidOperationException($"Gubb asset reference '{relativeReference}' from '{containingFile}' is ambiguous: both a project OutputFile and a loose file exist.");
            if (compiledReference && projectOutput.ResourceName != relativeReference)
                throw new InvalidDataException($"The compiled card requires resource '{relativeReference}', but the project embeds '{projectOutput.ResourceName}'.");
            StarterFormCompiled compiled = Compile(projectOutput);
            return new(projectOutput.ResourceName, compiled.Description, compiled.BindingPlan, projectOutput.BindingClass);
        }
        if (declared is not null && loose is not null && !FilePathIdentity.PathsAlias(declared, loose))
            throw new InvalidDataException($"Gubb asset '{relativeReference}' is ambiguous between '{declared}' and '{loose}'.");
        string path = declared ?? loose ?? throw new FileNotFoundException(
            $"Gubb asset '{relativeReference}' was not found relative to '{containingFile}' or as a declared GubbStarterForm OutputFile.", relativeReference);

        string physical = FilePathIdentity.ResolvePhysicalPath(path);
        bool embedded = _embeddedResources.TryGetValue(physical, out string? resourceName);
        if (embedded && string.IsNullOrEmpty(resourceName))
        {
            string projectRelativePath = Path.GetRelativePath(_projectRoot, path)
                .Replace(Path.DirectorySeparatorChar, '.').Replace(Path.AltDirectorySeparatorChar, '.');
            resourceName = _rootNamespace.Length == 0 ? projectRelativePath : _rootNamespace + "." + projectRelativePath;
        }
        resourceName ??= compiledReference ? relativeReference : Path.GetRelativePath(_projectRoot, path).Replace('\\', '/');
        if (compiledReference && resourceName != relativeReference)
            throw new InvalidDataException($"'{containingFile}' requires resource '{relativeReference}', but '{path}' is embedded as '{resourceName}'.");
        assetInputs[path] = "compiled Gubb asset";
        return Import(path, resourceName, embedded);
    }

    private Asset Import(string path, string name, bool embedded)
    {
        if (_imports.TryGetValue(name, out var found))
        {
            if (!FilePathIdentity.PathsAlias(found.File.Path, path))
                throw new InvalidDataException($"More than one compiled asset supplies '{name}'.");
            return found.Asset;
        }
        if (!_compiling.Add(path))
            throw new InvalidDataException($"Gubb asset references form a cycle: {string.Join(" -> ", _compileStack.Append(name))}.");
        _compileStack.Add(name);
        try
        {
            using var input = File.OpenRead(path);
            var (description, data) = CardBuildData.Read(input);
            HtmlBindingPlan? plan = null;
            if (data is not null)
            {
                var inputs = new Dictionary<string, string>(_pathComparer) { [path] = "compiled card" };
                Asset Resolve(string reference) => ResolveInput(path, reference, inputs, compiledReference: true);
                foreach (var property in description.Nodes.SelectMany(node => node.Properties))
                {
                    if (property.Key is "component-resource" or "item-template-resource")
                        Resolve((string)property.Value.Value!);
                }
                plan = data.Validate(description, name, _componentDeclarations,
                    reference => Resolve(reference).Description, reference => RequireCard(Resolve(reference), reference));
                _importedCards.Add(new(path, name, data.BindingClass, plan,
                    inputs.Select(pair => (pair.Key, pair.Value)).ToArray()));
            }

            var asset = new Asset(name, description, plan, data?.BindingClass);
            _imports.Add(name, (new StarterLooseAsset(path, name, embedded), asset));
            return asset;
        }
        finally
        {
            _compileStack.RemoveAt(_compileStack.Count - 1);
            _compiling.Remove(path);
        }
    }

    private string GetLogicalOutputName(string outputPath)
        => NormalizeLogicalName(Path.GetRelativePath(_intermediateRoot, outputPath));

    private static string NormalizeLogicalName(string path)
        => path.Replace('\\', '/');
}
