using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using Gubb.Notifications.Generator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class ReferencedModelBindingGeneratorTests
{
    [Test]
    public void MetadataPropertyDiagnosticsPointToTheConsumerSelection()
    {
        const string modelSource = """
            using System;
            namespace ExternalFixture;
            public class Customer { public Span<int> Buffer => default; public int Existing { get; } }
            """;
        CSharpCompilation modelCompilation = Compile(modelSource, "ExternalDiagnosticModelFixture");
        using var modelImage = new MemoryStream();
        Assert.That(modelCompilation.Emit(modelImage).Success, Is.True);
        MetadataReference modelReference = MetadataReference.CreateFromImage(modelImage.ToArray());
        const string consumerSource = """
            using Gubb.Controls;
            namespace ConsumerFixture;
            [GubbBindingsFor(typeof(ExternalFixture.Customer))]
            internal static partial class CustomerBindings { public static int Existing { get; } }
            """;
        _ = RunGenerator(consumerSource, out GeneratorDriverRunResult result,
            "ExternalDiagnosticConsumerFixture", [modelReference]);

        Diagnostic[] diagnostics = result.Diagnostics.Where(diagnostic =>
            diagnostic.Id is "GUBB2003" or "GUBB2004").ToArray();
        Assert.That(diagnostics.Select(diagnostic => diagnostic.Id), Is.EquivalentTo(new[] { "GUBB2003", "GUBB2004" }));
        Assert.That(diagnostics.All(diagnostic => diagnostic.Location.IsInSource), Is.True);
    }

    [Test]
    public void GeneratesBindingsFromPublicPropertiesOnAnUnchangedReferencedModel()
    {
        const string modelSource = """
            using System.ComponentModel;
            namespace ExternalFixture;
            public class CustomerBase
            {
                public string Inherited { get; set; } = "";
                public string Hidden { get; set; } = "base";
                public string Name { get; set; } = "base name";
            }
            public class Customer : CustomerBase, INotifyPropertyChanged
            {
                private string _postcode = "";
                public void SetInherited(string value)
                {
                    base.Inherited = value;
                    PropertyChanged?.Invoke(this, new(nameof(Inherited)));
                    PropertyChanged?.Invoke(this, new(nameof(Description)));
                }
                public string Postcode
                {
                    get => _postcode;
                    set
                    {
                        _postcode = value;
                        PropertyChanged?.Invoke(this, new(nameof(Postcode)));
                        PropertyChanged?.Invoke(this, new(nameof(Description)));
                    }
                }
                public string OtherPostcode { get; set; } = "";
                public new string Name { private get; set; } = "hidden name";
                public string Description => $"{Postcode} ({Inherited})";
                public string PrivateSet { get; private set; } = "private";
                public string InternalSet { get; internal set; } = "internal";
                public string InitOnly { get; init; } = "init";
                private new string Hidden { get; set; } = "private";
                public event PropertyChangedEventHandler? PropertyChanged;
            }
            """;
        CSharpCompilation modelCompilation = Compile(modelSource, "ExternalModelFixture");
        using var modelImage = new MemoryStream();
        Assert.That(modelCompilation.Emit(modelImage).Success, Is.True);
        byte[] originalModel = modelImage.ToArray();
        MetadataReference modelReference = MetadataReference.CreateFromImage(originalModel);
        const string consumerSource = """
            using System;
            using Gubb.Controls;
            namespace ConsumerFixture;
            [GubbBindingsFor(typeof(ExternalFixture.Customer))]
            internal static partial class CustomerBindings { }
            public static class Exercise
            {
                public static string[] Run()
                {
                    var source = new ExternalFixture.Customer { Postcode = "initial", Inherited = "first" };
                    var replacement = new ExternalFixture.Customer { Postcode = "replacement", Inherited = "second" };
                    var target = new TextBox();
                    var sibling = new TextBox();
                    var description = new Label();
                    using UiBindingAttachment<ExternalFixture.Customer> attachment =
                        UiBinding.BindTextAttachment(target, source, CustomerBindings.Postcode);
                    using IDisposable siblingBinding = UiBinding.BindText(sibling, source, CustomerBindings.Postcode);
                    using IDisposable descriptionBinding = UiBinding.BindOneWay(description, source,
                        CustomerBindings.Description, static (control, value) => control.Text = value);

                    string initial = $"{target.Text}|{sibling.Text}|{description.Text}";
                    source.Postcode = "from model";
                    string modelEdit = $"{target.Text}|{sibling.Text}";
                    target.Text = "from target";
                    string targetEdit = $"{source.Postcode}|{sibling.Text}|{description.Text}";

                    attachment.TryReplaceSource(replacement);
                    string replaced = $"{target.Text}|{sibling.Text}|{description.Text}";
                    source.Postcode = "retired";
                    string retired = $"{target.Text}|{sibling.Text}";
                    source.SetInherited("changed inherited");
                    string computed = description.Text;
                    attachment.Dispose();
                    replacement.Postcode = "after disposal";
                    string disposed = $"{target.Text}|{description.Text}";
                    return [initial, modelEdit, targetEdit, replaced, retired, computed, disposed, ReadHidden(source)];
                }
                public static string ReadHidden(ExternalFixture.Customer source) => source.Hidden;
            }
            """;
        CSharpCompilation output = RunGenerator(consumerSource, out GeneratorDriverRunResult result,
            additionalReferences: [modelReference]);

        Assert.That(result.Diagnostics, Is.Empty);
        string generated = result.Results.SelectMany(item => item.GeneratedSources)
            .Single(item => item.HintName.EndsWith("CustomerBindings.ModelBindings.g.cs", StringComparison.Ordinal))
            .SourceText.ToString();
        Assert.That(generated, Does.Contain("UiWritableSourceProperty<global::ExternalFixture.Customer, string> Postcode"));
        Assert.That(generated, Does.Contain("model.Postcode = value"));
        Assert.That(generated, Does.Contain("Inherited"));
        Assert.That(generated, Does.Contain("Description"));
        Assert.That(generated, Does.Contain("UiSourceProperty<global::ExternalFixture.Customer, string> PrivateSet"));
        Assert.That(generated, Does.Contain("UiSourceProperty<global::ExternalFixture.Customer, string> InternalSet"));
        Assert.That(generated, Does.Contain("UiSourceProperty<global::ExternalFixture.Customer, string> InitOnly"));
        Assert.That(generated, Does.Contain("UiWritableSourceProperty<global::ExternalFixture.Customer, string> Hidden"));
        Assert.That(generated, Does.Not.Contain(" Name { get; }"),
            "A public declaration with an unreadable getter hides the base property from generated consumers.");
        Assert.That(generated, Does.Contain("OtherPostcode"));
        using var image = new MemoryStream();
        var emit = output.Emit(image);
        Assert.That(emit.Success, Is.True, string.Join(Environment.NewLine, emit.Diagnostics));
        AssemblyLoadContext context = AssemblyLoadContext.Default;
        using var modelLoadStream = new MemoryStream(originalModel);
        _ = context.LoadFromStream(modelLoadStream);
        image.Position = 0;
        Assembly consumer = context.LoadFromStream(image);
        Type exercise = consumer.GetType("ConsumerFixture.Exercise", throwOnError: true)!;
        string[] observations = (string[])exercise.GetMethod("Run", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, null)!;
        Assert.That(observations, Is.EqualTo(new[]
        {
            "initial|initial|initial (first)",
            "from model|from model",
            "from target|from target|from target (first)",
            "replacement|from target|from target (first)",
            "replacement|retired",
            "retired (changed inherited)",
            "replacement|retired (changed inherited)",
            "base"
        }));
        Assert.That(originalModel, Is.EqualTo(modelImage.ToArray()), "The referenced model bytes are not rewritten.");
    }

    [Test]
    public void RespectsInheritedAndHiddenMembersAndKeepsCompanionsDistinctAcrossNamespaces()
    {
        const string source = """
            using System.Collections.Generic;
            using Gubb.Controls;
            namespace A_B
            {
                public class BaseModel
                {
                    public string Shared { get; set; } = "base";
                    public string Inherited { get; set; } = "inherited";
                    public string Hidden { get; set; } = "base hidden";
                }
                public class Customer : BaseModel
                {
                    public new int Shared { get; set; }
                    private new bool Hidden { get; set; }
                    public string @class { get; set; } = "keyword";
                    public List<string>? Items { get; set; }
                    public int? Count { get; set; }
                    private string InternalNote { get; set; } = "";
                }
                [GubbBindingsFor(typeof(Customer))]
                public static partial class CustomerBindings { }
            }
            namespace A.B
            {
                using Gubb.Controls;
                internal class Customer { public bool Active { get; set; } }
                [GubbBindingsFor(typeof(Customer))]
                public static partial class CustomerBindings { }
            }
            """;
        CSharpCompilation output = RunGenerator(source, out GeneratorDriverRunResult result,
            "ModelBindingNamespaceFixture");

        Assert.That(result.Diagnostics, Is.Empty);
        string[] generated = result.Results.SelectMany(item => item.GeneratedSources)
            .Where(item => item.HintName.EndsWith(".ModelBindings.g.cs", StringComparison.Ordinal))
            .Select(item => item.SourceText.ToString()).ToArray();
        Assert.That(generated, Has.Length.EqualTo(2));
        string first = generated.Single(item => item.Contains("A_B.Customer", StringComparison.Ordinal));
        Assert.That(first, Does.Contain("UiWritableSourceProperty<global::A_B.Customer, int> Shared"));
        Assert.That(first, Does.Contain("Inherited"));
        Assert.That(first, Does.Contain("UiWritableSourceProperty<global::A_B.Customer, string> Hidden"));
        Assert.That(first, Does.Contain("Items"));
        Assert.That(first, Does.Contain("Count"));
        Assert.That(first, Does.Contain("model.@class"));
        Assert.That(first, Does.Not.Contain("InternalNote"));
        string second = generated.Single(item => item.Contains("A.B.Customer", StringComparison.Ordinal));
        Assert.That(second, Does.Contain("internal static global::Gubb.Controls.UiWritableSourceProperty"));
        using var image = new MemoryStream();
        var emit = output.Emit(image);
        Assert.That(emit.Success, Is.True, string.Join(Environment.NewLine, emit.Diagnostics));
    }

    private static CSharpCompilation RunGenerator(string source, out GeneratorDriverRunResult result,
        string assemblyName = "ReferencedModelBindingFixture",
        IEnumerable<MetadataReference>? additionalReferences = null)
    {
        CSharpCompilation input = Compile(source, assemblyName, additionalReferences);
        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new NotifyChangesGenerator().AsSourceGenerator(), new ModelBindingSourceGenerator().AsSourceGenerator()],
            parseOptions: parseOptions);
        driver = driver.RunGeneratorsAndUpdateCompilation(input, out var updated, out _);
        result = driver.GetRunResult();
        return (CSharpCompilation)updated;
    }

    private static CSharpCompilation Compile(string source, string assemblyName,
        IEnumerable<MetadataReference>? additionalReferences = null)
    {
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview));
        IEnumerable<MetadataReference> references = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))!
            .Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path))
            .Append(MetadataReference.CreateFromFile(typeof(Gubb.Controls.UiBinding).Assembly.Location));
        if (additionalReferences is not null) references = references.Concat(additionalReferences);
        return CSharpCompilation.Create(assemblyName, [tree], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }
}
