using System.ComponentModel;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using Gubb.Assets;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Html;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.TextLayout;
using Gubb.Ui;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class ShippingBillingBindingAcceptanceTests
{
    private const string ResourceName = "ShippingBilling.Binding.Form.gubb";
    private const string SampleNamespace = "ShippingBilling.Binding";
    private static readonly Lazy<Assembly> SampleAssembly = new(CompileSample);
    private static readonly Lazy<Type> HostedFormFixture = new(CompileHostedFormFixture);

    [Test]
    public void Actual_form_snapshots_compiled_button_and_link_handlers_once_per_instance()
    {
        Type formType = HostedFormFixture.Value;
        foreach (int instanceIndex in new[] { 0, 1 })
        {
            object form = Activator.CreateInstance(formType, "valid", null, null, null, null)!;
            int buttonAction = 0;
            int linkAction = 0;
            SetFixtureAction(form, "ButtonAction", () => buttonAction++);
            SetFixtureAction(form, "LinkAction", () => linkAction++);

            RunActualForm((UiForm)form, window =>
            {
                UiInstance content = window.Content.Root.Children.OfType<UiInstance>().Single();
                Dispatch(content.Find<Button>("button")!);
                Dispatch(content.Find<LinkLabel>("link")!);
                Assert.That(buttonAction, Is.EqualTo(1));
                Assert.That(linkAction, Is.EqualTo(1));
                Assert.That(ReadFixtureInt(form, "DirectButtonCalls"), Is.EqualTo(1),
                    "Ordinary C# event subscriptions remain available beside compiled handler-map entries.");
            });

            Assert.That(ReadFixtureInt(form, "HandlerMapCalls"), Is.EqualTo(1));
            Assert.That(ReadFixtureInt(form, "LoadCalls"), Is.EqualTo(1));
            Assert.That(buttonAction, Is.EqualTo(1), $"Fresh form instance {instanceIndex} uses its own captured Button action.");
            Assert.That(linkAction, Is.EqualTo(1), $"Fresh form instance {instanceIndex} uses its own captured LinkLabel action.");
        }
    }

    [TestCase("invalid")]
    [TestCase("missing")]
    public void Invalid_or_missing_compiled_event_handler_fails_before_form_load(string mode)
    {
        Type formType = HostedFormFixture.Value;
        object form = Activator.CreateInstance(formType, mode, null, null, null, null)!;

        InvalidDataException error = Assert.Throws<InvalidDataException>(() =>
            RunActualForm((UiForm)form, _ => Assert.Fail("OnLoad must not run for an invalid handler map.")))!;

        Assert.That(error.Message, Is.Not.Empty);
        Assert.That(ReadFixtureInt(form, "HandlerMapCalls"), Is.EqualTo(1));
        Assert.That(ReadFixtureInt(form, "LoadCalls"), Is.Zero);
    }

    [Test]
    public void Partial_on_load_failure_keeps_original_errors_and_retires_owned_resources_once()
    {
        Type formType = HostedFormFixture.Value;
        var log = new List<string>();
        var borrowed = new BorrowedProbe();
        var loadFailure = new InvalidOperationException("OnLoad sentinel E");
        var cleanupFailure = new InvalidOperationException("Owned cleanup sentinel C");
        object form = Activator.CreateInstance(formType, "cleanup", log, loadFailure, cleanupFailure, borrowed)!;
        Assert.That(ReadFixtureProperty(form, "Borrowed"), Is.SameAs(borrowed));

        Exception failure = Assert.Catch<Exception>(() => RunActualForm((UiForm)form, _ => { }))!;

        Assert.That(ContainsExceptionIdentity(failure, loadFailure), Is.True);
        Assert.That(ContainsExceptionIdentity(failure, cleanupFailure), Is.True);
        Assert.That(CountExceptionIdentity(failure, loadFailure), Is.EqualTo(1));
        Assert.That(CountExceptionIdentity(failure, cleanupFailure), Is.EqualTo(1));
        Assert.That(log, Is.EqualTo(new[] { "C", "action", "A" }),
            "Owned resources retire in reverse order; re-entering the action token does not retire it twice.");
        Assert.That(ReadFixtureProperty(form, "Borrowed"), Is.SameAs(borrowed),
            "The borrowed object remains the same instance after form retirement.");
        Assert.That(borrowed.DisposeCount, Is.Zero, "A borrowed object remains outside form ownership.");
    }

    [Test]
    public void Instance_and_ownership_are_available_only_during_the_owner_run()
    {
        Type formType = HostedFormFixture.Value;
        var borrowed = new BorrowedProbe();
        var beforeRun = new BorrowedProbe();
        var wrongThread = new BorrowedProbe();
        var afterClose = new BorrowedProbe();
        object form = Activator.CreateInstance(formType, "valid", null, null, null, borrowed)!;

        Assert.Throws<InvalidOperationException>(() => InvokeFixtureMethod(form, "ReadCurrentInstance"));
        Assert.Throws<InvalidOperationException>(() => InvokeFixtureMethod(form, "OwnResource", beforeRun));
        Assert.That(beforeRun.DisposeCount, Is.Zero);

        UiInstance? visibleInstance = null;
        RunActualForm((UiForm)form, window =>
        {
            visibleInstance = window.Content.Root.Children.OfType<UiInstance>().Single();
            Assert.That(InvokeFixtureMethod(form, "ReadCurrentInstance"), Is.SameAs(visibleInstance));
            Assert.That(ReadFixtureProperty(form, "InstanceDuringLoad"), Is.SameAs(visibleInstance));

            int ownerThread = Environment.CurrentManagedThreadId;
            var wrongThreadResults = Task.Run(() =>
            {
                Assert.That(Environment.CurrentManagedThreadId, Is.Not.EqualTo(ownerThread));
                Exception? instanceFailure = CaptureFailure(() => InvokeFixtureMethod(form, "ReadCurrentInstance"));
                Exception? ownFailure = CaptureFailure(() => InvokeFixtureMethod(form, "OwnResource", wrongThread));
                return (instanceFailure, ownFailure);
            }).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            Assert.That(wrongThreadResults.instanceFailure, Is.TypeOf<InvalidOperationException>());
            Assert.That(wrongThreadResults.ownFailure, Is.TypeOf<InvalidOperationException>());
            Assert.That(InvokeFixtureMethod(form, "ReadCurrentInstance"), Is.SameAs(visibleInstance),
                "A rejected background access leaves the owner-thread instance available.");
        });

        Assert.That(wrongThread.DisposeCount, Is.Zero, "A rejected cross-thread Own does not adopt the resource.");
        Assert.That(ReadFixtureProperty(form, "Borrowed"), Is.SameAs(borrowed));
        Assert.That(borrowed.DisposeCount, Is.Zero);
        Assert.Throws<InvalidOperationException>(() => InvokeFixtureMethod(form, "ReadCurrentInstance"));
        Assert.Throws<InvalidOperationException>(() => InvokeFixtureMethod(form, "OwnResource", afterClose));
        Assert.That(afterClose.DisposeCount, Is.Zero, "A rejected post-close Own does not adopt the resource.");
        Assert.That(beforeRun.DisposeCount, Is.Zero, "A rejected pre-run Own remains caller-owned after the form closes.");
    }

    [Test]
    public void Closing_one_form_keeps_shared_borrowed_model_bindings_in_the_other_form()
    {
        Type formType = HostedFormFixture.Value;
        var model = new BorrowedProbe();
        object firstForm = Activator.CreateInstance(formType, "borrowed", null, null, null, model)!;

        RunActualForm((UiForm)firstForm, firstWindow =>
        {
            Label firstValue = FormInstance(firstWindow).Find<Label>("model-value")!;
            object secondForm = Activator.CreateInstance(formType, "borrowed", null, null, null, model)!;
            UiWindow secondWindow = OpenSecondary((UiForm)secondForm, firstWindow);
            Label secondValue = FormInstance(secondWindow).Find<Label>("model-value")!;

            Assert.That(ReadFixtureProperty(firstForm, "Borrowed"), Is.SameAs(model));
            Assert.That(ReadFixtureProperty(secondForm, "Borrowed"), Is.SameAs(model));
            Assert.That(EventHandlerCount(model), Is.EqualTo(2), "Each open form owns one subscription to the same borrowed model.");

            model.RaiseChanged();
            Assert.That(ReadFixtureInt(firstForm, "ModelUpdateCount"), Is.EqualTo(1));
            Assert.That(ReadFixtureInt(secondForm, "ModelUpdateCount"), Is.EqualTo(1));
            Assert.That(firstValue.Text, Is.EqualTo("1"));
            Assert.That(secondValue.Text, Is.EqualTo("1"));

            Close(firstWindow);
            Assert.That(EventHandlerCount(model), Is.EqualTo(1), "Closing the first form retires only its own subscription.");
            Assert.That(ReadFixtureInt(firstForm, "ModelUpdateCount"), Is.EqualTo(1));

            model.RaiseChanged();
            Assert.That(ReadFixtureInt(firstForm, "ModelUpdateCount"), Is.EqualTo(1));
            Assert.That(ReadFixtureInt(secondForm, "ModelUpdateCount"), Is.EqualTo(2));
            Assert.That(secondValue.Text, Is.EqualTo("2"));

            var failedOpen = new InvalidOperationException("Secondary borrowed subscription sentinel");
            object failedForm = Activator.CreateInstance(formType, "borrowed-fail", null, failedOpen, null, model)!;
            TargetInvocationException openFailure = Assert.Throws<TargetInvocationException>(() =>
                OpenSecondary((UiForm)failedForm, secondWindow))!;
            Assert.That(openFailure.InnerException, Is.SameAs(failedOpen));
            Assert.That(EventHandlerCount(model), Is.EqualTo(1), "A failed secondary open retires only its attempted subscription.");
            Assert.That(secondWindow.State, Is.EqualTo(UiWindowState.Open));

            model.RaiseChanged();
            Assert.That(ReadFixtureInt(secondForm, "ModelUpdateCount"), Is.EqualTo(3));
            Assert.That(secondValue.Text, Is.EqualTo("3"));

            Close(secondWindow);
            Assert.That(EventHandlerCount(model), Is.Zero);
            Assert.That(model.DisposeCount, Is.Zero, "Form-owned subscriptions do not transfer ownership of the shared model.");
        });

        Assert.That(model.DisposeCount, Is.Zero);
    }

    [Test]
    public void Run_reports_callback_cleanup_and_independent_native_loop_errors_once()
    {
        Type formType = HostedFormFixture.Value;
        var log = new List<string>();
        var borrowed = new BorrowedProbe();
        var callbackFailure = new InvalidOperationException("Posted callback sentinel E");
        var cleanupFailure = new InvalidOperationException("Owned cleanup sentinel C");
        var loopFailure = new InvalidOperationException("Native loop sentinel P");
        object form = Activator.CreateInstance(formType, "error-handover", log, null, cleanupFailure, borrowed)!;
        Label? value = null;

        Exception failure = Assert.Catch<Exception>(() => RunActualForm((UiForm)form, (window, pumpPosted) =>
        {
            value = FormInstance(window).Find<Label>("model-value")!;
            Assert.That(window.Posts.TryPost(() => throw callbackFailure), Is.True);
            pumpPosted();
        }, loopFailure, captureNativeFailures: true))!;

        Assert.That(CountExceptionIdentity(failure, callbackFailure), Is.EqualTo(1));
        Assert.That(CountExceptionIdentity(failure, cleanupFailure), Is.EqualTo(1));
        Assert.That(CountExceptionIdentity(failure, loopFailure), Is.EqualTo(1));
        Assert.That(log, Is.EqualTo(new[] { "C", "A" }), "The throwing token retires first; independent cleanup still completes once.");
        Assert.That(value!.IsDisposed, Is.True);
        Assert.That(ReadFixtureProperty(form, "Borrowed"), Is.SameAs(borrowed));
        Assert.That(borrowed.DisposeCount, Is.Zero);
    }

    [Test]
    public void Actual_form_loads_distinct_initial_addresses_and_one_way_summary()
    {
        RunForm((form, window) =>
        {
            TextBox shipping = Partial(window, "shipping").Find<TextBox>("postcode")!;
            TextBox billing = Partial(window, "billing").Find<TextBox>("postcode")!;
            UiInstance formInstance = FormInstance(window);
            TextBox manual = formInstance.Find<TextBox>("manual-postcode")!;
            Label summary = formInstance.Find<Label>("summary")!;

            Assert.That(shipping.Text, Is.EqualTo("SW1A 2AA"));
            Assert.That(billing.Text, Is.EqualTo("EH1 1YZ"));
            Assert.That(manual.Text, Is.EqualTo("AB1 2CD"));
            AssertSummary(summary, "SW1A 2AA", "EH1 1YZ");
            Assert.That(summary.Text, Does.Not.Contain("AB1 2CD"));
        });
    }

    [Test]
    public void Editing_either_compiled_partial_updates_only_its_own_model_and_summary()
    {
        RunForm((form, window) =>
        {
            TextBox shipping = Partial(window, "shipping").Find<TextBox>("postcode")!;
            TextBox billing = Partial(window, "billing").Find<TextBox>("postcode")!;
            UiInstance formInstance = FormInstance(window);
            TextBox manual = formInstance.Find<TextBox>("manual-postcode")!;
            Label summary = formInstance.Find<Label>("summary")!;
            object order = Field(form, "_order");
            object shippingModel = Property(order, "ShippingAddress");
            object billingModel = Property(order, "BillingAddress");
            object manualModel = Field(form, "_manualAddress");

            shipping.Text = "SW2 1AA";
            Assert.That(Property(shippingModel, "Postcode"), Is.EqualTo("SW2 1AA"));
            Assert.That(Property(billingModel, "Postcode"), Is.EqualTo("EH1 1YZ"));
            Assert.That(Property(manualModel, "Postcode"), Is.EqualTo("AB1 2CD"));
            AssertSummary(summary, "SW2 1AA", "EH1 1YZ");

            billing.Text = "EH2 3YZ";
            Assert.That(Property(shippingModel, "Postcode"), Is.EqualTo("SW2 1AA"));
            Assert.That(Property(billingModel, "Postcode"), Is.EqualTo("EH2 3YZ"));
            Assert.That(Property(manualModel, "Postcode"), Is.EqualTo("AB1 2CD"));
            AssertSummary(summary, "SW2 1AA", "EH2 3YZ");

            manual.Text = "AB3 4CD";
            Assert.That(Property(manualModel, "Postcode"), Is.EqualTo("AB3 4CD"));
            Assert.That(Property(shippingModel, "Postcode"), Is.EqualTo("SW2 1AA"));
            Assert.That(Property(billingModel, "Postcode"), Is.EqualTo("EH2 3YZ"));
            AssertSummary(summary, "SW2 1AA", "EH2 3YZ");
        });
    }

    [Test]
    public void Update_billing_button_dispatch_updates_billing_control_and_summary()
    {
        RunForm((_, window) =>
        {
            Button update = FormInstance(window).Find<Button>("update-billing")!;
            TextBox billing = Partial(window, "billing").Find<TextBox>("postcode")!;
            Label summary = FormInstance(window).Find<Label>("summary")!;

            update.DispatchClick();

            Assert.That(billing.Text, Is.EqualTo("EH2 2YZ"));
            AssertSummary(summary, "SW1A 2AA", "EH2 2YZ");
        });
    }

    [Test]
    public void Programmatic_model_changes_flow_to_their_bound_controls()
    {
        RunForm((form, window) =>
        {
            object order = Field(form, "_order");
            object shippingModel = Property(order, "ShippingAddress");
            object billingModel = Property(order, "BillingAddress");
            object manualModel = Field(form, "_manualAddress");
            TextBox shipping = Partial(window, "shipping").Find<TextBox>("postcode")!;
            TextBox billing = Partial(window, "billing").Find<TextBox>("postcode")!;
            UiInstance formInstance = FormInstance(window);
            TextBox manual = formInstance.Find<TextBox>("manual-postcode")!;
            Label summary = formInstance.Find<Label>("summary")!;

            SetProperty(shippingModel, "Postcode", "SW3 5AA");
            Assert.That(shipping.Text, Is.EqualTo("SW3 5AA"));
            Assert.That(billing.Text, Is.EqualTo("EH1 1YZ"));
            Assert.That(manual.Text, Is.EqualTo("AB1 2CD"));
            AssertSummary(summary, "SW3 5AA", "EH1 1YZ");

            SetProperty(billingModel, "Postcode", "EH3 6YZ");
            SetProperty(manualModel, "Postcode", "AB5 6CD");
            Assert.That(shipping.Text, Is.EqualTo("SW3 5AA"));
            Assert.That(billing.Text, Is.EqualTo("EH3 6YZ"));
            Assert.That(manual.Text, Is.EqualTo("AB5 6CD"));
            AssertSummary(summary, "SW3 5AA", "EH3 6YZ");
        });
    }

    [Test]
    public void Repeated_partial_control_ids_resolve_inside_each_partial_scope()
    {
        RunForm((_, window) =>
        {
            UiInstance shippingScope = Partial(window, "shipping");
            UiInstance billingScope = Partial(window, "billing");
            TextBox shipping = shippingScope.Find<TextBox>("postcode")!;
            TextBox billing = billingScope.Find<TextBox>("postcode")!;

            Assert.That(shippingScope, Is.Not.SameAs(billingScope));
            Assert.That(shipping, Is.Not.SameAs(billing));
            Assert.That(shippingScope.Find<TextBox>("postcode"), Is.SameAs(shipping));
            Assert.That(billingScope.Find<TextBox>("postcode"), Is.SameAs(billing));
            Assert.That(shippingScope.Find<TextBox>("manual-postcode"), Is.Null);
            Assert.That(billingScope.Find<TextBox>("manual-postcode"), Is.Null);
        });
    }

    [Test]
    public void Closing_form_detaches_bindings_and_button_handler_before_retirement()
    {
        RunForm((form, window) =>
        {
            object order = Field(form, "_order");
            object shippingModel = Property(order, "ShippingAddress");
            object billingModel = Property(order, "BillingAddress");
            object manualModel = Field(form, "_manualAddress");
            TextBox shipping = Partial(window, "shipping").Find<TextBox>("postcode")!;
            TextBox billing = Partial(window, "billing").Find<TextBox>("postcode")!;
            UiInstance formInstance = FormInstance(window);
            TextBox manual = formInstance.Find<TextBox>("manual-postcode")!;
            Label summary = formInstance.Find<Label>("summary")!;
            Button update = formInstance.Find<Button>("update-billing")!;

            Assert.That(EventHandlerCount(shippingModel), Is.EqualTo(2), "Order summary and generated TextBox binding subscribe to shipping.");
            Assert.That(EventHandlerCount(billingModel), Is.EqualTo(2), "Order summary and generated TextBox binding subscribe to billing.");
            Assert.That(EventHandlerCount(manualModel), Is.EqualTo(1), "The manual TextBox has one manual binding.");
            Close(window);

            Assert.That(EventHandlerCount(shippingModel), Is.Zero);
            Assert.That(EventHandlerCount(billingModel), Is.Zero);
            Assert.That(EventHandlerCount(manualModel), Is.Zero);
            Assert.That(EventHandlerCount(order), Is.Zero);
            Assert.That(EventHandlerCount(update, "_click"), Is.Zero);

            SetProperty(shippingModel, "Postcode", "SW9 8AA");
            SetProperty(billingModel, "Postcode", "EH9 8YZ");
            SetProperty(manualModel, "Postcode", "AB9 8CD");
            Assert.That(shipping.IsDisposed, Is.True);
            Assert.That(billing.IsDisposed, Is.True);
            Assert.That(manual.IsDisposed, Is.True);
            Assert.That(summary.IsDisposed, Is.True);
            Assert.That(update.IsDisposed, Is.True);
        });
    }

    private static void RunForm(Action<object, UiWindow> exercise)
    {
        Assembly assembly = SampleAssembly.Value;
        Type formType = assembly.GetType(SampleNamespace + ".ShippingBillingForm", throwOnError: true)!;
        var form = (UiForm)Activator.CreateInstance(formType, nonPublic: true)!;
        RunActualForm(form, window => exercise(form, window));
    }

    internal static void RunActualForm(UiForm form, Action<UiWindow> exercise)
        => RunActualForm(form, (window, _) => exercise(window));

    internal static void RunActualForm(UiForm form, Action<UiWindow, Func<int>> exercise,
        Exception? independentLoopFailure = null, bool captureNativeFailures = false)
    {
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(exercise);
        var native = new TestNativeContext(exercise, independentLoopFailure, captureNativeFailures);
        var rendering = new UiRendering(new TestRenderFactory());
        MethodInfo run = typeof(UiForm).GetMethod("Run", BindingFlags.Instance | BindingFlags.NonPublic)!;
        try
        {
            run.Invoke(form, [new Func<UiContext>(() => new UiContext(native, rendering, new UiContextOptions(UiExitMode.Explicit)))]);
        }
        catch (TargetInvocationException error) when (error.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException).Throw();
            throw;
        }
    }

    private static Assembly CompileSample()
    {
        string sampleDirectory = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory,
            "..", "..", "..", "..", "..", "samples", "ShippingBilling.Binding"));
        string htmlPath = Path.Combine(sampleDirectory, "Form.html");
        string html = File.ReadAllText(htmlPath);
        HtmlBindingPlan? bindingPlan = null;
        var compiled = HtmlUiCompiler.CompileWithRelativeCss(html, htmlPath, includeSourceMap: true,
            projectRoot: sampleDirectory, bindings: plan => bindingPlan = plan);
        string generated = bindingPlan!.GenerateCSharp(SampleNamespace + ".FormBindings");
        string formSource = File.ReadAllText(Path.Combine(sampleDirectory, "ShippingBillingForm.cs"));
        const string globals = "global using System; global using System.Collections.Generic; global using System.Linq; global using System.Threading; global using System.Threading.Tasks;";
        string[] referencePaths = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Concat(new[] { typeof(UiForm).Assembly.Location, typeof(UiInstance).Assembly.Location,
                typeof(HtmlUiCompiler).Assembly.Location, typeof(RgbColor).Assembly.Location })
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        MetadataReference[] references = referencePaths.Select(path => MetadataReference.CreateFromFile(path)).ToArray();
        var trees = new[] { CSharpSyntaxTree.ParseText(globals), CSharpSyntaxTree.ParseText(generated), CSharpSyntaxTree.ParseText(formSource) };
        CSharpCompilation compilation = CSharpCompilation.Create("ShippingBillingSample_" + Guid.NewGuid().ToString("N"), trees,
            references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable));
        using var image = new MemoryStream();
        using var resource = new MemoryStream();
        CompiledUiCodec.Write(resource, compiled.Description);
        resource.Position = 0;
        EmitResult emitted = compilation.Emit(image, manifestResources:
            [new ResourceDescription(ResourceName, () => resource, isPublic: false)]);
        Assert.That(emitted.Success, Is.True, string.Join(Environment.NewLine,
            emitted.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)));
        image.Position = 0;
        return Assembly.Load(image.ToArray());
    }

    private static UiInstance FormInstance(UiWindow window) =>
        window.Content.Root.Children.OfType<UiInstance>().Single();

    private static UiInstance Partial(UiWindow window, string id) =>
        FormInstance(window).FindAll<UiInstance>(id).Single();

    private static void AssertSummary(Label summary, string shipping, string billing) =>
        Assert.That(summary.Text, Is.EqualTo($"Shipping: {shipping}    Billing: {billing}"));

    private static object Field(object instance, string name) =>
        instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance)!;

    private static object Property(object instance, string name) =>
        instance.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public)!.GetValue(instance)
            ?? throw new InvalidOperationException($"Required sample model property '{name}' returned null.");

    private static void SetProperty(object instance, string name, object value) =>
        instance.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public)!.SetValue(instance, value);

    private static int EventHandlerCount(object instance, string eventName = "PropertyChanged")
    {
        FieldInfo? backing = instance.GetType().GetField(eventName, BindingFlags.Instance | BindingFlags.NonPublic);
        return (backing?.GetValue(instance) as Delegate)?.GetInvocationList().Length ?? 0;
    }

    private static void Close(UiWindow window) => window.RequestClose();

    private static Type CompileHostedFormFixture()
    {
        const string html = "<div style=\"display: flex; flex-direction: column; width: 320px; height: 200px\"><button id=\"button\" onclick=\"button-action\">Button</button><span id=\"link\" data-gubb-linklabel=\"true\" onclick=\"link-action\">Link</span><label id=\"model-value\" style=\"display: block; height: 24px; min-height: 24px; flex-shrink: 0\">0</label></div>";
        const string source = """
            using System;
            using System.Collections.Generic;
            using System.ComponentModel;
            using Gubb.Controls;
            using Gubb.Hosting;
            using Gubb.Ui;
            namespace FormLifetimeFixture;
            public sealed class FixtureForm : UiForm
            {
                private readonly string _mode;
                private readonly List<string>? _log;
                private readonly Exception? _loadFailure;
                private readonly Exception? _cleanupFailure;
                private readonly object? _borrowed;
                public int HandlerMapCalls { get; private set; }
                public int LoadCalls { get; private set; }
                public int DirectButtonCalls { get; private set; }
                public int ModelUpdateCount { get; private set; }
                public Action ButtonAction { get; set; } = static () => { };
                public Action LinkAction { get; set; } = static () => { };
                public object? Borrowed => _borrowed;
                public UiInstance? InstanceDuringLoad { get; private set; }
                public UiInstance ReadCurrentInstance() => Instance;
                public IDisposable OwnResource(IDisposable resource) => Own(resource);
                public FixtureForm(string mode, List<string>? log, Exception? loadFailure, Exception? cleanupFailure, object? borrowed)
                    : base("FormLifetime.Form.gubb", new UiWindowOptions("Form lifetime", 320, 200))
                { _mode = mode; _log = log; _loadFailure = loadFailure; _cleanupFailure = cleanupFailure; _borrowed = borrowed; }
                protected override IReadOnlyDictionary<string, EventHandler> GetEventHandlers()
                {
                    HandlerMapCalls++;
                    if (_mode == "invalid") return new Dictionary<string, EventHandler> { ["bad\rkey"] = (_, _) => { } };
                    if (_mode == "missing") return new Dictionary<string, EventHandler> { ["button-action"] = (_, _) => ButtonAction() };
                    return new Dictionary<string, EventHandler>
                    {
                        ["button-action"] = (_, _) => ButtonAction(),
                        ["link-action"] = (_, _) => LinkAction()
                    };
                }
                protected override void OnLoad(UiWindow window)
                {
                    LoadCalls++;
                    InstanceDuringLoad = Instance;
                    if (_mode == "cleanup")
                    {
                        Probe first = Own(new Probe("A", _log!));
                        Own(first);
                        IDisposable? action = null;
                        action = Own(() => { _log!.Add("action"); action!.Dispose(); });
                        Own(new Probe("C", _log!, _cleanupFailure));
                        throw _loadFailure!;
                    }
                    if (_mode == "error-handover")
                    {
                        Own(new Probe("A", _log!));
                        Own(new Probe("C", _log!, _cleanupFailure));
                    }
                    if (_mode is "borrowed" or "borrowed-fail")
                    {
                        INotifyPropertyChanged model = (INotifyPropertyChanged)_borrowed!;
                        Label value = GetControl<Label>("model-value");
                        PropertyChangedEventHandler changed = (_, _) =>
                        {
                            ModelUpdateCount++;
                            value.Text = ModelUpdateCount.ToString();
                        };
                        model.PropertyChanged += changed;
                        Own((Action)(() => model.PropertyChanged -= changed));
                        if (_mode == "borrowed-fail") throw _loadFailure!;
                    }
                    GetControl<Button>("button").Click += (_, _) => DirectButtonCalls++;
                    _ = GetControl<LinkLabel>("link");
                }
                private sealed class Probe(string name, List<string> log, Exception? failure = null) : IDisposable
                {
                    public void Dispose() { log.Add(name); if (failure is not null) throw failure; }
                }
            }
            """;
        CompiledUiDescription compiled = HtmlUiCompiler.Compile(html, "FormLifetimeFixture.html");
        using var encoded = new MemoryStream();
        CompiledUiCodec.Write(encoded, compiled);
        byte[] resourceBytes = encoded.ToArray();
        string[] paths = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Concat([typeof(UiForm).Assembly.Location, typeof(UiInstance).Assembly.Location,
                typeof(HtmlUiCompiler).Assembly.Location, typeof(LinkLabel).Assembly.Location])
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        MetadataReference[] references = paths.Select(path => MetadataReference.CreateFromFile(path)).ToArray();
        CSharpCompilation compilation = CSharpCompilation.Create("FormLifetimeFixture_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(source)], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var image = new MemoryStream();
        EmitResult emitted = compilation.Emit(image, manifestResources: [new ResourceDescription(
            "FormLifetime.Form.gubb", () => new MemoryStream(resourceBytes, writable: false), isPublic: false)]);
        Assert.That(emitted.Success, Is.True, string.Join(Environment.NewLine,
            emitted.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)));
        image.Position = 0;
        return Assembly.Load(image.ToArray()).GetType("FormLifetimeFixture.FixtureForm", throwOnError: true)!;
    }

    private static void SetFixtureAction(object form, string name, Action action) =>
        form.GetType().GetProperty(name)!.SetValue(form, action);

    private static int ReadFixtureInt(object form, string name) =>
        (int)form.GetType().GetProperty(name)!.GetValue(form)!;

    private static object? ReadFixtureProperty(object form, string name) =>
        form.GetType().GetProperty(name)!.GetValue(form);

    private static UiWindow OpenSecondary(UiForm form, UiWindow initiator) =>
        (UiWindow)typeof(UiForm).GetMethod("OpenSecondary", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(form, [initiator])!;

    private static object? InvokeFixtureMethod(object form, string name, params object?[] arguments)
    {
        try { return form.GetType().GetMethod(name)!.Invoke(form, arguments); }
        catch (TargetInvocationException error) when (error.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException).Throw();
            throw;
        }
    }

    private static Exception? CaptureFailure(Action action)
    {
        try { action(); return null; }
        catch (Exception error) { return error; }
    }

    private static void Dispatch(Control control) => control.GetType().GetMethod("DispatchClick",
        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
        .Invoke(control, null);

    private static bool ContainsExceptionIdentity(Exception exception, Exception expected) =>
        EnumerateExceptions(exception).Any(error => ReferenceEquals(error, expected));

    private static int CountExceptionIdentity(Exception exception, Exception expected) =>
        EnumerateExceptions(exception).Count(error => ReferenceEquals(error, expected));

    private static IEnumerable<Exception> EnumerateExceptions(Exception exception)
    {
        yield return exception;
        if (exception is AggregateException aggregate)
        {
            foreach (Exception inner in aggregate.InnerExceptions)
                foreach (Exception nested in EnumerateExceptions(inner)) yield return nested;
        }
        else if (exception.InnerException is { } inner)
        {
            foreach (Exception nested in EnumerateExceptions(inner)) yield return nested;
        }
    }

    private sealed class BorrowedProbe : IDisposable, INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        public int DisposeCount { get; private set; }
        public int ChangeCount { get; private set; }
        public void RaiseChanged()
        {
            ChangeCount++;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ChangeCount)));
        }
        public void Dispose() => DisposeCount++;
    }

    private sealed class TestNativeContext(Action<UiWindow, Func<int>> exercise,
        Exception? independentLoopFailure, bool captureNativeFailures) : IUiNativeContext
    {
        private UiWindow? _window;
        private readonly List<UiWindow> _windows = [];
        private readonly Dictionary<UiWindow, TestNativeWindow> _nativeWindows = new(ReferenceEqualityComparer.Instance);
        public void Open(IUiNativeWindowClient client)
        {
            var nativeWindow = new TestNativeWindow(client.CreationOptions.Width, client.CreationOptions.Height,
                client.RunPosted, captureNativeFailures ? client.CaptureNativeFailure : null);
            client.Initialise(nativeWindow);
            UiWindow window = client.OrdinaryWindow ?? throw new InvalidOperationException("Form did not open an ordinary window.");
            _window ??= window;
            _windows.Add(window);
            _nativeWindows.Add(window, nativeWindow);
            client.Show();
        }
        public void Run(IUiNativeLoopClient context)
        {
            UiWindow window = _window ?? throw new InvalidOperationException("No form window was opened.");
            try
            {
                exercise(window, () => _nativeWindows[window].WaitAndDrainPosted());
                if (captureNativeFailures) _ = CaptureFailure(context.ThrowIfCallbackFailed);
            }
            finally
            {
                foreach (UiWindow open in _windows.AsEnumerable().Reverse())
                    if (open.State == UiWindowState.Open) open.RequestClose();
            }
            if (independentLoopFailure is not null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(independentLoopFailure).Throw();
        }
        public bool Wake() => true;
        public void RetainUntilProcessExit() => throw new NotSupportedException();
        public void Dispose() { }
    }

    private sealed class TestNativeWindow : IUiNativeWindow
    {
        private readonly ManualResetEventSlim _postReady;
        public WindowPostQueue Posts { get; }
        public UiNativeTarget Target { get; } = new(UiNativeTargetKind.Win32, 0, 1);

        private readonly Action<Exception>? _captureNativeFailure;
        public TestNativeWindow(double width, double height, Action<Action> runPosted,
            Action<Exception>? captureNativeFailure)
        {
            _postReady = new ManualResetEventSlim();
            Posts = new WindowPostQueue(() => { _postReady.Set(); return true; });
            _width = width;
            _height = height;
            _runPosted = runPosted;
            _captureNativeFailure = captureNativeFailure;
        }

        private readonly double _width;
        private readonly double _height;
        private readonly Action<Action> _runPosted;
        public UiGeometrySnapshot? ReadGeometry() => new(new WindowGeometry(new LogicalBounds(0, 0, _width, _height), 1),
            checked((uint)_width), checked((uint)_height), ContentPixelWidth: checked((uint)_width), ContentPixelHeight: checked((uint)_height));
        public void SetTitle(string title) { }
        public void Show() { }
        public void Invalidate() { }
        public void SetContinuousRendering(bool enabled) { }
        public void Destroy() => _postReady.Dispose();
        public void CaptureCallbackError(Exception error)
        {
            if (_captureNativeFailure is { } capture) capture(error);
            else throw error;
        }

        private int _postedCallbackCount;
        public int WaitAndDrainPosted()
        {
            if (!_postReady.Wait(TimeSpan.FromSeconds(5)))
                throw new TimeoutException("The sample did not post its asynchronous result within five seconds.");
            _postReady.Reset();
            try
            {
                Posts.AcknowledgeWake(() => Posts.RunBatch(action =>
                {
                    _runPosted(action);
                    Interlocked.Increment(ref _postedCallbackCount);
                }));
            }
            catch (Exception error) when (_captureNativeFailure is not null)
            {
                _captureNativeFailure(error);
            }
            return Interlocked.Exchange(ref _postedCallbackCount, 0);
        }
    }

    private sealed class TestRenderFactory : IUiRenderFactory
    {
        public void Validate(UiNativeTargetKind kind, UiFrameMode frame) { }
        public void ValidatePreview(UiNativeTargetKind kind) { }
        public void ValidatePreviewCompatible(IUiRenderFactory parentFactory, UiNativeTargetKind kind) { }
        public IUiContentBinding PrepareContent(UiRoot root) => new EmptyBinding();
        public IUiRenderSession Create(UiNativeTarget target, IUiContentBinding binding) => new TestRenderSession();
        public IUiDirectRenderSession CreateDirect(UiNativeTarget target) => throw new NotSupportedException();
        public IUiPreviewRenderSession CreatePreviewSession() => throw new NotSupportedException();
    }

    private sealed class EmptyBinding : IUiContentBinding
    {
        public void ValidateAttachment(Control control) { }
        public Control? ContinuousControl => null;
        public void ReleaseReservation() { }
    }

    private sealed class TestRenderSession : IUiRenderSession
    {
        private readonly TextPreparation _text = new(new DeterministicTextShaper());
        public PlainTextPreparer? PrepareText => _text.Prepare;
        public InlineTextPreparer? PrepareInline => _text.PrepareInline;
        public TextEditorGeometryPreparer? PrepareEditor => null;
        public TextBoxGeometryPreparer? PrepareTextBox => null;
        public TextContentMeasurer? MeasureText => (text, family, size, wrap, weight, _) => _text.MeasureText(text, family, size, wrap, weight);
        public InlineTextMaxContentMeasurer? MeasureInlineMaxContent => _text.MeasureInlineMaxContent;
        public InlineTextIntrinsicMeasurer? MeasureInlineIntrinsic => _text.MeasureInlineIntrinsic;
        public bool Draw(ICapturedDrawingFrame frame, ICapturedDrawingFrame? overlay, UiGeometrySnapshot geometry,
            UiNativePaintTarget? paintTarget) => true;
        public UiRetirementResult Retire() => new(UiRetirementState.Retired);
        public void Dispose() => _text.Dispose();
    }

    private sealed class DeterministicTextShaper : ITextShapingProvider
    {
        public ShapedText Shape(string text, int size26Dot6, string? fontFamily = null, FontWeight weight = FontWeight.Normal) => Make(text, size26Dot6, weight);
        public ShapedText ShapeResolved(string text, int size26Dot6, int faceId) => Make(text, size26Dot6, faceId == 2 ? FontWeight.Bold : FontWeight.Normal);
        public ShapedText ShapeLeftToRight(string text, int size26Dot6, string? fontFamily = "fixture", FontWeight weight = FontWeight.Normal) => Make(text, size26Dot6, weight);
        public int ResolveFaceId(string? fontFamily, FontWeight weight = FontWeight.Normal) => weight == FontWeight.Bold ? 2 : 1;
        public void Dispose() { }

        private static ShapedText Make(string text, int size26Dot6, FontWeight weight)
        {
            float size = size26Dot6 / 64f;
            float advance = size * (weight == FontWeight.Bold ? .3f : .2f);
            var glyphs = new ShapedGlyph[text.Length];
            for (int index = 0; index < text.Length; index++)
                glyphs[index] = new ShapedGlyph(text[index], text[index] == ' ' ? size * .1f : advance, 0, 0, 0, index,
                    weight == FontWeight.Bold ? 2 : 1);
            return new ShapedText(size * .4f, -size * .1f, size * .1f, glyphs);
        }
    }
}
