using Gubb.Compilation;
using Gubb.Html;
using NUnit.Framework;

namespace Gubb.Html.Conformance;

[TestFixture]
public sealed class HtmlBindingPlanConformanceTests
{
    private const string Sample = """
        <div id="form" data-gubb-model="Samples.FormModel">
          <label id="caption" data-gubb-bind-text="Title">Title</label>
          <input id="name" type="text" data-gubb-bind-value="Name" data-gubb-bind-mode="two-way" />
          <input id="active" type="checkbox" data-gubb-bind-checked="Active" data-gubb-bind-mode="two-way" />
          <input id="amount" type="range" data-gubb-bind-value="Amount" data-gubb-bind-mode="two-way" />
        </div>
        """;

    [Test]
    public void Public_build_result_round_trips_and_uses_the_compiled_root_for_binding_validation()
    {
        CompiledUiDescription description = HtmlUiCompiler.Compile(Sample, "form.html", includeSourceMap: false);
        var bindings = new FormBindings("Samples.FormModel", new FormSourceLocation("form.html", 1, 1),
        [
            new FormBinding("caption", "text", "Title", "one-way", new FormSourceLocation("form.html", 2, 3)),
            new FormBinding("name", "value", "Name", "two-way", new FormSourceLocation("form.html", 3, 3)),
            new FormBinding("active", "checked", "Active", "two-way", new FormSourceLocation("form.html", 4, 3))
        ]);
        var result = new FormBuildResult(["parts/form-palette.json"], bindings);
        using var stream = new MemoryStream();
        result.Write(stream, description);
        stream.Position = 0;

        FormBuildResult read = FormBuildResult.Read(stream);
        Assert.That(read.Inputs, Is.EqualTo(new[] { "parts/form-palette.json" }));
        Assert.That(read.Bindings!.GenerateCSharp(description, "Example.FormBindings"), Does.Contain("UiBinding.BindText"));
        Assert.That(read.Bindings.GenerateCSharp(description, "Example.FormBindings", Path.Combine(Path.GetTempPath(), "forms")),
            Does.Contain(Path.Combine(Path.GetTempPath(), "forms", "form.html").Replace('\\', '/')));
        Assert.Throws<HtmlCompilationException>(() => new FormBindings("Samples.FormModel", bindings.Source,
            [new FormBinding("name", "checked", "Name", "two-way", bindings.Source)]).GenerateCSharp(description, "Example.FormBindings"));
    }

    [Test]
    public void Public_build_result_validation_rejects_cyclic_and_out_of_range_trees_and_blank_target_ids()
    {
        var cycle = new CompiledUiDescription(
            [new CompiledNodeDefinition("element", id: "form", content: [CompiledContent.Child(0)])]);
        Assert.Throws<InvalidDataException>(() => new FormBuildResult([]).Validate(cycle));

        var invalidChild = new CompiledUiDescription(
            [new CompiledNodeDefinition("element", id: "form", content: [CompiledContent.Child(1)])]);
        Assert.Throws<InvalidDataException>(() => new FormBuildResult([]).Validate(invalidChild));

        CompiledUiDescription textbox = HtmlUiCompiler.Compile(
            "<div id=\"form\"><input id=\"name\" type=\"text\" /></div>", "form.html", includeSourceMap: false);
        var blankTarget = new FormBuildResult([], new FormBindings("Samples.FormModel", new FormSourceLocation("form.html", 1, 1),
            [new FormBinding("", "value", "Name", "two-way", new FormSourceLocation("form.html", 1, 1))]));
        Assert.Throws<HtmlCompilationException>(() => blankTarget.Validate(textbox));
    }

    [Test]
    public void Public_build_result_lowers_placed_model_bindings_into_the_existing_partial_helper()
    {
        var description = new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", id: "form", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("element", id: "shipping", content: [CompiledContent.Child(2)], isInstanceBoundary: true),
            new CompiledNodeDefinition("textbox", id: "postcode")
        ]);
        var bindings = new FormBindings("Samples.FormModel", new FormSourceLocation("form.html", 1, 1), [])
        {
            Placements =
            [
                new FormBindingPlacement("shipping", "ShippingAddress", new FormSourceLocation("form.html", 2, 4),
                    "Samples.AddressModel", new FormSourceLocation("parts/address.html", 1, 20),
                    [new FormBinding("postcode", "value", "Postcode", "two-way", new FormSourceLocation("parts/address.html", 2, 5))])
            ]
        };
        var result = new FormBuildResult(["parts/address.html"], bindings);
        using var stream = new MemoryStream();
        result.Write(stream, description);
        stream.Position = 0;

        FormBuildResult read = FormBuildResult.Read(stream);
        string generated = read.Bindings!.GenerateCSharp(description, "Example.FormBindings");

        Assert.That(read.Bindings.Placements, Has.Count.EqualTo(1));
        Assert.That(generated, Does.Contain("AttachPartial_shipping"));
        Assert.That(generated, Does.Contain("ShippingAddress"));
        Assert.That(generated, Does.Contain("Postcode"));
        Assert.That(generated, Does.Contain("parts/address.html"));
    }

    [Test]
    public void Public_build_result_rejects_nested_or_ambiguous_instance_placements()
    {
        static FormBuildResult Placement(string instanceId) => new([], new FormBindings("Samples.FormModel",
            new FormSourceLocation("form.html", 1, 1), [])
        {
            Placements = [new FormBindingPlacement(instanceId, "Address", new FormSourceLocation("form.html", 2, 1),
                "Samples.AddressModel", new FormSourceLocation("parts/address.html", 1, 1), [])]
        });

        var nested = new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", id: "form", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("element", id: "outer", content: [CompiledContent.Child(2)], isInstanceBoundary: true),
            new CompiledNodeDefinition("element", id: "nested", isInstanceBoundary: true)
        ]);
        Assert.Throws<HtmlCompilationException>(() => Placement("nested").Validate(nested));

        var ambiguous = new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", id: "form", content: [CompiledContent.Child(1), CompiledContent.Child(2)]),
            new CompiledNodeDefinition("element", id: "shipping", isInstanceBoundary: true),
            new CompiledNodeDefinition("element", id: "shipping", isInstanceBoundary: true)
        ]);
        Assert.Throws<HtmlCompilationException>(() => Placement("shipping").Validate(ambiguous));

        var rootCollision = new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", id: "shipping", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("element", id: "shipping", isInstanceBoundary: true)
        ]);
        Assert.Throws<HtmlCompilationException>(() => Placement("shipping").Validate(rootCollision));

        var otherScopeFieldCollision = new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", id: "form", content: [CompiledContent.Child(1), CompiledContent.Child(3)]),
            new CompiledNodeDefinition("element", id: "shipping", content: [CompiledContent.Child(2)], isInstanceBoundary: true),
            new CompiledNodeDefinition("textbox", id: "postcode"),
            new CompiledNodeDefinition("element", id: "billing", content: [CompiledContent.Child(4)], isInstanceBoundary: true),
            new CompiledNodeDefinition("textbox", id: "shipping")
        ]);
        Assert.DoesNotThrow(() => Placement("shipping").Validate(otherScopeFieldCollision));
    }

    [Test]
    public void Public_compiler_input_path_resolves_from_the_containing_file_and_rejects_escaping_paths()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("gubb-form-input-");
        try
        {
            Directory.CreateDirectory(Path.Combine(directory.FullName, "parts"));
            string containing = Path.Combine(directory.FullName, "form.ui");
            string referenced = Path.Combine(directory.FullName, "parts", "address.html");
            File.WriteAllText(containing, "form");
            File.WriteAllText(referenced, "part");

            Assert.That(FormCompilerInputs.ResolveInputPath(directory.FullName, containing, "parts/address.html"), Is.EqualTo(referenced));
            Assert.Throws<InvalidDataException>(() => FormCompilerInputs.ResolveInputPath(directory.FullName, containing, "../outside.html"));
            Assert.Throws<InvalidDataException>(() => FormCompilerInputs.ResolveInputPath(directory.FullName, containing,
                Path.Combine(directory.FullName, "parts", "address.html")));
            Assert.Throws<InvalidDataException>(() => FormCompilerInputs.ResolveInputPath(directory.FullName, containing, "C:address.ui"));
            Assert.Throws<InvalidDataException>(() => FormCompilerInputs.ResolveInputPath(directory.FullName, containing, "C:\\parts\\address.ui"));
            Assert.Throws<InvalidDataException>(() => FormCompilerInputs.ResolveInputPath(directory.FullName, containing, "C:/parts/address.ui"));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Test]
    public void Build_result_json_accepts_omitted_placements_and_rejects_null_or_unknown_placement_fields()
    {
        const string root = "{\"inputs\":[],\"bindings\":{\"modelType\":\"Samples.FormModel\",\"source\":{\"file\":\"form.html\",\"line\":1,\"column\":1},\"declarations\":[]}}";
        using var omitted = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(root));
        Assert.That(FormBuildResult.Read(omitted).Bindings!.Placements, Is.Empty);

        string nullPlacements = root.Replace("\"declarations\":[]", "\"declarations\":[],\"placements\":null", StringComparison.Ordinal);
        using var nullStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(nullPlacements));
        Assert.Throws<InvalidDataException>(() => FormBuildResult.Read(nullStream));

        string unknownField = root.Replace("\"declarations\":[]", "\"declarations\":[],\"placements\":[],\"extra\":true", StringComparison.Ordinal);
        using var unknownStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(unknownField));
        Assert.Throws<InvalidDataException>(() => FormBuildResult.Read(unknownStream));
    }

    [Test]
    public void Binding_plan_is_lowered_after_valid_parse_without_a_source_map()
    {
        HtmlBindingPlan? captured = null;
        var description = HtmlUiCompiler.CompileWithBindings(Sample, "binding.html", includeSourceMap: false, plan => captured = plan);

        Assert.That(description.SourceMap, Is.Null);
        Assert.That(captured, Is.Not.Null);
        Assert.That(captured!.RootId, Is.EqualTo("form"));
        Assert.That(captured.ModelType, Is.EqualTo("Samples.FormModel"));
        Assert.That(captured.Declarations.Select(item => (item.TargetId, item.TargetKind, item.PropertyName, item.Mode)), Is.EqualTo(new[]
        {
            ("caption", "label", "Title", "one-way"), ("name", "textbox", "Name", "two-way"),
            ("active", "checkbox", "Active", "two-way"), ("amount", "slider", "Amount", "two-way")
        }));
        string generated = captured.GenerateCSharp("Example.Bindings");
        Assert.That(generated, Does.Contain("namespace Example;"));
        Assert.That(generated, Does.Contain("Attach(global::Gubb.Ui.UiInstance form, global::Samples.FormModel model)"));
        Assert.That(generated, Does.Contain("UiBinding.BindText"));
        Assert.That(generated, Does.Contain("UiBinding.BindChecked"));
        Assert.That(generated, Does.Contain("UiBindingProperties.SliderValue"));
        Assert.That(generated, Does.Contain("ConditionalWeakTable"));
        Assert.That(generated, Does.Contain("GeneratedBindingCapture.Capture(form, target_0, \"caption\")"));
        Assert.That(generated, Does.Contain("capture.IsCurrent(scope, target)"));
        string immediateAttach = ExtractMethod("internal static global::System.IDisposable Attach(");
        Assert.That(immediateAttach, Does.Contain("return __GubbAttachCore(form, model, null, 0);"));
        string immediateCore = ExtractMethod("private static global::System.IDisposable __GubbAttachCore(");
        AssertAttachOrdering(immediateCore, "return state;");
        string draftAttach = ExtractMethod("internal static DraftAttachment Attach(");
        Assert.That(draftAttach, Does.Contain("return __GubbAttachDraftCore(form, model, options, null, 0);"));
        string draftCore = ExtractMethod("private static DraftAttachment __GubbAttachDraftCore(");
        AssertAttachOrdering(draftCore, "return new DraftAttachment(state");
        Assert.That(generated, Does.Contain("#line (2,"));
        Assert.That(generated, Does.Contain("#line (1,"));
        Assert.That(generated, Does.Contain($"#line ({captured.ModelLine},{captured.ModelColumn})-({captured.ModelLine},"));
        Assert.That(generated, Does.Contain("\"binding.html\""));
        Assert.That(captured.GenerateCSharp("Example.State"), Does.Contain("internal sealed class __GubbBindingLifetime"));
        Assert.That(captured.GenerateCSharp("Example.States"), Does.Contain("__gubbBindingInstances"));
        Assert.Throws<ArgumentException>(() => captured.GenerateCSharp("Example.Attach"));

        HtmlBindingPlan safePath = new(captured.RootId, captured.ModelType, "C:\\forms\\client\"main.html", 1, 1,
            captured.Declarations.Select(item => item with { File = "C:\\forms\\client\"main.html" }).ToArray());
        string safePathCode = safePath.GenerateCSharp("Example.Bindings");
        Assert.That(safePathCode, Does.Contain("C:/forms/client%22main.html"));
        Assert.That(safePathCode, Does.Not.Contain("C:\\forms"));

        string ExtractMethod(string marker)
        {
            int start = generated.IndexOf(marker, StringComparison.Ordinal);
            Assert.That(start, Is.GreaterThanOrEqualTo(0), $"Missing generated method: {marker}");
            int end = generated.IndexOf("\n    internal static ", start + marker.Length, StringComparison.Ordinal);
            int privateMethod = generated.IndexOf("\n    private static ", start + marker.Length, StringComparison.Ordinal);
            if (end < 0 || privateMethod >= 0 && privateMethod < end) end = privateMethod;
            Assert.That(end, Is.GreaterThan(start), $"Could not bound generated method: {marker}");
            return generated[start..end];
        }

        static void AssertAttachOrdering(string method, string successReturn)
        {
            int firstValidation = method.IndexOf("__GubbEnsureBindingTarget(form, target_0", StringComparison.Ordinal);
            int firstInstall = method.IndexOf("state.Add(", StringComparison.Ordinal);
            int lastInstall = method.LastIndexOf("state.Add(", StringComparison.Ordinal);
            int finalValidation = method.LastIndexOf("__GubbEnsureBindingTarget(form, target_3", StringComparison.Ordinal);
            int success = method.IndexOf(successReturn, StringComparison.Ordinal);
            Assert.That(firstValidation, Is.GreaterThanOrEqualTo(0));
            Assert.That(firstInstall, Is.GreaterThan(firstValidation));
            Assert.That(lastInstall, Is.GreaterThanOrEqualTo(firstInstall));
            Assert.That(finalValidation, Is.GreaterThan(lastInstall));
            Assert.That(success, Is.GreaterThan(finalValidation));
        }
    }

    [Test]
    public void Model_callback_runs_for_zero_bindings_but_not_for_ordinary_forms()
    {
        int calls = 0;
        HtmlUiCompiler.CompileWithBindings("<div id=\"form\" data-gubb-model=\"Samples.FormModel\"></div>", "empty.html", false, _ => calls++);
        HtmlUiCompiler.CompileWithBindings("<div id=\"form\"></div>", "plain.html", false, _ => calls++);
        Assert.That(calls, Is.EqualTo(1));
    }

    [Test]
    public void One_way_checkbox_plan_skips_assignments_when_the_boolean_already_matches()
    {
        HtmlBindingPlan? plan = null;
        HtmlUiCompiler.CompileWithBindings(
            "<div id=\"form\" data-gubb-model=\"Samples.FormModel\"><input id=\"active\" type=\"checkbox\" data-gubb-bind-checked=\"Active\" /></div>",
            "one-way-checkbox.html", includeSourceMap: false, value => plan = value);

        string generated = plan!.GenerateCSharp("Example.CheckboxBindings");
        Assert.That(plan.Declarations.Single().Mode, Is.EqualTo("one-way"));
        Assert.That(generated, Does.Contain("(t, v) => { if (t.IsChecked != v) t.IsChecked = v; }"));
        Assert.That(generated, Does.Not.Contain("(t, v) => t.IsChecked = v"));
    }

    [TestCase("<div id=\"form\"><input id=\"name\" type=\"text\" data-gubb-bind-text=\"Name\"></div>", "require data-gubb-model")]
    [TestCase("<div id=\"form\" data-gubb-model=\"Bad.Type+\"></div>", "qualified C# model type")]
    [TestCase("<div id=\"form\" data-gubb-model=\"M\"><input id=\"name\" type=\"text\" data-gubb-bind-text=\"Name.Value\"></div>", "single C# property identifier")]
    [TestCase("<div id=\"form\" data-gubb-model=\"M\"><input id=\"name\" type=\"text\" data-gubb-bind-text=\"Name\"></div>", "unsupported")]
    [TestCase("<div id=\"form\" data-gubb-model=\"M\"><label id=\"name\" data-gubb-bind-text=\"Name\" data-gubb-bind-mode=\"two-way\">x</label></div>", "one-way")]
    [TestCase("<div id=\"form\" data-gubb-model=\"M\"><section data-gubb-instance=\"true\"><input id=\"name\" type=\"text\" data-gubb-bind-value=\"Name\"></section></div>", "UiInstance")]
    [TestCase("<div id=\"form\" data-gubb-model=\"M\"><input id=\"name\" type=\"text\" data-gubb-bind-mode=\"two-way\"></div>", "requires a binding")]
    [TestCase("<div id=\"form\"><section data-gubb-model=\"M\"></section></div>", "only valid on the named form root")]
    [TestCase("<div id=\"form\" data-gubb-model=\"M\" data-gubb-bind-mode=\"two-way\"></div>", "descendants of the named form root")]
    public void Invalid_binding_declarations_are_rejected(string source, string message)
    {
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.CompileWithBindings(source, "invalid.html", false, null))!;
        Assert.That(error.Message, Does.Contain(message));
    }

    [Test]
    public void A_legacy_form_without_binding_markers_still_compiles_without_a_plan_callback()
    {
        int calls = 0;
        CompiledUiDescription description = HtmlUiCompiler.CompileWithBindings("<div><label id=\"plain\">plain text</label></div>",
            "legacy.html", includeSourceMap: false, _ => calls++);
        Assert.That(calls, Is.Zero);
        Assert.That(description.Nodes.Single(node => node.Id == "plain").Kind, Is.EqualTo("label"));
    }

    [Test]
    public void Draft_options_are_emitted_only_for_eligible_two_way_textboxes_in_root_and_partial_scopes()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("gubb-draft-plan-");
        try
        {
            Directory.CreateDirectory(Path.Combine(directory.FullName, "parts"));
            string mainPath = Path.Combine(directory.FullName, "form.html");
            File.WriteAllText(Path.Combine(directory.FullName, "parts", "shipping.html"),
                "<div data-gubb-model=\"Samples.Address\"><input id=\"postcode\" type=\"text\" data-gubb-bind-value=\"Postcode\" data-gubb-bind-mode=\"two-way\" /></div>");
            const string source = "<div id=\"form\" data-gubb-model=\"Samples.FormModel\"><input id=\"user-name\" type=\"text\" data-gubb-bind-value=\"Name\" data-gubb-bind-mode=\"two-way\" /><input id=\"legacy\" type=\"text\" data-gubb-bind-value=\"Legacy\" /><input id=\"active\" type=\"checkbox\" data-gubb-bind-checked=\"Active\" data-gubb-bind-mode=\"two-way\" /><div id=\"shipping\" data-gubb-include=\"parts/shipping.html\" data-gubb-bind-model=\"ShippingAddress\"></div></div>";
            File.WriteAllText(mainPath, source);
            HtmlBindingPlan? plan = null;
            _ = HtmlUiCompiler.CompileWithRelativeCss(source, mainPath, includeSourceMap: false, projectRoot: directory.FullName,
                bindings: observed => plan = observed);

            string generated = plan!.GenerateCSharp("Example.FormBindings");
            Assert.That(generated, Does.Contain("DraftOptions"));
            Assert.That(generated, Does.Contain("Draft_user_name"));
            Assert.That(generated, Does.Contain("Draft_shipping_postcode"));
            Assert.That(generated, Does.Not.Contain("Draft_legacy"));
            Assert.That(generated, Does.Not.Contain("Draft_active"));
            Assert.That(generated, Does.Contain("UiTextDraftBinding? Draft_user_name"));
            Assert.That(generated, Does.Contain("UiTextDraftBinding? Draft_shipping_postcode"));

            const string noDraftSource = "<div id=\"form\" data-gubb-model=\"Samples.FormModel\"><input id=\"legacy\" type=\"text\" data-gubb-bind-value=\"Legacy\" /><input id=\"active\" type=\"checkbox\" data-gubb-bind-checked=\"Active\" data-gubb-bind-mode=\"two-way\" /></div>";
            HtmlBindingPlan? noDraftPlan = null;
            _ = HtmlUiCompiler.CompileWithBindings(noDraftSource, "immediate.html", includeSourceMap: false, plan => noDraftPlan = plan);
            string immediateOnly = noDraftPlan!.GenerateCSharp("Example.ImmediateBindings");
            Assert.That(immediateOnly, Does.Not.Contain("DraftOptions"));
            Assert.That(immediateOnly, Does.Not.Contain("Draft_"));
        }
        finally { directory.Delete(recursive: true); }
    }
}
