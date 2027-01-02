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

internal static partial class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // This project embeds calculator.html and its CSS as calculator.gubb.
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
            Console.WriteLine($"Calculator renderer: {RendererName(rendererSelection!)}; requested-frame={FrameName(frameMode)}.");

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
            // Button clicks and keyboard shortcuts both use Perform. CalculatorState
            // owns the arithmetic, so we copy its result to the label after each action.
            void Refresh() => RefreshDisplay(state, display!);
            void Perform(Action action)
            {
                action();
                Refresh();
            }
            var handlers = CreateHandlers(state, Perform);
            UiInstance calculatorInstance;
            StyleSheet calculatorStyleSheet;
            if (useCSharpUi)
            {
                // Reuse the authored stylesheet and root ID so the same styles apply to the C# form.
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
                // PrepareForRoot creates the controls and connects their clicks to handlers.
                // In calculator.html, on-click="digit8" selects handlers["digit8"].
                prepared = CompiledUiLoader.PrepareForRoot(root, resourceName, handlers, assembly: formAssembly);
                calculatorInstance = prepared.Instance;
                calculatorStyleSheet = prepared.StyleSheet;
            }
            // Gubb generates CalculatorControls from the form's IDs. The C# version
            // uses the same IDs so Display finds the live label in either tree.
            var calculatorControls = new CalculatorControls(calculatorInstance);
            display = calculatorControls.Display;
            Refresh();
            root.AddChild(calculatorInstance);
            unattachedCSharpInstance = null;
            SetInitialAppearance(root, calculatorControls, calculatorStyleSheet);

            // --renderer changes how Gubb draws the form. The default here is Vulkan.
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
            // The optional UiPilot connection lets a test drive this window.
            using var testing = GubbTestHost.ConnectIfRequested(window);
            // Run dispatches input to the handlers until the window closes.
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
                try
                {
                    context.Dispose();
                    contextDisposed = true;
                }
                catch (Exception error)
                {
                    Console.Error.WriteLine(error);
                    cleanupFailed = true;
                }
            }
            // The context borrows the root. Release caller-owned objects only after the host disposes cleanly.
            if (contextDisposed)
            {
                DisposeOwned(prepared, ref cleanupFailed);
                DisposeOwned(unattachedCSharpInstance, ref cleanupFailed);
                DisposeOwned(root, ref cleanupFailed);
            }

            if (cleanupFailed)
                exitCode = 1;
        }
        return exitCode;
    }

    private static IReadOnlyDictionary<string, EventHandler> CreateHandlers(CalculatorState state, Action<Action> perform)
    {
        var handlers = new Dictionary<string, EventHandler>(StringComparer.Ordinal);
        // All four forms share these handlers. digit8 calls EnterDigit(8) regardless of the caption.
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

    private static void DisposeOwned(IDisposable? owned, ref bool cleanupFailed)
    {
        try
        {
            owned?.Dispose();
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            cleanupFailed = true;
        }
    }
}
