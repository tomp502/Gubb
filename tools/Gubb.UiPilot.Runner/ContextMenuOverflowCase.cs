using Gubb.UiPilot;
using Gubb.UiPilot.Protocol;

internal static class ContextMenuOverflowCase
{
    internal static async Task RunFocusAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestElement target = window.ById("menu-target");
        await target.ClickAsync(token);
        await target.ExpectFocusedAsync(token);
        await window.ById("menu-status").ExpectTextAsync("The first menu action is disabled.", token);

        GubbTestElement file = window.ById("file");
        GubbTestMenuSnapshot opened = await file.OpenMenuAsync(token);
        if (!opened.Rows.Any(row => row.Level == 0 && row.Label == "Update status"))
            throw new InvalidOperationException("File did not show the expected root action.");

        await file.DismissMenuAsync(token);
        if (await window.ReadMenuAsync(token) is not null)
            throw new InvalidOperationException("Escape left a menu open.");
        await target.ExpectFocusedAsync(token);
        await window.PressAsync(GubbTestKey.Space, token);
        await window.ById("menu-status").ExpectTextAsync("All menu actions are disabled.", token);
    }

    private const int MaximumWheelActions = 64;
    private const int MaximumWheelActionsWithoutNewRows = 8;

    internal static async Task<GubbTestReceipt> RunAsync(string executable, string[] childArguments,
        string? screenshotBasePath, CancellationToken token)
    {
        bool themed = childArguments.Length != 0;
        if (screenshotBasePath is not null && !themed)
            throw new ArgumentException("--output screenshots require a themed Win32 File menu run.", nameof(screenshotBasePath));
        string? theme = themed ? childArguments[3] : null;
        string? renderer = themed ? childArguments[5] : null;
        string? rootScreenshotPath = screenshotBasePath is null ? null : WindowScreenshotCase.ValidateOutputPath(screenshotBasePath);
        string? submenuScreenshotPath = rootScreenshotPath is null ? null : MakeScreenshotPath(rootScreenshotPath, "submenu-open");
        string[] arguments = themed
            ? childArguments
            : ["--context-menu-form", "--short-initial"];
        var options = new GubbTestOptions { Arguments = arguments, AllowInitialCaptionClick = true };
        GubbTestReceipt receipt = await GubbTest.RunAsync(executable, async (app, cancellation) =>
        {
            GubbTestWindow window = app.MainWindow;
            if (themed)
            {
                GubbTestWindowGeometry geometry = await window.ReadGeometryAsync(cancellation);
                string expectedRenderer = renderer == "gdi" ? "GDI" : "Vulkan";
                if (geometry.Host != "Win32" || geometry.Renderer != expectedRenderer || geometry.Frame != "Gubb-drawn")
                    throw new InvalidOperationException($"Expected Win32 {expectedRenderer} Gubb-drawn frame before input; observed host={geometry.Host}, renderer={geometry.Renderer}, frame={geometry.Frame}.");
            }
            if (themed)
                await window.ById("menu-status").ExpectTextAsync(
                    theme == "xp-blue" ? "Starting theme: Windows XP Blue." : "Starting theme: Windows 7.", cancellation);
            GubbTestElement target = window.ById("menu-target");
            await target.ClickAsync(cancellation);
            await target.ExpectFocusedAsync(cancellation);

            GubbTestElement file = window.ById("file");
            GubbTestMenuSnapshot initial = await file.OpenMenuAsync(cancellation);
            TestingMenuSnapshot expectedMenu = initial.ObservedMenu ??
                throw new InvalidOperationException("The File menu did not return its exact observed MenuV2 identity.");
            GubbTestMenuRow disabledCheckedItem = initial.Rows.SingleOrDefault(row =>
                row.Level == 0 && row.Label == "Update status") ??
                throw new InvalidOperationException("The initial File menu did not expose its first Update status action.");
            if (disabledCheckedItem.Enabled || !disabledCheckedItem.Checked)
                throw new InvalidOperationException("The initial File menu did not expose its disabled checked first action.");
            if (initial.Rows.Any(row => row.Level == 0 && row.Label == "Show menu navigation help"))
                throw new InvalidOperationException("The short File menu unexpectedly showed its navigation-help action before scrolling.");
            if (rootScreenshotPath is not null)
                await CaptureMenuScreenshotAsync(window, rootScreenshotPath, cancellation);
            if (themed)
            {
                await file.DismissMenuAsync(cancellation);
                if (await window.ReadMenuAsync(cancellation) is not null)
                    throw new InvalidOperationException("Escape did not retire the opened File menu.");
                await target.ExpectFocusedAsync(cancellation);

                initial = await file.OpenMenuAsync(cancellation);
                expectedMenu = initial.ObservedMenu ??
                    throw new InvalidOperationException("The reopened File menu did not return its exact observed MenuV2 identity.");
                if (initial.Rows.SingleOrDefault(row => row.Level == 0 && row.Label == "Update status") is not
                    { Enabled: false, Checked: true })
                    throw new InvalidOperationException("The reopened File menu did not retain its disabled checked first action.");
            }
            GubbTestMenuRow anchor = initial.Rows.FirstOrDefault(row => row.Level == 0 && row.Enabled && row.Kind == "action")
                ?? throw new InvalidOperationException("The initially clipped File menu has no visible enabled root row for wheel admission.");

            GubbTestMenuSnapshot current = initial;
            GubbTestMenuRow? command = null;
            int highestVisibleIndex = HighestVisibleRootIndex(current);
            int actionsWithoutNewRows = 0;
            for (int action = 0; action < MaximumWheelActions && command is null; action++)
            {
                GubbTestMenuRow currentAnchor = action == 0 ? anchor : FindWheelAnchor(current);
                await window.WheelMenuAsync(current, currentAnchor, detents: -8, cancellation);

                current = await window.ReadMenuAsync(cancellation) ??
                    throw new InvalidDataException("The File menu disappeared after a confirmed wheel action.");
                if (current.ObservedMenu is not { } observed || !SamePane(expectedMenu, observed))
                    throw new InvalidOperationException("The File menu owner or popup pane changed during wheel scrolling.");

                GubbTestMenuRow? navigationHelp = current.Rows.SingleOrDefault(row => row.Level == 0 &&
                    row.Label == "Show menu navigation help" && row.Kind == "action");
                bool laterRootRowVisible = navigationHelp is not null && current.Rows.Any(row =>
                    row.Level == 0 && row.Index > navigationHelp.Index);
                if (navigationHelp is not null && laterRootRowVisible)
                {
                    command = navigationHelp;
                    break;
                }

                int nextHighestVisibleIndex = HighestVisibleRootIndex(current);
                if (nextHighestVisibleIndex > highestVisibleIndex)
                {
                    highestVisibleIndex = nextHighestVisibleIndex;
                    actionsWithoutNewRows = 0;
                }
                else if (++actionsWithoutNewRows >= MaximumWheelActionsWithoutNewRows)
                {
                    throw new InvalidOperationException("Confirmed menu wheel input did not reveal any later root rows.");
                }
            }

            if (command is null)
                throw new InvalidOperationException($"The File menu action did not become visible within {MaximumWheelActions} confirmed wheel actions.");

            await window.ById("file").ActivateMenuRowAsync(command, cancellation);
            await window.ById("menu-status").ExpectTextAsync("Use Up and Down to select an action, then Enter to run it.", cancellation);
            await target.ExpectFocusedAsync(cancellation);

            if (themed)
            {
                GubbTestMenuSnapshot root = await window.ById("file").OpenMenuAsync(cancellation);
                GubbTestMenuRow submenu = root.Rows.Single(row => row.Level == 0 && row.Label == "Status and count" && row.Kind == "submenu");
                if (!submenu.Enabled) throw new InvalidDataException("The exact Status and count submenu was disabled.");
                GubbTestMenuActionResult opened = await window.ById("file").ActivateMenuRowAsync(submenu, cancellation);
                if (opened is not { Outcome: GubbTestMenuActionOutcome.SubmenuOpened, AttemptedInputEvents: 0, InsertedInputEvents: 0 })
                    throw new InvalidOperationException("The exact Status and count submenu did not open from the verified hover.");
                GubbTestMenuSnapshot child = await window.ReadMenuAsync(cancellation) ??
                    throw new InvalidDataException("The exact Status and count submenu did not open.");
                if (child.ObservedMenu is not { } observed || observed.HeaderId != "file" ||
                    observed.HeaderRegistrationId != root.ObservedMenu?.HeaderRegistrationId ||
                    observed.HeaderAttachment != root.ObservedMenu?.HeaderAttachment ||
                    observed.SessionVersion != root.ObservedMenu?.SessionVersion ||
                    observed.OperationSerial != root.ObservedMenu?.OperationSerial ||
                    !observed.HasOpenSubmenu || observed.ChildGeneration == 0 ||
                    observed.ChildOpenerIndex != submenu.Index)
                    throw new InvalidDataException("The child menu did not retain the exact File menu identity and submenu generation.");
                if (submenuScreenshotPath is not null)
                    await CaptureMenuScreenshotAsync(window, submenuScreenshotPath, cancellation);
                GubbTestMenuRow checkedDisabled = child.Rows.Single(row => row.Level == 1 && row.Label == "Update status");
                if (checkedDisabled.Enabled || !checkedDisabled.Checked)
                    throw new InvalidDataException("The exact checked disabled child row did not expose its expected state.");
                GubbTestMenuRow checkedAction = child.Rows.Single(row => row.Level == 1 && row.Label == "Checked choice (callback leaves it unchanged)");
                if (!checkedAction.Enabled || !checkedAction.Checked)
                    throw new InvalidDataException("The checked choice child action did not expose its expected enabled checked state.");
                GubbTestMenuActionResult action = await window.ById("file").ActivateMenuRowAsync(checkedAction, cancellation);
                if (action is not { Outcome: GubbTestMenuActionOutcome.PopupRetired, AttemptedInputEvents: 2, InsertedInputEvents: 2 })
                    throw new InvalidOperationException("The exact checked child action did not receive its guarded click.");
                await window.ById("menu-status").ExpectTextAsync("Checked choice remains checked.", cancellation);
                await target.ExpectFocusedAsync(cancellation);
            }
        }, options, token);
        if (themed)
        {
            string expectedRenderer = renderer == "gdi" ? "GDI" : "Vulkan";
            if (receipt.Window is not { Host: "Win32", Renderer: var observedRenderer, Frame: "Gubb-drawn" } || observedRenderer != expectedRenderer)
                throw new InvalidOperationException($"Expected Win32 {expectedRenderer} Gubb-drawn frame; observed host={receipt.Window?.Host ?? "none"}, renderer={receipt.Window?.Renderer ?? "none"}, frame={receipt.Window?.Frame ?? "none"}.");
        }
        return receipt;
    }

    private static string MakeScreenshotPath(string validatedOutputPath, string state)
    {
        string directory = Path.GetDirectoryName(validatedOutputPath)!;
        string path = Path.Combine(directory, $"{Path.GetFileNameWithoutExtension(validatedOutputPath)}-{state}.png");
        return WindowScreenshotCase.ValidateOutputPath(path);
    }

    private static async Task CaptureMenuScreenshotAsync(GubbTestWindow window, string outputPath, CancellationToken token)
    {
        GubbTestScreenshot screenshot = await window.CaptureScreenshotAsync(token);
        WindowScreenshotCase.PublishScreenshot(outputPath, screenshot, token);
    }

    private static bool SamePane(TestingMenuSnapshot expected, TestingMenuSnapshot current) =>
        current.HeaderId == expected.HeaderId && current.HeaderRegistrationId == expected.HeaderRegistrationId &&
        current.HeaderAttachment == expected.HeaderAttachment && current.SessionVersion == expected.SessionVersion &&
        current.OperationSerial == expected.OperationSerial && current.HasOpenSubmenu == expected.HasOpenSubmenu &&
        current.ChildGeneration == expected.ChildGeneration && current.ChildOpenerIndex == expected.ChildOpenerIndex;

    private static int HighestVisibleRootIndex(GubbTestMenuSnapshot menu) =>
        menu.Rows.Where(row => row.Level == 0).Select(row => row.Index).DefaultIfEmpty(-1).Max();

    private static GubbTestMenuRow FindWheelAnchor(GubbTestMenuSnapshot menu)
    {
        GubbTestMenuRow[] visibleActions = menu.Rows
            .Where(row => row.Level == 0 && row.Enabled && row.Kind == "action")
            .ToArray();
        if (visibleActions.Length == 0)
            throw new InvalidOperationException("The current File menu pane has no visible enabled action for the next wheel input.");

        return visibleActions[visibleActions.Length / 2];
    }
}
