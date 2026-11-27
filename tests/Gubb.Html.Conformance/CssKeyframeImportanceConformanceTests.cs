using Gubb.Compilation;
using Gubb.Html;
using NUnit.Framework;

namespace Gubb.Html.Conformance;

[TestFixture]
public sealed class CssKeyframeImportanceConformanceTests
{
    [Test]
    public void Important_priority_remains_available_for_ordinary_rules()
    {
        const string source = "<style>#target { width: 10px !important; width: 20px; }</style><div id=\"target\"></div>";

        CompiledUiDescription compiled = HtmlUiCompiler.Compile(source, "important.css.html");

        CompiledStyleValue[] declarations = compiled.Rules.Single().Declarations.ToArray();
        Assert.That(declarations.Select(value => value.Important), Is.EqualTo(new[] { true, false }));
    }

    [TestCase("from", "#000000")]
    [TestCase("to", "#ffffff")]
    public void Important_priority_is_rejected_at_each_keyframe_stop(string stop, string colour)
    {
        string source = $"<style>@keyframes fade {{ from {{ background-color: #000000; }} to {{ background-color: #ffffff; }} }} @keyframes invalid {{ {stop} {{ background-color: {colour} !important; }} }}</style><div></div>";

        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            HtmlUiCompiler.Compile(source, "keyframe-important.css.html"))!;

        Assert.That(error.File, Is.EqualTo("keyframe-important.css.html"));
        Assert.That(error.Message, Is.EqualTo(
            $"keyframe-important.css.html(1,{source.IndexOf("background-color: " + colour + " !important", StringComparison.Ordinal) + 1}): The !important priority is unsupported in keyframes."));
    }
}
