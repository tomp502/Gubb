using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.LiveDashboard;

internal sealed class PriceTable
{
    private const double PriceWidth = 112;
    private const double HeaderHeight = 32;
    private const double ScrollBarGutter = 14;
    private readonly ScrollPanel _scroll = new(240);
    private readonly UiElement _content = new() { Tag = "div" };
    private readonly UiElement _bodySlot = new() { Tag = "div" };
    private readonly List<PriceRow> _rows = [];
    internal UiElement Root { get; } = new();
    internal UiElement BodySlot => _bodySlot;

    internal PriceTable()
    {
        Root.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        Root.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        Root.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        var header = Row();
        header.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        header.LocalStyle.Set(LayoutProperties.PaddingRight, ScrollBarGutter);
        AddSymbolCell(header, "Symbol");
        AddPriceCell(header, "Price 1");
        AddPriceCell(header, "Price 2");
        AddPriceCell(header, "Price 3");
        Root.AddChild(header);
        _scroll.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        _scroll.VerticalScrollBar.IsTabStop = false;
        _scroll.Content.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        _bodySlot.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _bodySlot.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        _bodySlot.LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
        _bodySlot.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(0));
        _bodySlot.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        _content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _content.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        _scroll.Content.AddChild(_content);
        _bodySlot.AddChild(_scroll);
        Root.AddChild(_bodySlot);
    }

    internal void SetViewportHeight(double? contentHeight)
    {
        if (contentHeight is not { } value || !double.IsFinite(value)) return;
        double viewportHeight = Math.Max(1, value);
        if (_scroll.ViewportHeight != viewportHeight) _scroll.ViewportHeight = viewportHeight;
    }

    internal void SetRows(IReadOnlyList<IReadOnlyList<string>> rows)
    {
        foreach (PriceRow row in _rows) row.Container.Dispose();
        _rows.Clear();
        foreach (IReadOnlyList<string> row in rows)
        {
            bool isFirstRow = _rows.Count == 0;
            var item = new PriceRow(row[0], row[1], row[2], row[3], isFirstRow);
            _rows.Add(item);
            _content.AddChild(item.Container);
        }
        _scroll.Viewport.ScrollTo(0);
    }

    internal void SetPrice(int row, int column, string text) => _rows[row].Prices[column].Text = text;
    internal void SetPriceFlash(int row, int column, RgbaColor? tint) =>
        _rows[row].Prices[column].LocalStyle.Set(StyleProperties.BackgroundColor, tint);

    private static UiElement Row()
    {
        var row = new UiElement { Tag = "div" };
        row.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        row.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        row.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(32));
        row.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        row.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        return row;
    }

    private static void AddSymbolCell(UiElement row, string text)
    {
        var label = new Label { Text = text };
        label.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        label.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        label.LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
        label.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(0));
        label.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
        label.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(HeaderHeight));
        label.IsTabStop = false;
        row.AddChild(label);
    }

    private static Label AddPriceCell(UiElement row, string text, string? id = null)
    {
        var cell = new UiElement { Tag = "div" };
        cell.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        cell.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        cell.LocalStyle.Set(LayoutProperties.AlignItems, FlexAlignItems.Center);
        cell.LocalStyle.Set(LayoutProperties.JustifyContent, FlexJustifyContent.FlexEnd);
        cell.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(PriceWidth));
        cell.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
        cell.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(HeaderHeight));
        var label = new Label { Text = text };
        if (id is not null)
            label.Id = id;
        label.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        label.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(HeaderHeight));
        label.LocalStyle.Set(LayoutProperties.PaddingLeft, 4d);
        label.LocalStyle.Set(LayoutProperties.PaddingRight, 4d);
        label.LocalStyle.Set(StyleProperties.TextAlign, TextAlignment.Right);
        label.IsTabStop = false;
        cell.AddChild(label);
        row.AddChild(cell);
        return label;
    }

    private sealed class PriceRow
    {
        internal UiElement Container { get; } = Row();
        internal Label[] Prices { get; }
        internal PriceRow(string symbol, string price1, string price2, string price3, bool isFirstRow)
        {
            AddSymbolCell(Container, symbol);
            Prices =
            [
                AddPriceCell(Container, price1, isFirstRow ? "dashboard-first-price" : null),
                AddPriceCell(Container, price2),
                AddPriceCell(Container, price3)
            ];
        }
    }
}
