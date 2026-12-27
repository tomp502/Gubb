using Gubb.Compilation;
using Gubb.Drawing;
using Gubb.Html;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
internal sealed class CssBorderShorthandCaptureTests
{
    [Test]
    public void Border_shorthands_keep_current_colour_live_and_preserve_independent_edge_winners()
    {
        CompiledUiDescription description = RoundTrip(HtmlUiCompiler.Compile("""
            <style>
            #parent { color: #123456; }
            #width-first { border: 2px solid; }
            #style-first { border: solid 3px; }
            #variable { --edge: 4px solid; border: var(--edge); }
            #precedence {
              border: 2px solid;
              border-color: #abcdef;
              border-right-color: #fedcba !important;
              border-left: 4px solid;
            }
            #local { border: 1px solid; }
            </style>
            <div id="parent">
              <div id="width-first"></div>
              <div id="style-first"></div>
              <div id="variable"></div>
              <div id="precedence"></div>
              <div id="local"></div>
            </div>
            """));
        using PreparedUi prepared = CompiledUiLoader.Prepare(description);
        using var root = new UiRoot();
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);
        var resolver = new StyleResolver();
        resolver.Update(root);

        UiElement widthFirst = Find("width-first");
        UiElement styleFirst = Find("style-first");
        UiElement variable = Find("variable");
        UiElement precedence = Find("precedence");
        UiElement local = Find("local");
        UiElement parent = Find("parent");
        RgbaColor inherited = new(0x12, 0x34, 0x56, 255);

        AssertEdge(Capture(widthFirst).Left, 2, inherited, "width then style");
        AssertEdge(Capture(styleFirst).Bottom, 3, inherited, "style then width");
        AssertEdge(Capture(variable).Top, 4, inherited, "var() supplied omitted colour");
        CapturedBoxDecoration precedenceBox = Capture(precedence);
        AssertEdge(precedenceBox.Left, 4, inherited, "left reset uses currentColor");
        AssertEdge(precedenceBox.Top, 2, new RgbColor(0xab, 0xcd, 0xef), "explicit colour remains independent");
        AssertEdge(precedenceBox.Right, 2, new RgbColor(0xfe, 0xdc, 0xba), "stronger side colour remains independent");
        AssertEdge(precedenceBox.Bottom, 2, new RgbColor(0xab, 0xcd, 0xef), "left reset does not change the bottom");

        RgbaColor updatedParentColour = new(0x20, 0x40, 0x60, 255);
        parent.LocalStyle.Set(StyleProperties.Color, updatedParentColour);
        resolver.Update(root);
        AssertEdge(Capture(widthFirst).Left, 2, updatedParentColour, "inherited colour after parent update");
        CapturedBoxDecoration updatedPrecedence = Capture(precedence);
        AssertEdge(updatedPrecedence.Left, 4, updatedParentColour, "left currentColor after parent update");
        AssertEdge(updatedPrecedence.Top, 2, new RgbColor(0xab, 0xcd, 0xef), "top explicit colour stays fixed");
        AssertEdge(updatedPrecedence.Right, 2, new RgbColor(0xfe, 0xdc, 0xba), "right stronger colour stays fixed");
        AssertEdge(updatedPrecedence.Bottom, 2, new RgbColor(0xab, 0xcd, 0xef), "bottom explicit colour stays fixed");

        RgbaColor localColour = new(0x70, 0x50, 0x30, 255);
        local.LocalStyle.Set(StyleProperties.Color, localColour);
        resolver.Update(root);
        CapturedBoxDecoration localDecoration = Capture(local);
        AssertEdge(localDecoration.Left, 1, localColour, "local foreground updates left currentColor");
        AssertEdge(localDecoration.Right, 1, localColour, "local foreground updates right currentColor");
        AssertEdge(localDecoration.Top, 1, localColour, "local foreground updates top currentColor");
        AssertEdge(localDecoration.Bottom, 1, localColour, "local foreground updates bottom currentColor");
        Assert.That(root.StyleDiagnostics, Is.Empty);

        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(
            "<style>#target { border: 2px missing; }</style><div id=\"target\"></div>"))!;
        Assert.That(error.Message, Does.Contain("border"));

        UiElement Find(string id) => prepared.Instance.Find<UiElement>(id)!;
        CapturedBoxDecoration Capture(UiElement element) => DrawingStyleCapture.CaptureBoxDecoration(element)!;
    }

    [Test]
    public void Invalid_variable_border_shorthand_does_not_partially_apply_after_codec_and_load()
    {
        CompiledUiDescription description = RoundTrip(HtmlUiCompiler.Compile("""
            <style>
            #target {
              border-color: #123456;
              --bad: 3px solid #ff0000 extra;
              border: var(--bad);
            }
            </style>
            <div id="target"></div>
            """));
        using PreparedUi prepared = CompiledUiLoader.Prepare(description);
        using var root = new UiRoot();
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);
        new StyleResolver().Update(root);
        UiElement target = prepared.Instance.Find<UiElement>("target")!;

        Assert.That(root.StyleDiagnostics, Has.Some.Matches<StyleResolutionDiagnostic>(item => item is { PropertyName: "border" }));
        Assert.That(DrawingStyleCapture.CaptureBoxDecoration(target), Is.Null,
            "A rejected substituted shorthand must not leave part of the earlier border colour applied.");
    }

    private static void AssertEdge(CapturedBorderEdge edge, double width, RgbaColor colour, string context)
    {
        Assert.That(edge.Width, Is.EqualTo(width), context + " width");
        Assert.That(edge.Colour, Is.EqualTo(colour), context + " captured colour");
    }

    private static void AssertEdge(CapturedBorderEdge edge, double width, RgbColor colour, string context) =>
        AssertEdge(edge, width, new RgbaColor(colour.R, colour.G, colour.B, byte.MaxValue), context);

    private static CompiledUiDescription RoundTrip(CompiledUiDescription description)
    {
        using var stream = new MemoryStream();
        CompiledUiCodec.Write(stream, description);
        stream.Position = 0;
        return CompiledUiCodec.Read(stream);
    }
}
