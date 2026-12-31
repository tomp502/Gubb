using Gubb.Platform.Win32;
using Gubb.Controls;
using Gubb.Playground;
using Gubb.Playground.Shared;
using Gubb.Hosting;
using Gubb.Hosting.Win32;
using Gubb.Hosting.Vulkan;
using Gubb.UiPilot;
using Gubb.Styling;
using Gubb.Themes;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;
using System.Diagnostics;

bool showWindowDiagnostics = string.Equals(Environment.GetEnvironmentVariable("GUBB_WINDOW_DIAGNOSTICS"), "1", StringComparison.Ordinal);
bool showBlockTimingDiagnostics = string.Equals(Environment.GetEnvironmentVariable("GUBB_WINDOW_TIMING"), "1", StringComparison.Ordinal);

static bool TryContextMenuFormArgs(string[] selected, out bool shortInitial, out StyleSheet? theme,
    out string? themeName, out bool useGdi)
{
    shortInitial = false;
    theme = null;
    themeName = null;
    useGdi = false;
    bool themeSpecified = false, rendererSpecified = false;
    string? error = selected.Length == 0 || selected[0] != "--context-menu-form"
        ? "Use --context-menu-form with optional selectors." : null;
    for (int i = 1; error is null && i < selected.Length; i++)
    {
        switch (selected[i])
        {
            case "--short-initial" when !shortInitial:
                shortInitial = true;
                break;
            case "--short-initial":
                error = "--short-initial may be specified once.";
                break;
            case "--theme":
                if (themeSpecified) { error = "--theme may be specified once."; break; }
                themeSpecified = true;
                if (++i >= selected.Length) { error = "--theme requires xp-blue or windows7."; break; }
                (theme, themeName) = selected[i] switch
                {
                    "xp-blue" => (SuppliedThemes.WindowsXpBlue, "Windows XP Blue"),
                    "windows7" => (SuppliedThemes.Windows7, "Windows 7"),
                    _ => (null, null)
                };
                if (theme is null) error = "Choose --theme xp-blue or --theme windows7.";
                break;
            case "--renderer":
                if (rendererSpecified) { error = "--renderer may be specified once."; break; }
                rendererSpecified = true;
                if (++i >= selected.Length) { error = "--renderer requires gdi or vulkan."; break; }
                if (selected[i] is not ("gdi" or "vulkan")) { error = "Choose --renderer gdi or --renderer vulkan."; break; }
                useGdi = selected[i] == "gdi";
                break;
            default:
                error = $"Unexpected option: {selected[i]}.";
                break;
        }
    }
    if (error is null && themeSpecified && !shortInitial)
        error = "--theme requires --short-initial.";
    if (error is null) return true;
    Console.Error.WriteLine($"{error} Usage: --context-menu-form [--short-initial] [--theme xp-blue|windows7] [--renderer gdi|vulkan].");
    return false;
}

static bool TrySampleRendererArgs(string[] selected, string mode, bool allowClientFrame,
    bool allowStrictResources, out bool useGdi, out bool clientFrame, out bool strictResources) =>
    TrySampleRendererArgsWithFrame(selected, mode, allowClientFrame, allowStrictResources, out useGdi,
        out clientFrame, out strictResources, out _, allowGubbFrame: false);

static bool TrySampleRendererArgsWithFrame(string[] selected, string mode, bool allowClientFrame,
    bool allowStrictResources, out bool useGdi, out bool clientFrame, out bool strictResources,
    out bool gubbFrame, bool allowGubbFrame)
{
    useGdi = false;
    clientFrame = false;
    strictResources = false;
    gubbFrame = false;
    bool rendererSpecified = false;
    string? optionError = null;

    if (selected.Length == 0 || selected[0] != mode) optionError = $"Use {mode} by itself.";
    for (int i = 1; optionError is null && i < selected.Length; i++)
    {
        switch (selected[i])
        {
            case "--renderer":
                if (rendererSpecified) { optionError = "--renderer may be specified once."; break; }
                rendererSpecified = true;
                if (i + 1 >= selected.Length) { optionError = "--renderer requires vulkan or gdi."; break; }
                string renderer = selected[++i];
                if (renderer is not ("vulkan" or "gdi"))
                {
                    optionError = "Choose --renderer vulkan or --renderer gdi.";
                    break;
                }
                useGdi = renderer == "gdi";
                break;
            case "--client-frame" when allowClientFrame:
                if (clientFrame) { optionError = "--client-frame may be specified once."; break; }
                clientFrame = true;
                break;
            case "--strict-resources" when allowStrictResources:
                if (strictResources) { optionError = "--strict-resources may be specified once."; break; }
                strictResources = true;
                break;
            case "--frame" when allowGubbFrame:
                if (gubbFrame) { optionError = "--frame may be specified once."; break; }
                if (i + 1 >= selected.Length || selected[++i] != "gubb")
                {
                    optionError = "--frame requires gubb.";
                    break;
                }
                gubbFrame = true;
                break;
            default:
                optionError = $"Unexpected option: {selected[i]}.";
                break;
        }
    }

    if (optionError is null) return true;
    Console.Error.WriteLine($"{optionError} Usage: {mode} [--renderer vulkan|gdi]" +
        (allowClientFrame ? " [--client-frame]" : "") +
        (allowStrictResources ? " [--strict-resources]" : "") +
        (allowGubbFrame ? " [--frame gubb]" : "") + ".");
    return false;
}

static bool TryOwnedToolWindowArgs(string[] selected, out bool useGdi, out bool captionTestProof, out StyleSheet? theme)
{
    useGdi = false;
    captionTestProof = false;
    theme = null;
    bool themeSpecified = false, rendererSpecified = false;
    string? error = selected.Length == 0 || selected[0] != "--tool-window"
        ? "Use --tool-window with optional caption-test proof selectors." : null;
    for (int i = 1; error is null && i < selected.Length; i++)
    {
        switch (selected[i])
        {
            case "--renderer":
                if (rendererSpecified) { error = "--renderer may be specified once."; break; }
                rendererSpecified = true;
                if (++i >= selected.Length) { error = "--renderer requires gdi or vulkan."; break; }
                if (selected[i] is not ("gdi" or "vulkan")) { error = "Choose --renderer gdi or --renderer vulkan."; break; }
                useGdi = selected[i] == "gdi";
                break;
            case "--caption-test-proof" when !captionTestProof:
                captionTestProof = true;
                break;
            case "--caption-test-proof":
                error = "--caption-test-proof may be specified once.";
                break;
            case "--theme":
                if (themeSpecified) { error = "--theme may be specified once."; break; }
                themeSpecified = true;
                if (++i >= selected.Length) { error = "--theme requires windows7 or xp-blue."; break; }
                theme = selected[i] switch
                {
                    "windows7" => SuppliedThemes.Windows7,
                    "xp-blue" => SuppliedThemes.WindowsXpBlue,
                    _ => null
                };
                if (theme is null) error = "Choose --theme windows7 or --theme xp-blue.";
                break;
            default:
                error = $"Unexpected option: {selected[i]}.";
                break;
        }
    }
    if (error is null && themeSpecified && !captionTestProof)
        error = "--theme requires --caption-test-proof.";
    if (error is null) return true;
    Console.Error.WriteLine($"{error} Usage: --tool-window [--renderer gdi|vulkan] [--caption-test-proof [--theme windows7|xp-blue]].");
    return false;
}

static bool TryCombinedThemesArgs(string[] selected, out bool useGdi, out UiFrameMode frame,
    out bool messageBoxTestProof, out bool captionThemeSwitchTestProof)
{
    useGdi = false;
    frame = UiFrameMode.GubbDrawn;
    messageBoxTestProof = false;
    captionThemeSwitchTestProof = false;
    bool rendererSpecified = false, frameSpecified = false;
    string? error = null;
    if (selected.Length == 0 || selected[0] != "--combined-themes") error = "Use --combined-themes with optional renderer and frame selectors.";
    for (int i = 1; error is null && i < selected.Length; i++)
    {
        switch (selected[i])
        {
            case "--renderer":
                if (rendererSpecified) { error = "--renderer may be specified once."; break; }
                rendererSpecified = true;
                if (++i >= selected.Length) { error = "--renderer requires vulkan or gdi."; break; }
                if (selected[i] is not ("vulkan" or "gdi")) { error = "Choose --renderer vulkan or gdi."; break; }
                useGdi = selected[i] == "gdi";
                break;
            case "--frame":
                if (frameSpecified) { error = "--frame may be specified once."; break; }
                frameSpecified = true;
                if (++i >= selected.Length) { error = "--frame requires native, gubb or frameless."; break; }
                if (selected[i] is not ("native" or "gubb" or "frameless"))
                    error = "Choose --frame native, gubb or frameless.";
                else
                    frame = selected[i] switch
                    {
                        "native" => UiFrameMode.Native,
                        "gubb" => UiFrameMode.GubbDrawn,
                        _ => UiFrameMode.Frameless
                    };
                break;
            case "--message-box-test-proof":
                if (messageBoxTestProof) { error = "--message-box-test-proof may be specified once."; break; }
                messageBoxTestProof = true;
                break;
            case "--caption-theme-switch-test-proof":
                if (captionThemeSwitchTestProof) { error = "--caption-theme-switch-test-proof may be specified once."; break; }
                captionThemeSwitchTestProof = true;
                break;
            default:
                error = $"Unexpected option: {selected[i]}.";
                break;
        }
    }
    if (error is null && captionThemeSwitchTestProof && frame != UiFrameMode.GubbDrawn)
        error = "--caption-theme-switch-test-proof requires --frame gubb.";
    if (error is null) return true;
    Console.Error.WriteLine($"{error} Usage: --combined-themes [--renderer vulkan|gdi] [--frame native|gubb|frameless] [--message-box-test-proof] [--caption-theme-switch-test-proof].");
    return false;
}

int? galleryResult = PlaygroundSample.SelectGallery(args, "Win32", out string[] selectedArgs);
if (galleryResult is not null) return galleryResult.Value;
args = selectedArgs;

if (args.Length > 0 && args[0] == "--technical-table")
{
    if (!TechnicalTablePlaygroundSample.TryParseArguments(args, out string resourceName))
    {
        Console.Error.WriteLine("Use --technical-table fixed|auto|reference.");
        return 2;
    }

    using var sample = new TechnicalTablePlaygroundSample(resourceName);
    return HostedPlayground.RunAutomatic(sample.Root, title: "Gubb technical table", width: 900, height: 760,
        frame: UiFrameMode.GubbDrawn);
}

if (args.Contains("--collections-acceptance", StringComparer.Ordinal))
{
    if (args is not ["--collections-acceptance"])
    {
        Console.Error.WriteLine("Use --collections-acceptance by itself.");
        return 2;
    }
    using var sample = new CollectionsAcceptanceFormSample();
    return HostedPlayground.RunAutomatic(sample.Root, title: "Gubb collections acceptance", width: 760, height: 860,
        frame: UiFrameMode.GubbDrawn);
}

if (args is ["--help"] or ["-h"])
{
    PlaygroundSample.WriteHelp("Win32");
    Console.WriteLine("Gubb.Playground.Win32 default: combined two-window acceptance scene; checklist in window A.");
    Console.WriteLine("Usage: Gubb.Playground.Win32 [--renderer vulkan|gdi] [--frame native|gubb|frameless]");
    Console.WriteLine("Technical table samples: --technical-table fixed|auto|reference.");
    Console.WriteLine("Control Gallery: --combined-themes [--renderer vulkan|gdi] [--frame native|gubb|frameless] [--caption-theme-switch-test-proof] (defaults to Vulkan and Gubb-drawn frame).");
    Console.WriteLine("Popup input: --popup-controls opens the shared stock-control and wheel-input fixture.");
    Console.WriteLine("Block form: --block-form [--renderer vulkan|gdi] [--frame native|gubb|frameless] [--outline-resize].");
    Console.WriteLine("For --image-form, --responsive-form and --textbox, Win32 accepts --renderer vulkan|gdi; Vulkan is the default.");
    Console.WriteLine("Textbox input accepts printable ASCII (U+0020-U+007E), inserts at the end, and supports Backspace. Held-key repeat, IME/Compose and international text are not supported.");
    return 0;
}
if (args.Contains("--rounded-renderer-proof", StringComparer.Ordinal))
{
    if (args is not ["--rounded-renderer-proof", "--renderer", "gdi" or "software" or "d3d11" or "d3d12" or "opengl" or "vulkan"])
    {
        Console.Error.WriteLine("Use --rounded-renderer-proof --renderer gdi|software|d3d11|d3d12|opengl|vulkan.");
        return 2;
    }
    Renderer renderer = args[2] switch
    {
        "gdi" => Renderer.Gdi,
        "software" => Renderer.Software,
        "d3d11" => Renderer.Direct3D11,
        "d3d12" => Renderer.Direct3D12,
        "opengl" => Renderer.OpenGL,
        _ => Renderer.Vulkan
    };
    var sample = new RoundedRendererProofSample();
    return HostedPlayground.RunAutomatic(sample.Root,
        title: "Gubb rounded renderer proof", width: 760, height: 540, frame: UiFrameMode.Frameless,
        renderer: renderer);
}
if (args.Contains("--rounded-renderer-focus-alpha-proof", StringComparer.Ordinal))
{
    if (args is not ["--rounded-renderer-focus-alpha-proof", "--renderer", "gdi" or "vulkan"])
    {
        Console.Error.WriteLine("Use --rounded-renderer-focus-alpha-proof --renderer gdi|vulkan.");
        return 2;
    }
    Renderer renderer = args[2] == "gdi" ? Renderer.Gdi : Renderer.Vulkan;
    using var sample = new FocusAlphaOutlineProofSample();
    return HostedPlayground.RunAutomatic(sample.Root,
        title: "Gubb focus alpha proof", width: 760, height: 540, frame: UiFrameMode.Native,
        renderer: renderer);
}
if (args.Contains("--clipboard-form", StringComparer.Ordinal))
{
    bool shortcutProof = args is ["--clipboard-form", "--clipboard-shortcuts"];
    bool seedShortcutSentinel = args is ["--clipboard-form", "--clipboard-shortcuts", "--seed-sentinel"];
    if (args is not ["--clipboard-form"] && !shortcutProof && !seedShortcutSentinel)
    {
        Console.Error.WriteLine("Use --clipboard-form by itself, or --clipboard-form --clipboard-shortcuts [--seed-sentinel] for the opt-in clipboard test fixture.");
        return 2;
    }
    using var sample = new ClipboardFormSample(shortcutProof || seedShortcutSentinel, seedShortcutSentinel);
    string message = seedShortcutSentinel
        ? "Clipboard shortcut proof: use the visible button to seed the ASCII sentinel; it is restored when the window closes normally."
        : shortcutProof
            ? "Clipboard shortcut proof: set the documented ASCII sentinel before launch; it is restored when the window closes normally."
            : "Clipboard proof: seed a multiline, empty, or editor-sized payload, then Copy or Paste. Run a second instance to exchange text between windows.";
    Console.WriteLine(message);
    return HostedPlayground.RunManual(sample.Root, _ => sample.Placements, title: "Gubb Clipboard Proof",
        opened: window =>
        {
            sample.Bind(window);
            if (shortcutProof && !seedShortcutSentinel) sample.BeginShortcutProof();
        });
}
if (args.Contains("--vulkan-canvas", StringComparer.Ordinal))
{
    if (!VulkanCanvasSample.TryParseArgs(args, out string frameName, out bool startClipped))
    {
        Console.Error.WriteLine("Use --vulkan-canvas [--start-clipped] [--frame native|gubb|frameless] by itself.");
        return 2;
    }
    UiFrameMode frame = frameName switch
    {
        "gubb" => UiFrameMode.GubbDrawn,
        "frameless" => UiFrameMode.Frameless,
        _ => UiFrameMode.Native
    };
    using var proofEvents = new PlaygroundProofEventListener();
    try
    {
        var sample = new VulkanCanvasSample(startClipped);
        Console.WriteLine(startClipped
            ? "Vulkan canvas clipped-start proof: the attached canvas starts beyond the viewport clip with nonzero bounds. Click Reveal to move it into view, then Shift to move the triangle viewport; edit the TextBox, toggle the bounded worker delay, resize and hide/minimise to inspect clipping and suspension."
            : "Vulkan canvas proof: watch the animated triangle, shift its viewport, edit the ordinary TextBox, and toggle the bounded cancellation-aware worker delay. Resize and hide/minimise to inspect clipping and suspension.");
        Console.WriteLine($"Selected frame mode: {frameName} ({frame}). F12 closes the window.");
        if (frame == UiFrameMode.Frameless)
            Console.WriteLine("Win32 frameless mode has no standard move or resize controls.");
        int result = HostedPlayground.RunManual(sample.Root, sample.Layout,
            title: "Vulkan canvas", frame: frame,
            showDiagnostics: showWindowDiagnostics,
            opened: window =>
            {
                IDisposable closeShortcut = Gubb.Shortcuts.Hotkeys.Register(window,
                    new(Gubb.Shortcuts.Hotkey.F12), window.RequestClose);
                window.Closed += (_, _) => closeShortcut.Dispose();
            });
        proofEvents?.Drain();
        return result;
    }
    catch (Exception exception)
    {
        Console.Error.WriteLine(exception);
        proofEvents?.Drain();
        return 1;
    }
}

if (args.Contains("--vulkan-child", StringComparer.Ordinal))
{
    Console.Error.WriteLine("This proof moved; run Gubb.Proofs.Win32 --vulkan-child.");
    return 2;
}

if (args.Contains("--frame-proof", StringComparer.Ordinal))
{
    Console.Error.WriteLine("This proof moved; run Gubb.Proofs.Win32 --frame-proof [--renderer vulkan|gdi].");
    return 2;
}

if (args is ["--menu-opening-resolver-proof"])
{
    GubbApplication.Run(new MenuOpeningResolverForm());
    return 0;
}

if (args.Contains("--context-menu-form", StringComparer.Ordinal))
{
    if (!TryContextMenuFormArgs(args, out bool shortInitial, out StyleSheet? theme, out string? themeName,
        out bool useGdi)) return 2;
    try
    {
        var sample = new ContextMenuFormSample(includeMenuBar: true, shortInitial: shortInitial,
            compactMenuHeaders: theme is not null);
        return HostedPlayground.RunManual(sample.Root, sample.Layout, title: "Gubb File Menu and Context Menu",
            height: shortInitial ? 400 : 500, frame: UiFrameMode.GubbDrawn, useGdi: useGdi, opened: window =>
        {
            if (theme is not null)
            {
                window.Context.SetFixedThemeStyleSheets([theme]);
                sample.SetStatus($"Starting theme: {themeName}.");
            }
            sample.Bind(window);
            IDisposable menu = window.RegisterContextMenu(sample.Target, () => sample.Actions);
            IDisposable menuBar = window.RegisterMenuBar(sample.MenuBarEntries);
            Action close = window.RequestClose;
            sample.CloseRequested += close;
            window.Closed += (_, _) => { menu.Dispose(); menuBar.Dispose(); sample.CloseRequested -= close; };
        });
    }
    catch (Exception error) { Console.Error.WriteLine(error); return 1; }
}

if (args.Contains("--combined-themes", StringComparer.Ordinal))
{
    if (!TryCombinedThemesArgs(args, out bool useGdi, out UiFrameMode frame, out bool messageBoxTestProof,
            out bool captionThemeSwitchTestProof))
    {
        return 2;
    }
    try
    {
        var sample = new CombinedThemesFormSample(includeMessageBoxTestAction: messageBoxTestProof,
            captionThemeSwitchTestProof: captionThemeSwitchTestProof);
        Console.WriteLine(captionThemeSwitchTestProof
            ? "Control Gallery held-caption proof: starts with Windows XP Blue; the exact captured Maximise press advances to Windows 7."
            : $"Control Gallery: a control tree with a themed preview and dropdown. It starts with {sample.CurrentThemeName}; the selected theme applies to the Gallery window.");
        return HostedPlayground.RunCombinedThemes(sample, useGdi, frame, captionThemeSwitchTestProof);
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error);
        return 1;
    }
}
if (args.Contains("--popup-controls", StringComparer.Ordinal))
{
    if (args is not ["--popup-controls"])
    {
        Console.Error.WriteLine("Use --popup-controls by itself.");
        return 2;
    }
    var sample = new PopupControlsSample();
    return HostedPlayground.RunAutomatic(sample.Root, title: "Gubb popup controls", width: 800, height: 760,
        frame: UiFrameMode.GubbDrawn, opened: sample.Attach, connectTestingHost: false);
}
if (args.Contains("--owned-dialog", StringComparer.Ordinal))
{
    if (args is not ["--owned-dialog"])
    {
        Console.Error.WriteLine("Use --owned-dialog by itself.");
        return 2;
    }
    try
    {
        var sample = new OwnedDialogSample();
        Console.WriteLine("Owned modeless dialog: keep the owner usable; open, accept, cancel, close, and reopen the dialog.");
        return HostedPlayground.RunOwnedDialog(sample);
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error);
        return 1;
    }
}

if (args.Contains("--tool-window", StringComparer.Ordinal))
{
    if (!TryOwnedToolWindowArgs(args, out bool useGdi, out bool captionTestProof, out StyleSheet? theme)) return 2;
    try
    {
        var sample = new OwnedToolWindowSample();
        Console.WriteLine(captionTestProof
            ? $"Owned tool-window caption proof: observe the compact {(useGdi ? "GDI" : "Vulkan")} palette and close it through its caption."
            : "Owned tool window: open the compact palette, focus its button, and continue using the owner.");
        return HostedPlayground.RunOwnedToolWindow(sample, captionTestProof, theme, useGdi);
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error);
        return 1;
    }
}

if (args.Contains("--image-form", StringComparer.Ordinal))
{
    if (!TrySampleRendererArgsWithFrame(args, "--image-form", allowClientFrame: false,
            allowStrictResources: true, out bool useGdi, out _, out bool strictResources,
            out bool gubbFrame, allowGubbFrame: true)) return 2;
    try
    {
        if (strictResources) VerifiedSampleResource.Preflight();
        var sample = new RasterImageSample();
        Console.WriteLine("Raster image form: cycle source A, B and none, or cycle contain, cover and fill. Resize to inspect centred fit and clipping.");
        return HostedPlayground.RunManual(sample.Root, sample.Layout, useGdi: useGdi,
            frame: gubbFrame ? UiFrameMode.GubbDrawn : UiFrameMode.Native);
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error);
        return 1;
    }
}

if (args.Contains("--check-publication", StringComparer.Ordinal))
{
    Console.Error.WriteLine("This check moved; run Gubb.Proofs.Win32 --check-publication.");
    return 2;
}

if (args.Contains("--check-binding-lifetimes", StringComparer.Ordinal))
{
    Console.Error.WriteLine("This check moved; run Gubb.Proofs.Win32 --check-binding-lifetimes.");
    return 2;
}

if (args.Contains("--font-label", StringComparer.Ordinal))
{
    if (args is not ["--font-label"])
    {
        Console.Error.WriteLine("Use --font-label by itself; this proof uses the GDI renderer.");
        return 2;
    }

    try
    {
        var sample = new ThreeControlSample(demonstrateFonts: true);
        Console.WriteLine("GDI Label font proof: activate the button to cycle through Arial, empty-family fallback, unavailable-family fallback, and reset. Click it or focus it with Tab and press Space.");
        return HostedPlayground.RunFlat(sample.Placements, useGdi: true);
    }
    catch (Exception exception)
    {
        Console.Error.WriteLine(exception);
        return 1;
    }
}

if (args.Length == 0)
{
    try
    {
        var first = new CombinedAcceptanceSample();
        var second = new ResponsiveFormSample("B");
        Console.WriteLine("Combined acceptance scene: follow the numbered checklist in window A. Close either window to check sibling lifetime.");
        return HostedPlayground.RunTwoResponsive(
            (first.InitialPlacements, first.Layout),
            (second.InitialPlacements, second.Layout),
            first.AttachPosts);
    }
    catch (Exception exception)
    {
        Console.Error.WriteLine(exception);
        return 1;
    }
}

if (args.Contains("--post-result", StringComparer.Ordinal))
{
    if (args is not ["--post-result"])
    {
        Console.Error.WriteLine("Use --post-result by itself.");
        return 2;
    }
    try
    {
        var first = new ResponsiveFormSample("A");
        var second = new ResponsiveFormSample("B");
        Console.WriteLine("Two independent forms: type different ASCII text in each field and click Read. Closing the last window exits.");
        return HostedPlayground.RunTwoResponsive(
            (first.InitialPlacements, first.Layout),
            (second.InitialPlacements, second.Layout),
            started: posts => BackgroundResultSample.Start(posts, first.Echo));
    }
    catch (Exception exception)
    {
        Console.Error.WriteLine(exception);
        return 1;
    }
}

if (args.Contains("--two-windows", StringComparer.Ordinal))
{
    if (args is not ["--two-windows"])
    {
        Console.Error.WriteLine("Use --two-windows by itself.");
        return 2;
    }
    try
    {
        var first = new ResponsiveFormSample("A");
        var second = new ResponsiveFormSample("B");
        Console.WriteLine("Two independent forms: type different ASCII text in each field and click Read. Closing the last window exits.");
        return HostedPlayground.RunTwoResponsive(
            (first.InitialPlacements, first.Layout),
            (second.InitialPlacements, second.Layout));
    }
    catch (Exception exception)
    {
        Console.Error.WriteLine(exception);
        return 1;
    }
}

if (args is ["--controls-visuals"])
{
    using var sample = new ControlsVisualsSample();
    return HostedPlayground.RunAutomatic(sample.Root, title: "Gubb Calendar and ToolBar visual proof",
        width: 800, height: 640, frame: UiFrameMode.GubbDrawn);
}
if (args.Contains("--html-form", StringComparer.Ordinal))
{
    bool datePickerProof = args.Contains("--date-picker-proof", StringComparer.Ordinal);
    if (args.Any(argument => argument is not ("--html-form" or "--strict-resources" or "--date-picker-proof")) ||
        args.Length != args.Distinct(StringComparer.Ordinal).Count() || args.Length == 0 || args[0] != "--html-form")
    {
        Console.Error.WriteLine("Use --html-form [--strict-resources] [--date-picker-proof].");
        return 2;
    }
    try
    {
        if (args.Contains("--strict-resources", StringComparer.Ordinal)) VerifiedSampleResource.Preflight();
        using var sample = new HtmlFormSample(datePickerProof, fileDropProof: true);
        Console.WriteLine("Compiled HTML form: type printable ASCII and click Read to update the echo label.");
        if (datePickerProof) Console.WriteLine("Date fixture IDs: calendar-date-picker-proof, date-picker-proof; reveal actions: calendar-date-reveal, date-picker-reveal; readouts: calendar-date-picker-current/event and date-picker-current/event.");
        return HostedPlayground.RunAutomatic(sample.Root, frame: datePickerProof ? UiFrameMode.GubbDrawn : UiFrameMode.Native,
            opened: window =>
            {
                sample.AttachDragDrop(window.DragDrop);
                sample.AttachFileDrop(window);
            });
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error);
        return 1;
    }
}

if (args.Contains("--textarea", StringComparer.Ordinal))
{
    if (args is not ["--textarea"])
    {
        Console.Error.WriteLine("Use --textarea by itself; it cannot be combined with other modes or renderer options.");
        return 2;
    }
    try
    {
        using var sample = new TextAreaFormSample();
        Console.WriteLine("Textarea form: edit the working notes and click Read; the archived note and record ID are read-only.");
        return HostedPlayground.RunAutomatic(sample.Root, height: 560);
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error);
        return 1;
    }
}

if (args.Contains("--css-transitions-form", StringComparer.Ordinal))
{
    if (!TrySampleRendererArgs(args, "--css-transitions-form", allowClientFrame: false,
            allowStrictResources: false, out bool useGdi, out _, out _)) return 2;
    try
    {
        using var sample = new CssTransitionsFormSample();
        Console.WriteLine("CSS transitions: use the Play/Reset save-status button to start and remove a finite background animation.");
        return HostedPlayground.RunAutomatic(sample.Root, title: "Gubb CSS transitions", useGdi: useGdi);
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error);
        return 1;
    }
}

if (args.Contains("--css-blur-form", StringComparer.Ordinal))
{
    if (args is not (["--css-blur-form"] or
        ["--css-blur-form", "--renderer", "vulkan" or "gdi" or "software" or "opengl" or "d3d11" or "d3d12"]))
    {
        Console.Error.WriteLine("Use --css-blur-form [--renderer vulkan|gdi|software|opengl|d3d11|d3d12].");
        return 2;
    }
    Renderer? renderer = args.Length == 1 ? null : args[2] switch
    {
        "gdi" => Renderer.Gdi,
        "software" => Renderer.Software,
        "opengl" => Renderer.OpenGL,
        "d3d11" => Renderer.Direct3D11,
        "d3d12" => Renderer.Direct3D12,
        _ => Renderer.Vulkan
    };
    try
    {
        using var sample = new CssBlurFormSample();
        Console.WriteLine("CSS blur: compare control blur, backdrop blur and the direct no-blur state.");
        return HostedPlayground.RunAutomatic(sample.Root, title: "Gubb CSS blur", renderer: renderer);
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error);
        return 1;
    }
}

if (args.Contains("--wrap-form", StringComparer.Ordinal))
{
    if (!TrySampleRendererArgs(args, "--wrap-form", allowClientFrame: false, allowStrictResources: false,
            out bool useGdi, out _, out _)) return 2;
    try
    {
        using var sample = new WrappingLabelSample();
        return HostedPlayground.RunAutomatic(sample.Root, useGdi: useGdi);
    }
    catch (Exception exception)
    {
        Console.Error.WriteLine(exception);
        return 1;
    }
}

if (args.Contains("--tabs-themes", StringComparer.Ordinal))
{
    if (args is not ["--tabs-themes"])
    {
        Console.Error.WriteLine("Use --tabs-themes by itself; it cannot be combined with other modes or renderer options.");
        return 2;
    }
    var sample = new TabsThemesFormSample();
    Console.WriteLine("Tabs themes: F6 or Switch theme cycles Gubb Light, Gubb Dark, Windows XP Blue, Windows 7 and Custom theme. Select other page keeps its own focus; set and clear the second header's local colour override.");
    return HostedPlayground.RunAutomatic(sample.Root, title: "Gubb Tabs themes", frame: UiFrameMode.GubbDrawn,
        opened: window =>
        {
            IDisposable shortcut = Gubb.Shortcuts.Hotkeys.Register(window, new(Gubb.Shortcuts.Hotkey.F6), sample.SelectNextTheme);
            window.Closed += (_, _) => shortcut.Dispose();
        });
}

if (args.Contains("--tabs-reference", StringComparer.Ordinal))
{
    StockTabsReferenceSample? sample = StockTabsReferenceSample.FromArguments(args);
    if (sample is null) return 2;
    using (sample)
        return HostedPlayground.RunAutomatic(sample.Root, title: "Gubb stock tabs", frame: UiFrameMode.GubbDrawn);
}

if (args.Contains("--tree-view", StringComparer.Ordinal))
{
    if (args is not ["--tree-view"])
    {
        Console.Error.WriteLine("Use --tree-view by itself.");
        return 2;
    }
    using var sample = new TreeViewFormSample();
    return HostedPlayground.RunAutomatic(sample.Root, title: "Gubb TreeView typeahead",
        opened: window =>
        {
            IDisposable shortcut = sample.AttachWindow(window);
            window.Closed += (_, _) => shortcut.Dispose();
        });
}
if (args.Contains("--accessibility-form", StringComparer.Ordinal))
{
    if (!TrySampleRendererArgs(args, "--accessibility-form", allowClientFrame: false,
            allowStrictResources: false, out bool useGdi, out _, out _)) return 2;
    using var sample = new AccessibilityFormSample();
    Console.WriteLine("Accessibility form: use Narrator to move between two text fields, two editors, choices, and named actions. The Win32 provider is enabled for this window only.");
    return HostedPlayground.RunAutomatic(sample.Root, title: "Gubb accessibility form", width: 760, height: 760, useGdi: useGdi,
        opened: window => Win32Hosting.EnableAccessibility(window, sample.AccessibilityOptions));
}
if (args.Contains("--tabs-form", StringComparer.Ordinal))
{
    if (args is not ["--tabs-form"])
    {
        Console.Error.WriteLine("Use --tabs-form by itself; it cannot be combined with other modes or renderer options.");
        return 2;
    }
    using var sample = new TabsFormSample();
    Console.WriteLine("Tabs: click a header or use Left/Right, then Tab into the selected page. F6 selects the other page while preserving unrelated focus.");
    return HostedPlayground.RunAutomatic(sample.Root, title: "Gubb Tabs", frame: UiFrameMode.GubbDrawn,
        opened: window =>
        {
            sample.AttachWindow(window);
            IDisposable shortcut = Gubb.Shortcuts.Hotkeys.Register(window, new(Gubb.Shortcuts.Hotkey.F6), sample.SelectOtherPage);
            window.Closed += (_, _) => shortcut.Dispose();
        });
}

if (args.Contains("--retained-tab-transfer-form", StringComparer.Ordinal))
{
    bool testProof = args is ["--retained-tab-transfer-form", "--retained-tab-transfer-proof"];
    if (args is not ["--retained-tab-transfer-form"] && !testProof)
    {
        Console.Error.WriteLine("Use --retained-tab-transfer-form by itself, or add --retained-tab-transfer-proof for the opt-in test fixture.");
        return 2;
    }
    using var sample = new RetainedTabTransferSample(emptyRightGroup: testProof);
    Console.WriteLine("Retained tabs: edit and select text, then use F7 to move the left selected page right or Shift+F7 to move the right selected page left. The buttons do the same.");
    return HostedPlayground.RunAutomatic(sample.Root, title: "Gubb retained tab transfer", width: 960, height: 640,
        frame: UiFrameMode.GubbDrawn, opened: window =>
        {
            sample.AttachWindow(window);
            IDisposable moveRight = Gubb.Shortcuts.Hotkeys.Register(window, new(Gubb.Shortcuts.Hotkey.F7), sample.MoveLeftToRight);
            IDisposable moveLeft = Gubb.Shortcuts.Hotkeys.Register(window,
                new(Gubb.Shortcuts.Hotkey.F7, Gubb.Shortcuts.KeyModifiers.Shift), sample.MoveRightToLeft);
            window.Closed += (_, _) => { moveRight.Dispose(); moveLeft.Dispose(); };
        });
}

if (args.Contains("--colour-picker-form", StringComparer.Ordinal))
{
    bool testProof = args.Contains("--test-proof", StringComparer.Ordinal);
    if (args.Length != (testProof ? 2 : 1) || !args.Contains("--colour-picker-form", StringComparer.Ordinal))
    {
        Console.Error.WriteLine("Use --colour-picker-form with optional --test-proof.");
        return 2;
    }
    using var sample = new ColourPickerFormSample(testProof);
    return HostedPlayground.RunAutomatic(sample.Root, title: "Gubb ColourPicker", frame: UiFrameMode.GubbDrawn,
        opened: sample.AttachWindow);
}

if (args.Contains("--domain-updown-form", StringComparer.Ordinal))
{
    if (args is not ["--domain-updown-form"])
    {
        Console.Error.WriteLine("Use --domain-updown-form by itself.");
        return 2;
    }
    using var sample = new DomainUpDownFormSample();
    return HostedPlayground.RunAutomatic(sample.Root, title: "Gubb DomainUpDown", frame: UiFrameMode.GubbDrawn,
        opened: sample.AttachWindow);
}

if (args.Contains("--bar-chart-form", StringComparer.Ordinal))
{
    if (args is not ["--bar-chart-form"])
    {
        Console.Error.WriteLine("Use --bar-chart-form by itself.");
        return 2;
    }
    using var sample = new BarChartFormSample();
    return HostedPlayground.RunAutomatic(sample.Root, title: "Gubb BarChart", frame: UiFrameMode.GubbDrawn);
}

if (args.Contains("--property-grid-form", StringComparer.Ordinal))
{
    bool testProof = args is ["--property-grid-form", "--test-proof"];
    if (args is not ["--property-grid-form"] && !testProof)
    {
        Console.Error.WriteLine("Use --property-grid-form [--test-proof].");
        return 2;
    }
    using var sample = new PropertyGridFormSample(testProof);
    return HostedPlayground.RunAutomatic(sample.Root, title: "Gubb PropertyGrid", frame: UiFrameMode.GubbDrawn,
        opened: sample.AttachWindow, connectTestingHost: false);
}

if (args.Contains("--inline-form", StringComparer.Ordinal))
{
    if (!TrySampleRendererArgs(args, "--inline-form", allowClientFrame: false, allowStrictResources: false,
            out bool useGdi, out _, out _)) return 2;
    try
    {
        using var sample = new InlineParagraphSample();
        return HostedPlayground.RunAutomatic(sample.Root, useGdi: useGdi);
    }
    catch (Exception exception)
    {
        Console.Error.WriteLine(exception);
        return 1;
    }
}

if (args.Contains("--rich-text-view-form", StringComparer.Ordinal))
{
    if (!TrySampleRendererArgs(args, "--rich-text-view-form", allowClientFrame: false, allowStrictResources: false,
            out bool useGdi, out _, out _)) return 2;
    var sample = new RichTextViewFormSample();
    return HostedPlayground.RunAutomatic(sample.Root, title: "Gubb RichTextView", useGdi: useGdi);
}

if (args.Contains("--rich-text-editor-form", StringComparer.Ordinal))
{
    if (!TrySampleRendererArgs(args, "--rich-text-editor-form", allowClientFrame: false, allowStrictResources: false,
            out bool useGdi, out _, out _)) return 2;
    var sample = new RichTextEditorFormSample();
    return HostedPlayground.RunAutomatic(sample.Root, title: "Gubb Rich text editor", opened: sample.AttachWindow, useGdi: useGdi);
}

if (args.Contains("--block-form", StringComparer.Ordinal))
{
    string rendererName = "vulkan", frameName = "native";
    bool rendererSpecified = false, frameSpecified = false, outlineResize = false, modeSeen = false;
    string? optionError = null;
    for (int i = 0; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--block-form":
                if (modeSeen) optionError = "--block-form may be specified once.";
                modeSeen = true;
                break;
            case "--renderer":
                if (rendererSpecified) { optionError = "--renderer may be specified once."; break; }
                rendererSpecified = true;
                if (i + 1 >= args.Length || args[i + 1] is not ("vulkan" or "gdi"))
                    optionError = "Choose --renderer vulkan or --renderer gdi.";
                else rendererName = args[++i];
                break;
            case "--frame":
                if (frameSpecified) { optionError = "--frame may be specified once."; break; }
                frameSpecified = true;
                if (i + 1 >= args.Length || args[i + 1] is not ("native" or "gubb" or "frameless"))
                    optionError = "Choose --frame native, --frame gubb or --frame frameless.";
                else frameName = args[++i];
                break;
            case "--outline-resize":
                if (outlineResize) optionError = "--outline-resize may be specified once.";
                outlineResize = true;
                break;
            default:
                optionError = $"Unexpected option '{args[i]}' for --block-form.";
                break;
        }
        if (optionError is not null) break;
    }
    if (!modeSeen && optionError is null) optionError = "--block-form is required.";
    if (optionError is not null)
    {
        Console.Error.WriteLine($"{optionError} Usage: Gubb.Playground.Win32 --block-form [--renderer vulkan|gdi] [--frame native|gubb|frameless] [--outline-resize].");
        return 2;
    }
    UiFrameMode frame = frameName switch
    {
        "gubb" => UiFrameMode.GubbDrawn,
        "frameless" => UiFrameMode.Frameless,
        _ => UiFrameMode.Native
    };
    try
    {
        using var sample = new BlockFormSample();
        UiRendering rendering = rendererName == "gdi" ? Win32Hosting.CreateGdiRendering() : VulkanHosting.CreateRendering();
        using UiContext context = Win32Hosting.CreateContext(rendering, new UiContextOptions());
        UiWindow window = context.OpenWindow(UiContent.Automatic(sample.Root),
            new UiWindowOptions($"Gubb Playground — frame: {frameName}", 800, 500, Frame: frame)
            { ShowDiagnostics = showWindowDiagnostics, ShowTimingDiagnostics = showBlockTimingDiagnostics, UseOutlineResize = outlineResize });
        using IDisposable? testing = GubbTestHost.ConnectIfRequested(window);
        if (outlineResize)
            _ = window.OpenForm(new OutlineResizeChildForm(window, showWindowDiagnostics));
        IDisposable closeShortcut = Gubb.Shortcuts.Hotkeys.Register(window, new(Gubb.Shortcuts.Hotkey.F12), window.RequestClose);
        window.Closed += (_, _) => closeShortcut.Dispose();
        void ReportGeometry()
        {
            if (window.Geometry is { } geometry)
                Console.WriteLine($"Block form content: {geometry.ContentBounds.Width:0.#}x{geometry.ContentBounds.Height:0.#} logical units at scale {geometry.Scale:0.##}.");
            else
                Console.WriteLine("Block form content geometry is unavailable.");
        }
        window.GeometryChanged += (_, _) => ReportGeometry();
        ReportGeometry();
        UiPostHandle posts = window.Posts;
        _ = Task.Run(() => posts.TryPost(() => window.Title = $"Gubb Playground — posted update — frame: {frameName}"));
        Console.WriteLine($"Selected frame request: {frameName} ({frame}); renderer: {rendererName}.");
        Console.WriteLine("F12 closes the window. Resize, edit the field, change spacing, and detach or restore the field row.");
        if (frame == UiFrameMode.Frameless)
            Console.WriteLine("Win32 frameless mode has no standard move or resize controls.");
        Console.WriteLine("The title update is posted from a worker through the public window handle.");
        context.Run();
        return 0;
    }
    catch (Exception exception)
    {
        Console.Error.WriteLine(exception);
        return 1;
    }
}

if (args.Contains("--scroll-form", StringComparer.Ordinal))
{
    if (args is not ["--scroll-form"])
    {
        Console.Error.WriteLine("Use --scroll-form by itself.");
        return 2;
    }
    try
    {
        var sample = new ScrollFormSample();
        Console.WriteLine("Scroll viewport proof: wheel over the column, resize, reset to top, then shorten and restore its final paragraph.");
        return HostedPlayground.RunAutomatic(sample.Root, title: "Gubb Scroll Viewport", frame: UiFrameMode.GubbDrawn);
    }
    catch (Exception exception)
    {
        Console.Error.WriteLine(exception);
        return 1;
    }
}

if (args.Contains("--combo-box", StringComparer.Ordinal))
{
    if (args is not ["--combo-box"])
    {
        Console.Error.WriteLine("Use --combo-box by itself.");
        return 2;
    }
    try
    {
        var sample = new ComboBoxFormSample();
        return HostedPlayground.RunAutomatic(sample.Root, title: "Gubb ComboBox Picker", frame: UiFrameMode.GubbDrawn,
            opened: window =>
            {
                window.Closed += (_, _) =>
                {
                    sample.Dispose();
                };
            });
    }
    catch (Exception exception)
    {
        Console.Error.WriteLine(exception);
        return 1;
    }
}

if (args.Contains("--list-box", StringComparer.Ordinal))
{
    if (args is not ["--list-box"])
    {
        Console.Error.WriteLine("Use --list-box by itself.");
        return 2;
    }
    try
    {
        using var sample = new ListBoxFormSample();
        return HostedPlayground.RunAutomatic(sample.Root, title: "Gubb ListBox", frame: UiFrameMode.GubbDrawn,
            opened: window =>
            {
                IDisposable shortcut = sample.AttachWindow(window);
                window.Closed += (_, _) => shortcut.Dispose();
            });
    }
    catch (Exception exception)
    {
        Console.Error.WriteLine(exception);
        return 1;
    }
}

if (args.Contains("--list-view", StringComparer.Ordinal))
{
    if (args is not ["--list-view"])
    {
        Console.Error.WriteLine("Use --list-view by itself.");
        return 2;
    }
    try
    {
        using var sample = new ListViewFormSample();
        return HostedPlayground.RunAutomatic(sample.Root, title: "Gubb ListView", frame: UiFrameMode.GubbDrawn);
    }
    catch (Exception exception)
    {
        Console.Error.WriteLine(exception);
        return 1;
    }
}

if (args.Contains("--data-grid-form", StringComparer.Ordinal))
{
    if (args is not ["--data-grid-form"] and not ["--data-grid-form", "--large"] and
        not ["--data-grid-form", "--bound"])
    {
        Console.Error.WriteLine("Use --data-grid-form [--large|--bound].");
        return 2;
    }
    try
    {
        var sample = new DataGridFormSample(args is ["--data-grid-form", "--large"],
            args is ["--data-grid-form", "--bound"]);
        return HostedPlayground.RunAutomatic(sample.Root, title: "Gubb DataGrid", frame: UiFrameMode.GubbDrawn,
            opened: sample.AttachWindow, connectTestingHost: false);
    }
    catch (Exception exception)
    {
        Console.Error.WriteLine(exception);
        return 1;
    }
}

if (args.Contains("--binary-form", StringComparer.Ordinal))
{
    if (args is not ["--binary-form"])
    {
        Console.Error.WriteLine("Use --binary-form by itself; it cannot be combined with other modes or renderer options.");
        return 2;
    }
    try
    {
        using var sample = new BinaryFormSample();
        return HostedPlayground.RunManual(sample.Root, sample.Layout);
    }
    catch (Exception exception)
    {
        Console.Error.WriteLine(exception);
        return 1;
    }
}

if (args.Contains("--binding-form", StringComparer.Ordinal))
{
    if (args is not ["--binding-form"])
    {
        Console.Error.WriteLine("Use --binding-form by itself; it cannot be combined with other modes or renderer options.");
        return 2;
    }
    try
    {
        var sample = new OneWayBindingSample();
        return HostedPlayground.RunManual(sample.Root, sample.Layout, frame: UiFrameMode.GubbDrawn,
            opened: window => window.Closing += (_, _) => sample.BindingLifetime.Dispose(), afterRun: sample.ReportAfterRun);
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error);
        return 1;
    }
}

if (args.Contains("--notify-form", StringComparer.Ordinal))
{
    bool testProof = args is ["--notify-form", "--test-proof"];
    if (!testProof && args is not ["--notify-form"])
    {
        Console.Error.WriteLine("Use --notify-form [--test-proof]; it cannot be combined with other modes or renderer options.");
        return 2;
    }
    try
    {
        var sample = new GeneratedNotificationSample(testProof);
        Console.WriteLine("Generated notifications: change FirstName/LastName, assign an equal value, set FirstName null, or trigger one nested unrelated change. See PropertyChanged trace below.");
        return HostedPlayground.RunManual(sample.Root, sample.Layout, frame: UiFrameMode.GubbDrawn,
            opened: window => window.Closing += (_, _) => sample.BindingLifetime.Dispose());
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error);
        return 1;
    }
}

if (args.Contains("--quote-form", StringComparer.Ordinal))
{
    bool tooltipTestProof = args.Contains("--tooltip-test-proof", StringComparer.Ordinal);
    bool useGdi = args.Contains("--renderer", StringComparer.Ordinal) && args[^1] == "gdi";
    if (args is not ["--quote-form"] and not ["--quote-form", "--tooltip-test-proof"] and
        not ["--quote-form", "--tooltip-test-proof", "--renderer", "gdi"] and
        not ["--quote-form", "--tooltip-test-proof", "--renderer", "vulkan"])
    {
        Console.Error.WriteLine("Use --quote-form [--tooltip-test-proof [--renderer vulkan|gdi]].");
        return 2;
    }
    IDisposable? quoteTesting = null;
    try
    {
        using var sample = new QuoteCalculatorSample();
        IDisposable? toolTip = null;
        int result = HostedPlayground.RunAutomatic(sample.Root, width: 800, height: 640, frame: UiFrameMode.GubbDrawn,
            connectTestingHost: false,
            opened: window =>
            {
                toolTip = window.RegisterToolTip(sample.ChangeInactiveButton, "Increase the other preset's quantity; this preview stays unchanged.");
                window.Closing += (_, _) => sample.DisconnectBindings();
                quoteTesting = GubbTestHost.ConnectIfRequested(window);
                if (!tooltipTestProof || quoteTesting is null)
                {
                    window.Closed += (_, _) => toolTip?.Dispose();
                    return;
                }
                try
                {
                    GubbTestHost.EnableToolTipTesting(quoteTesting!, sample.ChangeInactiveButton);
                    IDisposable proof = sample.StartToolTipTestProof(window, toolTip!, quoteTesting!);
                    quoteTesting = null;
                    toolTip = null;
                    window.Closed += (_, _) => proof.Dispose();
                }
                catch
                {
                    quoteTesting?.Dispose();
                    quoteTesting = null;
                    toolTip?.Dispose();
                    toolTip = null;
                    throw;
                }
            }, useGdi: useGdi);
        sample.ReportAfterRun();
        return result;
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error);
        return 1;
    }
    finally { quoteTesting?.Dispose(); }
}

if (args.Contains("--file-browser-form", StringComparer.Ordinal))
{
    if (args is not ["--file-browser-form"])
    {
        Console.Error.WriteLine("Use --file-browser-form by itself.");
        return 2;
    }
    try
    {
        using var sample = new FileBrowserEmbeddingSample();
        return HostedPlayground.RunAutomatic(sample.Root, title: "Gubb embedded file browser", width: 1000, height: 640,
            opened: sample.Attach);
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error);
        return 1;
    }
}

if (args.Contains("--time-picker-form", StringComparer.Ordinal))
{
    bool testProof = args.Contains("--test-proof", StringComparer.Ordinal);
    if (args.Length != (testProof ? 2 : 1) || !args.Contains("--time-picker-form", StringComparer.Ordinal))
    {
        Console.Error.WriteLine("Use --time-picker-form with optional --test-proof.");
        return 2;
    }
    try
    {
        var sample = new TimePickerFormSample(testProof);
        return HostedPlayground.RunAutomatic(sample.Root, width: 800, height: 300, frame: UiFrameMode.GubbDrawn);
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error);
        return 1;
    }
}

if (args.Contains("--theme-form", StringComparer.Ordinal))
{
    if (args is not ["--theme-form"])
    {
        Console.Error.WriteLine("Use --theme-form by itself; it cannot be combined with other modes or renderer options.");
        return 2;
    }
    try
    {
        var sample = new ThemeFormSample();
        Console.WriteLine("Switch Teal and Amber with the button or F6. The label keeps its local colour until Clear label override; click count, field text and focus are retained.");
        return HostedPlayground.RunManual(sample.Root, sample.Layout, frame: UiFrameMode.GubbDrawn, opened: window =>
        {
            IDisposable shortcut = Gubb.Shortcuts.Hotkeys.Register(window, new(Gubb.Shortcuts.Hotkey.F6), sample.SelectNextTheme);
            window.Closed += (_, _) => shortcut.Dispose();
        });
    }
    catch (Exception exception)
    {
        Console.Error.WriteLine(exception);
        return 1;
    }
}

if (args.Contains("--text-editor-themes", StringComparer.Ordinal))
{
    if (args.Contains("--csharp-startup-proof", StringComparer.Ordinal))
    {
        bool valid = args is ["--text-editor-themes", "--csharp-startup-proof", "light"] or
            ["--text-editor-themes", "--csharp-startup-proof", "light", "--renderer", "vulkan"] or
            ["--text-editor-themes", "--csharp-startup-proof", "light", "--renderer", "gdi"] or
            ["--text-editor-themes", "--csharp-startup-proof", "dark"] or
            ["--text-editor-themes", "--csharp-startup-proof", "dark", "--renderer", "vulkan"] or
            ["--text-editor-themes", "--csharp-startup-proof", "dark", "--renderer", "gdi"];
        if (!valid)
        {
            Console.Error.WriteLine("Use --text-editor-themes --csharp-startup-proof light|dark [--renderer vulkan|gdi].");
            return 2;
        }
        TextEditorHighlightingPalette startupPalette = args[2] == "light"
            ? TextEditorHighlightingPalette.Light : TextEditorHighlightingPalette.Dark;
        bool useGdi = args is [.., "--renderer", "gdi"];
        try
        {
            var proof = new TextEditorThemesFormSample(csharpStartupPalette: startupPalette);
            return HostedPlayground.RunAutomatic(proof.Root, title: "Gubb TextEditor C# startup proof",
                frame: UiFrameMode.GubbDrawn, useGdi: useGdi, opened: window =>
                {
                    proof.AttachWindow(window);
                    window.Closed += (_, _) =>
                    {
                        proof.Dispose();
                    };
                });
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
    }
    Renderer? verticalScrollBarRenderer = args switch
    {
        ["--text-editor-themes", "--vertical-scrollbar-proof", "--renderer", "gdi"] => Renderer.Gdi,
        ["--text-editor-themes", "--vertical-scrollbar-proof", "--renderer", "software"] => Renderer.Software,
        ["--text-editor-themes", "--vertical-scrollbar-proof", "--renderer", "d3d11"] => Renderer.Direct3D11,
        ["--text-editor-themes", "--vertical-scrollbar-proof", "--renderer", "d3d12"] => Renderer.Direct3D12,
        ["--text-editor-themes", "--vertical-scrollbar-proof", "--renderer", "opengl"] => Renderer.OpenGL,
        ["--text-editor-themes", "--vertical-scrollbar-proof", "--renderer", "vulkan"] => Renderer.Vulkan,
        _ => null
    };
    bool verticalScrollBarProof = args is ["--text-editor-themes", "--vertical-scrollbar-proof"] ||
        verticalScrollBarRenderer.HasValue;
    bool sharedPickerProof = args is ["--text-editor-themes", "--shared-picker-proof"] or
        ["--text-editor-themes", "--shared-picker-proof", "--shared-picker-start-folder", _];
    string? sharedPickerStartFolder = null;
    if (args is ["--text-editor-themes", "--shared-picker-proof", "--shared-picker-start-folder", var startFolder])
    {
        if (!Path.IsPathFullyQualified(startFolder) || !Directory.Exists(startFolder))
        {
            Console.Error.WriteLine("--shared-picker-start-folder requires an existing absolute directory.");
            return 2;
        }
        sharedPickerStartFolder = Path.GetFullPath(startFolder);
    }
    if (!verticalScrollBarProof && !sharedPickerProof && args is not ["--text-editor-themes"] && sharedPickerStartFolder is null)
    {
        Console.Error.WriteLine("Use --text-editor-themes [--vertical-scrollbar-proof [--renderer gdi|software|d3d11|d3d12|opengl|vulkan] | --shared-picker-proof [--shared-picker-start-folder <absolute-directory>]].");
        return 2;
    }
    try
    {
        var sample = new TextEditorThemesFormSample(verticalScrollBarProof, sharedPickerProof, sharedPickerStartFolder);
        Console.WriteLine("F6 or the button cycles Gubb Light, Gubb Dark, Custom editor, Windows XP Blue and Windows 7. Try blocking error, nonblocking and multi-action confirmation prompts while editing. F8 posts a nonblocking confirmation and Shift+F8 posts a blocking confirmation. Blocking prompts use Tab/Shift+Tab, Enter and Escape, and scroll when needed. Select text, use editor navigation, Enter and clipboard shortcuts, disable the editor, set and clear local colours, and close. Keyboard text entry is printable ASCII.");
        return HostedPlayground.RunAutomatic(sample.Root, title: "Gubb TextEditor themes", frame: UiFrameMode.GubbDrawn,
            renderer: verticalScrollBarRenderer,
            opened: window =>
            {
                sample.AttachWindow(window);
                IDisposable shortcut = Gubb.Shortcuts.Hotkeys.Register(window, new(Gubb.Shortcuts.Hotkey.F6), sample.SelectNextTheme);
                window.Closed += (_, _) => shortcut.Dispose();
            });
    }
    catch (Exception exception)
    {
        Console.Error.WriteLine(exception);
        return 1;
    }
}

if (args.Contains("--supplied-themes", StringComparer.Ordinal))
{
    if (args is not ["--supplied-themes"])
    {
        Console.Error.WriteLine("Use --supplied-themes by itself.");
        return 2;
    }
    try
    {
        var sample = new SuppliedThemesFormSample();
        Console.WriteLine("Switch Gubb Light, Gubb Dark and the compiled custom replacement. F6 switches theme while field focus is retained; the button also switches theme. Try control states, disable/re-enable the field and counter, and set then clear the Label override.");
        return HostedPlayground.RunAutomatic(sample.Root, title: "Gubb supplied themes", frame: UiFrameMode.GubbDrawn,
            opened: window => { IDisposable shortcut = Gubb.Shortcuts.Hotkeys.Register(window, new(Gubb.Shortcuts.Hotkey.F6), sample.SelectNextTheme); window.Closed += (_, _) => shortcut.Dispose(); });
    }
    catch (Exception exception)
    {
        Console.Error.WriteLine(exception);
        return 1;
    }
}

if (args.Contains("--style-form", StringComparer.Ordinal))
{
    if (args is not ["--style-form"])
    {
        Console.Error.WriteLine("Use --style-form by itself; it cannot be combined with other modes or renderer options.");
        return 2;
    }
    try
    {
        using var sample = new StyleFormSample();
        Console.WriteLine("Use the buttons to compare style origins, local clearing, inheritance, selector changes, input states and font-driven placement. Click the target, hold it, or focus it and press Space.");
        return HostedPlayground.RunManual(sample.Root, sample.Layout);
    }
    catch (Exception exception)
    {
        Console.Error.WriteLine(exception);
        return 1;
    }
}

if (args.Contains("--button-semantics", StringComparer.Ordinal))
{
    bool inspectionProof = args is ["--button-semantics", "--inspection-proof"];
    if (args is not ["--button-semantics"] and not ["--button-semantics", "--inspection-proof"])
    {
        Console.Error.WriteLine("Use --button-semantics [--inspection-proof].");
        return 2;
    }
    try
    {
        var sample = new ButtonSemanticsFormSample(inspectionProof);
        Console.WriteLine("Inspect the target, set or clear its semantic name, change its caption, toggle enabled and invoke. Hold Space on the target and press F6 to check held-input refusal.");
        return HostedPlayground.RunManual(sample.Root, _ => sample.Placements, frame: UiFrameMode.GubbDrawn, opened: window =>
        {
            sample.Attach(window);
            window.Closed += (_, _) => sample.Detach();
            IDisposable shortcut = Gubb.Shortcuts.Hotkeys.Register(window, new(Gubb.Shortcuts.Hotkey.F6), () => sample.InvokeTarget());
            window.Closed += (_, _) => shortcut.Dispose();
        });
    }
    catch (Exception exception)
    {
        Console.Error.WriteLine(exception);
        return 1;
    }
}

if (args.Contains("--slider-form", StringComparer.Ordinal))
{
    if (args is not ["--slider-form"])
    {
        Console.Error.WriteLine("Use --slider-form by itself; it cannot be combined with other modes.");
        return 2;
    }
    using var sample = new SliderFormSample();
    Console.WriteLine("Slider: move with Left/Right and use Default 0..100, Narrow range and Equal bounds.");
    return HostedPlayground.RunManual(sample.Root, sample.Layout);
}

if (args.Contains("--progress-bar-form", StringComparer.Ordinal))
{
    if (args is not ["--progress-bar-form"])
    {
        Console.Error.WriteLine("Use --progress-bar-form by itself.");
        return 2;
    }
    using var sample = new ProgressBarFormSample();
    Console.WriteLine("Progress bar: set 0/25/100, clamp below/above range, repeat the current value, toggle enabled appearance and cycle Gubb Light, Gubb Dark, Windows XP Blue and Windows 7. Resize to check the track width.");
    return HostedPlayground.RunManual(sample.Root, sample.Layout);
}

if (args.Contains("--status-bar-form", StringComparer.Ordinal))
{
    if (args is not ["--status-bar-form"])
    {
        Console.Error.WriteLine("Use --status-bar-form by itself.");
        return 2;
    }
    using var sample = new StatusBarFormSample();
    return HostedPlayground.RunAutomatic(sample.Root, title: "Gubb StatusBar", frame: UiFrameMode.GubbDrawn);
}

if (args.Contains("--status-bar-band-form", StringComparer.Ordinal))
{
    if (!StatusBarBandSample.TryParseOptions(args, allowRenderer: true, out bool useGdi,
        out double? minimumWidth, out double? minimumHeight, out bool resizeProofHeadroom))
    {
        Console.Error.WriteLine("Use --status-bar-band-form [--min width|height|both] [--renderer vulkan|gdi] [--resize-proof-headroom].");
        return 2;
    }
    using var sample = new StatusBarBandSample();
    Console.WriteLine("Status bar band: cycle Left, Top, Right and Bottom; detach and restore the same bar, update its text, or switch between C# and compiled instances.");
    return HostedPlayground.RunAutomatic(sample.Root, title: "Gubb StatusBar band",
        width: resizeProofHeadroom ? 1180 : 760, height: 360,
        frame: UiFrameMode.GubbDrawn, opened: window =>
        {
            sample.Attach(window);
        }, useGdi: useGdi, showDiagnostics: showWindowDiagnostics,
        minimumContentWidth: minimumWidth, minimumContentHeight: minimumHeight);
}

if (args.Contains("--responsive-form", StringComparer.Ordinal))
{
    if (!TrySampleRendererArgs(args, "--responsive-form", allowClientFrame: false,
            allowStrictResources: false, out bool useGdi, out _, out _)) return 2;

    try
    {
        var sample = new ResponsiveFormSample();
        Console.WriteLine("Type printable ASCII in the field and click Read. Resize the window to see the field and echo label follow the available content width.");
        return HostedPlayground.RunResponsive(sample.InitialPlacements, sample.Layout, useGdi: useGdi);
    }
    catch (Exception exception)
    {
        Console.Error.WriteLine(exception);
        return 1;
    }
}

if (args.Contains("--geometry-form", StringComparer.Ordinal))
{
    Console.Error.WriteLine("This proof moved; run Gubb.Proofs.Win32 --geometry-form.");
    return 2;
}

if (args.Contains("--hosted-vulkan", StringComparer.Ordinal))
{
    string frameName = args switch
    {
        ["--hosted-vulkan"] or ["--hosted-vulkan", "--frame", "native"] => "native",
        ["--hosted-vulkan", "--frame", "gubb"] => "gubb",
        ["--hosted-vulkan", "--frame", "frameless"] => "frameless",
        _ => string.Empty
    };
    if (frameName.Length == 0)
    {
        Console.Error.WriteLine("Use --hosted-vulkan [--frame native|gubb|frameless] by itself.");
        return 2;
    }

    UiFrameMode frame = frameName switch
    {
        "gubb" => UiFrameMode.GubbDrawn,
        "frameless" => UiFrameMode.Frameless,
        _ => UiFrameMode.Native
    };

    try
    {
        var sample = new HostedVulkanSample();
        Console.WriteLine("Gubb owns the Vulkan frame; the hosted triangle changes pipeline state, then Gubb draws the panel and text. Resize narrowly to clip the triangle; close while animating.");
        Console.WriteLine($"Selected frame mode: {frameName} ({frame}). F12 closes the window.");
        if (frame == UiFrameMode.Frameless)
            Console.WriteLine("Win32 frameless mode has no standard move or resize behaviour.");
        return HostedPlayground.RunHostedVulkan(sample.InitialPlacements, sample.Layout, frameName, frame,
            showWindowDiagnostics);
    }
    catch (Exception exception)
    {
        Console.Error.WriteLine(exception);
        return 1;
    }
}

if (args.Contains("--app-vulkan", StringComparer.Ordinal))
{
    Win32RenderWindowFrame frame;
    bool gubbFrame = false;
    if (args is ["--app-vulkan"])
        frame = Win32RenderWindowFrame.Native;
    else if (args is ["--app-vulkan", "--frame", "native"])
        frame = Win32RenderWindowFrame.Native;
    else if (args is ["--app-vulkan", "--frame", "frameless"])
        frame = Win32RenderWindowFrame.Frameless;
    else if (args is ["--app-vulkan", "--frame", "gubb"])
    {
        frame = Win32RenderWindowFrame.Native;
        gubbFrame = true;
    }
    else
    {
        Console.Error.WriteLine("Use --app-vulkan [--frame native|frameless|gubb] by itself.");
        return 2;
    }

    try
    {
        if (gubbFrame)
            return RunGubbFrameAppVulkan(showWindowDiagnostics);

        Console.WriteLine("Escape closes the window; M toggles maximize and restore.");
        using Win32RenderWindow window = Win32RenderWindow.Create(
            new("Gubb Playground — App-owned Vulkan", 960, 640) { Frame = frame });
        Console.WriteLine($"Win32 frame receipt: requested={frame}; effective={frame}; drawable={window.IsDrawable}; " +
            $"pixels={window.PixelWidth}x{window.PixelHeight}; scale={window.Scale:0.###}.");
        if (showWindowDiagnostics)
        {
            string requestedFrame = args is ["--app-vulkan"] ? "raw-no-argument" : frame.ToString();
            Console.WriteLine($"GUBB_WINDOW_DIAGNOSTICS: theme=not-applicable; requested-frame={requestedFrame}; " +
                $"effective-frame={frame}; host=Win32; control-renderer=none.");
        }
        window.KeyPressed += key =>
        {
            if (key.VirtualKey == 0x1B) window.RequestClose();
            else if (key.VirtualKey == 0x4D && !key.Control && !key.Alt) window.RequestMaximised(!window.IsMaximised);
        };
        using AppVulkanRenderer renderer = AppVulkanRenderer.Create(KhrWin32Surface.ExtensionName,
            (vk, instance) =>
            {
                Win32WindowHandles handles = window.Handles;
                return CreateSurface(vk, instance, handles.Instance, handles.Window);
            });
        var clock = Stopwatch.StartNew();
        long nextFrameAt = 0;
        while (true)
        {
            if (!window.PumpEvents(0)) return 0;
            long now = clock.ElapsedMilliseconds;
            if (window.IsDrawable && now >= nextFrameAt)
            {
                renderer.TryDraw(window.PixelWidth, window.PixelHeight, clock.Elapsed.TotalSeconds);
                nextFrameAt = clock.ElapsedMilliseconds + 16;
                continue;
            }

            int waitMs = window.IsDrawable
                ? (int)Math.Clamp(nextFrameAt - now, 0, 16)
                : 250;
            if (!window.PumpEvents(waitMs)) return 0;
        }
    }
    catch (Exception exception)
    {
        Console.Error.WriteLine(exception);
        return 1;
    }
}

if (args.Contains("--textbox", StringComparer.Ordinal))
{
    if (!TrySampleRendererArgs(args, "--textbox", allowClientFrame: true,
            allowStrictResources: false, out bool useGdi, out bool clientFrame, out _)) return 2;

    try
    {
        var textBoxSample = new TextBoxSample();
        Console.WriteLine("Click the field and type printable ASCII; use Backspace to edit at the end. Click Read to copy its current Text into the label. No held-key repeat or IME/Compose is supported.");
        return HostedPlayground.RunFlat(textBoxSample.Placements, useGdi: useGdi, clientFrame: clientFrame);
    }
    catch (Exception exception)
    {
        Console.Error.WriteLine(exception);
        return 1;
    }
}

if (args.Contains("--client-frame", StringComparer.Ordinal))
{
    if (args is not ["--client-frame"] and not ["--client-frame", "--renderer", "vulkan"] and
        not ["--client-frame", "--renderer", "gdi"])
    {
        Console.Error.WriteLine("Use --client-frame [--renderer vulkan|gdi].");
        return 2;
    }

    try
    {
        var framedSample = new ThreeControlSample();
        bool useGdi = args is ["--client-frame", "--renderer", "gdi"];
        Console.WriteLine("Gubb client frame: drag the title bar, resize from any edge, or use the caption buttons.");
        return HostedPlayground.RunFlat(framedSample.Placements, useGdi: useGdi, clientFrame: true);
    }
    catch (Exception exception)
    {
        Console.Error.WriteLine(exception);
        return 1;
    }
}

if (args is not ([] or ["--renderer", "vulkan"] or ["--renderer", "gdi"]))
{
    Console.Error.WriteLine("Unexpected arguments. Use --help for usage.");
    return 2;
}

try
{
    var sample = new ThreeControlSample();
    Console.WriteLine("Click the button or focus it with Tab and press Space to toggle the label and rectangle; activate again to reset.");
    return HostedPlayground.RunFlat(sample.Placements, useGdi: args is ["--renderer", "gdi"]);
}
catch (Exception exception)
{
    Console.Error.WriteLine(exception);
    return 1;
}

static unsafe SurfaceKHR CreateSurface(Vk vk, Instance instance, nint windowInstance, nint hwnd)
{
    if (!vk.TryGetInstanceExtension(instance, out KhrWin32Surface extension))
        throw new InvalidOperationException("VK_KHR_win32_surface was not loaded.");
    using (extension)
    {
        var info = new Win32SurfaceCreateInfoKHR
        {
            SType = StructureType.Win32SurfaceCreateInfoKhr,
            Hinstance = windowInstance,
            Hwnd = hwnd
        };
        Result result = extension.CreateWin32Surface(instance, in info, null, out SurfaceKHR surface);
        if (result != Result.Success)
            throw new InvalidOperationException($"vkCreateWin32SurfaceKHR failed: {result}.");
        return surface;
    }
}

static int RunGubbFrameAppVulkan(bool showWindowDiagnostics)
{
    Win32GameWindow window = Win32GameWindow.Create("Gubb Playground — App Vulkan Gubb frame", 960, 640);
    AppVulkanRenderer? renderer = null;
    bool keepWindowAlive = false;
    try
    {
        GameWindowFrame? initialFrame = window.ReadFrame();
        Console.WriteLine(initialFrame is { } initial
            ? $"Win32 Gubb frame receipt: requested=GubbDrawn; effective=GubbDrawn; drawable={window.IsDrawable}; "
                + $"pixels={initial.SurfaceExtent.Width}x{initial.SurfaceExtent.Height}; scale={initial.Scale:0.###}; "
                + $"content=({initial.ContentPixelBounds.X},{initial.ContentPixelBounds.Y}) "
                + $"{initial.ContentPixelBounds.Width}x{initial.ContentPixelBounds.Height}."
            : "Win32 Gubb frame receipt: requested=GubbDrawn; effective=GubbDrawn; drawable=false.");
        if (showWindowDiagnostics)
            Console.WriteLine("GUBB_WINDOW_DIAGNOSTICS: theme=not-applicable; requested-frame=GubbDrawn; " +
                "effective-frame=GubbDrawn; host=Win32; control-renderer=none.");
        Console.WriteLine("Escape closes the window; M toggles maximise and restore.");
        keepWindowAlive = true;
        renderer = AppVulkanRenderer.Create(KhrWin32Surface.ExtensionName,
            (vk, instance) => CreateSurface(vk, instance, window.HInstance, window.Hwnd), drawGubbFrame: true);
        keepWindowAlive = false;
        var clock = Stopwatch.StartNew();
        long nextFrameAt = 0;
        long lastGeometryRevision = initialFrame?.GeometryRevision ?? -1;
        bool closeRequested = false;
        while (!closeRequested && !window.CloseRequested)
        {
            if (!window.PumpEvents()) break;
            while (window.TryReadKeyPress(out Win32KeyPress key))
            {
                if (key.VirtualKey == 0x1B) closeRequested = true;
                else if (key.VirtualKey == 0x4D && !key.Control && !key.Alt)
                    window.RequestMaximised(!window.IsMaximised);
            }
            if (closeRequested || window.CloseRequested) break;

            long now = clock.ElapsedMilliseconds;
            GameWindowFrame? currentFrame = window.ReadFrame();
            if (window.IsDrawable && currentFrame is { } frame && now >= nextFrameAt)
            {
                if (frame.GeometryRevision != lastGeometryRevision)
                {
                    lastGeometryRevision = frame.GeometryRevision;
                    Console.WriteLine($"Win32 Gubb frame resize receipt: pixels={frame.SurfaceExtent.Width}x{frame.SurfaceExtent.Height}; "
                        + $"scale={frame.Scale:0.###}; content=({frame.ContentPixelBounds.X},{frame.ContentPixelBounds.Y}) "
                        + $"{frame.ContentPixelBounds.Width}x{frame.ContentPixelBounds.Height}.");
                }
                renderer.TryDraw(frame, clock.Elapsed.TotalSeconds);
                nextFrameAt = clock.ElapsedMilliseconds + 16;
                continue;
            }
            int waitMs = window.IsDrawable ? (int)Math.Clamp(nextFrameAt - now, 1, 16) : 250;
            Thread.Sleep(waitMs);
        }
        return 0;
    }
    catch (Exception exception)
    {
        Console.Error.WriteLine(exception);
        return 1;
    }
    finally
    {
        if (renderer is not null)
        {
            try { renderer.Dispose(); }
            catch
            {
                keepWindowAlive = true;
                throw;
            }
        }
        if (!keepWindowAlive)
            window.Dispose();
    }
}
