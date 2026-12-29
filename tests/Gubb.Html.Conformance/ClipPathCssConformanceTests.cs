using Gubb.Compilation;
using Gubb.Html;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Html.Conformance;

[TestFixture]
public sealed class ClipPathCssConformanceTests
{
    private const string Shape = "shape(from 0% 0%, line to 100% 0%, curve to 100% 100% with 100% 50% / 50% 100%, line to 0% 100%, close)";

    [TestCase(Shape)]
    [TestCase("none")]
    public void Clip_path_compiles_round_trips_and_loads_on_the_target(string value)
    {
        CompiledUiDescription compiled = Compile($"clip-path: {value};");
        CompiledStyleValue declaration = compiled.Rules.Single().Declarations.Single();
        Assert.That(declaration.Key, Is.EqualTo("clip-path"));
        Assert.That(declaration.Value.Value, Is.EqualTo(value));

        using var encoded = new MemoryStream();
        CompiledUiCodec.Write(encoded, compiled);
        encoded.Position = 0;
        using PreparedUi prepared = CompiledUiLoader.Prepare(CompiledUiCodec.Read(encoded));
        using var root = new UiRoot();
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);
        new StyleResolver().Update(root);

        Assert.That(prepared.StyleSheet.Rules.Single().Declarations, Has.Count.EqualTo(1));
        Assert.That(root.StyleDiagnostics, Is.Empty);
    }

    [TestCase("shape(from 1 0, line to 100% 0%, line to 100% 100%, close)")]
    [TestCase("shape(from 0px 0px, line to 100% 0%, line to 100% 100%, close)")]
    [TestCase("shape(from 0% 0%, curve to 100% 100% with 20% 20%, close)")]
    [TestCase("shape(from 0% 0%, line to 100% 0%, line to 100% 100%)")]
    [TestCase("shape(from 0% 0%, line to 100% 0%, line to 100% 100%, close) trailing")]
    [TestCase("shape(from 1e999% 0%, line to 100% 0%, line to 100% 100%, close)")]
    [TestCase("shape(from 10001% 0%, line to 100% 0%, line to 100% 100%, close)")]
    public void Unsupported_or_malformed_clip_paths_are_rejected(string value)
    {
        Assert.That(() => Compile($"clip-path: {value};"), Throws.TypeOf<HtmlCompilationException>());
    }

    [Test]
    public void Compiled_clip_path_still_rejects_malformed_shape_syntax()
    {
        CompiledUiDescription valid = Compile($"clip-path: {Shape};");
        CompiledStyleRule rule = valid.Rules.Single();
        CompiledStyleValue declaration = rule.Declarations.Single() with
        {
            Value = CompiledValue.From("shape(from 0px 0px, line to 100% 0%, line to 100% 100%, close)")
        };
        var invalid = new CompiledUiDescription(valid.Nodes,
            [new CompiledStyleRule(rule.Selector, [declaration])], valid.RootNodeIndex);

        Assert.That(() => CompiledUiLoader.LoadStyleSheet(invalid), Throws.TypeOf<InvalidDataException>());
    }

    private static CompiledUiDescription Compile(string declaration) =>
        HtmlUiCompiler.Compile($"<style>#target {{ {declaration} }}</style><div id=\"target\"></div>", "clip-path.html");
}
