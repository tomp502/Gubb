using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Layout;
using Gubb.UiPilot.Protocol;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class PopupInputRoutingTests
{
    private static readonly LogicalBounds Content = new(0, 0, 500, 180);
    private static readonly LogicalBounds OwnerBounds = new(20, 20, 160, 36);
    private static readonly TextContentMeasurer MeasureText = (text, _, size, _, _, _, _, _) =>
        new TextContentMetrics(text.Length * size * 0.5, text.Length * size * 0.5, size * 1.2);

    private sealed class MenuHarness : IDisposable
    {
        internal Button Target { get; } = new("Menu");
        internal ControlCoordinator Coordinator { get; }
        internal ContextMenuSession Session { get; }
        private readonly LogicalBounds _content;

        internal MenuHarness(MenuAction[] actions, LogicalBounds? content = null)
        {
            _content = content ?? Content;
            Coordinator = new([new ControlPlacement(Target, OwnerBounds)], Target, () => { });
            Session = new(Target, _ => actions, () => null, () => null, () => { });
        }

        internal MenuOperationContext Context(double x = 30, double y = 30)
        {
            OverlayHostFacts facts = new(true, true, true, false, false, true, 1);
            ControlCoordinator.MenuInputState state = Coordinator.CaptureMenuInputState();
            return new(Coordinator, _content, true, 1, MenuInvocation.Pointer, x, y, () => facts,
                () => Coordinator.Update(_content, _ => [new ControlPlacement(Target, OwnerBounds)]),
                () => { }, () => { }, () => { }, RetireInvalidMenuTarget: _ =>
                    new(ControlCoordinator.MenuInputCompletion.Completed, false), OperationSerial: state.OperationSerial);
        }

        internal void Open()
        {
            Assert.That(Session.TryOpen(Context()), Is.EqualTo(MenuOpenResult.Opened));
            Assert.That(Session.Observe(Context()), Is.True);
        }

        public void Dispose()
        {
            Session.Dispose();
            Coordinator.Dispose();
        }
    }

    private sealed class DropDownHarness : IDisposable
    {
        internal DropDownList Owner { get; }
        internal ControlCoordinator Coordinator { get; }
        internal PopupOpenRequest Request { get; }
        internal DropDownListSession Session { get; }

        internal DropDownHarness(string[] captions)
        {
            Owner = new(captions.Select(caption => new DropDownOption(caption, caption)).ToArray(),
                captions.Length == 0 ? -1 : 0);
            Coordinator = new([new ControlPlacement(Owner, OwnerBounds)], null, () => { });
            Coordinator.Update(Content, _ => [new ControlPlacement(Owner, OwnerBounds)]);
            Assert.That(Coordinator.SetKeyboardTarget(Owner), Is.True);
            Coordinator.SetKeyboardFocus(true);
            Assert.That(Coordinator.TryGetDisplayPlacement(Owner, out LogicalBounds bounds, out LogicalBounds clip), Is.True);
            Request = new(Owner, Owner, Coordinator, PopupInvocation.Pointer, bounds, clip, Coordinator.KeyboardFocusRevision);
            Session = new(Request, null, null, () => { });
        }

        internal PopupOperationContext Context(OverlayHostFacts? hostFacts = null) => new(Coordinator, Content, 1,
            () => hostFacts ?? new OverlayHostFacts(true, true, true, false, false, true, 1),
            () => Coordinator.Update(Content, _ => [new ControlPlacement(Owner, OwnerBounds)]),
            () => { }, () => { }, () => { });

        internal void Open() => Assert.That(Session.TryOpen(Context()), Is.EqualTo(PopupOpenResult.Opened));

        public void Dispose()
        {
            Session.Dispose();
            Request.Dispose();
            Coordinator.Dispose();
        }
    }

    private sealed class AnchoredPopupHarness : IDisposable
    {
        private static readonly LogicalBounds Content = new(0, 0, 500, 400);
        private static readonly TextContentMeasurer MeasureText = (text, _, size, _, _, _, _, _) =>
            new TextContentMetrics(text.Length * size * 0.5, text.Length * size * 0.5, size * 1.2);
        private readonly UiRoot _root = new();
        private readonly ControlCoordinator _coordinator;
        private readonly UiElement? _firstContentControl;
        private bool _current = true;
        internal Button Anchor { get; } = new("Open");
        internal TextBox Editor { get; } = new();
        internal Button Action { get; } = new("Apply");
        internal AnchoredPopupSession Session { get; }
        internal AnchoredPopup Handle { get; private set; } = null!;
        internal int BeforeCommitCalls { get; private set; }

        internal AnchoredPopupHarness(UiElement? firstContentControl = null)
        {
            _firstContentControl = firstContentControl;
            Anchor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            Anchor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
            Anchor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
            Editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            Editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(180));
            Editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(30));
            Action.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            Action.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
            Action.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(30));
            _root.AddChild(Anchor);
            _coordinator = new ControlCoordinator(_root, static () => { }, measureText: MeasureText);
            _coordinator.Update(Content);
            Assert.That(_coordinator.SetKeyboardTarget(Anchor), Is.True);
            _coordinator.SetKeyboardFocus(true);
            Assert.That(_coordinator.TryGetPopupOwnerPlacement(Anchor, out LogicalBounds anchor, out LogicalBounds clip), Is.True);
            UiElement CreateContent(AnchoredPopup popup)
                {
                    Handle = popup;
                    var content = new UiElement();
                    content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
                    content.AddChild(_firstContentControl ?? Editor);
                    content.AddChild(Action);
                    return content;
                }
            var request = new PopupOpenRequest(Anchor, _coordinator, PopupInvocation.Keyboard,
                anchor, clip, _coordinator.KeyboardFocusRevision, 260, 130, CreateContent);
            Session = new AnchoredPopupSession(request, CreateContent, null, MeasureText, static () => { });
            Session.BindHost(expected => _current && ReferenceEquals(Session, expected),
                expected =>
                {
                    expected.Dismiss(Context(), restoreFocus: true);
                    _current = false;
                    expected.Dispose();
                },
                expected =>
                {
                    expected.CommitPending(Context());
                    _current = false;
                    expected.Dispose();
                });
        }

        internal PopupOperationContext Context() => new(_coordinator, Content, 1,
            static () => new(true, true, true, false, false, true, 1),
            () => _coordinator.Update(Content), static () => { }, static () => { }, () => BeforeCommitCalls++);

        internal void Open()
        {
            Assert.That(Session.TryOpen(Context()), Is.EqualTo(PopupOpenResult.Opened));
            Assert.That(Session.Observe(Context()), Is.True);
        }

        public void Dispose()
        {
            if (_current) Session.Dispose();
            _coordinator.Dispose();
        }
    }

    [Test]
    public void PublicPopupRoutesSpaceAndEditingKeysToItsFocusedTextBoxIncludingRepeat()
    {
        using var fixture = new AnchoredPopupHarness();
        fixture.Open();
        fixture.Editor.Text = "abc";
        fixture.Editor.Select(fixture.Editor.Text.Length, 0);

        Assert.That(fixture.Session.RouteKey(fixture.Context(), PopupKey.Backspace, repeat: false,
            shift: false, control: false, alt: false, super: false).Route, Is.EqualTo(PopupRoute.Consumed));
        Assert.That(fixture.Session.RouteKey(fixture.Context(), PopupKey.Backspace, repeat: true,
            shift: false, control: false, alt: false, super: false).Route, Is.EqualTo(PopupRoute.Consumed));
        Assert.That(fixture.Editor.Text, Is.EqualTo("a"));

        Assert.That(fixture.Session.RouteText(fixture.Context(), " ", repeat: false,
            control: false, alt: false, super: false).Route, Is.EqualTo(PopupRoute.Consumed));
        Assert.That(fixture.Editor.Text, Is.EqualTo("a "));
        fixture.Editor.Select(1, 1);
        Assert.That(fixture.Session.RouteKey(fixture.Context(), PopupKey.Delete, repeat: false,
            shift: false, control: false, alt: false, super: false).Route, Is.EqualTo(PopupRoute.Consumed));
        Assert.That(fixture.Editor.Text, Is.EqualTo("a"));
    }

    [Test]
    public void PublicPopupEnterRechecksTheOriginalTargetAfterOrdinaryRouteMovesFocus()
    {
        var first = new Button("First");
        first.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        first.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        first.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(30));
        using var fixture = new AnchoredPopupHarness(first);
        fixture.Open();

        ControlCoordinator controls = fixture.Session.Controls!;
        Assert.That(controls.SetKeyboardTarget(first), Is.True);
        int firstClicks = 0;
        int actionClicks = 0;
        first.Click += (_, _) => firstClicks++;
        fixture.Action.Click += (_, _) => actionClicks++;

        PopupRouteResult declined = fixture.Session.RouteKey(fixture.Context(), PopupKey.Enter, repeat: false,
            shift: false, control: false, alt: false, super: false,
            ordinaryRoute: (coordinator, _, _, _, _, _, _, _) =>
            {
                Assert.That(coordinator.SetKeyboardTarget(fixture.Action), Is.True);
                return false;
            });

        Assert.That(declined.Route, Is.EqualTo(PopupRoute.Consumed));
        Assert.That(firstClicks, Is.Zero);
        Assert.That(actionClicks, Is.Zero,
            "Declining the original Enter route cannot activate its new focus target in the same input offer.");
        Assert.That(controls.FocusedControl, Is.SameAs(fixture.Action));

        PopupRouteResult fresh = fixture.Session.RouteKey(fixture.Context(), PopupKey.Enter, repeat: false,
            shift: false, control: false, alt: false, super: false);

        Assert.That(fresh.Route, Is.EqualTo(PopupRoute.Consumed));
        Assert.That(firstClicks, Is.Zero);
        Assert.That(actionClicks, Is.EqualTo(1),
            "A fresh Enter may activate the current target exactly once.");
        Assert.That(controls.FocusedControl, Is.SameAs(fixture.Action));
    }

    [Test]
    public void PublicPopupOffersTabToDataGridBeforeMovingToTheNextPopupField()
    {
        var grid = new DataGrid([new DataGridColumn("First", 120), new DataGridColumn("Second", 120)],
            [["one", "two"]]);
        using var fixture = new AnchoredPopupHarness(grid);
        fixture.Open();
        Assert.That(grid.SelectCell(0, 0, beginEdit: true), Is.True);
        Assert.That(fixture.Session.Observe(fixture.Context()), Is.True);
        ControlCoordinator popupControls = fixture.Session.Controls!;
        TextBox editor = grid.GetFocusCellEditor(0, 0)!;
        Assert.That(popupControls.SetKeyboardTarget(editor), Is.True);

        bool reject = true;
        grid.CellValidating += (_, args) =>
        {
            if (reject) args.Reject("Keep editing.");
        };
        editor.Text = "rejected draft";
        PopupRouteResult rejected = fixture.Session.RouteKey(fixture.Context(), PopupKey.Tab, repeat: false,
            shift: false, control: false, alt: false, super: false);
        Assert.That(rejected.Route, Is.EqualTo(PopupRoute.Consumed));
        Assert.That(grid.HasPendingEdit, Is.True);
        Assert.That(grid.TestingDraftText, Is.EqualTo("rejected draft"));
        Assert.That(grid.SelectedCell, Is.EqualTo((0, 0)));

        reject = false;
        PopupRouteResult internalMove = fixture.Session.RouteKey(fixture.Context(), PopupKey.Tab, repeat: false,
            shift: false, control: false, alt: false, super: false);
        Assert.That(internalMove.Route, Is.EqualTo(PopupRoute.Consumed));
        Assert.That(grid.HasPendingEdit, Is.False);
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("rejected draft"));
        Assert.That(grid.SelectedCell, Is.EqualTo((0, 1)));

        Assert.That(grid.SelectCell(0, 1, beginEdit: true), Is.True);
        Assert.That(fixture.Session.Observe(fixture.Context()), Is.True);
        TextBox lastEditor = grid.GetFocusCellEditor(0, 1)!;
        Assert.That(popupControls.SetKeyboardTarget(lastEditor), Is.True);
        Assert.That(fixture.Session.RouteKey(fixture.Context(), PopupKey.Tab, repeat: false,
            shift: false, control: false, alt: false, super: false).Route, Is.EqualTo(PopupRoute.Consumed));
        Assert.That(popupControls.FocusedControl, Is.SameAs(fixture.Action));
        Control lastCell = grid.GetFocusCellTarget(0, 1)!;
        Assert.That(fixture.Session.RouteKey(fixture.Context(), PopupKey.Tab, repeat: false,
            shift: true, control: false, alt: false, super: false).Route, Is.EqualTo(PopupRoute.Consumed));
        Assert.That(popupControls.FocusedControl, Is.SameAs(lastCell));
    }

    [Test]
    public void DataGrid_choice_popup_Escape_closes_popup_then_cancels_draft_and_Tab_commits_once()
    {
        var root = new UiRoot();
        var grid = new DataGrid(
            [DataGridColumn.FixedChoice("Status", 120, ["New", "Sent"]), new DataGridColumn("Notes", 120)],
            [["New", "memo"]]);
        root.AddChild(grid);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        coordinator.Update(Content);
        coordinator.SetKeyboardFocus(true);

        Assert.That(grid.SelectCell(0, 0, beginEdit: true), Is.True);
        DropDownList editor = (DropDownList)grid.GetFocusCellTarget(0, 0)!;
        Assert.That(coordinator.TryRequestFocus(editor, static () => true), Is.True);
        (PopupOpenRequest escapeRequest, DropDownListSession escapeSession) = OpenChoicePopup(editor, coordinator);

        PopupRouteResult closePopup = escapeSession.RouteKey(ChoiceContext(coordinator), PopupKey.Escape,
            repeat: false, shift: false, control: false, alt: false, super: false);
        Assert.That(closePopup.Route, Is.EqualTo(PopupRoute.Cancel));
        Assert.That(escapeSession.Dismiss(ChoiceContext(coordinator), restoreFocus: true), Is.True);
        escapeSession.Dispose();
        escapeRequest.Dispose();
        Assert.That(grid.HasPendingEdit, Is.True);
        Assert.That(grid.TestingMountedCellEditorCount, Is.EqualTo(1));
        Assert.That(coordinator.HandleFocusedKey(EditorKey.Escape, repeat: false, shift: false,
            control: false, alt: false, super: false, shortcut: false), Is.True);
        Assert.That(grid.HasPendingEdit, Is.False);
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("New"));

        Assert.That(grid.SelectCell(0, 0, beginEdit: true), Is.True);
        editor = (DropDownList)grid.GetFocusCellTarget(0, 0)!;
        Assert.That(coordinator.TryRequestFocus(editor, static () => true), Is.True);

        var validations = new List<DataGridCellValidatingEventArgs>();
        var changes = new List<DataGridCellChangedEventArgs>();
        grid.CellValidating += (_, args) => validations.Add(args);
        grid.CellChanged += (_, args) => changes.Add(args);

        (PopupOpenRequest choiceRequest, DropDownListSession choiceSession) = OpenChoicePopup(editor, coordinator);
        Assert.That(choiceSession.RouteKey(ChoiceContext(coordinator), PopupKey.Down, repeat: false).Route,
            Is.EqualTo(PopupRoute.Consumed));
        Assert.That(choiceSession.RouteKey(ChoiceContext(coordinator), PopupKey.Enter, repeat: false).Route,
            Is.EqualTo(PopupRoute.Commit));
        Assert.That(choiceSession.CommitPending(ChoiceContext(coordinator)), Is.True);
        choiceSession.Dispose();
        choiceRequest.Dispose();

        Assert.That(grid.TestingDraftText, Is.EqualTo("Sent"));
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("New"));
        Assert.That(validations, Is.Empty);
        Assert.That(changes, Is.Empty);

        (PopupOpenRequest dismissRequest, DropDownListSession dismissSession) = OpenChoicePopup(editor, coordinator);
        Assert.That(dismissSession.RouteKey(ChoiceContext(coordinator), PopupKey.Escape, repeat: false).Route,
            Is.EqualTo(PopupRoute.Cancel));
        Assert.That(dismissSession.Dismiss(ChoiceContext(coordinator), restoreFocus: true), Is.True);
        dismissSession.Dispose();
        dismissRequest.Dispose();
        Assert.That(grid.TestingDraftText, Is.EqualTo("Sent"));
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("New"));

        (PopupOpenRequest tabRequest, DropDownListSession tabSession) = OpenChoicePopup(editor, coordinator);
        Assert.That(tabSession.RouteKey(ChoiceContext(coordinator), PopupKey.Tab, repeat: false,
            shift: false, control: false, alt: false, super: false).Route, Is.EqualTo(PopupRoute.CancelContinueTab));
        Assert.That(tabSession.Dismiss(ChoiceContext(coordinator), restoreFocus: true), Is.True);
        tabSession.Dispose();
        tabRequest.Dispose();
        Assert.That(coordinator.HandleFocusedKey(EditorKey.Tab, repeat: false, shift: false,
            control: false, alt: false, super: false, shortcut: false), Is.True);
        Assert.That(grid.HasPendingEdit, Is.False);
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("Sent"));
        Assert.That(grid.SelectedCell, Is.EqualTo((0, 1)));
        Assert.That(validations, Has.Count.EqualTo(1));
        Assert.That((validations[0].Row, validations[0].Column, validations[0].OldText, validations[0].DraftText),
            Is.EqualTo((0, 0, "New", "Sent")));
        Assert.That(changes, Has.Count.EqualTo(1));
        Assert.That((changes[0].Row, changes[0].Column, changes[0].OldText, changes[0].NewText),
            Is.EqualTo((0, 0, "New", "Sent")));
        Assert.That(grid.TestingMountedCellEditorCount, Is.Zero);
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(grid.GetFocusCellTarget(0, 1)));
    }

    private static (PopupOpenRequest Request, DropDownListSession Session) OpenChoicePopup(
        DropDownList owner, ControlCoordinator coordinator)
    {
        Assert.That(coordinator.TryGetPopupOwnerPlacement(owner, out LogicalBounds bounds, out LogicalBounds clip), Is.True);
        var request = new PopupOpenRequest(owner, owner, coordinator, PopupInvocation.Keyboard,
            bounds, clip, coordinator.KeyboardFocusRevision);
        var session = new DropDownListSession(request, null, MeasureText, static () => { });
        Assert.That(session.TryOpen(ChoiceContext(coordinator)), Is.EqualTo(PopupOpenResult.Opened));
        Assert.That(session.Observe(ChoiceContext(coordinator)), Is.True);
        return (request, session);
    }

    private static PopupOperationContext ChoiceContext(ControlCoordinator coordinator) => new(coordinator, Content, 1,
        static () => new OverlayHostFacts(true, true, true, false, false, true, 1),
        () => coordinator.Update(Content), static () => { }, static () => { }, static () => { });

    [Test]
    public void PublicPopupCellChangedCanCloseThePopupDuringGridTabCommit()
    {
        var grid = new DataGrid([new DataGridColumn("First", 120), new DataGridColumn("Second", 120)],
            [["one", "two"]]);
        using var fixture = new AnchoredPopupHarness(grid);
        fixture.Open();
        Assert.That(grid.SelectCell(0, 0, beginEdit: true), Is.True);
        Assert.That(fixture.Session.Observe(fixture.Context()), Is.True);
        ControlCoordinator popupControls = fixture.Session.Controls!;
        TextBox editor = grid.GetFocusCellEditor(0, 0)!;
        Assert.That(popupControls.SetKeyboardTarget(editor), Is.True);
        editor.Text = "saved before close";
        int changeCount = 0;
        string? changedText = null;
        (int Row, int Column)? selectedWhenChanged = null;
        grid.CellChanged += (_, args) =>
        {
            changeCount++;
            changedText = args.NewText;
            selectedWhenChanged = grid.SelectedCell;
            fixture.Handle.Dismiss();
        };

        PopupRouteResult result = fixture.Session.RouteKey(fixture.Context(), PopupKey.Tab, repeat: false,
            shift: false, control: false, alt: false, super: false);

        Assert.That(result.Route, Is.EqualTo(PopupRoute.Cancel));
        Assert.That(fixture.Session.IsOpen, Is.False);
        Assert.That(changeCount, Is.EqualTo(1));
        Assert.That(changedText, Is.EqualTo("saved before close"));
        Assert.That(selectedWhenChanged, Is.EqualTo((0, 0)));
        Assert.That(grid.IsDisposed, Is.True);
    }

    [Test]
    public void PublicPopupRetiresAfterDismissRequestedByAThrowingTextChangedCallback()
    {
        using var fixture = new AnchoredPopupHarness();
        fixture.Open();
        fixture.Editor.TextChanged += (_, _) =>
        {
            fixture.Handle.Dismiss();
            throw new InvalidOperationException("text callback failed");
        };

        Assert.That(() => fixture.Session.RouteText(fixture.Context(), "x", repeat: false,
            control: false, alt: false, super: false), Throws.TypeOf<InvalidOperationException>()
            .With.Message.EqualTo("text callback failed"));
        Assert.That(fixture.Session.IsOpen, Is.False);
        Assert.That(fixture.Editor.IsDisposed, Is.True);
    }

    [Test]
    public void DropDownPointerReleaseCommitsOnlyTheMatchingPressedRow()
    {
        using var fixture = new DropDownHarness(["Alpha", "Beta", "Gamma"]);
        fixture.Open();
        LogicalBounds popup = fixture.Session.Bounds;
        double x = popup.X + 20;
        double y = popup.Y + 54;
        var left = new MenuPointerButton(MenuPointerButtonKind.Left);
        var right = new MenuPointerButton(MenuPointerButtonKind.Right);

        Assert.That(fixture.Session.RoutePointer(fixture.Context(), PopupPointerEvent.Press, left, x, y).Route,
            Is.EqualTo(PopupRoute.Consumed));
        PopupRouteResult mismatch = fixture.Session.RoutePointer(fixture.Context(), PopupPointerEvent.Release, right, x, y);
        Assert.That(mismatch.Route, Is.EqualTo(PopupRoute.Consumed));
        Assert.That(fixture.Owner.SelectedIndex, Is.Zero);
        PopupRouteResult release = fixture.Session.RoutePointer(fixture.Context(), PopupPointerEvent.Release, left, x, y);
        Assert.That(release.Route, Is.EqualTo(PopupRoute.Commit));
        Assert.That(fixture.Session.CommitPending(fixture.Context()), Is.True);
        Assert.That(fixture.Owner.SelectedIndex, Is.EqualTo(1));
        Assert.That(fixture.Session.IsOpen, Is.False);
        Assert.That(fixture.Owner.HasOpenInteraction, Is.False);
    }

    [Test]
    public void DropDownPointerReleaseOutsidePressedRowDoesNotCommit()
    {
        using var fixture = new DropDownHarness(["Alpha", "Beta", "Gamma"]);
        fixture.Open();
        LogicalBounds popup = fixture.Session.Bounds;
        var left = new MenuPointerButton(MenuPointerButtonKind.Left);
        fixture.Session.RoutePointer(fixture.Context(), PopupPointerEvent.Press, left, popup.X + 20, popup.Y + 20);

        PopupRouteResult release = fixture.Session.RoutePointer(fixture.Context(), PopupPointerEvent.Release,
            left, popup.Right - 5, popup.Bottom - 5);

        Assert.That(release.Route, Is.EqualTo(PopupRoute.Consumed));
        Assert.That(fixture.Session.IsOpen, Is.True);
        Assert.That(fixture.Owner.SelectedIndex, Is.Zero);
    }

    [Test]
    public void DropDownPageDownMovesTentativeSelectionByVisiblePage()
    {
        using var fixture = new DropDownHarness(Enumerable.Range(0, 12).Select(i => $"Choice {i}").ToArray());
        fixture.Open();

        PopupRouteResult page = fixture.Session.RouteKey(fixture.Context(), PopupKey.PageDown, repeat: false);

        Assert.That(page.Route, Is.EqualTo(PopupRoute.Consumed));
        Assert.That(fixture.Session.TestingTentativeIndex, Is.GreaterThan(0));
        Assert.That(fixture.Session.TestingTentativeIndex, Is.LessThan(12));
        Assert.That(fixture.Owner.SelectedIndex, Is.Zero);
    }

    [TestCase(true, false, false, false, false)]
    [TestCase(false, true, false, false, false)]
    [TestCase(false, false, true, false, false)]
    [TestCase(false, false, false, true, false)]
    [TestCase(false, false, false, false, true)]
    public void DropDownPageDownWithRepeatOrModifierIsConsumedWithoutChangingTentativeSelection(
        bool repeat, bool shift, bool control, bool alt, bool super)
    {
        using var fixture = new DropDownHarness(["Ax", "Ab", "Beta",
            .. Enumerable.Range(3, 9).Select(i => $"Choice {i}")]);
        fixture.Open();
        Assert.That(fixture.Session.RouteText(fixture.Context(), "a", repeat: false,
                control: false, alt: false, super: false).Route,
            Is.EqualTo(PopupRoute.Consumed));
        Assert.That(fixture.Session.TestingTentativeIndex, Is.EqualTo(1));

        PopupRouteResult page = fixture.Session.RouteKey(fixture.Context(), PopupKey.PageDown, repeat,
            shift, control, alt, super);

        Assert.That(page.Route, Is.EqualTo(PopupRoute.Consumed));
        Assert.That(fixture.Session.TestingTentativeIndex, Is.EqualTo(1));
        Assert.That(fixture.Owner.SelectedIndex, Is.Zero);
        Assert.That(fixture.Session.IsOpen, Is.True);

        Assert.That(fixture.Session.RouteText(fixture.Context(), "x", repeat: false,
                control: false, alt: false, super: false).Route,
            Is.EqualTo(PopupRoute.Consumed));
        Assert.That(fixture.Session.TestingTentativeIndex, Is.Zero);
        Assert.That(fixture.Owner.SelectedIndex, Is.Zero);
    }

    [TestCase(true, false, false, false)]
    [TestCase(false, true, false, false)]
    [TestCase(false, false, true, false)]
    [TestCase(false, false, false, true)]
    public void DropDownRejectedTextRepeatOrModifierPreservesTypeAheadPrefix(
        bool repeat, bool control, bool alt, bool super)
    {
        using var fixture = new DropDownHarness(["Ax", "Ab", "Beta"]);
        fixture.Open();

        Assert.That(fixture.Session.RouteText(fixture.Context(), "a", repeat: false,
                control: false, alt: false, super: false).Route,
            Is.EqualTo(PopupRoute.Consumed));
        Assert.That(fixture.Session.TestingTentativeIndex, Is.EqualTo(1));

        Assert.That(fixture.Session.RouteText(fixture.Context(), "b", repeat, control, alt, super).Route,
            Is.EqualTo(PopupRoute.Consumed));
        Assert.That(fixture.Session.TestingTentativeIndex, Is.EqualTo(1));

        Assert.That(fixture.Session.RouteText(fixture.Context(), "x", repeat: false,
                control: false, alt: false, super: false).Route,
            Is.EqualTo(PopupRoute.Consumed));
        Assert.That(fixture.Session.TestingTentativeIndex, Is.Zero);
        Assert.That(fixture.Owner.SelectedIndex, Is.Zero);
        Assert.That(fixture.Session.IsOpen, Is.True);
    }

    [Test]
    public void DropDownUnreadyHostConsumesTextAndRetiresThePopupWithoutChangingSelection()
    {
        using var fixture = new DropDownHarness(["Alpha", "Beta", "Gamma"]);
        fixture.Open();
        OverlayHostFacts unreadyHost = new(true, false, true, false, false, true, 1);

        PopupRouteResult result = fixture.Session.RouteText(fixture.Context(unreadyHost), "b", repeat: false,
            control: false, alt: false, super: false);

        Assert.That(result.Route, Is.EqualTo(PopupRoute.Consumed));
        Assert.That(fixture.Owner.SelectedIndex, Is.Zero);
        Assert.That(fixture.Session.IsOpen, Is.False);
        Assert.That(fixture.Session.TestingTentativeIndex, Is.EqualTo(-1));
    }

    [Test]
    public void DropDownWithNoChoicesDeclinesToOpen()
    {
        using var fixture = new DropDownHarness([]);

        Assert.That(fixture.Session.TryOpen(fixture.Context()), Is.EqualTo(PopupOpenResult.NoItems));

        Assert.That(fixture.Session.IsOpen, Is.False);
        Assert.That(fixture.Owner.SelectedIndex, Is.EqualTo(-1));
    }

    [Test]
    public void DropDownDownWithControlModifierRetainsExistingNavigationBehaviour()
    {
        using var fixture = new DropDownHarness(["Alpha", "Beta", "Gamma"]);
        fixture.Open();

        PopupRouteResult down = fixture.Session.RouteKey(fixture.Context(), PopupKey.Down, repeat: false,
            control: true);

        Assert.That(down.Route, Is.EqualTo(PopupRoute.Consumed));
        Assert.That(fixture.Session.TestingTentativeIndex, Is.EqualTo(1));
        Assert.That(fixture.Owner.SelectedIndex, Is.Zero);
    }

    [Test]
    public void DropDownMalformedTypeAheadResetsPrefixBeforeNextValidCharacter()
    {
        using var fixture = new DropDownHarness(["Alpha", "Beta", "Gamma"]);
        fixture.Open();

        Assert.That(fixture.Session.RouteText(fixture.Context(), "b", repeat: false,
                control: false, alt: false, super: false).Route,
            Is.EqualTo(PopupRoute.Consumed));
        Assert.That(fixture.Session.TestingTentativeIndex, Is.EqualTo(1));

        Assert.That(fixture.Session.RouteText(fixture.Context(), "\uD800", repeat: false,
                control: false, alt: false, super: false).Route,
            Is.EqualTo(PopupRoute.Consumed));
        Assert.That(fixture.Session.TestingTentativeIndex, Is.EqualTo(1));

        Assert.That(fixture.Session.RouteText(fixture.Context(), "g", repeat: false,
                control: false, alt: false, super: false).Route,
            Is.EqualTo(PopupRoute.Consumed));
        Assert.That(fixture.Session.TestingTentativeIndex, Is.EqualTo(2));
        Assert.That(fixture.Owner.SelectedIndex, Is.Zero);

        PopupRouteResult commit = fixture.Session.RouteKey(fixture.Context(), PopupKey.Enter, repeat: false);
        Assert.That(commit.Route, Is.EqualTo(PopupRoute.Commit));
        Assert.That(fixture.Session.CommitPending(fixture.Context()), Is.True);
        Assert.That(fixture.Owner.SelectedIndex, Is.EqualTo(2));
    }

    [Test]
    public void DropDownWheelOutsidePopupIsConsumedWithoutChangingTentativeChoice()
    {
        using var fixture = new DropDownHarness(Enumerable.Range(0, 12).Select(i => $"Choice {i}").ToArray());
        fixture.Open();
        int tentativeBefore = fixture.Session.TestingTentativeIndex;

        PopupRouteResult wheel = fixture.Session.RouteWheel(fixture.Context(), 490, 170, 0, 1, shift: false);

        Assert.That(wheel.Route, Is.EqualTo(PopupRoute.Consumed));
        Assert.That(fixture.Session.TestingTentativeIndex, Is.EqualTo(tentativeBefore));
        Assert.That(fixture.Session.IsOpen, Is.True);
    }

    [Test]
    public void ContextMenuPointerActivationCanContinueIntoSubmenuAndInvokeChildOnce()
    {
        var invoked = 0;
        using var fixture = new MenuHarness([
            new MenuAction("More", true, null, [new MenuAction("Nested", true, () => invoked++)])
        ]);
        fixture.Open();
        var left = new MenuPointerButton(MenuPointerButtonKind.Left);
        double parentX = fixture.Session.Bounds.X + 40;
        double parentY = fixture.Session.Bounds.Y + 23;

        Assert.That(fixture.Session.RoutePointerPress(fixture.Context(), left, parentX, parentY).Route,
            Is.EqualTo(MenuRoute.Consumed));
        Assert.That(fixture.Session.RoutePointerRelease(fixture.Context(), left, parentX, parentY).Route,
            Is.EqualTo(MenuRoute.SubmenuOpened));
        Assert.That(fixture.Session.Observe(fixture.Context()), Is.True);
        Assert.That(fixture.Session.HasOpenSubmenu, Is.True);
        Assert.That(PopupTestingAdapter.CreateMenuSnapshot(fixture.Session, null, includePaneIdentity: false)!
            .Rows.Any(row => row.Level == 1 && row.Label == "Nested"), Is.True);

        double childX = 20;
        double childY = fixture.Session.Bounds.Y + 26;
        Assert.That(fixture.Session.RoutePointerPress(fixture.Context(), left, childX, childY).Route,
            Is.EqualTo(MenuRoute.Consumed));
        MenuRouteResult activation = fixture.Session.RoutePointerRelease(fixture.Context(), left, childX, childY);
        Assert.That(activation.Route, Is.EqualTo(MenuRoute.Invoke));
        activation.Action!();
        Assert.That(invoked, Is.EqualTo(1));
    }

    [Test]
    public void ContextMenuWheelInConstrainedPaneScrollsVisibleRows()
    {
        using var fixture = new MenuHarness(Enumerable.Range(0, 8)
            .Select(i => new MenuAction($"Action {i}", true, () => { })).ToArray(), new(0, 0, 500, 120));
        fixture.Open();
        string[] before = PopupTestingAdapter.CreateMenuSnapshot(fixture.Session, null, includePaneIdentity: false)!
            .Rows.Select(row => row.Label).ToArray();
        Assert.That(before.Length, Is.LessThan(8));

        Assert.That(fixture.Session.RouteWheel(fixture.Context(), fixture.Session.Bounds.X + 100,
            fixture.Session.Bounds.Y + 50, 0, 60, shift: false), Is.True);
        Assert.That(fixture.Session.Observe(fixture.Context()), Is.True);
        string[] after = PopupTestingAdapter.CreateMenuSnapshot(fixture.Session, null, includePaneIdentity: false)!
            .Rows.Select(row => row.Label).ToArray();

        Assert.That(after, Is.Not.EqualTo(before));
        Assert.That(after[0], Is.EqualTo("Action 1"));

        Assert.That(fixture.Session.RouteWheel(fixture.Context(), fixture.Session.Bounds.X + 100,
            fixture.Session.Bounds.Y + 50, 0, -60, shift: false), Is.True);
        Assert.That(fixture.Session.Observe(fixture.Context()), Is.True);
        string[] returned = PopupTestingAdapter.CreateMenuSnapshot(fixture.Session, null, includePaneIdentity: false)!
            .Rows.Select(row => row.Label).ToArray();

        Assert.That(returned[0], Is.EqualTo("Action 0"));
        LogicalBounds pane = fixture.Session.Bounds;
        fixture.Session.PointerMoved(pane.X + 20, pane.Y + 58);
        Assert.That(PopupTestingAdapter.ReadMenuPointer(fixture.Session), Is.EqualTo((pane.X + 20, pane.Y + 58)));
    }

    [Test]
    public void DropDownPointerLeaveKeepsKeyboardChoiceAvailable()
    {
        using var fixture = new DropDownHarness(Enumerable.Range(0, 6).Select(i => $"Choice {i}").ToArray());
        fixture.Open();
        Assert.That(fixture.Session.TryGetAccessibilityChoice(2, out _, out _, out LogicalBounds visible,
            out _, out _, out _), Is.True);
        double x = visible.X + visible.Width / 2;
        double y = visible.Y + visible.Height / 2;

        Assert.That(fixture.Session.RoutePointer(fixture.Context(), PopupPointerEvent.Move,
            default, x, y).Route, Is.EqualTo(PopupRoute.Consumed));
        Assert.That(fixture.Session.TestingTentativeIndex, Is.EqualTo(2));

        Assert.That(fixture.Session.RoutePointer(fixture.Context(), PopupPointerEvent.Leave,
            default, x, y).Route, Is.EqualTo(PopupRoute.Consumed));
        Assert.That(fixture.Session.IsOpen, Is.True);
        Assert.That(fixture.Session.TestingTentativeIndex, Is.EqualTo(2));

        PopupRouteResult down = fixture.Session.RouteKey(fixture.Context(), PopupKey.Down, repeat: false);
        Assert.That(down.Route, Is.EqualTo(PopupRoute.Consumed));
        Assert.That(fixture.Session.TestingTentativeIndex, Is.EqualTo(3));
        Assert.That(fixture.Owner.SelectedIndex, Is.Zero);

        PopupRouteResult commit = fixture.Session.RouteKey(fixture.Context(), PopupKey.Enter, repeat: false);
        Assert.That(commit.Route, Is.EqualTo(PopupRoute.Commit));
        Assert.That(fixture.Session.CommitPending(fixture.Context()), Is.True);
        Assert.That(fixture.Owner.SelectedIndex, Is.EqualTo(3));
        Assert.That(fixture.Owner.SelectedValue, Is.EqualTo("Choice 3"));
    }

    [Test]
    public void MenuAdapterRejectsAnotherObservedRowAndPartiallyVisibleSubmenuRows()
    {
        MenuAction[] children = Enumerable.Range(0, 4)
            .Select(index => new MenuAction($"Child {index}", true, static () => { })).ToArray();
        using var fixture = new MenuHarness([
            new MenuAction("More", true, null, children),
            new MenuAction("Other", true, static () => { })
        ], new(0, 0, 500, 100));
        MenuOperationContext constrained = fixture.Context() with { ContentBounds = new(0, 0, 500, 100) };
        Assert.That(fixture.Session.TryOpen(constrained), Is.EqualTo(MenuOpenResult.Opened));
        Assert.That(fixture.Session.Observe(constrained), Is.True);
        TestingMenuSnapshot rootSnapshot = PopupTestingAdapter.CreateMenuSnapshot(fixture.Session, "Menu", includePaneIdentity: true)!;
        TestingMenuRow more = rootSnapshot.Rows.Single(row => row.Level == 0 && row.Label == "More");
        TestingMenuRow other = rootSnapshot.Rows.Single(row => row.Level == 0 && row.Label == "Other");
        TestingMenuActionTarget moreTarget = new("Menu", rootSnapshot.SessionVersion, rootSnapshot.OperationSerial,
            fixture.Session.TargetRegistrationId, fixture.Session.TargetAttachment, more.Level, more.Index, more.Label,
            more.Kind, more.PaneGeneration!.Value, more.PaneOpenerIndex!.Value, rootSnapshot.ChildGeneration,
            rootSnapshot.ChildOpenerIndex, rootSnapshot.HasOpenSubmenu, null, null, null);
        TestingMenuActionTarget otherTarget = new("Menu", rootSnapshot.SessionVersion, rootSnapshot.OperationSerial,
            fixture.Session.TargetRegistrationId, fixture.Session.TargetAttachment, other.Level, other.Index, other.Label,
            other.Kind, other.PaneGeneration!.Value, other.PaneOpenerIndex!.Value, rootSnapshot.ChildGeneration,
            rootSnapshot.ChildOpenerIndex, rootSnapshot.HasOpenSubmenu, null, null, null);
        Assert.That(PopupTestingAdapter.TryGetMenuActionPlacement(fixture.Session, moreTarget,
            out TestingMenuRowPlacement? morePlacement, out string? moreDetail), Is.True, moreDetail);
        Assert.That(PopupTestingAdapter.TryGetMenuActionPlacement(fixture.Session, otherTarget,
            out TestingMenuRowPlacement? otherPlacement, out string? otherDetail), Is.True, otherDetail);
        TestingMenuRowPlacement currentMore = morePlacement ?? throw new AssertionException("The current More row has no placement.");
        TestingMenuRowPlacement currentOther = otherPlacement ?? throw new AssertionException("The current Other row has no placement.");
        fixture.Session.PointerMoved(currentOther.HitX!.Value, currentOther.HitY!.Value);
        Assert.That(PopupTestingAdapter.ValidateMenuAction(fixture.Session, moreTarget, currentMore,
            currentOther.HitX.Value, currentOther.HitY.Value, out string? wrongRowDetail),
            Is.EqualTo(PopupTestingActionValidation.Refused), wrongRowDetail);

        fixture.Session.PointerMoved(currentMore.HitX!.Value, currentMore.HitY!.Value);
        Assert.That(fixture.Session.HasOpenSubmenu, Is.True,
            "Hovering the exact enabled submenu row opens its child without a click or keyboard command.");
        Assert.That(fixture.Session.Observe(constrained), Is.True);
        TestingMenuSnapshot childSnapshot = PopupTestingAdapter.CreateMenuSnapshot(fixture.Session, "Menu", includePaneIdentity: true)!;
        Assert.That(childSnapshot.ChildGeneration, Is.GreaterThan(rootSnapshot.ChildGeneration));
        Assert.That(childSnapshot.ChildOpenerIndex, Is.EqualTo(more.Index));
        TestingMenuRow partialChild = childSnapshot.Rows.Single(row => row.Level == 1 && row.Index == 2);
        var partialTarget = new TestingMenuActionTarget("Menu", childSnapshot.SessionVersion, childSnapshot.OperationSerial,
            fixture.Session.TargetRegistrationId, fixture.Session.TargetAttachment, partialChild.Level, partialChild.Index,
            partialChild.Label, partialChild.Kind, partialChild.PaneGeneration!.Value, partialChild.PaneOpenerIndex!.Value,
            childSnapshot.ChildGeneration, childSnapshot.ChildOpenerIndex, childSnapshot.HasOpenSubmenu, null, null, null);
        Assert.That(PopupTestingAdapter.TryGetMenuActionPlacement(fixture.Session, partialTarget,
            out TestingMenuRowPlacement? partialPlacement, out string? partialDetail), Is.True, partialDetail);
        Assert.That(partialPlacement!.Visible, Is.True);
        Assert.That(partialPlacement.FullyVisible, Is.False);
        Assert.That(PopupTestingAdapter.ValidateMenuAction(fixture.Session, partialTarget, partialPlacement,
            partialPlacement.HitX!.Value, partialPlacement.HitY!.Value, out string? visibilityDetail),
            Is.EqualTo(PopupTestingActionValidation.Refused), visibilityDetail);
    }

    [Test]
    public void RootPointerReleaseQueuesCurrentListRequestAndSessionCommitsTheChoice()
    {
        using var root = new UiRoot();
        var list = new DropDownList([
            new DropDownOption("Alpha", "alpha"),
            new DropDownOption("Beta", "beta")
        ], 0);
        list.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        list.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(180));
        list.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        root.AddChild(list);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        coordinator.Update(Content);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(list), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(list, out LogicalBounds bounds, out _), Is.True);
        var changes = new List<DropDownListSelectionChangedEventArgs>();
        list.SelectionChanged += (_, change) => changes.Add(change);
        double x = bounds.X + bounds.Width / 2;
        double y = bounds.Y + bounds.Height / 2;

        Assert.That(coordinator.PointerPressed(x, y), Is.True);
        Assert.That(list.IsPressed, Is.True);
        Assert.That(coordinator.TakePopupOpenRequest(includePointer: true), Is.Null);

        coordinator.PointerReleased(x, y);

        Assert.That(list.IsPressed, Is.False);
        PopupOpenRequest? request = coordinator.TakePopupOpenRequest(includePointer: true);
        Assert.That(request, Is.Not.Null);
        Assert.That(coordinator.TakePopupOpenRequest(includePointer: true), Is.Null);
        Assert.That(request!.Owner, Is.SameAs(list));
        Assert.That(request.FocusTarget, Is.SameAs(list));
        Assert.That(coordinator.IsPopupRequestCurrent(request), Is.True);
        using var session = new DropDownListSession(request, null, MeasureText, static () => { });
        PopupOperationContext context = new(coordinator, Content, 1,
            static () => new(true, true, true, false, false, true, 1),
            () => coordinator.Update(Content), static () => { }, static () => { }, static () => { });
        Assert.That(session.TryOpen(context), Is.EqualTo(PopupOpenResult.Opened));

        PopupRouteResult down = session.RouteKey(context, PopupKey.Down, repeat: false);
        Assert.That(down.Route, Is.EqualTo(PopupRoute.Consumed));
        PopupRouteResult commit = session.RouteKey(context, PopupKey.Enter, repeat: false);
        Assert.That(commit.Route, Is.EqualTo(PopupRoute.Commit));
        Assert.That(session.CommitPending(context), Is.True);

        Assert.That(list.SelectedIndex, Is.EqualTo(1));
        Assert.That(list.SelectedValue, Is.EqualTo("beta"));
        Assert.That(changes.Select(change => (change.OldIndex, change.OldValue, change.NewIndex, change.NewValue)),
            Is.EqualTo(new[] { (0, "alpha", 1, "beta") }));
        Assert.That(session.IsOpen, Is.False);
    }

    [Test]
    public void ResizedClosedListPressCancelsOutsideReleaseAndFreshPressUsesCurrentBounds()
    {
        using var root = new UiRoot();
        var list = new DropDownList([
            new DropDownOption("Alpha", "alpha"),
            new DropDownOption("Beta", "beta")
        ], 0);
        list.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        list.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(320));
        list.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        root.AddChild(list);

        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        coordinator.Update(Content);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(list), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(list, out LogicalBounds initialBounds, out _), Is.True);

        double y = initialBounds.Y + initialBounds.Height / 2;
        double originalX = initialBounds.X + initialBounds.Width / 2;

        Assert.That(coordinator.PointerPressed(originalX, y), Is.True);
        Assert.That(list.IsPressed, Is.True);

        list.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(140));
        coordinator.PointerMoved(originalX, y);
        Assert.That(list.IsPressed, Is.False);

        double currentX = initialBounds.X + 70;
        coordinator.PointerMoved(currentX, y);
        Assert.That(list.IsPressed, Is.True);

        list.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(60));
        coordinator.PointerReleased(currentX, y);

        Assert.That(list.IsPressed, Is.False);
        Assert.That(coordinator.TakePopupOpenRequest(includePointer: true), Is.Null);
        Assert.That(list.SelectedIndex, Is.Zero);
        Assert.That(list.SelectedValue, Is.EqualTo("alpha"));

        double freshX = initialBounds.X + 30;
        Assert.That(coordinator.PointerPressed(freshX, y), Is.True);
        coordinator.PointerReleased(freshX, y);

        using PopupOpenRequest? request = coordinator.TakePopupOpenRequest(includePointer: true);
        Assert.That(request, Is.Not.Null);
        Assert.That(coordinator.TakePopupOpenRequest(includePointer: true), Is.Null);
        Assert.That(request!.Owner, Is.SameAs(list));
        Assert.That(request.AnchorBounds.Width, Is.EqualTo(60));
        Assert.That(coordinator.IsPopupRequestCurrent(request), Is.True);
        Assert.That(list.SelectedIndex, Is.Zero);
        Assert.That(list.SelectedValue, Is.EqualTo("alpha"));
    }

    [Test]
    public void ReplacingListOptionsCancelsPressedOpenAndFreshRequestUsesReplacementOptions()
    {
        using var root = new UiRoot();
        var list = new DropDownList([
            new DropDownOption("Alpha", "alpha"),
            new DropDownOption("Beta", "beta")
        ], 0);
        list.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        list.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(180));
        list.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        root.AddChild(list);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        coordinator.Update(Content);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(list), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(list, out LogicalBounds bounds, out _), Is.True);
        var changes = new List<DropDownListSelectionChangedEventArgs>();
        list.SelectionChanged += (_, change) => changes.Add(change);
        double x = bounds.X + bounds.Width / 2;
        double y = bounds.Y + bounds.Height / 2;

        Assert.That(coordinator.PointerPressed(x, y), Is.True);
        Assert.That(list.IsPressed, Is.True);
        Assert.That(list.ReplaceOptions([
            new DropDownOption("Alpha revised", "alpha"),
            new DropDownOption("Beta revised", "beta")
        ], selectedIndex: 0), Is.True);
        coordinator.PointerReleased(x, y);
        Assert.That(list.IsPressed, Is.False);
        Assert.That(coordinator.TakePopupOpenRequest(includePointer: true), Is.Null);
        Assert.That(changes, Is.Empty);

        Assert.That(coordinator.PointerPressed(x, y), Is.True);
        coordinator.PointerReleased(x, y);
        PopupOpenRequest? request = coordinator.TakePopupOpenRequest(includePointer: true);
        Assert.That(request, Is.Not.Null);
        Assert.That(coordinator.TakePopupOpenRequest(includePointer: true), Is.Null);
        Assert.That(request!.Owner, Is.SameAs(list));
        Assert.That(request.FocusTarget, Is.SameAs(list));
        Assert.That(coordinator.IsPopupRequestCurrent(request), Is.True);
        Assert.That(list.Options.Select(option => (option.Text, option.Value)), Is.EqualTo(new[]
        {
            ("Alpha revised", "alpha"), ("Beta revised", "beta")
        }));
        using var session = new DropDownListSession(request, null, MeasureText, static () => { });
        PopupOperationContext context = new(coordinator, Content, 1,
            static () => new(true, true, true, false, false, true, 1),
            () => coordinator.Update(Content), static () => { }, static () => { }, static () => { });
        Assert.That(session.TryOpen(context), Is.EqualTo(PopupOpenResult.Opened));
        Assert.That(session.TestingTentativeIndex, Is.Zero);
        PopupRouteResult cancel = session.RouteKey(context, PopupKey.Escape, repeat: false);
        Assert.That(cancel.Route, Is.EqualTo(PopupRoute.Cancel));
        Assert.That(session.Dismiss(context, restoreFocus: true), Is.True);

        Assert.That(session.IsOpen, Is.False);
        Assert.That(list.SelectedIndex, Is.Zero);
        Assert.That(list.SelectedValue, Is.EqualTo("alpha"));
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(list));
        Assert.That(changes, Is.Empty);
    }

    [Test]
    public void ComboBoxValueChangeCancelsArrowPressAndFreshPressQueuesOnePopup()
    {
        using var root = new UiRoot();
        var combo = new ComboBox(["Alpha", "Beta"], "Alpha");
        combo.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        combo.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(180));
        combo.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(36));
        root.AddChild(combo);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        coordinator.Update(Content);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(combo.Editor), Is.True);
        Assert.That(coordinator.TryGetPopupOwnerPlacement(combo, out LogicalBounds expectedAnchor,
            out LogicalBounds expectedClip), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(combo.Arrow, out LogicalBounds arrowBounds, out _), Is.True);
        double x = arrowBounds.X + arrowBounds.Width / 2;
        double y = arrowBounds.Y + arrowBounds.Height / 2;

        Assert.That(coordinator.PointerPressed(x, y), Is.True);
        Assert.That(combo.Arrow.IsPressed, Is.True);
        combo.Text = "edited while pressed";
        coordinator.PointerReleased(x, y);

        Assert.That(combo.Arrow.IsPressed, Is.False);
        Assert.That(coordinator.TakePopupOpenRequest(includePointer: true), Is.Null,
            "A value change retires the old arrow receipt, so its release cannot open a popup.");

        Assert.That(coordinator.PointerPressed(x, y), Is.True);
        coordinator.PointerReleased(x + 200, y + 100);
        Assert.That(coordinator.TakePopupOpenRequest(includePointer: true), Is.Null,
            "A release outside the arrow cannot open a popup.");

        Assert.That(coordinator.PointerPressed(x, y), Is.True);
        coordinator.PointerReleased(x, y);

        PopupOpenRequest? request = coordinator.TakePopupOpenRequest(includePointer: true);
        Assert.That(request, Is.Not.Null);
        Assert.That(coordinator.TakePopupOpenRequest(includePointer: true), Is.Null);
        Assert.That(request!.Owner, Is.SameAs(combo));
        Assert.That(request.FocusTarget, Is.SameAs(combo.Editor));
        Assert.That(request.Invocation, Is.EqualTo(PopupInvocation.Pointer));
        Assert.That(request.AnchorBounds, Is.EqualTo(expectedAnchor));
        Assert.That(request.AnchorClip, Is.EqualTo(expectedClip));
        Assert.That(coordinator.IsPopupRequestCurrent(request), Is.True);
        request.Dispose();
    }

}
