using System.ComponentModel;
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
        using System.Collections.Generic;
        using System.ComponentModel;
        namespace Samples
        {
        public sealed class Address : INotifyPropertyChanged
        {
            private PropertyChangedEventHandler? _changed;
            private string _postcode;
            public Address(string name, List<string> removalLog, string postcode) { Name = name; RemovalLog = removalLog; _postcode = postcode; }
            public string Name { get; }
            public List<string> RemovalLog { get; }
            public bool ThrowOnRemove;
            public Exception? RemoveError;
            public int Adds, Removes, PostcodeSets;
            public Action? OnPostcodeGet;
            public event PropertyChangedEventHandler? PropertyChanged
            {
                add { Adds++; _changed += value; }
                remove { Removes++; _changed -= value; RemovalLog.Add(Name); if (ThrowOnRemove) throw RemoveError!; }
            }
            public string Postcode { get { var action = OnPostcodeGet; OnPostcodeGet = null; action?.Invoke(); return _postcode; } set { PostcodeSets++; _postcode = value; _changed?.Invoke(this, new PropertyChangedEventArgs(nameof(Postcode))); } }
            public string City => "London";
        }
        public sealed class RootModel : INotifyPropertyChanged
        {
            private PropertyChangedEventHandler? _handlers;
            private string _first = "First", _second = "Second", _rootPostcode = "R0";
            public RootModel() { _shippingAddress = new Address("shipping", RemovalLog, "S0"); _billingAddress = new Address("billing", RemovalLog, "B0"); }
            private readonly Address _shippingAddress, _billingAddress;
            public List<string> RemovalLog { get; } = new();
            public Action? OnFirstGet;
            public Action? OnSecondGet;
            public Action? OnShippingGet;
            public Action? OnSubscribe;
            public int Adds, Removes, RootPostcodeSets;
            public bool ThrowOnRemove;
            public Exception? RemoveError;
            public Address ShippingAddress { get { var action = OnShippingGet; OnShippingGet = null; action?.Invoke(); return _shippingAddress; } }
            public Address BillingAddress => _billingAddress;
            public event PropertyChangedEventHandler? PropertyChanged
            {
                add { Adds++; _handlers += value; var action = OnSubscribe; OnSubscribe = null; action?.Invoke(); }
                remove { Removes++; _handlers -= value; RemovalLog.Add("root"); if (ThrowOnRemove) throw RemoveError!; }
            }
            public string First { get { var action = OnFirstGet; OnFirstGet = null; action?.Invoke(); return _first; } set { _first = value; } }
            public string Second { get { var action = OnSecondGet; OnSecondGet = null; action?.Invoke(); return _second; } set { _second = value; } }
            public string RootPostcode { get => _rootPostcode; set { RootPostcodeSets++; _rootPostcode = value; _handlers?.Invoke(this, new PropertyChangedEventArgs(nameof(RootPostcode))); } }
            public void Raise() => _handlers?.Invoke(this, new PropertyChangedEventArgs(nameof(First)));
        }
        }
        """;

    [Test]
    public void Generated_fault_callback_reports_partial_draft_failure_with_metadata()
    {
        using PreparedUi prepared = PrepareShippingBilling(out string generated);
        GeneratedWitness witness = CompileGenerated(generated);
        Type optionsType = witness.Bindings.GetNestedType("DraftOptions", BindingFlags.NonPublic)!;
        object options = Activator.CreateInstance(optionsType, nonPublic: true)!;
        optionsType.GetProperty("Draft_root_postcode", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
            .SetValue(options, new UiTextDraftPolicy());
        optionsType.GetProperty("Draft_shipping_postcode", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
            .SetValue(options, new UiTextDraftPolicy());
        var faults = new List<UiBindingFault>();
        MethodInfo attach = witness.Bindings.GetMethods(BindingFlags.Static | BindingFlags.NonPublic)
            .Single(method => method.Name == "AttachWithDiagnostics" && method.GetParameters().Length == 4);
        IDisposable lifetime = (IDisposable)Invoke(attach,
            [prepared.Instance, witness.Model, options, new Action<UiBindingFault>(faults.Add)])!;
        object shipping = GetPropertyObject(witness.Model, "ShippingAddress");
        var expected = new InvalidOperationException("partial model getter failed");
        SetCallback(shipping, "OnPostcodeGet", () => throw expected);

        TargetInvocationException thrown = Assert.Throws<TargetInvocationException>(() => SetProperty(shipping, "Postcode", "S1"))!;

        Assert.That(thrown.InnerException, Is.SameAs(expected));
        Assert.That(faults, Has.Count.EqualTo(1));
        Assert.That(faults[0].Error, Is.SameAs(expected));
        Assert.That(faults[0].TargetId, Is.EqualTo("postcode"));
        Assert.That(faults[0].TargetType, Is.EqualTo(typeof(TextBox)));
        Assert.That(faults[0].MemberName, Is.EqualTo("Postcode"));
        Assert.That(faults[0].Direction, Is.EqualTo(UiBindingFaultDirection.ModelToTarget));
        lifetime.Dispose();
    }

    [Test]
    public void Generated_replaceable_diagnostics_callback_survives_failed_and_successful_replacement()
    {
        using PreparedUi prepared = PrepareRoot(out string generated);
        GeneratedWitness witness = CompileGenerated(generated);
        var faults = new List<UiBindingFault>();
        MethodInfo attach = witness.Bindings.GetMethods(BindingFlags.Static | BindingFlags.NonPublic)
            .Single(method => method.Name == "AttachReplaceableWithDiagnostics" && method.GetParameters().Length == 3);
        object attachment = Invoke(attach,
            [prepared.Instance, witness.Model, new Action<UiBindingFault>(faults.Add)])!;
        object replacement = witness.Model.GetType().GetConstructor(Type.EmptyTypes)!.Invoke(null);
        var expected = new InvalidOperationException("replacement getter failed");
        SetCallback(replacement, "OnFirstGet", () => throw expected);
        MethodInfo replace = attachment.GetType().GetMethod("TryReplaceModel")!;

        Assert.Throws<InvalidOperationException>(() => Invoke(replace, attachment, replacement));
        Assert.That(faults, Has.Count.EqualTo(1));
        Assert.That(faults[0].Direction, Is.EqualTo(UiBindingFaultDirection.Setup));
        Assert.That(Invoke(replace, attachment, replacement), Is.EqualTo(true));
        SetCallback(replacement, "OnFirstGet", () => throw expected);
        MethodInfo raise = replacement.GetType().GetMethod("Raise")!;
        Assert.Throws<InvalidOperationException>(() => Invoke(raise, replacement));
        Assert.That(faults, Has.Count.EqualTo(2));
        Assert.That(faults[1].Direction, Is.EqualTo(UiBindingFaultDirection.ModelToTarget));
        ((IDisposable)attachment).Dispose();
    }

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
    public void Partial_model_getter_replacement_fails_then_restored_same_scope_binds()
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
        Label cityLabel = oldScope.Find<Label>("city")!;
        GeneratedWitness witness = CompileGenerated(generated);
        object shippingAddress = GetPropertyObject(witness.Model, "ShippingAddress");
        SetCallback(witness.Model, "OnShippingGet", () =>
        {
            form.RemoveChild(oldScope);
            form.AddChild(new UiInstance { Id = "shipping" });
        });

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => Attach(witness, form))!;
        Assert.That(error.Message, Does.Contain("shipping"));
        Assert.That(GetInt(witness.Model, "Adds"), Is.Zero);
        Assert.That(GetInt(shippingAddress, "Adds"), Is.Zero);

        UiInstance replacedScope = form.FindAll<UiInstance>("shipping").Single();
        Assert.That(form.RemoveChild(replacedScope), Is.True);
        form.AddChild(oldScope);
        SetCallback(witness.Model, "OnShippingGet", () => ReinsertSame(form, oldScope));

        IDisposable lifetime = Attach(witness, form);
        UiInstance shippingScope = form.FindAll<UiInstance>("shipping").Single();
        Assert.That(shippingScope, Is.SameAs(oldScope));
        Assert.That(shippingScope.Find<Label>("city"), Is.SameAs(cityLabel));
        Assert.That(cityLabel.Text, Is.EqualTo("London"));
        Assert.That(GetInt(shippingAddress, "Adds"), Is.EqualTo(1));
        Assert.That(GetInt(shippingAddress, "Removes"), Is.Zero);
        Assert.That(GetInt(witness.Model, "Adds"), Is.Zero);

        lifetime.Dispose();
        Assert.That(GetInt(shippingAddress, "Removes"), Is.EqualTo(1));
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

    [TestCase(false)]
    [TestCase(true)]
    public void Replaceable_generated_attachment_replaces_partial_and_root_models_independently(bool xaml)
    {
        using PreparedUi prepared = PrepareShippingBilling(out string generated, xaml);
        UiInstance form = prepared.Instance;
        GeneratedWitness witness = CompileGenerated(generated);
        using IDisposable attachment = AttachReplaceable(witness, form);
        UiInstance shippingScope = form.FindAll<UiInstance>("shipping").Single();
        UiInstance billingScope = form.FindAll<UiInstance>("billing").Single();
        TextBox rootBox = form.Find<TextBox>("root-postcode")!;
        TextBox shippingBox = shippingScope.Find<TextBox>("postcode")!;
        TextBox billingBox = billingScope.Find<TextBox>("postcode")!;
        object originalShipping = GetPropertyObject(witness.Model, "ShippingAddress");
        object billingModel = GetPropertyObject(witness.Model, "BillingAddress");
        Type addressType = originalShipping.GetType();
        object removalLog = GetPropertyObject(witness.Model, "RemovalLog");
        object replacementShipping = Activator.CreateInstance(addressType,
            ["replacement shipping", removalLog, "S1"])!;
        MethodInfo replaceShipping = attachment.GetType().GetMethod("TryReplacePartial_ShippingAddress",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;

        Assert.That(InvokeBool(replaceShipping, attachment, replacementShipping), Is.True);
        Assert.That(shippingBox.Text, Is.EqualTo("S1"));
        Assert.That(billingBox.Text, Is.EqualTo("B0"));
        Assert.That(rootBox.Text, Is.EqualTo("R0"));
        Assert.That(GetInt(originalShipping, "Adds"), Is.EqualTo(GetInt(originalShipping, "Removes")));
        Assert.That(GetInt(billingModel, "Removes"), Is.Zero);

        SetProperty(originalShipping, "Postcode", "retired shipping");
        Assert.That(shippingBox.Text, Is.EqualTo("S1"));
        SetProperty(replacementShipping, "Postcode", "S2");
        SetProperty(billingModel, "Postcode", "B1");
        Assert.That(shippingBox.Text, Is.EqualTo("S2"));
        Assert.That(billingBox.Text, Is.EqualTo("B1"));

        // The authored root ID matches the generated group key for the shipping placement.
        SetProperty(witness.Model, "RootPostcode", "after shipping changed");
        Assert.That(rootBox.Text, Is.EqualTo("after shipping changed"));

        object replacementRoot = Activator.CreateInstance(witness.Model.GetType())!;
        MethodInfo replaceModel = attachment.GetType().GetMethod("TryReplaceModel",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
        Assert.That(InvokeBool(replaceModel, attachment, replacementRoot), Is.True);
        Assert.That(rootBox.Text, Is.EqualTo("R0"));
        Assert.That(shippingBox.Text, Is.EqualTo("S0"));
        Assert.That(billingBox.Text, Is.EqualTo("B0"));
        Assert.That(GetInt(witness.Model, "Adds"), Is.EqualTo(GetInt(witness.Model, "Removes")));
        Assert.That(GetInt(replacementShipping, "Adds"), Is.EqualTo(GetInt(replacementShipping, "Removes")));
        Assert.That(GetInt(billingModel, "Adds"), Is.EqualTo(GetInt(billingModel, "Removes")));

        SetProperty(replacementRoot, "RootPostcode", "R1");
        object currentShipping = GetPropertyObject(replacementRoot, "ShippingAddress");
        object currentBilling = GetPropertyObject(replacementRoot, "BillingAddress");
        SetProperty(currentShipping, "Postcode", "S3");
        SetProperty(currentBilling, "Postcode", "B2");
        Assert.That(rootBox.Text, Is.EqualTo("R1"));
        Assert.That(shippingBox.Text, Is.EqualTo("S3"));
        Assert.That(billingBox.Text, Is.EqualTo("B2"));
        attachment.Dispose();
        Assert.That(GetInt(replacementRoot, "Adds"), Is.EqualTo(GetInt(replacementRoot, "Removes")));
        Assert.That(GetInt(currentShipping, "Adds"), Is.EqualTo(GetInt(currentShipping, "Removes")));
        Assert.That(GetInt(currentBilling, "Adds"), Is.EqualTo(GetInt(currentBilling, "Removes")));
    }

    [Test]
    public void Draft_attachment_stages_selected_root_and_partial_fields_while_unset_fields_remain_immediate()
    {
        using PreparedUi prepared = PrepareShippingBilling(out string generated);
        UiInstance form = prepared.Instance;
        GeneratedWitness witness = CompileGenerated(generated);
        UiTextDraftPolicy rejectBad = new(parseAndValidate: static value => value == "bad"
            ? UiTextDraftResult.Reject("Invalid postcode.") : UiTextDraftResult.Accept(value));
        using DraftWitness attached = AttachDraft(witness, form, ("Draft_root_postcode", rejectBad),
            ("Draft_shipping_postcode", UiTextDraftPolicy.Identity));
        UiTextDraftBinding rootDraft = GetDraft(attached.Attachment, "Draft_root_postcode")!;
        UiTextDraftBinding shippingDraft = GetDraft(attached.Attachment, "Draft_shipping_postcode")!;
        Assert.That(GetDraft(attached.Attachment, "Draft_billing_postcode"), Is.Null);

        TextBox root = form.Find<TextBox>("root-postcode")!;
        root.Text = "bad";
        Assert.That(rootDraft.Draft, Is.EqualTo("bad"));
        Assert.That(rootDraft.IsDirty, Is.True);
        Assert.That(rootDraft.Validate(), Is.False);
        Assert.That(rootDraft.ValidationError, Is.EqualTo("Invalid postcode."));
        Assert.That(GetProperty(witness.Model, "RootPostcode"), Is.EqualTo("R0"));

        TextBox shipping = form.FindAll<UiInstance>("shipping").Single().Find<TextBox>("postcode")!;
        shipping.Text = "S1";
        Assert.That(GetProperty(GetPropertyObject(witness.Model, "ShippingAddress"), "Postcode"), Is.EqualTo("S0"));
        Assert.That(shippingDraft.TryCommit(), Is.True);
        object shippingModel = GetPropertyObject(witness.Model, "ShippingAddress");
        Assert.That(GetProperty(shippingModel, "Postcode"), Is.EqualTo("S1"));
        Assert.That(GetInt(shippingModel, "PostcodeSets"), Is.EqualTo(1));

        TextBox billing = form.FindAll<UiInstance>("billing").Single().Find<TextBox>("postcode")!;
        billing.Text = "B1";
        Assert.That(GetProperty(GetPropertyObject(witness.Model, "BillingAddress"), "Postcode"), Is.EqualTo("B1"));
        Assert.That(rootDraft.TryCommit(), Is.False);

        attached.Dispose();
        Assert.That(GetProperty(witness.Model, "RootPostcode"), Is.EqualTo("R0"), "Retiring the attachment never commits drafts.");
        Assert.That(GetProperty(shippingModel, "Postcode"), Is.EqualTo("S1"));
        Assert.That((IEnumerable<string>)GetPropertyObject(witness.Model, "RemovalLog"), Is.EqualTo(new[] { "billing", "shipping", "root" }));
    }

    [Test]
    public void Legacy_two_argument_attach_keeps_eligible_textboxes_immediate()
    {
        const string html = "<div id=\"form\" data-gubb-model=\"Samples.RootModel\"><input id=\"first-field\" type=\"text\" data-gubb-bind-value=\"First\" data-gubb-bind-mode=\"two-way\" /><input id=\"first_field\" type=\"text\" data-gubb-bind-value=\"Second\" data-gubb-bind-mode=\"two-way\" /></div>";
        using PreparedUi prepared = Prepare(html, out string generated);
        GeneratedWitness witness = CompileGenerated(generated);
        Type optionsType = witness.Bindings.GetNestedType("DraftOptions", BindingFlags.NonPublic)!;
        Assert.That(optionsType.GetProperty("Draft_first_field", BindingFlags.Instance | BindingFlags.NonPublic), Is.Not.Null);
        Assert.That(optionsType.GetProperty("Draft_first_field2", BindingFlags.Instance | BindingFlags.NonPublic), Is.Not.Null);
        Assert.That(witness.Attach.ReturnType, Is.EqualTo(typeof(IDisposable)));
        using IDisposable lifetime = Attach(witness, prepared.Instance);
        prepared.Instance.Find<TextBox>("first-field")!.Text = "Changed first";
        prepared.Instance.Find<TextBox>("first_field")!.Text = "Changed second";
        Assert.That(GetProperty(witness.Model, "First"), Is.EqualTo("Changed first"));
        Assert.That(GetProperty(witness.Model, "Second"), Is.EqualTo("Changed second"));
    }

    [Test]
    public void Draft_attach_revalidates_captured_partial_target_and_rolls_back_before_retry()
    {
        using PreparedUi prepared = PrepareShippingBilling(out string generated);
        UiInstance form = prepared.Instance;
        UiInstance shippingScope = form.FindAll<UiInstance>("shipping").Single();
        TextBox captured = shippingScope.Find<TextBox>("postcode")!;
        GeneratedWitness witness = CompileGenerated(generated);
        SetCallback(witness.Model, "OnSubscribe", () => Replace(shippingScope, captured, new TextBox { Id = "postcode" }));

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => AttachDraft(witness, form,
            ("Draft_shipping_postcode", UiTextDraftPolicy.Identity)))!;
        Assert.That(error.Message, Does.Contain("postcode"));
        Assert.That(GetInt(witness.Model, "Adds"), Is.EqualTo(GetInt(witness.Model, "Removes")));
        Assert.That(GetInt(GetPropertyObject(witness.Model, "ShippingAddress"), "Adds"), Is.Zero);

        TextBox replacement = shippingScope.Find<TextBox>("postcode")!;
        Replace(shippingScope, replacement, captured);
        using DraftWitness attached = AttachDraft(witness, form, ("Draft_shipping_postcode", UiTextDraftPolicy.Identity));
        Assert.That(GetDraft(attached.Attachment, "Draft_shipping_postcode"), Is.Not.Null);
        captured.Text = "S2";
        Assert.That(GetProperty(GetPropertyObject(witness.Model, "ShippingAddress"), "Postcode"), Is.EqualTo("S0"));
        Assert.That(GetDraft(attached.Attachment, "Draft_shipping_postcode")!.TryCommit(), Is.True);
        Assert.That(GetProperty(GetPropertyObject(witness.Model, "ShippingAddress"), "Postcode"), Is.EqualTo("S2"));
    }

    [Test]
    public void Draft_attachment_preserves_independent_cleanup_errors_and_disposes_all_fields()
    {
        using PreparedUi prepared = PrepareShippingBilling(out string generated);
        GeneratedWitness witness = CompileGenerated(generated);
        using DraftWitness attached = AttachDraft(witness, prepared.Instance,
            ("Draft_root_postcode", UiTextDraftPolicy.Identity), ("Draft_shipping_postcode", UiTextDraftPolicy.Identity));
        prepared.Instance.Find<TextBox>("root-postcode")!.Text = "R1";
        prepared.Instance.FindAll<UiInstance>("shipping").Single().Find<TextBox>("postcode")!.Text = "S1";
        var rootError = new InvalidOperationException("root remove");
        var shippingError = new InvalidOperationException("shipping remove");
        SetField(witness.Model, "RemoveError", rootError);
        SetField(witness.Model, "ThrowOnRemove", true);
        object shippingModel = GetPropertyObject(witness.Model, "ShippingAddress");
        SetField(shippingModel, "RemoveError", shippingError);
        SetField(shippingModel, "ThrowOnRemove", true);

        AggregateException error = Assert.Throws<AggregateException>(() => attached.Dispose())!;
        Assert.That(error.InnerExceptions, Is.EqualTo(new Exception[] { shippingError, rootError }));
        Assert.That((IEnumerable<string>)GetPropertyObject(witness.Model, "RemovalLog"), Is.EqualTo(new[] { "billing", "shipping", "root" }));
        Assert.That(GetProperty(witness.Model, "RootPostcode"), Is.EqualTo("R0"));
        Assert.That(GetProperty(shippingModel, "Postcode"), Is.EqualTo("S0"));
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

    [TestCase(false)]
    [TestCase(true)]
    public void Missing_properties_report_the_authored_binding_line_for_every_generated_access(bool xaml)
    {
        using PreparedUi prepared = PrepareShippingBilling(out string generated, xaml);
        string model = ModelSource.Replace("Postcode", "Renamed", StringComparison.Ordinal);
        var compilation = CreateCompilation(generated, model);
        Diagnostic[] errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.That(errors, Is.Not.Empty);
        Assert.That(errors.Select(error => error.Id), Is.All.EqualTo("CS1061"));

        string root = xaml ? "order.xaml" : "order.html";
        string fragment = xaml ? "address.xaml" : "address.html";
        int expectedLine = xaml ? 2 : 1;
        var files = new HashSet<string>();
        foreach (Diagnostic error in errors)
        {
            FileLinePositionSpan location = error.Location.GetMappedLineSpan();
            string file = Path.GetFileName(location.Path);
            files.Add(file);
            string property = error.Location.SourceTree!.GetText().ToString(error.Location.SourceSpan);
            Assert.That(file, Is.EqualTo(property == "RootPostcode" ? root : fragment), error.ToString());
            Assert.That(location.StartLinePosition.Line + 1, Is.EqualTo(expectedLine), error.ToString());
        }
        Assert.That(files, Is.EquivalentTo(new[] { root, fragment }));
    }

    private static PreparedUi PrepareShippingBilling(out string generated, bool xaml = false)
    {
        using var directory = new TemporaryDirectory();
        string partialDir = Path.Combine(directory.Path, "parts");
        Directory.CreateDirectory(partialDir);
        HtmlBindingPlan? plan = null;
        CompiledUiDescription description;
        if (xaml)
        {
            string mainPath = Path.Combine(directory.Path, "order.xaml");
            File.WriteAllText(mainPath, """
                <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" x:Name="partial:shipping" Model="Samples.RootModel">
                  <TextBox x:Name="root-postcode" BindValue="RootPostcode" BindMode="two-way" />
                  <Include x:Name="shipping" Source="parts/address.xaml" BindModel="ShippingAddress" />
                  <Include x:Name="billing" Source="parts/address.xaml" BindModel="BillingAddress" />
                </View>
                """);
            File.WriteAllText(Path.Combine(partialDir, "address.xaml"), """
                <Panel xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Model="Samples.Address">
                  <TextBox x:Name="postcode" BindValue="Postcode" BindMode="two-way" />
                </Panel>
                """);
            description = Gubb.Xaml.XamlUiCompiler.CompileRelativeXamlFile(mainPath, "order.xaml", includeSourceMap: false,
                projectRoot: directory.Path, bindings: observed => plan = observed).Description;
            Assert.That(plan!.Partials[0].SelectorLine, Is.EqualTo(3));
            Assert.That(plan.Partials[0].Declarations.Single().File, Does.EndWith("address.xaml"));
            Assert.That(plan.Partials[0].Declarations.Single().Line, Is.EqualTo(2));
        }
        else
        {
            string mainPath = Path.Combine(directory.Path, "order.html");
            File.WriteAllText(Path.Combine(partialDir, "address.html"), "<div data-gubb-model=\"Samples.Address\"><input id=\"postcode\" type=\"text\" data-gubb-bind-value=\"Postcode\" data-gubb-bind-mode=\"two-way\" /></div>");
            const string html = "<div id=\"partial:shipping\" data-gubb-model=\"Samples.RootModel\"><input id=\"root-postcode\" type=\"text\" data-gubb-bind-value=\"RootPostcode\" data-gubb-bind-mode=\"two-way\" /><div id=\"shipping\" data-gubb-include=\"parts/address.html\" data-gubb-bind-model=\"ShippingAddress\"></div><div id=\"billing\" data-gubb-include=\"parts/address.html\" data-gubb-bind-model=\"BillingAddress\"></div></div>";
            File.WriteAllText(mainPath, html);
            description = HtmlUiCompiler.CompileWithRelativeCss(html, mainPath, includeSourceMap: true,
                projectRoot: directory.Path, bindings: observed => plan = observed).Description;
        }
        generated = plan!.GenerateCSharp("Samples.Bindings");
        return CompiledUiLoader.Prepare(description);
    }

    private static PreparedUi Prepare(string html, out string generated)
    {
        HtmlBindingPlan? plan = null;
        var description = HtmlUiCompiler.CompileWithBindings(html, "binding.html", includeSourceMap: true, bindings: observed => plan = observed);
        generated = plan!.GenerateCSharp("Samples.Bindings");
        return CompiledUiLoader.Prepare(description);
    }

    private static CSharpCompilation CreateCompilation(string generated, string modelSource)
    {
        string trusted = (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!;
        IEnumerable<MetadataReference> references = trusted.Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path))
            .Concat(new[] { typeof(UiInstance).Assembly.Location, typeof(HtmlUiCompiler).Assembly.Location }
                .Select(path => MetadataReference.CreateFromFile(path)));
        return CSharpCompilation.Create("GeneratedBindingWitness_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(modelSource), CSharpSyntaxTree.ParseText(generated)], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
    }

    private static GeneratedWitness CompileGenerated(string generated)
    {
        CSharpCompilation compilation = CreateCompilation(generated, ModelSource);
        using var image = new MemoryStream();
        Microsoft.CodeAnalysis.Emit.EmitResult result = compilation.Emit(image);
        Assert.That(result.Success, Is.True, string.Join(Environment.NewLine, result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        image.Position = 0;
        Assembly assembly = Assembly.Load(image.ToArray());
        Type modelType = assembly.GetType("Samples.RootModel", throwOnError: true)!;
        Type bindings = assembly.GetType("Samples.Bindings", throwOnError: true)!;
        MethodInfo attach = bindings.GetMethods(BindingFlags.Static | BindingFlags.NonPublic).Single(method => method.Name == "Attach" && method.GetParameters().Length == 2);
        return new GeneratedWitness(bindings, attach, modelType.GetConstructor(Type.EmptyTypes)!.Invoke(null)!);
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

    private static IDisposable AttachReplaceable(GeneratedWitness witness, UiInstance form)
    {
        MethodInfo attach = witness.Bindings.GetMethods(BindingFlags.Static | BindingFlags.NonPublic)
            .Single(method => method.Name == "AttachReplaceable" && method.GetParameters().Length == 2);
        try { return (IDisposable)attach.Invoke(null, [form, witness.Model])!; }
        catch (TargetInvocationException error) when (error.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(error.InnerException).Throw();
            throw;
        }
    }

    private static bool InvokeBool(MethodInfo method, object target, object argument)
    {
        try { return (bool)method.Invoke(target, [argument])!; }
        catch (TargetInvocationException error) when (error.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(error.InnerException).Throw();
            throw;
        }
    }

    private static object? Invoke(MethodInfo method, object?[] arguments)
        => Invoke(method, null, arguments);

    private static object? Invoke(MethodInfo method, object? target, params object?[] arguments)
    {
        try { return method.Invoke(target, arguments); }
        catch (TargetInvocationException error) when (error.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(error.InnerException).Throw();
            throw;
        }
    }

    private static DraftWitness AttachDraft(GeneratedWitness witness, UiInstance form, params (string Member, UiTextDraftPolicy Policy)[] policies)
    {
        Type optionsType = witness.Bindings.GetNestedType("DraftOptions", BindingFlags.NonPublic)!;
        object options = Activator.CreateInstance(optionsType, nonPublic: true)!;
        foreach ((string member, UiTextDraftPolicy policy) in policies)
            optionsType.GetProperty(member, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.SetValue(options, policy);
        MethodInfo attach = witness.Bindings.GetMethods(BindingFlags.Static | BindingFlags.NonPublic)
            .Single(method => method.Name == "Attach" && method.GetParameters().Length == 3);
        try
        {
            object attachment = attach.Invoke(null, [form, witness.Model, options])!;
            return new DraftWitness((IDisposable)attachment, attachment);
        }
        catch (TargetInvocationException error) when (error.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(error.InnerException).Throw();
            throw;
        }
    }

    private static void SetCallback(object model, string field, Action callback) => model.GetType().GetField(field)!.SetValue(model, callback);
    private static int GetInt(object model, string property) => (int)model.GetType().GetField(property)!.GetValue(model)!;
    private static void SetField(object model, string field, object value) => model.GetType().GetField(field)!.SetValue(model, value);
    private static object GetPropertyObject(object model, string property) => model.GetType().GetProperty(property)!.GetValue(model)!;
    private static string GetProperty(object model, string property) => (string)model.GetType().GetProperty(property)!.GetValue(model)!;
    private static void SetProperty(object model, string property, string value) => model.GetType().GetProperty(property)!.SetValue(model, value);
    private static UiTextDraftBinding? GetDraft(object attachment, string property) =>
        (UiTextDraftBinding?)attachment.GetType().GetProperty(property, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(attachment);
    private static void Replace(UiInstance form, UiElement oldTarget, UiElement replacement)
    {
        Assert.That(form.RemoveChild(oldTarget), Is.True);
        form.AddChild(replacement);
    }

    private static void ReinsertSame(UiInstance form, UiElement target)
    {
        Assert.That(form.RemoveChild(target), Is.True);
        form.AddChild(target);
    }

    private sealed record GeneratedWitness(Type Bindings, MethodInfo Attach, object Model);

    private sealed class DraftWitness(IDisposable lifetime, object attachment) : IDisposable
    {
        internal object Attachment { get; } = attachment;
        public void Dispose() => lifetime.Dispose();
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("gubb-bindings-");
        internal string Path => _directory.FullName;
        public void Dispose() => _directory.Delete(recursive: true);
    }
}
