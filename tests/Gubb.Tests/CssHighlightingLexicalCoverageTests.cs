using Gubb.Controls;
using Gubb.Styling;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class CssHighlightingLexicalCoverageTests
{
    private static readonly RgbaColor Fallback = new(1, 2, 3, 255);
    private static readonly RgbaColor LightString = new(0x8f, 0x1d, 0x14, 255);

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
    public void IncompleteCommentOwnsTheRemainderAndBadStringRecoversAtNewline()
    {
        const string commentText = "/* unfinished\n\"unfinished\n\"closed\"";
        TextEditorHighlightingSnapshot commentSnapshot = Snapshot(commentText, TextEditorHighlightingPalette.Light);
        RgbaColor comment = ParseHex("#075e45");

        Assert.That(commentSnapshot.Diagnostic, Is.Null);
        Assert.That(commentSnapshot.GetForeground(0, Fallback), Is.EqualTo(comment));
        Assert.That(commentSnapshot.GetForeground(commentText.LastIndexOf("closed", StringComparison.Ordinal), Fallback), Is.EqualTo(comment));

        const string stringText = "\"unfinished\n; width: 12px;\n\"closed\"";
        TextEditorHighlightingSnapshot stringSnapshot = Snapshot(stringText, TextEditorHighlightingPalette.Light);
        Assert.That(stringSnapshot.Diagnostic, Is.Null);
        Assert.That(stringSnapshot.GetForeground(stringText.IndexOf("unfinished", StringComparison.Ordinal), Fallback), Is.EqualTo(LightString));
        Assert.That(stringSnapshot.GetForeground(stringText.IndexOf("width", StringComparison.Ordinal), Fallback), Is.EqualTo(ParseHex("#004f9e")));
        Assert.That(stringSnapshot.GetForeground(stringText.LastIndexOf("closed", StringComparison.Ordinal), Fallback), Is.EqualTo(LightString));
    }

    [TestCase(TextEditorHighlightingPalette.Light, "#004f9e")]
    [TestCase(TextEditorHighlightingPalette.Dark, "#6aa8ff")]
    public void ArbitraryDeclarationNamesUseStructuralContextAndExcludePunctuation(TextEditorHighlightingPalette palette,
        string expectedColour)
    {
        const string text = "{\u00a0color: red; Color: red; unknown: 1; display : flex}";
        TextEditorHighlightingSnapshot snapshot = Snapshot(text, palette);
        RgbaColor property = ParseHex(expectedColour);

        Assert.That(snapshot.Diagnostic, Is.Null);
        Assert.That(snapshot.GetForeground(0, Fallback), Is.EqualTo(Fallback), "Opening punctuation is not part of a property-name range.");
        Assert.That(snapshot.GetForeground(1, Fallback), Is.EqualTo(Fallback), "NBSP is neither CSS whitespace nor an admitted identifier code point.");
        Assert.That(snapshot.GetForeground(text.IndexOf("color", StringComparison.Ordinal), Fallback), Is.EqualTo(Fallback),
            "An identifier after the non-whitespace NBSP is not reinterpreted as a declaration at this root position.");
        AssertPropertyName(text, snapshot, "Color", property);
        AssertPropertyName(text, snapshot, "unknown", property);
        AssertPropertyName(text, snapshot, "display", property);
        int colon = text.IndexOf(':', text.IndexOf("display", StringComparison.Ordinal));
        Assert.That(snapshot.GetForeground(colon, Fallback), Is.EqualTo(Fallback), "The declaration colon is punctuation, not part of the name.");
    }

    [TestCase(TextEditorHighlightingPalette.Light, "#9c2f00")]
    [TestCase(TextEditorHighlightingPalette.Dark, "#ffb86b")]
    public void NumericTokensAcceptGenericUnitsAndKeepRawNameBoundaries(TextEditorHighlightingPalette palette, string expectedColour)
    {
        const string text = "12px 1.5em .75rem 50% 12pxx foo12px 12_px 12\u0301px 12\u200dpx";
        TextEditorHighlightingSnapshot snapshot = Snapshot(text, palette);
        RgbaColor length = ParseHex(expectedColour);

        Assert.That(snapshot.Diagnostic, Is.Null);
        Assert.That(snapshot.GetForeground(text.IndexOf("12px", StringComparison.Ordinal), Fallback), Is.EqualTo(length));
        Assert.That(snapshot.GetForeground(text.IndexOf("1.5em", StringComparison.Ordinal), Fallback), Is.EqualTo(length));
        Assert.That(snapshot.GetForeground(text.IndexOf(".75rem", StringComparison.Ordinal), Fallback), Is.EqualTo(length));
        Assert.That(snapshot.GetForeground(text.IndexOf("50%", StringComparison.Ordinal), Fallback), Is.EqualTo(length));
        Assert.That(snapshot.GetForeground(text.IndexOf("12pxx", StringComparison.Ordinal), Fallback), Is.EqualTo(length),
            "A dimension accepts a generic identifier unit rather than a fixed unit list.");
        Assert.That(snapshot.GetForeground(text.IndexOf("foo12px", StringComparison.Ordinal), Fallback), Is.EqualTo(Fallback));
        Assert.That(snapshot.GetForeground(text.IndexOf("12_px", StringComparison.Ordinal), Fallback), Is.EqualTo(length),
            "A number remains a number when the following identifier is not a whitelisted unit.");
        Assert.That(snapshot.GetForeground(text.IndexOf("12\u0301px", StringComparison.Ordinal), Fallback), Is.EqualTo(length),
            "A number adjacent to a combining mark keeps a grapheme-safe length span.");
        Assert.That(snapshot.GetForeground(text.IndexOf("12\u200dpx", StringComparison.Ordinal), Fallback), Is.EqualTo(length));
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
        Assert.That(snapshot.GetForeground(cssStart + "color".Length, Fallback), Is.EqualTo(Fallback),
            "The embedded CSS property role ends before its colon.");
        Assert.That(snapshot.GetForeground(text.IndexOf("12px", cssStart, StringComparison.Ordinal), Fallback), Is.EqualTo(ParseHex(lengthColour)));
        Assert.That(snapshot.GetForeground(outsideStyleStart, Fallback), Is.EqualTo(Fallback));
        Assert.That(snapshot.GetForeground(text.IndexOf("p>after", StringComparison.Ordinal), Fallback),
            Is.EqualTo(ParseHex(tagColour)));
    }

    [TestCase(TextEditorHighlightingPalette.Light, "#004f9e", "#8f1d14", "#9c2f00")]
    [TestCase(TextEditorHighlightingPalette.Dark, "#6aa8ff", "#ff9f9f", "#ffb86b")]
    public void NestedAtRulesCustomBlocksUrlsAndBadStringsRecoverAtExactBoundaries(
        TextEditorHighlightingPalette palette, string propertyColour, string stringColour, string lengthColour)
    {
        const string text = "@media screen { @supports (display:grid) { .card { --payload: { inner: 2px; }; background: url(icon.png); content: \"bad\n; width: 12px; } } }";
        TextEditorHighlightingSnapshot snapshot = Snapshot(text, palette);
        var expected = Enumerable.Repeat(Fallback, text.Length).ToArray();
        RgbaColor property = ParseHex(propertyColour);
        RgbaColor literal = ParseHex(stringColour);
        RgbaColor length = ParseHex(lengthColour);

        AddExpectedRange(text, expected, "@media", property);
        AddExpectedRange(text, expected, "@supports", property);
        AddExpectedRange(text, expected, "card", property);
        AddExpectedRange(text, expected, "--payload", property);
        AddExpectedRange(text, expected, "background", property);
        AddExpectedRange(text, expected, "content", property);
        AddExpectedRange(text, expected, "width", property);
        AddExpectedRange(text, expected, "2px", length);
        AddExpectedRange(text, expected, "url", property);
        AddExpectedRange(text, expected, "icon.png", literal);
        AddExpectedRange(text, expected, "\"bad", literal);
        AddExpectedRange(text, expected, "12px", length);

        Assert.That(snapshot.Diagnostic, Is.Null);
        AssertRanges(text, snapshot, expected);
        Assert.That(snapshot.GetForeground(text.IndexOf("inner", StringComparison.Ordinal), Fallback), Is.EqualTo(Fallback),
            "An identifier inside a custom-property value is not reclassified as a declaration name.");
        int urlFunction = text.IndexOf("url(", StringComparison.Ordinal);
        Assert.That(snapshot.GetForeground(urlFunction, Fallback), Is.EqualTo(property),
            "The URL function name has the property role.");
        Assert.That(snapshot.GetForeground(urlFunction + "url".Length, Fallback), Is.EqualTo(Fallback),
            "The opening parenthesis is punctuation outside both the function-name and URL-body ranges.");
        Assert.That(snapshot.GetForeground(text.IndexOf('\n'), Fallback), Is.EqualTo(Fallback),
            "The bad string ends before the newline so the following declaration can be classified.");
    }

    [Test]
    public void EscapesRawLineEndingsControlsAndMalformedUtf16KeepLiteralCssRoleRanges()
    {
        const string text = "{ c\\6flor: \"a\\\r\nb\\\fc\"; /*\0*/ width: 12😀px; height: 12\uD800px; }";
        TextEditorHighlightingSnapshot snapshot = Snapshot(text, TextEditorHighlightingPalette.Light);
        var expected = Enumerable.Repeat(Fallback, text.Length).ToArray();
        RgbaColor property = ParseHex("#004f9e");
        RgbaColor literal = ParseHex("#8f1d14");
        RgbaColor comment = ParseHex("#075e45");
        RgbaColor length = ParseHex("#9c2f00");

        AddExpectedRange(text, expected, "c\\6flor", property);
        AddExpectedRange(text, expected, "\"a\\\r\nb\\\fc\"", literal);
        AddExpectedRange(text, expected, "/*\0*/", comment);
        AddExpectedRange(text, expected, "width", property);
        AddExpectedRange(text, expected, "12😀px", length);
        AddExpectedRange(text, expected, "height", property);
        AddExpectedRange(text, expected, "12\uD800px", length);

        Assert.That(snapshot.Diagnostic, Is.Null);
        AssertRanges(text, snapshot, expected);

        int cr = text.IndexOf('\r');
        int lf = text.IndexOf('\n');
        int formFeed = text.IndexOf('\f');
        int nul = text.IndexOf('\0');
        int astral = text.IndexOf("😀", StringComparison.Ordinal);
        int unmatchedHighSurrogate = text.IndexOf('\uD800');
        Assert.That(snapshot.GetForeground(cr, Fallback), Is.EqualTo(literal));
        Assert.That(snapshot.GetForeground(lf, Fallback), Is.EqualTo(literal));
        Assert.That(snapshot.GetForeground(formFeed, Fallback), Is.EqualTo(literal));
        Assert.That(snapshot.GetForeground(nul, Fallback), Is.EqualTo(comment));
        Assert.That(snapshot.GetForeground(astral, Fallback), Is.EqualTo(length));
        Assert.That(snapshot.GetForeground(astral + 1, Fallback), Is.EqualTo(length),
            "The two UTF-16 code units of an astral unit name retain the same length span.");
        Assert.That(snapshot.GetForeground(unmatchedHighSurrogate, Fallback), Is.EqualTo(length),
            "An unmatched surrogate is replaced for tokenisation without shifting later UTF-16 offsets.");
    }

    private static TextEditorHighlightingSnapshot Snapshot(string text, TextEditorHighlightingPalette palette) =>
        TextEditorHighlighting.GetBuiltIn(TextEditorLanguage.Css, palette).CreateSnapshot(text);

    private static RgbaColor ParseHex(string value) => new(
        Convert.ToByte(value[1..3], 16), Convert.ToByte(value[3..5], 16), Convert.ToByte(value[5..7], 16), 255);

    private static void AddExpectedRange(string text, RgbaColor[] expected, string marker, RgbaColor colour)
    {
        int start = text.IndexOf(marker, StringComparison.Ordinal);
        Assert.That(start, Is.GreaterThanOrEqualTo(0), $"Expected marker '{marker}' in the authored fixture.");
        for (int position = start; position < start + marker.Length; position++)
        {
            Assert.That(expected[position], Is.EqualTo(Fallback), $"Expected disjoint ranges at UTF-16 index {position}.");
            expected[position] = colour;
        }
    }

    private static void AssertRanges(string text, TextEditorHighlightingSnapshot snapshot, RgbaColor[] expected)
    {
        for (int position = 0; position < text.Length; position++)
            Assert.That(snapshot.GetForeground(position, Fallback), Is.EqualTo(expected[position]),
                $"Unexpected colour at UTF-16 index {position}.");
        Assert.That(snapshot.GetForeground(text.Length, Fallback), Is.EqualTo(Fallback),
            "The end-exclusive source position remains fallback.");
    }

    private static void AssertPropertyName(string text, TextEditorHighlightingSnapshot snapshot, string name, RgbaColor property)
    {
        int start = text.IndexOf(name, StringComparison.Ordinal);
        Assert.That(snapshot.GetForeground(start, Fallback), Is.EqualTo(property), $"'{name}' is a declaration name regardless of vocabulary or case.");
        Assert.That(snapshot.GetForeground(start + name.Length - 1, Fallback), Is.EqualTo(property));
    }
}
