using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture, NonParallelizable]
public sealed class PackageFormBuildAcceptanceTests
{
    private const string PackageVersion = "0.1.0-dev.1170.9";

    public static IEnumerable<TestCaseData> MatchedConsumers()
    {
        yield return Case("ShippingBilling.Binding", "ShippingBilling.Binding", "ShippingBilling.Binding.csproj",
            "Form.gubb", "ShippingBilling.Binding.Form.gubb", "Win32", "Address.html", ">Postcode</label>",
            ">Delivery postcode</label>", "Form.css", "FormBindings", "ShippingBilling.Binding.FormBindings");
        yield return Case("Counter Win32", "Gubb.Counter.Win32", "Gubb.Counter.Win32.csproj", "CounterForm.gubb",
            "Gubb.Counter.CounterForm.gubb", "Win32", "Forms/CounterForm.html", "Count: 0", "Count: 7",
            "Forms/CounterForm.html", null, null);
        yield return Case("Counter Wayland", "Gubb.Counter.Wayland", "Gubb.Counter.Wayland.csproj", "CounterForm.gubb",
            "Gubb.Counter.CounterForm.gubb", "Wayland", "Forms/CounterForm.html", "Count: 0", "Count: 7",
            "Forms/CounterForm.html", null, null);
        yield return Case("Quote Direct", "QuoteForm.Direct", "Gubb.QuoteForm.Direct.csproj", "QuoteForm.gubb",
            "Gubb.QuoteForm.Direct.QuoteForm.gubb", "Win32", "Forms/QuoteForm.css", "font-size: 22px",
            "font-size: 23px", "Forms/QuoteForm.Direct.html", null, null);
        yield return Case("Quote MVC", "QuoteForm.Mvc", "Gubb.QuoteForm.Mvc.csproj", "QuoteForm.gubb",
            "Gubb.QuoteForm.Mvc.QuoteForm.gubb", "Win32", "Forms/QuoteForm.css", "font-size: 22px",
            "font-size: 23px", "Forms/QuoteForm.Mvc.html", null, null);
        yield return Case("Quote MVVM", "QuoteForm.Mvvm", "Gubb.QuoteForm.Mvvm.csproj", "QuoteForm.gubb",
            "Gubb.QuoteForm.Mvvm.QuoteForm.gubb", "Win32", "Forms/QuoteForm.css", "font-size: 22px",
            "font-size: 23px", "Forms/QuoteForm.Mvvm.html", "QuoteFormBindings", "Gubb.QuoteForm.Mvvm.QuoteFormBindings");
    }

    [TestCaseSource(nameof(MatchedConsumers))]
    [Explicit("Uses the matched local Gubb package feed and performs bounded MSBuild build/publish operations.")]
    public async Task PackageCopyOutBuildPublishesAndRecoversWithoutLosingLastGoodOutputs(Consumer consumer)
    {
        string feed = Environment.GetEnvironmentVariable("GUBB_PACKAGE_FEED") ?? string.Empty;
        Assert.That(Directory.Exists(feed), Is.True, $"Set GUBB_PACKAGE_FEED to the matched local package feed: {feed}");
        Assert.That(OperatingSystem.IsWindows(), Is.True, "These cases exercise the documented Windows package-consumer defaults.");

        string repository = FindRepositoryRoot();
        using var temporary = new TemporaryDirectory();
        string sourceDirectory = Path.Combine(repository, "samples", consumer.SourceDirectory);
        string projectDirectory = Path.Combine(temporary.Path, "samples", consumer.DestinationDirectory);
        CopyRecipeInputs(sourceDirectory, projectDirectory, consumer);
        File.Copy(Path.Combine(repository, "global.json"), Path.Combine(temporary.Path, "global.json"));
        string projectFile = Path.Combine(projectDirectory, consumer.ProjectFile);
        AssertDefaultPackageVersion(projectFile);
        Assert.That(Directory.EnumerateFiles(temporary.Path, "Directory.Build.*", SearchOption.AllDirectories), Is.Empty);

        string tfm = consumer.Platform == "Win32" ? "net10.0-windows" : "net10.0";
        string runtime = consumer.Platform == "Wayland" ? "linux-x64" : "win-x64";
        string generated = Path.Combine(projectDirectory, "obj", "Release", tfm, runtime, consumer.OutputFile);
        string output = Path.Combine(projectDirectory, "bin", "Release", tfm, runtime, "publish");
        string assemblyPath = Path.Combine(output, Path.GetFileNameWithoutExtension(consumer.ProjectFile) + ".dll");

        ProcessResult initialBuild = await RunBuildAsync(projectDirectory, projectFile, feed, runtime);
        Assert.That(initialBuild.ExitCode, Is.Zero, initialBuild.Output);
        Assert.That(File.Exists(generated), Is.True, $"Build did not create {generated}.\n{initialBuild.Output}");
        AssertAssetsUseMatchedPackage(Path.Combine(projectDirectory, "obj", "project.assets.json"), consumer.PackageId);

        ProcessResult initialPublish = await RunPublishAsync(projectDirectory, projectFile, feed, runtime);
        Assert.That(initialPublish.ExitCode, Is.Zero, initialPublish.Output);
        Assert.That(File.Exists(assemblyPath), Is.True, $"Publish did not create {assemblyPath}.\n{initialPublish.Output}");
        AssertPublishedPackageBoundary(output, consumer.PackageId);
        AssertManifestMatches(assemblyPath, consumer.ResourceName, generated, consumer.BindingType);
        string[] generatedHelpers = FindGeneratedHelpers(projectDirectory, tfm, runtime, consumer.BindingClass);
        if (consumer.BindingClass is not null)
        {
            Assert.That(generatedHelpers, Has.Length.EqualTo(1), "The generated binding helper must be emitted once.");
            if (consumer.Name == "ShippingBilling.Binding")
                await AssertShippingDesignTimeIncludesExistingHelperAsync(projectDirectory, projectFile, feed,
                    runtime, generated, generatedHelpers.Single());
        }

        string editedInput = Path.Combine(projectDirectory, consumer.EditFile);
        string originalText = File.ReadAllText(editedInput);
        string editedText = ReplaceExactlyOnce(originalText, consumer.EditFrom, consumer.EditTo);
        File.WriteAllText(editedInput, editedText);
        ProcessResult editedBuild = await RunBuildAsync(projectDirectory, projectFile, feed, runtime);
        Assert.That(editedBuild.ExitCode, Is.Zero, editedBuild.Output);
        byte[] editedForm = File.ReadAllBytes(generated);
        Assert.That(editedForm, Is.Not.EqualTo(ReadResource(assemblyPath, consumer.ResourceName)),
            "A normal incremental build must regenerate the compiled form after its source changes.");
        AssertAssetsUseMatchedPackage(Path.Combine(projectDirectory, "obj", "project.assets.json"), consumer.PackageId);

        Dictionary<string, byte[]> lastGood = SnapshotOutputs(generated, generatedHelpers, assemblyPath);
        string malformedInput = Path.Combine(projectDirectory, consumer.MalformedFile);
        string validBeforeMalformed = File.ReadAllText(malformedInput);
        File.WriteAllText(malformedInput, consumer.InjectMalformed(validBeforeMalformed));
        ProcessResult malformedBuild = await RunBuildAsync(projectDirectory, projectFile, feed, runtime);
        Assert.That(malformedBuild.ExitCode, Is.Not.Zero, malformedBuild.Output);
        Assert.That(malformedBuild.Output, Does.Contain(Path.GetFileName(consumer.MalformedFile)),
            "The parser diagnostic must identify the malformed form input.");
        AssertSnapshot(lastGood);

        File.WriteAllText(malformedInput, validBeforeMalformed);
        ProcessResult recoveredBuild = await RunBuildAsync(projectDirectory, projectFile, feed, runtime);
        Assert.That(recoveredBuild.ExitCode, Is.Zero, recoveredBuild.Output);
        Assert.That(File.ReadAllBytes(generated), Is.EqualTo(editedForm));
        ProcessResult recoveredPublish = await RunPublishAsync(projectDirectory, projectFile, feed, runtime);
        Assert.That(recoveredPublish.ExitCode, Is.Zero, recoveredPublish.Output);
        Assert.That(File.ReadAllBytes(assemblyPath), Is.Not.EqualTo(lastGood[assemblyPath]),
            "Publishing the edited form must replace the previous application assembly.");
        AssertPublishedPackageBoundary(output, consumer.PackageId);
        AssertManifestMatches(assemblyPath, consumer.ResourceName, generated, consumer.BindingType);
        if (consumer.BindingClass is not null)
            Assert.That(FindGeneratedHelpers(projectDirectory, tfm, runtime, consumer.BindingClass), Has.Length.EqualTo(1));
    }

    private static void CopyRecipeInputs(string source, string destination, Consumer consumer)
    {
        Directory.CreateDirectory(destination);
        Copy(source, destination, consumer.ProjectFile);
        switch (consumer.Name)
        {
            case "ShippingBilling.Binding":
                foreach (string file in new[] { "Program.cs", "ShippingBillingForm.cs", "Form.html", "Form.css", "Address.html" }) Copy(source, destination, file);
                break;
            case "Counter Win32":
            case "Counter Wayland":
                foreach (string file in new[] { "Program.cs", "../Shared/Counter/CounterForm.cs", "Properties/launchSettings.json", "../Shared/Counter/CounterForm.html" })
                {
                    string actualSource = file.StartsWith("../", StringComparison.Ordinal)
                        ? Path.GetFullPath(Path.Combine(source, file)) : Path.Combine(source, file);
                    string relativeDestination = file.StartsWith("../Shared/Counter/", StringComparison.Ordinal)
                        ? (file.EndsWith(".html", StringComparison.Ordinal) ? "Forms/" : string.Empty) + Path.GetFileName(file) : file;
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(destination, relativeDestination))!);
                    File.Copy(actualSource, Path.Combine(destination, relativeDestination));
                }
                break;
            default:
                foreach (string file in new[]
                {
                    "Program.cs", "QuotePricing.cs", "Properties/launchSettings.json",
                    "QuoteForm.Direct.html", "QuoteForm.Mvc.html", "QuoteForm.Mvvm.html", "QuoteFields.html", "QuoteForm.css"
                })
                {
                    string sourceFile = file is "QuotePricing.cs" or "QuoteForm.Direct.html" or "QuoteForm.Mvc.html" or "QuoteForm.Mvvm.html" or "QuoteFields.html" or "QuoteForm.css"
                        ? Path.Combine(source, "..", "Shared", "QuoteForm", file)
                        : Path.Combine(source, file);
                    string destinationFile = file.EndsWith(".html", StringComparison.Ordinal) || file.EndsWith(".css", StringComparison.Ordinal)
                        ? Path.Combine("Forms", Path.GetFileName(file)) : file;
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(destination, destinationFile))!);
                    File.Copy(Path.GetFullPath(sourceFile), Path.Combine(destination, destinationFile));
                }
                break;
        }
    }

    private static void Copy(string source, string destination, string relative)
    {
        string target = Path.Combine(destination, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(Path.Combine(source, relative), target);
    }

    private static void AssertDefaultPackageVersion(string projectFile)
    {
        XDocument project = XDocument.Load(projectFile);
        string? defaultVersion = project.Descendants("GubbPackageVersion")
            .Where(element => element.Attribute("Condition")?.Value.Contains("'$(GubbPackageVersion)' == ''", StringComparison.Ordinal) == true)
            .Select(element => element.Value.Trim()).SingleOrDefault();
        Assert.That(defaultVersion, Is.EqualTo(PackageVersion), "The copied project must use its actual matched default without an override.");
    }

    private static void AssertAssetsUseMatchedPackage(string assetsPath, string packageId)
    {
        using JsonDocument assets = JsonDocument.Parse(File.ReadAllBytes(assetsPath));
        JsonElement libraries = assets.RootElement.GetProperty("libraries");
        string exact = packageId + "/" + PackageVersion;
        Assert.That(libraries.EnumerateObject().Select(item => item.Name), Does.Contain(exact));
        Assert.That(libraries.EnumerateObject().Where(item => item.Value.GetProperty("type").GetString() == "project"), Is.Empty,
            "Package copy-out must not restore Gubb source projects.");
    }

    private static void AssertPublishedPackageBoundary(string output, string packageId)
    {
        Assert.That(Directory.GetFiles(output).Select(Path.GetFileName), Does.Not.Contain("Gubb.Build.dll"));
        Assert.That(Directory.GetFiles(output).Select(Path.GetFileName), Does.Not.Contain("Gubb.Html.dll"));
        string deps = File.ReadAllText(Directory.GetFiles(output, "*.deps.json").Single());
        Assert.That(deps, Does.Contain(packageId + "/" + PackageVersion));
        Assert.That(deps, Does.Not.Contain("Gubb.Build/"));
        Assert.That(deps, Does.Not.Contain("Gubb.Html/"));
        Assert.That(deps, Does.Not.Contain("Gubb.Compiler/"));
    }

    private static void AssertManifestMatches(string assemblyPath, string resourceName, string generatedPath, string? bindingType)
    {
        Assert.That(ReadResource(assemblyPath, resourceName), Is.EqualTo(File.ReadAllBytes(generatedPath)),
            $"Published resource {resourceName} differs from the generated .gubb file.");
        if (bindingType is null) return;

        var context = new AssemblyLoadContext("package-form-inspection-" + Guid.NewGuid().ToString("N"), isCollectible: true);
        try
        {
            using var image = new MemoryStream(File.ReadAllBytes(assemblyPath));
            Assembly assembly = context.LoadFromStream(image);
            Assert.That(assembly.GetTypes().Count(type => type.FullName == bindingType), Is.EqualTo(1),
                $"Published helper {bindingType} must occur exactly once.");
        }
        finally
        {
            context.Unload();
        }
    }

    private static byte[] ReadResource(string assemblyPath, string resourceName)
    {
        var context = new AssemblyLoadContext("package-form-resource-" + Guid.NewGuid().ToString("N"), isCollectible: true);
        try
        {
            using var image = new MemoryStream(File.ReadAllBytes(assemblyPath));
            Assembly assembly = context.LoadFromStream(image);
            using Stream stream = assembly.GetManifestResourceStream(resourceName)
                ?? throw new AssertionException($"Published assembly is missing resource '{resourceName}'.");
            using var bytes = new MemoryStream();
            stream.CopyTo(bytes);
            return bytes.ToArray();
        }
        finally
        {
            context.Unload();
        }
    }

    private static string[] FindGeneratedHelpers(string projectDirectory, string tfm, string runtime, string? helper,
        string configuration = "Release")
    {
        if (helper is null) return [];
        string className = helper.Split('.').Last();
        string intermediate = Path.Combine(projectDirectory, "obj", configuration, tfm, runtime);
        if (!Directory.Exists(intermediate)) return [];
        return Directory.GetFiles(intermediate, "*.cs", SearchOption.TopDirectoryOnly)
            .Where(path => File.ReadAllText(path).Contains($"class {className}", StringComparison.Ordinal))
            .ToArray();
    }

    private static Dictionary<string, byte[]> SnapshotOutputs(string generated, IEnumerable<string> helpers, string assembly)
    {
        var paths = new[] { generated, assembly }.Concat(helpers).Distinct(StringComparer.OrdinalIgnoreCase);
        return paths.ToDictionary(path => path, File.ReadAllBytes, StringComparer.OrdinalIgnoreCase);
    }

    private static void AssertSnapshot(IReadOnlyDictionary<string, byte[]> expected)
    {
        foreach ((string path, byte[] bytes) in expected)
            Assert.That(File.ReadAllBytes(path), Is.EqualTo(bytes), $"A failed build changed last-good output {path}.");
    }

    private static string ReplaceExactlyOnce(string source, string oldValue, string newValue)
    {
        int first = source.IndexOf(oldValue, StringComparison.Ordinal);
        Assert.That(first, Is.GreaterThanOrEqualTo(0), $"Expected edit text was not present: {oldValue}");
        Assert.That(source.IndexOf(oldValue, first + oldValue.Length, StringComparison.Ordinal), Is.EqualTo(-1),
            $"Expected edit text must occur once: {oldValue}");
        return source[..first] + newValue + source[(first + oldValue.Length)..];
    }

    private static async Task<ProcessResult> RunBuildAsync(string directory, string project, string feed, string runtime) =>
        await RunMsbuildOrDotnetAsync(directory, project, feed, "Build", runtime);

    private static async Task<ProcessResult> RunPublishAsync(string directory, string project, string feed, string runtime) =>
        await RunMsbuildOrDotnetAsync(directory, project, feed, "Publish", runtime);

    private static async Task AssertShippingDesignTimeIncludesExistingHelperAsync(
        string directory, string project, string feed, string runtime, string generatedForm, string generatedHelper)
    {
        byte[] originalProjectBytes = File.ReadAllBytes(project);
        FileSnapshot[] releaseOutputs = SnapshotFiles(generatedForm, generatedHelper);

        string[] releaseCompile = await RunDesignTimeCompileQueryAsync(directory, project, feed, "Release", runtime);
        AssertContainsExactlyOnce(releaseCompile, generatedHelper, directory,
            "Release design-time compile must include the existing helper exactly once.");
        AssertSnapshots(releaseOutputs);

        try
        {
            XDocument document = XDocument.Load(project);
            XElement form = document.Descendants("GubbForm")
                .Single(element => element.Attribute("Include")?.Value == "Form.html");
            form.Attribute("BindingClass")!.Remove();
            document.Save(project);

            string[] withoutBinding = await RunDesignTimeCompileQueryAsync(directory, project, feed, "Release", runtime);
            Assert.That(ResolveCompilePaths(withoutBinding, directory).Count(path =>
                string.Equals(path, Path.GetFullPath(generatedHelper), StringComparison.OrdinalIgnoreCase)), Is.Zero,
                "Removing BindingClass must exclude the stale Release helper.");
            AssertSnapshots(releaseOutputs);

            File.WriteAllBytes(project, originalProjectBytes);
            document = XDocument.Load(project);
            form = document.Descendants("GubbForm")
                .Single(element => element.Attribute("Include")?.Value == "Form.html");
            form.SetAttributeValue("OutputFile", "ShippingBilling.Binding.Renamed.gubb");
            document.Save(project);

            string[] renamedOutput = await RunDesignTimeCompileQueryAsync(directory, project, feed, "Release", runtime);
            Assert.That(ResolveCompilePaths(renamedOutput, directory).Count(path =>
                string.Equals(path, Path.GetFullPath(generatedHelper), StringComparison.OrdinalIgnoreCase)), Is.Zero,
                "Renaming OutputFile must not select the helper left at the previous output path.");
            AssertSnapshots(releaseOutputs);
        }
        finally
        {
            File.WriteAllBytes(project, originalProjectBytes);
        }

        Assert.That(File.ReadAllBytes(project), Is.EqualTo(originalProjectBytes),
            "The copied project must be restored byte-for-byte after metadata mutations.");

        string debugOutputDirectory = Path.Combine(directory, "obj", "Debug", "net10.0-windows", runtime);
        string debugForm = Path.Combine(debugOutputDirectory, Path.GetFileName(generatedForm));
        Assert.That(File.Exists(debugForm), Is.False, "The Debug form output must not exist before design-time evaluation.");
        Assert.That(FindGeneratedHelpers(directory, "net10.0-windows", runtime, "ShippingBilling.Binding.FormBindings", "Debug"),
            Is.Empty, "There must be no Debug helper for the Release design-time target to substitute.");
        string[] debugCompile = await RunDesignTimeCompileQueryAsync(directory, project, feed, "Debug", runtime);
        Assert.That(ResolveCompilePaths(debugCompile, directory).Count(path =>
            string.Equals(path, Path.GetFullPath(generatedHelper), StringComparison.OrdinalIgnoreCase)), Is.Zero,
            "Debug design-time compile must not use the Release helper.");
        Assert.That(File.Exists(debugForm), Is.False, "Design-time evaluation must not generate the Debug form.");
        Assert.That(FindGeneratedHelpers(directory, "net10.0-windows", runtime, "ShippingBilling.Binding.FormBindings", "Debug"),
            Is.Empty, "Design-time evaluation must not generate a Debug helper.");
        AssertSnapshots(releaseOutputs);
    }

    private static async Task<string[]> RunDesignTimeCompileQueryAsync(
        string directory, string project, string feed, string configuration, string runtime)
    {
        string executable = Environment.GetEnvironmentVariable("GUBB_FULL_MSBUILD_EXE") ?? string.Empty;
        Assert.That(File.Exists(executable), Is.True,
            $"Set GUBB_FULL_MSBUILD_EXE to the matched full MSBuild executable: {executable}");
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        start.Environment["GUBB_PACKAGE_FEED"] = feed;
        start.ArgumentList.Add(project);
        start.ArgumentList.Add("/t:IncludeExistingGubbStarterBindingsForDesignTime");
        start.ArgumentList.Add("/p:DesignTimeBuild=true");
        start.ArgumentList.Add("/p:Configuration=" + configuration);
        start.ArgumentList.Add("/p:RuntimeIdentifier=" + runtime);
        start.ArgumentList.Add("/getItem:Compile");
        start.ArgumentList.Add("/nologo");
        start.ArgumentList.Add("/verbosity:minimal");

        using Process process = Process.Start(start) ?? throw new InvalidOperationException("Could not start full MSBuild.");
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            throw new TimeoutException("Full MSBuild design-time query timed out after two minutes.");
        }
        string output = (await stdout) + (await stderr);
        Assert.That(process.ExitCode, Is.Zero, output);
        Assert.That(output, Does.Not.Contain("compile-html").And.Not.Contain("preflight-html"),
            "Design-time evaluation must not invoke the form generator.");
        return ReadCompileItems(output);
    }

    private static string[] ReadCompileItems(string output)
    {
        for (int start = output.IndexOf('{'); start >= 0; start = output.IndexOf('{', start + 1))
        {
            try
            {
                byte[] json = Encoding.UTF8.GetBytes(output[start..]);
                var reader = new Utf8JsonReader(json);
                using JsonDocument document = JsonDocument.ParseValue(ref reader);
                if (document.RootElement.TryGetProperty("Items", out JsonElement items) &&
                    items.TryGetProperty("Compile", out JsonElement compile))
                    return compile.EnumerateArray().Select(item =>
                        item.TryGetProperty("FullPath", out JsonElement fullPath) ? fullPath.GetString()! :
                        item.GetProperty("Identity").GetString()!).ToArray();
            }
            catch (JsonException)
            {
                // MSBuild may print diagnostics before the JSON result.
            }
        }
        throw new AssertionException("Full MSBuild did not return a JSON Compile item list.");
    }

    private static string[] ResolveCompilePaths(IEnumerable<string> compileItems, string directory) =>
        compileItems.Select(path => Path.GetFullPath(path, directory)).ToArray();

    private static void AssertContainsExactlyOnce(IEnumerable<string> compileItems, string expected, string directory, string message)
    {
        string fullPath = Path.GetFullPath(expected);
        Assert.That(ResolveCompilePaths(compileItems, directory).Count(path =>
            string.Equals(path, fullPath, StringComparison.OrdinalIgnoreCase)), Is.EqualTo(1), message);
    }

    private static FileSnapshot[] SnapshotFiles(params string[] paths) => paths.Select(path =>
        new FileSnapshot(path, File.ReadAllBytes(path), File.GetLastWriteTimeUtc(path))).ToArray();

    private static void AssertSnapshots(IEnumerable<FileSnapshot> snapshots)
    {
        foreach (FileSnapshot snapshot in snapshots)
        {
            Assert.That(File.ReadAllBytes(snapshot.Path), Is.EqualTo(snapshot.Bytes),
                $"Design-time evaluation changed output bytes: {snapshot.Path}");
            Assert.That(File.GetLastWriteTimeUtc(snapshot.Path), Is.EqualTo(snapshot.LastWriteTimeUtc),
                $"Design-time evaluation changed output timestamp: {snapshot.Path}");
        }
    }

    private static async Task<ProcessResult> RunMsbuildOrDotnetAsync(string directory, string project, string feed, string target, string? runtime)
    {
        string? msbuild = Environment.GetEnvironmentVariable("GUBB_FULL_MSBUILD_EXE");
        string executable = string.IsNullOrWhiteSpace(msbuild) ? "dotnet" : msbuild;
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        start.Environment["GUBB_PACKAGE_FEED"] = feed;
        if (string.IsNullOrWhiteSpace(msbuild))
        {
            start.ArgumentList.Add(target.Equals("Build", StringComparison.Ordinal) ? "build" : "publish");
            start.ArgumentList.Add(project);
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add("Release");
            if (runtime is not null)
            {
                start.ArgumentList.Add("-r");
                start.ArgumentList.Add(runtime);
            }
            start.ArgumentList.Add("--self-contained");
            start.ArgumentList.Add("false");
        }
        else
        {
            Assert.That(File.Exists(msbuild), Is.True, $"GUBB_FULL_MSBUILD_EXE does not exist: {msbuild}");
            start.ArgumentList.Add(project);
            start.ArgumentList.Add("/restore");
            start.ArgumentList.Add("/target:" + target);
            start.ArgumentList.Add("/property:Configuration=Release");
            if (runtime is not null) start.ArgumentList.Add("/property:RuntimeIdentifier=" + runtime);
            start.ArgumentList.Add("/property:SelfContained=false");
            start.ArgumentList.Add("/nologo");
            start.ArgumentList.Add("/verbosity:minimal");
        }

        using Process process = Process.Start(start) ?? throw new InvalidOperationException($"Could not start {executable}.");
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            throw new TimeoutException($"{executable} {target} timed out after five minutes. Output: {(await stdout) + (await stderr)}");
        }
        return new ProcessResult(process.ExitCode, (await stdout) + (await stderr));
    }

    private static string FindRepositoryRoot()
    {
        for (DirectoryInfo? current = new(AppContext.BaseDirectory); current is not null; current = current.Parent)
            if (File.Exists(Path.Combine(current.FullName, "Gubb.slnx"))) return current.FullName;
        throw new DirectoryNotFoundException("Could not locate Gubb.slnx from the test output directory.");
    }

    private static TestCaseData Case(string name, string sourceDirectory, string projectFile, string outputFile,
        string resourceName, string platform, string editFile, string editFrom, string editTo, string malformedFile,
        string? bindingClass, string? bindingType) => new TestCaseData(new Consumer(name, sourceDirectory, sourceDirectory,
            projectFile, outputFile, resourceName, platform, platform == "Win32" ? "Gubb.Windows" : "Gubb.Wayland",
            editFile, editFrom, editTo, malformedFile, bindingClass, bindingType))
        .SetName($"PackageForm_{name.Replace(' ', '_')}_BuildPublishAndRecover");

    public sealed record Consumer(string Name, string SourceDirectory, string DestinationDirectory, string ProjectFile,
        string OutputFile, string ResourceName, string Platform, string PackageId, string EditFile,
        string EditFrom, string EditTo, string MalformedFile, string? BindingClass, string? BindingType)
    {
        internal string InjectMalformed(string source) => MalformedFile.EndsWith(".css", StringComparison.OrdinalIgnoreCase)
            ? source + "\n#package-malformed { width: calc(1px +); }\n"
            : source + "\n<style>#package-malformed { width: calc(1px +); }</style>\n";
    }

    private sealed record ProcessResult(int ExitCode, string Output);
    private sealed record FileSnapshot(string Path, byte[] Bytes, DateTime LastWriteTimeUtc);

    private sealed class TemporaryDirectory : IDisposable
    {
        private static readonly string OwnedParent = System.IO.Path.GetFullPath(System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "Gubb.Project.Tests", "PackageFormBuildAcceptanceTests"));

        internal TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(OwnedParent, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        internal string Path { get; }

        public void Dispose()
        {
            string resolved = System.IO.Path.GetFullPath(Path);
            if (!string.Equals(System.IO.Path.GetDirectoryName(resolved), OwnedParent, StringComparison.OrdinalIgnoreCase) ||
                !Guid.TryParseExact(System.IO.Path.GetFileName(resolved), "N", out _))
                throw new InvalidOperationException($"Refusing to delete an unowned package acceptance directory: {resolved}");
            if (Directory.Exists(resolved)) Directory.Delete(resolved, recursive: true);
        }
    }
}
