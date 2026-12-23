using Gubb.UiPilot;

internal static class IndependentControlPeriodsCase
{
    private sealed record RowGeometry(GubbTestBounds Period, GubbTestBounds Readout,
        double WeekSeparatorX, double MonthSeparatorX);
    private sealed record PairGeometry(RowGeometry First, RowGeometry Second);

    internal static async Task RunAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestWindowGeometry initialWindow = await window.ReadGeometryAsync(token);
        PairGeometry initial = await ReadGeometryAsync(window, token);
        RequireAligned(initial, "initial two-row layout");

        await window.ById("firstState").ExpectTextAsync("Week", token);
        await window.ById("secondState").ExpectTextAsync("Week", token);

        await SelectPeriodAsync(window, "firstPeriodDayLabel", "firstState", "Day", token);
        await ExpectPeriodAsync(window, "secondState", "Week", token);
        await RequireUnmovedAsync(window, initial, "first Day selection", token);

        await SelectPeriodAsync(window, "firstPeriodWeekLabel", "firstState", "Week", token);
        await RequireUnmovedAsync(window, initial, "first Week selection", token);

        await SelectPeriodAsync(window, "firstPeriodMonthLabel", "firstState", "Month", token);
        await ExpectPeriodAsync(window, "secondState", "Week", token);
        await RequireUnmovedAsync(window, initial, "first Month selection", token);

        await SelectPeriodAsync(window, "secondPeriodDayLabel", "secondState", "Day", token);
        await ExpectPeriodAsync(window, "firstState", "Month", token);
        await RequireUnmovedAsync(window, initial, "second Day selection", token);

        await SelectPeriodAsync(window, "secondPeriodWeekLabel", "secondState", "Week", token);
        await RequireUnmovedAsync(window, initial, "second Week selection", token);

        await SelectPeriodAsync(window, "secondPeriodMonthLabel", "secondState", "Month", token);
        await ExpectPeriodAsync(window, "firstState", "Month", token);
        PairGeometry monthSelected = await ReadGeometryAsync(window, token);
        Require(monthSelected == initial,
            "Selecting Month changed the two-row period or readout geometry; the longer caption moved a divider.");

        GubbTestWindowGeometry resized = await window.ResizeRightEdgeAsync(initialWindow.ContentWidth + 120, token);
        if (resized.ContentWidth <= initialWindow.ContentWidth + 40)
            throw new InvalidOperationException($"The window did not grow enough to check flexible period width: {initialWindow.ContentWidth} to {resized.ContentWidth}.");

        PairGeometry afterResize = await ReadGeometryAsync(window, token);
        RequireAligned(afterResize, "resized two-row layout");
        Require(afterResize.First.Period.Width > initial.First.Period.Width + 40 &&
            afterResize.Second.Period.Width > initial.Second.Period.Width + 40,
            $"Both period strips should grow with the window; first {initial.First.Period.Width} to {afterResize.First.Period.Width}, second {initial.Second.Period.Width} to {afterResize.Second.Period.Width}.");
        Require(afterResize.First.Readout.Width == initial.First.Readout.Width &&
            afterResize.Second.Readout.Width == initial.Second.Readout.Width,
            "Resizing changed the fixed readout widths instead of leaving the extra room to the period strips.");
        await window.ById("firstState").ExpectTextAsync("Month", token);
        await window.ById("secondState").ExpectTextAsync("Month", token);
    }

    private static async Task SelectPeriodAsync(GubbTestWindow window, string choiceId, string stateId,
        string expected, CancellationToken token)
    {
        await window.ById(choiceId).ClickAsync(token);
        await ExpectPeriodAsync(window, stateId, expected, token);
    }

    private static async Task ExpectPeriodAsync(GubbTestWindow window, string id, string expected,
        CancellationToken token) => await window.ById(id).ExpectTextAsync(expected, token);

    private static async Task RequireUnmovedAsync(GubbTestWindow window, PairGeometry expected,
        string operation, CancellationToken token)
    {
        PairGeometry actual = await ReadGeometryAsync(window, token);
        Require(actual == expected,
            $"The two-row period/readout dividers moved after {operation}.");
        RequireAligned(actual, operation);
    }

    private static async Task<PairGeometry> ReadGeometryAsync(GubbTestWindow window, CancellationToken token)
    {
        RowGeometry first = await ReadRowAsync(window, "firstPeriod", "firstState",
            "firstPeriodWeekLabel", "firstPeriodMonthLabel", token);
        RowGeometry second = await ReadRowAsync(window, "secondPeriod", "secondState",
            "secondPeriodWeekLabel", "secondPeriodMonthLabel", token);
        return new PairGeometry(first, second);
    }

    private static async Task<RowGeometry> ReadRowAsync(GubbTestWindow window, string periodId,
        string stateId, string weekLabelId, string monthLabelId, CancellationToken token)
    {
        GubbTestBounds period = await ReadBoundsAsync(window.ById(periodId), token);
        GubbTestBounds readout = await ReadBoundsAsync(window.ById(stateId), token);
        GubbTestBounds weekLabel = await ReadBoundsAsync(window.ById(weekLabelId), token);
        GubbTestBounds monthLabel = await ReadBoundsAsync(window.ById(monthLabelId), token);
        return new RowGeometry(period, readout, weekLabel.Left, monthLabel.Left);
    }

    private static async Task<GubbTestBounds> ReadBoundsAsync(GubbTestElement element, CancellationToken token)
    {
        GubbTestControlState state = await element.ReadStateAsync(token);
        if (state.Status != GubbTestControlStateStatus.Present || state.Visible != true ||
            state.Bounds is not { Width: > 0, Height: > 0 } bounds)
            throw new InvalidOperationException($"The visible bounds of '{element}' were not available.");
        return bounds;
    }

    private static void RequireAligned(PairGeometry geometry, string operation)
    {
        if (!Same(geometry.First.Period.Left, geometry.Second.Period.Left) ||
            !Same(geometry.First.Period.Width, geometry.Second.Period.Width) ||
            !Same(geometry.First.Readout.Left, geometry.Second.Readout.Left) ||
            !Same(geometry.First.Readout.Width, geometry.Second.Readout.Width) ||
            !Same(geometry.First.WeekSeparatorX, geometry.Second.WeekSeparatorX) ||
            !Same(geometry.First.MonthSeparatorX, geometry.Second.MonthSeparatorX) ||
            Same(geometry.First.Period.Top, geometry.Second.Period.Top))
        {
            throw new InvalidOperationException($"The two period rows did not share aligned selector and readout columns after {operation}: {geometry}.");
        }

        RequireSeparatorsInside(geometry.First, "first period selector", operation);
        RequireSeparatorsInside(geometry.Second, "second period selector", operation);
    }

    private static void RequireSeparatorsInside(RowGeometry row, string description, string operation)
    {
        double selectorRight = row.Period.Left + row.Period.Width;
        if (!(row.Period.Left < row.WeekSeparatorX &&
              row.WeekSeparatorX < row.MonthSeparatorX &&
              row.MonthSeparatorX < selectorRight))
        {
            throw new InvalidOperationException($"The Day/Week and Week/Month dividers for the {description} were not ordered inside the selector after {operation}: selector={row.Period}, week={row.WeekSeparatorX}, month={row.MonthSeparatorX}.");
        }
    }

    private static bool Same(double left, double right) => Math.Abs(left - right) < 0.01;

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
