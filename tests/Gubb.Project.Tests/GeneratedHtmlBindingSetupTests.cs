using System.Reflection;
using System.Runtime.ExceptionServices;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Html;
using Gubb.Ui;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class GeneratedHtmlBindingSetupTests
{
    private const string ModelSource = """
        using System;
        using System.ComponentModel;
        namespace Samples
        {
        public sealed class Address : INotifyPropertyChanged
        {
            private PropertyChangedEventHandler? _changed;
            public event PropertyChangedEventHandler? PropertyChanged { add { _changed += value; } remove { _changed -= value; } }
            public string City => "London";
        }
        public sealed class RootModel : INotifyPropertyChanged
        {
            private PropertyChangedEventHandler? _handlers;
            public Action? OnFirstGet;
            public Action? OnSecondGet;
            public Action? OnShippingGet;
            public Action? OnSubscribe;
            public int Adds, Removes;
            public event PropertyChangedEventHandler? PropertyChanged
            {
                add { Adds++; _handlers += value; var action = OnSubscribe; OnSubscribe = null; action?.Invoke(); }
                remove { Removes++; _handlers -= value; }
            }
            public string First { get { var action = OnFirstGet; OnFirstGet = null; action?.Invoke(); return "First"; } set { } }
            public string Second { get { var action = OnSecondGet; OnSecondGet = null; action?.Invoke(); return "Second"; } set { } }
            public Address ShippingAddress { get { var action = OnShippingGet; OnShippingGet = null; action?.Invoke(); return new Address(); } }
            public Address BillingAddress => new Address();
            public void Raise() => _handlers?.Invoke(this, new PropertyChangedEventArgs(nameof(First)));
        }
        }
        """;

    [Test]
    public void Initial_getter_replacing_later_target_rolls_back_and_retry_binds_replacement()
    {
        using PreparedUi prepared = PrepareRoot(out string generated);
        var form = prepared.Instance;
        Label oldSecond = form.Find<Label>("second")!;
        GeneratedWitness witness = CompileGenerated(generated);
        SetCallback(witness.Model, "OnFirstGet", () => Replace(form, oldSecond, new Label { Id = "second" }));

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => Attach(witness, form))!;
        Assert.That(error.Message, Does.Contain("second"));
        Assert.That(GetInt(witness.Model, "Adds"), Is.EqualTo(GetInt(witness.Model, "Removes")));

        IDisposable lifetime = Attach(witness, form);
        Label replacement = form.Find<Label>("second")!;
        Assert.That(replacement.Text, Is.EqualTo("Second"));
        witness.Model.GetType().GetMethod("Raise")!.Invoke(witness.Model, null);
        Assert.That(form.Find<Label>("first")!.Text, Is.EqualTo("First"));
        lifetime.Dispose();
    }

    [Test]
    public void Final_subscription_replacing_its_own_target_rolls_back_and_retry_binds_live_target()
    {
        using PreparedUi prepared = PrepareSingleRoot(out string generated);
        var form = prepared.Instance;
        Label oldTarget = form.Find<Label>("first")!;
        GeneratedWitness witness = CompileGenerated(generated);
        SetCallback(witness.Model, "OnSubscribe", () => Replace(form, oldTarget, new Label { Id = "first" }));

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => Attach(witness, form))!;
        Assert.That(error.Message, Does.Contain("first"));
        Assert.That(GetInt(witness.Model, "Adds"), Is.EqualTo(GetInt(witness.Model, "Removes")));

        IDisposable lifetime = Attach(witness, form);
        Label replacement = form.Find<Label>("first")!;
        Assert.That(replacement.Text, Is.EqualTo("First"));
        lifetime.Dispose();
    }

    [Test]
    public void Partial_model_getter_replacing_captured_scope_fails_before_install_then_retry_succeeds()
    {
        using var directory = new TemporaryDirectory();
        string partialDir = Path.Combine(directory.Path, "parts");
        Directory.CreateDirectory(partialDir);
        string mainPath = Path.Combine(directory.Path, "order.html");
        File.WriteAllText(Path.Combine(partialDir, "shipping.html"), "<div data-gubb-model=\"Samples.Address\"><label id=\"city\" data-gubb-bind-text=\"City\">default</label></div>");
        const string html = "<div id=\"form\" data-gubb-model=\"Samples.RootModel\"><div id=\"shipping\" data-gubb-include=\"parts/shipping.html\" data-gubb-bind-model=\"ShippingAddress\"></div></div>";
        File.WriteAllText(mainPath, html);
        HtmlBindingPlan? plan = null;
        var compiled = HtmlUiCompiler.CompileWithRelativeCss(html, mainPath, includeSourceMap: true,
            projectRoot: directory.Path, bindings: observed => plan = observed);
        string generated = plan!.GenerateCSharp("Samples.Bindings");
        using PreparedUi prepared = CompiledUiLoader.Prepare(compiled.Description);
        var form = prepared.Instance;
        UiInstance oldScope = form.FindAll<UiInstance>("shipping").Single();
        GeneratedWitness witness = CompileGenerated(generated);
        SetCallback(witness.Model, "OnShippingGet", () =>
        {
            form.Remove(oldScope);
            form.Add(new UiInstance { Id = "shipping" });
        });

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => Attach(witness, form))!;
        Assert.That(error.Message, Does.Contain("shipping"));
        Assert.That(GetInt(witness.Model, "Adds"), Is.Zero);

        UiInstance replacedScope = form.FindAll<UiInstance>("shipping").Single();
        Assert.That(form.Remove(replacedScope), Is.True);
        form.Add(oldScope);
        SetCallback(witness.Model, "OnShippingGet", () => ReinsertSame(form, oldScope));
        InvalidOperationException roundTripError = Assert.Throws<InvalidOperationException>(() => Attach(witness, form))!;
        Assert.That(roundTripError.Message, Does.Contain("shipping"));
        Assert.That(GetInt(witness.Model, "Adds"), Is.Zero);

        IDisposable lifetime = Attach(witness, form);
        Assert.That(form.FindAll<UiInstance>("shipping").Single().Find<Label>("city")!.Text, Is.EqualTo("London"));
        lifetime.Dispose();
    }

    [Test]
    public void Separate_shipping_and_billing_partial_instances_bind_normally()
    {
        using var directory = new TemporaryDirectory();
        string partialDir = Path.Combine(directory.Path, "parts");
        Directory.CreateDirectory(partialDir);
        string mainPath = Path.Combine(directory.Path, "order.html");
        File.WriteAllText(Path.Combine(partialDir, "address.html"), "<div data-gubb-model=\"Samples.Address\"><label id=\"city\" data-gubb-bind-text=\"City\">default</label></div>");
        const string html = "<div id=\"form\" data-gubb-model=\"Samples.RootModel\"><div id=\"shipping\" data-gubb-include=\"parts/address.html\" data-gubb-bind-model=\"ShippingAddress\"></div><div id=\"billing\" data-gubb-include=\"parts/address.html\" data-gubb-bind-model=\"BillingAddress\"></div></div>";
        File.WriteAllText(mainPath, html);
        HtmlBindingPlan? plan = null;
        var compiled = HtmlUiCompiler.CompileWithRelativeCss(html, mainPath, includeSourceMap: true,
            projectRoot: directory.Path, bindings: observed => plan = observed);
        string generated = plan!.GenerateCSharp("Samples.Bindings");
        using PreparedUi prepared = CompiledUiLoader.Prepare(compiled.Description);
        UiInstance form = prepared.Instance;
        GeneratedWitness witness = CompileGenerated(generated);

        using IDisposable lifetime = Attach(witness, form);
        UiInstance shipping = form.FindAll<UiInstance>("shipping").Single();
        UiInstance billing = form.FindAll<UiInstance>("billing").Single();
        Assert.That(shipping, Is.Not.SameAs(billing));
        Assert.That(shipping.Find<Label>("city")!.Text, Is.EqualTo("London"));
        Assert.That(billing.Find<Label>("city")!.Text, Is.EqualTo("London"));
    }

    private static PreparedUi PrepareRoot(out string generated)
    {
        const string html = "<div id=\"form\" data-gubb-model=\"Samples.RootModel\"><label id=\"first\" data-gubb-bind-text=\"First\">a</label><label id=\"second\" data-gubb-bind-text=\"Second\">b</label></div>";
        return Prepare(html, out generated);
    }

    private static PreparedUi PrepareSingleRoot(out string generated)
    {
        const string html = "<div id=\"form\" data-gubb-model=\"Samples.RootModel\"><label id=\"first\" data-gubb-bind-text=\"First\">a</label></div>";
        return Prepare(html, out generated);
    }

    private static PreparedUi Prepare(string html, out string generated)
    {
        HtmlBindingPlan? plan = null;
        var description = HtmlUiCompiler.CompileWithBindings(html, "binding.html", includeSourceMap: true, bindings: observed => plan = observed);
        generated = plan!.GenerateCSharp("Samples.Bindings");
        return CompiledUiLoader.Prepare(description);
    }

    private static GeneratedWitness CompileGenerated(string generated)
    {
        string trusted = (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!;
        IEnumerable<MetadataReference> references = trusted.Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path))
            .Concat(new[] { typeof(UiInstance).Assembly.Location, typeof(HtmlUiCompiler).Assembly.Location }
                .Select(path => MetadataReference.CreateFromFile(path)));
        CSharpCompilation compilation = CSharpCompilation.Create("GeneratedBindingWitness_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(ModelSource), CSharpSyntaxTree.ParseText(generated)], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var image = new MemoryStream();
        Microsoft.CodeAnalysis.Emit.EmitResult result = compilation.Emit(image);
        Assert.That(result.Success, Is.True, string.Join(Environment.NewLine, result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        image.Position = 0;
        Assembly assembly = Assembly.Load(image.ToArray());
        Type modelType = assembly.GetType("Samples.RootModel", throwOnError: true)!;
        Type bindings = assembly.GetType("Samples.Bindings", throwOnError: true)!;
        MethodInfo attach = bindings.GetMethod("Attach", BindingFlags.Static | BindingFlags.NonPublic)!;
        return new GeneratedWitness(attach, modelType.GetConstructor(Type.EmptyTypes)!.Invoke(null)!);
    }

    private static IDisposable Attach(GeneratedWitness witness, UiInstance form)
    {
        try { return (IDisposable)witness.Attach.Invoke(null, [form, witness.Model])!; }
        catch (TargetInvocationException error) when (error.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(error.InnerException).Throw();
            throw;
        }
    }

    private static void SetCallback(object model, string field, Action callback) => model.GetType().GetField(field)!.SetValue(model, callback);
    private static int GetInt(object model, string property) => (int)model.GetType().GetField(property)!.GetValue(model)!;
    private static void Replace(UiInstance form, UiElement oldTarget, UiElement replacement)
    {
        Assert.That(form.Remove(oldTarget), Is.True);
        form.Add(replacement);
    }

    private static void ReinsertSame(UiInstance form, UiElement target)
    {
        Assert.That(form.Remove(target), Is.True);
        form.Add(target);
    }

    private sealed record GeneratedWitness(MethodInfo Attach, object Model);

    private sealed class TemporaryDirectory : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("gubb-bindings-");
        internal string Path => _directory.FullName;
        public void Dispose() => _directory.Delete(recursive: true);
    }
}
