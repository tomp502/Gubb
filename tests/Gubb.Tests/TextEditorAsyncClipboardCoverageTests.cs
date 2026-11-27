using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class TextEditorAsyncClipboardCoverageTests
{
    [Test]
    public void DelayedPasteReplacesTheSelectionCapturedAtAdmission()
    {
        var (editor, coordinator) = Editor("hello");
        using (coordinator)
        {
            editor.Select(1, 3);
            coordinator.SetKeyboardFocus(true); coordinator.SetKeyboardTarget(editor);
            Action<string?, string?> complete = StartPaste(coordinator, editor);
            complete("ipp", null);
            Assert.That(editor.Text, Is.EqualTo("hippo"));
            Assert.That(editor.SelectionStart, Is.EqualTo(4));
            Assert.That(editor.SelectionLength, Is.Zero);
        }
    }

    [Test]
    public void DelayedPasteIsIgnoredAfterSelectionChanges()
    {
        var (editor, coordinator) = Editor("hello");
        using (coordinator)
        {
            editor.Select(1, 2); coordinator.SetKeyboardFocus(true); coordinator.SetKeyboardTarget(editor);
            Action<string?, string?> complete = StartPaste(coordinator, editor);
            editor.Select(3, 2);
            complete("X", null);
            Assert.That(editor.Text, Is.EqualTo("hello"));
            Assert.That(editor.SelectionStart, Is.EqualTo(3));
            Assert.That(editor.SelectionLength, Is.EqualTo(2));
        }
    }

    [Test]
    public void DelayedPasteIsIgnoredAfterDocumentReplacement()
    {
        var (editor, coordinator) = Editor("before");
        using (coordinator)
        {
            editor.Select(0, 2); coordinator.SetKeyboardFocus(true); coordinator.SetKeyboardTarget(editor);
            Action<string?, string?> complete = StartPaste(coordinator, editor);
            editor.ResetDocument("after");
            complete("X", null);
            Assert.That(editor.Text, Is.EqualTo("after"));
        }
    }

    [Test]
    public void DelayedPasteIsIgnoredAfterKeyboardFocusMoves()
    {
        var (editor, coordinator, other) = EditorAndPeer();
        using (coordinator)
        {
            editor.Select(0, 1); coordinator.SetKeyboardFocus(true); coordinator.SetKeyboardTarget(editor);
            Action<string?, string?> complete = StartPaste(coordinator, editor);
            coordinator.SetKeyboardTarget(other);
            complete("X", null);
            Assert.That(editor.Text, Is.EqualTo("hello"));
        }
    }

    [Test]
    public void DelayedPasteIsIgnoredAfterEditorIsDetached()
    {
        var (editor, coordinator) = Editor("hello");
        using (coordinator)
        {
            editor.Select(0, 2); coordinator.SetKeyboardFocus(true); coordinator.SetKeyboardTarget(editor);
            Action<string?, string?> complete = StartPaste(coordinator, editor);
            UiRoot root = (UiRoot)editor.Parent!;
            root.Remove(editor);
            complete("X", null);
            Assert.That(editor.Text, Is.EqualTo("hello"));
        }
    }

    [Test]
    public void DelayedPasteFailureIsPublishedOnlyWhileAdmissionIsCurrent()
    {
        var (editor, coordinator) = Editor("hello");
        using (coordinator)
        {
            string? failure = null;
            editor.OperationFailed += (_, args) => failure = args.Message;
            editor.Select(0, 1); coordinator.SetKeyboardFocus(true); coordinator.SetKeyboardTarget(editor);
            Action<string?, string?> complete = StartPaste(coordinator, editor);
            complete(null, "clipboard unavailable");
            Assert.That(failure, Is.EqualTo("clipboard unavailable"));
            editor.Select(0, 1);
            Action<string?, string?> stale = StartPaste(coordinator, editor);
            editor.Select(1, 1);
            failure = null;
            stale(null, "late failure");
            Assert.That(failure, Is.Null);
        }
    }

    [Test]
    public void NewClipboardReadInvalidatesAnOlderCompletion()
    {
        var (editor, coordinator) = Editor("hello");
        using (coordinator)
        {
            editor.Select(0, 1); coordinator.SetKeyboardFocus(true); coordinator.SetKeyboardTarget(editor);
            Action<string?, string?> first = StartPaste(coordinator, editor);
            Action<string?, string?> second = StartPaste(coordinator, editor);
            first("A", null);
            Assert.That(editor.Text, Is.EqualTo("hello"));
            second("B", null);
            Assert.That(editor.Text, Is.EqualTo("Bello"));
        }
    }

    [Test]
    public void CutOnlyDeletesTheCapturedSelectionAfterSuccessfulWrite()
    {
        var (editor, coordinator) = Editor("hello");
        using (coordinator)
        {
            editor.Select(1, 2); coordinator.SetKeyboardFocus(true); coordinator.SetKeyboardTarget(editor);
            string? copied = null;
            Assert.That(coordinator.ClipboardKeyPressed(EditorKey.Cut, null, value => { copied = value; return null; }, editor), Is.True);
            Assert.That(copied, Is.EqualTo("el"));
            Assert.That(editor.Text, Is.EqualTo("hlo"));
        }
    }

    [Test]
    public void CutWriteFailureLeavesTextAndSelectionUntouched()
    {
        var (editor, coordinator) = Editor("hello");
        using (coordinator)
        {
            editor.Select(1, 2); coordinator.SetKeyboardFocus(true); coordinator.SetKeyboardTarget(editor);
            string? failure = null;
            editor.OperationFailed += (_, args) => failure = args.Message;
            coordinator.ClipboardKeyPressed(EditorKey.Cut, null, _ => "write denied", editor);
            Assert.That(editor.Text, Is.EqualTo("hello"));
            Assert.That(editor.SelectionLength, Is.EqualTo(2));
            Assert.That(failure, Is.EqualTo("write denied"));
        }
    }

    [Test]
    public void DelayedPasteRejectsInvalidTextAndKeepsSelection()
    {
        var (editor, coordinator) = Editor("hello");
        using (coordinator)
        {
            editor.Select(1, 2); coordinator.SetKeyboardFocus(true); coordinator.SetKeyboardTarget(editor);
            string? failure = null;
            editor.OperationFailed += (_, args) => failure = args.Message;
            Action<string?, string?> complete = StartPaste(coordinator, editor);
            complete("bad\uD800text", null);
            Assert.That(editor.Text, Is.EqualTo("hello"));
            Assert.That(editor.SelectionLength, Is.EqualTo(2));
            Assert.That(failure, Is.Not.Null);
        }
    }

    private static Action<string?, string?> StartPaste(ControlCoordinator coordinator, TextEditor editor)
    {
        Action<string?, string?>? complete = null;
        Assert.That(coordinator.ClipboardKeyPressed(EditorKey.Paste, callback => complete = callback, null, editor), Is.True);
        Assert.That(complete, Is.Not.Null);
        return complete!;
    }

    private static (TextEditor Editor, ControlCoordinator Coordinator) Editor(string text)
    {
        var root = new UiRoot();
        var editor = new TextEditor { Text = text, IsTabStop = true };
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(50));
        root.Add(editor);
        var coordinator = Coordinator(root);
        return (editor, coordinator);
    }

    private static (TextEditor Editor, ControlCoordinator Coordinator, TextEditor Other) EditorAndPeer()
    {
        var root = new UiRoot();
        TextEditor editor = Styled("hello"); TextEditor other = Styled("peer");
        root.Add(editor); root.Add(other);
        return (editor, Coordinator(root), other);
    }

    private static TextEditor Styled(string text)
    {
        var editor = new TextEditor { Text = text, IsTabStop = true };
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(50));
        return editor;
    }

    private static ControlCoordinator Coordinator(UiRoot root)
    {
        TextContentMeasurer measure = (text, family, size, wrap, weight, identity) => new TextContentMetrics(text.Length * 7, 7, 12);
        var coordinator = new ControlCoordinator(root, () => { }, measureText: measure);
        coordinator.Update(new LogicalBounds(0, 0, 300, 80));
        return coordinator;
    }
}

[TestFixture]
public sealed class RichTextDocumentCoverageTests
{
    [Test]
    public void LoadingSnapshotCopiesAndValidatesItsBoldRuns()
    {
        var sourceRuns = new List<(int Start, int Length)> { (0, 2) };
        var snapshot = new RichTextDocumentSnapshot("abcd", sourceRuns);
        sourceRuns[0] = (2, 2);
        TextEditor editor = TextEditor.CreateRichTextProof();
        editor.LoadRichTextDocument(snapshot);
        Assert.That(editor.Text, Is.EqualTo("abcd"));
        Assert.That(editor.RichTextBoldRuns, Is.EqualTo(new[] { (0, 2) }));
        Assert.That(() => editor.LoadRichTextDocument(new RichTextDocumentSnapshot("abcd", [(1, 2), (2, 1)])), Throws.ArgumentException);
        Assert.That(editor.RichTextBoldRuns, Is.EqualTo(new[] { (0, 2) }));
    }

    [Test]
    public void LoadingChangedDocumentRaisesOneTextChangeAndClearsPriorHistory()
    {
        TextEditor editor = TextEditor.CreateRichTextProof();
        editor.LoadRichTextDocument(new RichTextDocumentSnapshot("one", []));
        editor.Select(0, 3); editor.ToggleRichTextBold();
        int changes = 0; editor.TextChanged += (_, _) => changes++;
        editor.LoadRichTextDocument(new RichTextDocumentSnapshot("two", [(0, 3)]));
        Assert.That(changes, Is.EqualTo(1));
        Assert.That(editor.Text, Is.EqualTo("two"));
        Assert.That(editor.RichTextBoldRuns, Is.EqualTo(new[] { (0, 3) }));
        editor.HandleKey(EditorKey.Undo, false, false);
        Assert.That(editor.Text, Is.EqualTo("two"));
        Assert.That(editor.RichTextBoldRuns, Is.EqualTo(new[] { (0, 3) }));
    }

    [Test]
    public void LoadingEqualDocumentStillReplacesFormattingAndResetsSelection()
    {
        TextEditor editor = TextEditor.CreateRichTextProof();
        editor.LoadRichTextDocument(new RichTextDocumentSnapshot("abcd", [(0, 4)]));
        editor.Select(1, 2);
        int changes = 0; editor.TextChanged += (_, _) => changes++;
        editor.LoadRichTextDocument(new RichTextDocumentSnapshot("abcd", [(1, 2)]));
        Assert.That(changes, Is.Zero);
        Assert.That(editor.SelectionStart, Is.Zero);
        Assert.That(editor.SelectionLength, Is.Zero);
        Assert.That(editor.RichTextBoldRuns, Is.EqualTo(new[] { (1, 2) }));
    }

    [Test]
    public void BoldToggleAddsAndRemovesTheSelectedRangeAsUndoableStates()
    {
        TextEditor editor = TextEditor.CreateRichTextProof();
        editor.LoadRichTextDocument(new RichTextDocumentSnapshot("abcdef", [(0, 2), (4, 2)]));
        editor.Select(1, 4); editor.ToggleRichTextBold();
        Assert.That(editor.RichTextBoldRuns, Is.EqualTo(new[] { (0, 6) }));
        editor.HandleKey(EditorKey.Undo, false, false);
        Assert.That(editor.RichTextBoldRuns, Is.EqualTo(new[] { (0, 2), (4, 2) }));
        editor.HandleKey(EditorKey.Redo, false, false);
        Assert.That(editor.RichTextBoldRuns, Is.EqualTo(new[] { (0, 6) }));
        editor.ToggleRichTextBold();
        Assert.That(editor.RichTextBoldRuns, Is.EqualTo(new[] { (0, 1), (5, 1) }));
    }

    [Test]
    public void ReplacingRichTextRangeRebasesBoldRunsAndHistoryRestoresBoth()
    {
        TextEditor editor = TextEditor.CreateRichTextProof();
        editor.LoadRichTextDocument(new RichTextDocumentSnapshot("abcdef", [(1, 2), (4, 2)]));
        editor.Select(2, 2); editor.ReplaceSelection("XYZ");
        Assert.That(editor.Text, Is.EqualTo("abXYZef"));
        Assert.That(editor.RichTextBoldRuns, Is.EqualTo(new[] { (1, 1), (5, 2) }));
        editor.HandleKey(EditorKey.Undo, false, false);
        Assert.That(editor.Text, Is.EqualTo("abcdef"));
        Assert.That(editor.RichTextBoldRuns, Is.EqualTo(new[] { (1, 2), (4, 2) }));
        editor.HandleKey(EditorKey.Redo, false, false);
        Assert.That(editor.Text, Is.EqualTo("abXYZef"));
        Assert.That(editor.RichTextBoldRuns, Is.EqualTo(new[] { (1, 1), (5, 2) }));
    }
}

[TestFixture]
public sealed class TextBoxAsyncClipboardCoverageTests
{
    [Test]
    public void DelayedPasteNormalisesLineBreaksForSingleLineTextBox()
    {
        var (box, coordinator) = Create();
        using (coordinator)
        {
            box.Select(1, 2); coordinator.SetKeyboardFocus(true); coordinator.SetKeyboardTarget(box);
            Action<string?, string?>? complete = null;
            Assert.That(coordinator.ClipboardKeyPressed(EditorKey.Paste, callback => complete = callback, null), Is.True);
            complete!("X\r\nY", null);
            Assert.That(box.Text, Is.EqualTo("hXYlo"));
            Assert.That(box.SelectionLength, Is.Zero);
        }
    }

    [Test]
    public void DelayedPasteDoesNotApplyAfterTextBoxSelectionChanges()
    {
        var (box, coordinator) = Create();
        using (coordinator)
        {
            box.Select(0, 1); coordinator.SetKeyboardFocus(true); coordinator.SetKeyboardTarget(box);
            Action<string?, string?>? complete = null;
            Assert.That(coordinator.ClipboardKeyPressed(EditorKey.Paste, callback => complete = callback, null), Is.True);
            box.Select(3, 2);
            complete!("X", null);
            Assert.That(box.Text, Is.EqualTo("hello"));
            Assert.That(box.SelectionStart, Is.EqualTo(3));
            Assert.That(box.SelectionLength, Is.EqualTo(2));
        }
    }

    private static (TextBox Box, ControlCoordinator Coordinator) Create()
    {
        var root = new UiRoot();
        var box = new TextBox { Text = "hello", IsTabStop = true };
        box.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        box.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        box.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        root.Add(box);
        TextContentMeasurer measure = (text, family, size, wrap, weight, identity) => new TextContentMetrics(text.Length * 7, 7, 12);
        var coordinator = new ControlCoordinator(root, () => { }, measureText: measure);
        coordinator.Update(new LogicalBounds(0, 0, 300, 80));
        return (box, coordinator);
    }
}
