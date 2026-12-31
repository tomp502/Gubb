using System.Diagnostics;
using System.Text.RegularExpressions;
using Gubb.UiPilot;
using Gubb.UiPilot.Protocol;

internal sealed class DashboardPanelCase
{
    private const string PanelRootId = "benchmark-panel-root";
    private const int BurstDurationSeconds = 30;
    private static readonly string RunningStatus = $"Running 64 × 3 cells at 24/s + burst for {BurstDurationSeconds} seconds";
    private const string PostPerUpdateSummary = "mode one post per update";
    private const string BoundedInboxSummary = "mode bounded FIFO inbox";
    private const int OwnerResizeLogicalPixels = 120;
    private const int PanelOwnerGapPixels = 12;
    private const string IsolationInitialText = "owner-original";
    private const string IsolationChangedText = "owner-returned";
    private static readonly TimeSpan ControlStateWaitTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ControlStatePollInterval = TimeSpan.FromMilliseconds(40);
    private string? _completedPanelReceipt;

    internal async Task RunAsync(GubbTestApp app, string caseName,
        PerformanceRunnerOptions? performanceOptions, CancellationToken token)
    {
        GubbTestWindow owner = app.MainWindow;
        _completedPanelReceipt = null;

        if (caseName == "dashboard-window-isolation")
        {
            await RunWindowIsolationAsync(owner, token);
            return;
        }

        if (caseName == "dashboard-timing-monitor")
        {
            await RunTimingMonitorAsync(owner, token);
            return;
        }

        GubbTestWindow panel = await OpenPanelAsync(owner, token);

        switch (caseName)
        {
            case "dashboard-panel":
                await RunPostPerUpdateAsync(owner, panel, caseName, performanceOptions, token);
                return;
            case "dashboard-panel-close-owner":
                await RunOwnerCloseAsync(owner, panel, caseName, performanceOptions, token);
                return;
            case "dashboard-panel-bounded-inbox-flashes-off":
                await RunBoundedInboxAsync(owner, panel, caseName, motionEnabled: false,
                    flashesEnabled: false, performanceOptions, token);
                return;
            case "dashboard-panel-bounded-inbox-flashes-on":
                await RunBoundedInboxAsync(owner, panel, caseName, motionEnabled: false,
                    flashesEnabled: true, performanceOptions, token);
                return;
            case "dashboard-panel-bounded-inbox-motion-flashes-on":
                await RunBoundedInboxAsync(owner, panel, caseName, motionEnabled: true,
                    flashesEnabled: true, performanceOptions, token);
                return;
            default:
                throw new ArgumentOutOfRangeException(nameof(caseName), caseName, "Unknown dashboard panel case.");
        }
    }

    private static async Task RunTimingMonitorAsync(GubbTestWindow owner, CancellationToken token)
    {
        const string companionTitle = "Live dashboard · timing monitor";
        GubbTestElement toggle = owner.ById("timing-monitor");
        await toggle.ClickAsync(token);
        await WaitForQuietPriceChangeAsync(owner.ById("dashboard-first-price"), token);
        if (owner.Session is LinuxGubbTestSession session)
        {
            await session.CloseWaylandCompanionAsync(companionTitle, token);
            return;
        }
        if (owner.Session is Win32GubbTestSession win32)
        {
            TestingWindow companion = await win32.ActivateMainWindowFromCompanionAsync(companionTitle, token);
            await toggle.ClickAsync(token);
            await win32.ConfirmCompanionRetiredAsync(companion, companionTitle, token);
            return;
        }

        await toggle.ClickAsync(token);
    }

    private static async Task RunWindowIsolationAsync(GubbTestWindow owner, CancellationToken token)
    {
        GubbTestElement typing = owner.ById("typing");
        await ReplaceTypingTextAsync(owner, typing, IsolationInitialText, token);

        var (ownerGeometry, baselineScreenshot) = await RunnerScreenshotSupport.CaptureStableAsync(owner, token);
        RequireGpuWindow(ownerGeometry);
        GubbTestElementObservation typingObservation = await typing.ObserveForCaseAsync(token);
        if (!typingObservation.Visible || typingObservation.Left is not { } left ||
            typingObservation.Top is not { } top || typingObservation.Width is not > 24 ||
            typingObservation.Height is not > 0)
            throw new InvalidOperationException("The Live Dashboard typing field did not have visible bounds on the owner window.");
        GubbTestBounds typingBounds = new(left, top, typingObservation.Width.Value, typingObservation.Height.Value);
        GubbTestWindowInfo content = owner.WindowInfo
            ?? throw new InvalidDataException("The Live Dashboard owner did not expose its authenticated content offset.");

        RunnerScreenshotSupport.PixelPatch ReadInk(GubbTestWindowGeometry geometry, GubbTestScreenshot screenshot)
        {
            double inset = Math.Min(12, typingBounds.Width / 4);
            double topInset = typingBounds.Height / 3;
            return RunnerScreenshotSupport.CapturePatch(screenshot, geometry, content,
                typingBounds.Left + inset, typingBounds.Top + topInset,
                typingBounds.Width - inset * 2, typingBounds.Height - topInset * 2);
        }

        RunnerScreenshotSupport.PixelPatch initialInk = ReadInk(ownerGeometry, baselineScreenshot);

        GubbTestWindow panel = await OpenPanelAsync(owner, token);
        await RequireCheckedAsync(panel, "motion", true, token);
        await SetCheckedAsync(panel, "motion", false, token);

        await panel.CloseAsync(token);

        GubbTestWindowGeometry returnedOwnerGeometry = await owner.ReadGeometryAsync(token);
        if (!RunnerScreenshotSupport.SameClientGeometry(ownerGeometry, returnedOwnerGeometry))
            throw new InvalidOperationException("Closing the Live Dashboard panel replaced or changed the authenticated owner window.");
        SampleActionsCase.RequireDashboardText(await typing.ReadTextStateAsync(token), IsolationInitialText,
            "after the panel closed");

        await ReplaceTypingTextAsync(owner, typing, IsolationChangedText, token);
        var (changedGeometry, changedScreenshot) = await RunnerScreenshotSupport.CaptureUntilAsync(owner,
            ownerGeometry,
            (geometry, screenshot) => ReadInk(geometry, screenshot).CountChangedPixels(initialInk) >= 8,
            "Live Dashboard owner text change", token);
        RunnerScreenshotSupport.PixelPatch changedInk = ReadInk(changedGeometry, changedScreenshot);
        if (initialInk.CountChangedPixels(changedInk) < 8)
            throw new InvalidOperationException("Editing the Live Dashboard owner after panel close did not change its typing field pixels.");

        await ReplaceTypingTextAsync(owner, typing, IsolationInitialText, token);
        var (restoredGeometry, restoredScreenshot) = await RunnerScreenshotSupport.CaptureUntilAsync(owner,
            ownerGeometry,
            (geometry, screenshot) => ReadInk(geometry, screenshot).CountChangedPixels(initialInk) == 0,
            "Live Dashboard owner text restoration", token);
        RunnerScreenshotSupport.PixelPatch restoredInk = ReadInk(restoredGeometry, restoredScreenshot);
        if (initialInk.CountChangedPixels(restoredInk) != 0)
            throw new InvalidOperationException("Restoring the Live Dashboard owner text did not restore its typing field pixels.");
    }

    private static async Task ReplaceTypingTextAsync(GubbTestWindow owner, GubbTestElement typing,
        string text, CancellationToken token)
    {
        await typing.ClickAsync(token);
        await owner.PressChordAsync(GubbTestChord.ControlA, token);
        await typing.TypeTextAsync(text, token);
        await typing.ExpectFocusedAsync(token);
        SampleActionsCase.RequireDashboardText(await typing.ReadTextStateAsync(token), text,
            "after replacement");
        await owner.PressAsync(GubbTestKey.Tab, token);
    }

    private static void RequireGpuWindow(GubbTestWindowGeometry geometry)
    {
        string expectedHost = OperatingSystem.IsLinux() ? "Wayland" : "Win32";
        bool supportedRenderer = OperatingSystem.IsLinux()
            ? geometry.Renderer == "Vulkan"
            : geometry.Renderer is "Vulkan" or "Direct3D11" or "Direct3D12" or "OpenGL";
        if (geometry.Host != expectedHost || !supportedRenderer)
            throw new InvalidOperationException($"The window isolation check requires a GPU-backed {expectedHost} window; observed {geometry.Host}/{geometry.Renderer}.");
    }


    private async Task RunPostPerUpdateAsync(GubbTestWindow owner, GubbTestWindow panel, string caseName,
        PerformanceRunnerOptions? performanceOptions, CancellationToken token)
    {
        await SelectWorkloadAsync(panel, 2, token);
        await SelectUpdateModeAsync(panel, 1, token);
        await SetCheckedAsync(panel, "motion", false, token);
        await SetCheckedAsync(panel, "flashes", true, token);
        GubbTestWindow stalePanel = panel;
        await panel.CloseAsync(token);

        panel = await OpenPanelAsync(owner, token);
        await RequireStaleScopeAsync(stalePanel, token);
        await RequireSettingsAsync(panel, 2, 1, motionEnabled: false, flashesEnabled: true, token);

        await SelectWorkloadAsync(panel, 4, token);
        await SelectUpdateModeAsync(panel, 0, token);
        await SetCheckedAsync(panel, "motion", true, token);
        await SetCheckedAsync(panel, "flashes", false, token);
        await RunAndVerifyAsync(owner, panel, caseName, performanceOptions, "post-per-update", resize: true, token);
    }

    private async Task RunBoundedInboxAsync(GubbTestWindow owner, GubbTestWindow panel, string caseName,
        bool motionEnabled, bool flashesEnabled, PerformanceRunnerOptions? performanceOptions, CancellationToken token)
    {
        await SetCheckedAsync(panel, "motion", motionEnabled, token);
        await SetCheckedAsync(panel, "flashes", flashesEnabled, token);
        await SelectWorkloadAsync(panel, 4, token);
        await SelectUpdateModeAsync(panel, 1, token);
        await RunAndVerifyAsync(owner, panel, caseName, performanceOptions, "bounded-inbox", resize: false, token);
    }

    private async Task RunOwnerCloseAsync(GubbTestWindow owner, GubbTestWindow panel, string caseName,
        PerformanceRunnerOptions? performanceOptions, CancellationToken token)
    {
        await RunAndVerifyAsync(owner, panel, caseName, performanceOptions, "post-per-update", resize: false, token);

        await SetCheckedAsync(panel, "motion", false, token);
        await SetCheckedAsync(panel, "flashes", true, token);
        await SelectWorkloadAsync(panel, 4, token);
        await SelectUpdateModeAsync(panel, 1, token);
        await panel.ById("start").ClickAsync(token);
        await panel.ById("status").ExpectTextAsync(RunningStatus, token);
        await RequireSettingsDisabledAsync(panel, token);

        await Task.Delay(TimeSpan.FromSeconds(3), token);
        await panel.ClickOwnerAsync(OperatingSystem.IsLinux() ? "typing-label" : "typing", token);
        await owner.CloseAsync(token);

    }

    private async Task RunAndVerifyAsync(GubbTestWindow owner, GubbTestWindow panel,
        string caseName, PerformanceRunnerOptions? performanceOptions, string expectedMode, bool resize,
        CancellationToken token)
    {
        await PlacePanelForOwnerActivityAsync(owner, panel, resize, token);
        await panel.ById("start").ClickAsync(token);
        await panel.ById("status").ExpectTextAsync(RunningStatus, token);
        Stopwatch burstWindow = Stopwatch.StartNew();
        await RequireSettingsDisabledAsync(panel, token);

        string expectedSummary = expectedMode == "bounded-inbox" ? BoundedInboxSummary : PostPerUpdateSummary;
        string expectedInput = expectedMode == "bounded-inbox" ? "bounded input stays live" : "updates retained";
        GubbTestElement typing = owner.ById("typing");

        async Task ObserveRunAsync(CancellationToken captureToken)
        {
            await panel.ClickOwnerAsync(OperatingSystem.IsLinux() ? "typing-label" : "typing", captureToken);
            if (resize)
            {
                GubbTestWindowGeometry before = await owner.ReadGeometryAsync(captureToken);
                GubbTestWindowGeometry resized = await owner.ResizeRightEdgeAsync(before.ContentWidth + OwnerResizeLogicalPixels, captureToken);
                if (resized.ContentWidth <= before.ContentWidth)
                    throw new InvalidOperationException("The Live Dashboard main window did not grow while the benchmark panel was open.");
            }

            await typing.TypeTextAsync(expectedInput, captureToken);
            await typing.ExpectFocusedAsync(captureToken);
            SampleActionsCase.RequireDashboardText(await typing.ReadTextStateAsync(captureToken), expectedInput,
                "after typing");
            await ScrollPriceTableAsync(owner, captureToken);

            TimeSpan remainingBurstWindow = RemainingBurstWindow(burstWindow.Elapsed);
            _completedPanelReceipt = await WaitForCompletedReceiptAsync(panel, expectedSummary,
                remainingBurstWindow, captureToken);
        }

        if (performanceOptions is null)
        {
            await ObserveRunAsync(token);
        }
        else
        {
            await PerformanceJourney.RunAsync(owner, caseName,
                performanceOptions, ObserveRunAsync, token,
                () => ReadWorkloadFacts(_completedPanelReceipt
                    ?? throw new InvalidDataException("The completed Live Dashboard panel receipt was unavailable."),
                    expectedInput));
        }

        // A final text read also records focus, which can change after the last input.
        SampleActionsCase.RequireDashboardText(await typing.ReadTextStateAsync(token), expectedInput,
            "after the benchmark and owner activity");
        await owner.ById("status").ExpectTextAsync("Ready · quiet feed active", token);
        await WaitForQuietPriceChangeAsync(owner.ById("dashboard-first-price"), token);
    }

    private static async Task ScrollPriceTableAsync(GubbTestWindow owner, CancellationToken token)
    {
        GubbTestElement price = owner.ById("dashboard-first-price");
        double initialTop = await WaitForPriceTopAsync(price, static _ => true, token);
        await owner.ById("price-table-scrollbar").WheelAsync(GubbTestWheelAxis.Vertical, -2, token);
        _ = await WaitForPriceTopAsync(price, top => top != initialTop, token);

        await owner.ById("price-table-scrollbar").WheelAsync(GubbTestWheelAxis.Vertical, 2, token);
        _ = await WaitForPriceTopAsync(price, top => top == initialTop, token);
    }

    private static async Task PlacePanelForOwnerActivityAsync(GubbTestWindow owner,
        GubbTestWindow panel, bool resize, CancellationToken token)
    {
        if (!OperatingSystem.IsWindows())
            return;

        GubbTestWindowPlacement ownerPlacement = await owner.ReadNativePlacementAsync(token);
        GubbTestWindowPlacement panelPlacement = await panel.ReadNativePlacementAsync(token);
        if (PanelHasClearance(ownerPlacement, panelPlacement, resize))
            return;

        (int left, int top) = ChoosePanelDestination(ownerPlacement, panelPlacement, resize);
        await panel.MoveOwnedWindowToAsync(left, top, token);

        ownerPlacement = await owner.ReadNativePlacementAsync(token);
        panelPlacement = await panel.ReadNativePlacementAsync(token);
        RequirePanelClearOfOwner(ownerPlacement, panelPlacement, resize);
    }

    internal static (int Left, int Top) ChoosePanelDestination(GubbTestWindowPlacement owner,
        GubbTestWindowPlacement panel, bool resize)
    {
        ValidatePlacementGeometry(owner, panel);

        int expandedOwnerRight = PlannedOwnerRight(owner, resize);
        int panelWidth = panel.Right - panel.Left;
        int panelHeight = panel.Bottom - panel.Top;
        (int Left, int Top)[] candidates =
        [
            (checked(expandedOwnerRight + PanelOwnerGapPixels), owner.Top),
            (checked(owner.Left - panelWidth - PanelOwnerGapPixels), owner.Top),
            (owner.Left, checked(owner.Bottom + PanelOwnerGapPixels)),
            (owner.Left, checked(owner.Top - panelHeight - PanelOwnerGapPixels))
        ];

        foreach ((int left, int top) in candidates)
        {
            bool fitsWorkArea = left >= owner.WorkLeft && top >= owner.WorkTop &&
                (long)left + panelWidth <= owner.WorkRight && (long)top + panelHeight <= owner.WorkBottom;
            if (!fitsWorkArea)
                continue;

            return (left, top);
        }

        throw new InvalidOperationException(
            $"The Live Dashboard panel {panelWidth}×{panelHeight} cannot be placed clear of the owner and planned resize inside the current monitor work area.");
    }

    private static void RequirePanelClearOfOwner(GubbTestWindowPlacement owner,
        GubbTestWindowPlacement panel, bool resize)
    {
        if (!PanelHasClearance(owner, panel, resize))
            throw new InvalidOperationException("The Live Dashboard panel still overlaps the owner or its planned resize edge after caption movement.");
    }

    internal static bool PanelHasClearance(GubbTestWindowPlacement owner,
        GubbTestWindowPlacement panel, bool resize)
    {
        ValidatePlacementGeometry(owner, panel);
        int expandedOwnerRight = PlannedOwnerRight(owner, resize);
        bool overlapsOwner = panel.Left < expandedOwnerRight + PanelOwnerGapPixels &&
            panel.Right > owner.Left - PanelOwnerGapPixels &&
            panel.Top < owner.Bottom + PanelOwnerGapPixels && panel.Bottom > owner.Top - PanelOwnerGapPixels;
        return !overlapsOwner;
    }

    private static void ValidatePlacementGeometry(GubbTestWindowPlacement owner,
        GubbTestWindowPlacement panel)
    {
        if (owner.WorkLeft != panel.WorkLeft || owner.WorkTop != panel.WorkTop ||
            owner.WorkRight != panel.WorkRight || owner.WorkBottom != panel.WorkBottom ||
            owner.Right <= owner.Left || owner.Bottom <= owner.Top ||
            panel.Right <= panel.Left || panel.Bottom <= panel.Top || owner.Dpi == 0)
            throw new InvalidOperationException("The Live Dashboard owner and panel must have valid geometry on the same monitor work area.");
    }

    private static int PlannedOwnerRight(GubbTestWindowPlacement owner, bool resize) =>
        resize
            ? checked(owner.Right + (int)Math.Ceiling((double)OwnerResizeLogicalPixels * owner.Dpi / 96d))
            : owner.Right;

    private static async Task<double> WaitForPriceTopAsync(GubbTestElement price,
        Func<double, bool> matches, CancellationToken token)
    {
        Stopwatch elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed < TimeSpan.FromSeconds(2))
        {
            token.ThrowIfCancellationRequested();
            GubbTestControlState state = await price.ReadStateAsync(token);
            if (state.Status == GubbTestControlStateStatus.NotReady)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(40), token);
                continue;
            }
            if (state.Status != GubbTestControlStateStatus.Present || state.Bounds is not { } bounds)
                throw new InvalidDataException("The Live Dashboard first price lost its committed bounds while scrolling.");
            if (matches(bounds.Top))
                return bounds.Top;

            await Task.Delay(TimeSpan.FromMilliseconds(40), token);
        }

        throw new TimeoutException("The Live Dashboard first price did not reach the expected vertical scroll position.");
    }

    private static async Task WaitForQuietPriceChangeAsync(GubbTestElement price, CancellationToken token)
    {
        string? initialText = (await price.ObserveForCaseAsync(token)).Text;
        if (initialText is null)
            throw new InvalidDataException("The Live Dashboard first price text was unavailable after the benchmark.");

        Stopwatch elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed < TimeSpan.FromSeconds(11))
        {
            token.ThrowIfCancellationRequested();
            string? currentText = (await price.ObserveForCaseAsync(token)).Text;
            if (currentText is not null && currentText != initialText)
                return;

            await Task.Delay(TimeSpan.FromMilliseconds(125), token);
        }

        throw new TimeoutException("The Live Dashboard quiet price feed did not update after the benchmark completed.");
    }

    private static async Task<string> WaitForCompletedReceiptAsync(GubbTestWindow panel, string expectedSummary,
        TimeSpan initialDelay, CancellationToken token)
    {
        TimeSpan timeout = TimeSpan.FromSeconds(40);
        Stopwatch elapsed = Stopwatch.StartNew();
        if (initialDelay > TimeSpan.Zero)
            await Task.Delay(initialDelay, token);

        while (elapsed.Elapsed < timeout)
        {
            token.ThrowIfCancellationRequested();
            string status = (await panel.ById("status").ObserveForCaseAsync(token)).Text ?? string.Empty;
            if (status.StartsWith("normal completion", StringComparison.Ordinal))
            {
                string receipt = (await panel.ById("receipt").ReadTextStateAsync(token)).Text ?? string.Empty;
                if (!receipt.Contains(expectedSummary, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"The completed panel receipt did not use {expectedSummary}: {status}");
                if (!Regex.IsMatch(receipt, @"Queue drain: [^\r\n]*, complete", RegexOptions.IgnoreCase) ||
                    !HasSuccessfulHostDraw(receipt))
                    throw new InvalidDataException("The completed Live Dashboard panel receipt did not report a drained queue and frame summary.");
                return receipt;
            }

            await Task.Delay(TimeSpan.FromSeconds(1), token);
        }

        throw new TimeoutException("The Live Dashboard benchmark did not complete within 40 seconds.");
    }

    internal static TimeSpan RemainingBurstWindow(TimeSpan elapsed)
    {
        TimeSpan duration = TimeSpan.FromSeconds(BurstDurationSeconds);
        return elapsed >= duration ? TimeSpan.Zero : duration - elapsed;
    }

    private static IReadOnlyDictionary<string, string> ReadWorkloadFacts(string receipt, string typingFixture)
    {
        IReadOnlyDictionary<string, string> lines = ReadReceiptLines(receipt);

        static Match RequiredMatch(IReadOnlyDictionary<string, string> lines, string prefix, string pattern, string field)
        {
            string line = FindLine(lines, prefix);
            Match match = Regex.Match(line, pattern, RegexOptions.CultureInvariant);
            if (!match.Success)
                throw new InvalidDataException($"The completed Live Dashboard receipt had an invalid {field} line.");
            return match;
        }

        Match run = RequiredMatch(lines, "Run:",
            @"^Run: [0-9a-f]{8} · mode (?<mode>[^\r\n]+)$", "run");
        Match workload = RequiredMatch(lines, "Workload:",
            @"^Workload: (?<rows>\d+) rows × (?<columns>\d+) price columns · requested aggregate (?<rate>\d+)/s · (?<duration>\d+)s · seed (?<seed>\d+)(?: · (?<arrivals>\d+) extra burst arrivals)?$",
            "workload");
        Match counts = RequiredMatch(lines, "Feed counts:",
            @"^Feed counts: scheduled (?<scheduled>\d+) · generated (?<generated>\d+) · accepted (?<accepted>\d+) · applied (?<applied>\d+)$",
            "feed counts");
        Match stops = RequiredMatch(lines, "Feed stops:",
            @"^Feed stops: update-post rejects (?<postRejects>\d+) · inbox-wake rejects (?<wakeRejects>\d+) · cap stops (?<capStops>\d+)$",
            "feed stops");
        Match toggles = RequiredMatch(lines, "Toggle use:",
            @"^Toggle use: motion (?<motion>on|off) · flash (?<flashes>on|off)$", "toggle");
        string? diagnosticsLine = FindOptionalLine(lines, "Diagnostics:");
        Match diagnostics = diagnosticsLine is null
            ? Match.Empty
            : Regex.Match(diagnosticsLine,
                "^Diagnostics: benchmark trace (?<trace>on|off) · window timing (?<window>on|off) · timing monitor (?<monitor>on|off)$",
                RegexOptions.CultureInvariant);
        if (diagnosticsLine is not null && !diagnostics.Success)
            throw new InvalidDataException("The completed Live Dashboard receipt had an invalid diagnostics line.");
        Match geometry = RequiredMatch(lines, "Geometry:",
            @"^Geometry: .* · resize/mixed (?<resize>yes|no)$", "geometry");

        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["mode"] = run.Groups["mode"].Value,
            ["rows"] = workload.Groups["rows"].Value,
            ["priceColumns"] = workload.Groups["columns"].Value,
            ["requestedRatePerSecond"] = workload.Groups["rate"].Value,
            ["durationSeconds"] = workload.Groups["duration"].Value,
            ["seed"] = workload.Groups["seed"].Value,
            ["extraBurstArrivals"] = workload.Groups["arrivals"].Success ? workload.Groups["arrivals"].Value : "0",
            ["motion"] = toggles.Groups["motion"].Value,
            ["flashes"] = toggles.Groups["flashes"].Value,
            ["scheduled"] = counts.Groups["scheduled"].Value,
            ["generated"] = counts.Groups["generated"].Value,
            ["accepted"] = counts.Groups["accepted"].Value,
            ["applied"] = counts.Groups["applied"].Value,
            ["updatePostRejects"] = stops.Groups["postRejects"].Value,
            ["inboxWakeRejects"] = stops.Groups["wakeRejects"].Value,
            ["capStops"] = stops.Groups["capStops"].Value,
            ["queueDrainOutcome"] = "complete",
            ["resizeMixed"] = geometry.Groups["resize"].Value,
            ["typingFixture"] = typingFixture,
            ["benchmarkTrace"] = diagnostics.Success ? diagnostics.Groups["trace"].Value : "unavailable",
            ["windowTiming"] = diagnostics.Success ? diagnostics.Groups["window"].Value : "unavailable",
            ["timingMonitor"] = diagnostics.Success ? diagnostics.Groups["monitor"].Value : "unavailable"
        };
    }

    private static async Task<GubbTestWindow> OpenPanelAsync(GubbTestWindow owner, CancellationToken token)
    {
        return await owner.OpenOwnedWindowAsync("benchmark-panel", PanelRootId, token);
    }

    internal void VerifyReceipt(string caseName, GubbTestReceipt receipt)
    {
        if (receipt.Outcome != "passed" || receipt.ChildExitCode != 0 || receipt.ForcedTermination ||
            receipt.CleanupErrors.Count != 0)
            throw new InvalidDataException("The Live Dashboard UiPilot process did not finish with a clean shutdown receipt.");

        bool ownerCloseCase = caseName == "dashboard-panel-close-owner";
        bool expectedCloseRequested = !ownerCloseCase || receipt.Window?.Host == "Wayland";
        if (receipt.CloseRequested != expectedCloseRequested || receipt.UserCloseRequested != ownerCloseCase)
            throw new InvalidDataException("The Live Dashboard UiPilot process reported the wrong close route.");

        string output = NormaliseDashboardReceiptSeparators(receipt.StandardOutput);
        if (caseName == "dashboard-window-isolation")
            return;
        if (caseName == "dashboard-timing-monitor")
        {
            VerifyTimingMonitorReceipt(receipt, output);
            return;
        }

        if (_completedPanelReceipt is null)
            throw new InvalidDataException("The Live Dashboard case did not retain its Latest receipt text.");
        string panelReceipt = _completedPanelReceipt;
        Match panelRun = Regex.Match(panelReceipt, @"Run: ([0-9a-f]{8}) · mode ");
        Match outputRun = Regex.Match(output, @"Run: ([0-9a-f]{8}) · mode ");
        if (!panelRun.Success || !outputRun.Success || panelRun.Groups[1].Value != outputRun.Groups[1].Value)
            throw new InvalidDataException("The Live Dashboard Latest receipt and process stdout did not identify the same benchmark run.");
        RequireMatchingSummary(panelReceipt, output);
        if (ownerCloseCase)
        {
            RequireInterruptedCloseReceipt(output, panelRun.Groups[1].Value);
            return;
        }

        string expectedToggles = caseName switch
        {
            "dashboard-panel" => "Toggle use: motion on · flash off",
            "dashboard-panel-bounded-inbox-flashes-off" => "Toggle use: motion off · flash off",
            "dashboard-panel-bounded-inbox-motion-flashes-on" => "Toggle use: motion on · flash on",
            _ => "Toggle use: motion off · flash on"
        };
        if (!output.Contains("Workload: 64 rows × 3 price columns", StringComparison.Ordinal) ||
            !output.Contains(expectedToggles, StringComparison.Ordinal))
            throw new InvalidDataException("The completed Live Dashboard process receipt did not match its panel settings.");

        bool resizeExpected = caseName == "dashboard-panel";
        if (!output.Contains(resizeExpected ? "resize/mixed yes" : "resize/mixed no", StringComparison.Ordinal))
            throw new InvalidDataException("The completed Live Dashboard process receipt did not match the case's resize setting.");

        if (caseName == "dashboard-panel")
        {
            GubbTestStep? staleRefusal = receipt.Steps.FirstOrDefault(step =>
                step.Action == "observe owned-window click admission" && step.Locator == "start");
            if (!IsExpectedStaleStart(staleRefusal))
                throw new InvalidDataException("The stale panel scope did not leave a zero-input refusal in the UiPilot receipt.");
        }
    }

    private static void VerifyTimingMonitorReceipt(GubbTestReceipt receipt, string output)
    {
        const string runningMessage = "Timing monitor running; source thread differs from monitor thread";
        const string titleCloseMessage = "Timing monitor title close on thread";
        const string clearedMessage = "Timing monitor title close cleared the requested-open state";
        const string retiredMessage = "Timing monitor retired on thread";
        int runningIndex = output.IndexOf(runningMessage, StringComparison.Ordinal);
        int titleCloseIndex = output.IndexOf(titleCloseMessage, StringComparison.Ordinal);
        int clearedIndex = output.IndexOf(clearedMessage, StringComparison.Ordinal);
        int retiredIndex = output.IndexOf(retiredMessage, StringComparison.Ordinal);
        if (runningIndex < 0 || retiredIndex <= runningIndex)
            throw new InvalidDataException("The Live Dashboard Timing Monitor did not report running and then retired.");
        if (receipt.Window?.Host == "Wayland" &&
            (titleCloseIndex <= runningIndex || titleCloseIndex >= retiredIndex ||
             clearedIndex <= runningIndex || clearedIndex >= retiredIndex))
            throw new InvalidDataException("The Live Dashboard Timing Monitor did not report its title close and cleared requested-open state before retirement.");

        if (receipt.StandardError.Contains("Timing monitor", StringComparison.OrdinalIgnoreCase) ||
            output.Contains("Timing monitor retirement failed", StringComparison.Ordinal))
            throw new InvalidDataException("The Live Dashboard Timing Monitor reported an error.");
    }

    private static async Task RequireStaleScopeAsync(GubbTestWindow stalePanel, CancellationToken token)
    {
        GubbTestStep refusal = await stalePanel.ObserveOwnedClickAdmissionAsync("start", token);
        if (!IsExpectedStaleStart(refusal))
            throw new InvalidOperationException("The closed Live Dashboard panel scope was not refused before it could click Start.");
    }

    private static bool IsExpectedStaleStart(GubbTestStep? step) =>
        step is { Status: "stale", AttemptedInputEvents: 0, InsertedInputEvents: 0 };

    private static async Task RequireSettingsAsync(GubbTestWindow panel, int workloadIndex, int modeIndex,
        bool motionEnabled, bool flashesEnabled, CancellationToken token)
    {
        await RequireSelectedIndexAsync(panel, "workload", workloadIndex, token);
        await RequireSelectedIndexAsync(panel, "update-mode", modeIndex, token);
        await RequireCheckedAsync(panel, "motion", motionEnabled, token);
        await RequireCheckedAsync(panel, "flashes", flashesEnabled, token);
    }

    private static async Task SelectWorkloadAsync(GubbTestWindow panel, int selectedIndex, CancellationToken token) =>
        await SelectIndexAsync(panel, "workload", selectedIndex, token);

    private static async Task SelectUpdateModeAsync(GubbTestWindow panel, int selectedIndex, CancellationToken token) =>
        await SelectIndexAsync(panel, "update-mode", selectedIndex, token);

    private static async Task SelectIndexAsync(GubbTestWindow panel, string id, int selectedIndex,
        CancellationToken token)
    {
        GubbTestElement element = panel.ById(id);
        GubbTestControlState state = await WaitForControlStateAsync(element, id, static _ => true,
            "a present control state", token);
        int currentIndex = RequireValue(state, id).SelectedIndex
            ?? throw new InvalidDataException($"The Live Dashboard {id} selection index was unavailable.");
        await FocusByTabAsync(panel, id, token);

        GubbTestKey key = selectedIndex > currentIndex ? GubbTestKey.Down : GubbTestKey.Up;
        for (int index = currentIndex; index != selectedIndex; index += selectedIndex > currentIndex ? 1 : -1)
            await panel.PressAsync(key, token);

        await RequireSelectedIndexAsync(panel, id, selectedIndex, token);
    }

    private static async Task FocusByTabAsync(GubbTestWindow panel, string id, CancellationToken token)
    {
        GubbTestElement element = panel.ById(id);
        for (int tabPress = 0; tabPress < 12; tabPress++)
        {
            GubbTestControlState state = await WaitForControlStateAsync(element, id, static _ => true,
                "a present control state before keyboard focus input", token);
            if (state.Focused == true)
                return;

            await panel.PressAsync(GubbTestKey.Tab, token);
        }

        GubbTestControlState finalState = await WaitForControlStateAsync(element, id, static _ => true,
            "a present control state after keyboard focus input", token);
        if (finalState.Focused == true)
            return;

        throw new TimeoutException($"The Live Dashboard {id} did not receive focus after 12 Tab presses.");
    }

    private static async Task RequireSelectedIndexAsync(GubbTestWindow panel, string id, int expected,
        CancellationToken token)
    {
        await WaitForControlStateAsync(panel.ById(id), id,
            state => RequireSelectedIndex(state, id) == expected,
            $"selection index {expected}", token);
    }

    private static async Task SetCheckedAsync(GubbTestWindow panel, string id, bool expected,
        CancellationToken token)
    {
        GubbTestElement element = panel.ById(id);
        GubbTestControlState state = await WaitForControlStateAsync(element, id, static _ => true,
            "a present control state", token);
        bool actual = RequireValue(state, id).IsChecked
            ?? throw new InvalidDataException($"The Live Dashboard {id} checkbox state was unavailable.");
        if (actual != expected)
            await element.ClickAsync(token);
        await RequireCheckedAsync(panel, id, expected, token);
    }

    private static async Task RequireCheckedAsync(GubbTestWindow panel, string id, bool expected,
        CancellationToken token)
    {
        await WaitForControlStateAsync(panel.ById(id), id,
            state => RequireCheckedValue(state, id) == expected,
            $"checkbox checked state {expected}", token);
    }

    private static async Task<GubbTestControlState> WaitForControlStateAsync(GubbTestElement element, string id,
        Func<GubbTestControlState, bool> matches, string expected, CancellationToken token)
    {
        Stopwatch elapsed = Stopwatch.StartNew();
        GubbTestControlStateStatus? lastStatus = null;
        while (elapsed.Elapsed < ControlStateWaitTimeout)
        {
            token.ThrowIfCancellationRequested();
            GubbTestControlState state = await element.ReadStateAsync(token);
            lastStatus = state.Status;
            if (state.Status == GubbTestControlStateStatus.NotReady)
            {
                await Task.Delay(ControlStatePollInterval, token);
                continue;
            }

            if (state.Status != GubbTestControlStateStatus.Present)
                throw new InvalidOperationException($"The Live Dashboard {id} control state was unavailable: {state.Status}.");
            if (matches(state))
                return state;

            await Task.Delay(ControlStatePollInterval, token);
        }

        throw new TimeoutException(
            $"The Live Dashboard {id} did not reach {expected} within {ControlStateWaitTimeout.TotalSeconds:0} seconds (last status {lastStatus}).");
    }

    private static int RequireSelectedIndex(GubbTestControlState state, string id) =>
        RequireValue(state, id).SelectedIndex
            ?? throw new InvalidDataException($"The Live Dashboard {id} selection index was unavailable.");

    private static bool RequireCheckedValue(GubbTestControlState state, string id) =>
        RequireValue(state, id).IsChecked
            ?? throw new InvalidDataException($"The Live Dashboard {id} checkbox state was unavailable.");

    private static GubbTestControlValue RequireValue(GubbTestControlState state, string id)
    {
        if (state.Status != GubbTestControlStateStatus.Present || state.Value is null)
            throw new InvalidDataException($"The Live Dashboard {id} value was unavailable: {state.Status}.");
        return state.Value;
    }

    private static async Task RequireSettingsDisabledAsync(GubbTestWindow panel, CancellationToken token)
    {
        foreach (string id in new[] { "workload", "update-mode", "motion", "flashes", "start" })
        {
            await WaitForControlStateAsync(panel.ById(id), id,
                state => state.Enabled switch
                {
                    false => true,
                    true => false,
                    null => throw new InvalidDataException($"The Live Dashboard {id} enabled state was unavailable."),
                },
                "disabled while a benchmark is running", token);
        }
    }

    private static void RequireInterruptedCloseReceipt(string output, string completedRunId)
    {
        int closeReceiptStart = output.LastIndexOf("Close receipt", StringComparison.Ordinal);
        string closeReceipt = closeReceiptStart < 0 ? string.Empty : output[closeReceiptStart..];
        Match run = Regex.Match(closeReceipt, @"Run: ([0-9a-f]{8}) · mode bounded FIFO inbox");
        Match counts = Regex.Match(closeReceipt, @"Close receipt · accepted/applied ([0-9]+)/([0-9]+)");
        Match feedCounts = Regex.Match(closeReceipt, @"Feed counts: .*accepted ([0-9]+) · applied ([0-9]+)");
        if (!run.Success || !counts.Success || closeReceiptStart < 0 ||
            !int.TryParse(counts.Groups[1].Value, out int accepted) || accepted <= 0 ||
            !int.TryParse(counts.Groups[2].Value, out int applied) || applied < 0 || applied > accepted ||
            !feedCounts.Success || counts.Groups[1].Value != feedCounts.Groups[1].Value || counts.Groups[2].Value != feedCounts.Groups[2].Value ||
            !closeReceipt.Contains("Feed: early close", StringComparison.OrdinalIgnoreCase) ||
            !HasSuccessfulHostDraw(closeReceipt) ||
            !closeReceipt.Contains("Workload: 64 rows × 3 price columns", StringComparison.Ordinal) ||
            !closeReceipt.Contains("Toggle use: motion off · flash on", StringComparison.Ordinal))
            throw new InvalidDataException("The Live Dashboard owner-close stdout did not contain the bounded-inbox interrupted run ID, reason, counts and frame summary.");
        if (completedRunId == run.Groups[1].Value)
            throw new InvalidDataException("The Live Dashboard owner-close receipt did not identify a different run from the completed Latest receipt.");
    }

    private static bool HasSuccessfulHostDraw(string receipt)
    {
        Match frames = Regex.Match(receipt, @"frames [0-9.]+s, ([0-9]+) successful host draws");
        return frames.Success && int.TryParse(frames.Groups[1].Value, out int drawCount) && drawCount > 0;
    }

    private static void RequireMatchingSummary(string panelReceipt, string output)
    {
        IReadOnlyDictionary<string, string> panelLines = ReadReceiptLines(panelReceipt);
        IReadOnlyDictionary<string, string> outputLines = ReadReceiptLines(output);
        string[] prefixes =
        [
            "Run:", "Workload:", "Feed:", "Feed counts:", "Feed stops:", "Queue drain:",
            "Schedule slip:", "Admission cap:", "Cap depth:", "Oldest admitted age:",
            "Peak logical outstanding:", "Latency:", "Toggle use:", "Geometry:"
        ];
        foreach (string prefix in prefixes)
        {
            if (!string.Equals(FindLine(panelLines, prefix), FindLine(outputLines, prefix), StringComparison.Ordinal))
                throw new InvalidDataException($"The Live Dashboard panel and process stdout receipts differed at {prefix}");
        }

        if (!string.Equals(FindOptionalLine(panelLines, "Diagnostics:"), FindOptionalLine(outputLines, "Diagnostics:"), StringComparison.Ordinal))
            throw new InvalidDataException("The Live Dashboard panel and process stdout receipts differed at Diagnostics.");

        if (!string.Equals(FindFrameSummary(panelReceipt), FindFrameSummary(output), StringComparison.Ordinal))
            throw new InvalidDataException("The Live Dashboard panel and process stdout frame summaries differed.");
    }

    private static IReadOnlyDictionary<string, string> ReadReceiptLines(string receipt)
    {
        var lines = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string line in receipt.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            int separator = line.IndexOf(':');
            if (separator >= 0)
                lines.TryAdd(line[..(separator + 1)], line);
        }

        return lines;
    }

    private static string? FindOptionalLine(IReadOnlyDictionary<string, string> lines, string prefix) =>
        lines.TryGetValue(prefix, out string? line) ? line : null;

    private static string FindLine(IReadOnlyDictionary<string, string> lines, string prefix) =>
        FindOptionalLine(lines, prefix) is { Length: > 0 } line
            ? line
            : throw new InvalidDataException($"A Live Dashboard receipt was missing its {prefix} line.");

    private static string NormaliseDashboardReceiptSeparators(string receipt)
    {
        receipt = receipt.Replace(" rows \uFFFD 3 price columns", " rows × 3 price columns", StringComparison.Ordinal);
        receipt = receipt.Replace(" \uFFFD ", " · ", StringComparison.Ordinal);
        receipt = Regex.Replace(receipt, "(?<=\\d)\\uFFFD(?=\\d)", "×");
        receipt = receipt.Replace("\uFFFD · resize/mixed", "× · resize/mixed", StringComparison.Ordinal);
        return receipt.Replace("Paint?draw: p95/max", "Paint→draw: p95/max", StringComparison.Ordinal);
    }

    private static string FindFrameSummary(string receipt)
    {
        receipt = receipt.Replace("\r\n", "\n", StringComparison.Ordinal);
        int frameStart = receipt.IndexOf("Frames: ", StringComparison.Ordinal);
        int buildStart = frameStart < 0 ? -1 : receipt.IndexOf("\nBuild:", frameStart, StringComparison.Ordinal);
        if (frameStart < 0 || buildStart < 0)
            throw new InvalidDataException("A Live Dashboard receipt did not contain its complete frame summary.");
        return receipt[frameStart..buildStart];
    }
}
