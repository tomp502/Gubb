using System.Reflection;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Styling;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class TextEditorHighlightingRetryTests
{
    private const string LanguageDefinition =
        "{\"id\":\"retry\",\"rules\":[{\"pattern\":\"class\",\"style\":\"keyword\"}]}";
    private const string StyleDefinition =
        "{\"styles\":{\"keyword\":{\"foreground\":\"#500953\"}}}";

    [Test]
    public void ReassigningSameProfileRetriesAfterTransientFailureWithoutChangingEditorState()
    {
        var history = new UndoHistory();
        using var editor = new TextEditor(history) { Text = "class Example" };
        TextEditorHighlighting profile = CreateProfile();
        editor.Highlighting = profile;
        editor.Select(6, 1);
        editor.InputCommittedText("S");
        Assert.That(history.CanUndo, Is.True);
        editor.Select(1, 3);

        // Deterministically simulate a transient apply failure without changing production code.
        SeedTransientFailure(editor);
        Assert.That(editor.TryGetTestingHighlightingForeground(0, out _), Is.False);
        editor.Highlighting = profile;

        Assert.That(editor.HighlightingDiagnostic, Is.Null);
        Assert.That(editor.Text, Is.EqualTo("class Sxample"));
        Assert.That(editor.SelectionStart, Is.EqualTo(1));
        Assert.That(editor.SelectionLength, Is.EqualTo(3));
        Assert.That(editor.Caret, Is.EqualTo(4));
        Assert.That(editor.TryGetTestingHighlightingForeground(0, out RgbaColor foreground), Is.True);
        Assert.That(foreground, Is.EqualTo(new RgbaColor(80, 9, 83, 255)));
        Assert.That(history.CanUndo, Is.True);

        history.Undo();
        Assert.That(editor.Text, Is.EqualTo("class Example"));
    }

    [Test]
    public void ReassigningSuccessfulSameProfileIsANoOp()
    {
        using var editor = new TextEditor { Text = "class Example" };
        TextEditorHighlighting profile = CreateProfile();
        editor.Highlighting = profile;
        object? snapshot = GetField(editor, "_highlightingSnapshot");
        editor.Select(2, 4);

        editor.Highlighting = profile;

        Assert.That(GetField(editor, "_highlightingSnapshot"), Is.SameAs(snapshot));
        Assert.That(editor.SelectionStart, Is.EqualTo(2));
        Assert.That(editor.SelectionLength, Is.EqualTo(4));
    }

    [Test]
    public void ReapplyingProfileForOverLimitTextKeepsPlainFallbackBounded()
    {
        using var editor = new TextEditor { Text = new string('x', 256 * 1024 + 1) };
        TextEditorHighlighting profile = TextEditorHighlighting.GetBuiltIn(
            TextEditorLanguage.CSharp, TextEditorHighlightingPalette.Light);
        editor.Highlighting = profile;

        Assert.That(editor.HighlightingDiagnostic, Is.EqualTo("text exceeds the highlighting length limit"));
        Assert.That(editor.TryGetTestingHighlightingForeground(0, out _), Is.False);

        editor.Highlighting = profile;

        Assert.That(editor.HighlightingDiagnostic, Is.EqualTo("text exceeds the highlighting length limit"));
        Assert.That(editor.TryGetTestingHighlightingForeground(0, out _), Is.False);
    }

    [Test]
    public void HtmlGroupedEditsUndoRedoMatchFreshHighlightingAndReuseUntouchedStyleRegion()
    {
        const string initial = "😀<style>.a { color:red; }</style><p>gap</p><style>.b { width:12px; }</style>";
        TextEditorHighlighting profile = TextEditorHighlighting.GetBuiltIn(
            TextEditorLanguage.Html, TextEditorHighlightingPalette.Light);
        var history = new UndoHistory();
        using var editor = new TextEditor(history) { Text = initial, Highlighting = profile };

        AssertEquivalentToFresh(editor, profile);
        AssertColour(editor, initial.IndexOf("color", StringComparison.Ordinal), new RgbaColor(0, 79, 158, 255));
        AssertColour(editor, initial.IndexOf("width", StringComparison.Ordinal), new RgbaColor(0, 79, 158, 255));
        AssertColour(editor, initial.IndexOf("12px", StringComparison.Ordinal), new RgbaColor(156, 47, 0, 255));
        Assert.That(editor.TryGetTestingHighlightingForeground(initial.IndexOf("gap", StringComparison.Ordinal), out _),
            Is.False, "Text outside a style body remains unhighlighted.");
        TextEditorHighlightingSnapshot capturedBeforeEdit =
            ((TextEditorDrawing)editor.CaptureDrawing()).HighlightingSnapshot!;

        TextEditorHighlighting.CssRegionCache[] initialRegions = CacheRegions(editor);
        Assert.That(initialRegions.Length, Is.EqualTo(2));
        TextEditorHighlighting.CssRegionCache untouchedSecondRegion = initialRegions[1];
        int gapStart = editor.Text.IndexOf("gap", StringComparison.Ordinal);
        const string inserted = "more text ";
        editor.Select(gapStart, 0);
        Assert.That(editor.InputCommittedText("more "), Is.True);
        Assert.That(editor.InputCommittedText("text "), Is.True);
        string groupedText = initial.Insert(gapStart, inserted);
        Assert.That(editor.Text, Is.EqualTo(groupedText));
        AssertEquivalentToFresh(editor, profile);
        AssertColour(editor, groupedText.IndexOf("color", StringComparison.Ordinal), new RgbaColor(0, 79, 158, 255));
        AssertColour(editor, groupedText.IndexOf("width", StringComparison.Ordinal), new RgbaColor(0, 79, 158, 255));
        AssertColour(editor, groupedText.IndexOf("12px", StringComparison.Ordinal), new RgbaColor(156, 47, 0, 255));

        TextEditorHighlighting.CssRegionCache[] afterGroupedEdit = CacheRegions(editor);
        Assert.That(afterGroupedEdit.Length, Is.EqualTo(2));
        Assert.That(afterGroupedEdit[1].Start, Is.EqualTo(SecondStyleBodyStart(groupedText)));
        Assert.That(afterGroupedEdit[1].End, Is.EqualTo(SecondStyleBodyEnd(groupedText)));
        Assert.That(afterGroupedEdit[1].Tokens, Is.SameAs(untouchedSecondRegion.Tokens));
        Assert.That(afterGroupedEdit[1].Roles, Is.SameAs(untouchedSecondRegion.Roles));
        Assert.That(afterGroupedEdit[1].Checkpoints, Is.SameAs(untouchedSecondRegion.Checkpoints));

        history.Undo();
        Assert.That(editor.Text, Is.EqualTo(initial), "Adjacent typing is one grouped history entry.");
        AssertEquivalentToFresh(editor, profile);
        history.Redo();
        Assert.That(editor.Text, Is.EqualTo(groupedText));
        AssertEquivalentToFresh(editor, profile);

        int red = editor.Text.IndexOf("red", StringComparison.Ordinal);
        editor.Select(red, "red".Length);
        editor.ReplaceSelection("blue");
        string replacedText = groupedText.Replace("red", "blue", StringComparison.Ordinal);
        Assert.That(editor.Text, Is.EqualTo(replacedText));
        AssertEquivalentToFresh(editor, profile);
        Assert.That(editor.TryGetTestingHighlightingForeground(replacedText.IndexOf("blue", StringComparison.Ordinal), out _), Is.False,
            "A declaration value is foreground, not a property or length role.");
        TextEditorHighlighting.CssRegionCache[] afterFirstStyleEdit = CacheRegions(editor);
        Assert.That(afterFirstStyleEdit.Length, Is.EqualTo(2));
        Assert.That(afterFirstStyleEdit[1].Start, Is.EqualTo(SecondStyleBodyStart(replacedText)));
        Assert.That(afterFirstStyleEdit[1].Tokens, Is.SameAs(afterGroupedEdit[1].Tokens));
        Assert.That(afterFirstStyleEdit[1].Roles, Is.SameAs(afterGroupedEdit[1].Roles));
        Assert.That(afterFirstStyleEdit[1].Checkpoints, Is.SameAs(afterGroupedEdit[1].Checkpoints));

        history.Undo();
        Assert.That(editor.Text, Is.EqualTo(groupedText));
        AssertEquivalentToFresh(editor, profile);
        history.Redo();
        Assert.That(editor.Text, Is.EqualTo(replacedText));
        AssertEquivalentToFresh(editor, profile);

        Assert.That(capturedBeforeEdit.GetForeground(initial.IndexOf("color", StringComparison.Ordinal), default),
            Is.EqualTo(new RgbaColor(0, 79, 158, 255)));
        Assert.That(capturedBeforeEdit.GetForeground(initial.IndexOf("12px", StringComparison.Ordinal), default),
            Is.EqualTo(new RgbaColor(156, 47, 0, 255)), "A captured pre-edit snapshot keeps its original offsets and colours.");

        int closingStyle = editor.Text.LastIndexOf("</style>", StringComparison.Ordinal);
        editor.Select(closingStyle, "</style>".Length);
        editor.ReplaceSelection(string.Empty);
        string withoutClosingDelimiter = replacedText.Remove(closingStyle, "</style>".Length);
        Assert.That(editor.Text, Is.EqualTo(withoutClosingDelimiter));
        AssertEquivalentToFresh(editor, profile);

        editor.Select(closingStyle, 0);
        editor.ReplaceSelection("</style>");
        string restoredDelimiter = withoutClosingDelimiter.Insert(closingStyle, "</style>");
        Assert.That(editor.Text, Is.EqualTo(restoredDelimiter));
        AssertEquivalentToFresh(editor, profile);

        TextEditorHighlighting darkProfile = TextEditorHighlighting.GetBuiltIn(
            TextEditorLanguage.Html, TextEditorHighlightingPalette.Dark);
        editor.Highlighting = darkProfile;
        AssertEquivalentToFresh(editor, darkProfile);
        AssertColour(editor, restoredDelimiter.IndexOf("color", StringComparison.Ordinal), new RgbaColor(106, 168, 255, 255));

        editor.Highlighting = profile;
        AssertEquivalentToFresh(editor, profile);

        const string wholeTextReplacement = "😀<style>.fresh { margin:4px; }</style><p>replacement</p>";
        editor.Text = wholeTextReplacement;
        AssertEquivalentToFresh(editor, profile);
        AssertColour(editor, wholeTextReplacement.IndexOf("margin", StringComparison.Ordinal), new RgbaColor(0, 79, 158, 255));
        AssertColour(editor, wholeTextReplacement.IndexOf("4px", StringComparison.Ordinal), new RgbaColor(156, 47, 0, 255));
    }

    private static int SecondStyleBodyStart(string text)
    {
        int secondStyle = text.LastIndexOf("<style>", StringComparison.Ordinal);
        return secondStyle + "<style>".Length;
    }

    private static int SecondStyleBodyEnd(string text) =>
        text.IndexOf("</style>", SecondStyleBodyStart(text), StringComparison.Ordinal);

    private static TextEditorHighlighting.CssRegionCache[] CacheRegions(TextEditor editor)
    {
        object? value = GetField(editor, "_highlightingCssCache");
        Assert.That(value, Is.TypeOf<TextEditorHighlighting.CssLexicalCache>());
        return ((TextEditorHighlighting.CssLexicalCache)value!).Regions;
    }

    private static void AssertEquivalentToFresh(TextEditor editor, TextEditorHighlighting profile)
    {
        Assert.That(editor.HighlightingDiagnostic, Is.Null);
        using var fresh = new TextEditor { Text = editor.Text, Highlighting = profile };
        Assert.That(fresh.HighlightingDiagnostic, Is.Null);
        for (int index = 0; index < editor.Text.Length; index++)
        {
            bool actualHasColour = editor.TryGetTestingHighlightingForeground(index, out RgbaColor actual);
            bool freshHasColour = fresh.TryGetTestingHighlightingForeground(index, out RgbaColor expected);
            Assert.That(actualHasColour, Is.EqualTo(freshHasColour), $"Highlight presence differs at UTF-16 index {index}.");
            if (actualHasColour)
                Assert.That(actual, Is.EqualTo(expected), $"Highlight colour differs at UTF-16 index {index}.");
        }
    }

    private static void AssertColour(TextEditor editor, int index, RgbaColor expected)
    {
        Assert.That(index, Is.GreaterThanOrEqualTo(0));
        Assert.That(editor.TryGetTestingHighlightingForeground(index, out RgbaColor actual), Is.True);
        Assert.That(actual, Is.EqualTo(expected));
    }

    private static void SeedTransientFailure(TextEditor editor)
    {
        const string diagnostic = "transient failure";
        GetFieldInfo(editor, "_highlightingSnapshot").SetValue(editor, TextEditorHighlightingSnapshot.Plain(diagnostic));
        GetFieldInfo(editor, "_highlightingDiagnostic").SetValue(editor, diagnostic);
    }

    private static TextEditorHighlighting CreateProfile() =>
        TextEditorHighlighting.Parse(LanguageDefinition, StyleDefinition);

    private static object? GetField(TextEditor editor, string name) => GetFieldInfo(editor, name).GetValue(editor);

    private static FieldInfo GetFieldInfo(TextEditor editor, string name) =>
        typeof(TextEditor).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new AssertionException($"TextEditor field '{name}' was not found.");
}
