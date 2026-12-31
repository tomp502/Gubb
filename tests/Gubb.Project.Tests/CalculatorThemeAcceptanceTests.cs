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
        ("GubbLight", SuppliedThemes.GubbLight), ("GubbDark", SuppliedThemes.GubbDark),
        ("WindowsXpBlue", SuppliedThemes.WindowsXpBlue),
        ("Windows7", SuppliedThemes.Windows7),
        ("Gubb Vivid", SuppliedThemes.GubbVivid)
    ];

    [TestCase("html", "Light")]
    [TestCase("html", "Dark")]
    [TestCase("csharp", "Light")]
    [TestCase("csharp", "Dark")]
    [TestCase("xaml", "Light")]
    [TestCase("xaml", "Dark")]
    [TestCase("qt", "Light")]
    [TestCase("qt", "Dark")]
    public void Calculator_starts_in_Gubb_Vivid_regardless_of_system_appearance(string ui, string appearance)
    {
        using var fixture = CalculatorFixture.Open(ui, appearance == "Dark" ? UiSystemAppearance.Dark : UiSystemAppearance.Light);
        Assert.That(fixture.Root.ThemeStyleSheets, Has.Count.EqualTo(1));
        Assert.That(fixture.Root.ThemeStyleSheets[0], Is.SameAs(SuppliedThemes.GubbVivid));
        Assert.That(fixture.Root.StyleSheets, Has.Count.EqualTo(1));
        AssertReadable(fixture.Root, fixture.Display, fixture.Buttons, 420, 500, fixture.Window, fixture.Captures);
    }

    [TestCase("html")]
    [TestCase("csharp")]
    [TestCase("xaml")]
    [TestCase("qt")]
    public void Registered_F6_cycles_all_six_appearances_and_preserves_the_live_calculation(string ui)
    {
        using var fixture = CalculatorFixture.Open(ui, UiSystemAppearance.Light);
        (StyleSheet Theme, StyleSheet? Overlay)[] cycle =
        [
            (SuppliedThemes.GubbLight, null),
            (SuppliedThemes.GubbDark, null),
            (SuppliedThemes.GubbDark, fixture.InstrumentStyleSheet),
            (SuppliedThemes.WindowsXpBlue, null),
            (SuppliedThemes.Windows7, null),
            (SuppliedThemes.GubbVivid, null)
        ];
        Button[] originalButtons = fixture.Buttons.ToArray();
        foreach (char digit in "12") Assert.That(fixture.Window.DispatchCharacterShortcut(digit, UiKeyModifiers.None, repeat: false), Is.True);
        Assert.That(fixture.Window.DispatchCharacterShortcut('+', UiKeyModifiers.None, repeat: false), Is.True);
        Assert.That(fixture.Display.Text, Is.EqualTo("12"));

        for (int stop = 0; stop < 2 * cycle.Length; stop++)
        {
            Assert.That(fixture.Window.DispatchFunctionKey((int)Hotkey.F6, UiKeyModifiers.None, repeat: false), Is.True,
                $"F6 must be registered at cycle stop {stop + 1}.");
            int appearanceIndex = stop % cycle.Length;
            var (theme, overlay) = cycle[appearanceIndex];
            Assert.That(fixture.Root.ThemeStyleSheets, Has.Count.EqualTo(1));
            Assert.That(fixture.Root.ThemeStyleSheets[0], Is.SameAs(theme), $"Wrong framework theme at stop {stop + 1}.");
            Assert.That(fixture.ReadAppearanceIndex(), Is.EqualTo(appearanceIndex));
            Assert.That(fixture.Root.StyleSheets, Has.Count.EqualTo(overlay is null ? 1 : 2));
            Assert.That(fixture.Root.StyleSheets[0], Is.SameAs(fixture.CalculatorStyleSheet));
            if (overlay is not null)
                Assert.That(fixture.Root.StyleSheets[1], Is.SameAs(overlay));
            Assert.That(fixture.Display.Text, Is.EqualTo("12"), "Theme changes must preserve the pending calculation.");
            Assert.That(fixture.LiveDisplay, Is.SameAs(fixture.Display), "Theme changes must preserve the display control instance.");
            Button[] liveButtons = fixture.LiveButtons.ToArray();
            Assert.That(liveButtons.Length, Is.EqualTo(originalButtons.Length));
            for (int index = 0; index < liveButtons.Length; index++) Assert.That(liveButtons[index], Is.SameAs(originalButtons[index]));
            AssertReadable(fixture.Root, fixture.Display, fixture.Buttons, 420, 500, fixture.Window, fixture.Captures);
        }
        Assert.That(fixture.Window.DispatchCharacterShortcut('7', UiKeyModifiers.None, repeat: false), Is.True);
        Assert.That(fixture.Window.DispatchFunctionKey((int)Hotkey.Enter, UiKeyModifiers.None, repeat: false), Is.True);
        Assert.That(fixture.Display.Text, Is.EqualTo("19"), "The calculation must still evaluate after two complete cycles.");
    }

    [TestCase(8, 44d)]
    [TestCase(9, 28d)]
    [TestCase(16, 28d)]
    [TestCase(17, 20d)]
    [TestCase(24, 20d)]
    [TestCase(25, 16d)]
    public void The_display_shrinks_text_as_a_long_number_is_entered(int length, double expectedSize)
    {
        using var fixture = CalculatorFixture.Open("html", UiSystemAppearance.Light);
        for (int digit = 0; digit < length; digit++)
            Assert.That(fixture.Window.DispatchCharacterShortcut('1', UiKeyModifiers.None, repeat: false), Is.True);

        Assert.That(fixture.Display.Text, Is.EqualTo(new string('1', length)));
        Assert.That(fixture.Display.LocalStyle.TryGet(StyleProperties.FontSize, out double size), Is.True);
        Assert.That(size, Is.EqualTo(expectedSize));
    }

    [Test]
    public void Contrast_ratio_helper_distinguishes_black_white_and_equal_colours()
    {
        Assert.That(Contrast(new RgbColor(0, 0, 0), RgbColor.White), Is.EqualTo(21).Within(.001));
        Assert.That(Contrast(RgbColor.White, RgbColor.White), Is.EqualTo(1).Within(.001));
    }

    [Test]
    public void Caption_gradient_sampling_includes_an_interior_stripe_under_button_text()
    {
        var black = new RgbaColor(0, 0, 0, 255);
        var white = new RgbaColor(255, 255, 255, 255);
        var gradient = new CssGradient([new(.64, black), new(.65, white), new(.66, black)]);
        var bounds = new LogicalBounds(0, 0, 100, 40);
        var decoration = new CapturedBoxDecoration(null, default, default, default, default, BackgroundImage: gradient);
        var button = new ButtonDrawing("A", white, 16, null, Alignment: TextAlignment.Center);
        var visual = new CapturedVisual(bounds, bounds, bounds, null, decoration, button, white, null, gradient);

        Assert.That(TryGetCaptionGradientRange(visual, gradient, out var range), Is.True);
        Assert.That(CompositeGradientSamples(gradient, [new RgbColor(0, 0, 0)], range), Does.Contain(RgbColor.White),
            "Checking only the centre of the caption would miss white text on white.");
    }

    [TestCase("xaml")]
    [TestCase("qt")]
    public void Authored_calculators_match_html_controls_layout_drawing_and_input(string ui)
    {
        (string Id, string Kind, string Caption, string? Handler)[] expected =
        [
            ("display", "label", "0", null),
            ("clear", "button", "C", "clear"), ("backspace", "button", "Del", "backspace"),
            ("sign", "button", "+/-", "sign"), ("divide", "button", "÷", "divide"),
            ("digit7", "button", "7", "digit7"), ("digit8", "button", "8", "digit8"),
            ("digit9", "button", "9", "digit9"), ("multiply", "button", "×", "multiply"),
            ("digit4", "button", "4", "digit4"), ("digit5", "button", "5", "digit5"),
            ("digit6", "button", "6", "digit6"), ("subtract", "button", "-", "subtract"),
            ("digit1", "button", "1", "digit1"), ("digit2", "button", "2", "digit2"),
            ("digit3", "button", "3", "digit3"), ("add", "button", "+", "add"),
            ("digit0", "button", "0", "digit0"), ("decimal", "button", ".", "decimal"),
            ("equals", "button", "=", "equals")
        ];

        foreach ((int width, int height) in new[] { (420, 500), (320, 432), (560, 620) })
        foreach ((string _, StyleSheet theme) in ThemeCases)
        {
            using var html = CalculatorFixture.Open("html", UiSystemAppearance.Light, width, height);
            using var candidate = CalculatorFixture.Open(ui, UiSystemAppearance.Light, width, height);
            AssertCalculatorDefinition(html, expected);
            AssertCalculatorDefinition(candidate, expected);
            Gubb.Calculator.Program.SetTheme(html.Root, theme);
            Gubb.Calculator.Program.SetTheme(candidate.Root, theme);
            PaintFresh(html.Window, html.Captures);
            PaintFresh(candidate.Window, candidate.Captures);

            UiElement[] htmlElements = html.OrderedElements();
            UiElement[] candidateElements = candidate.OrderedElements();
            Assert.That(htmlElements.Select(element => element.Id ?? "$root"), Is.EqualTo(expected.Select(item => item.Id).Prepend("$root")));
            Assert.That(candidateElements.Select(element => element.Id), Is.EqualTo(expected.Select(item => item.Id).Prepend(ui == "qt" ? "Calculator" : null)));
            for (int index = 0; index < htmlElements.Length; index++)
            {
                UiElement htmlElement = htmlElements[index], candidateElement = candidateElements[index];
                Assert.That(html.Root.TryGetLayoutBounds(htmlElement, out var htmlBox), Is.True, $"HTML #{htmlElement.Id} has completed bounds.");
                Assert.That(candidate.Root.TryGetLayoutBounds(candidateElement, out var candidateBox), Is.True, $"{ui} #{candidateElement.Id} has completed bounds.");
                Assert.That(htmlBox.BorderBox.Width, Is.GreaterThan(0));
                Assert.That(htmlBox.BorderBox.Height, Is.GreaterThan(0));
                Assert.That(candidateBox, Is.EqualTo(htmlBox), $"{ui} bounds differ for #{htmlElement.Id ?? "calculator"} at {width}x{height}.");
                bool htmlCaptured = html.Captures.TryGet(htmlElement, out CapturedVisual htmlVisual);
                bool candidateCaptured = candidate.Captures.TryGet(candidateElement, out CapturedVisual candidateVisual);
                Assert.That(candidateCaptured, Is.EqualTo(htmlCaptured),
                    $"Capture presence differs for #{htmlElement.Id ?? "calculator"} in {theme} at {width}x{height}.");
                if (index > 0)
                    Assert.That(htmlCaptured, Is.True, $"The Calculator leaf #{htmlElement.Id} must have a captured visual.");
                if (htmlCaptured)
                    Assert.That(candidateVisual, Is.EqualTo(htmlVisual),
                        $"Captured text, drawing, decoration, clip or geometry differs for #{htmlElement.Id ?? "calculator"} in {theme} at {width}x{height}.");
            }

            if ((width, height) is (420, 500) or (320, 432))
            {
                Assert.That(candidate.Root.TryGetLayoutBounds(candidate.Display, out var displayBox), Is.True);
                double totalKeyHeight = 0;
                foreach (Button button in candidate.Buttons)
                {
                    Assert.That(candidate.Root.TryGetLayoutBounds(button, out var keyBox), Is.True);
                    totalKeyHeight += keyBox.BorderBox.Height;
                }
                double averageKeyHeight = totalKeyHeight / candidate.Buttons.Count;
                double displayHeight = displayBox.BorderBox.Height;
                Assert.That(displayHeight / averageKeyHeight, Is.InRange(1.5, 2.0),
                    $"The display should occupy about one and a half to two key rows at {width}x{height}.");
            }
        }

        using var htmlInput = CalculatorFixture.Open("html", UiSystemAppearance.Light);
        using var candidateInput = CalculatorFixture.Open(ui, UiSystemAppearance.Light);
        foreach (CalculatorFixture fixture in new[] { htmlInput, candidateInput })
        {
            PaintFresh(fixture.Window, fixture.Captures);
            Assert.That(fixture.Display.Text, Is.EqualTo("0"));
            Assert.That(fixture.Captures.Get(fixture.Display).Drawing, Is.TypeOf<LabelDrawing>());
            Assert.That(((LabelDrawing)fixture.Captures.Get(fixture.Display).Drawing!).FontSize, Is.EqualTo(44d));
        }
        Click(htmlInput, "digit7");
        Click(candidateInput, "digit7");
        foreach (CalculatorFixture fixture in new[] { htmlInput, candidateInput })
        {
            Assert.That(fixture.Display.Text, Is.EqualTo("7"));
            Assert.That(fixture.Window.DispatchCharacterShortcut('+', UiKeyModifiers.None, repeat: false), Is.True);
            Assert.That(fixture.Window.DispatchCharacterShortcut('5', UiKeyModifiers.None, repeat: false), Is.True);
            Assert.That(fixture.Window.DispatchFunctionKey((int)Hotkey.Enter, UiKeyModifiers.None, repeat: false), Is.True);
            Assert.That(fixture.Display.Text, Is.EqualTo("12"));
        }

        foreach (CalculatorFixture fixture in new[] { htmlInput, candidateInput })
        {
            Assert.That(fixture.Window.DispatchFunctionKey((int)Hotkey.Escape, UiKeyModifiers.None, repeat: false), Is.True);
            Assert.That(fixture.Window.DispatchCharacterShortcut('7', UiKeyModifiers.None, repeat: false), Is.True);
            Assert.That(fixture.Window.DispatchCharacterShortcut('*', UiKeyModifiers.None, repeat: false), Is.True);
            Assert.That(fixture.Window.DispatchCharacterShortcut('1', UiKeyModifiers.None, repeat: false), Is.True);
            Assert.That(fixture.Window.DispatchCharacterShortcut('2', UiKeyModifiers.None, repeat: false), Is.True);
            Assert.That(fixture.Window.DispatchFunctionKey((int)Hotkey.Enter, UiKeyModifiers.None, repeat: false), Is.True);
            Assert.That(fixture.Display.Text, Is.EqualTo("84"));
            PaintFresh(fixture.Window, fixture.Captures);
        }

        foreach (CalculatorFixture fixture in new[] { htmlInput, candidateInput })
        {
            foreach (char digit in "12345678901234567")
                Assert.That(fixture.Window.DispatchCharacterShortcut(digit, UiKeyModifiers.None, repeat: false), Is.True);
            Assert.That(fixture.Display.Text, Has.Length.EqualTo(17));
            PaintFresh(fixture.Window, fixture.Captures);
            Assert.That(fixture.Captures.Get(fixture.Display).Drawing, Is.TypeOf<LabelDrawing>());
            Assert.That(((LabelDrawing)fixture.Captures.Get(fixture.Display).Drawing!).FontSize, Is.EqualTo(20d));
            Assert.That(fixture.Window.DispatchFunctionKey((int)Hotkey.Escape, UiKeyModifiers.None, repeat: false), Is.True);
            foreach (char digit in "1234567890123456789012345")
                Assert.That(fixture.Window.DispatchCharacterShortcut(digit, UiKeyModifiers.None, repeat: false), Is.True);
            Assert.That(fixture.Display.Text, Has.Length.EqualTo(25));
            PaintFresh(fixture.Window, fixture.Captures);
            Assert.That(fixture.Captures.Get(fixture.Display).Drawing, Is.TypeOf<LabelDrawing>());
            Assert.That(((LabelDrawing)fixture.Captures.Get(fixture.Display).Drawing!).FontSize, Is.EqualTo(16d));
            Assert.That(fixture.Window.DispatchFunctionKey((int)Hotkey.F9, UiKeyModifiers.None, repeat: false), Is.True);
            Assert.That(fixture.Display.Text, Is.EqualTo("-1234567890123456789012345"));
            PaintFresh(fixture.Window, fixture.Captures);
            Assert.That(((LabelDrawing)fixture.Captures.Get(fixture.Display).Drawing!).FontSize, Is.EqualTo(16d));
        }

        foreach (CalculatorFixture fixture in new[] { htmlInput, candidateInput })
        {
            Assert.That(fixture.Window.DispatchFunctionKey((int)Hotkey.Escape, UiKeyModifiers.None, repeat: false), Is.True);
            foreach (char digit in "123456789")
                Assert.That(fixture.Window.DispatchCharacterShortcut(digit, UiKeyModifiers.None, repeat: false), Is.True);
            Assert.That(fixture.Window.DispatchFunctionKey((int)Hotkey.F9, UiKeyModifiers.None, repeat: false), Is.True);
            Assert.That(fixture.Display.Text, Is.EqualTo("-123456789"));
            PaintFresh(fixture.Window, fixture.Captures);
            Assert.That(fixture.Captures.Get(fixture.Display).Drawing, Is.TypeOf<LabelDrawing>());
            Assert.That(((LabelDrawing)fixture.Captures.Get(fixture.Display).Drawing!).FontSize, Is.EqualTo(28d));

            Assert.That(fixture.Window.DispatchFunctionKey((int)Hotkey.Escape, UiKeyModifiers.None, repeat: false), Is.True);
            Assert.That(fixture.Window.DispatchCharacterShortcut('1', UiKeyModifiers.None, repeat: false), Is.True);
            Assert.That(fixture.Window.DispatchCharacterShortcut('2', UiKeyModifiers.None, repeat: false), Is.True);
            Assert.That(fixture.Window.DispatchCharacterShortcut('.', UiKeyModifiers.None, repeat: false), Is.True);
            Assert.That(fixture.Window.DispatchCharacterShortcut('5', UiKeyModifiers.None, repeat: false), Is.True);
            Assert.That(fixture.Window.DispatchFunctionKey((int)Hotkey.Backspace, UiKeyModifiers.None, repeat: false), Is.True);
            Assert.That(fixture.Window.DispatchCharacterShortcut('3', UiKeyModifiers.None, repeat: false), Is.True);
            Assert.That(fixture.Display.Text, Is.EqualTo("12.3"));

            Assert.That(fixture.Window.DispatchFunctionKey((int)Hotkey.Escape, UiKeyModifiers.None, repeat: false), Is.True);
            Assert.That(fixture.Window.DispatchCharacterShortcut('7', UiKeyModifiers.None, repeat: false), Is.True);
            Assert.That(fixture.Window.DispatchCharacterShortcut('/', UiKeyModifiers.None, repeat: false), Is.True);
            Assert.That(fixture.Window.DispatchCharacterShortcut('0', UiKeyModifiers.None, repeat: false), Is.True);
            Assert.That(fixture.Window.DispatchFunctionKey((int)Hotkey.Enter, UiKeyModifiers.None, repeat: false), Is.True);
            Assert.That(fixture.Display.Text, Is.EqualTo("Error"));
            Assert.That(fixture.Window.DispatchCharacterShortcut('9', UiKeyModifiers.None, repeat: false), Is.True);
            Assert.That(fixture.Display.Text, Is.EqualTo("9"), "A new digit must recover from an error in every route.");
            PaintFresh(fixture.Window, fixture.Captures);
            Assert.That(fixture.Captures.Get(fixture.Display).Drawing, Is.TypeOf<LabelDrawing>());
        }

        Assert.That(htmlInput.Captures.Get(htmlInput.Display).Drawing,
            Is.EqualTo(candidateInput.Captures.Get(candidateInput.Display).Drawing), "The recovered display must match across authoring routes.");
    }

    private static void AssertCalculatorDefinition(CalculatorFixture fixture,
        IReadOnlyList<(string Id, string Kind, string Caption, string? Handler)> expected)
    {
        CompiledNodeDefinition[] identified = fixture.Description.Nodes.Where((node, index) => index != fixture.Description.RootNodeIndex).ToArray();
        Assert.That(identified, Has.Length.EqualTo(expected.Count));
        Assert.That(identified.Select(node => node.Id), Is.EqualTo(expected.Select(item => item.Id)));
        Assert.That(identified.Select(node => node.Kind), Is.EqualTo(expected.Select(item => item.Kind)));
        Assert.That(identified.Select(node => node.Content.OfType<CompiledContent.Text>().Single().Value),
            Is.EqualTo(expected.Select(item => item.Caption)));
        Assert.That(fixture.OrderedElements().Skip(1).Select(element => element switch
        {
            Label label => label.Text,
            Button button => button.Caption,
            _ => throw new AssertionException($"Unexpected Calculator element {element.GetType().Name}.")
        }), Is.EqualTo(expected.Select(item => item.Caption)));
        for (int index = 0; index < expected.Count; index++)
        {
            CompiledEventBinding? binding = identified[index].Events.SingleOrDefault();
            if (expected[index].Handler is null) Assert.That(binding, Is.Null);
            else Assert.That(binding, Is.EqualTo(new CompiledEventBinding("Click", expected[index].Handler!)));
        }
    }

    private static void Click(CalculatorFixture fixture, string id)
    {
        PaintFresh(fixture.Window, fixture.Captures);
        Button button = fixture.Buttons.Single(candidate => candidate.Id == id);
        Assert.That(fixture.Root.TryGetLayoutBounds(button, out var box), Is.True);
        double x = box.BorderBox.X + box.BorderBox.Width / 2;
        double y = box.BorderBox.Y + box.BorderBox.Height / 2;
        ControlCoordinator coordinator = fixture.Window.Coordinator!;
        coordinator.PointerMoved(x, y);
        Assert.That(coordinator.PointerPressed(x, y), Is.True);
        coordinator.PointerReleased(x, y);
    }

    [Test]
    public void Gubb_Vivid_distinguishes_enabled_buttons_and_mutes_disabled_accents()
    {
        using var root = new UiRoot();
        var ordinary = new Button("Next");
        var accent = new Button("Save");
        accent.AddClass("vivid-lime");
        root.AddChild(ordinary);
        root.AddChild(accent);
        root.SetThemeStyleSheets([SuppliedThemes.GubbVivid]);

        var resolver = new StyleResolver();
        resolver.Update(root, 420, 500);
        Assert.That(CompositeBackground(ordinary).Single(), Is.Not.EqualTo(CompositeBackground(accent).Single()));
        foreach (Button button in new[] { ordinary, accent })
        {
            Assert.That(button.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> fill), Is.True);
            Assert.That(fill.Value?.A, Is.InRange((byte)1, (byte)254), "Enabled Vivid faces must let the surface show through.");
        }

        ordinary.IsEnabled = false;
        accent.IsEnabled = false;
        resolver.Update(root, 420, 500);
        RgbColor disabled = CompositeBackground(ordinary).Single();
        Assert.That(CompositeBackground(accent), Is.EqualTo(new[] { disabled }));
    }

    [TestCaseSource(nameof(CoreThemes))]
    public void Supplied_theme_has_readable_plain_label_and_button_text((string Name, StyleSheet Sheet) theme)
    {
        using var root = new UiRoot();
        var label = new Label { Text = "Readable sample" };
        var button = new Button("Action");
        root.AddChild(label);
        root.AddChild(button);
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
        RgbaColor foreground;
        RgbColor[] backgrounds;
        string diagnostics;
        if (captures is not null)
        {
            CapturedVisual actual = captures.Get(element);
            Assert.That(actual.Foreground, Is.Not.Null, $"{description} has no captured text drawing.");
            foreground = actual.Foreground!.Value;
            Assert.That(actual.Background is not null || actual.Gradient is not null,
                $"{description} has no captured face decoration; failing closed instead of assuming a white canvas. {captures.Describe(element)}");
            backgrounds = CompositeCapturedBackgrounds(root, element, captures);
            diagnostics = captures.Describe(element);
        }
        else
        {
            Assert.That(element.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> resolved), Is.True,
                $"{description} has no resolved foreground.");
            foreground = resolved.Value;
            backgrounds = CompositeBackground(element);
            diagnostics = BackgroundDiagnostic(element);
        }
        foreach (RgbColor background in backgrounds)
            Assert.That(Contrast(Composite(foreground, background), background), Is.GreaterThanOrEqualTo(4.5),
                $"{description} foreground {foreground} has insufficient contrast against composited background {background}. Effective chain: {diagnostics}");
    }

    private static void PaintFresh(UiWindow window, CaptureState captures)
    {
        long previous = captures.Generation;
        window.PaintWithOutcome();
        Assert.That(captures.Generation, Is.GreaterThan(previous), "The host must publish a fresh captured drawing frame before colour assertions.");
    }

    private static RgbColor[] CompositeCapturedBackgrounds(UiRoot root, UiElement element, CaptureState captures)
    {
        var chain = new Stack<UiNode>();
        for (UiNode? node = element; node is not null; node = node.Parent) chain.Push(node);
        List<RgbColor> backgrounds = [RgbColor.White];
        while (chain.TryPop(out UiNode? node))
        {
            // The Calculator panel paints a box without a control origin beneath the translucent keys.
            if (!captures.TryGet(node, out CapturedVisual visual))
            {
                if (node is UiInstance panel && root.TryGetLayoutBounds(panel, out var layout) &&
                    captures.Faces.TryGetValue(layout.BorderBox, out var face) &&
                    (face.Decoration?.Background ?? (face.Drawing as RectangleDrawing)?.Colour) is { } fill)
                    backgrounds = backgrounds.Select(background => Composite(fill, background)).ToList();

                continue;
            }
            if (visual.Background is { } colour) backgrounds = backgrounds.Select(background => Composite(colour, background)).ToList();
            if (visual.Gradient is { } gradient)
            {
                (double Minimum, double Maximum)? range = ReferenceEquals(node, element) &&
                    TryGetCaptionGradientRange(visual, gradient, out var captionRange) ? captionRange : null;
                backgrounds = CompositeGradientSamples(gradient, backgrounds, range).ToList();
            }
        }
        return backgrounds.ToArray();
    }

    private static bool TryGetCaptionGradientRange(CapturedVisual visual, CssGradient gradient,
        out (double Minimum, double Maximum) range)
    {
        range = default;
        if (gradient.Kind != CssGradientKind.Linear || visual.Drawing is not ButtonDrawing
            {
                Alignment: TextAlignment.Center,
                CheckState: null,
                LeadingArtwork: null,
                IconSlotReserved: false,
                UsesButtonArtwork: false,
                SuppressCaptionText: false
            } button || string.IsNullOrEmpty(button.Caption) || visual.Decoration is not { } decoration)
            return false;

        // Both the content and the gradient's padding box are relative to the button.
        LogicalBounds contentBounds = visual.ContentBounds;
        double width = visual.Bounds.Width - decoration.Left.Width - decoration.Right.Width;
        double height = visual.Bounds.Height - decoration.Top.Width - decoration.Bottom.Width;
        if (contentBounds.Width <= 0 || contentBounds.Height <= 0 || width <= 0 || height <= 0) return false;

        TextContentMetrics metrics = MeasureHeadlessText(button.Caption, button.FontFamily, button.FontSize,
            wrap: false, button.Weight, spacing: button.Spacing);
        if (metrics.LineHeight <= 0) return false;
        double captionWidth = Math.Min(contentBounds.Width,
            metrics.MaxContentWidth + Math.Max(0, button.Caption.EnumerateRunes().Count() - 1) * button.Spacing.LetterSpacing);

        // Project the full measured line box onto the gradient axis, including space around the ink.
        double radians = gradient.AngleDegrees * Math.PI / 180;
        double directionX = Math.Sin(radians);
        double directionY = -Math.Cos(radians);
        double projectionExtent = width * Math.Abs(directionX) + height * Math.Abs(directionY);
        double centreOffset = (contentBounds.X + contentBounds.Width / 2 - decoration.Left.Width - width / 2) * directionX +
            (contentBounds.Y + contentBounds.Height / 2 - decoration.Top.Width - height / 2) * directionY;
        double halfCaptionExtent = (captionWidth * Math.Abs(directionX) + metrics.LineHeight * Math.Abs(directionY)) / 2;
        range = (Math.Clamp(.5 + (centreOffset - halfCaptionExtent) / projectionExtent, 0, 1),
            Math.Clamp(.5 + (centreOffset + halfCaptionExtent) / projectionExtent, 0, 1));
        return true;
    }

    private static TextContentMetrics MeasureHeadlessText(string text, string? fontFamily, double fontSize, bool wrap,
        FontWeight weight = default, object? fontFamilyRequestIdentity = null, bool includeBaseline = false,
        TextSpacing spacing = default)
    {
        double advance = fontSize * .56;
        double line = fontSize * 1.2;
        double max = text.EnumerateRunes().Count() * advance;
        double min = text.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(word => word.EnumerateRunes().Count() * advance).DefaultIfEmpty(0).Max();
        return new TextContentMetrics(min, max, line);
    }

    private static RgbColor[] CompositeBackground(UiElement element)
    {
        var chain = new Stack<UiElement>();
        for (UiNode? node = element; node is UiElement current; node = current.Parent) chain.Push(current);
        List<RgbColor> result = [RgbColor.White];
        while (chain.TryPop(out UiElement? current))
        {
            if (current.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> background) && background.Value is { } colour)
                result = result.Select(background => Composite(colour, background)).ToList();
            if (current.TryGetEffectiveStyle(StyleProperties.BackgroundImage, out EffectiveStyle<CssGradient?> gradient) && gradient.Value is { } image)
                result = CompositeGradientSamples(image, result).ToList();
        }
        return result.ToArray();
    }

    private static IEnumerable<RgbColor> CompositeGradientSamples(CssGradient gradient, IReadOnlyList<RgbColor> backgrounds,
        (double Minimum, double Maximum)? range = null)
    {
        double minimum = range?.Minimum ?? 0;
        double maximum = range?.Maximum ?? 1;
        if (minimum <= gradient.Stops[0].Offset)
            foreach (RgbColor background in backgrounds)
                yield return Composite(gradient.Stops[0].Colour, background);

        for (int index = 1; index < gradient.Stops.Count; index++)
        {
            CssGradientStop from = gradient.Stops[index - 1], to = gradient.Stops[index];
            if (to.Offset == from.Offset)
            {
                if (from.Offset >= minimum && from.Offset <= maximum)
                    foreach (RgbColor background in backgrounds)
                    {
                        yield return Composite(from.Colour, background);
                        yield return Composite(to.Colour, background);
                    }
                continue;
            }

            double clippedStart = Math.Max(minimum, from.Offset);
            double clippedEnd = Math.Min(maximum, to.Offset);
            if (clippedEnd < clippedStart) continue;
            foreach (double position in new[] { clippedStart, (clippedStart + clippedEnd) / 2, clippedEnd })
            {
                double amount = (position - from.Offset) / (to.Offset - from.Offset);
                RgbaColor colour = ColourInterpolation.InterpolatePremultipliedSrgb(from.Colour, to.Colour, amount);
                foreach (RgbColor background in backgrounds)
                    yield return Composite(colour, background);
            }
        }

        if (maximum >= gradient.Stops[^1].Offset)
            foreach (RgbColor background in backgrounds)
                yield return Composite(gradient.Stops[^1].Colour, background);
    }

    private static string BackgroundDiagnostic(UiElement element)
    {
        var chain = new Stack<UiElement>();
        for (UiNode? node = element; node is UiElement current; node = current.Parent) chain.Push(current);
        return string.Join(" -> ", chain.Select(current =>
        {
            string colour = current.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> bg) ? $"{bg.Value?.ToString() ?? "transparent"}({bg.Source})" : "unset";
            string gradient = current.TryGetEffectiveStyle(StyleProperties.BackgroundImage, out EffectiveStyle<CssGradient?> image) ? $"{image.Value?.ToString() ?? "none"}({image.Source})" : "unset";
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
        private readonly CaptureState _captures = new();
        internal UiRoot Root => _root;
        internal Label Display { get; }
        internal IReadOnlyList<Button> Buttons { get; }
        internal CompiledUiDescription Description { get; }
        private UiInstance ContentInstance { get; }

        private CalculatorFixture(string ui, UiSystemAppearance appearance, int width, int height)
        {
            Assembly calculatorAssembly = typeof(CalculatorState).Assembly;
            Assembly formAssembly = ui switch
            {
                "xaml" => Assembly.Load("Gubb.Calculator.Xaml"),
                "qt" => Assembly.Load("Gubb.Calculator.Qt"),
                _ => calculatorAssembly
            };
            using Stream resource = formAssembly.GetManifestResourceStream("calculator.gubb")
                ?? throw new InvalidOperationException("Missing embedded compiled Calculator UI.");
            Assert.That(resource.Length, Is.GreaterThan(0), "Calculator compiled UI bytes must be present in its sample assembly.");
            Description = CompiledUiCodec.Read(resource);
            using (Stream iconStream = formAssembly.GetManifestResourceStream("Gubb.Calculator.calculator-icon.svg")
                ?? throw new InvalidOperationException("Missing embedded Calculator icon."))
            {
                SvgImage icon = SvgImage.LoadSvg(iconStream);
                DecodedRasterImage pixels = icon.Capture(default).Resolve(64, 64);
                Assert.That(pixels.RgbaPixels.Slice(3, 1).ToArray()[0], Is.Zero, "Calculator artwork must keep its transparent surround.");
                Assert.That(pixels.RgbaPixels.Slice((15 * 64 + 32) * 4, 4).ToArray(), Is.EqualTo(new byte[] { 133, 220, 216, 255 }),
                    "Calculator artwork must retain the coloured display.");
            }
            InstrumentStyleSheet = Gubb.Calculator.Program.LoadAppearanceSheet(formAssembly, "calculator-instrument.gubb");
            State = new CalculatorState();
            Label? display = null;
            Action<Action> perform = action => { action(); if (display is not null) InvokeVoid("RefreshDisplay", State, display); };
            var handlers = Invoke<IReadOnlyDictionary<string, EventHandler>>("CreateHandlers", State, perform);
            StyleSheet calculatorSheet = CompiledUiLoader.LoadStyleSheet(Description);
            _root = new UiRoot();
            UiInstance instance;
            if (ui == "csharp")
            {
                instance = CalculatorForm.Create(handlers);
            }
            else
            {
                _prepared = CompiledUiLoader.PrepareForRoot(_root, Description, handlers);
                instance = _prepared.Instance;
                calculatorSheet = _prepared.StyleSheet;
            }
            ContentInstance = instance;
            _root.AddChild(instance);
            CalculatorStyleSheet = calculatorSheet;
            Gubb.Calculator.Program.SetInitialAppearance(_root, new CalculatorControls(instance), CalculatorStyleSheet);
            Display = instance.Find<Label>("display") ?? throw new InvalidOperationException("Calculator display is missing.");
            display = Display;
            InvokeVoid("RefreshDisplay", State, Display);
            Buttons = FindControls<Button>(instance).ToArray();
            Assert.That(Buttons, Has.Count.EqualTo(19), "Each authoring route must materialise all compiled Calculator controls.");
            var rendering = new UiRendering(new HeadlessRenderFactory(_captures));
            _context = new UiContext(new HeadlessNativeContext(appearance, width, height), rendering, new UiContextOptions(UiExitMode.Explicit));
            Window = _context.OpenWindow(UiContent.Automatic(_root), new UiWindowOptions("Calculator acceptance", width, height));
            InvokeVoid("RegisterKeyboard", _root, Window, perform, State, CalculatorStyleSheet, InstrumentStyleSheet);
        }

        internal UiWindow Window { get; }
        internal CalculatorState State { get; }
        internal StyleSheet CalculatorStyleSheet { get; }
        internal StyleSheet InstrumentStyleSheet { get; }
        internal CaptureState Captures => _captures;
        internal Label LiveDisplay => FindControls<Label>(_root).Single(label => label.Id == "display");
        internal IReadOnlyList<Button> LiveButtons => FindControls<Button>(_root).ToArray();
        internal UiElement[] OrderedElements() => [ContentInstance, Display, .. Buttons];
        internal static CalculatorFixture Open(string ui, UiSystemAppearance appearance, int width = 420, int height = 500) => new(ui, appearance, width, height);
        internal int ReadAppearanceIndex() => Invoke<int>("ReadAppearanceIndex", Root, InstrumentStyleSheet);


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
            Window.Dispose(); _context.Dispose(); _prepared?.Dispose(); _root.Dispose();
        }
    }

    private sealed class HeadlessNativeContext(UiSystemAppearance appearance, int width, int height) : IUiNativeContext
    {
        private readonly HeadlessNativeWindow _window = new(width, height);
        public void Open(IUiNativeWindowClient window) { window.Initialise(_window); window.Show(); }
        public void Run(IUiNativeLoopClient context) => throw new NotSupportedException();
        public bool Wake() => true;
        public UiSystemAppearance ReadSystemAppearance() => appearance;
        public void RetainUntilProcessExit() => throw new NotSupportedException();
        public void Dispose() { }
    }

    private sealed class HeadlessNativeWindow(int width, int height) : IUiNativeWindow
    {
        public WindowPostQueue Posts { get; } = new(() => true);
        public UiNativeTarget Target { get; } = new(UiNativeTargetKind.Win32, 0, 1);
        public UiGeometrySnapshot? ReadGeometry() => new(new WindowGeometry(new LogicalBounds(0, 0, width, height), 1), (uint)width, (uint)height, ContentPixelWidth: (uint)width, ContentPixelHeight: (uint)height);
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
        public TextContentMeasurer? MeasureText => MeasureHeadlessText;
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

    private sealed record CapturedVisual(LogicalBounds Bounds, LogicalBounds ContentBounds, LogicalBounds Clip,
        RoundedBoxContour? RoundedClip, CapturedBoxDecoration? Decoration, ControlDrawing? Drawing,
        RgbaColor? Foreground, RgbaColor? Background, CssGradient? Gradient);

    private sealed class CaptureState
    {
        private Dictionary<UiNode, CapturedVisual> _visuals = new(ReferenceEqualityComparer.Instance);
        internal Dictionary<LogicalBounds, CapturedControl> Faces { get; } = new();
        internal long Generation { get; private set; }

        internal void Publish(ICapturedDrawingFrame frame)
        {
            if (frame is not ControlFrame controls) return;
            var next = new Dictionary<UiNode, CapturedVisual>(ReferenceEqualityComparer.Instance);
            Faces.Clear();
            foreach (CapturedControl control in controls.DrawOrder)
            {
                if (control.Origin is not { } origin)
                {
                    if (control.Decoration is not null || control.Drawing is RectangleDrawing)
                        Faces[control.Bounds] = control;
                    continue;
                }
                Faces.TryGetValue(control.Bounds, out CapturedControl face);
                CapturedBoxDecoration? box = control.Decoration ?? face.Decoration;
                RgbaColor? foreground = control.Drawing switch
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
                RgbaColor? background = drawingBackground ?? box?.Background ??
                    (face.Drawing as RectangleDrawing)?.Colour;
                CssGradient? gradient = box?.BackgroundImage;
                if (next.TryGetValue(origin, out CapturedVisual? previous))
                {
                    foreground ??= previous.Foreground;
                    background ??= previous.Background;
                    gradient ??= previous.Gradient;
                    box ??= previous.Decoration;
                }
                next[origin] = new CapturedVisual(control.Bounds, control.ContentBounds, control.Clip, control.RoundedClip,
                    box, control.Drawing, foreground, background, gradient);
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
                ? $"{node.GetType().Name}[{(node as UiElement)?.Id}]:fg={visual.Foreground},bg={visual.Background},image={visual.Gradient},drawing={visual.Drawing}"
                : $"{node.GetType().Name}:no captured drawing"));
        }
    }
}
