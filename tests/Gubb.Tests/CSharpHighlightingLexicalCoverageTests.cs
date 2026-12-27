using Gubb.Controls;
using Gubb.Styling;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class CSharpHighlightingLexicalCoverageTests
{
    private static readonly RgbaColor Fallback = new(1, 2, 3, 255);
    private static readonly RgbaColor Comment = new(8, 113, 56, 255);
    private static readonly RgbaColor String = new(165, 42, 22, 255);
    private static readonly RgbaColor Keyword = new(0, 81, 184, 255);
    private static readonly RgbaColor Number = new(109, 56, 159, 255);

    [Test]
    public void NumericTokensCoverHexExponentFractionsAndSuffixes()
    {
        const string text = "0xAFu 12.5e-2f .75m 42UL";
        var snapshot = Snapshot(text);

        Assert.That(snapshot.GetForeground(0, Fallback), Is.EqualTo(Number));
        Assert.That(snapshot.GetForeground(4, Fallback), Is.EqualTo(Number));
        Assert.That(snapshot.GetForeground(5, Fallback), Is.EqualTo(Fallback));
        Assert.That(snapshot.GetForeground(6, Fallback), Is.EqualTo(Number));
        Assert.That(snapshot.GetForeground(14, Fallback), Is.EqualTo(Fallback));
        Assert.That(snapshot.GetForeground(7, Fallback), Is.EqualTo(Number));
        Assert.That(snapshot.GetForeground(16, Fallback), Is.EqualTo(Number));
        Assert.That(snapshot.GetForeground(21, Fallback), Is.EqualTo(Number));
        Assert.That(snapshot.GetForeground(text.Length, Fallback), Is.EqualTo(Fallback));
    }

    [Test]
    public void NumericFinderRejectsIncompleteHexAndMalformedExponent()
    {
        const string text = "0x 1e+ 7";
        var snapshot = Snapshot(text);

        Assert.That(snapshot.GetForeground(0, Fallback), Is.EqualTo(Fallback));
        Assert.That(snapshot.GetForeground(3, Fallback), Is.EqualTo(Fallback));
        Assert.That(snapshot.GetForeground(7, Fallback), Is.EqualTo(Number));
    }

    [Test]
    public void RegularEscapedStringAndCharacterLiteralUseStringColour()
    {
        const string text = "int s = \"class \\\" int\"; char c = '\\n';";
        var snapshot = Snapshot(text);

        Assert.That(snapshot.GetForeground(0, Fallback), Is.EqualTo(Keyword));
        Assert.That(snapshot.GetForeground(text.IndexOf("class", StringComparison.Ordinal), Fallback), Is.EqualTo(String));
        Assert.That(snapshot.GetForeground(text.IndexOf(" int", StringComparison.Ordinal) + 1, Fallback), Is.EqualTo(String));
        Assert.That(snapshot.GetForeground(text.IndexOf("'\\n'", StringComparison.Ordinal) + 2, Fallback), Is.EqualTo(String));
        Assert.That(snapshot.GetForeground(text.Length, Fallback), Is.EqualTo(Fallback));
    }

    [Test]
    public void LineCommentWinsOverKeywordsNumbersAndQuotedTextUntilNewline()
    {
        const string text = "// class 123 \"x\"\nreturn";
        var snapshot = Snapshot(text);

        Assert.That(snapshot.GetForeground(3, Fallback), Is.EqualTo(Comment));
        Assert.That(snapshot.GetForeground(9, Fallback), Is.EqualTo(Comment));
        Assert.That(snapshot.GetForeground(text.IndexOf("return", StringComparison.Ordinal), Fallback), Is.EqualTo(Keyword));
    }

    [Test]
    public void BlockCommentWinsOverNestedLexicalMatchesAndStopsAfterClose()
    {
        const string text = "/* int 42 */class";
        var snapshot = Snapshot(text);

        Assert.That(snapshot.GetForeground(3, Fallback), Is.EqualTo(Comment));
        Assert.That(snapshot.GetForeground(7, Fallback), Is.EqualTo(Comment));
        Assert.That(snapshot.GetForeground(text.IndexOf("class", StringComparison.Ordinal), Fallback), Is.EqualTo(Keyword));
    }

    [Test]
    public void KeywordRequiresIdentifierBoundariesAndLeavesPunctuationPlain()
    {
        const string text = "int integer _int int2 int;";
        var snapshot = Snapshot(text);

        Assert.That(snapshot.GetForeground(0, Fallback), Is.EqualTo(Keyword));
        Assert.That(snapshot.GetForeground(5, Fallback), Is.EqualTo(Fallback));
        Assert.That(snapshot.GetForeground(13, Fallback), Is.EqualTo(Fallback));
        Assert.That(snapshot.GetForeground(19, Fallback), Is.EqualTo(Fallback));
        Assert.That(snapshot.GetForeground(22, Fallback), Is.EqualTo(Keyword));
        Assert.That(snapshot.GetForeground(text.Length - 1, Fallback), Is.EqualTo(Fallback));
    }

    [TestCase("var variable = new Rating();")]
    [TestCase("var variable = new Rating(); // café")]
    public void VarUsesKeywordColourInAsciiAndNonAsciiText(string text)
    {
        TextEditorHighlightingSnapshot snapshot = TextEditorHighlighting.CreateBuiltInTestProfile(
            TextEditorLanguage.CSharp, TextEditorHighlightingPalette.Light,
            TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10)).CreateSnapshot(text);
        Assert.That(snapshot.Diagnostic, Is.Null);

        Assert.That(
            snapshot.GetForeground(text.IndexOf("var", StringComparison.Ordinal), Fallback),
            Is.EqualTo(Keyword));
        Assert.That(
            snapshot.GetForeground(text.IndexOf("new", StringComparison.Ordinal), Fallback),
            Is.EqualTo(Keyword));
        Assert.That(
            snapshot.GetForeground(text.IndexOf("variable", StringComparison.Ordinal), Fallback),
            Is.EqualTo(Fallback));
    }

    [Test]
    public void RuleSpansAreHalfOpenAtTokenEdges()
    {
        const string text = "x 12 y";
        var snapshot = Snapshot(text);

        Assert.That(snapshot.GetForeground(1, Fallback), Is.EqualTo(Fallback));
        Assert.That(snapshot.GetForeground(2, Fallback), Is.EqualTo(Number));
        Assert.That(snapshot.GetForeground(3, Fallback), Is.EqualTo(Number));
        Assert.That(snapshot.GetForeground(4, Fallback), Is.EqualTo(Fallback));
    }

    private static TextEditorHighlightingSnapshot Snapshot(string text) =>
        TextEditorHighlighting.GetBuiltIn(TextEditorLanguage.CSharp, TextEditorHighlightingPalette.Light).CreateSnapshot(text);
}
