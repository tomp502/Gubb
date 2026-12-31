using Gubb.Assets;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Layout;
using Gubb.Ui;

namespace Gubb.Styling;

internal static class FrameworkStyleDefaults
{
    private static readonly Lazy<StyleSheet> CompiledControlDefaults = new(LoadControlDefaults,
        LazyThreadSafetyMode.ExecutionAndPublication);
    private static readonly Lazy<IReadOnlyDictionary<(string Role, IStyleProperty Property), IStyleDeclaration>> Compiled =
        new(LoadCompiled, LazyThreadSafetyMode.ExecutionAndPublication);
    internal static StyleSheet ControlDefaults => CompiledControlDefaults.Value;
    internal static readonly StyleDeclaration<RgbaColor> RootColor = Read("root-color", StyleProperties.Color);
    internal static readonly StyleDeclaration<double> RootFontSize = Read("root-font-size", StyleProperties.FontSize);
    internal static readonly StyleDeclaration<double> LabelFontSize = Read("label-font-size", StyleProperties.FontSize);
    internal static readonly StyleDeclaration<double> ControlFontSize = Read("control-font-size", StyleProperties.FontSize);
    internal static readonly StyleDeclaration<ImageFit> ImageDefaultFit = new(StyleProperties.ObjectFit,
        StyleValue<ImageFit>.From(ImageFit.Contain));
    internal static readonly StyleDeclaration<RgbaColor> DataGridValidationForeground = Read("data-grid-validation-foreground", StyleProperties.Color);
    internal static readonly StyleDeclaration<LayoutLength> DataGridWidth = Read("data-grid-width", LayoutProperties.Width);
    internal static readonly StyleDeclaration<LayoutLength> ListViewWidth = Read("listview-width", LayoutProperties.Width);
    internal static readonly StyleDeclaration<LayoutLength> DataGridRowHeight = Read("data-grid-row-height", StyleProperties.DataGridRowHeight);
    internal static readonly StyleDeclaration<LayoutLength> DataGridHeaderHeight = Read("data-grid-header-height", StyleProperties.DataGridHeaderHeight);
    internal static readonly StyleDeclaration<LayoutLength> DataGridScrollBarThickness = Read("data-grid-scrollbar-thickness", StyleProperties.DataGridScrollBarThickness);
    internal static readonly StyleDeclaration<LayoutLength> DataGridBaselineRowsViewportHeight = Read("data-grid-baseline-rows-viewport-height", StyleProperties.DataGridBaselineRowsViewportHeight);
    internal static readonly StyleDeclaration<LayoutLength> DataGridValidationBandHeight = Read("data-grid-validation-band-height", StyleProperties.DataGridValidationBandHeight);
    internal static readonly StyleDeclaration<LayoutLength> ScrollPanelVerticalGutterWidth = Read("scroll-panel-vertical-gutter-width", LayoutProperties.Width);
    internal static readonly StyleDeclaration<LayoutLength> ScrollPanelHorizontalGutterHeight = Read("scroll-panel-horizontal-gutter-height", LayoutProperties.Height);
    internal static readonly StyleDeclaration<LayoutLength> ScrollBarDefaultTrackWidth = Read("scrollbar-default-track-width", LayoutProperties.Width);
    internal static readonly StyleDeclaration<LayoutLength> ScrollBarDefaultTrackHeight = new(LayoutProperties.Height,
        StyleValue<LayoutLength>.From(ScrollBarDefaultTrackWidth.Value.Value));
    internal static readonly StyleDeclaration<LayoutLength> ScrollPanelVerticalBarMinWidth = Read("scroll-panel-vertical-bar-min-width", LayoutProperties.MinWidth);
    internal static readonly StyleDeclaration<double> ScrollBarMinimumThumbLength = Read("scrollbar-min-thumb-length", StyleProperties.ScrollBarMinimumThumbLength);
    internal static readonly StyleDeclaration<double> TextEditorScrollBarGutterWidth = Read("text-editor-scrollbar-gutter-width", StyleProperties.TextEditorScrollBarGutterWidth);
    internal static readonly StyleDeclaration<double> TextEditorScrollBarSeparatorWidth = Read("text-editor-scrollbar-separator-width", StyleProperties.TextEditorScrollBarSeparatorWidth);
    internal static readonly StyleDeclaration<string?> TextEditorFontFamily = Read("text-editor-font-family", StyleProperties.FontFamily);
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
    internal static readonly StyleDeclaration<ListStyleType> DiscListStyle = Read("disc-list-style", LayoutProperties.ListStyleType);
    internal static readonly StyleDeclaration<ListStyleType> DecimalListStyle = Read("decimal-list-style", LayoutProperties.ListStyleType);
    internal static readonly StyleDeclaration<double> ListPaddingLeft = Read("list-padding-left", LayoutProperties.PaddingLeft);
    internal static readonly StyleDeclaration<RgbaColor?> ButtonNormalBackground = Read("button-normal-background", StyleProperties.BackgroundColor);
    internal static readonly StyleDeclaration<RgbaColor?> ButtonPressedBackground = Read("button-pressed-background", StyleProperties.BackgroundColor);
    internal static readonly StyleDeclaration<BoxShadowList?> PressedButtonInset = Read("pressed-button-inset", StyleProperties.BoxShadow);
    internal static readonly StyleDeclaration<BoxShadowList?> DisabledCheckedToggleInset = Read("disabled-checked-toggle-inset", StyleProperties.BoxShadow);
    internal static readonly StyleDeclaration<TextAlignment> ButtonTextAlignment = Read("button-text-align", StyleProperties.TextAlign);
    internal static readonly StyleDeclaration<RgbaColor> ControlFocusMarkColor = Read("control-focus-mark-color", StyleProperties.Color);
    internal static readonly StyleDeclaration<IconImage?> CheckBoxCheckedMarkImage = Read("checkbox-checked-mark-image", StyleProperties.ChoiceMarkImage);
    internal static readonly StyleDeclaration<IconImage?> RadioButtonCheckedMarkImage = Read("radiobutton-checked-mark-image", StyleProperties.ChoiceMarkImage);
    internal static readonly StyleDeclaration<double> ChoiceMarkerSize = Read("choice-marker-size", StyleProperties.ChoiceMarkerSize);
    internal static readonly StyleDeclaration<double> ChoiceMarkerInset = Read("choice-marker-inset", StyleProperties.ChoiceMarkerInset);
    internal static readonly StyleDeclaration<double> ChoiceMarkerEdge = Read("choice-marker-edge", StyleProperties.ChoiceMarkerEdge);
    internal static readonly StyleDeclaration<double> CheckBoxMarkExtent = Read("checkbox-mark-extent", StyleProperties.CheckBoxMarkExtent);
    internal static readonly StyleDeclaration<double> CheckBoxFocusEdge = Read("checkbox-focus-edge", StyleProperties.CheckBoxFocusEdge);
    internal static readonly StyleDeclaration<RgbColor> CheckBoxFocusFallbackColor = Read("checkbox-focus-fallback-color", StyleProperties.CheckBoxFocusFallbackColor);
    internal static readonly StyleDeclaration<double> RadioButtonMarkExtent = Read("radiobutton-mark-extent", StyleProperties.RadioButtonMarkExtent);
    internal static readonly StyleDeclaration<double> RadioButtonFocusInset = Read("radiobutton-focus-inset", StyleProperties.RadioButtonFocusInset);
    internal static readonly StyleDeclaration<double> RadioButtonFocusEdge = Read("radiobutton-focus-edge", StyleProperties.RadioButtonFocusEdge);
    internal static readonly StyleDeclaration<RgbColor> RadioButtonFocusFallbackColor = Read("radiobutton-focus-fallback-color", StyleProperties.RadioButtonFocusFallbackColor);
    internal static readonly StyleDeclaration<RgbaColor> LinkLabelNormalForeground = Read("link-label-normal-foreground", StyleProperties.Color);
    internal static readonly StyleDeclaration<RgbaColor> LinkLabelPressedForeground = Read("link-label-pressed-foreground", StyleProperties.Color);
    internal static readonly StyleDeclaration<double> LinkLabelIdleUnderlineThickness = Read("link-label-idle-underline-thickness", StyleProperties.LinkLabelIdleUnderlineThickness);
    internal static readonly StyleDeclaration<double> LinkLabelPressedUnderlineThickness = Read("link-label-pressed-underline-thickness", StyleProperties.LinkLabelPressedUnderlineThickness);
    internal static readonly StyleDeclaration<RgbaColor> LinkLabelDisabledForeground = Read("link-label-disabled-foreground", StyleProperties.Color);
    internal static readonly StyleDeclaration<RgbColor> ToggleCheckedDarkMarkInk = Read("toggle-checked-dark-mark-ink", StyleProperties.ToggleCheckedDarkMarkInk);
    internal static readonly StyleDeclaration<RgbColor> ToggleCheckedLightMarkInk = Read("toggle-checked-light-mark-ink", StyleProperties.ToggleCheckedLightMarkInk);
    internal static readonly StyleDeclaration<double> ToggleCheckedMarkHeight = Read("toggle-checked-mark-height", StyleProperties.ToggleCheckedMarkHeight);
    internal static readonly StyleDeclaration<double> TogglePressedMarkFactor = Read("toggle-pressed-mark-factor", StyleProperties.TogglePressedMarkFactor);
    internal static readonly StyleDeclaration<double> TogglePressedStripThickness = Read("toggle-pressed-strip-thickness", StyleProperties.TogglePressedStripThickness);
    internal static readonly StyleDeclaration<double> ToggleFocusInset = Read("toggle-focus-inset", StyleProperties.ToggleFocusInset);
    internal static readonly StyleDeclaration<double> ToggleFocusEdge = Read("toggle-focus-edge", StyleProperties.ToggleFocusEdge);
    internal static readonly StyleDeclaration<double> LinkFocusInset = Read("link-focus-inset", StyleProperties.LinkFocusInset);
    internal static readonly StyleDeclaration<double> LinkFocusEdge = Read("link-focus-edge", StyleProperties.LinkFocusEdge);
    internal static readonly StyleDeclaration<double> DropDownArrowWidth = Read("dropdown-arrow-width", StyleProperties.DropDownArrowWidth);
    internal static readonly StyleDeclaration<double> DropDownTextLeadingInset = Read("dropdown-text-leading-inset", StyleProperties.DropDownTextLeadingInset);
    internal static readonly StyleDeclaration<double> DropDownTextTrailingReserve = Read("dropdown-text-trailing-reserve", StyleProperties.DropDownTextTrailingReserve);
    internal static readonly StyleDeclaration<double> SliderThumbSize = Read("slider-thumb-size", StyleProperties.SliderThumbSize);
    internal static readonly StyleDeclaration<double> SliderTrackThickness = Read("slider-track-thickness", StyleProperties.SliderTrackThickness);
    internal static readonly StyleDeclaration<OutlineStyle?> ControlVisualDefaultsOutline = Read("control-visual-defaults", StyleProperties.Outline);
    internal static readonly StyleDeclaration<double> ControlVisualDefaultsOutlineOffset = Read("control-visual-defaults", StyleProperties.OutlineOffset);
    internal static readonly StyleDeclaration<double> IconSlotWidth = Read("icon-slot-width", StyleProperties.IconSlotWidth);
    internal static readonly StyleDeclaration<double> IconSlotHeight = Read("icon-slot-height", StyleProperties.IconSlotHeight);
    internal static readonly StyleDeclaration<RgbColor?> ProgressBarFillColor = Read("progress-bar-fill-color", StyleProperties.ProgressFillColor);
    internal static readonly StyleDeclaration<RgbaColor> ProgressBarUnresolvedFillColor = Read("progress-bar-unresolved-fill-color", StyleProperties.Color);
    internal static readonly StyleDeclaration<double> ProgressBarRadius = Read("control-visual-defaults", StyleProperties.BorderRadius);
    internal static readonly StyleDeclaration<RgbaColor> ListViewCheckFocusInk = Read("list-view-check-focus-ink", StyleProperties.Color);
    internal static readonly StyleDeclaration<RgbColor> SplitterGripInk = Read("splitter-grip-ink", StyleProperties.SplitterGripInk);
    internal static readonly StyleDeclaration<RgbaColor?> SplitterDividerBackground = Read("control-visual-defaults", StyleProperties.BackgroundColor);
    internal static readonly StyleDeclaration<bool> SplitterGripVisible = Read("splitter-grip-visible", StyleProperties.SplitterGripVisible);
    internal static readonly StyleDeclaration<double> SplitterGripMarkLength = Read("splitter-grip-mark-length", StyleProperties.SplitterGripMarkLength);
    internal static readonly StyleDeclaration<double> SplitterGripMarkThickness = Read("splitter-grip-mark-thickness", StyleProperties.SplitterGripMarkThickness);
    internal static readonly StyleDeclaration<double> SplitterGripMarkGap = Read("splitter-grip-mark-gap", StyleProperties.SplitterGripMarkGap);
    internal static readonly StyleDeclaration<LayoutLength> SplitterDividerThickness = Read("splitter-divider-thickness", LayoutProperties.FlexBasis);
    internal static readonly StyleDeclaration<LayoutLength> SplitterMinimumWidth = Read("splitter-min-width", LayoutProperties.MinWidth);
    internal static readonly StyleDeclaration<LayoutLength> SplitterMinimumHeight = Read("splitter-min-height", LayoutProperties.MinHeight);
    internal static readonly StyleDeclaration<RgbaColor> TabHeaderForeground = Read("tab-header-foreground", StyleProperties.Color);
    internal static readonly StyleDeclaration<RgbaColor?> TabHeaderBackground = Read("tab-header-background", StyleProperties.BackgroundColor);
    internal static readonly StyleDeclaration<RgbaColor> TabSelectedForeground = Read("tab-selected-foreground", StyleProperties.Color);
    internal static readonly StyleDeclaration<RgbaColor?> TabSelectedBackground = Read("tab-selected-background", StyleProperties.BackgroundColor);
    internal static readonly StyleDeclaration<LayoutDisplay> TabViewRootDisplay = Read("tab-view-root-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<FlexDirection> TabViewRootDirection = Read("tab-view-root-direction", LayoutProperties.Direction);
    internal static readonly StyleDeclaration<LayoutDisplay> TabHeaderStripDisplay = Read("tab-header-strip-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<FlexDirection> TabHeaderStripDirection = Read("tab-header-strip-direction", LayoutProperties.Direction);
    internal static readonly StyleDeclaration<double> TabHeaderStripFlexShrink = Read("tab-header-strip-flex-shrink", LayoutProperties.FlexShrink);
    internal static readonly StyleDeclaration<LayoutDisplay> TabHeaderViewportDisplay = Read("tab-header-viewport-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<FlexDirection> TabHeaderViewportDirection = Read("tab-header-viewport-direction", LayoutProperties.Direction);
    internal static readonly StyleDeclaration<LayoutLength> TabHeaderViewportMinWidth = Read("tab-header-viewport-min-width", LayoutProperties.MinWidth);
    internal static readonly StyleDeclaration<OverflowMode> TabHeaderViewportOverflowX = Read("tab-header-viewport-overflow-x", LayoutProperties.OverflowX);
    internal static readonly StyleDeclaration<OverflowMode> TabHeaderViewportOverflowY = Read("tab-header-viewport-overflow-y", LayoutProperties.OverflowY);
    internal static readonly StyleDeclaration<LayoutDisplay> TabHeaderRowDisplay = Read("tab-header-row-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<FlexDirection> TabHeaderRowDirection = Read("tab-header-row-direction", LayoutProperties.Direction);
    internal static readonly StyleDeclaration<double> TabHeaderRowFlexShrink = Read("tab-header-row-flex-shrink", LayoutProperties.FlexShrink);
    internal static readonly StyleDeclaration<double> TabHeaderItemFlexShrink = Read("tab-header-item-flex-shrink", LayoutProperties.FlexShrink);
    internal static readonly StyleDeclaration<LayoutDisplay> TabHeaderSpacerDisplay = Read("tab-header-spacer-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<double> TabHeaderSpacerFlexGrow = Read("tab-header-spacer-flex-grow", LayoutProperties.FlexGrow);
    internal static readonly StyleDeclaration<LayoutLength> TabHeaderSpacerFlexBasis = Read("tab-header-spacer-flex-basis", LayoutProperties.FlexBasis);
    internal static readonly StyleDeclaration<LayoutLength> TabHeaderSpacerMinWidth = Read("tab-header-spacer-min-width", LayoutProperties.MinWidth);
    internal static readonly StyleDeclaration<double> TabOverflowButtonFlexShrink = Read("tab-overflow-button-flex-shrink", LayoutProperties.FlexShrink);
    internal static readonly StyleDeclaration<LayoutBoxSizing> TabOverflowButtonBoxSizing = Read("tab-overflow-button-box-sizing", LayoutProperties.BoxSizing);
    internal static readonly StyleDeclaration<LayoutLength> TabTransferCueBorderBottomWidth = Read("tab-transfer-cue-border-bottom-width", LayoutProperties.BorderBottomWidth);
    internal static readonly StyleDeclaration<LayoutBorderStyle> TabTransferCueBorderBottomStyle = Read("tab-transfer-cue-border-bottom-style", LayoutProperties.BorderBottomStyle);
    internal static readonly StyleDeclaration<RgbaColor?> TabTransferCueBorderBottomColor = Read("tab-transfer-cue-border-bottom-color", LayoutProperties.BorderBottomColor);
    internal static readonly StyleDeclaration<RgbaColor?> TextBoxBackground = Read("text-box-background", StyleProperties.BackgroundColor);
    internal static readonly StyleDeclaration<RgbColor?> TextBoxPlaceholderColor = Read("text-box-placeholder", StyleProperties.TextEditorPlaceholderColor);
    internal static readonly StyleDeclaration<bool> TextBoxPlaceholderItalic = Read("text-box-placeholder", StyleProperties.TextBoxPlaceholderItalic);
    internal static readonly StyleDeclaration<RgbaColor?> TextEditorBackground = Read("text-editor-background", StyleProperties.BackgroundColor);
    internal static readonly StyleDeclaration<RgbaColor?> DropDownListBackground = Read("drop-down-list-background", StyleProperties.BackgroundColor);
    internal static readonly StyleDeclaration<RgbaColor?> StatusBarTopEdgeColor = Read("status-bar-top-edge-color", LayoutProperties.BorderTopColor);
    internal static readonly StyleDeclaration<RgbaColor?> StatusBarBottomEdgeColor = Read("status-bar-bottom-edge-color", LayoutProperties.BorderBottomColor);
    internal static readonly StyleDeclaration<RgbaColor?> StatusBarLeftSeparatorColor = Read("status-bar-left-separator-color", LayoutProperties.BorderLeftColor);
    internal static readonly StyleDeclaration<RgbaColor?> StatusBarRightSeparatorColor = Read("status-bar-right-separator-color", LayoutProperties.BorderRightColor);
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
    internal static readonly StyleDeclaration<LayoutLength> StatusBarBorderTopWidth = Read("status-bar-border-top-width", LayoutProperties.BorderTopWidth);
    internal static readonly StyleDeclaration<LayoutLength> StatusBarBorderRightWidth = Read("status-bar-border-right-width", LayoutProperties.BorderRightWidth);
    internal static readonly StyleDeclaration<LayoutLength> StatusBarBorderBottomWidth = Read("status-bar-border-bottom-width", LayoutProperties.BorderBottomWidth);
    internal static readonly StyleDeclaration<LayoutLength> StatusBarBorderLeftWidth = Read("status-bar-border-left-width", LayoutProperties.BorderLeftWidth);
    internal static readonly StyleDeclaration<LayoutBorderStyle> StatusBarBorderTopStyle = Read("status-bar-border-top-style", LayoutProperties.BorderTopStyle);
    internal static readonly StyleDeclaration<LayoutBorderStyle> StatusBarBorderRightStyle = Read("status-bar-border-right-style", LayoutProperties.BorderRightStyle);
    internal static readonly StyleDeclaration<LayoutBorderStyle> StatusBarBorderBottomStyle = Read("status-bar-border-bottom-style", LayoutProperties.BorderBottomStyle);
    internal static readonly StyleDeclaration<LayoutBorderStyle> StatusBarBorderLeftStyle = Read("status-bar-border-left-style", LayoutProperties.BorderLeftStyle);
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
    internal static readonly StyleDeclaration<RgbColor> BarChartAxisColor = Read("bar-chart-axis-color", StyleProperties.BarChartAxisInk);
    internal static readonly StyleDeclaration<RgbaColor> BarChartSeriesColor = Read("bar-chart-series-color", StyleProperties.Color);
    internal static readonly StyleDeclaration<double> BarChartAxisThickness = Read("bar-chart-axis-thickness", StyleProperties.BarChartAxisThickness);
    internal static readonly StyleDeclaration<double> BarChartValueBand = Read("bar-chart-value-band", StyleProperties.BarChartValueBand);
    internal static readonly StyleDeclaration<double> BarChartLabelBand = Read("bar-chart-label-band", StyleProperties.BarChartLabelBand);
    internal static readonly StyleDeclaration<double> BarChartBandGap = Read("bar-chart-band-gap", StyleProperties.BarChartBandGap);
    internal static readonly StyleDeclaration<double> BarChartBarInset = Read("bar-chart-bar-inset", StyleProperties.BarChartBarInset);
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
    internal static readonly StyleDeclaration<WhiteSpaceMode> GroupBoxCaptionWhiteSpace = Read("group-box-caption-white-space", StyleProperties.WhiteSpace);
    internal static readonly StyleDeclaration<LayoutLength> PropertyGridRowHeight = Read("property-grid-row-height", LayoutProperties.Height);
    internal static readonly StyleDeclaration<LayoutLength> PropertyGridRowMinHeight = Read("property-grid-row-min-height", LayoutProperties.MinHeight);
    internal static readonly StyleDeclaration<double> PropertyGridRowGap = Read("property-grid-row-gap", LayoutProperties.Gap);
    internal static readonly StyleDeclaration<LayoutLength> PropertyGridNameWidth = Read("property-grid-name-width", LayoutProperties.Width);
    internal static readonly StyleDeclaration<LayoutLength> PropertyGridNameMinWidth = Read("property-grid-name-min-width", LayoutProperties.MinWidth);
    internal static readonly StyleDeclaration<LayoutLength> PropertyGridEditorHeight = Read("property-grid-editor-height", LayoutProperties.Height);
    internal static readonly StyleDeclaration<LayoutLength> PropertyGridEditorMinHeight = Read("property-grid-editor-min-height", LayoutProperties.MinHeight);
    internal static readonly StyleDeclaration<LayoutDisplay> ToolBarDisplay = Read("toolbar-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<FlexDirection> ToolBarDirection = Read("toolbar-direction", LayoutProperties.Direction);
    internal static readonly StyleDeclaration<double> ToolBarGap = Read("control-visual-defaults", LayoutProperties.Gap);
    internal static readonly StyleDeclaration<TextAlignment> CalendarPartTextAlignment = Read("control-visual-defaults", StyleProperties.TextAlign);
    internal static readonly StyleDeclaration<double> CalendarDayPaddingLeft = Read("control-visual-defaults", LayoutProperties.PaddingLeft);
    internal static readonly StyleDeclaration<double> CalendarDayPaddingRight = Read("control-visual-defaults", LayoutProperties.PaddingRight);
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
    internal static readonly StyleDeclaration<double> ListBoxRowDecorationPaddingTop = Read("listbox-row-decoration-padding-top", LayoutProperties.PaddingTop);
    internal static readonly StyleDeclaration<double> ListBoxRowDecorationPaddingBottom = Read("listbox-row-decoration-padding-bottom", LayoutProperties.PaddingBottom);
    internal static readonly StyleDeclaration<double> ListBoxRowDecorationMarginTop = Read("listbox-row-decoration-margin-top", LayoutProperties.MarginTop);
    internal static readonly StyleDeclaration<double> ListBoxRowDecorationMarginBottom = Read("listbox-row-decoration-margin-bottom", LayoutProperties.MarginBottom);
    internal static readonly StyleDeclaration<double> TabZeroMarginLeft = Read("tab-zero-margin-left", LayoutProperties.MarginLeft);
    internal static readonly StyleDeclaration<double> TabZeroMarginRight = Read("tab-zero-margin-right", LayoutProperties.MarginRight);
    internal static readonly StyleDeclaration<double> TabZeroMarginTop = Read("tab-zero-margin-top", LayoutProperties.MarginTop);
    internal static readonly StyleDeclaration<double> TabZeroMarginBottom = Read("tab-zero-margin-bottom", LayoutProperties.MarginBottom);
    internal static readonly StyleDeclaration<double> TabZeroPaddingLeft = Read("tab-zero-padding-left", LayoutProperties.PaddingLeft);
    internal static readonly StyleDeclaration<double> TabZeroPaddingRight = Read("tab-zero-padding-right", LayoutProperties.PaddingRight);
    internal static readonly StyleDeclaration<double> TabZeroPaddingTop = Read("tab-zero-padding-top", LayoutProperties.PaddingTop);
    internal static readonly StyleDeclaration<double> TabZeroPaddingBottom = Read("tab-zero-padding-bottom", LayoutProperties.PaddingBottom);
    internal static readonly StyleDeclaration<LayoutLength> TabZeroBorderLeft = Read("tab-zero-border-left", LayoutProperties.BorderLeftWidth);
    internal static readonly StyleDeclaration<LayoutLength> TabZeroBorderRight = Read("tab-zero-border-right", LayoutProperties.BorderRightWidth);
    internal static readonly StyleDeclaration<LayoutLength> TabZeroBorderTop = Read("tab-zero-border-top", LayoutProperties.BorderTopWidth);
    internal static readonly StyleDeclaration<LayoutLength> TabZeroBorderBottom = Read("tab-zero-border-bottom", LayoutProperties.BorderBottomWidth);
    internal static readonly StyleDeclaration<double> TabOverflowMarginLeft = Read("tab-overflow-margin-left", LayoutProperties.MarginLeft);
    internal static readonly StyleDeclaration<double> TabOverflowMarginRight = Read("tab-overflow-margin-right", LayoutProperties.MarginRight);
    internal static readonly StyleDeclaration<double> TabOverflowMarginTop = Read("tab-overflow-margin-top", LayoutProperties.MarginTop);
    internal static readonly StyleDeclaration<double> TabOverflowMarginBottom = Read("tab-overflow-margin-bottom", LayoutProperties.MarginBottom);
    internal static readonly StyleDeclaration<IconImage?> ListBoxFileImage = Read("listbox-file-image", StyleProperties.ListBoxFileImage);
    internal static readonly StyleDeclaration<IconImage?> ListBoxFolderImage = Read("listbox-folder-image", StyleProperties.ListBoxFolderImage);
    internal static readonly StyleDeclaration<double> ListBoxRowIconLeading = Read("listbox-row-icon-leading", StyleProperties.ListBoxRowIconLeading);
    internal static readonly StyleDeclaration<double> ListBoxRowIconSize = Read("listbox-row-icon-size", StyleProperties.ListBoxRowIconSize);
    internal static readonly StyleDeclaration<double> ListBoxRowTextOffset = Read("listbox-row-text-offset", StyleProperties.ListBoxRowTextOffset);
    internal static readonly StyleDeclaration<TextAlignment> ListBoxRowTextAlignment = Read("listbox-row-text-align", StyleProperties.TextAlign);
    internal static readonly StyleDeclaration<ControlAppearance> ListBoxRowAppearance = Read("listbox-row-appearance", StyleProperties.Appearance);
    internal static readonly StyleDeclaration<double> ListBoxRowBorderRadius = Read("listbox-row-border-radius", StyleProperties.BorderRadius);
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
    internal static readonly StyleDeclaration<double> ListViewCellInsetTop = Read("listview-cell-inset-top", StyleProperties.ListViewCellInsetTop);
    internal static readonly StyleDeclaration<double> ListViewCellInsetRight = Read("listview-cell-inset-right", StyleProperties.ListViewCellInsetRight);
    internal static readonly StyleDeclaration<double> ListViewCellInsetBottom = Read("listview-cell-inset-bottom", StyleProperties.ListViewCellInsetBottom);
    internal static readonly StyleDeclaration<double> ListViewCellInsetLeft = Read("listview-cell-inset-left", StyleProperties.ListViewCellInsetLeft);
    internal static readonly StyleDeclaration<LayoutLength> TabOverflowButtonWidth = Read("tab-overflow-button-width", LayoutProperties.Width);
    internal static readonly StyleDeclaration<LayoutLength> TabOverflowButtonBasis = Read("tab-overflow-button-basis", LayoutProperties.FlexBasis);
    internal static readonly StyleDeclaration<double> TabPageWrapperFlexGrow = Read("tab-page-wrapper-flex-grow", LayoutProperties.FlexGrow);
    internal static readonly StyleDeclaration<LayoutLength> TabPageWrapperFlexBasis = Read("tab-page-wrapper-flex-basis", LayoutProperties.FlexBasis);
    internal static readonly StyleDeclaration<LayoutLength> TabPageWrapperMinHeight = Read("tab-page-wrapper-min-height", LayoutProperties.MinHeight);
    internal static readonly StyleDeclaration<double> TabChromeBorderRadius = Read("tab-chrome-border-radius", StyleProperties.BorderRadius);
    internal static readonly StyleDeclaration<LayoutLength> TabPageWrapperBorderTopWidth = Read("tab-page-wrapper-border", LayoutProperties.BorderTopWidth);
    internal static readonly StyleDeclaration<LayoutLength> TabPageWrapperBorderRightWidth = Read("tab-page-wrapper-border", LayoutProperties.BorderRightWidth);
    internal static readonly StyleDeclaration<LayoutLength> TabPageWrapperBorderBottomWidth = Read("tab-page-wrapper-border", LayoutProperties.BorderBottomWidth);
    internal static readonly StyleDeclaration<LayoutLength> TabPageWrapperBorderLeftWidth = Read("tab-page-wrapper-border", LayoutProperties.BorderLeftWidth);
    internal static readonly StyleDeclaration<LayoutBorderStyle> TabPageWrapperBorderTopStyle = Read("tab-page-wrapper-border", LayoutProperties.BorderTopStyle);
    internal static readonly StyleDeclaration<LayoutBorderStyle> TabPageWrapperBorderRightStyle = Read("tab-page-wrapper-border", LayoutProperties.BorderRightStyle);
    internal static readonly StyleDeclaration<LayoutBorderStyle> TabPageWrapperBorderBottomStyle = Read("tab-page-wrapper-border", LayoutProperties.BorderBottomStyle);
    internal static readonly StyleDeclaration<LayoutBorderStyle> TabPageWrapperBorderLeftStyle = Read("tab-page-wrapper-border", LayoutProperties.BorderLeftStyle);
    internal static readonly StyleDeclaration<RgbaColor?> TabPageWrapperBorderTopColor = Read("tab-page-wrapper-border", LayoutProperties.BorderTopColor);
    internal static readonly StyleDeclaration<RgbaColor?> TabPageWrapperBorderRightColor = Read("tab-page-wrapper-border", LayoutProperties.BorderRightColor);
    internal static readonly StyleDeclaration<RgbaColor?> TabPageWrapperBorderBottomColor = Read("tab-page-wrapper-border", LayoutProperties.BorderBottomColor);
    internal static readonly StyleDeclaration<RgbaColor?> TabPageWrapperBorderLeftColor = Read("tab-page-wrapper-border", LayoutProperties.BorderLeftColor);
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
    internal static readonly StyleDeclaration<double> MessageDialogShellPaddingLeft = Read("message-dialog-shell-padding-left", LayoutProperties.PaddingLeft);
    internal static readonly StyleDeclaration<double> MessageDialogShellPaddingRight = Read("message-dialog-shell-padding-right", LayoutProperties.PaddingRight);
    internal static readonly StyleDeclaration<double> MessageDialogShellPaddingTop = Read("message-dialog-shell-padding-top", LayoutProperties.PaddingTop);
    internal static readonly StyleDeclaration<double> MessageDialogShellPaddingBottom = Read("message-dialog-shell-padding-bottom", LayoutProperties.PaddingBottom);
    internal static readonly StyleDeclaration<double> MessageDialogShellGap = Read("message-dialog-shell-gap", LayoutProperties.Gap);
    internal static readonly StyleDeclaration<LayoutLength> MessageDialogShellMinWidth = Read("message-dialog-shell-min-width", LayoutProperties.MinWidth);
    internal static readonly StyleDeclaration<LayoutLength> MessageDialogMessageMinHeight = Read("message-dialog-message-min-height", LayoutProperties.MinHeight);
    internal static readonly StyleDeclaration<double> MessageDialogActionsGap = Read("message-dialog-actions-gap", LayoutProperties.Gap);
    internal static readonly StyleDeclaration<FlexJustifyContent> MessageDialogActionsJustifyContent = Read("message-dialog-actions-justify-content", LayoutProperties.JustifyContent);
    internal static readonly StyleDeclaration<LayoutLength> MessageDialogActionWidth = Read("message-dialog-action-width", LayoutProperties.Width);
    internal static readonly StyleDeclaration<LayoutLength> MessageDialogActionHeight = Read("message-dialog-action-height", LayoutProperties.Height);
    internal static readonly StyleDeclaration<double> MessageDialogActionFlexShrink = Read("message-dialog-action-flex-shrink", LayoutProperties.FlexShrink);
    internal static readonly StyleDeclaration<LayoutBoxSizing> MessageDialogActionBoxSizing = Read("message-dialog-action-box-sizing", LayoutProperties.BoxSizing);
    internal static readonly StyleDeclaration<double> MessageDialogActionMarginLeft = Read("message-dialog-action-margin-left", LayoutProperties.MarginLeft);
    internal static readonly StyleDeclaration<double> MessageDialogActionMarginRight = Read("message-dialog-action-margin-right", LayoutProperties.MarginRight);
    internal static readonly StyleDeclaration<double> MessageDialogActionMarginTop = Read("message-dialog-action-margin-top", LayoutProperties.MarginTop);
    internal static readonly StyleDeclaration<double> MessageDialogActionMarginBottom = Read("message-dialog-action-margin-bottom", LayoutProperties.MarginBottom);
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
        RequirePixels(ScrollBarDefaultTrackWidth, "scrollbar-default-track-width", positive: true);
        RequirePixels(ScrollBarMinimumThumbLength, "scrollbar-min-thumb-length", positive: true);
        RequirePixels(TextEditorScrollBarGutterWidth, "text-editor-scrollbar-gutter-width", positive: true);
        RequirePixels(TextEditorScrollBarSeparatorWidth, "text-editor-scrollbar-separator-width", positive: true);
        RequireAuto(ListBoxViewportWidth, "listbox-viewport-width");
        RequirePixels(ListBoxViewportHeight, "listbox-viewport-height", positive: true);
        RequirePixels(ListBoxRowMinWidth, "listbox-row-min-width", positive: true);
        RequirePixels(TreeCaptionMinWidth, "tree-caption-min-width", positive: true);
        RequirePixels(TreeDisclosureWidth, "tree-disclosure-width", positive: true);
        RequirePixels(TreeDisclosureHeight, "tree-disclosure-height", positive: true);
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
        if (TabViewRootDisplay.Value.Value != LayoutDisplay.Flex || TabHeaderStripDisplay.Value.Value != LayoutDisplay.Flex ||
            TabHeaderViewportDisplay.Value.Value != LayoutDisplay.Flex || TabHeaderRowDisplay.Value.Value != LayoutDisplay.Flex ||
            TabHeaderSpacerDisplay.Value.Value != LayoutDisplay.Block ||
            TabViewRootDirection.Value.Value != FlexDirection.Column || TabHeaderStripDirection.Value.Value != FlexDirection.Row ||
            TabHeaderViewportDirection.Value.Value != FlexDirection.Row || TabHeaderRowDirection.Value.Value != FlexDirection.Row ||
            TabHeaderViewportOverflowX.Value.Value != OverflowMode.Auto || TabHeaderViewportOverflowY.Value.Value != OverflowMode.Auto ||
            TabOverflowButtonBoxSizing.Value.Value != LayoutBoxSizing.BorderBox)
            throw new InvalidDataException("The compiled TabView arrangement defaults are invalid.");
        RequireZero(TabHeaderStripFlexShrink, "tab-header-strip-flex-shrink");
        RequireZero(TabHeaderRowFlexShrink, "tab-header-row-flex-shrink");
        RequireZero(TabHeaderItemFlexShrink, "tab-header-item-flex-shrink");
        RequireZero(TabOverflowButtonFlexShrink, "tab-overflow-button-flex-shrink");
        if (TabHeaderSpacerFlexGrow.Value.Value != 1d)
            throw new InvalidDataException("The compiled TabView header spacer must grow to fill the trailing strip space.");
        RequirePixels(TabHeaderViewportMinWidth, "tab-header-viewport-min-width", positive: false);
        RequirePixels(TabHeaderSpacerMinWidth, "tab-header-spacer-min-width", positive: false);
        RequirePixels(TabHeaderSpacerFlexBasis, "tab-header-spacer-flex-basis", positive: false);
        RequireZero(TabZeroMarginLeft, "tab-zero-margin-left");
        RequireZero(TabZeroMarginRight, "tab-zero-margin-right");
        RequireZero(TabZeroMarginTop, "tab-zero-margin-top");
        RequireZero(TabZeroMarginBottom, "tab-zero-margin-bottom");
        RequireZero(TabZeroPaddingLeft, "tab-zero-padding-left");
        RequireZero(TabZeroPaddingRight, "tab-zero-padding-right");
        RequireZero(TabZeroPaddingTop, "tab-zero-padding-top");
        RequireZero(TabZeroPaddingBottom, "tab-zero-padding-bottom");
        RequirePixels(TabZeroBorderLeft, "tab-zero-border-left", positive: false);
        RequirePixels(TabZeroBorderRight, "tab-zero-border-right", positive: false);
        RequirePixels(TabZeroBorderTop, "tab-zero-border-top", positive: false);
        RequirePixels(TabZeroBorderBottom, "tab-zero-border-bottom", positive: false);
        RequireZero(TabOverflowMarginLeft, "tab-overflow-margin-left");
        RequireZero(TabOverflowMarginRight, "tab-overflow-margin-right");
        RequireZero(TabOverflowMarginTop, "tab-overflow-margin-top");
        RequireZero(TabOverflowMarginBottom, "tab-overflow-margin-bottom");
        ListViewCellInsetValues = new(
            Pixels(ListViewCellInsetLeft.Value.Value, "listview-cell-inset-left"),
            Pixels(ListViewCellInsetRight.Value.Value, "listview-cell-inset-right"),
            Pixels(ListViewCellInsetTop.Value.Value, "listview-cell-inset-top"),
            Pixels(ListViewCellInsetBottom.Value.Value, "listview-cell-inset-bottom"));
        Pixels(ListBoxRowIconLeading.Value.Value, "listbox-row-icon-leading");
        Pixels(ListBoxRowIconSize.Value.Value, "listbox-row-icon-size");
        Pixels(ListBoxRowTextOffset.Value.Value, "listbox-row-text-offset");
    }
    internal static readonly StyleDeclaration<RgbaColor?> ProgressBarBackground = Read("progress-bar-background", StyleProperties.BackgroundColor);
    internal static readonly StyleDeclaration<RgbaColor> TreeCaptionForeground = Read("tree-caption-foreground", StyleProperties.Color);
    internal static readonly StyleDeclaration<RgbaColor?> TreeCaptionBackground = Read("tree-caption-background", StyleProperties.BackgroundColor);
    internal static readonly StyleDeclaration<RgbaColor> TreeSelectedForeground = Read("tree-selected-foreground", StyleProperties.Color);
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
    internal static readonly StyleDeclaration<double> StepperEditorFlexGrow = Read("stepper-editor-geometry", LayoutProperties.FlexGrow);
    internal static readonly StyleDeclaration<double> StepperEditorFlexShrink = Read("stepper-editor-geometry", LayoutProperties.FlexShrink);
    internal static readonly StyleDeclaration<LayoutLength> StepperEditorMinWidth = Read("stepper-editor-geometry", LayoutProperties.MinWidth);
    internal static readonly StyleDeclaration<LayoutLength> StepperEditorHeight = Read("stepper-editor-geometry", LayoutProperties.Height);
    internal static readonly StyleDeclaration<LayoutBoxSizing> StepperEditorBoxSizing = Read("stepper-editor-geometry", LayoutProperties.BoxSizing);
    internal static readonly StyleDeclaration<double> StepperEditorPaddingTop = Read("stepper-editor-geometry", LayoutProperties.PaddingTop);
    internal static readonly StyleDeclaration<double> StepperEditorPaddingRight = Read("stepper-editor-geometry", LayoutProperties.PaddingRight);
    internal static readonly StyleDeclaration<double> StepperEditorPaddingBottom = Read("stepper-editor-geometry", LayoutProperties.PaddingBottom);
    internal static readonly StyleDeclaration<double> StepperEditorPaddingLeft = Read("stepper-editor-geometry", LayoutProperties.PaddingLeft);
    internal static readonly StyleDeclaration<LayoutLength> StepperEditorBorderTopWidth = Read("stepper-editor-geometry", LayoutProperties.BorderTopWidth);
    internal static readonly StyleDeclaration<LayoutLength> StepperEditorBorderRightWidth = Read("stepper-editor-geometry", LayoutProperties.BorderRightWidth);
    internal static readonly StyleDeclaration<LayoutLength> StepperEditorBorderBottomWidth = Read("stepper-editor-geometry", LayoutProperties.BorderBottomWidth);
    internal static readonly StyleDeclaration<LayoutLength> StepperEditorBorderLeftWidth = Read("stepper-editor-geometry", LayoutProperties.BorderLeftWidth);
    internal static readonly StyleDeclaration<LayoutBorderStyle> StepperEditorBorderTopStyle = Read("stepper-editor-geometry", LayoutProperties.BorderTopStyle);
    internal static readonly StyleDeclaration<LayoutBorderStyle> StepperEditorBorderRightStyle = Read("stepper-editor-geometry", LayoutProperties.BorderRightStyle);
    internal static readonly StyleDeclaration<LayoutBorderStyle> StepperEditorBorderBottomStyle = Read("stepper-editor-geometry", LayoutProperties.BorderBottomStyle);
    internal static readonly StyleDeclaration<LayoutBorderStyle> StepperEditorBorderLeftStyle = Read("stepper-editor-geometry", LayoutProperties.BorderLeftStyle);
    internal static readonly StyleDeclaration<double> StepperEditorBorderRadius = Read("stepper-editor-geometry", StyleProperties.BorderRadius);
    internal static readonly StyleDeclaration<LayoutLength> StepperButtonWidth = Read("stepper-button-geometry", LayoutProperties.Width);
    internal static readonly StyleDeclaration<LayoutLength> StepperButtonMinWidth = Read("stepper-button-geometry", LayoutProperties.MinWidth);
    internal static readonly StyleDeclaration<double> StepperButtonFlexGrow = Read("stepper-button-geometry", LayoutProperties.FlexGrow);
    internal static readonly StyleDeclaration<double> StepperButtonFlexShrink = Read("stepper-button-geometry", LayoutProperties.FlexShrink);
    internal static readonly StyleDeclaration<LayoutLength> StepperButtonHeight = Read("stepper-button-geometry", LayoutProperties.Height);
    internal static readonly StyleDeclaration<LayoutBoxSizing> StepperButtonBoxSizing = Read("stepper-button-geometry", LayoutProperties.BoxSizing);
    internal static readonly StyleDeclaration<double> StepperButtonPaddingTop = Read("stepper-button-geometry", LayoutProperties.PaddingTop);
    internal static readonly StyleDeclaration<double> StepperButtonPaddingRight = Read("stepper-button-geometry", LayoutProperties.PaddingRight);
    internal static readonly StyleDeclaration<double> StepperButtonPaddingBottom = Read("stepper-button-geometry", LayoutProperties.PaddingBottom);
    internal static readonly StyleDeclaration<double> StepperButtonPaddingLeft = Read("stepper-button-geometry", LayoutProperties.PaddingLeft);
    internal static readonly StyleDeclaration<LayoutLength> StepperButtonBorderTopWidth = Read("stepper-button-geometry", LayoutProperties.BorderTopWidth);
    internal static readonly StyleDeclaration<LayoutLength> StepperButtonBorderRightWidth = Read("stepper-button-geometry", LayoutProperties.BorderRightWidth);
    internal static readonly StyleDeclaration<LayoutLength> StepperButtonBorderBottomWidth = Read("stepper-button-geometry", LayoutProperties.BorderBottomWidth);
    internal static readonly StyleDeclaration<LayoutLength> StepperButtonBorderLeftWidth = Read("stepper-button-geometry", LayoutProperties.BorderLeftWidth);
    internal static readonly StyleDeclaration<LayoutBorderStyle> StepperButtonBorderTopStyle = Read("stepper-button-geometry", LayoutProperties.BorderTopStyle);
    internal static readonly StyleDeclaration<LayoutBorderStyle> StepperButtonBorderRightStyle = Read("stepper-button-geometry", LayoutProperties.BorderRightStyle);
    internal static readonly StyleDeclaration<LayoutBorderStyle> StepperButtonBorderBottomStyle = Read("stepper-button-geometry", LayoutProperties.BorderBottomStyle);
    internal static readonly StyleDeclaration<LayoutBorderStyle> StepperButtonBorderLeftStyle = Read("stepper-button-geometry", LayoutProperties.BorderLeftStyle);
    internal static readonly StyleDeclaration<double> StepperButtonBorderRadius = Read("stepper-button-geometry", StyleProperties.BorderRadius);
    internal static readonly StyleDeclaration<CssArtworkImage?> StepperIncrementArtwork = Read("stepper-increment-artwork", StyleProperties.ButtonArtworkImage);
    internal static readonly StyleDeclaration<CssArtworkImage?> StepperDecrementArtwork = Read("stepper-decrement-artwork", StyleProperties.ButtonArtworkImage);
    internal static readonly StyleDeclaration<CssArtworkImage?> StepperPreviousArtwork = Read("stepper-previous-artwork", StyleProperties.ButtonArtworkImage);
    internal static readonly StyleDeclaration<CssArtworkImage?> StepperNextArtwork = Read("stepper-next-artwork", StyleProperties.ButtonArtworkImage);
    internal static readonly StyleDeclaration<double> StepperArtworkSlotWidth = Read("stepper-button-geometry", StyleProperties.IconSlotWidth);
    internal static readonly StyleDeclaration<double> StepperArtworkSlotHeight = Read("stepper-button-geometry", StyleProperties.IconSlotHeight);
    internal static readonly StyleDeclaration<LayoutDisplay> TimePickerDisplay = Read("time-picker-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<FlexDirection> TimePickerDirection = Read("time-picker-direction", LayoutProperties.Direction);
    internal static readonly StyleDeclaration<LayoutLength> TimePickerWidth = Read("time-picker-width", LayoutProperties.Width);
    internal static readonly StyleDeclaration<LayoutLength> TimePickerMinutesWidth = Read("time-picker-minutes-width", LayoutProperties.Width);
    internal static readonly StyleDeclaration<LayoutLength> TimePickerHeight = Read("time-picker-height", LayoutProperties.Height);
    internal static readonly StyleDeclaration<LayoutLength> TimePickerMinWidth = Read("time-picker-min-width", LayoutProperties.MinWidth);
    internal static readonly StyleDeclaration<LayoutLength> TimePickerMinutesMinWidth = Read("time-picker-minutes-min-width", LayoutProperties.MinWidth);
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
    internal static readonly StyleDeclaration<LayoutLength> ColourPickerHexEditorHeight = Read("colour-picker-hex-editor-height", LayoutProperties.Height);
    internal static readonly StyleDeclaration<double> ColourPickerLabelFlexGrow = Read("colour-picker-label-flex-grow", LayoutProperties.FlexGrow);
    internal static readonly StyleDeclaration<double> ColourPickerLabelFlexShrink = Read("colour-picker-label-flex-shrink", LayoutProperties.FlexShrink);
    internal static readonly StyleDeclaration<LayoutDisplay> ColourPickerSwatchDisplay = Read("colour-picker-swatch-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<LayoutLength> ColourPickerSwatchWidth = Read("colour-picker-swatch-width", LayoutProperties.Width);
    internal static readonly StyleDeclaration<LayoutLength> ColourPickerSwatchMinWidth = Read("colour-picker-swatch-min-width", LayoutProperties.MinWidth);
    internal static readonly StyleDeclaration<LayoutLength> ColourPickerSwatchHeight = Read("colour-picker-swatch-height", LayoutProperties.Height);
    internal static readonly StyleDeclaration<LayoutLength> ColourPickerSwatchMinHeight = Read("colour-picker-swatch-min-height", LayoutProperties.MinHeight);
    internal static readonly StyleDeclaration<double> ColourPickerSwatchFlexGrow = Read("colour-picker-swatch-flex-grow", LayoutProperties.FlexGrow);
    internal static readonly StyleDeclaration<double> ColourPickerSwatchFlexShrink = Read("colour-picker-swatch-flex-shrink", LayoutProperties.FlexShrink);
    internal static readonly StyleDeclaration<RgbaColor> TreeDisclosureForeground = Read("tree-disclosure-foreground", StyleProperties.Color);
    internal static readonly StyleDeclaration<RgbaColor?> TreeDisclosureBackground = Read("tree-disclosure-background", StyleProperties.BackgroundColor);
    internal static readonly StyleDeclaration<LayoutLength> TreeDisclosureWidth = Read("tree-disclosure-width", LayoutProperties.Width);
    internal static readonly StyleDeclaration<LayoutLength> TreeDisclosureHeight = Read("tree-disclosure-height", LayoutProperties.Height);
    internal static readonly StyleDeclaration<LayoutLength> TreeViewViewportHeight = Read("tree-viewport-height", LayoutProperties.Height);
    internal static readonly StyleDeclaration<double> TreeViewViewportPaddingTop = Read("tree-viewport-padding-top", LayoutProperties.PaddingTop);
    internal static readonly StyleDeclaration<double> TreeViewViewportPaddingRight = Read("tree-viewport-padding-right", LayoutProperties.PaddingRight);
    internal static readonly StyleDeclaration<double> TreeViewViewportPaddingBottom = Read("tree-viewport-padding-bottom", LayoutProperties.PaddingBottom);
    internal static readonly StyleDeclaration<double> TreeViewViewportPaddingLeft = Read("tree-viewport-padding-left", LayoutProperties.PaddingLeft);
    internal static readonly StyleDeclaration<PositionMode> ExpanderHeaderPosition = Read("expander-header-position", LayoutProperties.Position);
    internal static readonly StyleDeclaration<LayoutDisplay> ExpanderHeaderButtonDisplay = Read("expander-header-button-display", LayoutProperties.Display);
    internal static readonly StyleDeclaration<LayoutLength> ExpanderHeaderButtonWidth = Read("expander-header-button-width", LayoutProperties.Width);
    internal static readonly StyleDeclaration<LayoutLength> ExpanderHeaderButtonMinHeight = Read("expander-header-button-min-height", LayoutProperties.MinHeight);
    internal static readonly StyleDeclaration<LayoutBoxSizing> ExpanderHeaderButtonBoxSizing = Read("expander-header-button-box-sizing", LayoutProperties.BoxSizing);
    internal static readonly StyleDeclaration<double> ExpanderHeaderButtonPaddingLeft = Read("expander-header-button-padding-left", LayoutProperties.PaddingLeft);
    internal static readonly StyleDeclaration<double> ExpanderHeaderButtonMarginLeft = Read("expander-header-button-margin-left", LayoutProperties.MarginLeft);
    internal static readonly StyleDeclaration<double> ExpanderHeaderButtonMarginRight = Read("expander-header-button-margin-right", LayoutProperties.MarginRight);
    internal static readonly StyleDeclaration<double> ExpanderHeaderButtonMarginTop = Read("expander-header-button-margin-top", LayoutProperties.MarginTop);
    internal static readonly StyleDeclaration<double> ExpanderHeaderButtonMarginBottom = Read("expander-header-button-margin-bottom", LayoutProperties.MarginBottom);
    internal static readonly StyleDeclaration<PositionMode> ExpanderMarkerPosition = Read("expander-marker-position", LayoutProperties.Position);
    internal static readonly StyleDeclaration<LayoutInset> ExpanderMarkerTop = Read("expander-marker-top", LayoutProperties.Top);
    internal static readonly StyleDeclaration<LayoutInset> ExpanderMarkerLeft = Read("expander-marker-left", LayoutProperties.Left);
    internal static readonly StyleDeclaration<LayoutLength> ExpanderMarkerWidth = Read("expander-marker-width", LayoutProperties.Width);
    internal static readonly StyleDeclaration<LayoutLength> ExpanderMarkerHeight = Read("expander-marker-height", LayoutProperties.Height);
    internal static readonly StyleDeclaration<LayoutLength> FileBrowserEntriesBandMinHeight = Read("file-browser-entries-band-min-height", LayoutProperties.MinHeight);
    internal static readonly StyleDeclaration<LayoutLength> FileBrowserEntriesScrollBarWidth = Read("file-browser-entries-scrollbar-width", LayoutProperties.Width);
    internal static readonly StyleDeclaration<WhiteSpaceMode> MessageDialogBodyWhiteSpace = Read("message-dialog-body-white-space", StyleProperties.WhiteSpace);
    internal static readonly StyleDeclaration<OverflowWrapMode> MessageDialogBodyOverflowWrap = Read("message-dialog-body-overflow-wrap", StyleProperties.OverflowWrap);
    internal static readonly StyleDeclaration<FontWeight> MessageDialogCueFontWeight = Read("message-dialog-cue-font-weight", StyleProperties.FontWeight);
    internal static readonly StyleDeclaration<LayoutLength> PromptCardMaxWidth = Read("prompt-card-max-width", LayoutProperties.MaxWidth);
    internal static readonly StyleDeclaration<double> PromptCardPaddingLeft = Read("prompt-card-padding-left", LayoutProperties.PaddingLeft);
    internal static readonly StyleDeclaration<double> PromptCardPaddingRight = Read("prompt-card-padding-right", LayoutProperties.PaddingRight);
    internal static readonly StyleDeclaration<double> PromptCardPaddingTop = Read("prompt-card-padding-top", LayoutProperties.PaddingTop);
    internal static readonly StyleDeclaration<double> PromptCardPaddingBottom = Read("prompt-card-padding-bottom", LayoutProperties.PaddingBottom);
    internal static readonly StyleDeclaration<double> PromptMessageFontSize = Read("prompt-message-font-size", StyleProperties.FontSize);
    internal static readonly StyleDeclaration<double> PromptActionsGap = Read("prompt-actions-gap", LayoutProperties.Gap);
    internal static readonly StyleDeclaration<FlexJustifyContent> PromptActionsJustifyContent = Read("prompt-actions-justify-content", LayoutProperties.JustifyContent);
    internal static readonly StyleDeclaration<CssArtworkImage?> TreeDisclosureImage = Read("tree-disclosure", StyleProperties.ButtonArtworkImage);
    internal static readonly StyleDeclaration<CssArtworkImage?> TreeDisclosureExpandedImage = Read("tree-disclosure-expanded", StyleProperties.ButtonArtworkImage);
    internal static readonly StyleDeclaration<CssArtworkImage?> ComboBoxDisclosureArtwork = Read("combo-box-disclosure", StyleProperties.ButtonArtworkImage);
    internal static readonly StyleDeclaration<CssArtworkImage?> FileBrowserUpArtwork = Read("file-browser-up-artwork", StyleProperties.ButtonArtworkImage);
    internal static readonly StyleDeclaration<CssArtworkImage?> FileBrowserGoArtwork = Read("file-browser-go-artwork", StyleProperties.ButtonArtworkImage);
    internal static readonly StyleDeclaration<double> ComboBoxDisclosureSlotWidth = Read("combo-box-disclosure-slot-width", StyleProperties.IconSlotWidth);
    internal static readonly StyleDeclaration<double> ComboBoxDisclosureSlotHeight = Read("combo-box-disclosure-slot-height", StyleProperties.IconSlotHeight);
    internal static readonly StyleDeclaration<double> TabArtworkSlotWidth = Read("tab-artwork-slot", StyleProperties.IconSlotWidth);
    internal static readonly StyleDeclaration<double> TabArtworkSlotHeight = Read("tab-artwork-slot", StyleProperties.IconSlotHeight);
    internal static readonly StyleDeclaration<RgbColor> PreviewSelectionColor = Read("designer-preview", StyleProperties.PreviewSelectionColor);
    internal static readonly StyleDeclaration<double> PreviewSelectionThickness = Read("designer-preview", StyleProperties.PreviewSelectionThickness);
    internal static readonly StyleDeclaration<RgbColor> PreviewInsertionColor = Read("designer-preview", StyleProperties.PreviewInsertionColor);
    internal static readonly StyleDeclaration<double> PreviewInsertionThickness = Read("designer-preview", StyleProperties.PreviewInsertionThickness);
    internal static readonly StyleDeclaration<double> PreviewInsertionArmLength = Read("designer-preview", StyleProperties.PreviewInsertionArmLength);
    internal static readonly StyleDeclaration<double> PreviewInsertionBracketHeight = Read("designer-preview", StyleProperties.PreviewInsertionBracketHeight);
    internal static readonly StyleDeclaration<RgbColor> PreviewDesignerContrastColor = Read("designer-preview", StyleProperties.PreviewDesignerContrastColor);
    internal static readonly StyleDeclaration<double> PreviewDesignerOutlineThickness = Read("designer-preview", StyleProperties.PreviewDesignerOutlineThickness);
    internal static readonly StyleDeclaration<double> PreviewDesignerInset = Read("designer-preview", StyleProperties.PreviewDesignerInset);
    internal static readonly StyleDeclaration<double> PreviewDesignerLineInset = Read("designer-preview", StyleProperties.PreviewDesignerLineInset);
    internal static readonly StyleDeclaration<CssArtworkImage?> TabCloseButtonArtwork = Read("tab-close-button", StyleProperties.ButtonArtworkImage);
    internal static readonly StyleDeclaration<CssArtworkImage?> TabNewButtonArtwork = Read("gubb-tab-new-button", StyleProperties.ButtonArtworkImage);
    internal static readonly StyleDeclaration<CssArtworkImage?> TabPreviousButtonArtwork = Read("gubb-tab-overflow-previous", StyleProperties.ButtonArtworkImage);
    internal static readonly StyleDeclaration<CssArtworkImage?> TabNextButtonArtwork = Read("gubb-tab-overflow-next", StyleProperties.ButtonArtworkImage);
    internal static readonly StyleDeclaration<RgbColor?> TreeViewBranchLineColor = Read("tree-view-branch-line-color", StyleProperties.TreeViewBranchLineColor);
    internal static readonly StyleDeclaration<double> TreeViewBranchHaloExtraWidth = Read("tree-view-branch-halo-extra-width", StyleProperties.TreeViewBranchHaloExtraWidth);
    internal static readonly StyleDeclaration<RgbaColor> TreeDisabledForeground = Read("tree-disabled-foreground", StyleProperties.Color);
    internal static readonly StyleDeclaration<RgbaColor?> TreeDisabledBackground = Read("tree-disabled-background", StyleProperties.BackgroundColor);
    internal static RgbColor PreviewSelectionColorValue => ReadValue("designer-preview", StyleProperties.PreviewSelectionColor);
    internal static double PreviewSelectionThicknessValue => ReadValue("designer-preview", StyleProperties.PreviewSelectionThickness);
    internal static RgbColor PreviewInsertionColorValue => ReadValue("designer-preview", StyleProperties.PreviewInsertionColor);
    internal static double PreviewInsertionThicknessValue => ReadValue("designer-preview", StyleProperties.PreviewInsertionThickness);
    internal static double PreviewInsertionArmLengthValue => ReadValue("designer-preview", StyleProperties.PreviewInsertionArmLength);
    internal static double PreviewInsertionBracketHeightValue => ReadValue("designer-preview", StyleProperties.PreviewInsertionBracketHeight);
    internal static RgbColor PreviewDesignerContrastColorValue => ReadValue("designer-preview", StyleProperties.PreviewDesignerContrastColor);
    internal static double PreviewDesignerOutlineThicknessValue => ReadValue("designer-preview", StyleProperties.PreviewDesignerOutlineThickness);
    internal static double PreviewDesignerInsetValue => ReadValue("designer-preview", StyleProperties.PreviewDesignerInset);
    internal static double PreviewDesignerLineInsetValue => ReadValue("designer-preview", StyleProperties.PreviewDesignerLineInset);
    internal static RgbColor SliderTrackColorValue => ReadValue("slider-track-color", StyleProperties.SliderTrackColor);
    internal static RgbColor SliderFocusOutlineColorValue => ReadValue("slider-focus-outline-color", StyleProperties.SliderFocusOutlineColor);
    internal static RgbColor TextEditorFrameColorValue => ReadValue("text-editor-frame-color", StyleProperties.TextEditorFrameColor);
    internal static RgbColor TextEditorFocusFrameColorValue => ReadValue("text-editor-focus-frame-color", StyleProperties.TextEditorFocusFrameColor);
    internal static double TextEditorFrameWidthValue => ReadValue("text-editor-frame-width", StyleProperties.TextEditorFrameWidth);
    internal static RgbColor? TextEditorCaretColorValue => ReadValue("text-editor-caret-color", StyleProperties.TextEditorCaretColor);
    internal static double TextEditorCaretWidthValue => ReadValue("text-editor-caret-width", StyleProperties.TextEditorCaretWidth);
    internal static RgbColor? TextEditorPlaceholderColorValue => ReadValue("text-editor-placeholder-color", StyleProperties.TextEditorPlaceholderColor);
    internal static RgbColor? TextEditorSelectionColorValue => ReadValue("text-editor-selection-color", StyleProperties.TextEditorSelectionColor);
    internal static RgbColor TextBoxFrameColorValue => ReadValue("text-box-frame-color", StyleProperties.TextBoxFrameColor);
    internal static RgbColor TextBoxFocusFrameColorValue => ReadValue("text-box-focus-frame-color", StyleProperties.TextBoxFocusFrameColor);
    internal static double TextBoxFrameWidthValue => ReadValue("text-box-frame-width", StyleProperties.TextBoxFrameWidth);
    internal static double TextBoxTextInsetValue => ReadValue("text-box-text-inset", StyleProperties.TextBoxTextInset);
    internal static RgbColor TextEditorSelectionBackgroundColorValue => ReadValue("text-editor-selection-background-color", StyleProperties.TextEditorSelectionBackgroundColor);

    internal static RgbaColor Foreground => RootColor.Value.Value;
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
    internal static RgbaColor FocusMarkColor => ControlFocusMarkColor.Value.Value;
    internal static RgbaColor FocusMarkColorFor(UiElement element) => FocusMarkColorFor(element, FocusMarkColor);
    internal static RgbaColor FocusMarkColorFor(UiElement element, RgbColor fallback) =>
        FocusMarkColorFor(element, new RgbaColor(fallback.R, fallback.G, fallback.B, byte.MaxValue));
    internal static RgbaColor FocusMarkColorFor(UiElement element, RgbaColor fallback) =>
        element.TryGetEffectiveStyle(StyleProperties.ControlFocusMarkColor, out EffectiveStyle<RgbColor?> focus) && focus.Value is { } selected
            ? new RgbaColor(selected.R, selected.G, selected.B, byte.MaxValue)
            : element.TryGetEffectiveStyle(LayoutProperties.BorderTopColor, out EffectiveStyle<RgbaColor?> edge) &&
                edge.Value is { } authored && edge.Source.Origin is not (StyleOrigin.Framework or StyleOrigin.Inherited or StyleOrigin.Initial)
                ? authored
                : fallback;
    internal static double LinkLabelIdleUnderlineThicknessPixels => LinkLabelIdleUnderlineThickness.Value.Value;
    internal static double LinkLabelPressedUnderlineThicknessPixels => LinkLabelPressedUnderlineThickness.Value.Value;
    internal static double ToggleCheckedMarkHeightPixels => ToggleCheckedMarkHeight.Value.Value;
    internal static double TogglePressedMarkFactorValue => TogglePressedMarkFactor.Value.Value;
    internal static double ChoiceMarkerSizeValue => ChoiceMarkerSize.Value.Value;
    internal static double ChoiceMarkerInsetValue => ChoiceMarkerInset.Value.Value;
    internal static double ChoiceMarkerEdgeValue => ChoiceMarkerEdge.Value.Value;
    internal static double CheckBoxMarkExtentValue => CheckBoxMarkExtent.Value.Value;
    internal static double CheckBoxFocusEdgeValue => CheckBoxFocusEdge.Value.Value;
    internal static RgbColor CheckBoxFocusFallbackColorValue => CheckBoxFocusFallbackColor.Value.Value;
    internal static double RadioButtonMarkExtentValue => RadioButtonMarkExtent.Value.Value;
    internal static double RadioButtonFocusInsetValue => RadioButtonFocusInset.Value.Value;
    internal static double RadioButtonFocusEdgeValue => RadioButtonFocusEdge.Value.Value;
    internal static RgbColor RadioButtonFocusFallbackColorValue => RadioButtonFocusFallbackColor.Value.Value;
    internal static double TogglePressedStripThicknessValue => TogglePressedStripThickness.Value.Value;
    internal static double ToggleFocusInsetValue => ToggleFocusInset.Value.Value;
    internal static double ToggleFocusEdgeValue => ToggleFocusEdge.Value.Value;
    internal static double LinkFocusInsetValue => LinkFocusInset.Value.Value;
    internal static double LinkFocusEdgeValue => LinkFocusEdge.Value.Value;
    internal static double DropDownArrowWidthValue => DropDownArrowWidth.Value.Value;
    internal static double DropDownTextLeadingInsetValue => DropDownTextLeadingInset.Value.Value;
    internal static double DropDownTextTrailingReserveValue => DropDownTextTrailingReserve.Value.Value;
    internal static double SliderThumbSizeValue => SliderThumbSize.Value.Value;
    internal static double SliderTrackThicknessValue => SliderTrackThickness.Value.Value;
    internal static double IconSlotWidthValue => IconSlotWidth.Value.Value;
    internal static double IconSlotHeightValue => IconSlotHeight.Value.Value;
    internal static RgbColor? ProgressBarFillColorValue => ProgressBarFillColor.Value.Value;
    internal static RgbaColor ProgressBarUnresolvedFillColorValue => ProgressBarUnresolvedFillColor.Value.Value;
    internal static RgbColor ToggleCheckedDarkMarkInkValue => ToggleCheckedDarkMarkInk.Value.Value;
    internal static RgbColor ToggleCheckedLightMarkInkValue => ToggleCheckedLightMarkInk.Value.Value;
    internal static RgbaColor ListViewCheckFocusInkValue => ListViewCheckFocusInk.Value.Value;
    internal static double SplitterDividerThicknessValue => SplitterDividerThickness.Value.Value.Value;
    internal static bool SplitterGripVisibleValue => SplitterGripVisible.Value.Value;
    internal static double SplitterGripMarkLengthValue => SplitterGripMarkLength.Value.Value;
    internal static double SplitterGripMarkThicknessValue => SplitterGripMarkThickness.Value.Value;
    internal static double SplitterGripMarkGapValue => SplitterGripMarkGap.Value.Value;
    internal static RgbColor BarChartAxisColorValue => BarChartAxisColor.Value.Value;
    internal static double BarChartAxisThicknessValue => BarChartAxisThickness.Value.Value;
    internal static double BarChartValueBandValue => BarChartValueBand.Value.Value;
    internal static double BarChartLabelBandValue => BarChartLabelBand.Value.Value;
    internal static double BarChartBandGapValue => BarChartBandGap.Value.Value;
    internal static double BarChartBarInsetValue => BarChartBarInset.Value.Value;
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
    private static IReadOnlyDictionary<(string Role, IStyleProperty Property), IStyleDeclaration> LoadCompiled()
    {
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault();
        var values = new Dictionary<(string Role, IStyleProperty Property), IStyleDeclaration>();
        var roles = new HashSet<string>(StringComparer.Ordinal);
        Load("Gubb.Themes.FrameworkDefaults.gubb");
        Load("Gubb.Themes.FrameworkLayoutDefaults.gubb");
        Load("Gubb.Themes.FrameworkControlAppearanceDefaults.gubb");
        return values;

        void Load(string resourceName)
        {
            using Stream stream = typeof(FrameworkStyleDefaults).Assembly.GetManifestResourceStream(resourceName)
                ?? throw new InvalidOperationException($"The compiled framework defaults resource '{resourceName}' is missing.");
            StyleSheet sheet = CompiledUiLoader.LoadStyleSheet(CompiledUiCodec.Read(stream, registry), registry);
            foreach (StyleRule rule in sheet.Rules)
            {
                if (!rule.SelectorText.StartsWith(".", StringComparison.Ordinal) || rule.SelectorText.Length == 1 ||
                    rule.Declarations.Count == 0 || !roles.Add(rule.SelectorText))
                    throw new InvalidDataException("A compiled framework defaults stylesheet contains an invalid private rule.");
                foreach (object value in rule.Declarations)
                {
                    if (value is not IStyleDeclaration declaration || declaration.Important || !values.TryAdd(
                        (rule.SelectorText[1..], declaration.PropertyUntyped), declaration))
                        throw new InvalidDataException($"The compiled framework defaults stylesheets contain an invalid or duplicate '{rule.SelectorText}' property.");
                }
            }
        }
    }

    private static StyleSheet LoadControlDefaults()
    {
        const string resourceName = "Gubb.Themes.FrameworkControlDefaults.gubb";
        using Stream stream = typeof(FrameworkStyleDefaults).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"The compiled framework defaults resource '{resourceName}' is missing.");
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault();
        return CompiledUiLoader.LoadStyleSheet(CompiledUiCodec.Read(stream, registry), registry);
    }

    private static StyleDeclaration<T> Read<T>(string role, StyleProperty<T> property)
    {
        if (!Compiled.Value.TryGetValue((role, property), out IStyleDeclaration? declaration) || declaration is not StyleDeclaration<T> typed ||
            !ReferenceEquals(typed.Property, property) || typed.Value.Keyword is not (StyleKeyword.Value or StyleKeyword.Inherit))
            throw new InvalidDataException($"The compiled framework defaults stylesheet is missing or has an invalid '{role}' value.");
        return typed;
    }

    private static T ReadValue<T>(string role, StyleProperty<T> property) => Read(role, property).Value.Value;
}

internal readonly record struct ListViewCellInsets(double Left, double Right, double Top, double Bottom);
internal readonly record struct ScrollPanelGutterMetrics(double VerticalWidth, double HorizontalHeight);
