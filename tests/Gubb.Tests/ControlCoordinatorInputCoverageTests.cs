using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class ControlCoordinatorFocusAndSliderCoverageTests
{
    [Test]
    public void FocusVisibleTracksPointerAndKeyboardModalityWhenFocusStaysOnOneTarget()
    {
        var root = new UiRoot();
        Button button = FocusButton();
        root.AddChild(button);
        using var coordinator = CreateCoordinator(root, 100, 40);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(button), Is.True);
        Assert.That(button.IsFocused, Is.True);
        Assert.That(button.IsFocusVisible, Is.True);

        Assert.That(coordinator.PointerPressed(10, 10), Is.True);
        Assert.That(button.IsFocused, Is.True, "Pressing the already focused target must keep actual focus.");
        Assert.That(button.IsFocusVisible, Is.False, "Pointer input hides the navigation cue without changing focus.");
        coordinator.PointerMoved(11, 10);
        Assert.That(button.IsFocusVisible, Is.False, "Pointer movement does not change input modality.");
        coordinator.PointerReleased(11, 10);

        Assert.That(coordinator.HandleFocusedKey(EditorKey.SelectAll, false, false, false, false, false, false), Is.False);
        Assert.That(button.IsFocusVisible, Is.False, "SelectAll does not act as keyboard navigation or activation.");

        coordinator.SpacePressed(isRepeat: false);
        Assert.That(button.IsFocused, Is.True);
        Assert.That(button.IsFocusVisible, Is.True, "Space activation reveals the cue without changing focus.");
        coordinator.SpaceReleased();

        Assert.That(coordinator.PointerPressed(10, 10), Is.True);
        Assert.That(button.IsFocusVisible, Is.False, "A repeated press on the same focused target hides the cue again.");
        coordinator.PointerReleased(10, 10);
        Assert.That(coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, false, false, false, false, false), Is.True);
        Assert.That(button.IsFocused, Is.True, "A one-item Tab traversal may stay on the same control.");
        Assert.That(button.IsFocusVisible, Is.True, "Keyboard traversal restores the cue even when focus stays put.");
    }

    [Test]
    public void TabAndShiftTabTraverseFocusablesInRetainedTreeOrder()
    {
        var root = new UiRoot();
        var first = FocusSlider(); var second = FocusSlider(); var third = FocusSlider();
        root.AddChild(first); root.AddChild(second); root.AddChild(third);
        using var coordinator = CreateCoordinator(root, 100, 100);
        coordinator.SetKeyboardFocus(true);

        Assert.That(coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, false, false, false, false, false), Is.True);
        Assert.That(Focused(coordinator), Is.SameAs(first));
        coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, false, false, false, false, false);
        Assert.That(Focused(coordinator), Is.SameAs(second));
        coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, false, true, false, false, false);
        Assert.That(Focused(coordinator), Is.SameAs(first));
    }

    [Test]
    public void TabSkipsDisabledAndRemovedControlsAfterFocusReconciliation()
    {
        var root = new UiRoot();
        var first = FocusSlider(); var disabled = FocusSlider(); var last = FocusSlider();
        disabled.IsEnabled = false;
        root.AddChild(first); root.AddChild(disabled); root.AddChild(last);
        using var coordinator = CreateCoordinator(root, 100, 100);
        coordinator.SetKeyboardFocus(true);
        coordinator.SetKeyboardTarget(first);
        coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, false, false, false, false, false);
        Assert.That(Focused(coordinator), Is.SameAs(last));

        root.RemoveChild(last);
        coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, false, false, false, false, false);
        Assert.That(Focused(coordinator), Is.SameAs(first));
    }

    [Test]
    public void TabTraversalUsesShownAndInsertedControlsInCurrentTreeOrder()
    {
        var root = new UiRoot();
        var first = FocusSlider();
        var hidden = FocusSlider();
        hidden.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
        var last = FocusSlider();
        root.AddChild(first);
        root.AddChild(hidden);
        root.AddChild(last);
        using var coordinator = CreateCoordinator(root, 240, 120);

        hidden.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var inserted = FocusSlider();
        root.AddChild(inserted);
        coordinator.Update(new LogicalBounds(0, 0, 240, 120));
        coordinator.SetKeyboardFocus(true);

        Assert.That(coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, false, false, false, false, false), Is.True);
        Assert.That(Focused(coordinator), Is.SameAs(first));
        Assert.That(coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, false, false, false, false, false), Is.True);
        Assert.That(Focused(coordinator), Is.SameAs(hidden));
        Assert.That(coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, false, false, false, false, false), Is.True);
        Assert.That(Focused(coordinator), Is.SameAs(last));
        Assert.That(coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, false, false, false, false, false), Is.True);
        Assert.That(Focused(coordinator), Is.SameAs(inserted));
        Assert.That(coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, false, true, false, false, false), Is.True);
        Assert.That(Focused(coordinator), Is.SameAs(last));
        Assert.That(coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, false, true, false, false, false), Is.True);
        Assert.That(Focused(coordinator), Is.SameAs(hidden));
    }

    [Test]
    public void RadioTabUsesSelectedPositionAndArrowNavigationSkipsDisabledMembers()
    {
        var root = new UiRoot();
        using var group = new RadioButtonGroup(root);
        Button before = FocusButton();
        var first = new RadioButton(group) { IsTabStop = true };
        Button between = FocusButton();
        var disabled = new RadioButton(group) { IsEnabled = false, IsTabStop = true };
        var selected = new RadioButton(group) { IsTabStop = true };
        Button after = FocusButton();
        foreach (RadioButton radio in new[] { first, disabled, selected })
        {
            radio.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            radio.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(24));
            radio.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        }
        root.AddChild(before);
        root.AddChild(first);
        root.AddChild(between);
        root.AddChild(disabled);
        root.AddChild(selected);
        root.AddChild(after);
        group.SelectedButton = selected;
        using var coordinator = CreateCoordinator(root, 200, 180);
        coordinator.SetKeyboardFocus(true);
        var changes = new List<(RadioButton? Old, RadioButton? New)>();
        group.SelectionChanged += (_, args) =>
        {
            changes.Add((args.OldButton, args.NewButton));
            Assert.That(group.SelectedButton, Is.SameAs(args.NewButton));
            if (args.NewButton is not null)
                Assert.That(Focused(coordinator), Is.SameAs(args.NewButton));
        };

        Assert.That(coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, false, false, false, false, false), Is.True);
        Assert.That(Focused(coordinator), Is.SameAs(before));
        Assert.That(coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, false, false, false, false, false), Is.True);
        Assert.That(Focused(coordinator), Is.SameAs(between));
        Assert.That(coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, false, false, false, false, false), Is.True);
        Assert.That(Focused(coordinator), Is.SameAs(selected));
        Assert.That(coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, false, false, false, false, false), Is.True);
        Assert.That(Focused(coordinator), Is.SameAs(after));
        Assert.That(coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, false, true, false, false, false), Is.True);
        Assert.That(Focused(coordinator), Is.SameAs(selected));
        Assert.That(group.SelectedButton, Is.SameAs(selected));
        Assert.That(changes, Is.Empty, "Tab traversal must not change radio selection.");

        Assert.That(coordinator.SetKeyboardTarget(selected), Is.True);
        Assert.That(coordinator.HandleFocusedKey(EditorKey.Right, false, false, false, false, false, false), Is.True);
        Assert.That(group.SelectedButton, Is.SameAs(first));
        Assert.That(Focused(coordinator), Is.SameAs(first));
        Assert.That(coordinator.HandleFocusedKey(EditorKey.Left, false, false, false, false, false, false), Is.True);
        Assert.That(group.SelectedButton, Is.SameAs(selected));
        Assert.That(Focused(coordinator), Is.SameAs(selected));
        Assert.That(changes, Is.EqualTo(new (RadioButton? Old, RadioButton? New)[]
        {
            (selected, first), (first, selected)
        }));

        group.SelectedButton = null;
        int changeCount = changes.Count;
        Assert.That(coordinator.SetKeyboardTarget(before), Is.True);
        Assert.That(coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, false, false, false, false, false), Is.True);
        Assert.That(Focused(coordinator), Is.SameAs(first), "without a selection, the first eligible group member occupies its tree position.");
        Assert.That(group.SelectedButton, Is.Null, "entering an unselected group with Tab does not select its member.");
        Assert.That(changes, Has.Count.EqualTo(changeCount));
    }

    [Test]
    public void RadioGroupWithNoTabStopsUsesFocusedMemberAsTraversalAnchor()
    {
        var root = new UiRoot();
        using var group = new RadioButtonGroup(root);
        Button before = FocusButton();
        var first = new RadioButton(group) { IsTabStop = false };
        Button between = FocusButton();
        var selected = new RadioButton(group) { IsTabStop = false };
        Button after = FocusButton();
        foreach (RadioButton radio in new[] { first, selected })
        {
            radio.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            radio.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(24));
            radio.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        }
        root.AddChild(before);
        root.AddChild(first);
        root.AddChild(between);
        root.AddChild(selected);
        root.AddChild(after);
        group.SelectedButton = selected;
        using var coordinator = CreateCoordinator(root, 200, 180);
        coordinator.SetKeyboardFocus(true);
        var changes = new List<(RadioButton? Old, RadioButton? New)>();
        group.SelectionChanged += (_, args) => changes.Add((args.OldButton, args.NewButton));

        Assert.That(first.IsEnabled, Is.True);
        Assert.That(selected.IsEnabled, Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(first, out _, out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(selected, out _, out _), Is.True);
        Assert.That(coordinator.SetKeyboardTarget(selected), Is.True);
        Assert.That(Focused(coordinator), Is.SameAs(selected));

        Assert.That(coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, false, false, false, false, false), Is.True);
        Assert.That(Focused(coordinator), Is.SameAs(after));
        Assert.That(group.SelectedButton, Is.SameAs(selected));
        Assert.That(changes, Is.Empty);

        Assert.That(coordinator.SetKeyboardTarget(selected), Is.True);
        Assert.That(coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, false, true, false, false, false), Is.True);
        Assert.That(Focused(coordinator), Is.SameAs(between));
        Assert.That(group.SelectedButton, Is.SameAs(selected));
        Assert.That(changes, Is.Empty);
    }

    [Test]
    public void ProgrammaticFocusRejectsDisabledAndUnplacedTargets()
    {
        var root = new UiRoot();
        var placed = FocusSlider(); var absent = FocusSlider();
        root.AddChild(placed);
        using var coordinator = CreateCoordinator(root, 100, 100);
        coordinator.SetKeyboardFocus(true);

        Assert.That(coordinator.SetKeyboardTarget(placed), Is.True);
        Assert.That(coordinator.SetKeyboardTarget(absent), Is.False);
        placed.IsEnabled = false;
        Assert.That(coordinator.SetKeyboardTarget(placed), Is.False);
        Assert.That(Focused(coordinator), Is.Null);
    }

    [Test]
    public void SliderKeyboardHonoursSmallLargeAndEndpointChanges()
    {
        var root = new UiRoot();
        var slider = FocusSlider();
        slider.SetRange(0, 20); slider.Value = 8; slider.SmallChange = 2; slider.LargeChange = 5;
        root.AddChild(slider);
        using var coordinator = CreateCoordinator(root, 100, 40);
        coordinator.SetKeyboardFocus(true); coordinator.SetKeyboardTarget(slider);

        Assert.That(slider.ApplyFocusedKeyCommand(coordinator, RangeControlKey.Right,
            isRepeat: false, shift: false, control: false, alt: false, super: false), Is.True);
        Assert.That(slider.Value, Is.EqualTo(10));
        Assert.That(coordinator.KeyboardNavigationKeyPressed(EditorKey.PageUp,
            isRepeat: false, shift: false, control: false, alt: false, super: false), Is.True);
        Assert.That(slider.Value, Is.EqualTo(15));
        Assert.That(slider.ApplyFocusedKeyCommand(coordinator, RangeControlKey.Home,
            isRepeat: false, shift: false, control: false, alt: false, super: false), Is.True);
        Assert.That(slider.Value, Is.Zero);
        Assert.That(slider.ApplyFocusedKeyCommand(coordinator, RangeControlKey.End,
            isRepeat: false, shift: false, control: false, alt: false, super: false), Is.True);
        Assert.That(slider.Value, Is.EqualTo(20));
    }

    [Test]
    public void SliderKeyboardClampsAtBothRangeEndsAndRejectsModifiers()
    {
        var root = new UiRoot();
        var slider = FocusSlider(); slider.SetRange(-2, 2); slider.Value = 2;
        root.AddChild(slider);
        using var coordinator = CreateCoordinator(root, 100, 40);
        coordinator.SetKeyboardFocus(true); coordinator.SetKeyboardTarget(slider);

        Assert.That(slider.ApplyFocusedKeyCommand(coordinator, RangeControlKey.Right,
            isRepeat: false, shift: false, control: false, alt: false, super: false), Is.True);
        Assert.That(slider.Value, Is.EqualTo(2));
        Assert.That(slider.ApplyFocusedKeyCommand(coordinator, RangeControlKey.Left,
            isRepeat: false, shift: true, control: false, alt: false, super: false), Is.False);
        Assert.That(slider.Value, Is.EqualTo(2));
        Assert.That(slider.ApplyFocusedKeyCommand(coordinator, RangeControlKey.Left,
            isRepeat: false, shift: false, control: true, alt: false, super: false), Is.False);
        Assert.That(slider.Value, Is.EqualTo(2));
        Assert.That(coordinator.RouteFocusedRangeKey(RangeControlKey.Left, isRepeat: false,
            shift: false, control: true, alt: false, super: false), Is.True);
        Assert.That(coordinator.KeyboardNavigationKeyPressed(EditorKey.PageUp, isRepeat: false,
            shift: true, control: false, alt: false, super: false), Is.False);
        Assert.That(coordinator.KeyboardNavigationKeyPressed(EditorKey.PageUp, isRepeat: false,
            shift: false, control: true, alt: false, super: false), Is.False);
        Assert.That(coordinator.KeyboardNavigationKeyPressed(EditorKey.PageUp, isRepeat: false,
            shift: false, control: false, alt: true, super: false), Is.False);
        Assert.That(coordinator.KeyboardNavigationKeyPressed(EditorKey.PageUp, isRepeat: false,
            shift: false, control: false, alt: false, super: true), Is.False);
        Assert.That(slider.Value, Is.EqualTo(2));
    }

    [Test]
    public void RangeSliderKeyboardRepeatMovesTheActiveEndAndStopsPublishingAtItsLimit()
    {
        var root = new UiRoot();
        var range = new RangeSlider();
        range.SetRange(0, 10);
        range.LowerValue = 2;
        range.UpperValue = 5;
        range.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        range.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        range.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        root.AddChild(range);

        using var coordinator = CreateCoordinator(root, 140, 40);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(range), Is.True);

        var changes = new List<(int Lower, int Upper)>();
        range.SelectionChanged += (_, args) => changes.Add((args.LowerValue, args.UpperValue));

        bool Press(EditorKey key, bool repeat = false) => coordinator.HandleFocusedKey(key, repeat, shift: false,
            control: false, alt: false, super: false, shortcut: false);

        Assert.That(Press(EditorKey.Down), Is.True);
        Assert.That(range.GetMovementRepeatTarget(range, EditorKey.Down), Is.EqualTo(MovementRepeatTarget.None));
        Assert.That(Press(EditorKey.Right), Is.True);
        Assert.That(range.GetMovementRepeatTarget(range, EditorKey.Right), Is.EqualTo(MovementRepeatTarget.FocusedPart));
        Assert.That(Press(EditorKey.Right, repeat: true), Is.True);
        Assert.That(Press(EditorKey.Right, repeat: true), Is.True);
        Assert.That(Press(EditorKey.Right, repeat: true), Is.True);

        Assert.That((range.LowerValue, range.UpperValue), Is.EqualTo((5, 5)));
        Assert.That(changes, Is.EqualTo(new[] { (3, 5), (4, 5), (5, 5) }),
            "The repeated key moves the lower end, then further input at the upper end leaves the selection unchanged.");

        Assert.That(Press(EditorKey.Up), Is.True);
        Assert.That(range.GetMovementRepeatTarget(range, EditorKey.Up), Is.EqualTo(MovementRepeatTarget.None));
        Assert.That(Press(EditorKey.Right), Is.True);
        Assert.That(Press(EditorKey.Right, repeat: true), Is.True);

        Assert.That((range.LowerValue, range.UpperValue), Is.EqualTo((5, 7)));
        Assert.That(changes, Is.EqualTo(new[] { (3, 5), (4, 5), (5, 5), (5, 6), (5, 7) }));
    }

    [Test]
    public void ExternalNavigationOfferRunsOnceAndDeclineKeepsPageAndKeyFallbacks()
    {
        var root = new UiRoot();
        ExternalNavigationSlider slider = FocusNavigationSlider();
        root.AddChild(slider);
        using var coordinator = CreateCoordinator(root, 100, 40);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(slider), Is.True);

        slider.NavigationHandler = input => input.Key == ControlNavigationKey.Down && input.Alt;
        Assert.That(coordinator.RouteClosedPopupKey(PopupKey.Down, repeat: false, shift: false, control: false,
            alt: true, super: false, out _, offerFocusedNavigation: true), Is.True);
        Assert.That(slider.Offers, Has.Count.EqualTo(1));
        Assert.That(slider.Offers[0].Key, Is.EqualTo(ControlNavigationKey.Down));
        Assert.That(slider.Offers[0].Alt, Is.True);

        slider.NavigationHandler = static _ => false;
        int beforeDeclinedAltDown = slider.Offers.Count;
        Assert.That(coordinator.RouteClosedPopupKey(PopupKey.Down, repeat: false, shift: false, control: false,
            alt: true, super: false, out _, offerFocusedNavigation: true), Is.False);
        Assert.That(slider.Offers.Count, Is.EqualTo(beforeDeclinedAltDown + 1), "Alt+Down is offered once.");

        int beforePage = slider.Value;
        Assert.That(coordinator.KeyboardNavigationKeyPressed(EditorKey.PageDown, isRepeat: false, shift: false,
            control: false, alt: false, super: false), Is.True);
        Assert.That(slider.Value, Is.EqualTo(beforePage - slider.LargeChange),
            "A current declined offer leaves the slider's ordinary PageDown action available.");

        foreach ((EditorKey editorKey, ControlNavigationKey navigationKey) in new[]
        {
            (EditorKey.Left, ControlNavigationKey.Left),
            (EditorKey.Right, ControlNavigationKey.Right),
            (EditorKey.Home, ControlNavigationKey.Home),
            (EditorKey.End, ControlNavigationKey.End)
        })
        {
            int offersBeforeKey = slider.Offers.Count;
            Assert.That(coordinator.HandleFocusedKey(editorKey, repeat: false, shift: false, control: false,
                alt: false, super: false, shortcut: false), Is.False);
            Assert.That(slider.Offers.Count, Is.EqualTo(offersBeforeKey + 1), $"{editorKey} is offered once.");
            Assert.That(slider.Offers[^1].Key, Is.EqualTo(navigationKey));
        }
    }

    [Test]
    public void DeclinedNavigationOfferCannotUseFallbackAfterFocusLeavesAndReturns()
    {
        var root = new UiRoot();
        ExternalNavigationSlider slider = FocusNavigationSlider();
        Button other = FocusButton();
        root.AddChild(slider);
        root.AddChild(other);
        using var coordinator = CreateCoordinator(root, 200, 40);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(slider), Is.True);

        int beforePage = slider.Value;
        slider.NavigationHandler = input =>
        {
            if (input.Key != ControlNavigationKey.PageDown) return false;
            Assert.That(coordinator.TryRequestFocus(other, static () => true), Is.True);
            Assert.That(coordinator.TryRequestFocus(slider, static () => true), Is.True);
            return false;
        };

        bool handled = coordinator.KeyboardNavigationKeyPressed(EditorKey.PageDown, isRepeat: false, shift: false,
            control: false, alt: false, super: false);
        Assert.That(slider.Value, Is.EqualTo(beforePage), "The old offer cannot continue into the PageDown fallback.");
        Assert.That(handled, Is.False);
        Assert.That(Focused(coordinator), Is.SameAs(slider));
        Assert.That(slider.Offers, Has.Count.EqualTo(1));

        slider.NavigationHandler = static input => input.Key == ControlNavigationKey.Right;
        Assert.That(coordinator.HandleFocusedKey(EditorKey.Right, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);
        Assert.That(slider.Offers[^1].Key, Is.EqualTo(ControlNavigationKey.Right));
        Assert.That(slider.Offers.Count(offer => offer.Key == ControlNavigationKey.Right), Is.EqualTo(1));
    }

    [Test]
    public void RangeSlider_pointer_change_publishes_one_redraw_and_keeps_clamped_drag_capturable()
    {
        var root = new UiRoot();
        var range = CreateRangeSlider(2, 5);
        root.AddChild(range);
        int redrawRequests = 0;
        using var coordinator = new ControlCoordinator(root, () => redrawRequests++);
        coordinator.Update(new LogicalBounds(0, 0, 140, 40));

        LogicalBounds controlBounds = Bounds(coordinator, range);
        LogicalBounds lowerThumb = range.GetPointerThumbBounds(controlBounds, lower: true, range.EffectiveThumbSize);
        double pressX = lowerThumb.X + lowerThumb.Width / 2, pressY = lowerThumb.Y + lowerThumb.Height / 2;
        var changes = new List<(int Lower, int Upper)>();
        range.SelectionChanged += (_, args) => changes.Add((args.LowerValue, args.UpperValue));

        Assert.That(coordinator.PointerPressed(pressX, pressY), Is.True);
        int redrawsBeforeMove = redrawRequests;
        coordinator.PointerMoved(pressX + 12, pressY);

        Assert.That(range.LowerValue, Is.EqualTo(3));
        Assert.That(changes, Is.EqualTo(new[] { (3, 5) }));
        Assert.That(redrawRequests, Is.EqualTo(redrawsBeforeMove + 1),
            "The value notification requests the redraw without a second root refresh.");

        coordinator.PointerMoved(pressX + 120, pressY);
        Assert.That(range.LowerValue, Is.EqualTo(5), "The dragged lower end clamps at the upper end.");
        Assert.That(coordinator.HasInputOwner, Is.True);
        coordinator.PointerMoved(pressX + 12, pressY);
        Assert.That(range.LowerValue, Is.EqualTo(3), "Reversing after the clamp continues the same drag.");
        coordinator.PointerReleased(pressX + 12, pressY);
        Assert.That(coordinator.HasInputOwner, Is.False);
        Assert.That(changes, Is.EqualTo(new[] { (3, 5), (5, 5), (3, 5) }));
    }

    [Test]
    public void RangeSlider_coincident_thumbs_choose_an_end_and_callback_disabling_cancels_capture()
    {
        var root = new UiRoot();
        var range = CreateRangeSlider(5, 5);
        root.AddChild(range);
        using var coordinator = CreateCoordinator(root, 140, 40);
        LogicalBounds controlBounds = Bounds(coordinator, range);
        LogicalBounds thumb = range.GetPointerThumbBounds(controlBounds, lower: true, range.EffectiveThumbSize);
        double pressX = thumb.X + thumb.Width / 2, pressY = thumb.Y + thumb.Height / 2;
        Assert.That(coordinator.PointerPressed(pressX, pressY), Is.True);
        coordinator.PointerMoved(pressX + 12, pressY);
        Assert.That((range.LowerValue, range.UpperValue), Is.EqualTo((5, 6)),
            "Moving right from coincident thumbs selects the upper end.");
        coordinator.PointerReleased(pressX + 12, pressY);

        range.LowerValue = 2;
        range.UpperValue = 5;
        coordinator.Update(new LogicalBounds(0, 0, 140, 40));
        LogicalBounds currentBounds = Bounds(coordinator, range);
        LogicalBounds lowerThumb = range.GetPointerThumbBounds(currentBounds, lower: true, range.EffectiveThumbSize);
        double currentX = lowerThumb.X + lowerThumb.Width / 2, currentY = lowerThumb.Y + lowerThumb.Height / 2;
        range.SelectionChanged += DisableAfterFirstChange;

        Assert.That(coordinator.PointerPressed(currentX, currentY), Is.True);
        coordinator.PointerMoved(currentX + 12, currentY);
        Assert.That(range.IsEnabled, Is.False);
        Assert.That(coordinator.HasInputOwner, Is.False);
        Assert.That((range.LowerValue, range.UpperValue), Is.EqualTo((3, 5)));

        void DisableAfterFirstChange(object? sender, RangeSliderSelectionChangedEventArgs args) => range.IsEnabled = false;
    }

    [Test]
    public void RangeSlider_translated_drag_maps_each_end_and_releases_after_relayout()
    {
        var root = new UiRoot();
        var range = CreateRangeSlider(2, 8);
        range.LocalStyle.Set(StyleProperties.Transform, new TransformList(
            TransformOperation.Translate(TransformLength.Pixels(40), TransformLength.Pixels(0))));
        root.AddChild(range);
        using var coordinator = CreateCoordinator(root, 220, 40);

        LogicalBounds initialBounds = Bounds(coordinator, range);
        LogicalBounds lowerThumb = range.GetPointerThumbBounds(initialBounds, lower: true, range.EffectiveThumbSize);
        double lowerX = lowerThumb.X + lowerThumb.Width / 2, lowerY = lowerThumb.Y + lowerThumb.Height / 2;
        Assert.That(coordinator.PointerPressed(lowerX, lowerY), Is.True);
        coordinator.PointerMoved(lowerX + 12, lowerY);
        Assert.That(range.LowerValue, Is.EqualTo(3));

        range.LocalStyle.Set(StyleProperties.Transform, new TransformList(
            TransformOperation.Translate(TransformLength.Pixels(60), TransformLength.Pixels(0))));
        coordinator.Update(new LogicalBounds(0, 0, 220, 40));
        LogicalBounds movedBounds = Bounds(coordinator, range);
        LogicalBounds movedLowerThumb = range.GetPointerThumbBounds(movedBounds, lower: true, range.EffectiveThumbSize);
        coordinator.PointerReleased(movedLowerThumb.X + movedLowerThumb.Width / 2,
            movedLowerThumb.Y + movedLowerThumb.Height / 2);
        Assert.That(range.LowerValue, Is.EqualTo(3));
        Assert.That(coordinator.HasInputOwner, Is.False);

        LogicalBounds upperThumb = range.GetPointerThumbBounds(movedBounds, lower: false, range.EffectiveThumbSize);
        double upperX = upperThumb.X + upperThumb.Width / 2, upperY = upperThumb.Y + upperThumb.Height / 2;
        Assert.That(coordinator.PointerPressed(upperX, upperY), Is.True);
        coordinator.PointerMoved(upperX + 12, upperY);
        Assert.That(range.UpperValue, Is.EqualTo(9));
        coordinator.PointerReleased(upperX + 12, upperY);
        Assert.That(range.UpperValue, Is.EqualTo(9));
        Assert.That(coordinator.HasInputOwner, Is.False);
    }

    private static RangeSlider CreateRangeSlider(int lower, int upper)
    {
        var range = new RangeSlider();
        range.SetRange(0, 10);
        range.LowerValue = lower;
        range.UpperValue = upper;
        range.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        range.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        range.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        return range;
    }

    private static LogicalBounds Bounds(ControlCoordinator coordinator, UiElement element)
    {
        Assert.That(coordinator.TryGetDisplayPlacement(element, out LogicalBounds bounds, out _), Is.True);
        return bounds;
    }

    [Test]
    public void SliderNavigationOverrideReceivesRightRepeatWithoutStockMovement()
    {
        var root = new UiRoot();
        var slider = new RightStepSlider();
        slider.SetRange(0, 20);
        slider.Value = 1;
        slider.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        slider.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(80));
        slider.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        root.AddChild(slider);

        using var coordinator = CreateCoordinator(root, 100, 40);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(slider), Is.True);
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(slider));
        Assert.That(slider.GetMovementRepeatTarget(slider, EditorKey.Right),
            Is.EqualTo(MovementRepeatTarget.FocusedPart));

        Assert.That(coordinator.HandleFocusedKey(EditorKey.Right, repeat: false, shift: false,
            control: false, alt: false, super: false, shortcut: false, ownerOnly: true), Is.True);
        Assert.That(slider.Value, Is.EqualTo(3));

        Assert.That(coordinator.HandleFocusedKey(EditorKey.Right, repeat: true, shift: false,
            control: false, alt: false, super: false, shortcut: false, ownerOnly: true), Is.True);
        Assert.That(slider.Value, Is.EqualTo(7));
        Assert.That(slider.NavigationRepeats, Is.EqualTo(new[] { false, true }));
    }

    [Test]
    public void SliderRefreshCallbackRetiresOldRangeKeyAndFreshFocusUsesReplacement()
    {
        var root = new UiRoot();
        var original = FocusSlider();
        var successor = FocusSlider();
        original.Value = 0;
        successor.Value = 0;
        root.AddChild(original);
        bool replaceOnRefresh = false;
        bool replacementCallbackRan = false;
        IReadOnlyList<ControlPlacement> Arrange(LogicalBounds viewport)
        {
            if (replaceOnRefresh && !replacementCallbackRan)
            {
                replacementCallbackRan = true;
                Assert.That(root.RemoveChild(original), Is.True);
                root.AddChild(successor);
            }
            return root.Children.OfType<Slider>()
                .Select((slider, index) => new ControlPlacement(slider, new LogicalBounds(0, index * 32, 120, 24)))
                .ToArray();
        }

        Func<LogicalBounds, IReadOnlyList<ControlPlacement>> arrange = Arrange;
        using var coordinator = new ControlCoordinator(root, arrange, static () => { });
        LogicalBounds viewport = new(0, 0, 160, 80);
        coordinator.Update(viewport, arrange);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(original), Is.True);
        int originalEvents = 0, successorEvents = 0;
        original.ValueChanged += (_, _) => originalEvents++;
        successor.ValueChanged += (_, _) => successorEvents++;

        original.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(121));
        replaceOnRefresh = true;
        Assert.That(coordinator.RouteFocusedRangeKey(RangeControlKey.Right, isRepeat: false,
            shift: false, control: false, alt: false, super: false), Is.True);

        Assert.That(replacementCallbackRan, Is.True, "The pending manual layout refresh replaced the focused slider.");
        Assert.That(original.Parent, Is.Null);
        Assert.That(original.IsAttached, Is.False);
        Assert.That(original.Value, Is.Zero);
        Assert.That(successor.Value, Is.Zero);
        Assert.That(originalEvents, Is.Zero);
        Assert.That(successorEvents, Is.Zero,
            "The key already routed to the original owner cannot be replayed against the replacement.");

        coordinator.Update(viewport, arrange);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(successor), Is.True);
        Assert.That(coordinator.RouteFocusedRangeKey(RangeControlKey.Right, isRepeat: false,
            shift: false, control: false, alt: false, super: false), Is.True);

        Assert.That(original.Value, Is.Zero);
        Assert.That(originalEvents, Is.Zero);
        Assert.That(successor.Value, Is.EqualTo(1));
        Assert.That(successorEvents, Is.EqualTo(1));
    }

    [Test]
    public void SliderPointerTrackClickMovesValueAndReleaseEndsCapture()
    {
        var root = new UiRoot();
        var slider = FocusSlider(); slider.SetRange(0, 100); slider.Value = 0;
        root.AddChild(slider);
        using var coordinator = CreateCoordinator(root, 200, 40);
        Assert.That(coordinator.PointerPressed(75, 15), Is.True);
        Assert.That(slider.Value, Is.GreaterThan(80));
        Assert.That(coordinator.HasSliderMouseInteraction, Is.True);
        coordinator.PointerReleased(75, 15);
        Assert.That(coordinator.HasSliderMouseInteraction, Is.False);
    }

    [Test]
    public void TranslatedSliderUsesDisplayedPositionAndSourceCoordinatesForPointerInput()
    {
        var root = new UiRoot();
        var slider = FocusSlider();
        slider.SetRange(0, 100);
        slider.Value = 0;
        slider.LocalStyle.Set(StyleProperties.Transform, new TransformList(
            TransformOperation.Translate(TransformLength.Pixels(40), TransformLength.Pixels(0))));
        root.AddChild(slider);
        using var coordinator = CreateCoordinator(root, 200, 40);
        Assert.That(coordinator.TryGetCompletedInputPlacement(slider, out LogicalBounds sourceBounds,
            out LogicalBounds sourceContent, out LogicalBounds sourceClip), Is.True);
        Assert.That(sourceBounds.X, Is.EqualTo(0));
        Assert.That(sourceContent.Width, Is.EqualTo(80));
        Assert.That(sourceClip.Intersect(sourceBounds), Is.EqualTo(sourceBounds),
            "Local input retains source geometry and receives the projected clip inverse-mapped to source space.");

        Assert.That(coordinator.PointerPressed(20, 12), Is.False);
        Assert.That(slider.Value, Is.Zero, "The old layout position is no longer a pointer hit.");
        Assert.That(coordinator.HasSliderMouseInteraction, Is.False);

        Assert.That(coordinator.PointerPressed(112, 12), Is.True);
        Assert.That(slider.Value, Is.GreaterThan(80), "The displayed position maps back to the source track.");
        Assert.That(coordinator.HasSliderMouseInteraction, Is.True);
        coordinator.PointerReleased(112, 12);
        Assert.That(coordinator.HasSliderMouseInteraction, Is.False);
    }

    [Test]
    public void TranslatedButtonMissesOldSiteAndClicksAtDisplayedSite()
    {
        var root = new UiRoot();
        var button = new Button("move") { IsTabStop = true };
        button.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        button.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(60));
        button.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        button.LocalStyle.Set(StyleProperties.Transform, new TransformList(
            TransformOperation.Translate(TransformLength.Pixels(80), TransformLength.Pixels(0))));
        root.AddChild(button);
        using var coordinator = CreateCoordinator(root, 160, 40);
        int clicks = 0;
        button.Click += (_, _) => clicks++;

        coordinator.PointerMoved(20, 12);
        Assert.That(button.IsHovered, Is.False);
        coordinator.PointerMoved(100, 12);
        Assert.That(button.IsHovered, Is.True);
        coordinator.PointerMoved(20, 12);
        Assert.That(button.IsHovered, Is.False);

        Assert.That(coordinator.PointerPressed(20, 12), Is.False);
        Assert.That(coordinator.PointerPressed(100, 12), Is.True);
        coordinator.PointerReleased(100, 12);

        Assert.That(clicks, Is.EqualTo(1));
        Assert.That(coordinator.IsPlacementHit(button, 20, 12), Is.False);
        Assert.That(coordinator.IsPlacementHit(button, 100, 12), Is.True);
    }

    [Test]
    public void TransformedButtonRemainsAvailableToKeyboardFocus()
    {
        var root = new UiRoot();
        var button = new Button("focus") { IsTabStop = true };
        button.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        button.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(60));
        button.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        button.LocalStyle.Set(StyleProperties.Transform, new TransformList(
            TransformOperation.Translate(TransformLength.Pixels(80), TransformLength.Pixels(0))));
        root.AddChild(button);
        using var coordinator = CreateCoordinator(root, 160, 40);
        int clicks = 0;
        button.Click += (_, _) => clicks++;
        coordinator.SetKeyboardFocus(true);

        Assert.That(coordinator.SetKeyboardTarget(button), Is.True);
        coordinator.SpacePressed(isRepeat: false);
        coordinator.SpaceReleased();

        Assert.That(clicks, Is.EqualTo(1));
    }

    [Test]
    public void ClippedScaledButtonOnlyReceivesInputInsideProjectedViewportClip()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var parent = new UiElement();
        parent.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        parent.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(50));
        parent.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        var viewport = new UiElement();
        viewport.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        viewport.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        viewport.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(30));
        viewport.LocalStyle.Set(LayoutProperties.OverflowX, OverflowMode.Auto);
        viewport.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        var content = new UiElement();
        content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        content.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        var button = new Button("scaled") { IsTabStop = true };
        button.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(60));
        button.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        button.LocalStyle.Set(StyleProperties.Transform,
            new TransformList(TransformOperation.Scale(2, 1)));
        content.AddChild(button);
        viewport.AddChild(content);
        parent.AddChild(viewport);
        root.AddChild(parent);
        using var coordinator = CreateCoordinator(root, 100, 40);
        int clicks = 0;
        button.Click += (_, _) => clicks++;
        Assert.That(coordinator.TryGetDisplayPlacement(viewport, out LogicalBounds viewportBounds, out _), Is.True);
        Assert.That(viewportBounds.Width, Is.EqualTo(50));
        Assert.That(coordinator.TryGetDisplayPlacement(button, out LogicalBounds displayedBounds,
            out LogicalBounds displayedClip), Is.True);
        Assert.That(displayedBounds.Contains(60, 12), Is.True);
        Assert.That(displayedClip.Contains(60, 12), Is.False);
        Assert.That(displayedClip.Contains(25, 12), Is.True);

        Assert.That(coordinator.PointerPressed(60, 12), Is.False,
            "The scaled button extends beyond the viewport's projected clip.");
        Assert.That(coordinator.PointerPressed(25, 12), Is.True);
        coordinator.PointerReleased(25, 12);

        Assert.That(clicks, Is.EqualTo(1));
    }

    [Test]
    public void MirroredSliderMapsPointerToSourceTrackAndZeroScaleRejectsPress()
    {
        var root = new UiRoot();
        var slider = FocusSlider();
        slider.SetRange(0, 100);
        slider.Value = 0;
        slider.LocalStyle.Set(StyleProperties.Transform,
            new TransformList(TransformOperation.Scale(-1, 1)));
        root.AddChild(slider);
        using var coordinator = CreateCoordinator(root, 100, 40);

        Assert.That(coordinator.PointerPressed(10, 12), Is.True);
        Assert.That(slider.Value, Is.GreaterThan(80), "Mirrored host coordinates map to the right side of the source track.");
        coordinator.PointerReleased(10, 12);

        slider.LocalStyle.Set(StyleProperties.Transform,
            new TransformList(TransformOperation.Scale(0, 1)));
        Assert.That(coordinator.PointerPressed(10, 12), Is.False);
        Assert.That(coordinator.HasSliderMouseInteraction, Is.False);
    }

    [Test]
    public void RemovingCapturedTransformedSliderCancelsInteraction()
    {
        var root = new UiRoot();
        var slider = FocusSlider();
        slider.LocalStyle.Set(StyleProperties.Transform, new TransformList(
            TransformOperation.Translate(TransformLength.Pixels(40), TransformLength.Pixels(0))));
        root.AddChild(slider);
        using var coordinator = CreateCoordinator(root, 160, 40);

        Assert.That(coordinator.PointerPressed(50, 12), Is.True);
        Assert.That(coordinator.HasSliderMouseInteraction, Is.True);
        Assert.That(root.RemoveChild(slider), Is.True);

        Assert.That(coordinator.HasSliderMouseInteraction, Is.False);
        coordinator.PointerMoved(55, 12);
        Assert.That(coordinator.HasSliderMouseInteraction, Is.False);
    }

    [Test]
    public void SliderThumbBoundsUseTheEffectiveWidthAndInclusiveEdges()
    {
        var root = new UiRoot();
        var slider = new Slider();
        slider.LocalStyle.Set(StyleProperties.SliderThumbSize, 40d);
        root.AddChild(slider);
        using var coordinator = CreateCoordinator(root, 140, 60);
        LogicalBounds sliderThumb = slider.GetPointerThumbBounds(new LogicalBounds(10, 20, 100, 30), slider.EffectiveThumbSize);
        Assert.That(sliderThumb.Width, Is.EqualTo(40));
        Assert.That(SliderTrackGeometry.ContainsPoint(sliderThumb, sliderThumb.X + 20, sliderThumb.Y + 15), Is.True);
        Assert.That(SliderTrackGeometry.ContainsPoint(sliderThumb, sliderThumb.Right, sliderThumb.Bottom), Is.True);
        Assert.That(SliderTrackGeometry.ContainsPoint(sliderThumb, sliderThumb.Right + 0.01, sliderThumb.Bottom), Is.False);

        var range = new RangeSlider();
        range.LocalStyle.Set(StyleProperties.SliderThumbSize, 12d);
        var rangeRoot = new UiRoot();
        rangeRoot.AddChild(range);
        using var rangeCoordinator = CreateCoordinator(rangeRoot, 140, 60);
        LogicalBounds rangeThumb = range.GetPointerThumbBounds(new LogicalBounds(10, 20, 100, 30), lower: true,
            range.EffectiveThumbSize);
        Assert.That(rangeThumb.Width, Is.EqualTo(12));
        Assert.That(SliderTrackGeometry.ContainsPoint(rangeThumb, rangeThumb.X + 13, rangeThumb.Y + 6), Is.False);
    }

    [Test]
    public void SliderCaptureObservationRequiresTheCurrentExactOwnerAndAttachment()
    {
        var root = new UiRoot();
        var slider = FocusSlider();
        using var otherSlider = FocusSlider();
        root.AddChild(slider);
        using var coordinator = CreateCoordinator(root, 200, 40);
        long attachment = slider.AttachmentVersion;

        Assert.That(coordinator.PointerPressed(75, 15), Is.True);
        Assert.That(coordinator.TryGetCurrentSliderCapture(slider, attachment, out double x, out double y,
            out long interaction), Is.True);
        Assert.That(x, Is.EqualTo(75));
        Assert.That(y, Is.EqualTo(15));
        Assert.That(interaction, Is.GreaterThan(0));
        Assert.That(coordinator.TryGetCurrentSliderCapture(otherSlider, attachment, out _, out _, out _), Is.False);
        Assert.That(coordinator.TryGetCurrentSliderCapture(slider, attachment + 1, out _, out _, out _), Is.False);

        slider.Value = 60;
        Assert.That(coordinator.TryGetCurrentSliderCapture(slider, attachment, out _, out _, out _), Is.False);
        coordinator.PointerReleased(75, 15);
    }

    [Test]
    public void SliderDragStopsWhenAProgrammaticValueChangeInvalidatesItsCapture()
    {
        var root = new UiRoot();
        var slider = FocusSlider(); slider.SetRange(0, 100); slider.Value = 20;
        root.AddChild(slider);
        using var coordinator = CreateCoordinator(root, 200, 40);
        coordinator.PointerPressed(40, 15);
        slider.Value = 60;
        coordinator.PointerMoved(170, 15);
        Assert.That(slider.Value, Is.EqualTo(60));
        Assert.That(coordinator.HasSliderMouseInteraction, Is.False);
    }

    private static Slider FocusSlider()
    {
        var slider = new Slider { IsTabStop = true };
        slider.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        slider.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(80));
        slider.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        return slider;
    }

    private sealed class RightStepSlider : Slider
    {
        internal List<bool> NavigationRepeats { get; } = [];

        protected override bool OnNavigationKey(ControlNavigationKeyInput input)
        {
            if (input.Key != ControlNavigationKey.Right) return false;

            NavigationRepeats.Add(input.IsRepeat);
            Value += input.IsRepeat ? 4 : 2;
            return true;
        }
    }

    private sealed class ExternalNavigationSlider : Slider
    {
        internal List<ControlNavigationKeyInput> Offers { get; } = [];
        internal Func<ControlNavigationKeyInput, bool>? NavigationHandler { get; set; }

        protected override bool OnNavigationKey(ControlNavigationKeyInput input)
        {
            Offers.Add(input);
            return NavigationHandler?.Invoke(input) ?? false;
        }
    }

    private static ExternalNavigationSlider FocusNavigationSlider()
    {
        var slider = new ExternalNavigationSlider { IsTabStop = true };
        slider.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        slider.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(80));
        slider.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        return slider;
    }

    private static Button FocusButton()
    {
        var button = new Button { IsTabStop = true };
        button.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        button.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(80));
        button.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        return button;
    }

    private static ControlCoordinator CreateCoordinator(UiRoot root, double width, double height)
    {
        var coordinator = new ControlCoordinator(root, () => { });
        coordinator.Update(new LogicalBounds(0, 0, width, height));
        return coordinator;
    }

    private static UiElement? Focused(ControlCoordinator coordinator) => coordinator.CaptureKeyboardFocus().Control;
}

[TestFixture]
public sealed class SplitContainerInputCoverageTests
{
    [Test]
    public void SplitterCollapseKeepsPanesAndPreferenceAndRetiresDividerCapture()
    {
        var root = new UiRoot();
        var split = Split();
        UiElement firstPane = split.FirstPane;
        UiElement secondPane = split.SecondPane;
        firstPane.LocalStyle.Clear(LayoutProperties.Width);
        firstPane.LocalStyle.Clear(LayoutProperties.Height);
        secondPane.LocalStyle.Clear(LayoutProperties.Width);
        secondPane.LocalStyle.Clear(LayoutProperties.Height);
        foreach (UiElement part in split.Children)
        {
            part.LocalStyle.Clear(LayoutProperties.Width);
            part.LocalStyle.Clear(LayoutProperties.Height);
        }
        root.AddChild(split);
        using var coordinator = CreateCoordinator(root, 300, 100);
        SplitterControl divider = Divider(split);
        Assert.That(coordinator.TryGetDisplayPlacement(divider, out LogicalBounds initial, out _), Is.True);
        Assert.That(coordinator.PointerPressed(initial.X + 4, 50), Is.True);
        coordinator.PointerMoved(140, 50);
        double preferred = split.PreferredFirstSize;

        split.CollapsedPane = SplitPaneCollapse.First;
        coordinator.Update(new LogicalBounds(0, 0, 300, 100));
        Assert.That(coordinator.HasInputOwner, Is.False);
        Assert.That(split.IsTabStopForDivider, Is.False);
        Assert.That(coordinator.TryGetDisplayPlacement(divider, out _, out _), Is.False);
        coordinator.PointerReleased(260, 50);
        Assert.That(split.PreferredFirstSize, Is.EqualTo(preferred));
        Assert.That(split.FirstPane, Is.SameAs(firstPane));
        Assert.That(split.SecondPane, Is.SameAs(secondPane));
        Assert.That(root.TryGetLayoutBounds(firstPane, out _), Is.False);
        Assert.That(root.TryGetLayoutBounds(secondPane, out LayoutBox expandedPane), Is.True);
        Assert.That(expandedPane.BorderBox, Is.EqualTo(new LogicalBounds(0, 0, 300, 100)));

        int preferenceChanges = 0;
        split.PreferredFirstSizeChanged += (_, _) => preferenceChanges++;
        split.PreferredFirstSize = 150;
        Assert.That(preferenceChanges, Is.EqualTo(1));
        split.Orientation = SplitOrientation.TopBottom;
        split.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(260));
        coordinator.Update(new LogicalBounds(0, 0, 300, 260));
        Assert.That(root.TryGetLayoutBounds(secondPane, out expandedPane), Is.True);
        Assert.That(expandedPane.BorderBox, Is.EqualTo(new LogicalBounds(0, 0, 300, 260)));

        split.CollapsedPane = SplitPaneCollapse.Second;
        coordinator.Update(new LogicalBounds(0, 0, 300, 260));
        Assert.That(root.TryGetLayoutBounds(firstPane, out LayoutBox collapsedFirst), Is.True);
        Assert.That(collapsedFirst.BorderBox, Is.EqualTo(new LogicalBounds(0, 0, 300, 260)));
        Assert.That(root.TryGetLayoutBounds(secondPane, out _), Is.False);
        split.FirstPaneMinimum = 120;
        split.SecondPaneMinimum = 120;
        split.DividerThickness = 12;
        Assert.That(split.PreferredFirstSize, Is.EqualTo(150));

        split.CollapsedPane = SplitPaneCollapse.None;
        Assert.That(split.IsTabStopForDivider, Is.True);
        coordinator.Update(new LogicalBounds(0, 0, 300, 260));
        Assert.That(coordinator.TryGetDisplayPlacement(divider, out LogicalBounds restoredDivider, out _), Is.True);
        Assert.That(restoredDivider.Y, Is.EqualTo(128));
        Assert.That(restoredDivider.Height, Is.EqualTo(12));
        Assert.That(root.TryGetLayoutBounds(firstPane, out LayoutBox restoredFirst), Is.True);
        Assert.That(restoredFirst.BorderBox.Height, Is.EqualTo(128));
        Assert.That(root.TryGetLayoutBounds(secondPane, out LayoutBox restoredSecond), Is.True);
        Assert.That(restoredSecond.BorderBox.Height, Is.EqualTo(120));
        split.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(300));
        coordinator.Update(new LogicalBounds(0, 0, 300, 300));
        Assert.That(root.TryGetLayoutBounds(firstPane, out restoredFirst), Is.True);
        Assert.That(restoredFirst.BorderBox.Height, Is.EqualTo(150));
        Assert.That(root.TryGetLayoutBounds(secondPane, out restoredSecond), Is.True);
        Assert.That(restoredSecond.BorderBox.Height, Is.EqualTo(138));

        var editor = new TextBox { IsTabStop = true };
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(160));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(28));
        editor.Text = "unfinished draft";
        split.FirstPane.AddChild(editor);
        coordinator.Update(new LogicalBounds(0, 0, 300, 300));
        coordinator.SetKeyboardFocus(true);
        coordinator.SetKeyboardTarget(editor);
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(editor));
        split.CollapsedPane = SplitPaneCollapse.First;
        coordinator.Update(new LogicalBounds(0, 0, 300, 300));
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.Not.SameAs(editor));
        split.CollapsedPane = SplitPaneCollapse.None;
        coordinator.Update(new LogicalBounds(0, 0, 300, 300));
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.Not.SameAs(editor));
        Assert.That(editor.Parent, Is.SameAs(split.FirstPane));
        Assert.That(editor.Text, Is.EqualTo("unfinished draft"));

        Assert.That(coordinator.TryGetDisplayPlacement(divider, out LogicalBounds restoredForDrag, out _), Is.True);
        double restoredPreference = split.PreferredFirstSize;
        double pressY = restoredForDrag.Y + restoredForDrag.Height / 2;
        Assert.That(coordinator.PointerPressed(restoredForDrag.X + restoredForDrag.Width / 2, pressY), Is.True);
        coordinator.PointerMoved(restoredForDrag.X + restoredForDrag.Width / 2, pressY + 10);
        coordinator.PointerReleased(restoredForDrag.X + restoredForDrag.Width / 2, pressY + 10);

        Assert.That(split.PreferredFirstSize, Is.EqualTo(restoredPreference + 10));
        Assert.That(coordinator.HasInputOwner, Is.False);
        coordinator.PointerMoved(restoredForDrag.X + restoredForDrag.Width / 2, pressY + 30);
        Assert.That(split.PreferredFirstSize, Is.EqualTo(restoredPreference + 10),
            "A later pointer move must not keep resizing after the restored divider released capture.");
    }

    [Test]
    public void SplitterPointerDragUpdatesPreferenceWithinPaneMinimums()
    {
        var root = new UiRoot();
        var split = Split(); root.AddChild(split);
        using var coordinator = CreateCoordinator(root, 300, 100);
        SplitterControl divider = Divider(split);
        Assert.That(coordinator.TryGetDisplayPlacement(divider, out var initial, out _), Is.True);
        Assert.That(initial.X, Is.EqualTo(100));
        coordinator.PointerPressed(initial.X + 4, 50);
        coordinator.PointerMoved(260, 50);
        coordinator.PointerReleased(260, 50);

        Assert.That(split.PreferredFirstSize, Is.EqualTo(212));
        Assert.That(coordinator.TryGetDisplayPlacement(divider, out var final, out _), Is.True);
        Assert.That(final.X, Is.EqualTo(212));
    }

    [Test]
    public void ScaledSplitterDragUsesDisplayedPointerDistance()
    {
        var root = new UiRoot();
        var split = Split();
        split.LocalStyle.Set(StyleProperties.Transform, new TransformList(TransformOperation.Scale(2)));
        root.AddChild(split);
        using var coordinator = CreateCoordinator(root, 600, 200);
        SplitterControl divider = Divider(split);
        Assert.That(coordinator.TryGetDisplayPlacement(divider, out LogicalBounds initial, out _), Is.True);

        double pressX = initial.X + initial.Width / 2;
        double pressY = initial.Y + initial.Height / 2;
        Assert.That(coordinator.PointerPressed(pressX, pressY), Is.True);
        coordinator.PointerMoved(pressX + 20, pressY);
        coordinator.PointerReleased(pressX + 20, pressY);

        Assert.That(split.PreferredFirstSize, Is.EqualTo(110).Within(0.001),
            "A 20 host-pixel drag through scale(2) must move the first pane by 10 logical pixels.");
    }

    [Test]
    public void TranslatedSplitterUsesProjectedClipForHitAndKeepsResizeInSourceUnits()
    {
        var root = new UiRoot();
        var split = Split();
        root.AddChild(split);
        using var coordinator = CreateCoordinator(root, 55, 100);
        SplitterControl divider = Divider(split);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.PointerPressed(104, 50), Is.False,
            "The hidden source divider cannot take input before it is translated into view.");

        split.LocalStyle.Set(StyleProperties.Transform,
            new TransformList(TransformOperation.TranslateX(TransformLength.Pixels(-50))));
        coordinator.Update(new LogicalBounds(0, 0, 55, 100));
        Assert.That(coordinator.TryGetDisplayPlacement(divider, out LogicalBounds visible, out LogicalBounds clip), Is.True);
        Assert.That(visible.X, Is.EqualTo(50));
        Assert.That(visible.Intersect(clip).Width, Is.EqualTo(5));
        Assert.That(coordinator.PointerPressed(visible.X + 6, 50), Is.False,
            "The unprojected part of the divider cannot receive input beyond its visible clip.");
        double pressX = visible.X + 2;
        double pressY = visible.Y + visible.Height / 2;
        Assert.That(coordinator.PointerPressed(pressX, pressY), Is.True,
            "The displayed clipped divider can be grabbed at its reported point.");
        coordinator.PointerMoved(pressX + 20, pressY);
        coordinator.PointerReleased(pressX + 20, pressY);

        Assert.That(split.PreferredFirstSize, Is.EqualTo(120),
            "The displayed 20px drag is mapped once to the 20 logical source units under translation.");
        Assert.That(coordinator.HasMouseInteraction, Is.False);
    }

    [Test]
    public void SplitterFocusCallbackMovingDividerRejectsTheOldPressPoint()
    {
        var root = new UiRoot();
        var split = Split();
        split.LocalStyle.Set(StyleProperties.Transform,
            new TransformList(TransformOperation.TranslateX(TransformLength.Pixels(-50))));
        var other = new Button("Other") { IsTabStop = true };
        other.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(60));
        other.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        split.FirstPane.AddChild(other);
        root.AddChild(split);
        SplitterControl divider = Divider(split);
        bool movedAfterFocus = false;
        ControlCoordinator? activeCoordinator = null;
        using var coordinator = new ControlCoordinator(root, () => { }, classifiedChanged: (node, kind) =>
        {
            if (movedAfterFocus || !ReferenceEquals(node, divider) || kind != UiChangeKind.State ||
                !ReferenceEquals(activeCoordinator?.CaptureKeyboardFocus().Control, divider)) return;
            movedAfterFocus = true;
            split.LocalStyle.Set(StyleProperties.Transform,
                new TransformList(TransformOperation.TranslateX(TransformLength.Pixels(100))));
        });
        activeCoordinator = coordinator;
        coordinator.Update(new LogicalBounds(0, 0, 300, 100));
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(other), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(divider, out LogicalBounds beforeFocus, out LogicalBounds beforeClip), Is.True);
        Assert.That(beforeFocus.Intersect(beforeClip).Width, Is.EqualTo(8));

        Assert.That(coordinator.PointerPressed(beforeFocus.X + 4, beforeFocus.Y + 50), Is.True);

        Assert.That(movedAfterFocus, Is.True);
        Assert.That(coordinator.HasInputOwner, Is.False,
            "A focus callback that moves the divider cannot admit a press against its old projected placement.");
        Assert.That(divider.IsActive, Is.False);
        Assert.That(split.PreferredFirstSize, Is.EqualTo(100));
    }

    [Test]
    public void SplitterKeyboardHomeEndAndArrowsRespectOrientationAndConstraints()
    {
        var root = new UiRoot();
        var split = Split(); root.AddChild(split);
        using var coordinator = CreateCoordinator(root, 300, 100);
        SplitterControl divider = Divider(split);
        coordinator.SetKeyboardFocus(true); coordinator.SetKeyboardTarget(divider);

        Assert.That(coordinator.HandleFocusedKey(EditorKey.Right, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);
        Assert.That(split.PreferredFirstSize, Is.EqualTo(101));
        coordinator.HandleFocusedKey(EditorKey.Home, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false);
        Assert.That(split.PreferredFirstSize, Is.EqualTo(split.FirstPaneMinimum));
        coordinator.HandleFocusedKey(EditorKey.End, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false);
        Assert.That(split.PreferredFirstSize, Is.EqualTo(212));
        Assert.That(coordinator.HandleFocusedKey(EditorKey.Up, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.False);
    }

    [TestCase("disable")]
    [TestCase("detach")]
    public void Splitter_active_publication_retires_initial_press_when_disabled_or_detached(string mutation)
    {
        var root = new UiRoot();
        var split = Split();
        root.AddChild(split);
        bool mutated = false;
        var sizes = new List<double>();
        split.PreferredFirstSizeChanged += (_, args) => sizes.Add(args.NewValue);
        SplitterControl divider = Divider(split);
        using var coordinator = CreateCoordinator(root, 300, 100, (node, kind) =>
        {
            if (mutated || !ReferenceEquals(node, divider) || kind != UiChangeKind.State || !divider.IsActive)
                return;

            mutated = true;
            if (mutation == "disable")
            {
                split.IsResizingEnabled = false;
            }
            else
            {
                Assert.That(root.RemoveChild(split), Is.True);
            }
        });
        Assert.That(coordinator.TryGetDisplayPlacement(divider, out LogicalBounds initial, out _), Is.True);
        Assert.That(initial, Is.EqualTo(new LogicalBounds(100, 0, 8, 100)));
        double y = initial.Y + initial.Height / 2;

        Assert.That(coordinator.PointerPressed(initial.X + initial.Width / 2, y), Is.True);
        Assert.That(mutated, Is.True);
        if (mutation == "detach") Assert.That(split.Parent, Is.Null);
        else Assert.That(split.IsResizingEnabled, Is.False);
        Assert.That(coordinator.HasInputOwner, Is.False);
        Assert.That(coordinator.HasMouseInteraction, Is.False);
        Assert.That(divider.IsActive, Is.False);
        Assert.That(split.PreferredFirstSize, Is.EqualTo(100));
        Assert.That(sizes, Is.Empty);

        coordinator.PointerReleased(initial.X + 140, y);

        Assert.That(coordinator.HasInputOwner, Is.False);
        Assert.That(coordinator.HasMouseInteraction, Is.False);
        Assert.That(split.PreferredFirstSize, Is.EqualTo(100),
            "The retired press must not publish a later value from its release position.");
        Assert.That(sizes, Is.Empty);

        if (split.Parent is null) root.AddChild(split);
        split.IsResizingEnabled = true;
        coordinator.Update(new LogicalBounds(0, 0, 300, 100));
        Assert.That(coordinator.TryGetDisplayPlacement(divider, out LogicalBounds current, out _), Is.True);
        double currentY = current.Y + current.Height / 2;
        Assert.That(coordinator.PointerPressed(current.X + current.Width / 2, currentY), Is.True);
        coordinator.PointerMoved(current.X + 30, currentY);
        coordinator.PointerReleased(current.X + 30, currentY);

        Assert.That(split.PreferredFirstSize, Is.Not.EqualTo(100));
        Assert.That(sizes, Has.Count.EqualTo(1));
        Assert.That(split.Orientation, Is.EqualTo(SplitOrientation.LeftRight));
        Assert.That(split.FirstPaneMinimum, Is.EqualTo(40));
        Assert.That(split.SecondPaneMinimum, Is.EqualTo(80));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Splitter_callback_can_start_a_new_capture_without_retiring_it(bool duringInitialPress)
    {
        var root = new UiRoot();
        var first = Split();
        var second = Split();
        root.AddChild(first);
        root.AddChild(second);
        SplitterControl firstDivider = Divider(first);
        SplitterControl secondDivider = Divider(second);
        ControlCoordinator? coordinator = null;
        bool startSecondCapture = false;
        bool startedSecondCapture = false;
        coordinator = new ControlCoordinator(root, () => { }, classifiedChanged: (node, kind) =>
        {
            if (!startSecondCapture || startedSecondCapture || !ReferenceEquals(node, firstDivider) ||
                kind != UiChangeKind.State || firstDivider.IsActive != duringInitialPress) return;

            startedSecondCapture = true;
            if (duringInitialPress) coordinator!.CancelInput();
            Assert.That(coordinator!.PointerPressed(104, 150), Is.True);
        });
        coordinator.Update(new LogicalBounds(0, 0, 300, 200));
        Assert.That(coordinator.TryGetDisplayPlacement(firstDivider, out LogicalBounds firstBounds, out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(secondDivider, out LogicalBounds secondBounds, out _), Is.True);
        Assert.That(secondBounds.Y, Is.EqualTo(100));

        if (duringInitialPress) startSecondCapture = true;
        Assert.That(coordinator.PointerPressed(firstBounds.X + firstBounds.Width / 2, firstBounds.Y + 50), Is.True);
        if (!duringInitialPress)
        {
            startSecondCapture = true;
            coordinator.PointerReleased(firstBounds.X + firstBounds.Width / 2, firstBounds.Y + 50);
        }

        Assert.That(startedSecondCapture, Is.True);
        Assert.That(coordinator.HasInputOwner, Is.True,
            "The original release must not clear a capture installed re-entrantly by the retirement callback.");
        Assert.That(coordinator.HasMouseInteraction, Is.True);
        Assert.That(first.PreferredFirstSize, Is.EqualTo(100));
        Assert.That(second.PreferredFirstSize, Is.EqualTo(100));

        coordinator.PointerMoved(secondBounds.X + 34, secondBounds.Y + 50);
        Assert.That(second.PreferredFirstSize, Is.EqualTo(130));
        Assert.That(first.PreferredFirstSize, Is.EqualTo(100));
        coordinator.PointerReleased(secondBounds.X + 34, secondBounds.Y + 50);
        Assert.That(coordinator.HasInputOwner, Is.False);
        coordinator.Dispose();
    }

    [Test]
    public void SplitterEscapeCancelsPointerCaptureAndFurtherMovesDoNotResize()
    {
        var root = new UiRoot();
        var split = Split(); root.AddChild(split);
        using var coordinator = CreateCoordinator(root, 300, 100);
        SplitterControl divider = Divider(split);
        Assert.That(coordinator.TryGetDisplayPlacement(divider, out var bounds, out _), Is.True);
        coordinator.PointerPressed(bounds.X + 4, 50);
        coordinator.PointerMoved(150, 50);
        double captured = split.PreferredFirstSize;
        Assert.That(coordinator.OwnedPointerOperationEscapePressed(), Is.True);
        coordinator.PointerMoved(180, 50);
        coordinator.PointerReleased(180, 50);
        Assert.That(split.PreferredFirstSize, Is.EqualTo(captured));
    }

    [Test]
    public void SplitterIgnoresPointerInputWhenResizingIsDisabled()
    {
        var root = new UiRoot();
        var split = Split(); root.AddChild(split);
        using var coordinator = CreateCoordinator(root, 300, 100);
        SplitterControl divider = Divider(split);
        Assert.That(coordinator.TryGetDisplayPlacement(divider, out var bounds, out _), Is.True);
        Assert.That(bounds, Is.EqualTo(new LogicalBounds(100, 0, 8, 100)));
        split.IsResizingEnabled = false;
        coordinator.Update(new LogicalBounds(0, 0, 300, 100));
        double before = split.PreferredFirstSize;
        Assert.That(coordinator.PointerPressed(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2), Is.True);
        Assert.That(coordinator.HasInputOwner, Is.False);
        Assert.That(coordinator.HasMouseInteraction, Is.False);
        coordinator.PointerMoved(180, bounds.Y + bounds.Height / 2);
        coordinator.PointerReleased(180, 50);
        Assert.That(split.PreferredFirstSize, Is.EqualTo(before));
    }

    [Test]
    public void SplitterDragPublishesHoverAgainstResultingGeometryAndMatchesFullResolve()
    {
        var root = new UiRoot();
        var split = Split();
        root.AddChild(split);
        SplitterControl divider = Divider(split);
        using var coordinator = CreateCoordinator(root, 300, 100);
        Assert.That(coordinator.TryGetDisplayPlacement(divider, out LogicalBounds initial, out _), Is.True);
        double y = initial.Y + initial.Height / 2;
        Assert.That(coordinator.PointerPressed(initial.X + 4, y), Is.True);
        coordinator.PointerMoved(170, y);

        Assert.That(coordinator.TryGetDisplayPlacement(divider, out LogicalBounds afterMove, out _), Is.True);
        Assert.That(afterMove.X, Is.EqualTo(split.PreferredFirstSize));
        Assert.That(afterMove.X, Is.LessThanOrEqualTo(170));
        Assert.That(170, Is.LessThanOrEqualTo(afterMove.Right));
        Assert.That(divider.IsHovered, Is.True);

        var referenceRoot = new UiRoot();
        var referenceSplit = Split();
        referenceSplit.PreferredFirstSize = split.PreferredFirstSize;
        referenceRoot.AddChild(referenceSplit);
        using var reference = CreateCoordinator(referenceRoot, 300, 100);
        Assert.That(reference.TryGetDisplayPlacement(Divider(referenceSplit), out LogicalBounds fullResolved, out _), Is.True);
        Assert.That(afterMove, Is.EqualTo(fullResolved));
        Assert.That(root.TryGetLayoutBounds(split.FirstPane, out LayoutBox draggedPane), Is.True);
        Assert.That(referenceRoot.TryGetLayoutBounds(referenceSplit.FirstPane, out LayoutBox fullPane), Is.True);
        Assert.That(draggedPane.BorderBox, Is.EqualTo(fullPane.BorderBox));
        Assert.That(split.FirstHostForCoordinator.TryGetEffectiveStyle(LayoutProperties.FlexBasis,
            out EffectiveStyle<LayoutLength> draggedBasis), Is.True);
        Assert.That(referenceSplit.FirstHostForCoordinator.TryGetEffectiveStyle(LayoutProperties.FlexBasis,
            out EffectiveStyle<LayoutLength> fullBasis), Is.True);
        Assert.That(draggedBasis, Is.EqualTo(fullBasis));

        coordinator.PointerReleased(170, y);
        Assert.That(coordinator.HasInputOwner, Is.False);
        Assert.That(coordinator.HasMouseInteraction, Is.False);
        Assert.That(divider.IsActive, Is.False);
        Assert.That(split.PreferredFirstSize, Is.EqualTo(referenceSplit.PreferredFirstSize));
    }

    [Test]
    public void SplitterPreferenceCallbackCanLayOutBothPanesAndTheNextDragStillWorks()
    {
        var root = new UiRoot();
        var split = Split();
        root.AddChild(split);
        using var coordinator = CreateCoordinator(root, 300, 100);
        SplitterControl divider = Divider(split);
        var changes = new List<(double Previous, double Current)>();
        var callbackLayouts = new List<(LogicalBounds First, LogicalBounds Divider, LogicalBounds Second)>();

        split.PreferredFirstSizeChanged += (_, args) =>
        {
            changes.Add((args.OldValue, args.NewValue));
            root.UpdateLayout();

            Assert.That(root.TryGetLayoutBounds(split.FirstPane, out LayoutBox first), Is.True);
            Assert.That(root.TryGetLayoutBounds(divider, out LayoutBox dividerBox), Is.True);
            Assert.That(root.TryGetLayoutBounds(split.SecondPane, out LayoutBox second), Is.True);
            callbackLayouts.Add((first.BorderBox, dividerBox.BorderBox, second.BorderBox));
        };

        Assert.That(coordinator.PointerPressed(104, 50), Is.True);
        coordinator.PointerMoved(170, 50);

        Assert.That(split.PreferredFirstSize, Is.EqualTo(166));
        Assert.That(changes, Is.EqualTo(new[] { (100d, 166d) }));
        Assert.That(callbackLayouts, Is.EqualTo(new[]
        {
            (new LogicalBounds(0, 0, 166, 100), new LogicalBounds(166, 0, 8, 100),
                new LogicalBounds(174, 0, 126, 100))
        }));

        coordinator.PointerMoved(170, 50);
        Assert.That(changes, Has.Count.EqualTo(1), "An unchanged pointer position does not publish another preference.");
        coordinator.PointerReleased(170, 50);

        Assert.That(coordinator.PointerPressed(170, 50), Is.True);
        coordinator.PointerMoved(160, 50);

        Assert.That(split.PreferredFirstSize, Is.EqualTo(156));
        Assert.That(changes, Is.EqualTo(new[] { (100d, 166d), (166d, 156d) }));
        Assert.That(callbackLayouts[1], Is.EqualTo((
            new LogicalBounds(0, 0, 156, 100), new LogicalBounds(156, 0, 8, 100),
            new LogicalBounds(164, 0, 136, 100))));
        coordinator.PointerReleased(160, 50);
    }

    [Test]
    public void SplitterResizeUpdatesFindBarContainerAndPreservesTextSelection()
    {
        var root = new UiRoot();
        var split = Split();
        split.FirstPane.LocalStyle.Set(LayoutProperties.ContainerType, LayoutContainerType.InlineSize);
        var findBar = new UiElement();
        findBar.AddClass("find-bar");
        var textBox = new TextBox { Text = "Find results", IsTabStop = true };
        textBox.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        textBox.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
        findBar.AddChild(textBox);
        split.FirstPane.AddChild(findBar);
        root.AddChild(split);
        root.SetStyleSheets([new StyleSheet([
            new StyleRule(".find-bar",
                new StyleDeclaration<LayoutDisplay>(LayoutProperties.Display,
                    StyleValue<LayoutDisplay>.From(LayoutDisplay.None))),
            StyleRule.ForViewport(".find-bar", [new ViewportRange(minWidth: 400)],
                new StyleDeclaration<LayoutLength>(LayoutProperties.Height,
                    StyleValue<LayoutLength>.From(LayoutLength.Pixels(24)))),
            StyleRule.ForContainerWidth(".find-bar", Selector.Parse(".find-bar"), [
                new StyleDeclaration<LayoutDisplay>(LayoutProperties.Display,
                    StyleValue<LayoutDisplay>.From(LayoutDisplay.Block))
            ], new ContainerWidthCondition(minWidth: 150))
        ])]);

        using var coordinator = new ControlCoordinator(root, static () => { },
            measureText: static (_, _, size, _, _, _, _, _) => new(120, 120, size * 1.2),
            styleViewport: new LogicalBounds(0, 0, 500, 100));
        var viewport = new LogicalBounds(0, 0, 300, 100);
        SplitterControl divider = Divider(split);
        coordinator.Update(viewport);
        Assert.That(findBar.TryGetEffectiveStyle(LayoutProperties.Display,
            out EffectiveStyle<LayoutDisplay> initiallyHidden), Is.True);
        Assert.That(initiallyHidden.Value, Is.EqualTo(LayoutDisplay.None));

        Assert.That(coordinator.PointerPressed(104, 50), Is.True);
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(divider));
        coordinator.PointerMoved(170, 50);
        Assert.That(split.PreferredFirstSize, Is.EqualTo(166));
        Assert.That(findBar.TryGetEffectiveStyle(LayoutProperties.Display,
            out EffectiveStyle<LayoutDisplay> visibleDisplay), Is.True);
        Assert.That(visibleDisplay.Value, Is.EqualTo(LayoutDisplay.Block));
        Assert.That(findBar.TryGetEffectiveStyle(LayoutProperties.Height,
            out EffectiveStyle<LayoutLength> viewportHeight), Is.True);
        Assert.That(viewportHeight.Value, Is.EqualTo(LayoutLength.Pixels(24)));
        Assert.That(coordinator.TryGetDisplayPlacement(textBox, out LogicalBounds textBounds,
            out LogicalBounds textClip), Is.True);
        Assert.That(textBounds.Intersect(textClip), Is.EqualTo(textBounds));
        Assert.That(coordinator.TryGetActualElementHitPlacement(textBounds.X + 30, textBounds.Y + 10,
            out UiElement? hit, out _, out _, out _, completedLayoutOnly: true), Is.True);
        Assert.That(hit, Is.SameAs(textBox));
        Assert.That(root.TryGetLayoutBounds(split.SecondPane, out LayoutBox secondPane), Is.True);
        Assert.That(secondPane.BorderBox.X, Is.EqualTo(174));

        coordinator.PointerMoved(104, 50);
        Assert.That(split.PreferredFirstSize, Is.EqualTo(100));
        Assert.That(findBar.TryGetEffectiveStyle(LayoutProperties.Display,
            out EffectiveStyle<LayoutDisplay> hiddenAgain), Is.True);
        Assert.That(hiddenAgain.Value, Is.EqualTo(LayoutDisplay.None));
        coordinator.PointerReleased(104, 50);
        Assert.That(coordinator.HasInputOwner, Is.False);
        Assert.That(coordinator.HasMouseInteraction, Is.False);
        Assert.That(textBox.Text, Is.EqualTo("Find results"));

        split.PreferredFirstSize = 166;
        coordinator.Update(viewport);
        findBar.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
        coordinator.Update(viewport);
        Assert.That(findBar.TryGetEffectiveStyle(LayoutProperties.Display,
            out EffectiveStyle<LayoutDisplay> locallyHidden), Is.True);
        Assert.That(locallyHidden.Value, Is.EqualTo(LayoutDisplay.None));
        split.PreferredFirstSize = 100;
        coordinator.Update(viewport);
        Assert.That(coordinator.TryGetDisplayPlacement(textBox, out _, out _), Is.False);
        split.PreferredFirstSize = 166;
        coordinator.Update(viewport);
        Assert.That(coordinator.TryGetDisplayPlacement(textBox, out _, out _), Is.False);
        Assert.That(findBar.TryGetEffectiveStyle(LayoutProperties.Display,
            out EffectiveStyle<LayoutDisplay> stillHidden), Is.True);
        Assert.That(stillHidden.Value, Is.EqualTo(LayoutDisplay.None));
        Assert.That(findBar.LocalStyle.Clear(LayoutProperties.Display), Is.True);
        coordinator.Update(viewport);
        Assert.That(findBar.TryGetEffectiveStyle(LayoutProperties.Display,
            out EffectiveStyle<LayoutDisplay> restored), Is.True);
        Assert.That(restored.Value, Is.EqualTo(LayoutDisplay.Block));

        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(textBox), Is.True);
        textBox.Select(1, 4);
        split.PreferredFirstSize = 180;
        coordinator.Update(viewport);
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(textBox));
        Assert.That((textBox.SelectionStart, textBox.SelectionLength), Is.EqualTo((1, 4)));
        Assert.That(textBox.Text, Is.EqualTo("Find results"));
    }

    [Test]
    public void SplitterDragFromAuthoredBasisPublishesLocalPreferenceWithCorrectProvenance()
    {
        var root = new UiRoot();
        var split = Split();
        Assert.That(split.FirstHostForCoordinator.LocalStyle.Clear(LayoutProperties.FlexBasis), Is.True,
            "Clear the constructor-owned local basis so the author declaration is effective in this fixture.");
        split.FirstHostForCoordinator.AddClass("authored-first-host");
        root.SetStyleSheets([new StyleSheet([
            new StyleRule(".authored-first-host",
                new StyleDeclaration<LayoutLength>(LayoutProperties.FlexBasis,
                    StyleValue<LayoutLength>.From(LayoutLength.Pixels(120)), important: true))
        ])]);
        root.AddChild(split);
        using var coordinator = CreateCoordinator(root, 300, 100);
        SplitterControl divider = Divider(split);

        Assert.That(coordinator.TryGetDisplayPlacement(divider, out LogicalBounds initial, out _), Is.True);
        Assert.That(initial.X, Is.EqualTo(120));
        Assert.That(split.FirstHostForCoordinator.TryGetEffectiveStyle(LayoutProperties.FlexBasis,
            out EffectiveStyle<LayoutLength> authored), Is.True);
        Assert.That(authored.Value, Is.EqualTo(LayoutLength.Pixels(120)));
        Assert.That(authored.Source.Origin, Is.EqualTo(StyleOrigin.Author));

        double y = initial.Y + initial.Height / 2;
        Assert.That(coordinator.PointerPressed(initial.X + 4, y), Is.True);
        coordinator.PointerMoved(180, y);
        Assert.That(split.PreferredFirstSize, Is.EqualTo(176));
        Assert.That(split.FirstHostForCoordinator.LocalStyle.TryGet(LayoutProperties.FlexBasis, out LayoutLength movedBasis), Is.True);
        Assert.That(movedBasis, Is.EqualTo(LayoutLength.Pixels(176)));
        Assert.That(split.FirstHostForCoordinator.TryGetEffectiveStyle(LayoutProperties.FlexBasis,
            out EffectiveStyle<LayoutLength> moved), Is.True);
        Assert.That(moved.Value, Is.EqualTo(LayoutLength.Pixels(176)));
        Assert.That(moved.Source.Origin, Is.EqualTo(StyleOrigin.Local));

        coordinator.PointerReleased(180, y);
        Assert.That(coordinator.HasInputOwner, Is.False);
        Assert.That(coordinator.TryGetDisplayPlacement(divider, out LogicalBounds committed, out _), Is.True);
        Assert.That(committed.X, Is.EqualTo(split.PreferredFirstSize));
        root.SetStyleSheets([]);
        coordinator.Update(new LogicalBounds(0, 0, 300, 100));
        Assert.That(coordinator.TryGetDisplayPlacement(divider, out LogicalBounds fallback, out _), Is.True);
        Assert.That(fallback.X, Is.EqualTo(split.PreferredFirstSize));
        Assert.That(split.FirstHostForCoordinator.TryGetEffectiveStyle(LayoutProperties.FlexBasis,
            out EffectiveStyle<LayoutLength> fallbackBasis), Is.True);
        Assert.That(fallbackBasis.Source.Origin, Is.EqualTo(StyleOrigin.Local));
    }

    [TestCase(0, 0)]
    [TestCase(3, 2)]
    public void SplitterZeroAndSmallerThanDividerViewportsKeepFiniteNonnegativePlacements(double width, double height)
    {
        var root = new UiRoot();
        var split = Split(width, height, firstMinimum: 0, secondMinimum: 0);
        root.AddChild(split);
        using var coordinator = CreateCoordinator(root, width, height);

        foreach (UiElement element in new UiElement[] { split, split.FirstPane, split.SecondPane, Divider(split) })
        {
            Assert.That(root.TryGetLayoutBounds(element, out LayoutBox layout), Is.True,
                $"The {element.GetType().Name} remains represented in the completed zero/tiny layout.");
            LogicalBounds bounds = layout.BorderBox;
            Assert.That(double.IsFinite(bounds.X) && double.IsFinite(bounds.Y) &&
                double.IsFinite(bounds.Width) && double.IsFinite(bounds.Height), Is.True);
            Assert.That(bounds.Width, Is.GreaterThanOrEqualTo(0));
            Assert.That(bounds.Height, Is.GreaterThanOrEqualTo(0));
        }
    }

    private static SplitContainer Split(double width = 300, double height = 100,
        double firstMinimum = 40, double secondMinimum = 80)
    {
        var split = new SplitContainer { PreferredFirstSize = 100, FirstPaneMinimum = firstMinimum, SecondPaneMinimum = secondMinimum, DividerThickness = 8 };
        split.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width));
        split.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height));
        foreach (UiElement child in split.Children)
        {
            child.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            child.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
            child.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(100));
        }
        split.FirstPane.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        split.SecondPane.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        return split;
    }

    private static SplitterControl Divider(SplitContainer split) => (SplitterControl)split.Children[1];

    private static ControlCoordinator CreateCoordinator(UiRoot root, double width, double height,
        Action<UiNode, UiChangeKind>? classifiedChanged = null)
    {
        var coordinator = new ControlCoordinator(root, () => { }, classifiedChanged: classifiedChanged);
        coordinator.Update(new LogicalBounds(0, 0, width, height));
        return coordinator;
    }
}

[TestFixture]
public sealed class NumericRepeatInputCoverageTests
{
    private sealed class DecliningSubmittedTextBox : TextBox
    {
        protected override bool OnSubmitted(TextBoxSubmittedEventArgs args)
        {
            base.OnSubmitted(args);
            return false;
        }
    }

    [Test]
    public void TextBoxSubmitThatMovesFocusDoesNotSubmitTheSuccessorUntilItsFreshEnter()
    {
        var root = new UiRoot();
        var first = FocusTextBox("first");
        var successor = FocusTextBox("successor");
        root.AddChild(first);
        root.AddChild(successor);
        using var coordinator = CreateCoordinator(root, 240, 40);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(first), Is.True);
        int firstSubmits = 0, successorSubmits = 0;
        first.Submitted += (_, _) =>
        {
            firstSubmits++;
            Assert.That(coordinator.SetKeyboardTarget(successor), Is.True);
        };
        successor.Submitted += (_, _) => successorSubmits++;
        var submit = new NativeTextBoxSubmitIntent(IsRepeat: false, Shift: false, Control: false,
            Alt: false, Super: false, LevelThree: false);

        Assert.That(coordinator.HandleFocusedKey(EditorKey.Enter, out bool defaultActionEligible,
            repeat: false, shift: false, control: false, alt: false, super: false, shortcut: false,
            nativeSubmitIntent: submit), Is.True);
        Assert.That(defaultActionEligible, Is.False,
            "A submission that changes focus is consumed and cannot grant the default action to the successor.");
        Assert.That(firstSubmits, Is.EqualTo(1));
        Assert.That(successorSubmits, Is.Zero);
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(successor));

        Assert.That(coordinator.HandleFocusedKey(EditorKey.Enter, out defaultActionEligible,
            repeat: false, shift: false, control: false, alt: false, super: false, shortcut: false,
            nativeSubmitIntent: submit), Is.True);
        Assert.That(defaultActionEligible, Is.False,
            "The successor's own consuming submission also blocks its form default.");
        Assert.That(firstSubmits, Is.EqualTo(1));
        Assert.That(successorSubmits, Is.EqualTo(1));
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(successor));
    }

    [Test]
    public void PreviouslyOfferedTextEnterUsesTheDecliningSubmissionAndRejectsChangedFocus()
    {
        var root = new UiRoot();
        var editor = new DecliningSubmittedTextBox();
        var successor = FocusTextBox("successor");
        root.AddChild(editor);
        root.AddChild(successor);
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        using var coordinator = CreateCoordinator(root, 240, 40);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(editor), Is.True);

        var observedShift = new List<bool>();
        editor.Submitted += (_, args) => observedShift.Add(args.Shift);
        successor.Submitted += (_, _) => Assert.Fail("The stale offer must not submit the successor.");

        long attachment = editor.AttachmentVersion;
        long focusRevision = coordinator.KeyboardFocusRevision;
        bool Offer(NativeTextBoxSubmitIntent intent,
            out bool defaultActionEligible, out bool originalFocusCurrent) =>
            coordinator.HandlePreviouslyOfferedTextCommandFallback(editor, attachment, focusRevision,
                EditorKey.Enter, intent.Shift, intent.Control, intent, out defaultActionEligible, out originalFocusCurrent);

        NativeTextBoxSubmitIntent plainSubmit = default;
        Assert.That(Offer(plainSubmit, out bool defaultActionEligible,
            out bool originalFocusCurrent), Is.True);
        Assert.That(observedShift, Is.EqualTo(new[] { false }));
        Assert.That(originalFocusCurrent, Is.True);
        Assert.That(defaultActionEligible, Is.True,
            "The override raises Submitted then declines, so the still-focused editor permits one default attempt.");

        NativeTextBoxSubmitIntent repeatedSubmit = plainSubmit with { IsRepeat = true };
        Assert.That(Offer(repeatedSubmit, out defaultActionEligible,
            out originalFocusCurrent), Is.True);
        Assert.That(defaultActionEligible, Is.False);
        Assert.That(originalFocusCurrent, Is.True);
        Assert.That(observedShift, Is.EqualTo(new[] { false }), "A repeated Enter does not raise Submitted again.");

        Assert.That(Offer(plainSubmit with { Shift = true }, out defaultActionEligible, out originalFocusCurrent), Is.True);
        Assert.That(observedShift, Is.EqualTo(new[] { false, true }));
        Assert.That(defaultActionEligible, Is.False);
        Assert.That(originalFocusCurrent, Is.True);

        editor.Submitted += (_, _) => Assert.That(coordinator.SetKeyboardTarget(successor), Is.True);
        Assert.That(Offer(plainSubmit, out defaultActionEligible, out originalFocusCurrent), Is.False);
        Assert.That(observedShift, Is.EqualTo(new[] { false, true, false }));
        Assert.That(defaultActionEligible, Is.False);
        Assert.That(originalFocusCurrent, Is.False,
            "A declining editor cannot grant the default after its subscriber moves focus.");
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(successor));
    }

    [Test]
    public void PreviouslyOfferedEnterCannotSubmitAnEditorAfterItIsRemovedAndReattached()
    {
        var root = new UiRoot();
        var editor = FocusTextBox("editor");
        root.AddChild(editor);
        using var coordinator = CreateCoordinator(root, 240, 40);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(editor), Is.True);

        int submits = 0;
        editor.Submitted += (_, _) => submits++;
        long offeredAttachment = editor.AttachmentVersion;
        long offeredFocusRevision = coordinator.KeyboardFocusRevision;
        var plainSubmit = new NativeTextBoxSubmitIntent(IsRepeat: false, Shift: false, Control: false,
            Alt: false, Super: false, LevelThree: false);

        Assert.That(root.RemoveChild(editor), Is.True);
        root.AddChild(editor);
        Assert.That(coordinator.SetKeyboardTarget(editor), Is.True);

        Assert.That(coordinator.HandlePreviouslyOfferedTextCommandFallback(expectedFocus: editor,
            expectedAttachment: offeredAttachment, expectedFocusRevision: offeredFocusRevision,
            key: EditorKey.Enter, shift: false, control: false, nativeSubmitIntent: plainSubmit,
            defaultActionEligible: out bool staleDefaultActionEligible,
            originalFocusCurrent: out bool originalFocusCurrent), Is.False);
        Assert.That(originalFocusCurrent, Is.False);
        Assert.That(staleDefaultActionEligible, Is.False);
        Assert.That(submits, Is.Zero);
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(editor));

        Assert.That(coordinator.HandleFocusedKey(EditorKey.Enter, out bool freshDefaultActionEligible,
            repeat: false, shift: false, control: false, alt: false, super: false, shortcut: false,
            nativeSubmitIntent: plainSubmit), Is.True);
        Assert.That(submits, Is.EqualTo(1), "Only the fresh Enter submits the reattached editor.");
        Assert.That(freshDefaultActionEligible, Is.False,
            "The fresh submission has a subscriber, so the form default is not offered.");
    }

    [TestCase("Control")]
    [TestCase("Alt")]
    [TestCase("Super")]
    [TestCase("LevelThree")]
    public void ModifiedNativeEnterDoesNotSubmitOrPermitTheFormDefault(string modifier)
    {
        var root = new UiRoot();
        var editor = FocusTextBox("editor");
        root.AddChild(editor);
        using var coordinator = CreateCoordinator(root, 240, 40);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(editor), Is.True);

        int submits = 0;
        editor.Submitted += (_, _) => submits++;
        bool control = modifier == "Control";
        bool alt = modifier == "Alt";
        bool super = modifier == "Super";
        bool levelThree = modifier == "LevelThree";
        var modifiedSubmit = new NativeTextBoxSubmitIntent(IsRepeat: false, Shift: false,
            Control: control, Alt: alt, Super: super, LevelThree: levelThree);

        Assert.That(coordinator.HandleFocusedKey(EditorKey.Enter, out bool defaultActionEligible,
            repeat: false, shift: false, control: control, alt: alt, super: super,
            shortcut: control || alt || super,
            nativeSubmitIntent: modifiedSubmit), Is.True);
        Assert.That(submits, Is.Zero);
        Assert.That(defaultActionEligible, Is.False);
    }

    [Test]
    public void DirectEditorEnterSubmitsOnlyWhenItHasNativeSubmitIntent()
    {
        var root = new UiRoot();
        var editor = FocusTextBox("editor");
        root.AddChild(editor);
        using var coordinator = CreateCoordinator(root, 240, 40);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(editor), Is.True);

        int submits = 0;
        editor.Submitted += (_, _) => submits++;
        Assert.That(coordinator.EditorKeyPressed(EditorKey.Enter, shift: false, control: false,
            expectedTarget: editor), Is.True);
        Assert.That(submits, Is.Zero);

        var plainSubmit = new NativeTextBoxSubmitIntent(IsRepeat: false, Shift: false, Control: false,
            Alt: false, Super: false, LevelThree: false);
        Assert.That(coordinator.EditorKeyPressed(EditorKey.Enter, shift: false, control: false,
            expectedTarget: editor, nativeSubmitIntent: plainSubmit), Is.True);
        Assert.That(submits, Is.EqualTo(1));
    }

    [TestCase("disable-next")]
    [TestCase("remove-next")]
    [TestCase("redirect-focus")]
    public void TabCommitsDirtyNumericBeforeRevalidatingCallbackChangedNextTarget(string callbackChange)
    {
        var root = new UiRoot();
        var numeric = Numeric();
        var next = TabButton("Next");
        var third = TabButton("Third");
        root.AddChild(numeric);
        root.AddChild(next);
        root.AddChild(third);
        using var coordinator = CreateCoordinator(root, 600, 120);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(numeric.Editor), Is.True);
        numeric.Editor.Text = "4";

        var changes = new List<(decimal OldValue, decimal NewValue)>();
        numeric.ValueChanged += (_, change) =>
        {
            changes.Add((change.OldValue, change.NewValue));
            if (callbackChange == "disable-next") next.IsTabStop = false;
            else if (callbackChange == "remove-next") Assert.That(root.RemoveChild(next), Is.True);
            else Assert.That(coordinator.SetKeyboardTarget(third), Is.True);
        };

        Assert.That(coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, false, false, false, false, false), Is.True);

        Assert.That(numeric.Value, Is.EqualTo(4m));
        Assert.That(numeric.Editor.Text, Is.EqualTo("4"));
        Assert.That(changes, Is.EqualTo(new[] { (0m, 4m) }));
        Assert.That(coordinator.TestingFocusedControl, Is.Not.SameAs(next));
        if (callbackChange == "disable-next")
        {
            Assert.That(next.IsTabStop, Is.False);
            Assert.That(coordinator.SetKeyboardTarget(next), Is.True,
                "explicit focus requests remain valid for an enabled, placed non-tab-stop target");
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(next));
        }
        else if (callbackChange == "remove-next")
        {
            Assert.That(next.Parent, Is.Null);
        }
        else
        {
            Assert.That(coordinator.TestingFocusedControl, Is.SameAs(third),
                "the callback's newer explicit focus request must win over the stale Tab candidate");
        }
    }

    [Test]
    public void RepeatTickAdvancesOnceAndPointerReleaseDoesNotAddAnotherStep()
    {
        var root = new UiRoot();
        var numeric = Numeric(); root.AddChild(numeric);
        using var coordinator = CreateCoordinator(root, 220, 40);
        NumericRepeatPress? press = null;
        coordinator.BindNumericRepeat((value, active) => { if (active) press = value; });
        coordinator.SetKeyboardFocus(true);
        coordinator.SetKeyboardTarget(numeric.Editor);
        Button increment = (Button)numeric.Children[1];
        Assert.That(coordinator.TryGetDisplayPlacement(increment, out var bounds, out _), Is.True);
        coordinator.PointerPressed(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
        Assert.That(press, Is.Not.Null);
        Assert.That(numeric.Value, Is.Zero);

        Assert.That(press!.Owner.RunNumericRepeatTick(press), Is.True);
        Assert.That(numeric.Value, Is.EqualTo(numeric.Increment));
        coordinator.PointerReleased(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
        Assert.That(numeric.Value, Is.EqualTo(numeric.Increment));
        Assert.That(press!.Owner.RunNumericRepeatTick(press), Is.False);
        Assert.That(numeric.Value, Is.EqualTo(numeric.Increment));
    }

    [Test]
    public void SpinnerReleaseRefreshKeepsANewPressOnTheSameButton()
    {
        using var root = new UiRoot();
        var numeric = Numeric();
        root.AddChild(numeric);

        var viewport = new ScrollViewport();
        viewport.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        viewport.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        var content = new UiElement();
        content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var spacer = new UiElement();
        spacer.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        spacer.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(120));
        content.AddChild(spacer);
        viewport.AddChild(content);
        root.AddChild(viewport);

        Button increment = (Button)numeric.Children[1];
        bool scrollOnRelease = false;
        using var coordinator = new ControlCoordinator(root, static () => { },
            measureText: static (text, family, size, wrap, weight, identity, _, _) => new TextContentMetrics(8, 8, 12),
            classifiedChanged: (node, kind) =>
            {
                if (!scrollOnRelease || !ReferenceEquals(node, increment)) return;
                if (kind != UiChangeKind.State || increment.IsPressed) return;

                scrollOnRelease = false;
                viewport.ScrollTo(10);
            });
        coordinator.Update(new LogicalBounds(0, 0, 220, 100));
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(numeric.Editor), Is.True);

        Assert.That(coordinator.TryGetDisplayPlacement(increment, out LogicalBounds placement, out _), Is.True);
        double pressX = placement.X + placement.Width / 2;
        double pressY = placement.Y + placement.Height / 2;
        int scrollChanges = 0;
        viewport.ScrollChanged += (_, args) =>
        {
            scrollChanges++;
            Assert.That(args.Current.OffsetY, Is.EqualTo(10));
            Assert.That(increment.IsPressed, Is.False,
                "The old spinner press has been cleared before the refresh callback starts its successor.");
            Assert.That(coordinator.HasInputOwner, Is.False,
                "The scroll callback runs after the old input owner has retired.");
            Assert.That(coordinator.PointerPressed(pressX, pressY), Is.True);
        };

        var changes = new List<(decimal OldValue, decimal NewValue)>();
        numeric.ValueChanged += (_, args) => changes.Add((args.OldValue, args.NewValue));

        Assert.That(coordinator.PointerPressed(pressX, pressY), Is.True);
        Assert.That(increment.IsPressed, Is.True);

        // Refresh during release lets a committed scroll handler press the same spinner again.
        scrollOnRelease = true;
        coordinator.PointerReleased(pressX, pressY);

        Assert.That(scrollChanges, Is.EqualTo(1));
        Assert.That(numeric.Value, Is.Zero, "The retiring press cannot dispatch after the callback starts its successor.");
        Assert.That(changes, Is.Empty);
        Assert.That(increment.IsPressed, Is.True);
        Assert.That(coordinator.HasInputOwner, Is.True);

        coordinator.PointerReleased(pressX, pressY);

        Assert.That(numeric.Value, Is.EqualTo(numeric.Increment),
            "Releasing the successor on the same spinner dispatches exactly once.");
        Assert.That(changes, Is.EqualTo(new[] { (0m, numeric.Increment) }));
        Assert.That(increment.IsPressed, Is.False);
        Assert.That(coordinator.HasInputOwner, Is.False);
    }

    [Test]
    public void RepeatTickUsesValidDraftInsteadOfThePreviouslyCommittedValue()
    {
        var root = new UiRoot();
        var numeric = Numeric(); root.AddChild(numeric);
        using var coordinator = CreateCoordinator(root, 220, 40);
        NumericRepeatPress? press = null;
        var changes = new List<NumericValueChangedEventArgs>();
        numeric.ValueChanged += (_, change) => changes.Add(change);
        coordinator.BindNumericRepeat((value, active) => { if (active) press = value; });
        coordinator.SetKeyboardFocus(true);
        coordinator.SetKeyboardTarget(numeric.Editor);
        numeric.Editor.Text = "2";
        Button increment = (Button)numeric.Children[1];
        Assert.That(coordinator.TryGetDisplayPlacement(increment, out var bounds, out _), Is.True);

        Assert.That(coordinator.PointerPressed(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2), Is.True);
        Assert.That(numeric.Value, Is.Zero);
        Assert.That(press!.Owner.RunNumericRepeatTick(press), Is.True);

        Assert.That(numeric.Value, Is.EqualTo(3m));
        Assert.That(numeric.Editor.Text, Is.EqualTo("3"));
        Assert.That(changes.Select(change => (change.OldValue, change.NewValue)), Is.EqualTo(new[] { (0m, 3m) }));
        coordinator.PointerReleased(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
        Assert.That(numeric.Value, Is.EqualTo(3m));
        Assert.That(changes, Has.Count.EqualTo(1));
    }

    [TestCase("draft")]
    [TestCase("value")]
    public void RepeatTickRetiresAfterReentrantDraftOrValuePublication(string callbackPoint)
    {
        var root = new UiRoot();
        var numeric = Numeric();
        numeric.SetRange(0m, 10m);
        numeric.MaxDecimalPlaces = 1;
        numeric.Value = 4m;
        numeric.Editor.Text = "4";
        root.AddChild(numeric);
        using var coordinator = CreateCoordinator(root, 220, 40);
        NumericRepeatPress? press = null;
        var changes = new List<(decimal OldValue, decimal NewValue)>();
        numeric.ValueChanged += (_, change) =>
        {
            changes.Add((change.OldValue, change.NewValue));
            if (callbackPoint == "value" && changes.Count == 1) numeric.Value = 9m;
        };
        if (callbackPoint == "draft")
        {
            EventHandler replaceDuringNormalisation = null!;
            replaceDuringNormalisation = (_, _) =>
            {
                numeric.Editor.TextChanged -= replaceDuringNormalisation;
                numeric.Value = 9m;
            };
            numeric.Editor.TextChanged += replaceDuringNormalisation;
        }
        coordinator.BindNumericRepeat((value, active) => { if (active) press = value; });
        coordinator.SetKeyboardFocus(true);
        coordinator.SetKeyboardTarget(numeric.Editor);
        Button increment = (Button)numeric.Children[1];
        Assert.That(coordinator.TryGetDisplayPlacement(increment, out var bounds, out _), Is.True);
        double x = bounds.X + bounds.Width / 2;
        double y = bounds.Y + bounds.Height / 2;
        Assert.That(coordinator.PointerPressed(x, y), Is.True);
        Assert.That(press, Is.Not.Null);

        Assert.That(press!.Owner.RunNumericRepeatTick(press), Is.False);
        (decimal OldValue, decimal NewValue)[] expected = callbackPoint == "draft"
            ? [(5m, 9m)]
            : [(4m, 5m), (5m, 9m)];
        Assert.That(numeric.Value, Is.EqualTo(9m));
        Assert.That(numeric.Editor.Text, Is.EqualTo("9"));
        Assert.That(changes, Is.EqualTo(expected));

        Assert.That(press!.Owner.RunNumericRepeatTick(press), Is.False);
        coordinator.PointerReleased(x, y);
        Assert.That(numeric.Value, Is.EqualTo(9m));
        Assert.That(numeric.Editor.Text, Is.EqualTo("9"));
        Assert.That(changes, Is.EqualTo(expected));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void RepeatTickSaturatesAtDecimalEndpointWithoutTerminalEventOrReleaseStep(bool increment)
    {
        var root = new UiRoot();
        var numeric = Numeric();
        numeric.SetRange(decimal.MinValue, decimal.MaxValue);
        numeric.Increment = 2m;
        numeric.Value = increment ? decimal.MaxValue - 1m : decimal.MinValue + 1m;
        root.AddChild(numeric);
        using var coordinator = CreateCoordinator(root, 220, 40);
        NumericRepeatPress? press = null;
        var changes = new List<NumericValueChangedEventArgs>();
        numeric.ValueChanged += (_, change) => changes.Add(change);
        coordinator.BindNumericRepeat((value, active) => { if (active) press = value; });
        coordinator.SetKeyboardFocus(true);
        coordinator.SetKeyboardTarget(numeric.Editor);
        Button spinner = (Button)numeric.Children[increment ? 1 : 2];
        Assert.That(coordinator.TryGetDisplayPlacement(spinner, out var bounds, out _), Is.True);

        Assert.That(coordinator.PointerPressed(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2), Is.True);
        decimal endpoint = increment ? decimal.MaxValue : decimal.MinValue;
        Assert.That(press!.Owner.RunNumericRepeatTick(press), Is.True);
        Assert.That(numeric.Value, Is.EqualTo(endpoint));
        Assert.That(press!.Owner.RunNumericRepeatTick(press), Is.False);
        coordinator.PointerReleased(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);

        Assert.That(numeric.Value, Is.EqualTo(endpoint));
        Assert.That(changes.Select(change => (change.OldValue, change.NewValue)),
            Is.EqualTo(new[] { (increment ? endpoint - 1m : endpoint + 1m, endpoint) }));
    }

    [TestCase("keyboard", "bad", NumericCommitRejectionReason.InvalidFormat)]
    [TestCase("keyboard", "10.01", NumericCommitRejectionReason.OutOfRange)]
    [TestCase("keyboard", "1.23", NumericCommitRejectionReason.TooManyDecimalPlaces)]
    [TestCase("click", "bad", NumericCommitRejectionReason.InvalidFormat)]
    [TestCase("click", "10.01", NumericCommitRejectionReason.OutOfRange)]
    [TestCase("click", "1.23", NumericCommitRejectionReason.TooManyDecimalPlaces)]
    [TestCase("repeat", "bad", NumericCommitRejectionReason.InvalidFormat)]
    [TestCase("repeat", "10.01", NumericCommitRejectionReason.OutOfRange)]
    [TestCase("repeat", "1.23", NumericCommitRejectionReason.TooManyDecimalPlaces)]
    public void NumericInputPathsPreserveInvalidDraftRejectionAndDoNotCommit(string route, string draft,
        NumericCommitRejectionReason expectedReason)
    {
        var root = new UiRoot();
        var numeric = Numeric();
        numeric.SetRange(0m, 10m);
        numeric.MaxDecimalPlaces = 1;
        numeric.Value = 4m;
        root.AddChild(numeric);
        using var coordinator = CreateCoordinator(root, 220, 40);
        NumericRepeatPress? press = null;
        var rejected = new List<NumericCommitRejectedEventArgs>();
        var changed = new List<NumericValueChangedEventArgs>();
        numeric.CommitRejected += (_, args) => rejected.Add(args);
        numeric.ValueChanged += (_, args) => changed.Add(args);
        coordinator.BindNumericRepeat((value, active) => { if (active) press = value; });
        coordinator.SetKeyboardFocus(true);
        coordinator.SetKeyboardTarget(numeric.Editor);
        numeric.Editor.Text = draft;

        if (route == "keyboard")
        {
            Assert.That(coordinator.HandleFocusedKey(EditorKey.Up, repeat: false, shift: false, control: false,
                alt: false, super: false, shortcut: false), Is.True);
        }
        else
        {
            Button increment = (Button)numeric.Children[1];
            Assert.That(coordinator.TryGetDisplayPlacement(increment, out var bounds, out _), Is.True);
            double x = bounds.X + bounds.Width / 2;
            double y = bounds.Y + bounds.Height / 2;
            Assert.That(coordinator.PointerPressed(x, y), Is.True);
            if (route == "repeat")
            {
                Assert.That(press, Is.Not.Null);
                Assert.That(press!.Owner.RunNumericRepeatTick(press), Is.False);
            }
            coordinator.PointerReleased(x, y);
        }

        Assert.That(rejected, Has.Count.EqualTo(1));
        Assert.That(rejected[0].AttemptedText, Is.EqualTo(draft));
        Assert.That(rejected[0].Reason, Is.EqualTo(expectedReason));
        Assert.That(numeric.Value, Is.EqualTo(4m));
        Assert.That(numeric.Editor.Text, Is.EqualTo("4"));
        Assert.That(changed, Is.Empty);
    }

    [Test]
    public void QueuedRepeatTickAndPointerReleaseAreInertAfterOwnerDisposal()
    {
        var root = new UiRoot();
        var numeric = Numeric(); root.AddChild(numeric);
        using var coordinator = CreateCoordinator(root, 220, 40);
        NumericRepeatPress? press = null;
        coordinator.BindNumericRepeat((value, active) => { if (active) press = value; });
        coordinator.SetKeyboardFocus(true);
        coordinator.SetKeyboardTarget(numeric.Editor);
        Button increment = (Button)numeric.Children[1];
        Assert.That(coordinator.TryGetDisplayPlacement(increment, out var bounds, out _), Is.True);
        Assert.That(coordinator.PointerPressed(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2), Is.True);
        Assert.That(press, Is.Not.Null);

        numeric.Dispose();
        var replacement = Numeric();
        root.AddChild(replacement);

        Assert.That(press!.Owner.RunNumericRepeatTick(press), Is.False);
        Assert.That(() => coordinator.PointerReleased(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2), Throws.Nothing);
        Assert.That(numeric.IsDisposed, Is.True);
        Assert.That(replacement.Value, Is.Zero);
    }

    [Test]
    public void RepeatTickRetiresWhenPointerLeavesSpinnerBounds()
    {
        var root = new UiRoot();
        var numeric = Numeric(); root.AddChild(numeric);
        using var coordinator = CreateCoordinator(root, 220, 40);
        NumericRepeatPress? press = null;
        coordinator.BindNumericRepeat((value, active) => { if (active) press = value; });
        coordinator.SetKeyboardFocus(true); coordinator.SetKeyboardTarget(numeric.Editor);
        Button increment = (Button)numeric.Children[1];
        coordinator.TryGetDisplayPlacement(increment, out var bounds, out _);
        coordinator.PointerPressed(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
        coordinator.PointerMoved(bounds.Right + 40, bounds.Bottom + 20);

        Assert.That(press!.Owner.RunNumericRepeatTick(press), Is.False);
        Assert.That(numeric.Value, Is.Zero);
    }

    [Test]
    public void RepeatTickRetiresWhenOwnerIsDisabled()
    {
        var root = new UiRoot();
        var numeric = Numeric(); root.AddChild(numeric);
        using var coordinator = CreateCoordinator(root, 220, 40);
        NumericRepeatPress? press = null;
        coordinator.BindNumericRepeat((value, active) => { if (active) press = value; });
        coordinator.SetKeyboardFocus(true); coordinator.SetKeyboardTarget(numeric.Editor);
        Button increment = (Button)numeric.Children[1];
        coordinator.TryGetDisplayPlacement(increment, out var bounds, out _);
        coordinator.PointerPressed(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
        numeric.IsEnabled = false;

        Assert.That(press!.Owner.RunNumericRepeatTick(press), Is.False);
        Assert.That(numeric.Value, Is.Zero);
    }

    [Test]
    public void RepeatTickRetiresWhenNumericValueChangesExternally()
    {
        var root = new UiRoot();
        var numeric = Numeric(); root.AddChild(numeric);
        using var coordinator = CreateCoordinator(root, 220, 40);
        NumericRepeatPress? press = null;
        coordinator.BindNumericRepeat((value, active) => { if (active) press = value; });
        coordinator.SetKeyboardFocus(true); coordinator.SetKeyboardTarget(numeric.Editor);
        Button increment = (Button)numeric.Children[1];
        coordinator.TryGetDisplayPlacement(increment, out var bounds, out _);
        coordinator.PointerPressed(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
        numeric.Value = 5;

        Assert.That(press!.Owner.RunNumericRepeatTick(press), Is.False);
        Assert.That(numeric.Value, Is.EqualTo(5));
    }

    [Test]
    public void RepeatTickRetiresWhenPressedOwnerIsDetachedAndReplacementStaysUntouched()
    {
        var root = new UiRoot();
        var numeric = Numeric();
        root.AddChild(numeric);
        using var coordinator = CreateCoordinator(root, 220, 40);
        NumericRepeatPress? press = null;
        coordinator.BindNumericRepeat((value, active) => { if (active) press = value; });
        coordinator.SetKeyboardFocus(true);
        coordinator.SetKeyboardTarget(numeric.Editor);
        Button increment = (Button)numeric.Children[1];
        Assert.That(coordinator.TryGetDisplayPlacement(increment, out var bounds, out _), Is.True);
        Assert.That(coordinator.PointerPressed(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2), Is.True);
        Assert.That(press, Is.Not.Null);

        Assert.That(root.RemoveChild(numeric), Is.True);
        var replacement = Numeric();
        root.AddChild(replacement);

        Assert.That(press!.Owner.RunNumericRepeatTick(press), Is.False);
        Assert.That(numeric.Value, Is.Zero);
        Assert.That(replacement.Value, Is.Zero);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ModifiedStepperKeyPreservesStateAndValueCallbackFocusTransferAllowsFreshSuccessorKey(bool domain)
    {
        var root = new UiRoot();
        TextBox firstEditor;
        TextBox successorEditor;
        NumericUpDown? firstNumeric = null;
        NumericUpDown? successorNumeric = null;
        DomainUpDown? firstDomain = null;
        DomainUpDown? successorDomain = null;
        var firstNumericChanges = new List<(decimal OldValue, decimal NewValue)>();
        var firstDomainChanges = new List<(int OldIndex, int NewIndex)>();

        if (domain)
        {
            firstDomain = new DomainUpDown(["one", "two"], selectedIndex: 0);
            successorDomain = new DomainUpDown(["alpha", "beta"], selectedIndex: 0);
            firstDomain.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(220));
            firstDomain.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
            successorDomain.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(220));
            successorDomain.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
            firstEditor = firstDomain.Editor;
            successorEditor = successorDomain.Editor;
            root.AddChild(firstDomain);
            root.AddChild(successorDomain);
        }
        else
        {
            firstNumeric = Numeric();
            firstNumeric.SetRange(0m, 20m);
            firstNumeric.MaxDecimalPlaces = 1;
            firstNumeric.Value = 4m;
            firstNumeric.Editor.Text = "4.5";
            successorNumeric = Numeric();
            successorNumeric.SetRange(0m, 20m);
            successorNumeric.Value = 2m;
            firstEditor = firstNumeric.Editor;
            successorEditor = successorNumeric.Editor;
            root.AddChild(firstNumeric);
            root.AddChild(successorNumeric);
        }

        using var coordinator = CreateCoordinator(root, 240, 100);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(firstEditor), Is.True);

        bool successorFocused = false;
        bool focusSuccessorOnChange = false;
        if (domain)
        {
            firstDomain!.SelectionChanged += (_, change) =>
            {
                firstDomainChanges.Add((change.OldIndex, change.NewIndex));
                if (focusSuccessorOnChange) successorFocused = coordinator.SetKeyboardTarget(successorEditor);
            };
        }
        else
        {
            firstNumeric!.ValueChanged += (_, change) =>
            {
                firstNumericChanges.Add((change.OldValue, change.NewValue));
                if (focusSuccessorOnChange) successorFocused = coordinator.SetKeyboardTarget(successorEditor);
            };
        }

        EditorKey stepKey = domain ? EditorKey.Down : EditorKey.Up;
        Assert.That(coordinator.HandleFocusedKey(stepKey, repeat: false, shift: false, control: true,
            alt: false, super: false, shortcut: false), Is.False,
            "A modified step key is not admitted by either stepper owner.");
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(firstEditor));
        if (domain)
        {
            Assert.That(firstDomain!.SelectedIndex, Is.Zero);
            Assert.That(firstDomain.SelectedItem, Is.EqualTo("one"));
            Assert.That(firstEditor.Text, Is.EqualTo("one"));
            Assert.That(firstDomainChanges, Is.Empty);
        }
        else
        {
            Assert.That(firstNumeric!.Value, Is.EqualTo(4m));
            Assert.That(firstEditor.Text, Is.EqualTo("4.5"), "A refused modified key must retain the uncommitted numeric draft.");
            Assert.That(firstNumericChanges, Is.Empty);
        }

        Assert.That(coordinator.HandleFocusedKey(EditorKey.PageUp, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.False,
            "An unsupported stepper key is left unhandled without changing the stepper state.");
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(firstEditor));
        if (domain)
        {
            Assert.That(firstDomain!.SelectedIndex, Is.Zero);
            Assert.That(firstEditor.Text, Is.EqualTo("one"));
            Assert.That(firstDomainChanges, Is.Empty);
        }
        else
        {
            Assert.That(firstNumeric!.Value, Is.EqualTo(4m));
            Assert.That(firstEditor.Text, Is.EqualTo("4.5"));
            Assert.That(firstNumericChanges, Is.Empty);
        }

        focusSuccessorOnChange = true;
        Assert.That(coordinator.HandleFocusedKey(stepKey, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);
        Assert.That(successorFocused, Is.True, "The ordinary value/selection callback moves focus to the successor owner.");
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(successorEditor));

        if (domain)
        {
            Assert.That(firstDomain!.SelectedIndex, Is.EqualTo(1));
            Assert.That(firstDomain.SelectedItem, Is.EqualTo("two"));
            Assert.That(firstEditor.Text, Is.EqualTo("two"));
            Assert.That(firstDomainChanges, Is.EqualTo(new[] { (0, 1) }));
            Assert.That(successorDomain!.SelectedIndex, Is.Zero);
        }
        else
        {
            Assert.That(firstNumeric!.Value, Is.EqualTo(5.5m));
            Assert.That(firstEditor.Text, Is.EqualTo("5.5"));
            Assert.That(firstNumericChanges, Is.EqualTo(new[] { (4m, 5.5m) }));
            Assert.That(successorNumeric!.Value, Is.EqualTo(2m));
        }

        Assert.That(coordinator.HandleFocusedKey(stepKey, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True,
            "A new ordinary key after the callback acts on the currently focused successor.");
        if (domain)
        {
            Assert.That(successorDomain!.SelectedIndex, Is.EqualTo(1));
            Assert.That(successorDomain!.SelectedItem, Is.EqualTo("beta"));
            Assert.That(firstDomain!.SelectedIndex, Is.EqualTo(1), "The old owner does not receive the successor key after focus moves.");
            Assert.That(firstDomainChanges, Is.EqualTo(new[] { (0, 1) }));
        }
        else
        {
            Assert.That(successorNumeric!.Value, Is.EqualTo(3m));
            Assert.That(firstNumeric!.Value, Is.EqualTo(5.5m), "The old owner does not receive the successor key after focus moves.");
            Assert.That(firstNumericChanges, Is.EqualTo(new[] { (4m, 5.5m) }));
        }
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(successorEditor));
    }

    private static NumericUpDown Numeric()
    {
        var numeric = new NumericUpDown(System.Globalization.CultureInfo.InvariantCulture);
        numeric.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(220));
        numeric.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        return numeric;
    }

    private static TextBox FocusTextBox(string text)
    {
        var textBox = new TextBox { Text = text, IsTabStop = true };
        textBox.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        textBox.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        textBox.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        return textBox;
    }

    private static Button TabButton(string caption)
    {
        var button = new Button(caption);
        button.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        button.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        button.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        return button;
    }

    private static ControlCoordinator CreateCoordinator(UiRoot root, double width, double height)
    {
        TextContentMeasurer measure = (text, family, size, wrap, weight, identity, _, _) => new TextContentMetrics(8, 8, 12);
        var coordinator = new ControlCoordinator(root, () => { }, measureText: measure);
        coordinator.Update(new LogicalBounds(0, 0, width, height));
        return coordinator;
    }
}

[TestFixture]
public sealed class DomainUpDownInputCoverageTests
{
    [Test]
    public void SpinnerReleaseOutsideDoesNotClickAndReturningInsideCanClick()
    {
        var root = new UiRoot();
        var domain = new DomainUpDown(["one", "two", "three"], selectedIndex: 0);
        domain.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(220));
        domain.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        root.AddChild(domain);
        using var coordinator = CreateCoordinator(root, 220, 80);
        Button next = (Button)domain.Children[2];
        Assert.That(coordinator.TryGetDisplayPlacement(next, out LogicalBounds bounds, out _), Is.True);
        double x = bounds.X + bounds.Width / 2;
        double y = bounds.Y + bounds.Height / 2;

        Assert.That(coordinator.PointerPressed(x, y), Is.True);
        coordinator.PointerReleased(bounds.Right + 20, y);

        Assert.That(domain.SelectedIndex, Is.Zero, "A release outside the spinner does not advance the selection.");
        Assert.That(coordinator.HasInputOwner, Is.False);

        Assert.That(coordinator.PointerPressed(x, y), Is.True);
        coordinator.PointerMoved(bounds.Right + 20, y);
        coordinator.PointerMoved(x, y);
        coordinator.PointerReleased(x, y);

        Assert.That(domain.SelectedIndex, Is.EqualTo(1), "Moving out and back before release is one valid click.");
        Assert.That(domain.SelectedItem, Is.EqualTo("two"));
        Assert.That(coordinator.HasInputOwner, Is.False);
    }

    [Test]
    public void SpinnerSelectionCallbackCanStartANewPressOnTheSameButton()
    {
        var root = new UiRoot();
        var domain = new DomainUpDown(["one", "two", "three"]);
        domain.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(220));
        domain.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        root.AddChild(domain);
        using var coordinator = CreateCoordinator(root, 220, 80);
        Button next = (Button)domain.Children[2];
        Assert.That(coordinator.TryGetDisplayPlacement(next, out LogicalBounds bounds, out _), Is.True);
        double x = bounds.X + bounds.Width / 2;
        double y = bounds.Y + bounds.Height / 2;
        bool successorStarted = false;
        domain.SelectionChanged += (_, _) =>
        {
            if (successorStarted) return;
            successorStarted = true;
            Assert.That(coordinator.PointerPressed(x, y), Is.True);
        };

        Assert.That(coordinator.PointerPressed(x, y), Is.True);
        coordinator.PointerReleased(x, y);

        Assert.That(successorStarted, Is.True);
        Assert.That(domain.SelectedIndex, Is.EqualTo(0));
        Assert.That(coordinator.HasInputOwner, Is.True,
            "Cleanup for the completed press must not retire the new press started by its selection callback.");

        coordinator.PointerReleased(x, y);

        Assert.That(domain.SelectedIndex, Is.EqualTo(1));
        Assert.That(coordinator.HasInputOwner, Is.False);
    }

    [Test]
    public void ThrowingSpinnerClickHandlerStillAllowsANewPress()
    {
        var root = new UiRoot();
        var domain = new DomainUpDown(["one", "two", "three"]);
        domain.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(220));
        domain.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        root.AddChild(domain);
        using var coordinator = CreateCoordinator(root, 220, 80);
        Button next = (Button)domain.Children[2];
        Assert.That(coordinator.TryGetDisplayPlacement(next, out LogicalBounds bounds, out _), Is.True);
        double x = bounds.X + bounds.Width / 2;
        double y = bounds.Y + bounds.Height / 2;
        bool throwOnce = true;
        next.Click += (_, _) =>
        {
            if (!throwOnce) return;
            throwOnce = false;
            throw new InvalidOperationException("spinner callback failed");
        };

        Assert.That(coordinator.PointerPressed(x, y), Is.True);
        Assert.That(() => coordinator.PointerReleased(x, y),
            Throws.InvalidOperationException.With.Message.EqualTo("spinner callback failed"));
        Assert.That(domain.SelectedIndex, Is.EqualTo(0), "The owner's earlier click handler still applies once.");
        Assert.That(coordinator.HasInputOwner, Is.False);

        Assert.That(coordinator.PointerPressed(x, y), Is.True);
        coordinator.PointerReleased(x, y);

        Assert.That(domain.SelectedIndex, Is.EqualTo(1));
        Assert.That(coordinator.HasInputOwner, Is.False);
    }

    [Test]
    public void NewHigherOverlappingSiblingCancelsHeldSpinnerReleaseAndNextCleanPressWorks()
    {
        var root = new UiRoot();
        var domain = new DomainUpDown(["one", "two"]);
        domain.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(220));
        domain.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        root.AddChild(domain);
        using var coordinator = CreateCoordinator(root, 220, 80);
        coordinator.SetKeyboardFocus(true);
        coordinator.SetKeyboardTarget(domain.Editor);
        Button next = (Button)domain.Children[2];
        Assert.That(coordinator.TryGetDisplayPlacement(next, out var spinnerBounds, out _), Is.True);
        double x = spinnerBounds.X + spinnerBounds.Width / 2;
        double y = spinnerBounds.Y + spinnerBounds.Height / 2;
        Assert.That(coordinator.PointerPressed(x, y), Is.True);

        var cover = new Button("cover");
        cover.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        cover.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
        cover.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(spinnerBounds.X));
        cover.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(spinnerBounds.Y));
        cover.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(spinnerBounds.Width));
        cover.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(spinnerBounds.Height));
        cover.LocalStyle.Set(LayoutProperties.ZIndex, 100);
        int coverClicks = 0;
        cover.Click += (_, _) => coverClicks++;
        root.AddChild(cover);
        coordinator.Update(new LogicalBounds(0, 0, 220, 80));
        coordinator.PointerReleased(x, y);

        Assert.That(domain.SelectedIndex, Is.EqualTo(-1));
        Assert.That(coverClicks, Is.Zero);

        Assert.That(root.RemoveChild(cover), Is.True);
        coordinator.Update(new LogicalBounds(0, 0, 220, 80));
        Assert.That(coordinator.PointerPressed(x, y), Is.True);
        coordinator.PointerReleased(x, y);

        Assert.That(domain.SelectedIndex, Is.EqualTo(0));
        Assert.That(domain.SelectedItem, Is.EqualTo("one"));
    }

    private static ControlCoordinator CreateCoordinator(UiRoot root, double width, double height)
    {
        TextContentMeasurer measure = (text, family, size, wrap, weight, identity, _, _) => new TextContentMetrics(8, 8, 12);
        var coordinator = new ControlCoordinator(root, () => { }, measureText: measure);
        coordinator.Update(new LogicalBounds(0, 0, width, height));
        return coordinator;
    }
}
