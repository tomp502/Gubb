using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Styling;
using Gubb.Themes;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class BuiltInHighlightingPaletteTests
{
    [TestCase(TextEditorHighlightingPalette.Light, "#075e45", "#0756a8", "#075c68")]
    [TestCase(TextEditorHighlightingPalette.Dark, "#8be3ad", "#4fb5ff", "#76e4f2")]
    public void HtmlBuiltInReturnsExactPaletteColours(TextEditorHighlightingPalette palette,
        string comment, string tag, string entity)
    {
        const string text = "<!-- note --> <main>&amp;</main>";
        TextEditorHighlightingSnapshot snapshot = TextEditorHighlighting.GetBuiltIn(TextEditorLanguage.Html, palette).CreateSnapshot(text);

        Assert.That(snapshot.Diagnostic, Is.Null);
        Assert.That(Colour(snapshot, 3), Is.EqualTo(comment));
        Assert.That(Colour(snapshot, 15), Is.EqualTo(tag));
        Assert.That(Colour(snapshot, 20), Is.EqualTo(entity));
    }

    [TestCase(TextEditorHighlightingPalette.Light, "#004f9e", "#9c2f00")]
    [TestCase(TextEditorHighlightingPalette.Dark, "#6aa8ff", "#ffb86b")]
    public void CssBuiltInReturnsExactPaletteColours(TextEditorHighlightingPalette palette,
        string property, string length)
    {
        const string text = "{ color: red; width: 12px; }";
        TextEditorHighlightingSnapshot snapshot = TextEditorHighlighting.GetBuiltIn(TextEditorLanguage.Css, palette).CreateSnapshot(text);

        Assert.That(snapshot.Diagnostic, Is.Null);
        Assert.That(Colour(snapshot, 2), Is.EqualTo(property));
        Assert.That(Colour(snapshot, 6), Is.EqualTo(property), "The exact property role ends with the raw name.");
        Assert.That(Colour(snapshot, 7), Is.Null, "The colon is foreground punctuation, not part of the property name.");
        Assert.That(Colour(snapshot, 21), Is.EqualTo(length));
        Assert.That(Colour(snapshot, 24), Is.EqualTo(length), "The full generic dimension is a length role.");
    }

    [Test]
    public void PlainAndFollowThemeProfilesHaveDistinctPaletteBehaviour()
    {
        const string text = "<main>";
        var editor = new TextEditor { Text = text };
        editor.Highlighting = TextEditorHighlighting.GetBuiltIn(TextEditorLanguage.Html, TextEditorHighlightingPalette.Light);
        Assert.That(editor.Highlighting, Is.Not.Null);

        editor.Highlighting = null;
        Assert.That(editor.Highlighting, Is.Null);
        Assert.That(editor.HighlightingDiagnostic, Is.Null);

        TextEditorHighlighting following = TextEditorHighlighting.FollowTheme(
            TextEditorLanguage.Html, TextEditorHighlightingPalette.Dark);
        Assert.That(following.FollowsTheme, Is.True);
        Assert.That(following.CreateSnapshot(text).GetForeground(1, default), Is.EqualTo(new RgbColor(79, 181, 255)));
        Assert.That(following.ForPalette(TextEditorHighlightingPalette.Light).CreateSnapshot(text)
            .GetForeground(1, default), Is.EqualTo(new RgbColor(7, 86, 168)));
        Assert.That(following.ForPalette(TextEditorHighlightingPalette.Dark).CreateSnapshot(text)
            .GetForeground(1, default), Is.EqualTo(new RgbColor(79, 181, 255)));
    }

    [Test]
    public void HtmlBuiltInSplitsTagAttributesValuesAndEntitiesAtExactRanges()
    {
        const string text = "<!-- note --> <main title=\"x > y\">&amp;</main>";
        TextEditorHighlightingSnapshot snapshot = Snapshot(TextEditorLanguage.Html,
            TextEditorHighlightingPalette.Light, text);
        var fallback = new RgbColor(1, 2, 3);
        var comment = new RgbColor(7, 94, 69);
        var tag = new RgbColor(7, 86, 168);
        var punctuation = new RgbColor(38, 50, 56);
        var attribute = new RgbColor(0, 127, 131);
        var value = new RgbColor(156, 47, 0);
        var entity = new RgbColor(7, 92, 104);

        AssertRanges(text, snapshot, fallback,
            (0, 13, comment), (14, 1, punctuation), (15, 4, tag), (20, 5, attribute),
            (25, 1, punctuation), (26, 7, value), (33, 1, punctuation),
            (34, 5, entity), (39, 2, punctuation), (41, 4, tag), (45, 1, punctuation));
    }

    [Test]
    public void HtmlBuiltInAppliesCssRulesOnlyInsideStyleAndStopsAtItsClosingTag()
    {
        const string text = "<style>color:red;width:12px;/*c*/\"s\"</style><p>&amp;</p>";
        TextEditorHighlightingSnapshot snapshot = Snapshot(TextEditorLanguage.Html,
            TextEditorHighlightingPalette.Light, text);
        var fallback = new RgbColor(1, 2, 3);
        var htmlPunctuation = new RgbColor(38, 50, 56);
        var htmlTag = new RgbColor(7, 86, 168);
        var cssProperty = new RgbColor(0, 79, 158);
        var cssLength = new RgbColor(156, 47, 0);
        var cssComment = new RgbColor(7, 94, 69);
        var cssString = new RgbColor(143, 29, 20);
        var htmlEntity = new RgbColor(7, 92, 104);

        int styleOpen = text.IndexOf("<style>", StringComparison.Ordinal);
        int cssStart = styleOpen + "<style>".Length;
        int widthProperty = text.IndexOf("width", cssStart, StringComparison.Ordinal);
        int closeStyle = text.IndexOf("</style>", cssStart, StringComparison.Ordinal);
        int paragraph = text.IndexOf("<p>", closeStyle, StringComparison.Ordinal);
        int entityStart = text.IndexOf("&amp;", paragraph, StringComparison.Ordinal);
        AssertRanges(text, snapshot, fallback,
            (styleOpen, 1, htmlPunctuation), (styleOpen + 1, 5, htmlTag), (styleOpen + 6, 1, htmlPunctuation),
            (cssStart, "color".Length, cssProperty), (widthProperty, "width".Length, cssProperty),
            (text.IndexOf("12px", cssStart, StringComparison.Ordinal), 4, cssLength),
            (text.IndexOf("/*c*/", cssStart, StringComparison.Ordinal), 5, cssComment),
            (text.IndexOf("\"s\"", cssStart, StringComparison.Ordinal), 3, cssString),
            (closeStyle, 2, htmlPunctuation), (closeStyle + 2, 5, htmlTag), (closeStyle + 7, 1, htmlPunctuation),
            (paragraph, 1, htmlPunctuation), (paragraph + 1, 1, htmlTag), (paragraph + 2, 1, htmlPunctuation),
            (entityStart, 5, htmlEntity), (entityStart + 5, 2, htmlPunctuation),
            (entityStart + 7, 1, htmlTag), (entityStart + 8, 1, htmlPunctuation));
    }

    [Test]
    public void HtmlBuiltInUsesAbsoluteUtf16RangesAcrossMultipleStyleBlocks()
    {
        const string text = "😀<style>color:red;</style><style>width:12px;</style>";
        TextEditorHighlightingSnapshot snapshot = Snapshot(TextEditorLanguage.Html,
            TextEditorHighlightingPalette.Light, text);
        var fallback = new RgbColor(1, 2, 3);
        var punctuation = new RgbColor(38, 50, 56);
        var tag = new RgbColor(7, 86, 168);
        var property = new RgbColor(0, 79, 158);
        var length = new RgbColor(156, 47, 0);
        int firstOpen = text.IndexOf("<style>", StringComparison.Ordinal);
        int firstCss = firstOpen + "<style>".Length;
        int firstClose = text.IndexOf("</style>", firstCss, StringComparison.Ordinal);
        int secondOpen = text.IndexOf("<style>", firstClose, StringComparison.Ordinal);
        int secondCss = secondOpen + "<style>".Length;
        int secondClose = text.IndexOf("</style>", secondCss, StringComparison.Ordinal);

        Assert.That(firstOpen, Is.EqualTo(2), "The leading non-BMP character occupies two UTF-16 code units.");
        AssertRanges(text, snapshot, fallback,
            (firstOpen, 1, punctuation), (firstOpen + 1, 5, tag), (firstOpen + 6, 1, punctuation),
            (firstCss, "color".Length, property),
            (firstClose, 2, punctuation), (firstClose + 2, 5, tag), (firstClose + 7, 1, punctuation),
            (secondOpen, 1, punctuation), (secondOpen + 1, 5, tag), (secondOpen + 6, 1, punctuation),
            (secondCss, "width".Length, property),
            (text.IndexOf("12px", secondCss, StringComparison.Ordinal), 4, length),
            (secondClose, 2, punctuation), (secondClose + 2, 5, tag), (secondClose + 7, 1, punctuation));
    }

    [Test]
    public void HtmlBuiltInTreatsFirstRawStyleCloserAsHtmlInsideCssStringsAndComments()
    {
        const string text = "<style>color:red;\"</style><b>mid</b><style>color:blue;/* </style><i>end</i>";
        TextEditorHighlightingSnapshot snapshot = Snapshot(TextEditorLanguage.Html,
            TextEditorHighlightingPalette.Light, text);
        var fallback = new RgbColor(1, 2, 3);
        var punctuation = new RgbColor(38, 50, 56);
        var tag = new RgbColor(7, 86, 168);
        var property = new RgbColor(0, 79, 158);
        var comment = new RgbColor(7, 94, 69);
        var literal = new RgbColor(143, 29, 20);
        int firstOpen = text.IndexOf("<style>", StringComparison.Ordinal);
        int firstCss = firstOpen + "<style>".Length;
        int firstClose = text.IndexOf("</style>", firstCss, StringComparison.Ordinal);
        int bold = text.IndexOf("<b>", firstClose, StringComparison.Ordinal);
        int boldClose = text.IndexOf("</b>", bold, StringComparison.Ordinal);
        int secondOpen = text.IndexOf("<style>", boldClose, StringComparison.Ordinal);
        int secondCss = secondOpen + "<style>".Length;
        int secondClose = text.IndexOf("</style>", secondCss, StringComparison.Ordinal);
        int italic = text.IndexOf("<i>", secondClose, StringComparison.Ordinal);
        int italicClose = text.IndexOf("</i>", italic, StringComparison.Ordinal);

        AssertRanges(text, snapshot, fallback,
            (firstOpen, 1, punctuation), (firstOpen + 1, 5, tag), (firstOpen + 6, 1, punctuation),
            (firstCss, "color".Length, property),
            (text.IndexOf('"', firstCss), firstClose - text.IndexOf('"', firstCss), literal),
            (firstClose, 2, punctuation), (firstClose + 2, 5, tag), (firstClose + 7, 1, punctuation),
            (bold, 1, punctuation), (bold + 1, 1, tag), (bold + 2, 1, punctuation),
            (boldClose, 2, punctuation), (boldClose + 2, 1, tag), (boldClose + 3, 1, punctuation),
            (secondOpen, 1, punctuation), (secondOpen + 1, 5, tag), (secondOpen + 6, 1, punctuation),
            (secondCss, "color".Length, property),
            (text.IndexOf("/*", secondCss, StringComparison.Ordinal),
                secondClose - text.IndexOf("/*", secondCss, StringComparison.Ordinal), comment),
            (secondClose, 2, punctuation), (secondClose + 2, 5, tag), (secondClose + 7, 1, punctuation),
            (italic, 1, punctuation), (italic + 1, 1, tag), (italic + 2, 1, punctuation),
            (italicClose, 2, punctuation), (italicClose + 2, 1, tag), (italicClose + 3, 1, punctuation));
    }

    [Test]
    public void HtmlBuiltInKeepsNonCssStyleBodyPlainAndHandlesIncompleteMarkupWithoutInvalidSpans()
    {
        const string nonCss = "<style type=\"application/json\">color:red;width:12px;</style>";
        const string incomplete = "<div title=\"unfinished >";
        var fallback = new RgbColor(1, 2, 3);
        TextEditorHighlightingSnapshot nonCssSnapshot = Snapshot(TextEditorLanguage.Html,
            TextEditorHighlightingPalette.Dark, nonCss);
        Assert.That(nonCssSnapshot.Diagnostic, Is.Null);
        int openStyle = nonCss.IndexOf("<style", StringComparison.Ordinal);
        int styleName = openStyle + 1;
        int styleAttribute = nonCss.IndexOf("type", StringComparison.Ordinal);
        int typeValue = nonCss.IndexOf("\"application/json\"", StringComparison.Ordinal);
        int openEnd = nonCss.IndexOf('>', openStyle);
        int closeStyle = nonCss.IndexOf("</style>", StringComparison.Ordinal);
        AssertRanges(nonCss, nonCssSnapshot, fallback,
            (openStyle, 1, new RgbColor(215, 227, 240)), (styleName, 5, new RgbColor(79, 181, 255)),
            (styleAttribute, 4, new RgbColor(54, 221, 216)), (styleAttribute + 4, 1, new RgbColor(215, 227, 240)),
            (typeValue, "\"application/json\"".Length, new RgbColor(255, 184, 107)),
            (openEnd, 1, new RgbColor(215, 227, 240)),
            (closeStyle, 2, new RgbColor(215, 227, 240)), (closeStyle + 2, 5, new RgbColor(79, 181, 255)),
            (closeStyle + 7, 1, new RgbColor(215, 227, 240)));

        TextEditorHighlightingSnapshot incompleteSnapshot = Snapshot(TextEditorLanguage.Html,
            TextEditorHighlightingPalette.Light, incomplete);
        Assert.That(incompleteSnapshot.Diagnostic, Is.Null);
        AssertRanges(incomplete, incompleteSnapshot, fallback);
    }

    [TestCase(TextEditorHighlightingPalette.Light, 7, 86, 168, 0, 79, 158)]
    [TestCase(TextEditorHighlightingPalette.Dark, 79, 181, 255, 106, 168, 255)]
    public void HtmlFollowThemeSelectionKeepsHtmlAndEmbeddedCssPaletteTogether(
        TextEditorHighlightingPalette palette, byte tagR, byte tagG, byte tagB,
        byte propertyR, byte propertyG, byte propertyB)
    {
        const string text = "<style>color:red;</style><main>";
        TextEditorHighlighting following = TextEditorHighlighting.FollowTheme(TextEditorLanguage.Html, palette);
        TextEditorHighlightingSnapshot snapshot = following.CreateSnapshot(text);

        Assert.That(following.FollowsTheme, Is.True);
        Assert.That(snapshot.Diagnostic, Is.Null);
        Assert.That(snapshot.GetForeground(text.IndexOf("color", StringComparison.Ordinal), default),
            Is.EqualTo(new RgbColor(propertyR, propertyG, propertyB)));
        Assert.That(snapshot.GetForeground(text.LastIndexOf("main", StringComparison.Ordinal), default),
            Is.EqualTo(new RgbColor(tagR, tagG, tagB)));

        TextEditorHighlightingPalette otherPalette = palette == TextEditorHighlightingPalette.Light
            ? TextEditorHighlightingPalette.Dark : TextEditorHighlightingPalette.Light;
        TextEditorHighlightingSnapshot switched = following.ForPalette(otherPalette).CreateSnapshot(text);
        Assert.That(switched.Diagnostic, Is.Null);
        Assert.That(switched.GetForeground(text.IndexOf("color", StringComparison.Ordinal), default),
            Is.EqualTo(palette == TextEditorHighlightingPalette.Light
                ? new RgbColor(106, 168, 255) : new RgbColor(0, 79, 158)));
        Assert.That(switched.GetForeground(text.LastIndexOf("main", StringComparison.Ordinal), default),
            Is.EqualTo(palette == TextEditorHighlightingPalette.Light
                ? new RgbColor(79, 181, 255) : new RgbColor(7, 86, 168)));
    }

    private static TextEditorHighlightingSnapshot Snapshot(TextEditorLanguage language,
        TextEditorHighlightingPalette palette, string text)
    {
        TextEditorHighlightingSnapshot snapshot = TextEditorHighlighting.CreateBuiltInTestProfile(
            language, palette, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10)).CreateSnapshot(text);
        Assert.That(snapshot.Diagnostic, Is.Null);
        return snapshot;
    }

    private static void AssertRanges(string text, TextEditorHighlightingSnapshot snapshot,
        RgbColor fallback, params (int Start, int Length, RgbColor Colour)[] ranges)
    {
        var expected = Enumerable.Repeat(fallback, text.Length).ToArray();
        foreach ((int start, int length, RgbColor colour) in ranges)
        {
            Assert.That(start, Is.GreaterThanOrEqualTo(0));
            Assert.That(length, Is.GreaterThan(0));
            Assert.That(start + length, Is.LessThanOrEqualTo(text.Length));
            for (int position = start; position < start + length; position++)
            {
                Assert.That(expected[position], Is.EqualTo(fallback), $"Expected range overlap at UTF-16 index {position}.");
                expected[position] = colour;
            }
        }
        for (int position = 0; position < text.Length; position++)
            Assert.That(snapshot.GetForeground(position, fallback), Is.EqualTo(expected[position]),
                $"Unexpected colour at UTF-16 index {position} in '{text}'.");
        Assert.That(snapshot.GetForeground(text.Length, fallback), Is.EqualTo(fallback),
            "The snapshot must leave the end-exclusive source position uncoloured.");
    }

    [TestCase("Light", "#263449", "#d7e8ff", "#0051b8", false)]
    [TestCase("Dark", "#e7edf5", "#344f72", "#69b9ff", true)]
    public void CapturedFollowThemeSelectionKeepsTextRangeAndResolvedPaint(string appearance,
        string foreground, string selection, string keyword, bool editorForegroundForSelectedSpans)
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([appearance == "Light" ? SuppliedThemes.GubbLight : SuppliedThemes.GubbDark]);
        var editor = new TextEditor { Text = "public class SelectionProof" };
        editor.Highlighting = TextEditorHighlighting.FollowTheme(TextEditorLanguage.CSharp);
        root.AddChild(editor);
        var resolver = new StyleResolver();
        resolver.Update(root);
        editor.Select(0, 6);

        var drawing = (TextEditorDrawing)editor.CaptureDrawing(new ControlDrawingCaptureContext(HasFocus: true));
        Assert.That(drawing.Text, Is.EqualTo("public class SelectionProof"));
        Assert.That(drawing.Anchor, Is.Zero);
        Assert.That(drawing.Caret, Is.EqualTo(6));
        Assert.That(drawing.HasFocus, Is.True);
        Assert.That(Hex(drawing.Foreground), Is.EqualTo(foreground));
        Assert.That(drawing.SelectionBackgroundColor, Is.EqualTo(ParseHex(selection)));
        Assert.That(drawing.HighlightingSnapshot, Is.Not.Null);
        Assert.That(Hex(drawing.HighlightingSnapshot!.GetForeground(1, default)), Is.EqualTo(keyword));
        Assert.That(drawing.HighlightingSnapshot.UseEditorForegroundForSelectedSpans,
            Is.EqualTo(editorForegroundForSelectedSpans));
    }

    private static string? Colour(TextEditorHighlightingSnapshot snapshot, int index)
    {
        RgbColor fallback = new(1, 2, 3);
        RgbColor colour = snapshot.GetForeground(index, fallback);
        return colour == fallback ? null : $"#{colour.R:x2}{colour.G:x2}{colour.B:x2}";
    }

    private static string Hex(RgbColor colour) => $"#{colour.R:x2}{colour.G:x2}{colour.B:x2}";

    private static RgbColor ParseHex(string colour) => new(
        Convert.ToByte(colour[1..3], 16), Convert.ToByte(colour[3..5], 16), Convert.ToByte(colour[5..7], 16));
}
