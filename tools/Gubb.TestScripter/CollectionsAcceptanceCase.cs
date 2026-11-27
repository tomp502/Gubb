using Gubb.Testing;

internal static class CollectionsAcceptanceCase
{
    internal static async Task RunAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        Console.WriteLine("INFO This Win32 acceptance case does not exercise ListView divider dragging.");

        await StepAsync("TreeView append/order/expansion/selection", async () =>
        {
            GubbTestElement tree = window.ById("acceptance-tree");
            await window.ById("append-tree-child").ClickAsync(token);
            await window.ById("tree-readout").ExpectTextAsync("Tree order: Child A, Child B; expanded: True", token);
            await window.ById("tree-child-a").ClickAsync(token);
            await window.PressAsync(GubbTestKey.Down, token);
            await window.ById("tree-child-b").ExpectFocusedAsync(token);
            await window.ById("tree-readout").ExpectTextAsync("Tree selected: Child B", token);
        });

        await StepAsync("StatusBar changed/equal/clear/reuse", async () =>
        {
            GubbTestElement status = window.ById("status-readout");
            await window.ById("status-panel-0").ExpectTextAsync("Ready", token);
            await window.ById("status-panel-1").ExpectTextAsync("Line 1", token);
            await window.ById("status-panel-2").ExpectTextAsync("Three-panel stretch", token);
            await window.ById("change-status").ClickAsync(token);
            await window.ById("status-panel-0").ExpectTextAsync("Saved", token);
            await window.ById("status-panel-1").ExpectTextAsync("Line 2", token);
            await window.ById("status-panel-2").ExpectTextAsync("Updated", token);
            await window.ById("change-status").ClickAsync(token);
            await window.ById("status-panel-0").ExpectTextAsync("Saved", token);
            await window.ById("status-panel-1").ExpectTextAsync("Line 2", token);
            await window.ById("status-panel-2").ExpectTextAsync("Updated", token);
            await window.ById("clear-status").ClickAsync(token);
            await window.ById("status-panel-0").ExpectTextAsync("", token);
            await window.ById("status-panel-1").ExpectTextAsync("", token);
            await window.ById("status-panel-2").ExpectTextAsync("", token);
            await window.ById("reuse-status").ClickAsync(token);
            await status.ExpectTextAsync("Status: Ready | Line 1 | Three-panel stretch", token);
            await window.ById("status-panel-0").ExpectTextAsync("Ready", token);
        });

        await StepAsync("authored ListBox initial selection", async () =>
        {
            await window.ById("listbox-readout").ExpectTextAsync("ListBox selected: Entry 01", token);
            await RequireVisibleRowAsync(window, "acceptance-listbox-row-01", token);
        });

        await StepAsync("ListBox native navigation/reveal/append", async () =>
        {
            await window.ById("acceptance-listbox-row-01").ClickAsync(token);
            for (int i = 0; i < 20; i++) await window.PressAsync(GubbTestKey.Down, token);
            await window.ById("listbox-readout").ExpectTextAsync("ListBox selected: Entry 18", token);
            await RequireVisibleRowAsync(window, "acceptance-listbox-row-18", token);
            await window.ById("append-listbox-item").ClickAsync(token);
            await window.ById("listbox-readout").ExpectTextAsync("ListBox appended once: 19 rows", token);
        });

        await StepAsync("ListBox selected rename", async () =>
        {
            await window.ById("rename-listbox-item").ClickAsync(token);
            await window.ById("listbox-readout").ExpectTextAsync("ListBox renamed: Selected row renamed", token);
            await RequireVisibleRowAsync(window, "acceptance-listbox-row-18", token);
        });

        await StepAsync("ListView native selection/reveal and cell edit", async () =>
        {
            await window.ById("acceptance-listview-row-01").ClickAsync(token);
            for (int i = 0; i < 17; i++) await window.PressAsync(GubbTestKey.Down, token);
            await window.ById("listview-readout").ExpectTextAsync("ListView selected: Row 18", token);
            await RequireVisibleRowAsync(window, "acceptance-listview-row-18", token);
            await window.ById("acceptance-listview-row-18").ExpectFocusedAsync(token);
            await window.ById("rename-listview-item").ClickAsync(token);
            await window.ById("listview-readout").ExpectTextAsync("ListView renamed: Selected row renamed", token);
            await RequireVisibleRowAsync(window, "acceptance-listview-row-18", token);
        });

        static async Task StepAsync(string label, Func<Task> body)
        {
            try
            {
                await body();
                Console.WriteLine($"PASS {label}");
            }
            catch (Exception error)
            {
                throw new InvalidOperationException($"{label} failed: {error.Message}", error);
            }
        }

        static async Task RequireVisibleRowAsync(GubbTestWindow window, string id, CancellationToken token)
        {
            GubbTestElementObservation observed = await window.ById(id).ObserveForCaseAsync(token);
            if (!observed.Visible || observed.Left is null || observed.Top is null ||
                observed.Width is not > 0 || observed.Height is not > 0)
                throw new InvalidOperationException($"Expected row '{id}' to have visible non-empty live bounds; observed {observed}.");
        }
    }
}
