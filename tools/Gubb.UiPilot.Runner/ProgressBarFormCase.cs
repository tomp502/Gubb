using Gubb.UiPilot;

internal static class ProgressBarFormCase
{
    private static readonly RunnerScreenshotSupport.Rgb EnabledOverride = new(194, 24, 91);
    private static readonly RunnerScreenshotSupport.Rgb DisabledOverride = new(165, 107, 131);

    internal static async Task RunAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestElement progress = window.ById("progress-bar");
        GubbTestElement readout = window.ById("progress-readout");
        Require(await progress.ReadProgressBarValueAsync(token) == 0, "ProgressBar did not start at zero.");
        await readout.ExpectTextAsync("Value: 0. Theme: Gubb Light. CSS: theme.", token);

        await ClickActionAsync(window, "progress-set-quarter", token);
        Require(await progress.ReadProgressBarValueAsync(token) == 25, "Set 25 did not update the ProgressBar value.");
        await readout.ExpectTextAsync("Value: 25. Theme: Gubb Light. CSS: theme. Set 25 -> effective value 25.", token);

        await ClickActionAsync(window, "progress-set-below", token);
        Require(await progress.ReadProgressBarValueAsync(token) == 0, "Set -20 did not clamp the ProgressBar to zero.");
        await readout.ExpectTextAsync("Value: 0. Theme: Gubb Light. CSS: theme. Set -20 -> effective value 0.", token);

        await ClickActionAsync(window, "progress-set-above", token);
        Require(await progress.ReadProgressBarValueAsync(token) == 100, "Set 120 did not clamp the ProgressBar to 100.");
        await readout.ExpectTextAsync("Value: 100. Theme: Gubb Light. CSS: theme. Set 120 -> effective value 100.", token);

        await ClickActionAsync(window, "progress-repeat", token);
        Require(await progress.ReadProgressBarValueAsync(token) == 100, "Repeating the current ProgressBar value changed it.");
        await readout.ExpectTextAsync(
            "Value: 100. Theme: Gubb Light. CSS: theme. Repeated the effective value; no value change was published.", token);

        await ClickActionAsync(window, "progress-set-quarter", token);
        await ClickActionAsync(window, "progress-toggle-override", token);
        await readout.ExpectTextAsync("Value: 25. Theme: Gubb Light. CSS: app override. Override on.", token);
        Require(await progress.ReadProgressBarValueAsync(token) == 25,
            "Enabling the app fill override changed the retained determinate value.");

        await ClickActionAsync(window, "progress-toggle-mode", token);
        await RequireModeAndValueAsync(progress, readout, 25, indeterminate: true,
            "Mode changed; Value is retained.", token);
        (GubbTestWindowGeometry geometry, int movingStart) = await CaptureMovingFillAsync(window, progress, token);

        await ClickActionAsync(window, "progress-toggle-enabled", token);
        await RequireModeAndValueAsync(progress, readout, 25, indeterminate: true,
            "Bar disabled; Value remains writable.", token);
        PixelFill disabledFirst = await CaptureFillAsync(window, progress, geometry, DisabledOverride, token);
        await Task.Delay(TimeSpan.FromMilliseconds(150), token);
        PixelFill disabledSecond = await CaptureFillAsync(window, progress, geometry, DisabledOverride, token);
        Require(disabledFirst == disabledSecond,
            "The disabled indeterminate ProgressBar fill moved instead of remaining centred.");
        double trackCentre = disabledFirst.TrackLeft + disabledFirst.TrackWidth / 2;
        double fillCentre = disabledFirst.FillLeft + disabledFirst.FillWidth / 2;
        Require(Math.Abs(fillCentre - trackCentre) <= 2,
            $"The disabled indeterminate fill was not centred; track centre={trackCentre:0.##}, fill centre={fillCentre:0.##}.");

        await ClickActionAsync(window, "progress-toggle-enabled", token);
        await RequireModeAndValueAsync(progress, readout, 25, indeterminate: true, "Bar enabled.", token);
        await ClickActionAsync(window, "progress-set-full", token);
        await RequireModeAndValueAsync(progress, readout, 100, indeterminate: true,
            "Set 100 -> effective value 100.", token);
        await ClickActionAsync(window, "progress-toggle-mode", token);
        await RequireModeAndValueAsync(progress, readout, 100, indeterminate: false,
            "Mode changed; Value is retained.", token);
        await ClickActionAsync(window, "progress-set-quarter", token);
        Require(await progress.ReadProgressBarValueAsync(token) == 25,
            "A later determinate update did not replace the retained percentage.");

        await ClickActionAsync(window, "progress-toggle-override", token);
        await readout.ExpectTextAsync("Value: 25. Theme: Gubb Light. CSS: theme. Override cleared.", token);
        Console.WriteLine($"ProgressBar form: enabled override fill moved from x={movingStart}; disabled override fill stayed centred at x={fillCentre:0.##}; latest value 100 survived indeterminate mode and was then updated to 25.");
    }

    private static async Task RequireModeAndValueAsync(GubbTestElement progress, GubbTestElement readout,
        int value, bool indeterminate, string message, CancellationToken token)
    {
        Require(await progress.ReadProgressBarValueAsync(token) == value,
            $"The ProgressBar value was not retained as {value} while {(indeterminate ? "indeterminate" : "determinate")}.");
        string mode = indeterminate ? " Mode: Indeterminate." : string.Empty;
        await readout.ExpectTextAsync($"Value: {value}.{mode} Theme: Gubb Light. CSS: app override. {message}", token);
    }

    private static async Task<(GubbTestWindowGeometry Geometry, int FillLeft)> CaptureMovingFillAsync(
        GubbTestWindow window, GubbTestElement progress, CancellationToken token)
    {
        GubbTestWindowGeometry initial = await window.ReadGeometryAsync(token);
        PixelFill first = await CaptureFillAsync(window, progress, initial, EnabledOverride, token);

        for (int observation = 0; observation < 10; observation++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(120), token);
            PixelFill next = await CaptureFillAsync(window, progress, initial, EnabledOverride, token);
            if (next.FillLeft != first.FillLeft) return (initial, first.FillLeft);
        }

        throw new InvalidOperationException("The enabled indeterminate ProgressBar fill did not move within ten screenshot observations.");
    }

    private static async Task<PixelFill> CaptureFillAsync(GubbTestWindow window, GubbTestElement progress,
        GubbTestWindowGeometry expectedGeometry, RunnerScreenshotSupport.Rgb fillColour, CancellationToken token)
    {
        GubbTestElementObservation observation = await progress.ObserveForCaseAsync(token);
        if (observation.Kind != "ProgressBar" || !observation.Visible || observation.Bounds is not { } bounds ||
            observation.ClipBounds is not { } clip || bounds.Width <= 0 || bounds.Height <= 0 || clip.Width <= 0 || clip.Height <= 0)
            throw new InvalidDataException("The ProgressBar did not have visible committed bounds for screenshot inspection.");

        var (geometry, screenshot) = await RunnerScreenshotSupport.CaptureStableAsync(window, token);
        if (!RunnerScreenshotSupport.SameClientGeometry(expectedGeometry, geometry))
            throw new InvalidOperationException("The ProgressBar form geometry changed during the movement observations.");

        GubbTestWindowInfo content = window.WindowInfo
            ?? throw new InvalidDataException("The authenticated ProgressBar screenshot content offset was not available.");
        int pixelLeft = checked((int)Math.Floor((bounds.Left + content.ContentX) * geometry.Scale));
        int pixelTop = checked((int)Math.Floor((bounds.Top + content.ContentY) * geometry.Scale));
        int pixelRight = checked((int)Math.Ceiling((bounds.Left + bounds.Width + content.ContentX) * geometry.Scale));
        int pixelBottom = checked((int)Math.Ceiling((bounds.Top + bounds.Height + content.ContentY) * geometry.Scale));
        if (pixelLeft < 0 || pixelTop < 0 || pixelRight > screenshot.Width || pixelBottom > screenshot.Height ||
            pixelRight <= pixelLeft || pixelBottom <= pixelTop)
            throw new InvalidDataException("The ProgressBar bounds fell outside the authenticated client screenshot.");

        int fillLeft = int.MaxValue;
        int fillRight = -1;
        for (int x = pixelLeft; x < pixelRight; x++)
        {
            int matchingPixels = 0;
            for (int y = pixelTop; y < pixelBottom; y++)
            {
                int offset = checked((y * screenshot.Width + x) * 4);
                var pixel = new RunnerScreenshotSupport.Rgb(
                    screenshot.Pixels[offset + 2], screenshot.Pixels[offset + 1], screenshot.Pixels[offset]);
                if (pixel.DistanceSquared(fillColour) <= 48) matchingPixels++;
            }

            if (matchingPixels < 2) continue;
            fillLeft = Math.Min(fillLeft, x);
            fillRight = Math.Max(fillRight, x);
        }

        if (fillRight < fillLeft)
            throw new InvalidOperationException($"The ProgressBar fill colour RGB({fillColour.Red},{fillColour.Green},{fillColour.Blue}) was absent from its authenticated screenshot bounds.");

        double trackLeft = pixelLeft / geometry.Scale;
        double trackWidth = (pixelRight - pixelLeft) / geometry.Scale;
        double logicalFillLeft = fillLeft / geometry.Scale;
        double logicalFillWidth = (fillRight - fillLeft + 1) / geometry.Scale;
        return new PixelFill(trackLeft, trackWidth, logicalFillLeft, logicalFillWidth);
    }

    private readonly record struct PixelFill(double TrackLeft, double TrackWidth, double FillLeft, double FillWidth);

    private static async Task ClickActionAsync(GubbTestWindow window, string id, CancellationToken token)
    {
        GubbTestElement action = window.ById(id);
        GubbTestControlState state = await action.ReadStateAsync(token);
        if (state is not { Status: GubbTestControlStateStatus.Present, Kind: "Button", Enabled: true, Visible: true })
            throw new InvalidOperationException($"Action '{id}' is not a present, enabled button.");
        await action.ClickAsync(token);
    }

    private static void Require(bool condition, string detail)
    {
        if (!condition) throw new InvalidOperationException(detail);
    }
}
