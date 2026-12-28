using Gubb.UiPilot;

internal static class FileBrowserLayoutCase
{
    private const string TargetFileName = "sample 25.type14";
    private const double GeometryTolerance = 1.5;

    internal static async Task RunAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        await window.ById("file-browser-status").ExpectTextAsync("Browser status: 81 entries.", token);

        GubbTestElement splitElement = window.ById("file-browser-split");
        GubbTestSplitContainerState beforeSplit = await splitElement.ReadSplitContainerStateAsync(token);
        RequireSplit(beforeSplit, "before resizing");

        FileBrowserGeometry before = await ReadGeometryAsync(window, token);
        RequireLayout(before, "before resizing");

        double targetFirstSize = Math.Max(beforeSplit.MinimumFirstSize + 20, beforeSplit.FirstSize - 96);
        if (targetFirstSize >= beforeSplit.FirstSize)
            throw new InvalidDataException("The FileBrowser SplitContainer has no admitted divider range for the focused resize.");

        GubbTestSplitContainerState afterSplit = await splitElement.ResizeSplitContainerDividerToAsync(targetFirstSize, token);
        RequireSplit(afterSplit, "after resizing");
        if (Math.Abs(afterSplit.FirstSize - targetFirstSize) > GeometryTolerance ||
            afterSplit.SecondSize <= beforeSplit.SecondSize ||
            afterSplit.DividerIdentity != beforeSplit.DividerIdentity ||
            afterSplit.FirstPaneIdentity != beforeSplit.FirstPaneIdentity ||
            afterSplit.SecondPaneIdentity != beforeSplit.SecondPaneIdentity)
            throw new InvalidDataException("The FileBrowser divider did not retain its panes at the requested first-pane size.");

        FileBrowserGeometry after = await ReadGeometryAsync(window, token);
        RequireLayout(after, "after resizing");
        GubbTestBounds beforeBrowser = before.Browser.Bounds!;
        GubbTestBounds beforeList = before.List.Bounds!;
        GubbTestBounds beforeScrollBar = before.ScrollBar.Bounds!;
        GubbTestBounds afterBrowser = after.Browser.Bounds!;
        GubbTestBounds afterList = after.List.Bounds!;
        GubbTestBounds afterScrollBar = after.ScrollBar.Bounds!;
        if (afterBrowser.Width >= beforeBrowser.Width - GeometryTolerance ||
            afterList.Width >= beforeList.Width - GeometryTolerance ||
            Math.Abs(afterScrollBar.Width - beforeScrollBar.Width) > GeometryTolerance)
            throw new InvalidDataException("The FileBrowser content width did not shrink around a stable-width vertical scrollbar.");
        if (Math.Abs((beforeList.Width - afterList.Width) -
            (beforeBrowser.Width - afterBrowser.Width)) > GeometryTolerance * 2)
            throw new InvalidDataException("The FileBrowser ListBox did not receive the resized pane width after accounting for its unchanged scrollbar.");

        IReadOnlyList<GubbTestInspectionElement> rows = await window.InspectAsync("file-browser-list", token);
        GubbTestInspectionElement targetRow = FindRow(rows, TargetFileName);
        if (HasVisibleArea(targetRow))
            throw new InvalidDataException($"The FileBrowser fixture did not place '{TargetFileName}' below its initial viewport.");

        for (int attempt = 0; attempt < 24; attempt++)
        {
            Dictionary<string, double> visibleBefore = VisibleRowPositions(rows);
            await window.ById("file-browser-scrollbar").WheelAsync(GubbTestWheelAxis.Vertical, -8, token);
            rows = await window.InspectAsync("file-browser-list", token);

            Dictionary<string, double> visibleAfter = VisibleRowPositions(rows);
            if (!RowsMoved(visibleBefore, visibleAfter))
                throw new InvalidDataException("Wheel input over the FileBrowser scrollbar did not move the file rows towards the requested entry.");

            GubbTestInspectionElement target = FindRow(rows, TargetFileName);
            if (HasVisibleArea(target))
            {
                await window.Target(target).ClickAsync(token);
                GubbTestControlState selected = await window.ById("file-browser-selected-path").ReadStateAsync(token);
                if (selected.CaptionStatus != GubbTestCaptionStatus.Exact ||
                    selected.Caption is null || !selected.Caption.EndsWith(TargetFileName, StringComparison.Ordinal))
                    throw new InvalidDataException($"Selecting '{TargetFileName}' did not update the live application result; observed '{selected.Caption}'.");
                return;
            }
        }

        throw new InvalidDataException($"Scrolling the FileBrowser did not reveal '{TargetFileName}' as an admitted visible row.");
    }

    private static async Task<FileBrowserGeometry> ReadGeometryAsync(GubbTestWindow window, CancellationToken token)
    {
        IReadOnlyList<GubbTestInspectionElement> elements = await window.InspectAsync("file-browser-browser", token);
        return new FileBrowserGeometry(
            Find(elements, "file-browser-browser", "UiFileBrowser"),
            Find(elements, "file-browser-list", "ListBox"),
            Find(elements, "file-browser-scrollbar", "ScrollBar"));
    }

    private static GubbTestInspectionElement Find(IEnumerable<GubbTestInspectionElement> elements,
        string id, string kind)
    {
        GubbTestInspectionElement[] matches = elements.Where(element => element.Id == id).ToArray();
        if (matches.Length != 1 || matches[0].Kind != kind)
            throw new InvalidDataException($"Expected one live {kind} with ID '{id}', found {matches.Length}.");
        return matches[0];
    }

    private static void RequireSplit(GubbTestSplitContainerState state, string stage)
    {
        if (state.Orientation != "left-right" || state.FirstSize <= 0 || state.SecondSize <= 0 ||
            state.DividerAttachment <= 0 || state.FirstPaneAttachment <= 0 || state.SecondPaneAttachment <= 0 ||
            state.CaptureActive || state.DividerClipBounds.Width <= 0 || state.DividerClipBounds.Height <= 0)
            throw new InvalidDataException($"The FileBrowser SplitContainer did not expose committed panes and an idle clipped divider {stage}.");
    }

    private static void RequireLayout(FileBrowserGeometry geometry, string stage)
    {
        GubbTestBounds browser = RequireBounds(geometry.Browser, "browser", stage);
        GubbTestBounds list = RequireBounds(geometry.List, "content", stage);
        GubbTestBounds scrollBar = RequireBounds(geometry.ScrollBar, "scrollbar", stage);

        if (!geometry.Browser.Visible || !geometry.List.Visible || !geometry.ScrollBar.Visible ||
            Math.Abs(list.Top - scrollBar.Top) > GeometryTolerance ||
            Math.Abs(list.Height - scrollBar.Height) > GeometryTolerance ||
            Math.Abs(list.Left + list.Width - scrollBar.Left) > GeometryTolerance ||
            scrollBar.Left + scrollBar.Width > browser.Left + browser.Width + GeometryTolerance ||
            !Contains(geometry.Browser.ClippedBounds!, geometry.List.ClippedBounds!) ||
            !Contains(geometry.Browser.ClippedBounds!, geometry.ScrollBar.ClippedBounds!))
            throw new InvalidDataException($"The FileBrowser content and scrollbar widths or clipped bounds do not match the current browser pane {stage}.");
    }

    private static GubbTestBounds RequireBounds(GubbTestInspectionElement element, string description, string stage)
    {
        if (!element.Visible || element.Bounds is not { Width: > 0, Height: > 0 } bounds ||
            element.ClippedBounds is not { Width: > 0, Height: > 0 } clipped)
            throw new InvalidDataException($"The FileBrowser {description} has no positive visible and clipped bounds {stage}.");
        if (Math.Abs(bounds.Width - clipped.Width) > GeometryTolerance ||
            Math.Abs(bounds.Height - clipped.Height) > GeometryTolerance)
            throw new InvalidDataException($"The FileBrowser {description} is clipped within its visible pane {stage}.");
        return bounds;
    }

    private static bool Contains(GubbTestBounds outer, GubbTestBounds inner) =>
        inner.Left >= outer.Left - GeometryTolerance && inner.Top >= outer.Top - GeometryTolerance &&
        inner.Left + inner.Width <= outer.Left + outer.Width + GeometryTolerance &&
        inner.Top + inner.Height <= outer.Top + outer.Height + GeometryTolerance;

    private static bool HasVisibleArea(GubbTestInspectionElement element) =>
        element.ClippedBounds is { Width: > 0, Height: > 0 };

    private static Dictionary<string, double> VisibleRowPositions(IEnumerable<GubbTestInspectionElement> elements) =>
        elements.Where(element => element.Kind == "Button" && element.Caption?.StartsWith("sample ", StringComparison.Ordinal) == true &&
                HasVisibleArea(element) && element.Bounds is not null)
            .ToDictionary(element => element.Caption!, element => element.Bounds!.Top, StringComparer.Ordinal);

    private static bool RowsMoved(IReadOnlyDictionary<string, double> before, IReadOnlyDictionary<string, double> after) =>
        before.Count != after.Count || before.Any(pair =>
            !after.TryGetValue(pair.Key, out double top) || Math.Abs(top - pair.Value) > 0.1);

    private static GubbTestInspectionElement FindRow(IEnumerable<GubbTestInspectionElement> elements, string caption) =>
        elements.Single(element => element.Kind == "Button" && element.Caption == caption);

    private sealed record FileBrowserGeometry(GubbTestInspectionElement Browser,
        GubbTestInspectionElement List, GubbTestInspectionElement ScrollBar);
}
