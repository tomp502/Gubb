using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

public partial class DataGrid
{
    private readonly record struct PreparedAllocation(double Height, bool HasAllocation);
    private double _allocatedHeight;
    private double _rowsViewportHeight;
    private bool _hasLayoutAllocation;
    private PreparedAllocation? _preparedAllocation;
    private bool _allocatedLayoutPreparationActive;
    private bool _allocatedLayoutPreparationValid;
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
        double ScrollBarThickness, double BaselineRowsViewportHeight, double ValidationBandHeight,
        double DefaultAllocatedHeight)
    {
        internal static DataGridLayoutMetrics Capture(DataGrid? owner = null)
        {
            double rowHeight = PositivePixels(Read(owner, StyleProperties.DataGridRowHeight,
                FrameworkStyleDefaults.DataGridRowHeight.Value.Value), "row height");
            double headerHeight = PositivePixels(Read(owner, StyleProperties.DataGridHeaderHeight,
                FrameworkStyleDefaults.DataGridHeaderHeight.Value.Value), "header height");
            double scrollBarThickness = PositivePixels(Read(owner, StyleProperties.DataGridScrollBarThickness,
                FrameworkStyleDefaults.DataGridScrollBarThickness.Value.Value), "scrollbar thickness");
            double rowsViewportHeight = PositivePixels(Read(owner, StyleProperties.DataGridBaselineRowsViewportHeight,
                FrameworkStyleDefaults.DataGridBaselineRowsViewportHeight.Value.Value), "baseline rows viewport height");
            double validationBandHeight = PositivePixels(Read(owner, StyleProperties.DataGridValidationBandHeight,
                FrameworkStyleDefaults.DataGridValidationBandHeight.Value.Value), "validation band height");
            double allocatedHeight = headerHeight + rowsViewportHeight + scrollBarThickness;
            if (!double.IsFinite(allocatedHeight) || allocatedHeight <= headerHeight || allocatedHeight <= rowsViewportHeight)
                throw new InvalidDataException("The compiled DataGrid baseline dimensions do not form a finite positive allocation.");
            return new(rowHeight, headerHeight, scrollBarThickness, rowsViewportHeight, validationBandHeight, allocatedHeight);
        }

        private static LayoutLength Read(DataGrid? owner, StyleProperty<LayoutLength> property, LayoutLength fallback) =>
            owner is not null && owner.TryGetEffectiveStyle(property, out EffectiveStyle<LayoutLength> style) ? style.Value : fallback;

        private static double PositivePixels(LayoutLength value, string name)
        {
            if (value.Kind != LayoutLengthKind.Pixels || !double.IsFinite(value.Value) || value.Value <= 0)
                throw new InvalidDataException($"The compiled DataGrid {name} must be a positive pixel value.");
            return value.Value;
        }
    }

    private void InitialiseLayoutParts()
    {
        _allocatedHeight = LayoutMetrics.DefaultAllocatedHeight;
        _rowsViewportHeight = LayoutMetrics.BaselineRowsViewportHeight;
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
        _scrollContent.AddChild(_header);

        _rowsViewport.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _rowsViewport.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(LayoutMetrics.BaselineRowsViewportHeight));
        _rowsViewport.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        _rowsViewport.AddChild(rows);
        _scrollContent.AddChild(_rowsViewport);

        _verticalScrollBar.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(LayoutMetrics.ScrollBarThickness));
        _verticalScrollBar.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(LayoutMetrics.ScrollBarThickness));
        _verticalScrollBar.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        _verticalScrollBar.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(LayoutMetrics.BaselineRowsViewportHeight));
        _verticalScrollBar.LocalStyle.Set(LayoutProperties.FlexShrink, 0);

        _verticalColumn.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        _verticalColumn.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        _verticalColumn.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(LayoutMetrics.ScrollBarThickness));
        _verticalColumn.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(LayoutMetrics.ScrollBarThickness));
        _verticalColumn.LocalStyle.Set(LayoutProperties.FlexShrink, 0);
        _headerGutter.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(LayoutMetrics.HeaderHeight));
        _headerGutter.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        _verticalColumn.AddChild(_headerGutter);
        _verticalColumn.AddChild(_verticalScrollBar);

        _viewportFrame.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        _viewportFrame.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        _viewportFrame.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
        _horizontalViewportFrame.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _horizontalViewportFrame.LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
        _horizontalViewportFrame.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(0));
        _horizontalViewportFrame.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
        _horizontalViewportFrame.AddChild(_horizontalViewport);
        _viewportFrame.AddChild(_horizontalViewportFrame);
        _viewportFrame.AddChild(_verticalColumn);
        _horizontalViewport.AddChild(_scrollContent);

        _horizontalBarFrame.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        _horizontalBarFrame.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        _horizontalBarFrame.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
        _horizontalScrollBar.LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
        _horizontalScrollBar.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(0));
        _horizontalScrollBar.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
        _horizontalScrollBar.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _horizontalScrollBar.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(LayoutMetrics.ScrollBarThickness));
        _horizontalScrollBar.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        _horizontalBarGutter.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(LayoutMetrics.ScrollBarThickness));
        _horizontalBarGutter.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(LayoutMetrics.ScrollBarThickness));
        _horizontalBarGutter.LocalStyle.Set(LayoutProperties.FlexShrink, 0);
        _horizontalBarFrame.AddChild(_horizontalScrollBar);
        _horizontalBarFrame.AddChild(_horizontalBarGutter);

        AddChild(_viewportFrame);
        AddChild(_horizontalBarFrame);
        ApplyAllocatedHeight(LayoutMetrics.DefaultAllocatedHeight, ValidationStatusHeight, updateRows: false);
    }

    /// <summary>Sets the grid's total allocated height in logical pixels.</summary>
    /// <remarks>The allocation includes the visible validation band, header and horizontal scrollbar; the remaining height is assigned to the vertically scrolling rows area. The compiled default preserves the baseline header and rows viewport.</remarks>
    /// <param name="height">The finite non-negative total height in logical pixels.</param>
    /// <exception cref="ArgumentOutOfRangeException">The height is negative or not finite.</exception>
    public void SetAllocatedHeight(double height)
    {
        VerifyOwnerThread();
        if (!double.IsFinite(height) || height < 0)
            throw new ArgumentOutOfRangeException(nameof(height), "The allocated height must be finite and non-negative.");
        _allocatedHeightExplicit = true;
        _allocatedHeight = height;
        _hasLayoutAllocation = true;
        SetLayoutValue(this, LayoutProperties.Height, LayoutLength.Pixels(height));
        SetLayoutValue(this, LayoutProperties.MinHeight, LayoutLength.Pixels(height));
        ApplyAllocatedHeight(height, ValidationStatusHeight);
    }

    internal override bool ParticipatesInLayoutPreparation => true;
    internal double NaturalLayoutHeight => LayoutMetrics.DefaultAllocatedHeight;

    internal override bool PrepareLayout(Control? focusedControl, long focusedAttachment, bool allowStyleReuse)
    {
        VerifyOwnerThread();
        DataGridLayoutMetrics next = DataGridLayoutMetrics.Capture(this);
        bool metricsChanged = next != LayoutMetrics;
        _preparedRowStyleReuseCandidates = Array.Empty<StyleResolver.StructuralReuseCandidate>();
        _preparedRowStyleReuseEligible = false;
        if (metricsChanged)
        {
            _preparedMetricStyleRegionRequired = true;
            _preparedLayoutMetrics = next == _metrics ? null : next;
            _lastRealisedRowGeneration = -1;
            _layoutMetricsAllocationCurrent = false;
        }

        return metricsChanged;
    }

    internal bool PrepareAllocatedLayout(double height, Control? focusedControl, long focusedAttachment,
        bool allowStyleReuse, out bool expectedChangesOnly, out bool rowsChanged)
    {
        VerifyOwnerThread();
        _preparedAllocation ??= new(_allocatedHeight, _hasLayoutAllocation);

        double previousHeight = _allocatedHeight;
        bool previousHadAllocation = _hasLayoutAllocation;
        bool metricsChanged = !_layoutMetricsAllocationCurrent;
        bool allocationChanged;
        _allocatedLayoutPreparationActive = true;
        _allocatedLayoutPreparationValid = true;
        bool rowsUnchanged;
        try
        {
            if (metricsChanged)
                ApplyMetricDerivedLayout(LayoutMetrics, focusedControl, updateRows: false, applyAllocation: false);

            if (!_allocatedHeightExplicit) _allocatedHeight = height;
            allocationChanged = !previousHadAllocation || previousHeight != _allocatedHeight;
            _hasLayoutAllocation = true;
            if (metricsChanged || allocationChanged)
                ApplyAllocatedHeight(_allocatedHeight, ValidationStatusHeight, updateRows: false);
            _layoutMetricsAllocationCurrent = true;

            rowsUnchanged = PrepareRealisedRowsForLayout(focusedControl, focusedAttachment,
                allowStyleReuse && !metricsChanged && !allocationChanged);
        }
        finally
        {
            _allocatedLayoutPreparationActive = false;
        }

        expectedChangesOnly = _allocatedLayoutPreparationValid;
        rowsChanged = !rowsUnchanged;
        if (allocationChanged) _preparedMetricStyleRegionRequired = true;
        return metricsChanged || allocationChanged || rowsChanged;
    }

    internal override bool HasPendingLayoutStyleReuse => _pendingRowStyleReuse is not null;

    internal override LayoutPreparationStyles GetPreparedLayoutStyles() =>
        new(_preparedMetricStyleRegionRequired ? this : _rowsContainer,
            _preparedRowStyleReuseCandidates, _preparedRowStyleReuseEligible);

    private void ApplyMetricDerivedLayout(DataGridLayoutMetrics metrics, Control? focusedControl,
        bool updateRows = true, bool applyAllocation = true)
    {
        _layoutMetricsAllocationCurrent = false;
        LayoutLength headerHeight = LayoutLength.Pixels(metrics.HeaderHeight);
        SetLayoutValue(_header, LayoutProperties.Height, headerHeight);
        SetLayoutValue(_header, LayoutProperties.MinHeight, headerHeight);
        foreach (UiNode child in _header.InternalChildren)
        {
            if (child is not UiElement cell) continue;
            SetLayoutValue(cell, LayoutProperties.Height, headerHeight);
            SetLayoutValue(cell, LayoutProperties.MinHeight, headerHeight);
        }
        LayoutLength rowHeight = LayoutLength.Pixels(metrics.RowHeight);
        foreach (RowState row in _realisedRows)
        {
            if (row.Element is not { } element) continue;
            SetLayoutValue(element, LayoutProperties.Height, rowHeight);
            SetLayoutValue(element, LayoutProperties.MinHeight, rowHeight);
            foreach (CellDisplay display in row.Displays)
            {
                SetLayoutValue(display, LayoutProperties.Height, rowHeight);
                SetLayoutValue(display, LayoutProperties.MinHeight, rowHeight);
            }
            if (row.DraftEditor is { } editor)
            {
                SetLayoutValue(editor, LayoutProperties.Height, rowHeight);
                SetLayoutValue(editor, LayoutProperties.MinHeight, rowHeight);
            }
        }
        if (applyAllocation)
        {
            ApplyAllocatedHeight(_allocatedHeight, ValidationStatusHeight, focusedControl, updateRows);
            _layoutMetricsAllocationCurrent = true;
        }
    }

    internal override void AcceptPreparedLayout()
    {
        if (_preparedLayoutMetrics is { } prepared)
        {
            _metrics = prepared;
            _preparedLayoutMetrics = null;
        }
        _preparedAllocation = null;
        ClearPreparedRowStyleReuse();
    }

    internal override void DiscardPreparedLayout()
    {
        _pendingRowStyleReuse = null;
        _activeRowStylePreparation = null;
        ClearPreparedRowStyleReuse();
        if (!_preparedLayoutMetrics.HasValue && _preparedAllocation is null && _layoutMetricsAllocationCurrent) return;
        PreparedAllocation? previousAllocation = _preparedAllocation;
        _preparedAllocation = null;
        _preparedLayoutMetrics = null;
        if (previousAllocation is { } previous)
        {
            _allocatedHeight = previous.Height;
            _hasLayoutAllocation = previous.HasAllocation;
        }
        else if (!_allocatedHeightExplicit)
        {
            _allocatedHeight = LayoutMetrics.DefaultAllocatedHeight;
        }
        _lastRealisedRowGeneration = -1;
        if (IsDisposed) return;
        ApplyMetricDerivedLayout(_metrics, null);
        if (previousAllocation is { HasAllocation: false }) _hasLayoutAllocation = false;
        _ = PrepareRealisedRowsForLayout(null, 0, allowStyleReuse: false);
    }

    private void ClearPreparedRowStyleReuse()
    {
        _preparedRowStyleReuseCandidates = Array.Empty<StyleResolver.StructuralReuseCandidate>();
        _preparedRowStyleReuseEligible = false;
        _preparedMetricStyleRegionRequired = false;
    }

    private void ApplyAllocatedHeight(double allocatedHeight, double statusHeight, Control? focusedControl = null,
        bool updateRows = true, RowState? preserveDraftRow = null)
    {
        double actualStatusHeight = Math.Min(statusHeight, allocatedHeight);
        LayoutLength statusLength = LayoutLength.Pixels(actualStatusHeight);
        SetLayoutValue(_validationLabel, LayoutProperties.Display, actualStatusHeight > 0 ? LayoutDisplay.Block : LayoutDisplay.None);
        SetLayoutValue(_validationLabel, LayoutProperties.Height, statusLength);
        SetLayoutValue(_validationLabel, LayoutProperties.MinHeight, statusLength);

        double layoutHeight = allocatedHeight - actualStatusHeight;
        SetLayoutValue(_verticalScrollBar, LayoutProperties.Width, LayoutLength.Pixels(LayoutMetrics.ScrollBarThickness));
        SetLayoutValue(_verticalScrollBar, LayoutProperties.MinWidth, LayoutLength.Pixels(LayoutMetrics.ScrollBarThickness));
        SetLayoutValue(_verticalColumn, LayoutProperties.Width, LayoutLength.Pixels(LayoutMetrics.ScrollBarThickness));
        SetLayoutValue(_verticalColumn, LayoutProperties.MinWidth, LayoutLength.Pixels(LayoutMetrics.ScrollBarThickness));
        SetLayoutValue(_horizontalBarGutter, LayoutProperties.Width, LayoutLength.Pixels(LayoutMetrics.ScrollBarThickness));
        SetLayoutValue(_horizontalBarGutter, LayoutProperties.MinWidth, LayoutLength.Pixels(LayoutMetrics.ScrollBarThickness));
        double horizontalBarHeight = Math.Min(LayoutMetrics.ScrollBarThickness, layoutHeight);
        double viewportHeight = layoutHeight - horizontalBarHeight;
        bool showHeader = viewportHeight >= LayoutMetrics.HeaderHeight;
        double headerHeight = showHeader ? LayoutMetrics.HeaderHeight : 0;
        double rowsHeight = Math.Max(0, viewportHeight - headerHeight);

        KeepRejectedDraftVisible(preserveDraftRow, rowsHeight);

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
        if (updateRows) UpdateRealisedRows(pinnedControl: focusedControl);
    }

    private void KeepRejectedDraftVisible(RowState? row, double nextRowsHeight)
    {
        if (row is null || _draftCell is not { } draft || !ReferenceEquals(draft.Row, row) ||
            !_hasLayoutAllocation || _rowsViewportHeight <= 0) return;

        int rowIndex = IndexOf(row);
        if (rowIndex < 0) return;

        double rowTop = rowIndex * LayoutMetrics.RowHeight;
        double rowBottom = rowTop + LayoutMetrics.RowHeight;
        double currentOffset = _rowsViewport.ScrollOffsetForLayout;
        if (rowTop < currentOffset || rowBottom > currentOffset + _rowsViewportHeight) return;
        if (rowBottom <= currentOffset + nextRowsHeight) return;

        double nextOffset = rowBottom - nextRowsHeight;
        if (nextRowsHeight < LayoutMetrics.RowHeight) nextOffset = Math.Min(nextOffset, rowTop);
        double maximumOffset = Math.Max(0, _rows.Count * LayoutMetrics.RowHeight - nextRowsHeight);
        _rowsViewport.SetScrollOffsetYCandidateForLayout(Math.Clamp(nextOffset, 0, maximumOffset));
    }

    private static void SetLayoutValue<T>(UiElement element, StyleProperty<T> property, T value)
    {
        if (!element.LocalStyle.TryGet(property, out T current) || !EqualityComparer<T>.Default.Equals(current, value))
            element.LocalStyle.Set(property, value);
    }

    private void ReplaceRows(UiElement oldRows, UiElement newRows)
    {
        _rowsViewport.RemoveChild(oldRows);
        _rowsViewport.AddChild(newRows);
    }

}
