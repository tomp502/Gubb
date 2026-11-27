using Gubb.Controls;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class DropDownSessionTests
{
    private static readonly LogicalBounds Content = new(0, 0, 500, 400);
    private static readonly LogicalBounds OwnerBounds = new(20, 20, 160, 36);

    private sealed class Harness : IDisposable
    {
        internal DropDownList Owner { get; } = new([
            new DropDownOption("Alpha", "alpha"),
            new DropDownOption("Beta", "beta"),
            new DropDownOption("Gamma", "gamma")
        ], 0);
        internal ControlCoordinator Coordinator { get; }
        internal DropDownOpenRequest Request { get; }
        internal DropDownListSession Session { get; }

        internal Harness()
        {
            Coordinator = new([new ControlPlacement(Owner, OwnerBounds)], null, () => { });
            Coordinator.Update(Content, _ => [new ControlPlacement(Owner, OwnerBounds)]);
            Assert.That(Coordinator.SetKeyboardTarget(Owner), Is.True);
            Coordinator.SetKeyboardFocus(true);
            Assert.That(Coordinator.TryGetDisplayPlacement(Owner, out LogicalBounds actualBounds, out LogicalBounds actualClip), Is.True);
            Request = new(Owner, Coordinator, DropDownInvocation.Pointer, actualBounds, actualClip,
                Coordinator.KeyboardFocusRevision);
            Assert.That(Coordinator.IsDropDownRequestCurrent(Request), Is.True);
            Session = new(Request, null, null, () => { });
        }

        internal DropDownOperationContext Context() => new(Coordinator, Content, true, 1,
            () => new(true, true, true, false, false, true, 1),
            () => Coordinator.Update(Content, _ => [new ControlPlacement(Owner, OwnerBounds)]),
            () => { }, () => { }, () => { });

        internal void Open()
        {
            Assert.That(Session.TryOpen(Context()), Is.EqualTo(DropDownOpenResult.Opened));
        }

        public void Dispose()
        {
            Session.Dispose();
            Request.Dispose();
            Coordinator.Dispose();
        }
    }

    [Test]
    public void DropdownSessionOpensAndCommitsKeyboardSelection()
    {
        using var fixture = new Harness();
        fixture.Open();
        Assert.That(fixture.Session.IsOpen, Is.True);

        DropDownRouteResult next = fixture.Session.RouteKey(fixture.Context(), DropDownKey.Down, false);
        Assert.That(next.Route, Is.EqualTo(DropDownRoute.Consumed));
        DropDownRouteResult commit = fixture.Session.RouteKey(fixture.Context(), DropDownKey.Enter, false);
        Assert.That(commit.Route, Is.EqualTo(DropDownRoute.Commit));
        Assert.That(commit.Index, Is.EqualTo(1));
        Assert.That(commit.SessionVersion, Is.GreaterThan(0));
        Assert.That(fixture.Session.Commit(fixture.Context(), commit.Index, commit.SessionVersion), Is.True);
        Assert.That(fixture.Owner.SelectedIndex, Is.EqualTo(1));
        Assert.That(fixture.Session.IsOpen, Is.False);
    }

    [Test]
    public void DropdownEscapeDismissesWithoutChangingSelectionAndRestoresFocus()
    {
        using var fixture = new Harness();
        fixture.Open();
        Assert.That(fixture.Coordinator.CaptureMenuInputState().KeyboardFocused, Is.False);
        DropDownRouteResult escape = fixture.Session.RouteKey(fixture.Context(), DropDownKey.Escape, false);
        Assert.That(escape.Route, Is.EqualTo(DropDownRoute.Cancel));
        Assert.That(fixture.Session.Dismiss(fixture.Context(), restoreFocus: true), Is.True);
        Assert.That(fixture.Owner.SelectedIndex, Is.Zero);
        Assert.That(fixture.Coordinator.CaptureMenuInputState().KeyboardFocused, Is.True);
    }

    [Test]
    public void DropdownTypeAheadSelectsMatchingCaptionForCommit()
    {
        using var fixture = new Harness();
        fixture.Open();
        Assert.That(fixture.Session.RouteText(fixture.Context(), "ga"), Is.True);
        Assert.That(fixture.Session.TestingTentativeIndex, Is.EqualTo(2));
        DropDownRouteResult commit = fixture.Session.RouteKey(fixture.Context(), DropDownKey.Enter, false);
        Assert.That(commit.Route, Is.EqualTo(DropDownRoute.Commit));
        Assert.That(fixture.Session.Commit(fixture.Context(), commit.Index, commit.SessionVersion), Is.True);
        Assert.That(fixture.Owner.SelectedIndex, Is.EqualTo(2));
    }

    [Test]
    public void DropdownRejectsStaleCommitVersionWithoutChangingSelection()
    {
        using var fixture = new Harness();
        fixture.Open();
        fixture.Session.RouteKey(fixture.Context(), DropDownKey.Down, false);
        DropDownRouteResult commit = fixture.Session.RouteKey(fixture.Context(), DropDownKey.Enter, false);
        Assert.That(commit.Route, Is.EqualTo(DropDownRoute.Commit));
        Assert.That(fixture.Session.Commit(fixture.Context(), commit.Index, commit.SessionVersion + 1), Is.False);
        Assert.That(fixture.Owner.SelectedIndex, Is.Zero);
    }
}
