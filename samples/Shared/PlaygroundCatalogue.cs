namespace Gubb.Playground.Shared;

internal sealed record PlaygroundSample(string Mode, string Name, string Options, string Group,
    bool Win32, bool Wayland, bool InGallery, string Help,
    string? Win32Options = null, string? WaylandOptions = null)
{
    internal static readonly IReadOnlyList<PlaygroundSample> Samples =
    [
        new("--font-label", "Live Label font proof", "standalone; GDI", "controls", true, false, true, "Live Label font proof (GDI)"),
        new("--button-semantics", "Button semantics", "standalone", "controls", true, true, true, "Button semantics"),
        new("--slider-form", "Slider", "standalone", "controls", true, true, true, "Slider form"),
        new("--colour-picker-form", "Colour picker", "standalone", "controls", true, true, true, "Colour picker"),
        new("--domain-updown-form", "DomainUpDown", "standalone", "controls", true, true, true, "DomainUpDown"),
        new("--bar-chart-form", "Bar chart", "standalone", "controls", true, true, true, "Bar chart"),
        new("--property-grid-form", "Property grid", "standalone", "controls", true, true, true, "Property grid"),
        new("--progress-bar-form", "Progress bar", "standalone", "controls", true, true, true, "Progress bar form"),
        new("--status-bar-form", "Status bar", "standalone", "controls", true, true, true, "Status bar"),
        new("--status-bar-band-form", "Attached status bar band", "--min width|height|both; Win32 renderer", "controls", true, true, true,
            "Status bar band on all four window edges", "[--min width|height|both] [--renderer vulkan|gdi]", "[--min width|height|both]"),
        new("--tree-view", "TreeView", "standalone", "controls", true, true, true, "TreeView keyboard typeahead"),
        new("--combo-box", "ComboBox", "standalone", "controls", true, true, true, "ComboBox picker type-ahead"),
        new("--list-box", "ListBox", "standalone", "controls", true, true, true, "ListBox type-ahead"),
        new("--list-view", "ListView", "standalone", "controls", true, true, true, "ListView first-column type-ahead"),
        new("--data-grid-form", "DataGrid", "standalone", "controls", true, true, true, "DataGrid"),
        new("--tabs-form", "Tabs", "standalone", "controls", true, true, true, "Tabs"),
        new("--retained-tab-transfer-form", "Retained tab transfer", "standalone", "controls", true, true, true,
            "Move a retained editor page between split groups with F7 or Shift+F7"),
        new("--file-browser-form", "Embedded file browser", "standalone", "controls", true, true, true, "Embedded file browser in a split container"),
        new("--rich-text-view-form", "Read-only rich text view", "standalone", "controls", true, true, true, "Read-only rich text view"),
        new("--rich-text-editor-form", "Rich text editor", "standalone; Win32 Vulkan/GDI", "controls", true, true, true, "Editable rich text editor and plain TextBox geometry"),
        new("--context-menu-form", "Context menu", "standalone", "controls", true, true, true, "Context menu"),
        new("--responsive-form", "Responsive form", "standalone", "layout", true, true, true, "Responsive form",
            "[--renderer vulkan|gdi]", "standalone"),
        new("--block-form", "Block layout", "--frame native|gubb|frameless (optional)", "layout", true, true, true, "Block layout and frame modes",
            "--frame native|gubb|frameless (F12 closes; frameless has no standard move/resize)",
            "--frame native|gubb|frameless (F12 closes; effective decoration is compositor-controlled)"),
        new("--scroll-form", "Scroll viewport", "standalone", "layout", true, true, true, "Scroll viewport"),
        new("--wrap-form", "Wrapping label", "standalone", "layout", true, false, true, "Wrapping label"),
        new("--inline-form", "Inline paragraph", "standalone", "layout", true, false, true, "Inline paragraph"),
        new("--html-form", "HTML form", "[--strict-resources] (output artefact is copied by build)", "layout", true, true, true, "HTML form"),
        new("--textarea", "Textarea form", "standalone; embedded compiled sample", "layout", true, true, true, "Textarea form"),
        new("--css-transitions-form", "CSS transitions and finite keyframes", "[--renderer vulkan|gdi]", "layout", true, true, true,
            "CSS transitions with a finite C#-triggered save-status animation", "[--renderer vulkan|gdi]", "standalone"),
        new("--css-blur-form", "CSS control and backdrop blur", "Win32 [--renderer vulkan|gdi|software|opengl|d3d11|d3d12], Wayland [--renderer software|opengl|vulkan]", "layout", true, true, true,
            "Compare blur on a control with blur on its in-window backdrop", "[--renderer vulkan|gdi|software|opengl|d3d11|d3d12]", "[--renderer software|opengl|vulkan]"),
        new("--theme-form", "Theme form", "standalone", "themes", true, true, true, "Theme form"),
        new("--text-editor-themes", "Text editor themes", "standalone", "themes", true, true, true, "Text editor themes"),
        new("--supplied-themes", "Supplied theme gallery", "standalone", "themes", true, true, true, "Supplied theme gallery"),
        new("--tabs-themes", "Tabs themes", "standalone", "themes", true, true, true, "Tabs themes"),
        new("--tabs-reference", "Stock tabs reference", "standalone", "themes", true, true, true, "Stock tabs reference"),
        new("--combined-themes", "Control Gallery", "[--renderer vulkan|gdi] [--frame native|gubb|frameless]", "themes", true, true, true, "Control Gallery with themed preview and dialog",
            "[--renderer vulkan|gdi] [--frame native|gubb|frameless] (defaults to Vulkan and Gubb-drawn frame)", "standalone"),
        new("--image-form", "Raster image form", "[--strict-resources] (optional)", "controls", true, true, true, "Raster image form (cycles two embedded PNGs)",
            "[--renderer vulkan|gdi] [--strict-resources]", "[--strict-resources]"),
        new("--owned-dialog", "Owned modeless dialog", "standalone", "windows", true, true, true, "Owned modeless dialog"),
        new("--tool-window", "Owned compact tool window", "standalone", "windows", true, true, true, "Owned compact tool window"),
        new("--two-windows", "Two windows", "standalone", "windows", true, true, true, "Two independent responsive forms on one UI thread"),
        new("--post-result", "Background result", "standalone", "windows", true, true, true, "Background result posted to form A"),
        new("--textbox", "Textbox", "[--client-frame]", "controls", true, true, true, "Textbox",
            "[--client-frame] [--renderer vulkan|gdi]", "[--client-frame]"),
        new("--clipboard-form", "Clipboard", "standalone", "controls", true, true, true, "Clipboard copy and paste"),
        new("--style-form", "Style form", "standalone", "authoring", true, true, true, "Style form"),
        new("--binary-form", "Binary form round trip", "standalone", "authoring", true, true, true, "Binary form round trip"),
        new("--binding-form", "One-way Label binding", "standalone", "authoring", true, true, true, "One-way Label binding"),
        new("--notify-form", "Generated property notifications", "standalone", "authoring", true, true, true, "Generated property notifications"),
        new("--quote-form", "Quote calculator", "standalone", "controls", true, true, true, "Quote calculator"),
        new("--time-picker-form", "Time picker", "standalone", "controls", true, true, true, "Time picker"),
        new("--client-frame", "Client frame", "[--renderer vulkan]", "rendering", true, true, false, "Client frame",
            "[--renderer vulkan]", "requests Gubb frame even when server decorations are available"),
        new("--app-vulkan", "App-owned Vulkan", "[--frame native|gubb|frameless]", "rendering", true, true, true, "App-owned Vulkan"),
        new("--hosted-vulkan", "Gubb-scheduled hosted Vulkan", "[--frame native|gubb|frameless]", "rendering", true, true, true, "Gubb-scheduled hosted Vulkan control",
            "[--frame native|gubb|frameless] (F12 closes; frameless has no standard move/resize)",
            "[--frame native|gubb|frameless] (F12 closes; effective decoration is compositor-controlled)"),
        new("--vulkan-canvas", "Mixed Vulkan canvas", "[--start-clipped] [--frame native|gubb|frameless]", "rendering", true, true, true, "Vulkan canvas control",
            "[--start-clipped] [--frame native|gubb|frameless] (F12 closes; frameless has no standard move/resize)",
            "[--start-clipped] [--frame native|gubb|frameless] (F12 closes; native decorations remain compositor-controlled)"),
        new("--frame-proof", "Frame proof", "proof moved", "redirected", true, true, false, "This proof moved; run Gubb.Proofs.{platform} --frame-proof ...",
            "[--renderer vulkan|gdi]", "[--client-frame]"),
        new("--vulkan-child", "Vulkan child surface proof", "redirected to Gubb.Proofs.{platform}", "redirected", true, true, false, "This proof moved; run Gubb.Proofs.{platform} --vulkan-child"),
        new("--geometry-form", "Content geometry proof", "redirected to Gubb.Proofs.{platform}", "redirected", true, true, false, "Content geometry proof: Gubb.Proofs.{platform} --geometry-form"),
        new("--check-publication", "Latest-result publication checks", "headless; redirected to Gubb.Proofs.Win32", "redirected", true, false, false, "Headless latest-result publication checks: Gubb.Proofs.Win32 --check-publication"),
        new("--check-binding-lifetimes", "Two-slot binding lifetime checks", "headless; redirected to Gubb.Proofs.Win32", "redirected", true, false, false, "Headless two-slot binding lifetime checks: Gubb.Proofs.Win32 --check-binding-lifetimes"),
    ];

    internal static int? SelectGallery(string[] args, string backend, out string[] selectedArgs)
    {
        selectedArgs = args;
        if (args.Length == 0 || args[0] != "--gallery") return null;
        string? group = args.Length == 2 ? args[1].ToLowerInvariant() : null;
        if (args.Length > 2 || group is not (null or "controls" or "layout" or "themes"))
        {
            Console.Error.WriteLine("Use --gallery [controls|layout|themes].");
            return 2;
        }
        var samples = Available(backend).Where(sample => sample.InGallery && (group is null || sample.Group == group)).ToArray();
        Console.WriteLine($"{backend} sample catalogue{(group is null ? "" : $" — {group}")}");
        for (int i = 0; i < samples.Length; i++)
            Console.WriteLine($"{i + 1}. {samples[i].Name} — {samples[i].Help.Replace("{platform}", backend == "Win32" ? "Win32" : "Wayland")} ({samples[i].Mode}; {OptionsFor(samples[i], backend)})");
        Console.Write("Select a sample number, or press Enter to cancel: ");
        string? answer = Console.ReadLine();
        if (string.IsNullOrWhiteSpace(answer)) return 0;
        if (!int.TryParse(answer, out int selection) || selection < 1 || selection > samples.Length)
        {
            Console.Error.WriteLine("Invalid sample selection.");
            return 2;
        }
        selectedArgs = [samples[selection - 1].Mode];
        return null;
    }

    internal static void WriteHelp(string backend)
    {
        string platform = backend == "Win32" ? "Win32" : "Wayland";
        foreach (var sample in Available(backend))
            Console.WriteLine($"{sample.Help.Replace("{platform}", platform)}: {sample.Mode} {OptionsFor(sample, backend)}");
        Console.WriteLine("Sample browser: --gallery [controls|layout|themes] lists CLI modes and prompts here in the console.");
    }

    private static IEnumerable<PlaygroundSample> Available(string backend) =>
        Samples.Where(sample => backend == "Win32" ? sample.Win32 : sample.Wayland);

    private static string OptionsFor(PlaygroundSample sample, string backend) =>
        backend == "Win32" ? sample.Win32Options ?? sample.Options : sample.WaylandOptions ?? sample.Options;
}
