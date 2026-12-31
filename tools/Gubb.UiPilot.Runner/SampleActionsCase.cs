using System.Diagnostics;
using Gubb.UiPilot;

internal static class SampleActionsCase
{
    private const double JunctionPositionTolerance = 1.25;

    internal static async Task RunQuoteAsync(GubbTestApp app, string executable, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestElement quantity = window.ById("quantity");
        string giftWrapId = string.Equals(Path.GetFileNameWithoutExtension(executable),
            "Gubb.QuoteForm.Qt", StringComparison.OrdinalIgnoreCase)
            ? "giftWrap"
            : "gift-wrap";
        GubbTestElement giftWrap = window.ById(giftWrapId);
        GubbTestElement total = window.ById("total");
        GubbTestElement validation = window.ById("validation");
        GubbTestElement reset = window.ById("reset");

        GubbTestTextState initialQuantity = await quantity.ReadTextStateAsync(token);
        Require(initialQuantity.Text == "1", "The quote quantity did not start at one.");
        await total.ExpectTextAsync("Total: £10.00", token);
        await validation.ExpectTextAsync(string.Empty, token);

        await quantity.ClickAsync(token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await quantity.TypeTextAsync("2", token);
        await total.ExpectTextAsync("Total: £20.00", token);

        await giftWrap.ClickAsync(token);
        await total.ExpectTextAsync("Total: £23.00", token);
        GubbTestControlState checkedGift = await giftWrap.ReadStateAsync(token);
        Require(checkedGift.Value?.IsChecked == true, "The quote gift-wrap choice did not become checked.");

        await quantity.ClickAsync(token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await quantity.TypeTextAsync("2x", token);
        await validation.ExpectTextAsync("Enter a whole quantity from 1 to 99.", token);
        await total.ExpectTextAsync(string.Empty, token);
        GubbTestTextState invalidQuantity = await quantity.ReadTextStateAsync(token);
        Require(invalidQuantity.Text == "2x", "The quote quantity did not retain its invalid draft.");

        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await window.PressAsync(GubbTestKey.Backspace, token);
        await validation.ExpectTextAsync("Enter a whole quantity from 1 to 99.", token);
        await total.ExpectTextAsync(string.Empty, token);
        GubbTestTextState emptyQuantity = await quantity.ReadTextStateAsync(token);
        Require(emptyQuantity.Text == string.Empty, "The quote quantity did not retain its empty draft.");

        await reset.ClickAsync(token);
        GubbTestTextState resetQuantity = await quantity.ReadTextStateAsync(token);
        Require(resetQuantity.Text == "1", "Reset did not restore the quote quantity to one.");
        await total.ExpectTextAsync("Total: £10.00", token);
        await validation.ExpectTextAsync(string.Empty, token);
        GubbTestControlState resetGift = await giftWrap.ReadStateAsync(token);
        Require(resetGift.Value?.IsChecked == false, "Reset did not clear the quote gift-wrap choice.");
    }

    internal static async Task RunJunctionAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestElement junction = window.ById("junction");
        GubbTestElement pauseResume = window.ById("pause-resume");
        GubbTestElement status = window.ById("selection-status");

        await status.ExpectTextAsync("Selected: North service · Paused", token);
        GubbTestControlDetails initial = await junction.ReadDetailsAsync(token);
        RequireJunctionSelection(initial, 0, "at startup");
        var initialCentres = ReadJunctionCentres(initial);

        GubbTestControlDetails panned = await PanJunctionAcrossPlotAsync(window, initial,
            initialCentres, token);

        switch (window.WindowInfo?.Host)
        {
            case "Win32":
            case "Wayland":
                await InterruptJunctionDragsAsync(window, panned, ReadJunctionCentres(panned), token);
                break;
            default:
                throw new NotSupportedException("The Junction drag case requires a Win32 or Wayland UiPilot host.");
        }
        await status.ExpectTextAsync("Selected: North service · Paused", token);

        GubbTestControlDetails beforeSouthClick = await junction.ReadDetailsAsync(token);
        await beforeSouthClick.Target.ClickRegionAsync("train-south", token);
        GubbTestControlDetails selectedSouth = await junction.ReadDetailsAsync(token);
        RequireJunctionSelection(selectedSouth, 1, "after selecting South");
        var southCentres = ReadJunctionCentres(selectedSouth);
        RequireNear(southCentres.South, initialCentres.North,
            "Selecting South did not centre the South train at the North train's previous position.");
        RequireFar(southCentres.North, initialCentres.North,
            "Selecting South left the North train at the centred position.");
        RequireSameMovement(initialCentres, southCentres,
            "Selecting South did not move both train markers by the same vector.");
        await status.ExpectTextAsync("Selected: South service · Paused", token);

        await selectedSouth.Target.ClickRegionAsync("train-north", token);
        GubbTestControlDetails selectedNorth = await junction.ReadDetailsAsync(token);
        RequireJunctionSelection(selectedNorth, 0, "after selecting North");
        var northCentres = ReadJunctionCentres(selectedNorth);
        RequireNear(northCentres.North, initialCentres.North,
            "Selecting North did not centre the North train at its original position.");
        RequireNear(northCentres.South, initialCentres.South,
            "Selecting North did not restore the South train's original position.");
        RequireSameMovement(southCentres, northCentres,
            "Selecting North did not move both train markers by the same vector.");
        await status.ExpectTextAsync("Selected: North service · Paused", token);

        double initialSeparation = JunctionSeparation(northCentres);
        double zoomInput = await junction.WheelAsync(GubbTestWheelAxis.Vertical, 2, token);
        Require(zoomInput != 0, "The Junction did not receive its wheel input.");
        var zoomedCentres = ReadJunctionCentres(await junction.ReadDetailsAsync(token));
        Require(Math.Abs(JunctionSeparation(zoomedCentres) - initialSeparation) > JunctionPositionTolerance,
            "The Junction wheel input did not change the paused train spacing.");

        double restoreInput = await junction.WheelAsync(GubbTestWheelAxis.Vertical, -2, token);
        Require(restoreInput != 0, "The Junction did not receive its zoom-restore wheel input.");
        var restoredCentres = ReadJunctionCentres(await junction.ReadDetailsAsync(token));
        RequireNear(restoredCentres.North, northCentres.North,
            "The opposite wheel input did not restore the North train position.");
        RequireNear(restoredCentres.South, northCentres.South,
            "The opposite wheel input did not restore the South train position.");
        await status.ExpectTextAsync("Selected: North service · Paused", token);

        await pauseResume.ClickAsync(token);
        await pauseResume.ExpectFocusedAsync(token);
        await status.ExpectTextAsync("Selected: North service · Moving", token);
        RequireButtonCaption(await pauseResume.ReadStateAsync(token), "Pause", "after resuming");
        RequireJunctionTrainRegionsAbsent(await junction.ReadDetailsAsync(token), "while moving");

        await Task.Delay(TimeSpan.FromMilliseconds(500), token);

        await pauseResume.ClickAsync(token);
        await pauseResume.ExpectFocusedAsync(token);
        await status.ExpectTextAsync("Selected: North service · Paused", token);
        RequireButtonCaption(await pauseResume.ReadStateAsync(token), "Resume", "after pausing");
        GubbTestControlDetails pausedAfterMotion = await junction.ReadDetailsAsync(token);
        RequireJunctionSelection(pausedAfterMotion, 0, "after pausing again");
        var movedCentres = ReadJunctionCentres(pausedAfterMotion);
        RequireJunctionRelativePositionChanged(restoredCentres, movedCentres,
            "The train markers did not change relative position while the Junction was resumed.");

        GubbTestWindowGeometry beforeResize = await window.ReadGeometryAsync(token);
        GubbTestWindowGeometry resized = await window.ResizeRightEdgeAsync(beforeResize.ContentWidth - 96, token);
        Require(resized.ContentWidth < beforeResize.ContentWidth,
            $"The Junction sample did not shrink from {beforeResize.ContentWidth:0.##} logical pixels.");
        var resizedCentres = ReadJunctionCentres(await junction.ReadDetailsAsync(token));
        double halfWidthChange = (beforeResize.ContentWidth - resized.ContentWidth) / 2;
        RequireNear(resizedCentres.North,
            (movedCentres.North.X - halfWidthChange, movedCentres.North.Y),
            "The North train did not remain centred after the Junction sample narrowed.");
        RequireSameMovement(movedCentres, resizedCentres,
            "The paused train markers did not move together after the Junction sample narrowed.");

        GubbTestControlDetails resizedBeforePick = await junction.ReadDetailsAsync(token);
        await resizedBeforePick.Target.ClickRegionAsync("train-south", token);
        GubbTestControlDetails resizedAfterPick = await junction.ReadDetailsAsync(token);
        RequireJunctionSelection(resizedAfterPick, 1, "after picking South at the resized width");
        await status.ExpectTextAsync("Selected: South service · Paused", token);
        var resizedAfterPickCentres = ReadJunctionCentres(resizedAfterPick);
        RequireNear(resizedAfterPickCentres.South, resizedCentres.North,
            "The resized Junction did not map the clicked South marker to the centred train.");
        RequireFar(resizedAfterPickCentres.North, resizedCentres.North,
            "The resized Junction selected South without moving its marker to the centre.");
    }

    private static async Task<GubbTestControlDetails> PanJunctionAcrossPlotAsync(GubbTestWindow window,
        GubbTestControlDetails before,
        ((double X, double Y) North, (double X, double Y) South) beforeCentres, CancellationToken token)
    {
        GubbTestBounds bounds = await ReadJunctionBoundsAsync(window, token);
        var start = (X: bounds.Left + bounds.Width - 24, Y: bounds.Top + 24);
        var moves = new[]
        {
            (X: start.X, Y: bounds.Top - 8),
            (X: start.X, Y: bounds.Top + 16)
        };
        await before.Target.DragControlAsync(start, null, moves, null,
            (index, details) => JunctionPanReached(index, details, beforeCentres, start,
                moves[index], "during the held pan"), token);
        GubbTestControlDetails afterPan = await before.Target.ReadDetailsAsync(token);
        RequireJunctionSelection(afterPan, 0, "after the captured pan");
        RequireCentresNear(ReadJunctionCentres(afterPan),
            JunctionPanCentresAt(beforeCentres, start, moves[^1]),
            "The released Junction pan did not retain the net displacement observed while held.");
        return afterPan;
    }

    private static async Task InterruptJunctionDragsAsync(
        GubbTestWindow window, GubbTestControlDetails before,
        ((double X, double Y) North, (double X, double Y) South) beforeCentres, CancellationToken token)
    {
        GubbTestControlDetailRegion south = before.Regions.Single(region => region.Name == "train-south");
        if (south.ClippedBounds is not { Width: > 0, Height: > 0 } southBounds)
            throw new InvalidOperationException("The unselected South marker is not visible for the interrupted press.");

        await before.Target.DragControlAsync(Centre(southBounds), "train-south", [], 0,
            static (_, _) => true, token);
        GubbTestControlDetails afterMarkerInterrupt = await before.Target.ReadDetailsAsync(token);
        RequireJunctionSelection(afterMarkerInterrupt, 0, "after interrupting a press on South");
        RequireCentresNear(ReadJunctionCentres(afterMarkerInterrupt), beforeCentres,
            "Interrupting a press on the unselected South marker changed the pan.");

        GubbTestBounds bounds = await ReadJunctionBoundsAsync(window, token);
        var start = (X: bounds.Left + bounds.Width - 64, Y: bounds.Top + 60);
        var firstMove = (X: start.X + 20, Y: start.Y + 8);
        var postCancelMove = (X: start.X + 36, Y: start.Y + 16);
        var moves = new[] { firstMove, postCancelMove };
        await afterMarkerInterrupt.Target.DragControlAsync(start, null, moves, 1,
            (index, details) => JunctionPanReached(index, details, beforeCentres, start,
                firstMove, "during the interrupted pan"), token);
        GubbTestControlDetails afterPanInterrupt = await afterMarkerInterrupt.Target.ReadDetailsAsync(token);
        var afterPanInterruptCentres = ReadJunctionCentres(afterPanInterrupt);
        var expectedCentres = JunctionPanCentresAt(beforeCentres, start, firstMove);
        RequireCentresNear(afterPanInterruptCentres, expectedCentres,
            "The interrupted Junction pan did not retain the last displayed pan.");
        RequireJunctionSelection(afterPanInterrupt, 0,
            "after interrupting a moving pan");
        Console.WriteLine($"Junction interrupted pan retained marker displacement ({afterPanInterruptCentres.North.X - beforeCentres.North.X:0.##}, {afterPanInterruptCentres.North.Y - beforeCentres.North.Y:0.##}) logical pixels.");
    }

    private static async Task<GubbTestBounds> ReadJunctionBoundsAsync(GubbTestWindow window,
        CancellationToken token)
    {
        GubbTestControlState state = await window.ById("junction").ReadStateAsync(token);
        return state.Bounds is { Width: > 80, Height: > 80 } bounds
            ? bounds
            : throw new InvalidOperationException("The Junction requires committed bounds for a captured drag.");
    }

    private static bool JunctionPanReached(int index, GubbTestControlDetails details,
        ((double X, double Y) North, (double X, double Y) South) beforeCentres,
        (double X, double Y) start, (double X, double Y) displayedPoint, string operation)
    {
        RequireJunctionSelection(details, 0, operation);
        var expected = JunctionPanCentresAt(beforeCentres, start, displayedPoint);
        var centres = ReadJunctionCentres(details);
        if (!Near(centres.North, expected.North) || !Near(centres.South, expected.South))
            return false;

        Console.WriteLine($"Junction held move {index}: both markers displaced ({centres.North.X - beforeCentres.North.X:0.##}, {centres.North.Y - beforeCentres.North.Y:0.##}) logical pixels.");
        return true;
    }

    private static ((double X, double Y) North, (double X, double Y) South) JunctionPanCentresAt(
        ((double X, double Y) North, (double X, double Y) South) beforeCentres,
        (double X, double Y) start, (double X, double Y) displayedPoint)
    {
        double deltaX = displayedPoint.X - start.X;
        double deltaY = displayedPoint.Y - start.Y;
        return (
            North: (beforeCentres.North.X + deltaX, beforeCentres.North.Y + deltaY),
            South: (beforeCentres.South.X + deltaX, beforeCentres.South.Y + deltaY));
    }

    private static void RequireButtonCaption(GubbTestControlState state, string expected, string operation)
    {
        Require(state.Status == GubbTestControlStateStatus.Present &&
            state.CaptionStatus == GubbTestCaptionStatus.Exact && state.Caption == expected,
            $"The Junction pause button did not show '{expected}' {operation}.");
    }

    private static void RequireJunctionSelection(GubbTestControlDetails details, int expected, string operation)
    {
        GubbTestInspectionLookup<int> selected = details.GetInteger("selected-service");
        Require(selected.Status == GubbTestInspectionLookupStatus.Available && selected.Value == expected,
            $"The Junction selected-service value was not {expected} {operation}.");
    }

    private static ((double X, double Y) North, (double X, double Y) South) ReadJunctionCentres(
        GubbTestControlDetails details)
    {
        GubbTestControlDetailRegion north = details.Regions.SingleOrDefault(region => region.Name == "train-north")
            ?? throw new InvalidOperationException("The paused Junction did not expose its North train region.");
        GubbTestControlDetailRegion south = details.Regions.SingleOrDefault(region => region.Name == "train-south")
            ?? throw new InvalidOperationException("The paused Junction did not expose its South train region.");
        Require(north.ClippedBounds is { Width: > 0, Height: > 0 } &&
            south.ClippedBounds is { Width: > 0, Height: > 0 },
            "The paused Junction train regions were not visible.");

        return (Centre(north.LocalBounds), Centre(south.LocalBounds));
    }

    private static (double X, double Y) Centre(GubbTestBounds bounds) =>
        (bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);

    private static double JunctionSeparation(
        ((double X, double Y) North, (double X, double Y) South) centres) =>
        double.Hypot(centres.South.X - centres.North.X, centres.South.Y - centres.North.Y);

    private static void RequireJunctionRelativePositionChanged(
        ((double X, double Y) North, (double X, double Y) South) before,
        ((double X, double Y) North, (double X, double Y) South) after,
        string message)
    {
        double beforeX = before.South.X - before.North.X;
        double beforeY = before.South.Y - before.North.Y;
        double afterX = after.South.X - after.North.X;
        double afterY = after.South.Y - after.North.Y;
        Require(double.Hypot(afterX - beforeX, afterY - beforeY) > JunctionPositionTolerance, message);
    }

    private static void RequireJunctionTrainRegionsAbsent(GubbTestControlDetails details, string operation)
    {
        bool hasTrainRegion = details.Regions.Any(region =>
            region.Name is "train-north" or "train-south");
        Require(!hasTrainRegion, $"The Junction exposed paused train regions {operation}.");
    }

    private static void RequireNear((double X, double Y) actual, (double X, double Y) expected,
        string message)
    {
        Require(Near(actual, expected), message);
    }

    private static bool Near((double X, double Y) actual, (double X, double Y) expected) =>
        Math.Abs(actual.X - expected.X) <= JunctionPositionTolerance &&
        Math.Abs(actual.Y - expected.Y) <= JunctionPositionTolerance;

    private static void RequireCentresNear(
        ((double X, double Y) North, (double X, double Y) South) actual,
        ((double X, double Y) North, (double X, double Y) South) expected, string message)
    {
        Require(Near(actual.North, expected.North) && Near(actual.South, expected.South), message);
    }

    private static void RequireFar((double X, double Y) actual, (double X, double Y) expected,
        string message)
    {
        Require(Math.Abs(actual.X - expected.X) > JunctionPositionTolerance ||
            Math.Abs(actual.Y - expected.Y) > JunctionPositionTolerance,
            message);
    }

    private static void RequireSameMovement(
        ((double X, double Y) North, (double X, double Y) South) before,
        ((double X, double Y) North, (double X, double Y) South) after,
        string message)
    {
        double northDeltaX = after.North.X - before.North.X;
        double northDeltaY = after.North.Y - before.North.Y;
        double southDeltaX = after.South.X - before.South.X;
        double southDeltaY = after.South.Y - before.South.Y;

        Require(Math.Abs(northDeltaX - southDeltaX) <= JunctionPositionTolerance &&
            Math.Abs(northDeltaY - southDeltaY) <= JunctionPositionTolerance, message);
    }

    internal static async Task RunSearchFieldAsync(GubbTestApp app, CancellationToken token,
        bool viewportEditor = false, bool componentLayout = false,
        string? componentLayoutScreenshotPath = null)
    {
        GubbTestWindow window = app.MainWindow;
        if (componentLayout)
        {
            await RunComponentLayoutAsync(window, componentLayoutScreenshotPath, token);
            return;
        }

        await window.ById("indicator").ClickAsync(token);
        await window.ById("indicator-state").ExpectTextAsync("Indicator is on", token);

        await window.PressAsync(GubbTestKey.Tab, token);
        if (viewportEditor)
            await RunViewportEditorAsync(window, token);

        await SearchAsync(window, "shipping-search", 1, "Shipping search submitted.", token);
        await window.PressAsync(GubbTestKey.Tab, token);
        await SearchAsync(window, "orders-search", 2, "Order search submitted.", token);
        await RequireSearchQueryAsync(window, "shipping-search", "7", token);
        await RequireSearchQueryAsync(window, "orders-search", "77", token);

        await window.ById("indicator").ClickAsync(token);
        await window.ById("indicator-state").ExpectTextAsync("Indicator is off", token);
    }

    private static async Task RunComponentLayoutAsync(GubbTestWindow window, string? screenshotOutputPath,
        CancellationToken token)
    {
        string? ratingAfterKeysPath = null;
        string? wrappedTagsPath = null;
        string? resizedRatingPath = null;
        string? ratingCentreHoverPath = null;
        string? ratingHoverClearedPath = null;
        GubbTestWindowGeometry initialGeometry = await window.ReadGeometryAsync(token);
        if (screenshotOutputPath is not null)
        {
            ratingAfterKeysPath = WindowScreenshotCase.ValidateOutputPath(screenshotOutputPath);
            wrappedTagsPath = MakeScreenshotPath(ratingAfterKeysPath, "wrapped-tags");
            resizedRatingPath = MakeScreenshotPath(ratingAfterKeysPath, "resized-rating");
            if (initialGeometry.Host == "Win32")
            {
                ratingCentreHoverPath = MakeScreenshotPath(ratingAfterKeysPath, "centre-hover");
                ratingHoverClearedPath = MakeScreenshotPath(ratingAfterKeysPath, "hover-cleared");
            }
        }

        Require(initialGeometry.ContentWidth > 650,
            $"The component form did not start above its 650-unit one-column breakpoint ({initialGeometry.ContentWidth:0.##}).");

        GubbTestBounds wideHeader = await ReadBoundsAsync(window, "header", token);
        GubbTestBounds wideHeading = await ReadBoundsAsync(window, "heading", token);
        GubbTestBounds wideHeaderNote = await ReadBoundsAsync(window, "header-note", token);
        GubbTestBounds wideGrid = await ReadBoundsAsync(window, "sample-grid", token);
        GubbTestBounds wideSettings = await ReadBoundsAsync(window, "settings", token);
        GubbTestBounds wideDetails = await ReadBoundsAsync(window, "details", token);
        Require(wideHeaderNote.Left > wideHeading.Left && wideHeaderNote.Top < wideHeading.Top + wideHeading.Height,
            "The component header did not place its heading and description on the same wide row.");
        Require(wideDetails.Left > wideSettings.Left && Math.Abs(wideDetails.Top - wideSettings.Top) <= 1,
            "The component grid did not place settings and details in two wide columns.");
        Require(Math.Abs(wideSettings.Width - 190) <= 1,
            $"The wide settings column was not 190 logical units ({wideSettings.Width:0.##}).");
        Require(wideGrid.Top >= wideHeader.Top + wideHeader.Height,
            "The component grid was not below the complete heading and description.");

        GubbTestElement rating = window.ById("rating");
        GubbTestElement indicator = window.ById("indicator");
        await RunComponentRatingNavigationAsync(window, rating, token);
        await CaptureComponentScreenshotAsync(window, ratingAfterKeysPath, token);
        if (ratingCentreHoverPath is not null && ratingHoverClearedPath is not null)
        {
            await indicator.MovePointerToAsync(TimeSpan.Zero, token);
            RequireRating(await rating.ReadDetailsAsync(token), 1, 5, "after moving the pointer off the Rating");

            await rating.MovePointerToAsync(TimeSpan.Zero, token);
            RequireRating(await rating.ReadDetailsAsync(token), 1, 5, "while previewing the centre star");
            await CaptureComponentScreenshotAsync(window, ratingCentreHoverPath, token);

            await indicator.MovePointerToAsync(TimeSpan.Zero, token);
            RequireRating(await rating.ReadDetailsAsync(token), 1, 5, "after the centre hover leaves the Rating");
            await CaptureComponentScreenshotAsync(window, ratingHoverClearedPath, token);
        }

        GubbTestComboBox team = window.ById("team").AsComboBox();
        GubbTestComboBoxSelection initialTeam = await team.ReadSelectionAsync(token);
        Require(initialTeam is { SelectedIndex: -1, SelectedItem: null },
            "The populated component ComboBox did not start without a committed selection.");
        await SelectTeamOptionAsync(team, "Research", 2, token);

        GubbTestControlState indicatorBefore = await indicator.ReadStateAsync(token);
        GubbTestBounds indicatorBounds = indicatorBefore.Bounds
            ?? throw new InvalidDataException("The component indicator did not expose committed bounds.");
        Require(indicatorBefore.Status == GubbTestControlStateStatus.Present &&
            indicatorBounds.Width > 0 && indicatorBounds.Height > 0 &&
            indicatorBefore.ClipBounds is { Width: > 0, Height: > 0 },
            "The component indicator did not expose its visible committed placement.");
        GubbTestControlDetails indicatorBeforeClick = await indicator.ReadDetailsAsync(token);
        RequireBoolean(indicatorBeforeClick, "IsOn", expected: true, "before its click");
        await indicator.ClickAsync(token);
        GubbTestControlState indicatorAfter = await indicator.ReadStateAsync(token);
        Require(indicatorAfter.Status == GubbTestControlStateStatus.Present &&
            indicatorAfter.Identity == indicatorBefore.Identity && indicatorAfter.Bounds == indicatorBounds &&
            indicatorAfter.ClipBounds is { Width: > 0, Height: > 0 },
            "The component indicator click changed its live control identity or committed placement.");
        GubbTestControlDetails indicatorAfterClick = await indicator.ReadDetailsAsync(token);
        RequireBoolean(indicatorAfterClick, "IsOn", expected: false, "after its click");

        GubbTestWindowGeometry narrowGeometry = await window.ResizeRightEdgeAsync(470, token);
        Require(narrowGeometry.ContentWidth is >= 450 and <= 500,
            $"The component form did not reach a narrow width at its one-column breakpoint ({narrowGeometry.ContentWidth:0.##}).");

        GubbTestBounds narrowHeader = await ReadBoundsAsync(window, "header", token);
        GubbTestBounds narrowHeading = await ReadBoundsAsync(window, "heading", token);
        GubbTestBounds narrowHeaderNote = await ReadBoundsAsync(window, "header-note", token);
        GubbTestBounds narrowGrid = await ReadBoundsAsync(window, "sample-grid", token);
        GubbTestBounds narrowSettings = await ReadBoundsAsync(window, "settings", token);
        GubbTestBounds narrowDetails = await ReadBoundsAsync(window, "details", token);
        Require(narrowHeader.Height > wideHeader.Height && narrowHeaderNote.Top >= narrowHeading.Top + narrowHeading.Height,
            "The narrow component header did not put its description on a later visible line.");
        Require(narrowGrid.Top >= narrowHeader.Top + narrowHeader.Height &&
            Math.Abs(narrowDetails.Left - narrowSettings.Left) <= 1 &&
            narrowDetails.Top >= narrowSettings.Top + narrowSettings.Height,
            "The narrow component grid did not place the details column below settings and the header.");
        await RequireTeamAsync(team, "Research", 2, token);

        GubbTestControlDetails narrowRating = await rating.ReadDetailsAsync(token);
        RequireRating(narrowRating, 1, 5, "after narrowing the form");
        await narrowRating.Target.ClickRegionAsync("star-5", token);
        await narrowRating.Target.ExpectFocusedAsync(token);
        GubbTestControlDetails resizedRating = await rating.ReadDetailsAsync(token);
        RequireRating(resizedRating, 5, 5, "after selecting star 5 at the resized width");
        await CaptureComponentScreenshotAsync(window, resizedRatingPath, token);

        GubbTestElement tagEntry = window.ById("tag-entry");
        await ScrollDownUntilVisibleAsync(window, "rating", "add-tag", token);
        await tagEntry.ClickAsync(token);
        await tagEntry.TypeTextAsync("Casey", token);
        Require((await tagEntry.ReadTextStateAsync(token)).Text == "Casey",
            "The component tag entry did not retain Casey before Add.");
        await window.ById("add-tag").ClickAsync(token);
        Require((await tagEntry.ReadTextStateAsync(token)).Text == string.Empty,
            "The component tag entry did not clear after Add.");
        await window.ById("tag-caption-4").ExpectTextAsync("Casey", token);
        await ScrollDownUntilVisibleAsync(window, "add-tag", "status", token);

        GubbTestBounds newTag = await ReadBoundsAsync(window, "tag-4", token);
        GubbTestBounds firstTag = await ReadBoundsAsync(window, "tag-1", token);
        GubbTestBounds newTagCaption = await ReadBoundsAsync(window, "tag-caption-4", token);
        GubbTestBounds newTagRemove = await ReadBoundsAsync(window, "remove-tag-4", token);
        GubbTestBounds tagEntryWithTags = await ReadBoundsAsync(window, "tag-entry", token);
        GubbTestBounds statusWithTags = await ReadBoundsAsync(window, "status", token);
        bool tagWrapsBelowFirst = newTag.Top >= firstTag.Top + firstTag.Height;
        bool captionFitsTag = newTagCaption.Top >= newTag.Top &&
            newTagCaption.Top + newTagCaption.Height <= newTag.Top + newTag.Height;
        bool captionBeforeRemove = newTagCaption.Left + newTagCaption.Width <= newTagRemove.Left;
        bool removeFitsTag = newTagRemove.Top >= newTag.Top &&
            newTagRemove.Top + newTagRemove.Height <= newTag.Top + newTag.Height;
        bool removeFitsTagWidth = newTagRemove.Left + newTagRemove.Width <= newTag.Left + newTag.Width;
        Require(tagWrapsBelowFirst && captionFitsTag && captionBeforeRemove && removeFitsTag && removeFitsTagWidth,
            "The naturally sized Casey tag did not wrap below the first group with its label and Remove button inside its bounds.");
        await RequireFullyVisibleAsync(window, "tag-4", token);
        await RequireFullyVisibleAsync(window, "tag-caption-4", token);
        await RequireFullyVisibleAsync(window, "remove-tag-4", token);
        await CaptureComponentScreenshotAsync(window, wrappedTagsPath, token);

        await window.ById("tag-caption-4").ClickAsync(token);
        await ReadBoundsAsync(window, "tag-4", token);
        await window.ById("remove-tag-4").ClickAsync(token);
        await RequireAbsentAsync(window, "tag-4", token);
        await RequireFullyVisibleAsync(window, "tag-1", token);
        await window.ById("tag-caption-1").ExpectTextAsync("Avery from the platform team", token);
        await window.ById("tag-caption-2").ExpectTextAsync("Morgan from design systems", token);
        await window.ById("tag-caption-3").ExpectTextAsync("Riley from customer research", token);
        await RequireFullyVisibleAsync(window, "remove-tag-1", token);
        await window.ById("remove-tag-1").ClickAsync(token);
        await RequireAbsentAsync(window, "tag-1", token);
        await RequireFullyVisibleAsync(window, "remove-tag-2", token);
        await window.ById("remove-tag-2").ClickAsync(token);
        await RequireAbsentAsync(window, "tag-2", token);
        await RequireFullyVisibleAsync(window, "remove-tag-3", token);
        await window.ById("remove-tag-3").ClickAsync(token);
        await RequireAbsentAsync(window, "tag-3", token);
        GubbTestTextState remainingEntry = await window.ById("tag-entry").ReadTextStateAsync(token);
        Require(remainingEntry.Text == string.Empty, "Removing all tags changed the cleared entry text.");
        GubbTestBounds statusAfterRemoval = await ReadBoundsAsync(window, "status", token);
        GubbTestBounds tagEntryAfterRemoval = await ReadBoundsAsync(window, "tag-entry", token);
        Require(statusAfterRemoval.Top - tagEntryAfterRemoval.Top < statusWithTags.Top - tagEntryWithTags.Top,
            "Removing all tag groups did not move the following status label up.");

        GubbTestWindowGeometry restoredGeometry = await window.ResizeRightEdgeAsync(initialGeometry.ContentWidth, token);
        Require(restoredGeometry.ContentWidth > 650,
            $"The component form did not return above its two-column breakpoint ({restoredGeometry.ContentWidth:0.##}).");
        GubbTestBounds restoredSettings = await ReadBoundsAsync(window, "settings", token);
        GubbTestBounds restoredDetails = await ReadBoundsAsync(window, "details", token);
        Require(restoredDetails.Left > restoredSettings.Left && Math.Abs(restoredDetails.Top - restoredSettings.Top) <= 1,
            "The component grid did not return to two columns after widening.");
        await RequireTeamAsync(team, "Research", 2, token);
    }

    internal static Task RunComponentRatingNavigationAsync(GubbTestApp app, CancellationToken token) =>
        RunComponentRatingNavigationAsync(app.MainWindow, app.MainWindow.ById("rating"), token);

    private static async Task RunComponentRatingNavigationAsync(
        GubbTestWindow window, GubbTestElement rating, CancellationToken token)
    {
        GubbTestControlDetails initialRating = await rating.ReadDetailsAsync(token);
        RequireRating(initialRating, 3, 5, "before input");

        await initialRating.Target.ClickRegionAsync("star-4", token);
        await initialRating.Target.ExpectFocusedAsync(token);
        GubbTestControlDetails clickedRating = await rating.ReadDetailsAsync(token);
        RequireRating(clickedRating, 4, 5, "after clicking star 4");

        await window.PressAsync(GubbTestKey.Home, token);
        await window.PressAsync(GubbTestKey.Right, token);
        GubbTestControlDetails keyedRating = await rating.ReadDetailsAsync(token);
        RequireRating(keyedRating, 1, 5, "after Home and Right with the pointer stationary");
    }

    private static string MakeScreenshotPath(string outputPath, string state)
    {
        string directory = Path.GetDirectoryName(outputPath)
            ?? throw new InvalidDataException("The component screenshot path did not have a parent directory.");
        string name = Path.GetFileNameWithoutExtension(outputPath);
        return WindowScreenshotCase.ValidateOutputPath(Path.Combine(directory, $"{name}-{state}.png"));
    }

    private static async Task CaptureComponentScreenshotAsync(GubbTestWindow window, string? outputPath,
        CancellationToken token)
    {
        if (outputPath is null)
            return;

        var (_, screenshot) = await RunnerScreenshotSupport.CaptureCurrentClientAsync(window, token);
        WindowScreenshotCase.PublishScreenshot(outputPath, screenshot, token);
    }

    private static void RequireRating(GubbTestControlDetails details, int expectedScore, int expectedMaximum,
        string operation)
    {
        GubbTestInspectionLookup<int> score = details.GetInteger("Score");
        GubbTestInspectionLookup<int> maximum = details.GetInteger("Maximum");
        Require(score.Status == GubbTestInspectionLookupStatus.Available && score.Value == expectedScore &&
            maximum.Status == GubbTestInspectionLookupStatus.Available && maximum.Value == expectedMaximum,
            $"The component Rating reported score {score.Value?.ToString() ?? score.Status.ToString()} and maximum " +
            $"{maximum.Value?.ToString() ?? maximum.Status.ToString()} {operation}; expected {expectedScore} of {expectedMaximum}.");
    }

    private static void RequireBoolean(GubbTestControlDetails details, string name, bool expected,
        string operation)
    {
        GubbTestInspectionLookup<bool> value = details.GetBoolean(name);
        Require(value.Status == GubbTestInspectionLookupStatus.Available && value.Value == expected,
            $"The component details did not report {name}={expected} {operation}.");
    }

    internal static async Task RunTagRetirementAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestElement tagEntry = window.ById("tag-entry");
        await tagEntry.ClickAsync(token);
        await tagEntry.TypeTextAsync("Casey", token);
        await window.ById("add-tag").ClickAsync(token);
        await window.ById("tag-caption-4").ExpectTextAsync("Casey", token);

        IReadOnlyList<GubbTestInspectionElement> currentTags = await window.InspectAsync("tag-editor", token);
        GubbTestInspectionElement morganLabel = currentTags.Single(element =>
            element.Kind == "Label" && element.CaptionStatus == GubbTestCaptionStatus.Exact &&
            element.Caption == "Morgan from design systems");
        GubbTestInspectionElement morganRemove = currentTags.Single(element =>
            element.Kind == "Button" && element.CaptionStatus == GubbTestCaptionStatus.Exact &&
            element.Caption == "Remove" && element.ParentIdentity == morganLabel.ParentIdentity);
        GubbTestTarget morganRemoveTarget = window.Target(morganRemove, morganLabel, GubbTestTargetRelation.SameRow);
        await morganRemoveTarget.ClickAsync(token);

        IReadOnlyList<GubbTestInspectionElement> tagsAfterRemoval = await window.InspectAsync("tag-editor", token);
        Require(!tagsAfterRemoval.Any(element => element.Kind == "Label" &&
            element.CaptionStatus == GubbTestCaptionStatus.Exact && element.Caption == "Morgan from design systems"),
            "Removing Morgan did not retire its label from the live tag tree.");
        Require(!tagsAfterRemoval.Any(element =>
            element.Identity == morganRemove.Identity && element.Attachment == morganRemove.Attachment),
            "Removing Morgan did not retire its Remove action from the live tag tree.");
        string[] retainedTagCaptions = ["Avery from the platform team", "Riley from customer research", "Casey"];
        string[] currentTagCaptions = tagsAfterRemoval
            .Where(element => element.Kind == "Label" && element.CaptionStatus == GubbTestCaptionStatus.Exact)
            .Select(element => element.Caption!)
            .ToArray();
        Require(retainedTagCaptions.All(currentTagCaptions.Contains),
            "Removing Morgan changed another tag or lost the newly added Casey tag.");

        await morganRemoveTarget.ClickAsync(token);
        throw new InvalidOperationException("Clicking the retired Morgan Remove action unexpectedly succeeded.");
    }

    internal static bool IsExpectedStaleTagAction(GubbTestReceipt receipt)
    {
        GubbTestStep[] finalSteps = receipt.Steps.TakeLast(3).ToArray();
        if (finalSteps.Length != 3)
            return false;

        GubbTestStep successfulClick = finalSteps[0];
        GubbTestStep liveInspection = finalSteps[1];
        GubbTestStep staleClick = finalSteps[2];
        bool scriptFailedAfterOwnedChildExit = receipt.Outcome == "failed" && receipt.Phase == "script" &&
            receipt.ChildProcessId is > 0 && receipt.ChildExitCode == 0;
        bool childClosedNormally = receipt.CloseRequested && !receipt.UserCloseRequested &&
            !receipt.ForcedTermination && receipt.CleanupErrors.Count == 0;
        if (!scriptFailedAfterOwnedChildExit || !childClosedNormally)
            return false;

        bool clickWasDelivered = successfulClick is
            { Action: "click inspected target", Phase: "complete", Status: "ok", ElementKind: "Button" } &&
            successfulClick.AttemptedInputEvents > 0 &&
            successfulClick.InsertedInputEvents == successfulClick.AttemptedInputEvents &&
            !string.IsNullOrWhiteSpace(successfulClick.Locator);
        bool tagEditorWasInspected = liveInspection is
            { Action: "inspect live window", Locator: "tag-editor", Phase: "complete", Status: "ok" };
        if (!clickWasDelivered || !tagEditorWasInspected)
            return false;

        bool staleRequestWasRefusedBeforeInput = staleClick is
            { Action: "click inspected target", Phase: "locate click target", Status: "stale",
                AttemptedInputEvents: 0, InsertedInputEvents: 0 };
        return staleRequestWasRefusedBeforeInput && successfulClick.Locator == staleClick.Locator;
    }

    private static async Task SelectTeamOptionAsync(GubbTestComboBox team, string item, int selectedIndex,
        CancellationToken token)
    {
        await team.OpenAsync(token);
        GubbTestComboBoxOption option = await team.ReadOptionAsync(item, token);
        if (option.Index != selectedIndex || option.Label != item)
            throw new InvalidDataException($"Editable team option '{item}' did not have index {selectedIndex}.");
        GubbTestComboBoxActionResult action = await team.ClickAsync(option, token);
        Require(action is { InputSent: true, Status: "clicked" },
            $"Editable team option '{item}' was not committed by its admitted click.");
        await RequireTeamAsync(team, item, selectedIndex, token);
    }

    private static async Task RequireTeamAsync(GubbTestComboBox team, string text, int selectedIndex,
        CancellationToken token)
    {
        GubbTestComboBoxSelection selection = await team.ReadSelectionAsync(token);
        Require(selection.SelectedIndex == selectedIndex &&
            selection.SelectedItem == (selectedIndex < 0 ? null : text),
            $"The editable team ComboBox did not report '{text}' with selection {selectedIndex}.");
    }

    private static async Task<GubbTestBounds> ReadBoundsAsync(GubbTestWindow window, string id,
        CancellationToken token)
    {
        GubbTestControlState state = await window.ById(id).ReadStateAsync(token);
        if (!HasVisiblePlacement(state))
            throw new InvalidDataException($"Component element '{id}' did not expose visible committed bounds.");

        return state.Bounds!;
    }

    private static async Task ScrollDownUntilVisibleAsync(GubbTestWindow window,
        string targetId, string destinationId, CancellationToken token)
    {
        GubbTestElement destination = window.ById(destinationId);
        for (int attempt = 0; attempt < 32; attempt++)
        {
            if (await IsFullyVisibleAsync(destination, destinationId, token))
                return;

            GubbTestElement target = window.ById(targetId);
            if (!await IsFullyVisibleAsync(target, targetId, token))
                throw new InvalidDataException($"Component wheel target '{targetId}' was not fully visible.");

            await target.WheelAsync(GubbTestWheelAxis.Vertical, -8, token);
        }

        if (await IsFullyVisibleAsync(destination, destinationId, token))
            return;

        throw new InvalidDataException(
            $"Scrolling the component form did not bring '{destinationId}' fully into view over an admitted visible target.");
    }

    private static bool IsFullyVisible(GubbTestControlState state)
    {
        if (!HasVisiblePlacement(state) || state.Bounds is not { } bounds || state.ClipBounds is not { } clip)
            return false;

        return clip.Left <= bounds.Left && clip.Top <= bounds.Top &&
            clip.Left + clip.Width >= bounds.Left + bounds.Width &&
            clip.Top + clip.Height >= bounds.Top + bounds.Height;
    }

    private static bool HasVisiblePlacement(GubbTestControlState state) =>
        state.Status == GubbTestControlStateStatus.Present && state.Visible == true &&
        state.Bounds is { Width: > 0, Height: > 0 } &&
        state.ClipBounds is { Width: > 0, Height: > 0 };

    private static async Task<bool> IsFullyVisibleAsync(GubbTestElement element, string id,
        CancellationToken token)
    {
        TimeSpan timeout = TimeSpan.FromSeconds(2);
        Stopwatch elapsed = Stopwatch.StartNew();

        while (elapsed.Elapsed < timeout)
        {
            token.ThrowIfCancellationRequested();
            GubbTestControlState state = await element.ReadStateAsync(token);
            if (state.Status == GubbTestControlStateStatus.Present)
                return IsFullyVisible(state);

            if (state.Status == GubbTestControlStateStatus.Missing)
                throw new InvalidDataException($"Component element '{id}' was missing while checking visibility.");

            if (state.Status != GubbTestControlStateStatus.NotReady)
                throw new InvalidDataException($"Component element '{id}' returned an unavailable state while checking visibility: {state.Status}.");

            await Task.Delay(TimeSpan.FromMilliseconds(30), token);
        }

        throw new TimeoutException($"Component element '{id}' did not become ready for its visibility check within {timeout.TotalSeconds:0} seconds.");
    }

    private static async Task RequireFullyVisibleAsync(GubbTestWindow window, string id, CancellationToken token)
    {
        if (!await IsFullyVisibleAsync(window.ById(id), id, token))
            throw new InvalidDataException($"Component element '{id}' was not fully visible in the scrolled form.");
    }

    private static async Task RequireAbsentAsync(GubbTestWindow window, string id, CancellationToken token)
    {
        GubbTestControlState state = await window.ById(id).ReadStateAsync(token);
        Require(state.Status == GubbTestControlStateStatus.Missing,
            $"Removed component element '{id}' remained in the live form.");
    }

    private static async Task RunViewportEditorAsync(GubbTestWindow window, CancellationToken token)
    {
        await window.PressAsync(GubbTestKey.Tab, token);
        await window.PressAsync(GubbTestKey.Enter, token);
        await window.ById("result").ExpectTextAsync("Editor contains 2 lines.", token);

        await window.PressChordAsync(GubbTestChord.ShiftTab, token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await window.PressAsync(GubbTestKey.Digit7, token);
        await window.PressAsync(GubbTestKey.Tab, token);
        await window.PressAsync(GubbTestKey.Enter, token);
        await window.ById("result").ExpectTextAsync("Editor contains 1 lines.", token);
        await window.PressAsync(GubbTestKey.Tab, token);
    }

    private static async Task SearchAsync(GubbTestWindow window, string fieldId, int digitCount,
        string submittedText, CancellationToken token)
    {
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        for (int digit = 0; digit < digitCount; digit++)
            await window.PressAsync(GubbTestKey.Digit7, token);

        await window.PressAsync(GubbTestKey.Tab, token);
        await window.PressAsync(GubbTestKey.Enter, token);
        await window.ById("result").ExpectTextAsync(submittedText, token);

        string resultPrefix = fieldId == "shipping-search" ? "shipping" : "order";
        await window.PressAsync(GubbTestKey.Tab, token);
        await window.PressAsync(GubbTestKey.Enter, token);
        await window.ById("result").ExpectTextAsync($"Previous {resultPrefix} result", token);

        await window.PressAsync(GubbTestKey.Tab, token);
        await window.PressAsync(GubbTestKey.Enter, token);
        await window.ById("result").ExpectTextAsync($"Next {resultPrefix} result", token);
    }

    private static async Task RequireSearchQueryAsync(GubbTestWindow window, string componentId,
        string expected, CancellationToken token)
    {
        IReadOnlyList<GubbTestInspectionElement> component = await window.InspectAsync(componentId, token);
        GubbTestInspectionElement query = component.Single(element =>
            element.Id == "query" && element.Kind == "TextBox" && element.Visible && element.Enabled);
        await TypedTextBoxObservation.RequireAsync(window.Target(query), expected, token);
    }

    internal static async Task RunPaintAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;

        await window.ById("selection").ExpectTextAsync("Tool: Pencil   ·   Colour: Ink   ·   Width: 4 px", token);

        await window.ById("eraser").ClickAsync(token);
        await window.ById("selection").ExpectTextAsync("Tool: Eraser   ·   Colour: White   ·   Width: 4 px", token);

        await window.ById("pencil").ClickAsync(token);
        await window.ById("selection").ExpectTextAsync("Tool: Pencil   ·   Colour: Ink   ·   Width: 4 px", token);

        GubbTestElement canvas = window.ById("paint-canvas");
        GubbTestControlState canvasState = await canvas.ReadStateAsync(token);
        GubbTestBounds canvasBounds = canvasState.Bounds
            ?? throw new InvalidDataException("The Paint canvas did not expose its committed bounds.");
        GubbTestBounds canvasClip = canvasState.ClipBounds
            ?? throw new InvalidDataException("The Paint canvas did not expose its visible bounds.");
        Require(canvasState.Status == GubbTestControlStateStatus.Present && canvasState.Visible == true &&
            canvasState.Enabled == true && canvasState.PointerCandidateEligible == true &&
            canvasBounds.Width == 512 && canvasBounds.Height == 384 &&
            canvasClip == canvasBounds,
            "The Paint canvas was not a visible, safely admitted input target with enough room for pixel patches.");

        var (initialGeometry, initialScreenshot) = await RunnerScreenshotSupport.CaptureStableAsync(window, token);
        GubbTestWindowInfo content = window.WindowInfo
            ?? throw new InvalidDataException("The Paint window did not expose its authenticated content offset.");
        Require(canvasState.WindowId == initialGeometry.Id,
            "The Paint canvas bounds were not read from the authenticated window.");

        double markX = canvasClip.Left + canvasClip.Width / 2;
        double markY = canvasClip.Top + canvasClip.Height / 2;
        double markPatchSize = 14;
        var initialMark = RunnerScreenshotSupport.CapturePatch(initialScreenshot, initialGeometry, content,
            markX - markPatchSize / 2, markY - markPatchSize / 2, markPatchSize, markPatchSize);
        double neighbourX = markX + 24;
        double neighbourY = markY + 24;
        var initialNeighbour = RunnerScreenshotSupport.CapturePatch(initialScreenshot, initialGeometry, content,
            neighbourX - 4, neighbourY - 4, 8, 8);

        await canvas.ClickAsync(token);
        var (markedGeometry, markedScreenshot) = await RunnerScreenshotSupport.CaptureUntilAsync(window, initialGeometry,
            (_, screenshot) => RunnerScreenshotSupport.CapturePatch(screenshot, initialGeometry, content,
                markX - markPatchSize / 2, markY - markPatchSize / 2, markPatchSize, markPatchSize)
                .CountChangedPixels(initialMark) >= 8,
            "Paint pencil mark", token);
        var markedPatch = RunnerScreenshotSupport.CapturePatch(markedScreenshot, markedGeometry, content,
            markX - markPatchSize / 2, markY - markPatchSize / 2, markPatchSize, markPatchSize);
        var markedNeighbour = RunnerScreenshotSupport.CapturePatch(markedScreenshot, markedGeometry, content,
            neighbourX - 4, neighbourY - 4, 8, 8);
        Require(initialMark.CountChangedPixels(markedPatch) >= 8,
            "The admitted Pencil click did not change a bounded patch of Paint canvas pixels.");
        Require(initialNeighbour.CountChangedPixels(markedNeighbour) == 0,
            "The Paint canvas pixels changed in the nearby unchanged control patch.");

        await window.ById("clear").ClickAsync(token);
        await window.ById("status").ExpectTextAsync("Canvas cleared", token);
        var (clearedGeometry, clearedScreenshot) = await RunnerScreenshotSupport.CaptureUntilAsync(window, initialGeometry,
            (_, screenshot) => RunnerScreenshotSupport.CapturePatch(screenshot, initialGeometry, content,
                markX - markPatchSize / 2, markY - markPatchSize / 2, markPatchSize, markPatchSize)
                .CountChangedPixels(initialMark) == 0,
            "Paint Clear", token);
        Require(RunnerScreenshotSupport.SameClientGeometry(clearedGeometry, initialGeometry),
            "The Paint window geometry changed while checking Clear.");
        var clearedMark = RunnerScreenshotSupport.CapturePatch(clearedScreenshot, clearedGeometry, content,
            markX - markPatchSize / 2, markY - markPatchSize / 2, markPatchSize, markPatchSize);
        var clearedNeighbour = RunnerScreenshotSupport.CapturePatch(clearedScreenshot, clearedGeometry, content,
            neighbourX - 4, neighbourY - 4, 8, 8);
        Require(clearedMark.CountChangedPixels(initialMark) == 0,
            "Clear did not restore the Paint canvas pixels to their initial values.");
        Require(initialNeighbour.CountChangedPixels(clearedNeighbour) == 0,
            "The Paint canvas neighbour changed after Clear.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    internal static async Task RunLiveDashboardAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestElement status = window.ById("status");
        GubbTestElement typing = window.ById("typing");
        GubbTestElement price = window.ById("dashboard-first-price");

        await status.ExpectTextAsync("Ready · quiet feed active", token);
        await FocusDashboardTypingAsync(window, typing, token);
        await typing.TypeTextAsync("updates retained", token);
        await typing.ExpectFocusedAsync(token);
        RequireDashboardText(await typing.ReadTextStateAsync(token), "updates retained", "after typing");

        string initialPrice = (await price.ObserveForCaseAsync(token)).Text
            ?? throw new InvalidDataException("The first Live Dashboard price label did not expose its text.");

        await WaitForPriceUpdateAsync(price, initialPrice, token);

        await typing.ExpectFocusedAsync(token);
        RequireDashboardText(await typing.ReadTextStateAsync(token), "updates retained", "after a quiet price update");
        await status.ExpectTextAsync("Ready · quiet feed active", token);
    }

    private static async Task FocusDashboardTypingAsync(GubbTestWindow window, GubbTestElement typing,
        CancellationToken token)
    {
        for (int tabPress = 0; tabPress < 4; tabPress++)
        {
            GubbTestControlState state = await WaitForReadyTypingStateAsync(typing, token);
            if (state.Focused == true)
            {
                await typing.ExpectFocusedAsync(token);
                return;
            }

            await window.PressAsync(GubbTestKey.Tab, token);
        }

        await typing.ExpectFocusedAsync(token);
    }

    private static async Task<GubbTestControlState> WaitForReadyTypingStateAsync(
        GubbTestElement typing, CancellationToken token)
    {
        TimeSpan timeout = TimeSpan.FromSeconds(2);
        Stopwatch elapsed = Stopwatch.StartNew();

        while (elapsed.Elapsed < timeout)
        {
            token.ThrowIfCancellationRequested();
            GubbTestControlState state = await typing.ReadStateAsync(token);
            if (state.Status == GubbTestControlStateStatus.Present)
            {
                if (state.Focused.HasValue)
                    return state;

                throw new InvalidOperationException($"Dashboard typing focus was not reported: {state}.");
            }

            if (state.Status != GubbTestControlStateStatus.NotReady)
                throw new InvalidOperationException($"Dashboard typing state was unavailable: {state}.");

            await Task.Delay(TimeSpan.FromMilliseconds(30), token);
        }

        throw new TimeoutException($"Dashboard typing focus did not become ready within {timeout.TotalSeconds:0} seconds.");
    }

    private static async Task WaitForPriceUpdateAsync(GubbTestElement price, string initialPrice,
        CancellationToken token)
    {
        TimeSpan timeout = TimeSpan.FromSeconds(11);
        TimeSpan interval = TimeSpan.FromMilliseconds(125);
        long start = Stopwatch.GetTimestamp();

        // The quiet feed visits 72 cells in row order, so this cell changes again within nine seconds.
        while (Stopwatch.GetElapsedTime(start) < timeout)
        {
            token.ThrowIfCancellationRequested();
            GubbTestElementObservation observation = await price.ObserveForCaseAsync(token);
            if (observation.Text is { } currentPrice && currentPrice != initialPrice)
                return;

            await Task.Delay(interval, token);
        }

        throw new TimeoutException($"The first Live Dashboard price did not change within {timeout.TotalSeconds:0} seconds.");
    }

    internal static void RequireDashboardText(GubbTestTextState state, string expected, string operation)
    {
        if (state.Text != expected)
            throw new InvalidOperationException($"The Live Dashboard typing check did not retain its text {operation}.");
    }
}
