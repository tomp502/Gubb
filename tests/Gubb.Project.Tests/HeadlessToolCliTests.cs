using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture, NonParallelizable]
public sealed class HeadlessToolCliTests
{
    internal static readonly (string Project, string Html, string Css, string Compiled, string Assembly, string Resource)[] TrackedApplicationAssets =
    [
        ("Calculator", "calculator.html", "calculator.css", "calculator.gubb", "Gubb.Calculator", "Gubb.Calculator.calculator.gubb"),
        ("Calculator", "calculator-instrument.html", "calculator-instrument.css", "calculator-instrument.gubb", "Gubb.Calculator", "Gubb.Calculator.calculator-instrument.gubb"),
        ("Paint", "paint.html", "paint.css", "paint.gubb", "Gubb.Paint", "Gubb.Paint.paint.gubb"),
        ("JobsDesk", "jobs-desk.html", "jobs-desk.css", "jobs-desk.gubb", "Gubb.JobsDesk", "Gubb.JobsDesk.jobs-desk.gubb"),
        ("LiveDashboard", "dashboard.html", "dashboard.css", "dashboard.gubb", "Gubb.LiveDashboard", "Gubb.LiveDashboard.dashboard.gubb"),
        ("LiveDashboard", "benchmark-panel.html", "benchmark-panel.css", "benchmark-panel.gubb", "Gubb.LiveDashboard", "Gubb.LiveDashboard.benchmark-panel.gubb"),
        ("LiveDashboard", "timing-monitor.html", "timing-monitor.css", "timing-monitor.gubb", "Gubb.LiveDashboard", "Gubb.LiveDashboard.timing-monitor.gubb")
    ];

    [Test]
    public async Task BuildGeneratesCompilableRasterExpectationsFromTemporaryInputs()
    {
        using var temporary = new TemporaryDirectory();
        string assets = Directory.CreateDirectory(Path.Combine(temporary.Path, "assets")).FullName;
        byte[] rasterA = [0, 1, 2, 3, 255];
        byte[] rasterB = [9, 8, 7];
        File.WriteAllBytes(Path.Combine(assets, "RasterA.png"), rasterA);
        File.WriteAllBytes(Path.Combine(assets, "RasterB.png"), rasterB);
        string generated = Path.Combine(temporary.Path, "RasterExpectation.g.cs");

        CliResult result = await InvokeEntryPointAsync("Gubb.Build", "generate-raster-expectations", assets, generated);

        Assert.That(result.ExitCode, Is.EqualTo(0), result.StandardError);
        string source = File.ReadAllText(generated);
        Assert.That(source, Does.Contain($"RasterALength = {rasterA.Length}"));
        Assert.That(source, Does.Contain($"RasterASha256 = \"{Convert.ToHexString(SHA256.HashData(rasterA))}\""));
        Assert.That(source, Does.Contain($"RasterBLength = {rasterB.Length}"));
        Assert.That(source, Does.Contain($"RasterBSha256 = \"{Convert.ToHexString(SHA256.HashData(rasterB))}\""));

        var syntax = CSharpSyntaxTree.ParseText(source);
        var references = TrustedPlatformReferences();
        var compilation = CSharpCompilation.Create("RasterExpectationFixture", [syntax], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var emit = compilation.Emit(new MemoryStream());
        Assert.That(emit.Success, Is.True, string.Join(Environment.NewLine, emit.Diagnostics));
    }

    [Test]
    public async Task BuildPreflightReportsInputOutputAliasWithoutWritingFiles()
    {
        using var temporary = new TemporaryDirectory();
        Directory.CreateDirectory(temporary.Path);
        string html = Path.Combine(temporary.Path, "page.html");
        const string content = "<div class=\"fixture\"><label id=\"message\">Safe preflight</label></div>";
        File.WriteAllText(html, content);
        string intermediate = Path.Combine(temporary.Path, "obj", "Release", "net10.0");

        CliResult result = await InvokeEntryPointAsync("Gubb.Build", "preflight-html",
            "--project-root", temporary.Path, "--intermediate-root", intermediate,
            "--form", html, html);

        Assert.That(result.ExitCode, Is.EqualTo(1));
        Assert.That(result.StandardError, Does.Contain("aliases HTML source"));
        Assert.That(File.ReadAllText(html), Is.EqualTo(content));
        Assert.That(Directory.Exists(intermediate), Is.False);
    }

    [Test]
    public async Task BuildPreflightAcceptsDistinctFormsWithoutCreatingAnyOutputs()
    {
        using var temporary = new TemporaryDirectory();
        string firstHtml = Path.Combine(temporary.Path, "first.html");
        string secondHtml = Path.Combine(temporary.Path, "second.html");
        const string firstSource = "<div><label id=\"first\">First</label></div>";
        const string secondSource = "<div><label id=\"second\">Second</label></div>";
        File.WriteAllText(firstHtml, firstSource);
        File.WriteAllText(secondHtml, secondSource);
        string intermediate = Path.Combine(temporary.Path, "obj", "Release", "net10.0");
        string firstOutput = Path.Combine(intermediate, "first.gubb");
        string secondOutput = Path.Combine(intermediate, "second.gubb");

        CliResult result = await InvokeEntryPointAsync("Gubb.Build", "preflight-html",
            "--project-root", temporary.Path, "--intermediate-root", intermediate,
            "--form", firstHtml, firstOutput,
            "--form", secondHtml, secondOutput);

        Assert.That(result.ExitCode, Is.EqualTo(0), result.StandardError);
        Assert.That(result.StandardError, Is.Empty);
        Assert.That(File.ReadAllText(firstHtml), Is.EqualTo(firstSource));
        Assert.That(File.ReadAllText(secondHtml), Is.EqualTo(secondSource));
        Assert.That(File.Exists(firstOutput), Is.False);
        Assert.That(File.Exists(secondOutput), Is.False);
        Assert.That(Directory.Exists(intermediate), Is.False);
    }

    [Test]
    public async Task BuildCompileHtmlWritesOutputReadableByCompiledUiCodec()
    {
        using var temporary = new TemporaryDirectory();
        string html = Path.Combine(temporary.Path, "form.html");
        string output = Path.Combine(temporary.Path, "obj", "form.gubb");
        const string source = "<div class=\"card\"><label id=\"message\">Compiled safely</label></div>";
        File.WriteAllText(html, source);

        CliResult result = await InvokeEntryPointAsync("Gubb.Build", "compile-html", html, output);

        Assert.That(result.ExitCode, Is.EqualTo(0), result.StandardError);
        Assert.That(result.StandardError, Is.Empty);
        Assert.That(result.StandardOutput, Does.Contain("Compiled "));
        Assert.That(File.ReadAllText(html), Is.EqualTo(source));
        using var compiled = File.OpenRead(output);
        var description = Gubb.Compilation.CompiledUiCodec.Read(compiled);
        Assert.That(description.Nodes, Has.Count.GreaterThan(1));
        Assert.That(description.SourceMap, Is.Not.Null);
    }

    [Test]
    public async Task BuildCompileHtmlExpectationMatchesIndependentPublicCompilerAndCodecBytes()
    {
        using var temporary = new TemporaryDirectory();
        string html = Path.Combine(temporary.Path, "form.html");
        string output = Path.Combine(temporary.Path, "obj", "form.gubb");
        string expectation = Path.Combine(temporary.Path, "obj", "form.g.cs");
        const string source = "<div class=\"card\"><label id=\"message\">Expectation output</label></div>";
        File.WriteAllText(html, source);

        CliResult result = await InvokeEntryPointAsync("Gubb.Build", "compile-html", html, output,
            "--expectation", expectation);

        Assert.That(result.ExitCode, Is.EqualTo(0), result.StandardError);
        Assert.That(result.StandardError, Is.Empty);
        Assert.That(File.ReadAllText(html), Is.EqualTo(source));
        byte[] actual = File.ReadAllBytes(output);
        var independentDescription = Gubb.Html.HtmlUiCompiler.Compile(source, html, includeSourceMap: false);
        using var expectedStream = new MemoryStream();
        Gubb.Compilation.CompiledUiCodec.Write(expectedStream, independentDescription);
        byte[] expected = expectedStream.ToArray();
        Assert.That(actual, Is.EqualTo(expected));

        string generated = File.ReadAllText(expectation);
        var syntax = CSharpSyntaxTree.ParseText(generated);
        var compilation = CSharpCompilation.Create("HtmlFormExpectationFixture", [syntax], TrustedPlatformReferences(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var assemblyBytes = new MemoryStream();
        var emit = compilation.Emit(assemblyBytes);
        Assert.That(emit.Success, Is.True, string.Join(Environment.NewLine, emit.Diagnostics));
        Assembly generatedAssembly = Assembly.Load(assemblyBytes.ToArray());
        Type generatedType = generatedAssembly.GetType("Gubb.Playground.Shared.HtmlFormExpectation", throwOnError: true)!;
        Assert.That(generatedType.GetField("Length", BindingFlags.Static | BindingFlags.NonPublic)!.GetRawConstantValue(),
            Is.EqualTo((long)actual.Length));
        Assert.That(generatedType.GetField("Sha256", BindingFlags.Static | BindingFlags.NonPublic)!.GetRawConstantValue(),
            Is.EqualTo(Convert.ToHexString(SHA256.HashData(actual))));
    }

    [Test]
    public async Task BuildRelativeLinkedStylesheetMatchesExplicitCatalogueCompilation()
    {
        using var temporary = new TemporaryDirectory();
        string html = Path.Combine(temporary.Path, "forms", "page.html");
        string css = Path.Combine(temporary.Path, "styles", "base.css");
        string tokens = Path.Combine(temporary.Path, "styles", "tokens.css");
        Directory.CreateDirectory(Path.GetDirectoryName(html)!);
        Directory.CreateDirectory(Path.GetDirectoryName(css)!);
        const string htmlSource = "<link rel=\"stylesheet\" href=\"../styles/base.css\"><div><label id=\"message\">Shared</label></div>";
        const string cssSource = "@import \"tokens.css\"; #message { width: 20px; }";
        const string tokenSource = "#message { height: 7px; }";
        File.WriteAllText(html, htmlSource);
        File.WriteAllText(css, cssSource);
        File.WriteAllText(tokens, tokenSource);
        string relativeOutput = Path.Combine(temporary.Path, "relative.gubb");
        string catalogueOutput = Path.Combine(temporary.Path, "catalogue.gubb");

        CliResult relative = await InvokeEntryPointAsync("Gubb.Build", "compile-html", html, relativeOutput, "--no-source-map", "--project-root", temporary.Path);
        CliResult catalogue = await InvokeEntryPointAsync("Gubb.Build", "compile-html", html, catalogueOutput, "--no-source-map",
            "--document-id", "forms/page.html", "--css", "styles/base.css", css, "--css", "styles/tokens.css", tokens);

        Assert.That(relative.ExitCode, Is.EqualTo(0), relative.StandardError);
        Assert.That(catalogue.ExitCode, Is.EqualTo(0), catalogue.StandardError);
        Assert.That(File.ReadAllBytes(relativeOutput), Is.EqualTo(File.ReadAllBytes(catalogueOutput)));
    }

    [Test]
    public async Task BuildCompileFailureKeepsExistingCompiledAndExpectationBytes()
    {
        using var temporary = new TemporaryDirectory();
        string html = Path.Combine(temporary.Path, "forms", "page.html");
        Directory.CreateDirectory(Path.GetDirectoryName(html)!);
        File.WriteAllText(html, "<link rel=\"stylesheet\" href=\"../styles/bad.css\"><div></div>");
        string css = Path.Combine(temporary.Path, "styles", "bad.css");
        Directory.CreateDirectory(Path.GetDirectoryName(css)!);
        File.WriteAllText(css, "#x { width: nope; }");
        string output = Path.Combine(temporary.Path, "obj", "form.gubb");
        string expectation = Path.Combine(temporary.Path, "obj", "form.g.cs");
        byte[] oldOutput = [0, 4, 8, 12, 255];
        byte[] oldExpectation = Encoding.UTF8.GetBytes("previous expectation\r\n");
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        File.WriteAllBytes(output, oldOutput);
        File.WriteAllBytes(expectation, oldExpectation);

        CliResult result = await InvokeEntryPointAsync("Gubb.Build", "compile-html", html, output,
            "--expectation", expectation, "--project-root", temporary.Path);

        Assert.That(result.ExitCode, Is.EqualTo(1));
        Assert.That(result.StandardError, Does.Contain("bad.css"));
        Assert.That(result.StandardError, Does.Contain("(1,"));
        Assert.That(File.ReadAllBytes(output), Is.EqualTo(oldOutput));
        Assert.That(File.ReadAllBytes(expectation), Is.EqualTo(oldExpectation));
    }

    [Test]
    public async Task BuildProjectRootRejectsLinkedStylesheetOutsideRootAndPreservesPriorOutput()
    {
        using var temporary = new TemporaryDirectory();
        string projectRoot = Path.Combine(temporary.Path, "Project");
        string html = Path.Combine(projectRoot, "Forms", "page.html");
        string outsideCss = Path.Combine(temporary.Path, "styles", "outside.css");
        Directory.CreateDirectory(Path.GetDirectoryName(html)!);
        Directory.CreateDirectory(Path.GetDirectoryName(outsideCss)!);
        File.WriteAllText(html, "<link rel=\"stylesheet\" href=\"../../styles/outside.css\"><div></div>");
        File.WriteAllText(outsideCss, "div { width: 10px; }");
        string output = Path.Combine(temporary.Path, "output.gubb");
        byte[] previous = [0, 7, 0, 7];
        File.WriteAllBytes(output, previous);

        CliResult result = await InvokeEntryPointAsync("Gubb.Build", "compile-html", html, output,
            "--project-root", projectRoot);

        Assert.That(result.ExitCode, Is.EqualTo(1));
        Assert.That(result.StandardError, Does.Contain("escapes the project root"));
        Assert.That(File.ReadAllBytes(output), Is.EqualTo(previous));
    }

    [Test]
    public async Task BuildTwoFormPreflightRejectsOutputAliasAndContainmentConflictsWithoutTouchingPriorArtifacts()
    {
        using var temporary = new TemporaryDirectory();
        string firstHtml = Path.Combine(temporary.Path, "Forms", "Counter", "Form.html");
        string secondHtml = Path.Combine(temporary.Path, "Forms", "Status", "Form.html");
        string sharedCss = Path.Combine(temporary.Path, "Forms", "styles", "shared.css");
        Directory.CreateDirectory(Path.GetDirectoryName(firstHtml)!);
        Directory.CreateDirectory(Path.GetDirectoryName(secondHtml)!);
        Directory.CreateDirectory(Path.GetDirectoryName(sharedCss)!);
        File.WriteAllText(firstHtml, "<link rel=\"stylesheet\" href=\"../styles/shared.css\"><div><label id=\"a\">A</label></div>");
        File.WriteAllText(secondHtml, "<link rel=\"stylesheet\" href=\"../styles/shared.css\"><div><label id=\"b\">B</label></div>");
        File.WriteAllText(sharedCss, "label { color: #123456; }");
        string intermediate = Path.Combine(temporary.Path, "obj", "Release", "net10.0");
        string firstOutput = Path.Combine(intermediate, "CounterForm.gubb");
        string secondOutput = Path.Combine(intermediate, "StatusForm.gubb");
        byte[] oldFirst = [3, 1, 4];
        byte[] oldSecond = [1, 5, 9];
        Directory.CreateDirectory(intermediate);
        File.WriteAllBytes(firstOutput, oldFirst);
        File.WriteAllBytes(secondOutput, oldSecond);

        CliResult alias = await InvokeEntryPointAsync("Gubb.Build", "preflight-html", "--project-root", temporary.Path,
            "--intermediate-root", intermediate, "--form", firstHtml, firstOutput, "--form", secondHtml, firstOutput);
        Assert.That(alias.ExitCode, Is.EqualTo(1));
        Assert.That(alias.StandardError, Does.Contain("alias"));
        Assert.That(File.ReadAllBytes(firstOutput), Is.EqualTo(oldFirst));
        Assert.That(File.ReadAllBytes(secondOutput), Is.EqualTo(oldSecond));

        CliResult outside = await InvokeEntryPointAsync("Gubb.Build", "preflight-html", "--project-root", temporary.Path,
            "--intermediate-root", intermediate, "--form", firstHtml, Path.Combine(temporary.Path, "escape.gubb"),
            "--form", secondHtml, secondOutput);
        Assert.That(outside.ExitCode, Is.EqualTo(1));
        Assert.That(outside.StandardError, Does.Contain("outside IntermediateOutputPath"));
        Assert.That(File.ReadAllBytes(firstOutput), Is.EqualTo(oldFirst));
        Assert.That(File.ReadAllBytes(secondOutput), Is.EqualTo(oldSecond));
    }

    [Test]
    public async Task BuildTwoFormsCompileAgainstOneProjectStylesheetAndRecoverAfterInvalidEdit()
    {
        using var temporary = new TemporaryDirectory();
        string firstHtml = Path.Combine(temporary.Path, "Forms", "Counter", "Form.html");
        string secondHtml = Path.Combine(temporary.Path, "Forms", "Status", "Form.html");
        string sharedCss = Path.Combine(temporary.Path, "Forms", "styles", "shared.css");
        Directory.CreateDirectory(Path.GetDirectoryName(firstHtml)!);
        Directory.CreateDirectory(Path.GetDirectoryName(secondHtml)!);
        Directory.CreateDirectory(Path.GetDirectoryName(sharedCss)!);
        File.WriteAllText(firstHtml, "<link rel=\"stylesheet\" href=\"../styles/shared.css\"><div><label id=\"a\">A</label></div>");
        File.WriteAllText(secondHtml, "<link rel=\"stylesheet\" href=\"../styles/shared.css\"><div><label id=\"b\">B</label></div>");
        File.WriteAllText(sharedCss, "label { color: #123456; }");
        string intermediate = Path.Combine(temporary.Path, "obj", "Release", "net10.0");
        string firstOutput = Path.Combine(intermediate, "CounterForm.gubb");
        string secondOutput = Path.Combine(intermediate, "StatusForm.gubb");
        string[] args = ["--project-root", temporary.Path, "--intermediate-root", intermediate,
            "--form", firstHtml, firstOutput, "--form", secondHtml, secondOutput];
        CliResult preflight = await InvokeEntryPointAsync("Gubb.Build", ["preflight-html", .. args]);
        Assert.That(preflight.ExitCode, Is.EqualTo(0), preflight.StandardError);
        CliResult first = await InvokeEntryPointAsync("Gubb.Build", "compile-html", firstHtml, firstOutput, "--no-source-map", "--project-root", temporary.Path);
        CliResult second = await InvokeEntryPointAsync("Gubb.Build", "compile-html", secondHtml, secondOutput, "--no-source-map", "--project-root", temporary.Path);
        Assert.That(first.ExitCode, Is.EqualTo(0), first.StandardError);
        Assert.That(second.ExitCode, Is.EqualTo(0), second.StandardError);
        byte[] firstGood = File.ReadAllBytes(firstOutput);
        byte[] secondGood = File.ReadAllBytes(secondOutput);
        Assert.That(firstGood, Is.Not.EqualTo(secondGood));

        File.WriteAllText(sharedCss, "label { color: nope; }");
        CliResult failedFirst = await InvokeEntryPointAsync("Gubb.Build", "compile-html", firstHtml, firstOutput, "--no-source-map", "--project-root", temporary.Path);
        Assert.That(failedFirst.ExitCode, Is.EqualTo(1));
        Assert.That(File.ReadAllBytes(firstOutput), Is.EqualTo(firstGood));
        Assert.That(File.ReadAllBytes(secondOutput), Is.EqualTo(secondGood));

        File.WriteAllText(sharedCss, "label { color: #654321; }");
        CliResult recoveredFirst = await InvokeEntryPointAsync("Gubb.Build", "compile-html", firstHtml, firstOutput, "--no-source-map", "--project-root", temporary.Path);
        CliResult recoveredSecond = await InvokeEntryPointAsync("Gubb.Build", "compile-html", secondHtml, secondOutput, "--no-source-map", "--project-root", temporary.Path);
        Assert.That(recoveredFirst.ExitCode, Is.EqualTo(0), recoveredFirst.StandardError);
        Assert.That(recoveredSecond.ExitCode, Is.EqualTo(0), recoveredSecond.StandardError);
        Assert.That(File.ReadAllBytes(firstOutput), Is.Not.EqualTo(firstGood));
        Assert.That(File.ReadAllBytes(secondOutput), Is.Not.EqualTo(secondGood));
    }

    [Test]
    public async Task StarterMsbuildValidationRejectsResourceAndPathConflictsThenAcceptsCorrectedMetadata()
    {
        using var temporary = new TemporaryDirectory();
        string repositoryRoot = FindRepositoryRoot();
        string targets = Path.Combine(repositoryRoot, "samples", "Gubb.Starter", "Gubb.Starter.Build.targets");

        string resourceProject = CreateStarterValidationProject(temporary.Path, "resource", targets,
            "one.gubb", "two.gubb", "Gubb.Duplicate", "Gubb.Duplicate");
        byte[] oneSentinel = [2, 4, 6];
        byte[] twoSentinel = [1, 3, 5];
        string resourceOne = Path.Combine(Path.GetDirectoryName(resourceProject)!, "obj", "Release", "net10.0", "one.gubb");
        string resourceTwo = Path.Combine(Path.GetDirectoryName(resourceProject)!, "obj", "Release", "net10.0", "two.gubb");
        Directory.CreateDirectory(Path.GetDirectoryName(resourceOne)!);
        File.WriteAllBytes(resourceOne, oneSentinel);
        File.WriteAllBytes(resourceTwo, twoSentinel);
        ProcessResult resourceCollision = await RunMsbuildAsync(resourceProject);
        Assert.That(resourceCollision.ExitCode, Is.Not.EqualTo(0));
        Assert.That(resourceCollision.Output, Does.Contain("Duplicate embedded resource name 'Gubb.Duplicate'"));
        Assert.That(File.ReadAllBytes(resourceOne), Is.EqualTo(oneSentinel));
        Assert.That(File.ReadAllBytes(resourceTwo), Is.EqualTo(twoSentinel));

        string aliasProject = CreateStarterValidationProject(temporary.Path, "alias", targets,
            "one.gubb", "one.gubb", "Gubb.One", "Gubb.Two");
        string aliasOutput = Path.Combine(Path.GetDirectoryName(aliasProject)!, "obj", "Release", "net10.0", "one.gubb");
        byte[] aliasSentinel = [8, 6, 7];
        Directory.CreateDirectory(Path.GetDirectoryName(aliasOutput)!);
        File.WriteAllBytes(aliasOutput, aliasSentinel);
        ProcessResult outputAlias = await RunMsbuildAsync(aliasProject);
        Assert.That(outputAlias.ExitCode, Is.Not.EqualTo(0));
        Assert.That(outputAlias.Output, Does.Contain("outputs resolve to the same path"));
        Assert.That(File.ReadAllBytes(aliasOutput), Is.EqualTo(aliasSentinel));

        string escapeProject = CreateStarterValidationProject(temporary.Path, "escape", targets,
            "one.gubb", "../outside.gubb", "Gubb.One", "Gubb.Two");
        string outside = Path.Combine(Path.GetDirectoryName(escapeProject)!, "obj", "Release", "outside.gubb");
        byte[] outsideSentinel = [9, 7, 9];
        Directory.CreateDirectory(Path.GetDirectoryName(outside)!);
        File.WriteAllBytes(outside, outsideSentinel);
        ProcessResult outputEscape = await RunMsbuildAsync(escapeProject);
        Assert.That(outputEscape.ExitCode, Is.Not.EqualTo(0));
        Assert.That(outputEscape.Output, Does.Contain("output must be strictly under IntermediateOutputPath"));
        Assert.That(File.ReadAllBytes(outside), Is.EqualTo(outsideSentinel));

        string correctedProject = CreateStarterValidationProject(temporary.Path, "corrected",
            targets, "one.gubb", "two.gubb", "Gubb.One", "Gubb.Two");
        ProcessResult corrected = await RunMsbuildAsync(correctedProject);
        Assert.That(corrected.ExitCode, Is.EqualTo(0), corrected.Output);
        Assert.That(corrected.Output, Does.Not.Contain(": error "));
    }

    [Test]
    public async Task TrackedApplicationAssetsMatchCompilerOutputAndBuiltAssemblyResources()
    {
        string root = FindRepositoryRoot();
        var assets = TrackedApplicationAssets;

        using var temporary = new TemporaryDirectory();
        foreach (var asset in assets)
        {
            string project = Path.Combine(root, "samples", asset.Project);
            string html = Path.Combine(project, asset.Html);
            string css = Path.Combine(project, asset.Css);
            string checkedIn = Path.Combine(project, asset.Compiled);
            string generated = Path.Combine(temporary.Path, asset.Project + "-" + asset.Compiled);
            CliResult compile = await InvokeEntryPointAsync("Gubb.Build", "compile-html", html, generated, "--no-source-map",
                "--document-id", "samples/" + asset.Project + "/" + asset.Html,
                "--css", "samples/" + asset.Project + "/" + asset.Css, css);

            Assert.That(compile.ExitCode, Is.EqualTo(0), $"{asset.Project}/{asset.Html}: {compile.StandardError}");
            byte[] expected = File.ReadAllBytes(checkedIn);
            byte[] rebuilt = File.ReadAllBytes(generated);
            Assert.That(rebuilt, Is.EqualTo(expected), $"Compiler output differs for {asset.Project}/{asset.Compiled}.");

            Assembly assembly = Assembly.Load(asset.Assembly);
            using Stream resource = assembly.GetManifestResourceStream(asset.Resource)
                ?? throw new AssertionException($"{asset.Assembly} is missing resource '{asset.Resource}'.");
            using var manifest = new MemoryStream();
            resource.CopyTo(manifest);
            Assert.That(manifest.ToArray(), Is.EqualTo(expected), $"Assembly resource differs for {asset.Resource}.");
        }
    }

    [Test]
    public async Task TestScripterHelpAndUnknownCaseReturnBeforeAnyTargetLaunch()
    {
        CliResult help = await InvokeEntryPointAsync("Gubb.TestScripter", "--help");
        Assert.That(help.ExitCode, Is.EqualTo(0));
        Assert.That(help.StandardOutput, Does.Contain("Usage: Gubb.TestScripter"));

        CliResult unknown = await InvokeEntryPointAsync("Gubb.TestScripter", "unknown-case", "--app", "safe-nonexistent-target");
        Assert.That(unknown.ExitCode, Is.EqualTo(2));
        Assert.That(unknown.StandardError, Does.Contain("Unknown test case 'unknown-case'"));
    }

    [Test]
    public async Task CalculatorRejectsRemovedBenchmarkReplayAndReceiptArgumentsBeforeStartup()
    {
        CliResult replay = await InvokeEntryPointAsync("Gubb.Calculator", "--benchmark-replay");
        AssertRemovedCalculatorArgument(replay);

        CliResult receipt = await InvokeEntryPointAsync("Gubb.Calculator", "--receipt", "unused-receipt.json");
        AssertRemovedCalculatorArgument(receipt);
    }

    private static void AssertRemovedCalculatorArgument(CliResult result)
    {
        Assert.That(result.ExitCode, Is.EqualTo(2));
        Assert.That(result.StandardError, Does.Contain("Usage: Gubb.Calculator"));
        Assert.That(result.StandardOutput, Is.Empty);
        Assert.That(result.StandardError, Does.Not.Contain("starting theme:"));
        Assert.That(result.StandardError, Does.Not.Contain("renderer:"));
        Assert.That(result.StandardError, Does.Not.Contain("window"));
    }

    [Test]
    public async Task TestScripterRejectsIncompleteWslgOptionsBeforeCallingTheRunner()
    {
        CliResult result = await InvokeEntryPointAsync("Gubb.TestScripter", "calculator", "--wslg", "--distribution", "",
            "--app", "/safe/app", "--relay", "/safe/relay");

        Assert.That(result.ExitCode, Is.EqualTo(2));
        Assert.That(result.StandardError, Does.Contain("--distribution requires a named WSL distribution"));
    }

    [Test]
    public async Task TestScripterRejectsChildArgumentsForOrdinarySampleStartupBeforeLaunching()
    {
        CliResult result = await InvokeEntryPointAsync("Gubb.TestScripter", "sample-startup", "--app",
            @"C:\safe\missing-sample.exe", "--", "--ui", "csharp");

        Assert.That(result.ExitCode, Is.EqualTo(2));
        Assert.That(result.StandardError, Does.Contain(
            "The sample-startup case accepts no child arguments; it must exercise the sample's normal launch route."));
    }

    [TestCase("--not-a-catalogue-mode")]
    [TestCase("--frame-proof")]
    [TestCase("--app-vulkan")]
    [TestCase("--two-windows")]
    [TestCase("--post-result")]
    public async Task TestScripterRejectsUnsupportedCatalogueStartupModesBeforeLaunching(string mode)
    {
        CliResult result = await InvokeEntryPointAsync("Gubb.TestScripter", "catalogue-startup", "--app",
            @"C:\safe\missing-playground.exe", "--", mode);

        Assert.That(result.ExitCode, Is.EqualTo(2));
        Assert.That(result.StandardError, Does.Contain($"'{mode}' is not a supported Win32 catalogue startup mode."));
    }

    [Test]
    public async Task TestScripterRejectsStartupCasesOnTheWrongHostRouteBeforeLaunching()
    {
        CliResult wslgCaseOnWin32 = await InvokeEntryPointAsync("Gubb.TestScripter", "wslg-sample-startup", "--app",
            @"C:\safe\missing-playground.exe");
        Assert.That(wslgCaseOnWin32.ExitCode, Is.EqualTo(2));
        Assert.That(wslgCaseOnWin32.StandardError, Does.Contain("The wslg-sample-startup case requires the WSLg target form."));

        CliResult win32CaseOnWslg = await InvokeEntryPointAsync("Gubb.TestScripter", "sample-startup", "--wslg",
            "--distribution", "safe-distro", "--app", "/safe/missing-playground", "--relay", "/safe/missing-relay");
        Assert.That(win32CaseOnWslg.ExitCode, Is.EqualTo(2));
        Assert.That(win32CaseOnWslg.StandardError, Does.Contain(
            "The sample-startup case requires Win32 because the current authenticated geometry route reads Win32 windows only."));
    }

    [Test]
    public async Task TestScripterRejectsUnsupportedOrMissingWslgCatalogueModeBeforeLaunching()
    {
        string[] target = ["--wslg", "--distribution", "safe-distro", "--app", "/safe/missing-playground", "--relay", "/safe/missing-relay"];

        CliResult missing = await InvokeEntryPointAsync("Gubb.TestScripter", ["wslg-catalogue-startup", .. target]);
        Assert.That(missing.ExitCode, Is.EqualTo(2));
        Assert.That(missing.StandardError, Does.Contain(
            "The wslg-catalogue-startup case accepts exactly one checked-in Wayland catalogue mode."));

        CliResult unsupported = await InvokeEntryPointAsync("Gubb.TestScripter",
            ["wslg-catalogue-startup", .. target, "--", "--font-label"]);
        Assert.That(unsupported.ExitCode, Is.EqualTo(2));
        Assert.That(unsupported.StandardError, Does.Contain(
            "'--font-label' is not a supported Wayland catalogue startup mode."));
    }

    [Test]
    public async Task TestScripterRejectsOrdinaryPlaygroundStartupBecauseItCanOpenMultipleWindows()
    {
        CliResult result = await InvokeEntryPointAsync("Gubb.TestScripter", "sample-startup", "--app",
            @"C:\safe\Gubb.Playground.Win32.exe");

        Assert.That(result.ExitCode, Is.EqualTo(2));
        Assert.That(result.StandardError, Does.Contain(
            "The Playground ordinary route can open multiple windows; use catalogue-startup with a supported single-window mode."));
    }

    private static async Task<CliResult> InvokeEntryPointAsync(string assemblyName, params string[] arguments)
    {
        TextWriter originalOut = Console.Out;
        TextWriter originalError = Console.Error;
        using var capturedOut = new StringWriter();
        using var capturedError = new StringWriter();
        try
        {
            Console.SetOut(capturedOut);
            Console.SetError(capturedError);
            MethodInfo entryPoint = Assembly.Load(assemblyName).EntryPoint
                ?? throw new InvalidOperationException($"{assemblyName} has no entry point.");
            object? result = entryPoint.Invoke(null, [arguments]);
            int exitCode = result switch
            {
                int code => code,
                Task<int> task => await task,
                Task task => await CompleteAsync(task),
                _ => 0
            };
            return new CliResult(exitCode, capturedOut.ToString(), capturedError.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    private static string FindRepositoryRoot()
    {
        for (DirectoryInfo? current = new(AppContext.BaseDirectory); current is not null; current = current.Parent)
            if (File.Exists(Path.Combine(current.FullName, "Gubb.slnx"))) return current.FullName;
        throw new DirectoryNotFoundException("Could not locate Gubb.slnx from the test output directory.");
    }

    private static string CreateStarterValidationProject(string root, string name, string targets,
        string firstOutput, string secondOutput, string firstResource, string secondResource)
    {
        string directory = Path.Combine(root, "msbuild", name);
        string forms = Path.Combine(directory, "Forms");
        string intermediate = Path.Combine(directory, "obj", "Release", "net10.0");
        Directory.CreateDirectory(forms);
        string firstInput = Path.Combine(forms, "first.html");
        string secondInput = Path.Combine(forms, "second.html");
        File.WriteAllText(firstInput, "<div></div>");
        File.WriteAllText(secondInput, "<div></div>");
        string firstResolvedOutput = Path.GetFullPath(Path.Combine(intermediate, firstOutput));
        string secondResolvedOutput = Path.GetFullPath(Path.Combine(intermediate, secondOutput));
        string projectFile = Path.Combine(directory, "Validation.proj");
        string project = $"""
            <Project>
              <PropertyGroup>
                <IntermediateOutputPath>obj/Release/net10.0/</IntermediateOutputPath>
                <IntermediateRoot>{Xml(intermediate)}</IntermediateRoot>
              </PropertyGroup>
              <ItemGroup>
                <GubbStarterForm Include="Forms/first.html">
                  <OutputFile>{Xml(firstOutput)}</OutputFile>
                  <ResourceName>{Xml(firstResource)}</ResourceName>
                  <InputPath>{Xml(firstInput)}</InputPath>
                  <OutputPath>{Xml(firstResolvedOutput)}</OutputPath>
                </GubbStarterForm>
                <GubbStarterForm Include="Forms/second.html">
                  <OutputFile>{Xml(secondOutput)}</OutputFile>
                  <ResourceName>{Xml(secondResource)}</ResourceName>
                  <InputPath>{Xml(secondInput)}</InputPath>
                  <OutputPath>{Xml(secondResolvedOutput)}</OutputPath>
                </GubbStarterForm>
              </ItemGroup>
              <Import Project="{Xml(targets)}" />
              <Target Name="CheckStarterFormValidation">
                <ValidateGubbStarterForms Forms="@(GubbStarterForm)"
                                          IntermediateOutputPath="$(IntermediateOutputPath)"
                                          IntermediateRoot="$(IntermediateRoot)" />
              </Target>
            </Project>
            """;
        File.WriteAllText(projectFile, project);
        return projectFile;
    }

    private static async Task<ProcessResult> RunMsbuildAsync(string projectFile)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        start.ArgumentList.Add("msbuild");
        start.ArgumentList.Add(projectFile);
        start.ArgumentList.Add("-nologo");
        start.ArgumentList.Add("-v:minimal");
        start.ArgumentList.Add("-t:CheckStarterFormValidation");
        using Process process = Process.Start(start) ?? throw new InvalidOperationException("Could not start dotnet msbuild.");
        Task<string> standardOutput = process.StandardOutput.ReadToEndAsync();
        Task<string> standardError = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await process.WaitForExitAsync(timeout.Token);
        return new ProcessResult(process.ExitCode, (await standardOutput) + (await standardError));
    }

    private static string Xml(string value) => System.Security.SecurityElement.Escape(value) ?? string.Empty;

    private static async Task<int> CompleteAsync(Task task)
    {
        await task;
        return 0;
    }

    private static IEnumerable<MetadataReference> TrustedPlatformReferences() =>
        ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))!
            .Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path));

    private sealed record CliResult(int ExitCode, string StandardOutput, string StandardError);

    private sealed record ProcessResult(int ExitCode, string Output);

    private sealed class TemporaryDirectory : IDisposable
    {
        internal TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Gubb.Project.Tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        internal string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true);
        }
    }
}
