using Gubb.Compilation;
using Gubb.Html;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Html.Conformance;

[TestFixture]
public sealed class CompiledTemplateConformanceTests
{
    private const string ContactCard = """
        <style>.contact-card { padding: 8px; }</style>
        <div class="contact-card" data-gubb-template="true">
          <label id="name-short" data-gubb-bind-text="Name"></label>
          <label id="name-heading" data-gubb-bind-text="Name"></label>
          <label id="email" data-gubb-bind-text="Email"></label>
        </div>
        """;

    [Test]
    public void Compiled_template_round_trips_and_creates_independent_instances()
    {
        CompiledUiDescription description = HtmlUiCompiler.Compile(ContactCard, "ContactCard.html", includeSourceMap: false);
        Assert.That(description.SourceMap, Is.Null);
        Assert.That(description.Nodes.Where(node => node.Properties.Any(property => property.Key == "text-field"))
            .Select(node => node.Properties.Single(property => property.Key == "text-field").Value.Value),
            Is.EqualTo(new object?[] { "Name", "Name", "Email" }));

        using var bytes = new MemoryStream();
        CompiledUiCodec.Write(bytes, description);
        CompiledUiDescription decoded = CompiledUiCodec.Read(new MemoryStream(bytes.ToArray()));
        Assert.That(decoded.SourceMap, Is.Null);

        CompiledUiTemplate template = CompiledUiLoader.LoadTemplate(decoded);
        Assert.That(template.StyleSheet.Rules, Has.Count.EqualTo(1));

        using UiInstance first = template.Create(new Dictionary<string, string>
        {
            ["Name"] = "Ada <Lovelace>",
            ["Email"] = "ada@example.test"
        });
        using UiInstance second = template.Create(new Dictionary<string, string>
        {
            ["Name"] = "Grace Hopper",
            ["Email"] = "grace@example.test"
        });

        Assert.That(first, Is.Not.SameAs(second));
        Assert.That(first.Find<Gubb.Controls.Label>("name-short")!.Text, Is.EqualTo("Ada <Lovelace>"));
        Assert.That(first.Find<Gubb.Controls.Label>("name-heading")!.Text, Is.EqualTo("Ada <Lovelace>"));
        Assert.That(second.Find<Gubb.Controls.Label>("name-short")!.Text, Is.EqualTo("Grace Hopper"));

        template.ApplyValues(first, new Dictionary<string, string>
        {
            ["Name"] = "Ada Byron",
            ["Email"] = "ada.byron@example.test"
        });
        Assert.That(first.Find<Gubb.Controls.Label>("name-heading")!.Text, Is.EqualTo("Ada Byron"));
        Assert.That(second.Find<Gubb.Controls.Label>("name-short")!.Text, Is.EqualTo("Grace Hopper"));
        Assert.That(template.StyleSheet.Rules, Has.Count.EqualTo(1));

        first.Dispose();
        Assert.That(second.Find<Gubb.Controls.Label>("email")!.Text, Is.EqualTo("grace@example.test"));
    }

    [Test]
    public void Template_validates_all_values_before_writing_and_preserves_static_content()
    {
        CompiledUiTemplate template = CompiledUiLoader.LoadTemplate(
            HtmlUiCompiler.Compile(ContactCard, includeSourceMap: false));
        using UiInstance instance = template.Create(new Dictionary<string, string>
        {
            ["Name"] = "Before",
            ["Email"] = "before@example.test"
        });

        Assert.Throws<ArgumentException>(() => template.ApplyValues(instance,
            new Dictionary<string, string> { ["Name"] = "Changed" }));
        Assert.That(instance.Find<Gubb.Controls.Label>("name-short")!.Text, Is.EqualTo("Before"));

        Assert.Throws<ArgumentException>(() => template.ApplyValues(instance,
            new Dictionary<string, string> { ["Name"] = "Changed", ["Email"] = null! }));
        Assert.That(instance.Find<Gubb.Controls.Label>("name-short")!.Text, Is.EqualTo("Before"));

        Assert.Throws<ArgumentException>(() => template.ApplyValues(instance,
            new Dictionary<string, string>
            {
                ["Name"] = "Changed",
                ["Email"] = "invalid\0text"
            }));
        Assert.That(instance.Find<Gubb.Controls.Label>("name-short")!.Text, Is.EqualTo("Before"));

        CompiledUiTemplate staticTemplate = CompiledUiLoader.LoadTemplate(
            HtmlUiCompiler.Compile("<div data-gubb-template=\"true\"><label id=\"static\">Static text</label></div>"));
        using UiInstance staticInstance = staticTemplate.Create(new Dictionary<string, string>());
        Assert.That(staticInstance.Find<Gubb.Controls.Label>("static")!.Text, Is.EqualTo("Static text"));
    }

    [Test]
    public void Template_compiler_rejects_unsupported_field_declarations_and_keeps_form_model_diagnostic()
    {
        string[] invalidTemplates =
        [
            "<div data-gubb-template=\"yes\"><label id=\"name\" data-gubb-bind-text=\"Name\"></label></div>",
            "<div data-gubb-template=\"true\"><label data-gubb-bind-text=\"Name\"></label></div>",
            "<div data-gubb-template=\"true\"><label id=\"name\" data-gubb-bind-text=\"Name\">literal</label></div>",
            "<div data-gubb-template=\"true\"><label id=\"name\" data-gubb-bind-text=\"Name\" data-gubb-bind-mode=\"two-way\"></label></div>",
            "<div data-gubb-template=\"true\"><input id=\"name\" data-gubb-bind-text=\"Name\"></div>",
            "<div data-gubb-template=\"true\"><div data-gubb-instance=\"true\"><label id=\"name\" data-gubb-bind-text=\"Name\"></label></div></div>"
        ];
        foreach (string source in invalidTemplates)
            Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(source));

        HtmlCompilationException missingModel = Assert.Throws<HtmlCompilationException>(() =>
            HtmlUiCompiler.Compile("<div><label id=\"name\" data-gubb-bind-text=\"Name\"></label></div>"))!;
        Assert.That(missingModel.Message, Does.Contain("require data-gubb-model"));
    }

    [Test]
    public void Ordinary_prepare_rejects_field_bearing_descriptions_without_values()
    {
        CompiledUiDescription description = HtmlUiCompiler.Compile(ContactCard, includeSourceMap: false);
        InvalidDataException error = Assert.Throws<InvalidDataException>(() => CompiledUiLoader.Prepare(description))!;
        Assert.That(error.Message, Does.Contain("must be loaded with LoadTemplate"));
    }

    [Test]
    public void Compiled_field_validation_rejects_literal_content_and_duplicate_targets()
    {
        CompiledUiDescription literalContent = new([
            new("element", content: [CompiledContent.Child(1)]),
            new("label", id: "name", tag: "label",
                properties: [new("text-field", CompiledValue.From("Name"))],
                content: [CompiledContent.TextRun("literal")])]);
        Assert.Throws<InvalidDataException>(() => CompiledUiLoader.LoadTemplate(literalContent));

        CompiledUiDescription duplicateTargetIds = new([
            new("element", content: [CompiledContent.Child(1), CompiledContent.Child(2)]),
            new("label", id: "name", tag: "label", properties: [new("text-field", CompiledValue.From("Name"))]),
            new("label", id: "name", tag: "label", properties: [new("text-field", CompiledValue.From("Email"))])]);
        Assert.Throws<InvalidDataException>(() => CompiledUiLoader.LoadTemplate(duplicateTargetIds));
    }
}
