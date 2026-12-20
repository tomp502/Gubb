using System.Diagnostics;
using Gubb.Compilation;
using Gubb.Html;

internal static class ExternalFormCompiler
{
    internal static (CompiledUiDescription Description, string InputPath, string ToolPath, RelativeCssSource Inputs,
        FormBuildResult? BuildResult, HtmlBindingPlan? BindingPlan, IReadOnlyList<string> ReportedInputs)
        Compile(string declaredInput, string? projectRoot, string tool, string? styleSheet, bool includeSourceMap,
            bool reportsBuildResult = false)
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
        var (description, buildResult, bindingPlan, reportedInputs) = Run(
            toolPath, inputPath, projectRoot, includeSourceMap, reportsBuildResult);
        if (styleSheet is not null)
            description = GubbCssCompiler.AppendStyleSheet(description, inputs, styleSheet);
        return (description, inputPath, toolPath, inputs, buildResult, bindingPlan, reportedInputs);
    }

    private static (CompiledUiDescription Description, FormBuildResult? BuildResult, HtmlBindingPlan? BindingPlan,
        IReadOnlyList<string> ReportedInputs) Run(string tool, string input, string root,
        bool includeSourceMap, bool reportsBuildResult)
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
        if (!includeSourceMap) start.ArgumentList.Add("--no-source-map");
        if (reportsBuildResult)
        {
            start.ArgumentList.Add("--project-root");
            start.ArgumentList.Add(root);
            start.ArgumentList.Add("--build-result");
            start.ArgumentList.Add(resultPath);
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
                HtmlBindingPlan? bindingPlan = null;
                IReadOnlyList<string> reportedInputs = [];
                if (reportsBuildResult)
                {
                    if (!File.Exists(resultPath)) throw new InvalidDataException("External form compiler produced no build result.");
                    using var resultStream = File.OpenRead(resultPath);
                    buildResult = FormBuildResult.Read(resultStream);
                    bindingPlan = buildResult.ValidateAndCreateBindingPlan(description, root);
                    reportedInputs = ValidateSourceFiles(buildResult, input, root);
                }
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

    private static IReadOnlyList<string> ValidateSourceFiles(FormBuildResult result, string primaryInput, string root)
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
        if (result.Bindings is not { } bindings) return resolvedInputs;
        bool hasUnknownBindingSource = !IsAllowedSource(bindings.Source.File) ||
            bindings.Declarations.Any(declaration => !IsAllowedSource(declaration.Source.File)) ||
            bindings.Placements.Any(placement => !IsAllowedSource(placement.SelectorSource.File) ||
                !IsAllowedSource(placement.ModelSource.File) || placement.Declarations.Any(declaration => !IsAllowedSource(declaration.Source.File)));
        if (hasUnknownBindingSource)
            throw new InvalidDataException("Binding source locations must name the primary form or a reported input.");
        return resolvedInputs;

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
