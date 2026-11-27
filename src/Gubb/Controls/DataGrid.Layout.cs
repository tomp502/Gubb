using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

public sealed partial class DataGrid
{
    private double _allocatedHeight;
    private double _rowsViewportHeight;
    private ScrollViewport _horizontalViewport = null!;
    private ScrollViewport _rowsViewport = null!;
    private UiElement _scrollContent = null!;
    private UiElement _viewportFrame = null!;
    private UiElement _horizontalViewportFrame = null!;
    private UiElement _verticalColumn = null!;
    private UiElement _headerGutter = null!;
    private UiElement _horizontalBarFrame = null!;
    private UiElement _horizontalBarGutter = null!;
    private ScrollBar _horizontalScrollBar = null!;
    private ScrollBar _verticalScrollBar = null!;
    private UiElement _header = null!;

    private readonly record struct DataGridLayoutMetrics(double RowHeight, double HeaderHeight,
        double ScrollBarThickness, double BaselineRowsViewportHeight, double DefaultAllocatedHeight)
    {
        internal static DataGridLayoutMetrics Capture()
        {
            double rowHeight = PositivePixels(FrameworkStyleDefaults.DataGridRowHeight.Value.Value, "row height");
            double headerHeight = PositivePixels(FrameworkStyleDefaults.DataGridHeaderHeight.Value.Value, "header height");
            double scrollBarThickness = PositivePixels(FrameworkStyleDefaults.DataGridScrollBarThickness.Value.Value, "scrollbar thickness");
            double rowsViewportHeight = PositivePixels(FrameworkStyleDefaults.DataGridBaselineRowsViewportHeight.Value.Value,
                "baseline rows viewport height");
            double allocatedHeight = headerHeight + rowsViewportHeight + scrollBarThickness;
            if (!double.IsFinite(allocatedHeight) || allocatedHeight <= headerHeight || allocatedHeight <= rowsViewportHeight)
                throw new InvalidDataException("The compiled DataGrid baseline dimensions do not form a finite positive allocation.");
            return new(rowHeight, headerHeight, scrollBarThickness, rowsViewportHeight, allocatedHeight);
        }

        private static double PositivePixels(LayoutLength value, string name)
        {
            if (value.Kind != LayoutLengthKind.Pixels || !double.IsFinite(value.Value) || value.Value <= 0)
                throw new InvalidDataException($"The compiled DataGrid {name} must be a positive pixel value.");
            return value.Value;
        }
    }

    private void InitialiseLayoutParts()
    {
        _allocatedHeight = _metrics.DefaultAllocatedHeight;
        _rowsViewportHeight = _metrics.BaselineRowsViewportHeight;
        _horizontalViewport = new ScrollViewport();
        _rowsViewport = new ScrollViewport();
        _scrollContent = new UiElement { Tag = "div" };
        _viewportFrame = new UiElement { Tag = "div" };
        _horizontalViewportFrame = new UiElement { Tag = "div" };
        _verticalColumn = new UiElement { Tag = "div" };
        _headerGutter = new UiElement { Tag = "div" };
        _horizontalBarFrame = new UiElement { Tag = "div" };
        _horizontalBarGutter = new UiElement { Tag = "div" };
    }

    internal bool OwnsScrollInputPart(UiElement element) =>
        ReferenceEquals(element, _horizontalViewport) || ReferenceEquals(element, _rowsViewport) ||
        ReferenceEquals(element, _horizontalScrollBar) || ReferenceEquals(element, _verticalScrollBar);

    private void InitialiseLayout(UiElement header, UiElement rows)
    {
        _header = header;
        _horizontalScrollBar = new ScrollBar(_horizontalViewport, ScrollBarOrientation.Horizontal) { IsTabStop = false };
        _verticalScrollBar = new ScrollBar(_rowsViewport) { IsTabStop = false };

        _horizontalViewport.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _horizontalViewport.LocalStyle.Set(LayoutProperties.OverflowX, OverflowMode.Auto);
        _horizontalViewport.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);

        _scrollContent.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _scrollContent.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(_contentWidth));
        _scrollContent.Add(_header);

        _rowsViewport.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _rowsViewport.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(_metrics.BaselineRowsViewportHeight));
        _rowsViewport.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        _rowsViewport.Add(rows);
        _scrollContent.Add(_rowsViewport);

        _verticalScrollBar.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(_metrics.ScrollBarThickness));
        _verticalScrollBar.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(_metrics.ScrollBarThickness));
        _verticalScrollBar.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        _verticalScrollBar.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(_metrics.BaselineRowsViewportHeight));
        _verticalScrollBar.LocalStyle.Set(LayoutProperties.FlexShrink, 0);

        _verticalColumn.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        _verticalColumn.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        _verticalColumn.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(_metrics.ScrollBarThickness));
        _verticalColumn.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(_metrics.ScrollBarThickness));
        _verticalColumn.LocalStyle.Set(LayoutProperties.FlexShrink, 0);
        _headerGutter.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(_metrics.HeaderHeight));
        _headerGutter.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        _verticalColumn.Add(_headerGutter);
        _verticalColumn.Add(_verticalScrollBar);

        _viewportFrame.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        _viewportFrame.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        _viewportFrame.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
        _horizontalViewportFrame.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _horizontalViewportFrame.LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
        _horizontalViewportFrame.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(0));
        _horizontalViewportFrame.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
        _horizontalViewportFrame.Add(_horizontalViewport);
        _viewportFrame.Add(_horizontalViewportFrame);
        _viewportFrame.Add(_verticalColumn);
        _horizontalViewport.Add(_scrollContent);

        _horizontalBarFrame.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        _horizontalBarFrame.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        _horizontalBarFrame.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
        _horizontalScrollBar.LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
        _horizontalScrollBar.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(0));
        _horizontalScrollBar.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
        _horizontalScrollBar.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _horizontalScrollBar.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(_metrics.ScrollBarThickness));
        _horizontalScrollBar.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        _horizontalBarGutter.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(_metrics.ScrollBarThickness));
        _horizontalBarGutter.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(_metrics.ScrollBarThickness));
        _horizontalBarGutter.LocalStyle.Set(LayoutProperties.FlexShrink, 0);
        _horizontalBarFrame.Add(_horizontalScrollBar);
        _horizontalBarFrame.Add(_horizontalBarGutter);

        Add(_viewportFrame);
        Add(_horizontalBarFrame);
        SetAllocatedHeight(_metrics.DefaultAllocatedHeight);
    }

    /// <summary>Sets the grid's total allocated height in logical pixels. The header and horizontal scrollbar are included.</summary>
    /// <remarks>The remaining height is assigned to the vertically scrolling rows area. The compiled default allocation preserves the baseline header and rows viewport.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The height is negative or not finite.</exception>
    public void SetAllocatedHeight(double height)
    {
        VerifyOwnerThread();
        if (!double.IsFinite(height) || height < 0)
            throw new ArgumentOutOfRangeException(nameof(height), "The allocated height must be finite and non-negative.");
        _allocatedHeight = height;
        ApplyAllocatedHeight(height, ValidationStatusHeight);
    }

    private void ReapplyAllocatedHeight() => ApplyAllocatedHeight(_allocatedHeight, ValidationStatusHeight);

    private void ApplyAllocatedHeight(double allocatedHeight, double statusHeight)
    {
        double actualStatusHeight = Math.Min(statusHeight, allocatedHeight);
        LayoutLength statusLength = LayoutLength.Pixels(actualStatusHeight);
        SetLayoutValue(_validationLabel, LayoutProperties.Display, actualStatusHeight > 0 ? LayoutDisplay.Block : LayoutDisplay.None);
        SetLayoutValue(_validationLabel, LayoutProperties.Height, statusLength);
        SetLayoutValue(_validationLabel, LayoutProperties.MinHeight, statusLength);

        double layoutHeight = allocatedHeight - actualStatusHeight;
        double horizontalBarHeight = Math.Min(_metrics.ScrollBarThickness, layoutHeight);
        double viewportHeight = layoutHeight - horizontalBarHeight;
        bool showHeader = viewportHeight >= _metrics.HeaderHeight;
        double headerHeight = showHeader ? _metrics.HeaderHeight : 0;
        double rowsHeight = Math.Max(0, viewportHeight - headerHeight);

        SetLayoutValue(this, LayoutProperties.Height, LayoutLength.Pixels(allocatedHeight));
        SetLayoutValue(this, LayoutProperties.MinHeight, LayoutLength.Pixels(allocatedHeight));
        SetLayoutValue(_horizontalScrollBar, LayoutProperties.Height, LayoutLength.Pixels(horizontalBarHeight));
        SetLayoutValue(_header, LayoutProperties.Display, showHeader ? LayoutDisplay.Flex : LayoutDisplay.None);
        SetLayoutValue(_headerGutter, LayoutProperties.Height, LayoutLength.Pixels(headerHeight));
        SetLayoutValue(_viewportFrame, LayoutProperties.Height, LayoutLength.Pixels(viewportHeight));
        SetLayoutValue(_viewportFrame, LayoutProperties.MinHeight, LayoutLength.Pixels(viewportHeight));
        SetLayoutValue(_horizontalViewportFrame, LayoutProperties.Height, LayoutLength.Pixels(viewportHeight));
        SetLayoutValue(_horizontalViewport, LayoutProperties.Height, LayoutLength.Pixels(viewportHeight));
        SetLayoutValue(_verticalColumn, LayoutProperties.Height, LayoutLength.Pixels(viewportHeight));
        SetLayoutValue(_verticalColumn, LayoutProperties.MinHeight, LayoutLength.Pixels(viewportHeight));
        SetLayoutValue(_rowsViewport, LayoutProperties.Height, LayoutLength.Pixels(rowsHeight));
        SetLayoutValue(_verticalScrollBar, LayoutProperties.Height, LayoutLength.Pixels(rowsHeight));
        SetLayoutValue(_horizontalBarFrame, LayoutProperties.Height, LayoutLength.Pixels(horizontalBarHeight));
        _rowsViewportHeight = rowsHeight;
        UpdateRealisedRows();
    }

    private static void SetLayoutValue<T>(UiElement element, StyleProperty<T> property, T value)
    {
        if (!element.LocalStyle.TryGet(property, out T current) || !EqualityComparer<T>.Default.Equals(current, value))
            element.LocalStyle.Set(property, value);
    }

    private void ReplaceRows(UiElement oldRows, UiElement newRows)
    {
        _rowsViewport.Remove(oldRows);
        _rowsViewport.Add(newRows);
    }

}
