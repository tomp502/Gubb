using Gubb.Testing;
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
