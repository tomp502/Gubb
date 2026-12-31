using System.Reflection;
using Gubb.Assets;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Hosting;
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
        return Run(args, typeof(Program).Assembly, "calculator.gubb", "html");
    }

    internal static int Run(string[] args, Assembly formAssembly, string resourceName, string authoredUiName)
    {
        if (!TrySelectOptions(args, authoredUiName, out string? rendererSelection, out UiFrameMode? selectedFrame, out bool useCSharpUi, out string? argumentError))
        {
            Console.Error.WriteLine(argumentError);
            return 2;
        }

        bool rendererSelected = rendererSelection is not null;
        bool explicitFrame = selectedFrame.HasValue;
        // Window diagnostics are an optional Win32 comparison aid.
        bool showDiagnostics = OperatingSystem.IsWindows()
            && string.Equals(Environment.GetEnvironmentVariable("GUBB_WINDOW_DIAGNOSTICS"), "1", StringComparison.Ordinal);
        UiFrameMode frameMode = selectedFrame ?? UiFrameMode.GubbDrawn;
        const string windowTitle = "Calculator";
        if (explicitFrame)
            Console.WriteLine($"Calculator requested frame: {FrameName(frameMode)}.");
        if (rendererSelected)
            Console.WriteLine($"Calculator renderer: {rendererSelection switch { "gdi" => "Win32 GDI", "software" => "Gubb software", "d3d11" => "Direct3D11", "d3d12" => "Direct3D12", "opengl" => "OpenGL", _ => "Vulkan" }}; requested-frame={FrameName(frameMode)}.");

        UiRoot? root = null;
        PreparedUi? prepared = null;
        UiInstance? unattachedCSharpInstance = null;
        UiContext? context = null;
        int exitCode = 1;
        bool cleanupFailed = false;
        bool contextDisposed = true;
        try
        {
            root = new UiRoot();
            Assembly calculatorAssembly = typeof(Program).Assembly;
            StyleSheet instrumentStyleSheet = LoadAppearanceSheet(calculatorAssembly, "calculator-instrument.gubb");

            SvgImage windowIcon;
            using (Stream iconStream = calculatorAssembly.GetManifestResourceStream("Gubb.Calculator.calculator-icon.svg")
                ?? throw new InvalidOperationException("The embedded Calculator window icon resource is missing."))
                windowIcon = SvgImage.LoadSvg(iconStream);
            var state = new CalculatorState();
            Label? display = null;
            void Refresh() => RefreshDisplay(state, display!);
            void Perform(Action action)
            {
                action();
                Refresh();
            }
            // Authored forms resolve click names through the same handlers as the C# form.
            var handlers = CreateHandlers(state, Perform);
            UiInstance calculatorInstance;
            StyleSheet calculatorStyleSheet;
            if (useCSharpUi)
            {
                using Stream stream = formAssembly.GetManifestResourceStream(resourceName)
                    ?? throw new InvalidOperationException("The embedded compiled calculator UI resource is missing.");
                CompiledUiDescription description = CompiledUiCodec.Read(stream);
                calculatorStyleSheet = CompiledUiLoader.LoadStyleSheet(description);
                unattachedCSharpInstance = CalculatorForm.Create(handlers);
                unattachedCSharpInstance.Id = description.Nodes[description.RootNodeIndex].Id;
                calculatorInstance = unattachedCSharpInstance;
            }
            else
            {
                prepared = CompiledUiLoader.PrepareForRoot(root, resourceName, handlers, assembly: formAssembly);
                calculatorInstance = prepared.Instance;
                calculatorStyleSheet = prepared.StyleSheet;
            }
            var calculatorControls = new CalculatorControls(calculatorInstance);
            display = calculatorControls.Display;
            Refresh();
            root.AddChild(calculatorInstance);
            unattachedCSharpInstance = null;
            SetInitialAppearance(root, calculatorControls, calculatorStyleSheet);

            Renderer renderer = rendererSelection switch
            {
#if WINDOWS
                "gdi" => Renderer.Gdi,
                "d3d11" => Renderer.Direct3D11,
                "d3d12" => Renderer.Direct3D12,
#endif
                "software" => Renderer.Software,
                "opengl" => Renderer.OpenGL,
                _ => Renderer.Vulkan
            };
            context = GubbApplication.CreateContext(renderer, new UiContextOptions());
            UiWindow window = context.OpenWindow(UiContent.Automatic(root),
                new UiWindowOptions(windowTitle, 420, 500, Frame: frameMode)
                {
                    Icon = windowIcon,
                    ShowDiagnostics = showDiagnostics,
                    MinimumContentWidth = 320,
                    MinimumContentHeight = 432
                });
            Console.WriteLine($"Calculator starting theme: {ThemeName(ReadAppearanceIndex(root, instrumentStyleSheet))}");
            RegisterKeyboard(root, window, Perform, state, calculatorStyleSheet, instrumentStyleSheet);
            if (explicitFrame)
                Hotkeys.Register(window, new KeyChord(Hotkey.F12), window.RequestClose);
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

    internal static StyleSheet LoadAppearanceSheet(Assembly assembly, string name)
    {
        using Stream stream = assembly.GetManifestResourceStream("Gubb.Calculator." + name)
            ?? throw new InvalidOperationException($"Missing embedded Calculator stylesheet {name}.");
        return CompiledUiLoader.LoadStyleSheet(CompiledUiCodec.Read(stream));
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
                error = $"Usage: {executableName} [--ui {authoredUiName}|csharp] [--renderer {(OperatingSystem.IsWindows() ? "gdi|software|d3d11|d3d12|opengl|vulkan" : "software|opengl|vulkan")}] [--frame native|gubb|frameless].";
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
                if (renderer is not null) { error = "--renderer may be specified once."; return false; }
                if (value is not ("software" or "opengl" or "vulkan") && !(OperatingSystem.IsWindows() && value is "gdi" or "d3d11" or "d3d12"))
                {
                    error = OperatingSystem.IsWindows()
                        ? $"Unsupported renderer '{value}'. Choose 'gdi', 'software', 'd3d11', 'd3d12', 'opengl' or 'vulkan'."
                        : $"Unsupported renderer '{value}'. Choose 'software', 'opengl' or 'vulkan'.";
                    return false;
                }
                renderer = value;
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

    internal static void SetInitialAppearance(UiRoot root, CalculatorControls controls, StyleSheet calculatorStyleSheet)
    {
        controls.Clear.AddClass("vivid-amber");
        controls.Backspace.AddClass("vivid-amber");
        controls.Sign.AddClass("vivid-amber");

        controls.Divide.AddClass("vivid-violet");
        controls.Multiply.AddClass("vivid-violet");
        controls.Subtract.AddClass("vivid-violet");
        controls.Add.AddClass("vivid-violet");
        controls.Equals.AddClass("vivid-lime");

        SetTheme(root, SuppliedThemes.GubbVivid);
        root.SetStyleSheets([calculatorStyleSheet]);
    }

    private static void CycleAppearance(UiRoot root, StyleSheet calculatorStyleSheet, StyleSheet instrumentStyleSheet)
    {
        int next = (ReadAppearanceIndex(root, instrumentStyleSheet) + 1) % 6;
        StyleSheet theme = next switch
        {
            0 => SuppliedThemes.GubbLight,
            1 or 2 => SuppliedThemes.GubbDark,
            3 => SuppliedThemes.WindowsXpBlue,
            4 => SuppliedThemes.Windows7,
            5 => SuppliedThemes.GubbVivid,
            _ => throw new InvalidOperationException("Unknown Calculator appearance.")
        };

        SetTheme(root, theme);
        root.SetStyleSheets(next == 2 ? [calculatorStyleSheet, instrumentStyleSheet] : [calculatorStyleSheet]);
    }

    internal static void SetTheme(UiRoot root, StyleSheet theme)
    {
        root.SetThemeStyleSheets([theme]);
        if (ReferenceEquals(theme, SuppliedThemes.GubbVivid))
            root.AddClass("vivid");
        else
            root.RemoveClass("vivid");
    }

    private static int ReadAppearanceIndex(UiRoot root, StyleSheet instrumentStyleSheet)
    {
        IReadOnlyList<StyleSheet> themes = root.ThemeStyleSheets;
        StyleSheet currentTheme = themes.Count == 0
            ? throw new InvalidOperationException("Calculator has no effective theme stylesheet.")
            : themes[^1];

        if (ReferenceEquals(currentTheme, SuppliedThemes.GubbVivid)) return 5;
        if (ReferenceEquals(currentTheme, SuppliedThemes.GubbLight)) return 0;
        if (ReferenceEquals(currentTheme, SuppliedThemes.GubbDark))
        {
            StyleSheet? overlay = root.StyleSheets.LastOrDefault();
            if (ReferenceEquals(overlay, instrumentStyleSheet)) return 2;
            return 1;
        }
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
        5 => "Gubb Vivid",
        _ => throw new ArgumentOutOfRangeException(nameof(appearanceIndex))
    };

    private static void RegisterKeyboard(UiRoot root, UiWindow window,
        Action<Action> perform, CalculatorState state, StyleSheet calculatorStyleSheet, StyleSheet instrumentStyleSheet)
    {
        Hotkeys.RegisterCharacter(window, '0', () => perform(() => state.EnterDigit(0)));
        for (char digit = '1'; digit <= '9'; digit++)
        {
            int value = digit - '0';
            Hotkeys.RegisterCharacter(window, digit, () => perform(() => state.EnterDigit(value)));
        }
        Hotkeys.RegisterCharacter(window, '.', () => perform(state.EnterDecimalPoint));
        Hotkeys.RegisterCharacter(window, '+', () => perform(() => state.ApplyOperator(CalculatorOperator.Add)));
        Hotkeys.RegisterCharacter(window, '-', () => perform(() => state.ApplyOperator(CalculatorOperator.Subtract)));
        Hotkeys.RegisterCharacter(window, '*', () => perform(() => state.ApplyOperator(CalculatorOperator.Multiply)));
        Hotkeys.RegisterCharacter(window, '/', () => perform(() => state.ApplyOperator(CalculatorOperator.Divide)));
        Hotkeys.RegisterCharacter(window, '=', () => perform(state.Evaluate));
        Hotkeys.Register(window, new KeyChord(Hotkey.Enter), () => perform(state.Evaluate));
        Hotkeys.Register(window, new KeyChord(Hotkey.Escape), () => perform(state.Clear));
        Hotkeys.Register(window, new KeyChord(Hotkey.Backspace), () => perform(state.Backspace));
        Hotkeys.Register(window, new KeyChord(Hotkey.F6), () =>
            CycleAppearance(root, calculatorStyleSheet, instrumentStyleSheet));
        Hotkeys.Register(window, new KeyChord(Hotkey.F9), () => perform(state.ToggleSign));
    }
}
