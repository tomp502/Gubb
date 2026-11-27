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
        Assert.That(generated.IndexOf("__GubbEnsureBindingTarget(form, target_0", StringComparison.Ordinal),
            Is.LessThan(generated.IndexOf("state.Add(global::Gubb.Controls.UiBinding.BindText", StringComparison.Ordinal)));
        Assert.That(generated.LastIndexOf("__GubbEnsureBindingTarget(form, target_3", StringComparison.Ordinal),
            Is.LessThan(generated.IndexOf("return state;", StringComparison.Ordinal)));
        Assert.That(generated, Does.Contain("#line (2,"));
        Assert.That(generated, Does.Contain("#line (1,"));
        Assert.That(generated, Does.Contain($"#line ({captured.ModelLine},{captured.ModelColumn})-({captured.ModelLine},"));
        Assert.That(generated, Does.Contain("\"binding.html\""));
        Assert.That(captured.GenerateCSharp("Example.State"), Does.Contain("private sealed class __GubbBindingLifetime"));
        Assert.That(captured.GenerateCSharp("Example.States"), Does.Contain("__gubbBindingInstances"));
        Assert.Throws<ArgumentException>(() => captured.GenerateCSharp("Example.Attach"));

        HtmlBindingPlan safePath = new(captured.RootId, captured.ModelType, "C:\\forms\\client\"main.html", 1, 1,
            captured.Declarations.Select(item => item with { File = "C:\\forms\\client\"main.html" }).ToArray());
        string safePathCode = safePath.GenerateCSharp("Example.Bindings");
        Assert.That(safePathCode, Does.Contain("C:/forms/client%22main.html"));
        Assert.That(safePathCode, Does.Not.Contain("C:\\forms"));
    }

    [Test]
    public void Model_callback_runs_for_zero_bindings_but_not_for_ordinary_forms()
    {
        int calls = 0;
        HtmlUiCompiler.CompileWithBindings("<div id=\"form\" data-gubb-model=\"Samples.FormModel\"></div>", "empty.html", false, _ => calls++);
        HtmlUiCompiler.CompileWithBindings("<div id=\"form\"></div>", "plain.html", false, _ => calls++);
        Assert.That(calls, Is.EqualTo(1));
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
}
