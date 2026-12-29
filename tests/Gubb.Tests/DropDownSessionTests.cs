using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Themes;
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
        internal PopupOpenRequest Request { get; }
        internal DropDownListSession Session { get; }

        internal Harness(StyleSheet[]? authors = null, IReadOnlyList<DropDownOption>? options = null,
            StyleSheet[]? themes = null)
        {
            Owner = new(options ?? [
                new DropDownOption("Alpha", "alpha"),
                new DropDownOption("Beta", "beta"),
                new DropDownOption("Gamma", "gamma")
            ], 0);
            _usesRootLayout = authors is not null || themes is not null;
            if (_usesRootLayout)
            {
                Root.SetThemeStyleSheets(themes ?? []);
                Root.SetStyleSheets(authors ?? []);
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
            Request = new(Owner, Owner, Coordinator, PopupInvocation.Pointer, actualBounds, actualClip,
                Coordinator.KeyboardFocusRevision);
            Assert.That(Coordinator.IsPopupRequestCurrent(Request), Is.True);
            Session = new(Request, null, null, () => { });
        }

        internal PopupOperationContext Context() => new(Coordinator, Content, 1,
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
            Assert.That(Session.TryOpen(Context()), Is.EqualTo(PopupOpenResult.Opened));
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

        PopupRouteResult next = fixture.Session.RouteKey(fixture.Context(), PopupKey.Down, false);
        Assert.That(next.Route, Is.EqualTo(PopupRoute.Consumed));
        PopupRouteResult commit = fixture.Session.RouteKey(fixture.Context(), PopupKey.Enter, false);
        Assert.That(commit.Route, Is.EqualTo(PopupRoute.Commit));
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
        PopupRouteResult escape = fixture.Session.RouteKey(fixture.Context(), PopupKey.Escape, false);
        Assert.That(escape.Route, Is.EqualTo(PopupRoute.Cancel));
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
            Is.EqualTo(PopupRoute.Consumed));
        Assert.That(fixture.Session.TestingTentativeIndex, Is.EqualTo(2));
        PopupRouteResult commit = fixture.Session.RouteKey(fixture.Context(), PopupKey.Enter, false);
        Assert.That(commit.Route, Is.EqualTo(PopupRoute.Commit));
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
            control: false, alt: false, super: false).Route, Is.EqualTo(PopupRoute.Consumed));
        Assert.That(fixture.Session.IsOpen, Is.True);
        Assert.That(fixture.Owner.SelectedIndex, Is.Zero);

        fixture.Owner.SelectedIndex = 0;

        Assert.That(fixture.Session.IsOpen, Is.True);
        Assert.That(fixture.Owner.SelectedIndex, Is.Zero);
        Assert.That(changes, Is.Empty);
        Assert.That(fixture.Session.RouteText(fixture.Context(), "a", repeat: false,
            control: false, alt: false, super: false).Route, Is.EqualTo(PopupRoute.Consumed));
        PopupRouteResult commit = fixture.Session.RouteKey(fixture.Context(), PopupKey.Enter, false);
        Assert.That(commit.Route, Is.EqualTo(PopupRoute.Commit));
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
            control: false, alt: false, super: false).Route, Is.EqualTo(PopupRoute.Consumed));
        int selected = fixture.Session.TestingTentativeIndex;
        Assert.That(fixture.Session.RouteText(fixture.Context(), "g", repeat: true,
            control: false, alt: false, super: false).Route, Is.EqualTo(PopupRoute.Consumed));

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
    public void GubbDarkDropdownShadowDrawsOutsidePaneAndDoesNotExpandItsHitBounds()
    {
        using var fixture = new Harness(themes: [SuppliedThemes.GubbDark]);
        fixture.Open();
        AssertShadowOutsideList(fixture.Session, fixture.Context());
        Assert.That(fixture.Owner.SelectedIndex, Is.Zero);
    }

    [Test]
    public void GubbDarkComboBoxPopupShadowDrawsOutsidePaneWithoutChangingSelection()
    {
        using var root = new UiRoot();
        root.SetThemeStyleSheets([SuppliedThemes.GubbDark]);
        var combo = new ComboBox(["Alpha", "Beta"]);
        combo.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(180));
        combo.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(36));
        combo.SelectedIndex = 0;
        root.AddChild(combo);
        TextContentMeasurer measureText = static (text, _, size, _, _, _, _, _) =>
            new(text.Length * size * 0.5, text.Length * size * 0.5, size * 1.2);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: measureText);
        coordinator.Update(Content);
        Assert.That(coordinator.SetKeyboardTarget(combo.Editor), Is.True);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.TryGetPopupOwnerPlacement(combo, out LogicalBounds bounds, out LogicalBounds clip), Is.True);

        using var request = new PopupOpenRequest(combo, combo.Editor, coordinator, PopupInvocation.Keyboard,
            bounds, clip, coordinator.KeyboardFocusRevision);
        using var session = (DropDownListSession)combo.CreatePopupSession(request, null, measureText, static () => { });
        PopupOperationContext operation = new(coordinator, Content, 1,
            static () => new(true, true, true, false, false, true, 1),
            () => coordinator.Update(Content), static () => { }, static () => { }, static () => { });
        Assert.That(session.TryOpen(operation), Is.EqualTo(PopupOpenResult.Opened));
        AssertShadowOutsideList(session, operation);
        Assert.That(combo.SelectedIndex, Is.Zero);
    }

    [Test]
    public void TranslatedDropdownFaceStaysClippedToTheInteractivePane()
    {
        var shift = new TransformList(TransformOperation.TranslateX(TransformLength.Pixels(12)));
        StyleSheet authored = new([
            new StyleRule(".gubb-dropdown-pane",
                new StyleDeclaration<TransformList>(StyleProperties.Transform, StyleValue<TransformList>.From(shift)))
        ]);
        using var fixture = new Harness([authored], themes: [SuppliedThemes.GubbDark]);
        fixture.Open();
        Assert.That(fixture.Session.Observe(fixture.Context()), Is.True);
        using ControlFrame frame = fixture.Session.Capture(static () => true)!;
        CapturedControl pane = frame.DrawOrder.Single(item => item.Bounds == fixture.Session.Bounds &&
            item.Decoration?.Shadow is not null);
        Assert.That(pane.Transform, Is.Not.Null);
        Assert.That(pane.Transform!.Value.Map(pane.Clip).Right, Is.EqualTo(fixture.Session.Bounds.Right));
    }

    private static void AssertShadowOutsideList(DropDownListSession session, PopupOperationContext operation)
    {
        Assert.That(session.Observe(operation), Is.True);
        using ControlFrame frame = session.Capture(static () => true)!;
        CapturedControl pane = frame.DrawOrder.Single(item => item.Bounds == session.Bounds &&
            item.Decoration?.Shadow is not null);

        // Replay the pane alone so the sample can only come from its shadow.
        using var paneFrame = new ControlFrame([pane]);
        var paint = new ControlDrawingReplayTests.RecordingContext { SupportsRasterImages = true };
        paneFrame.Draw(paint, Content);
        double x = pane.Bounds.X + pane.Bounds.Width / 2;
        double y = pane.Bounds.Bottom + 1;
        LogicalBounds shadowScope = paint.Scopes[0].Bounds;
        Assert.That(shadowScope.Contains(x, y), Is.True, "The shadow must reach below the last edge of the list.");
        Assert.That(ControlDrawingReplayTests.RasterAlphaAt(paint.Images, shadowScope, x, y), Is.GreaterThan(0));

        PopupRouteResult press = session.RoutePointer(operation, PopupPointerEvent.Press,
            new MenuPointerButton(MenuPointerButtonKind.Left), x, y);
        Assert.That(press.Route, Is.EqualTo(PopupRoute.Cancel), "A press in the visible shadow is an outside click.");
        Assert.That(session.Dismiss(operation, restoreFocus: false), Is.True);
    }

    [Test]
    public void DropdownDoesNotOverwriteASelectionChangedWhileThePopupIsOpen()
    {
        using var fixture = new Harness();
        fixture.Open();
        fixture.Session.RouteKey(fixture.Context(), PopupKey.Down, false);
        PopupRouteResult commit = fixture.Session.RouteKey(fixture.Context(), PopupKey.Enter, false);
        Assert.That(commit.Route, Is.EqualTo(PopupRoute.Commit));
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
