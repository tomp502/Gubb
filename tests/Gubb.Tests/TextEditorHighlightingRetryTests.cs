using System.Reflection;
using Gubb.Controls;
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
        Assert.That(editor.TryGetTestingHighlightingForeground(0, out RgbColor foreground), Is.True);
        Assert.That(foreground, Is.EqualTo(new RgbColor(80, 9, 83)));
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
