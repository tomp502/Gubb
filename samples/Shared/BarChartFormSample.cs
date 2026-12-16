using Gubb.Controls;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Playground;

internal sealed class BarChartFormSample : IDisposable
{
    private static readonly BarChartBar[] FirstBars =
    [
        new("None", 0), new("North", 35), new("East", 68), new("Full", 100)
    ];
    private static readonly BarChartBar[] SecondBars =
    [
        new("Zero", 0), new("West", 52), new("South", 83), new("Max", 100)
    ];

    private readonly UiRoot _root = new();
    private readonly BarChart _chart = new(100);
    private readonly Button _replaceData = new("Replace data");
    private readonly Button _resizeChart = new("Narrow chart");
    private bool _showFirstBars = true;
    private bool _wideChart = true;

    internal UiRoot Root => _root;

    internal BarChartFormSample()
    {
        var heading = new Label { Text = "Bar chart (maximum 100)", FontSize = 24 };
        var actions = new UiElement();

        _root.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        _root.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        _root.LocalStyle.Set(LayoutProperties.Gap, 10d);
        _root.LocalStyle.Set(LayoutProperties.PaddingTop, 16d);
        _root.LocalStyle.Set(LayoutProperties.PaddingRight, 16d);
        _root.LocalStyle.Set(LayoutProperties.PaddingBottom, 16d);
        _root.LocalStyle.Set(LayoutProperties.PaddingLeft, 16d);
        _root.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(560));
        _root.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));

        SetFixedHeight(heading, 34);
        _chart.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(440));
        _chart.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(280));
        _chart.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(280));
        _chart.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
        _chart.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        _chart.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        _chart.SetBars(FirstBars);

        actions.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        actions.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        actions.LocalStyle.Set(LayoutProperties.Gap, 8d);
        actions.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        actions.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(40));
        actions.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(40));
        actions.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        SetFixedHeight(_replaceData, 38);
        SetFixedHeight(_resizeChart, 38);
        _replaceData.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(160));
        _resizeChart.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(160));

        _replaceData.Click += (_, _) =>
        {
            _showFirstBars = !_showFirstBars;
            _chart.SetBars(_showFirstBars ? FirstBars : SecondBars);
            _replaceData.Caption = _showFirstBars ? "Replace data" : "Restore data";
        };
        _resizeChart.Click += (_, _) =>
        {
            _wideChart = !_wideChart;
            double width = _wideChart ? 440 : 320;
            double height = _wideChart ? 280 : 220;
            _chart.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width));
            _chart.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height));
            _chart.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(height));
            _resizeChart.Caption = _wideChart ? "Narrow chart" : "Widen chart";
        };

        actions.AddChild(_replaceData);
        actions.AddChild(_resizeChart);
        _root.AddChild(heading);
        _root.AddChild(_chart);
        _root.AddChild(actions);
    }

    private static void SetFixedHeight(UiElement element, double height)
    {
        element.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        element.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height));
        element.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(height));
        element.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(height));
        element.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
    }

    public void Dispose() => _root.Dispose();
}
