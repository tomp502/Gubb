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
    private sealed class WheelOwnerElement : UiElement
    {
        internal Func<UiElement, bool>? OwnsHit { get; set; }
        internal Action<UiPointerWheelEventArgs>? OnWheel { get; set; }
        internal int QueryCount { get; private set; }
        internal int OfferCount { get; private set; }

        protected internal override bool OwnsPointerWheelPart(UiElement hit)
        {
            QueryCount++;
            return OwnsHit?.Invoke(hit) == true;
        }

        protected override void OnPointerWheel(UiPointerWheelEventArgs args)
        {
            OfferCount++;
            OnWheel?.Invoke(args);
        }

        internal void RefreshPaint() => InvalidatePaint();
    }

    private sealed class ThrowingReleaseTextEditor : TextEditor
    {
        internal override void ReleaseOwnedResources()
        {
            base.ReleaseOwnedResources();
            throw new InvalidOperationException("The test release failure is intentional.");
        }
    }

    private static TextEditorGeometry Prepare(string text, double fontSize, double availableWidth, bool wrap,
        FontWeight weight = default, IReadOnlyList<(int Start, int Length)>? boldRuns = null,
        string? fontFamily = "JetBrains Mono", TextSpacing spacing = default)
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
        bool isPassword, FontWeight weight, TextSpacing spacing = default) => Prepare(text, fontSize, 120, wrap: false, weight: weight, spacing: spacing);

    private static (TextEditor Editor, ControlCoordinator Coordinator) CreateEditor(string text, bool wrap = false,
        bool seedPointerClick = true, Action? changed = null, bool blockLayout = false,
        Action? arrange = null, TextEditorGeometryPreparer? prepareEditor = null)
    {
        var editor = new TextEditor
        {
            Text = text,
            WordWrap = wrap,
            ShowVerticalScrollBar = true,
            ShowHorizontalScrollBar = true
        };
        Action onChanged = changed ?? (() => { });
        IReadOnlyList<ControlPlacement> placements = [];
        ControlCoordinator coordinator;
        if (blockLayout)
        {
            editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
            editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(100));
            var root = new UiRoot();
            root.AddChild(editor);
            coordinator = new ControlCoordinator(root, onChanged, prepareEditor: prepareEditor ?? Prepare);
        }
        else
        {
            placements = [new ControlPlacement(editor, new LogicalBounds(0, 0, 120, 100))];
            coordinator = new ControlCoordinator(
                placements, null, onChanged,
                prepareEditor: prepareEditor ?? Prepare);
        }
        var viewport = new LogicalBounds(0, 0, 120, 100);
        if (!blockLayout && arrange is not null)
            coordinator.Update(viewport, _ => { arrange(); return placements; });
        else
            coordinator.Update(viewport);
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

    private static (WheelOwnerElement Outer, WheelOwnerElement Owner, Button Hit, ControlCoordinator Coordinator,
        LogicalBounds HitBounds) CreateScrollableWheelOwnerFixture()
    {
        var root = new UiRoot();
        var outer = new WheelOwnerElement();
        outer.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        outer.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(80));
        outer.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        UiElement content = Block();
        var owner = new WheelOwnerElement();
        owner.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        owner.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        owner.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        var button = new Button("Part");
        button.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        button.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        button.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        owner.AddChild(button);
        content.AddChild(owner);
        content.AddChild(Block(width: 120, height: 200));
        outer.AddChild(content);
        root.AddChild(outer);
        var coordinator = new ControlCoordinator(root, static () => { }, prepareEditor: Prepare);
        coordinator.Update(new LogicalBounds(0, 0, 120, 80));
        Assert.That(coordinator.TryGetDisplayPlacement(button, out LogicalBounds bounds, out _), Is.True);
        return (outer, owner, button, coordinator, bounds);
    }

    [Test]
    public void TransformedTextEditorWheelKeepsTheSharedScrollbarCornerOutsideTextScroll()
    {
        var root = new UiRoot();
        var editor = new TextEditor
        {
            Text = LongDocument(40),
            WordWrap = false,
            ShowVerticalScrollBar = true,
            ShowHorizontalScrollBar = true
        };
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(100));
        editor.LocalStyle.Set(LayoutProperties.MarginLeft, 80d);
        editor.LocalStyle.Set(StyleProperties.Transform, new TransformList(
            TransformOperation.Translate(TransformLength.Pixels(40), TransformLength.Pixels(0))));
        root.AddChild(editor);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareEditor: Prepare);
        coordinator.Update(new LogicalBounds(0, 0, 320, 140));

        LogicalBounds sourceContent = coordinator.GetContentBounds(editor);
        LogicalBounds sourceCorner = editor.GetSharedScrollBarCornerBounds(sourceContent);
        (double hostX, double hostY) = coordinator.GetDisplayTransform(editor).Map(
            sourceCorner.X + sourceCorner.Width / 2, sourceCorner.Y + sourceCorner.Height / 2);
        double verticalBefore = editor.AccessibilityVerticalScroll;
        double horizontalBefore = editor.AccessibilityHorizontalScroll;

        coordinator.PointerWheel(hostX, hostY, horizontal: 0, vertical: -1);

        Assert.That(editor.AccessibilityVerticalScroll, Is.EqualTo(verticalBefore));
        Assert.That(editor.AccessibilityHorizontalScroll, Is.EqualTo(horizontalBefore));

        (double textHostX, double textHostY) = coordinator.GetDisplayTransform(editor).Map(
            sourceContent.X + 30, sourceContent.Y + 30);
        coordinator.PointerWheel(textHostX, textHostY, horizontal: 0, vertical: -1);

        Assert.That(editor.AccessibilityVerticalScroll, Is.GreaterThan(verticalBefore),
            "The same downward wheel input over displayed text must scroll the editor.");
    }

    [Test]
    public void TransformedTextEditorSelectsAndReplacesTextAtDisplayedCoordinates()
    {
        using var root = new UiRoot();
        var editor = new TextEditor
        {
            Text = "abcdefghij",
            WordWrap = false,
            ShowVerticalScrollBar = true,
            ShowHorizontalScrollBar = true
        };
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(100));
        editor.LocalStyle.Set(StyleProperties.Transform, new TransformList(
            TransformOperation.Translate(TransformLength.Pixels(120), TransformLength.Pixels(35)),
            TransformOperation.Scale(1.5)));
        root.AddChild(editor);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareEditor: Prepare);
        coordinator.Update(new LogicalBounds(0, 0, 320, 180));
        coordinator.SetKeyboardFocus(true);

        Assert.That(coordinator.PointerPressed(20, 40), Is.False,
            "The editor no longer receives input at its untransformed location.");

        LogicalBounds sourceContent = coordinator.GetContentBounds(editor);
        LogicalBounds textBounds = editor.GetTextBounds(sourceContent);
        var displayTransform = coordinator.GetDisplayTransform(editor);
        (double startX, double startY) = displayTransform.Map(textBounds.X + 16, textBounds.Y + 2);
        (double endX, double endY) = displayTransform.Map(textBounds.X + 40, textBounds.Y + 2);

        Assert.That(coordinator.PointerPressed(startX, startY), Is.True);
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(editor));
        coordinator.PointerMoved(endX, endY);
        coordinator.PointerReleased(endX, endY);

        Assert.That(editor.SelectionStart, Is.EqualTo(2));
        Assert.That(editor.SelectionLength, Is.EqualTo(3));

        coordinator.InputText("XYZ");

        Assert.That(editor.Text, Is.EqualTo("abXYZfghij"));
        Assert.That(editor.SelectionStart, Is.EqualTo(5));
        Assert.That(editor.SelectionLength, Is.Zero);
    }

    [Test]
    public void TranslatedTextEditorKeepsVisibleSourceClipInsideWindow()
    {
        using var root = new UiRoot();
        var editor = new TextEditor { Text = "visible text", WordWrap = false };
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(60));
        editor.LocalStyle.Set(LayoutProperties.MarginLeft, 320d);
        editor.LocalStyle.Set(StyleProperties.Transform, new TransformList(
            TransformOperation.Translate(TransformLength.Pixels(-200), TransformLength.Pixels(0))));
        root.AddChild(editor);

        using var coordinator = new ControlCoordinator(root, static () => { }, prepareEditor: Prepare);
        coordinator.Update(new LogicalBounds(0, 0, 300, 100));

        Assert.That(coordinator.TryGetDisplayPlacement(editor, out LogicalBounds displayed, out _), Is.True);
        Assert.That(displayed.X, Is.EqualTo(120));
        Assert.That(displayed.Right, Is.EqualTo(220));

        coordinator.Update(new LogicalBounds(0, 0, 150, 100));
        Assert.That(coordinator.TryGetTextPointerAutoScrollPlacement(editor,
            out _, out LogicalBounds sourceClip), Is.True);
        Assert.That(sourceClip, Is.EqualTo(new LogicalBounds(320, 0, 30, 60)));

        coordinator.Update(new LogicalBounds(0, 0, 300, 100));
        Assert.That(coordinator.TryGetTextPointerAutoScrollPlacement(editor,
            out _, out sourceClip), Is.True);
        Assert.That(sourceClip, Is.EqualTo(new LogicalBounds(320, 0, 100, 60)));
    }

    private static string LongDocument(int lineCount = 20) =>
        string.Join('\n', Enumerable.Range(0, lineCount).Select(index => $"line{index:0000}"));

    private static (TextEditor Editor, ControlCoordinator Coordinator) CreateLaidOutEditorForDrag(string text)
    {
        var editor = new TextEditor
        {
            Text = text,
            WordWrap = false,
            ShowVerticalScrollBar = true,
            ShowHorizontalScrollBar = true
        };
        editor.LocalStyle.Set(StyleProperties.TextEditorFrameWidth, 0d);
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(100));
        var root = new UiRoot();
        root.AddChild(editor);
        var coordinator = new ControlCoordinator(root, static () => { }, prepareEditor: Prepare);
        coordinator.Update(new LogicalBounds(0, 0, 200, 200));
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(editor), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(editor, out LogicalBounds placement, out _), Is.True);
        Assert.That(placement, Is.EqualTo(new LogicalBounds(0, 0, 120, 100)));
        return (editor, coordinator);
    }

    private static void AssertSelectionMatchesText(TextEditor editor, string text)
    {
        Assert.That(editor.Text, Is.EqualTo(text));
        Assert.That(editor.SelectionStart, Is.GreaterThanOrEqualTo(0));
        Assert.That(editor.SelectionLength, Is.GreaterThan(0));
        Assert.That(editor.SelectionStart + editor.SelectionLength, Is.LessThanOrEqualTo(text.Length));
    }

    [Test]
    public void Dragging_selection_below_editor_scrolls_vertically_within_document_range()
    {
        const int lineLength = 200;
        const int anchor = 2 * (lineLength + 1) + 2;
        const int expectedCaret = 12 * (lineLength + 1) + 10;
        string text = string.Join('\n', Enumerable.Range(0, 100)
            .Select(index => $"L{index:0000}" + new string('x', lineLength - 5)));
        var (editor, coordinator) = CreateLaidOutEditorForDrag(text);
        using (coordinator)
        {
            Assert.That(coordinator.PointerPressed(20, 20), Is.True);
            Assert.That(coordinator.HasEditorMouseInteraction, Is.True);
            Assert.That(editor.Caret, Is.EqualTo(anchor));
            Assert.That(editor.SelectionLength, Is.Zero);
            double horizontalBefore = editor.AccessibilityHorizontalScroll;
            double verticalBefore = editor.AccessibilityVerticalScroll;
            double outsideX = 80;
            double outsideY = 125;
            Assert.That(outsideX, Is.LessThan(200));
            Assert.That(outsideY, Is.LessThan(200));

            coordinator.PointerMoved(outsideX, outsideY);
            Assert.That(editor.Caret, Is.EqualTo(expectedCaret));
            Assert.That(editor.SelectionStart, Is.EqualTo(anchor));
            Assert.That(editor.SelectionLength, Is.EqualTo(expectedCaret - anchor));
            using (ControlFrame prepared = coordinator.Capture()) { }

            double maximumVertical = Math.Max(0, editor.AccessibilityGeometry!.ContentHeight -
                editor.TextViewportHeight(new LogicalBounds(0, 0, 120, 100), editor.ScrollBarMetrics));
            Assert.That(maximumVertical, Is.GreaterThan(0));
            Assert.That(editor.AccessibilityVerticalScroll, Is.GreaterThan(verticalBefore));
            Assert.That(editor.AccessibilityVerticalScroll, Is.LessThanOrEqualTo(maximumVertical));
            Assert.That(editor.AccessibilityHorizontalScroll, Is.EqualTo(horizontalBefore));

            // Release maps the pointer again after scrolling. The fixture uses ten units per line.
            int releaseLine = (int)Math.Floor((outsideY + editor.AccessibilityVerticalScroll) / 10);
            int releaseCaret = releaseLine * (lineLength + 1) + 10;
            coordinator.PointerReleased(outsideX, outsideY);
            AssertSelectionMatchesText(editor, text);
            Assert.That((editor.SelectionAnchor, editor.CaretIndex), Is.EqualTo((anchor, releaseCaret)));
            Assert.That(coordinator.HasEditorMouseInteraction, Is.False);
            Assert.That(coordinator.HasInputOwner, Is.False);
            Assert.That(coordinator.TryGetTextEditorSelectionGesture(editor, out _), Is.False);

            Assert.That(coordinator.PointerPressed(20, 20), Is.True);
            Assert.That(coordinator.HasEditorMouseInteraction, Is.True);
            coordinator.PointerReleased(20, 20);
            Assert.That(coordinator.HasInputOwner, Is.False);
        }
    }

    [Test]
    public void Dragging_selection_right_of_editor_scrolls_horizontally_within_line_range()
    {
        const int lineLength = 200;
        const int anchor = 2 * (lineLength + 1) + 2;
        const int expectedCaret = 2 * (lineLength + 1) + 18;
        string text = string.Join('\n', Enumerable.Range(0, 100)
            .Select(index => $"L{index:0000}" + new string('x', lineLength - 5)));
        var (editor, coordinator) = CreateLaidOutEditorForDrag(text);
        using (coordinator)
        {
            Assert.That(coordinator.PointerPressed(20, 20), Is.True);
            Assert.That(coordinator.HasEditorMouseInteraction, Is.True);
            Assert.That(editor.Caret, Is.EqualTo(anchor));
            Assert.That(editor.SelectionLength, Is.Zero);
            double horizontalBefore = editor.AccessibilityHorizontalScroll;
            double verticalBefore = editor.AccessibilityVerticalScroll;
            double outsideX = 145;
            double outsideY = 25;
            Assert.That(outsideX, Is.LessThan(200));
            Assert.That(outsideY, Is.LessThan(200));

            coordinator.PointerMoved(outsideX, outsideY);
            Assert.That(editor.Caret, Is.EqualTo(expectedCaret));
            Assert.That(editor.SelectionStart, Is.EqualTo(anchor));
            Assert.That(editor.SelectionLength, Is.EqualTo(expectedCaret - anchor));
            using (ControlFrame prepared = coordinator.Capture()) { }

            double maximumHorizontal = Math.Max(0, editor.AccessibilityGeometry!.ContentWidth -
                editor.TextViewportWidth(new LogicalBounds(0, 0, 120, 100), editor.ScrollBarMetrics));
            Assert.That(maximumHorizontal, Is.GreaterThan(0));
            Assert.That(editor.AccessibilityHorizontalScroll, Is.GreaterThan(horizontalBefore));
            Assert.That(editor.AccessibilityHorizontalScroll, Is.LessThanOrEqualTo(maximumHorizontal));
            Assert.That(editor.AccessibilityVerticalScroll, Is.EqualTo(verticalBefore));

            // The fixed-width fixture places caret stops eight units apart.
            int releaseColumn = (int)Math.Round((outsideX + editor.AccessibilityHorizontalScroll) / 8);
            int releaseCaret = 2 * (lineLength + 1) + releaseColumn;
            coordinator.PointerReleased(outsideX, outsideY);
            AssertSelectionMatchesText(editor, text);
            Assert.That((editor.SelectionAnchor, editor.CaretIndex), Is.EqualTo((anchor, releaseCaret)));
            Assert.That(coordinator.HasEditorMouseInteraction, Is.False);
            Assert.That(coordinator.HasInputOwner, Is.False);
            Assert.That(coordinator.TryGetTextEditorSelectionGesture(editor, out _), Is.False);

            Assert.That(coordinator.PointerPressed(20, 20), Is.True);
            Assert.That(coordinator.HasEditorMouseInteraction, Is.True);
            coordinator.PointerReleased(20, 20);
            Assert.That(coordinator.HasInputOwner, Is.False);
        }
    }

    [Test]
    public void Focused_paste_refuses_when_host_focus_changes_during_legacy_reconciliation()
    {
        bool armed = false;
        bool focusChangedDuringArrange = false;
        ControlCoordinator? activeCoordinator = null;
        Action arrange = () =>
        {
            if (!armed) return;
            armed = false;
            focusChangedDuringArrange = true;
            activeCoordinator!.SetKeyboardFocus(false);
            activeCoordinator.SetKeyboardFocus(true);
        };
        var (editor, coordinator) = CreateEditor("hello", seedPointerClick: false, arrange: arrange);
        using (coordinator)
        {
            activeCoordinator = coordinator;
            editor.Select(1, 2);
            armed = true;
            editor.WordWrap = true;
            int readCalls = 0;

            Assert.That(coordinator.ClipboardKeyPressed(EditorKey.Paste,
                _ => readCalls++, null), Is.False);

            Assert.That(focusChangedDuringArrange, Is.True);
            Assert.That(armed, Is.False);
            Assert.That(readCalls, Is.Zero);
            Assert.That(coordinator.HasKeyboardFocus, Is.True);
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(editor));
            Assert.That(editor.Text, Is.EqualTo("hello"));
            Assert.That(editor.SelectionStart, Is.EqualTo(1));
            Assert.That(editor.SelectionLength, Is.EqualTo(2));
        }
    }

    [Test]
    public void Focused_paste_refuses_when_focus_changes_during_geometry_preparation()
    {
        bool armed = false;
        bool focusChangedDuringPreparation = false;
        ControlCoordinator? activeCoordinator = null;
        TextEditorGeometryPreparer prepare = (text, fontSize, availableWidth, wrap, weight, boldRuns, fontFamily, _) =>
        {
            if (armed)
            {
                armed = false;
                focusChangedDuringPreparation = true;
                activeCoordinator!.SetKeyboardFocus(false);
                activeCoordinator.SetKeyboardFocus(true);
            }
            return Prepare(text, fontSize, availableWidth, wrap, weight, boldRuns, fontFamily);
        };
        var (editor, coordinator) = CreateEditor("hello", seedPointerClick: false, prepareEditor: prepare);
        using (coordinator)
        {
            activeCoordinator = coordinator;
            editor.Select(1, 2);
            armed = true;
            editor.WordWrap = true;
            int readCalls = 0;

            Assert.That(coordinator.ClipboardKeyPressed(EditorKey.Paste,
                _ => readCalls++, null), Is.False);

            Assert.That(focusChangedDuringPreparation, Is.True);
            Assert.That(armed, Is.False);
            Assert.That(readCalls, Is.Zero);
            Assert.That(coordinator.HasKeyboardFocus, Is.True);
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(editor));
            Assert.That(editor.Text, Is.EqualTo("hello"));
            Assert.That(editor.SelectionStart, Is.EqualTo(1));
            Assert.That(editor.SelectionLength, Is.EqualTo(2));
        }
    }

    [Test]
    public void Authored_scroll_metrics_capture_geometry_and_reset_without_changing_selection()
    {
        const double width = 120;
        const double height = 100;
        string document = string.Join('\n', Enumerable.Repeat(new string('x', 200), 100));
        var editor = new TextEditor
        {
            Text = document,
            ShowVerticalScrollBar = true,
            ShowHorizontalScrollBar = true
        };
        editor.LocalStyle.Set(StyleProperties.ScrollBarMinimumThumbLength, 27d);
        editor.LocalStyle.Set(StyleProperties.TextEditorScrollBarGutterWidth, 19d);
        editor.LocalStyle.Set(StyleProperties.TextEditorScrollBarSeparatorWidth, 3d);
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height));
        var root = new UiRoot();
        root.AddChild(editor);
        using var coordinator = new ControlCoordinator(root, () => { }, prepareEditor: Prepare);

        coordinator.Update(new LogicalBounds(0, 0, width, height));
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(editor), Is.True);
        editor.Select(12, 9);
        using (ControlFrame prepared = coordinator.Capture()) { }
        int selectionStart = editor.SelectionStart;
        int selectionLength = editor.SelectionLength;

        Assert.That(editor.ScrollBarMetrics.MinimumThumbLength, Is.EqualTo(27));
        Assert.That(editor.ScrollBarMetrics.GutterWidth, Is.EqualTo(19));
        Assert.That(editor.ScrollBarMetrics.SeparatorWidth, Is.EqualTo(3));
        LogicalBounds outer = new(0, 0, width, height);
        Assert.That(editor.GetTextBounds(outer), Is.EqualTo(new LogicalBounds(1, 1, 99, 79)));
        Assert.That(editor.GetVerticalScrollBarTrackBounds(outer), Is.EqualTo(new LogicalBounds(100, 1, 19, 79)));
        Assert.That(editor.GetHorizontalScrollBarTrackBounds(outer), Is.EqualTo(new LogicalBounds(1, 80, 99, 19)));
        Assert.That(editor.GetSharedScrollBarCornerBounds(outer), Is.EqualTo(new LogicalBounds(100, 80, 19, 19)));

        Assert.That(editor.TryGetScrollBarGeometry(ScrollBarOrientation.Vertical, outer, outer, out var vertical), Is.True);
        Assert.That(editor.TryGetScrollBarGeometry(ScrollBarOrientation.Horizontal, outer, outer, out var horizontal), Is.True);
        Assert.That(ScrollBar.ThumbBounds(vertical.Track, vertical.Extent, vertical.ViewportLength, 0,
            vertical.Orientation, vertical.Metrics.MinimumThumbLength).Height, Is.EqualTo(27));
        Assert.That(ScrollBar.ThumbBounds(horizontal.Track, horizontal.Extent, horizontal.ViewportLength, 0,
            horizontal.Orientation, horizontal.Metrics.MinimumThumbLength).Width, Is.EqualTo(27));
        Assert.That(vertical.Track.Height, Is.GreaterThan(27));
        Assert.That(horizontal.Track.Width, Is.GreaterThan(27));

        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(30));
        coordinator.Update(outer);
        using (ControlFrame prepared = coordinator.Capture()) { }
        Assert.That(root.TryGetLayoutBounds(editor, out LayoutBox shortEditorBox), Is.True);
        LogicalBounds shortEditorBounds = shortEditorBox.BorderBox;
        Assert.That(shortEditorBounds, Is.EqualTo(new LogicalBounds(0, 0, 120, 30)));
        Assert.That(editor.TryGetScrollBarGeometry(ScrollBarOrientation.Vertical, shortEditorBounds, shortEditorBounds,
            out vertical), Is.True);
        Assert.That(vertical.Track.Height, Is.EqualTo(9));
        Assert.That(ScrollBar.ThumbBounds(vertical.Track, vertical.Extent, vertical.ViewportLength, 0,
            vertical.Orientation, vertical.Metrics.MinimumThumbLength).Height, Is.EqualTo(9));

        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height));
        coordinator.Update(outer);
        using (ControlFrame prepared = coordinator.Capture()) { }
        Assert.That(editor.TryGetScrollBarGeometry(ScrollBarOrientation.Vertical, outer, outer, out vertical), Is.True);
        Assert.That(vertical.Track.Height, Is.EqualTo(79));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            editor.LocalStyle.Set(StyleProperties.ScrollBarMinimumThumbLength, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            editor.LocalStyle.Set(StyleProperties.TextEditorScrollBarGutterWidth, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            editor.LocalStyle.Set(StyleProperties.TextEditorScrollBarSeparatorWidth, double.PositiveInfinity));
        Assert.That(editor.ScrollBarMetrics.MinimumThumbLength, Is.EqualTo(27));
        Assert.That(editor.ScrollBarMetrics.GutterWidth, Is.EqualTo(19));
        Assert.That(editor.ScrollBarMetrics.SeparatorWidth, Is.EqualTo(3));

        Assert.That(editor.LocalStyle.Clear(StyleProperties.ScrollBarMinimumThumbLength), Is.True);
        Assert.That(editor.LocalStyle.Clear(StyleProperties.TextEditorScrollBarGutterWidth), Is.True);
        Assert.That(editor.LocalStyle.Clear(StyleProperties.TextEditorScrollBarSeparatorWidth), Is.True);
        coordinator.Update(outer);
        using (ControlFrame prepared = coordinator.Capture()) { }

        Assert.That(editor.ScrollBarMetrics.MinimumThumbLength, Is.EqualTo(24));
        Assert.That(editor.ScrollBarMetrics.GutterWidth, Is.EqualTo(14));
        Assert.That(editor.ScrollBarMetrics.SeparatorWidth, Is.EqualTo(1));
        Assert.That(editor.GetTextBounds(outer), Is.EqualTo(new LogicalBounds(1, 1, 104, 84)));
        Assert.That(editor.GetVerticalScrollBarTrackBounds(outer), Is.EqualTo(new LogicalBounds(105, 1, 14, 84)));
        Assert.That(editor.GetHorizontalScrollBarTrackBounds(outer), Is.EqualTo(new LogicalBounds(1, 85, 104, 14)));
        Assert.That(editor.GetSharedScrollBarCornerBounds(outer), Is.EqualTo(new LogicalBounds(105, 85, 14, 14)));
        Assert.That(editor.SelectionStart, Is.EqualTo(selectionStart));
        Assert.That(editor.SelectionLength, Is.EqualTo(selectionLength));

        Assert.That(editor.TryGetScrollBarGeometry(ScrollBarOrientation.Vertical, outer, outer, out vertical), Is.True);
        Assert.That(editor.TryGetScrollBarGeometry(ScrollBarOrientation.Horizontal, outer, outer, out horizontal), Is.True);
        Assert.That(ScrollBar.ThumbBounds(vertical.Track, vertical.Extent, vertical.ViewportLength, 0,
            vertical.Orientation, vertical.Metrics.MinimumThumbLength).Height, Is.EqualTo(24));
        Assert.That(ScrollBar.ThumbBounds(horizontal.Track, horizontal.Extent, horizontal.ViewportLength, 0,
            horizontal.Orientation, horizontal.Metrics.MinimumThumbLength).Width, Is.EqualTo(24));
    }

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
    public void TransformedVerticalThumbDragUpdatesAndReleasesAtDisplayedCoordinates()
    {
        using var root = new UiRoot();
        var editor = new TextEditor
        {
            Text = LongDocument(),
            WordWrap = false,
            ShowVerticalScrollBar = true,
            ShowHorizontalScrollBar = true
        };
        editor.LocalStyle.Set(StyleProperties.TextEditorFrameWidth, 0d);
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(100));
        editor.LocalStyle.Set(StyleProperties.Transform, new TransformList(
            TransformOperation.Translate(TransformLength.Pixels(120), TransformLength.Pixels(35)),
            TransformOperation.Scale(1.5)));
        root.AddChild(editor);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareEditor: Prepare);
        coordinator.Update(new LogicalBounds(0, 0, 320, 180));
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(editor), Is.True);

        using (ControlFrame prepared = coordinator.Capture()) { }
        LogicalBounds sourceBounds = coordinator.GetContentBounds(editor);
        Assert.That(editor.TryGetScrollBarGeometry(ScrollBarOrientation.Vertical, sourceBounds,
            sourceBounds, out var geometry), Is.True);
        LogicalBounds thumb = ScrollBar.ThumbBounds(geometry.Track, geometry.Extent, geometry.ViewportLength,
            0, geometry.Orientation, geometry.Metrics.MinimumThumbLength);
        var transform = coordinator.GetDisplayTransform(editor);
        (double startX, double startY) = transform.Map(thumb.X + thumb.Width / 2, thumb.Y + thumb.Height / 2);
        double travel = geometry.TrackLength - thumb.Height;
        (double moveX, double moveY) = transform.Map(thumb.X + thumb.Width / 2,
            thumb.Y + thumb.Height / 2 + travel / 4);
        (double releaseX, double releaseY) = transform.Map(thumb.X + thumb.Width / 2,
            thumb.Y + thumb.Height / 2 + travel / 2);
        double verticalBefore = editor.AccessibilityVerticalScroll;

        Assert.That(coordinator.PointerPressed(startX, startY), Is.True);
        Assert.That(coordinator.HasInputOwner, Is.True);
        coordinator.PointerMoved(moveX, moveY);
        double range = geometry.Extent - geometry.ViewportLength;
        Assert.That(editor.AccessibilityVerticalScroll, Is.EqualTo(verticalBefore + range / 4).Within(1));
        coordinator.PointerReleased(releaseX, releaseY);

        Assert.That(editor.AccessibilityVerticalScroll, Is.EqualTo(verticalBefore + range / 2).Within(1));
        Assert.That(coordinator.HasInputOwner, Is.False);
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
    public void Wheel_keeps_stock_scrolling_available_during_a_held_text_selection()
    {
        var (editor, coordinator) = CreateEditor(LongDocument(), seedPointerClick: false);
        using (coordinator)
        {
            double before = editor.AccessibilityVerticalScroll;
            Assert.That(coordinator.PointerPressed(20, 20), Is.True);
            coordinator.PointerMoved(20, 30);

            coordinator.PointerWheel(20, 20, horizontal: 0, vertical: -1);

            Assert.That(editor.AccessibilityVerticalScroll, Is.GreaterThan(before));
            coordinator.PointerReleased(20, 30);
        }
    }

    [Test]
    public void Public_wheel_owner_receives_normalised_facts_and_handled_input_skips_all_default_scroll()
    {
        var root = new UiRoot();
        UiElement outer = Block(height: 80);
        outer.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        UiElement scrollContent = Block();
        var editor = new TextEditor { Text = LongDocument(), ShowVerticalScrollBar = true, ShowHorizontalScrollBar = true };
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        UiElement filler = Block(width: 120, height: 200);
        scrollContent.AddChild(editor);
        scrollContent.AddChild(filler);
        outer.AddChild(scrollContent);
        root.AddChild(outer);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareEditor: Prepare);
        var viewport = new LogicalBounds(0, 0, 120, 80);
        coordinator.Update(viewport);
        Assert.That(coordinator.TryGetDisplayPlacement(editor, out _, out LogicalBounds clip), Is.True);
        LogicalBounds content = coordinator.GetContentBounds(editor);
        double x = content.X + 5, y = content.Y + 6;
        Assert.That(clip.Contains(x, y), Is.True);

        var observed = new List<UiPointerWheelEventArgs>();
        EventHandler<UiPointerWheelEventArgs> handler = (_, args) =>
        {
            observed.Add(args);
            args.Handled = observed.Count == 1;
        };
        editor.PointerWheel += handler;

        coordinator.PointerWheelDistance(x, y, horizontalDistance: -3, verticalDistance: 14,
            shift: true, control: true, alt: true, super: false);
        Assert.That(observed, Has.Count.EqualTo(1));
        Assert.That(observed[0].X, Is.EqualTo(5));
        Assert.That(observed[0].Y, Is.EqualTo(6));
        Assert.That(observed[0].HorizontalDelta, Is.EqualTo(-3));
        Assert.That(observed[0].VerticalDelta, Is.EqualTo(14));
        Assert.That(observed[0].Unit, Is.EqualTo(PointerWheelDeltaUnit.LogicalPixels));
        Assert.That(observed[0].Shift, Is.True);
        Assert.That(observed[0].Control, Is.True);
        Assert.That(observed[0].Alt, Is.True);
        Assert.That(observed[0].Super, Is.False);
        Assert.That(editor.AccessibilityVerticalScroll, Is.Zero);
        Assert.That(editor.AccessibilityHorizontalScroll, Is.Zero);
        Assert.That(outer.ScrollOffsetY, Is.Zero,
            "A handled event must not fall through to editor or ancestor scrolling.");

        coordinator.PointerWheel(x, y, horizontal: 1, vertical: -2, control: true);
        Assert.That(observed, Has.Count.EqualTo(2));
        Assert.That(observed[1].HorizontalDelta, Is.EqualTo(-1));
        Assert.That(observed[1].VerticalDelta, Is.EqualTo(2));
        Assert.That(observed[1].Unit, Is.EqualTo(PointerWheelDeltaUnit.Detents));
        Assert.That(observed[1].Control, Is.True);
        Assert.That(editor.AccessibilityVerticalScroll, Is.GreaterThan(0),
            "An unhandled event retains the existing editor scroll route.");
        Assert.That(outer.ScrollOffsetY, Is.Zero);

        editor.IsEnabled = false;
        coordinator.Update(viewport);
        int offersBeforeDisabledWheel = observed.Count;
        double editorOffsetBeforeDisabledWheel = editor.AccessibilityVerticalScroll;
        coordinator.PointerWheelDistance(x, y, 0, 24);
        coordinator.Update(viewport);
        Assert.That(observed, Has.Count.EqualTo(offersBeforeDisabledWheel),
            "A disabled editor does not receive the new public event.");
        Assert.That(editor.AccessibilityVerticalScroll, Is.EqualTo(editorOffsetBeforeDisabledWheel),
            "A disabled TextEditor does not change its own scroll offset.");
        Assert.That(outer.ScrollOffsetY, Is.EqualTo(24),
            "A disabled TextEditor declines its own scroll and lets the scrollable parent handle the wheel.");
        editor.PointerWheel -= handler;
    }

    [Test]
    public void Wheel_callback_removing_its_target_does_not_offer_input_to_the_replacement()
    {
        var root = new UiRoot();
        UiElement outer = Block(height: 80);
        outer.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        UiElement scrollContent = Block();
        var original = new TextEditor { Text = LongDocument() };
        original.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        original.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        original.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        var successor = new TextEditor { Text = LongDocument() };
        successor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        successor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        successor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        scrollContent.AddChild(original);
        scrollContent.AddChild(Block(width: 120, height: 200));
        outer.AddChild(scrollContent);
        root.AddChild(outer);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareEditor: Prepare);
        coordinator.Update(new LogicalBounds(0, 0, 120, 80));
        Assert.That(coordinator.TryGetDisplayPlacement(original, out LogicalBounds placement, out _), Is.True);
        int originalOffers = 0, successorOffers = 0;
        original.PointerWheel += (_, _) =>
        {
            originalOffers++;
            scrollContent.RemoveChild(original);
            scrollContent.InsertChild(0, successor);
        };
        successor.PointerWheel += (_, _) => successorOffers++;

        coordinator.PointerWheelDistance(placement.X + 5, placement.Y + 5, 0, 24);

        Assert.That(originalOffers, Is.EqualTo(1));
        Assert.That(successorOffers, Is.Zero);
        Assert.That(outer.ScrollOffsetY, Is.Zero,
            "The admitted event belongs to the original hit; its replacement must not receive the old wheel operation.");
    }

    [Test]
    public void Wheel_uses_the_nearest_explicit_owner_even_when_only_the_override_handles_it()
    {
        var (outer, inner, button, current, bounds) = CreateScrollableWheelOwnerFixture();
        using var coordinator = current;
        outer.OwnsHit = hit => ReferenceEquals(hit, button);
        inner.OwnsHit = hit => ReferenceEquals(hit, button);
        inner.OnWheel = args => args.Handled = true;

        coordinator.PointerWheelDistance(bounds.X + 5, bounds.Y + 5, 0, 20);

        coordinator.Update(new LogicalBounds(0, 0, 120, 80));
        Assert.That(inner.QueryCount, Is.EqualTo(1));
        Assert.That(inner.OfferCount, Is.EqualTo(1));
        Assert.That(outer.QueryCount, Is.Zero, "The nearest explicit owner stops the ancestor walk.");
        Assert.That(outer.OfferCount, Is.Zero);
        Assert.That(outer.ScrollOffsetY, Is.Zero);
    }

    [Test]
    public void Wheel_false_initial_owner_query_that_removes_the_hit_cancels_stock_defaults()
    {
        var fixture = CreateScrollableWheelOwnerFixture();
        using var coordinator = fixture.Coordinator;
        UiElement outer = fixture.Outer;
        WheelOwnerElement owner = fixture.Owner;
        Button button = fixture.Hit;
        owner.OwnsHit = hit =>
        {
            Assert.That(hit, Is.SameAs(button));
            owner.RemoveChild(button);
            return false;
        };

        coordinator.PointerWheelDistance(fixture.HitBounds.X + 5, fixture.HitBounds.Y + 5, 0, 20);

        Assert.That(owner.QueryCount, Is.EqualTo(1));
        Assert.That(owner.OfferCount, Is.Zero);
        Assert.That(outer.ScrollOffsetY, Is.Zero,
            "An invalidating false answer must not continue into the original scroll route.");
    }

    [Test]
    public void Wheel_recheck_rejects_a_changed_claim_without_detaching_the_hit()
    {
        var fixture = CreateScrollableWheelOwnerFixture();
        using var coordinator = fixture.Coordinator;
        UiElement outer = fixture.Outer;
        WheelOwnerElement owner = fixture.Owner;
        Button button = fixture.Hit;
        bool claimsHit = true;
        owner.OwnsHit = hit => ReferenceEquals(hit, button) && claimsHit;
        owner.OnWheel = _ => claimsHit = false;

        coordinator.PointerWheelDistance(fixture.HitBounds.X + 5, fixture.HitBounds.Y + 5, 0, 20);

        Assert.That(owner.QueryCount, Is.EqualTo(2));
        Assert.That(owner.OfferCount, Is.EqualTo(1));
        Assert.That(button.Parent, Is.SameAs(owner));
        Assert.That(outer.ScrollOffsetY, Is.Zero,
            "A different current recipient rejects the unhandled wheel instead of retargeting it.");
    }

    [TestCase(1)]
    [TestCase(2)]
    public void Wheel_owner_query_that_settles_a_new_layout_stops_at_that_query(int moveOnQuery)
    {
        var fixture = CreateScrollableWheelOwnerFixture();
        using var coordinator = fixture.Coordinator;
        var viewport = new LogicalBounds(0, 0, 120, 80);
        double oldX = fixture.HitBounds.X + 5;
        double oldY = fixture.HitBounds.Y + 5;
        fixture.Owner.OwnsHit = hit =>
        {
            if (fixture.Owner.QueryCount == moveOnQuery)
            {
                fixture.Hit.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(88));
                fixture.Hit.LocalStyle.Set(LayoutProperties.MarginLeft, 32d);
                coordinator.Update(viewport);
            }
            return ReferenceEquals(hit, fixture.Hit);
        };

        coordinator.PointerWheelDistance(oldX, oldY, 0, 20);

        coordinator.Update(viewport);
        Assert.That(fixture.Owner.QueryCount, Is.EqualTo(moveOnQuery));
        Assert.That(coordinator.TryGetDisplayPlacement(fixture.Hit, out LogicalBounds movedBounds, out _), Is.True);
        Assert.That(movedBounds.X, Is.GreaterThan(fixture.HitBounds.X));
        Assert.That(movedBounds.Contains(oldX, oldY), Is.False);
        Assert.That(fixture.Owner.OfferCount, Is.EqualTo(moveOnQuery - 1),
            "A query that replaces the completed layout must not offer input using the old hit.");
        Assert.That(fixture.Outer.ScrollOffsetY, Is.Zero,
            "Stale input must not continue into the scroll route after the owner query settles layout.");
    }

    [Test]
    public void Wheel_recheck_stops_after_owner_query_invalidates_the_hit()
    {
        var fixture = CreateScrollableWheelOwnerFixture();
        using var coordinator = fixture.Coordinator;
        UiElement outer = fixture.Outer;
        WheelOwnerElement owner = fixture.Owner;
        Button button = fixture.Hit;
        owner.OwnsHit = hit =>
        {
            if (owner.QueryCount == 2) owner.RemoveChild(button);
            return ReferenceEquals(hit, button);
        };

        coordinator.PointerWheelDistance(fixture.HitBounds.X + 5, fixture.HitBounds.Y + 5, 0, 20);

        Assert.That(owner.QueryCount, Is.EqualTo(2));
        Assert.That(owner.OfferCount, Is.EqualTo(1));
        Assert.That(outer.ScrollOffsetY, Is.Zero,
            "Invalidation during the pre-default query cancels the original wheel operation.");
    }

    [Test]
    public void Wheel_unhandled_owner_keeps_default_scrolling_after_a_paint_refresh()
    {
        var fixture = CreateScrollableWheelOwnerFixture();
        using var coordinator = fixture.Coordinator;
        UiElement outer = fixture.Outer;
        WheelOwnerElement owner = fixture.Owner;
        Button button = fixture.Hit;
        owner.OwnsHit = hit => ReferenceEquals(hit, button);
        owner.OnWheel = _ => owner.RefreshPaint();

        coordinator.PointerWheelDistance(fixture.HitBounds.X + 5, fixture.HitBounds.Y + 5, 0, 20);
        coordinator.Update(new LogicalBounds(0, 0, 120, 80));

        Assert.That(owner.QueryCount, Is.EqualTo(2));
        Assert.That(owner.OfferCount, Is.EqualTo(1));
        Assert.That(outer.ScrollOffsetY, Is.EqualTo(20));
    }

    [Test]
    public void Wheel_is_offered_to_a_plain_element_hit_in_its_padding()
    {
        var root = new UiRoot();
        UiElement panel = Block(width: 120, height: 80);
        panel.LocalStyle.Set(LayoutProperties.PaddingTop, 16);
        root.AddChild(panel);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareEditor: Prepare);
        coordinator.Update(new LogicalBounds(0, 0, 120, 80));
        Assert.That(coordinator.TryGetLayoutPlacementForOwner(panel, candidate: null,
            out LayoutBox panelBox, out LogicalBounds clip), Is.True);
        double x = panelBox.BorderBox.X + 5, y = panelBox.BorderBox.Y + 5;
        Assert.That(clip.Contains(x, y), Is.True);

        UiPointerWheelEventArgs? observed = null;
        panel.PointerWheel += (_, args) => observed = args;
        coordinator.PointerWheelDistance(x, y, horizontalDistance: 2, verticalDistance: -6);

        Assert.That(observed, Is.Not.Null,
            "A UiElement under the pointer must receive wheel input even when there is no Control hit.");
        Assert.That(observed!.X, Is.EqualTo(x - panelBox.ContentBox.X));
        Assert.That(observed.Y, Is.EqualTo(y - panelBox.ContentBox.Y));
        Assert.That(observed.HorizontalDelta, Is.EqualTo(2));
        Assert.That(observed.VerticalDelta, Is.EqualTo(-6));
        Assert.That(observed.Unit, Is.EqualTo(PointerWheelDeltaUnit.LogicalPixels));
    }

    [Test]
    public void Wheel_unhandled_event_rechecks_native_admission_before_stock_scrolling()
    {
        var root = new UiRoot();
        UiElement outer = Block(height: 80);
        outer.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        UiElement scrollContent = Block();
        var editor = new TextEditor { Text = LongDocument(), ShowVerticalScrollBar = true };
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        scrollContent.AddChild(editor);
        scrollContent.AddChild(Block(width: 120, height: 200));
        outer.AddChild(scrollContent);
        root.AddChild(outer);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareEditor: Prepare);
        coordinator.Update(new LogicalBounds(0, 0, 120, 80));
        Assert.That(coordinator.TryGetDisplayPlacement(editor, out LogicalBounds bounds, out _), Is.True);
        bool hostAdmitted = true;
        int offers = 0;
        editor.PointerWheel += (_, _) => { offers++; hostAdmitted = false; };

        coordinator.PointerWheelDistance(bounds.X + 5, bounds.Y + 5, 0, 24,
            nativeEligibility: () => hostAdmitted);

        Assert.That(offers, Is.EqualTo(1));
        Assert.That(editor.AccessibilityVerticalScroll, Is.Zero);
        Assert.That(outer.ScrollOffsetY, Is.Zero,
            "A handler that opens a modal or closes the window must not fall through to the original stock scroll.");
    }

    [Test]
    public void Wheel_subscribers_clear_when_owned_resource_release_throws()
    {
        var editor = new ThrowingReleaseTextEditor();
        editor.PointerWheel += static (_, _) => { };
        Assert.That(typeof(UiElement).GetField("_pointerWheel",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(editor), Is.Not.Null);

        Assert.Throws<InvalidOperationException>(editor.Dispose);

        Assert.That(typeof(UiElement).GetField("_pointerWheel",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(editor), Is.Null);
    }

    [Test]
    public void Short_or_disabled_editor_yields_wheel_to_scrollable_parent()
    {
        var root = new UiRoot();
        UiElement outer = Block(height: 80);
        outer.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        UiElement content = Block();
        var editor = new TextEditor { Text = "one", ShowVerticalScrollBar = true };
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        UiElement filler = Block(120, 200);
        content.AddChild(editor);
        content.AddChild(filler);
        outer.AddChild(content);
        root.AddChild(outer);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareEditor: Prepare);
        var viewport = new LogicalBounds(0, 0, 120, 80);
        coordinator.Update(viewport);
        Assert.That(outer.ScrollOffsetY, Is.Zero);
        (double X, double Y) EditorPoint()
        {
            Assert.That(coordinator.TryGetDisplayPlacement(editor, out LogicalBounds editorBounds, out LogicalBounds editorClip,
                requireEnabled: false), Is.True);
            LogicalBounds textBounds = editor.GetTextBounds(editorBounds);
            double x = textBounds.X + 4, y = textBounds.Y + 2;
            Assert.That(editorClip.Contains(x, y), Is.True);
            return (x, y);
        }
        void ResetOuterScroll()
        {
            outer.ScrollTo(0);
            coordinator.Update(viewport);
            Assert.That(outer.ScrollOffsetY, Is.Zero);
        }

        (double editorX, double editorY) = EditorPoint();
        coordinator.PointerWheel(editorX, editorY, horizontal: 0, vertical: -1);
        coordinator.Update(viewport);
        Assert.That(editor.AccessibilityVerticalScroll, Is.Zero);
        Assert.That(outer.ScrollOffsetY, Is.EqualTo(48));

        ResetOuterScroll();
        (editorX, editorY) = EditorPoint();
        coordinator.PointerWheelDistance(editorX, editorY, 0, 24);
        coordinator.Update(viewport);
        Assert.That(editor.AccessibilityVerticalScroll, Is.Zero);
        Assert.That(outer.ScrollOffsetY, Is.EqualTo(24));

        ResetOuterScroll();
        editor.IsEnabled = false;
        coordinator.Update(viewport);
        (editorX, editorY) = EditorPoint();
        coordinator.PointerWheel(editorX, editorY, horizontal: 0, vertical: -1);
        coordinator.Update(viewport);
        Assert.That(editor.AccessibilityVerticalScroll, Is.Zero);
        Assert.That(outer.ScrollOffsetY, Is.EqualTo(48));

        ResetOuterScroll();
        (editorX, editorY) = EditorPoint();
        coordinator.PointerWheelDistance(editorX, editorY, 0, 24);
        coordinator.Update(viewport);
        Assert.That(editor.AccessibilityVerticalScroll, Is.Zero);
        Assert.That(outer.ScrollOffsetY, Is.EqualTo(24));

        ResetOuterScroll();
        Assert.That(coordinator.TryGetDisplayPlacement(filler, out LogicalBounds fillerBounds, out LogicalBounds fillerClip), Is.True);
        double fillerX = fillerBounds.X + 10;
        double fillerY = fillerBounds.Y + 10;
        Assert.That(fillerClip.Contains(fillerX, fillerY), Is.True);
        coordinator.PointerWheelDistance(fillerX, fillerY, 0, 24);
        coordinator.Update(viewport);
        Assert.That(outer.ScrollOffsetY, Is.EqualTo(24));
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
    public void MultilineEditorEnterInsertsANewlineWithoutGrantingTheFormDefault()
    {
        var (editor, coordinator) = CreateEditor("before", seedPointerClick: false);
        using (coordinator)
        {
            editor.Select(editor.Text.Length, 0);
            var submit = new NativeTextBoxSubmitIntent(IsRepeat: false, Shift: false, Control: false,
                Alt: false, Super: false, LevelThree: false);

            Assert.That(coordinator.HandleFocusedKey(EditorKey.Enter, out bool defaultActionEligible,
                repeat: false, shift: false, control: false, alt: false, super: false, shortcut: false,
                nativeSubmitIntent: submit), Is.True);

            Assert.That(editor.Text, Is.EqualTo("before\n"));
            Assert.That(defaultActionEligible, Is.False,
                "A multiline editor handles Enter as text rather than offering the form default.");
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
    public void Held_selection_motionInvalidatesWhenTheSameBoundaryMovesToTheNextWrappedLine()
    {
        TextEditorGeometryPreparer prepareWrappedBoundary = (text, fontSize, _, _, _, _, _, _) =>
        {
            Assert.That(text, Is.EqualTo("ab"));
            const double lineHeight = 10;
            const double cellWidth = 8;
            return new TextEditorGeometry(fontSize, lineHeight, cellWidth,
            [
                new TextEditorLineGeometry(0, 1, 1, 8, cellWidth, [0, 1], [0, cellWidth], []),
                new TextEditorLineGeometry(1, 2, 2, 18, cellWidth, [1, 2], [0, cellWidth], [])
            ]);
        };
        int invalidations = 0;
        var (editor, coordinator) = CreateEditor("ab", wrap: true, seedPointerClick: false,
            changed: () => invalidations++, blockLayout: true, prepareEditor: prepareWrappedBoundary);
        using (coordinator)
        {
            Assert.That(coordinator.TryGetDisplayPlacement(editor, out LogicalBounds placement, out _), Is.True);
            LogicalBounds textBounds = editor.GetTextBounds(placement);
            const double lineHeight = 10;
            const double sharedBoundaryX = 8;
            double upperLineX = textBounds.X + sharedBoundaryX;
            double upperLineY = textBounds.Y + 1;
            double lowerLineX = textBounds.X;
            double lowerLineY = upperLineY + lineHeight;

            Assert.That(coordinator.PointerPressed(upperLineX, upperLineY), Is.True);
            Assert.That(coordinator.HasEditorMouseInteraction, Is.True);
            Assert.That(coordinator.IsCurrentTextEditorMouseInteraction(editor), Is.True);
            Assert.That(editor.Caret, Is.EqualTo(1));
            Assert.That(editor.SelectionStart, Is.EqualTo(1));
            Assert.That(editor.SelectionLength, Is.Zero);
            Assert.That(editor.AccessibilityCaretVisualLine, Is.EqualTo(0));

            coordinator.PointerMoved(upperLineX, upperLineY);
            invalidations = 0;
            int caret = editor.Caret;
            int selectionStart = editor.SelectionStart;
            int selectionLength = editor.SelectionLength;
            double horizontalScroll = editor.AccessibilityHorizontalScroll;
            double verticalScroll = editor.AccessibilityVerticalScroll;

            coordinator.PointerMoved(lowerLineX, lowerLineY);

            Assert.That(editor.Caret, Is.EqualTo(caret));
            Assert.That(editor.SelectionStart, Is.EqualTo(selectionStart));
            Assert.That(editor.SelectionLength, Is.EqualTo(selectionLength));
            Assert.That(editor.AccessibilityCaretVisualLine, Is.EqualTo(1));
            Assert.That(editor.AccessibilityHorizontalScroll, Is.EqualTo(horizontalScroll));
            Assert.That(editor.AccessibilityVerticalScroll, Is.EqualTo(verticalScroll));
            Assert.That(invalidations, Is.GreaterThan(0));
            Assert.That(coordinator.HasEditorMouseInteraction, Is.True);
            Assert.That(coordinator.IsCurrentTextEditorMouseInteraction(editor), Is.True);

            coordinator.PointerReleased(lowerLineX, lowerLineY);
            Assert.That(coordinator.HasEditorMouseInteraction, Is.False);
            Assert.That(coordinator.IsCurrentTextEditorMouseInteraction(editor), Is.False);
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
        root.AddChild(textBox);
        using var coordinator = new ControlCoordinator(root, () => invalidations++, prepareTextBox: PrepareTextBox);
        coordinator.Update(new LogicalBounds(0, 0, 120, 32));
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(textBox), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(textBox, out LogicalBounds placement, out _), Is.True);
        Assert.That(placement.Width, Is.EqualTo(120));
        Assert.That(placement.Height, Is.EqualTo(32));

        LogicalBounds content = coordinator.GetContentBounds(textBox);
        double downX = content.X + textBox.TextInsetFor(content.Width) + 2;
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

    [Test]
    public void TextBoxClickFollowsCaretAndWordSelectionButNotPointerMovementOrOutsideRelease()
    {
        var textBox = new TextBox { Text = "hello world" };
        textBox.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        textBox.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        textBox.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        var root = new UiRoot();
        root.AddChild(textBox);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareTextBox: PrepareTextBox);
        coordinator.Update(new LogicalBounds(0, 0, 120, 32));
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(textBox), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(textBox, out LogicalBounds placement, out _), Is.True);

        LogicalBounds content = coordinator.GetContentBounds(textBox);
        double x = content.X + textBox.TextInsetFor(content.Width) + 18;
        double y = placement.Y + 12;
        var observedSelections = new List<(int Caret, int Start, int Length)>();
        textBox.Click += (_, _) => observedSelections.Add((textBox.Caret, textBox.SelectionStart, textBox.SelectionLength));

        Assert.That(coordinator.PointerPressed(x, y,
            clickInfo: new PointerClickInfo(100, 500, 8, 8, x, y)), Is.True);
        coordinator.PointerMoved(x + 1, y);
        coordinator.PointerReleased(x + 1, y);

        Assert.That(observedSelections, Has.Count.EqualTo(1));
        Assert.That(observedSelections[0].Caret, Is.EqualTo(textBox.Caret));

        Assert.That(coordinator.PointerPressed(x, y,
            clickInfo: new PointerClickInfo(200, 500, 8, 8, x, y)), Is.True);
        coordinator.PointerReleased(x, y);

        Assert.That(observedSelections, Has.Count.EqualTo(2));
        Assert.That(observedSelections[1].Start, Is.Zero);
        Assert.That(observedSelections[1].Length, Is.EqualTo(5));

        double plainClickX = x + 40;
        Assert.That(coordinator.PointerPressed(plainClickX, y), Is.True);
        coordinator.PointerReleased(plainClickX, y);

        Assert.That(observedSelections, Has.Count.EqualTo(3), "A stationary click does not need word-click metadata.");
        Assert.That(observedSelections[2].Caret, Is.EqualTo(textBox.Caret));

        Assert.That(coordinator.PointerPressed(plainClickX, y), Is.True);
        coordinator.PointerMoved(plainClickX + 20, y);
        coordinator.PointerMoved(plainClickX, y);
        coordinator.PointerReleased(plainClickX, y);

        Assert.That(observedSelections, Has.Count.EqualTo(3), "A drag that returns to its starting point is not a click.");

        Assert.That(coordinator.PointerPressed(x, y), Is.True);
        coordinator.PointerReleased(content.Right + 10, y);

        Assert.That(observedSelections, Has.Count.EqualTo(3), "Release outside the TextBox does not raise Click.");
    }
    [Test]
    public void TextEditorWordClickSelectsOnSecondRootClickAndReleaseUsesItsFinalPoint()
    {
        const string text = "alpha beta";
        var (editor, coordinator) = CreateEditor(text, seedPointerClick: false, blockLayout: true);
        var selectionChanges = new List<TextSelectionChangedEventArgs>();
        editor.SelectionChanged += (_, args) => selectionChanges.Add(args);
        using (coordinator)
        {
            Assert.That(coordinator.TryGetDisplayPlacement(editor, out LogicalBounds placement, out _), Is.True);
            editor.PrepareGeometry(placement, Prepare);
            LogicalBounds textBounds = editor.GetTextBounds(placement);
            double wordClickX = textBounds.X + 36;
            double y = textBounds.Y + 5;
            double belowDocumentY = placement.Y + editor.AccessibilityGeometry!.ContentHeight + editor.FrameWidth + 1;
            Assert.That(editor.TryGetWordRangeAtPointer(wordClickX, belowDocumentY, placement, out _, out _), Is.False);
            string original = editor.Text;

            Assert.That(coordinator.PointerPressed(wordClickX, y,
                clickInfo: new PointerClickInfo(100, 500, 4, 4)), Is.True);
            coordinator.PointerReleased(wordClickX, y);
            Assert.That(coordinator.HasInputOwner, Is.False);

            Assert.That(coordinator.PointerPressed(wordClickX, y,
                clickInfo: new PointerClickInfo(200, 500, 4, 4)), Is.True);
            coordinator.PointerReleased(wordClickX, y);

            Assert.That(editor.SelectionStart, Is.EqualTo(0));
            Assert.That(editor.SelectionLength, Is.EqualTo(5));
            Assert.That(editor.Text, Is.EqualTo(original));
            Assert.That(coordinator.HasInputOwner, Is.False);
            Assert.That(coordinator.HasEditorMouseInteraction, Is.False);
            int changesBeforeDrag = selectionChanges.Count;

            double dragStartX = textBounds.X + 8;
            double intermediateX = textBounds.X + 24;
            double releaseX = textBounds.X + 32;
            Assert.That(coordinator.PointerPressed(dragStartX, y), Is.True);
            Assert.That(selectionChanges, Has.Count.EqualTo(changesBeforeDrag + 1));
            Assert.That((selectionChanges[^1].OldAnchor, selectionChanges[^1].OldCaret,
                selectionChanges[^1].NewAnchor, selectionChanges[^1].NewCaret), Is.EqualTo((0, 5, 1, 1)));
            coordinator.PointerMoved(intermediateX, y);
            Assert.That(selectionChanges, Has.Count.EqualTo(changesBeforeDrag + 2));
            Assert.That((selectionChanges[^1].OldAnchor, selectionChanges[^1].OldCaret,
                selectionChanges[^1].NewAnchor, selectionChanges[^1].NewCaret), Is.EqualTo((1, 1, 1, 3)));
            coordinator.PointerReleased(releaseX, y);

            Assert.That(editor.SelectionStart, Is.EqualTo(1));
            Assert.That(editor.SelectionLength, Is.EqualTo(3));
            Assert.That(selectionChanges, Has.Count.EqualTo(changesBeforeDrag + 3));
            Assert.That((selectionChanges[^1].OldAnchor, selectionChanges[^1].OldCaret,
                selectionChanges[^1].NewAnchor, selectionChanges[^1].NewCaret), Is.EqualTo((1, 3, 1, 4)));
            Assert.That(editor.Text, Is.EqualTo(original));
            Assert.That(coordinator.HasInputOwner, Is.False);
            Assert.That(coordinator.HasEditorMouseInteraction, Is.False);
        }
    }

    [Test]
    public void TextBoxWordClickSelectsOnSecondRootClickAndReleaseUsesItsFinalPoint()
    {
        const string text = "alpha beta";
        var textBox = new TextBox { Text = text };
        var selectionChanges = new List<TextSelectionChangedEventArgs>();
        textBox.SelectionChanged += (_, args) => selectionChanges.Add(args);
        textBox.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        textBox.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        textBox.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        using var root = new UiRoot();
        root.AddChild(textBox);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareTextBox: PrepareTextBox);
        coordinator.Update(new LogicalBounds(0, 0, 120, 32));
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(textBox), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(textBox, out _, out _), Is.True,
            "The test uses the normally prepared visible TextBox before deriving its content hit origin.");
        LogicalBounds content = coordinator.GetContentBounds(textBox);
        double wordClickX = content.X + 36;
        double y = content.Y + content.Height / 2;

        Assert.That(coordinator.PointerPressed(wordClickX, y,
            clickInfo: new PointerClickInfo(100, 500, 4, 4)), Is.True);
        coordinator.PointerReleased(wordClickX, y);
        Assert.That(coordinator.HasInputOwner, Is.False);

        Assert.That(coordinator.PointerPressed(wordClickX, y,
            clickInfo: new PointerClickInfo(200, 500, 4, 4)), Is.True);
        coordinator.PointerReleased(wordClickX, y);

        Assert.That(textBox.SelectionStart, Is.EqualTo(0));
        Assert.That(textBox.SelectionLength, Is.EqualTo(5));
        Assert.That(textBox.Text, Is.EqualTo(text));
        Assert.That(coordinator.HasInputOwner, Is.False);
        Assert.That(coordinator.HasMouseInteraction, Is.False);
        int changesBeforeDrag = selectionChanges.Count;

        double dragStartX = content.X + 8;
        double intermediateX = content.X + 24;
        double releaseX = content.X + 32;
        Assert.That(coordinator.PointerPressed(dragStartX, y), Is.True);
        Assert.That(selectionChanges, Has.Count.EqualTo(changesBeforeDrag + 1));
        Assert.That((selectionChanges[^1].OldAnchor, selectionChanges[^1].OldCaret,
            selectionChanges[^1].NewAnchor, selectionChanges[^1].NewCaret), Is.EqualTo((0, 5, 1, 1)));
        coordinator.PointerMoved(intermediateX, y);
        Assert.That(selectionChanges, Has.Count.EqualTo(changesBeforeDrag + 2));
        Assert.That((selectionChanges[^1].OldAnchor, selectionChanges[^1].OldCaret,
            selectionChanges[^1].NewAnchor, selectionChanges[^1].NewCaret), Is.EqualTo((1, 1, 1, 3)));
        coordinator.PointerReleased(releaseX, y);

        Assert.That(textBox.SelectionStart, Is.EqualTo(1));
        Assert.That(textBox.SelectionLength, Is.EqualTo(3));
        Assert.That(selectionChanges, Has.Count.EqualTo(changesBeforeDrag + 3));
        Assert.That((selectionChanges[^1].OldAnchor, selectionChanges[^1].OldCaret,
            selectionChanges[^1].NewAnchor, selectionChanges[^1].NewCaret), Is.EqualTo((1, 3, 1, 4)));
        Assert.That(textBox.Text, Is.EqualTo(text));
        Assert.That(coordinator.HasInputOwner, Is.False);
        Assert.That(coordinator.HasMouseInteraction, Is.False);
    }

    [Test]
    public void TextBoxAndTextEditorWordClicksUseWindowToleranceUnderDisplayScale()
    {
        (double Scale, double LocalDistance, bool SelectsWord)[] cases =
        [
            (1, 12, false),
            (2, 6, false),
            (2, 4, true),
            (0.5, 12, true)
        ];

        foreach ((double scale, double localDistance, bool selectsWord) in cases)
        {
            Assert.That(TextBoxSelectsWordAfterDoubleClick(scale, localDistance), Is.EqualTo(selectsWord),
                $"TextBox scale {scale} and local distance {localDistance}.");
            Assert.That(TextEditorSelectsWordAfterDoubleClick(scale, localDistance), Is.EqualTo(selectsWord),
                $"TextEditor scale {scale} and local distance {localDistance}.");
        }

        Assert.That(TextBoxSelectsWordAfterDoubleClick(2, 0, localMoveY: 4.5), Is.False);
        Assert.That(TextEditorSelectsWordAfterDoubleClick(2, 0, localMoveY: 4.5), Is.False);
    }

    private static bool TextBoxSelectsWordAfterDoubleClick(double scale, double localDistance,
        double? localMoveY = null)
    {
        var textBox = new TextBox { Text = "alpha beta" };
        textBox.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        textBox.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        textBox.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        textBox.LocalStyle.Set(StyleProperties.Transform, new TransformList(
            TransformOperation.Translate(TransformLength.Pixels(120), TransformLength.Pixels(80)),
            TransformOperation.Scale(scale)));
        using var root = new UiRoot();
        root.AddChild(textBox);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareTextBox: PrepareTextBox);
        coordinator.Update(new LogicalBounds(0, 0, 400, 200));
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(textBox), Is.True);

        LogicalBounds content = coordinator.GetContentBounds(textBox);
        DisplayTransform transform = coordinator.GetDisplayTransform(textBox);
        (double firstX, double y) = transform.Map(content.X + 20, content.Y + content.Height / 2);
        if (localMoveY is { } moveY)
        {
            (double movedX, double movedY) = transform.Map(content.X + 20, content.Y + content.Height / 2 + moveY);
            Assert.That(coordinator.PointerPressed(firstX, y, clickInfo: new PointerClickInfo(100, 500, 8, 8)), Is.True);
            coordinator.PointerMoved(movedX, movedY);
            coordinator.PointerReleased(movedX, movedY);
            Assert.That(coordinator.PointerPressed(firstX, y, clickInfo: new PointerClickInfo(200, 500, 8, 8)), Is.True);
            coordinator.PointerReleased(firstX, y);
            return textBox.SelectionLength == 5;
        }
        (double secondX, double secondY) = transform.Map(content.X + 20 + localDistance,
            content.Y + content.Height / 2);
        Assert.That(coordinator.PointerPressed(firstX, y, clickInfo: new PointerClickInfo(100, 500, 8, 8)), Is.True);
        coordinator.PointerReleased(firstX, y);
        Assert.That(coordinator.PointerPressed(secondX, secondY, clickInfo: new PointerClickInfo(200, 500, 8, 8)), Is.True,
            $"Scale {scale}, local distance {localDistance}, points ({firstX}, {y}) and ({secondX}, {secondY}).");
        coordinator.PointerReleased(secondX, secondY);
        return textBox.SelectionLength == 5;
    }

    private static bool TextEditorSelectsWordAfterDoubleClick(double scale, double localDistance,
        double? localMoveY = null)
    {
        var (editor, coordinator) = CreateEditor("alpha beta", seedPointerClick: false, blockLayout: true);
        using (coordinator)
        {
        editor.LocalStyle.Set(StyleProperties.Transform, new TransformList(
                TransformOperation.Translate(TransformLength.Pixels(120), TransformLength.Pixels(80)),
                TransformOperation.Scale(scale)));
            coordinator.Update(new LogicalBounds(0, 0, 400, 200));
            coordinator.SetKeyboardFocus(true);
            Assert.That(coordinator.SetKeyboardTarget(editor), Is.True);

            LogicalBounds content = coordinator.GetContentBounds(editor);
            LogicalBounds text = editor.GetTextBounds(content);
            DisplayTransform transform = coordinator.GetDisplayTransform(editor);
            (double firstX, double y) = transform.Map(text.X + 24, text.Y + 5);
            if (localMoveY is { } moveY)
            {
                (double movedX, double movedY) = transform.Map(text.X + 24, text.Y + 5 + moveY);
                Assert.That(coordinator.PointerPressed(firstX, y, clickInfo: new PointerClickInfo(100, 500, 8, 8)), Is.True);
                coordinator.PointerMoved(movedX, movedY);
                coordinator.PointerReleased(movedX, movedY);
                Assert.That(coordinator.PointerPressed(firstX, y, clickInfo: new PointerClickInfo(200, 500, 8, 8)), Is.True);
                coordinator.PointerReleased(firstX, y);
                return editor.SelectionLength == 5;
            }
            (double secondX, double secondY) = transform.Map(text.X + 24 + localDistance, text.Y + 5);
            Assert.That(coordinator.PointerPressed(firstX, y, clickInfo: new PointerClickInfo(100, 500, 8, 8)), Is.True,
                $"TextEditor scale {scale}, first point ({firstX}, {y}), text bounds {text}.");
            coordinator.PointerReleased(firstX, y);
            Assert.That(coordinator.PointerPressed(secondX, secondY, clickInfo: new PointerClickInfo(200, 500, 8, 8)), Is.True);
            coordinator.PointerReleased(secondX, secondY);
            return editor.SelectionLength == 5;
        }
    }

    private static UiElement Block(double? width = null, double? height = null)
    {
        var element = new UiElement();
        element.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        if (width.HasValue) element.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width.Value));
        if (height.HasValue) element.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height.Value));
        return element;
    }
}
