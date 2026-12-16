using Gubb.Controls;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class TextSelectionChangedTests
{
    [Test]
    public void TextBoxExposesTheActiveEndAndReportsDirectionOnlyMoves()
    {
        var box = new TextBox { Text = "abcd" };
        var changes = new List<TextSelectionChangedEventArgs>();
        int textChanges = 0;
        box.TextChanged += (_, _) => textChanges++;
        box.SelectionChanged += (_, args) => changes.Add(args);

        box.Select(1, 2);
        Assert.That((box.SelectionStart, box.SelectionLength, box.SelectionAnchor, box.CaretIndex),
            Is.EqualTo((1, 2, 1, 3)));
        box.Select(1, 2);
        Assert.That(changes, Has.Count.EqualTo(1));

        box.Select(3, 0);
        box.HandleKey(EditorKey.Left, shift: true, control: false);
        Assert.That((box.SelectionStart, box.SelectionLength), Is.EqualTo((2, 1)));
        Assert.That((box.SelectionAnchor, box.CaretIndex), Is.EqualTo((3, 2)));
        Assert.That((changes[^1].OldAnchor, changes[^1].OldCaret, changes[^1].NewAnchor, changes[^1].NewCaret),
            Is.EqualTo((3, 3, 3, 2)));
        Assert.That(textChanges, Is.Zero);

        box.Text = "a\u0301b";
        textChanges = 0;
        box.Select(2, 0);
        changes.Clear();
        box.HandleKey(EditorKey.Left, shift: true, control: false);
        Assert.That((box.SelectionStart, box.SelectionLength, box.SelectionAnchor, box.CaretIndex),
            Is.EqualTo((0, 2, 2, 0)));
        Assert.That((changes.Single().OldAnchor, changes.Single().OldCaret,
            changes.Single().NewAnchor, changes.Single().NewCaret), Is.EqualTo((2, 2, 2, 0)));
        Assert.That(textChanges, Is.Zero);
    }

    [Test]
    public void TextEditorPublishesTextHistoryAndSelectionInOrderForEditAndSharedUndo()
    {
        var history = new UndoHistory();
        var editor = new TextEditor(history) { Text = "abcd" };
        var order = new List<string>();
        var selections = new List<TextSelectionChangedEventArgs>();
        editor.TextChanged += (_, _) => order.Add("text");
        history.Changed += (_, _) => order.Add("history");
        editor.SelectionChanged += (_, args) => { order.Add("selection"); selections.Add(args); };
        editor.Select(1, 1);
        order.Clear();

        editor.ReplaceSelection("XY");
        Assert.That(editor.Text, Is.EqualTo("aXYcd"));
        Assert.That((editor.SelectionAnchor, editor.CaretIndex), Is.EqualTo((3, 3)));
        Assert.That(order, Is.EqualTo(new[] { "text", "history", "selection" }));
        Assert.That((selections[^1].OldAnchor, selections[^1].OldCaret, selections[^1].NewAnchor, selections[^1].NewCaret),
            Is.EqualTo((1, 2, 3, 3)));

        order.Clear();
        history.Undo();
        Assert.That(editor.Text, Is.EqualTo("abcd"));
        Assert.That((editor.SelectionAnchor, editor.CaretIndex), Is.EqualTo((1, 2)));
        Assert.That(order, Is.EqualTo(new[] { "text", "history", "selection" }));
        Assert.That((selections[^1].OldAnchor, selections[^1].OldCaret, selections[^1].NewAnchor, selections[^1].NewCaret),
            Is.EqualTo((3, 3, 1, 2)));

        order.Clear();
        history.Redo();
        Assert.That(editor.Text, Is.EqualTo("aXYcd"));
        Assert.That(order, Is.EqualTo(new[] { "text", "history", "selection" }));
        Assert.That((selections[^1].OldAnchor, selections[^1].OldCaret, selections[^1].NewAnchor, selections[^1].NewCaret),
            Is.EqualTo((1, 2, 3, 3)));
    }

    [Test]
    public void TextEditorResetAndEqualReplacementPublishOnlySelectionChangesWhenTextIsUnchanged()
    {
        var editor = new TextEditor { Text = "abcd" };
        int textChanges = 0;
        var selections = new List<TextSelectionChangedEventArgs>();
        editor.TextChanged += (_, _) => textChanges++;
        editor.SelectionChanged += (_, args) => selections.Add(args);

        editor.Select(1, 2);
        selections.Clear();
        textChanges = 0;
        editor.ResetDocument("abcd");
        Assert.That(editor.Text, Is.EqualTo("abcd"));
        Assert.That((editor.SelectionAnchor, editor.CaretIndex), Is.EqualTo((0, 0)));
        Assert.That(textChanges, Is.Zero);
        Assert.That(selections, Has.Count.EqualTo(1));
        Assert.That((selections[0].OldAnchor, selections[0].OldCaret, selections[0].NewAnchor, selections[0].NewCaret),
            Is.EqualTo((1, 3, 0, 0)));

        editor.Select(1, 2);
        selections.Clear();
        editor.ReplaceSelection("bc");
        Assert.That((editor.SelectionAnchor, editor.CaretIndex), Is.EqualTo((3, 3)));
        Assert.That(textChanges, Is.Zero);
        Assert.That(selections, Has.Count.EqualTo(1));
        Assert.That((selections[0].OldAnchor, selections[0].OldCaret, selections[0].NewAnchor, selections[0].NewCaret),
            Is.EqualTo((1, 3, 3, 3)));
    }

    [Test]
    public void SelectionArgumentsStayLocalAcrossTextChangedReentry()
    {
        var editor = new TextEditor { Text = "old" };
        var selections = new List<TextSelectionChangedEventArgs>();
        bool nested = false;
        editor.SelectionChanged += (_, args) => selections.Add(args);
        editor.TextChanged += (_, _) =>
        {
            if (nested) return;
            nested = true;
            editor.Select(2, 1);
            editor.ResetDocument("nested");
        };
        editor.Select(0, 1);
        selections.Clear();

        editor.Text = "outer";

        Assert.That(editor.Text, Is.EqualTo("nested"));
        Assert.That((editor.SelectionAnchor, editor.CaretIndex), Is.EqualTo((0, 0)));
        Assert.That(selections, Has.Count.EqualTo(3));
        Assert.That((selections[0].OldAnchor, selections[0].OldCaret, selections[0].NewAnchor, selections[0].NewCaret),
            Is.EqualTo((0, 0, 2, 3)));
        Assert.That((selections[1].OldAnchor, selections[1].OldCaret, selections[1].NewAnchor, selections[1].NewCaret),
            Is.EqualTo((2, 3, 0, 0)));
        Assert.That((selections[2].OldAnchor, selections[2].OldCaret, selections[2].NewAnchor, selections[2].NewCaret),
            Is.EqualTo((0, 1, 0, 0)));
    }

    [Test]
    public void DerivedControlCanOmitBaseSelectionEventWithoutLosingSelectionState()
    {
        var box = new SelectionEventOmittingTextBox { Text = "abc" };
        int changes = 0;
        box.SelectionChanged += (_, _) => changes++;

        box.Select(1, 1);

        Assert.That((box.SelectionAnchor, box.CaretIndex), Is.EqualTo((1, 2)));
        Assert.That(changes, Is.Zero);
    }

    [Test]
    public void TextChangedFailureKeepsItsExceptionAndDoesNotPublishASelectionEvent()
    {
        var editor = new TextEditor { Text = "before" };
        editor.Select(1, 2);
        int selectionChanges = 0;
        editor.TextChanged += (_, _) => throw new InvalidOperationException("subscriber failure");
        editor.SelectionChanged += (_, _) => selectionChanges++;

        Assert.That(() => editor.Text = "after", Throws.InvalidOperationException.With.Message.EqualTo("subscriber failure"));

        Assert.That(editor.Text, Is.EqualTo("after"));
        Assert.That((editor.SelectionAnchor, editor.CaretIndex), Is.EqualTo((0, 0)));
        Assert.That(selectionChanges, Is.Zero);
    }

    [Test]
    public void TextBoxShorteningPublishesTheCapturedSelectionAfterTextChanged()
    {
        var box = new TextBox { Text = "abcdef" };
        var order = new List<string>();
        TextSelectionChangedEventArgs? change = null;
        box.TextChanged += (_, _) => order.Add("text");
        box.SelectionChanged += (_, args) => { order.Add("selection"); change = args; };
        box.Select(2, 4);
        order.Clear();

        box.Text = "a";

        Assert.That((box.SelectionAnchor, box.CaretIndex), Is.EqualTo((1, 1)));
        Assert.That(order, Is.EqualTo(new[] { "text", "selection" }));
        Assert.That(change, Is.Not.Null);
        Assert.That((change!.OldAnchor, change.OldCaret, change.NewAnchor, change.NewCaret), Is.EqualTo((2, 6, 1, 1)));
    }

    [Test]
    public void SelectionSubscriberReentryKeepsEachEventPairIndependent()
    {
        var editor = new TextEditor { Text = "abcd" };
        var changes = new List<TextSelectionChangedEventArgs>();
        bool reentered = false;
        editor.SelectionChanged += (_, args) =>
        {
            changes.Add(args);
            if (reentered) return;
            reentered = true;
            editor.Select(2, 1);
        };

        editor.Select(0, 1);

        Assert.That((editor.SelectionAnchor, editor.CaretIndex), Is.EqualTo((2, 3)));
        Assert.That(changes, Has.Count.EqualTo(2));
        Assert.That((changes[0].OldAnchor, changes[0].OldCaret, changes[0].NewAnchor, changes[0].NewCaret),
            Is.EqualTo((0, 0, 0, 1)));
        Assert.That((changes[1].OldAnchor, changes[1].OldCaret, changes[1].NewAnchor, changes[1].NewCaret),
            Is.EqualTo((0, 1, 2, 3)));
    }

    private sealed class SelectionEventOmittingTextBox : TextBox
    {
        protected override void OnSelectionChanged(TextSelectionChangedEventArgs args) { }
    }
}
