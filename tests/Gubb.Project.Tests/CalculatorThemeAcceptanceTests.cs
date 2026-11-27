using System.Reflection;
using System.Text;
using Gubb.Assets;
using Gubb.Calculator;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Layout;
using Gubb.Shortcuts;
using Gubb.Styling;
using Gubb.Themes;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class CalculatorThemeAcceptanceTests
{
    private static readonly (string Name, StyleSheet Sheet)[] ThemeCases =
    [
        ("Gubb", SuppliedThemes.Gubb), ("GubbLight", SuppliedThemes.GubbLight),
        ("GubbDark", SuppliedThemes.GubbDark), ("WinFormsLight", SuppliedThemes.WinFormsLight),
        ("WinFormsDark", SuppliedThemes.WinFormsDark), ("WindowsXpBlue", SuppliedThemes.WindowsXpBlue),
        ("Windows7", SuppliedThemes.Windows7)
    ];

    [TestCase("html", "Light")]
    [TestCase("html", "Dark")]
    [TestCase("csharp", "Light")]
    [TestCase("csharp", "Dark")]
    public void Calculator_startup_follows_system_appearance_and_keeps_label_and_button_text_readable(string ui, string appearance)
    {
        using var fixture = CalculatorFixture.Open(ui, appearance == "Dark" ? UiSystemAppearance.Dark : UiSystemAppearance.Light);
        StyleSheet expected = appearance == "Dark" ? SuppliedThemes.WinFormsDark : SuppliedThemes.WinFormsLight;
        Assert.That(fixture.Root.ThemeStyleSheets, Has.Count.EqualTo(1));
        Assert.That(fixture.Root.ThemeStyleSheets[0], Is.SameAs(expected), "The default context must select the OS appearance at first window open.");
        AssertReadable(fixture.Root, fixture.Display, fixture.Buttons, 420, 500, fixture.Window, fixture.Captures);
    }

    [TestCase("html", "Light")]
    [TestCase("html", "Dark")]
    [TestCase("csharp", "Light")]
    [TestCase("csharp", "Dark")]
    public void Registered_F6_cycles_all_six_appearances_and_preserves_the_live_calculation(string ui, string appearance)
    {
        using var fixture = CalculatorFixture.Open(ui, appearance == "Dark" ? UiSystemAppearance.Dark : UiSystemAppearance.Light);
        bool dark = appearance == "Dark";
        StyleSheet[] themes = dark
            ? [SuppliedThemes.WinFormsDark, SuppliedThemes.WindowsXpBlue, SuppliedThemes.Windows7,
                SuppliedThemes.Gubb, SuppliedThemes.WinFormsLight, SuppliedThemes.WinFormsDark]
            : [SuppliedThemes.WinFormsDark, SuppliedThemes.WinFormsDark, SuppliedThemes.WindowsXpBlue,
                SuppliedThemes.Windows7, SuppliedThemes.Gubb, SuppliedThemes.WinFormsLight];
        int[] indices = dark ? [2, 3, 4, 5, 0, 1] : [1, 2, 3, 4, 5, 0];
        bool[] instrument = dark ? [true, false, false, false, false, false] : [false, true, false, false, false, false];
        Button[] originalButtons = fixture.Buttons.ToArray();
        foreach (char digit in "12") Assert.That(fixture.Window.DispatchCharacterShortcut(digit, UiKeyModifiers.None, repeat: false), Is.True);
        Assert.That(fixture.Window.DispatchCharacterShortcut('+', UiKeyModifiers.None, repeat: false), Is.True);
        Assert.That(fixture.Display.Text, Is.EqualTo("12"));

        for (int stop = 0; stop < 12; stop++)
        {
            Assert.That(fixture.Window.DispatchFunctionKey((int)Hotkey.F6, UiKeyModifiers.None, repeat: false), Is.True,
                $"F6 must be registered at cycle stop {stop + 1}.");
            int appearanceIndex = indices[stop % 6];
            Assert.That(fixture.Root.ThemeStyleSheets, Has.Count.EqualTo(1));
            Assert.That(fixture.Root.ThemeStyleSheets[0], Is.SameAs(themes[stop % 6]), $"Wrong framework theme at stop {stop + 1}.");
            Assert.That(CalculatorFixture.ReadAppearanceIndex(fixture.Root, fixture.InstrumentStyleSheet), Is.EqualTo(appearanceIndex));
            Assert.That(fixture.Root.StyleSheets, Has.Count.EqualTo(instrument[stop % 6] ? 2 : 1));
            Assert.That(fixture.Root.StyleSheets[0], Is.SameAs(fixture.CalculatorStyleSheet));
            if (instrument[stop % 6]) Assert.That(fixture.Root.StyleSheets[1], Is.SameAs(fixture.InstrumentStyleSheet));
            Assert.That(fixture.Display.Text, Is.EqualTo("12"), "Theme changes must preserve the pending calculation.");
            Assert.That(fixture.LiveDisplay, Is.SameAs(fixture.Display), "Theme changes must preserve the display control instance.");
            Button[] liveButtons = fixture.LiveButtons.ToArray();
            Assert.That(liveButtons.Length, Is.EqualTo(originalButtons.Length));
            for (int index = 0; index < liveButtons.Length; index++) Assert.That(liveButtons[index], Is.SameAs(originalButtons[index]));
            AssertReadable(fixture.Root, fixture.Display, fixture.Buttons, 420, 500, fixture.Window, fixture.Captures);
            if (stop % 6 == 5)
            {
                Assert.That(fixture.Root.ThemeStyleSheets[0], Is.SameAs(dark ? SuppliedThemes.WinFormsDark : SuppliedThemes.WinFormsLight));
                Assert.That(fixture.Root.StyleSheets, Has.Count.EqualTo(1), "A full cycle must restore the starting author composition.");
            }
        }
        Assert.That(fixture.Window.DispatchCharacterShortcut('7', UiKeyModifiers.None, repeat: false), Is.True);
        Assert.That(fixture.Window.DispatchFunctionKey((int)Hotkey.Enter, UiKeyModifiers.None, repeat: false), Is.True);
        Assert.That(fixture.Display.Text, Is.EqualTo("19"), "The calculation must still evaluate after two complete cycles.");
    }

    [Test]
    public void Contrast_ratio_helper_distinguishes_black_white_and_equal_colours()
    {
        Assert.That(Contrast(new RgbColor(0, 0, 0), RgbColor.White), Is.EqualTo(21).Within(.001));
        Assert.That(Contrast(RgbColor.White, RgbColor.White), Is.EqualTo(1).Within(.001));
    }

    [TestCaseSource(nameof(CoreThemes))]
    public void Supplied_theme_has_readable_plain_label_and_button_text((string Name, StyleSheet Sheet) theme)
    {
        using var root = new UiRoot();
        var label = new Label { Text = "Readable sample" };
        var button = new Button("Action");
        if (theme.Name is "GubbLight" or "GubbDark") root.AddClass("gubb-surface");
        root.Add(label);
        root.Add(button);
        root.SetThemeStyleSheets([theme.Sheet]);
        new StyleResolver().Update(root, 420, 500);
        AssertTextContrast(root, label, theme.Name + " label");
        AssertTextContrast(root, button, theme.Name + " button");
    }

    private static void AssertReadable(UiRoot root, Label display, IReadOnlyList<Button> buttons, double width, double height,
        UiWindow? window = null, CaptureState? captures = null)
    {
        if (window is not null) PaintFresh(window, captures!);
        else new StyleResolver().Update(root, width, height);
        Assert.That(display.Text, Is.Not.Empty, "The display must contain visible text.");
        AssertTextContrast(root, display, "Calculator display", captures);
        Assert.That(buttons, Is.Not.Empty);
        foreach (Button button in buttons.Where(button => button.IsEnabled))
            AssertTextContrast(root, button, $"Calculator button #{button.Id}", captures);
        AssertButtonInteractionStatesReadable(root, buttons, window, captures);
    }

    private static void AssertButtonInteractionStatesReadable(UiRoot root, IReadOnlyList<Button> buttons, UiWindow? window, CaptureState? captures)
    {
        foreach (Button button in buttons.Where(button => button.IsEnabled))
        {
            Assert.That(window, Is.Not.Null, "Interaction-state coverage requires the managed host coordinator.");
            ControlCoordinator coordinator = window!.Coordinator ?? throw new AssertionException("The test window has no managed coordinator.");
            Assert.That(coordinator.TryGetPreviewBounds(button, out LogicalBounds bounds, out LogicalBounds clip), Is.True,
                $"Button #{button.Id} must expose its actual layout bounds.");
            LogicalBounds target = bounds.Intersect(clip);
            Assert.That(target.Width, Is.GreaterThan(0));
            Assert.That(target.Height, Is.GreaterThan(0));
            double x = target.X + target.Width / 2, y = target.Y + target.Height / 2;
            coordinator.CancelInputAndClearHover();
            coordinator.SetKeyboardFocus(false);
            PaintFresh(window, captures!);
            Assert.That((button.IsHovered, button.IsFocused, button.IsActive), Is.EqualTo((false, false, false)),
                "The managed input reset must restore the normal state before its contrast check.");
            AssertTextContrast(root, button, $"Calculator button #{button.Id} normal state", captures);

            coordinator.PointerMoved(x, y);
            PaintFresh(window, captures!);
            Assert.That(button.IsHovered, Is.True, "Managed pointer movement must admit the hover state.");
            AssertTextContrast(root, button, $"Calculator button #{button.Id} hover state", captures);

            coordinator.PointerLeft();
            Assert.That(coordinator.SetKeyboardTarget(button), Is.True, "The button must accept the managed keyboard target.");
            coordinator.SetKeyboardFocus(true);
            PaintFresh(window, captures!);
            Assert.That(button.IsFocused, Is.True, "Managed keyboard focus must admit the focus state.");
            AssertTextContrast(root, button, $"Calculator button #{button.Id} focus state", captures);

            coordinator.CancelInputAndClearHover();
            coordinator.SetKeyboardFocus(false);
            coordinator.PointerMoved(x, y);
            Assert.That(coordinator.PointerPressed(x, y), Is.True, "The managed pointer press must be admitted at the actual button bounds.");
            PaintFresh(window, captures!);
            Assert.That(button.IsActive, Is.True, "The managed pointer press must retain the active state.");
            AssertTextContrast(root, button, $"Calculator button #{button.Id} pressed state", captures);
            coordinator.CancelInputAndClearHover();
            coordinator.SetKeyboardFocus(false);
            PaintFresh(window, captures!);
        }
        if (window is null) new StyleResolver().Update(root, 420, 500);
    }

    private static void AssertTextContrast(UiRoot root, UiElement element, string description, CaptureState? captures = null)
    {
        string text = element switch { Label label => label.Text, Button button => button.Caption, _ => string.Empty };
        Assert.That(text, Is.Not.Empty, $"{description} has no text to check.");
        RgbColor foreground;
        RgbColor[] backgrounds;
        string diagnostics;
        if (captures is not null)
        {
            CapturedVisual actual = captures.Get(element);
            Assert.That(actual.Foreground, Is.Not.Null, $"{description} has no captured text drawing.");
            foreground = actual.Foreground!.Value;
            Assert.That(actual.Background is not null || actual.Gradient is not null,
                $"{description} has no captured opaque face decoration; failing closed instead of assuming a white canvas. {captures.Describe(element)}");
            backgrounds = CompositeCapturedBackgrounds(element, captures);
            diagnostics = captures.Describe(element);
        }
        else
        {
            Assert.That(element.TryGetEffective(StyleProperties.Color, out EffectiveStyle<RgbColor> resolved), Is.True,
                $"{description} has no resolved foreground.");
            foreground = resolved.Value;
            backgrounds = CompositeBackground(element);
            diagnostics = BackgroundDiagnostic(element);
        }
        foreach (RgbColor background in backgrounds)
            Assert.That(Contrast(foreground, background), Is.GreaterThanOrEqualTo(4.5),
                $"{description} foreground {foreground} has insufficient contrast against composited background {background}. Effective chain: {diagnostics}");
    }

    private static void PaintFresh(UiWindow window, CaptureState captures)
    {
        long previous = captures.Generation;
        window.Paint();
        Assert.That(captures.Generation, Is.GreaterThan(previous), "The host must publish a fresh captured drawing frame before colour assertions.");
    }

    private static RgbColor[] CompositeCapturedBackgrounds(UiElement element, CaptureState captures)
    {
        var chain = new Stack<UiNode>();
        for (UiNode? node = element; node is not null; node = node.Parent) chain.Push(node);
        List<RgbColor> backgrounds = [RgbColor.White];
        while (chain.TryPop(out UiNode? node))
        {
            if (!captures.TryGet(node, out CapturedVisual visual)) continue;
            if (visual.Background is { } colour) backgrounds = backgrounds.Select(background => Composite(colour, background)).ToList();
            if (visual.Gradient is { } gradient) backgrounds = GradientSamples(gradient).ToList();
        }
        return backgrounds.ToArray();
    }

    private static RgbColor[] CompositeBackground(UiElement element)
    {
        var chain = new Stack<UiElement>();
        for (UiNode? node = element; node is UiElement current; node = current.Parent) chain.Push(current);
        List<RgbColor> result = [RgbColor.White];
        while (chain.TryPop(out UiElement? current))
        {
            if (current.TryGetEffective(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> background) && background.Value is { } colour)
                result = result.Select(background => Composite(colour, background)).ToList();
            if (current.TryGetEffective(StyleProperties.BackgroundImage, out EffectiveStyle<CssVerticalGradient?> gradient) && gradient.Value is { } image)
                result = GradientSamples(image).ToList();
        }
        return result.ToArray();
    }

    private static IEnumerable<RgbColor> GradientSamples(CssVerticalGradient gradient)
    {
        foreach (CssGradientStop stop in gradient.Stops) yield return stop.Colour;
        for (int index = 1; index < gradient.Stops.Count; index++)
        {
            CssGradientStop from = gradient.Stops[index - 1], to = gradient.Stops[index];
            yield return new RgbColor(Mid(from.Colour.R, to.Colour.R), Mid(from.Colour.G, to.Colour.G), Mid(from.Colour.B, to.Colour.B));
        }
        static byte Mid(byte first, byte second) => (byte)Math.Round((first + second) / 2d, MidpointRounding.AwayFromZero);
    }

    private static string BackgroundDiagnostic(UiElement element)
    {
        var chain = new Stack<UiElement>();
        for (UiNode? node = element; node is UiElement current; node = current.Parent) chain.Push(current);
        return string.Join(" -> ", chain.Select(current =>
        {
            string colour = current.TryGetEffective(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> bg) ? $"{bg.Value?.ToString() ?? "transparent"}({bg.Source})" : "unset";
            string gradient = current.TryGetEffective(StyleProperties.BackgroundImage, out EffectiveStyle<CssVerticalGradient?> image) ? $"{image.Value?.ToString() ?? "none"}({image.Source})" : "unset";
            return $"{current.Tag ?? current.GetType().Name}[{current.Id}]:bg={colour},image={gradient}";
        }));
    }

    private static RgbColor Composite(RgbaColor foreground, RgbColor background)
    {
        double alpha = foreground.A / 255d;
        return new RgbColor(Channel(foreground.R, background.R, alpha), Channel(foreground.G, background.G, alpha), Channel(foreground.B, background.B, alpha));
        static byte Channel(byte front, byte back, double a) => (byte)Math.Round(front * a + back * (1 - a), MidpointRounding.AwayFromZero);
    }

    private static double Contrast(RgbColor first, RgbColor second)
    {
        double a = Luminance(first), b = Luminance(second);
        return (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
        static double Luminance(RgbColor colour)
        {
            static double Linear(byte component)
            {
                double value = component / 255d;
                return value <= .04045 ? value / 12.92 : Math.Pow((value + .055) / 1.055, 2.4);
            }
            return .2126 * Linear(colour.R) + .7152 * Linear(colour.G) + .0722 * Linear(colour.B);
        }
    }

    private static IEnumerable<(string Name, StyleSheet Sheet)> CoreThemes => ThemeCases;

    private sealed class CalculatorFixture : IDisposable
    {
        private readonly UiContext _context;
        private readonly UiRoot _root;
        private readonly PreparedUi? _prepared;
        private readonly List<IDisposable> _keyRegistrations = [];
        private readonly CaptureState _captures = new();
        internal UiRoot Root => _root;
        internal Label Display { get; }
        internal IReadOnlyList<Button> Buttons { get; }

        private CalculatorFixture(string ui, UiSystemAppearance appearance)
        {
            Assembly assembly = typeof(CalculatorState).Assembly;
            using Stream resource = assembly.GetManifestResourceStream("Gubb.Calculator.calculator.gubb")
                ?? throw new InvalidOperationException("Missing embedded compiled Calculator UI.");
            Assert.That(resource.Length, Is.GreaterThan(0), "Calculator compiled UI bytes must be present in its sample assembly.");
            CompiledUiDescription description = CompiledUiCodec.Read(resource);
            StyleSheet instrument;
            using (Stream stream = assembly.GetManifestResourceStream("Gubb.Calculator.calculator-instrument.gubb")
                ?? throw new InvalidOperationException("Missing embedded compiled Calculator Instrument sheet."))
                instrument = CompiledUiLoader.LoadStyleSheet(CompiledUiCodec.Read(stream));
            State = new CalculatorState();
            Label? display = null;
            Action<Action> perform = action => { action(); if (display is not null) display.Text = State.Display; };
            var handlers = Invoke<IReadOnlyDictionary<string, EventHandler>>("CreateHandlers", State, perform);
            StyleSheet calculatorSheet = CompiledUiLoader.LoadStyleSheet(description);
            InstrumentStyleSheet = instrument;
            _root = new UiRoot();
            UiInstance instance;
            if (ui == "csharp") instance = Invoke<UiInstance>("CreateCSharpUi", (IReadOnlyDictionary<string, EventHandler>)handlers);
            else
            {
                _prepared = CompiledUiLoader.PrepareForRoot(_root, description, handlers);
                instance = _prepared.Instance;
                calculatorSheet = _prepared.StyleSheet;
            }
            _root.Add(instance);
            CalculatorStyleSheet = calculatorSheet;
            InvokeVoid("ApplyAppearance", _root, CalculatorStyleSheet, InstrumentStyleSheet, null);
            Display = instance.Find<Label>("display") ?? throw new InvalidOperationException("Calculator display is missing.");
            display = Display;
            Buttons = FindControls<Button>(instance).ToArray();
            Assert.That(Buttons, Has.Count.EqualTo(19), "Both authoring routes must materialise all compiled Calculator controls.");
            var rendering = new UiRendering(new HeadlessRenderFactory(_captures));
            _context = new UiContext(new HeadlessNativeContext(appearance), rendering, new UiContextOptions(UiExitMode.Explicit));
            Window = _context.OpenWindow(UiContent.Automatic(_root), new UiWindowOptions("Calculator acceptance", 420, 500));
            InvokeVoid("RegisterKeyboard", _root, Window, _keyRegistrations, perform, State, CalculatorStyleSheet, InstrumentStyleSheet);
        }

        internal UiWindow Window { get; }
        internal CalculatorState State { get; }
        internal StyleSheet CalculatorStyleSheet { get; }
        internal StyleSheet InstrumentStyleSheet { get; }
        internal CaptureState Captures => _captures;
        internal Label LiveDisplay => FindControls<Label>(_root).Single(label => label.Id == "display");
        internal IReadOnlyList<Button> LiveButtons => FindControls<Button>(_root).ToArray();
        internal static CalculatorFixture Open(string ui, UiSystemAppearance appearance) => new(ui, appearance);
        internal static int ReadAppearanceIndex(UiRoot root, StyleSheet instrument) => Invoke<int>("ReadAppearanceIndex", root, instrument);
        private static T Invoke<T>(string name, params object[] args)
        {
            MethodInfo method = typeof(Gubb.Calculator.Program).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)!;
            return (T)(method.Invoke(null, args) ?? throw new InvalidOperationException($"{name} returned null."));
        }
        private static void InvokeVoid(string name, params object?[] args) =>
            typeof(Gubb.Calculator.Program).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, args);
        private static IEnumerable<T> FindControls<T>(UiNode node) where T : UiElement
        {
            foreach (UiNode child in node.Children)
            {
                if (child is T match) yield return match;
                foreach (T nested in FindControls<T>(child)) yield return nested;
            }
        }
        public void Dispose()
        {
            foreach (IDisposable registration in _keyRegistrations) registration.Dispose();
            Window.Dispose(); _context.Dispose(); _prepared?.Dispose(); _root.Dispose();
        }
    }

    private sealed class HeadlessNativeContext(UiSystemAppearance appearance) : IUiNativeContext
    {
        private readonly HeadlessNativeWindow _window = new();
        public void Open(IUiNativeWindowClient window) { window.Initialise(_window); window.Show(); }
        public void Run(IUiNativeLoopClient context) => throw new NotSupportedException();
        public bool Wake() => true;
        public UiSystemAppearance ReadSystemAppearance() => appearance;
        public void RetainUntilProcessExit() => throw new NotSupportedException();
        public void Dispose() { }
    }

    private sealed class HeadlessNativeWindow : IUiNativeWindow
    {
        public WindowPostQueue Posts { get; } = new(() => true);
        public UiNativeTarget Target { get; } = new(UiNativeTargetKind.Win32, 0, 1);
        public UiGeometrySnapshot? ReadGeometry() => new(new WindowGeometry(new LogicalBounds(0, 0, 420, 500), 1), 420, 500, ContentPixelWidth: 420, ContentPixelHeight: 500);
        public void SetTitle(string title) { }
        public void Show() { }
        public void Invalidate() { }
        public void SetContinuousRendering(bool enabled) { }
        public void Destroy() { }
        public void CaptureCallbackError(Exception error) => throw error;
    }

    private sealed class HeadlessRenderFactory : IUiRenderFactory
    {
        private readonly CaptureState _captures;
        internal HeadlessRenderFactory(CaptureState captures) => _captures = captures;
        public void Validate(UiNativeTargetKind kind, UiFrameMode frame) { }
        public void ValidatePreview(UiNativeTargetKind kind) { }
        public void ValidatePreviewCompatible(IUiRenderFactory parentFactory, UiNativeTargetKind kind) { }
        public IUiContentBinding PrepareContent(UiRoot root) => new EmptyBinding();
        public IUiRenderSession Create(UiNativeTarget target, IUiContentBinding binding) => new HeadlessRenderSession(_captures);
        public IUiDirectRenderSession CreateDirect(UiNativeTarget target) => throw new NotSupportedException();
        public IUiPreviewRenderSession CreatePreviewSession() => throw new NotSupportedException();
    }

    private sealed class EmptyBinding : IUiContentBinding
    {
        public void ValidateAttachment(Control control) { }
        public Control? ContinuousControl => null;
        public void ReleaseReservation() { }
    }

    private sealed class HeadlessRenderSession(CaptureState captures) : IUiRenderSession
    {
        public PlainTextPreparer? PrepareText => null;
        public InlineTextPreparer? PrepareInline => null;
        public TextEditorGeometryPreparer? PrepareEditor => null;
        public TextBoxGeometryPreparer? PrepareTextBox => null;
        public TextContentMeasurer? MeasureText => static (text, _, size, _, _, _) =>
        {
            double advance = size * .56;
            double line = size * 1.2;
            double max = text.EnumerateRunes().Count() * advance;
            double min = text.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Select(word => word.EnumerateRunes().Count() * advance).DefaultIfEmpty(0).Max();
            return new TextContentMetrics(min, max, line);
        };
        public InlineTextMaxContentMeasurer? MeasureInlineMaxContent => null;
        public InlineTextIntrinsicMeasurer? MeasureInlineIntrinsic => null;
        public bool Draw(ICapturedDrawingFrame frame, ICapturedDrawingFrame? overlay, UiGeometrySnapshot geometry, UiNativePaintTarget? paintTarget)
        {
            captures.Publish(frame);
            return true;
        }
        public UiRetirementResult Retire() => new(UiRetirementState.Retired);
        public void Dispose() { }
    }

    private sealed record CapturedVisual(RgbColor? Foreground, RgbaColor? Background, CssVerticalGradient? Gradient);

    private sealed class CaptureState
    {
        private Dictionary<UiNode, CapturedVisual> _visuals = new(ReferenceEqualityComparer.Instance);
        internal long Generation { get; private set; }

        internal void Publish(ICapturedDrawingFrame frame)
        {
            if (frame is not ControlFrame controls) return;
            var next = new Dictionary<UiNode, CapturedVisual>(ReferenceEqualityComparer.Instance);
            var decorations = new Dictionary<LogicalBounds, CapturedBoxDecoration>();
            foreach (CapturedControl control in controls.DrawOrder)
            {
                if (control.Origin is not { } origin)
                {
                    if (control.Decoration is { } decoration) decorations[control.Bounds] = decoration;
                    continue;
                }
                CapturedBoxDecoration? box = control.Decoration;
                if (box is null && decorations.TryGetValue(control.Bounds, out CapturedBoxDecoration? priorDecoration))
                    box = priorDecoration;
                RgbColor? foreground = control.Drawing switch
                {
                    LabelDrawing label => label.Foreground,
                    PreparedLabelDrawing label => label.Foreground,
                    ButtonDrawing button => button.Foreground,
                    _ => null
                };
                RgbaColor? drawingBackground = control.Drawing switch
                {
                    LabelDrawing label => label.BackgroundColor,
                    PreparedLabelDrawing label => label.BackgroundColor,
                    ButtonDrawing button => button.BackgroundColor,
                    _ => null
                };
                RgbaColor? background = drawingBackground ?? box?.Background;
                CssVerticalGradient? gradient = box?.BackgroundImage;
                if (next.TryGetValue(origin, out CapturedVisual? previous))
                {
                    foreground ??= previous.Foreground;
                    background ??= previous.Background;
                    gradient ??= previous.Gradient;
                }
                next[origin] = new CapturedVisual(foreground, background, gradient);
            }
            _visuals = next;
            Generation++;
        }

        internal bool TryGet(UiNode node, out CapturedVisual visual) => _visuals.TryGetValue(node, out visual!);
        internal CapturedVisual Get(UiElement element) => _visuals.TryGetValue(element, out CapturedVisual? visual)
            ? visual : throw new AssertionException($"No current captured visual exists for '{element.Id ?? element.Tag ?? element.GetType().Name}'.");
        internal string Describe(UiElement element)
        {
            var chain = new Stack<UiNode>();
            for (UiNode? node = element; node is not null; node = node.Parent) chain.Push(node);
            return string.Join(" -> ", chain.Select(node => _visuals.TryGetValue(node, out CapturedVisual? visual)
                ? $"{node.GetType().Name}[{(node as UiElement)?.Id}]:fg={visual.Foreground},bg={visual.Background},image={visual.Gradient}"
                : $"{node.GetType().Name}:no captured drawing"));
        }
    }
}
