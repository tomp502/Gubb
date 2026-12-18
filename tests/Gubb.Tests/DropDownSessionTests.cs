using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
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
        internal DropDownList Owner { get; }
        internal UiRoot Root { get; } = new();
        private readonly bool _usesRootLayout;
        internal ControlCoordinator Coordinator { get; }
        internal DropDownOpenRequest Request { get; }
        internal DropDownListSession Session { get; }

        internal Harness(StyleSheet[]? authors = null, IReadOnlyList<DropDownOption>? options = null)
        {
            Owner = new(options ?? [
                new DropDownOption("Alpha", "alpha"),
                new DropDownOption("Beta", "beta"),
                new DropDownOption("Gamma", "gamma")
            ], 0);
            _usesRootLayout = authors is not null;
            if (_usesRootLayout)
            {
                Root.SetStyleSheets(authors!);
                Owner.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
                Owner.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(160));
                Owner.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(36));
                Root.AddChild(Owner);
                Coordinator = new(Root, static () => { });
                Coordinator.Update(Content);
            }
            else
            {
                Coordinator = new([new ControlPlacement(Owner, OwnerBounds)], null, static () => { });
                Coordinator.Update(Content, _ => [new ControlPlacement(Owner, OwnerBounds)]);
            }
            Assert.That(Coordinator.SetKeyboardTarget(Owner), Is.True);
            Coordinator.SetKeyboardFocus(true);
            Assert.That(Coordinator.TryGetDisplayPlacement(Owner, out LogicalBounds actualBounds, out LogicalBounds actualClip), Is.True);
            Request = new(Owner, Owner, Coordinator, DropDownInvocation.Pointer, actualBounds, actualClip,
                Coordinator.KeyboardFocusRevision);
            Assert.That(Coordinator.IsDropDownRequestCurrent(Request), Is.True);
            Session = new(Request, null, null, () => { });
        }

        internal DropDownOperationContext Context() => new(Coordinator, Content, true, 1,
            () => new(true, true, true, false, false, true, 1),
            UpdateLayout,
            () => { }, () => { }, () => { });

        private void UpdateLayout()
        {
            if (_usesRootLayout) Coordinator.Update(Content);
            else Coordinator.Update(Content, _ => [new ControlPlacement(Owner, OwnerBounds)]);
        }

        internal void Open()
        {
            Assert.That(Session.TryOpen(Context()), Is.EqualTo(DropDownOpenResult.Opened));
        }

        public void Dispose()
        {
            Session.Dispose();
            Request.Dispose();
            Coordinator.Dispose();
            Root.Dispose();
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
        Assert.That(fixture.Session.CommitPending(fixture.Context()), Is.True);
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
        Assert.That(fixture.Session.RouteText(fixture.Context(), "ga", repeat: false,
                control: false, alt: false, super: false).Route,
            Is.EqualTo(DropDownRoute.Consumed));
        Assert.That(fixture.Session.TestingTentativeIndex, Is.EqualTo(2));
        DropDownRouteResult commit = fixture.Session.RouteKey(fixture.Context(), DropDownKey.Enter, false);
        Assert.That(commit.Route, Is.EqualTo(DropDownRoute.Commit));
        Assert.That(fixture.Session.CommitPending(fixture.Context()), Is.True);
        Assert.That(fixture.Owner.SelectedIndex, Is.EqualTo(2));
    }

    [Test]
    public void RepeatingTheSelectedIndexKeepsAnOpenTypeAheadPrefixUntilItsSelectionCommits()
    {
        using var fixture = new Harness();
        var changes = new List<DropDownListSelectionChangedEventArgs>();
        fixture.Owner.SelectionChanged += (_, args) => changes.Add(args);
        fixture.Open();

        Assert.That(fixture.Session.RouteText(fixture.Context(), "g", repeat: false,
            control: false, alt: false, super: false).Route, Is.EqualTo(DropDownRoute.Consumed));
        Assert.That(fixture.Session.IsOpen, Is.True);
        Assert.That(fixture.Owner.SelectedIndex, Is.Zero);

        fixture.Owner.SelectedIndex = 0;

        Assert.That(fixture.Session.IsOpen, Is.True);
        Assert.That(fixture.Owner.SelectedIndex, Is.Zero);
        Assert.That(changes, Is.Empty);
        Assert.That(fixture.Session.RouteText(fixture.Context(), "a", repeat: false,
            control: false, alt: false, super: false).Route, Is.EqualTo(DropDownRoute.Consumed));
        DropDownRouteResult commit = fixture.Session.RouteKey(fixture.Context(), DropDownKey.Enter, false);
        Assert.That(commit.Route, Is.EqualTo(DropDownRoute.Commit));
        Assert.That(fixture.Session.CommitPending(fixture.Context()), Is.True);

        Assert.That(fixture.Session.IsOpen, Is.False);
        Assert.That(fixture.Owner.SelectedIndex, Is.EqualTo(2));
        Assert.That(changes.Select(args => (args.OldIndex, args.NewIndex)), Is.EqualTo(new[] { (0, 2) }));
    }

    [Test]
    public void RepeatedCharacterDoesNotAdvanceDropdownTypeAheadAgain()
    {
        using var fixture = new Harness(options:
        [
            new DropDownOption("Garden", "garden"),
            new DropDownOption("Gamma", "gamma")
        ]);
        fixture.Open();

        Assert.That(fixture.Session.RouteText(fixture.Context(), "g", repeat: false,
            control: false, alt: false, super: false).Route, Is.EqualTo(DropDownRoute.Consumed));
        int selected = fixture.Session.TestingTentativeIndex;
        Assert.That(fixture.Session.RouteText(fixture.Context(), "g", repeat: true,
            control: false, alt: false, super: false).Route, Is.EqualTo(DropDownRoute.Consumed));

        Assert.That(fixture.Session.TestingTentativeIndex, Is.EqualTo(selected),
            "A held key must not cycle to another option that starts with the same character.");
    }

    [Test]
    public void DropdownKeepsItsRowInsetAndPaneInsetsIndependent()
    {
        StyleSheet authored = new([
            new StyleRule(".gubb-dropdown-pane",
                new StyleDeclaration<LayoutLength>(LayoutProperties.Width, StyleValue<LayoutLength>.From(LayoutLength.Pixels(180))),
                new StyleDeclaration<double>(LayoutProperties.PaddingTop, StyleValue<double>.From(4)),
                new StyleDeclaration<double>(LayoutProperties.PaddingRight, StyleValue<double>.From(24)),
                new StyleDeclaration<double>(LayoutProperties.PaddingBottom, StyleValue<double>.From(8)),
                new StyleDeclaration<double>(LayoutProperties.PaddingLeft, StyleValue<double>.From(6)))
        ]);
        using var fixture = new Harness([authored]);
        fixture.Open();
        Assert.That(fixture.Session.Observe(fixture.Context()), Is.True);
        using ControlFrame frame = fixture.Session.Capture(static () => true)!;
        CapturedControl row = frame.DrawOrder.Single(item => item.Origin is Button button && button.Caption == "Alpha");

        Assert.That(fixture.Session.Bounds.Width, Is.EqualTo(160),
            "Dropdown width is fitted from its owner and text; the pane inset does not impose a separate fixed width.");
        Assert.That(row.ContentBounds.X, Is.EqualTo(10), "Dropdown row captions retain their own 10px left inset.");
        Assert.That(row.ContentBounds.Width, Is.EqualTo(row.Bounds.Width - 20),
            "The pane's asymmetric 6px/24px padding must not replace the row's 10px inset.");
        Assert.That(row.Bounds.X, Is.EqualTo(fixture.Session.Bounds.X + 7),
            "The row column begins after the 6px pane inset and 1px border.");
        Assert.That(row.Bounds.Y, Is.EqualTo(fixture.Session.Bounds.Y + 5),
            "The row column begins after the 4px top inset and 1px border.");
    }

    [Test]
    public void DropdownDoesNotOverwriteASelectionChangedWhileThePopupIsOpen()
    {
        using var fixture = new Harness();
        fixture.Open();
        fixture.Session.RouteKey(fixture.Context(), DropDownKey.Down, false);
        DropDownRouteResult commit = fixture.Session.RouteKey(fixture.Context(), DropDownKey.Enter, false);
        Assert.That(commit.Route, Is.EqualTo(DropDownRoute.Commit));
        fixture.Owner.SelectedIndex = 2;
        Assert.That(fixture.Session.CommitPending(fixture.Context()), Is.False);
        Assert.That(fixture.Owner.SelectedIndex, Is.EqualTo(2));
    }

    [Test]
    public void DropdownCaptureDiscardsFrameWhenCurrentnessCallbackRetiresSession()
    {
        using var fixture = new Harness();
        fixture.Open();
        Assert.That(fixture.Session.Observe(fixture.Context()), Is.True);

        int currentnessChecks = 0;
        ControlFrame? retiredFrame = fixture.Session.Capture(() =>
        {
            currentnessChecks++;
            if (currentnessChecks == 2)
                Assert.That(fixture.Session.Dismiss(fixture.Context(), restoreFocus: false), Is.True);
            return true;
        });

        Assert.That(currentnessChecks, Is.GreaterThanOrEqualTo(2));
        Assert.That(retiredFrame, Is.Null);
        Assert.That(fixture.Session.IsOpen, Is.False);

        using var fresh = new Harness();
        fresh.Open();
        Assert.That(fresh.Session.Observe(fresh.Context()), Is.True);
        using ControlFrame frame = fresh.Session.Capture(static () => true)!;
        Assert.That(frame.DrawOrder.Any(item => item.Drawing is not null), Is.True);
    }
}
