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
        second.Text = "two";
        first.Select(3, 0);
        first.InputCommittedText("!");
        second.Select(3, 0);
        second.InputCommittedText("!");
        Assert.That(first.Text, Is.EqualTo("one!"));
        Assert.That(second.Text, Is.EqualTo("two!"));
        Assert.That(history.CanUndo, Is.True);
        Assert.That(history.CanRedo, Is.False);

        Assert.That(second.HandleKey(EditorKey.Undo, false, false), Is.True);
        Assert.That(first.Text, Is.EqualTo("one!"));
        Assert.That(second.Text, Is.EqualTo("two"));
        Assert.That(history.CanUndo, Is.True);
        Assert.That(history.CanRedo, Is.True);

        first.ResetDocument(first.Text);
        Assert.That(history.CanUndo, Is.False);
        Assert.That(history.CanRedo, Is.False);
        Assert.That(first.Text, Is.EqualTo("one!"));
        Assert.That(second.Text, Is.EqualTo("two"));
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
    public void DisposingOneEditorKeepsTheOtherEditorsSharedUndoHistory()
    {
        var history = new UndoHistory();
        using var first = new TextEditor(history) { Text = "first" };
        var second = new TextEditor(history) { Text = "second" };
        int historyChanges = 0;
        history.Changed += (_, _) => historyChanges++;

        first.Select(first.Text.Length, 0);
        Assert.That(first.InputCommittedText("!"), Is.True);
        Assert.That(first.Text, Is.EqualTo("first!"));
        Assert.That(historyChanges, Is.EqualTo(1));

        second.Dispose();

        Assert.That(history.CanUndo, Is.True, "Closing the other editor must not clear the shared history.");
        Assert.That(historyChanges, Is.EqualTo(1), "Closing the other editor must not publish a history clear.");
        Assert.That(first.HandleKey(EditorKey.Undo, shift: false, control: false), Is.True);
        Assert.That(first.Text, Is.EqualTo("first"));
        Assert.That(history.CanRedo, Is.True);
        Assert.That(first.HandleKey(EditorKey.Redo, shift: false, control: false), Is.True);
        Assert.That(first.Text, Is.EqualTo("first!"));
        Assert.That(history.CanRedo, Is.False);
        Assert.That(historyChanges, Is.EqualTo(3), "Only the edit, undo and redo publish history changes.");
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
        editor.IsReadOnly = false;
        Assert.That(editor.HandleKey(EditorKey.Undo, false, false), Is.True);
        Assert.That(editor.Text, Is.EqualTo("replacement"));
        Assert.That(editor.HandleKey(EditorKey.Redo, false, false), Is.True);
        Assert.That(editor.Text, Is.EqualTo("replacement"));
    }

    [Test]
    public void SharedHistoryKeyboardUndoStaysAtReadOnlyHeadUntilDestinationIsWritable()
    {
        var history = new UndoHistory();
        var first = new TextEditor(history) { Text = "a" };
        var second = new TextEditor(history) { Text = "b" };
        first.Select(1, 0);
        first.InputCommittedText("1");
        second.Select(1, 0);
        second.InputCommittedText("2");
        first.Select(0, 1);
        second.Select(0, 1);
        second.IsReadOnly = true;

        var events = new List<string>();
        first.TextChanged += (_, _) => events.Add("first:" + first.Text);
        second.TextChanged += (_, _) => events.Add("second:" + second.Text);
        history.Changed += (_, _) => events.Add("history:" + first.Text + "/" + second.Text);

        Assert.That(first.HandleKey(EditorKey.Undo, false, false), Is.True);
        Assert.That(first.Text, Is.EqualTo("a1"));
        Assert.That(second.Text, Is.EqualTo("b2"));
        Assert.That((first.SelectionStart, first.SelectionLength), Is.EqualTo((0, 1)));
        Assert.That((second.SelectionStart, second.SelectionLength), Is.EqualTo((0, 1)));
        Assert.That(history.CanUndo, Is.True);
        Assert.That(history.CanRedo, Is.False);
        Assert.That(events, Is.Empty);

        second.IsReadOnly = false;
        first.HandleKey(EditorKey.Undo, false, false);
        Assert.That(second.Text, Is.EqualTo("b"));
        Assert.That((second.SelectionStart, second.SelectionLength), Is.EqualTo((1, 0)));
        Assert.That(history.CanUndo, Is.True);
        Assert.That(history.CanRedo, Is.True);
        Assert.That(events, Is.EqualTo(new[] { "second:b", "history:a1/b" }));

        first.HandleKey(EditorKey.Undo, false, false);
        Assert.That(first.Text, Is.EqualTo("a"));
        Assert.That(history.CanUndo, Is.False);
        Assert.That(events, Is.EqualTo(new[] { "second:b", "history:a1/b", "first:a", "history:a/b" }));
    }

    [Test]
    public void SharedHistoryKeyboardRedoStaysAtReadOnlyHeadUntilDestinationIsWritable()
    {
        var history = new UndoHistory();
        var first = new TextEditor(history) { Text = "a" };
        var second = new TextEditor(history) { Text = "b" };
        second.Select(1, 0);
        second.InputCommittedText("2");
        first.Select(1, 0);
        first.InputCommittedText("1");
        history.Undo();
        history.Undo();
        first.Select(0, 1);
        second.Select(0, 1);
        second.IsReadOnly = true;

        var events = new List<string>();
        first.TextChanged += (_, _) => events.Add("first:" + first.Text);
        second.TextChanged += (_, _) => events.Add("second:" + second.Text);
        history.Changed += (_, _) => events.Add("history:" + first.Text + "/" + second.Text);

        Assert.That(first.HandleKey(EditorKey.Redo, false, false), Is.True);
        Assert.That(first.Text, Is.EqualTo("a"));
        Assert.That(second.Text, Is.EqualTo("b"));
        Assert.That((first.SelectionStart, first.SelectionLength), Is.EqualTo((0, 1)));
        Assert.That((second.SelectionStart, second.SelectionLength), Is.EqualTo((0, 1)));
        Assert.That(history.CanUndo, Is.False);
        Assert.That(history.CanRedo, Is.True);
        Assert.That(events, Is.Empty);

        second.IsReadOnly = false;
        first.HandleKey(EditorKey.Redo, false, false);
        Assert.That(second.Text, Is.EqualTo("b2"));
        Assert.That((second.SelectionStart, second.SelectionLength), Is.EqualTo((2, 0)));
        Assert.That(history.CanUndo, Is.True);
        Assert.That(history.CanRedo, Is.True);
        Assert.That(events, Is.EqualTo(new[] { "second:b2", "history:a/b2" }));

        first.HandleKey(EditorKey.Redo, false, false);
        Assert.That(first.Text, Is.EqualTo("a1"));
        Assert.That(history.CanRedo, Is.False);
        Assert.That(events, Is.EqualTo(new[] { "second:b2", "history:a/b2", "first:a1", "history:a1/b2" }));
    }

    [Test]
    public void PublicHistoryUndoAndRedoStillReplayToAReadOnlySharedDestination()
    {
        var history = new UndoHistory();
        var first = new TextEditor(history) { Text = "a" };
        var second = new TextEditor(history) { Text = "b" };
        second.Select(1, 0);
        second.InputCommittedText("2");
        second.IsReadOnly = true;

        history.Undo();

        Assert.That(second.Text, Is.EqualTo("b"));
        Assert.That(history.CanRedo, Is.True);

        history.Redo();

        Assert.That(second.Text, Is.EqualTo("b2"));
        Assert.That(history.CanUndo, Is.True);
    }

    [Test]
    public void ComboBoxGroupedTypingUndoRedoPreservesSelectionRevisionsAndEventOrder()
    {
        var combo = new ComboBox(["cat"], "cat");
        TextBox editor = combo.Editor;
        editor.Select(1, 1);
        var events = new List<string>();
        editor.TextChanged += (_, _) => events.Add("text:" + combo.Text);
        combo.ValueChanged += (_, change) => events.Add("value:" + change.OldText + "->" + change.NewText);

        Assert.That(editor.InputCommittedText("X"), Is.True);
        long groupedTextRevision = editor.TextRevision;
        long groupedInputRevision = editor.InputRevision;
        Assert.That(editor.InputCommittedText("Y"), Is.True);
        Assert.That(editor.InputCommittedText("Z"), Is.True);
        Assert.That(combo.Text, Is.EqualTo("cXYZt"));
        Assert.That((editor.SelectionStart, editor.SelectionLength), Is.EqualTo((4, 0)));
        Assert.That(editor.TextRevision - groupedTextRevision, Is.EqualTo(2));
        Assert.That(editor.InputRevision - groupedInputRevision, Is.EqualTo(2));

        long beforeUndoTextRevision = editor.TextRevision;
        long beforeUndoInputRevision = editor.InputRevision;
        Assert.That(editor.HandleKey(EditorKey.Undo, false, false), Is.True);
        Assert.That(combo.Text, Is.EqualTo("cXt"));
        Assert.That((editor.SelectionStart, editor.SelectionLength), Is.EqualTo((2, 0)));
        Assert.That(editor.TextRevision - beforeUndoTextRevision, Is.EqualTo(2));
        Assert.That(editor.InputRevision - beforeUndoInputRevision, Is.EqualTo(1));

        long beforeRedoTextRevision = editor.TextRevision;
        long beforeRedoInputRevision = editor.InputRevision;
        Assert.That(editor.HandleKey(EditorKey.Redo, false, false), Is.True);
        Assert.That(combo.Text, Is.EqualTo("cXYZt"));
        Assert.That((editor.SelectionStart, editor.SelectionLength), Is.EqualTo((4, 0)));
        Assert.That(editor.TextRevision - beforeRedoTextRevision, Is.EqualTo(2));
        Assert.That(editor.InputRevision - beforeRedoInputRevision, Is.EqualTo(1));
        Assert.That(events, Is.EqualTo(new[]
        {
            "text:cXt", "value:cat->cXt",
            "text:cXYt", "value:cXt->cXYt",
            "text:cXYZt", "value:cXYt->cXYZt",
            "text:cXt", "value:cXYZt->cXt",
            "text:cXYZt", "value:cXt->cXYZt"
        }));
    }

    [Test]
    public void TextEditorGroupedHistoryAdvancesTextRevisionOncePerChangedReplay()
    {
        var history = new UndoHistory();
        var editor = new TextEditor(history) { Text = "a" };
        editor.Select(1, 0);
        Assert.That(editor.InputCommittedText("b"), Is.True);
        long groupedTextRevision = editor.TextRevision;
        long groupedInputRevision = editor.InputRevision;
        Assert.That(editor.InputCommittedText("c"), Is.True);
        Assert.That(editor.Text, Is.EqualTo("abc"));
        Assert.That(editor.TextRevision - groupedTextRevision, Is.EqualTo(1));
        Assert.That(editor.InputRevision - groupedInputRevision, Is.EqualTo(1));

        long beforeUndoTextRevision = editor.TextRevision;
        long beforeUndoInputRevision = editor.InputRevision;
        history.Undo();
        Assert.That(editor.Text, Is.EqualTo("a"));
        Assert.That(editor.TextRevision - beforeUndoTextRevision, Is.EqualTo(1));
        Assert.That(editor.InputRevision - beforeUndoInputRevision, Is.EqualTo(1));

        long beforeRedoTextRevision = editor.TextRevision;
        long beforeRedoInputRevision = editor.InputRevision;
        history.Redo();
        Assert.That(editor.Text, Is.EqualTo("abc"));
        Assert.That(editor.TextRevision - beforeRedoTextRevision, Is.EqualTo(1));
        Assert.That(editor.InputRevision - beforeRedoInputRevision, Is.EqualTo(1));
    }

    [Test]
    public void ComboBoxTextChangedReentryRetiresTheSupersededValueNotification()
    {
        var combo = new ComboBox([], "");
        TextBox editor = combo.Editor;
        var changes = new List<string>();
        bool replaced = false;
        editor.TextChanged += (_, _) =>
        {
            if (replaced || combo.Text != "proposed") return;
            replaced = true;
            combo.Text = "callback";
        };
        combo.ValueChanged += (_, change) => changes.Add(change.OldText + "->" + change.NewText);

        Assert.That(editor.InputCommittedText("proposed"), Is.True);

        Assert.That(combo.Text, Is.EqualTo("callback"));
        Assert.That(changes, Is.EqualTo(new[] { "proposed->callback" }));
    }

    [Test]
    public void PasswordTextBoxHistoryRefreshesItsDisplayedMaskAfterUndoAndRedo()
    {
        var textBox = new TextBox { IsPassword = true, Text = "ab" };
        textBox.Select(2, 0);
        Assert.That(textBox.InputCommittedText("c"), Is.True);
        Assert.That(textBox.DisplayText, Is.EqualTo("***"));

        textBox.HandleKey(EditorKey.Undo, false, false);
        Assert.That(textBox.Text, Is.EqualTo("ab"));
        Assert.That(textBox.DisplayText, Is.EqualTo("**"));

        textBox.HandleKey(EditorKey.Redo, false, false);
        Assert.That(textBox.Text, Is.EqualTo("abc"));
        Assert.That(textBox.DisplayText, Is.EqualTo("***"));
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
