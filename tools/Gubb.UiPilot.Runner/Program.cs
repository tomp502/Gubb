using System.Text.Json;
using Gubb.Playground.Shared;
using Gubb.UiPilot;
using Gubb.UiPilot.Protocol;

int separator = Array.IndexOf(args, "--");
string[] runnerArguments = separator < 0 ? args : args[..separator];
string[] childArguments = separator < 0 ? [] : args[(separator + 1)..];
string[] linuxCaseNames =
[
    "notify-save", "counter", "counter-inspect", "calculator", "calculator-theme", "calculator-xp-caption",
    "window-input", "menu-focus", "menu-keys-x11", "menu-pointer-x11", "combo-box-x11", "prompt-input-x11",
    "button-semantics", "button-space", "button-posted-work", "progress-bar-form", "clipboard-form",
    "clipboard-shortcuts", "picker-fields", "status-bar-band", "collections-acceptance", "property-grid-form",
    "combined-gallery", "popup-controls", "popup-grid-tab", "xp-win7-controls", "gallery-themes", "gallery-link",
    "tabs-themes", "tabs-close", "text-editor-themes", "text-editor-csharp-startup", "text-editor-middle-scroll",
    "text-editor-caret-clip", "shipping-billing-keyboard", "retained-tab-command", "retained-tab-drag", "textarea",
    "textarea-key", "text-editor-keyboard", "data-grid-editing", "data-grid-binding", "data-grid-double-click",
    "data-grid-empty-exit", "data-grid-locks", "data-grid-state", "data-grid-virtualised-editing", "data-grid-wheel",
    "slider-values", "list-view-resize", "controls-visuals", "drag-scroll", "colour-picker-channel", "sample-startup",
    "catalogue-startup", "combo-box-popup", "calendar-date", "context-menu-overflow", "quote-tooltip", "message-box",
    "text-editor-shared-picker", "text-editor-multiple-picker", "xp-caption-actions", "win7-caption-actions",
    "win32-caption-held-theme", "tool-window-caption", "jobs-desk-quantity", "jobs-desk-picker", "gallery-split",
    "search-field-actions", "search-field-tag-retirement", "contacts-appearance", "preferences-sections", "workbench",
    "popup-controls-x11", "component-rating-navigation", "collections-keyboard", "file-browser-layout", "technical-table",
    "paint-actions", "live-dashboard-actions", "dashboard-panel", "dashboard-panel-close-owner",
    "dashboard-timing-monitor",
    "dashboard-panel-bounded-inbox-flashes-off", "dashboard-panel-bounded-inbox-flashes-on",
    "dashboard-panel-bounded-inbox-motion-flashes-on", "dashboard-window-isolation", "held-key-controls", "image-fit",
    "junction-actions", "menu-opening-resolver"
];
if (!PerformanceRunnerOptions.TryRead(runnerArguments, out runnerArguments,
        out PerformanceRunnerOptions? performanceOptions, out string? performanceOptionsError))
    return UsageError(performanceOptionsError!);
GubbTestReceipt? lastEmittedReceipt = null;
string? componentLayoutScreenshotPath = null;
string? controlsVisualsScreenshotBasePath = null;
string? placesScreenshotPath = null;
bool sharedTestCaseRun = false;
var dashboardPanelCase = new DashboardPanelCase();
void EmitReceipt(GubbTestReceipt receipt)
{
    if (ReferenceEquals(lastEmittedReceipt, receipt)) return;
    WriteReceipt(receipt);
    lastEmittedReceipt = receipt;
}

if (args.Length == 0 || args is ["--help"] or ["-h"])
{
    Console.WriteLine("Runs a named desktop test case on Win32 or a local Linux X11 or Wayland session.");
    Console.WriteLine("X11 cases include window-input, menu-focus, menu-keys-x11, menu-pointer-x11, combo-box-x11, prompt-input-x11, popup-controls-x11, text-editor-keyboard, component-rating-navigation and collections-keyboard. Use each case's usage line below for its Playground arguments.");
    WriteUsage(Console.Out);
    return 0;
}

if (runnerArguments.Length == 0)
    return UsageError("Specify a named test case and target before child arguments.");

string caseName = runnerArguments[0];
bool isLinuxX11Case = caseName is "window-input" or "menu-focus" or "menu-keys-x11" or "menu-pointer-x11" or
    "combo-box-x11" or "prompt-input-x11" or "text-editor-keyboard" or
    "popup-controls-x11" or "component-rating-navigation" or "collections-keyboard";
bool isDashboardPanelJourney = caseName is "dashboard-panel" or "dashboard-panel-close-owner" or
    "dashboard-timing-monitor" or
    "dashboard-panel-bounded-inbox-flashes-off" or "dashboard-panel-bounded-inbox-flashes-on" or
    "dashboard-panel-bounded-inbox-motion-flashes-on" or "dashboard-window-isolation";
bool heldKey = runnerArguments.Contains("--held-key", StringComparer.Ordinal);
if ((caseName is "renderer-images" or "renderer-gradients") && !OperatingSystem.IsWindows())
    return UsageError("The private renderer workloads currently target Win32 only.");
if (caseName == "css-effects" && !OperatingSystem.IsWindows())
    return UsageError("The css-effects case currently targets the Win32 UiPilot route.");
if (heldKey)
{
    if (!OperatingSystem.IsLinux() || caseName is not ("combo-box-popup" or "data-grid-wheel"))
        return UsageError("--held-key is available only for the Linux combo-box-popup and data-grid-wheel cases.");
    if (runnerArguments is not [_, "--app", _, "--held-key"])
        return UsageError("Specify --held-key once after --app <absolute-linux-apphost> and before --.");

    runnerArguments = runnerArguments[..3];
}

var cases = new Dictionary<string, Func<GubbTestApp, CancellationToken, Task>>(StringComparer.Ordinal)
{
    ["calculator"] = RunCalculatorAsync,
    ["counter"] = CounterCase.RunAsync,
    ["counter-inspect"] = CounterCase.RunInspectionAsync,
    ["calculator-theme"] = RunCalculatorThemeAsync,
    ["calendar-date"] = CalendarDateCase.RunAsync,
    ["drag-scroll"] = DragScrollCase.RunAsync,
    ["picker-fields"] = PickerFieldsCase.RunAsync,
    ["colour-picker-channel"] = PickerFieldsCase.RunColourPickerAsync,
    ["status-bar-band"] = StatusBarBandCase.RunAsync,
    ["tabs-themes"] = TabsThemesCase.RunAsync,
    ["combined-gallery"] = CombinedGalleryCase.RunAsync,
    ["popup-controls"] = PopupControlsCase.RunAsync,
    ["popup-controls-x11"] = PopupControlsCase.RunX11EditorAsync,
    ["controls-visuals"] = (app, token) => ControlsVisualsCase.RunAsync(app, controlsVisualsScreenshotBasePath!, token),
    ["held-key-controls"] = HeldKeyControlsCase.RunAsync,
    ["popup-grid-tab"] = PopupControlsCase.RunGridTabAsync,
    ["gallery-split"] = CombinedGalleryCase.RunSplitAsync,
    ["file-browser-layout"] = FileBrowserLayoutCase.RunAsync,
    ["gallery-themes"] = GalleryThemesCase.RunAsync,
    ["gallery-link"] = CombinedGalleryCase.RunLinkAsync,
    ["xp-caption-actions"] = CaptionActionsCase.RunXpAsync,
    ["win7-caption-actions"] = CaptionActionsCase.RunWindows7Async,
    ["win32-caption-held-theme"] = CaptionActionsCase.RunHeldThemeAsync,
    ["win7-caption-minimise"] = CaptionActionsCase.RunWindows7MinimiseAsync,
    ["xp-win7-controls"] = XpWin7ControlsCase.RunAsync,
    ["collections-acceptance"] = CollectionsAcceptanceCase.RunAsync,
    ["collections-keyboard"] = CollectionsAcceptanceCase.RunKeyboardAsync,
    ["contacts"] = ContactsCase.RunAsync,
    ["preferences-sections"] = PreferencesSectionsCase.RunAsync,
    ["contacts-appearance"] = ContactsCase.RunAppearanceAsync,
    ["progress-bar-form"] = ProgressBarFormCase.RunAsync,
    ["slider-values"] = SliderValueCase.RunAsync,
    ["list-view-resize"] = ListViewResizeCase.RunAsync,
    ["button-semantics"] = (app, token) => ButtonSemanticsCase.RunAsync(app, token,
        inspectionProof: childArguments is ["--button-semantics", "--inspection-proof"]),
    ["button-space"] = ButtonSemanticsCase.RunSpaceAsync,
    ["button-posted-work"] = ButtonSemanticsCase.RunPostedWorkAsync,
    ["notify-save"] = NotifySaveCase.RunAsync,
    ["data-grid-editing"] = DataGridEditingCase.RunAsync,
    ["data-grid-binding"] = DataGridBindingCase.RunAsync,
    ["data-grid-wheel"] = (app, token) => DataGridWheelCase.RunAsync(app, token, heldKey),
    ["data-grid-double-click"] = DataGridEditingCase.RunDoubleClickAsync,
    ["data-grid-empty-exit"] = DataGridEditingCase.RunEmptyExitAsync,
    ["data-grid-locks"] = DataGridEditingCase.RunLocksAsync,
    ["clipboard-form"] = ClipboardFormCase.RunAsync,
    ["clipboard-shortcuts"] = (app, token) => ClipboardShortcutsCase.RunAsync(app, token,
        seedSentinel: childArguments.Contains("--seed-sentinel", StringComparer.Ordinal)),
    ["jobs-desk-quantity"] = (app, token) => JobsDeskQuantityCase.RunAsync(app, runnerArguments[2], token),
    ["textarea"] = TextAreaCase.RunAsync,
    ["textarea-key"] = TextAreaCase.RunKeyAsync,
    ["text-editor-keyboard"] = TextAreaCase.RunX11KeyboardAsync,
    ["window-input"] = ButtonSemanticsCase.RunWindowInputAsync,
    ["menu-focus"] = ContextMenuOverflowCase.RunFocusAsync,
    ["menu-keys-x11"] = ContextMenuOverflowCase.RunX11ContextKeysAsync,
    ["menu-pointer-x11"] = ContextMenuOverflowCase.RunX11PointerAsync,
    ["combo-box-x11"] = ComboBoxPopupCase.RunX11Async,
    ["prompt-input-x11"] = TextEditorThemesFindCase.RunX11PromptAsync,
    ["text-editor-themes"] = TextEditorThemesFindCase.RunAsync,
    ["text-editor-middle-scroll"] = TextEditorMiddleScrollCase.RunAsync,
    ["text-editor-caret-clip"] = (app, token) => TextEditorCaretClipCase.RunAsync(app, token),
    ["retained-tab-command"] = RetainedTabCommandCase.RunAsync,
    ["retained-tab-drag"] = RetainedTabCommandCase.RunDragAsync,
    ["shipping-billing-keyboard"] = ShippingBillingKeyboardCase.RunAsync,
    ["shipping-billing-orders"] = ShippingBillingKeyboardCase.RunOrdersAsync,
    ["shipping-billing-replace"] = ShippingBillingKeyboardCase.RunReplacementAsync,
    ["quote-actions"] = (app, token) => SampleActionsCase.RunQuoteAsync(app, runnerArguments[2], token),
    ["junction-actions"] = SampleActionsCase.RunJunctionAsync,
    ["places-rename"] = (app, token) => PlacesRenameCase.RunAsync(app, token, placesScreenshotPath),
    ["controls-periods"] = IndependentControlPeriodsCase.RunAsync,
    ["image-fit"] = ImageFitCase.RunAsync,
    ["css-effects"] = (app, token) => CssEffectsCase.RunAsync(app, childArguments[2], token),
    ["renderer-images"] = (app, token) => RendererWorkloadCase.RunImagesAsync(app, childArguments[3], token),
    ["renderer-gradients"] = (app, token) => RendererWorkloadCase.RunGradientsAsync(app, childArguments[3], token),
    ["search-field-tag-retirement"] = SampleActionsCase.RunTagRetirementAsync,
    ["search-field-actions"] = (app, token) => SampleActionsCase.RunSearchFieldAsync(app, token,
        viewportEditor: childArguments is ["--viewport-editor"],
        componentLayout: childArguments is ["--component-layout"] or ["--component-layout-csharp"],
        componentLayoutScreenshotPath: componentLayoutScreenshotPath),
    ["component-rating-navigation"] = SampleActionsCase.RunComponentRatingNavigationAsync,
    ["calculator-navigation"] = CalculatorXpCaptionCase.RunNavigationAsync,
    ["quote-tooltip"] = ToolTipCase.RunAsync,
    ["sample-startup"] = (app, token) => SampleStartupCase.RunAsync(app,
        OperatingSystem.IsLinux() ? "Wayland" : "Win32", token),
    ["technical-table"] = (app, token) => TechnicalTableCase.RunAsync(app, childArguments[1], token),
    ["paint-actions"] = SampleActionsCase.RunPaintAsync,
    ["live-dashboard-actions"] = SampleActionsCase.RunLiveDashboardAsync,
    ["dashboard-panel"] = (app, token) => dashboardPanelCase.RunAsync(app, caseName, performanceOptions, token),
    ["dashboard-panel-close-owner"] = (app, token) => dashboardPanelCase.RunAsync(app, caseName, performanceOptions, token),
    ["dashboard-timing-monitor"] = (app, token) => dashboardPanelCase.RunAsync(app, caseName, performanceOptions, token),
    ["dashboard-panel-bounded-inbox-flashes-off"] = (app, token) => dashboardPanelCase.RunAsync(app, caseName, performanceOptions, token),
    ["dashboard-panel-bounded-inbox-flashes-on"] = (app, token) => dashboardPanelCase.RunAsync(app, caseName, performanceOptions, token),
    ["dashboard-panel-bounded-inbox-motion-flashes-on"] = (app, token) => dashboardPanelCase.RunAsync(app, caseName, performanceOptions, token),
    ["dashboard-window-isolation"] = (app, token) => dashboardPanelCase.RunAsync(app, caseName, performanceOptions, token),
    ["menu-opening-resolver"] = MenuOpeningResolverCase.RunCaseAsync
};

string? contextMenuScreenshotBasePath = null;
if (caseName == "controls-visuals" &&
    runnerArguments is [_, "--app", _, "--output", var controlsScreenshotPath])
{
    try
    {
        controlsVisualsScreenshotBasePath = WindowScreenshotCase.ValidateOutputPath(controlsScreenshotPath);
    }
    catch (Exception error)
    {
        return UsageError(error.Message);
    }
    runnerArguments = runnerArguments[..3];
}
if (caseName == "controls-visuals" && controlsVisualsScreenshotBasePath is null)
    return UsageError("The controls-visuals case requires --output <controls-visuals.png> to capture the selected controls.");
if (!OperatingSystem.IsLinux() && caseName == "context-menu-overflow" &&
    runnerArguments is [_, "--app", _, "--output", var screenshotBasePath])
{
    contextMenuScreenshotBasePath = screenshotBasePath;
    runnerArguments = runnerArguments[..3];
}
if (caseName == "search-field-actions" &&
    runnerArguments is [_, "--app", _, "--output", var ratingScreenshotPath] &&
    (childArguments is ["--component-layout"] or ["--component-layout-csharp"]))
{
    componentLayoutScreenshotPath = ratingScreenshotPath;
    runnerArguments = runnerArguments[..3];
}
if (caseName == "places-rename" &&
    runnerArguments is [_, "--app", _, "--output", var placesPath])
{
    try
    {
        placesScreenshotPath = WindowScreenshotCase.ValidateOutputPath(placesPath);
    }
    catch (Exception error)
    {
        return UsageError(error.Message);
    }
    runnerArguments = runnerArguments[..3];
}
if (caseName == "places-rename" && placesScreenshotPath is null)
    return UsageError("The places-rename case requires --output <tag-instruction.png> so the visible instruction is captured for review.");
if (caseName == "counter-inspect" && !OperatingSystem.IsLinux())
    return UsageError("The counter-inspect diagnostic is available only on the local Linux Wayland route.");
if (caseName == "held-key-controls" && !OperatingSystem.IsLinux())
    return UsageError("The held-key-controls case is available only on the native Linux Wayland route.");
if (caseName == "button-posted-work" && !OperatingSystem.IsLinux())
    return UsageError("The button-posted-work proof requires a local Linux desktop.");
if (isLinuxX11Case && !OperatingSystem.IsLinux())
    return UsageError($"The {caseName} case requires a local X11 desktop.");
bool placeInPrimaryLeftThird = runnerArguments.Contains("--left-third", StringComparer.Ordinal);
if (placeInPrimaryLeftThird)
{
    if (runnerArguments.Count(argument => argument == "--left-third") != 1)
        return UsageError("Specify --left-third once, after --app <published-exe> and before --.");
    if (runnerArguments.Length != 4 || runnerArguments[1] != "--app" || runnerArguments[3] != "--left-third")
        return UsageError("Use --left-third after --app <published-exe> and before --.");
    string placementExecutable = runnerArguments[2];
    if (string.IsNullOrWhiteSpace(placementExecutable))
        return UsageError("--app requires the published Windows executable path.");
    if (caseName is not ("xp-caption-actions" or "win7-caption-actions" or "win32-caption-held-theme" or
        "combined-gallery" or "gallery-themes" or "status-bar-band" or "clipboard-form" or "clipboard-shortcuts" or
        "retained-tab-command"))
        return UsageError($"The {caseName} case does not support --left-third.");
    runnerArguments = [caseName, "--app", placementExecutable];
}
cases.TryGetValue(caseName, out var testCase);
if (testCase is null && caseName is not ("window-screenshot" or "rounded-renderer-pixels" or "focus-outline-alpha" or "calculator-xp-caption" or "designer-linked-css" or "designer-model-reopen" or "designer-source-models" or "designer-source-models-invalid-checkbox" or "designer-source-models-invalid-combobox" or "designer-calculator-startup" or "designer-document-startup" or "designer-startup-recovery" or "designer-partial-source-save" or "designer-partial-placement-refresh" or "designer-shipping-properties" or "designer-workspace" or "designer-workspace-controls" or "designer-workspace-toolbox-enter" or "designer-workspace-toolbox-rating" or "designer-id-rename" or "designer-run-compiled" or "designer-run-autofocus" or "tabs-close" or "workbench" or "text-editor-shared-picker" or "text-editor-multiple-picker" or "text-editor-csharp-startup" or "message-box" or "tool-window-caption" or "data-grid-state" or "data-grid-virtualised-editing" or "combo-box-popup" or "context-menu-overflow" or "property-grid-form" or "catalogue-startup" or "jobs-desk-picker"))
    return UsageError($"Unknown test case '{caseName}'.");

string? sharedArgumentsError = ValidateSharedArguments(caseName, childArguments);
if (sharedArgumentsError is not null)
    return UsageError(sharedArgumentsError);
if (caseName == "file-browser-layout" && childArguments is not ["--file-browser-form"])
    return UsageError("The file-browser-layout case requires -- --file-browser-form.");
if (caseName == "data-grid-binding" && childArguments is not ["--data-grid-form", "--bound"])
    return UsageError("The data-grid-binding case requires the opted-in -- --data-grid-form --bound fixture.");
if (caseName == "image-fit")
{
    bool validWayland = OperatingSystem.IsLinux() && childArguments is
        ["--image-form", "--frame", "gubb"] or
        ["--image-form", "--strict-resources", "--frame", "gubb"] or
        ["--image-form", "--frame", "gubb", "--strict-resources"];
    bool validWin32 = !OperatingSystem.IsLinux() && childArguments is
        ["--image-form", "--renderer", "gdi", "--frame", "gubb"] or
        ["--image-form", "--renderer", "vulkan", "--frame", "gubb"] or
        ["--image-form", "--strict-resources", "--renderer", "gdi", "--frame", "gubb"] or
        ["--image-form", "--strict-resources", "--renderer", "vulkan", "--frame", "gubb"];
    if (!validWayland && !validWin32)
        return UsageError("image-fit requires --image-form --frame gubb, plus --renderer gdi|vulkan on Win32.");
}

bool sharedDesignerCase = IsSharedDesignerCase(caseName);
if (OperatingSystem.IsLinux() && sharedDesignerCase &&
    (placeInPrimaryLeftThird || runnerArguments.Length != 3 || runnerArguments[1] != "--app" ||
     !IsAbsoluteLinuxPath(runnerArguments[2])))
    return UsageError("On Linux use a Designer case with --app <absolute-linux-apphost> and no runner options.");

Func<CancellationToken, Task<GubbTestReceipt>> run;
if (OperatingSystem.IsLinux() && caseName == "window-screenshot")
{
    if (runnerArguments is not ["window-screenshot", "--app", var screenshotAppPath, "--output", var outputPath] ||
        !IsAbsoluteLinuxPath(screenshotAppPath))
        return UsageError("On Linux use: window-screenshot --app <absolute-linux-apphost> --output <new-file.png> [-- <child-arguments...>].");
    run = token => WindowScreenshotCase.RunAsync(screenshotAppPath, outputPath, childArguments, token);
}
else if (OperatingSystem.IsLinux() && caseName == "rounded-renderer-pixels")
{
    if (runnerArguments is not ["rounded-renderer-pixels", "--app", var screenshotAppPath] ||
        !IsAbsoluteLinuxPath(screenshotAppPath) || childArguments is not (["--rounded-renderer-proof", "--renderer", "software"] or ["--rounded-renderer-proof", "--renderer", "vulkan"] or ["--rounded-renderer-proof", "--renderer", "opengl"]))
        return UsageError("On Linux use: rounded-renderer-pixels --app <absolute-linux-apphost> -- --rounded-renderer-proof --renderer software|opengl|vulkan.");
    var options = new GubbTestOptions { Arguments = childArguments };
    string renderer = childArguments[2];
    if (renderer == "opengl")
    {
        run = async token =>
        {
            string? previousDiagnostics = Environment.GetEnvironmentVariable("GUBB_WINDOW_DIAGNOSTICS");
            Environment.SetEnvironmentVariable("GUBB_WINDOW_DIAGNOSTICS", "1");
            try
            {
                return await GubbTest.RunAsync(screenshotAppPath,
                    (app, caseToken) => RoundedRendererPixelsCase.RunAsync(app, renderer, caseToken), options, token);
            }
            finally
            {
                Environment.SetEnvironmentVariable("GUBB_WINDOW_DIAGNOSTICS", previousDiagnostics);
            }
        };
    }
    else
    {
        run = token => GubbTest.RunAsync(screenshotAppPath,
            (app, caseToken) => RoundedRendererPixelsCase.RunAsync(app, renderer, caseToken), options, token);
    }
}
else if (OperatingSystem.IsLinux() && !sharedDesignerCase)
{
    if (placeInPrimaryLeftThird)
        return UsageError("--left-third is available only for authenticated Win32 app cases.");
    if (runnerArguments.Length != 3 || runnerArguments[1] != "--app" || !IsAbsoluteLinuxPath(runnerArguments[2]))
        return UsageError("On Linux use: <case> --app <absolute-linux-apphost> [-- <child-arguments...>].");
    if (caseName is "technical-table" or "preferences-sections" && GetLinuxDesktopHost() != "Wayland")
        return UsageError($"The {caseName} case requires the native Linux Wayland route.");
    if (!linuxCaseNames.Contains(caseName, StringComparer.Ordinal))
        return UsageError($"The local Linux driver does not yet support the '{caseName}' case.");
    if (caseName == "workbench" && childArguments.Length != 0)
        return UsageError("The workbench case creates its own temporary project fixture and accepts no child arguments.");
    if (caseName == "workbench" && !string.Equals(Path.GetFileName(runnerArguments[2]), "Gubb.ProjectWorkbench", StringComparison.Ordinal))
        return UsageError("The Linux workbench case requires the native Gubb.ProjectWorkbench executable.");
    if (caseName == "picker-fields" && childArguments is not ["--time-picker-form", "--test-proof"])
        return UsageError("The picker-fields case requires the opted-in --time-picker-form --test-proof fixture.");
    if (caseName == "calendar-date" && childArguments is not ["--html-form", "--date-picker-proof"])
        return UsageError("The calendar-date case requires the opted-in --html-form --date-picker-proof fixture.");
    if (caseName == "prompt-input-x11" && childArguments is not ["--text-editor-themes", "--vertical-scrollbar-proof"])
        return UsageError("The X11 prompt case requires --text-editor-themes --vertical-scrollbar-proof.");
    if (caseName is "combo-box-popup" or "combo-box-x11" && childArguments is not ["--combo-box"])
        return UsageError("The Linux ComboBox cases require the opted-in --combo-box fixture.");
    if (caseName == "context-menu-overflow" && childArguments.Length != 0)
        return UsageError("The Linux context-menu-overflow case uses the ordinary --context-menu-form route with no extra arguments.");
    if (caseName == "quote-tooltip" && childArguments is not ["--quote-form", "--tooltip-test-proof"])
        return UsageError("The Linux quote-tooltip case requires the opted-in --quote-form --tooltip-test-proof fixture.");
    if (caseName == "message-box" && childArguments is not
        (["--combined-themes", "--message-box-test-proof"] or
         ["--combined-themes", "--message-box-test-proof", "--direct-child-proof"]))
        return UsageError("The Linux message-box case requires -- --combined-themes --message-box-test-proof [--direct-child-proof].");
    if ((caseName is "text-editor-shared-picker" or "text-editor-multiple-picker") && childArguments.Length != 0)
        return UsageError($"The {caseName} case creates its own guest-local picker fixture and accepts no child arguments.");
    if (caseName == "status-bar-band")
    {
        bool bothMinimums = childArguments is ["--status-bar-band-form", "--min", "both"];
        bool heightOnlyOnX11 = GetLinuxDesktopHost() == "X11" &&
            childArguments is ["--status-bar-band-form", "--min", "height"];
        if (!bothMinimums && !heightOnlyOnX11)
            return UsageError("The Linux status-bar-band case requires -- --status-bar-band-form --min both, or --min height on X11; resize headroom remains Win32-only.");
    }
    if (caseName == "gallery-split" && childArguments is not ["--combined-themes"])
        return UsageError("The Linux gallery-split case requires -- --combined-themes.");
    if (caseName == "textarea-key" && childArguments is not ["--textarea"])
        return UsageError("The textarea-key case requires the opted-in --textarea fixture.");
    if (caseName == "textarea" && childArguments is not ["--textarea"])
        return UsageError("The textarea case requires the opted-in --textarea fixture.");
    if (caseName == "text-editor-keyboard" && childArguments is not ["--textarea"])
        return UsageError("The text-editor-keyboard case requires the opted-in --textarea fixture.");
    if (caseName == "window-input" && childArguments is not ["--button-semantics", "--window-proof"])
        return UsageError("The window-input case requires -- --button-semantics --window-proof.");
    if (caseName is "menu-keys-x11" or "menu-pointer-x11" && childArguments is not ["--context-menu-form", "--short-initial", "--xorg-menu-proof"])
        return UsageError("Both X11 menu proofs require -- --context-menu-form --short-initial --xorg-menu-proof.");
    if (caseName == "menu-focus" && childArguments is not ["--context-menu-form", "--short-initial"])
        return UsageError("The menu-focus case requires -- --context-menu-form --short-initial.");
    if (caseName == "slider-values" && childArguments is not ["--slider-form"])
        return UsageError("The slider-values case requires the opted-in --slider-form sample.");
    if ((caseName is "data-grid-editing" or "data-grid-double-click" or "data-grid-empty-exit" or "data-grid-locks") &&
        childArguments is not ["--data-grid-form"])
        return UsageError($"The {caseName} case requires -- --data-grid-form.");
    if ((caseName is "data-grid-state" or "data-grid-virtualised-editing") && childArguments.Length != 0)
        return UsageError($"The {caseName} case does not accept child arguments.");
    if (caseName == "property-grid-form" && childArguments is not ["--property-grid-form", "--test-proof"])
        return UsageError("The property-grid-form case requires the opted-in --property-grid-form --test-proof fixture.");
    if (caseName == "collections-acceptance" && childArguments is not ["--collections-acceptance"])
        return UsageError("The collections-acceptance case requires -- --collections-acceptance.");
    if (caseName == "calculator-theme" &&
        !IsWaylandCalculatorUiRoute(runnerArguments[2], childArguments, allowEmpty: true))
        return UsageError("The Linux calculator-theme case accepts no child arguments or --frame gubb with an optional matching --ui html|xaml|csharp selection; the sample selects the Vulkan renderer.");
    if (caseName == "calculator-xp-caption" &&
        !IsWaylandCalculatorUiRoute(runnerArguments[2], childArguments, allowEmpty: false))
        return UsageError("The Linux calculator-xp-caption case requires --frame gubb, with an optional matching --ui html|xaml|csharp selection; the sample selects the Vulkan renderer.");
    if (caseName == "gallery-themes" && childArguments is not ["--combined-themes"])
        return UsageError("The gallery-themes case requires -- --combined-themes.");
    if (caseName == "combined-gallery" && childArguments is not ["--combined-themes"])
        return UsageError("The combined-gallery case requires -- --combined-themes.");
    if (caseName == "held-key-controls" && childArguments is not ["--popup-controls", "--held-key-proof"])
        return UsageError("The held-key-controls case requires -- --popup-controls --held-key-proof.");
    if (caseName is ("xp-caption-actions" or "win7-caption-actions") && childArguments is not ["--combined-themes"])
        return UsageError($"The {caseName} case requires the ordinary -- --combined-themes Wayland sample.");
    if (caseName == "win32-caption-held-theme" && childArguments is not
        ["--combined-themes", "--caption-theme-switch-test-proof"])
        return UsageError("The win32-caption-held-theme case requires -- --combined-themes --caption-theme-switch-test-proof on Wayland.");
    if (caseName == "tool-window-caption" && childArguments is not
        (["--tool-window", "--caption-test-proof", "--theme", "windows7"] or
         ["--tool-window", "--caption-test-proof", "--theme", "xp-blue"] or
         ["--tool-window", "--renderer", "vulkan", "--caption-test-proof", "--theme", "windows7"] or
         ["--tool-window", "--renderer", "vulkan", "--caption-test-proof", "--theme", "xp-blue"]))
        return UsageError("The Wayland tool-window-caption case requires -- --tool-window --caption-test-proof --theme windows7|xp-blue.");
    if (caseName == "xp-win7-controls" && childArguments is not ["--combined-themes"])
        return UsageError("The xp-win7-controls case requires -- --combined-themes.");
    if (caseName == "button-space" && childArguments is not ["--button-semantics"])
        return UsageError("The button-space case requires the opted-in --button-semantics fixture.");
    if (caseName == "button-posted-work" && childArguments is not ["--button-semantics", "--posted-work-proof"])
        return UsageError("The button-posted-work case requires the fixed-theme --button-semantics --posted-work-proof fixture.");
    if (caseName == "tabs-themes" && childArguments is not ["--tabs-themes"])
        return UsageError("The tabs-themes case requires -- --tabs-themes.");
    if (caseName == "tabs-close" && childArguments is not ["--tabs-themes"])
        return UsageError("The tabs-close case requires the opted-in --tabs-themes sample.");
    if (caseName == "colour-picker-channel" && childArguments is not ["--colour-picker-form", "--test-proof"])
        return UsageError("The colour-picker-channel case requires the opted-in --colour-picker-form --test-proof fixture.");
    if (caseName == "gallery-link" && childArguments is not ["--combined-themes"])
        return UsageError("The Wayland gallery-link case requires -- --combined-themes.");
    if (caseName == "text-editor-themes" && childArguments is not ["--text-editor-themes"])
        return UsageError("The text-editor-themes case requires -- --text-editor-themes.");
    if (caseName == "text-editor-middle-scroll" && childArguments is not ["--text-editor-themes", "--vertical-scrollbar-proof"])
        return UsageError("The text-editor-middle-scroll case requires the opted-in long TextEditor fixture.");
    if (caseName == "text-editor-caret-clip")
    {
        bool validArguments = childArguments is ["--text-editor-themes", "--vertical-scrollbar-proof"] or
            ["--text-editor-themes", "--vertical-scrollbar-proof", "--renderer", "software"] or
            ["--text-editor-themes", "--vertical-scrollbar-proof", "--renderer", "opengl"] or
            ["--text-editor-themes", "--vertical-scrollbar-proof", "--renderer", "vulkan"];
        if (!validArguments)
            return UsageError("The Linux text-editor-caret-clip case requires -- --text-editor-themes --vertical-scrollbar-proof [--renderer software|opengl|vulkan].");
        string expectedRenderer = childArguments.Length == 4 ? childArguments[3] : "vulkan";
        testCase = (app, caseToken) => TextEditorCaretClipCase.RunAsync(app, caseToken, expectedRenderer);
    }
    if (caseName == "text-editor-csharp-startup" && childArguments is not (
        ["--text-editor-themes", "--csharp-startup-proof", "light"] or
        ["--text-editor-themes", "--csharp-startup-proof", "dark"] or
        ["--text-editor-themes", "--csharp-startup-proof", "light", "--renderer", "vulkan"] or
        ["--text-editor-themes", "--csharp-startup-proof", "dark", "--renderer", "vulkan"]))
        return UsageError("The Linux text-editor-csharp-startup case requires -- --text-editor-themes --csharp-startup-proof light|dark [--renderer vulkan].");
    if (caseName == "jobs-desk-quantity" && childArguments.Length != 0)
        return UsageError("The jobs-desk-quantity case does not accept child arguments.");
    if (caseName == "jobs-desk-picker" && childArguments.Length != 0)
        return UsageError("The jobs-desk-picker case creates its own temporary quote files and accepts no child arguments.");
    if (caseName == "button-semantics" && childArguments is not ["--button-semantics"] and
        not ["--button-semantics", "--inspection-proof"])
        return UsageError("The button-semantics case requires -- --button-semantics [--inspection-proof].");
    if (caseName == "progress-bar-form" && childArguments is not ["--progress-bar-form"])
        return UsageError("The progress-bar-form case requires -- --progress-bar-form.");
    if (caseName == "clipboard-form" && childArguments is not ["--clipboard-form"])
        return UsageError("The clipboard-form case requires -- --clipboard-form.");
    if (caseName == "sample-startup" && string.Equals(Path.GetFileName(runnerArguments[2]), "Gubb.Playground.Wayland", StringComparison.OrdinalIgnoreCase))
        return UsageError("The Playground ordinary route can open multiple windows; use catalogue-startup with a supported single-window mode.");
    if (caseName == "catalogue-startup")
    {
        if (childArguments.Length != 1) return UsageError("The catalogue-startup case accepts exactly one checked-in Wayland catalogue mode.");
        PlaygroundSample? sample = PlaygroundSample.Samples.SingleOrDefault(candidate => candidate.Mode == childArguments[0]);
        if (sample is null || !sample.Wayland || sample.Group == "redirected" || sample.Mode is "--app-vulkan" or "--two-windows" or "--post-result" or "--block-form")
            return UsageError($"'{childArguments[0]}' is not a supported Wayland catalogue startup mode.");
    }
    var options = new GubbTestOptions { Arguments = childArguments };
    if (isLinuxX11Case)
    {
        if (GetLinuxDesktopHost() != "X11")
            return UsageError($"The {caseName} case requires a native X11 desktop session.");
        sharedTestCaseRun = true;
        run = async token =>
        {
            GubbTestReceipt receipt = await GubbTest.RunAsync(runnerArguments[2], testCase!, options, token);
            if (receipt.Outcome != "passed" || receipt.Window is not
                { Host: "X11", Handle: 0 } || receipt.X11Window is not { WindowId: > 0, KeyboardFocused: true } ||
                receipt.ChildExitCode != 0 || receipt.ForcedTermination || !receipt.CloseRequested ||
                receipt.CleanupErrors.Count != 0)
            {
                var error = new InvalidDataException($"The {caseName} case did not finish with the authenticated X11 window closed normally.");
                GubbTest.AttachReceipt(error, receipt);
                throw error;
            }
            return receipt;
        };
    }
    else if (caseName == "calculator" && GetLinuxDesktopHost() == "X11")
    {
        if (!TryGetX11CalculatorRenderer(childArguments, out string renderer))
            return UsageError("The Calculator X11 run requires --renderer software|opengl|vulkan --frame gubb, with an optional --ui html|xaml|csharp.");
        string expectedRenderer = renderer switch { "software" => "Software", "opengl" => "OpenGL", _ => "Vulkan" };
        sharedTestCaseRun = true;
        run = async token =>
        {
            GubbTestReceipt receipt = await GubbTest.RunAsync(runnerArguments[2], testCase!, options, token);
            if (receipt.Outcome != "passed" || receipt.Window is not
                { Host: "X11", Handle: 0, Frame: "Gubb-drawn" } window || window.Renderer != expectedRenderer ||
                receipt.X11Window is not
                { WindowId: > 0, KeyboardFocused: true, DisplayWidth: > 0, DisplayHeight: > 0 } x11 ||
                x11.WindowWidth != window.PixelWidth || x11.WindowHeight != window.PixelHeight ||
                receipt.ChildExitCode != 0 || receipt.ForcedTermination || !receipt.CloseRequested ||
                receipt.CleanupErrors.Count != 0)
            {
                var error = new InvalidDataException($"The Calculator did not complete its X11 {expectedRenderer}/Gubb-drawn 12 + 7 and 12 × 7 journey and normal close (host={receipt.Window?.Host ?? "none"}, XID={receipt.X11Window?.WindowId.ToString() ?? "none"}, renderer={receipt.Window?.Renderer ?? "none"}, frame={receipt.Window?.Frame ?? "none"}, focused={receipt.X11Window?.KeyboardFocused.ToString() ?? "unknown"}, display={receipt.X11Window?.DisplayWidth.ToString() ?? "none"}x{receipt.X11Window?.DisplayHeight.ToString() ?? "none"}, exit={receipt.ChildExitCode?.ToString() ?? "none"}, close={receipt.CloseRequested}).");
                GubbTest.AttachReceipt(error, receipt);
                throw error;
            }
            return receipt;
        };
    }
    else if (caseName == "combo-box-popup")
        run = token => ComboBoxPopupCase.RunAsync(runnerArguments[2], token, heldKey);
    else if (caseName == "context-menu-overflow")
        run = token => ContextMenuOverflowCase.RunAsync(runnerArguments[2], childArguments, null, token);
    else if (caseName == "tabs-close")
        run = token => TabsThemesCase.RunCloseAsync(runnerArguments[2], token);
    else if (caseName == "slider-values")
    {
        sharedTestCaseRun = true;
        run = async token =>
        {
            GubbTestReceipt receipt = await GubbTest.RunAsync(runnerArguments[2], testCase!, options, token);
            SliderValueCase.RequireMaximumArrowDelivered(receipt);
            return receipt;
        };
    }
    else if (caseName is "sample-startup" or "catalogue-startup")
        run = token => SampleStartupCase.RunAsync(runnerArguments[2], childArguments,
            GetLinuxDesktopHost(), token);
    else if (caseName == "data-grid-state")
        run = token => DataGridStateCase.RunAsync(runnerArguments[2], token);
    else if (caseName == "data-grid-virtualised-editing")
        run = token => DataGridVirtualisedEditingCase.RunAsync(runnerArguments[2], EmitReceipt, token, wayland: true);
    else if (caseName == "property-grid-form")
        run = token => PropertyGridFormCase.RunAsync(runnerArguments[2], options, token);
    else if (caseName == "calculator-theme")
        run = async token =>
        {
            GubbTestReceipt receipt = await GubbTest.RunAsync(runnerArguments[2], RunCalculatorThemeAsync, options, token);
            VerifyCalculatorStartup(receipt);
            if (receipt.Window is not { Host: "Wayland", Handle: 0, Renderer: "Vulkan" } window ||
                childArguments.Contains("--frame", StringComparer.Ordinal) &&
                !window.Frame.StartsWith("Gubb-drawn", StringComparison.Ordinal))
            {
                var error = new InvalidDataException("The calculator-theme case requires the shared Calculator route on Vulkan and checks a Gubb-drawn frame when --frame gubb was requested.");
                GubbTest.AttachReceipt(error, receipt);
                throw error;
            }
            return receipt;
        };
    else if (caseName == "calculator-xp-caption")
    {
        GubbTestWindowGeometry? initialGeometry = null;
        run = async token =>
        {
            GubbTestReceipt receipt = await GubbTest.RunAsync(runnerArguments[2], async (app, caseToken) =>
            {
                GubbTestWindowGeometry geometry = await app.MainWindow.ReadGeometryAsync(caseToken);
                if (geometry.Host != "Wayland" ||
                    !geometry.Frame.StartsWith("Gubb-drawn", StringComparison.Ordinal) || geometry.Handle != 0 ||
                    geometry.Renderer != "Vulkan" || geometry.ProcessId == 0 ||
                    geometry.ThemeAppearance != "Dark")
                    throw new InvalidOperationException($"Expected the authenticated Wayland Calculator's Gubb Vivid dark appearance; observed host={geometry.Host}, frame={geometry.Frame}, renderer={geometry.Renderer}, handle={geometry.Handle}, appearance={geometry.ThemeAppearance ?? "unreported"}.");
                initialGeometry = geometry;
                await CalculatorXpCaptionCase.RunAsync(app, caseToken, requireXpCaptionGeometry: true);
            }, options, token);
            VerifyCalculatorStartup(receipt);
            GubbTestStep? close = receipt.Steps.LastOrDefault(step => step.Action == "physically activate Gubb-drawn Close button");
            if (receipt.Outcome != "passed" || receipt.Window is not { Host: "Wayland", Handle: 0, Renderer: "Vulkan" } window ||
                !window.Frame.StartsWith("Gubb-drawn", StringComparison.Ordinal) ||
                receipt.ChildExitCode != 0 || receipt.ForcedTermination || !receipt.CloseRequested || !receipt.UserCloseRequested ||
                receipt.CleanupErrors.Count != 0 || initialGeometry is not { } initial || window.Id != initial.Id ||
                receipt.ChildProcessId != initial.ProcessId ||
                close is not { Phase: "complete", Status: "physical-user-close-requested", AttemptedInputEvents: 2, InsertedInputEvents: 2 })
            {
                var error = new InvalidDataException("The Wayland Calculator XP-caption case did not show the selected startup appearance, current frame actions and normal shell shutdown.");
                GubbTest.AttachReceipt(error, receipt);
                throw error;
            }
            return receipt;
        };
    }
    else if (caseName == "xp-win7-controls")
        run = async token =>
        {
            GubbTestReceipt receipt = await GubbTest.RunAsync(runnerArguments[2], testCase!, options, token);
            if (receipt.Outcome != "passed" ||
                receipt.Window is not { Host: "Wayland", Handle: 0, Renderer: "Vulkan" } window ||
                !window.Frame.StartsWith("Gubb-drawn", StringComparison.Ordinal) ||
                receipt.ChildExitCode != 0 || receipt.ForcedTermination || !receipt.CloseRequested ||
                receipt.UserCloseRequested || receipt.CleanupErrors.Count != 0)
            {
                var error = new InvalidDataException("The xp-win7-controls receipt did not show the shared control journey on the normal Wayland Vulkan/Gubb-drawn route followed by a clean close.");
                GubbTest.AttachReceipt(error, receipt);
                throw error;
            }
            return receipt;
        };
    else if (caseName is "xp-caption-actions" or "win7-caption-actions" or "win32-caption-held-theme")
    {
        Func<GubbTestApp, CancellationToken, Task> captionJourney = testCase!;
        var captionOptions = new GubbTestOptions { Arguments = childArguments };
        run = async token =>
        {
            GubbTestWindowGeometry? initialGeometry = null;
            GubbTestReceipt receipt = await GubbTest.RunAsync(runnerArguments[2], async (app, caseToken) =>
            {
                GubbTestWindowGeometry geometry = await app.MainWindow.ReadGeometryAsync(caseToken);
                if (geometry.Host != "Wayland" || !geometry.Frame.StartsWith("Gubb-drawn", StringComparison.Ordinal) || geometry.Handle != 0 ||
                    geometry.Renderer != "Vulkan" || geometry.ProcessId == 0 || geometry.ContentWidth <= 900)
                    throw new InvalidOperationException($"Expected a focused Wayland Vulkan/Gubb-drawn main surface with resize headroom; observed host={geometry.Host}, frame={geometry.Frame}, renderer={geometry.Renderer}, handle={geometry.Handle}, width={geometry.ContentWidth}.");
                initialGeometry = geometry;
                await captionJourney(app, caseToken);
            }, captionOptions, token);
            GubbTestStep? resize = receipt.Steps.LastOrDefault(step => step.Action == "resize main window from right edge");
            GubbTestStep? physicalClose = receipt.Steps.LastOrDefault(step => step.Action == "physically activate Gubb-drawn Close button");
            bool heldTheme = caseName == "win32-caption-held-theme";
            bool validClose = physicalClose is { Phase: "complete", Status: "physical-user-close-requested",
                AttemptedInputEvents: 2, InsertedInputEvents: 2 };
            if (receipt.Outcome != "passed" || receipt.Window is not { Host: "Wayland", Handle: 0, Renderer: "Vulkan" } observed ||
                !observed.Frame.StartsWith("Gubb-drawn", StringComparison.Ordinal) ||
                receipt.ChildExitCode != 0 || receipt.ForcedTermination || !receipt.CloseRequested || !receipt.UserCloseRequested ||
                receipt.CleanupErrors.Count != 0 || initialGeometry is not { } initial ||
                observed.Id != initial.Id || receipt.ChildProcessId != initial.ProcessId ||
                heldTheme && !validClose || !heldTheme &&
                (resize is not { Phase: "complete", Status: "resized", AttemptedInputEvents: 2, InsertedInputEvents: 2 } ||
                 resize.ExpectedWindowHandle is not null || resize.ExpectedProcessId != receipt.ChildProcessId || !validClose))
            {
                var error = new InvalidDataException($"The {caseName} receipt did not show the selected Wayland caption journey and normal shell shutdown.");
                GubbTest.AttachReceipt(error, receipt);
                throw error;
            }
            return receipt;
        };
    }
    else if (caseName == "tool-window-caption")
    {
        string expectedTheme = childArguments[^1];
        var toolWindowOptions = new GubbTestOptions { Arguments = childArguments };
        run = async token =>
        {
            GubbTestWindowGeometry? initialGeometry = null;
            GubbTestReceipt receipt = await GubbTest.RunAsync(runnerArguments[2], async (app, caseToken) =>
            {
                initialGeometry = await app.MainWindow.ReadGeometryAsync(caseToken);
                await ToolWindowCaptionCase.RunAsync(app, expectedTheme, "Vulkan", caseToken);
            }, toolWindowOptions, token);
            GubbTestStep? physicalClose = receipt.Steps.LastOrDefault(step => step.Action == "physically activate Gubb-drawn Close button");
            if (receipt.Outcome != "passed" || receipt.Window is not { Host: "Wayland", Handle: 0, Renderer: "Vulkan" } window ||
                !window.Frame.StartsWith("Gubb-drawn", StringComparison.Ordinal) ||
                receipt.ChildExitCode != 0 || receipt.ForcedTermination || !receipt.CloseRequested || !receipt.UserCloseRequested ||
                receipt.CleanupErrors.Count != 0 || initialGeometry is not { } initial || initial.Id != window.Id ||
                initial.ProcessId != receipt.ChildProcessId ||
                physicalClose is not { Phase: "complete", Status: "physical-user-close-requested", AttemptedInputEvents: 2, InsertedInputEvents: 2 })
            {
                var error = new InvalidDataException("The Wayland tool-window caption receipt did not show an authenticated Close action and normal owner shutdown.");
                GubbTest.AttachReceipt(error, receipt);
                throw error;
            }
            return receipt;
        };
    }
    else if (caseName == "quote-tooltip")
        run = async token =>
        {
            GubbTestReceipt receipt = await GubbTest.RunAsync(runnerArguments[2], ToolTipCase.RunAsync, options, token);
            if (receipt.Window is not { Host: "Wayland", Handle: 0 })
            {
                var error = new InvalidOperationException($"Expected an authenticated Wayland tool-tip window; observed host={receipt.Window?.Host ?? "none"}, handle={receipt.Window?.Handle.ToString() ?? "none"}.");
                GubbTest.AttachReceipt(error, receipt);
                throw error;
            }
            return receipt;
        };
    else if (caseName == "message-box")
        run = token => MessageBoxCase.RunAsync(runnerArguments[2], EmitReceipt, token, wayland: true,
            directChildProof: childArguments.Contains("--direct-child-proof", StringComparer.Ordinal));
    else if (caseName == "text-editor-shared-picker")
        run = token => TextEditorSharedPickerCase.RunAsync(runnerArguments[2], token, wayland: true);
    else if (caseName == "jobs-desk-picker")
        run = token => JobsDeskFilePickerCase.RunAsync(runnerArguments[2], token, wayland: true);
    else if (caseName == "text-editor-multiple-picker")
        run = token => TextEditorSharedPickerCase.RunMultiplePickerAsync(runnerArguments[2], token, wayland: true);
    else if (caseName == "workbench")
        run = token => WorkbenchCase.RunAsync(runnerArguments[2], token, wayland: true);
    else if (caseName == "text-editor-csharp-startup")
        run = token => RunTextEditorCSharpStartupAsync(runnerArguments[2], childArguments, wayland: true, token);
    else
    {
        sharedTestCaseRun = true;
        run = token => GubbTest.RunAsync(runnerArguments[2], testCase!, options, token);
    }
}
else if (caseName == "window-screenshot")
{
    bool activate = runnerArguments[^1] == "--activate";
    if (activate)
        runnerArguments = runnerArguments[..^1];
    if (runnerArguments is not ["window-screenshot", "--app", var screenshotAppPath, "--output", var outputPath])
        return UsageError("Use window-screenshot --app <published-exe> --output <file.png> [--activate] [-- <child-arguments...>].");
    run = token => WindowScreenshotCase.RunAsync(screenshotAppPath, outputPath, childArguments, token, activate);
}
else if (runnerArguments is [_, "--app", var executable])
{
    if (string.IsNullOrWhiteSpace(executable))
        return UsageError("--app requires the published Windows executable path.");
    if (caseName is "renderer-images" or "renderer-gradients")
    {
        string workload = caseName == "renderer-images" ? "images" : "gradients";
        if (childArguments is not ["--renderer-workload", var selectedWorkload, "--renderer", var renderer] ||
            selectedWorkload != workload || renderer is not ("gdi" or "vulkan"))
            return UsageError($"The {caseName} case requires -- --renderer-workload {workload} --renderer gdi|vulkan.");
    }
    if (caseName == "css-effects")
    {
        if (childArguments is not ["--css-blur-form", "--renderer", "gdi" or "software" or "d3d11" or "d3d12" or "opengl" or "vulkan"])
            return UsageError("The css-effects case requires -- --css-blur-form --renderer gdi|software|d3d11|d3d12|opengl|vulkan.");
    }
    if (caseName == "data-grid-locks" && childArguments is not ["--data-grid-form"])
        return UsageError("The data-grid-locks case requires the opted-in --data-grid-form fixture.");

    if (caseName == "data-grid-double-click" && childArguments is not ["--data-grid-form"])
        return UsageError("The data-grid-double-click case requires the opted-in --data-grid-form fixture.");

    if (caseName == "data-grid-empty-exit" && childArguments is not ["--data-grid-form"])
        return UsageError("The data-grid-empty-exit case requires -- --data-grid-form.");

    if (caseName == "text-editor-caret-clip" && childArguments is not (
        ["--text-editor-themes", "--vertical-scrollbar-proof", "--renderer", "gdi"] or
        ["--text-editor-themes", "--vertical-scrollbar-proof", "--renderer", "software"] or
        ["--text-editor-themes", "--vertical-scrollbar-proof", "--renderer", "d3d11"] or
        ["--text-editor-themes", "--vertical-scrollbar-proof", "--renderer", "d3d12"] or
        ["--text-editor-themes", "--vertical-scrollbar-proof", "--renderer", "opengl"] or
        ["--text-editor-themes", "--vertical-scrollbar-proof", "--renderer", "vulkan"]))
        return UsageError("The text-editor-caret-clip case requires -- --text-editor-themes --vertical-scrollbar-proof --renderer gdi|software|d3d11|d3d12|opengl|vulkan.");
    if (caseName == "text-editor-caret-clip")
    {
        string renderer = childArguments[3];
        testCase = (app, caseToken) => TextEditorCaretClipCase.RunAsync(app, caseToken, renderer);
    }
    if (caseName == "rounded-renderer-pixels" && childArguments is not (
        ["--rounded-renderer-proof", "--renderer", "gdi"] or
        ["--rounded-renderer-proof", "--renderer", "software"] or
        ["--rounded-renderer-proof", "--renderer", "d3d11"] or
        ["--rounded-renderer-proof", "--renderer", "d3d12"] or
        ["--rounded-renderer-proof", "--renderer", "opengl"] or
        ["--rounded-renderer-proof", "--renderer", "vulkan"]))
        return UsageError("The rounded-renderer-pixels case requires -- --rounded-renderer-proof --renderer gdi|software|d3d11|d3d12|opengl|vulkan.");

    if (caseName == "focus-outline-alpha" && childArguments is not (
        ["--rounded-renderer-focus-alpha-proof", "--renderer", "gdi"] or
        ["--rounded-renderer-focus-alpha-proof", "--renderer", "vulkan"]))
        return UsageError("The focus-outline-alpha case requires -- --rounded-renderer-focus-alpha-proof --renderer gdi|vulkan.");

    if (caseName == "tabs-close" && childArguments is not ["--tabs-themes"])
        return UsageError("The tabs-close case requires the opted-in --tabs-themes sample.");

    if (caseName == "gallery-link" && childArguments is not ["--combined-themes", "--renderer", "gdi", "--frame", "gubb"])
        return UsageError("The gallery-link case requires -- --combined-themes --renderer gdi --frame gubb.");

    if (caseName == "gallery-split" && childArguments is not ["--combined-themes", "--renderer", "gdi", "--frame", "gubb"])
        return UsageError("The Win32 gallery-split case requires -- --combined-themes --renderer gdi --frame gubb.");

    if (caseName is ("xp-caption-actions" or "win7-caption-actions" or "win7-caption-minimise" or "xp-win7-controls") &&
        childArguments is not (["--combined-themes", "--renderer", "gdi", "--frame", "gubb"] or
            ["--combined-themes", "--renderer", "vulkan", "--frame", "gubb"]))
        return UsageError($"The {caseName} case requires -- --combined-themes --renderer gdi|vulkan --frame gubb.");
    if (caseName == "tool-window-caption" &&
        childArguments is not (["--tool-window", "--caption-test-proof", "--theme", "windows7"] or
            ["--tool-window", "--caption-test-proof", "--theme", "xp-blue"] or
            ["--tool-window", "--renderer", "gdi", "--caption-test-proof", "--theme", "windows7"] or
            ["--tool-window", "--renderer", "gdi", "--caption-test-proof", "--theme", "xp-blue"] or
            ["--tool-window", "--renderer", "vulkan", "--caption-test-proof", "--theme", "windows7"] or
            ["--tool-window", "--renderer", "vulkan", "--caption-test-proof", "--theme", "xp-blue"]))
        return UsageError("The tool-window-caption case requires -- --tool-window [--renderer gdi|vulkan] --caption-test-proof --theme windows7|xp-blue.");

    if (caseName == "button-space" && childArguments is not ["--button-semantics"])
        return UsageError("The button-space case requires the opted-in --button-semantics fixture.");

    if (caseName == "calculator-theme" && childArguments.Length != 0 &&
        !IsWindowsCalculatorUiRoute(executable, childArguments))
        return UsageError("The calculator-theme case requires --renderer gdi|vulkan --frame gubb with an optional matching --ui html|xaml|csharp selection.");
    if (caseName == "calculator-xp-caption" && !IsWindowsCalculatorUiRoute(executable, childArguments))
        return UsageError($"The {caseName} case requires --renderer gdi|vulkan --frame gubb with an optional matching --ui html|xaml|csharp selection.");

    if (caseName == "calendar-date" && childArguments is not ["--html-form", "--date-picker-proof"])
        return UsageError("The calendar-date case requires the opted-in --html-form --date-picker-proof fixture.");

    if (caseName == "picker-fields" && childArguments is not ["--time-picker-form", "--test-proof"])
        return UsageError("The picker-fields case requires the opted-in --time-picker-form --test-proof fixture.");

    if (caseName is "textarea-key" && childArguments is not ["--textarea"])
        return UsageError("The textarea-key case requires the opted-in --textarea fixture.");

    if (caseName is "gallery-themes" && childArguments is not ["--combined-themes"])
        return UsageError("The gallery-themes case requires -- --combined-themes.");

    if (caseName == "colour-picker-channel" && childArguments is not ["--colour-picker-form", "--test-proof"])
        return UsageError("The colour-picker-channel case requires the opted-in --colour-picker-form --test-proof fixture.");

    if (caseName == "collections-acceptance" && childArguments is not ["--collections-acceptance"])
        return UsageError("The collections-acceptance case requires the opted-in --collections-acceptance fixture.");


    if (caseName == "property-grid-form" && childArguments is not ["--property-grid-form", "--test-proof"])
        return UsageError("The property-grid-form case requires the opted-in --property-grid-form --test-proof fixture.");


    if (caseName == "quote-tooltip" && childArguments is not
        (["--quote-form", "--tooltip-test-proof"] or
         ["--quote-form", "--tooltip-test-proof", "--renderer", "gdi"] or
         ["--quote-form", "--tooltip-test-proof", "--renderer", "vulkan"]))
        return UsageError("The quote-tooltip case requires the opted-in --quote-form --tooltip-test-proof fixture [--renderer gdi|vulkan].");

    if (caseName == "designer-calculator-startup" && !DesignerCalculatorStartupCase.TryValidateArguments(executable, childArguments, out string? startupError))
        return UsageError(startupError!);
    if (caseName == "designer-document-startup" && !DesignerDocumentStartupCase.TryValidateArguments(executable, childArguments, out string? documentStartupError))
        return UsageError(documentStartupError!);
    if (caseName == "designer-startup-recovery" && !DesignerStartupRecoveryCase.TryValidateArguments(executable, childArguments, out string? recoveryError))
        return UsageError(recoveryError!);
    if (caseName == "designer-partial-source-save" && !DesignerPartialSourceSaveCase.TryValidateArguments(executable, childArguments, out string? partialSourceError))
        return UsageError(partialSourceError!);
    if (caseName == "designer-partial-placement-refresh" && !DesignerPartialPlacementRefreshCase.TryValidateArguments(executable, childArguments, out string? partialPlacementError))
        return UsageError(partialPlacementError!);
    if (caseName == "designer-shipping-properties" && !DesignerShippingPropertiesCase.TryValidateArguments(executable, childArguments, out string? shippingPropertiesError))
        return UsageError(shippingPropertiesError!);
    if ((caseName is "designer-workspace" or "designer-workspace-controls" or "designer-workspace-toolbox-enter" or "designer-workspace-toolbox-rating" or "designer-id-rename") &&
        (childArguments.Length != 0 || !DesignerCaseSupport.IsDesignerExecutable(executable)))
        return UsageError($"The {caseName} case requires Gubb.Designer and accepts no child arguments.");

    if (caseName == "designer-run-autofocus" &&
        (!DesignerCaseSupport.IsDesignerExecutable(executable) || childArguments.Length != 0))
        return UsageError("The designer-run-autofocus case requires Gubb.Designer and accepts no child arguments.");
    if (caseName == "designer-run-compiled" &&
        (!DesignerCaseSupport.IsDesignerExecutable(executable) ||
         childArguments is not ["--run", var compiledPath] || !Path.IsPathFullyQualified(compiledPath) ||
         !string.Equals(Path.GetExtension(compiledPath), ".gubb", StringComparison.OrdinalIgnoreCase) ||
         !File.Exists(compiledPath)))
        return UsageError("The designer-run-compiled case requires Gubb.Designer and -- --run <absolute-existing-file.gubb>.");
    if (caseName == "sample-startup" && string.Equals(Path.GetFileNameWithoutExtension(executable), "Gubb.Playground.Win32", StringComparison.OrdinalIgnoreCase))
        return UsageError("The Playground ordinary route can open multiple windows; use catalogue-startup with a supported single-window mode.");

    if (caseName == "catalogue-startup")
    {
        if (childArguments.Length != 1) return UsageError("The catalogue-startup case accepts exactly one checked-in Win32 catalogue mode.");
        PlaygroundSample? sample = PlaygroundSample.Samples.SingleOrDefault(candidate => candidate.Mode == childArguments[0]);
        if (sample is null || !sample.Win32 || sample.Group == "redirected" || sample.Mode is "--app-vulkan" or "--two-windows" or "--post-result")
            return UsageError($"'{childArguments[0]}' is not a supported Win32 catalogue startup mode.");
    }

    if (caseName == "status-bar-band" && childArguments is not
        (["--status-bar-band-form", "--min", "both"] or
         ["--status-bar-band-form", "--min", "both", "--renderer", "gdi"] or
         ["--status-bar-band-form", "--min", "both", "--renderer", "vulkan"] or
         ["--status-bar-band-form", "--min", "both", "--resize-proof-headroom"] or
         ["--status-bar-band-form", "--min", "both", "--resize-proof-headroom", "--renderer", "gdi"] or
         ["--status-bar-band-form", "--min", "both", "--resize-proof-headroom", "--renderer", "vulkan"]))
        return UsageError("The status-bar-band case requires --status-bar-band-form --min both [--resize-proof-headroom] [--renderer vulkan|gdi].");

    if (caseName == "counter")
    {
        sharedTestCaseRun = true;
        var options = new GubbTestOptions { Arguments = childArguments, AllowInitialCaptionClick = true };
        run = token => GubbTest.RunAsync(executable, async (app, caseToken) =>
        {
            await testCase!(app, caseToken);
            await app.MainWindow.CloseAsync(caseToken);
        }, options, token);
    }
    else if (caseName == "designer-linked-css")
    {
        if (childArguments.Length != 0)
            return UsageError("The designer-linked-css case does not accept child arguments.");
        run = token => DesignerLinkedCssCase.RunAsync(executable, EmitReceipt, token);
    }
    else if (caseName == "designer-model-reopen")
    {
        if (childArguments is not [] and not ["--bound-grid"])
            return UsageError("The designer-model-reopen case accepts no child arguments or --bound-grid.");
        bool boundGrid = childArguments is ["--bound-grid"];
        run = token => DesignerModelReopenCase.RunAsync(executable, EmitReceipt, token, boundGrid);
    }
    else if (caseName == "designer-source-models")
    {
        if (childArguments.Length != 0)
            return UsageError("The designer-source-models case does not accept child arguments.");
        run = token => DesignerSourceModelsCase.RunAsync(executable, EmitReceipt, token);
    }
    else if (caseName is "designer-source-models-invalid-checkbox" or "designer-source-models-invalid-combobox")
    {
        if (childArguments.Length != 0)
            return UsageError($"The {caseName} case does not accept child arguments.");
        run = caseName == "designer-source-models-invalid-checkbox"
            ? token => DesignerSourceModelsCase.RunInvalidCheckboxAsync(executable, token)
            : token => DesignerSourceModelsCase.RunInvalidComboBoxAsync(executable, token);
    }
    else if (caseName == "designer-id-rename")
    {
        run = token => DesignerWorkspaceCase.RunIdRenameAsync(executable, token);
    }
    else if (caseName is "designer-workspace" or "designer-workspace-controls")
    {
        run = caseName == "designer-workspace"
            ? token => DesignerWorkspaceCase.RunAsync(executable, token)
            : token => DesignerWorkspaceCase.RunControlsAsync(executable, token);
    }
    else if (caseName == "designer-workspace-toolbox-enter")
    {
        run = token => DesignerWorkspaceCase.RunToolboxEnterAsync(executable, token);
    }
    else if (caseName == "designer-workspace-toolbox-rating")
    {
        run = token => DesignerWorkspaceCase.RunToolboxRatingAsync(executable, EmitReceipt, token);
    }
    else if (caseName == "win7-caption-minimise")
    {
        string expectedRenderer = childArguments[2] == "gdi" ? "GDI" : "Vulkan";
        var options = new GubbTestOptions
        {
            Arguments = childArguments,
            AllowInitialCaptionClick = true
        };
        run = async token =>
        {
            GubbTestWindowGeometry? initialGeometry = null;
            GubbTestReceipt receipt = await GubbTest.RunAsync(executable, async (app, caseToken) =>
            {
                GubbTestWindowGeometry geometry = await app.MainWindow.ReadGeometryAsync(caseToken);
                if (geometry.Host != "Win32" || geometry.Frame != "Gubb-drawn" || geometry.Renderer != expectedRenderer ||
                    geometry.Handle == 0 || geometry.ContentWidth <= 0 || geometry.ContentHeight <= 0 ||
                    geometry.PixelWidth <= 0 || geometry.PixelHeight <= 0)
                    throw new InvalidOperationException($"Expected positive initial Win32/Gubb-drawn geometry on {expectedRenderer}; observed host={geometry.Host}, frame={geometry.Frame}, renderer={geometry.Renderer}.");
                initialGeometry = geometry;
                await CaptionActionsCase.RunWindows7MinimiseAsync(app, caseToken);
            }, options, token);
            GubbTestStep? minimise = receipt.Steps.LastOrDefault();
            if (receipt.Outcome != "passed" || receipt.Window is not { Host: "Win32", Frame: "Gubb-drawn" } observed ||
                observed.Renderer != expectedRenderer || initialGeometry is not { } initial ||
                observed.Id != initial.Id || observed.Handle != initial.Handle || receipt.ChildProcessId != initial.ProcessId || receipt.ChildExitCode != 0 ||
                receipt.ForcedTermination || !receipt.CloseRequested || receipt.UserCloseRequested || receipt.CleanupErrors.Count != 0 ||
                minimise is not { Action: "physically activate exact Gubb-drawn Minimise button", Phase: "complete", Status: "caption-minimise-verified", AttemptedInputEvents: 2, InsertedInputEvents: 2 })
            {
                var error = new InvalidDataException("The Windows 7 Minimise receipt did not show a completed Minimise action on the original Win32 window followed by normal WM_CLOSE teardown.");
                GubbTest.AttachReceipt(error, receipt);
                throw error;
            }
            return receipt;
        };
    }
    else if (caseName == "tool-window-caption")
    {
        string expectedTheme = childArguments[^1];
        string expectedRenderer = childArguments.Contains("gdi", StringComparer.Ordinal) ? "GDI" : "Vulkan";
        var options = new GubbTestOptions { Arguments = childArguments, AllowInitialCaptionClick = true };
        run = async token =>
        {
            GubbTestWindowGeometry? initialGeometry = null;
            GubbTestReceipt receipt = await GubbTest.RunAsync(executable,
                async (app, caseToken) =>
                {
                    initialGeometry = await app.MainWindow.ReadGeometryAsync(caseToken);
                    await ToolWindowCaptionCase.RunAsync(app, expectedTheme, expectedRenderer, caseToken);
                }, options, token);
            GubbTestStep? physicalClose = receipt.Steps.LastOrDefault(step => step.Action == "physically activate Gubb-drawn Close button");
            if (receipt.Outcome != "passed" || receipt.Window is not { Host: "Win32", Frame: "Gubb-drawn", Title: "Gubb Palette" } window ||
                window.Renderer != expectedRenderer ||
                receipt.ChildExitCode != 0 || receipt.ForcedTermination || receipt.CloseRequested || !receipt.UserCloseRequested || receipt.CleanupErrors.Count != 0 ||
                initialGeometry is not { } initial || initial.Id != window.Id || initial.Handle != window.Handle || initial.ProcessId != receipt.ChildProcessId ||
                physicalClose is not { Phase: "complete", Status: "physical-user-close-requested", AttemptedInputEvents: 2, InsertedInputEvents: 2 })
            {
                var error = new InvalidDataException($"The compact owned {expectedTheme} palette receipt was incomplete or did not close the owner normally.");
                GubbTest.AttachReceipt(error, receipt);
                throw error;
            }
            return receipt;
        };
    }
    else if (caseName is "xp-caption-actions" or "win7-caption-actions" or "win32-caption-held-theme")
    {
        string expectedRenderer = childArguments[2] == "gdi" ? "GDI" : "Vulkan";
        Func<GubbTestApp, CancellationToken, Task> captionJourney = testCase!;
        var options = new GubbTestOptions
        {
            Arguments = childArguments,
            PlaceInPrimaryLeftThird = placeInPrimaryLeftThird,
            AllowInitialCaptionClick = true
        };
        run = async token =>
        {
            GubbTestWindowGeometry? initialGeometry = null;
            GubbTestReceipt receipt = await GubbTest.RunAsync(executable, async (app, caseToken) =>
            {
                GubbTestWindowGeometry geometry = await app.MainWindow.ReadGeometryAsync(caseToken);
                if (geometry.Host != "Win32" || geometry.Frame != "Gubb-drawn" || geometry.Renderer != expectedRenderer ||
                    geometry.Handle == 0 || geometry.ContentWidth <= 900 || geometry.ContentHeight <= 0)
                    throw new InvalidOperationException($"Expected initial Win32/Gubb-drawn geometry on {expectedRenderer}; observed host={geometry.Host}, frame={geometry.Frame}, renderer={geometry.Renderer}.");
                initialGeometry = geometry;
                await captionJourney(app, caseToken);
            }, options, token);
            GubbTestStep? resize = receipt.Steps.LastOrDefault(step => step.Action == "resize main window from right edge");
            GubbTestStep? physicalClose = receipt.Steps.LastOrDefault(step => step.Action == "physically activate Gubb-drawn Close button");
            if (caseName == "win32-caption-held-theme")
            {
                if (receipt.Outcome != "passed" || receipt.Window is not { Host: "Win32", Frame: "Gubb-drawn" } heldWindow ||
                    heldWindow.Renderer != expectedRenderer || receipt.ChildExitCode != 0 || receipt.ForcedTermination ||
                    receipt.CloseRequested || !receipt.UserCloseRequested || receipt.CleanupErrors.Count != 0 || initialGeometry is not { } heldInitial ||
                    physicalClose is not { Phase: "complete", Status: "physical-user-close-requested", AttemptedInputEvents: 2, InsertedInputEvents: 2 } ||
                    heldInitial.Id != heldWindow.Id || heldInitial.Handle != heldWindow.Handle || heldInitial.ProcessId != receipt.ChildProcessId)
                {
                    var error = new InvalidDataException("The held-caption receipt was incomplete or did not show a clean physical close.");
                    GubbTest.AttachReceipt(error, receipt);
                    throw error;
                }
                return receipt;
            }
            if (receipt.Outcome != "passed" || receipt.Window is not { Host: "Win32", Frame: "Gubb-drawn" } window ||
                window.Renderer != expectedRenderer || receipt.ChildExitCode != 0 || receipt.ForcedTermination ||
                receipt.CloseRequested || !receipt.UserCloseRequested || initialGeometry is not { } initial ||
                initial.Id != window.Id || initial.Handle != window.Handle ||
                resize is not { Phase: "complete", Status: "resized", AttemptedInputEvents: 2, InsertedInputEvents: 2 } ||
                resize.ExpectedWindowHandle != window.Handle || resize.ExpectedProcessId != receipt.ChildProcessId ||
                physicalClose is not { Phase: "complete", Status: "physical-user-close-requested", AttemptedInputEvents: 2, InsertedInputEvents: 2 })
            {
                var error = new InvalidDataException($"The {caseName} receipt was incomplete or did not match the requested Win32 renderer and Gubb frame.");
                GubbTest.AttachReceipt(error, receipt);
                throw error;
            }
            return receipt;
        };
    }
    else if (caseName == "xp-win7-controls")
    {
        string expectedRenderer = childArguments[2] == "gdi" ? "GDI" : "Vulkan";
        var options = new GubbTestOptions
        {
            Arguments = childArguments,
            AllowInitialCaptionClick = true
        };
        run = async token =>
        {
            GubbTestWindowGeometry? initialGeometry = null;
            GubbTestReceipt receipt = await GubbTest.RunAsync(executable, async (app, caseToken) =>
            {
                GubbTestWindowGeometry geometry = await app.MainWindow.ReadGeometryAsync(caseToken);
                if (geometry.Host != "Win32" || geometry.Frame != "Gubb-drawn" || geometry.Renderer != expectedRenderer || geometry.Handle == 0)
                    throw new InvalidOperationException($"Expected initial Win32/Gubb-drawn geometry on {expectedRenderer}; observed host={geometry.Host}, frame={geometry.Frame}, renderer={geometry.Renderer}.");
                initialGeometry = geometry;
                await XpWin7ControlsCase.RunAsync(app, caseToken);
            }, options, token);

            if (receipt.Outcome != "passed" || receipt.Window is not { Host: "Win32", Frame: "Gubb-drawn" } window ||
                window.Renderer != expectedRenderer || initialGeometry is not { } initial ||
                window.Id != initial.Id || window.Handle != initial.Handle || receipt.ChildExitCode != 0 ||
                !receipt.CloseRequested || receipt.UserCloseRequested || receipt.ForcedTermination || receipt.CleanupErrors.Count != 0)
            {
                var error = new InvalidDataException("The xp-win7-controls receipt did not show a clean normal close of the observed Win32 window.");
                GubbTest.AttachReceipt(error, receipt);
                throw error;
            }
            return receipt;
        };
    }
    else if (caseName == "calculator-xp-caption")
    {
        string expectedRenderer = GetCalculatorRenderer(childArguments);
        var options = new GubbTestOptions { Arguments = childArguments, AllowInitialCaptionClick = true };
        run = async token =>
        {
            GubbTestWindowGeometry? initialGeometry = null;
            GubbTestReceipt receipt = await GubbTest.RunAsync(executable, async (app, caseToken) =>
            {
                var window = app.MainWindow;
                GubbTestWindowGeometry geometry = await window.ReadGeometryAsync(caseToken);
                if (geometry.Host != "Win32" || geometry.Frame != "Gubb-drawn" || geometry.Renderer != expectedRenderer ||
                    geometry.Handle == 0 || geometry.ThemeAppearance != "Dark")
                    throw new InvalidOperationException($"Expected Win32/Gubb-drawn Calculator in Gubb Vivid's dark appearance on {expectedRenderer}; observed host={geometry.Host}, frame={geometry.Frame}, renderer={geometry.Renderer}, appearance={geometry.ThemeAppearance ?? "unreported"}.");
                initialGeometry = geometry;
                await CalculatorXpCaptionCase.RunAsync(app, caseToken);
            }, options, token);
            VerifyCalculatorStartup(receipt);
            GubbTestStep? close = receipt.Steps.LastOrDefault(step => step.Action == "physically activate Gubb-drawn Close button");
            if (receipt.Outcome != "passed" || receipt.Window is not { Host: "Win32", Frame: "Gubb-drawn" } observed ||
                observed.Renderer != expectedRenderer || observed.Id != initialGeometry?.Id || observed.Handle != initialGeometry?.Handle ||
                receipt.ChildExitCode != 0 || receipt.ForcedTermination || receipt.CloseRequested || !receipt.UserCloseRequested ||
                close is not { Phase: "complete", Status: "physical-user-close-requested", AttemptedInputEvents: 2, InsertedInputEvents: 2 } ||
                initialGeometry is not { } calculatorInitial || calculatorInitial.ProcessId != receipt.ChildProcessId)
            {
                var error = new InvalidDataException("The Calculator XP caption receipt did not show a normal close of the observed Win32 window.");
                GubbTest.AttachReceipt(error, receipt);
                throw error;
            }
            return receipt;
        };
    }
    else if (caseName == "calculator-theme")
    {
        string expectedRenderer = GetCalculatorRenderer(childArguments);
        var options = new GubbTestOptions { Arguments = childArguments, AllowInitialCaptionClick = true };
        run = async token =>
        {
            GubbTestReceipt receipt = await GubbTest.RunAsync(executable, async (app, caseToken) =>
            {
                GubbTestWindowGeometry geometry = await app.MainWindow.ReadGeometryAsync(caseToken);
                if (geometry.Host != "Win32" || geometry.Frame != "Gubb-drawn" || geometry.Renderer != expectedRenderer ||
                    geometry.Handle == 0 || geometry.ThemeAppearance != "Dark")
                    throw new InvalidOperationException($"Expected Win32/Gubb-drawn Calculator in Gubb Vivid's dark appearance on {expectedRenderer}; observed host={geometry.Host}, frame={geometry.Frame}, renderer={geometry.Renderer}, appearance={geometry.ThemeAppearance ?? "unreported"}.");
                await RunCalculatorThemeAsync(app, caseToken);
            }, options, token);
            VerifyCalculatorStartup(receipt);
            return receipt;
        };
    }
    else if (caseName == "status-bar-band" && childArguments.Contains("--resize-proof-headroom", StringComparer.Ordinal))
    {
        var options = new GubbTestOptions
        {
            Arguments = childArguments,
            PlaceInPrimaryLeftThird = placeInPrimaryLeftThird,
            AllowInitialCaptionClick = true
        };
        run = async token =>
        {
            GubbTestReceipt receipt = await GubbTest.RunAsync(executable, StatusBarBandCase.RunLifecycleAsync, options, token);
            GubbTestStep? resize = receipt.Steps.LastOrDefault(step => step.Action == "resize main window from right edge");
            GubbTestStep? userClose = receipt.Steps.LastOrDefault(step => step.Action == "user close main window");
            if (receipt.Outcome != "passed" || receipt.Window is not { Host: "Win32", Frame: "Gubb-drawn" } window ||
                window.Renderer is not ("GDI" or "Vulkan") || receipt.ChildExitCode != 0 || receipt.ForcedTermination ||
                receipt.CloseRequested || !receipt.UserCloseRequested ||
                resize is not { Phase: "complete", Status: "resized", AttemptedInputEvents: 2, InsertedInputEvents: 2 } ||
                resize.ExpectedWindowHandle != window.Handle || resize.ExpectedProcessId != receipt.ChildProcessId ||
                userClose is not { Phase: "complete", Status: "user-close-requested" } ||
                userClose.ExpectedWindowHandle != window.Handle || userClose.ExpectedProcessId != receipt.ChildProcessId)
            {
                var error = new InvalidDataException("The status-bar resize or in-script normal close receipt was incomplete or inconsistent.");
                GubbTest.AttachReceipt(error, receipt);
                throw error;
            }
            return receipt;
        };
    }
    else if (caseName == "workbench")
    {
        if (childArguments.Length != 0)
            return UsageError("The workbench case does not accept child arguments.");
        run = token => WorkbenchCase.RunAsync(executable, token);
    }
    else if (caseName == "text-editor-shared-picker")
    {
        if (childArguments.Length != 0)
            return UsageError("The text-editor-shared-picker case does not accept child arguments.");
        run = token => TextEditorSharedPickerCase.RunAsync(executable, token);
    }
    else if (caseName == "jobs-desk-picker")
    {
        if (childArguments.Length != 0)
            return UsageError("The jobs-desk-picker case creates its own temporary quote files and accepts no child arguments.");
        run = token => JobsDeskFilePickerCase.RunAsync(executable, token);
    }
    else if (caseName == "text-editor-multiple-picker")
    {
        if (childArguments.Length != 0)
            return UsageError("The text-editor-multiple-picker case does not accept child arguments.");
        run = token => TextEditorSharedPickerCase.RunMultiplePickerAsync(executable, token);
    }
    else if (caseName == "text-editor-csharp-startup")
    {
        bool valid = childArguments is ["--text-editor-themes", "--csharp-startup-proof", "light"] or
            ["--text-editor-themes", "--csharp-startup-proof", "dark"] or
            ["--text-editor-themes", "--csharp-startup-proof", "light", "--renderer", "vulkan"] or
            ["--text-editor-themes", "--csharp-startup-proof", "light", "--renderer", "gdi"] or
            ["--text-editor-themes", "--csharp-startup-proof", "dark", "--renderer", "vulkan"] or
            ["--text-editor-themes", "--csharp-startup-proof", "dark", "--renderer", "gdi"];
        if (!valid) return UsageError("The text-editor-csharp-startup case requires -- --text-editor-themes --csharp-startup-proof light|dark [--renderer vulkan|gdi].");
        run = token => RunTextEditorCSharpStartupAsync(executable, childArguments, wayland: false, token);
    }
    else if (caseName == "slider-values")
    {
        sharedTestCaseRun = true;
        var options = new GubbTestOptions { Arguments = childArguments, AllowInitialCaptionClick = true };
        run = async token =>
        {
            GubbTestReceipt receipt = await GubbTest.RunAsync(executable, testCase!, options, token);
            SliderValueCase.RequireMaximumArrowDelivered(receipt);
            return receipt;
        };
    }
    else if (caseName == "message-box")
    {
        if (childArguments.Length == 0)
            run = token => MessageBoxCase.RunAsync(executable, EmitReceipt, token);
        else if (childArguments is ["--combined-themes", "--message-box-test-proof", "--direct-child-proof"])
            run = token => MessageBoxCase.RunAsync(executable, EmitReceipt, token, directChildProof: true);
        else if (childArguments is ["--combined-themes", "--renderer", "gdi", "--frame", "gubb", "--message-box-test-proof"] or
                 ["--combined-themes", "--renderer", "vulkan", "--frame", "gubb", "--message-box-test-proof"])
            run = token => MessageBoxCase.RunCaptionAsync(executable, childArguments, EmitReceipt, token);
        else
            return UsageError("The message-box case requires no child arguments, or -- --combined-themes --renderer gdi|vulkan --frame gubb --message-box-test-proof.");
    }
    else if (caseName == "property-grid-form")
    {
        var options = new GubbTestOptions { Arguments = childArguments, AllowInitialCaptionClick = true };
        run = token => PropertyGridFormCase.RunAsync(executable, options, token);
    }
    else if (caseName == "tabs-close")
    {
        run = token => TabsThemesCase.RunCloseAsync(executable, token);
    }
    else if (caseName == "data-grid-state")
    {
        if (childArguments.Length != 0)
            return UsageError("The data-grid-state case does not accept child arguments.");
        run = token => DataGridStateCase.RunAsync(executable, token);
    }
    else if (caseName == "data-grid-virtualised-editing")
    {
        if (childArguments.Length != 0)
            return UsageError("The data-grid-virtualised-editing case does not accept child arguments.");
        run = token => DataGridVirtualisedEditingCase.RunAsync(executable, EmitReceipt, token);
    }
    else if (caseName == "combo-box-popup")
    {
        if (childArguments.Length != 0)
            return UsageError("The combo-box-popup case does not accept child arguments.");
        run = token => ComboBoxPopupCase.RunAsync(executable, token, heldKey: false);
    }
    else if (caseName == "context-menu-overflow")
    {
        if (childArguments is not ([] or
            ["--context-menu-form", "--short-initial", "--renderer", "gdi"] or
            ["--context-menu-form", "--short-initial", "--theme", "xp-blue", "--renderer", "gdi"] or
            ["--context-menu-form", "--short-initial", "--theme", "xp-blue", "--renderer", "vulkan"] or
            ["--context-menu-form", "--short-initial", "--theme", "windows7", "--renderer", "gdi"] or
            ["--context-menu-form", "--short-initial", "--theme", "windows7", "--renderer", "vulkan"]))
            return UsageError("The context-menu-overflow case accepts no child arguments, -- --context-menu-form --short-initial --renderer gdi, or --context-menu-form --short-initial --theme xp-blue|windows7 --renderer gdi|vulkan.");
        run = token => ContextMenuOverflowCase.RunAsync(executable, childArguments, contextMenuScreenshotBasePath, token);
    }
    else if (caseName == "quote-tooltip")
    {
        string renderer = childArguments.Length == 4 ? childArguments[3] : "vulkan";
        var options = new GubbTestOptions { Arguments = childArguments, AllowInitialCaptionClick = true };
        run = async token =>
        {
            GubbTestReceipt receipt = await GubbTest.RunAsync(executable, ToolTipCase.RunAsync, options, token);
            string expectedRenderer = renderer == "gdi" ? "GDI" : "Vulkan";
            if (receipt.Window is not { Host: "Win32" } window || window.Renderer != expectedRenderer)
            {
                var error = new InvalidOperationException($"Expected Win32 renderer {expectedRenderer}; observed host={receipt.Window?.Host ?? "none"}, renderer={receipt.Window?.Renderer ?? "none"}.");
                GubbTest.AttachReceipt(error, receipt);
                throw error;
            }
            return receipt;
        };
    }
    else if (caseName == "sample-startup")
    {
        run = token => SampleStartupCase.RunAsync(executable, childArguments, "Win32", token);
    }
    else if (caseName == "designer-run-compiled")
    {
        run = token => SampleStartupCase.RunAsync(executable, childArguments, DesignerCaseSupport.ExpectedHost, token);
    }
    else if (caseName == "designer-run-autofocus")
    {
        run = token => DesignerRunAutofocusCase.RunAsync(executable, EmitReceipt, token);
    }
    else if (caseName == "designer-calculator-startup")
    {
        run = token => DesignerCalculatorStartupCase.RunAsync(executable, childArguments, token);
    }
    else if (caseName == "designer-document-startup")
    {
        run = token => DesignerDocumentStartupCase.RunAsync(executable, childArguments, token);
    }
    else if (caseName == "designer-startup-recovery")
    {
        run = token => DesignerStartupRecoveryCase.RunAsync(executable, childArguments[0], EmitReceipt, token);
    }
    else if (caseName == "designer-partial-source-save")
    {
        run = token => DesignerPartialSourceSaveCase.RunAsync(executable, EmitReceipt, token);
    }
    else if (caseName == "designer-partial-placement-refresh")
    {
        run = token => DesignerPartialPlacementRefreshCase.RunAsync(executable, EmitReceipt, token);
    }
    else if (caseName == "designer-shipping-properties")
    {
        run = token => DesignerShippingPropertiesCase.RunAsync(executable, EmitReceipt, token);
    }
    else if (caseName == "catalogue-startup")
    {
        run = token => SampleStartupCase.RunAsync(executable, childArguments, "Win32", token);
    }
    else if (caseName == "rounded-renderer-pixels")
    {
        string renderer = childArguments[2];
        var options = new GubbTestOptions { Arguments = childArguments, AllowInitialCaptionClick = true };
        run = token => GubbTest.RunAsync(executable,
            (app, caseToken) => RoundedRendererPixelsCase.RunAsync(app, renderer, caseToken), options, token);
    }
    else if (caseName == "focus-outline-alpha")
    {
        string renderer = childArguments[2] == "gdi" ? "GDI" : "Vulkan";
        var options = new GubbTestOptions { Arguments = childArguments, AllowInitialCaptionClick = true };
        run = token => GubbTest.RunAsync(executable,
            (app, caseToken) => FocusAlphaOutlineCase.RunAsync(app, renderer, caseToken), options, token);
    }
    else
    {
        sharedTestCaseRun = true;
        var options = new GubbTestOptions
        {
            Arguments = childArguments,
            PlaceInPrimaryLeftThird = placeInPrimaryLeftThird &&
                (caseName is "combined-gallery" or "gallery-themes" or "status-bar-band" or "clipboard-form" or
                    "clipboard-shortcuts" or "retained-tab-command"),
            AllowInitialCaptionClick = caseName is not ("text-editor-caret-clip" or "css-effects")
        };
        run = token => GubbTest.RunAsync(executable, testCase!, options, token);
    }
}
else
{
    return UsageError("Specify a Win32 or local Linux X11 or Wayland target using one of these command forms.");
}

if (performanceOptions is not null)
{
    if (!sharedTestCaseRun || caseName is "counter-inspect" or "calendar-date" or "data-grid-binding" or
        "data-grid-double-click" or "shipping-billing-keyboard" or "shipping-billing-orders" or "search-field-tag-retirement" or
        "dashboard-window-isolation" or "dashboard-timing-monitor")
        return UsageError($"The {caseName} route does not support --performance because it closes the app during measurement, runs until cancelled, converts an expected failure to success, or uses a bespoke dispatch.");

    if (!isDashboardPanelJourney)
    {
        Func<GubbTestApp, CancellationToken, Task> journey = testCase!;
        testCase = (app, caseToken) => PerformanceJourney.RunAsync(app.MainWindow, caseName,
            performanceOptions, token => journey(app, token), caseToken);
    }
}

using var cancellation = new CancellationTokenSource();
string? previousTimingMonitor = null;
bool timingMonitorEnvironmentSaved = false;
ConsoleCancelEventHandler cancel = (_, input) =>
{
    input.Cancel = true;
    cancellation.Cancel();
};
Console.CancelKeyPress += cancel;
try
{
    if (caseName == "dashboard-timing-monitor")
    {
        previousTimingMonitor = Environment.GetEnvironmentVariable("GUBB_TIMING_MONITOR");
        timingMonitorEnvironmentSaved = true;
        Environment.SetEnvironmentVariable("GUBB_TIMING_MONITOR", "1");
    }

    GubbTestReceipt receipt = await run(cancellation.Token);
    if (isDashboardPanelJourney)
    {
        try
        {
            dashboardPanelCase.VerifyReceipt(caseName, receipt);
        }
        catch (Exception error)
        {
            GubbTest.AttachReceipt(error, receipt);
            throw;
        }
    }
    if (OperatingSystem.IsLinux() && IsSharedDesignerCase(caseName))
        DesignerCaseSupport.RequireWaylandCompletion(receipt,
            requireNoInput: caseName is "designer-calculator-startup" or "designer-document-startup" or "designer-run-compiled");
    EmitReceipt(receipt);
    return 0;
}
catch (Exception error)
{
    bool cancelled = error is OperationCanceledException && cancellation.IsCancellationRequested;
    if (GubbTest.GetReceipt(error) is { } receipt)
    {
        EmitReceipt(receipt);
        if (error is InvalidOperationException && caseName == "search-field-tag-retirement" &&
            SampleActionsCase.IsExpectedStaleTagAction(receipt))
            return 0;

        if (receipt.Outcome == "passed" || !string.Equals(error.Message, receipt.Error, StringComparison.Ordinal))
            Console.Error.WriteLine(error.Message[..Math.Min(error.Message.Length, 512)]);
    }
    else
    {
        string message = error.Message;
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            status = cancelled ? "cancelled" : "failed",
            error = message[..Math.Min(message.Length, 512)]
        }));
    }
    return cancelled ? 130 : 1;
}
finally
{
    if (timingMonitorEnvironmentSaved)
        Environment.SetEnvironmentVariable("GUBB_TIMING_MONITOR", previousTimingMonitor);
    Console.CancelKeyPress -= cancel;
}

static void WriteReceipt(GubbTestReceipt receipt) => Console.WriteLine(JsonSerializer.Serialize(receipt));

static async Task<GubbTestReceipt> RunTextEditorCSharpStartupAsync(string executable,
    string[] childArguments, bool wayland, CancellationToken token)
{
    string palette = childArguments[2];
    string renderer = childArguments.Length == 5 ? childArguments[4] : "vulkan";
    var options = new GubbTestOptions
    {
        Arguments = childArguments,
        AllowInitialCaptionClick = !wayland && palette == "light"
    };

    GubbTestReceipt receipt = await GubbTest.RunAsync(executable,
        (app, caseToken) => TextEditorCSharpStartupCase.RunAsync(app, palette, caseToken), options, token);

    try
    {
        if (wayland)
        {
            if (receipt.Window is not { Host: "Wayland", Handle: 0, Renderer: "Vulkan" } window ||
                !window.Frame.StartsWith("Gubb-drawn", StringComparison.Ordinal) ||
                window.Frame.Length == "Gubb-drawn".Length)
                throw new InvalidOperationException($"Expected an authenticated Wayland/Vulkan Gubb-drawn window with a descriptive frame; observed host={receipt.Window?.Host ?? "none"}, handle={receipt.Window?.Handle.ToString() ?? "none"}, renderer={receipt.Window?.Renderer ?? "none"}, frame={receipt.Window?.Frame ?? "none"}.");

            return receipt;
        }

        string expectedRenderer = renderer == "gdi" ? "GDI" : "Vulkan";
        if (receipt.Window is not { Frame: "Gubb-drawn" } win32Window || win32Window.Renderer != expectedRenderer)
            throw new InvalidOperationException($"Expected renderer {expectedRenderer} and Gubb-drawn frame; observed renderer={receipt.Window?.Renderer ?? "none"}, frame={receipt.Window?.Frame ?? "none"}.");

        return receipt;
    }
    catch (Exception error)
    {
        GubbTest.AttachReceipt(error, receipt);
        throw;
    }
}

static bool IsSharedDesignerCase(string name) => name is
    "designer-linked-css" or "designer-model-reopen" or "designer-source-models" or
    "designer-source-models-invalid-checkbox" or "designer-source-models-invalid-combobox" or
    "designer-calculator-startup" or "designer-document-startup" or "designer-startup-recovery" or
    "designer-partial-source-save" or "designer-partial-placement-refresh" or
    "designer-shipping-properties" or "designer-id-rename" or "designer-workspace" or
    "designer-workspace-controls" or "designer-workspace-toolbox-enter" or "designer-workspace-toolbox-rating" or
    "designer-run-compiled" or "designer-run-autofocus";

static async Task RunCalculatorAsync(GubbTestApp app, CancellationToken token)
{
    var window = app.MainWindow;
    var display = window.ById("display");
    await display.ExpectTextAsync("0", token);
    await window.ById("digit1").ClickAsync(token);
    await display.ExpectTextAsync("1", token);
    await window.ById("digit2").ClickAsync(token);
    await display.ExpectTextAsync("12", token);
    await window.ById("add").ClickAsync(token);
    await window.PressAsync(GubbTestKey.Digit7, token);
    await display.ExpectTextAsync("7", token);
    await window.PressAsync(GubbTestKey.Enter, token);
    await display.ExpectTextAsync("19", token);
    await window.PressAsync(GubbTestKey.Escape, token);
    await display.ExpectTextAsync("0", token);
    await window.ById("digit1").ClickAsync(token);
    await window.ById("digit2").ClickAsync(token);
    await display.ExpectTextAsync("12", token);
    await window.ById("multiply").ClickAsync(token);
    await window.ById("digit7").ClickAsync(token);
    await window.ById("equals").ClickAsync(token);
    await display.ExpectTextAsync("84", token);

    GubbTestWindowGeometry startingGeometry = await window.ReadGeometryAsync(token);
    string rendererName = startingGeometry.Renderer;
    bool supportsCaptionToggle = startingGeometry.Host == "X11" ||
        startingGeometry.Host == "Wayland" && rendererName is ("Software" or "OpenGL");
    if (supportsCaptionToggle && startingGeometry.Frame.StartsWith("Gubb-drawn", StringComparison.Ordinal))
    {
        GubbTestCaptionButtonActionReceipt maximised = await window.ToggleCaptionMaximiseAsync(token);
        GubbTestWindowGeometry maximisedGeometry = await window.ReadGeometryAsync(token);
        if (maximised.MaximisedAfter != true || maximisedGeometry.ContentWidth <= startingGeometry.ContentWidth ||
            maximisedGeometry.ContentHeight <= startingGeometry.ContentHeight)
            throw new InvalidOperationException($"{rendererName} Calculator maximise did not produce a larger {startingGeometry.Host} content viewport.");
        await display.ExpectTextAsync("84", token);

        GubbTestCaptionButtonActionReceipt restored = await window.ToggleCaptionMaximiseAsync(token);
        GubbTestWindowGeometry restoredGeometry = await window.ReadGeometryAsync(token);
        double pixelTolerance = 1 / startingGeometry.Scale;
        if (restored.MaximisedBefore != true || restored.MaximisedAfter != false ||
            Math.Abs(restoredGeometry.ContentWidth - startingGeometry.ContentWidth) > pixelTolerance ||
            Math.Abs(restoredGeometry.ContentHeight - startingGeometry.ContentHeight) > pixelTolerance)
            throw new InvalidOperationException($"{rendererName} Calculator restore did not return to its original {startingGeometry.Host} content viewport.");
        await display.ExpectTextAsync("84", token);

        if (startingGeometry is { Host: "X11", Renderer: "Software" })
        {
            GubbTestWindowGeometry minimum = await window.ResizeRightEdgeAsync(300, token);
            if (minimum.ContentWidth != 320 || minimum.ContentHeight != startingGeometry.ContentHeight)
                throw new InvalidOperationException($"Calculator did not enforce its 320-pixel minimum content width. Observed {minimum.ContentWidth}.");
            await display.ExpectTextAsync("84", token);

            GubbTestWindowGeometry widened = await window.ResizeRightEdgeAsync(startingGeometry.ContentWidth, token);
            if (Math.Abs(widened.ContentWidth - startingGeometry.ContentWidth) > pixelTolerance)
                throw new InvalidOperationException("The second X11 edge drag did not return Calculator to its original width.");
            await window.ById("digit1").ClickAsync(token);
            await display.ExpectTextAsync("1", token);
        }
    }
}

static async Task RunCalculatorThemeAsync(GubbTestApp app, CancellationToken token)
{
    var window = app.MainWindow;
    var display = window.ById("display");
    var digit1 = window.ById("digit1");
    var digit2 = window.ById("digit2");
    var add = window.ById("add");
    var digit7 = window.ById("digit7");
    var equals = window.ById("equals");

    await display.ExpectTextAsync("0", token);
    await digit1.ClickAsync(token);
    await display.ExpectTextAsync("1", token);
    await digit2.ClickAsync(token);
    await display.ExpectTextAsync("12", token);
    await add.ClickAsync(token);
    await add.ExpectFocusedAsync(token);
    var initialBounds = await ObserveCalculatorBoundsAsync(display, digit1, token);
    string initialAppearance = await ReadAppearanceAsync();

    await window.PressAsync(GubbTestKey.F6, token);
    await display.ExpectTextAsync("12", token);
    await add.ExpectFocusedAsync(token);
    string appearance = await ReadAppearanceAsync();
    bool intermediateAppearanceChanged = appearance != initialAppearance;

    await digit7.ClickAsync(token);
    await display.ExpectTextAsync("7", token);
    await equals.ClickAsync(token);
    await display.ExpectTextAsync("19", token);

    // Six F6 presses return to Gubb Vivid after the first move to Gubb Light.
    for (int i = 0; i < 5; i++)
    {
        await window.PressAsync(GubbTestKey.F6, token);
        await display.ExpectTextAsync("19", token);
        appearance = await ReadAppearanceAsync();
        intermediateAppearanceChanged |= appearance != initialAppearance;
    }
    var restored = await ObserveCalculatorBoundsAsync(display, digit1, token);
    if (!intermediateAppearanceChanged || appearance != initialAppearance || restored != initialBounds)
        throw new InvalidOperationException("Calculator F6 cycling did not show an intermediate theme change and restore its original appearance and bounds.");

    async Task<string> ReadAppearanceAsync()
    {
        string? current = (await window.ReadGeometryAsync(token)).ThemeAppearance;
        if (current is not ("Light" or "Dark"))
            throw new InvalidOperationException("Calculator did not report a Light or Dark appearance during F6 cycling.");

        return current;
    }
}

static bool IsCalculatorUiRoute(string[] arguments)
{
    if (arguments.Length == 0) return true;
    string? ui = null;
    string? renderer = null;
    string? frame = null;
    for (int i = 0; i < arguments.Length; i += 2)
    {
        if (i + 1 >= arguments.Length) return false;
        string value = arguments[i + 1];
        switch (arguments[i])
        {
            case "--ui" when ui is null && value is ("html" or "xaml" or "csharp"): ui = value; break;
            case "--renderer" when renderer is null && value is ("gdi" or "vulkan"): renderer = value; break;
            case "--frame" when frame is null && value == "gubb": frame = value; break;
            default: return false;
        }
    }
    return renderer is not null && frame is not null;
}

static bool TryGetX11CalculatorRenderer(string[] arguments, out string renderer)
{
    renderer = string.Empty;
    string? selectedRenderer = null;
    string? frame = null;
    string? ui = null;
    for (int index = 0; index < arguments.Length; index += 2)
    {
        if (index + 1 >= arguments.Length) return false;
        string value = arguments[index + 1];
        switch (arguments[index])
        {
            case "--renderer" when selectedRenderer is null && value is ("software" or "opengl" or "vulkan"):
                selectedRenderer = value;
                break;
            case "--frame" when frame is null && value == "gubb":
                frame = value;
                break;
            case "--ui" when ui is null && value is ("html" or "xaml" or "csharp"):
                ui = value;
                break;
            default:
                return false;
        }
    }

    if (selectedRenderer is null || frame is null) return false;
    renderer = selectedRenderer;
    return true;
}

static string GetLinuxDesktopHost() =>
    string.Equals(Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"), "x11", StringComparison.OrdinalIgnoreCase)
        ? "X11"
        : "Wayland";

static bool IsWaylandCalculatorUiRoute(string executable, string[] arguments, bool allowEmpty)
{
    if (arguments is ["--frame", "gubb"])
        return true;
    if (allowEmpty && arguments.Length == 0)
        return true;

    if (arguments is not ["--ui", var selectedUi, "--frame", "gubb"])
        return false;

    if (selectedUi == "csharp")
        return true;

    return selectedUi == GetCalculatorAuthoredUi(executable);
}

static bool IsWindowsCalculatorUiRoute(string executable, string[] arguments)
{
    if (arguments.Length == 0 || !IsCalculatorUiRoute(arguments))
        return false;

    int uiIndex = Array.IndexOf(arguments, "--ui");
    if (uiIndex < 0 || arguments[uiIndex + 1] == "csharp")
        return true;

    return arguments[uiIndex + 1] == GetCalculatorAuthoredUi(executable);
}

static string GetCalculatorAuthoredUi(string executable)
{
    string executableName = Path.GetFileName(executable);
    if (executableName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        executableName = Path.GetFileNameWithoutExtension(executableName);

    return executableName.EndsWith("Calculator.Xaml", StringComparison.OrdinalIgnoreCase)
        ? "xaml"
        : "html";
}

static string GetCalculatorRenderer(string[] arguments)
{
    int index = Array.IndexOf(arguments, "--renderer");
    return index >= 0 && arguments[index + 1] == "gdi" ? "GDI" : "Vulkan";
}

static void VerifyCalculatorStartup(GubbTestReceipt receipt)
{
    try
    {
        const string expected = "Calculator starting theme: Gubb Vivid";
        string[] diagnostics = receipt.StandardOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Where(line => line.StartsWith("Calculator starting theme:", StringComparison.Ordinal)).ToArray();
        if (diagnostics.Length == 1 && diagnostics[0] == expected)
            return;
        throw new InvalidDataException($"Calculator did not report its Gubb Vivid startup theme. Expected one '{expected}' diagnostic; observed {diagnostics.Length} startup diagnostic(s).");
    }
    catch (Exception error)
    {
        GubbTest.AttachReceipt(error, receipt);
        throw;
    }
}

static async Task<(double DisplayLeft, double DisplayTop, double DisplayWidth, double DisplayHeight,
    double KeyLeft, double KeyTop, double KeyWidth, double KeyHeight)> ObserveCalculatorBoundsAsync(GubbTestElement display, GubbTestElement key,
    CancellationToken token)
{
    GubbTestElementObservation displayObservation = await display.ObserveForCaseAsync(token);
    GubbTestElementObservation keyObservation = await key.ObserveForCaseAsync(token);
    if (displayObservation is not { Visible: true, Left: { } displayLeft, Top: { } displayTop, Width: { } displayWidth, Height: { } displayHeight } ||
        keyObservation is not { Visible: true, Left: { } keyLeft, Top: { } keyTop, Width: { } keyWidth, Height: { } keyHeight })
        throw new InvalidOperationException("Calculator display or key bounds were unavailable for the theme comparison.");
    return (displayLeft, displayTop, displayWidth, displayHeight, keyLeft, keyTop, keyWidth, keyHeight);
}

static bool IsAbsoluteLinuxPath(string path) => path.StartsWith('/') && !path.Contains('\0');

static string? ValidateSharedArguments(string caseName, string[] childArguments)
{
    return caseName switch
    {
        "technical-table" when childArguments is not
            (["--technical-table", "fixed"] or ["--technical-table", "auto"] or ["--technical-table", "reference"]) =>
            "The technical-table case requires -- --technical-table fixed|auto|reference.",
        "controls-visuals" when childArguments is not ["--controls-visuals"] =>
            "The controls-visuals case requires -- --controls-visuals.",
        "notify-save" when childArguments is not ["--notify-form", "--test-proof"] =>
            "The notify-save case requires the opted-in -- --notify-form --test-proof fixture.",
        "popup-controls" when childArguments is not ["--popup-controls"] =>
            "The popup-controls case requires -- --popup-controls.",
        "popup-controls-x11" when childArguments is not ["--popup-controls", "--short-initial"] =>
            "The popup-controls-x11 case requires -- --popup-controls --short-initial.",
        "popup-grid-tab" when childArguments is not ["--popup-controls"] =>
            "The popup-grid-tab case requires -- --popup-controls.",
        "data-grid-wheel" when childArguments is not ["--data-grid-form", "--large"] =>
            "The data-grid-wheel case requires -- --data-grid-form --large.",
        "list-view-resize" when childArguments is not ["--list-view"] =>
            "The list-view-resize case requires the opted-in --list-view fixture.",
        "drag-scroll" when childArguments is not ["--html-form"] =>
            "The drag-scroll case requires the ordinary --html-form fixture.",
        "menu-opening-resolver" when childArguments is not ["--menu-opening-resolver-proof"] =>
            "The menu-opening-resolver case requires the opted-in --menu-opening-resolver-proof route.",
        "win32-caption-held-theme" when !OperatingSystem.IsLinux() && childArguments is not
            (["--combined-themes", "--renderer", "gdi", "--frame", "gubb", "--caption-theme-switch-test-proof"] or
             ["--combined-themes", "--renderer", "vulkan", "--frame", "gubb", "--caption-theme-switch-test-proof"]) =>
            "The win32-caption-held-theme case requires -- --combined-themes --renderer gdi|vulkan --frame gubb --caption-theme-switch-test-proof.",
        "clipboard-shortcuts" when childArguments is not (["--clipboard-form", "--clipboard-shortcuts"] or
            ["--clipboard-form", "--clipboard-shortcuts", "--seed-sentinel"]) =>
            "Use -- --clipboard-form --clipboard-shortcuts [--seed-sentinel] for the clipboard-shortcuts case.",
        "retained-tab-command" when childArguments is not ["--retained-tab-transfer-form", "--retained-tab-transfer-proof"] =>
            "The retained-tab-command case requires the opted-in --retained-tab-transfer-form --retained-tab-transfer-proof fixture.",
        "retained-tab-drag" when childArguments is not ["--retained-tab-transfer-form"] =>
            "The retained-tab-drag case requires the ordinary --retained-tab-transfer-form fixture.",
        "shipping-billing-orders" when childArguments is not ["--orders"] =>
            "The shipping-billing-orders case requires -- --orders.",
        "shipping-billing-keyboard" or "shipping-billing-replace" or "preferences-sections" or "quote-actions" when childArguments.Length != 0 =>
            $"The {caseName} case does not accept child arguments.",
        "junction-actions" when childArguments is not ["--junction"] and not ["--junction-csharp"] =>
            "The junction-actions case requires -- --junction or --junction-csharp.",
        "places-rename" when childArguments.Length != 0 =>
            "The places-rename case does not accept child arguments.",
        "controls-periods" when childArguments is not [] and not ["--registry"] and not ["--csharp"] =>
            "The controls-periods case accepts no child arguments, --registry or --csharp.",
        "search-field-tag-retirement" when childArguments is not ["--component-layout"] =>
            "The search-field-tag-retirement case requires the -- --component-layout fixture.",
        "collections-keyboard" when childArguments is not ["--collections-acceptance", "--short-initial"] =>
            "The collections-keyboard case requires the -- --collections-acceptance --short-initial fixture.",
        "component-rating-navigation" when childArguments is not (["--component-layout"] or ["--component-layout-csharp"]) =>
            "The component-rating-navigation case requires the -- --component-layout or --component-layout-csharp fixture.",
        "search-field-actions" when childArguments is not [] and not ["--viewport-editor"] and
            not ["--component-layout"] and not ["--component-layout-csharp"] =>
            "The search-field-actions case accepts no child arguments or exactly one of --viewport-editor, --component-layout or --component-layout-csharp.",
        "calculator-navigation" when childArguments is not ["--renderer", "vulkan", "--frame", "gubb"] =>
            "The calculator-navigation case requires -- --renderer vulkan --frame gubb.",
        "sample-startup" when childArguments.Length != 0 =>
            "The sample-startup case accepts no child arguments; it must exercise the sample's normal launch route.",
        "paint-actions" or "live-dashboard-actions" or "dashboard-panel" or "dashboard-panel-close-owner" or
        "dashboard-timing-monitor" when childArguments.Length != 0 =>
            $"The {caseName} case exercises the sample's ordinary launch route and accepts no child arguments.",
        "dashboard-window-isolation" when childArguments.Length != 0 && !(OperatingSystem.IsWindows() && childArguments is
            ["--renderer", "d3d11" or "d3d12" or "opengl" or "vulkan"]) =>
            "The dashboard-window-isolation case accepts no child arguments except a Windows GPU renderer selection.",
        "dashboard-panel-bounded-inbox-flashes-off" or "dashboard-panel-bounded-inbox-flashes-on" or
        "dashboard-panel-bounded-inbox-motion-flashes-on" when
            childArguments.Length != 0 && !(OperatingSystem.IsWindows() && childArguments is
                ["--renderer", "gdi" or "d3d11" or "d3d12" or "opengl" or "software" or "vulkan"]) =>
            $"The {caseName} case accepts no child arguments except on Windows, where it accepts --renderer gdi|d3d11|d3d12|opengl|software|vulkan.",
        _ => null
    };
}

int UsageError(string error)
{
    Console.Error.WriteLine(error);
    WriteUsage(Console.Error);
    return 2;
}

void WriteUsage(TextWriter output)
{
    output.WriteLine("Any supported single-callback case may add --performance <fresh.json> [--detailed] before -- to capture the journey.");
    output.WriteLine("Win32 and native Linux Wayland: technical-table --app <published-exe> -- --technical-table fixed|auto|reference.");
    output.WriteLine("technical-table checks fixed and automatic table resize/reflow or the scrolled reference-table Inspect action.");
    output.WriteLine("Win32 and native Linux Wayland: preferences-sections --app <published-exe> checks focus and draft edits, then discards them.");
    output.WriteLine("jobs-desk-quantity checks the selected Qty text and its unchanged Amount cell in rendered pixels.");
    output.WriteLine("paint-actions checks an admitted Pencil mark in a bounded canvas patch, its unchanged neighbour and Clear restoring that patch.");
    output.WriteLine("dashboard-timing-monitor --app <published-exe> is available on Win32 and native Linux Wayland; it opens the optional monitor and observes a live price update, then closes it with the Win32 toggle or an authenticated GNOME shortcut and checks its process receipt.");
    output.WriteLine("       Gubb.UiPilot.Runner drag-scroll --app <published-app> -- --html-form holds an in-app drag through the opted-in ScrollPanel edges.");
    output.WriteLine("notify-save uses the shared Win32 and Linux route with -- --notify-form --test-proof.");
    output.WriteLine("component-rating-navigation --app <SearchField.Consumer Linux apphost> -- --component-layout|--component-layout-csharp checks the component Rating click, focus and Home/Right steps on X11.");
    output.WriteLine("collections-keyboard --app <Gubb.Playground.Wayland apphost> -- --collections-acceptance --short-initial checks TreeView edit and ListBox arrow selection on X11 without resizing the full fixture.");
    output.WriteLine("menu-keys-x11 | menu-pointer-x11 --app <Gubb.Playground.Wayland apphost> -- --context-menu-form --short-initial --xorg-menu-proof");
    output.WriteLine("combo-box-x11 --app <Gubb.Playground.Wayland apphost> -- --combo-box");
    output.WriteLine("prompt-input-x11 --app <Gubb.Playground.Wayland apphost> -- --text-editor-themes --vertical-scrollbar-proof");
    output.WriteLine("popup-controls-x11 --app <Gubb.Playground.Wayland apphost> -- --popup-controls --short-initial checks popup TextBox spaces and replacement, Apply Space, and Escape on X11.");
    output.WriteLine("status-bar-band --app <Gubb.Playground.Wayland apphost> -- --status-bar-band-form --min height keeps the existing window width on X11; --min both remains available on Linux.");
    output.WriteLine($"Usage: Gubb.UiPilot.Runner <case> --app <absolute-linux-apphost> [-- <child-arguments...>] (Linux: {string.Join(", ", linuxCaseNames)}; special routes: designer-linked-css, designer-model-reopen, designer-source-models, designer-source-models-invalid-checkbox, designer-source-models-invalid-combobox, designer-calculator-startup, designer-document-startup, designer-startup-recovery, designer-partial-source-save, designer-partial-placement-refresh, designer-shipping-properties, designer-id-rename, designer-workspace, designer-workspace-controls, designer-workspace-toolbox-enter, designer-workspace-toolbox-rating, designer-run-compiled, designer-run-autofocus, window-screenshot, rounded-renderer-pixels)");
    output.WriteLine("Usage: Gubb.UiPilot.Runner <case> --app <published-exe> [-- <child-arguments...>] (Win32: controls-visuals, notify-save, calculator, counter, calculator-theme, calculator-navigation, quote-actions, places-rename, controls-periods, search-field-actions, shipping-billing-replace, shipping-billing-orders, calendar-date, picker-fields, colour-picker-channel, status-bar-band, tabs-themes, tabs-close, combined-gallery, popup-controls, popup-grid-tab, gallery-themes, gallery-link, xp-caption-actions, win7-caption-actions, win32-caption-held-theme, win7-caption-minimise, xp-win7-controls, collections-acceptance, contacts, preferences-sections, progress-bar-form, slider-values, list-view-resize, drag-scroll, button-semantics, button-space, data-grid-editing, data-grid-binding, data-grid-wheel, data-grid-double-click, data-grid-locks, data-grid-state, data-grid-virtualised-editing, clipboard-form, clipboard-shortcuts, jobs-desk-quantity, jobs-desk-picker, textarea, textarea-key, text-editor-themes, text-editor-caret-clip, text-editor-middle-scroll, retained-tab-command, retained-tab-drag, shipping-billing-keyboard, quote-tooltip, css-effects, window-screenshot, rounded-renderer-pixels, focus-outline-alpha, calculator-xp-caption, designer-linked-css, designer-model-reopen, designer-source-models, designer-source-models-invalid-checkbox, designer-source-models-invalid-combobox, designer-calculator-startup, designer-document-startup, designer-startup-recovery, designer-partial-source-save, designer-partial-placement-refresh, designer-shipping-properties, designer-workspace, designer-workspace-controls, designer-workspace-toolbox-enter, designer-workspace-toolbox-rating, designer-id-rename, designer-run-compiled, workbench, text-editor-shared-picker, text-editor-multiple-picker, text-editor-csharp-startup, message-box, tool-window-caption, combo-box-popup, context-menu-overflow, property-grid-form, sample-startup, catalogue-startup, paint-actions, live-dashboard-actions, dashboard-panel, dashboard-panel-close-owner, dashboard-panel-bounded-inbox-flashes-off, dashboard-panel-bounded-inbox-flashes-on, dashboard-panel-bounded-inbox-motion-flashes-on, dashboard-window-isolation)");
    output.WriteLine("places-rename runs the rejected-save, Revert and valid Olive Yard rename/tag journey and requires --output <tag-instruction.png>. controls-periods accepts -- --registry or -- --csharp to select the matching Consumer construction route.");
    output.WriteLine("junction-actions --app <app> -- --junction|--junction-csharp (Linux and Win32).");
    output.WriteLine("       places-rename --app <published-exe> --output <tag-instruction.png> captures the visible tag instruction before the edit journey.");
    output.WriteLine("search-field-actions also accepts -- --viewport-editor, --component-layout or --component-layout-csharp; designer-run-autofocus creates a temporary compiled form with an authored second-field focus target.");
    output.WriteLine("       search-field-actions --app <published-exe> --output <rating-after-keys.png> -- --component-layout (also accepts --component-layout-csharp); also writes -wrapped-tags.png and -resized-rating.png, plus Win32-only -centre-hover.png and -hover-cleared.png.");
    output.WriteLine("       Gubb.UiPilot.Runner window-screenshot --app <published-exe> --output <file.png> [--activate] [-- <child-arguments...>]");
    output.WriteLine("       Gubb.UiPilot.Runner focus-outline-alpha --app <published-exe> -- --rounded-renderer-focus-alpha-proof --renderer gdi|vulkan");
    output.WriteLine("       Gubb.UiPilot.Runner context-menu-overflow --app <published-exe> --output <root-menu.png> -- --context-menu-form --short-initial --theme xp-blue|windows7 --renderer gdi|vulkan (also writes -submenu-open.png)");
    output.WriteLine("       Gubb.UiPilot.Runner <xp-caption-actions|win7-caption-actions|win32-caption-held-theme|combined-gallery|gallery-themes|status-bar-band|clipboard-form|clipboard-shortcuts|retained-tab-command> --app <published-exe> --left-third [-- <child-arguments...>]");
    output.WriteLine("       Gubb.UiPilot.Runner gallery-split --app <absolute-linux-apphost> -- --combined-themes (Linux)");
    output.WriteLine("       Gubb.UiPilot.Runner gallery-split --app <published-exe> -- --combined-themes --renderer gdi --frame gubb (Win32)");
    output.WriteLine("       Gubb.UiPilot.Runner file-browser-layout --app <native-apphost> -- --file-browser-form (Win32 or Linux)");
    output.WriteLine("       Gubb.UiPilot.Runner image-fit --app <absolute-linux-apphost> -- --image-form --frame gubb (Linux)");
    output.WriteLine("       Gubb.UiPilot.Runner image-fit --app <published-exe> -- --image-form --renderer gdi|vulkan --frame gubb (Win32)");
}
