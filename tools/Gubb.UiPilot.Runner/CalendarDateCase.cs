using Gubb.UiPilot;

internal static class CalendarDateCase
{
    private static readonly DateOnly InitialDate = new(2026, 11, 3);

    internal static async Task RunAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        await window.ById("calendar-date-reveal").ClickAsync(token);
        GubbTestCalendarDate calendar = window.CalendarDate("calendar-date-picker-proof");
        GubbTestCalendarDateState calendarState = await calendar.ReadStateAsync(token);
        if (calendarState is not { Kind: "Calendar", SelectedDate: null, MinimumDate: var min, MaximumDate: var max,
            DisplayMonth: var month } || min != new DateOnly(2024, 2, 1) || max != new DateOnly(2027, 1, 31) ||
            month != new DateOnly(2026, 11, 1))
            throw new InvalidDataException("The Calendar initial selection, range or November 2026 mapping was incorrect.");
        GubbTestCalendarDateLocator calendarDay = calendar.Day(calendarState, InitialDate);
        if (!await calendar.IsCurrentAsync(calendarDay, token))
            throw new InvalidOperationException("The Calendar's November 3 mapping was not current.");
        await calendar.ClickAsync(calendarDay, token);
        GubbTestCalendarDateState calendarClicked = await calendar.ReadStateAsync(token);
        if (calendarClicked.SelectedDate != InitialDate || await calendar.IsCurrentAsync(calendarDay, token))
            throw new InvalidOperationException("Clicking the exact Calendar day did not select it and retire the prior mapping.");
        await window.ById("calendar-date-picker-event").ExpectTextAsync("Last event: <empty> -> 2026-11-03", token);
        await window.ById("calendar-date-set-sample").ClickAsync(token);
        GubbTestCalendarDateState calendarSelected = await calendar.ReadStateAsync(token);
        if (calendarSelected.SelectedDate != new DateOnly(2024, 2, 29) || calendarSelected.DisplayMonth != new DateOnly(2024, 2, 1) ||
            await calendar.IsCurrentAsync(calendarDay, token))
            throw new InvalidOperationException("Setting the Calendar selection did not select February 29 and retire the prior November mapping.");
        await window.ById("calendar-date-picker-event").ExpectTextAsync("Last event: 2026-11-03 -> 2024-02-29", token);
        GubbTestCalendarDateLocator selectedDay = calendar.Day(calendarSelected, new DateOnly(2024, 2, 29));
        if (!await calendar.IsCurrentAsync(selectedDay, token))
            throw new InvalidOperationException("The selected February 29 mapping was not current after the selection change.");
        await calendar.ClickAsync(selectedDay, token);
        GubbTestCalendarDateState focusedLeapDay = await calendar.ReadStateAsync(token);
        if (focusedLeapDay.SelectedDate != new DateOnly(2024, 2, 29) ||
            focusedLeapDay.CandidateDate != new DateOnly(2024, 2, 29))
            throw new InvalidOperationException("Clicking the selected leap day did not focus it without changing the selection.");
        await window.PressAsync(GubbTestKey.Right, token);
        GubbTestCalendarDateState pendingMarchDay = await calendar.ReadStateAsync(token);
        if (pendingMarchDay.DisplayMonth != new DateOnly(2024, 3, 1) ||
            pendingMarchDay.SelectedDate != new DateOnly(2024, 2, 29) ||
            pendingMarchDay.CandidateDate != new DateOnly(2024, 3, 1))
            throw new InvalidOperationException("Calendar Right did not move the focused candidate across the leap-month boundary without committing it.");
        await window.PressAsync(GubbTestKey.Enter, token);
        GubbTestCalendarDateState committedMarchDay = await calendar.ReadStateAsync(token);
        if (committedMarchDay.SelectedDate != new DateOnly(2024, 3, 1) ||
            committedMarchDay.CandidateDate != new DateOnly(2024, 3, 1))
            throw new InvalidOperationException("Calendar Enter did not commit March 1 after crossing the leap-month boundary.");
        await window.ById("calendar-date-picker-event").ExpectTextAsync("Last event: 2024-02-29 -> 2024-03-01", token);
        await window.ById("date-picker-reveal").ClickAsync(token);
        GubbTestCalendarDate picker = window.CalendarDate("date-picker-proof");
        GubbTestCalendarDateState initial = await picker.ReadStateAsync(token);
        if (initial is not { Kind: "DatePicker", SelectedDate: var pickerSelected, PopupGeneration: null,
            DisplayMonth: null, MinimumDate: var pickerMin, MaximumDate: var pickerMax } || pickerSelected != InitialDate ||
            pickerMin != new DateOnly(2024, 2, 1) || pickerMax != new DateOnly(2027, 1, 31))
            throw new InvalidDataException("The DatePicker initial selection, range or closed popup state was incorrect.");
        await window.ById("date-picker-proof-disclosure").ClickAsync(token);
        GubbTestCalendarDateState popup = await picker.ReadStateAsync(token);
        if (popup.PopupGeneration is not > 0 || popup.DisplayMonth is null || popup.CandidateDate is null)
            throw new InvalidOperationException("The exact DatePicker disclosure did not open a live calendar popup.");
        DateOnly originalMonth = popup.DisplayMonth.Value;
        for (int step = 0; step < 8 && popup.DisplayMonth == originalMonth; step++)
        {
            GubbTestCalendarDateLocator current = picker.Day(popup, popup.CandidateDate!.Value);
            await picker.PressPopupKeyAsync(current, GubbTestKey.Down, token);
            popup = await picker.ReadStateAsync(token);
            if (popup.PopupGeneration is not > 0 || popup.CandidateDate is null)
                throw new InvalidOperationException("DatePicker Down did not retain the exact live popup candidate.");
        }
        if (popup.DisplayMonth == originalMonth)
            throw new InvalidOperationException("DatePicker Down did not browse into the following displayed month.");
        GubbTestCalendarDateLocator cancelTarget = picker.Day(popup, popup.CandidateDate!.Value);
        await picker.PressPopupKeyAsync(cancelTarget, GubbTestKey.Escape, token);
        GubbTestCalendarDateState cancelled = await picker.ReadStateAsync(token);
        if (cancelled.PopupGeneration is not null || await picker.IsCurrentAsync(cancelTarget, token))
            throw new InvalidOperationException("DatePicker Escape did not retire its exact popup locator.");
        await window.ById("date-picker-proof-disclosure").ClickAsync(token);
        popup = await picker.ReadStateAsync(token);
        if (popup.PopupGeneration is not > 0 || popup.CandidateDate is null)
            throw new InvalidOperationException("DatePicker could not reopen after Escape.");
        GubbTestCalendarDateLocator chosen = picker.Day(popup, popup.CandidateDate.Value);
        await picker.ClickAsync(chosen, token);
        GubbTestCalendarDateState picked = await picker.ReadStateAsync(token);
        if (picked.PopupGeneration is not null || picked.SelectedDate != chosen.Date ||
            await picker.IsCurrentAsync(chosen, token))
            throw new InvalidOperationException("Clicking the exact DatePicker day did not commit and retire its popup locator.");
        await window.ById("date-picker-set").ClickAsync(token);
        GubbTestCalendarDateState committed = await picker.ReadStateAsync(token);
        DateOnly committedDate = new(2026, 11, 15);
        if (committed.SelectedDate != committedDate || committed.ValueRevision <= initial.ValueRevision ||
            committed.PopupGeneration is not null || committed.DisplayMonth is not null)
            throw new InvalidOperationException("The DatePicker Set date action did not commit November 15 while keeping its popup closed.");
        await window.ById("date-picker-event").ExpectTextAsync($"Last event: {picked.SelectedDate:yyyy-MM-dd} -> 2026-11-15", token);
        await window.CloseAsync(token);
    }
}
