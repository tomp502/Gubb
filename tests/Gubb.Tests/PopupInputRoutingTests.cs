using Gubb.Controls;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class PopupInputRoutingTests
{
    private static readonly LogicalBounds Content = new(0, 0, 500, 180);
    private static readonly LogicalBounds OwnerBounds = new(20, 20, 160, 36);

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
            Session = new(Target, _ => actions, () => null, () => { });
        }

        internal MenuOperationContext Context(double x = 30, double y = 30)
        {
            MenuHostFacts facts = new(true, true, true, false, false, true, 1);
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
        internal DropDownOpenRequest Request { get; }
        internal DropDownListSession Session { get; }

        internal DropDownHarness(string[] captions)
        {
            Owner = new(captions.Select(caption => new DropDownOption(caption, caption)).ToArray(), 0);
            Coordinator = new([new ControlPlacement(Owner, OwnerBounds)], null, () => { });
            Coordinator.Update(Content, _ => [new ControlPlacement(Owner, OwnerBounds)]);
            Assert.That(Coordinator.SetKeyboardTarget(Owner), Is.True);
            Coordinator.SetKeyboardFocus(true);
            Assert.That(Coordinator.TryGetDisplayPlacement(Owner, out LogicalBounds bounds, out LogicalBounds clip), Is.True);
            Request = new(Owner, Coordinator, DropDownInvocation.Pointer, bounds, clip, Coordinator.KeyboardFocusRevision);
            Session = new(Request, null, null, () => { });
        }

        internal DropDownOperationContext Context() => new(Coordinator, Content, true, 1,
            () => new(true, true, true, false, false, true, 1),
            () => Coordinator.Update(Content, _ => [new ControlPlacement(Owner, OwnerBounds)]),
            () => { }, () => { }, () => { });

        internal void Open() => Assert.That(Session.TryOpen(Context()), Is.EqualTo(DropDownOpenResult.Opened));

        public void Dispose()
        {
            Session.Dispose();
            Request.Dispose();
            Coordinator.Dispose();
        }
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

        Assert.That(fixture.Session.RoutePointer(fixture.Context(), DropDownPointerEvent.Press, left, x, y).Route,
            Is.EqualTo(DropDownRoute.Consumed));
        DropDownRouteResult mismatch = fixture.Session.RoutePointer(fixture.Context(), DropDownPointerEvent.Release, right, x, y);
        Assert.That(mismatch.Route, Is.EqualTo(DropDownRoute.Consumed));
        Assert.That(fixture.Owner.SelectedIndex, Is.Zero);
        DropDownRouteResult release = fixture.Session.RoutePointer(fixture.Context(), DropDownPointerEvent.Release, left, x, y);
        Assert.That(release.Route, Is.EqualTo(DropDownRoute.Commit));
        Assert.That(release.Index, Is.EqualTo(1));
        Assert.That(fixture.Session.Commit(fixture.Context(), release.Index, release.SessionVersion), Is.True);
        Assert.That(fixture.Owner.SelectedIndex, Is.EqualTo(1));
        Assert.That(fixture.Session.IsOpen, Is.False);
    }

    [Test]
    public void DropDownPointerReleaseOutsidePressedRowDoesNotCommit()
    {
        using var fixture = new DropDownHarness(["Alpha", "Beta", "Gamma"]);
        fixture.Open();
        LogicalBounds popup = fixture.Session.Bounds;
        var left = new MenuPointerButton(MenuPointerButtonKind.Left);
        fixture.Session.RoutePointer(fixture.Context(), DropDownPointerEvent.Press, left, popup.X + 20, popup.Y + 20);

        DropDownRouteResult release = fixture.Session.RoutePointer(fixture.Context(), DropDownPointerEvent.Release,
            left, popup.Right - 5, popup.Bottom - 5);

        Assert.That(release.Route, Is.EqualTo(DropDownRoute.Consumed));
        Assert.That(fixture.Session.IsOpen, Is.True);
        Assert.That(fixture.Owner.SelectedIndex, Is.Zero);
    }

    [Test]
    public void DropDownPageDownMovesTentativeSelectionByVisiblePage()
    {
        using var fixture = new DropDownHarness(Enumerable.Range(0, 12).Select(i => $"Choice {i}").ToArray());
        fixture.Open();

        DropDownRouteResult page = fixture.Session.RouteKey(fixture.Context(), DropDownKey.PageDown, repeat: false);

        Assert.That(page.Route, Is.EqualTo(DropDownRoute.Consumed));
        Assert.That(fixture.Session.TestingTentativeIndex, Is.GreaterThan(0));
        Assert.That(fixture.Session.TestingTentativeIndex, Is.LessThan(12));
        Assert.That(fixture.Owner.SelectedIndex, Is.Zero);
    }

    [Test]
    public void DropDownWheelOutsidePopupIsConsumedWithoutChangingTentativeChoice()
    {
        using var fixture = new DropDownHarness(Enumerable.Range(0, 12).Select(i => $"Choice {i}").ToArray());
        fixture.Open();
        int tentativeBefore = fixture.Session.TestingTentativeIndex;

        DropDownRouteResult wheel = fixture.Session.RouteWheel(fixture.Context(), 490, 170, 0, 1, shift: false);

        Assert.That(wheel.Route, Is.EqualTo(DropDownRoute.Consumed));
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
        Assert.That(fixture.Session.SnapshotForTesting(null)!.Rows.Any(row => row.Level == 1 && row.Label == "Nested"), Is.True);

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
        string[] before = fixture.Session.SnapshotForTesting(null)!.Rows.Select(row => row.Label).ToArray();
        Assert.That(before.Length, Is.LessThan(8));

        Assert.That(fixture.Session.RouteWheel(fixture.Context(), fixture.Session.Bounds.X + 100,
            fixture.Session.Bounds.Y + 50, 0, 60, shift: false), Is.True);
        Assert.That(fixture.Session.Observe(fixture.Context()), Is.True);
        string[] after = fixture.Session.SnapshotForTesting(null)!.Rows.Select(row => row.Label).ToArray();

        Assert.That(after, Is.Not.EqualTo(before));
        Assert.That(after[0], Is.EqualTo("Action 1"));
        LogicalBounds pane = fixture.Session.Bounds;
        fixture.Session.PointerMoved(pane.X + 20, pane.Y + 58);
        Assert.That(fixture.Session.TestingObservedPointer, Is.EqualTo((pane.X + 20, pane.Y + 58)));
    }

}
