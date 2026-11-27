using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class DatePickerOwnerRemovalCoverageTests
{
    private static readonly LogicalBounds Content = new(0, 0, 500, 400);
    private static readonly TextContentMeasurer MeasureText = (text, _, size, _, _, _) =>
        new TextContentMetrics(text.Length * size * 0.5, text.Length * size * 0.5, size * 1.2);

    [Test]
    public void RemovingOpenDatePickerReturnsKeyboardAuthorityToSurvivingEditor()
    {
        using var root = new UiRoot();
        var editor = new TextEditor { Text = "ab" };
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(220));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(80));
        var picker = Picker();
        root.Add(editor);
        root.Add(picker);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        coordinator.Update(Content);
        Assert.That(coordinator.SetKeyboardTarget(picker.Part), Is.True);
        coordinator.SetKeyboardFocus(true);
        using var session = OpenSession(picker, coordinator, out DropDownOperationContext context);
        Assert.That(session.IsOpen, Is.True);
        Assert.That(coordinator.CaptureMenuInputState().KeyboardFocused, Is.False);

        Assert.That(root.Remove(picker), Is.True);
        Assert.That(session.Observe(context), Is.False);
        coordinator.Update(Content);

        Assert.That(session.IsOpen, Is.False);
        Assert.That(coordinator.CaptureMenuInputState().KeyboardFocused, Is.True);
        Assert.That(coordinator.SetKeyboardTarget(editor), Is.True);
        editor.Select(editor.Text.Length, 0);
        Assert.That(coordinator.EditorKeyPressed(EditorKey.Backspace, false, false), Is.True);
        Assert.That(editor.Text, Is.EqualTo("a"));
    }

    [Test]
    public void RetiringRemovedPickerSuspensionDoesNotClearTheNewerOwnersSuspension()
    {
        using var root = new UiRoot();
        var removedPicker = Picker();
        var currentPicker = Picker();
        root.Add(removedPicker);
        root.Add(currentPicker);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        coordinator.Update(Content);
        Assert.That(coordinator.SetKeyboardTarget(removedPicker.Part), Is.True);
        coordinator.SetKeyboardFocus(true);
        using var oldSession = OpenSession(removedPicker, coordinator, out DropDownOperationContext oldContext);
        DropDownOpenRequest oldRequest = oldSession.Request!;
        Assert.That(oldSession.IsOpen, Is.True);

        Assert.That(root.Remove(removedPicker), Is.True);
        Assert.That(oldSession.Observe(oldContext), Is.False);
        Assert.That(oldSession.IsOpen, Is.False);
        coordinator.Update(Content);
        Assert.That(coordinator.SetKeyboardTarget(currentPicker.Part), Is.True);
        var newRequest = NewRequest(currentPicker, coordinator);
        using (newRequest)
        {
            Assert.That(newRequest.TrySuspendMainKeyboardFocus(), Is.True);
            Assert.That(coordinator.CaptureMenuInputState().KeyboardFocused, Is.False);

            coordinator.RetireDropDownKeyboardFocusSuspension(oldRequest);

            Assert.That(coordinator.TryRestoreDropDownKeyboardFocus(newRequest, out _), Is.True);
            Assert.That(coordinator.CaptureMenuInputState().KeyboardFocused, Is.True);
            Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(currentPicker.Part));
        }
    }

    private static DatePicker Picker()
    {
        var picker = new DatePicker(new DateOnly(2026, 11, 3));
        picker.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(160));
        picker.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(36));
        return picker;
    }

    private static DatePickerSession OpenSession(DatePicker picker, ControlCoordinator coordinator,
        out DropDownOperationContext context)
    {
        Assert.That(coordinator.TryGetDropDownOwnerPlacement(picker, out LogicalBounds bounds, out LogicalBounds clip), Is.True);
        var request = new DropDownOpenRequest(picker, coordinator, DropDownInvocation.Keyboard,
            bounds, clip, coordinator.KeyboardFocusRevision);
        var session = new DatePickerSession(request, null, MeasureText, static () => { });
        context = new DropDownOperationContext(coordinator, Content, true, 1,
            static () => new(true, true, true, false, false, true, 1),
            () => coordinator.Update(Content), static () => { }, static () => { }, static () => { });
        Assert.That(session.TryOpen(context), Is.EqualTo(DropDownOpenResult.Opened));
        return session;
    }

    private static DropDownOpenRequest NewRequest(DatePicker picker, ControlCoordinator coordinator)
    {
        Assert.That(coordinator.TryGetDropDownOwnerPlacement(picker, out LogicalBounds bounds, out LogicalBounds clip), Is.True);
        return new DropDownOpenRequest(picker, coordinator, DropDownInvocation.Keyboard,
            bounds, clip, coordinator.KeyboardFocusRevision);
    }
}
