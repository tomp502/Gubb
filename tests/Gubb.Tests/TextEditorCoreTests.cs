using Gubb.Controls;
using Gubb.Drawing;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class TextEditorCoreTests
{
    [Test]
    public void TextChangedPublishesOnlyChangedDocumentsAndResetAlwaysMovesCaret()
    {
        var editor = new TextEditor();
        int changes = 0;
        editor.TextChanged += (_, _) => changes++;

        editor.Text = "first";
        editor.Select(1, 3);
        editor.Text = "first";
        Assert.That(changes, Is.EqualTo(1));
        Assert.That(editor.SelectionStart, Is.EqualTo(1));

        editor.ResetDocument("first");
        Assert.That(changes, Is.EqualTo(1));
        Assert.That(editor.SelectionStart, Is.Zero);
        Assert.That(editor.SelectionLength, Is.Zero);
        editor.ResetDocument("second");
        Assert.That(changes, Is.EqualTo(2));
        Assert.That(editor.Text, Is.EqualTo("second"));
    }

    [Test]
    public void ResetDocumentClearsTheEntireSharedHistoryEvenWhenTextMatches()
    {
        var history = new UndoHistory();
        var first = new TextEditor(history);
        var second = new TextEditor(history);
        first.Text = "one";
        first.Select(3, 0);
        first.InputCommittedText("!");
        second.Text = "two";
        second.Select(3, 0);
        second.InputCommittedText("!");
        Assert.That(history.CanUndo, Is.True);

        first.ResetDocument(first.Text);
        Assert.That(history.CanUndo, Is.False);
        Assert.That(history.CanRedo, Is.False);
        Assert.That(first.Text, Is.EqualTo("one!"));
        Assert.That(second.Text, Is.EqualTo("two!"));
    }

    [Test]
    public void TextAndResetRejectMalformedUtf16WithoutPublishing()
    {
        var editor = new TextEditor { Text = "valid" };
        int changes = 0;
        editor.TextChanged += (_, _) => changes++;

        Assert.That(() => editor.Text = "\uD800", Throws.ArgumentException);
        Assert.That(() => editor.ResetDocument("\uDC00"), Throws.ArgumentException);
        Assert.That(editor.Text, Is.EqualTo("valid"));
        Assert.That(changes, Is.Zero);
    }

    [Test]
    public void ProgrammaticSelectionReplacementIgnoresReadOnlyAndLengthLimit()
    {
        var editor = new TextEditor { Text = "abc", MaxLength = 1, IsReadOnly = true };
        editor.Select(1, 1);
        editor.ReplaceSelection("long");

        Assert.That(editor.Text, Is.EqualTo("alongc"));
        Assert.That(editor.SelectionStart, Is.EqualTo(5));
        Assert.That(editor.SelectionLength, Is.Zero);
    }

    [Test]
    public void UserInputHonoursReadOnlyAndMaxLengthAtTextElementBoundaries()
    {
        var editor = new TextEditor { MaxLength = 3 };
        Assert.That(editor.InputCommittedText("A\U0001F600e\u0301"), Is.True);
        Assert.That(editor.Text, Is.EqualTo("A\U0001F600"));
        editor.IsReadOnly = true;
        Assert.That(editor.InputCommittedText("x"), Is.False);
        Assert.That(editor.HandleKey(EditorKey.Backspace, false, false), Is.True);
        Assert.That(editor.Text, Is.EqualTo("A\U0001F600"));
    }

    [Test]
    public void InputReportsMalformedTextAndDoesNotChangeDocument()
    {
        var editor = new TextEditor();
        string? failure = null;
        editor.OperationFailed += (_, e) => failure = e.Message;

        Assert.That(editor.InputCommittedText("\uD800"), Is.False);
        Assert.That(editor.Text, Is.Empty);
        Assert.That(failure, Does.Contain("well-formed UTF-16"));
        Assert.That(editor.InputCommittedText("line\nfeed"), Is.False);
        Assert.That(editor.Text, Is.Empty);
    }

    [Test]
    public void LeftAndRightMoveByTextElementsAndShiftExtendsFromAnchor()
    {
        var editor = new TextEditor { Text = "A\U0001F600B" };
        editor.Select(3, 0);
        editor.HandleKey(EditorKey.Left, false, false);
        Assert.That(editor.SelectionStart, Is.EqualTo(1));
        editor.HandleKey(EditorKey.Left, true, false);
        Assert.That(editor.SelectionStart, Is.Zero);
        Assert.That(editor.SelectionLength, Is.EqualTo(1));
        editor.HandleKey(EditorKey.Right, false, false);
        Assert.That(editor.SelectionStart, Is.EqualTo(1));
        Assert.That(editor.SelectionLength, Is.Zero);
    }

    [Test]
    public void ControlArrowAndControlBackspaceUseWordBoundaries()
    {
        var editor = new TextEditor { Text = "one two!" };
        editor.Select(0, 0);
        editor.HandleKey(EditorKey.Right, false, true);
        Assert.That(editor.SelectionStart, Is.EqualTo(4));
        editor.HandleKey(EditorKey.Backspace, false, true);
        Assert.That(editor.Text, Is.EqualTo("two!"));
        Assert.That(editor.SelectionStart, Is.Zero);
    }

    [Test]
    public void SelectAllAndDeleteCreateUndoableEdits()
    {
        var editor = new TextEditor { Text = "remove" };
        editor.HandleKey(EditorKey.SelectAll, false, false);
        editor.HandleKey(EditorKey.Delete, false, false);
        Assert.That(editor.Text, Is.Empty);
        editor.HandleKey(EditorKey.Undo, false, false);
        Assert.That(editor.Text, Is.EqualTo("remove"));
        Assert.That(editor.SelectionLength, Is.EqualTo(6));
        editor.HandleKey(EditorKey.Redo, false, false);
        Assert.That(editor.Text, Is.Empty);
    }

    [Test]
    public void ClipboardCallbacksCopyCutAndPasteSelectedTextInMemory()
    {
        var editor = new TextEditor { Text = "alpha beta" };
        editor.Select(0, 5);
        string? clipboard = null;
        editor.HandleKey(EditorKey.Copy, false, false, writeClipboard: value => clipboard = value);
        Assert.That(clipboard, Is.EqualTo("alpha"));
        editor.HandleKey(EditorKey.Cut, false, false, writeClipboard: value => clipboard = value);
        Assert.That(editor.Text, Is.EqualTo(" beta"));
        editor.Select(0, 0);
        editor.HandleKey(EditorKey.Paste, false, false, readClipboard: () => clipboard);
        Assert.That(editor.Text, Is.EqualTo("alpha beta"));
    }

    [Test]
    public void ClipboardFailuresAreReportedAndLeaveSelectionUntouched()
    {
        var editor = new TextEditor { Text = "keep" };
        editor.Select(0, 4);
        string? message = null;
        editor.OperationFailed += (_, e) => message = e.Message;
        editor.HandleKey(EditorKey.Copy, false, false);
        Assert.That(message, Does.Contain("Clipboard access is not available"));
        Assert.That(editor.Text, Is.EqualTo("keep"));
        Assert.That(editor.SelectionLength, Is.EqualTo(4));
        editor.HandleKey(EditorKey.Cut, false, false, writeClipboard: _ => throw new InvalidOperationException("offline"));
        Assert.That(message, Does.Contain("offline"));
        Assert.That(editor.Text, Is.EqualTo("keep"));
    }

    [Test]
    public void UndoHistoryPublishesTextAndHistoryChangesInOrder()
    {
        var history = new UndoHistory();
        var editor = new TextEditor(history) { Text = "a" };
        editor.Select(1, 0);
        var events = new List<string>();
        editor.TextChanged += (_, _) => events.Add("text:" + editor.Text);
        history.Changed += (_, _) => events.Add("history:" + editor.Text);

        editor.InputCommittedText("b");
        history.Undo();
        history.Redo();

        Assert.That(events, Is.EqualTo(new[] { "text:ab", "history:ab", "text:a", "history:a", "text:ab", "history:ab" }));
    }

    [Test]
    public void ReplacingAfterUndoDropsRedoBranch()
    {
        var editor = new TextEditor { Text = "x" };
        editor.Select(1, 0);
        editor.InputCommittedText("a");
        editor.HandleKey(EditorKey.Undo, false, false);
        editor.InputCommittedText("b");
        editor.HandleKey(EditorKey.Redo, false, false);
        Assert.That(editor.Text, Is.EqualTo("xb"));
    }

    [Test]
    public void ReadOnlyBlocksHistoryCommandsButProgrammaticDocumentAssignmentClearsHistory()
    {
        var editor = new TextEditor { Text = "a" };
        editor.Select(1, 0);
        editor.InputCommittedText("b");
        editor.IsReadOnly = true;
        editor.HandleKey(EditorKey.Undo, false, false);
        Assert.That(editor.Text, Is.EqualTo("ab"));
        editor.Text = "replacement";
        Assert.That(editor.Text, Is.EqualTo("replacement"));
        Assert.That(editor.HandleKey(EditorKey.Redo, false, false), Is.True);
        Assert.That(editor.Text, Is.EqualTo("replacement"));
    }

    [Test]
    public void TextBoxApplicationReplacementIsUndoableAndSeparateFromUserLengthLimit()
    {
        var textBox = new TextBox { Text = "abc", MaxLength = 2, IsReadOnly = true };
        textBox.Select(1, 1);
        textBox.ReplaceSelection("long");
        Assert.That(textBox.Text, Is.EqualTo("alongc"));
        Assert.That(textBox.InputCommittedText("x"), Is.False);

        textBox.IsReadOnly = false;
        textBox.HandleKey(EditorKey.Undo, false, false);
        Assert.That(textBox.Text, Is.EqualTo("abc"));
        textBox.HandleKey(EditorKey.Redo, false, false);
        Assert.That(textBox.Text, Is.EqualTo("alongc"));
    }

    [Test]
    public void TextChangedHandlerCanResetDocumentDuringSynchronousPublication()
    {
        var editor = new TextEditor { Text = "before" };
        var observed = new List<string>();
        editor.TextChanged += (_, _) =>
        {
            observed.Add(editor.Text);
            if (editor.Text == "outer") editor.ResetDocument("inner");
        };

        editor.Text = "outer";
        Assert.That(observed, Is.EqualTo(new[] { "outer", "inner" }));
        Assert.That(editor.Text, Is.EqualTo("inner"));
    }

    [Test]
    public void Throwing_text_changed_subscriber_keeps_committed_edit_in_undo_history()
    {
        var history = new UndoHistory();
        var editor = new TextEditor(history) { Text = "before" };
        editor.Select(editor.Text.Length, 0);
        EventHandler throwingSubscriber = (_, _) => throw new ApplicationException("subscriber failed");
        editor.TextChanged += throwingSubscriber;
        int historyChanges = 0;
        history.Changed += (_, _) => historyChanges++;

        Assert.Throws<ApplicationException>(() => editor.InputCommittedText("!"));

        Assert.That(editor.Text, Is.EqualTo("before!"));
        Assert.That(history.CanUndo, Is.True);
        Assert.That(historyChanges, Is.EqualTo(1));
        editor.TextChanged -= throwingSubscriber;
        history.Undo();
        Assert.That(editor.Text, Is.EqualTo("before"));
        Assert.That(history.CanRedo, Is.True);
    }

    [Test]
    public void Throwing_text_changed_subscriber_suppresses_obsolete_outer_history_after_nested_successor_edit()
    {
        var history = new UndoHistory();
        var editor = new TextEditor(history) { Text = "before" };
        editor.Select(editor.Text.Length, 0);
        var events = new List<string>();
        bool nestedEditStarted = false;
        EventHandler subscriber = (_, _) =>
        {
            events.Add("text:" + editor.Text);
            if (nestedEditStarted || editor.Text != "before!") return;
            nestedEditStarted = true;
            Assert.That(editor.InputCommittedText("?"), Is.True);
            throw new ApplicationException("outer subscriber failed");
        };
        editor.TextChanged += subscriber;
        history.Changed += (_, _) => events.Add("history:" + editor.Text);

        ApplicationException error = Assert.Throws<ApplicationException>(() => editor.InputCommittedText("!"))!;

        Assert.That(error.Message, Is.EqualTo("outer subscriber failed"));
        Assert.That(editor.Text, Is.EqualTo("before!?"));
        Assert.That(history.CanUndo, Is.True);
        Assert.That(history.CanRedo, Is.False);
        Assert.That(events, Is.EqualTo(new[] { "text:before!", "text:before!?", "history:before!?" }));

        editor.TextChanged -= subscriber;
        history.Undo();
        Assert.That(editor.Text, Is.EqualTo("before"));
        history.Redo();
        Assert.That(editor.Text, Is.EqualTo("before!?"));
        Assert.That(events, Is.EqualTo(new[]
        {
            "text:before!", "text:before!?", "history:before!?", "history:before", "history:before!?"
        }));
    }

    [Test]
    public void GeometryDrivenVerticalMovementRetainsPreferredColumn()
    {
        var editor = new TextEditor { Text = "abcd\nxy\n1234" };
        editor.SetGeometry(Geometry(([0, 1, 2, 3, 4], [0, 10, 20, 30, 40], 40),
            ([5, 6, 7], [0, 10, 20], 20), ([8, 9, 10, 11, 12], [0, 10, 20, 30, 40], 40)),
            new LogicalBounds(0, 0, 100, 100), 100);
        editor.Select(12, 0);
        editor.HandleKey(EditorKey.Up, false, false);
        Assert.That(editor.SelectionStart, Is.EqualTo(7));
        editor.HandleKey(EditorKey.Down, false, false);
        Assert.That(editor.SelectionStart, Is.EqualTo(12));
    }

    [Test]
    public void GeometryClampsScrollOffsetsAndWrapDisablesHorizontalScroll()
    {
        var editor = new TextEditor { Text = "long line\nsecond line", ShowVerticalScrollBar = true, ShowHorizontalScrollBar = true };
        var bounds = new LogicalBounds(0, 0, 30, 25);
        editor.SetGeometry(Geometry(([0, 4, 9], [0, 20, 45], 45), ([10, 16, 21], [0, 30, 60], 60)), bounds, 30);
        editor.SetHorizontalScrollOffset(1000);
        editor.SetVerticalScrollOffset(1000);
        Assert.That(editor.AccessibilityHorizontalScroll, Is.EqualTo(60 - editor.TextViewportWidth(bounds)));
        Assert.That(editor.AccessibilityVerticalScroll, Is.EqualTo(20 - editor.TextViewportHeight(bounds)));
        editor.WordWrap = true;
        editor.SetHorizontalScrollOffset(10);
        Assert.That(editor.AccessibilityHorizontalScroll, Is.Zero);
    }

    [Test]
    public void MarkGeometryDirtyClearsCachedLayoutAndResetsHorizontalOffset()
    {
        var editor = new TextEditor { Text = "long" };
        editor.SetGeometry(Geometry(([0, 1, 2, 3, 4], [0, 10, 20, 30, 40], 40)), new LogicalBounds(0, 0, 10, 10), 10);
        editor.SetHorizontalScrollOffset(5);
        Assert.That(editor.NeedsGeometry, Is.False);
        editor.MarkGeometryDirty();
        Assert.That(editor.NeedsGeometry, Is.True);
        Assert.That(editor.NeedsGeometryFor(14, 10), Is.True);
        Assert.That(editor.AccessibilityHorizontalScroll, Is.Zero);
    }

    private static TextEditorGeometry Geometry(params (int[] Boundaries, double[] Positions, double Width)[] rows)
    {
        var lines = rows.Select((row, index) => new TextEditorLineGeometry(
            row.Boundaries[0], row.Boundaries[^1], row.Boundaries[^1] + (index < rows.Length - 1 ? 1 : 0),
            12, row.Width, row.Boundaries, row.Positions, Array.Empty<PreparedGlyph>())).ToArray();
        return new TextEditorGeometry(14, 10, 10, lines);
    }
}
