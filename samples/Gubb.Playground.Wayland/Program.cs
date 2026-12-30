using Gubb.Platform.Wayland;
using Gubb.Playground;
using Gubb.Playground.Shared;
using Gubb.Hosting;
using Gubb.Hosting.Wayland;
using Gubb.Hosting.Vulkan;
using Gubb.Styling;
using Gubb.Themes;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;
using System.Diagnostics;
using System.Runtime.InteropServices;

bool showWindowDiagnostics = string.Equals(Environment.GetEnvironmentVariable("GUBB_WINDOW_DIAGNOSTICS"), "1", StringComparison.Ordinal);

int? galleryResult = PlaygroundSample.SelectGallery(args, "Wayland", out string[] selectedArgs);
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
    return WaylandHostedProgram.RunAutomatic("Gubb technical table", sample.Root, width: 900, height: 760,
        frame: UiFrameMode.GubbDrawn);
}

if (args.Contains("--vulkan-child", StringComparer.Ordinal))
{
    Console.Error.WriteLine("This proof moved; run Gubb.Proofs.Wayland --vulkan-child.");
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
        Console.WriteLine($"Gubb owns the Vulkan frame; the hosted triangle changes pipeline state, then Gubb draws the panel and text. Requested frame: {frameName}. Resize narrowly to clip the triangle; F12 closes while animating. GUBB_FRAME_PROOF=1 enables the ordinary Wayland-host receipt for effective decoration.");
        return WaylandHostedProgram.RunPlacements($"Gubb Hosted Vulkan (requested frame: {frameName})",
            sample.InitialPlacements, sample.Layout, frame: frame, opened: window =>
            {
                IDisposable closeShortcut = Gubb.Shortcuts.Hotkeys.Register(window,
                    new(Gubb.Shortcuts.Hotkey.F12), window.RequestClose);
                window.Closed += (_, _) => closeShortcut.Dispose();
            }, showDiagnostics: showWindowDiagnostics);
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error);
        return 1;
    }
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
            ? $"Vulkan canvas clipped-start proof: requested frame={frameName}; the attached canvas starts beyond the viewport clip with nonzero bounds. Click Reveal to move it into view, then Shift to move the triangle viewport; ordinary controls share the Vulkan window and canvas surface. F12 closes."
            : $"Vulkan canvas: requested frame={frameName}; ordinary controls share the Vulkan window and canvas surface. F12 closes.");
        int result = WaylandHostedProgram.RunManual("Gubb Playground — Vulkan canvas", sample.Root, sample.Layout, frame: frame, opened: window =>
        {
            IDisposable closeShortcut = Gubb.Shortcuts.Hotkeys.Register(window, new(Gubb.Shortcuts.Hotkey.F12), window.RequestClose);
            window.Closed += (_, _) => closeShortcut.Dispose();
        }, showDiagnostics: showWindowDiagnostics);
        proofEvents?.Drain();
        return result;
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error);
        proofEvents?.Drain();
        return 1;
    }
}

if (args.Contains("--rounded-renderer-proof", StringComparer.Ordinal))
{
    if (args is not ["--rounded-renderer-proof", "--renderer", "software" or "opengl" or "vulkan"])
    {
        Console.Error.WriteLine("Use --rounded-renderer-proof --renderer software|opengl|vulkan.");
        return 2;
    }

    var sample = new RoundedRendererProofSample();
    return WaylandHostedProgram.RunAutomatic("Gubb rounded renderer proof", sample.Root,
        width: 760, height: 540, frame: UiFrameMode.Frameless,
        renderer: args[2] switch
        {
            "software" => Renderer.Software,
            "opengl" => Renderer.OpenGL,
            _ => Renderer.Vulkan
        });
}

if (args.Contains("--app-vulkan", StringComparer.Ordinal))
{
    if (args is ["--app-vulkan"])
        return RunBareAppVulkan(showWindowDiagnostics);
    if (args is ["--app-vulkan", "--frame", "native"])
    {
        using var proofEvents = new PlaygroundProofEventListener();
        int result = RunGameAppVulkan(WaylandGameWindowFrameMode.Native, showWindowDiagnostics, proofEvents);
        proofEvents?.Drain();
        return result;
    }
    if (args is ["--app-vulkan", "--frame", "gubb"])
    {
        using var proofEvents = new PlaygroundProofEventListener();
        int result = RunGameAppVulkan(WaylandGameWindowFrameMode.GubbDrawn, showWindowDiagnostics, proofEvents);
        proofEvents?.Drain();
        return result;
    }
    if (args is ["--app-vulkan", "--frame", "frameless"])
    {
        using var proofEvents = new PlaygroundProofEventListener();
        int result = RunGameAppVulkan(WaylandGameWindowFrameMode.Frameless, showWindowDiagnostics, proofEvents);
        proofEvents?.Drain();
        return result;
    }

    Console.Error.WriteLine("Use --app-vulkan by itself or --app-vulkan --frame native|gubb|frameless.");
    return 2;
}

if (args.Length == 1 && args[0] == "--help")
{
    PlaygroundSample.WriteHelp("Wayland");
    Console.WriteLine("Gubb.Playground.Wayland default: combined two-window acceptance scene; checklist in window A.");
    Console.WriteLine("Technical table samples: --technical-table fixed|auto|reference.");
    Console.WriteLine("Bare --app-vulkan uses a plain Wayland toplevel. Escape closes and M toggles maximised.");
    Console.WriteLine("Current Wayland text-entry scope: ordinary TextBox/TextEditor input repeats printable input, Backspace/Delete and existing cursor movement when the seat provides v4 repeat timing; older seats deliver one action per press. Source/build coverage only; IME/Compose and international text are not verified.");
    Console.WriteLine("--client-frame requests the Gubb frame even when server decorations are available.");
    Console.WriteLine("WAYLAND_DISPLAY and XDG_RUNTIME_DIR follow libwayland-client defaults.");
    return 0;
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
    return WaylandHostedProgram.RunManual("Gubb Clipboard Proof", sample.Root, _ => sample.Placements, opened: window =>
    {
        sample.Bind(window);
        if (shortcutProof && !seedShortcutSentinel) sample.BeginShortcutProof();
    });
}
if (args.Contains("--frame-proof", StringComparer.Ordinal))
{
    Console.Error.WriteLine("This proof moved; run Gubb.Proofs.Wayland --frame-proof [--client-frame].");
    return 2;
}
if (args.Contains("--rich-text-view-form", StringComparer.Ordinal))
{
    if (args is not ["--rich-text-view-form"])
    {
        Console.Error.WriteLine("Use --rich-text-view-form by itself; it cannot be combined with other modes.");
        return 2;
    }
    var sample = new RichTextViewFormSample();
    return WaylandHostedProgram.RunAutomatic("Gubb RichTextView", sample.Root);
}
if (args.Contains("--rich-text-editor-form", StringComparer.Ordinal))
{
    if (args is not ["--rich-text-editor-form"])
    {
        Console.Error.WriteLine("Use --rich-text-editor-form by itself.");
        return 2;
    }
    var sample = new RichTextEditorFormSample();
    return WaylandHostedProgram.RunAutomatic("Gubb Rich text editor", sample.Root, opened: sample.AttachWindow);
}
if (args.Contains("--combined-themes", StringComparer.Ordinal))
{
    bool messageBoxProof = args is ["--combined-themes", "--message-box-test-proof"];
    bool captionThemeSwitchProof = args is ["--combined-themes", "--caption-theme-switch-test-proof"];
    if (args is not ["--combined-themes"] && !messageBoxProof && !captionThemeSwitchProof)
    {
        Console.Error.WriteLine("Use --combined-themes [--message-box-test-proof|--caption-theme-switch-test-proof].");
        return 2;
    }
    try
    {
        var sample = new CombinedThemesFormSample(includeMessageBoxTestAction: messageBoxProof,
            captionThemeSwitchTestProof: captionThemeSwitchProof);
        Console.WriteLine($"Control Gallery: a control tree with a themed preview and dropdown. It starts with {sample.CurrentThemeName}; the selected theme applies to the Gallery window.");
        WaylandHostedProgram.RunCombinedThemes(sample, captionThemeSwitchProof);
        return 0;
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error);
        return 1;
    }
}
if (args.Contains("--popup-controls", StringComparer.Ordinal))
{
    bool heldKeyProof = args is ["--popup-controls", "--held-key-proof"];
    bool shortInitial = args is ["--popup-controls", "--short-initial"];
    if (args is not ["--popup-controls"] && !heldKeyProof && !shortInitial)
    {
        Console.Error.WriteLine("Use --popup-controls by itself, or add --held-key-proof or --short-initial for their focused journeys.");
        return 2;
    }
    var sample = new PopupControlsSample(heldKeyProof);
    return WaylandHostedProgram.RunAutomatic("Gubb popup controls", sample.Root, width: 800, height: shortInitial ? 660 : 760,
        frame: UiFrameMode.GubbDrawn, opened: sample.Attach, connectTesting: false);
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
        WaylandHostedProgram.RunOwnedDialog(sample);
        return 0;
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error);
        return 1;
    }
}

if (args.Contains("--tool-window", StringComparer.Ordinal))
{
    bool captionTestProof = false;
    bool rendererSpecified = false;
    bool themeSpecified = false;
    StyleSheet? theme = null;
    string themeName = "default";
    string? argumentError = args[0] == "--tool-window" ? null : "Use --tool-window with optional caption-test proof selectors.";
    for (int index = 1; argumentError is null && index < args.Length; index++)
    {
        switch (args[index])
        {
            case "--renderer" when !rendererSpecified:
                rendererSpecified = true;
                if (++index >= args.Length || args[index] != "vulkan")
                    argumentError = "Wayland tool windows support only the Vulkan renderer.";
                break;
            case "--renderer":
                argumentError = "--renderer may be specified once.";
                break;
            case "--caption-test-proof" when !captionTestProof:
                captionTestProof = true;
                break;
            case "--caption-test-proof":
                argumentError = "--caption-test-proof may be specified once.";
                break;
            case "--theme" when !themeSpecified:
                themeSpecified = true;
                if (++index >= args.Length)
                {
                    argumentError = "--theme requires windows7 or xp-blue.";
                    break;
                }
                theme = args[index] switch
                {
                    "windows7" => SuppliedThemes.Windows7,
                    "xp-blue" => SuppliedThemes.WindowsXpBlue,
                    _ => null
                };
                if (theme is null) argumentError = "Choose --theme windows7 or --theme xp-blue.";
                else themeName = args[index] == "windows7" ? "Windows 7" : "Windows XP Blue";
                break;
            case "--theme":
                argumentError = "--theme may be specified once.";
                break;
            default:
                argumentError = $"Unexpected option: {args[index]}.";
                break;
        }
    }
    if (argumentError is null && themeSpecified && !captionTestProof)
        argumentError = "--theme requires --caption-test-proof.";
    if (argumentError is not null)
    {
        Console.Error.WriteLine($"{argumentError} Usage: --tool-window [--renderer vulkan] [--caption-test-proof [--theme windows7|xp-blue]].");
        return 2;
    }
    try
    {
        var sample = new OwnedToolWindowSample();
        Console.WriteLine(captionTestProof
            ? $"Owned tool-window caption proof: observe the compact Vulkan palette with {themeName} styling and close it through its caption."
            : "Owned tool window: open the compact palette, focus its button, and continue using the owner.");
        return WaylandHostedProgram.RunOwnedToolWindow(sample, captionTestProof, theme);
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error);
        return 1;
    }
}
if (args.Contains("--image-form", StringComparer.Ordinal))
{
    bool strictResources = args.Contains("--strict-resources", StringComparer.Ordinal);
    bool gubbFrame = args.Contains("--frame", StringComparer.Ordinal);
    bool validArguments = args is ["--image-form"] or ["--image-form", "--strict-resources"] or
        ["--image-form", "--frame", "gubb"] or
        ["--image-form", "--strict-resources", "--frame", "gubb"] or
        ["--image-form", "--frame", "gubb", "--strict-resources"];
    if (!validArguments)
    {
        Console.Error.WriteLine("Use --image-form [--strict-resources] [--frame gubb].");
        return 2;
    }
    try
    {
        if (strictResources) VerifiedSampleResource.Preflight();
        var sample = new RasterImageSample();
        Console.WriteLine("Raster image form: cycle source A, B and none, or cycle contain, cover and fill. Resize to inspect centred fit and clipping.");
        WaylandHostedProgram.RunManual("Gubb Playground", sample.Root, sample.Layout,
            frame: gubbFrame ? UiFrameMode.GubbDrawn : UiFrameMode.Native);
        return 0;
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error);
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
        WaylandHostedProgram.RunTwoManual("Gubb Playground — A",
            WaylandHostedProgram.RootFor(first.InitialPlacements), first.Layout,
            "Gubb Playground — B", WaylandHostedProgram.RootFor(second.InitialPlacements), second.Layout,
            (windowA, _) => BackgroundResultSample.Start(windowA.Posts.TryPost, first.Echo));
        return 0;
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error);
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
        WaylandHostedProgram.RunTwoManual("Gubb Playground — A",
            WaylandHostedProgram.RootFor(first.InitialPlacements), first.Layout,
            "Gubb Playground — B", WaylandHostedProgram.RootFor(second.InitialPlacements), second.Layout,
            (windowA, _) => first.AttachPosts(windowA.Posts.TryPost));
        return 0;
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error);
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
        WaylandHostedProgram.RunTwoManual("Gubb Playground — A",
            WaylandHostedProgram.RootFor(first.InitialPlacements), first.Layout,
            "Gubb Playground — B", WaylandHostedProgram.RootFor(second.InitialPlacements), second.Layout);
        return 0;
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error);
        return 1;
    }
}
if (args is ["--controls-visuals"])
{
    using var sample = new ControlsVisualsSample();
    return WaylandHostedProgram.RunAutomatic("Gubb Calendar and ToolBar visual proof", sample.Root,
        width: 800, height: 640, frame: UiFrameMode.GubbDrawn);
}
if (args.Contains("--html-form", StringComparer.Ordinal))
{
    bool datePickerProof = false;
    bool strictResources = false;
    string? fileDropWitnessPath = null;
    bool validArguments = args.Length > 0 && args[0] == "--html-form";
    for (int index = 1; validArguments && index < args.Length; index++)
    {
        switch (args[index])
        {
            case "--strict-resources" when !strictResources:
                strictResources = true;
                break;
            case "--date-picker-proof" when !datePickerProof:
                datePickerProof = true;
                break;
            case "--wayland-file-drop-witness" when fileDropWitnessPath is null && index + 1 < args.Length:
                fileDropWitnessPath = args[++index];
                validArguments = Path.IsPathFullyQualified(fileDropWitnessPath);
                break;
            default:
                validArguments = false;
                break;
        }
    }
    if (!validArguments)
    {
        Console.Error.WriteLine("Use --html-form [--strict-resources] [--date-picker-proof] [--wayland-file-drop-witness <absolute-receipt-path>].");
        return 2;
    }
    try
    {
        if (strictResources) VerifiedSampleResource.Preflight();
        if (fileDropWitnessPath is not null)
        {
            WaylandFileDropWitness.Configure(fileDropWitnessPath);
            Console.WriteLine($"Wayland file-drop witness receipt: {Path.GetFullPath(fileDropWitnessPath)}; received paths are recorded there only.");
        }
        using var sample = new HtmlFormSample(datePickerProof);
        if (datePickerProof) Console.WriteLine("Date fixture IDs: calendar-date-picker-proof, date-picker-proof; readouts: calendar-date-picker-current/event and date-picker-current/event.");
        WaylandHostedProgram.RunAutomatic("Gubb Playground", sample.Root, opened: window => sample.AttachDragDrop(window.DragDrop));
        return 0;
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error.Message);
        return 1;
    }
}
if (args.Contains("--textarea", StringComparer.Ordinal))
{
    if (args is not ["--textarea"])
    {
        Console.Error.WriteLine("Use --textarea by itself; it cannot be combined with other modes.");
        return 2;
    }
    try
    {
        using var sample = new TextAreaFormSample();
        Console.WriteLine("Textarea form: edit the working notes and click Read; the archived note and record ID are read-only.");
        WaylandHostedProgram.RunAutomatic("Gubb Playground", sample.Root, height: 560);
        return 0;
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error);
        return 1;
    }
}

if (args.Contains("--css-transitions-form", StringComparer.Ordinal))
{
    if (args is not ["--css-transitions-form"])
    {
        Console.Error.WriteLine("Use --css-transitions-form by itself on Wayland.");
        return 2;
    }
    try
    {
        using var sample = new CssTransitionsFormSample();
        Console.WriteLine("CSS transitions: use the Play/Reset save-status button to start and remove a finite background animation.");
        WaylandHostedProgram.RunAutomatic("Gubb CSS transitions", sample.Root);
        return 0;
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
        ["--css-blur-form", "--renderer", "software" or "opengl" or "vulkan"]))
    {
        Console.Error.WriteLine("Use --css-blur-form [--renderer software|opengl|vulkan] on Wayland.");
        return 2;
    }
    Renderer? renderer = args.Length == 1 ? null : args[2] switch
    {
        "software" => Renderer.Software,
        "opengl" => Renderer.OpenGL,
        _ => Renderer.Vulkan
    };
    try
    {
        using var sample = new CssBlurFormSample();
        Console.WriteLine("CSS blur: compare control blur, backdrop blur and the direct no-blur state.");
        WaylandHostedProgram.RunAutomatic("Gubb CSS blur", sample.Root, renderer: renderer);
        return 0;
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error);
        return 1;
    }
}

if (args.Contains("--block-form", StringComparer.Ordinal))
{
    int outlineResizeCount = args.Count(argument => argument == "--outline-resize");
    bool outlineResize = outlineResizeCount == 1;
    string[] blockArgs = args.Where(argument => argument != "--outline-resize").ToArray();
    string frameName = outlineResizeCount > 1 ? string.Empty : blockArgs switch
    {
        ["--block-form"] or ["--block-form", "--frame", "native"] => "native",
        ["--block-form", "--frame", "gubb"] => "gubb",
        ["--block-form", "--frame", "frameless"] => "frameless",
        _ => string.Empty
    };
    if (frameName.Length == 0)
    {
        Console.Error.WriteLine("Use --block-form [--frame native|gubb|frameless] [--outline-resize].");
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
        UiRendering rendering = VulkanHosting.CreateRendering();
        using UiContext context = WaylandHosting.CreateContext(rendering, new UiContextOptions());
        UiWindow window = context.OpenWindow(UiContent.Automatic(sample.Root),
            new UiWindowOptions($"Gubb Playground — requested frame: {frameName}", 800, 500, Frame: frame)
            { ShowDiagnostics = showWindowDiagnostics, UseOutlineResize = outlineResize });
        using IDisposable? testing = GubbTestHost.ConnectIfRequested(window);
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
        _ = Task.Run(() => posts.TryPost(() => window.Title = $"Gubb Playground — posted update — requested frame: {frameName}"));
        Console.WriteLine($"Requested frame mode: {frameName}. Effective decoration is compositor-controlled; GUBB_FRAME_PROOF=1 enables the committed-configure receipt, which does not prove the compositor's effective choice.");
        Console.WriteLine("F12 closes the window. Resize, edit the field, change spacing, and detach or restore the field row.");
        Console.WriteLine("The title update is posted from a worker through the public window handle.");
        context.Run();
        return 0;
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error);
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
        WaylandHostedProgram.RunAutomatic("Gubb Scroll Viewport", sample.Root, frame: UiFrameMode.GubbDrawn);
        return 0;
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error);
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
        WaylandHostedProgram.RunAutomatic("Gubb ComboBox Picker", sample.Root, frame: UiFrameMode.GubbDrawn,
            opened: window =>
            {
                window.Closed += (_, _) =>
                {
                    sample.Dispose();
                };
            });
        return 0;
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error);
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
        WaylandHostedProgram.RunAutomatic("Gubb ListBox", sample.Root, frame: UiFrameMode.GubbDrawn,
            opened: window =>
            {
                IDisposable shortcut = sample.AttachWindow(window);
                window.Closed += (_, _) => shortcut.Dispose();
            });
        return 0;
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error);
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
        WaylandHostedProgram.RunAutomatic("Gubb ListView", sample.Root, frame: UiFrameMode.GubbDrawn);
        return 0;
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error);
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
        WaylandHostedProgram.RunAutomatic("Gubb DataGrid", sample.Root, frame: UiFrameMode.GubbDrawn,
            opened: sample.AttachWindow, connectTesting: false);
        return 0;
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error);
        return 1;
    }
}
if (args.Contains("--binary-form", StringComparer.Ordinal))
{
    if (args is not ["--binary-form"])
    {
        Console.Error.WriteLine("Use --binary-form by itself; it cannot be combined with other modes.");
        return 2;
    }
    try
    {
        using var sample = new BinaryFormSample();
        WaylandHostedProgram.RunManual("Gubb Playground", sample.Root, sample.Layout);
        return 0;
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error);
        return 1;
    }
}
if (args.Contains("--binding-form", StringComparer.Ordinal))
{
    if (args is not ["--binding-form"])
    {
        Console.Error.WriteLine("Use --binding-form by itself; it cannot be combined with other modes.");
        return 2;
    }
    try
    {
        var sample = new OneWayBindingSample();
        WaylandHostedProgram.RunManual("Gubb Playground", sample.Root, sample.Layout, frame: UiFrameMode.GubbDrawn,
            opened: window => window.Closing += (_, _) => sample.BindingLifetime.Dispose(), afterRun: sample.ReportAfterRun);
        return 0;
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
        Console.Error.WriteLine("Use --notify-form [--test-proof]; it cannot be combined with other modes.");
        return 2;
    }
    try
    {
        var sample = new GeneratedNotificationSample(testProof);
        Console.WriteLine("Generated notifications: change FirstName/LastName, assign an equal value, set FirstName null, or trigger one nested unrelated change. See PropertyChanged trace below.");
        WaylandHostedProgram.RunManual("Gubb Playground", sample.Root, sample.Layout, frame: UiFrameMode.GubbDrawn,
            opened: window => window.Closing += (_, _) => sample.BindingLifetime.Dispose());
        return 0;
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error);
        return 1;
    }
}

if (args.Contains("--quote-form", StringComparer.Ordinal))
{
    bool tooltipTestProof = args is ["--quote-form", "--tooltip-test-proof"];
    if (args is not ["--quote-form"] and not ["--quote-form", "--tooltip-test-proof"])
    {
        Console.Error.WriteLine("Use --quote-form [--tooltip-test-proof].");
        return 2;
    }
    try
    {
        using var sample = new QuoteCalculatorSample();
        IDisposable? toolTip = null, testing = null, proof = null;
        Exception? failure = null;
        void RetireQuoteTesting()
        {
            Exception? cleanup = null;
            IDisposable? activeProof = proof;
            proof = null;
            if (activeProof is not null)
            {
                toolTip = null;
                testing = null;
                try { activeProof.Dispose(); } catch (Exception error) { cleanup = error; }
            }
            else
            {
                IDisposable? activeToolTip = toolTip;
                toolTip = null;
                try { activeToolTip?.Dispose(); } catch (Exception error) { cleanup = error; }
                IDisposable? activeTesting = testing;
                testing = null;
                try { activeTesting?.Dispose(); }
                catch (Exception error) { cleanup = cleanup is null ? error : new AggregateException(cleanup, error); }
            }
            if (cleanup is not null) throw cleanup;
        }

        try
        {
            WaylandHostedProgram.RunAutomatic("Gubb Playground", sample.Root, width: 800, height: 640, frame: UiFrameMode.GubbDrawn,
                opened: window =>
                {
                    toolTip = window.RegisterToolTip(sample.ChangeInactiveButton, "Increase the other preset's quantity; this preview stays unchanged.");
                    window.Closing += (_, _) => sample.DisconnectBindings();
                    testing = GubbTestHost.ConnectIfRequested(window);
                    if (tooltipTestProof && testing is not null)
                    {
                        GubbTestHost.EnableToolTipTesting(testing, sample.ChangeInactiveButton);
                        IDisposable activeProof = sample.StartToolTipTestProof(window, toolTip, testing);
                        proof = activeProof;
                        toolTip = null;
                        testing = null;
                    }
                    window.Closed += (_, _) => RetireQuoteTesting();
                }, connectTesting: false);
            sample.ReportAfterRun();
        }
        catch (Exception error) { failure = error; }
        try { RetireQuoteTesting(); }
        catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        return 0;
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error);
        return 1;
    }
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
        return WaylandHostedProgram.RunAutomatic("Gubb embedded file browser", sample.Root, width: 1000, height: 640,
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
    bool testProof = args is ["--time-picker-form", "--test-proof"];
    if (!testProof && args is not ["--time-picker-form"])
    {
        Console.Error.WriteLine("Use --time-picker-form [--test-proof].");
        return 2;
    }
    try
    {
        var sample = new TimePickerFormSample(testProof);
        WaylandHostedProgram.RunAutomatic("Gubb Playground", sample.Root, width: 800, height: 300, frame: UiFrameMode.GubbDrawn);
        return 0;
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
        WaylandHostedProgram.RunManual("Gubb Playground", sample.Root, sample.Layout, frame: UiFrameMode.GubbDrawn,
            opened: window => { IDisposable shortcut = Gubb.Shortcuts.Hotkeys.Register(window, new(Gubb.Shortcuts.Hotkey.F6), sample.SelectNextTheme); window.Closed += (_, _) => shortcut.Dispose(); });
        return 0;
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error);
        return 1;
    }
}

if (args.Contains("--text-editor-themes", StringComparer.Ordinal))
{
    bool csharpStartupProof = args is ["--text-editor-themes", "--csharp-startup-proof", "light"] or
        ["--text-editor-themes", "--csharp-startup-proof", "dark"] or
        ["--text-editor-themes", "--csharp-startup-proof", "light", "--renderer", "vulkan"] or
        ["--text-editor-themes", "--csharp-startup-proof", "dark", "--renderer", "vulkan"];
    bool verticalScrollBarProof = args is ["--text-editor-themes", "--vertical-scrollbar-proof"] or
        ["--text-editor-themes", "--vertical-scrollbar-proof", "--renderer", "software" or "opengl" or "vulkan"];
    bool sharedPickerProof = args is ["--text-editor-themes", "--shared-picker-proof"] or
        ["--text-editor-themes", "--shared-picker-proof", "--shared-picker-start-folder", _];
    string? startFolder = null;
    if (args is ["--text-editor-themes", "--shared-picker-proof", "--shared-picker-start-folder", var selectedFolder])
    {
        if (!Path.IsPathFullyQualified(selectedFolder) || !Directory.Exists(selectedFolder))
        {
            Console.Error.WriteLine("--shared-picker-start-folder requires an existing absolute directory.");
            return 2;
        }
        startFolder = Path.GetFullPath(selectedFolder);
    }
    if (!csharpStartupProof && !verticalScrollBarProof && !sharedPickerProof && args is not ["--text-editor-themes"])
    {
        Console.Error.WriteLine("Use --text-editor-themes [--csharp-startup-proof light|dark [--renderer vulkan] | --vertical-scrollbar-proof [--renderer software|opengl|vulkan] | --shared-picker-proof [--shared-picker-start-folder <absolute-directory>]].");
        return 2;
    }
    try
    {
        Gubb.Controls.TextEditorHighlightingPalette? startupPalette = null;
        if (csharpStartupProof)
        {
            startupPalette = args[2] == "light"
                ? Gubb.Controls.TextEditorHighlightingPalette.Light
                : Gubb.Controls.TextEditorHighlightingPalette.Dark;
        }
        var sample = new TextEditorThemesFormSample(verticalScrollBarProof, sharedPickerProof, startFolder, startupPalette);
        Renderer? renderer = verticalScrollBarProof && args.Length == 4 ? args[3] switch
        {
            "software" => Renderer.Software,
            "opengl" => Renderer.OpenGL,
            "vulkan" => Renderer.Vulkan,
            _ => null
        } : null;
        Console.WriteLine(csharpStartupProof
            ? $"C# startup proof: assigned {args[2]} highlighting before first layout; compare the startup readout and token colours."
            : "F6 or the button cycles Gubb Light, Gubb Dark, Custom editor, Windows XP Blue and Windows 7. Try blocking error, nonblocking and multi-action confirmation prompts while editing. F8 posts a nonblocking confirmation and Shift+F8 posts a blocking confirmation. Blocking prompts use Tab/Shift+Tab, Enter and Escape, and scroll when needed. Select text; try Ctrl+arrow navigation and deletion, Ctrl+Home/End, PageUp/PageDown, Enter, clipboard shortcuts and wheel scrolling. Disable the editor, set and clear local colours, and close. The TextEditor route covers Western/Latin text with printable ASCII keyboard entry. Wayland keyboard, clipboard and editor-scroll routes have source/build coverage only; runtime acceptance is pending.");
        WaylandHostedProgram.RunAutomatic("Gubb Playground", sample.Root, frame: UiFrameMode.GubbDrawn,
            renderer: renderer,
            opened: window =>
            {
                sample.AttachWindow(window);
                IDisposable shortcut = Gubb.Shortcuts.Hotkeys.Register(window, new(Gubb.Shortcuts.Hotkey.F6), sample.SelectNextTheme);
                window.Closed += (_, _) => shortcut.Dispose();
            });
        return 0;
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
        WaylandHostedProgram.RunAutomatic("Gubb Playground", sample.Root, frame: UiFrameMode.GubbDrawn,
            opened: window => { IDisposable shortcut = Gubb.Shortcuts.Hotkeys.Register(window, new(Gubb.Shortcuts.Hotkey.F6), sample.SelectNextTheme); window.Closed += (_, _) => shortcut.Dispose(); });
        return 0;
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error);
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
        WaylandHostedProgram.RunManual("Gubb Playground", sample.Root, sample.Layout);
        return 0;
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error);
        return 1;
    }
}

if (args.Contains("--button-semantics", StringComparer.Ordinal))
{
    bool postedWorkProof = args is ["--button-semantics", "--posted-work-proof"];
    bool inspectionProof = args is ["--button-semantics", "--inspection-proof"];
    bool windowProof = args is ["--button-semantics", "--window-proof"];
    if (args is not ["--button-semantics"] && !postedWorkProof && !inspectionProof && !windowProof)
    {
        Console.Error.WriteLine("Use --button-semantics [--posted-work-proof|--inspection-proof|--window-proof].");
        return 2;
    }
    try
    {
        if (postedWorkProof) return WaylandHostedProgram.RunPostedWorkInputProof();

        var sample = new ButtonSemanticsFormSample(inspectionProof);
        Console.WriteLine(windowProof
            ? "F6 requests close. The first close is cancelled. F8 opens a blocking message window."
            : "Inspect the target, set or clear its semantic name, change its caption, toggle enabled and invoke. Hold Space on the target and press F6 to check held-input refusal.");
        WaylandHostedProgram.RunManual("Gubb Button Semantics", sample.Root, _ => sample.Placements, frame: UiFrameMode.GubbDrawn, opened: window =>
        {
            sample.Attach(window);
            window.Closed += (_, _) => sample.Detach();
            if (windowProof)
            {
                window.CloseRequested += sample.CancelFirstClose;
                IDisposable close = Gubb.Shortcuts.Hotkeys.Register(window, new(Gubb.Shortcuts.Hotkey.F6), window.RequestClose);
                IDisposable message = Gubb.Shortcuts.Hotkeys.Register(window, new(Gubb.Shortcuts.Hotkey.F8),
                    () => window.TryShowMessageDialog("Check focus", "Close this message to return to the button."));
                window.Closed += (_, _) =>
                {
                    close.Dispose();
                    message.Dispose();
                };
                return;
            }
            IDisposable shortcut = Gubb.Shortcuts.Hotkeys.Register(window, new(Gubb.Shortcuts.Hotkey.F6), () => sample.InvokeTarget());
            window.Closed += (_, _) => shortcut.Dispose();
        });
        return 0;
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error);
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
    WaylandHostedProgram.RunManual("Gubb Playground", sample.Root, sample.Layout);
    return 0;
}

if (args.Contains("--progress-bar-form", StringComparer.Ordinal))
{
    if (args is not ["--progress-bar-form"])
    {
        Console.Error.WriteLine("Use --progress-bar-form by itself; it cannot be combined with other modes.");
        return 2;
    }
    using var sample = new ProgressBarFormSample();
    Console.WriteLine("Progress bar: set 0/25/100, clamp below/above range, repeat the current value, toggle enabled appearance and cycle Gubb Light, Gubb Dark, Windows XP Blue and Windows 7. Resize to check the track width.");
    WaylandHostedProgram.RunManual("Gubb Playground", sample.Root, sample.Layout);
    return 0;
}
if (args.Contains("--status-bar-form", StringComparer.Ordinal))
{
    if (args is not ["--status-bar-form"])
    {
        Console.Error.WriteLine("Use --status-bar-form by itself.");
        return 2;
    }
    using var sample = new StatusBarFormSample();
    WaylandHostedProgram.RunAutomatic("Gubb StatusBar", sample.Root, frame: UiFrameMode.GubbDrawn);
    return 0;
}
if (args.Contains("--status-bar-band-form", StringComparer.Ordinal))
{
    if (!StatusBarBandSample.TryParseOptions(args, allowRenderer: false, out _,
        out double? minimumWidth, out double? minimumHeight, out _))
    {
        Console.Error.WriteLine("Use --status-bar-band-form [--min width|height|both].");
        return 2;
    }
    using var sample = new StatusBarBandSample();
    Console.WriteLine("Status bar band: cycle Left, Top, Right and Bottom; detach and restore the same bar, update its text, or switch between C# and compiled instances.");
    WaylandHostedProgram.RunAutomatic("Gubb StatusBar band", sample.Root, width: 760, height: 360,
        frame: UiFrameMode.GubbDrawn, opened: window =>
        {
            sample.Attach(window);
        }, showDiagnostics: showWindowDiagnostics,
        minimumContentWidth: minimumWidth, minimumContentHeight: minimumHeight);
    return 0;
}
if (args.Contains("--tabs-themes", StringComparer.Ordinal))
{
    if (args is not ["--tabs-themes"])
    {
        Console.Error.WriteLine("Use --tabs-themes by itself.");
        return 2;
    }
    var sample = new TabsThemesFormSample();
    Console.WriteLine("Tabs themes: F6 or Switch theme cycles Gubb Light, Gubb Dark, Windows XP Blue, Windows 7 and Custom theme. Select other page keeps its own focus; set and clear the second header's local colour override.");
    WaylandHostedProgram.RunAutomatic("Gubb Playground", sample.Root, frame: UiFrameMode.GubbDrawn,
        opened: window =>
        {
            IDisposable shortcut = Gubb.Shortcuts.Hotkeys.Register(window, new(Gubb.Shortcuts.Hotkey.F6), sample.SelectNextTheme);
            window.Closed += (_, _) => shortcut.Dispose();
        });
    return 0;
}

if (args.Contains("--tabs-reference", StringComparer.Ordinal))
{
    StockTabsReferenceSample? sample = StockTabsReferenceSample.FromArguments(args);
    if (sample is null) return 2;
    using (sample)
        WaylandHostedProgram.RunAutomatic("Gubb stock tabs", sample.Root, frame: UiFrameMode.GubbDrawn);
    return 0;
}

if (args.Contains("--tree-view", StringComparer.Ordinal))
{
    if (args is not ["--tree-view"])
    {
        Console.Error.WriteLine("Use --tree-view by itself.");
        return 2;
    }
    using var sample = new TreeViewFormSample();
    WaylandHostedProgram.RunAutomatic("Gubb TreeView typeahead", sample.Root,
        opened: window =>
        {
            IDisposable shortcut = sample.AttachWindow(window);
            window.Closed += (_, _) => shortcut.Dispose();
        });
    return 0;
}
if (args.Contains("--tabs-form", StringComparer.Ordinal))
{
    if (args is not ["--tabs-form"])
    {
        Console.Error.WriteLine("Use --tabs-form by itself.");
        return 2;
    }
    using var sample = new TabsFormSample();
    Console.WriteLine("Tabs: click a header or use Left/Right, then Tab into the selected page. F6 selects the other page while preserving unrelated focus.");
    WaylandHostedProgram.RunAutomatic("Gubb Playground", sample.Root, frame: UiFrameMode.GubbDrawn,
        opened: window =>
        {
            sample.AttachWindow(window);
            IDisposable shortcut = Gubb.Shortcuts.Hotkeys.Register(window, new(Gubb.Shortcuts.Hotkey.F6), sample.SelectOtherPage);
            window.Closed += (_, _) => shortcut.Dispose();
        });
    return 0;
}
if (args.Contains("--collections-acceptance", StringComparer.Ordinal))
{
    if (args is not ["--collections-acceptance"] and not ["--collections-acceptance", "--short-initial"])
    {
        Console.Error.WriteLine("Use --collections-acceptance [--short-initial].");
        return 2;
    }
    bool shortInitial = args is ["--collections-acceptance", "--short-initial"];
    using var sample = new CollectionsAcceptanceFormSample();
    return WaylandHostedProgram.RunAutomatic("Gubb collections acceptance", sample.Root,
        width: 760, height: shortInitial ? 640 : 860, frame: UiFrameMode.GubbDrawn);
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
    WaylandHostedProgram.RunAutomatic("Gubb retained tab transfer", sample.Root,
        width: testProof ? 960 : 800, height: testProof ? 640 : 500, frame: UiFrameMode.GubbDrawn,
        opened: window =>
        {
            sample.AttachWindow(window);
            IDisposable moveRight = Gubb.Shortcuts.Hotkeys.Register(window, new(Gubb.Shortcuts.Hotkey.F7), sample.MoveLeftToRight);
            IDisposable moveLeft = Gubb.Shortcuts.Hotkeys.Register(window,
                new(Gubb.Shortcuts.Hotkey.F7, Gubb.Shortcuts.KeyModifiers.Shift), sample.MoveRightToLeft);
            window.Closed += (_, _) => { moveRight.Dispose(); moveLeft.Dispose(); };
        });
    return 0;
}
if (args.Contains("--colour-picker-form", StringComparer.Ordinal))
{
    bool testProof = args is ["--colour-picker-form", "--test-proof"];
    if (args is not ["--colour-picker-form"] && !testProof)
    {
        Console.Error.WriteLine("Use --colour-picker-form [--test-proof].");
        return 2;
    }
    using var sample = new ColourPickerFormSample(testProof);
    WaylandHostedProgram.RunAutomatic("Gubb ColourPicker", sample.Root, frame: UiFrameMode.GubbDrawn,
        opened: sample.AttachWindow);
    return 0;
}
if (args.Contains("--domain-updown-form", StringComparer.Ordinal))
{
    if (args is not ["--domain-updown-form"])
    {
        Console.Error.WriteLine("Use --domain-updown-form by itself.");
        return 2;
    }
    using var sample = new DomainUpDownFormSample();
    WaylandHostedProgram.RunAutomatic("Gubb DomainUpDown", sample.Root, frame: UiFrameMode.GubbDrawn,
        opened: sample.AttachWindow);
    return 0;
}

if (args.Contains("--bar-chart-form", StringComparer.Ordinal))
{
    if (args is not ["--bar-chart-form"])
    {
        Console.Error.WriteLine("Use --bar-chart-form by itself.");
        return 2;
    }
    using var sample = new BarChartFormSample();
    WaylandHostedProgram.RunAutomatic("Gubb BarChart", sample.Root, frame: UiFrameMode.GubbDrawn);
    return 0;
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
    WaylandHostedProgram.RunAutomatic("Gubb PropertyGrid", sample.Root, frame: UiFrameMode.GubbDrawn,
        opened: sample.AttachWindow, connectTesting: false);
    return 0;
}
if (args is ["--menu-opening-resolver-proof"])
{
    GubbApplication.Run(new MenuOpeningResolverForm());
    return 0;
}

if (args.Contains("--context-menu-form", StringComparer.Ordinal))
{
    bool xorgProof = args is ["--context-menu-form", "--short-initial", "--xorg-menu-proof"];
    bool shortInitial = xorgProof || args is ["--context-menu-form", "--short-initial"] or
        ["--context-menu-form", "--short-initial", "--theme", "xp-blue"] or
        ["--context-menu-form", "--short-initial", "--theme", "windows7"];
    bool themeXpBlue = args is ["--context-menu-form", "--short-initial", "--theme", "xp-blue"];
    bool themeWindows7 = args is ["--context-menu-form", "--short-initial", "--theme", "windows7"];
    if (args is not ["--context-menu-form"] && !shortInitial)
    {
        Console.Error.WriteLine("Use --context-menu-form [--short-initial [--theme xp-blue|windows7 | --xorg-menu-proof]].");
        return 2;
    }
    var sample = new ContextMenuFormSample(includeMenuBar: true, shortInitial: shortInitial,
        compactMenuHeaders: themeXpBlue || themeWindows7);
    Console.WriteLine("Content-only menus: use File or right-click the Actions button. Click Actions to cycle available actions; use Up/Down, Enter and Escape in a menu.");
    Gubb.Controls.Label? requests = xorgProof ? new() { Id = "menu-provider-count", Text = "0" } : null;
    int requestCount = 0;
    if (requests is not null)
    {
        sample.Restore.Id = "menu-restore";
        sample.FirstEditor.Id = "menu-document";
        sample.FirstEditor.Text = string.Join(Environment.NewLine, Enumerable.Range(1, 50).Select(i => $"Line {i}"));
        sample.Root.AddChild(requests);
    }

    WaylandHostedProgram.RunManual("Gubb Context Menu — Wayland", sample.Root,
        bounds => requests is not null
            ? [.. sample.Layout(bounds), new(requests, new(390, 50, 80, 34))]
            : sample.Layout(bounds),
        height: shortInitial ? 400 : 500, frame: UiFrameMode.GubbDrawn,
        opened: window =>
        {
            if (themeXpBlue) window.Context.ThemeSet = [SuppliedThemes.WindowsXpBlue];
            if (themeWindows7) window.Context.ThemeSet = [SuppliedThemes.Windows7];
            sample.Bind(window);
            IDisposable menu = window.RegisterContextMenu(sample.Target, () =>
            {
                if (requests is not null)
                {
                    requestCount++;
                    requests.Text = requestCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }
                return sample.Actions;
            });
            IDisposable? emptyMenu = requests is null ? null : window.RegisterContextMenu(sample.Restore, () =>
            {
                requests.Text = "empty";
                return Array.Empty<UiMenuItem>();
            });
            IDisposable menuBar = window.RegisterMenuBar(sample.MenuBarEntries);
            Action close = window.RequestClose;
            sample.CloseRequested += close;
            window.Closed += (_, _) =>
            {
                menu.Dispose();
                emptyMenu?.Dispose();
                menuBar.Dispose();
                sample.CloseRequested -= close;
            };
        });
    return 0;
}
if (args.Contains("--responsive-form", StringComparer.Ordinal))
{
    if (args is not ["--responsive-form"])
    {
        Console.Error.WriteLine("Use --responsive-form by itself; it cannot be combined with other modes.");
        return 2;
    }
    try
    {
        var sample = new ResponsiveFormSample();
        Console.WriteLine("Type printable ASCII in the field and click Read. Resize the window to see the field and echo label follow the available content width.");
        WaylandHostedProgram.RunPlacements("Gubb Playground", sample.InitialPlacements, sample.Layout);
        return 0;
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error);
        return 1;
    }
}
if (args.Contains("--geometry-form", StringComparer.Ordinal))
{
    Console.Error.WriteLine("This proof moved; run Gubb.Proofs.Wayland --geometry-form.");
    return 2;
}
if (args.Contains("--textbox", StringComparer.Ordinal))
{
    if (args is not ["--textbox"] and not ["--textbox", "--client-frame"])
    {
        Console.Error.WriteLine("Use --textbox [--client-frame].");
        return 2;
    }
    try
    {
        var sample = new TextBoxSample();
        Console.WriteLine("Click the field and type printable ASCII; held printable input and Backspace repeat using v4 seat timing, while older seats deliver one action per press. Click Read to copy its current Text into the label. This sample has source/build coverage only; IME/Compose and international text are not verified.");
        WaylandHostedProgram.RunPlacements("Gubb Playground", sample.Placements, _ => sample.Placements,
            frame: args.Contains("--client-frame", StringComparer.Ordinal) ? UiFrameMode.GubbDrawn : UiFrameMode.Native);
        return 0;
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error);
        return 1;
    }
}
if (args.Any(arg => arg is not "--client-frame") || args.Distinct().Count() != args.Length)
{
    Console.Error.WriteLine("Unknown argument. Use --help.");
    return 2;
}
try
{
    bool clientFrame = args.Contains("--client-frame");
    var sample = new ThreeControlSample();
    WaylandHostedProgram.RunPlacements("Gubb Playground", sample.Placements, _ => sample.Placements,
        frame: clientFrame ? UiFrameMode.GubbDrawn : UiFrameMode.Native);
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine(error);
    return 1;
}

static int RunBareAppVulkan(bool showWindowDiagnostics)
{
    try
    {
        Console.WriteLine("App-owned Vulkan: compositor decorations are compositor-controlled. Press Escape to close or M to toggle maximised.");
        using WaylandRenderWindow window = WaylandRenderWindow.Create(new("Gubb Playground — App-owned Vulkan", "org.gubb.playground", 800, 500));
        bool diagnosticsReported = false;
        window.KeyPressed += key =>
        {
            if (key.Keysym == 0xFF1B) window.RequestClose();
            else if ((key.Keysym is 0x6D or 0x4D) && !key.Control && !key.Alt) window.RequestMaximised(!window.IsMaximised);
        };
        using AppVulkanRenderer renderer = AppVulkanRenderer.Create(KhrWaylandSurface.ExtensionName,
            (vk, instance) => CreateSurface(vk, instance, window.Handles));
        var clock = Stopwatch.StartNew();
        long nextFrameAt = 0;
        while (true)
        {
            if (!window.PumpEvents(0)) return 0;
            long now = clock.ElapsedMilliseconds;
            if (window.CanPresent && now >= nextFrameAt)
            {
                window.PrepareFrame();
                if (renderer.TryDraw(window.PixelWidth, window.PixelHeight, clock.Elapsed.TotalSeconds))
                {
                    window.FramePresented();
                    if (showWindowDiagnostics && !diagnosticsReported)
                    {
                        diagnosticsReported = true;
                        Console.WriteLine($"GUBB_WINDOW_DIAGNOSTICS: theme=not-applicable; requested-frame=raw-no-argument; " +
                            $"effective-frame=host-default/compositor-controlled; host={DescribeWaylandHost()}; control-renderer=none.");
                    }
                }
                nextFrameAt = clock.ElapsedMilliseconds + 16;
                continue;
            }

            int waitMs = window.CanPresent
                ? (int)Math.Clamp(nextFrameAt - now, 0, 16)
                : -1;
            if (!window.PumpEvents(waitMs)) return 0;
        }
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error);
        return 1;
    }
}

static int RunGameAppVulkan(WaylandGameWindowFrameMode mode, bool showWindowDiagnostics,
    PlaygroundProofEventListener proofEvents)
{
    Console.WriteLine($"App-owned Vulkan game window: requested={mode}. Press Escape to close or M to toggle maximised.");
    WaylandGameWindow? window = null;
    AppVulkanRenderer? renderer = null;
    GCHandle retainedGraph = default;
    Exception? failure = null;
    bool diagnosticsReported = false;

    void Retain(WaylandGameWindow? retainedWindow, AppVulkanRenderer? retainedRenderer)
    {
        if (!retainedGraph.IsAllocated)
            retainedGraph = GCHandle.Alloc((retainedWindow, retainedRenderer), GCHandleType.Normal);
        Console.Error.WriteLine("App-owned Vulkan teardown failed; retaining native handles and any live renderer graph until process exit.");
    }

    try
    {
        WaylandGameWindow createdWindow = WaylandGameWindow.Create(
            new($"Gubb Playground — App Vulkan ({mode})", "org.gubb.playground", 800, 500, mode));
        window = createdWindow;
        proofEvents?.Drain();
        renderer = AppVulkanRenderer.Create(KhrWaylandSurface.ExtensionName,
            (vk, instance) => CreateSurface(vk, instance, createdWindow.Handles),
            drawGubbFrame: mode == WaylandGameWindowFrameMode.GubbDrawn,
            requirePresentationFences: true,
            retainAfterStartupCleanupFailure: failedRenderer => Retain(createdWindow, failedRenderer));

        var clock = Stopwatch.StartNew();
        long nextFrameAt = 0;
        long lastReportedRevision = long.MinValue;
        while (true)
        {
            bool keepRunning = createdWindow.PumpEvents(0);
            proofEvents?.Drain();
            if (!keepRunning) break;
            bool closeRequested = false;
            while (createdWindow.TryReadKeyPress(out WaylandKeyPress keyPress))
            {
                if (keyPress.Keysym == 0xFF1B)
                {
                    createdWindow.RequestClose();
                    closeRequested = true;
                    break;
                }
                else if ((keyPress.Keysym is 0x6D or 0x4D) && !keyPress.Control && !keyPress.Alt)
                    createdWindow.RequestMaximised(!createdWindow.IsMaximised);
            }
            if (closeRequested) break;

            long now = clock.ElapsedMilliseconds;
            GameWindowFrame? currentFrame = createdWindow.ReadFrame();
            if (currentFrame is { } frame && createdWindow.CanPresent
                && now >= nextFrameAt && createdWindow.PrepareFrame(frame))
            {
                bool presentQueued = renderer.TryDraw(frame, clock.Elapsed.TotalSeconds);
                createdWindow.CompleteFrame(frame, presentQueued);
                proofEvents?.Drain();
                if (presentQueued && frame.GeometryRevision != lastReportedRevision)
                {
                    lastReportedRevision = frame.GeometryRevision;
                    GameWindowPixelBounds content = frame.ContentPixelBounds;
                    Console.WriteLine($"Wayland Vulkan frame receipt: requested={mode}; queued-app-frame={mode}; revision={frame.GeometryRevision}; "
                        + $"pixels={frame.SurfaceExtent.Width}x{frame.SurfaceExtent.Height}; scale={frame.Scale:0.###}; "
                        + $"content=({content.X},{content.Y}) {content.Width}x{content.Height}.");
                }
                if (presentQueued && showWindowDiagnostics && !diagnosticsReported)
                {
                    diagnosticsReported = true;
                    Console.WriteLine($"GUBB_WINDOW_DIAGNOSTICS: outcome=queued; theme=not-applicable; requested-frame={mode}; " +
                        $"effective-app-frame={mode}; effective-decoration=see Wayland game-window configure receipt; " +
                        $"host={DescribeWaylandHost()}; control-renderer=none.");
                }
                nextFrameAt = clock.ElapsedMilliseconds + 16;
                continue;
            }

            int waitMs = now >= nextFrameAt
                ? 16
                : (int)Math.Clamp(nextFrameAt - now, 1, 16);
            keepRunning = createdWindow.PumpEvents(waitMs);
            proofEvents?.Drain();
            if (!keepRunning) break;
        }
    }
    catch (Exception error)
    {
        proofEvents?.Drain(includeConfiguration: false);
        failure = error;
        if (showWindowDiagnostics && error is NotSupportedException)
            Console.WriteLine($"GUBB_WINDOW_DIAGNOSTICS: outcome=unsupported; theme=not-applicable; requested-frame={mode}; " +
                $"effective-app-frame=unavailable; effective-decoration=unavailable; host={DescribeWaylandHost()}; " +
                $"control-renderer=none; reason={error.Message}");
    }

    if (renderer is not null)
    {
        try
        {
            renderer.Dispose();
        }
        catch (Exception error)
        {
            failure = failure is null
                ? error
                : new AggregateException("App-owned Vulkan failed and renderer cleanup also failed.", failure, error);
            Retain(window, renderer);
        }
    }
    if (window is not null && !retainedGraph.IsAllocated)
    {
        try
        {
            window.Dispose();
        }
        catch (Exception error)
        {
            failure = failure is null
                ? error
                : new AggregateException("App-owned Vulkan failed and Wayland host cleanup also failed.", failure, error);
            Retain(window, null);
        }
    }

    if (failure is null)
        Console.WriteLine("App-owned Vulkan closed cleanly; renderer presentation retired before the Wayland host.");
    else
    {
        Console.Error.WriteLine(failure);
    }
    return failure is null ? 0 : 1;
}

static string DescribeWaylandHost()
{
    bool wslgEvidence = OperatingSystem.IsLinux()
        && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WSL_INTEROP"))
        && Directory.Exists("/mnt/wslg")
        && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
    return wslgEvidence ? "WSLg (WSL interop and /mnt/wslg present)" : "Wayland (compositor unspecified)";
}

static unsafe SurfaceKHR CreateSurface(Vk vk, Instance instance, WaylandWindowHandles handles)
{
    if (!vk.TryGetInstanceExtension<KhrWaylandSurface>(instance, out var extension))
        throw new InvalidOperationException("VK_KHR_wayland_surface was not loaded.");
    using (extension)
    {
        var info = new WaylandSurfaceCreateInfoKHR
        {
            SType = StructureType.WaylandSurfaceCreateInfoKhr,
            Display = (nint*)handles.Display,
            Surface = (nint*)handles.Surface
        };
        Result result = extension.CreateWaylandSurface(instance, in info, null, out SurfaceKHR surface);
        if (result != Result.Success)
            throw new InvalidOperationException($"vkCreateWaylandSurfaceKHR failed: {result}.");
        return surface;
    }
}
