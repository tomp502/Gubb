using System.Diagnostics;
using Gubb.UiPilot;

internal static class ControlsVisualsCase
{
    private const int ToolbarCommandCount = 26;

    internal static async Task RunAsync(GubbTestApp app, string screenshotBasePath, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        DateOnly today = DateOnly.FromDateTime(DateTime.Today);
        string calendarSelectedPath = MakeScreenshotPath(screenshotBasePath, "calendar-selected-focus");
        string calendarBackPath = MakeScreenshotPath(screenshotBasePath, "calendar-back-months");
        string calendarTodayPath = MakeScreenshotPath(screenshotBasePath, "calendar-today-marker");
        string datePickerPopupPath = MakeScreenshotPath(screenshotBasePath, "datepicker-popup");
        string toolbarPopupPath = MakeScreenshotPath(screenshotBasePath, "toolbar-clipped-popup");
        string toolbarMenuTimeoutPath = MakeScreenshotPath(screenshotBasePath, "toolbar-menu-timeout");

        GubbTestCalendarDate calendar = window.CalendarDate("visual-calendar");
        GubbTestCalendarDateState initialCalendar = await calendar.ReadStateAsync(token);
        if (initialCalendar is not { Kind: "Calendar", Visible: true, Enabled: true,
            SelectedDate: var selectedDate, CandidateDate: var candidateDate, DisplayMonth: var displayMonth } ||
            selectedDate != today || candidateDate != today || displayMonth != new DateOnly(today.Year, today.Month, 1))
            throw new InvalidDataException("The Calendar did not start in the current month with today selected as its candidate.");

        DateOnly referenceDate = today.Day == 1 ? today.AddDays(1) : today.AddDays(-1);
        GubbTestElement todayButton = window.ById("visual-calendar-today");
        GubbTestElement referenceButton = window.ById("visual-calendar-reference");
        await referenceButton.ClickAsync(token);
        GubbTestCalendarDateState referenceCalendar = await calendar.ReadStateAsync(token);
        if (referenceCalendar.SelectedDate != referenceDate || referenceCalendar.CandidateDate != referenceDate)
            throw new InvalidOperationException("Clicking the neighbouring Calendar day did not select and focus that day.");

        GubbTestKey towardToday = referenceDate < today ? GubbTestKey.Right : GubbTestKey.Left;
        await window.PressAsync(towardToday, token);
        GubbTestCalendarDateState pendingToday = await calendar.ReadStateAsync(token);
        if (pendingToday.SelectedDate != referenceDate || pendingToday.CandidateDate != today)
            throw new InvalidOperationException("The Calendar arrow did not move keyboard focus back to today without committing the selection.");
        await window.PressAsync(GubbTestKey.Enter, token);
        await todayButton.ExpectFocusedAsync(token);
        GubbTestCalendarDateState focusedCalendar = await calendar.ReadStateAsync(token);
        if (focusedCalendar.SelectedDate != today || focusedCalendar.CandidateDate != today)
            throw new InvalidOperationException("Enter did not commit today's focused Calendar candidate.");

        var (selectedGeometry, selectedScreenshot) = await RunnerScreenshotSupport.CaptureStableAsync(window, token);
        Capture(calendarSelectedPath, selectedScreenshot, token);
        GubbTestControlState focusedToday = await todayButton.ReadStateAsync(token);
        if (focusedToday is not { Status: GubbTestControlStateStatus.Present, Kind: "Button", Focused: true, Bounds: not null })
            throw new InvalidOperationException("The selected Calendar today cell did not retain actual keyboard focus and bounds.");
        RequireTodayMarker(selectedScreenshot, selectedGeometry, window.WindowInfo!, focusedToday.Bounds,
            new(255, 240, 166), "selected and focused today");

        await window.ById("visual-calendar-month").ClickAsync(token);
        GubbTestControlState backButton = await window.ById("visual-calendar-back").ReadStateAsync(token);
        if (backButton is not { Status: GubbTestControlStateStatus.Present, Kind: "Button", Enabled: true, Visible: true, Bounds: not null })
            throw new InvalidOperationException("The Calendar Back button did not appear in month view at normal size.");
        await CaptureWindowAsync(window, calendarBackPath, token);
        await window.ById("visual-calendar-back").ClickAsync(token);
        GubbTestCalendarDateState returnedCalendar = await calendar.ReadStateAsync(token);
        if (returnedCalendar.DisplayMonth != new DateOnly(today.Year, today.Month, 1) || returnedCalendar.SelectedDate != today)
            throw new InvalidOperationException("Calendar Back did not return to the original month without changing the selected date.");

        await window.ById("visual-calendar-reference").ClickAsync(token);
        GubbTestCalendarDateState movedCalendar = await calendar.ReadStateAsync(token);
        if (movedCalendar.SelectedDate == today || movedCalendar.CandidateDate == today)
            throw new InvalidOperationException("Selecting a neighbouring date did not move selection and focus off today.");
        var (todayGeometry, todayScreenshot) = await RunnerScreenshotSupport.CaptureStableAsync(window, token);
        Capture(calendarTodayPath, todayScreenshot, token);
        GubbTestControlState unfocusedToday = await todayButton.ReadStateAsync(token);
        GubbTestControlState referenceDay = await window.ById("visual-calendar-reference").ReadStateAsync(token);
        if (unfocusedToday is not { Status: GubbTestControlStateStatus.Present, Visible: true, Focused: false, Bounds: not null } ||
            referenceDay is not { Status: GubbTestControlStateStatus.Present, Focused: true })
            throw new InvalidOperationException("Calendar date selection did not move actual focus away from today.");
        RequireTodayMarker(todayScreenshot, todayGeometry, window.WindowInfo!, unfocusedToday.Bounds,
            new(154, 98, 0), "unselected and unfocused today");

        GubbTestControlState calendarHeader = await window.ById("visual-calendar-month").ReadStateAsync(token);
        GubbTestBounds? clippedHeader = calendarHeader.ClipBounds;
        bool calendarHeaderIsVisible = calendarHeader.Status == GubbTestControlStateStatus.Present &&
            calendarHeader.Bounds is not null && clippedHeader is { Width: > 0, Height: > 0 };
        if (!calendarHeaderIsVisible)
            throw new InvalidOperationException("The Calendar month header did not have visible committed bounds before opening the DatePicker.");
        RunnerScreenshotSupport.PixelPatch beforePopup = CaptureControlPatch(todayScreenshot, todayGeometry,
            window.WindowInfo!, clippedHeader!);
        GubbTestCalendarDate picker = window.CalendarDate("visual-date-picker");
        GubbTestCalendarDateState closedPicker = await picker.ReadStateAsync(token);
        if (closedPicker.SelectedDate != today || closedPicker.PopupGeneration is not null)
            throw new InvalidDataException("The DatePicker did not start closed with today's date selected.");
        await window.ById("visual-date-picker-disclosure").ClickAsync(token);
        GubbTestCalendarDateState openPicker = await picker.ReadStateAsync(token);
        if (openPicker.PopupGeneration is not > 0 || openPicker.DisplayMonth != new DateOnly(today.Year, today.Month, 1) ||
            openPicker.SelectedDate != today || openPicker.CalendarSelectedDate != today || openPicker.CandidateDate != today)
            throw new InvalidOperationException("The DatePicker popup did not open over the Calendar with today selected and focused.");
        var (popupGeometry, popupScreenshot) = await RunnerScreenshotSupport.CaptureStableAsync(window, token);
        Capture(datePickerPopupPath, popupScreenshot, token);
        RunnerScreenshotSupport.PixelPatch popupPatch = CaptureControlPatch(popupScreenshot, popupGeometry, window.WindowInfo!, clippedHeader!);
        bool samePopupGeometry = RunnerScreenshotSupport.SameClientGeometry(todayGeometry, popupGeometry);
        int changedCalendarHeaderPixels = beforePopup.CountChangedPixels(popupPatch);
        if (!samePopupGeometry || changedCalendarHeaderPixels < 8)
            throw new InvalidOperationException("The DatePicker did not change pixels over the Calendar month header.");

        GubbTestCalendarDateLocator popupToday = picker.Day(openPicker, today);
        await picker.PressPopupKeyAsync(popupToday, GubbTestKey.Escape, token);
        GubbTestCalendarDateState dismissedPicker = await picker.ReadStateAsync(token);
        if (dismissedPicker.PopupGeneration is not null || dismissedPicker.SelectedDate != today)
            throw new InvalidOperationException("Escape did not retire the DatePicker popup while preserving the committed date.");

        GubbTestElement more = window.ById("visual-toolbar-more");
        await more.ClickAsync(token);
        GubbTestMenuSnapshot dismissedMenu = await WaitForMenuAsync(window, toolbarMenuTimeoutPath,
            "the first More click", token);
        await RequireClippedToolbarMenuAsync(window, dismissedMenu, token);
        var (_, toolbarScreenshot) = await RunnerScreenshotSupport.CaptureStableAsync(window, token);
        Capture(toolbarPopupPath, toolbarScreenshot, token);
        await window.DismissMenuAsync(dismissedMenu, token);
        if (await window.ReadMenuAsync(token) is not null)
            throw new InvalidOperationException("Escape did not dismiss the ToolBar More popup.");
        await more.ExpectFocusedAsync(token);

        await more.ClickAsync(token);
        GubbTestMenuSnapshot commandMenu = await WaitForMenuAsync(window, toolbarMenuTimeoutPath,
            "the second More click", token);
        await RequireClippedToolbarMenuAsync(window, commandMenu, token);
        int selectedIndex = commandMenu.Rows.ToList().FindIndex(row => row.Selected);
        GubbTestMenuRow commandToSelect = selectedIndex < 0
            ? commandMenu.Rows[0]
            : commandMenu.Rows[(selectedIndex + 1) % commandMenu.Rows.Count];
        await window.PressMenuKeyAsync(commandMenu, GubbTestKey.Down, commandToSelect.Label, token);
        GubbTestMenuSnapshot selectedMenu = await window.ReadMenuAsync(token)
            ?? throw new InvalidOperationException("The ToolBar menu closed while selecting a command with Down.");
        GubbTestMenuRow selectedCommand = selectedMenu.Rows.SingleOrDefault(row => row.Label == commandToSelect.Label && row.Selected)
            ?? throw new InvalidOperationException("Down did not focus the exact visible ToolBar command.");
        await window.PressMenuKeyAsync(selectedMenu, GubbTestKey.Enter, selectedCommand.Label, token);
        await window.ById("visual-toolbar-status").ExpectTextAsync(
            $"Last command: {selectedCommand.Label}; calls: 1.", token);
        if (await window.ReadMenuAsync(token) is not null)
            throw new InvalidOperationException("Enter did not retire the ToolBar menu after invoking its original Button.");
        await more.ExpectFocusedAsync(token);

        GubbTestWindowGeometry beforeResponsiveResize = await window.ReadGeometryAsync(token);
        GubbTestControlState responsiveToolbarBefore = await window.ById("visual-responsive-toolbar").ReadStateAsync(token);
        if (responsiveToolbarBefore is not { Status: GubbTestControlStateStatus.Present, Visible: true,
                Bounds: { Width: > 0 } responsiveToolbarBoundsBefore })
            throw new InvalidOperationException("The responsive ToolBar did not start with committed visible bounds.");
        GubbTestControlState lastCommandBefore = await window.ById("visual-responsive-toolbar-command-05").ReadStateAsync(token);
        if (lastCommandBefore is not { Status: GubbTestControlStateStatus.Present, Visible: true,
                Bounds: { Width: > 0 } lastCommandBoundsBefore, ClipBounds: { Width: > 0, Height: > 0 } })
            throw new InvalidOperationException("Action 05 did not have visible committed bounds before resize.");

        double targetWidth = responsiveToolbarBoundsBefore.Width - lastCommandBoundsBefore.Width;
        if (targetWidth <= 0 || targetWidth >= responsiveToolbarBoundsBefore.Width ||
            targetWidth >= beforeResponsiveResize.ContentWidth)
            throw new InvalidDataException($"Action 05's measured themed width did not leave a smaller responsive ToolBar target (row={responsiveToolbarBoundsBefore.Width:0.##}, command={lastCommandBoundsBefore.Width:0.##}, target={targetWidth:0.##}).");

        GubbTestWindowGeometry narrowed = await window.ResizeRightEdgeAsync(targetWidth, token);
        if (narrowed.Id != beforeResponsiveResize.Id || narrowed.Handle != beforeResponsiveResize.Handle ||
            narrowed.Revision <= beforeResponsiveResize.Revision || narrowed.ContentWidth >= beforeResponsiveResize.ContentWidth ||
            narrowed.ContentHeight != beforeResponsiveResize.ContentHeight)
            throw new InvalidOperationException($"The native right-edge resize did not narrow the same window without changing its height (before={beforeResponsiveResize}; after={narrowed}).");

        GubbTestControlState responsiveToolbarNarrow = await window.ById("visual-responsive-toolbar").ReadStateAsync(token);
        if (responsiveToolbarNarrow is not { Status: GubbTestControlStateStatus.Present, Visible: true,
                Bounds: { Width: > 0 } responsiveToolbarBoundsNarrow } ||
            responsiveToolbarBoundsNarrow.Width >= responsiveToolbarBoundsBefore.Width)
            throw new InvalidOperationException("The responsive ToolBar did not follow the narrower window width.");

        GubbTestControlState lastCommandNarrow = await window.ById("visual-responsive-toolbar-command-05").ReadStateAsync(token);
        GubbTestControlState responsiveMoreNarrow = await window.ById("visual-responsive-toolbar-more").ReadStateAsync(token);
        if (lastCommandNarrow is not { Status: GubbTestControlStateStatus.Present, Bounds: null } ||
            responsiveMoreNarrow is not { Status: GubbTestControlStateStatus.Present, Bounds: not null,
                ClipBounds: { Width: > 0, Height: > 0 } })
            throw new InvalidOperationException($"The narrower responsive ToolBar did not move Action 05 into a visible More button (command={lastCommandNarrow}, more={responsiveMoreNarrow}).");

        GubbTestElement responsiveMore = window.ById("visual-responsive-toolbar-more");
        await responsiveMore.ClickAsync(token);
        GubbTestMenuSnapshot responsiveMenu = await WaitForMenuAsync(window, toolbarMenuTimeoutPath,
            "the resized responsive ToolBar More click", token);
        const string expectedResponsiveLabel = "Action 05";
        GubbTestMenuRow[] responsiveOverflowRows = responsiveMenu.Rows
            .Where(row => row.Level == 0 && row.Kind == "action").ToArray();
        if (responsiveMenu.HeaderId is not null ||
            !responsiveOverflowRows.Any(row => row.Label == expectedResponsiveLabel))
            throw new InvalidOperationException("The responsive ToolBar More menu did not contain Action 05 after resize.");

        GubbTestMenuSnapshot responsiveSelectedMenu = responsiveMenu;
        for (int attempt = 0; attempt < responsiveOverflowRows.Length; attempt++)
        {
            GubbTestMenuRow? selected = responsiveSelectedMenu.Rows.SingleOrDefault(row => row.Selected);
            if (selected?.Label == expectedResponsiveLabel) break;
            GubbTestMenuRow[] currentActions = responsiveSelectedMenu.Rows
                .Where(row => row.Level == 0 && row.Kind == "action").ToArray();
            int selectedIndex = selected is null ? -1 : Array.FindIndex(currentActions,
                row => row.Label == selected.Label);
            GubbTestMenuRow next = currentActions[selectedIndex < 0 ? 0 : (selectedIndex + 1) % currentActions.Length];
            await window.PressMenuKeyAsync(responsiveSelectedMenu, GubbTestKey.Down, next.Label, token);
            responsiveSelectedMenu = await window.ReadMenuAsync(token)
                ?? throw new InvalidOperationException("The responsive ToolBar menu closed while selecting Action 05.");
        }

        GubbTestMenuRow selectedResponsiveCommand = responsiveSelectedMenu.Rows.SingleOrDefault(row =>
            row.Label == expectedResponsiveLabel && row.Selected)
            ?? throw new InvalidOperationException("Keyboard navigation did not select Action 05 from the responsive ToolBar menu.");
        await window.PressMenuKeyAsync(responsiveSelectedMenu, GubbTestKey.Enter, selectedResponsiveCommand.Label, token);
        await window.ById("visual-responsive-toolbar-status").ExpectTextAsync(
            $"Last responsive command: {selectedResponsiveCommand.Label}; calls: 1.", token);
        if (await window.ReadMenuAsync(token) is not null)
            throw new InvalidOperationException("Enter did not retire the responsive ToolBar menu after invoking its original Button.");
        await responsiveMore.ExpectFocusedAsync(token);

        GubbTestWindowGeometry restoredResponsive = await window.ResizeRightEdgeAsync(
            beforeResponsiveResize.ContentWidth, token);
        if (restoredResponsive.Id != beforeResponsiveResize.Id || restoredResponsive.Handle != beforeResponsiveResize.Handle ||
            restoredResponsive.Revision <= narrowed.Revision ||
            restoredResponsive.ContentWidth <= narrowed.ContentWidth ||
            Math.Abs(restoredResponsive.ContentWidth - beforeResponsiveResize.ContentWidth) > 1 ||
            restoredResponsive.ContentHeight != beforeResponsiveResize.ContentHeight)
            throw new InvalidOperationException($"The responsive ToolBar window did not restore its original width and height (before={beforeResponsiveResize}; after={restoredResponsive}).");

        GubbTestControlState responsiveToolbarRestored = await window.ById("visual-responsive-toolbar").ReadStateAsync(token);
        if (responsiveToolbarRestored is not { Status: GubbTestControlStateStatus.Present, Visible: true,
                Bounds: { } responsiveToolbarBoundsRestored } ||
            Math.Abs(responsiveToolbarBoundsRestored.Width - responsiveToolbarBoundsBefore.Width) > 1)
            throw new InvalidOperationException("The responsive ToolBar did not restore its original committed width.");
        GubbTestControlState lastCommandRestored = await window.ById("visual-responsive-toolbar-command-05").ReadStateAsync(token);
        GubbTestControlState responsiveMoreRestored = await window.ById("visual-responsive-toolbar-more").ReadStateAsync(token);
        if (lastCommandRestored is not { Status: GubbTestControlStateStatus.Present, Visible: true,
                Bounds: { Width: > 0 }, ClipBounds: { Width: > 0, Height: > 0 } } ||
            responsiveMoreRestored.Status != GubbTestControlStateStatus.Present ||
            responsiveMoreRestored.ClipBounds is { Width: > 0, Height: > 0 })
            throw new InvalidOperationException("Action 05 did not return to the ToolBar after restoring the window width.");
    }

    private static async Task RequireClippedToolbarMenuAsync(GubbTestWindow window,
        GubbTestMenuSnapshot menu, CancellationToken token)
    {
        GubbTestControlState firstOverflow = await window.ById("visual-toolbar-command-01").ReadStateAsync(token);
        GubbTestControlState lastOverflow = await window.ById($"visual-toolbar-command-{ToolbarCommandCount:00}").ReadStateAsync(token);
        GubbTestControlState more = await window.ById("visual-toolbar-more").ReadStateAsync(token);
        GubbTestMenuRow[] visibleRows = menu.Rows.Where(row => row.Level == 0 && row.Kind == "action")
            .OrderBy(row => row.Index).ToArray();
        bool firstCommandIsPresentButHidden = firstOverflow is { Status: GubbTestControlStateStatus.Present, Bounds: null };
        bool lastCommandIsPresentButHidden = lastOverflow is { Status: GubbTestControlStateStatus.Present, Bounds: null };
        bool bothOverflowEndpointsAreHidden = firstCommandIsPresentButHidden && lastCommandIsPresentButHidden;
        bool moreButtonIsPresent = more.Status == GubbTestControlStateStatus.Present;
        bool moreButtonHasBounds = more.Bounds is not null;
        bool moreButtonHasVisibleClip = more.ClipBounds is { Width: > 0, Height: > 0 };
        bool moreButtonIsVisible = moreButtonIsPresent && moreButtonHasBounds && moreButtonHasVisibleClip;
        bool menuIsHeaderless = menu.HeaderId is null && !menu.HasOpenSubmenu;
        bool visibleRowsAreClippedPrefix = visibleRows.Length is > 0 and < ToolbarCommandCount;
        for (int index = 0; visibleRowsAreClippedPrefix && index < visibleRows.Length; index++)
        {
            GubbTestMenuRow row = visibleRows[index];
            visibleRowsAreClippedPrefix = row.Index == index && row.Label == $"Command {index + 1:00}";
        }

        if (!bothOverflowEndpointsAreHidden)
            throw new InvalidOperationException("The first and last ToolBar commands were not both moved into the More menu.");
        if (!moreButtonIsVisible)
            throw new InvalidOperationException("The ToolBar More button did not retain visible bounds.");
        if (!menuIsHeaderless)
            throw new InvalidOperationException("The ToolBar More menu did not open as a headerless menu without a submenu.");
        if (!visibleRowsAreClippedPrefix)
            throw new InvalidOperationException($"The ToolBar More menu did not expose a clipped prefix of the 26 commands " +
                $"(first={visibleRows.FirstOrDefault()?.Label ?? "none"}, last={visibleRows.LastOrDefault()?.Label ?? "none"}, " +
                $"visible={visibleRows.Length}).");
    }

    private static void RequireTodayMarker(GubbTestScreenshot screenshot, GubbTestWindowGeometry geometry,
        GubbTestWindowInfo content, GubbTestBounds bounds, RunnerScreenshotSupport.Rgb marker, string state)
    {
        RunnerScreenshotSupport.PixelPatch bottom = RunnerScreenshotSupport.CapturePatch(screenshot, geometry, content,
            bounds.Left, bounds.Top + bounds.Height - 3, bounds.Width, 3);
        int markerPixels = bottom.CountPixels(pixel => pixel.DistanceSquared(marker) <= 48);
        if (markerPixels == 0)
            throw new InvalidOperationException($"The Calendar's {state} cell did not paint the expected today marker at its lower edge.");
    }

    private static RunnerScreenshotSupport.PixelPatch CaptureControlPatch(GubbTestScreenshot screenshot,
        GubbTestWindowGeometry geometry, GubbTestWindowInfo content, GubbTestBounds bounds) =>
        RunnerScreenshotSupport.CapturePatch(screenshot, geometry, content,
            bounds.Left, bounds.Top, bounds.Width, bounds.Height);

    private static async Task<GubbTestMenuSnapshot> WaitForMenuAsync(GubbTestWindow window, string diagnosticPath,
        string action, CancellationToken token)
    {
        TimeSpan timeout = TimeSpan.FromSeconds(2);
        Stopwatch elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed < timeout)
        {
            GubbTestMenuSnapshot? menu = await window.ReadMenuAsync(token);
            if (menu is not null)
                return menu;

            TimeSpan remaining = timeout - elapsed.Elapsed;
            if (remaining <= TimeSpan.Zero)
                break;
            await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(25, remaining.TotalMilliseconds)), token);
        }

        var (_, screenshot) = await RunnerScreenshotSupport.CaptureStableAsync(window, token);
        Capture(diagnosticPath, screenshot, token);
        throw new InvalidOperationException($"The ToolBar More menu did not open within {timeout.TotalSeconds:0} seconds after {action}; " +
            $"captured {diagnosticPath}.");
    }

    private static async Task CaptureWindowAsync(GubbTestWindow window, string path, CancellationToken token)
    {
        var (_, screenshot) = await RunnerScreenshotSupport.CaptureStableAsync(window, token);
        Capture(path, screenshot, token);
    }

    private static void Capture(string path, GubbTestScreenshot screenshot, CancellationToken token) =>
        WindowScreenshotCase.PublishScreenshot(path, screenshot, token);

    private static string MakeScreenshotPath(string basePath, string name)
    {
        string path = Path.Combine(Path.GetDirectoryName(basePath)!,
            $"{Path.GetFileNameWithoutExtension(basePath)}-{name}.png");
        return WindowScreenshotCase.ValidateOutputPath(path);
    }
}
