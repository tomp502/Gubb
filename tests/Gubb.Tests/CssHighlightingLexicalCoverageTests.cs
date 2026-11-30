using Gubb.Controls;
using Gubb.Styling;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class CssHighlightingLexicalCoverageTests
{
    private static readonly RgbColor Fallback = new(1, 2, 3);
    private static readonly RgbColor LightString = new(0x8f, 0x1d, 0x14);

    [TestCase(TextEditorHighlightingPalette.Light, "#075e45", "#8f1d14", "#004f9e")]
    [TestCase(TextEditorHighlightingPalette.Dark, "#8be3ad", "#ff9f9f", "#6aa8ff")]
    public void CommentsAndEscapedStringsKeepPrecedence(TextEditorHighlightingPalette palette,
        string comment, string literal, string property)
    {
        const string text = """{ color: "12px"; content: "a\"b"; /* café "x" */ }""";
        TextEditorHighlightingSnapshot snapshot = Snapshot(text, palette);

        Assert.That(snapshot.Diagnostic, Is.Null);
        Assert.That(snapshot.GetForeground(text.IndexOf("color", StringComparison.Ordinal), Fallback), Is.EqualTo(ParseHex(property)));
        Assert.That(snapshot.GetForeground(text.IndexOf("12px", StringComparison.Ordinal), Fallback), Is.EqualTo(ParseHex(literal)));
        Assert.That(snapshot.GetForeground(text.IndexOf("x", text.IndexOf("/*", StringComparison.Ordinal), StringComparison.Ordinal), Fallback),
            Is.EqualTo(ParseHex(comment)));
        Assert.That(snapshot.GetForeground(text.IndexOf("a\\\"b", StringComparison.Ordinal), Fallback),
            Is.EqualTo(ParseHex(literal)));
    }

    [Test]
    public void IncompleteCommentAndStringDoNotConsumeFollowingLines()
    {
        const string text = "/* unfinished\n\"unfinished\n\"closed\"";
        TextEditorHighlightingSnapshot snapshot = Snapshot(text, TextEditorHighlightingPalette.Light);

        Assert.That(snapshot.Diagnostic, Is.Null);
        Assert.That(snapshot.GetForeground(text.IndexOf("unfinished", StringComparison.Ordinal), Fallback), Is.EqualTo(Fallback));
        Assert.That(snapshot.GetForeground(text.LastIndexOf("unfinished", StringComparison.Ordinal), Fallback), Is.EqualTo(Fallback));
        Assert.That(snapshot.GetForeground(text.LastIndexOf("closed", StringComparison.Ordinal), Fallback), Is.EqualTo(LightString));
    }

    [TestCase(TextEditorHighlightingPalette.Light, "#004f9e")]
    [TestCase(TextEditorHighlightingPalette.Dark, "#6aa8ff")]
    public void PropertyWhitelistIsCaseSensitiveAndAcceptsUnicodeWhitespace(TextEditorHighlightingPalette palette,
        string expectedColour)
    {
        const string text = "{\u00a0color: red; Color: red; unknown: 1; display : flex}";
        TextEditorHighlightingSnapshot snapshot = Snapshot(text, palette);
        RgbColor property = ParseHex(expectedColour);

        Assert.That(snapshot.Diagnostic, Is.Null);
        Assert.That(snapshot.GetForeground(0, Fallback), Is.EqualTo(property));
        Assert.That(snapshot.GetForeground(text.IndexOf("color", StringComparison.Ordinal), Fallback), Is.EqualTo(property));
        Assert.That(snapshot.GetForeground(text.IndexOf("Color", StringComparison.Ordinal), Fallback), Is.EqualTo(Fallback));
        Assert.That(snapshot.GetForeground(text.IndexOf("unknown", StringComparison.Ordinal), Fallback), Is.EqualTo(Fallback));
        Assert.That(snapshot.GetForeground(text.IndexOf("display", StringComparison.Ordinal), Fallback), Is.EqualTo(property));
        Assert.That(snapshot.GetForeground(text.IndexOf("display", StringComparison.Ordinal) - 1, Fallback), Is.EqualTo(property));
    }

    [TestCase(TextEditorHighlightingPalette.Light, "#9c2f00")]
    [TestCase(TextEditorHighlightingPalette.Dark, "#ffb86b")]
    public void LengthUnitsPreserveDecimalAndWordBoundaries(TextEditorHighlightingPalette palette, string expectedColour)
    {
        const string text = "12px 1.5em .75rem 50% 12pxx foo12px 12_px 12\u0301px 12\u200dpx";
        TextEditorHighlightingSnapshot snapshot = Snapshot(text, palette);
        RgbColor length = ParseHex(expectedColour);

        Assert.That(snapshot.Diagnostic, Is.Null);
        Assert.That(snapshot.GetForeground(text.IndexOf("12px", StringComparison.Ordinal), Fallback), Is.EqualTo(length));
        Assert.That(snapshot.GetForeground(text.IndexOf("1.5em", StringComparison.Ordinal), Fallback), Is.EqualTo(length));
        Assert.That(snapshot.GetForeground(text.IndexOf(".75rem", StringComparison.Ordinal), Fallback), Is.EqualTo(length));
        Assert.That(snapshot.GetForeground(text.IndexOf("50%", StringComparison.Ordinal), Fallback), Is.EqualTo(length));
        Assert.That(snapshot.GetForeground(text.IndexOf("12pxx", StringComparison.Ordinal), Fallback), Is.EqualTo(Fallback));
        Assert.That(snapshot.GetForeground(text.IndexOf("foo12px", StringComparison.Ordinal), Fallback), Is.EqualTo(Fallback));
        Assert.That(snapshot.GetForeground(text.IndexOf("12_px", StringComparison.Ordinal), Fallback), Is.EqualTo(Fallback));
        Assert.That(snapshot.GetForeground(text.IndexOf("12\u0301px", StringComparison.Ordinal), Fallback), Is.EqualTo(Fallback));
        Assert.That(snapshot.GetForeground(text.IndexOf("12\u200dpx", StringComparison.Ordinal), Fallback), Is.EqualTo(Fallback));
    }

    [TestCase(TextEditorHighlightingPalette.Light, "#004f9e", "#9c2f00", "#0756a8")]
    [TestCase(TextEditorHighlightingPalette.Dark, "#6aa8ff", "#ffb86b", "#4fb5ff")]
    public void EmbeddedStyleUsesAbsoluteOffsetsAndStopsAtItsRegion(TextEditorHighlightingPalette palette,
        string propertyColour, string lengthColour, string tagColour)
    {
        const string text = "😀<style>color: red; width: 12px;</style> width: 12px <p>after</p>";
        TextEditorHighlightingSnapshot snapshot = TextEditorHighlighting.GetBuiltIn(TextEditorLanguage.Html, palette).CreateSnapshot(text);
        int cssStart = text.IndexOf("color", StringComparison.Ordinal);
        int outsideStyleStart = text.IndexOf("width", text.IndexOf("</style>", StringComparison.Ordinal), StringComparison.Ordinal);

        Assert.That(snapshot.Diagnostic, Is.Null);
        Assert.That(snapshot.GetForeground(cssStart, Fallback), Is.EqualTo(ParseHex(propertyColour)));
        Assert.That(snapshot.GetForeground(text.IndexOf("12px", cssStart, StringComparison.Ordinal), Fallback), Is.EqualTo(ParseHex(lengthColour)));
        Assert.That(snapshot.GetForeground(outsideStyleStart, Fallback), Is.EqualTo(Fallback));
        Assert.That(snapshot.GetForeground(text.IndexOf("p>after", StringComparison.Ordinal), Fallback),
            Is.EqualTo(ParseHex(tagColour)));
    }

    private static TextEditorHighlightingSnapshot Snapshot(string text, TextEditorHighlightingPalette palette) =>
        TextEditorHighlighting.GetBuiltIn(TextEditorLanguage.Css, palette).CreateSnapshot(text);

    private static RgbColor ParseHex(string value) => new(
        Convert.ToByte(value[1..3], 16), Convert.ToByte(value[3..5], 16), Convert.ToByte(value[5..7], 16));
}
