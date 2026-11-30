using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Themes;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class StatusBarTransitionClockTests
{
    [Test]
    public void Drawable_status_bar_transition_requests_paint_and_retires_when_the_band_is_removed()
    {
        using var fixture = new ManagedWindowFixture();
        fixture.Root.SetStyleSheets([TransitionSheet()]);
        var bar = new StatusBar([new StatusBarPanel("Ready")]);
        SetFromTransitionState(bar);
        fixture.Window.SetStatusBar(bar);
        fixture.Window.Paint();

        SetToTransitionState(bar);
        fixture.Window.Paint();

        Assert.That(fixture.Window.Coordinator!.HasActiveTransitions, Is.False);
        Assert.That(fixture.Native.LastContinuousRendering, Is.True,
            "The status band owns the only active transition, so it must keep frames scheduled.");

        bar.RemoveClass("clock-transition");
        bar.AddClass("clock-no-transition");
        fixture.Window.Paint();
        Assert.That(fixture.Native.LastContinuousRendering, Is.False,
            "Removing the transition must retire the status-band paint demand.");

        bar.RemoveClass("clock-to");
        bar.AddClass("clock-from");
        bar.AddClass("clock-no-transition");
        fixture.Window.Paint();
        bar.RemoveClass("clock-no-transition");
        bar.AddClass("clock-transition");
        SetToTransitionState(bar);
        fixture.Window.Paint();
        Assert.That(fixture.Native.LastContinuousRendering, Is.True);

        fixture.Window.SetStatusBar(new StatusBar([new StatusBarPanel("Replacement")]));
        fixture.Window.Paint();
        Assert.That(fixture.Native.LastContinuousRendering, Is.False,
            "Replacing the band must retire the previous coordinator's transition demand.");

        fixture.Window.SetStatusBar(null);
        fixture.Window.Paint();
        Assert.That(fixture.Native.LastContinuousRendering, Is.False);
    }

    [Test]
    public void Hidden_status_bar_transition_does_not_request_continuous_paint()
    {
        using var fixture = new ManagedWindowFixture();
        fixture.Root.SetStyleSheets([TransitionSheet()]);
        var bar = new StatusBar([new StatusBarPanel("Ready")]);
        bar.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
        SetFromTransitionState(bar);
        fixture.Window.SetStatusBar(bar);
        fixture.Window.Paint();
        SetToTransitionState(bar);

        fixture.Window.Paint();

        Assert.That(fixture.Native.LastContinuousRendering, Is.False);
    }

    [Test]
    public void Main_and_status_bar_transitions_both_keep_the_same_paint_loop_active()
    {
        using var fixture = new ManagedWindowFixture();
        fixture.Root.SetStyleSheets([TransitionSheet()]);
        SetFromTransitionState(fixture.MainTarget);
        var bar = new StatusBar([new StatusBarPanel("Ready")]);
        SetFromTransitionState(bar);
        fixture.Window.SetStatusBar(bar);
        fixture.Window.Paint();

        SetToTransitionState(fixture.MainTarget);
        SetToTransitionState(bar);
        fixture.Window.Paint();

        Assert.That(fixture.Window.Coordinator!.HasActiveTransitions, Is.True);
        Assert.That(fixture.Native.LastContinuousRendering, Is.True);
    }

    [Test]
    public void System_theme_pair_validates_both_slots_before_replacing_open_and_future_owned_window_themes()
    {
        using var fixture = new ManagedWindowFixture(UiSystemAppearance.Light, openThroughContext: true);
        StyleSheet light = PairTheme(ThemeAppearance.Light, 30);
        StyleSheet dark = PairTheme(ThemeAppearance.Dark, 60);
        fixture.Context.SetSystemThemePair(light, dark);
        AssertTheme(fixture.Root, light);

        StyleSheet invalidLight = InvalidPairTheme(ThemeAppearance.Light);
        StyleSheet invalidDark = InvalidPairTheme(ThemeAppearance.Dark);
        Assert.Throws<ArgumentException>(() => fixture.Context.SetSystemThemePair(invalidLight, dark),
            "the active light sheet must be validated before either pair member is published");
        AssertTheme(fixture.Root, light);
        Assert.Throws<ArgumentException>(() => fixture.Context.SetSystemThemePair(light, invalidDark),
            "the inactive dark sheet must be validated before either pair member is published");
        AssertTheme(fixture.Root, light);

        fixture.ReportSystemAppearance(UiSystemAppearance.Dark);
        AssertTheme(fixture.Root, dark);
        using var ownedRoot = new UiRoot();
        using var ownedWindow = fixture.OpenOwnedWindow(ownedRoot, "owned theme pair");
        AssertTheme(ownedRoot, dark);

        fixture.ReportSystemAppearance(UiSystemAppearance.Light);
        AssertTheme(fixture.Root, light);
        AssertTheme(ownedRoot, light);
        fixture.ReportSystemAppearance(UiSystemAppearance.Dark);
        AssertTheme(fixture.Root, dark);
        AssertTheme(ownedRoot, dark);

        StyleSheet replacementLight = PairTheme(ThemeAppearance.Light, 90);
        StyleSheet replacementDark = PairTheme(ThemeAppearance.Dark, 120);
        fixture.Context.SetSystemThemePair(replacementLight, replacementDark);
        AssertTheme(fixture.Root, replacementDark);
        AssertTheme(ownedRoot, replacementDark);

        fixture.ReportSystemAppearance(UiSystemAppearance.Light);
        AssertTheme(fixture.Root, replacementLight);
        AssertTheme(ownedRoot, replacementLight);
    }

    [Test]
    public void System_theme_change_notifies_each_inherited_window_once_and_preserves_a_pinned_window_when_a_subscriber_throws()
    {
        using var fixture = new ManagedWindowFixture(UiSystemAppearance.Light, openThroughContext: true);
        StyleSheet light = PairTheme(ThemeAppearance.Light, 30);
        StyleSheet dark = PairTheme(ThemeAppearance.Dark, 60);
        fixture.Context.SetSystemThemePair(light, dark);
        using var secondRoot = new UiRoot();
        using var secondWindow = fixture.OpenRegisteredWindow(secondRoot, "second inherited");
        using var pinnedRoot = new UiRoot();
        StyleSheet pinned = PairTheme(ThemeAppearance.Unspecified, 90);
        pinnedRoot.SetThemeStyleSheets([pinned]);
        using var pinnedWindow = fixture.OpenRegisteredWindow(pinnedRoot, "pinned");

        int firstNotifications = 0, secondNotifications = 0, pinnedNotifications = 0;
        var sentinel = new InvalidOperationException("theme subscriber sentinel");
        fixture.Window.ThemeAppearanceChanged += (_, _) => { firstNotifications++; throw sentinel; };
        secondWindow.ThemeAppearanceChanged += (_, _) => secondNotifications++;
        pinnedWindow.ThemeAppearanceChanged += (_, _) => pinnedNotifications++;

        InvalidOperationException? observed = Assert.Throws<InvalidOperationException>(
            () => fixture.ReportSystemAppearance(UiSystemAppearance.Dark));

        Assert.That(observed, Is.SameAs(sentinel));
        Assert.That(firstNotifications, Is.EqualTo(1));
        Assert.That(secondNotifications, Is.EqualTo(1));
        Assert.That(pinnedNotifications, Is.Zero);
        AssertTheme(fixture.Root, dark);
        AssertTheme(secondRoot, dark);
        AssertTheme(pinnedRoot, pinned);
    }

    [Test]
    public void Reentrant_fixed_theme_policy_from_first_window_subscriber_survives_old_system_theme_update()
    {
        using var fixture = new ManagedWindowFixture(UiSystemAppearance.Light, openThroughContext: true);
        StyleSheet light = PairTheme(ThemeAppearance.Light, 30);
        StyleSheet dark = PairTheme(ThemeAppearance.Dark, 60);
        fixture.Context.SetSystemThemePair(light, dark);
        using var secondRoot = new UiRoot();
        using var secondWindow = fixture.OpenRegisteredWindow(secondRoot, "second inherited");
        StyleSheet newer = PairTheme(ThemeAppearance.Light, 120);
        int callbackCount = 0;
        EventHandler<UiWindowThemeAppearanceChangedEventArgs> handler = null!;
        handler = (_, _) =>
        {
            callbackCount++;
            fixture.Window.ThemeAppearanceChanged -= handler;
            fixture.Context.SetFixedThemeStyleSheets([newer]);
        };
        fixture.Window.ThemeAppearanceChanged += handler;

        fixture.ReportSystemAppearance(UiSystemAppearance.Dark);

        Assert.That(callbackCount, Is.EqualTo(1));
        Assert.That(fixture.Context.ThemeMode, Is.EqualTo(UiThemeMode.Fixed));
        AssertTheme(fixture.Root, newer);
        AssertTheme(secondRoot, newer);
        using var ownedRoot = new UiRoot();
        using var ownedWindow = fixture.OpenOwnedWindow(ownedRoot, "newer fixed policy");
        AssertTheme(ownedRoot, newer);
    }

    [Test]
    public void Frame_theme_setter_rejects_invalid_sheet_repeatedly_without_publishing_caption_state()
    {
        using var fixture = new ManagedWindowFixture(openThroughContext: true);
        fixture.Window.SetFrameThemeStyleSheets([SuppliedThemes.WindowsXpBlue]);
        Assert.That(fixture.Window.EffectiveCaptionLayout, Is.EqualTo(CaptionLayout.Ordinary));
        long generation = fixture.Window.CaptionLayoutGeneration;
        int invalidations = fixture.Native.InvalidateCount;
        int captionLayoutChanges = fixture.Native.CaptionLayoutChangeCount;
        StyleSheet invalid = InvalidPairTheme(ThemeAppearance.Light);

        Assert.Throws<ArgumentException>(() => fixture.Window.SetFrameThemeStyleSheets([invalid]));
        Assert.Throws<ArgumentException>(() => fixture.Window.SetFrameThemeStyleSheets([invalid]));
        Assert.That(fixture.Window.EffectiveCaptionLayout, Is.EqualTo(CaptionLayout.Ordinary));
        Assert.That(fixture.Window.CaptionLayoutGeneration, Is.EqualTo(generation));
        Assert.That(fixture.Native.InvalidateCount, Is.EqualTo(invalidations));
        Assert.That(fixture.Native.CaptionLayoutChangeCount, Is.EqualTo(captionLayoutChanges));

        fixture.Window.SetFrameThemeStyleSheets([SuppliedThemes.Windows7]);
        Assert.That(fixture.Window.EffectiveCaptionLayout, Is.EqualTo(CaptionLayout.Grouped));
        Assert.That(fixture.Window.CaptionLayoutGeneration, Is.EqualTo(generation + 1));
        Assert.That(fixture.Native.InvalidateCount, Is.EqualTo(invalidations + 1));
        Assert.That(fixture.Native.CaptionLayoutChangeCount, Is.EqualTo(captionLayoutChanges + 1));
        Assert.That(fixture.Native.LastCaptionLayoutGeneration, Is.EqualTo(generation + 1));
    }

    [Test]
    public void Geometry_changed_during_drawing_capture_skips_stale_frame_then_submits_current_geometry()
    {
        using var fixture = new ManagedWindowFixture();
        WindowGeometry updatedGeometry = new(new LogicalBounds(0, 0, 321, 240), 1);
        var control = new GeometryChangingControl(() =>
        {
            fixture.Native.SetGeometry(updatedGeometry);
            fixture.Window.OnGeometryChanged();
        });
        control.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        control.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
        fixture.Root.Add(control);

        Assert.That(fixture.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Skipped));
        Assert.That(control.CaptureCount, Is.EqualTo(1), "The change must happen during drawing capture.");
        Assert.That(fixture.Window.Geometry, Is.EqualTo(updatedGeometry),
            "The window must hold the new geometry after the callback returns.");
        Assert.That(fixture.DrawCount, Is.Zero, "A frame captured against stale geometry must not reach the renderer.");

        Assert.That(fixture.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        Assert.That(fixture.DrawCount, Is.EqualTo(1), "The next paint should submit exactly once.");
    }

    [Test]
    public void WindowTitlePublishesOnlyAfterNativeSuccessAndSameValueIsANoOp()
    {
        using var fixture = new ManagedWindowFixture();
        string oldTitle = fixture.Window.Title;
        Assert.That(fixture.Native.Title, Is.EqualTo(oldTitle));
        int invalidations = fixture.Native.InvalidateCount;
        int accessibilityChanges = fixture.Native.AccessibilityChangeCount;
        int writes = fixture.Native.TitleWriteCount;
        var sentinel = new InvalidOperationException("injected SetTitle failure");
        fixture.Native.NextTitleFailure = sentinel;

        InvalidOperationException actual = Assert.Throws<InvalidOperationException>(() => fixture.Window.Title = "rejected")!;

        Assert.That(actual, Is.SameAs(sentinel));
        Assert.That(fixture.Window.Title, Is.EqualTo(oldTitle));
        Assert.That(fixture.Native.Title, Is.EqualTo(oldTitle));
        Assert.That(fixture.Native.TitleWriteCount, Is.EqualTo(writes + 1));
        Assert.That(fixture.Native.InvalidateCount, Is.EqualTo(invalidations));
        Assert.That(fixture.Native.AccessibilityChangeCount, Is.EqualTo(accessibilityChanges));

        fixture.Window.Title = "accepted";
        Assert.That(fixture.Window.Title, Is.EqualTo("accepted"));
        Assert.That(fixture.Native.Title, Is.EqualTo("accepted"));
        Assert.That(fixture.Native.TitleWriteCount, Is.EqualTo(writes + 2));
        Assert.That(fixture.Native.InvalidateCount, Is.EqualTo(invalidations + 1));
        Assert.That(fixture.Native.AccessibilityChangeCount, Is.EqualTo(accessibilityChanges + 1));

        fixture.Window.Title = "accepted";
        Assert.That(fixture.Native.TitleWriteCount, Is.EqualTo(writes + 2));
        Assert.That(fixture.Native.InvalidateCount, Is.EqualTo(invalidations + 1));
        Assert.That(fixture.Native.AccessibilityChangeCount, Is.EqualTo(accessibilityChanges + 1));
    }

    [Test]
    public void ReentrantNewerNativeTitleRemainsTheCommittedManagedTitle()
    {
        using var fixture = new ManagedWindowFixture();
        int invalidations = fixture.Native.InvalidateCount;
        int accessibilityChanges = fixture.Native.AccessibilityChangeCount;
        int writes = fixture.Native.TitleWriteCount;
        fixture.Native.AfterTitleWrite = title =>
        {
            if (title != "outer") return;
            fixture.Native.AfterTitleWrite = null;
            fixture.Window.Title = "newer";
        };

        fixture.Window.Title = "outer";

        Assert.That(fixture.Native.TitleWriteCount, Is.EqualTo(writes + 2));
        Assert.That(fixture.Native.Title, Is.EqualTo("newer"));
        Assert.That(fixture.Window.Title, Is.EqualTo("newer"));
        Assert.That(fixture.Native.InvalidateCount, Is.EqualTo(invalidations + 1));
        Assert.That(fixture.Native.AccessibilityChangeCount, Is.EqualTo(accessibilityChanges + 1));
    }

    private sealed class ManagedWindowFixture : IDisposable
    {
        private readonly FakeNativeContext _contextNative;
        private readonly FakeRenderFactory _factory = new();
        private readonly UiRoot _root = new();
        private readonly UiContext _context;
        private readonly UiRendering _rendering;

        internal FakeNativeWindow Native { get; }
        internal int DrawCount => _factory.DrawCount;
        internal UiRoot Root => _root;
        internal UiContext Context => _context;
        internal UiElement MainTarget { get; } = new() { Tag = "div" };
        internal UiWindow Window { get; }

        internal ManagedWindowFixture(UiSystemAppearance appearance = UiSystemAppearance.Unavailable,
            bool openThroughContext = false)
        {
            _contextNative = new FakeNativeContext(appearance);
            MainTarget.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            MainTarget.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
            _root.Add(MainTarget);
            _rendering = new UiRendering(_factory);
            _context = new UiContext(_contextNative, _rendering, new UiContextOptions(UiExitMode.Explicit));
            if (openThroughContext)
            {
                Window = _context.OpenWindow(UiContent.Automatic(_root), new UiWindowOptions("status band", 320, 240));
                Native = _contextNative.LastOpenedWindow ?? throw new InvalidOperationException("The context did not open the primary fake window.");
            }
            else
            {
                Native = new FakeNativeWindow();
                Window = new UiWindow(_context, _rendering, UiContent.Automatic(_root),
                    new UiWindowOptions("status band", 320, 240), new EmptyBinding());
                Window.Initialise(Native);
            }
        }

        internal void ReportSystemAppearance(UiSystemAppearance appearance)
        {
            _contextNative.SetAppearance(appearance);
            _context.FollowSystemTheme();
        }

        internal UiWindow OpenRegisteredWindow(UiRoot root, string title, UiWindow? owner = null)
        {
            return _context.OpenWindow(UiContent.Automatic(root), new UiWindowOptions(title, 320, 240, owner));
        }

        internal UiWindow OpenOwnedWindow(UiRoot root, string title) => OpenRegisteredWindow(root, title, Window);

        public void Dispose()
        {
            Window.Dispose();
            _context.Dispose();
            _root.Dispose();
        }
    }

    private static StyleSheet TransitionSheet() => new([
        new StyleRule(".clock-from", new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
            StyleValue<RgbaColor?>.From(new RgbaColor(38, 74, 112, 255)))),
        new StyleRule(".clock-to", new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
            StyleValue<RgbaColor?>.From(new RgbaColor(112, 74, 38, 255)))),
        new StyleRule(".clock-transition", new StyleDeclaration<BorderRadiusTransition>(StyleProperties.Transition,
            StyleValue<BorderRadiusTransition>.From(BorderRadiusTransition.BackgroundColorLinear(10)))),
        new StyleRule(".clock-no-transition", new StyleDeclaration<BorderRadiusTransition>(StyleProperties.Transition,
            StyleValue<BorderRadiusTransition>.From(BorderRadiusTransition.None)))
    ]);

    private static StyleSheet PairTheme(ThemeAppearance appearance, byte blue) => new([
        new StyleRule(".pair-marker", new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
            StyleValue<RgbaColor?>.From(new RgbaColor(30, 60, blue, 255))))
    ], appearance);

    private static StyleSheet InvalidPairTheme(ThemeAppearance appearance) => new([
        new StyleRule(".pair-invalid", new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
            StyleValue<RgbaColor?>.From(new RgbaColor(1, 2, 3, 255)), important: true))
    ], appearance);

    private static void AssertTheme(UiRoot root, StyleSheet expected) =>
        Assert.That(root.ThemeStyleSheets, Is.EqualTo(new[] { expected }));

    private static void SetFromTransitionState(UiElement element)
    {
        element.RemoveClass("clock-to");
        element.AddClass("clock-from");
        element.AddClass("clock-transition");
    }

    private static void SetToTransitionState(UiElement element)
    {
        element.RemoveClass("clock-from");
        element.AddClass("clock-to");
    }

    private sealed class FakeNativeContext : IUiNativeContext
    {
        private UiSystemAppearance _appearance;
        internal FakeNativeWindow? LastOpenedWindow { get; private set; }

        internal FakeNativeContext(UiSystemAppearance appearance) => _appearance = appearance;
        public void Open(IUiNativeWindowClient window)
        {
            var nativeWindow = new FakeNativeWindow();
            LastOpenedWindow = nativeWindow;
            window.Initialise(nativeWindow);
            window.Show();
        }
        public void Run(IUiNativeLoopClient context) => throw new InvalidOperationException("This fixture does not run a native loop.");
        public bool Wake() => true;
        public UiSystemAppearance ReadSystemAppearance() => _appearance;
        public void RetainUntilProcessExit() => throw new InvalidOperationException("This fixture does not retain the process.");
        internal void SetAppearance(UiSystemAppearance appearance) => _appearance = appearance;
        public void Dispose() { }
    }

    private sealed class FakeNativeWindow : IUiNativeWindow
    {
        private UiGeometrySnapshot _geometry = CreateGeometry(320);
        internal string? Title { get; private set; } = "status band";
        internal int TitleWriteCount { get; private set; }
        internal int InvalidateCount { get; private set; }
        internal int CaptionLayoutChangeCount { get; private set; }
        internal long LastCaptionLayoutGeneration { get; private set; }
        internal int AccessibilityChangeCount { get; private set; }
        internal Exception? NextTitleFailure { get; set; }
        internal Action<string>? AfterTitleWrite { get; set; }
        internal bool LastContinuousRendering { get; private set; }
        public WindowPostQueue Posts { get; } = new(() => true);
        public UiNativeTarget Target { get; } = new(UiNativeTargetKind.Win32, 0, 1);
        public UiGeometrySnapshot? ReadGeometry() => _geometry;
        internal void SetGeometry(WindowGeometry geometry) => _geometry = CreateGeometry((int)geometry.ContentBounds.Width, geometry);
        private static UiGeometrySnapshot CreateGeometry(int width, WindowGeometry? geometry = null) => new(
            geometry ?? new WindowGeometry(new LogicalBounds(0, 0, width, 240), 1), (uint)width, 268,
            ContentPixelWidth: (uint)width, ContentPixelHeight: 240, StatusBarHeight: 28);
        public void SetTitle(string title)
        {
            TitleWriteCount++;
            if (NextTitleFailure is { } failure)
            {
                NextTitleFailure = null;
                throw failure;
            }
            Title = title;
            AfterTitleWrite?.Invoke(title);
        }
        public void Show() { }
        public void Invalidate() => InvalidateCount++;
        public void CaptionLayoutChanged(long generation)
        {
            CaptionLayoutChangeCount++;
            LastCaptionLayoutGeneration = generation;
        }
        public void NotifyAccessibilityChanged() => AccessibilityChangeCount++;
        public void SetContinuousRendering(bool enabled) => LastContinuousRendering = enabled;
        public void Destroy() { }
        public void CaptureCallbackError(Exception error) => throw error;
    }

    private sealed class FakeRenderFactory : IUiRenderFactory
    {
        internal int DrawCount { get; private set; }
        public void Validate(UiNativeTargetKind kind, UiFrameMode frame) { }
        public void ValidatePreview(UiNativeTargetKind kind) { }
        public void ValidatePreviewCompatible(IUiRenderFactory parentFactory, UiNativeTargetKind kind) { }
        public IUiContentBinding PrepareContent(UiRoot root) => new EmptyBinding();
        public IUiRenderSession Create(UiNativeTarget target, IUiContentBinding binding) => new FakeRenderSession(() => DrawCount++);
        public IUiDirectRenderSession CreateDirect(UiNativeTarget target) => throw new NotSupportedException();
        public IUiPreviewRenderSession CreatePreviewSession() => throw new NotSupportedException();
    }

    private sealed class EmptyBinding : IUiContentBinding
    {
        public void ValidateAttachment(Control control) { }
        public Control? ContinuousControl => null;
        public void ReleaseReservation() { }
    }

    private sealed class FakeRenderSession(Action drew) : IUiRenderSession
    {
        public PlainTextPreparer? PrepareText => null;
        public InlineTextPreparer? PrepareInline => null;
        public TextEditorGeometryPreparer? PrepareEditor => null;
        public TextBoxGeometryPreparer? PrepareTextBox => null;
        public TextContentMeasurer? MeasureText => null;
        public InlineTextMaxContentMeasurer? MeasureInlineMaxContent => null;
        public InlineTextIntrinsicMeasurer? MeasureInlineIntrinsic => null;
        public bool Draw(ICapturedDrawingFrame frame, ICapturedDrawingFrame? overlay,
            UiGeometrySnapshot geometry, UiNativePaintTarget? paintTarget)
        {
            drew();
            return true;
        }
        public UiRetirementResult Retire() => new(UiRetirementState.Retired);
        public void Dispose() { }
    }

    private sealed class GeometryChangingControl(Action onCapture) : Control
    {
        internal int CaptureCount { get; private set; }

        internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default)
        {
            VerifyOwnerThread();
            CaptureCount++;
            if (CaptureCount == 1) onCapture();
            return new RectangleDrawing(new RgbColor(1, 2, 3));
        }
    }
}
