using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class FocusRequestAndRevealCoverageTests
{
    private sealed class KeyboardCard : UiElement
    {
        internal int ClickCount { get; private set; }
        internal Action<bool>? FocusChanged { get; set; }

        internal KeyboardCard(bool clickable = true, bool keyboardActivation = true)
        {
            IsClickable = clickable;
            KeyboardActivation = keyboardActivation;
        }

        internal void SetKeyboardActivation(bool value) => KeyboardActivation = value;

        protected override void OnClick(EventArgs args)
        {
            ClickCount++;
            base.OnClick(args);
        }

        internal override void NotifyOwnedPartFocusChanged(bool focused) => FocusChanged?.Invoke(focused);
    }

    private sealed class RevokingFocusOwner : UiElement
    {
        private readonly Control _target;
        private readonly Action _onChoice;

        internal RevokingFocusOwner(Control target, Action onChoice)
        {
            _target = target;
            _onChoice = onChoice;
            AddChild(target);
        }

        protected override Control? GetFocusTarget()
        {
            _onChoice();
            return _target;
        }
    }

    private sealed class FocusChoiceOwner : UiElement
    {
        private Control _choice;
        private Func<bool> _isChoiceFocused = static () => false;

        internal TextBox? Editor { get; }
        internal TextBox First { get; }
        internal TextBox Second { get; }
        internal Control SelectedChoice => _choice;
        internal bool ChoiceWasQueriedAfterFocus { get; private set; }
        internal bool ChangeChoiceOnEditorDeparture { get; set; }

        internal FocusChoiceOwner(bool withPrivateEditor = false)
        {
            LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(180));
            LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(100));

            First = BlockEditor();
            Second = BlockEditor();
            _choice = First;
            AddChild(First);
            AddChild(Second);
            if (withPrivateEditor)
            {
                TextBox editor = new(this);
                Editor = editor;
                editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
                editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
                editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
                AddChild(editor);
            }
        }

        internal void ObserveChoiceFocus(Func<bool> isChoiceFocused) => _isChoiceFocused = isChoiceFocused;

        protected override Control? GetFocusTarget()
        {
            if (_isChoiceFocused()) ChoiceWasQueriedAfterFocus = true;
            return _choice;
        }

        internal override bool OwnsInputPart(Control part) => ReferenceEquals(part, Editor);

        internal override bool HandleOwnedPartFocusLeaving(Control part,
            ControlCoordinator.NumericFocusDisposition disposition, Control? nextFocusTarget)
        {
            if (!OwnsInputPart(part)) return false;
            if (ChangeChoiceOnEditorDeparture)
            {
                _choice = Second;
                ChangeChoiceOnEditorDeparture = false;
            }
            return true;
        }
    }
    [Test]
    public void Keyboard_enabled_element_is_a_real_tab_stop_and_reveals_its_editor()
    {
        var root = new UiRoot();
        var before = BlockEditor("before");
        var card = new KeyboardCard();
        var editor = BlockEditor("edit");
        card.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        card.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(180));
        card.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(52));
        card.AddChild(editor);
        var after = BlockEditor("after");
        UiElement viewport = Block(height: 72);
        viewport.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        UiElement content = Block();
        content.AddChild(before);
        content.AddChild(Block(height: 120));
        content.AddChild(card);
        content.AddChild(after);
        viewport.AddChild(content);
        root.AddChild(viewport);

        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        LogicalBounds bounds = new(0, 0, 220, 72);
        coordinator.Update(bounds);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.TryRequestFocus(before, static () => true), Is.True);

        Assert.That(coordinator.FocusNext(backwards: false), Is.True);
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(card));
        Assert.That(viewport.ScrollOffsetY, Is.GreaterThan(0));
        Assert.That(card.IsFocusVisible, Is.True);

        Assert.That(coordinator.FocusNext(backwards: false), Is.True);
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(editor));
        Assert.That(Selector.Parse(":focus-within").TryMatch(card, out _), Is.True);
        Assert.That(coordinator.FocusNext(backwards: false), Is.True);
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(after));

        Assert.That(coordinator.FocusNext(backwards: true), Is.True);
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(editor));
        Assert.That(coordinator.FocusNext(backwards: true), Is.True);
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(card));

        card.IsTabStop = false;
        Assert.That(coordinator.TryRequestFocus(card, static () => true), Is.True,
            "Tab exclusion does not prevent direct focus of an eligible action.");
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(card));
        Assert.That(coordinator.FocusNext(backwards: false), Is.True);
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(editor));
        Assert.That(coordinator.FocusNext(backwards: true), Is.True);
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(before));
    }

    [Test]
    public void Keyboard_activation_changes_cancel_only_the_held_keyboard_action()
    {
        var root = new UiRoot();
        var card = new KeyboardCard();
        card.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        card.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(180));
        card.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(52));
        root.AddChild(card);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        LogicalBounds bounds = new(0, 0, 220, 72);
        coordinator.Update(bounds);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.TryRequestFocus(card, static () => true), Is.True);

        Assert.That(coordinator.TryGetDisplayPlacement(card, out LogicalBounds cardBounds, out _), Is.True);
        double x = cardBounds.X + 4;
        double y = cardBounds.Y + cardBounds.Height - 4;
        Assert.That(coordinator.PointerPressed(x, y), Is.True);
        Assert.That(card.IsFocusVisible, Is.False, "A pointer action hides the keyboard focus cue.");
        card.SetKeyboardActivation(false);
        card.SetKeyboardActivation(true);
        coordinator.PointerReleased(x, y);
        Assert.That(card.ClickCount, Is.EqualTo(1), "Changing keyboard policy must not cancel a pointer press.");

        coordinator.SpacePressed(isRepeat: false);
        card.SetKeyboardActivation(false);
        card.SetKeyboardActivation(true);
        coordinator.SpaceReleased();
        Assert.That(card.ClickCount, Is.EqualTo(1), "Re-enabling cannot complete the retired Space press.");

        coordinator.SpacePressed(isRepeat: false);
        coordinator.SpaceReleased();
        Assert.That(card.ClickCount, Is.EqualTo(2), "A fresh Space press works after re-enabling.");
        Assert.That(card.IsFocusVisible, Is.True);
    }

    [Test]
    public void Hidden_and_zero_sized_plain_actions_do_not_take_keyboard_focus()
    {
        var root = new UiRoot();
        var hidden = new KeyboardCard();
        hidden.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        hidden.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        hidden.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        hidden.LocalStyle.Set(StyleProperties.Visibility, VisibilityMode.Hidden);
        var zeroSized = new KeyboardCard();
        zeroSized.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        zeroSized.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(0));
        zeroSized.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        var visible = new KeyboardCard();
        visible.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        visible.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        visible.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        root.AddChild(hidden);
        root.AddChild(zeroSized);
        root.AddChild(visible);

        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        coordinator.Update(new LogicalBounds(0, 0, 120, 140));
        coordinator.SetKeyboardFocus(true);

        Assert.That(coordinator.TryRequestFocus(hidden, static () => true), Is.False);
        Assert.That(coordinator.TryRequestFocus(zeroSized, static () => true), Is.False);
        Assert.That(coordinator.TryInvokeFocusedAction(hidden, static () => true), Is.False);
        Assert.That(coordinator.TryInvokeFocusedAction(zeroSized, static () => true), Is.False);
        coordinator.SpacePressed(isRepeat: false);
        coordinator.SpaceReleased();
        Assert.That(hidden.ClickCount, Is.Zero);
        Assert.That(zeroSized.ClickCount, Is.Zero);

        Assert.That(coordinator.FocusNext(backwards: false), Is.True);
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(visible));
        Assert.That(coordinator.TryInvokeFocusedAction(visible, static () => true), Is.True);
        Assert.That(visible.ClickCount, Is.EqualTo(1));
    }

    [Test]
    public void Hiding_a_tab_page_cancels_its_held_keyboard_action()
    {
        var root = new UiRoot();
        var card = new KeyboardCard();
        card.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        card.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        card.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        UiElement cardPage = Block();
        cardPage.AddChild(card);
        UiElement otherPage = Block();
        var tabs = new TabView([("Card", cardPage), ("Other", otherPage)]);
        tabs.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(140));
        tabs.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(100));
        root.AddChild(tabs);

        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        LogicalBounds bounds = new(0, 0, 140, 100);
        coordinator.Update(bounds);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.TryRequestFocus(card, static () => true), Is.True);

        coordinator.SpacePressed(isRepeat: false);
        tabs.SelectedIndex = 1;
        coordinator.Update(bounds);
        coordinator.SpaceReleased();

        Assert.That(card.ClickCount, Is.Zero, "A hidden page cannot complete its outstanding Space press.");

        tabs.SelectedIndex = 0;
        coordinator.Update(bounds);
        Assert.That(coordinator.TryRequestFocus(card, static () => true), Is.True);
        coordinator.SpacePressed(isRepeat: false);
        coordinator.SpaceReleased();
        Assert.That(card.ClickCount, Is.EqualTo(1), "Returning to the page allows a fresh keyboard action.");
    }

    [Test]
    public void Keyboard_action_requires_clickability_and_keyboard_opt_in()
    {
        using var mouseOnly = new KeyboardCard(clickable: true, keyboardActivation: false);
        using var keyboardOnly = new KeyboardCard(clickable: false, keyboardActivation: true);
        using var subscriptionOnly = new KeyboardCard(clickable: false, keyboardActivation: false);
        EventHandler observer = static (_, _) => { };
        subscriptionOnly.Click += observer;

        Assert.Multiple(() =>
        {
            Assert.That(mouseOnly.HasDirectKeyboardAction, Is.False);
            Assert.That(mouseOnly.IsTabTraversalCandidate, Is.False);
            Assert.That(keyboardOnly.HasDirectKeyboardAction, Is.False);
            Assert.That(keyboardOnly.IsTabTraversalCandidate, Is.False);
            Assert.That(subscriptionOnly.IsClickable, Is.True);
            Assert.That(subscriptionOnly.HasDirectKeyboardAction, Is.False);
            Assert.That(subscriptionOnly.IsTabTraversalCandidate, Is.False);
        });

        var keyboardFirst = new KeyboardCard(clickable: false, keyboardActivation: true);
        keyboardFirst.Click += observer;
        Assert.That(keyboardFirst.HasDirectKeyboardAction, Is.True);
        keyboardFirst.Click -= observer;
        Assert.That(keyboardFirst.HasDirectKeyboardAction, Is.False);

        var clickFirst = new KeyboardCard(clickable: true, keyboardActivation: false);
        Assert.That(clickFirst.HasDirectKeyboardAction, Is.False);
        clickFirst.SetKeyboardActivation(true);
        Assert.That(clickFirst.HasDirectKeyboardAction, Is.True);
    }

    [Test]
    public void ListView_pointer_selection_and_next_key_work_after_plain_element_focus()
    {
        var root = new UiRoot();
        var card = new KeyboardCard();
        card.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        card.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        card.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));

        var view = new ListView([new ListViewColumn("Name", 100)]);
        view.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        view.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        view.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(80));
        var first = new ListViewItem(["First"]);
        var second = new ListViewItem(["Second"]);
        view.AddItem(first);
        view.AddItem(second);
        root.AddChild(card);
        root.AddChild(view);

        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        coordinator.Update(new LogicalBounds(0, 0, 120, 140));
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.TryRequestFocus(card, static () => true), Is.True);

        Assert.That(coordinator.TryGetDisplayPlacement(view.Row(first)!, out LogicalBounds firstBounds, out _,
            requireEnabled: true), Is.True);
        double x = firstBounds.X + firstBounds.Width / 2;
        double y = firstBounds.Y + firstBounds.Height / 2;
        Assert.That(coordinator.PointerPressed(x, y), Is.True);
        coordinator.PointerReleased(x, y);

        Assert.That(view.SelectedItem, Is.SameAs(first));
        Assert.That(coordinator.HandleFocusedKey(EditorKey.Down, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);
        Assert.That(view.SelectedItem, Is.SameAs(second));
    }

    [Test]
    public void Vertical_scroll_requests_notify_only_when_the_clamped_offset_changes()
    {
        using var root = new UiRoot();
        UiElement viewport = Block(height: 40);
        viewport.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        UiElement content = Block();
        content.AddChild(Block(width: 100, height: 140));
        content.AddChild(Block(width: 100, height: 160));
        viewport.AddChild(content);
        root.AddChild(viewport);

        int layoutChanges = 0;
        using var coordinator = new ControlCoordinator(root, static () => { },
            classifiedChanged: (node, kind) =>
            {
                if (ReferenceEquals(node, viewport) && kind == UiChangeKind.Layout)
                    layoutChanges++;
            });
        coordinator.Update(new LogicalBounds(0, 0, 100, 40));

        viewport.ScrollTo(0);
        viewport.ScrollBy(-10);
        Assert.That(layoutChanges, Is.Zero, "Requests clamped to the current top need no layout notification.");

        viewport.ScrollTo(100);
        viewport.ScrollTo(0);
        Assert.That(layoutChanges, Is.EqualTo(2), "A reset replaces a pending request even while the displayed offset is still zero.");
        Assert.That(viewport.ScrollOffsetForLayout, Is.Zero);

        viewport.ScrollBy(40);
        viewport.ScrollBy(35);
        Assert.That(layoutChanges, Is.EqualTo(4), "Relative requests accumulate from the latest pending offset.");
        Assert.That(viewport.ScrollOffsetForLayout, Is.EqualTo(75));

        viewport.ScrollTo(500);
        viewport.ScrollBy(50);
        Assert.That(layoutChanges, Is.EqualTo(5), "The first request at the bottom changes the offset; later requests at that limit do not.");

        coordinator.Update(new LogicalBounds(0, 0, 100, 40));
        Assert.That(viewport.ScrollOffsetY, Is.EqualTo(260));
    }

    [Test]
    public void Two_axis_scroll_requests_keep_pending_offsets_and_notify_for_either_axis()
    {
        using var root = new UiRoot();
        UiElement viewport = Block(height: 100);
        viewport.LocalStyle.Set(LayoutProperties.OverflowX, OverflowMode.Auto);
        viewport.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        UiElement content = Block();
        content.AddChild(Block(width: 300, height: 300));
        viewport.AddChild(content);
        root.AddChild(viewport);

        int layoutChanges = 0;
        using var coordinator = new ControlCoordinator(root, static () => { },
            classifiedChanged: (node, kind) =>
            {
                if (ReferenceEquals(node, viewport) && kind == UiChangeKind.Layout)
                    layoutChanges++;
            });
        coordinator.Update(new LogicalBounds(0, 0, 100, 100));

        viewport.ScrollTo(80, 80);
        viewport.ScrollTo(0, 0);
        viewport.ScrollTo(0, 0);
        Assert.That(layoutChanges, Is.EqualTo(2), "An explicit reset replaces the pending offsets before layout.");

        viewport.ScrollTo(80, 80);
        viewport.ScrollTo(80, 120);
        Assert.That(layoutChanges, Is.EqualTo(4), "A Y-only movement still requests layout when X is unchanged.");

        viewport.ScrollBy(20, 10);
        viewport.ScrollBy(15, 5);
        Assert.That(layoutChanges, Is.EqualTo(6), "Relative two-axis movements accumulate from pending values.");

        coordinator.Update(new LogicalBounds(0, 0, 100, 100));
        Assert.That((viewport.ScrollOffsetX, viewport.ScrollOffsetY), Is.EqualTo((115d, 135d)));

        viewport.ScrollTo(double.MaxValue, double.MaxValue);
        viewport.ScrollTo(double.MaxValue, double.MaxValue);
        Assert.That(layoutChanges, Is.EqualTo(7), "Only the first request to the bottom changes either offset.");
        coordinator.Update(new LogicalBounds(0, 0, 100, 100));
        Assert.That((viewport.ScrollOffsetX, viewport.ScrollOffsetY), Is.EqualTo((200d, 200d)));

        BlockLayoutResult atLimit = coordinator.GetCompletedBlockLayout()!;
        long calculations = coordinator.FullBlockCalculationCount;
        viewport.ScrollBy(-12, -16);
        viewport.ScrollBy(12, 16);
        coordinator.Update(new LogicalBounds(0, 0, 100, 100));
        Assert.That(coordinator.GetCompletedBlockLayout(), Is.SameAs(atLimit));
        Assert.That(viewport.HasScrollOffsetXCandidate, Is.False);

        viewport.ScrollBy(-12, -16);
        viewport.ScrollBy(12, 16);
        coordinator.Update(new LogicalBounds(0, 0, 150, 100));
        Assert.That(coordinator.FullBlockCalculationCount, Is.EqualTo(calculations + 1));
        Assert.That((viewport.ScrollOffsetX, viewport.ScrollOffsetY), Is.EqualTo((150d, 200d)));
    }

    [Test]
    public void Explicit_request_matching_owned_horizontal_reveal_survives_stale_owner_clear()
    {
        using var root = new UiRoot();
        UiElement viewport = Block(height: 100);
        viewport.LocalStyle.Set(LayoutProperties.OverflowX, OverflowMode.Auto);
        viewport.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        UiElement content = Block();
        content.AddChild(Block(width: 300, height: 100));
        viewport.AddChild(content);
        root.AddChild(viewport);

        int layoutChanges = 0;
        using var coordinator = new ControlCoordinator(root, static () => { },
            classifiedChanged: (node, kind) =>
            {
                if (ReferenceEquals(node, viewport) && kind == UiChangeKind.Layout)
                    layoutChanges++;
            });
        coordinator.Update(new LogicalBounds(0, 0, 100, 100));

        var revealOwner = new object();
        viewport.SetPendingHorizontalScrollOffset(80, revealOwner);
        viewport.ScrollTo(80, viewport.ScrollOffsetY);
        viewport.ClearPendingHorizontalScrollOffset(revealOwner);
        coordinator.Update(new LogicalBounds(0, 0, 100, 100));

        Assert.That(layoutChanges, Is.EqualTo(1), "The matching explicit request replaces the pending reveal once.");
        Assert.That(viewport.ScrollOffsetX, Is.EqualTo(80));

        BlockLayoutResult completedLayout = coordinator.GetCompletedBlockLayout()!;
        long fullCalculations = coordinator.FullBlockCalculationCount;
        var cancelledRevealOwner = new object();
        viewport.SetPendingHorizontalScrollOffset(120, cancelledRevealOwner);
        viewport.ScrollTo(80, viewport.ScrollOffsetForLayout);
        viewport.ClearPendingHorizontalScrollOffset(cancelledRevealOwner);
        coordinator.Update(new LogicalBounds(0, 0, 100, 100));

        Assert.That(layoutChanges, Is.EqualTo(2), "The explicit reset replaces the pending reveal once.");
        Assert.That(viewport.HasScrollOffsetXCandidate, Is.False);
        Assert.That(viewport.ScrollOffsetX, Is.EqualTo(80));
        Assert.That(coordinator.GetCompletedBlockLayout(), Is.SameAs(completedLayout));
        Assert.That(coordinator.FullBlockCalculationCount, Is.EqualTo(fullCalculations));

        viewport.ScrollBy(5, 0);
        coordinator.Update(new LogicalBounds(0, 0, 100, 100));
        Assert.That(viewport.ScrollOffsetX, Is.EqualTo(85),
            "The next request starts at the committed offset, not the cancelled reveal.");
    }

    [Test]
    public void Composite_listbox_focus_request_targets_an_owned_row()
    {
        var root = new UiRoot();
        var list = new ListBox();
        var first = new ListItem("First target");
        var selected = new ListItem("Selected target");
        list.AddItem(first);
        list.AddItem(selected);
        list.SelectedItem = selected;
        root.AddChild(list);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        coordinator.Update(new LogicalBounds(0, 0, 240, 280));
        coordinator.SetKeyboardFocus(true);

        Assert.That(coordinator.TryRequestFocus((UiElement)list, static () => true), Is.True);
        Assert.That(coordinator.HasTypeAheadFocus, Is.True);
        Assert.That(list.SelectedItem, Is.SameAs(selected));
    }

    [Test]
    public void Composite_focus_request_does_not_choose_again_with_its_installed_destination()
    {
        var root = new UiRoot();
        var source = BlockEditor("source");
        var owner = new FocusChoiceOwner();
        root.AddChild(source);
        root.AddChild(owner);

        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        coordinator.Update(new LogicalBounds(0, 0, 220, 140));
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.TryRequestFocus(source, static () => true), Is.True);
        owner.ObserveChoiceFocus(() => ReferenceEquals(coordinator.TestingFocusedControl, owner.First));

        Assert.That(coordinator.TryRequestFocus((UiElement)owner, static () => true), Is.True);
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(owner.First));
        Assert.That(owner.ChoiceWasQueriedAfterFocus, Is.False,
            "The chooser must not be asked to choose again with its newly installed destination as current.");

        coordinator.InputText("next");
        Assert.That(owner.First.Text, Is.EqualTo("next"));
    }

    [Test]
    public void Changed_composite_choice_during_editor_departure_is_refused_until_next_request()
    {
        var root = new UiRoot();
        var owner = new FocusChoiceOwner(withPrivateEditor: true)
        {
            ChangeChoiceOnEditorDeparture = true
        };
        TextBox editor = owner.Editor!;
        root.AddChild(owner);

        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        coordinator.Update(new LogicalBounds(0, 0, 220, 140));
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.TryRequestFocus(editor, static () => true), Is.True);
        coordinator.InputText("draft");

        Assert.That(coordinator.TryRequestFocus((UiElement)owner, static () => true), Is.False);
        Assert.That(owner.SelectedChoice, Is.SameAs(owner.Second), "The editor departure changed the live choice.");
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(editor));
        Assert.That(editor.Text, Is.EqualTo("draft"));
        Assert.That(owner.First.Text, Is.Empty);
        Assert.That(owner.Second.Text, Is.Empty);

        Assert.That(coordinator.TryRequestFocus((UiElement)owner, static () => true), Is.True);
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(owner.Second));
        Assert.That(editor.Text, Is.EqualTo("draft"));
        coordinator.InputText("next");
        Assert.That(owner.Second.Text, Is.EqualTo("next"));
        Assert.That(owner.First.Text, Is.Empty);
    }

    [Test]
    public void Focus_notification_sees_new_attachment_and_successor_keeps_input()
    {
        var root = new UiRoot();
        var oldFocus = new KeyboardCard();
        var target = new KeyboardCard();
        var successor = new KeyboardCard();
        void Place(KeyboardCard card)
        {
            card.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            card.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
            card.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        }
        Place(oldFocus);
        Place(target);
        Place(successor);
        root.AddChild(oldFocus);
        root.AddChild(target);
        root.AddChild(successor);

        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        LogicalBounds viewport = new(0, 0, 120, 140);
        coordinator.Update(viewport);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.TryRequestFocus(oldFocus, static () => true), Is.True);
        long oldAttachment = coordinator.FocusedAttachmentVersion;

        Assert.That(root.RemoveChild(target), Is.True);
        root.AddChild(target);
        coordinator.Update(viewport);
        long targetAttachment = target.AttachmentVersion;
        Assert.That(targetAttachment, Is.Not.EqualTo(oldAttachment));

        UiElement? focusSeenInCallback = null;
        long attachmentSeenInCallback = -1;
        bool removedInCallback = false;
        bool successorAccepted = false;
        target.FocusChanged = focused =>
        {
            if (!focused) return;
            focusSeenInCallback = coordinator.TestingFocusedControl;
            attachmentSeenInCallback = coordinator.FocusedAttachmentVersion;
            removedInCallback = root.RemoveChild(target);
            successorAccepted = coordinator.TryRequestFocus(successor, static () => true);
        };

        Assert.That(coordinator.TryRequestFocus(target, static () => true), Is.False);
        Assert.That(focusSeenInCallback, Is.SameAs(target));
        Assert.That(attachmentSeenInCallback, Is.EqualTo(targetAttachment));
        Assert.That(removedInCallback, Is.True);
        Assert.That(successorAccepted, Is.True);
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(successor));
        Assert.That(coordinator.FocusedAttachmentVersion, Is.EqualTo(successor.AttachmentVersion));

        coordinator.SpacePressed(isRepeat: false);
        coordinator.SpaceReleased();
        Assert.That(successor.ClickCount, Is.EqualTo(1));
        Assert.That(target.ClickCount, Is.Zero);
    }

    [Test]
    public void Composite_focus_request_stops_when_host_authority_is_revoked()
    {
        var root = new UiRoot();
        int sourceClicks = 0;
        var source = new Button("Current focus");
        source.Click += (_, _) => sourceClicks++;
        UiElement column = FlexColumn(260, 280);
        bool hostAuthority = true;
        int choiceCalls = 0;
        var requested = new Button("Requested item");
        requested.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(160));
        requested.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        var owner = new RevokingFocusOwner(requested, () =>
        {
            choiceCalls++;
            hostAuthority = false;
        });
        owner.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        owner.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(180));
        owner.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        column.AddChild(source);
        column.AddChild(owner);
        root.AddChild(column);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        coordinator.Update(new LogicalBounds(0, 0, 260, 280));
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(source), Is.True);
        bool accepted = coordinator.TryRequestFocus(owner, () => hostAuthority);
        Assert.That(accepted, Is.False);
        Assert.That(choiceCalls, Is.GreaterThan(0), "The composite actually chose its requested part before permission was revoked.");
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(source),
            "Revoking host authority during composite choice leaves the current target focused.");
        coordinator.SpacePressed(isRepeat: false);
        coordinator.SpaceReleased();
        Assert.That(sourceClicks, Is.EqualTo(1));
    }

    [Test]
    public void Composite_focus_request_rejects_disabled_detached_and_foreign_owners()
    {
        var root = new UiRoot();
        var disabled = new ListBox { IsEnabled = false };
        root.AddChild(disabled);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        coordinator.Update(new LogicalBounds(0, 0, 240, 280));
        coordinator.SetKeyboardFocus(true);

        Assert.That(coordinator.TryRequestFocus((UiElement)disabled, static () => true), Is.False);
        Assert.That(coordinator.TryRequestFocus((UiElement)new ListBox(), static () => true), Is.False);

        var foreignRoot = new UiRoot();
        var foreign = new ListBox();
        foreignRoot.AddChild(foreign);
        Assert.That(coordinator.TryRequestFocus((UiElement)foreign, static () => true), Is.False);
        Assert.That(coordinator.HasTypeAheadFocus, Is.False);
    }

    [Test]
    public void Disabled_split_button_blocks_owned_parts_without_changing_their_local_enabled_state()
    {
        var root = new UiRoot();
        var split = new SplitButton { Text = "Save" };
        split.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        split.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(180));
        split.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        root.AddChild(split);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        coordinator.Update(new LogicalBounds(0, 0, 220, 80));
        coordinator.SetKeyboardFocus(true);

        int clicks = 0;
        split.Click += (_, _) => clicks++;
        split.MenuRequested += (_, _) => { };
        Button primary = split.PrimaryButton;
        Button arrow = split.ArrowButton;
        Assert.That(primary.IsEnabled, Is.True);
        Assert.That(arrow.IsEnabled, Is.True);
        Assert.That(ControlEnabledState.IsEnabled(primary), Is.True);
        Assert.That(ControlEnabledState.IsEnabled(arrow), Is.True);
        Assert.That(root.TryGetDisplayBounds(primary, out LayoutBox primaryBounds), Is.True);

        split.IsEnabled = false;
        coordinator.Update(new LogicalBounds(0, 0, 220, 80));
        Assert.That(primary.IsEnabled, Is.True,
            "Disabling the composite does not rewrite the owned Button's local enabled value.");
        Assert.That(arrow.IsEnabled, Is.True,
            "Disabling the composite does not rewrite the owned arrow's local enabled value.");
        Assert.That(ControlEnabledState.IsEnabled(primary), Is.False);
        Assert.That(ControlEnabledState.IsEnabled(arrow), Is.False);
        Assert.That(coordinator.TryRequestFocus(split, static () => true), Is.False);
        UiElement? focusBeforeDisabledPress = coordinator.FocusedControl;

        double clickX = primaryBounds.BorderBox.X + primaryBounds.BorderBox.Width / 2;
        double clickY = primaryBounds.BorderBox.Y + primaryBounds.BorderBox.Height / 2;
        Assert.That(coordinator.PointerPressed(clickX, clickY), Is.True,
            "The coordinator consumes the press even though the disabled primary cannot start an action.");
        coordinator.PointerReleased(clickX, clickY);
        Assert.That(coordinator.FocusedControl, Is.SameAs(focusBeforeDisabledPress));
        Assert.That(primary.IsPressed, Is.False);
        Assert.That(clicks, Is.Zero);

        split.IsEnabled = true;
        coordinator.Update(new LogicalBounds(0, 0, 220, 80));
        Assert.That(ControlEnabledState.IsEnabled(primary), Is.True);
        Assert.That(ControlEnabledState.IsEnabled(arrow), Is.True);
        Assert.That(coordinator.TryRequestFocus(split, static () => true), Is.True);
        Assert.That(coordinator.PointerPressed(clickX, clickY), Is.True);
        coordinator.PointerReleased(clickX, clickY);
        Assert.That(clicks, Is.EqualTo(1));
        Assert.That(primary.IsEnabled, Is.True);
        Assert.That(arrow.IsEnabled, Is.True);
    }

    [Test]
    public void Independent_text_box_remains_focusable_inside_a_disabled_scroll_viewport()
    {
        var root = new UiRoot();
        var viewport = new ScrollViewport { IsEnabled = false };
        viewport.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        viewport.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(80));
        UiElement content = Block();
        var editor = BlockEditor();
        content.AddChild(editor);
        content.AddChild(Block(height: 100));
        viewport.AddChild(content);
        root.AddChild(viewport);

        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        coordinator.Update(new LogicalBounds(0, 0, 240, 100));
        coordinator.SetKeyboardFocus(true);

        Assert.That(viewport.IsEnabled, Is.False);
        Assert.That(ControlEnabledState.IsEnabled(editor), Is.True,
            "ScrollViewport does not opt into disabling its independent children.");
        Assert.That(coordinator.TryRequestFocus(editor, static () => true), Is.True);
        coordinator.InputText("kept editable");
        Assert.That(editor.Text, Is.EqualTo("kept editable"));
        Assert.That(viewport.IsEnabled, Is.False);
    }

    [Test]
    public void Ordinary_focus_request_accepts_reconciliation_that_retires_hidden_textbox_focus()
    {
        var root = new UiRoot();
        UiElement column = FlexColumn(260, 180);
        UiElement oldAncestor = Block(width: 240, height: 32);
        var oldEditor = BlockEditor("old");
        var target = BlockEditor();
        oldAncestor.AddChild(oldEditor);
        column.AddChild(oldAncestor);
        column.AddChild(target);
        root.AddChild(column);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        coordinator.Update(new LogicalBounds(0, 0, 260, 180));
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(oldEditor), Is.True);

        oldAncestor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);

        Assert.That(coordinator.TryRequestFocus(target, static () => true), Is.True);
        coordinator.InputText("target");
        Assert.That(target.Text, Is.EqualTo("target"));
        Assert.That(oldEditor.Text, Is.EqualTo("old"));
    }

    [Test]
    public void Ordinary_focus_request_accepts_exact_selected_tab_header_repair_without_layout_update()
    {
        var root = new UiRoot();
        UiElement firstPage = Block(width: 260, height: 140);
        var oldEditor = BlockEditor("old");
        firstPage.AddChild(oldEditor);
        UiElement secondPage = Block(width: 260, height: 140);
        var target = BlockEditor();
        secondPage.AddChild(target);
        var tabs = new TabView([("A", firstPage), ("B", secondPage)]);
        tabs.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(260));
        tabs.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(180));
        root.AddChild(tabs);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        coordinator.Update(new LogicalBounds(0, 0, 260, 180));
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(oldEditor), Is.True);

        tabs.SelectedIndex = 1;

        Assert.That(coordinator.TryRequestFocus(target, static () => true), Is.True);
        coordinator.InputText("target");
        Assert.That(target.Text, Is.EqualTo("target"));
        Assert.That(oldEditor.Text, Is.EqualTo("old"));
    }

    [Test]
    public void Ordinary_focus_request_does_not_use_hidden_focus_retirement_to_admit_hidden_target()
    {
        var root = new UiRoot();
        UiElement column = FlexColumn(260, 180);
        UiElement oldAncestor = Block(width: 240, height: 32);
        var oldEditor = BlockEditor();
        var hiddenTarget = BlockEditor();
        oldAncestor.AddChild(oldEditor);
        column.AddChild(oldAncestor);
        column.AddChild(hiddenTarget);
        root.AddChild(column);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        coordinator.Update(new LogicalBounds(0, 0, 260, 180));
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(oldEditor), Is.True);

        column.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);

        Assert.That(coordinator.TryRequestFocus(hiddenTarget, static () => true), Is.False);
        Assert.That(coordinator.HasTextBoxFocus, Is.False);
    }

    [Test]
    public void Ordinary_focus_request_does_not_use_hidden_focus_retirement_after_host_authority_is_revoked()
    {
        var root = new UiRoot();
        UiElement column = FlexColumn(260, 180);
        UiElement oldAncestor = Block(width: 240, height: 32);
        var oldEditor = BlockEditor();
        var target = BlockEditor();
        var nextEditor = BlockEditor();
        oldAncestor.AddChild(oldEditor);
        column.AddChild(oldAncestor);
        column.AddChild(target);
        column.AddChild(nextEditor);
        root.AddChild(column);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        LogicalBounds viewport = new(0, 0, 260, 180);
        coordinator.Update(viewport);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(oldEditor), Is.True);

        bool accepted = coordinator.TryRequestFocus(target, () =>
        {
            oldAncestor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
            coordinator.Update(viewport);
            return false;
        });
        Assert.That(accepted, Is.False);
        Assert.That(coordinator.HasTextBoxFocus, Is.False);
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.Not.SameAs(target));
        Assert.That(coordinator.SetKeyboardTarget(nextEditor), Is.True);
        coordinator.InputText("next");
        Assert.That(nextEditor.Text, Is.EqualTo("next"),
            "The next explicit target still receives input after refresh retires the hidden editor.");
    }

    [Test]
    public void Ordinary_focus_request_preserves_newer_focus_set_by_host_authority_callback()
    {
        var root = new UiRoot();
        UiElement column = FlexColumn(260, 180);
        UiElement oldAncestor = Block(width: 240, height: 32);
        var oldEditor = BlockEditor("old");
        var requested = BlockEditor();
        var replacement = BlockEditor();
        oldAncestor.AddChild(oldEditor);
        column.AddChild(oldAncestor);
        column.AddChild(requested);
        column.AddChild(replacement);
        root.AddChild(column);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        coordinator.Update(new LogicalBounds(0, 0, 260, 180));
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(oldEditor), Is.True);
        oldAncestor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);

        bool accepted = coordinator.TryRequestFocus(requested, () =>
        {
            Assert.That(coordinator.SetKeyboardTarget(replacement), Is.True);
            return true;
        });

        Assert.That(accepted, Is.False);
        coordinator.InputText("replacement");
        Assert.That(replacement.Text, Is.EqualTo("replacement"));
        Assert.That(requested.Text, Is.Empty);
    }

    [Test]
    public void Tab_focus_reveals_target_through_inner_then_outer_auto_pane()
    {
        var root = new UiRoot();
        UiElement page = Block(width: 260);
        UiElement sourceRow = Block(width: 260, height: 30);
        sourceRow.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        sourceRow.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        var source = new Button("Start");
        source.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(80));
        source.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(30));
        sourceRow.AddChild(source);
        page.AddChild(sourceRow);

        UiElement outer = Block(height: 80);
        outer.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        outer.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        UiElement outerContent = Block();
        outerContent.AddChild(Block(height: 100));

        UiElement inner = Block(height: 50);
        inner.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        UiElement innerContent = Block();
        innerContent.AddChild(Block(height: 120));
        var target = new TextBox();
        target.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        target.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        target.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        target.IsTabStop = true;
        innerContent.AddChild(target);
        inner.AddChild(innerContent);
        outerContent.AddChild(inner);
        outer.AddChild(outerContent);
        page.AddChild(outer);
        root.AddChild(page);

        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        var viewport = new LogicalBounds(0, 0, 260, 200);
        coordinator.Update(viewport);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(source), Is.True);

        Assert.That(coordinator.FocusNext(backwards: false), Is.True);
        Assert.That(coordinator.HasTextBoxFocus, Is.True);
        Assert.That(inner.ScrollOffsetY, Is.GreaterThan(0));
        Assert.That(outer.ScrollOffsetY, Is.GreaterThan(0));
        Assert.That(root.TryGetDisplayBounds(target, out LayoutBox targetBounds), Is.True);
        Assert.That(root.TryGetDisplayBounds(inner, out LayoutBox innerBounds), Is.True);
        Assert.That(root.TryGetDisplayBounds(outer, out LayoutBox outerBounds), Is.True);
        Assert.That(targetBounds.BorderBox.Y, Is.GreaterThanOrEqualTo(innerBounds.ContentBox.Y));
        Assert.That(targetBounds.BorderBox.Bottom, Is.LessThanOrEqualTo(innerBounds.ContentBox.Bottom));
        Assert.That(targetBounds.BorderBox.Y, Is.GreaterThanOrEqualTo(outerBounds.ContentBox.Y));
        Assert.That(targetBounds.BorderBox.Bottom, Is.LessThanOrEqualTo(outerBounds.ContentBox.Bottom));
    }

    [Test]
    public void ComboBox_disables_and_restores_owned_parts_with_owner_state()
    {
        var root = new UiRoot();
        var combo = new ComboBox(["one", "two"], "one");
        Assert.That(combo.SelectedIndex, Is.EqualTo(-1));
        combo.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        combo.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(180));
        combo.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        root.AddChild(combo);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        coordinator.Update(new LogicalBounds(0, 0, 220, 80));
        coordinator.SetKeyboardFocus(true);

        AssertComboPartsEnabledSelector(combo, enabled: true);
        Assert.That(coordinator.TryRequestFocus(combo.Editor, static () => true), Is.True);
        combo.Editor.Select(combo.Text.Length, 0);
        int changes = 0;
        ComboBoxValueChangedEventArgs? change = null;
        combo.ValueChanged += (_, args) => { changes++; change = args; };

        combo.IsEnabled = false;
        coordinator.Update(new LogicalBounds(0, 0, 220, 80));
        AssertComboPartsEnabledSelector(combo, enabled: false);
        Assert.That(combo.Editor.IsEnabled, Is.False);
        Assert.That(combo.Arrow.IsEnabled, Is.False);
        Assert.That(coordinator.TryRequestFocus(combo.Editor, static () => true), Is.False);
        long disabledRevision = combo.Editor.InputRevision;
        coordinator.InputText("x");
        Assert.That(combo.Text, Is.EqualTo("one"));
        Assert.That(combo.Editor.InputRevision, Is.EqualTo(disabledRevision));
        Assert.That(changes, Is.Zero);

        combo.IsEnabled = true;
        coordinator.Update(new LogicalBounds(0, 0, 220, 80));
        AssertComboPartsEnabledSelector(combo, enabled: true);
        Assert.That(combo.Editor.IsEnabled, Is.True);
        Assert.That(combo.Arrow.IsEnabled, Is.True);
        Assert.That(coordinator.TryRequestFocus(combo.Editor, static () => true), Is.True);
        combo.Editor.Select(combo.Text.Length, 0);
        coordinator.InputText("two");

        Assert.That(combo.Text, Is.EqualTo("onetwo"));
        Assert.That(changes, Is.EqualTo(1));
        Assert.That(change, Is.Not.Null);
        Assert.That((change!.OldText, change.NewText, change.OldSelectedIndex, change.NewSelectedIndex),
            Is.EqualTo(("one", "onetwo", -1, -1)));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Pending_tree_and_list_reveals_follow_retained_form_order(bool reverseTreeAndList)
    {
        var root = new UiRoot();
        UiElement pane = Block(height: 80);
        pane.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        UiElement content = Block();
        var treeNode = new TreeNode("Tree target", "tree-target");
        var tree = new TreeView();
        tree.AddNode(treeNode);
        tree.SelectedNode = treeNode;
        var listItem = new ListItem("List target");
        var list = new ListBox();
        list.AddItem(listItem);
        list.SelectedItem = listItem;
        UiElement spacer = Block(height: 100);
        tree.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        tree.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        tree.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(100));
        list.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        list.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        list.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(100));

        if (reverseTreeAndList)
        {
            content.AddChild(list);
            content.AddChild(spacer);
            content.AddChild(tree);
        }
        else
        {
            content.AddChild(tree);
            content.AddChild(spacer);
            content.AddChild(list);
        }
        pane.AddChild(content);
        root.AddChild(pane);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        var viewport = new LogicalBounds(0, 0, 120, 80);
        coordinator.Update(viewport);
        pane.ScrollTo(0, 60);
        coordinator.Update(viewport);
        Assert.That(pane.ScrollOffsetY, Is.EqualTo(60));

        tree.RevealSelectedNode();
        list.RevealSelectedItem();
        coordinator.Update(viewport);

        Assert.That(tree.SelectedNode, Is.SameAs(treeNode));
        Assert.That(list.SelectedItem, Is.SameAs(listItem));
        Assert.That(tree.Caption(treeNode), Is.Not.Null);
        bool treeVisible = coordinator.TryGetDisplayPlacement(tree.Caption(treeNode)!, out _, out _, requireEnabled: false);
        Button listRow = list.Row(listItem)!;
        bool listVisible = coordinator.TryGetDisplayPlacement(listRow, out _, out _, requireEnabled: false);
        Assert.That(treeVisible, Is.EqualTo(reverseTreeAndList));
        Assert.That(listVisible, Is.EqualTo(!reverseTreeAndList));
        Assert.That(pane.ScrollOffsetY, Is.GreaterThan(0));
    }

    [Test]
    public void ListView_reveal_moves_outer_horizontal_viewport_without_changing_its_own_offset()
    {
        var root = new UiRoot();
        UiElement outer = Block(height: 80);
        outer.LocalStyle.Set(LayoutProperties.OverflowX, OverflowMode.Auto);
        outer.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        UiElement content = Block(width: 420);
        var view = new ListView([new ListViewColumn("Name", 70), new ListViewColumn("Value", 100)]);
        view.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        view.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(92));
        view.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(72));
        view.LocalStyle.Set(LayoutProperties.MarginLeft, 160d);
        var item = new ListViewItem(["Alpha", "one"]);
        view.AddItem(item);
        view.SelectedItem = item;
        content.AddChild(view);
        outer.AddChild(content);
        root.AddChild(outer);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        var viewport = new LogicalBounds(0, 0, 120, 80);
        coordinator.Update(viewport);
        outer.ScrollTo(160, 0);
        coordinator.Update(viewport);
        Assert.That(outer.ScrollOffsetX, Is.EqualTo(160));
        Assert.That(coordinator.SetKeyboardTarget(view.Row(item)!), Is.True);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.HandleFocusedKey(EditorKey.Right, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);
        coordinator.Update(viewport);
        double ownOffset = ((ScrollBarDrawing)view.HorizontalScrollBar.CaptureDrawing()).Offset;
        Assert.That(ownOffset, Is.GreaterThan(0));
        Assert.That(outer.ScrollOffsetX, Is.EqualTo(160));
        outer.ScrollTo(0, 0);
        coordinator.Update(viewport);
        Assert.That(outer.ScrollOffsetX, Is.Zero);

        view.RevealSelectedItem();
        coordinator.Update(viewport);

        Assert.That(view.SelectedItem, Is.SameAs(item));
        Assert.That(outer.ScrollOffsetX, Is.GreaterThan(0));
        Assert.That(((ScrollBarDrawing)view.HorizontalScrollBar.CaptureDrawing()).Offset, Is.EqualTo(ownOffset));
        Assert.That(view.ScrollOffsetY, Is.Zero);
        Assert.That(coordinator.TryGetDisplayPlacement(view.Row(item)!, out _, out LogicalBounds rowClip,
            requireEnabled: false), Is.True);
        Assert.That(rowClip.Width, Is.GreaterThan(0));
    }

    private static void AssertComboPartsEnabledSelector(ComboBox combo, bool enabled)
    {
        Assert.That(Selector.Parse(":disabled").TryMatch(combo.Editor, out _), Is.EqualTo(!enabled));
        Assert.That(Selector.Parse(":enabled").TryMatch(combo.Editor, out _), Is.EqualTo(enabled));
        Assert.That(Selector.Parse(":disabled").TryMatch(combo.Arrow, out _), Is.EqualTo(!enabled));
        Assert.That(Selector.Parse(":enabled").TryMatch(combo.Arrow, out _), Is.EqualTo(enabled));
    }

    [Test]
    public void ListViewRowEnabledSelectorDistinguishesControlFromUiElementAncestors()
    {
        var root = new UiRoot();
        var disabledUiElement = new UiElement { IsEnabled = false };
        ListView underUiElement = CreateSelectorListView(out ListViewItem uiItem);
        disabledUiElement.AddChild(underUiElement);
        root.AddChild(disabledUiElement);

        var disabledControl = new SelectorContainerControl { IsEnabled = false };
        ListView underControl = CreateSelectorListView(out ListViewItem controlItem);
        disabledControl.AddChild(underControl);
        root.AddChild(disabledControl);

        RgbaColor enabledColour = new(0, 120, 40, 255);
        RgbaColor disabledColour = new(160, 20, 20, 255);
        root.SetStyleSheets([new StyleSheet([
            new StyleRule(":enabled", new StyleDeclaration<RgbaColor>(StyleProperties.Color,
                StyleValue<RgbaColor>.From(enabledColour))),
            new StyleRule(":disabled", new StyleDeclaration<RgbaColor>(StyleProperties.Color,
                StyleValue<RgbaColor>.From(disabledColour)))
        ])]);
        _ = new StyleResolver().Update(root);

        ListViewRow uiRow = underUiElement.Row(uiItem)!;
        ListViewRow controlRow = underControl.Row(controlItem)!;
        Assert.That(underUiElement.IsEnabled, Is.True);
        Assert.That(underControl.IsEnabled, Is.True);
        Assert.That(uiRow.IsEnabled, Is.True);
        Assert.That(controlRow.IsEnabled, Is.True);
        Assert.That(uiRow.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> uiRowStyle), Is.True);
        Assert.That(uiRowStyle.Value, Is.EqualTo(enabledColour),
            "A disabled non-Control UiElement ancestor does not disable the ListView row selector state.");
        Assert.That(controlRow.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> controlRowStyle), Is.True);
        Assert.That(controlRowStyle.Value, Is.EqualTo(disabledColour),
            "A disabled Control ancestor does affect the ListView row selector state.");
    }

    private static ListView CreateSelectorListView(out ListViewItem item)
    {
        var view = new ListView([new ListViewColumn("Name", 80)]);
        item = new ListViewItem(["Row"]);
        view.AddItem(item);
        return view;
    }

    private sealed class SelectorContainerControl : Control
    {
        internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default) =>
            new RectangleDrawing(new RgbaColor(255, 255, 255, 255));

        internal override void ValidateLayoutContent() { }
    }

    private static UiElement Block(double? width = null, double? height = null)
    {
        var element = new UiElement();
        element.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        if (width.HasValue) element.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width.Value));
        if (height.HasValue) element.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height.Value));
        return element;
    }

    private static UiElement FlexColumn(double width, double height)
    {
        UiElement column = Block(width, height);
        column.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        column.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        return column;
    }

    private static TextBox BlockEditor(string text = "")
    {
        var editor = new TextBox { Text = text };
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        return editor;
    }

    private static TextContentMetrics MeasureText(string text, string? fontFamily, double fontSize, bool wrap,
        FontWeight weight = default, object? fontFamilyRequestIdentity = null, bool includeBaseline = false, TextSpacing spacing = default)
    {
        double width = text.Length * fontSize * 0.55;
        return new TextContentMetrics(width, width, fontSize * 1.2);
    }
}
