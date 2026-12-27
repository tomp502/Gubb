using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Styling;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class PriorityLayoutEditorTests
{
    [Test]
    public void TextEditorScrollBarGuttersFollowWrapAndViewportBounds()
    {
        var editor = new TextEditor { ShowVerticalScrollBar = true, ShowHorizontalScrollBar = true };
        var bounds = new LogicalBounds(10, 20, 200, 100);

        Assert.That(editor.GetTextBounds(bounds), Is.EqualTo(new LogicalBounds(11, 21, 184, 84)));
        editor.WordWrap = true;
        Assert.That(editor.GetTextBounds(bounds), Is.EqualTo(new LogicalBounds(11, 21, 184, 98)));
        editor.ShowVerticalScrollBar = false;
        Assert.That(editor.GetTextBounds(bounds), Is.EqualTo(new LogicalBounds(11, 21, 198, 98)));
        editor.WordWrap = false;
        Assert.That(editor.GetTextBounds(bounds), Is.EqualTo(new LogicalBounds(11, 21, 198, 84)));
    }

    [Test]
    public void TextEditorSelectionRequiresTextElementBoundariesAndSurvivesReset()
    {
        var editor = new TextEditor { Text = "A\U0001F600e\u0301Z" };

        editor.Select(1, 2);
        Assert.That(editor.SelectionStart, Is.EqualTo(1));
        Assert.That(editor.SelectionLength, Is.EqualTo(2));
        Assert.That(() => editor.Select(2, 1), Throws.ArgumentException);
        Assert.That(editor.SelectionStart, Is.EqualTo(1));
        Assert.That(editor.SelectionLength, Is.EqualTo(2));

        editor.ResetDocument("A\U0001F600e\u0301Z");
        Assert.That(editor.SelectionStart, Is.Zero);
        Assert.That(editor.SelectionLength, Is.Zero);
    }

    [TestCase(TextEditorLanguage.CSharp)]
    [TestCase(TextEditorLanguage.Html)]
    [TestCase(TextEditorLanguage.Css)]
    public void BuiltInEditorProfilesLoadForBothPalettes(TextEditorLanguage language)
    {
        Assert.That(TextEditorHighlighting.GetBuiltIn(language, TextEditorHighlightingPalette.Light), Is.Not.Null);
        Assert.That(TextEditorHighlighting.GetBuiltIn(language, TextEditorHighlightingPalette.Dark), Is.Not.Null);
        var editor = new TextEditor();
        editor.Highlighting = TextEditorHighlighting.FollowTheme(language);
        Assert.That(editor.HighlightingDiagnostic, Is.Null);
    }

    [Test]
    public void HighlightingSnapshotMapsHalfOpenTokenRangesAndPlainGaps()
    {
        var token = new RgbaColor(80, 9, 83, 255);
        var fallback = new RgbaColor(1, 2, 3, 255);
        var snapshot = TextEditorHighlightingSnapshot.FromOwnedSpans(
            [new TextEditorHighlightingSnapshot.Span(2, 5, token)]);

        Assert.That(snapshot.Diagnostic, Is.Null);
        Assert.That(snapshot.GetForeground(1, fallback), Is.EqualTo(fallback));
        Assert.That(snapshot.GetForeground(2, fallback), Is.EqualTo(token));
        Assert.That(snapshot.GetForeground(4, fallback), Is.EqualTo(token));
        Assert.That(snapshot.GetForeground(5, fallback), Is.EqualTo(fallback));
        Assert.That(snapshot.GetForeground(6, fallback), Is.EqualTo(fallback));
    }
}
