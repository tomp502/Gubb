using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class InteractionLifetimeTests
{
    private static readonly LogicalBounds Viewport = new(0, 0, 480, 260);

    [Test]
    public void Failed_layout_preparation_discards_hidden_and_throwing_grids_once_and_retries()
    {
        using var root = new UiRoot();
        var hiddenGrid = new LayoutPreparationGrid();
        var throwingGrid = new LayoutPreparationGrid();
        root.AddChild(hiddenGrid);
        root.AddChild(throwingGrid);

        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareInline: MeasureInline, measureText: MeasureText);
        coordinator.Update(Viewport);

        Assert.That(root.TryGetLayoutBounds(hiddenGrid, out LayoutBox previousHiddenGridLayout), Is.True);
        Assert.That(root.TryGetLayoutBounds(throwingGrid, out LayoutBox previousThrowingGridLayout), Is.True);

        int hiddenPreparesBeforeFailure = hiddenGrid.PrepareCount;
        int hiddenDiscardsBeforeFailure = hiddenGrid.DiscardCount;
        int throwingDiscardsBeforeFailure = throwingGrid.DiscardCount;
        hiddenGrid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
        throwingGrid.ThrowOnPrepare = true;

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => coordinator.Update(Viewport))!;
        Assert.That(error.Message, Is.EqualTo("controlled layout preparation failure"));
        Assert.That(hiddenGrid.PrepareCount, Is.EqualTo(hiddenPreparesBeforeFailure),
            "The hidden grid is registered for cleanup without running preparation.");
        Assert.That(hiddenGrid.DiscardCount - hiddenDiscardsBeforeFailure, Is.EqualTo(1));
        Assert.That(throwingGrid.DiscardCount - throwingDiscardsBeforeFailure, Is.EqualTo(1));
        Assert.That(root.TryGetLayoutBounds(hiddenGrid, out LayoutBox retainedHiddenGridLayout), Is.True);
        Assert.That(retainedHiddenGridLayout, Is.EqualTo(previousHiddenGridLayout));
        Assert.That(root.TryGetLayoutBounds(throwingGrid, out LayoutBox retainedThrowingGridLayout), Is.True);
        Assert.That(retainedThrowingGridLayout, Is.EqualTo(previousThrowingGridLayout));

        throwingGrid.ThrowOnPrepare = false;
        coordinator.Update(Viewport);

        Assert.That(root.TryGetLayoutBounds(hiddenGrid, out _), Is.False);
        Assert.That(root.TryGetLayoutBounds(throwingGrid, out _), Is.True);
        Assert.That(hiddenGrid.DiscardCount - hiddenDiscardsBeforeFailure, Is.EqualTo(1));
        Assert.That(throwingGrid.DiscardCount - throwingDiscardsBeforeFailure, Is.EqualTo(1));
    }

    [Test]
    public void Pending_grid_scroll_survives_tree_change_and_owner_removal_before_refresh()
    {
        using var root = new UiRoot();
        var scrollingGrid = MakeScrollableGrid();
        using var removedGrid = MakeScrollableGrid();
        CheckBox checkBox = MakeCheckBox();
        root.AddChild(scrollingGrid);
        root.AddChild(checkBox);

        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareInline: MeasureInline, measureText: MeasureText);
        coordinator.Update(Viewport);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(checkBox), Is.True);

        scrollingGrid.TestingRowsViewport.ScrollTo(64);
        Assert.That(scrollingGrid.HasPendingLayoutStyleReuse, Is.True,
            "a settled single grid can prepare reuse for its rows viewport scroll");

        root.AddChild(removedGrid);
        Assert.That(scrollingGrid.HasPendingLayoutStyleReuse, Is.False,
            "an unrelated insertion cancels reuse before the new owner is in the refreshed tree");
        coordinator.Update(Viewport);
        Assert.That(scrollingGrid.TestingVerticalOffset, Is.EqualTo(64).Within(0.01));

        scrollingGrid.TestingRowsViewport.ScrollTo(96);
        Assert.That(scrollingGrid.TestingVerticalOffset, Is.EqualTo(64).Within(0.01),
            "the second scroll remains pending until the owner is removed and the tree refreshes");
        Assert.That(root.RemoveChild(removedGrid), Is.True);
        root.AddChild(MakeActionButton());
        coordinator.Update(Viewport);

        Assert.That(scrollingGrid.TestingVerticalOffset, Is.EqualTo(96).Within(0.01));
        Assert.That(removedGrid.Parent, Is.Null);
        Assert.That(root.TryGetLayoutBounds(removedGrid, out _), Is.False);
        Assert.That(scrollingGrid.TryGetTestingCell(3, 0, out Control? visibleCell, out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(visibleCell!, out LogicalBounds visibleCellBounds,
            out LogicalBounds visibleCellClip), Is.True);
        Assert.That(visibleCellBounds.Intersects(visibleCellClip), Is.True);
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(checkBox));

        coordinator.SpacePressed(isRepeat: false);
        coordinator.SpaceReleased();

        Assert.That(checkBox.IsChecked, Is.True,
            "the focused control must receive the next key after the removed layout owner is retired");
    }

    private static DataGrid MakeScrollableGrid()
    {
        var grid = new DataGrid([new DataGridColumn("Value", 120)],
            Enumerable.Range(0, 20).Select(index => (IReadOnlyList<string>)[$"row {index}"]));
        grid.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(180));
        grid.SetAllocatedHeight(80);
        return grid;
    }

    [Test]
    public void Matching_checkbox_pointer_down_and_up_toggles_once()
    {
        using var root = new UiRoot();
        CheckBox checkBox = MakeCheckBox();
        root.AddChild(checkBox);
        using var coordinator = new ControlCoordinator(root, () => { }, prepareInline: MeasureInline, measureText: MeasureText);
        coordinator.Update(Viewport);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(checkBox), Is.True);
        var changes = new List<bool>();
        checkBox.CheckedChanged += (_, args) => changes.Add(args.IsChecked);
        (double x, double y) = Centre(coordinator, checkBox);

        Assert.That(coordinator.PointerPressed(x, y), Is.True);
        Assert.That(checkBox.IsInputPressPressed, Is.True);
        Assert.That(checkBox.IsChecked, Is.False);
        coordinator.PointerReleased(x, y);

        Assert.That(checkBox.IsInputPressPressed, Is.False);
        Assert.That(checkBox.IsChecked, Is.True);
        Assert.That(changes, Is.EqualTo(new[] { true }));
    }

    [TestCase("focus-transfer")]
    [TestCase("detach")]
    [TestCase("successor")]
    public void Pressed_clear_callback_retires_old_checkbox_release_and_successor_works(string mutation)
    {
        using var root = new UiRoot();
        CheckBox checkBox = MakeCheckBox();
        CheckBox? successor = mutation == "successor" ? null : MakeCheckBox();
        root.AddChild(checkBox);
        if (successor is not null) root.AddChild(successor);

        bool watchPressedClear = false;
        bool callbackEntered = false;
        bool focusTransferred = false;
        ControlCoordinator coordinator = null!;
        coordinator = new ControlCoordinator(root, () => { }, prepareInline: MeasureInline, measureText: MeasureText,
            classifiedChanged: (node, kind) =>
            {
                if (!watchPressedClear || callbackEntered || !ReferenceEquals(node, checkBox) ||
                    kind != UiChangeKind.State || checkBox.IsInputPressPressed)
                    return;

                callbackEntered = true;
                if (mutation == "focus-transfer")
                    focusTransferred = coordinator!.SetKeyboardTarget(successor!);
                else
                {
                    Assert.That(root.RemoveChild(checkBox), Is.True);
                    if (mutation == "successor")
                    {
                        successor = MakeCheckBox();
                        root.AddChild(successor);
                    }
                }
            });
        using (coordinator)
        {
            coordinator.Update(Viewport);
            coordinator.SetKeyboardFocus(true);
            Assert.That(coordinator.SetKeyboardTarget(checkBox), Is.True);
            var originalChanges = new List<bool>();
            checkBox.CheckedChanged += (_, args) => originalChanges.Add(args.IsChecked);
            (double x, double y) = Centre(coordinator, checkBox);

            Assert.That(coordinator.PointerPressed(x, y), Is.True);
            Assert.That(checkBox.IsInputPressPressed, Is.True);
            watchPressedClear = true;
            coordinator.PointerReleased(x, y);

            Assert.That(callbackEntered, Is.True);
            Assert.That(checkBox.IsChecked, Is.False);
            Assert.That(originalChanges, Is.Empty, "The old matching release is inert after the pressed-clear callback changes ownership.");
            if (mutation == "focus-transfer")
            {
                Assert.That(focusTransferred, Is.True);
                Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(successor));
            }
            else
            {
                Assert.That(checkBox.Parent, Is.Null);
                Assert.That(checkBox.IsAttached, Is.False);
            }

            coordinator.Update(Viewport);
            Assert.That(successor, Is.Not.Null);
            coordinator.SetKeyboardFocus(true);
            Assert.That(coordinator.SetKeyboardTarget(successor!), Is.True);
            var successorChanges = new List<bool>();
            successor!.CheckedChanged += (_, args) => successorChanges.Add(args.IsChecked);
            (double successorX, double successorY) = Centre(coordinator, successor);
            Assert.That(coordinator.PointerPressed(successorX, successorY), Is.True);
            coordinator.PointerReleased(successorX, successorY);

            Assert.That(successor.IsChecked, Is.True);
            Assert.That(successorChanges, Is.EqualTo(new[] { true }));
            Assert.That(checkBox.IsChecked, Is.False);
            Assert.That(originalChanges, Is.Empty);
        }
    }

    private static CheckBox MakeCheckBox()
    {
        var checkBox = new CheckBox();
        checkBox.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        checkBox.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        checkBox.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        return checkBox;
    }

    [Test]
    public void Refused_pointer_press_does_not_cancel_the_next_click_after_its_target_is_removed()
    {
        using var root = new UiRoot();
        var inert = new InertPressSurface();
        Button button = MakeActionButton();
        root.AddChild(inert);
        root.AddChild(button);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareInline: MeasureInline, measureText: MeasureText);
        coordinator.Update(Viewport);
        int clicks = 0;
        button.Click += (_, _) => clicks++;

        (double inertX, double inertY) = Centre(coordinator, inert);
        coordinator.PointerPressed(inertX, inertY);
        coordinator.PointerReleased(inertX, inertY);
        ControlCoordinator.InputOwner ownerAfterRefusedPress = coordinator.CurrentInputOwner;
        ControlCoordinator.DisableRevisionStamp? stampAfterRefusedPress = coordinator.ActiveInputDisableStampForOwner;
        Assert.That(root.RemoveChild(inert), Is.True);
        coordinator.Update(Viewport);

        (double buttonX, double buttonY) = Centre(coordinator, button);
        long revisionBeforeMoves = coordinator.InputRevision;
        coordinator.PointerMoved(buttonX, buttonY);
        long revisionAfterFirstMove = coordinator.InputRevision;
        coordinator.PointerMoved(buttonX, buttonY);
        long revisionAfterSecondMove = coordinator.InputRevision;
        coordinator.PointerPressed(buttonX, buttonY);
        coordinator.PointerReleased(buttonX, buttonY);

        Assert.Multiple(() =>
        {
            Assert.That(ownerAfterRefusedPress, Is.EqualTo(ControlCoordinator.InputOwner.None));
            Assert.That(stampAfterRefusedPress, Is.Null);
            Assert.That(revisionAfterFirstMove, Is.EqualTo(revisionBeforeMoves));
            Assert.That(revisionAfterSecondMove, Is.EqualTo(revisionBeforeMoves));
            Assert.That(coordinator.ActiveInputDisableStampForOwner, Is.Null);
            Assert.That(clicks, Is.EqualTo(1));
        });
    }

    [Test]
    public void Refused_space_on_a_focused_inert_control_does_not_leave_an_active_stamp()
    {
        using var root = new UiRoot();
        var inert = new InertPressSurface();
        Button next = MakeActionButton();
        root.AddChild(inert);
        root.AddChild(next);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareInline: MeasureInline, measureText: MeasureText);
        coordinator.Update(Viewport);
        int clicks = 0;
        next.Click += (_, _) => clicks++;
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(inert), Is.True);

        coordinator.SpacePressed(isRepeat: false);

        Assert.Multiple(() =>
        {
            Assert.That(coordinator.CurrentInputOwner, Is.EqualTo(ControlCoordinator.InputOwner.None));
            Assert.That(coordinator.ActiveInputDisableStampForOwner, Is.Null);
        });

        (double x, double y) = Centre(coordinator, next);
        coordinator.PointerPressed(x, y);
        coordinator.PointerReleased(x, y);
        Assert.That(clicks, Is.EqualTo(1));
    }

    [Test]
    public void Nested_press_during_admission_keeps_the_nested_button_as_the_owner()
    {
        using var root = new UiRoot();
        Button nestedButton = MakeActionButton();
        (double nestedX, double nestedY) = (0, 0);
        var inert = new NestedAdmissionSurface();
        root.AddChild(inert);
        root.AddChild(nestedButton);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareInline: MeasureInline, measureText: MeasureText);
        coordinator.Update(Viewport);
        int clicks = 0;
        nestedButton.Click += (_, _) => clicks++;
        (nestedX, nestedY) = Centre(coordinator, nestedButton);
        (double inertX, double inertY) = Centre(coordinator, inert);
        inert.NestedPress = () => coordinator.PointerPressed(nestedX, nestedY);

        coordinator.PointerPressed(inertX, inertY);

        ControlCoordinator.DisableRevisionStamp? activeStamp = coordinator.ActiveInputDisableStampForOwner;
        Assert.Multiple(() =>
        {
            Assert.That(inert.AdmissionCount, Is.EqualTo(1));
            Assert.That(coordinator.CurrentInputOwner, Is.EqualTo(ControlCoordinator.InputOwner.Mouse));
            Assert.That(nestedButton.IsPressed, Is.True);
            Assert.That(activeStamp is { IsCurrent: true }, Is.True);
        });

        coordinator.PointerReleased(nestedX, nestedY);

        Assert.Multiple(() =>
        {
            Assert.That(clicks, Is.EqualTo(1));
            Assert.That(coordinator.ActiveInputDisableStampForOwner, Is.Null);
        });
    }

    [Test]
    public void Accepted_pointer_press_is_not_resurrected_after_disable_and_reenable()
    {
        using var root = new UiRoot();
        Button button = MakeActionButton();
        root.AddChild(button);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareInline: MeasureInline, measureText: MeasureText);
        coordinator.Update(Viewport);
        int clicks = 0;
        button.Click += (_, _) => clicks++;
        (double x, double y) = Centre(coordinator, button);

        coordinator.PointerPressed(x, y);
        Assert.That(coordinator.CurrentInputOwner, Is.EqualTo(ControlCoordinator.InputOwner.Mouse));
        button.IsEnabled = false;
        button.IsEnabled = true;
        coordinator.PointerReleased(x, y);

        coordinator.PointerPressed(x, y);
        coordinator.PointerReleased(x, y);

        Assert.That(clicks, Is.EqualTo(1));
        Assert.That(button.IsPressed, Is.False);
    }

    private static Button MakeActionButton()
    {
        var button = new Button("Next");
        button.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        button.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        button.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        return button;
    }

    private sealed class InertPressSurface : Control, IControlPointerGestureTarget
    {
        internal InertPressSurface()
        {
            LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
            LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        }

        internal override UiElement? ResolveInputFocusTarget() => this;

        public bool HasPointerPressedHandler => false;
        public void RaisePointerPressed(double x, double y) { }
        public void RaisePointerMoved(double x, double y) { }
        public void RaisePointerReleased(double x, double y) { }
        public void RaisePointerCancelled() { }
        internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default) => new RectangleDrawing(default);
    }

    private sealed class NestedAdmissionSurface : Control
    {
        internal int AdmissionCount { get; private set; }
        internal Action NestedPress { get; set; } = static () => { };

        internal NestedAdmissionSurface()
        {
            LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
            LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        }

        internal override UiElement? ResolvePressTarget() => this;

        internal override object? CaptureInputPressAdmission(ControlCoordinator root, bool pointer, double? x, double? y,
            bool shift, bool control, bool alt, bool super)
        {
            AdmissionCount++;
            NestedPress();
            return null;
        }

        internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default) => new RectangleDrawing(default);
    }

    private static (double X, double Y) Centre(ControlCoordinator coordinator, Control control)
    {
        Assert.That(coordinator.TryGetDisplayPlacement(control, out LogicalBounds bounds, out _), Is.True);
        return (bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
    }

    private static TextContentMetrics MeasureText(string text, string? family, double size, bool wrap,
        FontWeight weight = default, object? identity = null, bool includeBaseline = false, TextSpacing spacing = default) =>
        new(text.Length * size * 0.5, text.Length * size * 0.5, size * 1.25);

    private static PreparedInlineTextLayout MeasureInline(IReadOnlyList<InlineTextRun> runs, string? family,
        double size, double width, TextAlignment alignment, WhiteSpaceMode whiteSpace, FontWeight weight, TextSpacing spacing = default) =>
        new(new PreparedTextLayout(size, width, 0, Array.Empty<PreparedTextLine>()),
            new Dictionary<int, IReadOnlyList<LogicalBounds>>());

    private sealed class LayoutPreparationGrid : DataGrid
    {
        internal LayoutPreparationGrid() : base([new DataGridColumn("Value", 120)], [["kept"]])
        {
            LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(180));
            SetAllocatedHeight(80);
        }

        internal bool ThrowOnPrepare { get; set; }
        internal int PrepareCount { get; private set; }
        internal int DiscardCount { get; private set; }

        internal override bool PrepareLayout()
        {
            PrepareCount++;
            bool changed = base.PrepareLayout();
            if (ThrowOnPrepare) throw new InvalidOperationException("controlled layout preparation failure");
            return changed;
        }

        internal override void DiscardPreparedLayout()
        {
            DiscardCount++;
            base.DiscardPreparedLayout();
        }
    }
    private sealed class LayoutCandidateFailureProbe(UiElement viewport, Exception failure) : UiElement
    {
        internal bool Armed { get; set; }
        internal bool SawPendingReveal { get; private set; }

        internal override object? PrepareLayoutCandidateAdjustment(BlockLayoutResult? previous,
            BlockLayoutResult candidate, Control? focusedControl, UiElement? physicalOwner, object? physicalToken)
        {
            if (Armed && viewport.HasScrollOffsetXCandidate &&
                viewport.ScrollOffsetXForLayout > viewport.ScrollOffsetX)
            {
                SawPendingReveal = true;
                Armed = false;
                throw failure;
            }
            return null;
        }
    }

    private sealed class TabsHarness : IDisposable
    {
        internal UiRoot Root { get; } = new();
        internal UiElement FirstPage { get; }
        internal UiElement SecondPage { get; }
        internal UiElement ThirdPage { get; } = new();
        internal TabView Tabs { get; }
        internal ControlCoordinator Coordinator { get; }

        internal void NestTabs()
        {
            Assert.That(Root.RemoveChild(Tabs), Is.True);
            var container = new UiElement();
            container.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            container.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(Viewport.Width));
            container.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(Viewport.Height));
            container.AddChild(Tabs);
            Root.AddChild(container);
            Coordinator.Update(Viewport);
        }

        internal TabsHarness(bool showCloseButtons = false, bool allowReordering = false, int pageCount = 3,
            bool withEditors = false)
        {
            Assert.That(pageCount, Is.InRange(0, 3));
            FirstPage = withEditors ? MakePageEditor("first page text") : new UiElement();
            SecondPage = withEditors ? MakePageEditor("second page text") : new UiElement();
            Tabs = new(new[] { ("One", FirstPage), ("Two", SecondPage), ("Three", ThirdPage) }.Take(pageCount))
            {
                ShowCloseButtons = showCloseButtons,
                AllowReordering = allowReordering
            };
            Tabs.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(Viewport.Width));
            Tabs.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(Viewport.Height));
            Root.AddChild(Tabs);
            Coordinator = new(Root, () => { }, prepareInline: MeasureInline, measureText: MeasureText);
            Coordinator.Update(Viewport);
        }

        private static TextEditor MakePageEditor(string text)
        {
            var editor = new TextEditor { Text = text };
            editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(400));
            editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(80));
            return editor;
        }

        internal (double X, double Y) Centre(Control control)
        {
            Assert.That(Coordinator.TryGetDisplayPlacement(control, out LogicalBounds bounds, out _), Is.True);
            return (bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
        }

        internal Button CloseButton(int index)
        {
            Button? button = Tabs.HeaderRow.InternalChildren.OfType<Button>().SingleOrDefault(candidate =>
                TabView.TryGetCloseButtonOwner(candidate, out TabView owner, out int currentIndex) &&
                ReferenceEquals(owner, Tabs) && currentIndex == index);
            Assert.That(button, Is.Not.Null);
            return button!;
        }

        internal void Click(Control target)
        {
            (double x, double y) = Centre(target);
            Assert.That(Coordinator.PointerPressed(x, y), Is.True);
            Coordinator.PointerReleased(x, y);
        }

        public void Dispose()
        {
            Coordinator.Dispose();
            Root.Dispose();
        }
    }

    [Test]
    public void Clicking_the_selected_tab_keeps_its_editor_focus_and_selection_for_typing()
    {
        using var fixture = new TabsHarness(pageCount: 2, withEditors: true);
        TextEditor firstEditor = (TextEditor)fixture.FirstPage;
        TextEditor secondEditor = (TextEditor)fixture.SecondPage;
        fixture.Coordinator.SetKeyboardFocus(true);
        Assert.That(fixture.Coordinator.SetKeyboardTarget(firstEditor), Is.True);
        firstEditor.Select(6, 4);
        Assert.That(firstEditor.SelectionLength, Is.GreaterThan(0));

        int editorSelectionChanges = 0;
        firstEditor.SelectionChanged += (_, _) => editorSelectionChanges++;
        int tabSelectionChanges = 0;
        fixture.Tabs.SelectionChanged += (_, _) => tabSelectionChanges++;
        var before = CaptureEditorState(fixture, firstEditor);

        (double x, double y) = fixture.Centre(fixture.Tabs.Headers[0]);
        Assert.That(fixture.Coordinator.PointerPressed(x, y), Is.True);
        Assert.That(fixture.Tabs.Headers[0].IsPressed, Is.True);
        var during = CaptureEditorState(fixture, firstEditor);
        Assert.That(during, Is.EqualTo(before));
        fixture.Coordinator.PointerReleased(x, y);
        Assert.That(fixture.Tabs.Headers[0].IsPressed, Is.False);
        var after = CaptureEditorState(fixture, firstEditor);
        Assert.That(after, Is.EqualTo(before));
        Assert.That(tabSelectionChanges, Is.Zero);
        Assert.That(editorSelectionChanges, Is.Zero);

        fixture.Coordinator.InputText("X");

        Assert.That(fixture.Tabs.SelectedPage, Is.SameAs(fixture.FirstPage));
        Assert.That(firstEditor.Text, Is.EqualTo("first X text"));
        Assert.That(secondEditor.Text, Is.EqualTo("second page text"));
        Assert.That(tabSelectionChanges, Is.Zero);
        Assert.That(editorSelectionChanges, Is.EqualTo(1));
    }

    private readonly record struct EditorState(UiElement? FocusedControl, long FocusRevision, int SelectionStart,
        int SelectionLength, int Caret, double HorizontalScroll, double VerticalScroll);

    private static EditorState CaptureEditorState(TabsHarness fixture, TextEditor editor)
    {
        var focus = fixture.Coordinator.CaptureKeyboardFocus();
        return new(focus.Control, focus.FocusRevision, editor.SelectionStart, editor.SelectionLength,
            editor.CaretIndex, editor.AccessibilityHorizontalScroll, editor.AccessibilityVerticalScroll);
    }

    private static StyleDeclaration<T> Declaration<T>(StyleProperty<T> property, T value) =>
        new(property, StyleValue<T>.From(value));

    private static StyleSheet TabHeaderStyle(double width, double height, double margin, double fontSize, double borderWidth,
        double closeWidth, double closeHeight, bool includeCloseWidth = true)
    {
        var closeDeclarations = new List<object>
        {
            Declaration(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox),
            Declaration(LayoutProperties.Height, LayoutLength.Pixels(closeHeight)),
            Declaration(LayoutProperties.MarginLeft, 0d),
            Declaration(LayoutProperties.MarginRight, 0d),
            Declaration(LayoutProperties.MarginTop, 0d),
            Declaration(LayoutProperties.MarginBottom, 0d),
            Declaration(LayoutProperties.BorderLeftWidth, LayoutLength.Pixels(0)),
            Declaration(LayoutProperties.BorderRightWidth, LayoutLength.Pixels(0)),
            Declaration(LayoutProperties.BorderTopWidth, LayoutLength.Pixels(0)),
            Declaration(LayoutProperties.BorderBottomWidth, LayoutLength.Pixels(0))
        };
        if (includeCloseWidth)
            closeDeclarations.Insert(1, Declaration(LayoutProperties.Width, LayoutLength.Pixels(closeWidth)));

        return new([
            new StyleRule(".gubb-tab-header-row > .tab-header",
                Declaration(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox),
                Declaration(LayoutProperties.Width, LayoutLength.Pixels(width)),
                Declaration(LayoutProperties.Height, LayoutLength.Pixels(height)),
                Declaration(LayoutProperties.MarginLeft, margin),
                Declaration(LayoutProperties.MarginRight, margin),
                Declaration(LayoutProperties.MarginTop, 0d),
                Declaration(LayoutProperties.MarginBottom, 0d),
                Declaration(LayoutProperties.BorderLeftWidth, LayoutLength.Pixels(borderWidth)),
                Declaration(LayoutProperties.BorderRightWidth, LayoutLength.Pixels(borderWidth)),
                Declaration(LayoutProperties.BorderTopWidth, LayoutLength.Pixels(borderWidth)),
                Declaration(LayoutProperties.BorderBottomWidth, LayoutLength.Pixels(borderWidth)),
                Declaration(StyleProperties.FontSize, fontSize)),
            new StyleRule(".gubb-tab-header-row > .tab-close-button", closeDeclarations.ToArray())
        ]);
    }

    private static LogicalBounds BorderBounds(UiRoot root, UiElement element)
    {
        Assert.That(root.TryGetLayoutBounds(element, out LayoutBox box), Is.True);
        return box.BorderBox;
    }

    [Test]
    public void NewerSelectionCallbackReplacesPendingKeyboardHeaderFocusAndReveal()
    {
        using var fixture = new TabsHarness();
        fixture.Tabs.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(160));
        fixture.Coordinator.Update(Viewport);
        fixture.Coordinator.SetKeyboardFocus(true);
        Assert.That(fixture.Coordinator.SetKeyboardTarget(fixture.Tabs.Headers[0]), Is.True);

        var changes = new List<(UiElement? Old, UiElement? New)>();
        fixture.Tabs.SelectionChanged += (_, args) =>
        {
            changes.Add((args.OldPage, args.NewPage));
            if (!ReferenceEquals(args.NewPage, fixture.SecondPage)) return;
            fixture.Tabs.SelectedIndex = 2;
            Assert.That(fixture.Coordinator.SetKeyboardTarget(fixture.Tabs.Headers[2]), Is.True);
        };

        Assert.That(fixture.Coordinator.HandleFocusedKey(EditorKey.Right, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);
        fixture.Coordinator.Update(Viewport);

        Assert.That(fixture.Tabs.SelectedIndex, Is.EqualTo(2));
        Assert.That(fixture.Tabs.SelectedPage, Is.SameAs(fixture.ThirdPage));
        Assert.That(changes, Is.EqualTo(new[]
        {
            ((UiElement?)fixture.FirstPage, (UiElement?)fixture.SecondPage),
            ((UiElement?)fixture.SecondPage, (UiElement?)fixture.ThirdPage)
        }));
        Assert.That(fixture.Coordinator.CaptureKeyboardFocus().Control, Is.SameAs(fixture.Tabs.Headers[2]));
        Assert.That(fixture.Tabs.HeaderViewport, Is.Not.Null);
        Assert.That(fixture.Root.TryGetDisplayBounds(fixture.Tabs.HeaderViewport!, out LayoutBox viewportDisplay), Is.True);
        Assert.That(fixture.Root.TryGetDisplayBounds(fixture.Tabs.Headers[2], out LayoutBox selectedDisplay), Is.True);
        Assert.That(selectedDisplay.BorderBox.X, Is.GreaterThanOrEqualTo(viewportDisplay.ContentBox.X));
        Assert.That(selectedDisplay.BorderBox.Right, Is.LessThanOrEqualTo(viewportDisplay.ContentBox.Right));
    }

    [Test]
    public void TabHeaderCss_controls_geometry_priority_reset_and_pointer_selection()
    {
        using var fixture = new TabsHarness(showCloseButtons: true);
        fixture.Root.SetThemeStyleSheets([Gubb.Themes.SuppliedThemes.GubbLight]);
        StyleSheet original = TabHeaderStyle(60, 32, 5, 10, 0, 18, 32);
        fixture.Root.SetStyleSheets([original]);
        fixture.Coordinator.Update(Viewport);

        LogicalBounds first = BorderBounds(fixture.Root, fixture.Tabs.Headers[0]);
        LogicalBounds second = BorderBounds(fixture.Root, fixture.Tabs.Headers[1]);
        LogicalBounds close = BorderBounds(fixture.Root, fixture.CloseButton(0));
        Assert.That(first.Width, Is.EqualTo(60));
        Assert.That(first.Height, Is.EqualTo(32));
        Assert.That(close.Width, Is.EqualTo(18));
        Assert.That(close.Height, Is.EqualTo(32));
        Assert.That(second.X - first.Right, Is.EqualTo(28));

        var changes = new List<(UiElement? Old, UiElement? New)>();
        fixture.Tabs.SelectionChanged += (_, args) => changes.Add((args.OldPage, args.NewPage));
        fixture.Click(fixture.Tabs.Headers[1]);
        Assert.That(fixture.Tabs.SelectedPage, Is.SameAs(fixture.SecondPage));
        Assert.That(changes, Is.EqualTo(new[] { ((UiElement?)fixture.FirstPage, (UiElement?)fixture.SecondPage) }));

        fixture.Root.SetStyleSheets([TabHeaderStyle(90, 40, 7, 20, 2, 22, 40)]);
        fixture.Coordinator.Update(Viewport);
        first = BorderBounds(fixture.Root, fixture.Tabs.Headers[0]);
        second = BorderBounds(fixture.Root, fixture.Tabs.Headers[1]);
        close = BorderBounds(fixture.Root, fixture.CloseButton(0));
        Assert.That(first.Width, Is.EqualTo(90));
        Assert.That(first.Height, Is.EqualTo(40));
        Assert.That(close.Width, Is.EqualTo(22));
        Assert.That(close.Height, Is.EqualTo(40));
        Assert.That(second.X - first.Right, Is.EqualTo(36));
        Assert.That(fixture.Tabs.Headers[0].TryGetEffectiveStyle(StyleProperties.FontSize,
            out EffectiveStyle<double> fontSize), Is.True);
        Assert.That(fontSize.Value, Is.EqualTo(20));
        Assert.That(fixture.Tabs.Headers[0].TryGetEffectiveStyle(LayoutProperties.BorderRightWidth,
            out EffectiveStyle<LayoutLength> border), Is.True);
        Assert.That(border.Value, Is.EqualTo(LayoutLength.Pixels(2)));

        fixture.Tabs.GetHeaderStyle(0).Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        fixture.Coordinator.Update(Viewport);
        Assert.That(BorderBounds(fixture.Root, fixture.Tabs.Headers[0]).Width, Is.EqualTo(100));
        Assert.That(fixture.Tabs.GetHeaderStyle(0).Clear(LayoutProperties.Width), Is.True);
        fixture.Coordinator.Update(Viewport);
        Assert.That(BorderBounds(fixture.Root, fixture.Tabs.Headers[0]).Width, Is.EqualTo(90));

        fixture.Root.SetStyleSheets([original]);
        fixture.Coordinator.Update(Viewport);
        first = BorderBounds(fixture.Root, fixture.Tabs.Headers[0]);
        second = BorderBounds(fixture.Root, fixture.Tabs.Headers[1]);
        close = BorderBounds(fixture.Root, fixture.CloseButton(0));
        Assert.That(first.Width, Is.EqualTo(60));
        Assert.That(first.Height, Is.EqualTo(32));
        Assert.That(close.Width, Is.EqualTo(18));
        Assert.That(second.X - first.Right, Is.EqualTo(28));
        Assert.That(fixture.Tabs.Headers[0].TryGetEffectiveStyle(StyleProperties.FontSize,
            out fontSize), Is.True);
        Assert.That(fontSize.Value, Is.EqualTo(10));
        Assert.That(fixture.Tabs.Headers[0].TryGetEffectiveStyle(LayoutProperties.BorderRightWidth,
            out border), Is.True);
        Assert.That(border.Value, Is.EqualTo(LayoutLength.Pixels(0)));

        fixture.Tabs.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(200));
        fixture.Coordinator.Update(Viewport);
        fixture.Tabs.SelectedIndex = 2;
        fixture.Coordinator.Update(Viewport);
        UiElement headerViewport = fixture.Tabs.HeaderViewport!;
        Assert.That(headerViewport.ScrollOffsetX, Is.GreaterThan(0));
        Assert.That(fixture.Root.TryGetDisplayBounds(headerViewport, out LayoutBox viewportDisplay), Is.True);
        Assert.That(fixture.Root.TryGetDisplayBounds(fixture.Tabs.Headers[2], out LayoutBox selectedDisplay), Is.True);
        Assert.That(selectedDisplay.BorderBox.X, Is.GreaterThanOrEqualTo(viewportDisplay.ContentBox.X));
        Assert.That(selectedDisplay.BorderBox.Right, Is.LessThanOrEqualTo(viewportDisplay.ContentBox.Right));

        fixture.Root.SetStyleSheets([TabHeaderStyle(60, 32, 5, 10, 0, 18, 32, includeCloseWidth: false)]);
        fixture.Coordinator.Update(Viewport);
        Assert.That(BorderBounds(fixture.Root, fixture.Tabs.Headers[0]).Width, Is.EqualTo(60));
        Assert.That(BorderBounds(fixture.Root, fixture.CloseButton(0)).Width, Is.EqualTo(28));
    }

    [TestCase(0, 0d)]
    [TestCase(1, 60d)]
    public void TabNewButton_hidden_and_shown_tracks_empty_or_single_header_content(int pageCount, double expectedExtent)
    {
        using var fixture = new TabsHarness(pageCount: pageCount);
        fixture.Root.SetStyleSheets([TabHeaderStyle(60, 32, 0, 10, 0, 18, 32)]);
        fixture.Tabs.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(180));
        fixture.Tabs.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(100));
        UiElement strip = fixture.Tabs.HeaderStrip!;
        Assert.That(strip.InternalChildren.Count, Is.GreaterThan(2));
        Assert.That(strip.InternalChildren[2], Is.TypeOf<Button>());
        Button newButton = (Button)strip.InternalChildren[2];
        UiElement viewport = fixture.Tabs.HeaderViewport!;
        UiElement? selectedPage = fixture.Tabs.SelectedPage;
        Assert.That(fixture.Tabs.PageCount, Is.EqualTo(pageCount));
        Assert.That(selectedPage, Is.SameAs(pageCount == 0 ? null : fixture.FirstPage));

        fixture.Coordinator.Update(Viewport);
        Assert.That(fixture.Coordinator.TryGetDisplayPlacement(newButton, out _, out _), Is.False);
        Assert.That(viewport.CommittedScrollExtentX, Is.EqualTo(expectedExtent));

        fixture.Tabs.ShowNewTabButton = true;
        fixture.Coordinator.Update(Viewport);
        Assert.That(fixture.Root.TryGetLayoutBounds(newButton, out LayoutBox newButtonBox), Is.True);
        Assert.That(newButtonBox.BorderBox.Width, Is.EqualTo(24));
        Assert.That(fixture.Root.TryGetLayoutBounds(viewport, out LayoutBox viewportBox), Is.True);
        Assert.That(newButtonBox.BorderBox.X, Is.EqualTo(viewportBox.BorderBox.Right));
        Assert.That(viewport.CommittedScrollExtentX, Is.EqualTo(expectedExtent));
        Assert.That(fixture.Tabs.SelectedPage, Is.SameAs(selectedPage));

        fixture.Tabs.ShowNewTabButton = false;
        fixture.Coordinator.Update(Viewport);
        Assert.That(fixture.Coordinator.TryGetDisplayPlacement(newButton, out _, out _), Is.False);
        Assert.That(viewport.CommittedScrollExtentX, Is.EqualTo(expectedExtent));
        Assert.That(fixture.Tabs.SelectedPage, Is.SameAs(selectedPage));
    }

    [Test]
    public void TabHeaderPointerClickSelectsPageAndRaisesOneCoherentChange()
    {
        using var fixture = new TabsHarness(withEditors: true);
        TextEditor firstEditor = (TextEditor)fixture.FirstPage;
        fixture.Coordinator.SetKeyboardFocus(true);
        Assert.That(fixture.Coordinator.SetKeyboardTarget(firstEditor), Is.True);
        var changes = new List<(UiElement? Old, UiElement? New)>();
        fixture.Tabs.SelectionChanged += (_, args) => changes.Add((args.OldPage, args.NewPage));

        (double x, double y) = fixture.Centre(fixture.Tabs.Headers[1]);
        Assert.That(fixture.Coordinator.PointerPressed(x, y), Is.True);
        Assert.That(fixture.Coordinator.CaptureKeyboardFocus().Control, Is.SameAs(fixture.Tabs.Headers[1]));
        fixture.Coordinator.PointerReleased(x, y);

        Assert.That(fixture.Tabs.SelectedIndex, Is.EqualTo(1));
        Assert.That(fixture.Tabs.SelectedPage, Is.SameAs(fixture.SecondPage));
        Assert.That(fixture.Coordinator.CaptureKeyboardFocus().Control, Is.SameAs(fixture.Tabs.Headers[1]));
        Assert.That(changes, Is.EqualTo(new[] { ((UiElement?)fixture.FirstPage, (UiElement?)fixture.SecondPage) }));
    }

    [Test]
    public void TabCloseButtonRaisesAppRequestWithoutRemovingPage()
    {
        using var fixture = new TabsHarness(showCloseButtons: true);
        var requests = new List<(UiElement Page, int Index)>();
        fixture.Tabs.PageCloseRequested += (_, args) => requests.Add((args.Page, args.PageIndex));

        fixture.Click(fixture.CloseButton(1));

        Assert.That(requests, Is.EqualTo(new[] { (fixture.SecondPage, 1) }));
        Assert.That(fixture.Tabs.GetPage(1), Is.SameAs(fixture.SecondPage));
        Assert.That(fixture.Tabs.PageCount, Is.EqualTo(3));
    }

    [Test]
    public void TabHeaderDragReordersPagesAtReleaseTarget()
    {
        using var fixture = new TabsHarness(allowReordering: true, withEditors: true);
        fixture.Coordinator.SetKeyboardFocus(true);
        Assert.That(fixture.Coordinator.SetKeyboardTarget((Control)fixture.FirstPage), Is.True);
        (double sourceX, double sourceY) = fixture.Centre(fixture.Tabs.Headers[0]);
        (double destinationX, double destinationY) = fixture.Centre(fixture.Tabs.Headers[2]);

        Assert.That(fixture.Coordinator.PointerPressed(sourceX, sourceY), Is.True);
        fixture.Coordinator.PointerMoved(destinationX, destinationY);
        fixture.Coordinator.PointerReleased(destinationX, destinationY);

        Assert.That(fixture.Tabs.GetPage(0), Is.SameAs(fixture.SecondPage));
        Assert.That(fixture.Tabs.GetPage(1), Is.SameAs(fixture.ThirdPage));
        Assert.That(fixture.Tabs.GetPage(2), Is.SameAs(fixture.FirstPage));
    }

    [Test]
    public void NestedTabHeaderClickUsesComputedPlacementAndSelectsPage()
    {
        using var fixture = new TabsHarness();
        fixture.NestTabs();
        var changes = new List<(UiElement? Old, UiElement? New)>();
        fixture.Tabs.SelectionChanged += (_, args) => changes.Add((args.OldPage, args.NewPage));

        fixture.Click(fixture.Tabs.Headers[2]);

        Assert.That(fixture.Tabs.SelectedPage, Is.SameAs(fixture.ThirdPage));
        Assert.That(changes, Is.EqualTo(new[] { ((UiElement?)fixture.FirstPage, (UiElement?)fixture.ThirdPage) }));
    }

    [Test]
    public void RemovingPressedCloseTargetBeforeReleaseDoesNotRaiseStaleCloseRequest()
    {
        using var fixture = new TabsHarness(showCloseButtons: true);
        var requests = new List<UiElement>();
        fixture.Tabs.PageCloseRequested += (_, args) => requests.Add(args.Page);
        (double x, double y) = fixture.Centre(fixture.CloseButton(1));

        Assert.That(fixture.Coordinator.PointerPressed(x, y), Is.True);
        Assert.That(fixture.Tabs.RemovePage(fixture.SecondPage), Is.True);
        fixture.Coordinator.PointerReleased(x, y);

        Assert.That(requests, Is.Empty);
        Assert.That(fixture.Tabs.PageCount, Is.EqualTo(2));
        Assert.That(fixture.Tabs.GetPage(1), Is.SameAs(fixture.ThirdPage));
        Assert.That(fixture.Coordinator.HasMouseInteraction, Is.False);
    }

    [Test]
    public void DisablingReorderingDuringHeaderDragPreventsStaleReorder()
    {
        using var fixture = new TabsHarness(allowReordering: true);
        (double sourceX, double sourceY) = fixture.Centre(fixture.Tabs.Headers[0]);
        (double destinationX, double destinationY) = fixture.Centre(fixture.Tabs.Headers[2]);

        Assert.That(fixture.Coordinator.PointerPressed(sourceX, sourceY), Is.True);
        fixture.Coordinator.PointerMoved(destinationX, destinationY);
        fixture.Tabs.AllowReordering = false;
        fixture.Coordinator.PointerReleased(destinationX, destinationY);

        Assert.That(fixture.Tabs.GetPage(0), Is.SameAs(fixture.FirstPage));
        Assert.That(fixture.Tabs.GetPage(1), Is.SameAs(fixture.SecondPage));
        Assert.That(fixture.Tabs.GetPage(2), Is.SameAs(fixture.ThirdPage));
    }

    [Test]
    public void RemovingSourcePageDuringHeaderDragRetiresOldReleaseWithoutRestoringPage()
    {
        using var fixture = new TabsHarness(allowReordering: true);
        Button removedHeader = fixture.Tabs.Headers[0];
        (double sourceX, double sourceY) = fixture.Centre(removedHeader);
        (double destinationX, double destinationY) = fixture.Centre(fixture.Tabs.Headers[2]);

        Assert.That(fixture.Coordinator.PointerPressed(sourceX, sourceY), Is.True);
        fixture.Coordinator.PointerMoved(destinationX, destinationY);
        Assert.That(fixture.Coordinator.HasMouseInteraction, Is.True);

        Assert.That(fixture.Tabs.RemovePage(fixture.FirstPage), Is.True);
        fixture.FirstPage.Dispose();
        Assert.That(removedHeader.IsDisposed, Is.True);
        Assert.That(fixture.Tabs.PageCount, Is.EqualTo(2));
        Assert.That(fixture.Tabs.GetPage(0), Is.SameAs(fixture.SecondPage));
        Assert.That(fixture.Tabs.GetPage(1), Is.SameAs(fixture.ThirdPage));
        Assert.That(fixture.Tabs.SelectedPage, Is.SameAs(fixture.SecondPage));

        fixture.Coordinator.PointerReleased(destinationX, destinationY);

        Assert.That(fixture.Coordinator.HasMouseInteraction, Is.False);
        Assert.That(fixture.Tabs.PageCount, Is.EqualTo(2));
        Assert.That(fixture.Tabs.GetPage(0), Is.SameAs(fixture.SecondPage));
        Assert.That(fixture.Tabs.GetPage(1), Is.SameAs(fixture.ThirdPage));
        Assert.That(fixture.Tabs.SelectedPage, Is.SameAs(fixture.SecondPage));
        Assert.That(fixture.Tabs.Headers, Does.Not.Contain(removedHeader));

        fixture.Click(fixture.Tabs.Headers[1]);
        Assert.That(fixture.Tabs.SelectedPage, Is.SameAs(fixture.ThirdPage));
        Assert.That(fixture.Tabs.GetPage(0), Is.SameAs(fixture.SecondPage));
        Assert.That(fixture.Tabs.GetPage(1), Is.SameAs(fixture.ThirdPage));
    }

    [Test]
    public void Selected_tab_header_remains_visible_when_viewport_shrinks_into_overflow()
    {
        using var root = new UiRoot();
        UiElement[] pages = Enumerable.Range(0, 4).Select(_ => new UiElement()).ToArray();
        string[] titles = ["One", "Two", "Three", "Four"];
        var tabs = new TabView(pages.Select((page, index) => (titles[index], page)))
        {
            ShowCloseButtons = false,
            SelectedIndex = 3
        };
        tabs.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        tabs.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
        tabs.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(180));
        root.AddChild(tabs);
        root.SetStyleSheets([TabHeaderStyle(80, 28, 0, 12, 0, 20, 28)]);
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareInline: MeasureInline, measureText: MeasureText);

        coordinator.Update(new LogicalBounds(0, 0, 600, 200));
        UiElement viewport = tabs.HeaderViewport!;
        Assert.That(root.TryGetLayoutBounds(viewport, out LayoutBox initialViewport), Is.True);
        Assert.That(viewport.CommittedScrollExtentX, Is.LessThanOrEqualTo(viewport.CommittedScrollViewportWidth));
        Assert.That(viewport.ScrollOffsetX, Is.Zero);
        Assert.That(tabs.SelectedIndex, Is.EqualTo(3));
        Assert.That(tabs.SelectedPage, Is.SameAs(pages[3]));
        Assert.That(coordinator.TryGetDisplayPlacement(tabs.Headers[3], out LogicalBounds initialHeader, out _), Is.True);
        Assert.That(initialHeader.Width, Is.EqualTo(80));
        Assert.That(viewport.CommittedScrollViewportWidth, Is.EqualTo(initialViewport.ContentBox.Width).Within(0.001));

        int selectionChanges = 0;
        tabs.SelectionChanged += (_, _) => selectionChanges++;
        coordinator.Update(new LogicalBounds(0, 0, 240, 200));

        Assert.That(viewport.CommittedScrollExtentX, Is.GreaterThan(viewport.CommittedScrollViewportWidth));
        Assert.That(viewport.CommittedScrollViewportWidth, Is.LessThan(initialViewport.ContentBox.Width));
        Assert.That(viewport.ScrollOffsetX, Is.GreaterThan(0));
        Assert.That(viewport.ScrollOffsetX,
            Is.LessThanOrEqualTo(viewport.CommittedScrollExtentX - viewport.CommittedScrollViewportWidth + 0.001));
        Assert.That(tabs.SelectedIndex, Is.EqualTo(3));
        Assert.That(tabs.SelectedPage, Is.SameAs(pages[3]));
        Assert.That(selectionChanges, Is.Zero);

        Assert.That(root.TryGetLayoutBounds(viewport, out LayoutBox viewportBox), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(tabs.Headers[3], out LogicalBounds selectedHeader, out LogicalBounds headerClip), Is.True);
        double visibleLeft = Math.Max(viewportBox.ContentBox.X, headerClip.X);
        double visibleRight = Math.Min(viewportBox.ContentBox.Right, headerClip.Right);
        Assert.That(viewport.CommittedScrollViewportWidth, Is.GreaterThan(0));
        Assert.That(selectedHeader.Width, Is.EqualTo(80));
        Assert.That(selectedHeader.X, Is.GreaterThanOrEqualTo(visibleLeft - 0.001));
        Assert.That(selectedHeader.Right, Is.LessThanOrEqualTo(visibleRight + 0.001));

        viewport.ScrollTo(20, viewport.ScrollOffsetY);
        Assert.That(viewport.HasScrollOffsetXCandidate, Is.True);
        coordinator.Update(new LogicalBounds(0, 0, 180, 200));

        Assert.That(viewport.CommittedScrollExtentX, Is.GreaterThan(viewport.CommittedScrollViewportWidth));
        Assert.That(viewport.ScrollOffsetX, Is.EqualTo(20).Within(0.001),
            "A queued explicit scroll wins over another selected-header reveal during the next shrink.");
        Assert.That(tabs.SelectedIndex, Is.EqualTo(3));
        Assert.That(tabs.SelectedPage, Is.SameAs(pages[3]));
        Assert.That(selectionChanges, Is.Zero);
    }

    [Test]
    public void Selected_tab_reveal_stops_arrow_updates_after_previous_arrow_callback_detaches_owner()
    {
        using var root = new UiRoot();
        UiElement[] pages = Enumerable.Range(0, 4).Select(_ => new UiElement()).ToArray();
        string[] titles = ["One", "Two", "Three", "Four"];
        var tabs = new TabView(pages.Select((page, index) => (titles[index], page)))
        {
            ShowCloseButtons = false
        };
        tabs.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        tabs.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(240));
        tabs.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(180));
        root.AddChild(tabs);
        root.SetStyleSheets([TabHeaderStyle(80, 28, 0, 12, 0, 20, 28)]);

        bool armed = false;
        bool detachedOnPreviousEnable = false;
        Button previous = tabs.PreviousHeaderButton!;
        Button next = tabs.NextHeaderButton!;
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareInline: MeasureInline, measureText: MeasureText,
            classifiedChanged: (node, kind) =>
            {
                if (!armed || detachedOnPreviousEnable || !ReferenceEquals(node, previous) ||
                    kind != UiChangeKind.State || !previous.IsEnabled) return;
                detachedOnPreviousEnable = true;
                Assert.That(root.RemoveChild(tabs), Is.True);
            });

        coordinator.Update(new LogicalBounds(0, 0, 240, 200));
        Assert.That(previous.IsEnabled, Is.False);
        Assert.That(next.IsEnabled, Is.True);
        armed = true;

        tabs.SelectedIndex = tabs.PageCount - 1;
        coordinator.Update(new LogicalBounds(0, 0, 240, 200));

        // The selection scrolls after arrow reconciliation. The next input refresh sees the new offset.
        Assert.That(coordinator.EnsureCurrentForInput(), Is.True);

        Assert.That(detachedOnPreviousEnable, Is.True,
            "Revealing the selected last header must enable the previous arrow and run the callback.");
        Assert.That(tabs.Parent, Is.Null);
        Assert.That(tabs.SelectedIndex, Is.EqualTo(tabs.PageCount - 1));
        Assert.That(previous.IsEnabled, Is.True);
        Assert.That(next.IsEnabled, Is.True,
            "The stale post-callback write must not disable the next arrow after its owner was detached.");
    }

    [Test]
    public void Header_overflow_reconciliation_uses_width_after_visibility_callback_reflows_tabs()
    {
        using var root = new UiRoot();
        UiElement[] pages = Enumerable.Range(0, 4).Select(_ => new UiElement()).ToArray();
        string[] titles = ["One", "Two", "Three", "Four"];
        var tabs = new TabView(pages.Select((page, index) => (titles[index], page)))
        {
            ShowCloseButtons = false
        };
        tabs.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        tabs.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(480));
        tabs.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(180));
        root.AddChild(tabs);
        root.SetStyleSheets([TabHeaderStyle(80, 28, 0, 12, 0, 20, 28)]);

        Button previous = tabs.PreviousHeaderButton!;
        Button next = tabs.NextHeaderButton!;
        bool armed = false;
        bool widenedAfterNextArrowAppeared = false;
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareInline: MeasureInline, measureText: MeasureText,
            classifiedChanged: (node, changeKind) =>
            {
                if (!armed || widenedAfterNextArrowAppeared || !ReferenceEquals(node, next) ||
                    next.LocalStyle.TryGet(LayoutProperties.Display, out _))
                    return;

                widenedAfterNextArrowAppeared = true;
                tabs.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(340));
            });

        var viewportBounds = new LogicalBounds(0, 0, 480, 200);
        coordinator.Update(viewportBounds);

        Assert.That(next.LocalStyle.TryGet(LayoutProperties.Display, out LayoutDisplay hiddenDisplay), Is.True);
        Assert.That(hiddenDisplay, Is.EqualTo(LayoutDisplay.None));
        Assert.That(next.IsEnabled, Is.False);

        // The 320px titles fit in 340px without arrows, but overflow the viewport once both 24px arrows return.
        armed = true;
        tabs.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(180));
        coordinator.Update(viewportBounds);

        Assert.That(widenedAfterNextArrowAppeared, Is.True);
        Assert.That(next.IsEnabled, Is.False,
            "With arrows present the viewport is narrower than the 320px title strip, but the full row still fits.");
        Assert.That(tabs.HeaderViewport!.CommittedScrollExtentX,
            Is.GreaterThan(tabs.HeaderViewport.CommittedScrollViewportWidth));

        Assert.That(coordinator.EnsureCurrentForInput(), Is.True);
        Assert.That(next.LocalStyle.TryGet(LayoutProperties.Display, out hiddenDisplay), Is.True);
        Assert.That(hiddenDisplay, Is.EqualTo(LayoutDisplay.None));
        Assert.That(tabs.HeaderViewport.CommittedScrollExtentX,
            Is.LessThanOrEqualTo(tabs.HeaderViewport.CommittedScrollViewportWidth));
        Assert.That(previous.IsEnabled, Is.False);
        Assert.That(next.IsEnabled, Is.False);

        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(tabs.Headers[0]), Is.True);
        Assert.That(coordinator.HandleFocusedKey(EditorKey.Right, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);
        Assert.That(tabs.SelectedIndex, Is.EqualTo(1));
        Assert.That(previous.IsEnabled, Is.False);
        Assert.That(next.IsEnabled, Is.False);
    }

    [Test]
    public void Failed_candidate_header_reveal_retains_committed_layout_then_recovers()
    {
        using var root = new UiRoot();
        UiElement[] pages = Enumerable.Range(0, 4).Select(_ => new UiElement()).ToArray();
        string[] titles = ["One", "Two", "Three", "Four"];
        var tabs = new TabView(pages.Select((page, index) => (titles[index], page)))
        {
            ShowCloseButtons = false,
            SelectedIndex = 3
        };
        tabs.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        tabs.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
        tabs.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(180));
        root.AddChild(tabs);
        root.SetStyleSheets([TabHeaderStyle(80, 28, 0, 12, 0, 20, 28)]);

        UiElement viewport = tabs.HeaderViewport!;
        var sentinel = new InvalidOperationException("layout candidate failed after tab header reveal");
        var probe = new LayoutCandidateFailureProbe(viewport, sentinel);
        root.AddChild(probe);
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareInline: MeasureInline, measureText: MeasureText);
        LogicalBounds initialViewportSize = new(0, 0, 600, 200);
        coordinator.Update(initialViewportSize);
        Assert.That(root.TryGetLayoutBounds(viewport, out LayoutBox initialViewport), Is.True);
        Assert.That(viewport.CommittedScrollExtentX, Is.LessThanOrEqualTo(viewport.CommittedScrollViewportWidth));
        Assert.That(viewport.ScrollOffsetX, Is.Zero);
        Assert.That(viewport.HasScrollOffsetXCandidate, Is.False);
        Assert.That(tabs.SelectedIndex, Is.EqualTo(3));
        Assert.That(tabs.SelectedPage, Is.SameAs(pages[3]));
        Button selectedHeader = tabs.Headers[3];
        Assert.That(coordinator.TryGetDisplayPlacement(selectedHeader, out LogicalBounds initialHeader, out _), Is.True);
        Assert.That(initialHeader.Width, Is.EqualTo(80));
        Assert.That(root.TryGetLayoutBounds(selectedHeader, out LayoutBox initialHeaderLayout), Is.True);
        Assert.That(initialHeaderLayout.BorderBox, Is.EqualTo(initialHeader));

        int selectionChanges = 0;
        tabs.SelectionChanged += (_, _) => selectionChanges++;
        probe.Armed = true;
        Exception? observed = null;
        try { coordinator.Update(new LogicalBounds(0, 0, 240, 200)); }
        catch (Exception error) { observed = error; }

        Assert.That(observed, Is.SameAs(sentinel));
        Assert.That(probe.SawPendingReveal, Is.True,
            "The later tree element must observe the real TabView pending offset before it throws.");
        Assert.That(viewport.HasScrollOffsetXCandidate, Is.False,
            "The abandoned pending reveal must be cleared after candidate-layout failure.");
        Assert.That(viewport.ScrollOffsetX, Is.Zero);
        Assert.That(viewport.CommittedScrollExtentX, Is.LessThanOrEqualTo(viewport.CommittedScrollViewportWidth));
        Assert.That(viewport.CommittedScrollViewportWidth, Is.EqualTo(initialViewport.ContentBox.Width).Within(0.001));
        Assert.That(root.TryGetLayoutBounds(viewport, out LayoutBox retainedViewport), Is.True);
        Assert.That(retainedViewport, Is.EqualTo(initialViewport));
        Assert.That(root.TryGetLayoutBounds(selectedHeader, out LayoutBox retainedHeaderLayout), Is.True);
        Assert.That(retainedHeaderLayout, Is.EqualTo(initialHeaderLayout));
        Assert.That(tabs.SelectedIndex, Is.EqualTo(3));
        Assert.That(tabs.SelectedPage, Is.SameAs(pages[3]));
        Assert.That(selectionChanges, Is.Zero);

        coordinator.Update(new LogicalBounds(0, 0, 240, 200));
        Assert.That(viewport.CommittedScrollExtentX, Is.GreaterThan(viewport.CommittedScrollViewportWidth));
        Assert.That(viewport.ScrollOffsetX, Is.GreaterThan(0));
        Assert.That(root.TryGetLayoutBounds(viewport, out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(selectedHeader, out LogicalBounds recoveredHeader,
            out LogicalBounds recoveredClip), Is.True);
        Assert.That(root.TryGetLayoutBounds(viewport, out LayoutBox recoveredViewport), Is.True);
        double visibleLeft = Math.Max(recoveredViewport.ContentBox.X, recoveredClip.X);
        double visibleRight = Math.Min(recoveredViewport.ContentBox.Right, recoveredClip.Right);
        Assert.That(recoveredHeader.X, Is.GreaterThanOrEqualTo(visibleLeft - 0.001));
        Assert.That(recoveredHeader.Right, Is.LessThanOrEqualTo(visibleRight + 0.001));
        Assert.That(tabs.SelectedIndex, Is.EqualTo(3));
        Assert.That(tabs.SelectedPage, Is.SameAs(pages[3]));
        Assert.That(selectionChanges, Is.Zero);
    }

    [Test]
    public void TabOverflowArrowsScrollOneViewportAndClampWithoutChangingSelection()
    {
        using var root = new UiRoot();
        var pages = Enumerable.Range(0, 10)
            .Select(_ => new UiElement())
            .ToArray();
        var tabs = new TabView(pages.Select((page, index) => ($"Long tab title {index:00}", page)));
        tabs.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(260));
        tabs.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(180));
        root.AddChild(tabs);
        using var coordinator = new ControlCoordinator(root, () => { }, prepareInline: MeasureInline, measureText: MeasureText);
        coordinator.Update(new LogicalBounds(0, 0, 300, 200));
        UiElement viewport = tabs.HeaderViewport!;
        Assert.That(root.TryGetLayoutBounds(viewport, out LayoutBox viewportBox), Is.True);
        Assert.That(viewport.CommittedScrollExtentX, Is.GreaterThan(viewport.CommittedScrollViewportWidth));
        Assert.That(tabs.NextHeaderButton, Is.Not.Null);
        Assert.That(coordinator.TryGetDisplayPlacement(tabs.NextHeaderButton!, out LogicalBounds nextBounds, out _), Is.True);
        UiElement? selectedPage = tabs.SelectedPage;
        double viewportWidth = viewportBox.ContentBox.Width;

        Click(coordinator, nextBounds);
        coordinator.Update(new LogicalBounds(0, 0, 300, 200));
        Assert.That(viewport.ScrollOffsetX, Is.EqualTo(viewportWidth).Within(0.001));
        Assert.That(tabs.SelectedPage, Is.SameAs(selectedPage));

        Assert.That(tabs.PreviousHeaderButton, Is.Not.Null);
        Assert.That(coordinator.TryGetDisplayPlacement(tabs.PreviousHeaderButton!, out LogicalBounds previousBounds, out _), Is.True);
        Click(coordinator, previousBounds);
        coordinator.Update(new LogicalBounds(0, 0, 300, 200));
        Assert.That(viewport.ScrollOffsetX, Is.Zero);
        Assert.That(tabs.SelectedPage, Is.SameAs(selectedPage));

        double maximum = viewport.CommittedScrollExtentX - viewport.CommittedScrollViewportWidth;
        for (int click = 0; click < 12 && viewport.ScrollOffsetX < maximum - 0.001; click++)
        {
            Assert.That(coordinator.TryGetDisplayPlacement(tabs.NextHeaderButton!, out nextBounds, out _), Is.True);
            Click(coordinator, nextBounds);
            coordinator.Update(new LogicalBounds(0, 0, 300, 200));
        }
        Assert.That(viewport.ScrollOffsetX, Is.EqualTo(maximum).Within(0.001));
        Assert.That(tabs.SelectedPage, Is.SameAs(selectedPage));
    }

    [Test]
    public void TabOverflowArrowReentersPressedStateAndScrollsOnlyOnValidRelease()
    {
        using var root = new UiRoot();
        var pages = Enumerable.Range(0, 10).Select(_ => new UiElement()).ToArray();
        var tabs = new TabView(pages.Select((page, index) => ($"Long tab title {index:00}", page)));
        tabs.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(260));
        tabs.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(180));
        root.AddChild(tabs);
        using var coordinator = new ControlCoordinator(root, () => { }, prepareInline: MeasureInline, measureText: MeasureText);
        var viewport = new LogicalBounds(0, 0, 300, 200);
        coordinator.Update(viewport);
        Button next = tabs.NextHeaderButton!;
        Assert.That(coordinator.TryGetDisplayPlacement(next, out LogicalBounds bounds, out _), Is.True);
        double x = bounds.X + bounds.Width / 2, y = bounds.Y + bounds.Height / 2;
        UiElement? selected = tabs.SelectedPage;
        UiElement headerViewport = tabs.HeaderViewport!;
        double initialOffset = headerViewport.ScrollOffsetX;

        Assert.That(coordinator.PointerPressed(x, y), Is.True);
        Assert.That(next.IsPressed, Is.True);
        coordinator.PointerLeft();
        Assert.That(next.IsPressed, Is.False);
        coordinator.PointerMoved(x, y);
        Assert.That(next.IsPressed, Is.True);
        Assert.That(headerViewport.ScrollOffsetX, Is.EqualTo(initialOffset));
        coordinator.PointerReleased(x, y);
        coordinator.Update(viewport);
        Assert.That(next.IsPressed, Is.False);
        Assert.That(headerViewport.ScrollOffsetX, Is.GreaterThan(initialOffset));
        Assert.That(tabs.SelectedPage, Is.SameAs(selected));

        double afterValidRelease = headerViewport.ScrollOffsetX;
        Assert.That(coordinator.PointerPressed(x, y), Is.True);
        coordinator.PointerLeft();
        coordinator.PointerReleased(bounds.Right + 40, bounds.Bottom + 40);
        coordinator.Update(viewport);
        Assert.That(headerViewport.ScrollOffsetX, Is.EqualTo(afterValidRelease));
        Assert.That(next.IsPressed, Is.False);
    }

    [Test]
    public void LinkedTabHeaderDragTransfersSelectedPageEvenWhenReorderingIsDisabled()
    {
        using var root = new UiRoot();
        var sourceKept = new UiElement();
        var transferPage = new UiElement();
        var destinationPage = new UiElement();
        var source = new TabView([("Keep", sourceKept), ("Transfer", transferPage)])
        {
            AllowReordering = false,
            ShowCloseButtons = true
        };
        var destination = new TabView([("Destination", destinationPage)]) { ShowCloseButtons = true };
        Button transferredHeader = source.Headers[1];
        Button transferredCloseButton = source.HeaderRow.InternalChildren.OfType<Button>().Single(candidate =>
            TabView.TryGetCloseButtonOwner(candidate, out TabView owner, out int index) &&
            ReferenceEquals(owner, source) && index == 1);
        var ordinaryRow = new UiElement();
        ordinaryRow.AddClass("gubb-tab-header-row");
        ordinaryRow.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        ordinaryRow.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(160));
        ordinaryRow.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        var ordinaryButton = new Button("Ordinary") { IsTabStop = true };
        ordinaryButton.AddClass("tab-header");
        ordinaryButton.AddClass("tab-selected");
        ordinaryRow.AddChild(ordinaryButton);
        ordinaryButton.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        ordinaryButton.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        ordinaryButton.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        int ordinaryButtonClicks = 0;
        ordinaryButton.Click += (_, _) => ordinaryButtonClicks++;
        int sourceSelectionChanges = 0;
        int destinationSelectionChanges = 0;
        TabViewSelectionChangedEventArgs? lastDestinationSelection = null;
        source.SelectionChanged += (_, _) => sourceSelectionChanges++;
        destination.SelectionChanged += (_, args) =>
        {
            destinationSelectionChanges++;
            lastDestinationSelection = args;
        };
        foreach (TabView tabs in new[] { source, destination })
        {
            tabs.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(260));
            tabs.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(180));
        }
        source.SelectedIndex = 1;
        root.AddChild(source);
        root.AddChild(destination);
        root.AddChild(ordinaryRow);
        using var coordinator = new ControlCoordinator(root, () => { }, prepareInline: MeasureInline, measureText: MeasureText);
        LogicalBounds viewport = new(0, 0, 300, 400);
        coordinator.Update(viewport);
        TabView.CreateDockLink(source, destination, coordinator, root);
        Assert.That(coordinator.TryGetDisplayPlacement(source.Headers[1], out LogicalBounds sourceBounds, out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(destination.Headers[0], out LogicalBounds destinationBounds, out _), Is.True);
        double sourceX = sourceBounds.X + sourceBounds.Width / 2;
        double sourceY = sourceBounds.Y + sourceBounds.Height / 2;
        double destinationX = destinationBounds.X + destinationBounds.Width / 2;
        double destinationY = destinationBounds.Y + destinationBounds.Height / 2;

        Assert.That(coordinator.PointerPressed(sourceX, sourceY), Is.True);
        coordinator.PointerMoved(destinationX, destinationY);
        coordinator.PointerReleased(destinationX, destinationY);

        Assert.That(source.AllowReordering, Is.False);
        Assert.That(source.PageCount, Is.EqualTo(1));
        Assert.That(source.GetPage(0), Is.SameAs(sourceKept));
        Assert.That(destination.PageCount, Is.EqualTo(2));
        Assert.That(destination.GetPage(1), Is.SameAs(transferPage));
        Assert.That(destination.SelectedPage, Is.SameAs(transferPage));
        Assert.That(transferPage.IsDisposed, Is.False);
        Assert.That(destination.Headers[1], Is.SameAs(transferredHeader));
        Assert.That(transferredHeader.HasGeneratedTabChromeArtwork, Is.True);
        Assert.That(transferredCloseButton.HasGeneratedTabChromeArtwork, Is.True);
        Assert.That(transferredHeader.IsTabTraversalCandidate, Is.True);
        Assert.That(destination.Headers[0].IsTabTraversalCandidate, Is.False);
        Assert.That(transferredCloseButton.IsTabStop, Is.True);
        Assert.That(destination.Headers[1].IsOrdinaryFormActionCandidate, Is.False);
        Assert.That(destination.Headers[1].IsMenuBarHeaderCandidate, Is.False);
        Assert.That(ordinaryButton.HasGeneratedTabChromeArtwork, Is.False);
        Assert.That(ordinaryButton.IsOrdinaryFormActionCandidate, Is.True);
        Assert.That(ordinaryButton.IsMenuBarHeaderCandidate, Is.True);

        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(transferredHeader), Is.True);
        Assert.That(coordinator.HandleFocusedKey(EditorKey.Left, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);
        coordinator.Update(viewport);
        Assert.That(destination.SelectedPage, Is.SameAs(destinationPage));
        Assert.That(destination.Headers[0].IsTabTraversalCandidate, Is.True);
        Assert.That(transferredHeader.IsTabTraversalCandidate, Is.False);

        Assert.That(coordinator.HandleFocusedKey(EditorKey.Right, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);
        coordinator.Update(viewport);
        Assert.That(destination.SelectedPage, Is.SameAs(transferPage));
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(transferredHeader));

        destination.SelectedIndex = 0;
        coordinator.Update(viewport);
        int sourceChangesBeforeHeaderClick = sourceSelectionChanges;
        int destinationChangesBeforeHeaderClick = destinationSelectionChanges;
        Assert.That(coordinator.TryGetDisplayPlacement(destination.Headers[1], out LogicalBounds transferBounds, out _), Is.True);
        double transferX = transferBounds.X + transferBounds.Width / 2;
        double transferY = transferBounds.Y + transferBounds.Height / 2;

        Assert.That(coordinator.PointerPressed(transferX, transferY), Is.True);
        coordinator.PointerReleased(transferX, transferY);
        coordinator.Update(viewport);

        Assert.That(destination.SelectedPage, Is.SameAs(transferPage));
        Assert.That(destinationSelectionChanges, Is.EqualTo(destinationChangesBeforeHeaderClick + 1));
        Assert.That(lastDestinationSelection, Is.Not.Null);
        Assert.That(lastDestinationSelection!.OldPage, Is.SameAs(destinationPage));
        Assert.That(lastDestinationSelection.NewPage, Is.SameAs(transferPage));
        Assert.That(sourceSelectionChanges, Is.EqualTo(sourceChangesBeforeHeaderClick));
        Assert.That(source.SelectedPage, Is.SameAs(sourceKept));

        int closeRequests = 0;
        TabPageCloseRequestedEventArgs? closeRequest = null;
        destination.PageCloseRequested += (_, args) =>
        {
            closeRequests++;
            closeRequest = args;
        };
        source.PageCloseRequested += (_, _) => Assert.Fail("A moved close button must use its current owner.");
        Assert.That(coordinator.TryGetDisplayPlacement(ordinaryButton, out LogicalBounds ordinaryBounds, out _), Is.True);
        (double ordinaryX, double ordinaryY) = (ordinaryBounds.X + ordinaryBounds.Width / 2,
            ordinaryBounds.Y + ordinaryBounds.Height / 2);
        Assert.That(coordinator.PointerPressed(ordinaryX, ordinaryY), Is.True);
        coordinator.PointerReleased(ordinaryX, ordinaryY);
        coordinator.Update(viewport);
        Assert.That(ordinaryButtonClicks, Is.EqualTo(1));

        Assert.That(coordinator.TryGetDisplayPlacement(transferredCloseButton, out LogicalBounds closeBounds, out _), Is.True);
        Assert.That(coordinator.PointerPressed(closeBounds.X + closeBounds.Width / 2,
            closeBounds.Y + closeBounds.Height / 2), Is.True);
        coordinator.PointerReleased(closeBounds.X + closeBounds.Width / 2,
            closeBounds.Y + closeBounds.Height / 2);
        Assert.That(closeRequests, Is.EqualTo(1));
        Assert.That(closeRequest, Is.Not.Null);
        Assert.That(closeRequest!.Page, Is.SameAs(transferPage));
        Assert.That(closeRequest.PageIndex, Is.EqualTo(1));
        Assert.That(destination.GetPage(1), Is.SameAs(transferPage));
    }

    [Test]
    public void LinkedTabTransferCueUsesAuthorStyleThenRestoresStockStyleWithoutChangingCapturedFrame()
    {
        using var root = new UiRoot();
        var sourceKept = new UiElement();
        var transferPage = new UiElement();
        var destinationPage = new UiElement();
        var source = new TabView([("Keep", sourceKept), ("Transfer", transferPage)]) { AllowReordering = false };
        var destination = new TabView([("Destination", destinationPage)]);
        foreach (TabView tabs in new[] { source, destination })
        {
            tabs.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(260));
            tabs.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(180));
        }
        source.SelectedIndex = 1;
        root.SetStyleSheets([new StyleSheet([new StyleRule(".gubb-tab-transfer-cue", [
            new StyleDeclaration<RgbaColor>(StyleProperties.Color,
                StyleValue<RgbaColor>.From(new RgbaColor(18, 52, 86, 128))),
            new StyleDeclaration<LayoutLength>(LayoutProperties.BorderBottomWidth,
                StyleValue<LayoutLength>.From(LayoutLength.Pixels(5))),
            new StyleDeclaration<LayoutBorderStyle>(LayoutProperties.BorderBottomStyle,
                StyleValue<LayoutBorderStyle>.From(LayoutBorderStyle.Solid)),
            new StyleDeclaration<RgbaColor?>(LayoutProperties.BorderBottomColor,
                StyleValue<RgbaColor?>.From(null))
        ])])]);
        root.AddChild(source);
        root.AddChild(destination);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareInline: MeasureInline, measureText: MeasureText);
        coordinator.Update(new LogicalBounds(0, 0, 300, 400));
        TabView.CreateDockLink(source, destination, coordinator, root);

        void StartTransferDrag()
        {
            Assert.That(coordinator.TryGetDisplayPlacement(source.Headers[source.SelectedIndex], out LogicalBounds sourceBounds, out _), Is.True);
            Assert.That(coordinator.TryGetDisplayPlacement(destination.Headers[0], out LogicalBounds destinationBounds, out _), Is.True);
            Assert.That(coordinator.PointerPressed(sourceBounds.X + sourceBounds.Width / 2,
                sourceBounds.Y + sourceBounds.Height / 2), Is.True);
            coordinator.PointerMoved(destinationBounds.X + destinationBounds.Width / 2,
                destinationBounds.Y + destinationBounds.Height / 2);
        }

        CapturedControl InspectCue(ControlFrame frame, RgbaColor expectedColour, double expectedHeight)
        {
            CapturedControl[] matches = frame.DrawOrder.Where(item => item.Origin is null &&
                HasCapturedBackground(item, expectedColour)).ToArray();
            Assert.That(matches, Has.Length.EqualTo(1));
            CapturedControl cue = matches[0];
            Assert.That(cue.Bounds.Height, Is.EqualTo(expectedHeight));
            Assert.That(cue.Bounds.Width, Is.GreaterThan(0));
            Assert.That(Math.Min(cue.Bounds.Right, cue.Clip.Right), Is.GreaterThan(Math.Max(cue.Bounds.X, cue.Clip.X)));
            Assert.That(Math.Min(cue.Bounds.Bottom, cue.Clip.Bottom), Is.GreaterThan(Math.Max(cue.Bounds.Y, cue.Clip.Y)));
            Assert.That(root.TryGetLayoutBounds(destination.HeaderViewport!, out LayoutBox viewportBox), Is.True);
            Assert.That(cue.Bounds.Bottom, Is.EqualTo(viewportBox.BorderBox.Bottom).Within(0.001));
            Assert.That(cue.Bounds.Width, Is.EqualTo(viewportBox.BorderBox.Width).Within(0.001));

            CapturedControl[] drawOrder = frame.DrawOrder.ToArray();
            int cueIndex = Array.IndexOf(drawOrder, cue);
            foreach (Button header in destination.Headers)
            {
                int headerIndex = Array.FindIndex(drawOrder, item => ReferenceEquals(item.Origin, header));
                Assert.That(headerIndex, Is.GreaterThanOrEqualTo(0));
                Assert.That(cueIndex, Is.GreaterThan(headerIndex));
            }
            return cue;
        }

        StartTransferDrag();
        using ControlFrame authoredFrame = coordinator.Capture();
        var authoredContext = new ControlDrawingReplayTests.RecordingContext();
        authoredFrame.Draw(authoredContext, new LogicalBounds(0, 0, 300, 400));
        Assert.That(authoredContext.RgbaFills.Any(fill => fill.Colour == new RgbaColor(18, 52, 86, 128)), Is.True,
            "The transfer cue's currentColor-derived border retains its alpha when drawn.");
        CapturedControl authoredCue = InspectCue(authoredFrame, new RgbaColor(18, 52, 86, 128), 5);

        coordinator.CancelInput();
        root.SetStyleSheets([]);
        coordinator.Update(new LogicalBounds(0, 0, 300, 400));
        StartTransferDrag();
        using ControlFrame stockFrame = coordinator.Capture();
        InspectCue(stockFrame, new RgbaColor(230, 168, 23, 255), 2);

        CapturedControl retainedAuthoredCue = authoredFrame.DrawOrder.Single(item => item.Origin is null &&
            HasCapturedBackground(item, new RgbaColor(18, 52, 86, 128)));
        Assert.That(retainedAuthoredCue, Is.EqualTo(authoredCue));
        Assert.That(retainedAuthoredCue.Bounds.Height, Is.EqualTo(5));
        Assert.That(HasCapturedBackground(retainedAuthoredCue, new RgbaColor(18, 52, 86, 128)), Is.True);
        coordinator.CancelInput();
    }

    [Test]
    public void DisabledLinkedDestinationDoesNotDisableLocalHeaderReordering()
    {
        using var root = new UiRoot();
        var firstPage = new UiElement();
        var secondPage = new UiElement();
        var thirdPage = new UiElement();
        var destinationPage = new UiElement();
        var source = new TabView([("First", firstPage), ("Second", secondPage), ("Third", thirdPage)])
        {
            AllowReordering = true
        };
        var destination = new TabView([("Destination", destinationPage)]);
        foreach (TabView tabs in new[] { source, destination })
        {
            tabs.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(260));
            tabs.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(180));
        }
        root.AddChild(source);
        root.AddChild(destination);
        using var coordinator = new ControlCoordinator(root, () => { }, prepareInline: MeasureInline, measureText: MeasureText);
        coordinator.Update(new LogicalBounds(0, 0, 300, 400));
        TabView.CreateDockLink(source, destination, coordinator, root);
        destination.IsEnabled = false;
        var selectionChanges = new List<(UiElement? Old, UiElement? New)>();
        source.SelectionChanged += (_, args) => selectionChanges.Add((args.OldPage, args.NewPage));

        Assert.That(coordinator.TryGetDisplayPlacement(source.Headers[0], out LogicalBounds sourceBounds, out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(source.Headers[2], out LogicalBounds destinationBounds, out _), Is.True);
        double sourceX = sourceBounds.X + sourceBounds.Width / 2;
        double sourceY = sourceBounds.Y + sourceBounds.Height / 2;
        double destinationX = destinationBounds.X + destinationBounds.Width / 2;
        double destinationY = destinationBounds.Y + destinationBounds.Height / 2;

        Assert.That(coordinator.PointerPressed(sourceX, sourceY), Is.True);
        coordinator.PointerMoved(destinationX, destinationY);
        coordinator.PointerReleased(destinationX, destinationY);

        Assert.That(source.PageCount, Is.EqualTo(3));
        Assert.That(source.GetPage(0), Is.SameAs(secondPage));
        Assert.That(source.GetPage(1), Is.SameAs(thirdPage));
        Assert.That(source.GetPage(2), Is.SameAs(firstPage));
        Assert.That(source.SelectedIndex, Is.EqualTo(2));
        Assert.That(source.SelectedPage, Is.SameAs(firstPage));
        Assert.That(selectionChanges, Is.Empty);
        Assert.That(destination.PageCount, Is.EqualTo(1));
        Assert.That(destination.GetPage(0), Is.SameAs(destinationPage));
        Assert.That(destination.SelectedPage, Is.SameAs(destinationPage));
        Assert.That(firstPage.IsDisposed, Is.False);
    }

    [Test]
    public void LinkedPeerEnabledDuringLocalHeaderPressCanTransferOnSameGesture()
    {
        using var root = new UiRoot();
        var sourceKept = new UiElement();
        var transferPage = new UiElement();
        var destinationPage = new UiElement();
        var source = new TabView([("Keep", sourceKept), ("Transfer", transferPage)]) { AllowReordering = true };
        var destination = new TabView([("Destination", destinationPage)]);
        foreach (TabView tabs in new[] { source, destination })
        {
            tabs.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(260));
            tabs.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(180));
        }
        source.SelectedIndex = 1;
        root.AddChild(source);
        root.AddChild(destination);
        using var coordinator = new ControlCoordinator(root, () => { }, prepareInline: MeasureInline, measureText: MeasureText);
        coordinator.Update(new LogicalBounds(0, 0, 300, 400));
        TabView.CreateDockLink(source, destination, coordinator, root);
        destination.IsEnabled = false;
        var sourceChanges = new List<(UiElement? Old, UiElement? New)>();
        var destinationChanges = new List<(UiElement? Old, UiElement? New)>();
        source.SelectionChanged += (_, args) => sourceChanges.Add((args.OldPage, args.NewPage));
        destination.SelectionChanged += (_, args) => destinationChanges.Add((args.OldPage, args.NewPage));

        Assert.That(coordinator.TryGetDisplayPlacement(source.Headers[1], out LogicalBounds sourceBounds, out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(destination.Headers[0], out LogicalBounds destinationBounds, out _,
            requireEnabled: false), Is.True);
        double sourceX = sourceBounds.X + sourceBounds.Width / 2;
        double sourceY = sourceBounds.Y + sourceBounds.Height / 2;
        double destinationX = destinationBounds.X + destinationBounds.Width / 2;
        double destinationY = destinationBounds.Y + destinationBounds.Height / 2;

        Assert.That(coordinator.PointerPressed(sourceX, sourceY), Is.True);
        destination.IsEnabled = true;
        coordinator.PointerMoved(destinationX, destinationY);
        coordinator.PointerReleased(destinationX, destinationY);

        Assert.That(source.PageCount, Is.EqualTo(1));
        Assert.That(source.GetPage(0), Is.SameAs(sourceKept));
        Assert.That(source.SelectedPage, Is.SameAs(sourceKept));
        Assert.That(destination.PageCount, Is.EqualTo(2));
        Assert.That(destination.GetPage(0), Is.SameAs(destinationPage));
        Assert.That(destination.GetPage(1), Is.SameAs(transferPage));
        Assert.That(destination.SelectedPage, Is.SameAs(transferPage));
        Assert.That(sourceChanges, Is.EqualTo(new[] { ((UiElement?)transferPage, (UiElement?)sourceKept) }));
        Assert.That(destinationChanges, Is.EqualTo(new[] { ((UiElement?)destinationPage, (UiElement?)transferPage) }));
        Assert.That(transferPage.IsDisposed, Is.False);
    }

    public enum CueRemovalAction
    {
        DisposeLink,
        BeginSuccessorDrag,
        EnableDestinationReordering,
        ShrinkHostClip
    }

    [TestCase(CueRemovalAction.DisposeLink)]
    [TestCase(CueRemovalAction.BeginSuccessorDrag)]
    [TestCase(CueRemovalAction.EnableDestinationReordering)]
    [TestCase(CueRemovalAction.ShrinkHostClip)]
    public void Linked_tab_transfer_cue_removal_callback_cannot_reuse_retired_release(CueRemovalAction action)
    {
        using var root = new UiRoot();
        var sourceKept = new UiElement();
        var transferPage = new UiElement();
        var destinationPage = new UiElement();
        var source = new TabView([("Keep", sourceKept), ("Transfer", transferPage)]) { AllowReordering = false };
        var destination = new TabView([("Destination", destinationPage)]) { AllowReordering = false };
        foreach (TabView tabs in new[] { source, destination })
        {
            tabs.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(260));
            tabs.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(180));
        }
        source.SelectedIndex = 1;
        root.AddChild(source);
        root.AddChild(destination);

        ControlCoordinator coordinator = null!;
        TabViewDockLink? link = null;
        bool armed = false;
        bool observedCueRemoval = false;
        bool successorPressStarted = false;
        int captureReleases = 0;
        int destinationSelectionChanges = 0;
        destination.SelectionChanged += (_, _) => destinationSelectionChanges++;
        const double width = 300, height = 400;
        coordinator = new ControlCoordinator(root, static () => { }, prepareInline: MeasureInline, measureText: MeasureText,
            releaseContentPointerCapture: () => captureReleases++,
            classifiedChanged: (node, kind) =>
            {
                if (!armed || observedCueRemoval || !ReferenceEquals(node, source) || kind != UiChangeKind.Paint) return;
                using ControlFrame current = coordinator.Capture();
                if (HasTabTransferCue(current)) return;
                observedCueRemoval = true;
                if (action == CueRemovalAction.EnableDestinationReordering)
                {
                    destination.AllowReordering = true;
                    return;
                }

                if (action == CueRemovalAction.DisposeLink)
                {
                    link!.Dispose();
                    return;
                }

                if (action == CueRemovalAction.ShrinkHostClip)
                {
                    Assert.That(coordinator.TryGetDisplayPlacement(destination.Headers[0],
                        out LogicalBounds currentDestinationBounds, out _), Is.True);
                    double clippedHeight = currentDestinationBounds.Y + currentDestinationBounds.Height / 4;
                    coordinator.Update(new LogicalBounds(0, 0, width, clippedHeight));
                    return;
                }

                Assert.That(coordinator.TryGetDisplayPlacement(source.Headers[source.SelectedIndex], out LogicalBounds sourceBounds, out _), Is.True);
                Assert.That(coordinator.TryGetDisplayPlacement(destination.Headers[0], out LogicalBounds destinationBounds, out _), Is.True);
                double sourceX = sourceBounds.X + sourceBounds.Width / 2;
                double sourceY = sourceBounds.Y + sourceBounds.Height / 2;
                double destinationX = destinationBounds.X + destinationBounds.Width / 2;
                double destinationY = destinationBounds.Y + destinationBounds.Height / 2;
                successorPressStarted = coordinator.PointerPressed(sourceX, sourceY);
                if (successorPressStarted) coordinator.PointerMoved(destinationX, destinationY);
            });

        using (coordinator)
        {
            coordinator.Update(new LogicalBounds(0, 0, width, height));
            link = TabView.CreateDockLink(source, destination, coordinator, root);
            Assert.That(coordinator.TryGetDisplayPlacement(source.Headers[1], out LogicalBounds sourceBounds, out _), Is.True);
            Assert.That(coordinator.TryGetDisplayPlacement(destination.Headers[0], out LogicalBounds destinationBounds,
                out LogicalBounds destinationClip), Is.True);
            double sourceX = sourceBounds.X + sourceBounds.Width / 2;
            double sourceY = sourceBounds.Y + sourceBounds.Height / 2;
            double destinationX = destinationBounds.X + destinationBounds.Width / 2;
            double destinationY = destinationBounds.Y + destinationBounds.Height / 2;
            Assert.That(destinationClip.Contains(destinationX, destinationY), Is.True);
            Assert.That(destinationBounds.Contains(destinationX, destinationY), Is.True);

            Assert.That(coordinator.PointerPressed(sourceX, sourceY), Is.True);
            coordinator.PointerMoved(destinationX, destinationY);
            using (ControlFrame cueFrame = coordinator.Capture())
                Assert.That(HasTabTransferCue(cueFrame), Is.True);
            armed = true;
            coordinator.PointerReleased(destinationX, destinationY);

            Assert.That(observedCueRemoval, Is.True);
            bool destinationReorderingChanged = action == CueRemovalAction.EnableDestinationReordering;
            bool successorDragStarted = action == CueRemovalAction.BeginSuccessorDrag;
            Assert.That(source.PageCount, Is.EqualTo(destinationReorderingChanged ? 1 : 2));
            Assert.That(destination.PageCount, Is.EqualTo(destinationReorderingChanged ? 2 : 1));
            Assert.That(captureReleases, Is.EqualTo(1));

            if (destinationReorderingChanged)
            {
                Assert.That(destination.AllowReordering, Is.True);
                Assert.That(source.GetPage(0), Is.SameAs(sourceKept));
                Assert.That(source.SelectedPage, Is.SameAs(sourceKept));
                Assert.That(destination.GetPage(1), Is.SameAs(transferPage));
                Assert.That(destination.SelectedPage, Is.SameAs(transferPage));
                Assert.That(destinationSelectionChanges, Is.EqualTo(1));
            }
            else
            {
                Assert.That(source.GetPage(1), Is.SameAs(transferPage));
                Assert.That(destinationSelectionChanges, Is.Zero);
            }

            using (ControlFrame afterRetiredRelease = coordinator.Capture())
                Assert.That(HasTabTransferCue(afterRetiredRelease), Is.EqualTo(successorDragStarted));

            if (successorDragStarted)
            {
                Assert.That(successorPressStarted, Is.True);
                coordinator.PointerReleased(destinationX, destinationY);
                Assert.That(source.PageCount, Is.EqualTo(1));
                Assert.That(source.GetPage(0), Is.SameAs(sourceKept));
                Assert.That(destination.PageCount, Is.EqualTo(2));
                Assert.That(destination.GetPage(1), Is.SameAs(transferPage));
                Assert.That(destination.SelectedPage, Is.SameAs(transferPage));
                Assert.That(captureReleases, Is.EqualTo(2));
            }
            else if (action == CueRemovalAction.DisposeLink)
            {
                Assert.That(source.DockLink, Is.Null);
                Assert.That(destination.DockLink, Is.Null);
            }

            if (action == CueRemovalAction.ShrinkHostClip)
            {
                Assert.That(source.DockLink, Is.SameAs(link));
                Assert.That(destination.DockLink, Is.SameAs(link));
                Assert.That(source.SelectedPage, Is.SameAs(transferPage));
                Assert.That(destination.GetPage(0), Is.SameAs(destinationPage));
                Assert.That(destination.SelectedPage, Is.SameAs(destinationPage));
                Assert.That(transferPage.IsDisposed, Is.False);
                Assert.That(coordinator.TryGetDisplayPlacement(destination.Headers[0], out LogicalBounds clippedBounds, out _), Is.True);
                LogicalBounds clippedHostViewport = coordinator.InputHostViewport;
                Assert.That(clippedHostViewport.Height, Is.LessThan(height));
                Assert.That(clippedBounds.Contains(destinationX, destinationY), Is.True);
                Assert.That(clippedHostViewport.Contains(destinationX, destinationY), Is.False);
                Assert.That(clippedBounds.Intersects(clippedHostViewport), Is.True,
                    "Part of the destination title remains visible after the host clip shrinks.");
                Assert.That(coordinator.TryGetDisplayPlacement(source.Headers[1], out LogicalBounds clippedSourceBounds,
                    out _), Is.True);
                Assert.That(clippedSourceBounds.Bottom, Is.LessThanOrEqualTo(clippedHostViewport.Bottom),
                    "Shrinking the height must not clip the source title.");
            }

            coordinator.PointerReleased(destinationX, destinationY);
            Assert.That(captureReleases, Is.EqualTo(successorDragStarted ? 2 : 1));
            Assert.That(destination.PageCount, Is.EqualTo(successorDragStarted || destinationReorderingChanged ? 2 : 1));
            using ControlFrame finalFrame = coordinator.Capture();
            Assert.That(HasTabTransferCue(finalFrame), Is.False);
        }
    }

    private static bool HasTabTransferCue(ControlFrame frame) => frame.DrawOrder.Any(item => item.Origin is null &&
        HasCapturedBackground(item, new RgbaColor(230, 168, 23, 255)));

    private static bool HasCapturedBackground(CapturedControl item, RgbaColor colour) =>
        item.Decoration?.Background == colour || item.Drawing is RectangleDrawing rectangle && rectangle.Colour == colour;

    private static void Click(ControlCoordinator coordinator, LogicalBounds bounds)
    {
        double x = bounds.X + bounds.Width / 2;
        double y = bounds.Y + bounds.Height / 2;
        Assert.That(coordinator.PointerPressed(x, y), Is.True);
        coordinator.PointerReleased(x, y);
    }
}
