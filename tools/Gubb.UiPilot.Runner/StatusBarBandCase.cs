using Gubb.UiPilot;

internal static class StatusBarBandCase
{
    private static readonly string[] Edges = ["left", "top", "right", "bottom"];
    private const double MinimumUsableContentWidth = 900;

    internal static async Task RunAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestElement edge = window.ById("status-band-edge");
        GubbTestElement source = window.ById("status-band-source");
        GubbTestElement toggle = window.ById("status-band-toggle");
        GubbTestElement update = window.ById("status-band-update");
        GubbTestElement readout = window.ById("status-band-readout");

        await readout.ExpectTextAsync("The window owns the attached band placement.", token);
        bool updated = false;
        foreach (string selectedEdge in Edges)
        {
            await edge.ClickAsync(token);
            await readout.ExpectTextAsync($"C# status bar is at the {selectedEdge}, attached.", token);

            updated = !updated;
            await update.ClickAsync(token);
            await update.ExpectFocusedAsync(token);
            await readout.ExpectTextAsync(PanelReadout("C#", updated), token);

            await source.ClickAsync(token);
            await readout.ExpectTextAsync("Using compiled StatusBar, attached.", token);
            updated = !updated;
            await update.ClickAsync(token);
            await readout.ExpectTextAsync(PanelReadout("Compiled", updated), token);

            await source.ClickAsync(token);
            await readout.ExpectTextAsync("Using C# StatusBar, attached.", token);
        }

        await toggle.ClickAsync(token);
        await readout.ExpectTextAsync("The status bar is detached, and the caller still owns it.", token);
        await edge.ClickAsync(token);
        await readout.ExpectTextAsync("C# status bar is at the left, detached.", token);
        await toggle.ClickAsync(token);
        await readout.ExpectTextAsync("C# status bar restored.", token);
    }

    internal static async Task RunLifecycleAsync(GubbTestApp app, CancellationToken token)
    {
        await RunAsync(app, token);
        GubbTestWindow window = app.MainWindow;
        GubbTestElement readout = window.ById("status-band-readout");
        GubbTestElement update = window.ById("status-band-update");
        GubbTestWindowGeometry beforeResize = await window.ReadGeometryAsync(token);
        GubbTestControlState readoutBefore = await readout.ReadStateAsync(token);
        GubbTestControlState updateBefore = await update.ReadStateAsync(token);
        // The opted-in headroom fixture starts at 1180 units. ContentWidth already excludes
        // the side-band inset, so preserve the 900-unit content minimum directly.
        double targetWidth = beforeResize.ContentWidth - 64;
        double shrink = beforeResize.ContentWidth - targetWidth;
        if (targetWidth >= beforeResize.ContentWidth || shrink <= 0 || shrink > 160 ||
            targetWidth < MinimumUsableContentWidth)
            throw new InvalidDataException("The status-band resize proof requires --resize-proof-headroom to retain 900 usable content units after a genuine shrink.");
        GubbTestWindowGeometry afterResize = await window.ResizeRightEdgeAsync(targetWidth, token);
        if (afterResize.Handle != beforeResize.Handle || afterResize.ProcessId != beforeResize.ProcessId ||
            afterResize.Id != beforeResize.Id || afterResize.ContentWidth >= beforeResize.ContentWidth ||
            afterResize.ContentHeight != beforeResize.ContentHeight || afterResize.PixelHeight != beforeResize.PixelHeight ||
            afterResize.Revision <= beforeResize.Revision || afterResize.ContentWidth < MinimumUsableContentWidth)
            throw new InvalidDataException("The native right-edge resize did not commit a narrower projection for the same window and height.");

        GubbTestControlState readoutAfter = await readout.ReadStateAsync(token);
        GubbTestControlState updateAfter = await update.ReadStateAsync(token);
        if (readoutBefore is not { Status: GubbTestControlStateStatus.Present, Kind: "Label", Bounds: { } readoutBoundsBefore,
                ClipBounds: { } readoutClipBefore } ||
            readoutAfter is not { Status: GubbTestControlStateStatus.Present, Kind: "Label", Bounds: { } readoutBoundsAfter,
                ClipBounds: { } readoutClipAfter } ||
            readoutAfter.Identity != readoutBefore.Identity || readoutAfter.Attachment != readoutBefore.Attachment ||
            readoutBoundsAfter.Height != readoutBoundsBefore.Height ||
            readoutBoundsAfter.Left + readoutBoundsAfter.Width > afterResize.ContentWidth ||
            readoutClipAfter != readoutBoundsAfter || readoutClipBefore != readoutBoundsBefore ||
            updateBefore is not { Status: GubbTestControlStateStatus.Present, Kind: "Button", Bounds: { } updateBoundsBefore,
                ClipBounds: { } updateClipBefore } ||
            updateAfter is not { Status: GubbTestControlStateStatus.Present, Kind: "Button", Bounds: { } updateBoundsAfter,
                ClipBounds: { } updateClipAfter } ||
            updateAfter.Identity != updateBefore.Identity || updateAfter.Attachment != updateBefore.Attachment ||
            updateBoundsAfter.Height != updateBoundsBefore.Height ||
            updateBoundsAfter.Left + updateBoundsAfter.Width > afterResize.ContentWidth ||
            updateClipAfter != updateBoundsAfter || updateClipBefore != updateBoundsBefore)
            throw new InvalidDataException("The status-band fixture's committed content geometry did not remain fully clipped within the narrower window.");
        await readout.ExpectTextAsync("C# status bar restored.", token);
        await window.CloseAsync(token);
    }

    private static string PanelReadout(string source, bool updated) =>
        $"{source} panel: {(updated ? "Saved · Line 4, Column 12" : "Ready · Line 1, Column 1")}";
}
