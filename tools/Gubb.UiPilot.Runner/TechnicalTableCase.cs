using Gubb.UiPilot;

internal static class TechnicalTableCase
{
    private const double BoundsTolerance = 1;

    internal static async Task RunAsync(GubbTestApp app, string mode, CancellationToken token)
    {
        if (mode == "reference")
        {
            await RunReferenceAsync(app.MainWindow, token);
            return;
        }

        await RunResponsiveTableAsync(app.MainWindow, mode, token);
    }

    private static async Task RunResponsiveTableAsync(GubbTestWindow window, string mode, CancellationToken token)
    {
        GubbTestWindowGeometry wideGeometry = await window.ReadGeometryAsync(token);
        TablePlacement wide = await ReadTablePlacementAsync(window, mode, token);
        RequireFooterMatchesHeaders(wide, mode, "at the starting width");
        RequireFollowingNoteAfterFooter(wide, mode, "at the starting width");

        GubbTestWindowGeometry narrowGeometry = await window.ResizeRightEdgeAsync(470, token);
        if (narrowGeometry.ContentWidth is < 450 or > 500 || narrowGeometry.ContentWidth >= wideGeometry.ContentWidth)
            throw new InvalidDataException($"The {mode} technical table did not reach a narrower live window: {wideGeometry.ContentWidth:0.##} -> {narrowGeometry.ContentWidth:0.##}.");

        TablePlacement narrow = await ReadTablePlacementAsync(window, mode, token);
        RequireFooterMatchesHeaders(narrow, mode, "at 470 logical pixels");
        RequireFollowingNoteAfterFooter(narrow, mode, "at 470 logical pixels");
        if (narrow.Description.Width >= wide.Description.Width - BoundsTolerance ||
            narrow.FollowingNote.Top <= wide.FollowingNote.Top + BoundsTolerance)
        {
            throw new InvalidDataException($"The {mode} technical table did not reflow its later description and move the following paragraph down at the narrow width (description {wide.Description.Width:0.##} -> {narrow.Description.Width:0.##}, note top {wide.FollowingNote.Top:0.##} -> {narrow.FollowingNote.Top:0.##}).");
        }

        GubbTestWindowGeometry restoredGeometry = await window.ResizeRightEdgeAsync(wideGeometry.ContentWidth, token);
        TablePlacement restored = await ReadTablePlacementAsync(window, mode, token);
        RequireFooterMatchesHeaders(restored, mode, "after restoring the starting width");
        RequireFollowingNoteAfterFooter(restored, mode, "after restoring the starting width");
        if (Math.Abs(restored.Description.Width - wide.Description.Width) > BoundsTolerance ||
            Math.Abs(restored.FollowingNote.Top - wide.FollowingNote.Top) > BoundsTolerance ||
            Math.Abs(restoredGeometry.ContentWidth - wideGeometry.ContentWidth) > BoundsTolerance)
        {
            throw new InvalidDataException($"The {mode} technical table did not restore its live layout after widening (description {wide.Description.Width:0.##} -> {narrow.Description.Width:0.##} -> {restored.Description.Width:0.##}, note top {wide.FollowingNote.Top:0.##} -> {narrow.FollowingNote.Top:0.##} -> {restored.FollowingNote.Top:0.##}).");
        }
    }

    private static async Task RunReferenceAsync(GubbTestWindow window, CancellationToken token)
    {
        GubbTestWindowGeometry narrowGeometry = await window.ResizeRightEdgeAsync(470, token);
        if (narrowGeometry.ContentWidth is < 450 or > 500)
            throw new InvalidDataException($"The technical reference pane did not reach its 470-pixel test width ({narrowGeometry.ContentWidth:0.##}).");

        IReadOnlyList<GubbTestInspectionElement> initialTree = await window.InspectAsync(cancellationToken: token);
        GubbTestInspectionElement initialInspect = Find(initialTree, "inspect-action");
        TablePlacement reference = ReadTablePlacement(initialTree, "reference");
        RequireFooterMatchesHeaders(reference, "reference", "at 470 logical pixels");
        RequireFollowingNoteAfterFooter(reference, "reference", "at 470 logical pixels");
        GubbTestBounds initialInspectBounds = RequireBounds(initialInspect, "inspect-action before scrolling");
        GubbTestBounds? initialInspectClip = initialInspect.ClippedBounds;

        bool movedIntoPane = false;
        GubbTestBounds? inspectBounds = null;
        GubbTestBounds? inspectClip = null;
        string lastWheelAnchor = "none";
        for (int attempt = 0; attempt < 24; attempt++)
        {
            GubbTestInspectionElement anchor = FindVisibleWheelAnchor(initialTree);
            lastWheelAnchor = anchor.Id!;
            await window.ById(anchor.Id!).WheelAsync(GubbTestWheelAxis.Vertical, -1, token);

            IReadOnlyList<GubbTestInspectionElement> currentTree = await window.InspectAsync(cancellationToken: token);
            GubbTestInspectionElement currentInspect = Find(currentTree, "inspect-action");
            GubbTestBounds currentBounds = RequireBounds(currentInspect, "inspect-action after scrolling");
            bool displayedPositionChanged = Math.Abs(currentBounds.Top - initialInspectBounds.Top) > BoundsTolerance ||
                currentInspect.ClippedBounds is { } currentClip &&
                (initialInspectClip is null || Math.Abs(currentClip.Top - initialInspectClip.Top) > BoundsTolerance);
            if (displayedPositionChanged &&
                currentInspect.ClippedBounds is { Width: > 0, Height: > 0 })
            {
                movedIntoPane = true;
                inspectBounds = currentBounds;
                inspectClip = currentInspect.ClippedBounds;
                initialTree = currentTree;
                break;
            }

            initialTree = currentTree;
        }

        if (!movedIntoPane || inspectBounds is null || inspectClip is null)
        {
            GubbTestInspectionElement lastInspect = Find(initialTree, "inspect-action");
            GubbTestInspectionElement lastPane = Find(initialTree, "pane");
            throw new InvalidDataException($"Scrolling the reference pane did not move the Inspect button to a different visible position within the pane after 24 guarded wheel actions (last anchor={lastWheelAnchor}, inspect={lastInspect.Bounds}, clip={lastInspect.ClippedBounds}, pane={lastPane.Bounds}).");
        }

        GubbTestBounds paneBounds = RequireBounds(Find(initialTree, "pane"), "reference pane after scrolling");
        if (!Intersects(inspectClip, paneBounds))
            throw new InvalidDataException($"The scrolled Inspect button was outside the reference pane's visible area (button={inspectBounds}; clip={inspectClip}; pane={paneBounds}).");

        GubbTestElement inspectAction = window.ById("inspect-action");
        await inspectAction.ClickAsync(token);
        GubbTestInspectionElement afterClick = Find(await window.InspectAsync("inspect-action", token), "inspect-action");
        if (afterClick.Caption != "Seen 1")
            throw new InvalidDataException($"The guarded click at the scrolled Inspect button position did not update its caption once (observed '{afterClick.Caption ?? "<unavailable>"}').");
    }

    private static async Task<TablePlacement> ReadTablePlacementAsync(GubbTestWindow window, string mode,
        CancellationToken token) => ReadTablePlacement(await window.InspectAsync(cancellationToken: token), mode);

    private static TablePlacement ReadTablePlacement(IReadOnlyList<GubbTestInspectionElement> elements, string mode)
    {
        string footerId = mode == "reference" ? "footer-summary" : "footer-state";
        string firstHeaderId = mode == "reference" ? "head-record" : "head-owner";
        return new TablePlacement(
            RequireBounds(Find(elements, "cell-publish-description"), "publish description"),
            RequireBounds(Find(elements, footerId), footerId),
            RequireBounds(Find(elements, firstHeaderId), firstHeaderId),
            RequireBounds(Find(elements, "head-description"), "description header"),
            RequireBounds(Find(elements, "following-note"), "following note"));
    }

    private static void RequireFooterMatchesHeaders(TablePlacement placement, string mode, string stage)
    {
        double footerRight = placement.Footer.Left + placement.Footer.Width;
        double descriptionHeaderRight = placement.LastHeader.Left + placement.LastHeader.Width;
        if (Math.Abs(placement.Footer.Left - placement.FirstHeader.Left) > BoundsTolerance ||
            Math.Abs(footerRight - descriptionHeaderRight) > BoundsTolerance)
        {
            throw new InvalidDataException($"The {mode} technical table footer did not match its outer header edges {stage} (footer={placement.Footer}; headers={placement.FirstHeader}/{placement.LastHeader}).");
        }
    }

    private static void RequireFollowingNoteAfterFooter(TablePlacement placement, string mode, string stage)
    {
        double footerBottom = placement.Footer.Top + placement.Footer.Height;
        if (placement.FollowingNote.Top < footerBottom - BoundsTolerance)
            throw new InvalidDataException($"The {mode} technical table following paragraph overlapped the footer {stage} (footer={placement.Footer}; note={placement.FollowingNote}).");
    }

    private static GubbTestInspectionElement FindVisibleWheelAnchor(
        IReadOnlyList<GubbTestInspectionElement> elements)
    {
        foreach (string id in new[] { "review-owner", "password-field", "inspect-action" })
        {
            GubbTestInspectionElement? element = elements.SingleOrDefault(candidate => candidate.Id == id);
            if (element is { Visible: true, Enabled: true, ClippedBounds: { Width: > 0, Height: > 0 } })
                return element;
        }

        string placements = string.Join("; ", elements.Where(element =>
                element.Id is "review-owner" or "password-field" or "inspect-action")
            .Select(element => $"{element.Id}: visible={element.Visible}, enabled={element.Enabled}, bounds={element.Bounds}, clip={element.ClippedBounds}"));
        throw new InvalidDataException($"No current visible wheel anchor was available in the reference pane ({placements}).");
    }

    private static GubbTestInspectionElement Find(IReadOnlyList<GubbTestInspectionElement> elements, string id) =>
        elements.Single(element => element.Id == id);

    private static GubbTestBounds RequireBounds(GubbTestInspectionElement element, string description) =>
        element.Bounds is { Width: > 0, Height: > 0 } bounds
            ? bounds
            : throw new InvalidDataException($"The {description} did not expose positive live bounds: {element}.");

    private static bool Intersects(GubbTestBounds first, GubbTestBounds second) =>
        first.Left < second.Left + second.Width && first.Left + first.Width > second.Left &&
        first.Top < second.Top + second.Height && first.Top + first.Height > second.Top;

    private sealed record TablePlacement(GubbTestBounds Description, GubbTestBounds Footer,
        GubbTestBounds FirstHeader, GubbTestBounds LastHeader, GubbTestBounds FollowingNote);
}
