using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class TextEditorScrollInputCoverageTests
{
    private static TextEditorGeometry Prepare(string text, double fontSize, double availableWidth, bool wrap,
        FontWeight weight = FontWeight.Normal, IReadOnlyList<(int Start, int Length)>? boldRuns = null)
    {
        const double cell = 8;
        const double lineHeight = 10;
        string[] sourceLines = text.Split('\n');
        var lines = new List<TextEditorLineGeometry>();
        int start = 0;
        foreach (string source in sourceLines)
        {
            int count = source.Length;
            var boundaries = Enumerable.Range(0, count + 1).Select(index => start + index).ToArray();
            var positions = Enumerable.Range(0, count + 1).Select(index => index * cell).ToArray();
            lines.Add(new TextEditorLineGeometry(start, start + count, start + count,
                lines.Count * lineHeight + 8, count * cell, boundaries, positions, []));
            start += count + 1;
        }
        return new TextEditorGeometry(fontSize, lineHeight, cell, lines);
    }

    private static TextEditorGeometry PrepareTextBox(string text, string? fontFamily, double fontSize,
        bool isPassword, FontWeight weight) => Prepare(text, fontSize, 120, wrap: false, weight: weight);

    private static (TextEditor Editor, ControlCoordinator Coordinator) CreateEditor(string text, bool wrap = false,
        bool seedPointerClick = true, Action? changed = null, bool blockLayout = false)
    {
        var editor = new TextEditor
        {
            Text = text,
            WordWrap = wrap,
            ShowVerticalScrollBar = true,
            ShowHorizontalScrollBar = true
        };
        Action onChanged = changed ?? (() => { });
        ControlCoordinator coordinator;
        if (blockLayout)
        {
            editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
            editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(100));
            var root = new UiRoot();
            root.Add(editor);
            coordinator = new ControlCoordinator(root, onChanged, prepareEditor: Prepare);
        }
        else
        {
            coordinator = new ControlCoordinator(
                [new ControlPlacement(editor, new LogicalBounds(0, 0, 120, 100))], null, onChanged,
                prepareEditor: Prepare);
        }
        coordinator.Update(new LogicalBounds(0, 0, 120, 100));
        coordinator.SetKeyboardFocus(true);
        if (seedPointerClick)
        {
            Assert.That(coordinator.PointerPressed(10, 10), Is.True);
            coordinator.PointerReleased(10, 10);
        }
        else
        {
            Assert.That(coordinator.SetKeyboardTarget(editor), Is.True);
        }
        return (editor, coordinator);
    }

    private static string LongDocument(int lineCount = 20) =>
        string.Join('\n', Enumerable.Range(0, lineCount).Select(index => $"line{index:0000}"));

    [Test]
    public void VerticalThumbDragClampsAtRangeAndPreservesDocumentSelection()
    {
        var (editor, coordinator) = CreateEditor(LongDocument());
        using (coordinator)
        {
            editor.Select(3, 4);
            string original = editor.Text;
            LogicalBounds track = editor.GetVerticalScrollBarTrackBounds(new LogicalBounds(0, 0, 120, 100));

            Assert.That(coordinator.PointerPressed(track.X + track.Width / 2, track.Y + 2), Is.True);
            coordinator.PointerMoved(track.X + track.Width / 2, track.Bottom + 500);
            coordinator.PointerReleased(track.X + track.Width / 2, track.Bottom + 500);

            Assert.That(editor.AccessibilityVerticalScroll, Is.EqualTo(116).Within(0.001));
            Assert.That(editor.Text, Is.EqualTo(original));
            Assert.That(editor.SelectionStart, Is.EqualTo(3));
            Assert.That(editor.SelectionLength, Is.EqualTo(4));
        }
    }

    [Test]
    public void VerticalTrackPageClickMovesOneViewportInPointerDirection()
    {
        var (editor, coordinator) = CreateEditor(LongDocument());
        using (coordinator)
        {
            LogicalBounds track = editor.GetVerticalScrollBarTrackBounds(new LogicalBounds(0, 0, 120, 100));
            Assert.That(coordinator.PointerPressed(track.X + track.Width / 2, track.Bottom - 2), Is.True);
            Assert.That(editor.AccessibilityVerticalScroll, Is.EqualTo(84).Within(0.001));
            coordinator.PointerReleased(track.X + track.Width / 2, track.Bottom - 2);

            Assert.That(coordinator.PointerPressed(track.X + track.Width / 2, track.Y + 2), Is.True);
            Assert.That(editor.AccessibilityVerticalScroll, Is.Zero);
            coordinator.PointerReleased(track.X + track.Width / 2, track.Y + 2);
        }
    }

    [Test]
    public void HorizontalThumbMovesOnlyWhenWrappingIsDisabled()
    {
        var (editor, coordinator) = CreateEditor(new string('x', 200), wrap: false);
        using (coordinator)
        {
            LogicalBounds track = editor.GetHorizontalScrollBarTrackBounds(new LogicalBounds(0, 0, 120, 100));
            Assert.That(coordinator.PointerPressed(track.X + 2, track.Y + track.Height / 2), Is.True);
            coordinator.PointerMoved(track.Right + 400, track.Y + track.Height / 2);
            coordinator.PointerReleased(track.Right + 400, track.Y + track.Height / 2);
            Assert.That(editor.AccessibilityHorizontalScroll, Is.GreaterThan(1000));

            editor.WordWrap = true;
            coordinator.Update(new LogicalBounds(0, 0, 120, 100));
            Assert.That(coordinator.PointerPressed(track.X + 2, track.Y + track.Height / 2), Is.True);
            coordinator.PointerMoved(track.Right + 400, track.Y + track.Height / 2);
            coordinator.PointerReleased(track.Right + 400, track.Y + track.Height / 2);
            Assert.That(editor.AccessibilityHorizontalScroll, Is.Zero);
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void WheelDetentsMapVerticalHorizontalAndShiftBeforeEditorRouting(bool wrap)
    {
        string document = string.Join('\n', Enumerable.Repeat(new string('x', 200), 40));
        var (editor, coordinator) = CreateEditor(document, wrap);
        using (coordinator)
        {
            var bounds = new LogicalBounds(0, 0, 120, 100);
            double initialVertical = editor.AccessibilityVerticalScroll;
            double initialHorizontal = editor.AccessibilityHorizontalScroll;

            coordinator.PointerWheel(20, 20, horizontal: 0, vertical: -1);
            double afterVertical = editor.AccessibilityVerticalScroll;
            Assert.That(afterVertical, Is.GreaterThan(initialVertical));
            Assert.That(editor.AccessibilityHorizontalScroll, Is.EqualTo(initialHorizontal));

            coordinator.PointerWheel(20, 20, horizontal: -1, vertical: 0);
            double afterHorizontal = editor.AccessibilityHorizontalScroll;
            if (wrap)
                Assert.That(afterHorizontal, Is.EqualTo(initialHorizontal));
            else
                Assert.That(afterHorizontal, Is.GreaterThan(initialHorizontal));
            Assert.That(editor.AccessibilityVerticalScroll, Is.EqualTo(afterVertical));

            coordinator.PointerWheel(20, 20, horizontal: 0, vertical: -1, shift: true);
            if (wrap)
            {
                Assert.That(editor.AccessibilityHorizontalScroll, Is.EqualTo(initialHorizontal));
                Assert.That(editor.AccessibilityVerticalScroll, Is.EqualTo(afterVertical));
            }
            else
            {
                Assert.That(editor.AccessibilityHorizontalScroll, Is.GreaterThan(afterHorizontal));
                Assert.That(editor.AccessibilityVerticalScroll, Is.EqualTo(afterVertical));

                LogicalBounds corner = editor.GetSharedScrollBarCornerBounds(bounds);
                Assert.That(corner.Width, Is.GreaterThan(0));
                Assert.That(corner.Height, Is.GreaterThan(0));
                double beforeCornerVertical = editor.AccessibilityVerticalScroll;
                double beforeCornerHorizontal = editor.AccessibilityHorizontalScroll;
                coordinator.PointerWheel(corner.X + corner.Width / 2, corner.Y + corner.Height / 2,
                    horizontal: 0, vertical: -1);
                Assert.That(editor.AccessibilityVerticalScroll, Is.EqualTo(beforeCornerVertical));
                Assert.That(editor.AccessibilityHorizontalScroll, Is.EqualTo(beforeCornerHorizontal));
            }

            editor.IsEnabled = false;
            coordinator.Update(bounds);
            double beforeDisabledInputVertical = editor.AccessibilityVerticalScroll;
            double beforeDisabledInputHorizontal = editor.AccessibilityHorizontalScroll;
            coordinator.PointerWheel(20, 20, horizontal: 0, vertical: -1);
            coordinator.PointerWheel(20, 20, horizontal: -1, vertical: 0);
            coordinator.PointerWheel(20, 20, horizontal: 0, vertical: -1, shift: true);
            Assert.That(editor.AccessibilityVerticalScroll, Is.EqualTo(beforeDisabledInputVertical));
            Assert.That(editor.AccessibilityHorizontalScroll, Is.EqualTo(beforeDisabledInputHorizontal));
        }
    }

    [Test]
    public void GeometryChangeDuringThumbCaptureRetiresOldTrack()
    {
        var (editor, coordinator) = CreateEditor(LongDocument());
        using (coordinator)
        {
            LogicalBounds original = editor.GetVerticalScrollBarTrackBounds(new LogicalBounds(0, 0, 120, 100));
            Assert.That(coordinator.PointerPressed(original.X + original.Width / 2, original.Y + 2), Is.True);
            coordinator.PointerMoved(original.X + original.Width / 2, original.Y + 20);
            double beforeResize = editor.AccessibilityVerticalScroll;

            coordinator.Update(new LogicalBounds(0, 0, 120, 140));
            coordinator.PointerMoved(original.X + original.Width / 2, original.Bottom);
            coordinator.PointerReleased(original.X + original.Width / 2, original.Bottom);

            Assert.That(editor.AccessibilityVerticalScroll, Is.EqualTo(beforeResize).Within(0.001));
        }
    }

    [Test]
    public void PageNavigationUsesVisibleVisualLineCountAndKeepsText()
    {
        var (editor, coordinator) = CreateEditor(LongDocument());
        using (coordinator)
        {
            editor.Select(0, 0);
            string original = editor.Text;

            Assert.That(coordinator.EditorKeyPressed(EditorKey.PageDown, shift: false, control: false, expectedTarget: editor), Is.True);
            Assert.That(editor.SelectionStart, Is.EqualTo(8 * 9));
            Assert.That(editor.SelectionLength, Is.Zero);
            Assert.That(coordinator.EditorKeyPressed(EditorKey.PageUp, shift: true, control: false, expectedTarget: editor), Is.True);
            Assert.That(editor.SelectionStart, Is.Zero);
            Assert.That(editor.SelectionLength, Is.EqualTo(8 * 9));
            Assert.That(editor.Text, Is.EqualTo(original));
        }
    }

    [Test]
    public void PageNavigationRejectsControlModifierWithoutChangingCaret()
    {
        var (editor, coordinator) = CreateEditor(LongDocument());
        using (coordinator)
        {
            editor.Select(22, 0);
            Assert.That(coordinator.KeyboardNavigationKeyPressed(EditorKey.PageDown, false, false, true, false, false), Is.False);
            Assert.That(editor.SelectionStart, Is.EqualTo(22));
        }
    }

    [Test]
    public void SelectionContinuationRequiresTheCurrentEditorMouseOwnerAndEndsOnReleaseOrCancellation()
    {
        var (editor, coordinator) = CreateEditor(LongDocument(), wrap: false);
        using (coordinator)
        {
            var other = new TextEditor { Text = "other" };
            Assert.That(coordinator.TryGetTextEditorSelectionGesture(editor, out _), Is.False);
            Assert.That(coordinator.IsCurrentTextEditorMouseInteraction(editor), Is.False);
            Assert.That(coordinator.PointerPressed(12, 12), Is.True);
            Assert.That(coordinator.HasEditorMouseInteraction, Is.True);
            Assert.That(coordinator.IsCurrentTextEditorMouseInteraction(editor), Is.True);
            Assert.That(coordinator.IsCurrentTextEditorMouseInteraction(other), Is.False);
            Assert.That(coordinator.TryGetTextEditorSelectionGesture(editor, out long firstGesture), Is.True);
            Assert.That(firstGesture, Is.GreaterThan(0));
            Assert.That(coordinator.TryGetTextEditorSelectionGesture(editor, firstGesture + 1, out _), Is.False);

            coordinator.PointerMoved(80, 12);
            Assert.That(coordinator.IsCurrentTextEditorMouseInteraction(editor), Is.True);
            Assert.That(coordinator.TryGetTextEditorSelectionGesture(editor, firstGesture, out _), Is.True);
            coordinator.CancelInput();
            Assert.That(coordinator.HasInputOwner, Is.False);
            Assert.That(coordinator.IsCurrentTextEditorMouseInteraction(editor), Is.False);
            Assert.That(coordinator.TryGetTextEditorSelectionGesture(editor, firstGesture, out _), Is.False);

            Assert.That(coordinator.PointerPressed(12, 12), Is.True);
            Assert.That(coordinator.IsCurrentTextEditorMouseInteraction(editor), Is.True);
            Assert.That(coordinator.TryGetTextEditorSelectionGesture(editor, out long secondGesture), Is.True);
            Assert.That(secondGesture, Is.Not.EqualTo(firstGesture));
            coordinator.PointerReleased(12, 12);
            Assert.That(coordinator.IsCurrentTextEditorMouseInteraction(editor), Is.False);
            Assert.That(coordinator.TryGetTextEditorSelectionGesture(editor, secondGesture, out _), Is.False);

            LogicalBounds track = editor.GetVerticalScrollBarTrackBounds(new LogicalBounds(0, 0, 120, 100));
            Assert.That(coordinator.PointerPressed(track.X + track.Width / 2, track.Y + 2), Is.True);
            Assert.That(coordinator.HasEditorMouseInteraction, Is.True);
            Assert.That(coordinator.IsCurrentTextEditorMouseInteraction(editor), Is.False);
            coordinator.CancelInput();
            Assert.That(coordinator.IsCurrentTextEditorMouseInteraction(editor), Is.False);
        }
    }

    [Test]
    public void ShiftClickExtendsSelectionInEitherDirectionAndPlainClickReplacesIt()
    {
        var (editor, coordinator) = CreateEditor("abcdefghijkl", wrap: false);
        using (coordinator)
        {
            editor.Select(3, 0);
            Assert.That(coordinator.PointerPressed(58, 10, shift: true), Is.True);
            Assert.That(editor.SelectionStart, Is.EqualTo(3));
            Assert.That(editor.SelectionLength, Is.EqualTo(4));
            coordinator.PointerReleased(58, 10);

            editor.Select(7, 0);
            Assert.That(coordinator.PointerPressed(34, 10, shift: true), Is.True);
            Assert.That(editor.SelectionStart, Is.EqualTo(4));
            Assert.That(editor.SelectionLength, Is.EqualTo(3));
            coordinator.PointerReleased(34, 10);

            Assert.That(coordinator.PointerPressed(18, 10), Is.True);
            Assert.That(editor.SelectionStart, Is.EqualTo(2));
            Assert.That(editor.SelectionLength, Is.Zero);
            coordinator.PointerReleased(18, 10);
        }
    }

    [Test]
    public void Held_selection_motion_notifies_only_when_the_caret_boundary_changes()
    {
        int invalidations = 0;
        var (editor, coordinator) = CreateEditor("abcdefghijkl", wrap: false, seedPointerClick: false,
            changed: () => invalidations++, blockLayout: true);
        using (coordinator)
        {
            Assert.That(coordinator.TryGetDisplayPlacement(editor, out LogicalBounds placement, out _), Is.True);
            LogicalBounds textBounds = editor.GetTextBounds(placement);
            Assert.That(placement.Width, Is.EqualTo(120));
            Assert.That(placement.Height, Is.EqualTo(100));
            double downX = textBounds.X + 2;
            double y = textBounds.Y + 2;
            Assert.That(coordinator.PointerPressed(downX, y), Is.True);
            Assert.That(coordinator.HasEditorMouseInteraction, Is.True);
            int anchorStart = editor.SelectionStart;
            int anchorLength = editor.SelectionLength;
            double horizontalScroll = editor.AccessibilityHorizontalScroll;
            double verticalScroll = editor.AccessibilityVerticalScroll;

            coordinator.PointerMoved(textBounds.X + 3, y);
            invalidations = 0;
            coordinator.PointerMoved(textBounds.X + 3, y);
            coordinator.PointerMoved(textBounds.X + 3.5, y);

            Assert.That(invalidations, Is.Zero);
            Assert.That(editor.SelectionStart, Is.EqualTo(anchorStart));
            Assert.That(editor.SelectionLength, Is.EqualTo(anchorLength));
            Assert.That(editor.AccessibilityHorizontalScroll, Is.EqualTo(horizontalScroll));
            Assert.That(editor.AccessibilityVerticalScroll, Is.EqualTo(verticalScroll));
            Assert.That(coordinator.HasEditorMouseInteraction, Is.True);

            coordinator.PointerMoved(textBounds.X + 7, y);

            Assert.That(invalidations, Is.GreaterThan(0));
            Assert.That(editor.SelectionStart != anchorStart || editor.SelectionLength != anchorLength, Is.True);
            Assert.That(editor.SelectionLength, Is.GreaterThan(0));
            Assert.That(editor.AccessibilityHorizontalScroll, Is.EqualTo(horizontalScroll));
            Assert.That(editor.AccessibilityVerticalScroll, Is.EqualTo(verticalScroll));
            Assert.That(coordinator.HasEditorMouseInteraction, Is.True);

            coordinator.PointerReleased(textBounds.X + 7, y);
            Assert.That(coordinator.HasEditorMouseInteraction, Is.False);
            Assert.That(editor.SelectionLength, Is.GreaterThan(0));
        }
    }

    [Test]
    public void Held_text_box_selection_motion_suppresses_stable_glyph_invalidation()
    {
        int invalidations = 0;
        var textBox = new TextBox { Text = "abcdefghijkl" };
        textBox.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        textBox.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        textBox.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        var root = new UiRoot();
        root.Add(textBox);
        using var coordinator = new ControlCoordinator(root, () => invalidations++, prepareTextBox: PrepareTextBox);
        coordinator.Update(new LogicalBounds(0, 0, 120, 32));
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(textBox), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(textBox, out LogicalBounds placement, out _), Is.True);
        Assert.That(placement.Width, Is.EqualTo(120));
        Assert.That(placement.Height, Is.EqualTo(32));

        double downX = placement.X + textBox.TextInsetFor(placement.Width) + 2;
        double y = placement.Y + 12;
        Assert.That(coordinator.PointerPressed(downX, y), Is.True);
        Assert.That(coordinator.HasMouseInteraction, Is.True);
        int anchorStart = textBox.SelectionStart;
        int anchorLength = textBox.SelectionLength;
        long inputRevision = textBox.InputRevision;
        double horizontalScroll = textBox.HorizontalScroll;

        coordinator.PointerMoved(downX + 1, y);
        invalidations = 0;
        long settledRevision = textBox.InputRevision;
        coordinator.PointerMoved(downX + 1, y);
        coordinator.PointerMoved(downX + 1.5, y);

        Assert.That(invalidations, Is.Zero);
        Assert.That(textBox.SelectionStart, Is.EqualTo(anchorStart));
        Assert.That(textBox.SelectionLength, Is.EqualTo(anchorLength));
        Assert.That(textBox.HorizontalScroll, Is.EqualTo(horizontalScroll));
        Assert.That(textBox.InputRevision, Is.EqualTo(settledRevision + 2),
            "TextBox tracks each accepted pointer move even when its visible selection is unchanged.");
        Assert.That(settledRevision, Is.GreaterThan(inputRevision));
        Assert.That(coordinator.HasMouseInteraction, Is.True);

        coordinator.PointerMoved(downX + 7, y);

        Assert.That(invalidations, Is.GreaterThan(0));
        Assert.That(textBox.SelectionStart != anchorStart || textBox.SelectionLength != anchorLength, Is.True);
        Assert.That(textBox.SelectionLength, Is.GreaterThan(0));
        Assert.That(textBox.HorizontalScroll, Is.EqualTo(horizontalScroll));
        Assert.That(coordinator.HasMouseInteraction, Is.True);

        coordinator.PointerReleased(downX + 7, y);
        Assert.That(coordinator.HasMouseInteraction, Is.False);
        Assert.That(textBox.SelectionLength, Is.GreaterThan(0));
    }
}
