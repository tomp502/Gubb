using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows.Input;
using Gubb.Controls;
using Gubb.Contracts.Hosting;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class ControlTests
{
    [TestCase(0, 1, 0)]
    [TestCase(0.2, 1, 1)]
    [TestCase(1, 1.25, 1)]
    [TestCase(1, 1.5, 2)]
    [TestCase(2.5, 1, 3)]
    [TestCase(1, 0, 0)]
    public void PositiveCaretWidthUsesOneSharedPhysicalPixelRule(double width, double scale, int expected)
    {
        Assert.That(DrawingPixelEdge.PositiveWidth(width, scale), Is.EqualTo(expected));
    }

    [Test]
    public void ButtonCommandRunsAfterClickAndUsesItsCurrentParameter()
    {
        var order = new List<string>();
        var button = new Button();
        var command = new RecordingCommand(
            parameter =>
            {
                order.Add($"CanExecute:{parameter}");
                return true;
            },
            parameter => order.Add($"Execute:{parameter}"));
        button.Command = new RecordingCommand(_ =>
        {
            order.Add("old CanExecute");
            return true;
        }, _ => order.Add("old Execute"));
        button.CommandParameter = "before";
        button.OwnerClick += (_, _) => order.Add("OwnerClick");
        button.Click += (_, _) =>
        {
            order.Add("Click");
            button.Command = command;
            button.CommandParameter = "current";
        };

        button.DispatchClick();

        Assert.That(order, Is.EqualTo(new[] { "OwnerClick", "Click", "CanExecute:current", "Execute:current" }));
    }

    [Test]
    public void ButtonCommandHonoursRefusalReplacementAndDisposalDuringActivation()
    {
        var order = new List<string>();
        var refused = new Button();
        refused.Command = new RecordingCommand(_ => { order.Add("refused CanExecute"); return false; },
            _ => order.Add("refused Execute"));
        refused.Click += (_, _) => order.Add("refused Click");
        Assert.That(refused.IsEnabled, Is.True);
        refused.DispatchClick();
        Assert.That(order, Is.EqualTo(new[] { "refused Click", "refused CanExecute" }));
        Assert.That(refused.IsEnabled, Is.True);

        order.Clear();
        var noCommand = new Button();
        noCommand.Click += (_, _) => order.Add("null-command Click");
        noCommand.DispatchClick();
        Assert.That(order, Is.EqualTo(new[] { "null-command Click" }));

        order.Clear();
        var replaced = new Button();
        var replacement = new RecordingCommand(_ =>
        {
            order.Add("replacement CanExecute");
            return true;
        },
            _ => order.Add("replacement Execute"));
        replaced.Command = new RecordingCommand(_ =>
        {
            order.Add("original CanExecute");
            replaced.Command = replacement;
            return true;
        }, _ =>
        {
            order.Add("original Execute");
        });
        replaced.DispatchClick();
        Assert.That(order, Is.EqualTo(new[] { "original CanExecute" }));

        order.Clear();
        var disposed = new Button();
        disposed.Command = new RecordingCommand(_ =>
        {
            order.Add("disposed CanExecute");
            return true;
        },
            _ => order.Add("disposed Execute"));
        disposed.Click += (_, _) =>
        {
            order.Add("disposed Click");
            disposed.Dispose();
        };
        disposed.DispatchClick();
        Assert.That(order, Is.EqualTo(new[] { "disposed Click" }));
    }

    private sealed class RecordingCommand(Func<object?, bool> canExecute, Action<object?> execute) : ICommand
    {
        public event EventHandler? CanExecuteChanged
        {
            add { }
            remove { }
        }

        public bool CanExecute(object? parameter) => canExecute(parameter);

        public void Execute(object? parameter) => execute(parameter);
    }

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
        var label = new Label { Text = "before", FontFamily = "Startup", FontSize = 18, Foreground = new RgbaColor(255, 255, 255, 255) };
        var rectangle = new Gubb.Controls.Rectangle { Colour = new RgbColor(1, 2, 3) };
        var button = new Button("Run");
        var initialButtonBackground = FrameworkStyleDefaults.ButtonNormalBackground.Value.Value;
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
        var pressedButtonBackground = FrameworkStyleDefaults.ButtonPressedBackground.Value.Value;
        button.LocalStyle.Set(StyleProperties.BackgroundColor, pressedButtonBackground);
        button.ForceDrawWhenOffscreen = true;

        Assert.That(frame.Controls, Has.Count.EqualTo(3));
        var labelSnapshot = RequireDrawing<LabelDrawing>(frame.Controls[0].Drawing);
        Assert.That(labelSnapshot.Text, Is.EqualTo("before"));
        Assert.That(labelSnapshot.FontFamily, Is.EqualTo("Startup"));
        Assert.That(labelSnapshot.FontSize, Is.EqualTo(18));
        Assert.That(labelSnapshot.Foreground, Is.EqualTo(new RgbaColor(255, 255, 255, 255)));
        Assert.That(frame.Controls[0].Bounds, Is.EqualTo(new LogicalBounds(0, 0, 100, 50)));
        Assert.That(frame.Controls[0].ForceDrawWhenOffscreen, Is.False);
        Assert.That(frame.Controls[1].Drawing, Is.EqualTo(new RectangleDrawing(new RgbaColor(1, 2, 3, 255))));
        var buttonSnapshot = RequireDrawing<ButtonDrawing>(frame.Controls[2].Drawing);
        Assert.That(buttonSnapshot.Caption, Is.EqualTo("Run"));
        Assert.That(buttonSnapshot.BackgroundColor, Is.EqualTo(initialButtonBackground));
        Assert.That(frame.Controls[2].ForceDrawWhenOffscreen, Is.False);

        var nextFrame = coordinator.Capture();
        var nextLabelSnapshot = RequireDrawing<LabelDrawing>(nextFrame.Controls[0].Drawing);
        Assert.That(nextLabelSnapshot.Text, Is.EqualTo("after"));
        Assert.That(nextLabelSnapshot.FontFamily, Is.EqualTo("Later"));
        Assert.That(nextLabelSnapshot.FontSize, Is.EqualTo(24));
        Assert.That(nextFrame.Controls[1].Drawing, Is.EqualTo(new RectangleDrawing(new RgbaColor(255, 255, 255, 255))));
        var nextButtonSnapshot = RequireDrawing<ButtonDrawing>(nextFrame.Controls[2].Drawing);
        Assert.That(nextButtonSnapshot.Caption, Is.EqualTo("Run"));
        Assert.That(nextButtonSnapshot.BackgroundColor, Is.EqualTo(pressedButtonBackground));
        Assert.That(pressedButtonBackground, Is.Not.EqualTo(initialButtonBackground));
        Assert.That(buttonSnapshot.BackgroundColor, Is.EqualTo(initialButtonBackground));
        Assert.That(nextFrame.Controls[2].ForceDrawWhenOffscreen, Is.True);
    }

    [Test]
    public void DrawClippedKeepsOrderCullsOffscreenAndEmptyBoundsAndAllowsForcedAttempts()
    {
        var partial = new Label { Text = "partial", Foreground = new RgbaColor(255, 255, 255, 255) };
        var edge = new Gubb.Controls.Rectangle();
        var forcedEmpty = new Label { Text = "empty", Foreground = new RgbaColor(255, 255, 255, 255) };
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

        using ControlFrame frame = coordinator.Capture();
        var context = new RecordingDrawingContext();
        int replayed = frame.DrawClipped(context, new LogicalBounds(0, 0, 10, 10), 0, 0,
            new LogicalBounds(0, 0, 10, 10));

        Assert.That(replayed, Is.EqualTo(3));
        Assert.That(context.Texts.Select(item => item.Text), Is.EqualTo(new[] { "partial", "empty", "forced" }));
        Assert.That(frame.Controls.Select(entry => entry.ForceDrawWhenOffscreen),
            Is.EqualTo(new[] { false, false, true, true }));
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
        label.Foreground = new RgbaColor(8, 9, 10, 255);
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
        Assert.That(snapshot.Foreground, Is.EqualTo(new RgbaColor(8, 9, 10, 255)));

        coordinator.Dispose();
        var detachedSnapshot = RequireDrawing<LabelDrawing>(label.CaptureDrawing());
        Assert.That(detachedSnapshot.Text, Is.EqualTo("hello"));
        Assert.That(detachedSnapshot.FontFamily, Is.EqualTo("Later"));
        Assert.That(detachedSnapshot.FontSize, Is.EqualTo(30));
        Assert.That(detachedSnapshot.Foreground, Is.EqualTo(new RgbaColor(8, 9, 10, 255)));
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
        Assert.DoesNotThrow(() => TextBox.ValidateSingleLineText("café £ 😀"));
        Assert.DoesNotThrow(() => TextBox.ValidateSingleLineText(string.Empty));
        Assert.That(() => TextBox.ValidateSingleLineText("line\nbreak"), Throws.ArgumentException);
        Assert.That(() => TextBox.ValidateSingleLineText("\ud800"), Throws.ArgumentException);
        Assert.That(() => TextBox.ValidateSingleLineText(null!), Throws.ArgumentNullException);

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
        Assert.That(coordinator.HandleFocusedKey(EditorKey.Backspace, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);
        Assert.That(textBox.Text, Is.Empty);
        coordinator.InputText("word ");
        var beforeDelete = coordinator.Capture();
        Assert.That(coordinator.HandleFocusedKey(EditorKey.Backspace, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);
        Assert.That(textBox.Text, Is.EqualTo("word"));
        Assert.That(RequireDrawing<TextBoxDrawing>(beforeDelete.Controls[0].Drawing).Text, Is.EqualTo("word "));
        Assert.That(coordinator.HandleFocusedKey(EditorKey.Backspace, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);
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
    public void External_clickable_card_owns_passive_content_but_not_edit_or_clipped_children()
    {
        var root = new UiRoot();
        var card = new DerivedClickableCard();
        Place(card, 10, 10, 180, 56);
        card.LocalStyle.Set(LayoutProperties.OverflowX, OverflowMode.Clip);
        card.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Clip);

        var photo = new Image();
        var name = new Label { Text = "Ada" };
        var clippedName = new Label { Text = "outside" };
        var edit = new Button("Edit");
        var disabledEdit = new Button("Disabled") { IsEnabled = false };
        Place(photo, 8, 8, 30, 30);
        Place(name, 48, 8, 70, 30);
        Place(edit, 120, 8, 40, 30);
        Place(disabledEdit, 164, 8, 20, 30);
        Place(clippedName, 168, 8, 40, 30);
        card.AddChild(photo);
        card.AddChild(name);
        card.AddChild(edit);
        card.AddChild(disabledEdit);
        card.AddChild(clippedName);
        root.AddChild(card);

        using var coordinator = new ControlCoordinator(root, static () => { });
        coordinator.Update(new LogicalBounds(0, 0, 220, 100));
        int openEvents = 0;
        int editEvents = 0;
        int disabledEditEvents = 0;
        EventHandler open = (_, _) => openEvents++;
        edit.Click += (_, _) => editEvents++;
        disabledEdit.Click += (_, _) => disabledEditEvents++;
        card.Click += open;
        Assert.That(coordinator.PointerPressed(33, 33), Is.True, "The Image is the physical down target.");
        coordinator.PointerReleased(93, 33);
        Assert.That((openEvents, card.OnClickCount), Is.EqualTo((1, 1)),
            "Releasing over the passive name completes the card action begun on its photo.");

        Assert.That(coordinator.PointerPressed(33, 33), Is.True);
        coordinator.PointerReleased(140, 33);
        Assert.That((openEvents, card.OnClickCount, editEvents), Is.EqualTo((1, 1, 0)),
            "Moving from the photo to the independent Edit cancels both actions.");

        Assert.That(coordinator.PointerPressed(140, 33), Is.True);
        coordinator.PointerReleased(140, 33);
        Assert.That((openEvents, card.OnClickCount, editEvents), Is.EqualTo((1, 1, 1)),
            "Edit invokes its own enabled action without opening the card.");

        coordinator.PointerPressed(174, 33);
        coordinator.PointerReleased(174, 33);
        coordinator.PointerPressed(195, 33);
        coordinator.PointerReleased(195, 33);
        Assert.That((openEvents, card.OnClickCount, editEvents, disabledEditEvents), Is.EqualTo((1, 1, 1, 0)),
            "A disabled Edit and the clipped part of a passive name cannot invoke the card.");

        Assert.That(coordinator.PointerPressed(33, 33), Is.True);
        card.Click -= open;
        card.Click += open;
        coordinator.PointerReleased(33, 33);
        Assert.That((openEvents, card.OnClickCount), Is.EqualTo((1, 1)),
            "Removing the final subscription retires the held action even when a new listener arrives before release.");

        Assert.That(coordinator.PointerPressed(93, 33), Is.True);
        coordinator.PointerReleased(93, 33);
        Assert.That((openEvents, card.OnClickCount), Is.EqualTo((2, 2)),
            "A fresh subscription and click work after the cancelled press.");
    }

    [Test]
    public void Associated_label_inside_clickable_card_invokes_only_its_control()
    {
        var root = new UiRoot();
        var card = new DerivedClickableCard(isClickable: true);
        Place(card, 0, 0, 150, 40);
        var label = new Label { Text = "Enabled", IsTabStop = true };
        var checkBox = new CheckBox { IsTabStop = true };
        label.Target = checkBox;
        Place(label, 8, 4, 70, 28);
        Place(checkBox, 92, 4, 24, 24);
        card.AddChild(label);
        card.AddChild(checkBox);
        root.AddChild(card);

        using var coordinator = new ControlCoordinator(root, static () => { });
        coordinator.SetKeyboardFocus(true);
        coordinator.Update(new LogicalBounds(0, 0, 170, 60));
        int cardEvents = 0;
        card.Click += (_, _) => cardEvents++;

        Assert.That(coordinator.PointerPressed(28, 18), Is.True);
        coordinator.PointerReleased(28, 18);

        Assert.That(checkBox.IsChecked, Is.True);
        Assert.That(cardEvents, Is.Zero,
            "An associated Label keeps its target action and does not fall through to the clickable card.");
        Assert.That(card.OnClickCount, Is.Zero);
    }

    [Test]
    public void Disabled_then_enabled_and_lost_capture_do_not_complete_a_stale_card_click()
    {
        var root = new UiRoot();
        var card = new DerivedClickableCard();
        Place(card, 0, 0, 100, 40);
        root.AddChild(card);
        using var coordinator = new ControlCoordinator(root, static () => { });
        coordinator.Update(new LogicalBounds(0, 0, 120, 60));
        int clicks = 0;
        card.Click += (_, _) => clicks++;

        Assert.That(coordinator.PointerPressed(20, 20), Is.True);
        card.IsEnabled = false;
        card.IsEnabled = true;
        coordinator.PointerReleased(20, 20);
        Assert.That((clicks, card.OnClickCount), Is.EqualTo((0, 0)),
            "Re-enabling the same element cannot revive the press that crossed a disable transition.");

        Assert.That(coordinator.PointerPressed(20, 20), Is.True);
        coordinator.CancelInput();
        coordinator.PointerReleased(20, 20);
        Assert.That((clicks, card.OnClickCount), Is.EqualTo((0, 0)),
            "Lost capture retires the press and its later release has no action.");

        Assert.That(coordinator.PointerPressed(20, 20), Is.True);
        coordinator.PointerReleased(20, 20);
        Assert.That((clicks, card.OnClickCount), Is.EqualTo((1, 1)),
            "The next independent click still completes after cancellation.");
    }

    [Test]
    public void External_clickable_card_keeps_its_intrinsic_action_after_unsubscribe_and_replacement()
    {
        var root = new UiRoot();
        var card = new DerivedClickableCard(isClickable: true);
        Place(card, 10, 10, 100, 48);
        root.AddChild(card);
        using var coordinator = new ControlCoordinator(root, static () => { });
        coordinator.Update(new LogicalBounds(0, 0, 140, 80));

        int events = 0;
        EventHandler handler = (_, _) => events++;
        card.Click += handler;
        card.Click -= handler;
        Assert.That(coordinator.PointerPressed(30, 30), Is.True);
        coordinator.PointerReleased(30, 30);
        Assert.That((events, card.OnClickCount), Is.EqualTo((0, 1)));

        var replacement = new DerivedClickableCard(isClickable: true);
        Place(replacement, 10, 10, 100, 48);
        Assert.That(coordinator.PointerPressed(30, 30), Is.True);
        root.RemoveChild(card);
        root.AddChild(replacement);
        coordinator.PointerReleased(30, 30);
        Assert.That(replacement.OnClickCount, Is.Zero,
            "A replacement at the same coordinates does not inherit the retired card's press.");

        Assert.That(coordinator.PointerPressed(30, 30), Is.True);
        coordinator.PointerReleased(30, 30);
        Assert.That(replacement.OnClickCount, Is.EqualTo(1), "The next press belongs to the replacement card.");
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
        var drawing = new TextBoxDrawing(string.Empty, string.Empty, HasFocus: true, new RgbaColor(255, 255, 255, 255), 16, new RgbaColor(32, 32, 32, 255));
        var context = new RecordingDrawingContext();
        drawing.Draw(context, 10, 1.5);
        drawing.Draw(context, 0.75, 1);
        drawing.Draw(context, 0, 0);
        Assert.That(context.EditableLines, Has.Count.EqualTo(3));
        Assert.That(context.EditableLines.All(line => line.ShowCaret), Is.True);
        Assert.That(context.Fills.All(bounds => bounds.Width >= 0 && bounds.Height >= 0), Is.True);
    }

    [Test]
    public void TextBoxDrawingCarriesSpacingThroughPlaceholderAndEditableFallbacks()
    {
        using var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var editor = new TextBox { Placeholder = "Enter text" };
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(80));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(30));
        editor.LocalStyle.Set(StyleProperties.LineHeight, LineHeight.Pixels(12.5));
        editor.LocalStyle.Set(StyleProperties.LetterSpacing, 0.25d);
        root.AddChild(editor);

        using var coordinator = new ControlCoordinator(root, static () => { });
        LogicalBounds viewport = new(0, 0, 100, 50);
        coordinator.Update(viewport);
        using ControlFrame styledFrame = coordinator.Capture();
        TextBoxDrawing styled = RequireDrawing<TextBoxDrawing>(styledFrame.Controls.Single().Drawing);
        var context = new RecordingDrawingContext();
        styled.Draw(context, 80, 30);
        Assert.That(styled.Spacing, Is.EqualTo(new TextSpacing(12.5, 0.25)));
        Assert.That(context.Texts.Single(), Is.EqualTo(("Enter text", styled.Spacing, true)));

        var fallback = new TextBoxDrawing("abc", string.Empty, false, new RgbaColor(255, 255, 255, 255), 10, null,
            FrameworkStyleDefaults.TextEditorSelectionBackgroundColorValue, Geometry: null, Spacing: styled.Spacing);
        fallback.Draw(context, 80, 30);
        Assert.That(context.EditableLines.Single().Spacing, Is.EqualTo(styled.Spacing));

        editor.LocalStyle.Set(StyleProperties.TextBoxPlaceholderItalic, false);
        coordinator.Update(viewport);
        using ControlFrame normalPlaceholderFrame = coordinator.Capture();
        TextBoxDrawing normalPlaceholder = RequireDrawing<TextBoxDrawing>(normalPlaceholderFrame.Controls.Single().Drawing);
        normalPlaceholder.Draw(context, 80, 30);
        Assert.That(context.Texts[^1], Is.EqualTo(("Enter text", styled.Spacing, false)));

        editor.LocalStyle.Set(StyleProperties.LineHeight, LineHeight.Normal);
        editor.LocalStyle.Set(StyleProperties.LetterSpacing, null);
        coordinator.Update(viewport);
        using ControlFrame resetFrame = coordinator.Capture();
        TextBoxDrawing reset = RequireDrawing<TextBoxDrawing>(resetFrame.Controls.Single().Drawing);
        Assert.That(reset.Spacing, Is.EqualTo(default(TextSpacing)));
        Assert.That(normalPlaceholder.HasSameNonCaretAppearance(reset), Is.False);
        Assert.That(styled.Spacing, Is.EqualTo(new TextSpacing(12.5, 0.25)));
    }

    [Test]
    public void AuthorResolvedTextBoxFrameWidthCapturesRoundedTextClipAndResetsToStock()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var editor = new TextBox { Placeholder = "Enter a value" };
        editor.AddClass("capture-editor");
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(60));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(30));
        root.AddChild(editor);

        using var coordinator = new ControlCoordinator(root, static () => { });
        LogicalBounds viewport = new(0, 0, 80, 40);
        coordinator.Update(viewport);
        using ControlFrame stockFrame = coordinator.Capture();
        var stock = RequireDrawing<TextBoxDrawing>(stockFrame.Controls.Single().Drawing);
        Assert.That(stock.FrameWidth, Is.EqualTo(1));
        Assert.That(stock.RoundedFrameContour, Is.Null);
        Assert.That(stock.RoundedContentClip, Is.Null);

        RgbColor placeholder = new(31, 71, 109);
        root.SetStyleSheets([new StyleSheet([
            new StyleRule(".capture-editor",
                new StyleDeclaration<ControlAppearance>(StyleProperties.Appearance, StyleValue<ControlAppearance>.From(ControlAppearance.Auto)),
                new StyleDeclaration<double>(StyleProperties.TextBoxFrameWidth, StyleValue<double>.From(5)),
                new StyleDeclaration<double>(StyleProperties.TextBoxTextInset, StyleValue<double>.From(2)),
                new StyleDeclaration<double>(StyleProperties.TextEditorCaretWidth, StyleValue<double>.From(3)),
                new StyleDeclaration<RgbColor?>(StyleProperties.TextEditorPlaceholderColor,
                    StyleValue<RgbColor?>.From(placeholder)),
                new StyleDeclaration<double>(StyleProperties.BorderRadius, StyleValue<double>.From(8)),
                new StyleDeclaration<double>(LayoutProperties.PaddingLeft, StyleValue<double>.From(0)),
                new StyleDeclaration<double>(LayoutProperties.PaddingTop, StyleValue<double>.From(0)),
                new StyleDeclaration<double>(LayoutProperties.PaddingRight, StyleValue<double>.From(0)),
                new StyleDeclaration<double>(LayoutProperties.PaddingBottom, StyleValue<double>.From(0)),
                new StyleDeclaration<LayoutLength>(LayoutProperties.BorderLeftWidth, StyleValue<LayoutLength>.From(LayoutLength.Pixels(0))),
                new StyleDeclaration<LayoutLength>(LayoutProperties.BorderTopWidth, StyleValue<LayoutLength>.From(LayoutLength.Pixels(0))),
                new StyleDeclaration<LayoutLength>(LayoutProperties.BorderRightWidth, StyleValue<LayoutLength>.From(LayoutLength.Pixels(0))),
                new StyleDeclaration<LayoutLength>(LayoutProperties.BorderBottomWidth, StyleValue<LayoutLength>.From(LayoutLength.Pixels(0))),
                new StyleDeclaration<LayoutLength>(LayoutProperties.Width,
                    StyleValue<LayoutLength>.From(LayoutLength.Pixels(60))),
                new StyleDeclaration<LayoutLength>(LayoutProperties.Height,
                    StyleValue<LayoutLength>.From(LayoutLength.Pixels(30))))
        ])]);
        coordinator.Update(viewport);
        using ControlFrame authoredFrame = coordinator.Capture();
        CapturedControl captured = authoredFrame.Controls.Single();
        var drawing = RequireDrawing<TextBoxDrawing>(captured.Drawing);
        Assert.That(editor.TryGetEffectiveStyle(StyleProperties.TextBoxFrameWidth,
            out EffectiveStyle<double> frameWidth), Is.True);
        Assert.That(frameWidth.Value, Is.EqualTo(5));
        Assert.That(frameWidth.Source.Origin, Is.EqualTo(StyleOrigin.Author));
        Assert.That(captured.Bounds, Is.EqualTo(new LogicalBounds(0, 0, 60, 30)));
        Assert.That(captured.RoundedClip, Is.EqualTo(Contour(0, 0, 60, 30, 8)));
        Assert.That(drawing.RoundedFrameContour, Is.EqualTo(Contour(0, 0, 60, 30, 8)));
        Assert.That(drawing.RoundedContentClip, Is.EqualTo(Contour(5, 5, 50, 20, 3)));
        Assert.That(drawing.GetTextContentPlacement(60, 30).Bounds, Is.EqualTo(new LogicalBounds(2, 5, 56, 20)));
        Assert.That(drawing.Placeholder, Is.EqualTo("Enter a value"));
        Assert.That(drawing.PlaceholderColor, Is.EqualTo(new RgbaColor(placeholder.R, placeholder.G, placeholder.B, 255)));
        Assert.That(drawing.CaretWidth, Is.EqualTo(3));

        root.SetStyleSheets([]);
        coordinator.Update(viewport);
        using ControlFrame resetFrame = coordinator.Capture();
        var reset = RequireDrawing<TextBoxDrawing>(resetFrame.Controls.Single().Drawing);
        Assert.That(reset.FrameWidth, Is.EqualTo(stock.FrameWidth));
        Assert.That(reset.TextInset, Is.EqualTo(stock.TextInset));
        Assert.That(reset.CaretWidth, Is.EqualTo(stock.CaretWidth));
        Assert.That(reset.PlaceholderColor, Is.EqualTo(stock.PlaceholderColor));
        Assert.That(reset.RoundedFrameContour, Is.Null);
        Assert.That(reset.RoundedContentClip, Is.Null);
        Assert.That(drawing.FrameWidth, Is.EqualTo(5), "An earlier captured drawing remains unchanged after author reset.");
        Assert.That(drawing.RoundedContentClip, Is.EqualTo(Contour(5, 5, 50, 20, 3)));

        static RoundedBoxContour Contour(double x, double y, double width, double height, double radius)
        {
            var corner = new RoundedCornerRadii(radius, radius);
            return new RoundedBoxContour(new LogicalBounds(x, y, width, height), corner, corner, corner, corner);
        }
    }

    [Test]
    public void BorderRadiiCreateIndependentCircularCornersAndNormaliseOverlaps()
    {
        var bounds = new LogicalBounds(0, 0, 30, 20);
        var radii = new BorderRadii(18, 12, 8, 4);

        RoundedBoxContour contour = RoundedBoxContour.FromRadii(bounds, radii);

        Assert.That(radii.IsUniform, Is.False);
        Assert.That(radii.IsRounded, Is.True);
        Assert.That(contour.TopLeft.Horizontal, Is.EqualTo(180d / 11).Within(1e-10));
        Assert.That(contour.TopRight.Horizontal, Is.EqualTo(120d / 11).Within(1e-10));
        Assert.That(contour.BottomRight.Horizontal, Is.EqualTo(80d / 11).Within(1e-10));
        Assert.That(contour.BottomLeft.Horizontal, Is.EqualTo(40d / 11).Within(1e-10));

        var uniform = new BorderRadii(7);
        Assert.That(uniform.IsUniform, Is.True);
        Assert.That(RoundedBoxContour.FromRadii(bounds, uniform),
            Is.EqualTo(RoundedBoxContour.FromUniformRadius(bounds, 7)));
        Assert.That(() => new BorderRadii(4, double.NaN, 2, 1),
            Throws.TypeOf<ArgumentOutOfRangeException>());
    }

    [Test]
    public void OppositeRoundedCornersBothExcludeTheirOwnQuadrants()
    {
        RoundedBoxContour contour = RoundedBoxContour.FromRadii(
            new LogicalBounds(0, 0, 100, 100), new BorderRadii(90, 0, 90, 0));

        Assert.That(contour.TryGetHorizontalSpan(85.5, out double left, out double right), Is.True);
        Assert.That(left, Is.LessThan(85.5), "The point remains inside the overlapping top-left ellipse.");
        Assert.That(right, Is.LessThan(85.5), "The bottom-right ellipse excludes the same point.");
    }

    [Test]
    public void ThreeStateSwitchCyclesThroughInputAndRefusesDisablingWhileIndeterminate()
    {
        var checkBox = new CheckBox { ThreeState = true, Appearance = CheckBoxAppearance.Switch };
        using var coordinator = new ControlCoordinator(
            [new ControlPlacement(checkBox, new LogicalBounds(0, 0, 40, 20))], checkBox, static () => { });
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(checkBox), Is.True);

        var stateChanges = new List<(CheckBoxCheckState Previous, CheckBoxCheckState Current, bool IsChecked)>();
        var checkedChanges = new List<bool>();
        checkBox.CheckStateChanged += (_, change) =>
            stateChanges.Add((change.PreviousState, change.CheckState, checkBox.IsChecked));
        checkBox.CheckedChanged += (_, change) => checkedChanges.Add(change.IsChecked);

        coordinator.SpacePressed(isRepeat: false);
        coordinator.SpaceReleased();
        Assert.That(checkBox.CheckState, Is.EqualTo(CheckBoxCheckState.Checked));

        coordinator.SpacePressed(isRepeat: false);
        coordinator.SpaceReleased();
        Assert.That(checkBox.CheckState, Is.EqualTo(CheckBoxCheckState.Indeterminate));
        Assert.That(checkBox.IsChecked, Is.True);
        Assert.That(() => checkBox.ThreeState = false, Throws.InvalidOperationException);
        Assert.That((checkBox.ThreeState, checkBox.CheckState), Is.EqualTo((true, CheckBoxCheckState.Indeterminate)));
        Assert.That(stateChanges, Has.Count.EqualTo(2));

        coordinator.SpacePressed(isRepeat: false);
        coordinator.SpaceReleased();
        Assert.That(checkBox.CheckState, Is.EqualTo(CheckBoxCheckState.Unchecked));
        Assert.That(checkBox.IsChecked, Is.False);
        Assert.That(stateChanges, Is.EqualTo(new[]
        {
            (CheckBoxCheckState.Unchecked, CheckBoxCheckState.Checked, true),
            (CheckBoxCheckState.Checked, CheckBoxCheckState.Indeterminate, true),
            (CheckBoxCheckState.Indeterminate, CheckBoxCheckState.Unchecked, false)
        }));
        Assert.That(checkedChanges, Is.EqualTo(new[] { true, false }));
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
        coordinator.PointerReleased(15, 15);
        Assert.That(button.IsPressed, Is.True);
        Assert.That(clicks, Is.EqualTo(2));
        coordinator.SpaceReleased();
        Assert.That(button.IsPressed, Is.False);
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

    [TestCase(false)]
    [TestCase(true)]
    public void LabelOverlayPointerHitHonoursClipWithoutChangingHover(bool associated)
    {
        var underlying = new Button("under label");
        var target = new Button("label target");
        var label = new Label { Target = associated ? target : null };
        var underlyingClicks = 0;
        var targetClicks = 0;
        underlying.Click += (_, _) => underlyingClicks++;
        target.Click += (_, _) => targetClicks++;
        using var coordinator = new ControlCoordinator(
        [
            new ControlPlacement(underlying, new LogicalBounds(0, 0, 30, 30)),
            new ControlPlacement(label, new LogicalBounds(0, 0, 30, 30), new LogicalBounds(0, 0, 10, 30)),
            new ControlPlacement(target, new LogicalBounds(40, 0, 20, 20))
        ], associated ? target : underlying, () => { });
        coordinator.Update(new LogicalBounds(0, 0, 80, 40));

        coordinator.PointerMoved(5, 5);
        Assert.That(label.IsHovered, Is.True);
        Assert.That(underlying.IsHovered, Is.False);
        Assert.That(coordinator.PointerPressed(5, 5), Is.True);
        Assert.That(underlying.IsPressed, Is.EqualTo(!associated));
        coordinator.PointerReleased(5, 5);
        Assert.That(underlyingClicks, Is.EqualTo(associated ? 0 : 1));
        Assert.That(targetClicks, Is.EqualTo(associated ? 1 : 0));
        Assert.That(underlying.IsPressed, Is.False);
        Assert.That(target.IsPressed, Is.False);
        Assert.That(coordinator.HasMouseInteraction, Is.False);

        coordinator.PointerMoved(25, 5);
        Assert.That(underlying.IsHovered, Is.True);
        Assert.That(label.IsHovered, Is.False);
        Assert.That(coordinator.PointerPressed(25, 5), Is.True);
        Assert.That(underlying.IsPressed, Is.True);
        coordinator.PointerReleased(25, 5);
        Assert.That(underlyingClicks, Is.EqualTo(associated ? 1 : 2));
        Assert.That(targetClicks, Is.EqualTo(associated ? 1 : 0));
        Assert.That(underlying.IsPressed, Is.False);
        Assert.That(target.IsPressed, Is.False);
        Assert.That(coordinator.HasMouseInteraction, Is.False);

        coordinator.PointerLeft();
        Assert.That(underlying.IsHovered, Is.False);
        Assert.That(label.IsHovered, Is.False);
        Assert.That(target.IsHovered, Is.False);
        Assert.That(underlying.IsPressed, Is.False);
        Assert.That(target.IsPressed, Is.False);
        Assert.That(coordinator.HasMouseInteraction, Is.False);
    }

    [Test]
    public void LabelAssociationFocusesAndActivatesOnlyTheCurrentTarget()
    {
        var root = new UiRoot();
        var checkBox = new CheckBox { IsTabStop = true };
        var textBox = new TextBox { Text = "retained text", IsTabStop = true };
        var label = new Label { Text = "Enable", Target = checkBox };
        Place(label, 0, 0, 60, 24);
        Place(checkBox, 70, 0, 24, 24);
        Place(textBox, 110, 0, 100, 24);
        root.AddChild(label);
        root.AddChild(checkBox);
        root.AddChild(textBox);
        using var coordinator = new ControlCoordinator(root, static () => { });
        coordinator.SetKeyboardFocus(true);
        coordinator.Update(new LogicalBounds(0, 0, 240, 40));
        Assert.That(coordinator.SetKeyboardTarget(textBox), Is.True);

        Assert.That(coordinator.PointerPressed(10, 10), Is.True);
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(textBox), "label press does not focus its target before release.");
        Assert.That(label.IsActive, Is.True, "the label itself owns the held active state.");
        Assert.That(checkBox.IsChecked, Is.False);
        Assert.That(checkBox.IsInputPressPressed, Is.False, "the associated check box is not the physical press target.");
        coordinator.PointerReleased(10, 10);
        Assert.That(checkBox.IsChecked, Is.True);
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(checkBox));
        Assert.That(label.IsActive, Is.False);

        Assert.That(coordinator.PointerPressed(10, 10), Is.True);
        label.Target = textBox;
        coordinator.PointerReleased(10, 10);
        Assert.That(checkBox.IsChecked, Is.True, "the replaced association cannot activate its old target twice.");
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(checkBox), "the retired mapping cannot focus the new editor.");

        Assert.That(coordinator.PointerPressed(10, 10), Is.True);
        coordinator.PointerReleased(10, 10);
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(textBox));
        Assert.That(textBox.Text, Is.EqualTo("retained text"));
        coordinator.PointerReleased(10, 10);
        Assert.That(textBox.Text, Is.EqualTo("retained text"));
        Assert.That(label.IsActive, Is.False);
    }

    [Test]
    public void Label_can_focus_a_rating_or_the_current_part_of_a_composite_without_activating_it()
    {
        var root = new UiRoot();
        var score = new Rating { Value = 2, IsTabStop = true };
        var scoreLabel = new Label { Text = "Score", Target = score };
        var peer = new TextBox { IsTabStop = true };
        Place(scoreLabel, 0, 0, 60, 24);
        Place(score, 70, 0, 120, 30);
        Place(peer, 200, 0, 100, 24);

        var search = new FocusPartComposite();
        search.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var editor = new TextBox { Text = "find", IsTabStop = true };
        var action = new Button("Run") { IsTabStop = true };
        Place(editor, 0, 40, 100, 24);
        Place(action, 110, 40, 60, 24);
        search.AddChild(editor);
        search.AddChild(action);
        search.FocusTarget = editor;
        var searchLabel = new Label { Text = "Search", Target = search };
        Place(searchLabel, 0, 80, 60, 24);

        root.AddChild(scoreLabel);
        root.AddChild(score);
        root.AddChild(peer);
        root.AddChild(searchLabel);
        root.AddChild(search);
        using var coordinator = new ControlCoordinator(root, static () => { });
        coordinator.SetKeyboardFocus(true);
        coordinator.Update(new LogicalBounds(0, 0, 320, 120));
        Assert.That(coordinator.SetKeyboardTarget(peer), Is.True);
        int actionClicks = 0;
        action.Click += (_, _) => actionClicks++;

        Assert.That(coordinator.PointerPressed(10, 10), Is.True);
        coordinator.PointerReleased(10, 10);
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(score));
        Assert.That(score.Value, Is.EqualTo(2), "Focusing a directly associated Rating does not commit a score.");

        Assert.That(coordinator.SetKeyboardTarget(peer), Is.True);
        Assert.That(coordinator.PointerPressed(10, 90), Is.True);
        search.FocusTarget = action;
        coordinator.PointerReleased(10, 90);
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(peer),
            "The old selected part is not used after the composite changes its focus target during the press.");
        Assert.That(actionClicks, Is.Zero, "A composite association focuses only; it does not invoke a selected Button.");

        Assert.That(coordinator.PointerPressed(10, 90), Is.True);
        coordinator.PointerReleased(10, 90);
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(action));
        Assert.That(actionClicks, Is.Zero);
    }

    [TestCase("disable")]
    [TestCase("detach")]
    public void LabelHeldCheckboxTargetRetiresOnDisableOrDetach(string invalidation)
    {
        var root = new UiRoot();
        var checkBox = new CheckBox { IsTabStop = true };
        var peer = new TextBox { Text = "retained text", IsTabStop = true };
        var label = new Label { Text = "Enable", Target = checkBox };
        Place(label, 0, 0, 60, 24);
        Place(checkBox, 70, 0, 24, 24);
        Place(peer, 110, 0, 100, 24);
        root.AddChild(label);
        root.AddChild(checkBox);
        root.AddChild(peer);
        using var coordinator = new ControlCoordinator(root, static () => { });
        coordinator.SetKeyboardFocus(true);
        coordinator.Update(new LogicalBounds(0, 0, 240, 40));
        Assert.That(coordinator.SetKeyboardTarget(peer), Is.True);
        int checkedChanges = 0;
        checkBox.CheckedChanged += (_, _) => checkedChanges++;

        Assert.That(coordinator.PointerPressed(10, 10), Is.True);
        Assert.That(label.IsActive, Is.True);
        Assert.That(checkBox.IsInputPressPressed, Is.False);
        if (invalidation == "disable") checkBox.IsEnabled = false;
        else Assert.That(root.RemoveChild(checkBox), Is.True);

        coordinator.PointerReleased(10, 10);
        Assert.That(checkBox.IsChecked, Is.False);
        Assert.That(checkedChanges, Is.Zero);
        Assert.That(label.IsActive, Is.False);
        Assert.That(coordinator.HasMouseInteraction, Is.False);
        Assert.That(coordinator.HasInputOwner, Is.False);
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(peer), "Invalidating the held target does not take focus from its peer.");

        if (invalidation == "disable") checkBox.IsEnabled = true;
        else
        {
            root.AddChild(checkBox);
            coordinator.Update(new LogicalBounds(0, 0, 240, 40));
        }
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(peer));
        Assert.That(coordinator.PointerPressed(10, 10), Is.True);
        Assert.That(label.IsActive, Is.True);
        Assert.That(checkBox.IsInputPressPressed, Is.False);
        coordinator.PointerReleased(10, 10);

        Assert.That(checkBox.IsChecked, Is.True);
        Assert.That(checkedChanges, Is.EqualTo(1));
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(checkBox));
        Assert.That(label.IsActive, Is.False);
        Assert.That(coordinator.HasInputOwner, Is.False);
        coordinator.PointerReleased(10, 10);
        Assert.That(checkBox.IsChecked, Is.True);
        Assert.That(checkedChanges, Is.EqualTo(1), "A duplicate release cannot repeat the fresh activation.");
    }

    [Test]
    public void LabelRadioActivationRequiresTheOriginalGroupSelectionRevision()
    {
        var root = new UiRoot();
        using var group = new RadioButtonGroup(root);
        var first = new RadioButton(group);
        var target = new RadioButton(group);
        var peer = new Button("peer") { IsTabStop = true };
        var label = new Label { Text = "Choose target", Target = target };
        Place(label, 0, 0, 70, 24);
        Place(first, 80, 0, 24, 24);
        Place(target, 110, 0, 24, 24);
        Place(peer, 150, 0, 60, 24);
        root.AddChild(label);
        root.AddChild(first);
        root.AddChild(target);
        root.AddChild(peer);
        group.SelectedButton = first;
        using var coordinator = new ControlCoordinator(root, static () => { });
        coordinator.SetKeyboardFocus(true);
        coordinator.Update(new LogicalBounds(0, 0, 240, 40));
        Assert.That(coordinator.SetKeyboardTarget(peer), Is.True);
        var changes = new List<(RadioButton? Old, RadioButton? New)>();
        group.SelectionChanged += (_, args) =>
        {
            changes.Add((args.OldButton, args.NewButton));
            if (ReferenceEquals(args.NewButton, target))
            {
                Assert.That(group.SelectedButton, Is.SameAs(target));
                Assert.That(coordinator.TestingFocusedControl, Is.SameAs(target));
            }
        };

        Assert.That(coordinator.PointerPressed(10, 10), Is.True);
        group.SelectedButton = null;
        group.SelectedButton = first;
        coordinator.PointerReleased(10, 10);
        Assert.That(group.SelectedButton, Is.SameAs(first));
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(peer));
        Assert.That(changes, Is.EqualTo(new (RadioButton? Old, RadioButton? New)[]
        {
            (first, null), (null, first)
        }));

        Assert.That(coordinator.PointerPressed(10, 10), Is.True);
        coordinator.PointerReleased(10, 10);
        Assert.That(group.SelectedButton, Is.SameAs(target));
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(target));
        coordinator.PointerReleased(10, 10);
        Assert.That(changes, Is.EqualTo(new (RadioButton? Old, RadioButton? New)[]
        {
            (first, null), (null, first), (first, target)
        }));
    }

    private static void Place(UiElement element, double x, double y, double width, double height)
    {
        element.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        element.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
        element.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(x));
        element.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(y));
        element.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width));
        element.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height));
    }

    private sealed class FocusPartComposite : UiElement
    {
        internal Control? FocusTarget { get; set; }

        protected override Control? GetFocusTarget() => FocusTarget;
    }

    private sealed class DerivedClickableCard : UiElement
    {
        internal DerivedClickableCard(bool isClickable = false) => IsClickable = isClickable;

        internal int OnClickCount { get; private set; }

        protected override void OnClick(EventArgs args)
        {
            OnClickCount++;
            base.OnClick(args);
        }
    }

    [Test]
    public void PassiveRectangleOverlayDoesNotPassPointerPressToButtonBelowIt()
    {
        var underlying = new Button("under rectangle");
        var rectangle = new Gubb.Controls.Rectangle();
        var clicks = 0;
        underlying.Click += (_, _) => clicks++;
        using var coordinator = new ControlCoordinator(
        [
            new ControlPlacement(underlying, new LogicalBounds(0, 0, 30, 30)),
            new ControlPlacement(rectangle, new LogicalBounds(0, 0, 30, 30))
        ], underlying, () => { });
        coordinator.Update(new LogicalBounds(0, 0, 80, 40));

        coordinator.PointerMoved(5, 5);
        Assert.That(rectangle.IsHovered, Is.True);
        Assert.That(underlying.IsHovered, Is.False);
        coordinator.PointerPressed(5, 5);
        Assert.That(underlying.IsPressed, Is.False);
        Assert.That(coordinator.HasMouseInteraction, Is.False);
        coordinator.PointerReleased(5, 5);
        Assert.That(underlying.IsPressed, Is.False);
        Assert.That(clicks, Is.Zero);
        Assert.That(coordinator.HasMouseInteraction, Is.False);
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
            () => label.Foreground = new RgbaColor(255, 255, 255, 255),
            () => _ = rectangle.Colour,
            () => rectangle.Colour = RgbColor.White,
            () => coordinator.Capture(),
            () => _ = coordinator.HasMouseInteraction,
            () => _ = coordinator.HasTextFocus,
            () => _ = coordinator.KeyboardFocusRevision,
            () => _ = coordinator.InputRevision,
            () => _ = coordinator.InteractionGeneration,
            () => coordinator.SetKeyboardFocus(true),
            () => coordinator.InputText("x"),
            () => coordinator.HandleFocusedKey(EditorKey.Backspace, repeat: false, shift: false, control: false,
                alt: false, super: false, shortcut: false),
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
        internal List<(string Text, TextSpacing Spacing, bool Italic)> Texts { get; } = [];
        internal List<(string Text, double FontSize, RgbaColor Foreground, LogicalBounds Bounds, bool ShowCaret,
            string? FontFamily, FontWeight FontWeight, RgbaColor CaretColour, double CaretWidth, TextSpacing Spacing)> EditableLines { get; } = [];
        internal List<(PreparedTextLayout Layout, RgbaColor Foreground, LogicalBounds Bounds, TextAlignment Alignment)> PreparedTexts { get; } = [];
        public IDisposable BeginControl(LogicalBounds bounds) => EmptyDisposable.Instance;
        public IDisposable BeginControl(LogicalBounds bounds, LogicalBounds clip) => EmptyDisposable.Instance;
        public void FillRectangle(LogicalBounds bounds, RgbColor colour) => Fills.Add(bounds);
        public void DrawPath(IRasterPath path, double offsetX, double offsetY, DrawingTransform? transform = null) =>
            throw new NotSupportedException("This control test recorder does not accept custom polyline drawing.");
        public void DrawText(string text, string? fontFamily, double fontSize, RgbaColor foreground, LogicalBounds bounds,
            object? fontFamilyRequestIdentity = null, TextAlignment alignment = TextAlignment.Left, FontWeight fontWeight = default,
            bool verticalCenter = false, TextSpacing spacing = default) => Texts.Add((text, spacing, false));
        public void DrawItalicText(string text, string? fontFamily, double fontSize, RgbaColor foreground, LogicalBounds bounds,
            object? fontFamilyRequestIdentity = null, TextAlignment alignment = TextAlignment.Left, FontWeight fontWeight = default,
            bool verticalCenter = false, TextSpacing spacing = default) => Texts.Add((text, spacing, true));
        public void DrawPreparedText(PreparedTextLayout layout, RgbaColor foreground, LogicalBounds bounds,
            TextAlignment alignment = TextAlignment.Left) => PreparedTexts.Add((layout, foreground, bounds, alignment));
        public void DrawEditableTextLine(string text, double fontSize, RgbaColor foreground, LogicalBounds bounds, bool showCaret,
            string? fontFamily, FontWeight fontWeight, RgbaColor caretColour, double caretWidth, TextSpacing spacing = default) =>
            EditableLines.Add((text, fontSize, foreground, bounds, showCaret, fontFamily, fontWeight, caretColour, caretWidth, spacing));
        public void DrawTextEditor(TextEditorGeometry geometry, string text, int anchor, int caret, double scrollX, double scrollY,
            RgbaColor foreground, RgbColor selectionBackground, LogicalBounds bounds, bool hasFocus,
            TextEditorHighlightingSnapshot? highlightingSnapshot, int caretVisualLine, RgbColor? selectedForeground,
            RgbaColor caretColour, double caretWidth) { }

        private sealed class EmptyDisposable : IDisposable
        {
            internal static readonly EmptyDisposable Instance = new();
            public void Dispose() { }
        }
    }
}
