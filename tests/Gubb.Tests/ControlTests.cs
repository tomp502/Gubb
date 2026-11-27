using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Styling;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class ControlTests
{
    [Test]
    public void LogicalBoundsValidateEdgesAndUseHalfOpenIntersection()
    {
        Assert.That(new LogicalBounds(-2, -3, 0, 4).Contains(-2, -3), Is.False);
        var bounds = new LogicalBounds(-2, -3, 4, 5);
        Assert.That(bounds.Contains(-2, -3), Is.True);
        Assert.That(bounds.Contains(2, 0), Is.False);
        Assert.That(bounds.Intersects(new LogicalBounds(1, 1, 2, 2)), Is.True);
        Assert.That(bounds.Intersects(new LogicalBounds(2, -3, 1, 1)), Is.False);
        Assert.That(bounds.Intersects(new LogicalBounds(0, 0, 0, 1)), Is.False);
        Assert.That(() => new LogicalBounds(double.NaN, 0, 1, 1), Throws.TypeOf<ArgumentOutOfRangeException>());
        Assert.That(() => new LogicalBounds(double.MaxValue, 0, double.MaxValue, 1), Throws.TypeOf<ArgumentOutOfRangeException>());
        Assert.That(() => new LogicalBounds(0, 0, -1, 1), Throws.TypeOf<ArgumentOutOfRangeException>());
    }

    [Test]
    public void CoordinatorCopiesPlacementsAndCapturesStableControlDrawings()
    {
        var label = new Label { Text = "before", FontFamily = "Startup", FontSize = 18, Foreground = RgbColor.White };
        var rectangle = new Gubb.Controls.Rectangle { Colour = new RgbColor(1, 2, 3) };
        var button = new Button("Run");
        var initialButtonBackground = FrameworkStyleDefaults.BackgroundFor(button);
        button.LocalStyle.Set(StyleProperties.BackgroundColor, initialButtonBackground);
        var placements = new List<ControlPlacement>
        {
            new(label, new LogicalBounds(0, 0, 100, 50)),
            new(rectangle, new LogicalBounds(0, 50, 20, 20)),
            new(button, new LogicalBounds(20, 50, 40, 20))
        };
        using var coordinator = new ControlCoordinator(placements, button, () => { });
        placements.Clear();

        var frame = coordinator.Capture();
        label.Text = "after";
        label.FontFamily = "Later";
        label.FontSize = 24;
        rectangle.Colour = RgbColor.White;
        coordinator.SetKeyboardFocus(true);
        coordinator.SpacePressed(isRepeat: false);
        Assert.That(button.IsPressed, Is.True);
        var pressedButtonBackground = FrameworkStyleDefaults.BackgroundFor(button);
        button.LocalStyle.Set(StyleProperties.BackgroundColor, pressedButtonBackground);
        button.ForceDrawWhenOffscreen = true;

        Assert.That(frame.Controls, Has.Count.EqualTo(3));
        var labelSnapshot = RequireDrawing<LabelDrawing>(frame.Controls[0].Drawing);
        Assert.That(labelSnapshot.Text, Is.EqualTo("before"));
        Assert.That(labelSnapshot.FontFamily, Is.EqualTo("Startup"));
        Assert.That(labelSnapshot.FontSize, Is.EqualTo(18));
        Assert.That(labelSnapshot.Foreground, Is.EqualTo(RgbColor.White));
        Assert.That(frame.Controls[0].Bounds, Is.EqualTo(new LogicalBounds(0, 0, 100, 50)));
        Assert.That(frame.Controls[0].ForceDrawWhenOffscreen, Is.False);
        Assert.That(frame.Controls[1].Drawing, Is.EqualTo(new RectangleDrawing(new RgbColor(1, 2, 3))));
        var buttonSnapshot = RequireDrawing<ButtonDrawing>(frame.Controls[2].Drawing);
        Assert.That(buttonSnapshot.Caption, Is.EqualTo("Run"));
        Assert.That(buttonSnapshot.BackgroundColor, Is.EqualTo(initialButtonBackground));
        Assert.That(frame.Controls[2].ForceDrawWhenOffscreen, Is.False);

        var nextFrame = coordinator.Capture();
        var nextLabelSnapshot = RequireDrawing<LabelDrawing>(nextFrame.Controls[0].Drawing);
        Assert.That(nextLabelSnapshot.Text, Is.EqualTo("after"));
        Assert.That(nextLabelSnapshot.FontFamily, Is.EqualTo("Later"));
        Assert.That(nextLabelSnapshot.FontSize, Is.EqualTo(24));
        Assert.That(nextFrame.Controls[1].Drawing, Is.EqualTo(new RectangleDrawing(RgbColor.White)));
        var nextButtonSnapshot = RequireDrawing<ButtonDrawing>(nextFrame.Controls[2].Drawing);
        Assert.That(nextButtonSnapshot.Caption, Is.EqualTo("Run"));
        Assert.That(nextButtonSnapshot.BackgroundColor, Is.EqualTo(pressedButtonBackground));
        Assert.That(pressedButtonBackground, Is.Not.EqualTo(initialButtonBackground));
        Assert.That(buttonSnapshot.BackgroundColor, Is.EqualTo(initialButtonBackground));
        Assert.That(nextFrame.Controls[2].ForceDrawWhenOffscreen, Is.True);
    }

    [Test]
    public void DrawingSelectionKeepsOrderCullsOffscreenAndEmptyBoundsAndAllowsForcedAttempts()
    {
        var partial = new Label { Text = "partial", Foreground = RgbColor.White };
        var edge = new Gubb.Controls.Rectangle();
        var forcedEmpty = new Label { Text = "empty", Foreground = RgbColor.White };
        var forcedOffscreen = new Button("forced");
        ControlPlacement[] placements =
        [
            new(partial, new LogicalBounds(-2, 1, 5, 5)),
            new(edge, new LogicalBounds(10, 1, 2, 2)),
            new(forcedEmpty, new LogicalBounds(2, 2, 0, 4)),
            new(forcedOffscreen, new LogicalBounds(20, 20, 2, 2))
        ];
        using var coordinator = new ControlCoordinator(placements, forcedOffscreen, () => { });
        forcedEmpty.ForceDrawWhenOffscreen = true;
        forcedOffscreen.ForceDrawWhenOffscreen = true;

        var selected = coordinator.Capture().ForDrawing(new LogicalBounds(0, 0, 10, 10)).ToArray();
        Assert.That(selected, Has.Length.EqualTo(3));
        var selectedLabels = selected.Select(entry => entry.Drawing).OfType<LabelDrawing>().ToArray();
        Assert.That(selectedLabels.Select(drawing => drawing.Text), Is.EqualTo(new[] { "partial", "empty" }));
        Assert.That(selectedLabels.All(drawing => drawing.Foreground == RgbColor.White), Is.True);
        Assert.That(RequireDrawing<ButtonDrawing>(selected[2].Drawing).Caption, Is.EqualTo("forced"));
        Assert.That(selected.Select(entry => entry.ForceDrawWhenOffscreen), Is.EqualTo(new[] { false, true, true }));
    }

    [Test]
    public void LabelCapturesLiveFontConfigurationAndNotifiesVisualChanges()
    {
        var label = new Label { FontFamily = "Startup", FontSize = 20 };
        var count = 0;
        var button = new Button();
        using var coordinator = new ControlCoordinator(
            [new ControlPlacement(label, new LogicalBounds(0, 0, 20, 20)), new ControlPlacement(button, new LogicalBounds(30, 0, 20, 20))],
            button, () => count++);

        label.FontFamily = "Later";
        label.FontSize = 30;
        var afterFontChanges = count;
        var fontSnapshot = RequireDrawing<LabelDrawing>(coordinator.Capture().Controls[0].Drawing);
        Assert.That(fontSnapshot.FontFamily, Is.EqualTo("Later"));
        Assert.That(fontSnapshot.FontSize, Is.EqualTo(30));
        label.Text = "hello";
        label.Foreground = new RgbColor(8, 9, 10);
        var afterContentChanges = count;
        label.ForceDrawWhenOffscreen = true;
        var afterForceDrawChange = count;
        label.ForceDrawWhenOffscreen = true;
        Assert.That(afterFontChanges, Is.GreaterThan(0));
        Assert.That(afterContentChanges, Is.GreaterThan(afterFontChanges));
        Assert.That(afterForceDrawChange, Is.GreaterThan(afterContentChanges));
        Assert.That(count, Is.EqualTo(afterForceDrawChange));
        var snapshot = RequireDrawing<LabelDrawing>(coordinator.Capture().Controls[0].Drawing);
        Assert.That(snapshot.Text, Is.EqualTo("hello"));
        Assert.That(snapshot.FontFamily, Is.EqualTo("Later"));
        Assert.That(snapshot.FontSize, Is.EqualTo(30));
        Assert.That(snapshot.Foreground, Is.EqualTo(new RgbColor(8, 9, 10)));

        coordinator.Dispose();
        var detachedSnapshot = RequireDrawing<LabelDrawing>(label.CaptureDrawing());
        Assert.That(detachedSnapshot.Text, Is.EqualTo("hello"));
        Assert.That(detachedSnapshot.FontFamily, Is.EqualTo("Later"));
        Assert.That(detachedSnapshot.FontSize, Is.EqualTo(30));
        Assert.That(detachedSnapshot.Foreground, Is.EqualTo(new RgbColor(8, 9, 10)));
    }

    [Test]
    public void RectangleNotifiesOnlyForChangedColour()
    {
        var rectangle = new Gubb.Controls.Rectangle { Colour = new RgbColor(1, 2, 3) };
        var button = new Button();
        var count = 0;
        using var coordinator = new ControlCoordinator(
            [new ControlPlacement(rectangle, new LogicalBounds(0, 0, 10, 10)), new ControlPlacement(button, new LogicalBounds(20, 0, 10, 10))],
            button, () => count++);

        rectangle.Colour = new RgbColor(1, 2, 3);
        Assert.That(count, Is.Zero);
        rectangle.Colour = new RgbColor(4, 5, 6);
        rectangle.Colour = new RgbColor(4, 5, 6);
        Assert.That(count, Is.EqualTo(1));
    }

    [Test]
    public void TextBoxValidatesSingleLineUtf16AndInvalidAssignmentsPreserveValue()
    {
        var textBox = new TextBox { Text = "a z~" };
        var button = new Button();
        var changes = 0;
        using var coordinator = new ControlCoordinator(
            [new ControlPlacement(textBox, new LogicalBounds(0, 0, 40, 20)), new ControlPlacement(button, new LogicalBounds(50, 0, 20, 20))],
            button, () => changes++);

        textBox.Text = "a z~";
        Assert.That(changes, Is.Zero);
        textBox.Text = "café £ 😀";
        Assert.That(textBox.Text, Is.EqualTo("café £ 😀"));
        textBox.Text = "a z~";
        Assert.That(changes, Is.EqualTo(2));
        foreach (var invalid in new[] { "line\nbreak", "\t", "\u2028", "\u2029", "\ud800" })
        {
            Assert.That(() => textBox.Text = invalid, Throws.ArgumentException);
            Assert.That(textBox.Text, Is.EqualTo("a z~"));
        }
        Assert.That(() => textBox.Text = null!, Throws.ArgumentNullException);
        Assert.That(textBox.Text, Is.EqualTo("a z~"));
        Assert.That(changes, Is.EqualTo(2));
    }

    [Test]
    public void TextBoxSnapshotsEndEditingAndFocusLifecycleAreStable()
    {
        var textBox = new TextBox();
        var button = new Button("Go");
        var clicks = 0;
        button.Click += (_, _) => clicks++;
        using var coordinator = new ControlCoordinator(
        [
            new ControlPlacement(textBox, new LogicalBounds(0, 0, 50, 20)),
            new ControlPlacement(button, new LogicalBounds(60, 0, 30, 20))
        ], button, () => { });

        coordinator.SetKeyboardFocus(true);
        Assert.That(textBox.Text, Is.Empty);
        Assert.That(coordinator.PointerPressed(5, 5), Is.True);
        coordinator.PointerReleased(5, 5);
        Assert.That(coordinator.HasTextFocus, Is.True);
        coordinator.Backspace();
        Assert.That(textBox.Text, Is.Empty);
        coordinator.InputText("word ");
        var beforeDelete = coordinator.Capture();
        coordinator.Backspace();
        Assert.That(textBox.Text, Is.EqualTo("word"));
        Assert.That(RequireDrawing<TextBoxDrawing>(beforeDelete.Controls[0].Drawing).Text, Is.EqualTo("word "));
        coordinator.Backspace();
        Assert.That(textBox.Text, Is.EqualTo("wor"));

        coordinator.SpacePressed(isRepeat: false);
        coordinator.SpaceReleased();
        Assert.That(button.IsPressed, Is.False);
        Assert.That(clicks, Is.Zero);

        coordinator.SetKeyboardFocus(false);
        Assert.That(coordinator.HasTextFocus, Is.False);
        Assert.That(RequireDrawing<TextBoxDrawing>(coordinator.Capture().Controls[0].Drawing).HasFocus, Is.False);
        coordinator.InputText("ignored");
        Assert.That(textBox.Text, Is.EqualTo("wor"));
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.HasTextFocus, Is.True);
        Assert.That(RequireDrawing<TextBoxDrawing>(coordinator.Capture().Controls[0].Drawing).HasFocus, Is.True);

        Assert.That(coordinator.PointerPressed(65, 5), Is.True);
        Assert.That(coordinator.HasTextFocus, Is.False);
        coordinator.PointerReleased(65, 5);
        Assert.That(clicks, Is.EqualTo(1));
        Assert.That(coordinator.PointerPressed(5, 5), Is.True);
        Assert.That(coordinator.HasTextFocus, Is.True);
        Assert.That(textBox.Text, Is.EqualTo("wor"));
    }

    [Test]
    public void TextBoxFocusChangesCancelHeldSpaceAndMouseButtonActivation()
    {
        var textBox = new TextBox();
        var button = new Button();
        var clicks = 0;
        button.Click += (_, _) => clicks++;
        using var coordinator = new ControlCoordinator(
        [
            new ControlPlacement(textBox, new LogicalBounds(0, 0, 30, 20)),
            new ControlPlacement(button, new LogicalBounds(40, 0, 30, 20))
        ], button, () => { });
        coordinator.SetKeyboardFocus(true);

        coordinator.SpacePressed(isRepeat: false);
        Assert.That(coordinator.PointerPressed(5, 5), Is.True);
        coordinator.SpaceReleased();
        Assert.That(clicks, Is.Zero);
        Assert.That(button.IsPressed, Is.False);
        coordinator.PointerReleased(5, 5);

        Assert.That(coordinator.PointerPressed(45, 5), Is.True);
        Assert.That(button.IsPressed, Is.True);
        coordinator.SetKeyboardFocus(false);
        coordinator.PointerReleased(45, 5);
        Assert.That(button.IsPressed, Is.False);
        Assert.That(clicks, Is.Zero);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.PointerPressed(5, 5), Is.True);
        coordinator.PointerReleased(5, 5);
        Assert.That(coordinator.HasTextFocus, Is.True);
    }

    [Test]
    public void TextBoxHitTestingFollowsTheTopmostActionableControl()
    {
        var textBox = new TextBox();
        var button = new Button();
        using var coordinator = new ControlCoordinator(
        [
            new ControlPlacement(textBox, new LogicalBounds(0, 0, 20, 20)),
            new ControlPlacement(button, new LogicalBounds(0, 0, 20, 20))
        ], button, () => { });
        coordinator.SetKeyboardFocus(true);

        Assert.That(coordinator.PointerPressed(5, 5), Is.True);
        Assert.That(coordinator.HasTextFocus, Is.False);
        Assert.That(button.IsPressed, Is.True);
        coordinator.CancelInput();

        var upperTextBox = new TextBox();
        var lowerButton = new Button();
        using var reverse = new ControlCoordinator(
        [
            new ControlPlacement(lowerButton, new LogicalBounds(0, 0, 20, 20)),
            new ControlPlacement(upperTextBox, new LogicalBounds(0, 0, 20, 20))
        ], lowerButton, () => { });
        reverse.SetKeyboardFocus(true);
        Assert.That(reverse.PointerPressed(5, 5), Is.True);
        Assert.That(reverse.HasTextFocus, Is.True);
        Assert.That(lowerButton.IsPressed, Is.False);
    }

    [Test]
    public void TextBoxCanBeDetachedAndReusedWithItsValuePreserved()
    {
        var textBox = new TextBox { Text = "before" };
        var firstButton = new Button();
        var firstChanges = 0;
        var first = new ControlCoordinator(
            [new ControlPlacement(textBox, new LogicalBounds(0, 0, 20, 20)), new ControlPlacement(firstButton, new LogicalBounds(30, 0, 20, 20))],
            firstButton, () => firstChanges++);
        textBox.Text = "attached";
        first.Dispose();
        var firstChangesAfterDetach = firstChanges;
        textBox.Text = "detached";
        Assert.That(firstChanges, Is.EqualTo(firstChangesAfterDetach));

        var secondButton = new Button();
        using var second = new ControlCoordinator(
            [new ControlPlacement(textBox, new LogicalBounds(0, 0, 20, 20)), new ControlPlacement(secondButton, new LogicalBounds(30, 0, 20, 20))],
            secondButton, () => { });
        Assert.That(textBox.Text, Is.EqualTo("detached"));
        Assert.That(RequireDrawing<TextBoxDrawing>(second.Capture().Controls[0].Drawing).Text, Is.EqualTo("detached"));
    }

    [Test]
    public void TextBoxDrawingUsesNonnegativeBoundsForTinyControls()
    {
        var drawing = new TextBoxDrawing(string.Empty, string.Empty, HasFocus: true, RgbColor.White, 16, new RgbaColor(32, 32, 32, 255));
        var context = new RecordingDrawingContext();
        drawing.Draw(context, 10, 1.5);
        drawing.Draw(context, 0.75, 1);
        drawing.Draw(context, 0, 0);
        Assert.That(context.EditableLines, Has.Count.EqualTo(3));
        Assert.That(context.EditableLines.All(line => line.ShowCaret), Is.True);
        Assert.That(context.Fills.All(bounds => bounds.Width >= 0 && bounds.Height >= 0), Is.True);
    }

    [Test]
    public void MouseAndSpaceActivationRespectCapturePressReleaseAndCancellationRules()
    {
        var button = new Button("Go");
        var clicks = 0;
        button.Click += (_, _) => clicks++;
        using var coordinator = new ControlCoordinator([new ControlPlacement(button, new LogicalBounds(10, 10, 20, 20))], button, () => { });

        Assert.That(coordinator.PointerPressed(10, 10), Is.True);
        Assert.That(button.IsPressed, Is.True);
        Assert.That(coordinator.PointerPressed(15, 15), Is.False);
        coordinator.PointerMoved(30, 15);
        Assert.That(button.IsPressed, Is.False);
        coordinator.PointerMoved(29, 15);
        Assert.That(button.IsPressed, Is.True);
        coordinator.PointerReleased(30, 15);
        Assert.That(coordinator.HasMouseInteraction, Is.False);
        Assert.That(button.IsPressed, Is.False);
        Assert.That(clicks, Is.Zero);

        coordinator.PointerReleased(20, 20);
        Assert.That(clicks, Is.Zero);
        Assert.That(coordinator.PointerPressed(15, 15), Is.True);
        coordinator.PointerReleased(29, 29);
        Assert.That(clicks, Is.EqualTo(1));

        coordinator.SpacePressed(isRepeat: true);
        Assert.That(button.IsPressed, Is.False);
        coordinator.SpacePressed(isRepeat: false);
        coordinator.SpacePressed(isRepeat: false);
        Assert.That(button.IsPressed, Is.True);
        coordinator.PointerPressed(15, 15);
        coordinator.SpaceReleased();
        Assert.That(button.IsPressed, Is.True);
        Assert.That(clicks, Is.EqualTo(1));
        coordinator.PointerReleased(15, 15);
        Assert.That(clicks, Is.EqualTo(2));
        coordinator.SpacePressed(isRepeat: false);
        coordinator.SpaceReleased();
        Assert.That(clicks, Is.EqualTo(3));
        coordinator.SpaceReleased();
        Assert.That(clicks, Is.EqualTo(3));

        coordinator.PointerPressed(15, 15);
        coordinator.CancelInput();
        Assert.That(button.IsPressed, Is.False);
        Assert.That(clicks, Is.EqualTo(3));
    }

    [Test]
    public void SpaceCancellationAndRepeatsRequireANewPressBeforeActivation()
    {
        var button = new Button();
        var clicks = 0;
        button.Click += (_, _) => clicks++;
        using var coordinator = new ControlCoordinator([new ControlPlacement(button, new LogicalBounds(0, 0, 10, 10))], button, () => { });

        coordinator.SpacePressed(isRepeat: false);
        coordinator.SpacePressed(isRepeat: true);
        Assert.That(button.IsPressed, Is.True);
        coordinator.CancelInput();
        coordinator.SpaceReleased();
        Assert.That(button.IsPressed, Is.False);
        Assert.That(clicks, Is.Zero);

        coordinator.SpacePressed(isRepeat: true);
        coordinator.SpaceReleased();
        Assert.That(button.IsPressed, Is.False);
        Assert.That(clicks, Is.Zero);

        coordinator.SpacePressed(isRepeat: false);
        coordinator.SpaceReleased();
        coordinator.SpaceReleased();
        Assert.That(button.IsPressed, Is.False);
        Assert.That(clicks, Is.EqualTo(1));
    }

    [Test]
    public void MouseOwnershipIgnoresSpaceUntilTheMouseInteractionEnds()
    {
        var button = new Button();
        var clicks = 0;
        button.Click += (_, _) => clicks++;
        using var coordinator = new ControlCoordinator([new ControlPlacement(button, new LogicalBounds(0, 0, 10, 10))], button, () => { });

        Assert.That(coordinator.PointerPressed(5, 5), Is.True);
        Assert.That(button.IsPressed, Is.True);
        coordinator.SpacePressed(isRepeat: false);
        Assert.That(button.IsPressed, Is.True);
        coordinator.SpaceReleased();
        Assert.That(button.IsPressed, Is.True);
        Assert.That(coordinator.HasMouseInteraction, Is.True);
        coordinator.PointerReleased(5, 5);
        coordinator.SpaceReleased();
        Assert.That(coordinator.HasMouseInteraction, Is.False);
        Assert.That(clicks, Is.EqualTo(1));
    }

    [Test]
    public void HitTestingUsesReverseOrderAndNonButtonsPassThrough()
    {
        var lower = new Button("lower");
        var upper = new Button("upper");
        var label = new Label();
        using var coordinator = new ControlCoordinator(
        [
            new ControlPlacement(lower, new LogicalBounds(0, 0, 30, 30)),
            new ControlPlacement(label, new LogicalBounds(0, 0, 30, 30)),
            new ControlPlacement(upper, new LogicalBounds(0, 0, 30, 30))
        ], upper, () => { });

        Assert.That(coordinator.PointerPressed(5, 5), Is.True);
        Assert.That(upper.IsPressed, Is.True);
        Assert.That(lower.IsPressed, Is.False);
        coordinator.CancelInput();
        Assert.That(coordinator.PointerPressed(5, 5), Is.True);
        coordinator.Dispose();
        Assert.That(upper.IsPressed, Is.False);
    }

    [Test]
    public void LabelOverlayPassesPointerThroughToButtonBelowIt()
    {
        var button = new Button("under label");
        var label = new Label();
        var clicks = 0;
        button.Click += (_, _) => clicks++;
        using var coordinator = new ControlCoordinator(
        [
            new ControlPlacement(button, new LogicalBounds(0, 0, 30, 30)),
            new ControlPlacement(label, new LogicalBounds(0, 0, 30, 30))
        ], button, () => { });

        Assert.That(coordinator.PointerPressed(5, 5), Is.True);
        Assert.That(button.IsPressed, Is.True);
        coordinator.PointerReleased(5, 5);
        Assert.That(clicks, Is.EqualTo(1));

        var associatedTarget = new Button("label target");
        var associatedOverlay = new Label { Target = associatedTarget };
        var associatedUnderlying = new Button("under associated label");
        var targetClicks = 0;
        associatedTarget.Click += (_, _) => targetClicks++;
        using var associatedCoordinator = new ControlCoordinator(
        [
            new ControlPlacement(associatedUnderlying, new LogicalBounds(0, 0, 30, 30)),
            new ControlPlacement(associatedOverlay, new LogicalBounds(0, 0, 30, 30)),
            new ControlPlacement(associatedTarget, new LogicalBounds(40, 0, 20, 20))
        ], associatedTarget, () => { });
        Assert.That(associatedCoordinator.PointerPressed(5, 5), Is.True);
        associatedCoordinator.PointerReleased(5, 5);
        Assert.That(targetClicks, Is.EqualTo(1));
        Assert.That(associatedUnderlying.IsPressed, Is.False);
    }

    [Test]
    public void DetachingStopsOldInvalidationAndControlsRemainReusable()
    {
        var label = new Label { Text = "kept" };
        var firstButton = new Button();
        var firstNotifications = 0;
        var firstCoordinator = new ControlCoordinator(
            [new ControlPlacement(label, new LogicalBounds(0, 0, 10, 10)), new ControlPlacement(firstButton, new LogicalBounds(20, 0, 10, 10))],
            firstButton, () => firstNotifications++);
        label.Text = "first attachment";
        firstCoordinator.Dispose();
        var firstNotificationsAfterDetach = firstNotifications;

        label.Text = "detached value";
        Assert.That(firstNotifications, Is.EqualTo(firstNotificationsAfterDetach));
        var secondButton = new Button();
        var secondNotifications = 0;
        using var secondCoordinator = new ControlCoordinator(
            [new ControlPlacement(label, new LogicalBounds(0, 0, 10, 10)), new ControlPlacement(secondButton, new LogicalBounds(20, 0, 10, 10))],
            secondButton, () => secondNotifications++);
        Assert.That(label.Text, Is.EqualTo("detached value"));
        var secondNotificationsBeforeChange = secondNotifications;
        label.Text = "second attachment";
        Assert.That(secondNotifications, Is.GreaterThan(secondNotificationsBeforeChange));
    }

    [Test]
    public void ConstructorRejectsInvalidMembershipAndAlreadyAttachedControls()
    {
        var button = new Button();
        Assert.That(() => new ControlCoordinator([], button, () => { }), Throws.ArgumentException);
        Assert.That(() => new ControlCoordinator([default], button, () => { }), Throws.ArgumentException);
        Assert.That(() => new ControlCoordinator([new ControlPlacement(button, new LogicalBounds(0, 0, 1, 1)), new ControlPlacement(button, new LogicalBounds(0, 0, 1, 1))], button, () => { }), Throws.ArgumentException);
        var otherButton = new Button();
        Assert.That(() => new ControlCoordinator([new ControlPlacement(button, new LogicalBounds(0, 0, 1, 1))], otherButton, () => { }), Throws.ArgumentException);
        Assert.That(() => new ControlCoordinator([new ControlPlacement(new Label(), new LogicalBounds(0, 0, 1, 1))], new Label(), () => { }), Throws.ArgumentException);

        var first = new Button();
        var second = new Button();
        using var existing = new ControlCoordinator([new ControlPlacement(first, new LogicalBounds(0, 0, 1, 1))], first, () => { });
        Assert.That(() => new ControlCoordinator([new ControlPlacement(second, new LogicalBounds(0, 0, 1, 1)), new ControlPlacement(first, new LogicalBounds(1, 0, 1, 1))], second, () => { }), Throws.InvalidOperationException);
        Assert.That(second.IsPressed, Is.False);
        using var afterFailure = new ControlCoordinator([new ControlPlacement(second, new LogicalBounds(0, 0, 1, 1))], second, () => { });
    }

    [Test]
    public void AttachedPropertiesAndClickEventAreOwnerThreadOnly()
    {
        var button = new Button();
        var label = new Label();
        var textBox = new TextBox();
        var rectangle = new Gubb.Controls.Rectangle();
        using var coordinator = new ControlCoordinator(
        [
            new ControlPlacement(button, new LogicalBounds(0, 0, 1, 1)),
            new ControlPlacement(label, new LogicalBounds(1, 0, 1, 1)),
            new ControlPlacement(rectangle, new LogicalBounds(2, 0, 1, 1)),
            new ControlPlacement(textBox, new LogicalBounds(3, 0, 1, 1))
        ], button, () => { });
        Action[] accesses =
        [
            () => _ = button.Caption,
            () => _ = button.IsPressed,
            () => _ = button.ForceDrawWhenOffscreen,
            () => button.ForceDrawWhenOffscreen = true,
            () => button.Click += Handler,
            () => button.Click -= Handler,
            () => _ = label.Text,
            () => label.Text = "x",
            () => _ = textBox.Text,
            () => textBox.Text = "x",
            () => _ = label.FontFamily,
            () => label.FontFamily = "x",
            () => _ = label.FontSize,
            () => label.FontSize = 1,
            () => _ = label.Foreground,
            () => label.Foreground = RgbColor.White,
            () => _ = rectangle.Colour,
            () => rectangle.Colour = RgbColor.White,
            () => coordinator.Capture(),
            () => _ = coordinator.HasMouseInteraction,
            () => _ = coordinator.HasTextFocus,
            () => coordinator.SetKeyboardFocus(true),
            () => coordinator.InputText("x"),
            () => coordinator.Backspace(),
            () => coordinator.SpacePressed(false)
        ];
        foreach (var access in accesses)
            Assert.That(RunOnWorker(access), Is.TypeOf<InvalidOperationException>());

        static void Handler(object? sender, EventArgs args) { }
    }

    [Test]
    public void ClickDeliveryIsOrderedAndStopsWhenAHandlerThrows()
    {
        var button = new Button();
        var calls = new List<int>();
        button.Click += (_, _) => calls.Add(1);
        button.Click += (_, _) => { calls.Add(2); throw new ApplicationException(); };
        button.Click += (_, _) => calls.Add(3);
        using var coordinator = new ControlCoordinator([new ControlPlacement(button, new LogicalBounds(0, 0, 10, 10))], button, () => { });

        Assert.That(coordinator.PointerPressed(1, 1), Is.True);
        Assert.That(() => coordinator.PointerReleased(1, 1), Throws.TypeOf<ApplicationException>());
        Assert.That(calls, Is.EqualTo(new[] { 1, 2 }));
        Assert.That(button.IsPressed, Is.False);
        Assert.That(coordinator.HasMouseInteraction, Is.False);
    }

    private static Exception? RunOnWorker(Action action)
    {
        Exception? error = null;
        var worker = new Thread(() =>
        {
            try { action(); }
            catch (Exception exception) { error = exception; }
        });
        worker.Start();
        worker.Join();
        return error;
    }

    private static T RequireDrawing<T>(ControlDrawing? drawing) where T : ControlDrawing =>
        drawing is T expected ? expected : throw new InvalidOperationException($"Expected a {typeof(T).Name} in the captured frame.");

    private sealed class RecordingDrawingContext : IControlDrawingContext
    {
        internal List<LogicalBounds> Fills { get; } = [];
        internal List<(string Text, LogicalBounds Bounds, bool ShowCaret)> EditableLines { get; } = [];
        internal List<(PreparedTextLayout Layout, RgbColor Foreground, LogicalBounds Bounds, TextAlignment Alignment)> PreparedTexts { get; } = [];
        public IDisposable BeginControl(LogicalBounds bounds) => EmptyDisposable.Instance;
        public void FillRectangle(LogicalBounds bounds, RgbColor colour) => Fills.Add(bounds);
        public void DrawText(string text, string? fontFamily, double fontSize, RgbColor foreground, LogicalBounds bounds,
            object? fontFamilyRequestIdentity = null, TextAlignment alignment = TextAlignment.Left, FontWeight fontWeight = FontWeight.Normal,
            bool verticalCenter = false) { }
        public void DrawPreparedText(PreparedTextLayout layout, RgbColor foreground, LogicalBounds bounds,
            TextAlignment alignment = TextAlignment.Left) => PreparedTexts.Add((layout, foreground, bounds, alignment));
        public void DrawEditableTextLine(string text, double fontSize, RgbColor foreground, LogicalBounds bounds, bool showCaret,
            string? fontFamily = null, FontWeight fontWeight = FontWeight.Normal) =>
            EditableLines.Add((text, bounds, showCaret));

        private sealed class EmptyDisposable : IDisposable
        {
            internal static readonly EmptyDisposable Instance = new();
            public void Dispose() { }
        }
    }
}
