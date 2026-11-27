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
    [TestCase(TextEditorHighlightingPalette.Light, "#003322", "#500953", "#002f38")]
    [TestCase(TextEditorHighlightingPalette.Dark, "#b2f5c4", "#f5e1ff", "#acf0fa")]
    public void HtmlBuiltInReturnsExactPaletteColours(TextEditorHighlightingPalette palette,
        string comment, string tag, string entity)
    {
        const string text = "<!-- note --> <main>&amp;</main>";
        TextEditorHighlightingSnapshot snapshot = TextEditorHighlighting.GetBuiltIn(TextEditorLanguage.Html, palette).CreateSnapshot(text);

        Assert.That(snapshot.Diagnostic, Is.Null);
        Assert.That(Colour(snapshot, 3), Is.EqualTo(comment));
        Assert.That(Colour(snapshot, 14), Is.EqualTo(tag));
        Assert.That(Colour(snapshot, 20), Is.EqualTo(entity));
    }

    [TestCase(TextEditorHighlightingPalette.Light, "#500953", "#4a1900")]
    [TestCase(TextEditorHighlightingPalette.Dark, "#f5e1ff", "#fee4ab")]
    public void CssBuiltInReturnsExactPaletteColours(TextEditorHighlightingPalette palette,
        string property, string length)
    {
        const string text = "{ color: red; width: 12px; }";
        TextEditorHighlightingSnapshot snapshot = TextEditorHighlighting.GetBuiltIn(TextEditorLanguage.Css, palette).CreateSnapshot(text);

        Assert.That(snapshot.Diagnostic, Is.Null);
        Assert.That(Colour(snapshot, 2), Is.EqualTo(property));
        Assert.That(Colour(snapshot, 21), Is.EqualTo(length));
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
        Assert.That(following.CreateSnapshot(text).GetForeground(1, default), Is.EqualTo(new RgbColor(245, 225, 255)));
        Assert.That(following.ForPalette(TextEditorHighlightingPalette.Light).CreateSnapshot(text)
            .GetForeground(1, default), Is.EqualTo(new RgbColor(80, 9, 83)));
        Assert.That(following.ForPalette(TextEditorHighlightingPalette.Dark).CreateSnapshot(text)
            .GetForeground(1, default), Is.EqualTo(new RgbColor(245, 225, 255)));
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
        root.Add(editor);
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
