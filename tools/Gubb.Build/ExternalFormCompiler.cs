using System.Diagnostics;
using Gubb.Compilation;
using Gubb.Html;

internal static class ExternalFormCompiler
{
    internal static (CompiledUiDescription Description, string InputPath, string ToolPath, RelativeCssSource Inputs,
        FormBuildResult? BuildResult, HtmlBindingPlan? BindingPlan, IReadOnlyList<string> ReportedInputs)
        Compile(string declaredInput, string? projectRoot, string tool, string? styleSheet, bool includeSourceMap,
            bool reportsBuildResult = false, string? componentDeclarationsPath = null,
            GubbComponentDeclarations? componentDeclarations = null,
            Func<string, string, (string ResourceName, CompiledUiDescription Description)>? resolveAsset = null)
    {
        if (projectRoot is null)
            throw new ArgumentException("--compiler requires --project-root.");
        string extension = Path.GetExtension(declaredInput);
        if (extension.Length == 0 || extension.Equals(".html", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".xaml", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("--compiler requires a form extension other than .html or .xaml.");

        string toolPath = Path.GetFullPath(tool);
        if (!Path.GetExtension(toolPath).Equals(".dll", StringComparison.OrdinalIgnoreCase) || !File.Exists(toolPath))
            throw new ArgumentException($"GubbFormCompiler ToolPath must name a built .NET tool DLL. Check '{toolPath}'.");

        string inputPath = RelativeCssSource.ValidateProjectRootAndHtml(projectRoot, Path.Combine(projectRoot, declaredInput));
        var inputs = new RelativeCssSource(inputPath, string.Empty, null, false, projectRoot, captureProvenance: false);
        bool needsIntermediateSourceMap = reportsBuildResult && componentDeclarations is not null && resolveAsset is not null;
        var (description, buildResult, bindingPlan, reportedInputs) = Run(
            toolPath, inputPath, projectRoot, includeSourceMap, needsIntermediateSourceMap, reportsBuildResult, componentDeclarationsPath,
            componentDeclarations, resolveAsset);
        if (styleSheet is not null)
            description = GubbCssCompiler.AppendStyleSheet(description, inputs, styleSheet);
        return (description, inputPath, toolPath, inputs, buildResult, bindingPlan, reportedInputs);
    }

    private static (CompiledUiDescription Description, FormBuildResult? BuildResult, HtmlBindingPlan? BindingPlan,
        IReadOnlyList<string> ReportedInputs) Run(string tool, string input, string root,
        bool includeSourceMap, bool needsIntermediateSourceMap, bool reportsBuildResult, string? componentDeclarationsPath,
        GubbComponentDeclarations? componentDeclarations,
        Func<string, string, (string ResourceName, CompiledUiDescription Description)>? resolveAsset)
    {
        string output = Path.Combine(Path.GetTempPath(), $"gubb-{Guid.NewGuid():N}.gubb");
        string resultPath = Path.Combine(Path.GetTempPath(), $"gubb-{Guid.NewGuid():N}.json");
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = root,
            ArgumentList = { tool, input, "--output", output }
        };
        if (!includeSourceMap && !needsIntermediateSourceMap) start.ArgumentList.Add("--no-source-map");
        if (reportsBuildResult)
        {
            start.ArgumentList.Add("--project-root");
            start.ArgumentList.Add(root);
            start.ArgumentList.Add("--build-result");
            start.ArgumentList.Add(resultPath);
        }
        if (componentDeclarationsPath is not null)
        {
            start.ArgumentList.Add("--component-declarations");
            start.ArgumentList.Add(Path.GetFullPath(componentDeclarationsPath));
        }

        try
        {
            using var process = Process.Start(start) ?? throw new IOException($"Cannot start form compiler '{tool}'.");
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            process.WaitForExit();
            Console.Out.Write(stdout.GetAwaiter().GetResult());
            Console.Error.Write(stderr.GetAwaiter().GetResult());
            if (process.ExitCode != 0)
                throw new InvalidOperationException($"Form compiler '{tool}' exited with code {process.ExitCode} for '{input}'.");
            if (!File.Exists(output))
                throw new InvalidDataException($"Form compiler '{tool}' produced no output for '{input}'.");

            try
            {
                using var stream = File.OpenRead(output);
                var description = CompiledUiCodec.Read(stream);
                FormBuildResult? buildResult = null;
                IReadOnlyList<string> reportedInputs = [];
                HashSet<string>? allowedSourceFiles = null;
                if (reportsBuildResult)
                {
                    if (!File.Exists(resultPath)) throw new InvalidDataException("External form compiler produced no build result.");
                    using var resultStream = File.OpenRead(resultPath);
                    buildResult = FormBuildResult.Read(resultStream);
                    (reportedInputs, allowedSourceFiles) = ValidateSourceFiles(buildResult, input, root);
                }

                var resolvedDescriptionsByName = new Dictionary<string, CompiledUiDescription>(StringComparer.Ordinal);
                if (description.Nodes.Any(node => node.Properties.Any(property => property.Key == "component-resource")))
                {
                    if (resolveAsset is null)
                        throw new InvalidDataException("A compiled component resource requires Gubb.Build project asset resolution. Use the Gubb starter preflight/build route.");

                    description = ResolveComponentResourceNames(description, input, root, allowedSourceFiles, resolveAsset,
                        resolvedDescriptionsByName);
                }

                HtmlBindingPlan? bindingPlan = buildResult?.ValidateAndCreateBindingPlan(description, root, componentDeclarations,
                    resolveComponentResource: resourceName => resolvedDescriptionsByName.GetValueOrDefault(resourceName));
                if (!includeSourceMap && description.SourceMap is not null)
                    description = new CompiledUiDescription(description.Nodes, description.Rules, description.RootNodeIndex);
                return (description, buildResult, bindingPlan, reportedInputs);
            }
            catch (HtmlCompilationException)
            {
                throw;
            }
            catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException)
            {
                throw new InvalidDataException($"Invalid output from form compiler '{tool}' for '{input}'. {error.Message}", error);
            }
        }
        finally
        {
            File.Delete(output);
            File.Delete(resultPath);
        }
    }

    private static CompiledUiDescription ResolveComponentResourceNames(CompiledUiDescription description,
        string primaryInput, string projectRoot, HashSet<string>? allowedSourceFiles,
        Func<string, string, (string ResourceName, CompiledUiDescription Description)> resolveAsset,
        Dictionary<string, CompiledUiDescription> resolvedDescriptionsByName)
    {
        StringComparer pathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var resolvedAssets = new Dictionary<string,
            Dictionary<string, (string ResourceName, CompiledUiDescription Description)>>(pathComparer);
        var nodes = new CompiledNodeDefinition[description.Nodes.Count];
        for (int index = 0; index < description.Nodes.Count; index++)
        {
            CompiledNodeDefinition node = description.Nodes[index];
            CompiledPropertyValue[] resourceProperties = node.Properties
                .Where(property => property.Key == "component-resource").ToArray();
            if (resourceProperties.Length == 0)
            {
                nodes[index] = node;
                continue;
            }
            if (resourceProperties.Length != 1 || resourceProperties[0].Value.Value is not string reference)
                throw new InvalidDataException("A compiled component host must have one string component-resource reference.");

            CompiledSourceLocation? location = GetComponentLocation(description, index, projectRoot, allowedSourceFiles);
            string declaringFile = location?.File ?? primaryInput;
            string physicalDeclaringFile = FilePathIdentity.ResolvePhysicalPath(declaringFile);
            if (!resolvedAssets.TryGetValue(physicalDeclaringFile,
                out Dictionary<string, (string ResourceName, CompiledUiDescription Description)>? references))
            {
                references = new Dictionary<string, (string ResourceName, CompiledUiDescription Description)>(StringComparer.Ordinal);
                resolvedAssets.Add(physicalDeclaringFile, references);
            }

            bool cachedResolution = references.TryGetValue(reference,
                out (string ResourceName, CompiledUiDescription Description) resolved);
            if (!cachedResolution)
            {
                try
                {
                    resolved = resolveAsset(declaringFile, reference);
                }
                catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
                    ArgumentException or InvalidOperationException)
                {
                    throw ComponentError(location, declaringFile, reference, error.Message);
                }

                if (string.IsNullOrWhiteSpace(resolved.ResourceName))
                    throw ComponentError(location, declaringFile, reference, "The resolved asset has no resource name.");

                references.Add(reference, resolved);
            }

            if (!resolvedDescriptionsByName.TryGetValue(resolved.ResourceName, out CompiledUiDescription? existingDescription))
            {
                resolvedDescriptionsByName.Add(resolved.ResourceName, resolved.Description);
            }
            else if (!cachedResolution && !DescriptionsMatch(existingDescription, resolved.Description))
                throw ComponentError(location, declaringFile, reference,
                    $"Resource name '{resolved.ResourceName}' refers to different compiled component assets.");

            string resourceName = resolved.ResourceName;
            CompiledPropertyValue[] properties = node.Properties.Select(property =>
                property.Key == "component-resource"
                    ? new CompiledPropertyValue(property.Key, CompiledValue.From(resourceName))
                    : property).ToArray();
            nodes[index] = new CompiledNodeDefinition(node.Kind, node.Id, node.Tag, node.Classes, properties,
                node.InlineStyle, node.Content, node.Events, node.IsInstanceBoundary);
        }

        return new CompiledUiDescription(nodes, description.Rules, description.RootNodeIndex, description.SourceMap);
    }

    private static CompiledSourceLocation? GetComponentLocation(CompiledUiDescription description, int nodeIndex,
        string projectRoot, HashSet<string>? allowedSourceFiles)
    {
        CompiledSourceLocation[] locations = description.SourceMap?.Locations
            .Where(location => location.Kind == CompiledSourceRecordKind.Node && location.OwnerIndex == nodeIndex)
            .ToArray() ?? [];
        if (locations.Length == 0 || allowedSourceFiles is null) return null;
        if (locations.Length != 1)
            throw new InvalidDataException($"Compiled component node {nodeIndex} has more than one source location.");

        string reported = ResolveReportedInput(projectRoot, locations[0].File);
        string physical = FilePathIdentity.ResolvePhysicalPath(reported);
        if (!allowedSourceFiles.Contains(physical))
            throw new InvalidDataException($"Compiled component node {nodeIndex} names source '{locations[0].File}' that was not reported by the external compiler.");
        return locations[0] with { File = reported };
    }

    private static HtmlCompilationException ComponentError(CompiledSourceLocation? location, string declaringFile,
        string reference, string reason)
    {
        string file = location?.File ?? declaringFile;
        int line = location?.Line ?? 1;
        int column = location?.Column ?? 1;
        return new HtmlCompilationException(file, line, column,
            $"Could not resolve compiled component '{reference}' declared by '{declaringFile}'. {reason}");
    }

    private static bool DescriptionsMatch(CompiledUiDescription left, CompiledUiDescription right)
    {
        using var leftStream = new MemoryStream();
        using var rightStream = new MemoryStream();
        CompiledUiCodec.Write(leftStream, left);
        CompiledUiCodec.Write(rightStream, right);
        return leftStream.GetBuffer().AsSpan(0, checked((int)leftStream.Length))
            .SequenceEqual(rightStream.GetBuffer().AsSpan(0, checked((int)rightStream.Length)));
    }

    private static (IReadOnlyList<string> Inputs, HashSet<string> AllowedSourceFiles) ValidateSourceFiles(
        FormBuildResult result, string primaryInput, string root)
    {
        StringComparer pathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var allowed = new HashSet<string>(pathComparer) { FilePathIdentity.ResolvePhysicalPath(primaryInput) };
        var resolvedInputs = new List<string>(result.Inputs.Count);
        foreach (string reported in result.Inputs)
        {
            string validated = ResolveReportedInput(root, reported);
            resolvedInputs.Add(validated);
            allowed.Add(FilePathIdentity.ResolvePhysicalPath(validated));
        }
        if (result.Bindings is not { } bindings) return (resolvedInputs, allowed);
        bool hasUnknownBindingSource = !IsAllowedSource(bindings.Source.File) ||
            bindings.Declarations.Any(declaration => !IsAllowedSource(declaration.Source.File)) ||
            bindings.Placements.Any(placement => !IsAllowedSource(placement.SelectorSource.File) ||
                !IsAllowedSource(placement.ModelSource.File) || placement.Declarations.Any(declaration => !IsAllowedSource(declaration.Source.File)));
        if (hasUnknownBindingSource)
            throw new InvalidDataException("Binding source locations must name the primary form or a reported input.");
        return (resolvedInputs, allowed);

        bool IsAllowedSource(string file)
        {
            string physical = FilePathIdentity.ResolvePhysicalPath(ResolveReportedInput(root, file));
            return allowed.Contains(physical);
        }
    }

    private static string ResolveReportedInput(string root, string reported)
    {
        string platformRelative = reported.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
        return RelativeCssSource.ValidateProjectRootAndHtml(root, Path.Combine(root, platformRelative));
    }
}
