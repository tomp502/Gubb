using System.Reflection;
using System.Text;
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

    internal static void RunActualForm(UiForm form, Action<UiWindow, Func<int>> exercise)
    {
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(exercise);
        var native = new TestNativeContext(exercise);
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

    private sealed class TestNativeContext(Action<UiWindow, Func<int>> exercise) : IUiNativeContext
    {
        private UiWindow? _window;
        private readonly List<UiWindow> _windows = [];
        private readonly Dictionary<UiWindow, TestNativeWindow> _nativeWindows = new(ReferenceEqualityComparer.Instance);
        public void Open(IUiNativeWindowClient client)
        {
            var nativeWindow = new TestNativeWindow(client.CreationOptions.Width, client.CreationOptions.Height, client.RunPosted);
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
            try { exercise(window, () => _nativeWindows[window].WaitAndDrainPosted()); }
            finally
            {
                foreach (UiWindow open in _windows.AsEnumerable().Reverse())
                    if (open.State == UiWindowState.Open) open.RequestClose();
            }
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

        public TestNativeWindow(double width, double height, Action<Action> runPosted)
        {
            _postReady = new ManualResetEventSlim();
            Posts = new WindowPostQueue(() => { _postReady.Set(); return true; });
            _width = width;
            _height = height;
            _runPosted = runPosted;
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
        public void CaptureCallbackError(Exception error) => throw error;

        private int _postedCallbackCount;
        public int WaitAndDrainPosted()
        {
            if (!_postReady.Wait(TimeSpan.FromSeconds(5)))
                throw new TimeoutException("The sample did not post its asynchronous result within five seconds.");
            _postReady.Reset();
            Posts.AcknowledgeWake(() => Posts.RunBatch(action =>
            {
                _runPosted(action);
                Interlocked.Increment(ref _postedCallbackCount);
            }));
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
