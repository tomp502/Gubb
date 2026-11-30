using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Styling;
using Gubb.Themes;
using Gubb.Testing.Protocol;
using Gubb.Ui;
using NUnit.Framework;
using System.Linq;

namespace Gubb.Tests;

[TestFixture]
public sealed class PopupSessionTests
{
    private static readonly LogicalBounds Content = new(0, 0, 500, 400);
    private static readonly LogicalBounds TargetBounds = new(20, 20, 80, 32);

    private sealed class MenuHarness : IDisposable
    {
        internal Button Target { get; } = new("Menu");
        internal TextBox EditorA { get; } = new();
        internal TextBox EditorB { get; } = new();
        internal ControlCoordinator Coordinator { get; }
        internal ContextMenuSession Session { get; }
        internal Action? BeforeActions { get; set; }
        internal Action? BeforeThemes { get; set; }
        private readonly bool _includeFocusEditors;

        internal IReadOnlyList<ControlPlacement> Placements() => _includeFocusEditors
            ? [new(Target, TargetBounds), new(EditorA, new(120, 20, 150, 32)), new(EditorB, new(120, 70, 150, 32))]
            : [new(Target, TargetBounds)];

        internal MenuHarness(MenuAction[]? actions = null, bool menuBar = false, StyleSheet[]? themes = null,
            bool includeFocusEditors = false)
        {
            _includeFocusEditors = includeFocusEditors;
            Coordinator = new(Placements(), Target, () => { });
            if (menuBar)
            {
                Coordinator.Update(Content, _ => Placements());
                Assert.That(Coordinator.SetMenuBarHeader(Target, 17), Is.True);
                Coordinator.ReserveMenuOperation();
            }
            Session = new(Target, _ =>
            {
                BeforeActions?.Invoke();
                return actions ?? [new MenuAction("Run", true, () => { })];
            }, () =>
            {
                BeforeThemes?.Invoke();
                return themes;
            }, () => { }, menuBarHeader: menuBar, targetRegistrationId: menuBar ? 17 : 0);
        }

        internal MenuOperationContext Context(MenuInvocation invocation = MenuInvocation.Pointer, double x = 30, double y = 30)
        {
            MenuHostFacts facts = new(true, true, true, false, false, true, 1);
            ControlCoordinator.MenuInputState state = Coordinator.CaptureMenuInputState();
            return new(Coordinator, Content, true, 1, invocation, x, y, () => facts,
                () => Coordinator.Update(Content, _ => Placements()), () => { },
                () => { }, () => { }, RetireInvalidMenuTarget: _ =>
                    new(ControlCoordinator.MenuInputCompletion.Completed, false), OperationSerial: state.OperationSerial);
        }

        public void Dispose()
        {
            Session.Dispose();
            Coordinator.Dispose();
            EditorA.Dispose();
            EditorB.Dispose();
        }
    }

    [Test]
    public void TestingMenuAdmissionWaitsForExactPopupPointerAndRefusesChangedGeometry()
    {
        using var fixture = new MenuHarness(menuBar: true);
        Assert.That(fixture.Session.TryOpen(fixture.Context()), Is.EqualTo(MenuOpenResult.Opened));
        Assert.That(fixture.Session.Observe(fixture.Context()), Is.True);
        TestingMenuSnapshot snapshot = fixture.Session.SnapshotForTesting("Menu", includePaneIdentity: true)!;
        TestingMenuRow row = snapshot.Rows.Single();
        var target = new TestingMenuActionTarget("Menu", snapshot.SessionVersion, snapshot.OperationSerial,
            fixture.Session.TargetRegistrationId, fixture.Session.TargetAttachment, row.Level, row.Index,
            row.Label, row.Kind, row.PaneGeneration!.Value, row.PaneOpenerIndex!.Value,
            snapshot.ChildGeneration, snapshot.ChildOpenerIndex, snapshot.HasOpenSubmenu,
            null, null, null);
        Assert.That(fixture.Session.TryGetTestingMenuActionPlacement(target, out TestingMenuRowPlacement? placement,
            out string? detail), Is.True, detail);
        Assert.That(placement, Is.Not.Null);

        TestingMenuActionValidation beforePointer = fixture.Session.ValidateTestingMenuAction(target, placement!,
            placement!.HitX!.Value, placement.HitY!.Value, out _);
        Assert.That(beforePointer, Is.EqualTo(TestingMenuActionValidation.AwaitingPointer));

        fixture.Session.PointerMoved(placement.HitX.Value, placement.HitY.Value);
        TestingMenuActionValidation afterPointer = fixture.Session.ValidateTestingMenuAction(target, placement,
            placement.HitX.Value, placement.HitY.Value, out _);
        Assert.That(afterPointer, Is.EqualTo(TestingMenuActionValidation.Admitted));

        TestingMenuRowPlacement changed = placement with { Top = placement.Top + 1 };
        TestingMenuActionValidation staleGeometry = fixture.Session.ValidateTestingMenuAction(target, changed,
            placement.HitX.Value, placement.HitY.Value, out _);
        Assert.That(staleGeometry, Is.EqualTo(TestingMenuActionValidation.Refused));
    }

    [Test]
    public void ContextMenuTypographyUsesThemedSizeOnlyWhenOwnerThemeExists()
    {
        static Button Resolve(UiRoot root)
        {
            var button = new Button("Run");
            button.AddClass("menu-item");
            root.Add(button);
            new StyleResolver().Update(root);
            return button;
        }

        var unthemedRoot = new UiRoot();
        unthemedRoot.SetThemeStyleSheets([MenuFallbackTheme.Sheet]);
        Button unthemed = Resolve(unthemedRoot);
        Assert.That(unthemed.TryGetEffective(StyleProperties.FontSize, out EffectiveStyle<double> unthemedSize), Is.True);
        Assert.That(unthemedSize.Value, Is.EqualTo(16));

        var themedRoot = new UiRoot();
        themedRoot.AddClass("gubb-popup-themed");
        themedRoot.SetThemeStyleSheets([MenuFallbackTheme.Sheet]);
        Button themed = Resolve(themedRoot);
        Assert.That(themed.TryGetEffective(StyleProperties.FontSize, out EffectiveStyle<double> themedSize), Is.True);
        Assert.That(themedSize.Value, Is.EqualTo(14));

        var ownerOverride = new StyleSheet([new StyleRule(".menu-item",
            new StyleDeclaration<double>(StyleProperties.FontSize, StyleValue<double>.From(18)))]);
        themedRoot.SetThemeStyleSheets([MenuFallbackTheme.Sheet, ownerOverride]);
        new StyleResolver().Update(themedRoot);
        Assert.That(themed.TryGetEffective(StyleProperties.FontSize, out themedSize), Is.True);
        Assert.That(themedSize.Value, Is.EqualTo(18));
    }

    [Test]
    public void ContextMenuOpensAtPointerAndSnapshotsEnabledAndDisabledRows()
    {
        using var fixture = new MenuHarness([
            new MenuAction("Run", true, () => { }),
            new MenuAction("Unavailable", false, null)
        ]);

        Assert.That(fixture.Session.TryOpen(fixture.Context()), Is.EqualTo(MenuOpenResult.Opened));
        Assert.That(fixture.Session.Observe(fixture.Context()), Is.True);
        Assert.That(fixture.Session.IsOpen, Is.True);
        Assert.That(fixture.Session.Bounds.Contains(30, 30), Is.True);
        Assert.That(fixture.Session.IsTestingSnapshotReady, Is.True);
        var snapshot = fixture.Session.SnapshotForTesting(null);
        Assert.That(snapshot!.Rows.Select(row => (row.Label, row.Enabled)),
            Is.EqualTo(new[] { ("Run", true), ("Unavailable", false) }));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void OverflowingContextMenuRowsUseCompiledThemeFaces(bool windows7)
    {
        StyleSheet theme = windows7 ? SuppliedThemes.Windows7 : SuppliedThemes.WindowsXpBlue;
        MenuAction[] actions = Enumerable.Range(0, 15)
            .Select(index => new MenuAction($"Action {index}", true, () => { })).ToArray();
        using var fixture = new MenuHarness(actions, themes: [theme]);

        Assert.That(fixture.Session.TryOpen(fixture.Context()), Is.EqualTo(MenuOpenResult.Opened));
        Assert.That(fixture.Session.Observe(fixture.Context()), Is.True);
        TestingMenuSnapshot snapshot = fixture.Session.SnapshotForTesting("Menu")!;
        Assert.That(snapshot.Rows.Count, Is.LessThan(actions.Length), "The menu viewport should clip overflowing rows.");
        using ControlFrame frame = fixture.Session.Capture()!;

        RgbColor compiledStop = windows7 ? new(213, 219, 225) : new(214, 226, 243);
        Assert.That(frame.DrawOrder.Any(item => item.Decoration?.BackgroundImage?.Stops
            .Any(stop => stop.Colour == compiledStop) == true), Is.True,
            "Visible popup rows should capture the supplied compiled face instead of a legacy bevel.");
    }

    [Test]
    public void ContextMenuRejectsPointerOutsideTarget()
    {
        using var fixture = new MenuHarness();
        Assert.That(fixture.Session.TryOpen(fixture.Context(x: 10, y: 10)), Is.EqualTo(MenuOpenResult.InvalidTarget));
        Assert.That(fixture.Session.IsOpen, Is.False);
    }

    [Test]
    public void ContextMenuRejectsUnknownGeometry()
    {
        using var fixture = new MenuHarness();
        MenuOperationContext context = fixture.Context() with { GeometryKnown = false };
        Assert.That(fixture.Session.TryOpen(context), Is.EqualTo(MenuOpenResult.Unavailable));
        Assert.That(fixture.Session.IsOpen, Is.False);
    }

    [Test]
    public void ContextMenuRejectsEmptyActionList()
    {
        using var fixture = new MenuHarness([]);
        Assert.That(fixture.Session.TryOpen(fixture.Context()), Is.EqualTo(MenuOpenResult.NoItems));
        Assert.That(fixture.Session.IsOpen, Is.False);
    }

    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public void PointerMenuProviderFocusChangeCancelsOpeningAndPreservesNewFocus(bool themeProvider, bool returnsToOriginal)
    {
        int invoked = 0;
        using var fixture = new MenuHarness([new MenuAction("Run", true, () => invoked++)],
            themes: [], includeFocusEditors: true);
        Assert.That(fixture.Coordinator.SetKeyboardTarget(fixture.EditorA), Is.True);
        fixture.Coordinator.SetKeyboardFocus(true);
        var before = fixture.Coordinator.CaptureMenuInputState();
        Assert.That(before.Focus, Is.SameAs(fixture.EditorA));
        Assert.That(fixture.Target, Is.Not.SameAs(before.Focus), "Pointer target may differ from the focused editor.");

        Action changeFocus = () =>
        {
            Assert.That(fixture.Coordinator.SetKeyboardTarget(fixture.EditorB), Is.True);
            if (returnsToOriginal)
                Assert.That(fixture.Coordinator.SetKeyboardTarget(fixture.EditorA), Is.True);
        };
        if (themeProvider) fixture.BeforeThemes = changeFocus;
        else fixture.BeforeActions = changeFocus;

        Assert.That(fixture.Session.TryOpen(fixture.Context()), Is.EqualTo(MenuOpenResult.Unavailable));
        Assert.That(fixture.Session.IsOpen, Is.False);
        var afterRefusal = fixture.Coordinator.CaptureMenuInputState();
        Assert.That(afterRefusal.Focus, Is.SameAs(returnsToOriginal ? fixture.EditorA : fixture.EditorB));
        Assert.That(afterRefusal.KeyboardFocused, Is.True);
        Assert.That(afterRefusal.InputOwnerValue, Is.EqualTo(before.InputOwnerValue), "A refused open must not suspend main input.");
        Assert.That(invoked, Is.Zero, "Preparing the menu must not invoke an action.");

        fixture.BeforeActions = null;
        fixture.BeforeThemes = null;
        Assert.That(fixture.Session.TryOpen(fixture.Context()), Is.EqualTo(MenuOpenResult.Opened));
        Assert.That(fixture.Session.IsOpen, Is.True);
        Assert.That(fixture.Coordinator.CaptureKeyboardFocus().Control,
            Is.SameAs(returnsToOriginal ? fixture.EditorA : fixture.EditorB),
            "A clean pointer open remains allowed while another editor has focus.");
    }

    [Test]
    public void ContextMenuDismissRestoresMainInputAndClosesSession()
    {
        using var fixture = new MenuHarness();
        fixture.Coordinator.Update(Content, _ => [new ControlPlacement(fixture.Target, TargetBounds)]);
        Assert.That(fixture.Coordinator.SetKeyboardTarget(fixture.Target), Is.True);
        fixture.Coordinator.SetKeyboardFocus(true);
        Assert.That(fixture.Coordinator.CaptureMenuInputState().KeyboardFocused, Is.True);
        Assert.That(fixture.Session.TryOpen(fixture.Context()), Is.EqualTo(MenuOpenResult.Opened));
        Assert.That(fixture.Coordinator.CaptureMenuInputState().KeyboardFocused, Is.False);
        Assert.That(fixture.Session.Observe(fixture.Context()), Is.True);
        Assert.That(fixture.Session.Dismiss(fixture.Context(), restoreSavedControl: true), Is.True);
        Assert.That(fixture.Session.IsOpen, Is.False);
        Assert.That(fixture.Coordinator.CaptureMenuInputState().KeyboardFocused, Is.True);
        Assert.That(fixture.Coordinator.CaptureKeyboardFocus().Control, Is.SameAs(fixture.Target));
    }

    [Test]
    public void ContextMenuKeyboardSkipsDisabledRowsAndReturnsEnabledAction()
    {
        var invoked = 0;
        using var fixture = new MenuHarness([
            new MenuAction("Disabled", false, null),
            new MenuAction("Run", true, () => invoked++)
        ]);
        Assert.That(fixture.Session.TryOpen(fixture.Context()), Is.EqualTo(MenuOpenResult.Opened));
        Assert.That(fixture.Session.Observe(fixture.Context()), Is.True);

        var facts = new MenuHostFacts(true, true, true, false, false, true, 1);
        Assert.That(fixture.Session.RouteKey(MenuKeyInput.Down, false, facts).Route, Is.EqualTo(MenuRoute.Consumed));
        MenuRouteResult activation = fixture.Session.RouteKey(MenuKeyInput.Enter, false, facts);
        Assert.That(activation.Route, Is.EqualTo(MenuRoute.Invoke));
        Action? action = activation.Action;
        Assert.That(action is not null, Is.True);
        action!();
        Assert.That(invoked, Is.EqualTo(1));
    }

    [Test]
    public void ContextMenuPointerReleaseReturnsActionOnlyForMatchingPressedRow()
    {
        var invoked = 0;
        using var fixture = new MenuHarness([new MenuAction("Run", true, () => invoked++)]);
        Assert.That(fixture.Session.TryOpen(fixture.Context()), Is.EqualTo(MenuOpenResult.Opened));
        Assert.That(fixture.Session.Observe(fixture.Context()), Is.True);
        LogicalBounds pane = fixture.Session.Bounds;
        double x = pane.X + 40;
        double y = pane.Y + 23;
        var button = new MenuPointerButton(MenuPointerButtonKind.Left);

        Assert.That(fixture.Session.RoutePointerPress(fixture.Context(), button, x, y).Route, Is.EqualTo(MenuRoute.Consumed));
        MenuRouteResult release = fixture.Session.RoutePointerRelease(fixture.Context(), button, x, y);
        Assert.That(release.Route, Is.EqualTo(MenuRoute.Invoke));
        release.Action!();
        Assert.That(fixture.Session.RoutePointerRelease(fixture.Context(), button, x, y).Route, Is.EqualTo(MenuRoute.Consumed));
        Assert.That(invoked, Is.EqualTo(1));
    }

    [Test]
    public void ContextMenuOpensEnabledSubmenuFromKeyboard()
    {
        using var fixture = new MenuHarness([
            new MenuAction("More", true, null, [new MenuAction("Nested", true, () => { })])
        ]);
        Assert.That(fixture.Session.TryOpen(fixture.Context()), Is.EqualTo(MenuOpenResult.Opened));
        Assert.That(fixture.Session.Observe(fixture.Context()), Is.True);
        var facts = new MenuHostFacts(true, true, true, false, false, true, 1);
        Assert.That(fixture.Session.RouteKey(MenuKeyInput.Down, false, facts).Route, Is.EqualTo(MenuRoute.Consumed));
        Assert.That(fixture.Session.RouteKey(MenuKeyInput.Right, false, facts).Route, Is.EqualTo(MenuRoute.SubmenuOpened));
        Assert.That(fixture.Session.HasOpenSubmenu, Is.True);
        Assert.That(fixture.Session.Observe(fixture.Context()), Is.True);
        Assert.That(fixture.Session.SnapshotForTesting(null)!.Rows.Any(row => row.Level == 1 && row.Label == "Nested"), Is.True);
    }

    [Test]
    public void ContextMenuSubmenuKeyboardSkipsDisabledChildAndInvokesSelectedAction()
    {
        int disabledCalls = 0;
        int targetCalls = 0;
        using var fixture = new MenuHarness([
            new MenuAction("More", true, null, [
                new MenuAction("First", true, () => { }),
                new MenuAction("Unavailable", false, () => disabledCalls++),
                new MenuAction("Target", true, () => targetCalls++)
            ])
        ]);
        Assert.That(fixture.Session.TryOpen(fixture.Context()), Is.EqualTo(MenuOpenResult.Opened));
        Assert.That(fixture.Session.Observe(fixture.Context()), Is.True);
        var facts = new MenuHostFacts(true, true, true, false, false, true, 1);

        Assert.That(fixture.Session.RouteKey(MenuKeyInput.Down, false, facts).Route, Is.EqualTo(MenuRoute.Consumed));
        Assert.That(fixture.Session.RouteKey(MenuKeyInput.Right, false, facts).Route, Is.EqualTo(MenuRoute.SubmenuOpened));
        Assert.That(fixture.Session.HasOpenSubmenu, Is.True);
        Assert.That(fixture.Session.RouteKey(MenuKeyInput.Down, false, facts).Route, Is.EqualTo(MenuRoute.Consumed));
        MenuRouteResult activation = fixture.Session.RouteKey(MenuKeyInput.Enter, false, facts);

        Assert.That(activation.Route, Is.EqualTo(MenuRoute.Invoke));
        Action childAction = activation.Action ?? throw new AssertionException("The enabled submenu row returned no action.");
        childAction();
        Assert.That(targetCalls, Is.EqualTo(1));
        Assert.That(disabledCalls, Is.Zero);
    }

    [Test]
    public void ContextMenuLeftClosesOpenSubmenuWithoutInvokingChild()
    {
        int invoked = 0;
        using var fixture = new MenuHarness([
            new MenuAction("More", true, null, [new MenuAction("Nested", true, () => invoked++)])
        ]);
        Assert.That(fixture.Session.TryOpen(fixture.Context()), Is.EqualTo(MenuOpenResult.Opened));
        Assert.That(fixture.Session.Observe(fixture.Context()), Is.True);
        var facts = new MenuHostFacts(true, true, true, false, false, true, 1);
        Assert.That(fixture.Session.RouteKey(MenuKeyInput.Down, false, facts).Route, Is.EqualTo(MenuRoute.Consumed));
        Assert.That(fixture.Session.RouteKey(MenuKeyInput.Right, false, facts).Route, Is.EqualTo(MenuRoute.SubmenuOpened));

        Assert.That(fixture.Session.RouteKey(MenuKeyInput.Left, false, facts).Route, Is.EqualTo(MenuRoute.Consumed));

        Assert.That(fixture.Session.HasOpenSubmenu, Is.False);
        Assert.That(invoked, Is.Zero);
    }

    [Test]
    public void ContextMenuOutsidePressDismissesAndConsumesMatchingRelease()
    {
        using var fixture = new MenuHarness();
        Assert.That(fixture.Session.TryOpen(fixture.Context()), Is.EqualTo(MenuOpenResult.Opened));
        Assert.That(fixture.Session.Observe(fixture.Context()), Is.True);
        var right = new MenuPointerButton(MenuPointerButtonKind.Right);
        Assert.That(fixture.Session.RoutePointerPress(fixture.Context(), right, 480, 380).Route, Is.EqualTo(MenuRoute.Dismissed));
        Assert.That(fixture.Session.ConsumeMatchingRelease(right), Is.True);
        Assert.That(fixture.Session.IsOpen, Is.True);
    }

    [Test]
    public void ContextMenuEscapeReturnsDismissalRoute()
    {
        using var fixture = new MenuHarness();
        Assert.That(fixture.Session.TryOpen(fixture.Context()), Is.EqualTo(MenuOpenResult.Opened));
        Assert.That(fixture.Session.Observe(fixture.Context()), Is.True);
        var facts = new MenuHostFacts(true, true, true, false, false, true, 1);
        Assert.That(fixture.Session.RouteKey(MenuKeyInput.Escape, false, facts).Route, Is.EqualTo(MenuRoute.Dismissed));
    }

    [Test]
    public void ContextMenuDisabledPointerRowDoesNotInvoke()
    {
        var invoked = 0;
        using var fixture = new MenuHarness([new MenuAction("Unavailable", false, () => invoked++)]);
        Assert.That(fixture.Session.TryOpen(fixture.Context()), Is.EqualTo(MenuOpenResult.Opened));
        Assert.That(fixture.Session.Observe(fixture.Context()), Is.True);
        LogicalBounds pane = fixture.Session.Bounds;
        var left = new MenuPointerButton(MenuPointerButtonKind.Left);
        Assert.That(fixture.Session.RoutePointerPress(fixture.Context(), left, pane.X + 40, pane.Y + 23).Route,
            Is.EqualTo(MenuRoute.Consumed));
        Assert.That(fixture.Session.RoutePointerRelease(fixture.Context(), left, pane.X + 40, pane.Y + 23).Route,
            Is.EqualTo(MenuRoute.Consumed));
        Assert.That(invoked, Is.Zero);
    }

    [Test]
    public void ContextMenuMismatchedReleaseDoesNotActivatePressedRow()
    {
        var invoked = 0;
        using var fixture = new MenuHarness([new MenuAction("Run", true, () => invoked++)]);
        Assert.That(fixture.Session.TryOpen(fixture.Context()), Is.EqualTo(MenuOpenResult.Opened));
        Assert.That(fixture.Session.Observe(fixture.Context()), Is.True);
        LogicalBounds pane = fixture.Session.Bounds;
        double x = pane.X + 40;
        double y = pane.Y + 23;
        var left = new MenuPointerButton(MenuPointerButtonKind.Left);
        var right = new MenuPointerButton(MenuPointerButtonKind.Right);
        fixture.Session.RoutePointerPress(fixture.Context(), left, x, y);
        Assert.That(fixture.Session.RoutePointerRelease(fixture.Context(), right, x, y).Route, Is.EqualTo(MenuRoute.Consumed));
        Assert.That(invoked, Is.Zero);
        MenuRouteResult release = fixture.Session.RoutePointerRelease(fixture.Context(), left, x, y);
        Assert.That(release.Route, Is.EqualTo(MenuRoute.Invoke));
        release.Action!();
        Assert.That(invoked, Is.EqualTo(1));
    }
}
