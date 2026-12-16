using Gubb.Compilation;
using Gubb.Contracts;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Hosting;
using Gubb.Html;
using Gubb.Styling;
using Gubb.Themes;
using Gubb.Ui;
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

    [Test]
    public void Compiled_theme_override_changes_only_the_text_editor_far_edge_capture()
    {
        CompiledUiDescription editorDescription = HtmlUiCompiler.Compile("""<div><textarea id="editor"></textarea></div>""");
        using (var stream = new MemoryStream())
        {
            CompiledUiCodec.Write(stream, editorDescription);
            stream.Position = 0;
            editorDescription = CompiledUiCodec.Read(stream);
        }

        using PreparedUi prepared = CompiledUiLoader.Prepare(editorDescription);
        using var root = new UiRoot();
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);

        using Stream xpResource = typeof(SuppliedThemes).Assembly.GetManifestResourceStream("Gubb.Themes.WindowsXpBlue.gubb")
            ?? throw new InvalidOperationException("The Windows XP Blue compiled theme resource is missing.");
        StyleSheet loadedXp = CompiledUiLoader.LoadStyleSheet(CompiledUiCodec.Read(xpResource));
        var independentXp = new StyleSheet(loadedXp.Rules, ThemeAppearance.Light);
        Assert.That(independentXp, Is.Not.SameAs(SuppliedThemes.WindowsXpBlue));

        root.SetThemeStyleSheets([independentXp]);
        var resolver = new StyleResolver();
        resolver.Update(root);
        TextEditor editor = prepared.Instance.Find<TextEditor>("editor")!;
        TextEditorDrawing before = (TextEditorDrawing)editor.CaptureDrawing(new ControlDrawingCaptureContext(HasFocus: false));
        LogicalBounds editorBounds = new(0, 0, 100, 40);
        LogicalBounds beforeViewport = TextEditorDrawing.GetViewportLayout(editorBounds, false, false,
            before.ScrollBarMetrics ?? TextEditorScrollBarMetrics.CompiledDefaults, before.FrameWidth).Text;

        Assert.That((before.FrameColor, before.FarEdgeColor, before.FrameWidth),
            Is.EqualTo((new RgbColor(127, 157, 185), (RgbColor?)new RgbColor(219, 228, 235), 1d)));
        Assert.That(beforeViewport, Is.EqualTo(new LogicalBounds(1, 1, 98, 38)));

        StyleSheet compiledDeclaration = CompileSheet("textarea { -gubb-text-editor-far-edge-color: #5a5046; }");
        var compiledThemeOverride = new StyleSheet(compiledDeclaration.Rules, ThemeAppearance.Light);
        root.SetThemeStyleSheets([independentXp, compiledThemeOverride]);
        resolver.Update(root);
        TextEditorDrawing after = (TextEditorDrawing)editor.CaptureDrawing(new ControlDrawingCaptureContext(HasFocus: false));
        LogicalBounds afterViewport = TextEditorDrawing.GetViewportLayout(editorBounds, false, false,
            after.ScrollBarMetrics ?? TextEditorScrollBarMetrics.CompiledDefaults, after.FrameWidth).Text;

        Assert.That(after.FrameColor, Is.EqualTo(new RgbColor(127, 157, 185)));
        Assert.That(after.FarEdgeColor, Is.EqualTo(new RgbColor(90, 80, 70)));
        Assert.That(after.FrameWidth, Is.EqualTo(1));
        Assert.That(editor.TryGetEffectiveStyle(StyleProperties.TextEditorFarEdgeColor, out EffectiveStyle<RgbColor?> effectiveFarEdge), Is.True);
        Assert.That(effectiveFarEdge.Value, Is.EqualTo(new RgbColor(90, 80, 70)));
        Assert.That(effectiveFarEdge.Source.Origin, Is.EqualTo(StyleOrigin.Theme));
        Assert.That(afterViewport, Is.EqualTo(new LogicalBounds(1, 1, 98, 38)));
        Assert.That(afterViewport, Is.EqualTo(beforeViewport));
        Assert.That(before.FarEdgeColor, Is.EqualTo(new RgbColor(219, 228, 235)),
            "The earlier drawing capture remains an immutable snapshot after the theme replacement.");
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
