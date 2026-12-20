using System.Reflection;
using Gubb.Assets;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Hosting;
#if WINDOWS
using Gubb.Hosting.Win32;
#else
using Gubb.Hosting.Wayland;
#endif
using Gubb.Hosting.Vulkan;
using Gubb.Shortcuts;
using Gubb.Styling;
using Gubb.Themes;
using Gubb.Ui;

namespace Gubb.Calculator;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        return Run(args, typeof(Program).Assembly, "Gubb.Calculator.calculator.gubb", "html");
    }

    internal static int Run(string[] args, Assembly formAssembly, string resourceName, string authoredUiName)
    {
        if (!TrySelectOptions(args, authoredUiName, out string? rendererSelection, out UiFrameMode? selectedFrame, out bool useCSharpUi, out string? argumentError))
        {
            Console.Error.WriteLine(argumentError);
            return 2;
        }

        bool rendererComparison = rendererSelection is not null;
        bool explicitFrame = selectedFrame.HasValue;
        bool showDiagnostics = OperatingSystem.IsWindows()
            && string.Equals(Environment.GetEnvironmentVariable("GUBB_WINDOW_DIAGNOSTICS"), "1", StringComparison.Ordinal);
        UiFrameMode frameMode = selectedFrame ?? (rendererComparison ? UiFrameMode.Native : UiFrameMode.GubbDrawn);
        const string windowTitle = "Calculator";
        if (explicitFrame)
            Console.WriteLine($"Calculator requested frame: {FrameName(frameMode)}.");
        if (rendererComparison)
            Console.WriteLine($"Calculator renderer: {rendererSelection switch { "gdi" => "Win32 GDI", _ => "Win32 Vulkan" }}; requested-frame={FrameName(frameMode)}.");

        UiRoot? root = null;
        PreparedUi? prepared = null;
        UiInstance? unattachedCSharpInstance = null;
        UiContext? context = null;
        var keyRegistrations = new List<IDisposable>();
        int exitCode = 1;
        bool cleanupFailed = false;
        bool contextDisposed = true;
        try
        {
            root = new UiRoot();
            using Stream stream = formAssembly.GetManifestResourceStream(resourceName)
                ?? throw new InvalidOperationException("The embedded compiled calculator UI resource is missing.");
            CompiledUiDescription description = CompiledUiCodec.Read(stream);
            Assembly calculatorAssembly = typeof(Program).Assembly;
            using Stream instrumentStyleStream = calculatorAssembly.GetManifestResourceStream("Gubb.Calculator.calculator-instrument.gubb")
                ?? throw new InvalidOperationException("The embedded compiled Calculator instrument style resource is missing.");
            StyleSheet instrumentStyleSheet = CompiledUiLoader.LoadStyleSheet(CompiledUiCodec.Read(instrumentStyleStream));
            RasterImage windowIcon;
            using (Stream iconStream = calculatorAssembly.GetManifestResourceStream("Gubb.Calculator.calculator-icon.png")
                ?? throw new InvalidOperationException("The embedded Calculator window icon resource is missing."))
                windowIcon = RasterImage.LoadPng(iconStream);
            var state = new CalculatorState();
            Label? display = null;
            void Refresh() => RefreshDisplay(state, display!);
            void Perform(Action action)
            {
                action();
                Refresh();
            }
            var handlers = CreateHandlers(state, action => Perform(action));
            UiInstance calculatorInstance;
            StyleSheet calculatorStyleSheet;
            if (useCSharpUi)
            {
                calculatorStyleSheet = CompiledUiLoader.LoadStyleSheet(description);
                unattachedCSharpInstance = CreateCSharpUi(handlers);
                unattachedCSharpInstance.Id = description.Nodes[description.RootNodeIndex].Id;
                calculatorInstance = unattachedCSharpInstance;
            }
            else
            {
                prepared = CompiledUiLoader.PrepareForRoot(root, description, handlers);
                calculatorInstance = prepared.Instance;
                calculatorStyleSheet = prepared.StyleSheet;
            }
            display = calculatorInstance.Find<Label>("display")
                ?? throw new InvalidOperationException("The calculator UI is missing label 'display'.");
            Refresh();
            root.AddChild(calculatorInstance);
            unattachedCSharpInstance = null;
            ApplyAppearance(root, calculatorStyleSheet, instrumentStyleSheet);

#if WINDOWS
            var rendering = rendererSelection switch
            {
                "gdi" => Win32Hosting.CreateGdiRendering(),
                _ => VulkanHosting.CreateRendering()
            };
            context = Win32Hosting.CreateContext(rendering, new UiContextOptions());
#else
            context = WaylandHosting.CreateContext(VulkanHosting.CreateRendering(), new UiContextOptions());
#endif
            UiWindow window = context.OpenWindow(UiContent.Automatic(root),
                new UiWindowOptions(windowTitle, 420, 500, Frame: frameMode)
                {
                    Icon = windowIcon,
                    ShowDiagnostics = showDiagnostics,
                    MinimumContentWidth = 320,
                    MinimumContentHeight = 432
                });
            Console.WriteLine($"Calculator starting theme: {ThemeName(ReadAppearanceIndex(root, instrumentStyleSheet))}");
            RegisterKeyboard(root, window, keyRegistrations, Perform, state, calculatorStyleSheet, instrumentStyleSheet);
            if (explicitFrame)
                keyRegistrations.Add(Hotkeys.Register(window, new KeyChord(Hotkey.F12), window.RequestClose));
            using var testing = GubbTestHost.ConnectIfRequested(window);
            context.Run();
            exitCode = 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
        finally
        {
            foreach (IDisposable registration in keyRegistrations)
                try { registration.Dispose(); }
                catch (Exception error) { Console.Error.WriteLine(error); cleanupFailed = true; }
            if (context is not null)
            {
                contextDisposed = false;
                try { context.Dispose(); contextDisposed = true; }
                catch (Exception error) { Console.Error.WriteLine(error); cleanupFailed = true; }
            }
            // The context borrows the root. Release caller-owned objects only after the host disposes cleanly.
            if (contextDisposed)
            {
                try { prepared?.Dispose(); }
                catch (Exception error) { Console.Error.WriteLine(error); cleanupFailed = true; }
                try { unattachedCSharpInstance?.Dispose(); }
                catch (Exception error) { Console.Error.WriteLine(error); cleanupFailed = true; }
                try { root?.Dispose(); }
                catch (Exception error) { Console.Error.WriteLine(error); cleanupFailed = true; }
            }
            if (cleanupFailed) exitCode = 1;
        }
        return exitCode;
    }

    internal static void RefreshDisplay(CalculatorState state, Label display)
    {
        string text = state.Display;
        display.Text = text;
        display.LocalStyle.Set(StyleProperties.FontSize, text.Length <= 8 ? 44d : text.Length <= 16 ? 28d : text.Length <= 24 ? 20d : 16d);
    }

    private static string FrameName(UiFrameMode frameMode) => frameMode switch
    {
        UiFrameMode.Native => "native",
        UiFrameMode.GubbDrawn => "gubb",
        UiFrameMode.Frameless => "frameless",
        _ => frameMode.ToString()
    };

    private static UiInstance CreateCSharpUi(IReadOnlyDictionary<string, EventHandler> handlers)
    {
        var calculator = new UiInstance { Tag = "div" };
        try
        {
            calculator.AddClass("calculator");

            var display = new Label { Id = "display", Text = "0" };
            display.AddClass("display");
            calculator.AddChild(display);

            (string Id, string Caption)[] buttons =
            [
                ("clear", "C"), ("backspace", "Del"), ("sign", "+/-"), ("divide", "÷"),
                ("digit7", "7"), ("digit8", "8"), ("digit9", "9"), ("multiply", "×"),
                ("digit4", "4"), ("digit5", "5"), ("digit6", "6"), ("subtract", "-"),
                ("digit1", "1"), ("digit2", "2"), ("digit3", "3"), ("add", "+"),
                ("digit0", "0"), ("decimal", "."), ("equals", "=")
            ];
            foreach ((string id, string caption) in buttons)
            {
                var button = new Button(caption) { Id = id };
                button.Click += handlers[id];
                calculator.AddChild(button);
            }

            return calculator;
        }
        catch
        {
            calculator.Dispose();
            throw;
        }
    }

    private static bool TrySelectOptions(string[] args, string authoredUiName, out string? renderer, out UiFrameMode? frame, out bool useCSharpUi, out string? error)
    {
        renderer = null;
        frame = null;
        string? uiSelection = null;
        useCSharpUi = false;
        error = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (i + 1 >= args.Length || args[i] is not ("--renderer" or "--frame" or "--ui"))
            {
                string executableName = authoredUiName switch
                {
                    "xaml" => "Gubb.Calculator.Xaml",
                    "qt" => "Gubb.Calculator.Qt",
                    _ => "Gubb.Calculator"
                };
                error = $"Usage: {executableName} [--ui {authoredUiName}|csharp] [--renderer gdi|vulkan] [--frame native|gubb|frameless].";
                return false;
            }
            string option = args[i], value = args[++i];
            if (option == "--ui")
            {
                if (uiSelection is not null) { error = "--ui may be specified once."; return false; }
                if (value != authoredUiName && value != "csharp") { error = $"Unsupported UI '{value}'. Choose '{authoredUiName}' or 'csharp'."; return false; }
                uiSelection = value;
            }
            else if (option == "--frame")
            {
                if (frame.HasValue) { error = "--frame may be specified once."; return false; }
                frame = value switch { "native" => UiFrameMode.Native, "gubb" => UiFrameMode.GubbDrawn, "frameless" => UiFrameMode.Frameless, _ => null };
                if (frame is null) { error = $"Unsupported frame '{value}'. Choose 'native', 'gubb' or 'frameless'."; return false; }
            }
            else
            {
#if !WINDOWS
                error = "Renderer selection is supported only on Win32.";
                return false;
#else
                if (renderer is not null) { error = "--renderer may be specified once."; return false; }
                if (value is not ("gdi" or "vulkan")) { error = $"Unsupported renderer '{value}'. Choose 'gdi' or 'vulkan'."; return false; }
                renderer = value;
#endif
            }
        }
        useCSharpUi = uiSelection == "csharp";
        return true;
    }

    private static IReadOnlyDictionary<string, EventHandler> CreateHandlers(CalculatorState state, Action<Action> perform)
    {
        var handlers = new Dictionary<string, EventHandler>(StringComparer.Ordinal);
        for (int digit = 0; digit <= 9; digit++)
        {
            int value = digit;
            handlers.Add($"digit{digit}", (_, _) => perform(() => state.EnterDigit(value)));
        }
        handlers.Add("decimal", (_, _) => perform(state.EnterDecimalPoint));
        handlers.Add("sign", (_, _) => perform(state.ToggleSign));
        handlers.Add("backspace", (_, _) => perform(state.Backspace));
        handlers.Add("clear", (_, _) => perform(state.Clear));
        handlers.Add("add", (_, _) => perform(() => state.ApplyOperator(CalculatorOperator.Add)));
        handlers.Add("subtract", (_, _) => perform(() => state.ApplyOperator(CalculatorOperator.Subtract)));
        handlers.Add("multiply", (_, _) => perform(() => state.ApplyOperator(CalculatorOperator.Multiply)));
        handlers.Add("divide", (_, _) => perform(() => state.ApplyOperator(CalculatorOperator.Divide)));
        handlers.Add("equals", (_, _) => perform(state.Evaluate));
        return handlers;
    }

    private static void ApplyAppearance(UiRoot root, StyleSheet calculatorStyleSheet, StyleSheet instrumentStyleSheet, int? appearanceIndex = null)
    {
        if (appearanceIndex is null)
        {
            root.SetStyleSheets([calculatorStyleSheet]);
            return;
        }

        switch (appearanceIndex.Value)
        {
            case 0:
                root.SetThemeStyleSheets([SuppliedThemes.GubbLight]);
                root.SetStyleSheets([calculatorStyleSheet]);
                break;
            case 1:
                root.SetThemeStyleSheets([SuppliedThemes.GubbDark]);
                root.SetStyleSheets([calculatorStyleSheet]);
                break;
            case 2:
                root.SetThemeStyleSheets([SuppliedThemes.GubbDark]);
                root.SetStyleSheets([calculatorStyleSheet, instrumentStyleSheet]);
                break;
            case 3:
                root.SetThemeStyleSheets([SuppliedThemes.WindowsXpBlue]);
                root.SetStyleSheets([calculatorStyleSheet]);
                break;
            case 4:
                root.SetThemeStyleSheets([SuppliedThemes.Windows7]);
                root.SetStyleSheets([calculatorStyleSheet]);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(appearanceIndex));
        }
    }

    private static int ReadAppearanceIndex(UiRoot root, StyleSheet instrumentStyleSheet)
    {
        IReadOnlyList<StyleSheet> themes = root.ThemeStyleSheets;
        StyleSheet currentTheme = themes.Count == 0
            ? throw new InvalidOperationException("Calculator has no effective theme stylesheet.")
            : themes[^1];

        if (ReferenceEquals(currentTheme, SuppliedThemes.GubbLight)) return 0;
        if (ReferenceEquals(currentTheme, SuppliedThemes.GubbDark))
            return root.StyleSheets.Count > 0 && ReferenceEquals(root.StyleSheets[^1], instrumentStyleSheet) ? 2 : 1;
        if (ReferenceEquals(currentTheme, SuppliedThemes.WindowsXpBlue)) return 3;
        if (ReferenceEquals(currentTheme, SuppliedThemes.Windows7)) return 4;
        throw new InvalidOperationException("Calculator's effective theme is not in its appearance cycle.");
    }

    private static string ThemeName(int appearanceIndex) => appearanceIndex switch
    {
        0 => "Gubb Light",
        1 => "Gubb Dark",
        2 => "Dark Instrument",
        3 => "Windows XP Blue",
        4 => "Windows 7",
        _ => throw new ArgumentOutOfRangeException(nameof(appearanceIndex))
    };

    private static void RegisterKeyboard(UiRoot root, UiWindow window, List<IDisposable> registrations,
        Action<Action> perform, CalculatorState state, StyleSheet calculatorStyleSheet, StyleSheet instrumentStyleSheet)
    {
        registrations.Add(Hotkeys.RegisterCharacter(window, '0', () => perform(() => state.EnterDigit(0))));
        for (char digit = '1'; digit <= '9'; digit++)
        {
            int value = digit - '0';
            registrations.Add(Hotkeys.RegisterCharacter(window, digit, () => perform(() => state.EnterDigit(value))));
        }
        registrations.Add(Hotkeys.RegisterCharacter(window, '.', () => perform(state.EnterDecimalPoint)));
        registrations.Add(Hotkeys.RegisterCharacter(window, '+', () => perform(() => state.ApplyOperator(CalculatorOperator.Add))));
        registrations.Add(Hotkeys.RegisterCharacter(window, '-', () => perform(() => state.ApplyOperator(CalculatorOperator.Subtract))));
        registrations.Add(Hotkeys.RegisterCharacter(window, '*', () => perform(() => state.ApplyOperator(CalculatorOperator.Multiply))));
        registrations.Add(Hotkeys.RegisterCharacter(window, '/', () => perform(() => state.ApplyOperator(CalculatorOperator.Divide))));
        registrations.Add(Hotkeys.RegisterCharacter(window, '=', () => perform(state.Evaluate)));
        registrations.Add(Hotkeys.Register(window, new KeyChord(Hotkey.Enter), () => perform(state.Evaluate)));
        registrations.Add(Hotkeys.Register(window, new KeyChord(Hotkey.Escape), () => perform(state.Clear)));
        registrations.Add(Hotkeys.Register(window, new KeyChord(Hotkey.Backspace), () => perform(state.Backspace)));
        registrations.Add(Hotkeys.Register(window, new KeyChord(Hotkey.F6), () =>
        {
            int nextIndex = (ReadAppearanceIndex(root, instrumentStyleSheet) + 1) % 5;
            ApplyAppearance(root, calculatorStyleSheet, instrumentStyleSheet, nextIndex);
        }));
        registrations.Add(Hotkeys.Register(window, new KeyChord(Hotkey.F9), () => perform(state.ToggleSign)));
    }
}
