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

    internal static async Task RunX11ContextKeysAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        if (window.Session is not X11GubbTestSession x11)
            throw new InvalidOperationException("The X11 context-key case requires an authenticated X11 session.");

        GubbTestElement target = window.ById("menu-target");
        GubbTestElement providerCount = window.ById("menu-provider-count");
        await target.ClickAsync(token);
        await target.ExpectFocusedAsync(token);
        await window.ById("menu-status").ExpectTextAsync("The first menu action is disabled.", token);
        await providerCount.ExpectTextAsync("0", token);

        await x11.MovePointerToAsync("menu-restore", TimeSpan.Zero, token);
        await target.ExpectFocusedAsync(token);

        await OpenAndDismissContextMenuAsync(window, x11, target,
            GubbTestX11ContextKey.ShiftF10, expectedProviderCalls: 1, token);
        await window.PressAsync(GubbTestKey.Space, token);
        await window.ById("menu-status").ExpectTextAsync("All menu actions are disabled.", token);
        await providerCount.ExpectTextAsync("1", token);

        await OpenAndDismissContextMenuAsync(window, x11, target,
            GubbTestX11ContextKey.Menu, expectedProviderCalls: 2, token);
        await x11.HoldMenuKeyAsync(TimeSpan.FromMilliseconds(700), token);
        GubbTestMenuSnapshot heldMenu = await RequireContextMenuAsync(window, token);
        await window.DismissMenuAsync(heldMenu, token);
        await target.ExpectFocusedAsync(token);
        await RequireProviderCallsAsync(providerCount, 3, token);

        await x11.PressContextKeyAsync(GubbTestX11ContextKey.F10, token);
        if (await window.ReadMenuAsync(token) is not null)
            throw new InvalidOperationException("Bare F10 opened a popup instead of focusing the File menu header.");
        await window.ById("file").ExpectFocusedAsync(token);
        await RequireProviderCallsAsync(providerCount, 3, token);

        await x11.PressContextKeyAsync(GubbTestX11ContextKey.F10, token, requiredFocusedElementId: "file");
        if (await window.ReadMenuAsync(token) is not null)
            throw new InvalidOperationException("The guarded second F10 opened a popup instead of returning focus to the menu target.");
        await target.ExpectFocusedAsync(token);
        await RequireProviderCallsAsync(providerCount, 3, token);

        await x11.PressContextKeyAsync(GubbTestX11ContextKey.ControlMenu, token);
        if (await window.ReadMenuAsync(token) is not null)
            throw new InvalidOperationException("Control+Menu opened a menu while the context target had focus.");
        await RequireProviderCallsAsync(providerCount, 3, token);
        await target.ExpectFocusedAsync(token);
        await window.PressAsync(GubbTestKey.Space, token);
        await window.ById("menu-status").ExpectTextAsync("All menu actions are enabled.", token);

        GubbTestElement restore = window.ById("menu-restore");
        await restore.ClickAsync(token);
        await restore.ExpectFocusedAsync(token);
        await x11.MovePointerToAsync("menu-target", TimeSpan.Zero, token);
        await x11.PressContextKeyAsync(GubbTestX11ContextKey.Menu, token);
        await providerCount.ExpectTextAsync("empty", token);
        if (await window.ReadMenuAsync(token) is not null)
            throw new InvalidOperationException("An empty provider opened a context menu.");
        await restore.ExpectFocusedAsync(token);
    }

    private static async Task OpenAndDismissContextMenuAsync(GubbTestWindow window, X11GubbTestSession x11,
        GubbTestElement target, GubbTestX11ContextKey key, int expectedProviderCalls, CancellationToken token)
    {
        await target.ExpectFocusedAsync(token);
        await x11.PressContextKeyAsync(key, token);
        GubbTestMenuSnapshot menu = await RequireContextMenuAsync(window, token);
        if (menu.Rows.SingleOrDefault(row => row.Level == 0 && row.Label == "Update status") is not
            { Kind: "action", Checked: true })
            throw new InvalidOperationException("The focused X11 context menu did not show the checked Update status action.");

        await window.DismissMenuAsync(menu, token);
        if (await window.ReadMenuAsync(token) is not null)
            throw new InvalidOperationException("Escape left the X11 context menu open.");
        await target.ExpectFocusedAsync(token);
        await RequireProviderCallsAsync(window.ById("menu-provider-count"), expectedProviderCalls, token);
    }

    private static async Task<GubbTestMenuSnapshot> RequireContextMenuAsync(GubbTestWindow window,
        CancellationToken token)
    {
        GubbTestMenuSnapshot? menu = await window.ReadMenuAsync(token);
        if (menu is not { HeaderId: null, HasOpenSubmenu: false, Rows.Count: > 0 })
            throw new InvalidOperationException("The focused X11 context key did not open one root context menu.");
        return menu;
    }

    private static Task RequireProviderCallsAsync(GubbTestElement providerCount, int expected,
        CancellationToken token) => providerCount.ExpectTextAsync(expected.ToString(System.Globalization.CultureInfo.InvariantCulture), token);

    internal static async Task RunX11PointerAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        var x11 = (X11GubbTestSession)window.Session;
        GubbTestElement file = window.ById("file");
        GubbTestElement status = window.ById("menu-status");

        GubbTestElement editor = window.ById("menu-document");
        GubbTestTextEditorScrollState top = await editor.ReadTextEditorScrollAsync(token);
        await editor.WheelAsync(GubbTestWheelAxis.Vertical, -1, token);
        double offset = (await editor.ReadTextEditorScrollAsync(token)).VerticalOffset;
        if (offset <= top.VerticalOffset || offset >= top.VerticalUpperBound)
            throw new InvalidOperationException("Wheel down did not move the document to an intermediate offset.");

        GubbTestMenuSnapshot opened = await file.OpenMenuAsync(token);
        GubbTestMenuSnapshot down = await ScrollFileAsync(opened, -1);
        if (HighestVisibleRootIndex(down) <= HighestVisibleRootIndex(opened))
            throw new InvalidOperationException("X11 button 5 did not reveal later File commands.");

        GubbTestMenuSnapshot up = await ScrollFileAsync(down, 1);
        if (!up.Rows.Select(row => row.Index).SequenceEqual(opened.Rows.Select(row => row.Index)))
            throw new InvalidOperationException("X11 button 4 did not restore the original File commands.");

        GubbTestMenuRow update = up.Rows.Single(row => row.Level == 0 && row.Label == "Update status");
        GubbTestMenuActionResult action = await file.ActivateMenuRowAsync(update, token);
        if (action.Outcome != GubbTestMenuActionOutcome.PopupRetired || action.InsertedInputEvents == 0)
            throw new InvalidOperationException("Clicking Update status did not retire the File menu.");
        await status.ExpectTextAsync("Menu action invoked 1 time(s).", token);
        await x11.CheckIndependentClickAsync(token);

        // A subsequent menu needs its own grab. Dismissing it must release that grab too.
        GubbTestMenuSnapshot reopened = await file.OpenMenuAsync(token);
        await x11.LeaveMenuAsync(reopened, FindWheelAnchor(reopened), token);
        await file.DismissMenuAsync(token);
        await x11.CheckIndependentClickAsync(token);
        await status.ExpectTextAsync("Menu action invoked 1 time(s).", token);
        await editor.WheelAsync(GubbTestWheelAxis.Vertical, 1, token);
        if ((await editor.ReadTextEditorScrollAsync(token)).VerticalOffset != top.VerticalOffset)
            throw new InvalidOperationException("Wheel up after menu dismissal did not restore the document.");
        await window.ById("menu-target").ClickAsync(token);
        await status.ExpectTextAsync("The first menu action is disabled.", token);

        async Task<GubbTestMenuSnapshot> ScrollFileAsync(GubbTestMenuSnapshot current, int detents)
        {
            await window.WheelMenuAsync(current, FindWheelAnchor(current), detents, token);
            if ((await editor.ReadTextEditorScrollAsync(token)).VerticalOffset != offset)
                throw new InvalidOperationException("The File menu passed wheel input to the editor beneath it.");
            GubbTestMenuSnapshot? next = await window.ReadMenuAsync(token);
            if (next?.ObservedMenu is not { } after || !SamePane(opened.ObservedMenu!, after))
                throw new InvalidOperationException("The File menu changed owner or pane during wheel input.");
            return next;
        }
    }

    private const int MaximumWheelActions = 64;
    private const int MaximumWheelActionsWithoutNewRows = 8;

    internal static async Task<GubbTestReceipt> RunAsync(string executable, string[] childArguments,
        string? screenshotBasePath, CancellationToken token)
    {
        bool themed = childArguments.Contains("--theme", StringComparer.Ordinal);
        if (screenshotBasePath is not null && !themed)
            throw new ArgumentException("--output screenshots require a themed Win32 File menu run.", nameof(screenshotBasePath));
        string? theme = themed ? childArguments[Array.IndexOf(childArguments, "--theme") + 1] : null;
        int rendererIndex = Array.IndexOf(childArguments, "--renderer");
        string renderer = rendererIndex >= 0 ? childArguments[rendererIndex + 1] : "vulkan";
        bool compactGdi = !OperatingSystem.IsLinux() && !themed && renderer == "gdi";
        string? rootScreenshotPath = screenshotBasePath is null ? null : WindowScreenshotCase.ValidateOutputPath(screenshotBasePath);
        string? submenuScreenshotPath = rootScreenshotPath is null ? null : MakeScreenshotPath(rootScreenshotPath, "submenu-open");
        string[] arguments = childArguments.Length == 0
            ? ["--context-menu-form", "--short-initial"]
            : childArguments;
        var options = new GubbTestOptions { Arguments = arguments, AllowInitialCaptionClick = true };
        GubbTestReceipt receipt = await GubbTest.RunAsync(executable, async (app, cancellation) =>
        {
            GubbTestWindow window = app.MainWindow;
            if (rendererIndex >= 0 || themed)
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

            if (compactGdi)
            {
                initial = await SwitchHeaderAndResizeCompactMenuAsync(window, file, target, cancellation);
                expectedMenu = initial.ObservedMenu ??
                    throw new InvalidOperationException("The reopened File menu did not return its exact observed MenuV2 identity.");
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
        if (!OperatingSystem.IsLinux() && (rendererIndex >= 0 || themed))
        {
            string expectedRenderer = renderer == "gdi" ? "GDI" : "Vulkan";
            if (receipt.Window is not { Host: "Win32", Renderer: var observedRenderer, Frame: "Gubb-drawn" } || observedRenderer != expectedRenderer)
                throw new InvalidOperationException($"Expected Win32 {expectedRenderer} Gubb-drawn frame; observed host={receipt.Window?.Host ?? "none"}, renderer={receipt.Window?.Renderer ?? "none"}, frame={receipt.Window?.Frame ?? "none"}.");
        }
        return receipt;
    }

    private static async Task<GubbTestMenuSnapshot> SwitchHeaderAndResizeCompactMenuAsync(
        GubbTestWindow window, GubbTestElement file, GubbTestElement target, CancellationToken cancellation)
    {
        await file.DismissMenuAsync(cancellation);
        if (await window.ReadMenuAsync(cancellation) is not null)
            throw new InvalidOperationException("Escape did not retire the initially open File menu.");
        await target.ExpectFocusedAsync(cancellation);

        GubbTestElement edit = window.ById("edit");
        GubbTestMenuSnapshot editMenu = await edit.OpenMenuAsync(cancellation);
        if (editMenu.HeaderId != "edit" || !editMenu.Rows.Any(row => row.Level == 0 &&
            row.Label == "Undo sample change" && row.Enabled))
            throw new InvalidOperationException("The separate Edit opening did not expose its enabled action.");

        await edit.DismissMenuAsync(cancellation);
        if (await window.ReadMenuAsync(cancellation) is not null)
            throw new InvalidOperationException("Escape did not retire the switched Edit menu.");
        await target.ExpectFocusedAsync(cancellation);

        GubbTestWindowGeometry beforeResize = await window.ReadGeometryAsync(cancellation);
        GubbTestWindowGeometry enlarged = await window.ResizeRightEdgeAsync(
            beforeResize.ContentWidth + 120, cancellation);
        if (enlarged.Id != beforeResize.Id || enlarged.ContentWidth <= beforeResize.ContentWidth)
            throw new InvalidOperationException("The compact menu window did not enlarge from its authenticated right edge.");

        GubbTestWindowGeometry restored = await window.ResizeRightEdgeAsync(beforeResize.ContentWidth, cancellation);
        if (restored.Id != beforeResize.Id || Math.Abs(restored.ContentWidth - beforeResize.ContentWidth) > 1)
            throw new InvalidOperationException("The compact menu window did not return to its original width.");

        GubbTestMenuSnapshot reopened = await file.OpenMenuAsync(cancellation);
        if (reopened.HeaderId != "file")
            throw new InvalidOperationException("The File menu did not reopen after the header switch and resize.");

        return reopened;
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
