using Gubb.UiPilot;
using System.Globalization;

internal static class ListViewResizeCase
{
    internal static async Task RunAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestElement listView = window.ById("listview");
        GubbTestElement readWidths = window.ById("listview-read-widths");
        GubbTestElement widths = window.ById("listview-column-widths");
        GubbTestElement sort = window.ById("listview-sort-order");
        GubbTestElement selection = window.ById("list-view-selection");

        await window.ById("list-view-select-batch").ClickAsync(token);
        await selection.ExpectTextAsync("Selected (10): Alpine, Beta, Delta, …", token);
        await widths.ExpectTextAsync("Column widths: not read yet", token);
        await ClickReadWidthsAsync(readWidths, widths, "Column widths: 270, 220", token);
        GubbTestListViewResizeResult resized = await listView.ResizeListViewFirstColumnToAsync(300, token);
        Require(double.IsFinite(resized.Scale) && resized.Scale > 0 && resized.FirstColumnWidth > 270 &&
            Math.Abs(resized.FirstColumnWidth - 300) <= 1 / resized.Scale,
            $"The first-column drag produced {resized.FirstColumnWidth} logical pixels at scale {resized.Scale}, outside one physical pixel of 300.");
        Require(resized.NeighbourColumnWidth == 220, $"The neighbour column changed to {resized.NeighbourColumnWidth}.");
        string expectedWidths = string.Create(CultureInfo.InvariantCulture,
            $"Column widths: {resized.FirstColumnWidth:G}, {resized.NeighbourColumnWidth:G}");
        await ClickReadWidthsAsync(readWidths, widths, expectedWidths, token);
        await sort.ExpectTextAsync("Click a column heading to sort", token);

        await window.ById("list-view-use-selected").ClickAsync(token);
        await window.ById("list-view-used").ExpectTextAsync("Used selected (10): Alpine, Beta, Delta, …", token);
        await window.ById("list-view-remove-selected").ClickAsync(token);
        await selection.ExpectTextAsync("Selected (0): none", token);
        await window.ById("list-view-use-selected").ClickAsync(token);
        await window.ById("list-view-used").ExpectTextAsync("Used selected (0): none", token);
    }

    private static async Task ClickReadWidthsAsync(GubbTestElement button, GubbTestElement label,
        string expected, CancellationToken token)
    {
        GubbTestControlState state = await button.ReadStateAsync(token);
        Require(state is { Status: GubbTestControlStateStatus.Present, Kind: "Button", Enabled: true, Visible: true },
            "The ListView width action is not a present, enabled button.");
        await button.ClickAsync(token);
        await label.ExpectTextAsync(expected, token);
    }

    private static void Require(bool condition, string detail)
    {
        if (!condition) throw new InvalidOperationException(detail);
    }
}
