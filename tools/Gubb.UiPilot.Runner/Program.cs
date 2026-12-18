using System.Text.Json;
using Microsoft.Win32;
using Gubb.Playground.Shared;
using Gubb.UiPilot;
using Gubb.UiPilot.Protocol;

if (args is [TestingRelayProtocol.CommandLineSwitch])
    return await LinuxTestRelay.RunAsync();

int separator = Array.IndexOf(args, "--");
string[] runnerArguments = separator < 0 ? args : args[..separator];
string[] childArguments = separator < 0 ? [] : args[(separator + 1)..];

if (args.Length == 0 || args is ["--help"] or ["-h"])
{
    Console.WriteLine("Runs a named desktop test case on Win32, local Linux Wayland or a qualified WSLg route.");
    WriteUsage(Console.Out);
    return 0;
}

if (runnerArguments.Length == 0)
    return UsageError("Specify a named test case and target before child arguments.");

var cases = new Dictionary<string, Func<GubbTestApp, CancellationToken, Task>>(StringComparer.Ordinal)
{
    ["calculator"] = RunCalculatorAsync,
    ["counter"] = CounterCase.RunAsync,
    ["counter-inspect"] = CounterCase.RunInspectionAsync,
    ["calculator-theme"] = RunCalculatorThemeAsync,
    ["calendar-date"] = CalendarDateCase.RunAsync,
    ["picker-fields"] = PickerFieldsCase.RunAsync,
    ["colour-picker-channel"] = PickerFieldsCase.RunColourPickerAsync,
    ["status-bar-band"] = StatusBarBandCase.RunAsync,
    ["tabs-themes"] = TabsThemesCase.RunAsync,
    ["combined-gallery"] = CombinedGalleryCase.RunAsync,
    ["gallery-link"] = CombinedGalleryCase.RunLinkAsync,
    ["xp-caption-actions"] = CaptionActionsCase.RunXpAsync,
    ["win7-caption-actions"] = CaptionActionsCase.RunWindows7Async,
    ["win32-caption-held-theme"] = CaptionActionsCase.RunHeldThemeAsync,
    ["win7-caption-minimise"] = CaptionActionsCase.RunWindows7MinimiseAsync,
    ["xp-win7-controls"] = XpWin7ControlsCase.RunAsync,
    ["collections-acceptance"] = CollectionsAcceptanceCase.RunAsync,
    ["progress-bar-form"] = ProgressBarFormCase.RunAsync,
    ["slider-values"] = SliderValueCase.RunAsync,
    ["list-view-resize"] = ListViewResizeCase.RunAsync,
    ["button-semantics"] = ButtonSemanticsCase.RunAsync,
    ["button-space"] = ButtonSemanticsCase.RunSpaceAsync,
    ["data-grid-editing"] = DataGridEditingCase.RunAsync,
    ["data-grid-double-click"] = DataGridEditingCase.RunDoubleClickAsync,
    ["data-grid-empty-exit"] = DataGridEditingCase.RunEmptyExitAsync,
    ["data-grid-locks"] = DataGridEditingCase.RunLocksAsync,
    ["clipboard-form"] = ClipboardFormCase.RunAsync,
    ["clipboard-shortcuts"] = ClipboardShortcutsCase.RunAsync,
    ["jobs-desk-quantity"] = JobsDeskQuantityCase.RunAsync,
    ["textarea"] = TextAreaCase.RunAsync,
    ["textarea-wslg"] = TextAreaCase.RunWslgAsync,
    ["text-editor-themes"] = TextEditorThemesFindCase.RunAsync,
    ["text-editor-caret-clip"] = TextEditorCaretClipCase.RunAsync,
    ["text-editor-middle-scroll"] = TextEditorMiddleScrollCase.RunAsync,
    ["retained-tab-command"] = RetainedTabCommandCase.RunAsync,
    ["retained-tab-drag"] = RetainedTabCommandCase.RunDragAsync,
    ["shipping-billing-keyboard"] = ShippingBillingKeyboardCase.RunAsync,
    ["quote-tooltip"] = ToolTipCase.RunAsync,
    ["sample-startup"] = SampleStartupCase.RunAsync
};

string caseName = runnerArguments[0];
if (caseName == "counter-inspect" && (!OperatingSystem.IsLinux() || runnerArguments.Contains("--wslg", StringComparer.Ordinal)))
    return UsageError("The counter-inspect diagnostic is available only on the local Linux Wayland route.");
bool placeInPrimaryLeftThird = runnerArguments.Contains("--left-third", StringComparer.Ordinal);
if (placeInPrimaryLeftThird)
{
    if (runnerArguments.Count(argument => argument == "--left-third") != 1)
        return UsageError("Specify --left-third once, after --app <published-exe> and before --.");
    if (runnerArguments.Contains("--wslg", StringComparer.Ordinal))
        return UsageError("--left-third is available only for authenticated Win32 app cases.");
    if (runnerArguments.Length != 4 || runnerArguments[1] != "--app" || runnerArguments[3] != "--left-third")
        return UsageError("Use --left-third after --app <published-exe> and before --.");
    string placementExecutable = runnerArguments[2];
    if (string.IsNullOrWhiteSpace(placementExecutable))
        return UsageError("--app requires the published Windows executable path.");
    if (caseName is not ("xp-caption-actions" or "win7-caption-actions" or "win32-caption-held-theme" or "combined-gallery" or "clipboard-form" or "clipboard-shortcuts"))
        return UsageError($"The {caseName} case does not support --left-third.");
    runnerArguments = [caseName, "--app", placementExecutable];
}
cases.TryGetValue(caseName, out var testCase);
if (testCase is null && caseName is not ("window-screenshot" or "rounded-renderer-pixels" or "calculator-xp-caption" or "designer-linked-css" or "designer-model-reopen" or "designer-source-models" or "designer-source-models-invalid-checkbox" or "designer-source-models-invalid-combobox" or "designer-calculator-startup" or "designer-document-startup" or "designer-startup-recovery" or "designer-partial-source-save" or "designer-partial-placement-refresh" or "designer-shipping-properties" or "designer-workspace" or "designer-workspace-controls" or "designer-workspace-toolbox-enter" or "designer-id-rename" or "tabs-close" or "workbench" or "text-editor-shared-picker" or "text-editor-multiple-picker" or "text-editor-csharp-startup" or "message-box" or "tool-window-caption" or "data-grid-state" or "data-grid-virtualised-editing" or "data-grid-wslg-wheel" or "combo-box-popup" or "context-menu-overflow" or "combined-themes-wslg" or "property-grid-form" or "catalogue-startup" or "wslg-sample-startup" or "wslg-catalogue-startup"))
    return UsageError($"Unknown test case '{caseName}'.");

if (runnerArguments.Contains("--wslg", StringComparer.Ordinal) &&
    caseName is "calculator-theme" or "calculator-xp-caption" or "calendar-date" or "status-bar-band" or "tabs-themes" or "tabs-close" or "combined-gallery" or "gallery-link" or "xp-win7-controls" or "data-grid-editing" or "data-grid-double-click" or "data-grid-empty-exit" or "data-grid-locks" or "jobs-desk-quantity" or "textarea" or "list-view-resize" or "picker-fields" or "colour-picker-channel" or "property-grid-form" or "text-editor-multiple-picker" or "text-editor-caret-clip" or "rounded-renderer-pixels")
    return UsageError($"The {caseName} case is not qualified for WSLg.");
if (!runnerArguments.Contains("--wslg", StringComparer.Ordinal) && caseName == "textarea-wslg")
    return UsageError("The textarea-wslg case requires the WSLg target.");
if (!runnerArguments.Contains("--wslg", StringComparer.Ordinal) && caseName == "combined-themes-wslg")
    return UsageError("The combined-themes-wslg case requires the WSLg target.");
if (runnerArguments.Contains("--wslg", StringComparer.Ordinal) && caseName == "calendar-date")
    return UsageError("The calendar-date case currently targets Win32 only.");
if (runnerArguments.Contains("--wslg", StringComparer.Ordinal) && caseName == "quote-tooltip")
    return UsageError("The quote-tooltip case currently targets Win32 only.");
if (runnerArguments.Contains("--wslg", StringComparer.Ordinal) && caseName == "sample-startup")
    return UsageError("The sample-startup case requires Win32 because the current authenticated geometry route reads Win32 windows only.");
if (!runnerArguments.Contains("--wslg", StringComparer.Ordinal) && (caseName is "wslg-sample-startup" or "wslg-catalogue-startup"))
    return UsageError($"The {caseName} case requires the WSLg target form.");
if (runnerArguments.Contains("--wslg", StringComparer.Ordinal) && caseName == "catalogue-startup")
    return UsageError("The catalogue-startup case currently targets Win32; use wslg-catalogue-startup for supported Wayland catalogue modes.");

Func<CancellationToken, Task<GubbTestReceipt>> run;
if (OperatingSystem.IsLinux() && !runnerArguments.Contains("--wslg", StringComparer.Ordinal))
{
    if (placeInPrimaryLeftThird)
        return UsageError("--left-third is available only for authenticated Win32 app cases.");
    if (runnerArguments.Length != 3 || runnerArguments[1] != "--app" || !IsAbsoluteLinuxPath(runnerArguments[2]))
        return UsageError("On Linux use: <case> --app <absolute-linux-apphost> [-- <child-arguments...>].");
    if (caseName is not ("counter" or "counter-inspect" or "calculator" or "button-semantics" or "progress-bar-form" or "clipboard-form"))
        return UsageError($"The local Linux driver does not yet support the '{caseName}' case.");
    if (caseName == "button-semantics" && childArguments is not ["--button-semantics"])
        return UsageError("The button-semantics case requires -- --button-semantics.");
    if (caseName == "progress-bar-form" && childArguments is not ["--progress-bar-form"])
        return UsageError("The progress-bar-form case requires -- --progress-bar-form.");
    if (caseName == "clipboard-form" && childArguments is not ["--clipboard-form"])
        return UsageError("The clipboard-form case requires -- --clipboard-form.");
    var options = new GubbTestOptions { Arguments = childArguments };
    run = token => GubbTest.RunAsync(runnerArguments[2], testCase!, options, token);
}
else if (caseName == "window-screenshot")
{
    if (runnerArguments is not ["window-screenshot", "--app", var screenshotAppPath, "--output", var outputPath])
        return UsageError("Use window-screenshot --app <published-exe> --output <file.png> [-- <child-arguments...>].");
    run = token => WindowScreenshotCase.RunAsync(screenshotAppPath, outputPath, childArguments, token);
}
else if (runnerArguments is [_, "--app", var executable])
{
    if (string.IsNullOrWhiteSpace(executable))
        return UsageError("--app requires the published Windows executable path.");
    if (caseName == "data-grid-wslg-wheel")
        return UsageError("The data-grid-wslg-wheel case requires the WSLg target form.");
    if (caseName == "data-grid-locks" && childArguments is not ["--data-grid-form"])
        return UsageError("The data-grid-locks case requires the opted-in --data-grid-form fixture.");

    if (caseName == "data-grid-double-click" && childArguments is not ["--data-grid-form"])
        return UsageError("The data-grid-double-click case requires the opted-in --data-grid-form fixture.");

    if (caseName == "data-grid-empty-exit" && childArguments is not ["--data-grid-form"])
        return UsageError("The data-grid-empty-exit case requires -- --data-grid-form.");

    if (caseName == "text-editor-caret-clip" && childArguments is not (
        ["--text-editor-themes", "--vertical-scrollbar-proof", "--renderer", "gdi"] or
        ["--text-editor-themes", "--vertical-scrollbar-proof", "--renderer", "vulkan"]))
        return UsageError("The text-editor-caret-clip case requires -- --text-editor-themes --vertical-scrollbar-proof --renderer gdi|vulkan.");

    if (caseName == "rounded-renderer-pixels" && childArguments is not (
        ["--rounded-renderer-proof", "--renderer", "gdi"] or
        ["--rounded-renderer-proof", "--renderer", "vulkan"]))
        return UsageError("The rounded-renderer-pixels case requires -- --rounded-renderer-proof --renderer gdi|vulkan.");

    if (caseName == "tabs-close" && childArguments is not ["--tabs-themes"])
        return UsageError("The tabs-close case requires the opted-in --tabs-themes sample.");

    if (caseName == "gallery-link" && childArguments is not ["--combined-themes", "--renderer", "gdi", "--frame", "gubb"])
        return UsageError("The gallery-link case requires -- --combined-themes --renderer gdi --frame gubb.");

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

    if ((caseName is "calculator-theme" or "calculator-xp-caption") && !IsCalculatorUiRoute(childArguments))
        return UsageError($"The {caseName} case accepts no child arguments or --ui html|csharp --renderer gdi|vulkan --frame gubb.");

    if (caseName == "calendar-date" && childArguments is not ["--html-form", "--date-picker-proof"])
        return UsageError("The calendar-date case requires the opted-in --html-form --date-picker-proof fixture.");

    if (caseName == "picker-fields" && childArguments is not ["--time-picker-form", "--test-proof"])
        return UsageError("The picker-fields case requires the opted-in --time-picker-form --test-proof fixture.");

    if (caseName == "colour-picker-channel" && childArguments is not ["--colour-picker-form", "--test-proof"])
        return UsageError("The colour-picker-channel case requires the opted-in --colour-picker-form --test-proof fixture.");

    if (caseName == "collections-acceptance" && childArguments is not ["--collections-acceptance"])
        return UsageError("The collections-acceptance case requires the opted-in --collections-acceptance fixture.");

    if (caseName == "list-view-resize" && childArguments is not ["--list-view"])
        return UsageError("The list-view-resize case requires the opted-in --list-view fixture.");

    if (caseName == "property-grid-form" && childArguments is not ["--property-grid-form", "--test-proof"])
        return UsageError("The property-grid-form case requires the opted-in --property-grid-form --test-proof fixture.");

    if (caseName == "clipboard-shortcuts" && childArguments is not ["--clipboard-form", "--clipboard-shortcuts"])
        return UsageError("The clipboard-shortcuts case requires the opted-in --clipboard-form --clipboard-shortcuts fixture.");

    if (caseName == "retained-tab-command" && childArguments is not ["--retained-tab-transfer-form", "--retained-tab-transfer-proof"])
        return UsageError("The retained-tab-command case requires the opted-in --retained-tab-transfer-form --retained-tab-transfer-proof fixture.");
    if (caseName == "retained-tab-drag" && childArguments is not ["--retained-tab-transfer-form"])
        return UsageError("The retained-tab-drag case requires the ordinary --retained-tab-transfer-form fixture.");
    if (caseName == "shipping-billing-keyboard" && childArguments.Length != 0)
        return UsageError("The shipping-billing-keyboard case does not accept child arguments.");

    if (caseName == "quote-tooltip" && childArguments is not
        (["--quote-form", "--tooltip-test-proof"] or
         ["--quote-form", "--tooltip-test-proof", "--renderer", "gdi"] or
         ["--quote-form", "--tooltip-test-proof", "--renderer", "vulkan"]))
        return UsageError("The quote-tooltip case requires the opted-in --quote-form --tooltip-test-proof fixture [--renderer gdi|vulkan].");

    if (caseName == "sample-startup" && childArguments.Length != 0)
        return UsageError("The sample-startup case accepts no child arguments; it must exercise the sample's normal launch route.");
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
    if ((caseName is "designer-workspace" or "designer-workspace-controls" or "designer-workspace-toolbox-enter" or "designer-id-rename") &&
        (childArguments.Length != 0 || !string.Equals(Path.GetFileNameWithoutExtension(executable), "Gubb.Designer", StringComparison.OrdinalIgnoreCase)))
        return UsageError($"The {caseName} case requires Gubb.Designer and accepts no child arguments.");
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
        return UsageError("The status-bar-band case requires --status-bar-band-form --min both [--renderer vulkan|gdi] [--resize-proof-headroom].");

    if (caseName == "counter")
    {
        var options = new GubbTestOptions { Arguments = childArguments, AllowInitialCaptionClick = true };
        run = token => GubbTest.RunAsync(executable, async (app, caseToken) =>
        {
            await CounterCase.RunAsync(app, caseToken);
            await app.MainWindow.CloseAsync(caseToken);
        }, options, token);
    }
    else if (caseName == "designer-linked-css")
    {
        if (childArguments.Length != 0)
            return UsageError("The designer-linked-css case does not accept child arguments.");
        run = token => DesignerLinkedCssCase.RunAsync(executable, WriteReceipt, token);
    }
    else if (caseName == "designer-model-reopen")
    {
        if (childArguments.Length != 0)
            return UsageError("The designer-model-reopen case does not accept child arguments.");
        run = token => DesignerModelReopenCase.RunAsync(executable, WriteReceipt, token);
    }
    else if (caseName == "designer-source-models")
    {
        if (childArguments.Length != 0)
            return UsageError("The designer-source-models case does not accept child arguments.");
        run = token => DesignerSourceModelsCase.RunAsync(executable, WriteReceipt, token);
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
                error.Data["Gubb.UiPilot.Receipt"] = receipt;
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
                error.Data["Gubb.UiPilot.Receipt"] = receipt;
                throw error;
            }
            return receipt;
        };
    }
    else if (caseName is "xp-caption-actions" or "win7-caption-actions" or "win32-caption-held-theme")
    {
        string expectedRenderer = childArguments[2] == "gdi" ? "GDI" : "Vulkan";
        Func<GubbTestApp, CancellationToken, Task> captionJourney = caseName switch
        {
            "win7-caption-actions" => CaptionActionsCase.RunWindows7Async,
            "win32-caption-held-theme" => CaptionActionsCase.RunHeldThemeAsync,
            _ => CaptionActionsCase.RunXpAsync
        };
        if (caseName == "win32-caption-held-theme" &&
            childArguments is not (["--combined-themes", "--renderer", "gdi", "--frame", "gubb", "--caption-theme-switch-test-proof"] or
                ["--combined-themes", "--renderer", "vulkan", "--frame", "gubb", "--caption-theme-switch-test-proof"]))
            return UsageError("The win32-caption-held-theme case requires -- --combined-themes --renderer gdi|vulkan --frame gubb --caption-theme-switch-test-proof.");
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
                    error.Data["Gubb.UiPilot.Receipt"] = receipt;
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
                error.Data["Gubb.UiPilot.Receipt"] = receipt;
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
                error.Data["Gubb.UiPilot.Receipt"] = receipt;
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
            bool expectedLight = ReadCalculatorLightPreference();
            GubbTestWindowGeometry? initialGeometry = null;
            GubbTestReceipt receipt = await GubbTest.RunAsync(executable, async (app, caseToken) =>
            {
                var window = app.MainWindow;
                GubbTestWindowGeometry geometry = await window.ReadGeometryAsync(caseToken);
                if (geometry.Host != "Win32" || geometry.Frame != "Gubb-drawn" || geometry.Renderer != expectedRenderer || geometry.Handle == 0)
                    throw new InvalidOperationException($"Expected Win32/Gubb-drawn Calculator on {expectedRenderer}; observed host={geometry.Host}, frame={geometry.Frame}, renderer={geometry.Renderer}.");
                initialGeometry = geometry;
                await CalculatorXpCaptionCase.RunAsync(app, expectedLight ? 3 : 2, caseToken);
            }, options, token);
            VerifyCalculatorStartup(receipt, expectedLight);
            GubbTestStep? close = receipt.Steps.LastOrDefault(step => step.Action == "physically activate Gubb-drawn Close button");
            if (receipt.Outcome != "passed" || receipt.Window is not { Host: "Win32", Frame: "Gubb-drawn" } observed ||
                observed.Renderer != expectedRenderer || observed.Id != initialGeometry?.Id || observed.Handle != initialGeometry?.Handle ||
                receipt.ChildExitCode != 0 || receipt.ForcedTermination || receipt.CloseRequested || !receipt.UserCloseRequested ||
                close is not { Phase: "complete", Status: "physical-user-close-requested", AttemptedInputEvents: 2, InsertedInputEvents: 2 } ||
                initialGeometry is not { } calculatorInitial || calculatorInitial.ProcessId != receipt.ChildProcessId)
            {
                var error = new InvalidDataException("The Calculator XP caption receipt did not show a normal close of the observed Win32 window.");
                error.Data["Gubb.UiPilot.Receipt"] = receipt;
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
            bool expectedLight = ReadCalculatorLightPreference();
            GubbTestReceipt receipt = await GubbTest.RunAsync(executable, async (app, caseToken) =>
            {
                GubbTestWindowGeometry geometry = await app.MainWindow.ReadGeometryAsync(caseToken);
                if (geometry.Host != "Win32" || geometry.Frame != "Gubb-drawn" || geometry.Renderer != expectedRenderer || geometry.Handle == 0)
                    throw new InvalidOperationException($"Expected Win32/Gubb-drawn Calculator on {expectedRenderer}; observed host={geometry.Host}, frame={geometry.Frame}, renderer={geometry.Renderer}.");
                await RunCalculatorThemeAsync(app, caseToken);
            }, options, token);
            VerifyCalculatorStartup(receipt, expectedLight);
            return receipt;
        };
    }
    else if (caseName == "status-bar-band" && childArguments.Contains("--resize-proof-headroom", StringComparer.Ordinal))
    {
        var options = new GubbTestOptions { Arguments = childArguments, AllowInitialCaptionClick = true };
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
                error.Data["Gubb.UiPilot.Receipt"] = receipt;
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
    else if (caseName == "text-editor-multiple-picker")
    {
        if (childArguments.Length != 0)
            return UsageError("The text-editor-multiple-picker case does not accept child arguments.");
        run = token => TextEditorSharedPickerCase.RunMultiplePickerAsync(executable, token);
    }
    else if (caseName == "text-editor-csharp-startup")
    {
        string renderer = "vulkan";
        bool valid = childArguments is ["--text-editor-themes", "--csharp-startup-proof", "light"] or
            ["--text-editor-themes", "--csharp-startup-proof", "dark"] or
            ["--text-editor-themes", "--csharp-startup-proof", "light", "--renderer", "vulkan"] or
            ["--text-editor-themes", "--csharp-startup-proof", "light", "--renderer", "gdi"] or
            ["--text-editor-themes", "--csharp-startup-proof", "dark", "--renderer", "vulkan"] or
            ["--text-editor-themes", "--csharp-startup-proof", "dark", "--renderer", "gdi"];
        if (!valid) return UsageError("The text-editor-csharp-startup case requires -- --text-editor-themes --csharp-startup-proof light|dark [--renderer vulkan|gdi].");
        string palette = childArguments[2];
        if (childArguments.Length == 5) renderer = childArguments[4];
        var options = new GubbTestOptions
        {
            Arguments = childArguments,
            AllowInitialCaptionClick = palette == "light"
        };
        run = async token =>
        {
            GubbTestReceipt receipt = await GubbTest.RunAsync(executable,
                (app, caseToken) => TextEditorCSharpStartupCase.RunAsync(app, palette, caseToken), options, token);
            string expectedRenderer = renderer == "gdi" ? "GDI" : "Vulkan";
            if (receipt.Window is not { Frame: "Gubb-drawn" } window || window.Renderer != expectedRenderer)
                throw new InvalidOperationException($"Expected renderer {expectedRenderer} and Gubb-drawn frame; observed renderer={receipt.Window?.Renderer ?? "none"}, frame={receipt.Window?.Frame ?? "none"}.");
            return receipt;
        };
    }
    else if (caseName == "slider-values")
    {
        var options = new GubbTestOptions { Arguments = childArguments, AllowInitialCaptionClick = true };
        run = async token =>
        {
            GubbTestReceipt receipt = await GubbTest.RunAsync(executable, testCase!, options, token);
            GubbTestStep? boundaryArrow = receipt.Steps.LastOrDefault(step => step.Action == "press Slider arrow");
            if (boundaryArrow is not { Phase: "complete", AttemptedInputEvents: 2, InsertedInputEvents: 2 })
                throw new InvalidOperationException($"The maximum-boundary Slider arrow was not delivered as a successful no-op (phase={boundaryArrow?.Phase ?? "missing"}, attempted={boundaryArrow?.AttemptedInputEvents ?? 0}, inserted={boundaryArrow?.InsertedInputEvents ?? 0}).");
            return receipt;
        };
    }
    else if (caseName == "message-box")
    {
        if (childArguments.Length == 0)
            run = token => MessageBoxCase.RunAsync(executable, WriteReceipt, token);
        else if (childArguments is ["--combined-themes", "--renderer", "gdi", "--frame", "gubb", "--message-box-test-proof"] or
                 ["--combined-themes", "--renderer", "vulkan", "--frame", "gubb", "--message-box-test-proof"])
            run = token => MessageBoxCase.RunCaptionAsync(executable, childArguments, WriteReceipt, token);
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
        run = token => DataGridVirtualisedEditingCase.RunAsync(executable, WriteReceipt, token);
    }
    else if (caseName == "combo-box-popup")
    {
        if (childArguments.Length != 0)
            return UsageError("The combo-box-popup case does not accept child arguments.");
        run = token => ComboBoxPopupCase.RunAsync(executable, token);
    }
    else if (caseName == "context-menu-overflow")
    {
        if (childArguments is not ([] or
            ["--context-menu-form", "--short-initial", "--theme", "xp-blue", "--renderer", "gdi"] or
            ["--context-menu-form", "--short-initial", "--theme", "xp-blue", "--renderer", "vulkan"] or
            ["--context-menu-form", "--short-initial", "--theme", "windows7", "--renderer", "gdi"] or
            ["--context-menu-form", "--short-initial", "--theme", "windows7", "--renderer", "vulkan"]))
            return UsageError("The context-menu-overflow case accepts no child arguments or -- --context-menu-form --short-initial --theme xp-blue|windows7 --renderer gdi|vulkan.");
        run = token => ContextMenuOverflowCase.RunAsync(executable, childArguments, token);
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
                throw new InvalidOperationException($"Expected Win32 renderer {expectedRenderer}; observed host={receipt.Window?.Host ?? "none"}, renderer={receipt.Window?.Renderer ?? "none"}.");
            return receipt;
        };
    }
    else if (caseName == "sample-startup")
    {
        run = token => SampleStartupCase.RunWin32Async(executable, childArguments, token);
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
        run = token => DesignerStartupRecoveryCase.RunAsync(executable, childArguments[0], WriteReceipt, token);
    }
    else if (caseName == "designer-partial-source-save")
    {
        run = token => DesignerPartialSourceSaveCase.RunAsync(executable, WriteReceipt, token);
    }
    else if (caseName == "designer-partial-placement-refresh")
    {
        run = token => DesignerPartialPlacementRefreshCase.RunAsync(executable, WriteReceipt, token);
    }
    else if (caseName == "designer-shipping-properties")
    {
        run = token => DesignerShippingPropertiesCase.RunAsync(executable, WriteReceipt, token);
    }
    else if (caseName == "catalogue-startup")
    {
        run = token => SampleStartupCase.RunWin32Async(executable, childArguments, token);
    }
    else if (caseName == "rounded-renderer-pixels")
    {
        string renderer = childArguments[2];
        var options = new GubbTestOptions { Arguments = childArguments, AllowInitialCaptionClick = true };
        run = token => GubbTest.RunAsync(executable,
            (app, caseToken) => RoundedRendererPixelsCase.RunAsync(app, renderer, caseToken), options, token);
    }
    else
    {
        var options = new GubbTestOptions
        {
            Arguments = childArguments,
            PlaceInPrimaryLeftThird = placeInPrimaryLeftThird &&
                (caseName is "combined-gallery" or "clipboard-form" or "clipboard-shortcuts"),
            AllowInitialCaptionClick = true
        };
        run = token => GubbTest.RunAsync(executable, testCase!, options, token);
    }
}
else if (runnerArguments is [_, "--wslg", "--distribution", var distribution, "--app", var applicationPath, "--relay", var relayPath])
{
    if (caseName is "combined-gallery" or "gallery-link" or "data-grid-empty-exit" or "data-grid-locks" or "data-grid-double-click" or "xp-caption-actions" or "win7-caption-actions" or "win32-caption-held-theme" or "tool-window-caption" or "win7-caption-minimise" or "xp-win7-controls" or "collections-acceptance" or "designer-linked-css" or "designer-model-reopen" or "designer-source-models" or "designer-source-models-invalid-checkbox" or "designer-source-models-invalid-combobox" or "designer-calculator-startup" or "designer-document-startup" or "designer-workspace" or "designer-workspace-controls" or "designer-workspace-toolbox-enter" or "designer-id-rename" or "workbench" or "text-editor-middle-scroll" or "text-editor-shared-picker" or "text-editor-multiple-picker" or "text-editor-csharp-startup" or "button-space" or "message-box" or "tabs-close" or "data-grid-state" or "data-grid-virtualised-editing" or "clipboard-form" or "clipboard-shortcuts" or "combo-box-popup" or "context-menu-overflow" or "slider-values" or "retained-tab-command" or "retained-tab-drag" or "shipping-billing-keyboard" or "quote-tooltip" or "sample-startup" or "catalogue-startup")
        return UsageError($"The {caseName} case currently targets Win32 only.");
    if (string.IsNullOrWhiteSpace(distribution) || distribution.Contains('\0'))
        return UsageError("--distribution requires a named WSL distribution.");
    if (caseName == "textarea-wslg" && childArguments is not ["--textarea"])
        return UsageError("The textarea-wslg case requires the opted-in --textarea fixture.");
    if (!IsAbsoluteLinuxPath(applicationPath))
        return UsageError("--app requires an absolute Linux application apphost path for WSLg.");
    if (!IsAbsoluteLinuxPath(relayPath))
        return UsageError("--relay requires an absolute Linux Gubb.UiPilot.Runner apphost path.");
    if (caseName == "wslg-sample-startup" &&
        string.Equals(Path.GetFileNameWithoutExtension(applicationPath), "Gubb.Playground.Wayland", StringComparison.OrdinalIgnoreCase))
        return UsageError("The Playground ordinary route may open multiple windows; use wslg-catalogue-startup with a supported single-window mode.");

    var target = new GubbTestWslgTarget(distribution, applicationPath, relayPath);
    if (caseName == "wslg-sample-startup")
    {
        if (childArguments.Length != 0)
            return UsageError("The wslg-sample-startup case accepts no child arguments; it exercises the ordinary launch route.");
        run = token => SampleStartupCase.RunWslgAsync(target, childArguments, token);
    }
    else if (caseName == "wslg-catalogue-startup")
    {
        if (childArguments.Length != 1) return UsageError("The wslg-catalogue-startup case accepts exactly one checked-in Wayland catalogue mode.");
        PlaygroundSample? sample = PlaygroundSample.Samples.SingleOrDefault(candidate => candidate.Mode == childArguments[0]);
        if (sample is null || !sample.Wayland || sample.Group == "redirected" || sample.Mode is "--app-vulkan" or "--two-windows" or "--post-result")
            return UsageError($"'{childArguments[0]}' is not a supported Wayland catalogue startup mode.");
        run = token => SampleStartupCase.RunWslgAsync(target, childArguments, token);
    }
    else if (caseName == "combined-themes-wslg")
    {
        if (childArguments is not ["--combined-themes", "--message-box-test-proof"])
            return UsageError("The combined-themes-wslg case requires -- --combined-themes --message-box-test-proof.");
        run = token => CombinedThemesWaylandCase.RunAsync(target, token);
    }
    else if (caseName == "data-grid-wslg-wheel")
    {
        if (childArguments.Length != 0)
            return UsageError("The data-grid-wslg-wheel case uses the opted-in --data-grid-form --large fixture and accepts no child arguments.");
        run = token => DataGridWaylandWheelCase.RunAsync(target, token);
    }
    else
    {
        var options = new GubbTestOptions { Arguments = childArguments };
        run = token => GubbTest.RunAsync(target, testCase!, options, token);
    }
}
else
{
    return UsageError("Specify a Win32 or WSLg target using one of these command forms.");
}

using var cancellation = new CancellationTokenSource();
ConsoleCancelEventHandler cancel = (_, input) =>
{
    input.Cancel = true;
    cancellation.Cancel();
};
Console.CancelKeyPress += cancel;
try
{
    GubbTestReceipt receipt = await run(cancellation.Token);
    WriteReceipt(receipt);
    return 0;
}
catch (Exception error)
{
    bool cancelled = error is OperationCanceledException && cancellation.IsCancellationRequested;
    if (GubbTest.GetReceipt(error) is { } receipt)
    {
        WriteReceipt(receipt);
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
    Console.CancelKeyPress -= cancel;
}

static void WriteReceipt(GubbTestReceipt receipt) => Console.WriteLine(JsonSerializer.Serialize(receipt));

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
    await digit2.ClickAsync(token);
    await display.ExpectTextAsync("12", token);
    await add.ClickAsync(token);
    await add.ExpectFocusedAsync(token);
    var initialBounds = await ObserveCalculatorBoundsAsync(display, digit1, token);

    await window.PressAsync(GubbTestKey.F6, token);
    await display.ExpectTextAsync("12", token);
    await add.ExpectFocusedAsync(token);
    var firstThemeBounds = await ObserveCalculatorBoundsAsync(display, digit1, token);

    await digit7.ClickAsync(token);
    await display.ExpectTextAsync("7", token);
    await equals.ClickAsync(token);
    await display.ExpectTextAsync("19", token);

    // Five F6 presses return to the startup composition.
    for (int i = 0; i < 4; i++)
    {
        await window.PressAsync(GubbTestKey.F6, token);
        await display.ExpectTextAsync("19", token);
    }
    var restored = await ObserveCalculatorBoundsAsync(display, digit1, token);
    if (restored != initialBounds)
        throw new InvalidOperationException($"Calculator bounds did not return to their original viewport after theme cycling (first theme moved: {firstThemeBounds != initialBounds}).");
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
            case "--ui" when ui is null && value is ("html" or "csharp"): ui = value; break;
            case "--renderer" when renderer is null && value is ("gdi" or "vulkan"): renderer = value; break;
            case "--frame" when frame is null && value == "gubb": frame = value; break;
            default: return false;
        }
    }
    return renderer is not null && frame is not null;
}

static string GetCalculatorRenderer(string[] arguments)
{
    int index = Array.IndexOf(arguments, "--renderer");
    return index >= 0 && arguments[index + 1] == "gdi" ? "GDI" : "Vulkan";
}

static bool ReadCalculatorLightPreference()
{
    if (!OperatingSystem.IsWindows())
        throw new PlatformNotSupportedException("Calculator startup preference validation is qualified for Win32 only.");
    const string subKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    const string valueName = "AppsUseLightTheme";
    try
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(subKey, writable: false);
        if (key is null || !key.GetValueNames().Contains(valueName, StringComparer.OrdinalIgnoreCase) ||
            key.GetValueKind(valueName) != RegistryValueKind.DWord ||
            key.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not int value || value is not (0 or 1))
            throw new InvalidOperationException("AppsUseLightTheme must be a readable DWORD with value 0 or 1 before Calculator can be launched.");
        return value == 1;
    }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
    {
        throw new InvalidOperationException("AppsUseLightTheme could not be read before Calculator launch; refusing to guess the startup theme.", error);
    }
}

static void VerifyCalculatorStartup(GubbTestReceipt receipt, bool expectedLight)
{
    try
    {
        bool actualLight = ReadCalculatorLightPreference();
        string expected = expectedLight ? "Calculator starting theme: Gubb Light" : "Calculator starting theme: Gubb Dark";
        string[] diagnostics = receipt.StandardOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Where(line => line.StartsWith("Calculator starting theme:", StringComparison.Ordinal)).ToArray();
        if (actualLight == expectedLight && diagnostics.Length == 1 && diagnostics[0] == expected)
            return;
        throw new InvalidDataException($"Calculator startup theme did not match the stable AppsUseLightTheme preference. Expected one '{expected}' diagnostic; observed {diagnostics.Length} startup diagnostic(s), preference stable={actualLight == expectedLight}.");
    }
    catch (Exception error)
    {
        error.Data["Gubb.UiPilot.Receipt"] = receipt;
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

static int UsageError(string error)
{
    Console.Error.WriteLine(error);
    WriteUsage(Console.Error);
    return 2;
}

static void WriteUsage(TextWriter output)
{
    output.WriteLine("Usage: Gubb.UiPilot.Runner <case> --app <absolute-linux-apphost> [-- <child-arguments...>] (Linux: counter, counter-inspect, calculator, button-semantics, progress-bar-form, clipboard-form)");
    output.WriteLine("Usage: Gubb.UiPilot.Runner <case> --app <published-exe> [-- <child-arguments...>]");
    output.WriteLine("       Gubb.UiPilot.Runner window-screenshot --app <published-exe> --output <file.png> [-- <child-arguments...>]");
    output.WriteLine("       Gubb.UiPilot.Runner <xp-caption-actions|win7-caption-actions|win32-caption-held-theme|combined-gallery|clipboard-form|clipboard-shortcuts> --app <published-exe> --left-third [-- <child-arguments...>]");
    output.WriteLine("       Gubb.UiPilot.Runner <case> --wslg --distribution <distro> --app <absolute-linux-apphost> --relay <absolute-linux-relay-apphost> [-- <child-arguments...>]");
    output.WriteLine("Cases: calculator, counter, counter-inspect (Linux diagnostic), calculator-theme (Win32), calculator-xp-caption (Win32), calendar-date (Win32), status-bar-band (Win32), list-view-resize (Win32), property-grid-form (Win32), tabs-themes, tabs-close (Win32), combined-gallery (Win32), gallery-link (Win32), combined-themes-wslg (WSLg), xp-caption-actions (Win32), win7-caption-actions (Win32), win32-caption-held-theme (Win32), tool-window-caption (Win32), win7-caption-minimise (Win32), xp-win7-controls (Win32), collections-acceptance (Win32), progress-bar-form, slider-values (Win32), button-semantics, button-space (Win32), data-grid-editing, data-grid-double-click (Win32), data-grid-empty-exit (Win32), data-grid-locks (Win32), data-grid-virtualised-editing (Win32), data-grid-wslg-wheel (WSLg), jobs-desk-quantity, textarea (Win32), textarea-wslg (WSLg), text-editor-themes, text-editor-caret-clip (Win32), text-editor-csharp-startup (Win32), rounded-renderer-pixels (Win32), designer-linked-css (Win32), designer-model-reopen (Win32), designer-source-models (Win32), designer-source-models-invalid-checkbox (Win32), designer-source-models-invalid-combobox (Win32), designer-calculator-startup (Win32), designer-document-startup (Win32), designer-startup-recovery (Win32: html|linked-css), designer-partial-source-save (Win32), designer-partial-placement-refresh (Win32), designer-shipping-properties (Win32), designer-workspace (Win32), designer-workspace-controls (Win32), designer-workspace-toolbox-enter (Win32), designer-id-rename (Win32), workbench (Win32), text-editor-middle-scroll (Win32), text-editor-shared-picker (Win32), text-editor-multiple-picker (Win32), message-box (Win32), data-grid-state (Win32), clipboard-form, clipboard-shortcuts (Win32), combo-box-popup (Win32), context-menu-overflow (Win32), retained-tab-command (Win32), retained-tab-drag (Win32), shipping-billing-keyboard (Win32), picker-fields (Win32), colour-picker-channel (Win32), quote-tooltip (Win32), sample-startup (Win32), catalogue-startup (Win32), wslg-sample-startup (WSLg), wslg-catalogue-startup (WSLg)");
}
