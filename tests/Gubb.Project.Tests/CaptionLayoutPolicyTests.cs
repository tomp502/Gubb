using Gubb.Compilation;
using Gubb.Hosting;
using Gubb.Html;
using Gubb.Styling;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class CaptionLayoutPolicyTests
{
    [Test]
    public void Compiled_grouped_policy_survives_copied_sheets_and_unrelated_frame_rules()
    {
        const string captionRule = ".gubb-frame { -gubb-caption-layout: grouped; } .gubb-frame:hover { -gubb-caption-layout: ordinary; }";
        StyleSheet first = CompileSheet(captionRule);
        StyleSheet copy = CompileSheet(captionRule);
        StyleSheet unrelated = CompileSheet(".gubb-frame-button { background-color: #ff0000; }");
        using var resolver = new FrameCaptionLayoutResolver();

        Assert.That(first, Is.Not.SameAs(copy));
        Assert.That(resolver.Resolve([first, unrelated]), Is.EqualTo(CaptionLayout.Grouped));
        Assert.That(resolver.Resolve([copy, unrelated]), Is.EqualTo(CaptionLayout.Grouped));
    }

    [Test]
    public void Replacing_compiled_policy_resets_to_ordinary_and_rejects_invalid_values()
    {
        StyleSheet grouped = CompileSheet(".gubb-frame { -gubb-caption-layout: grouped; }");
        StyleSheet ordinary = CompileSheet(".gubb-frame { -gubb-caption-layout: ordinary; }");
        using var resolver = new FrameCaptionLayoutResolver();

        Assert.That(resolver.Resolve([grouped]), Is.EqualTo(CaptionLayout.Grouped));
        Assert.That(resolver.Resolve([ordinary]), Is.EqualTo(CaptionLayout.Ordinary));
        Assert.Throws<HtmlCompilationException>(() => CompileSheet(".gubb-frame { -gubb-caption-layout: diagonal; }"));
    }

    [TestCase("initial")]
    [TestCase("inherit")]
    [TestCase("unset")]
    public void Css_wide_caption_policy_keywords_resolve_to_the_ordinary_initial_policy(string keyword)
    {
        StyleSheet grouped = CompileSheet(".gubb-frame { -gubb-caption-layout: grouped; }");
        StyleSheet reset = CompileSheet($".gubb-frame {{ -gubb-caption-layout: {keyword}; }}");
        using var resolver = new FrameCaptionLayoutResolver();

        Assert.That(resolver.Resolve([grouped, reset]), Is.EqualTo(CaptionLayout.Ordinary));
    }

    [Test]
    public void Default_policy_is_ordinary_without_a_viewport_or_interaction_state()
    {
        StyleSheet hoverOnly = CompileSheet(".gubb-frame:hover { -gubb-caption-layout: grouped; }");
        using var resolver = new FrameCaptionLayoutResolver();

        Assert.That(resolver.Resolve([hoverOnly]), Is.EqualTo(CaptionLayout.Ordinary));
    }

    [Test]
    public void Responsive_paint_rules_do_not_block_or_change_the_stable_layout_policy()
    {
        StyleSheet mixed = CompileSheet(".gubb-frame { -gubb-caption-layout: grouped; } @media (max-width: 600px) { .gubb-frame { background-color: #ffffff; } }");
        using var resolver = new FrameCaptionLayoutResolver();

        Assert.That(resolver.Resolve([mixed]), Is.EqualTo(CaptionLayout.Grouped));
    }

    private static StyleSheet CompileSheet(string rules)
    {
        CompiledUiDescription description = HtmlUiCompiler.Compile($"<style>{rules}</style><div></div>");
        using var stream = new MemoryStream();
        CompiledUiCodec.Write(stream, description);
        stream.Position = 0;
        CompiledUiDescription copy = CompiledUiCodec.Read(stream);
        return CompiledUiLoader.LoadStyleSheet(copy);
    }
}
