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
    public void DelayedPasteIsIgnoredAfterOuterTabSwitchAndInnerHeaderCannotTakeFocus()
    {
        var root = new UiRoot();
        TextEditor oldEditor = Styled("old");
        var innerFirstPage = new UiElement();
        innerFirstPage.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        innerFirstPage.AddChild(oldEditor);
        var innerSecondPage = new UiElement();
        innerSecondPage.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var innerTabs = new TabView([("Inner A", innerFirstPage), ("Inner B", innerSecondPage)]);
        innerTabs.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(260));
        innerTabs.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(160));

        var outerFirstPage = new UiElement();
        outerFirstPage.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        outerFirstPage.AddChild(innerTabs);
        TextEditor activeEditor = Styled("active");
        var outerSecondPage = new UiElement();
        outerSecondPage.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        outerSecondPage.AddChild(activeEditor);
        var outerTabs = new TabView([("Outer A", outerFirstPage), ("Outer B", outerSecondPage)]);
        outerTabs.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(280));
        outerTabs.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(200));
        root.AddChild(outerTabs);

        TextContentMeasurer measure = (text, family, size, wrap, weight, identity, _, _) =>
            new TextContentMetrics(text.Length * 7, 7, 12);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: measure);
        coordinator.Update(new LogicalBounds(0, 0, 300, 220));
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(oldEditor), Is.True);

        Action<string?, string?>? complete = null;
        Assert.That(coordinator.ClipboardKeyPressed(EditorKey.Paste, callback => complete = callback, null), Is.True);
        Assert.That(complete, Is.Not.Null);

        outerTabs.SelectedIndex = 1;

        complete!("stale", null);
        Assert.That(oldEditor.Text, Is.EqualTo("old"));
        Assert.That(activeEditor.Text, Is.EqualTo("active"));

        Assert.That(innerTabs.TryGetSelectedHeaderFocusTarget(out Button? hiddenHeader), Is.True);
        Assert.That(coordinator.SetKeyboardTarget(hiddenHeader!), Is.False);
        Assert.That(coordinator.SetKeyboardTarget(activeEditor), Is.True);
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(activeEditor));

        activeEditor.Select(0, activeEditor.Text.Length);
        Action<string?, string?>? freshComplete = null;
        Assert.That(coordinator.ClipboardKeyPressed(EditorKey.Paste, callback => freshComplete = callback, null), Is.True);
        freshComplete!("current", null);
        Assert.That(activeEditor.Text, Is.EqualTo("current"));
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
            root.RemoveChild(editor);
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
    public void Clipboard_commands_without_an_editor_at_entry_refuse_before_acquiring_a_target()
    {
        var (editor, coordinator) = Editor("hello");
        using (coordinator)
        {
            coordinator.SetKeyboardFocus(true);
            editor.Select(1, 2);
            editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(121));
            string originalText = editor.Text;
            int originalSelectionStart = editor.SelectionStart;
            int originalSelectionLength = editor.SelectionLength;
            int readCalls = 0;

            Assert.That(coordinator.ClipboardKeyPressed(EditorKey.Paste,
                _ => readCalls++, null), Is.False);
            Assert.That(coordinator.EditorKeyPressed(EditorKey.Delete, shift: false, control: false), Is.False);

            Assert.That(readCalls, Is.Zero);
            Assert.That(coordinator.HasKeyboardFocus, Is.True);
            Assert.That(coordinator.TestingFocusedControl, Is.Null);
            Assert.That(editor.Text, Is.EqualTo(originalText));
            Assert.That(editor.SelectionStart, Is.EqualTo(originalSelectionStart));
            Assert.That(editor.SelectionLength, Is.EqualTo(originalSelectionLength));
        }
    }

    [Test]
    public void Focused_paste_does_not_apply_after_the_read_delegate_moves_focus()
    {
        var (editor, coordinator, other) = EditorAndPeer();
        using (coordinator)
        {
            editor.Select(1, 2);
            other.Select(1, 2);
            coordinator.SetKeyboardFocus(true);
            Assert.That(coordinator.SetKeyboardTarget(editor), Is.True);

            int editorChanges = 0;
            int otherChanges = 0;
            editor.TextChanged += (_, _) => editorChanges++;
            other.TextChanged += (_, _) => otherChanges++;
            int readCalls = 0;
            Action<string?, string?>? complete = null;

            Assert.That(coordinator.ClipboardKeyPressed(EditorKey.Paste, callback =>
            {
                readCalls++;
                complete = callback;
                Assert.That(coordinator.SetKeyboardTarget(other), Is.True);
            }, null), Is.True);
            Assert.That(readCalls, Is.EqualTo(1));
            Assert.That(complete, Is.Not.Null);
            complete!("XX", null);

            Assert.That(editor.Text, Is.EqualTo("hello"));
            Assert.That(editor.SelectionStart, Is.EqualTo(1));
            Assert.That(editor.SelectionLength, Is.EqualTo(2));
            Assert.That(other.Text, Is.EqualTo("peer"));
            Assert.That(other.SelectionStart, Is.EqualTo(1));
            Assert.That(other.SelectionLength, Is.EqualTo(2));
            Assert.That(editorChanges, Is.Zero);
            Assert.That(otherChanges, Is.Zero);
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(other));
        }
    }

    [Test]
    public void Focused_cut_does_not_delete_the_captured_selection_after_write_changes_selection()
    {
        var (editor, coordinator, other) = EditorAndPeer();
        using (coordinator)
        {
            editor.Select(1, 2);
            other.Select(1, 2);
            coordinator.SetKeyboardFocus(true);
            Assert.That(coordinator.SetKeyboardTarget(editor), Is.True);

            int editorChanges = 0;
            int otherChanges = 0;
            editor.TextChanged += (_, _) => editorChanges++;
            other.TextChanged += (_, _) => otherChanges++;
            int writeCalls = 0;
            string? written = null;

            Assert.That(coordinator.ClipboardKeyPressed(EditorKey.Cut, null, value =>
            {
                writeCalls++;
                written = value;
                editor.Select(3, 2);
                return null;
            }), Is.True);

            Assert.That(writeCalls, Is.EqualTo(1));
            Assert.That(written, Is.EqualTo("el"));
            Assert.That(editor.Text, Is.EqualTo("hello"));
            Assert.That(editor.SelectionStart, Is.EqualTo(3));
            Assert.That(editor.SelectionLength, Is.EqualTo(2));
            Assert.That(other.Text, Is.EqualTo("peer"));
            Assert.That(other.SelectionStart, Is.EqualTo(1));
            Assert.That(other.SelectionLength, Is.EqualTo(2));
            Assert.That(editorChanges, Is.Zero);
            Assert.That(otherChanges, Is.Zero);
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(editor));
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

    [Test]
    public void DelayedPasteIsIgnoredAfterComboBoxOwnerIsDetached()
    {
        using var root = new UiRoot();
        var combo = new ComboBox(["one", "two"], "hello");
        combo.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        combo.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(180));
        combo.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        root.AddChild(combo);
        using var coordinator = Coordinator(root);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.TryRequestFocus(combo.Editor, static () => true), Is.True);
        combo.Editor.Select(1, 2);

        Action<string?, string?>? complete = null;
        int requests = 0;
        Assert.That(coordinator.ClipboardKeyPressed(EditorKey.Paste, callback =>
        {
            requests++;
            complete = callback;
        }, null), Is.True);
        Assert.That(requests, Is.EqualTo(1));
        Assert.That(complete, Is.Not.Null);

        root.RemoveChild(combo);
        complete!("X", null);

        Assert.That(combo.Text, Is.EqualTo("hello"));
        Assert.That(combo.Editor.Text, Is.EqualTo("hello"));
        Assert.That(combo.Editor.SelectionStart, Is.EqualTo(1));
        Assert.That(combo.Editor.SelectionLength, Is.EqualTo(2));
    }

    [Test]
    public void ColourFieldPrivateEditorClipboardAdmissionRetiresAcrossDisableAndReenable()
    {
        using var root = new UiRoot();
        var field = new ColourField();
        field.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(180));
        field.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        field.Editor.Text = "hello";
        root.AddChild(field);
        using var coordinator = Coordinator(root);
        TextBox editor = field.Editor;
        Assert.That(coordinator.SetKeyboardTarget(editor), Is.True);
        coordinator.SetKeyboardFocus(true);
        editor.Select(1, 2);

        Action<string?, string?>? complete = null;
        int requests = 0;
        Assert.That(coordinator.ClipboardKeyPressed(EditorKey.Paste, callback =>
        {
            requests++;
            complete = callback;
        }, null), Is.True);
        Assert.That(requests, Is.EqualTo(1));
        Assert.That(complete, Is.Not.Null);

        field.IsEnabled = false;
        field.IsEnabled = true;
        complete!("X", null);
        Assert.That(requests, Is.EqualTo(1));
        Assert.That(field.Editor.Text, Is.EqualTo("hello"));
        Assert.That(editor.SelectionStart, Is.EqualTo(1));
        Assert.That(editor.SelectionLength, Is.EqualTo(2));

        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(editor), Is.True);
        editor.Select(1, 2);
        Action<string?, string?>? freshComplete = null;
        Assert.That(coordinator.ClipboardKeyPressed(EditorKey.Paste, callback => freshComplete = callback, null), Is.True);
        Assert.That(freshComplete, Is.Not.Null);
        freshComplete!("Y", null);
        Assert.That(editor.Text, Is.EqualTo("hYlo"));

        field.IsEnabled = false;
        int postDisableRequests = 0;
        Assert.That(coordinator.ClipboardKeyPressed(EditorKey.Paste, _ => postDisableRequests++, null), Is.False);
        Assert.That(postDisableRequests, Is.Zero);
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
        root.AddChild(editor);
        var coordinator = Coordinator(root);
        return (editor, coordinator);
    }

    private static (TextEditor Editor, ControlCoordinator Coordinator, TextEditor Other) EditorAndPeer()
    {
        var root = new UiRoot();
        TextEditor editor = Styled("hello"); TextEditor other = Styled("peer");
        root.AddChild(editor); root.AddChild(other);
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
        TextContentMeasurer measure = (text, family, size, wrap, weight, identity, _, _) => new TextContentMetrics(text.Length * 7, 7, 12);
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
        root.AddChild(box);
        TextContentMeasurer measure = (text, family, size, wrap, weight, identity, _, _) => new TextContentMetrics(text.Length * 7, 7, 12);
        var coordinator = new ControlCoordinator(root, () => { }, measureText: measure);
        coordinator.Update(new LogicalBounds(0, 0, 300, 80));
        return (box, coordinator);
    }
}
