using Gubb.Controls;
using Gubb.Drawing;
using Gubb.FrameworkOperations;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.TextLayout;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class FrameworkEditorEditBenchmark
{
    private const int DocumentCopies = 256;
    private const double ViewportWidth = 360;
    private const double WrappedViewportWidth = 100;
    private const double ViewportHeight = 84;
    private const int FontSize = 13;
    private const string SampleLine = "public class EditorFixture { public int value = 42; // representative source line\n";
    private static readonly string Document = string.Concat(Enumerable.Repeat(SampleLine, DocumentCopies));
    private static readonly int DocumentLineCount = Document.Count(character => character == '\n') + 1;
    private static readonly int EditIndex = FindMiddlePublicToken(Document);
    private static readonly int EditLogicalLine = Document[..EditIndex].Count(character => character == '\n');
    private static readonly string EditedDocument = Document.Remove(EditIndex + 1, 1).Insert(EditIndex + 1, "x");

    internal static IReadOnlyList<FrameworkWorkloadOperation> RunEditorWorkload(int count, int warmup, int repeats)
    {
        using var preparation = TextPreparationTests.CreateSyntheticShaperPreparation();
        var results = new List<FrameworkWorkloadOperation>(5);
        results.Add(RunEdit("editor-edit-highlighted", "Replace one character in a long unwrapped document with C# highlighting enabled; highlighting refresh is synchronous inside TextEditor.ReplaceSelection. Text preparation uses the deterministic SyntheticShaper test provider.",
            TextEditorHighlighting.GetBuiltIn(TextEditorLanguage.CSharp, TextEditorHighlightingPalette.Light),
            preparation, count, warmup, repeats, expectHighlighting: true));
        results.Add(RunEdit("editor-edit-plain", "Replace the same character in the same long unwrapped document with highlighting disabled. Text preparation uses the deterministic SyntheticShaper test provider.",
            null, preparation, count, warmup, repeats, expectHighlighting: false));
        results.Add(RunCaretMotion(preparation, count, warmup, repeats));
        results.Add(RunCoordinatorUpdate(preparation, count, warmup, repeats));
        results.Add(RunCoordinatorCapture(preparation, count, warmup, repeats));
        return results;
    }

    internal static IReadOnlyList<FrameworkWorkloadOperation> RunWrappedEditorWorkload(int count, int warmup, int repeats)
    {
        using var preparation = TextPreparationTests.CreateSyntheticShaperPreparation();
        return
        [
            RunCoordinatorCapture(preparation, count, warmup, repeats),
            RunCoordinatorCapture(preparation, count, warmup, repeats, wordWrap: true)
        ];
    }

    private static FrameworkWorkloadOperation RunEdit(string name, string description,
        TextEditorHighlighting? highlighting, TextPreparation preparation, int count, int warmup, int repeats,
        bool expectHighlighting)
    {
        (ControlCoordinator coordinator, TextEditor editor, UndoHistory history) = CreateEditor(highlighting, preparation);
        using (coordinator)
        {
            int caret = 0;
            IReadOnlyList<BatchResult> batches = FrameworkControlCaptureBenchmark.RunOperationBatches(
                count, warmup, repeats,
                _ =>
                {
                    editor.ResetDocument(Document);
                    editor.Select(EditIndex + 1, 1);
                    caret = EditIndex;
                },
                _ => editor.ReplaceSelection("x"),
                iteration =>
                {
                    if (!string.Equals(editor.Text, EditedDocument, StringComparison.Ordinal) ||
                        editor.CaretIndex != EditIndex + 2 || editor.SelectionLength != 0)
                        throw new InvalidOperationException("The editor did not apply the middle-character replacement and collapse the selection.");

                    TextEditorDrawing drawing = (TextEditorDrawing)editor.CaptureDrawing(
                        new ControlDrawingCaptureContext(HasFocus: true));
                    if (expectHighlighting)
                    {
                        if (drawing.HighlightingSnapshot is not { } snapshot ||
                            !snapshot.TryGetForeground(0, out _) || snapshot.TryGetForeground(EditIndex, out _))
                            throw new InvalidOperationException("The C# highlighting snapshot did not retain an unaffected keyword and remove the edited keyword range.");
                    }
                    else if (drawing.HighlightingSnapshot is not null)
                    {
                        throw new InvalidOperationException("The plain editor unexpectedly captured a highlighting snapshot.");
                    }
                    caret = editor.CaretIndex;
                    history.Undo();
                    if (!string.Equals(editor.Text, Document, StringComparison.Ordinal))
                        throw new InvalidOperationException("Undo did not restore the original editor document.");
                    editor.ResetDocument(Document);
                    if (history.CanUndo || editor.CaretIndex != 0)
                        throw new InvalidOperationException("ResetDocument did not clear the edit history and reset the caret.");
                },
                () => $"textLength={editor.Text.Length};caret={caret};highlighting={(expectHighlighting ? "enabled" : "disabled")}");

            return new FrameworkWorkloadOperation(name, description, batches);
        }
    }

    private static FrameworkWorkloadOperation RunCaretMotion(TextPreparation preparation, int count, int warmup, int repeats)
    {
        (ControlCoordinator coordinator, TextEditor editor, UndoHistory _) = CreateEditor(null, preparation);
        using (coordinator)
        {
            int caret = 0;
            IReadOnlyList<BatchResult> batches = FrameworkControlCaptureBenchmark.RunOperationBatches(
                count, warmup, repeats,
                _ =>
                {
                    editor.ResetDocument(Document);
                    editor.Select(EditIndex, 0);
                    caret = EditIndex;
                },
                _ => editor.Select(EditIndex + 1, 0),
                _ =>
                {
                    if (!string.Equals(editor.Text, Document, StringComparison.Ordinal) ||
                        editor.CaretIndex != EditIndex + 1 || editor.SelectionLength != 0)
                        throw new InvalidOperationException("Caret-only motion changed the document or left the caret at the wrong position.");
                    caret = editor.CaretIndex;
                },
                () => $"textLength={editor.Text.Length};caret={caret};textChanged=false");

            return new FrameworkWorkloadOperation("editor-caret-motion", "Move the caret one UTF-16 code unit in the same long unwrapped document without changing text. Text preparation uses the deterministic SyntheticShaper test provider.", batches);
        }
    }

    private static FrameworkWorkloadOperation RunCoordinatorUpdate(TextPreparation preparation, int count, int warmup, int repeats)
    {
        (ControlCoordinator coordinator, TextEditor editor, UndoHistory history) = CreateEditor(
            TextEditorHighlighting.GetBuiltIn(TextEditorLanguage.CSharp, TextEditorHighlightingPalette.Light), preparation);
        using (coordinator)
        {
            int caret = 0;
            IReadOnlyList<BatchResult> batches = FrameworkControlCaptureBenchmark.RunOperationBatches(
                count, warmup, repeats,
                _ =>
                {
                    editor.ResetDocument(Document);
                    editor.Select(EditIndex + 1, 1);
                    coordinator.Update(new LogicalBounds(0, 0, ViewportWidth, ViewportHeight));
                    PrimeEditorBaseline(coordinator);
                    editor.ReplaceSelection("x");
                    caret = EditIndex + 2;
                },
                _ => coordinator.Update(new LogicalBounds(0, 0, ViewportWidth, ViewportHeight)),
                _ =>
                {
                    if (!string.Equals(editor.Text, EditedDocument, StringComparison.Ordinal) ||
                        editor.CaretIndex != EditIndex + 2 || editor.SelectionLength != 0)
                        throw new InvalidOperationException("Coordinator update did not preserve the completed middle edit and caret.");
                    TextEditorDrawing drawing = CaptureEditorDrawing(coordinator);
                    VerifyPreparedGeometry(drawing, EditedDocument, wordWrap: false);
                    caret = editor.CaretIndex;
                    history.Undo();
                    if (!string.Equals(editor.Text, Document, StringComparison.Ordinal))
                        throw new InvalidOperationException("Undo did not restore the document after coordinator update.");
                    editor.ResetDocument(Document);
                    if (history.CanUndo || editor.CaretIndex != 0)
                        throw new InvalidOperationException("ResetDocument did not clear the edit history and reset the caret after coordinator update.");
                },
                () => $"textLength={editor.Text.Length};caret={caret};edit=applied-during-setup");

            return new FrameworkWorkloadOperation("editor-coordinator-update", "Update the coordinator for the same long unwrapped editor after the middle-character edit was applied during setup. This measures ControlCoordinator.Update; any deferred text geometry preparation occurs in the follow-on capture. Text preparation uses the deterministic SyntheticShaper test provider.", batches);
        }
    }

    private static FrameworkWorkloadOperation RunCoordinatorCapture(TextPreparation preparation, int count, int warmup, int repeats,
        bool wordWrap = false)
    {
        (ControlCoordinator coordinator, TextEditor editor, UndoHistory history) = CreateEditor(
            TextEditorHighlighting.GetBuiltIn(TextEditorLanguage.CSharp, TextEditorHighlightingPalette.Light), preparation, wordWrap);
        double viewportWidth = wordWrap ? WrappedViewportWidth : ViewportWidth;
        using (coordinator)
        {
            int capturedControls = 0;
            TextEditorDrawing? capturedDrawing = null;
            int? capturedMiddleSoftBreakOffset = null;
            int? expectedMiddleSoftBreakOffset = null;
            IReadOnlyList<BatchResult> batches = FrameworkControlCaptureBenchmark.RunOperationBatches(
                count, warmup, repeats,
                _ =>
                {
                    editor.ResetDocument(Document);
                    editor.Select(EditIndex + 1, 1);
                    coordinator.Update(new LogicalBounds(0, 0, viewportWidth, ViewportHeight));
                    expectedMiddleSoftBreakOffset = PrimeEditorBaseline(coordinator, wordWrap);
                    editor.ReplaceSelection("x");
                    coordinator.Update(new LogicalBounds(0, 0, viewportWidth, ViewportHeight));
                    if (!editor.NeedsGeometry)
                        throw new InvalidOperationException("The editor prepared edited geometry before the measured coordinator capture.");
                    capturedControls = 0;
                },
                _ =>
                {
                    using ControlFrame frame = coordinator.Capture();
                    if (editor.NeedsGeometry)
                        throw new InvalidOperationException("The measured coordinator capture did not prepare the edited editor geometry.");
                    capturedControls = frame.Controls.Count;
                    capturedDrawing = frame.Controls.Count == 1
                        ? frame.Controls[0].Drawing as TextEditorDrawing
                        : null;
                },
                _ =>
                {
                    if (capturedControls != 1 || capturedDrawing is null)
                        throw new InvalidOperationException("Coordinator capture did not return the expected editor frame.");
                    if (!string.Equals(editor.Text, EditedDocument, StringComparison.Ordinal) || editor.CaretIndex != EditIndex + 2)
                        throw new InvalidOperationException("The editor did not retain the edited document and collapsed caret.");
                    if (capturedDrawing.Caret != EditIndex + 2)
                        throw new InvalidOperationException("The captured editor frame did not retain the edited caret.");
                    capturedMiddleSoftBreakOffset = VerifyPreparedGeometry(
                        capturedDrawing, EditedDocument, wordWrap, expectedMiddleSoftBreakOffset);
                    history.Undo();
                    if (!string.Equals(editor.Text, Document, StringComparison.Ordinal))
                        throw new InvalidOperationException("Undo did not restore the document after coordinator capture.");
                    editor.ResetDocument(Document);
                    if (history.CanUndo || editor.CaretIndex != 0)
                        throw new InvalidOperationException("ResetDocument did not clear the edit history and reset the caret after coordinator capture.");
                },
                () => wordWrap
                    ? $"textLength={capturedDrawing?.Text.Length ?? 0};caret={capturedDrawing?.Caret ?? -1};capturedControls={capturedControls};middleRowSourceOffset={capturedMiddleSoftBreakOffset ?? -1};nativeDraw=false"
                    : $"textLength={capturedDrawing?.Text.Length ?? 0};caret={capturedDrawing?.Caret ?? -1};capturedControls={capturedControls};nativeDraw=false");

            string name = wordWrap ? "editor-coordinator-capture-wrapped" : "editor-coordinator-capture";
            string description = wordWrap
                ? "Capture and dispose a ControlFrame for the edited long wrapped editor, including deferred wrapped text geometry preparation; this measures coordinator capture and frame disposal, not native drawing. Text preparation uses the deterministic SyntheticShaper test provider."
                : "Capture and dispose a ControlFrame for the edited long unwrapped editor, including deferred text geometry preparation; this measures coordinator capture and frame disposal, not native drawing. Text preparation uses the deterministic SyntheticShaper test provider.";
            return new FrameworkWorkloadOperation(name, description, batches);
        }
    }

    private static (ControlCoordinator Coordinator, TextEditor Editor, UndoHistory History) CreateEditor(
        TextEditorHighlighting? highlighting, TextPreparation preparation, bool wordWrap = false)
    {
        var history = new UndoHistory();
        double viewportWidth = wordWrap ? WrappedViewportWidth : ViewportWidth;
        var editor = new TextEditor(history) { Text = Document, Highlighting = highlighting, WordWrap = wordWrap };
        editor.LocalStyle.Set(StyleProperties.FontSize, (double)FontSize);
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(viewportWidth));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(ViewportHeight));
        var root = new UiRoot();
        root.AddChild(editor);
        var coordinator = new ControlCoordinator(root, static () => { }, prepareEditor: preparation.PrepareEditor);
        coordinator.Update(new LogicalBounds(0, 0, viewportWidth, ViewportHeight));
        PrimeEditorBaseline(coordinator, wordWrap);
        return (coordinator, editor, history);
    }

    private static int? PrimeEditorBaseline(ControlCoordinator coordinator, bool wordWrap = false)
    {
        TextEditorDrawing drawing = CaptureEditorDrawing(coordinator);
        return VerifyPreparedGeometry(drawing, Document, wordWrap);
    }

    private static int? VerifyPreparedGeometry(TextEditorDrawing drawing, string expectedText,
        bool wordWrap, int? expectedMiddleSoftBreakOffset = null)
    {
        if (!string.Equals(drawing.Text, expectedText, StringComparison.Ordinal))
            throw new InvalidOperationException("Prepared editor geometry did not match the expected document.");

        IReadOnlyList<TextEditorLineGeometry> lines = drawing.Geometry.Lines;
        if (!wordWrap)
        {
            if (lines.Count != DocumentLineCount)
                throw new InvalidOperationException("The unwrapped editor did not retain one prepared row per hard document line.");
            return null;
        }

        if (lines.Count <= DocumentLineCount)
            throw new InvalidOperationException("The wrapped editor did not prepare any soft rows.");

        _ = GetSecondRowStart(lines, expectedText, 0, requireWhitespaceBreak: true);
        int middleSoftBreakOffset = GetSecondRowStart(lines, expectedText, EditLogicalLine,
            requireWhitespaceBreak: false);
        if (expectedMiddleSoftBreakOffset is int expectedOffset && middleSoftBreakOffset != expectedOffset)
            throw new InvalidOperationException("Editing the middle line changed its prepared soft-break source offset.");

        return middleSoftBreakOffset;
    }

    private static int GetSecondRowStart(IReadOnlyList<TextEditorLineGeometry> lines, string text,
        int logicalLine, bool requireWhitespaceBreak)
    {
        int firstRowIndex = 0;
        while (firstRowIndex < lines.Count && lines[firstRowIndex].LogicalLineIndex < logicalLine)
            firstRowIndex++;
        if (firstRowIndex + 1 >= lines.Count || lines[firstRowIndex].LogicalLineIndex != logicalLine ||
            lines[firstRowIndex + 1].LogicalLineIndex != logicalLine)
            throw new InvalidOperationException($"Logical line {logicalLine} did not prepare a second wrapped row.");

        TextEditorLineGeometry first = lines[firstRowIndex];
        TextEditorLineGeometry second = lines[firstRowIndex + 1];
        if (first.Start >= first.End || first.BreakEnd != first.End ||
            second.Start != first.BreakEnd || second.Start <= first.Start || second.End <= second.Start)
            throw new InvalidOperationException($"Logical line {logicalLine} has invalid soft-break source boundaries.");
        if (requireWhitespaceBreak && text[first.End - 1] != ' ')
            throw new InvalidOperationException("The first wrapped row did not break after its source whitespace.");

        return second.Start;
    }

    private static TextEditorDrawing CaptureEditorDrawing(ControlCoordinator coordinator)
    {
        using ControlFrame frame = coordinator.Capture();
        if (frame.Controls.Count != 1 || frame.Controls[0].Drawing is not TextEditorDrawing drawing)
            throw new InvalidOperationException("Coordinator capture did not return the expected TextEditor drawing.");
        return drawing;
    }


    private static int FindMiddlePublicToken(string text)
    {
        int first = text.IndexOf("public", StringComparison.Ordinal);
        int middle = text.LastIndexOf("public", text.Length / 2, StringComparison.Ordinal);
        if (first < 0 || middle <= first)
            throw new InvalidOperationException("The repeated C# editor sample has no middle public token.");
        return middle;
    }
}
