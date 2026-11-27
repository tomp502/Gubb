using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class CaretDamageCaptureCoverageTests
{
    [Test]
    public void Caret_only_arrow_movement_captures_exact_damage_owner_and_visual_serial()
    {
        using var fixture = new TextBoxFixture("abcd");
        using ControlFrame before = fixture.Coordinator.Capture();
        Assert.That(fixture.Coordinator.HasTextBoxFocus, Is.True);
        Assert.That(fixture.TextBox.Caret, Is.EqualTo(4));

        Assert.That(fixture.Coordinator.EditorKeyPressed(EditorKey.Left, shift: false, control: false), Is.True);
        Assert.That(fixture.TextBox.Caret, Is.EqualTo(3));

        using ControlFrame after = fixture.Coordinator.Capture();
        CaretDamageCandidate candidate = after.CaretDamage!.Value;
        Assert.That(candidate.Control, Is.SameAs(fixture.TextBox));
        Assert.That(candidate.AttachmentVersion, Is.EqualTo(fixture.TextBox.AttachmentVersion));
        Assert.That(candidate.OldCaret, Is.EqualTo(4));
        Assert.That(candidate.NewCaret, Is.EqualTo(3));
        Assert.That(candidate.VisualSerial, Is.EqualTo(after.VisualSerial));
        Assert.That(after.VisualSerial, Is.GreaterThan(before.VisualSerial));
        Assert.That(before.CaretDamage, Is.Null);
    }

    [Test]
    public void Subsequent_caret_movement_replaces_candidate_with_current_serial_and_positions()
    {
        using var fixture = new TextBoxFixture("abcd");
        fixture.Coordinator.EditorKeyPressed(EditorKey.Left, shift: false, control: false);
        using ControlFrame first = fixture.Coordinator.Capture();
        CaretDamageCandidate firstCandidate = first.CaretDamage!.Value;

        fixture.Coordinator.EditorKeyPressed(EditorKey.Left, shift: false, control: false);

        using ControlFrame second = fixture.Coordinator.Capture();
        CaretDamageCandidate secondCandidate = second.CaretDamage!.Value;
        Assert.That(secondCandidate.Control, Is.SameAs(fixture.TextBox));
        Assert.That(secondCandidate.OldCaret, Is.EqualTo(3));
        Assert.That(secondCandidate.NewCaret, Is.EqualTo(2));
        Assert.That(secondCandidate.VisualSerial, Is.EqualTo(second.VisualSerial));
        Assert.That(secondCandidate.VisualSerial, Is.GreaterThan(firstCandidate.VisualSerial));
        Assert.That(first.CaretDamage, Is.EqualTo(firstCandidate), "previously captured frames remain immutable");
    }

    [Test]
    public void Selection_visual_mutation_invalidates_caret_only_damage_candidate()
    {
        using var fixture = new TextBoxFixture("abcd");
        fixture.Coordinator.EditorKeyPressed(EditorKey.Left, shift: false, control: false);
        using ControlFrame beforeSelection = fixture.Coordinator.Capture();
        Assert.That(beforeSelection.CaretDamage, Is.Not.Null);

        fixture.TextBox.Select(0, 2);

        using ControlFrame selected = fixture.Coordinator.Capture();
        Assert.That(selected.CaretDamage, Is.Null);
        Assert.That(selected.VisualSerial, Is.GreaterThan(beforeSelection.VisualSerial));
    }

    [Test]
    public void Focus_loss_invalidates_caret_only_damage_candidate()
    {
        using var fixture = new TextBoxFixture("abcd");
        fixture.Coordinator.EditorKeyPressed(EditorKey.Left, shift: false, control: false);
        using (ControlFrame beforeFocusLoss = fixture.Coordinator.Capture())
            Assert.That(beforeFocusLoss.CaretDamage, Is.Not.Null);

        fixture.Coordinator.SetKeyboardFocus(false);

        using ControlFrame unfocused = fixture.Coordinator.Capture();
        Assert.That(unfocused.CaretDamage, Is.Null);
        Assert.That(((TextBoxDrawing)unfocused.Controls.Single(control => control.Origin is TextBox).Drawing!).HasFocus, Is.False);
    }

    [Test]
    public void Text_change_after_caret_movement_invalidates_caret_only_damage_candidate()
    {
        using var fixture = new TextBoxFixture("abcd");
        fixture.Coordinator.EditorKeyPressed(EditorKey.Left, shift: false, control: false);
        using (ControlFrame beforeTextChange = fixture.Coordinator.Capture())
            Assert.That(beforeTextChange.CaretDamage, Is.Not.Null);

        fixture.TextBox.Text = "replacement";

        using ControlFrame changed = fixture.Coordinator.Capture();
        Assert.That(changed.CaretDamage, Is.Null);
    }

    private sealed class TextBoxFixture : IDisposable
    {
        internal TextBox TextBox { get; }
        internal ControlCoordinator Coordinator { get; }

        internal TextBoxFixture(string text)
        {
            TextBox = new TextBox { Text = text };
            var spaceTarget = new Button("Action");
            Coordinator = new ControlCoordinator(
                [new ControlPlacement(TextBox, new LogicalBounds(0, 0, 120, 24)),
                    new ControlPlacement(spaceTarget, new LogicalBounds(130, 0, 40, 24))], spaceTarget, static () => { });
            Coordinator.SetKeyboardFocus(true);
            Assert.That(Coordinator.SetKeyboardTarget(TextBox), Is.True);
            Coordinator.Update(new LogicalBounds(0, 0, 180, 40));
        }

        public void Dispose() => Coordinator.Dispose();
    }
}
