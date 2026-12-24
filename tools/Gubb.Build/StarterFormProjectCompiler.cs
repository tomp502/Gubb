using Gubb.Compilation;
using Gubb.Html;

internal sealed record StarterFormRequest(string DeclaredInput, string OutputPath, string ResourceName,
    string? BindingClass, string? BindingPath, string? Compiler, string? StyleSheet,
    bool ReportsBuildResult, string? ComponentDeclarationsPath, string? ControlsClass, string? ControlsPath);

internal sealed record StarterFormCompiled(StarterFormRequest Request, string InputPath, string Language,
    HtmlBindingPlan? BindingPlan, string? ControlsSource, CompiledUiDescription Description, byte[] Encoded,
    IReadOnlyList<(string Path, string Kind)> Inputs, bool ReadsRelativeInputs);

internal sealed record StarterLooseAsset(string Path, string ResourceName, bool IsEmbedded);

internal sealed class StarterFormProjectCompiler
{
    private readonly string _projectRoot;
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
    private readonly Dictionary<string, StarterLooseAsset> _looseAssets = new(StringComparer.Ordinal);

    internal StarterFormProjectCompiler(string projectRoot, string intermediateRoot, string rootNamespace,
        IReadOnlyList<StarterFormRequest> requests, IReadOnlyDictionary<string, string> embeddedResources,
        GubbComponentDeclarations? componentDeclarations)
    {
        _projectRoot = projectRoot;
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
    }

    internal IReadOnlyList<StarterFormCompiled> CompileAll()
        => _requests.Select(Compile).ToArray();

    internal IReadOnlyList<StarterLooseAsset> LooseAssets => _looseAssets.Values.ToArray();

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
            language = "external form";
            (description, inputPath, toolPath, var sources, _, var externalPlan, var reportedInputs) =
                ExternalFormCompiler.Compile(request.DeclaredInput, _projectRoot, request.Compiler,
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
                componentDeclarations: _componentDeclarations, projectOutputs: _requests.Select(item => GetLogicalOutputName(item.OutputPath)).ToArray(),
                resolveAsset: (containingFile, reference) => ResolveAsset(containingFile, reference, assetInputs));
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
                    componentDeclarations: _componentDeclarations,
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
            throw new InvalidOperationException($"Form '{request.DeclaredInput}' declares an {language} binding model but has no BindingClass. Add BindingClass=\"MyApp.FormBindings\" to its GubbForm item, or its GubbStarterForm item when using the source build targets.");
        if (bindingPlan is null && request.BindingClass is not null)
            throw new InvalidOperationException($"Form '{request.DeclaredInput}' has a BindingClass but no {language} binding model; remove BindingClass from its GubbForm or GubbStarterForm item.");
        if (bindingPlan is not null) bindingPlan.ValidateBindingClass(request.BindingClass!);
        string? controlsSource = request.ControlsClass is null
            ? null
            : ControlsClassEmitter.Generate(description, request.ControlsClass, request.DeclaredInput, _componentDeclarations);

        using var encodedStream = new MemoryStream();
        CompiledUiCodec.Write(encodedStream, description);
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
            encodedStream.ToArray(), inputs, inputs.Count > 1);
    }

    private (string ResourceName, CompiledUiDescription Description) ResolveAsset(string containingFile,
        string relativeReference, Dictionary<string, string> assetInputs)
    {
        string logicalName = NormalizeLogicalName(Path.GetRelativePath(_intermediateRoot,
            Path.GetFullPath(Path.Combine(_intermediateRoot, relativeReference))));
        _requestsByOutput.TryGetValue(logicalName, out StarterFormRequest? projectOutput);
        string? loosePath = null;
        try { loosePath = FormCompilerInputs.ResolveInputPath(_projectRoot, containingFile, relativeReference); }
        catch (FileNotFoundException) { }

        if (projectOutput is not null && loosePath is not null)
            throw new InvalidOperationException($"Gubb asset reference '{relativeReference}' from '{containingFile}' is ambiguous: both a project OutputFile and a loose file exist.");
        if (projectOutput is not null)
        {
            StarterFormCompiled compiled = Compile(projectOutput);
            return (projectOutput.ResourceName, compiled.Description);
        }
        if (loosePath is null)
            throw new FileNotFoundException($"Gubb asset '{relativeReference}' was not found relative to '{containingFile}' or as a declared GubbStarterForm OutputFile.", relativeReference);

        using FileStream stream = File.OpenRead(loosePath);
        CompiledUiDescription description = CompiledUiCodec.Read(stream);
        string physicalPath = FilePathIdentity.ResolvePhysicalPath(loosePath);
        bool isEmbedded = _embeddedResources.TryGetValue(physicalPath, out string? resourceName);
        if (isEmbedded && string.IsNullOrEmpty(resourceName))
        {
            string projectRelativePath = Path.GetRelativePath(_projectRoot, loosePath)
                .Replace(Path.DirectorySeparatorChar, '.').Replace(Path.AltDirectorySeparatorChar, '.');
            resourceName = _rootNamespace.Length == 0 ? projectRelativePath : _rootNamespace + "." + projectRelativePath;
        }
        resourceName ??= Path.GetRelativePath(_projectRoot, loosePath).Replace('\\', '/');
        _looseAssets[physicalPath] = new StarterLooseAsset(loosePath, resourceName, isEmbedded);
        assetInputs[loosePath] = "compiled Gubb asset";
        return (resourceName, description);
    }

    private string GetLogicalOutputName(string outputPath)
        => NormalizeLogicalName(Path.GetRelativePath(_intermediateRoot, outputPath));

    private static string NormalizeLogicalName(string path)
        => path.Replace('\\', '/');
}
