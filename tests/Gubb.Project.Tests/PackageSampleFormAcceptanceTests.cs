using System.Reflection;
using Gubb.Assets;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Html;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
[NonParallelizable]
public sealed class PackageSampleFormAcceptanceTests
{
    private const BindingFlags InstanceMembers = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    [Test]
    public void Starter_sample_loads_increments_and_closes_its_actual_form()
    {
        Assembly assembly = CompileSample("GubbStarterSample", "Gubb.Starter",
            ["StarterForm.cs"], [("Form.html", "GubbStarter.Form.gubb")]);
        UiForm form = CreateForm(assembly, "Gubb.Starter.StarterForm");

        ShippingBillingBindingAcceptanceTests.RunActualForm(form, window =>
        {
            UiInstance root = window.Content.Root.Children.OfType<UiInstance>().Single();
            Label count = root.Find<Label>("count")!;
            Button increment = root.Find<Button>("increment")!;
            Assert.That(count.Text, Is.EqualTo("Count: 7"));
            increment.DispatchClick();
            Assert.That(count.Text, Is.EqualTo("Count: 8"));
            window.RequestClose();
            Assert.That(window.State, Is.EqualTo(UiWindowState.Closed));
        });
    }

    [Test]
    public void TwoForm_sample_opens_independent_and_owned_forms_and_retires_the_owned_group()
    {
        Assembly assembly = CompileSample("GubbStarterTwoFormSample", "Gubb.Starter.TwoForm",
            ["CounterForm.cs", "StatusForm.cs"],
            [("Forms/Counter/Form.html", "GubbStarter.TwoForm.Counter.gubb"),
             ("Forms/Status/Form.html", "GubbStarter.TwoForm.Status.gubb")]);
        UiForm form = CreateForm(assembly, "Gubb.Starter.TwoForm.CounterForm");

        ShippingBillingBindingAcceptanceTests.RunActualForm(form, (window, _) =>
        {
            UiInstance root = window.Content.Root.Children.OfType<UiInstance>().Single();
            Label count = root.Find<Label>("count")!;
            Label message = root.Find<Label>("message")!;
            Button increment = root.Find<Button>("increment")!;
            increment.DispatchClick();
            Assert.That(count.Text, Is.EqualTo("Count: 1"));

            Button independent = root.Find<Button>("open-independent")!;
            independent.DispatchClick();
            UiWindow independentWindow = ContextWindows(window).Single(candidate => !ReferenceEquals(candidate, window));
            Assert.That(GetOwnedWindows(window), Is.Empty);
            Assert.That(StatusContent(independentWindow).Find<Label>("status")!.Text,
                Is.EqualTo("OnLoad ran before the first frame."));
            independentWindow.RequestClose();
            Assert.That(independentWindow.State, Is.EqualTo(UiWindowState.Closed));

            int windowsBeforeFailure = ContextWindows(window).Count;
            root.Find<Button>("open-failing")!.DispatchClick();
            Assert.That(message.Text, Is.EqualTo("Caught deliberate OnLoad failure. Other actions remain available."));
            Assert.That(ContextWindows(window), Has.Count.EqualTo(windowsBeforeFailure));

            root.Find<Button>("open-owned")!.DispatchClick();
            UiWindow ownedWindow = GetOwnedWindows(window).Single();
            UiInstance statusRoot = StatusContent(ownedWindow);
            Label status = statusRoot.Find<Label>("status")!;
            Assert.That(status.Text, Is.EqualTo("OnLoad ran before the first frame."));
            statusRoot.Find<Button>("action")!.DispatchClick();
            Assert.That(status.Text, Is.EqualTo("Status action ran."));

            window.RequestClose();
            Assert.That(window.State, Is.EqualTo(UiWindowState.Open), "The first owner close is vetoed by its owned Status form.");
            Assert.That(message.Text, Is.EqualTo("Status vetoed the first close. Close Counter again to retry."));
            Assert.That(status.Text, Is.EqualTo("First owner-close was vetoed. Close the owner again to retry."));

            window.RequestClose();
            Assert.That(window.State, Is.EqualTo(UiWindowState.Closed));
            Assert.That(ownedWindow.State, Is.EqualTo(UiWindowState.Closed));
        });
    }

    [Test]
    public void Background_work_sample_posts_success_failure_and_cancelled_results_to_its_form()
    {
        Assembly assembly = CompileSample("GubbBackgroundWorkConsumerSample", "BackgroundWork.Consumer",
            ["BackgroundWorkForm.cs"], [("BackgroundWork.html", "Gubb.BackgroundWork.Consumer.BackgroundWork.gubb")]);
        UiForm form = CreateForm(assembly, "Gubb.BackgroundWork.Consumer.BackgroundWorkForm");

        ShippingBillingBindingAcceptanceTests.RunActualForm(form, (window, pumpPosted) =>
        {
            UiInstance root = window.Content.Root.Children.OfType<UiInstance>().Single();
            TextBox limit = root.Find<TextBox>("limit")!;
            CheckBox failNext = root.Find<CheckBox>("fail-next")!;
            Button start = root.Find<Button>("start")!;
            Button cancel = root.Find<Button>("cancel")!;
            Label status = root.Find<Label>("status")!;
            Label result = root.Find<Label>("result")!;
            UiPostHandle posts = window.Posts;

            Assert.That(status.Text, Is.EqualTo("Ready."));
            Assert.That(result.Text, Is.EqualTo("Last successful result: none"));

            cancel.DispatchClick();
            Assert.That(status.Text, Is.EqualTo("No work is running."));
            limit.Text = "0";
            start.DispatchClick();
            Assert.That(status.Text, Is.EqualTo("Enter a whole number from 1 to 500,000."));
            Assert.That(result.Text, Is.EqualTo("Last successful result: none"));

            limit.Text = "1";
            start.DispatchClick();
            Assert.That(status.Text, Is.EqualTo("Working on request 1…"));
            pumpPosted();
            Assert.That(status.Text, Is.EqualTo("Request 1 completed."));
            Assert.That(result.Text, Is.EqualTo("Last successful result: 1"));

            limit.Text = "bad";
            start.DispatchClick();
            Assert.That(status.Text, Is.EqualTo("Enter a whole number from 1 to 500,000."));
            Assert.That(result.Text, Is.EqualTo("Last successful result: 1"),
                "Invalid input must preserve the previous successful result.");

            limit.Text = "1";
            failNext.IsChecked = true;
            start.DispatchClick();
            pumpPosted();
            Assert.That(status.Text, Is.EqualTo("The deliberate failure was requested."));
            Assert.That(result.Text, Is.EqualTo("Last successful result: 1"));

            failNext.IsChecked = false;
            limit.Text = "20";
            start.DispatchClick();
            limit.Text = "2";
            start.DispatchClick();
            Assert.That(status.Text, Is.EqualTo("Working on request 4…"));
            int drained = 0;
            for (int attempt = 0; drained < 2 && attempt < 3; attempt++) drained += pumpPosted();
            Assert.That(drained, Is.EqualTo(2), "Both replaced and current work results must be posted and drained.");
            Assert.That(status.Text, Is.EqualTo("Request 4 completed."));
            Assert.That(result.Text, Is.EqualTo("Last successful result: 3"),
                "The replaced request must not overwrite the replacement result.");

            limit.Text = "20";
            start.DispatchClick();
            cancel.DispatchClick();
            Assert.That(status.Text, Is.EqualTo("Cancelled. The last successful result is unchanged."));
            pumpPosted();
            Assert.That(status.Text, Is.EqualTo("Cancelled. The last successful result is unchanged."),
                "A retired worker result must not overwrite the cancellation status.");
            Assert.That(result.Text, Is.EqualTo("Last successful result: 3"));

            limit.Text = "20";
            start.DispatchClick();
            window.RequestClose();
            Assert.That(ReadField(form, "_currentRequest"), Is.Null,
                "Closing the form must release its current request reference.");
            Assert.That(ReadField(form, "_closed"), Is.EqualTo(true));
            Assert.That(posts.TryPost(static () => { }), Is.False,
                "A closed window must reject later worker posts.");
        });
    }

    private static Assembly CompileSample(string assemblyName, string sampleFolder, string[] sources,
        (string Html, string Resource)[] forms)
    {
        string directory = Path.Combine(RepositoryRoot(), "samples", sampleFolder);
        const string globals = "global using System; global using System.Collections.Generic; global using System.Linq; global using System.Threading; global using System.Threading.Tasks;";
        var trees = new List<SyntaxTree> { CSharpSyntaxTree.ParseText(globals) };
        trees.AddRange(sources.Select(source => CSharpSyntaxTree.ParseText(File.ReadAllText(Path.Combine(directory, source)),
            path: Path.Combine(directory, source))));

        var resources = new List<ResourceDescription>();
        foreach ((string html, string resourceName) in forms)
        {
            string path = Path.Combine(directory, html);
            var (compiled, _, _, _) = HtmlUiCompiler.CompileWithRelativeCss(File.ReadAllText(path), path,
                includeSourceMap: true, projectRoot: directory);
            using var encoded = new MemoryStream();
            CompiledUiCodec.Write(encoded, compiled);
            byte[] bytes = encoded.ToArray();
            resources.Add(new ResourceDescription(resourceName, () => new MemoryStream(bytes, writable: false), isPublic: false));
        }

        string[] references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Concat([typeof(UiForm).Assembly.Location, typeof(UiInstance).Assembly.Location,
                typeof(HtmlUiCompiler).Assembly.Location, typeof(RgbColor).Assembly.Location])
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        MetadataReference[] metadata = references.Select(path => MetadataReference.CreateFromFile(path)).ToArray();
        CSharpCompilation compilation = CSharpCompilation.Create(assemblyName + "_" + Guid.NewGuid().ToString("N"),
            trees, metadata, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable));
        using var image = new MemoryStream();
        EmitResult emitted = compilation.Emit(image, manifestResources: resources);
        Assert.That(emitted.Success, Is.True, string.Join(Environment.NewLine,
            emitted.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)));
        return Assembly.Load(image.ToArray());
    }

    private static string RepositoryRoot() => Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory,
        "..", "..", "..", "..", ".."));

    private static UiForm CreateForm(Assembly assembly, string typeName) =>
        (UiForm)Activator.CreateInstance(assembly.GetType(typeName, throwOnError: true)!,
            InstanceMembers, binder: null, args: [], culture: null)!;

    private static object? ReadField(object instance, string name) =>
        instance.GetType().GetField(name, InstanceMembers)!.GetValue(instance);

    private static UiInstance StatusContent(UiWindow window) =>
        window.Content.Root.Children.OfType<UiInstance>().Single();

    private static IReadOnlyList<UiWindow> ContextWindows(UiWindow window)
    {
        FieldInfo field = typeof(UiContext).GetField("_windows", BindingFlags.Instance | BindingFlags.NonPublic)!;
        return (IReadOnlyList<UiWindow>)field.GetValue(window.Context)!;
    }

    private static IReadOnlyList<UiWindow> GetOwnedWindows(UiWindow window)
    {
        PropertyInfo property = typeof(UiWindow).GetProperty("OwnedWindows", BindingFlags.Instance | BindingFlags.NonPublic)!;
        return (IReadOnlyList<UiWindow>)property.GetValue(window)!;
    }
}
