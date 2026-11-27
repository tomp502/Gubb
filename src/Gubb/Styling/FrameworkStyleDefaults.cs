using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Layout;
using Gubb.Ui;

namespace Gubb.Styling;

internal static class FrameworkStyleDefaults
{
    private static readonly Lazy<IReadOnlyDictionary<string, IStyleDeclaration>> Compiled = new(LoadCompiled, LazyThreadSafetyMode.ExecutionAndPublication);
    internal static readonly StyleDeclaration<RgbColor> RootColor = Read("root-color", StyleProperties.Color);
    internal static readonly StyleDeclaration<double> RootFontSize = Read("root-font-size", StyleProperties.FontSize);
    internal static readonly StyleDeclaration<double> LabelFontSize = Read("label-font-size", StyleProperties.FontSize);
    internal static readonly StyleDeclaration<double> ControlFontSize = Read("control-font-size", StyleProperties.FontSize);
    internal static readonly StyleDeclaration<RgbColor> DataGridValidationForeground = Read("data-grid-validation-foreground", StyleProperties.Color);
    internal static readonly StyleDeclaration<LayoutLength> DataGridRowHeight = Read("data-grid-row-height", LayoutProperties.Height);
    internal static readonly StyleDeclaration<LayoutLength> DataGridHeaderHeight = Read("data-grid-header-height", LayoutProperties.Height);
    internal static readonly StyleDeclaration<LayoutLength> DataGridScrollBarThickness = Read("data-grid-scrollbar-thickness", LayoutProperties.Width);
    internal static readonly StyleDeclaration<LayoutLength> DataGridBaselineRowsViewportHeight = Read("data-grid-baseline-rows-viewport-height", LayoutProperties.Height);
    internal static readonly StyleDeclaration<LayoutLength> ScrollPanelVerticalGutterWidth = Read("scroll-panel-vertical-gutter-width", LayoutProperties.Width);
    internal static readonly StyleDeclaration<LayoutLength> ScrollPanelHorizontalGutterHeight = Read("scroll-panel-horizontal-gutter-height", LayoutProperties.Height);
    internal static readonly StyleDeclaration<LayoutDisplay> ScrollPanelRootDisplay = Read("scroll-panel-root-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<FlexDirection> ScrollPanelRootDirection = Read("scroll-panel-root-direction", LayoutProperties.Direction);
    internal static readonly StyleDeclaration<LayoutDisplay> ScrollPanelWrapperDisplay = Read("scroll-panel-wrapper-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<double> ScrollPanelWrapperFlexGrow = Read("scroll-panel-wrapper-flex-grow", LayoutProperties.FlexGrow);
    internal static readonly StyleDeclaration<LayoutLength> ScrollPanelWrapperFlexBasis = Read("scroll-panel-wrapper-flex-basis", LayoutProperties.FlexBasis);
    internal static readonly StyleDeclaration<LayoutLength> ScrollPanelWrapperMinWidth = Read("scroll-panel-wrapper-min-width", LayoutProperties.MinWidth);
    internal static readonly StyleDeclaration<LayoutDisplay> ScrollPanelViewportDisplay = Read("scroll-panel-viewport-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<LayoutLength> ScrollPanelViewportWidth = Read("scroll-panel-viewport-width", LayoutProperties.Width);
    internal static readonly StyleDeclaration<LayoutLength> ScrollPanelViewportMinWidth = Read("scroll-panel-viewport-min-width", LayoutProperties.MinWidth);
    internal static readonly StyleDeclaration<LayoutLength> ScrollPanelViewportMinHeight = Read("scroll-panel-viewport-min-height", LayoutProperties.MinHeight);
    internal static readonly StyleDeclaration<LayoutLength> ScrollPanelViewportMaxWidth = Read("scroll-panel-viewport-max-width", LayoutProperties.MaxWidth);
    internal static readonly StyleDeclaration<LayoutLength> ScrollPanelViewportMaxHeight = Read("scroll-panel-viewport-max-height", LayoutProperties.MaxHeight);
    internal static readonly StyleDeclaration<double> ScrollPanelViewportPaddingTop = Read("scroll-panel-viewport-padding-top", LayoutProperties.PaddingTop);
    internal static readonly StyleDeclaration<double> ScrollPanelViewportPaddingRight = Read("scroll-panel-viewport-padding-right", LayoutProperties.PaddingRight);
    internal static readonly StyleDeclaration<double> ScrollPanelViewportPaddingBottom = Read("scroll-panel-viewport-padding-bottom", LayoutProperties.PaddingBottom);
    internal static readonly StyleDeclaration<double> ScrollPanelViewportPaddingLeft = Read("scroll-panel-viewport-padding-left", LayoutProperties.PaddingLeft);
    internal static readonly StyleDeclaration<double> ScrollPanelViewportBorderRadius = Read("scroll-panel-viewport-border-radius", StyleProperties.BorderRadius);
    internal static readonly StyleDeclaration<OverflowMode> ScrollPanelViewportOverflowY = Read("scroll-panel-viewport-overflow-y", LayoutProperties.OverflowY);
    internal static readonly StyleDeclaration<LayoutDisplay> ScrollPanelContentDisplay = Read("scroll-panel-content-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<LayoutLength> ScrollPanelContentWidth = Read("scroll-panel-content-width", LayoutProperties.Width);
    internal static readonly StyleDeclaration<LayoutLength> ScrollPanelContentHeight = Read("scroll-panel-content-height", LayoutProperties.Height);
    internal static readonly StyleDeclaration<double> ScrollPanelVerticalBarFlexShrink = Read("scroll-panel-vertical-bar-flex-shrink", LayoutProperties.FlexShrink);
    internal static readonly StyleDeclaration<LayoutDisplay> ScrollPanelHorizontalBarDisplay = Read("scroll-panel-horizontal-bar-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<LayoutLength> ScrollPanelHorizontalBarWidth = Read("scroll-panel-horizontal-bar-width", LayoutProperties.Width);
    internal static readonly StyleDeclaration<double> ScrollPanelHorizontalBarFlexShrink = Read("scroll-panel-horizontal-bar-flex-shrink", LayoutProperties.FlexShrink);
    internal static readonly StyleDeclaration<LayoutDisplay> BlockDisplay = Read("block-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<LayoutBoxSizing> TableBoxSizing = Read("table-box-sizing", LayoutProperties.BoxSizing);
    internal static readonly StyleDeclaration<TableBorderCollapse> TableSeparateBorders = Read("table-separate-borders", LayoutProperties.BorderCollapse);
    internal static readonly StyleDeclaration<TableBorderSpacing> TableDefaultBorderSpacing = Read("table-default-border-spacing", LayoutProperties.BorderSpacing);
    internal static readonly StyleDeclaration<TableVerticalAlign> TableMiddleAlignment = Read("table-middle-alignment", LayoutProperties.VerticalAlign);
    internal static readonly StyleDeclaration<TableVerticalAlign> TableInheritedAlignment = Read("table-inherited-alignment", LayoutProperties.VerticalAlign);
    internal static readonly StyleDeclaration<double> TableCellPaddingTop = Read("table-cell-padding-top", LayoutProperties.PaddingTop);
    internal static readonly StyleDeclaration<double> TableCellPaddingRight = Read("table-cell-padding-right", LayoutProperties.PaddingRight);
    internal static readonly StyleDeclaration<double> TableCellPaddingBottom = Read("table-cell-padding-bottom", LayoutProperties.PaddingBottom);
    internal static readonly StyleDeclaration<double> TableCellPaddingLeft = Read("table-cell-padding-left", LayoutProperties.PaddingLeft);
    internal static readonly StyleDeclaration<LayoutLength> TabCloseButtonWidth = Read("tab-close-button-width", LayoutProperties.Width);
    internal static readonly StyleDeclaration<LayoutLength> TabCloseButtonHeight = Read("tab-close-button-height", LayoutProperties.Height);
    internal static readonly StyleDeclaration<LayoutDisplay> TableDisplay = Read("table-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<LayoutDisplay> TableHeaderGroupDisplay = Read("table-header-group-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<LayoutDisplay> TableRowGroupDisplay = Read("table-row-group-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<LayoutDisplay> TableFooterGroupDisplay = Read("table-footer-group-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<LayoutDisplay> TableRowDisplay = Read("table-row-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<LayoutDisplay> TableCellDisplay = Read("table-cell-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<LayoutDisplay> TableColumnGroupDisplay = Read("table-column-group-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<LayoutDisplay> TableColumnDisplay = Read("table-column-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<WhiteSpaceMode> PreWhiteSpace = Read("pre-white-space", StyleProperties.WhiteSpace);
    internal static readonly StyleDeclaration<string?> MonospaceFont = Read("monospace-font", StyleProperties.FontFamily);
    internal static readonly StyleDeclaration<LayoutDisplay> ListItemDisplay = Read("list-item-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<LayoutDisplay> MenuBarDisplay = Read("menu-bar-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<FlexDirection> MenuBarDirection = Read("menu-bar-direction", LayoutProperties.Direction);
    internal static readonly StyleDeclaration<ListStyleType> MenuBarListStyle = Read("menu-bar-list-style", LayoutProperties.ListStyleType);
    internal static readonly StyleDeclaration<double> MenuBarPadding = Read("menu-bar-padding", LayoutProperties.PaddingLeft);
    internal static readonly StyleDeclaration<LayoutLength> ContextMenuRowStride = Read("context-menu-row-stride", LayoutProperties.Height);
    internal static readonly StyleDeclaration<LayoutLength> ContextMenuButtonFaceHeight = Read("context-menu-button-face-height", LayoutProperties.Height);
    internal static readonly StyleDeclaration<double> ContextMenuPanePadding = Read("context-menu-pane-padding", LayoutProperties.PaddingTop);
    internal static readonly StyleDeclaration<LayoutLength> ContextMenuPreferredPaneWidth = Read("context-menu-preferred-pane-width", LayoutProperties.Width);
    internal static readonly StyleDeclaration<LayoutLength> ContextMenuScrollbarGutterExtra = Read("context-menu-scrollbar-gutter-extra", LayoutProperties.Width);
    internal static readonly StyleDeclaration<ListStyleType> DiscListStyle = Read("disc-list-style", LayoutProperties.ListStyleType);
    internal static readonly StyleDeclaration<ListStyleType> DecimalListStyle = Read("decimal-list-style", LayoutProperties.ListStyleType);
    internal static readonly StyleDeclaration<double> ListPaddingLeft = Read("list-padding-left", LayoutProperties.PaddingLeft);
    internal static readonly StyleDeclaration<RgbaColor?> ButtonNormalBackground = Read("button-normal-background", StyleProperties.BackgroundColor);
    internal static readonly StyleDeclaration<RgbaColor?> ButtonPressedBackground = Read("button-pressed-background", StyleProperties.BackgroundColor);
    internal static readonly StyleDeclaration<RgbColor> ControlFocusMarkColor = Read("control-focus-mark-color", StyleProperties.Color);
    internal static readonly StyleDeclaration<RgbColor> LinkLabelNormalForeground = Read("link-label-normal-foreground", StyleProperties.Color);
    internal static readonly StyleDeclaration<RgbColor> LinkLabelPressedForeground = Read("link-label-pressed-foreground", StyleProperties.Color);
    internal static readonly StyleDeclaration<LayoutLength> LinkLabelIdleUnderlineThickness = Read("link-label-idle-underline-thickness", LayoutProperties.BorderBottomWidth);
    internal static readonly StyleDeclaration<LayoutLength> LinkLabelPressedUnderlineThickness = Read("link-label-pressed-underline-thickness", LayoutProperties.BorderBottomWidth);
    internal static readonly StyleDeclaration<RgbColor> LinkLabelDisabledForeground = Read("link-label-disabled-foreground", StyleProperties.Color);
    internal static readonly StyleDeclaration<RgbColor> ToggleCheckedDarkMarkInk = Read("toggle-checked-dark-mark-ink", StyleProperties.Color);
    internal static readonly StyleDeclaration<RgbColor> ToggleCheckedLightMarkInk = Read("toggle-checked-light-mark-ink", StyleProperties.Color);
    internal static readonly StyleDeclaration<LayoutLength> ToggleCheckedMarkHeight = Read("toggle-checked-mark-height", LayoutProperties.Height);
    internal static readonly StyleDeclaration<RgbColor> ListViewCheckFocusInk = Read("list-view-check-focus-ink", StyleProperties.Color);
    internal static readonly StyleDeclaration<RgbColor> SplitterLightMarkInk = Read("splitter-light-mark-ink", StyleProperties.Color);
    internal static readonly StyleDeclaration<RgbColor> SplitterDarkMarkInk = Read("splitter-dark-mark-ink", StyleProperties.Color);
    internal static readonly StyleDeclaration<RgbColor> TabHeaderForeground = Read("tab-header-foreground", StyleProperties.Color);
    internal static readonly StyleDeclaration<RgbaColor?> TabHeaderBackground = Read("tab-header-background", StyleProperties.BackgroundColor);
    internal static readonly StyleDeclaration<RgbColor> TabSelectedForeground = Read("tab-selected-foreground", StyleProperties.Color);
    internal static readonly StyleDeclaration<RgbaColor?> TabSelectedBackground = Read("tab-selected-background", StyleProperties.BackgroundColor);
    internal static readonly StyleDeclaration<RgbaColor?> TextBoxBackground = Read("text-box-background", StyleProperties.BackgroundColor);
    internal static readonly StyleDeclaration<RgbaColor?> TextEditorBackground = Read("text-editor-background", StyleProperties.BackgroundColor);
    internal static readonly StyleDeclaration<RgbaColor?> DropDownListBackground = Read("drop-down-list-background", StyleProperties.BackgroundColor);
    internal static readonly StyleDeclaration<RgbColor> DropDownListFrameColor = Read("drop-down-list-frame-color", StyleProperties.Color);
    internal static readonly StyleDeclaration<RgbColor> DropDownListPressedFrameColor = Read("drop-down-list-pressed-frame-color", StyleProperties.Color);
    internal static readonly StyleDeclaration<RgbColor?> StatusBarTopEdgeColor = Read("status-bar-top-edge-color", LayoutProperties.BorderTopColor);
    internal static readonly StyleDeclaration<RgbColor?> StatusBarBottomEdgeColor = Read("status-bar-bottom-edge-color", LayoutProperties.BorderBottomColor);
    internal static readonly StyleDeclaration<RgbColor?> StatusBarLeftSeparatorColor = Read("status-bar-left-separator-color", LayoutProperties.BorderLeftColor);
    internal static readonly StyleDeclaration<RgbColor?> StatusBarRightSeparatorColor = Read("status-bar-right-separator-color", LayoutProperties.BorderRightColor);
    internal static readonly StyleDeclaration<double> StatusBarPanelFontSize = Read("status-bar-panel-font-size", StyleProperties.FontSize);
    internal static readonly StyleDeclaration<LayoutLength> StatusBarHeight = Read("status-bar-height", LayoutProperties.Height);
    internal static readonly StyleDeclaration<LayoutLength> StatusBarMinHeight = Read("status-bar-min-height", LayoutProperties.MinHeight);
    internal static readonly StyleDeclaration<double> StatusBarPaddingLeft = Read("status-bar-padding-left", LayoutProperties.PaddingLeft);
    internal static readonly StyleDeclaration<double> StatusBarPaddingRight = Read("status-bar-padding-right", LayoutProperties.PaddingRight);
    internal static readonly StyleDeclaration<double> StatusBarPaddingTop = Read("status-bar-padding-top", LayoutProperties.PaddingTop);
    internal static readonly StyleDeclaration<double> StatusBarPaddingBottom = Read("status-bar-padding-bottom", LayoutProperties.PaddingBottom);
    internal static readonly StyleDeclaration<double> StatusBarGap = Read("status-bar-gap", LayoutProperties.Gap);
    internal static readonly StyleDeclaration<LayoutLength> StatusBarTopBorderWidth = Read("status-bar-top-border-width", LayoutProperties.BorderTopWidth);
    internal static readonly StyleDeclaration<LayoutBorderStyle> StatusBarTopBorderStyle = Read("status-bar-top-border-style", LayoutProperties.BorderTopStyle);
    internal static readonly StyleDeclaration<LayoutLength> StatusBarPanelHeight = Read("status-bar-panel-height", LayoutProperties.Height);
    internal static readonly StyleDeclaration<LayoutLength> StatusBarPanelMinHeight = Read("status-bar-panel-min-height", LayoutProperties.MinHeight);
    internal static readonly StyleDeclaration<LayoutDisplay> StatusBarDisplay = Read("status-bar-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<FlexDirection> StatusBarDirection = Read("status-bar-direction", LayoutProperties.Direction);
    internal static readonly StyleDeclaration<FlexAlignItems> StatusBarAlignItems = Read("status-bar-align-items", LayoutProperties.AlignItems);
    internal static readonly StyleDeclaration<double> StatusBarFlexShrink = Read("status-bar-flex-shrink", LayoutProperties.FlexShrink);
    internal static readonly StyleDeclaration<LayoutBoxSizing> StatusBarBoxSizing = Read("status-bar-box-sizing", LayoutProperties.BoxSizing);
    internal static readonly StyleDeclaration<LayoutDisplay> StatusBarPanelDisplay = Read("status-bar-panel-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<LayoutBoxSizing> StatusBarPanelBoxSizing = Read("status-bar-panel-box-sizing", LayoutProperties.BoxSizing);
    internal static readonly StatusBarLayoutMetrics StatusBarMetrics = StatusBarLayoutMetrics.Create(
        StatusBarDisplay.Value.Value, StatusBarDirection.Value.Value, StatusBarAlignItems.Value.Value,
        StatusBarFlexShrink.Value.Value, StatusBarBoxSizing.Value.Value, StatusBarHeight.Value.Value,
        StatusBarMinHeight.Value.Value, StatusBarPaddingLeft.Value.Value, StatusBarPaddingRight.Value.Value,
        StatusBarPaddingTop.Value.Value, StatusBarPaddingBottom.Value.Value, StatusBarGap.Value.Value,
        StatusBarTopBorderWidth.Value.Value, StatusBarTopBorderStyle.Value.Value, StatusBarPanelDisplay.Value.Value,
        StatusBarPanelBoxSizing.Value.Value, StatusBarPanelHeight.Value.Value, StatusBarPanelMinHeight.Value.Value);
    internal static readonly StyleDeclaration<RgbColor> BarChartAxisColor = Read("bar-chart-axis-color", StyleProperties.Color);
    internal static readonly StyleDeclaration<RgbColor> BarChartSeriesColor = Read("bar-chart-series-color", StyleProperties.Color);
    internal static readonly StyleDeclaration<double> GroupBoxFramePaddingTop = Read("groupbox-frame-padding-top", LayoutProperties.PaddingTop);
    internal static readonly StyleDeclaration<double> GroupBoxFramePaddingRight = Read("groupbox-frame-padding-right", LayoutProperties.PaddingRight);
    internal static readonly StyleDeclaration<double> GroupBoxFramePaddingBottom = Read("groupbox-frame-padding-bottom", LayoutProperties.PaddingBottom);
    internal static readonly StyleDeclaration<double> GroupBoxFramePaddingLeft = Read("groupbox-frame-padding-left", LayoutProperties.PaddingLeft);
    internal static readonly StyleDeclaration<LayoutLength> GroupBoxFrameBorderTopWidth = Read("groupbox-frame-border-top-width", LayoutProperties.BorderTopWidth);
    internal static readonly StyleDeclaration<LayoutLength> GroupBoxFrameBorderRightWidth = Read("groupbox-frame-border-right-width", LayoutProperties.BorderRightWidth);
    internal static readonly StyleDeclaration<LayoutLength> GroupBoxFrameBorderBottomWidth = Read("groupbox-frame-border-bottom-width", LayoutProperties.BorderBottomWidth);
    internal static readonly StyleDeclaration<LayoutLength> GroupBoxFrameBorderLeftWidth = Read("groupbox-frame-border-left-width", LayoutProperties.BorderLeftWidth);
    internal static readonly StyleDeclaration<LayoutBorderStyle> GroupBoxFrameBorderTopStyle = Read("groupbox-frame-border-top-style", LayoutProperties.BorderTopStyle);
    internal static readonly StyleDeclaration<LayoutBorderStyle> GroupBoxFrameBorderRightStyle = Read("groupbox-frame-border-right-style", LayoutProperties.BorderRightStyle);
    internal static readonly StyleDeclaration<LayoutBorderStyle> GroupBoxFrameBorderBottomStyle = Read("groupbox-frame-border-bottom-style", LayoutProperties.BorderBottomStyle);
    internal static readonly StyleDeclaration<LayoutBorderStyle> GroupBoxFrameBorderLeftStyle = Read("groupbox-frame-border-left-style", LayoutProperties.BorderLeftStyle);
    internal static readonly StyleDeclaration<double> GroupBoxCaptionMarginBottom = Read("groupbox-caption-margin-bottom", LayoutProperties.MarginBottom);
    internal static readonly StyleDeclaration<LayoutLength> PropertyGridRowHeight = Read("property-grid-row-height", LayoutProperties.Height);
    internal static readonly StyleDeclaration<LayoutLength> PropertyGridRowMinHeight = Read("property-grid-row-min-height", LayoutProperties.MinHeight);
    internal static readonly StyleDeclaration<double> PropertyGridRowGap = Read("property-grid-row-gap", LayoutProperties.Gap);
    internal static readonly StyleDeclaration<LayoutLength> PropertyGridNameWidth = Read("property-grid-name-width", LayoutProperties.Width);
    internal static readonly StyleDeclaration<LayoutLength> PropertyGridNameMinWidth = Read("property-grid-name-min-width", LayoutProperties.MinWidth);
    internal static readonly StyleDeclaration<LayoutLength> PropertyGridEditorHeight = Read("property-grid-editor-height", LayoutProperties.Height);
    internal static readonly StyleDeclaration<LayoutLength> PropertyGridEditorMinHeight = Read("property-grid-editor-min-height", LayoutProperties.MinHeight);
    internal static readonly StyleDeclaration<LayoutDisplay> ToolBarDisplay = Read("toolbar-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<FlexDirection> ToolBarDirection = Read("toolbar-direction", LayoutProperties.Direction);
    internal static readonly StyleDeclaration<LayoutLength> RichTextViewWidth = Read("rich-text-view-width", LayoutProperties.Width);
    internal static readonly StyleDeclaration<LayoutLength> RichTextViewHeight = Read("rich-text-view-height", LayoutProperties.Height);
    internal static readonly StyleDeclaration<LayoutLength> RichTextViewMinHeight = Read("rich-text-view-min-height", LayoutProperties.MinHeight);
    internal static readonly StyleDeclaration<LayoutLength> RichTextViewScrollWidth = Read("rich-text-view-scroll-width", LayoutProperties.Width);
    internal static readonly StyleDeclaration<double> ColourFieldGap = Read("colour-field-gap", LayoutProperties.Gap);
    internal static readonly StyleDeclaration<LayoutLength> ColourFieldSwatchWidth = Read("colour-field-swatch-width", LayoutProperties.Width);
    internal static readonly StyleDeclaration<LayoutLength> ColourFieldSwatchHeight = Read("colour-field-swatch-height", LayoutProperties.Height);
    internal static readonly StyleDeclaration<LayoutLength> ListBoxViewportWidth = Read("listbox-viewport-width", LayoutProperties.Width);
    internal static readonly StyleDeclaration<LayoutLength> ListBoxViewportHeight = Read("listbox-viewport-height", LayoutProperties.Height);
    internal static readonly StyleDeclaration<OverflowMode> ListBoxViewportOverflowX = Read("listbox-viewport-overflow-x", LayoutProperties.OverflowX);
    internal static readonly StyleDeclaration<OverflowMode> ListBoxViewportOverflowY = Read("listbox-viewport-overflow-y", LayoutProperties.OverflowY);
    internal static readonly StyleDeclaration<double> ListBoxViewportPaddingTop = Read("listbox-viewport-zero-padding-top", LayoutProperties.PaddingTop);
    internal static readonly StyleDeclaration<double> ListBoxViewportPaddingRight = Read("listbox-viewport-zero-padding-right", LayoutProperties.PaddingRight);
    internal static readonly StyleDeclaration<double> ListBoxViewportPaddingBottom = Read("listbox-viewport-zero-padding-bottom", LayoutProperties.PaddingBottom);
    internal static readonly StyleDeclaration<double> ListBoxViewportPaddingLeft = Read("listbox-viewport-zero-padding-left", LayoutProperties.PaddingLeft);
    internal static readonly StyleDeclaration<LayoutLength> ListBoxRowMinWidth = Read("listbox-row-min-width", LayoutProperties.MinWidth);
    internal static readonly StyleDeclaration<LayoutLength> TreeCaptionMinWidth = Read("tree-caption-min-width", LayoutProperties.MinWidth);
    internal static readonly StyleDeclaration<double> TreeNodeIndent = Read("tree-node-indent", LayoutProperties.PaddingLeft);
    internal static readonly StyleDeclaration<LayoutLength> ListViewViewportHeight = Read("listview-viewport-height", LayoutProperties.Height);
    internal static readonly StyleDeclaration<OverflowMode> ListViewViewportOverflowX = Read("listview-viewport-overflow-x", LayoutProperties.OverflowX);
    internal static readonly StyleDeclaration<OverflowMode> ListViewViewportOverflowY = Read("listview-viewport-overflow-y", LayoutProperties.OverflowY);
    internal static readonly StyleDeclaration<double> ListViewViewportPaddingTop = Read("listview-viewport-zero-padding-top", LayoutProperties.PaddingTop);
    internal static readonly StyleDeclaration<double> ListViewViewportPaddingRight = Read("listview-viewport-zero-padding-right", LayoutProperties.PaddingRight);
    internal static readonly StyleDeclaration<double> ListViewViewportPaddingBottom = Read("listview-viewport-zero-padding-bottom", LayoutProperties.PaddingBottom);
    internal static readonly StyleDeclaration<double> ListViewViewportPaddingLeft = Read("listview-viewport-zero-padding-left", LayoutProperties.PaddingLeft);
    internal static readonly StyleDeclaration<LayoutLength> ListViewScrollBarHeight = Read("listview-scrollbar-height", LayoutProperties.Height);
    internal static readonly StyleDeclaration<double> ListViewCellInsetTop = Read("listview-cell-inset-top", LayoutProperties.PaddingTop);
    internal static readonly StyleDeclaration<double> ListViewCellInsetRight = Read("listview-cell-inset-right", LayoutProperties.PaddingRight);
    internal static readonly StyleDeclaration<double> ListViewCellInsetBottom = Read("listview-cell-inset-bottom", LayoutProperties.PaddingBottom);
    internal static readonly StyleDeclaration<double> ListViewCellInsetLeft = Read("listview-cell-inset-left", LayoutProperties.PaddingLeft);
    internal static readonly StyleDeclaration<LayoutLength> TabOverflowButtonWidth = Read("tab-overflow-button-width", LayoutProperties.Width);
    internal static readonly StyleDeclaration<LayoutLength> TabOverflowButtonBasis = Read("tab-overflow-button-basis", LayoutProperties.FlexBasis);
    internal static readonly StyleDeclaration<double> TabPageWrapperFlexGrow = Read("tab-page-wrapper-flex-grow", LayoutProperties.FlexGrow);
    internal static readonly StyleDeclaration<LayoutLength> TabPageWrapperFlexBasis = Read("tab-page-wrapper-flex-basis", LayoutProperties.FlexBasis);
    internal static readonly StyleDeclaration<LayoutLength> TabPageWrapperMinHeight = Read("tab-page-wrapper-min-height", LayoutProperties.MinHeight);
    internal static readonly StyleDeclaration<LayoutDisplay> FileBrowserDisplay = Read("file-browser-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<FlexDirection> FileBrowserDirection = Read("file-browser-direction", LayoutProperties.Direction);
    internal static readonly StyleDeclaration<double> FileBrowserGap = Read("file-browser-gap", LayoutProperties.Gap);
    internal static readonly StyleDeclaration<double> FileBrowserFlexGrow = Read("file-browser-flex-grow", LayoutProperties.FlexGrow);
    internal static readonly StyleDeclaration<double> FileBrowserFlexShrink = Read("file-browser-flex-shrink", LayoutProperties.FlexShrink);
    internal static readonly StyleDeclaration<LayoutLength> FileBrowserFlexBasis = Read("file-browser-flex-basis", LayoutProperties.FlexBasis);
    internal static readonly StyleDeclaration<LayoutDisplay> FileBrowserRowDisplay = Read("file-browser-row-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<FlexDirection> FileBrowserRowDirection = Read("file-browser-row-direction", LayoutProperties.Direction);
    internal static readonly StyleDeclaration<double> FileBrowserRowFlexShrink = Read("file-browser-row-flex-shrink", LayoutProperties.FlexShrink);
    internal static readonly StyleDeclaration<double> FileBrowserRowGap = Read("file-browser-row-gap", LayoutProperties.Gap);
    internal static readonly StyleDeclaration<FlexAlignItems> FileBrowserRowAlignItems = Read("file-browser-row-align-items", LayoutProperties.AlignItems);
    internal static readonly StyleDeclaration<double> FileBrowserLocationFlexGrow = Read("file-browser-location-flex-grow", LayoutProperties.FlexGrow);
    internal static readonly StyleDeclaration<LayoutLength> FileBrowserLocationMinWidth = Read("file-browser-location-min-width", LayoutProperties.MinWidth);
    internal static readonly StyleDeclaration<LayoutDisplay> FileBrowserStatusDisplay = Read("file-browser-status-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<LayoutLength> FileBrowserStatusMinHeight = Read("file-browser-status-min-height", LayoutProperties.MinHeight);
    internal static readonly StyleDeclaration<LayoutLength> FileBrowserStatusMaxHeight = Read("file-browser-status-max-height", LayoutProperties.MaxHeight);
    internal static readonly StyleDeclaration<OverflowWrapMode> FileBrowserStatusOverflowWrap = Read("file-browser-status-overflow-wrap", StyleProperties.OverflowWrap);
    internal static readonly StyleDeclaration<LayoutLength> FilePickerRootWidth = Read("file-picker-root-width", LayoutProperties.Width);
    internal static readonly StyleDeclaration<LayoutLength> FilePickerRootHeight = Read("file-picker-root-height", LayoutProperties.Height);
    internal static readonly StyleDeclaration<LayoutLength> FilePickerBrowserFitMinHeight = Read("file-picker-browser-fit-min-height", LayoutProperties.MinHeight);
    internal static readonly StyleDeclaration<LayoutDisplay> FilePickerContentDisplay = Read("file-picker-content-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<FlexDirection> FilePickerContentDirection = Read("file-picker-content-direction", LayoutProperties.Direction);
    internal static readonly StyleDeclaration<double> FilePickerContentGap = Read("file-picker-content-gap", LayoutProperties.Gap);
    internal static readonly StyleDeclaration<LayoutLength> FilePickerContentWidth = Read("file-picker-content-width", LayoutProperties.Width);
    internal static readonly StyleDeclaration<LayoutLength> FilePickerContentHeight = Read("file-picker-content-height", LayoutProperties.Height);
    internal static readonly StyleDeclaration<LayoutLength> FilePickerContentMinWidth = Read("file-picker-content-min-width", LayoutProperties.MinWidth);
    internal static readonly StyleDeclaration<LayoutBoxSizing> FilePickerContentBoxSizing = Read("file-picker-content-box-sizing", LayoutProperties.BoxSizing);
    internal static readonly StyleDeclaration<double> FilePickerContentPaddingLeft = Read("file-picker-content-padding-left", LayoutProperties.PaddingLeft);
    internal static readonly StyleDeclaration<double> FilePickerContentPaddingRight = Read("file-picker-content-padding-right", LayoutProperties.PaddingRight);
    internal static readonly StyleDeclaration<double> FilePickerContentPaddingTop = Read("file-picker-content-padding-top", LayoutProperties.PaddingTop);
    internal static readonly StyleDeclaration<double> FilePickerContentPaddingBottom = Read("file-picker-content-padding-bottom", LayoutProperties.PaddingBottom);
    internal static readonly StyleDeclaration<LayoutDisplay> FilePickerRowDisplay = Read("file-picker-row-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<FlexDirection> FilePickerRowDirection = Read("file-picker-row-direction", LayoutProperties.Direction);
    internal static readonly StyleDeclaration<double> FilePickerRowFlexShrink = Read("file-picker-row-flex-shrink", LayoutProperties.FlexShrink);
    internal static readonly StyleDeclaration<double> FilePickerRowGap = Read("file-picker-row-gap", LayoutProperties.Gap);
    internal static readonly StyleDeclaration<FlexAlignItems> FilePickerRowAlignItems = Read("file-picker-row-align-items", LayoutProperties.AlignItems);
    internal static readonly StyleDeclaration<double> FilePickerEditFlexGrow = Read("file-picker-edit-flex-grow", LayoutProperties.FlexGrow);
    internal static readonly StyleDeclaration<LayoutLength> FilePickerEditMinWidth = Read("file-picker-edit-min-width", LayoutProperties.MinWidth);
    internal static readonly StyleDeclaration<LayoutLength> FilePickerFilterWidth = Read("file-picker-filter-width", LayoutProperties.Width);
    internal static readonly StyleDeclaration<LayoutLength> FilePickerFilterMinWidth = Read("file-picker-filter-min-width", LayoutProperties.MinWidth);
    internal static readonly StyleDeclaration<double> FilePickerFilterFlexShrink = Read("file-picker-filter-flex-shrink", LayoutProperties.FlexShrink);
    internal static readonly StyleDeclaration<LayoutDisplay> FilePickerStatusDisplay = Read("file-picker-status-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<LayoutLength> FilePickerStatusMinHeight = Read("file-picker-status-min-height", LayoutProperties.MinHeight);
    internal static readonly StyleDeclaration<LayoutLength> FilePickerStatusMaxHeight = Read("file-picker-status-max-height", LayoutProperties.MaxHeight);
    internal static readonly StyleDeclaration<OverflowWrapMode> FilePickerStatusOverflowWrap = Read("file-picker-status-overflow-wrap", StyleProperties.OverflowWrap);
    internal static readonly StyleDeclaration<FlexJustifyContent> FilePickerActionsJustifyContent = Read("file-picker-actions-justify-content", LayoutProperties.JustifyContent);
    internal static readonly StyleDeclaration<LayoutDisplay> FilePickerPlacesDisplay = Read("file-picker-places-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<FlexDirection> FilePickerPlacesDirection = Read("file-picker-places-direction", LayoutProperties.Direction);
    internal static readonly StyleDeclaration<double> FilePickerPlacesFlexShrink = Read("file-picker-places-flex-shrink", LayoutProperties.FlexShrink);
    internal static readonly StyleDeclaration<double> FilePickerPlacesGap = Read("file-picker-places-gap", LayoutProperties.Gap);
    internal static readonly StyleDeclaration<FlexAlignItems> FilePickerPlacesAlignItems = Read("file-picker-places-align-items", LayoutProperties.AlignItems);
    internal static readonly StyleDeclaration<double> FilePickerPlaceFlexShrink = Read("file-picker-place-flex-shrink", LayoutProperties.FlexShrink);
    internal static readonly StyleDeclaration<LayoutDisplay> ToolTipDisplay = Read("tool-tip-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<LayoutLength> ToolTipMaxWidth = Read("tool-tip-max-width", LayoutProperties.MaxWidth);
    internal static readonly StyleDeclaration<LayoutBoxSizing> ToolTipBoxSizing = Read("tool-tip-box-sizing", LayoutProperties.BoxSizing);
    internal static readonly StyleDeclaration<double> ToolTipPaddingLeft = Read("tool-tip-padding-left", LayoutProperties.PaddingLeft);
    internal static readonly StyleDeclaration<double> ToolTipPaddingRight = Read("tool-tip-padding-right", LayoutProperties.PaddingRight);
    internal static readonly StyleDeclaration<double> ToolTipPaddingTop = Read("tool-tip-padding-top", LayoutProperties.PaddingTop);
    internal static readonly StyleDeclaration<double> ToolTipPaddingBottom = Read("tool-tip-padding-bottom", LayoutProperties.PaddingBottom);
    internal static readonly ListViewCellInsets ListViewCellInsetValues;

    static FrameworkStyleDefaults()
    {
        RequireAuto(ListBoxViewportWidth, "listbox-viewport-width");
        RequirePixels(ListBoxViewportHeight, "listbox-viewport-height", positive: true);
        RequirePixels(ListBoxRowMinWidth, "listbox-row-min-width", positive: true);
        RequirePixels(TreeCaptionMinWidth, "tree-caption-min-width", positive: true);
        RequirePixels(ListViewViewportHeight, "listview-viewport-height", positive: true);
        RequirePixels(ListViewScrollBarHeight, "listview-scrollbar-height", positive: true);
        RequireZero(ListBoxViewportPaddingTop, "listbox-viewport-zero-padding-top");
        RequireZero(ListBoxViewportPaddingRight, "listbox-viewport-zero-padding-right");
        RequireZero(ListBoxViewportPaddingBottom, "listbox-viewport-zero-padding-bottom");
        RequireZero(ListBoxViewportPaddingLeft, "listbox-viewport-zero-padding-left");
        RequireZero(ListViewViewportPaddingTop, "listview-viewport-zero-padding-top");
        RequireZero(ListViewViewportPaddingRight, "listview-viewport-zero-padding-right");
        RequireZero(ListViewViewportPaddingBottom, "listview-viewport-zero-padding-bottom");
        RequireZero(ListViewViewportPaddingLeft, "listview-viewport-zero-padding-left");
        if (ListBoxViewportOverflowX.Value.Value != OverflowMode.Visible || ListBoxViewportOverflowY.Value.Value != OverflowMode.Auto ||
            ListViewViewportOverflowX.Value.Value != OverflowMode.Auto || ListViewViewportOverflowY.Value.Value != OverflowMode.Auto)
            throw new InvalidDataException("The compiled ListBox and ListView viewport overflow defaults are invalid.");
        RequirePixels(TreeNodeIndent, "tree-node-indent", positive: true);
        RequirePixels(TabOverflowButtonWidth, "tab-overflow-button-width", positive: true);
        RequirePixels(TabOverflowButtonBasis, "tab-overflow-button-basis", positive: true);
        if (TabOverflowButtonWidth.Value.Value != TabOverflowButtonBasis.Value.Value)
            throw new InvalidDataException("The compiled TabView overflow width and flex basis must match.");
        ListViewCellInsetValues = new(
            Pixels(ListViewCellInsetLeft.Value.Value, "listview-cell-inset-left"),
            Pixels(ListViewCellInsetRight.Value.Value, "listview-cell-inset-right"),
            Pixels(ListViewCellInsetTop.Value.Value, "listview-cell-inset-top"),
            Pixels(ListViewCellInsetBottom.Value.Value, "listview-cell-inset-bottom"));
    }
    internal static readonly StyleDeclaration<RgbaColor?> ProgressBarBackground = Read("progress-bar-background", StyleProperties.BackgroundColor);
    internal static readonly StyleDeclaration<RgbColor> TreeCaptionForeground = Read("tree-caption-foreground", StyleProperties.Color);
    internal static readonly StyleDeclaration<RgbaColor?> TreeCaptionBackground = Read("tree-caption-background", StyleProperties.BackgroundColor);
    internal static readonly StyleDeclaration<RgbColor> TreeSelectedForeground = Read("tree-selected-foreground", StyleProperties.Color);
    internal static readonly StyleDeclaration<RgbaColor?> TreeSelectedBackground = Read("tree-selected-background", StyleProperties.BackgroundColor);
    internal static readonly StyleDeclaration<RgbaColor?> DataGridDraftBackground = Read("data-grid-draft-background", StyleProperties.BackgroundColor);
    internal static readonly StyleDeclaration<RgbaColor?> CalendarDaySelectedBackground = Read("calendar-day-selected-background", StyleProperties.BackgroundColor);
    internal static readonly StyleDeclaration<LayoutDisplay> CalendarRootDisplay = Read("calendar-root-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<FlexDirection> CalendarRootDirection = Read("calendar-root-direction", LayoutProperties.Direction);
    internal static readonly StyleDeclaration<double> CalendarRootGap = Read("calendar-root-gap", LayoutProperties.Gap);
    internal static readonly StyleDeclaration<LayoutLength> CalendarRootHeight = Read("calendar-root-height", LayoutProperties.Height);
    internal static readonly StyleDeclaration<LayoutLength> CalendarRootFlexBasis = Read("calendar-root-flex-basis", LayoutProperties.FlexBasis);
    internal static readonly StyleDeclaration<LayoutLength> CalendarRootMinHeight = Read("calendar-root-min-height", LayoutProperties.MinHeight);
    internal static readonly StyleDeclaration<double> CalendarRootFlexShrink = Read("calendar-root-flex-shrink", LayoutProperties.FlexShrink);
    internal static readonly StyleDeclaration<LayoutDisplay> CalendarRowDisplay = Read("calendar-row-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<FlexDirection> CalendarRowDirection = Read("calendar-row-direction", LayoutProperties.Direction);
    internal static readonly StyleDeclaration<double> CalendarRowGap = Read("calendar-row-gap", LayoutProperties.Gap);
    internal static readonly StyleDeclaration<LayoutLength> CalendarRowHeight = Read("calendar-row-height", LayoutProperties.Height);
    internal static readonly StyleDeclaration<LayoutLength> CalendarRowFlexBasis = Read("calendar-row-flex-basis", LayoutProperties.FlexBasis);
    internal static readonly StyleDeclaration<LayoutLength> CalendarRowMinHeight = Read("calendar-row-min-height", LayoutProperties.MinHeight);
    internal static readonly StyleDeclaration<double> CalendarRowFlexShrink = Read("calendar-row-flex-shrink", LayoutProperties.FlexShrink);
    internal static readonly StyleDeclaration<double> CalendarCellFlexGrow = Read("calendar-cell-flex-grow", LayoutProperties.FlexGrow);
    internal static readonly StyleDeclaration<double> CalendarMonthFlexGrow = Read("calendar-month-flex-grow", LayoutProperties.FlexGrow);
    internal static readonly StyleDeclaration<LayoutLength> CalendarCellFlexBasis = Read("calendar-cell-flex-basis", LayoutProperties.FlexBasis);
    internal static readonly StyleDeclaration<LayoutLength> CalendarCellMinWidth = Read("calendar-cell-min-width", LayoutProperties.MinWidth);
    internal static readonly StyleDeclaration<LayoutDisplay> DatePickerDisplay = Read("date-picker-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<FlexDirection> DatePickerDirection = Read("date-picker-direction", LayoutProperties.Direction);
    internal static readonly StyleDeclaration<LayoutDisplay> StepperDisplay = Read("stepper-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<FlexDirection> StepperDirection = Read("stepper-direction", LayoutProperties.Direction);
    internal static readonly StyleDeclaration<double> StepperEditorFlexGrow = Read("stepper-editor-flex-grow", LayoutProperties.FlexGrow);
    internal static readonly StyleDeclaration<double> StepperEditorFlexShrink = Read("stepper-editor-flex-shrink", LayoutProperties.FlexShrink);
    internal static readonly StyleDeclaration<LayoutLength> StepperEditorMinWidth = Read("stepper-editor-min-width", LayoutProperties.MinWidth);
    internal static readonly StyleDeclaration<LayoutLength> StepperButtonWidth = Read("stepper-button-width", LayoutProperties.Width);
    internal static readonly StyleDeclaration<LayoutLength> StepperButtonMinWidth = Read("stepper-button-min-width", LayoutProperties.MinWidth);
    internal static readonly StyleDeclaration<double> StepperButtonFlexGrow = Read("stepper-button-flex-grow", LayoutProperties.FlexGrow);
    internal static readonly StyleDeclaration<double> StepperButtonFlexShrink = Read("stepper-button-flex-shrink", LayoutProperties.FlexShrink);
    internal static readonly StyleDeclaration<LayoutDisplay> TimePickerDisplay = Read("time-picker-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<FlexDirection> TimePickerDirection = Read("time-picker-direction", LayoutProperties.Direction);
    internal static readonly StyleDeclaration<LayoutLength> TimePickerWidth = Read("time-picker-width", LayoutProperties.Width);
    internal static readonly StyleDeclaration<LayoutLength> TimePickerHeight = Read("time-picker-height", LayoutProperties.Height);
    internal static readonly StyleDeclaration<LayoutLength> TimePickerMinWidth = Read("time-picker-min-width", LayoutProperties.MinWidth);
    internal static readonly StyleDeclaration<LayoutLength> TimePickerMinHeight = Read("time-picker-min-height", LayoutProperties.MinHeight);
    internal static readonly StyleDeclaration<LayoutDisplay> TimePickerColumnDisplay = Read("time-picker-column-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<FlexDirection> TimePickerColumnDirection = Read("time-picker-column-direction", LayoutProperties.Direction);
    internal static readonly StyleDeclaration<LayoutLength> TimePickerColumnWidth = Read("time-picker-column-width", LayoutProperties.Width);
    internal static readonly StyleDeclaration<LayoutLength> TimePickerColumnHeight = Read("time-picker-column-height", LayoutProperties.Height);
    internal static readonly StyleDeclaration<LayoutLength> TimePickerColumnMinWidth = Read("time-picker-column-min-width", LayoutProperties.MinWidth);
    internal static readonly StyleDeclaration<LayoutLength> TimePickerColumnMinHeight = Read("time-picker-column-min-height", LayoutProperties.MinHeight);
    internal static readonly StyleDeclaration<LayoutLength> TimePickerLabelWidth = Read("time-picker-label-width", LayoutProperties.Width);
    internal static readonly StyleDeclaration<LayoutLength> TimePickerLabelHeight = Read("time-picker-label-height", LayoutProperties.Height);
    internal static readonly StyleDeclaration<LayoutLength> TimePickerLabelMinHeight = Read("time-picker-label-min-height", LayoutProperties.MinHeight);
    internal static readonly StyleDeclaration<LayoutLength> TimePickerFieldWidth = Read("time-picker-field-width", LayoutProperties.Width);
    internal static readonly StyleDeclaration<LayoutLength> TimePickerFieldHeight = Read("time-picker-field-height", LayoutProperties.Height);
    internal static readonly StyleDeclaration<LayoutLength> TimePickerFieldMinWidth = Read("time-picker-field-min-width", LayoutProperties.MinWidth);
    internal static readonly StyleDeclaration<LayoutLength> TimePickerFieldMinHeight = Read("time-picker-field-min-height", LayoutProperties.MinHeight);
    internal static readonly StyleDeclaration<LayoutLength> TimePickerEditorHeight = Read("time-picker-editor-height", LayoutProperties.Height);
    internal static readonly StyleDeclaration<LayoutDisplay> ColourPickerDisplay = Read("colour-picker-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<FlexDirection> ColourPickerDirection = Read("colour-picker-direction", LayoutProperties.Direction);
    internal static readonly StyleDeclaration<double> ColourPickerGap = Read("colour-picker-gap", LayoutProperties.Gap);
    internal static readonly StyleDeclaration<LayoutLength> ColourPickerWidth = Read("colour-picker-width", LayoutProperties.Width);
    internal static readonly StyleDeclaration<LayoutLength> ColourPickerMinWidth = Read("colour-picker-min-width", LayoutProperties.MinWidth);
    internal static readonly StyleDeclaration<LayoutDisplay> ColourPickerRowDisplay = Read("colour-picker-row-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<FlexDirection> ColourPickerRowDirection = Read("colour-picker-row-direction", LayoutProperties.Direction);
    internal static readonly StyleDeclaration<FlexAlignItems> ColourPickerRowAlignItems = Read("colour-picker-row-align-items", LayoutProperties.AlignItems);
    internal static readonly StyleDeclaration<double> ColourPickerRowGap = Read("colour-picker-row-gap", LayoutProperties.Gap);
    internal static readonly StyleDeclaration<LayoutLength> ColourPickerRowWidth = Read("colour-picker-row-width", LayoutProperties.Width);
    internal static readonly StyleDeclaration<LayoutLength> ColourPickerRowMinWidth = Read("colour-picker-row-min-width", LayoutProperties.MinWidth);
    internal static readonly StyleDeclaration<LayoutLength> ColourPickerRowHeight = Read("colour-picker-row-height", LayoutProperties.Height);
    internal static readonly StyleDeclaration<LayoutLength> ColourPickerRowMinHeight = Read("colour-picker-row-min-height", LayoutProperties.MinHeight);
    internal static readonly StyleDeclaration<LayoutDisplay> ColourPickerSliderDisplay = Read("colour-picker-slider-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<double> ColourPickerSliderFlexGrow = Read("colour-picker-slider-flex-grow", LayoutProperties.FlexGrow);
    internal static readonly StyleDeclaration<double> ColourPickerSliderFlexShrink = Read("colour-picker-slider-flex-shrink", LayoutProperties.FlexShrink);
    internal static readonly StyleDeclaration<LayoutLength> ColourPickerSliderFlexBasis = Read("colour-picker-slider-flex-basis", LayoutProperties.FlexBasis);
    internal static readonly StyleDeclaration<LayoutLength> ColourPickerSliderMinWidth = Read("colour-picker-slider-min-width", LayoutProperties.MinWidth);
    internal static readonly StyleDeclaration<LayoutLength> ColourPickerSliderHeight = Read("colour-picker-slider-height", LayoutProperties.Height);
    internal static readonly StyleDeclaration<LayoutDisplay> ColourPickerLabelDisplay = Read("colour-picker-label-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<LayoutLength> ColourPickerNameWidth = Read("colour-picker-name-width", LayoutProperties.Width);
    internal static readonly StyleDeclaration<LayoutLength> ColourPickerNameMinWidth = Read("colour-picker-name-min-width", LayoutProperties.MinWidth);
    internal static readonly StyleDeclaration<LayoutLength> ColourPickerValueWidth = Read("colour-picker-value-width", LayoutProperties.Width);
    internal static readonly StyleDeclaration<LayoutLength> ColourPickerValueMinWidth = Read("colour-picker-value-min-width", LayoutProperties.MinWidth);
    internal static readonly StyleDeclaration<LayoutLength> ColourPickerLabelHeight = Read("colour-picker-label-height", LayoutProperties.Height);
    internal static readonly StyleDeclaration<double> ColourPickerLabelFlexGrow = Read("colour-picker-label-flex-grow", LayoutProperties.FlexGrow);
    internal static readonly StyleDeclaration<double> ColourPickerLabelFlexShrink = Read("colour-picker-label-flex-shrink", LayoutProperties.FlexShrink);
    internal static readonly StyleDeclaration<LayoutDisplay> ColourPickerSwatchDisplay = Read("colour-picker-swatch-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<LayoutLength> ColourPickerSwatchWidth = Read("colour-picker-swatch-width", LayoutProperties.Width);
    internal static readonly StyleDeclaration<LayoutLength> ColourPickerSwatchMinWidth = Read("colour-picker-swatch-min-width", LayoutProperties.MinWidth);
    internal static readonly StyleDeclaration<LayoutLength> ColourPickerSwatchHeight = Read("colour-picker-swatch-height", LayoutProperties.Height);
    internal static readonly StyleDeclaration<LayoutLength> ColourPickerSwatchMinHeight = Read("colour-picker-swatch-min-height", LayoutProperties.MinHeight);
    internal static readonly StyleDeclaration<double> ColourPickerSwatchFlexGrow = Read("colour-picker-swatch-flex-grow", LayoutProperties.FlexGrow);
    internal static readonly StyleDeclaration<double> ColourPickerSwatchFlexShrink = Read("colour-picker-swatch-flex-shrink", LayoutProperties.FlexShrink);
    internal static readonly StyleDeclaration<RgbColor> TreeDisclosureForeground = Read("tree-disclosure-foreground", StyleProperties.Color);
    internal static readonly StyleDeclaration<RgbaColor?> TreeDisclosureBackground = Read("tree-disclosure-background", StyleProperties.BackgroundColor);
    internal static readonly StyleDeclaration<RgbColor> TreeDisabledForeground = Read("tree-disabled-foreground", StyleProperties.Color);
    internal static readonly StyleDeclaration<RgbaColor?> TreeDisabledBackground = Read("tree-disabled-background", StyleProperties.BackgroundColor);
    internal static RgbColor SliderTrackColorValue => ReadValue("slider-track-color", StyleProperties.SliderTrackColor);
    internal static RgbColor SliderFocusOutlineColorValue => ReadValue("slider-focus-outline-color", StyleProperties.SliderFocusOutlineColor);
    internal static RgbColor TextEditorFrameColorValue => ReadValue("text-editor-frame-color", StyleProperties.TextEditorFrameColor);
    internal static RgbColor TextEditorFocusFrameColorValue => ReadValue("text-editor-focus-frame-color", StyleProperties.TextEditorFocusFrameColor);
    internal static RgbColor TextEditorSelectionBackgroundColorValue => ReadValue("text-editor-selection-background-color", StyleProperties.TextEditorSelectionBackgroundColor);

    internal static RgbColor Foreground => RootColor.Value.Value;
    internal static double FontSizeFor(Control control) => (control is Label ? LabelFontSize : ControlFontSize).Value.Value;
    internal static double RichTextViewViewportHeight
    {
        get
        {
            LayoutLength height = RichTextViewHeight.Value.Value;
            if (height.Kind != LayoutLengthKind.Pixels || !double.IsFinite(height.Value) || height.Value <= 0)
                throw new InvalidDataException("The compiled RichTextView height must be a positive pixel value.");
            return height.Value;
        }
    }
    internal static RgbaColor? BackgroundFor(Control control) => control switch
    {
        Button button => (button.IsPressed ? ButtonPressedBackground : ButtonNormalBackground).Value.Value,
        ToggleButton toggle => (toggle.IsPressed ? ButtonPressedBackground : ButtonNormalBackground).Value.Value,
        RadioButton => null,
        TextBox => TextBoxBackground.Value.Value,
        TextEditor => TextEditorBackground.Value.Value,
        DropDownList => DropDownListBackground.Value.Value,
        ProgressBar => ProgressBarBackground.Value.Value,
        _ => null
    };
    internal static RgbColor LinkLabelForegroundFor(LinkLabel link) =>
        (ControlEnabledState.IsEnabled(link) ? link.IsPressed ? LinkLabelPressedForeground : LinkLabelNormalForeground : LinkLabelDisabledForeground).Value.Value;

    internal static RgbColor FocusMarkColor => ControlFocusMarkColor.Value.Value;
    internal static RgbColor FocusMarkColorFor(UiElement element) =>
        element.TryGetEffective(LayoutProperties.BorderTopColor, out EffectiveStyle<RgbColor?> edge) &&
        edge.Value is { } authored && edge.Source.Origin is not (StyleOrigin.Framework or StyleOrigin.Inherited or StyleOrigin.Initial)
            ? authored : FocusMarkColor;
    internal static double LinkLabelIdleUnderlineThicknessPixels => Pixels(LinkLabelIdleUnderlineThickness.Value.Value, "link-label-idle-underline-thickness");
    internal static double LinkLabelPressedUnderlineThicknessPixels => Pixels(LinkLabelPressedUnderlineThickness.Value.Value, "link-label-pressed-underline-thickness");
    internal static double ToggleCheckedMarkHeightPixels => Pixels(ToggleCheckedMarkHeight.Value.Value, "toggle-checked-mark-height");
    internal static RgbColor ToggleCheckedDarkMarkInkValue => ToggleCheckedDarkMarkInk.Value.Value;
    internal static RgbColor ToggleCheckedLightMarkInkValue => ToggleCheckedLightMarkInk.Value.Value;
    internal static RgbColor ListViewCheckFocusInkValue => ListViewCheckFocusInk.Value.Value;
    internal static RgbColor SplitterLightMarkInkValue => SplitterLightMarkInk.Value.Value;
    internal static RgbColor SplitterDarkMarkInkValue => SplitterDarkMarkInk.Value.Value;
    internal static ListViewCellInsets ListViewCellInsets => ListViewCellInsetValues;

    internal static ScrollPanelGutterMetrics CaptureScrollPanelGutterMetrics()
    {
        double verticalWidth = ScrollPanelVerticalGutterWidth.Value.Value.Value;
        double horizontalHeight = ScrollPanelHorizontalGutterHeight.Value.Value.Value;
        if (!double.IsFinite(verticalWidth) || verticalWidth <= 0 || !double.IsFinite(horizontalHeight) || horizontalHeight <= 0)
            throw new InvalidDataException("The compiled ScrollPanel gutter metrics must be finite and positive.");
        return new ScrollPanelGutterMetrics(verticalWidth, horizontalHeight);
    }

    private static double Pixels(LayoutLength length, string role) => length.Kind == LayoutLengthKind.Pixels &&
        double.IsFinite(length.Value) && length.Value >= 0
            ? length.Value
            : throw new InvalidDataException($"The compiled framework default '{role}' must be a finite pixel value.");
    private static double Pixels(double value, string role) => double.IsFinite(value) && value >= 0
        ? value
        : throw new InvalidDataException($"The compiled framework default '{role}' must be a finite non-negative value.");
    private static void RequireAuto(StyleDeclaration<LayoutLength> declaration, string role)
    {
        if (declaration.Value.Value.Kind != LayoutLengthKind.Auto)
            throw new InvalidDataException($"The compiled framework default '{role}' must be auto.");
    }
    private static void RequirePixels(StyleDeclaration<LayoutLength> declaration, string role, bool positive)
    {
        LayoutLength value = declaration.Value.Value;
        if (value.Kind != LayoutLengthKind.Pixels || !double.IsFinite(value.Value) || (positive ? value.Value <= 0 : value.Value < 0))
            throw new InvalidDataException($"The compiled framework default '{role}' must be a finite pixel value.");
    }
    private static void RequirePixels(StyleDeclaration<double> declaration, string role, bool positive)
    {
        double value = declaration.Value.Value;
        if (!double.IsFinite(value) || (positive ? value <= 0 : value < 0))
            throw new InvalidDataException($"The compiled framework default '{role}' must be a finite non-negative value.");
    }
    private static void RequireZero(StyleDeclaration<double> declaration, string role)
    {
        if (declaration.Value.Value != 0d)
            throw new InvalidDataException($"The compiled framework default '{role}' must be zero.");
    }
    private static IReadOnlyDictionary<string, IStyleDeclaration> LoadCompiled()
    {
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault();
        var values = new Dictionary<string, IStyleDeclaration>(StringComparer.Ordinal);
        Load("Gubb.Themes.FrameworkDefaults.gubb");
        Load("Gubb.Themes.FrameworkLayoutDefaults.gubb");
        return values;

        void Load(string resourceName)
        {
            using Stream stream = typeof(FrameworkStyleDefaults).Assembly.GetManifestResourceStream(resourceName)
                ?? throw new InvalidOperationException($"The compiled framework defaults resource '{resourceName}' is missing.");
            StyleSheet sheet = CompiledUiLoader.LoadStyleSheet(CompiledUiCodec.Read(stream, registry), registry);
            foreach (StyleRule rule in sheet.Rules)
            {
                if (!rule.SelectorText.StartsWith(".", StringComparison.Ordinal) || rule.SelectorText.Length == 1 || rule.Declarations.Count != 1 ||
                    rule.Declarations[0] is not IStyleDeclaration declaration || declaration.Important)
                    throw new InvalidDataException("A compiled framework defaults stylesheet contains an invalid private rule.");
                if (!values.TryAdd(rule.SelectorText[1..], declaration))
                    throw new InvalidDataException($"The compiled framework defaults stylesheets contain duplicate role '{rule.SelectorText}'.");
            }
        }
    }

    private static StyleDeclaration<T> Read<T>(string role, StyleProperty<T> property)
    {
        if (!Compiled.Value.TryGetValue(role, out IStyleDeclaration? declaration) || declaration is not StyleDeclaration<T> typed ||
            !ReferenceEquals(typed.Property, property) || typed.Value.Keyword is not (StyleKeyword.Value or StyleKeyword.Inherit))
            throw new InvalidDataException($"The compiled framework defaults stylesheet is missing or has an invalid '{role}' value.");
        return typed;
    }

    private static T ReadValue<T>(string role, StyleProperty<T> property) => Read(role, property).Value.Value;
}

internal readonly record struct ListViewCellInsets(double Left, double Right, double Top, double Bottom);
internal readonly record struct ScrollPanelGutterMetrics(double VerticalWidth, double HorizontalHeight);
