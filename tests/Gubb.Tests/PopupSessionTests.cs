using Gubb.Assets;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Themes;
using Gubb.UiPilot.Protocol;
using Gubb.Hosting;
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
        private IReadOnlyList<StyleSheet> _authors;
        private readonly LogicalBounds? _placementBounds;

        internal IReadOnlyList<ControlPlacement> Placements() => _includeFocusEditors
            ? [new(Target, TargetBounds), new(EditorA, new(120, 20, 150, 32)), new(EditorB, new(120, 70, 150, 32))]
            : [new(Target, TargetBounds)];

        internal MenuHarness(MenuAction[]? actions = null, bool menuBar = false, StyleSheet[]? themes = null,
            StyleSheet[]? authors = null, bool includeFocusEditors = false, LogicalBounds? placementBounds = null)
        {
            _includeFocusEditors = includeFocusEditors;
            _authors = authors ?? [];
            _placementBounds = placementBounds;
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
            }, () => _authors, () => { }, menuBarHeader: menuBar, targetRegistrationId: menuBar ? 17 : 0);
        }

        internal void SetAuthors(params StyleSheet[] authors) => _authors = authors;

        internal MenuOperationContext Context(MenuInvocation invocation = MenuInvocation.Pointer, double x = 30, double y = 30,
            bool resolvePlacement = true)
        {
            OverlayHostFacts facts = new(true, true, true, false, false, true, 1);
            ControlCoordinator.MenuInputState state = Coordinator.CaptureMenuInputState();
            return new(Coordinator, Content, true, 1, invocation, x, y, () => facts,
                () => Coordinator.Update(Content, _ => Placements()), () => { },
                () => { }, () => { }, RetireInvalidMenuTarget: _ =>
                    new(ControlCoordinator.MenuInputCompletion.Completed, false), OperationSerial: state.OperationSerial,
                ResolvePlacementBounds: resolvePlacement && _placementBounds is { } placement ? _ => placement : null);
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
        TestingMenuSnapshot snapshot = PopupTestingAdapter.CreateMenuSnapshot(fixture.Session, "Menu", includePaneIdentity: true)!;
        TestingMenuRow row = snapshot.Rows.Single();
        var target = new TestingMenuActionTarget("Menu", snapshot.SessionVersion, snapshot.OperationSerial,
            fixture.Session.TargetRegistrationId, fixture.Session.TargetAttachment, row.Level, row.Index,
            row.Label, row.Kind, row.PaneGeneration!.Value, row.PaneOpenerIndex!.Value,
            snapshot.ChildGeneration, snapshot.ChildOpenerIndex, snapshot.HasOpenSubmenu,
            null, null, null);
        Assert.That(PopupTestingAdapter.TryGetMenuActionPlacement(fixture.Session, target, out TestingMenuRowPlacement? placement,
            out string? detail), Is.True, detail);
        Assert.That(placement, Is.Not.Null);

        PopupTestingActionValidation beforePointer = PopupTestingAdapter.ValidateMenuAction(fixture.Session, target, placement!,
            placement!.HitX!.Value, placement.HitY!.Value, out _);
        Assert.That(beforePointer, Is.EqualTo(PopupTestingActionValidation.AwaitingPointer));

        fixture.Session.PointerMoved(placement.HitX.Value, placement.HitY.Value);
        PopupTestingActionValidation afterPointer = PopupTestingAdapter.ValidateMenuAction(fixture.Session, target, placement,
            placement.HitX.Value, placement.HitY.Value, out _);
        Assert.That(afterPointer, Is.EqualTo(PopupTestingActionValidation.Admitted));

        TestingMenuRowPlacement changed = placement with { Top = placement.Top + 1 };
        PopupTestingActionValidation staleGeometry = PopupTestingAdapter.ValidateMenuAction(fixture.Session, target, changed,
            placement.HitX.Value, placement.HitY.Value, out _);
        Assert.That(staleGeometry, Is.EqualTo(PopupTestingActionValidation.Refused));
    }

    [Test]
    public void ContextMenuTypographyUsesThemedSizeOnlyWhenOwnerThemeExists()
    {
        static Button Resolve(UiRoot root)
        {
            var button = new Button("Run");
            button.AddClass("menu-item");
            root.AddChild(button);
            new StyleResolver().Update(root);
            return button;
        }

        var unthemedRoot = new UiRoot();
        unthemedRoot.SetThemeStyleSheets([MenuFallbackTheme.Sheet]);
        Button unthemed = Resolve(unthemedRoot);
        Assert.That(unthemed.TryGetEffectiveStyle(StyleProperties.FontSize, out EffectiveStyle<double> unthemedSize), Is.True);
        Assert.That(unthemedSize.Value, Is.EqualTo(16));

        var themedRoot = new UiRoot();
        themedRoot.AddClass("gubb-popup-themed");
        themedRoot.SetThemeStyleSheets([MenuFallbackTheme.Sheet]);
        Button themed = Resolve(themedRoot);
        Assert.That(themed.TryGetEffectiveStyle(StyleProperties.FontSize, out EffectiveStyle<double> themedSize), Is.True);
        Assert.That(themedSize.Value, Is.EqualTo(14));

        var ownerOverride = new StyleSheet([new StyleRule(".menu-item",
            new StyleDeclaration<double>(StyleProperties.FontSize, StyleValue<double>.From(18)))]);
        themedRoot.SetThemeStyleSheets([MenuFallbackTheme.Sheet, ownerOverride]);
        new StyleResolver().Update(themedRoot);
        Assert.That(themed.TryGetEffectiveStyle(StyleProperties.FontSize, out themedSize), Is.True);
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
        var snapshot = PopupTestingAdapter.CreateMenuSnapshot(fixture.Session, null, includePaneIdentity: false);
        Assert.That(snapshot!.Rows.Select(row => (row.Label, row.Enabled)),
            Is.EqualTo(new[] { ("Run", true), ("Unavailable", false) }));
    }

    [Test]
    public void ContextMenuSeparatorDrawsAcrossItsAuthoredPaddedContentOnce()
    {
        const double expectedDefaultInset = 8;
        RgbColor expectedInk = new(13, 47, 91);
        StyleSheet[] authors =
        [
            new StyleSheet([new StyleRule(".gubb-context-menu-pane",
                new StyleDeclaration<LayoutLength>(LayoutProperties.Width, StyleValue<LayoutLength>.From(LayoutLength.Pixels(120))),
                new StyleDeclaration<double>(LayoutProperties.PaddingLeft, StyleValue<double>.From(10)),
                new StyleDeclaration<double>(LayoutProperties.PaddingRight, StyleValue<double>.From(10)),
                new StyleDeclaration<double>(LayoutProperties.PaddingTop, StyleValue<double>.From(10)),
                new StyleDeclaration<double>(LayoutProperties.PaddingBottom, StyleValue<double>.From(10)))]),
            new StyleSheet([new StyleRule(".menu-separator",
                new StyleDeclaration<double>(LayoutProperties.PaddingLeft, StyleValue<double>.From(10)),
                new StyleDeclaration<double>(LayoutProperties.PaddingRight, StyleValue<double>.From(10)),
                new StyleDeclaration<LayoutLength>(LayoutProperties.BorderTopWidth,
                    StyleValue<LayoutLength>.From(LayoutLength.Pixels(1))),
                new StyleDeclaration<RgbaColor>(StyleProperties.Color, StyleValue<RgbaColor>.From(new RgbaColor(expectedInk.R, expectedInk.G, expectedInk.B, 255))))]),
        ];
        using var fixture = new MenuHarness([new MenuAction("", true, null, IsSeparator: true)], authors: authors);
        Assert.That(fixture.Session.TryOpen(fixture.Context()), Is.EqualTo(MenuOpenResult.Opened));
        Assert.That(fixture.Session.Observe(fixture.Context()), Is.True);
        using (ControlFrame frame = fixture.Session.Capture()!)
        {
            CapturedControl separator = frame.DrawOrder.Single(item => item.Origin is UiElement element && element.HasClass("menu-separator"));

            Assert.That(separator.Bounds.Width, Is.EqualTo(98));
            Assert.That(separator.ContentBounds.X, Is.EqualTo(10));
            Assert.That(separator.ContentBounds.Width, Is.EqualTo(78));
            Assert.That(separator.ContentBounds.Width, Is.EqualTo(separator.Bounds.Width - 2 * 10));
            var context = new ControlDrawingReplayTests.RecordingContext();
            frame.Draw(context, Content);

            LogicalBounds drawingScope = new(separator.Bounds.X + separator.ContentBounds.X,
                separator.Bounds.Y + separator.ContentBounds.Y, separator.ContentBounds.Width, separator.ContentBounds.Height);
            (LogicalBounds Bounds, LogicalBounds ScopeBounds, RgbColor Colour, int ScopeIndex) line =
                context.ScopedFills.Single(fill => fill.ScopeBounds == drawingScope && fill.Colour == expectedInk);
            Assert.That(line.Bounds.X, Is.Zero);
            Assert.That(line.Bounds.Width, Is.EqualTo(78));
            Assert.That(line.Bounds.Height, Is.EqualTo(1));
            Assert.That(line.Bounds.Y, Is.EqualTo((separator.ContentBounds.Height - 1) / 2));
        }

        Assert.That(MenuFallbackTheme.Sheet.Rules.Single(rule => rule.SelectorText == ".gubb-context-menu-popup .menu-separator")
            .Declarations.OfType<StyleDeclaration<double>>().Single(declaration => declaration.Property == LayoutProperties.PaddingLeft).Value.Value,
            Is.EqualTo(expectedDefaultInset));
        Assert.That(fixture.Session.Dismiss(fixture.Context(), restoreSavedControl: false), Is.True);
        fixture.SetAuthors(authors[0], new StyleSheet([new StyleRule(".menu-separator",
            new StyleDeclaration<LayoutLength>(LayoutProperties.BorderTopWidth, StyleValue<LayoutLength>.From(LayoutLength.Pixels(1))),
            new StyleDeclaration<RgbaColor>(StyleProperties.Color, StyleValue<RgbaColor>.From(new RgbaColor(expectedInk.R, expectedInk.G, expectedInk.B, 255))))]));

        Assert.That(fixture.Session.TryOpen(fixture.Context()), Is.EqualTo(MenuOpenResult.Opened));
        Assert.That(fixture.Session.Observe(fixture.Context()), Is.True);
        using ControlFrame resetFrame = fixture.Session.Capture()!;
        CapturedControl resetSeparator = resetFrame.DrawOrder.Single(item => item.Origin is UiElement element && element.HasClass("menu-separator"));
        Assert.That(resetSeparator.Bounds.Width, Is.EqualTo(98));
        Assert.That(resetSeparator.ContentBounds.X, Is.EqualTo(expectedDefaultInset));
        Assert.That(resetSeparator.ContentBounds.Width, Is.EqualTo(98 - 2 * expectedDefaultInset));
        var resetContext = new ControlDrawingReplayTests.RecordingContext();
        resetFrame.Draw(resetContext, Content);
        LogicalBounds resetDrawingScope = new(resetSeparator.Bounds.X + resetSeparator.ContentBounds.X,
            resetSeparator.Bounds.Y + resetSeparator.ContentBounds.Y, resetSeparator.ContentBounds.Width, resetSeparator.ContentBounds.Height);
        (LogicalBounds Bounds, LogicalBounds ScopeBounds, RgbColor Colour, int ScopeIndex) resetLine =
            resetContext.ScopedFills.Single(fill => fill.ScopeBounds == resetDrawingScope && fill.Colour == expectedInk);
        Assert.That(resetLine.Bounds.X, Is.Zero);
        Assert.That(resetLine.Bounds.Width, Is.EqualTo(98 - 2 * expectedDefaultInset));
        Assert.That(resetLine.Bounds.Height, Is.EqualTo(1));
        Assert.That(resetLine.Bounds.Y, Is.EqualTo((resetSeparator.ContentBounds.Height - 1) / 2));
    }

    [Test]
    public void ContextMenuRowsKeepTheirOwnInsetWhenPanePaddingIsAsymmetric()
    {
        const double paneWidth = 140;
        const double rowInset = 4;
        StyleSheet author = new([
            new StyleRule(".gubb-context-menu-pane",
                new StyleDeclaration<LayoutLength>(LayoutProperties.Width, StyleValue<LayoutLength>.From(LayoutLength.Pixels(paneWidth))),
                new StyleDeclaration<double>(LayoutProperties.PaddingTop, StyleValue<double>.From(4)),
                new StyleDeclaration<double>(LayoutProperties.PaddingRight, StyleValue<double>.From(24)),
                new StyleDeclaration<double>(LayoutProperties.PaddingBottom, StyleValue<double>.From(8)),
                new StyleDeclaration<double>(LayoutProperties.PaddingLeft, StyleValue<double>.From(6))),
            new StyleRule(".menu-separator",
                new StyleDeclaration<double>(LayoutProperties.PaddingLeft, StyleValue<double>.From(8)),
                new StyleDeclaration<double>(LayoutProperties.PaddingRight, StyleValue<double>.From(11)))
        ]);
        using var fixture = new MenuHarness([
            new MenuAction("More", true, null, [
                new MenuAction("Nested", true, static () => { }),
                new MenuAction("", true, null, IsSeparator: true)]),
            new MenuAction("After", true, static () => { }),
            new MenuAction("", true, null, IsSeparator: true)
        ], authors: [author]);

        Assert.That(fixture.Session.TryOpen(fixture.Context()), Is.EqualTo(MenuOpenResult.Opened));
        Assert.That(fixture.Session.Observe(fixture.Context()), Is.True);
        var facts = new OverlayHostFacts(true, true, true, false, false, true, 1);
        Assert.That(fixture.Session.RouteKey(MenuKeyInput.Right, repeat: false, facts).Route,
            Is.EqualTo(MenuRoute.SubmenuOpened));
        Assert.That(fixture.Session.Observe(fixture.Context()), Is.True);

        using ControlFrame frame = fixture.Session.Capture()!;
        var rows = new Dictionary<string, CapturedControl>();
        foreach (string label in new[] { "More", "Nested", "After" })
        {
            CapturedControl row = frame.DrawOrder.Single(item => item.Origin is Button button && button.Caption == label);
            rows.Add(label, row);
            Assert.That(row.ContentBounds.X, Is.EqualTo(rowInset), $"{label} keeps the ordinary row's left inset.");
            Assert.That(row.ContentBounds.Width, Is.EqualTo(row.Bounds.Width - 2 * rowInset),
                $"{label} keeps the ordinary row's usable caption width.");
        }
        Assert.That(rows["More"].Bounds.X, Is.EqualTo(fixture.Session.Bounds.X + 7));
        Assert.That(rows["More"].Bounds.Y, Is.EqualTo(fixture.Session.Bounds.Y + 5));
        Assert.That(rows["More"].Bounds.Width, Is.EqualTo(108),
            "The root row column retains the authored 6px/24px pane padding and pane borders.");
        Assert.That(rows["After"].Bounds.X, Is.EqualTo(rows["More"].Bounds.X));
        Assert.That(rows["Nested"].Bounds.X, Is.EqualTo(fixture.Session.Bounds.X + paneWidth + 7));
        Assert.That(rows["Nested"].Bounds.Y, Is.EqualTo(rows["More"].Bounds.Y + 5));
        Assert.That(rows["Nested"].Bounds.Width, Is.EqualTo(108),
            "The genuine submenu retains the same authored pane width and insets.");

        var submenuDrawing = (ContextMenuSession.MenuItemDrawing)rows["More"].Drawing!;
        Assert.That(submenuDrawing.Button.Caption, Is.EqualTo("More"), "The submenu keeps the action label unchanged.");
        Assert.That(submenuDrawing.SubmenuArtwork, Is.Null, "This theme has no submenu image, so the row draws its own fallback.");
        var submenuContext = new ControlDrawingReplayTests.RecordingContext { SupportsRasterImages = true };
        submenuDrawing.Draw(submenuContext, rows["More"].Bounds.Width, rows["More"].Bounds.Height);
        Assert.That(submenuContext.Texts.Select(text => text.Text), Is.EqualTo(new[] { "More", "›" }));
        Assert.That(submenuContext.Texts[0].Bounds.Right, Is.LessThanOrEqualTo(submenuContext.Texts[1].Bounds.X),
            "The fallback arrow has its own trailing slot and does not replace the caption.");

        CapturedControl[] separators = frame.DrawOrder.Where(item => item.Origin is UiElement element &&
            element.HasClass("menu-separator")).ToArray();
        Assert.That(separators, Has.Length.EqualTo(2));
        Assert.That(separators.Select(item => item.ContentBounds.X), Is.All.EqualTo(8),
            "Separator metrics remain independent from both pane and ordinary row padding.");
        Assert.That(separators.Select(item => item.ContentBounds.Width),
            Is.All.EqualTo(108 - 8 - 11), "The authored separator right inset remains independent too.");
    }

    [Test]
    public void ShortContextMenuSeparatorsKeepExactFitAndSubmenuScrollGeometry()
    {
        static StyleSheet ShortSeparatorStyles(double rowGap = 0, double? separatorHeight = 7)
        {
            var rules = new List<StyleRule>
            {
                new(".gubb-context-menu-popup .menu-item",
                    new StyleDeclaration<LayoutLength>(LayoutProperties.Height,
                        StyleValue<LayoutLength>.From(LayoutLength.Pixels(19))),
                    new StyleDeclaration<double>(LayoutProperties.MarginBottom, StyleValue<double>.From(rowGap)))
            };
            if (separatorHeight is double height)
                rules.Add(new(".menu-separator", new StyleDeclaration<LayoutLength>(LayoutProperties.Height,
                    StyleValue<LayoutLength>.From(LayoutLength.Pixels(height)))));
            return new(rules);
        }

        StyleSheet exactFitStyles = ShortSeparatorStyles();
        using (var exactFit = new MenuHarness([
            new MenuAction("First", true, static () => { }),
            new MenuAction("", false, null, IsSeparator: true),
            new MenuAction("Last", true, static () => { })
        ], menuBar: true, authors: [exactFitStyles], placementBounds: new(0, 0, 500, 55)))
        {
            MenuOperationContext opening = exactFit.Context();
            Assert.That(exactFit.Session.TryOpen(opening), Is.EqualTo(MenuOpenResult.Opened));
            Assert.That(exactFit.Session.Observe(opening), Is.True);
            Assert.That(exactFit.Session.Bounds.Height, Is.EqualTo(55));

            using ControlFrame frame = exactFit.Session.Capture()!;
            CapturedControl separator = frame.DrawOrder.Single(item => item.Origin is UiElement element &&
                element.HasClass("menu-separator"));
            Assert.That(separator.Bounds.Height, Is.EqualTo(7));

            TestingMenuSnapshot snapshot = PopupTestingAdapter.CreateMenuSnapshot(exactFit.Session, "Menu",
                includePaneIdentity: true)!;
            foreach (TestingMenuRow row in snapshot.Rows.Where(row => row.Kind == "action"))
            {
                TestingMenuRowPlacement placement = GetRowPlacement(exactFit.Session, snapshot, row);
                Assert.That(placement.FullyVisible, Is.True, $"The exact-fit {row.Label} action remains fully visible.");
            }
        }

        StyleSheet fallbackStyles = ShortSeparatorStyles(rowGap: 3, separatorHeight: null);
        using (var fallback = new MenuHarness([
            new MenuAction("First", true, static () => { }),
            new MenuAction("", false, null, IsSeparator: true)
        ], menuBar: true, authors: [fallbackStyles], placementBounds: new(0, 0, 500, 32)))
        {
            MenuOperationContext opening = fallback.Context();
            Assert.That(fallback.Session.TryOpen(opening), Is.EqualTo(MenuOpenResult.Opened));
            Assert.That(fallback.Session.Observe(opening), Is.True);
            using ControlFrame frame = fallback.Session.Capture()!;
            CapturedControl separator = frame.DrawOrder.Single(item => item.Origin is UiElement element &&
                element.HasClass("menu-separator"));
            Assert.That(separator.Bounds.Height, Is.EqualTo(22),
                "A separator without an authored height keeps the original action height and gap.");
        }

        StyleSheet submenuStyles = ShortSeparatorStyles(separatorHeight: 8);
        int lastActionInvocations = 0;
        using var overflowingSubmenu = new MenuHarness([
            new MenuAction("More", true, null, [
                new MenuAction("First", true, static () => { }),
                new MenuAction("", false, null, IsSeparator: true),
                new MenuAction("Second", true, static () => { }),
                new MenuAction("", false, null, IsSeparator: true),
                new MenuAction("Last", true, () => lastActionInvocations++)
            ]),
            new MenuAction("After", true, static () => { })
        ], menuBar: true, authors: [submenuStyles], placementBounds: new(0, 0, 500, 56));
        MenuOperationContext submenuOpening = overflowingSubmenu.Context();
        Assert.That(overflowingSubmenu.Session.TryOpen(submenuOpening), Is.EqualTo(MenuOpenResult.Opened));
        Assert.That(overflowingSubmenu.Session.Observe(submenuOpening), Is.True);
        var facts = new OverlayHostFacts(true, true, true, false, false, true, 1);
        Assert.That(overflowingSubmenu.Session.RouteKey(MenuKeyInput.Right, repeat: false, facts).Route,
            Is.EqualTo(MenuRoute.SubmenuOpened));
        Assert.That(overflowingSubmenu.Session.Observe(submenuOpening), Is.True);

        using (ControlFrame frame = overflowingSubmenu.Session.Capture()!)
        {
            CapturedControl[] separators = frame.DrawOrder.Where(item => item.Origin is UiElement element &&
                element.HasClass("menu-separator")).ToArray();
            Assert.That(separators.Select(item => item.Bounds.Height), Is.EqualTo(new[] { 8d, 8d }));
        }

        Assert.That(overflowingSubmenu.Session.RouteKey(MenuKeyInput.Down, repeat: false, facts).Route,
            Is.EqualTo(MenuRoute.Consumed));
        Assert.That(overflowingSubmenu.Session.RouteKey(MenuKeyInput.Down, repeat: false, facts).Route,
            Is.EqualTo(MenuRoute.Consumed));
        Assert.That(overflowingSubmenu.Session.Observe(submenuOpening), Is.True);
        TestingMenuSnapshot revealed = PopupTestingAdapter.CreateMenuSnapshot(overflowingSubmenu.Session, "Menu",
            includePaneIdentity: true)!;
        TestingMenuRow last = revealed.Rows.Single(row => row.Level == 1 && row.Label == "Last");
        Assert.That(GetRowPlacement(overflowingSubmenu.Session, revealed, last).FullyVisible, Is.True,
            "Keyboard navigation scrolls the short-separator submenu to the selected action.");

        MenuRouteResult activation = overflowingSubmenu.Session.RouteKey(MenuKeyInput.Enter, repeat: false, facts);
        Assert.That(activation.Route, Is.EqualTo(MenuRoute.Invoke));
        activation.Action!();
        Assert.That(lastActionInvocations, Is.EqualTo(1));
    }

    [Test]
    public void ContextMenuOrdinaryRowInsetsClampToHalfOfANarrowRow()
    {
        StyleSheet author = new([new StyleRule(".gubb-context-menu-pane",
            new StyleDeclaration<LayoutLength>(LayoutProperties.Width, StyleValue<LayoutLength>.From(LayoutLength.Pixels(140))),
            new StyleDeclaration<double>(LayoutProperties.PaddingTop, StyleValue<double>.From(4)),
            new StyleDeclaration<double>(LayoutProperties.PaddingRight, StyleValue<double>.From(24)),
            new StyleDeclaration<double>(LayoutProperties.PaddingBottom, StyleValue<double>.From(8)),
            new StyleDeclaration<double>(LayoutProperties.PaddingLeft, StyleValue<double>.From(6)))]);
        using var fixture = new MenuHarness([new MenuAction("Narrow", true, static () => { })], authors: [author]);
        MenuOperationContext narrow = fixture.Context() with { ContentBounds = new LogicalBounds(0, 0, 33, 400) };

        Assert.That(fixture.Session.TryOpen(narrow), Is.EqualTo(MenuOpenResult.Opened));
        Assert.That(fixture.Session.Observe(narrow), Is.True);
        using ControlFrame frame = fixture.Session.Capture()!;
        CapturedControl row = frame.DrawOrder.Single(item => item.Origin is Button button && button.Caption == "Narrow");

        Assert.That(row.Bounds.Width, Is.EqualTo(1), "Pane fitting leaves the minimum one-pixel row viewport.");
        Assert.That(row.ContentBounds.X, Is.EqualTo(0.5), "The 4px row inset is clamped to half the narrow row.");
        Assert.That(row.ContentBounds.Width, Is.Zero, "The two clamped insets cannot extend beyond the row.");
    }

    [Test]
    public void AuthoredContextMenuMetricsStayUniformAtExactFitAndResetOnReopen()
    {
        const double authoredWidth = 180;
        const double authoredPadding = 8;
        const double authoredRowHeight = 24;
        const double authoredGap = 2;
        string[] labels = ["One", "Two", "Three", "Four"];
        MenuAction[] actions = labels.Select(label => new MenuAction(label, true, static () => { })).ToArray();
        var authored = new StyleSheet([
            new StyleRule(".gubb-context-menu-pane",
                new StyleDeclaration<LayoutLength>(LayoutProperties.Width, StyleValue<LayoutLength>.From(LayoutLength.Pixels(authoredWidth))),
                new StyleDeclaration<double>(LayoutProperties.PaddingTop, StyleValue<double>.From(authoredPadding)),
                new StyleDeclaration<double>(LayoutProperties.PaddingRight, StyleValue<double>.From(authoredPadding)),
                new StyleDeclaration<double>(LayoutProperties.PaddingBottom, StyleValue<double>.From(authoredPadding)),
                new StyleDeclaration<double>(LayoutProperties.PaddingLeft, StyleValue<double>.From(authoredPadding))),
            new StyleRule(".gubb-context-menu-popup .menu-item",
                new StyleDeclaration<LayoutLength>(LayoutProperties.Height, StyleValue<LayoutLength>.From(LayoutLength.Pixels(authoredRowHeight))),
                new StyleDeclaration<double>(LayoutProperties.MarginBottom, StyleValue<double>.From(authoredGap))),
            new StyleRule(".gubb-popup-scrollbar",
                new StyleDeclaration<LayoutLength>(LayoutProperties.Width, StyleValue<LayoutLength>.From(LayoutLength.Pixels(16))))
        ]);
        using var fixture = new MenuHarness(actions, authors: [authored]);

        TestingMenuActionTarget Target(TestingMenuSnapshot snapshot, TestingMenuRow row) => new("Menu",
            snapshot.SessionVersion, snapshot.OperationSerial, fixture.Session.TargetRegistrationId,
            fixture.Session.TargetAttachment, row.Level, row.Index, row.Label, row.Kind, row.PaneGeneration!.Value,
            row.PaneOpenerIndex!.Value, snapshot.ChildGeneration, snapshot.ChildOpenerIndex,
            snapshot.HasOpenSubmenu, null, null, null);

        MenuOperationContext exactFit = fixture.Context() with { ContentBounds = new(0, 0, 500, 122) };
        Assert.That(fixture.Session.TryOpen(exactFit), Is.EqualTo(MenuOpenResult.Opened));
        Assert.That(fixture.Session.Observe(exactFit), Is.True);
        Assert.That(fixture.Session.Bounds.Width, Is.EqualTo(authoredWidth));
        Assert.That(fixture.Session.Bounds.Height, Is.EqualTo(actions.Length * (authoredRowHeight + authoredGap) +
            2 * (authoredPadding + 1)));
        TestingMenuSnapshot exactSnapshot = PopupTestingAdapter.CreateMenuSnapshot(fixture.Session, "Menu", includePaneIdentity: true)!;
        Assert.That(exactSnapshot.Rows.Select(row => row.Label), Is.EqualTo(labels),
            "An exact-fit pane exposes each eligible action once in source order.");
        var exactPlacements = new List<TestingMenuRowPlacement>();
        TestingMenuActionTarget? firstTarget = null;
        foreach (TestingMenuRow row in exactSnapshot.Rows)
        {
            Assert.That(row.Kind, Is.EqualTo("action"));
            TestingMenuActionTarget target = Target(exactSnapshot, row);
            Assert.That(PopupTestingAdapter.TryGetMenuActionPlacement(fixture.Session, target,
                out TestingMenuRowPlacement? placement, out string? detail), Is.True, detail);
            Assert.That(placement!.FullyVisible, Is.True);
            Assert.That(placement.Left, Is.EqualTo(fixture.Session.Bounds.X + authoredPadding + 1));
            Assert.That(placement.Width, Is.EqualTo(authoredWidth - 2 * (authoredPadding + 1)));
            Assert.That(placement.Height, Is.EqualTo(authoredRowHeight));
            Assert.That(placement.HitX, Is.Not.Null);
            Assert.That(placement.HitY, Is.Not.Null);
            if (exactPlacements.Count > 0)
                Assert.That(placement.Top - exactPlacements[^1].Top, Is.EqualTo(authoredRowHeight + authoredGap));
            exactPlacements.Add(placement);
            if (row.Index == 0) firstTarget = target;
        }

        TestingMenuRowPlacement firstPlacement = exactPlacements[0];
        Assert.That(PopupTestingAdapter.ValidateMenuAction(fixture.Session, firstTarget!, firstPlacement,
            firstPlacement.HitX!.Value, firstPlacement.HitY!.Value, out _),
            Is.EqualTo(PopupTestingActionValidation.AwaitingPointer));
        fixture.Session.PointerMoved(firstPlacement.HitX.Value, firstPlacement.HitY.Value);
        Assert.That(PopupTestingAdapter.ValidateMenuAction(fixture.Session, firstTarget!, firstPlacement,
            firstPlacement.HitX.Value, firstPlacement.HitY.Value, out _),
            Is.EqualTo(PopupTestingActionValidation.Admitted));

        Assert.That(fixture.Session.Dismiss(exactFit, restoreSavedControl: false), Is.True);
        MenuOperationContext authoredOverflow = fixture.Context() with { ContentBounds = new(0, 0, 500, 100) };
        Assert.That(fixture.Session.TryOpen(authoredOverflow), Is.EqualTo(MenuOpenResult.Opened));
        Assert.That(fixture.Session.Observe(authoredOverflow), Is.True);
        Assert.That(fixture.Session.Bounds.Width, Is.EqualTo(authoredWidth));
        Assert.That(fixture.Session.Bounds.Height, Is.EqualTo(100));
        TestingMenuSnapshot authoredOverflowSnapshot = PopupTestingAdapter.CreateMenuSnapshot(fixture.Session, "Menu", includePaneIdentity: true)!;
        string[] expectedAuthoredVisible = ["One", "Two", "Three", "Four"];
        Assert.That(authoredOverflowSnapshot.Rows.Select(row => row.Label), Is.EqualTo(expectedAuthoredVisible),
            "The fourth action intersects the authored viewport and remains an observed partial row.");
        TestingMenuRow authoredPartialRow = authoredOverflowSnapshot.Rows.Single(row => row.Index == 3);
        Assert.That(PopupTestingAdapter.TryGetMenuActionPlacement(fixture.Session, Target(authoredOverflowSnapshot, authoredPartialRow),
            out TestingMenuRowPlacement? authoredPartialPlacement, out string? authoredPartialDetail),
            Is.True, authoredPartialDetail);
        Assert.That(authoredPartialPlacement!.Visible, Is.True);
        Assert.That(authoredPartialPlacement.FullyVisible, Is.False);
        Assert.That(authoredPartialPlacement.ClipTop + authoredPartialPlacement.ClipHeight - authoredPartialPlacement.Top,
            Is.EqualTo(4), "The fourth row remains visible by the four pixels left after three 26-pixel rows.");

        TestingMenuRow authoredOverflowRow = authoredOverflowSnapshot.Rows.First();
        TestingMenuActionTarget authoredOverflowTarget = Target(authoredOverflowSnapshot, authoredOverflowRow);
        Assert.That(PopupTestingAdapter.TryGetMenuActionPlacement(fixture.Session, authoredOverflowTarget,
            out TestingMenuRowPlacement? authoredOverflowPlacement, out string? authoredOverflowDetail),
            Is.True, authoredOverflowDetail);
        Assert.That(authoredOverflowPlacement!.FullyVisible, Is.True);
        Assert.That(authoredOverflowPlacement.Left, Is.EqualTo(fixture.Session.Bounds.X + authoredPadding + 1));
        Assert.That(authoredOverflowPlacement.Width, Is.EqualTo(authoredWidth - 2 * (authoredPadding + 1) - 16));
        Assert.That(authoredOverflowPlacement.Height, Is.EqualTo(authoredRowHeight));

        Assert.That(fixture.Session.Dismiss(authoredOverflow, restoreSavedControl: false), Is.True);
        fixture.SetAuthors();
        MenuOperationContext overflow = fixture.Context() with { ContentBounds = new(0, 0, 500, 100) };
        Assert.That(fixture.Session.TryOpen(overflow), Is.EqualTo(MenuOpenResult.Opened));
        Assert.That(fixture.Session.Observe(overflow), Is.True);
        Assert.That(fixture.Session.Bounds.Width, Is.EqualTo(260), "Reopening without the author sheet restores the stock pane width.");
        Assert.That(fixture.Session.Bounds.Height, Is.EqualTo(100));
        TestingMenuSnapshot overflowSnapshot = PopupTestingAdapter.CreateMenuSnapshot(fixture.Session, "Menu", includePaneIdentity: true)!;
        string[] expectedStockVisible = ["One", "Two", "Three"];
        Assert.That(overflowSnapshot.Rows.Select(row => row.Label), Is.EqualTo(expectedStockVisible),
            "The stock 32px rows expose two full actions and the third partial action in the 100px viewport.");
        TestingMenuRow stockPartialRow = overflowSnapshot.Rows.Single(row => row.Index == 2);
        Assert.That(PopupTestingAdapter.TryGetMenuActionPlacement(fixture.Session, Target(overflowSnapshot, stockPartialRow),
            out TestingMenuRowPlacement? stockPartialPlacement, out string? stockPartialDetail),
            Is.True, stockPartialDetail);
        Assert.That(stockPartialPlacement!.Visible, Is.True);
        Assert.That(stockPartialPlacement.FullyVisible, Is.False);

        TestingMenuRow firstOverflowRow = overflowSnapshot.Rows.First();
        TestingMenuActionTarget overflowTarget = Target(overflowSnapshot, firstOverflowRow);
        Assert.That(PopupTestingAdapter.TryGetMenuActionPlacement(fixture.Session, overflowTarget,
            out TestingMenuRowPlacement? stockPlacement, out string? stockDetail), Is.True, stockDetail);
        Assert.That(stockPlacement!.FullyVisible, Is.True);
        Assert.That(stockPlacement.Left, Is.EqualTo(fixture.Session.Bounds.X + 5));
        Assert.That(stockPlacement.Width, Is.EqualTo(238));
        Assert.That(stockPlacement.Height, Is.EqualTo(32));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void OverflowingContextMenuRowsKeepTheirThemeSelectionAndCheckArtwork(bool windows7)
    {
        StyleSheet theme = windows7 ? SuppliedThemes.Windows7 : SuppliedThemes.WindowsXpBlue;
        static MenuAction CreateAction(int index) => new($"Action {index}", index != 3, static () => { },
            IsChecked: index == 0, IsCheckable: index <= 1);
        MenuAction[] actions = [
            .. Enumerable.Range(0, 2).Select(CreateAction),
            new MenuAction("", false, null, IsSeparator: true),
            new MenuAction("Open submenu", true, null, [new MenuAction("Nested action", true, static () => { })]),
            .. Enumerable.Range(2, 23).Select(CreateAction)
        ];
        using var fixture = new MenuHarness(actions, themes: [theme]);

        Assert.That(fixture.Session.TryOpen(fixture.Context()), Is.EqualTo(MenuOpenResult.Opened));
        Assert.That(fixture.Session.Observe(fixture.Context()), Is.True);
        fixture.Session.PointerMoved(fixture.Session.Bounds.X + 12, fixture.Session.Bounds.Y + 12);
        Assert.That(fixture.Session.Observe(fixture.Context()), Is.True);
        TestingMenuSnapshot snapshot = PopupTestingAdapter.CreateMenuSnapshot(fixture.Session, "Menu", includePaneIdentity: false)!;
        Assert.That(snapshot.Rows.Count, Is.LessThan(actions.Length), "The menu viewport should clip overflowing rows.");
        using ControlFrame frame = fixture.Session.Capture()!;
        CapturedControl[] drawOrder = frame.DrawOrder.ToArray();
        var rows = drawOrder.Select((entry, index) => (Entry: entry, Index: index))
            .Where(item => item.Entry.Origin is Button button && button.HasClass("menu-item"))
            .ToArray();
        Assert.That(rows.Length, Is.GreaterThan(1), "The overflowing menu should draw ordinary and selected rows.");
        Assert.That(rows.Any(item => ((Button)item.Entry.Origin!).HasClass("menu-selected")), Is.True);
        Assert.That(rows.Any(item => !((Button)item.Entry.Origin!).HasClass("menu-selected")), Is.True);
        CapturedControl[] separators = drawOrder.Where(item => item.Origin is UiElement element &&
            element.HasClass("menu-separator")).ToArray();
        Assert.That(separators, Has.Length.EqualTo(1));

        RgbaColor ordinaryText = windows7 ? new(30, 30, 30, 255) : new(0, 0, 0, 255);
        RgbaColor ordinaryBackground = windows7 ? new(240, 240, 240, 255) : new(255, 255, 255, 255);
        RgbaColor selectedText = windows7 ? new(30, 30, 30, 255) : new(255, 255, 255, 255);
        RgbaColor selectedBackground = windows7 ? new(230, 239, 248, 255) : new(49, 106, 197, 255);
        CssGradient? selectedGradient = windows7
            ? new([new(0, new RgbaColor(243, 248, 253, 255)), new(1, new RgbaColor(230, 239, 248, 255))])
            : null;
        RgbaColor disabledText = windows7 ? new(109, 109, 109, 255) : new(128, 128, 128, 255);
        double expectedRowHeight = windows7 ? 22 : 19;
        double expectedSelectedRadius = windows7 ? 3 : 0;
        double? checkedCaptionLeft = null;
        double? previousBottom = null;
        foreach (var item in rows)
        {
            CapturedControl row = item.Entry;
            Button button = (Button)row.Origin!;
            ContextMenuSession.MenuItemDrawing drawing = (ContextMenuSession.MenuItemDrawing)row.Drawing!;
            ButtonDrawing buttonDrawing = drawing.Button;
            Assert.That(item.Index, Is.GreaterThan(0));
            CapturedControl background = drawOrder[item.Index - 1];
            Assert.That(background.Bounds, Is.EqualTo(row.Bounds), "The separate row background uses the same border bounds.");
            Assert.That(background.Decoration is not null || background.Drawing is RectangleDrawing, Is.True,
                "The row face is captured in the preceding paint entry.");
            bool selected = button.HasClass("menu-selected");
            bool disabled = !button.IsEnabled;
            Assert.That(button.IsHovered, Is.EqualTo(selected && !disabled),
                "The selected enabled row keeps its highlight under the pointer.");
            Assert.That(background.Decoration?.BackgroundImage, Is.EqualTo(selected ? selectedGradient : null));
            Assert.That(background.Decoration?.Radius ?? 0, Is.EqualTo(selected ? expectedSelectedRadius : 0));
            Assert.That(row.Bounds.Height, Is.EqualTo(expectedRowHeight));
            Assert.That(buttonDrawing.Foreground, Is.EqualTo(disabled ? disabledText : selected ? selectedText : ordinaryText));
            Assert.That(background.Decoration?.Background ?? (background.Drawing as RectangleDrawing)?.Colour,
                Is.EqualTo(disabled || !selected ? ordinaryBackground : selectedBackground));
            if (button.CheckState == true)
            {
                ChoiceArtworkState artwork = drawing.ChoiceArtwork!.Value;
                Assert.That(drawing.HasCheckArtwork, Is.True);
                Assert.That(buttonDrawing.IconSlotWidth, Is.EqualTo(windows7 ? 24 : 14));
                Assert.That(buttonDrawing.IconSlotHeight, Is.EqualTo(windows7 ? 16 : 14));
                Assert.That(artwork.HasMarkImage, Is.True, "The checked menu row captures its supplied SVG mark.");
                Assert.That(artwork.MarkImage!.Value.Foreground, Is.EqualTo(selectedText));
                var markerContext = new ControlDrawingReplayTests.RecordingContext { SupportsRasterImages = true };
                drawing.Draw(markerContext, row.Bounds.Width, row.Bounds.Height);
                Assert.That(markerContext.Fills.Any(fill => fill.Colour == new RgbColor(255, 255, 255)), Is.False,
                    "The SVG tick is unboxed rather than painted over a white checkbox face.");
                Assert.That(markerContext.Images, Has.Count.EqualTo(1), "The check mark is drawn from the supplied checkbox artwork.");
                checkedCaptionLeft = markerContext.Texts.Single().Bounds.X;
                Assert.That(markerContext.Images[0].Bounds.Right,
                    Is.LessThanOrEqualTo(checkedCaptionLeft.Value),
                    "The check sits in the shared leading slot before its caption.");
                ReadOnlySpan<byte> pixels = markerContext.Images[0].Source.RgbaPixels;
                bool hasVisibleCheckInk = false;
                for (int pixel = 0; pixel < pixels.Length; pixel += 4)
                {
                    if (pixels[pixel] != selectedText.R || pixels[pixel + 1] != selectedText.G ||
                        pixels[pixel + 2] != selectedText.B || pixels[pixel + 3] == 0) continue;
                    hasVisibleCheckInk = true;
                    break;
                }
                Assert.That(hasVisibleCheckInk, Is.True, "The supplied SVG contains visible current-colour check ink.");
            }
            else if (button.CheckState == false)
            {
                var uncheckedContext = new ControlDrawingReplayTests.RecordingContext { SupportsRasterImages = true };
                drawing.Draw(uncheckedContext, row.Bounds.Width, row.Bounds.Height);
                Assert.That(uncheckedContext.Images, Is.Empty, "An unchecked checkable row draws no mark.");
                Assert.That(drawing.HasCheckArtwork, Is.True);
                Assert.That(uncheckedContext.Texts.Single().Bounds.X,
                    Is.EqualTo(checkedCaptionLeft),
                    "Checked and unchecked checkable commands keep their captions aligned.");
            }
            if (button.Caption == "Open submenu")
            {
                Assert.That(drawing.IsSubmenu, Is.True);
                Assert.That(drawing.SubmenuArtwork, Is.Not.Null);
                Assert.That(drawing.SubmenuArtwork!.Value.Foreground, Is.EqualTo(buttonDrawing.Foreground));
                var submenuContext = new ControlDrawingReplayTests.RecordingContext { SupportsRasterImages = true };
                drawing.Draw(submenuContext, row.Bounds.Width, row.Bounds.Height);
                Assert.That(submenuContext.Images, Has.Count.EqualTo(1));
                Assert.That(submenuContext.Images[0].Bounds.Right, Is.EqualTo(row.Bounds.Width),
                    "The SVG submenu marker is right-aligned in its row.");
                Assert.That(submenuContext.Texts.Single().Bounds.Right,
                    Is.LessThanOrEqualTo(submenuContext.Images[0].Bounds.X),
                    "The submenu marker has its own trailing slot and does not overlap the caption.");
            }
            if (previousBottom.HasValue)
            {
                double separatorHeight = button.Caption == "Open submenu" ? windows7 ? 8 : 7 : 0;
                Assert.That(row.Bounds.Y - previousBottom.Value, Is.EqualTo(separatorHeight),
                    "Only the themed separator adds space between action rows.");
            }
            previousBottom = row.Bounds.Bottom;
        }
        Assert.That(separators.Single().Bounds.Height, Is.EqualTo(windows7 ? 8 : 7));
    }

    [Test]
    public void ContextMenuThemeMetricsAndFacesYieldToApplicationStyles()
    {
        StyleSheet theme = SuppliedThemes.Windows7;
        StyleSheet author = new([
            new StyleRule(".gubb-context-menu-pane",
                new StyleDeclaration<double>(LayoutProperties.PaddingTop, StyleValue<double>.From(5)),
                new StyleDeclaration<double>(LayoutProperties.PaddingRight, StyleValue<double>.From(5)),
                new StyleDeclaration<double>(LayoutProperties.PaddingBottom, StyleValue<double>.From(5)),
                new StyleDeclaration<double>(LayoutProperties.PaddingLeft, StyleValue<double>.From(5))),
            new StyleRule(".gubb-context-menu-popup .menu-item",
                new StyleDeclaration<LayoutLength>(LayoutProperties.Height, StyleValue<LayoutLength>.From(LayoutLength.Pixels(30))),
                new StyleDeclaration<double>(LayoutProperties.MarginBottom, StyleValue<double>.From(2)),
                new StyleDeclaration<RgbaColor>(StyleProperties.Color, StyleValue<RgbaColor>.From(new(17, 34, 51, 255))),
                new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
                    StyleValue<RgbaColor?>.From(new RgbaColor(68, 85, 102, 255))))
        ]);
        using var fixture = new MenuHarness([
            new MenuAction("One", true, static () => { }),
            new MenuAction("Two", true, static () => { })
        ], themes: [theme], authors: [author]);

        Assert.That(fixture.Session.TryOpen(fixture.Context()), Is.EqualTo(MenuOpenResult.Opened));
        Assert.That(fixture.Session.Observe(fixture.Context()), Is.True);
        Assert.That(fixture.Session.Bounds.Height, Is.EqualTo(76),
            "Two authored 30px rows and their 2px gaps use the authored 5px pane padding and border.");

        using ControlFrame frame = fixture.Session.Capture()!;
        CapturedControl[] drawOrder = frame.DrawOrder.ToArray();
        int rowIndex = Array.FindIndex(drawOrder, item => item.Origin is Button button && button.Caption == "One");
        Assert.That(rowIndex, Is.GreaterThan(0));
        CapturedControl row = drawOrder[rowIndex];
        ContextMenuSession.MenuItemDrawing drawing = (ContextMenuSession.MenuItemDrawing)row.Drawing!;
        CapturedControl background = drawOrder[rowIndex - 1];
        Assert.That(row.Bounds.Height, Is.EqualTo(30));
        Assert.That(drawing.Button.Foreground, Is.EqualTo(new RgbaColor(17, 34, 51, 255)));
        Assert.That(background.Decoration!.Background, Is.EqualTo(new RgbaColor(68, 85, 102, 255)));

        Assert.That(theme.Rules.Any(rule => rule.SelectorText.Contains(".gubb-dropdown-pane") &&
            rule.Declarations.OfType<StyleDeclaration<double>>().Any(declaration => declaration.Property == LayoutProperties.PaddingTop)),
            Is.False, "The new context-menu padding rule does not restyle the dropdown pane.");
    }

    [Test]
    public void GubbDarkSelectedMenuRowUsesSteelSelectionAndKeepsCheckArtwork()
    {
        MenuAction[] actions =
        [
            new MenuAction("Checked", true, static () => { }, IsChecked: true, IsCheckable: true),
            new MenuAction("Ordinary", true, static () => { }),
            new MenuAction("Unavailable", false, static () => { })
        ];
        using var fixture = new MenuHarness(actions, themes: [SuppliedThemes.GubbDark]);

        Assert.That(fixture.Session.TryOpen(fixture.Context()), Is.EqualTo(MenuOpenResult.Opened));
        Assert.That(fixture.Session.Observe(fixture.Context()), Is.True);
        fixture.Session.PointerMoved(fixture.Session.Bounds.X + 12, fixture.Session.Bounds.Y + 12);
        Assert.That(fixture.Session.Observe(fixture.Context()), Is.True);

        using ControlFrame frame = fixture.Session.Capture()!;
        CapturedControl[] drawOrder = frame.DrawOrder.ToArray();
        var rows = drawOrder.Select((entry, index) => (Entry: entry, Index: index))
            .Where(item => item.Entry.Origin is Button button && button.HasClass("menu-item"))
            .ToArray();
        (CapturedControl Entry, CapturedBoxDecoration Decoration) Row(string caption)
        {
            var row = rows.Single(item => ((Button)item.Entry.Origin!).Caption == caption);
            Assert.That(row.Index, Is.GreaterThan(0));
            CapturedControl background = drawOrder[row.Index - 1];
            Assert.That(background.Bounds, Is.EqualTo(row.Entry.Bounds));
            return (row.Entry, background.Decoration ??
                throw new AssertionException("The row face must be captured in its preceding decoration."));
        }

        (CapturedControl Entry, CapturedBoxDecoration Decoration) selected = Row("Checked");
        (CapturedControl Entry, CapturedBoxDecoration Decoration) ordinary = Row("Ordinary");
        (CapturedControl Entry, CapturedBoxDecoration Decoration) disabled = Row("Unavailable");
        Assert.That(((Button)selected.Entry.Origin!).HasClass("menu-selected"), Is.True);
        Assert.That(((Button)selected.Entry.Origin!).CheckState, Is.True);
        Assert.That(selected.Decoration.Background, Is.EqualTo(new RgbaColor(53, 83, 106, 255)),
            "The selected row under the pointer uses the lighter steel hover face.");
        Assert.That(((Button)disabled.Entry.Origin!).IsEnabled, Is.False);
        Assert.That(selected.Decoration.Radius, Is.EqualTo(3));
        Assert.That(selected.Decoration.BackgroundImage, Is.Null,
            "The selected Dark row uses a quiet steel face instead of a glossy copper fill.");
        Assert.That(selected.Decoration.Shadow, Is.EqualTo(new BoxShadowList(
            new BoxShadow(0, 0, 0, 1, new RgbaColor(183, 123, 92, 255), inset: true))),
            "Hover keeps one continuous 1px copper outline on all four sides.");
        Assert.That(ordinary.Decoration.BackgroundImage, Is.Null);
        Assert.That(disabled.Decoration.BackgroundImage, Is.Null);
        Assert.That(disabled.Decoration.Shadow, Is.Null,
            "Disabled rows lose the selected copper outline.");

        var checkedRow = (ContextMenuSession.MenuItemDrawing)selected.Entry.Drawing!;
        Assert.That(checkedRow.HasCheckArtwork, Is.True);
        Assert.That(checkedRow.ChoiceArtwork?.HasMarkImage, Is.True);
        var markerContext = new ControlDrawingReplayTests.RecordingContext { SupportsRasterImages = true };
        checkedRow.Draw(markerContext, selected.Entry.Bounds.Width, selected.Entry.Bounds.Height);
        Assert.That(checkedRow.Button.CheckState, Is.True);
        Assert.That(markerContext.Images, Has.Count.EqualTo(1));
        Assert.That(markerContext.Images[0].Source.RgbaPixels.ToArray().Where((_, index) => index % 4 == 3)
            .Any(alpha => alpha > 0), Is.True, "The selected checked row retains visible check ink.");
    }

    [TestCase(false)]
    [TestCase(true)]
    public void GubbLightAndDarkContextMenusDrawTintedSubmenuArtworkOnlyForSubmenus(bool dark)
    {
        StyleSheet theme = dark ? SuppliedThemes.GubbDark : SuppliedThemes.GubbLight;
        MenuAction[] actions =
        [
            new MenuAction("More", true, null, [new MenuAction("Nested", true, static () => { })]),
            new MenuAction("Plain", true, static () => { }),
            new MenuAction("Checked", true, static () => { }, IsChecked: true, IsCheckable: true)
        ];
        using var fixture = new MenuHarness(actions, themes: [theme]);

        Assert.That(fixture.Session.TryOpen(fixture.Context()), Is.EqualTo(MenuOpenResult.Opened));
        Assert.That(fixture.Session.Observe(fixture.Context()), Is.True);
        using ControlFrame frame = fixture.Session.Capture()!;
        CapturedControl Row(string caption) => frame.DrawOrder.Single(item =>
            item.Origin is Button button && button.Caption == caption);

        CapturedControl more = Row("More");
        var moreDrawing = (ContextMenuSession.MenuItemDrawing)more.Drawing!;
        Assert.That(moreDrawing.SubmenuArtwork, Is.Not.Null,
            "The supplied light and dark menus resolve their scoped submenu image.");
        Assert.That(moreDrawing.SubmenuArtwork!.Value.Source, Is.TypeOf<SvgImage>());
        Assert.That(moreDrawing.SubmenuArtwork.Value.TintWithCurrentColor, Is.True);
        var moreContext = new ControlDrawingReplayTests.RecordingContext { SupportsRasterImages = true };
        moreDrawing.Draw(moreContext, more.Bounds.Width, more.Bounds.Height);
        Assert.That(moreContext.Texts.Select(text => text.Text), Is.EqualTo(new[] { "More" }),
            "The image replaces the fallback arrow glyph rather than adding a second arrow.");
        var trailingIcon = moreContext.Images.Single();
        Assert.That(trailingIcon.Bounds.Right, Is.EqualTo(more.Bounds.Width).Within(0.0001));
        Assert.That(trailingIcon.Bounds.Width, Is.EqualTo(16));
        Assert.That(trailingIcon.Bounds.Height, Is.EqualTo(16));
        byte[][] visiblePixels = trailingIcon.Source.RgbaPixels.ToArray().Chunk(4)
            .Where(pixel => pixel[3] != 0).ToArray();
        Assert.That(visiblePixels, Is.Not.Empty);
        Assert.That(visiblePixels.All(pixel => pixel[0] == moreDrawing.Button.Foreground.R &&
            pixel[1] == moreDrawing.Button.Foreground.G && pixel[2] == moreDrawing.Button.Foreground.B), Is.True,
            "The submenu SVG uses the row's current foreground tint.");
        CapturedControl[] drawOrder = frame.DrawOrder.ToArray();
        int moreIndex = Array.FindIndex(drawOrder, item => ReferenceEquals(item.Origin, more.Origin));
        Assert.That(moreIndex, Is.GreaterThan(0));
        CapturedControl moreBackground = drawOrder[moreIndex - 1];
        Assert.That(moreBackground.Bounds, Is.EqualTo(more.Bounds));
        Assert.That(moreBackground.Decoration?.Background, Is.Not.Null,
            "The submenu row records the face painted beneath its artwork.");
        RgbaColor paintedFace = moreBackground.Decoration!.Background!.Value;
        Assert.That((moreDrawing.Button.Foreground.R, moreDrawing.Button.Foreground.G, moreDrawing.Button.Foreground.B),
            Is.Not.EqualTo((paintedFace.R, paintedFace.G, paintedFace.B)),
            "The submenu SVG tint differs from the face painted beneath it.");

        CapturedControl plain = Row("Plain");
        var plainDrawing = (ContextMenuSession.MenuItemDrawing)plain.Drawing!;
        Assert.That(plainDrawing.SubmenuArtwork, Is.Null);
        var plainContext = new ControlDrawingReplayTests.RecordingContext { SupportsRasterImages = true };
        plainDrawing.Draw(plainContext, plain.Bounds.Width, plain.Bounds.Height);
        Assert.That(plainContext.Texts.Select(text => text.Text), Is.EqualTo(new[] { "Plain" }));
        Assert.That(plainContext.Images, Is.Empty,
            "An ordinary action gets neither submenu text nor submenu artwork.");

        CapturedControl checkedRow = Row("Checked");
        var checkedDrawing = (ContextMenuSession.MenuItemDrawing)checkedRow.Drawing!;
        Assert.That(checkedDrawing.HasCheckArtwork, Is.True,
            "Adding the submenu image does not remove the existing checkable-row slot.");
        Assert.That(checkedDrawing.Button.CheckState, Is.True);

    }

    [Test]
    public void GubbDarkContextMenuAndSubmenuShadowsStayWithinTheirContentClip()
    {
        using var fixture = new MenuHarness([
            new MenuAction("More", true, null, [new MenuAction("Nested", true, static () => { })])
        ], themes: [SuppliedThemes.GubbDark]);
        Assert.That(fixture.Session.TryOpen(fixture.Context()), Is.EqualTo(MenuOpenResult.Opened));
        Assert.That(fixture.Session.Observe(fixture.Context()), Is.True);
        var facts = new OverlayHostFacts(true, true, true, false, false, true, 1);
        Assert.That(fixture.Session.RouteKey(MenuKeyInput.Down, false, facts).Route, Is.EqualTo(MenuRoute.Consumed));
        Assert.That(fixture.Session.RouteKey(MenuKeyInput.Right, false, facts).Route, Is.EqualTo(MenuRoute.SubmenuOpened));
        Assert.That(fixture.Session.Observe(fixture.Context()), Is.True);
        using ControlFrame frame = fixture.Session.Capture()!;
        CapturedControl[] panes = frame.DrawOrder.Where(item => item.Decoration?.Shadow?.Any(shadow => !shadow.Inset) == true)
            .ToArray();
        Assert.That(panes, Has.Length.EqualTo(2), "The open root menu and submenu each capture an outer shadow.");
        Assert.That(panes.Select(item => item.Clip), Is.All.EqualTo(Content),
            "Both actual popup panes retain the content clip, so outer shadow ink stops at the host edge.");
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

    [Test]
    public void MenuBarRootAndSubmenuStayBelowHeaderPlacementWhileUsingTheFullStyleViewport()
    {
        var actions = new[]
        {
            new MenuAction("More", true, null, Enumerable.Range(0, 5)
                .Select(index => new MenuAction($"Nested {index}", true, static () => { })).ToArray())
        };
        var author = new StyleSheet([StyleRule.ForViewport(".menu-item", [new ViewportRange(minHeight: 390)],
            new StyleDeclaration<LayoutLength>(LayoutProperties.Height,
                StyleValue<LayoutLength>.From(LayoutLength.Pixels(42))))]);
        LogicalBounds placement = new(0, 64, 500, 80);
        using var fixture = new MenuHarness(actions, menuBar: true, authors: [author], placementBounds: placement);
        MenuOperationContext opening = fixture.Context();

        Assert.That(fixture.Session.TryOpen(opening), Is.EqualTo(MenuOpenResult.Opened));
        Assert.That(fixture.Session.Bounds.Y, Is.GreaterThanOrEqualTo(placement.Y));
        Assert.That(fixture.Session.Bounds.Bottom, Is.LessThanOrEqualTo(placement.Bottom));
        Assert.That(fixture.Session.Observe(fixture.Context(resolvePlacement: false)), Is.True,
            "The live session keeps its opening placement when Observe supplies a fresh operation context.");
        TestingMenuSnapshot rootSnapshot = PopupTestingAdapter.CreateMenuSnapshot(fixture.Session, "Menu", includePaneIdentity: true)!;
        TestingMenuRow rootRow = rootSnapshot.Rows.Single();
        Assert.That(GetRowPlacement(fixture.Session, rootSnapshot, rootRow).Height, Is.EqualTo(42),
            "Viewport-conditioned row styles still use the full 400px client height.");

        var facts = new OverlayHostFacts(true, true, true, false, false, true, 1);
        Assert.That(fixture.Session.RouteKey(MenuKeyInput.Right, repeat: false, facts).Route,
            Is.EqualTo(MenuRoute.SubmenuOpened));
        Assert.That(fixture.Session.Observe(fixture.Context(resolvePlacement: false)), Is.True);
        LogicalBounds childBounds = (LogicalBounds)typeof(ContextMenuSession)
            .GetField("_childBounds", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(fixture.Session)!;
        Assert.That(childBounds.Y, Is.GreaterThanOrEqualTo(placement.Y));
        Assert.That(childBounds.Bottom, Is.LessThanOrEqualTo(placement.Bottom));
        Assert.That(childBounds.Height, Is.EqualTo(placement.Height),
            "A tall submenu is clipped to the same space below the headers as its root pane.");
    }

    [Test]
    public void MenuBarPlacementUsesAvailableHeightForScrollingAndInsufficientRoom()
    {
        MenuAction[] actions = Enumerable.Range(0, 12)
            .Select(index => new MenuAction($"Action {index}", true, static () => { })).ToArray();
        LogicalBounds shortPlacement = new(0, 64, 500, 100);
        using (var fixture = new MenuHarness(actions, menuBar: true, placementBounds: shortPlacement))
        {
            MenuOperationContext opening = fixture.Context();
            Assert.That(fixture.Session.TryOpen(opening), Is.EqualTo(MenuOpenResult.Opened));
            Assert.That(fixture.Session.Bounds.Y, Is.GreaterThanOrEqualTo(shortPlacement.Y));
            Assert.That(fixture.Session.Bounds.Bottom, Is.LessThanOrEqualTo(shortPlacement.Bottom));
            Assert.That(fixture.Session.Observe(fixture.Context(resolvePlacement: false)), Is.True);
            TestingMenuSnapshot before = PopupTestingAdapter.CreateMenuSnapshot(fixture.Session, "Menu", includePaneIdentity: true)!;
            Assert.That(before.Rows.Count, Is.LessThan(actions.Length), "Overflow is clipped to the area below the headers.");
            int lastVisibleIndex = before.Rows.Max(row => row.Index);
            Assert.That(fixture.Session.RouteWheel(fixture.Context(resolvePlacement: false),
                fixture.Session.Bounds.X + 20, fixture.Session.Bounds.Y + 20, 0, 100, shift: false), Is.True);
            Assert.That(fixture.Session.Observe(fixture.Context(resolvePlacement: false)), Is.True);
            TestingMenuSnapshot after = PopupTestingAdapter.CreateMenuSnapshot(fixture.Session, "Menu", includePaneIdentity: true)!;
            Assert.That(after.Rows.Any(row => row.Index == 0), Is.False, "Wheel scrolling moves the first row out of view.");
            Assert.That(after.Rows.Max(row => row.Index), Is.GreaterThan(lastVisibleIndex),
                "Wheel scrolling reveals a later action without moving the pane over its header area.");
            Assert.That(fixture.Session.Bounds.Y, Is.GreaterThanOrEqualTo(shortPlacement.Y));
            Assert.That(fixture.Session.Bounds.Bottom, Is.LessThanOrEqualTo(shortPlacement.Bottom));
        }

        using var tooShort = new MenuHarness([new MenuAction("Run", true, static () => { })], menuBar: true,
            placementBounds: new LogicalBounds(0, 64, 500, 41));
        Assert.That(tooShort.Session.TryOpen(tooShort.Context()), Is.EqualTo(MenuOpenResult.InsufficientRoom));
        Assert.That(tooShort.Session.IsOpen, Is.False);

        using var ordinary = new MenuHarness([new MenuAction("Run", true, static () => { })]);
        Assert.That(ordinary.Session.TryOpen(ordinary.Context()), Is.EqualTo(MenuOpenResult.Opened));
        Assert.That(ordinary.Session.Bounds.Y, Is.EqualTo(ordinary.Context().PointerY));
    }

    private static TestingMenuRowPlacement GetRowPlacement(ContextMenuSession session, TestingMenuSnapshot snapshot, TestingMenuRow row)
    {
        var target = new TestingMenuActionTarget("Menu", snapshot.SessionVersion, snapshot.OperationSerial,
            session.TargetRegistrationId, session.TargetAttachment, row.Level, row.Index, row.Label, row.Kind,
            row.PaneGeneration!.Value, row.PaneOpenerIndex!.Value, snapshot.ChildGeneration, snapshot.ChildOpenerIndex,
            snapshot.HasOpenSubmenu, null, null, null);
        Assert.That(PopupTestingAdapter.TryGetMenuActionPlacement(session, target,
            out TestingMenuRowPlacement? placement, out string? detail), Is.True, detail);
        return placement!;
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

        var facts = new OverlayHostFacts(true, true, true, false, false, true, 1);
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
        var facts = new OverlayHostFacts(true, true, true, false, false, true, 1);
        Assert.That(fixture.Session.RouteKey(MenuKeyInput.Down, false, facts).Route, Is.EqualTo(MenuRoute.Consumed));
        Assert.That(fixture.Session.RouteKey(MenuKeyInput.Right, false, facts).Route, Is.EqualTo(MenuRoute.SubmenuOpened));
        Assert.That(fixture.Session.HasOpenSubmenu, Is.True);
        Assert.That(fixture.Session.Observe(fixture.Context()), Is.True);
        Assert.That(PopupTestingAdapter.CreateMenuSnapshot(fixture.Session, null, includePaneIdentity: false)!
            .Rows.Any(row => row.Level == 1 && row.Label == "Nested"), Is.True);
    }

    [Test]
    public void ContextMenuCueFollowsTheActiveSubmenuAndPointerHoverKeepsItHidden()
    {
        using var fixture = new MenuHarness([
            new MenuAction("More", true, null, [new MenuAction("Nested", true, static () => { })])
        ]);
        Assert.That(fixture.Session.TryOpen(fixture.Context(MenuInvocation.Pointer)), Is.EqualTo(MenuOpenResult.Opened));
        Assert.That(fixture.Session.Controls?.FocusedControl?.IsFocusVisible, Is.False);
        Assert.That(fixture.Session.Observe(fixture.Context()), Is.True);

        fixture.Session.PointerMoved(fixture.Session.Bounds.X + 40, fixture.Session.Bounds.Y + 23);

        Assert.That(fixture.Session.HasOpenSubmenu, Is.True);
        Assert.That(fixture.Session.Controls?.FocusedControl?.IsFocusVisible, Is.False);
        Assert.That(fixture.Session.ChildControls?.FocusedControl?.IsFocusVisible, Is.False);
        var facts = new OverlayHostFacts(true, true, true, false, false, true, 1);
        fixture.Session.RouteKey(MenuKeyInput.Down, false, facts);
        Assert.That(fixture.Session.Controls?.FocusedControl?.IsFocusVisible, Is.False);
        Assert.That(fixture.Session.ChildControls?.FocusedControl?.IsFocusVisible, Is.True);

        fixture.Session.RouteKey(MenuKeyInput.Left, false, facts);

        Assert.That(fixture.Session.HasOpenSubmenu, Is.False);
        Assert.That(fixture.Session.Controls?.FocusedControl?.IsFocusVisible, Is.True);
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
        var facts = new OverlayHostFacts(true, true, true, false, false, true, 1);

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
        var facts = new OverlayHostFacts(true, true, true, false, false, true, 1);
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
        var facts = new OverlayHostFacts(true, true, true, false, false, true, 1);
        Assert.That(fixture.Session.RouteKey(MenuKeyInput.Escape, false, facts).Route, Is.EqualTo(MenuRoute.Dismissed));
    }

    [Test]
    public void ContextMenuEscapeRestoresFocusCueForKeyboardAndPointerInvocation()
    {
        using (var keyboard = new MenuHarness(menuBar: true))
        {
            keyboard.Coordinator.SetKeyboardFocus(true);
            Assert.That(keyboard.Coordinator.SetKeyboardTarget(keyboard.Target), Is.True);
            Assert.That(keyboard.Session.TryOpen(keyboard.Context(MenuInvocation.Keyboard)), Is.EqualTo(MenuOpenResult.Opened));
            Assert.That(keyboard.Session.Observe(keyboard.Context(MenuInvocation.Keyboard)), Is.True);
            var facts = new OverlayHostFacts(true, true, true, false, false, true, 1);
            Assert.That(keyboard.Session.RouteKey(MenuKeyInput.Escape, false, facts).Route, Is.EqualTo(MenuRoute.Dismissed));

            Assert.That(keyboard.Session.Dismiss(keyboard.Context(MenuInvocation.Keyboard), restoreSavedControl: true), Is.True);

            Assert.That(keyboard.Coordinator.FocusedControl, Is.SameAs(keyboard.Target));
            Assert.That(keyboard.Target.IsFocusVisible, Is.True);
        }

        using (var pointer = new MenuHarness())
        {
            pointer.Coordinator.SetKeyboardFocus(true);
            Assert.That(pointer.Coordinator.SetKeyboardTarget(pointer.Target), Is.True);
            Assert.That(pointer.Session.TryOpen(pointer.Context(MenuInvocation.Pointer)), Is.EqualTo(MenuOpenResult.Opened));
            Assert.That(pointer.Session.Observe(pointer.Context(MenuInvocation.Pointer)), Is.True);
            var right = new MenuPointerButton(MenuPointerButtonKind.Right);
            Assert.That(pointer.Session.RoutePointerPress(pointer.Context(MenuInvocation.Pointer), right, 480, 380).Route,
                Is.EqualTo(MenuRoute.Dismissed));

            Assert.That(pointer.Session.Dismiss(pointer.Context(MenuInvocation.Pointer), restoreSavedControl: true), Is.True);

            Assert.That(pointer.Coordinator.FocusedControl, Is.SameAs(pointer.Target));
            Assert.That(pointer.Target.IsFocusVisible, Is.False);
        }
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
