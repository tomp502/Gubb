using Gubb.UiPilot;

internal static class DragScrollCase
{
    private const string AssignedValue = "Assigned value: First value";

    internal static async Task RunAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestElement assignedValue = window.ById("html-form-assigned-value");
        await assignedValue.ExpectTextAsync("Assigned value: (nothing yet)", token);
        GubbTestControlState initial = await assignedValue.ReadStateAsync(token);
        if (initial.Status != GubbTestControlStateStatus.Present || initial.Kind != "Label" ||
            initial.Visible != true || initial.Bounds is not { Width: > 0, Height: > 0 } ||
            initial.ClipBounds is not { Width: > 0, Height: > 0 })
            throw new InvalidOperationException($"The initial HTML form drop destination is not visible: {initial}.");

        await window.DragToScrollEdgeAndBackAsync("html-form-drag-source", "html-form-drag-viewport",
            "html-form-assigned-value", token);

        await assignedValue.ExpectTextAsync(AssignedValue, token);
        GubbTestControlState released = await assignedValue.ReadStateAsync(token);
        if (released.Status != GubbTestControlStateStatus.Present || released.Kind != "Label" ||
            released.Visible != true || released.ClipBounds is not { Width: > 0, Height: > 0 } ||
            released.Bounds is not { } releasedBounds || initial.Bounds is not { } initialBounds ||
            Math.Abs(releasedBounds.Left - initialBounds.Left) > 1 ||
            Math.Abs(releasedBounds.Top - initialBounds.Top) > 2)
            throw new InvalidOperationException("The assigned HTML form destination did not remain restored after the single drag release.");
    }
}
