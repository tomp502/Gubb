using Gubb.Compilation;
using Gubb.Html;
using NUnit.Framework;

namespace Gubb.Html.Conformance;

[TestFixture]
public sealed class CssKeyframeImportanceConformanceTests
{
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
