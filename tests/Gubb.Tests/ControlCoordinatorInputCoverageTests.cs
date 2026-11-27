using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class ControlCoordinatorFocusAndSliderCoverageTests
{
    [Test]
    public void TabAndShiftTabTraverseFocusablesInRetainedTreeOrder()
    {
        var root = new UiRoot();
        var first = FocusSlider(); var second = FocusSlider(); var third = FocusSlider();
        root.Add(first); root.Add(second); root.Add(third);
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
        root.Add(first); root.Add(disabled); root.Add(last);
        using var coordinator = CreateCoordinator(root, 100, 100);
        coordinator.SetKeyboardFocus(true);
        coordinator.SetKeyboardTarget(first);
        coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, false, false, false, false, false);
        Assert.That(Focused(coordinator), Is.SameAs(last));

        root.Remove(last);
        coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, false, false, false, false, false);
        Assert.That(Focused(coordinator), Is.SameAs(first));
    }

    [Test]
    public void ProgrammaticFocusRejectsDisabledAndUnplacedTargets()
    {
        var root = new UiRoot();
        var placed = FocusSlider(); var absent = FocusSlider();
        root.Add(placed);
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
        root.Add(slider);
        using var coordinator = CreateCoordinator(root, 100, 40);
        coordinator.SetKeyboardFocus(true); coordinator.SetKeyboardTarget(slider);

        Assert.That(coordinator.SliderKeyPressed(RangeControlKey.Right, false, false, false, false), Is.True);
        Assert.That(slider.Value, Is.EqualTo(10));
        coordinator.SliderKeyPressed(RangeControlKey.PageUp, false, false, false, false);
        Assert.That(slider.Value, Is.EqualTo(15));
        coordinator.SliderKeyPressed(RangeControlKey.Home, false, false, false, false);
        Assert.That(slider.Value, Is.Zero);
        coordinator.SliderKeyPressed(RangeControlKey.End, false, false, false, false);
        Assert.That(slider.Value, Is.EqualTo(20));
    }

    [Test]
    public void SliderKeyboardClampsAtBothRangeEndsAndRejectsModifiers()
    {
        var root = new UiRoot();
        var slider = FocusSlider(); slider.SetRange(-2, 2); slider.Value = 2;
        root.Add(slider);
        using var coordinator = CreateCoordinator(root, 100, 40);
        coordinator.SetKeyboardFocus(true); coordinator.SetKeyboardTarget(slider);

        coordinator.SliderKeyPressed(RangeControlKey.Right, false, false, false, false);
        Assert.That(slider.Value, Is.EqualTo(2));
        Assert.That(coordinator.SliderKeyPressed(RangeControlKey.Left, false, true, false, false), Is.False);
        Assert.That(slider.Value, Is.EqualTo(2));
    }

    [Test]
    public void SliderPointerTrackClickMovesValueAndReleaseEndsCapture()
    {
        var root = new UiRoot();
        var slider = FocusSlider(); slider.SetRange(0, 100); slider.Value = 0;
        root.Add(slider);
        using var coordinator = CreateCoordinator(root, 200, 40);
        Assert.That(coordinator.PointerPressed(75, 15), Is.True);
        Assert.That(slider.Value, Is.GreaterThan(80));
        Assert.That(coordinator.HasSliderMouseInteraction, Is.True);
        coordinator.PointerReleased(75, 15);
        Assert.That(coordinator.HasSliderMouseInteraction, Is.False);
    }

    [Test]
    public void SliderCaptureObservationRequiresTheCurrentExactOwnerAndAttachment()
    {
        var root = new UiRoot();
        var slider = FocusSlider();
        using var otherSlider = FocusSlider();
        root.Add(slider);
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
        root.Add(slider);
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

    private static ControlCoordinator CreateCoordinator(UiRoot root, double width, double height)
    {
        var coordinator = new ControlCoordinator(root, () => { });
        coordinator.Update(new LogicalBounds(0, 0, width, height));
        return coordinator;
    }

    private static Control? Focused(ControlCoordinator coordinator) => coordinator.CaptureKeyboardFocus().Control;
}

[TestFixture]
public sealed class SplitContainerInputCoverageTests
{
    [Test]
    public void SplitterPointerDragUpdatesPreferenceWithinPaneMinimums()
    {
        var root = new UiRoot();
        var split = Split(); root.Add(split);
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
    public void SplitterKeyboardHomeEndAndArrowsRespectOrientationAndConstraints()
    {
        var root = new UiRoot();
        var split = Split(); root.Add(split);
        using var coordinator = CreateCoordinator(root, 300, 100);
        SplitterControl divider = Divider(split);
        coordinator.SetKeyboardFocus(true); coordinator.SetKeyboardTarget(divider);

        Assert.That(coordinator.SplitterKeyPressed(EditorKey.Right, false, false, false), Is.True);
        Assert.That(split.PreferredFirstSize, Is.EqualTo(101));
        coordinator.SplitterKeyPressed(EditorKey.Home, false, false, false);
        Assert.That(split.PreferredFirstSize, Is.EqualTo(split.FirstPaneMinimum));
        coordinator.SplitterKeyPressed(EditorKey.End, false, false, false);
        Assert.That(split.PreferredFirstSize, Is.EqualTo(212));
        Assert.That(coordinator.SplitterKeyPressed(EditorKey.Up, false, false, false), Is.False);
    }

    [Test]
    public void SplitterEscapeCancelsPointerCaptureAndFurtherMovesDoNotResize()
    {
        var root = new UiRoot();
        var split = Split(); root.Add(split);
        using var coordinator = CreateCoordinator(root, 300, 100);
        SplitterControl divider = Divider(split);
        Assert.That(coordinator.TryGetDisplayPlacement(divider, out var bounds, out _), Is.True);
        coordinator.PointerPressed(bounds.X + 4, 50);
        coordinator.PointerMoved(150, 50);
        double captured = split.PreferredFirstSize;
        Assert.That(coordinator.SplitterEscapePressed(), Is.True);
        coordinator.PointerMoved(180, 50);
        coordinator.PointerReleased(180, 50);
        Assert.That(split.PreferredFirstSize, Is.EqualTo(captured));
    }

    [Test]
    public void SplitterIgnoresPointerInputWhenResizingIsDisabled()
    {
        var root = new UiRoot();
        var split = Split(); root.Add(split);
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

    private static SplitContainer Split()
    {
        var split = new SplitContainer { PreferredFirstSize = 100, FirstPaneMinimum = 40, SecondPaneMinimum = 80, DividerThickness = 8 };
        split.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(300));
        split.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(100));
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

    private static ControlCoordinator CreateCoordinator(UiRoot root, double width, double height)
    {
        var coordinator = new ControlCoordinator(root, () => { });
        coordinator.Update(new LogicalBounds(0, 0, width, height));
        return coordinator;
    }
}

[TestFixture]
public sealed class NumericRepeatInputCoverageTests
{
    [Test]
    public void RepeatTickAdvancesOnceAndPointerReleaseDoesNotAddAnotherStep()
    {
        var root = new UiRoot();
        var numeric = Numeric(); root.Add(numeric);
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

        Assert.That(coordinator.RunNumericRepeatTick(press!), Is.True);
        Assert.That(numeric.Value, Is.EqualTo(numeric.Increment));
        coordinator.PointerReleased(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
        Assert.That(numeric.Value, Is.EqualTo(numeric.Increment));
        Assert.That(coordinator.RunNumericRepeatTick(press!), Is.False);
        Assert.That(numeric.Value, Is.EqualTo(numeric.Increment));
    }

    [Test]
    public void RepeatTickRetiresWhenPointerLeavesSpinnerBounds()
    {
        var root = new UiRoot();
        var numeric = Numeric(); root.Add(numeric);
        using var coordinator = CreateCoordinator(root, 220, 40);
        NumericRepeatPress? press = null;
        coordinator.BindNumericRepeat((value, active) => { if (active) press = value; });
        coordinator.SetKeyboardFocus(true); coordinator.SetKeyboardTarget(numeric.Editor);
        Button increment = (Button)numeric.Children[1];
        coordinator.TryGetDisplayPlacement(increment, out var bounds, out _);
        coordinator.PointerPressed(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
        coordinator.PointerMoved(bounds.Right + 40, bounds.Bottom + 20);

        Assert.That(coordinator.RunNumericRepeatTick(press!), Is.False);
        Assert.That(numeric.Value, Is.Zero);
    }

    [Test]
    public void RepeatTickRetiresWhenOwnerIsDisabled()
    {
        var root = new UiRoot();
        var numeric = Numeric(); root.Add(numeric);
        using var coordinator = CreateCoordinator(root, 220, 40);
        NumericRepeatPress? press = null;
        coordinator.BindNumericRepeat((value, active) => { if (active) press = value; });
        coordinator.SetKeyboardFocus(true); coordinator.SetKeyboardTarget(numeric.Editor);
        Button increment = (Button)numeric.Children[1];
        coordinator.TryGetDisplayPlacement(increment, out var bounds, out _);
        coordinator.PointerPressed(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
        numeric.IsEnabled = false;

        Assert.That(coordinator.RunNumericRepeatTick(press!), Is.False);
        Assert.That(numeric.Value, Is.Zero);
    }

    [Test]
    public void RepeatTickRetiresWhenNumericValueChangesExternally()
    {
        var root = new UiRoot();
        var numeric = Numeric(); root.Add(numeric);
        using var coordinator = CreateCoordinator(root, 220, 40);
        NumericRepeatPress? press = null;
        coordinator.BindNumericRepeat((value, active) => { if (active) press = value; });
        coordinator.SetKeyboardFocus(true); coordinator.SetKeyboardTarget(numeric.Editor);
        Button increment = (Button)numeric.Children[1];
        coordinator.TryGetDisplayPlacement(increment, out var bounds, out _);
        coordinator.PointerPressed(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
        numeric.Value = 5;

        Assert.That(coordinator.RunNumericRepeatTick(press!), Is.False);
        Assert.That(numeric.Value, Is.EqualTo(5));
    }

    [Test]
    public void RepeatTickRetiresWhenPressedOwnerIsDetachedAndReplacementStaysUntouched()
    {
        var root = new UiRoot();
        var numeric = Numeric();
        root.Add(numeric);
        using var coordinator = CreateCoordinator(root, 220, 40);
        NumericRepeatPress? press = null;
        coordinator.BindNumericRepeat((value, active) => { if (active) press = value; });
        coordinator.SetKeyboardFocus(true);
        coordinator.SetKeyboardTarget(numeric.Editor);
        Button increment = (Button)numeric.Children[1];
        Assert.That(coordinator.TryGetDisplayPlacement(increment, out var bounds, out _), Is.True);
        Assert.That(coordinator.PointerPressed(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2), Is.True);
        Assert.That(press, Is.Not.Null);

        Assert.That(root.Remove(numeric), Is.True);
        var replacement = Numeric();
        root.Add(replacement);

        Assert.That(coordinator.RunNumericRepeatTick(press!), Is.False);
        Assert.That(numeric.Value, Is.Zero);
        Assert.That(replacement.Value, Is.Zero);
    }

    private static NumericUpDown Numeric()
    {
        var numeric = new NumericUpDown(System.Globalization.CultureInfo.InvariantCulture);
        numeric.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(220));
        numeric.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        return numeric;
    }

    private static ControlCoordinator CreateCoordinator(UiRoot root, double width, double height)
    {
        TextContentMeasurer measure = (text, family, size, wrap, weight, identity) => new TextContentMetrics(8, 8, 12);
        var coordinator = new ControlCoordinator(root, () => { }, measureText: measure);
        coordinator.Update(new LogicalBounds(0, 0, width, height));
        return coordinator;
    }
}
