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
    private const double ViewportHeight = 84;
    private const int FontSize = 13;
    private const string SampleLine = "public class EditorFixture { public int value = 42; // representative source line\n";
    private static readonly string Document = string.Concat(Enumerable.Repeat(SampleLine, DocumentCopies));
    private static readonly int DocumentLineCount = Document.Count(character => character == '\n') + 1;
    private static readonly int EditIndex = FindMiddlePublicToken(Document);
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
                    if (!HasCompleteUnwrappedDocument(drawing, EditedDocument))
                        throw new InvalidOperationException("Coordinator update and follow-on capture did not return the complete unwrapped edited document.");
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

    private static FrameworkWorkloadOperation RunCoordinatorCapture(TextPreparation preparation, int count, int warmup, int repeats)
    {
        (ControlCoordinator coordinator, TextEditor editor, UndoHistory history) = CreateEditor(
            TextEditorHighlighting.GetBuiltIn(TextEditorLanguage.CSharp, TextEditorHighlightingPalette.Light), preparation);
        using (coordinator)
        {
            int capturedControls = 0;
            TextEditorDrawing? capturedDrawing = null;
            IReadOnlyList<BatchResult> batches = FrameworkControlCaptureBenchmark.RunOperationBatches(
                count, warmup, repeats,
                _ =>
                {
                    editor.ResetDocument(Document);
                    editor.Select(EditIndex + 1, 1);
                    coordinator.Update(new LogicalBounds(0, 0, ViewportWidth, ViewportHeight));
                    PrimeEditorBaseline(coordinator);
                    editor.ReplaceSelection("x");
                    coordinator.Update(new LogicalBounds(0, 0, ViewportWidth, ViewportHeight));
                    capturedControls = 0;
                },
                _ =>
                {
                    using ControlFrame frame = coordinator.Capture();
                    capturedControls = frame.Controls.Count;
                    capturedDrawing = frame.Controls.Count == 1
                        ? frame.Controls[0].Drawing as TextEditorDrawing
                        : null;
                },
                _ =>
                {
                    if (capturedControls != 1 || capturedDrawing is null ||
                        !string.Equals(editor.Text, EditedDocument, StringComparison.Ordinal) ||
                        editor.CaretIndex != EditIndex + 2 ||
                        !string.Equals(capturedDrawing.Text, EditedDocument, StringComparison.Ordinal) ||
                        capturedDrawing.Caret != EditIndex + 2 || !HasCompleteUnwrappedDocument(capturedDrawing, EditedDocument))
                        throw new InvalidOperationException("Coordinator capture did not return the prepared edited editor frame.");
                    history.Undo();
                    if (!string.Equals(editor.Text, Document, StringComparison.Ordinal))
                        throw new InvalidOperationException("Undo did not restore the document after coordinator capture.");
                    editor.ResetDocument(Document);
                    if (history.CanUndo || editor.CaretIndex != 0)
                        throw new InvalidOperationException("ResetDocument did not clear the edit history and reset the caret after coordinator capture.");
                },
                () => $"textLength={capturedDrawing?.Text.Length ?? 0};caret={capturedDrawing?.Caret ?? -1};capturedControls={capturedControls};nativeDraw=false");

            return new FrameworkWorkloadOperation("editor-coordinator-capture", "Capture and dispose a ControlFrame for the edited long unwrapped editor, including deferred text geometry preparation; this measures coordinator capture and frame disposal, not native drawing. Text preparation uses the deterministic SyntheticShaper test provider.", batches);
        }
    }

    private static (ControlCoordinator Coordinator, TextEditor Editor, UndoHistory History) CreateEditor(
        TextEditorHighlighting? highlighting, TextPreparation preparation)
    {
        var history = new UndoHistory();
        var editor = new TextEditor(history) { Text = Document, Highlighting = highlighting, WordWrap = false };
        editor.LocalStyle.Set(StyleProperties.FontSize, (double)FontSize);
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(ViewportWidth));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(ViewportHeight));
        var root = new UiRoot();
        root.AddChild(editor);
        var coordinator = new ControlCoordinator(root, static () => { }, prepareEditor: preparation.PrepareEditor);
        coordinator.Update(new LogicalBounds(0, 0, ViewportWidth, ViewportHeight));
        PrimeEditorBaseline(coordinator);
        return (coordinator, editor, history);
    }

    private static void PrimeEditorBaseline(ControlCoordinator coordinator)
    {
        TextEditorDrawing drawing = CaptureEditorDrawing(coordinator);
        if (!HasCompleteUnwrappedDocument(drawing, Document))
            throw new InvalidOperationException("Initial editor capture did not prepare unwrapped document geometry.");
    }

    private static bool HasCompleteUnwrappedDocument(TextEditorDrawing drawing, string expectedText) =>
        string.Equals(drawing.Text, expectedText, StringComparison.Ordinal) &&
        drawing.Geometry.Lines.Count == DocumentLineCount;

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
