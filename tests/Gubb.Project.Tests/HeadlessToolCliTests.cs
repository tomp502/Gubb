using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Gubb.Styling;
using Gubb.Controls;
using Gubb.Compilation;
using Gubb.Layout;
using Gubb.Ui;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NUnit.Framework;

namespace Gubb.Project.Tests;

public sealed partial class HeadlessToolCliTests
{
    [Test]
    public void External_element_subclass_can_opt_into_keyboard_actions_with_protected_setters()
    {
        const string source = """
            using System;
            using Gubb.Ui;

            namespace ExternalCardFixture;

            public sealed class Card : UiElement
            {
                public int ClickCount { get; private set; }

                public Card()
                {
                    IsClickable = true;
                    KeyboardActivation = true;
                }

                protected override void OnClick(EventArgs args)
                {
                    ClickCount++;
                    base.OnClick(args);
                }
            }
            """;
        var compilation = CSharpCompilation.Create(
            "ExternalCardFixture_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(source)],
            TrustedPlatformReferences().Append(MetadataReference.CreateFromFile(typeof(UiElement).Assembly.Location)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
                generalDiagnosticOption: ReportDiagnostic.Error));

        using var image = new MemoryStream();
        Microsoft.CodeAnalysis.Emit.EmitResult emit = compilation.Emit(image);
        Assert.That(emit.Success, Is.True, string.Join(Environment.NewLine,
            emit.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)));

        image.Position = 0;
        Assembly assembly = AssemblyLoadContext.Default.LoadFromStream(image);
        Type cardType = assembly.GetType("ExternalCardFixture.Card", throwOnError: true)!;
        var card = (UiElement)Activator.CreateInstance(cardType)!;
        using var root = new UiRoot();
        card.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        card.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        root.AddChild(card);
        using var coordinator = new ControlCoordinator(root, static () => { });
        coordinator.Update(new LogicalBounds(0, 0, 120, 60));
        coordinator.SetKeyboardFocus(true);

        Assert.That(coordinator.TryRequestFocus(card, static () => true), Is.True);
        coordinator.SpacePressed(isRepeat: false);
        coordinator.SpaceReleased();

        Assert.That(cardType.GetProperty("ClickCount")!.GetValue(card), Is.EqualTo(1));
    }

    internal static readonly (string Project, string Html, string Css, string Compiled, string Assembly, string Resource)[] TrackedApplicationAssets =
    [
        ("Calculator", "calculator.html", "calculator.css", "calculator.gubb", "Gubb.Calculator", "calculator.gubb"),
        ("Calculator", "calculator-instrument.html", "calculator-instrument.css", "calculator-instrument.gubb", "Gubb.Calculator", "Gubb.Calculator.calculator-instrument.gubb"),
        ("Paint", "paint.html", "paint.css", "paint.gubb", "Gubb.Paint", "paint.gubb"),
        ("JobsDesk", "jobs-desk.html", "jobs-desk.css", "jobs-desk.gubb", "Gubb.JobsDesk", "jobs-desk.gubb"),
        ("LiveDashboard", "dashboard.html", "dashboard.css", "dashboard.gubb", "Gubb.LiveDashboard", "dashboard.gubb"),
        ("LiveDashboard", "benchmark-panel.html", "benchmark-panel.css", "benchmark-panel.gubb", "Gubb.LiveDashboard", "benchmark-panel.gubb"),
        ("LiveDashboard", "timing-monitor.html", "timing-monitor.css", "timing-monitor.gubb", "Gubb.LiveDashboard", "timing-monitor.gubb")
    ];

    [Test]
    public async Task Html_custom_data_cli_emits_compiler_tags_attributes_and_binding_names()
    {
        using var temporary = new TemporaryDirectory();
        string output = Path.Combine(temporary.Path, "gubb-html.json");

        CliResult result = await InvokeEntryPointAsync("Gubb.Build", "html-custom-data", output);

        Assert.That(result.ExitCode, Is.Zero, result.StandardError);
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(output));
        JsonElement root = document.RootElement;
        Assert.That(root.GetProperty("version").GetDouble(), Is.EqualTo(1.1));
        JsonElement scrollPanel = root.GetProperty("tags").EnumerateArray()
            .Single(tag => tag.GetProperty("name").GetString() == "gubb-scroll-panel");
        JsonElement viewportHeight = scrollPanel.GetProperty("attributes").EnumerateArray()
            .Single(attribute => attribute.GetProperty("name").GetString() == "viewport-height");
        Assert.That(viewportHeight.GetProperty("description").GetString(), Does.Contain("Omit this attribute"));

        JsonElement input = root.GetProperty("tags").EnumerateArray()
            .Single(tag => tag.GetProperty("name").GetString() == "input");
        string[] bindingNames = input.GetProperty("attributes").EnumerateArray()
            .Select(attribute => attribute.GetProperty("name").GetString()!).ToArray();
        Assert.That(bindingNames, Does.Contain("bind-value").And.Contain("bind-value.one-way")
            .And.Contain("bind-value.two-way").And.Contain("bind-checked.two-way").And.Contain("bind-enabled"));
        Assert.That(bindingNames, Does.Not.Contain("bind-is-enabled").And.Not.Contain("bind-class.<class-name>"));
        Assert.That(root.GetProperty("tags").EnumerateArray()
            .Any(tag => tag.GetProperty("name").GetString() == "gubb-column"), Is.True);
    }

    [Test]
    public async Task Component_declaration_cli_warns_for_only_the_final_unsupported_html_name()
    {
        using var temporary = new TemporaryDirectory();
        string assemblyPath = Path.Combine(temporary.Path, "Components.dll");
        const string componentSource = """
            using Gubb.Compilation;
            [GubbComponent("records.rating")]
            [GubbMarkupName("html", "rating")]
            [GubbMarkupName("xaml", "Rating")]
            public sealed class Rating : Gubb.Ui.UiElement { }
            """;
        var componentCompilation = CSharpCompilation.Create("Components", [CSharpSyntaxTree.ParseText(componentSource)],
            TrustedPlatformReferences().Append(MetadataReference.CreateFromFile(typeof(GubbComponentAttribute).Assembly.Location)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using (var output = File.Create(assemblyPath))
        {
            Microsoft.CodeAnalysis.Emit.EmitResult emitted = componentCompilation.Emit(output);
            Assert.That(emitted.Success, Is.True, string.Join(Environment.NewLine,
                emitted.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)));
        }

        string assembliesFile = Path.Combine(temporary.Path, "assemblies.txt");
        string aliasesFile = Path.Combine(temporary.Path, "aliases.txt");
        string declarationsFile = Path.Combine(temporary.Path, "declarations.json");
        File.WriteAllText(assembliesFile, assemblyPath);
        File.WriteAllText(aliasesFile, string.Empty);

        CliResult invalidName = await InvokeEntryPointAsync("Gubb.Build", "prepare-component-declarations",
            declarationsFile, "--assemblies-file", assembliesFile, "--aliases-file", aliasesFile);
        Assert.That(invalidName.ExitCode, Is.Zero, invalidName.StandardError);
        Assert.That(invalidName.StandardError, Does.Contain("Gubb.Build: warning GUBB1002")
            .And.Contain("HTML name 'rating'").And.Contain("records.rating")
            .And.Contain("start with a lowercase ASCII letter").And.Contain("at least three characters"));
        Assert.That(invalidName.StandardError, Does.Not.Contain("HTML name 'Rating'"),
            "A compiler-specific XAML name does not use the HTML named-element rule.");
        Assert.That(File.Exists(declarationsFile), Is.True, "An unused invalid HTML name must not prevent declaration generation.");

        string fullKeyHtml = Path.Combine(temporary.Path, "FullKey.html");
        string fullKeyOutput = Path.Combine(temporary.Path, "FullKey.gubb");
        File.WriteAllText(fullKeyHtml,
            "<div id=\"form\"><div id=\"rating\" gubb-component=\"records.rating\"></div></div>");
        CliResult fullKey = await InvokeEntryPointAsync("Gubb.Build", "compile-html", fullKeyHtml, fullKeyOutput,
            "--project-root", temporary.Path, "--component-declarations", declarationsFile, "--no-source-map");
        Assert.That(fullKey.ExitCode, Is.Zero, fullKey.StandardError);
        Assert.That(File.Exists(fullKeyOutput), Is.True);

        File.WriteAllText(aliasesFile, "records.rating\thtml\trecords-rating");
        CliResult repairedAlias = await InvokeEntryPointAsync("Gubb.Build", "prepare-component-declarations",
            declarationsFile, "--assemblies-file", assembliesFile, "--aliases-file", aliasesFile);
        Assert.That(repairedAlias.ExitCode, Is.Zero, repairedAlias.StandardError);
        Assert.That(repairedAlias.StandardError, Does.Not.Contain("GUBB1002"));
        using (var declarationsStream = File.OpenRead(declarationsFile))
        {
            GubbComponentDeclaration component = GubbComponentDeclarations.Read(declarationsStream)
                .Components.Single();
            Assert.That(component.MarkupNames, Does.Contain(new ComponentMarkupName("html", "records-rating")));
            Assert.That(component.MarkupNames, Does.Contain(new ComponentMarkupName("xaml", "Rating")));
        }
    }

    [Test]
    public async Task Component_declaration_cli_rejects_setters_that_generated_binding_cannot_assign()
    {
        using var temporary = new TemporaryDirectory();
        string aliasesFile = Path.Combine(temporary.Path, "aliases.txt");
        File.WriteAllText(aliasesFile, string.Empty);

        foreach ((string caseName, string property, string propertyName, bool valid) in new[]
        {
            ("public", "public int Value { get; set; }", "Value", true),
            ("protected", "public int Value { get; protected set; }", "Value", false),
            ("static", "public static int Value { get; set; }", "Value", false),
            ("indexed", "public int this[int index] { get => 0; set { } }", "Item", false),
            ("init", "public int Value { get; init; }", "Value", false)
        })
        {
            string assemblyPath = Path.Combine(temporary.Path, $"{caseName}.dll");
            string bindableSource = $"[GubbBindable] {property}";
            const string sourcePrefix = "using Gubb.Compilation; [GubbComponent(\"records.item\")] public sealed class Item { ";
            var compilation = CSharpCompilation.Create($"Component_{caseName}",
                [CSharpSyntaxTree.ParseText(sourcePrefix + bindableSource + " }")],
                TrustedPlatformReferences().Append(MetadataReference.CreateFromFile(typeof(GubbComponentAttribute).Assembly.Location)),
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            using (var output = File.Create(assemblyPath))
            {
                Microsoft.CodeAnalysis.Emit.EmitResult emitted = compilation.Emit(output);
                Assert.That(emitted.Success, Is.True, string.Join(Environment.NewLine,
                    emitted.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)));
            }

            string assembliesFile = Path.Combine(temporary.Path, $"{caseName}-assemblies.txt");
            string declarationsFile = Path.Combine(temporary.Path, $"{caseName}-declarations.json");
            File.WriteAllText(assembliesFile, assemblyPath);
            CliResult result = await InvokeEntryPointAsync("Gubb.Build", "prepare-component-declarations",
                declarationsFile, "--assemblies-file", assembliesFile, "--aliases-file", aliasesFile);

            if (valid)
            {
                Assert.That(result.ExitCode, Is.Zero, result.StandardError);
                using var declarationsStream = File.OpenRead(declarationsFile);
                Assert.That(GubbComponentDeclarations.Read(declarationsStream).Components.Single().Properties,
                    Does.Contain(new GubbBindableProperty("Value", null)));
            }
            else
            {
                Assert.That(result.ExitCode, Is.Not.Zero, $"{caseName}: {result.StandardError}");
                Assert.That(result.StandardError, Does.Contain($"Item.{propertyName}")
                    .And.Contain("must have a public, non-static setter"), caseName);
            }
        }
    }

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
    public async Task ExternalCompilerChecksImportedInputsAndKeepsPreviousOutputWhenTheToolFails()
    {
        using var temporary = new TemporaryDirectory();
        string root = temporary.Path;
        string tool = Path.Combine(root, "Form compiler.dll");
        string input = Path.Combine(root, "Test form.ui");
        string output = Path.Combine(root, "obj", "form.gubb");
        string imported = Path.Combine(root, "shared.css");
        File.WriteAllText(imported, "div { height: 22px; }");
        File.WriteAllText(Path.Combine(root, "form.css"), "@import 'shared.css';");
        using (var stream = File.Create(input))
            CompiledUiCodec.Write(stream, new CompiledUiDescription([new CompiledNodeDefinition("element", tag: "div")]));

        // Copy a known binary so this check exercises the tool protocol independently of any form language.
        var fixture = CSharpSyntaxTree.ParseText("""
            using System;
            using System.IO;
            if (args.Length != 4 || args[1] != "--output" || args[3] != "--no-source-map") return 2;
            Console.WriteLine(args[2]);
            File.Copy(args[0], args[2]);
            if (new FileInfo(args[0]).Length != 0) return 0;
            Console.Error.WriteLine("The test form is empty.");
            return 7;
            """);
        var compilation = CSharpCompilation.Create("FormCompiler", [fixture], TrustedPlatformReferences(),
            new CSharpCompilationOptions(OutputKind.ConsoleApplication));
        var emit = compilation.Emit(tool);
        Assert.That(emit.Success, Is.True, string.Join(Environment.NewLine, emit.Diagnostics));
        File.WriteAllText(Path.ChangeExtension(tool, ".runtimeconfig.json"), """
            {"runtimeOptions":{"tfm":"net10.0","framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}
            """);

        string[] options = ["--compiler", tool, "--style-sheet", "form.css"];
        string[] command = ["compile-html", input, output, "--project-root", root, "--no-source-map", .. options];
        string project = Path.Combine(root, "External.proj");
        string targets = Path.Combine(FindRepositoryRoot(), "samples", "Gubb.Starter", "Gubb.Starter.Build.targets");
        string buildTool = Path.Combine(AppContext.BaseDirectory, "Gubb.Build.dll");
        File.WriteAllText(project, $"""
            <Project>
              <PropertyGroup>
                <IntermediateOutputPath>obj/</IntermediateOutputPath>
                <GubbBuildCommand>dotnet &quot;{Xml(buildTool)}&quot;</GubbBuildCommand>
              </PropertyGroup>
              <ItemGroup>
                <GubbFormCompiler Include=".UI" ToolPath="Form compiler.dll" />
                <GubbStarterForm Include="Test form.ui" OutputFile="form.gubb"
                                 ResourceName="Test.form.gubb" StyleSheet="form.css" />
              </ItemGroup>
              <Import Project="{Xml(targets)}" />
              <Target Name="CheckStarterFormValidation" DependsOnTargets="CompileStarterForms" />
            </Project>
            """);
        ProcessResult good = await RunMsbuildAsync(project);
        Assert.That(good.ExitCode, Is.Zero, good.Output);
        byte[] previous = File.ReadAllBytes(output);
        using (var stream = new MemoryStream(previous))
            Assert.That(CompiledUiCodec.Read(stream).Rules, Has.Count.EqualTo(1));

        CliResult alias = await InvokeEntryPointAsync("Gubb.Build", ["preflight-html", "--project-root", root,
            "--intermediate-root", root, "--form", input, imported, .. options]);
        Assert.That(alias.StandardError, Does.Contain("aliases linked or imported stylesheet"));
        Assert.That(alias.ExitCode, Is.Not.Zero);

        File.WriteAllText(input, "invalid");
        CliResult invalid = await InvokeEntryPointAsync("Gubb.Build", command);
        Assert.That(invalid.ExitCode, Is.Not.Zero);
        Assert.That(invalid.StandardError, Does.Contain("Invalid output from form compiler"));
        Assert.That(File.Exists(invalid.StandardOutput.Trim()), Is.False);
        Assert.That(File.ReadAllBytes(output), Is.EqualTo(previous));

        File.WriteAllText(input, string.Empty);
        CliResult failed = await InvokeEntryPointAsync("Gubb.Build", command);
        Assert.That(failed.ExitCode, Is.Not.Zero);
        Assert.That(failed.StandardError, Does.Contain("The test form is empty.").And.Contain("code 7"));
        Assert.That(File.Exists(failed.StandardOutput.Trim()), Is.False);
        Assert.That(File.ReadAllBytes(output), Is.EqualTo(previous));
    }

    [Test]
    public async Task ReportingExternalCompilerGeneratesBindingsFromTheCompiledRootAndRejectsBadReportedInputs()
    {
        using var temporary = new TemporaryDirectory();
        string root = temporary.Path;
        string input = Path.Combine(root, "form.ui");
        string tool = Path.Combine(root, "Reporting compiler.dll");
        string output = Path.Combine(root, "obj", "form.gubb");
        string helper = Path.Combine(root, "obj", "FormBindings.g.cs");
        string sourceInput = Path.Combine(root, "parts", "form-source.ui");
        string unreportedSourceInput = Path.Combine(root, "unreported.ui");
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        Directory.CreateDirectory(Path.GetDirectoryName(sourceInput)!);
        File.WriteAllText(sourceInput, "source details");
        File.WriteAllText(unreportedSourceInput, "not reported");
        using (var stream = File.Create(input))
            CompiledUiCodec.Write(stream, new CompiledUiDescription(
            [
                new CompiledNodeDefinition("element", id: "form", content: [CompiledContent.Child(1), CompiledContent.Child(2)]),
                new CompiledNodeDefinition("element", id: "shipping", content: [CompiledContent.Child(3)], isInstanceBoundary: true),
                new CompiledNodeDefinition("textbox", id: "name"),
                new CompiledNodeDefinition("textbox", id: "postcode")
            ]));

        var fixture = CSharpSyntaxTree.ParseText("""
            using System.IO;
            // Project builds need the intermediate source map to resolve component assets.
            string resultPath = args switch
            {
                [_, "--output", _, "--no-source-map", "--project-root", _, "--build-result", var path] => path,
                [_, "--output", _, "--project-root", _, "--build-result", var path] => path,
                _ => null
            };
            if (resultPath is null)
                return 2;

            File.Copy(args[0], args[2]);
            File.WriteAllText(resultPath, File.ReadAllText(Path.ChangeExtension(args[0], ".result.json")));
            return 0;
            """);
        var compilation = CSharpCompilation.Create("ReportingFormCompiler", [fixture], TrustedPlatformReferences(),
            new CSharpCompilationOptions(OutputKind.ConsoleApplication));
        var emit = compilation.Emit(tool);
        Assert.That(emit.Success, Is.True, string.Join(Environment.NewLine, emit.Diagnostics));
        File.WriteAllText(Path.ChangeExtension(tool, ".runtimeconfig.json"),
            """{"runtimeOptions":{"tfm":"net10.0","framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}""");
        const string validResult = """
            {"inputs":["parts/form-source.ui"],"bindings":{"modelType":"Samples.FormModel","source":{"file":"form.ui","line":1,"column":1},"declarations":[{"targetId":"name","slot":"value","propertyName":"Name","mode":"two-way","source":{"file":"parts\\form-source.ui","line":1,"column":1}}],"placements":[{"instanceId":"shipping","modelMember":"ShippingAddress","selectorSource":{"file":"form.ui","line":2,"column":4},"modelType":"Samples.AddressModel","modelSource":{"file":"parts/form-source.ui","line":1,"column":3},"declarations":[{"targetId":"postcode","slot":"value","propertyName":"Postcode","mode":"two-way","source":{"file":"parts/form-source.ui","line":2,"column":5}}]}]}}
            """;
        string resultPath = Path.ChangeExtension(input, ".result.json");
        File.WriteAllText(resultPath, validResult);
        string[] command = ["compile-html", input, output, "--bindings", "Example.FormBindings", helper,
            "--compiler", tool, "--reports-build-result", "--project-root", root, "--no-source-map"];

        CliResult compiled = await InvokeEntryPointAsync("Gubb.Build", command);
        Assert.That(compiled.ExitCode, Is.Zero, compiled.StandardError);
        Assert.That(File.Exists(output), Is.True);
        string generated = File.ReadAllText(helper);
        Assert.That(generated, Does.Contain("UiBinding.BindText"));
        Assert.That(generated, Does.Contain("BindPartial_shipping"));
        Assert.That(generated, Does.Contain(Path.GetFullPath(input).Replace('\\', '/')));

        byte[] previousForm = File.ReadAllBytes(output);
        byte[] previousHelper = File.ReadAllBytes(helper);
        File.WriteAllText(resultPath, validResult.Replace("\"inputs\":[\"parts/form-source.ui\"]",
            "\"inputs\":[\"../outside.txt\"]", StringComparison.Ordinal));
        CliResult invalid = await InvokeEntryPointAsync("Gubb.Build", command);
        Assert.That(invalid.ExitCode, Is.Not.Zero);
        Assert.That(invalid.StandardError, Does.Contain("HTML input escapes the project root"));
        Assert.That(File.ReadAllBytes(output), Is.EqualTo(previousForm));
        Assert.That(File.ReadAllBytes(helper), Is.EqualTo(previousHelper));

        string outsidePlacementSource = validResult.Replace("\"parts/form-source.ui\",\"line\":1,\"column\":3", "\"unreported.ui\",\"line\":1,\"column\":3", StringComparison.Ordinal);
        File.WriteAllText(resultPath, outsidePlacementSource);
        CliResult invalidPlacementSource = await InvokeEntryPointAsync("Gubb.Build", command);
        Assert.That(invalidPlacementSource.ExitCode, Is.Not.Zero);
        Assert.That(invalidPlacementSource.StandardError, Does.Contain("primary form or a reported input"));
        Assert.That(File.ReadAllBytes(output), Is.EqualTo(previousForm));
        Assert.That(File.ReadAllBytes(helper), Is.EqualTo(previousHelper));

        File.WriteAllText(resultPath, "{\"inputs\":[],\"unknown\":true}");
        CliResult malformed = await InvokeEntryPointAsync("Gubb.Build", command);
        Assert.That(malformed.ExitCode, Is.Not.Zero);
        Assert.That(malformed.StandardError, Does.Contain("Unknown or duplicate form build result field"));
        Assert.That(File.ReadAllBytes(output), Is.EqualTo(previousForm));
        Assert.That(File.ReadAllBytes(helper), Is.EqualTo(previousHelper));

        File.WriteAllText(resultPath, validResult);
        string project = Path.Combine(root, "Reporting.proj");
        string targets = Path.Combine(FindRepositoryRoot(), "samples", "Gubb.Starter", "Gubb.Starter.Build.targets");
        string buildTool = Path.Combine(AppContext.BaseDirectory, "Gubb.Build.dll");
        File.WriteAllText(project, $"""
            <Project>
              <PropertyGroup>
                <IntermediateOutputPath>obj/Release/net10.0/</IntermediateOutputPath>
                <GubbBuildCommand>dotnet &quot;{Xml(buildTool)}&quot;</GubbBuildCommand>
              </PropertyGroup>
              <ItemGroup>
                <GubbFormCompiler Include=".ui" ToolPath="Reporting compiler.dll" ReportsBuildResult="true" />
                <GubbStarterForm Include="form.ui" OutputFile="form.gubb" ResourceName="Reporting.form.gubb"
                                 BindingClass="Example.FormBindings" />
              </ItemGroup>
              <Import Project="{Xml(targets)}" />
              <Target Name="CheckStarterFormValidation" DependsOnTargets="CompileStarterForms" />
            </Project>
            """);
        ProcessResult msbuild = await RunMsbuildAsync(project);
        Assert.That(msbuild.ExitCode, Is.Zero, msbuild.Output);
        Assert.That(File.Exists(Path.Combine(root, "obj", "Release", "net10.0", "form.gubb")), Is.True);
        Assert.That(File.ReadAllText(Path.Combine(root, "obj", "Release", "net10.0", "form.bindings.g.cs")),
            Does.Contain("UiBinding.BindText"));
    }

    [Test]
    public async Task QtExternalCompilerReceivesAndUsesOptInComponentDeclarations()
    {
        using var temporary = new TemporaryDirectory();
        string root = temporary.Path;
        string form = Path.Combine(root, "rating.ui");
        string declarationsPath = Path.Combine(root, "components.json");
        string output = Path.Combine(root, "obj", "rating.gubb");
        string bindings = Path.Combine(root, "obj", "RatingBindings.g.cs");
        File.WriteAllText(form, """
            <ui version="4.0">
             <class>RatingForm</class>
             <widget class="QWidget" name="form">
              <property name="gubbModelType"><string>Example.RatingModel</string></property>
              <layout class="QGridLayout" name="grid">
               <item row="0" column="0">
                <widget class="QRating" name="rating">
                 <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
                 <property name="gubbBindValue"><string>Value</string></property>
                </widget>
               </item>
              </layout>
             </widget>
             <connections/>
            </ui>
            """);
        var componentDeclarations = new GubbComponentDeclarations(
        [
            new GubbComponentDeclaration("example.rating", "Example.Controls", "Example.Controls.Rating",
                [new ComponentMarkupName("qt", "QRating")],
                [new GubbBindableProperty("Value", "ValueProperty")])
        ]);
        using (FileStream stream = File.Create(declarationsPath)) componentDeclarations.Write(stream);

        string configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        string qtCompiler = Path.Combine(FindRepositoryRoot(), "tools", "Gubb.Qt.Compiler", "bin", configuration, "net10.0",
            "Gubb.Qt.Compiler.dll");
        Assert.That(File.Exists(qtCompiler), Is.True, "the project test build should build the registered Qt form compiler");
        string[] common = ["compile-html", form, output, "--no-source-map", "--project-root", root,
            "--compiler", qtCompiler, "--reports-build-result", "--bindings", "Example.RatingBindings", bindings];

        CliResult withoutDeclarations = await InvokeEntryPointAsync("Gubb.Build", common);
        Assert.That(withoutDeclarations.ExitCode, Is.Not.Zero);
        Assert.That(withoutDeclarations.StandardError, Does.Contain("Unsupported grid widget 'QRating'"));
        Assert.That(File.Exists(output), Is.False);

        CliResult withDeclarations = await InvokeEntryPointAsync("Gubb.Build",
            [.. common, "--component-declarations", declarationsPath]);
        Assert.That(withDeclarations.ExitCode, Is.Zero, withDeclarations.StandardError);
        using (FileStream stream = File.OpenRead(output))
        {
            CompiledUiDescription description = CompiledUiCodec.Read(stream);
            Assert.That(description.Nodes.Single(node => node.Id == "rating").Properties
                .Single(property => property.Key == "component-key").Value.Value, Is.EqualTo("example.rating"));
        }
        Assert.That(File.ReadAllText(bindings), Does.Contain("Rating.ValueProperty").And.Contain("BindTwoWayOwned"));
    }

    [Test]
    public async Task QtExternalBindingsResolveProjectCompiledAssetExportsThroughStarterPreflight()
    {
        using var temporary = new TemporaryDirectory();
        string root = temporary.Path;
        string intermediate = Path.Combine(root, "obj", "Release", "net10.0");
        string consumerOutput = Path.Combine(intermediate, "Form.gubb");
        string xamlOutput = Path.Combine(intermediate, "XamlForm.gubb");
        string producerOutput = Path.Combine(intermediate, "SearchBox.gubb");
        string bindingsOutput = Path.Combine(intermediate, "FormBindings.g.cs");
        string xamlBindingsOutput = Path.Combine(intermediate, "XamlFormBindings.g.cs");
        string controlsOutput = Path.Combine(intermediate, "FormControls.g.cs");
        string xamlControlsOutput = Path.Combine(intermediate, "XamlFormControls.g.cs");
        string manifest = Path.Combine(intermediate, "loose-assets.txt");
        string embeddedResources = Path.Combine(root, "embedded-resources.txt");
        string declarationsPath = Path.Combine(root, "components.json");
        File.WriteAllText(embeddedResources, "");
        using (FileStream stream = File.Create(declarationsPath)) new GubbComponentDeclarations([]).Write(stream);
        File.WriteAllText(Path.Combine(root, "SearchBox.html"), """
            <div gubb-template="true" class="search-box">
              <input id="query" type="text" gubb-property-value="QueryText" gubb-property-placeholder="Hint" />
              <button id="submit" gubb-action-click="Submit">Search</button>
            </div>
            """);
        File.WriteAllText(Path.Combine(root, "Form.ui"), """
            <ui version="4.0">
             <class>Form</class>
             <widget class="QWidget" name="form">
              <property name="gubbModelType"><string>Example.SearchModel</string></property>
              <layout class="QGridLayout" name="grid">
               <item row="0" column="0">
                <widget class="QWidget" name="searchBox">
                 <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
                 <property name="gubbSource"><string>SearchBox.gubb</string></property>
                 <property name="gubbBindQueryText"><string>Query</string></property>
                 <property name="gubbBindHint"><string>Placeholder</string></property>
                 <property name="gubbBindSubmit"><string>SearchCommand</string></property>
                 <property name="gubbBindIsEnabled"><string>CanSearch</string></property>
                </widget>
               </item>
              </layout>
             </widget>
             <connections/>
            </ui>
            """);
        File.WriteAllText(Path.Combine(root, "XamlForm.xaml"), """
            <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  x:Name="xamlForm" Model="Example.SearchModel">
              <Component x:Name="searchBox" Source="SearchBox.gubb"
                         BindQueryText="Query" BindHint="Placeholder"
                         BindSubmit="SearchCommand" BindIsEnabled="CanSearch" />
            </View>
            """);

        string configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        string qtCompiler = Path.Combine(FindRepositoryRoot(), "tools", "Gubb.Qt.Compiler", "bin", configuration, "net10.0",
            "Gubb.Qt.Compiler.dll");
        Assert.That(File.Exists(qtCompiler), Is.True);
        string[] preflightWithoutControls = ["preflight-html",
            "--project-root", root, "--intermediate-root", intermediate,
            "--write-outputs", "--loose-assets-manifest", manifest,
            "--embedded-resources-file", embeddedResources, "--root-namespace", "Example",
            "--form", "Form.ui", consumerOutput, "--resource-name", "Example.Form.gubb",
            "--bindings", "Example.FormBindings", bindingsOutput,
            "--compiler", qtCompiler, "--reports-build-result", "--component-declarations", declarationsPath,
            "--form", "XamlForm.xaml", xamlOutput, "--resource-name", "Example.XamlForm.gubb",
            "--bindings", "Example.XamlFormBindings", xamlBindingsOutput,
            "--form", "SearchBox.html", producerOutput, "--resource-name", "Example.SearchBox.gubb"];
        CliResult baseline = await InvokeEntryPointAsync("Gubb.Build", preflightWithoutControls);
        Assert.That(baseline.ExitCode, Is.Zero, baseline.StandardError);
        byte[] compiledQtWithoutControls = File.ReadAllBytes(consumerOutput);
        byte[] compiledXamlWithoutControls = File.ReadAllBytes(xamlOutput);

        string[] preflightWithControls = ["preflight-html",
            "--project-root", root, "--intermediate-root", intermediate,
            "--write-outputs", "--loose-assets-manifest", manifest,
            "--embedded-resources-file", embeddedResources, "--root-namespace", "Example",
            "--form", "Form.ui", consumerOutput, "--resource-name", "Example.Form.gubb",
            "--bindings", "Example.FormBindings", bindingsOutput,
            "--controls", "Example.FormControls", controlsOutput,
            "--compiler", qtCompiler, "--reports-build-result", "--component-declarations", declarationsPath,
            "--form", "XamlForm.xaml", xamlOutput, "--resource-name", "Example.XamlForm.gubb",
            "--bindings", "Example.XamlFormBindings", xamlBindingsOutput,
            "--controls", "Example.XamlFormControls", xamlControlsOutput,
            "--form", "SearchBox.html", producerOutput, "--resource-name", "Example.SearchBox.gubb"];
        CliResult result = await InvokeEntryPointAsync("Gubb.Build", preflightWithControls);

        Assert.That(result.ExitCode, Is.Zero, result.StandardError);
        Assert.That(File.ReadAllBytes(consumerOutput), Is.EqualTo(compiledQtWithoutControls));
        Assert.That(File.ReadAllBytes(xamlOutput), Is.EqualTo(compiledXamlWithoutControls));
        using (FileStream stream = File.OpenRead(consumerOutput))
        {
            CompiledUiDescription description = CompiledUiCodec.Read(stream);
            CompiledNodeDefinition host = description.Nodes.Single(node => node.Id == "searchBox");
            Assert.That(host.Properties.Single(property => property.Key == "component-resource").Value.Value,
                Is.EqualTo("Example.SearchBox.gubb"));
        }
        using (FileStream stream = File.OpenRead(xamlOutput))
        {
            CompiledUiDescription description = CompiledUiCodec.Read(stream);
            CompiledNodeDefinition host = description.Nodes.Single(node => node.Id == "searchBox");
            Assert.That(host.Properties.Single(property => property.Key == "component-resource").Value.Value,
                Is.EqualTo("Example.SearchBox.gubb"));
        }
        string generatedBindings = File.ReadAllText(bindingsOutput);
        Assert.That(generatedBindings, Does.Contain("Query").And.Contain("Placeholder").And.Contain("SearchCommand").And.Contain("CanSearch"));
        Assert.That(generatedBindings, Does.Contain("BindOneWayOwned").And.Contain("t.Command"));
        string generatedXamlBindings = File.ReadAllText(xamlBindingsOutput);
        Assert.That(generatedXamlBindings, Does.Contain("Query").And.Contain("Placeholder").And.Contain("SearchCommand").And.Contain("CanSearch"));
        Assert.That(File.ReadAllText(controlsOutput), Does.Contain("public global::Gubb.Ui.UiElement SearchBox"));
        Assert.That(File.ReadAllText(xamlControlsOutput), Does.Contain("public global::Gubb.Ui.UiElement SearchBox"));

        string looseAssetDirectory = Directory.CreateDirectory(Path.Combine(root, "assets")).FullName;
        File.Copy(producerOutput, Path.Combine(looseAssetDirectory, "SearchBox.gubb"));
        string looseForm = Path.Combine(root, "LooseForm.ui");
        File.WriteAllText(looseForm, File.ReadAllText(Path.Combine(root, "Form.ui"))
            .Replace("SearchBox.gubb", "assets/SearchBox.gubb", StringComparison.Ordinal));
        string looseOutput = Path.Combine(intermediate, "LooseForm.gubb");
        string looseBindings = Path.Combine(intermediate, "LooseFormBindings.g.cs");
        CliResult looseResult = await InvokeEntryPointAsync("Gubb.Build", "preflight-html",
            "--project-root", root, "--intermediate-root", intermediate,
            "--write-outputs", "--loose-assets-manifest", manifest,
            "--embedded-resources-file", embeddedResources, "--root-namespace", "Example",
            "--form", "LooseForm.ui", looseOutput, "--resource-name", "Example.LooseForm.gubb",
            "--bindings", "Example.LooseFormBindings", looseBindings,
            "--compiler", qtCompiler, "--reports-build-result", "--component-declarations", declarationsPath);
        Assert.That(looseResult.ExitCode, Is.Zero, looseResult.StandardError);
        using (FileStream stream = File.OpenRead(looseOutput))
        {
            CompiledUiDescription description = CompiledUiCodec.Read(stream);
            Assert.That(description.Nodes.Single(node => node.Id == "searchBox").Properties
                .Single(property => property.Key == "component-resource").Value.Value,
                Is.EqualTo("assets/SearchBox.gubb"));
        }

        string parts = Directory.CreateDirectory(Path.Combine(root, "parts")).FullName;
        string outerCard = Path.Combine(root, "Card.gubb");
        string innerCard = Path.Combine(parts, "Card.gubb");
        WriteCompiledCard(outerCard,
            "<div id=\"outer-card\" gubb-template=\"true\"><label id=\"caption\">Outer card</label></div>");
        WriteCompiledCard(innerCard,
            "<div id=\"inner-card\" gubb-template=\"true\"><input id=\"query\" type=\"text\" gubb-property-value=\"QueryText\" /></div>");
        const string childForm = """
            <ui version="4.0">
             <class>Details</class>
             <widget class="QWidget" name="details">
              <property name="gubbModelType"><string>Example.DetailsModel</string></property>
              <layout class="QGridLayout" name="grid">
               <item row="0" column="0">
                <widget class="QWidget" name="innerCard">
                 <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
                 <property name="gubbSource"><string>Card.gubb</string></property>
                 <property name="gubbBindQueryText"><string>Query</string></property>
                </widget>
               </item>
              </layout>
             </widget>
             <connections/>
            </ui>
            """;
        const string nestedForm = """
            <ui version="4.0">
             <class>NestedForm</class>
             <widget class="QWidget" name="form">
              <property name="gubbModelType"><string>Example.SearchModel</string></property>
              <layout class="QGridLayout" name="grid">
               <item row="0" column="0">
                <widget class="QWidget" name="outerCard">
                 <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
                 <property name="gubbSource"><string>Card.gubb</string></property>
                </widget>
               </item>
               <item row="0" column="1">
                <widget class="QWidget" name="details">
                 <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
                 <property name="gubbSource"><string>parts/Details.ui</string></property>
                 <property name="gubbBindModel"><string>Details</string></property>
                </widget>
               </item>
              </layout>
             </widget>
             <connections/>
            </ui>
            """;
        File.WriteAllText(Path.Combine(parts, "Details.ui"), childForm);
        string nestedInput = Path.Combine(root, "NestedForm.ui");
        File.WriteAllText(nestedInput, nestedForm);
        string nestedOutput = Path.Combine(intermediate, "NestedForm.gubb");
        string nestedBindings = Path.Combine(intermediate, "NestedFormBindings.g.cs");
        CliResult nestedResult = await InvokeEntryPointAsync("Gubb.Build", "preflight-html",
            "--project-root", root, "--intermediate-root", intermediate,
            "--write-outputs", "--loose-assets-manifest", manifest,
            "--embedded-resources-file", embeddedResources, "--root-namespace", "Example",
            "--form", nestedInput, nestedOutput, "--resource-name", "Example.NestedForm.gubb",
            "--bindings", "Example.NestedFormBindings", nestedBindings,
            "--compiler", qtCompiler, "--reports-build-result", "--component-declarations", declarationsPath);

        Assert.That(nestedResult.ExitCode, Is.Zero, nestedResult.StandardError);
        using (FileStream stream = File.OpenRead(nestedOutput))
        {
            CompiledUiDescription description = CompiledUiCodec.Read(stream);
            Assert.That(description.SourceMap, Is.Null);
            Assert.That(description.Nodes.Single(node => node.Id == "outerCard").Properties
                .Single(property => property.Key == "component-resource").Value.Value, Is.EqualTo("Card.gubb"));
            Assert.That(description.Nodes.Single(node => node.Id == "innerCard").Properties
                .Single(property => property.Key == "component-resource").Value.Value, Is.EqualTo("parts/Card.gubb"));
        }
        Assert.That(File.ReadAllText(nestedBindings), Does.Contain("Query").And.Contain("BindText"));
        Assert.That(File.ReadAllText(manifest), Does.Contain(outerCard + "\tCard.gubb")
            .And.Contain(innerCard + "\tparts/Card.gubb"));

        string malformedCard = Path.Combine(parts, "MalformedCard.gubb");
        File.WriteAllText(malformedCard, "not a compiled Gubb form");
        string malformedChild = childForm.Replace("Card.gubb", "MalformedCard.gubb", StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(parts, "Malformed.ui"), malformedChild);
        string malformedInput = Path.Combine(root, "MalformedForm.ui");
        File.WriteAllText(malformedInput, nestedForm.Replace("parts/Details.ui", "parts/Malformed.ui", StringComparison.Ordinal));
        string malformedOutput = Path.Combine(intermediate, "MalformedForm.gubb");
        CliResult malformedIncludedCard = await InvokeEntryPointAsync("Gubb.Build", "preflight-html",
            "--project-root", root, "--intermediate-root", intermediate,
            "--write-outputs", "--loose-assets-manifest", manifest,
            "--embedded-resources-file", embeddedResources, "--root-namespace", "Example",
            "--form", malformedInput, malformedOutput, "--resource-name", "Example.MalformedForm.gubb",
            "--compiler", qtCompiler, "--reports-build-result", "--component-declarations", declarationsPath);

        string[] malformedChildLines = malformedChild.Split('\n');
        int malformedWidgetLine = Array.FindIndex(malformedChildLines, line => line.Contains("name=\"innerCard\"", StringComparison.Ordinal)) + 1;
        int malformedWidgetColumn = malformedChildLines[malformedWidgetLine - 1].IndexOf("<widget", StringComparison.Ordinal) + 2;
        Assert.That(malformedIncludedCard.ExitCode, Is.Not.Zero);
        Assert.That(malformedIncludedCard.StandardError,
            Does.Contain($"Malformed.ui({malformedWidgetLine},{malformedWidgetColumn})")
                .And.Contain("Could not resolve compiled component 'MalformedCard.gubb'"));
        Assert.That(File.Exists(malformedOutput), Is.False);

        string missingCard = Path.Combine(root, "MissingCard.gubb");
        WriteCompiledCard(missingCard, "<div id=\"missing-card\" gubb-template=\"true\"></div>");
        const string missingChildForm = """
            <ui version="4.0">
             <class>MissingDetails</class>
             <widget class="QWidget" name="details">
              <layout class="QGridLayout" name="grid">
               <item row="0" column="0">
                <widget class="QWidget" name="missingCard">
                 <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
                 <property name="gubbSource"><string>MissingCard.gubb</string></property>
                </widget>
               </item>
              </layout>
             </widget>
             <connections/>
            </ui>
            """;
        File.WriteAllText(Path.Combine(parts, "Missing.ui"), missingChildForm);
        string missingInput = Path.Combine(root, "MissingForm.ui");
        File.WriteAllText(missingInput, """
            <ui version="4.0">
             <class>MissingForm</class>
             <widget class="QWidget" name="form">
              <layout class="QGridLayout" name="grid">
               <item row="0" column="0">
                <widget class="QWidget" name="outerCard">
                 <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
                 <property name="gubbSource"><string>MissingCard.gubb</string></property>
                </widget>
               </item>
               <item row="0" column="1">
                <widget class="QWidget" name="missingDetails">
                 <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
                 <property name="gubbSource"><string>parts/Missing.ui</string></property>
                </widget>
               </item>
              </layout>
             </widget>
             <connections/>
            </ui>
            """);
        string missingOutput = Path.Combine(intermediate, "MissingForm.gubb");
        CliResult missingSibling = await InvokeEntryPointAsync("Gubb.Build", "preflight-html",
            "--project-root", root, "--intermediate-root", intermediate,
            "--write-outputs", "--loose-assets-manifest", manifest,
            "--embedded-resources-file", embeddedResources, "--root-namespace", "Example",
            "--form", missingInput, missingOutput, "--resource-name", "Example.MissingForm.gubb",
            "--compiler", qtCompiler, "--reports-build-result", "--component-declarations", declarationsPath);

        string[] missingChildLines = missingChildForm.Split('\n');
        int missingWidgetLine = Array.FindIndex(missingChildLines, line => line.Contains("name=\"missingCard\"", StringComparison.Ordinal)) + 1;
        int missingWidgetColumn = missingChildLines[missingWidgetLine - 1].IndexOf("<widget", StringComparison.Ordinal) + 2;
        Assert.That(missingSibling.ExitCode, Is.Not.Zero);
        Assert.That(missingSibling.StandardError, Does.Contain($"Missing.ui({missingWidgetLine},{missingWidgetColumn})")
            .And.Contain("Could not resolve compiled component 'MissingCard.gubb'"));
        Assert.That(File.Exists(missingOutput), Is.False);

        string noBindingsInput = """
            <ui version="4.0">
             <class>Form</class>
             <widget class="QWidget" name="form">
              <layout class="QGridLayout" name="grid">
               <item row="0" column="0">
                <widget class="QWidget" name="searchBox">
                 <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
                 <property name="gubbSource"><string>assets/SearchBox.gubb</string></property>
                </widget>
               </item>
              </layout>
             </widget>
             <connections/>
            </ui>
            """;
        File.WriteAllText(Path.Combine(root, "NoBindings.ui"), noBindingsInput);
        CliResult missingAction = await InvokeEntryPointAsync("Gubb.Build", "preflight-html",
            "--project-root", root, "--intermediate-root", intermediate,
            "--write-outputs", "--loose-assets-manifest", manifest,
            "--embedded-resources-file", embeddedResources, "--root-namespace", "Example",
            "--form", "NoBindings.ui", Path.Combine(intermediate, "NoBindings.gubb"),
            "--resource-name", "Example.NoBindings.gubb", "--compiler", qtCompiler,
            "--reports-build-result", "--component-declarations", declarationsPath);
        Assert.That(missingAction.ExitCode, Is.Not.Zero);
        Assert.That(missingAction.StandardError, Does.Contain("requires binding slot 'submit'"));

        static void WriteCompiledCard(string path, string source)
        {
            CompiledUiDescription description = Gubb.Html.HtmlUiCompiler.Compile(source, path, includeSourceMap: false);
            using FileStream stream = File.Create(path);
            CompiledUiCodec.Write(stream, description);
        }
    }

    [Test]
    public async Task RelativePageLinksUseDeclaredResourcesAndAllowNavigationInBothDirections()
    {
        using var temporary = new TemporaryDirectory();
        string root = temporary.Path;
        string output = Path.Combine(root, "obj");
        Directory.CreateDirectory(Path.Combine(root, "site"));
        File.WriteAllText(Path.Combine(root, "site", "index.html"),
            """<div><a href="samples.html">Samples</a><div id="controls"></div></div>""");
        File.WriteAllText(Path.Combine(root, "site", "samples.html"),
            """<div><a href="index.html#controls">Controls</a></div>""");

        string home = Path.Combine(output, "home.gubb");
        string samples = Path.Combine(output, "catalogue.gubb");
        string[] forms = ["preflight-html", "--project-root", root, "--intermediate-root", output,
            "--write-outputs", "--loose-assets-manifest", Path.Combine(output, "loose.txt"),
            "--form", "site/index.html", home, "--resource-name", "App.Home"];

        CliResult undeclared = await InvokeEntryPointAsync("Gubb.Build", forms);
        Assert.That(undeclared.ExitCode, Is.Not.Zero);
        Assert.That(undeclared.StandardError, Does.Contain("samples.html").And.Contain("declared"));
        Assert.That(File.Exists(home), Is.False);

        CliResult linked = await InvokeEntryPointAsync("Gubb.Build",
            [.. forms, "--form", "site/samples.html", samples, "--resource-name", "App.Examples"]);
        Assert.That(linked.ExitCode, Is.Zero, linked.StandardError);
        Assert.That(ReadDestination(home), Is.EqualTo("form:App.Examples"));
        Assert.That(ReadDestination(samples), Is.EqualTo("form:App.Home#controls"));

        static string ReadDestination(string path)
        {
            using var stream = File.OpenRead(path);
            return CompiledUiCodec.Read(stream).Nodes.Single(node => node.Tag == "a").Events.Single().HandlerKey;
        }
    }

    [Test]
    public async Task RelativePageLinkRejectsSiblingResourceNameContainingFragmentDelimiter()
    {
        using var temporary = new TemporaryDirectory();
        string root = temporary.Path;
        string output = Path.Combine(root, "obj");
        Directory.CreateDirectory(Path.Combine(root, "site"));
        File.WriteAllText(Path.Combine(root, "site", "index.html"),
            "<div><a href=\"samples.html\">Samples</a></div>");
        File.WriteAllText(Path.Combine(root, "site", "samples.html"), "<div></div>");

        CliResult result = await InvokeEntryPointAsync("Gubb.Build", "preflight-html",
            "--project-root", root,
            "--intermediate-root", output,
            "--write-outputs",
            "--loose-assets-manifest", Path.Combine(output, "loose.txt"),
            "--form", "site/index.html", Path.Combine(output, "home.gubb"), "--resource-name", "App.Home",
            "--form", "site/samples.html", Path.Combine(output, "samples.gubb"), "--resource-name", "App.Examples#notes");

        Assert.That(result.ExitCode, Is.Not.Zero);
        Assert.That(result.StandardError, Does.Contain("index.html(1,").And.Contain("href")
            .And.Contain("resource names cannot contain '#'"));
        Assert.That(File.Exists(Path.Combine(output, "home.gubb")), Is.False);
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

        foreach (string collision in new[] { "manifest", "form", "bindings" })
        {
            using var collisionDirectory = new TemporaryDirectory();
            string root = collisionDirectory.Path;
            string input = Path.Combine(root, "page.html");
            string obj = Path.Combine(root, "obj", "Release", "net10.0");
            Directory.CreateDirectory(obj);
            string resource = Path.Combine(root, "resource.bin");
            File.WriteAllBytes(resource, [0x47, 0x55, 0x42, 0x42]);
            string formSource = collision == "bindings"
                ? "<div id=\"form\" gubb-model=\"Example.Model\"><label id=\"message\" bind-text=\"Message\">Safe preflight</label></div>"
                : content;
            File.WriteAllText(input, formSource);

            string map = collision switch
            {
                "form" => Path.Combine(obj, "form.gubb"),
                "bindings" => Path.Combine(obj, "form.g.cs"),
                _ => Path.Combine(obj, "loose-assets.txt")
            };
            byte[] originalMap = Encoding.UTF8.GetBytes(resource + "\tExample.Resource" + Environment.NewLine);
            File.WriteAllBytes(map, originalMap);
            string manifest = collision == "manifest" ? map : Path.Combine(obj, "loose-assets.txt");
            string output = collision == "form" ? map : Path.Combine(obj, "form.gubb");
            string bindings = collision == "bindings" ? map : Path.Combine(obj, "form.g.cs");

            var arguments = new List<string>
            {
                "preflight-html", "--project-root", root, "--intermediate-root", obj,
                "--write-outputs", "--loose-assets-manifest", manifest,
                "--embedded-resources-file", map,
                "--form", input, output
            };
            if (collision == "bindings")
                arguments.AddRange(["--bindings", "Example.FormBindings", bindings]);

            CliResult conflict = await InvokeEntryPointAsync("Gubb.Build", arguments.ToArray());

            Assert.That(conflict.ExitCode, Is.EqualTo(1), collision);
            Assert.That(conflict.StandardError, Does.Contain("Embedded resource map").And.Contain(map), collision);
            Assert.That(File.ReadAllBytes(map), Is.EqualTo(originalMap), collision);
            if (!StringComparer.Ordinal.Equals(output, map))
                Assert.That(File.Exists(output), Is.False, collision);
            if (!StringComparer.Ordinal.Equals(bindings, map))
                Assert.That(File.Exists(bindings), Is.False, collision);
            if (!StringComparer.Ordinal.Equals(manifest, map))
                Assert.That(File.Exists(manifest), Is.False, collision);
        }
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
    public async Task BuildPreflightGeneratesOptionalControlsClassAndKeepsPreviousOutputsOnInvalidNames()
    {
        using var temporary = new TemporaryDirectory();
        string html = Path.Combine(temporary.Path, "form.html");
        string intermediate = Path.Combine(temporary.Path, "obj", "Release", "net10.0");
        string compiledForm = Path.Combine(intermediate, "form.gubb");
        string controls = Path.Combine(intermediate, "FormControls.g.cs");
        string looseAssetsManifest = Path.Combine(intermediate, "loose-assets.txt");
        const string validSource = "<div id=\"form\"><label id=\"contact-name\">Name</label></div>";
        File.WriteAllText(html, validSource);

        CliResult preflight = await InvokeEntryPointAsync("Gubb.Build", "preflight-html",
            "--project-root", temporary.Path, "--intermediate-root", intermediate,
            "--form", html, compiledForm, "--controls", "Samples.FormControls", controls);

        Assert.That(preflight.ExitCode, Is.Zero, preflight.StandardError);
        Assert.That(File.ReadAllText(html), Is.EqualTo(validSource));
        Assert.That(File.Exists(compiledForm), Is.False, "Preflight validates generated helpers without publishing files.");
        Assert.That(File.Exists(controls), Is.False);

        CliResult written = await InvokeEntryPointAsync("Gubb.Build", "preflight-html",
            "--project-root", temporary.Path, "--intermediate-root", intermediate, "--write-outputs",
            "--loose-assets-manifest", looseAssetsManifest,
            "--form", html, compiledForm, "--controls", "Samples.FormControls", controls);

        Assert.That(written.ExitCode, Is.Zero, written.StandardError);
        byte[] originalForm = File.ReadAllBytes(compiledForm);
        byte[] originalControls = File.ReadAllBytes(controls);
        byte[] originalManifest = File.ReadAllBytes(looseAssetsManifest);
        Assert.That(File.ReadAllText(controls), Does.Contain("public global::Gubb.Controls.Label ContactName"));

        foreach ((string invalidSource, string expectedDiagnostic) in new[]
        {
            ("<div id=\"form\"><label id=\"1contact-name\">Invalid</label></div>", "valid, unique identifier"),
            ("<div id=\"form\"><label id=\"save-now\">Save</label><label id=\"save_now\">Again</label></div>", "both map to 'SaveNow'")
        })
        {
            File.WriteAllText(html, invalidSource);
            CliResult invalid = await InvokeEntryPointAsync("Gubb.Build", "preflight-html",
                "--project-root", temporary.Path, "--intermediate-root", intermediate, "--write-outputs",
                "--loose-assets-manifest", looseAssetsManifest,
                "--form", html, compiledForm, "--controls", "Samples.FormControls", controls);

            Assert.That(invalid.ExitCode, Is.EqualTo(1));
            Assert.That(invalid.StandardError, Does.Contain(expectedDiagnostic), expectedDiagnostic);
            Assert.That(File.ReadAllBytes(compiledForm), Is.EqualTo(originalForm));
            Assert.That(File.ReadAllBytes(controls), Is.EqualTo(originalControls));
            Assert.That(File.ReadAllBytes(looseAssetsManifest), Is.EqualTo(originalManifest));
        }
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
        AssertGubb1001(result.StandardError, css, 1, 6,
            "Invalid value 'nope' for 'width'. Try a non-negative CSS length such as 140px.");
        Assert.That(File.ReadAllBytes(output), Is.EqualTo(oldOutput));
        Assert.That(File.ReadAllBytes(expectation), Is.EqualTo(oldExpectation));
    }

    [Test]
    public async Task BuildImportedCssErrorReportsPhysicalSourceAndExactLocationWithoutReplacingOutputs()
    {
        using var temporary = new TemporaryDirectory();
        string html = Path.Combine(temporary.Path, "forms", "page.html");
        string linkedCss = Path.Combine(temporary.Path, "styles", "base.css");
        string importedCss = Path.Combine(temporary.Path, "styles", "parts", "details.css");
        Directory.CreateDirectory(Path.GetDirectoryName(html)!);
        Directory.CreateDirectory(Path.GetDirectoryName(importedCss)!);
        File.WriteAllText(html, "<link rel=\"stylesheet\" href=\"../styles/base.css\"><div></div>");
        File.WriteAllText(linkedCss, "@import \"parts/details.css\";");
        File.WriteAllText(importedCss, "div { width: 10px; }");
        string output = Path.Combine(temporary.Path, "obj", "form.gubb");
        string expectation = Path.Combine(temporary.Path, "obj", "form.g.cs");

        CliResult good = await InvokeEntryPointAsync("Gubb.Build", "compile-html", html, output,
            "--expectation", expectation, "--project-root", temporary.Path);
        Assert.That(good.ExitCode, Is.EqualTo(0), good.StandardError);
        byte[] lastGoodOutput = File.ReadAllBytes(output);
        byte[] lastGoodExpectation = File.ReadAllBytes(expectation);

        File.WriteAllText(importedCss, "div {\n  not-a-property: 1px;\n}");
        CliResult failed = await InvokeEntryPointAsync("Gubb.Build", "compile-html", html, output,
            "--expectation", expectation, "--project-root", temporary.Path);

        Assert.That(failed.ExitCode, Is.EqualTo(1));
        AssertGubb1001(failed.StandardError, importedCss, 2, 3, "Unsupported or invalid CSS value '1px' for 'not-a-property'");
        Assert.That(File.ReadAllBytes(output), Is.EqualTo(lastGoodOutput));
        Assert.That(File.ReadAllBytes(expectation), Is.EqualTo(lastGoodExpectation));
    }

    [Test]
    public async Task BuildHtmlPartialErrorReportsPartialSourceAndExactLocationWithoutReplacingOutputs()
    {
        using var temporary = new TemporaryDirectory();
        string html = Path.Combine(temporary.Path, "forms", "page.html");
        string partial = Path.Combine(temporary.Path, "forms", "parts", "menu.html");
        Directory.CreateDirectory(Path.GetDirectoryName(partial)!);
        File.WriteAllText(html, "<div>\n  <div id=\"menu\" gubb-include=\"parts/menu.html\"></div>\n</div>");
        File.WriteAllText(partial, "<div class=\"menu\"><span>Ready</span></div>");
        string output = Path.Combine(temporary.Path, "obj", "form.gubb");
        string expectation = Path.Combine(temporary.Path, "obj", "form.g.cs");

        CliResult good = await InvokeEntryPointAsync("Gubb.Build", "compile-html", html, output,
            "--expectation", expectation, "--project-root", temporary.Path);
        Assert.That(good.ExitCode, Is.EqualTo(0), good.StandardError);
        byte[] lastGoodOutput = File.ReadAllBytes(output);
        byte[] lastGoodExpectation = File.ReadAllBytes(expectation);

        File.WriteAllText(partial, "<div>\n  <gubb-menu-bar></gubb-menu-bar>\n</div>");
        CliResult failed = await InvokeEntryPointAsync("Gubb.Build", "compile-html", html, output,
            "--expectation", expectation, "--project-root", temporary.Path);

        Assert.That(failed.ExitCode, Is.EqualTo(1));
        AssertGubb1001(failed.StandardError, partial, 2, 3, "authored menu bar");
        Assert.That(File.ReadAllBytes(output), Is.EqualTo(lastGoodOutput));
        Assert.That(File.ReadAllBytes(expectation), Is.EqualTo(lastGoodExpectation));
    }

    [Test]
    public async Task BuildCaseDistinctCssIdentitiesReportTheMappedPhysicalErrorSourceWithoutReplacingOutputs()
    {
        using var temporary = new TemporaryDirectory();
        string html = Path.Combine(temporary.Path, "page.html");
        string upperCss = Path.Combine(temporary.Path, "physical", "upper", "sheet.css");
        string lowerCss = Path.Combine(temporary.Path, "physical", "lower", "sheet.css");
        Directory.CreateDirectory(Path.GetDirectoryName(upperCss)!);
        Directory.CreateDirectory(Path.GetDirectoryName(lowerCss)!);
        File.WriteAllText(html, "<link rel=\"stylesheet\" href=\"../styles/A.css\"><link rel=\"stylesheet\" href=\"../styles/a.css\"><div></div>");
        File.WriteAllText(upperCss, "div { width: 10px; }");
        File.WriteAllText(lowerCss, "div { color: #123456; }");
        string output = Path.Combine(temporary.Path, "obj", "form.gubb");
        string expectation = Path.Combine(temporary.Path, "obj", "form.g.cs");

        CliResult good = await InvokeEntryPointAsync("Gubb.Build", "compile-html", html, output,
            "--expectation", expectation, "--document-id", "forms/page.html",
            "--css", "styles/A.css", upperCss, "--css", "styles/a.css", lowerCss);
        Assert.That(good.ExitCode, Is.EqualTo(0), good.StandardError);
        byte[] lastGoodOutput = File.ReadAllBytes(output);
        byte[] lastGoodExpectation = File.ReadAllBytes(expectation);

        File.WriteAllText(lowerCss, "div {\n  not-a-property: 1px;\n}");
        CliResult failed = await InvokeEntryPointAsync("Gubb.Build", "compile-html", html, output,
            "--expectation", expectation, "--document-id", "forms/page.html",
            "--css", "styles/A.css", upperCss, "--css", "styles/a.css", lowerCss);

        Assert.That(failed.ExitCode, Is.EqualTo(1));
        AssertGubb1001(failed.StandardError, lowerCss, 2, 3, "Unsupported or invalid CSS value '1px' for 'not-a-property'");
        Assert.That(File.ReadAllBytes(output), Is.EqualTo(lastGoodOutput));
        Assert.That(File.ReadAllBytes(expectation), Is.EqualTo(lastGoodExpectation));
    }

    private static void AssertGubb1001(string standardError, string sourcePath, int line, int column, string diagnostic)
    {
        string[] diagnostics = standardError.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)
            .Where(value => value.Contains("error GUBB1001:", StringComparison.Ordinal)).ToArray();
        Assert.That(diagnostics, Has.Length.EqualTo(1), standardError);
        string prefix = $"{Path.GetFullPath(sourcePath)}({line},{column}): error GUBB1001:";
        Assert.That(diagnostics[0], Does.StartWith(prefix));
        Assert.That(diagnostics[0], Does.Contain(diagnostic));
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
    public async Task PreflightResolvesBindingCardsAndPreservesOutputsWhenCardValidationFails()
    {
        using var temporary = new TemporaryDirectory();
        string root = temporary.Path;
        string forms = Directory.CreateDirectory(Path.Combine(root, "Forms")).FullName;
        string intermediate = Path.Combine(root, "obj", "Release", "net10.0");
        string order = Path.Combine(forms, "Order.html");
        string line = Path.Combine(forms, "Line.html");
        string orderOutput = Path.Combine(intermediate, "Order.gubb");
        string orderBindings = Path.Combine(intermediate, "OrderBindings.g.cs");
        string lineOutput = Path.Combine(intermediate, "Line.gubb");
        string lineBindings = Path.Combine(intermediate, "LineBindings.g.cs");
        string manifest = Path.Combine(intermediate, "loose-assets.txt");
        string[] commonArguments = ["preflight-html", "--project-root", root, "--intermediate-root", intermediate,
            "--write-outputs", "--loose-assets-manifest", manifest];
        const string orderMarkup = "<div id=\"order\" gubb-model=\"Shop.Order\"><div id=\"lines\" bind-items=\"Lines\" gubb-item-template=\"Line.gubb\"></div></div>";
        File.WriteAllText(order, orderMarkup);
        File.WriteAllText(line, "<div id=\"line\" gubb-model=\"Shop.Line\"><label id=\"name\" bind-text=\"Name\"></label></div>");

        CliResult successful = await InvokeEntryPointAsync("Gubb.Build", [.. commonArguments,
            "--form", order, orderOutput, "--resource-name", "Shop.Order.gubb",
            "--bindings", "Shop.OrderBindings", orderBindings,
            "--form", line, lineOutput, "--resource-name", "Shop.CustomLine.gubb",
            "--bindings", "Shop.LineBindings", lineBindings]);
        Assert.That(successful.ExitCode, Is.Zero, successful.StandardError);
        using (var stream = File.OpenRead(orderOutput))
        {
            CompiledUiDescription description = CompiledUiCodec.Read(stream);
            Assert.That(description.Nodes.SelectMany(node => node.Properties)
                .Any(property => property.Key == "card-resource" &&
                    Equals(property.Value.Value, "Shop.CustomLine.gubb")), Is.True);
        }
        byte[] goodOrder = File.ReadAllBytes(orderOutput);
        byte[] goodOrderBindings = File.ReadAllBytes(orderBindings);
        byte[] goodLine = File.ReadAllBytes(lineOutput);
        byte[] goodManifest = File.ReadAllBytes(manifest);

        File.WriteAllText(order, orderMarkup.Replace("Line.gubb", "Missing.gubb", StringComparison.Ordinal));
        CliResult missingCard = await InvokeEntryPointAsync("Gubb.Build", [.. commonArguments,
            "--form", order, orderOutput, "--bindings", "Shop.OrderBindings", orderBindings,
            "--form", line, lineOutput, "--resource-name", "Shop.CustomLine.gubb",
            "--bindings", "Shop.LineBindings", lineBindings]);
        Assert.That(missingCard.ExitCode, Is.EqualTo(1));
        Assert.That(missingCard.StandardError, Does.Contain("Missing.gubb"));
        Assert.That(File.ReadAllBytes(orderOutput), Is.EqualTo(goodOrder));
        Assert.That(File.ReadAllBytes(orderBindings), Is.EqualTo(goodOrderBindings));
        Assert.That(File.ReadAllBytes(lineOutput), Is.EqualTo(goodLine));
        Assert.That(File.ReadAllBytes(manifest), Is.EqualTo(goodManifest));

        File.WriteAllText(order, orderMarkup);
        File.WriteAllText(line, """
            <div id="line" gubb-model="Shop.Line">
              <div id="orders" bind-items="Orders" gubb-item-template="Order.gubb"></div>
            </div>
            """);
        CliResult cycle = await InvokeEntryPointAsync("Gubb.Build", [.. commonArguments,
            "--form", order, orderOutput, "--bindings", "Shop.OrderBindings", orderBindings,
            "--form", line, lineOutput, "--bindings", "Shop.LineBindings", lineBindings]);
        Assert.That(cycle.ExitCode, Is.EqualTo(1));
        Assert.That(cycle.StandardError, Does.Contain("cycle"));

        File.Delete(line);
        string embeddedResources = Path.Combine(intermediate, "embedded-resources.txt");
        File.WriteAllText(embeddedResources, lineOutput + "\tShop.CustomLine.gubb" + Environment.NewLine);
        File.WriteAllText(order, orderMarkup.Replace("Line.gubb", "Shop.CustomLine.gubb", StringComparison.Ordinal));
        CliResult helperCollision = await InvokeEntryPointAsync("Gubb.Build", [.. commonArguments,
            "--embedded-resources-file", embeddedResources,
            "--form", order, orderOutput, "--resource-name", "Shop.Order.gubb",
            "--bindings", "Shop.LineBindings", orderBindings]);
        Assert.That(helperCollision.ExitCode, Is.EqualTo(1));
        Assert.That(helperCollision.StandardError, Does.Contain("Shop.LineBindings"));
        Assert.That(File.ReadAllBytes(orderOutput), Is.EqualTo(goodOrder));
        Assert.That(File.ReadAllBytes(orderBindings), Is.EqualTo(goodOrderBindings));
        Assert.That(File.ReadAllBytes(lineOutput), Is.EqualTo(goodLine));
        Assert.That(File.ReadAllBytes(manifest), Is.EqualTo(goodManifest));
    }

    [Test]
    public async Task StarterProjectCompilesLaterProjectAssetsAndReportsLooseAssets()
    {
        using var temporary = new TemporaryDirectory();
        string root = temporary.Path;
        string forms = Directory.CreateDirectory(Path.Combine(root, "Forms")).FullName;
        string assets = Directory.CreateDirectory(Path.Combine(root, "Assets")).FullName;
        string intermediate = Path.Combine(root, "obj", "Release", "net10.0");
        string consumer = Path.Combine(forms, "Form.html");
        string producer = Path.Combine(forms, "ContactCard.html");
        string looseConsumer = Path.Combine(forms, "LooseConsumer.html");
        string looseAsset = Path.Combine(assets, "LooseCard.gubb");
        File.WriteAllText(consumer, "<div><div id=\"details\" gubb-src=\"ContactCard.gubb\"></div></div>");
        File.WriteAllText(producer, "<div><label id=\"name\">Contact card</label></div>");
        File.WriteAllText(looseConsumer, "<div><div id=\"details\" gubb-src=\"../Assets/LooseCard.gubb\"></div></div>");
        using (var stream = File.Create(looseAsset))
            CompiledUiCodec.Write(stream, new CompiledUiDescription(
                [new CompiledNodeDefinition("element", tag: "div")]));

        string consumerOutput = Path.Combine(intermediate, "Form.gubb");
        string producerOutput = Path.Combine(intermediate, "ContactCard.gubb");
        string looseConsumerOutput = Path.Combine(intermediate, "LooseConsumer.gubb");
        string manifest = Path.Combine(intermediate, "loose-assets.txt");
        CliResult result = await InvokeEntryPointAsync("Gubb.Build", [
            "preflight-html", "--project-root", root, "--intermediate-root", intermediate,
            "--write-outputs", "--loose-assets-manifest", manifest, "--root-namespace", "Example",
            "--form", consumer, consumerOutput, "--resource-name", "Example.Form.gubb",
            "--form", producer, producerOutput, "--resource-name", "Example.ContactCard.gubb",
            "--form", looseConsumer, looseConsumerOutput, "--resource-name", "Example.LooseConsumer.gubb"]);

        Assert.That(result.ExitCode, Is.Zero, result.StandardError);
        using (var stream = File.OpenRead(consumerOutput))
        {
            CompiledUiDescription description = CompiledUiCodec.Read(stream);
            Assert.That(description.Nodes.SelectMany(node => node.Properties)
                .Any(property => property.Key == "component-resource" &&
                    Equals(property.Value.Value, "Example.ContactCard.gubb")), Is.True);
        }
        using (var stream = File.OpenRead(looseConsumerOutput))
        {
            CompiledUiDescription description = CompiledUiCodec.Read(stream);
            Assert.That(description.Nodes.SelectMany(node => node.Properties)
                .Any(property => property.Key == "component-resource" &&
                    Equals(property.Value.Value, "Assets/LooseCard.gubb")), Is.True);
        }
        Assert.That(File.ReadAllText(manifest), Is.EqualTo(looseAsset + "\tAssets/LooseCard.gubb" + Environment.NewLine));
    }

    [Test]
    public async Task BuildXamlTracksCssAndPngEditsAndPreservesLastGoodCompiledBytes()
    {
        using var temporary = new TemporaryDirectory();
        string forms = Path.Combine(temporary.Path, "forms");
        string styles = Path.Combine(temporary.Path, "styles");
        string assets = Path.Combine(temporary.Path, "assets");
        Directory.CreateDirectory(forms);
        Directory.CreateDirectory(styles);
        Directory.CreateDirectory(assets);
        string xaml = Path.Combine(forms, "form.xaml");
        string css = Path.Combine(styles, "form.css");
        string png = Path.Combine(assets, "mark.png");
        string output = Path.Combine(temporary.Path, "obj", "form.gubb");
        string fragment = Path.Combine(forms, "fields.xaml");
        string helper = Path.Combine(temporary.Path, "obj", "form.g.cs");
        const string fields = """
            <Panel xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Model="Samples.Fields">
              <TextBox x:Name="query" BindValue="Query" />
            </Panel>
            """;
        File.WriteAllText(fragment, fields);
        File.WriteAllText(xaml, """
            <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Css="../styles/form.css" x:Name="form" Model="Samples.Form">
              <Button x:Name="action" Text="Save" Width="160" />
              <Include x:Name="fields" Source="fields.xaml" BindModel="Fields" />
            </View>
            """);
        File.WriteAllText(css, "#action { width: 120px; -gubb-button-artwork-image: url(\"../assets/mark.png\"); }");
        const string firstPng = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/sXcAAAAASUVORK5CYII=";
        const string secondPng = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/nWQAAAAASUVORK5CYII=";
        File.WriteAllBytes(png, Convert.FromBase64String(firstPng));

        async Task<byte[]> Compile()
        {
            CliResult result = await InvokeEntryPointAsync("Gubb.Build", "compile-html", xaml, output,
                "--no-source-map", "--project-root", temporary.Path, "--bindings", "Samples.Bindings", helper);
            Assert.That(result.ExitCode, Is.EqualTo(0), result.StandardError);
            Assert.That(result.StandardError, Is.Empty);
            return File.ReadAllBytes(output);
        }

        byte[] initial = await Compile();
        AssertCompiledWidth(initial, 120);
        AssertArtworkPayload(initial, firstPng);

        File.WriteAllText(xaml, File.ReadAllText(xaml).Replace("Width=\"160\"", "Width=\"180\"", StringComparison.Ordinal));
        byte[] afterXamlEdit = await Compile();
        Assert.That(afterXamlEdit, Is.Not.EqualTo(initial), "an XAML-only edit updates the compiled form");
        AssertCompiledWidth(afterXamlEdit, 120);
        using (var stream = new MemoryStream(afterXamlEdit))
        {
            var description = Gubb.Compilation.CompiledUiCodec.Read(stream);
            Assert.That(description.Nodes.Single(node => node.Id == "action").InlineStyle
                .Single(style => style.Key == "width").Value.Value,
                Is.EqualTo(Gubb.Layout.LayoutLength.Pixels(180)));
        }

        File.WriteAllText(css, "#action { width: 130px; -gubb-button-artwork-image: url(\"../assets/mark.png\"); }");
        byte[] afterCssEdit = await Compile();
        Assert.That(afterCssEdit, Is.Not.EqualTo(afterXamlEdit), "a CSS-only edit updates the compiled form");
        AssertCompiledWidth(afterCssEdit, 130);
        AssertArtworkPayload(afterCssEdit, firstPng);

        File.WriteAllBytes(png, Convert.FromBase64String(secondPng));
        byte[] afterPngEdit = await Compile();
        Assert.That(afterPngEdit, Is.Not.EqualTo(afterCssEdit), "a PNG-only edit updates the embedded form payload");
        AssertCompiledWidth(afterPngEdit, 130);
        AssertArtworkPayload(afterPngEdit, secondPng);

        byte[] lastHelper = File.ReadAllBytes(helper);
        CliResult alias = await InvokeEntryPointAsync("Gubb.Build", "compile-html", xaml, output,
            "--project-root", temporary.Path, "--bindings", "Samples.Bindings", fragment);
        Assert.That(alias.ExitCode, Is.EqualTo(2));
        Assert.That(File.ReadAllText(fragment), Is.EqualTo(fields));

        File.WriteAllText(fragment, fields.Replace("Query", "Invalid.Property"));
        CliResult invalid = await InvokeEntryPointAsync("Gubb.Build", "preflight-html", "--project-root", temporary.Path,
            "--intermediate-root", Path.GetDirectoryName(output)!, "--form", xaml, output, "--bindings", "Samples.Bindings", helper);
        Assert.That(invalid.ExitCode, Is.EqualTo(1));
        Assert.That(invalid.StandardError, Does.Contain("fields.xaml(2,"));
        Assert.That(File.ReadAllBytes(output), Is.EqualTo(afterPngEdit));
        Assert.That(File.ReadAllBytes(helper), Is.EqualTo(lastHelper));

        File.WriteAllText(fragment, fields);
        File.WriteAllText(css, "#action { width: nope; }");
        CliResult malformed = await InvokeEntryPointAsync("Gubb.Build", "compile-html", xaml, output,
            "--no-source-map", "--project-root", temporary.Path, "--bindings", "Samples.Bindings", helper);
        Assert.That(malformed.ExitCode, Is.EqualTo(1));
        Assert.That(malformed.StandardError, Does.Contain("form.css"));
        Assert.That(File.ReadAllBytes(output), Is.EqualTo(afterPngEdit),
            "a malformed stylesheet must leave the last successful XAML form intact");
    }

    [Test]
    public async Task SourceFormsMsbuildRecompilesXamlCssPngAndSvgInputsAndKeepsLastGoodResourceOnFailure()
    {
        using var temporary = new TemporaryDirectory();
        string repositoryRoot = FindRepositoryRoot();
        string sharedTargets = Path.Combine(repositoryRoot, "samples", "Shared", "Gubb.SourceForms.targets");
        string projectPath = Path.Combine(temporary.Path, "AuthoringInputFixture.csproj");
        string xamlPath = Path.Combine(temporary.Path, "Forms", "form.xaml");
        string htmlPath = Path.Combine(temporary.Path, "Forms", "image.html");
        string cssPath = Path.Combine(temporary.Path, "Styles", "form.css");
        string pngPath = Path.Combine(temporary.Path, "Assets", "mark.png");
        string svgPath = Path.Combine(temporary.Path, "Assets", "mark.svg");
        string htmlPngPath = Path.Combine(temporary.Path, "Assets", "html-mark.png");
        Directory.CreateDirectory(Path.GetDirectoryName(xamlPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(cssPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(pngPath)!);

        File.WriteAllText(projectPath, $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <Nullable>enable</Nullable>
                <ImplicitUsings>enable</ImplicitUsings>
              </PropertyGroup>
              <ItemGroup>
                <GubbStarterForm Include="Forms/image.html">
                  <OutputFile>ImageForm.gubb</OutputFile>
                  <ResourceName>AuthoringInputFixture.ImageForm.gubb</ResourceName>
                </GubbStarterForm>
                <GubbStarterForm Include="Forms/form.xaml">
                  <OutputFile>Form.gubb</OutputFile>
                  <ResourceName>AuthoringInputFixture.Form.gubb</ResourceName>
                </GubbStarterForm>
              </ItemGroup>
              <Import Project="{Xml(sharedTargets)}" />
            </Project>
            """);
        const string originalXaml = """
            <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Css="../Styles/form.css">
              <Button x:Name="action" Text="Save" Width="160" />
            </View>
            """;
        File.WriteAllText(xamlPath, originalXaml);
        File.WriteAllText(cssPath, "#action { width: 120px; -gubb-button-artwork-image: url(\"../Assets/mark.png\"); -gubb-caption-artwork-image: url(\"../Assets/mark.svg\") currentColor; }");
        File.WriteAllText(htmlPath, "<div><img id=\"image\" src=\"../Assets/html-mark.png\"></div>");

        const string firstPng = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/sXcAAAAASUVORK5CYII=";
        const string secondPng = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/nWQAAAAASUVORK5CYII=";
        const string firstSvg = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\"><path d=\"M4 4h16v16H4z\" fill=\"currentColor\"/></svg>";
        const string secondSvg = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\"><path d=\"M4 12a8 8 0 1 0 16 0a8 8 0 1 0-16 0\" fill=\"currentColor\"/></svg>";
        File.WriteAllBytes(pngPath, Convert.FromBase64String(firstPng));
        File.WriteAllText(svgPath, firstSvg);
        File.WriteAllBytes(htmlPngPath, Convert.FromBase64String(firstPng));

        string generatedPath = Path.Combine(temporary.Path, "obj", "Release", "net10.0", "Form.gubb");
        string generatedHtmlPath = Path.Combine(temporary.Path, "obj", "Release", "net10.0", "ImageForm.gubb");
        string assemblyPath = Path.Combine(temporary.Path, "bin", "Release", "net10.0", "AuthoringInputFixture.dll");

        async Task<(int ExitCode, string Output)> Build(bool noRestore)
        {
            var start = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = temporary.Path,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            start.ArgumentList.Add("build");
            start.ArgumentList.Add(projectPath);
            start.ArgumentList.Add("--configuration");
            start.ArgumentList.Add("Release");
            start.ArgumentList.Add("--nologo");
            start.ArgumentList.Add("--verbosity");
            start.ArgumentList.Add("minimal");
            start.ArgumentList.Add("--disable-build-servers");
            start.ArgumentList.Add("-m:1");
            if (noRestore) start.ArgumentList.Add("--no-restore");
            using Process process = Process.Start(start)
                ?? throw new InvalidOperationException("Could not start the ordinary source-form MSBuild.");
            Task<string> standardOutput = process.StandardOutput.ReadToEndAsync();
            Task<string> standardError = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                try
                {
                    if (!process.HasExited) process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException) when (process.HasExited)
                {
                    // The process exited between the check and Kill.
                }

                await process.WaitForExitAsync(CancellationToken.None);
                throw;
            }
            return (process.ExitCode, (await standardOutput) + (await standardError));
        }

        byte[] ReadEmbeddedForm(string resourceName)
        {
            byte[] assemblyBytes = File.ReadAllBytes(assemblyPath);
            var loadContext = new AssemblyLoadContext($"AuthoringInputFixture-{Guid.NewGuid():N}", isCollectible: true);
            try
            {
                using var assemblyStream = new MemoryStream(assemblyBytes, writable: false);
                Assembly assembly = loadContext.LoadFromStream(assemblyStream);
                using Stream resource = assembly.GetManifestResourceStream(resourceName)
                    ?? throw new InvalidOperationException("The ordinary build did not embed the source form resource.");
                using var payload = new MemoryStream();
                resource.CopyTo(payload);
                return payload.ToArray();
            }
            finally { loadContext.Unload(); }
        }

        Gubb.Compilation.CompiledUiDescription ReadDescription(byte[] bytes)
        {
            using var stream = new MemoryStream(bytes, writable: false);
            return Gubb.Compilation.CompiledUiCodec.Read(stream);
        }

        byte[] AssertEmbeddedForm(double cssWidth, double xamlWidth, string expectedPng, string? expectedSvg = null)
        {
            byte[] generated = File.ReadAllBytes(generatedPath);
            byte[] embedded = ReadEmbeddedForm("AuthoringInputFixture.Form.gubb");
            Assert.That(embedded, Is.EqualTo(generated), "The built assembly must contain the generated source form.");
            AssertCompiledWidth(embedded, cssWidth);
            AssertArtworkPayload(embedded, expectedPng);

            Gubb.Compilation.CompiledUiDescription description = ReadDescription(embedded);
            Assert.That(description.Nodes.Single(node => node.Id == "action").InlineStyle
                .Single(style => style.Key == "width").Value.Value,
                Is.EqualTo(Gubb.Layout.LayoutLength.Pixels(xamlWidth)));
            using PreparedUi prepared = Gubb.Compilation.CompiledUiLoader.Prepare(description);
            using var root = new Gubb.Ui.UiRoot();
            root.AddChild(prepared.Instance);
            root.SetStyleSheets([prepared.StyleSheet]);
            new Gubb.Styling.StyleResolver().Update(root);
            Button action = prepared.Instance.Find<Button>("action")!;
            Assert.That(action.TryGetEffectiveStyle(Gubb.Styling.StyleProperties.ButtonArtworkImage,
                out EffectiveStyle<Gubb.Assets.CssArtworkImage?> artwork), Is.True);
            Assert.That(artwork.Value, Is.Not.Null);
            Assert.That(artwork.Value!.TintWithCurrentColor, Is.False);
            Assert.That(artwork.Value.Image, Is.TypeOf<Gubb.Assets.RasterImage>());
            var png = (Gubb.Assets.RasterImage)artwork.Value.Image;
            Assert.That(png.Width, Is.EqualTo(1));
            Assert.That(png.Height, Is.EqualTo(1));
            AssertSvgArtwork(description, expectedSvg ?? firstSvg);
            return embedded;
        }
        void AssertSvgArtwork(Gubb.Compilation.CompiledUiDescription description, string expectedSvg)
        {
            string payload = (string)description.Rules.SelectMany(rule => rule.Declarations)
                .Single(style => style.Key == "-gubb-caption-artwork-image").Value.Value!;
            Assert.That(payload, Is.EqualTo("mask:svg:" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(expectedSvg))));
        }

        byte[] AssertEmbeddedHtmlForm(string expectedPng)
        {
            byte[] generated = File.ReadAllBytes(generatedHtmlPath);
            byte[] embedded = ReadEmbeddedForm("AuthoringInputFixture.ImageForm.gubb");
            Assert.That(embedded, Is.EqualTo(generated), "The built assembly must contain the generated HTML form.");
            Gubb.Compilation.CompiledUiDescription description = ReadDescription(embedded);
            string pngPayload = (string)description.Nodes.Single(node => node.Id == "image").Properties
                .Single(property => property.Key == "png-base64").Value.Value!;
            Assert.That(pngPayload, Is.EqualTo(expectedPng));
            using PreparedUi prepared = Gubb.Compilation.CompiledUiLoader.Prepare(description);
            Gubb.Controls.Image image = prepared.Instance.Find<Gubb.Controls.Image>("image")!;
            Assert.That(image.Source, Is.Not.Null);
            Assert.That((image.Source!.Width, image.Source.Height), Is.EqualTo((1, 1)));
            return embedded;
        }
        void AssertLastGoodForms(byte[] expectedXaml, byte[] expectedHtml, byte[] expectedAssembly)
        {
            Assert.That(File.ReadAllBytes(generatedPath), Is.EqualTo(expectedXaml));
            Assert.That(File.ReadAllBytes(generatedHtmlPath), Is.EqualTo(expectedHtml));
            Assert.That(File.ReadAllBytes(assemblyPath), Is.EqualTo(expectedAssembly));
            Assert.That(ReadEmbeddedForm("AuthoringInputFixture.Form.gubb"), Is.EqualTo(expectedXaml));
            Assert.That(ReadEmbeddedForm("AuthoringInputFixture.ImageForm.gubb"), Is.EqualTo(expectedHtml));
        }

        (int ExitCode, string Output) initialBuild = await Build(noRestore: false);
        Assert.That(initialBuild.ExitCode, Is.EqualTo(0), initialBuild.Output);
        Assert.That(initialBuild.Output, Does.Contain("Build succeeded."));
        byte[] initial = AssertEmbeddedForm(120, 160, firstPng);
        byte[] initialHtml = AssertEmbeddedHtmlForm(firstPng);
        Assert.That(initialHtml, Is.Not.EqualTo(initial), "The HTML and XAML inputs produce distinct compiled forms.");
        byte[] initialAssembly = File.ReadAllBytes(assemblyPath);

        File.WriteAllText(xamlPath, originalXaml.Replace("Width=\"160\"", "Width=\"180\"", StringComparison.Ordinal));
        (int ExitCode, string Output) xamlBuild = await Build(noRestore: true);
        Assert.That(xamlBuild.ExitCode, Is.EqualTo(0), xamlBuild.Output);
        byte[] afterXaml = AssertEmbeddedForm(120, 180, firstPng);
        byte[] afterXamlHtml = AssertEmbeddedHtmlForm(firstPng);
        Assert.That(afterXaml, Is.Not.EqualTo(initial), "An XAML-only source edit must replace the generated and embedded resource.");
        Assert.That(afterXamlHtml, Is.EqualTo(initialHtml), "An XAML-only edit must leave the HTML form unchanged.");

        File.WriteAllText(cssPath, "#action { width: 130px; -gubb-button-artwork-image: url(\"../Assets/mark.png\"); -gubb-caption-artwork-image: url(\"../Assets/mark.svg\") currentColor; }");
        (int ExitCode, string Output) cssBuild = await Build(noRestore: true);
        Assert.That(cssBuild.ExitCode, Is.EqualTo(0), cssBuild.Output);
        byte[] afterCss = AssertEmbeddedForm(130, 180, firstPng);
        byte[] afterCssHtml = AssertEmbeddedHtmlForm(firstPng);
        Assert.That(afterCss, Is.Not.EqualTo(afterXaml), "A linked CSS-only source edit must be compiled by MSBuild.");
        Assert.That(afterCssHtml, Is.EqualTo(afterXamlHtml), "A CSS-only edit must leave the HTML form unchanged.");

        File.WriteAllBytes(pngPath, Convert.FromBase64String(secondPng));
        File.WriteAllBytes(htmlPngPath, Convert.FromBase64String(secondPng));
        (int ExitCode, string Output) pngBuild = await Build(noRestore: true);
        Assert.That(pngBuild.ExitCode, Is.EqualTo(0), pngBuild.Output);
        byte[] afterPng = AssertEmbeddedForm(130, 180, secondPng);
        byte[] afterPngHtml = AssertEmbeddedHtmlForm(secondPng);
        Assert.That(afterPng, Is.Not.EqualTo(afterCss), "A relative PNG-only source edit must update the XAML artwork.");
        Assert.That(afterPngHtml, Is.Not.EqualTo(afterCssHtml), "A relative PNG-only source edit must update the HTML image.");
        byte[] lastGoodAssembly = File.ReadAllBytes(assemblyPath);
        Assert.That(lastGoodAssembly, Is.Not.EqualTo(initialAssembly));

        File.WriteAllText(svgPath, secondSvg);
        (int ExitCode, string Output) svgBuild = await Build(noRestore: true);
        Assert.That(svgBuild.ExitCode, Is.EqualTo(0), svgBuild.Output);
        byte[] afterSvg = AssertEmbeddedForm(130, 180, secondPng, secondSvg);
        Assert.That(afterSvg, Is.Not.EqualTo(afterPng), "A relative SVG-only source edit must update the compiled XAML artwork.");
        lastGoodAssembly = File.ReadAllBytes(assemblyPath);

        File.WriteAllBytes(pngPath, [0x01, 0x02, 0x03]);
        (int ExitCode, string Output) invalidCssPngBuild = await Build(noRestore: true);
        Assert.That(invalidCssPngBuild.ExitCode, Is.Not.EqualTo(0));
        Assert.That(invalidCssPngBuild.Output, Does.Contain("form.css").And.Contain("mark.png"));
        AssertLastGoodForms(afterSvg, afterPngHtml, lastGoodAssembly);

        File.WriteAllBytes(pngPath, Convert.FromBase64String(secondPng));
        (int ExitCode, string Output) recoveredCssPngBuild = await Build(noRestore: true);
        Assert.That(recoveredCssPngBuild.ExitCode, Is.EqualTo(0), recoveredCssPngBuild.Output);
        Assert.That(AssertEmbeddedForm(130, 180, secondPng, secondSvg), Is.EqualTo(afterSvg));
        Assert.That(AssertEmbeddedHtmlForm(secondPng), Is.EqualTo(afterPngHtml));

        File.WriteAllBytes(htmlPngPath, [0x01, 0x02, 0x03]);
        (int ExitCode, string Output) invalidHtmlPngBuild = await Build(noRestore: true);
        Assert.That(invalidHtmlPngBuild.ExitCode, Is.Not.EqualTo(0));
        Assert.That(invalidHtmlPngBuild.Output, Does.Contain("image.html").And.Contain("html-mark.png"));
        AssertLastGoodForms(afterSvg, afterPngHtml, lastGoodAssembly);

        File.WriteAllBytes(htmlPngPath, Convert.FromBase64String(secondPng));
        (int ExitCode, string Output) recoveredHtmlPngBuild = await Build(noRestore: true);
        Assert.That(recoveredHtmlPngBuild.ExitCode, Is.EqualTo(0), recoveredHtmlPngBuild.Output);
        Assert.That(AssertEmbeddedForm(130, 180, secondPng, secondSvg), Is.EqualTo(afterSvg));
        Assert.That(AssertEmbeddedHtmlForm(secondPng), Is.EqualTo(afterPngHtml));

        File.WriteAllText(xamlPath, "<View xmlns=\"urn:gubb\"><Button");
        (int ExitCode, string Output) invalidXamlBuild = await Build(noRestore: true);
        Assert.That(invalidXamlBuild.ExitCode, Is.Not.EqualTo(0));
        Assert.That(invalidXamlBuild.Output, Does.Contain("form.xaml"));
        Assert.That(File.ReadAllBytes(generatedPath), Is.EqualTo(afterSvg));
        Assert.That(File.ReadAllBytes(generatedHtmlPath), Is.EqualTo(afterPngHtml));
        Assert.That(File.ReadAllBytes(assemblyPath), Is.EqualTo(lastGoodAssembly));
        Assert.That(ReadEmbeddedForm("AuthoringInputFixture.Form.gubb"), Is.EqualTo(afterSvg));
        Assert.That(ReadEmbeddedForm("AuthoringInputFixture.ImageForm.gubb"), Is.EqualTo(afterPngHtml));

        File.WriteAllText(xamlPath, originalXaml.Replace("Width=\"160\"", "Width=\"180\"", StringComparison.Ordinal));
        (int ExitCode, string Output) recoveredXamlBuild = await Build(noRestore: true);
        Assert.That(recoveredXamlBuild.ExitCode, Is.EqualTo(0), recoveredXamlBuild.Output);
        Assert.That(AssertEmbeddedForm(130, 180, secondPng, secondSvg), Is.EqualTo(afterSvg));
        Assert.That(AssertEmbeddedHtmlForm(secondPng), Is.EqualTo(afterPngHtml));
    }

    [Test]
    public async Task QuoteFormSourceBuildUsesTheSharedCompilerCommand()
    {
        string repositoryRoot = FindRepositoryRoot();
        string project = Path.Combine(repositoryRoot, "samples", "QuoteForm.Direct", "Gubb.QuoteForm.Direct.csproj");
        string hostPath = Path.Combine(Path.GetTempPath(), "dotnet host", "dotnet.exe");
        string assembly = Path.Combine(repositoryRoot, "tools", "Gubb.Build", "bin", "Debug", "net10.0", "Gubb.Build.dll");

        ProcessResult fallback = await RunMsbuildAsync(project,
            "-getProperty:GubbBuildCommand", "-p:GubbQuotePlatform=Linux", "-p:DOTNET_HOST_PATH=");
        Assert.That(fallback.ExitCode, Is.Zero, fallback.Output);
        Assert.That(fallback.Output.Trim(), Is.EqualTo($"dotnet \"{assembly}\""));

        ProcessResult hostPathCommand = await RunMsbuildAsync(project,
            "-getProperty:GubbBuildCommand", "-p:GubbQuotePlatform=Linux", $"-p:DOTNET_HOST_PATH={hostPath}");
        Assert.That(hostPathCommand.ExitCode, Is.Zero, hostPathCommand.Output);
        Assert.That(hostPathCommand.Output.Trim(), Is.EqualTo($"\"{hostPath}\" \"{assembly}\""));

        ProcessResult explicitCommand = await RunMsbuildAsync(project,
            "-getProperty:GubbBuildCommand", "-p:GubbQuotePlatform=Linux",
            "-p:DOTNET_HOST_PATH=", "-p:GubbBuildCommand=custom compiler command");
        Assert.That(explicitCommand.ExitCode, Is.Zero, explicitCommand.Output);
        Assert.That(explicitCommand.Output.Trim(), Is.EqualTo("custom compiler command"));
    }

    [TestCase("root-html")]
    [TestCase("linked-css")]
    [TestCase("imported-css")]
    [TestCase("included-partial")]
    public async Task SourceFormsMsbuildBuildAndPublishReportPhysicalDiagnosticsAndKeepLastGoodOutputs(string sourceKind)
    {
        using var temporary = new TemporaryDirectory();
        string repositoryRoot = FindRepositoryRoot();
        string projectDirectory = temporary.Path;
        File.Copy(Path.Combine(repositoryRoot, "global.json"), Path.Combine(projectDirectory, "global.json"));

        string html = Path.Combine(projectDirectory, "Form.html");
        string linkedCss = Path.Combine(projectDirectory, "form.css");
        string importedCss = Path.Combine(projectDirectory, "details.css");
        string partial = Path.Combine(projectDirectory, "menu.html");
        string targets = Path.Combine(repositoryRoot, "samples", "Shared", "Gubb.SourceForms.targets");
        File.WriteAllText(html, "<div><label id=\"message\">Source form</label></div>");
        File.WriteAllText(linkedCss, "#message { width: 80px; }");
        File.WriteAllText(importedCss, "#message { height: 24px; }");
        File.WriteAllText(partial, "<div class=\"menu\"><span>Ready</span></div>");

        if (sourceKind is "linked-css" or "imported-css")
            File.WriteAllText(html, "<link rel=\"stylesheet\" href=\"form.css\"><div><label id=\"message\">Source form</label></div>");
        if (sourceKind == "imported-css")
            File.WriteAllText(linkedCss, "@import \"details.css\";\n#message { width: 80px; }");
        if (sourceKind == "included-partial")
            File.WriteAllText(html, "<div>\n  <div id=\"menu\" gubb-include=\"menu.html\"></div>\n</div>");

        string projectPath = Path.Combine(projectDirectory, "SourceDiagnosticFixture.csproj");
        File.WriteAllText(projectPath, $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <Nullable>enable</Nullable>
                <ImplicitUsings>enable</ImplicitUsings>
              </PropertyGroup>
              <ItemGroup>
                <GubbStarterForm Include="Form.html">
                  <OutputFile>Form.gubb</OutputFile>
                  <ResourceName>SourceDiagnosticFixture.Form.gubb</ResourceName>
                </GubbStarterForm>
              </ItemGroup>
              <Import Project="{Xml(targets)}" />
            </Project>
            """);
        File.WriteAllText(Path.Combine(projectDirectory, "Fixture.cs"), "namespace SourceDiagnosticFixture; internal sealed class Fixture { }");

        string generatedForm = Path.Combine(projectDirectory, "obj", "Release", "net10.0", "Form.gubb");
        string builtAssembly = Path.Combine(projectDirectory, "bin", "Release", "net10.0", "SourceDiagnosticFixture.dll");
        string publishedAssembly = Path.Combine(projectDirectory, "bin", "Release", "net10.0", "publish", "SourceDiagnosticFixture.dll");

        async Task<ProcessResult> RunDotnetAsync(string operation)
        {
            var start = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = projectDirectory,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            start.ArgumentList.Add(operation);
            start.ArgumentList.Add(projectPath);
            start.ArgumentList.Add("--configuration");
            start.ArgumentList.Add("Release");
            start.ArgumentList.Add("--nologo");
            start.ArgumentList.Add("--verbosity");
            start.ArgumentList.Add("minimal");
            start.ArgumentList.Add("--disable-build-servers");
            start.ArgumentList.Add("-m:1");
            using Process process = Process.Start(start)
                ?? throw new InvalidOperationException($"Could not start dotnet {operation} for the source-form fixture.");
            Task<string> standardOutput = process.StandardOutput.ReadToEndAsync();
            Task<string> standardError = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                try
                {
                    if (!process.HasExited) process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException) when (process.HasExited)
                {
                    // The process exited between the check and Kill.
                }

                await process.WaitForExitAsync(CancellationToken.None);
                throw;
            }
            return new ProcessResult(process.ExitCode, (await standardOutput) + (await standardError));
        }

        byte[][] CaptureLastGoodOutputs()
        {
            Assert.That(File.Exists(generatedForm), Is.True, "The successful source build must leave its compiled form.");
            Assert.That(File.Exists(builtAssembly), Is.True, "The successful source build must leave its assembly.");
            Assert.That(File.Exists(publishedAssembly), Is.True, "The successful source publish must leave its assembly.");
            return [
                File.ReadAllBytes(generatedForm),
                File.ReadAllBytes(builtAssembly),
                File.ReadAllBytes(publishedAssembly)
            ];
        }

        void AssertLastGoodOutputs(byte[][] expected)
        {
            Assert.That(File.ReadAllBytes(generatedForm), Is.EqualTo(expected[0]));
            Assert.That(File.ReadAllBytes(builtAssembly), Is.EqualTo(expected[1]));
            Assert.That(File.ReadAllBytes(publishedAssembly), Is.EqualTo(expected[2]));
        }

        (string SourcePath, string Malformed, int Line, int Column, string Diagnostic) failure = sourceKind switch
        {
            "root-html" => (html, "<div>\n  <gubb-menu-bar></gubb-menu-bar>\n</div>", 2, 3,
                "An authored menu bar requires at least one top-level menu."),
            "linked-css" => (linkedCss, "div {\n  not-a-property: 1px;\n}", 2, 3,
                "Unsupported or invalid CSS value '1px' for 'not-a-property'"),
            "imported-css" => (importedCss, "div {\n  not-a-property: 1px;\n}", 2, 3,
                "Unsupported or invalid CSS value '1px' for 'not-a-property'"),
            "included-partial" => (partial, "<div>\n  <gubb-menu-bar></gubb-menu-bar>\n</div>", 2, 3,
                "An authored menu bar must be the single direct-child gubb-menu-bar of the form root"),
            _ => throw new ArgumentOutOfRangeException(nameof(sourceKind))
        };

        ProcessResult build = await RunDotnetAsync("build");
        Assert.That(build.ExitCode, Is.Zero, build.Output);
        ProcessResult publish = await RunDotnetAsync("publish");
        Assert.That(publish.ExitCode, Is.Zero, publish.Output);
        byte[][] lastGood = CaptureLastGoodOutputs();

        File.WriteAllText(failure.SourcePath, failure.Malformed);
        ProcessResult invalidBuild = await RunDotnetAsync("build");
        Assert.That(invalidBuild.ExitCode, Is.Not.EqualTo(0), invalidBuild.Output);
        AssertMsbuildGubb1001(invalidBuild.Output, failure.SourcePath, failure.Line, failure.Column, failure.Diagnostic, projectPath);
        AssertLastGoodOutputs(lastGood);

        ProcessResult invalidPublish = await RunDotnetAsync("publish");
        Assert.That(invalidPublish.ExitCode, Is.Not.EqualTo(0), invalidPublish.Output);
        AssertMsbuildGubb1001(invalidPublish.Output, failure.SourcePath, failure.Line, failure.Column, failure.Diagnostic, projectPath);
        AssertLastGoodOutputs(lastGood);
    }

    private static void AssertMsbuildGubb1001(string output, string sourcePath, int line, int column,
        string diagnostic, string projectPath)
    {
        string fullProjectPath = Path.GetFullPath(projectPath);
        string prefix = $"{Path.GetFullPath(sourcePath)}({line},{column}): error GUBB1001:";
        string suffix = $" [{fullProjectPath}]";
        string[] recognized = output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.Ordinal)
            .Where(value => value.StartsWith(prefix, StringComparison.Ordinal) && value.EndsWith(suffix, StringComparison.Ordinal))
            .ToArray();
        Assert.That(recognized, Has.Length.EqualTo(1), output);
        Assert.That(recognized[0], Does.Contain(diagnostic));
        Assert.That(recognized[0], Does.EndWith(suffix),
            "MSBuild must recognise the compiler line as an error and attach its consumer project context.");
    }

    private static void AssertCompiledWidth(byte[] payload, double expected)
    {
        using var stream = new MemoryStream(payload);
        var description = Gubb.Compilation.CompiledUiCodec.Read(stream);
        Assert.That(description.Rules.SelectMany(rule => rule.Declarations)
            .Single(style => style.Key == "width").Value.Value,
            Is.EqualTo(Gubb.Layout.LayoutLength.Pixels(expected)));
    }

    private static void AssertArtworkPayload(byte[] payload, string expected)
    {
        using var stream = new MemoryStream(payload);
        var description = Gubb.Compilation.CompiledUiCodec.Read(stream);
        Assert.That(description.Rules.SelectMany(rule => rule.Declarations)
            .Single(style => style.Key == "-gubb-button-artwork-image").Value.Value,
            Is.EqualTo(expected));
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
            string[] appearance = asset.Html == "calculator.html"
                ? ["--css", "samples/Calculator/calculator-appearance.css", Path.Combine(project, "calculator-appearance.css")]
                : [];
            string[] bindings = asset.Project == "JobsDesk"
                ? ["--bindings", "Gubb.JobsDesk.JobsDeskFormView", Path.Combine(temporary.Path, "jobs-desk.bindings.g.cs")]
                : [];
            CliResult compile = await InvokeEntryPointAsync("Gubb.Build", ["compile-html", html, generated, "--no-source-map",
                "--document-id", "samples/" + asset.Project + "/" + asset.Html,
                "--css", "samples/" + asset.Project + "/" + asset.Css, css, .. appearance, .. bindings]);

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

    private static Task<ProcessResult> RunMsbuildAsync(string projectFile) =>
        RunMsbuildAsync(projectFile, "-t:CheckStarterFormValidation");

    private static async Task<ProcessResult> RunMsbuildAsync(string projectFile, params string[] arguments)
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
        foreach (string argument in arguments)
            start.ArgumentList.Add(argument);
        using Process process = Process.Start(start) ?? throw new InvalidOperationException("Could not start dotnet msbuild.");
        Task<string> standardOutput = process.StandardOutput.ReadToEndAsync();
        Task<string> standardError = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await process.WaitForExitAsync(timeout.Token);
        return new ProcessResult(process.ExitCode, (await standardOutput) + (await standardError));
    }

    private static string Xml(string value) => System.Security.SecurityElement.Escape(value) ?? string.Empty;

    private static IEnumerable<MetadataReference> TrustedPlatformReferences() =>
        ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))!
            .Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path));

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
